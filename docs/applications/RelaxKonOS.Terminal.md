# RelaxKonOS Terminal 模块设计

桌面端首次创建远程终端后保存本标签的会话 ID。断线后重新连接时先核对可见会话及管理员模式，再调用 AttachExisting。旧会话不可用时提示手动新建，不改用 Start。传输仅接收当前连接的回放和退出事件，身份失效时停止转发输入。

每次附加拥有独立代次。替换连接后，旧连接的输入和缩放被拒绝，尚未发送的旧帧不再投递，原 PTY 环形历史供新连接回放。已经交给传输层的数据仍须由客户端过滤。重新附加、列举及关闭均核验用户与启动时的系统执行身份，管理员会话还需要当前管理员资格。退出登录中止该登录的连接，断开本身不结束 PTY。

标准 Server 发行默认启用 Terminal。精简发行可将本地 PTY 工厂移至独立签名 `.rkmodule`，并默认禁用 Terminal。安装和启用后，通过 Core 重启加载该版本。Core 负责 Hub 授权和会话驻留，Core 与 Helper 的发行物提供 PTY 原语和用户执行 worker。桌面端启动和自动恢复要求 Server 公布 `server.terminal`。参见[模块包格式](../architecture/RelaxKonOS.ServerModulePackage.Format.md)。

2026-11-04 Terminal-T1 实现：Terminal 以 resident 工作 owner 接入同一模块协调器，保持 KeepLoaded/不可释放。每个服务端会话从创建到 PTY 清理与输出发送实际完成持续持有工作租约，Hub 断连只 detach，继续保留 PTY 和 1 MiB 恢复环形缓冲。新建/关闭直接采用 `GetOrCreateAsync` / `RemoveAsync` 当前接口，没有同步兼容入口；Host Stop 关闭新建准入并等待真实清理，等待预算取消不把在途工作清零。

输出、恢复回放和退出通知使用同一串行发送 owner，不再丢弃发送 Task；待发及在途输出合计限制为 1 MiB、128 项，另最多一条零载荷退出控制项。超出预算会 detach 并中断慢连接，保留 PTY 和恢复环形缓冲，不能静默丢弃 VT 后仍将连接显示为正常。已经开始的发送没有取消等待捷径，关闭要等待它的真实 Task 结束。已确认关闭后退订 PTY 事件并清空 owner 的缓冲引用；失败/未知清理调用租约的 RequireRecovery 隔离同一 runtime，保留会话条目和租约并阻止新准入，不自动重试或报告成功。

当前用户执行协议为 **1.18**：Windows/Linux 均使用有界 Output/Exited 帧，新 `TreeFaulted` 明确表示进程树清理未知，绝不代表退出成功。Server/Helper 必须同步更新，不保留旧协议解析。Windows ConPTY 在挂起创建后先加入不可 breakaway Job，再恢复根进程；停止和根先退出路径共享同一 Job 成员句柄捕获、终止、活动数归零和已绑定句柄终态确认任务。Linux 每个终端使用独占 worker/subreaper：本地普通用户启动同 UID 的 Server `terminal-worker` 入口，系统 Helper 永久降权后进入同源 worker；不会在共享 Server 上启用 subreaper。PTY 线程结束后，以 pidfd 定向处理/reap 直接及被收养子孙，覆盖 setsid/double-fork，最终以内核 ECHILD 确认空树，不扫描/清场整个用户 UID。若 sudo 等使后代权限超出 worker，清理失败只发送一次 TreeFaulted，保留原 worker/subreaper 与故障租约，不自动重试、不提权或创建第二个执行者；须显式外部恢复。此阶段不表示 Terminal 程序集卸载、生产内存收益、全部安装身份/S4U 和任意崩溃恢复矩阵均已验收。实际验收范围由模块边界里程碑文档维护。

Terminal-T1 联合候选的 Windows 验证已通过：受控会话/发送/失败隔离及实际自有 ConPTY 停止共 15 项，Output/Exited 帧 5 项，既有 Hub 合同和管理员权限检查通过；记录位于 `.artifacts/module-milestones-20261104/milestones-windows-2.log`。该记录不等于真实已安装 Helper/S4U 部署或完整子孙进程树验收；最终候选构建摘要、Linux 结果及残余阻塞由架构总里程碑统一记录，不能将较早日志冒充后续改动的复验。

> 桌面为每个恢复的服务端 PTY 创建独立窗口，新建会话可以加入同一窗口的标签页。开启「恢复终端」后，进入已认证桌面会恢复尚未打开的存活会话。手动打开 Terminal 也会查找可恢复会话，找不到时新建。主动关闭存活的远程标签页或窗口前需要确认。字体、字号和配色经 `GET`/`PUT /api/v1.0/workspaces/{id}/terminal-settings` 保存到工作区。

> Terminal 是桌面官方基础应用。Standard 和 Developer 首次启动时从随包发行目录离线预装 `OfficialApps/relaxkonos.terminal.roapp`。Minimal 可从 **应用安装程序 → 官方应用** 安装。更新、修复和卸载使用同一入口。

从应用商店安装时，安装器可审阅并安装 Terminal 的可选服务端执行包。离线预装只安装桌面归档。

Android 客户端使用同一 Server Hub；`AttachExisting(sessionId)` 只附加当前用户仍存活的会话，找不到时返回 `terminal.session_not_found`，供网络恢复路径避免误创建 PTY。移动端交互规范和验收状态由 [Android AD07 文档](../../Client/RelaxKonOS.Client.Android/docs/features/TerminalAutomation.md) 维护。

Linux System Mode 的远程终端由 `--user-terminal` Helper 在验证登录账号的 canonical username、UID 和 home 后启动。Helper 初始化该账号的 supplementary groups，并同时替换 real/effective/saved UID/GID、验证无法直接恢复 UID 0，再创建 PTY。

交互终端不设置 `PR_SET_NO_NEW_PRIVS`，因此 `sudo` / `su` 按宿主的 sudoers、PAM 与账号权限工作；不要求 RelaxKonOS 管理员角色，也不会自动授予 root 权限。独立的 `--user-execution` 文件/Git worker 继续设置该标志。

Windows System Mode 的远程终端通过 `<pipeName>-user` 的认证请求连接到 LocalSystem Helper。Helper 验证本地账号的 SID、canonical account 和 profile 路径，生成受限 S4U token，再转换为 primary token，通过 `CreateProcessAsUserW` 在 ConPTY 中启动 Windows PowerShell。

用户环境由 `CreateEnvironmentBlock` 创建，不继承 LocalSystem 的用户目录；域账号和不可执行身份继续拒绝执行。该模式需要 Windows Server 2019 或更新版本，并启用 Helper 的 `enableWindowsUserExecution` 及 Server 的 `helper` 后端。Server 与 Helper 必须同时升级。

桌面客户端的「终端 → 打开管理员终端」在 Windows System Mode 中新建单独的管理员窗口，普通窗口不改变权限。`StartAdministrator(request, sessionId)` 要求当前登录使用系统密码（`amr=system`），并通过现有 `IHostAccountPrivilegeService` 重新检查 canonical Windows 账号的管理员组成员资格；别名密码及普通账号不能使用此入口。

Helper 只为同一个已验证本地管理员账号保留完整 S4U token，并再次检查 token 的管理员组有效性，不以 LocalSystem 身份运行 shell。窗口标题和状态标识管理员权限，会话摘要携带 `isAdministrator` 供恢复时保留标识。重新附加及每次输入/resize 都重新检查宿主管理员资格，撤销权限后拒绝继续操作。

非 Windows System Mode 不提供该入口。已安装服务器测试同时验证普通权限和管理员权限，并在管理员终端中创建、查询和删除一个随机命名的临时本地账号。

Helper 在签名的启动结果之后转发原始终端输出，输入、resize 和 close 使用 `UserTerminalStreamProtocol` 控制帧。每个会话拥有独立管道，支持并发终端及文件请求；Hub 网络断开保留会话，关闭会话或 Server 管道断开则释放 Helper PTY。

启动失败通过 `terminal.start_failed` 返回具体运行原因，无需启用全局 SignalR 详细异常。可运行 `dotnet run --project Tests/Server/RelaxKonOS.Server.Tests -- --terminal-windows-only` 验证真实 Windows PTY，或使用 `--installed-windows-terminal <https-url> <username>` 验证已安装服务器（密码从标准输入读取）。

若终端报 `sudo: The "no new privileges" flag is set`，可用 `grep '^NoNewPrivs:' /proc/$$/status` 检查 shell：正常交互终端应为 `0`。旧版 Helper 创建的会话需要关闭后新建，重新附加旧会话不会移除标志。

更新并重新部署 Helper 后若新会话仍为 `1`，应检查 Server 的 systemd sandbox、容器或上游 launcher 是否设置了 `NoNewPrivileges` / `no-new-privileges`；Linux 会继承该标志且不能在运行中的进程内清除，必须从未设置标志的启动环境重新启动。

开发配置 `http-linux-privileged` 使用安装到 `/usr/local/lib/relaxkonos/privileged-helper-development/` 的 root-owned Helper 副本，重建 Server 或更新 Android APK 不会替换它。应在 Linux 仓库根目录重建并重新安装，再关闭旧会话、新建终端：

```bash
dotnet build RelaxKonOS.PrivilegedHelper/RelaxKonOS.PrivilegedHelper.csproj -c Debug
sudo bash deployment/linux/install-relaxkonos-privileged-helper-development.sh "$USER"
```

若此前安装时显式指定了文件访问策略，应在重装时保留同样的参数。System Mode 正式安装则应通过发布包升级流程一并更新 Helper。
>
> - 架构原则见 [`RelaxKonOS.Architecture.md`](../architecture/RelaxKonOS.Architecture.md)（§6 Application Execution Model / §6.2 Remote Service Application）
> - 项目当前状态见 [`RelaxKonOS.md`](../README.md)（§7 RemoteTerminal）
> - 桌面外壳与窗口管理见 [`RelaxKonOS.Desktop.md`](../desktop/RelaxKonOS.Desktop.md)
> - 登录与身份认证见 [`RelaxKonOS.Login.md`](../platform/RelaxKonOS.Login.md)（终端 Remote Mode 复用 `IAuthSession` JWT）

---

2026-11-05 Terminal-T2 阶段验收：Windows 当前账号、Linux 本地同 UID 与当前 Helper 永久降权三条真实树路径各17项通过，含根先退出0/7、脱组后代、无关同身份进程保留和真实工作租约排空；真实 EPERM 失败保留路径与打开管道部分帧取消亦通过。Linux 本地每会话新增 .NET worker 有额外内存成本，不称作内存下降；完整证据、点样和仍开放的安装/崩溃矩阵由[模块边界设计 §40](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)拥有。

## 1. 定位

Terminal 应用通过 SDK 使用桌面宿主提供的会话发现、PTY 控制和 RoyalTerminal 渲染。

- **Remote Mode**（本次实现）：PTY 运行于 `RelaxKonOS.Server`，经 **SignalR Hub** 流式传输到 Client。属 §6.2 Remote Service Application。客户端认证后（`IAuthSession.State == Authenticated`）自动走 Remote Mode，JWT 通过 SignalR `AccessTokenProvider` 传递。
- **Local Mode**（回退）：运行于 `RelaxKonOS.Client`，本地 PTY 启动平台默认 shell。属 §6.1 Local Application。当未登录（dev 调试）时自动回退。

**传输选型：SignalR**。RoyalTerminal 的终端栈是传输方式无关的（`ITerminalTransport` 抽象），SignalR 与裸 WebSocket 均可行。本项目选择 SignalR 的理由：
1. 已有 `Microsoft.AspNetCore.SignalR.Client` 基础设施（与后续 Workspace Hub 同栈）。
2. 自动重连、JWT 鉴权、强类型 Hub 契约（`Hub<ITerminalHubClient>`）。
3. 无需额外引入裸 WebSocket 端点与手写握手机制。

### 查找当前标签的输出

按 Ctrl+Shift+F 或从会话菜单、右键菜单选择“查找输出”。输入文字后在当前终端缓冲区定位，显示匹配序号和总数。查找框内按 Enter 或 Shift+Enter 前后切换，查找栏内也可用 F3 和 Shift+F3。按 Esc 结束查找并返回终端。查找词不作为命令发送。查找期间若连接断开或进程退出，状态显示在查找栏下方，保留原查询并可继续查找已有输出。

桌面终端 1.1.0 通过 `ITerminalSurface` 的 `StartSearch`、`MoveSearch`、`EndSearch` 和 `SearchStatus` 访问当前引擎的本地查找。后台标签暂停刷新计数。

### 1.1 从其他内置应用打开终端

`RelaxKonOS.AppSDK.IOpenTerminalApplication` 定义了“在指定远程目录中新建终端”的应用契约。内置应用通过
`ApplicationManager.OpenTerminal(workingDirectory)` 调用该契约。运行时先检查兼容性，再将目录转发到已安装包的 `IExternalTerminalApplication.OpenAt`。RemoteExplorer 的“在此处打开终端”菜单优先使用所选文件夹，否则使用当前地址栏目录。

---

## 2. 包与集成方式

### 2.1 NuGet 包

| 包 | 版本 | 用途 |
|----|------|------|
| `RoyalApps.RoyalTerminal.Avalonia` | 0.6.3 | Avalonia 终端控件 `TerminalControl` + 默认会话组合（托管 VT 处理器 + 平台 PTY 工厂），目标 net10.0 |
| `RoyalApps.RoyalTerminal.Terminal.Pty.Platform` | 0.6.3 | Server 端 PTY 工厂（Windows ConPTY / Unix forkpty），Terminal Hub 仅转发数据用 |
| `Avalonia.Controls.WebView` | 12.1.0 | `NativeWebView`，内置浏览器的原生 WebView 外壳（桌面终端已不再使用 WebView） |
| `Microsoft.AspNetCore.SignalR.Client` | 10.0.0 | Client 端 SignalR 连接（`HubConnection`） |

- 中心化包管理：版本声明在 [`Directory.Packages.props`](../../Directory.Packages.props)，csproj 仅 `PackageReference`（不带 Version）。
- `RoyalApps.RoyalTerminal.Avalonia` 传递依赖 `Terminal.Pty.Platform`、`Terminal.Transport.Ssh.Abstractions`、`Terminal.Transport.Ssh.SshNet` 等，Client 端无需单独引用 PTY 平台包（仅 Server 需要）。
- `AddSignalR` 由 `Microsoft.NET.Sdk.Web` 隐式 FrameworkReference 提供，Server 端无需额外 NuGet。
- **不引入** `RoyalApps.RoyalTerminal.Avalonia.App`（自带 MainWindow / 标签 / 标题栏，会与 RelaxKonOS 的 WindowManager 冲突）。
- 引入 `RoyalApps.RoyalTerminal.Terminal.Vt.Ghostty` 0.6.3，并显式引用同版本 Win64、Linux64、OSX 原生资产包，使普通无 RID 的 Debug/IDE 构建也具备原生库。发布时仍指定 RID（例如 `dotnet publish -r win-x64`）筛选目标平台资产。Native 在控件进入布局前检查可用性，缺库时显示启动失败状态。

### 2.2 嵌入而非替换 Shell

`TerminalControl` 作为普通 `UserControl` 内容塞进 `RemoteWindow`，与 Notepad / Settings 同构。但与 Notepad 不同的是，`TerminalControl` **在代码后台创建**（非 XAML），因为需要通过 9 参数构造函数注入自定义传输工厂：

```text
TerminalPackageApp (IExternalRemoteApplication)
    |
    IExternalAppContext.Windows.ShowWindow(...)
    |
    WindowManager.Create → RemoteWindow
    |
    TerminalWorkspaceView → TerminalView
    ├── 会话菜单与状态栏
    └── TerminalHost (Grid)
        └── 宿主通过 SDK 提供 TerminalControl
            └── TerminalTransportFactory = SignalRTransportFactory
```

### 2.3 TerminalControl 构造（9 参数构造函数）

`TerminalControl.TerminalTransportFactory` 是**只读属性**，只能在构造时注入。XAML 声明使用的是无参构造函数（创建默认 `CompositeTerminalTransportFactory`），无法在运行时替换。因此 `TerminalView.axaml.cs` 使用 9 参数构造函数：

```csharp
var control = new TerminalControl(
    new TerminalSessionService(),          // ITerminalSessionService
    new DefaultTerminalInputAdapter(),     // ITerminalInputAdapter
    new DefaultTerminalSelectionService(), // ITerminalSelectionService
    new DefaultTerminalScrollService(),    // ITerminalScrollService
    new DefaultVtProcessorFactory(),       // IVtProcessorFactory
    new DefaultPtyFactory(),               // IPtyFactory (Local Mode 回退用)
    new NullSshCredentialProvider(),       // ISshCredentialProvider (包内置, no-op)
    new KnownHostsSshHostKeyValidator(),   // ISshHostKeyValidator (包内置)
    transportFactory);                     // ITerminalTransportFactory — 我们的 SignalRTransportFactory
```

- 前两行服务与无参构造函数的默认值完全一致（镜像 `TerminalControl()` 源码）。
- `NullSshCredentialProvider` / `KnownHostsSshHostKeyValidator` 来自包传递依赖 `Terminal.Transport.Ssh.SshNet` / `Terminal.Transport.Ssh.Abstractions`，namespace 为 `RoyalTerminal.Terminal.Transport.Ssh` / `.SshNet`。**实际使用的是客户端自己的 provider**：`TerminalSurfaceFactory` 注入 `SshDesktopCredentialProvider`（把服务器中心已建立的 SSH 会话密码喂给传输）与 `KnownHostsSshHostKeyValidator`，供 SSH 直连终端（`SshTransportOptions`）使用；包内置的 `NullSshCredentialProvider` 只在无 SSH 需求的组合里满足构造函数签名。
- 构造后设置 `Focusable = true`、`Columns`、`Rows`、`ScrollbackLimit`、`TerminalFontSize`（原先在 XAML 中设置的属性）。

### 2.4 RoyalTerminal 表面与可选 VT 引擎

桌面终端的**渲染层只有一个引擎**：`BuiltInTerminalSurface`（RoyalTerminal 托管终端控件，进程内渲染，所有平台可用）。早期版本曾把 xterm.js 作为第二个引擎嵌在 `Avalonia.Controls.WebView` 里，现已移除——它需要额外的 WebView 桥、原生子窗口生命周期、重复的渲染/选区/剪贴板行为与随包资产，而 RoyalTerminal 已经提供原生 Avalonia 表面，并在自己的终端抽象后面持有 VT 处理。

**传输层不受影响**：SSH 直连终端（`SshTransportOptions`）、远端 PTY（`SignalRTransportOptions`）与未登录时的本地回退（`PtyTransportOptions`）共用同一套 `ITerminalTransport`。

#### 2.4.1 分层

```text
DesktopDeviceOptions.TerminalVtEngine          Auto / Managed / Native（设备本地）
    ↓
TerminalSurfaceFactory (每个标签页一个)         造 ITerminalSurface，并持有共用的 SignalRTransportFactory
    ↓
ITerminalSurface                                BuiltInTerminalSurface（桌面唯一实现）
```

`TerminalSurfaceFactory.Create(VtProcessorPreference)` 接收 VT 偏好，`BuiltInTerminalSurface` 将其传给 `TerminalControl.VtProcessorPreference`，并显式向默认工厂注册 `GhosttyVtProcessorProvider`。`ITerminalSurface` 仍然保留，用来把会话生命周期与 Avalonia 宿主分开，也为将来其它客户端的专用前端留出接缝。

`ConnectingTerminalSessionService` 在异步传输连接期间也保护 VT 生命周期。RoyalTerminal 0.6.3 在传输完成连接前已经绑定输入模式源，若此时仍按空闲状态处理布局或历史设置，会释放输入源引用的 Ghostty 处理器。连接中的会话因此也报告为活动，阻止空闲处理器重建；连接完成、失败或取消后恢复实际传输状态。回归测试使用延迟连接，在连接期间改变网格及历史设置，再验证按键按下与释放。

#### 2.4.2 遗留 `backend` 字段

`TerminalSettingsDto.backend` 保留，因为它已经写进工作区注册表文档，服务端 `PUT` 阶段仍接受遗留 token（大小写与首尾空白不敏感）：

| 存储值 | `RequestedBackend`（协议侧读取） | 桌面行为 |
|--------|-----------------------------------|----------|
| `builtin` / 字段缺失 / JSON `null` | `builtin` | 内置引擎，无提示 |
| `xterm`（大小写与首尾空白不敏感） | `xterm` | 内置引擎，**不给用户任何错误提示** |
| 未知 token（如 `xterm-wasm`） | `builtin` | 服务端 `PUT` 拒绝（400）；读取侧降级为内置 |

`TerminalSettingsDto.RequestedBackend` 只做**规范化**（未知/缺失 → `builtin`，遗留 `xterm` 原样保留），它表达"文档请求了什么"，不代表桌面会换引擎：桌面客户端根本不消费这个值。迁移靠写入侧——`TerminalViewModel.UpdateAppearance` 在保存外观时把 `backend` 覆写为 `builtin`，因此遗留文档会随用户第一次改字体/配色自然迁移；读取阶段不写回、不报错、不提示。

#### 2.4.3 外观变更不碰会话

改字体/字号/配色只走 `ITerminalSurface.ApplyAppearance`：不重建表面、不重连传输、不重启 PTY。VT 偏好仅影响新建终端，不重建当前表面或 PTY。这与"断开保留会话"语义（§4.2.1）一致：渲染引擎是会话的呈现方式，不是会话本身。

#### 2.4.4 协议与设置界面

- GET `/api/v1.0/workspaces/{id}/terminal-settings` 返回 `{value, revision, persistedRevision}`。PUT 提交 `{value, expectedRevision}`，成功返回同型快照。未知后端、非法值或负修订返回 400，缺少修订返回 428。终端外观与注册表字段共用 Workspace\\Terminal 根，任一侧的过期写入返回 409。
- 桌面 SDK 公开当前外观修订。只有实际读取的默认值可用修订 0 创建。连续编辑使用上次成功回执的修订，失败保留本地外观和原修订，重试不能绕过冲突。重新打开并加载最新外观后可重新编辑。
- 注册表 `Workspace\Terminal\backend` 仍由 `RegistryConfigurationFields` 呈现为枚举下拉（取值来自 `TerminalBackends.All`），默认值 `builtin`；管理员改它不会让桌面换引擎，只影响文档里的记录值。
- 终端设置提供字体、字号、配色及 VT 引擎下拉。VT 引擎为设备级 `TerminalVtEngine`，与 Workspace `backend` 字段独立；SSH 桌面使用自己的 device.json。默认 Auto：优先 Ghostty，加载不可用或创建失败时使用 Managed；Managed 强制 C# 处理器；Native 强制 Ghostty，不可用时报错。选择对新建终端生效，当前会话保持运行。

---

## 3. 架构：Remote Mode（SignalR）

### 3.1 数据流

```text
┌───────────── Client (RelaxKonOS.Client) ─────────────┐    ┌──────── Server (RelaxKonOS.Server) ────────┐
│                                                    │    │                                          │
│  TerminalControl                                   │    │  TerminalHub (Hub<ITerminalHubClient>)   │
│    ├── VT 处理器 (托管, client-side)               │    │    └── TerminalSessionManager (Singleton)│
│    ├── Skia 渲染                                   │    │         └── TerminalSession              │
│    └── TerminalTransportFactory                    │    │              └── IPty (ConPTY/forkpty)   │
│         └── SignalRTransportFactory                │    │  Start(req,sid)→ GetOrCreate+Attach      │
│              └── SignalRTerminalTransport          │    │                  （回放 1MB 缓冲快照）      │
│                   ├── HubConnection                │◄───┤  Input(data)  → session.Pty.Write(data) │
│                   │   OnOutput(byte[])  ◄──────────┤────┤  Resize(c,r)  → session.Pty.Resize(c,r) │
│                   │   OnProcessExited(int) ◄───────┤────┤  pty.DataReceived→缓冲+Clients.Caller   │
│                   │   Start(Input/Resize) ────────►│────┤  CloseSession(sid)→ manager.Remove (终止)│
│                   │   KillAsync→CloseSession(sid)─►│────┤  ListSessions()→ ListForUser           │
│                   │   StopAsync (不杀, 仅关连接)    │    │  OnDisconnected→ Detach (保留 PTY)      │
│                   │   [JWT via AccessTokenProvider]│    │                                          │
│                   └── DataReceived/ProcessExited   │    │  IUserTerminalPtyFactory                    │
│                        (事件, 传给 TerminalControl)  │    │  IUserIdProvider (sub claim)            │
└────────────────────────────────────────────────────┘    └──────────────────────────────────────────┘
```

**核心设计：服务端是 PTY 仅转发数据 + 持久会话**。Server 端持有 PTY（与 Hub 连接解耦），只做：附加/创建会话、转发输入字节、回传输出字节（+1MB 环形缓冲供恢复）、手动终止、列表。VT 解析（标题/响铃/光标/颜色/滚动）全部在客户端的 `TerminalControl` 内完成。连接断开**不**杀 PTY，仅 detach；再次登录 `Start(Attach)` 回放缓冲快照重现历史。

### 3.2 Protocol 契约层

`Shared/RelaxKonOS.Protocol/Hubs/` 下定义了 Terminal Hub 的完整契约（零 PackageReference，DTO 用 sealed record + `[property: JsonPropertyName]`）：

| 文件 | 职责 |
|------|------|
| `ITerminalHubClient.cs` | server→client 接口：`OnOutput(byte[])`、`OnProcessExited(int)`。Server 端 `Hub<ITerminalHubClient>` 获编译期校验；Client 端 `HubConnection.On<T>` 注册回调 |
| `TerminalHubEvents.cs` | server→client 事件名常量（`nameof(ITerminalHubClient.OnOutput)` 等），Client 端 `HubConnection.On` 用 |
| `TerminalHubMethods.cs` | client→server invoke 方法名常量（`Start`/`Input`/`Resize`/`CloseSession`/`ListSessions`） |
| `StartTerminalRequest.cs` | 启动终端请求 DTO（columns/rows/widthPixels/heightPixels/shell/workingDirectory） |

> **方法名对齐**：Server Hub 方法名必须与 `TerminalHubMethods` 常量完全一致。`Start` 方法在 Hub 上命名为 `Start`（非 `StartTerminal`），因为客户端 `InvokeAsync(TerminalHubMethods.Start)` 发送的是 `"Start"`。

### 3.3 传输层实现（Client 端）

| 文件 | 职责 |
|------|------|
| `SignalRTransportOptions.cs` | `ITerminalTransportOptions` 实现：HubUrl、Dimensions、TokenProvider/AccessToken、Shell/WorkingDirectory |
| `SignalRTerminalTransport.cs` | `ITerminalTransport` 实现：`HubConnection` 生命周期管理，桥接 `OnOutput`→`DataReceived`、`OnProcessExited`→`ProcessExited` |
| `SignalRTransportFactory.cs` | `ITerminalTransportFactory` 实现：对 `SignalRTransportOptions` 返回 SignalR 传输，其余（如 `PtyTransportOptions`）委托内部 `CompositeTerminalTransportFactory`（含 `PtyTerminalTransportProvider`，Local Mode 回退用） |

**`SignalRTransportFactory` 是自包含的**：在构造时创建内部 `CompositeTerminalTransportFactory([PtyTerminalTransportProvider()])`，无需从 `TerminalControl` 读取默认工厂。持有最近创建的 `SignalRTerminalTransport` 引用，供 `StopActiveAsync()` 主动关闭连接。

### 3.4 认证

SignalR 连接通过 `AccessTokenProvider` 携带 JWT：

```csharp
http.AccessTokenProvider = () =>
    Task.FromResult<string?>(opts.TokenProvider?.Invoke() ?? opts.AccessToken);
```

- `TokenProvider` 是 `Func<string?>`，每次连接/重连时调用以获取最新 token（从 `IAuthSession.Tokens.AccessToken` 读取）。
- Server 端 `TerminalHub` 标注 `[Authorize]`，JWT 验证由 `JwtBearer` 中间件处理（与 auth 端点同密钥/签发者）。
- 未认证时（`IAuthSession.State != Authenticated`），VM 回退到 `PtyTransportOptions`（Local Mode），不发起 SignalR 连接。

---

## 4. Server 端：TerminalHub

### 4.1 Hub 实现（持久会话哑中继）

`RelaxKonOS.Server/Hubs/TerminalHub.cs`：PTY 由 `TerminalSessionManager` 持有，与 Hub 连接解耦。

- **`Start(StartTerminalRequest req, string? sessionId = null)` → `AttachTerminalResponse`**：`manager.GetOrCreate(UserIdentifier, sessionId, req)` —— sessionId 命中且属于当前用户且未退出则**附加**（先回放缓冲快照），否则**新建** PTY 会话；`Context.Items["sid"]=sessionId`。返回 `{SessionId, Created}`。
- **`Input(byte[])`**：取 `Context.Items["sid"]` 对应会话 → `pty.Write(data)`。
- **`Resize(int, int, int, int)`**：对应会话 → `pty.Resize(cols, rows, ...)`。
- **`CloseSession(string sessionId)`**：按会话 ID `manager.Remove(sessionId)` —— **手动终止**（杀 PTY 并从注册表移除）。会话 ID 来自客户端，故方法内先核对 `session.UserId == UserIdentifier`，不匹配即报 `terminal.session_not_found`；关闭的若正是当前附加会话，同时清掉 `Context.Items["sid"]`（该连接此后 `Input`/`Resize` 为空操作）。对应桌面端"断开"按钮 / 关闭终端窗口，也是移动端会话条逐个关闭与"关闭其它会话"的唯一入口。
- **`ListSessions()`**：`manager.ListForUser(UserIdentifier)` —— 返回当前用户的全部终端会话摘要（多实例）。
- **`OnDisconnectedAsync(Exception?)`**：`session.Detach(Context.ConnectionId)` —— **仅 detach 当前连接，不终止 PTY**。网络掉线 / 桌面关闭 / 进程退出均走此路径，PTY 存活供再次登录恢复。

### 4.2 持久会话与环形缓冲

- `RelaxKonOS.Server.Terminal.TerminalSession`：持有 `IPty` + 1MB 环形缓冲（移植自参考项目 `visual-windows-server-master`）。`IPty.DataReceived` 始终把输出追加进缓冲（哪怕无人连接，ConPTY 读线程持续排空管道，shell 不阻塞），并在有附加连接时经 `IHubContext<TerminalHub, ITerminalHubClient>` 转发原始字节。`Attach` 时先把 `GetBufferSnapshot()` 经 `OnOutput` 回放 → 客户端重现历史输出。
- `RelaxKonOS.Server.Terminal.TerminalSessionManager`（Singleton）：`ConcurrentDictionary<string, TerminalSession>` 按 sessionId 索引、按 UserId 归属。`GetOrCreate` / `ListForUser` / `Remove`。子进程退出经 `ProcessExited` 回调自动出字典。
- `RelaxKonOS.Server.Terminal.TerminalUserIdProvider`（`IUserIdProvider`）：以 JWT `sub` claim 作为 `Context.UserIdentifier`，供按用户过滤。
- `IUserTerminalPtyFactory`（`PlatformPtyFactory`）根据已认证的连接身份、模式和后端选择本地或 Helper。模块只提供底层 `IPtyFactory`。
- 默认 shell：Windows `powershell`，Linux `bash`；环境继承宿主进程 + `TERM=xterm-256color`；工作目录未指定时用 `UserProfile`。

### 4.2.1 断开语义

SignalR 连接关闭时，IExternalTerminalSession.Disconnected 通知所属标签页。标签页保留输出供选择和复制，禁用粘贴。传输在附加成功后才接受输入和尺寸更新，连接失效、进程退出或开始关闭后丢弃迟到输入。断线不代表远程进程已经退出。

终端外观修改立即预览。工作区写入按顺序执行，等待期间保留最新选择。写入失败时可在设置中重试。没有工作区存储的会话只更改当前标签页的外观。

| 客户端动作 | 客户端调用 | 服务端结果 | PTY |
|------------|-----------|-----------|-----|
| 关闭终端窗口（`Detach`，`IAuthSession.State` 仍 Authenticated） | `KillActiveAsync` → hub `Close` | `manager.Remove` | **终止** |
| "断开"按钮 | `KillActiveAsync` → hub `Close` | `manager.Remove` | **终止** |
| 切换会话 / 新建（`StopActiveAsync`，不调 Close） | `conn.StopAsync` | `OnDisconnected` → `Detach` | **存活** |
| 桌面关闭/登出（`LogoutAsync` 先把 State 置 Unauthenticated，再关窗 → `Detach` 走非 kill 分支） | `conn.StopAsync` | `OnDisconnected` → `Detach` | **存活** |
| 网络掉线 / 进程退出 / 崩溃 | （无 Close 调用） | `OnDisconnected` → `Detach` | **存活** |

> 关窗与桌面关闭的判据：`MainWindow.DisconnectAsync` 在 `Close()` 前先 `IAuthSession.LogoutAsync`（State→Unauthenticated）。`TerminalViewModel.Detach` 据此判断：`State == Authenticated` 表示仅关了终端窗口 → 杀；否则保留。

### 4.3 Server 注册

[TerminalModule](../../RelaxKonOS.Server/Startup/Modules/TerminalModule.cs) 注入模块的本地 PTY 工厂，注册 `IUserTerminalPtyFactory` 和会话管理器，映射 `/hubs/terminals`，认证过期时关闭连接。[WorkspaceServiceRegistration](../../RelaxKonOS.Server/Startup/WorkspaceServiceRegistration.cs) 注册 SignalR 和用户标识提供器。

`Start` 和 `StartAdministrator` 从 `HubCallerContext.User` 解析执行身份并与用户标识核对，向工厂显式传入 `UserExecutionContext`。长轮询分发可能晚于初始请求结束，创建 PTY 不读取环境中的 HTTP 请求。重新附加、读取列表、关闭会话时再次核对执行者，保留管理员权限检查。

`MaximumReceiveMessageSize = null` 解除 SignalR 默认 32KB 消息上限，允许大块 PTY 输出（如 `cat` 大文件）与 1MB 缓冲快照单帧传输。

**JWT over SignalR**：`AddJwtBearer` 的 `Events.OnMessageReceived` 对 `/hubs/terminals` 路径从查询串 `access_token` 读取 token 注入 `context.Token`（.NET 客户端走 Authorization 头，query 兜底；修复 WebSocket 升级 401）。

### 4.4 恢复与多实例

- **恢复**：桌面 Window host 就绪后，`DesktopRestoreOrchestrator` 依次运行恢复参与者。`TerminalDesktopRestoreParticipant` 仅拉取该用户的存活会话；有会话才为各会话创建窗口并通过 `Start(Attach)` 回放 1MB 缓冲快照，无会话或服务不可达时不创建新终端。客户端随后由 `TerminalControl` 渲染历史输出，可继续输入。
- **多实例**：每用户可有多个终端会话（sessionId 索引）。进程内 `TerminalViewModel.OpenSessions`（静态 `ConcurrentDictionary`）记录本进程已开 sessionId，避免两个窗口附加同一会话。同一窗口支持多个独立会话标签：通过加号、标签列表底部的“新建标签页”或 Ctrl+Shift+T 新建；Ctrl+Tab / Ctrl+Shift+Tab 切换；关闭按钮或 Ctrl+Shift+W 关闭当前标签。切换仅改变可见控件，连接和滚动历史保留；关闭活跃标签需确认，只结束该标签的 PTY。关闭整个窗口确认后结束其中所有会话。桌面恢复仍为每个存活 PTY 创建独立窗口，不恢复成一个多标签窗口。

---

## 5. 会话生命周期

| 时机 | 触发 | 动作 |
|------|------|------|
| 控件 Loaded | `TerminalView.OnLoaded` | `vm.AttachAsync` → 订阅事件 → `StartSessionAsync(initial:true)`：拉取会话列表 → 自动恢复或新建 |
| 关闭终端窗口 | `TerminalView.OnUnloaded` | `vm.Detach()`：若 `State==Authenticated` → `KillActiveAsync`（杀 PTY）；否则 `StopActiveAsync`（保留 PTY）→ `terminal.StopPty()` |
| 桌面关闭/登出 | `MainWindow.DisconnectAsync` | 先 `LogoutAsync`（State→Unauthenticated）→ `Close()` → 各终端 `Detach` 走非 kill 分支（PTY 存活） |
| 网络掉线/进程退出 | — | 客户端无 Close 调用；服务端 `OnDisconnected` → `Detach`（PTY 存活） |
| 进程退出 | `TerminalControl.ProcessExited` | 更新状态栏、置 `HasExited`；服务端会话自动出字典 |
| 切换会话 | `SwitchSessionCommand` | `StopActiveAsync`（不杀）→ `StartSessionAsync(sessionId)` |
| 新建 | `NewTerminalCommand` | `StopActiveAsync`（不杀）→ `StartSessionAsync(null)` |
| 断开按钮 | `DisconnectCommand` | `KillActiveAsync`（杀）→ 从本地列表移除 |
| Restart 按钮 | `RestartCommand` | `KillActiveAsync`（杀旧）→ `StartSessionAsync(null)` |
| Clear 按钮 | `ClearCommand` | `terminal.ClearScrollback()` |
| 窗口 resize | `TerminalControl` 内部自动同步 | transport `Resize()` → SignalR `Resize` → `pty.Resize()` |

### 5.1 模式选择（TerminalViewModel.StartSessionAsync）

```csharp
if (_session is { State: AuthSessionState.Authenticated, ServerUrl: { } url, Tokens: { } })
{
    // Remote Mode: 先拉取会话列表，自动恢复或新建
    var listOpts = BuildRemoteOptions(url, dimensions, sessionId: null);
    Sessions = (await TerminalHubConnection.ListSessionsAsync(listOpts)).ToArray();
    var resumeId = initial ? Sessions.Where(s => !s.HasExited && !_openSessions.ContainsKey(s.SessionId))
                                     .OrderByDescending(s => s.CreatedAt).FirstOrDefault()?.SessionId : sessionId;
    options = BuildRemoteOptions(url, dimensions, resumeId);  // SignalRTransportOptions，含 SessionId
}
else
{
    // Local Mode fallback: local PTY via inner composite factory
    options = new PtyTransportOptions(
        Command: null,
        WorkingDirectory: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment: null,
        Dimensions: dimensions);
}
```

### 5.2 关键 RoyalTerminal API

| 成员 | 说明 |
|------|------|
| `TerminalControl` 9-param ctor | 注入自定义 `ITerminalTransportFactory`（`TerminalTransportFactory` 只读） |
| `TerminalControl.StartSessionAsync(ITerminalTransportOptions, CancellationToken)` | 会话入口，路由到传输工厂 |
| `TerminalControl.StopPty()` | 停止 PTY / 关闭传输（清理用） |
| `TerminalControl.ClearScrollback()` | 清滚动历史 |
| `TerminalControl.ProcessExited` | `EventHandler<int>`，int = 退出码 |
| `TerminalControl.TitleChanged` | `EventHandler<string>`，shell OSC 0/2 标题 |
| `ITerminalTransport` | 传输抽象：`StartAsync`/`SendInput`/`Resize`/`StopAsync` + `DataReceived`/`ProcessExited` 事件 |
| `ITerminalTransportFactory.Create(ITerminalTransportOptions)` | 按 options 类型选择传输 |
| `PtyTransportOptions(Command, WorkingDirectory, Environment, Dimensions)` | Local Mode 选项 |
| `TerminalSessionDimensions(Columns, Rows, WidthPixels, HeightPixels)` | 初始网格尺寸 |

---

## 6. 输入焦点修复

`TerminalControl.Focusable` 默认为 `false`，导致控件无法获取键盘焦点、无法输入。修复方案：

1. **XAML → code-behind**：构造 `TerminalControl` 后设置 `control.Focusable = true`。
2. **初始聚焦**：`TerminalView.OnLoaded` 中 `FocusTerminal()`。
3. **点击重聚焦**：`TerminalControl.PointerPressed` → `Dispatcher.UIThread.Post(FocusTerminal)`（延迟到冒泡事件之后，避免 `RemoteWindow` 的 `WindowManager.Focus` 抢回焦点）。

> `RemoteWindow` 在每次 pointer press 时通过 `WindowManager.Focus` → `window.View.Focus()` 将自身置于最前。若不延迟聚焦，键盘焦点会落在 `RemoteWindow` 而非 `TerminalControl`。

---

## 7. 文件清单

### Client 端

| 文件 | 职责 |
|------|------|
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalApp.cs` | `RemoteApplicationBase` 实现，Manifest + `Activate` 开窗，注入 `IAuthSession`；窗口激活/失焦/边界交互时联动原生表面可见性 |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalView.axaml` | UserControl：会话菜单 Button + `MenuFlyout`（打开管理员终端 / 终端设置 / 环境设置）+ 多标签工作区 + `TerminalHost` |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalView.axaml.cs` | 持有 `TerminalSurfaceFactory`；把 `TerminalViewModel.Surface.View` 挂进 `TerminalHost`；原生表面可见性、右键菜单与会话菜单让位逻辑 |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalWorkspaceView.axaml`(.cs) | 标签条（加号 / Ctrl+Shift+T、Ctrl+Tab 切换、关闭确认）+ 每个标签一个 `TerminalView`；`SetNativeSurfacesVisible` 统一隐藏非激活标签的原生表面 |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalViewModel.cs` | 会话状态、列表+恢复、断开语义、外观应用（引擎固定为内置） |
| `Client/RelaxKonOS.Client/Apps/Terminal/ITerminalSurface.cs` | 渲染表面抽象（`View` / `StartSessionAsync` / 外观 / 标签 / `SetNativeVisible` / 剪贴板） |
| `Client/RelaxKonOS.Client/Apps/Terminal/BuiltInTerminalSurface.cs` | 内置引擎表面：code-behind 创建 `TerminalControl`（9-param ctor）+ 焦点/配色/清屏/剪贴板 |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalSurfaceFactory.cs` | 每个标签一个：共用 `SignalRTransportFactory` + 造内置表面 + 页内菜单本地化标签 |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalAppearance.cs` | 外观解析（字体族回退、CSS 字体栈） |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalSettingsView.axaml` | 终端设置对话框：字体/字号/配色 |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalSettingsClient.cs` / `ITerminalSettingsClient.cs` | `GET`/`PUT /api/v1.0/workspaces/{id}/terminal-settings` 客户端 |
| `Client/RelaxKonOS.Client/Apps/Terminal/SignalRTransportOptions.cs` | SignalR 传输选项 DTO（含 `SessionId`） |
| `Client/RelaxKonOS.Client/Apps/Terminal/SignalRTerminalTransport.cs` | `ITerminalTransport` 的 SignalR 实现（`StartAsync` 附加、`StopAsync` 不杀、`KillAsync` 杀、`ListSessionsAsync`） |
| `Client/RelaxKonOS.Client/Apps/Terminal/SignalRTransportFactory.cs` | 传输工厂：SignalR + SSH + 本地 PTY 回退；`StopActiveAsync`/`KillActiveAsync`/`CurrentSessionId` |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalHubConnection.cs` | 构建 `HubConnection` + 一次性连接拉取 `ListSessions` |
| `Client/RelaxKonOS.Client/Apps/Terminal/TerminalDesktopRestoreParticipant.cs` | 桌面恢复参与者（按会话补窗口） |

### Server 端

| 文件 | 职责 |
|------|------|
| `RelaxKonOS.Server/Hubs/TerminalHub.cs` | 持久会话 Hub（Start=attach/create, Input, Resize, CloseSession=kill by id, ListSessions, OnDisconnected=detach） |
| `RelaxKonOS.Server/Terminal/TerminalSession.cs` | PTY + 1MB 环形缓冲 + attach/detach/kill |
| `RelaxKonOS.Server/Terminal/TerminalSessionManager.cs` | Singleton 注册表（sessionId 索引、userId 过滤） |
| `RelaxKonOS.Server/Terminal/TerminalUserIdProvider.cs` | `IUserIdProvider`（JWT sub claim） |
| `RelaxKonOS.Server/Terminal/ConPty.cs` / `PlatformPtyFactory.cs` | Windows ConPTY / Unix forkpty 工厂 |
| `RelaxKonOS.Server/Startup/Modules/TerminalModule.cs` 与 `WorkspaceServiceRegistration.cs` | 注册 `IUserTerminalPtyFactory`/Manager/`IUserIdProvider` + `AddSignalR` + JwtBearer `OnMessageReceived` + `MapHub<TerminalHub>` |

### Protocol 契约层

| 文件 | 职责 |
|------|------|
| `Shared/RelaxKonOS.Protocol/Hubs/ITerminalHubClient.cs` | server→client 接口 |
| `Shared/RelaxKonOS.Protocol/Hubs/TerminalHubEvents.cs` | server→client 事件名常量 |
| `Shared/RelaxKonOS.Protocol/Hubs/TerminalHubMethods.cs` | client→server 方法名常量（Start/Input/Resize/CloseSession/ListSessions） |
| `Shared/RelaxKonOS.Protocol/Hubs/StartTerminalRequest.cs` | 启动请求 DTO |
| `Shared/RelaxKonOS.Protocol/Hubs/AttachTerminalResponse.cs` | `Start` 返回值（SessionId + Created） |
| `Shared/RelaxKonOS.Protocol/Hubs/TerminalSessionInfo.cs` | 会话摘要 DTO（ListSessions 用） |

### 包管理

| 文件 | 职责 |
|------|------|
| `Directory.Packages.props` | `RoyalApps.RoyalTerminal.Avalonia` / `.Terminal.Pty.Platform` / `Microsoft.AspNetCore.SignalR.Client` 版本声明 |
| `Client/RelaxKonOS.Client/RelaxKonOS.Client.csproj` | Client 引用 `RoyalApps.RoyalTerminal.Avalonia` + `Microsoft.AspNetCore.SignalR.Client` |
| `RelaxKonOS.Server/RelaxKonOS.Server.csproj` | Server 引用 `RoyalApps.RoyalTerminal.Terminal.Pty.Platform` |

---

## 8. AI Agent 规则

实现与维护终端模块时必须遵守：

- **Remote Mode 是默认模式**：认证后（`IAuthSession.State == Authenticated`）自动走 SignalR 远端 PTY。Local Mode 仅作未登录时的 dev 回退，不得作为正式运行模式。
- **传输用 SignalR，禁止裸 WebSocket**：RoyalTerminal 传输抽象（`ITerminalTransport`）是传输方式无关的，本项目选择 SignalR（JWT + 强类型 Hub + 一次性连接拉取列表）。禁止为终端单独引入裸 WebSocket 端点。**不启用 `WithAutomaticReconnect`**（自动重连后服务端不会自动重新附加会话，进入半附加状态）；恢复路径是"再次登录打开终端"→重新 `Start(Attach)`→服务端回放缓冲快照。
- **`TerminalControl` 在 code-behind 创建（9-param ctor）**：`TerminalTransportFactory` 是只读属性，只能通过构造函数注入 `SignalRTransportFactory`。禁止在 XAML 中声明 `TerminalControl` 后尝试运行时替换传输工厂。
- **服务端是 PTY 仅转发数据 + 持久会话**：`TerminalHub` 只做附加/输入/输出/退出/尺寸/手动终止/列表，**不做 VT 解析**。PTY 由 `TerminalSessionManager` 持有，与 Hub 连接解耦。VT 渲染（标题/响铃/光标/颜色）全部在客户端 `TerminalControl` 完成。服务端不得引入 VT 处理器。
- **Hub 方法名必须与 `TerminalHubMethods` 常量一致**：Server Hub 方法 `Start`/`Input`/`Resize`/`CloseSession`/`ListSessions` 必须与 `TerminalHubMethods` 中的常量值（`nameof`）完全匹配，否则 SignalR 运行时找不到方法。
- **关闭会话必须校验归属**：`CloseSession` 的 sessionId 由客户端给出，因此必须先确认 `session.UserId == Context.UserIdentifier` 再 `manager.Remove`；只按 ID 删除会让任何已认证用户靠猜 ID 杀掉别人的 PTY。
- **连接断开仅 detach，保留 PTY**：`TerminalHub.OnDisconnectedAsync` 必须调用 `session.Detach(Context.ConnectionId)`，**禁止**在断开时杀 PTY。只有显式 `CloseSession`（客户端"断开"按钮 / 关闭终端窗口 / 移动端会话条的关闭）才 `manager.Remove` 杀 PTY。这是"再次登录恢复原桌面"的前提。
- **断开语义判据**：客户端 `TerminalViewModel.Detach` 按 `IAuthSession.State` 判断——`Authenticated` 表示仅关了终端窗口 → `KillActiveAsync`（杀）；`Unauthenticated`（桌面登出/关闭中）→ `StopActiveAsync`（保留）。网络掉线/崩溃不触发 `Detach`，服务端 `OnDisconnected` 保留 PTY。
- **JWT 鉴权 + query 兜底**：`TerminalHub` 标注 `[Authorize]`；Client 端通过 `AccessTokenProvider` 从 `IAuthSession.Tokens.AccessToken` 取 token；Server `AddJwtBearer` 的 `OnMessageReceived` 对 `/hubs/terminals` 从查询串 `access_token` 读 token（修复 WebSocket 升级 401）。禁止未认证连接。
- **按用户索引会话**：`TerminalUserIdProvider`（`IUserIdProvider`）以 JWT `sub` claim 作 `Context.UserIdentifier`；会话按 sessionId 索引、按 userId 归属过滤。多实例。
- **嵌入 `TerminalControl`，禁止引入 `RoyalApps.RoyalTerminal.Avalonia.App`**：RelaxKonOS 自有 WindowManager / RemoteWindow / Taskbar，不能被 RoyalTerminal 的外壳接管。
- **焦点修复不可移除**：`TerminalControl.Focusable = true`（code-behind 设置）+ `PointerPressed` 延迟聚焦是输入正常的前提。`RemoteWindow` 的 `WindowManager.Focus` 会抢回焦点，必须用 `Dispatcher.UIThread.Post` 延迟。
- **会话清理走 View 的 `OnUnloaded`**：SDK 无 `Deactivate` 钩子；`RemoteWindow` 关闭 → 控件离开视觉树 → `Detach()` → 按断开语义 `KillActiveAsync`/`StopActiveAsync` + `StopPty()`。
- **桌面渲染引擎只有一个**：`BuiltInTerminalSurface`（RoyalTerminal）是唯一实现，`TerminalSurfaceFactory.Create()` 不接受引擎参数。**禁止**为终端再引入第二条渲染路径（WebView / 网页前端 / 原生子窗口）——需要网页前端时它属于 Web 客户端，不属于 Avalonia 桌面客户端。
- **会话建立路径只有一条**：所有终端（SSH 直连、远端 PTY、未登录本地回退）共用同一套 `ITerminalTransport`（`SignalRTransportFactory` → SignalR / SSH / 本地 PTY）；渲染层不得自行决定会话怎么建立。
- **`backend` 字段是遗留记录，不是行为开关**：桌面客户端不消费 `TerminalSettingsDto.RequestedBackend`——无论文档请求哪个 token 都渲染内置引擎。`RequestedBackend` 只做规范化（缺失/`null`/未知 → `builtin`，遗留 `xterm` 原样保留）；服务端在 `PUT` 阶段仍拒绝未知 token（400），读取阶段不报错、不提示。桌面只在下一次外观写入时把该字段覆写为 `builtin`。
- **删除引擎选择要同步三处**：`TerminalViewModel`（不得再暴露 `Backend` / `BackendNotice` / `IsXtermBackend*`）、三语 `terminal.json`（`terminal.backend*` 文案键已删除，`Tools/verify-localization.py` 强校验键集相等）、`THIRD_PARTY_NOTICES.md`（xterm.js 资产条目已移除）。新增 token 时仍要同步 `TerminalBackends`（协议）与注册表下拉（`RegistryConfigurationFields`）。
- **原生 Ghostty VT**：使用 NuGet 随包资产，支持普通 Debug 构建；发布指定 RID。无需安装 Ghostty 应用。
- **程序集名是 `RoyalTerminal.Avalonia`**（非 NuGet 包 id `RoyalApps.RoyalTerminal.Avalonia`）；`NullSshCredentialProvider` 在 `RoyalTerminal.Terminal.Transport.Ssh.SshNet` namespace，`KnownHostsSshHostKeyValidator` 在 `RoyalTerminal.Terminal.Transport.Ssh` namespace（abstractions 程序集，传递依赖可用）。

终端工具栏使用“终端”文字和下拉箭头作为菜单入口，集中提供复制、粘贴、全选、清屏及设置操作；复制随当前选区启用，关闭菜单后回到终端焦点。工具栏显示会话状态，完整 shell 标题通过悬停查看；标签中的可执行文件绝对路径缩短为文件名，其他 shell 标题保持原样，管理员标签仍保留标记。

终端注册表支持 Workspace 范围的 scrollbackLines（0–100000）、cursorStyle（block/underline/bar）、cursorBlink（布尔）；Device 范围的 paddingTop/paddingBottom/paddingHorizontal（0–32）位于 `Device\Client\Terminal`。内置和 xterm.js 引擎均应用历史与光标偏好，布局边距影响实际行列计算。当前客户端保存后即时更新打开的终端，不重启 PTY；外部写入默认通过共享设置连接的变更通知按需同步，额外标签复用配置缓存；定时兜底与手动模式由客户端设备的 Synchronization 配置决定。


### Server资源基线（2026-11-05）

当前Terminal会话/PTY、Linux独占worker及shell的分项成本与限制见[MB-01A报告](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)与[全模块资源清单](../architecture/RelaxKonOS.ServerModuleResources.Inventory.md)。完整宿主启动/闲时与局部业务夹具分开记录；MB-01整体仍开放，不据对象释放、进程关闭或ALC检查声称生产内存下降。

2026-11-06 完整宿主使用 WebSocket 实测同一 Terminal 会话在断开后通过新连接附回、回放输出并关闭。Windows Personal 与 Linux User Mode 的结果，以及 Linux System 模式失败的退出回执见[MB-01B 报告](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

### 宿主异常与安装 Helper 验收（2026-11-06）

- Windows 安装 Helper 在启动应答写入失败时仍等待 ConPTY 完整清理。输出故障唤醒控制读取，控制断开、输出积压超限或服务取消会取消实际管道输出，清理会等待输出任务结束。PTY 排空后给仍在读取的对端最多 10 秒接收剩余输出和退出帧。取消或超时不会生成成功确认，Server 收不到退出确认时保留未知责任。
- Linux 本地执行在启动传输进程前拒绝缺失的 shell。启动请求写入前先登记响应读取、错误流读取与进程等待任务。控制管道写入失败仍由原响应任务检查退出证明，EOF 单独不能解除责任。
- `RelaxKonOS.Server.Tests --terminal-crash-only` 使用非提权本地夹具，先完成真实 PTY 输入输出，再仅终止持有 PTY 的父进程，独立验证已捕获的根、子与孙进程。Windows 本地和 Ubuntu 测试机均通过。Linux 还观察到独占 worker 退出与树内后代被回收。独占 worker 自身被强制终止仍待验收。
- 安装验收使用隔离 Windows 测试宿主上的当前 Server/Helper，由管理员按正式安装流程配置服务，使用正常账户运行 `RelaxKonOS.Server.Tests --installed-windows-terminal <https-url> <account>`，密码由隐藏交互或标准输入读取。验证缺失目录的启动拒绝、会话列表、随后成功启动，以及既有身份、输入输出、并发、退出与重连检查。崩溃矩阵需要在同一隔离环境分别中断 Server 与 Helper，先捕获本轮树的确切进程实例，再核对全部后代、恢复服务并重测。若无法确认清理，保留当轮故障证据，仅清理可核验属于夹具的实例。
- `--installed-windows-terminal-crash <url> <account>` 通过实际 Hub 和 PTY 往返取得测试 shell、子进程与孙进程的 PID。标记由孙进程写入 PTY。外部管理员须先核对两级父子关系及三个进程的启动时刻，再仅终止目标服务进程，独立核对原进程实例全部离场。仅收到传输结束或退出事件时仍缺少树证明。夹具进程有自然退出上限，观测超时保留未知责任。
- 在 Windows 测试机的既有正式安装上，Server 以 LocalService、Helper 以 LocalSystem 执行，两者版本均为 `1.0.0+c58de8e9`。分别仅终止 Server 和仅终止 Helper，两组均观察到实际 PTY 输入输出、原 shell 与子进程退出及传输结束。恢复后重新通过缺失目录启动拒绝、真实输入输出、普通和管理员身份、并发、退出及重连检查。服务还原为 Server 停止、Helper 运行。使用了本轮测试制品，未替换测试机的安装程序。此夹具只生成一层后代，未覆盖任意拓扑或证明当前制品的正式安装崩溃矩阵。

三层拓扑续核使用同一已有正式安装。分别仅终止 Server 和 Helper，两组均从实际 PTY 输出取得根 shell、子和孙进程，故障前经系统查询核对两级父子关系及启动时刻，故障后独立确认三个原进程实例消失。Helper 组随后完整通过恢复检查。Server 组首次恢复检查在最终关闭会话时遇到 SSH 转发断开，独立恢复复测完整通过。原 Server 停止、Helper 运行的状态已恢复。证据分别保存在 `.artifacts/windows-terminal-deep-RelaxKonOSServer.log`、`.artifacts/windows-terminal-deep-RelaxKonOSPrivilegedHelper.log` 和 `.artifacts/windows-terminal-deep-recovery.log`。

正式 0.2.7 → 0.2.8 安装链实机续核通过。升级后的正式服务分别注入 Server 与 Helper 单进程崩溃，两轮都从真实 PTY 读取孙进程标记并确认三个原进程实例退出。Helper 崩溃后，Core 仍拒绝关闭旧会话并保留未知清理责任。外部进程树观察不替代 Helper 退出帧。核对原树退出后，明确终止并启动测试 Core，两轮都验证了新会话的启动、读写、身份、并发及重连。原测试机安装的文件、ACL、SCM 注册和服务状态在验收后已恢复。[正式发行实机台账](../architecture/RelaxKonOS.ServerModuleDistribution.Design.md)
