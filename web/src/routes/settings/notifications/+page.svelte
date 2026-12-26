<script lang="ts">
	// Seite „Benachrichtigung“: eigene Mails für alle, Mailserver und Versand nur für Admins
	import MailServerForm from '#lib/components/MailServerForm.svelte';
	import MyMailsForm from '#lib/components/MyMailsForm.svelte';
	import Tabs from '#lib/components/Tabs.svelte';
	import { t } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	type Tab = 'mine' | 'server';
	let tab = $state<Tab>('mine');
	const tabs = $derived<{ value: Tab; label: string }[]>([
		{ value: 'mine', label: t('mail.tabMine') },
		{ value: 'server', label: t('mail.tabServer') }
	]);
</script>

<section>
	<h1>{t('mail.title')}</h1>

	{#if data.server}
		<Tabs bind:value={tab} {tabs} />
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
</style>
