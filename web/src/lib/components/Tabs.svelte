<script lang="ts" generics="T extends string">
	// Reiter einer Einstellungsseite; am Handy gleichmäßig über die Breite verteilt
	let { value = $bindable(), tabs }: { value: T; tabs: { value: T; label: string }[] } = $props();
</script>

<div class="tabs">
	{#each tabs as tab (tab.value)}
		<button type="button" aria-pressed={value === tab.value} onclick={() => (value = tab.value)}
			>{tab.label}</button
		>
	{/each}
</div>

<style>
	.tabs {
		display: flex;
		gap: 0.25rem;
		margin: 1.25rem 0;
		padding-bottom: 0.5rem;
		border-bottom: 1px solid var(--border);
	}
	button {
		min-height: 2.75rem;
		padding: 0.5rem 0.9rem;
		background: none;
		color: var(--text-muted);
	}
	button:hover:not(:disabled) {
		background: var(--bg-input);
	}
	button[aria-pressed='true'],
	button[aria-pressed='true']:hover {
		background: var(--bg-input);
		color: var(--text);
	}
	@media (max-width: 640px) {
		button {
			flex: 1 1 auto;
			padding: 0.5rem 0.25rem;
			font-size: 0.95rem;
		}
	}
</style>
