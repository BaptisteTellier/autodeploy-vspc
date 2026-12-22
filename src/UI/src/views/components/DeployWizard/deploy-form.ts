/**
 * The deploy form: the fields of autodeploy-web's Deploy page (same names, labels and defaults),
 * described per hypervisor so the wizard can render them, plus the checks done before Launch.
 */

import type { BuildInfo } from '#/core/api';
import type { AttachRequest, Fields, NodeRequest, Option, StartRequest } from '#/core/deploy-api';

export interface FieldDef {
    name: string;
    label: string;
    kind: 'text' | 'password' | 'check' | 'number';
    placeholder?: string;
    hint?: string;
    /** Filled by the "Connect" discovery when the hypervisor offers values. */
    discover?: boolean;
}

export interface ProviderDef {
    id: string;
    label: string;
    experimental?: boolean;
    /** Connection fields (saved with a connection; the secret ones are sealed by the engine). */
    connection: FieldDef[];
    /** Where the VMs go. */
    placement: FieldDef[];
    canDiscover: boolean;
    /** The placement field that names the VM network. */
    network: string;
    /** The placement field that says where the installer ISOs are, kept with a saved connection. */
    iso?: string;
}

const insecure = (name: string): FieldDef => ({ name, label: 'Skip TLS verification (self-signed certificate)', kind: 'check' });

export const PROVIDERS: ProviderDef[] = [
    {
        id: 'vsphere',
        network: 'vs_network',
        iso: 'vs_iso_datastore',
        label: 'VMware vSphere / vCenter',
        canDiscover: true,
        connection: [
            { name: 'vs_url', label: 'vCenter URL', kind: 'text', placeholder: 'https://vcenter.example.com/sdk' },
            { name: 'vs_user', label: 'User', kind: 'text', placeholder: 'administrator@vsphere.local' },
            { name: 'vs_password', label: 'Password', kind: 'password' },
            insecure('vs_insecure'),
        ],
        placement: [
            { name: 'vs_datacenter', label: 'Datacenter', kind: 'text', discover: true },
            { name: 'vs_cluster', label: 'Cluster / host', kind: 'text', discover: true },
            { name: 'vs_resource_pool', label: 'Resource pool (optional)', kind: 'text', discover: true },
            { name: 'vs_folder', label: 'VM folder (optional)', kind: 'text', discover: true },
            { name: 'vs_datastore', label: 'Datastore (VM disks)', kind: 'text', discover: true },
            { name: 'vs_iso_datastore', label: 'Datastore for ISO upload (optional)', kind: 'text', hint: 'Empty: the VM datastore.' },
            { name: 'vs_network', label: 'Network (port group)', kind: 'text', discover: true },
        ],
    },
    {
        id: 'hyperv',
        network: 'hv_switch',
        iso: 'hv_iso_path',
        label: 'Microsoft Hyper-V (WinRM)',
        canDiscover: true,
        connection: [
            { name: 'hv_host', label: 'Host (WinRM)', kind: 'text' },
            { name: 'hv_port', label: 'WinRM port (5985/5986)', kind: 'number', placeholder: '5985' },
            { name: 'hv_user', label: 'User (local administrator)', kind: 'text' },
            { name: 'hv_password', label: 'Password', kind: 'password' },
            { name: 'hv_https', label: 'Use HTTPS (WinRM)', kind: 'check' },
            insecure('hv_insecure'),
        ],
        placement: [
            { name: 'hv_switch', label: 'Virtual switch', kind: 'text', discover: true },
            { name: 'hv_vm_path', label: 'VM path', kind: 'text', discover: true },
            { name: 'hv_iso_path', label: 'ISO path / SMB share', kind: 'text' },
        ],
    },
    {
        id: 'proxmox',
        network: 'vm_bridge',
        iso: 'pve_iso_storage',
        label: 'Proxmox VE',
        canDiscover: true,
        connection: [
            { name: 'pve_url', label: 'API URL', kind: 'text', placeholder: 'https://pve.example.com:8006' },
            { name: 'pve_user', label: 'User (e.g. root@pam)', kind: 'text' },
            { name: 'pve_password', label: 'Password', kind: 'password' },
            { name: 'pve_token_id', label: 'API token (optional, e.g. root@pam!mytoken)', kind: 'text' },
            { name: 'pve_token_secret', label: 'API token secret', kind: 'password' },
            insecure('pve_insecure'),
        ],
        placement: [
            { name: 'pve_node', label: 'Node', kind: 'text', discover: true },
            { name: 'pve_storage', label: 'Disk storage', kind: 'text', discover: true },
            { name: 'pve_iso_storage', label: 'ISO storage', kind: 'text', discover: true },
            { name: 'vm_bridge', label: 'Network bridge', kind: 'text', placeholder: 'vmbr0', discover: true },
        ],
    },
    {
        id: 'nutanix',
        network: 'nx_subnet',
        label: 'Nutanix AHV',
        experimental: true,
        canDiscover: false,
        connection: [
            { name: 'nx_endpoint', label: 'Prism endpoint (IP/FQDN)', kind: 'text' },
            { name: 'nx_port', label: 'Port', kind: 'number', placeholder: '9440' },
            { name: 'nx_user', label: 'User', kind: 'text' },
            { name: 'nx_password', label: 'Password', kind: 'password' },
            insecure('nx_insecure'),
        ],
        placement: [
            { name: 'nx_cluster', label: 'Cluster (name or UUID)', kind: 'text' },
            { name: 'nx_storage', label: 'Storage container', kind: 'text' },
            { name: 'nx_subnet', label: 'Subnet / network', kind: 'text' },
        ],
    },
    {
        id: 'xcpng',
        network: 'xen_network',
        iso: 'xen_iso_sr',
        label: 'XCP-ng',
        experimental: true,
        canDiscover: false,
        connection: [
            { name: 'xen_host', label: 'Pool master URL', kind: 'text' },
            { name: 'xen_user', label: 'User', kind: 'text' },
            { name: 'xen_password', label: 'Password', kind: 'password' },
            insecure('xen_insecure'),
        ],
        placement: [
            { name: 'xen_sr', label: 'Storage repository (SR)', kind: 'text' },
            { name: 'xen_iso_sr', label: 'ISO SR', kind: 'text' },
            { name: 'xen_network', label: 'Network', kind: 'text' },
        ],
    },
    {
        id: 'workstation',
        network: 'ws_vnet',
        iso: 'ws_iso_dir',
        label: 'VMware Workstation (WinRM + vmrun)',
        canDiscover: true,
        connection: [
            { name: 'ws_host', label: 'Host (WinRM)', kind: 'text' },
            { name: 'ws_port', label: 'WinRM port (5985/5986)', kind: 'number', placeholder: '5985' },
            { name: 'ws_user', label: 'User', kind: 'text' },
            { name: 'ws_password', label: 'Password', kind: 'password' },
            { name: 'ws_https', label: 'Use HTTPS (5986)', kind: 'check' },
            insecure('ws_insecure'),
        ],
        placement: [
            { name: 'ws_install_dir', label: 'VMware Workstation install directory', kind: 'text', discover: true },
            { name: 'ws_vm_dir', label: 'VM base directory', kind: 'text' },
            { name: 'ws_iso_dir', label: 'ISO directory', kind: 'text' },
            { name: 'ws_vnet', label: 'Virtual network (vmnet)', kind: 'text', discover: true },
            { name: 'ws_vnc_host', label: 'VNC host (LAN IP of the host)', kind: 'text' },
            { name: 'ws_vnc_port_base', label: 'VNC base port', kind: 'number', placeholder: '5910' },
        ],
    },
];

export const providerOf = (id: string): ProviderDef => PROVIDERS.find(p => p.id === id) ?? PROVIDERS[0];

/** The VM network of a deployment as the administrator chose it, with its VLAN: "External Switch LAN", "VM Network (VLAN 20)". */
export const networkOf = (provider: string, fields: Fields): string => {
    const name = fields[providerOf(provider).network] || '—';
    const vlan = fields.vm_vlan;
    return vlan && vlan !== '0' ? `${name} (VLAN ${vlan})` : name;
};

export const VM_VLAN: FieldDef = { name: 'vm_vlan', label: 'VLAN (0 = none)', kind: 'number', placeholder: '0' };

// --- Topologies (autodeploy-web internal/topology) ---------------------------------

export type Role = 'VSA' | 'VIA-Proxy' | 'VIA-HR';

export const KINDS: Array<{ id: string; label: string; roles: Role[]; standalone?: boolean; ha?: boolean; }> = [
    { id: 'vsa', label: 'VSA only', roles: ['VSA'] },
    { id: 'vsa+proxy', label: 'VSA + proxy', roles: ['VSA', 'VIA-Proxy'] },
    { id: 'vsa+hr', label: 'VSA + hardened repository', roles: ['VSA', 'VIA-HR'] },
    { id: 'vsa+proxy+hr', label: 'VSA + proxy + hardened repository', roles: ['VSA', 'VIA-Proxy', 'VIA-HR'] },
    { id: 'vsa-ha+hr', label: 'VSA HA (2 nodes) + hardened repository', roles: ['VSA', 'VSA', 'VIA-HR'], ha: true },
    { id: 'vsa-ha+proxy+hr', label: 'VSA HA (2 nodes) + proxy + hardened repository', roles: ['VSA', 'VSA', 'VIA-Proxy', 'VIA-HR'], ha: true },
    { id: 'proxy', label: 'Add a proxy to an existing VBR', roles: ['VIA-Proxy'], standalone: true },
    { id: 'hr', label: 'Add a hardened repository to an existing VBR', roles: ['VIA-HR'], standalone: true },
];

export const kindOf = (id: string) => KINDS.find(k => k.id === id) ?? KINDS[0];

/** Extra nodes are offered only for the roles of the topology. */
export const canAdd = (kind: string, role: Role): boolean => !kindOf(kind).standalone && kindOf(kind).roles.includes(role);

/** The appliance types a build must have for a role. */
export const ROLE_TYPES: Record<Role, string[]> = {
    'VSA': ['VSA'],
    'VIA-Proxy': ['VIA', 'VIAiscsi'],
    'VIA-HR': ['VIAHR'],
};

export const ROLE_LABELS: Record<Role, string> = { 'VSA': 'VSA', 'VIA-Proxy': 'Proxy (VIA)', 'VIA-HR': 'Hardened repository (VIA-HR)' };

const DEFAULT_SIZE: Record<Role, { cpus: number; memory: number; disk0: number; disk1: number; }> = {
    'VSA': { cpus: 8, memory: 16384, disk0: 256, disk1: 256 },
    'VIA-Proxy': { cpus: 4, memory: 8192, disk0: 128, disk1: 128 },
    'VIA-HR': { cpus: 4, memory: 8192, disk0: 128, disk1: 128 },
};

export interface NodeSlot {
    role: Role;
    buildId: string;
    cpus: number;
    memory: number;
    disk0: number;
    disk1: number;
}

export const newSlot = (role: Role): NodeSlot => ({ role, buildId: '', ...DEFAULT_SIZE[role] });

// --- The form ------------------------------------------------------------------------

export interface DeployForm {
    tenantUid: string;
    kind: string;
    extraProxies: number;
    extraRepos: number;
    slots: NodeSlot[];

    provider: string;
    connection: string;
    saveAs: string;
    savePassword: boolean;
    /** Every deploy field by name (text, numbers, "on" for a ticked box). */
    fields: Fields;
    /** Values found by "Connect", by field name. */
    options: Record<string, Option[]>;

    adminPasswords: Record<string, string>;
    attach: AttachRequest;
    /** True once the admin typed the VSA account: until then it follows the VSA build's attachment account. */
    attachUserTouched: boolean;
    /** The syslog fields are shown and sent. */
    syslog: boolean;
    /** How the backup server that standalone nodes are added to is reached. */
    targetMode: 'direct' | 'deployed' | 'vspc';

    /** Last problem of a step, shown under it. */
    stepError: string;
}

export const newDeployForm = (tenantUid = ''): DeployForm => {
    const form: DeployForm = {
        tenantUid,
        kind: 'vsa',
        extraProxies: 0,
        extraRepos: 0,
        slots: [],
        provider: 'vsphere',
        connection: '',
        saveAs: '',
        savePassword: false,
        fields: { wire_timeout: '45', wire_syslog_port: '514', wire_syslog_protocol: 'udp' },
        options: {},
        adminPasswords: {},
        attach: { enabled: false, gateway: '', port: 6180, tenantUser: '', tenantPassword: '', vbrUser: 'veeamadmin', vbrPassword: '', gatewayThumbprint: '' },
        attachUserTouched: false,
        syslog: false,
        targetMode: 'direct',
        stepError: '',
    };
    syncSlots(form);
    return form;
};

/** Rebuilds the node slots for the topology and the extra nodes, keeping the builds already chosen. */
export const syncSlots = (form: DeployForm): void => {
    const roles: Role[] = [...kindOf(form.kind).roles];
    if (!canAdd(form.kind, 'VIA-Proxy')) { form.extraProxies = 0; }
    if (!canAdd(form.kind, 'VIA-HR')) { form.extraRepos = 0; }
    for (let i = 0; i < form.extraProxies; i++) { roles.push('VIA-Proxy'); }
    for (let i = 0; i < form.extraRepos; i++) { roles.push('VIA-HR'); }
    const old = form.slots;
    form.slots = roles.map((role, i) => (old[i]?.role === role ? old[i] : newSlot(role)));
};

export const isOn = (form: DeployForm, name: string) => !!form.fields[name];

/** The field that names the folder of the ISOs, for the hypervisors whose list needs one. */
export const isoFolderOf = (provider: string): string | null => (provider === 'hyperv' ? 'hv_iso_path' : null);

/** The hypervisor fields of the chosen provider (connection test, discovery, ISO list). */
export const hypervisorFields = (form: DeployForm): Fields => {
    const p = providerOf(form.provider);
    const out: Fields = { provider: form.provider };
    if (form.connection) { out.connection = form.connection; }
    [...p.connection, ...p.placement].forEach((f) => {
        const v = form.fields[f.name];
        if (v) { out[f.name] = v; }
    });
    return out;
};

const WIRE_FIELDS = ['wire', 'wire_timeout', 'cluster_dns', 'cluster_endpoint', 'wire_node_exporter', 'wire_node_exporter_tls',
    'wire_node_exporter_user', 'wire_node_exporter_pass', 'wire_syslog_server', 'wire_syslog_port', 'wire_syslog_protocol',
    'wire_s3', 'wire_s3_name', 'wire_s3_endpoint', 'wire_s3_region', 'wire_s3_bucket', 'wire_s3_folder', 'wire_s3_access_key',
    'wire_s3_secret_key', 'wire_s3_compatible', 'wire_s3_immutable_days', 'wire_s3_overwrite', 'wire_s3_mount_node', // gitleaks:allow (field names, no secret)
    'target_address', 'target_port', 'target_user', 'target_password', 'target_insecure', 'target_vspc_agent', 'target_deployment'];

/** The fields each way of reaching the backup server uses. */
const TARGET_FIELDS: Record<DeployForm['targetMode'], string[]> = {
    direct: ['target_address', 'target_port', 'target_user', 'target_password', 'target_insecure'],
    deployed: ['target_deployment'],
    vspc: ['target_vspc_agent'],
};

/** The request sent to the plugin service. */
export const toStartRequest = (form: DeployForm): StartRequest => {
    const fields: Fields = { ...hypervisorFields(form), kind: form.kind };
    const set = (name: string) => { const v = form.fields[name]; if (v) { fields[name] = v; } };
    // The wait for the appliances and their host settings do not depend on the wiring.
    [VM_VLAN.name, 'vsa_base_iso', 'via_base_iso', 'wire_timeout', 'hmc_timezone', 'hmc_max_age'].forEach(set);
    if (isOn(form, 'wire') || kindOf(form.kind).standalone) {
        WIRE_FIELDS.forEach(set);
        if (kindOf(form.kind).standalone) { fields.wire = 'on'; }
        if (!isOn(form, 'wire_node_exporter')) { ['wire_node_exporter_tls', 'wire_node_exporter_user', 'wire_node_exporter_pass'].forEach(n => delete fields[n]); }
        if (!isOn(form, 'wire_s3')) { WIRE_FIELDS.filter(n => n.startsWith('wire_s3_')).forEach(n => delete fields[n]); }
        if (!form.syslog || !form.fields.wire_syslog_server) { delete fields.wire_syslog_server; delete fields.wire_syslog_port; delete fields.wire_syslog_protocol; }
        if (!kindOf(form.kind).ha) { delete fields.cluster_dns; delete fields.cluster_endpoint; }
        const target = kindOf(form.kind).standalone ? TARGET_FIELDS[form.targetMode] : [];
        WIRE_FIELDS.filter(n => n.startsWith('target_') && !target.includes(n)).forEach(n => delete fields[n]);
        if (kindOf(form.kind).standalone) { WIRE_FIELDS.filter(n => /^wire_(node_exporter|syslog|s3)/.test(n)).forEach(n => delete fields[n]); }
        // Without it the engine ignores node_exporter, syslog and S3.
        if (fields.wire_node_exporter || fields.wire_syslog_server || fields.wire_s3) { fields.wire_advanced = 'on'; }
    }
    const nodes: NodeRequest[] = form.slots.map(s => ({ buildId: s.buildId, role: s.role, cpus: s.cpus, memory: s.memory, disk0: s.disk0, disk1: s.disk1 }));
    const used = new Set(form.slots.map(s => s.buildId));
    const adminPasswords: Record<string, string> = {};
    Object.entries(form.adminPasswords).forEach(([id, pw]) => { if (used.has(id) && pw) { adminPasswords[id] = pw; } });
    return {
        tenantUid: form.tenantUid,
        fields,
        nodes,
        adminPasswords,
        attach: form.attach.enabled ? form.attach : null,
    };
};

// --- Checks before Launch (as autodeploy-web's review panel) -----------------------------

export const checkTopology = (form: DeployForm): string => {
    if (!form.tenantUid) { return 'Choose the tenant this infrastructure is for.'; }
    if (form.slots.length > 16) { return 'A deployment has at most 16 nodes.'; }
    return '';
};

export const checkHypervisor = (form: DeployForm): string => {
    const p = providerOf(form.provider);
    const first = p.connection[0];
    if (!form.connection && !form.fields[first.name]) { return `${first.label} is required, or pick a saved connection.`; }
    if (form.provider === 'hyperv' && !form.fields.hv_switch) { return 'Choose the virtual switch of the VMs.'; }
    return '';
};

export const checkNodes = (form: DeployForm, builds: BuildInfo[]): string => {
    const seen = new Set<string>();
    const ips = new Map<string, string>();
    for (const [i, slot] of form.slots.entries()) {
        const at = `Node ${i + 1} (${ROLE_LABELS[slot.role]}): `;
        const build = builds.find(b => b.id === slot.buildId);
        if (!build) { return at + 'choose a seed ISO build.'; }
        if (!ROLE_TYPES[slot.role].includes(build.applianceType)) { return at + `${build.fileName} is a ${build.applianceType} build.`; }
        if (seen.has(build.id)) { return at + `${build.fileName} is used by another node; each node needs its own build.`; }
        seen.add(build.id);
        const ip = /^[\d.]+/.exec(build.network)?.[0];
        if (ip && ips.has(ip)) { return at + `the static IP ${ip} is also used by node ${ips.get(ip)}.`; }
        if (ip) { ips.set(ip, String(i + 1)); }
        if (!(slot.cpus > 0) || !(slot.memory >= 1024)) { return at + 'vCPUs and memory are required.'; }
    }
    return '';
};

export const checkIso = (form: DeployForm): string => {
    const roles = form.slots.map(s => s.role);
    if (roles.includes('VSA') && !form.fields.vsa_base_iso) { return 'Choose the Veeam ISO the VSA installs from.'; }
    if (roles.some(r => r !== 'VSA') && !form.fields.via_base_iso) { return 'Choose the Veeam ISO the VIA nodes install from.'; }
    return '';
};

export const checkWiring = (form: DeployForm, builds: BuildInfo[]): string => {
    const kind = kindOf(form.kind);
    const wire = isOn(form, 'wire') || !!kind.standalone;
    if (kind.standalone && form.targetMode === 'direct' && !form.fields.target_address) { return 'Type the address of the VBR to add the node to.'; }
    if (kind.standalone && form.targetMode === 'direct' && !form.fields.target_password) { return 'Type the password of the VBR account.'; }
    if (kind.standalone && form.targetMode === 'deployed' && !form.fields.target_deployment) { return 'Choose the VSA to add the node to.'; }
    if (kind.standalone && form.targetMode === 'vspc' && !form.fields.target_vspc_agent) { return 'Choose the backup server to add the node to.'; }
    const age = Number(form.fields.hmc_max_age || 0);
    if (!Number.isInteger(age) || age < -1 || age > 365) { return 'The maximum age of the passwords is 1 to 365 days, or -1 for never.'; }
    if (wire && kind.ha && (!form.fields.cluster_dns || !form.fields.cluster_endpoint)) { return 'An HA cluster needs its DNS name and a free IP (VIP).'; }
    if (wire) {
        for (const slot of form.slots.filter(s => s.role === 'VSA')) {
            const build = builds.find(b => b.id === slot.buildId);
            if (build && !build.keepsSecrets && !form.adminPasswords[build.id]) {
                return `Type the veeamadmin password of ${build.hostname}: its build does not keep its secrets.`;
            }
        }
    }
    if (wire && form.syslog && !form.fields.wire_syslog_server) { return 'Type the syslog server, or untick Syslog.'; }
    if (isOn(form, 'wire_s3') && (!form.fields.wire_s3_bucket || !form.fields.wire_s3_access_key || !form.fields.wire_s3_secret_key)) {
        return 'The S3 repository needs a bucket, an access key and a secret key.';
    }
    if (form.attach.enabled) {
        if (!wire) { return 'Attaching to VSPC needs the wiring.'; }
        const vsa = builds.find(b => b.id === form.slots.find(x => x.role === 'VSA')?.buildId);
        if (vsa && !vsa.externalManagers) {
            return `Attaching to VSPC needs External managers, which ${vsa.fileName} does not enable: build its seed ISO again with this option.`;
        }
        if (!form.attach.gateway || !form.attach.tenantUser || !form.attach.tenantPassword) {
            return 'Attaching to VSPC needs the Cloud Connect gateway and the tenant\'s Cloud Connect account and password.';
        }
    }
    return '';
};
