/** The path of each page below the folder of the plugin. */
export const RoutePaths = {
    GettingStarted: '',
    Builds: 'builds',
    Deployments: 'deployments',
    Management: 'management',
    About: 'about',
    // The pages the portal shows in its own Home menu, in a frame of /plugins/{guid}/<this path>. Each is
    // the `pagePath` of an entry in layout-config, and must stay unique among the plugins of the portal.
    InternalBuilds: 'autodeployBuilds',
    InternalDeployments: 'autodeployDeployments',
    InternalManagement: 'autodeployManagement',
} as const;
