# Dashboard CMS configuration

`dashboard-cms.bicep` manages the three production `CmsAuth__*` app settings of
the existing `liedertafel-dashboard` Static Web App in `RG-Liedertafel`.
`.github/workflows/deploy-dashboard-config.yml` compiles and tests the change on
pull requests, then deploys from `main` through the `dashboard-prod` GitHub
Environment. It can also be run manually after updating a secret.

The regular `infra-deploy.yml` still owns the resource topology and provisions
`StorageConnection`. CMS settings have their own deployment so PR what-if and
frontend builds do not need CMS credentials. Both production jobs share a
concurrency group to prevent competing app-settings writes.

## One-time setup

1. In the repository's **Settings → Environments**, create `dashboard-prod`.
   Under **Deployment branches and tags**, select **Selected branches and tags**
   and add only the branch `main`. Configure this before adding credentials.
2. In that environment, set:

   | Type | Name | Value |
   | --- | --- | --- |
   | Secret or variable | `CMS_GITHUB_CLIENT_ID` | GitHub App **Client ID**, not numeric App ID; a secret takes precedence |
   | Secret | `CMS_GITHUB_CLIENT_SECRET` | OAuth **Client secret** from the same GitHub App |

   Generate the client secret under the GitHub App's settings. A downloaded
   `.pem` is the App private key; it cannot replace the client secret in this
   user OAuth flow. Personal access tokens and installation tokens are also
   unsuitable. The deployment rejects PEMs, common token prefixes and accidental
   whitespace/quotes. This validates the input shape, not its validity at GitHub.
3. The Azure login uses the existing repository secrets `AZURE_CLIENT_ID`,
   `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`. Add an **additional federated
   credential** to that Entra application for the GitHub Environment:

   - Issuer: `https://token.actions.githubusercontent.com`
   - Subject: `repo:JakobFerdinand/liedertafel:environment:dashboard-prod`
   - Audience: `api://AzureADTokenExchange`

   Retain existing branch/PR federation entries for the other workflows. An
   environment job has a different OIDC subject from a branch job; the existing
   `main` credential alone does not cover it. If the repository switches to
   immutable/custom OIDC subjects, match that subject format instead.
   The identity needs deployment permission in `RG-Liedertafel` and permission
   to read/write the dashboard app settings. No new Azure client secret is needed.
4. Merge the configuration change and run **Deploy Dashboard Configuration** on
   `main`. Missing configuration fails before Azure login; it never replaces
   live settings with empty strings. The production job is skipped on PRs and
   on manual runs targeting other branches.
5. After success, start a fresh sign-in at
   `https://dashboard.liedertafel-mining.at/static-admin/`. Azure readback verifies
   deployment, but does not prove that GitHub accepts the OAuth credentials.

The callback URL on the GitHub App remains
`https://dashboard.liedertafel-mining.at/api/cms-auth/callback`.

## Settings ownership and rotation

Allowed production origins are versioned in `dashboard-cms.bicep`. Only the
client secret must live in GitHub Secrets; the client ID can be an environment
secret or variable (the secret takes precedence when both exist).
Neither value is embedded in the frontend build.

The helper reads a complete snapshot of existing Azure app settings and passes
it as an `@secure()` object. Bicep overlays the three managed CMS keys with
`union`, preserving all other keys, including `StorageConnection`. The snapshot
and client secret are passed in a private temporary parameter file, deleted on
success or failure. Azure stdout/stderr and what-if property values are not
printed or uploaded. The helper accepts only a successful what-if with changes
limited to the existing dashboard app-settings resource. For that exact resource,
it accepts `Modify` and Azure's `Unsupported` result: Static Web App app settings
can be read through the list API and deployed with Bicep, but what-if cannot
compare them. A complete existing settings snapshot is required before this
exception is considered. `Unsupported` on any other resource, resource creation,
destructive changes and other inconclusive or malformed previews still stop the
deployment. It also checks for
concurrent settings changes before applying and verifies every preserved value
afterwards. Avoid manual portal edits while the configuration job is running.

For rotation, generate another client secret on the same GitHub App, update
`CMS_GITHUB_CLIENT_SECRET` in `dashboard-prod`, and manually rerun the workflow
on `main`. Updating a GitHub secret alone does not trigger a workflow. Confirm
a fresh CMS login before removing the old client secret in GitHub. Portal
changes to the three managed keys are overwritten by the next configuration
deployment. PR environment settings and EasyAuth role mappings remain separate.

## Validation

```sh
python3 -m unittest discover -s tests/infrastructure -v
az bicep build --file infrastructure/dashboard-cms.bicep --stdout >/dev/null
```

The tests use only synthetic credentials and a stub Azure CLI. They cover
preservation, stale snapshots, invalid inputs, unsafe/failed what-if, readback,
temporary-file cleanup, and suppression of credentials in CLI errors.
