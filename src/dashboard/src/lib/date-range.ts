export type RangeState = { start: string; end: string; granularity: string; compare: boolean };
export const timezone = "Europe/Vienna";
export const dailyMaximum = 92;
export const weeklyMaximum = 400;
export function today(): string {
	const parts = new Intl.DateTimeFormat("en-CA", { timeZone: timezone, year: "numeric", month: "2-digit", day: "2-digit" }).formatToParts(new Date());
	return ["year", "month", "day"].map((key) => parts.find((p) => p.type === key)!.value).join("-");
}
export function addDays(date: string, days: number): string {
	const value = new Date(`${date}T12:00:00Z`);
	value.setUTCDate(value.getUTCDate() + days);
	return value.toISOString().slice(0, 10);
}
export function addMonths(date: string, months: number): string {
	const value = new Date(`${date}T12:00:00Z`);
	const day = value.getUTCDate();
	value.setUTCDate(1);
	value.setUTCMonth(value.getUTCMonth() + months);
	const last = new Date(Date.UTC(value.getUTCFullYear(), value.getUTCMonth() + 1, 0)).getUTCDate();
	value.setUTCDate(Math.min(day, last));
	return value.toISOString().slice(0, 10);
}
export function span(range: Pick<RangeState, "start" | "end">): number {
	return (Date.parse(range.end) - Date.parse(range.start)) / 86400000 + 1;
}
export function defaultRange(): RangeState {
	const end = today();
	return { start: addDays(end, -6), end, granularity: "day", compare: true };
}
export function readRange(params: URLSearchParams): RangeState {
	const fallback = defaultRange();
	return { start: params.get("start") ?? fallback.start, end: params.get("end") ?? fallback.end, granularity: params.get("granularity") ?? "day", compare: params.get("compare") !== "0" };
}
export function rangeParams(range: RangeState): URLSearchParams {
	return new URLSearchParams({ start: range.start, end: range.end, granularity: range.granularity, compare: range.compare ? "1" : "0" });
}
export function statsParams(range: RangeState): URLSearchParams {
	const params = rangeParams(range);
	params.set("compare", range.compare ? "previous_period" : "none");
	return params;
}
export function sessionLink(range: RangeState, filters: Record<string, string> = {}): string {
	const params = rangeParams(range);
	for (const [key, value] of Object.entries(filters)) params.set(key, value);
	return `/sessions?${params}`;
}
export function writeUrl(params: URLSearchParams): void {
	window.history.replaceState(null, "", `${window.location.pathname}?${params}`);
}
export function validDate(value: string): boolean {
	return /^\d{4}-\d{2}-\d{2}$/.test(value) && !Number.isNaN(Date.parse(value)) && new Date(`${value}T12:00:00Z`).toISOString().slice(0, 10) === value;
}
export const presets = [{ key: "7", label: "7 Tage" }, { key: "14", label: "14 Tage" }, { key: "28", label: "28 Tage" }, { key: "3m", label: "3 Monate" }, { key: "6m", label: "6 Monate" }];
/** First day of a preset window ending (inclusively) on `last`. */
export function presetStart(key: string, last: string): string {
	return key.endsWith("m") ? addDays(addMonths(last, -Number(key[0])), 1) : addDays(last, 1 - Number(key));
}
/** The preset a range corresponds to, or "custom". Only ranges ending today can match. */
export function presetKey(range: Pick<RangeState, "start" | "end">, now = today()): string {
	return range.end === now ? presets.find((p) => presetStart(p.key, range.end) === range.start)?.key ?? "custom" : "custom";
}
/** Window of a preset ending today. Outside sessions the granularity follows the daily maximum. */
export function presetRange(key: string, sessions = false, now = today()): { start: string; end: string; granularity?: string } {
	const start = presetStart(key, now);
	return sessions ? { start, end: now } : { start, end: now, granularity: span({ start, end: now }) > dailyMaximum ? "week" : "day" };
}
/** Day resolution is not allowed beyond the daily maximum (except for sessions); such ranges are forced to weeks. */
export function forceGranularity(range: Pick<RangeState, "start" | "end" | "granularity">, sessions = false): { granularity: string; forced: boolean } {
	const forced = !sessions && span(range) > dailyMaximum && range.granularity === "day";
	return { granularity: forced ? "week" : range.granularity, forced };
}
/** The part of `range` covered by the bucket starting at `bucketStart` (a day, or a Monday-based week). */
export function bucketRange(range: RangeState, bucketStart: string): RangeState {
	const bucketEnd = addDays(bucketStart, range.granularity === "day" ? 0 : 6);
	return { ...range, start: bucketStart < range.start ? range.start : bucketStart, end: bucketEnd < range.end ? bucketEnd : range.end };
}
export function rangeError(range: RangeState, sessions = false, now = today()): string | null {
	if (!validDate(range.start) || !validDate(range.end)) return "Bitte Start und Ende als gültiges Datum eingeben.";
	if (range.end < range.start) return "Das Ende darf nicht vor dem Start liegen.";
	if (range.start < addMonths(now, -36) || range.end > now) return "Der Zeitraum muss innerhalb der letzten 36 Monate bis heute liegen.";
	if (!["day", "week"].includes(range.granularity)) return "Bitte Tag oder Woche als Auflösung wählen.";
	const maximum = sessions || range.granularity === "day" ? dailyMaximum : weeklyMaximum;
	if (span(range) > maximum) return `Bitte den Zeitraum auf höchstens ${maximum} Tage begrenzen${sessions ? ", um einzelne Sitzungen zu untersuchen" : ""}.`;
	if (!sessions && range.compare && addDays(range.start, -span(range)) < addMonths(now, -36)) return "Die Vorperiode liegt außerhalb der letzten 36 Monate. Bitte den Vergleich ausschalten.";
	return null;
}
