// Merkt sich je Kamera, dass WebRTC in diesem Browser kein Bild liefert, MSE aber schon.
// Sonst müsste jedes neue Live-Bild den Fehlversuch erneut abwarten. Je Kamera, weil es am Videoformat
// liegen kann: Andere Kameras behalten so die geringe Verzögerung von WebRTC.
const storageKey = (camera: string) => `little-sister.live-mse-since.${camera}`;

/** So lange gilt das Ergebnis; danach wird WebRTC wieder probiert (z. B. nach einem Browser-Update). */
export const preferMseFor = 24 * 60 * 60 * 1000;

export function prefersMse(camera: string, now = Date.now()): boolean {
	try {
		const since = Number(localStorage.getItem(storageKey(camera)) ?? NaN);
		return now >= since && now - since < preferMseFor;
	} catch {
		// localStorage gesperrt (privater Modus): bei jedem Start neu herausfinden
		return false;
	}
}

export function rememberMse(camera: string, now = Date.now()) {
	try {
		localStorage.setItem(storageKey(camera), String(now));
	} catch {
		// siehe oben
	}
}

export function forgetMse(camera: string) {
	try {
		localStorage.removeItem(storageKey(camera));
	} catch {
		// siehe oben
	}
}
