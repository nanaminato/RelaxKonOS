# 桌面宿主保留职责

本文是桌面应用外置化后宿主职责及保留理由的总表，覆盖 `Client/RelaxKonOS.Client` 中的平台能力、共享交互及各应用仍由宿主编译的接入代码。当前安装与实机验收见[外置化进度](RelaxKonOS.ServerModuleDistribution.Design.md)。应用文档描述各自的功能与调用方式，宿主保留理由统一维护在本文。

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
| 应用依赖状态面板 | Docker、Git、Web Servers、File Services 等应用可独立安装，并从同一个宿主入口读取依赖状态。面板可导航到组件中心，组件中心缺失时可进入安装恢复流程 | [依赖设置面板](../../Client/RelaxKonOS.Client/Apps/ComponentCenter/ComponentDependencySettingsView.axaml)、[应用上下文](../../Client/RelaxKonOS.Client/Services/AppPermissions/ExternalAppContextFactory.cs) |
| 窗口与桌面集成、主题、语言和设备偏好 | 登录界面、桌面和包窗口复用同一套运行态配置，恢复时无需先启动 Settings | [Shell 视图](../../Client/RelaxKonOS.Client/Views/Shell/)、[窗口布局](../../Client/RelaxKonOS.Client/Services/WindowLayout/)、[主题](../../Client/RelaxKonOS.Client/Services/Theming/)、[工作区设置](../../Client/RelaxKonOS.Client/Services/WorkspaceSettings/) |
| 本地数据目录、虚拟系统盘、日志和网络诊断 | 在包加载前确定持久位置，按用途共享状态与诊断，支持独立恢复和排错 | [虚拟系统盘](../../Client/RelaxKonOS.Client/Services/VirtualSystemDrive/)、[诊断](../../Client/RelaxKonOS.Client/Services/Diagnostics/) |

## 各应用当前的宿主接入

下列目录位于 [`Client/RelaxKonOS.Client/Apps`](../../Client/RelaxKonOS.Client/Apps/)。这里同时记录平台职责和仍待收窄的应用侧代码。

| 应用或目录 | 当前保留内容与原因 |
| --- | --- |
| **AppInstaller** | 内置入口、安装审查和本地选择入口。应用包缺失时仍要能安装和修复。 |
| **Explorer** | 认证文件客户端、文件操作与提权、共享选择器、后台传输、打开方式和属性对话框、云账户凭据录入，以及压缩包口令与受限读取。桌面、应用安装器和其他应用也需要文件选择或操作，传输需跨窗口运行。宿主核对文件授权及云文件请求所属的当前会话。包持有主文件浏览视图、标签页集合与导航快照、压缩包导航和预览，以及云浏览界面、账户内导航和目录缓存。共享文件浏览 ViewModel 仍同时服务包工作区、宿主选择器和桌面文件操作。 |
| **Settings** | 设置会话与窗口协调、目录数据、默认打开映射注册、设备和工作区设置的读取、应用与持久化。登录与桌面依赖这些设置服务。宿主在连接切换时清理旧上下文，核对应用的登记、卸载资格和授权，执行数据清理，并在读取和变更服务器证书前核对权限与连接。宿主协调 Shell 包身份、可用样式和壁纸资源。包持有返回历史、本地搜索、首页与关于页、应用列表和详情、个性化、设备偏好、应用权限草稿、工作区环境变量、HTTPS 证书选择、时间与语言格式，以及系统和网络概览。 |
| **ComponentCenter** | 可信目录、组件发现、来源策略验证与冻结、计划、审批、执行与回执恢复。受信任来源与操作回执必须跨包窗口存续，宿主核对审批所对应的冻结修订和指纹。Nginx 选择、运行时和任务视图、来源表单草稿、组件搜索和服务端模块的本地过滤与标签页状态由包持有。宿主继续核对模块管理权限和计划目标，提供已授权的命令。 |
| **ServerCenter、PortForwarding** | SSH 连接、主机密钥与凭据、环回转发，以及服务器安装、维护和回执核对。登录前的本机安装窗口与 Server Center 共用安装向导、进度模型和持久记录。连接与转发也服务终端及其他应用。 |
| **Terminal** | 终端会话、SSH 凭据代理、SignalR 传输、原生表面工厂和桌面恢复。平台渲染、连接和恢复由宿主接入，应用包编排终端窗口。 |
| **ApplicationDeployments、Docker、ProxyServer、WebServers** | 认证传输、部署上传与日志流、运行时目录与状态、实例授权，以及组件中心的运行时操作投影。宿主在同一会话核对目标和权限。Docker 全局代理编辑接入需读取并提交可能含凭据的代理地址，宿主持有该数据和写入流程。 |
| **Certificates、FileServices、Firewall、Git、Proxy、Squid、Tailscale、Tunnels** | SDK 远端客户端提供认证传输和连接切换。管理员凭据询问使用宿主权限流程，Tailscale 操作引用跨应用窗口保留以重新获取回执。 |
| **Browser、Registry** | 浏览器数据与 Registry 的认证远端适配，及桌面工作区首选项的接入。应用调用 SDK，连接和工作区上下文由宿主持有。 |
| **TaskManager、ProcessGuardian** | 性能与日志流、进程终止确认、提权及 Agent 远端接入。敏感操作和采样连接绑定宿主身份，可服务多个消费方。 |
| **TextEditor** | 文件编码选择和相关提示对话框由同一个 SDK 宿主入口提供，供 Notepad、Code Editor 等文本编辑入口复用，各包可以独立安装。 |

Settings 保留的账号安全、开发者诊断和远端主机编辑负责身份或权限操作。登录别名表单接收重新认证口令，所有者设备配对涉及一次性配对数据，开发者诊断读取宿主采集的请求记录。主机名、时区、网卡和主机环境变量的更改绑定登录、授权、目标与计划修订。受保护的主机环境变量内容和应用授权确认也由宿主呈现。接入代码位于 [Settings 窗口](../../Client/RelaxKonOS.Client/Apps/Settings/SettingsWindow.cs)和[宿主诊断](../../Client/RelaxKonOS.Client/Services/Diagnostics/)。

更新职责归属时，同步更新本表和对应的验收记录。验证重点包括卸载相关包后启动与恢复仍可用、共享调用方仍可完成操作，以及包只能通过已授予的能力访问当前会话。

- Settings 1.0.2 的 Windows 无头回归覆盖实际归档激活及打开包内工作区环境变量编辑器，并验证三语切换、草稿、PATH 确认、未知写入结果下阻止重试，以及关闭后的值清理。
- Explorer 1.0.2 的 Windows 无头回归覆盖实际归档在 Explorer 缺席时由 App Installer 本地安装、认证目录打开包内压缩包浏览器，以及卸载关闭包窗口。467 项 Explorer 检查通过，涵盖口令重试与取消、纯文本预览和预览大小限制。
- 宿主接入审计移除了已无调用者的 Nginx 确认视图、依赖设置弹窗包装和 Git 选择器转换器。组件中心目录、Nginx 授权、Git 工作区、需求状态面板和安装恢复回归通过。
- Explorer 标签页回归核实了已安装归档使用包内标签状态、切页失败时保留原选中项、并发目录读取保护、独立历史和共享选择器隔离。窗口标签栏的 38 个布局用例通过。
- Settings HTTPS 批次使用实际归档打开包内证书界面，证书专项核对了读取和管理权限、连接绑定、选定证书及操作回执。105 个桌面页面布局通过。
- Settings 首页、默认应用与关于页批次用实际归档核对了三个包内页面模型、深链接和法律文本打开。工作区偏好回归通过。
- Settings 个性化批次用实际归档核对包内个性化编辑器，并验证无效强调色保留草稿且不会保存、修正后预览和宿主偏好同步、Shell 包身份正确持久化。105 个桌面页面布局复跑通过。
- Explorer 云浏览批次覆盖账户隔离、目录缓存、读写状态、上传下载选取、过期连接拒绝读写和三语布局。467 项 Explorer 回归和 105 个桌面页面布局通过，并用实际归档复验 Explorer 缺席时的本地安装。
- Component Center 1.0.2 的来源表单批次用实际归档核对草稿的程序集归属。签名来源回归覆盖修改草稿后使原审查失效、显式确认、签名目录刷新、安装与禁用。安装专项也覆盖了信任存储锁不可用时的拒绝。
- Settings 设备偏好与应用权限批次用实际归档核对辅助功能、通知与启动以及应用权限草稿；验证了 SSH 终端启动偏好独立持久化、辅助功能生效和分组重置，以及权限草稿的显式保存与取消。
- Settings 应用列表批次用实际归档核对包内应用列表和详情编辑器，复验应用权限深链接、返回路径和设备与工作区偏好。
- Settings 时间、语言、系统与网络批次用实际归档核对包内工作区格式编辑和系统、网络概览。验证了中英日即时切换、搜索定位、主机时区和名称操作的回执展示、只读模块目录及 105 个桌面页面布局。宿主执行延迟探测并核对连接归属，应用包渲染结果。
- Component Center 搜索与模块浏览批次用实际归档核对组件搜索、模块过滤及标签页状态的程序集归属。组件选择过滤、只读模块界面、来源信任、模块回执和 Nginx 授权回归通过。同一宿主复验了三个 1.0.2 本地归档，以及缺少应用时的桌面恢复入口。
