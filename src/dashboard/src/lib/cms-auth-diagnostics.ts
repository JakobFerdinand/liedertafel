export const cmsAuthProbes = [
	{ name: "Sitzung", path: "/.auth/me", kind: "session" },
	{ name: "Callback-API", path: "/api/cms-auth/complete?oauth_code=test&state=wrong", kind: "callback" },
	{ name: "HTML-Gegenprobe", path: "/api/cms-auth?provider=gitlab", kind: "html" },
	{ name: "JSON-Gegenprobe", path: "/api/pageviews/stats?start=invalid&end=invalid", kind: "json" },
	{ name: "Statischer Callback-Eingang", path: "/api/cms-auth/callback?code=test&state=wrong", kind: "bridge" },
	{ name: "HTML-Gegenprobe mit reserviertem code", path: "/api/cms-auth?provider=gitlab&code=test", kind: "html" },
] as const;

type Probe = (typeof cmsAuthProbes)[number];
type ProbeResult = {
	name: string;
	path: string;
	status: number | null;
	responseType: string | null;
	contentType: string | null;
	build: string | null;
	buildMatchesFrontend: boolean | null;
	bytes: number | null;
	result: string;
	signedIn?: boolean;
	cmsRole?: boolean;
	visibleStatus?: boolean;
	expectedError?: boolean;
	callbackBridge?: boolean;
};

function parseJson(body: string): unknown {
	try { return JSON.parse(body); } catch { return null; }
}

function isObject(value: unknown): value is Record<string, unknown> {
	return value !== null && typeof value === "object" && !Array.isArray(value);
}

// Only report allowlisted metadata and booleans. Never return response bodies,
// principal details, cookies, tokens, redirect URLs or exception messages.
export async function runCmsAuthProbe(
	probe: Probe,
	frontendBuild: string,
	fetcher: typeof fetch = fetch,
	timeoutMs = 15_000,
): Promise<ProbeResult> {
	const result: ProbeResult = {
		name: probe.name, path: probe.path, status: null, responseType: null,
		contentType: null, build: null, buildMatchesFrontend: null, bytes: null, result: "",
	};
	const controller = new AbortController();
	const timeout = setTimeout(() => controller.abort(), timeoutMs);
	try {
		const response = await fetcher(probe.path, {
			credentials: "same-origin", cache: "no-store", redirect: "manual", signal: controller.signal,
		});
		result.status = response.status;
		result.responseType = response.type;
		result.contentType = response.headers.get("Content-Type");
		result.build = response.headers.get("X-Cms-Auth-Build");
		if (result.build && /^[0-9a-f]{40}$/i.test(frontendBuild)) {
			result.buildMatchesFrontend = result.build.endsWith(`+${frontendBuild}`);
		}
		const body = await response.text();
		result.bytes = new TextEncoder().encode(body).length;
		if (response.type === "opaqueredirect") {
			result.result = "Weiterleitung: Ziel im Browser verborgen. Sitzung und Routing prüfen.";
		} else if (response.status === 401 || response.status === 403) {
			result.result = "Zugriff verweigert. Sitzung und Rollen prüfen.";
		} else if (response.status >= 500) {
			result.result = "Server- oder Gatewayfehler.";
		} else if (result.bytes === 0) {
			result.result = "Leere HTTP-Antwort.";
		} else if (probe.kind === "bridge") {
			result.callbackBridge = body.includes('id="cms-callback-bridge"');
			result.result = response.status === 200 && result.contentType?.includes("text/html") && result.callbackBridge
				? "Statischer Callback empfangen. Browser-Weiterleitung separat testen."
				: "Statischer Callback fehlt. Rewrite-Regel prüfen.";
		} else if (probe.kind === "session") {
			const data = parseJson(body);
			if (response.status === 200 && isObject(data) && data.clientPrincipal === null) {
				result.signedIn = false;
				result.cmsRole = false;
				result.result = "Keine angemeldete Sitzung auf dieser Domain.";
			} else if (response.status === 200 && isObject(data) && isObject(data.clientPrincipal)
				&& Array.isArray(data.clientPrincipal.userRoles)) {
				result.signedIn = true;
				result.cmsRole = data.clientPrincipal.userRoles.some((role) => role === "admin" || role === "collaborator");
				result.result = result.cmsRole ? "Sitzung mit CMS-Rolle vorhanden." : "Angemeldet, aber CMS-Rolle fehlt.";
			} else {
				result.result = "Unerwartete Sitzungsantwort.";
			}
		} else if (probe.kind === "json") {
			const data = parseJson(body);
			result.expectedError = isObject(data) && data.error === "Start und Ende sind als Datum (JJJJ-MM-TT) erforderlich.";
			result.result = response.status === 400 && result.contentType?.includes("application/json") && result.expectedError
				? "Erwartete JSON-Antwort empfangen (400 ist hier korrekt)." : "Unerwartete JSON-Gegenprobe.";
		} else {
			result.visibleStatus = body.includes('id="cms-auth-status"');
			result.expectedError = body.includes(probe.kind === "callback" ? "CSRF_DETECTED" : "UNSUPPORTED_BACKEND");
			result.result = response.status === 200 && result.contentType?.includes("text/html") && result.visibleStatus && result.expectedError
				? "Erwartete HTML-Antwort empfangen." : "Unerwartete HTML-Antwort oder fehlender Statustext.";
		}
	} catch {
		result.result = controller.signal.aborted ? "Zeitlimit überschritten." : "Netzwerk- oder Browserfehler.";
	} finally {
		clearTimeout(timeout);
	}
	return result;
}
