# Installing Autodeploy for VSPC

How to install the plugin **Autodeploy for VSPC**, check that it works, and build it yourself if you want to change it.

## 1. Requirements

### VSPC server

- Veeam Service Provider Console **9.4**.
- A **Portal Administrator** account. The plugin's VSPC API key gets the rights of the account that installs it.
- No runtime to install: the plugin uses the .NET 10 of VSPC 9.4.
- Local port **33271** free. It accepts only connections that present VSPC's certificate, and needs no firewall rule.
- About 100 MB of disk, plus a few hundred KB per seed ISO.

### For the deployments

- Open the [network flows](../README.md#network-requirements) of your hypervisor and, for the wiring, of the appliances.
- Put the stock Veeam ISO on the hypervisor's storage beforehand (15 to 20 GB; an upload over WinRM is very slow).
- For Hyper-V and Workstation, turn on WinRM on the host: see the [autodeploy-web README](https://github.com/BaptisteTellier/autodeploy-web#readme).
- To add a node to a backup server that the VSPC server does not reach, turn on *REST API Proxying* in *Configuration → Access Management*. The backup server needs a management agent 9.4 or later.

---

## 2. Get the package

Download `Autodeploy.Vspc.SeedIso.<version>.nupkg` from the [latest release](https://github.com/BaptisteTellier/autodeploy-vspc/releases/latest). Compare its checksum with the one of the release:

```powershell
Get-FileHash .\Autodeploy.Vspc.SeedIso.3.5.0.nupkg
```

---

## 3. Install it in VSPC

1. Sign in to the VSPC portal as a **Portal Administrator**.
2. At the top right, open **Configuration**, then **Catalog**.
3. Click **Upload Custom Plugin** and choose the package.
4. Follow the installation in the **notification bell**.
5. Open **Autodeploy for VSPC** in the catalog. Its **Getting Started** page explains the steps. There you also choose the pages you use and, for each one, whether it has an entry in the *Home* menu of the portal. Reload the portal to see its menu change.

**To update**, look for a new version with *Check for updates* on the **About** page, or on GitHub. Then install the package with the higher version over the old one. VSPC refuses a lower version. The data is kept.

**From version 2.x**, the plugin copies the builds, their key, the deployments and the connections from `%ProgramData%\AutodeployVspc` at its first start. It does so only when that folder belongs to SYSTEM, the Administrators group or the service account. It never deletes the old folder, which holds encrypted secrets. Delete it yourself once you have checked the history.

---

## 4. Check the installation

| Check | Expected |
|---|---|
| **Seed ISO Builds** page | The grid shows, with the note about encrypted seed ISOs. |
| **Tenant** filter | It lists the companies of VSPC. |
| **New Seed ISO**, then *Build* | The build appears in the history and can be downloaded. |
| **Deployments** page | No red message about the deployment engine. |
| **New Deployment**, *Hypervisor*, *Test the connection* | "Connection OK" with a hypervisor that the server reaches. |
| **Appliance Management** page | The tile of a deployed or added appliance shows its version and its resources. |
| Another role | Does not see the plugin. A direct call to the API gets a 403. |
| `data` folder (see section 5) | Only SYSTEM, Administrators and the service account have access. |

**A first deployment, in a lab:**
1. Build a VSA assigned to a test tenant, with *Keep the secrets for a deployment* ticked.
2. Create a deployment: *VSA only*, your hypervisor, this build, the stock Veeam ISO, no wiring.
3. Follow it until it succeeds. Check the VM, and that the seed ISO is gone from the hypervisor.
4. Do it again with the wiring, then with a larger topology.

---

## 5. Operation

| Subject | Where and how |
|---|---|
| Data folder | `%ProgramData%\Veeam\Veeam Availability Console\Plugins\Autodeploy for VSPC`, or the place chosen in VSPC. |
| Logs | Its `logs` subfolder, or *Download logs* in VSPC. The lines of the engine start with `[engine]`. |
| Audit | VSPC's audit log, with the user and the tenant. |
| Build retention | 50 builds and 30 days: `Storage:MaxBuilds`, `Storage:MaxAgeDays`. |
| Secrets of a deployment | Deleted 7 days after it ends: `Deployments:SecretsDays`. |
| Turn the deployments off | `"Engine": { "Enabled": false }`. |
| Backup | The `data` subfolder. Its key is protected by the DPAPI of the **machine**: it can only be restored on the same server. |
| Uninstall with data removal | Deletes the builds, the key, the deployments, the connections and the engine's data. Never the 2.x folder. |

The settings are in `appsettings.json`, in the `service\` folder that VSPC installed. After a change, disable and enable the plugin in VSPC.

---

## 6. Troubleshooting

| Symptom | Likely cause | What to do |
|---|---|---|
| The installation fails at once | You built the package without signing it | Run `build.bat` again with `sign.p12`. |
| The installation fails on the signature | The package was changed after it was signed, or your VSPC was set to refuse self-signed certificates | Download it again and compare its SHA-256. By default, VSPC accepts a self-signed certificate: do not add it to the trusted root authorities. |
| The plugin stays "Disconnected" | The service did not start or did not register | Read the plugin's logs and VSPC's `PluginLibrary.log`, then disable and enable the plugin. |
| "The plugin's data folder … could not be restricted" | Its rights cannot be set, or it holds a junction | Fix the rights or remove the junction in `data`, then disable and enable the plugin. |
| 401 | A direct call to the plugin's port | Open the plugin from the portal. |
| 403 | Not a Portal Administrator | Use a Portal Administrator account. |
| 503 "importing the data of its previous version" | The 2.x data is being copied | Wait. If it stays, the logs give the cause. |
| Empty tenant list | VSPC's organization service did not answer | Try again. Builds work without a tenant. |
| "The backup servers could not be read from VSPC" | The plugin's API key is missing, or is not a Portal Administrator's | *Configuration → Catalog*, gear of the plugin, *Change REST API Key*. |
| The test of a backup server through VSPC fails | *REST API Proxying* is off, or the management agent is older than 9.4 | Turn it on, update the agent. |
| "does not answer on port 10443" | The server does not reach the appliance, or it is older than 13.2 | Open port 10443 to the appliance. |
| *Check for updates* does not reach GitHub | The server has no access to api.github.com on port 443 | Look at the [releases](https://github.com/BaptisteTellier/autodeploy-vspc/releases) from your browser. |
| "The deployment engine is not available" | `autodeploy-web.exe` is missing or blocked by the antivirus | Check `service\engine\autodeploy-web.exe` and the `[engine]` lines of the logs. |
| "connect: … refused" or "timeout" | The server does not reach the hypervisor | Open the flow. |
| A deployment stays in *installing*, then fails at the wiring | The server does not reach the VM on port 9419 | Open the route to the tenant's network, or deploy without the wiring. |
| *Retry* or *Re-wire* asks for the hypervisor password | The engine restarted; it keeps no password in memory | Type it, or use a connection saved with its password. |

---

## Build the package yourself

You need this only to change the plugin.

### Build computer (Windows)

| Tool | Version | Used for |
|---|---|---|
| .NET SDK | 10 (exact version in `global.json`) | Service, tests, package |
| Node.js | 24 | UI |
| Go | 1.26.12 or later (downloaded by `GOTOOLCHAIN` when yours is older) | Deployment engine |
| Git | any | Submodule `engine/autodeploy-web` |
| PowerShell | 7 | Lab signing certificate |
| Veeam's plugin template | 9.4.0.37477 | SDK and UI kit packages |

### Code

```powershell
git clone --recurse-submodules https://github.com/BaptisteTellier/autodeploy-vspc.git
```

```powershell
cd autodeploy-vspc
```

### Veeam's packages (once)

The build needs the packages of Veeam's plugin template. This script checks them against the expected checksums and copies them into `redist\` and `npm_packages\`:

```powershell
.\tools\get-veeam-packages.ps1 -Template C:\path\to\Veeam.VSPC.Plugin.Template-9.4.0.37477
```

### Signing certificate (once)

VSPC installs only **signed** packages.

- **Lab**: this creates a self-signed certificate, `sign.p12`, with a random password in `sign.p12.password`. Git ignores both, and `build.bat` reads them.

  ```powershell
  .\create_sign_certificate.ps1
  ```

- **Production**: use your code-signing certificate. Copy it to `sign.p12` at the root of the repository, then give its password:

  ```powershell
  $env:SIGN_CERT_PASSWORD = '<password of the certificate>'
  ```

### Build

```powershell
.\build.bat
```

The script builds the Go engine, the UI, then the service and its package, and signs the package. The result is `build\Autodeploy.Vspc.SeedIso.3.5.0.nupkg`, about 28 MB.

- `Signed package:` at the end means that it worked.
- The warning `NU3018 UntrustedRoot` is expected with the lab certificate.
- Without `sign.p12`, the package is **not signed** and the script stops with a message. VSPC would refuse it.
