<script lang="ts">
	// Seite „Allgemein“: Zeitzone der Installation nachträglich ändern
	import { onMount, untrack } from 'svelte';
	import { invalidateAll } from '$app/navigation';
	import Heading from '#lib/components/Heading.svelte';
	import { api, ApiError, type SystemInfo } from '#lib/api.js';
	import { i18n, t } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let timeZone = $state(untrack(() => data.info.timeZoneId));
	let saving = $state(false);
	let saved = $state(false);
	let error = $state('');

	// Gespeicherte Zone immer in der Liste, auch wenn der Browser sie nicht kennt
	const zones = $derived([
		...new Set([data.info.timeZoneId, 'UTC', ...Intl.supportedValuesOf('timeZone')])
	]);
	const browserZone = Intl.DateTimeFormat().resolvedOptions().timeZone;

	// Uhrzeit in der gewählten Zone als Kontrolle, jede Sekunde neu
	let now = $state(new Date());
	onMount(() => {
		const timer = setInterval(() => (now = new Date()), 1000);
		return () => clearInterval(timer);
	});
	const preview = $derived.by(() => {
		try {
			return new Intl.DateTimeFormat(i18n.language, {
				timeZone,
				dateStyle: 'medium',
				timeStyle: 'medium'
			}).format(now);
		} catch {
			return '';
		}
	});

	async function save() {
		saving = true;
		saved = false;
		error = '';
		try {
			await api<SystemInfo>('/api/system/settings', {
				method: 'PUT',
				body: { timeZoneId: timeZone }
			});
			await invalidateAll();
			saved = true;
		} catch (e) {
			error = e instanceof ApiError ? t('general.saveFailed') : String(e);
		} finally {
			saving = false;
		}
	}
</script>

<section>
	<h1>{t('general.title')}</h1>

	<div class="card parts">
		<Heading title={t('general.timeZone')} info={t('general.timeZoneHint')} />
		<select
			aria-label={t('general.timeZone')}
			bind:value={timeZone}
			onchange={() => (saved = false)}
		>
			{#each zones as zone (zone)}
				<option value={zone}>{zone.replaceAll('_', ' ')}</option>
			{/each}
		</select>
		{#if preview}
			<p class="preview">{t('general.currentTime', { time: preview })}</p>
		{/if}
		{#if browserZone && browserZone !== timeZone}
			<p class="muted small">
				{t('general.browserZone', { zone: browserZone.replaceAll('_', ' ') })}
				<button class="link" onclick={() => ((timeZone = browserZone), (saved = false))}>
					{t('general.useBrowserZone')}
				</button>
			</p>
		{/if}
		{#if error}<p class="alert">{error}</p>{/if}
		<div class="actions">
			<button onclick={save} disabled={saving || timeZone === data.info.timeZoneId}>
				{t('common.save')}
			</button>
			{#if saved}<span class="ok">{t('general.saved')}</span>{/if}
		</div>
	</div>
</section>

<style>
	section {
		max-width: 42.5rem;
	}
	h1 {
		font-size: 1.8rem;
	}
	.card {
		margin-top: 1.25rem;
	}
	.preview {
		margin-top: 0.75rem;
		font-variant-numeric: tabular-nums;
	}
	.small {
		font-size: 0.875rem;
	}
	button.link {
		padding: 0;
		background: none;
		border: 0;
		color: var(--accent);
		font-weight: 600;
	}
	button.link:hover:not(:disabled) {
		background: none;
		text-decoration: underline;
	}
	.actions {
		margin-top: 1.25rem;
		display: flex;
		align-items: center;
		gap: 1rem;
	}
	.ok {
		color: var(--success, #4fd1a5);
		font-weight: 600;
	}
</style>
