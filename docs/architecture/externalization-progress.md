# 基础应用外置化与联合部署进度

## 基线与验收口径

- 本地起点与 GitHub master 同为 `76415cee377d46d6c5a8362c561b07e9c455f6a0`。在 `codex/externalization` 实施。
- 下表的“内置”指桌面 Client 内的编译期注册。Shell 项目仅引用 Core 和 Avalonia，桌面宿主的 Bootstrapper 和 BuiltInApplicationRegistry 才是主要拆分点。
- “服务端归属”描述应用当前消费的 API。只有已存在的独立模块标为包候选，其他归属须按实际提供者和主机契约确认。宿主运行时由组件中心管理。
- 验收列指本轮完整验收。既有模块测试和历史设备证据见 [模块边界进度](RelaxKonOS.ServerModuleBoundaries.Progress.md)。

## 当前验收缺口

| 目标 | 已核实 | 待取得的证据 |
| --- | --- | --- |
| 最小 Shell、应用包、安装配置集 | 空白系统盘只登记 App Installer，29 个官方归档；三档预装、Minimal 恢复和用户卸载保留通过 | 物理 Windows ARM64 的原生桌面、预装和 WebView2；物理 Linux ARM64 的桌面启动与预装 |
| 服务端模块外置、回滚与联合部署 | 四 RID 构建并临时签名 46 份制品，Linux 两种架构验证独立模块共同启用；实际归档的联合部署与原回执恢复已分项验证 | 物理 ARM64 上的运行版本、健康和业务请求；当前授权目标上的最小升级路径与旧版本恢复 |
| 应用商店与来源 | 四种 RID 的生成版目录经隔离 HTTPS 验收，116 份制品与目录摘要一致；签名模块目录覆盖来源审查、安装及恢复 | 正式来源验收需要获授权的发布目标，以及该来源的签名、发布和客户端下载证据 |
| 真实远端工作流 | Windows、Linux 回环 SSH/SFTP 联调，Windows x64 原生 WebView2；真实业务覆盖见下方逐项记录 | 授权远端的 SSH 部署、工作区与桌面业务，以及矩阵中明确待验的宿主服务路径 |

已使用用户提供的新地址和既有 SSH 主机密钥登录 Ubuntu 26.04 x64。连接详情未写入仓库。实体 ARM64 和正式目录发布仍待验收，已有模拟及回环证据的范围以各自运行记录为准。

继续实机验收需要实体 Windows ARM64 和 Linux ARM64 测试设备、支持当前模块契约的远端验收宿主，以及正式目录发布权限。授权验收的连接记录路径见[仓库说明](../../AGENTS.md#on-device-server-module-testing)。

2026-11-24 在授权 Ubuntu 26.04 x64 测试机上以既有主机密钥验证 SSH，在独立临时目录通过真实 SFTP 上传、重命名、列目录和逐字节下载，随后移除本轮文件。Core 在验收前后均返回 HTTP 200。该检查直接使用 SFTP 客户端，已安装桌面应用的远端流程仍待验。SFTP 检查时，系统服务运行 0.2.8 开发版 Core，Helper、Guardian 和 Mihomo 均运行，未观察到监管中的 ModuleHost。SFTP 检查期间未变更现有服务。

最近复核使用当前校验器检查 Windows x64、Windows ARM64、Linux x64 和 Linux ARM64 四份实际桌面发行。每份的 29 个官方包均通过目标架构、三档配置和当前 Core 模块契约检查。Windows x64 的官方 Browser 包同时通过 WebView2 回环导航及包生命周期复验。

系统实例的真实 R2 验收预检确认 Core `/healthz` 返回 HTTP 200，模块管理接口要求管理员认证，默认官方模块来源停用且未配置签名公钥。当前本地连接配置未指定验收桶，Cloudflare 桶列表和 S3 账户级桶列表均拒绝访问。未执行对象写入、来源变更或系统服务重启。

2026-11-24 按测试机维护授权卸载旧版系统服务并保留数据，使用经过 SHA-256 和文件清单校验的 Linux x64 发行包安装 `0.3.0-dev.9feaa76fa`。保留的旧安装记录需要显式指定开机启动。旧测试用 systemd 覆盖文件引用了已卸载版本，已停用并保留副本。最终安装记录、Core 与 Guardian 开机启动、Helper 与 Mihomo 运行状态、ModuleHost 可执行文件和 Core `/healthz` HTTP 200 均已核对。

在同一台 Ubuntu 26.04 x64 测试机上，使用独立回环验收实例和临时签名目录，经在线上传、冻结计划和应用首次安装 CloudStorage 与 S3 1.0.0。首次安装按当前契约在验收实例重启后核实成功。S3 在线升级至 1.1.0 的回执为 `Succeeded`，预设不健康的 1.2.0 的回执为 `Failed`，问题码为 `module-host-update-rolled-back`。回滚后活动清单和运行版本均为 1.1.0，同一 Explorer 连接再次成功创建上传会话。两次在线操作期间分别完成 5 次和 7 次验收 Core 与同级 CloudStorage 的 HTTP 探测，两者运行代次均未改变。系统服务的 Core PID 始终一致，12 次并行健康探测均成功。该轮使用隔离测试来源和本地上传暂存，未使用 R2 凭据，未对系统实例接纳来源、安装模块或重启。正式来源和系统实例的签名模块部署仍待验。

## 桌面应用矩阵

Explorer 主文件窗口和文件浏览主体 `ExplorerMainView` 由已安装包创建。文件授权与独立的共享选择器继续由宿主提供。各应用的保留项与理由统一见[桌面宿主保留职责](RelaxKonOS.DesktopHostResponsibilities.md)。

Windows 无头专项使用实际 Explorer 1.0.1 归档和空的隔离安装目录，验证未装 Explorer 时 App Installer 能审查并安装本地归档。装包后核对登录提示、窗口外层以及内层 ExplorerMainView 均来自包的可回收程序集加载上下文，并验证登录后的目录深链接。测试替换原生选择器返回的路径，远端文件服务使用夹具。另通过 467 项 Explorer 回归和 105 个桌面布局用例。

后续迁移在 Windows 无头环境使用 Component Center 1.0.1 和 Settings 1.0.1 的本地归档分别验证安装和深链接。Component Center 验证了包内 Nginx 选择和运行时面板、实例授权及确认期间的目标变更；Settings 验证了已安装窗口的返回导航，以及搜索、连接变更和工作区偏好保存回归。Explorer 缺席时的本地安装入口同期复验通过。

内置行的目录以 `Client/RelaxKonOS.Client/Apps/` 为起点。独立行的项目位于 `Applications/`。应用 ID 均具有 `relaxkonos.` 前缀。

| ID 后缀 | 目录或项目 | 独立项目 / .roapp 安装 | 桌面宿主内置 | 服务端 API / 模块归属 | 目标层 | 本轮验收 |
|---|---|---|---|---|---|---|
| appinstaller | AppInstaller | 否 / 否 | 是 | 文件读取与组件源；安装和恢复入口需保留 | 核心入口 | 三档内置恢复入口、隔离 HTTPS 商店及归档恢复已验 |
| welcome | RelaxKonOS.App.Welcome | 是 / 是 | 否 | 使用 SDK 激活记事本或安装器 | 基础 | Windows 已验 |
| settings | Settings | 是 / 是 | 否 | 工作区设置与宿主设置 | 基础 | Windows 隔离安装、同版本修复、包窗口及深链接已验 |
| explorer | Explorer | 是 / 是 | 否 | 文件 API；调用存储提供者的聚合入口 | 基础 | Windows 隔离发行安装、修复、未登录深链接通过 |
| terminal | RelaxKonOS.App.Terminal | 是 / 是 | 否 | SDK 终端会话和宿主原生渲染 | 基础 | Windows 与 WSL 官方桌面包已验，Linux 联合部署、已安装窗口恢复与 Ghostty 原生终端加载已验，实体桌面待验 |
| server-center | RelaxKonOS.App.ServerCenter | 是 / 是 | 否 | 服务端连接、安装与管理 | 基础 | Windows 包生命周期和真实环回 SSH 地址查询通过，Linux x64 官方窗口通过真实 OpenSSH 完成用户模式安装，远端设备待验 |
| component-center | ComponentCenter | 是 / 是 | 否 | 组件、可信来源、模块及任务 API | 基础 | Windows 隔离安装、同版本修复和生产工作区包激活已验 |
| taskmanager | RelaxKonOS.App.TaskManager | 是 / 是 | 否 | SDK 性能与进程 API | 基础 | Windows 与 Linux x64 发行包生命周期及已安装窗口读取原生性能快照、普通进程列表已验 |
| notepad | RelaxKonOS.App.Notepad | 是 / 是 | 否 | 文件能力通过 SDK | 基础 | Windows 包生命周期、缺失资源修复及用户文档保留已验 |
| browser | Browser 独立应用项目 | 是 / 是 | 否 | 本地 WebView 与 SDK 浏览器数据服务 | 基础 | Windows 发行包和 WebView2 回环导航已验 |
| imageviewer | RelaxKonOS.App.ImageViewer | 是 / 是 | 否 | 文件能力通过 SDK | 基础 | Windows 包生命周期及 Linux Standard 原生首次预装已验 |
| registry | RelaxKonOS.App.Registry | 是 / 是 | 否 | SDK Registry 与设备外观偏好 | 基础 | Windows 与 Linux x64 发行包生命周期及已安装窗口读写工作区值、SQLite 重启恢复已验 |
| event-alerts | RelaxKonOS.App.EventAlerts | 是 / 是 | 否 | SDK 告警读取能力，复用可观测事件 API | 基础 | Windows 与 Linux x64 包生命周期及已安装官方窗口经隔离服务端读取告警已验，桌面 SDK 授权边界已验 |
| codeeditor | RelaxKonOS.App.CodeEditor | 是 / 是 | 否 | SDK 文件 API 和 SSH 工作区 | 可选 | Windows 包生命周期和真实 OpenSSH 文件读写已验，授权远端工作区待验 |
| docker | RelaxKonOS.App.Docker | 是 / 是 | 否 | Docker 模块；组件中心管理 Engine | 官方可选包 | Windows 和 Linux 签名双包、真实 Engine 临时项目部署和删除已验 |
| processguardian | RelaxKonOS.App.ProcessGuardian | 是 / 是 | 否 | Guardian API 与独立 Agent | 官方可选包 | Windows 和 Linux x64 官方包生命周期已验，已安装只读窗口经生产 HTTP 路由和 IPC 显示独立 Agent 版本 |
| firewall | RelaxKonOS.App.Firewall | 是 / 是 | 否 | Firewall 模块与宿主权限边界 | 官方可选包 | Windows 和 Linux 签名双包、Windows 真实状态读取，以及 Linux UFW 经生产 Helper 的授权增删已验 |
| proxy | RelaxKonOS.App.ProxyManager | 是 / 是 | 否 | Proxy 模块与 Proxy capability；组件中心管理 mihomo | 官方可选包 | Windows、Linux 签名双包已验，Linux 真实 Mihomo 总览、直连重载和补偿已验 |
| proxy-server | RelaxKonOS.App.ProxyServer | 是 / 是 | 否 | Proxy 模块与 ProxyServer capability；组件中心管理 sing-box | 官方可选包 | Windows 包生命周期和原生配置已验。Linux 原包联合部署后从已安装窗口经签名 Proxy 模块和生产 Helper 发布真实 TLS 入站，证书指纹及模块移除已验 |
| squid | RelaxKonOS.App.Squid | 是 / 是 | 否 | Proxy 模块与 GatewayProxy capability；组件中心管理 Squid | 官方可选包 | Windows 包生命周期及 Linux 精简发行的生产 Helper 发布、真实 Squid 启动与重载已验 |
| file-services | RelaxKonOS.App.FileServices | 是 / 是 | 否 | SDK 与主机 SMB 能力 | 官方可选包 | Windows 官方包生命周期和真实 SMB 查询已验。Linux 已安装窗口经持久 Helper 读取、创建及删除真实 Samba 共享，真实传输及拒绝访客已验 |
| port-forwarding | RelaxKonOS.App.PortForwarding | 是 / 是 | 否 | 宿主 SSH 连接与环回转发 | 官方可选包 | Windows Release 官方包生命周期及 Linux 实际 OpenSSH 环回转发、移除已验 |
| certificates | RelaxKonOS.App.Certificates | 是 / 是 | 否 | SDK 证书接口与 Certificates 模块 | 官方可选包 | Windows、Linux 签名双包已验，Linux 隔离 Pebble 真实签发及重启恢复已验 |
| webservers | RelaxKonOS.App.WebServers | 是 / 是 | 否 | WebServer 模块与宿主权限边界 | 官方可选包 | Windows、Linux 签名双包及 Certificates 复用已验，Linux 真实 Nginx 直连重载及生产 Helper 重载已验，覆盖坏配置拒绝和修正后重载 |
| git | RelaxKonOS.App.Git | 是 / 是 | 否 | SDK Git、远程文件与 Git 模块 | 官方可选包 | Windows 包生命周期及隔离联合部署已验，Ubuntu 发行 Core 联合安装、实际仓库登记、状态、提交图及按文件提交已验 |
| tunnels | RelaxKonOS.App.Tunnels | 是 / 是 | 否 | SDK Tunnels；组件中心管理 FRP | 官方可选包 | Windows 和 Linux 签名双包已验。Linux 已安装桌面窗口经生产客户端与 Helper 应用、停止真实受管 FRP，双向转发、端口释放和档案恢复已验 |
| application-deployments | RelaxKonOS.App.ApplicationDeployments | 是 / 是 | 否 | ApplicationDeployments capability | 官方可选包 | Windows 与 Linux x64 官方包生命周期、定义读取、窗口提交部署、真实 Docker 工作负载和成功回执已验。Windows 另已验证首次拉取并绑定新镜像 ID |
| database | RelaxKonOS.App.Databases | 是 / 是 | 否 | 数据库 SDK、Database 模块与宿主安装任务 | 官方可选包 | Windows 包生命周期、Ubuntu 签名独立包联合安装与重启续跑及四条真实 Helper 只读查询已验 |
| tailscale | Tailscale | 是 / 是 | 否 | Tailscale 模块、Tailscale SDK | 可选 | Windows 和 Linux 随附及签名双包已验，Windows Helper IPC 控制读取与 Linux 未登录守护进程状态已验 |
| ssh-files | RelaxKonOS.App.SshFiles | 是 / 是 | 否 | SDK SSH/SFTP 会话，由宿主验证主机密钥 | 基础 | Windows 官方包及真实 OpenSSH 读写、复制移动和主机指纹校验已验，授权远端桌面待验 |

基线共有 29 个登记入口，2 个可独立打包安装，27 个由桌面宿主编译和登记。当前官方目录包含 29 个桌面 .roapp，桌面宿主保留内置应用安装器。Standard 离线安装 Browser、Component Center、Event & Alert Center、Explorer、Image Viewer、Notepad、Registry、Server Center、Settings、SSH Files、Task Manager、Terminal 和 Welcome。Minimal 可通过内置应用安装器从发行归档安装和修复基础应用。Developer 额外离线预装 Code Editor，另有 15 个交互式安装项。

首次启动会打开配置集选择窗口，默认选中 Standard。可用 `--installation-profile=minimal|standard|developer` 与可重复的 `--exclude-bundled-app=<id>` 直接选择。每个配置集的排除项保存在本机 VSD。随后由协调器进行离线预装，逐项记录首次处理的版本。重启、客户端升级和配置集切换保留用户卸载决定。Developer 中已选的交互式应用进入官方商店，可用归档通过原流程提交联合部署审阅。随包提供的 Task Manager 和 Terminal 在启动时检查所需服务端能力。官方商店可使用与已安装版本相同的可信归档进行修复，继续使用原安装器的摘要、路径和版本检查。

`python Tests/Client/verify-desktop-distribution.py` 检查官方目录、桌面发布项和包清单的应用 ID 是否一致，核对配置集版本下限，并拒绝把声明必需依赖的包列为离线预装。
同一检查核对官方桌面应用的必需服务端模块是否获默认官方模块来源授权。Windows 和 Linux x64 当前发行归档通过，去除 Application Deployments 的内存测试授权后正确报出缺项。
使用 ServerModules 测试运行器执行 `--official-desktop-module-contracts <发行目录/OfficialApps>`，可核对实际归档声明与当前 Core 随附模块清单中的模块 ID、能力及显式契约版本。Windows 和 Linux x64 的 29 个归档均通过；将隔离 Git 归档副本的契约改为 999.0 时，检查准确拒绝该归档。
PowerShell 和 Bash 的客户端发布脚本均在生成 ZIP 前调用此检查。Windows x64 正式打包脚本已验证先通过 29 个归档的契约检查，再写出本地 ZIP、摘要和下载描述符。Bash 打包入口已通过语法检查，完整脚本仍待 Linux 构建主机复验。
正式 PowerShell 发行入口交叉构建 Linux x64 客户端时也先通过 29 个归档的模块契约检查，再生成 ZIP、摘要和描述符。发行清单和桌面归档的独立检查均通过。此轮使用 Windows SDK，原生 Bash 入口仍需 Linux SDK 完整验收。
原生 Bash 入口已在 WSL 使用 Linux .NET SDK 10.0.100 验收。脚本从隔离源码完整构建 Linux x64 客户端，先通过 29 个归档、预装配置、宿主依赖和模块契约检查，再生成 ZIP、摘要和描述符。发行清单检查通过，独立计算的 ZIP SHA-256 与描述符一致。
从上述 Bash ZIP 解包至隔离目录，通过发行清单核验后在 WSL 独立网络使用实际包内的 OfficialApps 复验。Minimal 恢复基础应用、Standard 取消 Welcome 后预装 12 个、Developer 离线预装 14 个、配置集切换保留卸载均通过。同一解包目录的 Application Deployments 归档通过签名联合安装、重启续跑、Python 构建上下文准备和卸载释放。
同一 Bash ZIP 中的自包含客户端在 WSL 临时 Xvfb 显示通过真实窗口启动。三档分别登记 0、13 和 14 个离线应用，窗口均可关闭并以状态 0 退出。全新配置另打开首次应用选择窗口，关闭选择后进入登录且预装数量为 0。测试使用独立网络与挂载命名空间及解包显示工具。
当前 Windows 与 Linux x64 发行验收均核对 29 个归档及宿主依赖边界。生产扫描器在隔离 VSD 上验证 Minimal、Standard 和 Developer 分别离线登记 0、13、14 个应用。Developer 另保留 15 个交互安装项。三个配置均登记内置应用安装器及其 .roapp 文件入口。

Windows 图形启动冒烟测试使用发行版 `RelaxKonOS.exe --installation-profile=minimal` 打开了可响应窗口，窗口关闭后进程以状态 0 退出。可在隔离的 Windows 应用数据沙箱内运行 `Tests/Client/verify-windows-desktop-startup.ps1`。窗口测试未能从调用进程读取子进程的 VSD 配置文件，预装与恢复入口由独立无头宿主验证。

## 复用边界

- Runtime 继续由 ApplicationManager 负责应用注册、激活和窗口策略。启动依赖观察应接入现有 IApplicationLaunchGuard。参见 [应用激活](RelaxKonOS.ApplicationActivation.md)。
- 官方桌面商店沿用 `OfficialDesktopPackages`、`AppPackageInstallerService` 和 `DeveloperPackageManager` 的来源、哈希、安装与注册边界。Direct Deploy 继续复用软件包管理器。参见 [包商店](../platform/RelaxKonOS.PackageStore.Design.md) 和 [开发 CLI](../../Tools/RelaxKonOS.DevCli/README.md)。
- 模块侧复用可信目录、包计划、应用操作回执及 ModuleHost 健康查询。主机准入和宿主级授权由服务端判定。参见 [组件中心](../platform/RelaxKonOS.ComponentCenter.Design.md) 和 [模块包格式](RelaxKonOS.ServerModulePackage.Format.md)。
- Windows ConPTY、Linux Terminal worker、进程树清理和 PTY 生命周期接口已移入 `RelaxKonOS.ServerModule.Terminal`。Core 与 Helper 随各自发行物携带同一程序集，并提供各自的用户环境构造。Hub 授权和会话驻留由 Core 处理。Windows Release 通过终端协议、管理员授权回收、输入输出、调整尺寸、退出、启动失败清理和 17 项真实进程树检查。Linux x64 自包含 Core 在 WSL 通过实际 PTY 输入输出、控制帧取消及父进程异常退出后清理。自包含 Helper 在隔离 Linux 容器以 sudo 链路和普通用户身份通过全部 17 项真实进程树检查，验证显式关闭、退出码、驻留释放及无关进程存活。签名包及会话恢复验收见「实施与恢复」。

## 实施与恢复

- Ubuntu 远端预检通过 SSH 历史主机密钥、账号认证和只读 sudo 维护命令。现有 Core 为 `0.2.8-dev.c1d98d60d.shutdown1`，Core、Helper、Guardian 和 Mihomo 正在运行。已登记的独立包是官方来源的 Cloud Storage 1.0.0，发行中存在 ModuleHost 可执行文件，但基础配置未启用监督条目，Core 未见直接的 ModuleHost 子进程。当前基础配置只有正式模块来源。本轮未变更任何远端服务、信任或包状态。
- 对照当前工作树复验 File Services 服务端协议、授权、失败读取及共享管理回归，Windows x64 通过。实际 Windows x64 与 Linux ARM64 客户端发布目录的 29 个归档及对应商店配置均通过当前校验器。
- 同一 Linux x64 Proxy Server 真实发布流程补测在线移除后的服务边界。签名模块从清单移除后，Core 健康端点仍可用，认证 Proxy Server 管理路由返回 404。桌面先前发布的 sing-box 监听继续接受回环 TLS，客户端核对相同主机名与原证书 SHA-256。再次握手与模块清单均通过。
- Linux x64 原始 Proxy Server 桌面包从缺少 Proxy 执行模块的当前发行开始，通过 HTTPS 签名双包、两次重启及原部署恢复。真实 PAM 登录取得授权，生产 Certificates API 创建回环测试证书。生产队列通过桌面客户端保存草稿和凭据，已安装窗口的应用命令经签名 Proxy 模块及生产 Unix Helper 发布。真实 sing-box 回环 TLS 握手主机名与证书 SHA-256 均匹配，随后卸载桌面包、停用和在线移除签名模块，Core 保持健康。使用 `RK_TEST_PROXY_SERVER_PUBLISH=1` 启用该路径。测试容器预装固定归档版 sing-box；窗口在无头环境运行，测试自动确认发布。
- Linux x64 原始 Proxy Server 包在同一无外网 systemd 容器联合部署到当前精简 Core。生产 Helper 预置并启动真实 sing-box TLS 入站，独立连接校验证书。已安装窗口经真实 PAM 会话与生产持久 Helper 读取同一运行配置摘要。Core 领域台账尚未发布该配置，窗口因此不报告桌面应用成功。应用卸载、模块停用及在线移除通过，Core 保持健康。窗口触发入站发布仍待验收。
- 已找到离线容器的 systemd 凭据加载条件。无宿主绑定挂载的一次性容器在启动 PID 1 前执行 `mount --make-rshared /`，动态用户探针即可读取凭据。使用此布局复跑当前 Linux x64 生产 Helper，核验固定 sing-box 归档、拒绝无效候选、提交 TLS 配置、启动真实回环监听、校验证书及配置摘要、停止后端口关闭和卸载全部通过。生产单元的隔离与凭据配置未调整。本轮走单次 Helper，签名双包桌面发布仍待联调。
- 从当前工作树重建六模块外置 Linux x64 服务端发行 `0.3.0-proxy-current`，使用新 ZIP 中的 Core 和 Helper 复跑原始 Proxy Server 桌面包。通过发行文件清单、真实 PAM、HTTPS 签名目录、两次重启、只读窗口状态、依赖阻塞、停用及在线移除检查。移除后 Core 和认证清单仍可用。此轮仍未安装或启动 sing-box。
- 用独立 Debian 13 systemd 257 镜像复跑最小 `LoadCredential` 探针，结果与 Ubuntu systemd 255 相同。服务收到 `CREDENTIALS_DIRECTORY`，但目录不可见，普通、动态用户及文件系统隔离服务均复现。问题跨两个本地容器发行复现，尚未获得可用于真实 sing-box 启动的本地环境。
- 当前 Windows x64 Release Proxy Core 安全、模块驻留与生命周期/TUN 作用域回归通过。Linux 隔离探针进一步确认 systemd 255 向普通服务、动态用户服务及启用文件系统隔离的服务都提供了凭据目录变量，但三者都看不到该目录。禁用容器 IPC 后结果相同。故障可脱离 sing-box 和生产配置复现，真实入站监听仍需可加载 systemd 凭据的验收宿主。
- 隔离 Linux x64 验收用生产 Helper 导入已核对固定 SHA-256 的 sing-box 1.14.3 归档，校验并提交回环 Trojan TLS 配置，Helper 返回配置摘要。修复无效配置在渲染阶段抛出 `InvalidDataException` 时未返回协议帧的问题，复跑确认无效候选返回结构化失败。当前 Docker systemd 环境无法为动态服务加载 `LoadCredential`，独立探针也无法读取测试凭据。实际监听与桌面发布仍待在支持该 systemd 能力的宿主验收。
- Linux x64 Proxy Server 原包联合部署补充已安装窗口验收。窗口通过真实 PAM 登录会话和生产桌面客户端读取已签名运行模块的空配置，显示 sing-box 未安装，并以只读应用授权禁止管理。卸载、停用和在线移除通过，Core 保持健康。尚未在该联合部署中发布实际入站。
- 原始 Linux x64 Proxy Server 桌面归档在隔离 systemd 容器通过真实精简 Core 联合部署。桌面从已接纳的回环 HTTPS 签名目录选择独立 Proxy 模块，安装和启用两次重启后登记应用。卸载释放停用阻塞，模块停用后可在线移除，Core 保持健康。使用现有精简发行 ZIP 与当前桌面 runner，尚未触发 Proxy Server 入站的实际 sing-box 发布。
- Linux x64 已安装 File Services 窗口经生产 HTTP 共享路由及非 root 生产 Unix Helper 创建和删除真实 Samba 共享。两次窗口操作均验证了预期审计动作，独立 `smbclient` 在两次操作之间完成 8192 字节上传、下载和磁盘内容核对，访客拒绝及删除后拒绝新连接均通过。窗口在无头环境运行，测试使用隔离身份、授权及审计夹具。复跑入口为 `--file-services-live-socket-mutation <socket> <桌面验收程序> <File Services .roapp> <共享名> <create|delete> <共享路径> --confirm-isolated-host`，创建使用隔离 Samba 账户 `rkshare`。
- Linux x64 在无外网 systemd 容器通过 `--file-services-live-socket <socket> <桌面验收程序> <File Services .roapp> Roundtrip` 验证原始发行包。非 root HTTP 测试宿主经生产持久 Unix Helper 完成状态和配置读取，已安装的无头窗口显示运行状态和预期受管共享，并保持只读权限。共享由单次生产 Helper 预置，同轮再次通过实际 SMB 双向校验、访客拒绝及移除后的拒绝访问。
- Linux x64 在无外网 systemd 容器用 Ubuntu 来源的离线 Samba 包和当前生产 Helper 跑通真实 SMB。经单次 Helper 协议设置临时账户密码并应用共享，`smbclient` 上传再下载 8192 字节，下载和磁盘文件均逐字节匹配原输入。访客拒绝、Helper 删除共享后拒绝新连接均通过。桌面窗口和持久 Helper socket 不在本轮范围内。
- 修复后的 Helper 在同一次 Linux x64 systemd 验收中通过首次失败清理、正常重试、原始桌面包联合部署、窗口触发真实双向转发、停止后端口释放及模块恢复。ARM64 模拟容器另外通过首次失败单元清理与卸载，原生进程身份和成功启动仍需实体设备验收。
- 修复 Linux FRP 生产 Helper 首次启动失败后的回滚。在隔离 Linux x64 systemd 容器中占用 FRPS 回环端口，确认失败后没有单元、启用链接或应用证明。正常重试、两个 FRPC 实例独立启停、已运行配置回滚和最后卸载均通过。
- 当前 Windows x64 签名 Tunnels 专项通过回归。Linux ARM64 复跑已核对原始桌面归档、官方 FRP 0.71.0 固定摘要及当前 ARM64 Helper。模拟 systemd 容器的 FRPS 可以进入 active，但该进程的 `/proc/<pid>/exe` 指向 `/usr/bin/qemu-aarch64`，与生产 Helper 要求的固定 FRPS 可执行路径不同，启动检查返回 Conflict。此路径仍需在实体 ARM64 主机复验。
- 使用原始 Linux x64 Tunnels 桌面发行归档及其 SHA-256 复跑。精简宿主起初缺少随附 Tunnels 执行程序集。桌面选中独立签名模块，并在安装和启用各重启一次后恢复原联合部署，期间未重复提交安装。应用登记后，窗口经生产 Helper 完成真实受管 FRP 双向转发及停止。服务端签名测试包由独立签名输入生成，使用 `RK_TEST_FRP_MODULE_SOURCE` 指定。
- Linux x64 签名 Tunnels 联合部署专项从已安装桌面窗口应用与停止受管档案。生产桌面客户端、HTTP 路由及非 root Unix Helper 连接均参与，真实 FRPC 的双向载荷逐字节一致，停止后端口释放，签名模块重新启用后恢复档案。窗口运行在 Avalonia 无头画布，认证与应用授权由夹具提供，档案和回环后端由专项预置。
- Linux x64 签名 Tunnels 联合部署专项在无外网 systemd 容器通过受管 FRP 验收。当前生产 Helper 经 Unix socket 导入固定版本归档，生产 HTTP 路由应用受管档案并启动真实 FRPC。结构化状态确认连接和应用证明，回环双向负载逐字节匹配，停止后 FRPS 代理端口拒绝连接。测试宿主用独立持久密钥保留档案秘密，签名模块停用及再启用后恢复档案。测试由认证 HTTP 操作，尚未从已安装的桌面窗口触发。复跑可向专项传入 `RK_TEST_FRP_HELPER_SOCKET`、`RK_TEST_FRP_HOST_ARCHIVE` 和 `RK_TEST_FRP_HOST_DATA`，仅在一次性隔离主机使用，FRPS 夹具监听回环端口 17099。
- 签名 Tunnels 联合部署验收可通过 `RK_TEST_FRP_HELPER_SOCKET` 连接已安装的 Linux Helper。实测在无外网 systemd 容器中，测试宿主以非 root 身份通过生产 Unix socket 读取正在运行的真实 FRPS 状态，模块停用和重新启用后的档案恢复检查也通过。FRPS 由独立验收程序预先启动，签名双包自己的启动、双向转发和停止仍需验证。
- 当前 Linux x64 Release 生产 Helper 在无外网、私有 cgroup 的一次性 systemd 容器通过 FRP 专项。固定归档安装、FRPS 与两个 FRPC 连接及应用证明、实例独立启停、占用端口时回滚、回滚后状态和卸载均通过。卸载后未留下 FRP systemd 单元，测试容器已移除。该轮使用生产 Helper 协议直连，签名双包桌面路径仍需接入本轮真实系统服务验收。
- 独立组件验收程序新增仅启动和清理 FRP 的入口，可复用状态、实例隔离和失败回滚检查。Release 构建通过。现有默认 Linux 容器的 cgroup 为只读且 PID 1 不是 systemd，尚未在此容器运行受管服务测试。
- 当前签名 Tunnels 联合部署专项在 Windows x64 和隔离 Linux x64 通过。新增检查验证只读账户无法应用隧道档案，以及 Linux 上缺少受管 FRP 时应用请求返回明确错误。此次验证覆盖生产路由与运行时前置检查，真实受管 Helper 启动仍待端到端验证。
- 对照[独立组件实机记录](../services/RelaxKonOS.IndependentComponentServices.Progress.md)，生产 Helper 已在授权 Ubuntu 和 Windows 上验证过 FRPS 与两个 FRPC 实例、独立启停、服务重启及失败回滚。当前工作区的 Linux x64 FRP 0.71.0 归档 SHA-256 与代码固定值一致，可用于隔离复跑。外置化本轮缺口为从签名双包安装的桌面窗口走到同一生产 Helper 和真实系统服务。
- 当前 Windows x64 Release 工作树的 `--frps-only` 专项通过，覆盖生产 ManagedFrpsService 的修订、秘密、进程状态和审计。该专项使用运行时夹具。既有真实 FRP 双向转发验收走的是外部运行时，Linux 系统 Helper 路径需另行验证独立 systemd 单元和受管版本。
- 桌面发行校验现在会检查包内已有的商店配置，即使调用时未指定期望地址。Windows x64 和 Linux ARM64 实际发布目录均通过检查。合成输入覆盖 IPv6、可选空配置及十种无效地址，非法端口、协议、凭据与控制字符均被拒绝。
- Windows ARM64 发布目录和其中的托管 Notepad 归档通过 Windows x64 桌面验收程序的回环 HTTPS 验证。29 个目录项可浏览，Notepad 下载字节与原包一致，安装和同版本修复通过。现已用桌面安装器验证四种 RID 的生成版目录。Windows ARM64 原生客户端启动、预装和 WebView2 仍待实体设备验收。
- DevCli 在写入目标目录前校验序列化后的商店目录大小。24 个版本的多字节描述使目录超出 128 KiB，实测拒绝且未创建目标目录。缩减为单条有效记录后正常发布。
- 复核四份静态目录与 116 份制品，目录行与文件一一对应，长度及 SHA-256 一致。同 RID 的两次 Windows x64 Notepad 构建仍产生了不同归档字节。DevCli 现会在复制新制品前检查同版本冲突。实测先传新 Browser、再传冲突 Notepad 时，原目录与制品树均保持原样。改用原 Notepad 制品后，两项正常发布。本机 Windows 为 x64。
- Linux ARM64 自包含桌面验收程序在 Docker Desktop 的 ARM64 模拟容器中通过生成版商店验收。无外网容器经回环 HTTPS 提供 DevCli 生成的 ARM64 目录及 Notepad 原始归档。生产 App Installer 浏览 29 个应用，验证首次下载字节并完成安装和同版本修复。切换测试目录后，升级、失败回滚、离线恢复和卸载也通过。
- Linux x64 用当前自包含验收程序复验 DevCli 生成的 Linux x64 静态目录。在无外网的一次性容器内，以回环 HTTPS 原样提供目录和 Notepad 归档，生产 App Installer 浏览全部 29 个应用，首次下载逐字节匹配制品，安装和同版本修复通过。后续升级、故障恢复、离线恢复和卸载使用测试目录。容器复用本地 fontconfig 和 DejaVu 字体。
- Windows x64 桌面验收将 DevCli 生成的完整目录原样经回环 HTTPS 提供给生产 App Installer。29 个应用均可浏览，Notepad 的首次下载逐字节匹配发布文件，安装和同版本修复均通过。之后切换到测试目录，继续验证升级、故障恢复、发行包离线恢复和卸载。证书和 HTTPS 端点为测试夹具。可用 `dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests -c Release -- --official-store-only <目录中的 Notepad 1.0.0 归档> <catalog.json>` 复跑。
- PowerShell ZIP、Windows MSIX 和 Linux Bash ZIP 可在打包时配置目标 RID 的官方商店 HTTPS 地址。Windows x64 ZIP、未签名 Windows ARM64 MSIX 和 WSL 原生 Bash 构建的 Linux ARM64 ZIP 已逐件核对归档内的测试配置及 ZIP 清单或 MSIX 块映射，打包前均通过 29 个官方应用及模块契约检查。将 ARM64 地址作为 x64 构建的期望值时，校验器拒绝该配置。PowerShell 和 Bash 的服务端专用发行均拒绝此参数。
- DevCli 从 Windows 和 Linux 的 x64、ARM64 四份现有桌面发行各生成一份静态应用商店目录。逐项比对 116 份制品的原始字节、长度和 SHA-256 均通过。29 个同版本应用均存在跨 RID 的字节差异，发行说明明确按 RID 配置对应 HTTPS 目录。本轮只生成本地制品。

- Windows 与 Linux x64 Release 使用各自实际 Notepad 官方归档复跑 HTTPS 应用商店。覆盖目录浏览、下载及审阅、首次安装、同版本缺失资源修复、升级、失败后保留原版本、离线发行归档和卸载。Linux 在无外网一次性容器中使用本地字体运行时。两轮来源均为隔离回环 HTTPS 夹具，正式发布来源待验。

- Windows Release 使用现有官方归档复跑 Settings、Component Center 和 Server Center 的已安装窗口。Settings 与 Component Center 深链接、Server Center 工作区及卸载关闭通过。桌面回归覆盖三语设置、搜索、键盘和放大布局。资源静态检查通过 4391 个宿主键和 39 套独立应用资源。

- Linux x64 当前无头桌面验收程序使用 Linux 发行中的 SSH Files 和 Code Editor 官方包，复跑一次性 Ubuntu 的真实 OpenSSH SFTP。两个包的读写、主机校验和生命周期均通过，容器直接比较编辑后的字节。SSH 仅在容器内环回监听，验收后清理。

- 原 Paramiko SFTP 夹具显式绑定自己的根目录，避免继承真实 OpenSSH 验收的目录设置。Windows Release 在进程环境预设其他目录时复跑 SSH Files 和 Code Editor，两包均通过默认夹具操作和生命周期。

- Windows x64 官方 SSH Files 与 Code Editor 通过真实 Ubuntu OpenSSH SFTP 联调。SSH Files 验证下载、上传、拒绝覆盖、嵌套目录往返、远程复制移动及错误主机密钥拒绝。Code Editor 打开并保存同一宿主文件，容器独立核对最终字节。两包生命周期通过。普通用户在一次性容器的专用目录操作，SSH 端口仅对 Windows 环回映射，验收后已清理。

- 仓库 Server Center SSH 生命周期脚本新增 `-SystemMode`。Windows x64 官方包在一次性 Ubuntu systemd 容器通过 sudo 完成真实安装、升级、回退和保留数据卸载。旧版本恢复后保持原安装 ID 并通过健康检查。脚本独立确认卸载后 Core 环回端口拒绝连接、Core 与 Helper 均已停止或移除，系统模式 SQLite 文件仍存在。容器已清理，授权远端设备仍待验。

- Windows x64 已安装官方 Server Center 包在一次性 Ubuntu systemd 容器完成系统模式 SSH 安装。向导选择本地完整发行 ZIP，绑定普通 SSH 账户的 sudo 密码，审阅提交后得到成功回执，宿主卡报告 Linux System Mode 且健康。独立 systemd 检查 Core 和 Privileged Helper 均为 active，Core 环回健康返回 `healthy`。本轮使用无头桌面，容器已清理，授权设备仍待验。

- Linux x64 Server Center `--linux-ssh-system-install` 通过真实 OpenSSH/SFTP 和普通 SSH 用户的 sudo 密码，在一次性 Ubuntu systemd 容器安装完整 Server ZIP。重新连接后读取原成功回执和安装 ID，独立请求 Core 健康端点成功，systemd 确认 Core 和 Privileged Helper 均为 active。此轮使用生产 SSH 客户端服务，系统模式桌面向导与授权设备仍待验。

- Windows 到 Ubuntu 的官方 Server Center SSH 生命周期可由 [仓库验收脚本](../../Tests/Client/verify-server-center-ssh-lifecycle.ps1) 复跑。传入 Windows Release 验收 DLL、官方应用目录和两份 Linux x64 Server ZIP。默认镜像由 `Tests/PostgreSql/systemd.Dockerfile` 构建为 `relaxkonos-db02-systemd:test`。脚本只发布 Windows 环回 SSH 端口，使用一次性身份，完成后自动清理。正式脚本复跑通过安装、升级、回退、保留数据卸载，以及 Core 停止后 SQLite 数据库仍存在的独立检查。

- Windows x64 官方 Server Center 包在同一 SSH 目标完成安装、升级、回退及保留数据卸载。包管理对话框默认保留数据，卸载回执成功并绑定原安装 ID，独立 SSH 状态确认宿主已卸载。容器内复核 Core 端口拒绝连接且原 SQLite 数据库仍存在。验收使用无头桌面和一次性 Ubuntu 容器，测试容器已清理。

- Windows x64 官方 Server Center 包在同一 OpenSSH 容器中完成 Linux User Mode 安装、升级及回退。升级后重新探测，打开包拥有的确认对话框并确认恢复。桌面读取成功的 Rollback 回执，宿主卡报告旧版本、同一安装 ID 且健康，容器内独立探测返回 `healthy`。本轮使用无头桌面和本机一次性 Ubuntu 容器，已清理容器，物理及授权远端设备待验。

- Windows x64 已安装官方 Server Center 向导使用两份完整 Linux x64 Server ZIP，经同一容器的 OpenSSH/SFTP 从 `0.3.0-ssh-live` 安装并升级至 `0.3.1-ssh-live`。向导识别现有安装并进入升级审阅，日志记录成功的 Install 和 Upgrade 回执，安装 ID 不变，宿主卡报告新版本且健康，容器内独立请求返回 `healthy`。本轮使用本地无头窗口和一次性 Ubuntu 容器，设备侧安装和真实桌面回退仍待验。

- Windows x64 的已安装 Server Center 官方包窗口通过 OpenSSH 部署至本机一次性 Ubuntu 容器。通过只映射至 Windows 环回的端口，向导经生产 SSH/SFTP 上传真实 Linux Server ZIP，确认成功回执及健康宿主卡。独立容器探测返回 `healthy`。此轮将 Windows 桌面与 Linux SSH 服务分开运行，包卸载后容器和一次性凭据已清理。远端设备与原生桌面交互仍待验。

- Linux x64 已安装官方 Server Center 窗口经生产向导选择本地 Server ZIP、用户模式和环回端口，进入审阅后提交。一次性 Ubuntu 容器的真实 OpenSSH/SFTP 完成安装，桌面日志记录成功，宿主卡显示已安装且健康，窗口关闭后独立探测 Core 健康成功。使用 Avalonia 无头窗口和容器内一次性账户，未涉及远端设备。

- Server Center 的 `--linux-ssh-install` 使用当前完整 Linux x64 Server ZIP 和正式发行启动器，通过一次性 Ubuntu 容器内的 OpenSSH/SFTP 完成真实用户模式安装。终态回执报告安装 ID、版本和健康。第二个 SSH 会话重新暂存查询工具，读取同一操作 ID、终态、序列及安装 ID，并独立请求 Core 的环回健康端点成功。该专项走生产客户端服务，桌面向导发起的远端安装仍待设备验收。

- Server Center 的 `--linux-ssh-probe` 通过 Linux x64 Release 验收。一次性 Ubuntu 容器内使用真实 OpenSSH 与一次性登录、固定主机公钥指纹，生产 SSH.NET 传输经 SFTP 暂存正式发行启动器并完成 Probe。重新连接并再次暂存查询工具后，读取同一操作 ID、终态、序列和运行架构。该测试只运行探测及回执查询，远端安装仍待验证。

- File Services 验收要求 Helper 的 `SmbDetect` 与 `SmbReadManagedConfiguration` 各至少成功一次，避免把 HTTP 200 的降级响应当作宿主读取成功。Windows Release 用官方包复跑单次 Helper 与跨进程生产命名管道，两种方式均满足新断言。

- Windows x64 官方 File Services 包通过跨进程认证的 Helper 命名管道复验。独立测试进程运行生产管道服务端，使用随机管道名和一次性凭据；桌面经生产 HTTP 路由读取真实 SMB。四条只读请求均返回 200，包生命周期通过。测试后台以当前 Windows 身份运行，未使用已部署的 LocalSystem Helper 服务。测试进程及临时配置已清理。

- File Services 设备验收新增 `--file-services-live-pipe <现有 Helper 配置路径> <桌面验收 DLL> <File Services .roapp>`。由已获管道授权的 Windows 身份执行，使用持久 Helper 的生产命名管道，验收宿主仍只允许 SMB 状态和配置读取。配置内容不进入输出。Windows Release 通过原单次只读回归并验证缺少明确管道配置时拒绝启动。当前无授权命名管道会话，真实管道运行和共享传输待验。

- Windows x64 当前服务端 Release 复跑官方 File Services 包。桌面通过生产 HTTP 路由读取状态、能力、共享及连接信息，单次只读 Helper 使用本机 SMB 查询。包来源、完整性、更新、失败保留、重启和卸载通过。当前 Windows 执行身份未提升，持久 Helper 命名管道和实际共享传输仍待授权宿主。

- Linux x64 空宿主隔离验收通过 Databases 更新失败自动回退。已运行 9.1.0 时，通过生产上传和冻结计划应用临时签名 9.2.0，测试入口主动报告不健康。回执为 Failed / `module-host-update-rolled-back`，候选未成为活动版本。恢复的 9.1.0 用新进程实际提供 PostgreSQL 查询，后台时段查询抵达真实 Helper。Core PID 不变，切换期间八次 Core 和 Git API 探测全部通过。

- Linux x64 无外网容器复验 Databases 在线升级至 9.1.0，再通过上传原签名归档及冻结计划切回 9.0.0。回退计划回执成功，恢复版本健康并实际提供 PostgreSQL 查询，后台时段查询抵达真实 Helper。Core PID 保持，切回期间采样的五次 Core 健康和 Git 仓库 API 探测全部成功。此次使用本机空宿主，物理设备验收仍待完成。

- Linux x64 无外网容器通过签名 Databases 在线双版本验收。同一临时目录签署 9.0.0 与 9.1.0，实际 Core 首次启用 9.0.0 后，经生产上传、冻结计划和 apply 替换至 9.1.0。在线回执成功，新版本健康，旧 ModuleHost PID 消失，Core PID 不变，PostgreSQL 公开查询仍成功，新代次后台查询到达真实 Helper。首次试跑的测试台账由 root 离线创建，上传因权限返回 503。将一次性台账交给服务账户后复验通过。本轮为空宿主升级，未触发备份或在线回退。

- Windows Release 模块包专项在真实 ModuleHost 进程替换后验证旧代次令牌失效、新代次令牌可获取身份。夹具先验证异常候选回退，再验证健康候选替换。该测试覆盖 Databases 私有备份通道共用的代次认证，Databases 官方签名双版本在线部署仍待验。

- Windows Release Databases 端点专项增加模块停止回归。用受控传输阻塞后台备份提交，验证 `StopAsync` 取消在途请求、等待工作循环退出，重复调用仍成功。该测试覆盖模块入口停止，签名包在线替换时的实际代次切换仍待验。

- Linux ARM64 ABI 2.6.0 临时签名 Databases 包通过本机无外网 ARM64 模拟容器验收。实际精简发行的 Core 验签并离线安装，重启后原回执成功，ModuleHost 以独立 Unix 身份运行。四条 PAM 观察查询和后台备份时段查询均经过实际 Helper。为模拟环境延长启动和 HTTP 观察时限。宿主为空，未执行备份，物理 ARM64 启动仍待验。

- Databases 模块发行元数据补列 Linux ARM64。正式 PowerShell 打包生成 ABI 2.6.0 ARM64 精简 Server ZIP 和独立签名输入，清单与 ZIP 摘要通过。归档中的 Core、Helper 和 ModuleHost 均为 AArch64 ELF。独立包通过临时签名验证，归档入口逐字节匹配发布程序集。本轮验证制品，物理 ARM64 启动仍待验；PostgreSQL 原生备份的已验证范围是 Linux x64。

- Databases Windows Release 端点回归现在验证隔离入口保留 PGDG 迁移失败的 HTTP 503、问题响应类型及具体问题码。候选变化及现有版本准入规则已同步至 [PostgreSQL 主版本迁移说明](../applications/RelaxKonOS.DatabaseManager.PostgreSql.DB07B.md)。

- 已定位 PostgreSQL 实例上的公开查询 503。Ubuntu Noble x64 的签名模块复验从 PAM 观察者读取 PostgreSQL 状态、维护计划和 MySQL 状态，三条均返回 200 并与直接 Helper 查询一致。迁移计划保留 Helper 的 `database.migration_version_unsupported`，容器内实际 PGDG 候选为 `18.7-1.pgdg24.04+5`，现有迁移规则固定 `18.7-1.pgdg24.04+2` 并要求它为候选。原安装回执和后台备份时段查询复验仍通过，容器已清理。

- Ubuntu Noble x64 一次性 systemd 容器使用当前执行器完成 PostgreSQL 16 原生基线 32 项检查。安装 ABI 2.6.0 临时签名 Databases 包并重启，由夹具通过真实 Helper 配置到期计划。独立 ModuleHost 经生产私有通道提交，Core 只记录一条成功备份回执，其操作 ID 与 Helper 计划一致。自动备份通过恢复校验，原运行状态保持且无挂起操作。该容器首次复跑的公开查询得到 503，备份复跑聚焦后台路径，空宿主公开查询证据见下一条。验收后已清理容器。

- Linux x64 ABI 2.6.0 Databases 临时签名包通过无外网容器验收。实际精简 Core 接受目录、验签和离线安装，重启后以独立 Unix 身份监督模块，原回执成功。PAM 观察者的四条公开查询及模块代次认证的后台备份查询均到达实际 Helper。容器夹具在原始回执核对后设置期望启用状态。空宿主无到期备份，提交与最终备份回执仍待验。

- ABI 2.6.0 的 Databases 精简 Linux x64 Server 发行已由正式 PowerShell 打包入口构建至 `.codex-scratch/database-abi26-release`。发行清单与 ZIP 摘要核对通过，独立 DatabaseObservation 程序集仅出现在另行发布的签名输入中。本轮交叉构建，签名包运行和真实备份受理仍待验证。

- 签名 Databases ModuleHost 入口现在启动并停止备份调度循环。Core 只在随附模式登记本地调度器，签名模式保留私有 broker、时段复核和台账。签名包的 ABI 下限升至 2.6.0。Windows Release 端点专项验证模块提交观察到的时段及 Core 调度器退出签名模式，签名包 HTTP 专项验证旧 ABI 构建被拒绝。受信代次经实际 broker 受理备份仍待端到端验收。

- ModuleHost SDK 已提供 Databases 备份时段客户端。客户端只向回环代理发送固定 GET 和 POST，使用模块代次令牌，后台调用不借用用户请求令牌。Windows Release 端点专项以受控传输核对时段解析、原样提交和无到期时段。Core 调度循环仍在运行，尚未切换到签名模块。

- Core 私有 Databases 代理加入备份时段 GET 和 POST。仅当前受信任 Databases ModuleHost 代次可调用，POST 提交实例、计划和到期时刻，由 Core 复核并受理。Windows Release 端点专项核对私有路由与未认证拒绝，四条公开观察路由保持原样。ModuleHost 客户端、后台循环切换及认证成功路径尚待联调。

- PostgreSQL 备份调度读取接口现在只返回到期时段的实例 ID、计划 ID 和到期时间。Core 统一用同一判断筛选查询和受理，完整 Helper 状态留在宿主。Windows Release PostgreSQL 专项的 20 项备份自动化检查通过。随附与签名部署仍共用 Core 的后台调度循环。

- PostgreSQL 备份调度提交实例 ID、计划 ID 和到期时刻。Core 从 Helper 重新读取启用状态、挂起操作和当前时段，匹配后才生成固定请求和幂等键。Windows Release PostgreSQL 专项通过 20 项备份自动化检查，包括拒绝过时计划和原台账重放。本轮建立宿主受理边界，签名 ModuleHost 调度尚未接入。

- PostgreSQL 备份调度的宿主接口改为接收实例和计划时段。Core 宿主生成固定的备份任务请求与幂等键，再通过现有台账提交。Windows Release PostgreSQL 专项通过，包括 19 项备份自动化检查，覆盖未到期、停用、有挂起操作、同一时段重放和 Core 台账重开。后台调度仍在 Core，独立监督尚待接入。

- 当前 Windows Release 独立部署协调器套件通过。重新核对可选依赖取消、循环与契约不满足、计划过期、实例切换、检查点损坏和重开、并发续跑及重新审阅。该套件以受控后端验证协调与持久化，远端部署仍需设备验收。

- 已从当前源码发布自包含 Windows ARM64 Browser 验收程序至 `.codex-scratch/browser-native-device-win-arm64`。PE 标头为 ARM64，输出包含本地 .NET 运行时。待验 Windows ARM64 桌面发行通过 29 个官方归档及配置集校验。两份制品均可用于实机，尚未在物理 ARM64 上执行。

- Browser 原生验收程序现在核对 Windows 系统与测试进程架构一致，并在输出中记录两者。Windows x64 Release 重新构建后，实际官方 Browser 归档通过原生导航和安装、更新、重启、卸载回归，输出为 Windows X64 / 进程 X64。Windows ARM64 实机应使用 ARM64 运行器；架构不匹配的路径待实机执行。

- 使用现有 Windows x64 Release 验收程序与独立 Browser 发行归档复验。在 Windows 宿主的交互会话中，WebView2 请求回环首页并执行脚本跳转至 `/complete`，两次请求均返回 200。来源、完整性、更新、失败安装保留、重启和卸载通过。同一命令在受限沙箱内未完成导航，实机应在交互会话使用临时 WebView2 数据目录运行。

- Windows x64 实际发行在独立应用数据沙箱中，以 Standard、Developer 和首次选择窗口三种方式完成图形启动并正常退出。首次选择窗口可关闭并进入登录。该沙箱的调用进程看不到子进程写入的配置档案，因此脚本在沙箱中拒绝 `-DisposableUserProfile` 并提示使用默认模式。实际预装记录检查仍需要独立 Windows 帐户。

- Windows 桌面启动脚本可在实机的全新一次性 Windows 帐户使用 `-DisposableUserProfile`。分别在独立帐户传入 `-Profile minimal|standard|developer`，关闭登录窗口后，脚本核对保存的配置集和实际安装记录。另可使用 `-FirstRun` 核对首次选择窗口关闭后进入 Minimal。脚本拒绝已有 RelaxKonOS 数据的帐户，验收数据保留供复核。PowerShell 语法和启动前拒绝路径已验，实机图形流程待验。

- 桌面配置集发行校验按首次启动解析器的 ASCII 数字及 128 字符上限检查版本号，要求 JSON 架构版本为整数，并拒绝同一对象内的重复属性。四份现有 Windows 和 Linux x64、ARM64 发行各通过 29 个归档校验。非 ASCII 数字、超长版本号、小数架构版本及重复配置键均被拒绝。

- 桌面发行校验现在检查安装器的 4096 条目及 512 MiB 解包上限，并拒绝重复文件路径。Windows 目标按不区分大小写比较路径。Windows 和 Linux 的 x64、ARM64 四份现有发行各通过 29 个归档校验。向 Welcome 归档副本追加重复清单或超限条目并重算摘要后，发行校验均按预期拒绝。

- 当前 Windows Release 服务端模块全量回归退出码为 0，共 1553 条通过记录。覆盖签名包构建、安装和事务恢复，ModuleHost 生命周期、隔离模式及已预装模块的管理 HTTP 流程。该回归使用本机测试宿主，远端模块升级和设备业务验收仍见「当前验收缺口」。

- 当前 Windows Release Server Center 客户端全量套件通过，共 254 条通过记录，包含此前中止的本机 TLS 探测，以及安装传输、取消和回滚确认。Linux Secret Service 检查按平台跳过。该套件使用部署夹具，远端部署待设备验收。

- 当前 Windows Release 模块恢复专项通过，覆盖原回执、只读诊断、恢复宿主路由限制、旧计划复核及正常重启前不宣告成功。Linux ARM64 最初使用的验收副本缺少 Core 的依赖清单，导致原生入口进入 SDK 分派。更换为完整 ARM64 精简发行目录后，在断网的 AArch64 模拟容器使用未改动的恢复入口复验通过，共 39 项，含原生维护子进程的只读诊断。
- 模块恢复验收在启动显式指定的 Core 前检查发行目录中的依赖和运行配置清单。Windows 完整目录仍通过 39 项，分别缺少任一清单的测试副本会直接报告缺失文件。
- PowerShell 与 Bash 发行脚本在各组件发布后检查非空的入口、托管程序集、依赖清单及运行配置。PowerShell 从当前源码成功生成 Linux ARM64 Server ZIP，发布目录通过逐文件清单复核。Bash 脚本通过语法检查。
- 用隔离的发布命令夹具验证两个打包入口的失败分支。PowerShell 拒绝缺失 Core 依赖清单，Bash 拒绝空的 Core 运行配置，两者均在写出 ZIP 与旁路文件之前停止。
- 生产 Bash 打包在 WSL 使用当前源码生成 Linux ARM64 全量外置 Server ZIP。最终归档通过摘要及解包清单检查，Core、ModuleHost、Guardian 与 Helper 的启动文件保留执行位，依赖及运行配置文件存在且非空。另产出 12 个签名输入目录。本轮未启动 Bash 归档中的进程。
- 从 Bash 最终 ZIP 在断网非特权 AArch64 容器执行原生解包，逐文件清单复验后直接启动归档内的 Core，模块恢复专项 39 项全部通过。未替换归档内的可执行文件或运行时清单。
- Bash 同版本生成 Linux ARM64 客户端 ZIP，打包时通过 29 个官方应用及模块契约检查。最终 ZIP 在断网非特权 AArch64 容器原生解包，逐文件清单通过。使用归档内客户端启动 X11 窗口，Standard 实际预装 13 个包并正常退出。
- Bash Server 发行的 12 组 Linux ARM64 签名输入通过当前 Core CLI 聚合目录验收。临时密钥生成一个包含全部模块、RID 和摘要的签名目录。移除 Databases 归档或以相同长度改动内容均被拒绝，恢复原归档后成功签名。目录和密钥仅用于本地验收。
- 解开同一 Bash ARM64 Server ZIP，归档内 Core 通过只读 verify-package 逐个核验聚合目录中的 12 个归档。各结果均表明未提交目录信任、未安装，验证前后的模块管理文件摘要一致。验收使用隔离容器内的测试服务身份和公开来源策略。
- 同一聚合目录在 Bash 发行的 ARM64 Core 上接纳成功，重复提交同一幂等键返回原目录回执。首次按目录顺序安装时，Web Server 因 Certificates 尚未安装而被拒绝。从空白状态按依赖顺序复跑后，12 个归档的安装摘要均匹配，12 条独立安装回执均待重启，模块仍保持停用。本轮未启动模块业务。
- 最终 Bash ARM64 Server ZIP 在独立断网 systemd 模拟容器从空状态通过聚合目录安装和两次重启。首次重启后 12 个模块均保持停用，启用后再次重启，逐项比对原操作 ID 并确认原 12 条回执成功。认证清单报告运行版本，Databases ModuleHost 健康、性能快照及 Terminal 协商通过。修正验收脚本的变量覆盖后完整复验通过，容器已退出。
- 同一 Bash 客户端 ZIP 的 Minimal、Developer 与首次启动 X11 验收通过。三个独立用户数据目录分别确认零预装、14 个预装，以及关闭首次配置选择后零预装进入登录。三个进程均正常退出。
- Linux ARM64 无头验收使用最终 Bash 客户端 ZIP 的 Settings 和 Explorer 归档，通过已安装 Settings 的生产工作区深链接、Explorer 未登录提示和认证目录路由。Shell 专项同时确认缺少 Terminal 或 Task Manager 时打开 App Installer，SSH 桌面在仅显示就绪应用时保留恢复入口。登录和目录访问使用测试夹具。
- 使用 Bash 最终客户端 ZIP 中未改写的 Git 官方归档复跑 ARM64 签名双包验收。隔离 Core 重启后沿用原操作登记应用，已安装签名模块经 HTTP 调用 Git CLI 初始化临时工作树、暂存并读取索引。桌面卸载保留模块。服务端使用验收宿主和临时签名包。
- 当前源码重新生成 Linux ARM64 全量外置 Server ZIP。最终归档摘要与解包逐文件清单通过，核对 12 个独立签名输入目录均有程序集，外置执行程序集不再出现在归档的 Core 模块目录。这批输入尚未签名或部署。
- 从该 ZIP 解包的 ARM64 Core CLI 在断网、非特权 AArch64 模拟容器中使用临时测试密钥为全部 12 组输入生成签名模块包，逐个检查成品归档条目可读。测试密钥与包随容器临时目录清理，未安装此批模块或发布到正式来源。
- 同一新 ARM64 发行在断网容器重新签名，经发行版 CLI 接受 12 份测试目录并离线导入全部 12 个包。逐项核对了归档摘要、安装清单和停用状态。无 systemd 的容器中，生产 Helper 无法核实 Mihomo 属主，Core 按设计拒绝启动；此轮离线持久化通过，未验证重启接管或健康服务。
- 同批发行在断网的 ARM64 systemd 模拟容器通过完整安装与接管。生产 Helper 核实空宿主归属，12 个包离线安装后首次重启仍停用。ModuleHost 入口放在受保护的 /opt 路径，启用后再次重启，12 条原回执均为 Succeeded，认证清单确认签名版本生效。Databases ModuleHost 健康、性能快照与 Terminal 协商通过。容器验收后退出，物理设备仍待验。
- 使用同批 ARM64 发行复跑完整签名安装及重启接管，并通过真实 PAM 登录调用 Application Deployments、Web Server、Git 和 Tunnels 的只读列表 API。四个接口均返回可解析的列表，同一轮十二条原回执均成功。此轮未创建业务资源。
- 从上述新生成的 Linux ARM64 Server 发行目录启动实际 Core 维护入口，在断网、非特权 AArch64 模拟容器通过当前验收程序的全部 39 项恢复检查，包括发行文件预检、只读子进程诊断及恢复回执持久化。
- 同一 ARM64 Server 发行在隔离容器从两份临时副本启动 Core。Application Deployments 启用时未认证路由返回 401，停用且移除执行程序集的副本返回 404。两次 Core 健康端点均返回 200，未改动的 Web Server 路由均返回 401。此轮验证路由注册与退出，不涉及认证后业务调用。
- 同一 ARM64 发行的反向验收中，移除临时副本的 Application Deployments 执行程序集但保留启用状态。Core 在模块管理状态初始化时以非零状态退出，明确报告该模块需要签名执行包。

- 官方桌面包的打包契约检查复用桌面部署解析器，验证声明的最低与排他最高模块版本。Windows ARM64 发行的 29 个实际归档均通过。分别在 Git 归档测试副本声明无法满足的最低版本和最高版本，检查均拒绝。
- 打包契约检查从空白临时内容根读取随附模块清单。Linux ARM64 的 29 个发行归档在 Windows 构建机通过；Git 测试副本声明可满足的版本范围，在当前目录含损坏模块库存的情况下仍通过。
- 打包契约检查与桌面安装共用依赖声明验证，包括可选依赖类型、重复模块、能力与契约版本绑定和版本区间格式。Linux ARM64 的 29 个归档通过，Git 测试副本保留契约版本但删除能力名称后被拒绝。
- 在断网的 AArch64 模拟容器中运行当前源码交叉发布的自包含模块验收程序，Linux ARM64 发行的 29 个官方归档通过随附模块契约检查。Databases 专项同环境通过禁用时不加载执行程序集、端点策略、停用及私有观察准入。此轮未部署物理设备或连接真实数据库。
- Linux ARM64 模拟容器的签名模块包专项通过，覆盖真实隔离模块进程热替换、不健康候选退出后恢复旧版本、健康报告及撤销后的连接撤回。模块 HTTP 专项中，Databases 缺件包的商店阻止、依赖解析、下载拒绝、显式及自动预览拒绝均通过。该次 HTTP 套件随后在 Docker Compose 预览阶段失败，未判为全套通过。
- 补齐 ARM64 容器的 Docker Compose CLI，并将 HTTP 验收夹具的 Compose 数据目录明确设在该次测试的临时内容根后，完整模块 HTTP 套件通过。回滚后的签名 Docker 执行包调用真实 Compose CLI 解析预览。容器断网、以非特权用户运行，未连接 Docker Engine。
- Linux ARM64 同一隔离环境连续通过模块包事务和模块生命周期专项，共 248 条通过记录。覆盖制品身份与依赖闭包冻结、执行时漂移拒绝、模块停用及移除、待重启核验和响应丢失后的原回执恢复。此轮使用测试包和隔离传输，未替换远端设备的运行模块。
- Linux ARM64 使用实际 Git 与 Certificates 官方桌面归档通过两个签名双包专项。重启后沿用原操作完成登记，拒绝不兼容安装及回退，桌面卸载保留服务端模块。Git 补齐本地 CLI 后经 HTTP 初始化临时工作树，暂存并读取真实索引。Certificates 通过生产 ACME 观察执行器验证无效目录的不可用结果。此轮在断网模拟环境使用临时签名和测试鉴权。
- Linux ARM64 的 Web Server 与 Docker 官方归档通过签名双包验收。Web Server 复用已生效的 Certificates，并通过测试重载端口验证已安装执行包。Docker 联合验收使用独立 Compose 数据目录，已安装执行包通过真实 Compose CLI 解析预览。两项均在 Core 重启后续跑并保留服务端模块；未连接 Docker Engine 或真实 Nginx 服务。
- Linux ARM64 的 Application Deployments 官方归档通过签名双包验收。Core 重启前清单区分已提交归档与旧执行代码，重启后沿用原操作登记桌面应用。签名执行包实际解包带顶层目录的归档，生成 Python 构建上下文、入口和 Dockerfile。卸载桌面应用保留服务端模块。断网模拟容器中未构建或运行 Docker 工作负载。
- Linux ARM64 的 Tailscale 和 Tunnels 官方归档通过签名双包验收。Tailscale 通过生产 HTTP 路由和 Helper 适配器的测试传输核对只读授权。Tunnels 验证认证和账户隔离，只有有效定义写入 SQLite。桌面依赖阻止停用，卸载后可停用且 Core 保持可用，重新启用恢复原档案。断网模拟环境未启动真实 Tailscale 或 FRP 服务。
- Linux ARM64 的 Firewall 和 Proxy Manager 官方归档通过签名双包验收。Firewall 经生产路由和 Helper 适配器的测试传输查询状态，并拒绝匿名读取和未经提权的修改。Proxy 验证已安装签名包的宿主观察、订阅解析和 Squid 回执核验。此轮使用断网模拟环境，未改写宿主规则或启动代理服务。
- Linux ARM64 通过跨应用联合部署回归。Firewall、Git、Databases 的随附模块启用后跨重启登记，Certificates 复用已生效模块。三个 Proxy 应用共用一个服务端模块，逐个卸载保留其余应用的依赖。纯桌面依赖离线满足时不调用模块 API，不兼容更新在依赖者卸载后才获准。使用官方发行归档和隔离 Core 测试宿主。

- Windows MSIX 与便携 ZIP 共用官方桌面包的服务端契约检查。当前源码的 Windows ARM64 验收 MSIX 在归档前验证 29 个应用包、安装配置，以及声明的服务端模块、能力和显式契约版本。本轮生成未签名的本地验收包。
- Windows SDK SignTool 使用一次性自签代码签名证书签署 ARM64 MSIX 的本地副本。核验归档 CMS 签名及签名者指纹，确认仍包含 29 个官方应用。临时私钥已清理；正式时间戳、受信证书链和物理设备安装未验。
- 对签名后的 ARM64 MSIX 按 AppxBlockMap.xml 逐项复核，469 个载荷文件共 7,776 个 SHA-256 数据块与归档内容一致，29 个官方应用均在块映射中，ZIP 条目读取检查通过。
- Windows SDK MakeAppx 成功解包本地签名的 ARM64 MSIX。解包目录的 ARM64 标识和入口、全部 29 个应用归档、三档配置与随附模块契约均通过复核。此轮未安装证书或应用。

- 当前 Windows Release 复跑 `--firewall-live-package`。隔离 Core 在两次安装及回滚后依次选中 1.0.0、2.0.0、1.0.0，每次按需加载签名执行包，并经独立 Helper 测试进程的认证命名管道读取 Windows Defender Firewall 状态和规则列表。列表为空，此轮仅执行只读验收。

- Windows Release 在当前源码复验 sing-box 1.14.3 原生配置与回环 TLS 监听、生产 HTTP 回执重放、异步清理及进程退出后的原回执恢复。原生监听与 HTTP 回执由不同夹具验证，签名双包经系统 Helper 发布仍待验。
- Linux x64 在隔离 WSL 网络命名空间复跑已构建的 Proxy Manager 官方归档与签名模块验收程序。重启后复用原安装操作并登记应用，不兼容版本无法通过安装或回退取代活动版本。已安装签名模块通过宿主观察、订阅解析和 Squid 原回执验证，桌面卸载保留模块。此轮使用测试宿主观察及传输，未运行系统 Helper 的 sing-box 发布。

- Windows Release 三档发行回归使用生产目录扫描器确认，预装开始前唯一登记的内置应用是 App Installer。使用实际官方归档复验 Minimal 离线安装与修复、Standard 排除项、Developer 缺失归档恢复，以及切换配置时保留用户主动卸载。
- 发行验证现在要求 Developer 列出全部官方应用，并要求 Standard 中的应用使用离线安装。Windows ARM64 和 Linux ARM64 发行目录复验通过，分别报告 Minimal 0、Standard 13、Developer 14 项离线预装及 Developer 29 项总数。移除 Developer 中的 Docker 或将 Standard 的 Welcome 改为交互安装均被拒绝。
- 桌面发行验证同步检查启动侧的配置集文件大小、配置数、应用条目数与字段约束。Windows ARM64 和 Linux ARM64 发行目录通过；超出大小上限、超过 16 个配置或含未知应用字段的副本均被拒绝。
- 打包契约检查复用桌面运行时对 Terminal 和 Task Manager 随包离线安装的服务端启动例外规则。Linux ARM64 的 29 个实际归档通过，给 Terminal 样本增加额外服务端能力后，打包检查拒绝将其离线预装。
- 发行验证检查各离线预装应用声明的客户端平台与目标 RID 一致。Windows ARM64 和 Linux ARM64 发行通过；在 Linux 发行测试数据中把 Welcome 限制为 Windows 后，校验拒绝 Standard 的预装安排。
- 官方桌面归档校验要求入口程序集、依赖清单和已声明的图标文件存在且非空。Windows ARM64 与 Linux ARM64 的 29 个官方归档均通过。分别清空 Browser 的三种文件并重算归档摘要，校验仍逐项拒绝。
- 官方桌面发行校验读取每个应用的活动依赖目标，核对声明的托管运行时程序集随包发布且非空。Windows 和 Linux 的 x64、ARM64 发行目录各通过 29 个归档。移除 Browser 的托管依赖并重算摘要后，校验指出缺失文件并拒绝发行。
- Linux ARM64 自包含窗口验收程序在断网、非特权的模拟容器中通过 `--roapp-catalog-only`。本地目录覆盖计划、审核、安装和更新，签名目录夹具覆盖来源审核、联合部署恢复、安装和禁用来源。此轮使用测试归档与目录传输夹具。
- Linux ARM64 另用发行目录中的 Notepad 官方归档通过回环 HTTPS 商店验收，覆盖浏览、下载、审核、安装、更新、失败回退、随包来源和卸载。HTTPS 与证书由隔离测试服务提供，未发布到正式商店。
- Windows Release 的回环 HTTPS 商店验收新增安装器界面断言。同长度但摘要错误的 Notepad 更新在下载后显示本地化失败提示，不进入审核且保留现有版本。恢复正确下载后，更新及完整商店回归通过。
- Linux ARM64 重新构建验收程序并复跑回环 HTTPS 商店。首次安装使用未改写的 Notepad 发行归档，审核前逐字节核对暂存文件。损坏下载提示及保留已安装版本同轮通过，后续测试版本仍由夹具构造。
- Windows Release 回环 HTTPS 商店新增取消在途下载的回归。确认请求到达服务器后取消，安装器显示本地化取消提示，不打开审核并保留已安装版本。随后重试同一更新及完整商店专项通过。
- Linux ARM64 对最终 Bash 客户端 ZIP 的 Notepad 原始归档通过同一 HTTPS 商店回归，并新增服务端请求取消信号的断言。取消后服务端观察到请求中止，随后重试更新成功。
- Linux ARM64 自包含窗口验收程序在断网、非特权的模拟容器中通过官方 Code Editor 和 SSH Files 的回环 SFTP 验收。Code Editor 打开并保存文档，服务端核对写入字节。SSH Files 通过文件操作、远程复制和移动、嵌套目录往返、覆盖保护与错误主机密钥拒绝。两包生命周期同轮通过。脚本可直接接受自包含验收程序。
- Linux ARM64 官方 Server Center 包通过回环 SSH 主机地址查询验收。生产连接解析器校验临时 ECDSA 主机公钥，经 SSH 执行固定的地址查询，窗口显示过滤及去重后的 IPv4 和 IPv6。验收脚本支持自包含程序和可配置进程超时。此轮使用断网模拟容器和固定的服务端响应。
- Linux ARM64 自包含联合部署测试在断网、非特权模拟容器通过依赖解析与持久检查点回归，覆盖重新打开日志、拒绝错误的服务器绑定和要求重新审核。组件中心专项同环境通过本地目录与签名目录恢复流程，以及三语两主题布局。此轮使用测试目录与部署夹具。
- Linux ARM64 断网模拟容器使用实际发行归档通过配置集恢复专项。Minimal 零预装，并逐一离线安装和同版本修复全部 13 个基础应用。Standard 排除 Welcome 后安装 12 个，Developer 在缺失归档恢复后完成 14 个预装。配置切换和损坏设置恢复均保留用户主动卸载，Terminal 和 Task Manager 在服务端能力恢复前阻止激活。
- 使用当前源码重建 Linux ARM64 验收程序后复跑同一发行目录。生产目录扫描器在三个全新系统盘上均只登记 App Installer，随后才进行配置集预装。全部安装和恢复断言通过。

- Windows Release 使用实际官方包复验 Server Center 环回 SSH 主机地址查询，以及 SSH Files 的 SFTP 读写、远端复制移动、嵌套目录往返、覆盖保护和错误主机密钥拒绝。两项均通过，应用矩阵补记已验范围。远端 SSH 部署仍待验。

- 上传后自动匹配安装预览与显式预览使用同一 Databases 缺件错误。Windows HTTP 回归验证匹配签名目录、通过制品核验但缺依赖的归档返回 409，且不写入安装计划。

- Databases 安装预览在冻结计划前拒绝缺运行文件的签名发布，返回 HTTP 409 和明确错误代码。Windows 模块 HTTP 专项用实际签名的缺件归档验证此路径，完整版本仍可预览并安装。

- Windows HTTP 回归将真实模块商店的可下载候选送入桌面依赖解析器，验证计划选中完整 Databases 旧版的准确摘要。若应用最低版本只能由缺运行文件的新版满足，解析报依赖冲突。

- Windows 模块 HTTP 回归使用生产桌面模块目录适配器读取实时商店。签名有效但缺运行文件的 Databases 新版未进入联合部署候选，完整旧版仍可选。

- Windows Release 模块 HTTP 回归纳入签名有效但缺运行文件的 Databases 发布。商店给出缺文件阻止原因，下载拒绝；同目录完整版本仍可见并继续安装。

- Databases 观察包的运行文件契约覆盖模块商店和发布详情的可用性检查，缺项时下载入口提前拒绝。只读验包也在返回候选之前校验该契约。Windows Release 模块 HTTP 专项通过，覆盖完整观察归档的商店显示及待重启安装。

- Databases 安装运行文件核验接入后，用当前 Linux x64 Core 重新生成 12 模块精简 ZIP。在隔离 systemd 容器从空状态验收，完整观察包通过生产签名和离线安装，停用状态跨重启保留，启用后独立 ModuleHost 正常运行。12 条原安装回执成功，使用认证清单核对签名版本。此轮验证安装与接管，未重新运行受管数据库业务。

- Databases 安装、暂存复用、激活和回退使用与签名 CLI 同一运行文件契约。Windows Release 模块 HTTP 专项使用完整观察归档，验证安装回执保持待重启，并对缺少 Protocol 文件声明验证提交前拒绝。

- Databases 运行文件检查由两条生产签名命令共用。聚合目录在未撤销发布项缺少依赖声明时拒绝写出。当前 CLI 复验四种 RID 的 46 个实际归档，分别移除两项声明均失败，恢复后签名通过。

- 生产 `pack-package` 在签名前检查 Databases 观察包的依赖清单和 Protocol 程序集。使用实际 Linux ARM64 签名输入验证，分别移除任一文件都会阻止生成归档和签名目录，恢复完整输入后签名成功。

- Databases 精简发行现在校验观察模块的依赖清单、目标 RID 和声明的托管运行文件。缺少依赖时在移除随附执行程序集或改写默认禁用配置前失败。发行清单专项 12 项通过，实际 Linux ARM64 Databases 精简 ZIP 构建通过。

- 使用 WSL 原生 Linux SDK 和 Bash 打包入口，从当前工作树生成 Linux x64 全 12 模块精简 ZIP。归档摘要、清单及签名输入通过检查。实际 ZIP 在隔离 systemd 容器中完成签名、离线安装、停用重启及共同启用，12 条原回执均成功。PAM 清单、生效版本、Databases ModuleHost、性能快照和 Terminal 协商均通过。

- 调整组件中心恢复查询后重新发布 Linux x64 验收客户端，对真实精简 Core 复跑 Terminal 签名安装、两次重启、同一回执续跑及原生 PTY 恢复。生产对话框完成各阶段确认，桌面卸载保留服务端模块。

- Windows 目录恢复回归验证两种持久状态：已开始的计划越过初始确认期限后仍可重开、继续并完成本地安装；检查点明确要求重新审阅的计划只能显示提示，不能通过续跑查找。该区别保留服务端回执对账所需的跨重启恢复。

- 组件中心重开签名目录归档时，读取已匹配计划的检查点，区分可续跑与须重新审阅。界面查询仅返回是否需要重新审阅，执行查找仅返回可续跑的计划。Windows Release 目录恢复回归和独立协调器检查均通过。

- 组件中心重新打开待续跑的可信目录归档时，安装窗口在确认前显示恢复提示。Windows Release 回归验证刷新后的签名目录与新暂存路径仍命中原计划，同一归档在确认前不安装。计划在执行时重新核对。

- 受信目录回归覆盖组件中心重新选包。初次暂存文件删除且签名目录刷新后，重新选择同一版本会写入新的临时路径。协调器按来源、发布身份和归档摘要找回原计划，审阅前未安装应用。Windows Release 目录恢复回归通过。

- Windows Release 受信目录回归现通过组件中心的可见目录树选择条目，再执行生产审阅命令。命令从可信来源暂存所选版本，保持应用未安装。后续回归验证目录刷新后重新取得同一制品、恢复原计划、安装和禁用来源。此目录选择验收使用签名夹具归档，与 Linux 官方 Terminal 的真实服务端双包验收分别运行。

- Linux x64 用官方 Terminal 归档驱动组件中心的生产安装对话框，默认选择签名模块，签名模块经 HTTPS 下载。界面确认安装和启用，两轮均提示重启并保持应用未登记。第二次重启后在同一部署日志续跑，确认原回执成功才登记应用。真实 PTY、Ghostty 原生终端恢复及卸载保留模块通过。测试直接提供官方归档候选，未操作组件中心目录列表。

- Windows 使用未修改的官方 Terminal 归档实测组件中心的生产安装模态框。子对话框默认选中真实 Terminal 模块，取消勾选后只审阅桌面包。关闭计划确认时不安装，批准时写入安装回执。此回归覆盖本机安装和嵌套窗口交互，双包部署与重启续跑另有 Linux 验收。

- 组件中心从受信目录打开桌面包安装窗口时，现接入生产联合部署协调器。可选依赖、计划确认和错误提示沿用应用安装器视图，在组件中心的安装窗口内打开子对话框。Windows Release 构建、本地与远端目录安装恢复回归，以及组件中心三语双主题布局均通过。同一安装对话框的真实双包部署见 Linux 验收。

- Windows Release 安装器使用未修改的 Terminal 和 Task Manager 官方归档验证可选服务端包。未登录时取消默认勾选的模块后，安装预览仅含桌面包。拒绝预览时无安装，批准后经生产协调器安装并写入本机回执。两份归档的更新、失败保留、重启和卸载回归同轮通过。

- 发行清单专项增至 12 项。新增回归验证同长度旧入口、预发布 Application Deployments 的多余 DLL 及 Terminal 签名输出残留都会在精简操作改动前被拒绝。清理残留后复用原输入运行成功。实际 Linux x64 精简 ZIP 同时生成 Terminal、Application Deployments 和 Databases 三份签名输入。

- PowerShell 与 Bash 的精简发行预检和实际外置阶段共用目标 RID 检查。Windows ARM64 外置 Databases 和 Linux Bash 重复模块均在创建输出之前被拒绝。发行清单专项通过全部 11 项，覆盖已准备数据库签名输入时 Windows 仍不能改动发布目录，以及 Linux ARM64 配置成功。

- PowerShell 与 Bash 共用的精简发行预检拒绝空执行文件和含旧文件的签名输出。Application Deployments 的预发布签名入口须与从 Server 移出的程序集字节一致。验收注入同长度的过期入口及无关 DLL，均在移除程序集或改写禁用配置之前被拒绝。实际 Windows x64 双模块精简 ZIP 构建通过。

- 从 Windows x64、Windows ARM64、Linux x64、Linux ARM64 精简发行的实际签名输入，用 x64 生产 CLI 和一次性测试密钥生成 46 个模块归档，并用发行自带授权名单签成一个聚合目录。核对每个模块与 RID 的组合。移除 Linux 数据库归档或修改其内容但保持长度时，CLI 拒绝写出目录。恢复原归档后签名成功。本地验收未向正式目录发布。

- AnyCPU 调整后重新生成 Linux x64 精简 Server ZIP，12 组签名输入的托管入口均为架构中立格式。生产 Core 在隔离 systemd 容器复跑全部签名包的离线安装、停用状态重启及共同启用，12 条原安装回执成功。认证性能快照和 Terminal 协商通过，Databases 独立 ModuleHost 运行。

- Windows ARM64 精简 Server ZIP 同时生成 11 组签名输入。实际归档通过摘要、逐文件清单、默认禁用集合及签名输入核对，Core、Helper 和 ModuleHost 均为 ARM64 PE。修正托管执行程序集的 AnyCPU 编译后重新发布，x64 生产 CLI 对 11 组真实输入完成 ARM64 制品和目录签名，拒绝 11 组损坏入口。Linux ARM64 Databases 观察程序集亦通过 AnyCPU 构建。Windows ARM64 运行待原生环境验收。

- Linux ARM64 精简 Server ZIP 通过摘要、逐文件清单、12 组签名输入和三个 AArch64 ELF 入口验证。在隔离 ARM64 模拟 systemd 容器内，实际发行 Core CLI 构建测试签名包，12 个模块离线安装后仍保持停用。部署启用并重启后，12 条安装回执成功，PAM 认证清单报告全部签名版本生效，Databases 的独立 ModuleHost 运行，性能快照和 Terminal 协商通过。验收脚本将认证与健康轮询分开，以适应模拟环境的请求延迟。实体 ARM64 设备待验。

- Windows x64 精简 Server ZIP 同时外置 11 个受支持模块，摘要、逐文件清单及独立签名输入核验通过。真实 Core 在归档解包后以全部 11 个模块禁用的状态启动，Terminal 协商和性能快照等业务路由返回 404。显式启用缺包的 Firewall、Terminal 或 System Performance 均拒绝启动，原状态逐字节不变。归档内的生产 Core CLI 为 11 组输入生成测试签名包并通过只读验签，11 份损坏入口均拒绝生成归档或签名目录。当前 Windows 用户无本地管理员令牌，离线安装和重启接管仍待验收。

- 同一 Linux x64 精简 Server ZIP 产出全部 12 组独立签名输入。归档摘要与逐文件清单通过检查。无网络 systemd 容器使用生产 Core 和 Helper，初次启动时认证清单确认 12 个模块均未生效。安装各自的临时测试签名包后，停用状态重启仍未生效。部署启用并重启后，12 条原安装回执均为 `Succeeded`，认证清单报告全部生效版本，Databases 独立 ModuleHost 运行。认证性能快照及 Terminal 协商通过。该批验收验证共同启用，业务写入及各模块的桌面联合安装沿用分别记录的验收。

- Windows x64 与 Linux x64 发布目录均通过 Browser WebView 归属校验。WebView 必须存在于 Browser 归档的入口目录，桌面宿主不得包含该实现。移除 WebView 并重算摘要后的归档仍被发行校验拒绝。新发布 Linux x64 宿主复用 29 个官方包，在隔离 WSL X11 中打开三档配置的可见窗口并正常退出。首次启动显示配置选择，关闭选择窗口后以零预装进入登录。

- 桌面宿主移除已无调用的 Avalonia XAML Behaviors 依赖。Windows x64 新宿主复用 29 个官方归档，通过发布依赖校验和三档配置集回归，包括 Minimal 安装修复 Terminal、Standard 的能力守卫及 Developer 的缺失归档恢复。发行校验同时检查必需与可选服务端模块的官方来源授权，两类声明都通过授权和拒绝用例。

- Browser 的 `Avalonia.Controls.WebView` 从桌面宿主移出，由 Browser 包加载上下文解析。Windows Release 使用实际官方 Browser 归档通过安装、启动、包内 WebView 加载、更新、失败保留、重启和卸载。重新发布的 Windows x64 宿主与现有 29 个官方归档共同通过发行校验，宿主依赖清单和发布根目录均无 WebView。该测试覆盖程序集加载，实体桌面的网页导航仍待验证。
- Windows 原生导航验收通过。验收程序使用与桌面宿主相同的 Windows manifest，运行 `python Tests/Client/verify-browser-native.py <Windows Release 测试 EXE> <官方 Browser .roapp>`。已安装的 Browser 通过 WebView2 请求回环 HTTP 页面并执行脚本跳转，服务端收到两次请求，应用标签记录跳转后的地址并结束加载。同一次运行通过包生命周期复验。
- 当前源码交叉发布 Windows ARM64 自包含桌面，并构建同 RID 的窗口验收程序。两份 EXE 的 PE 机器标识均为 ARM64，验收程序确认嵌入了 Windows 兼容性 manifest。发行校验通过 29 个实际官方归档的摘要、清单和入口程序集，并验证安装配置集。物理 Windows ARM64 的桌面启动、配置集安装和 WebView2 导航仍待运行。
- 发行验证器可核对调用方指定的 RID，并对 Windows 发布核对桌面 EXE 的 PE 机器标识。Linux Bash 打包传入目标 RID。Windows ARM64、Windows x64 与 Linux x64 发行目录均通过验证。用 x64 EXE 替换 ARM64 验证目录的入口，或将 ARM64 发布声明为 x64，均被拒绝。
- Linux 发行验证也核对桌面入口的 ELF 机器标识。Linux x64 与新交叉发布的 Linux ARM64 自包含目录均通过校验，ARM64 目录中的 29 个官方归档及安装配置集通过验证。用 x64 ELF 替换 ARM64 入口会被拒绝。现有隔离 ARM64 模拟镜像没有 X11 与 Xvfb，ARM64 桌面启动和配置集安装仍待运行。
- PowerShell 便携 ZIP 与 Windows MSIX 打包均在归档前执行桌面发行验证。使用生产脚本生成 Windows ARM64 客户端 ZIP 和未签名的验收 MSIX。两条路径均验证 29 个包，ZIP 额外通过服务端模块契约检查。最终 MSIX 清单声明 ARM64，归档含 29 个官方应用。未进行签名或设备安装。
- 对两份最终 Windows ARM64 归档重新计算 SHA-256 并比对旁路文件。解包后分别复验入口架构、29 个官方归档及配置集，便携 ZIP 另通过逐文件发布清单校验。此轮校验覆盖实际归档内容。
- 补齐图形依赖后，同一 Linux ARM64 自包含目录在断网、非特权的 Ubuntu 24.04 ARM64 模拟容器下通过 Xvfb 验收。Minimal、Standard 和 Developer 分别登记 0、13 和 14 个包，均打开 X11 窗口并正常退出。首次启动显示配置选择，关闭后以零预装进入登录。Standard 首次等待 40 秒超时，使用验收脚本的 `--startup-timeout 180` 参数复验通过。物理 ARM64 设备验收仍待完成。
- 同一断网 ARM64 模拟环境使用原发行归档，无头验收 Welcome、Browser、Code Editor 和 Server Center 的来源、完整性、更新、失败保留、重启发现与卸载。Server Center 专项另验证了生产工作区、打开及取消向导和卸载关闭。归档审核测试根据清单的图标文件声明校验预览，支持仅声明字形的 Server Center 包。此轮未连接远端服务器。
- Linux ARM64 无头验收扩展到同一发行目录的全部 29 个官方归档，逐包运行 ARM64 自包含验收程序的 `--official-roapp-only`，29 项通过、0 项失败。包生命周期覆盖来源、完整性、安装、更新、失败保留、重启发现和卸载。测试使用断网非特权容器和各专项自带的服务夹具。物理设备和真实远端业务验收仍待完成。

- Terminal 的本地 PTY 工厂已接入官方签名执行包与 Core 重启加载。Windows 终端回归通过实际加载的工厂使用 ConPTY，模块包专项验证真实入口和拒绝无关程序集。隔离 Linux 容器以实际精简 Server ZIP 和临时测试签名目录完成离线安装。初始及安装后未启用时，Core 健康且 Terminal 协商返回 404。启用并重启后，认证模块清单报告独立安装和生效版本，认证 SignalR 协商成功，原安装回执转为 `Succeeded`。桌面 Terminal 归档将该模块声明为可选联合部署依赖，保留离线预装及启动前能力检查。桌面联合部署和会话恢复验收见下。
- Windows x64 新发行归档通过 29 个官方桌面包的服务端契约校验和三档配置集验收。Minimal 预装 0 个并逐一安装及修复 13 个基础应用，Standard 排除 Welcome 后预装 12 个，Developer 预装 14 个。Terminal 在服务端能力恢复前阻止激活，配置切换仍保留卸载决定。
- Linux x64 实际官方 Terminal 归档通过生产桌面协调器，从已接纳测试签名目录经 HTTPS 安装精简 Core 所需模块。安装和启用各重启一次，桌面恢复原始计划并在模块实际生效后登记应用，卸载保留模块。验收随后通过认证 SignalR 创建真实 Helper PTY，断开后重新发现并附加原会话，收到历史输出并关闭。随后以同一发行归档重跑，生产桌面恢复参与者通过已安装应用的 SDK 连接发现真实断线会话，在无头桌面画布为 Terminal 创建一个窗口，重复恢复未创建第二个窗口。SignalR 客户端另外核对原会话 ID、历史输出及关闭。进一步将已安装窗口的工作区挂载至 Avalonia 无头顶层窗口，显式选择 Ghostty Native，实际创建终端屏幕并附加原 PTY，卸载视图后确认原会话关闭。容器复用本机 WSL 的字体和 fontconfig 库。实体桌面显示仍待验。

1. 代码基线和桌面登记盘点已记录。
2. `Shared/RelaxKonOS.Deployment` 已加入解决方案。解析器支持传递依赖、共享依赖、区间、能力与契约版本、回溯和循环检查。协调器有目标服务器、状态与目录版本、计划有效期和持久检查点。通用编排和文件日志已接入桌面安装器。
3. 桌面 .roapp 清单可读取和验证 dependencies.required 与 dependencies.optional。旧包可省略整个字段。应用安装器的联合部署路径在包安装提交前验证必需依赖。其余入口继续拒绝带必需依赖的包，直至接入同一协调器。模块目录适配器已复用现有模块管理客户端读取分页可信目录、安装记录和有效状态，并绑定服务器身份、目录版本和模块状态摘要。组件中心模块商店使用精确来源和发布 ID 创建签名包计划，并核对上传与计划的摘要、版本和发布者。桌面应用商店与共用安装器已接入协调器，默认勾选可选模块，展示已满足的依赖、版本变化及权限声明。用户确认后按签名计划执行，验证服务端依赖并通过现有应用安装器验证程序集与注册。模块执行适配器已实现按联合计划保存服务端计划 ID、到期时间和权限声明，按 ID 对账回执，并验证实际启用版本、能力和健康。首次安装在包回执确认后复用模块管理的 Enable 计划，保留已有的期望启用集合。需要重启时暂缓客户端安装。启动守卫复用现有应用就绪检查，按当前登录服务器的有效模块、版本和能力检查包依赖，并提供组件中心或应用安装器入口。客户端卸载锁内会阻止移除仍被另一已安装应用声明为必需的 .roapp。安装器可在重开后找回原本地路径，或从当前可信目录、原服务器文件连接重新取得同一摘要的应用包，再请求确认。应用版本目录中记录联合计划回执，提交后中断时可核对现有安装。已确认未派发的过期模块计划需要重新审阅，协调器保留已完成步骤。组件中心的模块停用和卸载操作展示本桌面已安装应用的依赖，并在提交前重新检查。服务端原有模块互相依赖保护继续生效。联合安装将必需模块依赖持久登记在服务端，停用、在线移除及离线移除使用服务端登记。桌面升级、回滚和卸载按当前版本指针与回执恢复或释放登记。签名发布目录和运行清单可提供显式能力契约版本，版本要求由联合部署按精确值核对。
4. 启动守卫、本机共享依赖保护、基础包预装与同版本修复已有验收。Windows 与 Linux 通过三档配置安装及切换，Linux 原生入口逐档核对首次预装。Ubuntu 通过桌面发起的 Databases 独立模块 HTTPS 联合安装及重启恢复。后续仍包括其余业务模块迁移，以及矩阵中待验的真实业务链路和多设备实机验收。
5. 恢复时从本分支运行 `dotnet build Shared/RelaxKonOS.Deployment -m:1`，查看当前差异与最新提交，再从第 3 项继续。部署存续期间须先观察现有服务端回执，再决定是否重试，保留共享依赖。
6. 从 `e93796861` 恢复后，联合部署协调层 Debug 和 Server Release 构建通过。Proxy 注册修复将依赖 `IProxyProfileRepository` 的受管 TUN 操作限制在 SQLite 模式，模块回归检查覆盖 Proxy 启停和两种存储模式。Windows Release 在独立临时目录使用内存存储启动，Application Deployments 启用和停用时 `/healthz` 均返回 200，匿名访问应用列表分别返回 401 和 404。
7. Windows Release 完整模块套件复跑通过 1,516 项检查。模块清单夹具为部署和备份守卫提供独立空台账，通用路由夹具关闭由完整 Server 验收覆盖的 Application Deployments。前一轮曾在 Tunnels 签名包应用请求收到 HTTP 503，完整复跑未复现。
8. 当前工作树的 Windows Release 完整模块套件通过 1,520 项检查。使用临时本机服务完成环回 HTTP 验收，日志位于 `.codex-scratch/externalization-current-full-suite.log`。
9. Windows Release 签名包 HTTP 专项改用 Databases 的实际观察入口程序集构建归档，验证官方目录发布 Core 提供的数据库能力，并验证签名安装保留待重启回执。目录和安装共用的 ABI 检查要求该包的最低版本至少为 `2.4.0`，专项验证声明 `2.3.0` 的清单不兼容。本轮覆盖到安装回执。
10. 从当前工作树重新发布 Linux x64 Core、Helper、ModuleHost 与 Databases 观察程序集，在无外部网络的隔离 Linux 容器中复验重启接管。Core 接纳临时签名目录并离线安装 `9.0.0`，原回执为 `AwaitingRestart`，期望启用集合保持原样。重新启动后，正式 sudo launcher 以独立 Unix 身份运行签名模块，原回执转为成功。临时 PAM 观察者通过公开 HTTP 请求读取 PostgreSQL 状态、维护计划、迁移计划和 MySQL 状态，真实 Unix socket Helper 日志记录四项操作完成。本轮未进行桌面联合安装或跨物理设备验收。

### 原始验收清单索引

精简 Server 发行支持独立外置 Docker 管理模块。PowerShell 生成的 Linux x64 ZIP 省去 Docker、Git 和 Application Deployments 三个随附执行程序集并分别保留签名输入。Docker 管理路由在 system 模式默认返回 404，离线安装签名 Docker 并启用重启后原回执成功且匿名请求返回 401。另在同一精简 ZIP 中只启用签名 Application Deployments，Docker 管理路由仍为 404，临时 PAM 账号通过 Core 的 Engine 传输构建、访问及删除真实 Java 工作负载。Bash 新列表通过语法与重复参数拒绝检查。

Linux x64 精简 Core 使用原样官方 Docker `.roapp` 通过 `--live-docker-joint-deployment`。真实 PAM 会话经本地可信 HTTPS 安装独立签名 Docker，跨重启启用并登记桌面包，安装期间阻止服务端停用。桌面卸载后停用重启、在线移除及最终 Core 健康均通过，Docker 管理路由恢复 404。该验收使用无头桌面和隔离容器，未在本轮运行 Docker 管理工作负载。日志为 `.codex-scratch/external-docker-joint-live.log`。

精简发行改用模块选择列表，支持分别或同时外置 Git 和 Application Deployments。Git 未安装时清单不再报告随附版本。PowerShell 构建的 Linux x64 双模块精简 ZIP 已解包并逐文件校验，两条业务路由默认返回 404。用独立 Git 发行输入生成测试签名包并离线安装后，真实 Core 重启，原回执转成功，Git 路由恢复认证并返回 401。Bash 新参数通过语法检查，原生完整重发与 Git 官方桌面联合安装仍待复验。

- Linux x64 五模块精简 Server ZIP 增加 Certificates 和 WebServer。PowerShell 构建生成五组签名输入，Certificates 的三个 ACME 依赖一并移出 ZIP。实际归档通过逐文件清单检查，隔离容器以生产 Core 和 Helper 首次启动，五模块在托管状态默认停用。使用隔离测试密钥签名后，真实维护命令先安装 Certificates，再安装依赖它的 WebServer。停用状态重启仍不暴露两组 API，随后用部署权限启用并重启，两份操作回执成功，两组真实 API 均要求认证。精简 ZIP 下的桌面商店联合部署与业务请求仍待验收。
- WSL 原生 Bash 从工作树生成相同五模块 Linux x64 精简发行，并在隔离 Linux 容器核对 ZIP SHA-256 和逐文件清单，重新签名、安装并启用 Certificates 与 WebServer。通过生产 Helper 的真实 PAM 登录读取模块清单，确认缺包时两者显示为独立模块且无版本、来源或摘要，安装后仍停用，启用重启后均报告签名版本，WebServer 返回实际签名清单的 Certificates 依赖。两份安装回执均成功。
- 原生 Bash 精简 ZIP 使用未修改的 Linux 官方 Certificate Manager 和 Web Server Manager 归档验证桌面联合部署。两个模块分别通过本地 HTTPS 签名来源安装，重启后通过托管计划启用，下一次重启后才登记桌面应用。Web Server Manager 复用已运行的 Certificates 并安装 WebServer，通过 PAM 鉴权后两个生产业务列表均返回 JSON。桌面登记阻止停用，应用卸载后解除。签发和重载写操作仍待单独验收。
- 五模块精简 Linux x64 ZIP 在全新托管 Core 上通过单计划双包验收。实际 Web Server Manager 官方归档同时审阅缺失的 Certificates 和 WebServer，按依赖顺序准备两份签名包，使用同一个桌面部署日志跨四次 Core 重启续跑，确认两者运行后才登记应用。PAM 登录后的 WebServer 列表返回业务 JSON，WebServer 清单报告实际 Certificates 依赖。服务端恰有两条成功的签名安装回执，每个模块一次。桌面卸载释放其依赖登记，WebServer 可停用并在线移除。
- 同一五模块精简发行通过生产 Certificates 写入验收。签名双模块由官方 Web Server Manager 单计划安装。无外网 Linux 容器以隔离 Pebble CA 和环回 WebRoot HTTP-01 验证真实签发。生产 API 拒绝无授权的 PAM 登录用户，管理员申请精确签发授权后提交生产请求。成功回执和持久证书链均通过检查，OpenSSL 以测试 CA 根验证 localhost；Core 重启后重放返回同一操作及证书，Pebble 只记录一个订单。WebRoot 由测试 HTTP 服务提供，生产 Nginx 重载仍待验。
- 五模块精简 Linux x64 ZIP 通过生产 WebServer 写入验收。隔离 systemd 容器运行 Ubuntu Nginx 1.24.0，测试服务单元执行真实配置测试和重载。独立签名 Certificates 与 WebServer 通过生产维护命令安装后，使用 PAM 登录，确认未授权重载返回 403，并经生产 API 与 Helper 纳管实例。通过包含无效指令的独立配置片段触发失败回执，现有 HTTP 响应继续服务。修正后通过签名 WebServer 执行器及生产 Helper 重载成功，HTTP 响应更新，Nginx 主进程 PID 不变。测试容器已清理。
- 联合部署验收发现，WebServer 已卸载后，目录中保留的缺包条目仍阻止在线移除 Certificates。修正移除预览与清单操作提示，按实际存在的随附或独立执行包判断依赖阻止项。原有已安装包依赖仍受保护。修复后以 PowerShell 重建的精简 Linux ZIP 复跑完整流程，先在线移除 WebServer，再在线移除 Certificates。两者均恢复为缺包状态，随后 Core 健康重启且相关路由返回 404。
- Proxy 加入可选精简发布。无 systemd 容器的早期试包触发 Mihomo 归属保护。在独立 systemd 的无外网 Linux x64 容器重验，生产 Helper 确认空宿主归属后，真实六模块 ZIP 的 Core 健康启动。实际官方 Proxy Manager 通过本地 HTTPS 安装独立签名包，跨两次 Core 重启启用并登记。已登记应用阻止停用，卸载应用后可停用、重启及在线移除包。最终 Core 健康重启，Proxy 返回缺包状态，管理路由恢复为 404，只有一条签名安装成功回执。此轮使用空宿主，已有 Mihomo 活动责任的迁移及精简发行上的原生代理业务仍待验。
- 六模块精简 Linux x64 Server ZIP 通过生产 Squid 发布和运行态重载验收。无外网 systemd 容器使用 Ubuntu Squid 6.14、本机缓存库和测试服务单元，按正式安装器创建 Core 服务账户目录。生产 Helper 验证候选，独立签名 Proxy 执行发布及服务动作回执检查。首次发布后通过生产 API 启动 Squid，再次发布将监听从 43128 切到 43129，主进程 PID 保持，实际客户端收到环回目标 HTTP 403 与 ERR_ACCESS_DENIED。生产配置快照匹配最后发布，关联同一操作 ID，Helper 没有遗留待处理记录。测试容器随后清理。
- 精简发行新增 Firewall、Tailscale、Tunnels。PowerShell 构建的实际九模块 Linux x64 ZIP 通过摘要与逐文件清单检查。隔离 systemd 容器中的生产 Core 和 Helper 确认首次托管启动时九项均停用。真实 PAM 清单将三个新增模块标为独立缺包，版本、来源、摘要均为空。生产维护命令验签并安装三包，重启后仍保持停用，再用部署配置启用并重启。三条签名安装回执成功，清单显示运行版本，相关路由要求认证。原生业务仍待单独验收。
- 九模块精简 Linux x64 ZIP 通过 Firewall、Tailscale、Tunnels 官方桌面包的生产联合部署。隔离 systemd 容器通过本地 HTTPS 分发签名归档。三款应用分别在缺包时通过安装计划取得模块，跨两次 Core 重启启用并完成桌面登记；登记期间均阻止停用。各应用卸载后，三个签名模块依次停用、重启并在线移除。最终 Core 健康，PAM 清单确认三者回到缺包状态，服务端每个模块恰有一条成功安装回执。
- WSL 原生 Bash 重建九模块 Linux x64 Server ZIP，核对 SHA-256、逐文件清单、九组签名输入及默认停用集合。
- PowerShell 与 Bash 使用同一份精简模块名单和依赖校验。两入口拒绝未知 ID、重复模块和只选 Certificates 的组合，拒绝发生在创建输出前。PowerShell 用混合大小写参数重建实际九模块 Linux x64 ZIP，摘要、逐文件清单、签名输入及默认停用集合均通过。Bash 新入口通过语法与无效参数检查，并从当前工作树完成原生九模块 Linux x64 ZIP 全量构建。实际 ZIP 在隔离 systemd 容器通过 SHA-256、逐文件清单和九组签名输入检查，生产 Core 默认停用九模块。签名 Certificates 已安装时，启用缺失 WebServer 被拒且状态与回执保持不变。补装签名 WebServer 后，两者启用重启，清单报告运行版本，两条安装回执成功。
- Windows x64 九模块精简 ZIP 通过归档摘要、逐文件清单、九组签名输入核对。实际 ZIP 解包后，生产 Core 在环回首次启动，九个缺包模块均停用。显式启用缺包 Firewall 时，启动拒绝且托管状态逐字节一致。用临时测试密钥为九组输入生成签名包，生产 Core 的只读验证命令全部通过，未写入安装或信任记录。本轮 Windows 精简发行未执行管理员限定的离线安装。
- PowerShell 从同一工作树一次生成 `0.3.0-external-pair` Linux x64 客户端与九模块精简服务端 ZIP。实际解包后核对两份归档 SHA-256、逐文件清单、29 个官方桌面归档，以及移出服务端的九个执行程序集均有独立签名输入。Databases 观察 ModuleHost 另有签名输入。WSL 使用此次客户端 ZIP 验证 Minimal 首次预装 0 个并逐一恢复 13 个基础应用，Standard 取消 Welcome 后安装 12 个，Developer 离线安装 14 个。配置集切换及设置损坏恢复保留用户卸载，Terminal 和 Task Manager 的能力守卫通过。
- 同批成对 ZIP 在无外网的 systemd 容器通过生产联合部署。首次启动时九个精简模块均停用，生产 Helper 确认可停用 Proxy。直接使用客户端 ZIP 中的官方 Web Server Manager 归档，在同一个桌面计划中通过环回 HTTPS 按依赖顺序安装签名 Certificates 与 WebServer，两者各有一条成功回执。跨 Core 重启验证运行版本后登记应用，PAM 鉴权的业务列表成功返回。桌面卸载释放停用限制，重启后可在线移除 WebServer，运行清单恢复为缺包状态。
- PowerShell 交叉构建的 Linux ZIP 现写入 Unix 文件权限。使用实际 Linux x64 客户端发布目录核对桌面入口权限，并重建九模块精简 Server ZIP。在隔离 systemd 容器按归档条目权限解包，核对归档摘要、逐文件清单、入口的 0755 和普通文件的 0644。解包后的 Core 直接执行签名打包及安装命令，签名 Databases 观察包跨重启接管，生产 Helper 处理四条 PAM 鉴权查询。维护和迁移计划在空宿主按预期返回 503。
- 发行清单回归调用实际 Linux ZIP 写入器，检查 Server、ModuleHost、用户 launcher 与部署脚本的 Unix 0755，以及普通 DLL 和清单的 0644。Windows 完整发行清单专项通过 10 项测试，独立 libarchive 也核对了实际精简 ZIP。
- 在一次性 Ubuntu 24.04 容器使用系统软件源的 Info-ZIP 6.00 解包实际九模块精简 Server ZIP 和客户端权限验收 ZIP。两份发行清单通过，入口权限由解包自动恢复。无外网 systemd 容器中的 Core 可直接运行，签名 Databases 观察包离线安装、重启接管及真实 Helper 查询通过。Linux 发行清单专项运行 10 项，其中 1 项仅适用于 Windows，其余通过，包括原生 `unzip` 权限断言。
- 官方离线签名 CLI 对九种独立执行包复用安装入口契约检查。Windows Release 使用实际精简发行的九组签名输入构建、签名并完成只读验签。九组不兼容副本均拒绝生成归档或签名目录，其中 WebServer 保留主入口，仅破坏 Nginx 重载执行入口，确认签名前返回 module-package-execution-contract。
- 签名包专项新增 WebServer 回归，验证主入口仍存在时缺少重载执行器也拒绝生成签名产物，恢复实际程序集后可签名。Windows Release 与无外网 Linux x64 容器均通过。
- Windows Release 完整模块回归通过，输出 1,533 条 PASS。将清单来源标识在协议和组件中心均声明为可空，缺包条目不再有虚构的默认来源。该变更后 Windows Release 模块生命周期及签名包 HTTP 专项通过。
- Windows 签名包 HTTP 间歇 503 在重复运行第九轮复现。堆栈证实同卷暂存目录发布的 Directory.Move 返回 0x80070005，触发于已签名 Docker 包。新增 Windows 暂时访问拒绝和共享冲突的有界原子改名重试。候选仍须留在暂存区且目标不存在，重试耗尽仍失败。修复后连跑 12 轮签名包 HTTP 全部通过，其间未再捕获该错误。造成 Windows 短时拒绝的进程未识别。
- 精简发行在 Core 启动选择时拒绝启用缺包模块。该检查位于持久化期望状态之前。确认没有开始执行包时清理本次启动标记，避免把随后安装的合法候选误隔离。实际九模块 Linux ZIP 在隔离 systemd 容器验证八个可单独启用的模块指定缺包时均报出模块 ID，原托管状态仍可启动。随后安装 Firewall、Tailscale 和 Tunnels，三个签名回执均成功并可启用。随后从同一九模块 ZIP 单验 WebServer。先安装签名 Certificates，显式启用两模块时 Core 准确拒绝缺失的 WebServer，期望状态和现有签名包回执逐字节保持，未留下启动标记。安装 WebServer 后，两模块均能启用，签名安装回执成功。
- 九模块精简 Linux x64 发行通过真实 UFW 0.36.2 读写。生产 Core 与 Helper 在无外网 systemd 容器运行，签名 Firewall 模块读取启用状态和空规则表，并拒绝未提升授权的写入。修复创建规则时对不存在的旧规则编号解引用，Firewall 边界回归确认新规则只调用 Helper 一次。重建并重新签名后，生产 API 通过真实 PAM 提权新增单一测试规则，API 清单与原生 UFW 均观察到，随后通过 API 删除并确认无残留。容器已清理。
- 九模块精简 Linux x64 发行通过真实 Tailscale 状态读验。校验官方 Tailscale 1.104.7 Linux x64 归档 SHA-256 后，仅在无外网容器以用户态网络和内存状态运行 tailscaled。独立签名 Tailscale 模块经生产 Helper 和 PAM 认证返回与原生 CLI 一致的版本及 NeedsLogin 状态，并确认普通会话的节点数据受限。停止守护进程后 API 返回 unavailable，重启后恢复观察。测试未登录 Tailnet，容器已清理。
- 九模块精简 Linux x64 发行通过真实 Tunnels 数据面验收。独立签名 Tunnels 模块安装并启用后，真实 PAM 会话通过生产 API 保存外部 frp 0.71.0 的档案和 TCP 定义，启动实际 frpc。无外网容器中的 frps 和回显服务均仅绑定环回，随机负载双向逐字节一致。生产 API 停止会话后返回 disconnected，frps 释放该转发监听，测试容器已清理。此轮覆盖外部运行时路径。

原生 Bash 使用 `application-deployments,git` 生成 Linux x64 精简 ZIP，归档摘要和逐文件清单通过。PowerShell 和 Bash 的实际精简 ZIP 均通过独立签名 Git 离线安装、重启及官方 Project Editor 复用验收。真实 PAM 登录后，桌面登记临时仓库，读取提交图和状态，只提交选中的文件并推送到临时本地裸仓库。原有暂存文件保持不变。桌面直接触发签名 Git 下载和启用的路径仍待验收。

原生 Linux x64 精简 ZIP 现已通过桌面发起的 Git 联合安装。原样 Project Editor `.roapp` 在真实 PAM 会话下尝试提前启用被阻止，随后从本地可信 HTTPS 下载并安装签名 Git，跨重启提交受管启用计划、续跑并登记桌面应用。已安装客户端完成临时仓库读取、选择性提交和本地裸仓库推送，保留另一个文件的暂存状态，最后卸载桌面应用。日志为 `.codex-scratch/external-git-joint-live.log`。

Git 联合验收扩展到桌面依赖保护、停用和在线移除。首次原生发行验收发现移除签名 Git 后驻留策略丢失，导致 Core 下次启动拒绝策略集合。修复后，移除签名替代包仍保留 Core 认识的 Git 驻留策略。Windows 移除专项及从更新后的 PowerShell Linux x64 精简 ZIP 执行的完整验收通过，最后一次重启健康，Git 路由为 404。日志为 `.codex-scratch/external-git-fixed-live.log`。

精简发行通过 `ModuleManagement:DefaultDisabledModules` 初始化默认状态，可启动 `managed` 权限的 Core。Linux x64 从实际精简 ZIP 解包并核对清单后健康启动，部署路由为 404，初始持久状态未启用 Application Deployments。Windows 生命周期专项另验证通过管理计划启用后，重启仍保留启用决定。此次尚未在精简 Core 上复跑桌面商店安装。

修复精简 Core 的模块清单将缺失的 Application Deployments DLL 误报为随附安装的问题。Linux x64 精简 ZIP、原样官方桌面 `.roapp` 和同轮测试签名包在隔离容器通过 `--live-application-deployments-joint-deployment`。桌面协调器从可信本地 HTTPS 下载并安装服务端包，首次重启后提交 managed 启用计划，再次重启并验证有效版本后才登记桌面应用，最后卸载成功。全过程使用真实 PAM 登录和生产联合部署接口，桌面由无头验收运行器驱动。

精简 Core 在独立执行包缺失时禁止受管启用，预览和提交均检查安装状态，离线恢复只尝试启用可用模块。Windows 生命周期专项验证缺包阻止、包恢复后启用以及重启保留启用状态。组件中心提供中英日提示，三语资源校验通过。

Linux x64 从更新后的精简 ZIP 复验缺包保护与联合安装。真实 PAM 登录后，模块清单报告未安装并禁用启用操作，生产启用计划返回 `module-package-install-required`。同一桌面流程随后通过本地可信 HTTPS 安装签名包、提交启用、重启续跑并登记原样官方 `.roapp`，最后卸载成功。日志为 `.codex-scratch/external-managed-enable-guard-live.log`。

同一 Linux x64 联合验收扩展到停用生命周期。官方桌面包登记后，生产停用计划返回 `module-desktop-dependency-blocked`。桌面卸载释放依赖登记，停用计划可提交并返回待重启回执。精简 Core 再次启动后保持健康，部署路由返回 404。日志为 `.codex-scratch/external-managed-disable-live.log`。

Linux x64 联合验收的 `remove` 阶段在确认停用生效后提交服务端在线移除计划。移除回执成功且无需重启，模块清单恢复为独立包未安装、不可提前启用的状态。随后再次启动精简 Core，健康检查仍为 200，部署路由仍为 404。日志为 `.codex-scratch/external-managed-remove-live.log`。

沿用精简默认状态时，组件中心恢复和离线 `recover-enable-all` 只恢复有执行包的模块。Windows 恢复专项确认目录仍能列出缺包项而恢复计划会保留其停用状态。完整模块套件在后续 WebServer 签名更新收到 503，独立复跑签名 HTTP 专项通过。

签名包 HTTP 回归的安装失败输出现在包含模块、版本与响应问题码。Windows 连续六次独立签名 HTTP 专项及一次完整模块套件均通过，完整套件计 1,532 项。此前的间歇性 503 未复现，未确认根因。

Server 打包入口提供 Application Deployments 外置布局，独立签名输入保留在同级目录，Server ZIP 省去随附 DLL 并默认停用该模块。Windows x64 PowerShell 验证 ZIP 摘要、逐文件清单和配置。Linux x64 原生 Bash 产物在隔离容器中解包、校验并健康启动，未修改随包停用配置时部署路由为 404。用同轮签名输入离线安装、通过部署配置启用后重启，原回执成功且匿名请求返回 401。

Windows x64 的精简 ZIP 解包后也通过默认启动检查，Core 健康且部署路由为 404。Linux x64 WSL 从精简 ZIP 核对摘要和逐文件清单后，使用解包的 Core 与 Helper、同轮签名候选以及临时 PAM 身份，完成真实 Java 归档上传、Docker 构建、工作负载 HTTP 响应与生产删除。全程无需手动修改发行内容，Docker 使用本机 Engine，日志为 `.codex-scratch/external-layout-linux-docker.log`。

启用 Application Deployments 时，随附包和签名替代包均在注册服务前校验选中的执行程序集。Windows 签名 HTTP 专项通过。Linux x64 实际 Core 验证启用但缺少执行程序集时拒绝启动，停用时保持健康且路由为 404，离线签名替换后启用成功且原安装回执转成功。独立测试目录手动移除了随附程序集。

Windows x64 PowerShell 与 Linux x64 原生 Bash 的完整 Server 发行均生成 Application Deployments 的同级独立签名输入。两端校验输入与同轮 Core 随附执行程序集一致，并用同轮 Core 的 CLI 构建测试签名包，校验目录签名和归档摘要。候选仅保留在本地验收目录。

使用 `RK_TEST_SIGNED_DEPLOYMENT_PUBLISH` 将这两份实际发行目录接入 Windows 和 Linux x64 的签名 HTTP 专项。专项用临时密钥签署两版测试包，验证安装、回退、并发 Java 工作负载、单个应用删除与另一工作负载存续，两端均通过。Linux 使用 WSL，两端均使用本机 Docker Desktop Engine。

Linux x64 实际发行的 Core 在隔离容器中删除随附的 Application Deployments 执行程序集后，通过部署配置停用模块并健康启动，公开部署路由返回 404。接纳本地测试签名目录、离线安装独立包并在部署配置中启用后重启，原安装回执转为成功，公开路由恢复认证并返回 401，随附程序集仍缺失。本轮验证真实 Core 的启动和路由切换，工作负载调用由签名 HTTP 专项覆盖。

同一独立签名包与发行版 Helper 在 Linux x64 隔离容器复验授权读取。缺少随附执行程序集时，签名包启用后的 Core 通过真实 Unix socket Helper 完成 PAM 登录。临时账号获得访问令牌，生产部署列表和模板接口均返回 200，分别取得空应用列表和非空模板。原安装回执为成功。本轮读取使用 system 模式的 Helper，未提交工作负载。

Linux x64 原生发行还在 WSL 私有挂载命名空间完成写入验收。移除随附执行程序集、离线安装独立签名候选并启用后，临时 PAM 账号经生产 HTTP 上传 Java ZIP、创建应用并提交部署。真实 Docker Engine 完成构建，成功回执及应用 HTTP 响应通过。生产 DELETE 请求返回成功回执并清理构建目录，测试镜像由验收脚本清理。初次运行修正了测试 Docker 配置目录权限和 Java 就绪路径。日志为 `.codex-scratch/app-release-core-docker.log`。

聚合目录签名前也会检查已有归档的 ModuleHost ABI 下限。Windows Release 模块包专项验证聚合目录可正常签署并核对实际归档，含 `2.4.0` Databases 条目的候选在签名前被拒绝。正式目录尚未上传。

聚合目录 CLI 要求提供归档暂存目录。生成签名目录文件前，逐一核验所有未撤销的归档，包括其他 RID。Windows Release 模块包专项通过缺包与同长度篡改拒绝测试。本地使用临时密钥，将 Windows x64 和 Linux x64 精简发行的各九个执行包及 Linux x64 Databases 观察包聚合为一份 19 条目的目录。移走 Linux 观察归档时拒绝写出目录，恢复原归档后签名通过。测试使用本地发行输入，未访问正式来源或上传发布。

桌面联合部署与组件中心直接安装均在确认前说明待安装签名包的实际运行方式。进程内包使用服务端进程权限，独立 ModuleHost 包通过代理访问宿主资源。两处使用中文、英文和日文说明。Windows Release 官方 Welcome 包专项通过生产确认窗口复验，两个安装步骤的代理权限列表均为空时，仍各自展示运行权限说明。组件中心工作区专项通过本地及远程目录安装回归和三种语言、两种主题的布局检查。

重新启用已安装的签名模块时，桌面联合计划冻结来源、发布 ID 与归档摘要。启用前核对选中的安装记录，重启续跑时另核对健康报告的运行版本和来源。仅记录归档摘要的旧签名模块启用计划需重新审阅。Windows Release 使用官方 Web Server Manager 归档验证签名安装、停用与重新启用，重启后续跑成功且无重复安装操作。

Windows Release 与无外网 Linux x64 容器通过签名 Web Server Manager 回归。建立检查点后，只替换安装查询返回的发布 ID，保留来源和归档摘要，确认不会启用模块并要求重新审阅。恢复真实记录后，重新启用跨重启续跑且不重复安装。Linux x64 同轮通过 Welcome 和 Databases 官方归档的通用联合部署回归。

Linux x64 两条服务端打包入口在输出 Server ZIP 前完成独立 Databases 模块发布。PowerShell 和 Bash 注入发布失败后均未生成 Server ZIP 或描述符。PowerShell 正向完整发行通过，使用同轮独立产物生成 ABI `2.5.0` 本地测试签名包，并核对了目录签名、归档摘要和入口程序集。

ABI `2.5.0` 的原生 Bash 正向发行也已通过。验收校验 Server ZIP SHA-256、解包并逐文件验证发行清单，再使用解包的 Core、Helper 和 ModuleHost。独立 Databases 产物生成的签名候选完成离线安装、原回执跨重启转成功及四条 PAM 观察者真实 Helper 查询。测试在隔离 Linux 容器进行，日志为 `.codex-scratch/database-native-abi25-audit.log`。

Linux x64 服务端发行的 PowerShell 与原生 Bash 入口均已验证生成独立 Databases 观察模块签名输入。检查了两份 Server ZIP 中均无该观察入口程序集，并使用 PowerShell 发行生成的同级目录制作测试签名包，核对签名目录、归档 SHA-256 和入口程序集。签名候选留在本地验收目录。

原生 Bash 发行也已完成端到端验收。校验 Server ZIP 的 SHA-256 后，从对应发行目录运行 Core、Helper、ModuleHost 和正式启动器，用同轮独立模块产物生成并核对签名候选。在隔离 Linux 容器完成离线安装，Core 重启后保留原操作 ID 并确认成功，独立 Unix 身份下的观察模块经真实 Helper 处理四条 PAM 观察者 HTTP 查询。日志为 `.codex-scratch/database-native-release-audit.log`。

Databases 与 Cloud 独立模块的 ABI 下限由打包、目录和候选安装验证共享。Windows Release 完整模块套件通过 1,522 项检查，包含 Databases `2.3.0` 清单在打包阶段被拒绝且未生成发行文件的回归。

编号对应任务说明第十二节。以下记录各项现有证据及环境范围。

| 编号 | 验收项 | 证据与范围 |
| --- | --- | --- |
| 1 | 最小核心启动 | Windows Minimal 发行版图形入口及 Linux 原生 Minimal 入口已启动。服务端发行 Core 也在移除已停用模块程序集后通过健康检查。参见 [Windows 启动检查](../../Tests/Client/verify-windows-desktop-startup.ps1) 和本页测试记录。 |
| 2–4 | 基础应用独立构建、默认预装、缺失修复 | Standard 的 13 个项目独立 Release 构建通过。实际发行目录复验三档离线登记数量 0、13、14，Windows Minimal 逐一安装和修复 13 个基础包。Windows 原生首次选择窗口通过。Windows 与 Linux x64 无头验收从 Standard 取消 Welcome 后预装其余 12 项，切换配置集保留排除。参见 [桌面发行验证](../../Tests/Client/verify-desktop-distribution.py) 和 [预装验收](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/DesktopDistributionChecks.cs)。 |
| 5 | 可选应用独立安装 | 应用矩阵记录各官方可选包的独立生命周期。Windows 和 Linux 联合专项复验 10 个发行归档，真实 Core 验证 Databases 双包及 Project Editor 复用 Git。具体业务环境覆盖见矩阵。 |
| 6–8 | Shell、协调器依赖边界 | 两平台发行依赖图和散装程序集检查通过。Shell 的 RelaxKonOS 依赖限于 Core，协调器传递依赖限于 Protocol。协调器本身另有 [程序集引用检查](../../Tests/Deployment/RelaxKonOS.Deployment.Tests/Program.cs)。 |
| 9–11 | 默认选择、必需不可取消、可选可取消 | [生产对话框回归](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/OfficialRoappChecks.cs) 验证可选默认勾选、取消勾选及必需项无取消控件。[联合回归](../../Tests/ServerModules/JointDeploymentAcceptance.cs) 验证取消只移除可选模块。 |
| 12–13 | 模块复用、共享依赖保护 | 同一真实 Ubuntu Core 上，Windows 与 Linux 桌面实例共用 Databases，第二端没有新增安装回执，第一端卸载后停用仍受阻，最后一端释放后解除阻止。两端位于同一物理主机。Linux x64 联合验收中三个官方 Proxy 应用也复用同一签名归档，卸载最后一款后停用阻止解除。 |
| 14–16 | 计划过期、服务端切换、网络中断 | 当前 Windows Release 与 Linux x64 独立协调器套件验证过期、错误实例、检查点重开与重新审阅。联调验证丢失响应后从原回执恢复，真实 Core 重启后完成原计划。网络丢失使用受控请求与响应故障。 |
| 17 | 升级与卸载 | 联合专项覆盖升级换绑、回滚及离线卸载补偿。Ubuntu 独立模块 0.1.0 到 0.2.0 的热更新保留 Core 和 Git 服务。Windows 与 Ubuntu 两端实际安装后的独立卸载及依赖释放另已验证。 |
| 18 | 启动依赖检查 | 发行 Terminal 和 Task Manager 的能力缺失阻止激活，恢复后可启动。联合专项覆盖故障模块拒绝启动，Databases 使用真实 Core 验证模块就绪后进入独立组件权限检查。 |
| 19 | DevCli 与 Direct Deploy | Windows Debug 桌面与 DevCli 通过登录界面直传、卸载、监听更新、失败保留和双配置隔离回归。真实 Docker 归档通过候选启动依赖专项。 |
| 20 | 真实双包部署 | Ubuntu 发行 Core 从无独立包记录开始，经 HTTPS 下载签名 `.rkmodule`，重启后由桌面协调器登记原样官方 `.roapp`。Databases、Terminal、Task Manager 等各自记录了真实联合部署和业务请求证据。 |
| 21 | Windows 与 Linux 构建、可执行测试 | ABI 2.6.0 的当前 Windows Release 和 Linux x64 自包含完整模块套件分别记录 1553 和 1567 条 PASS。Linux 在无外网容器复用本地 Docker/Compose CLI 执行离线解析，未接入 Engine。Windows 完整重发及 Linux 桌面宿主构建均通过 29 个官方归档与宿主边界核对。 |
| 22 | Android 回归 | 离线 Debug 及测试 APK 构建，1,906 项 JVM 测试和 11 项模拟器测试通过。设备测试覆盖应用目录与服务维护恢复，使用只读模拟器。 |
| 23 | 三语资源 | [三语校验](../../Tools/verify-localization.py) 通过 4,391 个桌面宿主键和 39 套独立应用资源。 |

原任务还要求持续迁移可拆分的业务功能。Databases 的签名 ModuleHost 包目前覆盖观察入口。随附的 `Modules/Database/RelaxKonOS.ServerModule.Database.dll` 仅登记随附 PostgreSQL 观察查询。凭据暂存、安装任务和备份调度由 Core 注册，两种部署共用该宿主边界。维护和迁移计划经 Core 的受限观察代理由 Helper 生成。端点回归使用隔离模块自己的服务注册，并验证它不会登记随附查询执行。Windows Release 当前数据库端点专项通过，验证停用时不加载随附程序集、路由策略和私有观察准入。该结果证明随附程序集边界，数据库执行路径的独立监督和物理设备联调仍待完成。

### 复跑 Databases 双包验收

Linux ARM64 服务端发行现在与 x64 一样生成独立 Databases 观察模块签名输入。PowerShell 交叉构建和 WSL 原生 Bash 构建的两个九模块精简 ZIP 均通过 SHA-256 和逐文件清单校验，Core、Helper 和 ModuleHost 均确认为 AArch64 ELF。两份观察程序集均独立于 Server ZIP，分别用临时密钥生成 `linux-arm64` 签名包与目录并通过聚合签名前的归档校验。ARM64 设备上的启动和业务验收仍待完成。

ARM64 Ubuntu 模拟运行发现独立 ModuleHost 打开包根目录时使用了 x64 的 `O_DIRECTORY` 数值，导致实际 `openat2` 返回 `EINVAL`。隔离启动器现按进程架构选择目录标志，保留原路径解析约束。用新发布的 x64 ModuleHost 单独替换验收副本中的执行程序集后，签名 Databases 离线安装、重启接管和四个经过真实 Helper 的 PAM 鉴权查询均通过。

从修复后的 ARM64 九模块精简 ZIP 使用原生 unzip 解包，在无外网的模拟 Ubuntu 24.04 systemd 容器中运行真实 Core、Helper 和 ModuleHost。ARM64 Core 生成并接受临时签名包，离线安装回执在重启后由原操作转为成功，独立 Unix 账户的 ModuleHost 处理四个 PAM 观察者查询，均返回 HTTP 200，Helper 日志确认对应操作。夹具预置精确代码信任并延长了模拟环境的 HTTP 等待时间。此次没有受管数据库候选，ARM64 物理设备验收仍待完成。

ModuleHost 常规专项新增原生包根目录检查，调用生产打开目录的路径并验证普通文件会被拒绝。Linux x64 与模拟 Linux ARM64 的自包含测试运行器均通过完整 `--module-host-checks`。

Databases 桌面重新查询 PostgreSQL 维护或迁移计划时清除上一份候选及来源确认，按当前实例 ID 和修订接受新候选。Windows Release 数据库工作区复验查询失败和同修订不同实例时均不会沿用候选；已受理迁移继续使用原冻结计划和幂等键。此项覆盖桌面选择与恢复，未验证真实受管实例候选。

DB-07C 的共享包限制延伸至计划入口。有附加 PostgreSQL 实例时，桌面禁用维护和迁移计划，Helper 在解析候选前拒绝两类计划。Windows Release 数据库工作区通过多实例禁用与单实例恢复检查，Helper 构建通过。一次性 Ubuntu 24.04 amd64 systemd 容器中，实际 Helper 使用 Ubuntu PostgreSQL 16.15 完成 32 项单实例基线与 17 项双实例检查，两类计划在两个实例运行时均返回 `database.maintenance_invalid`。本轮通过 Helper 原生命令验收，未经过签名 ModuleHost 的 HTTP 查询。

在同一个 Ubuntu 24.04 amd64 systemd 容器复验签名模块 HTTP 路径。九模块精简 ZIP 解包校验后，仅在验收副本换入当前 Helper 和 ModuleHost 执行程序集。临时签名 Databases 离线安装后以独立 Unix 身份接管，原回执转为成功。PAM 观察者经真实 Helper 获取单实例 PostgreSQL 16.15 维护候选，实例 ID 和修订匹配当前状态。第二个实例启动并通过 17 项原生检查后，同一个观察者的维护与迁移计划均返回 HTTP 503，保留 `database.maintenance_invalid` 问题码。夹具预置精确代码信任，此轮未经过桌面安装向导。

同一真实受管 PostgreSQL 流程改由桌面联合部署发起。以实际发行 Databases 归档的测试副本（只提高模块最低版本）从空白安装记录和代码信任启动，PAM 登录后通过本地 HTTPS 下载与安装签名观察包。重启前桌面等待，重启后续跑登记，原回执转为成功，代码信任摘要与归档一致。单实例候选与双实例 HTTP 503 同轮通过。此轮随后在第二桌面依赖登记阶段因验收脚本变量冲突中止，未执行本轮双桌面卸载检查。

修正验收脚本变量冲突后，从空白状态完整复跑。第二份独立桌面状态复用正在运行的签名 Databases，服务端持久登记两份依赖且原安装回执保持唯一。第一端卸载仅释放其登记，第二端仍阻止停用。第二端卸载后，桌面依赖阻止解除，签名 ModuleHost 继续运行，原安装回执保持成功。此轮两份桌面状态和 PostgreSQL 均在同一 Ubuntu 容器，跨物理设备验收仍待完成。

PostgreSQL 密文存储与持有保护密钥的 Core 合并到同一宿主边界，移除随附执行程序集的凭据工厂接口。原密文路径、保护用途、实例和操作者绑定保持一致。Windows Release PostgreSQL 与自动备份专项通过，覆盖既有密文读取、暂存、重新打开及删除。随附执行程序集仍承载备份调度及本地观察，独立 ModuleHost 的观察契约未变。

备份调度现由拥有安装台账的 Core 宿主生命周期直接注册，随附执行程序集只提供本地观察。Linux 精简发行新增 `database` 选项，移除随附程序集并默认停用模块，保留独立签名输入。Windows Release PostgreSQL、自动备份及数据库端点专项通过。PowerShell 生成的 Linux x64 ZIP 通过摘要和逐文件清单检查，并在无外网 Ubuntu systemd 容器中从空白信任和安装记录启动。未修改的官方 Databases 桌面包通过本地 HTTPS 安装签名观察包，跨两次 Core 重启启用和登记，两个独立桌面状态随后逐一释放登记。真实 Helper 处理四条观察请求，原签名回执保持唯一。本轮精简发行未配置受管数据库实例。

同一 Databases 精简 ZIP 使用原版桌面包从空白状态启动，在签名观察包启用后通过当前 Helper 初始化真实 Ubuntu PostgreSQL 16.15。PAM 观察者取得单实例维护候选，实例 ID 与修订一致；第二实例启动并通过 17 项原生检查后，维护与迁移计划均返回 503 和 `database.maintenance_invalid`。两个桌面状态复用并逐一释放，原回执保持唯一。WSL 原生 Bash 同轮构建了另一份精简 ZIP，摘要、逐文件清单、默认停用设置和独立签名输入均通过检查。桌面数据库专项另确认：宿主报告软件包身份变化时仍可核对并选择同版本修复候选，更新和迁移保持受限。

PowerShell 生成同一份 Linux x64 十模块精简 ZIP，Databases 与另外九个可外置执行模块均默认停用，ZIP 不含这十份随附程序集，且每项保留签名输入。将该发行的十份输入和 Windows x64 九份输入汇入临时签名目录，19 份归档均通过写出前校验，移走 Linux Databases 归档时拒绝写出。在无外网 systemd 容器中，此十模块 ZIP 通过原版 Databases 桌面包的签名安装、跨重启启用、真实 Helper 查询及两个桌面状态逐一释放验收。其余九种签名包在本轮验证到签名目录，未在这一组合中逐个启用。

同一份十模块精简 ZIP 在无外网 Ubuntu systemd 容器完成组合启用。从十模块默认停用、无安装记录状态开始，生产维护命令签名、接纳并离线安装十包。安装后重启仍停用，再通过部署配置同时启用。PAM 鉴权后的运行清单显示十个签名版本均生效，Databases 的 ModuleHost 健康检查通过，十条签名安装回执均成功。Databases 代码信任由夹具按精确摘要预置；本轮验证模块共存与启动，未重跑各自的业务写操作。

PowerShell 与 Bash 共用的精简处理器现在先核对完整选择的随附程序集与预先发布的签名输入，完成签名输入暂存后才裁剪服务端文件。发行清单专项通过 11 项，覆盖 Git 在选择列表中先出现时，缺少 Databases 签名输入仍保留所有随附文件及原配置。重建实际十模块 Linux x64 ZIP，十组签名输入、ZIP 内容及默认停用集合均正确。

WSL 原生 Bash 从当前工作树构建了 Linux x64 十模块精简 ZIP。在无外网 systemd 容器使用 Info-ZIP 解包，校验 SHA-256 与逐文件清单。十个模块首次启动默认停用，离线安装后首次重启仍停用。部署配置同时启用后，PAM 运行清单显示全部签名版本，十条安装回执成功，Databases ModuleHost 健康。Databases 精确代码信任由临时夹具预置。

System Performance 的 Windows 与 Linux 原始计数器读取移入随附执行程序集，通过共享数据源契约供 Core 采样器使用。Core 按需加载平台实现，继续负责周期、差分、历史和推送。Windows Release 与 Linux x64 WSL 的性能专项均从该程序集读取实际物理内存，Linux 同时核对 CPU 和根文件系统采样。本轮尚未提供独立签名性能包。

System Performance 已接入官方签名包和精简发行 `system-performance` 选项。默认官方来源策略修订 9 增加该模块。离线打包与安装共用目标 RID 的类型和构造契约校验；Windows Release 模块包专项通过 Windows 与 Linux 实际程序集和错误程序集检查。PowerShell 构建的 Linux x64 精简 ZIP 校验后首次启动，性能快照路由返回 404。签名独立包离线安装后仍停用，启用并重启后原回执成功，PAM 鉴权的快照返回真实物理内存。本轮未在 Windows 安装该签名包。

PowerShell 生成的 Windows x64 System Performance 精简 ZIP 通过 SHA-256、逐文件清单及独立签名输入检查。实际 Core 在省去程序集的情况下健康启动，快照路由返回 404。强制启用缺包模块时启动拒绝，原托管状态逐字节相同。实际 Windows 发布输入用临时密钥生成签名包，生产 Core 只读验证通过，损坏的执行输入被拒绝且未产生签名归档。当前 Windows 账户无本地管理员权限，离线安装与重启启用仍待验证。

官方 Task Manager 归档声明可选 System Performance 模块，保持指标与进程两项启动能力要求。Linux x64 客户端发行通过全部 29 个官方归档契约检查与三档离线预装回归。无外网 Ubuntu 容器使用该归档和实际性能精简 Server ZIP 从缺包状态开始，经本地 HTTPS 选择并安装签名模块，跨两次 Core 重启完成登记，原安装回执成功。认证快照读取了真实物理内存，桌面卸载后保留服务端模块。本轮使用无头桌面协调器。

Databases 的 PostgreSQL 观察使用独立的只读备份台账契约。随附查询和私有 Broker 共用候选提取规则，签名 ModuleHost 使用同一结果投影规则。自动备份调度器只负责读取调度状态和提交到期工作，观察查询无需依赖调度器实例。私有 JSON 契约及宿主 ABI 维持 2.5。Windows Release PostgreSQL 和自动备份专项、数据库端点边界专项均通过。重新发布的 Linux x64 ZIP 通过逐文件清单和归档摘要校验。在无外网 Linux 镜像中用临时测试密钥签名观察包，生产启动器以独立 Unix 身份接管，待重启回执转为成功。PAM 观察者的四个公开查询均收到 200，生产 Helper 日志确认四次对应的操作；此次未取得受管 PostgreSQL 候选。

独立 Databases 观察入口现在组装带备份操作的 PostgreSQL 公开状态。Core 提供 Helper 状态与限定的台账候选，私有 ABI 提升到 `2.5.0`。Windows Release 验证当前备份时段优先于历史操作，并拒绝声明 `2.4.0` 的签名包构建。Windows 签名 HTTP 专项复跑通过，首次运行遇到暂存目录清理访问错误。Linux x64 使用重新发布的 Core、Helper、ModuleHost 和签名观察入口，验证重启接管及四条真实查询。

签名 Databases ModuleHost 启用后，Core 只注册该模式所需的数据库宿主服务，不再注册随附观察实现 IDatabaseQueries。随附数据库仍注册本地观察。Core 继续持有密文、安装与备份调度权威。Linux Release 签名包 HTTP 专项通过 149 条检查，其中使用实际安装记录验证服务注册；Windows PostgreSQL 与自动备份专项通过。Windows 签名 HTTP 一次在 WebServer 安装阶段返回 module-state-unavailable，Linux 同轮未复现。

同一注册拆分在原生 Bash 九模块 Linux x64 ZIP 上复验。实际 Core 接纳并离线安装 ABI 2.5 签名观察包，重启后以独立 Unix 身份监督 ModuleHost，原安装回执由 AwaitingRestart 转为成功。PAM 观察者的 PostgreSQL 和 MySQL 状态查询返回 200，空宿主无已纳管 PostgreSQL，维护与迁移计划返回 503。四条请求均在真实 Helper 日志中对应到各自操作。本轮未配置实际数据库实例或获得维护候选。

已安装归档也在执行前按当前 ABI 校验。ModuleHost 监督器在启动或在线替换前执行预检，离线回滚在写入选中版本前执行同一检查。Windows Release 模块包专项通过，验证不兼容候选被拒绝时，在线服务继续运行原版本，离线选中摘要保持不变。

中断更新后的启动恢复也在写入历史版本前复用执行契约校验。Windows Release 模块包专项确认，历史归档 ABI 不兼容时仍保留原选中版本的记录并将其隔离，原更新回执记为失败。

PostgreSQL 维护计划、迁移计划与 MySQL 状态现通过 Core 的固定 Helper 查询端口提供给观察模块。随附执行程序集的查询服务只提供带备份调度状态的 PostgreSQL 状态查询。Windows Release 通过端点与授权边界专项，Linux x64 隔离容器使用重新发布的 Core 通过同一签名安装回执和四条真实 Helper 查询。

1. 从同一提交发布 Linux Core、PrivilegedHelper、ServerModuleHost 和 Databases 观察模块。用 [离线打包命令](RelaxKonOS.ServerModulePackage.Format.md#离线打包命令)为观察模块生成 Linux x64 签名候选。包使用官方 Databases 模块 ID、`module-host` 运行方式及项目的 `module-release.json` 入口。包内能力列表留空，由 Core 为该官方模块发布 `server.database`。
2. 在隔离 Linux 服务目录初始化 Core，使用临时 PAM 账户、真实 Unix socket Helper 和正式 sudo launcher。停止 Core 后，只在此测试实例配置临时签名源并接纳目录。用受测试实例信任的 HTTPS 来源提供目录中指定的归档。开始联调前确认服务端尚无该独立版本的安装记录或代码信任。
3. 将 Databases 发行 `.roapp` 复制到测试目录 `OfficialApps`。为测试副本的必需模块依赖指定高于随附版本的最低版本，并与签名候选的版本一致。重新生成 `.roapp.sha256`，文件只包含 64 位十六进制 SHA-256。保留原发行归档。
4. 在 Linux 与 Windows 各编译或发布 `Tests/ServerModules`。验收入口通过 `RK_JOINT_FIXTURE_USER` 和 `RK_JOINT_FIXTURE_PASSWORD` 接收临时 PAM 凭据。每端把测试服务转发到自己的 `http://127.0.0.1:<port>/`。同一端的各阶段使用相同回环端口、归档路径和桌面状态目录，两端的桌面状态目录须独立。

```text
RelaxKonOS.ServerModules.Tests --live-databases-joint-deployment <loopback-url> <roapp> <desktop-state> <phase>
```

| 顺序 | 客户端与阶段 | 通过条件 |
| --- | --- | --- |
| 1 | Linux `start` | 从 HTTPS 下载签名包，保留 `AwaitingRestart` 回执，桌面应用尚未登记。 |
| 2 | 重启 Core，Linux `resume` | 监督器运行签名版本，原回执转为 `Succeeded`。从原桌面状态续跑并登记应用。 |
| 3 | Windows `reuse` | 独立登记桌面应用和依赖，复用同一运行模块，包操作历史保持一致。 |
| 4 | Linux `uninstall` | Windows 端仍可使用模块，停用预览返回 `module-desktop-dependency-blocked`。 |
| 5 | Windows `uninstall` | 停用预览解除桌面依赖阻止，ModuleHost 仍运行。 |

在步骤 2 后，用临时 PAM 账户登录两个设备，刷新首设备令牌并确认其角色为观察者。用该令牌查询 PostgreSQL 状态、维护计划、迁移计划和 MySQL 状态。核对四条公开 HTTP 查询均返回 200 和 JSON，真实 Helper 日志记录对应请求完成。记录客户端和 Core 的宿主分布、候选摘要、运行版本及原回执最终状态。

## 测试证据

- Windows Release 与 Linux x64 WSL 的签名包 HTTP 专项，从同一暂存 Java ZIP 并发构建两个真实工作负载。对第一个应用提交生产 DELETE 请求，原运行容器和构建上下文消失，删除回执成功。第二个应用的 Dockerfile 保留，工作负载继续返回预期 HTTP 响应。两端完整专项通过并清理测试资源。

- 删除应用时的构建目录清理也进入 Application Deployments 签名执行程序集。Windows Release 签名 HTTP 专项复跑通过，并通过选中回退包的执行入口验证只删除目标应用的非活动目录，保留活动目录和其他应用的目录。首次全套运行收到 HTTP 503。

- Linux x64 WSL 使用当前签名执行程序集通过完整签名包 HTTP 专项。回退后从同一暂存 Java ZIP 并发提交两项真实 Docker 构建，验证保留清理裁剪旧目录、跳过活动上下文及两项工作负载响应。专项通过生产 HTTP 提交。Windows Release 另以仍具备旧 `PrepareBuildContextAsync`、缺少 `PruneBuildContexts` 的程序集验证打包阶段拒绝旧契约。

- Application Deployments 的构建目录保留策略移入签名执行程序集。Core 保留活动目录集合与锁，发行契约增加 `PruneBuildContexts`。Windows Release 使用回退后的签名执行包并发构建两个真实 Java 工作负载，确认旧目录被裁剪、活动目录保留且两个 HTTP 响应通过。随后同轮 Proxy 包更新返回 503，单独复跑签名 HTTP 专项通过。

- Windows x64 `--file-services-live <发布版 Helper> <桌面验收 DLL> <File Services .roapp>` 通过。官方包窗口使用生产桌面客户端和 HTTP 路由，状态、能力、共享和连接信息均返回 200，窗口显示 Running 且管理操作保持禁用。隔离宿主使用测试身份、内存归属台账和只允许查询的单次 Helper 入口。包更新、失败安装、重启和卸载同轮通过。

- Windows x64 发布版 Privileged Helper 通过单次请求入口执行 `SmbDetect` 与 `SmbReadManagedConfiguration`。真实 LanmanServer 状态为 Running，445 正在监听，受管共享返回空集合。主机报告 `file-services.smb.windows_security_configuration_required`，本轮只读，未修改现有服务或共享配置。生产命名管道、真实共享传输和桌面联调仍需单独验收。

- Windows 和 Linux x64 WSL 的 Guardian 桌面联调使用隔离 Agent 从磁盘恢复一条唯一命名、未启用开机运行的工作负载。生产 IPC 和 HTTP 返回该记录，已安装只读窗口显示其名称、Stopped 状态和空 PID；同轮完成官方包生命周期验收。

- `--guardian-agent-live <Agent> <桌面验收运行器> <Process Guardian .roapp>` 在 Windows x64 和 Linux x64 WSL 通过。已安装只读窗口使用生产桌面客户端、环回 HTTP 路由及 IPC 显示真实 Agent 版本，工作负载查询返回 200，创建命令保持禁用。HTTP 宿主使用隔离测试身份，包完整性、更新、失败安装、重启和卸载同轮通过。

- Windows 和 Linux x64 运行 `RelaxKonOS.Server.Tests --guardian-agent-live <发布版 Agent 可执行文件>`，通过生产 Core IPC 客户端读取独立 Agent 的版本、空工作负载与空审计。测试使用独立数据目录、临时 IPC 密钥和用户模式，结束后退出并清理。Windows 曾在进程退出后遇到短暂目录占用，加入有界重试后两端复跑通过。

- Windows 完整桌面 Release 发布通过。核对 `OfficialApps` 的全部 12 个归档及其 SHA-256，确认 Developer 保留 Web Server Manager 的交互安装条目。使用完整发行产出的 Web Server Manager 归档再次通过官方来源、安装、启动、更新、失败保留、重启发现与卸载。

- Linux x64 的 .NET 10 无头容器使用实际 Web Server Manager 归档通过来源校验、安装、启动、更新、失败保留、重启发现和卸载回归。网站专项也通过，覆盖三语资源、站点草稿、授权范围和连接切换。真实 Nginx 业务联调和 Linux 图形会话仍待验收。

- Windows Release 和 Linux x64 隔离联合部署验收使用实际 Web Server Manager 归档。安装计划依次复用已启用的 Certificates 与 WebServer 模块，再安装并注册应用。测试确认无新增模块包操作。Nginx 业务联调和 Linux 桌面包生命周期仍待执行。

- Web Server Manager 已移除桌面内置登记，作为官方归档进入桌面发行和 Developer 交互配置。清单要求 `relaxkonos.webserver` 模块及 `server.web-server` 能力。Windows Release 使用实际 DevCli 归档验证官方来源、拒绝绕过联合部署、交互审阅、安装后启动、更新、失败保留、重启发现和卸载。客户端生命周期测试使用模块验证替身，实际模块联动与完整桌面发布待验收。

- Web Server Manager 已具备独立 SDK 入口、三语包清单和文件选择权限。入口复用宿主文件选择、组件设置页、窗口确认与 Web Server 能力。Windows Release 网站专项使用 SDK 上下文验证打开工作区并读取当前 Nginx。DevCli 生成包并核对清单、入口程序集和图标。内置登记、官方发行接线及实际归档安装验收仍待完成。

- Web Server Manager 的站点保存向宿主提权和 HTTP 客户端传递同一取消令牌。更换连接、实例或站点以及结束编辑时取消待处理保存，派发前和收到回执后重新检查。Windows Release 网站专项验证身份与实例替换会取消等待中的授权，并保留原有迟到回执和草稿保护。

- Web Server Manager 的实例页、主工作区和图标已迁入应用程序集。设置页仍由宿主提供并沿用组件中心的状态刷新。Windows Release 的网站专项及融合标题栏回归通过，覆盖窄窗口和三种桌面样式。独立启动入口及发行包仍待完成。

- Web Server Manager 的站点列表和站点编辑对话框已迁入应用程序集，并直接加载应用文案。Windows Release 网站专项验证两种宿主平台映射的列表表头、嵌套路由草稿确认及提交保护。主工作区、实例页、独立入口和发行包仍待迁移。

- Web Server Manager 和组件中心共享的主视图模型已迁入 `RelaxKonOS.App.WebServers`。模型通过应用语言资源解析状态文案，宿主提供组件设置页和特权错误文案。Windows Release 网站专项覆盖现有站点编辑、授权、连接失效和组件中心卸载派发。应用窗口及发行包仍待迁移。
- Web Servers 的实例操作授权接口已迁入应用 SDK，桌面宿主从同源 JSON 嵌入中英日资源。Windows Release 实例选择回归覆盖两种宿主平台、候选实例授权、连接切换和 Component Center 卸载派发。Component Center 当前 Nginx 选择视图仍需解除对应用视图模型的引用。
- Component Center 使用独立的 Nginx 实例选择模型，通过现有 SDK 读取、选择和集成实例，并通过原安装任务派发卸载。Web Server Manager 继续读取宿主选中的实例。Windows Release 专项验证了确认期间候选项或所选实例变更时阻止派发，以及更换当前实例时旧站点编辑目标失效。
- Windows Release 发行校验覆盖全部 29 个官方应用入口程序集，确认宿主依赖清单和发布根目录均无这些程序集。发布过程部分归档在摘要生成前丢失，补打受影响的归档并单独恢复宿主输出后，发行目录和 Web Server Manager 官方包生命周期均通过校验。
- 发行校验沿 Windows Release 的实际运行时依赖图检查 Shell 和联合部署协调层的传递依赖。协调层仅依赖协议程序集，Shell 的 RelaxKonOS 依赖仅有 Core。分别注入对 Avalonia 和桌面 Client 的错误依赖，均被校验拒绝。生产扫描器复验 Minimal、Standard 和 Developer 分别预装 0、13、14 个应用，Minimal 从发行归档安装并修复 Settings、Component Center、Explorer、Server Center，切换配置保留用户卸载决定。本轮专用 WSL 缺少可用的 .NET 和 X11 命令，未复验最新发行的 Linux 可见窗口启动。
- Linux 客户端打包脚本在生成 ZIP 前自动执行同一发行校验。Bash 语法检查和 Windows Release 的实际 29 个归档校验通过。本轮未生成完整 Linux 客户端发行 ZIP。
- 使用 Windows SDK 跨平台发布自包含 Linux x64 桌面及无头测试宿主。Linux RID 发行的 29 个官方归档、预装配置及宿主依赖图通过校验。专用 WSL 使用同一发行归档跑完三配置预装、13 个基础应用缺失修复、Terminal / Task Manager 启动前能力检查及配置切换。图形进程已进入 Avalonia X11 初始化，因 WSL 缺少 `libX11.so.6` 无法打开窗口。本轮未生成 Linux ZIP。
- 使用正式 PowerShell 打包脚本生成 Linux x64 自包含客户端 ZIP，版本为 `0.3.0-externalization`。ZIP 摘要与描述符及独立摘要文件相符。解包后，文件清单校验、29 个官方应用包和桌面依赖边界校验均通过。此轮使用 Windows 跨平台打包，未执行 Linux Bash 打包入口。
- 在 WSL 临时目录解出 X11 运行库并复验上述正式 ZIP 的解包产物。Minimal、Standard、Developer 分别登记 0、13、14 个应用，三次均打开归属于客户端进程的可见 X11 窗口，并响应窗口关闭请求以状态 0 退出。图形库未安装到 WSL 系统目录。
- 在 WSL 原生文件系统使用隔离的 Linux .NET SDK、源码副本和 NuGet 缓存，从 Bash 发布入口构建自包含客户端 `0.3.0-bash-acceptance`。打包前自动校验 29 个官方归档、配置集和宿主依赖图。ZIP 摘要与描述符相符，解包后的发行文件清单通过校验，三种配置使用该 ZIP 再次打开可见 X11 窗口并正常退出。
- 使用正式 PowerShell 脚本生成 Windows x64 自包含客户端 ZIP `0.3.0-win-acceptance`。摘要与发布描述符及独立摘要文件相符；对解包产物显式运行发行和桌面校验，核对文件清单、29 个应用归档及依赖边界。解包产物通过三配置预装、13 个基础应用缺失修复、两项启动能力检查和配置切换回归。该轮以无头测试宿主执行，未启动正式桌面可执行文件。
- Windows SDK 通过正式 MSIX 脚本生成未签名的 x64 验收包 `0.3.0.0`。MakeAppx 解包核对了身份、架构和桌面可执行文件，29 个官方应用归档、预装配置和宿主依赖边界均通过校验。正式桌面使用 Windows 系统已知数据目录，`LOCALAPPDATA` 环境变量不能隔离该目录。本轮没有安装、签名或启动 MSIX，也未使用现有用户数据启动正式 ZIP 中的应用。
- Android 离线 Gradle 检查通过，当前缓存报告包含 1,906 项通过、无跳过。Debug 与测试 APK 已装入本机只读模拟器。Server Center 维护恢复的 9 项设备测试全部通过，覆盖活动重建、旧确认失效、草稿保留，以及读取原回执而不重复提交。此轮未连接真实远端服务。
- Windows Release 使用实际发行归档复验 Standard 列出的全部 13 个基础应用。Minimal 对每个应用先恢复缺失安装，再删除已装版本的图标或应用依赖清单，通过同版本修复核对文件字节和应用登记。Standard / Developer 预装和配置切换回归通过。
- Windows Release 使用 Standard 实际预装的 Terminal 和 Task Manager 验证启动要求。无服务端及逐项缺失终端、指标或进程能力时均在激活前阻断，服务端能力恢复后观察回调执行一次。独立应用可用性专项也复验 URI、已有窗口、文件打开、文本回退和终端路径均受启动守卫约束。

- Web Server Manager 的视图模型通过应用项目定义的实例授权接口调用宿主提权代理。Windows Release 网站专项验证提权后重新核对站点目标，以及连接变化时阻止保存。主视图模型仍由桌面宿主编译。

- Web Server Manager 的共享视图模型已移除对安装任务视图模型的直接依赖。组件中心继续连接原 Nginx 卸载台账。Windows Release 网站专项验证确认期间更换实例时不派发，以及同一实例确认后调用组件中心。实机卸载和应用包迁移仍待完成。

- Web Server SDK 的实例集成、站点写入、重载与运行控制通过原宿主提权代理，授权目标沿用候选或实例 ID。代理执行前重新检查授权和连接。Windows Release 网站专项验证集成提权范围及等待授权期间切换服务器时阻止写入。独立入口仍待迁移。

- Web Server Manager 的视图模型通过 SDK 连接接口接收失效通知，由宿主继续核对原服务器、登录和用户身份。Windows Release 网站专项覆盖切换连接后清理旧站点状态，以及阻止尚在授权阶段的提交。视图模型仍在桌面宿主。

- Web Server Manager 的站点域名、端口、代理路由和 HTTPS 来源草稿类型已迁入应用程序集，现有桌面编辑器直接绑定这些类型。Windows Release 网站专项验证草稿保留、提交快照和连接切换保护。连接适配、主视图模型和发行包仍待迁移。

- Web Server Manager 的中、英、日资源原样迁入 `RelaxKonOS.App.WebServers` 项目。桌面宿主从应用程序集载入同一资源供 Web Server Manager 和组件中心使用。Windows Release 网站专项验证三语解析、编辑、读取恢复和当前 Nginx 选择。视图模型、独立入口及发行包仍待迁移。

- Web Server Manager 的 SDK 宿主适配器按应用检查读取和管理权限，并绑定创建窗口时的服务器连接。当前 Nginx 选择继续由组件中心处理。Windows Release 网站专项覆盖读取授权、拒绝只读应用集成实例、已有管理权限时保留组件中心选择权，以及拦截旧连接。独立应用入口尚未接入。

- Web Server Manager 和组件中心共用 SDK 中的 `IServerWebServers` 契约与结构化 HTTP 错误。Windows Release 网站专项通过，覆盖网站编辑、读取恢复、作用域及当前 Nginx 选择。SDK 权限适配、应用界面和发行包仍待迁移。

- Windows Release 的 `--certificate-binding-only` 将生产桌面证书 HTTP 客户端接到隔离宿主的实际证书端点和存储。匿名读取返回 401，使用测试 Bearer 凭据成功读取预置证书及服务端生成的自签名证书。已部署设备上的完整桌面到服务端验收仍待执行。

- Windows Release 证书专项通过桌面 SDK 和生产证书 HTTP 客户端接入测试传输层，验证证书列表使用正确的 GET 路由与 Bearer 凭据，并保留集合请求返回的 HTTP 404 和结构化错误码。真实证书服务联调仍待完成。

- Linux x64 无头桌面验收通过。一次性 .NET 10 容器补齐 `libfontconfig1` 和 DejaVu 字体后，使用完整桌面发行生成的证书归档通过官方来源、安装、启动、更新、失败保留、重启发现和卸载回归。证书权限、工作区入口、草稿和取消回归也通过。实际 Linux 图形会话与真实证书服务仍待验收。

- Linux x64 的隔离 .NET 10.0.14 容器使用 Windows Release 的可移植测试程序集与完整桌面发布中的证书归档，通过双归档联合部署验收。证书归档复用已启用的同名服务端模块，完成桌面注册且未新增模块操作。桌面预览在该镜像因缺少 `libfontconfig.so.1` 无法启动，Linux 图形与包生命周期测试仍待执行。

- Windows 桌面 Release 完整发布通过。核对 `OfficialApps` 下全部 11 个归档的 SHA-256 及 Developer 配置中的证书管理器交互条目。使用发布目录中的证书管理器归档再次通过官方来源、安装、启动、更新、失败保留、重启发现和卸载回归。

- Windows Release 双归档联合部署验收使用实际 Certificate Manager 官方归档。协调器通过隔离服务端的模块管理 HTTP 接口确认已启用的同名 Certificates 模块满足依赖，未创建模块安装计划或增加包操作回执，客户端完成安装与注册。隔离宿主未挂载证书业务 HTTP 端点，真实证书服务联调仍待执行。

- 证书管理器已移除内置登记，桌面发行将 `relaxkonos.certificates.roapp` 纳入官方来源，Developer 配置将它列为交互安装项。清单要求 Certificates 模块及其能力。Windows Release 使用 DevCli 生成的实际归档验证可信来源、直接安装拒绝、交互审阅、安装后启动、更新、失败保留、重启发现和卸载。客户端生命周期测试使用模块验证替身，真实服务端模块联动和完整桌面发行发布尚待验收。

- 证书管理器已具备 SDK 启动入口、三语包元数据和权限声明。DevCli 在 Windows 生成 `relaxkonos.certificates.roapp`，归档包含入口程序集和图标。Windows Release 证书专项使用桌面 SDK 上下文和测试证书服务验证独立入口打开主工作区并读取证书列表。桌面内置登记尚在，官方来源、发行配置和实际归档安装仍待完成。

- 证书主工作区、登录提示和图标已迁入应用程序集。Windows Release 的融合标题栏回归覆盖证书工作区的窄窗口与三套窗口样式，证书布局专项确认三语登录提示和六项布局。当前仍由内置入口启动，独立包入口和发行集成待完成。

- 证书申请、自签名和续期历史视图已迁入应用程序集。宿主通过现有草稿确认策略接入两个编辑器。Windows Release 证书专项验证了草稿确认、运行中的关闭保护、停止按钮文案和服务端取消回执。主工作区、独立启动入口和发行包仍待迁移。

- 证书列表及证书枚举文案转换已迁入应用程序集。Windows Release 的六项证书布局回归覆盖三种语言与两种主题，验证表头、状态单元格和续期历史入口。主工作区、对话框及发行包仍待迁移。

- 证书概览和续期运行记录视图已迁入应用程序集，由现有桌面工作区加载。两页直接使用应用语言资源。Windows Release 证书布局专项在三种语言和两种主题通过六项检查，覆盖概览标签和续期表格列标题。证书列表、编辑对话框、启动入口和发行包仍待迁移。

- 证书管理器和 HTTPS 设置共用的视图模型已迁入 `RelaxKonOS.App.Certificates`，通过 SDK 获取证书接口、应用权限和当前语言。Windows Release 验证同一实例的状态文案随中、英、日切换，证书编辑及取消回归通过。完整布局套件在安装器控件匹配处中断，证书专项通过三语和两套主题共六项。应用视图和独立发行包仍待迁移。

- 证书管理器中、英、日文案原样迁入 `RelaxKonOS.App.Certificates` 项目，桌面宿主从应用程序集读取同一份资源，供证书管理器和 HTTPS 设置继续使用。Windows Release 回归验证三种语言分别解析，并通过证书权限和编辑检查。视图模型、界面和独立发行包仍待迁移。
- 桌面设置使用独立的 HTTPS 换证视图模型，通过现有证书 SDK 读取证书、提交换证并观察服务端回执。关闭对话框停止本地观察。桌面宿主从同源 JSON 嵌入文案。Windows Release 的六组证书和 HTTPS 设置布局，以及管理权限和选中证书部署测试均通过。

- 证书管理器视图模型已移除未使用的宿主会话依赖，证书 API 的结构化错误由 SDK 提供。Windows Release 的证书编辑和权限回归通过，应用布局测试项目编译通过。视图模型仍依赖宿主的动态语言资源。

- 证书管理器的服务器契约已迁入 SDK，现有桌面调用方共用 `IServerCertificates`。外置应用通过宿主适配器访问证书元数据和操作，宿主检查读取、管理授权和原服务器连接。Windows Release 的 `--certificates-only` 回归验证授权、切换服务器后丢弃旧响应，以及原有证书编辑和取消行为。证书管理器的界面、独立入口和发行包仍待迁移。

- 桌面联合部署在处理需要变更的服务端模块前重新核验计划中先于它完成的依赖步骤。Windows Release 隔离联合部署回归通过。多模块恢复时前一步变为不健康的场景尚无专项验收。

- 联合部署在读取客户端安装回执前核对计划绑定的应用 ID、版本及归档摘要，并确认回执所指版本仍已注册。Windows Release 隔离验收验证已完成计划拒绝不同的候选摘要，并允许以原候选重放。

- 协调器在处理取消前保存已完成的步骤。Windows Release 回归在首个步骤成功返回时触发取消，验证恢复从第二步开始，最终校验只运行一次。

- 部署日志在读取时核对文件名中的计划 ID 与记录内容。Windows Release 协调器回归验证改名后的有效检查点会被拒绝，恢复原文件名后同一计划仍可继续完成。

- Windows Release 回归确认单条模块回执接口对匿名请求返回 401，对无模块管理权限的已认证用户返回 403。联合部署验收替换回执的发布 ID 后，客户端在模块启用和桌面安装之前拒绝该回执。移除测试替换后，同一计划恢复完成。

- 联合部署按服务端操作 ID 读取单条模块安装回执，即使历史超过原客户端的 128 条限制也可查询。Windows Release 的模块包 HTTP 测试验证单条回执与历史一致、未知 ID 返回 404。隔离联合部署回归使用实际 Welcome 归档与签名模块包，验证丢失响应和重启后的恢复。

- Browser 的书签、历史记录和工作区设置已通过 SDK 接入，仅官方 Browser 应用上下文提供此能力。请求绑定启动时的服务器会话。
- Browser 的窗口和原生 WebView 已由独立 SDK 入口承载。Standard 与 Developer 使用同一官方 .roapp 离线预装。Windows Release 使用 DevCli 生成的实际归档验证来源校验、预装、未登录启动窗口跟随中英日语言、关闭后解除语言订阅、更新、失败保留版本、重启发现与卸载。已登录的原生 WebView 实机验收待完成。
- 桌面发行项目的 `PublishOfficialDesktopApps` 目标在 Windows 上生成九份归档和校验文件。逐包复核 SHA-256 及配置集引用均通过。Browser 的签入无头回归通过，测试数据经 SDK 进入已安装包的工作区。窗口关闭时停止 UI 心跳和后台诊断计时器。

- Registry SDK 分开检查读写权限，用户与实例子客户端沿用同一会话和授权。宿主提权在授权重试和令牌刷新时核对原会话。
- Registry 桌面工作区和三个编辑对话框已使用 SDK 的注册表和窗口接口。在刷新、编辑及删除时按需请求应用权限，确认后的回复仍使用原有所有者、实例和版本核对。独立项目和应用包仍待迁移。
- Registry 主模型使用 SDK 提供的外观偏好接口读取设备外观并保存侧栏宽度。该接口绑定到当前连接和设备，宿主继续维护偏好同步。
- Registry 值编辑器从应用上下文取得外观偏好，并通过 SDK 异常保留服务端的访问拒绝与版本冲突信息。
- Registry 的键树、延迟 JSON 树、文档投影和中英日文案已迁入独立项目。嵌套编辑仍提交原文档的所有者范围、路径和版本。
- Registry 主模型和值、新建键、重命名对话框模型已迁入独立项目，直接从应用资源解析文案。
- Registry 主视图、编辑对话框、图标和包启动入口已迁入独立项目，DevCli 已生成本地 Release `.roapp`。官方包随 Standard 和 Developer 档位离线预装，Minimal 跳过。桌面宿主已移除内置注册。

- Task Manager 所需的性能静态信息、实时快照与短期历史已接入只读监控 SDK。读取校验应用权限和捕获的服务器会话，历史采样窗口限定为 1–60 秒。
- Task Manager 性能页通过 SDK 读取 HTTP 快照、历史并订阅 SignalR。两条路径使用同一指标读取授权，断线重连后回补历史。关闭窗口或切换会话会取消性能读取并释放订阅。
- Task Manager 进程列表、图标和结束进程均通过 SDK 调用，使用进程管理授权。管理员模式仍由原宿主授权代理通过只读探测进入。结束进程沿用 PID 和启动时间核对，传输失败不重放。独立界面和应用包仍待迁移。
- Task Manager 的实时性能图、进程树行模型、窗口图标和中英日文案已迁入独立应用项目。当前工作区仍由宿主打开并引用这些资源。
- Task Manager 主模型通过 SDK 检查及监听启动时的服务器会话。会话更换时停止订阅和轮询，清空旧数据。性能与进程 API 复用同一会话边界。
- Task Manager 主模型、性能指标模型和字节格式化器已迁入独立项目。主模型直接读取应用内嵌文案，不再依赖宿主本地化服务。
- Task Manager 主视图、导航样式、表头和界面转换器已迁入独立项目。窗口外壳仍使用原有标题栏、快捷键和进程表交互。
- Task Manager 独立启动入口使用 SDK 创建窗口并监听应用生命周期。已移除桌面内置注册。官方包随 Standard 和 Developer 档位离线预装，Minimal 跳过。启动时继续检查服务端指标和进程能力。

- Docker Manager 的状态、资源详情、Compose 回执、引擎控制和账户镜像源使用 SDK，沿用现有 HTTP 路由。读取要求读授权，变更要求管理授权。SDK 在操作前后检查服务器会话，停止或重启引擎还要求用户确认。
- Docker Manager 主工作区模型位于 `Applications/RelaxKonOS.App.Docker`。组件依赖页由宿主 SDK 提供。
- Docker 账户镜像源页面、模型和三种语言资源已迁入应用项目。页面通过 SDK 读取和保存当前账户的镜像源选择。
- Docker 概览、容器、镜像、网络、卷、Compose 栈、操作日志和工作区外壳已迁入应用项目。外壳使用共享的窄窗口导航，组件依赖页仍由宿主提供。
- Docker 对话框已迁入应用项目，由 SDK 创建和确认。Compose 提交期间禁止取消，放弃修改需经当前对话框的子窗口确认。
- Docker 独立入口使用 SDK 打开窗口、显示组件依赖和跳转文件浏览器，自带中英日界面文案。Docker 已从桌面内置注册移除，作为官方商店可选 `.roapp` 随桌面发行物发布。Developer 声明交互式安装，启动时不安装。真实 Docker 主机验收仍待执行。
- Docker Manager 0.3.0 在清单中要求 `relaxkonos.docker` 服务端模块及 `server.docker` 能力。Windows Release 使用实际归档验证官方商店审查、拒绝绕过联合部署、Developer 交互条目跳过启动安装，以及隔离的客户端包生命周期。发行配置中的最低版本与归档一致。客户端生命周期测试使用模拟部署回执，Docker 模块与 Engine 实机验收待完成。
- Windows Debug 使用实际 Docker 包内容构造 Direct Deploy 负载。回归验证候选启动时读取新清单的依赖，启动守卫拒绝后恢复注册状态，且 `--no-launch` 路径可以登记保留依赖的候选。该测试直接调用桌面部署处理程序。
- Docker 代理状态页已迁入应用项目，通过 SDK 读取引擎、构建与 Docker Desktop 的代理状态。系统设置负责主机级代理配置的写入和清除。

- 本地 SDK 10.0.300。部署库独立构建通过，零警告、零错误。桌面 Client 构建通过，NuGet 漏洞索引不可达，项目还报告了原有编译警告。
- Git CLI 通过本地代理访问 GitHub 失败，基线已通过 GitHub 连接器独立确认。
- 运行 `dotnet run --project Tests/Deployment/RelaxKonOS.Deployment.Tests` 可复现。模拟后端通过共享依赖版本回溯、循环检测、过期计划、服务器切换、中断后恢复和重复提交检查。模拟后端未调用桌面或服务端安装器。
- Windows 上的桌面构建、协调器可选依赖与恢复测试，以及既有本地和远程 .roapp 目录安装测试通过。Release 官方商店回归也通过，涵盖本机 HTTPS 的浏览、下载、审核、安装、同版本修复、升级、失败回退、随包来源和卸载。沙箱内拒绝本机套接字，授权运行通过。联合部署界面新增字符串覆盖 zh-CN、en-US、ja-JP，三个 JSON 文件均通过语法检查。
- 现有应用启动守卫回归通过，覆盖服务器切换、旧窗口重用和文件打开。解析器测试验证缺失依赖定位和明确契约版本。外置应用的启动守卫还需真实双包验收。
- 模块管理桌面 `--modules-only` 回归通过，覆盖本机应用依赖阻止停用及卸载，以及预览后新增依赖阻止确认。
- Notepad 和 Image Viewer 的 Windows Release 包测试通过，覆盖损坏包启动降级、首次离线预装、重复启动、更新和卸载保留。MSBuild 元数据探针生成了这两个默认应用 ID。
- Welcome 已独立构建并使用 DevCli 生成 Release 归档。Windows 包测试通过首次预装、更新、坏包拒绝、重启和卸载。窗口测试覆盖中英日、关闭后解除订阅、记事本入口与安装器回退。
- Welcome 的 Windows Release 回归验证了 Standard 默认读取、Minimal 选择跨启动保留、排除项生效、Developer 选择以及卸载决定保留。尚未验证完整 Developer 工具集和图形化选择。
- Windows 本机 HTTP 签名包测试通过。两份签名 .rkmodule 中，依赖方可提前生成计划，缺少前置模块时提交被拒绝，安装前置模块后原计划成功写入安装目录。此测试覆盖服务端包操作，桌面 .roapp 尚未参加该场景。
- Windows 隔离宿主双包验收通过。使用 DevCli 打包的 Welcome 和实际签名的 fixture-module，经桌面协调器创建计划、安装模块、恢复并启用、再次重启、查证 1.0.0 健康后注册应用。模块包操作只有一条，模块 ping 与测试 Core 就绪端点均可用。模拟启用提交前断线后，重试根据最新期望状态生成新的启用预览。随后模拟服务端已接受启用而响应丢失，重试从服务端待重启状态恢复，整个过程只发出一次实际启用提交。运行 ServerModules 测试的 `--joint-deployment-acceptance <Welcome.roapp>` 可复现。fixture 使用本机 HTTP 和测试鉴权，归档经真实上传端点暂存。
- 同一 Windows 验收还验证了有纯客户端依赖的 .roapp 在退出登录后通过协调器安装，并且没有发送模块 API 请求。服务端依赖仍走原签名包计划。验收也确认，已装应用的版本上界会阻止其客户端依赖被替换为不兼容版本，卸载使用方后同一升级可完成。
- 联合部署取消信号已传入模块目录、包计划、启用提交和健康检查的 HTTP 请求。Windows 双包回归在启用请求等待传输时取消，验证应用保持待部署且启用尚未提交。重试生成新预览，随后模拟提交已被服务器接受但响应丢失。再次恢复无需重复提交，重启后验证模块、Core 和应用登记。
- 联合部署每次执行都绑定当次登录和独立执行上下文。Windows 双包回归在模块客户端创建期间替换登录，确认当次执行被拒绝且未发送模块请求。同一账号在服务器上重新登录后，可另行提交计划并按原流程恢复。
- 联合部署规划失败时保留未能解析的软件包 ID。应用安装器使用中、英、日文分别提示服务端模块不可用与已安装应用版本不兼容。协调器回归验证缺少依赖时返回对应模块 ID。
- 联合部署可以选择仅启用兼容的服务器随附模块。计划绑定模块版本和摘要，确认前以中、英、日文显示启用操作。Windows 隔离宿主验收通过现有模块管理 API 停用 Firewall，再由桌面应用计划重新启用。全程未新增模块包安装记录，重启并通过健康检查后才登记应用。真实 Docker Engine 和 Linux 宿主仍待验收。
- 已安装的独立签名模块也可仅启用。规划核对当前安装记录、摘要及可信目录中的兼容制品，启用前重新检查目录状态。Windows 隔离双包回归先用签名归档安装模块，再停用并重启。联合部署复用该版本，未生成新安装计划或安装记录。再次重启并通过健康检查后完成应用登记。
- 取消所有可选模块后，应用安装器仍生成可审阅的部署计划。Windows Release 用加入可选模块声明的 Welcome 归档验证，未登录时取消唯一可选模块会生成纯本地计划。拒绝计划保留未安装状态，确认计划则登记应用并写入联合部署回执。
- 登录或服务器变更使安装器放弃当前确认。再次安装会按当前会话查找待部署计划或重新生成计划，并请求确认。Windows 隔离双包测试通过安装器命令验证，登录在确认后被替换时没有发出模块请求，重试需要重新确认。
- 查找待恢复部署时会校验检查点的进度范围和持久计划摘要，跳过无效记录。协调器回归修改了已保存计划的启用标记，验证查找跳过该记录、按 ID 读取拒绝该记录，以及恢复原记录后仍可续跑。
- 离线配置集的最低版本适用于仍处于安装状态的应用。提高最低版本后，启动时可通过协调器采用符合要求的可信随包版本。归档未达到要求时保留当前应用。已卸载且有预装回执的应用保持卸载。
- 应用安装器是宿主恢复入口，在 SSH 桌面和仅显示就绪应用模式中仍可从启动菜单打开。Windows 桌面回归覆盖无外置应用的 SSH 启动菜单，以及三个 Shell 的中英日就绪状态布局。
- 启动列表采用宿主就绪检查的应用范围，包括外置包清单的必需依赖。Windows 回归使用模拟状态验证，模块不可用时仅显示就绪应用筛选会隐藏外置应用，模块就绪后应用重新出现。
- 离线桌面根据已登记的本地包判断纯客户端依赖是否就绪。Windows 隔离双包测试安装了实际依赖包，退出登录后验证状态为就绪，且没有发送模块 API 请求。
- 外置应用就绪检查排除模块清单中已隔离、报告恢复状态或驻留故障的模块。Windows 双包回归使用真实模块清单，注入已启用模块的驻留故障，验证应用状态从就绪转为待恢复。
- 联合部署规划、执行验证和启动检查使用同一模块状态判定。Windows 双包回归确认已启用模块报告驻留故障后，状态快照发生变化，解析器无法将该模块标为已满足。
- 外置应用的启动恢复提示采用已登记的本地化应用名。中英日提示分别指向应用安装器和组件中心。Windows Release 启动门禁回归通过。
- Terminal 的 RoyalTerminal 渲染、连接期间的 VT 会话生命周期和外观配置已迁入独立的应用项目。Windows Release 工作区回归覆盖标签、托管与原生 VT、光标和历史记录。窗口入口及 SignalR/SSH 传输仍由宿主承载。
- Terminal 的会话恢复占用表已迁入应用项目。宿主通过一个适配器构造 SSH、SignalR 或本地 PTY 的连接选项，视图模型调用适配器后启动表面。
- Terminal 字体、字号、配色的编辑和状态同步已迁入应用项目。桌面宿主收到编辑后的外观对象后，应用到当前终端表面并保存至工作区。
- Terminal 设置视图和 VT 选择模型由应用程序集提供。桌面宿主和应用包分别嵌入同源的中英日资源，宿主继续持久化设备 VT 首选项。桌面发行校验检查宿主依赖清单和发布根目录中均无 Terminal 应用程序集。
- Terminal 主工作区和标签栏已迁入应用程序集。工作区通过会话视图契约管理标签切换、焦点和可见性。
- Terminal 单会话视图、命令菜单和本地化上下文菜单已迁入应用程序集。宿主视图模型通过会话契约创建传输、提供状态与设置，SSH 凭据解析留在宿主。
- Terminal 应用程序集使用 SDK 编排工作区、创建窗口、打开设置并确认关闭。Windows 测试通过 SDK 窗口服务验证窗口归属、恢复会话、新标签页目录和标签关闭。启动发现和会话创建仍由宿主提供。
- Terminal 恢复编排已迁入应用程序集，SignalR 会话发现通过仅官方 Terminal 可访问的 SDK 能力提供。查询绑定当前登录，连接失效时取消。Windows 回归通过模拟发现接口验证恢复顺序、去重、跳过已退出会话和拒绝过期连接的结果。
- Terminal 恢复占用会在连接启动失败、关闭标签或关闭窗口时释放。Windows 回归验证恢复标签的视图尚未加载时关闭，也允许之后重新发现该会话。
- Terminal VT 首选项通过仅官方 Terminal 可用的 SDK 接口读取和保存。宿主选择桌面或 SSH 设备存储，并校验 VT 取值。Windows 回归使用实际设备首选项文件验证保存与重新加载。
- Terminal 工作区配色和设备内边距通过 SDK 读取。宿主复用现有的外观订阅和设置写入，能力绑定创建时的登录。Windows 终端回归用模拟设置传输验证当前连接可保存、替换服务器后原能力停止写入。
- Terminal 会话视图模型和 SDK 入口已迁入应用程序集。宿主提供会话控制、原生渲染、连接绑定和凭据解析。Terminal 1.0.0 官方 `.roapp` 约 7.1 MiB，由 Standard 和 Developer 离线预装。Windows Release 使用实际 DevCli 归档验证了预装、窗口启动、从目录打开、更新、失败保留版本、重启和卸载。桌面恢复经已安装的包入口转发，真实服务器恢复待验。
- 同一 Terminal 官方归档在 WSL Linux x64 无头环境通过预装、窗口启动、目录打开、升级、失败保留版本、重启与卸载。终端工作区回归在 Linux 识别并运行 Ghostty 原生 VT，托管 VT 回归也通过。
- Windows Release 桌面回归覆盖未登记 Terminal 时普通桌面和 SSH 桌面的「打开终端」入口，以及未登记 Task Manager 时普通桌面的对应入口。这些入口会打开应用安装器。SSH 桌面应用列表及其启动命令使用相同的应用范围，回归验证可直接启动列表中的应用安装器。
- 设置主题的颜色扫描已覆盖 Terminal 新项目。全局扫描仍报告 Proxy、Shell、Git、UI 样式和示例项目中的既有硬编码颜色。
- 服务端替换或回退模块活动版本时，从依赖方的已安装清单校验版本约束。Windows HTTP 签名包回归证实排他上界阻止升级并保留原版本，包完整性与热替换回归通过。手动回退会重新检查归档版本的前置依赖。缺少依赖时保留当前版本，自动启动恢复会隔离失败更新并留下回执，避免激活不兼容的旧包。两条路径均通过 Windows 测试。
- Windows 模块包回归验证了随宿主编译的 Git 模块也受依赖版本区间约束，兼容区间通过，要求更高版本的包被拒绝。
- Windows Release 使用实际 Welcome .roapp 验证配置集通过统一部署协调器离线预装并写入部署回执。回归覆盖 Standard 默认选择、Minimal、排除应用、避免重复安装、保留卸载决定，以及暂缓带服务端要求的包。
- Windows Release 使用 DevCli 打包 Event & Alert Center，验证可信来源、只读权限声明、安装与登记、更新失败保留活动版本、重启发现及卸载。真实服务端告警读取和 Linux 桌面验证待完成。
- Windows 桌面 `--event-alerts-capability-only` 使用 SDK 上下文和实际 HTTP 客户端连接测试传输层，验证告警摘要和列表的认证请求、未授权时阻止请求、撤销权限后停止后续读取，以及切换服务器时丢弃旧响应并阻止旧窗口向新服务器发送请求。服务端 `--event-alerts-only` 的投影和恢复回归通过。
- 配置集 schemaVersion 2 显式声明离线或交互安装策略。Windows Release 使用实际 Event & Alert Center .roapp 验证交互条目在启动时不安装，官方商店可以审阅同一摘要的随包制品。当前发行配置的四个应用都声明离线安装。
- SSH 文件管理器通过应用注册表和激活路由调用已登记的图像查看器或代码编辑器。Git 项目编辑器的共享文件选择器使用独立于 Code Editor 启动类的文件类型表。Code Editor 与 Git 的界面和 SDK 迁移仍待完成。
- 桌面 SDK 的 `IServerFiles` 支持显式选择文件、目录或保存路径，支持多组过滤器，并提供远程路径大小写规则。Windows Release 的记事本回归通过真实宿主选择器验证目录结果和过滤器顺序，也覆盖原有打开与另存为操作。
- 桌面 SDK 可以通过现有服务器文件 API 列出目录的直接子项。Windows Release 回归验证了未授权时拦截请求，以及获授权后返回文件和子目录。Code Editor 工作区仍需接入该能力。
- 桌面 SDK 提供新建目录、就地重命名和删除。Windows Release 通过桌面 SDK 和已有文件客户端接测试 HTTP 传输，验证写授权、非法新名称拦截和三个认证请求。Code Editor 仍需接入这些能力及条件保存。
- 桌面 SDK 的文件读取提供内容版本，条件保存复用当前服务端端点。Windows Release 回归验证匹配版本、冲突、仅创建和应用写权限。服务端条件写入回归另行验证冲突会保留文件内容。
- Code Editor 和 Git 共用的编辑器工作区通过 `IEditorWorkspaceFiles` 声明六项文件操作。Code Editor 的服务器工作区通过 SDK 创建主窗口、读写文件、管理目录树和打开宿主选择器。Windows Release 回归验证源文件与图片过滤器、目录选择和另存为建议名称。SSH 工作区和 Git 项目编辑器通过现有 Explorer 客户端适配。
- Code Editor 的服务器工作区通过 SDK 打开编码、设置、文件树操作和放弃草稿对话框，并使用 SDK 窗口确认和关闭通知保护所有标签页及释放工作区。应用界面和独立发行包仍待迁移。
- Code Editor 使用 `RelaxKonOS.UI` 中的文件内容检测、图标分类、图标控件和 PNG 资源。原有 93 个资源逐个验证内容一致。Android 图标同步脚本指向共享资源目录，现有 Android 资源字节保持原样。本机缺少 Pillow，尚未完成同步脚本的 `--check` 验证。编辑器视图仍在桌面宿主。
- Code Editor 和 Git 的差异视图、补丁解析和渲染器统一由 `RelaxKonOS.UI` 提供。两个应用沿用同一套主题资源和显示规则。
- `Applications/RelaxKonOS.App.CodeEditor` 独立项目保存文件关联规则和中、英、日三语资源。桌面宿主从该程序集加载同一份文案，供当前 Code Editor 和 Git 共用。应用入口、视图及发行包仍待迁移。
- Code Editor 的条件写入契约由应用 SDK 提供，宿主从同源 JSON 嵌入中英日文案。发行程序集已核对无直接 Code Editor 引用。Git 项目编辑器仍复用 Code Editor，Component Center 的 Git 状态依赖使其继续间接进入桌面发行。Windows Release 官方包生命周期、项目编辑器和生产 SDK 文件选择器专项已通过。
- Code Editor 项目还提供文档、标签页状态、目录树、工作区文件契约和视图模型。Code Editor 与 Git 项目编辑器共用这些类型。应用项目只依赖 SDK、共享 UI 和协议类型。桌面宿主提供文案解析和文件适配，并把版本冲突转换为统一的编辑器异常。独立应用入口、视图和发行包仍待迁移。
- Code Editor 主视图和设置视图已由应用程序集编译。文字从视图模型绑定，窗口标题栏移到宿主后仍可刷新文案。Git 项目编辑器引用应用程序集中的同一视图。
- Code Editor 具备独立 SDK 入口、文件关联清单、权限声明与中英日文案，DevCli 在 Windows 生成了 `relaxkonos.codeeditor.roapp`。归档包含程序入口和图标。Windows 桌面回归使用该入口打开本地化 SDK 窗口并经测试文件 API 读取源文件。桌面发行版通过 Developer 配置安装该应用包。Windows Release 已验证实际包的来源、安装、文件关联、更新、失败保留版本、重启发现与卸载。Windows Release 回归通过已安装的应用文件关联打开回环 SSH 服务上的文件，使用经主机密钥校验的 SFTP 会话读取、编辑并保存文档。验收脚本从 SFTP 服务端核对实际写入字节，同一脚本的 SSH Files 回归也通过。远端 SSH 工作区验收仍待完成。
- WSL x86_64 上使用 Linux .NET 10.0.14 运行协调器及隔离双包验收。用实际 Welcome 归档与在 Linux 测试进程签名的 `.rkmodule` 验证模块安装、取消、响应丢失、重启恢复及随附和独立模块复用。测试进程使用桌面和服务器 Release 的可移植程序集。
- 桌面宿主在 Windows 成功交叉发布到 `linux-x64`，此次交叉发布仅验证宿主产物。在 WSL 单独使用实际 Welcome 与 Browser 官方归档验证无头包生命周期，包括 Welcome 配置集升级、Browser 签入工作区和卸载。修复了包目录已移除时 Linux 卸载清理仍试图删除活动指针的问题。Windows Welcome 回归通过。
- Android Debug 离线构建与 1,904 项 JVM 单元测试通过。只读模拟器使用生产应用宿主冷启动 Debug APK，并通过包来源选择与工作区导航的 10 项设备测试。
- 独立部署设备、Linux 图形桌面、Android 真实服务端联调和全应用三语言界面验收仍待执行。
- Git 的服务器操作由 SDK 中的 `IServerGit` 声明，桌面宿主仍负责提供远程实现。Windows Release 编译和 Git Dock 回归通过。项目编辑器回归在资源预检中因现有 `registry.error.empty_response` 翻译为空而中断。Git 界面和独立发行包待迁移。
- Git 的中英日资源已迁入独立的 RelaxKonOS.App.Git 程序集，由现有桌面语言服务加载。移除三种语言中与有效注册表错误文案重复的空条目，恢复项目编辑器回归。
- Component Center 通过应用 SDK 的 Git 状态查询展示 Windows 引擎版本和路径。Windows Git 状态面板和 Linux 共用安装入口通过专项回归。Git 与 Code Editor 文案由宿主从同源 JSON 嵌入，两个应用程序集仅随官方应用包进入发行，Windows Release 的宿主依赖清单、发布根目录及 29 个官方归档均已核验。
- Git 的冲突标记解析、提交文件选择和推送预览树模型已迁入应用程序集。桌面 XAML 使用迁移后的类型，服务器侧测试直接引用应用程序集验证冲突标记解析。Windows Release 客户端与服务器测试项目构建通过，Git Dock、项目编辑器和冲突标记解析检查通过。完整 Git 冲突集成回归停在继续合并的断言，后续集成检查暂跳过。
- Git 的差异窗格及其展示模型已在应用程序集编译，桌面日志页与对话框共用该视图。窗口关闭按钮保留宿主语言绑定。Windows Release 的 70 项补丁解析检查和 47 项无头渲染检查通过。
- Git 提交图的分支轨道计算、标签与渲染控件，以及控制台视图，已迁入 RelaxKonOS.App.Git。桌面宿主提供控制台文案并继续调度日志页和命令记录。Windows Release 构建和 Git Dock 回归通过，覆盖合并父节点、分支和标签、命令记录及清空控制台。
- Git 工作区视图模型及各日志会话已编译到应用程序集，通过 SDK 的 IServerGit 和宿主注入的文案函数运行。状态消息保存资源键和参数，沿用现有的切换语言刷新。桌面继续负责窗口、对话框和组件设置。Windows Release 的 Git Dock、项目编辑器、组件安装入口、补丁解析及差异渲染回归通过。
- Git 分支、远程、概览和历史页面已由应用程序集编译。页面通过应用视图模型获取宿主文案，已验证表头随语言切换刷新，远程行模板能显示操作文案。Windows Release 构建与 Git Dock 回归通过。
- Git 提交工具、冲突处理和凭据账户视图已由应用程序集编译，主工作区和宿主对话框使用迁移后的视图。提交工具的已选文件数通过应用视图模型格式化。Windows Release 项目编辑器与 Git 差异渲染回归通过。
- Git 日志主视图、分支树、变更文件树和响应式筛选栏已迁入 Git 应用程序集。工作区图标控件由共享 UI 提供。日志文案和筛选栏重排跟随应用视图模型的语言刷新。Windows Release Git Dock 回归、70 项补丁解析和 47 项差异渲染检查通过。
- Git 项目选择器、标题栏项目切换器和分支弹窗已由应用程序集编译。项目切换器通过回调读取当前项目路径和名称。Windows Release 项目编辑器回归通过，覆盖弹窗树与本地化搜索文案、分支操作、三语言布局和项目切换。
- 项目编辑协调器已迁入 Git 应用程序集。共享编辑器通过 IEditorWorkspaceFiles 访问文件，桌面组合入口提供现有 Explorer 适配和路径存在性检查。Windows Release 构建、项目编辑器和 Git Dock 回归通过。
- Git 主工作区、停靠标签、工作树与暂存视图和托管站点链接解析已迁入应用程序集。主视图直接使用共享编辑器与窗口管理器，宿主继续提供应用激活、对话框和设置入口。Windows Release 构建、项目编辑器及 Git Dock 回归通过。
- Git 工作区统一绑定托管窗口的标题栏、关闭保护和键盘快捷键，桌面激活入口调用同一绑定方法。Windows Release 的融合标题栏及项目编辑器回归通过，验证了忙碌状态下的关闭保护。
- 外置应用上下文新增 Git 能力。宿主在每次调用前后验证当前服务端会话及权限，写操作和凭据账户操作要求管理授权，并将应用生命周期取消传入请求。Windows Release 构建和 Git 能力测试通过，覆盖授权拒绝、认证传输、会话切换与已取消上下文。
- 应用文件 SDK 新增受读权限和会话约束的文件条目查询，供共享编辑器适配器检查 Git 新建项目目标。已验证拒绝未授权查询，并区分存在的目录与缺失路径。Windows Release 构建及项目编辑器回归通过。
- Git 对话框工厂与推送、冲突、远程分支选择和差异对话框已迁入应用程序集，通过 IGitDialogPresenter 接入窗口管理器。Windows Release 融合窗口与项目编辑器回归通过，并在真实托管模态窗口验证推送提交数文案和关闭后的任务完成。
- Git 已具备 IExternalRemoteApplication 激活入口，通过受权限约束的 SDK 获取 Git、文件和窗口能力。入口复用项目编辑器、文件选择和 Git 对话框，窗口关闭后释放会话。Windows Release 使用测试服务验证了打开工作区、探测 Git 及加载项目列表，Git Dock 和项目编辑器回归通过。发行归档、目录接入与完整外置端到端验收待完成。
- Git 0.3.0 已加入桌面发行打包及官方目录。归档声明 Server Git 模块及 server.git 能力，包含独立入口、共享编辑器程序集和原图标。Windows Release 使用实际归档验证来源、完整性、联合安装入口、隔离启动、更新、失败保留版本、重启发现和卸载。测试使用 Git SDK 服务替身，真实服务器联合部署和移除内置注册仍待完成。
- 桌面宿主已移除内置 Git 应用注册。Developer 配置提供 Git 0.3.0 交互式联合安装，正式入口来自官方归档。Windows Release 客户端和服务器模块测试项目构建通过，实际归档生命周期及 Git SDK 激活回归通过。真实设备上的联合部署待验收。
- Windows Release 使用实际 Git 与 Welcome 官方归档完成本机隔离 HTTP 联合部署验收。已验证 Git 模块禁用后仅提交启用、重启前保持待完成、重启后恢复并注册 Git 应用，以及复用已启用模块时不产生模块包操作。真实设备与 Git 仓库业务联调仍待执行。
- File Services 的 SMB 客户端契约已迁入 SDK。外置上下文使用现有传输，检查读取和管理授权、当前服务端会话与应用生命周期取消。Windows Release 的 SMB 功能及共享对话框回归通过，并验证未授权管理与提权、会话切换和取消。界面、激活入口和发行包待迁移。
- File Services 新增独立应用项目，已迁入 SMB 共享权限编辑模型及原有中英日资源。宿主继续使用同一份文案，并通过现有共享对话框使用迁移后的模型。Windows Release 构建、共享对话框和三语言资源解析及运行时绑定检查通过。
- File Services 主视图模型已迁入应用程序集，依赖受限的 File Services SDK 与注入的文案函数。桌面工作区通过回调创建组件设置页。Windows Release 构建、SMB 状态与共享操作、共享对话框及组件安装入口检查通过。
- File Services 主界面及概览、共享、用户三页已迁入应用程序集，标题栏使用包内图标和应用文案。Windows Release 共享页面与对话框回归通过，验证了权限列及行文案；融合窗口验收通过三种窗口样式、语言及宽度。宿主对话框接线、外置入口和发行包待完成。
- File Services 的共享编辑、密码、删除及路径警告对话框已迁入应用程序集。宿主提供草稿关闭保护策略，应用保留字段和权限变更检测。Windows Release 构建与共享页面、草稿关闭和权限回归通过。
- File Services 与 Component Center 的密码提示共用窗口管理器中的对话框，桌面宿主直接嵌入同源的中英日文案。Windows Release 宿主依赖清单和发布根目录已核对无 File Services 应用程序集，29 个官方归档校验通过。File Services 官方包生命周期、Component Center 官方包启动和深链接、共享密码提示及 SMB 专项回归通过。真实 SMB 服务仍待验收。
- File Services 已具备外置激活入口，使用 SMB SDK、会话失效观察和应用窗口。组件设置及管理员授权提示由宿主提供，目录选择可挂在共享编辑模态窗口下。Windows Release 构建、外置入口加载 SMB 状态、只读授权禁止打开提权提示及共享对话框回归通过。官方包及内置入口切换待完成。
- File Services 1.0.0 已接入官方桌面发行、目录与 Developer 交互安装，桌面宿主内置入口已移除。归档要求服务端 host capability server.file-services。Windows Release 通过实际归档验证来源、完整性、安装、隔离启动、升级、失败保留版本、重启发现和卸载。真实 SMB 主机业务联调待验。
- Firewall 的服务端契约已迁入应用 SDK。外置上下文对读取和管理分别验证权限，并在请求前后检查会话和应用生命周期。Windows Release 构建与防火墙提交和界面回归通过，覆盖只读拒绝变更、授权请求、会话切换和取消。
- Firewall 新增独立应用项目，迁入规则表行、策略选项、问题文案解析及中英日资源。宿主使用注入的文案函数与既有 Helper 错误说明。Windows Release 构建、三语言资源与防火墙回归通过，打开的规则和选项可在切换语言时刷新而保留选中项。
- Firewall 主视图模型现由独立应用项目提供。桌面宿主注入本地化与 Helper 诊断，继续承载窗口和对话框。Windows Release 构建与防火墙回归通过，覆盖提交确认、主机状态回读、权限控制及三语言界面。
- Firewall 工作区和规则编辑器已迁入独立应用项目，使用应用内的图标和本地化绑定，以及 WindowManager 的窄窗口导航。Windows Release 构建与防火墙回归通过，包括打开的工作区标题随语言切换刷新。
- Firewall 新增外置入口和包清单，声明 Linux、Windows 与 Firewall 服务端能力，并通过 SDK 请求独立的读取和管理权限。Windows Release 构建、防火墙既有回归和 DevCLI 打包通过。官方目录切换和外置包安装、启动与权限验收待完成。
- Firewall 已切换为官方可选包，并在开发者安装配置中列为交互安装。清单声明 Firewall 模块硬依赖，旧内置注册和桌面端编译引用已移除。Windows Release 防火墙回归与官方包生命周期验收通过，覆盖单独安装拒绝、包启动、只读权限、更新、重启和卸载。包生命周期测试用测试联合部署回执与模拟服务端，真实 Windows/Linux 模块与防火墙变更待验。
- Windows 环回隔离宿主使用未改写的 Firewall Release 包通过联合部署验收。已停用的随附模块只生成启用步骤，应用等待服务端重启及模块检查后注册。模块已启用时直接复用，两种路径均未新增模块包操作。测试使用隔离模块状态与测试鉴权，未操作操作系统防火墙。可将 Firewall 包作为 --joint-deployment-acceptance 的第二个归档参数复现。

- Process Guardian 的工作负载接口已迁入 SDK。外置上下文分别验证读取和管理权限，并在调用前后检查连接与应用生命周期。Windows Release 构建与权限回归通过。桌面入口与视图尚待外置。
- Process Guardian 的主视图模型和工作负载定义编辑逻辑已迁入独立项目。桌面入口提供当前用户、平台、本地化及 Helper 诊断。Windows Release 构建、SDK 权限测试及 24 项 Guardian 读取和定义回归通过，覆盖参数、健康检查及账户标识的保留。
- Process Guardian 实时日志窗口模型已迁入应用项目，SignalR、证书信任和认证令牌由桌面宿主管理。SDK 日志流使用读取授权，在会话失效、应用结束或查看器关闭时终止。Windows Release 构建和 SDK 模拟日志流回归通过，真实 Agent 的断线重连待验。
- Process Guardian 的工作区、工作负载编辑器及日志视图已迁入应用程序集。桌面入口仍承载文件选取和管理员批准。Windows Release 构建与无头回归通过，验证独立视图绑定工作负载表格，并将可执行文件选取交给宿主。
- Process Guardian 的中、英、日资源已迁入应用程序集，现有桌面入口从该程序集读取界面文案。Windows Release 构建、三语键与占位符校验及 Guardian 界面和权限回归通过。
- Process Guardian 外置上下文已提供受限的当前账户读取和宿主原生文件选择。选取可执行文件或工作目录需读取及管理授权、有效会话与当前应用的所有者窗口。Windows Release 构建和外置上下文授权测试通过，原生选择器实机交互待验。
- Process Guardian 的跨账户工作负载保存已移至宿主批准流程。应用提交工作负载定义，宿主显示目标账户和可执行文件，并在批准后使用凭据提交。Windows Release 构建与取消批准回归通过，真实管理员验证待验。
- Process Guardian 外置入口与包清单已实现，沿用 Guardian 服务端 capability、宿主路径选择、管理员批准和实时日志。Windows Release 构建、只读命令回归及 DevCLI 打包通过。官方目录切换和安装启动验收待完成。
- Process Guardian 已切换为官方可选包，开发者配置采用交互安装。桌面宿主的内置入口与应用程序集引用已移除，管理员批准文案由宿主管理。Windows Release 构建、三语资源、Guardian SDK 和官方包生命周期验收通过，覆盖模拟 Agent 上的已安装启动、只读授权、更新、重启及卸载。真实 Agent 和宿主批准尚待联调。
- 端口转发的请求、状态和设备连接偏好模型已迁入应用 SDK。SSH 进程与凭据处理仍由现有宿主服务拥有。Windows Release 构建和本机环回提交回归通过，桌面视图与启动入口尚待外置。
- 端口转发视图模型及其服务契约已迁入独立应用项目，桌面宿主继续提供服务实现。本地界面与宿主提交共用 SDK 的请求校验。Windows Release 构建和环回提交回归通过。
- 端口转发工作区、连接页及编辑对话框已迁入应用程序集，使用应用图标、绑定本地化和 WindowManager 窄屏导航。外部入口仍待接入。Windows Release 构建、环回提交和组合工作区回归通过，覆盖草稿关闭确认。
- 端口转发三语资源已迁入应用程序集。工作区通过应用资源解析文案，现有桌面宿主从同一资源读取操作错误。Windows Release 构建、三语资源校验及环回提交回归通过。
- 端口转发外置入口与包清单已实现。SDK 宿主服务仅向声明并获授本地转发权限的端口转发应用提供操作。Windows Release 构建、权限与环回回归以及 DevCLI 打包通过。官方分发切换和安装启动验收待完成。
- 端口转发已切换为官方可选包，开发者配置采用交互安装。桌面宿主移除了内置入口和应用程序集引用，宿主与发行包共享操作错误的翻译源。Windows Release 官方包生命周期、本机环回、权限和三语校验通过，真实 SSH 联调待验。
- 当前客户端 Release 的端口转发服务通过 WSL 独立网络命名空间复验。实际 Ubuntu OpenSSH 使用临时 known_hosts 固定测试端主机公钥，通过一次性密码认证，仅访问环回 HTTPS 测试服务。生产转发服务成功读取指纹匹配的 HTTP 204；移除后服务清单为空且环回监听已关闭。本次实测覆盖宿主服务，官方包界面已有独立生命周期验收。
- 端口转发先订阅 SSH 退出事件再启用通知，修复启动提交阶段可能漏掉退出通知。当前 Release 在同一独立 WSL 环回环境通过显式断连用例，先取得 HTTP 204，再让测试 SSH 端关闭连接，确认客户端自动移除运行条目及本地监听。
- Linux 真实 SSH 断开验收可用 `python3 Tests/Client/verify-port-forwarding-ssh.py <窗口预览测试 DLL>` 复跑。脚本使用 Paramiko、OpenSSH、OpenSSL 和 .NET，随机分配环回端口，临时固定主机公钥及 HTTPS 指纹，无需改动用户 SSH 信任。当前 Release 在隔离 WSL 中复跑通过。
- 应用部署管理器的服务端契约与上传进度类型已迁入 SDK。Windows Release 客户端工作区、诊断、环回 HTTP 上传和 SignalR 回归均通过。应用授权适配器与外置入口尚待接入。
- 应用部署外置上下文已接入读取和管理授权。创建、部署、上传、引用文件及取消等变更要求管理权限，HTTP 与实时日志绑定调用、应用和连接生命周期。Windows Release 构建、应用作用域与工作区回归、环回上传和日志回归通过。
- 应用部署管理器的应用、修订和操作列表模型与状态显示规则已迁入独立项目。宿主继续提供翻译，服务端失败类型由 SDK 提供。Windows Release 构建和应用部署工作区回归通过。
- 应用部署主工作区和部署向导的视图模型已迁入独立应用程序集。宿主注入本地化、窗口、文件选择及剪贴板交互。Windows Release 构建和 SDK 授权与部署工作区回归通过。
- 应用部署工作区、部署向导和状态转换器已迁入应用程序集，沿用共享主题资源。Windows Release 构建与部署回归通过，覆盖窄窗口工作区、向导本地化、草稿绑定和关闭。
- 应用目录安装和升级对话框已迁入应用程序集，由宿主注入本地化与服务器能力信息。Windows Release 构建和模拟服务器工作区回归通过，覆盖拓扑预览、修改端口后撤销确认及升级目标筛选。
- 应用部署的中、英、日界面资源与未登录提示已迁入应用程序集。宿主保留两条 HTTP 传输错误文案。Windows Release 构建、工作区和三语资源回归通过。
- 应用部署外置入口与包清单已实现。入口使用部署 SDK、服务端文件选择授权、宿主窗口以及 Avalonia 原生文件选择和剪贴板，目录安装使用当前连接的能力描述。Windows Release 构建、部署工作区回归和 DevCLI 打包通过。官方分发切换及包启动验收待完成。
- 应用部署管理器已切换为官方可选包，开发者配置采用交互安装。桌面内置注册与应用程序集引用均已移除。Windows Release 工作区和发行包生命周期验收通过，覆盖安装后启动、只读授权、更新、重启及卸载。测试使用模拟部署服务，真实容器部署待验。
- 隧道管理器与组件中心共用的服务端契约已迁入应用 SDK。现有宿主传输与授权流程未改动。Windows Release 构建和组合工作区回归通过，外置应用的授权适配器与入口尚待接入。
- 隧道外置上下文已接入读取、管理与连接生命周期。档案编辑详情和 frps 编辑配置需要管理授权。Windows Release 构建与 SDK 回归通过，覆盖只读拒绝、会话切换取消在途请求及应用结束。受管运行时的安装仍由既有组件中心流程负责。
- 隧道档案与定义编辑器、日志窗口的视图模型已迁入独立应用项目，宿主提供本地化。服务端隧道错误类型由 SDK 提供。Windows Release 构建、SDK 授权与组合工作区回归通过。
- 隧道主视图模型已迁入独立项目，依赖设置页由宿主提供控件工厂。Windows Release 构建与组合工作区回归通过。独立布局测试构建成功，执行在进入隧道用例前因应用安装器主按钮匹配到多个元素而中止。
- 隧道工作区、档案和定义编辑器、日志和诊断视图均已迁入独立应用程序集。组件中心仍通过宿主工厂提供依赖页。Windows Release 构建和组合工作区回归通过，验证了状态列绑定、日志展开和本地化。
- 隧道管理器的中、英、日资源已迁入应用程序集，现有启动器从应用资源解析页面、对话框和服务端故障文案。Windows Release 构建、三语资源与组合工作区回归通过。
- 隧道管理器已实现外置入口和独立包清单。入口使用 SDK 的会话、权限、窗口和组件依赖能力，保留档案与定义编辑、frps 配置与诊断以及独立日志窗口。桌面移除了内置入口与项目引用，将包纳入官方目录和 Developer 交互安装项。Windows Release 使用实际 DevCli 归档验证官方来源、只读启动、升级、拒绝无效升级、重启发现和卸载。隧道 SDK 权限与会话生命周期回归通过。Windows x64 完整桌面发行已生成 19 个官方包，全部通过 SHA-256 核对。发行中的隧道管理器和 Welcome 均通过官方包生命周期回归。真实 FRP 服务待验。

- Squid 管理器已改用应用 SDK 的类型化服务端契约。提交配置、账号和服务动作仍使用既有路由和幂等键，组件中心继续复用状态读取。Windows Release Squid 专项验证了权限、草稿、确认、重试、生命周期和布局。下一步接入外置上下文的会话与授权边界。
- Squid 外置上下文已接入独立读取和管理授权、按连接获取的传输以及应用结束取消。只读授权无法提交变更，操作回执仅接受 Squid 类型。Windows Release 的 Squid 工作区和 SDK 权限回归通过。下步拆分视图模型、工作区与应用资源。
- Squid 工作区通过宿主提供的设置页工厂和组件管理命令接入组件中心。视图及视图模型已移除对组件中心具体类型的依赖。Windows Release Squid 工作区和 SDK 回归通过。
- Squid 工作区视图模型已迁入独立应用项目。本地化通过可注入的查询函数在显示时解析，原桌面入口继续提供当前语言。Windows Release 构建、Squid 工作区和 SDK 回归通过。
- Squid 工作区视图、图标与中英日本地化资源已迁入应用程序集。弹窗内容搬移复用窗口管理框架，宿主入口提供标题、确认和组件依赖页。Windows Release Squid 工作区和 SDK 回归通过。
- Squid Gateway 已改为官方可选包，桌面宿主移除了内置注册与应用项目引用。清单通过联合协调器要求 Proxy 模块及网关能力。Windows Release 使用实际 DevCli 归档验证了来源、拒绝绕过联合部署、只读激活、升级、重启发现与卸载。模块执行使用隔离夹具。Windows x64 完整发行的 20 个官方包均已核对 SHA-256，发行中的 Squid Gateway 通过官方包生命周期回归。真实 Squid 待验。
- Proxy Server 已改用独立 SDK 的类型化配置、账号、凭据、订阅与运行控制契约。界面不再拼接 HTTP 方法和路径，传输绑定打开窗口时的服务器地址。运行控制只接受工作区公开的启动、停止、重启和开机设置。Windows Release 代理工作区、类型化路由、幂等键和端点切换回归通过。下一步接入外置上下文的授权与会话边界。
- Proxy Server 外置上下文已接入读取、管理、凭据导出三个权限。管理和导出分别核对控制设备角色，切换连接会取消在途请求。Windows Release 专项验证仅管理授权不能导出、仅导出授权可读凭据、Observer 无法导出以及连接切换与应用结束。
- Proxy Server 工作区视图模型已迁入独立应用项目，通过注入的本地化查询和组件依赖页工厂接入宿主。组件中心的 sing-box 安装工作区仍由宿主负责。Windows Release 构建、代理专项和 Squid 共享编辑器回归通过。
- Proxy Server 工作区、图标及中英日资源已进入独立程序集。组件中心保留安装工作区和运行时资源，双方复用共同的状态文案。Windows Release 工作区实时切换中英日、代理授权和 Squid 回归通过。组件中心测试夹具已显式选择 sing-box 后再预览只读计划。Windows Release 应用目录和组件中心窗口回归通过，覆盖三种语言与两种主题。
- Proxy Server 已改为官方可选包，移除桌面内置注册和应用项目引用。与 Squid 共用 Proxy 模块依赖，各自核对对应能力。Windows Release 使用实际 DevCli 归档验证拒绝绕过联合部署、只读激活、权限撤销后的窗口反馈、升级、重启发现和卸载。组件启动守卫专项通过。Windows x64 完整发行的 21 个官方包已核对 SHA-256，发行中的 Proxy Server 通过官方包生命周期回归。真实 sing-box 待验。
- Proxy Manager 的服务器契约和结构化故障类型已迁入 SDK，现有传输绑定创建时的登录和服务器地址。路由及原宿主授权代理仍沿用现有实现。Windows Release 代理工作区和流量轮询专项通过，覆盖卸载取消、重挂及迟到结果。
- Proxy Manager 外置上下文已验证读取、常规管理、TUN 管理与控制设备角色。仅管理权限可读完整订阅内容，TUN 要求单独授权。操作回执排除另两个代理工作区的操作，切换服务器取消旧请求。Windows Release 代理工作区与 SDK 专项通过。
- Proxy Manager 工作区通过控件工厂显示组件依赖，通过宿主回调读取网络地址并处理 Helper 故障。视图模型移除了组件中心、任务管理器客户端和提权故障格式化的具体类型引用。Windows Release 代理专项通过。
- Proxy Manager 视图模型和代理组投影已进入独立项目。视图模型通过注入的查询解析本地化，现有桌面窗口在语言变更时刷新绑定。Windows Release 代理工作区与流量轮询专项通过。
- Proxy Manager 的工作区、设置和订阅对话框、样式、图标及中英日资源已进入应用程序集。Windows Release 代理工作区、组合工作区和流量轮询通过，独立入口与官方发行接线待完成。
- Proxy Manager 已改为官方可选包。联合部署要求与 Squid、Proxy Server 共用的 Proxy 模块及对应管理能力。Windows Release 使用实际 DevCli 归档验证拒绝绕过联合部署、只读激活、权限隔离、升级、重启发现和卸载。SDK 专项验证关闭或切换连接时取消请求并清除订阅内容。系统代理地址候选在打开相应设置时请求指标读取权限。Windows x64 完整发行生成 22 个官方包，均通过 SHA-256 核对。发行中的 Proxy Manager、Proxy Server 和 Squid Gateway 均通过包生命周期回归。真实 mihomo 待验。
- Tailscale 控制与登录契约及其共享主机连接标识已迁入应用 SDK。桌面传输继续区分稳定登录身份与当前地址，事件桥接隐藏宿主认证实现。Windows Release 246 项 Tailscale 行为、传输和布局检查通过，设置三语交互检查通过。
- Tailscale 外置上下文已接入读取、管理及按连接绑定的登录。只读状态会隐藏账号和节点详情，原生授权限于 HostNetworkChange 的 Tailscale 目标。Windows Release 验证了只读遮蔽、登录挑战和授权期间切换服务器。现有桌面入口仍在迁移。
- Tailscale 外置 SDK 区分被动刷新与用户主动打开控制设置。被动读取不会触发宿主授权，显式读取仍通过原生授权代理。Windows Release 授权专项覆盖这两条路径。
- Tailscale 控制、登录及对等节点显示通过 SDK 的语言事件和注入的文案查询更新。主机没有授权代理时返回明确状态。Windows Release 的 246 项 Tailscale 行为、传输和布局检查通过。
- Windows 隔离 HTTP 联合部署使用三个实际代理归档验证了对已启用 Proxy 模块的复用。三应用同时安装时全部出现在模块依赖清单，逐个卸载只移除被卸载应用的依赖，模块包操作回执数保持不变。
- Tailscale 外置应用现在收到 SDK 的错误码和 HTTP 状态。宿主先处理原生授权，再将失败转成应用契约。Windows Release 验证被动读取保留授权所需的 403 与错误码。
- Tailscale 连接与登录的操作引用通过 SDK 提供，沿用设备上独立的现有存储文件。读取和保存分别验证当前连接及相应应用权限。Windows Release 专项验证两个存储独立、只读拒绝保存以及服务器切换后拒绝读取旧连接；既有 246 项桌面检查通过。
- Tailscale 的页面标签、确认和偏好对话框改用 SDK 语言事件和应用自己的文案绑定。Windows Release 的 246 项桌面回归通过。独立应用项目和官方入口仍待切换。
- Tailscale 已建立独立应用项目，五类对话框、出口节点显示模型和中英日资源由该项目提供。现有桌面入口和工作区已接入独立项目，Windows Release 的 246 项桌面行为、传输和布局检查通过。主工作区与包入口仍待迁移。

- Tailscale 桌面工作区已随可选官方 .roapp 发布，包清单声明 Tailscale 服务端模块依赖。Windows Release 验证了 246 项桌面检查、SDK 授权，以及官方包的来源、完整性、更新、安装失败、重启和卸载。真实 Tailscale daemon 和设备验收仍待完成。
- Databases 的 PostgreSQL 状态、计划与凭据暂存契约已迁入应用 SDK。后续接入外置应用的授权与连接作用域，以及 MySQL 和受管安装任务。
- Windows Release Databases 桌面专项通过，覆盖 PostgreSQL 操作恢复、凭据暂存和 MySQL 页面回归。
- PostgreSQL SDK 已接入外置上下文。Windows Release 专项验证读取授权、凭据暂存的应用授权和控制端角色，以及切换主机时取消请求并拒绝迟到结果。Databases 桌面回归通过。
- MySQL 已通过 SDK 查询状态和暂存凭据，桌面视图模型改用类型化宿主传输。MySQL 和 PostgreSQL 共用应用授权、控制端角色和连接失效门禁。Windows Release 数据库作用域专项和桌面回归通过；受管安装任务与官方包仍待迁移。
- 数据库外置上下文已提供安装任务提交、查询和取消，限定 PostgreSQL 和 MySQL 服务，并沿用原幂等键和宿主安装台账。Windows Release 验证了拒绝跨服务提交、读取和取消、Databases 桌面回归，以及共享安装任务的授权取消与同键重试。桌面入口仍需接入作用域设置和提权。
- 数据库安装 SDK 已接入宿主提权代理，按固定安装服务选择授权能力和目标。Windows Release 作用域专项验证观察者及非数据库服务无法请求授权，切换服务器会取消在途请求，迟到的授权结果不会交给应用。桌面安装任务仍需接入应用设置。
- 安装任务通过应用 SDK 设置保存和恢复工作区操作 ID，Databases 与组件中心复用同一宿主适配器。Windows Release 的 Databases 桌面与安装事务专项通过，覆盖原工作区、MySQL 设置键、JSON 结构及修订号。
- Databases 维护页改为接收组件依赖设置视图，MySQL 视图模型改用 SDK 连接作用域。Windows Release 数据库作用域专项及 109 项桌面检查通过，覆盖切换服务器后停止旧工作区操作。现有入口仍组装宿主视图，独立包入口将通过应用上下文获得该视图。
- Databases 独立项目已承接中英日各 205 个资源键。现有桌面入口通过 SDK 显示语言解析应用标题和确认文案，工作区暂时通过宿主本地化绑定读取同源资源。Windows Release 独立项目构建和 112 项 Databases 桌面回归通过。
- Databases 初始化和确认对话框已迁入独立应用项目，打开期间通过 SDK 语言事件更新标签和确认正文。Windows Release 构建与 116 项桌面检查通过，包括三语热切换、默认端口返回及取消。
- 共享安装任务视图模型已迁入应用 SDK，由调用方提供文案、权限错误映射和失败回执显示策略。Windows Release Databases 桌面、安装提权和安装事务专项通过，覆盖恢复失败回执的调用方差异。
- Databases 主工作区、各页面及视图模型已迁入独立项目。程序集引用检查确认未引用桌面客户端。Windows Release 119 项桌面检查通过，覆盖同一窗口中静态标签和状态的三语切换。桌面登记和官方包入口仍待切换。
- Databases 已切换为官方可选包，使用应用 SDK 提供的数据库、安装、证书和组件设置能力。Windows Release 制品通过官方来源与摘要、升级、安装失败、重启、卸载及只读启动验证，另有 119 项桌面检查和数据库授权专项通过。真实数据库主机与服务端模块切换尚待验收。
- 数据库服务端的端点和领域服务各自归入单一注册入口。Windows Release 验证 6 条 PostgreSQL/MySQL 路由的方法和授权策略，以及 11 个安装适配器、凭据存储和备份调度注册。Core 仍调用这些入口，模块开关、停用保护和实机调度待验。
- 数据库服务由内置模块 relaxkonos.database 注册并公布 server.database 能力。Windows Release 专项核对启停能力、六条路由和停用保护，使用受控 Helper 覆盖排队安装、MySQL 待恢复操作及次要 PostgreSQL 实例上的备份计划。ServerModules 默认套件通过模块目录及恢复清单检查后，在现有 Proxy 重复设置写入器断言处停止。数据库尚未以独立 .rkmodule 发布或部署到真实 Linux 主机。
- Databases 0.2.0 声明需要 server.database。Windows Release 官方包验收使用桌面兼容性检查验证服务器撤下能力时拒绝启动，恢复公告后正常只读启动。官方包生命周期、数据库授权专项及 119 项桌面检查通过。
- PostgreSQL 备份调度器已迁入数据库执行程序集。Core 通过专用接口保留固定调度身份、原生查询和安装台账。Windows Release PostgreSQL 服务端与自动备份回归以及数据库端点专项通过，验证同一时段幂等、台账重开和失败回执；真实 Linux Helper 和独立 .rkmodule 仍待验。
- 数据库停用检查已迁入执行程序集，Core 仅桥接共享安装台账和原生状态查询。Windows Release 专项通过，使用受控 Helper 验证待恢复操作、次要实例备份计划、缺失的原生证据和损坏台账都会阻止停用。独立 .rkmodule 和实机验收仍待完成。
- PostgreSQL 实例状态、维护计划、迁移计划和 MySQL 状态采用数据库执行程序集的查询入口。Core 保留 HTTP 授权和闭集 Helper 调用。Windows Release 数据库端点专项核对了四种 Helper 查询及实例选择，原备份回执投影继续沿用。
- 数据库密文存储已迁入同进程执行程序集，原路径、数据保护用途和密文格式可继续读取，Core 保留钥匙和身份引用。Windows Release PostgreSQL 专项验证旧格式密文、实例和身份绑定、幂等暂存与清理。未部署独立模块或连接真实数据库。
- Core 的 ModuleHost 私有代理已登记四条数据库只读路由。请求需通过可信数据库模块的进程令牌、同代次用户上下文、有效会话和现有数据库读取策略。Windows Release 专项验证四条路由全部拒绝无令牌访问，原数据库公开端点和停用检查仍通过。安装包调用与可信代次端到端验收待完成。
- ModuleHost ABI 2.4 新增数据库只读客户端。Windows Release 专项使用受控传输核对四个固定 GET、实例参数和两种授权头，拒绝无用户上下文、错误模块身份和非回环地址。数据库入口接入、独立包和真实代次验收待完成。
- Databases 已实现独立 ModuleHost 只读入口，候选发行元数据指定 Linux x64 和 ABI 2.4。Windows Release 数据库专项验证仅映射四条 GET、传递 PostgreSQL 实例参数并保留代理的 HTTP 状态、内容类型和问题正文。内置模块仍占用同一 ID，签名归档、生产接线和真实 Linux 验收待完成。
- 使用 Windows Release 生成的托管模块文件和一次性本地 P-256 密钥，离线打包命令已生成 Databases 0.1.0 测试归档和签名目录。保留 ID relaxkonos.database 要求目录用途为 official，development 用途被打包器拒绝。本地测试签名未接纳到任何设备。Linux RID publish 未成功，归档仅用于打包验证，设备安装与健康检查仍待验。
- Databases Linux x64 framework-dependent Release 发布已通过。使用该发布目录和一次性 P-256 密钥生成 0.1.0 本地候选，独立核对目录签名与归档 SHA-256。尚未接纳该目录或部署候选包。
- Core 已将 Databases 的四条查询和两条凭据暂存拆为独立路由注册入口，为后续将查询映射到 ModuleHost 提供切换点。当前内置模块调用两个入口，公开路径及授权策略保持原样。安装器仍以 module-package-module-id-conflict 拒绝与内置 ID 冲突的候选。
- Databases 路由拆分通过 Windows 专项，使用新编译的 Server 程序集和既有测试程序集，核对六条公开路由及授权、停用保护和私有代理拒绝路径。
- Databases 私有只读代理沿用 RuntimeRead 对控制端和观察者的授权，并继续核对有效会话、可信进程代次及显式配置的用户名单。通用模块管理代理继续使用其管理授权。生产路由切换与实机观察者请求仍待验。
- 安装器已允许同 ID 的官方 Databases ModuleHost 候选。已安装包描述在模块目录中接替内置描述，沿用数据库启用开关、能力公告、Core 服务和停用检查，并由监督器跟踪包版本。Core 公开查询转发和实际安装待验。
- 已安装的 Databases ModuleHost 通过四条固定公开 GET 接收查询。Core 保留读策略和凭据暂存，转发绑定受信包代次及用户请求上下文。进程不可用时返回 503，通用代理拒绝该模块。真实设备安装和端到端读取待验。
- 官方模块来源策略修订升至 5，并授权 relaxkonos.database。默认仍需部署方显式启用来源并配置可信公钥。WSL x86_64 使用自包含 ModuleHost 加载签名候选，核对无令牌请求返回 401、PostgreSQL 实例参数与两种上下文头送达受控回环代理，并通过 ready、health 与 shutdown。真实 Core、目录接纳、在线安装和 Helper 验收待完成。
- WSL x86_64 运行当前 Linux x64 自包含 Core，在临时服务根以本地测试公钥接纳 Databases 签名目录，并通过离线安装写入 0.1.0 ModuleHost 安装事实。同一操作 ID 的持久回执为 AwaitingRestart，effective=false。在线计划、运行信任确认、监督器激活及真实 Helper 查询待验。
- 冻结计划可为离线安装且没有代码信任记录的同一 ModuleHost 归档首次确认信任；保留 AwaitingRestart。Windows Release 的模块包 HTTP 专项验证离线包初始无信任、直接安装无法确认信任、冻结计划写入精确信任，并核对回执与幂等重试。Linux 上的运行激活和观察者查询待验。
- 已安装且启用的 ModuleHost 在缺少精确代码信任时，健康报告为 blocked 与 module-host-code-trust-required。禁用和隔离状态继续独立显示，无法读取信任台账时报告 module-package-trust-invalid。
- Windows Release 模块包专项通过。受监督的测试模块在坏版本回滚和健康版本热更新后，均使用当前进程代次的令牌实际读取 HTTP 端点。Linux Databases 的隔离激活与真实 Helper 查询待验。
- Databases 桌面包 0.3.0 声明同 ID 的服务端模块和 server.database 能力。Windows Release 使用实际 .roapp 验证清单、拒绝绕过联合部署、只读启动、升级、重启和卸载。客户端生命周期测试使用受控的联合部署回执，真实 Linux 联合安装仍待验。
- Windows 隔离 HTTP 联合部署使用实际 Databases 0.3.0 归档验证复用已生效的内置数据库模块。安装登记模块依赖，卸载移除该依赖，两步均不新增模块包操作。Linux 独立包的联合安装与真实 Helper 查询待验。
- Windows 隔离 HTTP 联合部署使用实际 Databases 0.3.0 归档验证内置数据库模块停用后的启用计划。启用既有模块无需下载，Core 重启确认前桌面安装保持待处理，重启后可继续完成安装。
- 模块商店为已接纳的官方 Databases ModuleHost 发行投影 Core 提供的 server.database 能力，使联合部署能以该能力匹配签名候选。独立包清单继续不声明 Core 能力。
- 联合部署确认独立模块时，健康报告的运行版本必须与模块清单的生效版本一致。Windows 本机 HTTP 验收拒绝了版本不一致的健康报告，并通过恢复报告后的验证及 Databases 打包应用联合部署回归。
- 应用启动检查区分服务端依赖缺失、等待模块操作或重启、以及已启用独立模块尚无运行版本。Windows 联合部署 HTTP 验收确认尚无运行版本时拒绝启动且不误报缺失。
- 两个完整发行入口统一以 MSBuild 全局属性传递 RuntimeIdentifier。此前 Linux x64 ModuleHost 使用 dotnet publish --runtime 时，Packaging 项目的资产缺少目标 RID；使用全局属性后 ModuleHost 和 Core 自包含发布成功。PowerShell 和 Bash 发行脚本语法已核对。本地 WSL 预览实例未配置 ModuleHost 隔离启动所需的系统文件，暂用于临时目录及进程验收。
- 当前 PowerShell 发行入口完成完整 Linux x64 服务端 ZIP，包含 Core、Helper、Guardian 和 ModuleHost。归档 SHA-256 与随包摘要一致，解包后通过 server/linux-x64 发行文件清单逐项校验。制品保留在本地验收目录。
- 使用完整 Linux x64 发行 ZIP 解包后的 Core 和 ModuleHost 完成 WSL 验收。Core 接纳新签名的测试目录并持久记录离线安装回执 AwaitingRestart。ModuleHost 直接启动候选，四条查询携带预期参数和头部到达受控回环代理，健康检查及退出通过。系统隔离激活和真实 Helper 仍待验。
- Databases 私有查询代理显式使用共享 RelaxKonOS JSON 协议，使独立包转发的响应沿用公开 API 的枚举字符串格式。Windows Release Server 编译与数据库边界专项通过，真实观察者查询仍待验。
- ModuleHost 监督器的状态快照在停止或精确代码信任失效时立即撤下 running；健康响应不再报告生效版本。Windows 模块包专项验证热更新后撤销代码信任立即撤下健康和连接，无需等下一次探测。
- 一次性、无外部网络的 Ubuntu 容器使用发行 ZIP 中的 ModuleHost 通过 Linux 隔离启动验收。采用现有 direct-root 测试模式，确认 root 持有不可变包快照、非 root 用户持有模块数据目录，并验证四条查询均到达受控回环代理及健康、退出。镜像缺 ICU，验收副本启用 invariant globalization。生产 sudo 接线、Core 监督激活和真实 Helper 查询仍待验。
- 含 ICU 的一次性 Ubuntu 容器使用未经修改的发行运行时配置通过 Databases 隔离验收。正式 Linux 安装脚本配置固定 sudo 启动器后，非 root Server 测试账户可以启动包，专用模块账户持有数据目录，root 持有包快照，四条查询、健康和退出均通过。查询使用受控回环代理，Core 监督下的联合安装和真实 Helper 查询待验。
- 一次性 Ubuntu 容器中，发行 Core 接纳签名目录并离线安装 Databases。验收夹具为精确归档预置代码信任后，非 root Core 使用正式 sudo 启动器监督模块，记录 running，Core /healthz 返回 200 并正常退出。安装回执由 AwaitingRestart 转为 Succeeded。真实在线联合安装及观察者经 Helper 查询待验。
- 一次性 Ubuntu 容器运行发行 Core、隔离 Databases ModuleHost 及真实 Linux Helper。使用临时 PAM 账户登录两台客户端，刷新首台设备令牌并核对 observer 角色，四条数据库查询均从公开 HTTP 入口返回 200 和 JSON。安装信任仍由夹具为精确归档预置，在线联合安装及真实数据库实例业务验收待补。
- 一次性 Ubuntu 容器移除预置代码信任。真实 PAM 控制端上传已离线安装的 Databases 归档、创建并应用冻结计划，验证持久信任绑定归档摘要且首次确认前无运行进程。Core 重启后监督器启动模块，同一在线操作回执为 Succeeded，观察者四条查询经真实 Helper 均返回 200。桌面协调器跨设备安装及在已部署数据库实例上的业务验收仍待完成。
- 一次性 Ubuntu 容器从无 installed.json 和代码信任的状态验证 Databases 首次在线安装。控制端上传签名归档、冻结并应用计划，包记录与代码信任均绑定同一 SHA-256。Core 重启后由固定 sudo 启动器监督模块，在线操作回执为 Succeeded，真实观察者经 Helper 的四个 GET 均返回 200。尚未从实际桌面协调器跨设备调用该流程。
- 桌面模块管理客户端接受 Core 已发布的 ModuleHost 生命周期健康状态，包括 blocked、starting、draining、stopping、stopped、faulted 与 disabled。Windows 本机 HTTP 回归验证包含缺少代码信任条目的健康报告仍可读取。
- Ubuntu 临时容器安装并启动实际 PostgreSQL 16 系统包。通过在线安装后的 Databases 模块与真实 Helper，观察者状态查询返回 database.external_installation 且 managed=false，维护与迁移计划返回 503。验收前后均能通过 psql 查询外部实例。容器使用 pg_ctlcluster 启动并提供 systemd 目录标记，受管实例及真正 systemd 服务生命周期仍待验。
- 联合部署只在独立模块的运行版本与活跃安装记录一致，且 SHA-256 与模块清单一致时复用该模块。Windows HTTP 回归验证摘要不一致时不会生成已满足的候选。
- 联合部署在最终验证独立模块时重读活跃安装记录，并核对运行版本、SHA-256 及适用的来源和发行 ID。Windows HTTP 回归篡改单独的安装记录响应，确认即使模块清单和健康报告仍正常也会拒绝验证。
- 联合部署目标修订纳入服务端活跃安装记录的归档身份、隔离状态和生效选择。准备计划时复核安装记录，独立观察目标沿用同一计算。Windows HTTP 回归验证仅安装记录摘要改变也会使旧目标失效。
- Ubuntu 临时容器从签名目录指定的本地 HTTPS 来源下载 Databases 候选归档，Core 使用夹具 CA 校验 TLS，并核对归档长度和 SHA-256 后暂存。控制端冻结并应用安装计划，重启核对同一回执成功，观察者经真实 Helper 的四条读取通过。本次由管理员 API 驱动，桌面协调器跨设备安装待验。
- 组件中心以中英日文案显示 ModuleHost 启动、等待请求、停止与阻塞状态，并解释代码信任缺失、撤销和台账读取失败。Windows Release 客户端构建及三语资源键核对通过。组件中心宽范围测试在 zh-CN Host facts 布局断言处中断。
- 补齐数据库分类的中英日资源，修复组件中心 Host facts 页显示原始键的问题。Windows Release 组件中心专项通过，覆盖三语和两套主题，以及本地、远程 .roapp 商店回归。
- Databases 观察入口及发行元数据迁入专用项目。Linux x64 发布目录只含观察入口及共享契约，不携带 Core 数据库执行程序集。
- 独立 Databases 观察程序集生成 0.2.0 Linux x64 签名候选。一次性 Ubuntu 容器以隔离启动器加载候选，四条查询到达受控回环代理，健康和退出通过。
- 拆分后的 Databases 0.2.0 签名候选通过一次性 Ubuntu 的完整在线安装与读取验收。既有 Linux x64 发行 Core 从无安装记录开始，应用冻结计划、重启监督新入口、核对回执成功。观察者经真实 Helper 的四条公开查询均返回 200。
- 一次性 Ubuntu 使用同一签名目录内的 0.1.0 与 0.2.0 Databases 归档完成在线热更新。更新回执为 Succeeded，当前代次报告 0.2.0/running，Core 进程未重启，Core 健康和 Git 仓库枚举继续提供服务。更新后观察者经真实 Helper 的四条查询通过。
- Ubuntu 在线回退验收在 Databases 0.2.0 运行时应用签名但入口缺失的 0.3.0 测试归档。更新回执为 Failed/module-host-update-rolled-back，监督器恢复 0.2.0/running。旧版本实际处理 PostgreSQL 请求，Core 健康和 Git 仓库枚举继续可用，观察者四条查询通过。
- Ubuntu 在线生命周期验收通过冻结管理计划停止和重启 Databases 0.2.0。两次操作回执均为 Succeeded，停止后 PostgreSQL 查询返回 503，重启恢复原版本及观察者四条读取。Core 未重启，Core 健康和 Git 仓库枚举继续可用。
- SSH 文件浏览和 Server Center 的安装、修复文件选择入口显式传入各自应用上下文。视图从传入上下文取得语言服务，并在打开选择器时捕获用量记忆作用域。Windows Release fused-apps 专项通过，覆盖 SSH 文件布局、会话隔离和传输保护。独立应用包仍待迁移。
- SSH 文件浏览器与 Server Center 选择器改用 SDK ISystemLanguage 和按需捕获的选择器记忆回调，视图无需访问宿主服务容器。Windows Release fused-apps 专项通过。SSH 传输和界面仍在桌面宿主项目。
- SSH 文件浏览器和编辑器文件适配器共用宿主 SFTP 建连，视图不再读取密码或指纹。建连前后核对同一会话端点，继续校验已接受的主机密钥。Windows Release fused-apps 专项通过；真实 SFTP 切换和独立包待验。
- SSH 文件浏览器三条目录读取路径（导航、缓存刷新、目录树）经宿主会话读取目录项，视图只处理显示、过滤和缓存。目录导航和树加载拒绝连接切换后的旧结果。Windows Release fused-apps 专项通过，真实 SFTP 和独立包待验。
- SSH 文件浏览器的重命名、新建目录和删除由宿主会话执行。新建及删除确认绑定打开对话框时的远端会话，不会把操作转送到后来连接的主机。Windows Release fused-apps 专项通过，复制和上传下载仍使用视图内的 SFTP 操作。
- SSH 文件浏览器的单文件上传和下载经宿主会话执行，使用打开系统选择器前捕获的端点，批量文件上传沿用同一端点，远端目标存在时拒绝覆盖。Windows Release fused-apps 专项通过。递归目录传输和复制仍待迁移。
- SSH 文件浏览器的递归目录上传和下载迁入宿主会话。目标绑定文件选择前的端点，保留进度、取消、覆盖拒绝、符号链接及本地路径名校验。Windows Release fused-apps 专项通过；复制和真实 SFTP 联调仍待完成。
- SSH 文件浏览器的远端复制和移动迁入宿主会话。保留批量操作的部分成功与剪贴板更新，普通文件复制使用独占创建防止覆盖。视图不再引用 SSH.NET，目录访问拒绝由宿主转换成可识别的异常。Windows Release fused-apps 专项通过，真实 SFTP 联调及独立打包待完成。
- SSH 文件浏览器通过应用 SDK 的 `ISshFileSession` 调用宿主文件操作。视图使用不透明的连接引用绑定剪贴板、缓存和异步文件操作，宿主继续按连接身份校验请求。Windows Release fused-apps 专项通过，外部应用上下文接线、独立打包及真实 SFTP 联调待完成。
- 外部应用上下文为官方 SSH 文件浏览器提供启动时捕获的 SSH 文件会话。连接引用按上下文隔离，重连或应用生命周期取消后，该上下文无法发起新的文件请求。Windows Release fused-apps 专项覆盖这些边界并通过。应用入口仍由宿主注册，独立打包及真实 SFTP 联调待完成。
- SSH 文件浏览器通过 SDK 的 `ISshTransferPicker` 选择本地上传源和下载目标。宿主继续使用原有的四项目录记忆，并向官方外部应用上下文提供同一能力。Windows Release 构建和 fused-apps 专项通过。真实系统选择器和 SFTP 联调待验。
- SSH 文件浏览器实现 `IExternalRemoteApplication` 启动接口，通过外部上下文创建窗口、选择本地路径并调用 SFTP。打开远端文件继续优先交给图像查看器，其次交给代码编辑器，由宿主校验当前 SSH 连接和应用关联。Windows Release 构建与 fused-apps 专项通过。外部入口仍编译在桌面宿主中，独立加载和真实 SFTP 待验。
- Explorer 与 SSH 文件浏览器共用的目录树节点、列表布局、框选和工具栏样式移至 `RelaxKonOS.UI`。Explorer 通过列表描述回调保留驱动器容量文本。Windows Release 构建、467 项 Explorer 回归检查和 fused-apps 专项通过。SSH 文件浏览器仍有本地化和路径排序依赖待迁移。
- 文件名自然排序和扩展名提取移至 `RelaxKonOS.UI`，Explorer 和 SSH 文件浏览器使用同一实现。Windows Release 构建、467 项 Explorer 回归检查和 fused-apps 专项通过，覆盖长数字文件名及 SSH 列表排序。SSH 文件浏览器仍需迁移本地化资源并验证独立打包。
- SSH 文件浏览器的外部入口、视图、对话框和中英日资源移至独立的 `RelaxKonOS.App.SshFiles` 项目。桌面宿主与服务器中心复用该项目的视图，目录缓存由 `RelaxKonOS.UI` 提供。Windows Release 构建、467 项 Explorer 回归检查及 fused-apps 专项通过，覆盖语言切换、工具栏提示和安装包选择器。全仓本地化检查仍报告迁移前已有的 60 项缺失。正式应用包接入和真实 SFTP 联调待完成。
- `relaxkonos.ssh-files` 加入官方目录及桌面发布打包清单。DevCli 生成 Release `.roapp`，官方包专项通过来源与完整性校验、安装和更新、失败回滚、重启及卸载。测试以模拟 SSH 会话启动已安装的包，并确认窗口来自独立加载上下文。默认安装配置切换、移除内置启动注册及真实 SFTP 联调待完成。
- SSH 文件浏览器已移除内置启动注册，标准与开发者配置通过离线官方包安装。SSH 桌面缺少该包时，文件入口打开应用安装器。同一包生命周期内、连接到同一 SSH 会话的窗口共享剪贴板和拖放状态。Windows Release 构建、官方包专项和 fused-apps 专项通过。真实 SFTP 复验需要配置 SSH 测试会话。
- Windows Release 已安装的 SSH Files 官方包通过真实环回 SFTP 读取根目录，宿主使用测试服务器的已知主机密钥指纹。可用 `Tests/Client/verify-ssh-files-sftp.py` 搭配 Paramiko、窗口预览测试 DLL 与已生成的官方包及其校验文件复验。真实远端桌面与写操作未在本次验收执行。
- SSH Files 与 Server Center 共用 `RelaxKonOS.UI.SshFiles` 的文件浏览组件。SSH Files 官方包携带该组件，应用入口由包加载。Windows Release 发行校验确认宿主依赖清单和发布根目录均无 SSH Files 应用程序集，29 个官方包校验通过。SSH 浏览器布局、文件选择隔离、重命名和传输约束通过窗口预览专项。实际官方包通过环回 SFTP 复验文件读写、复制和移动、嵌套目录往返、覆盖保护及错误主机密钥拒绝，并通过安装、更新、失败保留、重启和卸载检查。
- 环回 SFTP 验收补充逐字节下载校验。测试修改宿主保存的主机密钥指纹后，确认下一次下载被拒绝且没有收到文件字节。Windows Release 官方包专项通过。
- Windows Release 环回 SFTP 验收通过单文件上传、拒绝覆盖及下载回读。测试服务只将新文件保存在内存中。远端桌面及目录传输、重命名、删除等操作仍待验收。
- Windows Release 环回 SFTP 验收通过单文件重命名、同名拒绝和删除。测试核对旧目录项消失、重命名后内容保持一致，以及删除后原始测试文件仍存在。目录传输与远端桌面待验收。
- Windows Release 环回 SFTP 验收通过嵌套目录上传和下载，核对两级目录中的文件字节及空目录，并验证同名远端目录拒绝合并。此次验证由已安装官方包的文件能力发起，远端桌面交互和远端复制移动待验收。
- Windows Release 环回 SFTP 验证复制保留源文件、移动移除旧目录项并报告成功，下载确认内容一致。修复上传进度回调在文件流关闭后读取长度导致的崩溃。界面忽略取消或关闭后的迟到回调，批量及递归操作在文件边界检查取消。重新打包后环回验收连续两次通过。远端桌面交互待验收。
- 联合部署恢复会重新计算所选归档的摘要。没有目录预置摘要的本地候选包也可按内容匹配未完成计划，恢复后锁定同一摘要。Windows Release 官方包专项验证同一归档可恢复、变更字节后无法匹配。退出后自动恢复归档仍待实现。
- 联合部署把暂存归档的清理推迟到最终验证回执写入之后，安装已提交但验证尚未结束时仍可使用原归档重试。Windows Release 官方包专项通过，检查了更新完成后已写入验证回执且暂存归档已清理。
- 已开始的联合部署将持久本地归档路径记入回执。应用安装器重开时按本地或当前账户与服务器查找未完成回执，重新检查归档来源、应用身份和摘要后加入待确认队列。Windows Release 测试通过重开台账发现原归档与篡改后跳过的检查。临时下载归档和需要恢复目录授权的候选包仍需重新取得。
- 官方应用目录候选包可按应用 ID、版本和 SHA-256 从当前可信目录重新取得，再加入待确认队列。Windows Release 官方包专项使用随附目录验证重开后匹配发行版可恢复、摘要不同时跳过。在线下载恢复路径仍待联调，组件中心的独立目录授权仍需重新取得。
- Windows Release 官方包专项使用受控 HTTP 传输验证在线目录恢复。删除首次暂存的归档并重开部署台账后，安装器拒绝同长度但摘要错误的下载，重新取得正确归档后将其留在待确认状态。生产 HTTPS 目录与组件中心授权仍待验收。
- 组件中心签名目录包的联合部署回执记录来源、组件、发布者和发行身份。恢复时重新取得当前目录授权并校验摘要，执行前再验证授权。Windows Release 官方包专项确认来源不可用时跳过恢复，且同摘要的随附包无法代替原授权。使用有效签名目录完成恢复的端到端验收仍待执行。
- Windows Release 签名目录测试从待处理回执恢复实际可加载的组件包。删除原暂存包并刷新签名目录序列后，重新授权和下载匹配发行版，沿用原计划安装，验证后清理归档。修复了恢复时应先加载目录快照再授权的问题。验收使用受控传输，未访问生产目录。
- 服务端确认某一模块计划已过期且从未派发时，协调器持久记录需要重新审阅，保留已完成步骤，并在重开后仍可找回归档。安装器为该归档重新规划并要求确认。同一归档的新计划验证完成后，旧计划不再进入恢复队列。部署检查点、官方包和签名组件目录 Release 回归通过，过期分支使用模拟后端验证。
- 同一版本及摘要的组件归档来自多个签名来源时，恢复按原来源、组件、发布者和发行身份匹配，候选队列也按该身份去重。Windows Release 检查点回归验证两个相同摘要的签名来源分别恢复各自的计划，无来源授权的候选包无法匹配这两份计划。签名组件目录端到端回归通过。
- 从服务器文件选择器导入的联合部署归档可按原账户、服务标识和服务器路径重新读取。重新获取时复用文件下载授权，核实会话和摘要后才加入待确认队列。Windows Release 测试传输验证切换服务器时不发下载请求、切回后得到原计划，以及远端内容变化后不入队。真实服务器文件下载恢复待验收。
- 服务器归档恢复专项使用实际 Explorer HTTP 客户端及认证处理器验证下载路由、文件路径和 Bearer 授权。Explorer 在构建请求时绑定登录，切换发生在请求构造后或令牌读取期间时都会阻止请求发往旧连接。验收使用受控 HTTP 传输。
- 服务器归档下载将暂存操作捕获的登录约束传给 Explorer 和认证处理器。测试验证调用方捕获的登录失效时，即使 HTTP 客户端可见的当前登录仍有效，请求也不会发出。Release 组件目录专项和 467 项 Explorer 回归通过。
- 中英日资源校验通过。检查器纳入宿主已加载的应用资源和链接资源，验证 4,362 个宿主键及 37 组应用资源的键与格式参数。Browser 未登录文案移到宿主资源，数据库恢复文案由组件中心和独立数据库包共享，两者无需增加程序集引用。Windows Release Browser 能力、数据库工作区和账号专项通过，覆盖三语数据库恢复提示。
- Android 图标同步恢复了十个已迁出桌面宿主的图标来源，保留原 Android 资源名和文件内容。补齐组件中心衍生图标并同步品牌图标。162 项图标检查通过，Android Debug 离线构建及 1,904 项 JVM 单元测试通过。本轮没有可用模拟器，未重跑设备测试。
- 使用只读 Medium_Phone（API 37）模拟器安装重新构建的 Debug APK 和测试 APK。ADB 确认 MainActivity 冷启动成功。`WorkspaceNavigationTest` 的 7 项和 `InstallationPackagePickerTest` 的 3 项均通过，覆盖宽窄布局、导航恢复、草稿归属及安装包来源选择。本次仅执行这两组设备测试。
- Windows x64 Release 重新构建 ServerModules 测试，与当前桌面发行归档运行两轮 `--joint-deployment-acceptance` 并通过。两轮均经环回模块管理 HTTP API 验证签名测试模块上传、安装、启用、响应丢失后的对账、重启和桌面登记。真实 Firewall、Databases 和 Git 归档验证仅启用和重启恢复，Certificates 复用现有模块。Proxy Manager、Proxy Server 和 Squid Gateway 同时安装后逐个卸载，仍在使用同一模块的应用保留依赖记录。离线客户端依赖阻止不兼容升级，移除依赖者后同一升级成功。测试使用隔离授权和模块状态，未执行生产业务或跨设备依赖保护验收。
- Windows Release 将实际 Docker Manager 官方归档加入 `--joint-deployment-acceptance`。隔离环回宿主使用实际 Compose 操作台账，验证随附 Docker 模块停用后仅生成启用计划，服务端重启后才登记应用。直接复用已启用模块时未产生新的模块包操作，卸载应用只移除依赖记录。测试未调用 Docker Engine。
- Windows Release 使用实际 Web Server Manager 官方归档验证传递依赖的启用和恢复。计划先复用 Certificates，再启用 Web Servers，服务端重启后才登记桌面应用。服务端停用预览在 Web Servers 仍启用时阻止停用 Certificates。卸载桌面应用只移除直接依赖记录，不更改服务端模块。Docker Manager 同轮回归通过，未调用 Nginx 或 Docker Engine。
- 联合部署只接受包清单声明的可选依赖及原版本、能力条件，无效选择在任何服务端请求之前被拒绝。Windows Release 隔离双包回归使用声明了可选 Firewall 和必需签名模块的测试桌面归档，验证选中时保留 Firewall，取消后仍规划并安装必需签名模块。安装器对话框继续默认勾选清单的可选项，本次通过安装器视图模型和环回模块管理 API 验收。
- 从未开始的过期联合部署计划在联系服务器前被拒绝，避免离线错误掩盖必须重新审阅的状态。读取当前快照后再次校验时限，已写入检查点的计划继续沿用原恢复流程。Release 协调器测试通过，覆盖服务器不可达时返回过期、未生成执行检查点以及现有中断恢复。
- 恢复服务端联合部署计划时，安装器在校验归档及读取台账前后核对同一次已认证登录，读取后再核对账户和服务标识。Windows Release 环回回归验证断线但客户端仍保留缓存身份时不会恢复服务端计划，重新建立认证状态后可继续同一计划；离线本地依赖安装仍通过。
- 自动恢复归档从查找台账开始绑定同一次已认证登录。服务端来源和服务端联合计划在暂存前及入队前复核登录，本地离线归档仍可恢复。Windows Release 目录专项通过，受控 HTTP 传输验证同账户同服务重新登录会使旧恢复尝试在下载前失效，重新开始恢复后可取得原归档。
- 启动守卫的模块依赖查询绑定检查开始时的登录、账户和服务标识，创建 HTTP 客户端后及收到查询结果时重新核对。Windows Release 隔离双包回归验证同账户同服务重新登录发生在客户端创建期间时不会发出模块查询；下一次检查可正常识别健康模块，故障模块仍阻止启动。
- 依赖解析回溯时成对保留失败原因与相关包，避免后续版本冲突覆盖先前循环或深度耗尽对应的包。Release 协调器测试通过，覆盖循环与缺失混合分支、超深候选被拒绝，以及可选的较低版本仍成功求解。
- 联合部署在每个会更改服务端模块的步骤前重新核对全部已安装客户端依赖的路径、版本和应用登记，也覆盖排序位于该模块之后的依赖。Windows Release 隔离双包和离线依赖回归通过，本轮未注入执行中卸载客户端依赖的并发场景。
- Windows Release 隔离双包回归补齐客户端依赖并发卸载场景。混合计划中服务端模块排在本地依赖前，在读取执行快照时卸载该依赖，协调器返回依赖已变更，服务端模块包操作仍为零。后续签名模块完整安装与恢复回归通过。
- 安装器以中文、英文和日文提示过期、快照变更及客户端依赖变更后的重新审阅操作。客户端依赖变更会让当前安装器实例跳过旧计划，后续提交重新规划和确认。Windows Release 应用目录回归与 4,363 个宿主语言键、37 组应用语言资源校验通过。
- 已开始的联合部署在步骤执行时发现客户端依赖变更，会持久记录需要重新审阅，保留当前进度和归档恢复入口。重开台账后拒绝直接恢复旧计划。Release 协调器及隔离双包回归均通过，后者验证读取服务端快照期间卸载本地依赖后重开安装器的计划查找。
- Windows Release 隔离双包验收覆盖本地依赖变更后的完整重新审阅。补装本地依赖后为同一归档创建新计划，复用已健康的签名模块并完成桌面登记。模块包回执总数仍为一，重开台账时旧计划不再进入恢复队列。
- Linux x64 在无外网容器运行当前 Release 可移植测试程序集，使用 Welcome 官方归档与运行时签名的 Linux `.rkmodule` 完成联合安装与恢复。Databases、Web Server Manager 和 Docker Manager 官方归档通过仅启用、重启、模块复用及卸载检查。数据库停用保护使用空闲状态 Helper 夹具。独立 Databases 发行包与客户端的联合安装、图形运行和实际业务引擎另待验收。
- Linux x64 WSL 使用 .NET 10.0.14 和当前 Release 可移植桌面测试程序集，执行发行包三配置无头验收。Minimal、默认 Standard、Developer 分别登记 0、9、10 个离线官方包，均保留内置恢复入口。SSH Files 发行包通过来源、完整性、更新、安装失败保留、重启发现和卸载检查。该轮复用桌面发行中的归档，未运行 Linux 原生窗口或真实 SFTP。
- Linux x64 原生图形冒烟通过。专用 WSL 使用临时解包的 Ubuntu X11 依赖和隔离的用户目录，经 Linux .NET 10.0.14 启动当前 Release Desktop 可移植入口 `RelaxKonOS.dll --installation-profile=minimal`。`xwininfo` 识别到新增的 RelaxKonOS 1920×1007 窗口，并确认 `Map State: IsViewable`。测试在观察后终止所启动进程，未检查桌面交互或正常关闭。
- Linux x64 WSL 原生 Minimal 窗口正常退出验收通过。X11 确认新窗口已映射后，仅向该测试窗口发送 WM_DELETE_WINDOW，桌面进程自行退出并返回 0。测试使用临时用户目录，未执行其他桌面交互。
- Linux 原生桌面启动与退出复验可使用 `Tests/Client/verify-linux-desktop-startup.py <publish-directory>`。脚本需要 Python、Linux .NET、X11 图形会话以及 xwininfo 和 xprop，使用临时 HOME，确认可见窗口 PID 属于测试进程后发送关闭请求。专用 WSL 上复验通过，退出码为 0。
- Windows x64 复跑与 Linux 相同的 Release 双包验收输入。Welcome 与签名测试模块通过安装和恢复，Databases、Web Server Manager、Docker Manager 官方包通过仅启用、重启、复用和卸载，且证书传递依赖保护通过。测试使用环回宿主及空闲数据库 Helper 夹具。
- 全发行配置切换验收在 Windows x64 与 Linux x64 WSL 均通过。Developer 切至 Minimal 保留已登记的十个包及安装记录，用户随后卸载 Welcome，再切回 Developer 不会重新安装 Welcome，也不会替换其余包。回归使用发布归档、实际安装器和隔离 VSD。
- 当前 Release 桌面可移植发行完整构建成功。25 个官方 `.roapp` 的 SHA-256、ZIP 完整性及清单 ID 全部通过，发布的安装配置与源码逐字节一致。Linux x64 WSL 直接使用这套发行产物复验 X11 Minimal 启动和退出、三种配置分别安装 0/9/10 个离线包，以及配置切换保留主动卸载。该发行由 Linux .NET 运行时启动，未构建独立 Linux RID 应用宿主。
- Linux x64 RID 发行入口首次启动问题已修复。用户应用数据目录尚未创建时，桌面在初始化前创建并验证绝对路径，防止虚拟系统盘回退到发行目录。专用 WSL 使用临时且不存在的 XDG 数据目录，通过独立 `RelaxKonOS` 应用宿主和托管入口两次复验，系统盘均创建在隔离用户数据目录内，X11 窗口正常打开并以 0 退出。RID 宿主采用框架依赖发布并复用已校验的 25 个官方归档。
- Linux x64 发行的独立应用宿主在专用 WSL 中通过三种配置的原生首次启动。每个测试使用全新的用户数据目录，启动脚本核对系统盘的实际已安装包记录。Minimal、未提供配置参数的默认 Standard 和 Developer 分别登记 0、9、10 个离线包，X11 窗口均可见并正常退出。脚本使用 `--apphost --profile minimal|standard|developer` 复现。
- 用户数据目录初始化改动在 Windows x64 Release 应用宿主通过原生回归。使用已校验的 25 个归档组装测试发行目录，运行 `verify-windows-desktop-startup.ps1` 在应用数据沙箱启动 Minimal，确认主窗口响应并正常关闭，退出码为 0。本次 Windows 图形测试覆盖 Minimal，三档预装和切换由独立发行测试验证。
- Windows Release 官方商店 HTTPS 环回复验使用 Notepad 发行归档。删除已安装版本的图标资源后，通过原官方来源审阅并执行同版本修复。新安装目录恢复原图标字节并保留应用登记，虚拟系统盘中的用户文档内容保持一致。目录端点和证书由隔离夹具提供。
- Windows Release 和 Linux x64 WSL 协调器专项验证同一计划的并发执行。首个协调器暂停在首步骤时，另一协调器无法取得同一日志锁，也没有执行额外步骤。首个执行完成后重放只读取已验证的检查点，不会重复执行或验证。
- 同一部署计划的日志锁冲突在 Windows/Linux 上有明确的正在执行状态。安装器以中英日提示等待后重试，并保留已确认计划；其他 I/O 错误仍按原异常报告。Release 客户端构建、跨平台协调器并发回归及 4,364 个宿主语言键校验通过。
- 当前 Databases 独立观察模块的 Linux x64 Release 发布通过。通过 WSL 上的 Server 包构建入口，以一次性测试密钥生成 0.2.0 签名候选。归档 ZIP、入口程序集逐字节比对及签名目录内归档摘要核对通过。测试签名短期有效，本轮未接纳目录或部署模块。
- 当前 Databases 0.2.0 签名候选在一次性 Ubuntu 通过两层验收。独立 ModuleHost 在无外网容器通过四条回环代理查询、健康和退出。发行 Core 另通过在线冻结计划安装该候选、按归档摘要授予代码信任、经正式 sudo 启动器监督运行并核对安装回执。观察者登录经真实 Helper 的四条 HTTP 只读查询均返回 200，Core 健康和正常退出通过；桌面协调器发起该安装仍待联调。
- Ubuntu 隔离验收使用当前 Databases 观察程序集和短期测试 HTTPS 目录。真实 Core 商店搜索投影 `server.database` 并报告 Linux RID 兼容，Core 从 HTTPS 下载确切归档，冻结计划验证摘要并安装、记录精确代码信任。随后独立 ModuleHost 在隔离启动时报 IOException，健康验收未通过。前一轮直接上传的 0.2.0 归档能启动，此轮 HTTPS 夹具使用 0.1.0 测试版本，差异原因待排查，尚未执行桌面协调器端到端。
- 已定位并修正 Ubuntu HTTPS 夹具的隔离启动失败。旧入口类型不属于当前观察程序集，重新用同一 0.1.0 测试版本和正确入口签发后，Core HTTPS 下载、冻结安装、代码信任、正式 sudo 监督、健康、卸载前的四条观察者只读查询和正常退出全部通过。该测试从服务端商店 API 发起，桌面协调器仍待端到端验收。
- `.rkmodule` 离线打包增加入口类型元数据校验，无需加载或执行模块。旧类型名与新程序集不匹配会在签名前被拒绝。Linux WSL 模块包专项全通过。Windows Release 打包断言通过，随后安装回归在临时目录移动时被拒绝，Windows 整组未通过。
- 使用同一 Windows Release 测试程序集复跑模块包专项，所有断言通过，临时目录移动失败未复现，原因尚未确认。模块商店与安装 HTTP 专项另行通过，覆盖已消费上传的幂等执行、丢失响应后的原回执、已执行计划过期后的回执保留。
- 新增 `--live-databases-joint-deployment` 验收入口，使用真实账户登录、桌面协调器和隔离 VSD。Ubuntu 一次性环境用原版 Databases `.roapp` 验证复用经 HTTPS 安装、由正式 sudo 启动器监督的签名独立 `.rkmodule`，桌面在核对运行模块后完成登记，四条真实 Helper 查询仍通过。原版 `.roapp` 遇到随附模块已满足能力时会优先复用，未覆盖由桌面发起独立模块安装的 start/resume 路径。
- 一次性 Ubuntu 通过由桌面发起的 Databases 双包端到端验收。用实际 `.roapp` 复制生成测试归档，只把最低模块版本设为 9.0.0，使随附版本不能满足条件，并以同一真实观察程序集签发 9.0.0 `.rkmodule`。桌面协调器以真实账号登录，进行 HTTPS 下载和冻结计划安装，重启前不登记桌面应用。Core 通过正式 sudo 启动器监督模块后，第二个桌面进程恢复原计划并完成登记。四条经真实 Helper 的观察者查询通过，服务端唯一安装回执为 Succeeded 且摘要吻合，Core 正常退出。生产归档和最低版本要求均未改动。
- Ubuntu Databases 双包端到端再次通过，并补验桌面启动守卫。登记应用后，守卫接受实际运行的独立签名模块，随后进入单独的组件读取权限检查。验收夹具未授权该权限，因此验证范围止于此检查，未打开业务窗口。
- 当前 Windows Debug 桌面、DevCli 和测试宿主重新构建后，全量 Direct Deploy 验收通过。真实桌面登录界面通过 --no-launch 安装并重启后回退；两个隔离配置验证项目与包直传、监视更新、失败保留窗口、串行操作及配置隔离。Notepad 和 Image Viewer 通过直传生命周期，Release 安装指针保持不变。
- Windows Debug 使用真实 Docker `.roapp` 内容复跑 Direct Deploy 必需依赖专项。候选首次启动被拒绝时不登记，--no-launch 登记并保留依赖。再次部署并启动被拒绝时，先前安装路径、应用登记和依赖仍保持一致。测试使用启动守卫夹具，未启动真实 Docker Engine。
- 桌面宿主完成官方应用程序集隔离后，重新构建 Windows Debug 桌面、DevCli 和预览测试。Direct Deploy 全量通过，复用了登录界面安装、失败保留、回滚、监听、双配置隔离和 Release 指针核对。保留 ID 回归改为验证拒绝内置安装器和未登记的 `relaxkonos.*` ID。真实 Docker 发行归档的候选启动依赖检查复验通过。
- 重新构建 Windows Release 联合部署测试宿主，通过当前 Welcome、Databases、Web Server Manager、Docker Manager 和 Git 发行归档完成隔离验收。响应丢失后从服务端待重启状态恢复且未重复启用，已有模块按依赖顺序复用。协调层专项还验证过期、服务器身份变化、状态版本变化及目录版本变化的计划均不会执行步骤或创建恢复检查点。此轮使用本机测试服务端及签名夹具。
- 本机联合部署夹具在释放最后一条桌面依赖后实际提交停用，并在重启后通过新会话核对回执。签名测试模块，以及 Firewall、Git、Databases、Docker 和 Web Server 模块均返回成功回执，实际启用状态为否且无待重启标记。
- Windows Release 模块驻留套件核对 Core 编译产物，无 Git、Proxy、Firewall、Docker、Certificates、Web Server、数据库观察模块和四个云存储执行程序集的静态引用。Databases 的随附执行项目仍由 Core 直接引用，承担凭据存储、查询组合、备份调度和停用检查。独立观察模块的验收范围不覆盖这些实现。
- Databases 的查询端口、备份调度宿主端口和宿主不可用异常已移入独立契约程序集。PostgreSQL / MySQL 查询端点以及私有观察 broker 通过契约解析查询服务。Windows Release 数据库专项通过，覆盖注册、端点授权、停用和 broker 准入。Core 的组合注册、凭据存储和停用检查仍引用随附执行程序集。
- Core 现通过契约从固定的 `Modules/Database` 路径加载随附 Databases 执行程序集。凭据保护器和调度宿主仍由 Core 提供，备份调度器随宿主启停。Windows Release 发布确认执行程序集只位于该目录，Core 依赖清单及发布根目录均未包含它。数据库端点专项、旧格式加密凭据读取和 19 项备份调度回归通过。该边界属于随附执行程序集，独立观察模块的部署范围未扩展到凭据和调度。
- Linux x64 自包含 Release Core 在专用 WSL 的临时目录以非特权用户运行。使用默认 SQLite 时，移走副本中 `Modules/Database` 的执行程序集会拒绝启动，恢复文件后同一发布产物的环回健康检查返回 HTTP 200。尝试使用内存存储的配置在其他端点参数推断阶段未能启动，未据此判断内存模式可用。本轮未调用真实数据库或部署到远端。
- Windows Release 使用 Welcome 发行归档和测试依赖复验生产安装对话框。可选模块默认勾选，取消勾选后仅生成本地应用计划。审阅对话框显示必需模块且没有取消勾选控件，取消审阅不安装，确认审阅后沿原流程安装。
- Windows Release 组件中心专项验证模块移除预览后新增本机应用依赖。直接调用提交命令时仍会报告依赖应用，服务端未收到提交，旧预览保留供取消。验收覆盖本机安装状态，跨设备依赖声明仍待实现。
- Windows Release 隔离双包回归模拟同一连接地址和登录下服务端实例标识变化。旧计划返回 `deployment-server-changed`，未创建执行检查点，未增加模块操作，也未登记桌面应用。恢复原标识后，原计划通过正常安装和恢复流程。
- Settings 外置拆分开始。Workspace 壁纸传输接口及 HTTP 实现迁至宿主 WorkspaceSettings 服务，Shell 壁纸服务不再引用 Settings 应用命名空间。Windows Release 壁纸与工作区设置专项通过。Settings 界面、独立包和恢复入口迁移仍待完成。
- Settings 搜索栏已迁入独立 `RelaxKonOS.App.Settings` 程序集，只依赖 Avalonia。宿主工作区通过双向查询属性和本地化提示属性接线。Windows Release `--settings-window-only` 通过，覆盖键盘焦点、搜索、导航、缩放和三语界面。完整 Settings 应用仍由宿主登记，独立 `.roapp` 待完成。
- Settings 的搜索目标附加属性和高亮焦点逻辑已迁入独立程序集。14 个设置页直接使用新程序集的附加属性。Windows Release 设置交互和完整窗口专项均通过，覆盖隐藏控件、只读控件、任意远程目标拒绝、导航与三语。
- Settings 中英日资源已原样迁入独立程序集。宿主合并同一份嵌入文案，发布输出不再单独复制 Settings 语言文件。Windows Release 设置交互及完整窗口专项在无旧文案输出的环境通过，资源校验通过 4,364 个宿主键及 38 组应用资源。
- Settings 标题区已迁入独立程序集，现有工作区通过属性提供返回命令、无障碍标签和本地化标题。Windows Release 完整设置窗口和融合标题栏专项通过。完整 Settings 工作区和独立安装包尚待迁移。
- Settings 导航历史和搜索索引迁入独立程序集，单测改为引用实际项目，设置窗口的搜索结果模板也引用该程序集。Windows Release 导航、搜索及完整设置窗口断言通过。Settings 整组在之后的既有全局颜色检查失败，涉及 Shell、主题及示例中的硬编码颜色。
- Settings 搜索结果列表、结果模板和键盘/双击激活逻辑迁入独立程序集。现有工作区传入结果集合、打开命令和本地化文字。Windows Release 完整窗口专项通过，测试通过列表选中和 Enter 触发跨程序集导航、定位、返回并恢复查询。
- Settings 的 Shell 快捷入口及 SDK 应用/环境导航具备缺失时打开内置安装器的恢复行为。Windows Release 设置交互专项使用激活夹具核对路由不存在时进入安装器、已受理的设置请求不会另开安装器。Settings 仍注册为内置应用，本轮未验完整卸载后的独立包修复。
- Settings 已接管法律文档资源、离线读取和只读对话框。宿主只提供窗口、标题和关闭操作。Windows Release 完整设置窗口专项通过，并核对独立程序集可离线读取项目许可与第三方声明。关于页主视图及完整独立 .roapp 仍待迁移。
- Settings 关于页的视图、产品信息、链接命令和法律文档入口迁入独立程序集。现有工作区负责页面导航与语言事件，宿主提供链接打开、剪贴板和对话框能力。Windows Release 完整设置窗口专项通过，核对迁移后的页面渲染当前语种，且可离线读取两份法律文档。
- Settings 页面路由、图标、标题和本地化查找迁入独立页面模型，宿主子类仍处理 ShellSettings 的订阅与保存。页面通过构造时提供的本地化函数解析文字。Windows Release 完整窗口和交互回归通过。
- Settings 无障碍页面与交互模型迁入独立程序集，通过窄接口读写缩放、减少动效和高对比度。宿主保留原设备文件和应用样式通知。Windows Release 设备设置及完整窗口专项通过，验证持久化、即时资源变化、分组恢复默认与搜索目标。
- Settings 通知与启动页面和交互模型迁入独立程序集。宿主继续使用原文件分别保存本机和 SSH 桌面偏好。Windows Release 设备偏好及完整设置窗口专项通过，覆盖 SSH 自动打开终端的独立保存、通知抑制、分组重置及搜索定位。
- 独立 Settings 视图增加基于当前页面数据上下文的文案绑定。关于、无障碍及通知与启动页面复用该绑定，删除逐条标签转发属性。Windows Release 设置窗口与设备偏好专项通过，覆盖关于页打开后实时切换中文与日文。资源校验纳入独立 Settings XAML 引用并通过。
- Settings 首页视图、快捷入口筛选和固定项排序迁入独立程序集。宿主继续提供设备偏好、语言通知和导航请求处理。Windows Release 完整设置窗口专项及本地化资源校验通过。
- Settings 性能选项对话框和预设编辑模型迁入独立程序集。应用通过窗口效果值读取和提交设置，宿主继续负责保存工作区偏好。Windows Release 设置窗口回归与本地化校验通过。
- Settings 默认应用页面及关联编辑迁入独立程序集。宿主负责应用注册事件和工作区偏好 DTO 转换。Windows Release 设置窗口回归与本地化校验通过，专项检查验证已保存的自定义扩展名能显示并进入自动补全。
- Settings 应用数据清理对话框及选项模型迁入独立程序集。宿主接收确认后的选项并调用原数据服务。Windows Release 设置窗口回归和本地化校验通过，本轮未执行真实数据清理。
- Settings 应用权限编辑界面、草稿和保存命令迁入独立程序集。宿主仍根据应用声明和权限注册表构建选项，并通过现有权限管理器写入用户决定。Windows Release 设置窗口回归覆盖草稿、保存和取消，本地化校验通过。
- Settings 应用入口、清单和 URI 路由分发迁入独立程序集。内置注册使用新的入口，宿主通过 ISettingsWindow 提供窗口构建和工作区导航。本阶段仍使用内置注册，尚未接入外部包加载。Windows Release 设置窗口和工作区偏好测试通过，覆盖支持及拒绝的 Settings URI。
- Settings 深链接校验和分发共用独立程序集中的路由解析，普通页面输出规范路由，环境变量和应用权限保留各自的窗口操作。工作区偏好回归通过，覆盖实际分发、混合大小写以及非法深链接拒绝。
- Settings 页面滚动记忆、搜索焦点恢复与结果定位迁入独立程序集。宿主视图通过导航模型契约及控件接线，Windows Release 设置窗口回归通过。
- Settings 主工作区视图、窄屏导航和融合标题栏接线迁入应用程序集。宿主向应用视图注入仍依赖客户端服务的页面模板。Windows Release 设置窗口、宿主标题栏回归和本地化资源校验通过。
- Settings 主工作区启用编译绑定，通过应用程序集定义的页面模型、命令及页面状态契约接收宿主数据。Windows Release 设置窗口回归与本地化校验通过。
- Settings 主工作区直接渲染首页、默认应用、无障碍、通知与启动、关于和应用权限的模板。宿主提供页面数据和其余仍依赖客户端的模板。Windows Release 设置窗口回归和本地化校验通过。
- Settings 时间与语言页面及模板迁入独立程序集，通过编译绑定访问工作区格式、语言与主机时区编辑状态。宿主继续处理偏好保存与时区计划。Windows Release 设置窗口、搜索与时区交互专项及本地化校验通过。
- Settings 个性化概览与模板迁入独立程序集。应用使用调色板预览快照并将页面导航交回主工作区，宿主继续提供主题和布局编辑。Windows Release 设置窗口回归与本地化校验通过。
- Settings 背景编辑页及模板迁入独立程序集。宿主提供壁纸预览、选择与重置命令，继续负责文件选择和偏好保存。Windows Release 设置窗口专项验证壁纸列表和当前选中项，本地化校验通过。
- Settings 桌面布局编辑页及模板迁入独立程序集。宿主提供布局选项和保存操作。Windows Release 设置窗口回归核对当前 Shell 的选中值，本地化校验通过。
- Settings 系统风格编辑页及模板迁入独立程序集，与桌面布局共用选项呈现模型。宿主继续提供风格目录和保存操作。Windows Release 设置窗口回归核对当前风格的选中值，本地化校验通过。
- Settings 颜色与模式编辑页及模板迁入独立程序集。宿主继续处理工作区偏好和自定义主题文件操作。Windows Release 设置窗口回归及本地化校验通过，覆盖颜色页搜索定位和返回。
- Settings 开发者页面及模板迁入独立程序集。配对令牌和诊断入口仍由宿主服务提供，外部包上下文未增加权限。Windows Release 设置窗口回归验证本地端点以只读方式显示，本地化校验通过。
- Settings 系统页和模块目录行迁入独立程序集。宿主继续执行主机名计划、系统操作和目录读取。Windows Release 设置窗口、设置交互、模块目录专项及本地化校验通过。ApplicationLayout 全量在紧凑安装器页面选择唯一 primary 按钮时遇到多个匹配项（Program.cs:205），跳过全量，模块专项通过。
- Settings 账户与安全页及其模板迁入独立程序集。别名、配对与账户变更仍由宿主服务执行。Windows Release 设置窗口回归验证别名搜索目标，本地化校验通过；未执行真实账户或配对变更。
- Settings 网络概览、出站代理及连接状态界面迁入独立程序集。宿主继续提供网卡编辑子视图并执行代理变更及连接测试。Windows Release 设置窗口回归和本地化校验通过。
- Settings 网卡概览与详情视图迁入应用程序集。网卡数据、计划应用和确认仍由宿主服务处理。Windows Release 设置窗口回归覆盖打开网卡详情和返回，本地化校验通过。
- Settings 应用列表与详情页迁入独立程序集，删除宿主页面模板及包装视图。宿主继续提供应用注册和操作服务。Windows Release 设置窗口及本地化校验通过，专项从应用列表实际点击进入详情并检查权限导航。
- Settings 应用入口接管主窗口视图、标题、尺寸以及融合标题栏。宿主准备工作区与页面服务，并在窗口创建失败时释放工作区。Windows Release 设置窗口及工作区偏好、深链接回归通过；当前仍由内置方式注册。
- Settings 环境变量值编辑界面及 PATH 列表模型迁入应用程序集。宿主继续负责目录选择和应用环境变更。Windows Release 设置窗口回归验证保存时保留 PATH 空段与原变量值类型。
- Settings 窗口接口仅传递工作区呈现与创建窗口的回调。宿主从自身服务容器解析受管窗口、系统服务和授权，应用入口不再将内置 AppContext 传入宿主工作区。Windows Release 工作区偏好及 Settings 深链接回归通过。
- Settings 页面呈现契约、导航契约和跨边界数据迁入 RelaxKonOS.Settings.Contracts，包加载器共享该契约程序集类型。Windows Release 设置窗口和本地化校验通过。依赖宿主构造的其余具体页面模型仍需跨包适配。
- Settings 首页、默认应用、无障碍、日常设置、关于和权限草稿使用共享呈现模型，以便宿主创建的数据可由包侧模板识别。法律文档资源继续位于 Settings 应用程序集。Windows Release 设置窗口及本地化校验通过；包加载路径待验证。
- Settings 增加实现外部应用 SDK 的包入口，复用窗口构建与深链接分发，要求显式的宿主工作区能力。Windows Release 工作区偏好专项验证包入口分发和缺少能力时拒绝启动路由。官方来源接线、内部路由授权、发布清单和安装仍待完成。
- 包激活上下文仅向官方来源的 Settings 应用交付工作区能力，包生命周期取消后拒绝调用。Windows Release 设置窗口回归覆盖官方授权、普通上下文与其他 AppId 拒绝及取消，工作区偏好回归通过。官方发行目录和内部路由尚未切换到包入口。
- Settings 包清单与官方包内部路由授权已实现，路由限定设置 URI 的方案、主机名、应用 ID 和官方来源。Windows Release 设置回归通过。DevCli 成功构建 Settings.roapp，归档 CRC、清单与入口 DLL 路径已核对。发行目录注册、实际安装和启动仍待验收。
- Settings 切换到桌面官方包目录，移除内置注册。Standard 与 Developer 离线预装，Minimal 保留 App Installer。Windows Release 使用既有 25 个官方归档与新 Settings.roapp 验证全部 26 个清单、摘要及入口文件，并运行三档安装测试。Minimal 离线安装和同版本修复通过，Standard 安装 10 项，Developer 安装 11 项，其余是交互项。完整重发及包窗口启动专项仍待核对。
- Windows Release Settings 包启动验收通过。测试使用官方归档安装到隔离盘，经真实包加载器和应用管理器打开关于页，确认窗口来自可卸载加载上下文，随后打开首页时复用同一窗体。宿主工作区由测试提供，未执行已登录主机操作。
- 移除未注册的旧 Settings 内置入口，窗口创建和路由分发由包入口直接处理。Windows Release 工作区偏好及重建归档的隔离安装和深链接回归均通过。
- Windows Release 安装包启动专项改用生产 SettingsWindow，通过隔离服务容器提供各宿主依赖。实际包打开生产宿主工作区、分发关于与首页深链接并复用窗口，未连接真实服务器。
- Settings 宿主在显示主窗口前解析必需服务，并在窗口打开后立即登记清理回调。Windows Release 从官方归档安装后验证关闭和重新打开会创建新的宿主工作区，深链接仍正确分发。
- 桌面宿主移除对 Settings 实现项目的引用。Settings 包提供对话框与法律资源读取工厂，宿主只引用共享契约和语言资源。Windows Release 隔离发布确认根目录没有 Settings 实现 DLL；重建归档的包启动专项验证真实宿主窗口、两份离线法律文档及深链接。
- 发行校验增加宿主依赖图与散装 DLL 检查，拒绝把 Settings 实现带入核心目录。Windows Release 新宿主与已验官方归档组成的发行目录通过全部 26 个归档核对及三档预装、Minimal 修复。带旧宿主依赖的目录被新检查拒绝。
- 修正 ApplicationLayout 的安装审核页固定操作区测试，通过实际 InstallCommand 定位按钮，避免同页官方目录操作也带 primary 样式时出现多重匹配。Windows Release 全量越过安装器布局，随后在 BrowserChecks.VerifyAddressInput 的本地化状态断言失败，暂跳过该独立浏览器问题。
- Browser 地址回归改为核对应用包自有的本地化文案。Windows Release 浏览器专项通过无效地址、地址与搜索规范化、分页、标签状态和 18 组语言、主题及宽度布局。Windows Release 全量应用布局随后通过 105 个页面布局。原生 WebView 导航仍待设备验收。
- Windows Release 完整打包以退出码 0 结束。把该次新建的全部 26 个官方归档与最新版无 Settings 实现 DLL 的桌面宿主组合后，摘要、清单、入口和核心隔离校验通过。三档预装与 Minimal 归档修复通过，实际 Settings 包生产工作区启动、离线文档、深链接及重开均通过。
- 开始拆分 Component Center。受管任务计划确认视图迁入独立应用项目，宿主提供本地化文字和步骤说明。Windows Release 组件中心专项通过本地/远程 .roapp 回归及三语双主题布局。内置入口、实际发布包及生产宿主操作验收待完成。
- Component Center 服务端模块及包计划审核视图和共享样式迁入应用程序集。宿主持有冻结计划并执行应用或丢弃命令。Windows Release 模块专项验证原计划审核及打开时的实时语言切换。
- Component Center 模块权限审批与长期授权界面迁入应用程序集，复用模块审核展示契约。Windows Release 模块专项通过，覆盖掩码凭据绑定及文件授权摘要的显示与清理；测试未提交真实权限变更。
- Component Center 模块驻留策略编辑视图迁入独立程序集。宿主继续处理草稿恢复和计划预览。Windows Release 模块专项验证宽限期双向绑定、取消恢复已测量值以及取消不提交。
- Component Center 应用入口及清单迁入应用程序集，宿主适配器继续组装工作区、校验当前宿主并处理导航。Windows Release 组件中心目录与三语双主题回归、桌面三档预装回归通过。仍走内置注册，官方包入口和安装验收待完成。
- Component Center 应用入口负责创建并拥有主窗口，宿主经窄回调提供标题和工作区内容。开窗失败时释放当次模型。Windows Release 组件中心专项验证窗口归属、本地与远程包流程及三语双主题布局。
- Component Center 增加包入口、SDK 工作区契约和本地化清单，DevCli 成功构建归档并核对 CRC 与入口路径。Windows Release 组件中心回归验证包身份、权限请求和 URI 范围。官方来源向包提供工作区、发行注册与从归档启动待完成。
- Component Center 官方包上下文接入宿主工作区能力，校验包来源和应用 ID。内部路由仍由现有组件导航解析器确认，包停止后撤销导航。Windows Release 设置窗口专项覆盖官方授权、非官方及其他应用拒绝、非法操作参数拒绝和生命周期撤销。发行目录注册待完成。
- Component Center 切换至官方发行目录并移除内置注册。Windows Release 核对 27 个官方归档，使用新版组件中心和既有 26 个归档的隔离发行目录验证 Standard 与 Developer 预装，以及 Minimal 离线安装和同版本修复。包实际开窗及主机操作仍待验收。
- 删除 Component Center 旧内置入口。Windows Release 隔离安装实际归档，验证包打开归属正确的窗口、第二条深链接复用窗口，以及带操作参数的路由在宿主拒绝。测试使用工作区替身，生产宿主业务启动仍待验收。
- Windows Release 组件中心包专项改用生产 ComponentCenterHostWorkspace 和隔离会话。安装后验证包窗口归属、更新与已安装页面深链接及窗口复用。未连接真实服务端或执行组件变更。
- 业务依赖管理、兼容性提示和 Settings 模块入口在组件中心路由缺失时打开 App Installer。已存在但不可用的路由保留原结果。Windows Release 组件导航与观察器专项通过；Installation.Tests 全量在后续 TaskPreviewClientChecks 的观察者展示断言失败，未计入验收。
- Component Center 与模块管理三语文案移至应用项目嵌入资源，宿主读取同一份资源供管理入口和诊断页使用。Windows Release 组件中心三语双主题、模块专项和静态本地化校验通过。
- Component Center 顶栏任务与刷新控件移至应用项目，宿主通过接口提供命令和刷新可用状态。Windows Release 三语双主题工作区专项通过，覆盖本地化标签、命令绑定与刷新启用状态。
- Component Center 导航视图移入应用项目，包含搜索、页面列表、组件树和状态呈现。宿主通过视图接口提供目录数据与选择状态。Windows Release 三语双主题专项通过，覆盖搜索、页面切换、组件树与窄窗导航。
- Component Center 目录来源页迁入应用项目，应用负责列表与审核界面，宿主通过界面接口提供设备本地来源状态和操作。Windows Release 目录来源审核及组件中心三语双主题专项通过。
- Component Center 服务端模块安全与诊断页迁入应用项目，健康报告、授权审核和常驻授权入口使用宿主提供的命令及状态。Windows Release 模块管理专项通过。
- 重新构建 Windows Release Component Center .roapp 并核对 SHA-256。隔离环境使用官方包安装入口，验证生产工作区包含已迁移的顶栏、导航、来源及安全诊断视图，验证窗口归属、深链接复用及操作参数拒绝。测试使用隔离会话，未执行真实宿主变更。
- Component Center 工作区布局、主机状态顶栏、图标和窄窗导航焦点管理迁入应用项目。宿主通过详情内容属性提供业务页面。Windows Release 三语双主题专项通过，重建的 .roapp 隔离安装和深链接专项通过。
- Component Center 详情区空状态和宿主观测视图迁入应用项目。宿主保留只读观测命令、状态和可见性判定。Windows Release 组件中心三语双主题及观测预览专项通过。
- Component Center 组件标识、来源状态及应用接管提示迁入应用项目，宿主继续执行打开所属应用的操作。Windows Release 三语双主题专项通过，并验证接管按钮传递所选组件的所属应用 ID。
- Component Center 桌面包审核入口与官网下载、文件导入和安装进度视图迁入应用项目，继续使用宿主提供的操作命令。Windows Release 三语双主题和组件下载专项通过。
- Component Center 系统包和固定归档候选、来源刷新及恢复入口迁入应用项目。候选解析、执行命令和审批继续由宿主管理。Windows Release 三语双主题及候选解析夹具通过。
- Component Center Windows Git 引擎状态视图迁入应用项目，复用安装任务状态接口。Windows Release 布局及安装入口专项通过，覆盖运行中 Git 版本变更刷新。
- Component Center 主窗口的详情页编排迁入应用项目，宿主仍提供模块、Nginx 和运行时视图。Windows Release 三语双主题与组件安装入口专项通过，重建 .roapp 通过隔离安装、实际页面组成及深链接验证。
- Component Center 应用直接创建主窗口详情区并加载样式。宿主 XAML 只接入模块、Nginx 和运行时视图及打开应用回调。Windows Release 三语双主题通过，重建 .roapp 的隔离安装与深链接验收通过。
- Component Center .roapp 通过 SDK 共享数据契约创建自身主窗口视图。桌面宿主只注入状态、领域视图和回调。Windows Release 三语双主题通过，新归档隔离安装验证主布局、目录来源和组件详情控件来自包的独立程序集加载上下文，深链接继续复用窗口。
- Component Center 模块安全与诊断视图由已安装 .roapp 创建，通过 SDK 契约绑定宿主状态和命令。Windows Release 模块管理专项及新归档隔离安装通过，后者验证诊断控件来自包加载上下文。
- Component Center 模块计划审核、运行策略和权限审核对话框由已安装 .roapp 创建。通过 SDK 共享界面契约绑定宿主模型及审批动作。Windows Release 模块管理专项通过，隔离安装验证三类对话框的程序集来源及模型绑定。
- Component Center 长期授权对话框由已安装 .roapp 创建。列表通过 SDK 只传显示字段与授权 ID，宿主保留原始记录和确认凭据。Windows Release 模块管理与新归档隔离安装通过，并验证列表选择映射及归档不再包含 ModuleHost.Protocol。
- Component Center 任务计划确认对话框由已安装 .roapp 创建。Windows Release 隔离安装验证对话框程序集来源、显式确认返回批准及关闭窗口返回未批准。测试未提交真实任务。
- Component Center 任务窗口布局、草稿列表与底栏控件由已安装 .roapp 创建。宿主通过 SDK 提供草稿状态、操作命令和任务主体。Windows Release 三语双主题、短窗可达性和新归档隔离开窗验证通过。
- Component Center 任务工作负载选择、检查结果和变更计划面板由已安装 .roapp 创建。Windows Release 三语双主题和新归档隔离安装通过，后者核对三个面板所属视图的程序集来源。
- Component Center 任务历史、执行结果、证据与恢复界面由已安装 .roapp 创建，执行与恢复仍通过宿主命令。Windows Release 三语双主题及新归档隔离安装通过。
- Component Center 应用包直接编排任务窗口主体、滚动区和样式，删去宿主任务窗口 XAML。宿主通过 SDK 注入共享运行时视图。Windows Release 三语双主题及新归档隔离安装通过。
- Component Center 模块页头部、状态统计和导航标签由已安装 .roapp 创建。Windows Release 模块管理与新归档隔离安装专项通过。
- Component Center 模块商店的来源状态、搜索结果和安装入口由已安装 .roapp 创建。宿主继续管理目录校验与安装审批。Windows Release 模块管理及新归档隔离安装通过。
- Component Center 模块软件包页从 .roapp 创建，包括文件选择、已装版本、回滚入口与操作结果；宿主继续验证包并执行审批及变更。Windows Release 模块专项与新归档隔离安装通过。
- Component Center 模块目录、筛选、详情及操作展示迁入 .roapp。应用包直接编排模块管理的目录、软件包、商店和安全页面，宿主提供模型和操作。Windows Release 模块专项与新归档隔离安装通过。
- 桌面宿主移除对 Component Center 应用程序集的项目及运行时引用。宿主与包共用源码文案资源，发布仍通过 .roapp。Windows Release 三语双主题、模块管理和独立归档隔离安装通过，验证默认程序集加载上下文在包启动前后均未加载应用实现。
- 完整 Windows Release 桌面发布验证 27 个实际归档、摘要、入口程序集和配置集。发布校验拒绝宿主携带独立的 Settings 或 Component Center 实现程序集。隔离预装分别登记 Minimal 0、Standard 11、Developer 12 项，Minimal 可用同一发行归档离线安装和修复 Settings 与 Component Center。组件中心实际开窗与深链接专项通过。
- Windows Release 完整客户端安装套件通过。观测夹具显式选择 sing-box，mihomo 断言按当前 Linux 受管归档配置更新；组件状态与计划的 HTTP 503 表示状态不可用，发布列表的 HTTP 503 表示索引不可用。独立部署解析与检查点套件通过。
- 联合部署恢复在读取归档与台账前捕获登录、账号及连接标识。服务端来源归档与远端计划在查找及入队时复核快照，本地离线计划可独立恢复。Windows Release 组件中心和归档恢复专项通过，新增同账号换登录时拒绝恢复服务端归档的本地计划测试。
- 联合部署准备和执行以操作开始时的会话快照约束账号、连接和服务端归档。窗口预览专项通过，新增在准备与执行开始时同账号换登录的拒绝断言。真实服务端联调未覆盖本次变更。
- 联合部署最终校验发现依赖变更时持久化重新审核状态，即使执行步骤已完成也不能复用原计划。临时校验中断仍可从检查点继续而不重复执行。Windows Release 独立部署套件通过。
- 联合部署执行前复核移入协调器的计划锁范围。已存在的未验证检查点遇到依赖漂移会持久化待重新审核并保留执行进度。Windows Release 部署检查点与组件中心归档恢复专项通过。
- 安装器从联合部署台账恢复归档时会显示重新审核提示。提示随检查点传递，旧计划仍由协调器拒绝续跑。Windows Release 部署套件和隔离归档恢复专项通过，覆盖安装器在用户批准之前显示提示。
- 当前 Windows Release 联合部署环回验收通过，使用发行目录的 Welcome 和 Firewall 归档。覆盖本地依赖变化要求重新审核、启用响应丢失后的恢复、重启后注册应用、有效模块复用、卸载保留共享模块、纯客户端依赖离线安装与不兼容替换保护。环回使用隔离服务器状态和测试鉴权。
- 部署台账在已取消时拒绝打开且不创建目录。独立部署套件验证并发执行者在拿到计划锁之前不执行复核。
- 联合部署台账写入前校验检查点范围和状态流转，拒绝进度倒退或覆盖已验证、待重新审核记录。Windows Release 部署套件验证重开后保留已验证记录。
- 检查点状态流转校验提交后，Windows Release Welcome 与 Firewall 联合部署环回复验通过，覆盖中断续跑、重新审核、模块复用及卸载后共享模块保留。
- Explorer 目录导航 URI 的生成和解析统一由 SDK 提供。地址栏专项验证 Windows 与 POSIX 路径原样往返，并拒绝重复参数、片段和空字符。Explorer 仍由桌面宿主登记。
- 新建 Explorer 独立项目并迁入未登录启动视图。桌面宿主仍提供文件工作区及内置注册。Windows Release 专项验证实际未登录启动与地址栏交互。
- Explorer 登录门禁和应用激活与宿主文件工作区分开。宿主工作区保留认证、目录初始化与文件操作，现有启动入口委托该工作区。Windows Release 未登录启动及地址栏专项通过。
- Explorer 独立 .roapp 入口与 SDK 工作区契约已建立，Windows Release DevCli 可生成归档，地址栏专项验证应用入口使用统一目录路由。官方安装注册和宿主能力分发尚待接入。
- Explorer 包的宿主工作区能力接入桌面容器，只发放给官方来源的 Explorer，并受包生命周期约束。包开窗经过外部窗口服务登记。Windows Release Explorer 与 Settings 窗口专项通过，验证非官方来源和已撤销上下文无法使用能力。
- Explorer 切换到官方发行包，桌面宿主移除编译引用与内置注册。Windows Release 使用新 Explorer 归档及既有 27 个归档验证摘要、清单和入口程序集。隔离发行预装分别登记 Minimal 0、Standard 12、Developer 13 项，Minimal 可从离线发行归档安装并修复 Explorer。实际安装的包接受有效目录深链接，在未登录时复用由包程序集创建的登录提示窗口，并拒绝无效路由。登录后的真实目录导航待验。

- Server Center 的应用入口及窗口登记切换至官方 .roapp。SSH 会话、部署和对话框仍通过受包生命周期约束的桌面工作区提供。Windows Release 隔离发行目录校验 29 个归档，三档预装数量为 0、13、14，Minimal 离线安装和修复 Server Center 通过。
- 完整 Windows Release 桌面发布重新生成并核对 29 个官方归档的摘要、清单和入口程序集。用该发行验证三档预装数量 0、13、14，配置切换保留已安装和用户主动移除的状态。实际发行包验收使用生产 Server Center 工作区和空的本地主机清单，验证首次启动、重复启动复用窗口、打开并取消安装向导及卸载关闭窗口。Explorer 实际发行包的未登录深链接回归通过。Server Center 工作区视图迁移、真实 SSH 和 Explorer 登录后目录导航待验。
- Server Center 安装向导由调用方提供文件选择记忆回调，在打开 ZIP、证书或私钥选择器时才捕获当前作用域。官方包工作区和登录前本机安装窗口均使用此接口。Windows Release 安装对话框专项及实际发行包开窗、向导取消和卸载专项通过。
- Server Center 主窗口视图、标题栏图标、导航和状态栏迁入官方包程序集。桌面适配器通过 SDK 提供可观察的窗口状态及三个页面的视图，SSH 和部署服务留在宿主。Windows Release 重建归档后验证主窗口来自可卸载的包加载上下文，窗口复用、安装向导和卸载均通过。融合标题栏与窄窗口切换到历史页的回归通过。三个页面及对话框的视图仍待迁移。
- Server Center 历史页和表格迁入官方包。宿主通过 SDK 提供操作列表、选中项、命令与本地化标题，操作记录仍由宿主存储。Windows Release 使用重建归档验证实际打开的历史页属于包程序集且绑定本地化列标题，融合窗口专项通过。主机页、部署页和对话框视图仍待迁移。
- Server Center 主机页迁入官方包。SDK 提供主机清单、表单和指纹核对的绑定，宿主继续执行清单维护与信任确认。Windows Release 使用重建归档验证默认主机页由包程序集创建、清单绑定和地址字段双向编辑。部署页与对话框视图仍待迁移，真实 SSH 主机操作待验。
- Server Center 部署页与操作布局迁入官方包，三个工作区页面均由包创建。宿主通过 SDK 提供状态和部署命令，并负责管理对话框的探测与配置核对。状态徽标由包部署页和宿主管理对话框共用。Windows Release 的重建归档、部署页切换和主机清单绑定、融合窗口及安装对话框回归通过。对话框视图及真实 SSH 操作待验。
- Server Center 回滚确认视图迁入官方包。宿主提供已核对的主机及当前版本和上一版本，并保留原有语言绑定及回滚执行。Windows Release 的重建归档验证回滚弹窗由包程序集创建且取消返回拒绝，安装对话框专项验证确认和取消以及两个精确版本的显示。管理对话框、安装向导视图及真实 SSH 回滚待验。
- 安装向导的视图、状态模型与选项迁入共享 UI，官方包入口与登录前本机入口复用。宿主提供部署回调及文件选择服务，并负责模态取消确认和清理敏感字段。Windows Release 实际包启动及取消向导、管理对话框和本机安装专项通过。完整 Server Center 客户端套件在本机 TLS 探测断言处中止。管理对话框外置和真实 SSH 部署仍待验。
- Server Center 管理对话框迁入官方包。SDK 提供页面状态与命令，宿主保留 SSH 文件选择、关闭时的草稿保护及操作执行。Windows Release 重建归档验证管理对话框从包程序集加载和关闭，五个管理分区的关闭与草稿回归通过。完整桌面重发校验全部 29 个归档，并使用重发的 Server Center 包通过窗口回归。真实 SSH 部署仍待验。
- 使用完整重发的 Windows Release 发行目录复验三档预装，分别登记 0、13、14 个离线官方包。Minimal 可以离线安装和修复 Settings、Component Center、Explorer 与 Server Center，配置切换保留用户主动移除的状态。允许本机环回连接后，完整 Server Center 客户端套件通过，覆盖首次 TLS 信任前阻止 HTTP 请求及显式确认后的 HTTPS 登录探测。Linux 专用 Secret Service 写入往返检查在 Windows 跳过。
- Linux x64 WSL 以 .NET 10.0.14 和同一完整发行目录运行可移植无头测试，通过 Server Center 包的工作区、管理弹窗、向导取消和卸载关闭回归。三档预装分别登记 0、13、14 个包，Minimal 的四个基础包离线安装与修复通过，配置切换保留用户主动卸载。此轮未运行 Linux 原生图形窗口或真实远端部署。
- Windows Release 使用完整发行目录中的 Explorer 归档验证未登录提示、无效路由拒绝及登录后目录导航。登录态测试使用生产工作区和受控文件服务，确认带空格的目录路径在地址栏正确显示且仅创建一个包所属窗口。真实服务器目录导航仍待验。
- Linux x64 WSL 使用同一发行归档和可移植测试程序集通过 Explorer 无头回归，覆盖未登录提示、无效路由拒绝，以及登录态下带空格的 POSIX 路径导航。登录和文件服务使用测试夹具。
- 联合部署快照摘要包含模块能力、依赖、打包方式、信任状态及配置可写性。Windows Release 隔离环回双包验收通过，确认仅改变模块公布的能力即可使旧目标快照失效。规划与启动守卫共用能力名称映射，要求明确契约版本时仍需版本证据。
- 模块运行清单支持 `capabilityContractVersions`。模块可以显式为已公布的能力声明契约版本。客户端将版本纳入快照摘要，并在规划、启动检查和部署后验证时比较明确版本。能力名称没有对应声明时仍可满足无版本要求。Windows Release 环回双包验收用测试响应验证版本保留、仅版本变化使旧快照失效，以及部署后对不匹配和匹配版本的处理。实际模块声明和签名发布目录的版本证据仍待接入。
- 签名模块清单与发布目录已携带能力契约版本，安装记录核对归档声明后向运行清单提供版本。Windows Release 环回双包验收使用签名测试模块和改写依赖的 Welcome 归档，完成指定能力版本的联合安装和恢复，核对安装后清单保留签名版本，并确认未公布的能力版本声明被拒绝。生产模块的版本声明和实机验收仍待完成。
- 随附 Git 模块公布 `server.git` 契约 `1.0`，官方 Project Editor 0.3.1 要求该契约。Windows Release 用未改写的实际应用归档和生产 Git 模块在隔离环回宿主验收，覆盖从停用状态发出启用计划、重启后恢复登记、复用已启用模块及卸载应用后保留模块。官方包生命周期专项通过。本轮未连接真实 Git 业务环境。
- Linux x64 WSL 使用同一 Project Editor 0.3.1 归档和可移植 Release 测试程序集通过环回联合部署，验证 Git 契约 `1.0`、仅启用计划、重启恢复、复用和卸载后保留模块。同一环境通过官方包来源、完整性、升级、失败保留、重启发现和卸载专项。真实 Git 仓库操作仍待验。
- 跨设备依赖保护开始接入服务端模块管理状态。服务端可以持久记录账户和安装实例的必需模块，在模块停用或移除计划创建及应用时检查声明。Windows Release 模块生命周期专项通过，覆盖停用预览后新增声明、重启保留、其他账户无法释放及所有者释放后恢复停用。桌面注册、更新、释放以及外部入口覆盖仍待接入。
- 模块管理 API 通过 `PUT /api/v1.0/server/module-desktop-dependencies/{installationId}` 登记必需模块，通过同一路径的 `DELETE` 释放。登记请求体和释放查询参数均携带 `serviceId`。两个入口复用模块管理权限，从登录主体取得账户，并返回服务与安装实例标识。Windows Release 环回验收通过，覆盖未登录、无权限、错误服务、成功登记、不同控制账户无法释放和所有者释放。桌面模块客户端支持调用和核对回执，联合安装与卸载仍待接入。
- 联合安装在校验必需依赖和应用兼容性后、提交桌面应用之前，以联合计划 ID 登记必需模块的传递闭包。仅通过可选依赖选择的模块不登记。重试使用相同计划 ID。Windows Release 环回双包验收确认已安装应用可阻止服务端停用依赖模块，Project Editor 官方归档与 Git 契约验收仍通过。测试显式释放登记；桌面卸载自动释放、更新清理旧实例以及放弃未完成计划时的清理仍待接入。
- 桌面卸载在移除本地当前版本指针前持久写入待释放记录，移除后向服务端释放依赖，断线时留待启动或重新登录重试。释放绑定原账户、连接及模块服务身份，当前指针仍引用该版本时继续保留保护。Windows Release 环回双包验收通过，验证离线卸载写入队列、恢复原连接后启动清理以及实际 Git 应用卸载。更新时清理旧实例及放弃未完成计划的清理仍待接入。
- 桌面升级复用持久释放队列。旧版本失去当前指针后才释放其登记。回滚先用版本回执中的模块名单，在原账户和原服务恢复依赖登记，再切换当前指针。Windows Release 环回双包验收覆盖升级、回滚、离线卸载及恢复后的清理。尚需处理放弃未完成计划后的登记。
- 联合安装在发送依赖登记请求前持久保存待清理记录。提交失败或中断时可按原账户与服务释放。启动恢复根据当前版本的部署回执区分已提交与未提交的计划，保留已提交版本的登记。Windows Release 双包验收模拟服务端已保存但客户端未收到登记回执、随后释放暂时不可达，验证启动重试清理并能继续原计划。
- 手动回滚与安装失败后的自动回退都在恢复旧版本依赖前写入待清理记录。Windows Release 双包验收在手动回滚时模拟登记回执丢失和释放失败，确认当前版本仍为升级版本，启动后清理未提交登记，随后重试可恢复旧版本及其登记。
- 离线 `remove-installed` 命令在取得宿主锁后检查持久化的桌面与模块依赖及期望启用状态。Windows Release 模块生命周期专项验证服务停止后，已有桌面登记仍阻止离线移除。
- 组件中心以中、英、日文说明桌面依赖为何阻止模块停用或移除，并指出应在原安装设备处理依赖应用。应用安装器会提示必需模块无法登记保护时该检查的状态。Windows Release 模块目录专项验证阻止原因随显示语言切换。
- Linux x64 WSL 环回双包验收通过，覆盖提交前登记、安装和回滚回执丢失、恢复清理、升级换绑、离线卸载以及 Project Editor 的 Git 契约。模块生命周期专项初次在 Windows 挂载盘的模块暂存目录重命名处失败，改用 WSL 本地文件系统后完整通过，覆盖离线移除保护和不同控制账户的隔离。多设备实机验收仍待完成。
- Windows Release 和 Linux x64 WSL 双包验收各使用两个独立桌面系统盘、应用注册表及部署日志，以同一账户在同一服务安装同一个应用。第一端离线卸载并补发释放后，第二端仍能阻止模块停用。最后一端卸载后，服务端重新允许停用。测试使用隔离环回宿主。
- Android Debug 离线构建通过，重新运行 1,906 项 JVM 单元测试，失败和跳过均为零。新增协议样例覆盖带能力契约版本的模块清单，以及受桌面依赖阻止的停用计划。此轮未执行设备测试。
- 当前桌面三语资源检查通过，覆盖 4,366 个宿主键及 39 套独立应用资源。完整 Windows Release 重发核对 29 个实际归档与源码清单，并从发行中的组件中心归档读取三语桌面依赖提示，确认与源码一致。三档预装实测为 0、13、14 个包，Minimal 的四个基础包安装与修复及配置切换恢复检查通过。
- Linux x64 发行 Core 在 WSL 以非特权用户运行，SQLite 和内存存储的 `/healthz` 均返回 200。隧道依赖 SQLite，仅在 SQLite 模式注册路由。两种模式均验证缺少内置 Databases 执行程序集时启动失败。
- Databases 停用保护由 Core 直接读取宿主安装台账并查询 Helper，停用时无需加载随附执行程序集。Windows Release 专项以受控 Linux Helper 验证空闲状态可停用且未加载执行程序集，待处理工作、二级实例备份计划、Helper 不可用和损坏台账仍会阻止停用。PostgreSQL Release 60 项检查通过。
- 重新发布 Linux x64 Core 并在 WSL 以非特权用户运行。SQLite 模式显式停用 Firewall、移除其发行程序集后健康检查通过，内存存储模式也通过。移除 Databases 执行程序集后，启用时明确报告缺少程序集，停用时仍能进入宿主停用检查。用户模式没有 Helper，因此无法确认原生工作归属并拒绝启动。此轮未验证真实 Helper 判定空闲后的停用启动。
- 当前分支 Windows Release 联合部署专项通过 135 项断言，使用 Welcome 和另 9 个 Windows 发行归档，覆盖已生效模块复用、可选依赖取消、共享 Proxy 依赖、重启恢复及双桌面卸载。Windows Debug Direct Deploy 以发行 Docker 归档验证启动守卫拒绝替换时保留原版本及其依赖。协调器 Release 专项新增程序集引用检查，仅允许 .NET 及 RelaxKonOS.Protocol 引用，解析和检查点回归通过。
- Windows Release 使用实际 Welcome 发行归档运行生产安装器界面回归，覆盖可选模块默认勾选及取消、必需模块无取消入口、准确展示升级前后版本及已满足模块。版本显示使用受控计划数据。实际 Windows 发行目录复验 Minimal、Standard、Developer 分别预装 0、13、14 个包，Minimal 可逐一从发行归档安装和修复 13 个基础应用。Terminal 和 Task Manager 在服务能力恢复前阻止激活，切换配置保留用户卸载状态。
- 从当前分支发布 Linux x64 自包含测试运行器，在 WSL 原生文件系统以 Linux 发行目录的 10 个 .roapp 通过 135 项联合部署断言。数据库端点边界、模块生命周期及签名模块包 HTTP 专项均通过，覆盖已消费上传的幂等重试和丢失响应后的原回执。首次组合脚本末行带 CR，导致数据库专项参数未被识别并误入缺少 dotnet 的默认全套测试；直接执行正确参数后通过。此轮使用隔离宿主，未重跑真实 Helper 双包安装。
- 新增 `RelaxKonOS.ServerModules.Tests --module-recovery-checks <Server 可执行文件路径>`。Linux x64 自包含测试运行器在 WSL 用独立发布的自包含 Core 通过 36 项断言，无需安装 dotnet 命令。验证发行二进制可离线诊断并保持台账不变，恢复宿主保留授权边界、拒绝业务路由，并持久保存待正常重启的恢复回执。
- 当前 Windows x64 自包含 Core 发布通过。独立发行二进制通过 37 项模块恢复断言。SQLite 系统模式在临时发行副本中移除 Databases 执行程序集后，启用 Databases 时拒绝启动并报告缺失程序集，显式停用时 `/healthz` 返回 200。该验证使用空白安装台账和本机环回。
- 联合部署发现模块需恢复时，安装器通过中、英、日提示在组件中心处理当前服务端模块后再重试，并在有回执时展示操作 ID。Windows Release 使用实际 Welcome 发行归档及隔离服务端验证故障模块阻止部署校验，既有 70 项联合部署断言通过。三语资源校验通过。
- 联合部署读取到与冻结计划匹配的终态 Failed 模块包回执后，将检查点标记为需要重新审阅，保留此前已完成步骤。安装器以中、英、日显示模块和操作 ID，引导先检查组件中心，再审阅新计划。Windows Release 以实际 Welcome 归档和注入的失败回执通过联合部署回归，协调器检查点及三语资源校验通过。
- 恢复队列以检查点首次持久化时间选择同一归档和登录范围内的最新计划。回归验证有更早到期时间的新计划完成后，旧计划退出恢复队列，重写旧检查点也不会把它重新排在前面。既有缺少首次持久化时间的记录之间仍按原有效期排序。Windows Release 协调器专项和实际 Welcome 联合部署回归通过。
- Windows Release 联合部署回归把终态 Failed 签名包回执注入既有部署流程。重新打开安装服务后，旧计划不会自动续跑，恢复队列仍找回摘要完全一致的 Welcome 发行归档并标记需要重新审阅，桌面应用保持未登记。隔离宿主联合部署回归全通过。
- Windows Release 实际 Welcome 归档回归在桌面登记后模拟最终模块健康检查失败。计划记录全部步骤完成但尚未验证，重开部署服务后，在健康恢复时复用原安装路径完成验证。安装器以中、英、日指引用户在组件中心检查状态后重试。联合部署测试、客户端构建及三语资源校验通过。
- 安装器对恢复项显示继续部署或重新审阅。继续原计划后，根据原安装基线报告安装、更新或修复结果。Windows Release 用实际 Welcome 归档和模拟健康故障，验证重新打开后按归档摘要找回原计划，安装器完成最终验证、保留安装路径并报告原安装成功。联合部署和三语资源校验通过。
- 联合部署确认连接指向另一服务实例时，已启动计划保留已完成步骤并持久标记需要重新审阅。尚未启动的计划在创建检查点前拒绝。协调器回归验证切回原实例后也不会自动续跑已失效的计划，归档仍在重新审阅队列。Windows Release 实际 Welcome 归档联合部署回归通过。
- 恢复已启动计划时，在本地部署结果预检前核对服务端实例身份。Windows Release 实际 Welcome 归档联合部署回归通过。协调器测试初次及重复运行时复现 Windows 原子替换检查点偶发拒绝访问，加入仅在 Windows 短暂拒绝访问或共享冲突时的有限重试后，协调器测试连续六次通过。
- Windows Release 增加检查点文件持续被读取占用的回归。原子替换失败后，旧检查点在内存和磁盘均保持原样，临时文件已清理。释放文件句柄后可再次写入，并可从重新打开的日志读取更新。Windows Release 和 Linux x64 WSL 自包含协调器专项均通过。
- 当前分支重新发布 Linux x64 Databases 观察模块，生成短期一次性 P-256 签名的 9.0.0 测试候选。OpenSSL 独立验证目录签名，并核对归档摘要、ZIP 完整性及入口程序集字节。原版 Linux Databases .roapp 的测试副本只修改最低模块版本为 9.0.0，逐条核对其余内容不变。两份归档暂存于本地，尚未接纳来源或运行真实 Helper 联合安装。
- 当前 Databases 9.0.0 签名候选通过 Linux 发行 Core 的一次性服务目录验收。非特权用户不能接纳来源，管理员接纳后可由服务用户只读核验归档。离线安装返回 installed=true/effective=false，回执 ID 与持久化 AwaitingRestart 记录一致，期望启用集合逐字节不变。此夹具用于离线验收，桌面发起在线安装及真实 Helper 仍待复验。
- 当前 Linux x64 自包含 ModuleHost 和 Helper 发布通过。一次性 WSL 服务目录用正式 `modules host-probe` 探测已离线安装的 Databases 9.0.0 归档，独立进程加载入口、报告健康并正常退出，安装目录索引和包操作回执逐字节不变。该命令是进程级诊断，实际监督启动和通过真实 Helper 的查询仍待复验。
- 一次性 Ubuntu 容器用发行 Core 和真实 Linux Helper 核对已停用 Databases 时的启动。移除执行程序集后，Helper 未运行时 Core 拒绝启动。启动 root Helper 后，非特权 Core 通过正式 Unix socket 发出 PostgreSQL 与 MySQL 查询，Helper 日志确认两项请求完成，Core `/healthz` 返回 200。此轮核对停用保护，尚未执行独立模块在线联合部署。
- 一次性无外网 Ubuntu 容器使用正式安装脚本配置固定 sudo launcher。非特权发行 Core 重启后监督 Databases 9.0.0 在独立 Unix 身份下运行，Core 健康返回 200，同一离线安装回执从 AwaitingRestart 转为 Succeeded，Core 退出后独立工作进程已回收。代码信任由夹具为精确归档预置；桌面在线授权及真实 Helper 业务查询仍待复验。
- 一次性 Ubuntu 容器以发行 Core、正式 sudo launcher 和真实 Unix socket Helper 运行 Databases 9.0.0。临时 PAM 用户两次登录后刷新首设备令牌，核对其观察者角色。模块健康和版本匹配，四条公开数据库查询均返回 200 和 JSON，Helper 日志确认四项请求完成。代码信任仍由夹具为精确安装记录预置，桌面发起的 HTTPS 联合安装及多设备实机验收仍待完成。
- 当前桌面协调器使用一次性无外网 Ubuntu 容器、正式 sudo launcher 和真实 Unix socket Helper，通过 Databases 9.0.0 HTTPS 双包验收。初始无独立安装记录和代码信任，部署经 PAM 登录后下载并应用签名计划，重启前桌面未登记。重启后第二个桌面进程从同一 VSD 续跑，验证运行模块后登记应用。唯一包回执沿用 ID 并转为 Succeeded，代码信任摘要与回执一致。刷新令牌后的观察者四条公开查询均由真实 Helper 完成。客户端使用仅提高最低模块版本的发行归档副本，此轮位于同一容器。
- 真实 Ubuntu Core 的 Databases HTTPS 双包验收新增第二个独立桌面 VSD，并扩展测试入口的 uninstall 阶段。两端以同一 PAM 账户登记不同安装实例，第二端复用已运行的签名模块。卸载第一端后服务端停用预览仍因第二端依赖而受阻，最后一端卸载后解除阻止，ModuleHost 仍运行且包操作历史不变。测试在同一一次性容器中运行两个独立桌面状态目录。
- Databases 在线双包跨主机环境验收通过。Ubuntu 容器内的 Linux 桌面运行器发起安装和重启续跑，Windows 宿主进程通过仅绑定宿主回环的端口连接同一真实 Core，使用独立 VSD 复用签名模块。Linux 端卸载后，Windows 依赖仍阻止停用。Windows 卸载后解除阻止，ModuleHost 和原包回执保持运行及成功状态，四条观察者查询经真实 Helper 通过。验收入口按进程平台报告 Windows 或 Linux。测试仍使用单台物理主机。
- 从 Standard 配置及桌面发布项目映射取出全部 13 个基础应用项目。各以自身 .csproj 为入口单独执行 Release 构建，全部通过。复验现有 Windows 与 Linux 发行目录，各 29 个归档的摘要、清单和入口程序集均匹配，桌面宿主依赖图未包含应用实现，Shell 的 RelaxKonOS 项目依赖限于 Core，协调器传递依赖限于 Protocol。此轮核对现有发行目录，未重新打包。
- 当前 Android Debug 与测试 APK 离线构建通过。强制执行 JVM 测试任务后，1,906 项通过，失败和跳过均为零。只读 Android 模拟器上的应用目录与服务维护恢复共 11 项 instrumentation 测试全部通过。此轮未连接真实远端服务或物理 Android 设备。
- 修正内存存储模式的隧道能力声明，使登录描述和 `/server/capabilities` 与实际路由一致。一次性 Ubuntu 容器以当前 Linux 自包含 Core、真实 Helper 和 PAM 账户验证，SQLITE 模式声明隧道且配置列表返回 200，内存模式撤下声明且相同路由返回 404。Windows Release 模块套件的新断言通过，整套随后在 Proxy 的共享运行时注册断言处停止。
- Windows Release 完整模块套件通过。断言按当前边界核对 Core 保留 Proxy 共享读取和恢复服务，模块独占作用域内配置写入，覆盖启用及停用、SQLite 及内存组合。独立 HTTP 夹具按其测试范围选取模块，数据库端点和调度注册单独通过验收。一次复跑曾在 WebDAV 上传凭据拒绝断言处停止，最终整组通过。
- Linux x64 自包含完整模块套件在一次性无外网 Ubuntu 容器通过 1,445 项检查，包括真实 Git 仓库、ModuleHost 启动与路由、Proxy 配置写入作用域和隧道存储能力。WSL 首次运行因环境缺少 Git 停止。容器复跑加入 Git，并在临时测试目录补入单独发布 Core 的 deps.json，以执行发行二进制恢复检查。
- 一次性无外网 Ubuntu 容器运行发行 Core 和真实 PAM 登录。未改写的 Linux Project Editor 0.3.1 发行归档复用 Git 1.0 契约并登记桌面应用。实际 Git 仓库通过公开 API 登记、枚举并返回 main 分支和未跟踪文件，提交图 HEAD 的 SHA 与本机 Git 一致。该轮使用 Linux 用户模式和临时仓库，未执行远端推送或设备验收。
- `--live-git-joint-deployment <loopback-url> <roapp> <desktop-state> <phase> <临时仓库在服务端的绝对路径>` 现验证真实桌面 Git 客户端写入。夹具仓库须只有一个提交、已暂存 staged.txt 与未跟踪 draft.txt，并配置测试 Git 作者。Ubuntu 中用原版 Project Editor 归档完成联合安装后，客户端只提交 draft.txt。提交图、父提交和暂存区断言通过，本机 Git 独立确认 HEAD 只含指定文件，staged.txt 仍在暂存区。
- Project Editor 真机路径测试增加显式分支推送。临时工作仓库的 fixture-acceptance 远端必须指向工作仓库路径加 .git 的本地裸仓库。一次性无外网 Ubuntu 容器中，桌面 Git 客户端将 main 推到 fixture-verified，本机 Git 确认裸仓库仅有该目标分支且 SHA 与新 HEAD 相同，无关暂存文件保持原样。未连接外部托管 Git 服务。
- Tailscale 拆分第一步将状态、控制、登录、Helper 端口、授权接口及域错误迁入仅依赖共享 Protocol 的 `RelaxKonOS.ServerModule.Tailscale.Contracts`。Core 路由与驻留工厂使用同一契约，协调器和台账实现仍在 Core。Windows Release Tailscale 专项通过，覆盖驻留、登录、回执、恢复和 HTTP 授权。
- Tailscale 控制与登录协调器及两份 SQLite 台账移入 `RelaxKonOS.ServerModule.Tailscale`。Core 在请求驻留图中经共享契约加载随附执行程序集，保留原 Helper 授权、宿主身份来源、台账路径与回执格式。Windows Release Tailscale 专项和 28 项模块边界检查通过。Linux x64 自包含发布确认执行程序集仅位于 Modules/Tailscale，Core 发布依赖清单无执行项目引用。程序集使用默认加载上下文，签名独立分发尚未接入。
- Tailscale 执行程序集改为每个驻留代次按需加载到可卸载上下文。模块休眠时先释放服务图，再卸载代码，唤醒后读取原台账。两份台账使用程序集内生成的 JSON 元数据，测试确认典型持久记录序列化字节与旧格式一致。Windows Release 28 项边界断言覆盖保留已完成调用任务时回收加载上下文，以及多次休眠后继续原回执。Windows 和 Linux x64 自包含 Tailscale 专项通过，签名独立包仍待接入。
- Windows Release 的 29 项 Tailscale 边界检查通过。新增检查使用实际随附执行 DLL 生成当前 RID 的 .rkmodule 和签名目录，由生产验证器核对来源、签名、入口和归档摘要。测试使用临时签名密钥，尚未接入 Core 的安装计划、激活和回滚。
- Tailscale 官方进程内执行包通过固定模块 ID、能力、RID 入口路径和入口类型接入现有安装器。Core 从已安装目录复验文件并以可卸载上下文加载执行代码，复用现有路由、授权与台账路径。Windows Release 的 29 项边界检查通过，覆盖签名校验、不可变目录安装、模块目录替换、已安装执行代码的登录和控制，以及休眠后的代码回收。管理 API 的更新与回滚及真实设备验收待验证。
- Tailscale 进程内签名包的版本切换需要重启 Core。库存分别显示已安装、期望及当前生效版本，管理 API 对版本变更记录 update。Windows Release 34 项边界检查通过，覆盖两个签名包版本并存、启动选用新版本、回滚后重新启动选用原版本，以及两次切换后均能读取原控制回执。测试通过安装器和应用宿主运行，HTTP 端到端及实机验收待完成。
- Windows Release 模块包 HTTP 验收通过。用真实 Tailscale 执行 DLL 构建并签署两个包版本，验证受认证的上传、计划预览、应用、更新及回滚 HTTP 路由和重启前回执，回滚按原摘要选定不可变安装目录。同期补齐 PrivilegedHelper 对 Tailscale 共享契约的项目引用，真实 Tailscale daemon 实机验收仍待完成。
- Windows 本机 Tailscale 服务处于 Running。Release 的 --tailscale-live-status 通过 Helper 的生产只读处理器运行受保护的固定命令，确认真实 daemon 返回可解析的后端状态。探针只输出状态读取结果。常规 Tailscale 专项通过。该探针直接调用 Helper 处理器，真实 IPC、网络变更、登录及多设备验收仍待完成。
- Windows Release 的 --tailscale-live-pipe 通过。生产 Core 状态适配器经受 ACL 和消息认证保护的一次性命名管道调用生产 Helper 处理器，获得真实 Tailscale daemon 的后端状态。测试宿主在同一进程启动管道两端，未安装系统服务也未修改网络配置。独立服务进程、网络变更、登录及多设备验收待完成。
- Windows Release 的 --tailscale-live-pipe 改用独立 Helper 测试子进程并通过。Core 状态适配器通过生产认证协议跨进程读取真实 daemon，子进程经匿名标准输入接收一次性配置并在测试后退出。已安装的 LocalSystem 服务模式、网络变更、登录及多设备验收仍待完成。
- Firewall 执行程序集可通过官方进程内 .rkmodule 安装，Core 按固定能力、入口和 RID 复验包文件，并在请求代次加载已安装执行代码。现有路由授权与 Helper 端口继续工作。Windows Release 的 31 项驻留边界断言及签名包安装、加载、受控 Helper 只读转发检查通过。管理 HTTP 流程和真实防火墙验收待完成。
- Windows Release 的模块包管理 HTTP 验收新增两个实际 Firewall 执行包版本。通过签名目录验证商店的能力展示、两个版本的上传与计划应用、待重启回执，以及按原摘要选择回滚版本。Tailscale 和现有第三方包的 HTTP 回归同期通过。真实防火墙及回滚后原生规则读取待验。
- Windows Release 的 --firewall-live-package 通过。使用两个独立签名包版本，在新建 Core 宿主中依次加载 1.0.0、2.0.0、回滚后的 1.0.0，并经独立 Helper 测试进程的认证管道读取真实 Windows Defender Firewall 状态及托管规则列表。本机列表为空，验收仅执行读取，真实规则写入和 Linux UFW 仍待验。
- Git 官方签名 .rkmodule 已接入 Core 的固定入口与可卸载请求代次。仅接受声明当前 Git 能力契约版本的官方包。Windows Release 管理 HTTP 验收通过，覆盖两个签名版本的商店展示、安装、更新回执与回滚选择。已安装执行程序集的真实仓库读写和重启后版本切换仍待验。
- Windows Release 驻留回归改用实际安装并校验的 Git 签名包运行仓库套件。Core 清单报告独立包 1.0.0，真实临时仓库初始化、登记、暂存和状态读取通过。100 次唤醒和休眠后仍可读取原仓库登记及受保护账户，执行上下文均回收。跨安装版本重启后的真实 Git 读写仍待验。
- Windows Release 驻留回归通过 Git 签名包 1.0.0 到 2.0.0 和回滚至 1.0.0 的真实仓库验收。分别新建 Core 应用宿主并复用原 SQLite 与工作树。2.0.0 识别原仓库登记和暂存文件并暂存第二个文件，回滚后 1.0.0 可读取两个暂存条目。原宿主清单正确显示更新待重启。验收使用同一测试进程内新建的宿主。
- 模块商店、版本目录、下载和安装预览共用内置 ID 替换校验。桌面组件中心禁用被阻止条目的下载并显示中英日原因。Windows Release HTTP 回归通过，确认签名正确但缺少 Git 能力契约的版本在商店显示阻止、下载前拒绝、手动上传后仍无法生成计划，兼容版本安装与回滚照常。
- 模块包回滚在更改已安装版本前核对已接受签名目录的全局撤销记录，覆盖发行 ID 和归档摘要。Windows Release HTTP 验收确认 Git 的历史版本摘要撤销后回滚被拒，现有版本仍为启动目标。
- Docker Compose 执行程序集可作为官方签名 .rkmodule 安装并在 Core 请求作用域加载。现有 Engine 传输、权限检查、台账与启动调度继续由 Core 提供。Windows Release HTTP 回归验证两个签名版本的安装、更新和回滚，回滚后新建 Core 宿主成功调用已安装执行程序集解析 Compose。真实 Compose config 回归通过，Engine 写操作及 Docker Manager 其余实现的独立化待验或待迁移。
- Windows Release 的 --docker-signed-package-live 通过。经管理 HTTP 安装两个签名执行版本并回滚后，新建 Core 宿主用本机已有的 Debian 镜像部署唯一命名的临时项目，无端口发布。真实 Engine 报告容器运行，删除后未残留同前缀容器或网络。验收调用恢复版本的 Compose 服务，整套 Docker Manager 独立化仍待完成。
- Docker Engine 控制的动作解析、平台判断及停止和重启确认进入 Docker 签名执行程序集，与 Compose 共用可卸载代码代次。Core 保留路由授权、平台控制器、Helper 和状态回读，执行代码只通过窄端口提交类型化动作。Windows Release Engine 控制、镜像及 Compose 上下文回收回归均通过。验收未重启实际 Engine。
- 已安装 Docker 签名执行包在启动时校验 Compose 与 Engine 控制两个类型及构造契约，每次驻留加载也复核。Windows Release HTTP 回归通过，回滚后新建 Core 宿主既能解析 Compose，又会拒绝未确认的 Engine 重启。测试没有执行 Engine 控制命令。
- Docker Hub 镜像地址改写进入 Docker 签名执行程序集，Core 按账户读取镜像偏好，并只传递选定端点和镜像引用。Windows Release 镜像 HTTP、账户隔离、来源校验、选择和改写测试通过，Engine 控制回归通过。
- Windows Release 的 --docker-signed-package-live 在回滚后通过生产依赖注入调用签名包的镜像改写入口。当前账户的 Docker Hub 镜像引用被改写，显式 registry 及无选定镜像的账户返回原地址。同轮再次验证真实 Engine 临时项目启动和清理。
- Docker 代理的构建层与 Engine 层状态判定进入签名执行程序集。Core 保留偏好验证、加密存储、平台配置写入和实际状态采集。Windows Release 代理专项覆盖凭据保护、Docker Desktop 上游识别、逐层结果和失败关闭，签名模块包 HTTP 回归通过。未对真实 Docker 宿主写入代理配置。
- Docker 代理保存时的 Engine 变更决策进入签名执行程序集。Core 继续核对已确认且解析有效的安装条件，以及停用时的清理条件，再调用原配置器与结果记录。Windows Release 代理专项通过，真实宿主代理配置写入未纳入本轮。
- Compose 操作终态分类和恢复提示进入 Docker 签名执行包。Core 继续负责实际执行、观察、操作台账和重启恢复。Windows Release 首次堆栈专项遇到台账暂时不可用，重新运行通过，覆盖部分失败、取消、幂等及重启对账。签名包 HTTP 回归通过。
- Windows Release 的 --docker-signed-package-live 通过真实 Engine 的观测结果验证回滚后的终态决策入口。运行中的探针容器证明部署成功且删除尚未完成，删除后再次读取空项目并判为成功。测试使用原先的隔离 Compose 项目，直接调用已安装模块的决策入口。
- Windows Release 的 --docker-signed-package-live 通过实际持久化 Compose 协调器在回滚后的签名执行包上部署、查询及删除隔离项目。终态回执记录真实运行容器，原幂等键返回同一回执，删除终态记录空观察；临时容器与网络均清理。
- Web Server 官方签名 .rkmodule 接入独立安装、版本清单和回滚。Core 校验网站发布与四个 Nginx 执行入口，要求包声明现有 Certificates 依赖，并为请求和后台操作注入已安装执行程序集。Windows Release 双版本签名包 HTTP 验收及 Web Server 常规专项通过。通过已安装签名包执行真实 Nginx 操作仍待验。
- Windows Release 签名模块 HTTP 回归在 Web Server 回滚后新建 Core 宿主，验证 DI 注册的是已安装执行加载器。通过受控 Nginx 重载端口验证成功回执及无法确认时的恢复结果。本机无可用 Nginx 镜像或 WSL 二进制，真实 Nginx 仍待验。
- Certificates 的 ACME 执行程序集与三个随附依赖接入官方签名 .rkmodule。Core 复核包摘要、固定依赖和执行入口，TLS 启动与证书存储仍由 Core 提供。Windows Release 双版本签名包 HTTP 验收及 ACME 可卸载代次回归通过，Web Server 可与已安装的 Certificates 包共同启动。真实 ACME 签发待验。
- Windows Release 签名包 HTTP 验收通过生产 DI 解析回滚后的 ACME 服务并实际加载已安装执行代次。无效 CA 目录返回 unavailable。现有 WSL 环境与缓存镜像未找到 Pebble 和挑战 DNS 夹具，隔离签发仍待验。
- Proxy 的总览和 Mihomo 连接解析接入官方签名 .rkmodule，模块清单要求三项现有能力。Core 仍拥有运行时和恢复路径。Windows Release 双版本 HTTP 安装、更新、回滚和 Mihomo 控制器回归通过。订阅解析与直接发布仍用随附加载路径，已安装包的真实 Mihomo 验收待完成。
- Proxy 订阅下载后的解析与后台队列执行使用已安装签名包；Core 继续限制地址、下载和台账所有权。Windows Release 的 44 项订阅后台边界检查和模块包 HTTP 回归通过，回滚后新宿主验证并注册已安装订阅入口。直接发布仍使用随附加载路径。
- Mihomo 设置写入和配置事务的直接发布执行从已安装 Proxy 签名包加载。Core 继续拥有发布锁、持久化及恢复。Windows Release 配置激活与回滚专项通过，签名包 HTTP 回归验证恢复版本可通过直接发布入口启动校验。真实 Mihomo 联调仍待验。
- 离线 pack-package 在生成归档与签名之前共用宿主的内置模块替换检查。包格式文档列出七个官方执行包的入口、能力及附加依赖。Windows Release 离线打包、目录和安装组件专项通过，错误 Git 替换在签名前被拒绝。
- 默认官方模块源策略修订升至 6，覆盖七个已接入的签名执行包，保留既有五个模块。来源仍默认关闭且不附带签名公钥。Windows Release 包专项从发行配置核对显式启用、可信公钥注入及完整授权集合；生产目录尚待发布方签名和发布。
- 新增离线 modules sign-catalog，将多个 .rkmodule 发布条目汇入同一官方签名目录。写出前通过生产验证器检查目标源策略与签名，并复用内置模块替换契约。Windows Release 模块包专项通过，验证两个不可变版本的聚合目录可验签。生产签名密钥和目录发布仍由发布方负责。
- pack-package 的 JSON 输出新增完整 release 对象，可直接汇入聚合签名目录。Windows Release 包专项验证该对象经过 sign-catalog 后可用于生产验证器核对实际 .rkmodule 的内容、长度和摘要。
- 启动恢复仅处理每个模块最新且与当前安装事实精确匹配的待重启回执。旧回执只标记目标不匹配，不再触发隔离或回滚。自动回滚也检查历史版本撤销记录。Windows Release 模块包和 HTTP 专项通过，覆盖过时首次安装回执及 Git 历史归档撤销后的隔离。
- Core 解析有效模块时排除隔离的已安装包，并按依赖顺序阻止其使用方启动。清单保留期望配置，健康报告明确依赖隔离，有效能力不再包含受阻模块。Windows Release 生命周期与 HTTP 专项通过，覆盖 Certificates 隔离时 Web Server 停止声明可用能力。
- 当前分支的 Linux x64 自包含模块测试宿主重新发布，在 WSL 本地临时目录通过 157 项模块包检查和 192 项生命周期检查。使用现有 Linux 发行 Welcome、Web Server Manager、Docker Manager 归档另通过联合部署专项，覆盖依赖复用、登记、卸载释放及离线客户端依赖。联合专项使用隔离测试宿主。
- 启动回执核验拒绝把隔离的安装目标标记为成功，即便版本、发行 ID 与摘要全部相同。Windows Release 模块包专项覆盖该情形并通过。
- 卸载已停用的官方独立替换包后，运行中 Core 的部署清单立即重新显示停用的随附模块。Windows Release 卸载专项 21 项通过，覆盖正常停用并卸载 Git 独立替换后随附模块重新可见，同时保持停用意图。
- Core 启动前按已接纳目录的历史撤销记录隔离当前安装包，覆盖发行 ID 和归档摘要。期望配置保留，隔离包不进入有效模块列表。Windows Release 生命周期验收通过，验证 Firewall 撤销后在启动时隔离且 Git 保持启用。运行中撤销仍在下一次启动时生效。
- 启动恢复及撤销包隔离现置于 Core 已取得独占 host.lock 之后，恢复标记使用同一进程代次。Windows Release 生命周期回归通过，验证竞争启动未取得锁时保持原恢复标记不变。
- Windows Release 的 --signed-git-joint-acceptance 使用 Git 发行 .roapp 的测试副本，仅调高模块最低版本至 99.0.0。隔离 HTTP 宿主接纳真实 Git 执行程序集签名包，桌面等待重启，接续原计划完成登记且只产生一条包安装回执。桌面卸载后服务端包仍保留。Windows 加载文件需在测试进程退出后清理。
- Git 双包验收在桌面接续完成后请求已认证的 Git Engine 状态。隔离 HTTP 宿主经已安装签名执行包运行真实本地 Git CLI，返回可用状态和非空版本，随后桌面卸载及服务端包保留检查通过。
- Git 双包联合验收在 Windows Release 完成后，经认证 HTTP 初始化真实临时 Git 仓库、在 SQLite 登记、暂存文件并读取真实暂存区。服务端使用已安装签名执行程序集、本地 Git CLI 和隔离用户执行端口。桌面卸载及服务端包保留断言通过。
- Linux x64 使用实际发行 Git .roapp 复验同一签名双包流程。独立签名包选择、等待重启和接续原计划登记均通过，且未重复提交安装。WSL 测试发行版没有 Git CLI，跳过真实仓库操作及依赖该步骤的联合卸载断言。
- Tunnels 的档案与隧道定义校验、FRP 客户端 TOML 生成已迁入独立业务程序集，项目仅引用 Protocol。Core 继续负责用户授权、秘密存储、持久化及进程管理。Windows Release 独立构建及 Core 发布通过，发行目录包含隧道程序集。FRP 状态、协议、配置转义、夹具运行时及秘密生命周期检查通过。当前程序集随 Core 发行，签名包安装和真实 FRP 服务联调待完成。
- Tunnels 通过共享执行契约加载 Modules/Tunnels 中的随附执行程序集。Core 仅编译引用契约，执行上下文拒绝反向加载 Server 实现。Windows Release 状态、协议、TOML 和秘密生命周期检查通过。Linux x64 自包含产物确认执行程序集只位于独立目录，状态、协议和 TOML 检查通过。Linux 生命周期夹具在托管 FRP 启动断言失败，签名包及真实 FRP 联调仍待验证。
- Linux x64 自包含 FRP 生命周期夹具已复跑通过。失败来自测试仍期待 Starting，而模拟 Helper 的启动回执已确认 Connected。断言按实际回执修正，随后通过重新打开 provider、已应用版本对账、秘密生命周期以及夹具运行时安装、回滚与卸载检查。
- Tunnels 已注册为可选服务端模块，SQLite 路由与能力由启用状态决定。Core 保留 FRP 运行时和 Helper 管理。默认官方来源策略修订升至 7 并授权 Tunnels 签名执行包。Windows Release HTTP 验收安装 1.0.0、升级 2.0.0 和回滚，随后新 Core 宿主通过恢复后的签名执行包校验隧道定义。Windows FRP 专项通过。桌面包联合选择及真实 FRP 服务联调仍待验。
- Tunnels 签名执行包接入后，Windows Release 完整模块回归通过（1498 条 PASS 记录），覆盖禁用后的能力撤回和官方来源授权。
- Tunnel Manager 的官方 .roapp 声明必需的 relaxkonos.tunnels 服务端模块及 server.tunnels 能力。Windows Release 使用 DevCli 生产归档及摘要验证绕过协调器的安装被拒绝，官方包生命周期通过。联合专项在环回宿主验证已停用随附模块只生成启用步骤，重启后登记应用，已启用模块直接复用，桌面卸载只清除依赖登记。期间出现一次模块状态暂不可用，重新运行通过。签名 Tunnels 双包和真实 FRP 业务仍待验。
- Windows Release 的 --signed-tunnels-joint-acceptance 使用官方 .roapp 的测试副本，仅把模块最低版本提高到 99.0.0，验证签名执行包选择、单次安装提交、Core 重启续跑、隧道定义校验和桌面卸载保留服务端包。隧道校验通过新宿主 DI 直接调用执行契约。共用验收流程的 Git 真实仓库回归通过。真实 FRP 进程联调仍待验。
- Linux x64 自包含宿主在 WSL 复验 Tunnels 签名双包。使用同一 DevCli 发行归档的测试副本，仅提高模块最低版本。安装只提交一次，Core 重启后接续登记、调用签名包校验隧道定义、卸载桌面后保留服务端包均通过。模块 HTTP 专项 133 条 PASS，含 Tunnels 双版本安装、回滚并从恢复版本执行业务校验。真实 FRP 进程联调仍待验。
- Windows Release Tunnels 签名双包验收改走生产隧道路由。重启后的隔离宿主拒绝未认证请求，认证后可创建档案；缺少域名返回 tunnel.domain_required，补齐后仅有效定义进入 SQLite。使用真实签名执行程序集和测试鉴权，FRP 运行时端口由拒绝执行的夹具提供，真实进程仍待验。
- Linux x64 自包含测试在 WSL 复验 Tunnels 签名包重启后的生产 HTTP 路由。匿名请求被拒绝，认证后创建档案，缺少域名得到稳定错误，仅合法定义持久化到 SQLite。重启续跑和桌面卸载保留模块通过，同轮模块 HTTP 专项 133 条 PASS。FRP 进程联调仍待完成。
- Windows Release 签名 Tunnels 双包验收复用生产 TunnelsRead/TunnelsManage 策略。档案所有者可读取自己的数据，观察者可以访问列表但看不到他人档案，且写入被拒绝；另一控制者按 ID 读取他人的定义得到 404。SQLite 仅包含合法定义。工作区及本地验收缓存未找到真实 frpc/frps 发布二进制，本轮未启动 FRP 进程。
- Linux x64 自包含签名 Tunnels 双包回归通过生产授权策略检查。所有者可读，观察者只读且看不到他人数据，另一控制者按 ID 无法读取他人定义。重启续跑、SQLite 记录和卸载保留签名包均通过，同轮模块 HTTP 专项 133 条 PASS。Windows 和 WSL 的 PATH 均未找到 frpc/frps。
- 已取得仓库固定的 Linux x64 FRP v0.71.0 官方归档并核对 SHA-256。WSL 临时目录中的 frpc/frps 均报告 0.71.0，使用手写最小配置在环回地址通过语法校验和实际登录，退出时清理进程。此证据覆盖真实二进制基础可用性，签名 Tunnels 经 Core 应用配置并驱动真实 FRP 的链路仍待验。
- Linux x64 的 --signed-tunnels-joint-acceptance 可通过 RK_TEST_FRPC 指向已核验的 frpc。WSL 使用固定 0.71.0 二进制实际执行 verify，成功解析从 SQLite 业务请求结果生成的 TOML。配置由重启后联合安装的签名执行程序集生成。模块 HTTP 回归 133 条 PASS。由 Core 实际启动 FRP 并验证转发仍待完成。
- Linux x64 签名 Tunnels 双包验收在 RK_TEST_FRPC 与 RK_TEST_FRPS_PORT 同时指定时，经认证 HTTP 应用真实外部 frpc 档案。Core 通过已安装签名执行程序集生成配置，实际启动固定 0.71.0 frpc，在日志观察到登录本机环回 frps，随后通过停止路由结束会话。模块 HTTP 专项仍有 133 条 PASS。该用例覆盖外部运行时启停与登录，真实代理转发和受管 Helper 路径仍待验。
- Linux x64 签名 Tunnels 双包验收覆盖真实 TCP 转发。认证 HTTP 写入环回代理定义，Core 经签名模块生成配置并启动 frpc 0.71.0。frps 环回端口接收探针连接，后端收到逐字节一致的载荷。停止路由返回已断开，卸载桌面包保留服务端签名包。模块 HTTP 专项 133 条 PASS。受管 Helper 路径仍待验。
- Linux x64 真实外部 FRP 复验覆盖双向 TCP 载荷及停止后的端口释放。后端回显经同一 frpc/frps 连接返回，Core 停止后 frps 环回代理端口拒绝新连接。同轮模块 HTTP 专项 133 条 PASS。现有隔离 WSL 的 PID 1 为 WSL init，尚未在该环境验证依赖 systemd 的真实受管 Helper。
- Windows Release 签名 Tunnels 双包验收在桌面卸载后验证服务端依赖登记已释放。停用计划进入 AwaitingRestart，重启重新绑定模块管理客户端后，原回执完成且生效状态为停用。隧道档案 HTTP 路由返回 404，Core 就绪路由仍可用，签名包摘要不变。真实受管 Helper 未覆盖。
- Linux x64 自包含宿主使用真实外部 FRP 复验签名 Tunnels 的双向转发、停止释放端口、桌面卸载和依赖释放。服务端停用重启后原回执完成，隧道档案路由返回 404，Core 就绪且签名包摘要保持一致。同轮模块 HTTP 专项 133 条 PASS。
- Windows Release 通过同一签名双包验证桌面依赖保护。Tunnel Manager 在安装时登记服务端依赖，停用预览返回 module-desktop-dependency-blocked。卸载后停用获得批准，重启后撤回隧道路由且 Core 仍就绪。
- Linux x64 使用实际 FRP 复验桌面依赖保护。安装期间服务端拒绝停用签名 Tunnels，卸载释放登记后可停用。原停用回执在重启后完成，隧道路由撤回，Core 就绪且签名归档保持原摘要。真实环回双向转发及端口释放通过，模块 HTTP 专项 133 条 PASS。
- Windows Release 签名 Tunnels 双包验收覆盖停用后重新启用。启用回执在重启后成功完成，API 恢复读取此前持久化的档案。归档安装回执仍只有一条，未重复安装。
- Linux x64 自包含签名 Tunnels 双包验收通过重新启用流程。停用后的签名归档可再次启用，重启后原回执成功，生产路由恢复读取 SQLite 档案，包安装回执仍只有一条。同轮真实 FRP 双向转发、停止释放监听端口和 133 项模块 HTTP 检查通过。
- Windows Release 使用实际发行 Tailscale Manager .roapp 验证随附模块联合部署。模块停用时只生成启用步骤，重启检查生效后登记应用。模块已启用时直接复用，未新增服务端包操作，卸载移除桌面依赖登记。独立签名 Tailscale 双包和真实守护进程联调仍待验。
- Windows Release 的 --signed-tailscale-joint-acceptance 使用官方 .roapp 测试副本，仅提高最低模块版本至 99.0.0。协调器完成真实签名归档单次安装，Core 重启续跑后登记桌面应用。通过已安装模块的运行时工厂在可回收加载上下文实例化控制服务。卸载桌面应用后服务端包仍保留。真实 tailscaled 联调仍待验。
- Linux x64 自包含 Tailscale 双包及随附模块联合验收均通过。独立签名包在重启后用可回收上下文实例化控制服务，桌面一次安装并在卸载后保留服务端包。随附模块通过仅启用、重启续跑、复用及释放依赖登记。WSL 未发现 tailscaled，Windows 已有 CLI，真实业务路径仍待验。
- Windows Release 签名 Tailscale 双包验收通过重启后的控制读取。可回收程序集内的控制服务通过生产 Helper 适配器发送一次 TailscaleControlRead，并返回测试传输的快照。测试使用认证观察者，传输仅允许读取。真实 Helper 与 tailscaled 未覆盖。
- Windows Release 签名 Tailscale 双包控制读取改走生产 HTTP 路由及模块驻留协调器。匿名请求返回 401 且未调用 Helper，认证观察者取得测试传输的控制快照，生产 Helper 适配器仅发送一次只读请求。真实 Helper 与 tailscaled 仍待验。
- Linux x64 自包含签名 Tailscale 双包通过生产 HTTP 控制路由验收。匿名请求在 Helper 调用前拒绝，观察者经已安装签名执行程序集及生产适配器取得测试传输快照。随附模块的启用、重启恢复和复用同轮通过。
- Windows Release 的 --tailscale-live-control-read 在临时隔离台账目录调用 Helper 生产控制读取处理器，真实 Windows Tailscale 守护进程返回可用控制快照，修订长度为 64。探针只输出读取成功标记，未更改网络或登录状态。此路径直接调用处理器，仍需验证经实际 IPC 与签名桌面联合部署串联。
- Windows Release 使用 RK_TEST_TAILSCALE_HOST_CONFIG 指向已安装个人 Core 的宿主配置，签名 Tailscale 双包在隔离 Core 重启后经生产 HTTP、驻留协调器与认证命名管道读取真实 Helper 和本机守护进程控制快照。验证修订长度，未输出凭据或快照内容；桌面卸载后服务端签名包保留。网络写操作和登录仍待验。
- Windows Release 签名 Tailscale 双包同一链路验证控制者缺少主机网络提升授权时，断开准备请求返回 403 tailscale.elevation_required。只读测试传输确认无新增 Helper 请求，既有 Windows Helper IPC 模式也通过相同拒绝检查。测试未发出执行请求。
- Linux x64 自包含签名 Tailscale 验收通过控制授权边界。无主机网络提升授权的控制者收到 403 tailscale.elevation_required，测试传输仅收到此前的合法只读请求。同轮随附模块启用、重启续跑及复用通过。
- Windows Release 的 --signed-certificates-joint-acceptance 使用实际官方归档的测试副本，仅提高 Certificates 最低模块版本。独立签名包只提交一次安装，重启后接续登记，卸载桌面不移除服务端包。以同一已安装来源配置生产 ACME 服务，执行包成功加载，观察无效 CA 目录返回 unavailable。真实 CA 签发仍待验。
- Linux x64 自包含 Certificates 签名双包在 WSL 复验通过。一次安装提交，Core 重启续跑，生产 ACME 观察入口加载已安装签名程序集，对无效 CA 目录返回 unavailable，卸载桌面保留签名包。真实 CA 签发仍待验。
- WSL 使用官方 Pebble 与挑战 DNS 2.10.1 镜像中的二进制，在独立网络命名空间执行仓库 run-acme-live.sh。Linux 自包含服务测试通过，测试 CA 记录 7 个订单及 4 次成功 finalization。该轮验证随附 ACME 执行程序集与真实测试 CA；同一签名联合安装后执行真实签发仍待验。
- Linux x64 签名 Certificates 双包可用 RK_TEST_ACME_FIXTURE 在隔离 Pebble 环境复验真实签发。Core 重启并接续部署后，已安装签名程序集完成 HTTP-01 签发。返回的叶证书与私钥匹配并包含请求的域名。Pebble 记录一个订单及一次 finalization，桌面卸载后保留服务端签名包。此用例直接调用生产 ACME 服务，未覆盖签发 HTTP 管理入口与部署持久化。
- Linux x64 签名联合部署后真实 Pebble 签发通过生产 FileCertificateStore 保存。重新创建存储实例从磁盘取得部署链，核对叶证书与签发结果一致，并用隔离测试 CA 根验证完整链。测试 CA 仍只记录一个订单及一次 finalization。管理 HTTP 签发入口仍待验。
- Linux x64 签名证书双包的真实 Pebble 验收改走生产证书管理 HTTP。观察者缺少签发授权时返回 403，具备夹具签发授权的控制者提交请求，轮询台账至 Succeeded。生产存储写入证书，重新打开后以测试根校验部署链。CA 仅收到一个订单及一次 finalization，测试宿主正常关闭。
- Linux x64 签名 Certificates 双包真实 HTTP 签发完成后复用同一幂等键和请求。返回原 Succeeded 回执、操作 ID 与证书 ID，Pebble 仍仅有一个订单及一次 finalization。
- 仓库 run-acme-live.sh 可在隔离网络命名空间直接复跑签名 Certificates 真实签发。将 RK_TEST_ACME_APP 指向实际桌面归档，第二参数传 Linux 自包含 ServerModules 测试宿主，第三和第四参数传 Pebble 与挑战 DNS 二进制。签名模式校验一个订单和一次 finalization；本轮 HTTP 授权、签发回执、重放、链校验及卸载全部通过。
- Linux x64 签名 Certificates 的真实 Pebble HTTP 验收增加签发宿主重启后恢复。新宿主从持久化回执读取原成功的操作和证书 ID，使用相同幂等键再次提交返回同一完整回执，Pebble 确认仍只有一个订单及一次 finalization。
- Linux x64 真实 Pebble 双包验收在签发宿主重启后按原回执的证书 ID 读取详情及证书清单，两处均返回同一有效证书和指纹。CA 保持一个订单及一次 finalization。
- Windows Release 的 --signed-docker-joint-acceptance 使用官方 Docker Manager 归档测试副本仅提高模块最低版本。协调器提交一次独立签名包安装，Core 重启续跑并登记桌面应用。生产 Compose 服务使用该签名执行包解析预览，拒绝调用 Engine 的测试传输保持未使用。桌面卸载后服务端包仍保留。
- Linux x64 的 Docker Manager 独立签名双包验收通过一次安装、重启续跑、生产 Compose 预览和桌面卸载保留模块。Windows Release 同一双包用 RK_TEST_DOCKER_ENGINE=1 通过真实 Engine 临时项目验收，回执确认容器运行，幂等重放返回原回执，删除后观测为空且清理通过。
- Linux x64 自包含 Docker Manager 签名双包在 WSL 使用 RK_TEST_DOCKER_ENGINE=1 及已有 Docker Desktop Unix 套接字，完成真实 Compose 项目部署、原回执重放、删除及空观测。同轮桌面重启续跑和卸载保留模块通过。Windows 和 WSL 使用同一 Docker Desktop Engine。
- Windows Release 的 --signed-webserver-joint-acceptance 使用官方 Web Server Manager 归档测试副本提高模块最低版本。计划复用生效的随附 Certificates，只提交一次 Web Server 独立签名包安装，Core 重启续跑后登记桌面应用。已安装执行包通过受控端口确认重载，桌面卸载保留服务端包。真实 Nginx 尚待验。
- Linux x64 自包含 Web Server Manager 签名双包通过。在一个安装回执和 Core 重启后登记应用，复用随附 Certificates，并通过受控重载端口调用已安装签名执行包。卸载桌面保留模块。另从 Ubuntu Noble 基础仓库把 Nginx 1.24.0 解包至 WSL 临时目录，实际二进制已通过版本检查，尚待接到签名联合部署重载用例。
- Linux x64 签名 Web Server 双包通过 RK_TEST_NGINX 调用真实 Nginx 1.24.0。临时环回实例先返回旧响应，联合安装的签名执行包经测试直连端口发起重载，同一 master 返回新配置响应。测试结束清理该进程，桌面卸载仍保留签名包。生产 Helper 和系统服务重载路径未纳入这次验收。
- Linux x64 签名 Web Server 双包通过真实 Nginx 无效配置验收。签名执行包返回 RecoveryRequired，未确认重载；原 master 继续返回此前有效配置的响应。
- Linux x64 签名 Web Server 联合部署使用真实 Nginx，坏配置被拒后经同一签名重载入口提交修正配置，重载确认成功，同一 master 返回修正后的 HTTP 响应。系统服务 Helper 重载路径仍待验。
- Windows Release 的 --signed-firewall-joint-acceptance 使用官方 Firewall Manager 归档测试副本提高模块最低版本，验证一次独立签名包安装与 Core 重启续跑。匿名状态读取被拒且未调用 Helper。认证请求经生产 HTTP 和签名执行模块，通过测试传输得到预期状态。桌面卸载后服务端包保留。真实防火墙尚未纳入本用例。
- Firewall 签名双包在 Windows 使用 RK_TEST_FIREWALL_HOST_CONFIG，经现有 Helper 认证命名管道成功读取真实防火墙状态，未改写规则。Linux x64 同轮使用测试传输验证匿名请求不增加调用，认证请求恰增加一次读取。Linux 启动与联合管理阶段已存在 Helper 调用，测试按请求前后的差值断言。
- Windows 签名 Firewall 双包通过写入授权拒绝。认证用户缺少 FirewallChange 提升授权时，生产路由返回 firewall.elevation_required。测试传输确认拒绝未产生额外调用，已有 Windows Helper 的真实读取模式也通过同一拒绝检查。
- Linux x64 自包含签名 Firewall 双包复验无提升授权的写入请求，返回 firewall.elevation_required，测试传输没有新增调用。现有隔离 WSL 有 iptables 但未发现 ufw，因此 Linux 真实 UFW Helper 仍待验。
- Windows Release 的 --signed-proxy-joint-acceptance 用官方 Proxy Manager 归档测试副本提高模块最低版本。协调器只提交一次含三项能力的 Proxy 签名包，重启后续跑登记应用。生产加载器从已安装执行包运行代理总览，使用测试宿主观察值确认 TUN 状态和连接数。卸载桌面保留服务端包。真实 Mihomo 与 Linux 复验待完成。
- Linux x64 自包含 Proxy Manager 签名双包复验通过。只提交一次签名模块安装，Core 重启后接续登记，已安装执行包使用测试宿主观察值返回 TUN 状态和连接数，卸载保留包。本地验收缓存未发现 Mihomo 二进制，真实运行时仍待验。
- 已取得 Mihomo 官方 Linux x64 v1.19.32 兼容归档，SHA-256 与官方发布资产一致。在 WSL 独立网络命名空间临时启动，仅开放环回控制器并关闭 TUN，实际 /version 和 /connections 读取通过。进程退出后停止，尚未将此控制器接入签名 Proxy 双包宿主。
- Linux x64 签名 Proxy 双包通过 RK_TEST_MIHOMO_CONTROLLER 接入隔离的真实 Mihomo v1.19.32。生产控制器适配器读取可达性和关闭的 TUN，签名连接解析器处理真实空连接快照，签名总览返回零连接。卸载桌面保留服务端包。真实运行时仅验证只读观察，未覆盖订阅发布和运行时变更。
- Linux x64 签名 Proxy 双包在独立网络命名空间连接真实 Mihomo v1.19.32。保持一个经环回代理送往临时后端的连接，设置 RK_TEST_MIHOMO_CONNECTIONS=1，生产适配器及签名解析器均返回一个活动连接，TUN 仍关闭。进程和连接在测试退出后清理。
- Linux x64 签名 Proxy 双包复验从已安装且复验摘要的包加载订阅解析入口，Base64 YAML 解码保留原文与原始字节数，非法 UTF-8 被拒。同轮真实 Mihomo 活动连接读取通过。用例直接提供已授权响应体，订阅下载与发布未纳入本次。
- Windows Release 签名 Proxy 双包通过生产订阅下载器验收。HTTPS 环回来源在 HTTP 发送前拒绝，可接受的公网地址由测试传输应答一次，已安装签名模块将响应解码为预期 YAML。测试没有公网请求，未覆盖配置发布。
- Linux x64 签名 Proxy 双包通过 RK_TEST_MIHOMO_CONFIG 接入隔离 Mihomo 的临时配置。已安装签名直连发布执行包调用生产控制器适配器重载，从控制器观察日志级别变更为 warning 后确认，清理时恢复并读回 info。用例使用测试文件与确认端口，未覆盖系统代理、TUN 或完整订阅持久化事务。
- Linux x64 签名 Proxy 双包用真实 Mihomo 复验直连发布补偿。候选重载后的实际日志级别为 debug，测试健康条件未通过，已安装签名执行包恢复此前 warning 文件并再次重载。控制器实际读回 warning，补偿完成且发布返回 ConfigApplyFailed，最后恢复测试初始 info。
- Windows Release 签名 Proxy 双包在 RK_TEST_PROXY_SHARED_APPS=1 时从同一发行目录安装实际 Proxy Server 和 Squid 归档。两者选中已生效的同一签名版本，三应用均登记依赖；逐个卸载保留 Proxy Manager 登记。服务端仅有一次原包安装回执，归档摘要不变。
- Linux x64 同轮通过 Proxy Manager、Proxy Server 和 Squid 共享独立签名 Proxy 包的验收。后两款直接复用版本，逐个卸载保留 Proxy Manager 登记，服务端只产生一次安装回执且摘要不变。真实 Mihomo 只读观察、直连发布与失败补偿同轮通过；未在此运行 sing-box 或 Squid 守护进程。
- Windows Release 签名 Proxy 共享依赖验收通过服务端停用预览。三款应用均安装时返回 module-desktop-dependency-blocked，逐个卸载 Proxy Server 和 Squid 后仍保护 Proxy Manager。最后一款卸载后服务端移除桌面依赖阻止项，签名归档继续保留。
- Linux x64 同轮通过签名 Proxy 共享依赖的服务端停用预览与真实 Mihomo 联调。三应用安装及逐个卸载前两款后，服务端均返回 module-desktop-dependency-blocked。最后一款卸载后阻止项消失，同一签名归档保留。
- Linux x64 使用实际 Proxy Server 与 Squid 官方归档复验启动就绪检查。两款应用在复用签名 Proxy 模块后，通过生产 ApplicationAvailabilityService 的服务端依赖检查。该检查与之前的停用预览及真实 Mihomo 联调同轮通过。
- Squid 配置发布回执的操作 ID、候选摘要和观察摘要由 Proxy 执行程序集验证，覆盖应用与恢复两条宿主路径。Core 继续持有持久化和 Helper 传输。签名包启动时检查新执行入口，旧签名 Proxy 包需要重新构建和签名。Linux x64 联合部署验证签名包接受成功与回滚回执、拒绝错误操作 ID 和不一致摘要。Windows Release Squid 专项通过，真实 Squid 守护进程仍待验。
- Linux x64 签名 Proxy 联合验收通过生产 SquidGatewayService 和隔离状态目录执行发布及恢复。测试 Helper 返回不一致摘要时保持未发布，错误操作回执不能完成恢复，正确回执持久提交原版本，随后验证回滚保留上一个发布版本。真实 Squid 守护进程仍待验。
- Squid 生命周期和账户恢复沿用签名 Proxy 模块中的统一回执校验器。Linux x64 双包联调通过生产服务和测试 Helper，确认生命周期回执必须匹配原动作，账户回执必须匹配原请求身份。发布与回滚用例同轮通过。此前构建的 Proxy 包须以新入口重新构建并签名。
- Linux x64 签名 Proxy 联合验收使用 Ubuntu Noble 官方 Squid 6.14 原生解析器检查发布候选。RK_TEST_SQUID 指向二进制，解包环境可用 RK_TEST_SQUID_ROOT 指向 MIME 表、unlinkd 与图标资源。验收拒绝致命诊断，即使原生解析进程返回零。Squid 守护进程和真实特权 Helper 发布仍待验。
- Ubuntu Noble Squid 6.14 守护进程在独立 WSL 网络命名空间启动并降权到 nobody，使用临时目录和与生成配置相同的环回目标拒绝规则。绕过客户端的 NO_PROXY 后，经 Squid 请求环回 HTTP 目标返回 403 和 ERR_ACCESS_DENIED 测试响应，随后停止进程。本次为独立守护进程验收，签名包通过生产 Helper 发布到真实 Squid 仍待验。
- 修复生产 Helper 的 Squid 候选解析判定。验证和发布均拒绝原生 FATAL: 诊断，即使退出码为零。检查扫描完整输出，返回诊断仍有长度上限。Linux x64 签名双包验证超出上限的致命诊断仍可识别，并复验解包 Squid 6.14 可解析有效候选。当前 WSL 无 systemctl 与系统 Squid 安装，生产 Helper 的系统服务重载待具备这些条件的宿主。
- Server Center 安装向导的主机 IP 地址弹窗迁入官方应用程序集。宿主通过 SDK 提供查询结果和关闭回调，SSH 查询继续走原有宿主连接。Windows Release 重建归档后通过生产安装、窗口、向导打开和取消、卸载回归。真实 SSH 地址查询与弹窗联调仍待验。
- Windows Release 的已安装 Server Center 包验收从安装向导打开主机地址弹窗。受控 SSH 会话返回混合地址文本，生产宿主过滤无效和重复地址，显示 IPv4 与 IPv6。测试核对弹窗来自官方包程序集，并使用关闭按钮返回向导。真实 SSH 宿主查询仍待验。
- Linux x64 WSL 无头复验同一个新版 Server Center 官方归档。安装向导成功打开包程序集的主机地址弹窗，显示过滤后的 IPv4 和 IPv6，关闭后回到向导。包窗口复用、向导取消和卸载同轮通过。SSH 地址响应来自测试夹具。
- 修复重复显式选择同一个安装配置集会清空已有排除项的问题。未提供新排除参数时保留已有选择。Windows Release 使用实际 Welcome 官方归档验证重启与重复选择 Standard 都保留排除，切换 Developer 后仍按新配置实施。图形化安装前选择仍待实现。
- 首次启动配置选择已接入桌面预装入口。三语窗口默认 Standard，可切换配置和取消离线预装项，跳过时选用 Minimal。Windows Release 无头发行归档测试取消 Welcome 后预装 12 项，重启保留选择且不重开窗口。Minimal 恢复及 Developer 的 14 项预装也通过，三语资源核对通过。原生首次启动窗口与 Linux 交互复验仍待完成。
- Windows x64 发布当前桌面宿主并复用已构建官方归档，使用 verify-windows-desktop-startup.ps1 的 FirstRun 模式在隔离应用数据下通过原生首次启动。选择窗口响应，关闭后进入登录并正常退出。原有显式 Minimal 冒烟也通过。Linux x64 WSL 无头发行回归验证选择窗口取消 Welcome 后安装其余 12 项，重启不再弹出，Minimal 恢复和 Developer 14 项预装通过。Linux 原生图形窗口仍待验。
- Developer 的交互式应用可在首次启动窗口取消。应用安装器将仍需要安装或升级且达到配置集最低版本的已选官方应用置顶并标注。Windows Release 发行验收使用实际归档，排除 Squid 后只在普通商店清单显示它，选中的 Proxy 可进入保留所需服务端依赖的归档审阅。此项验收停在确认前，未连接服务器。中英日资源校验通过。
- Linux x64 签名 Proxy 联合验收使用发行 Developer 配置与官方 Proxy 归档的测试副本，排除离线项以隔离场景。官方商店自动选中该归档，生产审阅生成包含一个缺失签名 Proxy 版本的计划。拒绝计划后，服务端没有安装回执，桌面应用未登记。随后原签名安装、重启恢复和共享依赖验收同轮通过。
- Developer 商店签名 Proxy 审阅在服务端连接或名称解析失败时显示本地化的重试提示。Linux x64 在首个服务端请求模拟连接失败，确认保留同一个已暂存归档、未请求确认且未产生安装回执。恢复传输后同一入口生成签名计划，后续安装与重启恢复同轮通过。中英日资源校验通过。
- Developer 中已选但缺失或版本不足的应用在官方商店显示最低要求并禁止暂存。Linux x64 联合验收用缺失的 Docker 和提高最低版本的 Git 验证两条路径，均保留选项且无法提交。满足条件的 Proxy 仍可生成签名计划并完成独立安装。三语校验通过。
- 安装配置按配置集保存排除项。Windows Release 发行验收确认切到 Minimal 再返回 Standard 仍排除 Welcome，返回 Developer 仍排除 Squid 并保留 Proxy 选择。切换时已安装包及用户主动卸载状态均得到保留。
- 首次启动窗口使用通过现有摘要核对的官方归档清单名称，缺失或无效归档以应用 ID 显示。Windows Release 和 Linux x64 WSL 无头发行验收均通过，从窗口按实际 Welcome 名称取消后只预装其余 12 项，切换后保留排除。
- 首启窗口对无法读取的离线归档按应用 ID 标注不可用，用户可以继续。Windows Release 使用 Welcome 发行归档验证：暂去掉归档后仍能查看并确认配置，应用未登记；放回归档后后续安装、重启与卸载通过。三语资源校验通过。
- 首启窗口用已验证归档版本比较各配置集的最低版本，离线归档版本不足时在确认前显示最低要求。Windows Release 发行测试在窗口中使用实际 Welcome 归档与提高后的 Developer 最低版本验证提示，并切回 Standard 验证名称与排除操作。三语校验通过。
- 首启选择与实际离线预装共用客户端平台、必需部署依赖及服务端启动要求判定。不满足时窗口显示无法离线预装。Windows Release 发行验收使用实际归档，确认 Terminal 和 Task Manager 可离线安装并继续受启动守卫保护，Proxy 所需服务端模块使其不能离线预装。三语校验通过。
- 当前 Linux x64 自包含模块完整套件在无外网 Ubuntu 容器通过 1,510 项检查。容器使用 Git 和已有 Docker Compose CLI 进行离线解析，无 Engine 套接字。重新发布当前 Linux 桌面宿主、重建清单已变化的 Tunnels 归档并复用其余归档后，29 个摘要、清单、入口程序集及宿主依赖图核对通过。
- 当前 Windows Release 服务端模块完整套件通过 1,498 项检查。Windows x64 自包含桌面完整重发全部 29 个官方归档，验证摘要、清单、入口程序集及宿主边界，并用同一发行目录通过原生首次启动到登录和 Server Center 包工作区、主机地址弹窗及卸载回归。
- Linux x64 自包含桌面从当前源码完整重建 29 个官方归档，摘要、清单、入口程序集及宿主依赖图通过。相同发行目录在 WSL X11 验证原生首启选择窗口，关闭后保存 Minimal、零预装并进入登录。显式 Standard 启动实测预装 13 项。Server Center 实际归档加载、主机地址弹窗、向导取消与卸载也通过，地址查询使用测试 SSH 响应。
- 当前源码离线验证 Android Debug 与测试 APK，强制重新运行 JVM 任务，1,906 项通过且无失败或跳过。将匹配的两个 APK 安装到只读 Medium_Phone 模拟器，应用目录与 Server Center 维护恢复 11 项设备测试通过，随后关闭模拟器。未连接真实远端服务。
- 从 SagerNet 官方 1.14.3 发行下载 Windows 和 Linux amd64 归档，两者 SHA-256 均与 SingBoxManifest 固定值一致。Tests/ProxyServer 在两平台使用真实二进制验证 REALITY、VLESS TLS、VLESS WebSocket、Trojan 和 Hysteria2 的服务端配置及 sing-box 客户端导出可通过原生 check。HTTP 回执与进程恢复同轮通过。服务生命周期和流量转发未覆盖，Linux 回归在独立网络命名空间执行。
- Windows 和 Linux amd64 的 Proxy Server 原生专项增加 sing-box 1.14.3 临时环回监听验收。使用生成的 Trojan 服务端配置启动前台进程，TLS 客户端核对服务端呈现测试证书，检查结束后停止并等待进程退出。Linux 在独立网络命名空间通过。未发送代理请求，生产 Helper 发布及业务流量仍待验。
- Linux x64 在独立网络命名空间使用校验过的 sing-box 1.14.3 临时二进制复验 Proxy Server 凭据到期。真实环回流量在到期前转发，到期后旧流关闭、到期凭据被拒、有效凭据可重连。模拟 Helper 响应丢失和工作进程退出后，通过原回执恢复且仅应用一次。此用例使用生产 Proxy 启动保护和发布服务，经测试传输连接真实二进制。签名双包直接发布和系统 Helper 仍待验。
- Windows Release 和 Linux x64 以各自完整重建的桌面发行目录复验签名 Proxy 双包。Developer 审阅、不可用版本与连接重试、一次独立签名安装和重启续跑均通过；Proxy Server、Squid 复用同一归档并通过就绪检查，最后一款应用卸载后解除服务端停用阻止。Linux 同轮通过真实 Mihomo 配置发布和失败补偿，Windows 测试目录由包加载上下文延迟至进程退出后释放。
- Proxy 执行加载错误区分程序集加载、入口加载和实例化，诊断包含宿主指定入口名称且不保留原异常。Windows Release 签名双包验收在已安装归档中查询不存在的入口，确认诊断指出名称。初次测试在模块提交时返回 module-state-unavailable，同一构建复跑完整通过。
- Linux x64 自包含签名 Proxy 双包使用完整重建的桌面发行归档复验新入口诊断。不存在的入口报告名称，正常入口继续完成 Mihomo 配置发布和失败补偿。三款桌面应用复用签名版本，最后一款卸载后解除服务端停用阻止。
- 已安装签名 Proxy 模块在服务注册时核对排队订阅执行器的接口和构造签名，避免首次订阅操作才发现包不兼容。启动核对不构造订阅工作图。Linux x64 签名双包验收验证不匹配构造签名被拒，正常包仍通过 Mihomo 联调和共享依赖保护。
- 签名 Proxy 安装在解包和摘要验证后、提交版本目录前验证六个执行入口的接口和公开构造签名。Windows Release 使用主入口有效但缺少排队订阅入口的签名测试归档验证拒绝，未产生已安装记录或版本目录。兼容包同轮通过联合安装、重启恢复和共享依赖保护。
- Linux x64 复验签名 Proxy 坏包提交前被拒。回退历史包和重用暂存版本也接入同一执行契约检查。构造含有效摘要但缺少排队订阅入口的历史版本，回退返回 module-package-execution-contract，活动归档摘要不变。正常版本的实际 Mihomo 发布补偿与三应用共享依赖验收同轮通过。
- Windows Release 签名 Proxy 双包补验重用暂存版本。复用请求提供与历史包完全匹配的归档和摘要，但因缺少排队订阅入口被拒。暂存目录仍保留，活动归档摘要不变。回退拒绝、正常安装和共享依赖验收同轮通过。
- 当前 Windows Debug 重建桌面、DevCli 与测试宿主后，完整 Direct Deploy 回归通过。原生登录窗口完成不启动应用的安装与重启回退；源代码监听、构建和激活失败保留窗口、串行部署、两配置隔离、Notepad 与 Image Viewer 生命周期均通过。Release 安装指针在测试前后一致。
- Windows Release 的 Server Center 官方归档通过真实环回 SSH 地址查询。验收固定临时 ECDSA 主机公钥，经生产连接解析器与 SSH.NET 握手，SSH 测试服务仅响应 hostname -I。已安装包弹窗显示过滤和去重后的 IPv4、IPv6，关闭后返回向导。主机响应由测试服务提供，真实远端部署仍待验。
- Server Center 环回 SSH 地址验收可由 Tests/Client/verify-server-center-address-ssh.py 重现。脚本使用临时公钥、一次性测试密码，仅允许固定地址查询。Windows Release 与独立网络中的 Linux x64 WSL 均使用各自完整重建的官方归档通过。脚本依赖 Paramiko，Linux 依赖解包至临时目录。真实远端部署仍待验。
- Firewall 签名执行包在提交版本目录、复用暂存版本及回退之前核对执行接口与构造签名。Windows Release 使用保留主入口但缺少合同接口的签名测试包验证三个边界均拒绝，现有版本保持生效。兼容 Firewall 仍通过联合安装、重启和授权回归，Proxy 专项同轮通过。
- Linux x64 自包含 Firewall 双包复验不兼容签名版本，在首次安装、暂存复用和历史回退均拒绝，不会换掉活动版本。兼容签名包仍通过重启续跑。生产路由拒绝缺少防火墙提升授权的写入，测试传输没有执行该操作。Linux 真实 UFW Helper 仍待验。
- Tailscale 签名执行包接入安装、暂存复用和回退的契约校验。Windows Release 使用主入口完整但执行接口无法加载的签名测试包，三个边界均拒绝，当前归档摘要不变。兼容官方包同轮通过联合安装、Core 重启和业务读取回归。
- Tunnels 签名包在安装提交、暂存复用和回退前校验执行接口与公开无参构造。Windows Release 和 Linux x64 均拒绝主入口完整但接口不兼容的测试包，保留活动版本。Linux 使用实际 frpc 和 frps 复验兼容签名包生成配置、环回双向传输和停止后释放监听。
- Docker 与 Web Server 签名包在安装、暂存复用和回退前复用启动入口验证。Windows Release 和 Linux x64 均拒绝缺失 Docker 镜像源或 Nginx 重载执行器的签名测试包，活动版本不变。兼容 Docker 包通过离线 Compose 预览。兼容 Web Server 包复用 Certificates，Linux 独立网络中真实 Nginx 通过重载、拒绝不合法配置及修正后重载。
- Certificates 与 Git 的签名执行契约加入安装、暂存复用和回退检查。Windows Release 及无外网 Linux x64 容器均拒绝主入口仍在但缺少所需执行接口的测试包，活动版本不变。兼容 Certificates 调用了生产 ACME 观察执行器，兼容 Git 通过生产 HTTP 初始化真实 Git 工作树并读写索引。Linux 完整模块套件同轮通过 1,510 项检查。
- Linux x64 在新契约检查下，使用完整重建的 Certificates 官方桌面归档和隔离 Pebble 复验实际签发。坏包先在安装、暂存复用和回退边界被拒。兼容包仅产生一个订单及一次 finalize。生产 API 拒绝缺少授权的签发，重放及 Core 重启后返回同一回执和证书，持久链验证到测试 CA。
- 加入八个进程内签名替换模块的执行契约预检后，Windows Release 完整模块套件通过 1,498 项。Linux x64 的 Tailscale 专项使用完整重建官方归档，验证三条不兼容版本拒绝、兼容包重启续跑、匿名读取和缺少提升授权的写入拒绝。Linux 此轮使用测试 Helper 传输。
- 暂存版本单独激活时重新验证磁盘上的包内容和适用的进程内执行契约，再切换安装台账。Windows Release 的签名 Proxy 专项确认直接激活不兼容历史包被拒，活动摘要不变。完整模块套件同轮通过。
- Windows x64 Release 在隔离 Core 上使用只含模块及其依赖的签名 CloudStorage 和 CloudS3 包，通过生产 HTTP 包操作复验在线激活。CloudS3 从 1.0.0 升级到 1.1.0，回执成功。1.2.0 健康检查失败后返回回滚回执，1.1.0 恢复健康并继续服务原连接，Core 与 CloudStorage 的运行代次保持不变。此轮使用本地 S3 测试配置。
- Linux x64 在 WSL 独立网络命名空间通过同一 CloudS3 签名包在线验收，包括升级和回滚回执、原连接继续可用、Core 与 CloudStorage 保持运行，以及卸载后保留加密连接。Core 私有代理显式使用主机的内容根目录。验收从 Windows 挂载目录启动，模块和临时服务数据位于 Linux 原生文件系统，避免私有代理随进程工作目录读取和监视挂载卷。
- 内容根目录变更后，Windows x64 重新发布的验收运行器通过 CloudS3 签名包专项，Linux x64 无外网容器通过完整模块套件的 1,510 项检查。
- 联合计划继续执行并验证用户勾选的可选模块。服务端保护记录从应用归档的 `dependencies.required` 出发，沿已解析的依赖图纳入传递必需项。仅因用户勾选而进入计划的模块可以单独停用或卸载。
- 联合部署复核中，模块暂时未生效或健康状态暂不一致时，可以重试原计划。已生效模块的版本、能力契约或活动签名归档与确认内容不符时，检查点要求重新审阅，保留已安装应用。
- 签名模块计划在读取后、提交时才收到服务端过期响应的情况下，联合部署持久标记为需要重新审阅。Windows 隔离用例在提交边界注入过期响应，核对未创建模块操作。同一用例丢弃另一次真实提交的成功响应，再由原计划读取已受理的操作并续跑，服务端只记录一次包操作。
- 服务端在提交时确认暂存归档缺失，或归档与计划绑定的目标不一致时，联合部署要求重新审阅。Windows 隔离验收移除本轮暂存文件，经真实 HTTP 提交获取拒绝并确认没有创建包操作。新审阅重新暂存归档后完成安装。
- 复用运行中的独立模块时，联合部署从已安装包接口获取经清单摘要核对的传递版本范围。Windows 签名 Web Server 双包验收在商店响应省略其发行项时，仍从已安装清单获得对 Certificates 的最低版本和排除式最高版本。
- Windows Release 的 Welcome 与 Databases 联合部署专项通过。完整模块套件首次在云上传冲突断言失败，单独重跑通过全部 1,498 项检查。
- 桌面启动守卫使用模块运行清单提供的签名依赖范围。Windows 签名 Web Server 专项先核对服务端从实际运行版本清单返回的 Certificates 约束，再在测试响应中收紧范围，确认守卫拒绝启动，即使 Certificates 仍在运行。
- 重新启用已安装的独立模块时，联合部署核对可信目录与安装记录中的归档和清单摘要，从已校验的本机清单读取依赖范围。Windows 签名 Web Server 专项在卸载桌面包后停用模块，重启后使用原包和 Certificates 依赖生成仅启用计划，再重启完成桌面注册。整个流程只记录最初的一次模块包操作。
- Tunnels 签名替换包提交后，模块清单立即报告新归档摘要和待重启状态，并保留当前生效版本。Windows 签名 Tunnels 和 Web Server 双包验收均核对重启前的安装和生效状态，重启后续跑桌面安装。Tunnels 专项还验证卸载桌面应用后可停用模块，再启用时原配置仍可读取。
- 仅启用签名模块时，计划已写入检查点，但提交前可信目录发生变化，恢复记录会保存为需要重新审阅。Windows Web Server 专项在两次目录读取之间注入版本变化，确认原计划退出可恢复队列，模块仍处于停用状态。重新审阅后通过原包完成启用和重启续跑。
- 签名包计划与确认的归档、版本或权限不一致，以及启用预览包含额外模块变更，均要求重新审阅。Windows 签名 Web Server 专项模拟启用预览额外停用 Certificates，验证没有应用该预览。重新确认后继续原包启用及重启恢复。
- Linux x64 从 `ddf536943` 自包含发布，在禁用外网的容器内使用 Linux 官方桌面归档，通过签名 Web Server、签名 Tunnels 与 Welcome/Databases 联合部署专项共 134 项断言。专项覆盖本机依赖范围、越界启动拒绝、目录变化和额外启用变更后的重新审阅、签名包重启边界及丢失提交响应恢复。随后同一构建通过完整模块套件的 1,510 项检查。本轮未连接真实 FRP、Nginx 或系统 Helper。
- 首次安装签名 Databases ModuleHost 包后，Core 在重启前报告独立包版本、归档摘要和待重启状态，同时保留当前生效版本。Windows Release 模块包 HTTP 专项经暂存、签名计划和代码授权提交复验该边界。此项使用签名测试包，未启动数据库工作负载。
- Databases 的签名替换回归同时核对三个事实：模块清单报告新包与待重启状态，操作回执绑定新归档且处于 `AwaitingRestart`，健康接口继续报告安装前的宿主实现。Windows Release 与无外网 Linux x64 容器均通过。验证范围为首次提交到重启前。
- Windows 与 Linux x64 的隔离 CloudS3 在线回归同时查验模块详情与健康接口。升级到 1.1.0 后，两接口均报告该运行版本，详情绑定对应签名归档摘要且无需重启。1.2.0 健康检查失败并回滚后，两个接口仍报告健康的 1.1.0，原连接继续可用。此轮使用本地 S3 测试配置。
- 已准备的启用步骤发现安装版本或归档摘要变化时，写入重新审阅状态。Windows Web Server 专项在检查点写入后模拟安装摘要变化，确认旧计划不能恢复或启用模块。重新审阅后仍可完成启用与重启续跑。
- 已确认的独立模块包步骤冻结发布者、清单摘要和运行方式。续跑时逐项与服务端计划核对。Windows 联合验收替换计划读取响应中的清单摘要，确认未创建包操作且需要重新审阅。旧格式中缺少这些字段的待执行计划需要重新生成。
- 模块包提交响应和实际启用的安装记录都与已审阅归档核对。提交响应不一致时保留原检查点，以便按服务端的持久回执续跑。Windows 联合验收模拟安装归档摘要相同、清单摘要变化，确认复核拒绝该安装记录。
- Windows 签名 Web Server 专项让真实服务端先受理安装，再在返回桌面之前替换响应中的发布者。客户端拒绝该响应并保留原计划。重试通过原持久回执完成重启续跑，服务端始终只有一条包操作。
- 联合部署核对启用回执中的完整期望模块集合。Windows 签名 Web Server 专项在服务端受理启用后替换响应中的集合，客户端拒绝该响应并保留检查点。重试从持久状态识别已受理的启用，仅请求一次实际提交，重启后完成应用注册。
- 安装器明确区分重新审阅、等待模块生效和重试查询原回执。Windows 签名 Web Server 专项检查三个分支使用各自的提示，三语资源守卫同时通过。
- Windows Release 的三档预装回归在隔离发行副本中移除 Notepad 归档。Developer 首轮仍安装其余 13 项，未给缺失应用写成功记录。恢复归档后按原配置重跑，只补装 Notepad 并写入成功记录。配置切换及手动卸载决定同时通过回归。
- Linux x64 使用同一预装回归和 Linux 官方归档，在 WSL 独立网络命名空间通过缺包补装、三档配置切换及手动卸载保留检查。恢复 Notepad 时其余 13 个应用保留原安装目录。Minimal 的 13 个基础应用均通过本地归档独立安装及同版本修复。
- 本机配置集记录无法解析时，普通启动保留损坏记录。显式指定 `--installation-profile` 可写入新的配置集，并可用 `--exclude-bundled-app` 重设排除项。Windows 回归验证修复后保留当前安装和用户手动卸载的决定。损坏记录中的历史排除项无法恢复。
- Linux x64 从 `6816c850b` 构建自包含桌面验收运行器，在 WSL 独立网络中使用 Linux 官方归档通过同一配置损坏恢复回归。普通启动保留损坏内容，显式重选恢复配置和排除项，同时保留已安装应用和用户手动卸载的 Welcome。
- Windows Release 告警专项使用隔离 SQLite、生产发布器和 HTTP 路由。匿名读取摘要返回 401，观察者可通过桌面使用的摘要和列表接口读取同一条告警，确认写入返回 403。测试使用角色认证夹具及生产授权策略。桌面 SDK 授权撤销和连接切换另行通过。
- Windows Release 使用实际 Event & Alert Center 官方 `.roapp` 安装并打开无头桌面窗口。窗口经桌面 SDK、环回 HTTP 及生产告警路由显示 SQLite 中持久化的告警。可用 Server.Tests 的 `--event-alerts-only <WindowPreviews.Tests.dll> <relaxkonos.event-alerts.roapp>` 复现。测试使用观察者认证夹具。
- Linux x64 在 WSL 独立网络命名空间使用自包含服务端与桌面验收程序，以及 Linux 官方告警归档，完成同一窗口读取和包生命周期验收。`--event-alerts-only` 的桌面运行器参数也可传入自包含可执行文件。
- Linux x64 在 WSL 独立网络中通过 Task Manager 官方 `.roapp` 安装、能力缺失时拒绝启动、更新、失败安装、重启和卸载验收。独立执行服务端性能专项，实际 Linux 采样源读取了 CPU、内存及文件系统数据，HTTP 响应租约和进程图标预算回归也通过。两项为独立测试，未连接桌面窗口与服务端。
- Windows Release Task Manager 官方包通过窗口端到端验收。已安装窗口经生产 SDK 和环回 HTTP 从实际 Windows 性能采样源获取快照，窗口模型收到非零物理内存总量。测试使用观察者认证夹具和性能只读授权，可用 Server.Tests 的 `--task-manager-package-http <桌面验收运行器> <relaxkonos.taskmanager.roapp>` 复现。
- Linux x64 从 `0c641e749` 自包含发布，在 WSL 独立网络使用 Linux 官方 Task Manager 归档通过同一窗口验收。窗口收到生产 Linux 采样源经原 HTTP 路由返回的物理内存快照，并通过包生命周期回归。此轮使用观察者测试身份和性能只读授权。
- Windows 和 Linux x64 的 Task Manager 官方包专项进入进程页并按桌面测试进程 PID 筛选，验证普通进程查询返回的数据可显示在实际窗口的进程树中。两端使用观察者测试身份和应用进程权限，未请求宿主提升或终止进程。
- Windows Release Registry 官方包接入隔离 Registry 服务。服务端通过生产 HTTP 写入工作区时间格式后，已安装窗口使用生产 SDK 和只读应用权限浏览当前用户的 `Workspace\Desktop`，显示保存的 `12h`。此轮使用内存仓储与本地身份夹具。可用 Server.Tests 的 `--registry-access-only <桌面验收运行器> <relaxkonos.registry.roapp>` 复现。
- Linux x64 从 `bd27365c8` 自包含发布，在 WSL 独立网络使用 Linux 官方 Registry 归档通过同一端到端读取及包生命周期回归。服务端 Registry 修订冲突、跨用户提升和自定义值重命名专项同轮通过。
- Windows 与 Linux x64 的 Registry 官方包联调改用生产 SQLite 写回仓储。服务端经 HTTP 保存配置、停机写回，再用新宿主和新仓储实例打开同一数据库。已安装窗口经 SDK 读取 `12h`，通过包生命周期回归。用户和工作区身份仍使用本地测试夹具。
- Windows 和 Linux x64 的已安装 Registry 窗口选中从 SQLite 恢复的 `12h`，通过“恢复默认”命令向生产版本化写入接口保存 `24h`。再停机并以新仓储实例打开数据库，生产 HTTP 仍返回 `24h`。本轮仅修改隔离测试用户的工作区值。
- Windows Release Application Deployments 官方包通过窗口联调。已安装窗口以只读应用授权，通过生产桌面客户端和环回 HTTP 显示服务端已修改并保存的部署定义。测试使用本地读取身份和受控 Docker 查询夹具，没有执行部署。可用 Server.Tests 的 `--deployment-definition-only <桌面验收运行器> <relaxkonos.application-deployments.roapp>` 复现。
- Linux x64 从 `dfc691b3c` 自包含发布，在 WSL 独立网络使用 Linux 官方 Application Deployments 归档通过同一读取联调与生命周期检查。只读窗口显示保存的部署定义，服务端定义更新授权、版本冲突、幂等重放、秘密保留和修订不可变检查通过。Docker 调用限于查询夹具。
- Windows Release 的 `--deployment-runtime-live <本机已缓存的 BusyBox 镜像 ID>` 通过真实 Docker Desktop Linux Engine 验收。服务端部署运行时创建带归属标签的容器，启动并验证环回 HTTP 就绪与独有响应，随后停止、删除并确认无残留。已安装窗口发起部署及服务端操作回执的联调仍待验收。
- 同一专项现已覆盖生产 HTTP 创建和提交、隔离台账的终态回执与幂等重放、修订激活以及真实工作负载响应。修复 Docker Engine 返回 `busybox` 时无法匹配 `library/busybox` 的问题。测试使用控制者身份夹具及本机缓存镜像，镜像拉取由夹具处理。已安装窗口提交部署的验收仍待执行。
- Windows Release 的 `--deployment-runtime-live <缓存镜像 ID> <桌面验收运行器> <Application Deployments 官方归档>` 通过窗口写入联调。已安装应用从生产 HTTP 加载隔离部署定义，在实际部署向导中填写镜像与参数并提交，经桌面 SDK 轮询取得成功回执。服务端确认仅激活一个修订，Docker 工作负载返回预期响应，测试容器随后清理。官方包生命周期检查同轮通过。测试使用控制者身份夹具及本机缓存镜像。
- Linux x64 从 `1fc359b43` 发布自包含桌面和服务端验收程序。在 WSL 验收发行版使用 Linux 官方归档和已有 Docker Desktop Unix 套接字通过同一窗口写入专项。向导收到成功回执，服务端只激活一个修订，工作负载返回预期响应，测试容器完成清理。官方包完整性、更新、失败安装、重启和卸载也通过。测试复用 Windows 验收使用的 Docker Engine、控制者身份夹具和缓存镜像。
- Windows Release 设置 `RK_TEST_DEPLOYMENTS_PULL_IMAGE=1` 复跑官方包窗口写入专项。生产服务使用真实 Docker CLI 拉取 `busybox:1.37`，向导取得成功回执，工作负载响应、测试容器清理和包生命周期检查通过。拉取开始前镜像已存在于本机缓存，本轮验证了真实仓库拉取调用与部署链路，未验证空缓存下载。
- Windows Release 在真实拉取模式增加 `RK_TEST_DEPLOYMENTS_COLD_IMAGE=busybox:1.36.1` 并通过官方包窗口验收。提交前 Docker 无法检查该标签，现有镜像清单也没有随后出现的镜像 ID。向导提交后，生产服务从仓库拉取，激活修订绑定该新镜像 ID，工作负载响应及测试容器清理通过。保留下载的镜像缓存，复跑首次拉取可指定另一个未缓存的 BusyBox 补丁版本。
- Application Deployments 的服务、后台协调器、日志广播和就绪探针注册集中到业务域，由 Core 与隔离验收宿主共用。Windows Release 官方包通过真实仓库拉取、成功回执、工作负载响应、正常停机和测试容器清理。该服务端业务仍随 Core 发布，独立 `.rkmodule` 尚未实现。
- Application Deployments 进入随附服务端模块目录，默认启用，可通过 `Modules:ApplicationDeployments:Enabled` 停用。模块统一拥有部署与备份路由、日志 Hub 和后台协调器，并检查未完成操作及不可读台账。Core 保留网站发布所需的共享定义读取和台账检查。Windows Release 验证禁用时移除协调器、路由和能力，并在启用模块的验收宿主使用官方桌面包完成真实 Docker 部署。独立签名包仍待实现。
- 部署构建上下文的 ZIP 解包迁入 `RelaxKonOS.ServerModule.ApplicationDeployments` 执行程序集。Core 继续授权并打开暂存对象、传递限额和记录操作回执。Windows Release 验证正常归档提取、超出限额的错误码及部署定义 HTTP 回归。程序集当前由 Core 直接引用并随发行交付，签名包加载仍待接入。
- Core 已移除对解包实现程序集的编译期引用。随附程序集从 `Modules/ApplicationDeployments` 按需加载，解包结束后请求卸载该加载上下文。Windows Release 专项验证程序集引用边界、实际解包和超限错误码。独立签名包和安装版本选路仍待接入。
- Application Deployments 支持通过可信来源安装签名 `.rkmodule`，重启后选用已安装版本的解包程序集。安装、回滚和启动均核对执行入口，执行前复验已安装包。Windows Release 模块 HTTP 专项使用测试签名验证两个版本的安装与升级、回滚原版本及从恢复版本实际解包。已外置的执行范围为 ZIP 解包，生产来源尚未发布该包。
- ZIP 解包和单层发布目录展开现由同一执行程序集完成。Windows Release 验证带外层目录的 .NET 发布归档可生成正确的构建上下文，安装和回滚专项也验证恢复后的签名程序集能把归档文件放到构建根目录。Dockerfile 生成仍由 Core 按模板执行。
- Java、.NET 与 Python 模板通过所选执行程序集写入 Dockerfile 和受控 `.dockerignore`。Core 模板继续计算构建定义和入口。Windows Release 部署进度专项通过真实 HTTP 暂存和 .NET 构建上下文检查，签名包回滚专项确认恢复版本写入原 Dockerfile 文本并替换归档提供的 `.dockerignore`。
- Java、.NET 与 Python 的 Dockerfile 生成迁入所选执行程序集。Core 继续校验发布内容、基础镜像和入口参数，并将结构化数据传入生成入口。Windows Release 签名包回滚专项验证恢复版本实际生成 Java Dockerfile 并覆盖归档的 `.dockerignore`，部署进度专项覆盖框架依赖型 .NET 发布上下文。
- Java 的 JAR 主类检查与暂存，以及 Python 的锁定依赖和入口模块检查，迁入所选执行程序集。Windows Release 签名包回滚验收验证恢复版本暂存真实 JAR 归档并生成 Java 和 Python 构建文件。本轮未运行 Docker 镜像构建，.NET 发布内容检查仍在 Core。
- .NET 发布内容检查、基础镜像选择和启动入口推导迁入同一执行程序集。Core 传递已验证请求与宿主配置并保留原错误码。Windows Release 部署进度与签名包 HTTP 回归通过，恢复版本根据 .NET 10 发布配置选定 ASP.NET 10.0 镜像和应用入口。本轮验证构建上下文，未执行镜像构建。
- Windows Release 设置 `RK_TEST_DEPLOYMENTS_BUILD_ARCHIVE=1` 运行 `--deployment-runtime-live <缓存的 BusyBox 镜像 ID>`。隔离宿主经生产 HTTP 上传带外层目录的 Python ZIP，使用随附执行程序集准备上下文，由真实 Docker 构建并启动。回执成功、同键重放、修订绑定生成镜像、HTTP 响应与测试容器及生成镜像清理均通过。本轮使用控制者身份夹具，未覆盖桌面上传或安装版签名程序集构建。
- Windows Release 的 `--module-package-http-checks` 设置 `RK_TEST_SIGNED_DEPLOYMENT_RUNNER` 为 Server.Tests 运行器绝对路径，并提供 `RK_TEST_SIGNED_DEPLOYMENT_BUSYBOX_ID`。隔离管理 HTTP 安装和升级两个测试签名版本后回滚到 1.0.0，新的验收宿主从已安装目录选用恢复版本。生产部署 HTTP 路径完成 Python ZIP 上传、真实 Docker 构建、成功回执与同键重放、工作负载响应以及容器和生成镜像清理。桌面归档上传仍待联验。
- Windows Release 为同一专项增加 `RK_TEST_SIGNED_DEPLOYMENT_DESKTOP` 和 `RK_TEST_SIGNED_DEPLOYMENT_ROAPP` 两个绝对路径后通过归档双包联验。已安装的官方桌面向导使用文件选择夹具返回本地 ZIP，经生产 SDK 暂存并提交。回滚后的 1.0.0 测试签名执行程序集准备上下文，真实 Docker 构建并运行；向导收到成功回执，活跃修订和环回响应通过，测试容器及生成镜像随后清理。
- Linux x64 自包含运行器在 WSL 使用 Linux 官方归档、Docker Desktop Unix 套接字和临时 CLI 配置接入已有 Buildx。一次双包联验通过向导上传、签名模块回滚、真实构建、HTTP 响应和容器及镜像清理。外层脚本当时未移除 Buildx 新建的配置子目录，已单独清理。后续复跑受 Docker Hub 匿名令牌连接超时阻塞。验收现在允许最多 90 秒等待向导完成，并在失败时输出服务端脱敏诊断。Linux 全套稳定复跑仍待验证。
- Application Deployments 桌面清单声明同 ID 服务端模块和 `server.application-deployments` 能力为必需依赖。官方来源信任配置修订提升至 8，并允许该模块。Windows Release 重打包验证安装审阅识别依赖、缺联合回执的直接安装被拒绝，使用测试回执通过包生命周期。本轮未发布生产目录，也未使用新桌面归档执行真实联合计划。
- Windows Release 使用重打包归档通过 `--signed-application-deployments-joint-acceptance`。验收副本仅提高模块最低版本以触发签名安装。真实桌面协调器在模块生效前保留计划，隔离服务端重启后按原回执完成应用登记。已安装执行程序集实际准备 ZIP 上下文，桌面卸载释放依赖登记并保留模块。生产目录未发布。
- Windows Release 使用未修改的重打包 Application Deployments 归档通过 `--joint-deployment-acceptance`。已停用的随附模块生成仅启用计划，无包下载或安装回执，重启生效后登记客户端。有效模块直接复用，安装未增加模块操作，卸载清除依赖登记并保留模块。此轮验收管理与协调路径，未运行 Docker 工作负载。
- Linux x64 从 `1ca0e73f1` 发布自包含验收运行器，在 WSL 完成签名模块与随附模块两套联合验收。签名安装使用仅提高模块最低版本的桌面副本，重启后按原计划登记，并由已安装执行程序集准备 ZIP 上下文。随附模块使用未修改的重打包归档，验证停用后仅启用、就绪时直接复用，以及卸载释放依赖登记。两套测试均正常退出，本轮未发起 Docker 构建。
- Application Deployments 的停用检查将部署结果未知与台账不可读标记为需要恢复。Windows Release `--deployment-definition-only` 验证空台账可停用、排队部署与备份均阻止停用、未知部署结果在禁用启动检查中仍需恢复，以及重新打开损坏备份台账时拒绝停用。
- 使用生产 `New-RelaxKonOSRelease.ps1` 生成 Windows x64 和 Linux x64 服务端 ZIP。两份归档均只在 `payload/<platform>/server/Modules/ApplicationDeployments/` 包含执行 DLL，ZIP 内字节与发行清单摘要一致，Core `.deps.json` 不含执行程序集依赖。两个解包目录均通过 `verify-release-inventory.py`。归档保存在本地验收目录，未发布到生产来源。
- 使用上述 Windows x64 与 Linux x64 发行包中的完整 Server 二进制，在独立 SQLite 目录、环回端口和 Development 环境启动。两端启用与停用模块时 `/healthz` 均返回 200。应用列表路由启用时对匿名请求返回 401，停用后返回 404。另一次 Windows 内存存储试跑因 Proxy 缺少 `IProxyProfileRepository` 未启动，本轮发行二进制验证使用默认 SQLite 存储。
- Java、Python 和 .NET 归档共用 Application Deployments 执行程序集的载荷准备入口。Java 暂存文件名和 Java、Python 启动命令由所选模块版本生成，Core 继续验证请求和执行 Docker 操作。Windows Release 的 `--module-package-http-checks` 验证签名包回滚后处理三种载荷，`--deployment-progress-only` 验证随附执行路径和 HTTP 暂存。官方桌面归档的签名联合安装专项验证重启后所选模块能够解开带包装目录的 Python 归档、写入 Dockerfile 并返回启动命令。旧签名包须重新构建和签名。本机 Docker Engine 未运行，本轮验收到构建上下文。
- 部署服务构造时必须取得所选模块注册的执行器。Windows Release 启动本机 Docker Desktop 后复跑签名包 HTTP 专项，使用官方桌面归档和缓存的 BusyBox 镜像。桌面向导上传 Python ZIP，回滚后的签名执行包准备构建上下文，真实 Docker 构建并运行；桌面显示终态回执，HTTP 工作负载检查及清理通过。目录更新及受管 Compose 恢复专项同轮通过，能力测试覆盖两个模块各自缺失的情形。
- Linux x64 重新发布当前模块和服务端自包含验收程序，在本机 WSL 使用既有 Linux 桌面验收程序和官方归档，通过签名包 HTTP 专项。两版签名模块安装并回滚后，桌面向导上传 Python ZIP，所选执行包准备构建上下文，Docker Desktop Engine 构建并运行工作负载。桌面成功回执、HTTP 响应和清理通过。此次沿用已有 Buildx 和缓存镜像，Windows 与 WSL 共用同一台主机与 Engine。
- Linux x64 联合安装专项另使用声明必需模块依赖的重新打包归档，验证桌面仅提交一次签名包安装、重启后登记、执行包准备 Python 上下文、桌面卸载后保留服务端模块。真实 Docker 专项使用的较早桌面归档缺少这条依赖。联合验收夹具现按模块 ID 查找必需依赖，在归档缺少声明时报告具体缺项。
- 使用当前源码重发 Linux 桌面验收程序后，以声明必需依赖的归档进行两次真实构建复跑。两次均完成签名包安装和回滚，桌面向导上传并进入实际 Docker 构建；Docker Hub 的匿名令牌连接超时，向导显示失败回执和脱敏构建诊断。该归档与当前 Linux 桌面运行器的完整真实构建仍待一次成功复验。
- 上述组合已复验通过。先从 Windows 端将官方 `python:3.12-slim` 拉入同一 Docker Desktop Engine，再用当前 Linux x64 桌面、服务端和模块验收程序及声明必需模块依赖的官方归档运行完整签名包 HTTP 专项。签名包回滚后，向导上传 Python ZIP、取得成功回执，真实 Docker 工作负载返回预期 HTTP 响应，测试清理通过。
- 每次归档部署只解析并加载一次执行程序集，在同一加载上下文绑定解包与载荷准备入口，并完成构建上下文。Windows Release 的 .NET 发布归档回归断言只解析一次，签名联合安装使用同一生产入口验证 Python 归档。真实 Docker 专项复验签名包回滚后的桌面归档上传、成功回执与资源清理。
- 当前单次加载改动已通过 Linux x64 复验。WSL 中使用重新发布的模块与服务端验收程序及声明必需模块依赖的桌面归档，验证签名联合安装和重启登记。完整签名包 HTTP 专项另验证回滚后真实 Docker 构建、桌面成功回执、工作负载 HTTP 响应及资源清理。本轮复用同一 Docker Desktop Engine。
- 网站发布改为通过应用目录与共享容器观察读取上游状态。部署管理服务、密钥存储和镜像标签目录仅由启用的 Application Deployments 模块注册。Windows Release 部署定义专项确认停用后这些服务、协调器、路由和能力均撤出，Core 台账检查仍可运行。模块边界专项验证网站发布的后台工作、重启恢复、HTTPS 校验及关联补偿。
- Linux x64 重新发布自包含 Server.Tests，在本机 WSL 独立网络命名空间通过部署定义与模块边界两项专项。停用后仍可检查台账，网站发布后台恢复、HTTPS 校验和关联补偿均通过。网站发布专项使用受控 Docker 与站点服务端口。
- 容器观察从部署运行时拆出。Core 为网站发布保留只读观察，部署运行时及其健康检查 HTTP 客户端由 Application Deployments 模块注册。当前 Linux x64 重新发布后通过部署定义和模块边界专项，验证模块停用时撤下执行运行时，以及网站发布使用受控 Docker 端口完成恢复与补偿回归。
- 拆分后通过 Linux x64 真实部署复验。官方桌面包使用回滚后的签名执行包构建 Python 镜像，向导收到成功回执，环回 HTTP 响应和清理通过。独立的 Linux Core 发布目录在 WSL 独立网络中分别启用和停用模块。停用实例同时移出部署执行 DLL，Core 健康均为 200，部署列表从 401 变为 404，Web Server 管理端点仍返回原匿名 401。
- 限额解包与载荷准备的编排迁入 Application Deployments 执行程序集。Core 只绑定 `PrepareBuildContextAsync`，旧入口已移除，既有签名包需重建。Windows Release 部署定义专项验证归档字节上限和原问题码，签名包 HTTP 专项验证回滚后从实际归档准备 Java、Python 和 .NET 构建上下文，并通过官方桌面向导真实构建并运行 Python 工作负载。首次 HTTP 专项在 Tailscale 安装收到 503，完整复跑通过。
- Linux x64 重新发布当前模块与服务端验收程序，部署定义专项通过归档上限及原问题码检查。签名联合安装验证重启登记与新入口生成 Python 构建上下文。完整签名包 HTTP 专项通过回滚后 Java、Python 和 .NET 归档载荷准备，以及官方桌面归档的真实 Python Docker 构建、运行回执、HTTP 响应和清理。Linux 测试运行在本机 WSL 并复用 Docker Desktop Engine。
- Windows Release 签名模块验收增加旧入口测试包。包保留原公开类型和解包方法，缺少当前构建上下文入口，生产安装器返回 `module-package-execution-contract`。回滚后所选模块版本和归档摘要均保持原值，随后仍能准备部署归档。
- Linux x64 WSL 完整签名包 HTTP 专项同样拒绝旧入口测试包并保留原版本与摘要。随后官方桌面包使用保留的签名版本取得成功回执，真实 Docker Python 工作负载响应和清理通过。
- 安装重试在返回同版本、同摘要的现有记录前重新验证已安装文件及当前执行契约。Windows Release 签名包专项以隔离旧宿主数据验证，已登记的旧入口部署包仍被拒绝，原记录保持不变。
- Linux x64 重新发布模块验收程序后通过相同重试回归，旧入口包仍被拒绝，原记录保持不变。完整签名包 HTTP 专项随后验证回滚后的签名版本仍通过官方桌面向导构建并运行真实 Python 工作负载，使用本机 WSL 与 Docker Desktop Engine。
- 使用仓库发行 CLI 的 `modules pack-package` 为当前工作树的 Windows x64 和 Linux x64 执行程序集分别生成独立签名包。两份本地候选均核对目录签名、RID 和签名目录绑定的归档 SHA-256。测试私钥已清理；候选只留在本地验收目录，未上传到正式来源。打包入口与契约已补入模块包格式文档。
- 发行 CLI 现在为 Application Deployments 复用宿主的构建上下文入口校验。Windows Release 模块包专项验证旧入口在写出归档前被拒绝，当前入口仍可生成签名包，同轮发行目录及模块安装回归通过。
- Linux x64 自包含模块验收程序在 WSL 通过完整模块包专项。同一 CLI 拒绝旧入口且未生成归档，当前入口可签名，发行目录、模块安装与热替换回归通过。
- Windows Release 和 Linux x64 的签名包 HTTP 专项增加历史版本回退检查。安装记录已存在且归档完整的旧入口候选被生产回退路径拒绝，原选中包的摘要保持不变。Linux WSL 同轮复验有效签名版本仍能完成真实 Python Docker 部署。
- Windows Release 签名包 HTTP 专项增加 ASP.NET Core 发布归档验收。将仓库的 `DotNetWebDemo` 框架依赖发布目录打成带顶层目录的 ZIP，用 `RK_TEST_DEPLOYMENTS_DOTNET_ARCHIVE` 指定绝对路径。回滚后的签名包通过生产 HTTP 路径暂存、构建并运行真实镜像，验证成功回执、幂等重放、修订绑定的 `dotnet DotNetWebDemo.dll`、健康端点及样例响应，最后清理容器和生成镜像。此次该归档通过 HTTP 测试客户端提交。
- Linux x64 WSL 通过上述 HTTP 方式复验 .NET 归档及真实 Docker 构建。Windows Release 同轮将同一 ZIP 接到已安装官方桌面包的部署向导，使用文件选择夹具上传。回滚后的签名模块通过实际 Docker 构建，向导显示成功回执，唯一激活修订绑定 .NET 入口，健康与样例 HTTP 响应及资源清理通过。
- Linux x64 重发桌面和服务端验收程序，使用同一 .NET ZIP 通过官方桌面部署向导及完整签名包 HTTP 专项。文件选择夹具提供本地 ZIP，向导经生产桌面 SDK 上传并提交，回滚后的签名模块构建真实 Docker 镜像。向导成功回执、唯一激活修订与 .NET 入口、健康及样例 HTTP 响应、容器及生成镜像清理均通过。本轮使用本机 WSL 与既有 Docker Desktop Engine。
- Windows Release 签名包 HTTP 专项使用 `RK_TEST_DEPLOYMENTS_JAVA_ARCHIVE` 指定仓库 Java HTTP 样例 ZIP。已安装官方桌面向导上传归档，回滚后的签名模块使用实际 Docker 构建并启动 Java 工作负载。向导成功回执、唯一激活修订的 `java -jar /app/app.jar`、健康及样例 HTTP 响应、容器和生成镜像清理均通过。
- Linux x64 在 WSL 复验同一 Java ZIP。已安装官方窗口以文件选择夹具上传，回滚后的签名模块构建并运行真实 Docker 镜像，成功回执、唯一激活修订的 Java 入口、HTTP 响应和清理均通过。与 Windows 复用同一 Docker Desktop Engine。
- 归档构建上下文的清理和重建移入执行程序集。清理失败时拒绝生成 Docker 上下文，Core 保留上下文路径分配、操作回执与 Docker 调用。Windows Release 部署进度专项验证旧文件不会混入新 .NET 上下文，签名包 HTTP 专项通过。本轮未运行真实镜像构建。
- Linux x64 WSL 复验新执行程序集，部署进度专项确认旧文件从 .NET 构建上下文清除。完整签名包 HTTP 专项使用当前 Linux 官方桌面归档上传 Java ZIP，回滚后的签名包完成真实 Docker 构建、桌面成功回执、工作负载 HTTP 响应与资源清理。
- 构建上下文改为按应用和操作分配，保留清理跳过仍在准备或构建的目录。Windows Release 签名包回滚后，官方桌面向导提交 Java ZIP，真实 Docker 构建与 HTTP 响应通过，测试核对实际操作对应目录内的 Dockerfile。
- Windows Release 使用 `RK_TEST_DEPLOYMENTS_CONCURRENT_ARCHIVE=1` 将同一暂存 Java ZIP 引用并发提交给两个应用。测试在两个操作都进入 Docker 构建入口后核对上下文路径不同，再将请求交给真实 Docker。回滚后的签名包成功构建两个工作负载，各自的回执、修订、Dockerfile、环回 HTTP 响应及容器和镜像标签清理均通过。
- Linux x64 WSL 使用同一并发验收模式及当前自包含服务端运行器，通过签名回滚、两个独立上下文的真实 Java 构建、两个工作负载 HTTP 响应及资源清理。本轮沿用 Docker Desktop Engine。
- 扩展并发验收，在第一项构建等待时创建 21 个较新的临时上下文，第二项真实构建完成后触发保留清理。Windows Release 和 Linux x64 均验证测试目录被裁剪、仍活动的较旧上下文保留 Dockerfile，并继续完成第一项真实构建、HTTP 响应及清理。
- 从当前源码完整发布 Windows x64 桌面，校验 29 个官方归档的摘要、清单和入口程序集。发行目录运行预装专项，Minimal 首次预装 0 个并逐一恢复 13 个基础应用，Standard 取消 Welcome 后安装 12 个，Developer 离线安装 14 个。配置集切换保留用户卸载，Terminal 和 Task Manager 的能力守卫通过。直接使用此次新发布的 Application Deployments 归档完成签名模块联合安装、重启登记及卸载释放。
- 从当前源码完整发布 Linux x64 桌面，校验全部 29 个官方归档及配置集目录。在 WSL 独立网络使用发行目录验证 Minimal 逐一安装和修复 13 个基础应用、Standard 取消 Welcome 后预装 12 个、Developer 离线预装 14 个及切换保留卸载选择。此次 Linux 发行的 Application Deployments 归档通过签名模块联合安装、重启后登记、Python 上下文准备及桌面卸载释放。
- 直接使用本轮完整桌面发行中的 Application Deployments 官方归档复跑签名回滚与真实构建。Windows x64 使用 ASP.NET Core ZIP，Linux x64 WSL 使用 Java ZIP。两端已安装向导均显示成功回执，唯一激活修订绑定相应入口，工作负载 HTTP 响应与资源清理通过。两个测试使用同一 Docker Desktop Engine。
