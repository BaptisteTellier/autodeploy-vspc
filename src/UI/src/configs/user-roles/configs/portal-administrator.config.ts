/**
 * Copyright © Veeam Software Group GmbH.
 */

// NOTICE: This file contains code generated or modified with AI assistance.

import { UserRole } from '@veeam-vspc/shared/vspc/models/web-ui';

import type { UserConfigData } from '@veeam-vspc/shared/vspc/core';

import { RouteIds } from '#/configs/enums';
import { AppPortalLayout } from '#/views/components';

import { allRoutes, pluginRoutes } from '../routes';

/**
 * The pages this role sees, which has to agree with `internals[].roles` in page-config.json, or the
 * menu shows an entry that leads nowhere. It also has to agree with the policy of the service, which
 * refuses the roles that are not allowed to administer a plugin.
 */
export const portalAdministratorConfig: UserConfigData<typeof UserRole.PortalAdministrator, any> = {
    role: UserRole.PortalAdministrator,
    routes: [
        {
            path: '',
            index: true,
            component: AppPortalLayout,
            items: pluginRoutes,
        },
        // The pages the portal shows in frames of its own Home menu: beside the layout, because the portal
        // draws the header and the menu around them.
        allRoutes[RouteIds.InternalBuilds],
        allRoutes[RouteIds.InternalDeployments],
        allRoutes[RouteIds.InternalManagement],
    ],
    sections: [],
};
