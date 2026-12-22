/**
 * The attachment of a deployed VSA to VSPC (Add-VBRCloudProvider through PowerShell) is set aside: Veeam PowerShell
 * refuses to work from the VSPC server, although the account and the versions are right (docs/ARCHITECTURE.md). True
 * brings back its pages; the service needs "Attach": { "Enabled": true } in appsettings.json too.
 */
export const VSPC_ATTACH: boolean = false;
