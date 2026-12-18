<script lang="ts">
	// Liste der Ereignisse des Tages mit Vorschaubild, Uhrzeit, Dauer und Art; antippen springt hin
	import { t } from '#lib/i18n/index.svelte.js';
	import { eventColor } from '#lib/live/ai-boxes.svelte.js';
	import {
		filterEvents,
		formatDuration,
		presentGroups,
		type EventGroup,
		type ListEvent
	} from '#lib/playback/events.js';
	import type { Thumbnail } from '#lib/playback/sync.js';

	let {
		events,
		cameraNames,
		position,
		clock,
		thumbnail,
		onpick
	}: {
		events: ListEvent[];
		/** Kameranamen je Spur; nur bei mehreren Kameras angezeigt */
		cameraNames: string[];
		position: number | null;
		clock: Intl.DateTimeFormat;
		thumbnail?: (lane: number, time: number) => Thumbnail | null;
		onpick: (event: ListEvent) => void;
	} = $props();

	let filter = $state<EventGroup | null>(null);
	const groups = $derived(presentGroups(events));
	const shown = $derived(filterEvents(events, filter));
	// Verschwindet die gewählte Gruppe (anderer Tag), wieder alles zeigen
	$effect(() => {
		if (filter !== null && !groups.includes(filter)) filter = null;
	});

	const groupLabel = (g: EventGroup) =>
		g === 'motion' ? t('playback.motion') : t(`cameras.aiGroup.${g}`);

	/** Bezeichnung eines Ereignisses: erkannte Objekte oder „Bewegung“ */
	function kindOf(e: ListEvent): string {
		if (e.objects.length === 0) return t('playback.motion');
		return e.objects
			.map((o) => {
				const key = `objects.${o}`;
				const name = t(key);
				return name === key ? o : name;
			})
			.join(', ');
	}
	const colorOf = (e: ListEvent) =>
		e.objects.length > 0 ? eventColor(e.objects) : 'var(--motion)';
	const isCurrent = (e: ListEvent) => position !== null && e.start <= position && position <= e.end;
</script>

<section class="events">
	<div class="head">
		<h2>{t('playback.events', { count: events.length })}</h2>
		{#if groups.length > 1}
			<div class="chips" role="group" aria-label={t('playback.filter')}>
				<button type="button" class:on={filter === null} onclick={() => (filter = null)}>
					{t('playback.all')}
				</button>
				{#each groups as g (g)}
					<button type="button" class:on={filter === g} onclick={() => (filter = g)}>
						{groupLabel(g)}
					</button>
				{/each}
			</div>
		{/if}
	</div>

	{#if events.length === 0}
		<p class="muted">{t('playback.noEvents')}</p>
	{:else}
		<ul>
			{#each shown as e (`${e.lane}-${e.start}`)}
				{@const thumb = thumbnail?.(e.lane, e.start + 1000)}
				<li>
					<button
						type="button"
						class="item"
						class:current={isCurrent(e)}
						aria-current={isCurrent(e) ? 'true' : undefined}
						onclick={() => onpick(e)}
					>
						<span class="thumb">
							{#if thumb}
								<img
									src={thumb.src}
									alt=""
									loading="lazy"
									style:width="{thumb.count * 100}%"
									style:translate="{(-thumb.index / thumb.count) * 100}% 0"
								/>
							{/if}
						</span>
						<span class="text">
							<strong>{clock.format(e.start)}</strong>
							<span class="muted">
								{#if cameraNames.length > 1}{cameraNames[e.lane]} ·
								{/if}{formatDuration(e.end - e.start)}
							</span>
						</span>
						<span class="tag" style:--tag={colorOf(e)}>{kindOf(e)}</span>
					</button>
				</li>
			{/each}
		</ul>
	{/if}
</section>

<style>
	.head {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 0.75rem;
		flex-wrap: wrap;
		margin-bottom: 0.75rem;
	}
	h2 {
		margin: 0;
		font-size: 0.8rem;
		font-weight: 600;
		letter-spacing: 0.06em;
		text-transform: uppercase;
		color: var(--text-muted);
	}
	.chips {
		display: flex;
		gap: 0.4rem;
		flex-wrap: wrap;
	}
	.chips button {
		padding: 0.35rem 0.8rem;
		border-radius: 999px;
		font-size: 0.85rem;
		background: var(--bg-raised);
		border-color: var(--border);
		color: var(--text);
	}
	.chips button.on {
		background: var(--accent);
		border-color: var(--accent);
		color: var(--on-accent);
	}
	ul {
		list-style: none;
		margin: 0;
		padding: 0;
		display: grid;
		grid-template-columns: repeat(auto-fill, minmax(min(100%, 20rem), 1fr));
		gap: 0.5rem;
		max-height: 24rem;
		overflow-y: auto;
	}
	.item {
		width: 100%;
		justify-content: flex-start;
		gap: 0.75rem;
		padding: 0.5rem;
		border-radius: 14px;
		text-align: left;
		font-weight: 400;
		background: var(--bg-raised);
		border-color: var(--border);
		color: var(--text);
	}
	.item:hover:not(:disabled) {
		background: var(--bg-input);
	}
	.item.current {
		border-color: var(--accent);
		background: color-mix(in srgb, var(--accent) 14%, var(--bg-raised));
	}
	.thumb {
		flex: none;
		width: 4.5rem;
		aspect-ratio: 16 / 9;
		border-radius: 8px;
		overflow: hidden;
		background: var(--bg-input);
	}
	.thumb img {
		display: block;
		height: 100%;
		max-width: none;
	}
	.text {
		flex: 1;
		min-width: 0;
		display: flex;
		flex-direction: column;
	}
	.text .muted {
		font-size: 0.85rem;
		white-space: nowrap;
		overflow: hidden;
		text-overflow: ellipsis;
	}
	.tag {
		flex: none;
		max-width: 40%;
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
		font-size: 0.75rem;
		font-weight: 600;
		padding: 0.2rem 0.6rem;
		border-radius: 999px;
		color: var(--tag);
		background: color-mix(in srgb, var(--tag) 14%, transparent);
	}
</style>
