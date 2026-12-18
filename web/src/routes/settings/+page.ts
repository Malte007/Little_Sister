import { redirect } from '@sveltejs/kit';
import type { PageLoad } from './$types';

// Erste (und bisher einzige) Einstellungsseite ist die KI-Erkennung
export const load: PageLoad = () => {
	redirect(307, '/settings/ai');
};
