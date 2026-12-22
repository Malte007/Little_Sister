<script lang="ts">
	// Live-Bild einer Kamera; bis das Video läuft, wird ein Standbild gezeigt
	import { onMount } from 'svelte';
	import { fade } from 'svelte/transition';
	import { t } from '#lib/i18n/index.svelte.js';
	import { aiBoxes } from '#lib/live/ai-boxes.svelte.js';
	import { definePlayer, type LivePlayer, type PlayerState } from '#lib/live/player.js';
	import { prefersMse, rememberMse, StallCounter } from '#lib/live/preferred-mode.js';
	import AiBoxes from './AiBoxes.svelte';

	let {
		cameraId,
		hd = false,
		audio = false,
		rotation = 0,
		onlyWhenVisible = false,
		ai = false,
		focused = false
	}: {
		cameraId: string;
		/** Hauptstream statt Substream */
		hd?: boolean;
		/** Ton hörbar; angefordert wird er immer, manche Kameras senden sonst gar nichts */
		audio?: boolean;
		/** Drehung im Uhrzeigersinn; dreht nur die Anzeige, ohne Rechenaufwand */
		rotation?: number;
		/** Stream nur laden, solange die Kachel im sichtbaren Bereich ist */
		onlyWhenVisible?: boolean;
		/** Kamera mit KI-Erkennung: Rahmen der erkannten Objekte einblenden */
		ai?: boolean;
		/** Einzelansicht der Kamera: KI prüft dauernd (nicht in den Kacheln der Übersicht) */
		focused?: boolean;
	} = $props();

	// Seitenverhältnis des laufenden Videos für die Rahmen; bis dahin 16:9
	let aspect = $state(16 / 9);

	let host: HTMLDivElement;
	let player = $state<LivePlayer>();
	let playerState = $state<PlayerState>('connecting');
	let error = $state<string | null>(null);
	// Standbild als Platzhalter; Zeitstempel verhindert ein veraltetes Bild aus dem Browser-Cache
	const poster = $derived(`/api/live/${cameraId}/snapshot?hd=${hd}&t=${Date.now()}`);
	let posterOk = $state(true);

	// go2rtc meldet z. B. "codecs not matched: video:H265 => video:VP8, …", wenn der Browser das Format nicht kann
	const errorText = $derived.by(() => {
		const codec = error?.includes('codecs not matched') ? error.match(/video:(\w+)/)?.[1] : null;
		return codec ? t('live.codecUnsupported', { codec }) : t('live.cameraError');
	});

	// Erst nur WebRTC (geringe Latenz), wie go2rtcs eigener Player. Scheitert das beim ersten Versuch,
	// folgt MSE über die normale Verbindung. Beides in einem Player geht nicht gut: scheitert MSE, schließt
	// er die gemeinsame Verbindung und reißt WebRTC mit. Deshalb läuft die Gegenprobe (siehe startProbe)
	// in einem eigenen, unsichtbaren Player.
	// Reißt die Verbindung später ab (Kamera weg, WLAN schlecht), baut der Player sie selbst neu auf.
	type Mode = 'webrtc' | 'mse';
	const startTimeout = 8000;
	// Steht die Verbindung schon, fehlt nur noch das nächste Vollbild der Kamera. Weil sich alle Zuschauer eine
	// Kameraverbindung teilen, kommt es erst im Takt der Kamera (je nach Einstellung alle 1 bis 20 s). Ein
	// Wechsel des Verfahrens finge mit dem Warten nur von vorn an.
	const keyframeTimeout = 30000;
	const retryDelays = [3000, 5000, 10000, 20000, 30000];
	const stallTimeout = 10000;
	// WebRTC kann verbunden sein und trotzdem nie ein Bild zeigen (z. B. Firefox, dessen Decoder den Stream
	// nicht verträgt). Von „wartet auf das Vollbild“ ist das nur zu unterscheiden, wenn MSE schon Bild hat.
	const probeDelay = 2000;
	const probeGrace = 1500; // Vorsprung für WebRTC: beide bekommen dasselbe Vollbild

	// WebRTC gilt nach dieser Zeit ohne neues Bild als stockend. Der Browser meldet das nicht zuverlässig:
	// In Firefox laufen Abspielzeit und Status weiter, auch wenn das Bild steht.
	const frameTimeout = 3000;
	const stalls = new StallCounter();
	let frames = 0; // gezeigte Bilder des aktuellen Players
	let onScreen = true; // nur mit onlyWhenVisible beobachtet
	let mode: Mode = 'webrtc';
	let workingMode: Mode | null = null; // Verfahren, das zuletzt Bild geliefert hat
	let played = $state(false); // schon einmal Bild gehabt: Standbild nicht mehr nötig
	let attempt = 0;
	let webRtcError: string | null = null;
	let timer: ReturnType<typeof setTimeout> | undefined;
	let watchdog: ReturnType<typeof setInterval> | undefined;
	let probe: LivePlayer | undefined;
	let probeTimer: ReturnType<typeof setTimeout> | undefined;

	function start(next: Mode) {
		clearTimeout(timer);
		stopProbe();
		player?.remove();
		mode = next;
		playerState = 'connecting';
		error = null;

		const element = createPlayer(next);
		player = element;
		frames = 0;
		connect(element);
		countFrames(element);
		awaitPicture();
	}

	function createPlayer(next: Mode) {
		const element = document.createElement('ls-live-video') as LivePlayer;
		element.mode = next;
		// Wie go2rtcs eigener Player: Bild und Ton anfordern
		element.media = 'video,audio';
		if (onlyWhenVisible) element.visibilityThreshold = 0.1;
		element.addEventListener('playerstate', (e) => {
			const { state, detail } = (e as CustomEvent<{ state: PlayerState; detail?: string }>).detail;
			if (element === probe) return onProbeState(state);
			// Ein ersetzter Player meldet sich noch, bis seine Verbindung abgebaut ist
			if (element === player) onPlayerState(state, detail);
		});
		return element;
	}

	const canCountFrames = 'requestVideoFrameCallback' in HTMLVideoElement.prototype;

	/** Zählt die wirklich gezeigten Bilder; an ihnen hängt, ob das Live-Bild läuft. */
	function countFrames(element: LivePlayer) {
		if (!canCountFrames) return;
		const next = () => {
			if (element !== player) return;
			frames++;
			if (playerState === 'connecting') onPlayerState('playing');
			element.video.requestVideoFrameCallback(next);
		};
		element.video.requestVideoFrameCallback(next);
	}

	function connect(element: LivePlayer) {
		host.appendChild(element);
		element.src = `/api/live/${cameraId}/ws?hd=${hd}`;
	}

	function onPlayerState(state: PlayerState, detail?: string) {
		if (state === 'playing') {
			// „playing“ meldet der Browser auch, wenn nur der Ton läuft
			if (mode === 'webrtc' && canCountFrames && frames === 0) return;
			clearTimeout(timer);
			stopProbe();
			const video = player?.video;
			if (video?.videoWidth && video.videoHeight) aspect = video.videoWidth / video.videoHeight;
			workingMode = mode;
			played = true;
			attempt = 0;
		}
		if (state === 'error') return failed(detail ?? null);
		// Bild stockt oder der Player verbindet neu: auch das nicht endlos abwarten
		if (state === 'connecting' && playerState === 'playing') {
			if (mode === 'webrtc' && !paused() && stalls.add()) {
				// Immer neue Aussetzer: nicht jedes Mal abwarten, sondern bei MSE bleiben
				rememberMse();
				return start('mse');
			}
			awaitPicture();
		}
		playerState = state;
	}

	/** Gegenprobe: MSE unsichtbar mitlaufen lassen, solange WebRTC kein Bild hat (Start oder Stocken). */
	function startProbe() {
		// Im Hintergrund oder außerhalb des Sichtbereichs ist kein Bild zu erwarten
		if (paused()) {
			probeTimer = setTimeout(startProbe, probeDelay);
			return;
		}
		probeTimer = undefined;
		probe = createPlayer('mse');
		// Nur durchsichtig: mit display:none gälte er als außerhalb des Sichtbereichs und bliebe getrennt
		probe.style.cssText = 'position: absolute; inset: 0; opacity: 0';
		connect(probe);
	}

	function onProbeState(state: PlayerState) {
		if (state === 'error') return stopProbe();
		if (state !== 'playing' || probeTimer) return;
		// MSE hat Bild; kommt WebRTC nicht gleich nach, funktioniert es in diesem Browser nicht
		probeTimer = setTimeout(() => {
			// Nur merken, wenn WebRTC hier nie Bild hatte; Stocken kann auch am WLAN liegen
			if (workingMode !== 'webrtc') rememberMse();
			promoteProbe('playing');
		}, probeGrace);
	}

	/** Die Gegenprobe ersetzt WebRTC, ohne neu zu verbinden und erneut auf ein Vollbild zu warten. */
	function promoteProbe(state: PlayerState) {
		const element = probe!;
		probe = undefined;
		stopProbe();
		player?.remove();
		element.style.cssText = '';
		player = element;
		frames = 0;
		countFrames(element);
		mode = 'mse';
		awaitPicture();
		onPlayerState(state);
	}

	function stopProbe() {
		clearTimeout(probeTimer);
		probeTimer = undefined;
		probe?.remove();
		probe = undefined;
	}

	/** Tab im Hintergrund oder Kachel nicht im sichtbaren Bereich: Der Player ist dann absichtlich getrennt. */
	function paused() {
		return document.hidden || !onScreen;
	}

	/** Verbindung zum Server steht, es fehlt nur das erste Bild. */
	function isConnected() {
		if (mode === 'webrtc') return player?.pc?.connectionState === 'connected';
		return !!player?.ws && !!player.mseCodecs;
	}

	/** Kein Bild in angemessener Zeit gilt ebenfalls als Fehlschlag. */
	function awaitPicture() {
		clearTimeout(timer);
		if (mode === 'webrtc') {
			stopProbe();
			probeTimer = setTimeout(startProbe, probeDelay);
		}
		let since = Date.now();
		const check = () => {
			// Unsichtbar trennt der Player selbst; die Zeit zählt erst wieder, wenn das Bild zu sehen ist
			if (paused()) since = Date.now();
			const waited = Date.now() - since;
			if (waited >= (isConnected() ? keyframeTimeout : startTimeout)) failed(null);
			else timer = setTimeout(check, 1000);
		};
		timer = setTimeout(check, 1000);
	}

	function failed(detail: string | null) {
		clearTimeout(timer);
		if (mode === 'webrtc') webRtcError = detail ?? webRtcError;

		// WebRTC ohne Erfolg: läuft die Gegenprobe schon, übernimmt sie; beim ersten Versuch sofort MSE probieren
		if (mode === 'webrtc' && probe) return promoteProbe('connecting');
		if (mode === 'webrtc' && workingMode === null) return start('mse');
		stopProbe();

		// Sonst Fehler zeigen und mit wachsender Pause neu verbinden, bevorzugt mit dem bewährten Verfahren
		playerState = 'error';
		error = detail ?? webRtcError;
		timer = setTimeout(
			() => start(workingMode ?? 'webrtc'),
			retryDelays[Math.min(attempt++, retryDelays.length - 1)]
		);
	}

	// Steht das Bild, obwohl eine Verbindung besteht (Kamera liefert nichts mehr), neu verbinden
	function startWatchdog() {
		let lastProgress = -1;
		let lastChange = Date.now();
		watchdog = setInterval(() => {
			const video = player?.video;
			const connected = !!(player?.ws || player?.pc);
			if (!video || !connected || paused() || playerState !== 'playing') {
				lastChange = Date.now();
				return;
			}
			const progress = canCountFrames ? frames : video.currentTime;
			if (progress !== lastProgress) {
				lastProgress = progress;
				lastChange = Date.now();
				return;
			}
			const waited = Date.now() - lastChange;
			if (mode === 'webrtc' && canCountFrames && waited > frameTimeout) {
				lastChange = Date.now();
				onPlayerState('connecting');
			} else if (waited > stallTimeout) {
				lastChange = Date.now();
				failed(null);
			}
		}, 1000);
	}

	// Beim Tab-Wechsel oder Scrollen trennt der Player absichtlich; das zählt nicht als Aussetzer
	function onPauseChange() {
		stalls.reset();
	}

	onMount(() => {
		definePlayer();
		let observer: IntersectionObserver | undefined;
		if (onlyWhenVisible && 'IntersectionObserver' in window) {
			onScreen = false;
			observer = new IntersectionObserver(
				(entries) => {
					onScreen = entries[entries.length - 1].isIntersecting;
					onPauseChange();
				},
				{ threshold: 0.1 }
			);
			observer.observe(host);
		}
		start(prefersMse() ? 'mse' : 'webrtc');
		startWatchdog();
		document.addEventListener('visibilitychange', onPauseChange);
		return () => {
			document.removeEventListener('visibilitychange', onPauseChange);
			clearTimeout(timer);
			clearInterval(watchdog);
			observer?.disconnect();
			stopProbe();
			player?.remove();
		};
	});

	// Ton ein/aus ohne neue Verbindung
	$effect(() => {
		if (player?.video) player.video.muted = !audio;
	});

	const turned = $derived(rotation === 90 || rotation === 270);
</script>

<div class="live">
	<!-- Bei 90°/270° tauschen Breite und Höhe, damit das gedrehte Bild in die Kachel passt -->
	<div class="rotor" class:turned style:transform="translate(-50%, -50%) rotate({rotation}deg)">
		{#if !played && posterOk}
			<img
				src={poster}
				alt=""
				onerror={() => (posterOk = false)}
				transition:fade={{ duration: 200 }}
			/>
		{/if}
		<div class="player" bind:this={host}></div>
	</div>
	{#if ai && aiBoxes.visible && playerState === 'playing'}
		<AiBoxes {cameraId} {aspect} {rotation} {focused} />
	{/if}
	{#if playerState !== 'playing'}
		<div class="overlay" transition:fade={{ duration: 200 }}>
			{#if playerState === 'error'}
				<span class="error" title={error ?? ''}>{errorText}</span>
			{:else}
				<span class="spinner" aria-label={t('live.connecting')}></span>
			{/if}
		</div>
	{/if}
</div>

<style>
	.live {
		position: relative;
		aspect-ratio: 16 / 9;
		background: #000;
		overflow: hidden;
		container-type: size;
	}
	.rotor {
		position: absolute;
		left: 50%;
		top: 50%;
		width: 100cqw;
		height: 100cqh;
	}
	.rotor.turned {
		width: 100cqh;
		height: 100cqw;
	}
	.player,
	img {
		position: absolute;
		inset: 0;
		width: 100%;
		height: 100%;
	}
	img {
		object-fit: contain;
		filter: blur(2px) brightness(0.7);
	}
	.overlay {
		position: absolute;
		inset: 0;
		display: grid;
		place-items: center;
		pointer-events: none;
	}
	.spinner {
		width: 2rem;
		height: 2rem;
		border: 3px solid rgb(255 255 255 / 0.25);
		border-top-color: #fff;
		border-radius: 50%;
		animation: spin 0.9s linear infinite;
	}
	.error {
		color: #fff;
		background: color-mix(in srgb, var(--danger) 70%, transparent);
		padding: 0.3rem 0.8rem;
		margin: 0 1rem;
		text-align: center;
		border-radius: 999px;
		font-size: 0.85rem;
	}
	@keyframes spin {
		to {
			transform: rotate(360deg);
		}
	}
</style>
