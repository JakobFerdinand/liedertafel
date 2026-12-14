// Termine: Kalendertage ("yyyy-mm-dd") ohne Zeitzone.
// ISO-Tagesstrings sortieren und vergleichen korrekt als plain strings.

// Kalendertag von `now` in lokaler Zeit. Läuft serverseitig beim Build und
// erneut im Browser beim Laden der Seite.
export function todayISO(now: Date = new Date()): string {
	const month = String(now.getMonth() + 1).padStart(2, "0");
	const day = String(now.getDate()).padStart(2, "0");
	return `${now.getFullYear()}-${month}-${day}`;
}

// Ein Termin ist aktuell, wenn sein Tag heute oder später liegt.
export function isUpcoming(date: string, todayDate: string): boolean {
	return date >= todayDate;
}
