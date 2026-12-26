// Kamerastatus live per SignalR; ohne Verbindung gelten die zuletzt geladenen Daten.
import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr';
import { invalidateAll } from '$app/navigation';
import { api, type AiLiveFrame, type Camera, type CameraStatus, type Fault } from '#lib/api.js';

const statuses = $state<Record<string, CameraStatus | null>>({});
let connection: HubConnection | null = null;

// Störungen: Der Hub meldet Admins nur, dass sich etwas geändert hat, die Liste kommt über die geschützte API
let faults = $state.raw<Fault[]>([]);
let watchFaults = false;

async function loadFaults() {
	if (!watchFaults) return;
	try {
		const list = await api<Fault[]>('/api/system/faults');
		if (watchFaults) faults = list;
	} catch {
		// Nächster Versuch mit der nächsten Meldung oder Verbindung
	}
}

/** Aktuelle Störungen, die neueste zuerst; bei Benutzern ohne Adminrechte immer leer. */
export function currentFaults(): Fault[] {
	return faults;
}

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

function onConnected() {
	void loadFaults();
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
 * Verbindet sich mit dem Status-Hub (nach dem Login aufrufen); erneute Aufrufe schaden nicht.
 * @param isAdmin Störungen gibt es nur für Admins
 */
export function connectStatus(isAdmin: boolean) {
	watchFaults = isAdmin;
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
	// Kamerarechte geändert: neu laden, damit entzogene Kameras samt laufendem Live-Bild verschwinden
	connection.on('access', () => void invalidateAll());
	// Nach einem Abbruch hat der Server die Anmeldungen vergessen
	connection.onreconnected(onConnected);
	connection.on('faults', () => void loadFaults());
	connection.start().then(onConnected, () => {
		// Erster Verbindungsaufbau fehlgeschlagen: später erneut versuchen
		connection = null;
		setTimeout(() => connectStatus(isAdmin), 5000);
	});
}

/** Trennt die Verbindung, z. B. beim Abmelden. */
export function disconnectStatus() {
	connection?.stop();
	connection = null;
	watchFaults = false;
	faults = [];
}

/** Aktuellster bekannter Status einer Kamera. */
export function statusOf(camera: Camera): CameraStatus {
	const live = statuses[camera.id];
	if (!live) return camera.status;
	// Ältere Meldungen als die geladenen Daten ignorieren
	return live.sinceUtc >= camera.status.sinceUtc ? live : camera.status;
}
