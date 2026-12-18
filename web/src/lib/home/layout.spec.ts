import { describe, expect, it } from 'vitest';
import type { Camera } from '#lib/api.js';
import { moveTile, sections, stepTile, toDraft, toInput, type DraftTile } from './layout.js';

const tile = (cameraId: string, group: string | null = null): DraftTile => ({
	cameraId,
	group,
	size: 'Normal',
	hidden: false
});
const ids = (tiles: DraftTile[]) => tiles.map((t) => `${t.cameraId}:${t.group ?? '-'}`).join(' ');

describe('Anordnung der Startansicht', () => {
	it('übernimmt Gruppe, Größe und Ausblenden; unbekannte Gruppe zählt als ohne Gruppe', () => {
		const cameras = [
			{ id: 'a', groupId: 'g1', tileSize: 'Large', hiddenOnHome: false },
			{ id: 'b', groupId: 'weg', tileSize: 'Normal', hiddenOnHome: true }
		] as Camera[];
		const draft = toDraft({ columns: 3, groups: [{ id: 'g1', name: 'Draußen' }] }, cameras);
		expect(draft.tiles).toEqual([
			{ cameraId: 'a', group: 'g1', size: 'Large', hidden: false },
			{ cameraId: 'b', group: null, size: 'Normal', hidden: true }
		]);
	});

	it('teilt in Abschnitte, ohne Gruppe zuletzt, leere nur auf Wunsch', () => {
		const groups = [
			{ key: 'g1', id: 'g1', name: 'Draußen' },
			{ key: 'g2', id: 'g2', name: 'Leer' }
		];
		const tiles = [tile('a'), tile('b', 'g1')];
		expect(sections(groups, tiles).map((s) => s.group?.key ?? '-')).toEqual(['g1', '-']);
		expect(sections(groups, tiles, { keepEmpty: true }).map((s) => s.tiles.length)).toEqual([
			1, 0, 1
		]);
	});

	it('verschiebt vor eine Kachel, ans Ende einer Gruppe und in eine leere Gruppe', () => {
		const tiles = [tile('a', 'g1'), tile('b', 'g1'), tile('c')];
		expect(ids(moveTile(tiles, 'c', 'g1', 'a'))).toBe('c:g1 a:g1 b:g1');
		expect(ids(moveTile(tiles, 'a', 'g1', null))).toBe('b:g1 a:g1 c:-');
		expect(ids(moveTile(tiles, 'a', 'g2', null))).toBe('b:g1 c:- a:g2');
		// Keine Änderung: dieselbe Liste
		expect(moveTile(tiles, 'a', 'g1', 'b')).toBe(tiles);
	});

	it('Pfeiltasten bleiben innerhalb der Gruppe', () => {
		const tiles = [tile('a', 'g1'), tile('x'), tile('b', 'g1')];
		expect(ids(stepTile(tiles, 'a', 1))).toBe('x:- b:g1 a:g1');
		expect(ids(stepTile(tiles, 'b', -1))).toBe('b:g1 a:g1 x:-');
		expect(stepTile(tiles, 'a', -1)).toBe(tiles);
	});

	it('baut den Speicher-Body mit Gruppenpositionen', () => {
		const body = toInput({
			columns: 2,
			groups: [
				{ key: 'g1', id: 'g1', name: ' Draußen ' },
				{ key: 'new-1', id: null, name: 'Innen' }
			],
			tiles: [tile('a', 'new-1'), tile('b')]
		});
		expect(body.groups).toEqual([
			{ id: 'g1', name: 'Draußen' },
			{ id: null, name: 'Innen' }
		]);
		expect(body.tiles.map((t) => t.group)).toEqual([1, null]);
	});
});
