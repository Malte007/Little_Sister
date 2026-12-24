<script lang="ts">
	// Aufklappbarer Bereich für Seltenes, z. B. „Erweitert“
	import type { Snippet } from 'svelte';
	import { t } from '#lib/i18n/index.svelte.js';

	let {
		title,
		value,
		open = $bindable(false),
		children
	}: { title: string; value?: string; open?: boolean; children: Snippet } = $props();
</script>

<details bind:open>
	<summary>
		<span
			>{title}{#if value}: <span class="value">{value}</span>{/if}</span
		>
		<span class="muted">{open ? t('common.hide') : t('common.show')}</span>
	</summary>
	<div class="content">{@render children()}</div>
</details>

<style>
	summary {
		display: flex;
		justify-content: space-between;
		align-items: center;
		gap: 1rem;
		min-height: 3.25rem;
		padding: 0 0.875rem;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--bg);
		font-weight: 600;
		list-style: none;
		cursor: pointer;
	}
	summary::-webkit-details-marker {
		display: none;
	}
	summary:hover {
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
</style>
