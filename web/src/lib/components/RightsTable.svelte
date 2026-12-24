<script lang="ts" module>
	/** Rechte an einer Kamera bzw. eines Benutzers; Aufnahmen gibt es nur zusammen mit Live */
	export interface Rights {
		live: boolean;
		recordings: boolean;
	}
	export type RightsMap = Record<string, Rights>;

	export const fullRights: Rights = { live: true, recordings: true };
</script>

<script lang="ts">
	// Schalter „Live“ und „Aufnahmen“ je Zeile; fehlende Einträge bedeuten: alles freigegeben
	import { t } from '#lib/i18n/index.svelte.js';

	let {
		rows,
		rights = $bindable(),
		label,
		allLabel
	}: {
		rows: { id: string; name: string }[];
		rights: RightsMap;
		/** Überschrift der ersten Spalte */
		label: string;
		/** Beschriftung der Sammelzeile; ohne Angabe entfällt sie */
		allLabel?: string;
	} = $props();

	const of = (id: string) => rights[id] ?? fullRights;
	const all = $derived({
		live: rows.every((r) => of(r.id).live),
		recordings: rows.every((r) => of(r.id).recordings)
	});

	/** Live aus sperrt auch die Aufnahmen; Live an gibt beides frei */
	function set(ids: string[], change: Partial<Rights>) {
		const next = { ...rights };
		for (const id of ids)
			next[id] =
				change.live === undefined
					? { live: of(id).live, recordings: of(id).live && change.recordings === true }
					: { live: change.live, recordings: change.live };
		rights = next;
	}
</script>

{#snippet line(name: string, ids: string[], value: Rights, strong: boolean)}
	<div class="line">
		<span class:strong>{name}</span>
		<input
			type="checkbox"
			aria-label="{name}: {t('rights.live')}"
			checked={value.live}
			onchange={(e) => set(ids, { live: e.currentTarget.checked })}
		/>
		<input
			type="checkbox"
			aria-label="{name}: {t('rights.recordings')}"
			checked={value.recordings}
			disabled={!ids.some((id) => of(id).live)}
			onchange={(e) => set(ids, { recordings: e.currentTarget.checked })}
		/>
	</div>
{/snippet}

<div class="line head muted" aria-hidden="true">
	<span>{label}</span><span>{t('rights.live')}</span><span>{t('rights.recordings')}</span>
</div>
{#if allLabel && rows.length > 1}
	{@render line(
		allLabel,
		rows.map((r) => r.id),
		all,
		true
	)}
{/if}
{#each rows as row (row.id)}
	{@render line(row.name, [row.id], of(row.id), false)}
{/each}

<style>
	.line {
		display: grid;
		grid-template-columns: minmax(0, 1fr) 4.5rem 6rem;
		align-items: center;
		min-height: 3.1rem;
		border-top: 1px solid var(--border);
	}
	.line > :not(:first-child) {
		justify-self: center;
	}
	.line > :first-child {
		overflow-wrap: anywhere;
	}
	.head {
		min-height: 2rem;
		border-top: 0;
		font-size: 0.85rem;
	}
	.strong {
		font-weight: 600;
	}
</style>
