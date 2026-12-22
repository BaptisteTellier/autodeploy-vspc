/*
 * Loaded by VSPC in the portal's own page (ui-script). The portal's menu comes from the layout files, which VSPC keeps
 * in memory by the hash of the package: the plugin cannot change them. This hides, in the "Autodeploy" group and
 * nowhere else, the entries that the Getting Started page turns off.
 * The choice is in localStorage: the plugin's pages write it each time they read the settings.
 */
(function () {
    'use strict';
    var KEY = 'autodeploy.portal-menu';
    var PLUGIN = '/plugins/28023b32-d86c-4d8a-87bf-674070b7fa30/';
    var REFRESH_MS = 12 * 60 * 60 * 1000;

    function read() {
        try { return JSON.parse(localStorage.getItem(KEY)) || null; } catch (e) { return null; }
    }

    function show(element, visible) {
        var display = visible ? '' : 'none';
        if (element.style.display !== display) { element.style.display = display; }
    }

    function apply() {
        var value = read();
        var entries = {
            'Seed ISO Builds': !value || value.seedIso,
            'Deployments': !value || value.deployments,
            // Written since 3.3.0: an older choice says nothing about it.
            'Appliance Management': !value || value.management !== false,
        };
        document.querySelectorAll('.vm-NavigationMenu [data-selector-id="navigation-group"]').forEach(function (group) {
            var title = group.querySelector('h3');
            if (!title || title.textContent.trim() !== 'Autodeploy') { return; }
            group.querySelectorAll('button').forEach(function (button) {
                var text = button.textContent.trim();
                if (text in entries) { show(button.closest('li') || button, entries[text]); }
            });
            show(group, Object.keys(entries).some(function (name) { return entries[name]; }));
        });
    }

    // Another browser, or a choice made elsewhere: let a page of the plugin read the settings, out of sight.
    function refresh() {
        var value = read();
        if (value && Date.now() - value.at < REFRESH_MS) { return; }
        var frame = document.createElement('iframe');
        frame.src = PLUGIN + 'autodeployBuilds';
        frame.setAttribute('aria-hidden', 'true');
        frame.style.display = 'none';
        document.body.appendChild(frame);
        setTimeout(function () { frame.remove(); }, 30000);
    }

    var pending = false;
    new MutationObserver(function () {
        if (pending) { return; }
        pending = true;
        requestAnimationFrame(function () { pending = false; apply(); });
    }).observe(document.body, { childList: true, subtree: true });
    window.addEventListener('storage', function (event) { if (event.key === KEY) { apply(); } });
    apply();
    refresh();
})();
