/**
 * Build history: every seed ISO built through the plugin, newest first.
 * New opens the wizard; Duplicate opens it with a build's configuration (secrets regenerated);
 * Download, Assign tenants and Delete act on the selected build; the tenant filter shows only
 * the builds of one VSPC tenant.
 */

import React, { useEffect, useRef, useState } from 'react';
import { Combobox, DIALOG_SIZE, Dialog, SPACE_FILL, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, TEXT_VIEW, TOOLBAR_ITEM_TYPE, Text, toolbarItemDecorators, useModal } from '@veeam/components';
import { Add } from '@veeam/icons';
import { Grid, ToolbarSh, useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import { NotificationDialogsTextKeys } from '@veeam-vspc/shared/vspc/core';

import type { GridColumnProps } from '@veeam-vspc/shared/components';
import type { TemplateLang } from '#/configs/languages';

import { InternalFrame } from '#/views/components/InternalFrame';
import { format, seedApi } from '#/core/api';
import { fromConfig, SeedWizard, withFreshSecrets } from '#/views/components/SeedWizard';
import { TenantPicker } from '#/views/components/TenantPicker';

import type { BuildInfo, SeedDefaults, Tenant } from '#/core/api';
import type { SeedForm } from '#/views/components/SeedWizard';

const formatSize = (bytes: number) => (bytes >= 1024 * 1024 ? `${(bytes / 1024 / 1024).toFixed(1)} MB` : `${Math.ceil(bytes / 1024)} KB`);
const formatDate = (iso: string) => new Date(iso).toLocaleString();
const tenantNames = (build: BuildInfo) => (build.tenants ?? []).map(t => t.name).join(', ');

/** "Assign tenants" dialog: replaces the tenants of one build. */
const AssignTenantsDialog: React.FC<{ build: BuildInfo; deactivate: () => void; onSaved: () => void; }> = ({ build, deactivate, onSaved }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService, notificationService } = useGlobalServices();
    const [value, setValue] = useState((build.tenants ?? []).map(t => t.uid));
    const [saving, setSaving] = useState(false);

    const save = () => {
        setSaving(true);
        seedApi.setTenants(transportService as any, build.id, value)
            .then(() => {
                onSaved();
                deactivate();
            })
            .catch((e: any) => {
                setSaving(false);
                notificationService.error(lang.ERROR, e?.errors?.[0]?.message ?? lang.TENANTS_UNAVAILABLE);
            });
    };

    return (
        <Dialog
            header={format(lang.ASSIGN_TENANTS_TITLE, build.fileName)}
            size={{ width: DIALOG_SIZE.m, height: DIALOG_SIZE.auto }}
            onRequestClose={deactivate}
            loading={saving}
            actions={[
                { text: lang.OK, onClick: save, disabled: saving },
                { text: lang.CANCEL, onClick: deactivate },
            ]}
        >
            <StackView direction={STACK_DIRECTION.column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
                <Text view={TEXT_VIEW.secondary}>{lang.TENANTS_HINT}</Text>
                <TenantPicker value={value} onChange={setValue} />
            </StackView>
        </Dialog>
    );
};

export const BuildsPage: React.FC<{ internal?: boolean }> = ({ internal }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService, fileTransportService, notificationService } = useGlobalServices();
    const transport = transportService as any;
    const gridApi = useRef<any>(undefined);
    const [defaults, setDefaults] = useState<SeedDefaults | null>(null);
    const [tenants, setTenants] = useState<Tenant[]>([]);
    const tenantFilter = useRef('');
    const [filterValue, setFilterValue] = useState('');

    useEffect(() => {
        seedApi.defaults(transport).then(setDefaults).catch(() => undefined);
        seedApi.tenants(transport).then(setTenants).catch(() => undefined);
    }, []);

    const reload = () => gridApi.current?.reloadGrid();
    const filterBy = (uid: string) => {
        tenantFilter.current = uid;
        setFilterValue(uid);
        reload();
    };
    const withSelected = (act: (row: BuildInfo) => unknown) => {
        const row = gridApi.current?.selected?.[0] as BuildInfo | undefined;
        if (row) { void act(row); }
    };

    const [wizard, wizardActions] = useModal<{ form: SeedForm; note?: string; }>({
        render: ({ deactivate, data }) => (data ? (
            <SeedWizard
                form={data.form}
                note={data.note}
                deactivate={deactivate}
                onBuilt={reload}
            />
        ) : <></>),
    });

    const openNew = () => seedApi.defaults(transport)
        .then((d) => {
            setDefaults(d);
            wizardActions.activate({ form: fromConfig(d.config) });
        });

    const [assign, assignActions] = useModal<{ build: BuildInfo; }>({
        render: ({ deactivate, data }) => (data ? <AssignTenantsDialog build={data.build} deactivate={deactivate} onSaved={reload} /> : <></>),
    });

    const openDuplicate = (build: BuildInfo) => Promise.all([seedApi.config(transport, build.id), seedApi.secrets(transport)])
        .then(([config, secrets]) => {
            const form = withFreshSecrets(fromConfig(config), secrets);
            form.tenants = (build.tenants ?? []).map(t => t.uid);
            wizardActions.activate({ form, note: lang.DUPLICATE_SECRETS_NOTE });
        });

    const remove = (build: BuildInfo) => notificationService
        .confirm(lang.DELETE_BUILD_TITLE, format(lang.DELETE_BUILD_TEXT, build.fileName))
        .then((button: unknown) => {
            if (button === NotificationDialogsTextKeys.Yes) {
                return seedApi.remove(transport, build.id).then(reload);
            }
        });

    const columns: GridColumnProps<BuildInfo>[] = [
        { id: 'createdAt', title: lang.CREATED, cell: row => formatDate(row.createdAt), width: 170 },
        { id: 'hostname', title: lang.HOSTNAME, cell: row => row.hostname },
        { id: 'tenants', title: lang.TENANTS, cell: row => tenantNames(row) },
        { id: 'applianceType', title: lang.TYPE, cell: row => row.applianceType, width: 90 },
        { id: 'installMode', title: lang.INSTALL_MODE, cell: row => row.installMode, width: 110 },
        { id: 'network', title: lang.NETWORK, cell: row => row.network },
        { id: 'fileName', title: lang.ISO_FILE, cell: row => row.fileName },
        { id: 'size', title: lang.SIZE, cell: row => formatSize(row.size), width: 90 },
        { id: 'createdBy', title: lang.CREATED_BY, cell: row => row.createdBy },
    ];

    const single = [toolbarItemDecorators.disallowWithoutSingleSelection()];

    const page = (
        <StackView direction={STACK_DIRECTION.column} spaceFill={SPACE_FILL.all} gap={STACK_GAP.s} style={{ height: '100%' }}>
            <StackView gap={STACK_GAP.m} align={STACK_ALIGN.center} style={{ paddingLeft: 12 }}>
                <Text>{`${lang.TENANT_FILTER}:`}</Text>
                <Combobox<[string, string], string>
                    data={[['', lang.ALL_TENANTS] as [string, string], ...tenants.map(t => [t.uid, t.name] as [string, string])]}
                    value={filterValue}
                    valueGetter={t => t[0]}
                    textGetter={t => t[1]}
                    onChange={uid => filterBy(uid ?? '')}
                />
            </StackView>
            {defaults && (
                <Text view={TEXT_VIEW.secondary} style={{ paddingLeft: 12 }}>
                    {`${format(lang.HISTORY_NOTE, defaults.retention.maxBuilds, defaults.retention.maxAgeDays)} autodeploy ${defaults.autodeployVersion}.`}
                </Text>
            )}
            <Grid
                stateId='Autodeploy.Builds'
                api={gridApi}
                defaultColumnMinWidth={80}
                columns={columns}
                disablePagination
                texts={{ empty: lang.NO_BUILDS }}
                data={() => seedApi.list(transport, tenantFilter.current || undefined)
                    .then(data => ({ data, meta: { pagingInfo: { total: data.length } } }))}
                selection={{ field: 'id', checkbox: false, multiple: false }}
                toolbar={(
                        <ToolbarSh
                            isLastToolbar
                            items={[
                                {
                                    type: TOOLBAR_ITEM_TYPE.button,
                                    iconSrc: <Add />,
                                    text: lang.NEW_SEED_ISO,
                                    onClick: openNew,
                                },
                                {
                                    type: TOOLBAR_ITEM_TYPE.button,
                                    text: lang.DOWNLOAD,
                                    onClick: () => withSelected(b => seedApi.download(fileTransportService as any, b.id).catch(() => undefined)),
                                    decorators: single,
                                },
                                {
                                    type: TOOLBAR_ITEM_TYPE.button,
                                    text: lang.DUPLICATE,
                                    onClick: () => withSelected(openDuplicate),
                                    decorators: single,
                                },
                                {
                                    type: TOOLBAR_ITEM_TYPE.button,
                                    text: lang.ASSIGN_TENANTS,
                                    onClick: () => withSelected(build => assignActions.activate({ build })),
                                    decorators: single,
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
            {assign}
        </StackView>
    );

    return internal ? <InternalFrame title={lang.SEED_ISO_BUILDS}>{page}</InternalFrame> : page;
};
