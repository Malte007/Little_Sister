<script lang="ts">
	// Formular für Kameradaten, genutzt beim Anlegen und Bearbeiten
	import { onMount, tick, untrack } from 'svelte';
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
	import Fold from './Fold.svelte';
	import Heading from './Heading.svelte';
	import MotionZoneEditor from './MotionZoneEditor.svelte';
	import RightsTable, { type RightsMap } from './RightsTable.svelte';
	import Segments from './Segments.svelte';
	import Switch from './Switch.svelte';

	export type FormTab = 'camera' | 'recording' | 'storage';

	let {
		tab = $bindable(),
		initial,
		cameraId,
		hasPassword = false,
		viewers = [],
		onsave,
		oncancel
	}: {
		/** Sichtbarer Reiter; gespeichert werden immer alle */
		tab: FormTab;
		initial: CameraInput;
		cameraId?: string;
		hasPassword?: boolean;
		/** Nur beim Anlegen: Betrachter für die Auswahl „Sichtbar für“ */
		viewers?: UserInfo[];
		onsave: (input: CameraInput) => Promise<void>;
		oncancel: () => void;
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

	// Adresse eingeklappt, sie kommt meist aus der Kamerasuche; offen, wenn sie fehlt oder abgelehnt wurde
	let onvifOpen = $state(false);
	$effect(() => {
		if (form.motionDetection !== 'Onvif') return;
		if (errors.onvifAddress || errors.recordingMode || untrack(() => !form.onvifAddress.trim()))
			onvifOpen = true;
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

	const modes = (['Continuous', 'Motion', 'Off'] satisfies RecordingMode[]).map((value) => ({
		value,
		label: t(`cameras.mode${value}`)
	}));
	const detections = (['Video', 'Ai', 'Onvif'] satisfies MotionDetection[]).map((value) => ({
		value,
		label: t(`cameras.detection${value}`)
	}));
	const rotations = [0, 90, 180, 270].map((value) => ({
		value,
		label: value === 0 ? t('cameras.rotationNone') : `${value}°`
	}));
	const sensitivities = (['Low', 'Medium', 'High'] satisfies AiSensitivity[]).map((value) => ({
		value,
		label: t(`cameras.aiLevel.${value}`)
	}));

	// Felder außerhalb des ersten Reiters, um bei einem Fehler dorthin zu wechseln
	const storageFields = ['quotaGb', 'maxRetentionDays'];
	const cameraFields = [
		'name',
		'mainStreamUrl',
		'subStreamUrl',
		'username',
		'password',
		'rotation'
	];
	const tabOf = (field: string): FormTab =>
		storageFields.includes(field)
			? 'storage'
			: cameraFields.includes(field)
				? 'camera'
				: 'recording';

	let element: HTMLFormElement;

	/** Prüfung des Browsers für alle Reiter; er selbst kann ein Feld in einem verborgenen Reiter nicht anzeigen */
	async function checkFields(): Promise<boolean> {
		const invalid = element.querySelector<HTMLInputElement>('input:invalid');
		if (!invalid) return true;
		tab = invalid.closest<HTMLElement>('[data-tab]')!.dataset.tab as FormTab;
		await tick();
		invalid.reportValidity();
		return false;
	}

	async function submit(event: SubmitEvent) {
		event.preventDefault();
		if (!(await checkFields())) return;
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
				// Fehler im sichtbaren Reiter zuerst, sonst zum ersten betroffenen wechseln
				const tabs = Object.keys(errors).map(tabOf);
				if (!tabs.includes(tab)) tab = tabs[0];
			} else error = e instanceof ApiError ? tError(e.code) : t('errors.network');
		} finally {
			busy = false;
		}
	}
</script>

<form class="card parts" novalidate bind:this={element} onsubmit={submit}>
	<div class="tab" data-tab="camera" hidden={tab !== 'camera'}>
		<div class="part">
			<Field
				heading
				label={t('cameras.name')}
				bind:value={form.name}
				placeholder={t('cameras.namePlaceholder')}
				required
				error={errors.name}
			/>
		</div>

		<div class="part">
			<h2>{t('cameras.connection')}</h2>
			<Field
				label={t('cameras.mainStream')}
				bind:value={form.mainStreamUrl}
				info={t('cameras.mainStreamHint')}
				placeholder="rtsp://192.168.1.20:554/…"
				spellcheck="false"
				required
				error={errors.mainStreamUrl}
			/>
			<Field
				label={t('cameras.subStream')}
				bind:value={form.subStreamUrl}
				info={t('cameras.subStreamHint')}
				placeholder="rtsp://…"
				spellcheck="false"
				error={errors.subStreamUrl}
			/>
			<div class="two">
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
					placeholder={cameraId && hasPassword ? t('cameras.passwordStored') : ''}
				/>
			</div>
			<button
				type="button"
				class="secondary"
				onclick={testStreams}
				disabled={testing || !form.mainStreamUrl}
			>
				{testing ? t('cameras.testing') : t('cameras.test')}
			</button>
			<div role="status">
				{#each tests as { stream, result } (stream)}
					<p class="result {result.success ? 'ok' : 'error'}" transition:slide={{ duration: 200 }}>
						<strong
							>{stream === 'main' ? t('cameras.mainStream') : t('cameras.subStreamShort')}:</strong
						>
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
					<p class="result muted">{t('cameras.hevcHint')}</p>
				{/if}
			</div>
		</div>

		<div class="part">
			<Heading title={t('cameras.rotation')} info={t('cameras.rotationHint')} />
			<Segments label={t('cameras.rotation')} bind:value={form.rotation} options={rotations} />
		</div>

		{#if viewers.length > 0}
			<div class="part">
				<Fold title={t('rights.visibleTo')} value={visibleText}>
					<RightsTable rows={viewerRows} bind:rights label={t('rights.user')} />
				</Fold>
			</div>
		{/if}

		<!-- Technisches für Fortgeschrittene, eingeklappt; die Vorgaben passen für fast alle Kameras -->
		<div class="part">
			<Fold title={t('cameras.advanced')}>
				<div class="rows">
					<Switch
						label={t('cameras.singleConnection')}
						bind:checked={form.singleConnection}
						info={t('cameras.singleConnectionHint')}
					/>
				</div>
			</Fold>
		</div>
	</div>

	<div class="tab" data-tab="recording" hidden={tab !== 'recording'}>
		<div class="part">
			<h2>{t('cameras.recording')}</h2>
			<Segments label={t('cameras.recording')} bind:value={form.recordingMode} options={modes} />
			<p class="muted hint">{t(`cameras.mode${form.recordingMode}Hint`)}</p>
			{#if errors.recordingMode && !(form.recordingMode === 'Motion' && form.motionDetection === 'Onvif')}
				<p class="error">{errors.recordingMode}</p>
			{/if}
		</div>

		{#if form.recordingMode === 'Motion'}
			<div class="part">
				<h2>{t('cameras.detection')}</h2>
				<Segments
					label={t('cameras.detection')}
					bind:value={form.motionDetection}
					options={detections}
				/>
				<p class="muted hint">{t(`cameras.detection${form.motionDetection}Hint`)}</p>
				{#if form.motionDetection === 'Ai' && aiEnabled === false}
					<p class="notice">
						{t('cameras.aiDisabled')} <a href="/settings/ai">{t('cameras.aiSettingsLink')}</a>
					</p>
				{/if}
				{#if form.motionDetection === 'Onvif' && checkingGroups && onvifGroups.length === 0}
					<p class="muted hint">{t('cameras.onvifObjectsChecking')}</p>
				{/if}
			</div>

			{#if form.motionDetection === 'Onvif'}
				<div class="part">
					<Fold title={t('cameras.onvifAddress')} value={form.onvifAddress} bind:open={onvifOpen}>
						<Field
							label={t('cameras.onvifAddress')}
							bind:value={form.onvifAddress}
							placeholder="http://192.168.1.20:8080"
							info={t('cameras.onvifAddressHint')}
							spellcheck="false"
							error={errors.onvifAddress ?? errors.recordingMode}
						/>
					</Fold>
				</div>
				{#if onvifGroups.length > 0}
					<div class="part">
						<h2>{t('cameras.onvifObjects')}</h2>
						<div class="rows">
							{#each onvifGroups as group (group)}
								<Switch
									label={t(`cameras.aiGroup.${group}`)}
									checked={form.onvifObjects.includes(group)}
									onchange={(on) => toggleOnvifGroup(group, on)}
								/>
							{/each}
						</div>
						<p class="muted hint">{t('cameras.onvifObjectsHint')}</p>
						{#if errors.onvifObjects}<p class="error">{errors.onvifObjects}</p>{/if}
					</div>
				{/if}
			{/if}

			{#if form.motionDetection === 'Ai'}
				<div class="part" class:dimmed={aiEnabled === false}>
					<h2>{t('cameras.aiObjects')}</h2>
					<div class="rows">
						{#each Object.keys(aiGroups) as group (group)}
							<Switch
								label={t(`cameras.aiGroup.${group}`)}
								checked={groupState(group) === 'all'}
								indeterminate={groupState(group) === 'some'}
								onchange={(on) => toggleGroup(group, on)}
							/>
						{/each}
					</div>
					{#if errors.aiObjects}<p class="error">{errors.aiObjects}</p>{/if}
				</div>
				<div class="part" class:dimmed={aiEnabled === false}>
					<h2>{t('cameras.aiSensitivity')}</h2>
					<Segments
						label={t('cameras.aiSensitivity')}
						bind:value={form.aiSensitivity}
						options={sensitivities}
					/>
					<p class="muted hint">{t(`cameras.aiLevelHint.${form.aiSensitivity}`)}</p>
				</div>
			{/if}

			{#if form.motionDetection === 'Video'}
				<div class="part">
					<h2>{t('cameras.sensitivity')}</h2>
					{@render slider(
						'motionSensitivity',
						t('cameras.level'),
						t('cameras.sensitivityHint'),
						100
					)}
				</div>
			{/if}

			{#if form.motionDetection !== 'Onvif'}
				<div class="part">
					<h2>{t('cameras.areas')}</h2>
					<div class="rows">
						<Switch
							label={t('cameras.zones')}
							bind:checked={zonesEnabled}
							info={form.motionDetection === 'Ai'
								? t('cameras.aiZonesHint')
								: t('cameras.zonesHint')}
						/>
					</div>
					{#if zonesEnabled}
						<div class="zones" transition:slide={{ duration: 200 }}>
							<MotionZoneEditor bind:value={form.motionZones} source={snapshotSource} />
						</div>
					{/if}
					{#if errors.motionZones}<p class="error">{errors.motionZones}</p>{/if}
				</div>
			{/if}

			<div class="part">
				<h2>{t('cameras.length')}</h2>
				<div class="two">
					<Field
						label={t('cameras.preRoll')}
						unit={t('cameras.seconds')}
						type="number"
						min="0"
						max="60"
						step="1"
						bind:value={form.preRollSeconds}
						info={t('cameras.preRollHint')}
						error={errors.preRollSeconds}
					/>
					<Field
						label={t('cameras.postRoll')}
						unit={t('cameras.seconds')}
						type="number"
						min="0"
						max="600"
						step="1"
						bind:value={form.postRollSeconds}
						info={t('cameras.postRollHint')}
						error={errors.postRollSeconds}
					/>
				</div>
				{#if form.motionDetection === 'Ai' && Number(form.preRollSeconds || 0) === 0}
					<p class="notice">{t('cameras.aiPreRollHint')}</p>
				{/if}
			</div>

			{#if form.motionDetection === 'Ai'}
				<div class="part" class:dimmed={aiEnabled === false}>
					<Fold title={t('cameras.advanced')}>
						<div class="field">
							<span class="label">{t('cameras.aiClasses')}</span>
							<div class="rows">
								{#each groupClasses as name (name)}
									<Switch
										label={t(`objects.${name}`)}
										checked={form.aiObjects.includes(name)}
										onchange={(on) => toggleClass(name, on)}
									/>
								{/each}
							</div>
						</div>
						<Field
							label={t('cameras.aiExtra')}
							bind:value={aiExtra}
							info={t('cameras.aiExtraHint')}
							spellcheck="false"
						/>
						{@render slider('aiFramesPerSecond', t('cameras.aiFps'), t('cameras.aiFpsHint'), 10)}
						{@render slider(
							'aiMinOverlapPercent',
							t('cameras.aiOverlap'),
							t('cameras.aiOverlapHint'),
							100,
							' %'
						)}
						{@render slider(
							'motionSensitivity',
							t('cameras.aiPrefilter'),
							t('cameras.aiPrefilterHint'),
							100
						)}
						<div class="rows">
							<Switch
								label={t('cameras.aiMainStream')}
								bind:checked={form.aiUseMainStream}
								info={t('cameras.aiMainStreamHint')}
							/>
						</div>
					</Fold>
				</div>
			{/if}
		{/if}
	</div>

	<div class="tab" data-tab="storage" hidden={tab !== 'storage'}>
		<div class="part">
			<h2>{t('cameras.space')}</h2>
			<Field
				label={t('cameras.quota')}
				unit="GB"
				type="number"
				min="1"
				step="1"
				required
				bind:value={form.quotaGb}
				hint={t('cameras.quotaHint')}
				error={errors.quotaGb}
			/>
		</div>
		<div class="part">
			<h2>{t('cameras.keep')}</h2>
			<Field
				label={t('cameras.retention')}
				unit={t('cameras.days')}
				type="number"
				min="1"
				step="1"
				bind:value={form.maxRetentionDays}
				info={t('cameras.retentionHint')}
				error={errors.maxRetentionDays}
			/>
		</div>
	</div>

	<div class="part">
		{#if error}<div class="alert" role="alert">{error}</div>{/if}
		<div class="actions">
			<button type="submit" disabled={busy}>{busy ? t('common.loading') : t('common.save')}</button>
			<button type="button" class="secondary" disabled={busy} onclick={oncancel}
				>{t('common.cancel')}</button
			>
		</div>
	</div>
</form>

{#snippet slider(
	key: 'motionSensitivity' | 'aiFramesPerSecond' | 'aiMinOverlapPercent',
	label: string,
	hint: string,
	max: number,
	unit = ''
)}
	<div class="field">
		<label for="slider-{key}">{label}: <strong>{form[key]}{unit}</strong></label>
		<input id="slider-{key}" type="range" min="1" {max} step="1" bind:value={form[key]} />
		<p class="muted hint">{hint}</p>
		{#if errors[key]}<p class="error">{errors[key]}</p>{/if}
	</div>
{/snippet}

<style>
	/* Ein Reiter ist nur Hülle; Abstand und Linie kommen von seinen Abschnitten */
	.tab {
		display: contents;
	}
	.tab[hidden] {
		display: none;
	}
	.tab > .part + .part {
		margin-top: 1.375rem;
		padding-top: 1.375rem;
		border-top: 1px solid var(--border);
	}
	.two {
		display: grid;
		grid-template-columns: 1fr 1fr;
		gap: 0 1rem;
		align-items: start;
	}
	/* Abstand unter dem letzten Feld ausgleichen */
	.two:last-child {
		margin-bottom: -1.1rem;
	}
	@media (max-width: 640px) {
		.two {
			grid-template-columns: 1fr;
		}
	}
	.field {
		margin-bottom: 1.1rem;
	}
	.hint,
	.result {
		margin: 0.6rem 0 0;
		font-size: 0.875rem;
	}
	.field .hint {
		margin-top: 0.35rem;
	}
	.ok {
		color: var(--success);
	}
	.zones {
		margin-top: 0.75rem;
	}
	.label {
		display: block;
		margin-bottom: 0.35rem;
		font-size: 0.875rem;
		font-weight: 500;
	}
	.notice {
		margin: 0.75rem 0 0;
		padding: 0.6rem 0.9rem;
		border-radius: 10px;
		font-size: 0.875rem;
		color: var(--motion);
		background: color-mix(in srgb, var(--motion) 12%, transparent);
	}
	.dimmed {
		opacity: 0.55;
	}
	.actions {
		display: flex;
		flex-wrap: wrap;
		gap: 0.75rem;
	}
</style>
