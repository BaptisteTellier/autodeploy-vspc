# Working on autodeploy-vspc (for AI agents and developers)

A Veeam Service Provider Console (VSPC) plugin with three features: a seed ISO builder for the Veeam Software Appliance, deployments run by the autodeploy-web engine, and the management of the appliances. **Read [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) before changing code.** It covers the design, how VSPC hosts the plugin, the data flows, the security model, the known SDK pitfalls and a checklist for new features.

The plugin is built on Veeam's official plugin template for VSPC 9.4 (`Veeam.VSPC.Plugin.Template-9.4.0.37477`). Its documentation and skills are not in this repository: get the template from Veeam before touching the hosting, the manifest or the UI kit.

## Rules

- **Secrets.** Never log a password, MFA key, token, licence or seed ISO. Never write them unencrypted to disk: seal them with `StoreKey` (see `BuildStore`, `DeploymentSecrets`). Never commit `sign.p12`, `sign.p12.password`, `*.pfx` or VSPC log bundles (`/debug log/`).
- **Access.** Every UI route goes in a group made with `MapPluginApi` (Portal Administrators only). The build writes the REST specification from the routes: nothing to declare by hand.
- **Audit.** An action that changes or reveals something calls `http.AuditAsync(...)`, without any secret.
- **Never set `VspcPlugin:TrustUnsignedCallers`** outside the tests: any local process could then act as any user.
- **SDK packages.** Do not edit `redist/` or `npm_packages/` by hand: they come from the template, with their checksums. Do not invent an SDK type, a manifest field or a UI kit component: check that it exists.
- **Seed parity.** `src/Seed` is a port of `autodeploy.ps1` seed mode. Change the script first, then the port, then regenerate the golden files (`tools/regen-golden.ps1`).
- **UI parity.** The wizards follow autodeploy-web's wizard (`engine/autodeploy-web/internal/server/views`).
- **UI text** goes in `src/UI/src/configs/languages/locales/en/other.json`.
- **`DialogWizard` keeps its first props.** Load the data before mounting it.
- **Engine.** Change autodeploy-web in its own repository; here, only move the submodule pointer.
- **Dependabot.** Do not merge Dependabot PRs unless the maintainer asks.

## Commands

```powershell
dotnet test tests/AutodeployVspc.Tests -p:SkipPluginUiBuild=true   # .NET SDK 10
cd src/UI; npm ci; npm run check-types; npm test                   # Node 24
& .\build.bat                                                      # signed package in build\ (needs sign.p12)
```

## Git

- Two repositories: `autodeploy-vspc-workspace` (private: Veeam's packages, full CI, the work happens there) and `autodeploy-vspc` (public). `tools/export-public.ps1` copies a commit of the first into a clone of the second. Never put Veeam's packages in the public one, not even in its history.
- Work on a branch and open a pull request on `main`; never push to `main`.
- For each release, raise `PluginVersion` in `src/Service/AutodeployVspc.Service.csproj` (VSPC refuses to go back) and `version` in `src/UI/package.json`, and update the package file name in `README.md` and `docs/INSTALL.md`.
- End commit messages with a `Co-Authored-By:` line for the agent that wrote them.

## Verifying on VSPC

- Build the signed package; a person uploads it in *Configuration → Catalog* (it is over 10 MB, and the VSPC uses a self-signed certificate and a person's sign-in).
- Service logs: `%ProgramData%\Veeam\Veeam Availability Console\Plugins\Autodeploy for VSPC\logs`.
