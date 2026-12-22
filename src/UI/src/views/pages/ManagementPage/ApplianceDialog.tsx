/** One appliance: what it says about itself, and the actions of its Host Management API. */

import React, { useEffect, useState } from 'react';
import { BUTTON_VIEW, Button, CONTROL_WIDTH, Combobox, DIALOG_SIZE, Dialog, LinkButton, NOTEBAR_STATUS, NumberInput, PasswordInput, STATUSES, StatusIcon, TEXT_VIEW, TEXT_WEIGHT, Text, TextInput } from '@veeam/components';
import { NoteBarSh, useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import type { TemplateLang } from '#/configs/languages';

import { format } from '#/core/api';
import { applianceApi, volumesOf } from '#/core/appliance-api';
import { errorMessage } from '#/core/deploy-api';
import { BORDER } from '#/views/components/styles';
import { Meter, gib } from './Meter';

import type { Appliance, HostAction, HostAnswer, HostData } from '#/core/appliance-api';

const box: React.CSSProperties = { border: BORDER, borderRadius: 8, padding: 12, display: 'grid', gap: 8, alignContent: 'start', minWidth: 0 };
const row: React.CSSProperties = { display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' };
const when = (unix: number) => (unix > 0 ? new Date(unix * 1000).toLocaleString() : '—');

export const ApplianceDialog: React.FC<{ appliance: Appliance; deactivate: () => void; }> = ({ appliance, deactivate }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService, fileTransportService } = useGlobalServices();
    const transport = transportService as any;
    const [answer, setAnswer] = useState<HostAnswer | null>(null);
    const [error, setError] = useState('');
    const [notice, setNotice] = useState<{ ok: boolean; text: string; } | null>(null);
    const [busy, setBusy] = useState(false);
    const [key, setKey] = useState('');
    const [hasKey, setHasKey] = useState(appliance.key !== 'none');
    const [zones, setZones] = useState<string[]>([]);
    const [zone, setZone] = useState('');
    const [ntp, setNtp] = useState('');
    const [age, setAge] = useState(60);
    const [confirm, setConfirm] = useState('');

    const load = () => applianceApi.get(transport, appliance.id)
        .then((a) => {
            setAnswer(a);
            setError('');
            setZone(a.data.time?.timezone ?? '');
            setNtp((a.data.ntp?.servers ?? []).map(s => s.server).join(', '));
            if (a.data.passwordAge) { setAge(a.data.passwordAge.maxAgeDays); }
        })
        .catch(e => setError(errorMessage(e, lang.ERROR)));

    useEffect(() => {
        if (!hasKey) { return; }
        void load();
        applianceApi.timezones(transport, appliance.id).then(setZones).catch(() => undefined);
    }, [hasKey]);

    // A bundle or a report in progress: look again until it is ready.
    const data: HostData = answer?.data ?? {};
    const working = (data.bundles ?? []).some(b => b.status === 'InProgress') || ['Pending', 'Running'].includes(data.hardware?.state ?? '');
    useEffect(() => {
        if (!working) { return undefined; }
        const timer = setInterval(() => { void load(); }, 10_000);
        return () => clearInterval(timer);
    }, [working]);

    const run = (call: Promise<{ done?: string; } | unknown>, away = false) => {
        setBusy(true);
        setNotice(null);
        return call
            .then((r) => { setNotice({ ok: true, text: `${(r as { done?: string; })?.done ?? lang.APPL_DONE}.` }); setConfirm(''); return away ? undefined : load(); })
            .catch(e => setNotice({ ok: false, text: errorMessage(e, lang.ERROR) }))
            .finally(() => setBusy(false));
    };
    const act = (action: HostAction, value?: string, away = false) => run(applianceApi.act(transport, appliance.id, action, value, confirm), away);
    const download = (bundle?: string) => run(applianceApi.download(fileTransportService, appliance.id, bundle), true);

    const confirmed = confirm.trim().toLowerCase() === appliance.name.toLowerCase();
    const canPower = (data.key?.permission?.scopes ?? []).includes('power');
    // A function, not a component: a component made here would be new at each render, and its fields would lose the focus.
    const part = (title: string, name: keyof HostData, children: React.ReactNode) => (
        <section style={box}>
            <Text weight={TEXT_WEIGHT.semiBold}>{title}</Text>
            {answer?.errors[name] ? <Text view={TEXT_VIEW.secondary}>{answer.errors[name]}</Text> : children}
        </section>
    );

    const keyForm = (
        <section style={box}>
            <Text weight={TEXT_WEIGHT.semiBold}>{lang.APPL_KEY}</Text>
            <Text view={TEXT_VIEW.secondary}>{lang.APPL_KEY_HINT}</Text>
            <div style={row}>
                <PasswordInput width={CONTROL_WIDTH.l} value={key} hasEye placeholder='vhmk_…' autocomplete='new-password' onChange={setKey} />
                <Button view={BUTTON_VIEW.secondary} disabled={busy || !key.trim()} onClick={() => { void run(applianceApi.saveKey(transport, appliance.id, key).then(() => { setKey(''); setHasKey(true); return {}; })); }}>{lang.APPL_SAVE_KEY}</Button>
                {appliance.key === 'pasted' && <LinkButton onClick={() => { void applianceApi.forgetKey(transport, appliance.id).then(deactivate); }}>{lang.APPL_FORGET_KEY}</LinkButton>}
            </div>
            {data.key && <Text view={TEXT_VIEW.secondary}>{format(lang.APPL_KEY_EXPIRES, when(data.key.expiresUtcUnix))}</Text>}
        </section>
    );

    return (
        <Dialog
            header={`${appliance.name} · ${appliance.address}`}
            size={{ width: DIALOG_SIZE.xl, height: DIALOG_SIZE.xl }}
            onRequestClose={deactivate}
            actions={[{ text: lang.CLOSE, onClick: deactivate }]}
        >
            <div style={{ display: 'grid', gap: 12 }}>
                {notice && <NoteBarSh status={notice.ok ? NOTEBAR_STATUS.success : NOTEBAR_STATUS.error}>{notice.text}</NoteBarSh>}
                {error && <NoteBarSh status={NOTEBAR_STATUS.error}>{error}</NoteBarSh>}
                {hasKey && !answer && !error && <Text>{lang.PLEASE_WAIT}</Text>}
                {(!hasKey || error) && keyForm}
                {answer && (
                    <div style={{ display: 'grid', gap: 12, gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))' }}>
                        {part(lang.APPL_OVERVIEW, 'appliance', <>
                            <Text>{`${data.appliance?.productName ?? ''} ${data.appliance?.productVersion ?? ''}`}</Text>
                            {data.resources && <Meter label='CPU' percent={data.resources.cpuTotalUsage} detail={`${data.resources.cpuCount} vCPU`} />}
                            {data.resources && data.resources.totalRam > 0 && (
                                <Meter label={lang.APPL_MEMORY} percent={Math.round((1 - data.resources.freeRam / data.resources.totalRam) * 100)} detail={gib(data.resources.totalRam)} />
                            )}
                        </>)}
                        {part(lang.APPL_STORAGE, 'volumes', <>
                            {volumesOf(data).slice(0, 8).map(v => <Meter key={v.name} label={v.name} percent={v.percent} detail={`${gib(v.used)} / ${gib(v.total)}`} />)}
                            <div><LinkButton disabled={busy} onClick={() => { void act('rescan'); }}>{lang.APPL_RESCAN}</LinkButton></div>
                        </>)}
                        {part(lang.APPL_TIME, 'time', <>
                            {data.time && <Text>{format(lang.APPL_CLOCK, when(data.time.unixtimeUtc))}</Text>}
                            <div style={row}>
                                <Combobox<string, string> width={CONTROL_WIDTH.m} data={zones.includes(zone) || !zone ? zones : [zone, ...zones]} value={zone} valueGetter={z => z} textGetter={z => z} onChange={z => setZone(z ?? '')} />
                                <Button view={BUTTON_VIEW.secondary} disabled={busy || !zone || zone === data.time?.timezone} onClick={() => { void act('timezone', zone); }}>{lang.APPL_APPLY}</Button>
                            </div>
                            <div style={row}>
                                <TextInput width={CONTROL_WIDTH.m} value={ntp} placeholder='NTP' onChange={setNtp} />
                                <Button view={BUTTON_VIEW.secondary} disabled={busy || !ntp.trim()} onClick={() => { void act('ntp', ntp); }}>{lang.APPL_APPLY}</Button>
                                <LinkButton disabled={busy} onClick={() => { void act('ntp-sync'); }}>{lang.APPL_SYNC}</LinkButton>
                            </div>
                        </>)}
                        {part(lang.APPL_LOGS, 'bundles', <>
                            <Text view={TEXT_VIEW.secondary}>{lang.APPL_LOGS_HINT}</Text>
                            {(data.bundles ?? []).map(b => (
                                <div key={b.id} style={row}>
                                    <StatusIcon status={b.status === 'Success' ? STATUSES.success : b.status === 'Error' ? STATUSES.error : STATUSES.info} />
                                    <Text>{b.status === 'Success' ? `${when(b.finishTimeUtc)} · ${gib(b.fileSize)}` : b.errorMessage || b.status}</Text>
                                    {b.status === 'Success' && <LinkButton disabled={busy} onClick={() => { void download(b.id); }}>{lang.DOWNLOAD}</LinkButton>}
                                    {b.status !== 'InProgress' && <LinkButton disabled={busy} onClick={() => { void act('bundle-delete', b.id); }}>{lang.DELETE}</LinkButton>}
                                </div>
                            ))}
                            <div style={row}>
                                <Button view={BUTTON_VIEW.secondary} disabled={busy || working} onClick={() => { void act('bundle'); }}>{lang.APPL_NEW_BUNDLE}</Button>
                                <Button view={BUTTON_VIEW.secondary} disabled={busy || working} onClick={() => { void act('hardware'); }}>{lang.APPL_NEW_HARDWARE}</Button>
                                {data.hardware?.state === 'Completed' && !data.hardware.errorMessage && <LinkButton disabled={busy} onClick={() => { void download(); }}>{lang.APPL_GET_HARDWARE}</LinkButton>}
                            </div>
                            {working && <Text view={TEXT_VIEW.secondary}>{lang.APPL_WORKING}</Text>}
                        </>)}
                        {part(lang.APPL_SERVICES, 'services', <>
                            <div style={{ maxHeight: 220, overflowY: 'auto', display: 'grid', gap: 4 }}>
                                {(data.services?.results ?? []).map(s => (
                                    <div key={s.name} style={{ display: 'flex', gap: 8 }}>
                                        <StatusIcon status={/running|^active/i.test(s.activity) ? STATUSES.success : STATUSES.warning} />
                                        <Text>{s.description || s.name}</Text>
                                    </div>
                                ))}
                            </div>
                            <Text view={TEXT_VIEW.secondary}>{`Syslog: ${data.syslog?.status ?? '—'} · Node Exporter: ${data.nodeExporter?.status ?? '—'}`}</Text>
                        </>)}
                        {part(lang.APPL_EVENTS, 'events', <>
                            <div style={{ maxHeight: 220, overflowY: 'auto', display: 'grid', gap: 4 }}>
                                {(data.events?.results ?? []).map(e => <Text key={e.seqNum}>{`${when(e.timestampUtc)} · ${e.description}`}</Text>)}
                            </div>
                        </>)}
                        <section style={box}>
                            <Text weight={TEXT_WEIGHT.semiBold}>{lang.APPL_CONFIRMED}</Text>
                            <Text view={TEXT_VIEW.secondary}>{format(lang.APPL_CONFIRM_HINT, appliance.name)}</Text>
                            <TextInput width={CONTROL_WIDTH.m} value={confirm} placeholder={appliance.name} onChange={setConfirm} />
                            <div style={row}>
                                <Text>{lang.APPL_PASSWORD_AGE}</Text>
                                <NumberInput value={age} minValue={-1} maxValue={365} onChange={v => setAge(v ?? -1)} />
                                <Button view={BUTTON_VIEW.secondary} disabled={busy || !confirmed || age === 0} onClick={() => { void act('password-age', String(age)); }}>{lang.APPL_APPLY}</Button>
                            </div>
                            <Text view={TEXT_VIEW.secondary}>{lang.APPL_PASSWORD_AGE_HINT}</Text>
                            <div style={row}>
                                <Button view={BUTTON_VIEW.secondary} disabled={busy || !confirmed || !canPower} onClick={() => { void act('reboot', undefined, true); }}>{lang.APPL_REBOOT}</Button>
                                <Button view={BUTTON_VIEW.secondary} disabled={busy || !confirmed || !canPower} onClick={() => { void act('shutdown', undefined, true); }}>{lang.APPL_SHUTDOWN}</Button>
                            </div>
                            {!canPower && <Text view={TEXT_VIEW.secondary}>{lang.APPL_NO_POWER}</Text>}
                        </section>
                        {keyForm}
                    </div>
                )}
                {!appliance.deploymentId && <div><LinkButton onClick={() => { void applianceApi.remove(transport, appliance.id).then(deactivate); }}>{lang.APPL_REMOVE}</LinkButton></div>}
            </div>
        </Dialog>
    );
};
