<script lang="ts">
	// Seite „Benachrichtigung“: eigene Mails für alle, Mailserver und Versand nur für Admins
	import MailServerForm from '#lib/components/MailServerForm.svelte';
	import MyMailsForm from '#lib/components/MyMailsForm.svelte';
	import { t } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let tab = $state<'mine' | 'server'>('mine');
</script>

<section>
	<h1>{t('mail.title')}</h1>
	<p class="muted">{t('mail.subtitle')}</p>

	{#if data.server}
		<div class="tabs">
			<button aria-pressed={tab === 'mine'} onclick={() => (tab = 'mine')}
				>{t('mail.tabMine')}</button
			>
			<button aria-pressed={tab === 'server'} onclick={() => (tab = 'server')}
				>{t('mail.tabServer')}</button
			>
		</div>
	{/if}

	{#if data.server && tab === 'server'}
		<MailServerForm server={data.server} />
	{:else}
		<MyMailsForm mine={data.mine} cameras={data.cameras} isAdmin={data.server !== null} />
	{/if}
</section>

<style>
	section {
		max-width: 42.5rem;
	}
	h1 {
		font-size: 1.8rem;
	}
	.tabs {
		display: flex;
		flex-wrap: wrap;
		gap: 0.25rem;
		margin: 1.25rem 0;
		padding-bottom: 0.5rem;
		border-bottom: 1px solid var(--border);
	}
	.tabs button {
		padding: 0.6rem 0.9rem;
		background: none;
		color: var(--text-muted);
	}
	.tabs button:hover {
		background: var(--bg-input);
	}
	.tabs button[aria-pressed='true'] {
		background: var(--bg-input);
		color: var(--text);
	}
	.muted {
		margin-top: 0.25rem;
	}
</style>
