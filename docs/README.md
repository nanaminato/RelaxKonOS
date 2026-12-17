# RelaxKonOS 项目与文档索引

RelaxKonOS 在客户端本地渲染界面，通过共享协议与服务端同步状态并执行操作。模块边界、依赖方向和运行模型见[架构设计](architecture/RelaxKonOS.Architecture.md)。

```mermaid
flowchart LR
    Desktop["Avalonia 桌面端\n(Client / Applications)"] <-- "Protocol\n(REST + SignalR)" --> Server["RelaxKonOS.Server\n(Core 宿主)"]
    Android["Android 手机/平板\n(Client.Android)"] <-- "Protocol" --> Server
    Server --> InProc["进程内官方模块\n(ServerModules)"]
    Server --> ModHost["独立 ModuleHost\n(v2 隔离模块)"]
    Server -- "受控 IPC" --> Helper["PrivilegedHelper\n(root / 管理员边界)"]
    Server --> Guardian["Guardian.Agent\n(独立工作负载守护)"]
```

## 从哪里开始

| 任务 | 入口 |
| --- | --- |
| 理解整体架构与通信契约 | [架构设计](architecture/RelaxKonOS.Architecture.md) · [REST 与 SignalR 契约](architecture/RelaxKonOS.Protocol.md) |
| 构建、调试和验证 .NET 项目 | [开发调试指南](development/RelaxKonOS.Develop.md) · [本地调试](development/RelaxKonOS.LocalDebugging.md) |
| 部署服务端或分发客户端 | [部署指南](../deployment/README.md) · [客户端分发](../deployment/ClientDistribution.md) · [桌面应用分发](platform/RelaxKonOS.DesktopApplicationDistribution.Design.md) |
| 查看内置应用无状态化、原生观察与卸载解耦规范 | [内置应用无状态化与独立运行规范](platform/RelaxKonOS.StatelessApplications.Design.md) |
| 规划受限网络中的应用安装与模块更新 | [桌面应用与服务端模块离线分发设计](platform/RelaxKonOS.OfflineSoftwareBundle.Design.md) |
| 修改桌面外壳、设置、主题或本地化 | [桌面端文档](desktop/README.md) · [现代界面设计](desktop/RelaxKonOS.ModernUI.Design.md) |
| 修改 Android 客户端 | [Android 工程文档](../Client/RelaxKonOS.Client.Android/docs/README.md) · [移动端入口](mobile/README.md) |
| 开发桌面应用包 | [开发者模式](development/RelaxKonOS.DeveloperMode.md) · [内置应用规范](development/RelaxKonOS.BuiltInApplication.Conventions.md) · [示例](../examples/) |
| 查看待办、验收缺口或应用提案 | [待办与当前缺口](../TODO.md) · [专项测试登记](testing/) · [应用提案](application-ideas/README.md) |

## 代码地图

.NET 项目的解决方案入口为根目录的 [RelaxKonOS.sln](../RelaxKonOS.sln)。专项验证入口见[开发调试指南](development/RelaxKonOS.Develop.md)，Android 构建入口见[Android 工程文档](../Client/RelaxKonOS.Client.Android/docs/README.md)。

| 位置 | 职责 |
| --- | --- |
| [Client/](../Client/) | Avalonia 桌面外壳与内置应用、桌面启动项目、Android 工程 |
| [Framework/](../Framework/) | 基础类型、Shell 契约、窗口管理、UI、应用 SDK 与运行时 |
| [Shared/](../Shared/) | 客户端与服务端协议、受管运行时、服务端模块契约和打包 |
| [RelaxKonOS.Server/](../RelaxKonOS.Server/) | ASP.NET Core 宿主、认证、工作区及服务端能力 |
| [ServerModules/](../ServerModules/) · [RelaxKonOS.ServerModuleHost/](../RelaxKonOS.ServerModuleHost/) | 服务端功能模块及独立模块宿主 |
| [RelaxKonOS.PrivilegedHelper/](../RelaxKonOS.PrivilegedHelper/) · [RelaxKonOS.Guardian.Agent/](../RelaxKonOS.Guardian.Agent/) | 受限宿主特权操作与独立工作负载守护 |
| [Tests/](../Tests/) · [RelaxKonOS.Server.Tests/](../Tests/Server/RelaxKonOS.Server.Tests/) | 按领域划分的专项验证与服务端综合验证 |
| [Tools/](../Tools/) · [deployment/](../deployment/) · [examples/](../examples/) | 开发工具、构建发布与安装脚本、应用和部署示例 |

## 按领域查找

| 领域 | 主要入口 |
| --- | --- |
| [架构与协议](architecture/) | [架构设计](architecture/RelaxKonOS.Architecture.md) · [协议](architecture/RelaxKonOS.Protocol.md) · [Workspace](architecture/RelaxKonOS.Workspace.md) · [应用激活](architecture/RelaxKonOS.ApplicationActivation.md) · [虚拟系统盘契约](architecture/RelaxKonOS.VirtualSystemDrive.Contracts.md) · [桌面宿主保留职责](architecture/RelaxKonOS.DesktopHostResponsibilities.md) |
| 服务端模块 | [模块边界设计](architecture/RelaxKonOS.ServerModuleBoundaries.Design.md) · [模块分发与在线生命周期](architecture/RelaxKonOS.ServerModuleDistribution.Design.md) · [模块包格式](architecture/RelaxKonOS.ServerModulePackage.Format.md) · [模块提权 Broker](architecture/RelaxKonOS.ServerModulePrivilegeBroker.Design.md) |
| [平台能力](platform/) | [认证](platform/RelaxKonOS.Authentication.md) · [登录](platform/RelaxKonOS.Login.md) · [登录别名](platform/RelaxKonOS.AliasLogin.Goal.md) · [安全](platform/RelaxKonOS.Security.md) · [存储](platform/RelaxKonOS.Storage.md) · [权限模型](platform/RelaxKonOS.PermissionModel.Refactor.md) |
| 组件与安装 | [组件中心](platform/RelaxKonOS.ComponentCenter.Design.md) · [声明式组件目录](platform/RelaxKonOS.ComponentCatalog.Design.md) · [受管运行时](platform/RelaxKonOS.ManagedRuntimes.Design.md) · [任务编排](platform/RelaxKonOS.TaskOrchestration.Design.md) · [容器应用](platform/RelaxKonOS.ContainerApplications.Design.md) |
| [内置应用](applications/) | [文件管理器](applications/RelaxKonOS.Explorer.md) · [终端](applications/RelaxKonOS.Terminal.md) · [项目编辑器](applications/RelaxKonOS.GitEditor.Specification.md) · [注册表](applications/RelaxKonOS.RegistryApp.md) · [FRP](applications/RelaxKonOS.FRP_Integration.Implementation.md) · [Docker 管理器](applications/RelaxKonOS.DockerManager.md) · [数据库引擎管理](applications/RelaxKonOS.DatabaseManager.Design.md) · [代理管理器](applications/RelaxKonOS.ProxyManager.Design.md) · [Tailscale](applications/RelaxKonOS.Tailscale.Design.md) · [代理运维](proxy/) |
| [宿主服务](services/) | [进程监督](services/ServerProcessSupervision.md) · [安装服务](services/RelaxKonOS.InstallationServices.Goal.md) · [用户模式服务端](services/RelaxKonOS.UserModeServer.Goal.md) · [文件服务规格](services/file-services/RelaxKonOS.FileServices.Specification.md) |
| [开发规范](development/) | [开发调试](development/RelaxKonOS.Develop.md) · [开发者模式](development/RelaxKonOS.DeveloperMode.md) · [内置应用规范](development/RelaxKonOS.BuiltInApplication.Conventions.md) · [应用兼容性](development/RelaxKonOS.ApplicationCompatibility.md) · [代码库优化](architecture/RelaxKonOS.CodebaseOptimization.Design.md) |

## 文档维护约定

- **以当前实现为准**：已实现功能直接维护为当前规范与契约，不保留阶段编号、逐日流水账或实机测试日志（演进历史由 Git 保存）。
- **优先图表表达**：架构分层、状态机、生命周期与跨进程调用优先使用嵌入 Markdown 的 Mermaid 图表说明。
- **单一文档归属**：Android 专属规范由 [Android 文档目录](../Client/RelaxKonOS.Client.Android/docs/)独立维护，仓库级 `docs/` 不重复维护副本。
