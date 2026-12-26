// Schlanker Zugriff auf die Little-Sister-API; Anmeldung läuft über das HttpOnly-Cookie.

/** Fehlerantwort der API (ProblemDetails bzw. ValidationProblem). */
export class ApiError extends Error {
	constructor(
		public readonly status: number,
		/** Fehlercode aus "title", z. B. "invalidCredentials". */
		public readonly code: string,
		/** Feldfehler, z. B. { password: ['PasswordTooShort'] }. */
		public readonly fields: Record<string, string[]> = {}
	) {
		super(code);
	}

	/** Liefert den ersten Fehlercode für ein Feld (Groß-/Kleinschreibung egal). */
	field(name: string): string | undefined {
		const key = Object.keys(this.fields).find((k) => k.toLowerCase() === name.toLowerCase());
		return key ? this.fields[key][0] : undefined;
	}
}

/** Baut aus einer fehlgeschlagenen Antwort einen ApiError. */
export async function toApiError(response: Response): Promise<ApiError> {
	let body: { title?: string; errors?: Record<string, string[]> } = {};
	try {
		body = await response.json();
	} catch {
		// Kein JSON, z. B. bei 429 – dann reicht der Statuscode
	}
	return new ApiError(response.status, body.title ?? `http${response.status}`, body.errors ?? {});
}

type Method = 'GET' | 'POST' | 'PUT' | 'DELETE';

/** Ruft einen API-Endpunkt auf und liefert das JSON-Ergebnis (oder undefined bei 204). */
export async function api<T = void>(
	path: string,
	options: { method?: Method; body?: unknown; fetch?: typeof fetch } = {}
): Promise<T> {
	const response = await (options.fetch ?? fetch)(path, {
		method: options.method ?? 'GET',
		headers: options.body !== undefined ? { 'Content-Type': 'application/json' } : undefined,
		body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
		credentials: 'same-origin'
	});

	if (!response.ok) throw await toApiError(response);
	if (response.status === 204 || response.headers.get('content-length') === '0')
		return undefined as T;

	const text = await response.text();
	return (text ? JSON.parse(text) : undefined) as T;
}

/** Stream-Adresse samt Zugangsdaten für Prüfung und Standbild; ohne Passwort gilt das gespeicherte der Kamera. */
export interface StreamTarget {
	url: string;
	username: string | null;
	password: string | null;
	cameraId: string | null;
}

/** Standbild einer gespeicherten Kamera über go2rtc; schnell, weil die Verbindung meist schon offen ist. */
export async function liveSnapshot(cameraId: string): Promise<Blob> {
	const response = await fetch(`/api/live/${cameraId}/snapshot`, { credentials: 'same-origin' });
	if (!response.ok) throw await toApiError(response);
	return response.blob();
}

/** Holt ein Standbild direkt vom Stream (auch für noch nicht gespeicherte Kameras). */
export async function streamSnapshot(target: StreamTarget): Promise<Blob> {
	const response = await fetch('/api/cameras/snapshot', {
		method: 'POST',
		headers: { 'Content-Type': 'application/json' },
		body: JSON.stringify(target),
		credentials: 'same-origin'
	});
	if (!response.ok) throw await toApiError(response);
	return response.blob();
}

/** Datentypen der API */
export interface SetupStatus {
	required: boolean;
	defaultRecordingsPath: string;
	defaultTimeZoneId: string;
	languages: string[];
}

export interface CurrentUser {
	id: string;
	userName: string;
	roles: string[];
}

/** Eingeschränkte Rechte an einer Kamera; nicht genannte Kameras sind freigegeben */
export interface CameraLimit {
	cameraId: string;
	live: boolean;
	recordings: boolean;
}

export interface UserInfo {
	id: string;
	userName: string;
	role: 'Admin' | 'Viewer';
	lockedOut: boolean;
	createdAtUtc: string;
	limits: CameraLimit[];
	/** Vom Admin erlaubt; aus = keine Mails */
	mailAllowed: boolean;
	email: string | null;
}

/** Eigene Mail-Wünsche; blocked = warum gerade keine Mails möglich sind */
export interface MyMails {
	blocked: 'mailOff' | 'mailNotAllowed' | null;
	enabled: boolean;
	email: string | null;
	mutedCameras: string[];
	quietTimes: QuietTime[];
	/** Sprache der Mails */
	language: string;
}

/** Ruhezeit: Tage 0 = Montag … 6 = Sonntag, Uhrzeiten als HH:mm; Ende vor Beginn = am nächsten Tag */
export interface QuietTime {
	days: number[];
	from: string;
	to: string;
}

/** Mailserver und Versand (Admin); das Passwort liefert der Server nie aus */
export interface MailServer {
	enabled: boolean;
	host: string | null;
	port: number;
	security: 'Auto' | 'Ssl' | 'StartTls' | 'None';
	username: string | null;
	hasPassword: boolean;
	from: string | null;
	lockMinutes: number;
	photoDelaySeconds: number;
	drawBoxes: boolean;
	bcc: boolean;
	systemFaults: boolean;
	offlineMinutes: number;
}

/** Laufende Störung der Installation (nur für Admins) */
export interface Fault {
	kind: 'CameraOffline' | 'RecordingsUnavailable' | 'StorageFull' | 'AiFailed';
	cameraId: string | null;
	camera: string | null;
	sinceUtc: string;
}

export interface SystemInfo {
	version: string;
	language: string;
	timeZoneId: string;
}

/** Stufe wie in .NET (Microsoft.Extensions.Logging.LogLevel). */
export type LogLevel = 'Trace' | 'Debug' | 'Information' | 'Warning' | 'Error' | 'Critical';

/** Ein Eintrag im Server-Protokoll; Zugangsdaten hat der Server bereits entfernt. */
export interface LogEntry {
	id: number;
	time: string;
	level: LogLevel;
	category: string;
	message: string;
}

/** Antwort von GET /api/system/log. */
export interface ServerLog {
	debug: boolean;
	capacity: number;
	entries: LogEntry[];
}

/** Standby = wartet auf Bewegung, speichert nichts */
export type CameraState = 'Idle' | 'Standby' | 'Connecting' | 'Recording' | 'Error';

/** Off = keine Aufnahme, Continuous = rund um die Uhr, Motion = nur bei Bewegung */
export type RecordingMode = 'Off' | 'Continuous' | 'Motion';

/** Video = Little Sister erkennt Bewegung im Bild, Onvif = die Kamera meldet sie, Ai = Bild plus KI-Objekterkennung */
export type MotionDetection = 'Video' | 'Onvif' | 'Ai';

/** Mindestsicherheit der KI: Low = 70 %, Medium = 50 %, High = 35 % */
export type AiSensitivity = 'Low' | 'Medium' | 'High';

export interface CameraStatus {
	state: CameraState;
	sinceUtc: string;
	lastError: string | null;
	restarts: number;
	lastSegmentUtc: string | null;
	/** Verbindung zur Bewegungserkennung (Bild oder ONVIF) */
	events: 'None' | 'Connecting' | 'Connected' | 'Error';
	eventError: string | null;
	/** Läuft gerade eine Bewegung? */
	motion: boolean;
	lastMotionUtc: string | null;
	/** KI-Erkennung nicht verfügbar (es zählt jede Bewegung), z. B. "aiNoModel" */
	aiError: string | null;
	/** Objektart, die gerade die Aufnahme auslöst, z. B. "person" */
	aiObject: string | null;
}

/** Ob die Live-Ansicht bereitsteht; error z. B. "go2rtcMissing". */
export interface LiveState {
	available: boolean;
	error: string | null;
}

export interface Camera {
	id: string;
	name: string;
	mainStreamUrl: string;
	subStreamUrl: string | null;
	username: string | null;
	hasPassword: boolean;
	onvifAddress: string | null;
	manufacturer: string | null;
	model: string | null;
	recordingEnabled: boolean;
	recordingMode: RecordingMode;
	/** Sekunden vor bzw. nach einer Bewegung, die mit aufgehoben werden */
	preRollSeconds: number;
	postRollSeconds: number;
	motionDetection: MotionDetection;
	/** Empfindlichkeit der Bilderkennung, 1–100 */
	motionSensitivity: number;
	/** Erkennungsbereiche: 16×12 Felder '0'/'1', zeilenweise; null = ganzes Bild */
	motionZones: string | null;
	/** KI: auslösende Objektarten (COCO-Namen) */
	aiObjects: string[];
	aiSensitivity: AiSensitivity;
	/** KI: geprüfte Bilder pro Sekunde während einer Bewegung (1–10) */
	aiFramesPerSecond: number;
	/** KI: Mindestanteil des Rahmens im Erkennungsbereich in Prozent (1–100) */
	aiMinOverlapPercent: number;
	/** KI: Hauptstream statt Substream prüfen */
	aiUseMainStream: boolean;
	/** ONVIF: nur diese Objektgruppen der Kamera-KI (persons, vehicles, animals); leer = jede Bewegung */
	onvifObjects: string[];
	/** Nur eine Verbindung zur Kamera: Aufnahme und Erkennung holen das Bild über go2rtc (Standard an) */
	singleConnection: boolean;
	quotaGb: number;
	maxRetentionDays: number | null;
	/** Drehung im Uhrzeigersinn: 0, 90, 180 oder 270 */
	rotation: number;
	/** Startansicht: Gruppe (null = ohne), Kachelgröße, ausgeblendet */
	groupId: string | null;
	tileSize: 'Normal' | 'Large';
	hiddenOnHome: boolean;
	status: CameraStatus;
	storage: {
		usedBytes: number;
		segmentCount: number;
		oldestUtc: string | null;
		newestUtc: string | null;
		estimatedDays: number | null;
	};
	/** Darf der angemeldete Benutzer die Aufnahmen ansehen? */
	canViewRecordings: boolean;
}

/** Eingaben beim Anlegen/Ändern; password null = beim Ändern unverändert lassen. */
export interface CameraInput {
	name: string;
	mainStreamUrl: string;
	subStreamUrl: string | null;
	username: string | null;
	password: string | null;
	onvifAddress: string | null;
	manufacturer: string | null;
	model: string | null;
	recordingMode: RecordingMode;
	preRollSeconds: number;
	postRollSeconds: number;
	motionDetection: MotionDetection;
	motionSensitivity: number;
	motionZones: string | null;
	/** KI: auslösende Objektarten (COCO-Namen) */
	aiObjects: string[];
	aiSensitivity: AiSensitivity;
	/** KI: geprüfte Bilder pro Sekunde während einer Bewegung (1–10) */
	aiFramesPerSecond: number;
	/** KI: Mindestanteil des Rahmens im Erkennungsbereich in Prozent (1–100) */
	aiMinOverlapPercent: number;
	/** KI: Hauptstream statt Substream prüfen */
	aiUseMainStream: boolean;
	/** ONVIF: nur diese Objektgruppen der Kamera-KI (persons, vehicles, animals); leer = jede Bewegung */
	onvifObjects: string[];
	/** Nur eine Verbindung zur Kamera: Aufnahme und Erkennung holen das Bild über go2rtc (Standard an) */
	singleConnection: boolean;
	quotaGb: number;
	maxRetentionDays: number | null;
	rotation: number;
	/** Nur beim Anlegen: Benutzer, die die Kamera nicht oder ohne Aufnahmen sehen sollen */
	userLimits?: { userId: string; live: boolean; recordings: boolean }[];
}

export interface DiscoveredDevice {
	address: string;
	host: string;
	name: string | null;
	hardware: string | null;
}

export interface OnvifProfile {
	token: string;
	name: string;
	encoding: string | null;
	width: number;
	height: number;
	streamUri: string | null;
}

export interface OnvifProbeResult {
	device: {
		manufacturer: string | null;
		model: string | null;
		firmwareVersion: string | null;
		serialNumber: string | null;
	};
	profiles: OnvifProfile[];
	suggestedMainStream: string | null;
	suggestedSubStream: string | null;
}

export interface StreamProbeResult {
	success: boolean;
	codec: string | null;
	width: number;
	height: number;
	error: string | null;
}

export interface StorageInfo {
	recordingsPath: string;
	freeBytes: number | null;
	totalBytes: number | null;
	usedBytes: number;
	minFreeGb: number;
	/** Vorschaubilder für die Zeitleiste erzeugen */
	thumbnailsEnabled: boolean;
}

/** Aufnahmen eines Tages in der Zeitzone der Installation (Zeitleiste und Wiedergabe). */
export interface RecordingDay {
	/** Tag als JJJJ-MM-TT */
	date: string;
	today: string;
	timeZoneId: string;
	fromUtc: string;
	toUtc: string;
	/** Abspielbare Segmente in Playlist-Reihenfolge; thumbnails = Bilder im Bildstreifen */
	segments: { id: number; startUtc: string; endUtc: string; thumbnails: number }[];
	/** Ereignisse wie Bewegung; endUtc null = läuft noch; objects = von der KI erkannte, auslösende Objektarten */
	events: { startUtc: string; endUtc: string | null; kind: string; objects: string[] }[];
	previousDate: string | null;
	nextDate: string | null;
	/** Abstand der Vorschaubilder in Sekunden; 0 = vom Admin ausgeschaltet */
	thumbnailSeconds: number;
}

/** Zustand der KI: Off, Loading, Ready oder Unavailable (Grund in reason). */
export interface AiStatus {
	state: 'Off' | 'Loading' | 'Ready' | 'Unavailable';
	reason: string | null;
	modelId: string | null;
	modelName: string | null;
	/** Genutzte Hardware: "GPU" (Intel-Grafik), "CPU" oder "External" (KI-Server, deviceName = Adresse) */
	device: string | null;
	deviceName: string | null;
	/** Grund, warum die Grafik nicht genutzt wird, z. B. "gpuFailed" */
	fallbackReason: string | null;
	averageMs: number | null;
}

export interface AiSettings {
	enabled: boolean;
	modelId: string | null;
	/** "Auto", "GPU" oder "CPU" */
	device: string;
	/** Wo die KI rechnet: "Builtin" (in Little Sister) oder "External" (KI-Server, KServe V2) */
	engine: 'Builtin' | 'External';
	externalUrl: string | null;
	externalModel: string | null;
}

export interface AiOverview {
	settings: AiSettings;
	status: AiStatus;
	/** Sind die OpenVINO-Bibliotheken vorhanden? */
	runtimeAvailable: boolean;
	devices: { id: string; name: string }[];
	/** Grafik-Renderknoten: node null = kein Gerät sichtbar; groupId für --group-add */
	gpu: { node: string | null; accessible: boolean; groupId: number | null };
}

/** Rahmen der KI im Live-Bild, relativ zum Bild (0–1); counts = würde eine Aufnahme auslösen. */
export interface AiLiveBox {
	label: string;
	confidence: number;
	x: number;
	y: number;
	width: number;
	height: number;
	counts: boolean;
}

/** Ergebnis eines von der KI geprüften Bildes (leere Liste = nichts erkannt). */
/** Ergebnis des Testknopfs (F16): Bild als data:-URL, Rahmen und Rechenzeit */
export interface AiTestResult {
	image: string;
	boxes: AiLiveBox[];
	milliseconds: number;
}

export interface AiLiveFrame {
	timeUtc: string;
	boxes: AiLiveBox[];
}

/** Eintrag der Modellauswahl; state zeigt, ob es installiert oder herunterladbar ist. */
export interface AiModel {
	id: string;
	name: string;
	state: 'Installed' | 'Available' | 'Offline' | 'Unknown';
	/** fast, balanced, accurate, veryAccurate; null = eigenes Modell */
	size: string | null;
	recommended: boolean;
	family: string | null;
	approxMegabytes: number | null;
	sizeBytes: number | null;
	license: string | null;
	homepage: string | null;
	source: string | null;
	download: { received: number; total: number | null; done: boolean; error: string | null } | null;
}
