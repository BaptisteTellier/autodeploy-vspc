/**
 * Copyright © Veeam Software Group GmbH.
 */

// NOTICE: This file contains code generated or modified with AI assistance.

import { loadPluginLocale } from '@veeam-vspc/shared/vspc/helpers';

import resourcesToBackend from 'i18next-resources-to-backend';
import HttpApi, { type HttpBackendOptions } from 'i18next-http-backend';
import { initReactI18next } from 'react-i18next';

import type { i18n as I18nType } from 'i18next';

export const defaultNS = 'other';

export const configurateI18nextConfig = (i18n: I18nType) => {
    const isDevelopment = process.env.NODE_ENV === 'development';

    return async () => {
        if (isDevelopment) {
            const mod = await import('i18next-hmr/plugin');
            await i18n
                .use(HttpApi)
                .use(
                    new mod.HMRPlugin({
                        vite: {
                            client: true,
                        },
                    }),
                )
                .use(initReactI18next)
                .init<HttpBackendOptions>({
                    lng: 'en',
                    fallbackLng: 'en',
                    defaultNS,
                    ns: [defaultNS],
                    interpolation: {
                        escapeValue: false, // react already safes from xss
                    },
                    backend: {
                        loadPath: '/src/configs/languages/locales/{{lng}}/{{ns}}.json',
                        requestOptions: {
                            cache: 'no-cache',
                        },
                    },
                });
        } else {
            await i18n
                .use(resourcesToBackend(loadPluginLocale))
                .use(initReactI18next)
                .init<HttpBackendOptions>({
                    lng: 'en',
                    fallbackLng: 'en',
                    defaultNS: defaultNS,
                    ns: [defaultNS],
                    interpolation: {
                        escapeValue: false, // react already safes from xss
                    },
                });
        }

        return i18n;
    };
};
