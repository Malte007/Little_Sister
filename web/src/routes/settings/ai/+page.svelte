<script lang="ts">
	// Seite „KI-Erkennung“: einschalten, Modell wählen bzw. laden, testen, Hardware anzeigen (Pflichtenheft F01–F03, F16, F17, F20)
	import { onMount, untrack } from 'svelte';
	import { slide } from 'svelte/transition';
	import { invalidateAll } from '$app/navigation';
	import {
		api,
		ApiError,
		toApiError,
		type AiModel,
		type AiOverview,
		type AiTestResult
	} from '#lib/api.js';
	import AiBoxOverlay from '#lib/components/AiBoxOverlay.svelte';
	import { formatBytes } from '#lib/format.js';
	import { i18n, t, tError } from '#lib/i18n/index.svelte.js';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	// Lokale Kopien, damit Abfragen im Hintergrund die Seite ohne Neuladen aktualisieren
	let overview = $state<AiOverview>(untrack(() => structuredClone(data.overview)));
	let models = $state<AiModel[]>(untrack(() => structuredClone(data.models)));
	$effect(() => {
		overview = structuredClone(data.overview);
		models = structuredClone(data.models);
	});

	let error = $state<string>();
	let busy = $state(false);

	const installed = $derived(models.filter((m) => m.state === 'Installed'));
	const selected = $derived(overview.settings.modelId);
	const downloading = $derived(models.some((m) => m.download && !m.download.done));
	const external = $derived(overview.settings.engine === 'External');
	// Einschalten geht mit gewähltem Modell bzw. eingetragenem KI-Server
	const canEnable = $derived(
		external ? !!(overview.settings.externalUrl && overview.settings.externalModel) : !!selected
	);

	// KI-Server (unter „Erweitert“): Eingaben erst mit „Übernehmen“ speichern
	let externalUrl = $state(untrack(() => data.overview.settings.externalUrl ?? ''));
	let externalModel = $state(untrack(() => data.overview.settings.externalModel ?? ''));
	// Auswahl „Wo rechnet die KI?“ nur in der Oberfläche: KI-Server wird erst mit „Übernehmen“ gespeichert,
	// sonst lehnt der Server das Umschalten bei eingeschalteter KI ohne Adresse ab
	let engineChoice = $state(untrack(() => data.overview.settings.engine));
	let externalError = $state<string>();

	// Status alle 3 s auffrischen (Laden des Modells, Zeit je Bild); Modelle nur während eines Downloads
	onMount(() => {
		const timer = setInterval(async () => {
			try {
				overview = await api<AiOverview>('/api/ai');
				if (downloading) models = await api<AiModel[]>('/api/ai/models');
			} catch {
				// Nächster Versuch beim nächsten Takt
			}
		}, 3000);
		return () => clearInterval(timer);
	});

	/** Speichert die KI-Einstellungen; Fehler stehen oben bzw. bei <paramref name="local"/> im Formular. */
	async function saveSettings(change: Partial<AiOverview['settings']>, local = false) {
		busy = true;
		error = undefined;
		externalError = undefined;
		try {
			overview.settings = await api('/api/ai/settings', {
				method: 'PUT',
				body: { ...overview.settings, ...change }
			});
			overview = await api<AiOverview>('/api/ai');
		} catch (e) {
			const message =
				e instanceof ApiError
					? tError(
							e.field('modelId') ??
								e.field('device') ??
								e.field('externalUrl') ??
								e.field('externalModel') ??
								e.code
						)
					: t('errors.network');
			if (local) externalError = message;
			else error = message;
		} finally {
			busy = false;
		}
	}

	async function download(model: AiModel) {
		error = undefined;
		try {
			await api(`/api/ai/models/${model.id}/download`, { method: 'POST' });
			models = await api<AiModel[]>('/api/ai/models');
		} catch (e) {
			error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		}
	}

	async function remove(model: AiModel) {
		if (!confirm(t('ai.deleteConfirm', { name: model.name }))) return;
		try {
			await api(`/api/ai/models/${model.id}`, { method: 'DELETE' });
			await invalidateAll();
		} catch (e) {
			error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		}
	}

	// Testknopf (F16): aktuelles Bild einer Kamera prüfen
	let testCamera = $state(untrack(() => data.cameras[0]?.id ?? ''));
	let testing = $state(false);
	let testResult = $state<AiTestResult>();
	let testError = $state<string>();
	let testAspect = $state(16 / 9);

	async function runTest() {
		if (!testCamera) return;
		testing = true;
		testError = undefined;
		try {
			testResult = await api<AiTestResult>(`/api/ai/test/${testCamera}`, { method: 'POST' });
		} catch (e) {
			testResult = undefined;
			testError = e instanceof ApiError ? tError(e.code) : t('errors.network');
		} finally {
			testing = false;
		}
	}

	function objectName(label: string): string {
		const key = `objects.${label}`;
		const name = t(key);
		return name === key ? label : name;
	}

	// Eigenes Modell hochladen (unter „Erweitert“)
	let fileInput = $state<HTMLInputElement>();
	let uploadName = $state('');
	let uploadLabels = $state('');
	let uploading = $state(false);
	let uploadError = $state<string>();

	async function upload() {
		const file = fileInput?.files?.[0];
		if (!file) return;
		uploading = true;
		uploadError = undefined;
		const form = new FormData();
		form.append('file', file);
		if (uploadName.trim()) form.append('name', uploadName.trim());
		if (uploadLabels.trim()) form.append('labels', uploadLabels.trim());
		try {
			const response = await fetch('/api/ai/models/upload', {
				method: 'POST',
				body: form,
				credentials: 'same-origin'
			});
			if (!response.ok) throw await toApiError(response);
			uploadName = '';
			uploadLabels = '';
			fileInput!.value = '';
			await invalidateAll();
		} catch (e) {
			uploadError =
				e instanceof ApiError
					? tError(e.field('file') ?? e.field('labels') ?? e.code)
					: t('errors.network');
		} finally {
			uploading = false;
		}
	}

	/** Statuszeile in Klartext, z. B. „Bereit – läuft auf Intel-Grafik, ca. 20 ms je Bild“. */
	const statusText = $derived.by(() => {
		const s = overview.status;
		if (s.state === 'Ready' && s.device === 'External')
			return (
				t('ai.statusReadyExternal', { name: s.deviceName ?? '' }) +
				(s.averageMs ? t('ai.statusMs', { ms: Math.round(s.averageMs) }) : '')
			);
		if (s.state === 'Ready')
			return (
				t('ai.statusReady', {
					device: s.device === 'GPU' ? t('ai.deviceGpu') : t('ai.deviceCpu'),
					name: s.deviceName ?? ''
				}) + (s.averageMs ? t('ai.statusMs', { ms: Math.round(s.averageMs) }) : '')
			);
		if (s.state === 'Loading') return t('ai.statusLoading');
		if (s.state === 'Off') return t('ai.statusOff');
		return t('ai.statusUnavailable', { reason: tError(s.reason ?? undefined) });
	});

	/** Gruppe für die Zwischenüberschrift: Modellreihe im Katalog, sonst eigene Modelle */
	function group(model: AiModel): string {
		return model.size ? (model.family ?? 'own') : 'own';
	}

	function sizeLabel(model: AiModel): string {
		return model.size ? t(`ai.size.${model.size}`) : t('ai.ownModel');
	}

	function progress(model: AiModel): string {
		const d = model.download!;
		const received = formatBytes(d.received, i18n.language);
		return d.total
			? t('ai.downloading', { percent: Math.floor((d.received / d.total) * 100), received })
			: t('ai.downloadingUnknown', { received });
	}
</script>

<div class="page">
	<h1>{t('ai.title')}</h1>
	<p class="muted">{t('ai.subtitle')}</p>

	{#if error}<div class="alert" role="alert">{error}</div>{/if}

	<section class="card">
		<label class="switch">
			<input
				type="checkbox"
				checked={overview.settings.enabled}
				disabled={busy || (!overview.settings.enabled && !canEnable)}
				onchange={(e) => saveSettings({ enabled: e.currentTarget.checked })}
			/>
			<span>
				<strong>{t('ai.enable')}</strong>
				<span class="muted small">
					{canEnable
						? t('ai.enableHint')
						: external
							? t('ai.enableNeedsServer')
							: t('ai.enableNeedsModel')}
				</span>
			</span>
		</label>
		<p class="status {overview.status.state.toLowerCase()}">
			<span class="dot"></span>{statusText}
		</p>
		{#if overview.status.fallbackReason}
			<p class="muted small">
				{t('ai.fallback', { reason: tError(overview.status.fallbackReason) })}
			</p>
		{/if}
		{#if !overview.runtimeAvailable}
			<p class="error small">{t('ai.runtimeMissing')}</p>
		{/if}
	</section>

	<section class="card">
		<h2>{t('ai.modelTitle')}</h2>
		<p class="muted small">{t('ai.modelHint')}</p>
		{#if external}<p class="warning small">{t('ai.externalModelHint')}</p>{/if}
		<ul class="models">
			{#each models as model, i (model.id)}
				{@const state = model.state === 'Unknown' ? 'Offline' : model.state}
				{#if i === 0 || group(models[i - 1]) !== group(model)}
					<li class="group">
						<strong>{t(`ai.group.${group(model)}`)}</strong>
						<span class="muted small">{t(`ai.groupHint.${group(model)}`)}</span>
					</li>
				{/if}
				<li class="model {state.toLowerCase()}" class:chosen={model.id === selected}>
					<label class="choose">
						<input
							type="radio"
							name="model"
							value={model.id}
							checked={model.id === selected}
							disabled={state !== 'Installed' || busy}
							onchange={() => saveSettings({ modelId: model.id })}
						/>
						<span>
							<strong>{sizeLabel(model)}</strong>
							<span class="muted small">
								{model.name}{model.approxMegabytes
									? ` · ${t('ai.approxSize', { size: model.approxMegabytes })}`
									: ''}
								{#if model.recommended}<span class="badge">{t('ai.recommended')}</span>{/if}
							</span>
						</span>
					</label>
					<span class="state">
						<!-- Symbol und Text zusätzlich zur Farbe, damit es auch bei Farbschwäche eindeutig ist -->
						{#if state === 'Installed'}✓ {t('ai.stateInstalled')}
						{:else if state === 'Available'}⬇ {t('ai.stateAvailable')}
						{:else}⊘ {t('ai.stateOffline')}{/if}
					</span>
					<span class="actions">
						{#if model.download && !model.download.done}
							<span class="small">{progress(model)}</span>
						{:else if state === 'Available'}
							<button onclick={() => download(model)}>{t('ai.download')}</button>
						{:else if state === 'Installed'}
							<button class="secondary" onclick={() => remove(model)}>{t('common.delete')}</button>
						{/if}
					</span>
					{#if model.download?.error}
						<p class="error small full">{tError(model.download.error)}</p>
					{/if}
				</li>
			{/each}
		</ul>
		{#if models.some((m) => m.state === 'Offline' || m.state === 'Unknown')}
			<p class="muted small">{t('ai.offlineHint')}</p>
		{/if}
		{#if installed.length === 0}
			<p class="muted small">{t('ai.noModel')}</p>
		{/if}
	</section>

	<section class="card">
		<h2>{t('ai.testTitle')}</h2>
		<p class="muted small">{t('ai.testHint')}</p>
		{#if data.cameras.length === 0}
			<p class="muted small">{t('ai.testNoCameras')}</p>
		{:else}
			<div class="test-row">
				<select bind:value={testCamera} aria-label={t('playback.camera')}>
					{#each data.cameras as camera (camera.id)}
						<option value={camera.id}>{camera.name}</option>
					{/each}
				</select>
				<button
					onclick={runTest}
					disabled={testing || overview.status.state !== 'Ready'}
					title={overview.status.state !== 'Ready' ? t('ai.testNotReady') : undefined}
				>
					{testing ? t('ai.testRunning') : t('ai.testButton')}
				</button>
			</div>
			{#if overview.status.state !== 'Ready'}
				<p class="muted small">{t('ai.testNotReady')}</p>
			{/if}
			{#if testError}<p class="error small">{testError}</p>{/if}
			{#if testResult}
				<figure class="test-image">
					<img
						src={testResult.image}
						alt={t('ai.testImageAlt')}
						onload={(e) => {
							const img = e.currentTarget as HTMLImageElement;
							if (img.naturalWidth && img.naturalHeight)
								testAspect = img.naturalWidth / img.naturalHeight;
						}}
					/>
					<AiBoxOverlay boxes={testResult.boxes} aspect={testAspect} />
				</figure>
				<p class="small">
					{testResult.boxes.length === 0
						? t('ai.testNothing')
						: t('ai.testFound', {
								objects: testResult.boxes
									.map((b) => `${objectName(b.label)} ${Math.round(b.confidence * 100)} %`)
									.join(', ')
							})}
					<span class="muted"
						>· {t('ai.testTime', { ms: Math.round(testResult.milliseconds) })}</span
					>
				</p>
			{/if}
		{/if}
	</section>

	<section class="card">
		<h2>{t('ai.hardwareTitle')}</h2>
		{#if overview.devices.length === 0}
			<p class="muted small">{t('ai.noDevices')}</p>
		{:else}
			<ul class="devices">
				{#each overview.devices as device (device.id)}
					<li>
						<strong>{device.id === 'GPU' ? t('ai.deviceGpu') : t('ai.deviceCpu')}</strong>
						<span class="muted">{device.name}</span>
						{#if overview.status.state === 'Ready' && overview.status.device === device.id}
							<span class="badge">{t('ai.inUse')}</span>
						{/if}
					</li>
				{/each}
			</ul>
		{/if}
		{#if overview.gpu.node && !overview.gpu.accessible}
			<!-- Ohne Terminal: die Gruppennummer für --group-add direkt nennen -->
			<p class="warning small">
				{overview.gpu.groupId !== null
					? t('ai.gpuNoAccess', { node: overview.gpu.node, group: overview.gpu.groupId })
					: t('ai.gpuNoAccessUnknown', { node: overview.gpu.node })}
			</p>
		{:else if !overview.gpu.node && !overview.devices.some((d) => d.id === 'GPU')}
			<p class="muted small">{t('ai.gpuMissing')}</p>
		{/if}

		<details>
			<summary>{t('ai.advanced')}</summary>
			<div class="advanced" transition:slide={{ duration: 200 }}>
				<div class="field">
					<label for="device">{t('ai.deviceChoice')}</label>
					<select
						id="device"
						value={overview.settings.device}
						disabled={busy}
						onchange={(e) => saveSettings({ device: e.currentTarget.value })}
					>
						<option value="Auto">{t('ai.deviceAuto')}</option>
						<option value="GPU">{t('ai.deviceGpu')}</option>
						<option value="CPU">{t('ai.deviceCpu')}</option>
					</select>
				</div>

				<h3>{t('ai.engineTitle')}</h3>
				<p class="muted small">{t('ai.engineHint')}</p>
				<div class="engines">
					<label class="choose">
						<input
							type="radio"
							name="engine"
							checked={engineChoice === 'Builtin'}
							disabled={busy}
							onchange={() => {
								engineChoice = 'Builtin';
								if (external) saveSettings({ engine: 'Builtin' });
							}}
						/>
						<span>{t('ai.engineBuiltin')}</span>
					</label>
					<label class="choose">
						<input
							type="radio"
							name="engine"
							checked={engineChoice === 'External'}
							disabled={busy}
							onchange={() => (engineChoice = 'External')}
						/>
						<span>{t('ai.engineExternal')}</span>
					</label>
				</div>
				{#if engineChoice === 'External'}
					<form
						class="external"
						onsubmit={(e) => {
							e.preventDefault();
							saveSettings(
								{
									engine: 'External',
									externalUrl: externalUrl.trim() || null,
									externalModel: externalModel.trim() || null
								},
								true
							);
						}}
					>
						<div class="field">
							<label for="external-url">{t('ai.externalUrl')}</label>
							<input
								id="external-url"
								type="url"
								bind:value={externalUrl}
								placeholder={t('ai.externalUrlPlaceholder')}
								maxlength="500"
								required
							/>
						</div>
						<div class="field">
							<label for="external-model">{t('ai.externalModel')}</label>
							<input
								id="external-model"
								bind:value={externalModel}
								placeholder={t('ai.externalModelPlaceholder')}
								maxlength="200"
								spellcheck="false"
								required
							/>
						</div>
						{#if externalError}<p class="error small">{externalError}</p>{/if}
						<button type="submit" disabled={busy}>{t('ai.externalSave')}</button>
					</form>
				{/if}

				<h3>{t('ai.uploadTitle')}</h3>
				<p class="muted small">{t('ai.uploadHint')}</p>
				<div class="field">
					<label for="upload-file">{t('ai.uploadFile')}</label>
					<input id="upload-file" bind:this={fileInput} type="file" accept=".onnx" />
				</div>
				<div class="field">
					<label for="upload-name">{t('ai.uploadName')}</label>
					<input id="upload-name" bind:value={uploadName} maxlength="100" />
				</div>
				<div class="field">
					<label for="upload-labels">{t('ai.uploadLabels')}</label>
					<textarea id="upload-labels" bind:value={uploadLabels} rows="3" spellcheck="false"
					></textarea>
					<p class="muted small">{t('ai.uploadLabelsHint')}</p>
				</div>
				{#if uploadError}<p class="error small">{uploadError}</p>{/if}
				<button onclick={upload} disabled={uploading}>
					{uploading ? t('ai.uploading') : t('ai.upload')}
				</button>
				<p class="muted small license">{t('ai.licenseHint')}</p>
			</div>
		</details>
	</section>
</div>

<style>
	.page {
		max-width: 48rem;
	}
	.card {
		padding: 1.5rem;
		margin: 1rem 0 1.5rem;
	}
	.card h2 {
		margin-top: 0;
		font-size: 1.1rem;
	}
	h3 {
		font-size: 1rem;
		margin: 1.5rem 0 0.25rem;
	}
	.small {
		font-size: 0.8rem;
	}
	.switch,
	.choose {
		display: flex;
		gap: 0.75rem;
		align-items: flex-start;
		font-weight: 400;
		cursor: pointer;
	}
	.switch input,
	.choose input {
		margin-top: 0.25rem;
	}
	.switch > span,
	.choose > span {
		display: flex;
		flex-direction: column;
	}
	.status {
		display: flex;
		align-items: center;
		gap: 0.5rem;
		margin: 1rem 0 0;
		font-weight: 600;
		color: var(--text-muted);
	}
	.status .dot {
		width: 0.55rem;
		height: 0.55rem;
		border-radius: 50%;
		background: currentColor;
		flex: none;
	}
	.status.ready {
		color: var(--success);
	}
	.status.loading {
		color: var(--accent);
	}
	.status.unavailable {
		color: var(--danger);
	}
	.models,
	.devices {
		list-style: none;
		padding: 0;
		margin: 1rem 0 0;
		display: grid;
		gap: 0.5rem;
	}
	.test-row {
		display: flex;
		flex-wrap: wrap;
		gap: 0.75rem;
		align-items: center;
		margin-top: 0.75rem;
	}
	.test-image {
		position: relative;
		margin: 1rem 0 0.5rem;
		max-width: 48rem;
		background: #000;
		border-radius: 10px;
		overflow: hidden;
	}
	.test-image img {
		display: block;
		width: 100%;
		height: auto;
	}
	.group {
		display: flex;
		flex-direction: column;
		margin-top: 0.75rem;
	}
	.group:first-child {
		margin-top: 0;
	}
	.model {
		display: grid;
		grid-template-columns: minmax(0, 1fr) auto auto;
		gap: 0.75rem;
		align-items: center;
		padding: 0.75rem 1rem;
		border: 1px solid var(--border);
		border-radius: 10px;
	}
	.model.chosen {
		border-color: var(--accent);
	}
	/* Zustand mit farblicher Hinterlegung: grün installiert, blau herunterladbar, rot offline */
	.state {
		font-size: 0.8rem;
		font-weight: 600;
		padding: 0.2rem 0.65rem;
		border-radius: 999px;
		white-space: nowrap;
	}
	.installed .state {
		color: var(--success);
		background: color-mix(in srgb, var(--success) 16%, transparent);
	}
	.available .state {
		color: var(--accent);
		background: color-mix(in srgb, var(--accent) 16%, transparent);
	}
	.offline .state {
		color: var(--danger);
		background: color-mix(in srgb, var(--danger) 16%, transparent);
	}
	.actions button {
		padding: 0.4rem 0.9rem;
	}
	.full {
		grid-column: 1 / -1;
		margin: 0;
	}
	.badge {
		display: inline-block;
		margin-left: 0.4rem;
		font-size: 0.7rem;
		font-weight: 600;
		padding: 0.05rem 0.45rem;
		border-radius: 999px;
		color: var(--accent);
		background: color-mix(in srgb, var(--accent) 14%, transparent);
	}
	.warning {
		padding: 0.6rem 0.9rem;
		border-radius: 10px;
		color: var(--motion);
		background: color-mix(in srgb, var(--motion) 12%, transparent);
	}
	.devices li {
		display: flex;
		gap: 0.75rem;
		align-items: baseline;
		flex-wrap: wrap;
	}
	details {
		margin-top: 1.25rem;
	}
	.engines {
		display: grid;
		gap: 0.5rem;
		margin-top: 0.75rem;
	}
	.external {
		margin-top: 0.5rem;
	}
	summary {
		cursor: pointer;
		font-weight: 600;
	}
	.field {
		margin: 1rem 0;
	}
	.field label {
		display: block;
		margin-bottom: 0.35rem;
	}
	textarea {
		width: 100%;
		font-family: inherit;
	}
	.license {
		margin-top: 1rem;
	}
	@media (max-width: 640px) {
		.model {
			grid-template-columns: 1fr;
		}
	}
</style>
