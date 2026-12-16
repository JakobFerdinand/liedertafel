"""Exercise the deployment with synthetic settings and a stub Azure CLI."""

import base64
import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import stat
import subprocess
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("deploy_config", ROOT / ".github/scripts/deploy-dashboard-config.py")
config = importlib.util.module_from_spec(spec)
spec.loader.exec_module(config)

CLIENT = "Iv1.synthetic-client"
PEM = "-----BEGIN RSA PRIVATE KEY-----\nc3ludGhldGlj\n-----END RSA PRIVATE KEY-----"
SECRET = base64.b64encode((PEM + "\n").encode()).decode()
SITE_ID = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/RG-Liedertafel/providers/Microsoft.Web/staticSites/liedertafel-dashboard"
SETTING_ID = SITE_ID + "/config/appsettings"
BEFORE = {
    "StorageConnection": "synthetic-storage-secret",
    "OtherService": "synthetic-unrelated-secret",
    "CmsAuth__GitHubClientId": "old-client",
    "CmsAuth__GitHubClientSecret": "old-secret",
    "CmsAuth__AllowedOrigins": "old.example",
}
KEPT = {k: v for k, v in BEFORE.items() if not k.startswith("CmsAuth__")}
AFTER = KEPT | {"GitHubApp__ClientId": CLIENT, "GitHubApp__PrivateKey": SECRET}
ENV = {
    "GITHUB_REF": "refs/heads/main", "GITHUB_EVENT_NAME": "workflow_dispatch",
    "CMS_GITHUB_CLIENT_ID": CLIENT, "CMS_GITHUB_APP_PRIVATE_KEY": PEM,
}


class AzureStub:
    def __init__(self, change_type="Modify"):
        self.calls = []
        self.before = {"properties": BEFORE.copy()}
        self.after = {"properties": AFTER.copy()}
        self.raced = None
        self.preview = {"status": "Succeeded", "changes": [{"changeType": change_type, "resourceId": SETTING_ID}]}
        self.failed_command = None
        self.deployed = False
        self.parameter_files = []
        self.parameters = []
        self.settings_reads = 0

    def __call__(self, command, **kwargs):
        self.calls.append(command)
        assert kwargs["capture_output"]
        assert "--only-show-errors" in command
        assert all(value not in " ".join(command) for value in [SECRET, *BEFORE.values()])
        if "--parameters" in command:
            path = Path(command[command.index("--parameters") + 1][1:])
            assert stat.S_IMODE(path.stat().st_mode) == 0o600
            assert stat.S_IMODE(path.parent.stat().st_mode) == 0o700
            self.parameter_files.append(path)
            self.parameters.append(json.loads(path.read_text())["parameters"])
        body = None
        if command[1:3] == ["bicep", "build"]:
            body = {"parameters": {}}
        elif command[1:4] == ["staticwebapp", "appsettings", "list"]:
            assert "--environment-name" not in command  # production, never a PR build
            self.settings_reads += 1
            body = self.after if self.deployed else self.raced if self.raced and self.settings_reads > 1 else self.before
        elif command[1:3] == ["staticwebapp", "show"]:
            return subprocess.CompletedProcess(command, 0, SITE_ID, "")
        elif command[1:4] == ["deployment", "group", "what-if"]:
            body = self.preview
        elif command[1:4] == ["deployment", "group", "create"]:
            assert command[command.index("--mode") + 1] == "Incremental"
            assert command[command.index("--output") + 1] == "none"
            self.deployed = True
        else:
            raise AssertionError(f"Unexpected command: {command[1:4]}")
        if self.failed_command and command[1:1 + len(self.failed_command)] == self.failed_command:
            return subprocess.CompletedProcess(command, 1, SECRET, "error containing " + BEFORE["StorageConnection"])
        return subprocess.CompletedProcess(command, 0, body if isinstance(body, str) else json.dumps(body), "")


class DeploymentTests(unittest.TestCase):
    def run_deploy(self, stub, changes=None, check_inputs=False):
        output = io.StringIO()
        with patch.dict(os.environ, ENV | (changes or {}), clear=True), patch.object(
            config.subprocess, "run", stub
        ), patch("sys.argv", ["deploy"] + (["--check-inputs"] if check_inputs else [])), contextlib.redirect_stdout(output):
            code = config.main()
        log = output.getvalue()
        self.last_log = log
        for value in [SECRET, *BEFORE.values()]:
            self.assertNotIn(value, log)
        for path in stub.parameter_files:
            self.assertFalse(path.exists(), "private files must be removed after success and failure")
        return code

    def test_deploy_preserves_existing_settings_and_uses_secure_parameters(self):
        for change_type in ["Modify", "Unsupported"]:
            with self.subTest(change_type=change_type):
                stub = AzureStub(change_type)
                self.assertEqual(self.run_deploy(stub), 0)
                self.assertTrue(stub.deployed)
                self.assertEqual(stub.settings_reads, 3)
                self.assertEqual(stub.parameters[0], stub.parameters[1], "what-if and apply must use the same snapshot")
                self.assertEqual(stub.parameters[0]["existingAppSettings"]["value"], KEPT)
                self.assertEqual(stub.parameters[0]["gitHubAppPrivateKey"]["value"], SECRET)
                self.assertEqual(stub.parameters[0]["gitHubAppClientId"]["value"], CLIENT)

    def test_inputs_reject_missing_wrong_credential_types_and_untrusted_refs(self):
        cases = [
            {"CMS_GITHUB_APP_PRIVATE_KEY": ""}, {"CMS_GITHUB_CLIENT_ID": ""},
            {"CMS_GITHUB_APP_PRIVATE_KEY": "synthetic-client-secret"},
            {"CMS_GITHUB_APP_PRIVATE_KEY": "ghp_synthetic"},
            {"CMS_GITHUB_APP_PRIVATE_KEY": "-----BEGIN RSA PRIVATE KEY-----\nc3ludGhldGlj"},
            {"CMS_GITHUB_CLIENT_ID": "123456"}, {"CMS_GITHUB_CLIENT_ID": " Iv1.synthetic"},
            {"GITHUB_REF": "refs/heads/feature"}, {"GITHUB_EVENT_NAME": "pull_request"},
        ]
        for values in cases:
            with self.subTest(values=list(values)):
                stub = AzureStub()
                self.assertEqual(self.run_deploy(stub, values), 1)
                self.assertEqual(stub.calls, [])

    def test_input_check_does_not_contact_azure(self):
        stub = AzureStub()
        self.assertEqual(self.run_deploy(stub, check_inputs=True), 0)
        self.assertEqual(stub.calls, [])

    def test_missing_or_unreadable_existing_settings_never_deploy(self):
        for body in ["not-json", {}, {"properties": None}, {"properties": {}},
                     {"properties": {"StorageConnection": None}}, {"properties": {"StorageConnection": ""}}]:
            with self.subTest(body=body):
                stub = AzureStub()
                stub.before = body
                self.assertEqual(self.run_deploy(stub), 1)
                self.assertFalse(stub.deployed)

    def test_failed_malformed_or_unsafe_what_if_never_deploys(self):
        previews = ["broken-json", {}, {"status": "Failed", "changes": []},
                    {"status": "Succeeded", "changes": None},
                    {"status": "Succeeded", "changes": [{}]}]
        previews += [{"status": "Succeeded", "changes": [{"changeType": kind, "resourceId": SETTING_ID}]}
                     for kind in ["Delete", "Replace", "Deploy", "Create"]]
        previews += [{"status": "Succeeded", "changes": [{"changeType": kind, "resourceId": resource_id}]}
                     for kind in ["Modify", "Unsupported"]
                     for resource_id in [SITE_ID, SETTING_ID + "/child", SITE_ID + "/config/functionappsettings",
                                         SETTING_ID.replace("liedertafel-dashboard", "liedertafel")]]
        previews += [{"status": "Succeeded", "changes": [
            {"changeType": "Unsupported", "resourceId": SETTING_ID},
            {"changeType": "Modify", "resourceId": SITE_ID},
        ]}]
        for preview in previews:
            with self.subTest(preview=preview):
                stub = AzureStub()
                stub.preview = preview
                self.assertEqual(self.run_deploy(stub), 1)
                self.assertFalse(stub.deployed)

    def test_cli_errors_do_not_leak_new_or_existing_secrets(self):
        for command in [["bicep", "build"], ["staticwebapp", "appsettings", "list"],
                        ["deployment", "group", "what-if"], ["deployment", "group", "create"]]:
            with self.subTest(command=command):
                stub = AzureStub()
                stub.failed_command = command
                self.assertEqual(self.run_deploy(stub), 1)

    def test_refused_preview_reports_only_known_change_type_and_target_category(self):
        cases = [
            ("Create", SETTING_ID, "Create on dashboard app settings"),
            ("Modify", SITE_ID + "/" + SECRET, "Modify on another resource"),
            (SECRET, SETTING_ID, "Unknown on dashboard app settings"),
            ([SECRET], SETTING_ID, "Unknown on dashboard app settings"),
        ]
        for kind, resource_id, message in cases:
            with self.subTest(message=message):
                stub = AzureStub()
                stub.preview["changes"] = [{"changeType": kind, "resourceId": resource_id,
                                             "after": {"properties": {"secret": SECRET}}}]
                self.assertEqual(self.run_deploy(stub), 1)
                self.assertFalse(stub.deployed)
                self.assertIn(message, self.last_log)

    def test_no_changes_and_unrelated_ignored_resources_are_safe(self):
        stub = AzureStub()
        stub.preview["changes"] = [{"changeType": "NoChange", "resourceId": SETTING_ID},
                                   {"changeType": "Ignore", "resourceId": SITE_ID}]
        self.assertEqual(self.run_deploy(stub), 0)

    def test_concurrent_setting_change_aborts_before_apply(self):
        for change_type in ["Modify", "Unsupported"]:
            with self.subTest(change_type=change_type):
                stub = AzureStub(change_type)
                stub.raced = {"properties": BEFORE | {"OtherService": "rotated-in-portal"}}
                self.assertEqual(self.run_deploy(stub), 1)
                self.assertFalse(stub.deployed)

    def test_unsupported_preview_requires_readable_existing_settings_and_verified_readback(self):
        stub = AzureStub("Unsupported")
        stub.before = {"properties": {}}
        self.assertEqual(self.run_deploy(stub), 1)
        self.assertFalse(stub.deployed)
        for key in AFTER:
            with self.subTest(key=key):
                stub = AzureStub("Unsupported")
                stub.after["properties"][key] = "unexpected"
                self.assertEqual(self.run_deploy(stub), 1)
                self.assertTrue(stub.deployed)

    def test_readback_detects_retired_settings_left_behind(self):
        stub = AzureStub()
        stub.after["properties"]["CmsAuth__GitHubClientSecret"] = "old-secret"
        self.assertEqual(self.run_deploy(stub), 1)

    def test_readback_detects_wrong_credentials_or_lost_settings(self):
        for key in AFTER:
            with self.subTest(key=key):
                stub = AzureStub()
                stub.after["properties"][key] = "unexpected"
                self.assertEqual(self.run_deploy(stub), 1)
                self.assertTrue(stub.deployed)


if __name__ == "__main__":
    unittest.main()
