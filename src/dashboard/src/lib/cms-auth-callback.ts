// GitHub sends code, but the SWA managed API proxy reserves that query name.
// Navigate in the same popup to preserve window.opener for Sveltia's handshake.
export function cmsCallbackTarget(search: string): string {
	const source = new URLSearchParams(search);
	const codes = source.getAll("code");
	const states = source.getAll("state");
	const target = new URLSearchParams();
	if (codes.length === 1 && states.length === 1 && codes[0] && states[0]) {
		target.set("oauth_code", codes[0]);
		target.set("state", states[0]);
	}
	// Missing/ambiguous values reach the API's normal handshake error page.
	// Never forward arbitrary parameters or accept a caller-controlled destination.
	const query = target.toString();
	return "/api/cms-auth/complete" + (query ? `?${query}` : "");
}
