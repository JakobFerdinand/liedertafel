import assert from "node:assert/strict";
import { test } from "node:test";
import { createInMemoryClient } from "./in-memory-client.ts";
import { createSession, initialState, storeImage, type SessionState } from "./session.ts";
import type { CollectionId, ContentDocument } from "./editor.ts";

const entry = (file: string, date: string, title: string): ContentDocument => ({
	file,
	sha: "seed",
	fields: { date, title },
	body: "Text",
});
const outline: ContentDocument = { file: "geschichte.md", sha: "seed", fields: { groups: [{ title: "Anfang", from: 1897 }] }, body: "" };

function setup(collection: CollectionId, answers: boolean[] = []) {
	const memory = createInMemoryClient({
		history: [entry("1906-03-14_gruendung.md", "1906-03-14", "Gründung"), entry("1950_chor.md", "1950", "Chor")],
		"history-groups": [outline],
	});
	const state: SessionState = initialState(collection);
	const questions: string[] = [];
	const session = createSession({
		client: memory.client,
		state,
		confirm: (message) => (questions.push(message), answers.shift() ?? true),
	});
	return { ...memory, state, session, questions };
}

test("show lists entries newest first", async () => {
	const { state, session } = setup("history");
	await session.show("history");
	assert.deepEqual(state.items.map((item) => item.file), ["1950_chor.md", "1906-03-14_gruendung.md"]);
	assert.equal(state.draft, null);
});

test("the outline opens straight away and can neither be created nor deleted", async () => {
	const { state, session, files, questions } = setup("history-groups");
	await session.show("history-groups");
	assert.equal(session.singleton, true);
	assert.equal(state.draft?.file, "geschichte.md");
	await session.remove();
	assert.equal(files.has("history-groups/geschichte.md"), true);
	assert.deepEqual(questions, []);
	session.newEntry();
	assert.equal(state.draft?.file, "geschichte.md");
});

test("saving a new entry creates it under the derived file name", async () => {
	const { state, session, files } = setup("history");
	await session.show("history");
	session.newEntry();
	state.draft!.fields = { date: "2000-01-02", title: "Neu" };
	await session.save();
	assert.equal(state.error, "");
	assert.ok(files.has("history/2000-01-02_neu.md"));
	assert.equal(state.draft?.file, "2000-01-02_neu.md");
	assert.equal(session.dirty, false);
	assert.match(state.notice, /^Gespeichert/);
});

test("saving an existing entry updates it and reports stale versions", async () => {
	const { state, session, client } = setup("history");
	await session.show("history");
	await session.edit("1950_chor.md");
	state.draft!.fields.title = "Gemischter Chor";
	assert.equal(session.dirty, true);
	await client.update("history", "1950_chor.md", "seed", { fields: { title: "Andere" } });
	await session.save();
	assert.match(state.error, /von jemand anderem geändert/);
	assert.equal(session.dirty, true);
});

test("invalid input is not sent", async () => {
	const { state, session, files } = setup("history");
	await session.show("history");
	session.newEntry();
	state.draft!.fields = { date: "gestern" };
	await session.save();
	assert.match(state.error, /Datum muss im Format/);
	assert.match(state.error, /Titel ist ein Pflichtfeld/);
	assert.equal([...files.keys()].filter((id) => id.startsWith("history/")).length, 2);
});

test("flush runs before validation", async () => {
	const memory = createInMemoryClient({ history: [entry("a.md", "1900", "A")] });
	const state = initialState("history");
	let flushed = false;
	const session = createSession({ client: memory.client, state, confirm: () => true, flush: () => (flushed = true) });
	await session.show("history");
	await session.edit("a.md");
	state.draft!.body = "Neu";
	await session.save();
	assert.equal(flushed, true);
	assert.equal(memory.files.get("history/a.md")!.body, "Neu");
});

test("leaving with unsaved changes asks first", async () => {
	const { state, session, questions } = setup("history", [false, true]);
	await session.show("history");
	await session.edit("1950_chor.md");
	state.draft!.fields.title = "X";
	await session.close();
	assert.equal(state.draft?.file, "1950_chor.md");
	await session.selectTab("history-groups");
	assert.equal(state.collection, "history-groups");
	assert.deepEqual(questions, ["Ungespeicherte Änderungen verwerfen?", "Ungespeicherte Änderungen verwerfen?"]);
});

test("deleting asks, then lists the remaining entries", async () => {
	const { state, session, files } = setup("history", [false, true]);
	await session.show("history");
	await session.edit("1950_chor.md");
	await session.remove();
	assert.ok(files.has("history/1950_chor.md"));
	await session.remove();
	assert.equal(state.draft, null);
	assert.deepEqual(state.items.map((item) => item.file), ["1906-03-14_gruendung.md"]);
	assert.equal(state.notice, "Eintrag gelöscht.");
});

test("storing an image numbers duplicate names and enforces the size limit", async () => {
	const { client, images } = setup("history");
	const info = { date: "1906", description: "Chor", title: "T", original: "a.JPG" };
	assert.equal(await storeImage(client, info, "AQID", 3), "./img/1906_Chor.jpg");
	assert.equal(await storeImage(client, info, "AQID", 3), "./img/1906_Chor-2.jpg");
	assert.equal(images.size, 2);
	await assert.rejects(storeImage(client, info, "AQID", 6 * 1024 * 1024), /größer als 5 MB/);
});
