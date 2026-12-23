<script lang="ts">
	// Seite „Protokoll“: Server-Meldungen seit dem Start ansehen, filtern, herunterladen; Debug umschalten
	import { onMount, untrack } from 'svelte';
	import { api, ApiError, type LogEntry, type ServerLog } from '#lib/api.js';
	import { i18n, t } from '#lib/i18n/index.svelte.js';
	import Icon from '#lib/components/Icon.svelte';
	import ToggleButton from '#lib/components/ToggleButton.svelte';
	import { filterLog, logKind, mergeLog, shortCategory, type LogFilter } from '#lib/log.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	const capacity = untrack(() => data.log.capacity);
	let entries = $state<LogEntry[]>(untrack(() => data.log.entries));
	let debug = $state(untrack(() => data.log.debug));
	let filter = $state<LogFilter>('all');
	let search = $state('');
	let paused = $state(false);
	let savingDebug = $state(false);
	let error = $state('');
	// Aufgeklappte mehrzeilige Einträge (z. B. Fehler mit Stacktrace)
	let expanded = $state(new Set<number>());

	// Neueste oben, damit man nicht scrollen muss
	const shown = $derived(filterLog(entries, filter, search).reverse());

	const filters: { value: LogFilter; label: string }[] = $derived([
		{ value: 'all', label: t('log.levelAll') },
		{ value: 'warning', label: t('log.levelWarning') },
		{ value: 'error', label: t('log.levelError') }
	]);

	// Alle 3 s neue Einträge holen (nur die nach dem letzten bekannten), nicht bei Pause oder verstecktem Tab
	onMount(() => {
		let timer: ReturnType<typeof setTimeout>;
		let stopped = false;
		const poll = async () => {
			if (!paused && !document.hidden) {
				try {
					const after = entries.at(-1)?.id ?? 0;
					const log = await api<ServerLog>(`/api/system/log?after=${after}`);
					entries = mergeLog(entries, log.entries, capacity);
					if (!savingDebug) debug = log.debug;
					error = '';
				} catch {
					error = t('log.loadFailed');
				}
			}
			if (!stopped) timer = setTimeout(poll, 3000);
		};
		timer = setTimeout(poll, 3000);
		return () => {
			stopped = true;
			clearTimeout(timer);
		};
	});

	async function setDebug(enabled: boolean) {
		savingDebug = true;
		error = '';
		try {
			await api('/api/system/log/debug', { method: 'PUT', body: { enabled } });
			debug = enabled;
		} catch (e) {
			error = e instanceof ApiError ? t('log.saveFailed') : String(e);
		} finally {
			savingDebug = false;
		}
	}

	function toggle(id: number) {
		const next = new Set(expanded);
		if (!next.delete(id)) next.add(id);
		expanded = next;
	}

	// Uhrzeit in der Zeitzone der Installation; ältere Tage zusätzlich mit Datum
	const timeFormat = $derived(
		new Intl.DateTimeFormat(i18n.language, {
			timeZone: data.info.timeZoneId,
			hour: '2-digit',
			minute: '2-digit',
			second: '2-digit'
		})
	);
	const dayFormat = $derived(
		new Intl.DateTimeFormat(i18n.language, {
			timeZone: data.info.timeZoneId,
			day: '2-digit',
			month: '2-digit'
		})
	);
	const today = $derived(dayFormat.format(new Date()));
	function formatTime(iso: string): string {
		const date = new Date(iso);
		const day = dayFormat.format(date);
		return day === today ? timeFormat.format(date) : `${day} ${timeFormat.format(date)}`;
	}
</script>

<section>
	<h1>{t('log.title')}</h1>
	<p class="muted">{t('log.subtitle')}</p>

	{#if error}<div class="alert" role="alert">{error}</div>{/if}

	<section class="card log">
		<div class="toolbar">
			<div class="segmented" role="group" aria-label={t('log.show')}>
				{#each filters as f (f.value)}
					<button
						type="button"
						class:on={filter === f.value}
						aria-pressed={filter === f.value}
						onclick={() => (filter = f.value)}>{f.label}</button
					>
				{/each}
			</div>
			<input
				class="search"
				type="search"
				placeholder={t('log.search')}
				aria-label={t('log.search')}
				bind:value={search}
			/>
			<div class="buttons">
				<ToggleButton
					pressed={debug}
					icon="bug"
					label={t('log.debugShort')}
					title={t('log.debugHint')}
					onclick={() => !savingDebug && setDebug(!debug)}
				/>
				<ToggleButton
					pressed={paused}
					icon={paused ? 'play' : 'pause'}
					label={paused ? t('log.resume') : t('log.pause')}
					onclick={() => (paused = !paused)}
				/>
				<a
					class="button secondary"
					href="/api/system/log/download"
					download
					aria-label={t('log.download')}
					title={t('log.download')}
				>
					<Icon name="download" /><span class="label">{t('log.download')}</span>
				</a>
			</div>
		</div>

		{#if debug}
			<p class="debug-on small" role="status">{t('log.debugOn')}</p>
		{/if}

		<p class="muted small meta">
			{t('log.count', { shown: shown.length, total: entries.length })} ·
			{paused ? t('log.paused') : t('log.capacityHint', { capacity })}
		</p>

		{#if shown.length === 0}
			<p class="empty muted">{t('log.empty')}</p>
		{:else}
			<ol class="entries">
				{#each shown as entry (entry.id)}
					{@const kind = logKind(entry.level)}
					{@const newline = entry.message.indexOf('\n')}
					<li class={kind}>
						<time datetime={entry.time}>{formatTime(entry.time)}</time>
						<span class="level">{t(`log.levels.${entry.level}`)}</span>
						<span class="source" title={entry.category}>{shortCategory(entry.category)}</span>
						<div class="message">
							{#if newline < 0}
								{entry.message}
							{:else if expanded.has(entry.id)}
								{entry.message}
								<button class="link" onclick={() => toggle(entry.id)}>{t('log.less')}</button>
							{:else}
								{entry.message.slice(0, newline)}
								<button class="link" onclick={() => toggle(entry.id)}>{t('log.more')}</button>
							{/if}
						</div>
					</li>
				{/each}
			</ol>
		{/if}
	</section>
</section>

<style>
	h1 {
		font-size: 1.8rem;
	}
	.card {
		margin-top: 1.5rem;
	}
	.small {
		font-size: 0.875rem;
	}
	.toolbar {
		display: flex;
		flex-wrap: wrap;
		gap: 0.75rem;
		align-items: center;
	}
	.segmented {
		display: flex;
		border: 1px solid var(--border);
		border-radius: 10px;
		overflow: hidden;
	}
	.segmented button {
		min-height: 2.75rem;
		padding: 0 0.9rem;
		border: 0;
		border-radius: 0;
		background: transparent;
		color: var(--text-muted);
		font-weight: 600;
	}
	.segmented button + button {
		border-left: 1px solid var(--border);
	}
	.segmented button.on {
		background: var(--accent);
		color: var(--on-accent);
	}
	.search {
		flex: 1 1 12rem;
		min-height: 2.75rem;
	}
	.buttons {
		display: flex;
		gap: 0.5rem;
	}
	a.button {
		display: inline-flex;
		align-items: center;
		gap: 0.5rem;
		min-height: 2.75rem;
		padding: 0 0.9rem;
		border: 1px solid var(--border);
		border-radius: 10px;
		color: var(--text);
		font-weight: 600;
		text-decoration: none;
	}
	a.button:hover {
		border-color: var(--accent);
	}
	.debug-on {
		margin: 0.75rem 0 0;
		padding: 0.4rem 0.75rem;
		border-left: 3px solid var(--motion);
		border-radius: 6px;
		background: color-mix(in srgb, var(--motion) 12%, transparent);
	}
	.meta {
		margin: 0.75rem 0 0.5rem;
	}
	.empty {
		padding: 2rem 0;
		text-align: center;
	}
	.entries {
		list-style: none;
		margin: 0;
		padding: 0;
		max-height: 65vh;
		overflow-y: auto;
		border: 1px solid var(--border);
		border-radius: 10px;
		font-family: ui-monospace, 'SFMono-Regular', Menlo, Consolas, monospace;
		font-size: 0.82rem;
	}
	.entries li {
		display: grid;
		grid-template-columns: auto 5.5rem 11rem 1fr;
		gap: 0.75rem;
		align-items: baseline;
		padding: 0.4rem 0.75rem;
		border-left: 3px solid transparent;
	}
	.entries li + li {
		border-top: 1px solid var(--border);
	}
	.entries li.warning {
		border-left-color: var(--motion);
	}
	.entries li.error {
		border-left-color: var(--danger);
		background: color-mix(in srgb, var(--danger) 7%, transparent);
	}
	time {
		color: var(--text-muted);
		font-variant-numeric: tabular-nums;
		white-space: nowrap;
	}
	.level {
		font-weight: 700;
	}
	.debug .level {
		color: var(--text-muted);
	}
	.info .level {
		color: var(--accent);
	}
	.warning .level {
		color: var(--motion);
	}
	.error .level {
		color: var(--danger);
	}
	.source {
		color: var(--text-muted);
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	.message {
		white-space: pre-wrap;
		overflow-wrap: anywhere;
	}
	.debug .message {
		color: var(--text-muted);
	}
	button.link {
		margin-left: 0.5rem;
		padding: 0;
		min-height: 0;
		background: none;
		border: 0;
		color: var(--accent);
		font: inherit;
		font-family: system-ui, sans-serif;
		font-weight: 600;
	}
	button.link:hover:not(:disabled) {
		background: none;
		text-decoration: underline;
	}
	/* Handy: Zeit, Stufe und Quelle in einer Zeile, Nachricht darunter */
	@media (max-width: 720px) {
		.entries li {
			grid-template-columns: auto auto 1fr;
			gap: 0.2rem 0.6rem;
		}
		.message {
			grid-column: 1 / -1;
		}
		.buttons {
			width: 100%;
		}
		.buttons > :global(*) {
			flex: 1;
			min-width: 0;
			justify-content: center;
		}
		/* Herunterladen nur als Symbol, damit alle drei Knöpfe in eine Zeile passen */
		.buttons > a.button {
			flex: 0 0 auto;
		}
		.buttons .label {
			display: none;
		}
		.segmented {
			width: 100%;
		}
		.segmented button {
			flex: 1;
			padding: 0 0.5rem;
		}
	}
</style>
