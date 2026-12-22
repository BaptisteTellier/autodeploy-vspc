/**
 * Copyright © Veeam Software Group GmbH.
 */

// NOTICE: This file contains code generated or modified with AI assistance.

/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import path from 'path';
import { i18nextHMRPlugin } from 'i18next-hmr/vite';
import { readFileSync } from 'fs';
import { viteStaticCopy } from 'vite-plugin-static-copy';
import { cspPlugin } from './vite-config/csp';
import { defaultVitestConfig } from './vitest.config.shared';

const pkg = JSON.parse(readFileSync(path.join(__dirname, './package.json'), 'utf8')) as { version: string };
const localesDir = path.resolve(__dirname, './src/configs/languages/locales').replace(/\\/g, '/');

// https://vite.dev/config/
export default defineConfig(({ mode }) => {
    const isProduction = mode === 'production';

    return {
        // A plugin is served from /plugins/{guid}/, a path only the host knows, so assets are
        // referenced relatively and there is no fixed mount to preserve.
        base: isProduction ? './' : '/',
        build: {
            // `build` is what `files` in package.json publishes; the plugin's pack step copies
            // what it needs out of it.
            outDir: 'build',
            assetsInlineLimit: () => false,
            license: true,
        },
        define: {
            'process.env.VERSION': JSON.stringify(pkg.version),
            // Deliberately empty: PUBLIC_URL is the escape hatch for the legacy fixed mounts, and
            // setting it here would pin the bundle to one guid spelling. With it unset, shared's
            // appMountPath derives the mount from the URL this module was served from, so the same
            // bundle works wherever the host puts it.
            'process.env.PUBLIC_URL': JSON.stringify(''),
        },
        plugins: [
            react(),
            viteStaticCopy({
                targets: [{ src: 'src/configs/languages/locales/**', dest: 'static/locales/predefined', rename: { stripBase: 4 } }],
            }),
            cspPlugin(),
            !isProduction && i18nextHMRPlugin({ localesDir }),
        ],
        test: defaultVitestConfig,
    };
});
