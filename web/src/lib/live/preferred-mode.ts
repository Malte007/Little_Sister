// Merkt sich, dass WebRTC in diesem Browser kein Bild liefert, MSE aber schon.
// Sonst müsste jedes neue Live-Bild den Fehlversuch erneut abwarten.
const storageKey = 'little-sister.live-mse-since';

/** So lange gilt das Ergebnis; danach wird WebRTC wieder probiert (z. B. nach einem Browser-Update). */
export const preferMseFor = 24 * 60 * 60 * 1000;

export function prefersMse(now = Date.now()): boolean {
	try {
		const since = Number(localStorage.getItem(storageKey) ?? NaN);
		return now >= since && now - since < preferMseFor;
	} catch {
		// localStorage gesperrt (privater Modus): bei jedem Start neu herausfinden
		return false;
	}
}

export function rememberMse(now = Date.now()) {
	try {
		localStorage.setItem(storageKey, String(now));
	} catch {
		// siehe oben
	}
}

export function forgetMse() {
	try {
		localStorage.removeItem(storageKey);
	} catch {
		// siehe oben
	}
}
