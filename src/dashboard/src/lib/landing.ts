import type { ListItem } from "./content/editor.ts";

/** Der nächste Termin ab heute (heute eingeschlossen); Einträge ohne gültiges Datum oder mit Lesefehler zählen nicht. */
export function nextEvent(items: ListItem[], today: string): ListItem | null {
	const upcoming = items.filter(
		(item) => !item.error && typeof item.fields.date === "string" && item.fields.date >= today,
	);
	upcoming.sort((a, b) => String(a.fields.date).localeCompare(String(b.fields.date)));
	return upcoming[0] ?? null;
}
