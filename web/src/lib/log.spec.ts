import { describe, expect, it } from 'vitest';
import type { LogEntry } from './api.js';
import { filterLog, mergeLog, shortCategory } from './log.js';

const entry = (id: number, level: LogEntry['level'], message: string): LogEntry => ({
	id,
	time: '2026-12-23T09:00:00Z',
	level,
	category: 'LittleSister.Infrastructure.Recording.CameraRecorder',
	message
});

describe('log', () => {
	const entries = [
		entry(1, 'Debug', 'ffmpeg Garten: frame=1'),
		entry(2, 'Information', 'Aufnahme Garten gestartet'),
		entry(3, 'Warning', 'Kamera Hof nicht erreichbar'),
		entry(4, 'Critical', 'Datenbank kaputt')
	];

	it('filtert nach Stufe', () => {
		expect(filterLog(entries, 'all', '').map((e) => e.id)).toEqual([1, 2, 3, 4]);
		expect(filterLog(entries, 'warning', '').map((e) => e.id)).toEqual([3, 4]);
		expect(filterLog(entries, 'error', '').map((e) => e.id)).toEqual([4]);
	});

	it('sucht in Nachricht und Quelle', () => {
		expect(filterLog(entries, 'all', 'garten').map((e) => e.id)).toEqual([1, 2]);
		expect(filterLog(entries, 'warning', 'recorder').map((e) => e.id)).toEqual([3, 4]);
	});

	it('hängt nur neue Einträge an und kürzt auf die Höchstzahl', () => {
		const merged = mergeLog(entries.slice(0, 2), entries.slice(1), 3);
		expect(merged.map((e) => e.id)).toEqual([2, 3, 4]);
	});

	it('kürzt die Quelle auf den Klassennamen', () => {
		expect(shortCategory('LittleSister.Infrastructure.Recording.CameraRecorder')).toBe(
			'CameraRecorder'
		);
		expect(shortCategory('Program')).toBe('Program');
	});
});
