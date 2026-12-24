<script lang="ts">
	// Reiter „Mailserver und Versand“ (nur Admin)
	import { untrack } from 'svelte';
	import { invalidateAll } from '$app/navigation';
	import { api, ApiError, type MailServer } from '#lib/api.js';
	import { t, tError } from '#lib/i18n/index.svelte.js';
	import Field from './Field.svelte';

	let { server }: { server: MailServer } = $props();

	const form = $state(
		untrack(() => ({
			...server,
			host: server.host ?? '',
			username: server.username ?? '',
			from: server.from ?? '',
			port: String(server.port),
			lockMinutes: String(server.lockMinutes),
			photoDelaySeconds: String(server.photoDelaySeconds),
			password: ''
		}))
	);
	let busy = $state(false);
	let message = $state('');
	let error = $state('');
	let errors = $state<Record<string, string>>({});

	/** Speichert oder schickt eine Testmail mit den Angaben im Formular, ohne sie zu speichern */
	async function send(test: boolean) {
		busy = true;
		message = error = '';
		errors = {};
		const body = {
			...form,
			hasPassword: undefined,
			// Leeres Zahlenfeld: 0 ist beim Port ungültig und wird dort gemeldet
			port: Math.trunc(Number(form.port)),
			lockMinutes: form.lockMinutes === '' ? -1 : Math.trunc(Number(form.lockMinutes)),
			photoDelaySeconds:
				form.photoDelaySeconds === '' ? -1 : Math.trunc(Number(form.photoDelaySeconds))
		};
		try {
			if (test) {
				const result = await api<{ email: string }>('/api/mail/test', { method: 'POST', body });
				message = t('mail.testSent', { email: result.email });
			} else {
				await api('/api/mail', { method: 'PUT', body });
				form.password = '';
				await invalidateAll();
				message = t('mail.saved');
			}
		} catch (e) {
			if (e instanceof ApiError) {
				errors = Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, tError(v[0])]));
				if (Object.keys(errors).length === 0) error = tError(e.code);
			} else error = t('errors.network');
		} finally {
			busy = false;
		}
	}
</script>

<form
	onsubmit={(e) => {
		e.preventDefault();
		void send(false);
	}}
	oninput={() => (message = '')}
>
	<div class="card">
		<label class="switch only">
			<input type="checkbox" bind:checked={form.enabled} />
			<strong>{t('mail.send')}</strong>
		</label>
	</div>

	<div class="card">
		<h2>{t('mail.server')}</h2>
		<div class="two">
			<Field
				label={t('mail.host')}
				bind:value={form.host}
				placeholder="smtp.example.com"
				autocapitalize="off"
				error={errors.host}
			/>
			<Field
				label={t('mail.port')}
				bind:value={form.port}
				inputmode="numeric"
				error={errors.port}
			/>
		</div>
		<div class="field">
			<label for="mail-security">{t('mail.security')}</label>
			<select id="mail-security" bind:value={form.security}>
				<option value="Auto">{t('mail.securityAuto')}</option>
				<option value="Ssl">{t('mail.securitySsl')}</option>
				<option value="StartTls">{t('mail.securityStartTls')}</option>
				<option value="None">{t('mail.securityNone')}</option>
			</select>
		</div>
		<div class="two even">
			<Field
				label={t('mail.userName')}
				bind:value={form.username}
				autocomplete="off"
				autocapitalize="off"
				error={errors.username}
			/>
			<Field
				label={t('mail.password')}
				type="password"
				bind:value={form.password}
				autocomplete="new-password"
				placeholder={server.hasPassword ? '••••••••' : ''}
				hint={server.hasPassword ? t('mail.passwordStored') : undefined}
			/>
		</div>
		<Field
			label={t('mail.sender')}
			type="email"
			bind:value={form.from}
			placeholder="kamera@example.com"
			error={errors.from}
		/>
		<p class="muted small">{t('mail.privacy')}</p>
	</div>

	<div class="card">
		<h2>{t('mail.delivery')}</h2>
		<div class="numbers">
			<Field
				label={t('mail.lock')}
				bind:value={form.lockMinutes}
				inputmode="numeric"
				hint={t('mail.lockHint')}
				error={errors.lockMinutes}
			/>
			<Field
				label={t('mail.photoDelay')}
				bind:value={form.photoDelaySeconds}
				inputmode="numeric"
				hint={t('mail.photoDelayHint')}
				error={errors.photoDelaySeconds}
			/>
		</div>
		<label class="switch">
			<input type="checkbox" bind:checked={form.drawBoxes} />
			<span
				><strong>{t('mail.boxes')}</strong><br /><span class="muted small"
					>{t('mail.boxesHint')}</span
				></span
			>
		</label>
		<label class="switch">
			<input type="checkbox" bind:checked={form.bcc} />
			<span
				><strong>{t('mail.bcc')}</strong><br /><span class="muted small">{t('mail.bccHint')}</span
				></span
			>
		</label>
	</div>

	{#if error}<p class="alert" role="alert">{error}</p>{/if}
	<div class="actions">
		<button type="submit" disabled={busy}>{t('common.save')}</button>
		<button type="button" class="secondary" disabled={busy} onclick={() => send(true)}
			>{t('mail.test')}</button
		>
		<span class="ok" role="status">{message}</span>
	</div>
</form>

<style>
	.card {
		margin-bottom: 1.25rem;
	}
	h2 {
		margin: 0 0 1rem;
		font-size: 1.15rem;
	}
	.two {
		display: grid;
		grid-template-columns: minmax(0, 1fr) 7rem;
		gap: 0 1rem;
	}
	.two.even {
		grid-template-columns: repeat(auto-fit, minmax(13rem, 1fr));
	}
	.field {
		margin-bottom: 1.1rem;
	}
	.numbers :global(input) {
		max-width: 9rem;
	}
	.switch {
		display: flex;
		align-items: flex-start;
		gap: 0.75rem;
	}
	.switch + .switch {
		margin-top: 1.1rem;
	}
	.switch.only {
		align-items: center;
	}
	.small {
		font-size: 0.875rem;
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
</style>
