<script lang="ts">
	// Rahmen der KI über dem Live-Bild (Pflichtenheft F12). Liegt ungedreht über dem Bild und rechnet die Rahmen
	// selbst in die Drehung um, damit die Beschriftung lesbar bleibt
	import type { AiLiveBox } from '#lib/api.js';
	import { t } from '#lib/i18n/index.svelte.js';
	import { boxColor } from '#lib/live/ai-boxes.svelte.js';
	import { watchAi } from '#lib/live/status.svelte.js';

	let {
		cameraId,
		aspect,
		rotation = 0
	}: {
		cameraId: string;
		/** Seitenverhältnis des Videos (Breite/Höhe), damit die Rahmen wie das Bild eingepasst werden */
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

	// Schriftgröße und Höhe der Beschriftung in Einheiten des Koordinatensystems (Bildhöhe = 100)
	const fontSize = 2.4;
	const labelHeight = 3.3;

	// Koordinatensystem: Höhe 100, Breite nach angezeigtem Seitenverhältnis; "meet" passt es wie object-fit: contain ein
	const turned = $derived(rotation === 90 || rotation === 270);
	const width = $derived(100 * (turned ? 1 / aspect : aspect));

	/** Rahmen (relativ zum Kamerabild) in die angezeigte Lage drehen. */
	function rotate(b: AiLiveBox): { x: number; y: number; w: number; h: number } {
		switch (rotation) {
			case 90:
				return { x: 1 - b.y - b.height, y: b.x, w: b.height, h: b.width };
			case 180:
				return { x: 1 - b.x - b.width, y: 1 - b.y - b.height, w: b.width, h: b.height };
			case 270:
				return { x: b.y, y: 1 - b.x - b.width, w: b.height, h: b.width };
			default:
				return { x: b.x, y: b.y, w: b.width, h: b.height };
		}
	}

	function label(box: AiLiveBox): string {
		const key = `objects.${box.label}`;
		const name = t(key);
		return `${name === key ? box.label : name} ${Math.round(box.confidence * 100)} %`;
	}
</script>

<svg viewBox="0 0 {width} 100" preserveAspectRatio="xMidYMid meet" aria-hidden="true">
	{#each boxes as box, i (i)}
		{@const color = boxColor(box.label)}
		{@const r = rotate(box)}
		{@const x = r.x * width}
		{@const y = r.y * 100}
		{@const text = label(box)}
		{@const labelY = y >= labelHeight ? y - labelHeight : y}
		{@const labelWidth = text.length * fontSize * 0.56 + 1.6}
		{@const labelX = Math.max(0, Math.min(x, width - labelWidth))}
		<g class:outside={!box.counts}>
			<rect
				{x}
				{y}
				width={r.w * width}
				height={r.h * 100}
				stroke={color}
				vector-effect="non-scaling-stroke"
			/>
			<!-- Beschriftung auf farbigem Feld; Breite grob aus der Zeichenzahl geschätzt -->
			<rect
				class="tag"
				x={labelX}
				y={labelY}
				width={labelWidth}
				height={labelHeight}
				style:fill={color}
			/>
			<text x={labelX + 0.8} y={labelY + labelHeight - 0.75}>{text}</text>
		</g>
	{/each}
</svg>

<style>
	svg {
		position: absolute;
		inset: 0;
		width: 100%;
		height: 100%;
		pointer-events: none;
	}
	rect {
		fill: none;
		stroke-width: 2px;
	}
	rect.tag {
		stroke: none;
	}
	text {
		font-size: 2.4px;
		font-weight: 600;
		fill: #111;
	}
	/* Objekt außerhalb des Erkennungsbereichs: würde nicht auslösen */
	.outside rect {
		stroke-dasharray: 6 4;
	}
	.outside {
		opacity: 0.6;
	}
</style>
