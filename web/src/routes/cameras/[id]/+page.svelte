<script lang="ts">
	import { goto } from '$app/navigation';
	import { api, ApiError, type CameraInput } from '#lib/api.js';
	import CameraExport from '#lib/components/CameraExport.svelte';
	import CameraForm, { type FormTab } from '#lib/components/CameraForm.svelte';
	import Field from '#lib/components/Field.svelte';
	import Tabs from '#lib/components/Tabs.svelte';
	import { t, tError } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();
	let error = $state<string>();

	type Tab = FormTab | 'manage';
	let tab = $state<Tab>('camera');
	// Formular im Hintergrund behalten, damit Eingaben beim Blick auf „Verwalten“ nicht verloren gehen
	let formTab = $state<FormTab>('camera');
	const tabs: { value: Tab; label: string }[] = [
		{ value: 'camera', label: t('cameras.tabCamera') },
		{ value: 'recording', label: t('cameras.tabRecording') },
		{ value: 'storage', label: t('cameras.tabStorage') },
		{ value: 'manage', label: t('cameras.tabManage') }
	];

	// "Alle Aufnahmen löschen": erst nach Eingabe des Kameranamens freigegeben
	let wipeOpen = $state(false);
	let wipeName = $state('');
	let wipeBusy = $state(false);
	let wipeResult = $state<string>();

	const initial = $derived<CameraInput>({ ...data.camera, password: null });

	async function save(input: CameraInput) {
		await api(`/api/cameras/${data.camera.id}`, { method: 'PUT', body: input });
		await goto('/cameras');
	}

	async function remove() {
		if (!confirm(t('cameras.deleteConfirm', { name: data.camera.name }))) return;
		const deleteRecordings = confirm(t('cameras.deleteRecordings'));
		try {
			await api(`/api/cameras/${data.camera.id}?deleteRecordings=${deleteRecordings}`, {
				method: 'DELETE'
			});
			await goto('/cameras');
		} catch (e) {
			error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		}
	}

	async function wipeRecordings() {
		wipeBusy = true;
		error = undefined;
		try {
			const result = await api<{ deleted: number; skipped: number }>(
				`/api/cameras/${data.camera.id}/recordings`,
				{ method: 'DELETE' }
			);
			wipeResult = result.skipped
				? t('cameras.wipeDoneSkipped', { count: result.deleted, skipped: result.skipped })
				: t('cameras.wipeDone', { count: result.deleted });
			wipeOpen = false;
			wipeName = '';
		} catch (e) {
			error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		} finally {
			wipeBusy = false;
		}
	}
</script>

<div class="page">
	<a class="back muted" href="/cameras">← {t('cameras.title')}</a>
	<h1>{data.camera.name}</h1>
	<p class="muted">{t('cameras.editTitle')}</p>

	<Tabs
		{tabs}
		bind:value={
			() => tab,
			(value) => {
				tab = value;
				if (value !== 'manage') formTab = value;
			}
		}
	/>

	<div hidden={tab === 'manage'}>
		{#key data.camera.id}
			<CameraForm
				bind:tab={() => formTab, (value) => (tab = formTab = value)}
				{initial}
				cameraId={data.camera.id}
				hasPassword={data.camera.hasPassword}
				onsave={save}
				oncancel={() => goto('/cameras')}
			/>
		{/key}
	</div>

	{#if tab === 'manage'}
		<div class="card parts">
			<div class="part">
				<h2>{t('cameras.exportTitle')}</h2>
				<p class="muted small">{t('cameras.exportHint')}</p>
				<CameraExport ids={[data.camera.id]} name={data.camera.name} />
			</div>
			<div class="part">
				<h2>{t('cameras.removeTitle')}</h2>
				{#if error}<div class="alert" role="alert">{error}</div>{/if}
				<div class="rows">
					<div class="line">
						<div>
							<strong>{t('cameras.wipeTitle')}</strong>
							<p class="muted small">{t('cameras.wipeHint')}</p>
						</div>
						{#if !wipeOpen}
							<button class="danger" onclick={() => ((wipeOpen = true), (wipeResult = undefined))}
								>{t('cameras.wipe')}</button
							>
						{:else}
							<div class="confirm">
								<Field
									label={t('cameras.wipeConfirm', { name: data.camera.name })}
									bind:value={wipeName}
									autocomplete="off"
								/>
								<div class="actions">
									<button
										class="danger"
										disabled={wipeBusy || wipeName.trim() !== data.camera.name.trim()}
										onclick={wipeRecordings}>{t('cameras.wipe')}</button
									>
									<button class="secondary" onclick={() => ((wipeOpen = false), (wipeName = ''))}
										>{t('common.cancel')}</button
									>
								</div>
							</div>
						{/if}
						{#if wipeResult}<p class="done small" role="status">{wipeResult}</p>{/if}
					</div>
					<div class="line">
						<div>
							<strong>{t('cameras.deleteTitle')}</strong>
							<p class="muted small">{t('cameras.deleteHint')}</p>
						</div>
						<button class="danger" onclick={remove}>{t('cameras.delete')}</button>
					</div>
				</div>
			</div>
		</div>
	{/if}
</div>

<style>
	.page {
		max-width: 42.5rem;
	}
	h1 {
		margin: 0.25rem 0 0;
		font-size: 1.8rem;
		overflow-wrap: anywhere;
	}
	.back {
		font-size: 0.875rem;
		text-decoration: none;
	}
	h1 + p {
		margin: 0.25rem 0 0;
	}
	.line {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		justify-content: space-between;
		gap: 0.75rem 1rem;
		padding: 0.875rem 0;
	}
	.line + .line {
		border-top: 1px solid var(--border);
	}
	.line p {
		margin: 0;
	}
	.confirm,
	.done {
		flex-basis: 100%;
	}
	.done {
		color: var(--success);
		font-weight: 600;
	}
	.actions {
		display: flex;
		gap: 0.5rem;
		flex-wrap: wrap;
	}
</style>
