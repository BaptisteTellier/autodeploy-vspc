# Autodeploy for VSPC: design and architecture

This document explains how the plugin is built, how it works inside Veeam Service Provider Console (VSPC), and what was learned while building it. It is written so that a developer or an AI agent can pick up the project and add a feature without rediscovering any of it.

Read [AGENTS.md](../AGENTS.md) first for the working rules (build, tests, branches, secrets). The user documentation is in [README.md](../README.md) and the installation procedure in [INSTALL.md](INSTALL.md). The SDK is documented in Veeam's plugin template for VSPC 9.4 (`Veeam.VSPC.Plugin.Template-9.4.0.37477`, folder `docs/`), which is not in this repository.

## 1. What the plugin does

The plugin adds three pages to the VSPC portal. Only Portal Administrators can use them.

| Page | What it does |
|---|---|
| **Seed ISO builds** | A guided form builds a cloud-init *seed ISO* (also called a configuration disk) for the Veeam Software Appliance (VSA) or the Veeam Infrastructure Appliance (VIA). Builds are kept in an encrypted history. Each build can be downloaded, duplicated, deleted and assigned to one or more VSPC tenants. |
| **Deployments** | Deploys a whole Veeam infrastructure for a tenant: virtual machines on Proxmox, Hyper-V, vSphere, VMware Workstation, Nutanix or XCP-ng, each booted with one of the seed builds. It can also *wire* the nodes together (add the VIAs to the VSA), or add a node to an existing backup server. |
| **Appliance Management** | Follows the appliances and changes their settings through the Host Management API. |

The seed logic is a C# port of the seed mode of [`autodeploy.ps1`](https://github.com/BaptisteTellier/autodeploy). The deployments are run by [autodeploy-web](https://github.com/BaptisteTellier/autodeploy-web), a Go program included as a git submodule and started by the plugin as a child process.

Since version 3.0.0 the plugin is built on that template: the SDK (`redist/`) does the hosting, the authentication, the audit and the packaging, and `src/UI` is the template's UI shell with our pages. It needs VSPC 9.4.

## 2. Repository layout

| Path | Contents |
|---|---|
| `src/Seed/` | Class library: the seed ISO builder (config loading, validation, file generation, ISO writer). No ASP.NET, no I/O besides memory. |
| `src/Service/` | ASP.NET Core service that VSPC starts: plugin registration, REST API for the UI, build store, deployment engine host, deployments. |
| `src/Service/Scripts/attach-vspc.ps1` | PowerShell script run on the VSPC server to attach a deployed VSA to VSPC. |
| `src/Service/Appliances/` | Appliance Management: the appliances, their keys, the Host Management API. |
| `src/Service/Vspc/` | Backup servers reached through VSPC (REST API Proxying). |
| `src/Service/Hosting/` | Hooks into the SDK: import of the 2.x data, purge, status of the plugin's card. |
| `src/UI/` | React 19 + TypeScript UI, built with Vite on the Veeam packages (`@veeam-vspc/shared`, `@veeam/components`). `layout-config/` holds the portal menu entries and the icon. |
| `redist/`, `npm_packages/` | The Veeam SDK packages (NuGet and npm) from the 9.4 template, with checksums. `tools/get-veeam-packages.ps1` copies them from the template. Never edited by hand. `nuget.config` maps `Veeam.*` to `redist/`. |
| `engine/autodeploy-web/` | Git submodule (branch `master`), the deployment engine. Built by `build.bat` into `engine/bin/`, then packed in `content/any/any/service/engine/`. |
| `tests/AutodeployVspc.Tests/` | xUnit tests: seed unit tests, golden tests, ISO tests, service API tests, deployment tests, security tests, TLS tests. |
| `tests/golden/` | Golden files produced by the real `autodeploy.ps1` (`valid`, `invalid`, `expected`, `expected-errors`, `AUTODEPLOY_REF`). `tools/regen-golden.ps1` produces them again. |
| `src/Service/AutodeployVspc.Service.csproj` | Plugin identity (id, name, port, package id) and **the version** (`PluginVersion`). |
| `build.bat` / `build.sh` | Full build and signing of the package. |
| `create_sign_certificate.ps1` | Creates a lab signing certificate (`sign.p12`, `sign.p12.password`, both gitignored). |
| `.github/workflows/` | `ci.yml` (tests, UI type check and build, unsigned package) and `security.yml` (NuGet and Go vulnerabilities, npm audit, SBOM, gitleaks). |

## 3. How VSPC hosts a plugin (SDK facts)

These facts come from the 9.4 template and from testing on VSPC 9.4.0.37477.

- **Package.** A plugin is a signed NuGet package (`.nupkg`). VSPC refuses unsigned packages. The administrator uploads it in *Configuration → Catalog*. `dotnet build -t:VspcPack` (SDK) builds it from the csproj.
- **Manifest.** The SDK writes `plugin.manifest.xml` from the csproj properties: plugin id (`28023b32-d86c-4d8a-87bf-674070b7fa30`), executable, HTTPS port (`33271`), service routes. The id, name, port and package id never change: VSPC upgrades in place on them.
- **Out-of-process service.** VSPC starts the executable and gives it certificates, the registry address and its folders by environment variables. `AddVspcPlugin()` reads them, serves the port with **mutual TLS** and registers.
- **Requests from the UI.** The browser calls VSPC, and VSPC forwards the request to the service with its certificate, adding the signed-in user's UID in `X-User-Uid`. Only the routes of `api.json` are forwarded. The build writes that file from the mapped routes. Every UI call is a `POST`.
- **30 seconds.** VSPC answers 502 to the browser when the service takes longer than 30 s.
- **VSPC services.** Users, organizations and audit go through the SDK (gRPC). The plugin has a REST API key (`PluginApiKeyMethod` `autoGenerated`) for one thing: listing the backup servers and calling them through *REST API Proxying*. The key has the rights of the user who installs the plugin, who must be a Portal Administrator.
- **UI placement.** Each file in `src/UI/layout-config` puts one entry in the portal menu, for the `PortalAdministrator` role only: *Home → Autodeploy → Seed ISO Builds* and *Deployments*. The `title` of a file labels all its entries, hence one file per page. Each `pagePath` must be a route of `all-routes.tsx` (`shell.test.ts` checks it). VSPC asks the running service for these files once, then keeps them in memory by the hash of the package: a reload, or disabling and enabling the plugin, does not read them again (checked on 9.4.0.37477), so they cannot follow a setting. `src/UI/ui-script/portal-menu.js`, which VSPC loads in the portal's page, hides the entries instead. It finds the *Autodeploy* group by its title and reads the choice in `localStorage`, which the plugin's pages write; a browser without it opens a page of the plugin in a hidden frame once. If the kit's menu markup changes, the entries simply show again.
- **Data folder.** `VSPC_PLUGIN_DATA_ROOT`, by default `%ProgramData%\Veeam\Veeam Availability Console\Plugins\<plugin name>`. A purge empties its `data` subfolder and nothing else.

### Pitfalls

| Fact | What the code does about it |
|---|---|
| The SDK writes `plugin.manifest.xml` only when the file is missing, so a changed property never reaches the package. | The `FreshManifest` target of the csproj deletes it before each build. |
| The SDK brings native files for every system (45 MB package). | The `WindowsRuntimesOnly` target keeps the Windows x64 ones (28 MB). |
| The SDK's own policy also admits Portal Operators and resellers. | `PortalAdministrators.PolicyName` narrows it. |
| In the kit's form grid (`FormLayout inlineLabel`), a checkbox without a label squeezes the inputs. | The `Check` wrapper puts it in a `div`, which spans both columns. |
| A `StackView` wraps each child in its own box, as narrow as its text. | `align={STACK_ALIGN.fill}` on the stack; `alignSelf` on the child does nothing. |
| Controls bound to a form by `name` end in `Sh` (`TextInputSh`); standalone ones do not and come from `@veeam/components`. | See `SeedWizard` and `DeployWizard`. |
| The template's `mock_vspc.py` reports 4 failures on this package. | Expected: NET-3 ×2 (it sends a GET, our routes are `POST`; `HostTests` covers the check) and EP-9 ×2 (a known limit of the SDK). It also warns that the package is Windows-only (on purpose) and that the data folder is not empty after a purge (the engine starts again and recreates its files). |

## 4. Service architecture (`src/Service`)

`Program.cs` wires everything together.

### Request pipeline

1. **The SDK** (`AddVspcPlugin` / `UseVspcPlugin`): mutual TLS, service routes for VSPC (`/api/v1/service/health`, `ready`, `logs`, `localdata`), package files under `/content`. The plugin is *ready* once the 2.x data is imported.
2. **Authentication**: the SDK believes `X-User-Uid` only on a connection opened with VSPC's certificate, then reads the user's role from VSPC.
3. **Plugin API**: `SeedApi.Map` (`/api/v1/seed/*`, `/api/v1/builds/*`, `/api/v1/tenants/list`) and `DeployApi.Map` (`/api/v1/deploy/*`). Both use **`MapPluginApi`**: Portal Administrators only, and 503 while the 2.x data is being imported. Answers use `Api/Envelope.cs`.
4. **Audit**: `http.AuditAsync(...)` writes the user's action to VSPC's audit log, under the tenant when there is one.

### Data of version 2.x

Up to 2.0.4 the data was in `%ProgramData%\AutodeployVspc`. `LegacyDataImporter` copies it once (key, builds, deployments, engine data, but not what a run left in clear), then writes the marker `import-2.x.done` next to `data`. When there is nothing to import, the first start writes the marker too: any user of the server can create a folder in `%ProgramData%`, so a folder that appears later is ignored, like one that another user owns. The old folder is only read, never deleted, not even by a purge.

### Data folder

Everything lives under `data` in the plugin's data root (`PluginPaths`). Before the first secret is read or written, `FolderAccess.Restrict` limits the folder to SYSTEM, Administrators and the service account, removes inheritance, takes ownership and refuses junctions. If that fails, `StorageGuard.EnsureSecured` throws: the build store and the engine refuse to work rather than write secrets to an open folder.

| Path | Contents |
|---|---|
| `store.key` | AES-256 key, protected with DPAPI (LocalMachine). Useless on another machine. |
| `builds/<id>/meta.json` | `BuildInfo`: what the history shows. No secret. |
| `builds/<id>/config.json` | The configuration without its secrets (for *duplicate*). |
| `builds/<id>/seed.iso.enc` | The ISO, sealed with AES-256-GCM, the build id as associated data. |
| `builds/<id>/secrets.enc` | Only when the admin chose *keep secrets*: the full configuration, sealed with `<id>|config` as associated data. |
| `engine/` | The engine's `DATA_DIR`: its sealed connections, its run history, and `output/<build id>/` while a run uses a build. |
| `appliances/<id>.json`, `<id>.key.enc` | Appliances added by hand (no secret) and pasted Host Management keys (sealed). |
| `connection-isos.json`, `settings.json` | Where each connection keeps its ISOs; what the plugin shows. |
| `deployments/<id>.json` | `DeploymentRecord`: the plugin's record of a deployment. No secret. |
| `deployments/<id>.secrets.enc` | Passwords typed for that deployment, sealed with the store key. Deleted `Deployments:SecretsDays` (7) days after the run ends. |

Logs are in `logs`, next to `data` (written and rotated by the SDK).

`BuildRetentionService` keeps at most `Storage:MaxBuilds` (50) builds, none older than `Storage:MaxAgeDays` (30).

### Seed ISO flow

```
UI SeedWizard ──POST /seed/validate──▶ SeedApi ──▶ SeedBuilder (src/Seed)
              ──POST /builds/create──▶ SeedApi ──▶ SeedBuilder ──▶ BuildStore.Save (sealed)
              ──POST /builds/download─▶ SeedApi ──▶ BuildStore.OpenIso (hash checked) ──▶ ISO bytes
```

`src/Seed` reproduces `Invoke-SeedISO` of `autodeploy.ps1` (`SeedBuilder.AutodeployVersion` names the version):

- `SeedConfig` loads the JSON like the script does (case-insensitive keys, PowerShell coercions in `PsCompat`, defaults, safety checks).
- `SeedValidator` ports `Test-SeedInput`. Checks run in the script's order, and stop at the first error with the script's message. Messages name the key, never the value.
- `SeedFileSetBuilder` produces the files: the Veeam Host Management answer file, the cloud-init `user-data` and `meta-data`. Passwords are hashed with `Sha512Crypt` (`$6$`).
- `CidataIsoWriter` writes the ISO 9660 image (Joliet + Rock Ridge, volume id `cidata`) **in memory**: no temporary file ever holds the secrets.
- `SeedSecretFields` lists the secret fields (same list as autodeploy-web), to strip them from `config.json`.
- `SeedSecrets` generates fresh passwords, MFA keys and the recovery token for a new form.

The golden tests compare the port's output with files produced by the real script. **When `autodeploy.ps1` changes, update the port and run `tools/regen-golden.ps1`.**

### Deployment flow

```
UI DeployWizard ─POST /deploy/start─▶ DeployApi ─▶ DeploymentService.StartAsync
   1. checks fields (DeployFields allow-list), nodes (1–16, install-mode builds, one build per node)
   2. CheckAttach when the VSPC attachment is asked
   3. EngineOutputs.Materialize: writes each build to engine/output/<id>/ (job-config.json + <host>_seed.iso)
   4. POST /deploy to the engine (form fields node_i_output, node_i_role, …) ─▶ 303 /deploy/<id>
   5. saves DeploymentRecord + sealed DeploymentSecrets
DeploymentMonitor (every few seconds)
   - syncs state from the engine (/deploy/<id>/view.json)
   - when a run ends: removes the builds from engine/output (after a grace period)
   - when a run succeeded and the attachment was asked: runs VspcAttach
   - deletes kept deployment secrets after Deployments:SecretsDays
```

- **`EngineHost`** starts `service/engine/autodeploy-web.exe` on `127.0.0.1` and a free port, with its own data folder, an admin password drawn at each start and kept in memory only, inside a Windows job object (so it dies with the service). It restarts the engine when it stops. VSPC never forwards to the engine's port. A purge pauses it (`LocalDataOwner`).
- **`EngineClient`** signs in to the engine (`/login`), keeps the session cookie, signs in again when refused, and waits for `/healthz`. Routes used: `/connections…`, `/deploy`, `/deploy/hypervisor/discover`, `/deploy/hypervisor/isos`, `/deploy/test-connection`, `/deploy/{id}/view.json`, `/deploy/{id}/{action}`, `/deploy?copy=`.
- **`DeployApi`** is a thin layer over the engine for connections and hypervisor discovery, and over `DeploymentService` for deployments.
- **Records**: the engine keeps the run (log, VM ids, retry). The plugin adds the tenant, the VSPC user, the builds used and the attachment, and keeps the last known state so the history stays readable after the engine prunes old runs.
- The build's configuration is in clear text in `engine/output/<id>/` **only while the run needs it** (readiness check and wiring read it). This is the one accepted exception to "secrets never unencrypted on disk", and that folder is under the restricted ACL.

### Adding a node to an existing backup server

The topologies *Add a proxy* and *Add a hardened repository* (`kind` `proxy` / `hr`) need a target, reached in one of three ways:

| Way | Form field | What the engine gets |
|---|---|---|
| Direct | `target_address`, … | the same fields |
| A VSA deployed from the plugin | `target_deployment` | its address, and the `veeamadmin` password from the kept secrets |
| Through VSPC (*REST API Proxying*) | `target_vspc_agent` | the address of `VbrRelay`, on 127.0.0.1 |

**REST API Proxying.** VSPC forwards `{REST address}/proxy/{management agent}/vbr/{path}` to the backup server, and its management agent adds the credentials (template, `docs/platform/veeam-products-proxy.md`). The engine only speaks to a VBR over HTTPS with a user and a password, so `VbrRelay` plays that VBR: it listens on a loopback port drawn at start, gives a token for a password that is an HMAC of the agent's UID under a key that never leaves the process, forwards `/api/v1/*` and nothing else, and answers the sign-out itself.

In that mode the VSPC server does not reach the network of the nodes. The engine gets `target_indirect` and asks the backup server whether a node answers (`connectionCertificate`), instead of probing it ([autodeploy-web#4](https://github.com/BaptisteTellier/autodeploy-web/pull/4)).

### Appliance Management

`Appliances/` talks to the Host Management API of the appliances (13.2 and later, port 10443; `HostClient`). An appliance is a deployed node (from the deployment records) or one added by hand (`appliances/<id>.json`). Its key comes from the build's kept secrets (the account `autodeploy-api`, same name as in autodeploy-web so that the engine finds the key too) or was pasted (`appliances/<id>.key.enc`, sealed). The key never goes to the browser. Each part of an appliance is read on its own, so a missing scope hides only that part. Reboot, shutdown and the password age want the name of the appliance typed. Every action is audited.

The engine applies the time zone and the password age after boot (`hmc_timezone`, `hmc_max_age`), on the nodes whose build has the account.

### VSPC attachment

**Set aside since 3.2.1**: the UI does not show it (`src/UI/src/core/features.ts`, `VSPC_ATTACH`) and `Attach:Enabled` is false. On the test VSPC, Veeam PowerShell answered "Only users with Backup Administrator role assigned can use Veeam Backup PowerShell Snap-in" to a `svc-vspc` that is a Backup Administrator without MFA, then "Client update is required but it is linked to a local server installation version", although the Cloud Connect server on the VSPC machine and the VSA have the same version according to the maintainer. The cause is not known. The code and its tests stay, for the day it works. Decision of the maintainer (December 2026): wait for the VBR REST API to add a service provider, expected in 2027, and use it instead of PowerShell. Considered and left aside: shipping the VBR console with the plugin (557 MB, tied to a version), and running the cmdlets on the VSA at first boot from the seed ISO, as the legacy mode of `autodeploy.ps1` does.

This step is optional and **experimental**. It adds VSPC as the Cloud Connect service provider of the deployed VSA and installs the VSPC management agent, so the VSA appears in VSPC under the tenant.

Conditions, checked in `DeploymentService.CheckAttach`:

- a tenant was chosen;
- *wiring* is on (the VSPC server must reach the VSA);
- the topology has a VSA;
- the VSA build has `ExternalManagersInstallationEnabled`;
- a gateway, a Cloud Connect user and a Cloud Connect password are given;
- the account used has no MFA.

**The attachment account.** Veeam PowerShell accepts only a user with the *Backup Administrator* role of the backup server and without MFA ([KB4535](https://www.veeam.com/kb4535)); `veeamadmin` has MFA by default. The seed wizard can add such a user, `svc-vspc`, to a VSA build: role *User*, `vbrRoles` *Backup Administrator*, permanent password. Ticking it forces *keep secrets* on. `BuildStore.AttachUserOf` finds that user, the deploy wizard uses it by default and warns when the build has none.

Why not a *Service Account*, which cannot sign in interactively? The [answer file](https://helpcenter.veeam.com/docs/vbr/userguide/deployment_linux_silent_deploy_answer_file.html?ver=13) gives `vbrRoles` only to a *Host Administrator* or a *User*. The role could be added afterwards through the VBR REST API; the maintainer chose an account that is complete in the ISO instead. Builds of 2.0.4 to 3.1.0 have a *Service Account* `svc-vspc`: the plugin refuses it with a message (`RoleProblem`), or uses another *Backup Administrator* of the build when there is one.

`VspcAttach` then runs `Scripts/attach-vspc.ps1` with `pwsh` (else `powershell.exe`; `Attach:PowerShell` overrides). The request, passwords included, goes **on standard input only**. The script:

1. imports `Veeam.Backup.PowerShell`;
2. runs `Connect-VBRServer -ForceAcceptTlsCertificate` to the VSA;
3. skips if a provider with the same DNS name exists;
4. runs `Add-VBRCloudProviderCredentials`;
5. runs `Add-VBRCloudProvider -InstallManagementAgent`, with `-VerifyCertificate -CertificateThumbprint` when a gateway thumbprint was given, else with `-Force` (certificate accepted without a check);
6. disconnects.

## 5. UI architecture (`src/UI`)

| Path | Role |
|---|---|
| `src/main.tsx` | Entry point (template). |
| `src/configs/core-module-config` | Module config: Portal Administrator role only, product name. |
| `src/configs/enums/route-paths.ts`, `src/configs/user-roles/routes/all-routes.tsx` | Routes: getting started (`''`), builds (`builds`, `autodeployBuilds`) and deployments (`deployments`, `autodeployDeployments`). The second of the last two is the portal menu entry. |
| `src/configs/languages/locales/en/other.json` | **All UI strings.** |
| `src/__tests__/shell.test.ts` | Menu entries match the routes; every string used exists. |
| `src/core/api.ts`, `src/core/deploy-api.ts` | API clients. Every call is a `POST` through the template's `transport`. |
| `views/pages/GettingStartedPage`, `core/settings.ts` | First page: the steps, and what the plugin shows (`settings.json` in the data folder, `SettingsApi`). Display only: a hidden feature keeps its data and its API. |
| `views/pages/ManagementPage`, `core/appliance-api.ts` | Appliance Management: tiles, and one appliance. |
| `views/pages/AboutPage`, `core/about-api.ts` | Version, search for a newer release, links. |
| `views/pages/BuildsPage` | Build history grid, actions (download, duplicate, delete, tenants). |
| `views/pages/DeploymentsPage` | Deployment list, engine status banner. |
| `views/components/SeedWizard` | Seed form. Steps: Appliance, Tenants, System, Network, Accounts (`UsersEditor`), Options, Deployment (kept secrets, attachment account), Review. Build does not download the ISO. `seed-form.ts` converts between the form and autodeploy's JSON (`fromConfig`, `toConfig`, `withFreshSecrets`, `checkUsers`). |
| `views/components/DeployWizard` | Deployment form. Steps: Topology, Hypervisor, Nodes, ISO, Wiring, Review. `deploy-form.ts` holds the form model. |
| `views/components/DeploymentDetail` | One deployment: state, nodes, log, actions, attachment. |
| `views/components/ConnectionsDialog`, `TenantPicker` | Hypervisor connections; tenant selection. |

The fields, defaults and checks must match the autodeploy-web wizard (`internal/server/views/wizard.html`, `users_editor.html`, `static/app.js` in the engine submodule): the Tenants and Deployment steps are the plugin's own.

### SDK pitfall: `DialogWizard` freezes its first props

`@veeam-vspc/shared` `DialogWizard` creates its store once (`useState(() => new WizardStateStore({...props}))`). The steps, and every closure they hold, are those of the **first render**. State loaded later never reaches them. This caused the empty tenant list fixed in 2.0.3. Rules:

- load the lists the wizard needs **before** mounting it (`DeployWizard` renders `null` until `loaded`);
- or read through mutable objects (the form object is mutated in place: `form.attach.vbrUser = …`) rather than through React state captured at the first render.

## 6. Security model

| Rule | Where |
|---|---|
| Only VSPC can speak for a user. | The SDK's mutual TLS; `HostTests` proves that a local process is refused. |
| Only Portal Administrators use the API. | `PortalAdministrators` policy on both route groups; roles in `layout-config`. |
| Seed ISOs and kept configurations are encrypted at rest. | `BuildStore` (AES-256-GCM, DPAPI-protected key). |
| No secret is written unencrypted, except the engine's run inputs while a run needs them. | `CidataIsoWriter` (memory only), `EngineOutputs` (deleted when the run ends). |
| The data folder is restricted, or nothing secret is written. | `FolderAccess`, `StorageGuard`. |
| No secret in logs or in the audit; the plugin's own logs name users by a UID hash. | `VspcUser.UidRef`; validation messages name keys, never values. |
| Passwords to PowerShell only on standard input. | `VspcAttach`. |
| The engine is reachable from local processes only, with a per-start random password. | `EngineHost`. |
| Revealing a deployment's VSA admin password is audited. | `DeploymentService` (`/deploy/reveal`). |

## 7. Configuration keys (`appsettings.json` or environment)

| Key | Default | Meaning |
|---|---|---|
| `Storage:LegacyRoot` | `%ProgramData%\AutodeployVspc` | Data of version 2.x to import. |
| `Storage:MaxBuilds` / `Storage:MaxAgeDays` | 50 / 30 | Build retention. |
| `Engine:Enabled`, `Engine:Executable`, `Engine:MaxHistory` | true / bundled exe / 500 | Deployment engine; finished runs it keeps. |
| `Deployments:MonitorSeconds`, `Deployments:OutputGraceSeconds`, `Deployments:SecretsDays` | 5 / 120 / 7 | Monitor period, grace before removing run inputs, kept secrets lifetime. |
| `Attach:PowerShell` | `pwsh`, else `powershell.exe` | PowerShell used for the attachment. |

## 8. Build, test and release

```powershell
# Tests (.NET SDK 10)
dotnet test tests/AutodeployVspc.Tests -p:SkipPluginUiBuild=true

# UI (Node 24)
cd src/UI; npm ci; npm run check-types; npm test

# Full signed package: UI, service, Go engine, pack, sign (needs Node 24, .NET SDK 10, Go 1.26.12+, sign.p12)
& .\build.bat
```

- The output is `build\Autodeploy.Vspc.SeedIso.<version>.nupkg` (about 28 MB). The warning NU3018 is expected with the lab certificate.
- **Releasing a version:**
  1. raise `PluginVersion` in `AutodeployVspc.Service.csproj` and `version` in `src/UI/package.json`;
  2. update the package file name in `README.md` and `docs/INSTALL.md`;
  3. build;
  4. in VSPC, upload the new package over the old one (a lower version is refused).
- CI builds an unsigned package. Only a locally signed package installs in VSPC.

### Testing on a real VSPC

- The VSPC uses a self-signed certificate. A person must accept the browser warning and sign in; an agent must not do either.
- Browser automation can upload files of 10 MB at most. The package is bigger, so a person uploads it.
- Service logs: `logs` in the plugin's data root, or *Download logs* in the plugin catalog. Log bundles contain customer data: keep them out of git (`/debug log/` is gitignored).

### Test infrastructure

`PluginFactory` runs the real host on the SDK's `PluginHostFixtureBase`, with fake users, tenants and audit log. By default it lets the tests send `X-User-Uid` as VSPC does; with `Unsigned = false` they are the unsigned local process they really are. `DeploymentTests` add `FakeEngine` (implements `IEngine` and `IEngineClient`) and `FakeAttach`. Use them for any new API: a feature is expected to come with a test going through the HTTP API.

## 9. Adding a feature: checklist

1. **Seed field.** Check first whether `autodeploy.ps1` supports it. If not, add it there, then port it:
   - port it to `SeedConfig` / `SeedValidator` / `SeedFileSetBuilder`;
   - update the golden files;
   - add it to `seed-form.ts` and the wizard step;
   - if it is secret, add it to `SeedSecretFields`.
2. **API route.**
   - map it in `SeedApi` or `DeployApi` (inside the `MapPluginApi` group; the build declares it to VSPC);
   - audit it if it changes or reveals something;
   - add the client call in `core/api.ts` or `core/deploy-api.ts`.
3. **UI text.** Add keys to `locales/en/other.json`; do not hard-code strings.
4. **Wizard data.** Load it before mounting the `DialogWizard`, or read it through the mutable form object.
5. **Secrets.** Never log them, never write them unencrypted, and seal them with `StoreKey`. Make sure secret fields stay out of `config.json` and `DeploymentRecord.Form`.
6. **Engine feature.** Change autodeploy-web in its own repository, merge there, then move the submodule pointer (`git -C engine/autodeploy-web checkout <commit>`; commit the new pointer).
7. Run the tests, run `npm run check-types` and `npm test`, raise the version, build, and verify on the VSPC.
8. Update `README.md` (features, security) and `docs/INSTALL.md` (troubleshooting) when users see the change.

## 10. History of notable decisions

| Version | Change |
|---|---|
| 1.x | Seed ISO builder (native C# port, encrypted history), tenant assignment, Deployments with the autodeploy-web engine, wiring as an option with a network warning, experimental VSPC attachment. |
| 2.0.1–2.0.2 | Made to run on VSPC 9.4: .NET 10 roll-forward, no single-file publish, HTTPS registry (`VspcTls`), port-based `LocalHostGuard`, namespace-agnostic nuspec reader, form layout fix. |
| 2.0.3 | Deploy wizard loads tenants, builds and connections before it mounts (`DialogWizard` pitfall). |
| 2.0.4 | Optional `svc-vspc` Service Account in VSA builds, used by default for the VSPC attachment; warning when a build has none. |
| 3.0.0 | Moved to Veeam's plugin template for VSPC 9.4: SDK hosting with mutual TLS, VSPC audit log, plugin status, generated manifest and REST specification, new UI shell (React 19, Vite, UI kit 9), data in VSPC's plugin folder with an import from 2.x. Same features. |
| 3.1.0 | Getting Started page with the display settings (features, portal menu entries). |
| 3.1.1 | `svc-vspc` is a *User* with the Backup Administrator role, created by the seed ISO: PowerShell refused the Service Account. |
| 3.2.0 | The portal menu really follows the settings (`ui-script`). Seed wizard: Tenants and Deployment steps, no automatic download. Deployment wizard: extra nodes per topology, lists filled when a connection is picked, ISO path kept with it (`connection-isos.json`), check of External managers, VM network in the summary. Network flows on Getting Started. Log times in the browser's time zone. |
| 3.2.1 | VSPC attachment and `svc-vspc` account set aside: Veeam PowerShell does not work from the VSPC server. |
| 3.3.0 | Appliance Management (Host Management API) with its account in the seed ISO and host settings after boot. Nodes added to an existing VBR directly, to a deployed VSA, or through VSPC's REST API Proxying. S3 mount server. Fix: node_exporter, syslog and S3 were never applied, the engine ignores them without `wire_advanced`. |
| 3.4.0 | Each page is chosen for the portal menu on its own. |
| 3.4.1 | Security audit: the 2.x import is offered only at the first start of an empty 3.x, from a trusted owner; the relay refuses a path that leaves the backup server; unlistable data subfolders are repaired; appliance answers are limited in size; an unconfirmed action is audited; `Attach:Enabled` closes its routes too. |
| 3.5.0 | About page, in the plugin's menu only: installed version, links, and a search for a newer release on a click (`GitHubReleases`). The service asks GitHub, because the content security policy lets the page call VSPC only; the request does not describe the installation. |
