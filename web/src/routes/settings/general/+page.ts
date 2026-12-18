import { redirect } from '@sveltejs/kit';
import { api, type SystemInfo } from '#lib/api.js';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ fetch, parent }) => {
	// Nur Admins ändern allgemeine Einstellungen
	const { user } = await parent();
	if (!user?.roles.includes('Admin')) redirect(307, '/');
	return { info: await api<SystemInfo>('/api/system/info', { fetch }) };
};
