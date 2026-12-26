<script lang="ts">
	// Reiter „Mailserver und Versand“ (nur Admin)
	import { untrack } from 'svelte';
	import { invalidateAll } from '$app/navigation';
	import { api, ApiError, type MailServer } from '#lib/api.js';
	import { t, tError } from '#lib/i18n/index.svelte.js';
	import Field from './Field.svelte';
	import Switch from './Switch.svelte';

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
			offlineMinutes: String(server.offlineMinutes),
			password: ''
		}))
	);
	let busy = $state(false);
	let message = $state('');
	let error = $state('');
	let errors = $state<Record<string, string>>({});

	/** Ganze Zahl aus dem Feld; alles andere wird -1, damit der Server den erlaubten Bereich meldet */
	const whole = (text: string) => (/^\d{1,9}$/.test(text.trim()) ? Number(text) : -1);

	/** Speichert oder schickt eine Testmail mit den Angaben im Formular, ohne sie zu speichern */
	async function send(test: boolean) {
		busy = true;
		message = error = '';
		errors = {};
		const body = {
			...form,
			hasPassword: undefined,
			port: whole(form.port),
			lockMinutes: whole(form.lockMinutes),
			photoDelaySeconds: whole(form.photoDelaySeconds),
			offlineMinutes: whole(form.offlineMinutes)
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
	class="card parts"
	onsubmit={(e) => {
		e.preventDefault();
		void send(false);
	}}
	oninput={() => (message = '')}
>
	<div class="part">
		<h2>{t('mail.send')}</h2>
		<div class="rows"><Switch label={t('mail.sendOn')} bind:checked={form.enabled} /></div>
	</div>

	<div class="part">
		<h2>{t('mail.server')}</h2>
		<div class="two server">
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
		<div class="two">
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
				placeholder={server.hasPassword ? t('mail.passwordStored') : ''}
			/>
		</div>
		<Field
			label={t('mail.sender')}
			type="email"
			bind:value={form.from}
			placeholder="kamera@example.com"
			info={t('mail.privacy')}
			error={errors.from}
		/>
	</div>

	<div class="part">
		<h2>{t('mail.delivery')}</h2>
		<div class="two">
			<Field
				label={t('mail.lock')}
				unit={t('mail.minutes')}
				bind:value={form.lockMinutes}
				inputmode="numeric"
				info={t('mail.lockHint')}
				error={errors.lockMinutes}
			/>
			<Field
				label={t('mail.photoDelay')}
				unit={t('mail.seconds')}
				bind:value={form.photoDelaySeconds}
				inputmode="numeric"
				info={t('mail.photoDelayHint')}
				error={errors.photoDelaySeconds}
			/>
		</div>
		<div class="rows">
			<Switch label={t('mail.boxes')} info={t('mail.boxesHint')} bind:checked={form.drawBoxes} />
			<Switch label={t('mail.bcc')} info={t('mail.bccHint')} bind:checked={form.bcc} />
		</div>
	</div>

	<div class="part">
		<h2>{t('mail.system')}</h2>
		<div class="rows system">
			<Switch
				label={t('mail.systemFaults')}
				info={t('mail.systemFaultsHint')}
				bind:checked={form.systemFaults}
			/>
		</div>
		<Field
			label={t('mail.offline')}
			unit={t('mail.minutes')}
			bind:value={form.offlineMinutes}
			inputmode="numeric"
			error={errors.offlineMinutes}
		/>
	</div>

	<div class="part">
		{#if error}<p class="alert" role="alert">{error}</p>{/if}
		<div class="actions">
			<button type="submit" disabled={busy}>{t('common.save')}</button>
			<button type="button" class="secondary" disabled={busy} onclick={() => send(true)}
				>{t('mail.test')}</button
			>
			<span class="ok" role="status">{message}</span>
		</div>
	</div>
</form>

<style>
	.two {
		display: grid;
		grid-template-columns: repeat(auto-fit, minmax(13rem, 1fr));
		gap: 0 1rem;
		align-items: start;
	}
	/* Port bleibt auch am Handy neben dem Server */
	.two.server {
		grid-template-columns: minmax(0, 1fr) 7rem;
	}
	.field {
		margin-bottom: 1.1rem;
	}
	.system {
		margin-bottom: 1.1rem;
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
