import { ContentError, type ContentClient } from "./api.ts";
import {
	changes,
	collections,
	createDraft,
	fileName,
	imageName,
	imageRules,
	isDirty,
	sortItems,
	validate,
	type CollectionId,
	type Draft,
	type ListItem,
} from "./editor.ts";

/**
 * Zustand einer Bearbeitungssitzung. Die Oberfläche legt das Objekt (reaktiv) an und gibt es
 * an `createSession`; die Sitzung verändert es, die Oberfläche liest nur.
 */
export interface SessionState {
	collection: CollectionId;
	items: ListItem[];
	/** null: Liste statt Formular. */
	draft: Draft | null;
	/** Erhöht sich bei jedem Öffnen, damit Formular und Editor neu aufgebaut werden. */
	editorKey: number;
	busy: boolean;
	error: string;
	notice: string;
}

export const initialState = (collection: CollectionId): SessionState => ({
	collection,
	items: [],
	draft: null,
	editorKey: 0,
	busy: false,
	error: "",
	notice: "",
});

export interface SessionDeps {
	client: ContentClient;
	state: SessionState;
	confirm: (message: string) => boolean;
	/** Übernimmt vor dem Speichern Eingaben, die der Editor noch nicht gemeldet hat. */
	flush?: () => void;
}

/**
 * Speichern, Verwerfen, Löschen und Wechseln für einen Bereich. Die Einzeldatei eines Bereichs
 * (`singleton` im Katalog) wird sofort geöffnet und nie angelegt oder gelöscht.
 */
export function createSession({ client, state, confirm, flush }: SessionDeps) {
	const definition = () => collections[state.collection];
	const singleton = () => definition().singleton !== undefined;
	const dirty = () => state.draft !== null && isDirty(state.draft);

	const leaveAllowed = () => !dirty() || confirm("Ungespeicherte Änderungen verwerfen?");

	async function attempt(action: () => Promise<void>) {
		state.busy = true;
		state.error = "";
		state.notice = "";
		try {
			await action();
		} catch (cause) {
			state.error = cause instanceof Error ? cause.message : "Unbekannter Fehler.";
		} finally {
			state.busy = false;
		}
	}

	function open(next: Draft | null) {
		state.draft = next;
		state.editorKey += 1;
	}

	async function show(id: CollectionId) {
		state.collection = id;
		state.items = [];
		open(null);
		const only = collections[id].singleton;
		await attempt(async () => {
			if (only !== undefined) open(createDraft(await client.read(id, only)));
			else state.items = sortItems(await client.list(id));
		});
	}

	return {
		get dirty() {
			return dirty();
		},
		get singleton() {
			return singleton();
		},
		/** Bereich laden, ohne Rückfrage (Start und „Erneut laden“). */
		show,
		/** Bereich wechseln; fragt bei ungespeicherten Änderungen nach. */
		async selectTab(id: CollectionId) {
			if (!state.busy && leaveAllowed()) await show(id);
		},
		async edit(file: string) {
			if (leaveAllowed()) await attempt(async () => open(createDraft(await client.read(state.collection, file))));
		},
		newEntry() {
			if (!singleton()) open(createDraft());
		},
		/** Zurück zur Liste. */
		async close() {
			if (leaveAllowed()) await show(state.collection);
		},
		async save() {
			const current = state.draft;
			if (!current) return;
			flush?.();
			const problems = validate(definition().fields, current.fields);
			if (problems.length) {
				state.error = problems.join(" ");
				return;
			}
			const collection = state.collection;
			await attempt(async () => {
				const change = changes(current);
				const saved =
					current.file && current.sha
						? await client.update(collection, current.file, current.sha, change)
						: await client.create(collection, fileName(collection, current.fields), change.fields, change.body);
				open(createDraft(saved));
				state.notice = "Gespeichert. Die Website zeigt die Änderung in wenigen Minuten.";
			});
		},
		async remove() {
			const current = state.draft;
			if (singleton() || !current?.file || !current.sha || !confirm("Diesen Eintrag wirklich löschen?")) return;
			const collection = state.collection;
			await attempt(async () => {
				await client.remove(collection, current.file!, current.sha!);
				open(null);
				state.items = sortItems(await client.list(collection));
				state.notice = "Eintrag gelöscht.";
			});
		},
	};
}

/** Ein Bild braucht das Datum des Eintrags als Namensanfang. */
export const imageDateValid = (date: string) => /^\d{4}(-\d{2}){0,2}$/.test(date);

/** Lädt ein Bild hoch; ist der Name schon vergeben, wird durchnummeriert. Liefert den gespeicherten Pfad. */
export async function storeImage(
	client: ContentClient,
	entry: { date: string; description: string; title: string; original: string },
	base64: string,
	bytes: number,
): Promise<string> {
	if (bytes > imageRules.maxBytes) throw new Error("Das Bild ist größer als 5 MB.");
	for (let attempt = 1; ; attempt++) {
		try {
			const name = imageName(entry.date, entry.description, entry.title, entry.original, attempt);
			return (await client.uploadImage(name, base64)).path;
		} catch (cause) {
			if (!(cause instanceof ContentError && cause.status === 409) || attempt >= 20) throw cause;
		}
	}
}
