<script lang="ts">
	// Warnzeichen der Admins: Anzahl der Störungen, ein Klick zeigt die Liste; ohne Störung unsichtbar
	import type { Fault } from '#lib/api.js';
	import { i18n, t } from '#lib/i18n/index.svelte.js';
	import { currentFaults } from '#lib/live/status.svelte.js';
	import Icon from './Icon.svelte';

	const faults = $derived(currentFaults());
	let open = $state(false);
	let root = $state<HTMLElement>();

	const targets: Record<Exclude<Fault['kind'], 'CameraOffline'>, string> = {
		RecordingsUnavailable: '/cameras?tab=storage',
		StorageFull: '/cameras?tab=storage',
		AiFailed: '/settings/ai'
	};
	const href = (fault: Fault) =>
		fault.kind === 'CameraOffline' ? `/cameras/${fault.cameraId}` : targets[fault.kind];

	/** „heute, 21:40“, „gestern, 21:40“ oder „22.12., 21:40“ */
	function since(utc: string): string {
		const date = new Date(utc);
		const today = new Date();
		const day = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
		const days = Math.round((day(today) - day(date)) / 86400000);
		const name =
			days < 2
				? new Intl.RelativeTimeFormat(i18n.language, { numeric: 'auto' }).format(-days, 'day')
				: date.toLocaleDateString(i18n.language, { day: 'numeric', month: 'numeric' });
		const time = date.toLocaleTimeString(i18n.language, { hour: '2-digit', minute: '2-digit' });
		return t('faults.since', { time: `${name}, ${time}` });
	}

	function closeOutside(event: Event) {
		if (event instanceof KeyboardEvent) {
			if (event.key === 'Escape') open = false;
		} else if (open && !root?.contains(event.target as Node)) open = false;
	}
</script>

<svelte:window onclick={closeOutside} onkeydown={closeOutside} />

{#if faults.length > 0}
	<div class="faults" bind:this={root}>
		<button
			type="button"
			class="sign"
			aria-label={t('faults.button', { count: faults.length })}
			aria-expanded={open}
			onclick={() => (open = !open)}
		>
			<Icon name="warning" />{faults.length}
		</button>
		{#if open}
			<div class="list">
				<h2>{t('faults.title')}</h2>
				{#each faults as fault (`${fault.kind}${fault.cameraId ?? ''}`)}
					<a href={href(fault)} onclick={() => (open = false)}>
						<span class="dot" class:ai={fault.kind === 'AiFailed'}></span>
						<span class="text">
							{t(`faults.${fault.kind}`, { camera: fault.camera ?? '' })}
							<span class="muted">{since(fault.sinceUtc)}</span>
						</span>
						<span class="muted" aria-hidden="true">›</span>
					</a>
				{/each}
			</div>
		{/if}
	</div>
{/if}

<style>
	.faults {
		position: relative;
		margin-left: auto;
	}
	.sign,
	.sign:hover:not(:disabled) {
		min-height: 2.5rem;
		gap: 0.45rem;
		padding: 0.45rem 0.8rem;
		border-color: color-mix(in srgb, var(--motion) 45%, transparent);
		background: color-mix(in srgb, var(--motion) 20%, transparent);
		color: var(--motion);
	}
	.list {
		position: absolute;
		top: calc(100% + 0.5rem);
		right: 0;
		z-index: 20;
		width: 25rem;
		max-height: calc(100dvh - 6rem);
		overflow-y: auto;
		padding: 1.1rem 1.1rem 0.4rem;
		background: var(--bg-raised);
		border: 1px solid var(--border);
		border-radius: 14px;
		box-shadow: 0 16px 48px rgb(0 0 0 / 0.35);
	}
	h2 {
		margin: 0 0 0.25rem;
		font-size: 1.1rem;
	}
	a {
		display: flex;
		align-items: center;
		gap: 0.75rem;
		min-height: 3.5rem;
		padding: 0.6rem 0;
		color: var(--text);
		text-decoration: none;
	}
	a + a {
		border-top: 1px solid var(--border);
	}
	.dot {
		flex: none;
		width: 0.6rem;
		height: 0.6rem;
		border-radius: 50%;
		background: var(--danger);
	}
	.dot.ai {
		background: var(--motion);
	}
	.text {
		flex: 1;
		min-width: 0;
		overflow-wrap: anywhere;
	}
	.text .muted {
		display: block;
		font-size: 0.875rem;
	}
	/* Handy: Liste über die ganze Breite unter der Kopfzeile */
	@media (max-width: 768px) {
		.faults {
			position: static;
			margin-right: 0.5rem;
		}
		.list {
			top: calc(100% + 0.5rem);
			left: 1rem;
			right: 1rem;
			width: auto;
		}
	}
</style>
