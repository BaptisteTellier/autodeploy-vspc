/**
 * Calls to the plugin's deployment API (src/Service/Api/DeployApi.cs). The service forwards the
 * hypervisor calls to the deployment engine (autodeploy-web) with an allow-listed set of fields.
 */

import { call as request } from './api';

import type { BuildInfo, Tenant, Transport } from './api';

export type Fields = Record<string, string>;

export interface DeployStatus {
    engine: 'NotInstalled' | 'Starting' | 'Running' | 'Restarting';
    engineError: string | null;
    attachAvailable: boolean;
    attachProblem: string | null;
}

export interface Connection {
    name: string;
    kind: string;
    provider: string;
    fields: Fields;
    checks?: Record<string, boolean>;
    saved?: string[];
    last_test?: string;
    last_test_ok?: boolean;
}

/** A backup server that standalone nodes can be added to. */
export interface Targets {
    /** Why VSPC did not give its backup servers. */
    problem: string | null;
    servers: Array<{ agentUid: string; name: string; version: string; organizationUid: string; tenant: string | null; }>;
    deployed: Array<{ deploymentId: string; name: string; address: string; tenant: string | null; tenantUid: string | null; }>;
}

export interface Option {
    value: string;
    label?: string;
}

export interface DiscoverResult {
    ok: boolean;
    message: string;
    resources: Record<string, Option[]>;
}

export interface DeploymentNode {
    index: number;
    role: string;
    buildId: string;
    hostname: string;
    step: string;
    vmId: string;
    ip: string;
    error: string;
}

export interface AttachInfo {
    requested: boolean;
    gatewayAddress: string;
    gatewayPort: number;
    cloudConnectUser: string;
    gatewayThumbprint: string;
    vbrUser: string;
    state: 'pending' | 'running' | 'done' | 'failed' | 'skipped';
    message: string;
    at: string | null;
}

export interface DeploymentRecord {
    id: string;
    createdAt: string;
    createdBy: string;
    createdByUid: string;
    tenant: Tenant | null;
    kind: string;
    provider: string;
    wire: boolean;
    retriedFrom: string | null;
    form: Fields;
    nodes: DeploymentNode[];
    state: 'pending' | 'running' | 'done' | 'failed' | 'canceled' | 'removed';
    error: string;
    finishedAt: string | null;
    attach: AttachInfo;
}

export interface DeploymentDetails {
    record: DeploymentRecord;
    /** The time zone of the server, in which the engine writes the times of the log. */
    logUtcOffsetMinutes: number;
    engine: {
        lines: string[] | null;
        wireStages: string[] | null;
        hasHv: boolean;
        seed: boolean;
        lastLineAt: string | null;
    } | null;
}

export interface NodeRequest {
    buildId: string;
    role: string;
    cpus?: number;
    memory?: number;
    disk0?: number;
    disk1?: number;
}

export interface AttachRequest {
    enabled: boolean;
    gateway: string;
    port: number;
    tenantUser: string;
    tenantPassword: string;
    vbrUser: string;
    vbrPassword: string;
    gatewayThumbprint: string;
}

export interface StartRequest {
    tenantUid: string;
    fields: Fields;
    nodes: NodeRequest[];
    adminPasswords: Record<string, string>;
    attach: AttachRequest | null;
}

/** Every caller shows the reason of a failure itself. */
const call = <R>(t: Transport, path: string, data?: object) => request<R>(t, path, data, true);

export const deployApi = {
    status: (t: Transport) => call<DeployStatus>(t, '/deploy/status'),
    builds: (t: Transport, tenantUid?: string) => call<BuildInfo[]>(t, '/deploy/builds', tenantUid ? { tenantUid } : {}),
    connections: (t: Transport) => call<Connection[]>(t, '/deploy/connections/list'),
    saveConnection: (t: Transport, name: string, provider: string, fields: Fields, savePassword: boolean) =>
        call<Connection>(t, '/deploy/connections/save', { name, provider, fields, savePassword }),
    saveIsoPath: (t: Transport, name: string, path: string) => call<unknown>(t, '/deploy/connections/iso-path', { id: name, path }),
    targets: (t: Transport) => call<Targets>(t, '/deploy/targets/list'),
    testTarget: (t: Transport, agentUid: string) => call<{ ok: boolean; message: string; }>(t, '/deploy/targets/test', { id: agentUid }),
    deleteConnection: (t: Transport, name: string) => call<unknown>(t, '/deploy/connections/delete', { id: name }),
    forgetConnection: (t: Transport, name: string) => call<unknown>(t, '/deploy/connections/forget', { id: name }),
    testConnection: (t: Transport, name: string) => call<{ ok: boolean; message: string; }>(t, '/deploy/connections/test', { id: name }),
    discover: (t: Transport, fields: Fields) => call<DiscoverResult>(t, '/deploy/discover', { fields }),
    isos: (t: Transport, fields: Fields) => call<{ ok: boolean; message: string; isos: string[]; }>(t, '/deploy/isos', { fields }),
    test: (t: Transport, fields: Fields) => call<{ ok: boolean; message: string; }>(t, '/deploy/test', { fields }),
    list: (t: Transport, tenantUid?: string) => request<DeploymentRecord[]>(t, '/deploy/list', tenantUid ? { tenantUid } : {}),
    start: (t: Transport, request: StartRequest) => call<DeploymentRecord>(t, '/deploy/start', request),
    get: (t: Transport, id: string) => call<DeploymentDetails>(t, '/deploy/get', { id }),
    act: (t: Transport, action: 'stop' | 'remove' | 'retry' | 'rewire' | 'seed-cleared', id: string, fields?: Fields) =>
        call<DeploymentRecord>(t, `/deploy/${action}`, { id, fields }),
    remove: (t: Transport, id: string) => call<{ deleted: string; }>(t, '/deploy/delete', { id }),
    reveal: (t: Transport, id: string) =>
        call<{ address: string; user: string; password: string; temporary: boolean; }>(t, '/deploy/reveal', { id }),
    retryAttach: (t: Transport, id: string, cloudConnectPassword?: string, vbrPassword?: string) =>
        call<DeploymentRecord>(t, '/deploy/attach/retry', { id, cloudConnectPassword, vbrPassword }),
};

/** The error message of a failed call ({ errors: [{ message }] }), or a fallback. */
export const errorMessage = (e: unknown, fallback: string): string =>
    (e as { errors?: Array<{ message?: string; }>; })?.errors?.[0]?.message ?? fallback;
