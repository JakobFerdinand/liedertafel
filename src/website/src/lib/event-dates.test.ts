import assert from "node:assert/strict";
import { test } from "node:test";
import { isUpcoming, todayISO } from "./event-dates.ts";

// Die Filterlogik läuft zweimal: serverseitig beim Build (statische Liste)
// und clientseitig beim Laden, damit ein älterer Build keine vergangenen
// Termine mehr anzeigt.

test("todayISO bildet den Kalendertag von now in lokaler Zeit ab", () => {
	assert.equal(todayISO(new Date(2026, 11, 14)), "2026-12-14");
	assert.equal(todayISO(new Date(2027, 0, 2)), "2027-01-02");
	assert.equal(todayISO(new Date(2026, 2, 5)), "2026-03-05");
});

test("isUpcoming behält heute und zukünftige Tage", () => {
	assert.equal(isUpcoming("2026-12-14", "2026-12-14"), true);
	assert.equal(isUpcoming("2026-12-15", "2026-12-14"), true);
	assert.equal(isUpcoming("2027-04-04", "2026-12-14"), true);
});

test("isUpcoming filtert vergangene Tage heraus", () => {
	assert.equal(isUpcoming("2026-12-13", "2026-12-14"), false);
	assert.equal(isUpcoming("2026-01-01", "2026-12-14"), false);
	assert.equal(isUpcoming("", "2026-12-14"), false);
});
