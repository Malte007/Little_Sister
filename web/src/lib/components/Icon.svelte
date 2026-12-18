<script lang="ts" module>
	// Eigene Strich-Symbole (24×24), damit keine fremde Icon-Bibliothek nötig ist
	const paths = {
		soundOn: 'M4 9h4l5-4v14l-5-4H4zM16.5 8.5a5 5 0 0 1 0 7M19 6a8.5 8.5 0 0 1 0 12',
		soundOff: 'M4 9h4l5-4v14l-5-4H4zM17 9l5 6M22 9l-5 6',
		boxes:
			'M4 8V4h4M16 4h4v4M20 16v4h-4M8 20H4v-4M10 9h4a1 1 0 0 1 1 1v4a1 1 0 0 1-1 1h-4a1 1 0 0 1-1-1v-4a1 1 0 0 1 1-1z',
		hd: 'M5 5h14a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zM7 9v6M7 12h3M10 9v6M14 9v6h1.5a2.5 2.5 0 0 0 0-5H14',
		clock: 'M12 3a9 9 0 1 1 0 18a9 9 0 0 1 0-18zM12 7v5l3 2',
		fullscreen: 'M4 9V4h5M15 4h5v5M20 15v5h-5M9 20H4v-5',
		fullscreenExit: 'M9 4v5H4M20 9h-5V4M15 20v-5h5M4 15h5v5',
		play: 'M7 4l13 8-13 8z',
		pause: 'M6 5h4v14H6zM14 5h4v14h-4z',
		close: 'M6 6l12 12M18 6L6 18',
		chevronDown: 'M6 9l6 6 6-6',
		sliders: 'M4 7h10M18 7h2M4 17h4M12 17h8M16 5v4M10 15v4'
	} as const;

	export type IconName = keyof typeof paths;
	/** Gefüllte statt umrissene Symbole */
	const filled = new Set<IconName>(['play', 'pause']);
</script>

<script lang="ts">
	let { name, size = 20 }: { name: IconName; size?: number } = $props();
</script>

<svg
	width={size}
	height={size}
	viewBox="0 0 24 24"
	fill={filled.has(name) ? 'currentColor' : 'none'}
	stroke={filled.has(name) ? 'none' : 'currentColor'}
	stroke-width="2"
	stroke-linecap="round"
	stroke-linejoin="round"
	aria-hidden="true"
>
	<path d={paths[name]} />
</svg>

<style>
	svg {
		flex: none;
	}
</style>
