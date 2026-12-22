/**
 * Saved hypervisor connections (Library > Connections of autodeploy-web): test, forget the saved
 * password, delete. Connections are created from the deployment wizard ("Save this connection").
 */

import React, { useEffect, useState } from 'react';
import { DIALOG_SIZE, Dialog, LinkButton, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, TEXT_VIEW, Text } from '@veeam/components';
import { useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import { NotificationDialogsTextKeys } from '@veeam-vspc/shared/vspc/core';

import type { TemplateLang } from '#/configs/languages';

import { format } from '#/core/api';
import { deployApi, errorMessage } from '#/core/deploy-api';
import { providerOf } from '#/views/components/DeployWizard/deploy-form';

import type { Connection } from '#/core/deploy-api';

const cell: React.CSSProperties = { padding: '4px 12px 4px 0', verticalAlign: 'top' };

export const ConnectionsDialog: React.FC<{ deactivate: () => void; }> = ({ deactivate }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService, notificationService } = useGlobalServices();
    const transport = transportService as any;
    const [list, setList] = useState<Connection[] | null>(null);
    const [results, setResults] = useState<Record<string, string>>({});

    const load = () => deployApi.connections(transport)
        .then(c => setList(c.filter(x => x.kind === 'hypervisor')))
        .catch(e => notificationService.error(lang.ERROR, errorMessage(e, lang.ERROR)));
    useEffect(() => { load(); }, []);

    const test = (name: string) => {
        setResults(r => ({ ...r, [name]: lang.PLEASE_WAIT }));
        deployApi.testConnection(transport, name)
            .then(r => setResults(x => ({ ...x, [name]: r.ok ? lang.DEPLOY_TEST_OK : r.message })))
            .catch(e => setResults(x => ({ ...x, [name]: errorMessage(e, lang.ERROR) })));
    };
    const forget = (name: string) => deployApi.forgetConnection(transport, name).then(load)
        .catch(e => notificationService.error(lang.ERROR, errorMessage(e, lang.ERROR)));
    const remove = (name: string) => notificationService.confirm(lang.CONFIRM, format(lang.CONNECTION_DELETE_CONFIRM, name))
        .then((b: unknown) => (b === NotificationDialogsTextKeys.Yes ? deployApi.deleteConnection(transport, name).then(load) : undefined))
        .catch(e => notificationService.error(lang.ERROR, errorMessage(e, lang.ERROR)));

    return (
        <Dialog
            header={lang.CONNECTIONS}
            size={{ width: DIALOG_SIZE.l, height: DIALOG_SIZE.auto }}
            onRequestClose={deactivate}
            actions={[{ text: lang.CLOSE, onClick: deactivate }]}
        >
            <StackView direction={STACK_DIRECTION.column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
                <Text view={TEXT_VIEW.secondary}>{lang.CONNECTIONS_HINT}</Text>
                {list && list.length === 0 && <Text>{lang.CONNECTIONS_NONE}</Text>}
                {list && list.length > 0 && (
                    <table style={{ borderCollapse: 'collapse' }}>
                        <thead><tr>{[lang.CONNECTION_NAME, lang.DEPLOY_PROVIDER, lang.CONNECTION_HOST, lang.PASSWORD_SAVED, ''].map(h => <th key={h} style={{ ...cell, textAlign: 'left' }}>{h}</th>)}</tr></thead>
                        <tbody>
                            {list.map(c => (
                                <tr key={c.name}>
                                    <td style={cell}>{c.name}</td>
                                    <td style={cell}>{providerOf(c.provider).label}</td>
                                    <td style={cell}>{Object.values(c.fields)[0] ?? ''}</td>
                                    <td style={cell}>{c.saved?.length ? lang.YES : lang.NO}</td>
                                    <td style={cell}>
                                        <StackView gap={STACK_GAP.m}>
                                            <LinkButton onClick={() => test(c.name)}>{lang.DEPLOY_TEST}</LinkButton>
                                            {!!c.saved?.length && <LinkButton onClick={() => forget(c.name)}>{lang.CONNECTION_FORGET}</LinkButton>}
                                            <LinkButton onClick={() => remove(c.name)}>{lang.DELETE}</LinkButton>
                                            {results[c.name] && <Text view={TEXT_VIEW.secondary}>{results[c.name]}</Text>}
                                        </StackView>
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                )}
            </StackView>
        </Dialog>
    );
};
