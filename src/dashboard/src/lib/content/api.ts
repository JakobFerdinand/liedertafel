import type { CollectionId, ContentDocument, ListItem, Fields } from "./editor.ts";

export class ContentError extends Error {
	readonly status: number;
	constructor(message: string, status = 0) {
		super(message);
		this.status = status;
	}
}

async function call<T>(url: string, method = "GET", body?: unknown): Promise<T> {
	let response: Response;
	try {
		response = await fetch(url, {
			method,
			cache: "no-store",
			headers: body === undefined ? undefined : { "Content-Type": "application/json" },
			body: body === undefined ? undefined : JSON.stringify(body),
		});
	} catch {
		throw new ContentError("Keine Verbindung. Bitte Netzwerk prüfen und erneut versuchen.");
	}
	const data = response.headers.get("Content-Type")?.includes("application/json")
		? await response.json().catch(() => null)
		: null;
	if (!response.ok || data === null)
		throw new ContentError(
			data?.error ?? "Die Anfrage ist fehlgeschlagen. Bitte die Seite neu laden und erneut anmelden.",
			response.status,
		);
	return data as T;
}

const url = (collection: CollectionId, file?: string) =>
	`/api/content/${collection}${file ? `/${encodeURIComponent(file)}` : ""}`;

export const listContent = async (collection: CollectionId) =>
	(await call<{ items: ListItem[] }>(url(collection))).items;
export const readContent = (collection: CollectionId, file: string) => call<ContentDocument>(url(collection, file));
export const createContent = (collection: CollectionId, file: string, fields: Fields, body?: string) =>
	call<ContentDocument>(url(collection), "POST", { file, fields, body });
export const updateContent = (
	collection: CollectionId,
	file: string,
	sha: string,
	change: { fields: Fields; body?: string },
) => call<ContentDocument>(url(collection, file), "PUT", { sha, ...change });
export const deleteContent = (collection: CollectionId, file: string, sha: string) =>
	call<{ deleted: string }>(url(collection, file), "DELETE", { sha });
export const uploadImage = (name: string, contentBase64: string) =>
	call<{ path: string }>("/api/content-images", "POST", { name, contentBase64 });

/** Die Schnittstelle zum Inhalts-Backend; Tests setzen einen In-Memory-Ersatz ein. */
export interface ContentClient {
	list(collection: CollectionId): Promise<ListItem[]>;
	read(collection: CollectionId, file: string): Promise<ContentDocument>;
	create(collection: CollectionId, file: string, fields: Fields, body?: string): Promise<ContentDocument>;
	update(
		collection: CollectionId,
		file: string,
		sha: string,
		change: { fields: Fields; body?: string },
	): Promise<ContentDocument>;
	remove(collection: CollectionId, file: string, sha: string): Promise<unknown>;
	uploadImage(name: string, contentBase64: string): Promise<{ path: string }>;
}

export const contentClient: ContentClient = {
	list: listContent,
	read: readContent,
	create: createContent,
	update: updateContent,
	remove: deleteContent,
	uploadImage,
};
