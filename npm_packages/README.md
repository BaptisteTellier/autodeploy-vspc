# npm_packages: the UI kit

The tarballs of the VSPC 9.4 UI kit. `ui/package.json` installs them through `file:` dependencies, and
everything else comes from the public npm registry. Both ways use them: the UI is shared.

If this folder holds only this file, you have a bare Git clone, and the tarballs are missing. Start from the
release archive, `Veeam.VSPC.Plugin.Template-<version>.zip`: it holds this repository with the tarballs.

The kit is licensed under the terms in [LICENSE.txt](../LICENSE.txt). What each package is, the versions
and the checksums: [docs/packages.md](../docs/packages.md#npm_packages-the-ui-kit).
