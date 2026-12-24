<script lang="ts">
	// Ruhezeiten eines Benutzers: Wochentage und Uhrzeit, in der keine Mails kommen
	import type { QuietTime } from '#lib/api.js';
	import { i18n, t } from '#lib/i18n/index.svelte.js';

	let {
		times = $bindable(),
		error,
		onchange
	}: { times: QuietTime[]; error?: string; onchange: () => void } = $props();

	const maxCount = 20;

	// Montag bis Sonntag in der gewählten Sprache; der 5.1.2026 ist ein Montag
	const days = $derived(
		[0, 1, 2, 3, 4, 5, 6].map((d) => {
			const name = (weekday: 'short' | 'long') =>
				new Intl.DateTimeFormat(i18n.language, { weekday, timeZone: 'UTC' }).format(
					Date.UTC(2026, 0, 5 + d)
				);
			return { short: name('short'), long: name('long') };
		})
	);

	function update(index: number, change: Partial<QuietTime>) {
		times = times.map((q, i) => (i === index ? { ...q, ...change } : q));
		onchange();
	}

	function toggleDay(index: number, day: number) {
		const old = times[index].days;
		update(index, {
			days: old.includes(day) ? old.filter((d) => d !== day) : [...old, day].sort((a, b) => a - b)
		});
	}

	function remove(index: number) {
		times = times.filter((_, i) => i !== index);
		onchange();
	}

	function add() {
		times = [...times, { days: [0, 1, 2, 3, 4, 5, 6], from: '22:00', to: '06:00' }];
		onchange();
	}

	const note = (q: QuietTime) =>
		q.days.length === 0
			? t('mail.quietNoDays')
			: !q.from || !q.to
				? ''
				: q.from === q.to
					? t('mail.quietAllDay')
					: q.to < q.from
						? t('mail.quietNextDay')
						: '';
</script>

<div>
	<h2>{t('mail.quiet')}</h2>
	<p class="muted small">{times.length ? t('mail.quietHint') : t('mail.quietNone')}</p>
	{#each times as q, i (i)}
		<div class="entry" role="group" aria-label="{t('mail.quiet')} {i + 1}">
			<div class="days">
				{#each days as day, d (d)}
					<button
						type="button"
						class="secondary"
						aria-pressed={q.days.includes(d)}
						aria-label={day.long}
						onclick={() => toggleDay(i, d)}>{day.short}</button
					>
				{/each}
			</div>
			<div class="times">
				<input
					type="time"
					aria-label={t('mail.quietFrom')}
					value={q.from}
					oninput={(e) => update(i, { from: e.currentTarget.value })}
				/>
				<span>{t('mail.quietUntil')}</span>
				<input
					type="time"
					aria-label={t('mail.quietTo')}
					value={q.to}
					oninput={(e) => update(i, { to: e.currentTarget.value })}
				/>
				<span class="muted small">{note(q)}</span>
				<button type="button" class="danger" onclick={() => remove(i)}
					>{t('mail.quietRemove')}</button
				>
			</div>
		</div>
	{/each}
	{#if error}<p class="error" role="alert">{error}</p>{/if}
	{#if times.length < maxCount}
		<button type="button" class="secondary" onclick={add}>{t('mail.quietAdd')}</button>
	{/if}
</div>

<style>
	h2 {
		margin: 0;
		font-size: 1.15rem;
	}
	.small {
		margin: 0;
		font-size: 0.875rem;
	}
	p.small {
		margin: 0.15rem 0 0.75rem;
	}
	.entry {
		display: flex;
		flex-direction: column;
		gap: 0.75rem;
		margin-bottom: 0.75rem;
		padding: 0.875rem;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--bg);
	}
	.days {
		display: grid;
		grid-template-columns: repeat(7, minmax(0, 1fr));
		gap: 0.375rem;
		max-width: 24rem;
	}
	/* Felder heben sich auch im hellen Design vom Kasten ab */
	.days button,
	.times input {
		background: var(--bg-raised);
	}
	.days button {
		height: 2.75rem;
		padding: 0;
		font-size: 0.875rem;
	}
	.days button[aria-pressed='true'],
	.days button[aria-pressed='true']:hover {
		background: var(--accent);
		border-color: var(--accent);
		color: var(--on-accent);
	}
	.times {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 0.625rem;
	}
	.times input {
		flex: 1 1 6.5rem;
		min-width: 0;
		max-width: 9rem;
		padding: 0.7rem 0.75rem;
	}
	.times button {
		margin-left: auto;
	}
</style>
