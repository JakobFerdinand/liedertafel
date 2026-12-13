#!/usr/bin/env python3
"""Deploy CMS settings without printing credentials or Azure response bodies."""

import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[2]
TEMPLATE = ROOT / "infrastructure/dashboard-cms.bicep"
RESOURCE_GROUP = "RG-Liedertafel"
SITE = "liedertafel-dashboard"
CMS_KEYS = {"CmsAuth__GitHubClientId", "CmsAuth__GitHubClientSecret", "CmsAuth__AllowedOrigins"}


class DeploymentError(Exception):
    """Only use fixed, non-sensitive messages here."""


def credentials():
    if os.environ.get("GITHUB_REF") != "refs/heads/main" or os.environ.get(
        "GITHUB_EVENT_NAME"
    ) not in {"push", "workflow_dispatch"}:
        raise DeploymentError("Production settings can only be deployed from main.")
    client_id = os.environ.get("CMS_GITHUB_CLIENT_ID", "")
    secret = os.environ.get("CMS_GITHUB_CLIENT_SECRET", "")
    if not client_id or not secret:
        raise DeploymentError("Set CMS_GITHUB_CLIENT_ID and CMS_GITHUB_CLIENT_SECRET in dashboard-prod.")
    if not re.fullmatch(r"[A-Za-z0-9._-]+", client_id) or client_id.isdigit():
        raise DeploymentError("CMS_GITHUB_CLIENT_ID must be the GitHub App client ID, not its app ID.")
    if "-----BEGIN" in secret or secret.startswith("github_pat_") or re.match(r"gh[pousr]_", secret):
        raise DeploymentError("Use a GitHub App client secret, not a PEM private key or access token.")
    if any(c.isspace() for c in secret) or secret[0] in "\"'" or secret[-1] in "\"'":
        raise DeploymentError("The client secret must not contain whitespace or surrounding quotes.")
    return client_id, secret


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
        raise DeploymentError("CMS what-if did not succeed; refusing to deploy.")
    changes = result.get("changes")
    if not isinstance(changes, list):
        raise DeploymentError("CMS what-if returned no usable changes; refusing to deploy.")
    for change in changes:
        if not isinstance(change, dict) or not isinstance(change.get("resourceId"), str):
            raise DeploymentError("CMS what-if returned an invalid change; refusing to deploy.")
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
                f"CMS what-if refused {kind} on {target}; only Modify or Unsupported on dashboard app settings is allowed."
            )
        if kind == "Unsupported":
            print("CMS what-if cannot diff dashboard app settings; the existing settings snapshot and readback are required.")


def deploy(client_id, secret):
    template = parse_json(az(
        "compiling CMS Bicep", "bicep", "build", "--file", str(TEMPLATE), "--stdout",
    ), "compiling CMS Bicep")
    try:
        origins = template["parameters"]["cmsAllowedOrigins"]["defaultValue"]
    except (KeyError, TypeError):
        raise DeploymentError("The CMS template must define production origins.") from None
    if not isinstance(origins, list) or not origins or not all(isinstance(v, str) and v for v in origins):
        raise DeploymentError("The CMS template must define non-empty production origins.")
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
        "cmsGitHubClientId": {"value": client_id},
        "cmsGitHubClientSecret": {"value": secret},
        "existingAppSettings": {"value": before},
    }
    # Neither the command line nor the checked-in template contains secret values.
    with tempfile.TemporaryDirectory(prefix="dashboard-cms-") as temporary:
        parameter_file = Path(temporary) / "parameters.json"
        template_file = Path(temporary) / "template.json"
        with open(parameter_file, "x", opener=lambda p, f: os.open(p, f, 0o600)) as stream:
            json.dump({"parameters": parameters}, stream)
        template_file.write_text(json.dumps(template))
        args = [
            "--resource-group", RESOURCE_GROUP, "--name", "dashboard-cms-config",
            "--template-file", str(template_file), "--parameters", f"@{parameter_file}",
            "--mode", "Incremental",
        ]
        preview = parse_json(az(
            "CMS what-if", "deployment", "group", "what-if", *args,
            "--no-pretty-print", "--output", "json",
        ), "CMS what-if")
        check_preview(preview, site_id + "/config/appsettings")
        # Refuse a stale snapshot if a portal edit happened during what-if.
        if settings() != before:
            raise DeploymentError("App settings changed during what-if; rerun the deployment.")
        az("CMS deployment", "deployment", "group", "create", *args, "--output", "none")
    after = settings()
    if after.get("CmsAuth__GitHubClientId") != client_id or after.get("CmsAuth__GitHubClientSecret") != secret:
        raise DeploymentError("Deployed CMS credentials do not match GitHub configuration.")
    if after.get("CmsAuth__AllowedOrigins") != ",".join(origins):
        raise DeploymentError("Deployed CMS origins do not match Bicep configuration.")
    if any(after.get(key) != value for key, value in before.items() if key not in CMS_KEYS):
        raise DeploymentError("An unrelated app setting changed during deployment; investigate in Azure.")
    print("Production CMS settings deployed and verified; other app settings preserved.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check-inputs", action="store_true")
    args = parser.parse_args()
    try:
        client_id, secret = credentials()
        if args.check_inputs:
            print("Required CMS configuration is present and structurally valid.")
        else:
            deploy(client_id, secret)
    except DeploymentError as error:
        print(f"::error::{error}")
        return 1
    except OSError:
        print("::error::Could not prepare private deployment files.")
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
