// Merkt sich, dass WebRTC in diesem Browser nicht zuverlässig Bild liefert, MSE aber schon.
// Sonst müsste jedes neue Live-Bild den Fehlversuch erneut abwarten. Bewusst für alle Kameras zusammen:
// Liegt es am Browser (z. B. Decoder in Firefox), sind die anderen ebenfalls betroffen, nur unauffälliger.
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

/** Ab so vielen Aussetzern innerhalb von {@link stallWindow} gilt WebRTC als unzuverlässig. */
export const maxStalls = 3;
export const stallWindow = 60_000;

/** Zählt Aussetzer des laufenden Bildes; einzelne sind normal (WLAN), gehäufte nicht. */
export class StallCounter {
	private times: number[] = [];

	/** Meldet einen Aussetzer; true, wenn es zu viele wurden. */
	add(now = Date.now()): boolean {
		this.times = [...this.times.filter((t) => now - t < stallWindow), now];
		return this.times.length >= maxStalls;
	}

	reset() {
		this.times = [];
	}
}
