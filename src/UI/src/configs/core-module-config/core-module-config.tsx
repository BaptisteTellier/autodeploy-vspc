/**
 * Copyright © Veeam Software Group GmbH.
 */

// NOTICE: This file contains code generated or modified with AI assistance.

import { CompanyPrefixes, VeeamVspcProductPrefixes, VspcAddonNames } from '@veeam-vspc/shared/vspc/enums';
import { getPortalHomeUrl } from '@veeam-vspc/shared/vspc/helpers';
import { UserRole } from '@veeam-vspc/shared/vspc/models/web-ui';
import { ICON_SIZES, Widgets } from '@veeam/icons';
import i18n from 'i18next';

import type { PluginCoreModuleConfig } from '@veeam-vspc/shared/vspc/core-modules';

import { configurateI18nextConfig } from '#/configs/languages/i18n';

/**
 * The portal's public REST API, not the plugin's: the shell signs in and reads settings through this transport,
 * and pointing it at the plugin's mount 404s all of that. There is no `baseUrl`: a plugin never calls the UI API.
 */
const restPrefix = '/api/v3';

export const coreModuleConfig: PluginCoreModuleConfig = {
    companyPrefix: CompanyPrefixes.VeeamVspc,

    // The value is a storage key: operators lose their saved grid layouts if it ever changes.
    productPrefix: VeeamVspcProductPrefixes.PluginTemplate,

    restPrefix,

    // The session belongs to the portal, not to this plugin: the token has to be read from where the
    // portal put it, or the plugin never sees that anyone is signed in.
    tokenManagerConfig: {
        companyPrefix: CompanyPrefixes.VeeamVspc,
    },

    // Back to the plugin list rather than the portal root: that is where an operator came from.
    getLoginPath: (returnUrl?: string) => getPortalHomeUrl('/config/plugins')(returnUrl),

    configuratorConfig: {
        allRolesPaths: {
            [UserRole.PortalAdministrator]: () =>
                import('../user-roles/configs/portal-administrator.config').then(file => file.portalAdministratorConfig),
        },
    },

    langConfig: {
        i18nPromise: configurateI18nextConfig(i18n),
    },

    defaultAppData: {
        portalLogo: <Widgets size={ICON_SIZES.xl} />,
        fixedPortalName: 'Autodeploy',
        defaultPortalName: 'Autodeploy',
    },

    addonsConfig: [VspcAddonNames.PortalFeatures],

    isDevPanelAllowedInDevMode: false,
};
