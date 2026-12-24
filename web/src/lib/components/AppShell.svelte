<script lang="ts">
	// Rahmen der angemeldeten Oberfläche: Navigation oben, am Handy als Burger-Menü von links
	import { onMount, tick, type Snippet } from 'svelte';
	import { fade, fly } from 'svelte/transition';
	import { goto, invalidateAll } from '$app/navigation';
	import { page } from '$app/state';
	import { api, type CurrentUser } from '#lib/api.js';
	import { t } from '#lib/i18n/index.svelte.js';
	import { connectStatus, disconnectStatus } from '#lib/live/status.svelte.js';
	import FaultMenu from './FaultMenu.svelte';
	import Icon, { type IconName } from './Icon.svelte';
	import LanguageSwitcher from './LanguageSwitcher.svelte';
	import Logo from './Logo.svelte';

	let { user, children }: { user: CurrentUser; children: Snippet } = $props();
	const isAdmin = $derived(user.roles.includes('Admin'));
	const role = $derived(isAdmin ? 'Admin' : 'Viewer');

	interface NavItem {
		href: string;
		label: string;
		icon: IconName;
		active: boolean;
	}

	const path = $derived(page.url.pathname);
	// Hauptpunkte und Einstellungen, gemeinsam für Kopfzeile und Burger-Menü
	const mainItems = $derived<NavItem[]>([
		{ href: '/', label: t('nav.overview'), icon: 'grid', active: path === '/' },
		{
			href: '/recordings',
			label: t('nav.recordings'),
			icon: 'clock',
			active: path.startsWith('/recordings')
		},
		...(isAdmin
			? [
					{
						href: '/users',
						label: t('nav.users'),
						icon: 'users' as const,
						active: path.startsWith('/users')
					}
				]
			: [])
	]);
	const settingsItems = $derived<NavItem[]>([
		{
			href: '/cameras',
			label: t('nav.cameras'),
			icon: 'camera',
			active: path.startsWith('/cameras')
		},
		...(isAdmin
			? [
					{
						href: '/settings/general',
						label: t('nav.general'),
						icon: 'sliders' as const,
						active: path.startsWith('/settings/general')
					},
					{
						href: '/settings/ai',
						label: t('nav.ai'),
						icon: 'boxes' as const,
						active: path.startsWith('/settings/ai')
					}
				]
			: []),
		{
			href: '/settings/notifications',
			label: t('nav.notifications'),
			icon: 'mail',
			active: path.startsWith('/settings/notifications')
		},
		...(isAdmin
			? [
					{
						href: '/settings/log',
						label: t('nav.log'),
						icon: 'log' as const,
						active: path.startsWith('/settings/log')
					}
				]
			: [])
	]);
	const inSettings = $derived(settingsItems.some((i) => i.active));

	// Ausklappmenü „Einstellungen“ (Desktop) und Burger-Menü (Handy)
	let settingsOpen = $state(false);
	let settingsMenu = $state<HTMLElement>();
	let drawerOpen = $state(false);
	let drawer = $state<HTMLElement>();
	let burger = $state<HTMLButtonElement>();

	// Nach jedem Seitenwechsel beide Menüs schließen
	$effect(() => {
		void page.url.pathname;
		settingsOpen = false;
		drawerOpen = false;
	});

	/** Öffnet das Burger-Menü und setzt den Fokus hinein (Tastatur, Screenreader) */
	async function openDrawer() {
		drawerOpen = true;
		await tick();
		drawer?.querySelector<HTMLElement>('a, button')?.focus();
	}

	function closeDrawer() {
		drawerOpen = false;
		burger?.focus();
	}

	/** Schließt die Menüs bei Klick daneben oder mit Escape */
	function closeOutside(event: Event) {
		if (event instanceof KeyboardEvent) {
			if (event.key !== 'Escape') return;
			if (drawerOpen) closeDrawer();
			settingsOpen = false;
		} else if (settingsOpen && !settingsMenu?.contains(event.target as Node)) settingsOpen = false;
	}

	// Seite hinter dem offenen Burger-Menü nicht mitscrollen
	$effect(() => {
		document.documentElement.style.overflow = drawerOpen ? 'hidden' : '';
	});

	// Statusmeldungen der Kameras empfangen, solange jemand angemeldet ist
	onMount(() => {
		connectStatus(isAdmin);
		return disconnectStatus;
	});

	async function logout() {
		disconnectStatus();
		await api('/api/auth/logout', { method: 'POST' });
		await goto('/login');
		await invalidateAll();
	}
</script>

<svelte:window onclick={closeOutside} onkeydown={closeOutside} />

<header>
	<button
		bind:this={burger}
		type="button"
		class="burger"
		aria-label={t('nav.openMenu')}
		aria-expanded={drawerOpen}
		aria-controls="nav-drawer"
		onclick={openDrawer}
	>
		<Icon name="menu" size={24} />
	</button>
	<a href="/" class="brand"><Logo /></a>
	<nav class="desktop" aria-label={t('nav.main')}>
		{#each mainItems as item (item.href)}
			<a href={item.href} class:active={item.active}>{item.label}</a>
		{/each}
		<div class="dropdown" bind:this={settingsMenu}>
			<button
				type="button"
				class="nav-button"
				class:active={inSettings}
				aria-haspopup="true"
				aria-expanded={settingsOpen}
				onclick={() => (settingsOpen = !settingsOpen)}
			>
				{t('nav.settings')} <span class="caret" aria-hidden="true">▾</span>
			</button>
			{#if settingsOpen}
				<div class="menu">
					{#each settingsItems as item (item.href)}
						<a href={item.href} class:active={item.active}>{item.label}</a>
					{/each}
				</div>
			{/if}
		</div>
	</nav>
	{#if isAdmin}<FaultMenu />{/if}
	<div class="right">
		<LanguageSwitcher />
		<span class="muted user">{user.userName}</span>
		<button class="secondary" onclick={logout}>{t('common.logout')}</button>
	</div>
</header>

{#if drawerOpen}
	<button
		type="button"
		class="backdrop"
		aria-label={t('nav.closeMenu')}
		tabindex="-1"
		onclick={closeDrawer}
		transition:fade={{ duration: 150 }}
	></button>
	<aside
		id="nav-drawer"
		class="drawer"
		aria-label={t('nav.main')}
		bind:this={drawer}
		transition:fly={{ x: -320, duration: 220, opacity: 1 }}
	>
		<div class="drawer-head">
			<Logo />
			<button type="button" class="close" aria-label={t('nav.closeMenu')} onclick={closeDrawer}>
				<Icon name="close" size={22} />
			</button>
		</div>
		<nav class="drawer-nav">
			{#each mainItems as item (item.href)}
				<a
					href={item.href}
					class:active={item.active}
					aria-current={item.active ? 'page' : undefined}
				>
					<Icon name={item.icon} size={22} />{item.label}
				</a>
			{/each}
			<p class="section">{t('nav.settings')}</p>
			{#each settingsItems as item (item.href)}
				<a
					href={item.href}
					class:active={item.active}
					aria-current={item.active ? 'page' : undefined}
				>
					<Icon name={item.icon} size={22} />{item.label}
				</a>
			{/each}
		</nav>
		<div class="drawer-foot">
			<div class="who">
				<span class="avatar" aria-hidden="true">{user.userName.slice(0, 1).toUpperCase()}</span>
				<div>
					<strong>{user.userName}</strong>
					<span class="muted">{t(`roles.${role}`)}</span>
				</div>
				<LanguageSwitcher />
			</div>
			<button class="danger logout" onclick={logout}>
				<Icon name="logout" />{t('common.logout')}
			</button>
		</div>
	</aside>
{/if}

<main>
	{@render children()}
</main>

<style>
	header {
		position: sticky;
		top: 0;
		z-index: 10;
		display: flex;
		align-items: center;
		gap: 1.5rem;
		padding: 0.75rem 1.5rem;
		background: color-mix(in srgb, var(--bg) 80%, transparent);
		backdrop-filter: blur(12px);
		border-bottom: 1px solid var(--border);
	}
	.brand {
		color: inherit;
		text-decoration: none;
	}
	.burger {
		display: none;
	}
	nav.desktop {
		display: flex;
		gap: 0.25rem;
		flex: 1;
	}
	nav.desktop a {
		color: var(--text-muted);
		text-decoration: none;
		padding: 0.45rem 0.8rem;
		border-radius: 8px;
		transition:
			color 0.2s,
			background 0.2s;
	}
	nav.desktop a:hover,
	nav.desktop a.active,
	.nav-button:hover,
	.nav-button.active {
		color: var(--text);
		background: var(--bg-input);
	}
	/* Sieht aus wie die übrigen Menüpunkte, nicht wie ein Knopf */
	.nav-button {
		font: inherit;
		font-weight: inherit;
		gap: 0.3rem;
		color: var(--text-muted);
		background: none;
		border: none;
		padding: 0.45rem 0.8rem;
		border-radius: 8px;
		cursor: pointer;
		transition:
			color 0.2s,
			background 0.2s;
	}
	.caret {
		font-size: 0.75em;
	}
	.dropdown {
		position: relative;
	}
	.menu {
		position: absolute;
		top: calc(100% + 0.35rem);
		left: 0;
		z-index: 20;
		display: flex;
		flex-direction: column;
		min-width: 12rem;
		padding: 0.35rem;
		background: var(--bg-raised);
		border: 1px solid var(--border);
		border-radius: 10px;
		box-shadow: 0 8px 24px rgb(0 0 0 / 0.15);
	}
	.right {
		display: flex;
		align-items: center;
		gap: 0.75rem;
	}
	.right button {
		padding: 0.45rem 0.9rem;
	}
	main {
		max-width: 72rem;
		margin: 0 auto;
		padding: 2rem 1.5rem;
	}

	/* Burger-Menü: Leiste von links mit großen Tippflächen */
	.backdrop {
		position: fixed;
		inset: 0;
		z-index: 30;
		padding: 0;
		border: 0;
		border-radius: 0;
		background: rgb(0 0 0 / 0.55);
		cursor: default;
	}
	.backdrop:hover:not(:disabled) {
		background: rgb(0 0 0 / 0.55);
	}
	.drawer {
		position: fixed;
		inset: 0 auto 0 0;
		z-index: 31;
		width: min(20rem, 85vw);
		display: flex;
		flex-direction: column;
		gap: 0.25rem;
		padding: 0.75rem 0.75rem calc(1rem + env(safe-area-inset-bottom));
		background: var(--bg-raised);
		border-right: 1px solid var(--border);
		box-shadow: 20px 0 60px rgb(0 0 0 / 0.4);
		overflow-y: auto;
	}
	.drawer-head {
		display: flex;
		align-items: center;
		justify-content: space-between;
		padding: 0.25rem 0.25rem 0.75rem 0.6rem;
		font-size: 1.1rem;
	}
	.close,
	.burger {
		width: 2.75rem;
		height: 2.75rem;
		padding: 0;
		background: none;
		color: var(--text);
		border: 0;
	}
	.close:hover:not(:disabled),
	.burger:hover:not(:disabled) {
		background: var(--bg-input);
	}
	.drawer-nav {
		display: flex;
		flex-direction: column;
		gap: 0.2rem;
		flex: 1;
	}
	.drawer-nav a {
		display: flex;
		align-items: center;
		gap: 0.9rem;
		min-height: 3.1rem;
		padding: 0 0.9rem;
		border-radius: 12px;
		color: var(--text);
		text-decoration: none;
	}
	.drawer-nav a:hover {
		background: var(--bg-input);
	}
	.drawer-nav a.active {
		background: color-mix(in srgb, var(--accent) 22%, var(--bg-raised));
		font-weight: 600;
	}
	.section {
		margin: 1rem 0 0.25rem;
		padding: 0 0.9rem;
		font-size: 0.75rem;
		font-weight: 600;
		letter-spacing: 0.06em;
		text-transform: uppercase;
		color: var(--text-muted);
	}
	.drawer-foot {
		display: flex;
		flex-direction: column;
		gap: 0.75rem;
		padding-top: 0.75rem;
		border-top: 1px solid var(--border);
	}
	.who {
		display: flex;
		align-items: center;
		gap: 0.75rem;
		padding: 0 0.4rem;
	}
	.who div {
		flex: 1;
		display: flex;
		flex-direction: column;
		min-width: 0;
	}
	.who span.muted {
		font-size: 0.85rem;
	}
	.avatar {
		flex: none;
		width: 2.3rem;
		height: 2.3rem;
		display: grid;
		place-items: center;
		border-radius: 50%;
		font-weight: 600;
		color: var(--accent);
		background: color-mix(in srgb, var(--accent) 18%, var(--bg-raised));
	}
	.logout {
		min-height: 3rem;
	}

	/* Handy: nur Burger und Logo in der Kopfzeile */
	@media (max-width: 768px) {
		header {
			gap: 0.25rem;
			padding: 0.5rem 0.5rem;
		}
		.burger {
			display: inline-flex;
		}
		nav.desktop,
		.right {
			display: none;
		}
		main {
			padding: 1.25rem 1rem;
		}
	}
</style>
