<script lang="ts">
	// Reiter „Meine Mails“: eigene Adresse, an/aus und Auswahl der Kameras
	import { untrack } from 'svelte';
	import { invalidateAll } from '$app/navigation';
	import { api, ApiError, type Camera, type MyMails } from '#lib/api.js';
	import { t, tError } from '#lib/i18n/index.svelte.js';
	import Field from './Field.svelte';
	import QuietTimes from './QuietTimes.svelte';

	let { mine, cameras, isAdmin }: { mine: MyMails; cameras: Camera[]; isAdmin: boolean } = $props();

	let enabled = $state(untrack(() => mine.enabled));
	let email = $state(untrack(() => mine.email ?? ''));
	let muted = $state(untrack(() => [...mine.mutedCameras]));
	let quietTimes = $state(untrack(() => mine.quietTimes));
	let busy = $state(false);
	let message = $state('');
	let error = $state('');
	let emailError = $state('');
	let quietError = $state('');

	const why = $derived(
		mine.blocked === 'mailNotAllowed'
			? t('mail.blockedUser')
			: isAdmin
				? t('mail.blockedOffAdmin')
				: t('mail.blockedOff')
	);

	function toggleCamera(id: string, on: boolean) {
		muted = on ? muted.filter((m) => m !== id) : [...muted, id];
		message = '';
	}

	/** Speichert; die Testmail geht immer an die gespeicherte Adresse, deshalb speichert auch ihr Knopf zuerst */
	async function save(test: boolean) {
		busy = true;
		message = error = emailError = quietError = '';
		try {
			if (test && !email.trim()) {
				emailError = t('errors.required');
				return;
			}
			await api('/api/notifications', {
				method: 'PUT',
				body: { enabled, email, mutedCameras: muted, quietTimes }
			});
			if (test) {
				const result = await api<{ email: string }>('/api/notifications/test', { method: 'POST' });
				message = t('mail.testSent', { email: result.email });
			} else message = t('mail.saved');
		} catch (e) {
			if (e instanceof ApiError && e.field('email')) emailError = tError(e.field('email'));
			else if (e instanceof ApiError && e.field('quietTimes'))
				quietError = tError(e.field('quietTimes'));
			else error = e instanceof ApiError ? tError(e.code) : t('errors.network');
			// Inzwischen gesperrt: Seite neu laden, damit der Grund oben steht
			if (e instanceof ApiError && e.status === 409) await invalidateAll();
		} finally {
			busy = false;
		}
	}
</script>

{#if mine.blocked}<p class="why" role="status">{why}</p>{/if}

<form
	class="card"
	onsubmit={(e) => {
		e.preventDefault();
		void save(false);
	}}
	oninput={() => (message = '')}
>
	<fieldset disabled={mine.blocked !== null}>
		<label class="switch">
			<input type="checkbox" bind:checked={enabled} />
			<span
				><strong>{t('mail.receive')}</strong><br /><span class="muted small"
					>{t('mail.receiveHint')}</span
				></span
			>
		</label>
		<div class="part address">
			<Field
				label={t('mail.address')}
				type="email"
				autocomplete="email"
				bind:value={email}
				placeholder={t('mail.addressPlaceholder')}
				error={emailError}
			/>
		</div>
		{#if cameras.length > 0}
			<div class="part">
				<h2>{t('mail.cameras')}</h2>
				<div class="cameras">
					{#each cameras as camera (camera.id)}
						<label
							><span>{camera.name}</span><input
								type="checkbox"
								checked={!muted.includes(camera.id)}
								onchange={(e) => toggleCamera(camera.id, e.currentTarget.checked)}
							/></label
						>
					{/each}
				</div>
			</div>
		{/if}
		<div class="part">
			<QuietTimes bind:times={quietTimes} error={quietError} onchange={() => (message = '')} />
		</div>
		{#if error}<p class="alert" role="alert">{error}</p>{/if}
		<div class="part actions">
			<button type="submit" disabled={busy}>{t('common.save')}</button>
			<button type="button" class="secondary" disabled={busy} onclick={() => save(true)}
				>{t('mail.test')}</button
			>
			<span class="ok" role="status">{message}</span>
		</div>
	</fieldset>
</form>

<style>
	.why {
		margin: 1.25rem 0;
		padding: 0.75rem 1rem;
		border-radius: 10px;
		background: color-mix(in srgb, #e0a800 16%, transparent);
	}
	.card {
		margin-top: 1.25rem;
	}
	fieldset {
		margin: 0;
		padding: 0;
		border: 0;
		min-width: 0;
	}
	fieldset:disabled {
		opacity: 0.55;
	}
	.switch {
		display: flex;
		align-items: flex-start;
		gap: 0.75rem;
	}
	/* Abschnitte: Linie darüber, Überschrift deutlich größer als die Werte */
	.part {
		margin-top: 1.375rem;
		padding-top: 1.375rem;
		border-top: 1px solid var(--border);
	}
	h2,
	.address :global(label) {
		margin: 0 0 0.75rem;
		color: var(--text);
		font-size: 1.15rem;
		font-weight: 700;
	}
	.address :global(.field) {
		margin-bottom: 0;
	}
	.cameras {
		padding: 0 0.875rem;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--bg);
	}
	.cameras label {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 1rem;
		min-height: 3.25rem;
		margin: 0;
		color: var(--text);
		font-size: 1rem;
		font-weight: 400;
	}
	.cameras label + label {
		border-top: 1px solid var(--border);
	}
	.cameras label span {
		min-width: 0;
		overflow-wrap: anywhere;
	}
	.small {
		font-size: 0.875rem;
	}
	.actions {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 0.75rem;
	}
	.ok {
		color: var(--success, #4fd1a5);
		font-weight: 600;
	}
</style>
