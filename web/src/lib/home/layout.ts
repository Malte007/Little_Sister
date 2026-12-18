// Anordnung der Startansicht: Gruppen, Reihenfolge, Größe und Ausblenden der Kacheln.
// Reine Funktionen, damit Ziehen und Speichern ohne Oberfläche testbar sind.
import type { Camera } from '#lib/api.js';

export type TileSize = 'Normal' | 'Large';

/** Spalten der Startansicht; 0 = automatisch nach Fensterbreite. */
export const columnChoices = [0, 2, 3, 4] as const;

/** Gespeicherte Anordnung, wie sie GET /api/layout liefert. */
export interface Layout {
	columns: number;
	groups: { id: string; name: string }[];
}

/** Gruppe beim Bearbeiten; key = id oder vorläufiger Schlüssel einer neuen Gruppe. */
export interface DraftGroup {
	key: string;
	id: string | null;
	name: string;
}

export interface DraftTile {
	cameraId: string;
	/** Schlüssel der Gruppe; null = ohne Gruppe. */
	group: string | null;
	size: TileSize;
	hidden: boolean;
}

/** Arbeitskopie im Modus „Anordnen“; Kacheln in Anzeigereihenfolge. */
export interface Draft {
	columns: number;
	groups: DraftGroup[];
	tiles: DraftTile[];
}

/** Abschnitt der Startansicht: eine Gruppe (oder „ohne Gruppe“) mit ihren Kacheln. */
export interface Section<T> {
	group: DraftGroup | null;
	tiles: T[];
}

/** Arbeitskopie aus der gespeicherten Anordnung und der (bereits sortierten) Kameraliste. */
export function toDraft(layout: Layout, cameras: Camera[]): Draft {
	const known = new Set(layout.groups.map((g) => g.id));
	return {
		columns: layout.columns,
		groups: layout.groups.map((g) => ({ key: g.id, id: g.id, name: g.name })),
		tiles: cameras.map((c) => ({
			cameraId: c.id,
			group: c.groupId && known.has(c.groupId) ? c.groupId : null,
			size: c.tileSize === 'Large' ? 'Large' : 'Normal',
			hidden: c.hiddenOnHome
		}))
	};
}

/** Teilt die Kacheln in Abschnitte: Gruppen in ihrer Reihenfolge, Kacheln ohne Gruppe zuletzt. */
export function sections<T extends { group: string | null }>(
	groups: DraftGroup[],
	tiles: T[],
	options: { keepEmpty?: boolean } = {}
): Section<T>[] {
	const result: Section<T>[] = groups.map((group) => ({
		group,
		tiles: tiles.filter((t) => t.group === group.key)
	}));
	const keys = new Set(groups.map((g) => g.key));
	result.push({ group: null, tiles: tiles.filter((t) => t.group === null || !keys.has(t.group)) });
	return options.keepEmpty ? result : result.filter((s) => s.tiles.length > 0);
}

/**
 * Verschiebt eine Kachel in eine Gruppe, vor die Kachel beforeId (null = ans Ende der Gruppe).
 * Liefert dieselbe Liste zurück, wenn sich nichts ändert (verhindert Flackern beim Ziehen).
 */
export function moveTile(
	tiles: DraftTile[],
	cameraId: string,
	group: string | null,
	beforeId: string | null
): DraftTile[] {
	const tile = tiles.find((t) => t.cameraId === cameraId);
	if (!tile || beforeId === cameraId) return tiles;
	const rest = tiles.filter((t) => t.cameraId !== cameraId);
	const moved = { ...tile, group };
	let index = beforeId ? rest.findIndex((t) => t.cameraId === beforeId) : -1;
	if (index < 0) {
		// Hinter die letzte Kachel der Zielgruppe, sonst ganz ans Ende
		const last = rest.findLastIndex((t) => t.group === group);
		index = last < 0 ? rest.length : last + 1;
	}
	const result = [...rest.slice(0, index), moved, ...rest.slice(index)];
	const same = result.every(
		(t, i) => t.cameraId === tiles[i].cameraId && t.group === tiles[i].group
	);
	return same ? tiles : result;
}

/** Verschiebt eine Kachel innerhalb ihrer Gruppe um eine Stelle (Tastatur, Pfeile). */
export function stepTile(tiles: DraftTile[], cameraId: string, step: -1 | 1): DraftTile[] {
	const tile = tiles.find((t) => t.cameraId === cameraId);
	if (!tile) return tiles;
	const mates = tiles.filter((t) => t.group === tile.group);
	const position = mates.indexOf(tile) + step;
	if (position < 0 || position >= mates.length) return tiles;
	// Vor den Nachbarn bzw. hinter ihn (= vor dessen Nachfolger)
	const before = step < 0 ? mates[position].cameraId : (mates[position + 1]?.cameraId ?? null);
	return moveTile(tiles, cameraId, tile.group, before);
}

/** Body für PUT /api/layout: Gruppen per Position, Kacheln in Reihenfolge. */
export function toInput(draft: Draft) {
	const index = new Map(draft.groups.map((g, i) => [g.key, i]));
	return {
		columns: draft.columns,
		groups: draft.groups.map((g) => ({ id: g.id, name: g.name.trim() })),
		tiles: draft.tiles.map((t) => ({
			cameraId: t.cameraId,
			group: t.group === null ? null : (index.get(t.group) ?? null),
			size: t.size,
			hidden: t.hidden
		}))
	};
}
