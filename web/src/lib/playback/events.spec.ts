import { describe, expect, it } from 'vitest';
import {
	collectEvents,
	eventGroup,
	filterEvents,
	formatDuration,
	lastDays,
	presentGroups
} from './events';

describe('Ereignisliste', () => {
	it('ordnet Objekte der wichtigsten Gruppe zu', () => {
		expect(eventGroup(['car', 'person'])).toBe('persons');
		expect(eventGroup(['dog', 'truck'])).toBe('vehicles');
		expect(eventGroup(['cat'])).toBe('animals');
		expect(eventGroup([])).toBe('motion');
	});

	it('sammelt alle Kameras, neueste zuerst, und filtert nach Gruppe', () => {
		const events = collectEvents([
			[{ start: 1000, end: 2000, objects: ['person'] }],
			[
				{ start: 3000, end: 4000, objects: ['car', 'person'] },
				{ start: 500, end: 600, objects: [] }
			]
		]);
		expect(events.map((e) => e.start)).toEqual([3000, 1000, 500]);
		expect(events[0].lane).toBe(1);
		expect(filterEvents(events, 'vehicles').map((e) => e.start)).toEqual([3000]);
		expect(filterEvents(events, 'persons')).toHaveLength(2);
		expect(filterEvents(events, null)).toHaveLength(3);
		expect(presentGroups(events)).toEqual(['persons', 'vehicles', 'motion']);
	});

	it('formatiert Dauern lesbar', () => {
		expect(formatDuration(45_000)).toBe('45 s');
		expect(formatDuration(125_000)).toBe('2 min 5 s');
		expect(formatDuration(120_000)).toBe('2 min');
		expect(formatDuration(3_780_000)).toBe('1 h 3 min');
	});

	it('liefert die letzten Tage bis heute, auch über Monatsgrenzen', () => {
		expect(lastDays('2026-12-02', 3)).toEqual(['2026-11-30', '2026-12-01', '2026-12-02']);
	});
});
