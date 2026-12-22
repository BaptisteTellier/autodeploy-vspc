/**
 * Copyright © Veeam Software Group GmbH.
 */

import '@testing-library/react';
import '@testing-library/jest-dom';

global.CSS = {
    supports: () => false,
};

// jsdom has no layout engine, and the toolbars and charts of the kit observe sizes. A page test needs the
// observers to exist; it does not need them to fire, because jsdom has nothing to measure.
class NoopObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
    takeRecords() {
        return [];
    }
}

global.ResizeObserver ??= NoopObserver;
global.IntersectionObserver ??= NoopObserver;
window.matchMedia ??= query => ({
    matches: false,
    media: query,
    onchange: null,
    addEventListener() {},
    removeEventListener() {},
    addListener() {},
    removeListener() {},
    dispatchEvent: () => false,
});
Element.prototype.scrollIntoView ??= () => {};
