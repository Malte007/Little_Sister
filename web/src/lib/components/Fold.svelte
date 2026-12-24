<script lang="ts">
	// Aufklappbarer Bereich: mit Wert als Kasten („Sichtbar für: Alle“), ohne Wert als Textzeile mit Pfeil („Erweiterte Einstellungen“)
	import type { Snippet } from 'svelte';
	import { t } from '#lib/i18n/index.svelte.js';
	import Icon from './Icon.svelte';

	let { title, value, children }: { title: string; value?: string; children: Snippet } = $props();
	let open = $state(false);
</script>

<details bind:open>
	{#if value}
		<summary class="box">
			<span>{title}: <span class="value">{value}</span></span>
			<span class="muted">{open ? t('common.hide') : t('common.show')}</span>
		</summary>
	{:else}
		<summary class="line">
			<span class="arrow"><Icon name="chevronDown" size={18} /></span>{title}
		</summary>
	{/if}
	<div class="content" class:inset={!value}>{@render children()}</div>
</details>

<style>
	summary {
		display: flex;
		justify-content: space-between;
		align-items: center;
		font-weight: 600;
		list-style: none;
		cursor: pointer;
	}
	.box {
		gap: 1rem;
		min-height: 3.25rem;
		padding: 0 0.875rem;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--bg);
	}
	/* Nur so breit wie der Text, damit die Zeile nicht wie ein Feld wirkt */
	.line {
		justify-content: flex-start;
		gap: 0.5rem;
		width: fit-content;
		min-height: 2.75rem;
		color: var(--accent);
	}
	.line:hover {
		text-decoration: underline;
	}
	.arrow {
		display: flex;
		transform: rotate(-90deg);
		transition: transform 0.15s;
	}
	details[open] .arrow {
		transform: none;
	}
	summary::-webkit-details-marker {
		display: none;
	}
	.box:hover {
		background: var(--bg-input);
	}
	.value {
		font-weight: 400;
	}
	.muted {
		font-size: 0.875rem;
	}
	.content {
		padding-top: 1rem;
	}
	.inset {
		margin: 0.5rem 0 0 0.5rem;
		padding: 0 0 0 1.125rem;
		border-left: 2px solid var(--border);
	}
	@media (prefers-reduced-motion: reduce) {
		.arrow {
			transition: none;
		}
	}
</style>
