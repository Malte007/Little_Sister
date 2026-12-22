import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
	preferMseFor,
	prefersMse,
	rememberMse,
	stallWindow,
	StallCounter
} from './preferred-mode.js';

describe('Bevorzugtes Live-Verfahren', () => {
	beforeEach(() => {
		const data = new Map<string, string>();
		vi.stubGlobal('localStorage', {
			getItem: (key: string) => data.get(key) ?? null,
			setItem: (key: string, value: string) => data.set(key, value),
			removeItem: (key: string) => data.delete(key)
		});
	});
	afterEach(() => vi.unstubAllGlobals());

	it('beginnt ohne Vorwissen mit WebRTC', () => {
		expect(prefersMse()).toBe(false);
	});

	it('merkt sich MSE, probiert WebRTC aber nach einem Tag wieder', () => {
		rememberMse(1000);
		expect(prefersMse(1000)).toBe(true);
		expect(prefersMse(1000 + preferMseFor - 1)).toBe(true);
		expect(prefersMse(1000 + preferMseFor)).toBe(false);
	});

	it('kommt ohne localStorage aus', () => {
		vi.stubGlobal('localStorage', {
			getItem: () => {
				throw new Error('gesperrt');
			},
			setItem: () => {
				throw new Error('gesperrt');
			}
		});
		rememberMse();
		expect(prefersMse()).toBe(false);
	});
});

describe('Aussetzer von WebRTC', () => {
	it('meldet erst gehäufte Aussetzer', () => {
		const stalls = new StallCounter();
		expect(stalls.add(0)).toBe(false);
		expect(stalls.add(10_000)).toBe(false);
		expect(stalls.add(20_000)).toBe(true);
	});

	it('vergisst alte Aussetzer', () => {
		const stalls = new StallCounter();
		stalls.add(0);
		stalls.add(1000);
		expect(stalls.add(stallWindow + 2000)).toBe(false);
	});

	it('fängt nach dem Zurücksetzen neu an', () => {
		const stalls = new StallCounter();
		stalls.add(0);
		stalls.add(1000);
		stalls.reset();
		expect(stalls.add(2000)).toBe(false);
	});
});
