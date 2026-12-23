import assert from "node:assert/strict";
import { test } from "node:test";
import { ApiError } from "./api-client.ts";
import type { SessionDetail, SessionResponse } from "./contract.ts";
import { addDays, today } from "./date-range.ts";
import { createSessions, detailLink, type SessionsApi } from "./sessions-navigation.ts";

const end = today();
const start = addDays(end, -6);
const base = `start=${start}&end=${end}&granularity=day&compare=0`;

function page(refs: string[], nextCursor: string | null): SessionResponse {
	return { items: refs.map((sessionRef) => ({ sessionRef })), nextCursor } as unknown as SessionResponse;
}
const detail = { sessionId: "s" } as unknown as SessionDetail;

function harness(search: string) {
	const calls: string[] = [];
	const writes: string[] = [];
	const listeners: (() => void)[] = [];
	let listResults: (SessionResponse | Error)[] = [];
	let detailResult: SessionDetail | Error = detail;
	const api: SessionsApi = {
		list: async (params) => { calls.push(`list ${params}`); const next = listResults.shift()!; if (next instanceof Error) throw next; return next; },
		detail: async (ref, range) => { calls.push(`detail ${ref} ${range.start}..${range.end}`); if (detailResult instanceof Error) throw detailResult; return detailResult; }
	};
	const sessions = createSessions({
		api,
		write: (params) => writes.push(params.toString()),
		window: { search, addEventListener: (_t, l) => listeners.push(l), removeEventListener: () => {} }
	});
	const settle = () => new Promise<void>((done) => { setTimeout(done, 0); });
	return { sessions, calls, writes, settle, setLists: (...r: (SessionResponse | Error)[]) => { listResults = r; }, setDetail: (r: SessionDetail | Error) => { detailResult = r; } };
}

test("connect loads the list; showMore appends the next page with the cursor", async () => {
	const h = harness(base);
	h.setLists(page(["a", "b"], "c1"), page(["c"], null));
	h.sessions.connect();
	await h.settle();
	assert.deepEqual(h.sessions.read().data?.list?.items.map((i) => i.sessionRef), ["a", "b"]);
	h.sessions.showMore();
	await h.settle();
	const view = h.sessions.read();
	assert.deepEqual(view.data?.list?.items.map((i) => i.sessionRef), ["a", "b", "c"]);
	assert.equal(view.data?.list?.nextCursor, null);
	assert.equal(view.params.get("cursor"), "c1");
	assert.match(h.calls[1], /cursor=c1/);
	h.sessions.showMore();
	assert.equal(h.calls.length, 2);
});

test("a session parameter loads the detail and the back link drops session and cursor", async () => {
	const h = harness(`${base}&path=%2Fa&session=ref%2F1&cursor=x`);
	h.sessions.connect();
	await h.settle();
	assert.equal(h.calls[0], `detail ref/1 ${start}..${end}`);
	assert.deepEqual(h.sessions.read().data, { list: null, detail });
	assert.equal(h.sessions.backLink(), `/sessions?${base}&path=%2Fa`);
});

test("detailLink adds the session reference to the shown parameters", () => {
	assert.equal(detailLink(new URLSearchParams("path=%2Fa&cursor=x"), "r 1"), "/sessions?path=%2Fa&cursor=x&session=r+1");
});

test("an expired reference restarts the search without session and cursor", async () => {
	const h = harness(`${base}&path=%2Fa&session=old&cursor=x`);
	h.setDetail(new ApiError("expired", "Der Zeitraum ist abgelaufen."));
	h.sessions.connect();
	await h.settle();
	assert.equal(h.sessions.read().failed, "expired");
	h.setLists(page(["n"], null));
	h.sessions.retry();
	await h.settle();
	const view = h.sessions.read();
	assert.equal(view.error, null);
	assert.equal(view.params.has("session"), false);
	assert.equal(view.params.has("cursor"), false);
	assert.equal(view.params.get("path"), "/a");
	assert.equal(view.data?.list?.items[0].sessionRef, "n");
	assert.equal(h.writes.at(-1), `${base}&path=%2Fa`);
});

test("retry after another failure repeats the same request", async () => {
	const h = harness(`${base}&session=s1`);
	h.setDetail(new Error("kaputt"));
	h.sessions.connect();
	await h.settle();
	assert.equal(h.sessions.read().failed, null);
	h.setDetail(detail);
	h.sessions.retry();
	await h.settle();
	assert.equal(h.calls.at(-1), `detail s1 ${start}..${end}`);
	assert.equal(h.sessions.read().error, null);
});

test("changing the range keeps the filters and drops session and cursor; changing filters keeps the range", async () => {
	const h = harness(`${base}&path=%2Fa&session=s1&cursor=x`);
	h.setDetail(detail);
	h.sessions.connect();
	await h.settle();
	const newStart = addDays(end, -2);
	h.setLists(page(["a"], null), page(["b"], null));
	h.sessions.changeRange({ start: newStart, end, granularity: "day", compare: false });
	await h.settle();
	let params = h.sessions.read().params;
	assert.equal(params.get("start"), newStart);
	assert.equal(params.get("path"), "/a");
	assert.equal(params.has("session"), false);
	assert.equal(params.has("cursor"), false);
	h.sessions.changeFilters(new URLSearchParams("device=phone"));
	await h.settle();
	params = h.sessions.read().params;
	assert.equal(params.get("device"), "phone");
	assert.equal(params.has("path"), false);
	assert.equal(params.get("start"), newStart);
});
