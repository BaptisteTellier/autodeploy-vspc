/**
 * Calls to the plugin service (src/Service/Api/SeedApi.cs). Every call is a POST through the portal's
 * transport, which owns the user's token; VSPC checks it and adds the user before it forwards the call.
 * A failed call rejects with the body of the answer, `{ errors: [{ message, code }] }`.
 */

import type { RequestSuccessResponse } from '@veeam-vspc/shared/vspc/interfaces';

import { appMountPath } from '@veeam-vspc/shared/vspc/helpers';

export type SeedConfig = Record<string, unknown>;

/** A VSPC tenant (company). */
export interface Tenant {
    uid: string;
    name: string;
}

export interface BuildInfo {
    id: string;
    createdAt: string;
    createdBy: string;
    createdByUid: string;
    hostname: string;
    applianceType: string;
    installMode: string;
    network: string;
    fileName: string;
    size: number;
    sha256: string;
    files: string[];
    warnings: string[];
    autodeployVersion: string;
    tenants: Tenant[];
    keepsSecrets?: boolean;
    /** The build's Backup Administrator without MFA (svc-vspc first), for the VSPC attachment; null when none. */
    attachUser?: string | null;
    /** External managers are enabled in the build (needed by the VSPC attachment). */
    externalManagers?: boolean;
    /** The build has the automation account that Appliance Management uses. */
    hostManagement?: boolean;
}

export interface SeedDefaults {
    autodeployVersion: string;
    applianceTypes: string[];
    retention: { maxBuilds: number; maxAgeDays: number; };
    config: SeedConfig;
}

export interface SeedSecrets {
    veeamAdminPassword: string;
    veeamAdminMfaSecretKey: string;
    veeamSoPassword: string;
    veeamSoMfaSecretKey: string;
    veeamSoRecoveryToken: string;
    password: string;
    mfaSecretKey: string;
    apiKey: string;
}

export interface ValidationResult {
    valid: boolean;
    error: string | null;
    fileName: string | null;
    network: string | null;
    warnings: string[];
}

export interface Transport {
    post<T, R>(url: string, data?: T, options?: Record<string, unknown>): Promise<R>;
}

interface FileTransport {
    downloadFileAjax<T>(url: string, data?: T, options?: Record<string, unknown>): Promise<unknown>;
}

/** The plugin's own API: below its mount, without the prefixes of the portal's APIs. */
const at = (path: string) => `${appMountPath}/api/v1${path}`;
const own = { skipBaseUrl: true, skipRestPrefix: true };

/** `quiet`: the caller shows the reason of a failure itself, so the portal shows no error dialog of its own. */
export const call = <R>(transport: Transport, path: string, data: object = {}, quiet = false): Promise<R> => transport
    .post<object, RequestSuccessResponse<R>>(at(path), data, { ...own, notShowDefaultError: quiet })
    .then(resp => resp.data);

export const seedApi = {
    defaults: (t: Transport) => call<SeedDefaults>(t, '/seed/defaults'),
    secrets: (t: Transport) => call<SeedSecrets>(t, '/seed/secrets'),
    validate: (t: Transport, config: SeedConfig) => call<ValidationResult>(t, '/seed/validate', { config }, true),
    /** The history, or only the builds of one tenant. */
    list: (t: Transport, tenantUid?: string) => call<BuildInfo[]>(t, '/builds/list', tenantUid ? { tenantUid } : {}),
    create: (t: Transport, config: SeedConfig, tenants: string[] = [], keepSecrets = false) =>
        call<BuildInfo>(t, '/builds/create', { config, tenants, keepSecrets }),
    tenants: (t: Transport) => call<Tenant[]>(t, '/tenants/list', {}, true),
    setTenants: (t: Transport, id: string, tenants: string[]) => call<BuildInfo>(t, '/builds/tenants', { id, tenants }, true),
    config: (t: Transport, id: string) => call<SeedConfig>(t, '/builds/config', { id }),
    remove: (t: Transport, id: string) => call<{ deleted: string; }>(t, '/builds/delete', { id }),
    download: (f: FileTransport, id: string) => f.downloadFileAjax(at('/builds/download'), { id }, own),
};

/** Asks the service for a file and saves it in the browser. */
export const downloadFile = (f: unknown, path: string, data: object) => (f as FileTransport).downloadFileAjax(at(path), data, own);

/** Saves text as a file in the browser (secrets sheet), without sending it anywhere. */
export const saveTextFile = (fileName: string, text: string): void => {
    const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
};

export const format = (template: string, ...values: Array<string | number>): string =>
    values.reduce<string>((text, value, i) => text.split(`{${i}}`).join(String(value)), template);
