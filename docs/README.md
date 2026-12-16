# RelaxKonOS 项目与文档索引

RelaxKonOS 在客户端本地渲染界面，通过共享协议与服务端同步状态并执行操作。模块边界、依赖方向和运行模型见[架构设计](architecture/RelaxKonOS.Architecture.md)。

## 从哪里开始

| 任务 | 入口 |
| --- | --- |
| 构建、调试和验证 .NET 项目 | [开发调试指南](development/RelaxKonOS.Develop.md) · [本地调试](development/RelaxKonOS.LocalDebugging.md) |
| 部署服务端或分发客户端 | [部署指南](../deployment/README.md) · [客户端分发](../deployment/ClientDistribution.md) |
| 查看桌面首装应用与体积目标 | [桌面内置应用与首装分发设计](platform/RelaxKonOS.DesktopApplicationDistribution.Design.md) |
| 规划内置应用无状态化、独立运行与卸载重装验收 | [内置应用无状态化与独立运行设计](platform/RelaxKonOS.StatelessApplications.Design.md) |
| 核对内置应用的存储位置、读写方和卸载影响 | [P0 状态清单与卸载基线](platform/RelaxKonOS.StatelessApplications.P0.md) |
| 实施授权发现、修订校验与只读卸载预览 | [P1 公共边界实施方案](platform/RelaxKonOS.StatelessApplications.P1.md) |
| 准备四种安装模式的保留数据重装与只读测试 | [P1-01 基线与测试夹具](platform/RelaxKonOS.StatelessApplications.P1-01.md) |
| 设计授权范围内的观察结果、动作限制和请求失效 | [P1-02 公共观察结果与权限边界](platform/RelaxKonOS.StatelessApplications.P1-02.md) |
| 将组件中心接入公共观察结果与逐产品授权 | [P1-03 组件中心接入设计](platform/RelaxKonOS.StatelessApplications.P1-03.md) |
| 规划文件条件写入、冲突恢复与会话隔离 | [P1-04 文件与会话实施设计](platform/RelaxKonOS.StatelessApplications.P1-04.md) |
| 隔离注册表、个人设置、应用包索引和首次引导状态 | [P1-05 平台状态隔离设计](platform/RelaxKonOS.StatelessApplications.P1-05.md) |
| 设计服务器中心的四模式卸载影响预览 | [P1-06 只读卸载影响预览](platform/RelaxKonOS.StatelessApplications.P1-06.md) |
| 执行 P1 集成验收并核对 P2 试点条件 | [P1-07 集成测试与验收方案](platform/RelaxKonOS.StatelessApplications.P1-07.md) |
| 规划 Git、Nginx、SMB 的原生资源管理改造 | [P2 三个试点实施方案](platform/RelaxKonOS.StatelessApplications.P2.md) |
| 设计 Git 工作树直接打开、独立收藏与并发保护 | [P2-01 Git 工作树与登记解耦](platform/RelaxKonOS.StatelessApplications.P2-01.md) |
| 设计 Nginx 原生配置探测、局部编辑与发布恢复 | [P2-02 Nginx 原生配置发现与管理解耦](platform/RelaxKonOS.StatelessApplications.P2-02.md) |
| 设计 SMB 原生共享探测、权限分离与卸载保护 | [P2-03 SMB 原生共享与管理权限分离](platform/RelaxKonOS.StatelessApplications.P2-03.md) |
| 执行 Git、Nginx、SMB 集成验收并核对 P3 准入条件 | [P2-04 集成测试与验收方案](platform/RelaxKonOS.StatelessApplications.P2-04.md) |
| 规划 Docker、Firewall、Tailscale、Squid、Tunnels 和 Databases 的原生管理改造 | [P3 原生管理推广实施方案](platform/RelaxKonOS.StatelessApplications.P3.md) |
| 核对无状态化代码接入范围、测试结果与验收缺口 | [内置应用无状态化实施记录](platform/RelaxKonOS.StatelessApplications.Progress.md) |
| 规划受限网络中的应用安装与模块更新 | [桌面应用与服务端模块离线分发设计](platform/RelaxKonOS.OfflineSoftwareBundle.Design.md) |
| 修改桌面外壳、设置、主题或本地化 | [桌面端文档](desktop/README.md) |
| 查看 OS 外壳与内置应用的现代界面方案 | [现代界面设计](desktop/RelaxKonOS.ModernUI.Design.md) |
| 修改 Android 客户端 | [Android 工程文档](../Client/RelaxKonOS.Client.Android/docs/README.md) |
| 开发桌面应用包 | [开发者模式](development/RelaxKonOS.DeveloperMode.md) · [内置应用规范](development/RelaxKonOS.BuiltInApplication.Conventions.md) · [示例](../examples/) |
| 查看功能验收或待办 | [专项验收](testing/) · [待办](../TODO.md) · [应用提案](application-ideas/README.md) |

## 代码地图

.NET 项目的解决方案入口为根目录的 [RelaxKonOS.sln](../RelaxKonOS.sln)。专项验证入口见开发调试指南，Android 构建入口见 Android 工程文档。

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
| [架构与协议](architecture/) | [REST 与 SignalR 契约](architecture/RelaxKonOS.Protocol.md) · [Workspace](architecture/RelaxKonOS.Workspace.md) · [应用激活](architecture/RelaxKonOS.ApplicationActivation.md) · [虚拟系统盘契约](architecture/RelaxKonOS.VirtualSystemDrive.Contracts.md) · [桌面宿主保留职责](architecture/RelaxKonOS.DesktopHostResponsibilities.md) |
| 服务端模块 | [模块边界设计](architecture/RelaxKonOS.ServerModuleBoundaries.Design.md) · [进度与实机证据](architecture/RelaxKonOS.ServerModuleBoundaries.Progress.md) · [模块分发](architecture/RelaxKonOS.ServerModuleDistribution.Design.md) |
| [平台能力](platform/) | [认证](platform/RelaxKonOS.Authentication.md) · [登录](platform/RelaxKonOS.Login.md) · [登录别名设计](platform/RelaxKonOS.AliasLogin.Goal.md) · [安全](platform/RelaxKonOS.Security.md) · [存储](platform/RelaxKonOS.Storage.md) |
| 组件与安装 | [组件中心进度](platform/RelaxKonOS.ComponentCenter.Progress.md) · [受管运行时设计与补齐清单](platform/RelaxKonOS.ManagedRuntimes.Design.md) · [任务编排](platform/RelaxKonOS.TaskOrchestration.Design.md) · [容器应用进度](platform/RelaxKonOS.ContainerApplications.Progress.md) |
| [内置应用](applications/) | [文件管理器](applications/RelaxKonOS.Explorer.md) · [终端](applications/RelaxKonOS.Terminal.md) · [项目编辑器](applications/RelaxKonOS.GitEditor.Specification.md) · [注册表](applications/RelaxKonOS.RegistryApp.md) · [FRP](applications/RelaxKonOS.FRP_Integration.Implementation.md) · [Docker 管理器](applications/RelaxKonOS.DockerManager.md) · [数据库引擎管理设计](applications/RelaxKonOS.DatabaseManager.Design.md) · [PostgreSQL 补丁维护与数据生命周期](applications/RelaxKonOS.DatabaseManager.PostgreSql.DB06.md) · [PostgreSQL 自动备份与保留策略](applications/RelaxKonOS.DatabaseManager.PostgreSql.DB07.md) · [PostgreSQL 主版本迁移](applications/RelaxKonOS.DatabaseManager.PostgreSql.DB07B.md) · [Tailscale 管理器](applications/RelaxKonOS.Tailscale.Design.md) · [代理运维](proxy/) |
| [宿主服务](services/) | [进程监督](services/ServerProcessSupervision.md) · [安装服务进度](services/RelaxKonOS.InstallationServices.Progress.md) · [用户模式进度](services/RelaxKonOS.UserModeServer.Progress.md) · [文件服务规格](services/file-services/RelaxKonOS.FileServices.Specification.md) |
| [开发规范与记录](development/) | [应用兼容性](development/RelaxKonOS.ApplicationCompatibility.md) · [代码库优化计划](architecture/RelaxKonOS.CodebaseOptimization.Design.md) · [阶段性优化与验收](development/RelaxKonOS.Optimization.Progress.md) |

查当前行为和接口时，从规范和协议入手。带有 Goal、Design 或 Plan 的文档可能包含拟议行为，实机结果及环境限制见 Progress 或验收记录。Android 专属内容由 [Android 文档目录](../Client/RelaxKonOS.Client.Android/docs/)维护，[移动端入口](mobile/README.md)提供跨仓库导航。
