import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { isSessionDetail, isSessions, isStats } from "./contract.ts";

// The same files tests/dashboard-api/Program.cs checks the C# endpoint output against.
const fixture = (name: string) => JSON.parse(readFileSync(new URL(`../../../../tests/dashboard-api/contract/${name}`, import.meta.url), "utf8"));
const clone = <T>(value: T): T => structuredClone(value);

test("guards accept the committed endpoint fixtures", () => {
	assert.ok(isStats(fixture("stats.json")));
	assert.ok(isSessions(fixture("sessions.json")));
	assert.ok(isSessions(fixture("sessions-next.json")));
	assert.ok(isSessionDetail(fixture("detail.json")));
});

test("stats may omit the comparison period", () => {
	const stats = fixture("stats.json");
	stats.previous = null;
	assert.ok(isStats(stats));
});

test("stats guard rejects missing, mistyped and renamed fields", () => {
	const stats = fixture("stats.json");
	for (const mutate of [
		(s: any) => { delete s.current.sessions; },
		(s: any) => { s.current.total = "7"; },
		(s: any) => { s.current.total = -1; },
		(s: any) => { s.current.series[0].bucketStart = "2026-12-17T00:00:00Z"; },
		(s: any) => { s.current.topPaths[0] = { url: "/", count: 1 }; },
		(s: any) => { s.current.visitorSeries[0].partial = 1; },
		(s: any) => { s.granularity = "month"; },
		(s: any) => { s.range.timezone = "UTC"; },
		(s: any) => { delete s.previous; },
	]) {
		const broken = clone(stats);
		mutate(broken);
		assert.equal(isStats(broken), false);
	}
});

test("session guards reject missing and mistyped fields", () => {
	for (const mutate of [
		(s: any) => { s.items[0].sessionRef = 3; },
		(s: any) => { delete s.nextCursor; },
		(s: any) => { s.items[0].originHosts = "example.com"; },
		(s: any) => { s.items[0].firstSeen = "not a time"; },
	]) {
		const broken = clone(fixture("sessions.json"));
		mutate(broken);
		assert.equal(isSessions(broken), false);
	}
	for (const mutate of [
		(d: any) => { delete d.possiblyTruncatedStart; },
		(d: any) => { d.events[0].gapSeconds = "1"; },
		(d: any) => { d.events[0].viewportWidth = null; },
	]) {
		const broken = clone(fixture("detail.json"));
		mutate(broken);
		assert.equal(isSessionDetail(broken), false);
	}
});
