<script lang="ts">
	import { onMount } from 'svelte';
	import { fade } from 'svelte/transition';
	import { invalidate } from '$app/navigation';
	import { page } from '$app/state';
	import { api, ApiError } from '#lib/api.js';
	import { importCameras, type ImportedCamera } from '#lib/cameraTransfer.js';
	import CameraCard from '#lib/components/CameraCard.svelte';
	import CameraExport from '#lib/components/CameraExport.svelte';
	import Field from '#lib/components/Field.svelte';
	import StorageBar from '#lib/components/StorageBar.svelte';
	import Switch from '#lib/components/Switch.svelte';
	import Tabs from '#lib/components/Tabs.svelte';
	import { formatBytes } from '#lib/format.js';
	import { i18n, t, tError } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();
	const isAdmin = $derived(data.user?.roles.includes('Admin') ?? false);

	type Tab = 'cameras' | 'storage' | 'transfer';
	// Das Warnzeichen führt bei Speicherproblemen direkt zum Reiter „Speicher“
	let tab = $state<Tab>('cameras');
	$effect(() => {
		if (page.url.searchParams.get('tab') === 'storage') tab = 'storage';
	});
	const tabs = $derived<{ value: Tab; label: string }[]>([
		{ value: 'cameras', label: t('cameras.title') },
		{ value: 'storage', label: t('cameras.tabStorage') },
		...(isAdmin ? [{ value: 'transfer' as const, label: t('cameras.tabTransfer') }] : [])
	]);

	// Status kommt live per SignalR; Speicherbelegung alle 30 s auffrischen
	onMount(() => {
		const timer = setInterval(() => invalidate((url) => url.pathname === '/api/cameras'), 30000);
		return () => clearInterval(timer);
	});

	// Speichereinstellungen (nur Admins): Aufnahmeordner, Freispeichergrenze und Vorschaubilder
	let minFree = $state('');
	let recordingsPath = $state('');
	let thumbnails = $state(true);
	let errors = $state<Record<string, string>>({});
	let saved = $state(false);
	$effect(() => {
		minFree = String(data.storage.minFreeGb);
		recordingsPath = data.storage.recordingsPath;
		thumbnails = data.storage.thumbnailsEnabled;
	});
	const pathChanged = $derived(recordingsPath.trim() !== data.storage.recordingsPath);

	async function saveStorage(event: SubmitEvent) {
		event.preventDefault();
		errors = {};
		saved = false;
		try {
			await api('/api/storage', {
				method: 'PUT',
				body: {
					minFreeGb: Number(minFree),
					recordingsPath: recordingsPath.trim(),
					thumbnailsEnabled: thumbnails
				}
			});
			await invalidate((url) => url.pathname === '/api/storage');
			saved = true;
		} catch (e) {
			if (!(e instanceof ApiError)) errors = { general: t('errors.network') };
			else if (e.field('recordingsPath') || e.field('minFreeGb'))
				errors = {
					recordingsPath: e.field('recordingsPath') ? tError(e.field('recordingsPath')) : '',
					minFreeGb: e.field('minFreeGb') ? tError(e.field('minFreeGb')) : ''
				};
			else errors = { general: tError(e.code) };
		}
	}

	// Import: Datei wählen, Kameras anlegen, Übersicht zeigen
	let importInput = $state<HTMLInputElement>();
	let imported = $state<ImportedCamera[]>();
	let importError = $state<string>();

	async function runImport() {
		const file = importInput?.files?.[0];
		if (!file) return;
		importError = undefined;
		imported = undefined;
		try {
			imported = await importCameras(file);
			await invalidate((url) => url.pathname === '/api/cameras');
		} catch (e) {
			importError = !(e instanceof ApiError)
				? t('errors.network')
				: (importFieldError(e) ?? tError(e.code));
		} finally {
			importInput!.value = '';
		}
	}

	/** Feldfehler wie "cameras[1].mainStreamUrl" als "Kamera 2: …" anzeigen. */
	function importFieldError(e: ApiError): string | undefined {
		const [key, codes] = Object.entries(e.fields)[0] ?? [];
		const index = key?.match(/^cameras\[(\d+)\]/)?.[1];
		return index === undefined
			? undefined
			: t('cameras.importCameraError', { number: Number(index) + 1, error: tError(codes[0]) });
	}

	const total = $derived(data.storage.totalBytes ?? 0);
	const used = $derived(total - (data.storage.freeBytes ?? 0));
</script>

<div class="page">
	<div class="head">
		<h1>{t('cameras.title')}</h1>
		{#if isAdmin}<a class="button" href="/cameras/new">{t('cameras.add')}</a>{/if}
	</div>

	<Tabs bind:value={tab} {tabs} />

	{#if tab === 'cameras'}
		{#if data.cameras.length === 0}
			<p class="card empty muted">{t('cameras.empty')}</p>
		{:else}
			<div class="card parts">
				{#each data.cameras as camera (camera.id)}
					<div class="part"><CameraCard {camera} row editable={isAdmin} /></div>
				{/each}
			</div>
		{/if}
	{:else if tab === 'storage'}
		<form class="card parts" novalidate onsubmit={saveStorage} oninput={() => (saved = false)}>
			{#if data.storage.totalBytes}
				<div class="part">
					<h2>{t('storage.used')}</h2>
					<StorageBar
						value={used}
						max={total}
						label={t('storage.free', {
							free: formatBytes(data.storage.freeBytes, i18n.language),
							total: formatBytes(total, i18n.language)
						})}
					/>
				</div>
			{/if}
			{#if isAdmin}
				<div class="part">
					<Field
						heading
						label={t('storage.path')}
						bind:value={recordingsPath}
						spellcheck="false"
						hint={pathChanged ? t('storage.pathChangeHint') : undefined}
						error={errors.recordingsPath}
					/>
				</div>
				<div class="part">
					<Field
						heading
						label={t('storage.minFree')}
						unit="GB"
						type="number"
						min="0"
						step="1"
						bind:value={minFree}
						hint={t('storage.minFreeHint')}
						error={errors.minFreeGb}
					/>
				</div>
				<div class="part">
					<h2>{t('storage.timeline')}</h2>
					<div class="rows">
						<Switch
							label={t('storage.thumbnails')}
							bind:checked={thumbnails}
							info={t('storage.thumbnailsHint')}
						/>
					</div>
				</div>
				<div class="part">
					{#if errors.general}<div class="alert" role="alert">{errors.general}</div>{/if}
					<div class="save">
						<button type="submit">{t('common.save')}</button>
						<span class="saved" role="status">{saved ? t('storage.saved') : ''}</span>
					</div>
				</div>
			{:else}
				<div class="part">
					<h2>{t('storage.path')}</h2>
					<code>{data.storage.recordingsPath}</code>
				</div>
			{/if}
		</form>
	{:else}
		<div class="card parts">
			{#if data.cameras.length > 0}
				<div class="part">
					<h2>{t('cameras.exportAllTitle')}</h2>
					<p class="muted small">{t('cameras.exportAllHint')}</p>
					<CameraExport name="kameras" />
				</div>
			{/if}
			<div class="part">
				<h2>{t('cameras.importTitle')}</h2>
				<p class="muted small">{t('cameras.importHint')}</p>
				<input
					bind:this={importInput}
					type="file"
					accept=".json,application/json"
					hidden
					onchange={runImport}
				/>
				<button class="secondary" onclick={() => importInput?.click()}>{t('cameras.import')}</button
				>
				{#if importError}<div class="alert result" role="alert">{importError}</div>{/if}
				{#if imported}
					<div class="result" transition:fade>
						<p>{t('cameras.importDone', { count: imported.length })}</p>
						<ul>
							{#each imported as camera (camera.id)}
								<li>
									<a href="/cameras/{camera.id}">{camera.name}</a>
									{#if camera.needsPassword}<span class="needs"
											>{t('cameras.importNeedsPassword')}</span
										>{/if}
								</li>
							{/each}
						</ul>
					</div>
				{/if}
			</div>
		</div>
	{/if}
</div>

<style>
	.page {
		max-width: 42.5rem;
	}
	h1 {
		margin: 0;
		font-size: 1.8rem;
	}
	.head {
		display: flex;
		justify-content: space-between;
		align-items: center;
		gap: 0.75rem 1rem;
		flex-wrap: wrap;
	}
	.empty {
		text-align: center;
		padding: 2.5rem;
	}
	.result {
		margin: 1rem 0 0;
	}
	.result p {
		margin-bottom: 0.5rem;
	}
	.result ul {
		margin: 0;
		padding-left: 1.25rem;
	}
	.needs {
		margin-left: 0.5rem;
		font-size: 0.8rem;
		color: var(--danger);
	}
	code {
		font-size: 0.875rem;
		overflow-wrap: anywhere;
	}
	.save {
		display: flex;
		align-items: center;
		gap: 1rem;
	}
	.saved {
		color: var(--success);
		font-size: 0.875rem;
	}
</style>
