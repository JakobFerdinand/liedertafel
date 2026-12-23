import { get } from "./api-client.ts";
import { isSessionDetail, isSessions, type SessionDetail, type SessionResponse } from "./contract.ts";
import { rangeError, rangeParams, type RangeState } from "./date-range.ts";
import { createLoader, type Loader, type LoaderWindow } from "./loader.ts";

/**
 * Navigation state of the sessions page behind one module: list, next page
 * (append), detail, restart after an expired reference and the links between
 * them. The `session` and `cursor` URL parameters are only read and written
 * here; the island passes through what the view offers. Overview links into
 * the page (`sessionLink`) stay in date-range.
 */
export type SessionData = { list: SessionResponse | null; detail: SessionDetail | null };

/** The two endpoints; defaults to the dashboard API, injected in tests. */
export type SessionsApi = {
	list(params: URLSearchParams, signal: AbortSignal): Promise<SessionResponse>;
	detail(ref: string, range: Pick<RangeState, "start" | "end">, signal: AbortSignal): Promise<SessionDetail>;
};

export type SessionsOptions = { api?: SessionsApi; window?: LoaderWindow; write?: (params: URLSearchParams) => void };

export type Sessions = Pick<Loader<SessionData>, "read" | "subscribe" | "connect"> & {
	changeRange(range: RangeState): void;
	changeFilters(filters: URLSearchParams): void;
	/** Retries the current load; after an expired reference starts the search over without session and cursor. */
	retry(): void;
	/** Appends the next page of the list, if there is one. */
	showMore(): void;
	/** Link from the detail back to the filtered list. */
	backLink(): string;
};

const defaultApi: SessionsApi = {
	list: (params, signal) => get(`/api/pageviews/sessions?${params}`, isSessions, signal),
	detail: (ref, range, signal) => get(`/api/pageviews/sessions/${encodeURIComponent(ref)}?${new URLSearchParams({ start: range.start, end: range.end })}`, isSessionDetail, signal)
};

function withoutReference(params: URLSearchParams): URLSearchParams {
	const next = new URLSearchParams(params);
	next.delete("session"); next.delete("cursor");
	return next;
}

/** Link from a list row to its detail within the parameters of the shown list. */
export function detailLink(params: URLSearchParams, ref: string): string {
	const query = new URLSearchParams(params);
	query.set("session", ref);
	return `/sessions?${query}`;
}

export function createSessions(options: SessionsOptions = {}): Sessions {
	const api = options.api ?? defaultApi;
	const loader = createLoader<SessionData>({
		fetch: async ({ params, range, previous, append, signal }) => {
			const ref = params.get("session");
			if (ref) return { list: null, detail: await api.detail(ref, range, signal) };
			const result = await api.list(params, signal);
			return { list: append && previous?.list ? { ...result, items: [...previous.list.items, ...result.items] } : result, detail: null };
		},
		validate: (range) => rangeError(range, true),
		fallback: "Sitzungen konnten nicht geladen werden.",
		window: options.window,
		write: options.write
	});
	const restart = () => void loader.load(withoutReference(loader.read().params));
	return {
		read: loader.read,
		subscribe: loader.subscribe,
		connect: loader.connect,
		changeRange(value) {
			const next = new URLSearchParams(loader.read().params);
			for (const [key, val] of rangeParams(value)) next.set(key, val);
			void loader.load(withoutReference(next));
		},
		changeFilters(filters) {
			const next = rangeParams(loader.read().range);
			for (const [key, value] of filters) next.set(key, value);
			void loader.load(next);
		},
		retry() {
			const view = loader.read();
			if (view.failed === "expired") restart();
			else void loader.load(view.params);
		},
		showMore() {
			const view = loader.read();
			const cursor = view.data?.list?.nextCursor;
			if (!cursor) return;
			const next = new URLSearchParams(view.params);
			next.set("cursor", cursor);
			void loader.load(next, true);
		},
		backLink: () => `/sessions?${withoutReference(loader.read().params)}`
	};
}
