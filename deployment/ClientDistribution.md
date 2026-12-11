# RelaxKonOS Distribution

The client can be distributed as a portable ZIP for Linux and Windows, a RelaxPack Setup executable for Windows, or a signed MSIX package for Windows. Debian/Ubuntu APT repositories and `.deb` packages are not supported.

## Portable ZIP

Download the client ZIP for the host architecture, verify its published SHA-256 checksum, then extract and run it. No .NET runtime or environment variables are required.

On Linux, the desktop client requires a graphical session with X11 access and the system X11 libraries. If startup reports that `libX11.so.6` could not be loaded, make the X11 client library available on the host before launching again.

```bash
unzip RelaxKonOS-*-linux-x64-client.zip -d RelaxKonOS-client
chmod +x RelaxKonOS-client/payload/linux/client/RelaxKonOS
./RelaxKonOS-client/payload/linux/client/RelaxKonOS
```

## Desktop client data

The desktop client validates its data directory before startup. If the directory is unavailable, choose a writable parent directory in the startup recovery window. Release builds store local data in `RelaxKonOS` under that parent. RelaxPack installs store the preference under `%LOCALAPPDATA%/RelaxKon/RelaxKonOS`. Other desktop distributions use `data-location.txt` next to the executable when the program directory is writable. `RELAXKONOS_DATA_HOME` takes precedence. Choosing a different directory leaves existing data in place. See [data paths and startup recovery](../docs/development/RelaxKonOS.DeveloperMode.md#profile-与结果).

## Windows Setup with RelaxPack

RelaxPack packages the self-contained Windows client as a per-user Setup executable. It embeds the RelaxKonOS icon in the executable and setup wizard, creates a Start menu shortcut, and registers the app in Windows Installed Apps. Each architecture has a stable product ID for in-place upgrades. Use the original version's Setup to repair that version. Server installation and maintenance use Server Center. [RelaxPack documentation](https://github.com/nanaminato/RelaxPack)

On Windows with Python 3 and the repository's .NET SDK, provide the RelaxPack CLI and a matching Native AOT Bootstrapper version 0.1.10 or later. Use the CLI's required runtime or its self-contained tool bundle. The command publishes the desktop client, runs the distribution checks used by MSIX, builds the installer, and verifies its payload and SHA-256. Pass `-PublishDirectory` to package an existing Release publish from the same source revision. The packaging project is staged in a temporary sibling directory when reusing a publish.

A build pipeline that already compiled `RelaxKonOS.ServerModules.Tests.dll` from the same revision can pass it as `-ContractCheckAssembly` to reuse that build. The contract check still runs against the actual packages.

```powershell
./deployment/packaging/New-RelaxKonOSClientSetup.ps1 -Version 0.3.0 -Runtime win-x64 -RelaxPackCli C:/tools/relaxpack/cli/RelaxPack.Cli.exe -RelaxPackEngine C:/tools/relaxpack/engine/RelaxPack.Bootstrapper.exe -SignTool C:/tools/sdk/signtool.exe -CertificateThumbprint $thumbprint
```

Use `-TimestampUri` when online timestamping is available or `-SkipSigning` for a validation-only build. Setup and its checksums are written into a new version-and-architecture directory below `-OutputDirectory`.

Pass `-FrameworkDependent` for a smaller Release Setup that requires the matching .NET 10 runtime on the destination machine. The installer checks the framework requirements read from the published executable. The output directory uses the `net10-required-setup` suffix to distinguish this download.

## Windows MSIX

Build on Windows with Python 3, the Windows SDK packaging tools, and a trusted code-signing certificate. The build checks the desktop executable architecture, official application archives, installation profiles, and the applications' compatibility with the bundled server module contracts before creating the MSIX.

```powershell
$env:RELAXKONOS_MSIX_CERT_PASSWORD = '<certificate password>'
./deployment/packaging/New-RelaxKonOSClientMsix.ps1 -Version 0.1.0.0 -Runtime win-x64 -CertificatePath C:\secure\relaxkonos-client.pfx
```

MSIX upgrades in place only when `IdentityName` and `Publisher` stay unchanged and the package version increases. Do not commit a PFX file or its password; keep both in the release signing system.

## Official desktop app catalog

Pass the target runtime's HTTPS `catalog.json` URL as `-OfficialDesktopCatalogUri` when building a ZIP with `New-RelaxKonOSRelease.ps1`, a Setup with `New-RelaxKonOSClientSetup.ps1`, or an MSIX with `New-RelaxKonOSClientMsix.ps1`. For `package-relaxkonos.sh`, pass the URL as the seventh argument and use an empty sixth argument when no server modules are externalized.

The packaging scripts verify the catalog address in `OfficialApps/catalog-source.json` before assembling the archive. Publish the catalog and the official application artifacts built for that runtime together. See the [package store design](../docs/platform/RelaxKonOS.PackageStore.Design.md).

## Desktop Settings

Standard and Developer include the same seven offline apps: Settings, Server Center, Explorer, Terminal, Component Center, Notepad, and Image Viewer. Developer lists additional tools for on-demand installation from the official directory. To reuse existing official archives for a desktop publish, pass `-p:OfficialDesktopAppArchiveDirectory=<directory>` to `dotnet publish`. The publish target copies the Standard archives and computes their checksums.

Standard and Developer install the bundled Settings package on first startup.
Minimal starts with the App Installer recovery entry. To install or repair Settings
offline, open the distribution's `OfficialApps/relaxkonos.settings.roapp` in App Installer.

## Component Center

Standard and Developer also preinstall Component Center. In Minimal, the same
App Installer recovery entry can install or repair it from
`OfficialApps/relaxkonos.component-center.roapp`.
