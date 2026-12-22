import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { forgetMse, preferMseFor, prefersMse, rememberMse } from './preferred-mode.js';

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

	it('vergisst MSE wieder', () => {
		rememberMse(1000);
		forgetMse();
		expect(prefersMse(1000)).toBe(false);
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
