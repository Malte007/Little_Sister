// Ereignisliste der Wiedergabe: Bewegungen aller gewählten Kameras, nach Objektgruppe filterbar

/** Gruppe eines Ereignisses; ohne KI-Objekte ist es eine reine Bewegung */
export type EventGroup = 'persons' | 'vehicles' | 'animals' | 'motion';

const vehicles = ['car', 'truck', 'bus', 'motorcycle', 'bicycle'];
const animals = ['cat', 'dog', 'bird'];

/** Wichtigste Gruppe: Personen vor Fahrzeugen vor Tieren, sonst Bewegung. */
export function eventGroup(objects: string[]): EventGroup {
	if (objects.includes('person')) return 'persons';
	if (objects.some((o) => vehicles.includes(o))) return 'vehicles';
	if (objects.some((o) => animals.includes(o))) return 'animals';
	return 'motion';
}

/** Alle Gruppen, die ein Ereignis enthält (für den Filter zählt jede davon). */
export function eventGroups(objects: string[]): EventGroup[] {
	const groups: EventGroup[] = [];
	if (objects.includes('person')) groups.push('persons');
	if (objects.some((o) => vehicles.includes(o))) groups.push('vehicles');
	if (objects.some((o) => animals.includes(o))) groups.push('animals');
	return groups.length > 0 ? groups : ['motion'];
}

export interface ListEvent {
	/** Index der Kamera in der Auswahl */
	lane: number;
	start: number;
	end: number;
	objects: string[];
	group: EventGroup;
}

/** Ereignisse aller Spuren, neueste zuerst. */
export function collectEvents(
	lanes: { start: number; end: number; objects: string[] }[][]
): ListEvent[] {
	return lanes
		.flatMap((events, lane) => events.map((e) => ({ lane, ...e, group: eventGroup(e.objects) })))
		.sort((a, b) => b.start - a.start);
}

/** Filter „alle“ (null) oder eine Gruppe. */
export function filterEvents(events: ListEvent[], group: EventGroup | null): ListEvent[] {
	return group === null ? events : events.filter((e) => eventGroups(e.objects).includes(group));
}

/** Vorhandene Gruppen in fester Reihenfolge, für die Filterknöpfe. */
export function presentGroups(events: ListEvent[]): EventGroup[] {
	const all = new Set(events.flatMap((e) => eventGroups(e.objects)));
	return (['persons', 'vehicles', 'animals', 'motion'] as const).filter((g) => all.has(g));
}

/** Dauer als „45 s“, „2 min 5 s“ oder „1 h 3 min“. */
export function formatDuration(ms: number): string {
	const s = Math.max(1, Math.round(ms / 1000));
	if (s < 60) return `${s} s`;
	const m = Math.floor(s / 60);
	if (m < 60) return s % 60 ? `${m} min ${s % 60} s` : `${m} min`;
	return `${Math.floor(m / 60)} h ${m % 60} min`;
}

/** Die letzten n Tage bis einschließlich „today“ (JJJJ-MM-TT), ältester zuerst. */
export function lastDays(today: string, n: number): string[] {
	const base = Date.parse(`${today}T00:00:00Z`);
	return Array.from({ length: n }, (_, i) =>
		new Date(base - (n - 1 - i) * 86_400_000).toISOString().slice(0, 10)
	);
}
