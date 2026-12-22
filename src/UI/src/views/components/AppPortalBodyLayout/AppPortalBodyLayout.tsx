/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect } from 'react';
import { Outlet } from 'react-router-dom';
import { GoBackButton } from '@veeam/components';
import { PortalBodyLayout, useGlobalAppData, useGlobalContext, useGlobalServices } from '@veeam-vspc/shared/components';
import { useTranslation } from 'react-i18next';
import { observer } from 'mobx-react-lite';

import type { VspcAppRouteItem } from '@veeam-vspc/shared/components';
import { NavigationMenuState } from '@veeam-vspc/shared/vspc/enums';

import { RoutePaths } from '#/configs/enums';
import { settingsStore } from '#/core/settings';

import type { PluginSettings } from '#/core/settings';

/** The features the administrator hides leave the menu. Their pages still answer at their address. */
const isShown = (path: string | undefined, settings: PluginSettings | null): boolean =>
    path === RoutePaths.GettingStarted
    || path === RoutePaths.About
    || (path === RoutePaths.Builds && !!settings?.seedIso)
    || (path === RoutePaths.Deployments && !!settings?.deployments)
    || (path === RoutePaths.Management && !!settings?.management);

export interface AppPortalBodyLayoutProps {
    currentPath?: string;
    items: VspcAppRouteItem[];
}

export const AppPortalBodyLayout: React.FC<AppPortalBodyLayoutProps> = observer(({ currentPath = '', items }) => {
    const { t } = useTranslation();
    const globalAppData = useGlobalAppData();
    const { getLoginPath } = useGlobalContext();
    const { transportService } = useGlobalServices();
    const settings = settingsStore.value;

    useEffect(() => { void settingsStore.load(transportService as any); }, []);

    return (
        <PortalBodyLayout
            currentPath={currentPath}
            items={items.filter(item => isShown(item.path, settings))}
            portalSideMenuProps={{
                renderHeader: () => (
                    <GoBackButton
                        text={t($ => $.GO_BACK)}
                        compact={globalAppData.navigationMenuState === NavigationMenuState.Collapsed}
                        onClick={event => {
                            event.preventDefault();
                            window.location.assign(getLoginPath());
                        }}
                    />
                ),
            }}
        >
            <Outlet key={currentPath} />
        </PortalBodyLayout>
    );
});
