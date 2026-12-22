import React, { useEffect, useState } from 'react';
import { CONTROL_WIDTH, Combobox, DIALOG_SIZE, Dialog, FieldLayout, PasswordInput, TEXT_VIEW, Text, TextInput } from '@veeam/components';
import { useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import type { TemplateLang } from '#/configs/languages';

import { seedApi } from '#/core/api';
import { applianceApi } from '#/core/appliance-api';
import { errorMessage } from '#/core/deploy-api';

import type { Tenant } from '#/core/api';

/** Adds an appliance that the plugin did not deploy, with a key made in its Host Management page. */
export const AddApplianceDialog: React.FC<{ deactivate: () => void; onAdded: () => void; }> = ({ deactivate, onAdded }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const transport = transportService as any;
    const [form, setForm] = useState({ name: '', address: '', key: '', tenantUid: '' });
    const [tenants, setTenants] = useState<Tenant[]>([]);
    const [saving, setSaving] = useState(false);
    const [error, setError] = useState('');
    const set = (part: Partial<typeof form>) => setForm(f => ({ ...f, ...part }));

    useEffect(() => { seedApi.tenants(transport).then(setTenants).catch(() => undefined); }, []);

    const save = () => {
        setSaving(true);
        setError('');
        applianceApi.add(transport, form)
            .then(() => { onAdded(); deactivate(); })
            .catch((e) => { setSaving(false); setError(errorMessage(e, lang.ERROR)); });
    };

    return (
        <Dialog
            header={lang.APPL_ADD}
            size={{ width: DIALOG_SIZE.m, height: DIALOG_SIZE.auto }}
            onRequestClose={deactivate}
            loading={saving}
            actions={[{ text: lang.APPL_ADD, onClick: save, disabled: saving || !form.address.trim() || !form.key.trim() }, { text: lang.CANCEL, onClick: deactivate }]}
        >
            <div style={{ display: 'grid', gap: 12 }}>
                <Text view={TEXT_VIEW.secondary}>{lang.APPL_ADD_HINT}</Text>
                <FieldLayout label={`${lang.APPL_ADDRESS}:`}><TextInput width={CONTROL_WIDTH.l} value={form.address} onChange={address => set({ address })} /></FieldLayout>
                <FieldLayout label={`${lang.APPL_KEY}:`}><PasswordInput width={CONTROL_WIDTH.l} value={form.key} hasEye placeholder='vhmk_…' autocomplete='new-password' onChange={key => set({ key })} /></FieldLayout>
                <FieldLayout label={`${lang.APPL_NAME}:`}><TextInput width={CONTROL_WIDTH.l} value={form.name} placeholder={lang.APPL_NAME_HINT} onChange={name => set({ name })} /></FieldLayout>
                <FieldLayout label={`${lang.DEPLOY_TENANT}:`}>
                    <Combobox<Tenant, string>
                        width={CONTROL_WIDTH.l}
                        data={[{ uid: '', name: '—' }, ...tenants]}
                        value={form.tenantUid}
                        valueGetter={t => t.uid}
                        textGetter={t => t.name}
                        onChange={uid => set({ tenantUid: uid ?? '' })}
                    />
                </FieldLayout>
                {error && <Text view={TEXT_VIEW.error}>{error}</Text>}
            </div>
        </Dialog>
    );
};
