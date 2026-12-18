import { redirect } from '@sveltejs/kit';
import type { PageLoad } from './$types';

// Erste Einstellungsseite ist „Allgemein“
export const load: PageLoad = () => {
	redirect(307, '/settings/general');
};
