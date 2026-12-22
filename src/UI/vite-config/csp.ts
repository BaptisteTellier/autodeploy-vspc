/**
 * Copyright © Veeam Software Group GmbH.
 */

// NOTICE: This file contains code generated or modified with AI assistance.

import type { Plugin } from 'vite';
import csp from 'vite-plugin-csp-guard';

type CSPPolicy = NonNullable<Parameters<typeof csp>[0]>['policy'];

// The policy goes into a <meta> tag of index.html, and the browser enforces it in the iframe of the plugin.
// VSPC 9.4 does not merge it into the header of the portal (the middleware that does is switched off), but
// a build that turns it on would, and a wider policy here would then widen the policy of the whole portal.
// Change this list only when you must, and name the host you add as narrowly as you can.
const DEFAULT_CSP_POLICY: CSPPolicy = {
    'default-src': ["'self'"],
    'connect-src': ["'self'"],
    'script-src': ["'self'"],
    'style-src': ["'self'", "'unsafe-inline'"],
    'object-src': ["'none'"],
    'base-uri': ["'self'"],
    'img-src': ["'self'", 'blob:', 'data:'],
    'font-src': ["'self'", 'data:'],
};

export const cspPlugin = (policy: CSPPolicy = DEFAULT_CSP_POLICY): Plugin =>
    csp({
        policy,
        build: { override: true },
    }) as Plugin;
