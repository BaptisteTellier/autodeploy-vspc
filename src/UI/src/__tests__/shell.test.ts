import fs from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { RoutePaths } from '../configs/enums/route-paths';
import locale from '../configs/languages/locales/en/other.json';

const root = path.resolve(__dirname, '../..');
const sources = (dir: string): string[] =>
    fs.readdirSync(dir, { withFileTypes: true }).flatMap(entry => {
        const file = path.join(dir, entry.name);
        return entry.isDirectory() ? sources(file) : /\.tsx?$/.test(file) && !file.includes('__tests__') ? [file] : [];
    });

describe('the shell of the plugin', () => {
    it('has a page for every menu entry of the portal, for portal administrators only', () => {
        const dir = path.join(root, 'layout-config');
        const entries = fs.readdirSync(dir).filter(name => name.endsWith('.json'))
            .flatMap(name => JSON.parse(fs.readFileSync(path.join(dir, name), 'utf8')).internals as Array<{ roles: string[]; location: { pagePath: string } }>);

        expect(entries.map(e => e.location.pagePath).sort()).toEqual([RoutePaths.InternalBuilds, RoutePaths.InternalDeployments, RoutePaths.InternalManagement].sort());
        entries.forEach(e => expect(e.roles).toEqual(['PortalAdministrator']));
    });

    it('has a text for every key the pages read', () => {
        const missing = sources(path.join(root, 'src'))
            .flatMap(file => [...fs.readFileSync(file, 'utf8').matchAll(/\blang\.([A-Z][A-Z0-9_]+)/g)].map(m => m[1]))
            .filter(key => !(key in locale));

        expect([...new Set(missing)]).toEqual([]);
    });
});
