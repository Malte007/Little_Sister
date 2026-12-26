<script lang="ts">
	// Rundes „?“, das eine Erklärung auf- und zuklappt; den Text zeigt die umgebende Komponente
	import { t } from '#lib/i18n/index.svelte.js';

	let { about, open = $bindable(false) }: { about: string; open?: boolean } = $props();
</script>

<button
	type="button"
	class="help"
	aria-label={t('common.help', { about })}
	aria-expanded={open}
	onclick={() => (open = !open)}>?</button
>

<style>
	.help {
		flex: none;
		position: relative;
		width: 1.6rem;
		height: 1.6rem;
		padding: 0;
		border-color: var(--text-muted);
		border-radius: 50%;
		background: none;
		color: var(--text-muted);
		font-size: 0.8rem;
		line-height: 1;
	}
	/* Größere Tippfläche am Handy */
	.help::after {
		content: '';
		position: absolute;
		inset: -0.5rem;
	}
	.help:hover:not(:disabled) {
		background: var(--bg-input);
	}
	.help[aria-expanded='true'],
	.help[aria-expanded='true']:hover {
		background: var(--accent);
		border-color: var(--accent);
		color: var(--on-accent);
	}
</style>
