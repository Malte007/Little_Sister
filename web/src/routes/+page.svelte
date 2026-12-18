<script lang="ts">
	import { onMount, tick } from 'svelte';
	import { flip } from 'svelte/animate';
	import { fly } from 'svelte/transition';
	import { invalidate } from '$app/navigation';
	import { api, ApiError, type Camera } from '#lib/api.js';
	import CameraCard from '#lib/components/CameraCard.svelte';
	import Icon from '#lib/components/Icon.svelte';
	import LiveTile from '#lib/components/LiveTile.svelte';
	import {
		columnChoices,
		moveTile,
		sections,
		stepTile,
		toDraft,
		toInput,
		type Draft,
		type DraftGroup,
		type TileSize
	} from '#lib/home/layout.js';
	import { i18n, t } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	// Sprache der Installation gilt, solange auf diesem Gerät keine eigene gewählt wurde
	$effect(() => i18n.useDefault(data.info.language));

	const isAdmin = $derived(data.user?.roles.includes('Admin') ?? false);
	const role = $derived(isAdmin ? 'Admin' : 'Viewer');

	// Status kommt live per SignalR; Kameraliste, Anordnung und Live-Zustand gelegentlich neu laden
	onMount(() => {
		const timer = setInterval(() => {
			if (draft) return; // Beim Anordnen nichts unter den Fingern austauschen
			invalidate((url) => ['/api/cameras', '/api/live', '/api/layout'].includes(url.pathname));
		}, 30000);
		return () => clearInterval(timer);
	});

	// Startet go2rtc gerade noch, trotzdem schon Live-Kacheln zeigen (sie verbinden sich selbst neu)
	const liveUsable = $derived(data.live.available || data.live.error === 'starting');

	/** Kachel, wie sie im Raster steht (gespeichert oder gerade bearbeitet). */
	interface Tile {
		camera: Camera;
		group: string | null;
		size: TileSize;
		hidden: boolean;
	}

	// ---- Anordnen (nur Admin): Arbeitskopie, gespeichert wird erst mit „Fertig“ ----
	let draft = $state<Draft | null>(null);
	let saving = $state(false);
	let saveError = $state('');
	let newGroups = 0;

	const byId = $derived(new Map(data.cameras.map((c) => [c.id, c])));
	const groups = $derived<DraftGroup[]>(
		draft?.groups ?? data.layout.groups.map((g) => ({ key: g.id, id: g.id, name: g.name }))
	);
	const columns = $derived(draft?.columns ?? data.layout.columns);
	const tiles = $derived.by<Tile[]>(() => {
		const source = draft?.tiles ?? toDraft(data.layout, data.cameras).tiles;
		return source.flatMap((t) => {
			const camera = byId.get(t.cameraId);
			// Ausgeblendete nur beim Anordnen zeigen (zum Wiedereinblenden)
			return camera && (draft || !t.hidden) ? [{ camera, ...t }] : [];
		});
	});

	// ---- Gruppenfilter: gilt nur auf diesem Gerät ----
	const filterKey = 'ls.homeGroup';
	let filter = $state<string>(readFilter());
	function readFilter(): string {
		try {
			return localStorage.getItem(filterKey) ?? 'all';
		} catch {
			return 'all'; // localStorage gesperrt oder beim Vorrendern nicht da
		}
	}
	function pickFilter(key: string) {
		filter = key;
		try {
			localStorage.setItem(filterKey, key);
		} catch {
			// Auswahl gilt dann nur bis zum Neuladen
		}
	}
	// Gelöschte Gruppe oder Anordnen: wieder alles zeigen
	const activeFilter = $derived(!draft && groups.some((g) => g.key === filter) ? filter : 'all');

	const shown = $derived(
		sections(groups, tiles, { keepEmpty: draft !== null }).filter(
			(s) => activeFilter === 'all' || s.group?.key === activeFilter
		)
	);
	const countText = (count: number) =>
		count === 1 ? t('home.cameraCountOne') : t('home.cameraCount', { count });
	const countOf = (key: string) => tiles.filter((t) => t.group === key).length;

	function startArranging() {
		draft = toDraft(data.layout, data.cameras);
		saveError = '';
	}

	async function finishArranging() {
		if (!draft) return;
		for (const g of draft.groups) if (!g.name.trim()) g.name = t('home.newGroup');
		saving = true;
		saveError = '';
		try {
			await api('/api/layout', { method: 'PUT', body: toInput(draft) });
			await invalidate((url) => ['/api/cameras', '/api/layout'].includes(url.pathname));
			draft = null;
		} catch (e) {
			saveError = e instanceof ApiError ? t('home.saveFailed') : String(e);
		} finally {
			saving = false;
		}
	}

	async function addGroup() {
		if (!draft) return;
		const key = `new-${++newGroups}`;
		draft.groups.push({ key, id: null, name: t('home.newGroup') });
		await tick();
		const input = document.querySelector<HTMLInputElement>(`[data-section="${key}"] input`);
		input?.focus();
		input?.select();
	}

	function moveGroup(index: number, step: -1 | 1) {
		if (!draft) return;
		const target = index + step;
		if (target < 0 || target >= draft.groups.length) return;
		const [group] = draft.groups.splice(index, 1);
		draft.groups.splice(target, 0, group);
	}

	function deleteGroup(key: string) {
		if (!draft) return;
		// Kameras bleiben, landen nur bei „Ohne Gruppe“
		draft.tiles = draft.tiles.map((t) => (t.group === key ? { ...t, group: null } : t));
		draft.groups = draft.groups.filter((g) => g.key !== key);
	}

	function update(cameraId: string, change: (tile: Draft['tiles'][number]) => void) {
		const tile = draft?.tiles.find((t) => t.cameraId === cameraId);
		if (tile) change(tile);
	}

	// ---- Ziehen am Griff: Maus, Finger und Stift (Pointer Events) ----
	let dragging = $state<string | null>(null);

	function startDrag(event: PointerEvent, cameraId: string) {
		if (event.button !== 0) return;
		event.preventDefault();
		// Keine Zeigerbindung an den Griff: Wechselt die Kachel die Gruppe, entsteht der Griff neu.
		// Bewegung und Loslassen hört daher das Fenster (siehe svelte:window).
		dragging = cameraId;
	}

	function drag(event: PointerEvent) {
		if (!dragging || !draft) return;
		// Am Fensterrand weiterrollen, damit auch weit entfernte Gruppen erreichbar sind
		const edge = 70;
		if (event.clientY < edge) window.scrollBy(0, -12);
		else if (event.clientY > window.innerHeight - edge) window.scrollBy(0, 12);

		const under = document.elementFromPoint(event.clientX, event.clientY);
		const cell = under?.closest<HTMLElement>('[data-tile]');
		const section = under?.closest<HTMLElement>('[data-section]');
		const group = (el: HTMLElement | null | undefined) => el?.dataset.group || null;

		if (cell && cell.dataset.tile !== dragging) {
			const box = cell.getBoundingClientRect();
			const row = cell.parentElement!.getBoundingClientRect();
			// Eine Kachel je Zeile (Handy): nach oben/unten, sonst nach links/rechts entscheiden
			const after =
				box.width > row.width * 0.8
					? event.clientY > box.top + box.height / 2
					: event.clientX > box.left + box.width / 2;
			const target = group(cell);
			const mates = draft.tiles.filter((t) => t.group === target && t.cameraId !== dragging);
			const index = mates.findIndex((t) => t.cameraId === cell.dataset.tile);
			const before = after ? (mates[index + 1]?.cameraId ?? null) : cell.dataset.tile!;
			draft.tiles = moveTile(draft.tiles, dragging, target, before);
		} else if (section && !cell) {
			// Leere Fläche einer anderen Gruppe: ans Ende dieser Gruppe
			const target = group(section);
			const current = draft.tiles.find((t) => t.cameraId === dragging)?.group ?? null;
			if (target !== current) draft.tiles = moveTile(draft.tiles, dragging, target, null);
		}
	}

	function endDrag() {
		dragging = null;
	}

	/** Pfeiltasten am Griff verschieben innerhalb der Gruppe. */
	async function keyMove(event: KeyboardEvent, cameraId: string) {
		if (!draft) return;
		const step = { ArrowLeft: -1, ArrowUp: -1, ArrowRight: 1, ArrowDown: 1 }[event.key] as
			-1 | 1 | undefined;
		if (!step) return;
		event.preventDefault();
		draft.tiles = stepTile(draft.tiles, cameraId, step);
		// Beim Umsortieren verliert der Griff den Fokus; zurückholen
		await tick();
		document.querySelector<HTMLElement>(`[data-tile="${cameraId}"] .grip`)?.focus();
	}
</script>

<svelte:window onpointermove={drag} onpointerup={endDrag} onpointercancel={endDrag} />

<section in:fly={{ y: 12, duration: 400 }}>
	<h1>{t('home.greeting', { name: data.user?.userName ?? '' })}</h1>
	<p class="muted">{t('home.signedInAs', { role: t(`roles.${role}`) })}</p>

	{#if data.cameras.length > 0}
		{#if !liveUsable}
			<p class="alert notice">{t(`live.${data.live.error ?? 'go2rtcFailed'}`)}</p>
		{/if}

		<div class="toolbar" class:edit={draft !== null}>
			{#if draft}
				<button class="secondary dashed" onclick={addGroup}>
					<Icon name="plus" size={18} />{t('home.addGroup')}
				</button>
				<div class="segmented" role="group" aria-label={t('home.columns')}>
					<span class="muted small">{t('home.columns')}</span>
					{#each columnChoices as choice (choice)}
						<button
							class:on={columns === choice}
							aria-pressed={columns === choice}
							onclick={() => (draft!.columns = choice)}
						>
							{choice === 0 ? t('home.columnsAuto') : choice}
						</button>
					{/each}
				</div>
				<span class="spacer"></span>
				<button class="secondary" onclick={() => (draft = null)} disabled={saving}>
					{t('common.cancel')}
				</button>
				<button onclick={finishArranging} disabled={saving}>{t('home.done')}</button>
			{:else}
				{#if groups.length > 0}
					<div class="chips" role="group" aria-label={t('home.groupFilter')}>
						<button
							class:on={activeFilter === 'all'}
							aria-pressed={activeFilter === 'all'}
							onclick={() => pickFilter('all')}
						>
							{t('home.all')}
						</button>
						{#each groups as group (group.key)}
							<button
								class:on={activeFilter === group.key}
								aria-pressed={activeFilter === group.key}
								onclick={() => pickFilter(group.key)}
							>
								{group.name} <span class="count">{countOf(group.key)}</span>
							</button>
						{/each}
					</div>
				{/if}
				<span class="spacer"></span>
				{#if isAdmin}
					<button class="secondary arrange" onclick={startArranging}>
						<Icon name="grid" size={18} />{t('home.arrange')}
					</button>
				{/if}
			{/if}
		</div>

		{#if draft}
			<p class="hint">{t('home.arrangeHint')}</p>
		{/if}
		{#if saveError}
			<p class="alert">{saveError}</p>
		{/if}
		{#if shown.length === 0}
			<p class="muted empty-note">{t('home.allHidden')}</p>
		{/if}

		<div class="sections" class:editing={draft !== null}>
			{#each shown as section, index (section.group?.key ?? '')}
				<section
					class="group"
					data-section={section.group?.key ?? ''}
					data-group={section.group?.key ?? ''}
				>
					{#if draft && section.group}
						{@const key = section.group.key}
						<div class="group-head">
							<input
								class="group-name"
								aria-label={t('home.groupName')}
								maxlength="50"
								bind:value={section.group.name}
							/>
							<span class="muted small">{countText(section.tiles.length)}</span>
							<span class="spacer"></span>
							<button
								class="icon secondary"
								title={t('home.groupUp')}
								aria-label={t('home.groupUp')}
								disabled={index === 0}
								onclick={() => moveGroup(index, -1)}
							>
								<Icon name="up" size={18} />
							</button>
							<button
								class="icon secondary"
								title={t('home.groupDown')}
								aria-label={t('home.groupDown')}
								disabled={index >= groups.length - 1}
								onclick={() => moveGroup(index, 1)}
							>
								<Icon name="down" size={18} />
							</button>
							<button
								class="icon danger"
								title={t('home.deleteGroup')}
								aria-label={t('home.deleteGroup')}
								onclick={() => deleteGroup(key)}
							>
								<Icon name="trash" size={18} />
							</button>
						</div>
					{:else if groups.length > 0}
						<div class="group-head">
							<h2>
								{section.group?.name ?? (draft ? t('home.ungrouped') : t('home.moreCameras'))}
							</h2>
							<span class="muted small">{countText(section.tiles.length)}</span>
						</div>
					{/if}

					<div class="grid cols-{columns}" style:--min={liveUsable ? '24rem' : '18rem'}>
						{#each section.tiles as tile (tile.camera.id)}
							<div
								class="cell"
								class:large={tile.size === 'Large'}
								class:hidden={tile.hidden}
								class:dragging={dragging === tile.camera.id}
								data-tile={tile.camera.id}
								data-group={tile.group ?? ''}
								animate:flip={{ duration: 200 }}
							>
								{#if liveUsable}
									<LiveTile camera={tile.camera} />
								{:else}
									<CameraCard camera={tile.camera} />
								{/if}
								{#if draft}
									<div class="arrange-layer">
										<div class="controls">
											<button
												class="grip icon"
												title={t('home.move', { name: tile.camera.name })}
												aria-label={t('home.move', { name: tile.camera.name })}
												onpointerdown={(e) => startDrag(e, tile.camera.id)}
												onkeydown={(e) => keyMove(e, tile.camera.id)}
											>
												<Icon name="grip" />
											</button>
											<button
												class="icon"
												class:on={tile.size === 'Large'}
												aria-pressed={tile.size === 'Large'}
												title={tile.size === 'Large' ? t('home.sizeNormal') : t('home.sizeLarge')}
												aria-label={t('home.sizeLarge')}
												onclick={() =>
													update(
														tile.camera.id,
														(x) => (x.size = x.size === 'Large' ? 'Normal' : 'Large')
													)}
											>
												<Icon name={tile.size === 'Large' ? 'shrink' : 'expand'} />
											</button>
											<button
												class="icon"
												class:on={tile.hidden}
												aria-pressed={tile.hidden}
												title={tile.hidden ? t('home.show') : t('home.hide')}
												aria-label={t('home.hide')}
												onclick={() => update(tile.camera.id, (x) => (x.hidden = !x.hidden))}
											>
												<Icon name={tile.hidden ? 'eyeOff' : 'eye'} />
											</button>
										</div>
										<label class="group-select">
											<span class="sr-only">{t('home.group')}</span>
											<select
												value={tile.group ?? ''}
												onchange={(e) =>
													(draft!.tiles = moveTile(
														draft!.tiles,
														tile.camera.id,
														e.currentTarget.value || null,
														null
													))}
											>
												<option value="">{t('home.ungrouped')}</option>
												{#each groups as group (group.key)}
													<option value={group.key}>{group.name}</option>
												{/each}
											</select>
										</label>
										{#if tile.hidden}
											<span class="badge">{t('home.hidden')}</span>
										{/if}
									</div>
								{/if}
							</div>
						{/each}
						{#if draft && section.tiles.length === 0}
							<p class="drop muted">{t('home.dropHere')}</p>
						{/if}
					</div>
				</section>
			{/each}
		</div>
	{:else}
		<div class="card empty">
			<div class="lens" aria-hidden="true"></div>
			<h2>{t('home.camerasTitle')}</h2>
			<p class="muted">{isAdmin ? t('home.camerasText') : t('home.askAdmin')}</p>
			{#if isAdmin}<a class="button add" href="/cameras/new">{t('home.addCamera')}</a>{/if}
		</div>
	{/if}

	<p class="muted version">{t('home.version', { version: data.info.version })}</p>
</section>

<style>
	h1 {
		font-size: 1.8rem;
	}
	.notice {
		margin-top: 1.5rem;
	}
	.toolbar {
		margin-top: 1.5rem;
		display: flex;
		align-items: center;
		gap: 0.6rem;
		flex-wrap: wrap;
	}
	.spacer {
		flex: 1;
	}
	.small {
		font-size: 0.85rem;
	}
	.chips {
		display: flex;
		gap: 0.4rem;
		flex-wrap: wrap;
	}
	.chips button,
	.segmented button {
		padding: 0.45rem 0.9rem;
		border-radius: 999px;
		font-size: 0.9rem;
		background: var(--bg-raised);
		border-color: var(--border);
		color: var(--text);
	}
	.chips button.on,
	.segmented button.on {
		background: var(--accent);
		border-color: var(--accent);
		color: var(--on-accent);
	}
	.count {
		opacity: 0.65;
		font-weight: 500;
	}
	.segmented {
		display: flex;
		align-items: center;
		gap: 0.3rem;
	}
	.segmented span {
		margin-right: 0.2rem;
	}
	.dashed {
		border-style: dashed;
	}
	.arrange,
	.dashed {
		padding: 0.6rem 1rem;
	}
	.hint {
		margin-top: 1rem;
		padding: 0.65rem 0.9rem;
		border-radius: 10px;
		font-size: 0.9rem;
		color: var(--accent);
		background: color-mix(in srgb, var(--accent) 10%, transparent);
		border: 1px solid color-mix(in srgb, var(--accent) 30%, transparent);
	}
	.empty-note {
		margin-top: 1.5rem;
	}

	/* Container-Abfragen: Spalten richten sich nach der verfügbaren Breite, nicht nach dem Fenster */
	.sections {
		container-type: inline-size;
		margin-top: 1.5rem;
		display: flex;
		flex-direction: column;
		gap: 1.75rem;
	}
	.group-head {
		display: flex;
		align-items: center;
		gap: 0.6rem;
		margin-bottom: 0.75rem;
	}
	h2 {
		margin: 0;
		font-size: 1.05rem;
		font-weight: 600;
	}
	.group-head .small {
		white-space: nowrap;
	}
	.group-name {
		flex: 1;
		min-width: 0;
		max-width: 18rem;
		font-weight: 600;
		padding: 0.45rem 0.7rem;
	}
	button.icon {
		width: 2.75rem;
		height: 2.75rem;
		padding: 0;
		flex: none;
	}
	.grid {
		display: grid;
		gap: 1rem;
		grid-auto-flow: dense;
		grid-template-columns: repeat(auto-fill, minmax(min(100%, var(--min)), 1fr));
	}
	.grid.cols-2 {
		grid-template-columns: repeat(2, minmax(0, 1fr));
	}
	.grid.cols-3 {
		grid-template-columns: repeat(3, minmax(0, 1fr));
	}
	.grid.cols-4 {
		grid-template-columns: repeat(4, minmax(0, 1fr));
	}
	.cell {
		position: relative;
		display: flex;
		flex-direction: column;
		min-width: 0;
	}
	.cell > :global(*:first-child) {
		flex: 1;
	}
	@container (max-width: 64rem) {
		.grid.cols-3,
		.grid.cols-4 {
			grid-template-columns: repeat(2, minmax(0, 1fr));
		}
	}
	@container (max-width: 36rem) {
		.grid.cols-2,
		.grid.cols-3,
		.grid.cols-4 {
			grid-template-columns: minmax(0, 1fr);
		}
	}
	/* Große Kachel: zwei Spalten und zwei Zeilen, daneben stapeln sich normale; nur wenn zwei Spalten da sind */
	@container (min-width: 36rem) {
		.grid:not(.cols-0) .cell.large {
			grid-column: span 2;
			grid-row: span 2;
		}
	}
	@container (min-width: 49rem) {
		.grid.cols-0 .cell.large {
			grid-column: span 2;
			grid-row: span 2;
		}
	}

	/* Anordnen: Bedienschicht über der Kachel */
	.editing .cell {
		outline: 1px dashed var(--border);
		outline-offset: 3px;
		border-radius: 14px;
	}
	.cell.hidden > :global(*:first-child) {
		opacity: 0.4;
	}
	.cell.dragging {
		z-index: 2;
		opacity: 0.7;
		transform: scale(0.97);
	}
	.arrange-layer {
		position: absolute;
		inset: 0;
		border-radius: 14px;
		background: color-mix(in srgb, var(--bg) 55%, transparent);
		display: flex;
		flex-direction: column;
		align-items: center;
		justify-content: center;
		gap: 0.6rem;
		padding: 0.75rem;
	}
	.controls {
		display: flex;
		gap: 0.5rem;
	}
	.arrange-layer button {
		background: var(--bg-raised);
		border-color: var(--border);
		color: var(--text);
	}
	.arrange-layer button.on {
		background: var(--accent);
		border-color: var(--accent);
		color: var(--on-accent);
	}
	.grip {
		cursor: grab;
		touch-action: none;
	}
	.dragging .grip {
		cursor: grabbing;
	}
	.group-select select {
		max-width: 14rem;
		padding: 0.4rem 0.6rem;
		font-size: 0.9rem;
	}
	.badge {
		position: absolute;
		top: 0.6rem;
		left: 0.6rem;
		font-size: 0.75rem;
		font-weight: 600;
		padding: 0.2rem 0.6rem;
		border-radius: 999px;
		background: var(--bg-raised);
		border: 1px solid var(--border);
	}
	.drop {
		grid-column: 1 / -1;
		margin: 0;
		padding: 1.5rem;
		text-align: center;
		border: 1px dashed var(--border);
		border-radius: 14px;
	}
	.sr-only {
		position: absolute;
		width: 1px;
		height: 1px;
		overflow: hidden;
		clip: rect(0 0 0 0);
		white-space: nowrap;
	}

	@media (max-width: 768px) {
		/* Am Handy: Gruppen-Chips waagerecht wischbar statt umbrechen */
		.chips {
			flex-wrap: nowrap;
			overflow-x: auto;
			max-width: 100%;
			scrollbar-width: none;
		}
		.chips button {
			flex: none;
		}
		.toolbar.edit .spacer,
		.group-head .spacer {
			display: none;
		}
		.toolbar.edit > button {
			flex: 1 1 auto;
		}
		.toolbar.edit > .dashed {
			flex-basis: 100%;
		}
		.group-name {
			flex: 1 1 6rem;
		}
		/* Spalten gelten nur für breite Bildschirme; am Handy immer eine */
		.segmented {
			display: none;
		}
	}

	.add {
		margin-top: 1.5rem;
	}
	.empty {
		margin-top: 2rem;
		text-align: center;
		padding: 3.5rem 2rem;
	}
	.empty p {
		max-width: 32rem;
		margin: 0 auto;
	}
	.lens {
		width: 4rem;
		height: 4rem;
		margin: 0 auto 1.25rem;
		border-radius: 50%;
		border: 3px solid var(--accent);
		position: relative;
		animation: pulse 2.8s var(--ease) infinite;
	}
	.lens::after {
		content: '';
		position: absolute;
		inset: 1.2rem;
		border-radius: 50%;
		background: var(--accent);
	}
	@keyframes pulse {
		0%,
		100% {
			box-shadow: 0 0 0 0 color-mix(in srgb, var(--accent) 40%, transparent);
		}
		50% {
			box-shadow: 0 0 0 14px transparent;
		}
	}
	.version {
		margin-top: 2rem;
		font-size: 0.8rem;
	}
</style>
