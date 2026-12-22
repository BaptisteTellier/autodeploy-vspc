/**
 * Copyright © Veeam Software Group GmbH.
 */

// NOTICE: This file contains code generated or modified with AI assistance.

export const defaultVitestConfig = {
    dangerouslyIgnoreUnhandledErrors: true,
    environment: 'jsdom',
    globals: true,
    setupFiles: './test-helpers/vitest-setup.js',
    server: {
        deps: {
            fallbackCJS: true,
            inline: ['@veeam'],
        },
    },
};
