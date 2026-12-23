# Liedertafel Dashboard

Internal analytics dashboard for Liedertafel Mining 1906, built with Astro and Svelte.

The statistics API is served by the project in `src/dashboard-api` (Azure Functions). During
local development, run the API with `dotnet run` in `src/dashboard-api` and the dashboard with:

```
pnpm install
pnpm run dev
```

## Seitenstruktur

| Route | Bereich | Inhalt |
| --- | --- | --- |
| `/` | Start | Landing Page: „Auf einen Blick“ (Aufrufe der letzten 7 Tage, nächster Termin, Zahl der Geschichte-Einträge) und Einstieg in beide Bereiche |
| `/statistik` | Analyse | Besuchsstatistik |
| `/sessions` | Analyse | Sitzungen untersuchen |
| `/geschichte` | Inhalt (CMS) | Geschichte-Einträge und Gliederung |
| `/termine` | Inhalt (CMS) | Termine |

Die Navigationsleiste trennt die Bereiche Analyse und Inhalt (CMS) in zwei
beschriftete Gruppen. Das Favicon (`public/favicon.svg`, PNG-Fallbacks daneben)
ist eine Lyra auf Vereinsrot und passt so auch bei 16 px; die Website nutzt das
Wappen als Linienzeichnung.

## Chronik- und Termin-Verwaltung (`/geschichte`, `/termine`)

Redakteure bearbeiten unter `/geschichte` die Geschichte-Einträge und die
Gliederung, unter `/termine` die Termine der Website. Zugriff haben nur
die Rollen `admin` und `collaborator`.

Speichern committet in einem Schritt auf `main` von
`JakobFerdinand/liedertafel`; die Website baut sich danach automatisch neu. Es
gibt keinen Entwurfsmodus. Autor und Committer sind der angemeldete Redakteur
(GitHub-Noreply-Adresse mit numerischer ID), geschrieben wird mit dem
Installation-Token der GitHub App.

- Endpoint: `/api/content/{history|history-groups|events}/{datei?}` und
  `/api/content-images` (`src/dashboard-api/features/content`).
- Feldkatalog: `src/lib/content/catalog.json`, einzige Quelle für UI und API; er legt auch die Einzeldatei (`singleton`, die Gliederung) und den Bildordner (`images`) fest. Die Bearbeitungssitzung (Speichern, Verwerfen, Löschen) liegt in `src/lib/content/session.ts`, testbar über `in-memory-client.ts`.
  `catalog.test.ts` gleicht ihn mit `src/website/src/content.config.ts` ab.
- Geschrieben werden nur geänderte Felder und ein geänderter Inhalt. Unbekannte
  Frontmatter-Felder und Dateinamen bleiben erhalten.

### Einmalig-Setup (vom Techniker)

1. GitHub App mit Permission *Contents* Read/Write, installiert nur auf
   `JakobFerdinand/liedertafel`.
2. In den App-Einstellungen **Generate a private key** und die `.pem`-Datei
   herunterladen.
3. Im GitHub Environment `dashboard-prod` setzen: `CMS_GITHUB_CLIENT_ID`
   (Client-ID der App) und das Secret `CMS_GITHUB_APP_PRIVATE_KEY` (gesamter
   Inhalt der `.pem`-Datei).
4. Workflow **Deploy Dashboard Configuration** auf `main` ausführen, siehe
   [infrastructure/README.md](../../infrastructure/README.md).

PR-Vorschauen haben diese Settings nicht; die Verwaltung meldet dort, dass sie
nicht eingerichtet ist, und kann nichts auf `main` schreiben.

### Redakteur-Workflow

1. Im Dashboard anmelden und **Geschichte** oder **Termine** öffnen.
2. Unter Geschichte den Bereich wählen, Eintrag öffnen oder **Neuer Eintrag**.
3. Felder ausfüllen und den Inhalt im Editor bearbeiten; **Quelltext** zeigt das
   Markdown direkt.
4. Bilder: Cursor an die gewünschte Stelle setzen, Bild-Symbol antippen und
   optional angeben, was zu sehen ist. Die Datei landet als
   `Datum_Beschreibung.jpg` (ohne Beschreibung: Titel des Eintrags) in
   `content/history/img`; gleichnamige werden durchnummeriert. Große Fotos werden
   verkleinert. Ein vorhandenes Bild antippen, um es zu ändern, zu ersetzen oder
   zu entfernen. Bilder werden sofort committet, auch ohne Speichern.
5. **Speichern**. Die Website zeigt die Änderung wenige Minuten später.

Nach einer Bearbeitung im Editor kann sich die Markdown-Schreibweise leicht
ändern (z. B. Listenzeichen). Ohne Textänderung bleibt der Inhalt unverändert.

### Troubleshooting

| Meldung | Ursache |
| --- | --- |
| „nicht eingerichtet“ / „Schlüssel ist ungültig“ | App-Settings `GitHubApp__ClientId` / `GitHubApp__PrivateKey` fehlen oder sind falsch |
| „nicht auf dem Repository installiert“ | GitHub App auf dem Repository installieren |
| „GitHub hat die Anfrage abgelehnt (HTTP 401/403)“ | Client-ID und Schlüssel passen nicht zusammen oder *Contents* Write fehlt |
| „inzwischen … geändert“ | Parallele Änderung: neu laden und erneut vornehmen |
