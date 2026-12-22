/**
 * Users editor of the Options step: the additional users of the configuration disk, with their
 * role, temporary password, MFA, Veeam Backup roles and API keys. Same fields, defaults and rules
 * as the users editor of autodeploy-web (views/users_editor.html, app.js usersEditor).
 */

import React, { useState } from 'react';
import { CONTROL_WIDTH, Button, Checkbox, Combobox, FieldLayout, LinkButton, NumberInput, PasswordInput, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, TEXT_VIEW, TEXT_WEIGHT, Text, TextInput } from '@veeam/components';
import { useGlobalLang } from '@veeam-vspc/shared/components';

import type { FieldLayoutControlElementProps } from '@veeam/components';
import { BORDER, SUBTLE } from '#/views/components/styles';
import type { TemplateLang } from '#/configs/languages';

import { format } from '#/core/api';
import {
    API_SCOPES, cleanBase32, genApiKeyValue, genBase32, genPassword, newApiKey, newUser,
    ROLE_HA, ROLE_SA, ROLE_SO, ROLE_USER, roleChanged, USER_ROLES, VBR_ROLE_HA, VBR_ROLES_USER,
} from './seed-form';

import type { ApiKeyForm, UserForm } from './seed-form';

const column = STACK_DIRECTION.column;

const card: React.CSSProperties = { border: BORDER, borderRadius: 6, padding: 12, width: '100%', boxSizing: 'border-box' };
const section: React.CSSProperties = { borderTop: BORDER, paddingTop: 10 };
const grid = (columns: number): React.CSSProperties => ({ display: 'grid', gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))`, gap: '4px 16px' });

const Field: React.FC<{ label: string; children: React.ReactElement<FieldLayoutControlElementProps>; }> = ({ label, children }) => (
    <FieldLayout label={`${label}:`}>{children}</FieldLayout>
);

const toggle = (list: string[], value: string, on: boolean): string[] =>
    (on ? Array.from(new Set(list.concat(value))) : list.filter(v => v !== value));

export const UsersEditor: React.FC<{ users: UserForm[]; vsa: boolean; onChange: () => void; }> = ({ users, vsa, onChange }) => {
    const lang = useGlobalLang<TemplateLang>();
    const [, setVersion] = useState(0);
    const changed = () => {
        setVersion(v => v + 1);
        onChange();
    };
    const update = <T extends object>(target: T, patch: Partial<T>) => {
        Object.assign(target, patch);
        changed();
    };

    const apiKey = (user: UserForm, key: ApiKeyForm, j: number) => (
        <div key={key.id} style={{ ...card, background: SUBTLE }}>
            <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                <StackView gap={STACK_GAP.m}>
                    <Text weight={TEXT_WEIGHT.semiBold}>{format(lang.UE_API_KEY, String(j + 1))}</Text>
                    <LinkButton onClick={() => { user.apiKeys.splice(j, 1); changed(); }}>{lang.REMOVE}</LinkButton>
                </StackView>
                <Field label={lang.UE_API_VALUE}>
                    <StackView gap={STACK_GAP.s}>
                        <PasswordInput width={CONTROL_WIDTH.l} value={key.value} hasEye onChange={value => update(key, { value })} />
                        <LinkButton onClick={() => update(key, { value: genApiKeyValue() })}>{lang.GENERATE}</LinkButton>
                    </StackView>
                </Field>
                <Text view={TEXT_VIEW.secondary}>{lang.UE_API_VALUE_HINT}</Text>
                <div style={grid(2)}>
                    <Field label={lang.UE_API_NAME}>
                        <TextInput width={CONTROL_WIDTH.l} value={key.name} onChange={name => update(key, { name })} />
                    </Field>
                    <Field label={lang.UE_API_DAYS}>
                        <NumberInput value={key.validForDays} minValue={1} maxValue={365} onChange={days => update(key, { validForDays: days ?? 0 })} />
                    </Field>
                </div>
                <Field label={lang.UE_API_DESC}>
                    <TextInput width={CONTROL_WIDTH.l} value={key.description} onChange={description => update(key, { description })} />
                </Field>
                <Text weight={TEXT_WEIGHT.semiBold}>{`${lang.UE_API_SCOPES}:`}</Text>
                <div style={grid(3)}>
                    {API_SCOPES.map(scope => (
                        <Checkbox key={scope} checked={key.scopes.includes(scope)} onChange={on => update(key, { scopes: toggle(key.scopes, scope, on) })}>
                            {scope}
                        </Checkbox>
                    ))}
                </div>
                <Field label={lang.UE_API_SCOPES_EXTRA}>
                    <TextInput width={CONTROL_WIDTH.l} value={key.scopesExtra} onChange={scopesExtra => update(key, { scopesExtra })} />
                </Field>
            </StackView>
        </div>
    );

    const user = (u: UserForm, i: number) => {
        const mfaShown = (u.role === ROLE_HA || u.role === ROLE_SO) && !u.temp;
        const vbrShown = vsa && (u.role === ROLE_HA || u.role === ROLE_USER);

        return (
            <div key={u.id} style={card}>
                <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                    <StackView gap={STACK_GAP.m}>
                        <Text weight={TEXT_WEIGHT.semiBold}>{format(lang.UE_USER, String(i + 1))}</Text>
                        <LinkButton onClick={() => { users.splice(i, 1); changed(); }}>{lang.REMOVE}</LinkButton>
                    </StackView>
                    <div style={grid(2)}>
                        <Field label={lang.UE_NAME}>
                            <TextInput width={CONTROL_WIDTH.l} value={u.name} onChange={name => update(u, { name })} />
                        </Field>
                        <Field label={lang.UE_ROLE}>
                            <Combobox<string, string>
                                width={CONTROL_WIDTH.l}
                                data={USER_ROLES}
                                value={u.role}
                                valueGetter={r => r}
                                textGetter={r => r}
                                isOptionDisabled={r => r === ROLE_SA && !vsa}
                                onChange={(role) => {
                                    u.role = role ?? ROLE_USER;
                                    roleChanged(u);
                                    changed();
                                }}
                            />
                        </Field>
                        <Field label={lang.UE_PASSWORD}>
                            <StackView gap={STACK_GAP.s}>
                                <PasswordInput width={CONTROL_WIDTH.l} value={u.password} hasEye onChange={password => update(u, { password })} />
                                <LinkButton onClick={() => update(u, { password: genPassword() })}>{lang.GENERATE}</LinkButton>
                            </StackView>
                        </Field>
                        <Field label={lang.UE_DESCRIPTION}>
                            <TextInput width={CONTROL_WIDTH.l} value={u.description} onChange={description => update(u, { description })} />
                        </Field>
                    </div>
                    {u.role === ROLE_SA && !vsa && <Text view={TEXT_VIEW.error}>{lang.UE_SA_VSA_ONLY}</Text>}

                    <Checkbox checked={u.temp} onChange={temp => update(u, { temp })}>{lang.UE_TEMP}</Checkbox>

                    {mfaShown && (
                        <div style={section}>
                            <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                                <Checkbox checked={u.mfa || u.role === ROLE_SO} disabled={u.role === ROLE_SO} onChange={mfa => update(u, { mfa })}>
                                    {lang.UE_MFA}
                                </Checkbox>
                                {u.role === ROLE_SO && <Text view={TEXT_VIEW.secondary}>{lang.UE_MFA_SO_FORCED}</Text>}
                                {(u.mfa || u.role === ROLE_SO) && (
                                    <Field label={lang.UE_MFA_KEY}>
                                        <StackView gap={STACK_GAP.s}>
                                            <PasswordInput width={CONTROL_WIDTH.l} value={u.mfaKey} hasEye onChange={value => update(u, { mfaKey: cleanBase32(value, 16) })} />
                                            <LinkButton onClick={() => update(u, { mfaKey: genBase32(16) })}>{lang.GENERATE}</LinkButton>
                                        </StackView>
                                    </Field>
                                )}
                            </StackView>
                        </div>
                    )}

                    {vbrShown && (
                        <div style={section}>
                            <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                                <Text weight={TEXT_WEIGHT.semiBold}>{`${lang.UE_VBR_ROLES}:`}</Text>
                                {u.role === ROLE_HA && (
                                    <>
                                        <Checkbox checked={u.vbrRoles.includes(VBR_ROLE_HA)} onChange={on => update(u, { vbrRoles: toggle(u.vbrRoles, VBR_ROLE_HA, on) })}>
                                            {VBR_ROLE_HA}
                                        </Checkbox>
                                        <Text view={TEXT_VIEW.secondary}>{lang.UE_VBR_HA_NOTE}</Text>
                                    </>
                                )}
                                {u.role === ROLE_USER && (
                                    <>
                                        <div style={grid(2)}>
                                            {VBR_ROLES_USER.map(role => (
                                                <Checkbox key={role} checked={u.vbrRoles.includes(role)} onChange={on => update(u, { vbrRoles: toggle(u.vbrRoles, role, on) })}>
                                                    {role}
                                                </Checkbox>
                                            ))}
                                        </div>
                                        <Field label={lang.UE_VBR_EXTRA}>
                                            <TextInput width={CONTROL_WIDTH.l} value={u.vbrExtra} onChange={vbrExtra => update(u, { vbrExtra })} />
                                        </Field>
                                    </>
                                )}
                            </StackView>
                        </div>
                    )}

                    {u.role === ROLE_HA && (
                        <div style={section}>
                            <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                                <StackView gap={STACK_GAP.m}>
                                    <Text weight={TEXT_WEIGHT.semiBold}>{lang.UE_API_KEYS}</Text>
                                    <LinkButton onClick={() => { u.apiKeys.push(newApiKey()); changed(); }}>{lang.UE_API_ADD}</LinkButton>
                                </StackView>
                                {u.apiKeys.map((k, j) => apiKey(u, k, j))}
                            </StackView>
                        </div>
                    )}
                </StackView>
            </div>
        );
    };

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <Text>{lang.UE_HELP}</Text>
            {users.length === 0 && <Text view={TEXT_VIEW.secondary}>{lang.UE_EMPTY}</Text>}
            {users.map(user)}
            <div>
                <Button onClick={() => { users.push(newUser()); changed(); }}>{lang.UE_ADD}</Button>
            </div>
        </StackView>
    );
};
