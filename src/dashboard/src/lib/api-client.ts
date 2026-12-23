export type ErrorKind = "network" | "unauthorized" | "invalid-range" | "server" | "expired";
export class ApiError extends Error {
	kind: ErrorKind;
	constructor(kind: ErrorKind, message: string) { super(message); this.kind = kind; }
}

export async function get<T>(url: string, guard: (v: unknown) => v is T, signal: AbortSignal): Promise<T> {
	for (let attempt = 0; ; attempt++) {
		try {
			const response = await fetch(url, { signal, cache: "no-store", headers: { Accept: "application/json" } });
			if (response.status === 401 || (response.redirected && (response.url.includes("/.auth/") || !response.headers.get("content-type")?.includes("application/json")))) {
				window.location.assign(`/.auth/login/github?post_login_redirect_uri=${encodeURIComponent(window.location.pathname + window.location.search)}`);
				throw new ApiError("unauthorized", "Bitte erneut anmelden.");
			}
			if (response.status === 403) throw new ApiError("unauthorized", "Für dieses Dashboard ist die Rolle admin oder collaborator erforderlich.");
			if (!response.ok) {
				const body = await response.json().catch(() => null);
				throw new ApiError(response.status === 400 ? "invalid-range" : response.status === 410 ? "expired" : "server", typeof body?.error === "string" ? body.error : "Daten konnten nicht geladen werden. Bitte erneut versuchen.");
			}
			const data: unknown = await response.json();
			if (!guard(data)) throw new ApiError("server", "Die Antwort hat ein unerwartetes Format. Bitte neu laden.");
			return data;
		} catch (error) {
			if (signal.aborted) throw error;
			const failure = error instanceof ApiError ? error : new ApiError("network", "Die Verbindung ist unterbrochen. Bitte erneut versuchen.");
			if (attempt === 0 && (failure.kind === "network" || failure.kind === "server")) continue;
			throw failure;
		}
	}
}
