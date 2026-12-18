import { describe, expect, it } from 'vitest';
import { boxesAt, maxAge } from './detections.svelte.js';

const box = (label: string) => ({
	label,
	confidence: 0.9,
	x: 0,
	y: 0,
	width: 1,
	height: 1,
	counts: true
});
const frames = [
	{ time: 1000, boxes: [box('person')] },
	{ time: 1500, boxes: [box('car')] },
	{ time: 5000, boxes: [box('dog')] }
];

describe('boxesAt', () => {
	it('nimmt das letzte Bild vor der Position', () => {
		expect(boxesAt(frames, 1499)[0].label).toBe('person');
		expect(boxesAt(frames, 1500)[0].label).toBe('car');
	});

	it('zeigt nichts vor dem ersten Bild und nach maxAge', () => {
		expect(boxesAt(frames, 999)).toEqual([]);
		expect(boxesAt(frames, 1500 + maxAge + 1)).toEqual([]);
		expect(boxesAt([], 1000)).toEqual([]);
	});
});
