# Liedertafel Dashboard

Internal analytics dashboard for Liedertafel Mining 1906, built with Astro and Svelte.

The statistics API is served by the project in `src/dashboard-api` (Azure Functions). During
local development, run the API with `dotnet run` in `src/dashboard-api` and the dashboard with:

```
pnpm install
pnpm run dev
```

## Chronik-CMS (`/static-admin/`)

`public/static-admin/` serves the Sveltia CMS (Git-based) under `/static-admin/`.
Chronik editors (non-technical) use it to edit the website's Geschichte entries
(`src/website/src/content/history`) directly in the browser. On save, Sveltia
commits to `main` of `JakobFerdinand/liedertafel`, and the website rebuilds
automatically (push on `main`, `build-and-deploy-website.yml`). Commits appear
under the shared GitHub App; editors never handle a token themselves.

Sign-in is relayed by the `/api/cms-auth` endpoint of `src/dashboard-api`
(`src/dashboard-api/features/cmsauth/CmsAuth.cs`): it requires the existing
EasyAuth session (roles `admin`/`collaborator`) and mints a GitHub App
installation token that is handed to the Sveltia popup via `postMessage`.
There is no GitHub OAuth dance and no refresh endpoint — the token is valid
for one hour.

The Sveltia bundle is vendored: `public/static-admin/sveltia-cms.js` is the
minified build of `@sveltia/cms@5.7.0` from unpkg (source and license:
https://github.com/sveltia/sveltia-cms). When updating, replace the file and
record the new version in the comment above the `<script>` tag in
`index.html` and here. The collection config mirrors `content.config.ts`
(including the optional `image` frontmatter field — Sveltia drops
unconfigured frontmatter fields on save); the global `media_folder` is
deliberately repo-relative (`src/website/src/content/history/img`), with the
collection overriding it to `img`.

### Einmalig-Setup (Portal, vom Techniker)

1. **GitHub App anlegen** — Permissions: *Contents* Read/Write und
   *Pull requests* Read/Write. Nur auf `JakobFerdinand/liedertafel`
   installieren (nicht organisationweit).
2. **App-Settings der Dashboard-SWA** (`liedertafel-dashboard`) im Portal
   hinterlegen:

   | Setting | Wert |
   | --- | --- |
   | `CmsAuth__GitHubAppId` | App-ID der GitHub App |
   | `CmsAuth__GitHubInstallationId` | Installations-ID (aus der Installations-URL) |
   | `CmsAuth__GitHubPrivateKey` | PEM-Private-Key, mehrzeilig oder mit `\n`-Sequenzen |
   | `CmsAuth__AllowedOrigins` | Kommagetrennte Hostnamen; mindestens `dashboard.liedertafel-mining.at` |

   `CmsAuth__AllowedOrigins` unterstützt den Wildcard `*` (→ `.+`), z. B.
   `dashboard.liedertafel-mining.at,*.azurestaticapps.net`. Ohne passende
   Allowlist wird kein Token ausgestellt.
3. **Keine echten Werte ins Repo.** Diese App-Settings sind Portal-verwaltet
   wie `StorageConnection` — bewusst keine Bicep-Änderung.

### Redakteur-Workflow

1. Im Dashboard anmelden (EasyAuth) und `/static-admin/` öffnen.
2. Chronik-Eintrag bearbeiten und speichern — der Commit landet direkt auf
   `main`, die Website baut automatisch neu (~2 min).
3. Bilder landen in `src/content/history/img` und werden im Eintrag als
   `./img/…` referenziert (wie in den bestehenden Einträgen).

Der Installation-Token läuft nach **einer Stunde** ab: die CMS-Seite neu
laden — die Anmeldung erfolgt dann automatisch (es wird ein neues Token
gemintet). Popup-Edgefall: wenn die EasyAuth-Sitzung abgelaufen ist, das
Popup schließen und erneut auf *Sign-in* klicken.

### Später: Editorial Workflow

Derzeit committet Sveltia direkt auf `main` (Simple-Modus). Später lässt sich
der Draft→PR-Workflow einschalten: `publish_mode: editorial_workflow` in
`config.yml`. Der Installation-Token braucht dafür die Pull-requests-Permission,
die in der GitHub App bereits vorgesehen ist.

### Troubleshooting

Fehlermeldungen erscheinen als Fehlerseite des Auth-Relays:

| Code / Status | Wahrscheinlichste Ursache |
| --- | --- |
| `UNSUPPORTED_BACKEND` | `config.yml` sendet ein anderes Backend als `github` |
| `UNSUPPORTED_DOMAIN` | Der `site_id`-Hostname passt nicht auf `CmsAuth__AllowedOrigins` |
| `MISCONFIGURED_CLIENT` | Eins der Settings `CmsAuth__GitHubAppId`, `CmsAuth__GitHubInstallationId` oder `CmsAuth__GitHubPrivateKey` fehlt |
| `CMS_TOKEN_MINT_FAILED` | GitHub hat das Minten abgelehnt oder war nicht erreichbar (falsche App-/Installations-ID, ungültiger oder abgelaufener Private-Key, App deinstalliert). Der Detail-Grund steht direkt in der Meldung, weil es hier keinen Log-Zugriff gibt |
| 403 / `UNAUTHORIZED` | Keine EasyAuth-Sitzung oder Rolle nicht `admin`/`collaborator` |
