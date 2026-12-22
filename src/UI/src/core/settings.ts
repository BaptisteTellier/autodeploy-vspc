/**
 * What the plugin shows (src/Service/Api/SettingsApi.cs), chosen on the Getting Started page. The plugin window
 * reads it here; the portal's own menu follows it through ui-script/portal-menu.js.
 */
import { makeAutoObservable, runInAction } from 'mobx';

import { call } from './api';

import type { Transport } from './api';

export interface PluginSettings {
    seedIso: boolean;
    seedIsoInMenu: boolean;
    deployments: boolean;
    deploymentsInMenu: boolean;
    management: boolean;
    managementInMenu: boolean;
}

const everything: PluginSettings = {
    seedIso: true, seedIsoInMenu: true, deployments: true, deploymentsInMenu: true, management: true, managementInMenu: true,
};

/** Read by ui-script/portal-menu.js in the portal's page: it hides the entries of the menu that are turned off. */
const tellPortalMenu = (value: PluginSettings): void => {
    try {
        localStorage.setItem('autodeploy.portal-menu', JSON.stringify({
            seedIso: value.seedIso && value.seedIsoInMenu,
            deployments: value.deployments && value.deploymentsInMenu,
            management: value.management && value.managementInMenu,
            at: Date.now(),
        }));
    } catch {
        // Storage is off: the menu shows every entry.
    }
};

class SettingsStore {
    /** Null until the first answer. */
    value: PluginSettings | null = null;

    constructor() {
        makeAutoObservable(this);
    }

    /** Shows everything when the settings cannot be read: a page is never lost for that. */
    async load(transport: Transport): Promise<void> {
        const value = await call<PluginSettings>(transport, '/settings/get', {}, true)
            .then((read) => { tellPortalMenu(read); return read; })
            .catch(() => everything);
        runInAction(() => { this.value = value; });
    }

    async save(transport: Transport, value: PluginSettings): Promise<void> {
        const saved = await call<PluginSettings>(transport, '/settings/save', value, true);
        tellPortalMenu(saved);
        runInAction(() => { this.value = saved; });
    }
}

export const settingsStore = new SettingsStore();
