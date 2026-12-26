<script lang="ts">
	// Eingabefeld mit Beschriftung, Hinweis oder „?“, Einheit und Fehlermeldung
	import type { HTMLInputAttributes } from 'svelte/elements';
	import { slide } from 'svelte/transition';
	import HelpButton from './HelpButton.svelte';

	// Eindeutige ID ohne crypto.randomUUID(): das gibt es nur unter HTTPS oder localhost,
	// nicht bei http://<IP> im Heimnetz
	const uid = $props.id();

	let {
		label,
		value = $bindable(''),
		hint,
		info,
		unit,
		heading = false,
		error,
		id = uid,
		...rest
	}: HTMLInputAttributes & {
		label: string;
		value?: string;
		hint?: string;
		/** Erklärung hinter einem „?“ statt dauerhaft unter dem Feld */
		info?: string;
		/** Einheit hinter einem kurzen Zahlenfeld */
		unit?: string;
		/** Beschriftung so groß wie die Überschrift eines Abschnitts */
		heading?: boolean;
		error?: string;
	} = $props();

	let open = $state(false);
</script>

<div class="field">
	{#if info}
		<div class="label">
			<label for={id} class:heading>{label}</label>
			<HelpButton about={label} bind:open />
		</div>
		{#if open}<p class="info" transition:slide={{ duration: 180 }}>{info}</p>{/if}
	{:else}
		<label for={id} class:heading>{label}</label>
	{/if}
	{#if unit}
		<div class="unit">
			<input {id} bind:value aria-invalid={error ? 'true' : undefined} {...rest} />
			<span class="muted">{unit}</span>
		</div>
	{:else}
		<input {id} bind:value aria-invalid={error ? 'true' : undefined} {...rest} />
	{/if}
	{#if error}
		<p class="error" transition:slide={{ duration: 180 }}>{error}</p>
	{:else if hint}
		<p class="hint muted">{hint}</p>
	{/if}
</div>

<style>
	.field {
		margin-bottom: 1.1rem;
	}
	.label {
		display: flex;
		align-items: center;
		gap: 0.5rem;
		margin-bottom: 0.35rem;
	}
	.label label {
		margin: 0;
	}
	.heading,
	.label .heading {
		margin-bottom: 0.75rem;
		font-size: 1.15rem;
		font-weight: 700;
	}
	.unit {
		display: flex;
		align-items: center;
		gap: 0.6rem;
	}
	.unit input {
		width: 7rem;
	}
	.unit span {
		font-size: 0.875rem;
	}
	.hint {
		font-size: 0.8rem;
		margin: 0.35rem 0 0;
	}
	.error {
		margin: 0.35rem 0 0;
	}
</style>
