/**
 * Copyright © Veeam Software Group GmbH.
 */

// NOTICE: This file contains code generated or modified with AI assistance.

import type { AssertLangTexts, BaseLang } from '@veeam-vspc/shared/vspc/interfaces';

import type enLocale from '../locales/en/other.json';

// AssertLangTexts fails the build when the locale lacks a key that the shared components read. Without
// it the intersection below supplies the key to the type checker, and the grid shows `undefined` at run time.
export type TemplateLang = AssertLangTexts<typeof enLocale> & BaseLang;
