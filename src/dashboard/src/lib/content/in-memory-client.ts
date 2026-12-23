import { ContentError, type ContentClient } from "./api.ts";
import { collections, type CollectionId, type ContentDocument } from "./editor.ts";

/** In-Memory-Ersatz für `ContentClient`; bildet die Regeln des Endpunkts nach (sha, Duplikate, Einzeldatei). */
export function createInMemoryClient(seed: Partial<Record<CollectionId, ContentDocument[]>> = {}) {
	const files = new Map<string, ContentDocument>();
	const images = new Map<string, string>();
	let version = 0;
	const key = (collection: CollectionId, file: string) => `${collection}/${file}`;
	const stamp = (document: Omit<ContentDocument, "sha">): ContentDocument => ({ ...document, sha: `sha${++version}` });
	for (const [collection, documents] of Object.entries(seed))
		for (const document of documents) files.set(key(collection as CollectionId, document.file), structuredClone(document));

	const find = (collection: CollectionId, file: string) => {
		const found = files.get(key(collection, file));
		if (!found) throw new ContentError("Der Eintrag wurde nicht gefunden.", 404);
		return found;
	};
	const mutable = (collection: CollectionId) => {
		if (collections[collection].singleton !== undefined) throw new ContentError("Die Gliederung kann nur bearbeitet werden.", 405);
	};

	const client: ContentClient = {
		async list(collection) {
			return [...files.entries()]
				.filter(([id]) => id.startsWith(`${collection}/`))
				.map(([, { file, sha, fields }]) => ({ file, sha, fields: structuredClone(fields) }));
		},
		async read(collection, file) {
			return structuredClone(find(collection, file));
		},
		async create(collection, file, fields, body = "") {
			mutable(collection);
			if (files.has(key(collection, file))) throw new ContentError("Es gibt bereits einen Eintrag mit diesem Datum und Titel.", 409);
			const document = stamp({ file, fields: structuredClone(fields), body });
			files.set(key(collection, file), document);
			return structuredClone(document);
		},
		async update(collection, file, sha, change) {
			const stored = find(collection, file);
			if (stored.sha !== sha) throw new ContentError("Der Eintrag wurde inzwischen von jemand anderem geändert.", 409);
			const fields = { ...stored.fields };
			for (const [name, value] of Object.entries(change.fields)) {
				if (value === null) delete fields[name];
				else fields[name] = structuredClone(value);
			}
			const document = stamp({ file, fields, body: change.body ?? stored.body });
			files.set(key(collection, file), document);
			return structuredClone(document);
		},
		async remove(collection, file, sha) {
			mutable(collection);
			if (find(collection, file).sha !== sha) throw new ContentError("Der Eintrag wurde inzwischen geändert.", 409);
			files.delete(key(collection, file));
			return { deleted: file };
		},
		async uploadImage(name, contentBase64) {
			if (images.has(name)) throw new ContentError("Ein Bild mit diesem Namen existiert bereits.", 409);
			images.set(name, contentBase64);
			return { path: `./img/${name}` };
		},
	};
	return { client, files, images };
}
