/**
 * The first page of the plugin: what to do, in order, and what the plugin shows (features, entries in the
 * portal's menu).
 */

import React, { useEffect, useState } from 'react';
import { BUTTON_VIEW, Button, NOTEBAR_STATUS, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, TEXT_VIEW, TEXT_WEIGHT, Text } from '@veeam/components';
import { FeatureToggle, GettingStartedList, Heading, NoteBarSh, useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';
import { observer } from 'mobx-react-lite';
import { useNavigate } from 'react-router-dom';

import type { GettingStartedListItemData } from '@veeam-vspc/shared/components';
import type { TemplateLang } from '#/configs/languages';

import { RoutePaths } from '#/configs/enums';
import { format } from '#/core/api';
import { deployApi, errorMessage } from '#/core/deploy-api';
import { VSPC_ATTACH } from '#/core/features';
import { settingsStore } from '#/core/settings';

import type { DeployStatus } from '#/core/deploy-api';
import type { PluginSettings } from '#/core/settings';

const cell: React.CSSProperties = { padding: '4px 16px 4px 0', verticalAlign: 'top', textAlign: 'left' };

/** The network flows a step needs: from, to, ports. */
const Flows: React.FC<{ title: string; rows: Array<[from: string, to: string, ports: string]>; note?: string; }> = ({ title, rows, note }) => {
    const lang = useGlobalLang<TemplateLang>();
    return (
        <div>
            <Text weight={TEXT_WEIGHT.semiBold}>{title}</Text>
            <table style={{ borderCollapse: 'collapse' }}>
                <thead><tr>{[lang.FLOW_FROM, lang.FLOW_TO, lang.FLOW_PORTS].map(h => <th key={h} style={cell}><Text view={TEXT_VIEW.secondary}>{h}</Text></th>)}</tr></thead>
                <tbody>{rows.map(row => <tr key={row.join()}>{row.map((value, i) => <td key={i} style={cell}><Text>{value}</Text></td>)}</tr>)}</tbody>
            </table>
            {note && <Text view={TEXT_VIEW.secondary}>{note}</Text>}
        </div>
    );
};

export const GettingStartedPage: React.FC = observer(() => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const transport = transportService as any;
    const navigate = useNavigate();
    const [status, setStatus] = useState<DeployStatus | null>(null);
    const [saving, setSaving] = useState(false);
    const [saved, setSaved] = useState(false);
    const [error, setError] = useState('');
    const settings = settingsStore.value;

    useEffect(() => {
        deployApi.status(transport).then(setStatus).catch(() => undefined);
    }, []);

    if (!settings) { return <Text view={TEXT_VIEW.secondary}>{lang.PLEASE_WAIT}</Text>; }

    const change = (part: Partial<PluginSettings>) => {
        setSaving(true);
        setError('');
        settingsStore.save(transport, { ...settings, ...part })
            .then(() => setSaved(true))
            .catch(e => setError(errorMessage(e, lang.ERROR)))
            .finally(() => setSaving(false));
    };

    const step = (title: string, text: string, button: string, path: string, more?: React.ReactNode): GettingStartedListItemData => ({
        text: title,
        textProps: { weight: TEXT_WEIGHT.semiBold },
        content: (
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                <Text>{text}</Text>
                {more}
                <div><Button view={BUTTON_VIEW.secondary} onClick={() => void navigate(`/${path}`)}>{button}</Button></div>
            </StackView>
        ),
    });
    const pages: Array<{ used: 'seedIso' | 'deployments' | 'management'; inMenu: 'seedIsoInMenu' | 'deploymentsInMenu' | 'managementInMenu'; title: string; text: string; }> = [
        { used: 'seedIso', inMenu: 'seedIsoInMenu', title: lang.SEED_ISO_BUILDS, text: lang.SHOW_SEED_TEXT },
        { used: 'deployments', inMenu: 'deploymentsInMenu', title: lang.DEPLOYMENTS, text: lang.SHOW_DEPLOY_TEXT },
        { used: 'management', inMenu: 'managementInMenu', title: lang.APPLIANCE_MANAGEMENT, text: lang.SHOW_MANAGE_TEXT },
    ];
    const server = lang.FLOW_VSPC;
    const flows = (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
            <Flows
                title={lang.FLOW_DEPLOY}
                rows={[
                    [server, 'vCenter', 'TCP 443'],
                    [server, 'Hyper-V, VMware Workstation (WinRM)', 'TCP 5985, 5986 (HTTPS)'],
                    [server, 'Proxmox VE', 'TCP 8006'],
                    [server, 'Nutanix Prism', 'TCP 9440'],
                    [server, 'XCP-ng', 'TCP 443'],
                ]}
                note={lang.FLOW_DEPLOY_NOTE}
            />
            <Flows
                title={lang.FLOW_WIRE}
                rows={[[server, lang.FLOW_VSA, 'TCP 9419 (REST API), 443, 10443 (Host Management)']]}
                note={lang.FLOW_WIRE_NOTE}
            />
            <Flows
                title={lang.FLOW_PROXY}
                rows={[[lang.FLOW_AGENT, server, lang.FLOW_AGENT_PORTS], [lang.FLOW_EXISTING, lang.FLOW_NEW_NODE, 'TCP 6160, 443, 22']]}
                note={lang.FLOW_PROXY_NOTE}
            />
            {VSPC_ATTACH && <Flows
                title={lang.FLOW_ATTACH}
                rows={[
                    [server, lang.FLOW_VSA, 'TCP 443'],
                    [lang.FLOW_VSA, lang.DEPLOY_ATTACH_GATEWAY, 'TCP / UDP 6180'],
                ]}
                note={lang.FLOW_ATTACH_NOTE}
            />}
        </StackView>
    );
    const steps = [
        ...(settings.seedIso ? [step(lang.START_SEED_TITLE, lang.START_SEED_TEXT, lang.SEED_ISO_BUILDS, RoutePaths.Builds)] : []),
        ...(settings.deployments ? [step(lang.START_DEPLOY_TITLE, lang.START_DEPLOY_TEXT, lang.DEPLOYMENTS, RoutePaths.Deployments, flows)] : []),
        ...(settings.management ? [step(lang.START_MANAGE_TITLE, lang.START_MANAGE_TEXT, lang.APPLIANCE_MANAGEMENT, RoutePaths.Management, (
            <Flows title={lang.FLOW_MANAGE} rows={[[server, lang.FLOW_APPLIANCE, 'TCP 10443']]} />
        ))] : []),
    ];

    return (
        <StackView direction={STACK_DIRECTION.column} align={STACK_ALIGN.fill} gap={STACK_GAP.l}>
            <Text>{lang.START_INTRO}</Text>
            {settings.deployments && status && status.engine !== 'Running' && (
                <NoteBarSh status={NOTEBAR_STATUS.warning}>{format(lang.ENGINE_DOWN, status.engine, status.engineError ?? '')}</NoteBarSh>
            )}
            <GettingStartedList items={steps} />

            <Heading level={2}>{lang.SETTINGS}</Heading>
            <div style={{ maxWidth: 720 }}>
                {pages.map(({ used, inMenu, title, text }) => (
                    <div key={used}>
                        <FeatureToggle
                            title={title}
                            titleLevel={3}
                            description={text}
                            value={settings[used]}
                            // One page stays: the last one cannot be turned off.
                            disabled={saving || (settings[used] && pages.filter(p => settings[p.used]).length === 1)}
                            onChange={value => change({ [used]: value })}
                        />
                        {settings[used] && (
                            <div style={{ marginLeft: 32 }}>
                                <FeatureToggle
                                    title={format(lang.SHOW_IN_MENU, title)}
                                    titleLevel={4}
                                    description={lang.SHOW_IN_MENU_TEXT}
                                    value={settings[inMenu]}
                                    disabled={saving}
                                    onChange={value => change({ [inMenu]: value })}
                                />
                            </div>
                        )}
                    </div>
                ))}
            </div>
            {error && <NoteBarSh status={NOTEBAR_STATUS.error}>{error}</NoteBarSh>}
            {saved && !error && <NoteBarSh status={NOTEBAR_STATUS.success}>{lang.SETTINGS_SAVED}</NoteBarSh>}
        </StackView>
    );
});
