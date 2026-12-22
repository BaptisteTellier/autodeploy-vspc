/**
 * "New Seed ISO" wizard. It follows the configuration-disk wizard of autodeploy-web: the steps
 * Appliance, System, Network, Accounts, Options (pick the options, then configure only those)
 * and Review, plus Tenants and Deployment for VSPC, with the same fields, defaults, generators and per-step checks.
 * The Review step also asks the service to check the configuration (same rules and messages as
 * autodeploy.ps1); Build creates the ISO and keeps it in the history, where it is downloaded.
 */

import React, { useEffect, useRef, useState } from 'react';
import { CONTROL_WIDTH, Checkbox, DIALOG_SIZE, FileInput, FormLayout, FormTitle, LinkButton, NumberInput, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, STATUSES, StackView, StatusIcon, TEXT_VIEW, TEXT_WEIGHT, Text } from '@veeam/components';
import { CheckboxSh, ComboboxSh, DialogWizard, FormOld, NumberInputSh, PasswordInputSh, RadiobuttonSh, TextInputSh, Textarea, useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import type { DialogWizardStep, WizardStepData } from '@veeam-vspc/shared/components';
import { BORDER, MUTED, SUBTLE } from '#/views/components/styles';
import type { TemplateLang } from '#/configs/languages';

import { format, saveTextFile, seedApi } from '#/core/api';
import { VSPC_ATTACH } from '#/core/features';
import {
    APPLIANCE_TYPES, availableOptions, checkAccounts, checkNetwork, checkOptions, checkSystem, cleanBase32, externalManagersOn,
    genBase32, genGuid, genMac, genPassword, HOST_USER, INSTALL_MODES, INTERFACE_NAMES, isVsa, secretsSheet,
    selectedOptions, TIMEZONE_CUSTOM, TIMEZONES, timezoneOf, toConfig, VSPC_SERVICE_USER,
} from './seed-form';
import { UsersEditor } from './UsersEditor';
import { StepTop } from '#/views/components/StepTop';
import { TenantPicker } from '#/views/components/TenantPicker';

import type { BuildInfo, ValidationResult } from '#/core/api';
import type { OptionKey, SeedForm } from './seed-form';

export interface SeedWizardProps {
    form: SeedForm;
    note?: string;
    onBuilt: (build: BuildInfo) => void;
    deactivate: () => void;
}

const column = STACK_DIRECTION.column;
const fieldSize = CONTROL_WIDTH.l;
const wideSize = CONTROL_WIDTH.full;

/** Re-renders the step shown, for example to show a failed check. Set by the step itself. */
const refreshers = new WeakMap<SeedForm, () => void>();

/** A step check: its message is shown under the step, and Next stays on the step. */
const checked = (check: (form: SeedForm) => string, after?: (form: SeedForm) => void) =>
    ({ data }: WizardStepData<SeedForm>): boolean => {
        data.stepError = check(data);
        if (!data.stepError) {
            after?.(data);
        }
        refreshers.get(data)?.();
        return !data.stepError;
    };

/**
 * A step's fields, bound to the wizard's shared form object. Changing `version` remounts the
 * fields, so a value set from code (a generator, a dependent checkbox) is shown.
 */
const useStep = (form: SeedForm) => {
    const [version, setVersion] = useState(0);
    const refresh = () => setVersion(v => v + 1);
    useEffect(() => {
        refreshers.set(form, refresh);
        return () => { refreshers.delete(form); };
    }, [form]);
    return { version, refresh };
};

const StepForm: React.FC<{ form: SeedForm; version: number; onChange?: (form: SeedForm) => void; children: (form: SeedForm) => React.ReactNode; }> =
    ({ form, version, onChange, children }) => {
        const [, setVersion] = useState(0);

        return (
            <FormOld
                key={version}
                value={form}
                onChange={(value: SeedForm) => {
                    Object.assign(form, value);
                    onChange?.(form);
                    setVersion(v => v + 1);
                }}
            >
                <FormLayout inlineLabel>
                    {children(form)}
                </FormLayout>
            </FormOld>
        );
    };

/** A checkbox spans the form: directly in the grid, its text would widen the column of the labels and crush the fields. */
const Check: React.FC<React.ComponentProps<typeof CheckboxSh>> = props => <div><CheckboxSh {...props} /></div>;

const Note: React.FC<{ status: STATUSES; children: React.ReactNode; }> = ({ status, children }) => (
    <StackView gap={STACK_GAP.s}>
        <StatusIcon status={status} />
        <Text view={status === STATUSES.error ? TEXT_VIEW.error : TEXT_VIEW.primary}>{children}</Text>
    </StackView>
);

/** The reason Next was refused, brought into view: the step may be longer than the dialog. */
const StepError: React.FC<{ form: SeedForm; }> = ({ form }) => {
    const ref = useRef<HTMLDivElement>(null);
    useEffect(() => { ref.current?.scrollIntoView({ block: 'nearest' }); }, [form.stepError]);
    return form.stepError ? <div ref={ref}><Note status={STATUSES.error}>{form.stepError}</Note></div> : null;
};

const box: React.CSSProperties = { border: BORDER, borderRadius: 6, padding: 12, width: '100%', boxSizing: 'border-box' };
/** Full-width children: a StackView would keep each one as narrow as its text. */
const stack: React.CSSProperties = { display: 'grid', gap: 12 };
const cell: React.CSSProperties = { padding: '3px 12px 3px 0', verticalAlign: 'top' };
const mono: React.CSSProperties = { fontFamily: 'Consolas, monospace' };

const readAsBase64 = (file: File): Promise<string> => new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).replace(/^data:[^,]*,/, ''));
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(file);
});

// --- Step 1: Appliance & install mode --------------------------------------------

const ApplianceStep: React.FC<{ form: SeedForm; note?: string; }> = ({ form, note }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { version } = useStep(form);
    const modeText: Record<string, string> = {
        install: lang.INSTALL_MODE_INSTALL,
        none: lang.INSTALL_MODE_NONE,
        reinstall: lang.INSTALL_MODE_REINSTALL,
    };
    const modes = INSTALL_MODES.includes(form.InstallMode) ? INSTALL_MODES : INSTALL_MODES.concat(form.InstallMode);

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            {note && <Note status={STATUSES.info}>{note}</Note>}
            <StepForm form={form} version={version}>
                {f => (
                    <>
                        <ComboboxSh
                            name='ApplianceType'
                            label={lang.APPLIANCE_TYPE}
                            data={APPLIANCE_TYPES}
                            valueGetter={t => t}
                            textGetter={t => t}
                            width={fieldSize}
                            helpText={lang.APPLIANCE_TYPE_HELP}
                        />
                        <ComboboxSh
                            name='InstallMode'
                            label={lang.INSTALL_MODE}
                            data={modes}
                            valueGetter={m => m}
                            textGetter={m => modeText[m] ?? m}
                            width={wideSize}
                        />
                        {f.InstallMode === 'none' && <Note status={STATUSES.info}>{lang.INSTALL_NONE_NOTE}</Note>}
                        {!isVsa(f) && <Check name='VIASingleDisk' helpText={lang.VIA_SINGLE_DISK_HELP}>{lang.VIA_SINGLE_DISK}</Check>}
                    </>
                )}
            </StepForm>
            <Note status={STATUSES.info}>{lang.SEED_OUTPUT_NOTE}</Note>
        </StackView>
    );
};

// --- Step 2: Tenants -----------------------------------------------------------------

const TenantStep: React.FC<{ form: SeedForm; }> = ({ form }) => {
    const [tenants, setTenants] = useState(form.tenants);
    return <TenantPicker value={tenants} onChange={(v) => { form.tenants = v; setTenants(v); }} />;
};

// --- Step 3: System -------------------------------------------------------------

const SystemStep: React.FC<{ form: SeedForm; }> = ({ form }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { version } = useStep(form);
    const timezones: Array<[string, string]> = [['', lang.TIMEZONE_NOT_SET], ...TIMEZONES, [TIMEZONE_CUSTOM, lang.TIMEZONE_CUSTOM]];

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <StepForm form={form} version={version}>
                {f => (
                    <>
                        <ComboboxSh
                            name='Timezone'
                            label={lang.TIMEZONE}
                            data={timezones}
                            valueGetter={t => t[0]}
                            textGetter={t => t[1]}
                            width={fieldSize}
                            helpText={lang.TIMEZONE_HELP}
                        />
                        {f.Timezone === TIMEZONE_CUSTOM && (
                            <TextInputSh name='TimezoneCustom' label=' ' labelSuffix='' width={fieldSize} placeholder='e.g. America/New_York' />
                        )}
                        <TextInputSh name='Hostname' label={lang.HOSTNAME_FIELD} width={fieldSize} maxLength={63} placeholder='veeam-server' helpText={lang.HOSTNAME_HELP} />

                        {isVsa(f) && (
                            <>
                                <FormTitle>{lang.DOMAIN_JOIN}</FormTitle>
                                <Text view={TEXT_VIEW.secondary}>{lang.DOMAIN_HINT}</Text>
                                <TextInputSh name='DomainAddress' label={lang.DOMAIN_ADDRESS} width={fieldSize} placeholder='corp.example.com' />
                                {f.DomainAddress.trim() && (
                                    <>
                                        <RadiobuttonSh name='DomainCred' value='otp' label={lang.DOMAIN_CRED}>{lang.DOMAIN_OTP}</RadiobuttonSh>
                                        <RadiobuttonSh name='DomainCred' value='krb' label=' ' labelSuffix=''>{lang.DOMAIN_KERBEROS}</RadiobuttonSh>
                                        {f.DomainCred === 'otp'
                                            ? <PasswordInputSh name='DomainOneTimePassword' label={lang.DOMAIN_OTP} width={fieldSize} hasEye />
                                            : <Textarea name='DomainKerberosTicketBase64' label={lang.DOMAIN_KERBEROS} width={wideSize} />}
                                        <TextInputSh name='DomainComputerOU' label={lang.DOMAIN_OU} width={wideSize} placeholder='OU=Servers,DC=corp,DC=example,DC=com' />
                                    </>
                                )}
                            </>
                        )}
                    </>
                )}
            </StepForm>
            <StepError form={form} />
        </StackView>
    );
};

// --- Step 4: Network ------------------------------------------------------------

const InterfaceNames: React.FC = () => {
    const lang = useGlobalLang<TemplateLang>();
    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
            <Note status={STATUSES.warning}>{lang.INTERFACE_HINT}</Note>
            <table style={{ borderCollapse: 'collapse' }}>
                <thead>
                    <tr>
                        <th style={{ ...cell, textAlign: 'left' }}>{lang.INTERFACE_COL_PLATFORM}</th>
                        <th style={{ ...cell, textAlign: 'left' }}>{lang.INTERFACE_COL_ADAPTER}</th>
                        <th style={{ ...cell, textAlign: 'left' }}>{lang.INTERFACE_COL_NAME}</th>
                    </tr>
                </thead>
                <tbody>
                    {INTERFACE_NAMES.map(([platform, adapter, name, remark]) => (
                        <tr key={platform}>
                            <td style={cell}>{platform}</td>
                            <td style={cell}>{adapter}</td>
                            <td style={cell}><span style={mono}>{name}</span>{remark && ` (${remark})`}</td>
                        </tr>
                    ))}
                </tbody>
            </table>
            <Text view={TEXT_VIEW.secondary}>{lang.INTERFACE_NOTE}</Text>
        </StackView>
    );
};

const NetworkStep: React.FC<{ form: SeedForm; }> = ({ form }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { version, refresh } = useStep(form);

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <StepForm form={form} version={version}>
                {f => (
                    <>
                        <Check name='UseDHCP' helpText={lang.USE_DHCP_HELP}>{lang.USE_DHCP}</Check>
                        {!f.UseDHCP && (
                            <>
                                <TextInputSh name='StaticIP' label={lang.STATIC_IP} width={fieldSize} placeholder='192.168.1.100' />
                                <TextInputSh name='Subnet' label={lang.SUBNET_MASK} width={fieldSize} placeholder='255.255.255.0' helpText={lang.SUBNET_MASK_HELP} />
                                <TextInputSh name='Gateway' label={lang.GATEWAY} width={fieldSize} placeholder='192.168.1.1' />
                                <Textarea name='DNSServers' label={lang.DNS_SERVERS} width={wideSize} placeholder={'192.168.1.1\n8.8.8.8'} helpText={lang.DNS_SERVERS_HELP} />

                                <RadiobuttonSh name='StaticAdapter' value='mac' label={lang.STATIC_ADAPTER}>{lang.STATIC_ADAPTER_MAC}</RadiobuttonSh>
                                <RadiobuttonSh name='StaticAdapter' value='name' label=' ' labelSuffix=''>{lang.STATIC_ADAPTER_NAME}</RadiobuttonSh>
                                {f.StaticAdapter === 'mac'
                                    ? (
                                        <TextInputSh
                                            name='MacAddress'
                                            label={lang.MAC_ADDRESS}
                                            width={fieldSize}
                                            placeholder={lang.MAC_ADDRESS_PLACEHOLDER}
                                            helpText={lang.MAC_ADDRESS_HELP}
                                            suffix={<LinkButton onClick={() => { form.MacAddress = genMac(); refresh(); }}>{lang.GENERATE}</LinkButton>}
                                        />
                                    )
                                    : <TextInputSh name='InterfaceName' label={lang.INTERFACE_NAME} width={fieldSize} maxLength={15} placeholder='ens192' />}
                                {/* Inside the form, so that it follows the choice at once. */}
                                {f.StaticAdapter === 'name' && <div><InterfaceNames /></div>}
                            </>
                        )}
                        <Textarea name='HostsEntries' label={lang.HOSTS_ENTRIES} width={wideSize} placeholder={'10.0.0.10   vbr01 vbr01.lab.local\n10.0.0.11   repo01'} helpText={lang.HOSTS_ENTRIES_HELP} />
                    </>
                )}
            </StepForm>
            <StepError form={form} />
        </StackView>
    );
};

// --- Step 5: Accounts & security --------------------------------------------------

const AccountsStep: React.FC<{ form: SeedForm; }> = ({ form }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { version, refresh } = useStep(form);
    const set = (patch: Partial<SeedForm>) => { Object.assign(form, patch); refresh(); };
    const gen = (onClick: () => void) => <LinkButton onClick={onClick}>{lang.GENERATE}</LinkButton>;

    // A temporary password allows no MFA key: ticking it clears MFA, as in autodeploy-web.
    const onChange = (f: SeedForm) => {
        let remount = false;
        if (f.VeeamAdminIsTempPassword && f.VeeamAdminIsMfaEnabled) {
            f.VeeamAdminIsMfaEnabled = false;
            remount = true;
        }
        if (f.VeeamSoIsTempPassword && f.VeeamSoIsMfaEnabled) {
            f.VeeamSoIsMfaEnabled = false;
            remount = true;
        }
        const adminKey = cleanBase32(f.VeeamAdminMfaSecretKey);
        const soKey = cleanBase32(f.VeeamSoMfaSecretKey);
        if (adminKey !== f.VeeamAdminMfaSecretKey || soKey !== f.VeeamSoMfaSecretKey) {
            f.VeeamAdminMfaSecretKey = adminKey;
            f.VeeamSoMfaSecretKey = soKey;
            remount = true;
        }
        if (remount) {
            refresh();
        }
    };

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <StepForm form={form} version={version} onChange={onChange}>
                {f => (
                    <>
                        <FormTitle>{lang.VEEAM_ADMIN}</FormTitle>
                        <PasswordInputSh
                            name='VeeamAdminPassword'
                            label={lang.PASSWORD_ADMIN}
                            width={fieldSize}
                            hasEye
                            helpText={lang.PASSWORD_ADMIN_HELP}
                            suffix={gen(() => set({ VeeamAdminPassword: genPassword() }))}
                        />
                        <Check name='VeeamAdminIsTempPassword' helpText={lang.TEMP_PASSWORD_HELP}>{lang.TEMP_PASSWORD}</Check>
                        <Check name='VeeamAdminIsMfaEnabled' disabled={f.VeeamAdminIsTempPassword}>{lang.MFA_ENABLED}</Check>
                        {f.VeeamAdminIsMfaEnabled && !f.VeeamAdminIsTempPassword && (
                            <PasswordInputSh
                                name='VeeamAdminMfaSecretKey'
                                label={lang.MFA_SECRET_KEY}
                                width={fieldSize}
                                hasEye
                                helpText={lang.MFA_SECRET_KEY_HELP}
                                suffix={gen(() => set({ VeeamAdminMfaSecretKey: genBase32(16) }))}
                            />
                        )}

                        <FormTitle>{lang.VEEAM_SO}</FormTitle>
                        <Check name='VeeamSoIsEnabled' helpText={lang.SO_ENABLED_HELP}>{lang.SO_ENABLED}</Check>
                        {f.VeeamSoIsEnabled && (
                            <>
                                <Check name='VeeamSoIsTempPassword' helpText={lang.TEMP_PASSWORD_HELP}>{lang.TEMP_PASSWORD}</Check>
                                <PasswordInputSh
                                    name='VeeamSoPassword'
                                    label={lang.PASSWORD_SO}
                                    width={fieldSize}
                                    hasEye
                                    suffix={gen(() => set({ VeeamSoPassword: genPassword() }))}
                                />
                                <Check name='VeeamSoIsMfaEnabled' disabled={f.VeeamSoIsTempPassword}>{lang.MFA_ENABLED}</Check>
                                {f.VeeamSoIsMfaEnabled && (
                                    <>
                                        {!f.VeeamSoIsTempPassword && (
                                            <PasswordInputSh
                                                name='VeeamSoMfaSecretKey'
                                                label={lang.MFA_SECRET_KEY}
                                                width={fieldSize}
                                                hasEye
                                                suffix={gen(() => set({ VeeamSoMfaSecretKey: genBase32(16) }))}
                                            />
                                        )}
                                        <PasswordInputSh
                                            name='VeeamSoRecoveryToken'
                                            label={lang.RECOVERY_TOKEN}
                                            width={fieldSize}
                                            hasEye
                                            helpText={lang.RECOVERY_TOKEN_HELP}
                                            suffix={gen(() => set({ VeeamSoRecoveryToken: genGuid() }))}
                                        />
                                    </>
                                )}
                            </>
                        )}
                    </>
                )}
            </StepForm>
            <StepError form={form} />
        </StackView>
    );
};

// --- Step 6: Advanced options (pick, then configure) ------------------------------

const OptionsStep: React.FC<{ form: SeedForm; }> = ({ form }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { version, refresh } = useStep(form);
    const meta: Record<OptionKey, { label: string; desc: string; }> = {
        ntp: { label: lang.OPTION_NTP, desc: lang.OPTION_NTP_DESC },
        ha: { label: lang.OPTION_HA, desc: lang.OPTION_HA_DESC },
        lic: { label: lang.OPTION_LIC, desc: lang.OPTION_LIC_DESC },
        users: { label: lang.OPTION_USERS, desc: lang.OPTION_USERS_DESC },
    };
    const toggle = (key: OptionKey, on: boolean) => {
        form.options[key] = on;
        form.stepError = '';
        if (form.optionsPhase === 'config' && selectedOptions(form).length === 0) {
            form.optionsPhase = 'select';
        }
        refresh();
    };

    if (form.optionsPhase === 'select') {
        return (
            <div style={stack}>
                <StepTop key='select' />
                <Text weight={TEXT_WEIGHT.semiBold}>{lang.OPTIONAL}</Text>
                {availableOptions(form).map(key => (
                    <div key={key} style={box}>
                        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.xs}>
                            <Checkbox checked={form.options[key]} onChange={on => toggle(key, on)}>{meta[key].label}</Checkbox>
                            <Text view={TEXT_VIEW.secondary}>{meta[key].desc}</Text>
                        </StackView>
                    </div>
                ))}
                <StepError form={form} />
            </div>
        );
    }

    const selected = selectedOptions(form);
    const header = (key: OptionKey) => (
        <StackView gap={STACK_GAP.m}>
            <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.xs}>
                <Text weight={TEXT_WEIGHT.semiBold}>{meta[key].label}</Text>
                <Text view={TEXT_VIEW.secondary}>{meta[key].desc}</Text>
            </StackView>
            <LinkButton onClick={() => toggle(key, false)}>{lang.REMOVE}</LinkButton>
        </StackView>
    );

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <StepTop key='config' />
            <StackView gap={STACK_GAP.m}>
                <Text weight={TEXT_WEIGHT.semiBold}>{lang.STEP_OPTIONS_CONFIG_TITLE}</Text>
                <LinkButton onClick={() => { form.optionsPhase = 'select'; form.stepError = ''; refresh(); }}>{lang.CHANGE_SELECTION}</LinkButton>
            </StackView>
            <Text view={TEXT_VIEW.secondary}>{format(lang.STEP_OPTIONS_CONFIG_HINT, String(selected.length))}</Text>

            {selected.includes('ntp') && (
                <div style={box}>
                    {header('ntp')}
                    <StepForm form={form} version={version}>
                        {() => (
                            <>
                                <Textarea name='NtpServer' label={lang.NTP_SERVERS} width={wideSize} placeholder={'time.nist.gov\npool.ntp.org'} helpText={lang.NTP_SERVERS_HELP} />
                                <Check name='NtpRunSync'>{lang.NTP_RUN_SYNC}</Check>
                                <Check name='NtpStrict'>{lang.NTP_STRICT}</Check>
                            </>
                        )}
                    </StepForm>
                </div>
            )}

            {selected.includes('ha') && (
                <div style={box}>
                    {header('ha')}
                    <StepForm form={form} version={version}>
                        {() => (
                            <>
                                <Check name='ExternalManagersInstallationEnabled'>{lang.EMA_ENABLED}</Check>
                                <NumberInputSh name='ExternalManagersInstallationTimeout' label={lang.EMA_TIMEOUT} width={CONTROL_WIDTH.s} minValue={1} />
                                <Check name='HighAvailabilityEnabled' helpText={lang.HA_ENABLED_HELP}>{lang.HA_ENABLED}</Check>
                                <NumberInputSh name='HighAvailabilityTimeout' label={lang.HA_TIMEOUT} width={CONTROL_WIDTH.s} minValue={1} />
                            </>
                        )}
                    </StepForm>
                </div>
            )}

            {selected.includes('lic') && (
                <div style={box}>
                    <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                        {header('lic')}
                        <Text view={TEXT_VIEW.secondary}>{lang.LICENSE_FILE_HELP}</Text>
                        <FileInput
                            accept='.lic'
                            texts={{ buttonText: lang.LICENSE_FILE }}
                            onChange={(files) => {
                                const file = files?.[0];
                                if (!file) {
                                    return;
                                }
                                readAsBase64(file).then((base64) => {
                                    form.LicenseFile = file.name;
                                    form.LicenseBase64 = base64;
                                    refresh();
                                });
                            }}
                        />
                        {form.LicenseFile && <Text>{format(lang.LICENSE_SELECTED, form.LicenseFile)}</Text>}
                    </StackView>
                </div>
            )}

            {selected.includes('users') && (
                <div style={box}>
                    <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.s}>
                        {header('users')}
                        <UsersEditor users={form.users} vsa={isVsa(form)} onChange={() => { form.stepError = ''; }} />
                    </StackView>
                </div>
            )}
            <StepError form={form} />
        </StackView>
    );
};

/** Next on the selection phase opens the configuration of the options picked, or goes to Review. */
const validateOptions = (model: WizardStepData<SeedForm>): boolean => {
    const form = model.data;
    if (form.optionsPhase === 'select' && selectedOptions(form).length > 0) {
        form.optionsPhase = 'config';
        form.stepError = '';
        refreshers.get(form)?.();
        return false;
    }
    return checked(checkOptions)(model);
};

// --- Step 7: Deployment --------------------------------------------------------------

const DeploymentStep: React.FC<{ form: SeedForm; }> = ({ form }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { refresh } = useStep(form);
    const setServiceAccount = (on: boolean) => {
        form.vspcServiceAccount = on;
        if (on) {
            form.vspcServicePassword = form.vspcServicePassword || genPassword();
            // The deployment reads the account's password from the kept secrets.
            form.keepSecrets = true;
        }
        refresh();
    };

    return (
        <div style={stack}>
            <div style={box}>
                <Checkbox checked={form.keepSecrets} onChange={(on) => { form.keepSecrets = on; refresh(); }}>{lang.KEEP_SECRETS}</Checkbox>
                <Text view={TEXT_VIEW.secondary}>{lang.KEEP_SECRETS_HINT}</Text>
            </div>
            <div style={box}>
                <Checkbox
                    checked={form.hostManagement}
                    onChange={(on) => {
                        form.hostManagement = on;
                        // Appliance Management reads the key from the kept secrets.
                        if (on) { form.keepSecrets = true; }
                        refresh();
                    }}
                >
                    {format(lang.HOST_ACCOUNT, HOST_USER)}
                </Checkbox>
                <Text view={TEXT_VIEW.secondary}>{lang.HOST_ACCOUNT_HINT}</Text>
                {form.hostManagement && (
                    <div style={{ ...stack, marginTop: 8 }}>
                        <StackView gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                            <Text>{lang.HOST_KEY_DAYS}</Text>
                            <NumberInput value={form.hostKeyDays} minValue={1} maxValue={365} onChange={(v) => { form.hostKeyDays = v ?? 365; refresh(); }} />
                        </StackView>
                        <Checkbox checked={form.hostPower} onChange={(on) => { form.hostPower = on; refresh(); }}>{lang.HOST_POWER}</Checkbox>
                        {!form.keepSecrets && <Note status={STATUSES.warning}>{lang.HOST_NOT_KEPT}</Note>}
                    </div>
                )}
            </div>
            {VSPC_ATTACH && isVsa(form) && (
                <div style={box}>
                    <Checkbox checked={form.vspcServiceAccount} onChange={setServiceAccount}>{format(lang.VSPC_SERVICE_ACCOUNT, VSPC_SERVICE_USER)}</Checkbox>
                    <Text view={TEXT_VIEW.secondary}>{lang.VSPC_SERVICE_ACCOUNT_HINT}</Text>
                    {form.vspcServiceAccount && !form.keepSecrets && <Note status={STATUSES.warning}>{format(lang.VSPC_SERVICE_ACCOUNT_NOT_KEPT, VSPC_SERVICE_USER)}</Note>}
                    {form.vspcServiceAccount && !externalManagersOn(form) && <Note status={STATUSES.warning}>{lang.VSPC_NEEDS_EXTERNAL_MANAGERS}</Note>}
                </div>
            )}
        </div>
    );
};

// --- Step 8: Review & generate ----------------------------------------------------

const ReviewStep: React.FC<{ form: SeedForm; }> = ({ form }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const [result, setResult] = useState<ValidationResult | null>(null);
    const [tenantNames, setTenantNames] = useState('…');
    const config = toConfig(form);

    useEffect(() => {
        let active = true;
        setResult(null);
        seedApi.validate(transportService as any, config)
            .then(r => active && setResult(r))
            .catch(() => active && setResult(null));
        if (form.tenants.length === 0) { setTenantNames('—'); } else {
            seedApi.tenants(transportService as any)
                .then(all => active && setTenantNames(form.tenants.map(uid => all.find(t => t.uid === uid)?.name ?? uid).join(', ')))
                .catch(() => active && setTenantNames(String(form.tenants.length)));
        }
        return () => { active = false; };
    }, []);

    const fileName = result?.fileName ?? `${form.Hostname}_seed.iso`;
    const vsa = isVsa(form);
    const users = (config.Users as unknown[]).length;
    const ntp = (config.NtpServer as string[] | undefined) ?? [];
    let network = 'DHCP';
    if (!form.UseDHCP) {
        const adapter = config.MacAddress ? `MAC ${String(config.MacAddress)}` : `${String(config.InterfaceName ?? '')}`;
        network = `${form.StaticIP} (${adapter})`;
    }
    const temp = [config.VeeamAdminIsTempPassword ? 'admin' : '', form.VeeamSoIsEnabled && config.VeeamSoIsTempPassword ? 'SO' : ''].filter(Boolean).join(' ');
    const rows: Array<[string, string]> = [
        [lang.SUMMARY_APPLIANCE, form.ApplianceType],
        [lang.TENANTS, tenantNames],
        [lang.INSTALL_MODE, form.InstallMode],
        [lang.HOSTNAME_FIELD, form.Hostname || '—'],
        [lang.NETWORK, network],
        [lang.SUMMARY_TIMEZONE, timezoneOf(form) || '—'],
        [lang.SUMMARY_MFA_ADMIN, config.VeeamAdminIsMfaEnabled ? lang.ENABLED : lang.DISABLED],
        [lang.SUMMARY_SO, form.VeeamSoIsEnabled ? '✓' + (config.VeeamSoIsMfaEnabled ? ' + MFA' : '') : lang.DISABLED],
        [lang.SUMMARY_NTP, (ntp.slice(0, 2).join(', ') || '—') + (ntp.length && config.NtpStrict ? ' (strict)' : '')],
        [lang.DOMAIN_JOIN, (vsa && String(config.DomainAddress ?? '')) || '—'],
        [lang.SUMMARY_USERS, String(users)],
        [lang.KEEP_SECRETS_SHORT, form.keepSecrets ? '✓' : lang.NO],
        [lang.APPLIANCE_MANAGEMENT, form.hostManagement ? `✓ ${HOST_USER}` : lang.NO],
        ...(VSPC_ATTACH && vsa ? [[lang.VSPC_ACCOUNT_SHORT, form.vspcServiceAccount ? `✓ ${VSPC_SERVICE_USER}` : lang.NO] as [string, string]] : []),
    ];
    if (temp) {
        rows.push([lang.TEMP_PASSWORD, temp]);
    }
    if (vsa && config.LicenseVBRTune) {
        rows.push([lang.SUMMARY_LICENSE, `✓ ${form.LicenseFile}`]);
    }
    if (vsa && config.HighAvailabilityEnabled) {
        rows.push([lang.SUMMARY_HA, '✓']);
    }

    return (
        <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.m}>
            <Note status={STATUSES.warning}>{lang.CLEAR_TEXT_WARNING}</Note>

            <div style={{ ...box, background: SUBTLE }}>
                <table style={{ borderCollapse: 'collapse' }}>
                    <tbody>
                        {rows.map(([label, value]) => (
                            <tr key={label}>
                                <td style={{ ...cell, color: MUTED }}>{label}</td>
                                <td style={{ ...cell, ...mono }}>{value}</td>
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>

            {!result && <Text>{lang.CHECKING}</Text>}
            {result && !result.valid && (
                <Note status={STATUSES.error}>{`${lang.CONFIG_INVALID}: ${result.error}`}</Note>
            )}
            {result?.valid && (
                <>
                    <Note status={STATUSES.success}>{lang.CONFIG_VALID}</Note>
                    <Text>{`${lang.ISO_FILE_NAME}: ${result.fileName}`}</Text>
                </>
            )}
            {result && result.warnings.length > 0 && (
                <StackView direction={column} align={STACK_ALIGN.fill} gap={STACK_GAP.xs}>
                    <Text weight={TEXT_WEIGHT.semiBold}>{lang.WARNINGS}</Text>
                    {result.warnings.map(w => <Note key={w} status={STATUSES.warning}>{w}</Note>)}
                </StackView>
            )}

            <Note status={STATUSES.warning}>{lang.SECRETS_WARNING}</Note>
            <LinkButton onClick={() => saveTextFile(fileName.replace(/\.iso$/i, '') + '_secrets.txt', secretsSheet(form, fileName))}>
                {lang.DOWNLOAD_SECRETS}
            </LinkButton>
        </StackView>
    );
};

// --- Wizard -----------------------------------------------------------------------

export const SeedWizard: React.FC<SeedWizardProps> = ({ form, note, onBuilt, deactivate }) => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService, notificationService } = useGlobalServices();
    const transport = transportService as any;

    const steps: DialogWizardStep<SeedForm>[] = [
        {
            id: 'appliance',
            tabName: lang.STEP_APPLIANCE,
            title: lang.STEP_APPLIANCE_TITLE,
            description: lang.STEP_APPLIANCE_DESCRIPTION,
            render: ({ data }) => <><StepTop /><ApplianceStep form={data} note={note} /></>,
        },
        {
            id: 'tenants',
            tabName: lang.STEP_TENANTS,
            title: lang.TENANTS_TITLE,
            description: lang.TENANTS_HINT,
            render: ({ data }) => <><StepTop /><TenantStep form={data} /></>,
        },
        {
            id: 'system',
            tabName: lang.STEP_SYSTEM,
            title: lang.STEP_SYSTEM_TITLE,
            description: lang.STEP_SYSTEM_DESCRIPTION,
            validate: checked(checkSystem),
            render: ({ data }) => <><StepTop /><SystemStep form={data} /></>,
        },
        {
            id: 'network',
            tabName: lang.STEP_NETWORK,
            title: lang.STEP_NETWORK_TITLE,
            description: lang.STEP_NETWORK_DESCRIPTION,
            // As autodeploy-web, a static address matched by MAC gets a generated MAC when none is typed.
            validate: checked(checkNetwork, (f) => {
                if (!f.UseDHCP && f.StaticAdapter === 'mac' && !f.MacAddress.trim()) {
                    f.MacAddress = genMac();
                }
            }),
            render: ({ data }) => <><StepTop /><NetworkStep form={data} /></>,
        },
        {
            id: 'accounts',
            tabName: lang.STEP_ACCOUNTS,
            title: lang.STEP_ACCOUNTS_TITLE,
            description: lang.STEP_ACCOUNTS_DESCRIPTION,
            validate: checked(checkAccounts),
            render: ({ data }) => <><StepTop /><AccountsStep form={data} /></>,
        },
        {
            id: 'options',
            tabName: lang.STEP_OPTIONS,
            title: lang.STEP_OPTIONS_TITLE,
            description: lang.STEP_OPTIONS_DESCRIPTION,
            validate: validateOptions,
            render: ({ data }) => <><StepTop /><OptionsStep form={data} /></>,
        },
        {
            id: 'deployment',
            tabName: lang.KEEP_SECRETS_TITLE,
            title: lang.STEP_DEPLOYMENT_TITLE,
            description: lang.STEP_DEPLOYMENT_DESCRIPTION,
            render: ({ data }) => <><StepTop /><DeploymentStep form={data} /></>,
        },
        {
            id: 'review',
            tabName: lang.STEP_REVIEW,
            title: lang.STEP_REVIEW_TITLE,
            description: lang.STEP_REVIEW_DESCRIPTION,
            render: ({ data }) => <><StepTop /><ReviewStep form={data} /></>,
        },
    ];

    return (
        <DialogWizard<SeedForm>
            isEdit={false}
            title={lang.WIZARD_TITLE}
            data={form}
            steps={steps}
            size={{ width: DIALOG_SIZE.xl, height: DIALOG_SIZE.xl }}
            doneActionText={lang.BUILD}
            closeMessageText={lang.CLOSE_WIZARD_TEXT}
            closeMessageOkButtonText={lang.YES}
            closeMessageCancelButtonText={lang.NO}
            deactivate={deactivate}
            onFinish={({ data }) => seedApi.create(transport, toConfig(data), data.tenants, data.keepSecrets)
                .then((build) => {
                    onBuilt(build);
                    notificationService.success(lang.SUCCESS, format(lang.BUILD_DONE, build.fileName));
                })}
        />
    );
};
