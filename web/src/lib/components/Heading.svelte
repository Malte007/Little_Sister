<script lang="ts">
	// Überschrift eines Abschnitts mit „?“ für die Erklärung
	import { slide } from 'svelte/transition';
	import HelpButton from './HelpButton.svelte';

	let { title, info, level = 2 }: { title: string; info: string; level?: 2 | 3 } = $props();
	let open = $state(false);
</script>

<div class="title">
	<svelte:element this={`h${level}`}>{title}</svelte:element>
	<HelpButton about={title} bind:open />
</div>
{#if open}<p class="info" transition:slide={{ duration: 180 }}>{info}</p>{/if}

<style>
	.title {
		display: flex;
		align-items: center;
		gap: 0.5rem;
		margin-bottom: 0.75rem;
	}
	h2,
	h3 {
		margin: 0;
		font-size: 1.15rem;
	}
	h3 {
		font-size: 1rem;
	}
</style>
