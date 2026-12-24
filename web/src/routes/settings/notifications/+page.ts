import { api, type Camera, type MailServer, type MyMails } from '#lib/api.js';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ fetch, parent }) => {
	const { user } = await parent();
	const [mine, cameras, server] = await Promise.all([
		api<MyMails>('/api/notifications', { fetch }),
		api<Camera[]>('/api/cameras', { fetch }),
		// Mailserver und Versand stellt nur der Admin ein
		user?.roles.includes('Admin') ? api<MailServer>('/api/mail', { fetch }) : null
	]);
	return { mine, cameras, server };
};
