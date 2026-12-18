// Kamerastatus live per SignalR; ohne Verbindung gelten die zuletzt geladenen Daten.
import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr';
import type { AiLiveFrame, Camera, CameraStatus } from '#lib/api.js';

const statuses = $state<Record<string, CameraStatus | null>>({});
let connection: HubConnection | null = null;

// KI-Rahmen: Empfänger je Kamera; der Server prüft eine Kamera nur, solange sie hier angemeldet ist
const aiListeners = new Map<string, Set<(frame: AiLiveFrame) => void>>();

function sendWatch(cameraId: string, watch: boolean) {
	if (connection?.state !== 'Connected') return; // nach dem Verbinden werden alle nachgemeldet
	connection.invoke(watch ? 'WatchAi' : 'UnwatchAi', cameraId).catch(() => {
		// Verbindung gerade weg: beim Wiederverbinden nachmelden
	});
}

function resendWatches() {
	for (const id of aiListeners.keys()) sendWatch(id, true);
}

/** Meldet ein offenes Live-Bild für die KI-Rahmen an; die Rückgabe meldet es wieder ab. */
export function watchAi(cameraId: string, listener: (frame: AiLiveFrame) => void): () => void {
	let set = aiListeners.get(cameraId);
	if (!set) {
		set = new Set();
		aiListeners.set(cameraId, set);
		sendWatch(cameraId, true);
	}
	set.add(listener);
	return () => {
		set.delete(listener);
		if (set.size === 0 && aiListeners.get(cameraId) === set) {
			aiListeners.delete(cameraId);
			sendWatch(cameraId, false);
		}
	};
}

/** Verbindet sich mit dem Status-Hub (nach dem Login aufrufen); erneute Aufrufe schaden nicht. */
export function connectStatus() {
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
		aiListeners.get(id)?.forEach((listener) => listener(frame));
	});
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
