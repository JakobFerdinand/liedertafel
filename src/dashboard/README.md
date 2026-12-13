# Liedertafel Dashboard

Internal analytics dashboard for Liedertafel Mining 1906, built with Astro and Svelte.

The statistics API is served by the project in `src/dashboard-api` (Azure Functions). During
local development, run the API with `dotnet run` in `src/dashboard-api` and the dashboard with:

```
pnpm install
pnpm run dev
```

## Chronik-CMS (`/cms/`)

`public/cms/` serves the Sveltia CMS (Git-based) under `/cms/`.
`/cms` and the former `/static-admin/` address redirect to `/cms/`. The dashboard
home page and navigation link directly to the CMS. All routes retain the existing
`admin`/`collaborator` access restriction.

Chronik editors (non-technical) use it to edit the website's Geschichte entries
(`src/website/src/content/history`) directly in the browser. On save, Sveltia
commits to `main` of `JakobFerdinand/liedertafel`, and the website rebuilds
automatically (push on `main`, `build-and-deploy-website.yml`).

Sign-in is relayed by the `/api/cms-auth` endpoint of `src/dashboard-api`
(`src/dashboard-api/features/cmsauth/CmsAuth.cs`). It requires the existing
EasyAuth session (roles `admin`/`collaborator`) and runs the OAuth user flow of
the GitHub App (same as the reference worker `sveltia-cms-auth`): redirect to
GitHub with a CSRF cookie. The configured `/api/cms-auth/callback` URL serves a
static forwarding page through an exact SWA rewrite. It renames GitHub's `code`
query parameter to `oauth_code` and replaces the popup location with
`/api/cms-auth/complete`, which exchanges the code against the client secret.
The user access token plus refresh token reach the Sveltia popup
via `postMessage`. Sveltia's sign-in reads the user profile (`GET /user`), which
installation tokens cannot serve — that is why the relay issues a user access
token. Editors see GitHub's own authorization page once; afterwards Sveltia
renews the token automatically via the relay's refresh endpoint. Commits are
attributed to the editor's GitHub account.

The Sveltia bundle is vendored: `public/cms/sveltia-cms.js` is the
minified build of `@sveltia/cms@5.7.0` from unpkg (source and license:
https://github.com/sveltia/sveltia-cms). When updating, replace the file and
record the new version in the comment above the `<script>` tag in
`index.html` and here. The collection config mirrors `content.config.ts`
(including the optional `image` frontmatter field — Sveltia drops
unconfigured frontmatter fields on save); the global `media_folder` is
deliberately repo-relative (`src/website/src/content/history/img`), with the
collection overriding it to `img`. The `body` Markdown field edits the content
below the frontmatter, including inline images. The entry list shows the stored
date before the title, preserving partial dates such as `1938` or `1986-05`.

### Einmalig-Setup (GitHub und Azure, vom Techniker)

1. **GitHub App anlegen** — Permission: *Contents* Read/Write (der Simple-Modus
   committet direkt auf `main`; Pull-requests wird erst für den Editorial
   Workflow gebraucht). Nur auf `JakobFerdinand/liedertafel` installieren.
2. **GitHub App konfigurieren** (Einstellungsseite der App):
   - *Callback URL*: `https://dashboard.liedertafel-mining.at/api/cms-auth/callback`
   - *Client secret* generieren („Generate a new client secret")
3. **GitHub Environment `dashboard-prod`** anlegen und Deployments auf `main`
   beschränken. Dort die Werte derselben GitHub App hinterlegen:

   | GitHub-Einstellung | Wert |
   | --- | --- |
   | Secret oder Variable `CMS_GITHUB_CLIENT_ID` | Client-ID der GitHub App, nicht die numerische App-ID; ein Secret hat Vorrang |
   | Secret `CMS_GITHUB_CLIENT_SECRET` | Der generierte OAuth Client Secret |

   Eine **PEM-Datei ist der private Schlüssel der App und kein Client Secret**.
   Dieser OAuth User Flow verwendet keine Installation Tokens. Secret-Werte
   gehören ausschließlich in GitHub Secrets, nicht in Dateien oder Kommentare.
4. **Azure OIDC für das Environment freigeben** und anschließend den Workflow
   **Deploy Dashboard Configuration** auf `main` ausführen. Die genaue
   Einrichtung steht in [infrastructure/README.md](../../infrastructure/README.md).
   Der Workflow übergibt das Secret als sicheren Bicep-Parameter und setzt
   `CmsAuth__GitHubClientId`, `CmsAuth__GitHubClientSecret` sowie
   `CmsAuth__AllowedOrigins` in der Produktions-SWA. Andere App-Settings,
   einschließlich `StorageConnection`, bleiben erhalten.

Die Produktions-Allowlist steht in `infrastructure/dashboard-cms.bicep` und
enthält `dashboard.liedertafel-mining.at`. PR-Builds prüfen die Bereitstellung
ohne Produktionssecrets; ihre App-Settings werden nicht geändert. Änderungen
des GitHub Secrets werden durch einen erneuten Workflow-Lauf übernommen.

### Redakteur-Workflow

1. Im Dashboard anmelden (EasyAuth) und **Chronik im CMS bearbeiten** oder den
   Navigationslink **CMS** öffnen (`/cms/`).
2. Bei *Sign in* öffnet das Popup die GitHub-Autorisierungsseite — einmalig
   „Authorize" klicken (danach merkt sich GitHub das); das Popup schließt sich
   selbst und die Chronik erscheint.
3. Chronik-Eintrag öffnen, Metadaten und den Text im Feld **Inhalt** bearbeiten
   und speichern — der Commit landet direkt auf
   `main`, die Website baut automatisch neu (~2 min), Commits unter der
   GitHub-Identität des Redakteurs.
4. Bilder landen in `src/content/history/img` und werden im Eintrag als
   `./img/…` referenziert (wie in den bestehenden Einträgen).

Sitzungen werden per Refresh-Token automatisch verlängert — kein periodisches
Neuanmelden nötig. Popup-Edgefall: wenn die EasyAuth-Sitzung abgelaufen ist,
das Popup schließen und erneut auf *Sign-in* klicken.

### Später: Editorial Workflow

Derzeit committet Sveltia direkt auf `main` (Simple-Modus). Später lässt sich
der Draft→PR-Workflow einschalten: `publish_mode: editorial_workflow` in
`config.yml`. Der Token braucht dafür die Pull-requests-Permission in der
GitHub App (zusetzen unter *Permissions*).

### Troubleshooting

Fehlermeldungen erscheinen als Fehlerseite des Auth-Relays:

| Code / Status | Wahrscheinlichste Ursache |
| --- | --- |
| `UNSUPPORTED_BACKEND` | `config.yml` sendet ein anderes Backend als `github` |
| `UNSUPPORTED_DOMAIN` | Der `site_id`-Hostname passt nicht auf `CmsAuth__AllowedOrigins` |
| `MISCONFIGURED_CLIENT` | Eins der Settings `CmsAuth__GitHubClientId`, `CmsAuth__GitHubClientSecret` oder `CmsAuth__AllowedOrigins` fehlt |
| `CSRF_DETECTED` | State und Cookie passten nicht zusammen (z. B. abgelaufenes Popup) — erneut anmelden |
| `AUTH_CODE_REQUEST_FAILED` | Der Callback kam ohne Code/State an (Popup neu starten) |
| `CMS_TOKEN_MINT_FAILED` | GitHub hat den Tausch abgelehnt oder war nicht erreichbar (falsche Client-ID/-Secret, Code zu alt). Der Detail-Grund steht direkt in der Meldung |
| `incorrect_client_credentials` | Client-ID und OAuth Client Secret müssen zur selben GitHub App gehören. Werte in `dashboard-prod` korrigieren, **Deploy Dashboard Configuration** erneut ausführen und die Anmeldung neu starten |
| 403 / `UNAUTHORIZED` | Keine EasyAuth-Sitzung oder Rolle nicht `admin`/`collaborator` |

#### Leere Callback-Seite / API-Version prüfen

Azure SWA has a [reported conflict with the query parameter `code`](https://github.com/Azure/static-web-apps/issues/165):
an API request can fail with an empty HTTP 500 before the Function runs.
The static callback rewrite and the `oauth_code` completion route avoid that
parameter in API requests. The rewrite must precede `/api/*`; both paths require
the existing `admin`/`collaborator` role. The forwarding page keeps the same popup
for Sveltia's `window.opener` handshake, sends only code/state to a fixed
same-origin target and rejects duplicate parameters. CSRF validation and the
GitHub token exchange still happen in the API.

Auf dem Handy `/cms-auth-diagnostics/` auf **derselben Domain wie der Fehler**
öffnen (auch in der PR-Vorschau verfügbar), laufende CMS-Anmeldefenster schließen
und **Diagnose starten** drücken. Die Seite prüft die EasyAuth-Sitzung, den
API-Callback mit `oauth_code` und ungültigem State, eine zweite HTML-Fehlerantwort,
eine JSON-Gegenprobe mit ungültigem Datumsbereich, den statischen Callback-Eingang
und die HTML-Gegenprobe mit zusätzlichem `code=test`. Die JSON-Probe erwartet HTTP 400
und führt keine Storage-Abfrage aus. Den Bericht über **Bericht kopieren** teilen.
Er enthält keine Antwort-Bodies, Profildaten, Cookies oder Tokens.

Wenn dieselbe HTML-Gegenprobe ohne `code` funktioniert und mit `code` einen
leeren 500 liefert, ist der Fehler an diesen Parameter gebunden. Die reparierte
Callback-API muss HTTP 200 mit `CSRF_DETECTED` liefern; der statische Eingang
muss HTTP 200 mit `callbackBridge: true` liefern. Er enthält keinen API-Build-Header.
`fetch` führt die Weiterleitung nicht aus: zusätzlich **Callback im Browser
testen** öffnen. Nach der Weiterleitung auf `/api/cms-auth/complete?oauth_code=…`
muss sichtbarer Fehlertext erscheinen. Erst danach den echten CMS-Popup-Flow testen.

Der statische Frontend-Build wird mit dem API-Build verglichen. In PR-Builds ist
dies die von GitHub gebaute Merge-SHA. `buildMatchesFrontend: null` bedeutet,
dass kein Vergleich möglich war; `false` zeigt unterschiedliche Versionen.
Die statische Überschrift bleibt auch bei einem JavaScript-Fehler sichtbar;
„Diagnose-Script noch nicht gestartet“ grenzt einen Lade-/Scriptfehler ein.

`X-Cms-Auth-Build` enthält die einkompilierte Assembly-Version mit Commit-SHA
(`1.0.0+<sha>`), auch auf dem 302-Redirect zu GitHub und auf Fehlerseiten. Der
Workflow setzt dafür `SourceRevisionId` beim Build. Ein App-Setting wie
`DeployMarker` oder ein statischer Frontend-Marker belegt keine API-Codeversion.

Im angemeldeten Dashboard auf der Custom-Domain die DevTools öffnen. Im
Network-Tab **Preserve log** einschalten und in der Console ausführen (erst nach
Abschluss eines laufenden Anmeldeversuchs; die Fehlerseiten löschen das CSRF-Cookie):

```js
for (const path of [
  '/api/cms-auth/complete?oauth_code=test&state=wrong',
  '/api/cms-auth?provider=gitlab',
]) {
  const response = await fetch(path, {
    credentials: 'same-origin', cache: 'no-store', redirect: 'manual',
  });
  const body = await response.text();
  console.log({
    path,
    status: response.status,
    type: response.type,
    contentType: response.headers.get('Content-Type'),
    build: response.headers.get('X-Cms-Auth-Build'),
    bytes: new TextEncoder().encode(body).length,
    visibleStatus: body.includes('id="cms-auth-status"'),
    csrfError: body.includes('CSRF_DETECTED'),
    unsupportedBackend: body.includes('UNSUPPORTED_BACKEND'),
  });
}
```

Beide Antworten müssen HTTP 200, `text/html`, einen nichtleeren Body und dieselbe
Build-SHA liefern. Der Callback enthält `CSRF_DETECTED`, der zweite Aufruf
`UNSUPPORTED_BACKEND`; beide enthalten statischen Statustext. Hier werden keine
GitHub-Tokens angefordert. Mehrfach wiederholen, um wechselnde Instanzen zu erkennen.

`type: "opaqueredirect"` mit Status 0 bedeutet bei `redirect: 'manual'`, dass der
Browser einen Redirect verbirgt: im Network-Tab die Redirect-Kette prüfen. Eine
Umleitung zu `/.auth/login/github` betrifft die EasyAuth-Sitzung, nicht den
OAuth-Code-Tausch. Ein fehlender Build-Header allein beweist keinen alten Host:
auch vorgeschaltete Antworten oder Fehler vor der Rückgabe kommen infrage.

Erst nach diesen Prüfungen den echten Popup-Flow untersuchen (`window.opener`,
Login-/Consent-Redirects, Console). Tokens, Cookies, OAuth-Codes und unbereinigte
HAR-Dateien nicht in Issues kopieren. Für managed Functions können API-Requests
und Fehler über [Application Insights](https://learn.microsoft.com/en-us/azure/static-web-apps/monitor)
untersucht werden.
