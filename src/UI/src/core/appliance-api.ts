/**
 * Appliance Management (src/Service/Api/ApplianceApi.cs): the Host Management API of the Veeam appliances (13.2 and
 * later, port 10443), called by the service with the key of each appliance. The key never comes to the browser.
 */
import { call, downloadFile } from './api';

import type { Tenant, Transport } from './api';

export interface Appliance {
    id: string;
    name: string;
    address: string;
    role: string;
    tenant: Tenant | null;
    deploymentId: string | null;
    key: 'build' | 'pasted' | 'none';
}

export interface StorageItem {
    name: string;
    displayName: string;
    totalSizeBytes: number;
    usedSizeBytes: number;
    mountPoints: string[] | null;
    childItems: StorageItem[] | null;
}

export interface Bundle { id: string; status: string; fileSize: number; finishTimeUtc: number; errorMessage: string; }

/** What the appliance answered, by part; a part that failed is missing and has its reason in `errors`. */
export interface HostData {
    appliance?: { hostName: string; productName: string; productVersion: string; applianceType: string; isSecurityOfficerEnabled: boolean; } | null;
    resources?: { cpuCount: number; cpuTotalUsage: number; totalRam: number; freeRam: number; loadAverage1Min: number; } | null;
    volumes?: Array<{ name: string; description: string; storageGroupItems: StorageItem[] | null; }> | null;
    time?: { unixtimeUtc: number; timezone: string; } | null;
    ntp?: { servers: Array<{ server: string; }> | null; } | null;
    key?: { name: string; expiresUtcUnix: number; permission: { scopes: string[] | null; } | null; } | null;
    passwordAge?: { maxAgeDays: number; } | null;
    syslog?: { status: string; } | null;
    nodeExporter?: { status: string; } | null;
    services?: { results: Array<{ name: string; description: string; activity: string; }> | null; } | null;
    events?: { results: Array<{ seqNum: number; timestampUtc: number; userName: string; description: string; severity: string; }> | null; } | null;
    bundles?: Bundle[] | null;
    hardware?: { state: string; endTime: number; errorMessage: string; } | null;
}

export interface HostAnswer { data: HostData; errors: Partial<Record<keyof HostData, string>>; }

export type HostAction = 'ntp' | 'ntp-sync' | 'timezone' | 'password-age' | 'rescan' | 'bundle' | 'bundle-delete' | 'hardware' | 'reboot' | 'shutdown';

const post = <R>(t: Transport, path: string, data: object = {}) => call<R>(t, `/appliances${path}`, data, true);

export const applianceApi = {
    list: (t: Transport) => post<Appliance[]>(t, '/list'),
    summary: (t: Transport, id: string) => post<HostAnswer>(t, '/summary', { id }),
    get: (t: Transport, id: string) => post<HostAnswer>(t, '/get', { id }),
    timezones: (t: Transport, id: string) => post<string[]>(t, '/timezones', { id }),
    act: (t: Transport, id: string, action: HostAction, value?: string, confirm?: string) => post<{ done: string; }>(t, '/action', { id, action, value, confirm }),
    add: (t: Transport, body: { name: string; address: string; key: string; tenantUid: string; }) => post<Appliance>(t, '/add', body),
    remove: (t: Transport, id: string) => post<unknown>(t, '/remove', { id }),
    saveKey: (t: Transport, id: string, key: string) => post<unknown>(t, '/key', { id, key }),
    forgetKey: (t: Transport, id: string) => post<unknown>(t, '/key/forget', { id }),
    download: (f: unknown, id: string, bundle?: string) => downloadFile(f, '/appliances/download', { id, bundle }),
};

const flat = (items: StorageItem[] | null | undefined): StorageItem[] => (items ?? []).flatMap(i => [i, ...flat(i.childItems)]);

/** The volumes that say how full they are, the fullest first. */
export const volumesOf = (data: HostData): Array<{ name: string; used: number; total: number; percent: number; }> => (data.volumes ?? [])
    .flatMap(g => flat(g.storageGroupItems))
    .filter(v => v.totalSizeBytes > 0 && v.usedSizeBytes > 0)
    .map(v => ({
        name: v.mountPoints?.[0] || v.displayName || v.name, used: v.usedSizeBytes, total: v.totalSizeBytes, percent: Math.round((v.usedSizeBytes / v.totalSizeBytes) * 100),
    }))
    .sort((a, b) => b.percent - a.percent);

/** An IPv6 address needs brackets in a link. */
const host = (address: string) => (address.includes(':') ? `[${address}]` : address);
export const swaggerUrl = (address: string) => `https://${host(address)}:9419/swagger/index.html`;
export const hostUiUrl = (address: string) => `https://${host(address)}:10443/`;
