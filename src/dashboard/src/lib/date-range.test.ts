import assert from "node:assert/strict";
import { test } from "node:test";
import { addDays, addMonths, bucketRange, forceGranularity, presetKey, presetRange, rangeError, sessionLink, span, today, type RangeState } from "./date-range.ts";

const now = "2026-12-23";
const range = (start: string, end: string, granularity = "day", compare = false): RangeState => ({ start, end, granularity, compare });

test("today liefert ein Datum im Format YYYY-MM-DD", () => {
	assert.match(today(), /^\d{4}-\d{2}-\d{2}$/);
});

test("addDays und span rechnen über Sommer- und Winterzeitumstellung korrekt", () => {
	assert.equal(addDays("2026-03-28", 1), "2026-03-29");
	assert.equal(addDays("2026-03-29", 1), "2026-03-30");
	assert.equal(addDays("2025-10-25", 2), "2025-10-27");
	assert.equal(span(range("2026-03-29", "2026-03-29")), 1);
	assert.equal(span(range("2026-03-28", "2026-03-30")), 3);
	assert.equal(span(range("2025-10-25", "2025-10-27")), 3);
});

test("addMonths kürzt auf das Monatsende", () => {
	assert.equal(addMonths("2026-03-31", -1), "2026-02-28");
	assert.equal(addMonths("2024-03-31", -1), "2024-02-29");
	assert.equal(addMonths(now, -36), "2023-12-23");
});

test("rangeError prüft Datum, Reihenfolge und Grenzen", () => {
	assert.equal(rangeError(range("2026-12-17", now), false, now), null);
	assert.match(rangeError(range("2026-02-30", now), false, now)!, /gültiges Datum/);
	assert.match(rangeError(range(now, "2026-12-22"), false, now)!, /nicht vor dem Start/);
	assert.match(rangeError(range("2026-12-17", "2026-12-24"), false, now)!, /36 Monate/);
	assert.match(rangeError(range("2026-12-17", now, "month"), false, now)!, /Tag oder Woche/);
});

test("rangeError begrenzt 36 Monate genau am Tag", () => {
	assert.equal(rangeError(range("2023-12-23", "2023-12-23"), false, now), null);
	assert.match(rangeError(range("2023-12-22", "2023-12-22"), false, now)!, /36 Monate/);
});

test("rangeError begrenzt Tage auf 92 und Wochen auf 400 Tage", () => {
	assert.equal(rangeError(range("2026-09-23", now), false, now), null); // 92 Tage
	assert.match(rangeError(range("2026-09-22", now), false, now)!, /92 Tage/);
	assert.equal(rangeError(range("2026-09-22", now, "week"), false, now), null);
	assert.equal(rangeError(range("2025-11-19", now, "week"), false, now), null); // 400 Tage
	assert.match(rangeError(range("2025-11-18", now, "week"), false, now)!, /400 Tage/);
});

test("rangeError für Sitzungen: 92 Tage auch bei Wochen, keine Vorperiodenprüfung", () => {
	const message = rangeError(range("2026-09-22", now, "week"), true, now)!;
	assert.match(message, /92 Tage.*Sitzungen/);
	assert.equal(rangeError(range("2023-12-23", "2024-02-01", "day", true), true, now), null);
});

test("rangeError prüft die Vorperiode gegen die 36 Monate", () => {
	assert.equal(rangeError(range("2023-12-30", "2024-01-05", "day", true), false, now), null);
	assert.match(rangeError(range("2023-12-23", "2023-12-29", "day", true), false, now)!, /Vorperiode/);
	assert.equal(rangeError(range("2023-12-23", "2023-12-29", "day", false), false, now), null);
});

test("presetRange und presetKey sind zueinander passend", () => {
	assert.deepEqual(presetRange("7", false, now), { start: "2026-12-17", end: now, granularity: "day" });
	assert.deepEqual(presetRange("3m", false, now), { start: "2026-09-24", end: now, granularity: "day" });
	assert.deepEqual(presetRange("6m", false, now), { start: "2026-06-24", end: now, granularity: "week" });
	assert.deepEqual(presetRange("6m", true, now), { start: "2026-06-24", end: now });
	for (const key of ["7", "14", "28", "3m", "6m"]) {
		const { start, end } = presetRange(key, false, now);
		assert.equal(presetKey({ start, end }, now), key);
	}
	assert.equal(presetKey({ start: "2026-12-17", end: "2026-12-22" }, now), "custom");
	assert.equal(presetKey({ start: "2026-12-16", end: now }, now), "custom");
});

test("forceGranularity erzwingt Woche nur über 92 Tagen und nicht für Sitzungen", () => {
	assert.deepEqual(forceGranularity(range("2026-09-23", now), false), { granularity: "day", forced: false });
	assert.deepEqual(forceGranularity(range("2026-09-22", now), false), { granularity: "week", forced: true });
	assert.deepEqual(forceGranularity(range("2026-09-22", now, "week"), false), { granularity: "week", forced: false });
	assert.deepEqual(forceGranularity(range("2026-09-22", now), true), { granularity: "day", forced: false });
});

test("bucketRange schneidet Tage und Montagswochen auf den Zeitraum zu", () => {
	// 2026-12-14 ist ein Montag
	const week = range("2026-12-16", "2026-12-23", "week");
	assert.deepEqual(bucketRange(week, "2026-12-14"), { ...week, start: "2026-12-16", end: "2026-12-20" });
	assert.deepEqual(bucketRange(week, "2026-12-21"), { ...week, start: "2026-12-21", end: "2026-12-23" });
	const day = range("2026-12-16", "2026-12-23");
	assert.deepEqual(bucketRange(day, "2026-12-18"), { ...day, start: "2026-12-18", end: "2026-12-18" });
	// Woche über die Zeitumstellung
	const dst = range("2026-03-23", "2026-03-31", "week");
	assert.deepEqual(bucketRange(dst, "2026-03-23"), { ...dst, start: "2026-03-23", end: "2026-03-29" });
});

test("sessionLink übernimmt Zeitraum und Filter", () => {
	assert.equal(sessionLink(range("2026-12-17", now, "day", true), { path: "/a" }), "/sessions?start=2026-12-17&end=2026-12-23&granularity=day&compare=1&path=%2Fa");
});
