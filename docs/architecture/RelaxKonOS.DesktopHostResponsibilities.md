# 桌面宿主保留职责

本文是桌面应用外置化后宿主职责及保留理由的总表，覆盖 `Client/RelaxKonOS.Client` 中的平台能力、共享交互及各应用仍由宿主编译的接入代码。当前安装与实机验收见[外置化进度](externalization-progress.md)。应用文档描述各自的功能与调用方式，宿主保留理由统一维护在本文。

## 判断标准

- **启动与恢复**。未安装任何官方应用、启动异常或应用被卸载时，登录、桌面启动、本地安装和修复仍须可用。
- **身份与权限**。连接、令牌、凭据、授权确认、应用授予范围和撤销由宿主持有。Server 和 Helper 继续执行各自的权限检查，应用通过 SDK 使用获准的操作。
- **跨应用能力**。文件选择、窗口、系统剪贴板、默认打开方式和运行时集成可供多个应用使用，宿主不能依赖某个可卸载的应用包来提供它们。
- **包之外的生命周期**。会话、后台任务、传输和恢复需要在窗口关闭或包更新后继续由宿主协调。仅服务单一应用的页面、视图模型和展示状态是迁移候选；当前留在宿主的事实本身不构成永久归属。

## 平台与共享职责

| 保留职责 | 为什么在宿主 | 主要代码 |
| --- | --- | --- |
| 桌面启动、登录、连接和工作区上下文 | 在应用包激活前确立当前服务器、用户和工作区，统一处理锁屏、断线、切换及启动恢复 | [启动注册](../../Client/RelaxKonOS.Client/Services/Bootstrapper.cs)、[认证](../../Client/RelaxKonOS.Client/Services/Auth/)、[桌面恢复](../../Client/RelaxKonOS.Client/Services/DesktopRestore/) |
| 包发现、加载、权限授予和生命周期 | 由同一个主体验证来源和应用 ID、发放能力、管理包拥有的窗口，并在撤销或卸载时终止能力 | [包管理](../../Client/RelaxKonOS.Client/Services/Developer/DeveloperPackageManager.cs)、[应用上下文](../../Client/RelaxKonOS.Client/Services/AppPermissions/ExternalAppContextFactory.cs) |
| App Installer、发行预装、安装计划和恢复 | Minimal 需要在 Explorer、Settings、Component Center 均未安装时打开本地 `.roapp`，并能独立审查、安装和修复。包操作的信任记录和回执也要跨窗口保留 | [内置注册](../../Client/RelaxKonOS.Client/Services/BuiltInApplicationRegistry.cs)、[App Installer](../../Client/RelaxKonOS.Client/Apps/AppInstaller/)、[安装服务](../../Client/RelaxKonOS.Client/Services/Installation/) |
| 授权提示、权限提升和进程操作入口 | 统一利用当前会话，核对目标、范围和确认，避免应用分别持有管理员凭据或绕过 Host、Server、Helper 的边界 | [应用权限](../../Client/RelaxKonOS.Client/Services/AppPermissions/)、[特权调用](../../Client/RelaxKonOS.Client/Services/Privileged/)、[用户执行](../../Client/RelaxKonOS.Client/Services/UserExecution/) |
| 共享文件选择、默认打开、剪贴板和本地文件对话框 | 安装器、设置、组件中心和其他应用都要选择文件或调用系统集成；这些流程随独立应用的安装状态变化仍须可用 | [服务器文件选择器](../../Client/RelaxKonOS.Client/Apps/Explorer/Views/ServerFilePickerView.axaml)、[本地文件选择](../../Client/RelaxKonOS.Client/Services/UsageFilePicker.cs)、[宿主文件剪贴板](../../Client/RelaxKonOS.Client/Apps/Explorer/HostFileClipboard.cs) |
| 窗口与桌面集成、主题、语言和设备偏好 | 登录界面、桌面和包窗口复用同一套运行态配置，恢复时无需先启动 Settings | [Shell 视图](../../Client/RelaxKonOS.Client/Views/Shell/)、[窗口布局](../../Client/RelaxKonOS.Client/Services/WindowLayout/)、[主题](../../Client/RelaxKonOS.Client/Services/Theming/)、[工作区设置](../../Client/RelaxKonOS.Client/Services/WorkspaceSettings/) |
| 本地数据目录、虚拟系统盘、日志和网络诊断 | 在包加载前确定持久位置，按用途共享状态与诊断，支持独立恢复和排错 | [虚拟系统盘](../../Client/RelaxKonOS.Client/Services/VirtualSystemDrive/)、[诊断](../../Client/RelaxKonOS.Client/Services/Diagnostics/) |

## 各应用当前的宿主接入

下列目录位于 [`Client/RelaxKonOS.Client/Apps`](../../Client/RelaxKonOS.Client/Apps/)。这里同时记录平台职责和仍待收窄的应用侧代码。

| 应用或目录 | 当前保留内容与原因 |
| --- | --- |
| **AppInstaller** | 内置入口、安装审查和本地选择入口。应用包缺失时仍要能安装和修复。 |
| **Explorer** | 认证文件客户端、文件操作与提权、共享选择器、传输和云账户配置及云浏览工作区接入。选择器需要独立于 Explorer；授权与传输跟随宿主会话和任务。浏览 ViewModel 当前仍由宿主提供，主文件浏览视图由包创建。 |
| **Settings** | 设置会话与窗口协调、目录数据、页面 ViewModel、设备和工作区设置的读取、应用与持久化。登录与桌面依赖设置服务，连接切换时由宿主协调清理旧目录和导航上下文。窗口的返回历史和本地搜索索引由包创建并持有，页面编辑状态仍可继续迁移。 |
| **ComponentCenter** | 可信目录、组件发现、计划、审批、执行与回执恢复。任务与审批要跨包窗口存续。Nginx 选择、运行时详情及任务中的运行时视图已迁入包，宿主提供模型和经授权的命令。 |
| **ServerCenter、PortForwarding** | SSH 和服务器连接、主机密钥与凭据、安装及环回转发的对接。连接和转发有自己的生命周期，供登录、安装、终端及其他应用复用。 |
| **Terminal** | 终端会话、SSH 凭据代理、SignalR 传输、原生表面工厂和桌面恢复。平台渲染、连接和恢复由宿主接入，应用包编排终端窗口。 |
| **ApplicationDeployments、Docker、ProxyServer、WebServers** | 认证传输、上传与日志流、运行时目录与状态、实例授权，以及组件中心所用的运行时或实例交互。传输和授权复用宿主会话，运行时由组件中心协调；面向单一应用的展示代码仍可收窄。 |
| **Certificates、FileServices、Firewall、Git、Proxy、Squid、Tailscale、Tunnels** | SDK 的远端客户端及少量连接、凭据询问、操作回执或数据绑定适配。宿主统一管理认证、连接切换和授权；仅服务单个包的展示适配没有永久留宿主的要求。 |
| **Browser、Registry** | 浏览器数据与 Registry 的认证远端适配，及桌面工作区首选项的接入。应用调用 SDK，连接和工作区上下文由宿主持有。 |
| **TaskManager、ProcessGuardian** | 性能与日志流、进程终止确认、提权及 Agent 远端接入。敏感操作和采样连接绑定宿主身份，可服务多个消费方。 |
| **TextEditor** | 文件编码选择和相关提示对话框。多个文本与文件入口复用这类交互，仍可评估归入共享 UI。 |

更新职责归属时，同步更新本表和对应的验收记录。验证重点包括卸载相关包后启动与恢复仍可用、共享调用方仍可完成操作，以及包只能通过已授予的能力访问当前会话。
