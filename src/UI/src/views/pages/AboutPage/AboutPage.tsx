/**
 * About the plugin: its version, the search for a newer one (on a click only), and its links. In the plugin's own
 * menu, not in the portal's.
 */

import React, { useEffect, useState } from 'react';
import { BUTTON_VIEW, Button, LINK_TARGET, Link, NOTEBAR_STATUS, TEXT_VIEW, Text } from '@veeam/components';
import { Heading, NoteBarSh, useGlobalLang, useGlobalServices } from '@veeam-vspc/shared/components';

import type { TemplateLang } from '#/configs/languages';

import { REPOSITORY, aboutApi, releaseUrl } from '#/core/about-api';
import { format } from '#/core/api';
import { errorMessage } from '#/core/deploy-api';

import type { UpdateCheck } from '#/core/about-api';

const column: React.CSSProperties = { display: 'grid', gap: 12, justifyItems: 'start', maxWidth: 720 };

const Out: React.FC<{ href: string; children: string; }> = ({ href, children }) => (
    <Link href={href} target={LINK_TARGET.blank} rel='noopener noreferrer'>{children}</Link>
);

export const AboutPage: React.FC = () => {
    const lang = useGlobalLang<TemplateLang>();
    const { transportService } = useGlobalServices();
    const transport = transportService as any;
    const [version, setVersion] = useState('');
    const [checking, setChecking] = useState(false);
    const [result, setResult] = useState<UpdateCheck | null>(null);
    const [error, setError] = useState('');

    useEffect(() => {
        aboutApi.get(transport).then(about => setVersion(about.version)).catch(e => setError(errorMessage(e, lang.ERROR)));
    }, []);

    const check = () => {
        setChecking(true);
        setResult(null);
        setError('');
        aboutApi.check(transport)
            .then(setResult)
            .catch(e => setError(errorMessage(e, lang.ERROR)))
            .finally(() => setChecking(false));
    };

    return (
        <div style={{ display: 'grid', gap: 32 }}>
            <section style={column}>
                <Heading level={2}>{lang.ABOUT_NAME}</Heading>
                <Text>{lang.ABOUT_TEXT}</Text>
                {version && <Text>{format(lang.ABOUT_VERSION, version)}</Text>}
                <Button view={BUTTON_VIEW.secondary} disabled={checking} onClick={check}>{checking ? lang.ABOUT_CHECKING : lang.ABOUT_CHECK}</Button>
                <Text view={TEXT_VIEW.secondary}>{lang.ABOUT_CHECK_HINT}</Text>
                <div aria-live='polite' style={column}>
                    {result && !result.newer && <NoteBarSh status={NOTEBAR_STATUS.success}>{format(lang.ABOUT_UP_TO_DATE, result.latest)}</NoteBarSh>}
                    {result?.newer && (
                        <>
                            <NoteBarSh status={NOTEBAR_STATUS.info}>{format(lang.ABOUT_NEWER, result.latest)}</NoteBarSh>
                            <Out href={releaseUrl(result.latest)}>{format(lang.ABOUT_DOWNLOAD, result.latest)}</Out>
                        </>
                    )}
                    {error && <NoteBarSh status={NOTEBAR_STATUS.warning}>{error}</NoteBarSh>}
                </div>
            </section>
            <section style={column}>
                <Heading level={2}>{lang.ABOUT_LINKS}</Heading>
                <Out href={REPOSITORY}>{lang.ABOUT_GITHUB}</Out>
                <Out href={`${REPOSITORY}/releases`}>{lang.ABOUT_RELEASES}</Out>
                <Out href={`${REPOSITORY}/blob/main/docs/INSTALL.md`}>{lang.ABOUT_GUIDE}</Out>
                <Out href={`${REPOSITORY}/issues`}>{lang.ABOUT_ISSUES}</Out>
                <Text view={TEXT_VIEW.secondary}>{lang.ABOUT_LICENCE}</Text>
            </section>
        </div>
    );
};
