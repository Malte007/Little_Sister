<script lang="ts">
	// Zeitleiste fürs Handy: feste Mittellinie, die Zeit darunter wird mit dem Finger verschoben.
	// Loslassen springt an die Stelle unter der Linie, kurzes Antippen springt zur getippten Uhrzeit.
	// Liegt dort keine Aufnahme, rastet sie nur ein, wenn die nächste Aufnahme nah ist (siehe snapPx).
	import { i18n, t } from '#lib/i18n/index.svelte.js';
	import { eventColor } from '#lib/live/ai-boxes.svelte.js';
	import { ticks, zoneOffset, type Range } from '#lib/playback/timeline.js';

	let {
		from,
		to,
		ranges,
		events,
		position,
		timeZone,
		onseek
	}: {
		/** Tagesanfang und -ende in ms seit 1970 */
		from: number;
		to: number;
		ranges: Range[];
		events: (Range & { objects: string[] })[];
		position: number | null;
		timeZone: string;
		/** reach: so viele ms darf die nächste Aufnahme entfernt sein, damit dorthin gesprungen wird */
		onseek: (wall: number, reach: number) => void;
	} = $props();

	/** Sichtbarer Ausschnitt: zwei Stunden über die ganze Breite */
	const span = 2 * 3_600_000;
	let width = $state(0);
	const msPerPx = $derived(width > 0 ? span / width : 0);
	/** Einrastweite in Pixeln: etwa eine Fingerbreite rechts der Mittellinie */
	const snapPx = 24;
	const reach = $derived(snapPx * msPerPx);

	// Beim Ziehen gilt die gezogene Uhrzeit, sonst die Abspielposition
	let drag = $state<{ x: number; base: number; moved: boolean } | null>(null);
	let dragTime = $state<number | null>(null);
	const center = $derived(dragTime ?? position ?? from);
	const viewStart = $derived(center - span / 2);
	const viewEnd = $derived(center + span / 2);
	const pct = (time: number) => ((time - viewStart) / span) * 100;
	const clamp = (time: number) => Math.min(Math.max(time, from), to);

	const clock = $derived(
		new Intl.DateTimeFormat(i18n.language, { timeZone, hour: '2-digit', minute: '2-digit' })
	);
	const labels = $derived(
		ticks(Math.max(viewStart, from), Math.min(viewEnd, to), 30 * 60_000, (x) =>
			zoneOffset(timeZone, x)
		)
	);
	const visible = (r: Range) => r.end > viewStart && r.start < viewEnd;

	function down(e: PointerEvent) {
		(e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
		drag = { x: e.clientX, base: center, moved: false };
	}

	function move(e: PointerEvent) {
		if (!drag) return;
		const dx = e.clientX - drag.x;
		if (Math.abs(dx) > 4) drag.moved = true;
		if (drag.moved) dragTime = clamp(drag.base - dx * msPerPx);
	}

	function up(e: PointerEvent) {
		if (!drag) return;
		const target = drag.moved
			? dragTime
			: clamp(
					center +
						(e.clientX -
							(e.currentTarget as HTMLElement).getBoundingClientRect().left -
							width / 2) *
							msPerPx
				);
		drag = null;
		dragTime = null;
		if (target !== null) onseek(target, reach);
	}

	/** Pfeiltasten verschieben um eine Minute */
	function key(e: KeyboardEvent) {
		if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
		e.preventDefault();
		onseek(clamp(center + (e.key === 'ArrowLeft' ? -60_000 : 60_000)), reach);
	}
</script>

<div
	class="scrubber"
	bind:clientWidth={width}
	role="slider"
	tabindex="0"
	aria-label={t('playback.timeline')}
	aria-valuemin={from}
	aria-valuemax={to}
	aria-valuenow={center}
	aria-valuetext={clock.format(center)}
	onpointerdown={down}
	onpointermove={move}
	onpointerup={up}
	onpointercancel={() => ((drag = null), (dragTime = null))}
	onkeydown={key}
>
	<div class="labels" aria-hidden="true">
		{#each labels as l (l)}
			<span style:left="{pct(l)}%">{clock.format(l)}</span>
		{/each}
	</div>
	<div class="track" aria-hidden="true">
		<!-- Außerhalb des Tages dunkler -->
		<span class="outside" style:left="0" style:width="{Math.max(0, pct(from))}%"></span>
		<span class="outside" style:left="{Math.min(100, pct(to))}%" style:right="0"></span>
		{#each ranges.filter(visible) as r (r.start)}
			<span class="range" style:left="{pct(r.start)}%" style:width="{pct(r.end) - pct(r.start)}%"
			></span>
		{/each}
		{#each events.filter(visible) as ev (ev.start)}
			<span
				class="event"
				style:left="{pct(ev.start)}%"
				style:width="max(3px, {pct(ev.end) - pct(ev.start)}%)"
				style:background={ev.objects.length ? eventColor(ev.objects) : 'var(--motion)'}
			></span>
		{/each}
	</div>
	<span class="line" aria-hidden="true"></span>
	{#if dragTime !== null}
		<span class="bubble">{clock.format(dragTime)}</span>
	{/if}
</div>

<style>
	.scrubber {
		position: relative;
		height: 4.25rem;
		overflow: hidden;
		touch-action: none;
		user-select: none;
		cursor: grab;
		background: var(--bg-raised);
		border: 1px solid var(--border);
		border-radius: 14px;
	}
	.scrubber:focus-visible {
		outline: 2px solid var(--accent);
		outline-offset: 2px;
	}
	.labels span {
		position: absolute;
		top: 0.4rem;
		translate: -50%;
		font-size: 0.72rem;
		white-space: nowrap;
		color: var(--text-muted);
		font-variant-numeric: tabular-nums;
	}
	.track {
		position: absolute;
		left: 0;
		right: 0;
		top: 1.9rem;
		height: 1.3rem;
		background: var(--bg-input);
	}
	.track span {
		position: absolute;
		top: 0;
		bottom: 0;
	}
	.outside {
		background: var(--bg);
	}
	.range {
		background: color-mix(in srgb, var(--accent) 40%, transparent);
	}
	.event {
		opacity: 0.95;
	}
	.line {
		position: absolute;
		left: 50%;
		top: 1.5rem;
		bottom: 0.4rem;
		width: 3px;
		margin-left: -1.5px;
		border-radius: 2px;
		background: var(--text);
		box-shadow: 0 0 0 2px var(--bg-raised);
	}
	.bubble {
		position: absolute;
		left: 50%;
		top: 0.2rem;
		translate: -50%;
		padding: 0 0.4rem;
		border-radius: 6px;
		font-size: 0.75rem;
		font-weight: 700;
		color: var(--on-accent);
		background: var(--accent);
	}
</style>
