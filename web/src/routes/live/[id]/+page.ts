import { redirect } from '@sveltejs/kit';
import { api, ApiError, type Camera, type LiveState } from '#lib/api.js';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ fetch, parent, params }) => {
	await parent();
	const [camera, live] = await Promise.all([
		api<Camera>(`/api/cameras/${params.id}`, { fetch }).catch((e) => {
			// Gelöscht oder nicht (mehr) freigegeben: zurück zur Übersicht
			if (e instanceof ApiError && e.status === 404) redirect(307, '/');
			throw e;
		}),
		api<LiveState>('/api/live', { fetch })
	]);
	return { camera, live };
};
