import { redirect } from '@sveltejs/kit';
import { api, type Camera, type UserInfo } from '#lib/api.js';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ fetch, parent }) => {
	// Betrachter sehen die Benutzerverwaltung nicht
	const { user } = await parent();
	if (!user?.roles.includes('Admin')) redirect(307, '/');
	const [users, cameras] = await Promise.all([
		api<UserInfo[]>('/api/users', { fetch }),
		api<Camera[]>('/api/cameras', { fetch })
	]);
	return { users, cameras };
};
