/**
 * The wizard's editable model and its conversion to / from the autodeploy JSON configuration.
 * It follows the configuration-disk wizard of autodeploy-web: the same steps, fields, value
 * lists, generators, per-step checks and JSON shape (app.js, form_decode.go). The service
 * then validates everything with the same rules and messages as autodeploy.ps1.
 */

import { VSPC_ATTACH } from '#/core/features';
import type { SeedConfig, SeedSecrets } from '#/core/api';

// --- Value lists (autodeploy-web config/seed_options.go and defaults.go) -----

export const ROLE_HA = 'Host Administrator';
export const ROLE_SO = 'Security Officer';
export const ROLE_USER = 'User';
export const ROLE_SA = 'Service Account';
export const USER_ROLES = [ROLE_HA, ROLE_SO, ROLE_USER, ROLE_SA];
export const VBR_ROLE_HA = 'Backup Administrator';
/** The account the plugin adds to a VSA build so a deployment can attach it to VSPC. */
export const VSPC_SERVICE_USER = 'svc-vspc';
export const VBR_ROLES_USER = [
    'Backup Administrator', 'Backup Operator', 'Backup Viewer',
    'Incident API Operator', 'Restore Operator', 'Security Administrator',
    'Tape Operator',
];
export const API_SCOPES = [
    'appliance', 'certificates', 'configurationRestore', 'events', 'monitoring',
    'network', 'power', 'security', 'services', 'storage', 'supportBundles',
    'tasks', 'time',
];
export const APPLIANCE_TYPES = ['VSA', 'VIA', 'VIAiscsi', 'VIAHR'];
/** The wizard offers install and none; reinstall is kept when an imported configuration has it. */
export const INSTALL_MODES = ['install', 'none'];

export const TIMEZONES: Array<[string, string]> = [
    ['UTC', 'UTC'], ['Europe/Paris', 'Europe/Paris (UTC+1/+2)'], ['Europe/London', 'Europe/London (UTC+0/+1)'],
    ['Europe/Brussels', 'Europe/Brussels (UTC+1/+2)'], ['Europe/Amsterdam', 'Europe/Amsterdam (UTC+1/+2)'],
    ['Europe/Berlin', 'Europe/Berlin (UTC+1/+2)'], ['Europe/Zurich', 'Europe/Zurich (UTC+1/+2)'],
    ['Europe/Vienna', 'Europe/Vienna (UTC+1/+2)'], ['Europe/Madrid', 'Europe/Madrid (UTC+1/+2)'],
    ['Europe/Lisbon', 'Europe/Lisbon (UTC+0/+1)'], ['Europe/Rome', 'Europe/Rome (UTC+1/+2)'],
    ['Europe/Stockholm', 'Europe/Stockholm (UTC+1/+2)'], ['Europe/Oslo', 'Europe/Oslo (UTC+1/+2)'],
    ['Europe/Copenhagen', 'Europe/Copenhagen (UTC+1/+2)'], ['Europe/Helsinki', 'Europe/Helsinki (UTC+2/+3)'],
    ['Europe/Warsaw', 'Europe/Warsaw (UTC+1/+2)'], ['Europe/Prague', 'Europe/Prague (UTC+1/+2)'],
    ['Europe/Budapest', 'Europe/Budapest (UTC+1/+2)'], ['Europe/Bucharest', 'Europe/Bucharest (UTC+2/+3)'],
    ['Europe/Athens', 'Europe/Athens (UTC+2/+3)'], ['Europe/Moscow', 'Europe/Moscow (UTC+3)'],
    ['Europe/Istanbul', 'Europe/Istanbul (UTC+3)'], ['America/New_York', 'America/New_York (UTC-5/-4)'],
    ['America/Chicago', 'America/Chicago (UTC-6/-5)'], ['America/Denver', 'America/Denver (UTC-7/-6)'],
    ['America/Los_Angeles', 'America/Los_Angeles (UTC-8/-7)'], ['America/Toronto', 'America/Toronto (UTC-5/-4)'],
    ['America/Vancouver', 'America/Vancouver (UTC-8/-7)'], ['America/Mexico_City', 'America/Mexico_City (UTC-6/-5)'],
    ['America/Bogota', 'America/Bogota (UTC-5)'], ['America/Lima', 'America/Lima (UTC-5)'],
    ['America/Santiago', 'America/Santiago (UTC-3/-4)'], ['America/Sao_Paulo', 'America/Sao_Paulo (UTC-3)'],
    ['America/Buenos_Aires', 'America/Buenos_Aires (UTC-3)'], ['Asia/Dubai', 'Asia/Dubai (UTC+4)'],
    ['Asia/Karachi', 'Asia/Karachi (UTC+5)'], ['Asia/Kolkata', 'Asia/Kolkata (UTC+5:30)'],
    ['Asia/Dhaka', 'Asia/Dhaka (UTC+6)'], ['Asia/Bangkok', 'Asia/Bangkok (UTC+7)'],
    ['Asia/Jakarta', 'Asia/Jakarta (UTC+7)'], ['Asia/Shanghai', 'Asia/Shanghai (UTC+8)'],
    ['Asia/Hong_Kong', 'Asia/Hong_Kong (UTC+8)'], ['Asia/Singapore', 'Asia/Singapore (UTC+8)'],
    ['Asia/Tokyo', 'Asia/Tokyo (UTC+9)'], ['Asia/Seoul', 'Asia/Seoul (UTC+9)'],
    ['Africa/Cairo', 'Africa/Cairo (UTC+2/+3)'], ['Africa/Johannesburg', 'Africa/Johannesburg (UTC+2)'],
    ['Africa/Lagos', 'Africa/Lagos (UTC+1)'], ['Africa/Nairobi', 'Africa/Nairobi (UTC+3)'],
    ['Australia/Sydney', 'Australia/Sydney (UTC+10/+11)'], ['Australia/Perth', 'Australia/Perth (UTC+8)'],
    ['Pacific/Auckland', 'Pacific/Auckland (UTC+12/+13)'],
];
export const TIMEZONE_CUSTOM = 'custom';

export const INTERFACE_NAMES: Array<[string, string, string, string]> = [
    ['VMware vSphere / ESXi', 'vmxnet3', 'ens192', 'ens160 on some VM versions'],
    ['VMware Workstation', 'e1000 / e1000e', 'ens33', 'vmxnet3: ens160'],
    ['Microsoft Hyper-V', 'synthetic', 'eth0', ''],
    ['Nutanix AHV', 'virtio', 'ens3', ''],
    ['Proxmox VE', 'virtio', 'enp6s18', 'q35 machine'],
    ['XCP-ng', 'Xen netfront', 'eth0', 'enX0 with newer systemd'],
];

/** The optional features of the Options step, in display order. */
export type OptionKey = 'ntp' | 'ha' | 'lic' | 'users';
export const OPTION_KEYS: OptionKey[] = ['ntp', 'ha', 'lic', 'users'];
const VSA_ONLY_OPTIONS: OptionKey[] = ['ha', 'lic'];

// --- Generators (autodeploy-web app.js) ---------------------------------------

const randomBytes = (n: number): Uint8Array => crypto.getRandomValues(new Uint8Array(n));

/** 20 characters, all four classes, no more than 3 characters of one class in a row. */
export const genPassword = (): string => {
    const upper = 'ABCDEFGHJKLMNPQRSTUVWXYZ';
    const lower = 'abcdefghijkmnpqrstuvwxyz';
    const digit = '23456789';
    const symbol = '!@#$%^&*()-_=+';
    const all = upper + lower + digit + symbol;
    const classOf = (ch: string) => (upper.includes(ch) ? 0 : lower.includes(ch) ? 1 : digit.includes(ch) ? 2 : 3);
    const ok = (p: string) => {
        const seen = [false, false, false, false];
        let last = -1;
        let run = 0;
        for (const ch of p) {
            const c = classOf(ch);
            seen[c] = true;
            run = c === last ? run + 1 : 1;
            last = c;
            if (run > 3) {
                return false;
            }
        }
        return seen.every(Boolean);
    };
    for (;;) {
        const buf = crypto.getRandomValues(new Uint32Array(20));
        const p = Array.from(buf, x => all[x % all.length]).join('');
        if (ok(p)) {
            return p;
        }
    }
};

export const genBase32 = (n = 16): string => {
    const alpha = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
    return Array.from(randomBytes(n), x => alpha[x % 32]).join('');
};

export const genGuid = (): string => {
    const b = randomBytes(16);
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    const h = Array.from(b, x => x.toString(16).padStart(2, '0')).join('');
    return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
};

/** vhmk_ followed by 64 letters and digits, every character equally likely. */
export const genApiKeyValue = (): string => {
    const alpha = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789';
    let out = 'vhmk_';
    while (out.length < 5 + 64) {
        const [x] = randomBytes(1);
        if (x < 248) {
            out += alpha[x % alpha.length];
        }
    }
    return out;
};

/** A MAC address in the VMware manual range 00:50:56:00:00:00 to 00:50:56:3F:FF:FF. */
export const genMac = (): string => {
    const b = randomBytes(3);
    b[0] &= 0x3f;
    return '00:50:56:' + Array.from(b, x => x.toString(16).toUpperCase().padStart(2, '0')).join(':');
};

export const cleanBase32 = (value: string, max = 32): string => value.toUpperCase().replace(/[^A-Z2-7]/g, '').slice(0, max);

// --- Model --------------------------------------------------------------------

export interface ApiKeyForm {
    id: number;
    value: string;
    name: string;
    description: string;
    scopes: string[];
    scopesExtra: string;
    validForDays: number;
}

export interface UserForm {
    id: number;
    name: string;
    password: string;
    role: string;
    description: string;
    temp: boolean;
    mfa: boolean;
    mfaKey: string;
    vbrRoles: string[];
    vbrExtra: string;
    apiKeys: ApiKeyForm[];
}

export interface SeedForm {
    ApplianceType: string;
    InstallMode: string;
    VIASingleDisk: boolean;

    Hostname: string;
    Timezone: string;
    TimezoneCustom: string;
    DomainAddress: string;
    DomainCred: 'otp' | 'krb';
    DomainOneTimePassword: string;
    DomainKerberosTicketBase64: string;
    DomainComputerOU: string;

    UseDHCP: boolean;
    StaticIP: string;
    Subnet: string;
    Gateway: string;
    DNSServers: string;
    StaticAdapter: 'mac' | 'name';
    MacAddress: string;
    InterfaceName: string;
    HostsEntries: string;

    VeeamAdminPassword: string;
    VeeamAdminIsTempPassword: boolean;
    VeeamAdminIsMfaEnabled: boolean;
    VeeamAdminMfaSecretKey: string;
    VeeamSoIsEnabled: boolean;
    VeeamSoIsTempPassword: boolean;
    VeeamSoPassword: string;
    VeeamSoIsMfaEnabled: boolean;
    VeeamSoMfaSecretKey: string;
    VeeamSoRecoveryToken: string;

    /** Options step: which optional features are on, and which phase is shown. */
    options: Record<OptionKey, boolean>;
    optionsPhase: 'select' | 'config';
    NtpServer: string;
    NtpRunSync: boolean;
    NtpStrict: boolean;
    ExternalManagersInstallationEnabled: boolean;
    ExternalManagersInstallationTimeout: number;
    HighAvailabilityEnabled: boolean;
    HighAvailabilityTimeout: number;
    LicenseFile: string;
    LicenseBase64: string;
    users: UserForm[];

    /** The UIDs of the VSPC tenants the build is for (kept in the history, not in the ISO). */
    tenants: string[];
    /** Keep the full configuration, sealed, so a deployment can wire the appliance (veeamadmin password). */
    keepSecrets: boolean;
    /**
     * VSA: add the svc-vspc user (Backup Administrator, no MFA) that the deployment uses to attach
     * the VSA to VSPC: PowerShell cannot sign in with an MFA account.
     */
    vspcServiceAccount: boolean;
    vspcServicePassword: string;

    /** Add the automation account that Appliance Management uses (Host Management API, 13.2 and later). */
    hostManagement: boolean;
    hostKeyDays: number;
    /** The key may reboot and shut down the appliance. */
    hostPower: boolean;

    /** The message of the last failed step check, shown under the step. */
    stepError: string;

    /** Keys of an imported configuration that the wizard has no field for: sent back unchanged. */
    extra: SeedConfig;
}

const formKeys: string[] = [
    'ApplianceType', 'InstallMode', 'VIASingleDisk', 'Hostname', 'Timezone', 'DomainAddress', 'DomainOneTimePassword',
    'DomainKerberosTicketBase64', 'DomainComputerOU', 'UseDHCP', 'StaticIP', 'Subnet', 'Gateway', 'DNSServers',
    'MacAddress', 'InterfaceName', 'HostsEntries', 'VeeamAdminPassword', 'VeeamAdminIsTempPassword',
    'VeeamAdminIsMfaEnabled', 'VeeamAdminMfaSecretKey', 'VeeamSoIsEnabled', 'VeeamSoIsTempPassword', 'VeeamSoPassword',
    'VeeamSoIsMfaEnabled', 'VeeamSoMfaSecretKey', 'VeeamSoRecoveryToken', 'NtpServer', 'NtpRunSync', 'NtpStrict',
    'ExternalManagersInstallationEnabled', 'ExternalManagersInstallationTimeout', 'HighAvailabilityEnabled',
    'HighAvailabilityTimeout', 'LicenseVBRTune', 'LicenseFile', 'LicenseBase64', 'Users', 'SeedISO',
];

const text = (value: unknown): string => (value === undefined || value === null ? '' : String(value));
const bool = (value: unknown, fallback: boolean): boolean => {
    if (typeof value === 'boolean') {
        return value;
    }
    if (typeof value === 'string' && /^(true|false)$/i.test(value)) {
        return value.toLowerCase() === 'true';
    }
    return fallback;
};
const num = (value: unknown, fallback: number): number => (typeof value === 'number' ? value : fallback);
const lines = (value: unknown): string => (Array.isArray(value) ? value.map(text).join('\n') : text(value));
const splitList = (value: string): string[] => value.split(/[\n,]+/).map(v => v.trim()).filter(Boolean);
const find = (config: SeedConfig, key: string): unknown => {
    const match = Object.keys(config).find(k => k.toLowerCase() === key.toLowerCase());
    return match === undefined ? undefined : config[match];
};

let seq = 0;
const nextId = () => ++seq;

export const isVsa = (form: { ApplianceType: string; }): boolean => form.ApplianceType === 'VSA';

/** The options offered for the appliance type: a VIA has no HA or licence. */
export const availableOptions = (form: SeedForm): OptionKey[] =>
    (isVsa(form) ? OPTION_KEYS : OPTION_KEYS.filter(k => !VSA_ONLY_OPTIONS.includes(k)));

export const selectedOptions = (form: SeedForm): OptionKey[] => availableOptions(form).filter(k => form.options[k]);

/** External managers are part of the "External managers + High availability" option. */
export const externalManagersOn = (form: SeedForm): boolean => isVsa(form) && form.options.ha && form.ExternalManagersInstallationEnabled;

export const newUser = (): UserForm => ({
    id: nextId(), name: '', password: genPassword(), role: ROLE_USER, description: '',
    temp: true, mfa: false, mfaKey: genBase32(16), vbrRoles: [], vbrExtra: '', apiKeys: [],
});

export const newApiKey = (): ApiKeyForm => ({
    id: nextId(), value: genApiKeyValue(), name: '', description: '', scopes: [], scopesExtra: '', validForDays: 90,
});

/** A role change resets the temporary-password default of the new role and the forced MFA of a Security Officer. */
export const roleChanged = (user: UserForm): void => {
    user.temp = user.role !== ROLE_SA;
    if (user.role === ROLE_SO) {
        user.mfa = true;
    }
};

const userFromJson = (raw: Record<string, unknown>): UserForm => {
    const role = text(raw.role) || ROLE_USER;
    const vbr = Array.isArray(raw.vbrRoles) ? raw.vbrRoles.map(text) : [];
    const keys = Array.isArray(raw.apiKeys) ? raw.apiKeys as Array<Record<string, unknown>> : [];
    return {
        id: nextId(),
        name: text(raw.name),
        password: text(raw.password),
        role,
        description: text(raw.description),
        temp: raw.isTempPassword !== undefined ? bool(raw.isTempPassword, true) : role !== ROLE_SA,
        mfa: bool(raw.isMfaEnabled, false) || role === ROLE_SO,
        mfaKey: text(raw.mfaSecretKey) || genBase32(16),
        vbrRoles: vbr.filter(r => VBR_ROLES_USER.includes(r)),
        vbrExtra: vbr.filter(r => !VBR_ROLES_USER.includes(r)).join(', '),
        apiKeys: keys.filter(k => k && typeof k === 'object').map((k) => {
            const scopes = Array.isArray(k.scopes) ? k.scopes.map(text) : [];
            return {
                id: nextId(),
                value: text(k.value),
                name: text(k.name),
                description: text(k.description),
                scopes: scopes.filter(s => API_SCOPES.includes(s)),
                scopesExtra: scopes.filter(s => !API_SCOPES.includes(s)).join(', '),
                validForDays: num(k.validForDays, 90) || 90,
            };
        }),
    };
};

/** One user as the script reads it (autodeploy-web seedUserToJSON). */
export const userToJson = (user: UserForm, vsa: boolean): Record<string, unknown> => {
    const role = user.role;
    const out: Record<string, unknown> = { name: user.name.trim(), password: user.password, role };
    if (user.description.trim()) {
        out.description = user.description.trim();
    }
    out.isTempPassword = user.temp;
    if (role === ROLE_HA || role === ROLE_SO) {
        const on = role === ROLE_SO ? !user.temp : (user.mfa && !user.temp);
        if (on) {
            out.isMfaEnabled = true;
            if (user.mfaKey) {
                out.mfaSecretKey = user.mfaKey;
            }
        } else if (role === ROLE_HA) {
            out.isMfaEnabled = false;
        }
    }
    if (vsa && (role === ROLE_HA || role === ROLE_USER)) {
        const list = role === ROLE_HA
            ? user.vbrRoles.filter(r => r === VBR_ROLE_HA)
            : user.vbrRoles.concat(splitList(user.vbrExtra));
        if (list.length) {
            out.vbrRoles = Array.from(new Set(list));
        }
    }
    if (role === ROLE_HA && user.apiKeys.length) {
        out.apiKeys = user.apiKeys.map((k) => {
            const key: Record<string, unknown> = { value: k.value, name: k.name.trim() };
            if (k.description.trim()) {
                key.description = k.description.trim();
            }
            key.scopes = Array.from(new Set(k.scopes.concat(splitList(k.scopesExtra))));
            key.validForDays = Number(k.validForDays) || 0;
            return key;
        });
    }
    return out;
};

export const fromConfig = (config: SeedConfig): SeedForm => {
    const get = (key: string) => find(config, key);
    const extra: SeedConfig = {};
    Object.keys(config)
        .filter(key => !formKeys.some(k => k.toLowerCase() === key.toLowerCase()))
        .forEach((key) => { extra[key] = config[key]; });

    const timezone = text(get('Timezone'));
    const known = timezone === '' || TIMEZONES.some(([v]) => v === timezone);
    const allUsers = (Array.isArray(get('Users')) ? get('Users') as Array<Record<string, unknown>> : [])
        .filter(u => u && typeof u === 'object');
    const isHost = (u: Record<string, unknown>) => text(u.name).toLowerCase() === HOST_USER;
    const hostKey = ((allUsers.find(isHost)?.apiKeys ?? []) as Array<Record<string, unknown>>)[0];
    const isService = (u: Record<string, unknown>) => text(u.name) === VSPC_SERVICE_USER || isHost(u);
    const service = allUsers.find(u => text(u.name) === VSPC_SERVICE_USER);
    const users = allUsers.filter(u => !isService(u)).map(userFromJson);
    const ntp = lines(get('NtpServer'));
    const ema = bool(get('ExternalManagersInstallationEnabled'), false);
    const ha = bool(get('HighAvailabilityEnabled'), false);
    const lic = bool(get('LicenseVBRTune'), false);
    const installMode = text(get('InstallMode')) || 'install';

    return {
        ApplianceType: text(get('ApplianceType')) || 'VSA',
        InstallMode: installMode,
        VIASingleDisk: bool(get('VIASingleDisk'), false),

        Hostname: text(get('Hostname')),
        Timezone: known ? timezone : TIMEZONE_CUSTOM,
        TimezoneCustom: known ? '' : timezone,
        DomainAddress: text(get('DomainAddress')),
        DomainCred: text(get('DomainKerberosTicketBase64')) ? 'krb' : 'otp',
        DomainOneTimePassword: text(get('DomainOneTimePassword')),
        DomainKerberosTicketBase64: text(get('DomainKerberosTicketBase64')),
        DomainComputerOU: text(get('DomainComputerOU')),

        UseDHCP: bool(get('UseDHCP'), true),
        StaticIP: text(get('StaticIP')),
        Subnet: text(get('Subnet')),
        Gateway: text(get('Gateway')),
        DNSServers: lines(get('DNSServers')),
        StaticAdapter: text(get('InterfaceName')) && !text(get('MacAddress')) ? 'name' : 'mac',
        MacAddress: text(get('MacAddress')),
        InterfaceName: text(get('InterfaceName')),
        HostsEntries: lines(get('HostsEntries')),

        VeeamAdminPassword: text(get('VeeamAdminPassword')),
        VeeamAdminIsTempPassword: bool(get('VeeamAdminIsTempPassword'), false),
        VeeamAdminIsMfaEnabled: bool(get('VeeamAdminIsMfaEnabled'), true),
        VeeamAdminMfaSecretKey: text(get('VeeamAdminMfaSecretKey')),
        VeeamSoIsEnabled: bool(get('VeeamSoIsEnabled'), true),
        VeeamSoIsTempPassword: bool(get('VeeamSoIsTempPassword'), false),
        VeeamSoPassword: text(get('VeeamSoPassword')),
        VeeamSoIsMfaEnabled: bool(get('VeeamSoIsMfaEnabled'), true),
        VeeamSoMfaSecretKey: text(get('VeeamSoMfaSecretKey')),
        VeeamSoRecoveryToken: text(get('VeeamSoRecoveryToken')),

        options: {
            ntp: ntp.trim() !== '' || bool(get('NtpRunSync'), false),
            ha: ema || ha,
            lic,
            users: users.length > 0,
        },
        optionsPhase: 'select',
        // Filled in for the day the option is ticked; written to the ISO only then.
        NtpServer: ntp || 'time.nist.gov\npool.ntp.org',
        NtpRunSync: bool(get('NtpRunSync'), false),
        NtpStrict: bool(get('NtpStrict'), true),
        ExternalManagersInstallationEnabled: ema,
        ExternalManagersInstallationTimeout: num(get('ExternalManagersInstallationTimeout'), 1800),
        HighAvailabilityEnabled: ha,
        HighAvailabilityTimeout: num(get('HighAvailabilityTimeout'), 28800),
        LicenseFile: text(get('LicenseFile')),
        LicenseBase64: text(get('LicenseBase64')),
        users,

        tenants: [],
        keepSecrets: false,
        vspcServiceAccount: VSPC_ATTACH && !!service,
        vspcServicePassword: service ? text(service.password) : '',
        hostManagement: allUsers.some(isHost),
        hostKeyDays: num(hostKey?.validForDays, 365),
        hostPower: Array.isArray(hostKey?.scopes) && hostKey.scopes.includes('power'),
        stepError: '',
        extra,
    };
};

/**
 * Fills the secrets a duplicated configuration lost (they are never kept in the history):
 * account passwords, MFA keys and token from the service, user passwords and API key values
 * from the same generators as the users editor.
 */
export const withFreshSecrets = (form: SeedForm, secrets: SeedSecrets): SeedForm => ({
    ...form,
    VeeamAdminPassword: form.VeeamAdminPassword || secrets.veeamAdminPassword,
    VeeamAdminMfaSecretKey: form.VeeamAdminMfaSecretKey || secrets.veeamAdminMfaSecretKey,
    VeeamSoPassword: form.VeeamSoPassword || secrets.veeamSoPassword,
    VeeamSoMfaSecretKey: form.VeeamSoMfaSecretKey || secrets.veeamSoMfaSecretKey,
    VeeamSoRecoveryToken: form.VeeamSoRecoveryToken || secrets.veeamSoRecoveryToken,
    vspcServicePassword: form.vspcServicePassword || genPassword(),
    users: form.users.map(u => ({
        ...u,
        password: u.password || genPassword(),
        apiKeys: u.apiKeys.map(k => ({ ...k, value: k.value || genApiKeyValue() })),
    })),
});

export const timezoneOf = (form: SeedForm): string =>
    (form.Timezone === TIMEZONE_CUSTOM ? form.TimezoneCustom.trim() : form.Timezone);

/** The autodeploy JSON configuration the service builds from (autodeploy-web form_decode.go). */
export const toConfig = (form: SeedForm): SeedConfig => {
    const vsa = isVsa(form);
    const on = (key: OptionKey) => selectedOptions(form).includes(key);
    const config: SeedConfig = { ...form.extra };
    const set = (key: string, value: unknown) => { config[key] = value; };
    const setText = (key: string, value: string) => { if (value.trim()) { config[key] = value.trim(); } };

    set('ApplianceType', form.ApplianceType);
    set('InstallMode', form.InstallMode);
    if (!vsa) {
        set('VIASingleDisk', form.VIASingleDisk);
    }

    set('Hostname', form.Hostname.trim());
    setText('Timezone', timezoneOf(form));
    if (vsa && form.DomainAddress.trim()) {
        setText('DomainAddress', form.DomainAddress);
        if (form.DomainCred === 'krb') {
            setText('DomainKerberosTicketBase64', form.DomainKerberosTicketBase64);
        } else {
            setText('DomainOneTimePassword', form.DomainOneTimePassword);
        }
        setText('DomainComputerOU', form.DomainComputerOU);
    }

    set('UseDHCP', form.UseDHCP);
    if (!form.UseDHCP) {
        setText('StaticIP', form.StaticIP);
        setText('Subnet', form.Subnet);
        setText('Gateway', form.Gateway);
        set('DNSServers', splitList(form.DNSServers));
        if (form.StaticAdapter === 'name') {
            setText('InterfaceName', form.InterfaceName);
        } else {
            setText('MacAddress', form.MacAddress);
        }
    }
    const hosts = form.HostsEntries.split('\n').map(l => l.trim()).filter(Boolean);
    if (hosts.length > 0) {
        set('HostsEntries', hosts);
    }

    set('VeeamAdminPassword', form.VeeamAdminPassword);
    set('VeeamAdminIsTempPassword', form.VeeamAdminIsTempPassword);
    const adminMfa = form.VeeamAdminIsMfaEnabled && !form.VeeamAdminIsTempPassword;
    set('VeeamAdminIsMfaEnabled', adminMfa);
    if (adminMfa) {
        set('VeeamAdminMfaSecretKey', form.VeeamAdminMfaSecretKey);
    }
    set('VeeamSoIsEnabled', form.VeeamSoIsEnabled);
    if (form.VeeamSoIsEnabled) {
        set('VeeamSoIsTempPassword', form.VeeamSoIsTempPassword);
        setText('VeeamSoPassword', form.VeeamSoPassword);
        const soMfa = form.VeeamSoIsMfaEnabled && !form.VeeamSoIsTempPassword;
        set('VeeamSoIsMfaEnabled', soMfa);
        if (soMfa) {
            set('VeeamSoMfaSecretKey', form.VeeamSoMfaSecretKey);
        }
        if (form.VeeamSoIsMfaEnabled) {
            setText('VeeamSoRecoveryToken', form.VeeamSoRecoveryToken);
        }
    }

    if (on('ntp')) {
        set('NtpServer', splitList(form.NtpServer));
        set('NtpRunSync', form.NtpRunSync);
        set('NtpStrict', form.NtpStrict);
    }
    if (on('ha')) {
        set('ExternalManagersInstallationEnabled', form.ExternalManagersInstallationEnabled);
        set('ExternalManagersInstallationTimeout', Number(form.ExternalManagersInstallationTimeout));
        set('HighAvailabilityEnabled', form.HighAvailabilityEnabled);
        set('HighAvailabilityTimeout', Number(form.HighAvailabilityTimeout));
    }
    if (vsa) {
        set('LicenseVBRTune', on('lic'));
        if (on('lic')) {
            setText('LicenseFile', form.LicenseFile);
            setText('LicenseBase64', form.LicenseBase64);
        }
    }
    const users = on('users') ? form.users.map(u => userToJson(u, vsa)) : [];
    if (VSPC_ATTACH && vsa && form.vspcServiceAccount) {
        users.push(vspcServiceUserJson(form));
    }
    if (form.hostManagement) {
        users.push(hostUserJson(form));
    }
    set('Users', users);
    return config;
};

/** The name autodeploy-web gives this account: the engine finds its key by it. */
export const HOST_USER = 'autodeploy-api';

/** Drawn once per form, so that the review, the secrets sheet and the ISO agree. */
const hostSecrets = new WeakMap<SeedForm, { password: string; key: string; }>();

/**
 * The automation account, as autodeploy-web makes it (internal/config/automation_user.go): no MFA and a permanent
 * password, because its key must work on an appliance nobody has signed in to. It has no backup server role.
 */
export const hostUserJson = (form: SeedForm): Record<string, unknown> => {
    const secrets = hostSecrets.get(form) ?? { password: genPassword(), key: genApiKeyValue() };
    hostSecrets.set(form, secrets);
    return {
        name: HOST_USER,
        password: secrets.password,
        role: ROLE_HA,
        description: 'Appliance Management (autodeploy-vspc)',
        isTempPassword: false,
        isMfaEnabled: false,
        apiKeys: [{
            value: secrets.key,
            name: 'autodeploy-web',
            description: `autodeploy-vspc key for ${form.Hostname.trim()}`,
            scopes: ['monitoring', 'storage', 'appliance', 'network', 'certificates', 'events', 'supportBundles', 'services', 'time', 'tasks', 'security', ...(form.hostPower ? ['power'] : [])],
            validForDays: Math.min(365, Math.max(1, Math.round(Number(form.hostKeyDays)) || 365)),
        }],
    };
};

/**
 * The svc-vspc user as the script reads it. Veeam PowerShell only accepts a Backup Administrator without MFA, and the
 * answer file gives a backup server role to a User, never to a Service Account.
 */
export const vspcServiceUserJson = (form: SeedForm): Record<string, unknown> => ({
    name: VSPC_SERVICE_USER,
    password: form.vspcServicePassword,
    role: ROLE_USER,
    vbrRoles: [VBR_ROLE_HA],
    description: 'VSPC attachment (autodeploy-vspc)',
    isTempPassword: false,
});

// --- Per-step checks (autodeploy-web _validateSeed, validateSeedUsers) ----------
// Light checks so a mistake is shown on its own step; the service stays the authority.

const ipRe = /^\d{1,3}(\.\d{1,3}){3}$/;
const guidRe = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;
const base32Re = /^[A-Z2-7]{16}$/;

export const checkSystem = (form: SeedForm): string => {
    const h = form.Hostname.trim();
    if (!h) {
        return 'Hostname is required.';
    }
    if (!/^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?$/.test(h)) {
        return 'Hostname: letters, digits and hyphens, up to 63 characters (not at start/end).';
    }
    if (form.Timezone === TIMEZONE_CUSTOM && !form.TimezoneCustom.trim()) {
        return 'Type the time zone, or pick one in the list.';
    }
    if (isVsa(form) && form.DomainAddress.trim()) {
        if (h.length > 15) {
            return 'Hostname: 15 characters or fewer when a domain is joined.';
        }
        const krb = form.DomainCred === 'krb';
        if (!(krb ? form.DomainKerberosTicketBase64 : form.DomainOneTimePassword).trim()) {
            return 'Domain join needs a credential: ' + (krb ? 'the Kerberos ticket.' : 'the one-time password.');
        }
    }
    return '';
};

export const checkNetwork = (form: SeedForm): string => {
    if (form.UseDHCP) {
        return '';
    }
    if (!ipRe.test(form.StaticIP.trim())) {
        return 'Valid static IP required.';
    }
    if (!ipRe.test(form.Subnet.trim())) {
        return 'Valid subnet mask required.';
    }
    if (!ipRe.test(form.Gateway.trim())) {
        return 'Valid gateway IP required.';
    }
    if (!form.DNSServers.trim()) {
        return 'At least one DNS server required.';
    }
    if (form.StaticAdapter === 'name' && !form.InterfaceName.trim()) {
        return 'Interface name required.';
    }
    return '';
};

export const checkAccounts = (form: SeedForm): string => {
    const pw = form.VeeamAdminPassword;
    if (pw.length < 15) {
        return 'Admin password must be at least 15 characters.';
    }
    if (!/[A-Z]/.test(pw)) {
        return 'Admin password must contain at least one uppercase letter.';
    }
    if (!/[a-z]/.test(pw)) {
        return 'Admin password must contain at least one lowercase letter.';
    }
    if (!/[0-9]/.test(pw)) {
        return 'Admin password must contain at least one digit.';
    }
    if (!/[^A-Za-z0-9]/.test(pw)) {
        return 'Admin password must contain at least one special character.';
    }
    if (form.VeeamAdminIsMfaEnabled && !form.VeeamAdminIsTempPassword && !base32Re.test(form.VeeamAdminMfaSecretKey)) {
        return 'Admin MFA key: exactly 16 Base32 chars (A-Z, 2-7).';
    }
    if (form.VeeamSoIsEnabled) {
        const so = form.VeeamSoPassword;
        if (so) {
            if (so.length < 15) {
                return 'Security Officer password must be at least 15 characters.';
            }
            if (so === pw) {
                return 'Security Officer password must differ from admin password.';
            }
        } else if (form.VeeamSoIsTempPassword) {
            return 'A temporary Security Officer password needs a password.';
        }
        if (form.VeeamSoIsMfaEnabled && !form.VeeamSoIsTempPassword && !base32Re.test(form.VeeamSoMfaSecretKey)) {
            return 'Security Officer MFA key: exactly 16 Base32 chars (A-Z, 2-7).';
        }
        const token = form.VeeamSoRecoveryToken.trim();
        if (form.VeeamSoIsMfaEnabled && token && !guidRe.test(token)) {
            return 'Security Officer recovery token must be a GUID.';
        }
    }
    return '';
};

export const checkUsers = (users: Array<Record<string, unknown>>, vsa: boolean): string => {
    const seen = new Set<string>();
    for (let i = 0; i < users.length; i++) {
        const u = users[i];
        const at = `User ${i + 1}: `;
        const name = text(u.name);
        if (!name) {
            return at + 'name is required.';
        }
        if (name === 'veeamadmin' || name === 'veeamso') {
            return at + 'the name cannot be veeamadmin or veeamso.';
        }
        if (name.toLowerCase() === HOST_USER) {
            return at + `the name ${HOST_USER} is kept for the account of Appliance Management.`;
        }
        if (name === VSPC_SERVICE_USER) {
            return at + `the name ${VSPC_SERVICE_USER} is kept for the VSPC attachment account.`;
        }
        if (seen.has(name)) {
            return at + `the name "${name}" is used twice.`;
        }
        seen.add(name);
        if (!u.password) {
            return at + 'password is required.';
        }
        if (u.role === ROLE_SA && !vsa) {
            return at + 'Service Account is available on VSA only.';
        }
        if (u.role !== ROLE_HA && u.role !== ROLE_SO && ('isMfaEnabled' in u || 'mfaSecretKey' in u)) {
            return at + 'MFA is only for Host Administrator and Security Officer.';
        }
        if (u.mfaSecretKey && !base32Re.test(text(u.mfaSecretKey))) {
            return at + 'MFA key must be 16 Base32 characters (A-Z, 2-7).';
        }
        if (u.vbrRoles && !vsa) {
            return at + 'VBR roles are for a VSA only.';
        }
        if (Array.isArray(u.apiKeys)) {
            if (u.role !== ROLE_HA) {
                return at + 'API keys are for Host Administrator only.';
            }
            for (let j = 0; j < u.apiKeys.length; j++) {
                const k = u.apiKeys[j] as Record<string, unknown>;
                const kt = `${at}API key ${j + 1}: `;
                if (!k.value) {
                    return kt + 'value is required.';
                }
                if (!k.name) {
                    return kt + 'name is required.';
                }
                if (!(k.scopes as string[]).length) {
                    return kt + 'pick at least one scope.';
                }
                const days = Number(k.validForDays);
                if (!(days >= 1 && days <= 365)) {
                    return kt + 'validity must be 1 to 365 days.';
                }
            }
        }
    }
    return '';
};

export const checkOptions = (form: SeedForm): string => {
    const on = (key: OptionKey) => selectedOptions(form).includes(key);
    if (on('ha')) {
        if (!(Number(form.ExternalManagersInstallationTimeout) > 0)) {
            return 'External managers timeout must be a positive number of seconds.';
        }
        if (!(Number(form.HighAvailabilityTimeout) > 0)) {
            return 'HA timeout must be a positive number of seconds.';
        }
    }
    if (on('lic') && !form.LicenseBase64) {
        return 'Choose the licence file to add.';
    }
    if (on('users')) {
        return checkUsers(form.users.map(u => userToJson(u, isVsa(form))), isVsa(form));
    }
    return '';
};

// --- Review ---------------------------------------------------------------------

/** A text sheet of the secrets to keep, downloaded by the browser only. */
export const secretsSheet = (form: SeedForm, fileName: string): string => {
    const config = toConfig(form);
    const out = [
        `Seed ISO: ${fileName}`,
        `Appliance: ${form.ApplianceType} ${form.Hostname}`,
        `Generated: ${new Date().toISOString()}`,
    ];
    if (config.MacAddress) {
        out.push(`MAC address: ${text(config.MacAddress)} (set it on the VM network card)`);
    }
    out.push('', 'Veeam Administrator (veeamadmin)', `  Password:       ${form.VeeamAdminPassword}`);
    if (config.VeeamAdminMfaSecretKey) {
        out.push(`  MFA secret key: ${text(config.VeeamAdminMfaSecretKey)}`);
    }
    if (form.VeeamSoIsEnabled) {
        out.push('', 'Security Officer (veeamso)', `  Password:       ${text(config.VeeamSoPassword)}`);
        if (config.VeeamSoMfaSecretKey) {
            out.push(`  MFA secret key: ${text(config.VeeamSoMfaSecretKey)}`);
        }
        if (config.VeeamSoRecoveryToken) {
            out.push(`  Recovery token: ${text(config.VeeamSoRecoveryToken)}`);
        }
    }
    if (config.DomainOneTimePassword) {
        out.push('', `Domain ${text(config.DomainAddress)}`, `  One-time password: ${text(config.DomainOneTimePassword)}`);
    }
    (config.Users as Array<Record<string, unknown>>).forEach((user) => {
        out.push('', `User ${text(user.name)} (${text(user.role)})`, `  Password:       ${text(user.password)}`);
        if (user.mfaSecretKey) {
            out.push(`  MFA secret key: ${text(user.mfaSecretKey)}`);
        }
        if (Array.isArray(user.apiKeys)) {
            (user.apiKeys as Array<Record<string, unknown>>).forEach(key => out.push(`  API key ${text(key.name)}: ${text(key.value)}`));
        }
    });
    return out.join('\r\n') + '\r\n';
};
