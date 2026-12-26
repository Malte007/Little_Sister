// Mehrsprachigkeit: alle Texte liegen in den JSON-Dateien, nichts steht fest im Code.
import de from './de.json';
import en from './en.json';
import { matchLanguage, translate, type Dictionary } from './translate';

const dictionaries: Record<string, Dictionary> = { de, en };
export const languages = Object.keys(dictionaries);
const fallback = 'de';
const storageKey = 'littlesister.language';

/** In diesem Browser gewählte Sprache, sonst undefined. */
function storedLanguage(): string | undefined {
	try {
		const stored = localStorage.getItem(storageKey);
		if (stored && languages.includes(stored)) return stored;
	} catch {
		// localStorage kann gesperrt sein (privater Modus)
	}
}

// Eine gespeicherte Wahl gilt auch nach dem Neuladen, die Sprache der Installation ersetzt nur die Browsersprache
const stored = storedLanguage();
const state = $state({
	language: stored ?? matchLanguage(globalThis.navigator?.language, languages, fallback),
	chosen: stored !== undefined
});
if (globalThis.document) document.documentElement.lang = state.language;

export const i18n = {
	get language() {
		return state.language;
	},
	/** Vom Benutzer gewählte Sprache; wird gespeichert. */
	set(language: string) {
		if (!languages.includes(language)) return;
		state.language = language;
		state.chosen = true;
		try {
			localStorage.setItem(storageKey, language);
		} catch {
			// Ohne Speicher gilt die Wahl nur bis zum Neuladen
		}
		document.documentElement.lang = language;
	},
	/** Sprache der Installation übernehmen, sofern der Benutzer nichts gewählt hat. */
	useDefault(language: string) {
		if (!state.chosen && languages.includes(language)) {
			state.language = language;
			document.documentElement.lang = language;
		}
	}
};

/** Übersetzt einen Schlüssel; fällt auf Deutsch und zuletzt auf den Schlüssel selbst zurück. */
export function t(key: string, params?: Record<string, string | number>): string {
	return (
		translate(dictionaries[state.language], key, params) ??
		translate(dictionaries[fallback], key, params) ??
		key
	);
}

/** Übersetzt einen Fehlercode der API, auch mit Grenzwert („outOfRange:0:60“, „tooSmall:1“); unbekannte Codes ergeben eine allgemeine Meldung. */
export function tError(code: string | undefined): string {
	if (!code) return t('errors.generic');
	const [, name, first, last] = /^(\w+):(\d+)(?::(\d+))?$/.exec(code) ?? [null, code];
	const text = t(`errors.${name}`, first ? { min: first, max: last ?? first } : undefined);
	return text === `errors.${name}` ? t('errors.generic') : text;
}
