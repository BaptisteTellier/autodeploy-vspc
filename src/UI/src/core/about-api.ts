/** The About page (src/Service/Api/AboutApi.cs). */
import { call } from './api';

import type { Transport } from './api';

export interface UpdateCheck {
    version: string;
    latest: string;
    newer: boolean;
}

export const REPOSITORY = 'https://github.com/BaptisteTellier/autodeploy-vspc';

export const releaseUrl = (version: string): string => `${REPOSITORY}/releases/tag/v${encodeURIComponent(version)}`;

export const aboutApi = {
    get: (t: Transport) => call<{ version: string; }>(t, '/about/get', {}, true),
    /** The service asks GitHub: the policy of the portal's page lets the browser call VSPC only. */
    check: (t: Transport) => call<UpdateCheck>(t, '/about/check', {}, true),
};
