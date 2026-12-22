# redist: the .NET packages

The plugin SDK of VSPC 9.4 and the packages it needs. `dotnet/nuget.config` lists this folder as the only
source of `Veeam.*` packages: the .NET way builds against them, and the any-language way takes its gRPC
contracts and its contract level from `Veeam.VSPC.Plugin.SDK`.

If this folder holds only this file, you have a bare Git clone, and the packages are missing. Start from the
release archive, `Veeam.VSPC.Plugin.Template-<version>.zip`: it holds this repository with the packages.

What each package is, the versions, the checksums and the licences:
[docs/packages.md](../docs/packages.md#redist-the-net-packages).
