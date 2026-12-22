import { BookOpen, BookOpenFilled, InfoCircle, InfoCircleFilled, Widgets, List, ListFilled, PlayGear, PlayGearFilled } from '@veeam/icons';
import { RouteLevels } from '@veeam-vspc/shared/vspc/stores';

import type { VspcAppRouteItem } from '@veeam-vspc/shared/components';

import type { TemplateLang } from '#/configs/languages';

import { RouteIds, RoutePaths } from '#/configs/enums';
import { AboutPage } from '#/views/pages/AboutPage';
import { BuildsPage } from '#/views/pages/BuildsPage';
import { DeploymentsPage } from '#/views/pages/DeploymentsPage';
import { GettingStartedPage } from '#/views/pages/GettingStartedPage';
import { ManagementPage } from '#/views/pages/ManagementPage';

export const allRoutes: Record<RouteIds, VspcAppRouteItem> = {
    [RouteIds.GettingStarted]: {
        path: RoutePaths.GettingStarted,
        exact: true,
        index: true,
        component: GettingStartedPage,
        navIcon: ({ active }) => (active ? <BookOpenFilled /> : <BookOpen />),
        level: RouteLevels.NavMenuItem,
        navNameKey: 'GETTING_STARTED' as TemplateLang['GETTING_STARTED'],
    },
    [RouteIds.Builds]: {
        path: RoutePaths.Builds,
        exact: true,
        component: BuildsPage,
        navIcon: ({ active }) => (active ? <ListFilled /> : <List />),
        level: RouteLevels.NavMenuItem,
        navNameKey: 'SEED_ISO_BUILDS' as TemplateLang['SEED_ISO_BUILDS'],
    },
    [RouteIds.Deployments]: {
        path: RoutePaths.Deployments,
        exact: true,
        component: DeploymentsPage,
        navIcon: ({ active }) => (active ? <PlayGearFilled /> : <PlayGear />),
        level: RouteLevels.NavMenuItem,
        navNameKey: 'DEPLOYMENTS' as TemplateLang['DEPLOYMENTS'],
    },
    [RouteIds.Management]: {
        path: RoutePaths.Management,
        exact: true,
        component: ManagementPage,
        navIcon: () => <Widgets />,
        level: RouteLevels.NavMenuItem,
        navNameKey: 'APPLIANCE_MANAGEMENT' as TemplateLang['APPLIANCE_MANAGEMENT'],
    },
    [RouteIds.About]: {
        path: RoutePaths.About,
        exact: true,
        component: AboutPage,
        navIcon: ({ active }) => (active ? <InfoCircleFilled /> : <InfoCircle />),
        level: RouteLevels.NavMenuItem,
        navNameKey: 'ABOUT' as TemplateLang['ABOUT'],
    },
    // The same pages in the portal's own menu. No `level`: the portal draws the menu around the frame,
    // and the page brings its own title.
    [RouteIds.InternalBuilds]: { path: RoutePaths.InternalBuilds, exact: true, component: () => <BuildsPage internal /> },
    [RouteIds.InternalDeployments]: { path: RoutePaths.InternalDeployments, exact: true, component: () => <DeploymentsPage internal /> },
    [RouteIds.InternalManagement]: { path: RoutePaths.InternalManagement, exact: true, component: () => <ManagementPage internal /> },
};

/** The pages of the plugin window, in menu order. */
export const pluginRoutes: VspcAppRouteItem[] = [allRoutes[RouteIds.GettingStarted], allRoutes[RouteIds.Builds], allRoutes[RouteIds.Deployments], allRoutes[RouteIds.Management], allRoutes[RouteIds.About]];
