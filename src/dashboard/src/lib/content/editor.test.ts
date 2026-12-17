import assert from "node:assert/strict";
import { test } from "node:test";
import {
	changes,
	collections,
	createDraft,
	editedBody,
	fileName,
	imageName,
	isDirty,
	sortItems,
	toDisplayMarkdown,
	toStoredMarkdown,
	validate,
} from "./editor.ts";

const document = { file: "a.md", sha: "1", fields: { date: "1938", title: "Alt", subtitle: "U", legacy: ["x"] }, body: "Text\n" };

test("only edited fields and body are sent", () => {
	const draft = createDraft(document);
	assert.equal(isDirty(draft), false);
	draft.fields.title = "Neu";
	draft.fields.subtitle = "";
	assert.deepEqual(changes(draft), { fields: { title: "Neu", subtitle: null } });
	draft.body = "Anders";
	assert.equal(changes(draft).body, "Anders");
});

test("reverting an edit leaves the draft clean", () => {
	const draft = createDraft(document);
	draft.fields.title = "Neu";
	draft.fields.title = "Alt";
	draft.fields.neu = "";
	assert.equal(isDirty(draft), false);
});

test("history dates may be partial, event dates may not", () => {
	for (const date of ["1938", "1986-05", "1906-03-14"])
		assert.deepEqual(validate(collections.history.fields, { date, title: "T" }), []);
	assert.equal(validate(collections.history.fields, { date: "Mai 1906", title: "T" }).length, 1);
	assert.equal(validate(collections.events.fields, { date: "2026", name: "N", location: "O" }).length, 1);
});

test("outline entries need a title and a whole year", () => {
	const errors = validate(collections["history-groups"].fields, { groups: [{ title: "", from: 1.5 }] });
	assert.equal(errors.length, 2);
});

test("new file names follow the existing conventions", () => {
	assert.equal(
		fileName("history", { date: "1935", title: "Eine besondere Sängerhochzeit!" }),
		"1935_eine-besondere-sängerhochzeit.md",
	);
	assert.equal(fileName("events", { date: "2026-08-29", name: "Jubiläumsfest „120 Jahre“" }), "2026-08-29-jubilaeumsfest-120-jahre.md");
});

test("image names follow the existing scheme date_description", () => {
	assert.equal(imageName("1955-10-07", "Vereinsfahne", "Fahnenweihe", "IMG_1.JPG"), "1955-10-07_Vereinsfahne.jpg");
	assert.equal(imageName("1906", "Männer & Fahne", "T", "image.jpg"), "1906_Maenner-Fahne.jpg");
	assert.equal(imageName("1927-06-26", "  ", "Das Burgfest", "image.png"), "1927-06-26_Das-Burgfest.png");
	assert.equal(imageName("1927-06-26", "", "Das Burgfest", "image.png", 2), "1927-06-26_Das-Burgfest-2.png");
});

test("entries are sorted newest first", () => {
	const item = (date: string) => ({ file: date, sha: "", fields: { date } });
	assert.deepEqual(
		sortItems([item("1906-03-14"), item("2007"), item("1938")]).map((entry) => entry.file),
		["2007", "1938", "1906-03-14"],
	);
});

test("image paths are rewritten for display only and untouched text stays as stored", () => {
	const stored = "![Foto](./img/a.jpg)\n";
	assert.equal(toStoredMarkdown(toDisplayMarkdown(stored)), stored);
	assert.equal(editedBody("a\nb", "a b", "a b"), "a\nb");
	assert.equal(toStoredMarkdown("Text\n\n<br />\n"), "Text\n");
	assert.equal(editedBody("a", "a", toDisplayMarkdown(stored)), stored);
});
