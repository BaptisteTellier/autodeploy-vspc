/**
 * Deployments: every deployment started from the plugin, newest first, filterable by tenant.
 * New Deployment opens the wizard; Open shows the live state and actions; Connections manages
 * the saved hypervisor connections; Delete removes a finished deployment from the history.
 */

import React, { useEffect, useRef, useState } from 'react';
import { Combobox, SPACE_FILL, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, StatusIcon, TEXT_VIEW, TOOLBAR_ITEM_TYPE, Text, toolbarItemDecorators, useModal } from '@veeam/components';
import { Grid, ToolbarSh, useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import { NotificationDialogsTextKeys } from '@veeam-vspc/shared/vspc/core';

import type { GridColumnProps } from '@veeam-vspc/shared/components';
import type { TemplateLang } from '#/configs/languages';

import { InternalFrame } from '#/views/components/InternalFrame';
import { format, seedApi } from '#/core/api';
import { deployApi, errorMessage } from '#/core/deploy-api';
import { VSPC_ATTACH } from '#/core/features';
import { ConnectionsDialog } from '#/views/components/ConnectionsDialog/ConnectionsDialog';
import { DeploymentDetail, stateStatus } from '#/views/components/DeploymentDetail/DeploymentDetail';
import { DeployWizard } from '#/views/components/DeployWizard/DeployWizard';
import { kindOf, newDeployForm, providerOf } from '#/views/components/DeployWizard/deploy-form';

import type { Tenant } from '#/core/api';
import type { DeploymentRecord, DeployStatus } from '#/core/deploy-api';
import type { DeployForm } from '#/views/components/DeployWizard/deploy-form';

export const DeploymentsPage: React.FC<{ internal?: boolean }> = ({ internal }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService, notificationService } = useGlobalServices();
    const transport = transportService as any;
    const gridApi = useRef<any>(undefined);
    const tenantFilter = useRef('');
    const [filterValue, setFilterValue] = useState('');
    const [tenants, setTenants] = useState<Tenant[]>([]);
    const [status, setStatus] = useState<DeployStatus | null>(null);

    useEffect(() => {
        seedApi.tenants(transport).then(setTenants).catch(() => undefined);
        deployApi.status(transport).then(setStatus).catch(() => undefined);
    }, []);

    const reload = () => gridApi.current?.reloadGrid();
    const withSelected = (act: (row: DeploymentRecord) => unknown) => {
        const row = gridApi.current?.selected?.[0] as DeploymentRecord | undefined;
        if (row) { void act(row); }
    };

    const [detail, detailActions] = useModal<{ id: string; }>({
        render: ({ deactivate, data }) => (data ? <DeploymentDetail id={data.id} deactivate={() => { deactivate(); reload(); }} onChanged={reload} /> : <></>),
    });
    const [wizard, wizardActions] = useModal<{ form: DeployForm; }>({
        render: ({ deactivate, data }) => (data ? (
            <DeployWizard
                form={data.form}
                status={{ attachAvailable: !!status?.attachAvailable, attachProblem: status?.attachProblem ?? null }}
                deactivate={deactivate}
                onStarted={(record) => { reload(); detailActions.activate({ id: record.id }); }}
            />
        ) : <></>),
    });
    const [connections, connectionsActions] = useModal({
        render: ({ deactivate }) => <ConnectionsDialog deactivate={deactivate} />,
    });

    const remove = (d: DeploymentRecord) => notificationService
        .confirm(lang.CONFIRM, lang.DEPLOYMENT_DELETE_CONFIRM)
        .then((b: unknown) => (b === NotificationDialogsTextKeys.Yes ? deployApi.remove(transport, d.id).then(reload) : undefined))
        .catch(e => notificationService.error(lang.ERROR, errorMessage(e, lang.ERROR)));

    const columns: GridColumnProps<DeploymentRecord>[] = [
        { id: 'createdAt', title: lang.CREATED, cell: row => new Date(row.createdAt).toLocaleString(), width: 170 },
        { id: 'tenant', title: lang.TENANTS, cell: row => row.tenant?.name ?? '—' },
        { id: 'kind', title: lang.DEPLOY_TOPOLOGY, cell: row => kindOf(row.kind).label },
        { id: 'provider', title: lang.DEPLOY_PROVIDER, cell: row => providerOf(row.provider).label },
        {
            id: 'state',
            title: lang.STATE,
            cell: row => (
                <StackView gap={STACK_GAP.s}>
                    <StatusIcon status={stateStatus(row.state)} />
                    <Text>{row.state}</Text>
                </StackView>
            ),
            width: 110,
        },
        { id: 'nodes', title: lang.NODES, cell: row => row.nodes.map(n => `${n.hostname}${n.ip ? ` (${n.ip})` : ''}`).join(', ') },
        ...(VSPC_ATTACH ? [{ id: 'attach', title: lang.DEPLOY_ATTACH_SHORT, cell: (row: DeploymentRecord) => (row.attach.requested ? row.attach.state : '—'), width: 110 }] : []),
        { id: 'createdBy', title: lang.CREATED_BY, cell: row => row.createdBy },
    ];
    const single = [toolbarItemDecorators.disallowWithoutSingleSelection()];
    const engineDown = status && status.engine !== 'Running';

    const page = (
        <StackView direction={STACK_DIRECTION.column} spaceFill={SPACE_FILL.all} gap={STACK_GAP.s} style={{ height: '100%' }}>
            {engineDown && (
                <Text view={TEXT_VIEW.error}>{format(lang.ENGINE_DOWN, status!.engine, status!.engineError ?? '')}</Text>
            )}
            <StackView gap={STACK_GAP.m} align={STACK_ALIGN.center} style={{ paddingLeft: 12 }}>
                <Text>{`${lang.TENANT_FILTER}:`}</Text>
                <Combobox<[string, string], string>
                    data={[['', lang.ALL_TENANTS] as [string, string], ...tenants.map(t => [t.uid, t.name] as [string, string])]}
                    value={filterValue}
                    valueGetter={t => t[0]}
                    textGetter={t => t[1]}
                    onChange={(uid) => { tenantFilter.current = uid ?? ''; setFilterValue(uid ?? ''); reload(); }}
                />
            </StackView>
            <Grid
                stateId='Autodeploy.Deployments'
                api={gridApi}
                defaultColumnMinWidth={80}
                columns={columns}
                disablePagination
                texts={{ empty: lang.NO_DEPLOYMENTS }}
                data={() => deployApi.list(transport, tenantFilter.current || undefined)
                    .then(data => ({ data, meta: { pagingInfo: { total: data.length } } }))}
                selection={{ field: 'id', checkbox: false, multiple: false }}
                toolbar={(
                        <ToolbarSh
                            isLastToolbar
                            items={[
                                {
                                    type: TOOLBAR_ITEM_TYPE.button,
                                    text: lang.NEW_DEPLOYMENT,
                                    disabled: !!engineDown,
                                    onClick: () => wizardActions.activate({ form: newDeployForm(tenantFilter.current) }),
                                },
                                {
                                    type: TOOLBAR_ITEM_TYPE.button,
                                    text: lang.OPEN,
                                    onClick: () => withSelected(d => detailActions.activate({ id: d.id })),
                                    decorators: single,
                                },
                                {
                                    type: TOOLBAR_ITEM_TYPE.button,
                                    text: lang.CONNECTIONS,
                                    onClick: () => connectionsActions.activate(),
                                },
                                {
                                    type: TOOLBAR_ITEM_TYPE.button,
                                    text: lang.DELETE,
                                    onClick: () => withSelected(remove),
                                    decorators: single,
                                },
                            ]}
                        />
                )}
            />
            {wizard}
            {detail}
            {connections}
        </StackView>
    );

    return internal ? <InternalFrame title={lang.DEPLOYMENTS}>{page}</InternalFrame> : page;
};
