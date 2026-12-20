<script lang="ts">
	import { invalidate } from '$app/navigation';
	import { flip } from 'svelte/animate';
	import { fade, slide } from 'svelte/transition';
	import { api, ApiError, type CameraAccess, type UserInfo } from '#lib/api.js';
	import CameraAccessPicker from '#lib/components/CameraAccessPicker.svelte';
	import Field from '#lib/components/Field.svelte';
	import { i18n, t, tError } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let showForm = $state(false);
	const form = $state({
		userName: '',
		password: '',
		role: 'Viewer',
		cameraAccess: [] as CameraAccess[]
	});
	let errors = $state<Record<string, string>>({});
	let error = $state<string>();
	let busy = $state(false);

	// Kameras und Aufnahme-Rechte für einen Betrachter bearbeiten
	let editingId = $state<string | null>(null);
	let editAccess = $state<CameraAccess[]>([]);
	let savingAccess = $state(false);

	const dateFormat = $derived(new Intl.DateTimeFormat(i18n.language, { dateStyle: 'medium' }));

	async function reload() {
		await invalidate((url) => url.pathname === '/api/users');
	}

	async function create(event: SubmitEvent) {
		event.preventDefault();
		busy = true;
		errors = {};
		error = undefined;
		try {
			await api('/api/users', {
				method: 'POST',
				body: {
					...form,
					cameraAccess: form.role === 'Viewer' ? form.cameraAccess : []
				}
			});
			form.userName = '';
			form.password = '';
			form.role = 'Viewer';
			form.cameraAccess = [];
			showForm = false;
			await reload();
		} catch (e) {
			if (e instanceof ApiError) {
				errors = {
					userName: e.field('userName') ? tError(e.field('userName')) : '',
					password: e.field('password') ? tError(e.field('password')) : '',
					cameraAccess: e.field('cameraAccess') ? tError(e.field('cameraAccess')) : ''
				};
				if (!errors.userName && !errors.password && !errors.cameraAccess) error = tError(e.code);
			} else error = t('errors.network');
		} finally {
			busy = false;
		}
	}

	function toggleEdit(user: UserInfo) {
		error = undefined;
		if (editingId === user.id) {
			editingId = null;
			return;
		}
		editingId = user.id;
		editAccess = user.cameraAccess.map((a) => ({ ...a }));
	}

	async function saveAccess(user: UserInfo) {
		savingAccess = true;
		error = undefined;
		try {
			await api(`/api/users/${user.id}/access`, {
				method: 'PUT',
				body: { cameraAccess: editAccess }
			});
			editingId = null;
			await reload();
		} catch (e) {
			error =
				e instanceof ApiError ? tError(e.field('cameraAccess') ?? e.code) : t('errors.network');
		} finally {
			savingAccess = false;
		}
	}

	async function remove(id: string, name: string) {
		if (!confirm(t('users.deleteConfirm', { name }))) return;
		try {
			await api(`/api/users/${id}`, { method: 'DELETE' });
			if (editingId === id) editingId = null;
			await reload();
		} catch (e) {
			error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		}
	}

	/** Kameranamen mit Aufnahme-Hinweis. Ohne Auswahl kommt ein klarer Hinweis. */
	function accessSummary(access: CameraAccess[]): string {
		const parts = access
			.map((a) => {
				const name = data.cameras.find((c) => c.id === a.cameraId)?.name;
				if (!name) return undefined;
				return `${name} (${a.canViewRecordings ? t('users.withRecordingsCamera') : t('users.liveOnlyCamera')})`;
			})
			.filter((part): part is string => !!part);
		return parts.length > 0 ? parts.join(', ') : t('users.noCameraAccess');
	}
</script>

<div class="head">
	<div>
		<h1>{t('users.title')}</h1>
		<p class="muted">{t('users.subtitle')}</p>
	</div>
	<button onclick={() => (showForm = !showForm)}
		>{showForm ? t('common.cancel') : t('users.add')}</button
	>
</div>

{#if error}
	<div class="alert" role="alert" transition:fade>{error}</div>
{/if}

{#if showForm}
	<form class="card add" onsubmit={create} transition:slide={{ duration: 250 }}>
		<Field
			label={t('users.userName')}
			bind:value={form.userName}
			required
			error={errors.userName}
		/>
		<Field
			label={t('users.password')}
			type="password"
			bind:value={form.password}
			autocomplete="new-password"
			required
			hint={t('setup.passwordHint')}
			error={errors.password}
		/>
		<div class="field">
			<label for="role">{t('users.role')}</label>
			<select
				id="role"
				bind:value={form.role}
				onchange={() => {
					form.cameraAccess = [];
				}}
			>
				<option value="Viewer">{t('roles.Viewer')}</option>
				<option value="Admin">{t('roles.Admin')}</option>
			</select>
		</div>
		{#if form.role === 'Viewer'}
			<CameraAccessPicker
				cameras={data.cameras}
				access={form.cameraAccess}
				disabled={busy}
				onchange={(access) => (form.cameraAccess = access)}
			/>
			{#if errors.cameraAccess}<p class="error small">{errors.cameraAccess}</p>{/if}
		{:else}
			<p class="muted small admin-note">{t('users.adminAllCamerasHint')}</p>
		{/if}
		<button type="submit" disabled={busy}>{t('common.save')}</button>
	</form>
{/if}

<ul class="card list">
	{#each data.users as user (user.id)}
		<li animate:flip={{ duration: 250 }} transition:fade={{ duration: 200 }}>
			<div class="row">
				<div class="who">
					<div>
						<strong>{user.userName}</strong>
						{#if user.id === data.user?.id}<span class="badge">{t('users.you')}</span>{/if}
						{#if user.lockedOut}<span class="badge warn">{t('users.lockedOut')}</span>{/if}
					</div>
					<div class="muted small">
						{t(`roles.${user.role}`)} · {t('users.createdAt')}
						{dateFormat.format(new Date(user.createdAtUtc))}
					</div>
					<div class="muted small access-summary">
						{#if user.role === 'Admin'}
							{t('users.allCameras')}
						{:else}
							{t('users.cameras')}: {accessSummary(user.cameraAccess)}
						{/if}
					</div>
				</div>
				<div class="buttons">
					{#if user.role === 'Viewer'}
						<button class="secondary" onclick={() => toggleEdit(user)}>
							{editingId === user.id ? t('common.cancel') : t('users.editCameraAccess')}
						</button>
					{/if}
					{#if user.id !== data.user?.id}
						<button class="danger" onclick={() => remove(user.id, user.userName)}
							>{t('common.delete')}</button
						>
					{/if}
				</div>
			</div>
			{#if editingId === user.id}
				<div class="editor" transition:slide={{ duration: 200 }}>
					<CameraAccessPicker
						cameras={data.cameras}
						access={editAccess}
						disabled={savingAccess}
						onchange={(access) => (editAccess = access)}
					/>
					<div class="editor-actions">
						<button class="secondary" onclick={() => (editingId = null)} disabled={savingAccess}>
							{t('common.cancel')}
						</button>
						<button onclick={() => saveAccess(user)} disabled={savingAccess}>
							{t('common.save')}
						</button>
					</div>
				</div>
			{/if}
		</li>
	{/each}
</ul>

<style>
	.head {
		display: flex;
		justify-content: space-between;
		align-items: flex-start;
		gap: 1rem;
		margin-bottom: 1.5rem;
		flex-wrap: wrap;
	}
	.add {
		margin-bottom: 1.5rem;
		max-width: 34rem;
	}
	.field {
		margin-bottom: 1.1rem;
	}
	.admin-note {
		margin: 0 0 1.1rem;
	}
	.list {
		list-style: none;
		margin: 0;
		padding: 0.5rem 0;
	}
	li {
		padding: 0.9rem 1.5rem;
	}
	li + li {
		border-top: 1px solid var(--border);
	}
	.row {
		display: flex;
		justify-content: space-between;
		align-items: center;
		gap: 1rem;
		flex-wrap: wrap;
	}
	.who {
		display: flex;
		flex-direction: column;
		gap: 0.15rem;
		min-width: 0;
	}
	.buttons,
	.editor-actions {
		display: flex;
		gap: 0.5rem;
		flex-wrap: wrap;
	}
	.buttons button {
		padding: 0.4rem 0.9rem;
	}
	.editor {
		margin-top: 1rem;
		padding-top: 1rem;
		border-top: 1px solid var(--border);
	}
	.editor-actions {
		justify-content: flex-end;
	}
	.access-summary {
		margin-top: 0.2rem;
	}
	.small {
		font-size: 0.85rem;
	}
	.error {
		color: var(--danger);
		margin: -0.6rem 0 1rem;
	}
	.badge {
		font-size: 0.75rem;
		padding: 0.1rem 0.5rem;
		border-radius: 999px;
		margin-left: 0.4rem;
		background: color-mix(in srgb, var(--accent) 18%, transparent);
		color: var(--accent);
	}
	.badge.warn {
		background: color-mix(in srgb, var(--danger) 15%, transparent);
		color: var(--danger);
	}
	@media (max-width: 600px) {
		li {
			padding: 0.9rem 1rem;
		}
		.buttons {
			width: 100%;
		}
		.buttons button {
			flex: 1;
		}
	}
</style>
