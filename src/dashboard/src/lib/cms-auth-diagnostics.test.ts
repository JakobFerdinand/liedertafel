import assert from "node:assert/strict";
import test from "node:test";
import { cmsAuthProbes, runCmsAuthProbe } from "./cms-auth-diagnostics.ts";

const sha = "a".repeat(40);
const [session, callback, html, json] = cmsAuthProbes;
const respond = (body: string, status = 200, headers: HeadersInit = {}): typeof fetch =>
	async () => new Response(body, { status, headers });

test("callback distinguishes an empty 200 from received HTML and measures UTF-8 bytes", async () => {
	const empty = await runCmsAuthProbe(callback, sha, respond(""));
	assert.equal(empty.status, 200);
	assert.equal(empty.bytes, 0);
	assert.equal(empty.result, "Leere HTTP-Antwort.");
	const body = '<div id="cms-auth-status">Anmeldung läuft…</div><script>"CSRF_DETECTED"</script>';
	const result = await runCmsAuthProbe(callback, sha, respond(body, 200, {
		"Content-Type": "text/html; charset=utf-8", "X-Cms-Auth-Build": `1.0.0+${sha}`,
	}));
	assert.equal(result.bytes, Buffer.byteLength(body));
	assert.equal(result.visibleStatus, true);
	assert.equal(result.expectedError, true);
	assert.equal(result.buildMatchesFrontend, true);
	assert.equal(result.result, "Erwartete HTML-Antwort empfangen.");
});

test("different and missing build headers remain distinguishable", async () => {
	const stale = await runCmsAuthProbe(callback, sha, respond("", 200, { "X-Cms-Auth-Build": `1.0.0+${"b".repeat(40)}` }));
	assert.equal(stale.buildMatchesFrontend, false);
	const missing = await runCmsAuthProbe(callback, sha, respond(""));
	assert.equal(missing.build, null);
	assert.equal(missing.buildMatchesFrontend, null);
});

test("manual redirects and access/server errors are not mistaken for an empty callback", async () => {
	const redirect: typeof fetch = async () => ({ status: 0, type: "opaqueredirect", headers: new Headers(), text: async () => "" }) as Response;
	assert.match((await runCmsAuthProbe(callback, sha, redirect)).result, /Weiterleitung/);
	for (const status of [401, 403, 502]) {
		const result = await runCmsAuthProbe(callback, sha, respond("", status));
		assert.equal(result.status, status);
		assert.match(result.result, status === 502 ? /Gatewayfehler/ : /Zugriff verweigert/);
	}
});

test("session report retains only authentication and CMS role booleans", async () => {
	for (const roles of [["authenticated", "admin"], ["authenticated", "collaborator"], ["authenticated"]]) {
		const result = await runCmsAuthProbe(session, sha, respond(JSON.stringify({ clientPrincipal: {
			userId: "private-user-id", userDetails: "private@example.org", userRoles: roles,
			claims: [{ typ: "token", val: "private-token" }],
		} }), 200, { "Set-Cookie": "private-cookie", "X-Private": "private-header" }));
		assert.equal(result.signedIn, true);
		assert.equal(result.cmsRole, roles.length === 2);
		assert.doesNotMatch(JSON.stringify(result), /private/);
	}
	const anonymous = await runCmsAuthProbe(session, sha, respond('{"clientPrincipal":null}'));
	assert.equal(anonymous.signedIn, false);
	const malformed = await runCmsAuthProbe(session, sha, respond("<html>Login</html>"));
	assert.equal(malformed.signedIn, undefined);
	assert.equal(malformed.result, "Unerwartete Sitzungsantwort.");
});

test("JSON control requires the expected validation error and HTTP 400", async () => {
	const body = JSON.stringify({ error: "Start und Ende sind als Datum (JJJJ-MM-TT) erforderlich." });
	const headers = { "Content-Type": "application/json" };
	const result = await runCmsAuthProbe(json, sha, respond(body, 400, headers));
	assert.equal(result.expectedError, true);
	assert.match(result.result, /Erwartete JSON-Antwort/);
	const wrongStatus = await runCmsAuthProbe(json, sha, respond(body, 200, headers));
	assert.equal(wrongStatus.result, "Unerwartete JSON-Gegenprobe.");
	const doubleEncoded = await runCmsAuthProbe(json, sha, respond(JSON.stringify(body), 400, headers));
	assert.equal(doubleEncoded.expectedError, false);
});

test("HTML control checks its own error and never exposes the body", async () => {
	const body = '<div id="cms-auth-status">private-token</div>UNSUPPORTED_BACKEND';
	const result = await runCmsAuthProbe(html, sha, respond(body, 200, { "Content-Type": "text/html" }));
	assert.equal(result.expectedError, true);
	assert.doesNotMatch(JSON.stringify(result), /private-token/);
	const wrong = await runCmsAuthProbe(callback, sha, respond(body));
	assert.equal(wrong.expectedError, false);
});

test("all probes use fixed same-origin URLs, session credentials, no cache and manual redirects", async () => {
	for (const probe of cmsAuthProbes) {
		await runCmsAuthProbe(probe, sha, async (url, options) => {
			assert.equal(url, probe.path);
			assert.match(String(url), /^\/(?!\/)/);
			assert.equal(options?.credentials, "same-origin");
			assert.equal(options?.cache, "no-store");
			assert.equal(options?.redirect, "manual");
			assert.ok(options?.signal);
			return new Response("");
		});
	}
});

test("network failures and timeouts are reported without exception details", async () => {
	const failure = await runCmsAuthProbe(callback, sha, async () => { throw new Error("private-token"); });
	assert.equal(failure.status, null);
	assert.equal(failure.result, "Netzwerk- oder Browserfehler.");
	assert.doesNotMatch(JSON.stringify(failure), /private-token/);
	const timeout = await runCmsAuthProbe(callback, sha, async (_url, options) => new Promise((_resolve, reject) => {
		options?.signal?.addEventListener("abort", () => reject(new Error("private-token")), { once: true });
	}), 5);
	assert.equal(timeout.result, "Zeitlimit überschritten.");
});

test("callback entry is checked as static HTML, separately from the token exchange API", async () => {
	const bridge = cmsAuthProbes.find((probe) => probe.kind === "bridge")!;
	const result = await runCmsAuthProbe(bridge, sha, respond('<main id="cms-callback-bridge">Anmeldung wird fortgesetzt…</main>', 200, { "Content-Type": "text/html" }));
	assert.equal(result.callbackBridge, true);
	assert.equal(result.build, null);
	assert.match(result.result, /Statischer Callback empfangen/);
	const wrong = await runCmsAuthProbe(bridge, sha, respond('<div id="cms-auth-status">UNSUPPORTED_BACKEND</div>', 200, { "Content-Type": "text/html" }));
	assert.equal(wrong.callbackBridge, false);
	assert.match(wrong.result, /Rewrite-Regel prüfen/);
});
