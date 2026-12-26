<script lang="ts">
	// Reiter „Meine Mails“: eigene Adresse, an/aus und Auswahl der Kameras
	import { untrack } from 'svelte';
	import { invalidateAll } from '$app/navigation';
	import { api, ApiError, type Camera, type MyMails } from '#lib/api.js';
	import { t, tError } from '#lib/i18n/index.svelte.js';
	import Field from './Field.svelte';
	import QuietTimes from './QuietTimes.svelte';
	import Segments from './Segments.svelte';
	import Switch from './Switch.svelte';

	let { mine, cameras, isAdmin }: { mine: MyMails; cameras: Camera[]; isAdmin: boolean } = $props();

	let enabled = $state(untrack(() => mine.enabled));
	let email = $state(untrack(() => mine.email ?? ''));
	let muted = $state(untrack(() => [...mine.mutedCameras]));
	let quietTimes = $state(untrack(() => mine.quietTimes));
	let language = $state(untrack(() => mine.language));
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
				body: { enabled, email, mutedCameras: muted, quietTimes, language }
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
		<div class="rows">
			<Switch label={t('mail.receive')} info={t('mail.receiveHint')} bind:checked={enabled} />
		</div>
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
		<div class="part">
			<h2>{t('mail.language')}</h2>
			<Segments
				label={t('mail.language')}
				bind:value={() => language, (value) => ((language = value), (message = ''))}
				options={[
					{ value: 'de', label: 'Deutsch' },
					{ value: 'en', label: 'English' }
				]}
			/>
		</div>
		{#if cameras.length > 0}
			<div class="part">
				<h2>{t('mail.cameras')}</h2>
				<div class="rows">
					{#each cameras as camera (camera.id)}
						<Switch
							label={camera.name}
							checked={!muted.includes(camera.id)}
							onchange={(on) => toggleCamera(camera.id, on)}
						/>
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
		padding: 1.5rem;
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
	@media (max-width: 640px) {
		.card {
			padding: 1.1rem;
		}
	}
</style>
