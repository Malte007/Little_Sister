<script lang="ts">
	// Eine Kamera mit Name, Zustand und Speicherbelegung: als Kachel oder als Zeile einer Liste
	import type { Camera } from '#lib/api.js';
	import { formatBytes, formatDays } from '#lib/format.js';
	import { i18n, t, tError } from '#lib/i18n/index.svelte.js';
	import { statusOf } from '#lib/live/status.svelte.js';
	import StatusPill from './StatusPill.svelte';
	import StorageBar from './StorageBar.svelte';

	let {
		camera,
		row = false,
		editable = false
	}: { camera: Camera; row?: boolean; editable?: boolean } = $props();

	const status = $derived(statusOf(camera));
	const quotaBytes = $derived(camera.quotaGb * 1024 ** 3);
	const days = $derived(formatDays(camera.storage.estimatedDays, i18n.language));
	const time = $derived(
		new Intl.DateTimeFormat(i18n.language, { dateStyle: 'short', timeStyle: 'short' })
	);
	const statusTitle = $derived(
		[
			t('status.since', { time: time.format(new Date(status.sinceUtc)) }),
			status.restarts > 0 ? t('status.restarts', { count: status.restarts }) : '',
			status.lastError ? t('status.lastError', { error: status.lastError }) : ''
		]
			.filter(Boolean)
			.join(' · ')
	);

	/** Deutscher Name einer COCO-Objektart; unbekannte Arten bleiben englisch. */
	function objectName(name: string): string {
		const text = t(`objects.${name}`);
		return text === `objects.${name}` ? name : text;
	}
</script>

<article class="camera" class:card={!row} class:row>
	<div class="head">
		<div class="who">
			<div>
				<h3>{camera.name}</h3>
				{#if camera.manufacturer || camera.model}
					<p class="muted small">{[camera.manufacturer, camera.model].filter(Boolean).join(' ')}</p>
				{/if}
			</div>
			<StatusPill state={status.state} title={statusTitle} motion={status.motion} />
		</div>
		{#if editable}
			<a
				class="button secondary"
				href="/cameras/{camera.id}"
				aria-label={t('cameras.editNamed', { name: camera.name })}>{t('cameras.edit')}</a
			>
		{/if}
	</div>

	{#if status.state === 'Error' && status.lastError}
		<p class="error small">{status.lastError}</p>
	{/if}
	{#if status.aiError}
		<p class="warning small">{t('cameras.aiError', { error: tError(status.aiError) })}</p>
	{:else if status.aiObject}
		<p class="ai small">
			{t('status.aiObject', { object: objectName(status.aiObject) })}
		</p>
	{/if}
	{#if status.events === 'Error'}
		<p class="error small">
			{t('cameras.eventsError', { error: tError(status.eventError ?? undefined) })}
		</p>
	{/if}

	{#if camera.canViewRecordings}
		<StorageBar
			value={camera.storage.usedBytes}
			max={quotaBytes}
			label={t('cameras.storageUsed', {
				used: formatBytes(camera.storage.usedBytes, i18n.language),
				quota: formatBytes(quotaBytes, i18n.language)
			}) +
				' · ' +
				(days ? t('cameras.storageDays', { days }) : t('cameras.storageDaysUnknown'))}
		/>
	{/if}
</article>

<style>
	.camera {
		display: flex;
		flex-direction: column;
		gap: 0.9rem;
	}
	.card {
		padding: 1.25rem 1.4rem;
		transition:
			transform 0.25s var(--ease),
			border-color 0.25s;
	}
	.card:hover {
		transform: translateY(-2px);
		border-color: color-mix(in srgb, var(--accent) 35%, var(--border));
	}
	.head,
	.who {
		display: flex;
		justify-content: space-between;
		align-items: flex-start;
		gap: 0.75rem;
	}
	.who {
		flex: 1;
		min-width: 0;
		overflow-wrap: anywhere;
	}
	h3 {
		margin: 0;
		font-size: 1.05rem;
	}
	.small {
		font-size: 0.8rem;
		margin: 0.15rem 0 0;
	}
	.error {
		margin: 0;
	}
	/* Zeile: Zustand direkt neben dem Namen, Knopf rechts */
	.row .who {
		flex-wrap: wrap;
		align-items: center;
		justify-content: flex-start;
		min-height: 2.9rem;
		gap: 0.4rem 0.75rem;
	}
	.row :global(.pills) {
		display: contents;
	}
	.row h3 {
		font-size: 1.15rem;
	}
	.warning {
		margin: 0;
		color: var(--motion);
	}
	.ai {
		margin: 0;
		color: var(--accent);
	}
</style>
