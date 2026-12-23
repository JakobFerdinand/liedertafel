import catalog from "./catalog.json" with { type: "json" };

export type CollectionId = keyof typeof catalog;
export type Value = string | number | boolean | null | Value[] | { [key: string]: Value };
export type Fields = Record<string, Value>;
export interface Field {
	name: string;
	label: string;
	type: string;
	required: boolean;
	/** false: kein Eingabefeld im Editor, ein gespeicherter Wert bleibt erhalten. */
	editable?: boolean;
	/** "date": Datumsauswahl statt Textfeld; der Wert bleibt ein String yyyy-mm-dd. */
	input?: string;
	pattern?: string;
	message?: string;
	fields?: Field[];
}
/** Bildordner der Chronik; Pfade, Anzeige-Adresse und Größenlimit stehen nur im Katalog. */
export interface ImageRules {
	directory: string;
	/** Pfadpräfix, wie ein Bild im Markdown gespeichert wird. */
	stored: string;
	/** Adresse, unter der der Editor ein gespeichertes Bild anzeigt. */
	display: string;
	maxBytes: number;
}
export interface Collection {
	label: string;
	directory: string;
	/** Einzige Datei dieses Bereichs: wird nur bearbeitet, nie angelegt oder gelöscht. */
	singleton?: string;
	/** Bereiche mit Bildern im Eintrag. */
	images?: ImageRules;
	fields: Field[];
}
export interface ContentDocument {
	file: string;
	sha: string;
	fields: Fields;
	body: string;
}
export interface ListItem {
	file: string;
	sha: string;
	fields: Fields;
	error?: string | null;
}
export interface Draft {
	/** null, solange der Eintrag noch nicht gespeichert ist. */
	file: string | null;
	sha: string | null;
	original: { fields: Fields; body: string };
	fields: Fields;
	body: string;
}

export const collections: Record<CollectionId, Collection> = catalog;

const copy = <T>(value: T): T => JSON.parse(JSON.stringify(value)) as T;
const isEmpty = (value: Value | undefined) => value === undefined || value === null || value === "";

export function createDraft(document?: ContentDocument): Draft {
	const fields = document?.fields ?? {};
	const body = document?.body ?? "";
	return {
		file: document?.file ?? null,
		sha: document?.sha ?? null,
		original: { fields: copy(fields), body },
		fields: copy(fields),
		body,
	};
}

/** Nur geänderte Felder und nur ein geänderter Inhalt; null entfernt ein Feld. */
export function changes(draft: Draft): { fields: Fields; body?: string } {
	const fields: Fields = {};
	for (const key of new Set([...Object.keys(draft.original.fields), ...Object.keys(draft.fields)])) {
		const before = draft.original.fields[key];
		const after = draft.fields[key];
		if (isEmpty(before) && isEmpty(after)) continue;
		if (JSON.stringify(before) !== JSON.stringify(after)) fields[key] = isEmpty(after) ? null : (after as Value);
	}
	return draft.body === draft.original.body ? { fields } : { fields, body: draft.body };
}

export function isDirty(draft: Draft): boolean {
	const changed = changes(draft);
	return Object.keys(changed.fields).length > 0 || changed.body !== undefined;
}

export function validate(fields: Field[], values: Fields): string[] {
	const errors: string[] = [];
	for (const field of fields) {
		const value = values[field.name];
		if (isEmpty(value)) {
			if (field.required) errors.push(`${field.label} ist ein Pflichtfeld.`);
		} else if (field.type === "string") {
			if (typeof value !== "string") errors.push(`${field.label} muss ein Text sein.`);
			else if (field.pattern && !new RegExp(field.pattern).test(value))
				errors.push(field.message ?? `${field.label} hat ein ungültiges Format.`);
		} else if (field.type === "integer") {
			if (!Number.isInteger(value)) errors.push(`${field.label} muss eine ganze Zahl sein.`);
		} else if (field.type === "list") {
			if (!Array.isArray(value)) errors.push(`${field.label} muss eine Liste sein.`);
			else
				value.forEach((item, index) => {
					for (const error of validate(field.fields ?? [], item as Fields))
						errors.push(`${field.label} ${index + 1}: ${error}`);
				});
		}
	}
	return errors;
}

function slug(text: string): string {
	return text
		.normalize("NFC")
		.toLowerCase()
		.replace(/[^\p{L}\p{N}]+/gu, "-")
		.replace(/^-+|-+$/g, "")
		.slice(0, 80)
		.replace(/-+$/, "");
}

const transliterate = (text: string) =>
	text.replace(/ä/g, "ae").replace(/ö/g, "oe").replace(/ü/g, "ue").replace(/ß/g, "ss");

/** Bisherige Namensbildung: Geschichte `datum_titel.md`, Termine `datum-name.md` ohne Umlaute. */
export function fileName(collection: CollectionId, fields: Fields): string {
	const date = String(fields.date ?? "");
	if (collection === "events") return `${date}-${transliterate(slug(String(fields.name ?? "")))}.md`;
	return `${date}_${slug(String(fields.title ?? ""))}.md`;
}

const fileSlug = (text: string) =>
	transliterate(text.normalize("NFC").replace(/Ä/g, "Ae").replace(/Ö/g, "Oe").replace(/Ü/g, "Ue"))
		.replace(/[^\p{L}\p{N}]+/gu, "-")
		.replace(/^-+/, "")
		.slice(0, 80)
		.replace(/-+$/, "");

/**
 * Bisheriges Schema im Bildordner: `Eintragsdatum_Beschreibung.ext`. Ohne Beschreibung dient der
 * Titel des Eintrags; `attempt` nummeriert gleichnamige Bilder durch.
 */
export function imageName(date: string, description: string, title: string, original: string, attempt = 1): string {
	const dot = original.lastIndexOf(".");
	const extension = dot > 0 ? original.slice(dot).toLowerCase() : "";
	const stem = fileSlug(description) || fileSlug(title) || "Bild";
	return `${date}_${stem}${attempt > 1 ? `-${attempt}` : ""}${extension}`;
}

/** Neueste zuerst; Teildaten wie `1938` sortieren als Text richtig ein. */
export function sortItems(items: ListItem[]): ListItem[] {
	return [...items].sort(
		(a, b) => String(b.fields.date ?? "").localeCompare(String(a.fields.date ?? "")) || a.file.localeCompare(b.file),
	);
}

export const imageRules: ImageRules = collections.history.images!;

/** Relative Bildpfade werden nur für die Anzeige im Editor auf GitHub umgebogen. */
export const toDisplayMarkdown = (markdown: string) =>
	markdown.replaceAll(`](${imageRules.stored}`, `](${imageRules.display}`);
export const toStoredMarkdown = (markdown: string) =>
	markdown
		.replaceAll(`](${imageRules.display}`, `](${imageRules.stored}`)
		// Leere Absätze am Ende (z. B. hinter einem eingefügten Bild) nicht speichern.
		.replace(/(?:\s*<br \/>)+\s*$/, "\n");

/**
 * Der WYSIWYG-Editor normalisiert Markdown beim Laden. Solange nichts editiert wurde (Ausgabe
 * gleich der Ausgangsausgabe), bleibt der gespeicherte Text unverändert.
 */
export function editedBody(source: string, baseline: string, current: string): string {
	return current === baseline ? source : toStoredMarkdown(current);
}
