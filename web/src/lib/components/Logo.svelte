<script lang="ts">
	// Schriftzug mit eigenem Symbol: Wandkamera mit Auge (Kamera in Akzentfarbe, Auge in Hintergrundfarbe)
	import { t } from '#lib/i18n/index.svelte.js';

	let { size = 1.9, label = true }: { size?: number; label?: boolean } = $props();
</script>

<span class="logo" style:--size="{size}rem">
	<svg viewBox="0 0 48 48" aria-hidden="true">
		<rect x="3" y="12" width="5" height="16" rx="2" fill="currentColor" />
		<path d="M8 20h8" stroke="currentColor" stroke-width="3.4" stroke-linecap="round" />
		<g transform="rotate(14 28 22)">
			<rect x="13" y="13" width="30" height="16" rx="5" fill="currentColor" />
			<path
				class="eye"
				d="M20 21C23 17.5 31 17.5 34 21C31 24.5 23 24.5 20 21Z"
				fill="none"
				stroke-width="2"
				stroke-linejoin="round"
			/>
			<circle class="pupil" cx="27" cy="21" r="2.8" />
		</g>
	</svg>
	{#if label}{t('app.name')}{/if}
</span>

<style>
	.logo {
		display: inline-flex;
		align-items: center;
		gap: 0.55rem;
		font-weight: 700;
		letter-spacing: -0.01em;
	}
	svg {
		width: var(--size);
		height: var(--size);
		color: var(--accent);
	}
	.eye {
		stroke: var(--bg);
	}
	.pupil {
		fill: var(--bg);
	}
</style>
