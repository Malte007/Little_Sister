// Kamerastatus live per SignalR; ohne Verbindung gelten die zuletzt geladenen Daten.
import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr';
import type { AiLiveFrame, Camera, CameraStatus } from '#lib/api.js';

const statuses = $state<Record<string, CameraStatus | null>>({});
let connection: HubConnection | null = null;
// Wird gerufen, wenn ein Admin die Kamera-Rechte geändert hat. Dann lädt die Seite ihre Daten neu.
let refreshPage: (() => void) | undefined;

// KI-Rahmen: Empfänger je Kamera samt Ansicht (true = Einzelansicht). Der Server meldet Rahmen, solange die Kamera
// hier angemeldet ist; dauernd prüfen lässt er die KI nur für die Einzelansicht, nicht für Kacheln der Übersicht
const aiListeners = new Map<string, Map<(frame: AiLiveFrame) => void, boolean>>();
// Zuletzt an den Server gemeldete Ansicht je Kamera
const sentFocus = new Map<string, boolean>();

function isFocused(cameraId: string): boolean {
	return [...(aiListeners.get(cameraId)?.values() ?? [])].some(Boolean);
}

function sendWatch(cameraId: string, watch: boolean) {
	if (!watch) sentFocus.delete(cameraId);
	if (connection?.state !== 'Connected') return; // nach dem Verbinden werden alle nachgemeldet
	const call = watch
		? connection.invoke('WatchAi', cameraId, isFocused(cameraId))
		: connection.invoke('UnwatchAi', cameraId);
	if (watch) sentFocus.set(cameraId, isFocused(cameraId));
	call.catch(() => {
		// Verbindung gerade weg: beim Wiederverbinden nachmelden
	});
}

function resendWatches() {
	for (const id of aiListeners.keys()) sendWatch(id, true);
}

/**
 * Meldet ein offenes Live-Bild für die KI-Rahmen an; die Rückgabe meldet es wieder ab.
 * @param focused Einzelansicht: die KI prüft dann auch ohne Bewegung (sonst nur Rahmen, wenn sie ohnehin läuft)
 */
export function watchAi(
	cameraId: string,
	listener: (frame: AiLiveFrame) => void,
	focused = false
): () => void {
	let listeners = aiListeners.get(cameraId);
	if (!listeners) {
		listeners = new Map();
		aiListeners.set(cameraId, listeners);
	}
	listeners.set(listener, focused);
	// Neu angemeldet oder Ansicht geändert (z. B. Kachel → Einzelansicht): dem Server melden
	if (sentFocus.get(cameraId) !== isFocused(cameraId)) sendWatch(cameraId, true);
	return () => {
		listeners.delete(listener);
		if (aiListeners.get(cameraId) !== listeners) return;
		if (listeners.size === 0) {
			aiListeners.delete(cameraId);
			sendWatch(cameraId, false);
		} else if (sentFocus.get(cameraId) !== isFocused(cameraId)) sendWatch(cameraId, true);
	};
}

/**
 * Verbindet sich mit dem Status-Hub. Nach dem Login aufrufen. Mehrfache Aufrufe sind in Ordnung.
 * @param onPermissionsChanged lädt die Daten der Seite neu, wenn sich Kamera-Rechte ändern
 */
export function connectStatus(onPermissionsChanged?: () => void) {
	if (onPermissionsChanged) refreshPage = onPermissionsChanged;
	if (connection) return;
	connection = new HubConnectionBuilder()
		.withUrl('/api/hubs/status')
		.withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
		.configureLogging(LogLevel.Warning)
		.build();
	connection.on('status', (id: string, status: CameraStatus | null) => {
		statuses[id] = status;
	});
	connection.on('detections', (id: string, frame: AiLiveFrame) => {
		aiListeners.get(id)?.forEach((_, listener) => listener(frame));
	});
	connection.on('permissionsChanged', () => refreshPage?.());
	// Nach einem Abbruch hat der Server die Anmeldungen vergessen
	connection.onreconnected(resendWatches);
	connection.start().then(resendWatches, () => {
		// Erster Verbindungsaufbau fehlgeschlagen: später erneut versuchen
		connection = null;
		setTimeout(connectStatus, 5000);
	});
}

/** Trennt die Verbindung, z. B. beim Abmelden. */
export function disconnectStatus() {
	connection?.stop();
	connection = null;
}

/** Aktuellster bekannter Status einer Kamera. */
export function statusOf(camera: Camera): CameraStatus {
	const live = statuses[camera.id];
	if (!live) return camera.status;
	// Ältere Meldungen als die geladenen Daten ignorieren
	return live.sinceUtc >= camera.status.sinceUtc ? live : camera.status;
}
