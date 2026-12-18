// Einstellung „KI-Rahmen anzeigen“ (Pflichtenheft F13); bleibt im Browser gespeichert
import type { Camera } from '#lib/api.js';

const storageKey = 'little-sister.aiBoxes';

function load(): boolean {
	try {
		return localStorage.getItem(storageKey) !== 'off';
	} catch {
		// localStorage gesperrt (privater Modus) oder beim Vorrendern nicht vorhanden
		return true;
	}
}

export const aiBoxes = $state({ visible: typeof window === 'undefined' ? true : load() });

export function setAiBoxesVisible(visible: boolean) {
	aiBoxes.visible = visible;
	try {
		localStorage.setItem(storageKey, visible ? 'on' : 'off');
	} catch {
		// nicht speicherbar: gilt dann nur bis zum Neuladen
	}
}

/** Nur Kameras mit KI-Erkennung liefern Rahmen. */
export function hasAiBoxes(camera: Camera): boolean {
	return camera.recordingMode === 'Motion' && camera.motionDetection === 'Ai';
}

/** Farbe je Objektgruppe: Personen grün, Fahrzeuge orange, Tiere violett, sonst grau. */
export function boxColor(label: string): string {
	if (label === 'person') return '#22c55e';
	if (['car', 'truck', 'bus', 'motorcycle', 'bicycle'].includes(label)) return '#f59e0b';
	if (['cat', 'dog', 'bird'].includes(label)) return '#a855f7';
	return '#e5e7eb';
}

/** Farbe für eine Bewegung mit mehreren Objektarten: Personen vor Fahrzeugen vor Tieren. */
export function eventColor(objects: string[]): string {
	const order = ['#22c55e', '#f59e0b', '#a855f7'];
	const colors = objects.map(boxColor);
	return order.find((c) => colors.includes(c)) ?? colors[0] ?? '#e5e7eb';
}
