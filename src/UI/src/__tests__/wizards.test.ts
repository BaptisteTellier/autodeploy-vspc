import fs from 'node:fs';
import path from 'node:path';

import { beforeEach, describe, expect, it } from 'vitest';

import { canAdd, checkWiring, networkOf, newDeployForm, syncSlots, toStartRequest } from '../views/components/DeployWizard/deploy-form';
import { localLogTime } from '../views/components/DeploymentDetail/log-time';
import { fromConfig, toConfig } from '../views/components/SeedWizard/seed-form';

import type { BuildInfo } from '../core/api';

const uiRoot = path.resolve(__dirname, '../..');

describe('the deployment form', () => {
    it('adds extra nodes only for the roles of the topology', () => {
        expect([canAdd('vsa', 'VIA-Proxy'), canAdd('vsa', 'VIA-HR')]).toEqual([false, false]);
        expect([canAdd('vsa+proxy', 'VIA-Proxy'), canAdd('vsa+proxy', 'VIA-HR')]).toEqual([true, false]);
        expect([canAdd('vsa+hr', 'VIA-Proxy'), canAdd('vsa+hr', 'VIA-HR')]).toEqual([false, true]);
        expect([canAdd('vsa+proxy+hr', 'VIA-Proxy'), canAdd('vsa+proxy+hr', 'VIA-HR')]).toEqual([true, true]);

        const form = newDeployForm();
        Object.assign(form, { kind: 'vsa+proxy', extraProxies: 2 });
        syncSlots(form);
        expect(form.slots.map(s => s.role)).toEqual(['VSA', 'VIA-Proxy', 'VIA-Proxy', 'VIA-Proxy']);
        form.kind = 'vsa';
        syncSlots(form);
        expect(form.slots.map(s => s.role)).toEqual(['VSA']);
    });

    it('sends syslog only when it is ticked, and then needs a server', () => {
        const form = newDeployForm();
        form.fields.wire = 'on';
        form.fields.wire_syslog_server = '10.0.0.9';
        expect(toStartRequest(form).fields).not.toHaveProperty('wire_syslog_server');
        form.syslog = true;
        expect(toStartRequest(form).fields).toMatchObject({ wire_syslog_server: '10.0.0.9', wire_syslog_port: '514', wire_syslog_protocol: 'udp' });
        delete form.fields.wire_syslog_server;
        expect(checkWiring(form, [])).toContain('syslog');
    });

    it('refuses the attachment of a build without External managers', () => {
        const form = newDeployForm();
        form.fields.wire = 'on';
        form.slots[0].buildId = 'b1';
        Object.assign(form.attach, { enabled: true, gateway: 'gw', tenantUser: 't', tenantPassword: 'p' });
        const build = { id: 'b1', fileName: 'vsa_seed.iso', keepsSecrets: true, externalManagers: false } as BuildInfo;
        expect(checkWiring(form, [build])).toContain('External managers');
        expect(checkWiring(form, [{ ...build, externalManagers: true }])).toBe('');
    });

    it('tells the engine to apply the options it would ignore', () => {
        const form = newDeployForm();
        form.fields.wire = 'on';
        expect(toStartRequest(form).fields).not.toHaveProperty('wire_advanced');
        form.fields.wire_node_exporter = 'on';
        expect(toStartRequest(form).fields.wire_advanced).toBe('on');
    });

    it('sends only the fields of the chosen way to an existing backup server', () => {
        const form = newDeployForm();
        form.kind = 'proxy';
        Object.assign(form.fields, { target_address: '10.0.0.1', target_password: 'p', target_vspc_agent: 'a1', target_deployment: 'd1', wire_s3: 'on' });
        const targets = () => Object.keys(toStartRequest(form).fields).filter(k => k.startsWith('target_') || k.startsWith('wire_s3'));
        expect(targets()).toEqual(['target_address', 'target_password']);
        form.targetMode = 'vspc';
        expect(targets()).toEqual(['target_vspc_agent']);
        form.targetMode = 'deployed';
        expect(targets()).toEqual(['target_deployment']);
        delete form.fields.target_deployment;
        expect(checkWiring(form, [])).toContain('Choose the VSA');
    });

    it('names the VM network', () => {
        expect(networkOf('hyperv', { hv_switch: 'External Switch LAN' })).toBe('External Switch LAN');
        expect(networkOf('vsphere', { vs_network: 'VM Network', vm_vlan: '20' })).toBe('VM Network (VLAN 20)');
        expect(networkOf('proxmox', {})).toBe('—');
    });
});

describe('the log of a deployment', () => {
    it('is shown in the time zone of the browser', () => {
        expect(localLogTime('03:59:10 [vsa01] ready', -480, 240)).toBe('15:59:10 [vsa01] ready');
        expect(localLogTime('23:30:00 x', 0, 60)).toBe('00:30:00 x');
        expect(localLogTime('no time here', -480, 240)).toBe('no time here');
    });
});

describe('the seed ISO form', () => {
    it('has time servers ready, and writes them only with the option', () => {
        const form = fromConfig({ ApplianceType: 'VSA' });
        expect(form.NtpServer).toBe('time.nist.gov\npool.ntp.org');
        expect(form.options.ntp).toBe(false);
        expect(toConfig(form).NtpServer ?? []).toEqual([]);
        form.options.ntp = true;
        expect(toConfig(form).NtpServer).toEqual(['time.nist.gov', 'pool.ntp.org']);
    });
});

describe('the account of Appliance Management', () => {
    it('is written with a key that stays the same, and is not shown as a user of its own', () => {
        const form = fromConfig({ ApplianceType: 'VSA', Hostname: 'vsa01' });
        expect(toConfig(form).Users).toEqual([]);
        Object.assign(form, { hostManagement: true, hostKeyDays: 400 });
        const [user] = toConfig(form).Users as any[];
        expect(user).toMatchObject({ name: 'autodeploy-api', role: 'Host Administrator', isTempPassword: false, isMfaEnabled: false });
        expect(user.apiKeys[0]).toMatchObject({ name: 'autodeploy-web', validForDays: 365 });
        expect(user.apiKeys[0].value).toMatch(/^vhmk_[A-Za-z0-9]{64,}$/);
        expect(user.apiKeys[0].scopes).not.toContain('power');
        expect((toConfig(form).Users as any[])[0].apiKeys[0].value).toBe(user.apiKeys[0].value);

        const again = fromConfig(toConfig(form));
        expect([again.hostManagement, again.users.length, again.options.users]).toEqual([true, 0, false]);
    });
});

describe('the menu of the portal', () => {
    // The markup of the kit's NavigationMenu, with another group that has an entry of the same name.
    const group = (title: string, items: string[]) => `<li data-selector-id="navigation-group"><h3>${title}</h3><ul>${items.map(i => `<li><button><span>${i}</span></button></li>`).join('')}</ul></li>`;
    const visible = () => [...document.querySelectorAll('li')].filter(li => !li.style.display && !li.parentElement?.closest('li')?.style.display)
        .map(li => li.querySelector(':scope > h3, :scope > button')?.textContent);
    const titles = ['page-config.json', 'deployments-page-config.json', 'management-page-config.json'].map(f => JSON.parse(fs.readFileSync(path.join(uiRoot, 'layout-config', f), 'utf8')).title as string);
    const run = (value: object) => {
        localStorage.setItem('autodeploy.portal-menu', JSON.stringify({ ...value, at: Date.now() }));
        // eslint-disable-next-line no-new-func
        new Function(fs.readFileSync(path.join(uiRoot, 'ui-script/portal-menu.js'), 'utf8'))();
    };

    beforeEach(() => {
        document.body.innerHTML = `<div class="vm-NavigationMenu"><ul>${group('Clients', ['Companies', 'Deployments'])}${group('Autodeploy', titles)}</ul></div>`;
    });

    it('hides the entries that the settings turn off, and only them', () => {
        run({ seedIso: true, deployments: false, management: false });
        expect(visible()).toEqual(['Clients', 'Companies', 'Deployments', 'Autodeploy', 'Seed ISO Builds']);
    });

    it('hides the group when nothing is shown, and brings it back when the settings change', () => {
        run({ seedIso: false, deployments: false, management: false });
        expect(visible()).toEqual(['Clients', 'Companies', 'Deployments']);
        localStorage.setItem('autodeploy.portal-menu', JSON.stringify({ seedIso: true, deployments: true, management: true, at: Date.now() }));
        window.dispatchEvent(new StorageEvent('storage', { key: 'autodeploy.portal-menu' }));
        expect(visible()).toEqual(['Clients', 'Companies', 'Deployments', 'Autodeploy', ...titles]);
    });
});
