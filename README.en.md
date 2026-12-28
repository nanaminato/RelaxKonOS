<div align="center">

# RelaxKonOS

**Your servers, as one desktop · a cloud-native desktop environment**

[![Avalonia](https://img.shields.io/badge/Avalonia-12.1.4-blue)](https://avaloniaui.net/)
[![dotnet](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![ASP.NET Core](https://img.shields.io/badge/ASP.NET%20Core-10.0-green)](https://dotnet.microsoft.com/)
[![License: 0BSD](https://img.shields.io/badge/License-0BSD-blue)](./LICENSE)

[中文](./README.md) · [日本語](./README.ja.md)

Website <https://relaxkon.com> · Docs <https://relaxkon.com/docs> · Downloads <https://relaxkon.com/downloads> · Repository <https://github.com/nanaminato/RelaxKonOS>

</div>

---

## ✨ Introduction

**RelaxKonOS** is a cross-platform, cloud-native desktop environment — your servers, as one desktop. A desktop client (Avalonia) and an Android client (Kotlin + Compose) render the interface locally, while a server (ASP.NET Core, running on Linux and Windows) provides accounts, storage, synchronization and remote runtime capabilities. They exchange system state, application state and user actions rather than screen pixels.

### What it is for

- **Workloads that outlive a connection** — terminal sessions, guarded processes, and remote services keep running on the server, so a dropped link no longer means a lost session.
- **One workspace across several devices** — a workstation, a laptop, a server console, and a phone all see the same Workspace instead of their own local state.
- **Server operations inside a single client** — Docker, firewall, certificates, web servers, Git, FRP tunnels, and proxy management share one shell, and reuse the host operating system's accounts and permissions.
- **Applications that can be extended** — implementing a single interface grants the same window management, lifecycle, and capability APIs that the built-in apps use.

### Who this is for

| You are | Recommended starting point |
| --- | --- |
| An individual on Windows 10/11 | Choose **Manage this computer** on the client sign-in page and install the server in **Personal Mode**. Your current account becomes the RelaxKonOS administrator, and you can pair other devices after authorizing this one. See the [personal computer guide](./deployment/WindowsPersonalComputer.md) (in Chinese) |
| An individual user or self-hosting enthusiast | Install a server with **User Mode** under your existing, unprivileged Linux account (**no sudo required**), then run the client on your own machine |
| An operator or system administrator | Use **System Mode** to register the Server, Guardian Agent, and privileged helper as system services for a multi-user production host |
| An Android phone or tablet user | Install the [Android client](https://relaxkon.com/docs/en-US/latest/getting-started/android) and connect it to an existing server to work with files, transfers, Docker, sites, and tunnels. See the [Android documentation](./Client/RelaxKonOS.Client.Android/docs/README.md) |
| An application developer | Use **Developer Mode** and the `DevCli` tool to package custom apps as `.roapp` and drop them into the same desktop |
| Just looking around | Grab the published client and server ZIPs from the [downloads page](https://relaxkon.com/downloads), or [run from source](#run-from-source-developers) |

> Not sure which one applies to you? Start with [Pick a run mode](#pick-a-run-mode) — the four modes have different responsibilities, and end users should not follow the administrator or developer steps.

### Key Features

- 🖥️ **Desktop and mobile clients** — The desktop client is built on Avalonia with a Windows 11-inspired interface; the mobile client is native Kotlin + Jetpack Compose with phone and tablet adaptive layouts
- 🌐 **Cloud-Native Architecture** — Client/Server separation; the server runs on Linux, Windows 10/11 and Windows Server, and can share a personal computer with the client
- 🔐 **Host OS Identity Integration** — Reuses host system users and permissions (Windows LogonUser / Linux PAM)
- 🪟 **Window and Application Model** — Complete window lifecycle (create, move, resize, minimize/maximize, Z-order, modal dialogs); applications plug in through `IRemoteApplication` and reuse the same management
- 🔌 **SignalR Real-Time Channel** — Terminal PTY, guardian logs and performance metrics are pushed while subscribed, and topology changes appear immediately
- 🛠️ **Host Operations Suite** — Docker and Compose, process guardian, UFW firewall, ACME certificates, Nginx sites, Git, FRP tunnels, Mihomo/Squid/sing-box proxies, and SMB file services
- 🧱 **Configuration and Preference Center** — Schema-constrained desired/applied registry, Workspace preference sync, mirror source management, and per-user/per-app private KV
- 🌍 **Multi-Language and Extensible** — Built-in Chinese, English and Japanese language packs; `DevCli` handles `.roapp` packaging, installation and watch-reload

---

## 🏗️ Architecture Overview

```
Client (Desktop Avalonia · Android Kotlin/Compose)
  ├─ Official apps      Applications/* (30 app projects) · Client shell & core views
  ├─ Runtime / SDK      IRemoteApplication · AppContext · capabilities and private KV
  ├─ Window manager     RemoteWindow · lifecycle · Z-order · modal dialogs
  └─ Protocol (DTOs)    routes · Hub contracts · domain module Contracts
        │  HTTP REST + SignalR (state and actions, never screen pixels)
        ▼
Server (ASP.NET Core · Linux / Windows)
  ├─ Core host          Auth · Workspace · Session · Device · Storage · Files · Registry
  ├─ In-process modules ServerModules/* (Docker · Firewall · Git · Proxy · WebServer · Terminal …)
  ├─ ModuleHost (v2)    RelaxKonOS.ServerModuleHost (isolated modules + privilege broker)
  ├─ Stateless & native ObservationScope · conditional writes · recovery journals · 5-dim uninstall
  └─ Persistence        Business DB EF Core + SQLite · HostGlobal migrations
        │
        ▼
Guardian Agent / Privileged Helper (standalone processes · native services · restricted privileged ops)
```

---

## 🛠️ Tech Stack

| Component | Technology | Version |
|-----------|------------|---------|
| Desktop UI | [Avalonia UI](https://avaloniaui.net/) | 12.1.4 |
| Desktop MVVM | CommunityToolkit.Mvvm | 8.4.2 |
| Mobile client | Kotlin + Jetpack Compose (Material 3) | compileSdk 36 · minSdk 29 |
| Framework | .NET | 10.0 |
| Server | ASP.NET Core | 10.0 |
| Realtime | SignalR | 10.0 |
| Authentication | JWT Bearer | — |
| Persistence | EF Core + SQLite | 10.0 |
| Terminal Control | RoyalTerminal (Avalonia + PTY) | 0.6.3 |
| Browser | Avalonia.Controls.WebView | 12.1.0 |
| File Manager UI | Jaya File Manager (BSD-3 License) | — |
| Video Playback | LibVLCSharp.Avalonia | 3.10.1 |

---

## 📁 Project Structure

```
RelaxKonOS/
├── Client/
│   ├── RelaxKonOS.Client/          # Desktop shell, shared services, localization and core views
│   ├── RelaxKonOS.Client.Desktop/  # Desktop entry point (WinExe / cross-platform launcher)
│   └── RelaxKonOS.Client.Android/  # Android client (Kotlin + Compose, with its own docs/)
├── Applications/                   # 30 official desktop app projects (Explorer, Terminal, Docker, Databases, Proxy, WebServers, Tailscale, Settings, etc.)
├── Framework/
│   ├── RelaxKonOS.Core/            # Platform-agnostic primitives (geometry, window, app models)
│   ├── RelaxKonOS.UI/              # Avalonia shared themes and styles
│   ├── RelaxKonOS.UI.SshFiles/     # Shared SSH file browser UI components
│   ├── RelaxKonOS.Shell/           # Desktop shell composition
│   ├── RelaxKonOS.WindowManager/   # Window Manager + RemoteWindow control
│   ├── RelaxKonOS.App.SDK/         # App development API (AppContext / IRemoteApplication)
│   ├── RelaxKonOS.Settings.Contracts/ # Shared Settings contracts
│   └── RelaxKonOS.Runtime/         # App runtime (ApplicationManager)
├── Shared/
│   ├── RelaxKonOS.Protocol/        # Core communication contracts (DTOs / routes / Hub interfaces)
│   ├── RelaxKonOS.ServerModule.*.Contracts/ # Shared contracts per server domain module
│   ├── RelaxKonOS.ModuleHost.*/    # Isolated ModuleHost protocol and SDK
│   ├── RelaxKonOS.ManagedRuntimes/ # Managed runtime lifecycle models and commit witnesses
│   └── RelaxKonOS.Deployment/      # Deployment, packaging and shared utility contracts
├── RelaxKonOS.Server/              # Server Core host (ASP.NET Core)
├── ServerModules/                  # Server feature modules (Docker, Firewall, Database, Proxy, WebServer, Terminal, CloudStorage, etc.)
├── RelaxKonOS.ServerModuleHost/    # v2 isolated server module host process
├── RelaxKonOS.Guardian.Agent/      # Standalone process guardian (native service management)
├── RelaxKonOS.PrivilegedHelper/    # Cross-platform privileged helper (Windows service / Linux daemon)
├── Tests/                          # Domain unit tests, server integration suites and deployment acceptance scripts
├── Tools/                          # DevCli, verify.ps1, localization checks, icon slicing scripts
├── examples/                       # Example apps (VideoPlayer / ServerMonitor / HelpCenter)
├── deployment/                     # Deployment engines, install/uninstall scripts and client distribution docs
├── docs/                           # Detailed design documentation (see docs/README.md)
├── Directory.Packages.props        # Central package management
└── RelaxKonOS.sln                  # Solution file
```

---

## 🧩 Built-in Applications

Status legend: ✅ **Available** (dependable day to day) · 🧪 **MVP** (main flows work; edges and acceptance are still being closed) · 🚧 **In progress** (not yet fully covered).

| Application | Description | Status |
|-------------|-------------|--------|
| **Welcome** | Welcome onboarding page, validates Runtime and WindowManager | ✅ Available |
| **Notepad** | Text file editing (UTF-8/GBK/Shift-JIS and other encodings) | ✅ Available |
| **Code Editor** | Code file editing (syntax highlighting, multi-encoding support) | ✅ Available |
| **Image Viewer** | Image file browsing (zoom and scroll) | ✅ Available |
| **Settings** | Settings center (8 category pages: System/Account security/Network/Personalization/Apps/Time & language/Accessibility/Developer, with full-page search) | ✅ Available |
| **Server Center** | SSH and host-key verification, preflight, install, update, repair, rollback and uninstall | ✅ Available |
| **Component Center** | View host component dependencies, installation status, versions and sources; install, update, uninstall and recover operations for integrated components | 🚧 Integration varies by component |
| **Tailscale** | Manage Tailscale on the remote host: account and peer details, automatically refreshed connection state, browser sign-in, full preferences (DNS/routes/incoming/exit node/unattended/auto-update), connect/disconnect, logout and operation recovery; installation is managed through Component Center | 🧪 MVP (Linux host checks recorded; Windows host acceptance pending) |
| **Terminal** | Remote terminal (SignalR + PTY persistent sessions, selectable VT engine: Auto/Managed/Native) | ✅ Available |
| **Explorer** | Manage remote files using host OS permissions. With the cloud storage module enabled and access granted, the desktop client can browse cloud storage, transfer files and folders, and show progress in the operation center. See the [Explorer guide](./docs/applications/RelaxKonOS.Explorer.md). | ✅ Available |
| **SSH Files** | Browse and transfer remote files directly over standalone SSH/SFTP connections | ✅ Available |
| **Server modules** | Search releases accepted by the current server in the desktop Component Center module store, then review and confirm the installation plan. See the [server module lifecycle](./Client/RelaxKonOS.Client/Apps/ComponentCenter/ServerModules.Lifecycle.md). | Depends on server configuration |
| **Browser** | Built-in Browser (bookmarks/history, home page and link-open-location persistence) | ✅ Available |
| **Port Forwarding** | Local SSH loopback tunnel management (Client-only, not synced with Server) | ✅ Available |
| **Task Manager** | Remote Task Manager (Performance page: SignalR 1Hz push while subscribed + 60s history; Processes page: on-demand low-frequency sampling) | ✅ Available |
| **Docker Manager** | Remote Docker Engine management (container/image/Stack/network/volume + Compose orchestration) | ✅ Available |
| **Database Manager** | Native PostgreSQL and MySQL observation, authorized catalog browsing, backup drills, major-version upgrades and offline encrypted transfer | 🧪 MVP |
| **App Installer** | App package (`.roapp`) installation and management | ✅ Available |
| **Firewall** | Linux UFW and Windows Firewall status, default policies and reviewed rule management | ✅ Available |
| **Process Guardian** | Guarded workloads, IPC, persistence; SignalR `/hubs/guardian-logs` log broadcast | 🚧 In progress |
| **Application Deployments** | Containerized application deployment: wizard, definition editing, logs, versions and rollback, templates | 🧪 MVP |
| **Registry** | Configuration Registry (key/value browsing, desired/applied state machine, server-side persistence) | 🧪 MVP |
| **Certificate Manager** | ACME cert request, renewal, Kestrel deployment, revocation & deletion, self-signed certs | 🧪 MVP |
| **Web Server Manager** | Nginx instance/site/config snapshot/operation log + audit (host-level HostGlobal persistence) | 🧪 MVP |
| **Git Client** | Remote Git repo registration, branches, commits, pull-conflict resolution, push, history log | 🧪 MVP |
| **Tunnel Manager** | FRP NAT traversal (Server Profile/Definition/Secrets/Audit, server-side persistence) | 🧪 MVP |
| **Proxy Manager** | Proxy manager (Mihomo runtime install/start/stop/upgrade, TUN mode, subscriptions & profiles, system proxy, traffic/connection monitoring, network safety & emergency recovery) | 🧪 MVP |
| **Squid Gateway** | Squid HTTP proxy gateway (APT install, listener and ACLs, HTTP parent, verified publish, service control) | 🧪 MVP |
| **Proxy Server** | Built-in proxy server (sing-box runtime, inbounds and credentials, connection export and subscription, publish and rollback) | 🧪 MVP |
| **File Services (SMB)** | SMB file services (installation, shares, permissions and credentials, result verification) | 🧪 MVP |
| **Event Alerts** | Event and alert center: server-side event ledger and alert projection; the desktop shows summaries and an alert list | 🚧 In progress |
| **Text Encoding Dialog** | Text encoding dialog (shared by Notepad and Code Editor; not a standalone app) | ✅ Available |

---

## 🚀 Getting Started

### Pick a run mode

The server has three run modes, chosen at install time, plus a developer mode. Picking the wrong one either leaves you without privileges or hands out more than you need.

| Mode | When it fits | Privileges | Service shape |
| --- | --- | --- | --- |
| **Personal** | A Windows 10/11 computer you use yourself | UAC prompts when installing and maintaining | Starts when the current user signs in and stops on sign-out; no SSH required |
| **System** | Multi-user hosts and Windows Server | root/sudo or an elevated administrator | Server, Guardian Agent and the privileged helper register as system services |
| **User** | An existing unprivileged Linux account you would rather not touch | An ordinary account, **no sudo** | User-level process, loopback listener by default, optional SSH tunnel |
| **Developer** | Writing your own `.roapp` applications | Follows the signed-in session | No server installation involved; see “Development & Extensibility” below |

### Install the server

1. Get a matching client from [Downloads](https://relaxkon.com/downloads) and open **Server Center**. On a local Windows 10/11 computer you can also choose **Manage this computer** on the sign-in page.
2. Add the target SSH address, port and account, verify the host key and run preflight.
3. Choose official stable, a local ZIP, a server-side ZIP or custom HTTPS download. System Mode and User Mode share the `*-server.zip` for the target platform and architecture; choose the mode during installation.
4. Choose System or User Mode (Personal Mode is also available for a local Windows 10/11 computer). System Mode requires root/sudo or an elevated administrator; Linux User Mode uses an ordinary account without sudo.
5. Configure port, program/data directories, network, TLS and file access. Linux System Mode also offers separate administrator/root scopes, Docker authorization and unsupported-system opt-in. User Mode offers data, configuration, state and cache roots.
6. Review and confirm, wait for the final receipt and health check, then return to sign-in.

### Update and maintain

Once installed, all maintenance for that host happens in **Server Center**. Client and server are updated separately — updating the client does not update the server.

| Goal | Choose | Keep in mind |
| --- | --- | --- |
| Move to a new server package | Update / upgrade | Reuses the original directories and configuration; a normal update keeps the TLS identity |
| Repair the current install or components | Repair | Not the same as choosing a new version; a normal repair keeps data and existing certificates |
| Restore the recorded previous version | Roll back | Restores programs only, not data or database structure |
| Remove the server | Uninstall (keeps data by default) | Permanently deleting managed data needs a separate confirmation |

Back up first and keep a working SSH or local management path. A client disconnect while services restart is not a failed operation — reconnect and verify the receipt, version and health state. See [Installation](https://relaxkon.com/docs/en-US/latest/getting-started/installation), [Update, uninstall and maintenance](https://relaxkon.com/docs/en-US/latest/apps/server-maintenance) and [User Mode](https://relaxkon.com/docs/en-US/latest/getting-started/user-mode) for the complete flows.

Maintainer deployment engines, parameter mappings, packaging and manual diagnostics are documented in [`deployment/README.md`](./deployment/README.md). Client distribution is covered in [`deployment/ClientDistribution.md`](./deployment/ClientDistribution.md).

### Run from source (developers)

#### Prerequisites

- **.NET 10 SDK** (10.0.100 or a later stable 10.x version), as specified in [global.json](./global.json)
- **OS**: Windows 10/11, Windows Server 2016+, Ubuntu 20.04+
- (Optional) Visual Studio 2022+ or JetBrains Rider

From the repository root, run `pwsh -File Tools/verify.ps1 -BuildSolution` to build the solution and run the default test suites. Run `pwsh -File Tools/verify.ps1 -List` to see the available suites.

#### 1. Clone the Repository

```bash
git clone https://github.com/nanaminato/RelaxKonOS.git
cd RelaxKonOS
```

#### 2. Start the Server

```bash
cd RelaxKonOS.Server

# Run in development mode (default: http://localhost:5000)
dotnet run
```

> ⚠️ **Production**: Always change `Jwt:Secret` in `appsettings.json` to at least a 32-character random string.

#### 3. Start the Client

```bash
cd Client/RelaxKonOS.Client.Desktop
dotnet run
```

The client will open a login dialog. Enter your host system username and password to log in.

---

## 🔗 Official links

| Purpose | Address |
| --- | --- |
| Website | <https://relaxkon.com> |
| Documentation | <https://relaxkon.com/docs> |
| Downloads (stable installers and checksums) | <https://relaxkon.com/downloads> |
| Release notes | <https://relaxkon.com/releases> |
| Source repository | <https://github.com/nanaminato/RelaxKonOS> |
| Issues and feedback | <https://github.com/nanaminato/RelaxKonOS/issues> |

---

## 📖 Documentation

For the complete code map and domain-by-domain design specs, see [**docs/README.md**](./docs/README.md). Common entry points:

| Topic | Entry Points |
|-------|--------------|
| Documentation index & backlog | [docs/README.md](./docs/README.md) · [TODO & Acceptance Gaps](./TODO.md) |
| Architecture, protocol & server modules | [Architecture](./docs/architecture/RelaxKonOS.Architecture.md) · [Protocol (REST & SignalR)](./docs/architecture/RelaxKonOS.Protocol.md) · [Server Module Distribution & Lifecycle](./docs/architecture/RelaxKonOS.ServerModuleDistribution.Design.md) |
| Stateless apps, managed runtimes & security | [Stateless Applications & Uninstall Decoupling](./docs/platform/RelaxKonOS.StatelessApplications.Design.md) · [Managed Runtimes](./docs/platform/RelaxKonOS.ManagedRuntimes.Design.md) · [Security](./docs/platform/RelaxKonOS.Security.md) |
| Desktop experience | [Desktop Docs](./docs/desktop/README.md) · [Settings](./docs/desktop/RelaxKonOS.Settings.md) · [Localization](./docs/desktop/RelaxKonOS.Localization.md) |
| Mobile client (Android) | [Android Documentation](./Client/RelaxKonOS.Client.Android/docs/README.md) · [Support Scope](./Client/RelaxKonOS.Client.Android/docs/design/SupportScope.md) · [Build & Release](./Client/RelaxKonOS.Client.Android/docs/development/android-release.md) |
| Deployment, distribution & development | [Deployment Guide](./deployment/README.md) · [Developer Guide](./docs/development/RelaxKonOS.Develop.md) · [Developer Mode & `.roapp`](./docs/development/RelaxKonOS.DeveloperMode.md) |

---

## 🔧 Development & Extensibility

RelaxKonOS supports building custom application packages (`.roapp`) that can be installed into the RelaxKonOS Shell via the `DevCli` tool.

### Build, Install, and Watch an Example App

```bash
# Set the development token (or pass it as a parameter)
export RELAXKONOS_DEV_TOKEN="<pairing-token>"

# Package and install an app without per-application PowerShell scripts
dotnet run --project Tools/RelaxKonOS.DevCli -- pack ./examples/VideoPlayer --runtime win-x64 --configuration Release --install

# Watch source changes, package, and update automatically
dotnet run --project Tools/RelaxKonOS.DevCli -- watch ./examples/VideoPlayer --runtime win-x64 --configuration Debug
```

`pack` creates the `.roapp` in the application's `artifacts/` directory; pure managed applications can omit `--runtime`. See [Developer Mode](./docs/development/RelaxKonOS.DeveloperMode.md) for the third-party packaging command reference.

On Windows PowerShell, set the token with `$env:RELAXKONOS_DEV_TOKEN = "<pairing-token>"`; the remaining `dotnet` commands are unchanged.

### App Development Model

```csharp
// Implement the IRemoteApplication interface or inherit RemoteApplicationBase
public class MyApp : RemoteApplicationBase
{
    public override string Id => "com.example.myapp";
    public override string DisplayName => "My Application";

    public override void Activate(AppContext context)
    {
        // Create a window
        context.ShowWindow("My Window", contentFactory: () => new MyView());
    }
}
```

---

## 🌍 Multi-Language

RelaxKonOS includes built-in support for three languages:

| Language | Code | Language Pack Path |
|----------|------|-------------------|
| 🇨🇳 Simplified Chinese | `zh-CN` | `Client/RelaxKonOS.Client/Localization/zh-CN/` |
| 🇺🇸 English | `en-US` | `Client/RelaxKonOS.Client/Localization/en-US/` |
| 🇯🇵 Japanese | `ja-JP` | `Client/RelaxKonOS.Client/Localization/ja-JP/` |

Language packs use a JSON key-value structure. The UI updates in real-time when the language is switched.

---

## ⚠️ Third-Party Notices

This project uses the following third-party resources:

- **Jaya File Manager** (BSD 3-Clause License) — File manager UI structure ported from Jaya. See [THIRD_PARTY_NOTICES.md](./THIRD_PARTY_NOTICES.md).
- For NuGet package license information, please refer to each package's page.

---

## 📄 License

Original RelaxKonOS code and documentation are licensed under **Zero-Clause BSD (0BSD)**. You may use, copy, modify, and distribute them for any purpose, with or without a fee.

See the [`LICENSE`](./LICENSE) file for details. Third-party component licenses are listed in [`THIRD_PARTY_NOTICES.md`](./THIRD_PARTY_NOTICES.md).

---

## 🤝 Contributing

Source code, issues, and pull requests all live in the same repository: <https://github.com/nanaminato/RelaxKonOS>. Contributions are welcome! Please:

1. Fork this repository
2. Create your feature branch (`git checkout -b feature/amazing-feature`)
3. Commit your changes (`git commit -m 'Add: amazing feature'`)
4. Push to the branch (`git push origin feature/amazing-feature`)
5. Create a Pull Request

---

<div align="center">

**RelaxKonOS** — Desktops Beyond Devices. State Defines Experience.

</div>
