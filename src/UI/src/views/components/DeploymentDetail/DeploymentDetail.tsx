/**
 * One deployment, followed live (polling every 3 s while it runs): state, nodes (step, IP, VM id),
 * wiring stages, log, VSPC attachment and the actions of autodeploy-web's deployment page.
 */

import React, { useEffect, useRef, useState } from 'react';
import { DIALOG_SIZE, Dialog, LinkButton, PasswordInput, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, STATUSES, StackView, StatusIcon, TEXT_VIEW, TEXT_WEIGHT, Text, TextInput } from '@veeam/components';
import { useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import { NotificationDialogsTextKeys } from '@veeam-vspc/shared/vspc/core';

import { BORDER, SUBTLE, ERROR_COLOR } from '#/views/components/styles';
import type { TemplateLang } from '#/configs/languages';

import { format } from '#/core/api';
import { deployApi, errorMessage } from '#/core/deploy-api';
import { VSPC_ATTACH } from '#/core/features';
import { networkOf, providerOf } from '#/views/components/DeployWizard/deploy-form';
import { localLogTime } from './log-time';

import type { DeploymentDetails, Fields } from '#/core/deploy-api';

const column = STACK_DIRECTION.column;
const cell: React.CSSProperties = { padding: '3px 12px 3px 0', verticalAlign: 'top' };
const box: React.CSSProperties = { border: BORDER, borderRadius: 6, padding: 12, width: '100%', boxSizing: 'border-box' };

export const stateStatus = (state: string): STATUSES => {
    switch (state) {
        case 'done': return STATUSES.success;
        case 'failed': return STATUSES.error;
        case 'canceled':
        case 'removed': return STATUSES.warning;
        default: return STATUSES.info;
    }
};

export interface DeploymentDetailProps {
    id: string;
    deactivate: () => void;
    onChanged: () => void;
}

export const DeploymentDetail: React.FC<DeploymentDetailProps> = ({ id: initialId, deactivate, onChanged }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService, notificationService } = useGlobalServices();
    const transport = transportService as any;
    const [id, setId] = useState(initialId);
    const [details, setDetails] = useState<DeploymentDetails | null>(null);
    const [error, setError] = useState('');
    const [busy, setBusy] = useState('');
    const [hvPassword, setHvPassword] = useState('');
    const [secret, setSecret] = useState<{ address: string; user: string; password: string; temporary: boolean; } | null>(null);
    const [ccPassword, setCcPassword] = useState('');
    const logRef = useRef<HTMLPreElement>(null);

    const load = () => deployApi.get(transport, id)
        .then((d) => { setDetails(d); setError(''); })
        .catch(e => setError(errorMessage(e, lang.ERROR)));

    useEffect(() => {
        load();
        const timer = setInterval(() => {
            if (!details || !['done', 'failed', 'canceled', 'removed'].includes(details.record.state) || details.record.attach.state === 'pending' || details.record.attach.state === 'running') {
                load();
            }
        }, 3000);
        return () => clearInterval(timer);
    }, [id, details?.record.state, details?.record.attach.state]);

    useEffect(() => {
        if (logRef.current) { logRef.current.scrollTop = logRef.current.scrollHeight; }
    }, [details?.engine?.lines?.length]);

    const record = details?.record;
    const running = record ? ['pending', 'running'].includes(record.state) : false;
    const passwordField = record ? providerOf(record.provider).connection.find(f => f.kind === 'password') : undefined;
    // After an engine restart the hypervisor password is asked again (it is never kept by the engine).
    const needsHvPassword = !!details && !!record && !details.engine?.hasHv && !record.form.connection;

    const act = (action: 'stop' | 'remove' | 'retry' | 'rewire' | 'seed-cleared', confirm?: string) => {
        const go = () => {
            setBusy(action);
            const fields: Fields = {};
            if (hvPassword && passwordField) { fields[passwordField.name] = hvPassword; }
            if (record?.form.connection) { fields.connection = record.form.connection; }
            Object.entries(record?.form ?? {})
                .filter(([k]) => providerOf(record!.provider).connection.some(f => f.name === k))
                .forEach(([k, v]) => { fields[k] = v; });
            return deployApi.act(transport, action, id, fields)
                .then((r) => { if (r.id !== id) { setId(r.id); } onChanged(); return load(); })
                .catch(e => notificationService.error(lang.ERROR, errorMessage(e, lang.ERROR)))
                .finally(() => setBusy(''));
        };
        if (!confirm) { return go(); }
        return notificationService.confirm(lang.CONFIRM, confirm).then((b: unknown) => (b === NotificationDialogsTextKeys.Yes ? go() : undefined));
    };

    const reveal = () => deployApi.reveal(transport, id)
        .then(setSecret)
        .catch(e => notificationService.error(lang.ERROR, errorMessage(e, lang.ERROR)));

    const retryAttach = () => deployApi.retryAttach(transport, id, ccPassword || undefined)
        .then(() => { setCcPassword(''); return load(); })
        .catch(e => notificationService.error(lang.ERROR, errorMessage(e, lang.ERROR)));

    return (
        <Dialog
            header={record ? format(lang.DEPLOYMENT_TITLE, record.tenant?.name ?? '—', record.kind) : lang.DEPLOYMENT}
            size={{ width: DIALOG_SIZE.xl, height: DIALOG_SIZE.xl }}
            onRequestClose={deactivate}
            actions={[{ text: lang.CLOSE, onClick: deactivate }]}
        >
            <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
                {error && <Text view={TEXT_VIEW.error}>{error}</Text>}
                {!record && !error && <Text>{lang.PLEASE_WAIT}</Text>}
                {record && (
                    <>
                        <StackView gap={STACK_GAP.s}>
                            <StatusIcon status={stateStatus(record.state)} />
                            <Text weight={TEXT_WEIGHT.semiBold}>{lang[`STATE_${record.state.toUpperCase()}` as keyof TemplateLang] as string ?? record.state}</Text>
                            <Text view={TEXT_VIEW.secondary}>{`${providerOf(record.provider).label} · ${new Date(record.createdAt).toLocaleString()} · ${record.createdBy}`}</Text>
                        </StackView>
                        {record.error && <Text view={TEXT_VIEW.error}>{record.error}</Text>}

                        <table style={{ borderCollapse: 'collapse' }}>
                            <thead><tr>{[lang.HOSTNAME, 'Role', lang.DEPLOY_STEP, 'IP', lang.DEPLOY_VM_NETWORK, 'VM', ''].map(h => <th key={h} style={{ ...cell, textAlign: 'left' }}>{h}</th>)}</tr></thead>
                            <tbody>
                                {record.nodes.map(n => (
                                    <tr key={n.index}>
                                        <td style={cell}>{n.hostname}</td>
                                        <td style={cell}>{n.role}</td>
                                        <td style={cell}>{n.step || '—'}</td>
                                        <td style={cell}>{n.ip || '—'}</td>
                                        <td style={cell}>{networkOf(record.provider, record.form)}</td>
                                        <td style={cell}>{n.vmId || '—'}</td>
                                        <td style={{ ...cell, color: ERROR_COLOR }}>{n.error}</td>
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                        {details?.engine?.wireStages && details.engine.wireStages.length > 0 && (
                            <Text view={TEXT_VIEW.secondary}>{`${lang.DEPLOY_WIRE_SHORT}: ${details.engine.wireStages.join(' → ')}`}</Text>
                        )}

                        {record.state === 'done' && record.nodes.some(n => n.role.startsWith('VSA')) && (
                            <div style={box}>
                                <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                                    <Text weight={TEXT_WEIGHT.semiBold}>{lang.DEPLOY_RESULT}</Text>
                                    <Text>{`https://${record.nodes.find(n => n.role.startsWith('VSA'))?.ip ?? ''}/ · veeamadmin`}</Text>
                                    {secret
                                        ? <TextInput value={secret.password} readOnly />
                                        : <LinkButton onClick={reveal}>{lang.DEPLOY_SHOW_PASSWORD}</LinkButton>}
                                    {secret?.temporary && <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_TEMPORARY_PASSWORD}</Text>}
                                </StackView>
                            </div>
                        )}

                        {VSPC_ATTACH && record.attach.requested && (
                            <div style={box}>
                                <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                                    <StackView gap={STACK_GAP.s}>
                                        <StatusIcon status={record.attach.state === 'done' ? STATUSES.success : record.attach.state === 'failed' ? STATUSES.error : STATUSES.info} />
                                        <Text weight={TEXT_WEIGHT.semiBold}>{`${lang.DEPLOY_ATTACH_SHORT}: ${record.attach.state}`}</Text>
                                        <Text view={TEXT_VIEW.secondary}>{`${record.attach.gatewayAddress}:${record.attach.gatewayPort} · ${record.attach.cloudConnectUser}`}</Text>
                                    </StackView>
                                    {record.attach.message && <Text>{record.attach.message}</Text>}
                                    {record.attach.state === 'failed' && (
                                        <StackView gap={STACK_GAP.m}>
                                            <PasswordInput value={ccPassword} hasEye placeholder={lang.DEPLOY_ATTACH_PASSWORD} onChange={setCcPassword} />
                                            <LinkButton onClick={retryAttach}>{lang.DEPLOY_ATTACH_RETRY}</LinkButton>
                                        </StackView>
                                    )}
                                </StackView>
                            </div>
                        )}

                        {needsHvPassword && passwordField && !running && (
                            <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.xs}>
                                <Text view={TEXT_VIEW.secondary}>{lang.DEPLOY_HV_PASSWORD_AGAIN}</Text>
                                <PasswordInput value={hvPassword} hasEye placeholder={passwordField.label} onChange={setHvPassword} />
                            </StackView>
                        )}
                        <StackView gap={STACK_GAP.m}>
                            {running && <LinkButton disabled={!!busy} onClick={() => act('stop', lang.DEPLOY_STOP_CONFIRM)}>{lang.DEPLOY_STOP}</LinkButton>}
                            {!running && record.state !== 'removed' && <LinkButton disabled={!!busy} onClick={() => act('remove', lang.DEPLOY_REMOVE_CONFIRM)}>{lang.DEPLOY_REMOVE_VMS}</LinkButton>}
                            {!running && <LinkButton disabled={!!busy} onClick={() => act('retry')}>{lang.DEPLOY_RETRY}</LinkButton>}
                            {!running && record.wire && record.state !== 'removed' && <LinkButton disabled={!!busy} onClick={() => act('rewire')}>{lang.DEPLOY_REWIRE}</LinkButton>}
                            {busy && <Text view={TEXT_VIEW.secondary}>{lang.PLEASE_WAIT}</Text>}
                        </StackView>

                        <Text weight={TEXT_WEIGHT.semiBold}>{lang.DEPLOY_LOG}</Text>
                        <pre ref={logRef} style={{ margin: 0, maxHeight: 280, overflow: 'auto', fontSize: 12, whiteSpace: 'pre-wrap', background: SUBTLE, padding: 8 }}>
                            {(details?.engine?.lines ?? [lang.DEPLOY_LOG_GONE]).map(line => localLogTime(line, details?.logUtcOffsetMinutes ?? 0)).join('\n')}
                        </pre>
                    </>
                )}
            </StackView>
        </Dialog>
    );
};
