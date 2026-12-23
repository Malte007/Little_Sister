// Hilfen für die Protokollseite: Stufen zusammenfassen und filtern
import type { LogEntry, LogLevel } from './api.js';

/** Vereinfachte Stufe für Anzeige und Farbe. */
export type LogKind = 'debug' | 'info' | 'warning' | 'error';

/** Auswahl „Anzeigen“: alles, ab Warnung oder nur Fehler. */
export type LogFilter = 'all' | 'warning' | 'error';

const kinds: Record<LogLevel, LogKind> = {
	Trace: 'debug',
	Debug: 'debug',
	Information: 'info',
	Warning: 'warning',
	Error: 'error',
	Critical: 'error'
};

export function logKind(level: LogLevel): LogKind {
	return kinds[level] ?? 'info';
}

/** Letzter Teil des Klassennamens, z. B. „CameraRecorder“ statt „LittleSister.Infrastructure.Recording.CameraRecorder“. */
export function shortCategory(category: string): string {
	return category.slice(category.lastIndexOf('.') + 1);
}

/** Einträge nach Stufe und Suchtext (Nachricht oder Quelle, Groß-/Kleinschreibung egal) filtern. */
export function filterLog(entries: LogEntry[], filter: LogFilter, search: string): LogEntry[] {
	const needle = search.trim().toLowerCase();
	return entries.filter((e) => {
		const kind = logKind(e.level);
		if (filter === 'error' && kind !== 'error') return false;
		if (filter === 'warning' && kind !== 'warning' && kind !== 'error') return false;
		return (
			!needle ||
			e.message.toLowerCase().includes(needle) ||
			e.category.toLowerCase().includes(needle)
		);
	});
}

/** Neue Einträge anhängen, ohne doppelte, und auf die Höchstzahl kürzen (älteste fallen heraus). */
export function mergeLog(current: LogEntry[], incoming: LogEntry[], capacity: number): LogEntry[] {
	const lastId = current.at(-1)?.id ?? 0;
	const merged = [...current, ...incoming.filter((e) => e.id > lastId)];
	return merged.length > capacity ? merged.slice(merged.length - capacity) : merged;
}
