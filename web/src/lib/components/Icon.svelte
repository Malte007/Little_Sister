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
		menu: 'M4 7h16M4 12h16M4 17h16',
		previous: 'M6 5v14M19 6l-10 6 10 6z',
		next: 'M18 5v14M5 6l10 6-10 6z',
		download: 'M12 4v11M7 10l5 5 5-5M5 20h14',
		calendar:
			'M5 5h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zM3 10h18M8 3v4M16 3v4',
		grid: 'M4.5 3h4a1.5 1.5 0 0 1 1.5 1.5v4a1.5 1.5 0 0 1-1.5 1.5h-4A1.5 1.5 0 0 1 3 8.5v-4A1.5 1.5 0 0 1 4.5 3zM15.5 3h4A1.5 1.5 0 0 1 21 4.5v4a1.5 1.5 0 0 1-1.5 1.5h-4A1.5 1.5 0 0 1 14 8.5v-4A1.5 1.5 0 0 1 15.5 3zM4.5 14h4a1.5 1.5 0 0 1 1.5 1.5v4A1.5 1.5 0 0 1 8.5 21h-4A1.5 1.5 0 0 1 3 19.5v-4A1.5 1.5 0 0 1 4.5 14zM15.5 14h4a1.5 1.5 0 0 1 1.5 1.5v4a1.5 1.5 0 0 1-1.5 1.5h-4a1.5 1.5 0 0 1-1.5-1.5v-4a1.5 1.5 0 0 1 1.5-1.5z',
		users:
			'M9 4.5a3.5 3.5 0 1 1 0 7a3.5 3.5 0 0 1 0-7zM2.5 20a6.5 6.5 0 0 1 13 0M16 4.5a3.5 3.5 0 0 1 0 7M18 14a6 6 0 0 1 3.5 6',
		camera:
			'M4 6h10a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2zM16 10l6-3v10l-6-3',
		logout: 'M9 4H6a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h3M14 8l4 4-4 4M18 12H8',
		sliders: 'M4 7h10M18 7h2M4 17h4M12 17h8M16 5v4M10 15v4',
		grip: 'M9 5.5h.01M15 5.5h.01M9 12h.01M15 12h.01M9 18.5h.01M15 18.5h.01',
		eye: 'M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12zM12 9a3 3 0 1 1 0 6a3 3 0 0 1 0-6z',
		eyeOff:
			'M3 3l18 18M10.6 6.1A9.8 9.8 0 0 1 12 6c6.4 0 10 6 10 6a17 17 0 0 1-3.2 3.9M6.6 6.6A17 17 0 0 0 2 12s3.6 6 10 6a9.6 9.6 0 0 0 4.4-1M9.9 9.9a3 3 0 0 0 4.2 4.2',
		plus: 'M12 5v14M5 12h14',
		trash: 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13',
		expand: 'M14 4h6v6M10 20H4v-6M20 4l-7 7M4 20l7-7',
		shrink: 'M20 4l-6 6M14 5v5h5M4 20l6-6M10 19v-5H5',
		up: 'M6 15l6-6 6 6',
		down: 'M6 9l6 6 6-6',
		bug: 'M9 7a3 3 0 0 1 6 0M8 9h8v5a4 4 0 0 1-8 0zM12 11v7M4 10l4 1M20 10l-4 1M4 18l4-2M20 18l-4-2M5 14h3M19 14h-3',
		mail: 'M5 5h14a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zM3.5 7.5L12 13l8.5-5.5',
		warning: 'M12 4L2.5 20h19zM12 10v4.5M12 17.2h.01',
		log: 'M6 3h9l4 4v14H6zM15 3v4h4M9 11h7M9 14.5h7M9 18h4'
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
	stroke-width={name === 'grip' ? 3.4 : 2}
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
