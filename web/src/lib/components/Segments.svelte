<script lang="ts" generics="T extends string | number">
	// Auswahl aus wenigen Möglichkeiten nebeneinander
	let {
		label,
		value = $bindable(),
		options
	}: { label: string; value: T; options: { value: T; label: string }[] } = $props();
</script>

<div class="segments" role="group" aria-label={label}>
	{#each options as option (option.value)}
		<button
			type="button"
			aria-pressed={value === option.value}
			onclick={() => (value = option.value)}>{option.label}</button
		>
	{/each}
</div>

<style>
	.segments {
		display: grid;
		grid-auto-flow: column;
		grid-auto-columns: minmax(0, 1fr);
		gap: 0.25rem;
		padding: 0.25rem;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--bg);
	}
	button {
		min-height: 2.75rem;
		padding: 0.5rem 0.25rem;
		border-radius: 8px;
		background: none;
		color: var(--text);
		font-weight: 500;
		line-height: 1.25;
	}
	button:hover:not(:disabled) {
		background: var(--bg-input);
	}
	button[aria-pressed='true'],
	button[aria-pressed='true']:hover {
		background: var(--accent);
		color: var(--on-accent);
		font-weight: 600;
	}
</style>
