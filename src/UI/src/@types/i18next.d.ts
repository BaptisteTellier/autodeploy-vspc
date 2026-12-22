/**
 * Copyright © Veeam Software Group GmbH.
 */

import Resources from './resources';
import { defaultNS } from '../configs/languages/i18n';

declare module 'i18next' {
    interface CustomTypeOptions {
        defaultNS: typeof defaultNS;
        resources: typeof Resources;
        enableSelector: true;
    }
}
