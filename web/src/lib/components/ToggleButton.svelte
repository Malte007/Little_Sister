<script lang="ts">
	// Umschalter als Knopf: Symbol plus Text, eingeschaltet = farbig gefüllt (aria-pressed für Screenreader)
	import Icon, { type IconName } from './Icon.svelte';

	let {
		pressed,
		icon,
		label,
		title,
		compact = false,
		onclick
	}: {
		pressed: boolean;
		icon: IconName;
		label: string;
		title?: string;
		/** Nur das Symbol zeigen, Text bleibt für Screenreader und Tooltip */
		compact?: boolean;
		onclick: () => void;
	} = $props();
</script>

<button
	type="button"
	class="toggle"
	class:on={pressed}
	class:compact
	aria-pressed={pressed}
	aria-label={compact ? label : undefined}
	title={title ?? (compact ? label : undefined)}
	{onclick}
>
	<Icon name={icon} />
	{#if !compact}<span>{label}</span>{/if}
</button>

<style>
	.toggle {
		min-height: 2.75rem;
		padding: 0 0.9rem;
		gap: 0.5rem;
		background: transparent;
		color: var(--text);
		border-color: var(--border);
	}
	.toggle:hover:not(:disabled) {
		background: var(--bg-input);
	}
	.toggle.compact {
		width: 2.75rem;
		padding: 0;
	}
	.toggle.on,
	.toggle.on:hover:not(:disabled) {
		background: var(--accent);
		border-color: var(--accent);
		color: var(--on-accent);
	}
</style>
