import { redirect } from '@sveltejs/kit';
import { api, type ServerLog, type SystemInfo } from '#lib/api.js';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ fetch, parent }) => {
	// Das Protokoll sehen nur Admins
	const { user } = await parent();
	if (!user?.roles.includes('Admin')) redirect(307, '/');
	const [info, log] = await Promise.all([
		api<SystemInfo>('/api/system/info', { fetch }),
		api<ServerLog>('/api/system/log', { fetch })
	]);
	return { info, log };
};
