import { redirect } from '@sveltejs/kit';
import { api, type AiModel, type AiOverview, type Camera } from '#lib/api.js';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ fetch, parent }) => {
	// Nur Admins richten die KI ein
	const { user } = await parent();
	if (!user?.roles.includes('Admin')) redirect(307, '/');
	const [overview, models, cameras] = await Promise.all([
		api<AiOverview>('/api/ai', { fetch }),
		api<AiModel[]>('/api/ai/models', { fetch }),
		api<Camera[]>('/api/cameras', { fetch })
	]);
	return { overview, models, cameras };
};
