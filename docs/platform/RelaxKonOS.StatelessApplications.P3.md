# P3 · 六个内置应用的原生管理推广实施方案

**状态为隔离原型实施中，尚未放行。** 基线取自 [P0 盘点](RelaxKonOS.StatelessApplications.P0.md) 和当前源码。遵循[总体设计](RelaxKonOS.StatelessApplications.Design.md)的 B02 → B03 → B04 → B08 → B09 → B07 顺序。本文给出目标接口与工作包，未修改现行协议或验证实机能力。

## 1. 准入和目标

[P1-07](RelaxKonOS.StatelessApplications.P1-07.md) 和 [P2-04](RelaxKonOS.StatelessApplications.P2-04.md) 仍记录未放行。可先做源码分析、夹具和隔离原型。正式切换前核对 P2 候选清单、38 个覆盖格、43 条专项、6 条跨应用用例的适用执行结果、恢复演练和遗留风险。缺失实机或回退证据时不得以设计完成替代准入。

目标是平台重装后，用户重新授权即可观察其范围内的原生对象。按三个问题分别决策。原生对象是否存在，是否有足够输入安全地重现变更，是否有可信依据执行维护或清理。三者不能相互推导。

| 工作包 | 可从宿主重新观察 | 必须独立保留或重新提供 | 丢失后首先关闭 |
| --- | --- | --- | --- |
| P3-01 Docker | Engine、容器、镜像、网络、卷和项目线索 | Compose 原文件与变量来源、私密引用、操作与安装收据 | 依赖缺失源的重建、整组删除和认领 |
| P3-02 Firewall | 系统策略、规则及适用范围 | 自动规则的创建凭据、引用方、原值和恢复事务 | 自动撤销及无法唯一定位的写操作 |
| P3-03 Tailscale | 节点、网络、服务及可见对端状态 | 原生节点凭据、限时登录流程及未决操作证据 | 旧流程继续执行、隐式登录或退出 |
| P3-04 Squid | 实际入口、顺序规则、认证来源和服务状态 | 认证后端、原值、发布与恢复凭据 | 无法保真的编辑及来源不明的账号写入 |
| P3-05 Tunnels | FRP 服务、配置、实例与可证实的连接 | 分用户草稿、访问授权、秘密、部署绑定及审计 | 无权查看、缺密发布及无证据清理 |
| P3-06 Databases | 服务、集群、容器线索及已授权连接中的对象 | 数据目录、登录与密钥、维护凭据、备份清单、计划和恢复事务 | 自动重置、维护、调度接管及原地恢复 |

## 2. 公共架构和接口约定

### 2.1 观察与授权

1. 按 [P1-02](RelaxKonOS.StatelessApplications.P1-02.md) 复用 ObservationScope、Observation<T>、ObservedResource<T>、ObservationSummary 和 ActionDecision。宿主先验证特性、身份、角色及资源范围，再把允许的来源交给提供者。整体 401/403 时不调用提供者。用户模式仅使用本身份可用的通道，禁止借系统 Helper 扩权。
2. 原生提供者先读事实，再叠加 [P1-03](RelaxKonOS.StatelessApplications.P1-03.md) 组件事实与 [P1-05](RelaxKonOS.StatelessApplications.P1-05.md) 的偏好、业务记录和恢复证据。表缺失或不可读单列问题，禁止为了填满列表写回旧状态。组件已安装不等于资源存在，缺包不隐藏外部对象。
3. 每项携带 ResourceKey、ProviderId、Origin、Revision、Actions 和领域事实。引用绑定主机、主体、连接代次、提供者及原生身份。名称、端口、显示序号、PID、平台 GUID 和标签均不能单独证明身份或所有权。稳定业务绑定与短期引用分存，重新连接必须重验。
4. Complete 且范围明确才允许显示确认空。Partial 保留可信子集，关闭依赖缺失来源的动作。Unavailable、Unsupported、授权单项 404 和取消分别表达。读取不更新安装、凭据、选择、日志基线或配置，不启动服务、连接未选择的远端或自动恢复任务。必要安全审计单记。
5. 客户端分开展示已发现对象、来源、运行证据、可编辑范围和维护依据。未知动作默认禁用。按主机、身份、代次和请求序号丢弃迟到结果。原作用域内的过期数据只读，跨作用域清除草稿引用、审批和秘密。跨端协议测试覆盖中英日提示及实际存在的移动调用方，Android 专项仅维护在[自有文档](../../Client/RelaxKonOS.Client.Android/docs/)。

### 2.2 变更与恢复

以下为逻辑字段和方法约定，落实到各领域的 DTO 和现有操作流程。沿用 [P1-04](RelaxKonOS.StatelessApplications.P1-04.md) 的条件写入与断连处理。避免新建统一资源登记表或通用特权命令端点。

| 环节 | 输入和输出 | 强制条件 |
| --- | --- | --- |
| Observe | scope、明确选择的来源、取消令牌 → Observation<T> | 服务端签发引用，文件、命令输出和密钥原文留在受信端 |
| Preview / Prepare | TargetRef 或 ParentRef、ExpectedRevision、类型化意图 → ReviewId、到期时间、脱敏差异、依赖和恢复条件 | 复核读取与管理范围。创建检查父范围及目标不存在。预览无生产写入，校验若需副作用则另行授权 |
| Apply / Execute | 原意图、ReviewId、OperationId → 阶段、原生提交状态、验证、审计及恢复状态 | 校验宿主提升、当前目标、版本和差异，按真实冲突域互斥。禁止将观察结果视为批准 |
| GetOperation | 原作用域和操作号 → 当前阶段、结果与重新观察提示 | 同号同意图只查原结果，异意图冲突。回执丢失不得重复执行，记录缺失不推定从未执行 |

修订使用确定性编码，覆盖该动作依赖的原生事实，排除 UI 排序、采集时间及无关动态计数。非法输入 400，缺必要修订 428，目标、修订或评审变化 409。授权收回按 401/403 处理。冲突时保留同作用域草稿并重新评审。执行端在锁内重读，无法证明原生写入目标时禁用。进入不可逆阶段前持久化受保护的最小恢复依据，审计或台账失败时分别报告已提交和待核对。仅当当前值仍等于本次写后值才补偿。无可逆方案的操作不能承诺自动回滚。

跨模块契约放在已有 Contracts 程序集，传输模型放在 [Protocol](../../Shared/RelaxKonOS.Protocol/)，同步更新 [SDK](../../Framework/RelaxKonOS.App.SDK/)、宿主注册、能力代理、模块、Helper、路由常量、正式包、调用方、测试替身、示例和说明。每个领域一次切换，不保留旧路由别名、兼容解析或旧台账回退。沿用原有受限执行能力，按领域增加必要的枚举、复核和局部变更操作。

## 3. P3-01 · B02 Docker

[Engine 观察原型](../../RelaxKonOS.Server/Docker/DockerEngineObservation.cs) 使用服务器内部授权范围和连接代次。[夹具](../../Tests/Server/RelaxKonOS.Server.Tests/DockerObservationChecks.cs) 通过 --docker-observation-only 执行。当前未接入生产路由，授权策略仅供新观察边界使用。进度与限制见[实施记录](RelaxKonOS.StatelessApplications.Progress.md)。

**基线。** [DockerCliEngineService](../../RelaxKonOS.Server/Docker/DockerCliEngineService.cs) 读取 Engine。[Compose 执行器](../../ServerModules/RelaxKonOS.ServerModule.Docker/DockerComposeExecutor.cs) 的部分接口按项目名取定义、查服务及执行动作，另有受管计划与标签校验。[DockerComposePaths](../../RelaxKonOS.Server/Docker/DockerComposePaths.cs) 定位 stack-operations.json。系统 D/docker-compose 和 Windows 个人 D/compose 可能保存不可重建的输入。ImageMirrors 和 docker_proxy_settings 单独管理。

| 接口调整 | 设计 |
| --- | --- |
| ObserveEngineResourcesAsync → Observation<DockerResourceItem> | 以已授权 Engine 身份和资源种类定位。优先原生 ID，卷等缺稳定 ID 时加入驱动、作用域及创建证据。名称复用或连接目标切换使旧引用失效 |
| [IDockerComposeService](../../Shared/RelaxKonOS.ServerModule.Docker.Contracts/IDockerComposeService.cs) 的 ListAsync、ListServicesAsync、GetDefinitionAsync | 分为 ObserveProjectsAsync、ObserveServicesAsync(projectRef)、ResolveSourceAsync(projectRef, sourceRefs)。项目返回运行成员、来源完整度、缺失输入和关联冲突。缺定义不隐藏容器 |
| PreviewAsync、DeployAsync、ApplyActionAsync | 以 EngineRef、ProjectRef、SourceRevision、成员修订和动作替换仅凭名称与 confirmed 的意图。受管计划继续校验应用身份及资源标签，外部关联不生成安装收据 |

1. 先用 CLI 的原生列表和详情对照容器、网络及卷，停止容器也纳入。Compose 标签只给项目、工作目录和文件线索。同名多根、不同 Engine 或冲突标签不自动合并。读取不拉镜像、不执行构建、不联网补源。
2. 借鉴 [P2-01](RelaxKonOS.StatelessApplications.P2-01.md) 的直接打开。用户选择有权目录及有序 Compose 文件，复核真实路径、覆盖文件、相对目录、变量来源、profiles、构建上下文和挂载。不可见秘密只返回可用性。不能证明渲染输入完整时只允许独立可验证的单容器动作。
3. 以 Engine 与项目成员协调加锁，复核实际成员及解析后的计划差异。新增挂载、暴露端口、容器替换和孤立对象分别提示。默认不清理外部卷、网络或孤立容器。中断后按操作号及实际成员判断部分完成，禁止盲目再次部署。只清理本次可证明归属的临时目录。
4. 联动 [DockerEndpoints](../../RelaxKonOS.Server/Endpoints/DockerEndpoints.cs)、[DockerApiRoutes](../../Shared/RelaxKonOS.Protocol/Docker/DockerApiRoutes.cs)、[远端客户端](../../Client/RelaxKonOS.Client/Apps/Docker/RemoteDockerClient.cs)和[界面模型](../../Applications/RelaxKonOS.App.Docker/DockerManagerViewModel.cs)。容器与项目分栏，增加选择源、缺失输入和变更预览。代理、镜像源及 Engine 控制保持独立权限。

**退出条件。** 外部容器及无源项目可见；移走源后不反向生成文件，恢复完整源并重新评审后方可部署。中断恢复后成员和服务与报告一致，共享卷内容不变。

## 4. P3-02 · B03 Firewall

**基线。** [IHostFirewallService](../../Shared/RelaxKonOS.ServerModule.Firewall.Contracts/IHostFirewallService.cs) 的更新和删除接收 int number，[端点](../../RelaxKonOS.Server/Endpoints/FirewallEndpoints.cs) 使用 rules/{number:int}。当前没有独立业务规则库。主要风险是序号变化、重复规则及部署规则误清理。

1. [LinuxUfwFirewallService](../../ServerModules/RelaxKonOS.ServerModule.Firewall/LinuxUfwFirewallService.cs) 读取实际启停、默认策略和有序规则，保留方向、接口、协议、地址族、源目标及动作。禁用时看不到规则不能推断为空。将关联 IPv4/IPv6 项作为影响集合，不能自动合并不同来源的相似规则。
2. [WindowsFirewallService](../../ServerModules/RelaxKonOS.ServerModule.Firewall/WindowsFirewallService.cs) 与 [WindowsFirewallOperations](../../RelaxKonOS.PrivilegedHelper/WindowsFirewallOperations.cs) 核对可取得的原生规则标识、策略来源、配置文件、程序、服务、端口和地址范围。显示名不唯一，策略托管或不能完整表达的规则只读。[UnavailableHostFirewallService](../../ServerModules/RelaxKonOS.ServerModule.Firewall/UnavailableHostFirewallService.cs) 返回明确缺口。
3. GET rules → Observation<FirewallRuleItem>，返回 RuleRef、原生来源、展示序号、RuleSetRevision 和逐项动作。用 PreviewRuleChangeAsync 和 ApplyRuleChangeAsync 接收 Create、Update、Remove 意图，替换数字写路由。创建绑定策略范围，修改和删除同时绑定规则及集合修订。Linux 执行前在受限端重枚举并定位当下序号，顺序变化、重复歧义或竞态无法约束时拒绝。
4. 启停和默认策略单独预览及提升。检查管理连接、独立控制台与恢复依据，可能中断唯一管理通道且无恢复路径时禁止远程应用。写后重读策略，分别验证预期允许、拒绝及原有管理连通性。自动规则单独记录创建方、引用方、原值与写后证据。已有外部规则被复用不产生删除权，最后引用释放仍须复核。
5. 同步 [FirewallServiceBoundary](../../RelaxKonOS.Server/Firewall/FirewallServiceBoundary.cs)、[路由](../../Shared/RelaxKonOS.Protocol/Firewall/FirewallApiRoutes.cs)、[客户端](../../Client/RelaxKonOS.Client/Apps/Firewall/RemoteFirewallClient.cs)和[视图模型](../../Applications/RelaxKonOS.App.Firewall/FirewallViewModel.cs)。序号仅展示，刷新后不按相同行号续选。区分普通规则显式管理与部署清理。

**退出条件。** 旧评审遇插入、重排、同名或策略接管时不误写。系统规则无需登记可见，自动清理模拟不包含共享或漂移项。远程会话及独立恢复路径有实证。

## 5. P3-03 · B04 Tailscale

**基线。** [TailscaleManager](../../RelaxKonOS.Server/Tailscale/TailscaleManager.cs) 解析 [status 输出](../../RelaxKonOS.Server/Tailscale/TailscaleStatusCommand.cs)，已有 observed、invalid-response 等分支。[控制日志](../../ServerModules/RelaxKonOS.ServerModule.Tailscale/TailscaleOperationJournal.cs)和[登录日志](../../ServerModules/RelaxKonOS.ServerModule.Tailscale/TailscaleLoginJournal.cs)分别位于 S/tailscale-operations 与 S/tailscale-login 的 operations.db。两者都不能代替节点身份。

- **先拆读取。** [TailscaleModule](../../RelaxKonOS.Server/Startup/Modules/TailscaleModule.cs) 的 Status 返回 Observation<TailscaleNodeItem>，Control 返回独立动作及阻断原因。按实际执行通道交叉核对服务状态、BackendState、本机节点、网络及授权可见对端。区分未安装、服务不可达、响应无效、明确待登录、已登录但离线和已连接。对端局部缺失不清空本机身份。
- **再改控制。** 在 [协议](../../Shared/RelaxKonOS.Protocol/Tailscale/TailscaleContracts.cs)和[模块契约](../../Shared/RelaxKonOS.ServerModule.Tailscale.Contracts/TailscaleModuleContracts.cs)保留 Operations、Execute、Recovery、Close 与登录专用流程，Prepare 增加节点或服务范围引用和期望修订。修订包含当前服务身份、网络、节点及相关设置，排除实时流量。尚未登录时绑定明确的未登录服务。切换网络、主体或设备后旧操作失效。
- **恢复规则。** [操作协调器](../../ServerModules/RelaxKonOS.ServerModule.Tailscale/TailscaleOperationCoordinator.cs)和[登录协调器](../../ServerModules/RelaxKonOS.ServerModule.Tailscale/TailscaleLoginCoordinator.cs)先核对原生结果。登录挑战仅向发起者限时展示，过期后清除敏感载荷，保留必要审计。未决记录不得因到期自动视为成功。日志丢失时重查，不能确认则阻断重复动作。关闭流程、平台重装和节点退出相互独立。
- **客户端。** [RemoteTailscaleClient](../../Client/RelaxKonOS.Client/Apps/Tailscale/RemoteTailscaleClient.cs)和[TailscaleViewModel](../../Applications/RelaxKonOS.App.Tailscale/TailscaleViewModel.cs)分列节点、登录流程和恢复状态。仅可信待登录且具备权限时显示登录动作，查询失败显示重试读取。控制动作可能中断当前通道时按 Firewall 的独立恢复条件验收。

**退出条件。** 两套测试日志分别缺失及同时缺失时，已登录节点仍按实际状态呈现。断连后不重复登录，过期挑战不跨用户复用，停止平台不引发节点登出。

## 6. P3-04 · B08 Squid

**基线。** [SquidGatewayService](../../RelaxKonOS.Server/GatewayProxy/SquidGatewayService.cs) 的 GetConfigurationAsync 在 Gate 内读取配置状态并结合 Managed 与 RecoveryRequired。P/state/squid-configuration.json 在平台侧，[SquidOperations](../../RelaxKonOS.PrivilegedHelper/SquidOperations.cs) 还涉及 /etc/squid/squid.conf、relaxkonos.previous.conf、relaxkonos.pending、relaxkonos-publications 和 relaxkonos-lifecycle。清平台快照无法证明生产配置未变或上次发布已结束。

### 6.1 发现和编辑

1. 按服务定义、可信进程参数及已核实默认路径定位入口。受限端读取文件图，记录 include 调用顺序、真实文件身份、匹配集合、原始字节、注释、续行和范围。限制深度、文件数、累计字节和耗时，循环、越界、不可读或动态来源返回缺口。沿用 [P2-02](RelaxKonOS.StatelessApplications.P2-02.md) 的事务方法，独立实现 Squid 语法。
2. 分别投影监听、ACL 定义、引用、认证来源和有序 http_access 规则，保留同名 ACL 多次声明、否定条件和未知指令。不得先按名称排序再生成配置。原生声明、最近校验、服务状态和代理请求证据分列。认证后端不支持时标未知，不把配置中的用户名当作完整账号列表。
3. 首版只开放可唯一定位、无共享副作用的字面量变更，例如独立监听参数。规则顺序调整、跨文件 ACL 复用、未知认证指令先只读。不能保证原有访问语义时仅展示影响。平台快照可用于对照历史，不能作为全量覆盖模板。

### 6.2 接口及发布

| 入口 | 改造 |
| --- | --- |
| [GatewayProxyEndpoints](../../RelaxKonOS.Server/Endpoints/GatewayProxyEndpoints.cs) 的 Configuration、Status | ObserveConfigurationAsync(instanceRef) 返回 Observation<SquidDirectiveItem>、入口修订及授权字段。Status 独立返回运行和恢复证据 |
| [SquidContracts](../../Shared/RelaxKonOS.Protocol/GatewayProxy/SquidContracts.cs) 的 Preview、Validate、Apply | 用节点引用、字段补丁、ExpectedRevision 和评审绑定替换普通编辑的全量配置。修订覆盖入口图、ACL 依赖及顺序。Validate 使用受限完整候选，不改变活动配置 |
| GetAccountsAsync、MutateAccountAsync、ExecuteAsync | 绑定认证后端与单独权限，账号变更不隐式发布配置，服务控制不重建快照。已有待恢复标记先核对操作、原值与当前值 |

锁内复核引用图及差异，首版限单个物理文件。隔离候选必须能等价解析所有引用，使用受信原生校验器，通过后保留安全属性、条件切换、复验并按原状态重载。用受控目标测试允许、拒绝和需要认证的请求，确认请求确实经过目标代理。停止实例不自动启动。失败时仅在无后续改写时恢复旧值，并重复正反向访问测试。

[RemoteSquidClient](../../Client/RelaxKonOS.Client/Apps/Squid/RemoteSquidClient.cs) 与 [SquidViewModel](../../Applications/RelaxKonOS.App.Squid/SquidViewModel.cs) 增加原生来源、顺序位置、影响预览和恢复提示。无快照时不填默认配置提交。**退出条件**为移除快照后仍能按原序观察，非目标字节不变，拒绝策略与认证均无意外放宽，发布失败后有真实代理请求证据。

## 7. P3-05 · B09 Tunnels

**基线。** [ITunnelService](../../RelaxKonOS.Server/Tunnels/ITunnelService.cs) 按 userId 和 GUID 管理资料与定义。[FrpTunnelProvider](../../RelaxKonOS.Server/Tunnels/FrpTunnelProvider.cs) 的 ListAsync 先按用户查 TunnelServerProfiles，再读 TunnelDefinitions。ApplyAsync 使用资料及定义，普通路径为 S/tunnels/frp/{profile}/frpc.toml。[Linux 管理器](../../RelaxKonOS.PrivilegedHelper/LinuxFrpServiceManager.cs) 在 /var/lib/relaxkonos-components/frp 下保留版本和实例的 active.toml、instance.json 与 .helper-integrity.json。

1. **先分四类状态。** 连接偏好和未发布草稿按用户保留。实际服务和配置只读发现。TunnelSecrets 经[秘密存储](../../RelaxKonOS.Server/Secrets/DataProtectionSecretStore.cs)保护。TunnelAuditEntries、配置发布和实例完整性证据单独保留。旧资料 GUID 仅能定位自己的草稿，不能充当进程操作授权。
2. **发现实例。** Linux 核对服务、启动参数、实际配置与 Helper 证据。Windows 核对 Helper 管理的运行实例、程序身份及参数。Server 自持子进程另记生命周期。未经授权不枚举其他用户的实例详情。由程序、服务、启动代次、配置文件身份及运行归属区分实例，禁止重放旧 PID。仅有文件或进程不能证明隧道连通。
3. **解析和绑定。** 先支持可确认的 frpc TOML，提取脱敏服务端、代理名称、类型及允许展示的端点，引用文件、模板、环境变量和不支持格式出现缺口时降级。状态证据来自实际可用的受信运行接口或独立端到端验证。配置中存在 Token 不表示平台可读取或重新发布。管理员观察与用户授权绑定分别审计，禁止按同名资料自动关联。
4. **拟议接口。** [TunnelEndpoints](../../RelaxKonOS.Server/Endpoints/TunnelEndpoints.cs)、[路由](../../Shared/RelaxKonOS.Protocol/Tunnels/TunnelApiRoutes.cs)和[契约](../../Shared/RelaxKonOS.Protocol/Tunnels/TunnelContracts.cs)分开 ListDraftsAsync、ObserveInstancesAsync、ObserveTunnelsAsync(instanceRef)、BindProfileAsync 和 PreviewPublishAsync/ApplyPublishAsync。绑定需明确来源、对象、授权主体与范围。发布绑定实例修订、草稿修订、依赖文件和秘密版本引用。令牌设置保留独立入口，响应只给可用性。Stop 与日志读取使用实例引用和各自权限。
5. **发布及恢复。** 一次锁定目标实例和关联草稿，核对秘密版本及受信执行身份。缺密、目标不一致或无法保真时拒绝生成，更不能以空值覆盖。暂存、备份与日志执行最小可读权限。切换后分别核对加载版本、连接和受控隧道流量。失败保护外改，移除草稿不停止进程，解除绑定不删除服务。选择 frp 的现有卸载风险交 P5。
6. **客户端。** [RemoteTunnelClient](../../Client/RelaxKonOS.Client/Apps/Tunnels/RemoteTunnelClient.cs) 与 [TunnelManagerViewModel](../../Applications/RelaxKonOS.App.Tunnels/TunnelManagerViewModel.cs) 分列草稿、原生实例、连接和绑定状态，提供重新授权、补充秘密与差异确认。配置及诊断中不显示秘密原文。

**退出条件。** 新库下独立服务仍能通过受控流量，管理员可查看授权脱敏信息，其他用户不可见。Server 自持进程按当前 StopAsync 行为单独记录停服影响，不能宣称独立存活。若目标要求跨停服而当前模型不支持，记录阻塞并交 P4/P5，不自动转成系统服务。

## 8. P3-06 · B07 Databases

**基线。** [DatabaseQueryHost](../../RelaxKonOS.Server/Databases/DatabaseQueryHost.cs) 通过 Helper 查询 PostgreSQL 和 MySQL，前者已有可选实例 GUID，后者的 ReadMySqlAsync 未传实例引用。[凭据端点](../../RelaxKonOS.Server/Endpoints/DatabaseEndpoints.cs) 中 MySQL 也使用 PostgreSqlCredentialStore，校验安装权限、提升和实例状态。不能假定本机服务、数据库登录与软件维护共享同一身份。

| 层次 | 状态与目标边界 |
| --- | --- |
| 原生发现 | PostgreSQL 按服务、集群名、主版本、配置与数据目录区分，Linux 核对 /etc/postgresql/{major}/{name}。MySQL 独立解析可证实的服务及配置来源。Windows 只开放已具备的服务与连接观察，不推断 Linux 维护能力 |
| 容器及远端 | 经 P3-01 授权 Engine 观察容器身份、映射和挂载，仅作候选。远端仅接受用户明确选择的目标，沿用引擎连接、TLS 和地址策略。禁止扫描网段、枚举默认口令或按端口推断归属 |
| 业务连接 | [PostgreSqlCredentialStore](../../RelaxKonOS.Server/Databases/PostgreSqlCredentialStore.cs) 及 [DatabaseCredentialStore](../../RelaxKonOS.Server/Databases/DatabaseCredentialStore.cs) 的秘密按主体、引擎和目标隔离。K 不可用或 S/database-secrets 引用失效时要求重新提供，禁止重置宿主或数据库账号 |
| 实例维护 | [PostgreSqlInstances](../../RelaxKonOS.PrivilegedHelper/PostgreSqlInstances.cs) 的 postgresql-control/state.json、instance-*.json 与 [MySqlMaintenance](../../RelaxKonOS.PrivilegedHelper/MySqlMaintenance.cs) 的 mysql-control 只为受支持维护提供证据。丢失不隐藏已识别服务，也不授权重建、升级、迁移、调参或删除 |
| 备份与恢复 | 保留计划、保留策略、清单、校验摘要、上次执行、运行租约和恢复事务。数据目录、备份根、密钥和控制根独立核对，禁止把位于同一 D 下的备份当作重装恢复保障 |

### 8.1 契约及代码范围

- 在[引擎协议](../../Shared/RelaxKonOS.Protocol/Databases/)中以 ObserveInstancesAsync(engine, scope) 返回 Observation<DatabaseInstanceItem>，分列 ServiceState、ConnectionState、CredentialState、MaintenanceEvidence 与 BackupState。复核现有 PostgreSqlObservationSnapshot，避免把单实例快照直接扩到其他引擎。
- TestConnectionAsync(instanceRef, credentialRef)、ObserveObjectsAsync(connectionRef, parentRef) 使用绑定主体与代次的连接。先验证服务端身份，再按数据库实际授权查询库、架构和对象。无登录可看已授权服务摘要，无查询权限不能返回空库。凭据提交只走专用安全入口。旧连接不能因同端口重用自动切换到另一实例。
- 区分普通登录凭据与已有安装维护凭据。维护沿用原宿主和 Helper 的权限、提升及操作计划，PreviewMaintenanceAsync 复核控制记录、实例身份、配置和数据目录，执行前重读。外部实例未建立可信维护关系时仅开放明确授权的连接能力。不得由连接成功推导文件系统或管理员权限。
- 同步 [IDatabaseExecution](../../Shared/RelaxKonOS.ServerModule.Database.Contracts/IDatabaseExecution.cs)、[DatabaseQueries](../../ServerModules/RelaxKonOS.ServerModule.Database/DatabaseQueries.cs)、[观察模块](../../ServerModules/RelaxKonOS.ServerModule.DatabaseObservation/DatabaseModuleHostEntry.cs)、[ModuleHost 客户端](../../RelaxKonOS.ServerModuleHost/DatabaseObservationClient.cs)和[服务注册](../../RelaxKonOS.Server/Startup/DatabaseServiceRegistration.cs)。检查进程内与独立模块的相同授权和错误语义。
- [PostgreSQL 客户端](../../Client/RelaxKonOS.Client/Services/Databases/PostgreSqlClient.cs)、[MySQL 客户端](../../Client/RelaxKonOS.Client/Services/Databases/MySqlClient.cs)和[数据库界面模型](../../Applications/RelaxKonOS.App.Databases/DatabaseViewModel.cs)先选实例，再分别显示连接、对象、维护及计划。实例变化时释放旧连接和缓存，不自动提交旧凭据。

### 8.2 调度交接

[PostgreSqlBackupScheduleHost](../../RelaxKonOS.Server/Databases/PostgreSqlBackupScheduleHost.cs) 与 [Scheduler.TickAsync](../../RelaxKonOS.Server/Databases/PostgreSqlBackupScheduler.cs) 先区分计划存在、执行器在线和最近一次成功。拟将领取与完成关联到稳定计划标识、目标身份和计划触发时点，采用持久独占领取与去重。恢复计划时先核对原操作、备份文件、摘要及完成凭据，未确认时暂停，不能仅因租约过期重跑。缺计划不按目录内容猜测，错过周期按显式策略处理。

**退出条件。** PostgreSQL 与 MySQL 分别验证无台账发现和重新授权查询。旧密钥失效不更改账号。PostgreSQL 对同一到期项模拟双执行器、断连及重启，最终只生成一份有效备份，校验后在独立空实例试恢复并核对样本数据和权限。不得据此宣称 MySQL 具备同等调度能力。Server 停止后的持续调度交 P4 验证。

## 9. 实施顺序与发布

| 顺序 | 交付 | 放行依赖 |
| --- | --- | --- |
| 准备 | 固化现状与独立样本，盘点每个写入者、自动任务和清理消费者。先隔离旧整表提交、按序号删除及自动归属推断 | P1、P2 交接材料完整，候选版本与可恢复副本核验通过 |
| P3-01 Docker | Engine 观察 → 项目与来源分离 → 计划与恢复 | 源缺失、安全降级和卷保护通过，输出容器与挂载证据 |
| P3-02 Firewall | 原生身份 → 集合修订 → 连通性和引用保护 | 01 通过。独立管理通道和重复规则回归通过 |
| P3-03 Tailscale | 状态读取 → 登录与控制隔离 → 失效及恢复 | 02 通过。网络切换不丢管理路径，旧挑战失效 |
| P3-04 Squid | 来源图 → 只读呈现 → 局部提交与访问验证 | 第一批通过，P2-02 保真与恢复样本可用 |
| P3-05 Tunnels | 运行发现 → 主体绑定 → 秘密、发布与停服验证 | 04 通过，凭据隔离和受控网络端点就绪 |
| P3-06 Databases | 原生服务 → 容器及显式远端 → 登录 → 维护 → 备份试恢复 | 05 通过，具备独立备份与目标实例，禁止在源库试恢复 |
| P3-07 集成 | 同机权限、交叉依赖、故障与重装，汇总 P4/P5 交接 | 六项专项与公共矩阵全部通过，未决事项有明确边界 |

每项先在隔离构建验证只读能力，再接入条件写入、客户端与恢复，不发布半套协议。仅变更独立模块且宿主支持当前契约时，按[模块生命周期](../architecture/RelaxKonOS.ServerModuleDistribution.Design.md)最小发布签名测试包，验证回执、运行版本、健康与实际功能。涉及共享契约、Core 注册或 Helper 时部署匹配组件并记录原因。切换前排空未决操作，回退前冻结写入并核实原生状态，禁止用旧数据库覆盖宿主变化。

本阶段不新增软件安装、版本切换、更新和自动卸载能力。若后续改变上述生命周期，遵循[受管运行时设计](RelaxKonOS.ManagedRuntimes.Design.md)并同步跟踪项和应用文档。按 [P1-06](RelaxKonOS.StatelessApplications.P1-06.md) 输出只读影响，风险判断和可靠清理凭据始终分开。

## 10. 集成测试与验收

### 10.1 环境和公共矩阵

沿用 [P1-01](RelaxKonOS.StatelessApplications.P1-01.md) 和 P2-04 的 E0–E6、EF、H1/H2、A/B、S0/S1、D0 原库、D1 可重建状态缺失、D2 新库重新授权、DF 故障副本。E1 Linux 系统与 E3 Windows 系统按真实支持范围执行，E2、E4 验证个人模式有效身份与明确拒绝，E5 使用独立受控目标，E6 验证正式客户端，EF 每项从已验证快照独立还原。每个领域准备一个外部样本、一个平台产生的样本或流程、一个受限目标和一个无关对照。无原生提供者的平台验证 Unsupported，不能以此代替支持平台实测。

| 公共编号 | 每个应用分别执行 | 强制判定 |
| --- | --- | --- |
| C1 | D0、D1、D2 同一原生样本对照，清掉选择与可重建索引 | 已知授权对象零漏项、零重复、零误认领。新身份不继承旧授权 |
| C2 | 无权、部分失败、Helper 离线、无支持、合法空和取消 | 整体拒绝零提供者调用。缺口不显示确认空，不自动初始化或提权 |
| C3 | 刷新及取消各两次，切 H1/A 到 H2/B，延迟回送旧结果 | 零串用，配置、账号、ACL、服务、业务记录无额外写入。独立审计单列 |
| C4 | 预览后外改、目标替换、权限收缩，再发旧请求 | 修订或权限校验拒绝，无旧意图落地，不覆盖第三方修改 |
| C5 | 提交断连、记录失败、执行器重启、补偿前再外改 | 同号至多一次实际提交。原生状态可核对，冲突待恢复，解除故障后另证正常恢复 |
| C6 | 隔离副本中停 Server、保留业务资源卸载、重启、重新安装与认证 | 逐时点核对外部服务、原生数据与权限。风险路径只做预览和模拟，脚本无法安全表达时阻塞，不绕过保护 |

### 10.2 专项和组合用例

| 编号 | 操作 | 必须满足 |
| --- | --- | --- |
| D01 | 两 Engine 同名项目、外部容器和同名重建 | 身份隔离，旧引用不能操作新对象 |
| D02 | 移走 Compose 覆盖文件、变量或秘密，再恢复并更改挂载 | 容器可见，重建禁用，输入恢复后须重新预览，不泄露秘密 |
| D03 | 部署中断、共享卷与外部网络、孤立容器并存 | 按成员核对结果，受控服务真实可达，无共享数据丢失 |
| F01 | UFW 重排、重复、双栈，Windows 同名与策略托管规则 | 不按旧序号写，不误改其他策略 |
| F02 | 明确授权变更后分别测试允许、拒绝与独立管理通道 | 三类结果符合预期，失败时能恢复原策略或明确阻断 |
| F03 | 两应用引用同一规则，撤销一方再外改 | 共享、漂移及外部规则不进入自动清理 |
| T01 | 分别隔离两套日志，服务已登录、离线、不可达及响应损坏 | 状态分明，无自动登录、退出或重置 |
| T02 | 登录挑战到期、换账号、换网络、旧操作继续执行 | 旧引用失效，敏感内容不跨主体 |
| T03 | 控制完成后丢回执，重启平台 | 先核对本机与网络实际状态，不重复控制，对照节点正常 |
| Q01 | 无平台快照，嵌套 include、重复 ACL、否定和未知规则 | 来源和顺序正确，复杂内容只读，原文未变化 |
| Q02 | 变更安全字段，校验允许、拒绝和认证代理请求 | 仅评审字节变化，不能绕过代理或放宽策略 |
| Q03 | 校验、重载、健康检查失败及外部再次修改 | 不发布无效候选，不覆盖外改，安全恢复后原请求结果一致 |
| R01 | 无资料库，外部 FRP 服务与 Server 子进程并存 | 分别记录停服影响，独立服务有真实端到端流量 |
| R02 | 两个主体同名资料，缺密、换密或解除绑定 | 无跨用户读取，零空密发布，解除绑定不删服务 |
| R03 | 发布中断、实例替换、丢收据后核对清理 | 不重放旧 PID，不自动认领，日志及导出无秘密 |
| B01 | 两引擎、多个集群、容器同端口和显式远端，无旧实例台账 | 来源不串，重新授权后读到预置对象，非授权库不可见 |
| B02 | 丢失密钥、维护记录漂移、目标被替换 | 不重置账号，不自动迁移或接管，源库及目录不变 |
| B03 | PostgreSQL 计划恢复、并发领取、重启及隔离试恢复 | 同一到期项一份有效备份，恢复数据、对象及权限符合原样本 |
| I01 | Docker 承载测试数据库，卷与外部挂载相交，移走 Compose 源 | 数据库连接能力独立判断，项目不能重建或误清理卷 |
| I02 | 在独立控制台保障下组合 Firewall、Tailscale、代理与隧道 | 逐层确认允许与拒绝，故障只影响预期依赖，不误发登录或改全局策略 |
| I03 | 六应用同时打开，切换主体、重启模块并共同重装 | 旧引用均失效，其他模块健康，原生结果和凭据边界按领域逐项核对 |

### 10.3 现有测试落点与通过条件

当前 [Server 测试运行器](../../Tests/Server/RelaxKonOS.Server.Tests/Program.cs) 按参数分支返回，筛选项分别启动。以下为回归起点，新用例须实际注册并记录命中情况。

- Docker 从 [DockerChecks](../../Tests/Server/RelaxKonOS.Server.Tests/DockerChecks.cs) 的相关分部及 --docker-resources-only、--docker-compose-config-only、--docker-process-recovery-only 切入。
- Firewall 使用 --firewall-boundary-only、--firewall-read-only、--windows-firewall-only，Tailscale 使用 --tailscale-boundary-only 和 [边界检查](../../Tests/Server/RelaxKonOS.Server.Tests/TailscaleBoundaryChecks.cs)。
- Squid 从 --squid-only、[网关检查](../../Tests/Server/RelaxKonOS.Server.Tests/SquidGatewayChecks.cs)和[桌面检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/SquidWorkspaceChecks.cs)扩展。Tunnels 从 --frpc-state-only、--frpc-lifecycle-only 与 [NetworkProxyTunnelChecks](../../Tests/Server/RelaxKonOS.Server.Tests/NetworkProxyTunnelChecks.cs)扩展。
- Databases 从 --postgresql-only 与[备份自动化检查](../../Tests/Server/RelaxKonOS.Server.Tests/PostgreSqlBackupAutomationChecks.cs)扩展，另补 MySQL、远端及容器来源实测，不能以 PostgreSQL 通过代替。

6 项公共场景按 6 个应用展开 36 格，另有 18 项专项与 3 项组合，合计 57 个基础覆盖项。每项按平台、身份、数据组与故障分支展开。记录制品摘要、运行模式、样本、操作号、脱敏差异、实际业务探针、对照、恢复结果与复测编号。配置、秘密、真实用户及完整安全描述符不入库。

所有适用行和既有回归全部通过方可关闭阶段。失败、阻塞、未执行不得计作成功。不适用须有平台依据及拒绝证据。发生越权、误删、静默覆盖、秘密泄露、重复执行或假成功立即停止后续写入，保留现场并从独立副本复测。公共权限、契约或恢复逻辑改变时重跑六应用矩阵。

## 11. 后续交接

- **P4** 接收按用户隔离的秘密与恢复样本、任务领取去重、备份计划和停服跨周期证据。重点联测 B07 与 C05、B02 与 C04，以及隧道自持进程和独立服务的生命周期差异。P3 不宣称平台停机期间调度已独立运行。
- **P5** 接收挂载、配置、证书、账号、数据和备份根的交叉引用，自动规则使用方、安装收据与原值、外部对象保护清单和现有卸载脚本阻塞项。无可信依据时保留对象，模拟候选不授权实际删除。
- 正式交接需附六应用支持矩阵、失败修复与复测索引、可重复恢复样本、未支持边界及负责人。当前仅完成方案编制。
