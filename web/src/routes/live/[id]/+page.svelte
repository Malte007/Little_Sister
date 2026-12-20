<script lang="ts">
	// Einzelansicht einer Kamera: großes Live-Bild, wahlweise in voller Auflösung und mit Ton
	import Icon from '#lib/components/Icon.svelte';
	import LiveVideo from '#lib/components/LiveVideo.svelte';
	import ToggleButton from '#lib/components/ToggleButton.svelte';
	import StatusPill from '#lib/components/StatusPill.svelte';
	import { t } from '#lib/i18n/index.svelte.js';
	import { aiBoxes, hasAiBoxes, setAiBoxesVisible } from '#lib/live/ai-boxes.svelte.js';
	import { statusOf } from '#lib/live/status.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();
	const camera = $derived(data.camera);
	const status = $derived(statusOf(camera));
	const hasSub = $derived(camera.hasSubStream);

	// Mit Substream startet die Einzelansicht in voller Auflösung, umschaltbar bei schwachem Netz
	let hd = $state(true);
	let audio = $state(false);
	const liveUsable = $derived(data.live.available || data.live.error === 'starting');

	// Vollbild per Knopf oder Doppelklick; auf Geräten ohne Vollbild-API wird der Knopf ausgeblendet
	let stage = $state<HTMLDivElement>();
	let fullscreen = $state(false);
	const canFullscreen = typeof document !== 'undefined' && document.fullscreenEnabled;

	// Am Handy ist die Leiste unter dem Bild einklappbar und startet immer eingeklappt
	let toolsOpen = $state(false);

	function toggleFullscreen() {
		if (document.fullscreenElement) document.exitFullscreen();
		else stage?.requestFullscreen();
	}
</script>

<svelte:document onfullscreenchange={() => (fullscreen = document.fullscreenElement === stage)} />

<div class="head">
	<div>
		<a class="back muted" href="/">← {t('nav.overview')}</a>
		<h1>{camera.name}</h1>
	</div>
	<div class="controls">
		<StatusPill state={camera.recordingEnabled ? status.state : 'Idle'} motion={status.motion} />
		{#if !liveUsable}
			{#if camera.canViewRecordings}
				<a class="button secondary" href="/recordings?cameras={camera.id}">{t('nav.recordings')}</a>
			{:else}
				<span title={t('live.noRecordingsAccess')}>
					<button
						type="button"
						class="secondary"
						disabled
						aria-label={`${t('nav.recordings')}: ${t('live.noRecordingsAccess')}`}
					>
						{t('nav.recordings')}
					</button>
				</span>
			{/if}
		{/if}
	</div>
</div>

{#if liveUsable}
	<!-- svelte-ignore a11y_no_static_element_interactions -->
	<div
		class="card stage"
		class:fullscreen
		bind:this={stage}
		ondblclick={canFullscreen ? toggleFullscreen : undefined}
		title={canFullscreen ? t('live.fullscreenHint') : undefined}
	>
		<!-- Steuerleiste über dem Bild; Doppelklick hier soll kein Vollbild auslösen -->
		<!-- svelte-ignore a11y_no_static_element_interactions -->
		<div
			class="toolbar"
			role="toolbar"
			aria-label={t('live.controls')}
			tabindex="-1"
			ondblclick={(e) => e.stopPropagation()}
		>
			<!-- Nur am Handy sichtbar: klappt die übrigen Knöpfe auf und zu -->
			<button
				type="button"
				class="tool more"
				aria-expanded={toolsOpen}
				aria-controls="live-tools"
				onclick={() => (toolsOpen = !toolsOpen)}
			>
				<Icon name="sliders" />{t('live.controls')}
				<span class="chevron" class:up={toolsOpen}><Icon name="chevronDown" size={18} /></span>
			</button>
			<div class="extra" class:open={toolsOpen} id="live-tools">
				<ToggleButton
					pressed={audio}
					icon={audio ? 'soundOn' : 'soundOff'}
					label={audio ? t('live.audioOn') : t('live.audioOff')}
					onclick={() => (audio = !audio)}
				/>
				{#if hasAiBoxes(camera)}
					<ToggleButton
						pressed={aiBoxes.visible}
						icon="boxes"
						label={t('live.boxes')}
						title={t('live.boxesHint')}
						onclick={() => setAiBoxesVisible(!aiBoxes.visible)}
					/>
				{/if}
				{#if hasSub}
					<ToggleButton
						pressed={hd}
						icon="hd"
						label={t('live.hdShort')}
						title={hd ? t('live.hd') : t('live.sd')}
						onclick={() => (hd = !hd)}
					/>
				{/if}
				<span class="divider" aria-hidden="true"></span>
				{#if camera.canViewRecordings}
					<a class="button tool" href="/recordings?cameras={camera.id}">
						<Icon name="clock" />{t('nav.recordings')}
					</a>
				{:else}
					<span class="tool-wrap" title={t('live.noRecordingsAccess')}>
						<button
							type="button"
							class="button tool"
							disabled
							aria-label={`${t('nav.recordings')}: ${t('live.noRecordingsAccess')}`}
						>
							<Icon name="clock" />{t('nav.recordings')}
						</button>
					</span>
				{/if}
			</div>
			{#if canFullscreen}
				<button
					type="button"
					class="tool square"
					aria-label={fullscreen ? t('live.exitFullscreen') : t('live.fullscreen')}
					title={fullscreen ? t('live.exitFullscreen') : t('live.fullscreen')}
					onclick={toggleFullscreen}
				>
					<Icon name={fullscreen ? 'fullscreenExit' : 'fullscreen'} />
				</button>
			{/if}
		</div>
		<!-- Neu aufbauen, wenn die Auflösung wechselt -->
		{#key hd}
			<LiveVideo
				cameraId={camera.id}
				hd={hasSub && hd}
				{audio}
				rotation={camera.rotation}
				ai={hasAiBoxes(camera)}
				focused
			/>
		{/key}
	</div>
{:else}
	<p class="alert">{t(`live.${data.live.error ?? 'go2rtcFailed'}`)}</p>
{/if}

<style>
	.head {
		display: flex;
		justify-content: space-between;
		align-items: flex-end;
		gap: 1rem;
		flex-wrap: wrap;
		margin-bottom: 1.25rem;
	}
	.back {
		font-size: 0.875rem;
		text-decoration: none;
	}
	h1 {
		margin-top: 0.25rem;
	}
	.controls {
		display: flex;
		align-items: center;
		gap: 0.75rem;
		flex-wrap: wrap;
	}
	/* Leiste schwebt unten mittig über dem Bild, mit dunklem Glas dahinter */
	.toolbar {
		position: absolute;
		left: 50%;
		bottom: 1rem;
		translate: -50%;
		z-index: 3;
		display: flex;
		align-items: center;
		gap: 0.5rem;
		max-width: calc(100% - 1.5rem);
		padding: 0.5rem;
		overflow-x: auto;
		scrollbar-width: none;
		background: rgb(14 16 21 / 0.78);
		border: 1px solid rgb(255 255 255 / 0.12);
		border-radius: 16px;
		backdrop-filter: blur(10px);
		/* Auf dem Videobild immer helle Schrift, auch im hellen Farbschema */
		--text: #e8eaf0;
		--border: rgb(255 255 255 / 0.18);
		--bg-input: rgb(255 255 255 / 0.1);
	}
	.toolbar :global(button),
	.toolbar .button {
		flex: none;
		white-space: nowrap;
	}
	.tool {
		min-height: 2.75rem;
		padding: 0 0.9rem;
		background: rgb(255 255 255 / 0.06);
		color: var(--text);
		border-color: transparent;
	}
	.tool:hover:not(:disabled) {
		background: var(--bg-input);
	}
	.tool.square {
		width: 2.75rem;
		padding: 0;
	}
	.tool-wrap {
		display: inline-flex;
		flex: none;
	}
	/* Am Handy unter dem Bild statt darüber, damit nichts vom Bild verdeckt wird */
	@media (max-width: 640px) {
		.stage:not(.fullscreen) {
			display: flex;
			flex-direction: column;
		}
		.stage:not(.fullscreen) .divider {
			display: none;
		}
		.stage:not(.fullscreen) .more {
			display: inline-flex;
			flex: 1;
			justify-content: flex-start;
		}
		.stage:not(.fullscreen) .extra {
			display: none;
			order: 3;
			flex-basis: 100%;
			flex-wrap: wrap;
			gap: 0.5rem;
		}
		.stage:not(.fullscreen) .extra.open {
			display: flex;
		}
		.stage:not(.fullscreen) .toolbar {
			order: 2;
			position: static;
			translate: none;
			max-width: none;
			flex-wrap: wrap;
			justify-content: center;
			border: 0;
			border-radius: 0;
			background: var(--bg-raised);
			backdrop-filter: none;
			--text: revert;
			--border: revert;
			--bg-input: revert;
		}
	}
	/* Auf großen Bildschirmen stehen alle Knöpfe in einer Reihe, der Klapp-Knopf fehlt */
	.extra {
		display: contents;
	}
	.more {
		display: none;
	}
	.chevron {
		display: inline-flex;
		transition: rotate 0.2s var(--ease);
	}
	.chevron.up {
		rotate: 180deg;
	}
	.divider {
		flex: none;
		width: 1px;
		height: 1.75rem;
		background: var(--border);
	}
	/* So groß wie möglich: volle Fensterbreite, aber nie höher als der Platz unter der Kopfzeile */
	.stage {
		position: relative;
		left: 50%;
		translate: -50%;
		width: min(calc(100vw - 3rem), calc((100dvh - 13rem) * 16 / 9));
		min-width: min(100%, 20rem);
		padding: 0;
		overflow: hidden;
	}
	.stage.fullscreen {
		left: 0;
		translate: none;
		width: 100vw;
		height: 100vh;
		display: grid;
		place-items: center;
		border: 0;
		border-radius: 0;
		background: #000;
	}
	/* Im Vollbild füllt das Bild den Bildschirm, ohne verzerrt zu werden */
	.stage.fullscreen :global(.live) {
		width: min(100vw, calc(100vh * 16 / 9));
	}
</style>
