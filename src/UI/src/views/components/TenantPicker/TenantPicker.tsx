/**
 * Picks the VSPC tenants (companies) a seed ISO is for: a filter box and a checkbox list,
 * for the wizard's Review step and the "Assign tenants" dialog of the history.
 */

import React, { useEffect, useState } from 'react';
import { Checkbox, LinkButton, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, TEXT_VIEW, Text, TextInput } from '@veeam/components';
import { useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import { BORDER } from '#/views/components/styles';
import type { TemplateLang } from '#/configs/languages';

import { format, seedApi } from '#/core/api';

import type { Tenant } from '#/core/api';

export interface TenantPickerProps {
    /** The UIDs of the tenants picked. */
    value: string[];
    onChange: (value: string[]) => void;
}

export const TenantPicker: React.FC<TenantPickerProps> = ({ value, onChange }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const [tenants, setTenants] = useState<Tenant[] | null>(null);
    const [failed, setFailed] = useState(false);
    const [filter, setFilter] = useState('');

    const load = () => {
        setFailed(false);
        seedApi.tenants(transportService as any)
            .then(setTenants)
            .catch(() => setFailed(true));
    };
    useEffect(load, []);

    if (failed) {
        return (
            <StackView gap={STACK_GAP.m}>
                <Text view={TEXT_VIEW.error}>{lang.TENANTS_UNAVAILABLE}</Text>
                <LinkButton onClick={load}>{lang.RETRY}</LinkButton>
            </StackView>
        );
    }
    if (!tenants) {
        return <Text view={TEXT_VIEW.secondary}>{lang.TENANTS_LOADING}</Text>;
    }
    if (tenants.length === 0) {
        return <Text view={TEXT_VIEW.secondary}>{lang.TENANTS_NONE}</Text>;
    }

    const needle = filter.trim().toLowerCase();
    const shown = needle ? tenants.filter(t => t.name.toLowerCase().includes(needle)) : tenants;
    const toggle = (uid: string, on: boolean) => onChange(on ? Array.from(new Set(value.concat(uid))) : value.filter(v => v !== uid));
    // A picked tenant that VSPC no longer lists stays picked, so the build keeps it until it is unticked.
    const missing = value.filter(uid => !tenants.some(t => t.uid === uid));

    return (
        <StackView direction={STACK_DIRECTION.column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
            <StackView gap={STACK_GAP.m}>
                <TextInput value={filter} placeholder={lang.TENANTS_FILTER} onChange={setFilter} />
                <Text view={TEXT_VIEW.secondary}>{format(lang.TENANTS_SELECTED, value.length)}</Text>
                {value.length > 0 && <LinkButton onClick={() => onChange([])}>{lang.TENANTS_CLEAR}</LinkButton>}
            </StackView>
            <div style={{ maxHeight: 220, overflowY: 'auto', border: BORDER, borderRadius: 4, padding: 8 }}>
                <StackView direction={STACK_DIRECTION.column} align={STACK_ALIGN.fill} gap={STACK_GAP.xs}>
                    {shown.map(t => (
                        <Checkbox key={t.uid} checked={value.includes(t.uid)} onChange={on => toggle(t.uid, on)}>{t.name}</Checkbox>
                    ))}
                    {missing.map(uid => (
                        <Checkbox key={uid} checked onChange={on => toggle(uid, on)}>{`${uid} (${lang.TENANT_REMOVED})`}</Checkbox>
                    ))}
                    {shown.length === 0 && missing.length === 0 && <Text view={TEXT_VIEW.secondary}>{lang.TENANTS_NO_MATCH}</Text>}
                </StackView>
            </div>
        </StackView>
    );
};
