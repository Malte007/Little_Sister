<script lang="ts">
	// Rahmen der KI über dem Live-Bild (Pflichtenheft F12): empfängt die Erkennungen per SignalR
	import type { AiLiveBox } from '#lib/api.js';
	import { watchAi } from '#lib/live/status.svelte.js';
	import AiBoxOverlay from './AiBoxOverlay.svelte';

	let {
		cameraId,
		aspect,
		rotation = 0
	}: {
		cameraId: string;
		/** Seitenverhältnis des Videos (Breite/Höhe) */
		aspect: number;
		/** Drehung des Bildes im Uhrzeigersinn (0, 90, 180, 270) */
		rotation?: number;
	} = $props();

	// Ohne neue Meldung verschwinden die Rahmen (KI pausiert, Verbindung weg)
	const staleAfter = 2500;
	let boxes = $state<AiLiveBox[]>([]);
	let receivedAt = 0;

	$effect(() => {
		const stop = watchAi(cameraId, (frame) => {
			boxes = frame.boxes;
			receivedAt = Date.now();
		});
		const timer = setInterval(() => {
			if (boxes.length > 0 && Date.now() - receivedAt > staleAfter) boxes = [];
		}, 500);
		return () => {
			stop();
			clearInterval(timer);
			boxes = [];
		};
	});
</script>

<AiBoxOverlay {boxes} {aspect} {rotation} />
