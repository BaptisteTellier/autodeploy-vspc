/**
 * Appliance Management: one tile per appliance (deployed from the plugin, or added with a key), read live from its
 * Host Management API. A tile opens the appliance: settings, logs, services, power.
 */

import React, { useEffect, useState } from 'react';
import { BUTTON_VIEW, Button, Combobox, NOTEBAR_STATUS, STACK_ALIGN, STACK_GAP, STATUSES, StackView, StatusIcon, TEXT_VIEW, TEXT_WEIGHT, Text, designTokens, useModal } from '@veeam/components';
import { Heading, NoteBarSh, useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import type { TemplateLang } from '#/configs/languages';

import { applianceApi, hostUiUrl, swaggerUrl, volumesOf } from '#/core/appliance-api';
import { errorMessage } from '#/core/deploy-api';
import { InternalFrame } from '#/views/components/InternalFrame';
import { BORDER, MUTED } from '#/views/components/styles';
import { AddApplianceDialog } from './AddApplianceDialog';
import { ApplianceDialog } from './ApplianceDialog';
import { Meter, gib } from './Meter';

import type { Appliance, HostAnswer } from '#/core/appliance-api';

const card: React.CSSProperties = {
    border: BORDER, borderRadius: 10, padding: 16, display: 'grid', gap: 12, alignContent: 'start', textAlign: 'left',
    background: designTokens.colorBackgroundDefaultSecondary.getVar(),
};

const ROLE: Record<string, string> = { 'VSA': 'VSA', 'VIA-Proxy': 'Proxy', 'VIA-HR': 'Hardened repository' };

const Tile: React.FC<{ appliance: Appliance; onOpen: () => void; stamp: number; }> = ({ appliance, onOpen, stamp }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const [answer, setAnswer] = useState<HostAnswer | null>(null);
    const [error, setError] = useState('');

    useEffect(() => {
        let active = true;
        if (appliance.key === 'none') { return undefined; }
        setError('');
        applianceApi.summary(transportService as any, appliance.id)
            .then(a => active && setAnswer(a))
            .catch((e) => { if (active) { setAnswer(null); setError(errorMessage(e, lang.ERROR)); } });
        return () => { active = false; };
    }, [appliance.id, appliance.key, stamp]);

    const data = answer?.data;
    const ram = data?.resources && data.resources.totalRam > 0 ? Math.round((1 - data.resources.freeRam / data.resources.totalRam) * 100) : null;
    const disk = data ? volumesOf(data)[0] : undefined;
    const isVsa = appliance.role ? appliance.role.startsWith('VSA') : /backup/i.test(data?.appliance?.productName ?? '');
    const status = appliance.key === 'none' ? STATUSES.warning : error ? STATUSES.error : data ? STATUSES.success : STATUSES.info;

    return (
        <article style={card} aria-label={appliance.name}>
            <div style={{ display: 'flex', alignItems: 'start', gap: 8 }}>
                <StatusIcon status={status} />
                <div style={{ minWidth: 0, flex: 1 }}>
                    <div style={{ overflowWrap: 'anywhere' }}><Heading level={3}>{appliance.name}</Heading></div>
                    <Text view={TEXT_VIEW.secondary}>{[appliance.address, appliance.tenant?.name].filter(Boolean).join(' · ')}</Text>
                </div>
                {appliance.role && <span style={{ border: BORDER, borderRadius: 12, padding: '2px 10px', whiteSpace: 'nowrap', color: MUTED }}><Text>{ROLE[appliance.role] ?? appliance.role}</Text></span>}
            </div>

            {appliance.key === 'none' && <Text view={TEXT_VIEW.secondary}>{lang.APPL_NO_KEY}</Text>}
            {error && <Text view={TEXT_VIEW.error}>{error}</Text>}
            {appliance.key !== 'none' && !data && !error && <Text view={TEXT_VIEW.secondary}>{lang.PLEASE_WAIT}</Text>}
            {data && (
                <>
                    {data.appliance && <Text>{`${data.appliance.productName} ${data.appliance.productVersion}`}</Text>}
                    {data.resources && <Meter label='CPU' percent={data.resources.cpuTotalUsage} detail={`${data.resources.cpuCount} vCPU`} />}
                    {ram !== null && data.resources && <Meter label={lang.APPL_MEMORY} percent={ram} detail={gib(data.resources.totalRam)} />}
                    {disk && <Meter label={`${lang.APPL_DISK} ${disk.name}`} percent={disk.percent} detail={gib(disk.total)} />}
                </>
            )}

            <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' }}>
                <Button view={BUTTON_VIEW.primary} onClick={onOpen}>{appliance.key === 'none' ? lang.APPL_ENTER_KEY : lang.APPL_MANAGE}</Button>
                {isVsa && <Button view={BUTTON_VIEW.secondary} onClick={() => window.open(swaggerUrl(appliance.address), '_blank', 'noopener')}>{lang.APPL_SWAGGER}</Button>}
                <Button view={BUTTON_VIEW.secondary} onClick={() => window.open(hostUiUrl(appliance.address), '_blank', 'noopener')}>{lang.APPL_HOST_UI}</Button>
            </div>
        </article>
    );
};

export const ManagementPage: React.FC<{ internal?: boolean }> = ({ internal }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const [appliances, setAppliances] = useState<Appliance[] | null>(null);
    const [error, setError] = useState('');
    const [tenant, setTenant] = useState('');
    const [stamp, setStamp] = useState(0);

    const load = () => {
        setError('');
        applianceApi.list(transportService as any)
            .then((list) => { setAppliances(list); setStamp(s => s + 1); })
            .catch((e) => { setAppliances([]); setError(errorMessage(e, lang.ERROR)); });
    };
    useEffect(load, []);

    const [add, addActions] = useModal({ render: ({ deactivate }) => <AddApplianceDialog deactivate={deactivate} onAdded={load} /> });
    const [open, openActions] = useModal<{ appliance: Appliance; }>({
        render: ({ deactivate, data }) => (data ? <ApplianceDialog appliance={data.appliance} deactivate={() => { deactivate(); load(); }} /> : <></>),
    });

    const tenants = [...new Map((appliances ?? []).flatMap(a => (a.tenant ? [[a.tenant.uid, a.tenant.name] as [string, string]] : []))).entries()];
    const shown = (appliances ?? []).filter(a => !tenant || a.tenant?.uid === tenant);

    const page = (
        <div style={{ display: 'grid', gap: 16, alignContent: 'start' }}>
            <StackView gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                <Button view={BUTTON_VIEW.primary} onClick={() => addActions.activate()}>{lang.APPL_ADD}</Button>
                <Button view={BUTTON_VIEW.secondary} onClick={load}>{lang.APPL_REFRESH}</Button>
                {tenants.length > 0 && (
                    <Combobox<[string, string], string>
                        data={[['', lang.ALL_TENANTS], ...tenants]}
                        value={tenant}
                        valueGetter={t => t[0]}
                        textGetter={t => t[1]}
                        onChange={uid => setTenant(uid ?? '')}
                    />
                )}
            </StackView>
            {error && <NoteBarSh status={NOTEBAR_STATUS.error}>{error}</NoteBarSh>}
            {!appliances && <Text view={TEXT_VIEW.secondary}>{lang.PLEASE_WAIT}</Text>}
            {appliances && appliances.length === 0 && !error && (
                <div style={{ ...card, maxWidth: 640 }}>
                    <Text weight={TEXT_WEIGHT.semiBold}>{lang.APPL_EMPTY_TITLE}</Text>
                    <Text>{lang.APPL_EMPTY_TEXT}</Text>
                </div>
            )}
            <div style={{ display: 'grid', gap: 16, gridTemplateColumns: 'repeat(auto-fill, minmax(300px, 1fr))' }}>
                {shown.map(a => <Tile key={a.id} appliance={a} stamp={stamp} onOpen={() => openActions.activate({ appliance: a })} />)}
            </div>
            {add}
            {open}
        </div>
    );

    return internal ? <InternalFrame title={lang.APPLIANCE_MANAGEMENT}>{page}</InternalFrame> : page;
};
