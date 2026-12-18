<script lang="ts">
	// Zentrierte Karte für Login und Einrichtung, vor ruhiger „Radar“-Animation
	import type { Snippet } from 'svelte';
	import { fly } from 'svelte/transition';
	import { t } from '#lib/i18n/index.svelte.js';
	import LanguageSwitcher from './LanguageSwitcher.svelte';
	import Logo from './Logo.svelte';

	let { children, wide = false }: { children: Snippet; wide?: boolean } = $props();
</script>

<div class="page">
	<!-- Reine Dekoration: Punktraster, Radar-Schwenk, Linsenringe und Lichtpunkte -->
	<div class="scene" aria-hidden="true">
		<div class="dots"></div>
		<div class="sweep"></div>
		<div class="ring"></div>
		<div class="ring" style:animation-delay="-3s"></div>
		<div class="ring" style:animation-delay="-6s"></div>
		<span class="blip" style:left="22%" style:top="30%"></span>
		<span class="blip" style:left="74%" style:top="64%" style:animation-delay="-1.5s"></span>
		<span class="blip motion" style:left="63%" style:top="22%" style:animation-delay="-2.7s"></span>
	</div>

	<div class="language"><LanguageSwitcher /></div>

	<div class="content">
		<div class="brand"><Logo size={3.5} label={false} /><span>{t('app.name')}</span></div>
		<main class="card" class:wide in:fly={{ y: 16, duration: 450 }}>
			{@render children()}
		</main>
		<footer class="muted">{t('app.tagline')}</footer>
	</div>
</div>

<style>
	.page {
		position: relative;
		min-height: 100vh;
		min-height: 100dvh;
		overflow: hidden;
		isolation: isolate;
	}
	.scene {
		position: fixed;
		inset: 0;
		z-index: -1;
		pointer-events: none;
	}
	.dots {
		position: absolute;
		inset: 0;
		background-image: radial-gradient(
			color-mix(in srgb, var(--accent) 22%, transparent) 1px,
			transparent 1.5px
		);
		background-size: 48px 48px;
		animation: drift 20s linear infinite;
	}
	/* Radar-Schwenk und Ringe gehen von der Bildschirmmitte aus */
	.sweep,
	.ring {
		position: absolute;
		left: 50%;
		top: 50%;
		width: max(140vmax, 70rem);
		aspect-ratio: 1;
		border-radius: 50%;
	}
	.sweep {
		background: conic-gradient(
			from 0deg,
			color-mix(in srgb, var(--accent) 16%, transparent),
			transparent 18%
		);
		transform: translate(-50%, -50%);
		animation: sweep 14s linear infinite;
	}
	.ring {
		border: 1px solid var(--accent);
		transform: translate(-50%, -50%) scale(0.6);
		opacity: 0.12;
		animation: ring 9s linear infinite;
	}
	.blip {
		position: absolute;
		width: 8px;
		height: 8px;
		border-radius: 50%;
		background: var(--success);
		box-shadow: 0 0 12px var(--success);
		opacity: 0.5;
		animation: blink 4s ease-in-out infinite;
	}
	.blip.motion {
		background: var(--motion);
		box-shadow: 0 0 12px var(--motion);
	}
	@keyframes drift {
		to {
			background-position: 48px 48px;
		}
	}
	@keyframes sweep {
		to {
			transform: translate(-50%, -50%) rotate(360deg);
		}
	}
	@keyframes ring {
		from {
			transform: translate(-50%, -50%) scale(0.2);
			opacity: 0.5;
		}
		to {
			transform: translate(-50%, -50%) scale(1);
			opacity: 0;
		}
	}
	@keyframes blink {
		0%,
		100% {
			opacity: 0.15;
		}
		50% {
			opacity: 0.9;
		}
	}
	/* Wer am Gerät „Bewegung reduzieren“ eingestellt hat, sieht ein ruhiges Standbild */
	@media (prefers-reduced-motion: reduce) {
		.dots,
		.sweep,
		.ring,
		.blip {
			animation: none;
		}
	}

	.language {
		position: absolute;
		top: 1rem;
		right: 1rem;
	}
	.content {
		min-height: 100vh;
		min-height: 100dvh;
		display: flex;
		flex-direction: column;
		align-items: center;
		justify-content: center;
		gap: 1.5rem;
		padding: 4rem 1.25rem 2rem;
	}
	.brand {
		display: flex;
		flex-direction: column;
		align-items: center;
		gap: 0.5rem;
		font-size: 1.35rem;
		font-weight: 700;
		letter-spacing: -0.01em;
	}
	main {
		width: 100%;
		max-width: 26rem;
		background: color-mix(in srgb, var(--bg-raised) 88%, transparent);
		backdrop-filter: blur(14px);
	}
	main.wide {
		max-width: 34rem;
	}
	footer {
		font-size: 0.85rem;
	}
</style>
