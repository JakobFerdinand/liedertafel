#!/usr/bin/env python3
"""Deploy content settings without printing credentials or Azure response bodies."""

import argparse
import base64
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[2]
TEMPLATE = ROOT / "infrastructure/dashboard-config.bicep"
RESOURCE_GROUP = "RG-Liedertafel"
SITE = "liedertafel-dashboard"
MANAGED_KEYS = {"GitHubApp__ClientId", "GitHubApp__PrivateKey"}
# Sveltia's OAuth relay is gone; the deployment removes its settings.
RETIRED_KEYS = {"CmsAuth__GitHubClientId", "CmsAuth__GitHubClientSecret", "CmsAuth__AllowedOrigins"}


class DeploymentError(Exception):
    """Only use fixed, non-sensitive messages here."""


def credentials():
    if os.environ.get("GITHUB_REF") != "refs/heads/main" or os.environ.get(
        "GITHUB_EVENT_NAME"
    ) not in {"push", "workflow_dispatch"}:
        raise DeploymentError("Production settings can only be deployed from main.")
    client_id = os.environ.get("CMS_GITHUB_CLIENT_ID", "")
    pem = os.environ.get("CMS_GITHUB_APP_PRIVATE_KEY", "").strip()
    if not client_id or not pem:
        raise DeploymentError("Set CMS_GITHUB_CLIENT_ID and CMS_GITHUB_APP_PRIVATE_KEY in dashboard-prod.")
    if not re.fullmatch(r"[A-Za-z0-9._-]+", client_id) or client_id.isdigit():
        raise DeploymentError("CMS_GITHUB_CLIENT_ID must be the GitHub App client ID, not its app ID.")
    if not re.fullmatch(r"-----BEGIN (RSA )?PRIVATE KEY-----\s[A-Za-z0-9+/=\s]+-----END (RSA )?PRIVATE KEY-----", pem):
        raise DeploymentError("CMS_GITHUB_APP_PRIVATE_KEY must be the complete PEM private key of the GitHub App.")
    return client_id, base64.b64encode((pem.replace("\r\n", "\n") + "\n").encode()).decode()


def az(stage, *args):
    # Capture both streams: even an Azure error can contain supplied settings.
    try:
        result = subprocess.run(
            ["az", *args, "--only-show-errors"],
            capture_output=True, text=True, timeout=600, check=False,
        )
    except (OSError, subprocess.TimeoutExpired):
        raise DeploymentError(f"Azure CLI failed during {stage}; response withheld.") from None
    if result.returncode:
        raise DeploymentError(f"Azure CLI failed during {stage}; response withheld.")
    return result.stdout


def parse_json(raw, stage):
    try:
        return json.loads(raw)
    except (ValueError, TypeError):
        raise DeploymentError(f"Invalid Azure JSON during {stage}; response withheld.") from None


def settings():
    result = parse_json(az(
        "reading app settings", "staticwebapp", "appsettings", "list",
        "--name", SITE, "--resource-group", RESOURCE_GROUP, "--output", "json",
    ), "reading app settings")
    values = result.get("properties") if isinstance(result, dict) else None
    if not isinstance(values, dict) or not all(isinstance(v, str) for v in values.values()):
        raise DeploymentError("Azure returned incomplete app settings; refusing to overwrite them.")
    if not values.get("StorageConnection"):
        raise DeploymentError("Production StorageConnection is missing; refusing to overwrite settings.")
    return values


def check_preview(result, resource_id):
    if not isinstance(result, dict) or result.get("status") != "Succeeded":
        raise DeploymentError("Settings what-if did not succeed; refusing to deploy.")
    changes = result.get("changes")
    if not isinstance(changes, list):
        raise DeploymentError("Settings what-if returned no usable changes; refusing to deploy.")
    for change in changes:
        if not isinstance(change, dict) or not isinstance(change.get("resourceId"), str):
            raise DeploymentError("Settings what-if returned an invalid change; refusing to deploy.")
        raw_kind = change.get("changeType")
        # Never echo arbitrary Azure values: a malformed response may contain secrets.
        kinds = {"Create", "Modify", "Delete", "Replace", "Deploy", "Unsupported", "Ignore", "NoChange"}
        kind = raw_kind if isinstance(raw_kind, str) and raw_kind in kinds else "Unknown"
        if kind in {"Ignore", "NoChange"}:
            continue
        is_target = change["resourceId"].lower() == resource_id.lower()
        # SWA config/appsettings is readable through its list API, but Azure
        # what-if reports Unsupported. deploy() has already read and validated
        # the existing settings; allow this only for that exact config resource.
        if kind not in {"Modify", "Unsupported"} or not is_target:
            target = "dashboard app settings" if is_target else "another resource"
            raise DeploymentError(
                f"Settings what-if refused {kind} on {target}; only Modify or Unsupported on dashboard app settings is allowed."
            )
        if kind == "Unsupported":
            print("Settings what-if cannot diff dashboard app settings; the existing settings snapshot and readback are required.")


def deploy(client_id, private_key):
    template = parse_json(az(
        "compiling Bicep", "bicep", "build", "--file", str(TEMPLATE), "--stdout",
    ), "compiling Bicep")
    before = settings()
    site_id = az(
        "reading the dashboard ID", "staticwebapp", "show", "--name", SITE,
        "--resource-group", RESOURCE_GROUP, "--query", "id", "--output", "tsv",
    ).strip()
    if not re.fullmatch(
        rf"/subscriptions/[0-9a-f-]+/resourceGroups/{RESOURCE_GROUP}/providers/Microsoft.Web/staticSites/{SITE}",
        site_id, re.IGNORECASE,
    ):
        raise DeploymentError("Unexpected dashboard resource ID; refusing to deploy.")
    parameters = {
        "dashboardSiteName": {"value": SITE},
        "gitHubAppClientId": {"value": client_id},
        "gitHubAppPrivateKey": {"value": private_key},
        "existingAppSettings": {"value": {k: v for k, v in before.items() if k not in RETIRED_KEYS}},
    }
    # Neither the command line nor the checked-in template contains secret values.
    with tempfile.TemporaryDirectory(prefix="dashboard-config-") as temporary:
        parameter_file = Path(temporary) / "parameters.json"
        template_file = Path(temporary) / "template.json"
        with open(parameter_file, "x", opener=lambda p, f: os.open(p, f, 0o600)) as stream:
            json.dump({"parameters": parameters}, stream)
        template_file.write_text(json.dumps(template))
        args = [
            "--resource-group", RESOURCE_GROUP, "--name", "dashboard-config",
            "--template-file", str(template_file), "--parameters", f"@{parameter_file}",
            "--mode", "Incremental",
        ]
        preview = parse_json(az(
            "Settings what-if", "deployment", "group", "what-if", *args,
            "--no-pretty-print", "--output", "json",
        ), "Settings what-if")
        check_preview(preview, site_id + "/config/appsettings")
        # Refuse a stale snapshot if a portal edit happened during what-if.
        if settings() != before:
            raise DeploymentError("App settings changed during what-if; rerun the deployment.")
        az("settings deployment", "deployment", "group", "create", *args, "--output", "none")
    after = settings()
    if after.get("GitHubApp__ClientId") != client_id or after.get("GitHubApp__PrivateKey") != private_key:
        raise DeploymentError("Deployed credentials do not match GitHub configuration.")
    if RETIRED_KEYS & after.keys():
        raise DeploymentError("Retired CMS settings are still present.")
    if any(after.get(key) != value for key, value in before.items() if key not in MANAGED_KEYS | RETIRED_KEYS):
        raise DeploymentError("An unrelated app setting changed during deployment; investigate in Azure.")
    print("Production settings deployed and verified; other app settings preserved.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check-inputs", action="store_true")
    args = parser.parse_args()
    try:
        client_id, private_key = credentials()
        if args.check_inputs:
            print("Required configuration is present and structurally valid.")
        else:
            deploy(client_id, private_key)
    except DeploymentError as error:
        print(f"::error::{error}")
        return 1
    except OSError:
        print("::error::Could not prepare private deployment files.")
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
