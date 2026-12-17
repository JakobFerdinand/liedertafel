import assert from "node:assert/strict";
import { test } from "node:test";
import type { ListItem } from "./content/editor.ts";
import { nextEvent } from "./landing.ts";

const item = (file: string, date: unknown, error?: string): ListItem => ({
	file,
	sha: file,
	fields: { date: date as string, name: file },
	error,
});

test("nextEvent wählt den frühesten Termin ab heute", () => {
	const items = [item("c.md", "2027-03-01"), item("a.md", "2026-12-20"), item("b.md", "2026-12-24")];
	assert.equal(nextEvent(items, "2026-12-17")?.file, "a.md");
});

test("nextEvent schließt den heutigen Tag ein und ignoriert Vergangenes", () => {
	const items = [item("alt.md", "2026-12-16"), item("heute.md", "2026-12-17")];
	assert.equal(nextEvent(items, "2026-12-17")?.file, "heute.md");
});

test("nextEvent überspringt Einträge ohne Datum oder mit Lesefehler", () => {
	const items = [item("kaputt.md", "2026-12-18", "Frontmatter ungültig"), item("leer.md", undefined), item("ok.md", "2026-12-30")];
	assert.equal(nextEvent(items, "2026-12-17")?.file, "ok.md");
});

test("nextEvent liefert null ohne kommenden Termin", () => {
	assert.equal(nextEvent([], "2026-12-17"), null);
	assert.equal(nextEvent([item("alt.md", "2025-05-01")], "2026-12-17"), null);
});
