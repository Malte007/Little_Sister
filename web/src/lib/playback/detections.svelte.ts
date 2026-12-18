// Gespeicherte KI-Rahmen für die Wiedergabe (Pflichtenheft F15): stückweise vom Server geladen, je Kamera.
import { api, type AiLiveBox, type AiLiveFrame } from '#lib/api.js';

/** Ein Bild gilt so lange (ms) als aktuell; danach ohne neues Bild keine Rahmen mehr. */
export const maxAge = 1200;

/** Geladener Zeitraum je Abfrage (ms); der Server erlaubt höchstens 10 Minuten. */
const before = 60_000;
const after = 240_000;
/** Nachladen, sobald die Position so nah an den Rand des Geladenen kommt (ms). */
const margin = 30_000;

/** Rahmen zur Uhrzeit: das letzte Bild davor, sofern nicht älter als maxAge. Bilder nach Zeit sortiert. */
export function boxesAt(frames: { time: number; boxes: AiLiveBox[] }[], time: number): AiLiveBox[] {
	let lo = 0;
	let hi = frames.length - 1;
	let found = -1;
	// Binäre Suche nach dem letzten Bild mit time <= Position
	while (lo <= hi) {
		const mid = (lo + hi) >> 1;
		if (frames[mid].time <= time) {
			found = mid;
			lo = mid + 1;
		} else hi = mid - 1;
	}
	return found >= 0 && time - frames[found].time <= maxAge ? frames[found].boxes : [];
}

/** Lädt die Rahmen einer Kamera rund um die aktuelle Position nach. */
export class PlaybackDetections {
	frames = $state<{ time: number; boxes: AiLiveBox[] }[]>([]);
	private from = 0;
	private to = 0;
	private loading = false;

	constructor(private readonly cameraId: string) {}

	/** Rahmen zur Uhrzeit (ms seit 1970); lädt bei Bedarf im Hintergrund nach. */
	at(time: number): AiLiveBox[] {
		if (!this.loading && (time < this.from + margin || time > this.to - margin))
			void this.load(time);
		return boxesAt(this.frames, time);
	}

	private async load(time: number) {
		this.loading = true;
		const from = time - before;
		const to = time + after;
		try {
			const query = `fromUtc=${new Date(from).toISOString()}&toUtc=${new Date(to).toISOString()}`;
			const frames = await api<AiLiveFrame[]>(
				`/api/recordings/${this.cameraId}/detections?${query}`
			);
			this.frames = frames.map((f) => ({ time: Date.parse(f.timeUtc), boxes: f.boxes }));
			this.from = from;
			this.to = to;
		} catch {
			// Ohne Rahmen weiter abspielen; beim nächsten Versuch erst nach einer kurzen Pause
			this.from = from;
			this.to = from + 2 * margin + 5_000;
		} finally {
			this.loading = false;
		}
	}
}
