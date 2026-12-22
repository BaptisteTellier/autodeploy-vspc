# autodeploy-vspc

> A plugin for **Veeam Service Provider Console (VSPC) 9.4** that builds, deploys and manages Veeam Software Appliances for your tenants, without leaving the console.

[![Security](https://github.com/BaptisteTellier/autodeploy-vspc/actions/workflows/security.yml/badge.svg)](https://github.com/BaptisteTellier/autodeploy-vspc/actions/workflows/security.yml)
[![VSPC](https://img.shields.io/badge/VSPC-9.4-00B336.svg)](https://www.veeam.com/)
[![Release](https://img.shields.io/github/v/release/BaptisteTellier/autodeploy-vspc)](https://github.com/BaptisteTellier/autodeploy-vspc/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Veeam](https://img.shields.io/badge/Veeam%20appliances-13.2-00B336.svg)](https://www.veeam.com/)

It brings [autodeploy](https://github.com/BaptisteTellier/autodeploy) and [autodeploy-web](https://github.com/BaptisteTellier/autodeploy-web) into the console of a Veeam Cloud & Service Provider:

| Page | What it does |
|---|---|
| **Seed ISO Builds** | Builds the cloud-init configuration disk (`<hostname>_seed.iso`) of an appliance, and keeps it encrypted in a history sorted by tenant. |
| **Deployments** | Creates the VMs of a whole Veeam infrastructure on your hypervisor (backup server, HA pair, proxies, hardened repositories), then connects them together over the Veeam REST API. |
| **Appliance Management** | Follows each appliance (version, CPU, memory, disk, services, events) and changes its time, password lifetime and power state. |

> [!WARNING]
> **This is an administration tool that handles credentials.** It holds the secrets of backup infrastructures and signs in to hypervisors. Only VSPC **Portal Administrators** can use it. Read [Security](#security) before you install it.

> [!NOTE]
> This is a community project, not a Veeam product. Veeam does not support it. Try it in a lab first.

## Contents

- [Requirements](#requirements)
- [Install](#install)
- [Seed ISO Builds](#seed-iso-builds)
- [Deployments](#deployments)
- [Appliance Management](#appliance-management)
- [Getting Started page](#getting-started-page)
- [Network requirements](#network-requirements)
- [Architecture](#architecture)
- [Security](#security)
- [Development](#development)
- [Licence](#licence)

---

## Requirements

- **VSPC 9.4**. The plugin does not install on an older version.
- A **Portal Administrator** account.
- Veeam appliances **13.2.0.193** or later.
- About 100 MB on the VSPC server. Nothing else to install there: no PowerShell module, no WSL, no Docker.
- For deployments: a supported hypervisor, with the stock Veeam ISO already on its storage.

---

## Install

1. Download `Autodeploy.Vspc.SeedIso.<version>.nupkg` from the **[latest release](https://github.com/BaptisteTellier/autodeploy-vspc/releases/latest)**.
2. In VSPC, open **Configuration → Catalog → Upload Custom Plugin** and choose the file.
3. Follow the installation in the notification bell, then open **Autodeploy for VSPC** in the catalog.

To update, upload a newer package over the installed one: the data is kept. The checks and the troubleshooting are in **[docs/INSTALL.md](docs/INSTALL.md)**.

---

## Seed ISO Builds

An appliance boots the **stock** Veeam ISO with a small second disk attached: the *seed ISO*, a few hundred KB. It then installs and configures itself without a question. The plugin builds that disk from a guided form.

| Step | What you set |
|---|---|
| **Appliance** | Type: VSA (backup server), VIA (proxy), VIAiscsi, VIAHR (hardened repository). Install mode: erase the disks and install, or configure only. Single-disk mode for a VIA. |
| **Tenants** | The VSPC tenants the build is for (optional). |
| **System** | Hostname, time zone, domain join of a VSA (one-time password or Kerberos ticket, organizational unit). |
| **Network** | DHCP or static address, matched to the adapter by MAC address (recommended) or by interface name (experimental). Extra `/etc/hosts` entries. |
| **Accounts** | `veeamadmin` and the Security Officer `veeamso`: password, temporary password, MFA key, recovery token. *Generate* draws each of them. |
| **Options** | NTP at first boot, external managers and HA for a VSA, Veeam licence, extra users with their roles, MFA and API keys. |
| **Deployment** | Keep the secrets (encrypted) for a later deployment. Add an API account so that the plugin can manage the appliance. |
| **Review** | Summary, server-side validation, and the secrets sheet (`.txt`) to put in your password vault. |

| | |
|---|---|
| ![Appliance type](docs/images/seed-1-appliance.png) | ![Network](docs/images/seed-3-network.png) |
| ![Accounts](docs/images/seed-4-accounts.png) | ![Review](docs/images/seed-6-review.png) |

<details>
<summary>More screenshots</summary>

| | |
|---|---|
| ![Tenants](docs/images/seed-2-tenants.png) | ![Interface name](docs/images/seed-3-interface-name.png) |
| ![Security Officer](docs/images/seed-4-security-officer.png) | ![Prepare the deployment](docs/images/seed-5-deployment.png) |

</details>

**History.** Each build can be:
- **downloaded** again: it is decrypted on the fly and its SHA-256 is checked;
- **duplicated**: the form opens with the same configuration and new secrets;
- **assigned** to one or more tenants, and filtered by tenant. A tenant never gets access to a build;
- **deleted**. Builds are also removed after 30 days, or when there are more than 50 (both can be changed).

**The engine** is a native C# port of the seed mode of [`autodeploy.ps1`](https://github.com/BaptisteTellier/autodeploy) 2.12: same keys, same checks, same messages. The tests compare its files byte for byte with those of the real script.

---

## Deployments

The plugin runs the deployment from start to finish:

1. creates the VMs on the hypervisor;
2. attaches the stock Veeam ISO and the seed ISO of each node;
3. waits for the installation, then deletes the seed ISO from the hypervisor;
4. optionally **wires** the infrastructure over the Veeam REST API: proxies, repositories, licence, HA cluster, S3 repository with its mount server, syslog, node exporter;
5. optionally applies host settings after boot: time zone, maximum age of the passwords.

| Topologies | Hypervisors |
|---|---|
| VSA only | VMware vSphere / vCenter |
| VSA + proxy | Microsoft Hyper-V (WinRM) |
| VSA + hardened repository | Proxmox VE |
| VSA + proxy + hardened repository | VMware Workstation (WinRM + vmrun) |
| VSA HA (2 nodes) + hardened repository | Nutanix AHV (experimental) |
| VSA HA (2 nodes) + proxy + hardened repository | XCP-ng (experimental) |
| Add a proxy to an existing backup server | |
| Add a hardened repository to an existing backup server | |

You can add more proxies and repositories to a topology.

| | |
|---|---|
| ![Topology](docs/images/deploy-1-topology.png) | ![Hypervisor](docs/images/deploy-2-hypervisor.png) |
| ![Placement](docs/images/deploy-2-placement.png) | ![Nodes](docs/images/deploy-3-nodes.png) |
| ![Wiring](docs/images/deploy-5-wiring.png) | ![Progress](docs/images/deploy-6-progress.png) |

**Hypervisor connections** can be saved, with or without the password. The plugin then lists the networks, datastores and ISOs for you.

**While it runs**, the deployment shows each node, its address and the log. You can *Stop*, *Retry*, *Re-wire* or *Remove VMs*. When it ends, *Show the veeamadmin password* gives the password of the backup server, and VSPC's audit log records it.

### Adding a node to an existing backup server

There are three ways to reach it:

| Way | When to use it |
|---|---|
| **Direct** | The VSPC server reaches the backup server. You type its address and an account. |
| **A VSA deployed from this plugin** | You pick it in a list. The address and the kept password are filled in. |
| **Through VSPC** (*REST API Proxying*) | The VSPC server does **not** reach the tenant's network. The calls go through the VSPC management agent, and no password is needed. |

The last way needs *REST API Proxying* turned on in [*Configuration → Access Management*](https://helpcenter.veeam.com/docs/vac/provider_admin/configure_access.html), and a management agent 9.4 or later on the backup server.

<details>
<summary>More screenshots</summary>

| | |
|---|---|
| ![Installer ISO](docs/images/deploy-4-iso.png) | ![Existing backup server](docs/images/deploy-5-existing-vbr.png) |
| ![Through VSPC](docs/images/deploy-5-through-vspc.png) | |

</details>

### What it does not do yet

The plugin does not add the new backup server to VSPC: you do it yourself. An attempt with Veeam PowerShell did not work from the VSPC server, so that code is turned off until a REST API can do it.

---

## Appliance Management

One tile per appliance, read through the Host Management API of Veeam 13.2.

<p align="center"><img src="docs/images/appliance-tile.png" alt="Appliance tile" width="434"></p>

- **See**: version, CPU, memory, disk, services, recent events.
- **Set**: time zone, NTP server, maximum age of the passwords.
- **Download**: support bundle, hardware report.
- **Act**: reboot or shut down, after you type the name of the appliance.
- **Open**: the Swagger page of a VSA, and the appliance's own Host Management page.

| | |
|---|---|
| ![Time and logs](docs/images/appliance-time-logs.png) | ![Services and events](docs/images/appliance-services.png) |
| ![Power and API key](docs/images/appliance-power-key.png) | |

An appliance deployed by the plugin appears by itself when its build had *Manage the appliance from VSPC* ticked. For any other appliance, paste a Host Management API key.

---

## Getting Started page

The first page of the plugin lists the steps and the network flows to open. It also lets you choose which pages are used and, for each one, whether it has an entry in the *Home* menu of the portal. Hiding a page deletes nothing.

The **About** page, at the bottom of the plugin's own menu, shows the installed version and the links of the project. Its *Check for updates* button asks GitHub for the latest version. The plugin never asks by itself, sends nothing about your installation, and never installs anything.

---

## Network requirements

Every connection below is opened **by the VSPC server**, unless the table says otherwise. Your browser only talks to VSPC.

| For | From | To | Ports |
|---|---|---|---|
| Creating the VMs (only the line of your hypervisor) | VSPC server | vCenter | TCP 443 |
| | | Hyper-V, VMware Workstation (WinRM) | TCP 5985, or 5986 with HTTPS |
| | | Proxmox VE | TCP 8006 |
| | | Nutanix Prism | TCP 9440 |
| | | XCP-ng | TCP 443 |
| Wiring (optional) | VSPC server | Deployed appliances | TCP 9419 (REST API), 443, 10443 |
| Appliance Management | VSPC server | Each appliance | TCP 10443 |
| *Check for updates* (optional) | VSPC server | api.github.com | TCP 443 |
| Adding a node through VSPC | Management agent | VSPC server | The usual VSPC port, already open |
| | Existing backup server | New node | TCP 6160, 443, 22 |

- **Seed ISO Builds needs no network access** besides VSPC.
- **Wiring needs a route to the tenant's network.** Without it, leave the wiring unticked, or add the nodes through VSPC.
- **Prefer WinRM over HTTPS (5986)** for Hyper-V and Workstation.
- **Copy the Veeam ISO to the hypervisor beforehand.** It is 15 to 20 GB, and an upload over WinRM is very slow.
- **Listening ports on the VSPC server**: 33271 for the plugin's service, which accepts only VSPC's certificate. The engine and the relay listen on `127.0.0.1` only, on random ports. None of them needs a firewall rule.

---

## Architecture

```mermaid
flowchart LR
    B[Administrator's browser] -->|HTTPS| V[VSPC portal]
    subgraph S[VSPC server]
        V -->|"mutual TLS, port 33271"| P["Plugin service<br/>.NET 10"]
        P --> D[("Encrypted data folder")]
        P -->|"127.0.0.1"| E["Deployment engine<br/>autodeploy-web, Go"]
        E -->|"127.0.0.1"| R["Relay<br/>(in the plugin service)"]
        R -->|"plugin API key"| V
    end
    E -->|hypervisor API| H[Hypervisor]
    E -->|"9419, 443, 10443"| A[Veeam appliances]
    P -->|10443| A
    V -->|management agent| X[Existing backup server]
```

| Part | Role |
|---|---|
| **UI** (`src/UI`) | React 19 pages shown inside the VSPC portal, with Veeam's UI kit. |
| **Service** (`src/Service`) | ASP.NET Core on Veeam's plugin SDK 9.4. VSPC starts it, and forwards the calls of the UI to it. |
| **Seed library** (`src/Seed`) | Checks the configuration and writes the ISO, in memory. |
| **Engine** (`engine/autodeploy-web`) | The deployment part of autodeploy-web, a git submodule built for Windows. The service starts it as a child process; it stops with the service. |
| **Relay** (`src/Service/Vspc`) | Lets the engine reach a backup server through VSPC. |

The full design, the data flows and the reasons behind them are in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

---

## Security

### Who can use it

- **Only VSPC can talk to the service.** The port requires VSPC's client certificate, so another program on the server cannot pose as a user.
- **Only Portal Administrators.** The service reads the user's role from VSPC on every route. Every other role gets a 403, Portal Operators included.
- **VSPC's audit log** records builds, downloads, deletions, deployments, password displays and actions on appliances. It never contains a secret.

### Encryption at rest

Everything is in the plugin's data folder on the VSPC server, by default `%ProgramData%\Veeam\Veeam Availability Console\Plugins\Autodeploy for VSPC\data`.

- Secrets are sealed with **AES-256-GCM**, with a new random nonce each time. Each file is bound to its owner (build, deployment, appliance): a file copied elsewhere does not decrypt.
- The 256-bit key (`store.key`) is protected by **Windows DPAPI**, machine scope. It is useless on another server, so a copy of the folder alone reveals nothing. It also means that a backup of the folder can only be restored on the same server.
- The folder is limited to SYSTEM, Administrators and the service account. If the plugin cannot set these rights, it **refuses to store secrets**.

| Data | Where | Protection |
|---|---|---|
| Seed ISO | `builds\<id>\seed.iso.enc` | Sealed. SHA-256 checked at each read. |
| Secrets kept for a deployment (your choice) | `builds\<id>\secrets.enc` | Sealed. Deleted with the build. |
| Build configuration and details | `config.json`, `meta.json` | No secret: they are removed before writing. |
| Passwords typed for a deployment | `deployments\<id>.secrets.enc` | Sealed. Deleted 7 days after the deployment ends. |
| Host Management keys you paste | `appliances\<id>.key.enc` | Sealed. Never sent back to the browser. |
| Saved hypervisor passwords (your choice) | `engine\connections` | Sealed by the engine with its own key, bound to the host and the user. |
| Run files of the engine | `engine\output\<id>` | **Clear text while a deployment runs**, in the protected folder. Deleted when it ends. |
| Logs | `logs`, next to `data` | No secret. Users appear as a short hash. |

### What you should protect yourself

- **A downloaded seed ISO is a secret.** Its passwords are hashed (SHA-512), but Veeam's format requires the MFA keys, the recovery token, the API keys and the licence in clear text. Delete it from the hypervisor after the installation; the Deployments page does it for you.
- **The secrets sheet (`.txt`)** is made in your browser and never sent to the server. Move it to your password vault.

### Known limits

| Limit | What to do |
|---|---|
| An administrator of the VSPC server can decrypt the data. | They already control VSPC. Restrict who has that right. |
| The certificates of the appliances are not checked, because they are self-signed. Appliance Management sends its API key over that connection, and adding a node to a deployed VSA sends the `veeamadmin` password. | Keep the management network between VSPC and the appliances trusted. |
| During a deployment, the `veeamadmin` password is in clear text in the protected folder. | Change the password after the deployment if this matters to you. |
| The plugin has a VSPC API key with the rights of the administrator who installs it. It is used only to reach backup servers through VSPC. | Install the plugin with a dedicated Portal Administrator account. |
| The released package is signed with a self-signed certificate. VSPC accepts it, but it does not prove who made the package. | Download it from this repository only, and compare its SHA-256 with the one of the release. |

### Dependencies

The [Security workflow](.github/workflows/security.yml) runs on every pull request and every Monday:

| Check | Where | A finding fails the run |
|---|---|---|
| `govulncheck` on the Go engine | This repository | Yes |
| `gitleaks` on the whole git history | This repository | Yes |
| Vulnerable NuGet packages, direct and transitive | Private workspace | Yes |
| `npm audit` on the UI | Private workspace | No: most findings come from Veeam's UI packages, which this project cannot update |
| CycloneDX inventory (SBOM) | Private workspace | No |

The checks and the tests that need Veeam's packages run in a private workspace repository, because this repository does not publish those packages.

**Found a vulnerability?** Please report it privately with *Security → Report a vulnerability*, not in a public issue.

---

## Development

The released package is enough to use the plugin. Building it is for people who change it, and needs Veeam's plugin template, which this repository does not contain.

1. Install the .NET SDK 10, Node.js 24, Go 1.26.12 or later, and Git. Building needs Windows.
2. Clone with the submodule:

   ```powershell
   git clone --recurse-submodules https://github.com/BaptisteTellier/autodeploy-vspc.git
   ```

3. Get Veeam's plugin template for VSPC 9.4 (`Veeam.VSPC.Plugin.Template-9.4.0.37477`) from Veeam, and copy its packages:

   ```powershell
   .\tools\get-veeam-packages.ps1 -Template C:\path\to\Veeam.VSPC.Plugin.Template-9.4.0.37477
   ```

4. Create a lab signing certificate, once:

   ```powershell
   .\create_sign_certificate.ps1
   ```

5. Build the signed package, `build\Autodeploy.Vspc.SeedIso.3.5.0.nupkg`:

   ```powershell
   .\build.bat
   ```

The details are in [docs/INSTALL.md](docs/INSTALL.md#build-the-package-yourself). To run the tests:

```powershell
dotnet test tests/AutodeployVspc.Tests -p:SkipPluginUiBuild=true
```

- **Start with** [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) and [AGENTS.md](AGENTS.md): design, rules, known traps of the SDK.
- **The service does not start alone**: VSPC gives it its certificates. The tests run the real host with a simulated VSPC.
- **UI**: `npm ci`, `npm run check-types` and `npm test` in `src/UI`.
- **Engine**: its code and its tests are in [autodeploy-web](https://github.com/BaptisteTellier/autodeploy-web).
- **After a new autodeploy version**: run `tools/regen-golden.ps1 -Ref <commit>`, then adapt the port until the tests pass.

---

## Licence

The code of this project is under the [MIT licence](LICENSE).

That licence does not cover Veeam's work. Veeam's plugin SDK and UI kit, and the files that come from Veeam's plugin template, stay the property of Veeam. The UI kit is under [Veeam's licence](LICENSE-VEEAM-SDK.txt).

Veeam and Veeam Service Provider Console are trademarks of Veeam Software.
