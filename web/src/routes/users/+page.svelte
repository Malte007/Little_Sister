<script lang="ts">
	import { invalidate } from '$app/navigation';
	import { flip } from 'svelte/animate';
	import { fade, slide } from 'svelte/transition';
	import { api, ApiError, type CameraLimit, type UserInfo } from '#lib/api.js';
	import Field from '#lib/components/Field.svelte';
	import RightsTable, { type RightsMap } from '#lib/components/RightsTable.svelte';
	import { t, tError } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let showForm = $state(false);
	const form = $state({ userName: '', password: '', role: 'Viewer', mailAllowed: true });
	let errors = $state<Record<string, string>>({});
	let error = $state<string>();
	let busy = $state(false);

	// Kamerarechte: beim Anlegen und im aufgeklappten Eintrag, jeweils erst mit „Speichern“ gültig
	let newRights = $state<RightsMap>({});
	let editing = $state<string>();
	let editRights = $state<RightsMap>({});
	let editMail = $state(true);

	const toLimits = (rights: RightsMap): CameraLimit[] =>
		Object.entries(rights)
			.filter(([, r]) => !(r.live && r.recordings))
			.map(([cameraId, r]) => ({ cameraId, live: r.live, recordings: r.recordings }));

	function toggleEdit(user: UserInfo) {
		editing = editing === user.id ? undefined : user.id;
		editMail = user.mailAllowed;
		editRights = Object.fromEntries(
			user.limits.map((l) => [l.cameraId, { live: l.live, recordings: l.recordings }])
		);
	}

	async function saveEdit({ id, role }: UserInfo) {
		busy = true;
		error = undefined;
		try {
			// Admins sehen immer alle Kameras
			if (role === 'Viewer')
				await api(`/api/users/${id}/cameras`, { method: 'PUT', body: toLimits(editRights) });
			await api(`/api/users/${id}/mail`, { method: 'PUT', body: { allowed: editMail } });
			editing = undefined;
			await reload();
		} catch (e) {
			error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		} finally {
			busy = false;
		}
	}

	/** Kurzfassung der Freigaben für die Liste, z. B. „2 von 3 Kameras“ */
	function cameraSummary(user: UserInfo): string {
		const total = data.cameras.length;
		const count = total - user.limits.filter((l) => !l.live).length;
		return user.role === 'Admin' || count === total
			? t('users.seesAll')
			: t('users.seesSome', { count, total });
	}

	async function reload() {
		await invalidate((url) => url.pathname === '/api/users');
	}

	async function create(event: SubmitEvent) {
		event.preventDefault();
		busy = true;
		errors = {};
		error = undefined;
		try {
			await api('/api/users', { method: 'POST', body: { ...form, limits: toLimits(newRights) } });
			form.userName = '';
			form.password = '';
			form.mailAllowed = true;
			newRights = {};
			showForm = false;
			await reload();
		} catch (e) {
			if (e instanceof ApiError) {
				errors = {
					userName: e.field('userName') ? tError(e.field('userName')) : '',
					password: e.field('password') ? tError(e.field('password')) : ''
				};
				if (!errors.userName && !errors.password) error = tError(e.code);
			} else error = t('errors.network');
		} finally {
			busy = false;
		}
	}

	async function remove(id: string, name: string) {
		if (!confirm(t('users.deleteConfirm', { name }))) return;
		try {
			await api(`/api/users/${id}`, { method: 'DELETE' });
			await reload();
		} catch (e) {
			error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		}
	}
</script>

<div class="head">
	<h1>{t('users.title')}</h1>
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
			<select id="role" bind:value={form.role}>
				<option value="Viewer">{t('roles.Viewer')}</option>
				<option value="Admin">{t('roles.Admin')}</option>
			</select>
		</div>
		<label class="switch">
			<input type="checkbox" bind:checked={form.mailAllowed} />
			<strong>{t('users.mailAllowed')}</strong>
		</label>
		{#if form.role === 'Viewer' && data.cameras.length > 0}
			<div class="field">
				<h2>{t('users.camerasTitle')}</h2>
				<RightsTable
					rows={data.cameras}
					bind:rights={newRights}
					label={t('rights.camera')}
					allLabel={t('users.allCameras')}
				/>
				<p class="muted small hint">{t('rights.hint')}</p>
			</div>
		{/if}
		<button type="submit" disabled={busy}>{t('common.save')}</button>
	</form>
{/if}

<ul class="card list">
	{#each data.users as user (user.id)}
		<li animate:flip={{ duration: 250 }} transition:fade={{ duration: 200 }}>
			<div class="who">
				<strong>{user.userName}</strong>
				{#if user.id === data.user?.id}<span class="badge">{t('users.you')}</span>{/if}
				{#if user.lockedOut}<span class="badge warn">{t('users.lockedOut')}</span>{/if}
				<div class="muted small">
					{t(`roles.${user.role}`)} · {cameraSummary(user)} ·
					{user.mailAllowed ? (user.email ?? t('users.mailNone')) : t('users.mailBlocked')}
				</div>
			</div>
			<div class="actions">
				<button
					class="secondary"
					aria-expanded={editing === user.id}
					onclick={() => toggleEdit(user)}
					>{editing === user.id ? t('common.close') : t('users.edit')}</button
				>
				{#if user.id !== data.user?.id}
					<button class="danger" onclick={() => remove(user.id, user.userName)}
						>{t('common.delete')}</button
					>
				{/if}
			</div>
			{#if editing === user.id}
				<div class="edit" transition:slide={{ duration: 200 }}>
					<label class="switch">
						<input type="checkbox" bind:checked={editMail} />
						<strong>{t('users.mailAllowed')}</strong>
					</label>
					{#if user.role === 'Viewer' && data.cameras.length > 0}
						<h2>{t('users.camerasTitle')}</h2>
						<RightsTable
							rows={data.cameras}
							bind:rights={editRights}
							label={t('rights.camera')}
							allLabel={t('users.allCameras')}
						/>
						<p class="muted small hint">{t('rights.hint')}</p>
					{/if}
					<button disabled={busy} onclick={() => saveEdit(user)}>{t('common.save')}</button>
				</div>
			{/if}
		</li>
	{/each}
</ul>

<style>
	.head {
		display: flex;
		justify-content: space-between;
		align-items: center;
		gap: 1rem;
		margin-bottom: 1.5rem;
		flex-wrap: wrap;
	}
	.add {
		margin-bottom: 1.5rem;
		max-width: 28rem;
	}
	.field {
		margin-bottom: 1.1rem;
	}
	.list {
		list-style: none;
		margin: 0;
		padding: 0.5rem 0;
	}
	h1 {
		margin: 0;
	}
	h2 {
		font-size: 1.05rem;
	}
	li {
		display: flex;
		flex-wrap: wrap;
		justify-content: space-between;
		align-items: center;
		gap: 1rem;
		padding: 0.9rem 1.5rem;
	}
	li + li {
		border-top: 1px solid var(--border);
	}
	.who {
		flex: 1 1 14rem;
		min-width: 0;
	}
	.actions {
		display: flex;
		gap: 0.5rem;
	}
	.edit {
		flex: 1 1 100%;
		max-width: 40rem;
		padding: 1.25rem;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--bg);
	}
	.switch {
		display: flex;
		align-items: center;
		gap: 0.75rem;
		margin-bottom: 1.25rem;
	}
	.hint {
		margin: 0.6rem 0 1rem;
	}
	.actions button {
		padding: 0.4rem 0.9rem;
	}
	.small {
		font-size: 0.85rem;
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
</style>
