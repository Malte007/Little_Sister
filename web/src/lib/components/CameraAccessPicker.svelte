<script lang="ts">
	import type { Camera, CameraAccess } from '#lib/api.js';
	import { t } from '#lib/i18n/index.svelte.js';

	let {
		cameras,
		access,
		disabled = false,
		onchange
	}: {
		cameras: Camera[];
		access: CameraAccess[];
		disabled?: boolean;
		onchange: (access: CameraAccess[]) => void;
	} = $props();

	function isSelected(cameraId: string) {
		return access.some((a) => a.cameraId === cameraId);
	}

	function canViewRecordings(cameraId: string) {
		return access.find((a) => a.cameraId === cameraId)?.canViewRecordings ?? false;
	}

	function toggleCamera(cameraId: string, on: boolean) {
		const next = access.filter((a) => a.cameraId !== cameraId).map((a) => ({ ...a }));
		if (on) next.push({ cameraId, canViewRecordings: false });
		onchange(next);
	}

	function toggleRecordings(cameraId: string, on: boolean) {
		onchange(
			access.map((a) => (a.cameraId === cameraId ? { ...a, canViewRecordings: on } : { ...a }))
		);
	}

	function setAll(on: boolean) {
		if (!on) {
			onchange([]);
			return;
		}
		// Kameras, die schon ausgewählt sind, behalten ihre Aufnahme-Einstellung.
		onchange(cameras.map((c) => ({ cameraId: c.id, canViewRecordings: canViewRecordings(c.id) })));
	}

	const selectedCount = $derived(
		access.filter((a) => cameras.some((c) => c.id === a.cameraId)).length
	);
</script>

<fieldset class="picker" {disabled}>
	<legend>{t('users.cameraAccess')}</legend>
	{#if cameras.length === 0}
		<p class="muted small">{t('users.noCameras')}</p>
	{:else}
		<div class="actions">
			<button type="button" class="secondary compact" onclick={() => setAll(true)} {disabled}>
				{t('users.selectAll')}
			</button>
			<button type="button" class="secondary compact" onclick={() => setAll(false)} {disabled}>
				{t('users.selectNone')}
			</button>
			<span class="muted small count">
				{t('users.selectedCameras', { selected: selectedCount, total: cameras.length })}
			</span>
		</div>
		<div class="list">
			{#each cameras as camera (camera.id)}
				{@const live = isSelected(camera.id)}
				<div class="option" class:off={!live}>
					<label class="live">
						<input
							type="checkbox"
							checked={live}
							{disabled}
							onchange={(e) => toggleCamera(camera.id, e.currentTarget.checked)}
						/>
						<span>{camera.name}</span>
					</label>
					<label class="recordings">
						<input
							type="checkbox"
							checked={canViewRecordings(camera.id)}
							disabled={disabled || !live}
							aria-label={`${camera.name}: ${t('users.recordingsShort')}`}
							onchange={(e) => toggleRecordings(camera.id, e.currentTarget.checked)}
						/>
						<span>{t('users.recordingsShort')}</span>
					</label>
				</div>
			{/each}
		</div>
		<p class="muted small hint">{t('users.cameraAccessHint')}</p>
	{/if}
</fieldset>

<style>
	.picker {
		border: 1px solid var(--border);
		border-radius: 10px;
		padding: 0.9rem 1rem 1rem;
		margin: 0 0 1.1rem;
		min-width: 0;
	}
	legend {
		padding: 0 0.35rem;
		font-size: 0.9rem;
		color: var(--text-muted);
	}
	.actions {
		display: flex;
		align-items: center;
		gap: 0.5rem;
		flex-wrap: wrap;
		margin-bottom: 0.75rem;
	}
	.compact {
		padding: 0.35rem 0.7rem;
		font-size: 0.85rem;
	}
	.count {
		margin-left: auto;
	}
	.list {
		display: flex;
		flex-direction: column;
		gap: 0.5rem;
		margin-bottom: 0.75rem;
	}
	.option {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 0.75rem;
		padding: 0.55rem 0.75rem;
		border: 1px solid var(--border);
		border-radius: 10px;
	}
	.live {
		display: flex;
		align-items: center;
		gap: 0.6rem;
		flex: 1;
		min-width: 0;
		font-weight: 400;
		cursor: pointer;
	}
	.live span {
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	.recordings {
		display: flex;
		align-items: center;
		gap: 0.45rem;
		font-size: 0.85rem;
		color: var(--text-muted);
		white-space: nowrap;
		cursor: pointer;
	}
	.option.off .recordings {
		opacity: 0.45;
		cursor: default;
	}
	.hint {
		margin: 0;
	}
	.small {
		font-size: 0.85rem;
	}
</style>
