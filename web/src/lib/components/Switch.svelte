<script lang="ts">
	// Schalterzeile: Text links, Schalter rechts, auf Wunsch mit „?“; mehrere stehen in einem Kasten (.rows)
	import { slide } from 'svelte/transition';
	import HelpButton from './HelpButton.svelte';

	const id = $props.id();

	let {
		label,
		checked = $bindable(false),
		indeterminate = false,
		disabled = false,
		info,
		onchange
	}: {
		label: string;
		checked?: boolean;
		indeterminate?: boolean;
		disabled?: boolean;
		info?: string;
		onchange?: (checked: boolean) => void;
	} = $props();

	let open = $state(false);
</script>

<div class="cell">
	<div class="line">
		<label for={id}>{label}</label>
		{#if info}<HelpButton about={label} bind:open />{/if}
		<input
			{id}
			type="checkbox"
			bind:checked
			{indeterminate}
			{disabled}
			onchange={(e) => onchange?.(e.currentTarget.checked)}
		/>
	</div>
	{#if info && open}<p class="info" transition:slide={{ duration: 180 }}>{info}</p>{/if}
</div>

<style>
	.cell + :global(.cell) {
		border-top: 1px solid var(--border);
	}
	.line {
		display: flex;
		align-items: center;
		gap: 0.6rem;
		min-height: 3.25rem;
	}
	label {
		min-width: 0;
		margin: 0;
		padding: 0.5rem 0;
		font-size: 1rem;
		font-weight: 400;
		overflow-wrap: anywhere;
		cursor: pointer;
	}
	input {
		margin-left: auto;
	}
	.info {
		margin-bottom: 0.75rem;
	}
</style>
