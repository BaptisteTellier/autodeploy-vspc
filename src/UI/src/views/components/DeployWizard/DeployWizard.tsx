/**
 * "New Deployment" wizard: the Deploy page of autodeploy-web, in VSPC, for a tenant.
 * Tenant & topology → Hypervisor (saved connection or fields, "Connect" fills the lists) →
 * Nodes (one seed build per VM) → Installer ISO → Wiring & VSPC → Review → Launch.
 */

import React, { useEffect, useRef, useState } from 'react';
import { CONTROL_WIDTH, Checkbox, Combobox, DIALOG_SIZE, FieldLayout, FormTitle, LinkButton, NumberInput, PasswordInput, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, STATUSES, StackView, StatusIcon, TEXT_VIEW, TEXT_WEIGHT, Text, TextInput } from '@veeam/components';
import { DialogWizard, useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import type { DialogWizardStep, WizardStepData } from '@veeam-vspc/shared/components';
import type { FieldLayoutControlElementProps } from '@veeam/components';
import { BORDER } from '#/views/components/styles';
import type { TemplateLang } from '#/configs/languages';

import { format, seedApi } from '#/core/api';
import { deployApi, errorMessage } from '#/core/deploy-api';
import { VSPC_ATTACH } from '#/core/features';
import {
    canAdd, checkHypervisor, checkIso, checkNodes, checkTopology, checkWiring, hypervisorFields, isoFolderOf, isOn, KINDS, kindOf, networkOf,
    PROVIDERS, providerOf, ROLE_LABELS, ROLE_TYPES, syncSlots, toStartRequest, VM_VLAN,
} from './deploy-form';

import { TIMEZONES } from '#/views/components/SeedWizard/seed-form';
import { StepTop } from '#/views/components/StepTop';

import type { BuildInfo, Tenant } from '#/core/api';
import type { Connection, DeploymentRecord, Targets } from '#/core/deploy-api';
import type { DeployForm, FieldDef } from './deploy-form';

const column = STACK_DIRECTION.column;
const box: React.CSSProperties = { border: BORDER, borderRadius: 6, padding: 12, width: '100%', boxSizing: 'border-box' };
const grid2: React.CSSProperties = { display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: '8px 16px' };

export interface DeployWizardProps {
    form: DeployForm;
    status: { attachAvailable: boolean; attachProblem: string | null; };
    onStarted: (record: DeploymentRecord) => void;
    deactivate: () => void;
}

/** Re-renders the step shown (set by the step). */
const refreshers = new WeakMap<DeployForm, () => void>();
const useRefresh = (form: DeployForm) => {
    const [, setVersion] = useState(0);
    const refresh = () => setVersion(v => v + 1);
    useEffect(() => {
        refreshers.set(form, refresh);
        return () => { refreshers.delete(form); };
    }, [form]);
    return refresh;
};

const checked = (check: (form: DeployForm) => string) => ({ data }: WizardStepData<DeployForm>): boolean => {
    data.stepError = check(data);
    refreshers.get(data)?.();
    return !data.stepError;
};

const Note: React.FC<{ status: STATUSES; children: React.ReactNode; }> = ({ status, children }) => (
    <StackView gap={STACK_GAP.s}>
        <StatusIcon status={status} />
        <Text view={status === STATUSES.error ? TEXT_VIEW.error : TEXT_VIEW.primary}>{children}</Text>
    </StackView>
);

/** The reason Next was refused, brought into view: the step may be longer than the dialog. */
const StepError: React.FC<{ form: DeployForm; }> = ({ form }) => {
    const ref = useRef<HTMLDivElement>(null);
    useEffect(() => { ref.current?.scrollIntoView({ block: 'nearest' }); }, [form.stepError]);
    return form.stepError ? <div ref={ref}><Note status={STATUSES.error}>{form.stepError}</Note></div> : null;
};

const Labeled: React.FC<{ label: string; children: React.ReactElement<FieldLayoutControlElementProps>; }> = ({ label, children }) => (
    <FieldLayout label={`${label}:`}>{children}</FieldLayout>
);

/** One deploy field: a list when "Connect" found values, else free text; a box for a check field. */
const Field: React.FC<{ form: DeployForm; def: FieldDef; onChange: () => void; }> = ({ form, def, onChange }) => {
    const value = form.fields[def.name] ?? '';
    const set = (v: string) => {
        if (v) { form.fields[def.name] = v; } else { delete form.fields[def.name]; }
        onChange();
    };
    if (def.kind === 'check') {
        return <Checkbox checked={!!value} onChange={on => set(on ? 'on' : '')}>{def.label}</Checkbox>;
    }
    const options = def.discover ? form.options[def.name] : undefined;
    let control: React.ReactElement<FieldLayoutControlElementProps>;
    if (options && options.length > 0) {
        const data = options.some(o => o.value === value) || !value ? options : [{ value, label: value }, ...options];
        control = (
            <Combobox<{ value: string; label?: string; }, string>
                width={CONTROL_WIDTH.l}
                data={[{ value: '', label: '—' }, ...data]}
                value={value}
                valueGetter={o => o.value}
                textGetter={o => o.label || o.value || '—'}
                onChange={v => set(v ?? '')}
            />
        );
    } else if (def.kind === 'password') {
        control = <PasswordInput width={CONTROL_WIDTH.l} value={value} hasEye onChange={set} autocomplete='new-password' />;
    } else {
        control = <TextInput width={CONTROL_WIDTH.l} value={value} placeholder={def.placeholder} onChange={set} />;
    }
    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.xs}>
            <Labeled label={def.label}>{control}</Labeled>
            {def.hint && <Text view={TEXT_VIEW.secondary}>{def.hint}</Text>}
        </StackView>
    );
};

// --- Step 1: tenant and topology -------------------------------------------------------

const TopologyStep: React.FC<{ form: DeployForm; tenants: Tenant[]; }> = ({ form, tenants }) => {
    const lang = useGlobalLang<TemplateLang>();
    const refresh = useRefresh(form);
    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <Labeled label={lang.DEPLOY_TENANT}>
                <Combobox<Tenant, string>
                    width={CONTROL_WIDTH.l}
                    data={tenants}
                    value={form.tenantUid}
                    valueGetter={t => t.uid}
                    textGetter={t => t.name}
                    placeholder={lang.DEPLOY_TENANT_PICK}
                    onChange={(uid) => { form.tenantUid = uid ?? ''; form.slots.forEach((s) => { s.buildId = ''; }); refresh(); }}
                />
            </Labeled>
            <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_TENANT_HINT}</Text>
            <Labeled label={lang.DEPLOY_TOPOLOGY}>
                <Combobox<typeof KINDS[number], string>
                    width={CONTROL_WIDTH.l}
                    data={KINDS}
                    value={form.kind}
                    valueGetter={k => k.id}
                    textGetter={k => k.label}
                    onChange={(id) => { form.kind = id ?? 'vsa'; syncSlots(form); refresh(); }}
                />
            </Labeled>
            {(canAdd(form.kind, 'VIA-Proxy') || canAdd(form.kind, 'VIA-HR')) && (
                <div style={grid2}>
                    {canAdd(form.kind, 'VIA-Proxy') && <Labeled label={lang.DEPLOY_EXTRA_PROXIES}>
                        <NumberInput value={form.extraProxies} minValue={0} maxValue={8} onChange={(v) => { form.extraProxies = v ?? 0; syncSlots(form); refresh(); }} />
                    </Labeled>}
                    {canAdd(form.kind, 'VIA-HR') && <Labeled label={lang.DEPLOY_EXTRA_REPOS}>
                        <NumberInput value={form.extraRepos} minValue={0} maxValue={8} onChange={(v) => { form.extraRepos = v ?? 0; syncSlots(form); refresh(); }} />
                    </Labeled>}
                </div>
            )}
            <Text>{format(lang.DEPLOY_VMS, form.slots.length, form.slots.map(s => ROLE_LABELS[s.role]).join(', '))}</Text>
            <StepError form={form} />
        </StackView>
    );
};

// --- Step 2: hypervisor ---------------------------------------------------------------

const HypervisorStep: React.FC<{ form: DeployForm; connections: Connection[]; }> = ({ form, connections }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const transport = transportService as any;
    const refresh = useRefresh(form);
    const [busy, setBusy] = useState('');
    const [result, setResult] = useState<{ ok: boolean; message: string; } | null>(null);
    const provider = providerOf(form.provider);
    const saved = connections.filter(c => c.provider === form.provider);

    const pickConnection = (name: string) => {
        form.connection = name;
        const c = connections.find(x => x.name === name);
        if (c) {
            Object.entries(c.fields).forEach(([k, v]) => { form.fields[k] = v; });
            Object.entries(c.checks ?? {}).forEach(([k, on]) => { if (on) { form.fields[k] = 'on'; } else { delete form.fields[k]; } });
        }
        form.options = {};
        setResult(null);
        refresh();
        // With its password saved, the connection needs nothing more: fill the lists at once.
        if (c?.saved?.length) { run(provider.canDiscover ? 'connect' : 'test'); }
    };

    const run = (what: 'test' | 'connect') => {
        setBusy(what);
        setResult(null);
        const call = what === 'test'
            ? deployApi.test(transport, hypervisorFields(form))
            : deployApi.discover(transport, hypervisorFields(form)).then((r) => {
                if (r.ok) { form.options = r.resources ?? {}; }
                return { ok: r.ok, message: r.ok ? lang.DEPLOY_CONNECTED : r.message };
            });
        call.then(setResult)
            .catch(e => setResult({ ok: false, message: errorMessage(e, lang.ERROR) }))
            .finally(() => setBusy(''));
    };

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <Note status={STATUSES.info}>{lang.DEPLOY_HV_REACH}</Note>
            <Labeled label={lang.DEPLOY_PROVIDER}>
                <Combobox<typeof PROVIDERS[number], string>
                    width={CONTROL_WIDTH.l}
                    data={PROVIDERS}
                    value={form.provider}
                    valueGetter={p => p.id}
                    textGetter={p => p.label + (p.experimental ? ` (${lang.EXPERIMENTAL})` : '')}
                    onChange={(id) => { form.provider = id ?? 'vsphere'; form.connection = ''; form.options = {}; refresh(); }}
                />
            </Labeled>
            {saved.length > 0 && (
                <Labeled label={lang.DEPLOY_SAVED_CONNECTION}>
                    <Combobox<{ name: string; label: string; }, string>
                        width={CONTROL_WIDTH.l}
                        data={[{ name: '', label: lang.DEPLOY_NO_CONNECTION }, ...saved.map(c => ({ name: c.name, label: c.name + (c.saved?.length ? ` (${lang.PASSWORD_SAVED})` : '') }))]}
                        value={form.connection}
                        valueGetter={c => c.name}
                        textGetter={c => c.label}
                        onChange={name => pickConnection(name ?? '')}
                    />
                </Labeled>
            )}
            <FormTitle>{lang.DEPLOY_CONNECTION}</FormTitle>
            <div style={grid2}>
                {provider.connection.map(def => (
                    <Field key={def.name} form={form} def={def.kind === 'password' && form.connection ? { ...def, hint: lang.DEPLOY_PASSWORD_FROM_CONNECTION } : def} onChange={refresh} />
                ))}
            </div>
            <StackView gap={STACK_GAP.m}>
                <LinkButton onClick={() => run('test')} disabled={!!busy}>{lang.DEPLOY_TEST}</LinkButton>
                {provider.canDiscover && <LinkButton onClick={() => run('connect')} disabled={!!busy}>{lang.DEPLOY_CONNECT}</LinkButton>}
                {busy && <Text view={TEXT_VIEW.secondary}>{lang.PLEASE_WAIT}</Text>}
            </StackView>
            {result && <Note status={result.ok ? STATUSES.success : STATUSES.error}>{result.message}</Note>}

            <FormTitle>{lang.DEPLOY_PLACEMENT}</FormTitle>
            <div style={grid2}>
                {[...provider.placement, VM_VLAN].map(def => <Field key={def.name} form={form} def={def} onChange={refresh} />)}
            </div>

            {!form.connection && (
                <div style={box}>
                    <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                        <Text weight={TEXT_WEIGHT.semiBold}>{lang.DEPLOY_SAVE_CONNECTION}</Text>
                        <Labeled label={lang.DEPLOY_CONNECTION_NAME}>
                            <TextInput width={CONTROL_WIDTH.l} value={form.saveAs} placeholder={lang.OPTIONAL} onChange={(v) => { form.saveAs = v; refresh(); }} />
                        </Labeled>
                        <Checkbox checked={form.savePassword} onChange={(on) => { form.savePassword = on; refresh(); }}>{lang.DEPLOY_SAVE_PASSWORD}</Checkbox>
                        <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_SAVE_PASSWORD_HINT}</Text>
                    </StackView>
                </div>
            )}
            <StepError form={form} />
        </StackView>
    );
};

// --- Step 3: nodes --------------------------------------------------------------------

const NodesStep: React.FC<{ form: DeployForm; builds: BuildInfo[]; }> = ({ form, builds }) => {
    const lang = useGlobalLang<TemplateLang>();
    const refresh = useRefresh(form);
    const forTenant = builds.filter(b => b.tenants?.some(t => t.uid === form.tenantUid));
    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_NODES_HINT}</Text>
            {forTenant.length === 0 && <Note status={STATUSES.warning}>{lang.DEPLOY_NO_BUILDS}</Note>}
            {form.slots.map((slot, i) => {
                const usable = forTenant.filter(b => ROLE_TYPES[slot.role].includes(b.applianceType));
                return (
                    <div key={i} style={box}>
                        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                            <Text weight={TEXT_WEIGHT.semiBold}>{format(lang.DEPLOY_NODE, i + 1, ROLE_LABELS[slot.role])}</Text>
                            <Labeled label={lang.DEPLOY_BUILD}>
                                <Combobox<BuildInfo, string>
                                    width={CONTROL_WIDTH.l}
                                    data={usable}
                                    value={slot.buildId}
                                    valueGetter={b => b.id}
                                    textGetter={b => `${b.hostname} · ${b.network} · ${new Date(b.createdAt).toLocaleDateString()}${b.keepsSecrets ? ' · 🔒' : ''}`}
                                    placeholder={usable.length ? lang.DEPLOY_BUILD_PICK : lang.DEPLOY_NO_BUILD_FOR_ROLE}
                                    onChange={(id) => { slot.buildId = id ?? ''; refresh(); }}
                                />
                            </Labeled>
                            <div style={{ ...grid2, gridTemplateColumns: 'repeat(4, minmax(0, 1fr))' }}>
                                <Labeled label='vCPUs'><NumberInput value={slot.cpus} minValue={1} maxValue={64} onChange={(v) => { slot.cpus = v ?? 0; refresh(); }} /></Labeled>
                                <Labeled label='Memory (MiB)'><NumberInput value={slot.memory} minValue={1024} maxValue={524288} onChange={(v) => { slot.memory = v ?? 0; refresh(); }} /></Labeled>
                                <Labeled label='Disk 1 (GiB)'><NumberInput value={slot.disk0} minValue={1} onChange={(v) => { slot.disk0 = v ?? 0; refresh(); }} /></Labeled>
                                <Labeled label='Disk 2 (GiB)'><NumberInput value={slot.disk1} minValue={1} onChange={(v) => { slot.disk1 = v ?? 0; refresh(); }} /></Labeled>
                            </div>
                        </StackView>
                    </div>
                );
            })}
            <StepError form={form} />
        </StackView>
    );
};

/** Keeps the place of the ISOs with the saved connection; a failure only means typing it again next time. */
const rememberIsoPath = (transport: any, form: DeployForm) => {
    const field = providerOf(form.provider).iso;
    if (form.connection && field) { deployApi.saveIsoPath(transport, form.connection, form.fields[field] ?? '').catch(() => undefined); }
};

// --- Step 4: installer ISO ------------------------------------------------------------

const IsoStep: React.FC<{ form: DeployForm; }> = ({ form }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const refresh = useRefresh(form);
    const [isos, setIsos] = useState<string[] | null>(null);
    const [message, setMessage] = useState('');
    const [failed, setFailed] = useState(false);
    const roles = form.slots.map(s => s.role);

    // A list that works proves the path: keep it with the saved connection.
    const load = (quiet = false) => {
        // The engine lists the folder as it is given: an empty one ends in a raw PowerShell error.
        const folder = isoFolderOf(form.provider);
        if (folder && !(form.fields[folder] ?? '').trim()) {
            if (quiet) { return; }
            setFailed(true);
            setMessage(lang.DEPLOY_ISO_NO_FOLDER);
            return;
        }
        setFailed(false);
        setMessage(lang.PLEASE_WAIT);
        deployApi.isos(transportService as any, hypervisorFields(form))
            .then((r) => { setIsos(r.isos ?? []); setFailed(!r.ok); if (r.ok) { rememberIsoPath(transportService as any, form); } setMessage(r.ok ? format(lang.DEPLOY_ISOS_FOUND, (r.isos ?? []).length) : r.message); })
            .catch((e) => { setFailed(true); setMessage(errorMessage(e, lang.ERROR)); });
    };
    useEffect(() => { if (form.connection) { load(true); } }, []);
    const isoField = (name: string, label: string) => (
        <Labeled label={label}>
            {isos && isos.length > 0
                ? (
                    <Combobox<string, string>
                        width={CONTROL_WIDTH.l}
                        data={form.fields[name] && !isos.includes(form.fields[name]) ? [form.fields[name], ...isos] : isos}
                        value={form.fields[name] ?? ''}
                        valueGetter={x => x}
                        textGetter={x => x}
                        onChange={(v) => { form.fields[name] = v ?? ''; refresh(); }}
                    />
                )
                : <TextInput width={CONTROL_WIDTH.l} value={form.fields[name] ?? ''} placeholder='VeeamSoftwareAppliance_13.2.x.iso' onChange={(v) => { form.fields[name] = v; refresh(); }} />}
        </Labeled>
    );

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_ISO_HINT}</Text>
            <LinkButton onClick={() => load()}>{lang.DEPLOY_ISO_LOAD}</LinkButton>
            {message && (failed ? <Note status={STATUSES.error}>{message}</Note> : <Text view={TEXT_VIEW.secondary}>{message}</Text>)}
            {roles.includes('VSA') && isoField('vsa_base_iso', lang.DEPLOY_ISO_VSA)}
            {roles.some(r => r !== 'VSA') && isoField('via_base_iso', lang.DEPLOY_ISO_VIA)}
            <StepError form={form} />
        </StackView>
    );
};

/** The backup server that a proxy or a repository is added to, and the way to it. */
const TargetVbr: React.FC<{ form: DeployForm; onChange: () => void; }> = ({ form, onChange }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const transport = transportService as any;
    const [targets, setTargets] = useState<Targets | null>(null);
    const [result, setResult] = useState<{ ok: boolean; message: string; } | null>(null);
    const [busy, setBusy] = useState(false);
    const f = (def: FieldDef) => <Field key={def.name} form={form} def={def} onChange={onChange} />;
    const pick = (name: string, value: string | undefined) => { form.fields[name] = value ?? ''; setResult(null); onChange(); };

    useEffect(() => {
        let active = true;
        deployApi.targets(transport)
            .then(t => active && setTargets(t))
            .catch(e => active && setTargets({ problem: errorMessage(e, lang.ERROR), servers: [], deployed: [] }));
        return () => { active = false; };
    }, []);

    const test = () => {
        setBusy(true);
        setResult(null);
        deployApi.testTarget(transport, form.fields.target_vspc_agent ?? '')
            .then(setResult)
            .catch(e => setResult({ ok: false, message: errorMessage(e, lang.ERROR) }))
            .finally(() => setBusy(false));
    };
    // The servers of the chosen tenant first.
    const servers = [...(targets?.servers ?? [])].sort((a, b) => Number(b.organizationUid === form.tenantUid) - Number(a.organizationUid === form.tenantUid));
    const modes: Array<[DeployForm['targetMode'], string]> = [['direct', lang.TARGET_DIRECT], ['deployed', lang.TARGET_DEPLOYED], ['vspc', lang.TARGET_VSPC]];

    return (
        <div style={box}>
            <div style={{ display: 'grid', gap: 12 }}>
                <Text weight={TEXT_WEIGHT.semiBold}>{lang.DEPLOY_TARGET_VBR}</Text>
                <Labeled label={lang.TARGET_MODE}>
                    <Combobox<[DeployForm['targetMode'], string], DeployForm['targetMode']>
                        width={CONTROL_WIDTH.l}
                        data={modes}
                        value={form.targetMode}
                        valueGetter={m => m[0]}
                        textGetter={m => m[1]}
                        onChange={(m) => { form.targetMode = m ?? 'direct'; setResult(null); onChange(); }}
                    />
                </Labeled>
                {form.targetMode === 'direct' && (
                    <div style={grid2}>
                        {f({ name: 'target_address', label: 'VBR address (IP or hostname)', kind: 'text' })}
                        {f({ name: 'target_port', label: 'Port (default 9419)', kind: 'number', placeholder: '9419' })}
                        {f({ name: 'target_user', label: 'Username (default veeamadmin)', kind: 'text' })}
                        {f({ name: 'target_password', label: 'Password', kind: 'password' })}
                        {f({ name: 'target_insecure', label: 'Skip TLS verification', kind: 'check' })}
                    </div>
                )}
                {form.targetMode !== 'direct' && !targets && <Text view={TEXT_VIEW.secondary}>{lang.PLEASE_WAIT}</Text>}
                {form.targetMode === 'deployed' && targets && (
                    <Labeled label={lang.TARGET_VSA}>
                        <Combobox<Targets['deployed'][number], string>
                            width={CONTROL_WIDTH.l}
                            data={targets.deployed}
                            value={form.fields.target_deployment ?? ''}
                            valueGetter={d => d.deploymentId}
                            textGetter={d => [d.name, d.address, d.tenant].filter(Boolean).join(' · ')}
                            placeholder={targets.deployed.length ? lang.TARGET_PICK : lang.TARGET_NO_DEPLOYED}
                            onChange={id => pick('target_deployment', id)}
                        />
                    </Labeled>
                )}
                {form.targetMode === 'vspc' && targets && (
                    <>
                        <Note status={STATUSES.info}>{lang.TARGET_VSPC_HINT}</Note>
                        {targets.problem && <Note status={STATUSES.error}>{targets.problem}</Note>}
                        <Labeled label={lang.TARGET_SERVER}>
                            <Combobox<Targets['servers'][number], string>
                                width={CONTROL_WIDTH.l}
                                data={servers}
                                value={form.fields.target_vspc_agent ?? ''}
                                valueGetter={x => x.agentUid}
                                textGetter={x => [x.name, x.version, x.tenant].filter(Boolean).join(' · ')}
                                placeholder={servers.length ? lang.TARGET_PICK : lang.TARGET_NO_SERVER}
                                onChange={id => pick('target_vspc_agent', id)}
                            />
                        </Labeled>
                        <StackView gap={STACK_GAP.m}>
                            <LinkButton disabled={busy || !form.fields.target_vspc_agent} onClick={test}>{lang.DEPLOY_TEST}</LinkButton>
                            <LinkButton onClick={() => window.open('https://helpcenter.veeam.com/docs/vac/provider_admin/configure_access.html', '_blank', 'noopener')}>{lang.TARGET_DOC}</LinkButton>
                        </StackView>
                        {busy && <Text view={TEXT_VIEW.secondary}>{lang.PLEASE_WAIT}</Text>}
                        {result && <Note status={result.ok ? STATUSES.success : STATUSES.error}>{result.message}</Note>}
                    </>
                )}
            </div>
        </div>
    );
};

// --- Step 5: wiring and VSPC ----------------------------------------------------------

const WiringStep: React.FC<{ form: DeployForm; builds: BuildInfo[]; status: DeployWizardProps['status']; }> = ({ form, builds, status }) => {
    const lang = useGlobalLang<TemplateLang>();
    const refresh = useRefresh(form);
    const kind = kindOf(form.kind);
    const wire = isOn(form, 'wire') || !!kind.standalone;
    const f = (def: FieldDef) => <Field key={def.name} form={form} def={def} onChange={refresh} />;
    const vsaWithoutSecrets = form.slots
        .filter(s => s.role === 'VSA')
        .map(s => builds.find(b => b.id === s.buildId))
        .filter((b): b is BuildInfo => !!b && !b.keepsSecrets);
    const vsaBuild = builds.find(b => b.id === form.slots.find(s => s.role === 'VSA')?.buildId);
    // The VSA account follows the build's attachment account (svc-vspc) until the admin types one.
    if (!form.attachUserTouched) {
        form.attach.vbrUser = vsaBuild?.attachUser ?? 'veeamadmin';
    }

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <div style={{ display: 'grid', gap: 12 }}>
                {f({ name: 'wire_timeout', label: lang.DEPLOY_WAIT, kind: 'number', placeholder: '45', hint: lang.DEPLOY_WAIT_HINT })}
                {form.slots.some(s => builds.find(b => b.id === s.buildId)?.hostManagement) && (
                    <div style={box}>
                        <Text weight={TEXT_WEIGHT.semiBold}>{lang.DEPLOY_HOST_SETTINGS}</Text>
                        <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_HOST_SETTINGS_HINT}</Text>
                        <div style={{ ...grid2, marginTop: 8 }}>
                            <Labeled label={lang.TIMEZONE}>
                                <Combobox<[string, string], string>
                                    width={CONTROL_WIDTH.l}
                                    data={[['', lang.DEPLOY_KEEP_BUILD], ...TIMEZONES]}
                                    value={form.fields.hmc_timezone ?? ''}
                                    valueGetter={z => z[0]}
                                    textGetter={z => z[1]}
                                    onChange={(v) => { form.fields.hmc_timezone = v ?? ''; refresh(); }}
                                />
                            </Labeled>
                            {f({ name: 'hmc_max_age', label: lang.APPL_PASSWORD_AGE, kind: 'number', placeholder: lang.DEPLOY_KEEP, hint: lang.APPL_PASSWORD_AGE_HINT })}
                        </div>
                    </div>
                )}
            </div>
            {!kind.standalone && f({ name: 'wire', label: lang.DEPLOY_WIRE, kind: 'check' })}
            {!(kind.standalone && form.targetMode === 'vspc') && <Note status={STATUSES.warning}>{lang.DEPLOY_WIRE_PREREQ}</Note>}
            {wire && (
                <>
                    <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_WIRE_HINT}</Text>
                    {kind.standalone && <TargetVbr form={form} onChange={refresh} />}
                    {kind.ha && (
                        <div style={grid2}>
                            {f({ name: 'cluster_dns', label: 'HA cluster DNS name', kind: 'text' })}
                            {f({ name: 'cluster_endpoint', label: 'HA cluster IP (VIP)', kind: 'text', hint: 'Free floating IP for the cluster, distinct from both node IPs.' })}
                        </div>
                    )}
                    {vsaWithoutSecrets.map(b => (
                        <Labeled key={b.id} label={format(lang.DEPLOY_ADMIN_PASSWORD, b.hostname)}>
                            <PasswordInput width={CONTROL_WIDTH.l} value={form.adminPasswords[b.id] ?? ''} hasEye onChange={(v) => { form.adminPasswords[b.id] = v; refresh(); }} />
                        </Labeled>
                    ))}

                    {/* Settings of the whole backup server: the engine leaves an existing one as it is. */}
                    {!kind.standalone && (<>
                    <div style={box}>
                        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                            {f({ name: 'wire_node_exporter', label: 'Enable node_exporter (Prometheus metrics endpoint)', kind: 'check' })}
                            {isOn(form, 'wire_node_exporter') && (
                                <div style={grid2}>
                                    {f({ name: 'wire_node_exporter_tls', label: 'Serve metrics over TLS', kind: 'check' })}
                                    <span />
                                    {f({ name: 'wire_node_exporter_user', label: 'Basic-auth user (optional)', kind: 'text' })}
                                    {f({ name: 'wire_node_exporter_pass', label: 'Basic-auth password (optional)', kind: 'password' })}
                                </div>
                            )}
                        </StackView>
                    </div>
                    <div style={box}>
                        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                            <Checkbox checked={form.syslog} onChange={(on) => { form.syslog = on; refresh(); }}>{lang.DEPLOY_SYSLOG}</Checkbox>
                            {form.syslog && <div style={grid2}>
                                {f({ name: 'wire_syslog_server', label: 'Syslog server', kind: 'text' })}
                                {f({ name: 'wire_syslog_port', label: 'Port', kind: 'number', placeholder: '514' })}
                            </div>}
                            {form.syslog && (
                                <Labeled label='Protocol'>
                                    <Combobox<string, string>
                                        width={CONTROL_WIDTH.l}
                                        data={['udp', 'tcp', 'tls']}
                                        value={form.fields.wire_syslog_protocol ?? 'udp'}
                                        valueGetter={x => x}
                                        textGetter={x => x.toUpperCase()}
                                        onChange={(v) => { form.fields.wire_syslog_protocol = v ?? 'udp'; refresh(); }}
                                    />
                                </Labeled>
                            )}
                        </StackView>
                    </div>
                    <div style={box}>
                        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                            {f({ name: 'wire_s3', label: 'Add an S3 / object-storage repository', kind: 'check' })}
                            {isOn(form, 'wire_s3') && (
                                <div style={grid2}>
                                    {f({ name: 'wire_s3_compatible', label: 'S3-compatible (needs an endpoint URL)', kind: 'check' })}
                                    {f({ name: 'wire_s3_endpoint', label: 'Endpoint URL', kind: 'text' })}
                                    {f({ name: 'wire_s3_region', label: 'Region', kind: 'text' })}
                                    {f({ name: 'wire_s3_name', label: 'Repository name', kind: 'text' })}
                                    {f({ name: 'wire_s3_bucket', label: 'Bucket', kind: 'text' })}
                                    {f({ name: 'wire_s3_folder', label: 'Folder', kind: 'text' })}
                                    {f({ name: 'wire_s3_access_key', label: 'Access key', kind: 'password' })}
                                    {f({ name: 'wire_s3_secret_key', label: 'Secret key', kind: 'password' })}
                                    {f({ name: 'wire_s3_immutable_days', label: 'Immutability (days, 0 = off)', kind: 'number', placeholder: '0' })}
                                    <Labeled label={lang.DEPLOY_S3_MOUNT}>
                                        <Combobox<string, string>
                                            width={CONTROL_WIDTH.l}
                                            data={['', ...form.slots.filter(x => x.role === 'VIA-Proxy').flatMap(x => builds.find(b => b.id === x.buildId)?.hostname ?? [])]}
                                            value={form.fields.wire_s3_mount_node ?? ''}
                                            valueGetter={x => x}
                                            textGetter={x => x || lang.DEPLOY_S3_MOUNT_AUTO}
                                            onChange={(v) => { form.fields.wire_s3_mount_node = v ?? ''; refresh(); }}
                                        />
                                    </Labeled>
                                    {f({ name: 'wire_s3_overwrite', label: 'Take over if the bucket is used by another backup server', kind: 'check' })}
                                </div>
                            )}
                        </StackView>
                    </div>
                    </>)}
                </>
            )}

            {VSPC_ATTACH && !kind.standalone && (
                <div style={box}>
                    <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                        <Checkbox
                            checked={form.attach.enabled}
                            disabled={!status.attachAvailable}
                            onChange={(on) => { form.attach.enabled = on; refresh(); }}
                        >
                            {`${lang.DEPLOY_ATTACH} (${lang.EXPERIMENTAL})`}
                        </Checkbox>
                        <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_ATTACH_HINT}</Text>
                        {!status.attachAvailable && status.attachProblem && <Note status={STATUSES.warning}>{status.attachProblem}</Note>}
                        {form.attach.enabled && vsaBuild && (vsaBuild.externalManagers
                            ? <Note status={STATUSES.success}>{format(lang.DEPLOY_ATTACH_EM_ON, vsaBuild.fileName)}</Note>
                            : <Note status={STATUSES.error}>{format(lang.DEPLOY_ATTACH_EM_OFF, vsaBuild.fileName)}</Note>
                        )}
                        {form.attach.enabled && vsaBuild && !vsaBuild.attachUser && (
                            <Note status={STATUSES.warning}>{format(lang.DEPLOY_ATTACH_NO_SERVICE, vsaBuild.fileName)}</Note>
                        )}
                        {form.attach.enabled && (
                            <div style={grid2}>
                                <Labeled label={lang.DEPLOY_ATTACH_GATEWAY}><TextInput width={CONTROL_WIDTH.l} value={form.attach.gateway} onChange={(v) => { form.attach.gateway = v; refresh(); }} /></Labeled>
                                <Labeled label={lang.DEPLOY_ATTACH_THUMBPRINT}><TextInput width={CONTROL_WIDTH.l} value={form.attach.gatewayThumbprint} placeholder={lang.DEPLOY_ATTACH_THUMBPRINT_HINT} onChange={(v) => { form.attach.gatewayThumbprint = v; refresh(); }} /></Labeled>
                                <Labeled label={lang.DEPLOY_ATTACH_PORT}><NumberInput value={form.attach.port} minValue={1} maxValue={65535} onChange={(v) => { form.attach.port = v ?? 6180; refresh(); }} /></Labeled>
                                <Labeled label={lang.DEPLOY_ATTACH_USER}><TextInput width={CONTROL_WIDTH.l} value={form.attach.tenantUser} onChange={(v) => { form.attach.tenantUser = v; refresh(); }} /></Labeled>
                                <Labeled label={lang.DEPLOY_ATTACH_PASSWORD}><PasswordInput width={CONTROL_WIDTH.l} value={form.attach.tenantPassword} hasEye onChange={(v) => { form.attach.tenantPassword = v; refresh(); }} /></Labeled>
                                <Labeled label={lang.DEPLOY_ATTACH_VBR_USER}><TextInput width={CONTROL_WIDTH.l} value={form.attach.vbrUser} onChange={(v) => { form.attach.vbrUser = v; form.attachUserTouched = true; refresh(); }} /></Labeled>
                                <Labeled label={lang.DEPLOY_ATTACH_VBR_PASSWORD}><PasswordInput width={CONTROL_WIDTH.l} value={form.attach.vbrPassword} hasEye placeholder={lang.DEPLOY_ATTACH_VBR_PASSWORD_HINT} onChange={(v) => { form.attach.vbrPassword = v; refresh(); }} /></Labeled>
                            </div>
                        )}
                    </StackView>
                </div>
            )}
            <StepError form={form} />
        </StackView>
    );
};

// --- Step 6: review -------------------------------------------------------------------

const ReviewStep: React.FC<{ form: DeployForm; builds: BuildInfo[]; tenants: Tenant[]; }> = ({ form, builds, tenants }) => {
    const lang = useGlobalLang<TemplateLang>();
    useRefresh(form);
    const kind = kindOf(form.kind);
    const problems = [checkTopology(form), checkHypervisor(form), checkNodes(form, builds), checkIso(form), checkWiring(form, builds)].filter(Boolean);
    const cell: React.CSSProperties = { padding: '3px 12px 3px 0', verticalAlign: 'top' };
    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            {problems.map(p => <Note key={p} status={STATUSES.error}>{p}</Note>)}
            <table style={{ borderCollapse: 'collapse' }}>
                <tbody>
                    <tr><td style={cell}>{lang.DEPLOY_TENANT}</td><td style={cell}>{tenants.find(t => t.uid === form.tenantUid)?.name ?? '—'}</td></tr>
                    <tr><td style={cell}>{lang.DEPLOY_TOPOLOGY}</td><td style={cell}>{kind.label}</td></tr>
                    <tr><td style={cell}>{lang.DEPLOY_PROVIDER}</td><td style={cell}>{providerOf(form.provider).label}{form.connection ? ` · ${form.connection}` : ''}</td></tr>
                    <tr><td style={cell}>{lang.DEPLOY_VM_NETWORK}</td><td style={cell}><b>{networkOf(form.provider, form.fields)}</b></td></tr>
                    <tr><td style={cell}>{lang.DEPLOY_WIRE_SHORT}</td><td style={cell}>{isOn(form, 'wire') || kind.standalone ? lang.YES : lang.NO}</td></tr>
                    {VSPC_ATTACH && <tr><td style={cell}>{lang.DEPLOY_ATTACH_SHORT}</td><td style={cell}>{form.attach.enabled ? `${form.attach.gateway}:${form.attach.port}` : lang.NO}</td></tr>}
                </tbody>
            </table>
            <table style={{ borderCollapse: 'collapse' }}>
                <thead><tr>{['#', 'Role', 'Build', 'IP', lang.DEPLOY_VM_NETWORK, 'vCPU', 'MiB', 'Disks'].map(h => <th key={h} style={{ ...cell, textAlign: 'left' }}>{h}</th>)}</tr></thead>
                <tbody>
                    {form.slots.map((s, i) => {
                        const b = builds.find(x => x.id === s.buildId);
                        return (
                            <tr key={i}>
                                <td style={cell}>{i + 1}</td>
                                <td style={cell}>{ROLE_LABELS[s.role]}</td>
                                <td style={cell}>{b?.hostname ?? '—'}</td>
                                <td style={cell}>{b?.network ?? '—'}</td>
                                <td style={cell}>{networkOf(form.provider, form.fields)}</td>
                                <td style={cell}>{s.cpus}</td>
                                <td style={cell}>{s.memory}</td>
                                <td style={cell}>{`${s.disk0} + ${s.disk1} GiB`}</td>
                            </tr>
                        );
                    })}
                </tbody>
            </table>
            <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_REVIEW_HINT}</Text>
            <StepError form={form} />
        </StackView>
    );
};

// --- Wizard ---------------------------------------------------------------------------

export const DeployWizard: React.FC<DeployWizardProps> = ({ form, status, onStarted, deactivate }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService, notificationService } = useGlobalServices();
    const transport = transportService as any;
    const [tenants, setTenants] = useState<Tenant[]>([]);
    const [builds, setBuilds] = useState<BuildInfo[]>([]);
    const [connections, setConnections] = useState<Connection[]>([]);
    const [loaded, setLoaded] = useState(false);

    useEffect(() => {
        let active = true;
        Promise.all([
            seedApi.tenants(transport).then(t => active && setTenants(t)).catch(() => undefined),
            deployApi.builds(transport).then(b => active && setBuilds(b)).catch(() => undefined),
            deployApi.connections(transport).then(c => active && setConnections(c)).catch(() => undefined),
        ]).then(() => active && setLoaded(true));
        return () => { active = false; };
    }, []);

    const steps: DialogWizardStep<DeployForm>[] = [
        {
            id: 'topology', tabName: lang.DEPLOY_STEP_TOPOLOGY, title: lang.DEPLOY_STEP_TOPOLOGY_TITLE, description: lang.DEPLOY_STEP_TOPOLOGY_DESC,
            validate: checked(checkTopology),
            render: ({ data }) => <><StepTop /><TopologyStep form={data} tenants={tenants} /></>,
        },
        {
            id: 'hypervisor', tabName: lang.DEPLOY_STEP_HYPERVISOR, title: lang.DEPLOY_STEP_HYPERVISOR, description: lang.DEPLOY_STEP_HYPERVISOR_DESC,
            validate: checked(checkHypervisor),
            render: ({ data }) => <><StepTop /><HypervisorStep form={data} connections={connections} /></>,
        },
        {
            id: 'nodes', tabName: lang.DEPLOY_STEP_NODES, title: lang.DEPLOY_STEP_NODES, description: lang.DEPLOY_STEP_NODES_DESC,
            validate: checked(f => checkNodes(f, builds)),
            render: ({ data }) => <><StepTop /><NodesStep form={data} builds={builds} /></>,
        },
        {
            id: 'iso', tabName: lang.DEPLOY_STEP_ISO, title: lang.DEPLOY_STEP_ISO_TITLE, description: lang.DEPLOY_STEP_ISO_DESC,
            validate: checked(checkIso),
            render: ({ data }) => <><StepTop /><IsoStep form={data} /></>,
        },
        {
            id: 'wiring', tabName: lang.DEPLOY_STEP_WIRING, title: lang.DEPLOY_STEP_WIRING_TITLE, description: lang.DEPLOY_STEP_WIRING_DESC,
            validate: checked(f => checkWiring(f, builds)),
            render: ({ data }) => <><StepTop /><WiringStep form={data} builds={builds} status={status} /></>,
        },
        {
            id: 'review', tabName: lang.STEP_REVIEW, title: lang.DEPLOY_STEP_REVIEW_TITLE, description: lang.DEPLOY_STEP_REVIEW_DESC,
            render: ({ data }) => <><StepTop /><ReviewStep form={data} builds={builds} tenants={tenants} /></>,
        },
    ];

    const launch = async (data: DeployForm) => {
        if (!data.connection && data.saveAs.trim()) {
            const p = providerOf(data.provider);
            const fields: Record<string, string> = {};
            p.connection.forEach((d) => { const v = data.fields[d.name]; if (v) { fields[d.name] = v; } });
            if (p.iso && data.fields[p.iso]) { fields[p.iso] = data.fields[p.iso]; }
            await deployApi.saveConnection(transport, data.saveAs.trim(), data.provider, fields, data.savePassword)
                .then(() => { data.connection = data.saveAs.trim(); })
                .catch(e => notificationService.warning(lang.WARNING, errorMessage(e, lang.ERROR)));
        }
        rememberIsoPath(transport, data);
        try {
            const record = await deployApi.start(transport, toStartRequest(data));
            onStarted(record);
        } catch (e) {
            notificationService.error(lang.ERROR, errorMessage(e, lang.ERROR));
            throw e;
        }
    };

    // DialogWizard builds its store from its first props and keeps those steps (and the lists
    // their closures see): mount it only once the tenants, builds and connections are loaded.
    if (!loaded) {
        return null;
    }

    return (
        <DialogWizard<DeployForm>
            isEdit={false}
            title={lang.NEW_DEPLOYMENT}
            data={form}
            steps={steps}
            size={{ width: DIALOG_SIZE.xl, height: DIALOG_SIZE.xl }}
            doneActionText={lang.DEPLOY_LAUNCH}
            closeMessageText={lang.CLOSE_WIZARD_TEXT}
            closeMessageOkButtonText={lang.YES}
            closeMessageCancelButtonText={lang.NO}
            deactivate={deactivate}
            onFinish={({ data }) => launch(data)}
        />
    );
};
