<script lang="ts">
	// Rahmen der angemeldeten Oberfläche: Navigation oben, Inhalt darunter
	import { onMount, type Snippet } from 'svelte';
	import { goto, invalidateAll } from '$app/navigation';
	import { page } from '$app/state';
	import { api, type CurrentUser } from '#lib/api.js';
	import { t } from '#lib/i18n/index.svelte.js';
	import { connectStatus, disconnectStatus } from '#lib/live/status.svelte.js';
	import LanguageSwitcher from './LanguageSwitcher.svelte';
	import Logo from './Logo.svelte';

	let { user, children }: { user: CurrentUser; children: Snippet } = $props();
	const isAdmin = $derived(user.roles.includes('Admin'));

	// Ausklappmenü „Einstellungen“ (Kameras, KI-Erkennung)
	let settingsOpen = $state(false);
	let settingsMenu = $state<HTMLElement>();
	const inSettings = $derived(
		page.url.pathname.startsWith('/cameras') || page.url.pathname.startsWith('/settings')
	);

	// Nach jedem Seitenwechsel schließen
	$effect(() => {
		void page.url.pathname;
		settingsOpen = false;
	});

	/** Schließt das Menü bei Klick daneben oder mit Escape */
	function closeOutside(event: Event) {
		if (!settingsOpen) return;
		if (event instanceof KeyboardEvent) {
			if (event.key === 'Escape') settingsOpen = false;
		} else if (!settingsMenu?.contains(event.target as Node)) settingsOpen = false;
	}

	// Statusmeldungen der Kameras empfangen, solange jemand angemeldet ist
	onMount(() => {
		connectStatus();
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
	<a href="/" class="brand"><Logo /></a>
	<nav>
		<a href="/" class:active={page.url.pathname === '/'}>{t('nav.overview')}</a>
		<a href="/recordings" class:active={page.url.pathname.startsWith('/recordings')}
			>{t('nav.recordings')}</a
		>
		{#if isAdmin}
			<a href="/users" class:active={page.url.pathname.startsWith('/users')}>{t('nav.users')}</a>
		{/if}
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
					<a href="/cameras" class:active={page.url.pathname.startsWith('/cameras')}
						>{t('nav.cameras')}</a
					>
					{#if isAdmin}
						<a href="/settings/ai" class:active={page.url.pathname.startsWith('/settings/ai')}
							>{t('nav.ai')}</a
						>
					{/if}
				</div>
			{/if}
		</div>
	</nav>
	<div class="right">
		<LanguageSwitcher />
		<span class="muted user">{user.userName}</span>
		<button class="secondary" onclick={logout}>{t('common.logout')}</button>
	</div>
</header>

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
	nav {
		display: flex;
		gap: 0.25rem;
		flex: 1;
	}
	nav a {
		color: var(--text-muted);
		text-decoration: none;
		padding: 0.45rem 0.8rem;
		border-radius: 8px;
		transition:
			color 0.2s,
			background 0.2s;
	}
	nav a:hover,
	nav a.active,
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
	@media (max-width: 640px) {
		header {
			flex-wrap: wrap;
			gap: 0.75rem;
			padding: 0.75rem 1rem;
		}
		nav {
			order: 3;
			flex-basis: 100%;
			flex-wrap: wrap;
		}
		/* Schmaler, damit alle Menüpunkte auf das Handy passen */
		nav a,
		.nav-button {
			padding: 0.45rem 0.6rem;
		}
		.user {
			display: none;
		}
		main {
			padding: 1.25rem 1rem;
		}
	}
</style>
