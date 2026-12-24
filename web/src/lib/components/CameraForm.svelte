<script lang="ts">
	// Formular für Kameradaten, genutzt beim Anlegen und Bearbeiten
	import { onMount, untrack } from 'svelte';
	import { slide } from 'svelte/transition';
	import {
		api,
		ApiError,
		type AiOverview,
		type AiSensitivity,
		type CameraInput,
		type MotionDetection,
		type RecordingMode,
		type StreamProbeResult,
		type StreamTarget,
		type UserInfo
	} from '#lib/api.js';
	import { t, tError } from '#lib/i18n/index.svelte.js';
	import Field from './Field.svelte';
	import MotionZoneEditor from './MotionZoneEditor.svelte';
	import RightsTable, { type RightsMap } from './RightsTable.svelte';

	let {
		initial,
		cameraId,
		hasPassword = false,
		viewers = [],
		onsave
	}: {
		initial: CameraInput;
		cameraId?: string;
		hasPassword?: boolean;
		/** Nur beim Anlegen: Betrachter für die Auswahl „Sichtbar für“ */
		viewers?: UserInfo[];
		onsave: (input: CameraInput) => Promise<void>;
	} = $props();

	// Formularwerte als Text, damit leere Zahlenfelder möglich sind
	const start = untrack(() => initial);
	const form = $state({
		...start,
		subStreamUrl: start.subStreamUrl ?? '',
		username: start.username ?? '',
		password: start.password ?? '',
		onvifAddress: start.onvifAddress ?? '',
		preRollSeconds: String(start.preRollSeconds),
		postRollSeconds: String(start.postRollSeconds),
		aiFramesPerSecond: String(start.aiFramesPerSecond),
		aiMinOverlapPercent: String(start.aiMinOverlapPercent),
		quotaGb: String(start.quotaGb),
		maxRetentionDays: start.maxRetentionDays?.toString() ?? ''
	});

	// Sichtbar für: ohne Änderung alle Benutzer
	let rights = $state<RightsMap>({});
	const viewerRows = $derived(viewers.map((u) => ({ id: u.id, name: u.userName })));
	const visibleText = $derived.by(() => {
		const total = viewers.length;
		const count = viewers.filter((u) => rights[u.id]?.live ?? true).length;
		if (count === total) return t('rights.everyone');
		return count === 0 ? t('rights.adminsOnly') : t('rights.some', { count, total });
	});

	// Erweiterter Modus: Erkennung nur in markierten Bereichen
	let zonesEnabled = $state(start.motionZones !== null);

	// KI-Erkennung: Gruppen für die einfache Auswahl, Einzelklassen unter „Erweitert“ (Pflichtenheft F05)
	const aiGroups: Record<string, string[]> = {
		persons: ['person'],
		vehicles: ['car', 'truck', 'bus', 'motorcycle', 'bicycle'],
		animals: ['cat', 'dog', 'bird']
	};
	const aiSensitivities: AiSensitivity[] = ['Low', 'Medium', 'High'];
	// ONVIF: Objektmeldungen der Kamera-KI (z. B. Reolink); nichts gewählt = jede Bewegung.
	// Angeboten wird nur, was die Kamera laut ihren Ereignisthemen meldet; bereits gewählte Gruppen bleiben sichtbar
	const allOnvifGroups = ['persons', 'vehicles', 'animals'];
	let cameraGroups = $state<string[]>([]);
	// Abfrage läuft (die Kamera wird dabei ein paar Sekunden belauscht)
	let checkingGroups = $state(false);
	const onvifGroups = $derived(
		allOnvifGroups.filter((g) => cameraGroups.includes(g) || form.onvifObjects.includes(g))
	);

	// Abfrage bei der Kamera, sobald ONVIF gewählt ist; kurz warten, solange die Adresse noch getippt wird
	$effect(() => {
		const address = form.onvifAddress.trim();
		if (form.motionDetection !== 'Onvif' || !address) {
			cameraGroups = [];
			return;
		}
		const body = {
			address,
			username: form.username.trim() || null,
			password: form.password || null,
			cameraId: cameraId ?? null
		};
		let cancelled = false;
		const timer = setTimeout(async () => {
			checkingGroups = true;
			try {
				const groups = await api<string[]>('/api/onvif/object-groups', { method: 'POST', body });
				if (!cancelled) cameraGroups = groups;
			} catch {
				// Kamera nicht erreichbar oder ohne Ereignisdienst: keine Objektauswahl anbieten
				if (!cancelled) cameraGroups = [];
			} finally {
				if (!cancelled) checkingGroups = false;
			}
		}, 600);
		return () => {
			cancelled = true;
			checkingGroups = false;
			clearTimeout(timer);
		};
	});

	function toggleOnvifGroup(group: string, on: boolean) {
		form.onvifObjects = on
			? [...new Set([...form.onvifObjects, group])]
			: form.onvifObjects.filter((g) => g !== group);
	}
	const groupClasses = Object.values(aiGroups).flat();
	// Objektarten außerhalb der Gruppen (frei eingegeben, kommagetrennt)
	let aiExtra = $state(
		untrack(() => form.aiObjects.filter((o) => !groupClasses.includes(o)).join(', '))
	);

	function groupState(group: string): 'all' | 'some' | 'none' {
		const classes = aiGroups[group];
		const count = classes.filter((c) => form.aiObjects.includes(c)).length;
		return count === classes.length ? 'all' : count > 0 ? 'some' : 'none';
	}

	function toggleGroup(group: string, on: boolean) {
		const classes = aiGroups[group];
		form.aiObjects = on
			? [...new Set([...form.aiObjects, ...classes])]
			: form.aiObjects.filter((o) => !classes.includes(o));
	}

	function toggleClass(name: string, on: boolean) {
		form.aiObjects = on
			? [...new Set([...form.aiObjects, name])]
			: form.aiObjects.filter((o) => o !== name);
	}

	/** Gewählte Gruppen-Klassen plus frei eingegebene Objektarten. */
	function aiObjectList(): string[] {
		const extra = aiExtra
			.split(',')
			.map((o) => o.trim().toLowerCase())
			.filter(Boolean);
		return [...new Set([...form.aiObjects.filter((o) => groupClasses.includes(o)), ...extra])];
	}

	// Ist die KI global eingeschaltet? Sonst ist die Option nur ein Hinweis mit Link zur KI-Seite
	let aiEnabled = $state<boolean>();
	onMount(async () => {
		try {
			aiEnabled = (await api<AiOverview>('/api/ai')).settings.enabled;
		} catch {
			aiEnabled = undefined;
		}
	});

	let errors = $state<Record<string, string>>({});
	let error = $state<string>();
	let busy = $state(false);
	let testing = $state(false);
	// Ergebnis je Stream, damit klar ist, welche Auflösung zu welcher Adresse gehört
	let tests = $state<{ stream: 'main' | 'sub'; result: StreamProbeResult }[]>([]);

	function toInput(): CameraInput {
		return {
			...form,
			subStreamUrl: form.subStreamUrl.trim() || null,
			username: form.username.trim() || null,
			// Beim Bearbeiten bedeutet ein leeres Feld: Passwort behalten
			password: form.password || (cameraId && hasPassword ? null : ''),
			onvifAddress: form.onvifAddress.trim() || null,
			preRollSeconds: Number(form.preRollSeconds || 0),
			postRollSeconds: Number(form.postRollSeconds || 0),
			aiObjects: aiObjectList(),
			aiFramesPerSecond: Number(form.aiFramesPerSecond),
			aiMinOverlapPercent: Number(form.aiMinOverlapPercent),
			motionZones: zonesEnabled ? form.motionZones : null,
			quotaGb: Number(form.quotaGb),
			maxRetentionDays: form.maxRetentionDays ? Number(form.maxRetentionDays) : null,
			...(viewers.length > 0 && {
				userLimits: Object.entries(rights)
					.filter(([, r]) => !(r.live && r.recordings))
					.map(([userId, r]) => ({ userId, live: r.live, recordings: r.recordings }))
			})
		};
	}

	async function probe(url: string): Promise<StreamProbeResult> {
		try {
			return await api<StreamProbeResult>('/api/cameras/test-stream', {
				method: 'POST',
				body: {
					url,
					username: form.username || null,
					password: form.password || null,
					cameraId: cameraId ?? null
				}
			});
		} catch (e) {
			return {
				success: false,
				codec: null,
				width: 0,
				height: 0,
				error: e instanceof ApiError ? (e.field('url') ?? e.code) : 'network'
			};
		}
	}

	/**
	 * Für das Standbild der Erkennungsbereiche: der Substream genügt und lädt schneller.
	 * Sind Adressen und Zugangsdaten unverändert gespeichert, kennt go2rtc die Kamera schon.
	 */
	function snapshotSource(): { target: StreamTarget; liveCameraId: string | null } {
		const unchanged =
			form.mainStreamUrl.trim() === start.mainStreamUrl &&
			form.subStreamUrl.trim() === (start.subStreamUrl ?? '') &&
			form.username.trim() === (start.username ?? '') &&
			!form.password;
		return {
			target: {
				url: form.subStreamUrl.trim() || form.mainStreamUrl.trim(),
				username: form.username || null,
				password: form.password || null,
				cameraId: cameraId ?? null
			},
			liveCameraId: cameraId && unchanged ? cameraId : null
		};
	}

	/** Prüft Haupt- und (falls angegeben) Substream gleichzeitig. */
	async function testStreams() {
		testing = true;
		tests = [];
		const streams: { stream: 'main' | 'sub'; url: string }[] = [
			{ stream: 'main', url: form.mainStreamUrl.trim() }
		];
		if (form.subStreamUrl.trim()) streams.push({ stream: 'sub', url: form.subStreamUrl.trim() });
		tests = await Promise.all(
			streams.map(async ({ stream, url }) => ({ stream, result: await probe(url) }))
		);
		testing = false;
	}

	// H.265 ohne H.264-Substream: Aufnahme klappt, die Live-Ansicht aber in vielen Browsern nicht
	const hevcWithoutLive = $derived(
		tests.length > 0 &&
			tests.every((x) => !x.result.success || x.result.codec === 'hevc') &&
			tests.some((x) => x.result.codec === 'hevc')
	);

	const modes: RecordingMode[] = ['Continuous', 'Motion', 'Off'];
	const detections: MotionDetection[] = ['Video', 'Ai', 'Onvif'];

	async function submit(event: SubmitEvent) {
		event.preventDefault();
		busy = true;
		errors = {};
		error = undefined;
		try {
			await onsave(toInput());
		} catch (e) {
			if (e instanceof ApiError && Object.keys(e.fields).length > 0) {
				errors = Object.fromEntries(
					Object.entries(e.fields).map(([k, v]) => [
						k.charAt(0).toLowerCase() + k.slice(1),
						tError(v[0])
					])
				);
			} else error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		} finally {
			busy = false;
		}
	}
</script>

<form onsubmit={submit}>
	{#if error}<div class="alert" role="alert">{error}</div>{/if}

	<Field
		label={t('cameras.name')}
		bind:value={form.name}
		placeholder={t('cameras.namePlaceholder')}
		required
		error={errors.name}
	/>
	<Field
		label={t('cameras.mainStream')}
		bind:value={form.mainStreamUrl}
		hint={t('cameras.mainStreamHint')}
		placeholder="rtsp://192.168.1.20:554/…"
		spellcheck="false"
		required
		error={errors.mainStreamUrl}
	/>
	<Field
		label={t('cameras.subStream')}
		bind:value={form.subStreamUrl}
		hint={t('cameras.subStreamHint')}
		placeholder="rtsp://…"
		spellcheck="false"
		error={errors.subStreamUrl}
	/>

	<div class="row">
		<Field
			label={t('cameras.username')}
			bind:value={form.username}
			autocomplete="off"
			spellcheck="false"
		/>
		<Field
			label={t('cameras.password')}
			type="password"
			bind:value={form.password}
			autocomplete="new-password"
			placeholder={cameraId && hasPassword ? '••••••••' : ''}
			hint={cameraId && hasPassword ? t('cameras.passwordKeep') : undefined}
		/>
	</div>

	<div class="test">
		<button
			type="button"
			class="secondary"
			onclick={testStreams}
			disabled={testing || !form.mainStreamUrl}
		>
			{testing ? t('cameras.testing') : t('cameras.test')}
		</button>
		{#each tests as { stream, result } (stream)}
			<p class={result.success ? 'ok' : 'error'} transition:slide={{ duration: 200 }}>
				<strong>{stream === 'main' ? t('cameras.mainShort') : t('cameras.subShort')}:</strong>
				{result.success
					? t('cameras.testOk', {
							codec: (result.codec ?? '?').toUpperCase(),
							width: result.width,
							height: result.height
						})
					: tError(result.error ?? undefined)}
			</p>
		{/each}
		{#if hevcWithoutLive}
			<p class="muted small">{t('cameras.hevcHint')}</p>
		{/if}
	</div>

	<div class="field">
		<label for="rotation">{t('cameras.rotation')}</label>
		<select id="rotation" bind:value={form.rotation}>
			{#each [0, 90, 180, 270] as degrees (degrees)}
				<option value={degrees}>{degrees === 0 ? t('cameras.rotationNone') : `${degrees}°`}</option>
			{/each}
		</select>
		<p class="muted small">{t('cameras.rotationHint')}</p>
	</div>

	<fieldset class="modes">
		<legend>{t('cameras.recording')}</legend>
		{#each modes as mode (mode)}
			<label class="toggle" class:selected={form.recordingMode === mode}>
				<input type="radio" name="recordingMode" value={mode} bind:group={form.recordingMode} />
				<span>
					<strong>{t(`cameras.mode${mode}`)}</strong>
					<span class="muted small">{t(`cameras.mode${mode}Hint`)}</span>
				</span>
			</label>
		{/each}
		{#if errors.recordingMode}<p class="error small">{errors.recordingMode}</p>{/if}
	</fieldset>

	{#if form.recordingMode === 'Motion'}
		<div transition:slide={{ duration: 200 }}>
			<fieldset class="modes">
				<legend>{t('cameras.detection')}</legend>
				{#each detections as detection (detection)}
					<label class="toggle" class:selected={form.motionDetection === detection}>
						<input
							type="radio"
							name="motionDetection"
							value={detection}
							bind:group={form.motionDetection}
						/>
						<span>
							<strong>{t(`cameras.detection${detection}`)}</strong>
							<span class="muted small">{t(`cameras.detection${detection}Hint`)}</span>
						</span>
					</label>
				{/each}
			</fieldset>
			{#if form.motionDetection === 'Onvif' && checkingGroups && onvifGroups.length === 0}
				<p class="muted small">{t('cameras.onvifObjectsChecking')}</p>
			{/if}
			{#if form.motionDetection === 'Onvif' && onvifGroups.length > 0}
				<fieldset class="modes" transition:slide={{ duration: 200 }}>
					<legend>{t('cameras.onvifObjects')}</legend>
					<div class="groups">
						{#each onvifGroups as group (group)}
							<label class="check">
								<input
									type="checkbox"
									checked={form.onvifObjects.includes(group)}
									onchange={(e) => toggleOnvifGroup(group, e.currentTarget.checked)}
								/>
								{t(`cameras.aiGroup.${group}`)}
							</label>
						{/each}
					</div>
					<p class="muted small">{t('cameras.onvifObjectsHint')}</p>
					{#if errors.onvifObjects}<p class="error small">{errors.onvifObjects}</p>{/if}
				</fieldset>
			{/if}
			{#if form.motionDetection === 'Ai'}
				{#if aiEnabled === false}
					<p class="notice small">
						{t('cameras.aiDisabled')} <a href="/settings/ai">{t('cameras.aiSettingsLink')}</a>
					</p>
				{/if}
				<div class="ai" class:dimmed={aiEnabled === false}>
					<fieldset class="modes">
						<legend>{t('cameras.aiObjects')}</legend>
						<div class="groups">
							{#each Object.keys(aiGroups) as group (group)}
								<label class="check">
									<input
										type="checkbox"
										checked={groupState(group) === 'all'}
										indeterminate={groupState(group) === 'some'}
										onchange={(e) => toggleGroup(group, e.currentTarget.checked)}
									/>
									{t(`cameras.aiGroup.${group}`)}
								</label>
							{/each}
						</div>
						{#if errors.aiObjects}<p class="error small">{errors.aiObjects}</p>{/if}
					</fieldset>
					<div class="field">
						<label for="ai-sensitivity">{t('cameras.aiSensitivity')}</label>
						<select id="ai-sensitivity" bind:value={form.aiSensitivity}>
							{#each aiSensitivities as level (level)}
								<option value={level}>{t(`cameras.aiLevel.${level}`)}</option>
							{/each}
						</select>
						<p class="muted small">{t('cameras.aiSensitivityHint')}</p>
					</div>
					<details class="advanced">
						<summary>{t('cameras.aiAdvanced')}</summary>
						<div class="field">
							<span class="label">{t('cameras.aiClasses')}</span>
							<div class="groups">
								{#each groupClasses as name (name)}
									<label class="check">
										<input
											type="checkbox"
											checked={form.aiObjects.includes(name)}
											onchange={(e) => toggleClass(name, e.currentTarget.checked)}
										/>
										{t(`objects.${name}`)}
									</label>
								{/each}
							</div>
						</div>
						<Field
							label={t('cameras.aiExtra')}
							bind:value={aiExtra}
							hint={t('cameras.aiExtraHint')}
							spellcheck="false"
						/>
						<div class="row">
							<div class="field">
								<label for="ai-fps">
									{t('cameras.aiFps')}: <strong>{form.aiFramesPerSecond}</strong>
								</label>
								<input
									id="ai-fps"
									type="range"
									min="1"
									max="10"
									step="1"
									bind:value={form.aiFramesPerSecond}
								/>
								<p class="muted small">{t('cameras.aiFpsHint')}</p>
								{#if errors.aiFramesPerSecond}<p class="error small">
										{errors.aiFramesPerSecond}
									</p>{/if}
							</div>
							<div class="field">
								<label for="ai-overlap">
									{t('cameras.aiOverlap')}: <strong>{form.aiMinOverlapPercent} %</strong>
								</label>
								<input
									id="ai-overlap"
									type="range"
									min="1"
									max="100"
									step="1"
									bind:value={form.aiMinOverlapPercent}
								/>
								<p class="muted small">{t('cameras.aiOverlapHint')}</p>
								{#if errors.aiMinOverlapPercent}<p class="error small">
										{errors.aiMinOverlapPercent}
									</p>{/if}
							</div>
						</div>
						<label class="toggle" class:selected={form.aiUseMainStream}>
							<input type="checkbox" bind:checked={form.aiUseMainStream} />
							<span>
								<strong>{t('cameras.aiMainStream')}</strong>
								<span class="muted small">{t('cameras.aiMainStreamHint')}</span>
							</span>
						</label>
						<div class="field">
							<label for="prefilter">
								{t('cameras.aiPrefilter')}: <strong>{form.motionSensitivity}</strong>
							</label>
							<input
								id="prefilter"
								type="range"
								min="1"
								max="100"
								step="1"
								bind:value={form.motionSensitivity}
							/>
							<p class="muted small">{t('cameras.aiPrefilterHint')}</p>
						</div>
					</details>
				</div>
			{/if}
			{#if form.motionDetection === 'Video'}
				<div class="field">
					<label for="sensitivity">
						{t('cameras.sensitivity')}: <strong>{form.motionSensitivity}</strong>
					</label>
					<input
						id="sensitivity"
						type="range"
						min="1"
						max="100"
						step="1"
						bind:value={form.motionSensitivity}
					/>
					<p class="muted small">{t('cameras.sensitivityHint')}</p>
					{#if errors.motionSensitivity}<p class="error small">{errors.motionSensitivity}</p>{/if}
				</div>
			{/if}
			{#if form.motionDetection !== 'Onvif'}
				<label class="toggle" class:selected={zonesEnabled}>
					<input type="checkbox" bind:checked={zonesEnabled} />
					<span>
						<strong>{t('cameras.zones')}</strong>
						<span class="muted small"
							>{form.motionDetection === 'Ai'
								? t('cameras.aiZonesHint')
								: t('cameras.zonesHint')}</span
						>
					</span>
				</label>
				{#if zonesEnabled}
					<div transition:slide={{ duration: 200 }}>
						<MotionZoneEditor bind:value={form.motionZones} source={snapshotSource} />
						{#if errors.motionZones}<p class="error small">{errors.motionZones}</p>{/if}
					</div>
				{/if}
			{:else}
				<Field
					label={t('cameras.onvifAddress')}
					bind:value={form.onvifAddress}
					placeholder="http://192.168.1.20:8080"
					hint={t('cameras.onvifAddressHint')}
					spellcheck="false"
					error={errors.onvifAddress ?? errors.recordingMode}
				/>
			{/if}
			<div class="row">
				<Field
					label={t('cameras.preRoll')}
					type="number"
					min="0"
					max="60"
					step="1"
					bind:value={form.preRollSeconds}
					hint={t('cameras.preRollHint')}
					error={errors.preRollSeconds}
				/>
				<Field
					label={t('cameras.postRoll')}
					type="number"
					min="0"
					max="600"
					step="1"
					bind:value={form.postRollSeconds}
					hint={t('cameras.postRollHint')}
					error={errors.postRollSeconds}
				/>
			</div>
			{#if form.motionDetection === 'Ai' && Number(form.preRollSeconds || 0) === 0}
				<p class="notice small">{t('cameras.aiPreRollHint')}</p>
			{/if}
		</div>
	{/if}

	<div class="row">
		<Field
			label={t('cameras.quota')}
			type="number"
			min="1"
			step="1"
			bind:value={form.quotaGb}
			hint={t('cameras.quotaHint')}
			error={errors.quotaGb}
		/>
		<Field
			label={t('cameras.retention')}
			type="number"
			min="1"
			step="1"
			bind:value={form.maxRetentionDays}
			hint={t('cameras.retentionHint')}
			error={errors.maxRetentionDays}
		/>
	</div>

	{#if viewers.length > 0}
		<details class="visible">
			<summary>{t('rights.visibleTo')}: <strong>{visibleText}</strong></summary>
			<RightsTable rows={viewerRows} bind:rights label={t('rights.user')} />
		</details>
	{/if}

	<!-- Technisches für Fortgeschrittene, eingeklappt; die Vorgaben passen für fast alle Kameras -->
	<details class="advanced">
		<summary>{t('cameras.advanced')}</summary>
		<label class="toggle" class:selected={form.singleConnection}>
			<input type="checkbox" bind:checked={form.singleConnection} />
			<span>
				<strong>{t('cameras.singleConnection')}</strong>
				<span class="muted small">{t('cameras.singleConnectionHint')}</span>
			</span>
		</label>
	</details>

	<button type="submit" disabled={busy}>{busy ? t('common.loading') : t('cameras.save')}</button>
</form>

<style>
	.row {
		display: grid;
		grid-template-columns: 1fr 1fr;
		gap: 1rem;
	}
	@media (max-width: 640px) {
		.row {
			grid-template-columns: 1fr;
			gap: 0;
		}
	}
	.test,
	.field {
		margin-bottom: 1.25rem;
	}
	.field p {
		margin: 0.35rem 0 0;
	}
	.test p {
		margin: 0.6rem 0 0;
		font-size: 0.875rem;
	}
	.ok {
		color: var(--success);
	}
	.small {
		font-size: 0.8rem;
	}
	.toggle {
		display: flex;
		gap: 0.75rem;
		align-items: flex-start;
		font-weight: 400;
		margin-bottom: 1.25rem;
		padding: 0.9rem 1rem;
		border: 1px solid var(--border);
		border-radius: 10px;
		cursor: pointer;
	}
	.toggle input {
		margin-top: 0.25rem;
	}
	.modes {
		border: 0;
		padding: 0;
		margin: 0 0 1.25rem;
	}
	.modes legend {
		font-weight: 600;
		margin-bottom: 0.5rem;
	}
	.modes .toggle {
		margin-bottom: 0.5rem;
	}
	.toggle.selected {
		border-color: var(--accent);
		background: color-mix(in srgb, var(--accent) 8%, transparent);
	}
	.error {
		color: var(--danger);
	}
	.toggle span {
		display: flex;
		flex-direction: column;
	}
	.groups {
		display: flex;
		flex-wrap: wrap;
		gap: 0.5rem 1.25rem;
	}
	.check {
		display: inline-flex;
		align-items: center;
		gap: 0.4rem;
		font-weight: 400;
		cursor: pointer;
	}
	.label {
		display: block;
		font-weight: 600;
		margin-bottom: 0.5rem;
	}
	.notice {
		padding: 0.6rem 0.9rem;
		border-radius: 10px;
		margin: 0 0 1.25rem;
		color: var(--motion);
		background: color-mix(in srgb, var(--motion) 12%, transparent);
	}
	.dimmed {
		opacity: 0.55;
	}
	.visible {
		margin-bottom: 1.25rem;
		padding: 0 1rem;
		border: 1px solid var(--border);
		border-radius: 10px;
	}
	.visible summary {
		padding: 0.8rem 0;
		cursor: pointer;
	}
	.advanced {
		margin-bottom: 1.25rem;
	}
	.advanced summary {
		cursor: pointer;
		font-weight: 600;
		margin-bottom: 1rem;
	}
</style>
