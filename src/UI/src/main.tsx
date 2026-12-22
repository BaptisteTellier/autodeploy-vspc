/**
 * Copyright © Veeam Software Group GmbH.
 */

// NOTICE: This file contains code generated or modified with AI assistance.

import { configureUnsupportedBrowser } from '@veeam/unsupported-browser';
import '@veeam-vspc/shared/styles';
import { AppRoot, startApp, VspcAppContainer } from '@veeam-vspc/shared/components';
import { ExternalPluginCoreModule } from '@veeam-vspc/shared/vspc/core-modules';
import { createRoot } from 'react-dom/client';

import type { AppRootProps } from '@veeam-vspc/shared/components';

import { coreModuleConfig } from '#/configs/core-module-config';

configureUnsupportedBrowser({});

const props: AppRootProps<ExternalPluginCoreModule> = {
    coreModule: new ExternalPluginCoreModule(coreModuleConfig),
};

startApp(
    {
        companyPrefix: coreModuleConfig.companyPrefix,
        tokenManagerService: props.coreModule.tokenManagerService,
    },
    () => {
        const container = document.getElementById('root') as HTMLElement;
        const root = createRoot(container);

        root.render(
            <AppRoot {...props}>
                <VspcAppContainer />
            </AppRoot>,
        );
    },
);
