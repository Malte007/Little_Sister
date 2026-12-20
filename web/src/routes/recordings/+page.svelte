<script lang="ts">
	// Wiedergabe einer oder mehrerer Kameras über eine gemeinsame Zeitleiste: Tag wählen, springen,
	// Kameras hinzufügen oder wechseln, Zeitraum als MP4 exportieren.
	// Die Uhrzeit gibt die führende Kamera vor (siehe sync.ts), die anderen folgen ihr.
	import { onMount, untrack } from 'svelte';
	import { goto, invalidate } from '$app/navigation';
	import Icon from '#lib/components/Icon.svelte';
	import ToggleButton from '#lib/components/ToggleButton.svelte';
	import PlaybackVideo from '#lib/components/PlaybackVideo.svelte';
	import Timeline from '#lib/components/Timeline.svelte';
	import EventList from '#lib/components/EventList.svelte';
	import Scrubber from '#lib/components/Scrubber.svelte';
	import { collectEvents, lastDays, type ListEvent } from '#lib/playback/events.js';
	import AiBoxOverlay from '#lib/components/AiBoxOverlay.svelte';
	import { aiBoxes, hasAiBoxes, setAiBoxesVisible } from '#lib/live/ai-boxes.svelte.js';
	import { PlaybackDetections } from '#lib/playback/detections.svelte.js';
	import { i18n, t } from '#lib/i18n/index.svelte.js';
	import {
		buildMap,
		eventNeighbor,
		mergeRanges,
		toMedia,
		toWall,
		mediaLength
	} from '#lib/playback/timeline.js';
	import {
		eventTargets,
		followTargets,
		jumpTolerance,
		leaderAt,
		maxCameras,
		nextRecording,
		settleJump,
		snapTarget,
		thumbnailAt
	} from '#lib/playback/sync.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();
	const cams = $derived(data.selected);
	const days = $derived(data.days);
	const day = $derived(days[0]);
	const isToday = $derived(day ? day.date === day.today : false);
	const from = $derived(day ? Date.parse(day.fromUtc) : 0);
	const to = $derived(day ? Date.parse(day.toUtc) : 0);
	const maps = $derived(days.map((d) => buildMap(d.segments)));
	// Bewegungen je Kamera; eine laufende reicht bis jetzt
	const events = $derived(
		days.map((d) =>
			d.events.map((e) => ({
				start: Date.parse(e.startUtc),
				end: e.endUtc ? Date.parse(e.endUtc) : Date.now(),
				objects: e.objects ?? []
			}))
		)
	);
	// Sprungziele für „‹ Bewegung ›“: wo die Wiedergabe nach dem Sprung wirklich steht
	const eventStarts = $derived(
		eventTargets(
			maps,
			events.flat().map((e) => e.start)
		)
	);
	const lanes = $derived(
		cams.map((c, i) => ({
			label: c.name,
			ranges: mergeRanges(maps[i] ?? []),
			events: events[i] ?? []
		}))
	);
	const hasRecordings = $derived(maps.some((m) => m.length > 0));
	// Blättern zum nächstgelegenen Tag, an dem irgendeine der Kameras etwas aufgenommen hat
	const previousDate = $derived(
		days
			.map((d) => d.previousDate)
			.reduce<string | null>((a, b) => (b && (!a || b > a) ? b : a), null)
	);
	const nextDate = $derived(
		days.map((d) => d.nextDate).reduce<string | null>((a, b) => (b && (!a || b < a) ? b : a), null)
	);
	const unselected = $derived(data.cameras.filter((c) => !cams.some((s) => s.id === c.id)));
	const playlistOf = (id: string) => `/api/recordings/${id}/day/${day?.date}/index.m3u8`;

	// Kachelraster: 1, 2×1, 2×2, 3×2, 3×3
	const columns = $derived(cams.length <= 1 ? 1 : cams.length <= 4 ? 2 : 3);
	const rows = $derived(Math.ceil(cams.length / columns));

	const players: Record<string, ReturnType<typeof PlaybackVideo> | undefined> = $state({});

	// KI-Rahmen (F15): je Kamera die gespeicherten Erkennungen, Seitenverhältnis des angezeigten Videos
	const detections = new Map<string, PlaybackDetections>();
	function detectionsOf(id: string): PlaybackDetections {
		let d = detections.get(id);
		if (!d) detections.set(id, (d = new PlaybackDetections(id)));
		return d;
	}
	const aspects: Record<string, number> = $state({});
	/** Der Browser dreht das Video selbst und meldet die gedrehte Größe; die Rahmen brauchen die ungedrehte */
	function sourceAspect(id: string, rotation: number): number {
		const shown = aspects[id] ?? 16 / 9;
		return rotation === 90 || rotation === 270 ? 1 / shown : shown;
	}
	// Knopf „Rahmen an/aus“ nur bei Kameras mit KI-Erkennung oder gespeicherten KI-Ereignissen
	const showBoxToggle = $derived(
		cams.some(hasAiBoxes) || days.some((d) => d.events.some((e) => e.objects?.length))
	);
	let playing = $state(true);
	let rate = $state(1);
	let audioCamera = $state<string | null>(null);
	/** Aktuelle Uhrzeit der Wiedergabe (ms seit 1970) */
	let position = $state<number | null>(null);
	/** Index der Kamera, die gerade die Uhrzeit vorgibt */
	let leader = -1;
	/** Steht der Zeiger bewusst in einer Lücke? Dann läuft nichts, bis wieder gesprungen oder abgespielt wird. */
	let parked = false;
	/** Lief die Wiedergabe vor dem Halt in der Lücke? Dann geht es nach dem nächsten Sprung weiter. */
	let resumeAfterGap = false;
	// Neuaufbau der Player, z. B. wenn heute neue Aufnahmen dazukommen
	let reload = $state(0);

	// Startzeit bei neuem Tag: gewünschte Uhrzeit, heute die letzten fünf Minuten, sonst die erste Aufnahme.
	// Das minütliche Auffrischen und das Ändern der Kameraauswahl lassen sie unverändert.
	// Läuft vor dem Aufbau der Player, damit diese gleich an der richtigen Stelle beginnen.
	$effect.pre(() => {
		void day?.date;
		untrack(() => {
			const at = data.at ? Date.parse(data.at) : NaN;
			const latest = Math.max(...maps.map((m) => m.at(-1)?.end ?? -Infinity));
			const wanted = !Number.isNaN(at)
				? at
				: isToday && Number.isFinite(latest)
					? latest - 300_000
					: from;
			position = leaderAt(maps, wanted) >= 0 ? wanted : nextRecording(maps, wanted);
			leader = position === null ? -1 : leaderAt(maps, position);
			parked = false;
		});
	});

	/** Startposition eines neu erzeugten Players passend zur aktuellen Uhrzeit. */
	function startOf(i: number): number {
		const map = maps[i] ?? [];
		return position === null ? 0 : (toMedia(map, position) ?? mediaLength(map));
	}

	/** Bringt alle Kameras auf die aktuelle Uhrzeit; force = sofort springen (z. B. nach einem Klick). */
	function sync(force: boolean) {
		if (position === null) return;
		let next = leaderAt(maps, position);
		if (next < 0) {
			// Keine Kamera hat hier eine Aufnahme: zur nächsten springen
			const later = nextRecording(maps, position);
			if (later === null) return;
			position = later;
			next = leaderAt(maps, later);
			force = true;
		}
		const targets = followTargets(maps, position, leader, next, force);
		leader = next;
		const tolerance = force ? 0.3 : Math.max(1, rate * 0.5);
		cams.forEach((c, i) => {
			if (targets[i] !== undefined) players[c.id]?.follow(targets[i], tolerance);
		});
	}

	function onTime(id: string, media: number) {
		const i = cams.findIndex((c) => c.id === id);
		if (parked || i < 0 || (leader >= 0 && i !== leader)) return;
		const wall = toWall(maps[i], media);
		if (wall === null) return;
		// Springt die führende Kamera über eine Lücke, prüfen, ob andere Kameras dazwischen aufnehmen
		position =
			position !== null && leader === i && wall - position > jumpTolerance(rate)
				? settleJump(maps, i, position, wall)
				: wall;
		sync(false);
	}

	/**
	 * Springt zur Uhrzeit. Liegt dort keine Aufnahme, geht es zur nächsten, sofern sie höchstens reach ms
	 * entfernt ist (Standard: beliebig weit); sonst bleibt der Zeiger in der Lücke stehen und alles pausiert.
	 */
	function seekWall(wall: number, reach = Infinity) {
		const target = snapTarget(maps, wall, reach);
		position = target ?? wall;
		if (target === null) {
			if (!parked) resumeAfterGap = playing;
			parked = true;
			playing = false;
			cams.forEach((c) => players[c.id]?.follow(null, 0));
			return;
		}
		leaveGap();
		sync(true);
	}

	/** Aus der Lücke heraus: Wiedergabe wieder aufnehmen, wenn sie vorher lief */
	function leaveGap() {
		if (!parked) return;
		parked = false;
		if (resumeAfterGap) playing = true;
	}

	/** Abspielen/Pause; in einer Lücke geht es bei der nächsten Aufnahme los */
	function togglePlay() {
		if (parked && !playing && position !== null) {
			const next = nextRecording(maps, position);
			if (next === null) return;
			parked = false;
			position = next;
			playing = true;
			sync(true);
			return;
		}
		playing = !playing;
	}

	// Heute wächst die Aufnahme weiter: Zeitleiste jede Minute auffrischen
	onMount(() => {
		const timer = setInterval(() => {
			if (isToday && !document.hidden) invalidate('app:recording-day');
		}, 60_000);
		return () => clearInterval(timer);
	});

	// Video der führenden Kamera zu Ende: mit einer anderen Kamera weiter oder heute neue Segmente holen
	async function ended(id: string) {
		const i = cams.findIndex((c) => c.id === id);
		if (i !== leader || position === null) return;
		const other = nextRecording(maps, position + 1, i);
		if (other !== null) {
			position = other;
			sync(true);
			return;
		}
		if (!isToday) {
			playing = false;
			return;
		}
		const last = position;
		await invalidate('app:recording-day');
		const next = nextRecording(maps, last + 1);
		if (next === null) {
			playing = false;
			return;
		}
		position = next;
		playing = true;
		reload++;
	}

	/** Neue Kameraauswahl oder neuer Tag; beim Wechsel der Kameras bleibt die Uhrzeit erhalten. */
	function navigate(ids: string[], date = day?.date, keepTime = true) {
		const params = new URLSearchParams({ cameras: ids.join(',') });
		if (date) params.set('date', date);
		if (keepTime && position !== null) params.set('t', new Date(position).toISOString());
		goto(`?${params}`, { reset: false });
	}
	const ids = $derived(cams.map((c) => c.id));
	const changeDate = (date: string | null) => date && navigate(ids, date, false);
	const addCamera = (id: string) => id && navigate([...ids, id]);
	const swapCamera = (index: number, id: string) =>
		navigate(ids.map((c, i) => (i === index ? id : c)));
	const removeCamera = (id: string) => {
		if (audioCamera === id) audioCamera = null;
		navigate(ids.filter((c) => c !== id));
	};

	// Export: Anfang und Ende an der aktuellen Position setzen oder auf der Zeitleiste ziehen
	let selection = $state<{ start: number | null; end: number | null }>({ start: null, end: null });
	const maxExport = 24 * 3_600_000;
	const exportError = $derived.by(() => {
		const { start: s, end: e } = selection;
		if (s === null || e === null) return null;
		if (e <= s) return t('playback.endBeforeStart');
		if (e - s > maxExport) return t('playback.exportTooLong');
		return null;
	});
	const exportQuery = $derived(
		selection.start !== null && selection.end !== null && !exportError
			? `fromUtc=${new Date(selection.start).toISOString()}&toUtc=${new Date(selection.end).toISOString()}`
			: null
	);

	// Neuer Tag: Auswahl verwerfen
	$effect(() => {
		void day?.date;
		selection = { start: null, end: null };
	});

	const clock = $derived(
		new Intl.DateTimeFormat(i18n.language, {
			timeZone: day?.timeZoneId,
			hour: '2-digit',
			minute: '2-digit',
			second: '2-digit'
		})
	);
	const longDate = $derived(
		new Intl.DateTimeFormat(i18n.language, {
			timeZone: day?.timeZoneId,
			weekday: 'long',
			day: 'numeric',
			month: 'long',
			year: 'numeric'
		})
	);
	// Frühester Tag, den die Datumsauswahl anbietet
	const firstDate = $derived.by(() => {
		const oldest = cams
			.map((c) => c.storage.oldestUtc)
			.filter((o): o is string => !!o)
			.sort()[0];
		return oldest && day
			? new Intl.DateTimeFormat('en-CA', { timeZone: day.timeZoneId }).format(Date.parse(oldest))
			: day?.date;
	});

	// Handy (schmaler Bildschirm): eine Kamera, Zeitleiste zum Ziehen, Export als Fenster von unten
	let mobile = $state(false);
	onMount(() => {
		const query = matchMedia('(max-width: 768px)');
		mobile = query.matches;
		const change = (e: MediaQueryListEvent) => (mobile = e.matches);
		query.addEventListener('change', change);
		return () => query.removeEventListener('change', change);
	});
	$effect(() => {
		if (mobile && cams.length > 1) untrack(() => navigate([ids[0]]));
	});

	// Ereignisliste: antippen springt hin und wählt das Ereignis gleich für den Export aus
	const listEvents = $derived(collectEvents(events));
	function pickEvent(e: ListEvent) {
		seekWall(e.start);
		selection = { start: e.start, end: e.end };
	}
	const thumbnailOf = $derived(
		day && day.thumbnailSeconds > 0
			? (lane: number, time: number) => thumbnailAt(maps[lane] ?? [], time, day.thumbnailSeconds)
			: undefined
	);

	/** Um ms vor- oder zurückspringen, innerhalb des Tages; zurück in eine Lücke bleibt dort stehen */
	function skip(ms: number) {
		if (position !== null)
			seekWall(Math.min(Math.max(position + ms, from), to), ms < 0 ? 0 : Infinity);
	}
	const rates = [1, 2, 4, 8];
	const cycleRate = () => (rate = rates[(rates.indexOf(rate) + 1) % rates.length]);
	const previousEvent = $derived(
		position === null ? null : eventNeighbor(eventStarts, position, -1)
	);
	const nextEvent = $derived(position === null ? null : eventNeighbor(eventStarts, position, 1));

	// Tage zum Antippen (Handy): die letzten sieben bis heute
	const weekday = $derived(
		new Intl.DateTimeFormat(i18n.language, { weekday: 'short', timeZone: 'UTC' })
	);
	const dayChips = $derived(
		day
			? lastDays(day.today, 7).map((date) => ({
					date,
					label: date === day.today ? t('playback.today') : weekday.format(Date.parse(date)),
					number: Number(date.slice(8))
				}))
			: []
	);

	let exportOpen = $state(false);

	// Tastatur: Leertaste spielt/pausiert, sofern kein Eingabefeld aktiv ist
	function keydown(e: KeyboardEvent) {
		const target = e.target as HTMLElement;
		if (e.key !== ' ' || ['INPUT', 'SELECT', 'BUTTON', 'TEXTAREA'].includes(target.tagName)) return;
		e.preventDefault();
		togglePlay();
	}
</script>

<svelte:window onkeydown={keydown} />

{#if !day}
	<h1>{t('playback.title')}</h1>
	<p class="muted">
		{data.noAccess ? t('playback.noRecordingsAccess') : t('playback.noCameras')}
	</p>
{:else}
	<div class="head">
		<div>
			<a class="back muted" href={cams.length === 1 ? `/live/${cams[0].id}` : '/'}>
				← {t('playback.toLive')}
			</a>
			<h1>{t('playback.title')}</h1>
		</div>
		<div class="controls only-desktop">
			{#if unselected.length > 0 && cams.length < maxCameras}
				<select
					aria-label={t('playback.addCamera')}
					value=""
					onchange={(e) => addCamera(e.currentTarget.value)}
				>
					<option value="" disabled>+ {t('playback.addCamera')}</option>
					{#each unselected as c (c.id)}
						<option value={c.id}>{c.name}</option>
					{/each}
				</select>
			{/if}
			<div class="date">
				<button
					class="secondary"
					disabled={!previousDate}
					onclick={() => changeDate(previousDate)}
					aria-label={t('playback.previousDay')}>‹</button
				>
				<input
					type="date"
					value={day.date}
					min={firstDate}
					max={day.today}
					aria-label={t('playback.date')}
					onchange={(e) => changeDate(e.currentTarget.value)}
				/>
				<button
					class="secondary"
					disabled={!nextDate}
					onclick={() => changeDate(nextDate)}
					aria-label={t('playback.nextDay')}>›</button
				>
			</div>
		</div>
	</div>

	<p class="muted day">{longDate.format(from)}</p>

	<div class="day-chips only-mobile" role="group" aria-label={t('playback.date')}>
		{#each dayChips as c (c.date)}
			<button
				type="button"
				class:on={c.date === day.date}
				aria-pressed={c.date === day.date}
				onclick={() => changeDate(c.date)}
			>
				<span>{c.label}</span><strong>{c.number}</strong>
			</button>
		{/each}
		<label class="calendar" title={t('playback.date')}>
			<Icon name="calendar" />
			<input
				type="date"
				value={day.date}
				min={firstDate}
				max={day.today}
				aria-label={t('playback.date')}
				onchange={(e) => changeDate(e.currentTarget.value)}
			/>
		</label>
	</div>

	<div class="stage" style:--columns={columns} style:--rows={rows} style:--lanes={cams.length}>
		{#each cams as cam, i (cam.id)}
			<div class="card tile">
				<div class="tile-bar">
					<select
						aria-label={t('playback.camera')}
						value={cam.id}
						onchange={(e) => swapCamera(i, e.currentTarget.value)}
					>
						<option value={cam.id}>{cam.name}</option>
						{#each unselected as c (c.id)}
							<option value={c.id}>{c.name}</option>
						{/each}
					</select>
					{#if (maps[i]?.length ?? 0) > 0}
						<ToggleButton
							compact
							pressed={audioCamera === cam.id}
							icon={audioCamera === cam.id ? 'soundOn' : 'soundOff'}
							label={audioCamera === cam.id ? t('live.audioOn') : t('live.audioOff')}
							onclick={() => (audioCamera = audioCamera === cam.id ? null : cam.id)}
						/>
					{/if}
					{#if cams.length > 1}
						<button
							class="tool"
							title={t('playback.removeCamera')}
							aria-label={t('playback.removeCamera')}
							onclick={() => removeCamera(cam.id)}>✕</button
						>
					{/if}
				</div>
				{#if (maps[i]?.length ?? 0) > 0}
					{#key `${playlistOf(cam.id)}#${reload}`}
						<PlaybackVideo
							bind:this={players[cam.id]}
							src={playlistOf(cam.id)}
							start={startOf(i)}
							{rate}
							{playing}
							audio={audioCamera === cam.id}
							ontime={(m) => onTime(cam.id, m)}
							onended={() => ended(cam.id)}
							onblocked={() => (playing = false)}
							bind:aspect={aspects[cam.id]}
						>
							{#if aiBoxes.visible && position !== null}
								<AiBoxOverlay
									boxes={detectionsOf(cam.id).at(position)}
									aspect={sourceAspect(cam.id, cam.rotation)}
									rotation={cam.rotation}
								/>
							{/if}
						</PlaybackVideo>
					{/key}
				{:else}
					<div class="empty">
						<p>{t('playback.noRecordings')}</p>
					</div>
				{/if}
			</div>
		{/each}
	</div>

	{#if hasRecordings}
		<div class="bar">
			<div class="transport">
				<button
					type="button"
					class="secondary round"
					disabled={previousEvent === null}
					aria-label={t('playback.previousEvent')}
					title={t('playback.previousEvent')}
					onclick={() => previousEvent !== null && seekWall(previousEvent)}
				>
					<Icon name="previous" />
				</button>
				<button
					type="button"
					class="secondary step"
					aria-label={t('playback.back10')}
					onclick={() => skip(-10_000)}>−10 s</button
				>
				<button
					type="button"
					class="play"
					aria-label={playing ? t('playback.pause') : t('playback.play')}
					onclick={togglePlay}
				>
					<Icon name={playing ? 'pause' : 'play'} size={24} />
					<span class="only-desktop">{playing ? t('playback.pause') : t('playback.play')}</span>
				</button>
				<button
					type="button"
					class="secondary step"
					aria-label={t('playback.forward10')}
					onclick={() => skip(10_000)}>+10 s</button
				>
				<button
					type="button"
					class="secondary round"
					disabled={nextEvent === null}
					aria-label={t('playback.nextEvent')}
					title={t('playback.nextEvent')}
					onclick={() => nextEvent !== null && seekWall(nextEvent)}
				>
					<Icon name="next" />
				</button>
			</div>
			<span class="clock">{position !== null ? clock.format(position) : '–'}</span>
			<div class="segmented only-desktop" role="group" aria-label={t('playback.speed')}>
				{#each rates as r (r)}
					<button class:active={rate === r} onclick={() => (rate = r)}>{r}×</button>
				{/each}
			</div>
			<button
				type="button"
				class="secondary step only-mobile"
				aria-label={t('playback.speed')}
				onclick={cycleRate}>{rate}×</button
			>
			{#if showBoxToggle}
				<ToggleButton
					pressed={aiBoxes.visible}
					icon="boxes"
					compact={mobile}
					label={t('live.boxes')}
					title={t('live.boxesHint')}
					onclick={() => setAiBoxesVisible(!aiBoxes.visible)}
				/>
			{/if}
		</div>
	{/if}

	{#if mobile}
		<Scrubber
			{from}
			{to}
			ranges={lanes[0]?.ranges ?? []}
			events={lanes[0]?.events ?? []}
			{position}
			timeZone={day.timeZoneId}
			onseek={seekWall}
		/>
	{:else}
		<div class="card timeline">
			<Timeline
				{from}
				{to}
				{lanes}
				{position}
				{selection}
				timeZone={day.timeZoneId}
				onseek={seekWall}
				onselect={(start, end) => (selection = { start, end })}
				thumbnail={thumbnailOf}
			/>
		</div>
	{/if}

	{#if hasRecordings}
		<div class="card event-card">
			<EventList
				events={listEvents}
				cameraNames={cams.map((c) => c.name)}
				{position}
				{clock}
				thumbnail={thumbnailOf}
				onpick={pickEvent}
			/>
		</div>
	{/if}

	{#if hasRecordings}
		{#if mobile}
			<button type="button" class="secondary export-open" onclick={() => (exportOpen = true)}>
				<Icon name="download" />{t('playback.export')}
			</button>
			{#if exportOpen}
				<button
					type="button"
					class="sheet-backdrop"
					tabindex="-1"
					aria-label={t('common.close')}
					onclick={() => (exportOpen = false)}
				></button>
			{/if}
		{/if}
		<section class="card export" class:sheet={mobile} class:open={exportOpen}>
			{#if mobile}<span class="grip" aria-hidden="true"></span>{/if}
			<h2>{t('playback.export')}</h2>
			<p class="muted">{mobile ? t('playback.exportHintTouch') : t('playback.exportHint')}</p>
			<div class="export-row">
				<button
					class="secondary"
					disabled={position === null}
					onclick={() => (selection = { ...selection, start: position })}
				>
					{t('playback.setStart')}
					{selection.start !== null ? clock.format(selection.start) : ''}
				</button>
				<button
					class="secondary"
					disabled={position === null}
					onclick={() => (selection = { ...selection, end: position })}
				>
					{t('playback.setEnd')}
					{selection.end !== null ? clock.format(selection.end) : ''}
				</button>
				{#if exportQuery}
					<!-- Je Kamera eine eigene Datei -->
					{#each cams as cam, i (cam.id)}
						{#if (maps[i]?.length ?? 0) > 0}
							<a class="button" href="/api/recordings/{cam.id}/export?{exportQuery}" download>
								{cams.length > 1
									? t('playback.downloadFor', { name: cam.name })
									: t('playback.download')}
							</a>
						{/if}
					{/each}
				{/if}
				{#if selection.start !== null || selection.end !== null}
					<button class="secondary" onclick={() => (selection = { start: null, end: null })}>
						{t('playback.clear')}
					</button>
				{/if}
			</div>
			{#if exportError}<p class="error">{exportError}</p>{/if}
		</section>
	{/if}
{/if}

<style>
	.head {
		display: flex;
		justify-content: space-between;
		align-items: flex-end;
		gap: 1rem;
		flex-wrap: wrap;
		margin-bottom: 0.25rem;
	}
	.back {
		font-size: 0.875rem;
		text-decoration: none;
	}
	h1 {
		margin-top: 0.25rem;
	}
	.day {
		margin-bottom: 1rem;
	}
	.controls,
	.date,
	.bar,
	.export-row {
		display: flex;
		align-items: center;
		gap: 0.75rem;
		flex-wrap: wrap;
	}
	.date {
		gap: 0.35rem;
	}
	.date button {
		padding: 0.45rem 0.75rem;
	}
	.date input,
	.controls select {
		width: auto;
	}
	/* So groß wie möglich, ohne die Zeitleiste aus dem Bild zu schieben; bei mehreren Kameras als Raster */
	.stage {
		position: relative;
		left: 50%;
		translate: -50%;
		/* Abzüglich Kopf, Steuerleiste und Zeitleiste (wächst mit jeder Spur) sowie der Leiste je Kachelreihe */
		--video-height: calc(
			100dvh - 26rem - max(0rem, var(--lanes) * 1.4rem - 2.6rem) - var(--rows) * 3rem
		);
		width: min(
			calc(100vw - 3rem),
			calc(var(--video-height) * 16 / 9 * var(--columns) / var(--rows))
		);
		min-width: min(100%, 20rem);
		display: grid;
		grid-template-columns: repeat(var(--columns), minmax(0, 1fr));
		gap: 0.5rem;
	}
	.tile {
		padding: 0;
		overflow: hidden;
	}
	/* Kopf jeder Kachel: Kameraauswahl, Ton, Entfernen – gut sichtbar wie die übrigen Bedienelemente */
	.tile-bar {
		display: flex;
		align-items: center;
		gap: 0.4rem;
		padding: 0.4rem;
		background: var(--bg-input);
		border-bottom: 1px solid var(--border);
	}
	.tile-bar select {
		width: auto;
		flex: 1;
		min-width: 0;
		padding: 0.35rem 0.6rem;
		font-size: 0.9rem;
		font-weight: 600;
		background-color: var(--bg-raised);
		border-color: color-mix(in srgb, var(--text-muted) 50%, transparent);
	}
	.tool {
		padding: 0.35rem 0.7rem;
		font-size: 0.85rem;
		white-space: nowrap;
		background: var(--bg-raised);
		border-color: color-mix(in srgb, var(--text-muted) 50%, transparent);
		color: var(--text);
	}
	.tool:hover:not(:disabled) {
		background: var(--bg);
	}
	.empty {
		aspect-ratio: 16 / 9;
		display: grid;
		place-items: center;
		color: var(--text-muted);
		text-align: center;
		padding: 1rem;
	}
	.bar {
		margin: 1rem 0;
	}
	.transport {
		display: flex;
		align-items: center;
		gap: 0.4rem;
	}
	.play {
		min-width: 6rem;
		min-height: 2.75rem;
	}
	.round,
	.step {
		min-width: 2.75rem;
		min-height: 2.75rem;
		padding: 0 0.6rem;
		font-variant-numeric: tabular-nums;
	}
	.only-mobile {
		display: none;
	}
	.event-card {
		margin: 1rem 0;
		padding: 1.25rem;
	}
	.day-chips {
		gap: 0.35rem;
		margin-bottom: 0.75rem;
	}
	.day-chips button,
	.calendar {
		flex: 1;
		min-width: 0;
		height: 3.25rem;
		padding: 0;
		display: flex;
		flex-direction: column;
		align-items: center;
		justify-content: center;
		gap: 0;
		border-radius: 12px;
		font-weight: 400;
		background: var(--bg-raised);
		border: 1px solid var(--border);
		color: var(--text);
	}
	.day-chips button span {
		font-size: 0.7rem;
		opacity: 0.8;
	}
	.day-chips button.on {
		background: var(--accent);
		border-color: var(--accent);
		color: var(--on-accent);
	}
	/* Kalender für ältere Tage: unsichtbares Datumsfeld über dem Symbol */
	.calendar {
		position: relative;
		flex: 0 0 2.75rem;
		margin: 0;
		cursor: pointer;
	}
	.calendar input {
		position: absolute;
		inset: 0;
		opacity: 0;
		padding: 0;
		cursor: pointer;
	}
	.export-open {
		width: 100%;
		min-height: 3rem;
		margin-bottom: 1rem;
	}
	/* Am Handy: Export als Fenster, das von unten hereinfährt */
	.sheet-backdrop {
		position: fixed;
		inset: 0;
		z-index: 40;
		border: 0;
		border-radius: 0;
		background: rgb(0 0 0 / 0.55);
	}
	.sheet-backdrop:hover:not(:disabled) {
		background: rgb(0 0 0 / 0.55);
	}
	.export.sheet {
		position: fixed;
		left: 0;
		right: 0;
		bottom: 0;
		z-index: 41;
		margin: 0;
		padding: 0.75rem 1.25rem calc(1.25rem + env(safe-area-inset-bottom));
		border-radius: 22px 22px 0 0;
		translate: 0 110%;
		transition: translate 0.25s var(--ease);
	}
	.export.sheet.open {
		translate: 0 0;
	}
	.export.sheet .export-row {
		display: grid;
		grid-template-columns: repeat(2, minmax(0, 1fr));
	}
	.export.sheet .export-row > :global(*) {
		min-height: 3rem;
	}
	.grip {
		display: block;
		width: 2.5rem;
		height: 5px;
		margin: 0 auto 0.75rem;
		border-radius: 3px;
		background: var(--border);
	}
	@media (max-width: 768px) {
		/* !important, weil Klassen wie .segmented sonst ihr eigenes display behalten */
		.only-desktop {
			display: none !important;
		}
		.only-mobile {
			display: inline-flex;
		}
		.day-chips.only-mobile {
			display: flex;
		}
		.head {
			margin-bottom: 0.5rem;
		}
		.day {
			display: none;
		}
		.stage {
			width: 100%;
			left: 0;
			translate: none;
		}
		.bar {
			justify-content: space-between;
			gap: 0.5rem;
		}
		.transport {
			order: -1;
			flex-basis: 100%;
			justify-content: space-between;
		}
		.play {
			min-width: 4rem;
			width: 4rem;
			height: 4rem;
			border-radius: 50%;
		}
		.clock {
			min-width: 0;
		}
	}
	.clock {
		font-variant-numeric: tabular-nums;
		font-size: 1.1rem;
		min-width: 6rem;
	}
	.segmented {
		display: inline-flex;
		border: 1px solid var(--border);
		border-radius: 10px;
		overflow: hidden;
	}
	.segmented button {
		border-radius: 0;
		padding: 0.5rem 0.8rem;
		background: transparent;
		color: var(--text-muted);
	}
	.segmented button.active {
		background: var(--accent);
		color: #fff;
	}
	.timeline {
		margin: 1rem 0;
	}
	.export h2 {
		font-size: 1.05rem;
	}
	.error {
		color: var(--danger);
		margin: 0.75rem 0 0;
	}
</style>
