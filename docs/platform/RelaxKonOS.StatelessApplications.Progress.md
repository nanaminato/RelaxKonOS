# 内置应用无状态化实施记录

## P5 · 卸载解耦、五维独立选择与强制阻断执行器

- **可审阅卸载计划与强制阻断执行器**：新增 [UninstallDecouplingContracts](../../Shared/RelaxKonOS.Protocol/Stateless/UninstallDecouplingContracts.cs) 与 [UninstallPlanCoordinator](../../RelaxKonOS.Server/Stateless/UninstallPlanCoordinator.cs)，按平台程序、平台数据、独立执行器、显式第三方组件、显式确认业务数据五维独立选择生成带修订绑定的卸载计划；清空平台数据不再隐式选中任何第三方组件。完整落地 5.1 节四类强制阻断（保留任务依赖平台二进制/Helper、平台独占密钥/嵌套保留目录/未核对事务阻断删数据、来源不明/共享依赖/状态不可读阻断删组件、缺逐项确认/共享引用/目标漂移/回执不完整阻断销毁业务数据）及严格失败即停执行顺序（冻结写入 → 复核修订 → 核验保留独立性 → 显式组件与回执校验 → 显式业务数据 → 平台程序 → 平台数据），失败后保留恢复材料并区分 `Completed`/`Failed`/`NotExecuted`，重试先核对前次回执。
- **Linux/Windows 卸载脚本与启动器解耦**：更新 [uninstall-relaxkonos.sh](../../deployment/bootstrap/uninstall-relaxkonos.sh)、[Uninstall-RelaxKonOS.ps1](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1)、[request.inc.sh](../../deployment/launcher/src/linux/request.inc.sh)、[request.inc.ps1](../../deployment/launcher/src/windows/request.inc.ps1) 并重新生成 `relaxkonos-deploy.sh` 与 `RelaxKonOS-Deploy.ps1`：移除 `--remove-data`/`-RemoveData` 自动隐式全选 `smb,nginx,frp,mihomo` 以及“删数据必须全选四组件”的耦合限制；新增 `--keep-guardian`/`-KeepGuardian` 支持保留独立 Guardian Agent，并在保留 Guardian 仍指向待删 `INSTALL_ROOT` 时以 `exit 66` 阻断；在执行破坏性清理前新增未决事务日志与嵌套保留目录（`managed-mihomo`、`databases`）安全阻断，并清理两份脚本中重复的回执校验块。
- **服务器中心与只读预览同步解耦**：更新 [ServerDeploymentRequests](../../Shared/RelaxKonOS.Protocol/ServerCenter/ServerDeploymentRequests.cs)、[ServerCenterViewModel](../../Client/RelaxKonOS.Client/ViewModels/ServerCenter/ServerCenterViewModel.cs)、[UninstallSelection](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/UninstallSelection.cs) 与 [UninstallRules](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/UninstallRules.cs)（刷新解耦后启动器与引擎 SHA-256 摘要），移除勾选删除平台数据时强制联动四个组件复选框的行为。

Windows 上验证通过：`RelaxKonOS.Server.Tests --p5-uninstall-only`（[P5UninstallDecouplingChecks](../../Tests/Server/RelaxKonOS.Server.Tests/P5UninstallDecouplingChecks.cs)）、`RelaxKonOS.ServerCenter.Tests`（含 128 组解耦选择、影响评估与启动器/引擎摘要校验）、`Tests/Deployment/selective_uninstall_validation_checks.py`（4/4）以及 `bash -n` 与 PowerShell AST 语法校验。

Linux 实机全链路验收通过（Ubuntu 26.04 LTS x86_64，使用当前代码打包的 `0.3.0-dev.p5accept-linux-x64-server.zip`）：
- **破坏前阻断（3/3 命中 `exit 66`，零服务被停）**：① `--keep-guardian` 检出 `ExecStart` 位于 `/opt/relaxkonos` 阻断；② 临时未决事务 `pending-transaction.json` 阻断 `--remove-data`；③ 实机嵌套目录 `/var/lib/relaxkonos/managed-mihomo` 在未显式选择 `mihomo` 时阻断 `--remove-data`。
- **实机暴露并当场修复的两项生产缺陷**：① [uninstall-relaxkonos.sh](../../deployment/bootstrap/uninstall-relaxkonos.sh) 与 [Uninstall-RelaxKonOS.ps1](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1) 在保留数据卸载重写 `install-state.json` 时丢失 `guardianEnabled` 与 `autoStart`，导致 T05 重装报 `Installation record lacks Guardian selection`，已同步修复并刷新 [UninstallRules](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/UninstallRules.cs) 摘要；② [StorageStartup](../../RelaxKonOS.Server/Startup/StorageStartup.cs) 未将 `DataProtectionSecretStore` 注册为具体服务类型，导致 `MapFrpcPublication()` 生产启动时因参数推断为 Body 异常，已补齐 scoped 注册。
- **T05 保留数据卸载 → 重装完整闭环**：真实执行保留数据卸载后重装两次均返回 `exit 0` 并通过 60 秒健康检查，原 `installationId` 与 `guardianEnabled=true` / `autoStart=true` 完整保留，无重复服务，`/var/lib/relaxkonos/deployment/server.env`、`/etc/relaxkonos/proxy`、`/var/lib/relaxkonos-components/frp` 完好，`nginx`（本机 HTTP `200`）、`squid`、`mysql`、`docker` 全程 `active`。
- **T04 停服独立性**：停止 `relaxkonos-server.service` 期间，`relaxkonos-guardian`、`relaxkonos-privileged-helper`、`nginx`（HTTP `200`）、`squid`、`mysql`、`docker` 全部保持 `active`，恢复启动后服务正常。
- **T06 解耦清数据 + 全新重装**：将嵌套目录 `/var/lib/relaxkonos/managed-mihomo` 迁出清理根后，执行 `uninstall-relaxkonos.sh --remove-data --non-interactive`（不传任何 `--remove-components`）返回 `exit 0`，`/opt/relaxkonos` 与 `/var/lib/relaxkonos` 已清除，`/etc/relaxkonos/proxy`、`/var/lib/relaxkonos-components/frp` 与 `nginx`（HTTP `200`）/`squid`/`mysql`/`docker` 全程保持 `active`；随后全新安装通过健康检查并生成全新 `installationId`（未导入旧库）。

## P4 · 独立业务状态、持续任务交接与 C01–C08 领域边界

- **持续任务交接与去重**：[ContinuousExecutionContracts](../../Shared/RelaxKonOS.Protocol/Stateless/ContinuousExecutionContracts.cs)、[ContinuousTaskHandoffCoordinator](../../RelaxKonOS.Server/Stateless/ContinuousTaskHandoffCoordinator.cs) 与 [ContinuousExecutionEndpoints](../../RelaxKonOS.Server/Endpoints/ContinuousExecutionEndpoints.cs) 实现五步交接状态机（冻结旧调度 → 核对上批完成 → 核对新执行者权限与依赖 → 激活新执行者 → 核对下次触发；激活失败回退旧执行者），基于 SQLite `(TaskId, SlotUtc)` 唯一主键保证单执行者去重，并禁止将安全强制任务（如 `ProxyCredentialExpiry`）降级为 `ConfirmedPaused`。
- **独立加密导出与恢复**：[EncryptedBusinessStateVault](../../RelaxKonOS.Server/Stateless/EncryptedBusinessStateVault.cs) 使用独立 32 字节恢复密钥与域隔离 AES-GCM AAD 实现业务状态导出与恢复，密钥错误显式返回 `KeyUnavailable`（不伪造新密钥），并强制单调撤销水位（`RevocationWatermark`），确保旧备份绝不复活已撤销凭据。
- **C01–C08 领域边界**：[P4DomainBoundaries](../../RelaxKonOS.Server/Stateless/P4DomainBoundaries.cs) 落地 ProcessGuardian 独占执行权校验（C05）、ComponentCenter 安装收据 HMAC 校验与缺收据/伪造收据降级及双版本回滚（C06）、Certificates 公钥只读与多站点共享证书删防（C03+B06）、外部 Mihomo 不虚构订阅与 ProxyServer 跨停服到期/撤销执行及卸载阻断（C01/C02）、ApplicationDeployments 无索引目录重建与纯外部进程禁回滚/删防（C04+B02/B06）、Browser 关闭历史零落盘与书签导入净化（C07）及 EventAlerts 空库基线防历史风暴与去重静默（C08）。

Windows 上 `RelaxKonOS.Server.Tests --observations-only` 通过（含 [P4StatelessChecks](../../Tests/Server/RelaxKonOS.Server.Tests/P4StatelessChecks.cs)）。当前为隔离实现与契约验证，实机停服跨周期与卸载脚本解耦交 P5 推进。

## P3 · 破拆下线 Firewall 数字序号写路由与 Squid 全量配置写路由

- **Firewall**：从 [FirewallEndpoints](../../RelaxKonOS.Server/Endpoints/FirewallEndpoints.cs)、[FirewallApiRoutes](../../Shared/RelaxKonOS.Protocol/Firewall/FirewallApiRoutes.cs)、[ServerFirewallContracts](../../Framework/RelaxKonOS.App.SDK/ServerFirewallContracts.cs)、[RemoteFirewallClient](../../Client/RelaxKonOS.Client/Apps/Firewall/RemoteFirewallClient.cs)、[ServerFirewallCapability](../../Client/RelaxKonOS.Client/Services/AppPermissions/ServerFirewallCapability.cs)、[FirewallViewModel](../../Applications/RelaxKonOS.App.Firewall/FirewallViewModel.cs)、[FirewallWorkspace](../../Applications/RelaxKonOS.App.Firewall/Views/FirewallWorkspace.axaml) 以及 Android [Firewall.kt](../../Client/RelaxKonOS.Client.Android/app/src/main/java/app/relaxkonos/mobile/core/net/Firewall.kt) / `FirewallScreen.kt` / `FirewallViewModel.kt` 同步移除 `PUT/DELETE /rules/{number}`、`UpdateRuleAsync`/`DeleteRuleAsync` 与按序号修改/删除入口。
- **Squid**：从 [GatewayProxyEndpoints](../../RelaxKonOS.Server/Endpoints/GatewayProxyEndpoints.cs)、[SquidContracts](../../Shared/RelaxKonOS.Protocol/GatewayProxy/SquidContracts.cs)、[IServerSquid](../../Framework/RelaxKonOS.App.SDK/IServerSquid.cs)、[RemoteSquidClient](../../Client/RelaxKonOS.Client/Apps/Squid/RemoteSquidClient.cs)、[ServerSquidCapability](../../Client/RelaxKonOS.Client/Services/AppPermissions/ServerSquidCapability.cs)、[SquidViewModel](../../Applications/RelaxKonOS.App.Squid/SquidViewModel.cs)、[SquidWorkspace](../../Applications/RelaxKonOS.App.Squid/Views/SquidWorkspace.axaml) 以及 Android [Squid.kt](../../Client/RelaxKonOS.Client.Android/app/src/main/java/app/relaxkonos/mobile/core/net/Squid.kt) / `SquidScreen.kt` / `SquidViewModel.kt` 同步移除 `POST /configuration/apply` 全量覆盖提交路由与调用方，保留只读预览、语法校验、账号与生命周期路由。

Windows 上 `RelaxKonOS.Server.Tests` `--squid-only` / `--observations-only` 以及 `RelaxKonOS.WindowPreviews.Tests` `--firewall-only` / `--squid-only` 全部通过。本机未配置 `gradle`，Android 端 Kotlin 单测待在具备 Gradle 的环境补跑。

## P3 · Docker / Firewall / Tailscale / Squid 桌面主工作区原生入口接入

- **Squid**：[SquidWorkspace](../../Applications/RelaxKonOS.App.Squid/Views/SquidWorkspace.axaml) 与 [SquidPackageApp](../../Applications/RelaxKonOS.App.Squid/SquidPackageApp.cs) 接入 `SquidObservationView`（`context.SquidObservation`）。
- **Firewall**：[FirewallWorkspace](../../Applications/RelaxKonOS.App.Firewall/Views/FirewallWorkspace.axaml) 与 [FirewallPackageApp](../../Applications/RelaxKonOS.App.Firewall/FirewallPackageApp.cs) 接入 `FirewallObservationView`（`context.FirewallObservation`）。
- **Tailscale**：[TailscaleWorkspace](../../Applications/RelaxKonOS.App.Tailscale/Views/TailscaleWorkspace.axaml) 与 [TailscalePackageApp](../../Applications/RelaxKonOS.App.Tailscale/TailscalePackageApp.cs) 接入 `TailscaleObservationView`（`context.TailscaleObservation`）。
- **Docker**：[DockerManagerWorkspace](../../Applications/RelaxKonOS.App.Docker/Views/DockerManagerWorkspace.axaml) 与 [DockerPackageApp](../../Applications/RelaxKonOS.App.Docker/DockerPackageApp.cs) 接入 `DockerNativeInventoryView`。

Windows 上 `RelaxKonOS.WindowPreviews.Tests` 全量构建以及 `--squid-only`、`--firewall-only` 全部通过。至此 P3 六个内置应用的桌面主工作区均已接入原生观察/清单入口。剩余下线旧写路由与 Android 端契约同步待按应用独立切换。

## P3 · 桌面应用上下文能力注册与 Tunnels / Databases 主工作区接入

- [ExternalApplicationContracts](../../Framework/RelaxKonOS.App.SDK/ExternalApplicationContracts.cs) 与 [ExternalAppContextFactory](../../Client/RelaxKonOS.Client/Services/AppPermissions/ExternalAppContextFactory.cs) 按应用 ID 注册全部 5 项 P3 原生观察能力（`FirewallObservation`、`FrpcObservation`、`SquidObservation`、`TailscaleObservation`、`DatabaseObservation`），使用禁用自动重定向的独立 `HttpClient`，避免 Bearer 令牌随重定向泄露。
- [TunnelManagerView](../../Applications/RelaxKonOS.App.Tunnels/Views/TunnelManagerView.axaml) / [TunnelManagerPackageApp](../../Applications/RelaxKonOS.App.Tunnels/TunnelManagerPackageApp.cs) 接入 `FrpcObservationView` 导航入口，窗口关闭时自动释放观察视图模型。
- [DatabaseWorkspace](../../Applications/RelaxKonOS.App.Databases/Views/DatabaseWorkspace.axaml) / [DatabasePackageApp](../../Applications/RelaxKonOS.App.Databases/DatabasePackageApp.cs) 接入 `DatabaseObservationView` 导航入口，窗口关闭时自动释放观察视图模型。

Windows 上 `RelaxKonOS.WindowPreviews.Tests` `--tunnels-scope-only` 与 `--database-scope-only` Debug 全部通过。Docker/Firewall/Tailscale/Squid 的主工作区全面切换、旧路由破拆下线与 Android 端契约同步待按应用逐一推进。

## P3 · 宿主执行适配器与首批生产路由接入

- **P3-04 Squid**：新增 [LinuxSquidListenerHost](../../RelaxKonOS.PrivilegedHelper/LinuxSquidListenerHost.cs)，实现共享发布锁、独立加密恢复日志、保留权限位的条件原子替换、活动配置 `-k parse` 复检与 `systemctl reload squid.service`；未配置受控源站探针时保守拒绝伪造代理访问证据。
- **P3-05 Tunnels**：新增 [HostFrpcPublicationHost](../../RelaxKonOS.Server/Tunnels/HostFrpcPublicationHost.cs)（目标/草稿排序锁、独立 AES-GCM 恢复日志、`0600` 权限原子替换与受限 TOML 复核），并在 [TunnelsModule](../../RelaxKonOS.Server/Startup/Modules/TunnelsModule.cs) 注册生产依赖与 `MapFrpcObservation`/`MapFrpcPublication` 路由。
- **P3-06 Databases**：新增 [HostDatabaseObservationSource](../../RelaxKonOS.Server/Databases/HostDatabaseObservationSource.cs)（Linux 原生发现叠加 Helper 维护证据、Windows 服务只读发现不推导 Linux 维护权、容器候选隔离），将 `PostgreSqlBackupClaimLedger` 接入 [PostgreSqlBackupScheduleHost](../../RelaxKonOS.Server/Databases/PostgreSqlBackupScheduleHost.cs)，并在 [DatabaseServiceRegistration](../../RelaxKonOS.Server/Startup/DatabaseServiceRegistration.cs) 与 [DatabaseModule](../../RelaxKonOS.Server/Startup/Modules/DatabaseModule.cs) 接入生产观察路由。

Windows 上 `RelaxKonOS.PrivilegedHelper` 构建及 `RelaxKonOS.Server.Tests --observations-only` 通过。桌面主工作区切换、Android 契约同步、以及 Docker/Firewall/Tailscale/Squid 旧路由下线仍待逐应用切换完成。

## P3-07 · 六应用跨领域集成校验

[P3IntegrationChecks](../../Tests/Server/RelaxKonOS.Server.Tests/P3IntegrationChecks.cs) 在共享 `ObservationScopeFactory` 下覆盖 P3 方案的 I01–I03 组合边界：I01 验证 Docker 容器承载数据库且缺失 Compose 源时，数据库连接能力独立判定且禁止推导宿主机维护权；I02 验证隧道域撤权与故障仅隔离于自身，不影响数据库等其他域正常观察；I03 验证 Docker、Firewall、Tailscale、Squid、Tunnels、Databases 六域并发活跃下切换主体或会话时，旧作用域引用统一失效。

Windows 本地与 Ubuntu 26.04 LTS x86_64 Linux 实机运行 `--observations-only` 均通过。当前为隔离原型集成验证，尚未切换生产路由或执行全机卸载重装演练。

## P3-06 · Linux 原生发现、隔离 HTTP、恢复试演与桌面观察面板

[LinuxDatabaseDiscovery](../../RelaxKonOS.Server/Databases/LinuxDatabaseDiscovery.cs) 只读发现 `/etc/postgresql/{major}/{name}` 集群与 `mysql.service`，不读凭据、不扫网段、无控制证据时不授予维护权，非 Linux 返回 `Unsupported`。[DatabaseObservationEndpoints](../../RelaxKonOS.Server/Endpoints/DatabaseObservationEndpoints.cs) 在隔离宿主映射引擎实例列表、连接测试与对象查询，绑定 `DatabasesRead`/`DatabasesManage`、`no-store` 与严格 JSON 校验；`PostgreSqlBackupRestoreTrial` 禁止在源库执行试恢复并校验空目标、清单摘要、样本对象与权限。[桌面 SDK](../../Framework/RelaxKonOS.App.SDK/ServerDatabaseObservation.cs)、[客户端能力实现](../../Client/RelaxKonOS.Client/Services/AppPermissions/ServerDatabaseObservationCapability.cs) 与[中英日观察面板](../../Applications/RelaxKonOS.App.Databases/Views/DatabaseObservationView.axaml)按引擎/实例分层展示状态，切换实例、引擎或失权立即清空连接引用与对象缓存，明确区分 `KeyUnavailable` 与 `queryDenied`。

Windows 上 Server.Tests `--observations-only` 与 WindowPreviews.Tests `--database-scope-only` 通过；Ubuntu 26.04 LTS x86_64 Linux 实机运行 `--observations-only` 通过并完成本机 `mysql.service` 只读原生发现。未注册生产路由或桌面生产入口。

## P3-06 · 数据库原生观察、连接身份校验与备份计划去重

[DatabaseObservationContracts](../../Shared/RelaxKonOS.Protocol/Databases/DatabaseObservationContracts.cs) 与 [DatabaseObserver](../../RelaxKonOS.Server/Databases/DatabaseObservation.cs) 将 PostgreSQL 与 MySQL 按原生服务、容器和显式远端三类来源隔离观察，分别输出服务状态、连接状态、凭据状态、维护证据与备份状态。未授权零提供者调用，缺失加密密钥时仅阻塞连接而不重置宿主或数据库账号；维护动作仅对具备已核实维护证据的原生服务开放，禁止由连接能力推导维护权。连接测试与对象查询将 `ConnectionRef` 绑定到作用域、实例与真实服务端身份，同端口切换实例时拒绝旧连接引用；查询权限不足返回 `Unavailable` 与明确缺口，不伪装为确认空库。[PostgreSqlBackupClaimLedger](../../RelaxKonOS.Server/Databases/DatabaseObservation.cs) 在 SQLite 中按 `(ScheduleId, InstanceId, DueAtUtc)` 唯一主键实现原子领取，并发双调度器与重启下同一到期项仅产生一次有效备份，未决记录重启后保持暂停而不盲目重跑。

Windows 上 Server.Tests `--observations-only` Debug 通过，Ubuntu 26.04 LTS x86_64 Linux 实机运行 `--observations-only` 与 `--frpc-lifecycle-only` 均通过，覆盖双引擎、多来源、密钥不可用、维护证据漂移、查询拒权、同端口实例替换、并发双调度领取、重启恢复及 Linux 独立恢复文件权限与进程取证。当前为隔离原型，尚未注册生产路由或接入桌面/真实数据库实测。

## P3-05 · 条件发布事务、独立恢复日志与桌面确认

[FrpcPublicationTransaction](../../RelaxKonOS.Server/Tunnels/FrpcPublicationTransaction.cs) 在执行租约内复算候选、领取一次性登记、调用原生校验并在切换前将原配置写入独立 AES-GCM 恢复日志 `FrpcRecoveryJournal`。切换后忽略调用端断连，依次核对文件身份与内容、重载服务并以新随机数验证受控端到端流量证据；失败时仅在当前文件仍等于本次写入值时条件恢复，拒绝覆盖外部修改。原生切换成功但平台台账或审计失败时返回 `Published/Reconcile`，查询可从独立恢复日志回读终态而不重复执行。[隔离 HTTP 接口](../../RelaxKonOS.Server/Endpoints/FrpcObservationEndpoints.cs)新增发布预览、显式确认执行与按操作号查询，[SDK](../../Framework/RelaxKonOS.App.SDK/ServerFrpcObservation.cs) 与[桌面面板](../../Applications/RelaxKonOS.App.Tunnels/Views/FrpcObservationView.axaml)接入单次评审消费与中英日发布确认。

Windows 上 Server.Tests `--frpc-lifecycle-only`、`--observations-only` 及 WindowPreviews.Tests `--tunnels-scope-only` Debug 全部通过，覆盖原生校验拒绝、切换前撤权、流量探针失败补偿、断连后继续验证、外部改写保护、台账失败回读与单次评审防重放。未注册生产入口，真实隧道流量与独立服务实机切换待验。

## P3-05 · 一次性发布登记与并发排斥

[FrpcPublicationLedger](../../RelaxKonOS.Server/Tunnels/FrpcPublicationLedger.cs) 在预览事务内登记操作号、评审摘要、主体、授权代次、目标和草稿。领取时检查期限、绑定及授权，用 SQLite 条件更新和唯一索引同时排斥同一实例或草稿的未决操作。待核对状态不跟随草稿或授权删除。终态与审计同事务写入，不存储候选原文。平台登记无法代替独立宿主的恢复文件。

Windows Helper、Server.Tests Debug 构建及 --frpc-lifecycle-only 通过。临时 SQLite 文件验证独立连接竞争、评审篡改、跨主体、重复领取、审计失败回滚、重新打开及终态查询。未执行原生切换。

## P3-05 · 发布输入与令牌版本复核

[FrpcPublication](../../RelaxKonOS.Server/Tunnels/FrpcPublication.cs) 独立检查 Publish 权限、绑定、会话实例引用、原生修订、运行归属、服务端、TLS 和草稿内容。按同一 SQLite 事务读取草稿、全部定义、密文行并解密该版本。拒绝缺密、解密失败、去除既有认证、空代理集、跨用户定义及无法保留的配置布局。内部评审有效期两分钟，按操作号、权限代次、绑定、草稿、密文版本和候选内容生成作用域证明。重新准备时完整复算。原始候选仅供内部使用，释放时清零字节缓冲。Helper 新增布局和 TLS 证据，注释或非标准缩进不会自动获得覆盖资格。

Windows Helper 与 Server.Tests Debug 构建、--frpc-lifecycle-only、--frpc-state-only、--observations-only、--squid-only 通过。SQLite、实际模块生成器与临时保护密钥覆盖缺密、密钥丢失、同值重加密、修订未变但内容变化、评审篡改和过期、仅绑定授权、晚到撤权与审计回滚。原生源为夹具。当前仅复核候选输入，未开放发布，差异确认、执行锁、原生校验与切换、恢复和真实流量证据仍待实施。

## P3-05 · 桌面实例与草稿核对面板

[FrpcObservationView](../../Applications/RelaxKonOS.App.Tunnels/Views/FrpcObservationView.axaml) 和[视图模型](../../Applications/RelaxKonOS.App.Tunnels/FrpcObservationViewModel.cs) 分开呈现实例、草稿、代理配置、绑定关系和停服影响。只显示脱敏端口与令牌声明，不推断连通性。无默认选择，查看详情后才可核对绑定。明确二次确认、取消与解绑，提交即清空旧数据，结果不明要求刷新。撤权和关闭窗口清除选择。

WindowPreviews.Tests Debug 构建及 --tunnels-scope-only 通过。320 像素宽 Avalonia 测试窗口覆盖中英日、确认时切换语言、配置缺口、重复提交、取消解绑、撤权与关窗后晚到结果。SDK 使用夹具，未注册生产桌面入口。

## P3-05 · 桌面 SDK 与绑定回执

[SDK](../../Framework/RelaxKonOS.App.SDK/ServerFrpcObservation.cs) 与[客户端权限实现](../../Client/RelaxKonOS.Client/Services/AppPermissions/ServerFrpcObservationCapability.cs) 分开取得授权实例和个人草稿，分别保留服务不可用的缺口。核对主机、会话、角色与应用授权代次，丢弃被刷新取代的响应。详情读取失败使原选择失效。绑定与解绑分别使用服务端动作决策，调用只接受本次列表中原始条目。提交前消费选择，校验回执的实例、操作方向及相关编号和修订，结果不明时不自动重试。

Server.Tests --observations-only 与 WindowPreviews.Tests --tunnels-scope-only Debug 构建及运行通过。Kestrel 检查双向回执，客户端模拟传输覆盖缓存、重复实例、缺口、权限撤销、晚到响应、伪造选择、详情漂移后零提交、回执串用和重复提交。未注册生产客户端，实际桌面交互与实机联调待验。

## P3-05 · 按授权清单读取与绑定的隔离 HTTP 接口

[FrpcObservationEndpoints](../../RelaxKonOS.Server/Endpoints/FrpcObservationEndpoints.cs) 在隔离宿主提供 drafts、instances、instances/{instanceRef}/proxies、bindings 和 bindings/remove。草稿只返回自身编号、名称、修订和认证方式。实例按已授权目标逐项观察并审计，超过 64 个目标拒绝不完整枚举。观察使用公共摘要，配置缺口和实例不可用分别表示。引用签名覆盖会话、授权代次、来源和原生实例。绑定要求 TunnelsManage、目标 Bind 权限、草稿归属与双修订复核。解除关联仅删除对应平台记录。

本机 Kestrel、内存 SQLite、模拟原生源覆盖未登录、访客、文件能力、无草稿、角色差异、跨用户、未知字段、双修订、篡改引用、显式解绑和撤权。Helper 与 Server.Tests Debug 构建，--observations-only、--frpc-state-only、--frpc-lifecycle-only、--squid-only 通过。未注册生产路由，未验证实际服务和流量。

## P3-05 · 单目标授权与草稿绑定存储

[FrpcAccessStore](../../RelaxKonOS.Server/Tunnels/FrpcAccessStore.cs) 在平台 SQLite 内显式建表，按宿主、主体、工作区、设备、应用、来源与服务隔离授权，保留权限、期限和随机代次。观察不要求草稿，权限由宿主回调核对。撤销及到期后重新授予均隔离旧代次。[绑定](../../RelaxKonOS.Server/Tunnels/FrpcBindingStore.cs) 先独立核对管理权限、草稿归属与修订，再按引用复查实时证据，最终在短事务中复核授权、写入唯一关联和审计。绑定仅表示关联，不证明部署或授予发布权限。删除草稿清除关联，解除绑定不停止服务。

Windows 上 Helper、Server.Tests Debug 构建、--frpc-lifecycle-only、--frpc-state-only、--observations-only 和 --squid-only 通过。临时 SQLite 覆盖重开库、新库重新授权、同名跨用户、旧引用、双连接竞争、撤权重授、授权到期、审计失败回滚、禁用外键后同 ID 重建草稿。原生采样及授权回调使用夹具。仅隔离库显式建表，未改生产启动或启用管理接口。

## P3-05 · 独立服务的只读 Helper IPC

[FrpcObserveService 契约](../../Shared/RelaxKonOS.Protocol/Privileged/FrpcObservationContracts.cs) 仅接受宿主选择的单个目标、平台、派生作用域和可选旧引用。[Helper](../../RelaxKonOS.PrivilegedHelper/FrpcObservationOperation.cs) 核对请求形状和关联号，按本机策略重算服务名并核对实际采样。返回绑定操作号的实例引用、修订和可空脱敏投影。缺口不表示无代理。进程号、路径、原始摘要、日志和凭据均不进入回执。[Server](../../RelaxKonOS.Server/Tunnels/FrpcServiceReader.cs) 限系统模式及 Tunnels 与特权能力，严格核对回执和单实例授权代次。目标 GUID 仅定位已授权对象，不以草稿自动推断权限。

Windows Helper 与 Server.Tests Debug 构建、--frpc-state-only、--frpc-lifecycle-only、--observations-only、--squid-only 通过。进程内序列化夹具覆盖无效请求、跨服务取样、错误操作号与目标、额外字段、敏感数据、用户模式、过期引用及撤权。未验证真实管道、Unix 套接字和已安装服务。未注册 HTTP 入口或生产授权源。

## P3-05 · Windows 独立 frpc 单实例取证

[WindowsFrpcObservation](../../RelaxKonOS.PrivilegedHelper/WindowsFrpcObservation.cs) 按机器策略与已授权标识定位注册文件，检查所有权、受保护路径、归档与程序摘要。按服务名及两个 PID 定向查询 Windows 服务和进程，核对 LocalSystem、宿主与子进程路径、参数、父进程、启动代次、已应用标识。复核登记、运行代次、程序摘要及配置文件身份和内容。日志标志不作为连通性证据，原始配置仅在 Helper 内投影。

Windows Helper 及 Server.Tests Debug 构建、--frpc-state-only 和 --frpc-lifecycle-only 通过。覆盖实际命令行拆分、父子关系和陈旧状态夹具、Windows Job、服务命名与路径约束。--independent-component-services-only 创建符号链接时缺少特权，完整套件待补验。未安装独立服务，真实 SCM/WMI 与 ACL、真实 frpc、Helper IPC 和受控流量仍待验。

## P3-05 · Linux 独立 frpc 单实例取证

[LinuxFrpcObservation](../../RelaxKonOS.PrivilegedHelper/LinuxFrpcObservation.cs) 对单个已授权目标沿用现有固定目录、服务定义与受信归档摘要。只读核对 instance.json、单元文件、包标记、Helper 清单与实际程序摘要。读取 active.toml 前后检查 systemd 调用代次、PID、启动计数、程序映像、cgroup v2、启动参数和服务进程所见文件身份。仅在 Helper 内解析配置并清零文件缓冲，不读连接日志，不进安装或启停流程。识别范围限现有单版本服务布局，不能由元数据推断已加载配置或连通性。

Windows 上 Helper 与 Server.Tests Debug 构建、--frpc-state-only、--squid-only 通过。夹具覆盖错误单元、重复字段、覆盖配置、待重载、控制组、进程状态、额外参数与损坏清单。Linux 实机、跨命名空间与换代竞态、Helper IPC 授权及受控流量待验。当前仅为隔离内部方法，未启用生产入口。

## P3-05 · Linux 受信文件读取复用

从 Squid 的 Helper 采样提取 [LinuxTrustedFiles](../../RelaxKonOS.PrivilegedHelper/LinuxTrustedFiles.cs)，共享逐级无链接打开、root 所有权与模式检查、文件身份复核、内核进程映像引用和有界命令输出。新增非规范路径拒绝，命令和目标仍由各应用在宿主内固定选择。Helper 和 Server.Tests Debug 构建、--squid-only 通过。Linux 系统调用待实机验证。

## P3-05 · 自持程序的启动与运行身份证据

[FrpcExecutable](../../RelaxKonOS.Server/Tunnels/FrpcExecutable.cs) 将 Server 子进程采样接到受信程序摘要校验。Windows 隔离启动时持有程序与祖先句柄，按原 Process 对象保存启动证据，采样复核路径身份、参数、启动时间、当前信任摘要和主模块路径。Linux 只读核对已有子进程的 /proc 映像、挂载、设备、inode 和参数，不使用普通只读句柄保证启动前路径不可替换。

Windows Server.Tests Debug 构建、连续四次 --frpc-state-only 与 --observations-only 通过。实际启动本地测试 apphost 副本并读取临时配置，拒绝错误摘要、相同 PID 重开、参数变化、同路径同内容替换及已退出进程。修复一次退出后映像暂时占用导致的夹具清理失败并确认无副本残留。未运行真实 frpc。Linux 分支、宿主信任摘要来源、现行生产启动流程接入及独立服务仍待验，Windows 旧进程不能补签。

## P3-05 · Server 自持子进程与固定配置路径

[FrpcChildSource](../../RelaxKonOS.Server/Tunnels/FrpcChildSource.cs) 仅按已授权目标查 Server 当前持有的子进程，在既有锁内检查句柄、启动时间、代次、启动参数并要求宿主独立证明程序身份。固定读取 data/tunnels/frp/{id}/frpc.toml，使用 PinnedDirectoryReader，校验祖先与文件身份、内容修订及读取前后的进程归属。读取后清零原始文件缓冲区。该来源随 Server 停服，不能据此推断外部服务或连接状态。

Windows Server.Tests Debug 构建和 --frpc-state-only 通过。临时目录真实读写验证原位编辑、同路径替换、参数不符与超限文件。进程与程序证明仍由夹具模拟，未启动 frpc。真实进程证明、授权持久化及独立服务采样尚未放行。

## P3-05 · 单实例读取与撤权复核

[FrpcObserver](../../RelaxKonOS.Server/Tunnels/FrpcObservation.cs) 使用 TunnelsRead 观察范围及单目标授权代次。首次采样前要求授权，按主体、会话、设备、工作区、应用、宿主与目标派生短期密钥。旧实例引用在投影前拒绝。配置投影前后与最终返回前复核授权，采样漂移丢弃整次结果，配置不支持则只保留运行实例并标明缺口。

Server.Tests Debug 构建和 --frpc-state-only 通过，模拟单目标验证六类作用域变化、未授权零采样、晚到撤权、目标替换和临时密钥清零。当前授权函数和采样源由夹具提供，尚未注册生产服务、授权存储或路由。

## P3-05 · frpc 配置脱敏读取

[FrpcConfigurationReader](../../RelaxKonOS.Server/Tunnels/FrpcConfigurationReader.cs) 仅识别内置生成器使用的一部分固定顺序 TOML。限制 1 MiB、8192 条有效行、512 个代理，未知语法、重复项、模板或引用返回缺口，不输出半份列表。服务端地址按作用域生成引用，代理保留名称、协议和端口。TokenDeclared 仅指配置声明，不代表秘密可恢复或可用于发布。结果仅供已授权的内部观察使用。

Server.Tests Debug 构建与 --frpc-state-only 通过。使用实际模块生成的 HTTPS、TCP 配置核对转义、脱敏及拒绝路径。未验证通用 TOML、实际加载状态或隧道通信，未打开任何宿主配置。

## P3-05 · frpc 运行实例身份

[FrpcInstanceEvidence](../../RelaxKonOS.Server/Tunnels/FrpcInstanceEvidence.cs) 接收两次受信采样。按 Linux systemd、Windows 组件和 Server 子进程区分运行归属，要求程序与归属已验证、启动代次一致、参数精确匹配 -c 与配置路径。将文件身份纳入实例引用，配置内容另生成修订。输出不含资料号、PID、路径、令牌或连通性判断。

Server.Tests Debug 构建及 --frpc-state-only 通过。三类模拟输入覆盖 PID 复用、程序和文件替换、启动代次变化、作用域隔离与配置漂移。仍需接入授权前置检查与撤权复核、作用域密钥、平台采样、绑定与流量证据。旧 TunnelServerProfileDto 仍含 Token，不能作为新观察结果。未更改生产接口。

## P3-04 · 监听发布原值与回执保护

[SquidListenerJournal](../../RelaxKonOS.PrivilegedHelper/SquidListenerJournal.cs) 在隔离事务内使用宿主专用密钥与 AES-GCM 保护一次性许可、原值和终态。操作号由宿主签发。切换前持久化并回读实例、文件身份、原始字节及修订，消费许可。未决记录阻止下一次发布。终态按主体范围与操作号查询，完整意图匹配才可返回原提交结果。缺失、损坏或无法解密时转人工核对，读取不重建许可。

Windows 上 Helper、Server.Tests Debug 构建及 --squid-only、--observations-only 通过。25 个隔离宿主场景使用临时文件，覆盖重新打开日志、错误密钥、跨主体、回执损坏及丢失、切换前原值丢失。Linux 仅定义预置 root 私有目录 /var/lib/relaxkonos-squid-recovery 和目录同步要求。密钥托管、容量与过期清理、断电恢复、真实代理与生产入口待验，未创建系统目录或启用发布。

## P3-04 · 条件发布事务与访问证据判定

[SquidListenerTransaction](../../RelaxKonOS.PrivilegedHelper/SquidListenerTransaction.cs) 定义隔离宿主边界。在共享锁内核对授权、原操作、恢复条件、实例、图修订和候选摘要。原生解析通过后，运行中实例先检查旧端口访问基线，写前保存意图与原值。切换后核对完整图和安全属性证据，再验证活动配置。停止实例不重载，运行实例要求重载及目标代理和源站关联的允许、拒绝、适用时的 407 挑战证据。仅当前仍为本次写入值时允许条件恢复，恢复后复验。提交状态和待核对状态分别保留，外部改写不覆盖。

Helper 与 Server.Tests Debug 构建、--squid-only、--observations-only 通过。24 个模拟宿主场景覆盖无权限、晚到撤权、期限、候选漂移、日志与切换故障、断线、访问证据缺失或重放、补偿及补偿失败。仅验证事务逻辑。实际 Linux 写入与安全属性保留、独立持久恢复、受控代理请求及 Apply 入口仍未接通，禁止据此放行。

## P3-04 · 桌面监听差异与候选校验

[试点面板](../../Applications/RelaxKonOS.App.Squid/Views/SquidObservationView.axaml) 对符合条件的控制者展示原文件序号、行号和端口，显式申请新端口预览，再单独调用语法校验。区分运行和停止状态的影响。候选校验结果与活动配置、实际代理访问证据分开，未提供发布按钮。更改草稿、刷新、评审到期、作用域失效和退出会丢弃旧结果。

WindowPreviews.Tests --squid-only Debug 通过。无头窗口覆盖只读隐藏、原值与端口范围、按钮顺序、校验结果、编辑期间迟到回复、作用域清空及中英日资源。未在生产客户端和真实 Squid 联调。

## P3-04 · 桌面监听预览与校验 SDK

桌面 SDK 仅在当前连接为控制者、同时拥有 Squid 读取和管理权限且服务端明确允许预览时保留目标。端口请求取自最新原观察，校验只接收最新原评审对象。重新读取、权限修订变化和新预览均使旧评审失效。提交校验前消费本轮评审，拒绝过期、端口或运行状态错配、其他评审回执和允许缓存的响应。

WindowPreviews.Tests --squid-only Debug 通过。模拟 HTTP 覆盖只读隐藏、复制对象、越界及不变端口、过期和篡改、重复校验、刷新失效、校验期间撤销管理权限。尚未开放发布。

## P3-04 · 隔离 HTTP 端口预览和校验

Configuration 只为具备 ProxyManage 且来源完整、唯一入口监听可定位的条目提供 preview 动作，edit 保持拒绝。POST Preview 仅接收 SquidListenerIntent 的实例引用、资源键、预期修订与新端口，复读后返回两分钟有效的签名 SquidListenerReview，绑定原端口、服务运行态与作用域。POST Validate 接收该评审，重新定位并校验，检查 Helper 回执匹配且未过期后才签发 ValidationId，不公开候选摘要。两条路由均未映射到生产宿主，不包含发布授权。

Helper、Server.Tests Debug 构建及 --squid-only、--observations-only 通过。Kestrel 模拟传输覆盖观察者拒绝、旧全量正文、端口范围、资源错配、评审篡改、期限与修订失效、错配回执、迟到代次切换和摘要脱敏。未执行真实代理访问或配置变更。

## P3-04 · 封闭的监听校验 IPC

新增 SquidValidateListener，仅接收实例摘要、图修订、声明顺序与新端口，要求关联信息与操作号匹配。拒绝路径、正文和其他操作字段。只有通过语法校验且复读一致时才返回私有候选摘要，拒绝、不可用、超时和状态变化分别表达。不会回传文件、命令或原生日志。

Helper 和 Server.Tests Debug 构建、--squid-only、--observations-only 通过。覆盖畸形输入不调用解析器、请求及回执序列化往返和矛盾结果拒绝。真实进程间传输仍需 Linux 补验。

## P3-04 · 隔离原生语法校验器

[SquidNativeValidation](../../RelaxKonOS.PrivilegedHelper/SquidNativeValidation.cs) 核对固定 Squid 与 /usr/bin/bwrap 的包归属、dpkg 校验结果、受保护文件身份，使用 [Bubblewrap](https://manpages.debian.org/bookworm/bubblewrap/bwrap.1.en.html) 隔离网络、进程与挂载，映射只读候选 /etc 及 /usr，使用临时账号环境，固定参数执行 -k parse。未安装隔离工具或不能确认身份时不回退。限制时间和输出，不透传原生日志。通过后重新观察服务与文件图，仅在一致时交付内部候选摘要。解析不证明访问策略、安全切换或运行实例采纳。

Helper、Server.Tests Debug 构建、--squid-only 以及 --observations-only 通过。覆盖参数、二进制归属、失败诊断、模拟解析拒绝和超时、后续文件与二进制变化。真实解析待补验。专用 Linux 测试虚拟机须有可用的命名空间、Bubblewrap、发行版 Squid，受保护的 /etc/squid/squid.conf 首条声明为 http_port 127.0.0.1:3128 且引用至少一个有效子文件，服务已停止。运行 Server.Tests --squid-linux-validate-only，要求解析 12345 候选成功，原服务、配置图与 /run 暂存集合不变。当前 Windows 未执行该入口。

## P3-04 · 冻结原生校验文件图

[SquidValidationTree](../../RelaxKonOS.PrivilegedHelper/SquidValidationTree.cs) 复制已观察的文件字节，按目录结构重算通配匹配与顺序，核对原修订和文件数量后再构造入口补丁。实例携带内部二进制身份供后续校验器复查。仅向空暂存目录创建新文件，原始入口和被引用文件均不改动。

Helper、Server.Tests Debug 构建与 --squid-only、--observations-only 通过。内存和临时目录样本核对通配顺序冲突、生成后的 ACL 改写隔离、文件数量、候选摘要、拒绝重复写入与原修订变化。未调用原生解析器。

## P3-04 · 独立监听端口的内存候选

[SquidListenerPatch](../../RelaxKonOS.PrivilegedHelper/SquidListenerPatch.cs) 仅在实例和完整修订一致、入口文件有唯一独立 http_port、无未分类依赖或认证缺口时尝试生成候选。冻结原始字节和通配展开集，重新解析并逐项比对声明、位置与参数，只替换 1024 至 65535 间的十进制端口。拒绝被包含文件的监听、多个监听、额外参数、未解析引用和原生文件图漂移。对项目渲染器的三种固定辅助声明只显示指令名。候选不等于可发布，未开放客户端写入。

Debug Helper、Server.Tests --squid-only 与 --observations-only、WindowPreviews.Tests --squid-only 通过。校验 IPv6、中文注释、CRLF 与 LF 混用、无尾换行、端口增减位、ACL 与通配依赖和非目标字节。尚未实施原生校验、锁内发布、重载与真实代理正反向请求。

## P3-04 · 桌面有序配置与恢复证据面板

[SquidObservationView](../../Applications/RelaxKonOS.App.Squid/Views/SquidObservationView.axaml) 分列服务、三类日志与标记、包操作信号、文件匹配、认证来源和声明顺序。保留文件序号、行号、ACL 分组和否定条件。部分覆盖不显示确认空，观察失败不生成默认草稿。用户切换语言时刷新，作用域失效或移出视觉树后清除结果。面板当前只读。

WindowPreviews.Tests --squid-only Debug 通过。480×720 无头窗口测试中英日语言切换、实际可见恢复文案、原序声明、只读按钮、单侧失败、作用域失效和关闭后迟到响应。使用模拟 SDK，未替换生产工作区。

## P3-04 · 桌面试点 SDK 读取配置与运行证据

IServerSquidObservation 仅用 ServerSquidRead，在独立装配的客户端查询固定 Configuration 和 Status。核对会话、用户、工作区、设备、角色、权限修订、请求轮次和服务实例引用。禁止缓存，任一接口拒绝授权均不返回另一侧数据。503 或 504 时保留另一侧的独立结果。仅最新一轮原对象通过 IsCurrent。

WindowPreviews.Tests --squid-only Debug 通过。模拟 HTTP 覆盖 ProxyRead 越权拒绝、混合实例、伪造校验成功、缓存、单侧不可用、并发晚到、角色变化、撤权及生命周期取消。尚未切换生产客户端。

## P3-04 · 隔离运行与恢复状态接口

新增固定 Helper 请求 SquidObserveRuntime 和隔离 GET GatewayProxyRoutes.Status。核对读取前后的服务身份，服务改变则丢弃实例引用，仍保留独立的恢复证据。运行与配置使用相同的作用域签名。服务、发布、服务控制、账号和包记录分别报告，完整摘要只说明所列证据覆盖完整，不保证无待恢复操作。PackagePending 仅表达既有包账本报告的待处理信号。原生校验、代理请求均明确为 not_observed。协议按实际证据重新计算摘要，拒绝凭空成功。

Helper、Server.Tests Debug 构建、--squid-only 和 --observations-only 通过。覆盖固定请求、非 Linux、运行实例切换、包探测异常、证据缺失、畸形回复、用户模式、代次变化与跨接口引用一致性。仍未执行真实 Linux IPC 或主动代理请求，未切换生产路由。

## P3-04 · 只读恢复标记与原记录核对

[SquidRecoveryProbe](../../RelaxKonOS.PrivilegedHelper/SquidRecoveryProbe.cs) 复用既有持久记录结构，独立读取发布、服务控制、账号三类标记及各最多 128 条日志，每条最多 4096 字节。只将最后一级 ENOENT 视为缺失，坏记录、冲突和不可读分开报告。通用 pending 标记可能来自账号流程，单独报告其存在。仅有一条未决发布时比较原发布目标 squid.conf 与原值、候选值的摘要，匹配不表示实际运行配置或访问验证成功。未读取密码文件，不获取写锁，不执行修复。

Helper、Server.Tests Debug 构建及 --squid-only 通过。内存样本覆盖未决无标记、匹配原值与候选值、外部改写、混合领域、坏回执、缺失、拒读、超限、取消和输出脱敏。真实发布中断、Linux 文件读取和代理访问证据尚待补验。

## P3-04 · 隔离服务端配置观察

[SquidObservationEndpoints](../../RelaxKonOS.Server/Endpoints/SquidObservationEndpoints.cs) 在独立宿主映射 GET GatewayProxyRoutes.Configuration。沿用 ProxyRead 与公共作用域工厂，仅系统模式且具备 Proxy、PrivilegedOperations 的有效会话可走 Helper。拒绝请求路径参数，返回前复核权限与代次。SquidConfigurationObservation 将服务状态、认证来源与有序 Observation<ObservedResource<SquidDirectiveItem>> 分列。实例引用、修订和条目引用绑定当前作用域及连接代次，禁止编辑。固定服务缺失只表示该服务不存在，不推断所有外部进程均不存在。

Server.Tests Debug 的 --squid-only、--observations-only 通过。Kestrel 无快照存储，模拟传输检查无权限、文件能力令牌、用户模式、无代次、连接切换、停止但可读、部分不可读、缺失、平台不支持、畸形回复和无缓存。生产路由、真实 Linux IPC、运行和恢复证据及桌面端仍待接入。

## P3-04 · 受限 Helper 观察契约

新增 SquidObserveConfiguration，仅允许标准操作号及匹配的 privileged.operation 关联信息。固定读取 squid.service，经 [SquidNativeSample](../../Shared/RelaxKonOS.Protocol/GatewayProxy/SquidNativeSample.cs) 返回有序脱敏投影和内部摘要。超过 2048 条声明或 4096 个条件时返回 response_limit，不交付截断配置。该调用不经过受管配置快照、发布日志和账户变更入口。

Helper、Server.Tests Debug 构建及 --squid-only 通过。样本覆盖路径、正文、全量配置及错号拒绝，IPC 序列化往返、来源脱敏、无效状态与未知类别拒绝。未在 Linux 上跨进程调用。

## P3-04 · 固定服务入口与连续性检查

[SquidInstanceProbe](../../RelaxKonOS.PrivilegedHelper/SquidInstanceProbe.cs) 与 [Linux 采集器](../../RelaxKonOS.PrivilegedHelper/SquidLinuxInstance.cs) 仅检查 squid.service。限定单个 ExecStart、固定二进制、已支持的字面参数和绝对配置入口。运行时核对 MainPID、InvocationID、进程根、挂载命名空间、可执行文件身份与进程参数。未显式指定 -f 时仅在支持的发行版核对最终二进制和标准配置文件的 dpkg 归属，此证据不证明安装所有权或允许管理。服务前后不一致或完整文件图两次读取结果不一致时丢弃图。

Helper 和 Server.Tests Debug 构建、--squid-only 通过。样本验证停止、缺失、参数冲突、重复来源、默认归属、进程替换、晚到重启和文件变化。真实 systemd 输出、发行版包默认路径和进程命名空间仍须 Linux 补验，非标准参数和沙箱实例保守拒绝。

## P3-04 · 有序指令与认证来源投影

[SquidDirectiveProjection](../../RelaxKonOS.PrivilegedHelper/SquidDirectiveProjection.cs) 在 Helper 内将来源、声明和 ACL 分组编号。保留重复声明、引用顺序、否定条件和未知指令位置。仅识别明确的监听端口和项目渲染器的固定 NCSA 声明，缺失来源、混合认证或不支持的语法返回未知。投影不输出原文件路径、认证参数、账号值或任意指令参数。声明不能用来证明实际监听、认证成功或账号清单完整。

Helper 与 Server.Tests Debug 构建、--squid-only 通过。包括项目渲染的 IPv6 监听、ACL 跨文件引用、冲突、否定、不可读 include、未知认证与敏感字段检查。尚未接入公开接口和实际代理。

## P3-04 · Linux 受限只读文件来源

[SquidLinuxSource](../../RelaxKonOS.PrivilegedHelper/SquidLinuxSource.cs) 按固定根约束逐级打开，检查 root 所有权、类型、写权限与链接数，固定句柄后才读取内容。读取后复核句柄与路径身份、权限和时间戳。通配扫描限制 4096 项，按区分大小写的序号排序，尚未与真实 Squid 的展开顺序比对。禁止跟随链接的标志按 [Linux 通用定义](https://raw.githubusercontent.com/torvalds/linux/master/include/uapi/asm-generic/fcntl.h) 与 [arm64 定义](https://raw.githubusercontent.com/torvalds/linux/master/arch/arm64/include/uapi/asm/fcntl.h) 选择。

Windows 上 Helper、Server.Tests Debug 构建与 --squid-only 通过，覆盖元数据策略、架构标志、文件匹配、扫描限制与元数据修订。Linux 补验使用 bash Tests/Server/run-squid-source-linux.sh <Linux Server.Tests 发布目录>，容器内执行 --squid-linux-source-only 并比对临时配置树，要求稳定读取且拒绝符号链接、硬链接、管道与组可写文件。bash -n 已通过。本机无 Docker 和可用 WSL 发行版，未验证 Linux 系统调用及真实代理。

## P3-04 · Squid 原生文件图与顺序解析

[SquidNativeGraph](../../RelaxKonOS.PrivilegedHelper/SquidNativeGraph.cs) 在 Helper 内保留原始字节、物理行范围、续行、文件身份、include 顺序与重复声明。仅解析 /etc/squid/ 内绝对路径及末级单星号模式，限制 12 层、128 次文件读取、128 次通配展开、累计 4 MiB、32768 行、单逻辑行 64 KiB 和 5 秒。未知语法、读取失败和越界等缺口阻止签发完整图修订。完整修订仅表示支持范围内的文件图摘要，不能证明原生语义或授权写入。

Helper 和 Server.Tests Debug 构建通过。--squid-only 新增内存来源测试和原网关测试均通过，覆盖字节定位、重复 ACL 与否定条件、顺序和匹配集合变化、文件替换、越界、循环、权限、编码、资源限制与取消。尚未接入真实 Linux 文件句柄、实例定位、IPC 或生产入口，未运行真实代理请求。

## P3-03 · 桌面观察与操作工作区

Tailscale.Client.Tests Debug 通过 302 项检查。新增 14 项无头工作区检查覆盖权限、历史读取失败、对端不完整、引用保存失败、偏好预览、控制丢包、登录确认与挑战交付、跨流程历史重开、观察失败和作用域失效。使用模拟 SDK、引用存储、编辑器和浏览器，不代表真实链路验收。

## P3-03 · 桌面首次登录挑战交付

Tailscale.Client.Tests Debug 通过 288 项检查。无头面板核对显式领取与再次查询，模拟本机浏览器覆盖操作号不符、过期、非官方地址、领取期间撤权或关闭及启动失败。没有发起真实登录。

## P3-03 · 桌面恢复面板

Tailscale.Client.Tests Debug 通过 279 项行为、传输与布局检查。新增 18 项使用 Avalonia 无头窗口和模拟 SDK 验证两类回执、只读观察、风险勾选、关账丢包后重查、作用域失效及窗口关闭后丢弃迟到预览。尚未与生产工作区或真实节点联调。

## P3-03 · 桌面恢复预览与一次性关账

WindowPreviews.Tests --tailscale-scope-only 在 Debug 通过。模拟两类预览过期、跨域、被新观察或预览取代、复制、未确认及重复提交。控制流程模拟丢包后查询原始关闭回执，登录保持 Issued。关账和查询均拒绝虚假的成功状态，关账中途撤权时丢弃结果。

## P3-03 · 隔离 HTTP 恢复预览与关账

Debug 下 Server.Tests 观察、Kestrel 与 43 项签名模块检查通过，Tests/Tailscale 离线契约通过。模拟两域的未确认、观察者、篡改、修订漂移、复核期间连接变化与重复关账。控制关账时注入 Helper 丢包，503 后查询原证据得到 Unknown 且已关闭。登录关账保持 Issued。各只分派一次。未做真实主机关账。

## P3-03 · 恢复前核对迟到的原回执

Debug 签名模块边界 43 项、观察与 HTTP 测试、Tailscale 离线契约均通过。两类操作模拟丢包，重连预览后才开放 Helper 原回执，未先调用 Get 即直接关账，均因结果变化拒绝旧预览。随后分别读到 Applied 与 Issued，未重发原操作。

## P3-03 · 登录挑战的作用域与一次性领取

Debug 通过 Server.Tests 的观察、HTTP 和 41 项签名模块边界检查，WindowPreviews.Tests --tailscale-scope-only 及 Tests/Tailscale --offline-contracts。允许重复读取的模拟 Helper 只收到一次领取请求。验证连接代次及实例变化、跨会话和错误入口拒绝、新 Core 不重复领取、SDK 对过期、错号、非官方地址、可缓存响应和晚到撤权的处理。未发起真实登录。

## P3-03 · 桌面一次性确认与回执查询

WindowPreviews.Tests --tailscale-scope-only 在 Debug 通过。模拟 HTTP 用同步点验证旧准备晚到、执行中重复点击、响应丢失后只查回执，另覆盖计划副本、未确认、跨域、动作与操作号错配、查询中角色降级。未接入生产 UI，未操作真实节点。

## P3-03 · 隔离 HTTP 执行和回执查询

本地临时目录、Kestrel、可回收执行程序集和模拟 Helper 通过 Debug 与 Release 的观察测试。两类操作均覆盖拒绝观察者、未确认、操作号不符、评审篡改、复核时撤权、丢包与重复查询，Release 另验证执行时路由错配。未映射到生产宿主。

## P3-03 · 评审后的模块分派与恢复

签名模块隔离测试在 Debug、Release 均通过 39 项边界检查和三组观察检查。模拟 Helper 验证未确认、基线失效、复核时撤权、篡改及跨会话重放拒绝。两类响应丢失后经模块回收查询原回执，新 Core 加载第二版包后重复提交的外部执行次数均为零。尚未验证真实网络变更和登录。

## P3-03 · 桌面观察与准备 SDK

WindowPreviews.Tests --tailscale-scope-only 通过。HTTP 夹具覆盖读取权限降级、显式申请、控制和登录分路、跨快照调用、并发读取乱序、混合节点范围、篡改响应和晚到降权。未进行实机登录、退出或偏好写入。

## P3-03 · 隔离 HTTP 无状态准备

Server.Tests --tailscale-observation-only 和 --observations-only 通过。覆盖控制与登录分路、严格请求、过期与篡改、同一出口地址换节点、重复候选、原生修订和权限代次变化。Kestrel 夹具仅允许只读 Helper 操作，未加载执行程序集。未接入真实管理通道或写入。

## P3-03 · 节点和服务控制引用

Server.Tests --tailscale-observation-only、--observations-only 通过。隔离 GET control 返回五项动作，状态与控制范围一致。准备检查覆盖主体、工作区、设备、会话、应用、主机、连接代次、服务实例、网络、节点、偏好、恢复证据及授权漂移，排除 LastSeen 变化。尚未发布提交端点，独立恢复路径由夹具提供。

## P3-03 · 首次控制观察不创建目录或锁

Helper 构建和 Tests/Tailscale --offline-contracts 通过。临时目录夹具覆盖不存在、已有空目录、已有锁互斥、首次写入穿过读取、已有目录信任校验失败。未调用真实写入操作。

## P3-03 · 控制快照和偏好草稿失效

RelaxKonOS.Tailscale.Client.Tests 通过 261 项，覆盖后台状态失败、控制读取失败、对端降权、偏好弹窗期间换网和等待设备批准。沿用现行客户端传输，尚未切换到试点公共观察接口。

## P3-03 · 桌面登录状态与发起权限

RelaxKonOS.Tailscale.Client.Tests 通过 257 项。桌面夹具覆盖无权限、未知、待设备授权、启动中、读取乱序、准备前失败和确认期间状态改变。登录页独立刷新，不自动发起登录。未启动真实浏览器或执行网络控制。

## P3-03 · 操作归属和恢复预览会话隔离

控制与登录加密日志绑定用户、工作区、设备及发起会话，恢复预览另行绑定当前会话。Tests/Tailscale --offline-contracts 通过，含 41 项恢复、57 项登录协调与 38 项 HTTP 检查。Server.Tests --tailscale-observation-only 及 --tailscale-boundary-only（35 项）通过。旧日志无可信归属时禁止沿用，升级前需核实未决操作。未做真实设备切换或生产部署。

## P3-03 · 控制修订与登录挑战的原生身份

Helper 构建、Tests/Tailscale --offline-contracts 通过。覆盖服务重启、跨轮切换、节点、用户、网络名及后缀变化、重复字段和挑战签发后网络漂移。Windows --tailscale-live-control-read 在临时控制目录仅执行受保护的状态与偏好读取，返回 observed。未执行真实 up、退出、切网或设置写入。

## P3-03 · 公共节点观察与身份披露边界

隔离状态路由使用模块代理及公共观察作用域。Server.Tests --observations-only、--tailscale-observation-only、--tailscale-boundary-only（35 项）通过，Helper 构建通过。Kestrel 夹具验证匿名、文件令牌、观察者、控制者、主机网络授权、对端局部缺失、授权撤销、连接代次切换和只读路径不加载控制程序集。未切换生产路由，尚未验证已部署 Helper 和 Linux 真机。

## P3-03 · 只读服务实例与 Helper 通道

Helper 和 Server.Tests 构建通过。--tailscale-observation-only 覆盖固定请求、关联不匹配、私有协议往返、异常响应和 systemd 样本。Windows 实机 --tailscale-service-sample-only 两轮一致，--tailscale-node-live-only 受保护读取返回 Running、Connected、对端完整。未运行登录或控制。Linux 真机、已部署管道或套接字、授权投影待验。

## P3-03 · 控制和登录拒绝后的模块释放

Debug 对象回收失败已定位到挑战拒绝后仍被异常堆栈引用的加载上下文。Core 重建异常后，在保留失败任务且不放宽回收断言的情况下，Debug、Release 的 --tailscale-boundary-only 均通过 35 项，--tailscale-observation-only 均通过。未部署真机，未改变生产状态接口。

## P3-03 · 只读节点探测夹具

P3-02 未放行，仅做隔离验证。Server.Tests --tailscale-observation-only 在 Debug 与 Release 均通过，覆盖 T01 的服务、节点、对端缺口和敏感载荷分离，未连接真实 daemon。--tailscale-boundary-only 在 Release 通过 34 项，Debug 在挑战读取后的对象回收断言失败，保留追踪。尚未验证真实日志移除与管理通道切换。

## P3-02 · 桌面策略管理与回执恢复

WindowPreviews.Tests --firewall-only 通过。隔离窗口覆盖中英日三语窄窗口默认策略选择、Windows 混合值、启停意图、原值不匹配、晚到响应、过期、未决时禁止切页、重新打开查询以及 UFW 停用只读。三语 46 个观察键与参数一致，已检查重复键。未接入生产宿主或执行真实系统变更。

## P3-02 · 策略桌面 SDK

WindowPreviews.Tests --firewall-only 通过。模拟 HTTP 传输验证读取、预览、专用提升、权限变化、拒绝复制或重复使用评审、未决回执查询及只发送一次。保留规则界面与 SDK 回归测试。策略界面和实际主机写入未验证。

## P3-02 · 策略观察和执行 HTTP 边界

Server.Tests --observations-only 通过。隔离 Kestrel、真实模块代理和模拟 UFW 输出验证角色、修订冲突、参数混用、拒绝调用端恢复信息、专用提升、跨类型查询隔离、应答丢失与只查回执。未映射生产路由。

## P3-02 · 策略与规则进程中断矩阵

Server.Tests --firewall-reviewed-recovery-only 通过 21 个独立进程用例。规则删除、停用和默认策略各覆盖七个中断点。存活期间查询不介入，进程退出后按操作证据恢复或保留未决，重放不增加模拟写入次数。临时 SQLite 及效果文件仅验证宿主恢复语义，未变更真实防火墙。

## P3-02 · 策略授权、持久执行与回执隔离

Server.Tests --host-operation-authorization-only、--host-storage-only、--observations-only、--docker-reviewed-recovery-only、--firewall-reviewed-recovery-only 和 WindowPreviews.Tests --firewall-only 通过。Kestrel 授权夹具验证自动和记忆身份仍须申请具体目标。临时数据库与策略模拟执行器覆盖迟到撤权、跨类型互斥、回执隔离、丢失应答、换号防重放和条件恢复。防火墙七个独立进程中断用例使用规则夹具，策略专属进程中断、应用 HTTP 路由、客户端和真机写后连通性待验。

## P3-02 · 启停和默认策略独立评审

Server.Tests --observations-only 与 --host-storage-only 通过。隔离宿主覆盖跨操作凭据复用、权限撤销、证据替换、修订漂移、停用 UFW、Windows 混合配置及到期上限。未接入实际提升和策略写入，独立控制台与管理路径仍需真机补验。

## P3-02 · UFW 更新地址族约束

Server.Tests --observations-only 和 --host-storage-only 通过。夹具验证单栈同族更新、异族拒绝、双栈关联显式单族地址拒绝及通配更新。未修改系统规则。

## P3-02 · 桌面变更确认与回执恢复

WindowPreviews.Tests --firewall-only 通过。隔离客户端覆盖双栈影响、草稿变化和晚到响应、过期、缺少确认、丢失回执及重新打开后查询。三语 43 项观察文案键与参数一致。未执行真机策略变更，生产入口保持不变。

## P3-02 · 控制端评审权限与可编辑范围

Server.Tests --host-storage-only、--observations-only 及 WindowPreviews.Tests --firewall-only 通过。回环验证同一规则集合对 observer 和 controller 保持相同修订，只有控制端可获得需评审提示。验证 Windows 单端口规则方向和地址映射，拒绝应用、接口或配置文件约束被简化。仅试点协议，未开放正式写入口。

## P3-02 · 规则提交及原编号查询

Windows Debug，Server.Tests --host-storage-only、--observations-only、--firewall-reviewed-recovery-only 和 --docker-reviewed-recovery-only 通过。隔离 HTTP 宿主使用模拟执行器和模拟授权，核验观察者拒绝、错误提权目标、未知编号、意图冲突、丢失响应后原编号查询及回执脱敏。WindowPreviews.Tests --firewall-only 通过，覆盖评审实例单次使用、提权前后权限变化及错号响应拒收。没有正式入口、真实提权交互或宿主策略变更。

## P3-02 · 条件执行与七个进程中断点

HostGlobal 迁移 28。Windows Debug，--host-storage-only 和 --observations-only 通过。临时 SQLite 验证同号重放、跨主体拒绝、主机排他、引用冻结、提权撤销、三种路径检查失败、受控恢复和写后漂移。--firewall-reviewed-recovery-only 真实终止七个独立测试子进程。准备阶段未派发，派发中或效果已发生但缺回执保持未核实，持久回执及已提交阶段可复验，恢复中断保持待恢复，恢复回执可核实原值。--docker-reviewed-recovery-only 四个中断点回归通过。原生变更、路径探测和恢复为模拟，未通过 F02 实机门槛。

## P3-02 · 自动规则引用与共享释放模拟

HostGlobal 迁移 27 及受保护的引用记录接入隔离 HTTP 评审。Windows Debug --host-storage-only、--observations-only 通过。真实临时 SQLite 覆盖重复迁移、重开密钥和数据库、两个应用共享、一方释放后外改、外部规则复用、同代次并发申请、密文损坏、数据库缺失时只读不建库。双栈伴随规则新增引用再释放后仍拒绝旧评审。F03 仅验证隔离引用逻辑，无原生删除入口，部署脚本尚未切换，F02 管理通道及恢复待实证。

## P3-02 · 规则变更预览与管理通道条件

Server.Tests --observations-only 通过。模拟创建、修改、删除，核验集合与单项修订、双栈关联、冲突、共享引用、策略托管、独立控制台、证据期限、撤权和评审期间漂移。回环 HTTP 验证 400、403、409、428、禁止缓存及不回传内部依据。WindowPreviews.Tests --firewall-only 通过，SDK 核验管理权限修订和原意图一致性。依赖证明均为夹具，尚无真实受限端条件写入、恢复或管理连通性验收，未修改主机防火墙。

## P3-02 · 桌面原生规则只读视图

WindowPreviews.Tests --firewall-only 通过。无头窗口分别在中文、英文、日文和 420 DIP 宽度下展示 UFW 与部分覆盖的 Windows 规则，验证绑定列表重排后跟随原引用。模拟 SDK 验证同名异 ID、歧义取消选择、拒绝后清空、乱序响应和窗口退役。三个语言文件各新增 20 项。未切换生产工作区，未执行远程防火墙变更。

## P3-02 · 隔离规则查询 HTTP 和桌面 SDK

Server.Tests --observations-only 通过。回环宿主经驻留协调器加载 Linux 执行模块，模拟 Helper 输出。未登录、无角色、无连接、传入序号均未加载执行程序集。核对双栈规则、注释脱敏、部分覆盖、连接变化 403 和数字删除路径 404。WindowPreviews.Tests --firewall-only 通过，模拟 HTTP 核对读权限、严格对象格式、权限修订变化、跨连接及取消，无重试。尚未对正式服务器和应用包切换。

## P3-02 · 公共规则观察、范围绑定与修订

Windows Debug，--observations-only 验证文件令牌和无角色拒绝、读取期间撤权、规则插入及重排、双栈和重复项、同名不同 ID、策略接管、隐藏程序变化、会话范围隔离和协议拒绝伪造动作。--windows-firewall-only 将本机读取的一份快照作为两轮输入，412 条均可见，部分覆盖且无修订。--firewall-read-only、--firewall-boundary-only 通过，32 项边界检查覆盖原生读取任务和共享 DTO 被保留时的执行程序集回收。未切换正式 API，未执行系统防火墙写入。

## P3-02 · Windows 原生规则与过滤条件只读观察

Windows Debug，PrivilegedHelper 和 Server.Tests 构建通过。--windows-firewall-only 直接执行 Helper 同源读取代码，以替身传输送入可回收模块。实际读取 412 条规则、3 个配置文件，应用和服务各关联 412 条。当前身份查询端口、地址、接口、接口类型四张表被拒绝，记录为部分覆盖。一个含控制字符的显示名曾导致整批失败，修正后单项显示名为空，规则保留。模拟同名规则、重复原生 ID、非法响应、混合写参数及拒绝访问均通过。--firewall-read-only、--firewall-boundary-only 的 32 项边界检查及签名包加载通过。未部署 Helper 服务或改动宿主策略，尚缺真实 IPC、受管策略来源及完整过滤范围实证。

## P3-02 · UFW 物理规则只读观察

P3-01 未通过实机门槛，本项仅做隔离原型。Windows Debug 在可回收执行模块中用模拟 Host 端口验证四次只读请求、双栈与接口、重复及等价 IPv6 表达、停用、缺号、不支持语法、注释脱敏、策略和规则变化及取消。Server.Tests --firewall-read-only 通过。--firewall-boundary-only 通过 32 项现有边界检查及临时签名包加载验证。未访问真实 UFW 或改变防火墙，未开放新路由或写能力。

## P3-01 · 卷归属、挂载与恢复核对

Windows Debug 重跑八组服务端检查通过。真实 Compose v2.40.3 config 验证逻辑卷解析和只读模式。回环 Engine API 验证驱动选项改变修订且标签不外泄。模拟启动与恢复拒绝同名闲置卷、外部停止容器共享、挂载路径或模式变化、同名重建和丢失卷。没有真实 Engine、远程验收连接文件或共享卷内容证据，D 系列实机项保持待验，暂不切换生产路由。

## P3-01 · 本机 Compose 执行器与启动前复核

隔离实现 [LocalReviewedComposeHost](../../RelaxKonOS.Server/Docker/LocalReviewedComposeHost.cs)。Windows Debug 重跑上一节八组服务端检查通过。命令模拟覆盖同名换 ID、缺卷清单、连接代次变化、完整 ID 集不符、孤立成员替换和参数策略。暂存后撤权保留 NotDispatched 且释放 Engine 槽位，旧意图换号仍冲突。真实 Compose v2.40.3 仅运行 config 和帮助命令，真实暂存验证错误端点拒绝、启动前取消和清理。未对现用 Engine 发出 up 或 ps，未通过实机发布门槛。

## P3-01 · HTTP 未决回执核对

GET 接入崩溃恢复的互斥及成员核对逻辑，恢复只收到清单读取委托。回环测试模拟挂载变化、切换 Engine、读回期间换连接、原证据恢复与终态重复查询，断言四次独立读回、一次派发，查询不重读文件或渲染。Windows Debug 的 --docker-reviewed-recovery-only、--docker-process-recovery-only、--host-storage-only、--docker-observation-only、--docker-resources-only、--observations-only、--docker-compose-code-only 和 --docker-isolated-render-only 通过。真实 Compose v2.40.3 仅执行配置渲染，Engine 仍为夹具。

## P3-01 · 按原编号跨窗口查询

窗口退役清除编号和状态。WindowPreviews.Tests --docker-inventory-only 通过，覆盖 420 宽度输入、无效编号、纠错、未核实阶段、晚到回执和新窗口按原编号查询。Server.Tests --observations-only 回环验证同一 Engine 重新连接可查询，替换 Engine 被拒绝。未连接真实 Engine 或执行真实主机部署。

## P3-01 · 桌面部署确认与丢回执恢复

WindowPreviews.Tests --docker-inventory-only 构建与执行通过。模拟授权拒绝、授权期间文件权限修订变化均未发出 POST。模拟 SDK 在部署后丢失响应，关闭编辑器并刷新清单后仍按原编号读回 Verified，写入计数为一。确认随编辑失效。界面有中英日文案。没有真实密码交互、Engine 写入或跨窗口恢复验收，正式入口仍关闭。

## P3-01 · 评审部署与回执查询边界

Server.Tests --observations-only 通过。回环 HTTP 使用临时 SQLite、模拟授权与模拟 Engine，核对跨角色拒绝、错误提权目标、缺文件授权、同编号意图冲突、独立读回和过期后查询。相同意图重复提交只派发一次。WindowPreviews.Tests --docker-inventory-only 通过，SDK 验证撤销文件权限后仍可按编号查询，拒收其他编号回执。尚未接入正式路由、桌面部署确认、真实提权及 Engine 执行。

## P3-01 · 桌面 Compose 选源与影响评审

[桌面试点](../../Applications/RelaxKonOS.App.Docker/DockerNativeInventoryViewModel.Review.cs) 仅在两份清单完整、归属不冲突且有项目修订时开放选源。支持服务器目录、按行排序的 Compose 文件和环境文件、配置档。拒绝将变量赋值当作文件名。选源后以引用请求评审，按服务展示新增、可能替换、保留孤立成员、端口及卷计数。编辑、切项目、退役窗口和到期使旧评审失效。同项目冲突保留草稿，不自动重试。不提供部署按钮。

Windows Debug，WindowPreviews.Tests --docker-inventory-only 通过。无头窗口检查 420 宽度输入区、宽窄切换。模拟 SDK 检查选源晚到、跨项目响应、过期、错误修订、缺变量和退出清理。中英日 20 个评审键及占位符一致。未切换正式导航和包权限，未联机验收文件选择器。

## P3-01 · 选源与引用评审 HTTP 及 SDK

新增 [选源与评审契约](../../Shared/RelaxKonOS.Protocol/Docker/DockerComposeSourceContracts.cs)。隔离宿主在读取 Engine 前核验 controller 与文件权限，评审只接收目标及选源引用。桌面 SDK 检查 Docker 读取、管理和文件读取授权，拒绝连接或授权修订变化后的结果。正式包未新增授权，未切换路由。

Windows Debug，--observations-only 的回环 HTTP 验证拒绝、缺修订、非法路径、配置变化、到期、额外字段和脱敏冲突。--docker-inventory-only 模拟传输验证资格、请求字段与授权变化。--docker-observation-only、--docker-reviewed-recovery-only、--docker-process-recovery-only、--host-storage-only、--docker-resources-only、--docker-compose-code-only、--docker-isolated-render-only 通过。HTTP 夹具使用模拟用户传输和渲染器，真实 Compose 单独验证。

## P3-01 · Compose 普通用户批量选源读取

用户执行协议 1.18 新增 FileReadPinnedSet，Server 与 Helper 须同步升级。选源通过 [ComposeUserSourceAccess](../../RelaxKonOS.Server/Docker/ComposeUserSourceAccess.cs) 前后核对 Docker 和文件读取授权，以 OS 用户执行封闭请求。拒绝跨作用域、旧版本、越界路径、重复实体、超限与乱序结果。文件身份和用户身份进入选源修订，读取失败不尝试提升。Linux 在降权后读取，Windows 在模拟令牌范围内等待完成，Direct 复用相同文件校验。

Windows Debug，Helper 与 Server.Tests 构建通过。--observations-only、--user-execution-only、--terminal-contract-only、--smb-samples-only、--file-services-only、--host-storage-only、--docker-reviewed-recovery-only、--docker-process-recovery-only、--docker-observation-only、--docker-resources-only、--docker-compose-code-only、--docker-isolated-render-only 通过。授权测试使用真实临时文件和模拟传输，未实测 LocalSystem 模拟用户、Linux 降权及生产选源路由。

## P3-01 · 跨进程恢复锁短暂等待

首次在派发中终止工作进程后，立即核对仍读到 Dispatching。后续三轮未复现。跨进程恢复改为最多等待 200 毫秒取得互斥锁，同进程查询和普通派发不等待。超时仍视作可能在执行，不据此判定已退出。Windows Debug 在选源改造工作区构建后连续五轮 --docker-reviewed-recovery-only 通过，四个中断点共 20 次。

## P3-01 · 桌面原生资源和项目分栏

[隔离视图](../../Applications/RelaxKonOS.App.Docker/Views/DockerNativeInventoryView.axaml) 通过 SDK 只读加载资源和项目，窄窗口改为上下布局。缺源与归属冲突分别提示，卷占用无法核对时显示未知。两栏分别判定完整空、部分、不可用与未支持。覆盖请求取消旧请求，移出视图后清除快照并停用旧实例。不挂载到正式应用导航。

Windows Debug，WindowPreviews.Tests --docker-inventory-only 通过，包括无头窗口 920/420/920 宽度切换、缺失容器来源、空结果、拒绝、晚到响应和实例停用。中英日各 14 个新文案键及占位符检查通过。尚未进行真实窗口及设备验收。

## P3-01 · 原生清单 HTTP 与 SDK 隔离接入

[观察契约](../../Shared/RelaxKonOS.Protocol/Docker/DockerInventorySnapshot.cs) 将同次采集的两份观察结果传给桌面 SDK，校验同批时间、唯一资源键、卷占用和项目成员关联。测试宿主按 DockerRead 与 Engine 授权前后两次核验，客户端权限代理拒绝无读权限或连接已变的结果。仅映射到隔离测试宿主，正式 Docker Manager 尚未启用新接口。

Windows Debug 运行 Server.Tests 的 --observations-only（回环 HTTP）、--docker-observation-only、--docker-reviewed-recovery-only、--docker-process-recovery-only、--host-storage-only、--docker-resources-only、--docker-compose-code-only、--docker-isolated-render-only，以及 WindowPreviews.Tests --docker-inventory-only（模拟传输）通过。未验证正式包到真实 Engine 的联合调用。

## P3-01 · 完成凭据持久化与四个中断点

执行端返回完成凭据后，先检查操作号、Engine、评审指纹、完整容器 ID 与各服务成员数，再将最小成员摘要和 CompletionRecorded 阶段原子写入原受保护记录，保留 Engine 排他。只有已存凭据与独立观察匹配才可转 Verified。恢复不从现有容器或外部效果重新生成凭据。

Windows x64 Debug 重新运行 --docker-reviewed-recovery-only。真实终止测试子进程，预留后为 NotDispatched，开始派发及模拟效果出现但凭据未存时均为 Unconfirmed，凭据落盘后独立回读匹配为 Verified。此结果更新前述三阶段演练的模拟效果判定。损坏密文、改动代次、凭据缺员及重复 ID 均拒绝。--docker-process-recovery-only、--host-storage-only、--docker-observation-only、--docker-resources-only、--docker-compose-code-only、--observations-only、--docker-isolated-render-only 通过。派发和成员事实仍由夹具提供。

## P3-01 · 操作完成凭据与容器独立回读

[回读判定](../../RelaxKonOS.Server/Docker/ComposeReadback.cs) 不再接受单个成功布尔值。核对执行端提供的操作号、Engine、评审指纹及成员证明，再独立读取容器，验证完整 ID、镜像、状态、Compose 来源线索、卷挂载和端口映射。端口协议、目标、地址与发布端口进入观察修订。缺失凭据或不匹配时不得记为成功。

Windows Debug 的 --docker-reviewed-recovery-only、--docker-process-recovery-only、--docker-observation-only、--docker-resources-only、--docker-compose-code-only、--observations-only、--host-storage-only、--docker-isolated-render-only 通过。十组模拟漂移均保持未确认。真实执行端签发与持久化完成凭据仍待实现，当前仅支持核验单副本期望，未验证真实网络连通性或卷内容。

## P3-01 · 部署跨进程中断演练

[原生部署协调器](../../RelaxKonOS.Server/Docker/ReviewedComposeDeployment.cs) 在预留前按操作号取得跨进程互斥锁，持有至终态或待核对状态写入。其他进程只能查询正在派发的操作。恢复取得锁后重新读取持久化状态。首次尝试按命名对象存在性判断，在预留后退出测试中未能恢复，改用互斥锁所有权及遗弃检测。

Windows x64 Debug，--docker-reviewed-recovery-only 通过后连续复跑三轮。真实终止测试进程，预留后未派发记为 NotDispatched，进入派发但无证据记为 Unconfirmed，模拟外部效果存在并匹配操作号记为 Verified。移除源后按原请求重放，无重复写入。--docker-observation-only、--docker-process-recovery-only 通过。原生效果由临时文件模拟，未验证真实 Docker 子进程存活、Linux 锁及服务身份权限。

## P3-01 · 部署预留、回执与中断核对

HostGlobal 迁移 26 新增 docker_compose_operations，仅存原生部署操作证据，不参与资源发现。与按名称管理的 stack-operations.json 分离，不读取旧台账作授权。作用域摘要、唯一操作号和请求摘要防止同号换意图或换号复用评审。未决操作按 Engine 排他，受保护记录保存状态序列和预期服务影响。预留后再次复核，进入派发后不因断连重发。核对不派发写入，同进程仍在派发时不能抢先认定完成。

Windows Debug，--host-storage-only、--docker-observation-only、--docker-resources-only、--docker-compose-code-only、--observations-only、--docker-isolated-render-only 通过。独立 SQLite 和密钥目录验证重复迁移、缺库、并发重试、同号异意图、丢回执、重开台账、拒绝越权与代次损坏。派发和独立回读仍为测试替身。未验证真实进程崩溃、原生完成凭据和旧写通道互斥，不接入生产路由。

## P3-01 · 部署前复核原评审

[复核原型](../../RelaxKonOS.Server/Docker/DockerComposePreview.cs) 解封原主体与目标的评审，核对选源引用、权限、原截止时间、成员及完整资源修订。重新渲染后比较工具摘要、规范化配置和影响，复读文件与清单。仅返回服务端持有的固定输入。尚未缩小依赖范围，无关 Engine 资源漂移也会使评审失效。

Windows Debug，--docker-isolated-render-only 使用独立 Compose v2.40.3 从选源至再次渲染成功。模拟缺卷、渲染期间增卷、换工具、变配置、撤权、跨代次、过期均拒绝。--docker-observation-only、--docker-resources-only、--docker-compose-code-only、--observations-only 通过。未执行部署，尚未接入生产。

## P3-01 · 独立 Compose 程序隔离渲染

[渲染器](../../RelaxKonOS.Server/Docker/IsolatedComposeRenderer.cs) 复核独立程序摘要与输入，使用私有临时目录和固定参数执行 [config](https://docs.docker.com/reference/cli/docker/compose/config/)，清空继承环境，指定未使用的本地 Engine 地址。拒绝与受控环境冲突的变量。输出限长，告警阻断评审。仅按创建清单及文件身份清理，目录非空或身份变化则报告待清理。生产未注册，不能将进程环境隔离视为系统级网络沙箱。

Windows x64 Debug，Server.Tests --docker-isolated-render-only <绝对程序路径> 使用 [v2.40.3 发布清单](https://github.com/docker/compose/releases/download/v2.40.3/checksums.txt) 的 docker-compose-windows-x86_64.exe，SHA-256 为 4c864dd7f879dd40366e087e68a8a02cbcf018be0128867b13369898e67e1532。真实 config 验证有序覆盖、显式变量与 profile、文件选择到评审、错误摘要、无效定义、启动前取消、进程超时及清理。--docker-observation-only、--docker-resources-only、--docker-compose-code-only、--observations-only 通过。未连接真实 Engine，宿主授权和成员为替身，未验证 Linux、进程崩溃残留及部署。测试程序未纳入仓库。

## P3-01 · Compose 只读影响预览

[预览原型](../../RelaxKonOS.Server/Docker/DockerComposePreview.cs) 在管理权限、成员和显式选源复核后检查输入，并对受信渲染器返回的 JSON 检查项目名、服务来源及现有受管资源边界。报告新增服务、可能替换的容器、命名挂载和端口数量、保留的孤立成员。渲染后重新核对选源、成员、授权与期限。评审绑定规范化结果，最长两分钟且不超过选源期限。没有执行入口，未核实原生差异与可恢复性前不能据此部署。

Windows Debug 的 --docker-observation-only、--docker-compose-code-only、--docker-resources-only、--observations-only 和 --nginx-native-only 通过。隔离替身验证未声明服务、非法挂载、异常端口、渲染告警、撤权、源变更和脱敏。尚未接入真实隔离渲染、宿主身份与生产路由，未执行真实 Compose。

## P3-01 · Compose 渲染前输入检查

[输入检查](../../RelaxKonOS.Server/Docker/ComposeInputInspection.cs) 直接使用仓库已锁定的 YamlDotNet。逐文件限定 UTF-8、文档数、嵌套和事件数，拒绝别名、自定义标签和未核验拓扑。只接收显式变量文件的简单赋值，缺变量、重复变量、环境透传、额外文件依赖、构建上下文和绑定挂载均阻断。检查结果仅含修订与问题码，不代替 Compose 合并和渲染。

Windows Debug，--docker-observation-only 内一组允许和 18 组拒绝输入通过，--docker-resources-only、--observations-only 和 --nginx-native-only 通过。未调用实际 CLI。

## P3-01 · 显式选择 Compose 输入

[选源原型](../../RelaxKonOS.Server/Docker/DockerComposeSources.cs) 只读取显式选择的目录、有序定义文件和环境文件。选择及复核均重读项目成员和项目修订，按相同授权范围核对文件身份、祖先及字节。引用使用进程内保护，五分钟到期，不含文件内容。选源成功只说明本轮输入可读取，不证明变量完整、可以渲染或已批准部署。

Windows Debug 的 --docker-observation-only、--docker-resources-only、--observations-only、--nginx-native-only 通过。真实临时文件覆盖顺序、越界、未选 .env、同时间戳修改、同内容替换、撤权及过期。文件授权由测试替身提供，尚无生产身份适配器，未执行 Compose。

## P3-01 · 提取目录句柄检查

将 Nginx 的目录祖先核对、文件身份、拒绝链接与限长读取提取至 [PinnedDirectoryReader](../../RelaxKonOS.Server/Files/PinnedDirectoryReader.cs)。调用方仍需先授权并在正确 OS 身份下运行。Nginx 保留自己的通配规则、事务打开和恢复目录判定。Windows Debug 的 --nginx-native-only、--docker-observation-only、--docker-resources-only、--observations-only 通过，未重跑 Linux 和 Windows 实机事务。

## P3-01 · 跨请求重读引用

本机 Engine 采集每轮独占连接，观察密钥改为进程内共享。同进程同一授权代次的未变资源可跨连接复核，进程重启与作用域变化仍使引用失效。Windows Debug 的 --docker-observation-only 使用两次独立 HTTP 连接比较资源键与修订，连同 --docker-resources-only 和 --observations-only 通过。

## P3-01 · Compose 成员观察与来源分离

[项目观察](../../RelaxKonOS.Server/Docker/DockerComposeObservation.cs) 从同一轮容器事实投影成员，停止容器保留。标签仅供分组，工作目录和有序文件线索不出服务端。缺失项目、服务、目录或文件线索的候选单独保留，同名不同来源标注关联冲突。未选择并验证来源时禁止部署和删除。容器来源失败时项目观察不可用。

Windows x64 Debug，--docker-observation-only、--docker-resources-only、--observations-only 通过。HTTP 夹具补测部分标签，内存样本覆盖同名异根、来源差异、排序稳定性、跨代次和无权推断。尚未实现用户选源、渲染输入核验和操作计划，未切换生产调用方。

## P3-01 · Docker 本机 Engine API 只读采集

[采集器](../../RelaxKonOS.Server/Docker/LocalDockerInventoryReader.cs) 只接受默认 Linux Unix 套接字或 Windows 本机命名管道。按 [Engine API v1.47](https://docs.docker.com/reference/api/engine/version/v1.47/) 使用固定 GET 请求，不读取 CLI 上下文，不启用代理、重定向或断线重连。单响应上限 16 MiB，超时 15 秒。卷挂载按卷名关联。原始命令、其余标签及路径不进入观察结果。未启用生产注册。

Windows x64 Debug，--docker-observation-only、--docker-resources-only 和 --observations-only 通过。回环 HTTP 覆盖固定连接、完整及重复身份、卷警告、重定向和中途断线。未连接真实守护进程，未验证本机管道、Linux 套接字与不同 Engine 版本。

## P3-01 · Docker Engine 资源观察隔离原型

新增 DockerRead 观察策略和独立四类资源读取边界。读取前后核对 Engine 身份，按主机、登录、连接代次和原生身份生成进程内引用。完整容器、镜像和网络 ID 与卷驱动、范围、创建时间分别校验。停止容器仍保护卷。输出不携带宿主挂载路径或 Compose 文件线索原文。未核实来源和归属时不授权部署或删除。

Windows x64 Debug，Server.Tests 的 --docker-observation-only、--docker-resources-only、--observations-only 通过。覆盖模拟 Engine 切换、来源失败、短 ID、重复身份、卷同名重建、排序稳定性、跨主体引用、文件令牌和撤权。尚未接入真实 Engine 读取、Compose 来源解析或生产路由。未验证同一创建时间精度内的卷替换，禁止据此授权删除。P2 正式放行条件不变。

## P2-03b · 撤销 Samba 私有清单读写指令

Server 与 Helper 同步撤销私有列表读取、创建和对应载荷，保留枚举空位。旧配置序列化器只供测试生成历史样本。原生观察失败不能以私有空数组替代，服务控制和凭据指令编号保持不变。外部属性发布保留独立的条件事务，生产尚未放行。

Windows Debug 构建 Helper 和 Server.Tests，主机存储、SMB 样本、文件服务、组件清理通过。未运行 Linux 实机、testparm 或重装验收。

## P2-03b · 撤销直接创建共享入口

删除 POST /shares、直接创建请求和管理器及提供者的对应方法。管理员直接提交返回 405。Windows 通过上下文、评审和条件提交创建。Linux 私有配置写入不再经提供者暴露，Helper 旧指令仍待清理。

Windows Debug 构建 Helper、服务端测试及桌面测试，主机存储、SMB 样本、文件服务、组件清理、桌面文件服务及共享对话框检查通过。未操作真实共享。

## P2-03b · Android 共享创建改用条件提交

Android 不再调用直接创建入口。交互与协议见 Android 自有 SMB 文档。服务端旧创建入口待撤销。

Android 63 项 SMB JVM 测试及操作中心测试通过，设备测试编译通过。覆盖本地 HTTP 请求、路径隔离、预览被篡改、提权后复核及丢失回执恢复。未在设备或真实共享上执行。

## P2-03b · 桌面共享创建改用条件提交

桌面 SDK 撤销 CreateShareAsync。创建表单保留路径警告，按公共契约逐项核对评审，提权后再次核对有效期与草稿，回执不明时只按操作号核实。Android 及服务端旧创建入口仍待迁移。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理、桌面文件服务和对话框通过。覆盖 SID 校验与焦点、篡改预览、确认中改目录、断连、会话失效、未知提交及刷新失败。未写入真实主机共享。

## P2-03b · Windows 创建条件提交

创建意图接入公共评审、提交、日志与审计。名称保留后重验父范围、引用和目录，独占创建后按操作号及候选独立回读。仅报告配置结果。两端仍待切换，原创建入口待撤销。

Windows Debug 主机存储、SMB 样本、文件服务及组件清理通过。隔离执行覆盖无提权、策略漂移、重复请求、名称保留后碰撞、写后漂移、审计失败与回执丢失。未触及真实主机共享。

## P2-03b · Windows 创建候选与策略证明

Helper 只读准备初始描述符，绑定策略、候选和授权。独占创建前重新准备并核对证据，后续回执及独立回读必须与预期摘要一致。生产创建仍待切换到公共评审。

Windows Debug 主机存储、SMB 样本、文件服务和组件清理通过。合成样本验证策略改变、重复及无法解析的主体、空授权与禁用请求拒绝。未运行真实共享写入。

## P2-03b · Windows 共享创建意图与预览

公共预览接口新增 create。只允许父引用、父修订和带目录引用的初始配置，重新核对目录身份及权限、原生清单和会话。返回目标与授权差异，当前阻断条件执行。旧创建调用仍待迁移。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理、桌面文件服务及共享对话框通过。覆盖字段重复、路径混入、缺少策略、名称不符、目录证据变化、清单变化和缺修订。未进行真实创建。

## P2-03b · Windows 创建父范围和目录引用

增加只读 creation-context 路由和桌面 SDK。父修订绑定完整的原生与归属清单，目录引用加密并绑定同一签发代次、身份与会话，不落库。Linux 缺少完整证据时不开放。创建意图、评审和提交仍待接入。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理、桌面文件服务与共享对话框通过。验证空清单、大小写重名、顺序无关、部分列表、跨会话、混用、篡改、过期、读者拒绝及非法字段。未改动真实共享。

## P2-03b · 撤销按 ID 全量更新

移除共享 PUT、管理器和提供者全量更新方法，创建请求使用 CreateFileShareRequest。Windows 退役旧操作号，新增 SmbCreateWindowsShare，仅允许独占新增，移除 502 整体覆盖及对应回滚。Linux 专用配置指令拒绝旧更新枚举。创建仍需父范围和独立评审，生产权限发布器尚未注册。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理、桌面文件服务及共享对话框通过，覆盖管理员旧 PUT 拒绝、重名创建冲突及旧 Helper 指令拒绝。未进行真实主机部署。

## P2-03b · Android 权限差异评审

移动端移除按 ID 全量更新调用，具体契约与交互见 Android 自有 SMB 文档。服务端旧 PUT 待撤销。

Android 61 项 SMB JVM 测试及操作中心测试通过，设备测试编译通过。覆盖本地 HTTP 请求、双修订、提权后变更及未知回执只读核实。未运行设备或真实共享写入。

## P2-03b · 桌面权限编辑器改用差异评审

桌面 SDK 移除 UpdateShareAsync。权限编辑器读取完整 ACL、固定目标和双修订，只提交 SID 差异，嵌套确认后提权，未知回执按原号核对。服务端未注册发布器时阻断，Android 和服务器旧 PUT 迁移待完成。

Windows Debug 桌面文件服务、共享对话框通过。覆盖目标切换、字段锁定、错误权限修订、发布器未开放、确认中修改草稿、刷新失效及回执丢失。未对真实共享写入。

## P2-03b · 权限分派与补偿回执

Windows Helper 接入专用权限提交，服务端发布器按操作号及指纹验证结果。补偿成功独立核对原值，台账仅恢复原指纹，桌面及 Android 区分已恢复与变更成功。生产 Server 未注册该发布器，真实 API 和访问验收待补，旧 PUT 仍待撤销。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理、桌面文件服务及共享对话框通过。覆盖受限指令、错误操作号或指纹、已提交但待核对、补偿成功。Android 59 项 SMB JVM 测试通过，设备测试仅编译。未改动真实共享。

## P2-03b · 权限恢复原值最小化

权限提交在受保护的操作日志中保存变更主体的原授权或原先不存在的事实，核对完成后清除。未改变外部回执或自动重放策略。

Windows Debug 主机存储、SMB 样本、文件服务和组件清理通过。文件服务追加混合新增与撤销样本，重开日志核对原值、无关授权排除、成功清理与回执脱敏通过。

## P2-03b · Windows 权限执行器与受限补偿

Windows 权限评审绑定策略、共享标志、候选及 SID 差异。执行器使用 1501 级别设置共享安全描述符，失败时仅在写后证据仍匹配的情况下补偿。生产分派仍限只读评审。

Windows Debug 主机存储、SMB 样本、文件服务及组件清理通过。合成样本覆盖 SID 不可解析、标志或策略变化、提交后外改、健康失败、补偿前路径漂移和回执丢失。没有调用真实共享写入接口。

## P2-03b · 权限条件提交与写后核验

独立权限 apply 接口及桌面 SDK 已接入授权、提权、评审复核、目标排他、日志、归属及审计流程。权限操作摘要绑定引用与主体差异，独立回读对照完整授权和目录。仅隔离测试注册执行器。生产执行器、两端编辑器、旧 PUT 撤销仍待完成。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理、桌面文件服务与共享对话框通过。覆盖无提权、重复字段、跨种类评审号、收据冲突、重复提交只执行一次及无关授权丢失后保留待核对状态。未改动真实 ACL。

## P2-03b · Windows 独立权限评审

新增按 shareRef 预览权限变化的 HTTP 接口、桌面 SDK 及只读 Helper 指令。复核目标和权限双修订、完整原生观察、创建收据与目录证据。签名绑定候选指纹及执行决定。独立提交和两端编辑器尚未接入，评审明确阻断执行，未撤销旧 PUT。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理、桌面文件服务及共享对话框通过。覆盖未授权、重复字段、缺修订、目录和收据冲突，使用合成描述符与受控传输，未读写真实共享。

## P2-03b · Windows 按 SID 计算候选权限

WindowsSharePermissionPlan 在内存中核对原始指纹及每个主体的原授权。拒绝重复、无变化、无效授权、访客策略及清空 DACL，按确定顺序重建后再次核对完整授权，输出预期和候选指纹。未接入生产分派，未替代目录安全修订、评审及实际写后回读。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理通过。合成描述符验证新增、修改、撤销、顺序一致、其他 SID 保留及过期拒绝。

## P2-03b · Windows 共享权限无损检查

Helper 返回当前权限投影能否逐字节还原完整原始描述符。无法还原时保留观察结果，服务端拒绝登记，执行端重新检查。此项不替代权限修订和按 SID 的差异评审。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理通过。合成样本覆盖特殊掩码、重复 SID、继承、所有者变化以及缺少或矛盾的 Helper 证据。未修改真实共享或目录 ACL。

## P2-03b · 撤销按 ID 直接移除共享

删除 HTTP DELETE、SDK、提供者及两端对应操作，Linux Helper 不再接受旧删除枚举值。移除评审仍返回身份连续性阻断依据。Linux 已安装包管理员验收改为只读检查，原隔离写入链路待新意图完成后补验。

Windows Debug 主机存储、SMB 样本、文件服务、组件清理、桌面文件服务、共享对话框通过，含旧 Helper 指令拒绝和管理员旧地址请求拒绝。Android SMB 和操作中心 JVM 测试通过，设备测试仅编译。未运行 Linux 实机或真实共享变更。

## P2-03b · 共享能力按动作拆分

移除混合能力字段。桌面与 Android 按原生枚举、权限读取、配置评审、创建、权限修改、移除及服务控制分别判断。管理器在锁内复核直接写入能力，Linux 不开放旧共享写入，两平台均不授权直接移除。旧路由及 Windows 创建、授权意图迁移仍待完成。

Windows Debug 通过主机存储、SMB 样本、文件服务、组件清理、桌面文件服务及共享对话框测试。Android 58 项 SMB JVM 测试通过，设备测试仅编译。未执行真实共享写入。

## P2-03b · Linux 条件替换与服务核验适配器

外部候选在 Helper 锁内从实际入口重新计算，复用受限文件替换、testparm、实例检查和服务健康检查。Helper 与 Server.Tests Debug 构建及四组专项通过。新增样本验证更换祖先文件身份使原预览失效。Linux 文件系统与真实服务尚未验收，未开放生产派发。

## P2-03b · Samba 外部补丁发布与补偿事务

Windows AMD64 Debug 四组服务端专项通过。--smb-samples-only 使用内存文件和服务替身，覆盖运行及停服、校验失败、主文件并发改动、实例变更、断连后补偿、真实入口校验失败、同内容换 inode、回滚候选失败。无系统服务或共享写入，生产发布仍未开放。

## P2-03b · Samba 隔离原生校验执行器

Windows AMD64 Debug Helper 与 Server.Tests 构建及四组服务端回归通过。专属变更和回滚统一使用完整配置图验证副本，健康检查按实际服务入口核验。新增 --smb-testparm-only 已编译，当前没有 Linux testparm 或远程验收连接，未运行原生校验及服务重载。

## P2-03b · Samba 外部补丁完整候选图

Helper 和 Server.Tests 构建及四组服务端专项通过。嵌套绝对 include 样本验证两次重新展开、原始换行与同名注释不变、隔离路径不进入待写字节、错误入口及相对路径拒绝。只验证内存结构，不代表真实 testparm 已通过。

## P2-03b · Samba 停服时仅验证磁盘配置

Helper 与 HTTP 同步回执明确区分 configurationOnly。Windows AMD64 Debug 服务端四组与桌面两组专项通过。注入调用验证运行态重载和前后复核、停止态不调用重载与健康检查、服务身份改变禁止重载。缺失或错号回执不报告成功。未执行 Linux 真机服务启停。

## P2-03b · Samba 专属变更绑定实际服务入口

Helper 对已有入口及专属候选分别建图。Windows AMD64 Debug 四组服务端专项通过，覆盖入口不匹配、重复段、额外 include、copy、伪造暂存路径及注释中的同名路径保持不变。运行态路径已接入服务身份复核，真实 Linux testparm 和重载待验。

## P2-03b · 共享来源与归属提示

Windows AMD64 Debug 桌面 FileServices.Tests 和 WindowPreviews.Tests --file-share-dialog-only 通过。选中行明确区分外部定义与已记录共享，未知或专属文件不再被笼统归为外部。

## P2-03b · Samba 静态共享来源与预览资格

Windows AMD64 Debug 四组服务端专项通过。覆盖专属文件可达与不可达、混合段禁止外部补丁、原生路径不外泄，以及 HTTP 列表到属性预览的 noRecord 传递。有效访问与完整候选仍未验证，提交保持阻断。

## P2-03b · Samba 子配置读取故障隔离

Windows AMD64 Debug 四组服务端专项通过。内存配置树覆盖子文件拒绝访问、编码损坏、缺失及动态 include，保留前后静态共享，忽略归属不明的路径并阻止生成变更候选。主入口拒绝访问仍报告不可用。Linux 现场权限测试待验。

## P2-03b · 审计缺库保护与写后失败区分

Windows AMD64 Debug 四组服务端专项和桌面两组专项通过。临时 HostGlobal 缺库未生成文件、未派发变更。SQLite 触发器模拟写后审计失败，核对原操作号和执行结果，验证保留清理与插入共同回滚。审计可用性检查不保证后续写入成功。

## P2-03b · Windows 备注与权限更新分离

Server 和 Helper 拒绝旧更新通道修改备注，托管备注改用创建凭据绑定的条件评审。Windows AMD64 Debug 四组服务端专项、桌面 FileServices.Tests 和 WindowPreviews.Tests --file-share-dialog-only 通过。隔离发布器覆盖替换创建凭据、原生提交、台账失败、审计失败和回执判定。生产发布器仍未开放，Windows 真实备注写入与补偿尚未验收。

## P2-03b · Windows 新建前独占登记与条件确认

HostGlobal v25 持久化创建号、首次指纹和待核对号。Helper 写后回执绑定操作号。Windows AMD64 Debug 服务端四组通过，包含 SQLite 名称及操作号排他、重开后的条件更新、迟到回执、历史记录无凭据、创建后并发改写和原生行消失后禁止重建。新凭据不证明身份连续性，不能用来放开删除。托管创建尚未统一接入客户端评审与操作查询，实机未验。

## P2-03b · Windows 移除必须验证身份连续性

原生名称和指纹相同仍不能排除同名重建，移除决策不放行。删除 Helper 旧操作及新建健康失败后按名称删除的补偿路径，保留只读移除评审和未核对现场。保留退役枚举空位以防误解释其他操作。Windows AMD64 Debug 四组服务端专项通过，覆盖匹配台账也禁止删除、未改变台账和部分枚举仍为未知。Helper 和 Server 需配套部署，未在主机执行删除。

## P2-03b · Windows 归属查询不创建数据库

Windows AMD64 Debug，host-storage、smb-samples、file-services、managed-component-cleanup 四组通过。真实临时 SQLite 文件名包含分号，写入归属与未决操作后保留原库并在同一路径迁移新库。原服务实例读取新库未复用旧归属或操作号，缺库读取没有创建文件。另覆盖 memory 提供程序、取消、不可用台账不丢原生行且禁止创建。尚未在真实主机执行卸载或修改系统共享。

## P2-03b · 跨窗口查找未决共享操作

新增仅返回当前授权范围操作号的分页查询，桌面按需发现并复用单号查询。Windows AMD64 Debug 下 host-storage、smb-samples、file-services、managed-component-cleanup 和 FileServices.Tests 通过。覆盖 34 条未决记录分页、不同账号/设备/工作区、重新打开记录库、HTTP 权限和缓存、桌面新窗口核对与禁止重发。初次窄窗口检查失败，调整详情滚动区域后 WindowPreviews.Tests --file-share-dialog-only 通过。真实主机恢复演练待补验。

## P2-03b · 共享观察脱离托管能力门控

Windows AMD64 Debug FileServices.Tests 与 WindowPreviews.Tests --file-share-dialog-only 通过。关闭托管共享能力后原生列表、独立的服务操作与外部属性评审可用，托管创建仍被禁用。移动端同步约束与测试见 Android 自有 SMB 文档和测试。

## P2-03b · 桌面端外部属性条件提交与回执查询

Windows AMD64 Debug FileServices.Tests 和 WindowPreviews.Tests --file-share-dialog-only 通过。测试替身覆盖确认取消、确认中改稿、提升、提交丢回执、同号查询、审计缺口、原生已提交待核对、仅配置生效及验证完成。只在当前窗口保留待核对操作号；跨窗口恢复待接入。生产发布器仍未放行，无实际共享写入。

## P2-03b · 冲突后保留草稿并重新核对现场

Windows AMD64 Debug FileServices.Tests 和 WindowPreviews.Tests --file-share-dialog-only 通过。模拟 409、404、同名异路径、刷新失败及恢复、未改字段现场更新、会话失效。恢复后预览仅携带修改字段和新引用、新修订，无写入。

## P2-03b · 桌面端外部属性差异预览

Windows AMD64 Debug FileServices.Tests 与 WindowPreviews.Tests --file-share-dialog-only 通过。覆盖 Windows 仅备注、Samba 仅读写标记、返回字段替换、草稿改回原值后延迟响应作废及冲突零写入。预览使用当前引用和修订，不发起主机提升。冲突后手动刷新仍会清空草稿，跨刷新差异复核、实际提交及设备验收待完成。

## P2-03b · 桌面端隔离 Samba 账号读取失败

账号请求网络失败、超时、服务端 5xx 或 JSON 损坏时显示最新共享，清除账号与选择，保留草稿并阻止管理操作，完整刷新后恢复。403 仍阻断整次刷新。Windows Debug FileServices.Tests 和 WindowPreviews.Tests --file-share-dialog-only 通过。

## P2-03b · Windows 备注局部变更核验

Windows AMD64 Debug，Helper 和 Server.Tests 构建通过，host-storage、smb-samples、file-services、managed-component-cleanup 四组通过。合成共享覆盖拒绝与继承 ACE、顺序和路径漂移、策略变化、回读失败、健康失败补偿及并发修改保护。新 Helper 仅开放只读预览，未改动现场共享。真实 Windows Server 的 1004 写入和回滚保真待补验。

## P2-03b · 受评审的外部属性条件提交

Windows AMD64 Debug，Helper、Server.Tests、客户端 FileServices.Tests 和 WindowPreviews.Tests 构建通过。--host-storage-only、--smb-samples-only、--file-services-only、--managed-component-cleanup-only、FileServices.Tests 全套及 --file-share-dialog-only 通过。隔离发布器与 SQLite 验证锁内重审、提升、重复请求、断连、审计失败、回执丢失和目标冻结。回环 HTTP 验证重复字段、无提升和未放行候选不会受理。仅测试发布器执行成功路径，尚未注册生产原生发布器，未完成旧入口切换、创建删除与权限变更。

## P2-03b · 跨实例未决操作核对

Windows AMD64 Debug，Helper、Server.Tests、FileServices.Tests 构建，--host-storage-only、--smb-samples-only、--file-services-only、--managed-component-cleanup-only 和客户端 FileServices.Tests 全套通过。使用独立日志实例、同一 SQLite 文件和密钥验证旧实例不能推进阶段。回环 HTTP 查询不再对遗留操作持续返回 202，覆盖不完整时不推断目标消失。前后修订匹配、漂移或目标缺失均不触发重放。未做真实主机进程中断或文件发布。

## P2-03b · 受保护的操作记录与状态查询

HostGlobal v24 新增 smb_share_operations。Windows AMD64 Debug，Helper、Server.Tests、FileServices.Tests 和 WindowPreviews.Tests 构建通过，--host-storage-only、--smb-samples-only、--file-services-only、--managed-component-cleanup-only、客户端 FileServices.Tests 全套及 --file-share-dialog-only 通过。真实 SQLite 和临时密钥测试重开、意图去重、同目标互斥、阶段代次、审计失败与结果未知保留。回环 HTTP 验证权限、404、202、脱敏与查询不重放。测试记录由隔离测试写入，生产提交链、重启现场比对及故障补偿尚未接入。

## P2-03b · 属性与移除变更预览

Windows AMD64 Debug，Server.Tests --smb-samples-only、--file-services-only、--managed-component-cleanup-only，客户端 FileServices.Tests 和 WindowPreviews.Tests --file-share-dialog-only 通过。回环 HTTP 以生产路由及模拟 Linux 传输验证管理授权、严格字段、目标重读和内存候选，无真实系统写入。会话测试覆盖缺失修订、旧修订、意图变化、过期引用和移除保留目录。预览仅报告差异和未放行原因，尚未替换现有写入入口。Android 观察结果契约修正已另提交，45 项 SMB 单测通过，设备测试仅编译。

## P2-03a · Linux 受限候选预览

Windows AMD64 Debug，Helper 和 Server.Tests 构建及 --smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。SmbPreviewLinuxPatch 只接收目标标识、服务及图修订和属性差异。样本覆盖服务实例变化、名称替代标识、继承拒绝、候选摘要及重载提示。尚未在 Linux 运行 Helper、testparm 或发布。

## P2-03a · Samba 条件属性补丁

Windows AMD64 Debug，Helper 和 Server.Tests 构建，--smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。静态来源图修订纳入展开次序、原始字节、来源位置、段上下文与缺口。候选仅改唯一显式字段并重新解析核对。测试覆盖同值兄弟段、混合换行、BOM、反向别名、重复键、继承拒绝、输入变化失效和字节级还原。仅验证内存候选，尚未执行 testparm 或原生发布。

## P2-03a · 有效身份目录权限与独立修订

Windows AMD64 Debug，Helper 和 Server.Tests、客户端 FileServices.Tests 与 WindowPreviews.Tests 构建通过。--user-execution-only、--terminal-contract-only、--host-storage-only、--smb-samples-only、--file-services-only、--managed-component-cleanup-only、客户端 FileServices.Tests 全套及 --file-share-dialog-only 通过。Windows 本地临时目录实读句柄及权限摘要，模拟授权缺失、执行拒绝不提升、二次读取目录替换冲突。用户执行协议 1.17，Server 与 Helper 必须同步更新。未实测 LocalSystem 模拟身份、Linux 降权与 ACL 扩展属性，未改动主机共享或目录权限。独立评审与写入仍待实施。

## P2-03a · 作用域引用与只读权限详情

Windows AMD64 Debug，Server.Tests 的 --smb-samples-only、--file-services-only、--managed-component-cleanup-only，FileServices.Tests 全套及 WindowPreviews.Tests --file-share-dialog-only 通过。列表和详情接入 ObservationScope，测试跨主机、主体、设备、工作区和会话拒绝，过期及名称输入不读提供者，读取中登出丢弃结果。桌面复选同一共享也会拒绝迟到回包。只读引用五分钟有效，不授权变更。目录 ACL 与完整权限修订未取得，权限写入不开放。未验证真实系统 ACL 或实机登录流程。

## P2-03a · Linux 原生磁盘共享发现

Windows AMD64 Debug，Helper、Server.Tests、FileServices.Tests、WindowPreviews.Tests 构建，--smb-samples-only、--file-services-only、--managed-component-cleanup-only、客户端 FileServices.Tests 全套及 --file-share-dialog-only 通过。系统模式的普通列表改用 SmbObserveLinuxShares，样本覆盖显式入口、编译默认值、服务与进程冲突、停止状态、路径授权、隐藏与重复段、静态继承、未知字段及输出脱敏。未连接 Linux 主机，真实 systemd、smbd 编译信息、openat/statx、权限与服务重载仍待验。当前只报告磁盘定义，不能证明实际访问和管理权，桌面共享写入仍关闭。Helper 与服务端须同步更新。

## P2-03a · 共享列表接入公共观察结果

Windows AMD64 Debug，--smb-samples-only、--file-services-only、--managed-component-cleanup-only、FileServices.Tests 全套及 WindowPreviews.Tests --file-share-dialog-only 通过。GET shares 和 SDK 统一返回 Observation<FileShareItem>，已同步服务端和桌面。模拟台账中断、分页缺失、读取权限限制、局部列表保留和完整刷新恢复。Linux 目前仅有专属文件证据，桌面共享写入暂时关闭。真实原生来源、授权目标引用与变更评审未放行。

## P2-03a · Windows 原生指纹与写后复核

Windows AMD64 Debug，Helper、Server.Tests 构建及 --host-storage-only、--smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。指纹纳入完整描述符摘要、备注及原生属性。更新和删除前按旧指纹条件登记待核对，SQLite 重开后仍阻断。写后 Helper 指纹须与独立回读匹配，模拟并发备注变化、描述符变化和不可读均未认领。更新补偿保留原始描述符，删除失败不按名称重建。旧简化指纹不会自动升级，Server 与 Helper 同步更新。未对真实共享写入。仍需身份连续性、独立评审、局部备注发布和真实 Windows Server 故障验证。

## P2-03a · Windows 共享更新固定名称和路径

Windows AMD64 Debug，Helper、Server.Tests 和 FileServices.Tests 构建通过。--smb-samples-only、--file-services-only、--managed-component-cleanup-only 及完整 FileServices.Tests 通过。桌面锁定已有 Windows 共享名称与路径，拒绝手工改动草稿后提权。Server 拒绝更名和改目录，Helper 移除更新时删除重建的分支，携带旧快照而目标消失时返回冲突。未执行真实共享写入，描述符无损局部更新、身份连续性与原生复核仍待完成。

## P2-03a · Windows 原生分页与安全描述符证据

Windows AMD64 Debug，Helper、Server.Tests 构建和 --smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。Windows 独立使用 SmbObserveWindowsShares，普通列表限制页数、游标、条目与编码体积。合成分页验证中断保留、重复名称、隐藏与特殊类型过滤、空及缺失 DACL、拒绝掩码与 ACE 顺序变化，部分枚举拒绝创建。Server 与 Helper 须同步更新。未调用真实 NetShareEnum，单项原生复核、目录权限、部分结果向客户端展示与实机验收待完成。

## P2-03a · Windows 全机策略只读隔离

Windows AMD64 Debug，Helper 和 Server.Tests 构建及 --smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。移除共享操作与服务控制的全机策略写入及对应 Helper 操作，保留检测和既有策略台账。模拟传输验证共享创建仅发送一次目标请求，服务控制未写策略记录。Server 和 Helper 需同时升级。未部署，Windows Server 实机策略前后对照待验。

## P2-03a · Samba 字段来源与局部编辑定位

Windows AMD64 Debug，Server.Tests 构建及 --smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。按展开顺序分列共享显式值和全局值，保留用户与读写列表来源，识别反向别名。继承、重复、来源变化或重复引用的字段不提供独立编辑位置。该判断仅用于静态配置，不证明账号有效访问权或授予写权限。

## P2-03a · Samba 静态来源图

Windows AMD64 Debug，Server.Tests 构建和 --smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。内存授权样本验证 UTF-8 字节范围、BOM、混合换行、续行、重复键、重复引用上下文、不可达专属文件、动态来源、循环、缺失、超限、读取中变化。仅解析静态来源，不能证明服务生效或共享完整覆盖。真实服务入口、逐跳文件身份与路径授权待接入。

## P2-03a · 卸载引用与所有权分离

Windows AMD64 Debug，Server.Tests 构建以及 --smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。维护入口不再调用业务列表或按 Managed 删除。模拟完整与不完整覆盖、目录及物理路径交叉、孤立或失效收据、重验时覆盖变化和个人模式。真实平台物理解析、来源覆盖和收据查询未接入，系统模式选择 SMB 清理或完整删除数据会阻断。仅验证模拟候选，未执行卸载，脚本和真实清理交 P5。

## P2-03a · Linux 单目标写入隔离

Windows AMD64 Debug，Helper 和 Server.Tests 构建通过，--smb-samples-only、--file-services-only、--managed-component-cleanup-only 通过。删除 Linux 整表写入接口，变更仅携带单个目标与私有清单修订。Helper 复核原字节，普通操作禁止修改主配置、建立锚点、覆盖外部段或改变全局访客策略。只支持已集成的可核实专属文件，无锚点时普通创建将被拒绝。Server 和 Helper 契约同时变更，不可混合部署。Linux 实际文件权限、testparm、服务与并发故障待实机验证。未切换原生发现生产路径。

## P2-02b · 运行中 HTTPS 对照站点

Windows AMD64 NTFS，Server.Tests --nginx-windows-reload-only（UseAppHost=false），固定 1.30.6、动态回环端口、独立 Job、临时自签证书和空操作库。错误叶证书指纹被拒绝，四次重载均检查 HTTP 和 HTTPS 对照站点。失败补偿 b56cf0f6ccbe46418340cce098512d66 恢复图 7424d72b34e9，修改 49e01c587fef4db78904d6902905dddb 得到图 1eb8ae8e876c，删除 c08ee0ecead74784a5fd56106f4d5a91 得到图 4e1af8031810，证书和内容文件保留，临时进程组退出。仅验证对照站连续性，证书续期与跨实例联动仍待补验。

## P2-02b · Windows 工作进程代次核验

Windows AMD64 NTFS，Server.Tests --nginx-native-only、--nginx-windows-reload-only 通过。服务端持有专用 Job 内受信工作进程句柄，重载后要求旧进程退出、新代次与监听归属通过。不同 Job 和已退出的代次均未触发派发。实测补偿 bd95b3089d6f429a92f6cde7b3d2f859、修改 41d58835ded84e21a2e666235e7fdb34、删除 e0d7ba0bab544090843bb04f8a8e0edc。应用于受信单工作进程的隔离运行场景，生产信号派发未切换。

## P2-02b · Windows 运行实例重载与业务补偿

Windows AMD64 NTFS，2026-12-16，Server.Tests Debug（UseAppHost=false）--nginx-windows-reload-only 使用固定 nginx/1.30.6，测试进程当前用户、专用 Job、临时独立目录、空操作库、IPv4 回环，真实 nginx -t、-s reload、工作进程代次更换与 HTTP 请求。以下为配置图 SHA-256 前缀。

| 操作号 | 图变化 | 证据 |
| --- | --- | --- |
| 66d75dab54924675a8f279f4b69f874e | 2ae8b6cd3d4c → 2ae8b6cd3d4c | 故意指定错误响应，首次重载后业务验证失败，恢复配置并再次重载，旧站与对照站正常 |
| ddcadc6f5e1d42e8bae39305d708892f | 2ae8b6cd3d4c → 698113b85eed | 修改域名后旧域名回到指定默认内容，新域名命中原站点内容 |
| 07940565bd9340c5ad2c3ffa1a5e5d59 | 698113b85eed → 97e80cbce903 | 删除后命中指定默认内容，保留目录与文件，对照站不变 |

三项重试均未重复派发。共四次重载，Job 退出已确认。服务注册、生产授权、TLS 重载与 Linux 尚待补验。

## P2-02b · Windows 回环监听归属

Windows AMD64 Debug，Server.Tests --nginx-native-only（UseAppHost=false）通过。在隔离 HTTP 和 HTTPS 监听上通过 Windows IP Helper 复核端口归属、主进程创建时间和程序路径。错误代次和错误映像均拒绝。仅允许精确回环绑定。

## P2-02b · 保留回环监听地址

Windows AMD64 Debug，Server.Tests --nginx-native-only（UseAppHost=false）、WindowPreviews.Tests --nginx-native-only、--current-nginx-only 通过。允许独立字面量 127.0.0.1 和 [::1] 端口修改，按数字端口判断命名冲突，原字节补丁拒绝移除地址前缀。带监听选项、非回环地址等继续只读。

## P2-02b · 切换前校验失败单独回执

Windows AMD64 NTFS，Server.Tests（UseAppHost=false）--host-storage-only、--certificate-renewal-records-only、--certificate-binding-only、--nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only、--nginx-ntfs-validation-only <固定归档> 与 WindowPreviews.Tests --nginx-native-only、--current-nginx-only 均通过。实际 Nginx 1.30.6 拒绝测试无效指令，HTTP 返回 422 ValidationFailed 且保留原图修订；客户端测试验证不触发提升重试。

## P2-02b · Windows 固定归档真实入口校验

Windows AMD64 NTFS，Server.Tests --nginx-native-only、--nginx-ntfs-validation-only <本地已固定归档绝对路径>（UseAppHost=false）通过。测试再次按 WindowsManagedRuntimeDefaults 核对 nginx/1.30.6 官方归档 SHA-256，只提取指定程序并逐次校验映像。使用独立临时前缀和完整 events/http 入口，真实 nginx -t 验证 4 次候选、5 次切换或补偿后的配置。首次发现缺 temp 父目录会导致语法正确但入口校验失败，已在专用测试前缀提供 logs 和 temp。未启动服务，未覆盖任意外部配置隔离、运行中重载和系统身份矩阵。

## P2-02b · 加密切换回执与磁盘重启核验

Windows AMD64 NTFS，Server.Tests（UseAppHost=false）--host-storage-only、--certificate-renewal-records-only、--certificate-binding-only、--nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only 通过。切换和补偿分目的加密并独占落盘，重新打开实际密钥环和中断日志副本，核对完整图、原物理身份、权限与回执。回执被篡改、出现意外补偿记录、第三方改写均保留屏障且不重放。服务状态及真实入口验证仍由停止实例夹具提供。

## P2-02b · 事务内复核完整配置图

Windows AMD64 NTFS，Server.Tests --nginx-native-only（UseAppHost=false）通过。加密快照记录评审入口与候选图修订，Windows 事务对比原图、暂存候选图及提交后磁盘图，持有依赖文件与目录句柄。测试父入口变化、通配目录新增、候选摘要不匹配时丢弃事务内写入，补偿前其他文件漂移保留现场。目录句柄不能阻止新增条目，提交后不一致按结果未知处理。

## P2-02b · Windows 单文件条件事务

Windows AMD64 NTFS，Server.Tests --nginx-native-only（UseAppHost=false）通过。隔离 Kestrel 和临时 include 文件使用事务句柄核对路径链、实体、原字节与安全属性，事务内回读再提交。覆盖占用写入者、属性漂移、同内容换实体、非评审字节、外部修改阻止补偿和精确恢复。仅针对支持 [CreateFileTransactedW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-createfiletransactedw) 的环境，微软不建议将其作为通用依赖。不可用时拒绝，不退回普通覆盖。生产执行与完整图联动尚未放行。

## P2-02b · 进程证据与重载计划一致性

Windows AMD64 Debug，Server.Tests（UseAppHost=false）--host-storage-only、--certificate-renewal-records-only、--certificate-binding-only、--nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only，WindowPreviews.Tests --nginx-native-only、--current-nginx-only 通过。实例观察区分运行、停止、未知。未知禁止评审，运行必须有重载与业务探测，停止禁止重载。同源进程代次冲突或同时出现停止和运行证据时标记分歧。尚未完成真实 OS 进程验收。

## P2-02b · Windows 服务与主进程关联

Windows AMD64 Debug，Server.Tests --nginx-native-only（UseAppHost=false）通过。Windows 适配器使用项目集中管理的 System.Management 查询指定服务和其主进程，复核服务代次、PID、创建时间、实际映像与命令行。样本覆盖停止、PID 变化、映像与命令不符。未对真实服务执行 WMI 验收，包装器及独立子进程保持未确认。

## P2-02b · Linux 服务与主进程关联

Windows AMD64 Debug，Server.Tests --nginx-native-only（UseAppHost=false）通过。Linux 适配器限定 nginx.service 和绝对路径 systemctl show，核对 MainPID、InvocationID、启动时刻、程序实体和参数，区分停止、过渡、超时与证据不完整。进程标题仅与已知参数精确比对，不重新分词。-e 变化参与分歧判断。仅测试状态和参数解析样本，真实 systemd、procfs、权限及服务重启待 Linux 补验。

## P2-02b · 短期目录引用与权限复核

Windows AMD64 Debug，Server.Tests --nginx-native-only（UseAppHost=false）、WindowPreviews.Tests --nginx-native-only、--current-nginx-only 通过。临时目录、LocalFileService 和隔离 Kestrel 验证物理目录替换、撤权、超时、跨实例和跨会话拒绝。桌面文件选择器代理测试覆盖取消、SSH 来源阻断、文件读取权限复核。目录令牌只在当前进程有效。生产可发布目录范围和工作进程访问证明尚无提供方，未启用生产写入。

## P2-02b · 桌面评审和操作追踪

Windows AMD64 Debug，WindowPreviews.Tests --nginx-native-only、--current-nginx-only 通过。Avalonia 无窗口测试覆盖静态站点创建草稿、字段选择、显式确认、变更与到期作废、冲突保留文本、断线查原号、切换实例后恢复待查号、删除待恢复、重读失败标记时间和撤权后迟到结果。中英日资源同步。单字段编辑和目录授权回调仅接入隔离视图，未联调真实目录选择或生产包。

## P2-02b · 空配置父修订与创建目标

Windows AMD64 Debug，Server.Tests --nginx-native-only（UseAppHost=false）、WindowPreviews.Tests --nginx-native-only、--current-nginx-only 通过。WebServerSiteObservation 保留集合的修订和可选创建目标。隔离 Kestrel 删除最后一个站点再评审、创建并重读首站，读权限不提供创建引用，preview 动作不代表可直接写入。目录引用由授权夹具签发，生产目录选择器未接入。

## P2-02b · 隔离 SDK 与桌面能力代理

Windows AMD64 Debug，WindowPreviews.Tests --nginx-native-only、--current-nginx-only 和 Server.Tests --nginx-native-only（UseAppHost=false）通过。隔离 INativeWebSites 支持观察、预览、提交、删除和查询。测试验证读与管理权限、提升重试复用操作号、普通拒绝不重试、跨会话返回丢弃、错操作号和不完整验证回执拒绝。生产 SDK、清单与路由未切换。

## P2-02b · 受控回环业务核验

Windows AMD64 Debug，使用 dotnet run --no-build -p:UseAppHost=false --project Tests/Server/RelaxKonOS.Server.Tests -- 加各筛选项，--host-storage-only、--certificate-renewal-records-only、--certificate-binding-only、--nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only 通过。当前环境默认 apphost 创建临时 Schannel 用户密钥被拒，直接 dotnet 托管同一程序集通过。真实 Kestrel 回环 HTTP/HTTPS 核验 Host、SNI、TLS 叶证书指纹、精确响应、对照站点、禁止跳转和响应上限。通用 200 不证明删除。运行实例评审绑定探测计划，平台需在探测前后证明监听归属。未验证真实 Nginx 重载或系统监听归属。

## P2-02b · 本地执行与真实临时文件回滚

Windows AMD64 Debug，Server.Tests --host-storage-only、--certificate-renewal-records-only、--certificate-binding-only、--nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only 通过。隔离 Kestrel 通过本地执行器加密快照，临时文件测试适配器实际修改监听端口并重新发现，拒绝旧修订，删除校验失败后从快照恢复原字节，删除成功后重查为空。独立测试确认调度前丢失快照或属性变化会阻断切换。测试适配器仅操作测试文件，尚未实现生产原子替换、等价隔离视图和真实重载探测。

## P2-02b · 受保护原文快照

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。真实临时配置与独立 Data Protection 密钥环验证原字节、物理身份、路径戳、所有者、组、DACL 和文件属性回读，快照只授予当前用户，重复创建、错执行身份、操作号移植、密文篡改、配置范围内保存均拒绝。Linux uid/gid、mode 与 POSIX ACL 采集尚待实机补验，遇未支持的扩展属性拒绝。尚未启用生产密钥环或执行器。

## P2-02b · 启动只读核验

Windows AMD64 Debug，Server.Tests --host-storage-only、--certificate-renewal-records-only、--certificate-binding-only、--nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only 通过。用中断阶段的真实日志副本和模拟执行证据验证原值未切换、停止实例候选已验盘、运行实例重载与路由确认、原配置补偿。错操作号、未静止、权限不明、图漂移、未知重载、候选回执误用于补偿均保持屏障。启动不重放写入，缺少受信执行端时维持待恢复。

## P2-02b · 隔离提交和操作查询

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。Kestrel 与 HostElevationSessionStore 验证实例级提升、缺修订 428、删除意图和路径、并发重复 202 + Location、终态幂等、异内容 409、跨工作区隔离。操作日志分别记录候选切换、验证、重载及请求证据。测试执行器模拟停止实例，未执行真实主机切换。

## P2-02b · 原生站点事务与重启屏障

Windows AMD64 Debug，Server.Tests --host-storage-only、--certificate-renewal-records-only、--certificate-binding-only、--nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only 通过。真实操作日志配隔离执行器，覆盖同号幂等与冲突、停止仅验盘、切换冲突、重载与请求失败补偿、外部漂移拒绝恢复、未知回执、审计写失败和逐阶段日志重启。切换可能已发生时保留屏障，未证明跨会话物理实例等价前按全机串行处理。尚无真实系统执行器、受保护快照、现场比对恢复或生产注册。

## P2-02b · 隔离 HTTP 预览

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。POST /{id}/sites/preview 在隔离 Kestrel 上验证端口差异、执行计划漂移冲突与配置原文不变。会话层验证缺少 files.write 时不访问全机清单。两轮授权分别构图并用同一评审复核。执行授权由测试夹具提供，生产尚无全机授权提供方，未注册生产路由。

## P2-02b · 跨实例独占性和脱敏差异

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。隔离夹具验证完整清单缺图拒绝、共享物理文件禁写、重载要求变化使评审失效。域名和端口显示差异，目录与上游值隐藏。尚未验证真实主机清单完整性。

## P2-02b · 意图校验与预览绑定

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。隔离内存验证重新解析引用、候选覆盖图、类型化值、独立目录授权、删除依赖限制、跨字段篡改、冲突检测、读期间变化及五分钟失效。ReviewId 按作用域、实例、执行计划、意图及前后修订签名，预览不写生产文件。尚未接入生产提交或 Helper。

## P2-02b · 原文字节补丁原语

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。隔离内存验证多个不同长度参数变更、保留引号和 CRLF、中文注释、相邻块和代理尾斜杠。拒绝重复字段、跨站点词、指令注入和带凭据的地址。创建仅插入一个模板块，删除仅移除块范围。内部补丁不具备写入授权，尚未切换生产路径。

## P2-02a · 桌面只读列表与会话切换

Windows AMD64 Debug。WindowPreviews --nginx-native-only 与 --current-nginx-only 通过。隔离视图验证 320 DIP 宽度下可布局、刷新按钮文案、迟到响应丢弃、完整空与不完整空区分、错误裁剪和权限撤销清空。中英日资源已补入，尚未替换生产窗口、Android 或应用包契约。

## P2-02a · 隔离只读 HTTP

Windows AMD64 Debug。Server.Tests --nginx-native-only 在 Kestrel 回环宿主映射集合、主动发现、实例详情和站点列表。授权范围相同返回一致实例引用，工作区切换与旧路径散列返回 404，站点 POST 返回 405。--observations-only 通过。采用 WebServerInstanceItem 作为读侧实例摘要，阻止旧 WebServerDto 中的文件路径和维护标志流入窗口。仅隔离宿主映射，未切换生产。

## P2-02a · 安装线索与受信目录清单

Windows AMD64 Debug，Server.Tests --nginx-native-only、--observations-only 通过。隔离目录验证仅有程序不构成受管证据，匹配的受管布局可读原生入口，不创建 sites.json。服务启动定义不能扩大程序和配置授权根。运行前缀未知且入口已明确时仅允许不完整观察。现有 Linux 用户模式受 ServerHostFeature.WebServer 禁用，不通过系统 Helper 升权。未切换生产路由。

## P2-02a · 服务启动定义读取

Windows AMD64 Debug，Server.Tests --nginx-native-only 与 --observations-only 通过。合成 systemd 文件覆盖空服务、引号、同名 drop-in 的根顺序、ExecStart 重置、包装器拒绝。Windows 原生命令行解析验证带空格的路径和环境变量拒绝。未读取本机真实注册表或运行候选程序。服务存在、正在运行、配置已生效三者不等价，Linux 实机与 Windows SCM 实机仍待验。

## P2-02a · 当前身份只读会话

Windows AMD64 Debug。Server.Tests --nginx-native-only、--observations-only 通过。隔离目录、合成启动目录清单与实际本机身份下，未授权请求未触发提供者，替换入口后旧引用不可见，图读取中会话撤销拒绝返回。程序和配置授权根独立，启动参数无权扩大范围。当前身份管线不跨身份执行，尚未部署 Helper 或切换生产路由。

## P2-02a · 站点观察协议与范围隔离

Windows AMD64 Debug。Server.Tests --nginx-native-only 与 --observations-only 通过。核对受限字段序列化、跨会话/工作区/设备/应用引用变化、无会话拒绝及启动证据冲突禁写。原始配置节点仅在服务内部使用。只读协议切片尚未映射生产路由，未替换客户端。

## P2-02a · 续期重载前核验

Windows AMD64 Debug。Server.Tests 七组存储、证书、原生图、清理和 WebServer 检查通过，含隔离配置无绑定阻断、域名不匹配、额外同路径引用、同名重建和原文变化。官网证书、生产 Helper、Linux 重载、跨实例别名和重载后 TLS 握手未验。升级前仅有旧 JSON 的站点不自动获得续期部署权，需显式重新确认 TLS 配置。

## P2-02a · 证书部署绑定存储

HostGlobal v23 新建 nginx_certificate_bindings，以实例和站点作为主键，仅记录证书 ID 与部署摘要。无元数据导入。Windows AMD64 Debug，Server.Tests --host-storage-only、--certificate-renewal-records-only、--certificate-binding-only、--nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only 通过。覆盖重复迁移、空库、重新打开、幂等写、改绑与撤销。此提交仅建立存储，未调整续期目标。

## P2-02a · 网站引导空图复核

Windows AMD64 Debug，Server.Tests --nginx-native-only、--webserver-sites-only、--managed-component-cleanup-only、--webserver-only 通过。隔离文件覆盖无 JSON 的已有站点、错误上下文、合法空目录、缺失依赖和空图修订变化。仅给已有写路径增加阻断，未部署生产切换。Linux 系统包、Helper、正式 ACME 和重载恢复未验。

## P2-02a · 实例启动证据解析

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。隔离目录以普通文件模拟程序，未执行候选程序。验证同启动来源合并、不同 -c 分离、相对 -p、进程代次及 -g 限制。输入限已结构化的受信参数向量，尚未接入系统服务与进程采集器，不据此判定服务已生效。

## P2-02a · 授权目录文件来源

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。隔离目录实测 UTF-8 路径、无元数据发现、重复读取无额外对象、同内容不同文件、越界 include 与授权根替换。来源仅在当前执行身份下读取显式授权根，保守拒绝链接、硬链接、非常规文件及复杂通配。Linux openat、挂载与链接用例未在目标机执行。通配顺序仍需目标 Nginx 对照，未向生产接口开放。

## P2-02a · HTTP 站点投影

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。仅统计 http 直接子级 server，保留监听、名称、来源、继承、TLS 声明与 location，复杂或共享场景附只读原因。合成样本覆盖同名多块、缺省名称、IPv6、重复引用、stream、mail、upstream 和不完整图。投影只在受信端内部使用，未签发外部编辑权或运行状态证明。

## P2-02a · include 图与实例修订

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。使用只读合成来源，不读取现用 Nginx。覆盖入口缺失、通配零匹配与顺序、主配置相对目录、重复包含、注释变化、循环、缺文件、变量及读取中新增命中。问题码与可用子集分开，图不完整时无可提交版本。物理授权来源、实际实例证据和客户端映射尚未接入。

## P2-02a · 配置词法和块结构

Windows AMD64 Debug，Server.Tests --nginx-native-only 通过。保留原始 UTF-8 字节，名称、参数、分隔符与指令范围可定位。覆盖中文、CRLF、行注释、引号、转义、变量、嵌套和未知指令、畸形输入与取消。单文件最多 16 MiB、131072 个词、64 层块，超限拒绝。该模块仅解析结构，尚未接入线上站点接口，不代替 nginx -t。

## P2-02a · 集成清理隔离

Windows AMD64 Debug。Server.Tests --webserver-sites-only、--managed-component-cleanup-only、--webserver-only 通过，隔离样本覆盖外部配置、锚点、孤立片段和空 JSON。生产 Linux 未卸载。ReadSiteMetadataAsync 和 WriteSiteMetadataAsync 明确限定旧站点元数据消费者，含 Sites、DirectExecution、WebsiteBootstrap 与 CertificateRenewal。清理不再读取这些记录。当前仅隔离开发，原生发现尚未接入引导、续期或站点写入。Git 实机放行待补，Nginx 生产切换未放行。

## P2-01 · 关联工作树创建与移除

Windows AMD64 Debug。GitWorkspace.Tests 164 项、WindowPreviews 三组测试通过。创建核验工作区版本、父目录和目标占用。移除修订绑定选定工作树、共同目录、管理目录、HEAD 与分支。验证主工作树、锁定、脏文件、忽略文件和新提交拒绝，以及重新审阅后移除干净的合成关联工作树。外部 Git 不遵守宿主锁，系统身份、跨平台链接与并发仍需实测。

## P2-01 · 分支、历史和工作区操作的修订检查

Windows AMD64 Debug。13 个写入口接入 expectedRevision，写锁内对比 workspaceRevision。GitWorkspace.Tests 161 项通过，含标签变化使分支请求失效，随后把 409 改为专用问题类型。WindowPreviews 首轮历史测试缺少切换项目后的状态，补齐模拟状态后 --git-capability-only、--project-editor-only、--git-dock-only 全部通过。Server.Tests --git-conflicts-only、ServerModules --module-residency-checks 通过。工作树外补丁内容、原生操作中间状态、外部进程竞态仍需补验。

## P2-01 · 抓取与拉取前提

Windows AMD64 Debug。GitWorkspace.Tests 159 项和模拟 Helper 检查通过，含过期抓取与拉取在创建 FETCH_HEAD 前返回 409。Server.Tests --git-conflicts-only 及 WindowPreviews 三组测试通过，凭据重试保留原操作版本。状态增加 workspaceRevision，引用输出超过 4 MiB 或存在未核验变更文件时不可用。仅在本地与仿真凭据上验证，未连接外部远端。

## P2-01 · 推送预览与确认绑定

Windows AMD64 Debug。Server.Tests --git-conflicts-only 中 15 项推送预览检查通过，隔离本地裸仓库覆盖配置变化、分支新提交、无上游分支和非当前分支。GitWorkspace.Tests 158 项及模拟 Helper 凭据检查、WindowPreviews 三组检查和 ServerModules --module-residency-checks 均通过。预览只读本地跟踪引用，不保证远端实时状态。未向真实项目推送，未验证远端回执丢失和实机凭据。

## P2-01 · 远端配置条件修改

Windows AMD64 Debug。GitWorkspace.Tests 158 项通过。回环 HTTP 验证空列表也需要配置版本，拒绝缺失或非法版本，模拟另一窗口更新 URL 后拒绝旧编辑和删除，使用新版本删除成功。仅使用合成仓库与 .invalid 地址，无网络操作。WindowPreviews 三组 Git 及项目编辑器测试、ServerModules --module-residency-checks 通过。配置复核在共同仓库锁内完成，仍需实机验证系统身份和外部 Git 并发。

## P2-01 · 暂存、提交和还原的操作前提

Windows AMD64 Debug。GitWorkspace.Tests 155 项通过，回环 HTTP 覆盖请求缺失、格式错误、同状态下未跟踪和已跟踪文件内容变化、旧提交在暂存前拒绝及按字面路径提交。Server.Tests --git-conflicts-only 通过，含仅提交索引保留未暂存内容。WindowPreviews 初次构建缺少 UI 引用，增量重试时 Notepad 预编译 XAML 缺失，单独重建 Notepad 并串行运行 --git-capability-only、--project-editor-only、--git-dock-only 后全部通过。ServerModules --module-residency-checks 通过，含 100 代工作树检查。联合部署调用方已构建，未在设备上执行。

每次状态读取会分批核验变更路径，写锁内只复核选中路径。大工作树刷新成本、不可读条目、外部 Git 与复核后的竞争仍需实测。单个文件超过 128 MiB 或不符合安全打开条件时无法按路径操作。未放行 P2-01。

## P2-01 · 有效身份下的文件修订读取

Windows AMD64，用户执行协议 1.16。Helper 和 Server 构建通过，Server.Tests --user-execution-only、--terminal-contract-only、GitWorkspace.Tests 152 项通过。直接执行覆盖不同二进制内容但同字节数、空文件、缺失与非文件。策略拒绝路径逃逸、元数据、重复、超量、附带命令和旧协议。Helper 实机与 Linux 文件系统边界待补验。部署需同步更新 Server 和 Helper。

## P2-01 · 取消暂存的索引前提

Windows AMD64，Debug，GitWorkspace.Tests 150 项通过。Server.Tests --git-conflicts-only 与 WindowPreviews --git-capability-only、--project-editor-only、--git-dock-only 通过。后续补充 409 提示、权限与无重试检查后重跑三组客户端测试通过。

statusRevision 覆盖根、管理目录、公共目录身份与 porcelain v2 分支状态原文，包含 HEAD、可见索引对象及冲突阶段。取消暂存时在写锁内重查状态和路径归属。HTTP 测试覆盖缺失 428、非法 400、相同显示列表但索引对象变化 409、重新选择后成功且工作区内容不变。SDK 对 409 不自动重试。此版本不能证明未暂存文件的字节内容，也不能阻止外部 Git 在复核后竞争。

## P2-01 · 选定路径的字面语义

Windows AMD64，GitWorkspace.Tests 147 项通过。回环 HTTP 在合成工作树内验证选定 http-[a].txt 提交与还原均不匹配 http-a.txt，其他文件已暂存内容仍留在索引内。收藏移除前签发的引用和从子目录重新打开的引用均反映新提交。仅调整 Git 模块命令参数，未执行实机包更新。

## P2-01 · 用户主动搜索工作树

Windows AMD64，Debug。用户执行协议 1.15，首次切换同步发布 Server、Git 模块、Helper、SDK 与应用包。仅在用户选择搜索目录后开始发现。目录枚举、原生验证与登录范围分开检查。续页仅保存在宿主进程内存中，不写收藏、目录索引或工作树引用。

- GitWorkspace.Tests 在工作树外独立 TEMP 下通过。最终一次共 160 项检查，数量随分页轮数浮动。覆盖缺少列举权限、深度、51 个候选跨页无重复、工作区切换拒绝、参数变化与重放拒绝。
- Server.Tests 的 --user-execution-only、--terminal-contract-only 通过。Helper 构建通过。ServerModules --module-residency-checks 通过，含 100 代模块重新打开同一工作树。
- WindowPreviews 的 --git-capability-only、--project-editor-only、--git-dock-only 通过，含迟到响应丢弃和收藏隔离。随后仅调整服务端续页祖先核验、Windows Helper 取消传播和服务端测试。
- 未验 Linux 挂载隔离、实机 Helper、链接循环、搜索中目录替换和精确超时注入。P1 环境项按 P1-07 延期。尚未完成操作前提矩阵，未放行 P2-01。

## P2-01 · 普通目录与条件初始化

Windows AMD64，用户执行协议 1.14，首次部署需同步 Server 和 Helper。GitWorkspace.Tests 和 ServerModules 的初始化用例要求 TEMP 与 TMP 位于可读写、可核验祖先且不在现有仓库内的独立目录。系统临时目录在本机无法核验用户配置文件祖先，改用项目同级的临时目录，在构建后用 dotnet 直接执行测试 DLL。测试目录已清理。

Debug GitWorkspace.Tests 132 项及账号、模拟 Helper 检查通过。回环 HTTP 覆盖普通目录只读、缺失及非法修订、同路径替换、损坏的 .git、裸仓库缺 HEAD、同时初始化仅一个成功、父仓库出现和首次解析未出生分支。WindowPreviews --git-capability-only、--project-editor-only、--git-dock-only 和 Server.Tests --user-execution-only、--terminal-contract-only 通过。独立包 --module-residency-checks 在补充裸仓库缺 HEAD 的判断前通过。Helper 构建成功，未执行实机 Helper 或外部 Git 进程并发验收。

## P2-01 · 有效用户工作树文本边界

移除 GitTextEditor 以 Server 账号预读工作树属性的逻辑。用户执行协议 1.13 通过受限的相对路径和根目录实体读写现有文件，Windows 获取文件最终路径并拒绝重解析点，Linux 逐级相对已打开的父目录访问。写入在宿主锁内复查引用，再用同一句柄校验原始字节和写入。协议与 Helper 行为变化，首次部署需配套 Server 和 Helper。

Windows AMD64 Debug，Helper 和 Server 构建成功，GitWorkspace.Tests 124 项及账号和身份检查通过。回环 HTTP 覆盖 UTF-8 BOM、条件保存、旧版本、缺失版本、越界路径、.git、备用数据流、硬链接。另验证替换根和锁内复核失败均拒绝访问。Server.Tests --user-execution-only、--terminal-contract-only、--text-editor-only 通过。未执行 Linux 或 Windows 实机 Helper，未验证网络文件系统、外部进程竞争和中途断电。

## P2-01 · 工作树操作、项目选择器和新库切换

将仓库操作、关联工作树、冲突和文本编辑入口切换至工作树引用，移除 GUID 登记 API、服务和建表逻辑。已有表不删不读。执行模块接收宿主复核的主体和实体，已有工作树写锁比较本次解析的根、管理和公共目录。直接打开和克隆完成后均不创建收藏。收藏和最近项目只用于重新定位，不复用旧引用。三语选择器提供显式添加和取消收藏。

Windows Debug GitWorkspace.Tests 112 项及账号与身份测试通过，含临时 SQLite 新库无登记表、回环 Kestrel 解析子目录、旧路由和 GUID 拒绝、显式收藏后删除、原引用暂存并复查。测试注入登录主体，未经过真实凭据登录。Server.Tests --git-conflicts-only、WindowPreviews --git-capability-only、--git-dock-only、--project-editor-only 通过。ServerModules --module-residency-checks 通过，含独立执行包 100 次代次重建。测试未覆盖正式客户端发布包、系统 Helper 或四模式实机。

本次跨 Host、模块、协议、SDK、应用和恢复测试的切换不可分开发布。仍需细化条件提交、普通目录识别与初始化、发现搜索、文本边界及错误脱敏，P2-01 未验收。

## P2-01 · 工作树解析 HTTP 与 SDK

移除 GET 探测与旧 DTO，新增 POST 解析、GET 详情和严格解析契约。Windows Debug GitWorkspace.Tests 108 项及账号、身份测试通过，覆盖处理程序调用、JSON 往返、拒绝 GUID 和收藏 ID、丢失路径。WindowPreviews --git-capability-only、--project-editor-only 通过。授权模拟 HTTP 覆盖读取权限、请求体和无查询路径。未运行 Android、正式包和网络联调。后续命令和项目列表仍待切换，不能独立上线。

## P2-01 · 收藏端点与 SDK

Windows Debug GitWorkspace.Tests 103 项工作区检查及账号和身份测试通过。直接调用端点处理程序，验证只保存复核后的顶层路径、拒绝以收藏 ID 再次收藏、删除条件与过期登录。WindowPreviews --git-capability-only 通过，使用模拟 HTTP 传输验证 SDK 路由、读写授权、断连与取消。尚未运行真实 HTTP 联调，正式应用仍待切换到工作树引用。

## P2-01 · 凭据端口与模块加载

拆出 HostGitCredentialStore，保留凭据键、保护目的、事务和写入串行化。Git 执行模块按需解析两个存储端口，直接打开夹具在解析任一存储工厂时立即抛错。Windows Debug GitWorkspace.Tests 99 项工作区测试及账号与身份测试通过。ServerModules.Tests --module-residency-checks 退出 0，独立模块真实工作树探测未创建元数据上下文，100 次代次重建可读回受保护账号和登记并执行状态查询。未进行设备端模块更新。

## P2-01 · 收藏存储

Windows Debug GitWorkspace.Tests 99 项工作区检查及账号、登记身份测试通过。分别使用 EF 新库和带旧登记行的 SQLite 测试库，后者两次执行启动补表函数。验证重复添加、四路并发判重、关联工作树独立、跨用户拒绝、过期修订拒删和旧行保留。临时改名收藏表后读取报错，独立解析器仍能签发及复查引用。未运行完整 Server 启动或正式客户端。旧登记表映射尚待随操作接口切换移除。

## P2-01 · 宿主原生工作树解析链路

Windows Debug，Server.Tests --observations-only 和 GitWorkspace.Tests 退出 0。后者 83 项工作区检查及账号、身份测试通过。使用内存登录会话、实际 Windows 目录标识与 Git CLI，登记及凭据存储替身一旦被调用就抛错。验证子目录和关联工作树分别签发，未访问存储，复查时相同 HEAD 和管理目录下的根替换使旧引用永久失效，注销后不能使用或新建引用。未运行 HTTP、实际登录签发、模块卸载重载或远端 Helper。

## P2-01 · 宿主工作树引用

新增宿主内存引用表与授权捕获，绑定 P1 文件读取范围、设备、登录、工作空间、用户和系统身份。暂定每会话 128 个、每宿主 4096 个，空闲 30 分钟、最长 8 小时。容量和期限待真实窗口负载复核。Server.Tests --observations-only 通过，使用内存会话库和可推进时钟核对注销、读取中撤权、跨主体隔离、三类目录实体变化、实例重建、超时和淘汰。此项为宿主内部验证，尚未切换外部协议。

## P2-01 · 宿主目录锁与实体复核

用户执行协议 1.12，Server、Helper 和 Git 模块须配套更新。Windows Debug 构建 Helper，通过 Server.Tests --user-execution-only、--terminal-contract-only、--git-conflicts-only 和 GitWorkspace.Tests（78 项工作区检查及账号、模拟 Helper 检查）。验证目录换位、关联工作树共用锁、取消部分持锁、释放后重试和锁内身份漂移拒写。原 26 个按登记 ID 加锁的入口均已改用宿主协调。

Linux statx 与实机 Helper 尚待验证。锁限同一宿主进程，不能排除最后一次检查至 Git 打开目录之间的外部替换。初始化、克隆目标及会话初始身份的绑定仍待实施。

## P2-01 · Git 原生探测与执行环境

2026-12-15，按项目方安排将 P1 环境项[延期补验](RelaxKonOS.StatelessApplications.P1-07.md)。Windows 本机 Debug 运行 Tests/Server/RelaxKonOS.GitWorkspace.Tests，72 项工作区检查、账号凭据隔离与登记身份检查通过。使用真实 Git 和独立 SQLite，验证未登记子目录、未出生分支、裸仓库、分离 HEAD 的关联工作树、损坏引用、主体不符及索引时间戳。模拟 Helper 验证私有目录与拒绝信息脱敏。PrivilegedHelper 构建通过，WindowPreviews --project-editor-only 退出 0。

本批只接入探测，未返回原生管理目录给客户端。实体权限、会话引用、命令锁、收藏分离与正式应用直接打开仍待实施。未部署 Helper，未执行跨主机验收。

## E0-112 · 离线矩阵产物核验

[候选 e2b49e515](RelaxKonOS.StatelessApplications.P1-07.E0.md#候选-e2b49e515--未放行) 完整矩阵 13 项构建成功，测试 51 通过、1 跳过、1 失败。部署选择另测 4 项通过。运行器新增测试产物前后摘要比对。临时模拟入口核对专属成功行、无关提示、重复提示、文件替换和缺失五种结果，只有首项通过。模拟只验证报告判定逻辑。

## E0-111 · Tailscale 进程检测夹具

Windows AMD64，.NET 10.0.400。Tests/Tailscale 改用独立构建的测试 apphost，通过标准流握手取代固定延时，保留真实进程名、生产 IsQuiescentAsync 调用及异常退出清理。无须复制系统命令解释器。Debug 构建成功，输出子目录含 apphost、程序集及两个 JSON 运行文件。

默认临时目录创建失败，按离线矩阵将 TEMP 和 TMP 指向工作区 .tmp 后，--offline-contracts 退出 0。--quiescence-only 在两种临时目录配置下均于 Process.Start 返回 Win32Exception (5)，握手、守卫和退出断言未执行。未更改安全设置，仍须在允许启动该测试进程的隔离机复测。Linux 未运行。

## E0-110 · Windows 当前版本联接核验

本机预览在采集前后解析 current，联接目标须与安装记录的版本目录一致。两条 Windows 通道均拒绝普通文件形式的 current。Windows AMD64，ServerCenter.Tests Debug --uninstall-preview-only 退出 0，临时 NTFS 联接指向登记版本 1.0 时保留观察结果，指向同根其他版本 2.0 时安装状态未知且资源列表为空。两次解析无法排除期间瞬时替换，未执行实机卸载。

## E0-109 · Windows 预览路径类型冲突

Windows AMD64，ServerCenter.Tests Debug --uninstall-preview-only。先复现本机将目录形式的 Mihomo 标记误判为无残留，修复后 128 组选项及全部附加检查通过。本机个人模式和 Windows PowerShell 标准输入系统模式分别覆盖标记为目录、父路径为普通文件时返回未知。仅使用临时目录，未连接远端或执行卸载。

## E0-108 · 06-T03、06-T04、06-T13 Linux 预览文件与目录一致性

Windows AMD64，Python 3.14.6，`python -I -B Tests/Deployment/uninstall_preview_linux_checks.py` 11 项通过。新增元数据句柄与目录快照测试，模拟属主不符、组可写、打开时消失、inode 或权限变化、同长度修改、读取或枚举后改名和删除，核对失败路径关闭句柄。ServerCenter.Tests Debug --uninstall-preview-only 退出 0，含 128 组选择、SSH 证据解析、Windows 本机与 PowerShell 夹具及四模式脚本摘要。

上述 Linux 系统调用由替身提供。未使用真实 SSH、Linux 挂载或安装目录，未执行卸载。不能据此断言跨目录一致快照或实机零写入。

## E0-107 · 03-T11、03-T12、07-T02 组件中心授权与冻结确认

Windows AMD64，Release Installation 默认入口退出 0。组件中心覆盖工作区和设备替换、管理许可修订变化保留读取事实、读取修订变化清空旧事实、迟到的安装快照不触发任务查询。sing-box 模拟 HTTP 端点验证冻结确认期间撤权再授权时零安装提交，重新确认可正常提交。Release WindowPreviews 的 --component-center-only、--component-installs-only、--settings-window-only 通过。Debug 首次构建遇到 DLL 映射占用，随后重新构建和 --component-refresh-only 通过。

测试使用模拟服务和本地授权，未执行实际安装、恢复或提权。两种运行时共用客户端实现，未据此认定 Mihomo 实机事务通过。

## E0-106 · 02-T08、03-T11、07-T02 两次复核之间的许可变化

ce0c52d06 为桌面授权存储增加应用与权限维度的内存修订。依赖设置页和应用启动检查绑定读取时的修订。即使下一次检查时权限已经恢复，旧修订也无法继续发布状态、复用缓存或完成启动。页面仍由挂载检查和定时器更新，实际清除时延受 UI 调度影响。此机制不检测其他进程直接修改磁盘文件，也不代替服务端撤权。

Windows AMD64，Release --roapp-catalog-only 通过，ServerModules 测试项目构建通过。验证持久决定替换、清除、写盘失败、临时授权到期及其他权限修订保持不变。接入后按 P1 离线运行器复测 Installation、FileServices、ApplicationLayout 和 WindowPreviews，4 项构建及 29 个入口均通过。包含两次定时检查间撤权再授权、授权变化期间的迟到启动结果及缓存失效。分组复测使用工作区代码，不作为完整候选放行证据。

## E0-105 · 02-T08、03-T11、07-T02 已显示组件依赖的授权失效

Windows AMD64，P1 离线运行器单跑 Client/RelaxKonOS.Installation.Tests，构建及五个入口通过。--application-availability-only 输出 137 条通过提示。Avalonia 无头窗口挂载真实依赖设置控件，模拟撤权后定时清除已显示结果，零新增读取、零授权弹窗。卸载控件后停止检查，再次挂载立即复核。另测临时授权回到未决定、权限存储读取失败、撤权后再授权和忽略取消的迟到响应。

定时器每秒检查本地许可，实际时延受 UI 调度影响。两次检查之间已撤销又恢复的许可不能靠轮询识别。未模拟服务端吊销令牌或真实跨账号联机。

## E0-104 · 03-T11、07-T02 组件依赖读取与授权弹窗

Windows AMD64，P1 离线运行器单跑 Client/RelaxKonOS.Installation.Tests 构建及五个入口通过。--application-availability-only 同时运行启动门禁和依赖设置检查，输出 130 条通过提示。模拟授权弹窗期间切换主机、旧弹窗晚于新刷新返回、首项读取期间撤权、工作区或设备变化、已显示状态后换主机及窗口释放。核对旧结果清除、第二项未发请求、新缓存不被替代及事件退订。

使用模拟身份和权限服务，不证明真实主机撤销服务令牌。没有登录变化通知或新读取时，本次改动不提供对已展示结果的持续权限轮询。

## E0-103 · 03-T10、07-T05 替代依赖判定

修复桌面缺失与不支持并存时误报缺失、Android 缺失优先于未知的问题。桌面在缺少安装快照时也识别明确活动的任务。两端仅在全部替代项均确认缺失时给出安装引导。未扩大外部程序的启动授权。

Windows AMD64，Installation 五个入口均通过，应用可用性入口 109 条通过提示。遍历桌面八种状态的 64 个有序组合，检查缺失结论。JDK 25 沿用 E0-102 并同步两份依赖判定源码与测试，12 类 120 项，失败、错误、跳过均为零。Android 的 64 组覆盖就绪、待恢复、执行中、待核对、部分观察、平台不支持、读取失败及缺失。两端分类集合不同，未做真实任务和 Helper 联调。

## E0-102 · 02-T11、03-T09 组件状态跨端类型检查

Windows AMD64，桌面与 Android 使用同一份合法样本及 [24 组反例](../../Tests/Protocol/Fixtures/Components/invalid-state-cases.json)，反例文件 SHA-256 为 `8AA461085702DEF02C0410B6B05FC2CAF07109E210963E2E71E43A39AD7EDB20`。新增修订小数、字符串和溢出，布尔字段字符串化、待核对时仍允许动作、活动与待处理状态不一致等输入。两端均拒绝，合法的部分观察仍按动作分别判断。

Installation 五个入口通过，生命周期入口 49 条通过提示。JDK 25 沿用 E0-101 源码副本并同步 Components.kt 和反例，核对测试资源字节，12 类 119 项通过。Server 11 个入口通过，--components-only 仍因 Windows 目录符号链接权限跳过一处，本次两组离线运行器退出 1。未执行 Tailscale 同名进程测试或实机 Helper 往返。

## E0-101 · P1-07 扩展离线矩阵及同候选复测

候选 ad5b78ad2 的[核验记录](RelaxKonOS.StatelessApplications.P1-07.E0.md)和[脱敏报告](evidence/P1-07.ad5b78ad2.json)已归档。13 项构建通过，53 个测试入口中 51 个通过，1 个因目录符号链接权限跳过，1 个因临时进程启动拒绝失败。新增容量核验通过。另以真实 Release 输出构造缺行、请求次数变化、冲突组合重复、总数错误、摘要篡改和整份重复六组反例，均被判定为不完整。

同一提交的 Android 119 项、启动器一致性及 Linux 选择解析 4 项通过。未在现用主机执行部署或卸载。P1 尚未放行。

## E0-100 · 04-T10、07-T08 续传日志写入及缓存保留

Windows AMD64，沿用 E0-97 的 JDK 25 环境和命令。核对五份 Kotlin 文件和两份协议样本。首次测试中 Windows 打开的输入流阻止日志替换。将此场景作为失败验证，另用硬链接核对关闭句柄后成功替换时原文件内容完整。最终 JUnit XML 共 12 类 119 项，上传 57、组件 46、终端设置 16，失败、错误及跳过均为零。

[文件传输](../../Client/RelaxKonOS.Client.Android/docs/features/FileTransfers.md)验证原子替换失败后保留旧日志并清理本次暂存、截断数字尾行和残缺记录不能授权改写或清理、非法 UTF-8 不删除唯一缓存且不创建远端会话。未模拟设备断电、磁盘满或进程强杀，不证明 Android 实机文件系统持久性。

## E0-99 · 04-T10、07-T08 续传查询与重建边界

沿用 E0-97 的 JDK 25 环境和命令，核对五份 Kotlin 文件及两份协议样本。JUnit XML 12 类 116 项，上传 54、组件 46、终端设置 16，无失败、错误或跳过。

对照 UploadSessionService 的 404 和 410 问题码，补测[文件传输](../../Client/RelaxKonOS.Client.Android/docs/features/FileTransfers.md)。权限拒绝、错误状态与问题码错配、未知路径、错误会话 ID、负数或越界偏移、长度不符和零块大小均保留原条目，未创建、发送分块或提交。仅有缓存可读时，410 后首次创建失败仍保留缓存和原条目，手动重试完成后逐字节核对上传并释放缓存。测试使用模拟网关，不覆盖服务端实际过期清理或设备进程被杀期间的文件持久性。

## E0-98 · 04-T10、07-T08 续传日志身份隔离

沿用 E0-97 的 JDK 25 环境和命令。复测前核对工作区与临时副本中四份 Kotlin 文件及两个协议样本的 SHA-256。JUnit XML 共 12 类 114 项，上传 52、组件 46、终端设置 16，无失败、错误或跳过。

[文件传输](../../Client/RelaxKonOS.Client.Android/docs/features/FileTransfers.md)覆盖不同身份复用上传 ID、提交回执到达前切换工作区、清理旧记录时保留仍被引用的缓存，以及选取不可读来源时保留上一项可恢复记录。使用测试网关和本地临时文件，不证明真实服务端跨身份授权或重装恢复。

## E0-97 · 03-T09、04-T10、07-T08 跨端样本及上传取消隔离

Windows AMD64，JBR 25.0.4.1、Gradle 9.7.1，项目原有 toolchainVersion=25。使用 e83989383 的隔离源码副本，覆盖本次修改的两个 Kotlin 文件及工作区原始协议样本，核对 SHA-256。离线执行 `:app:testDebugUnitTest --tests '*Upload*' --tests '*Component*' --tests '*TerminalSettings*'`，退出 0。JUnit XML 共 12 类 111 项，组件 46、终端设置 16、上传 49，失败、错误和跳过均为零。Gradle 测试资源中 invalid-state-cases.json 和 partial-package.json 的 SHA-256 分别为 `F42C5ACAA45D6A78970532225EEE4BE730226099ECB4552711611F26598C9192` 和 `F584629131AEC49DCA2932BEEE3F5A88B89425911080C71BCAFC78A28C5E46D1`，与工作区一致。

[文件传输](../../Client/RelaxKonOS.Client.Android/docs/features/FileTransfers.md)新增延迟取消回执用例，验证重复取消、旧续传项和迟到响应不会污染后续任务。使用测试网关，未覆盖实机传输、界面及服务端重装。JDK 25 专项已补测，未解除四模式验收限制。

## E0-96 · 04-T04 非法字节与外部编码变化

Windows AMD64，Release --notepad-only、--editor-capacity-only、--project-editor-only 均通过。新用例使用截断的 UTF-8、UTF-16 LE、UTF-32 BE。记事本拒绝用解码失败的文件替换草稿。代码编辑器外部刷新和强制重新打开均保留原文本、版本和外部变化标记。换成有效 UTF-16 BE 后恢复刷新，保留合法的 U+FFFD。严格解码只能检测当前编码下的非法字节，不能发现所有误选编码。

重新生成三个 Release 包，SHA-256 如下。

| 应用 | SHA-256 |
| --- | --- |
| Notepad | `74EF363E2F4F92CD214D9D30C52800DFAD1D17F581E5B3F3B12C22625AF6D1DC` |
| CodeEditor | `0EFBBE1B02663EAC3CEEA6445E7282211324BA11BC9934EF97DAFAAE1E5A6E3E` |
| Git | `EEEC679092776733537750C313E798DE12E98C96749AD9E2546A98F15DB37EFF` |

--installed-editor-loopback 三包回归、两轮双进程共享文件与独占另存、CodeEditor 的 verify-ssh-files-sftp.py 通过。回环断连产生两次预期的 10053。非法输入用例在视图模型层执行，包级回归覆盖正常文本和传输故障。

## E0-95 · 04-T02 放弃草稿的确认范围

Windows AMD64，WindowPreviews Release --notepad-only、--editor-capacity-only、--project-editor-only 退出 0。EditorContextChecks 分别挂起重新加载、关闭标签、删除父目录的草稿确认，在等待期间修改文本再返回同意。三次均保留较新的草稿，目录删除未生效。继续验证拒绝、删除失败和成功分支。使用测试文件服务，未对真实主机执行删除。

## E0-94 · 04-T04、07-T06 记事本自动识别 BOM

Windows AMD64，Release 记事本包 SHA-256 为 `91F3EEB1103CA632164001DDC2E32CBEC1E1E8A8227DB4D63A4E09F70FDD4EC0`，WindowPreviews Release 为 `51B9F22964F1AA0062DF87558524CBECAE0A5C7D047D9F05CCEC9DAA36451258`。其余沿用 E0-93。--notepad-only、--editor-capacity-only、--project-editor-only 和 --installed-editor-loopback 均退出 0。

记事本按手动选择、文件 BOM、工作区默认编码的优先级读取。视图模型测试覆盖 UTF-8 有无 BOM、UTF-16 和 UTF-32 大小端，核对混合行尾、中文、原始摘要以及追加字符后的字节。另测无 BOM 的 GB18030 默认值和手动重开优先级。安装包回环中两款编辑器均在普通 UTF-8 默认设置下识别 UTF-8 BOM，原路径轮换保存和并发另存通过。未验证无 BOM 的自动推断或非法字节序列保真。

## E0-93 · 04-T03、07-T06 双进程并发另存

沿用 E0-92 的环境、包和命令，退出 0。Server.Tests Debug SHA-256 为 `F60780C1CF245C60B7F97193A556026A4AD44E63FF6A7834EBD383D039CBB188`，WindowPreviews Release 为 `6DE055D0734371562DD465757CBFE0745D591A99EBAC8C8EA7F8274020D8CB39`。

两轮原路径冲突后，两个进程分别提交带 UTF-8 BOM 的副本 A 和副本 B，指向同一个新路径。两个条件请求的期望版本均为空，过滤器等齐后同时放行，不指定成功方。每轮得到一个 200 和一个 409。成功窗口切换到新路径并清除脏标记，冲突窗口保留原路径、提交文本和脏标记。核对副本与成功请求逐字节相同、原文件未变、无暂存残留。三包独立回归通过。未控制底层文件系统调用的调度顺序，不推断其他平台的互斥语义。

## E0-92 · 07-T06 记事本与代码编辑器安装包共享文件

Windows AMD64，按 P1-07 的 --installed-editor-loopback 入口执行，退出 0。沿用 E0-81 的记事本、Git 和 E0-90 的代码编辑器包。Server.Tests Debug SHA-256 为 `01EF6FAFF6B4695A3CF8C6937C804D6668C2B2215E9482E8C2B3C5A3AC61ECC8`，WindowPreviews Release 为 `B294671075B3F09DF8FBEDADB542D7D0EBF5449D739E458F33509DEF69A503ED`。

三包独立保存和故障回归通过。另用两个安装包进程同时打开带中文和空格路径的临时文件，显式选择 UTF-8 BOM。以记事本和代码编辑器分别先写，两轮各两次 GET、两次条件写。两个请求同时到达测试过滤器后按指定顺序进入正式端点。原始版本包含 BOM 和 CRLF，两份提交均逐字节匹配。先写 200 且清除脏标记，后写 409 且保留原路径与未保存文本。最终磁盘字节等于先写内容，没有暂存残留。仅验证用户模式回环的过期提交处理，不覆盖两次底层写入并发执行、自动编码识别或跨账号权限。

## E0-91 · 04-T03、07-T07 SSH 写入期间断开 TCP

沿用 E0-90 的包和环境，Release 测试宿主 SHA-256 为 `43DED16CBF7E99DD0E88DE2DC0E376BA23DB3A54E5BD8826AE951D35C5D35E72`。服务端在 WRITE 保存 dr 或 draft 后、应答前关闭回环 TCP 双向传输。两轮安装包测试通过，每轮出现两次预期的 10053。两条路径各截断一次、读取三次。前者保留 draft 和脏标记，后者复核一致后完成保存。SSH Files 包回归通过，拒绝主机密钥时出现预期的 10054。仅验证同一 SSH 桌面会话内传输连接中断，不覆盖主机重启、换机或磁盘持久性。

## E0-90 · 04-T03、07-T07 SSH 写入结果复核

沿用 E0-89 环境和入口。Release 测试宿主 SHA-256 为 `6817175379EAA526F8A46C41E9A2A8D6AF59BD0606A343FA6A8856AD0B71263D`，CodeEditor 包为 `99551ACC82DA951FBA90866BFFFA08B66568297129DE6BD975737E86C8AFA320`。七组容量样本均通过。每个原目标读取四次（打开、写前检查、写后复核、测试重开），每个副本读取两次（复核及重开）。

回环 SFTP 服务收到 draft 后分别保留 dr 或 draft 并返回 WRITE 失败，或在关闭时改写为 xxxxx 并正常返回。每个原目标只截断一次、共读三次，只有回读为 draft 时清除脏标记。独占另存被同长度改写时，读一次副本，保留原路径和草稿。测试模拟协议错误，未模拟实际网络断开。三款编辑器 Server 回环、SSH Files 包、Release --project-editor-only 和 --ssh-files-only 通过。仍存在 E0-89 记录的竞争窗口及截断风险。

## E0-89 · 04-T02、04-T03、04-T05、07-T07 SSH 覆盖前检查和容量

Windows AMD64、Python 3.14.6、Paramiko 5.1.0、SSH.NET 2026.0.0。Release 测试宿主 SHA-256 为 `41C441BDB0390DF72A2BB343C11D46D9C37FB151E3F7F4B25C1BCBDB969A6EAB`，CodeEditor 包为 `8BEEA6FE3B4E73CE1F368D42F3AE34979FF041E75788D3A673F7092606F4E596`。按 P1-07 的 verify-ssh-files-sftp.py 入口复测。确认普通覆盖后复读原始字节，拒绝过期基线。最终 SFTP OPEN 只请求写和截断，不请求创建，关闭后核对长度。

两个已安装代码编辑器窗口读取同一文件，第一窗保存后第二窗拒绝过期写入，保留草稿并标记外部变化。模拟在写入打开时删除文件，未重建，草稿保留。0、1、262143、262144、262145、524288、1048576 字节分别验证打开、覆盖、读回、独占另存及副本读回。每个原目标三次读取和一次截断打开，副本一次读回，服务端核对两份完整字节。较大的样本使用 UTF-8 中文和 CRLF。SSH Files 包、三个编辑器 Server 回环故障注入、Release --project-editor-only 与 --ssh-files-only 通过。

此结果限于本机回环内存提供者。1 MiB 为本轮样本上界。复读后到写入之间仍可能发生修改，截断后中断仍可能损坏文件。普通覆盖继续要求明确确认，不声明条件替换能力，不能据此放行 04-3 或 E5。

## E0-88 · 04-3 SSH 编辑器显式覆盖与独占另存

[代码编辑器](../applications/RelaxKonOS.CodeEditor.md)将同路径普通 SFTP 覆盖和另存独占创建分开。覆盖须逐次确认，弹窗期间文档有修改即放弃旧确认。独占创建不接受旧版本参数，目标被抢占时不走普通写。中英日资源同步更新。

Windows E0 新 CodeEditor Release 包 SHA-256 为 `BA5C6E2ACC8A6AEEAEEA21364D3AF7C84427FB0284831B64BAB286FCA3753AEC`。Paramiko 回环下通过测试回调模拟取消、编辑后迟到批准和有效批准，服务端只记录一次普通覆盖。另存前在 SFTP OPEN 处模拟原生抢占，检查 EXCL 标志、竞争者内容、原文档路径和未保存状态，另选新路径成功写入。SSH Files 包回环、三个安装包 Server 故障注入、Release --project-editor-only、--ssh-files-only、--notepad-only、--editor-capacity-only 均通过，44 行容量记录未变化。

仍未证明现有 SSH 文件按摘要条件覆盖、真实远端容量与断连恢复，未在实机点击覆盖弹窗。普通覆盖只在确认后执行，不能视为 04-3 放行。

## E0-87 · 04-3、07-T07 SFTP 提供者和安装包回环

Windows AMD64、Python 3.14.6、临时依赖目录 Paramiko 5.1.0。按 [P1-07](RelaxKonOS.StatelessApplications.P1-07.md#33-示例命令)执行。ab1db48ab 的 Release 测试宿主 SHA-256 为 `FB1ABADDDA96907B2BFEDD41DE24122AA23D47F16095E9708B7F4CC1D4697291`。沿用 E0-81 代码编辑器包，新增 SSH Files 包 SHA-256 为 `EEBA2427A49582A85A10E3D35C3886AC4760805E2721E7D99128F137DE817829`。两个包在 Paramiko 回环 SSH 下均通过。编辑器完成普通读写。SSH Files 完成上传、拒绝同名覆盖、下载、目录往返、复制与移动，指纹改变时原能力失效，新连接握手拒绝且零字节交付。拒绝握手时观察到对端连接重置。

[本机 OpenSSH 子系统检查](../../Tests/Stateless/openssh_sftp_checks.py)四项通过。sftp-server.exe 文件版本 10.0.0.0，SHA-256 为 `63462C6904943F5F32CA363065F2EB7E883EE308F40C7C1637A307A253522151`。不限制扩展的握手协商到 v3，公布 copy-data、expand-path、fsync、hardlink、home-directory、limits、lsetstat、posix-rename、statvfs。未识别按摘要替换能力。限定请求类型的两个本地子进程在 0、1、262143、262144、262145、1048576 字节各竞争一次，每次恰有一个独占创建成功，已有文件未被独占创建覆盖。写入 65536 字节后在文件关闭前断开管道，磁盘保留该前缀。新进程独占创建被拒绝，读回与磁盘一致。

前一组使用 SSH.NET 和内存存储，后一组使用 Paramiko 客户端与 OpenSSH 管道，不涉及真实远端账号。没有开启系统 SSH 服务或修改信任配置。独占创建不保证上传中断后无残留。未证明已有文件条件覆盖、原容量上限、双主机隔离及 E5，04-3 仍阻塞。

## E0-86 · 04-3 SSH 编辑工作区的传输隔离

SSH 来源快照加入主机指纹，沿用端点实例与连接代次。编辑器文件服务在调度前捕获来源，建连后、操作之间、上传读取前后和回传时复核，绑定应用生命周期。独立上传要求 SFTP 客户端禁止覆盖。工作区、SSH 文件能力、壁纸和偏好重置共用来源校验。

Windows E0 WindowPreviews --ssh-files-only、--notepad-only、--project-editor-only、--settings-window-only、--device-settings-only 通过。ISftpClient 替身覆盖指纹变化、下载中关闭、上传时断连后复用同一端点与指纹、旧进度丢弃及下一块输入未消费。未实测 SFTP 提供者。已发送的写请求无法撤回，普通 SSH 编辑保存仍不具备版本匹配保障，独立上传传入禁止覆盖参数不证明服务器已实现独占语义。04-3 未放行。

## E0-85 · 04-T08 写入中断和只读复核

6752273b9 将条件写 HTTP 408、5xx 及损坏或空的成功回执交给已有的单次只读复核流程。FileServices --editor-write-only 通过，包括 503、408、无效 JSON、空回执以及明确拒绝的分类。

Windows E0 重用 E0-81 三包执行 --installed-editor-loopback，均通过。Release 测试宿主 SHA-256 为 `E09B7C0B9CCC614DEBCE1891A2CD26A2672FC2A441C2FED672FCEF42BFDA6A8C`，Server.Tests Debug 为 `4DBC959C9C9502C7546E576BA1A3808F057C3CD38C6453607854BA800AF78AF5`。每个应用首次提交 first 成功，写 fails 前抛出 I/O 异常，磁盘仍为 first。提交 saved 成功后将回执替换为 503，读回一致才更新基线。提交 split 仅写前两个字节后抛出 I/O 异常，磁盘为 spved，草稿保留。三次 503 各读回一次。最后另一次显式提交 draft 仍使用 saved 的版本，原生修改后返回 409，磁盘保留 external。每包五次请求均由测试显式触发，无自动重放。

异常在测试文件服务和响应边界注入，部分写入在真实临时文件上完成。未制造系统磁盘满、断电或真实 Helper 故障，不证明原位写入具有崩溃原子性。

## E0-84 · 04-T03、04-T08 编辑器新建文件的执行身份和回执

05eaec364 将两种编辑器新建路径中的暂存、追加、移动、探测及清理固定在首次解析出的普通用户上下文。拒绝时不再尝试管理员路径，系统模式 root 不能进入该流程。拒绝暂存创建的否定回执，文本读取、版本写入和追加传递调用方取消。另核对移动返回的目标路径、文件类型和长度，回执异常时不报告成功，不再触碰已释放的暂存名或删除目标。

Windows E0 Server.Tests --text-editor-only、--uploads-only、--user-execution-only 和 E0-83 的 --installed-editor-loopback 通过。系统模式传输替身覆盖 root、各阶段拒绝、主体切换、暂存否定回执和传输中取消。两类新建接口在真实临时文件移动后分别注入回执缺失、路径错配、长度错配和类型错配，均保留已写文件且不报告成功。三个安装包复测用户模式回环覆盖及冲突。

未运行真实 LocalSystem、Linux Helper、磁盘满或强制中断。身份变化及移动结果未知时可能遗留暂存文件，不使用其他身份补删。回执检查不证明同路径同长度的对象身份。

## E0-83 · 04-T01、04-T02、07-T06 安装包到用户模式文件端点

Windows AMD64、.NET SDK 10.0.400，测试提交 eb8e9d1a5，沿用 E0-81 三个编辑器包。按 [P1-07](RelaxKonOS.StatelessApplications.P1-07.md#33-示例命令)运行 --installed-editor-loopback，退出 0。Server.Tests Debug 程序集 SHA-256 为 `77DC2967E0CD144591ADA1C505B4A3385B8A56006BA74E057682845DB79532F3`，WindowPreviews Release 测试宿主为 `880BAF6E5838360DEF6BDF941AFC5594E8FF1F940342CD4694E2C136729AAE9C`。

记事本、独立代码编辑器和 Git 安装包嵌入编辑器各用一个临时文件。三个应用首次保存均以 base 摘要提交 first，HTTP 200。各自第二次请求携带 first 摘要和 draft，端点过滤器在正式写入判定前将磁盘内容改为 external，均返回 409。客户端保留草稿，磁盘保留 external，无普通写、重试或遗留暂存文件。Git 明确丢弃后再次 GET。Server --text-editor-only、四包离线生命周期、44 行容量对照与四组双窗口冲突回归通过。

使用实际 Kestrel、正式文件路由、用户执行文件服务与本地磁盘。测试身份和授权由夹具提供，不覆盖完整部署登录、系统模式 Helper、真实 Git 仓库、SSH 或四模式实机。G1、G2 仍未放行。

## E0-82 · 04-T01、04-T02、07-T06 Git 安装包嵌入编辑器

沿用 E0-81 的四份包和命令。Release 测试宿主 SHA-256 为 `A2D18A0BF0EFF586AAD4209F71E4797767BAA9A31A111DBBE1C771C494A609C9`。四包生命周期、记事本和独立代码编辑器条件保存、44 行容量基线及四种双窗口冲突均复测通过。

Git 安装包启动后，从实际窗口的 EditorPane 取得项目编辑器，调用 OpenPathAsync 打开内存 HTTP 文件。首次写入核对路径与原始字节摘要，外部修改后第二次写入冲突并保留草稿。未批准丢弃时强制刷新仍保留草稿，批准后读取外部版本。UTF-8 中文混合文本 262145 字节未发请求，262144 字节使用外部版本摘要提交并逐字节匹配。共三次条件请求、零普通写。未通过仓库选择界面或真实 Git 工作树打开，未使用真实 Server 或 SSH。此项只验证 P1 嵌入编辑器，不作为 P2 仓库解耦证据。

## E0-81 · 04-T01、04-T02、07-T06 独立编辑器发布包

Windows AMD64、.NET SDK 10.0.400，应用源码 f56d4bc36，测试代码 763e6eda8。使用 DevCli 的 `pack Applications/RelaxKonOS.App.<名称> --configuration Release --output <临时目录>/<应用ID>.roapp`，未指定 RID。在临时目录为各包计算小写 SHA-256 并写入同名 .sha256 旁文件，未使用生产签名。清除子进程 RK_TEST_ 等实机开关，逐包运行 `dotnet run -c Release --no-build --project Tests/Client/RelaxKonOS.WindowPreviews.Tests -- --official-roapp-only <包路径>`。测试宿主程序集 SHA-256 为 `E19E3FA973F40B5F4D850A563BC52758E155FFE0BF181108C72AAE028620E7D2`。

| 包 | 字节数 | SHA-256 |
| --- | ---: | --- |
| relaxkonos.notepad | 7659552 | 884F647915DEB95402B55C109AE0077BC9DD1A881980DDE23344B92C5BE0635E |
| relaxkonos.codeeditor | 7702686 | 98CFD3A7437365C5F2E80838CCF4A3CEADABEA018E67CCA6AFEFAB8486025BE6 |
| relaxkonos.registry | 7738284 | 7DDF43E65FA3A19166A22A81D8A705EEE7EA3AD6CEAD6E51BE1810635AA0E2F4 |
| relaxkonos.git | 8125826 | 004871D8D89EF71DFE236571A201A67A160E568F891A0BB8833A27C795A66977 |

四个进程均退出 0，覆盖临时虚拟系统盘中的包完整性、安装、更新、失败安装、重建运行时及卸载。记事本和代码编辑器各从安装后的独立加载上下文打开文件，首次条件写携带 base 的摘要并保存 first。外部内容变更后第二次请求携带 first 的摘要，冲突后保留 draft 和外部内容。每包两次条件请求，普通写零次。

另跑 Release 宿主 `--editor-capacity-only`，直接创建包入口类，44 行与[条件写基线](evidence/P1-04-E0-editor-conditional.csv)逐行一致，四种双窗口组合均发生预期冲突。以上文件传输均为内存 HTTP 替身。未验证独立包间跨进程并发、Git 嵌入保存、真实 Server、SSH、Linux 桌面或生产分发信任。

## E0-80 · 06-T01、06-T02、07-T13 卸载选择分层核对

Windows E0，在提交 f5c928cb1 前执行[选择验证](RelaxKonOS.StatelessApplications.P1-07.md#33-示例命令)。Build-Launchers.ps1 -Check 通过。ServerCenter --uninstall-preview-only 通过 128 组组合及联动、非法输入、四模式源码摘要等检查。PowerShell 实际请求解析函数通过 64 组、引擎选择片段通过 32 组、非法请求通过 5 组。Git Bash 下 Python 四项测试全部通过（406.980 秒），包含临时 JSON 请求 64 组、系统引擎选择 32 组、非法请求 6 组及非法引擎参数 4 组。

各层独立对照选择规则。脚本只执行请求和选择解析，不进入部署日志、提权或卸载动作。Windows 使用字典输入，Linux 使用临时脚本，结果不证明已安装版本与实机清理行为。此次是单独补测，不改变 E0-79 的未放行结论。

## E0-79 · P1-07 桌面专项集成复测

候选 2226cfec7 在干净工作区执行完整离线矩阵，13 个项目构建通过，52 个测试入口中 50 个通过、1 个跳过、1 个失败。新增七个桌面专项全部通过。运行器清除实机测试开关，未执行真实部署。详见[核验记录](RelaxKonOS.StatelessApplications.P1-07.E0.md)与[脱敏报告](evidence/P1-07.2226cfec7.json)。G1、G2 未放行。

## E0-78 · D02 工作空间环境变量窗口与回执隔离

编辑窗口只捕获一次工作空间连接，刷新和放弃草稿不会重新定位。连接失效时清空数据并关闭。主动放弃后读取失败不恢复旧快照，写入结果未知时仍保留草稿并阻止重放。传输层绑定登录实例，核对工作空间、变量来源、重复名称、掩码及修订格式。保存回执须递增一版，PATH 模式、设置和删除结果须与请求一致。

Windows E0 WindowPreviews --workspace-environment-only 与 WorkspacePreferences.Tests 通过。覆盖丢弃确认期间切换工作空间、旧连接关闭、读取失败、同 ID 登录替换、取令牌中切换、伪造回执和不确定写入恢复。使用编辑器替身及 HTTP 模拟，未验证真实跨设备登录。

## E0-77 · 05-T07 主机环境变量刷新与计划隔离

首次打开与刷新统一走机器范围读取，Windows 同时核对用户范围后再发布，Linux 只读 PAM 机器范围。客户端加载只请求读取能力，已有服务端手动授权联动读写的策略未改动。编辑后复核连接，提交前比对计划目标、授权目标、能力和基线修订，回执核对操作 ID、设置项及目标。失效连接不能通过迟到弹窗继续暂存或预览。

Windows E0 WindowPreviews --settings-only 通过。三语界面配合 Windows 与 Linux 服务替身验证原生值变化、刷新范围错配清空、加载零变更授权请求和零计划、错误授权目标零提交、弹窗中断线。未触碰真实环境变量，未验证真实主机上的权限授予与个人重置调用日志。

## E0-76 · 05-T07 主机设置刷新与旧快照隔离

时区和主机名在允许刷新时先撤销旧编辑快照，在请求完成后核对连接与取消状态。提交与查询的操作 ID 必须匹配原计划，其他计划回执不能解锁结果未知的操作。网卡读取失败清除适配器和表单中的旧地址、网关及 DNS。待确认网络操作仍禁止刷新。

Windows E0 WindowPreviews --settings-only 纳入并通过时区、主机名（即时与重启生效）、网卡及设置交互测试。服务替身模拟原生值变化、读取失效、恢复、错误操作回执和重新查询，刷新过程中未创建计划或提交变更。尚未取得真实隔离主机上连续执行原生修改、刷新、个人重置的服务调用日志，05-T07 保持待验收。

## E0-75 · 05-T02 注册表提权只读复核

增加 [注册表授权复核](../architecture/RelaxKonOS.Registry.md#当前字段编辑与跨用户管理)，按用户列表、指定其他用户、服务器运行时分别判定。读取后及保留提权结果期间复核，不调用申请提权流程。拒绝或复核失败时清空树和历史并使编辑授权失效。

Windows E0 Server --settings-only、ApplicationLayout --registry-only、WindowPreviews --registry-capability-only 通过。服务端回环覆盖授权前后、不同目标隔离及撤销，桌面模拟覆盖无提权数据时零轮询、已撤权时旧读取返回、离线复核、应用权限拒绝及 HTTP 否定答复不申请提权。主视图使用一秒定时复核和五秒超时，存在检测延迟。未验证实际主机自然过期与桌面计时，不能据此判定 05-T02 完整通过。

## E0-74 · 05-T02 注册表编辑窗口授权失效

注册表窗口订阅连接失效通知，原窗口不随重连恢复。编辑、新增值、重命名和新建项弹窗绑定打开时的读取授权代次，每秒及保存前、成功回执交付前检查连接和读写权限。失效后关闭弹窗并放弃未保存草稿，不再弹出放弃确认。已提交给服务器的操作仍可能成功。删除项、删除值和恢复默认值也复核读取权限后再更新主视图。

Windows E0 ApplicationLayout --registry-only、WindowPreviews --registry-capability-only 通过。模型测试覆盖新建项提交后断线、重新连接后迟到回执、旧授权代次失效。尚未实测真实桌面定时关闭、嵌套确认、同一连接内的主机提升到期。

## E0-73 · 05-T02 注册表主视图读取权限撤销

窗口加载期间每秒在本地检查应用读取权限，卸载视图时停止。撤权清空主树、用户列表、选中项、值、路径及历史。上下文、展开和取值在返回时复核授权代次，重新授权后刷新重建当前用户树。仅写入被拒绝时保留可读内容。

Windows E0 ApplicationLayout --registry-only 通过。模拟读取权限撤销、重新授权后旧展开返回及仅写入被拒绝。未覆盖已打开的独立编辑弹窗和主机提升过期，未实测桌面计时器。

## E0-72 · 05-T02 桌面注册表登录与通知隔离

用户和服务器运行时配置请求绑定服务、实际地址、登录实例、主体、设备、工作区，认证处理器取令牌和重试时复用绑定。响应返回和反序列化后复核，拒绝迟到结果。用户配置保存核对回执所属用户与范围，跨用户管理不向当前用户发布本地偏好事件。

Windows E0 运行 ApplicationLayout --registry-only、WindowPreviews --registry-capability-only、Server --settings-only 通过。模拟同账号重新登录、请求中工作区或设备变化、跨用户保存与本人保存，服务端回环复测跨用户订阅拒绝、修订冲突与重启。尚未验证同一登录下真实主机提升过期后已展示内容的即时清除。

## E0-71 · P2-03 SMB 原生输入准备，未放行生产改造

Windows E0 执行 Server.Tests --smb-samples-only，已有 SMB 协议与读取失败保护、Samba 字节对照、Windows 二进制描述符三组通过。[样本](../../Tests/Server/RelaxKonOS.Server.Tests/SmbNativeSamples.cs)只在临时目录和内存中构造，不调用主机共享管理或账号服务。区分唯一备注与重复键，核对同一允许项下拒绝掩码变化和 ACE 顺序变化。未运行 testparm、真实共享枚举、权限变更、网络访问或清理，未验证生产发现与归属判定。P1 仍未通过。

## E0-70 · P2-02 Nginx 配置样本准备，未放行生产改造

Windows E0 运行 `python -I -B Tests/Stateless/nginx_configuration_samples.py -v` 六组自检通过。[隔离样本](../../Tests/Stateless/nginx_configuration_samples.py)为多个配置入口、同名块、共享片段、字节级编辑、零匹配与集合变化、同路径替换和超限输入提供独立预期。没有运行 Nginx、部署、加载配置或调用产品代码。没有验证实际站点发现、TLS、重载与恢复。P1 仍未通过。

## E0-69 · P2-01 Git 原生样本准备，未放行生产改造

依据 P1-07 第 7 节提前准备[原生工作树样本](../../Tests/Stateless/git_worktree_samples.py)。Windows E0、Python 3.14.6、Git 2.55.0.windows.3，运行 `python -I -B Tests/Stateless/git_worktree_samples.py -v` 六组检查通过。两轮只读检查与无操作对照均未发现文件摘要、实体、修改时间或模式差异。另验证已有索引锁、同路径同 HEAD 替换、共享和独立目录，以及分支、索引、冲突和远端配置变化。

本次只操作临时样本，未调用应用、Server、Helper 或网络远端。未验证 ACL、拒读目录、符号链接或实际产品只读行为。P1 仍未通过，以上不计入 P2 验收通过项。

## E0-68 · P1-07 扩展离线矩阵复测

候选 86f4c2428 的 12 个 .NET 项目构建通过，45 个测试入口中 43 个通过、1 个有跳过、1 个失败。矩阵退出 1。核对全部 57 条记录及运行器、程序集、Python 脚本摘要，见[复测记录](RelaxKonOS.StatelessApplications.P1-07.E0.md)和[脱敏结果](evidence/P1-07.86f4c2428.json)。本次未改变测试主机权限或放宽失败条件。G1、G2 未通过，P2 尚未放行。

## E0-67 · 06-T07、06-T13 数据库备份与不完整清单

Linux 系统预览在当前与默认数据根检查 MySQL 备份和实例远程 TLS 目录。只查目录属性，不读取备份或证书内容。Linux 和 Windows 显式保留无法核实的资源类别，未核实对象不计入已确认的删除或保留项。达到检查上限时显示专门提示。

Windows E0 运行 Linux 模拟检查 9 项、ServerCenter --uninstall-preview-only 及 WindowPreviews --server-installation-dialogs-only 通过。核对三语提示、两种根、缺失与拒绝、数量上限及 Windows 同名异类路径。未验证 Linux 实机数据库目录、真实恢复能力或 SSH 链路。

## E0-66 · 06-T05、06-T06 Windows 配置副本和证书影响

本机与 SSH 预览同步探测 Windows 引导证书、受管证书目录、审计数据库、日志、主机配置和已有配置副本。仅系统模式识别到程序且保留数据、配置源存在时列出复制，目标已有副本时提示覆盖。个人模式按安装版本定位配置，不预测系统模式复制。路径为目录或无法安全核实时按未知处理。

Windows E0 的 ServerCenter --uninstall-preview-only、WindowPreviews --server-installation-dialogs-only 与 8 项 Linux 模拟检查通过。本机个人模式与本机模拟 SSH 输入的 PowerShell 系统模式覆盖锁定配置及同名目录，PowerShell 另验证锁定证书。未连接真实 SSH 或执行卸载，未验证真实服务账户权限和全部外来联接。

## E0-65 · 06-T03、06-T07 Linux 系统配置和证书影响

按 Linux 部署及卸载脚本分别判断服务器环境、Guardian 环境、Helper 配置、工具目录、sudo 规则和 PAM 文件。保留数据时仅原服务器环境文件存在才预测复制，已有副本单列覆盖风险。PAM 标记按完整行核对，无法确认时展示未知。另查当前数据根下的引导证书、受管证书、审计数据库和固定证书、日志、代理配置目录。探测结果不携带配置正文。

Windows E0 运行 Linux 模拟检查 8 项、ServerCenter --uninstall-preview-only 和 WindowPreviews --server-installation-dialogs-only 均通过。三种语言的新增键已核对。SSH 命令检查只允许固定 sudoers 文件的属性查询。尚无 Linux 真实系统安装、受限权限与卸载回执对照，未执行卸载。

## E0-64 · 06-T04 Linux 用户清单与凭据位置

对照 deployment/user/relaxkon 的 write_install_manifest 和启动环境，纠正凭据目录为配置根下的 secrets。另查状态根下 server/database-secrets、server/security-audit.db 和缓存根。只查存在性与路径属性，不读取业务库和秘密内容。用户安装状态须满足 installRoot 与 dataRoot 一致。清单越界和范围内布局异常分开评估，清单判定在探测结束前再次核对。

Windows E0 运行 Tests/Deployment/uninstall_preview_linux_checks.py 共 7 项及 ServerCenter --uninstall-preview-only 通过。覆盖四根分离、路径与版本异常、清单判断变化、保留与删除影响。Linux 实机 XDG、权限、SSH 及卸载回执仍未验证。

## E0-63 · 06-T04、06-T08 Linux 卸载范围内的挂载点

Linux 两种模式从已有挂载表提取受影响的删除范围，即使没有已知资源引用也可提示。仅传回类别，按当前选项标记严重风险和影响未知。用户模式将 server、bin 与其余数据目录区分，避免同名前缀误判。Windows 探测明确返回 null，不推断已完成对应检查。

Windows E0 运行 Linux Python 模拟检查 5 项、ServerCenter --uninstall-preview-only、WindowPreviews --server-installation-dialogs-only 通过。三种语言资源均含挂载提示。未验证 Linux 实机挂载、真实 SSH 和新增提示的实机渲染，未运行卸载。

## E0-62 · 04-T10 续传内容一致性

桌面从非零偏移恢复时，在提交前使用打开的源文件句柄流式计算完整 SHA-256，发送现有 contentHash 字段。服务端发现不一致时，在移动前拒绝提交。客户端只在当前登录下放弃该会话，不自动重传或替换目标。

Windows E0 Explorer 543 项、Server --uploads-only 126 项和 FileServices --editor-write-only 通过。模拟通道与真实临时源文件验证长度、时间戳一致时替换内容，以及已全部暂存时无需重传。服务端真实目录验证混合内容拒绝后取消不改原目标。提升读取使用测试替身。未验证真实 Helper 的大文件性能、跨主机断连或摘要校验后到移动前的外部替换。

## E0-61 · 04-T10 桌面续传与登录代次

上传任务在内存绑定登录实例，日志与幂等键仍按稳定主体生成。同账号重新登录后旧任务不能继续发送、取消或提交，新任务可显式查询原进度。打开本地文件及提交前以同一文件句柄核对长度和修改时间。

Windows E0 Explorer 541 项及 FileServices --editor-write-only 通过。模拟同账号重新登录及显式续传，真实临时文件等长改写且修改时间变化时零分片发送。未覆盖内容变化但长度与时间戳均未改变的情况，未验证真实跨端断连。

## E0-60 · 04-T10 桌面上传 HTTP 请求隔离

上传通道创建请求时绑定登录实例、服务、地址和请求 URI，取令牌前后及收到响应头时核对用户、设备、工作区和绑定。PATCH 成功响应没有唯一合法偏移时按传输结果不明处理，禁止本地推算确认长度。

Windows E0 的 FileServices --editor-write-only 通过。使用真实上传通道和认证处理器、内存 HTTP 末端，验证六种令牌等待期间切换均零发送、迟到响应不被采纳、缺失、重复、负值和非法偏移被拒绝，合法响应可用。未验证真实隧道重连。

## E0-59 · 04-T10 暂存清理与后台回执

Windows 用户执行 Helper 不再对暂存路径递归删除。直接路径与 Windows Helper 拒绝目录、重解析点及设备，Linux Helper 按父目录句柄检查普通文件。提升取消与后台清理核对删除结果，失败保留索引。见[上传清理规则](../architecture/RelaxKonOS.FileUpload.Design.md)。

Windows E0 的 --uploads-only 123 项和 --text-editor-only 76 项及 HTTP 回环通过。后台服务单轮测试以模拟传输验证原主体、并发占用、提交状态、失败与损坏回执及重试。真实临时目录验证同名目录和子文件不被删除。Helper 独立构建 0 错误，114 个警告。未运行 Linux 新增断言、真实 Helper 通道或定时等待，仍需验证路径在检查后被替换的情况。

## E0-58 · 04-T10 上传提交中断与提升到期

[大文件上传](../architecture/RelaxKonOS.FileUpload.Design.md)在最终移动前写入提交标记。结果不明时禁止重放，取消和过期仅清索引。索引不可写时阻止移动，提升在分派前过期时保留进度。若进程在标记落盘后、移动前退出，可能遗留暂存文件，需核对目标后处理。

Windows E0 Server --uploads-only 112 项通过。真实临时目录移动后注入丢失回执，重新构造索引与服务，用等长不同内容复用原暂存路径，验证重复提交、幂等恢复、取消和过期清理不改动两份文件。模拟提升在写入标记后失效，确认未分派 Helper，恢复授权后正常提交。尚未验证真实进程断电、后台定时器及跨主机 Helper。

## E0-57 · 04-T03、04-T06 独占创建与移动回执

两个编辑器入口共用 EditorFileCreation。创建前检查取消，暂存长度回执不符时不移动。移动成功后不再按旧名称清理。移动发生 IO 错误时，只有暂存长度和内容仍匹配且目标存在才判断为已有目标。暂存消失或内容不符时保留失败，供客户端按未确认结果处理。遇到无法核实的移动失败可能留下暂存文件。内容匹配不能证明实体相同，也未解决核对与删除之间再次替换的竞态。

Windows E0 Server --text-editor-only 通过 76 项及 HTTP 回环。临时目录使用真实 LocalFileService，代理注入移动成功后同名复用、回执丢失、丢失并复用等长不同内容文件、短写回执及预先取消。两入口各测五种情形，均通过。尚未覆盖远程 Helper 实际断连。

## E0-56 · 04-T02、04-T03、04-T08 条件覆盖争用

Windows 用户模式 Kestrel 回环新增真实目录并发请求。修复前，相同基线的第二个覆盖请求在排他打开时遇到共享冲突，实际返回 503。共享条件写入器现仅在打开阶段将 Windows 共享或锁冲突、Linux 排他锁 EAGAIN 归为未写入冲突。HTTP 返回 409 text-file-changed。已打开后的写入、截断、刷盘异常继续向上传递，不能推断磁盘未改变。

Windows E0 运行 Server --text-editor-only 通过，最终版本另连续复测 6 次。两个独占创建请求和两个相同基线覆盖请求各仅一方成功，另一方返回明确冲突。校验回执、磁盘字节和无遗留暂存文件。另用排他句柄验证 HTTP 和 Git 写入均被拒绝，用文件系统替换及删除验证旧基线不覆盖、不重建。覆盖 12 MiB 边界。尚未验证 Linux 锁行为、远程 Helper、同字节实体替换、磁盘满或中断。回环并发不证明所有文件系统支持原子比较交换。

## E0-55 · 04-T03、04-T07 代码编辑器路径变化与另存

父目录重命名使旧的另存选址结果失效。写入副本期间修改草稿时，副本回执不会清除原文件的外部冲突提示。文件树新建仅使用显式提供的条件写入器，移除依据工作区对象类型补选写入器的逻辑及重复开关。

Windows E0 的 WindowPreviews --project-editor-only 编译、执行均退出 0。测试验证改名后旧选址零写入、未注入写入器时不能独占新建、另存期间编辑保留路径与冲突。详见[代码编辑器](../applications/RelaxKonOS.CodeEditor.md)。使用内存工作区和可控回执，未验证原生文件系统并发或 SSH 条件写入。

## E0-54 · 03-T09、MR-11 Windows Helper 事实边界

按 Windows 管道使用的 PrivilegedOperationFrame.Completed 和默认 JSON 选项测试 UTF-8 载荷。覆盖已提交、带安装版本、另有待办和无提交四组快照，每组拒绝旧 View、混合 View、空 Facts、用户动作、观察摘要、错误组件、错误目标、空模式、恢复矛盾和错误回执。详见 [Tailscale 管理器](../applications/RelaxKonOS.Tailscale.Design.md)。

Windows E0 的 Server --observations-only、--components-only、--postgresql-only 与 Tailscale --offline-contracts 均退出 0。目录符号链接仍跳过。此处仅验证协议载荷，未连接真实命名管道、运行 MSI 事务或重验 --quiescence-only，MR-11 实机验收仍待完成。

## E0-53 · 02-T11、03-T09 组件状态跨端反例

桌面和 Android 共同对 [合法响应](../../Tests/Protocol/Fixtures/Components/partial-package.json) 应用 [14 组变体](../../Tests/Protocol/Fixtures/Components/invalid-state-cases.json)，先确认替换命中且 JSON 可解析，再检查协议层拒绝。覆盖必填字段、内部标识、空宿主、重复动作、确认原因、伪造完整度、未知状态及来源错配。共享 ComponentState 要求 revision、ownership、mode、recoveryRequired 显式传入。服务端现有输出包含这些字段。移动端规则见[组件中心](../../Client/RelaxKonOS.Client.Android/docs/features/ComponentCenter.md)。

Windows E0 的 Installation 五组均通过，生命周期入口 39 项。Android 离线 Component 六套 46 项通过且无跳过，使用 JDK 21 临时副本，两份 Kotlin 文件与两份样本 SHA-256 和工作区一致。项目指定 JDK 25 报目录不可写，未验证该环境。Server 的 observations、components、postgresql 均退出 0，目录符号链接仍因权限跳过。此证据不覆盖全部 Helper 快照和真实跨端联机。

## E0-52 · 桌面组件启动权限复核

组件读取在授权确认后、发布含主机信息的结果前、查询缓存及管理跳转前检查读取权限。观察到撤权后丢弃组件缓存，重新授权需要重新读取。按应用区分在途请求，后发请求取代旧请求，生命周期清理同时失效全部在途请求。包依赖检查保持独立。

Windows E0 运行 P1 离线测试 Installation 和 WindowPreviews 两组共 13 个入口，全部退出 0、无跳过。--application-availability-only 通过 44 项，含撤权后重授、读取中撤权、弹窗期间撤权和倒序响应。另跑 --readiness-only 退出 0。未验证实机跨端撤权推送或已显示内容的即时撤回。

## E0-51 · 02-T08、05-T12 临时许可到期

公共评估器拒用应用或能力不匹配的许可，临时许可缺截止时间或到达截止点均失效。设备内存按 UTC 和单调时间中更早的期限清理，恢复旧包授权时重新检查。Windows E0 通过 --observations-only 和 --roapp-catalog-only 验证过期边界、时钟回拨、定时清除、授权期间不写文件和错误主体。P1 离线运行器复测 Server 10 个入口与 WindowPreviews 8 个入口全部退出 0；因目录符号链接分支跳过，运行器整体仍退出 1。未验证实机令牌到期或所有 UI 发布边界。

## E0-50 · P1-07 首轮候选 862f9b0cc

[离线结果及 89 项待验索引](RelaxKonOS.StatelessApplications.P1-07.E0.md)与[脱敏执行记录](evidence/P1-07.862f9b0cc.json)已核对。11 项构建成功，34 个执行入口中 32 个退出 0 且无跳过提示，组件测试跳过目录符号链接，Tailscale 进程测试启动失败。矩阵退出 1，未放行 P2。候选未覆盖四模式实机和原生 SSH 条件写。

## E0-49 · P1-07 07-T02、07-T07 关闭上下文的文件回执

候选 14ef24318 的 WindowPreviews --notepad-only 在 NotepadWorkspaceChecks 的关闭后迟到冲突断言失败。上下文取消导致授权代理返回拒绝，早于来源失效判断。改为先核对来源，再按活动主体判断权限。修复后同一入口通过，新增总请求数断言确认旧上下文重试、文件读取、目录及能力查询不向 HTTP 发送新请求。活动会话写权限撤销仍按 PermissionDenied 处理。此项不证明原生 SFTP 条件写支持。

## E0-48 · P1-06 服务与个人进程证据

Windows E0 运行 ServerCenter.Tests --uninstall-preview-only、python -I -B Tests/Deployment/uninstall_preview_linux_checks.py 通过。两端固定 SSH 检查提供按模式限定的服务、个人进程和启动项证据。Linux 只查询三个指定的 systemd 单元，读取状态、进程归属和自定义配置迹象。Windows 检查固定服务和程序路径。个人模式分别核对进程 ID、启动时间、程序路径和账号。失效或不够确认归属的记录标未知。个人进程不再报告为删除服务注册。客户端严格检查每种模式的证据集合和重复项。

Linux 为模拟 systemd、进程及文件元数据。Windows 系统模式通过本机 PowerShell 临时安装树执行，未控制真实服务。未核验真实 SSH、Windows 个人进程、Linux 活动服务、服务重启影响及业务任务交接，不据此标记完整覆盖。

## E0-47 · P1-06 06-4 Windows SSH 固定检查

ServerCenter.Tests --uninstall-preview-only、python -I -B Tests/Deployment/uninstall_preview_linux_checks.py 通过。在 Windows E0 通过本机 Windows PowerShell 5.1 标准输入执行实际嵌入检查程序，模拟 SSH 的调用方式，用子进程专用的 ProgramData 和 ProgramFiles 定位临时系统安装。覆盖含中文及特殊字符的改址目录、锁定数据库、不同账号、安装 ID 冲突和重复定位器字段。Windows 使用部署器的严格 JSON 读取函数，核对身份、根、程序标记、安装引擎、个人模式限制和 Junction。Linux 与 Windows 统一按严格响应结构解码。未使用实际 SSH 服务器，未在真实个人登录下执行 WindowsUser 检查，未验证远端服务、启动项、Helper 与任务执行状态，维持部分覆盖。

## E0-46 · P1-06 远端管理弹窗与预览失效

Windows E0 ServerCenter.Tests --uninstall-preview-only、WindowPreviews --server-installation-dialogs-only 通过。真实视图模型和模拟 SSH 传输覆盖初始不连接、首次检查与两次刷新、改变选项、两次取消、读取中切换主机、专用连接释放和主机及信任文件不变。真实管理弹窗验证停止服务的历史快照仍可使用独立检查命令、关闭与丢弃草稿保持原流程。纠正中英日文案对容器依赖不受影响的过度保证。尚无远端实机验收。

## E0-45 · P1-06 06-4 Linux SSH 固定检查与通道限额

Windows E0 运行 ServerCenter.Tests --uninstall-preview-only 和 python -I -B Tests/Deployment/uninstall_preview_linux_checks.py 通过。SSH.NET 独立检查分支只执行嵌入的固定 Python 程序，身份预期由标准输入传递。测试以双内存流核对合计 1 MiB 上限和错误输出隔离，拒绝重复字段、未知字段、错误身份、越界路径和错误根集合。Python 测试直接加载生产源码，模拟文件属性和读取，覆盖两种模式、定位器拒读、XDG 覆盖、清单越界、改址后的默认路径、版本中途变化、数据库与环境文件仅查属性。

尚未在 Linux 上实测目录句柄、挂载边界、SSH.NET 通道缓冲及取消。现阶段嵌套挂载一律不进入，受保护定位器不回退默认值。无法读取的可选资源、服务及引用清单按部分覆盖处理。未验证四模式实机，也未执行维护。

## E0-44 · P1-06 06-4 SSH 连接隔离

ServerCenter.Tests --uninstall-preview-only 使用真实 HostTargetStore、SshHostKeyTrustStore、ServerCenterConnectionResolver 与假 SSH 传输通过。未固定密钥和过期信任绑定均不连接，密钥不符不读取，读取中一次性凭据变化不发布。三次连接各释放一次。临时目录文件名、内容摘要、修改时间和 LastUsedAtUtc 未变。接口只对预览开放固定检查，未调用通用命令、上传、下载和隧道。真实 SSH 执行和输出限额仍需单独核验。

## E0-43 · P1-06 06-5 本机维护窗口

Windows E0 WindowPreviews --server-installation-dialogs-only 通过。打开真实 Avalonia 本机卸载窗口并绑定临时系统安装快照，确认初始不自动读、默认保留、修改后失效、两次刷新显示隐式四项、两次取消、删除二次确认不被勾选、无操作 ID、无明文路径进入摘要。运行时部署会话工厂、历史仓储均为空，测试不执行维护。预览通过当前身份查询固定服务名，未操作服务。中英日各 97 个文本键一致且非空，未做三种语言实机视觉验收。远端入口与跨平台验收仍待接入。

## E0-42 · P1-06 06-4 Windows 本机只读来源

Windows E0 ServerCenter.Tests --uninstall-preview-only 通过。两种模式使用临时安装树，读取实际嵌入 launcher，模拟身份与服务状态。安装树含不可执行的假引擎、独占锁定的假数据库、Compose 与 Proxy 标记。三次读取前后文件摘要、目录与修改时间相同。实际 NTFS 联接覆盖预期 D/server、已核实的 D 内外来目标、边界外未核实目标、已失效 D/server。测试夹具在读取前创建联接，读取器自身不调用进程或维护会话。另测不同 SID、提升身份、过期版本与安装 ID、读取中身份切换、重复 JSON 属性、超过 256 KiB。未接触现用安装，未验证实机服务控制管理器、HKCU 启动项及保护路径拒读。引用清单不完整时固定为部分覆盖。不会为判断外部联接目标是否存在而跟随它。

## E0-41 · P1-06 预览生命周期

Windows E0 ServerCenter.Tests --uninstall-preview-only 通过。复用 P1-02 观察票据，隔离相同视图的刷新，验证新目标先返回、旧错误迟到、标记过期后返回、连续两次取消、外部取消、拒绝读取的异常脱敏和关闭窗口丢弃结果。使用可控假读取器，无部署通道、日志或操作记录。尚待真实读源、20 秒超时及视图事件接线验证。

## E0-40 · P1-06 06-2、06-3 离线影响评估

ServerCenter.Tests --uninstall-preview-only 在 Windows E0 通过。纯计算检查目标平台路径段、大小写与卷、挂载和链接异常、物理别名、上级共享、同根数据库与备份、D 外受管 FRP、重载与计划触发、缺少清理程序、SMB 与 Mihomo 失败顺序、LinuxUser 删根差异、WindowsUser 跳过 SMB、外来 Junction 和未识别程序。逆序资源输入得到相同影响排序。步骤可达性与条件影响分列，拒绝前的停服等动作仍有风险。规则不匹配不确认引擎特定失败。输入均为合成事实，未验证宿主路径采集、真实执行身份和引用清单完整性。

## E0-39 · P1-06 06-1、06-2 脚本与选择基线

见[四模式样本及脚本摘要](RelaxKonOS.StatelessApplications.P1-06.Baseline.md)。Windows E0 运行 Build-Launchers.ps1 -Check、ServerCenter.Tests --uninstall-preview-only 与 WindowPreviews --server-installation-dialogs-only 通过。覆盖 128 组选择、异常输入、界面联动、摘要和弹窗回归。未执行卸载。尚未接入只读现场检查和结果界面，未获得发布包及实机回执，不能认定 06-1 实机基线达标。

## E0-38 · P1-05 05-5 首次配置与 Welcome 分离

Windows E0 WindowPreviews Debug --desktop-actions-only、--welcome-only 通过。隔离目录及可控回调验证四组远端完成位与本机跳过标记、并发弹窗去重、保存/跳过/取消、手动显示、返回前身份或实例变化、不可验证实例、12 个并发账号写入、仅清当前标记及损坏文件保留。桌面对话框覆盖失败后重试、目标变化拒写、工作空间切换后丢弃回执和保留任务栏固定项。独立 Welcome 入口覆盖三语言、跳转和关闭后事件释放。

尚未在真实登录链路验证 Registry 上下文不可用、偏好拉取失败及服务重装。并发写入验证限同进程，不代表多进程互斥。未做真实服务器写入或组件安装。

## E0-37 · P1-05 05-T12 安装身份与授权连续性

Windows E0 Debug --roapp-catalog-only 通过。用真实程序集和隔离授权文件分别重建运行时，验证原安装保留用户允许、增加依赖 DLL 或改变版本目录后同名应用不能继承允许、明确拒绝在重扫后仍在、恢复原包后失效的会话许可不复活。Release --official-roapp-only 记事本回归通过。尚未实测跨平台来源切换、并发替换与大型包启动成本。

## E0-36 · P1-05 05-4 已发放权限上下文失效

Windows E0 WindowPreviews Debug --roapp-catalog-only 通过。替换入口后观察旧上下文取消，还原入口并重新扫描后仅新上下文可用。单独验证取消阻止通过权限管理器继续取权且宿主决定不变。权限请求在提示返回后、保存前复核取消。扫描不执行窗口关闭。未实测带未保存文档的运行中窗口、已提交的远端操作或不经权限管理器的独立服务。

## E0-35 · P1-05 05-T12 授权文件损坏隔离

Windows E0 WindowPreviews Debug --roapp-catalog-only 通过。隔离目录内验证首次启动无写入、持久拒绝重启后优先于会话许可、目标被目录占用时提交失败且内存仍拒绝、空文件和不可解密数据阻止默认允许且原件未改。Windows 样本经过 DPAPI，未验证 Linux/macOS 明文 JSON 分支。运行中外部改写、信任主体连续性和窗口持有的能力另验。本项未放行 05-T12。

## E0-34 · P1-05 05-4 官方桌面包载荷核验

Windows E0 通过 WindowPreviews Release --official-roapp-only（本地 DevCli 打包的 relaxkonos.notepad.roapp 和测试校验文件）及 Debug --roapp-catalog-only。隔离虚拟盘覆盖升级、重启、替换和删除附属数据文件、额外 DLL、缺证时只读复核精确随附包、证据与随附包均缺失、来源不符、显式卸载清除两版证据。测试包用于验证机制，不代表生产签发。未验证真实依赖 DLL 加载竞争、跨平台凭据库、激活耗时及同账户恶意进程。--official-store-only 的本地 TLS 夹具因当前环境证书私钥导入受限未通过，未计入验收。

## E0-33 · P1-05 05-4 启动加载与索引提交

Windows E0 运行 WindowPreviews --roapp-catalog-only 通过。使用隔离虚拟盘和真实托管入口，覆盖坏索引重建、删除索引后再建、注册对象复用、入口字节漂移、指针缺失与暂存文件保留、重启时根丢失、不完整结果禁止落盘、缓存目标被目录占用时内存结果保留。Installation --vsd-install-storage-only 通过，含临时目录真实拒写。Core.Tests 运行至 Directory.CreateSymbolicLink 时因当前 Windows 账户缺少权限中断，未计通过。另用同一编译产物对临时 NTFS 目录联接执行 ResolveUnder，返回 PathEscape。

未验证官方包全量载荷可信证据、依赖漂移、运行中权限回收、跨进程并发和跨平台启动。移除按缺指针自动删除目录的逻辑后，显式卸载时仍锁定的残留文件不会被下次扫描猜测删除。暂存清理与依赖释放仍由启动维护执行。

## E0-32 · P1-05 05-4 固定根只读扫描

Windows E0 运行 WindowPreviews --roapp-catalog-only 通过。隔离虚拟盘下分别验证空根 Complete、根缺失 Unavailable、缺少入口和坏指针 Partial、描述符版本不一致拒绝、取消传播、重复扫描代次不同但指针摘要一致。前后文件路径与字节摘要一致，含损坏索引和暂存数据，未注册测试应用或清授权。测试入口为不可执行占位文件，扫描只产生候选。指针和入口摘要用于识别变化，不能证明发布者可信或依赖文件完整。启动切换与证据校验分开实施。

## E0-31 · P1-05 05-3 桌面个性化重置

Windows E0 通过 WindowPreviews --device-settings-only、--settings-only、--settings-window-only 和 WorkspacePreferences.Tests。覆盖取消背景和布局重置、编辑期间旧确认失效、颜色重置保留导入调色板、强调色重置保留首次设置位和固定项、默认值重复重置零新增保存、风格恢复和布局激活失败零提交。确认使用回调替身，未在真实 SSH 和普通桌面间切换确认弹窗，也未取得 05-T07 的隔离主机调用日志。布局激活后的来源复核约束偏好提交，不承诺撤销已发生的本地视觉切换。

## E0-30 · P1-05 05-3 辅助功能与日常偏好重置

Windows E0 运行 WindowPreviews --device-settings-only、--settings-only、--settings-window-only 通过。通过确认回调替身检查辅助功能差异、取消不写、确认中改动再改回、页面关闭后晚到批准、普通设置与 SSH 启动分别确认、拒绝第二项保留第一项、固定页和终端恢复隔离。文件冲突不再将拒绝的修改应用到当前界面。设置窗口和三语交互回归通过，未在真实设备操作确认弹窗，未采集主机服务调用计数。桌面个性化重置另行处理。

## E0-29 · P1-05 05-3 本机偏好文件保护

Windows E0 运行 WindowPreviews --device-settings-only 通过。临时目录覆盖损坏 JSON、null、非法缩放、未知字段、第二个实例的过期提交、已读文件被删除，以及写入失败后的设备与 SSH 独立重试。原始损坏内容保留，删除后未被过期实例重新创建。互斥锁只约束遵守相同锁协议的本机写入者，未验证其他平台和外部工具在最终替换瞬间竞写。

## E0-28 · P1-05 05-3 终端外观条件写入

Windows E0 使用 Server.Tests --settings-only 的回环服务和桌面客户端，读取缺失根修订 0，漏传前提返回 428，首次成功保存修订 1。旧请求收到 409 且没有发布成功通知。注册表字段修改字号后根修订为 2，终端使用修订 1 保存其他字段被拒，字号保持为注册表的新值。WindowPreviews --terminal-tabs-only、ApplicationLayout --registry-only 通过，覆盖连续编辑修订 7 → 8、失败后重试沿用 8、连接切换、过期通知和外观变更不重启 PTY。

Android 同步验证见[终端功能说明](../../Client/RelaxKonOS.Client.Android/docs/features/TerminalAutomation.md)。本次在临时副本运行 Gradle :app:testDebugUnitTest --tests '*TerminalSettings*'，16 项通过，四个变更 Kotlin 文件与工作区哈希一致。项目指定 JDK 25 报目录不可写，改用本地 JDK 21 和离线依赖缓存，未更改仓库构建配置。未验证指定 JDK 25 构建或真实多端联机。

## E0-27 · P1-05 05-3 窗口布局条件写入

Windows E0 运行 Server.Tests --settings-only 通过。使用桌面 HTTP 客户端和回环 Kestrel 验证缺失根修订 0、缺少前提 428、负数和非法尺寸 400、归一化后首次保存修订 1、旧请求 409 与并发写入一胜一冲突。WindowPreviews --host-titlebar-only 通过，覆盖同工作空间更换登录、读取和保存迟到、读取期间调整尺寸、读取失败不写入、冲突后不重放以及限时断开和 SSH 断开。未在真实多设备上验证。冲突后的尺寸仅留在当前会话，重新登录按服务端状态恢复。

## E0-26 · P1-05 05-3 壁纸延迟清理

Windows E0 通过 Server.Tests --settings-only 和 --registry-access-only。WallpaperPersistenceChecks 使用临时目录、真实 SQLite 与手动刷盘，先持久化 A，再选择 B 并用 SQLite 触发器拒绝更新。旧修订保存冲突，刷盘失败后 A、B 均保留，重新加载数据库得到 A 且可读取。切回 A 后成功刷盘，仅移除 B。用同名目录模拟删除失败，不影响偏好持久化修订，后续同根刷盘重试成功。此测试未模拟进程崩溃、真实设备或多平台文件锁。

清理失败以服务端警告提示。待清理引用只保存在内存，进程退出可能遗留孤立文件。没有持久化确认的内存模式保留旧图。未授权执行现用设备卸载或清理。

## E0-25 · P1-05 05-3 壁纸上传修订

Windows E0 运行 Server.Tests --settings-only，使用桌面 WorkspaceWallpaperClient 和回环 Kestrel，缺少 If-Match 返回 428，弱 ETag、通配符、负值返回 400，成功后旧修订返回 409，仍可读回原字节。采用带 PNG 文件头的测试字节，仅验证传输。Wallpaper.Tests 和 WorkspacePreferences.Tests 通过。服务端延迟刷盘期间的旧图保护另项验证。

## E0-24 · P1-05 05-2 受管配置只读默认值

Windows E0 对照 16991fb6b。移除登录预填和查询初始化，字段、键树、桌面偏好、Explorer、Terminal、WindowManager、Browser 读取共用受管默认定义。旧数据不做清理。内存和 SQLite 缓存分别运行 Server.Tests --registry-access-only，五个采样点均为 0。两次遍历八个受管根、读取键树、Explorer 默认文档及未知键后，仓储无记录且 Changed 事件为 0。Desktop 两个字段同时携修订 0 首次保存，恰好一个 HTTP 200、一个 409，仅一个根修订为 1。损坏 JSON 的读取与字段编辑返回 409，原文保留。

Server.Tests --settings-only 通过，包含跨用户通知、HTTP 冲突、损坏偏好和 SQLite 重启后持久化修订。桌面 ApplicationLayout --registry-only、WorkspacePreferences.Tests 通过。未直接统计物理刷盘请求，未在真实登录或安装环境复测。提升失效后的迟到结果、持久化故障注入和终端、布局、壁纸的写入协议仍需后续验证或改造。

## E0-23 · P1-05 05-1 注册表查询基线

在 af5812606 的服务端代码上扩展 Server.Tests --registry-access-only，Windows E0 分别使用内存仓储及带后台缓存服务的临时 SQLite，回环 Kestrel 注入固定主体，所有读取均早于首次显式保存。两套字段、范围、修订冲突和跨用户授权回归均通过。

| 仓储 | 启动后 | 首次 GET Desktop | 再次 GET Desktop | 首次 GET 设备 Registry | 再次 GET 设备 Registry |
| --- | ---: | ---: | ---: | ---: | ---: |
| 内存 | 0 | 5 | 5 | 8 | 8 |
| SQLite 缓存 | 0 | 5 | 5 | 8 | 8 |

数值为当前用户在仓储 List 中可见的累计根条数。首次读分别新增 5 和 3 个根，重复读条数不增加，不能据此证明无更新或已刷盘。此测试绕过真实登录和桌面启动，未测登录初始化、物理写入次数、包扫描和引导回调。05-2 应改为查询后仍为零并验证首次显式保存的修订竞争。

## E0-22 · P1-04 A05 SSH 文件交接

Windows E0 运行 WindowPreviews --ssh-files-only 通过。桌面宿主用捕获的连接代次区分同端点的文件能力缓存和打开操作，能力在请求前和成功返回后检查来源，过期的进度回调不再转交。替身复用同一端点改变代次，旧目录、重命名及上传结果均取消，进度停在切换前，重命名只发一次。取消回执不意味着远端操作已回滚。真实指纹变化、传输中断和同名目标竞争尚未验收，未将普通 SFTP 覆盖标记为条件写入。

## E0-21 · P1-04 A01 图片选择和撤权

Windows E0 通过 WindowPreviews --image-viewer-only。旧选图回执未发起读取，慢图未覆盖快图，晚到流和撤权后返回的流均已关闭。单文件拒绝保留原图，发现应用撤权后清空预览。权限检查发生在操作期间，未验证空闲窗口即时撤权、真实 SSH 端点或跨平台 04-T09。

## E0-20 · P1-04 A06 结束任务确认

Windows E0 通过 TaskManager.Tests、ApplicationLayout --task-manager-only、WindowPreviews --server-monitor-only。覆盖取消、确认期间 PID 复用、默认启动时间、换连接、矛盾权限回执、授权过期重试及阻止已完成操作重放。使用测试替身，未终止真实主机进程，04-T12 设备验收待执行。

## E0-19 · P1-04 A07 桌面终端恢复

Windows E0 运行 WindowPreviews --terminal-disconnect-only、--terminal-tabs-only 通过。回环 SignalR 测试记录首次创建一次，重连附加一次，模拟原终端消失后拒绝恢复且未增加创建次数。身份失效后旧界面不能输入，未发送远程关闭。补充中英日恢复失败提示。测试 Hub 使用内存会话替身，不代表真实设备重启或跨平台管理员登录验收。

## E0-18 · P1-04 A07 终端服务端

Windows E0 的 Server.Tests --terminal-lifecycle-only 通过 17 项驻留检查、Hub 契约、登录过期和管理员权限检查。模拟在途输出受阻，替换连接后丢弃旧队列，旧输入、缩放与迟到断开不能影响新连接。模拟系统执行身份变化后拒绝重新附加与列举。退出登录中止本次连接，其他登录不受影响。WindowPreviews --terminal-disconnect-only、--terminal-tabs-only 通过。未验证真实 Linux Helper 或远程重启。

## E0-17 · P1-04 A08 端口转发归属

Windows E0 运行 WindowPreviews --forward-submission-only。保留三语界面和提交回归，新增隔离子进程检查。初次撤权检查因界面计时器未触发超时，改为独立计时器投递权限复核后通过。独立进程句柄确认管理窗口关闭后原进程继续、换用户终止、启动中换服务取消、撤权终止、替换失败保留原转发、重复停止不影响其他进程。退出时即使不再处理界面回调，已注册和启动中的进程均停止。

测试使用本地等待进程代替 SSH，验证了构造的主机信任参数，未连接外部主机。真实 OpenSSH 认证、监听冲突和网络中断仍待隔离环境验证。

## E0-16 · P1-04 云上传修订隔离

ServerModules.Tests --cloud-storage-checks 在 Windows E0 通过，包含其他主体不能取消、相同配置新修订不能恢复或发布、提供方可用性检查期间失效不发布、已进行的发布收到取消。WebDAV、S3、百度网盘使用测试提供方。新建会话统一保存连接修订，旧设置摘要不再用于恢复。发布前检查暂存长度；元数据内部 ID 与文件名不符时拒绝。取消只约束本地任务和支持取消的上游请求，不证明远端已撤回。未部署设备模块，未执行真实云端写操作。

## E0-15 · P1-04 桌面上传续传目标

Explorer.Tests 初次使用旧还原结果构建缺少 SDK 引用，重新还原后完整测试 538 项通过。日志查找核对远端目录与文件名，移除记录时区分服务器身份。模拟分片授权失效后重新授权，核对原会话再继续。换服不向新服务提交或取消旧上传，断线后错误会话编号或越界偏移均拒绝提交。尚未实测跨主机中途断线和真实提权过期。

## E0-14 · P1-04 上传授权与暂存保护

Windows E0 的 Server.Tests --uploads-only 103 项通过，--user-execution-only 和 --text-editor-only 回归通过。新增并发追加期间拒绝取消和提交、提权过期拒绝查询和取消、重新授权后恢复原会话、拒绝发布多出字节的暂存文件。摘要校验改经有效用户文件服务读取，提交在校验后重验授权。后台过期清理与主动操作共享会话互斥。测试中提权由替身提供，不证明真实 Helper、网络断线和外部进程并发行为。

## E0-13 · P1-04 媒体租约

Windows E0，Server.Tests --media-leases-only 通过。存储检查同账号不同登录、设备、工作空间、认证方式、安全版本、过期、撤销与续期竞争。Kestrel 回环使用模拟登录声明、内存会话仓储和本机临时文件，签发后 HEAD 200、Range 206 且字节正确，调用正式 ExpireSession 后 GET、HEAD、Range 均为 404。挂起响应替身验证会话过期后终止长响应。--text-editor-only 复测通过。WindowPreviews --server-monitor-only 验证签发期间撤权会清理迟到租约，换服后不会用新连接撤销旧租约。

长响应复核周期为一秒。尚未验证真实播放器缓冲、长时间并发负载、实际登录与跨设备链路。应用本地权限撤销目前在签发完成与续期时检查，未证明实时通知；此项不代表整个会话隔离阶段已通过。

## E0-12 · P1-04 A02 与 A03 交叉冲突

记事本 Server 保存、另存与编码转换已接入条件写入。Windows E0 运行 WindowPreviews 的 --notepad-only、--image-viewer-only、--project-editor-only 通过。--editor-capacity-only 复测 [44 组样本](evidence/P1-04-E0-editor-conditional.csv)，逐行与 E0-08 基线对照，输入输出摘要相同，每组 3 次读、0 次普通写、2 次条件写。两款应用交叉组合 A02→A02、A02→A03、A03→A02、A03→A03 均保留 first，第二窗口保留 second 草稿及原路径，另存到已存在目标被拒绝。全部使用内存 HTTP 文件替身，独立于 E0-10 的真实回环服务端验证。

此结果不包含 SSH、跨身份服务、真实设备、超出 1 MiB 的 UI 操作或损坏文件系统。SSH 条件提交以及实机授权失效仍需核验，P1-04 未放行。

## E0-11 · P1-04 A03 Server 条件保存

独立代码编辑器的 Server 保存使用版本匹配，另存新目标独占创建。SDK 新增按目标查询的 GetEditorWriteCapabilities，读取字节与摘要不符时拒绝打开。Windows E0 上 WindowPreviews --editor-capacity-only 的 A03 共 22 组，每组 3 读、2 条件写、0 普通写。并发第二窗口保留草稿，磁盘替身保留 first。--notepad-only、--image-viewer-only、--project-editor-only、--git-capability-only 通过。此检查点 A02 仍普通写，独立 SSH 仍未切换，不可据此放行。

## E0-10 · P1-04 用户模式回环 HTTP

Windows E0，Server.Tests --text-editor-only 通过 66 项本地检查和新增的 EditorHttpChecks。测试仅在随机回环端口映射生产文件内容路由，使用一次性凭据、模拟授权声明和当前进程身份解析器。Kestrel、UserExecutionFileService、DirectUserExecutionOperations 与磁盘文件服务走实际代码，未启用 Helper。测试文件放在独立临时目录，结束时清理。

初次只注入 LocalFileService 时普通 PUT 可超过 12 MiB。按 WorkspaceServiceRegistration 改用实际有效用户服务后，普通 PUT 在 12582912 字节成功、12582913 字节失败（现有 HTTP 500）。条件创建空文件成功，碰撞及旧版本返回 409 text-file-changed，262145、1048576、12582912 字节替换后 GET 与磁盘核对成功。内容超出一字节返回 422，JSON 请求体超出 17 MiB 返回 413。只读声明得到 403，未创建目标。未覆盖 JWT 登录、系统模式跨身份、反向代理、Linux 和 SSH。

## E0-09 · P1-04 通用条件写与 Git 容量分离

通用条件请求原始字节上限采用现有有效用户传输的 12 MiB，JSON 请求体预算 17 MiB。Git 项目保存另按编码后的 256 KiB 限制，Git 冲突文件、TextFileCodec 保留独立上限。通用覆盖在同一排他句柄分块计算 SHA-256 后原位写入，不能保证断电原子性或阻止不遵循协作锁的写入者。

Windows E0 上 Helper Debug 构建成功。Server.Tests 的 --text-editor-only 66 项、--uploads-only 98 项、--user-execution-only 通过。LocalFileService 临时文件验证 0、1、262143、262144、262145、524288、1048576、12582911、12582912 字节的排他创建、替换、过期版本拒绝、磁盘内容及序列化请求大小，另拒绝 12582913 字节。WindowPreviews 的 --notepad-only、--image-viewer-only、--project-editor-only 通过，覆盖 Git 中文编码后超限拦截。容量夹具复跑 44 组，独立包仍复现双窗口静默覆盖。

本次未实测 HTTP 请求体中间件、跨身份进程或 SSH。12 MiB 仅是这一条条件接口的预算，不能证明覆盖所有普通写场景，尤其不能从上传接口的限制推导普通 PUT 限制。阶段保持未放行。

## E0-08 · P1-04 独立应用 HTTP 容量与冲突基线

基于 81e24f644，Windows E0，运行 `dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests -- --editor-capacity-only`。宿主工厂、ExplorerClient 和 A02、A03 正式包类均走实际代码。HTTP 处理器使用内存文件，另存路径由测试指定。首次夹具默认拒绝写权限，修正为按实际应用请求授予后复测。此入口记录基线，输出 unsafe-overwrite 即表明安全验收失败，即使进程退出 0。

- [44 组原始计数和摘要](evidence/P1-04-E0-editor-capacity.csv)覆盖每应用 22 组。0、1 字节仅 ASCII，其余 262143、262144、262145、524288、1048576 字节各测 ASCII、UTF-8 中文、UTF-8 BOM 和 CRLF。零字节执行空保存，其余等长替换首字符。逐字节比对覆盖、另存，分别关闭重开原件和副本。每组读取 3 次、普通写 2 次、条件写 0 次，无版本回执。两款应用在此夹具的打开、覆盖、另存下限均至少 1 MiB。
- **静默覆盖已复现**。两个窗口均读取 base，先后写入 first 和 second。两款应用均发送普通写，第二个窗口清除草稿标志，最终 SHA-256 为 16367aacb67a4a017c8da8ab95682ccb390863780f7114dda0a0e0c55644c7c4。仅操作内存副本。
- 此结果未测真实 Server、Helper、SSH 或 Git 嵌入上限。不得把 256 KiB Git 限制套用到独立包。切换后需将冲突断言收紧为拒绝第二次写入，并验证相同容量矩阵。

## E0-07 · P1-04 文件来源与完成检查

宿主捕获 SSH 端点引用及连接代次，Server 上下文另核对账号、工作空间和登录会话。文件能力检查应用上下文寿命。普通写、条件写、重命名、删除和创建目录在返回时复核写权，下载在返回前失效时释放流。完成检查只能阻止过期结果发布，无法撤回服务端已执行的写入。

Windows E0 的 WindowPreviews --notepad-only、--image-viewer-only、--project-editor-only 均退出 0。记事本宿主夹具在条件请求中途撤权、取消上下文、模拟 SSH 端点出现并断开。旧上下文不能取得版本、冲突或新读取，重新创建的上下文可以读取。未连接真实 SSH；仍未覆盖权限撤销后重新授予、提升到期和全部主机组合。

## E0-06 · P1-04 文档基线与条件回执

Windows E0 上运行 WindowPreviews 的 --project-editor-only 和 --notepad-only，均通过。新增模拟写入器篡改传输缓冲、错误摘要、相同内容重新建立基线、缺失版本、保存成功后旧刷新返回的检查。覆盖代码编辑器模型注入写入器分支，未证明独立包保存已使用条件写入。SDK 的 EditorSaveAttempt 只允许提交一次，尚需由宿主核对来源与授权。独立编辑器和记事本现有普通保存尚未切换。真实包容量、SSH 和跨身份行为待验证，04-1、04-2 均未放行。

## E0-05 · P1-03 软件源维护

31e872a8b 将系统包维护入口接入 repair 决定。针对只读账号、任务活动、单一索引缺失补充判断。Windows E0 重跑 E0-03 所列 Server 三组、Installation 四组、WindowPreviews 两组（37 项安装入口、三种语言与两种主题）和 Android Component 单测，均通过。目录符号链接用例仍跳过。未执行真实软件源配置或刷新，未验证设备上撤权和任务竞争。

当前代码检查点依次为 03c7f610c 公共观察、f4a3b212c Helper 只读探测、aa47705c7 组件协议及客户端、31e872a8b 软件源授权。各项依赖此前提交。下列记录按时间倒序保留，阶段放行仍受文末环境缺口约束。

## E0-04 · P1-03 任务状态核对

组件观察读取同服务安装记录及执行任务快照。服务端专项覆盖运行与恢复重叠、记录缺失、无权查看、执行任务与终态冲突、成功记录与待办冲突。没有匹配待办的同服务活动会阻止普通变更，不把该活动归到当前实例。未实现跨进程快照，读取后仍可能发生新任务。

Windows E0 上 Server 的 observations、components、postgresql 专项通过，目录符号链接仍因权限跳过。Installation 首次生命周期检查发现夹具同时授予恢复和普通动作，修正后四组专项通过。Android 离线 Component 单测通过。仍需核对独立维护入口及真实设备任务中断、重启行为。

## E0-03 · P1-03 组件协议、独立归档观察及客户端

同一工作区，E0 Windows x64。下列为各自筛选入口的实际执行结果，不能据此关闭 P1-03。

- 组件 GET 使用 [ComponentObservationService](../../RelaxKonOS.Server/Components/ComponentObservationService.cs) 聚合事实，复核 RuntimeManage 和产品授权，返回必填 observation 与 actions。客户端按模式、动作、当前许可和修订取交集。选择组件不自动请求管理许可、加载发布列表或调用计划。旧响应缺字段时拒绝解析。Android 协议与交互说明见[组件中心](../../Client/RelaxKonOS.Client.Android/docs/features/ComponentCenter.md)。
- [归档状态存储](../../Shared/RelaxKonOS.ManagedRuntimes/RuntimeArchiveStateStore.cs) 增加只读检查。组件读取使用 SingBoxComponentObservation、MihomoComponentObservation。无台账时返回内存观察，空安装标识不进入正式计划。Mihomo 官方指针独立读取，不再经控制器回查。新激活版本保存程序摘要，未核实的已有目录不能直接复用。
- Server Debug 的 --observations-only、--components-only 和 --postgresql-only 通过，符号链接分支仍跳过。覆盖只读账号、包身份错配、缺候选与独立卸载判断、待办和动作往返。ManagedRuntimes 的 runtime-lifecycle-only、mihomo-registration-only、mihomo-installation-publication-only、mihomo-runtime-http-only 分别通过 34、38、88、61 项。mihomo-lifecycle-only 在本机输出 0 项，Linux 专项未执行。
- Installation 的 --component-refresh-only、--component-lifecycle-only、--component-selection-only、--application-availability-only 通过。WindowPreviews 的 --component-installs-only 通过 37 项。--component-center-only 初次通过，新增提示后出现宿主拒绝文本断言失败，恢复本地化提示前缀后，三种语言和两种主题复测通过。Android 离线 :app:testDebugUnitTest --tests '*Component*' 首次发现旧断言把未知归属判作已就绪，改正并扩展测试后 6 个测试集共 45 项通过。两端共同读取 [partial-package.json](../../Tests/Protocol/Fixtures/Components/partial-package.json)，均拒绝更新和未声明的登记，保留需要确认的独立卸载入口。
- 还需完成按操作回执区分活动与待核对、全量来源与只读副作用审计、有效权限到期及四模式实机回归。上述结果不证明 Windows MSI、Linux 归档、跨主机正式制品和卸载重装已通过。未发布设备制品。

## E0-02 · P1-03 适配器与控制目录

同一工作区的后续改动。P1-03 尚未放行，以下只覆盖代码及本地验证。

- IComponentLifecycleAdapter 统一改为 ReadFactsAsync，适配器返回 [ComponentObservationFacts](../../RelaxKonOS.Server/Components/ComponentObservationFacts.cs)。组件状态 GET 在服务端投影。Linux Nginx 复用包身份诊断，FRP 在目录失败时仍读取两端版本，sing-box 和 Mihomo 叠加前序来源缺口。不能把归档读取失败加上包缺失当作可信 Absent。
- Helper 协议从 1.1 切换到 1.2。Windows MSI 返回安装事实和独立回执。TailscaleInstallerQuery 在 PrepareRoot 及待办清理之前分派，PostgreSqlQuery 和 PostgreSqlBackupScheduleQuery 在创建目录、修改权限和创建锁之前分派。两端共用 [ReadOnlyControlGate](../../RelaxKonOS.PrivilegedHelper/ReadOnlyControlGate.cs) 检查原有锁与证据集合。部署须同时更新 Server 与 Helper，未向设备发布。
- 通过 Helper Debug 构建，114 个警告、零错误。Server Debug 构建和 --observations-only、--components-only、--postgresql-only 均返回 0。PostgreSQL 自动化输出 20 项，Windows 目录符号链接仍跳过。新增 [控制目录测试](../../Tests/Server/RelaxKonOS.Server.Tests/ReadOnlyControlGateChecks.cs) 在临时目录验证缺根、锁争用、同长度内容变化、文件集合变化、无锁拒绝和回执序列化。测试未调用生产安装器。
- 尚须实测系统身份下的权限和真实安装回执。归档查询仍需处理 SingBoxRuntimeLifecycle、MihomoRuntimeLifecycle 的 EnsureStateAsync 及 RuntimeArchiveStateStore.Read 的 Prepare 调用。须区分原生调查与获授权初始化。公开状态的 observation 和 actions、桌面与移动消费仍待同步切换。E0-01 的环境与回收测试缺口继续保留。

## E0-01 · 2026-12-13

起点为 stateless 分支 ffcc42bed，Windows 10.0.20348 win-x64，.NET SDK 10.0.400。以下结果来自工作区的本地测试程序，没有安装或卸载系统服务。按 [P1-01](RelaxKonOS.StatelessApplications.P1-01.md) 和 [P1-07](RelaxKonOS.StatelessApplications.P1-07.md) 记录，**尚未满足 P1 放行条件**。

### 改动前基线

Server 的 --components-only 在 ComponentCatalogChecks 检查 10 个清单时失败。对照 [catalog.json](../../Shared/RelaxKonOS.ManagedRuntimes/ComponentCatalog/catalog.json) 实有 11 个组件。测试改为逐个验证 ID 集合与唯一性。Windows 创建目录符号链接返回缺少特权的 IOException，按既有跳过策略仅补充该错误码，未验证此分支。

### 已接入的路径

- [共享协议](../../Shared/RelaxKonOS.Protocol/Common/ObservationContracts.cs) 定义观察摘要、来源、问题、动作和资源。新增 --observations-only 覆盖空结果、部分失败、来源顺序、冲突隔离、契约反例和授权撤回。组件归档读取失败和 PostgreSQL 不支持使用真实适配器及模拟数据源区分。来源投影目前只在测试验证，尚未完成 P1-03 线上协议切换。
- [授权作用域](../../RelaxKonOS.Server/Observations/ObservationScope.cs) 已用于组件状态 GET，在提供者调用前与返回前复核身份和策略。文件读取策略在独立测试中覆盖 list 令牌，尚未替换文件端点。未引入新授权令牌。
- [桌面请求协调](../../Client/RelaxKonOS.Client/Services/ObservationRequestCoordinator.cs) 接入组件状态请求与宿主观察。刷新中失去读权限时取消请求并清除已知状态，恢复权限不接纳旧结果。传输客户端复核登录、主体、角色、服务和实际连接地址。

### 执行结果

以下筛选项分别执行。可在仓库根使用 dotnet run --project Tests/Server/RelaxKonOS.Server.Tests -- --observations-only 复测新增入口。桌面使用 Tests/Client/RelaxKonOS.Installation.Tests。Release 运行另加 -c Release。构建需要 Avalonia 的本地日志写入权限，测试临时目录使用独立可写根。

| 编号 | 测试程序与筛选项 | 结果 |
| --- | --- | --- |
| E0-01-A | Server Debug --observations-only | 通过。固定夹具，未连接真实 Helper |
| E0-01-B | Server Debug --components-only | 退出码 0，目录符号链接一项跳过 |
| E0-01-C | Server Debug --session-valid-only、--user-execution-only、--registry-access-only | 分别通过。有效用户筛选已移到全量模块测试之前，默认全量检查仍保留 |
| E0-01-D | Installation Debug --component-refresh-only、--component-lifecycle-only、--component-selection-only、--application-availability-only | 分别通过，含撤权后迟到响应及传输地址变更 |
| E0-01-E | Server Debug --tailscale-boundary-only、--uploads-only | Tailscale 对象回收断言失败。上传筛选在到达目标检查前也触发了该断言，不能据此判断上传功能 |
| E0-01-F | Server Release --tailscale-boundary-only | 34 项通过。与 Debug 差异尚待定位 |
| E0-01-G | Server Release --observations-only、--uploads-only | 观察通过。调整上传入口前的 Release 运行遇到 CryptographicException 拒绝访问，未定位具体原因 |
| E0-01-H | Server Debug --uploads-only、--observations-only | 将上传筛选移到无关模块检查前，重新构建后两项均退出 0。没有移除默认套件中的模块测试 |

构建曾报告 Microsoft.Bcl.Cryptography 10.0.2 的 NU1903 及 NuGet 漏洞源不可用的 NU1900。本轮未更换依赖，未据此作安全放行。

### 缺口

E1–E4 的 S0、S1 快照、恢复实证和 T0–T3 尚未取得。Linux 用户模式默认与改址、独立 SSH、跨端制品、故障副本、容量测量与真实重装均未验收。需使用改动前提交的制品采集环境基线，不能用改动后工作区结果替代。未在当前开发主机执行破坏性试验。P1-02 仍需补齐应用许可到期、授权矩阵和端到端证据。P1-03 及以后均未放行。
