import { redirect } from '@sveltejs/kit';
import { api, type UserInfo } from '#lib/api.js';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ fetch, parent }) => {
	const { user } = await parent();
	if (!user?.roles.includes('Admin')) redirect(307, '/cameras');
	// Für „Sichtbar für“; Admins sehen ohnehin alles
	const users = await api<UserInfo[]>('/api/users', { fetch });
	return { viewers: users.filter((u) => u.role === 'Viewer') };
};
