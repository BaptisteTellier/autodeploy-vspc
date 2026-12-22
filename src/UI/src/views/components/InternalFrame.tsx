import React, { useEffect } from 'react';
import { AppLayoutBody, PageTitle } from '@veeam/components';
import { useGlobalServices } from '@veeam-vspc/shared/components';

import { settingsStore } from '#/core/settings';

/** A page in a frame of the portal: the portal draws the header and the menu, the page its title. */
export const InternalFrame: React.FC<{ title: string; children: React.ReactElement }> = ({ title, children }) => {
    const { transportService } = useGlobalServices();
    // The portal's menu around this frame follows the settings read here.
    useEffect(() => { void settingsStore.load(transportService as any); }, []);
    return (
        <div style={{ height: '100%', overflowY: 'auto' }}>
            <AppLayoutBody pageTitle={<PageTitle title={title} />}>{children}</AppLayoutBody>
        </div>
    );
};
