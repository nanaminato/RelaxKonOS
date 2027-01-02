# RelaxKonOS 事件与告警中心

[独立监测进程所有权](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#watch-handoff-1096) Linux Docker、Guardian 和 FRPC 的独立进程在采样入口、事件提交前及空闲期间每五秒复查启动时持有的锁文件。检测到失锁后取消服务并返回 75，由服务管理器负责重启。Docker 主进程和独立监测还在探测、确认和提交时核对来源锁与启用状态。无法确认的结果不作为故障或恢复证据。文件身份核验与 SQLite 提交分属不同系统，仍存在最终检查后的竞争窗口。

统一日志时间线按来源复核工作区权限。读取 Docker 容器日志需要当前控制权。若查询期间转移控制权，原窗口下次收到的结果会撤回容器日志，仍有权读取的来源继续显示。见[来源授权与交接验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#timeline-source-access)。

> 本文统一维护产品设计、当前实现与验证边界。服务端事件账本和告警投影、授权查询/处理 API、部署及 Compose 的最小事件发布已实现；桌面目前提供摘要和告警列表。详情、处理交互、完整领域采集与可靠重放尚未全部实现。

## 1. 定位

汇总宿主的运行风险，将同一故障聚合为可查询告警，并通过受控入口连接原应用的处理流程。中心不替代领域操作账本、安全审计或运行日志，也不自动执行重启、回滚或部署。Server 是事件与告警的数据来源。

## 2. 当前实现

### 已实现

- 第一版契约冻结：首批事件类型、来源、默认严重性、资源类型、固定跳转种类和人工关闭允许范围由 `EventAlertCatalog` 集中定义。
- 核心持久化：独立 SQLite 事件账本、告警投影、处理动作和抑制表；事件以 source event key 幂等追加，告警以目录控制的 dedupe key 聚合。
- 查询面：`/api/v1.0/event-alerts` 的事件和告警分页、筛选、随页汇总及告警详情 API，以及 page-size 和 cursor 验证。
-  基础受控动作：确认、允许类型的人工关闭、期限抑制和解除抑制；说明限制为 1–512 字符并在持久化前净化。
- 审计失败关闭：详情读取及所有处理动作均先写 Security Audit；审计不可写时不执行处理动作。
- 实时失效通知：独立、授权的 SignalR hub 只传递 alert ID、版本、状态、严重性和次数；客户端必须重新读取 REST 数据。
- 最小读取体验：官方 `relaxkonos.event-alerts.roapp` 只声明读取权限。应用使用 SDK 读取摘要与告警列表，提供三语界面、手动刷新和变更订阅。首次读取成功后通过 `IServerAlerts.WatchAsync` 订阅，连接、重连和收到变更时回读权威列表。连接期间每 30 秒补读其他进程的变更，断开后间隔 15 秒重试。时间线标签页延后到返回列表时刷新。关闭窗口取消订阅。Standard 和 Developer 随发行包提供该应用。
- 桌面权限目录定义了读取和管理两项权限，官方包只使用读取。Server 已注册 `EventsRead`、`EventsManage` 和 `EventsCriticalSuppress`。严重告警抑制在当前控制权之外，还需专用的管理员评审授权。
- 应用部署和 Compose 在操作结果持久化后发布事件。Core 启动时回读保留的终态，告警写入失败会唤醒对应采集器。
- `DockerStackOperationCoordinator` 在持久终态写入后按项目稳定身份发布失败、部分失败及经观察的成功恢复；取消和中断不发布恢复，幂等重放不产生第二事件。

- 证书临近过期与过期扫描，以及手工与自动续期的失败、重试耗尽和成功恢复。Core 启动后补读独立执行器在停服期间持久化的到期观察和续期尝试。
- Guardian 工作负载事件的持久化、按页读取、事务去重和重启回补。空库保存新基线，早于基线或当前告警最新时间的事件只保留在时间线。

- 启用告警中心时，Core 在启动和每 30 秒按固定截止时间分批处理到期抑制，每批最多 128 项。事务只重开仍为 Suppressed 的告警，提交后发送变更，已经恢复的告警保持 Resolved。停机期间到期的记录在启动后处理。[第 1141 轮验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#alert-expiry-1141)覆盖双写入者、撤权和桌面正式包自动回读。

### 尚未实现或未验收

- 操作台账被裁剪后的故障重建、两次扫描之间发生且已消失的证书过期状态重建、Docker 引擎信息、版本、资源清单、存活检查、内置网络详情和六个指定资源检查以外的独立请求卡死和 Windows 系统版 Core 停机期间的隧道断开恢复监测。
- 受保护 Server 实际服务的停启故障演练。
- 按目标领域的二次资源授权、Critical 独立权限角色以及跳转请求审计。
- 详情抽屉、处理操作界面、壳状态徽章/toast、固定激活处理器和各领域深链。
- Linux Docker/FRP 与 Windows Guardian 的真实环境演练、容量/性能、完整 README/帮助文档和 Android 读取契约评审。

## 3. 当前交互与设计边界

桌面应用还提供独立授权的「日志与故障时间线」。时间线临时查询各领域的日志和操作回执，详情见 [APP-019 统一日志与故障时间线](../application-ideas/proposals/LogsTimeline.md)。告警账本和处理权限继续沿用本文契约。

桌面应用 `relaxkonos.event-alerts` 显示本地化摘要、告警列表和刷新入口。只读 SDK 的 `ServerAlert` 包含 `AlertId` 和 `LastOccurredAt`。列表显示最近发生时间（UTC），按 F5 刷新时按告警 ID 恢复选择，未获授权时需主动点击请求访问；同名告警不继承已消失条目的选择。后文详情、处理、深链、通知和可靠采集描述的是设计契约，不能由现有读取界面推定为已交付。Android 的客户端行为维护在 Android-owned 文档中。

## 4. 非目标

- 不替代 Security Audit、领域 operation journal、原始运行日志、指标、分布式追踪或各应用历史页面。
- 不在第一阶段引入短信、邮件、Webhook、移动端推送、SIEM 导出、值班排班、任意规则脚本或跨主机集中控制。
- 不自动执行重启、回滚、重签证书、重新部署或修改隧道；“处理”只能跳转到现有授权/确认流程。自动修复需要独立设计与明确的风险策略。
- 不展示原始 Docker/FRP/Guardian 输出、完整路径、域名、账号、IP、token、私钥、请求体或异常堆栈。
- 不将所有 `Warning` 日志都制成告警；高频健康采样、正常重试和预期停机必须去噪。

## 5. 术语与不变量

| 名称 | 含义 |
| --- | --- |
| 信号（signal） | 某领域发出的、已净化且有稳定类型的事实；可表示失败、恢复或风险阈值跨越。 |
| 事件（event） | 中心持久化的一条不可变信号记录。它是时间线和取证索引，不会被编辑或删除。 |
| 告警（alert） | 由一个或多个同类事件投影出的当前问题；有 open / acknowledged / resolved / suppressed 状态。 |
| 事件类型 | 封闭的、版本化字符串，例如 `deployment.operation_failed`；不是自由文本日志分类。 |
| 问题码 | 既有领域或本中心定义的稳定、无秘密的代码；本地化文案不能作为判断条件。 |
| 资源引用 | 中心内部使用的受控 UUID 或经 `IObservabilitySanitizer` 生成的引用，绝非原始资源名。 |
| 跳转目标（remediation target） | 枚举化的应用、页面和资源 ID 组合；不是可由 Server、日志或外部输入提供的 URI。 |

不变量：事件只追加；同一个事件只入库一次；中心不写入任何领域资源；告警的“已解决”必须有恢复信号、已验证的当前状态或明确的人工关闭理由，不能因用户点击确认而自动解决。

## 6. 领域模型与状态机

### 6.1 事件与告警分离

`OperationalEvent` 是内部不可变持久模型；它至少包含：`EventId`、`OccurredAt`、`Type`、`Severity`、`Source`、`Outcome`、`ProblemCode`、`CorrelationId`、可选 `OperationId`、`ResourceType`、`ResourceReference`、`DedupeKey`、受限 `Evidence`、`RemediationTarget` 与 `PayloadVersion`。

`OperationalAlert` 是对事件的投影，至少包含：`AlertId`、`DedupeKey`、`Type`、当前严重性、状态、首次/最后发生时间、发生次数、最后事件 ID、确认者安全引用/确认时间、处理说明引用、解决者/时间与解决原因。相同 `DedupeKey` 的活跃信号更新同一告警的次数和最后发生时间；恢复信号只解决其对应 key 的打开/已确认告警。

`DedupeKey` 由中心按照封闭类型与安全资源引用生成，例如：

```text
deployment.operation_failed : deployment-application:<applicationId>
certificate.renewal_failed  : certificate:<certificateId>
guardian.agent_unavailable  : guardian-agent:<instanceId>
guardian.workload_unhealthy : guardian-workload:<workloadId>
docker.engine_unavailable   : docker-engine:<instanceId>
docker.api_timeout          : docker-api:<instanceId>
docker.inventory_timeout    : docker-inventory:<instanceId>
docker.ping_timeout : docker-ping:<instanceId>
docker.container_list_timeout : docker-container-list:<instanceId>
docker.image_list_timeout : docker-image-list:<instanceId>
docker.network_list_timeout : docker-network-list:<instanceId>
docker.volume_list_timeout : docker-volume-list:<instanceId>
docker.network_inspect_timeout : docker-network-inspect:<instanceId>
docker.container_inspect_timeout : docker-container-inspect:<targetId>
docker.container_stats_timeout : docker-container-stats:<targetId>
docker.container_logs_timeout : docker-container-logs:<targetId>
docker.image_inspect_timeout : docker-image-inspect:<targetId>
docker.target_network_inspect_timeout : docker-target-network-inspect:<targetId>
docker.volume_inspect_timeout : docker-volume-inspect:<targetId>
tunnel.disconnected         : tunnel:<tunnelId>
```

相同资源的不同根因以 `problemCode` 作为事件证据，而非盲目拆成无限告警。若实施盘点证明某类问题必须独立跟踪，变更其 dedupe 规则、测试和文档；不要在调用点私自拼接 key。

### 6.2 告警状态

```text
signal failure/risk ──> Open ── user confirms ──> Acknowledged
       │                    │                         │
       └── recovery ────────┴─────────────────────────┴──> Resolved

Open/Acknowledged ── authorized suppression rule ──> Suppressed
Suppressed ── rule expires or is removed + signal remains ──> Open
```

- `Open`：需要注意，尚无人确认。
- `Acknowledged`：有人正在处理；新同 key 事件仍递增次数，只有严重性升级时才重新产生本地提示。
- `Resolved`：领域报告恢复、中心检查证明恢复，或有权限的用户以结构化原因人工关闭。人工关闭不伪造领域已恢复。
- `Suppressed`：临时静默显示/提示，仍保留事件和安全审计；必须有原因、创建人和到期时间，不能无限期抑制 `Critical`。

第一阶段只支持一次性、单告警的确认和有时限的抑制；批量确认、任意 DSL 和持久化全局静默留给后续设计。

### 6.3 首批事件目录

| 类型 | 来源与触发 | 默认级别 | 恢复或关闭依据 | 跳转 |
| --- | --- | --- | --- | --- |
| `deployment.operation_failed` | `ApplicationDeploymentCoordinator` 写入失败或恢复失败终态 | Error / Critical | 新部署成功、明确人工关闭 | 应用部署的 operation/detail |
| `certificate.renewal_failed` | `CertificateRenewalWorker`/证书操作失败 | Error | 同一证书续期成功 | 证书详情和操作 |
| `certificate.renewal_exhausted` | 连续失败达到现有重试上限 | Critical | 重试计数重置且续期成功 | 证书详情 |
| `certificate.expiring_soon` | 启动、操作成功及每小时复查阈值 | Warning / Critical | 新 `NotAfter` 超出阈值、吊销或删除 | 证书详情 |
| `guardian.agent_unavailable` | Server 心跳连续失败、IPC 超时或服务非运行 | Critical | 连续成功心跳 | Guardian 概览/安装指引 |
| `guardian.workload_failed` | Agent 记录启动失败、退出或重启预算耗尽 | Error / Critical | Agent 报告健康运行并达到稳定窗口 | 工作负载与日志 |
| `guardian.server_restart_failed` | Guardian 对受保护 Server 重启未成功 | Critical | Server 重新就绪 | Guardian 与 Server 诊断 |
| `docker.engine_unavailable` | Engine 状态从可用转为不可用，或异常持续阈值 | Error | 连续可用探测 | Docker 概览 |
| `docker.api_timeout` | 本地引擎已有成功读取，后续授权、交互清单身份核对或后台引擎信息探测超时 | Error | 后续引擎信息读取成功或人工关闭 | Docker 概览 |
| `docker.inventory_timeout` | 已有完整资源清单基线，后续读取容器、镜像、网络或卷列表时超时 | Error | 再次完整读取清单或人工关闭 | Docker 概览 |
| `docker.version_timeout` | 引擎版本请求已有成功基线，后续读取超时 | Error | 版本请求再次成功或人工关闭 | Docker 概览 |
| `docker.ping_timeout` | 本机存活检查已有成功基线，后续等待响应头超时 | Error | 存活检查再次成功或人工关闭 | Docker 概览 |
| `docker.container_list_timeout` | 容器清单已建立基线后读取超时 | Error | 同类独立探测成功、完整交互清单或人工关闭 | Docker 概览 |
| `docker.image_list_timeout` | 镜像清单已建立基线后读取超时 | Error | 同类独立探测成功、完整交互清单或人工关闭 | Docker 概览 |
| `docker.network_list_timeout` | 网络清单已建立基线后读取超时 | Error | 同类独立探测成功、完整交互清单或人工关闭 | Docker 概览 |
| `docker.volume_list_timeout` | 卷清单已建立基线后读取超时 | Error | 同类独立探测成功、完整交互清单或人工关闭 | Docker 概览 |
| `docker.network_inspect_timeout` | 内置 none 网络详情已有成功基线，后续读取超时 | Error | 再次确认内置网络详情或人工关闭 | Docker 概览 |
| `docker.container_inspect_timeout` | 指定容器详情已有成功基线，后续读取超时 | Error | 同一目标详情读取成功或人工关闭 | Docker 概览 |
| `docker.container_stats_timeout` | 指定运行中容器的单次统计读取超时，已有成功基线 | Error | 同一目标统计读取成功或人工关闭 | Docker 概览 |
| `docker.container_logs_timeout` | 指定容器的零行日志请求超时，已有成功基线 | Error | 同一容器再次返回完整空流或人工关闭 | Docker 概览 |
| `docker.target_network_inspect_timeout` | 已有成功基线的指定本机网络详情读取超时 | Error | 同一完整网络 ID 的有效本机详情读取成功或人工关闭 | Docker 概览 |
| `docker.image_inspect_timeout` | 已有成功基线的指定镜像详情读取超时 | Error | 同一完整镜像 ID 的详情读取成功或人工关闭 | Docker 概览 |
| `docker.volume_inspect_timeout` | 指定本地卷详情已有成功基线，后续读取超时 | Error | 同名本地卷读取成功或人工关闭 | Docker 概览 |
| `docker.operation_failed` | 用户请求或部署调用的 Docker 操作失败 | Error | 关联操作成功/人工关闭 | Docker 资源或部署操作 |
| `tunnel.disconnected` | 指定的受管隧道已建立基线，连续三次采样均显示连接或认证失败 | Warning | 同一定义连续两次成功，记录 `tunnel.reconnected` | 隧道定义 |
| `event-center.source_degraded` | 某采集器、存储或投影循环不能安全工作 | Critical | 自检成功 | 中心诊断页 |

运行时不存在的 Docker、FRP 或 Guardian，由 capability/安装状态决定是否启用相应采集器；未安装不创建 `*_unavailable` 告警。计划维护造成的短暂状态只能在显式维护窗口内被抑制，不能通过检查“当前用户是否发起操作”来猜测。

## 7. 架构与职责

```text
领域操作、轮询检查、Guardian 可靠事件流
                 │  （封闭类型 + 安全引用 + 关联字段）
                 ▼
       IOperationalEventPublisher
                 ▼
  EventAlertStore ──> AlertProjector ──> 查询 API / 未确认计数
       │                    │                    │
       │                    └──> 本地 SignalR 提示（提示，不作事实源）
       ▼
 Security Audit（仅敏感用户操作、读审计、抑制与处理动作）
                 ▼
  Event & Alert Center 桌面应用 ──> Shell 验证的固定跳转 ──> 原领域应用
```

建议新增以下目录；准确类名可随实现调整，但职责边界不可混淆：

```text
Shared/RelaxKonOS.Protocol/EventAlerts/
  EventAlertApiRoutes.cs
  EventAlertContracts.cs
  EventAlertEnums.cs
  EventAlertProblemCodes.cs

RelaxKonOS.Server/EventAlerts/
  IOperationalEventPublisher.cs
  OperationalEventPublisher.cs
  EventAlertStore.cs
  AlertProjector.cs
  EventAlertQueryService.cs
  EventAlertNotificationHub.cs
  Sources/{Deployment,Certificate,Guardian,Docker,Tunnel}EventSource.cs

Client/RelaxKonOS.Client/Apps/EventAlerts/
  EventAlertCenterApp.cs
  EventAlertCenterViewModel.cs
  RemoteEventAlertClient.cs
  Views/
```

发布器在入库前执行：验证已注册类型和 payload version、强制资源/操作引用格式、长度和字段上限、通过既有 sanitizer 将外部片段转换为安全摘要，并在一个事务内追加事件及更新告警投影。不得以 `ILogger` 文本、`SecurityAuditEvent`、异常 `Message` 或 `ToString()` 作为输入协议。

对于对外部副作用已经提交的领域，发布失败不能回滚该副作用。此时领域必须继续写自身 journal 和 Security Audit，并把中心失败记录为可检测的 `event-center.source_degraded`；后台重放器从领域的持久 operation journal 进行幂等补偿。对仅作展示的事件中心，不能把不可用伪装成领域操作失败。

## 8. 信号接入与恢复策略

### 8.1 应用部署

`ApplicationDeploymentCoordinator` 在操作台账提交 `Failed` 后发布失败，提交 `Succeeded` 后发布恢复。告警按应用 ID 聚合，事件携带原操作号和完成时间。取消、中断、未完成、缺失完成时间的操作均不发布。采集器不复制应用名或诊断数组。

[部署和 Compose 采集器](../../RelaxKonOS.Server/EventAlerts/TerminalOperationAlertCollector.cs)在对应模块和告警中心启用时分别注册。启动时按完成时间从早到晚读取各自台账中仍在事件保留期内的终态。即时发布和补报共用来源、操作号、终态组成的幂等键。即时写入失败只发送一次待扫描通知，多个通知可合并。扫描中断后等待 30 秒再试。补报只调用事件发布器，不执行部署或 Compose。告警库已保存更晚的恢复事件时，迟到的旧失败只进入时间线，即使恢复时尚无告警记录也不会重新开启故障。事件库的投影基线仍然生效；无法补回在重试前已被领域台账裁剪或清空的操作，也不从诊断日志推测结果（实机验收见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)）。

### 8.2 证书

[续期采集器](../../RelaxKonOS.Server/EventAlerts/CertificateRenewalAlertCollector.cs)只在证书模块和事件中心均启用的 Core 内运行。手工和自动续期共用 `CertificateRenewalAttemptRepository`。每次尝试落库后发出唤醒信号，采集器读取已提交结果。离线执行器只写领域台账，无需事件库的密钥或写权限。下次启动从持久台账重放每张证书的失败和恢复。宿主迁移 41 在尝试表新增 `reached_retry_limit`，已存在的尝试不推断历史上限。内存存储只覆盖当前进程。

每批最多读取 128 条。行号仅用于本进程内翻页。来源键由类型和操作号组成，告警按类型与证书号聚合。失败触发 `certificate.renewal_failed`，连续失败首次达到该次执行的重试上限时记录标记并触发 `certificate.renewal_exhausted`。失败后的首次成功为已出现的类型提供恢复依据，以便重试上限变化后仍能关闭已有告警。取消和没有已提交尝试的中断不能证明恢复。事件只记录目录问题码、原操作号和证书号，不转发 CA 原文、域名、邮箱、路径或密钥。

发布中断时不前进游标，等待 30 秒重试。已提交的事件按来源键去重。超过事件保留期的历史仅参与失败计数，早于投影基线的事件不能开启旧告警。事件库写入失败不会触发新的 CA 请求。续期失败与到期告警各自聚合。删除或吊销对续期失败类告警的影响仍待接入。

[到期扫描](../../RelaxKonOS.Server/EventAlerts/CertificateExpiryAlertCollector.cs)在证书模块和事件中心均启用时运行。Core 启动、证书操作成功及每小时检查当前元数据。读取沿用证书模块工作租约，等待期间释放，失败一分钟后重试。首次进入 `Certificate__RenewalFallbackDays` 天以内（默认 30，限制为 1 至 90）产生 Warning，到达 NotAfter 时升级为 Critical。后续换证仍在提醒期内时按新到期时间更新级别。复查已存告警后只写变化，不把域名、证书内容或联系方式放入事件。

有效期超出阈值、已吊销或证书已缺失且存在不早于告警的成功删除回执时，写入 `certificate.expiry_cleared`。清单缺项本身无法证明恢复。独立续期进程不访问告警库。执行每日扫描时，先将进入提醒期和已过期的证书标识按类别写入同一次扫描记录，再开始续期。Core 启动先补读事件保留期内的观察，使用扫描号与证书号组成来源键。已处理的日期、相同级别的持续告警和较新的解决记录均不重复投影。接着按当前元数据核对，若续期已完成可在同一次启动内先补报再解除。两次扫描之间未被任何执行器观察到的变化无法补报。

### 8.3 Guardian

**观察者换代。** 同一个独立 Agent 进程内，负载探测和受保护 Server 监护共用一份事件库和一个观察者身份。Agent 先独占数据目录，再在 SQLite 写事务内接管 `EventAlertWatch`，最后才允许自启动负载、开启监护与 IPC。任务号沿用来源实例。首次领取登记执行者。后续换代通过共享交接协调器复核旧执行者、来源和代次，在同一次提交中记录前任、激活新观察者并回读。所有写入、分页读取和确认都在事务内重查执行者。旧进程即使持有游标也无法继续派发或确认。

接管时核对已确认、已投递和最新序号的顺序，并从当前故障集合倒查全部待确认转换。若事件缺行、资源身份错误或恢复状态矛盾，回滚接管并停用本次进程的事件读写，保留原库供停服核查。脚本、健康检查和 Server 监护仍运行，期间未入库的转换无法保证补回。来源库整体丢失后新库使用新实例号。启动时扫描所有待确认行，长时间积压下的性能仍待测。

已投递不等于已确认。换代不会重置投递上限或清空待确认行。确认时还会检查实际删除的行数是否等于游标前进的数量，缺行会回滚整个事务。独立 Agent 记录故障与恢复，Core 重新连接后投影告警。该交接只覆盖 Guardian 产生的事件，其他监测源按各自的运行边界处理。

Agent 将 GUID 工作负载的重启预算耗尽、健康检查失败与恢复转换为状态变化，写入数据目录的 `workload-events.db`。Core 每 5 秒通过私有 `events-read-v1` 读取至多 64 条，满页立即续读。负载仅含序号、工作负载 ID、UTC 时间和恢复标志。受保护 Server 的工作负载 ID 显式为 null，缺字段无效。Core 在同一事务中持久化来源实例及序号、时间线和告警投影，下次读取才确认已提交的序号。Agent 拒绝确认超出已投递范围的序号。重启后从尚未确认的记录重放。

Server 的 `GuardianAvailabilityMonitor` 对已启用且配置私有 IPC 的 Agent 独立读取 status，每次读完等待 5 秒。先以连续两次健康响应建立基线，随后连续三次失败打开一次告警，连续两次成功恢复。管道标识的摘要用于区分监测对象。心跳阶段和告警同事务提交。Core 与独立监测进程只在本地累计连续采样次数，达到阈值后核对共享检查点。同一进程上次已报告健康，也能解除另一进程记录的故障。重复采样和重启不会重复计数。没有成功基线的安装不会因启动时 IPC 不通而告警。事件账本读取失败单独记日志，不视为 Agent 停机。受保护 Server 的重启被拒绝，或服务管理器接受重启后健康探测再次达到失败阈值时，同一账本记录 `guardian.server_restart_failed`。只有后续回环健康探测返回成功才记恢复，禁止代理与自动重定向。

Linux 系统版安装 `relaxkonos-guardian-watch.service`，以与 Server 相同的非 root 账户运行 `guardian-watch-worker`。它使用独立网络命名空间，只允许 Unix 套接字，不监听 HTTP。启用 Guardian 和告警后，监测进程在 Core 停服时接替心跳采样。连接系统管道后先核对对端的内核凭据和 systemd 控制组，再发送 status。该进程不消费或确认 Agent 事件，也不启动 Agent。

Windows 系统版的 `RelaxKonOSTunnelWatch` 服务也负责 Guardian 心跳，不要求启用隧道模块。安装器按标准 Guardian 服务名和启用状态写入必填布尔值 `GuardianHeartbeat`，关闭事件告警时不采样。Agent 完成恢复后通过仅输出的本机管道发送单字节健康状态。监测进程用 SCM 复核服务进程号，不持有 Guardian 管理密钥。详见[进程守护](RelaxKonOS.ProcessGuardian.md)。

Linux 监测进程通过独占文件限制单实例，Windows 由 SCM 管理。每次采样前和写入前均须取得宿主锁并确认模块状态，等待 IPC 时释放锁。若 Core 已接管、模块状态文件被替换或无法复核，丢弃该次观测并重置连续次数。在线与停服采样使用同一阈值和 SQLite 检查点。切换时可能漏掉未达到连续次数的短暂故障。保留 Guardian 卸载平台时一并移除心跳监测服务，独立 Agent 可继续运行。个人版仍由在线 Core 采样。

Guardian Agent 心跳、Docker 服务、引擎信息、版本、资源清单、存活检查、网络详情和指定资源检查独立核对各自检查点的时间。时钟回拨后，早于已提交检查点的样本不推进序号，也不在内存中记为已处理。时钟追平后，同一状态的下一次有效观测仍可提交。期间没有被再次观测的短暂状态无法重建。

### 8.4 Docker

Linux 独立监测等待 Helper 的服务采样和探测后确认时释放宿主锁。排队取得采样权后复核宿主代次，提交前重新取锁并验证模块仍可执行。Core 接管或替换同修订状态文件后，旧回包不得推进检查点。探测期间仍保留每个来源的排他锁。Docker 的 Helper 调用继续走安全审计。见[新旧发布包对照](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#linux-watch-1061)。

Linux 的服务采样在取得采样权后给 Helper 调用两秒预算。独立进程仍保留排队在内的外层时限。只接受当前协议、退出码为零、仅含有效服务样本的成功结果。服务采样拒绝进度帧及标记可取消的终帧。超时或矛盾证据按未知处理，不累计停服或恢复次数，也不能确认另一次 API 探测。见[套接字与交接验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-sample-1124)。

Core 与独立监测共用 15 类 API 探测。拿到每个来源的排他文件锁后、首次读引擎之前，重新检查服务进程身份。独立进程同时核对宿主执行权和启动代次。清单读取的五次后续请求分别复核。等待引擎回包期间只保留来源锁，Core 可以接管。旧代次回包不能确认或恢复告警。见[首次读取与交接验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-standby-1033)。

主动 API 探测以及交互式引擎信息、清单读取在等待写锁后再次核对原生进程。Windows 复查运行中的独立服务、PID 和进程创建时间。Linux 记录 dockerd 的进程启动时钟并拒绝已退出或身份不明的进程，后台采样还要复查服务身份。写事务内只核对本机进程，不再发起 Engine 或 Helper 请求。初始健康基线、告警及解除都受此检查保护。失效样本回滚且不推进本地请求序号，不发布通知。见[写锁与进程退出验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-observation-generation)。

Windows 系统版可单独启用 `DockerServiceProbeEnabled`。只读取 SCM 的 `docker` 独立进程服务，连续两次确认会话 0 的同一 dockerd.exe 进程及创建时间后建立基线。已建立基线后，连续 `DockerStoppedSamples` 次明确停止且 PID 为零才报告停服。服务未安装、拒绝访问、共享进程、过渡状态和进程证据不符都会中断计数。恢复要求再次连续两次确认运行。每个转换在 SQLite 提交前重新核对现场，独立监测与 Core 共享同一安装实例检查点。只报告已观察到的转换，无法补推两次采样之间的停服。服务恢复不会关闭独立的 API 超时事件。

Windows 系统版将服务状态和主动 API 探测交给现有的 RelaxKonOSTunnelWatch 服务。Core 在线时由 Docker 管理模块执行，独立服务须确认宿主锁、模块启用状态及本次启动代次。Windows 不生成 Linux 的 systemd 停机或暂停样本。主动请求只使用本机 docker_engine 管道，在发送第一个 GET 前验证 SCM 的 docker 服务处于运行状态、独立进程为会话 0 的 dockerd.exe，且管道对端 PID 和创建时间相符。读取完成和提交前重新确认服务进程，清单翻页前重新检查宿主所有权。Docker Desktop 代理、无权访问和进程变化均不能证明超时或恢复。不会自动修改 Docker 管道权限。

五个 API 开关和六个目标与 Linux 共用。Windows 安装器从受保护的主机配置复制显式选项，详见[部署说明](../../deployment/README.md#docker-watch-windows)。隔离测试覆盖进程和宿主代次校验，SCM 下的实际直连与故障演练仍待验收。

Linux 系统版在 Docker 管理模块、Docker 能力和事件中心同时启用时注册 [DockerAvailabilityMonitor](../../RelaxKonOS.Server/EventAlerts/DockerAvailabilityMonitor.cs)。Core 使用安装实例的 Observability.InstanceId 和 Helper 的 DockerEngineAvailability 只读查询。服务状态采样仅检查本地 /usr/bin/dockerd，不打开 Docker 套接字，也不执行 CLI 或容器操作。[Helper](../../RelaxKonOS.PrivilegedHelper/DockerExecutionProbe.cs) 联合单元 FreezerState 和 Linux 进程状态区分运行、暂停及停机，不能证明可调度进程的 Engine API 一定响应。

Linux 系统版同时安装 [独立监测进程](../../RelaxKonOS.Server/Startup/DockerWatchHost.cs)。Core 运行时持有宿主锁，独立进程等待。Core 退出后，独立进程每次采样前取得同一把锁，复核模块管理状态与配置，通过 Helper 被动查询服务，并在释放锁前提交事件和检查点。采样与提交共用两秒取消期限，轮询等待和退避期间释放锁。Helper 返回后再次检查取消状态，过期的成功答复不能计入连续样本。被动观察结束后若期限已过，独立进程不会据此发起新的引擎请求。Core 启动遇到锁竞争最多重试三秒。宿主交接、模块停用或无法确认所有权会中断连续计数，已提交的告警保留。停服期间客户端不能查询事件，Core 恢复后可读取停服期间已提交的中断和恢复。

Linux 系统版的 Docker、Guardian 和受管 FRPC 独立监测在取得宿主锁后核对模块状态文件。Core 每次启动都会原子替换该文件。监测进程在两次核对之间[保留旧文件的只读句柄](../../RelaxKonOS.Server/Startup/OfflineGeneration.cs)，防止连续启动时文件系统复用编号。即使模块配置内容相同，换代前的在途响应和连续采样计数也不会带入新一轮判断。该句柄不阻止 Core 替换文件。

Linux 默认只采集服务状态。五个主动检查开关分别控制引擎信息、版本、资源清单、存活检查和网络详情。容器详情、单次统计、零行日志请求、镜像详情、指定网络详情和卷详情各自按显式目标启用。Core 在线和独立进程接手时均生效。Helper 也停服时，无法实时确认服务状态。两次采样间的短暂故障可能无法观测。更改共用的服务环境文件后应重启 Core 和独立进程。

EventAlerts.DockerSampleSeconds 默认 15 秒，可设 5 至 60 秒。连续两次确认运行后才建立持久基线。连续取得相同停机或暂停样本的次数达到 EventAlerts.DockerStoppedSamples（默认 3，可设 2 至 10）时生成一条告警，连续两次运行后恢复。持续停止或状态未知时轮询间隔倍增，最长 300 秒。systemd 已加载且没有待处理任务时，主进程为零、服务状态与子状态均为 failed 的单元也计入停机。运行时缺失、Helper 忙碌、状态转换中及无法确认的单元均作为未知，中断连续计数。完整冻结或服务主线程及枚举到的全部线程均处于内核停止态 T 时，Helper 返回 `Suspended`。仅主线程为 T、线程状态混合、扫描超过 4096 个线程、调试暂停、冻结过渡或不能确认时均返回未知。暂停与停机沿用同一不可用事件，解除暂停后在原激活周期内也须连续两次确认运行。告警与恢复分别在写入事件的事务中更新 Docker 专属检查点。重新启动 Core 后按当前事实重新采样，已记录的状态不会重复发布。

[API 超时观察](../../RelaxKonOS.Server/EventAlerts/DockerApiHealth.cs)与服务采样使用相同的模块和能力开关。引擎信息观察使用 Docker 原生请求授权和交互清单前后核对身份时已有的 `GET /v1.47/info`，不发起额外连接。交互清单两次身份核对按一批处理，任一超时均归入引擎信息。该批只有在两次身份一致且四类列表完整时才可建立成功基线或恢复。后台清单探测仍只更新清单检查点。已建立本机 Unix 套接字或直连命名管道且能识别本地 dockerd 时，首次读到非空引擎 ID 后建立基线。后续一次 HTTP 读取超过 15 秒期限就记录超时。连接失败、无法确认进程、调用端取消、HTTP 错误和无效响应均不证明 API 超时或恢复。并发读取中，先返回的成功结果不会掩盖随后确认的超时。恢复要求在确认超时后发起的读取成功。

引擎信息、资源清单、版本、存活检查、内置网络详情和六个指定资源检查分别使用各自的检查点。各类 Engine 请求仍可并行。Helper 忙时会拒绝并发的 Docker 生命周期查询，因此同一监测进程内的周期采样和各项请求结束后的服务确认排队执行。取消的等待不再发送，无法确认服务身份时不写入检查点。同一观察者确认超时时，已发起的其他同类请求不再参与后续恢复或重新告警。先确认成功时只合并同时在途的成功结果。每批确认结果都读取 SQLite 中该实例和来源的检查点，即使与本进程上一次结果相同，也能识别另一个观察者已写入的状态变化。相同状态只读，可能改变状态时在写入事件和告警的事务内再次核对。

API 单独使用 `docker-api` 检查点，与事件、告警在同一事务写入。连续超时和 Core 重启不增加重复事件。服务继续运行、其他接口返回成功或客户端断开均不会自动关闭此告警。只有重新读取引擎信息成功才写入 `docker.api_recovered`。Core 无本机套接字权限时不提升权限，也不记录请求体、响应或引擎 ID。

管理员可在 Linux 系统版为需要执行探测的服务设置 `EventAlerts__DockerApiProbeEnabled=true`，默认关闭。开启后无需登录，仍需对应服务账户已有本机套接字读取权限。连续两次确认同一运行状态后，按 `DockerSampleSeconds` 周期尝试一次本机 `GET /v1.47/info`。前次请求未结束时不重复发起同类检查。后台与用户读取共用引擎信息检查点。单独开启这个选项不会读取清单。

Linux 系统版 [监测设置维护](../../deployment/README.md#linux-watch-policy)同时覆盖 Docker 和受管 FRPC。配置、升级、修复和回滚保留当前安装的显式开关及监测目标。卸载后重装不从平台身份备份恢复这些授权。

清单监控另由 `EventAlerts__DockerInventoryProbeEnabled=true` 启用，同样默认关闭。需启用 Docker 模块与事件中心，使用支持 Docker 的 Linux 系统版，并由执行进程以现有身份读取本机套接字。十五种后台检查都不使用 CLI 上下文或远端地址。服务状态采样、引擎信息、版本、清单、存活检查、网络详情和指定资源检查分别运行，每类主动检查最多一个请求序列在途。

每轮清单检查在同一连接上先读引擎标识，依次读取容器、镜像、网络和卷列表，再复核引擎标识。每次 HTTP 读取的响应头和正文共用 15 秒期限。四种 GET 检查仅对 HTTP 200 缓冲正文，上限 16 MiB。收到其他状态码即判定本次结果不确定，即使错误正文停滞也不产生超时告警，不解除已有告警。HTTP 200 正文未在期限内收齐仍属于读取超时。独立进程在首次读取引擎标识后、每个后续请求前重新检查宿主、模块、监测开关、服务进程和来源锁文件身份。交接时放弃剩余读取，不用部分响应判定故障或恢复。两次身份读取不改变引擎信息告警。四类资源核对必需字段和重复项。后台不读取容器详情。运行中容器端口列表为 null 且未禁用网络时，须有与网络模式同名的网络记录、完整网络编号和端点编号才可确认列表响应健康，端口本身仍然未知。该判定也适用于独立容器列表检查，不提供交互式变更证据。见[监测与锁交接复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-probe-1116)。只有完整读取且前后身份相同才确认健康。确认列表超时时，与授权用户的清单观察共用 `docker-inventory` 检查点。后台检查不创建用户会话、资源引用或操作授权，资源内容不写入事件。

版本检查用 `EventAlerts__DockerVersionProbeEnabled=true` 单独启用，默认关闭。仅向本机请求 `GET /v1.47/version`，检查非空版本字段及两段式 API 版本号。首次成功后，后续超时写入独立的 `docker-version` 检查点，产生 `docker.version_timeout` 告警。只有同一接口再次返回有效版本响应才自动解除并记录 `docker.version_recovered`。响应无效、请求被拒或服务身份改变均不提交结果。事件不保存版本、构建或系统信息。

存活检查用 `EventAlerts__DockerPingProbeEnabled=true` 单独启用，默认关闭。只向本机发送 `HEAD /_ping`，不跟随重定向，不读取响应正文。首次收到 HTTP/1.1 200 后建立 `docker-ping` 基线。已连接并核实进程时，15 秒内未收到完整响应头会产生 `docker.ping_timeout`。再次收到成功响应写入 `docker.ping_recovered`。权限不足、请求取消、服务实例变化及其他检查成功均不解除告警。

[指定资源检查](RelaxKonOS.DockerManager.md#docker-target-probes)按安装实例、请求类型和目标路径计算 SHA-256，前 16 字节作为 `targetId`。切换目标后新建基线，切换前的未关闭告警可待原目标再次成功或人工解除。容器、镜像和网络按各自的完整 ID 区分。指定网络详情恢复写入 `docker.target_network_inspect_recovered`，网络列表、内置 `none` 检查或同名重建的网络均不能解除该告警。镜像详情读取成功写入 `docker.image_inspect_recovered`，清单返回同一镜像不解除该告警。卷只验证本机 local 驱动及名称，同名重建后仍属于同一检查项。事件和告警不含原始目标、环境变量、挂载参数和统计值。

可独立启用容器、镜像、网络和卷清单监测。EventAlerts 下的 DockerContainerListProbeEnabled、DockerImageListProbeEnabled、DockerNetworkListProbeEnabled、DockerVolumeListProbeEnabled 均默认为 false。每项各有一个在途请求、一把进程间锁和一份检查点。某类请求超时不阻塞其他清单，其他清单或完整清单成功也不能解除它的告警。只有同类成功基线后的超时才能触发告警。拒绝访问、格式错误、卷警告、取消、宿主换代都不证明超时或恢复。事件不包含资源清单内容。

网络详情检查用 `EventAlerts__DockerNetworkInspectProbeEnabled=true` 单独启用，默认关闭。仅发送一次本机 `GET /v1.47/networks/none`。成功响应须具有名称 none、驱动 null（字符串）、作用域 local 和 64 位小写十六进制 ID。该读取独立于引擎信息和清单，不列出网络或容器。确认首次成功后，后续读取超时写入 `docker-network-inspect` 检查点和告警。重复超时去重，下一次有效成功写入 `docker.network_inspect_recovered`。读取被拒绝、缺少内置网络、返回其他网络或清单读取成功均不解除告警。网络 ID 和端点数据不写入事件。此探测只覆盖内置网络详情路径，不能证明特定用户网络或插件正常。

容器日志接口由 `EventAlerts__DockerContainerLogsId` 指定完整本机容器 ID，默认关闭。只检查[零行、非跟随请求](RelaxKonOS.DockerManager.md#docker-target-probes)。响应头和空流结束共用 15 秒期限。已有成功基线后，请求超时产生 `docker.container_logs_timeout`，后续同一目标的完整空流写入 `docker.container_logs_recovered`。目标已消失、权限不足、响应类型不符、出现正文或其他目标成功均不解除告警。该检查不验证历史日志是否完整或可检索。

大型主机应评估读取完整清单的频率和内存开销。Linux 系统版的十五种检查依赖运行中的 Helper。Windows 系统版通过 SCM 和本机管道核对服务身份。独立进程等待 Engine 响应时不占用宿主锁。每类检查各用一个进程间文件锁，Core 启动时可以接管其他工作，已在途的同类后台读取结束前跳过该轮。独立进程拿到结果后必须重新取得宿主锁，核对模块仍可运行、模块状态文件未被 Core 重写、Helper 观察到相同的 Docker 运行实例，才可写入。重新取得执行权后清空进程内采样缓存，从持久检查点继续。

连接前核对标准 PID 文件、服务控制组及 root dockerd，发送前核对套接字对端。返回或超时后再次核对进程与 Helper 报告的启动及状态变更时间。停机、暂停、无法确认和无权限时均不据此判断 API 故障或恢复。若外部工具恰在最后检查与连接之间停止服务并保留激活套接字，仍可能触发 systemd 激活。需要避免这个竞态时请保持默认设置。

资源列表另用 `docker-inventory` 检查点。支持 Docker 和事件中心的宿主在已授权的[单连接原生读取](../../RelaxKonOS.Server/Docker/LocalDockerInventoryReader.cs)中确认本机进程。前后引擎身份一致、四类列表均完整时建立基线。之后任一列表的 HTTP 读取超时即记录一次故障，即使清单路由返回 HTTP 200 且标明观察不完整。服务采样、引擎信息成功、读取被取消、HTTP 拒绝和其他不完整清单均不触发自动恢复。仅后续完整读取资源列表时写入 `docker.inventory_recovered`。汇总告警不记录具体资源。此路径适用于清单、选源和 Compose 评审中调用的原生清单观察，不覆盖其他独立命令。

[分项告警与交互清单交接](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-list-handoff-1146) 使用现有的容器、镜像、网络、卷四个检查点。交互式清单与目录查询在每个列表请求发出前登记序号。某一列表超时时，只有该列表和汇总清单可报告故障。容器详情补读失败不计作容器列表超时。授权仍有效、前后引擎一致且四类结果完整时，才允许该批读取为引擎信息、汇总清单和四个列表建立基线或解除告警。每个来源仍独立核对进程和并发请求顺序。主动探测开关只决定是否发起额外请求。后台汇总检查只更新汇总状态，单项检查只更新自身状态。Docker Desktop 代理不能解除本机原生服务的告警。

[服务采样顺序与交接](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-service-order-1150) 在 Linux 使用事件库中的 `docker_service_watermarks` 保存每个安装实例最近接受的服务时间戳和非活动标记。Core 和独立监测器在同一写事务内比较四个 systemd 单调时间中的最大值、记录激活基线并更新告警。启动和单元摘要一致时，时间倒退或同一时间的活动与非活动状态冲突会回滚，下一轮重新采样。同次启动内的进程暂停与恢复可共享时间戳，此时仍依赖连续采样和宿主互斥。切换启动或单元摘要后不跨范围比较时间。此检查无法区分同一时间戳内的多次暂停，Windows SCM 仍按独立的现场核验规则处理。

Core 和 Helper 同时停服时，systemd 仍可保留服务最近一次进入和离开非活动状态的单调时间。连续两次读取同一运行实例后，Core 将当前激活时间与 SQLite 中的上次运行基线比较。仅在安装实例、系统启动标识及单元路径、启用状态、附加配置路径的摘要一致，且上次激活、退出、停机、启动、当前激活的次序成立时补报。停机时长至少为 DockerSampleSeconds 乘 DockerStoppedSamples，默认 45 秒。已记过停机时只补恢复。故障、恢复、告警投影和激活检查点在同一事务内提交，订阅端只收到最终状态，事件时间为重新观察确认的时间。仅能补报最近一段有完整时间记录的持续停机；系统重启、单元被回收、初次观察或时间证据缺失时重新建立运行基线，摘要不验证单元文件内容，更早的多次故障和低于阈值的离线间隔不会按次数重建；暂停不改变单元激活时间，若整个暂停区间均无平台采样则无法补报（实机验收见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)）。

Compose 台账的 `Failed` 与 `PartialFailed` 都计为失败，`Succeeded` 表示恢复。事件按项目名派生的稳定 ID 聚合，沿用[部署补报规则](#81-应用部署)。不支持 Docker 的宿主不读取 Compose 台账。Windows Docker Desktop、远端 Engine、其他 Docker 操作失败的完整接入仍待完成。CLI 输出、镜像名、容器名、挂载路径、命令行和 registry 凭据不得进入中心。

### 8.5 隧道

Linux 和 Windows 系统版的 Core 在隧道模块、事件中心及 Helper 能力可用时，可监测单个受管 frpc 定义。管理员在服务环境中同时指定 `EventAlerts__TunnelDefinitionId` 和 `EventAlerts__TunnelServiceId` 后重启 Core。两项均为非空 GUID，默认不设置。服务 ID 是直接应用时的档案 ID，或独立服务的实例 ID。服务和档案不同时，只有唯一绑定及其有效的读取授权仍存在时才采样，读取草稿和计算应用指纹后，监测器在请求 Helper 前和收到响应后分别核对绑定。每次查询返回时再次检查有效期。独立进程在配置查询之后、请求 Helper 之前重新检查宿主锁、模块执行权和 Core 代次。查询期间即使 Core 只短暂启动又退出，也会丢弃旧结果并中断连续计数。发起请求前再次核对绑定期限。若授权在 SQLite 查询期间到期，则不发起请求或丢弃在途响应。撤销、过期或绑定授权到期时间变更都会中断连续计数。监测请求进行中若授权续期，旧响应不会计入新一轮采样。不会从列表自动选择目标。

`EventAlerts__TunnelSampleSeconds` 为每轮结束到下轮开始的间隔，默认 15 秒，范围为 5 至 60 秒。每轮只读取一次 Helper 状态，读取前后核对定义已启用、所属账号、同一档案下的定义集合、修订和受保护令牌的摘要与实际应用身份。不会为采样解密令牌。连续样本必须来自同一启动时间和配置。连续两次采样显示登录成功才建立基线或解除，连续三次采样显示连接或认证失败才记录断开。同一条明确的登录结果可以供多轮采样使用。事件库按定义 ID 保存可用性检查点，重启 Core 后重新计数，持续故障不会重复上报。未连接过的新定义不会因首次失败产生断开事件。

等待事件库写锁和生成告警都可能跨过授权期限。首次建立基线或变更状态时，监测器在提交前再读本机定义及关联授权，核对应用身份、授权期限和读取权。复核不通过则回滚本次检查点、事件与告警，跳过推送并重新累计样本。持有事件库写事务期间不会调用 Helper。业务库与事件库各自提交，最后一次复核以后的变更由后续采样处理。

关停、启动中、Helper 不可用、登录结果未知、身份不符或无登录证据时中断计数，保留已有告警。事件中包含定义 ID，不写入服务器地址、令牌、TOML 或日志正文。此项只反映登录结果，不覆盖外部进程、无失败日志的断网或代理端口失效。

[Linux 隔离实测](../../Tests/Server/frp-systemd-live.py)的 `watch-alerts` 场景使用私有 systemd-nspawn 和回环流量。Core 退出且独立监测建立成功基线后，仅在隔离库把该绑定授权的到期秒改到当前时间。停止 FRPS 后先从服务日志确认连接失败，等待四个采样周期，检查断线事件未产生。恢复测试授权后，非平板场景额外持有事件库写事务，按进程号和文件身份观察宿主锁。先核对监测进程在事件库仍被占用时能释放宿主锁，再在写锁等待期间把授权改为已到期并释放写锁，核对检查点未前进。按服务、授权代次与原到期值恢复测试数据后，在仍然断线时核对告警、监测重启去重和 Core 接手。此项通过直接设置测试数据模拟授权到期，不验证用户端续期流程。

在 `watch-alerts` 后追加操作员私有交接目录，可用 [双端驱动](../../Tests/Server/drive_nginx_handoff.py) 的 `frpc_alert=True` 场景复核故障。Core 仅监听隔离环境的回环 HTTPS，客户端核对本轮证书指纹。Windows 桌面先读取未确认告警。服务端查到同一告警只有一条平板确认记录且 FRPS 仍停机，才启动 FRPS。恢复后用桌面原会话和事件库复核告警 ID、发生次数、确认和解除结果。此场景不涉及 Windows 上的 FRP 服务。

Windows 系统版 Helper 可通过 `TunnelWatch` 配置中的 `ServiceId` 和独立 `SharedSecret` 打开 [FRPC 状态专用管道](../../RelaxKonOS.PrivilegedHelper/WindowsTunnelWatchProbe.cs)。未配置时不开启。该管道使用 `RelaxKonOSTunnelWatch` 的服务 SID，拒绝与 Core 或入站到期服务共用身份或密钥。仅允许指定实例的状态请求，返回运行状态、登录状态、启动时间和应用身份，不返回日志。个人版不开放该通道。[Windows 独立监测进程](../../RelaxKonOS.Server/Startup/WindowsTunnelWatchService.cs)要求 SCM 启动、LocalService 账号和对应服务 SID，只加载受保护的 `appsettings.tunnel-watch.json`。等待状态响应时释放宿主锁。Windows 上打开的文件可能阻止原子替换，因此 Core 每次启动在已核对的排他锁内写入新的 16 字节进程标识，独立进程取得同一把锁后核对标识及模块状态文件身份。标识缺失、文件替换或 Core 已接手时丢弃在途结果。[安装与配置](../../deployment/README.md)由 Windows 系统版安装器完成。卸载预览单列该服务，核对命令和账号后才能移除。保留重装只恢复监测选择和采样参数，Helper 密钥重新生成。实际异常登录、重连和流量仍须在允许安装 FRP 的 Windows 环境核对。

Linux 系统版安装 `relaxkonos-tunnel-watch.service`。更改共用服务环境文件后应重启 Core 和该服务。独立进程 `tunnel-watch-worker` 使用非 root 服务账户、私有网络和本机 Unix 套接字，按只读方式打开宿主数据库，向事件库提交结果。未设置定义和服务 ID 时不采样。Core 停机且隧道模块允许执行时，独立进程才读取指定服务状态。等待 Helper 时释放宿主锁，提交前重新检查锁、模块执行权和模块状态文件身份，交接时重新累计连续样本。Helper 停止、宿主状态不明或检查证据不足时不会推断故障或恢复。卸载预览单列监测服务，卸载脚本先核实注册和实际进程，再于 Core 之前停止该服务。移除监测服务本身不会停止 FRP 实例。

## 9. API、权限与实时更新

所有公开路由在 `Shared/RelaxKonOS.Protocol/EventAlerts/EventAlertApiRoutes.cs` 中定义，基址固定为 `/api/v1.0/event-alerts`。首个正式发布前如接口改变，直接更新所有调用方、测试和文档；不保留旧路由、字段别名或双格式解析。

`GET /alerts` 和 `GET /events` 的每页都必须返回 `summary`、`items` 和可空的 `nextCursor`。服务端在同一个 SQLite 读事务中读取全局告警计数、最高未确认级别、最近发生时间和当前页。筛选或游标不改变计数范围，空页也有汇总。不同页之间允许出现新状态。桌面 SDK 一次请求返回计数和首屏数据，若权限撤销或连接被替换，整份结果失效。独立摘要路由已下线，服务端和客户端需配套更新。

事件与告警的查询枚举使用与 JSON 响应相同的 camelCase 名称。例如 `/alerts?status=open&severity=error`、`/events?source=docker&type=docker.network_inspect_timeout`。多词来源写作 `eventCenter`。不筛选时省略相应参数。空值、数字、错误大小写和重复枚举参数返回 HTTP 400 及 `event-alerts.invalid_request`。

| 路由 | 语义 | 所需权限 |
| --- | --- | --- |
| `GET /events` | 按 `type`、`severity`、`source` 筛选事件并按游标分页 | `EventsRead` |
| `GET /alerts` | 按 `status` 和 `severity` 筛选当前与历史告警并按游标分页 | `EventsRead` |
| `GET /alerts/{id}` | 告警、限长事件摘要、固定跳转和处理记录 | `EventsRead`，另验来源权限及资源归属 |
| `POST /alerts/{id}/acknowledgement?expectedVersion={version}` | 确认告警，可附加至多 512 字符的净化处理说明 | `EventsManage` |
| `POST /alerts/{id}/resolve?expectedVersion={version}` | 仅对允许人工关闭的类型，需结构化原因 | `EventsManage` |
| `POST /alerts/{id}/suppression?expectedVersion={version}` | 有效期和理由的临时抑制 | `EventsManage`，Critical 另查 `EventsCriticalSuppress` |
| `DELETE /alerts/{id}/suppression?expectedVersion={version}` | 解除抑制 | `EventsManage` |

列表、详情和写入回执中的 `version` 均为同一告警的正整数版本。四种写入都以所见版本为条件。缺少版本或非正数返回 400，当前版本不匹配返回 409 和 `event-alerts.version_conflict`。重新读取详情并由用户重新决策。旧请求不能自动换成新版本重放。人工解决和严重告警抑制先核对详情版本，写入时再核对事务内版本，防止评审期间目标变化。提交前的安全审计标记为 Started，实际处理记录随告警及抑制状态一并提交。审计后进入写事务和提交前均复核管理权，查询与写入返回前复核工作区权限。撤权后的 403 不证明早先提交的动作被撤销。

事件 ID 使用 Server 生成 UUID，排序使用不可变 `(occurredAt, eventId)` 游标，不接受客户端 offset。最大 page size、过滤长度、时间范围、处理说明和导出量均受限。请求不得接受 `DedupeKey`、资源引用、severity、审计字段或跳转 URI 的任意覆盖。

**来源权限**。桌面官方包使用 `ServerEventAlertsRead`。HTTP 入口依据服务端目录校验来源、资源 ID 和跳转类型。部署、Docker、证书及隧道须有对应宿主能力和来源读取权限。Guardian 核对工作区读取权，中心自身使用 `EventsRead`。隧道定义和所属档案必须同时属于当前主体。证书 API 和告警投影共用 `CertificatesRead`。列表保留告警 ID、版本、问题码、时间、状态和计数等基础信息。受限行跳转类型为 `none`，不返回关联资源、真实关联 ID、证据、处理者或原因。详情和动作拒绝无来源权限的请求。提交前与响应前重新检查。全局计数和 Hub 失效通知仍对工作区告警读者可见，不能据此操作源资源。

**严重告警抑制**。系统版先向 `POST /api/v1.0/privileged/elevation` 提交 `criticalAlertSuppress` 能力和精确目标。目标为 `event-alerts:suppress:` 加 64 位大写 SHA-256 十六进制摘要。摘要输入按顺序为小写 D 格式告警 UUID、十进制版本、到期 Unix 秒、请求原始原因，以单个 LF 分隔，UTF-8 无 BOM，无额外结尾换行。仅严重抑制要求到期时间为整秒。管理员身份或记住的验证只可用于领取授权，不能直接替代目标评审。授权按令牌和目标绑定。抑制请求在审计前、写事务内和提交前复核。普通确认、非严重抑制及解除不要求这项专用授权。个人版不提供主机提权，因而不能抑制严重告警。[权限及安装验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#alert-source-1021)。

实时更新使用独立 SignalR hub，只发送 `alertId`、版本、状态、严重性和计数变化；客户端重新请求带汇总的分页或详情核实。连接订阅和每次发送前均按 `EventsRead` 核对当前登录与工作区读取权。相同连接重复订阅只保留一份，断开、取消、撤权或传输失败会移除对应订阅。接管后仍有读取权限的原控制端可继续接收通知。通知不提供离线补发，断线重连后应重新订阅并读取当前投影。见[条件写入与订阅验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#alert-write-1018)。

## 10. 存储、保留与审计

Docker、Guardian 和隧道独立监测进程通过 [AddStandbyEventStore](../../RelaxKonOS.Server/Startup/ObservabilityServiceRegistration.cs) 打开事件库。独立进程持有宿主执行权时，SQLite 开启写事务可能同步等待其他写入，取消令牌无法中断这一步。独立连接将每条命令的默认锁等待超时设为 1 秒，让两秒采样窗口留出释放执行权的时间。写锁冲突时不提交本次状态变化，下一轮重新观察。该设置不改变 Core 的连接参数，也不保证慢存储上的整个事务在一秒内结束。

当前实现使用 WAL：写入/投影继续串行事务，每次列表请求使用独立读连接，在同一 deferred 事务中读取本页和全局汇总（[跨端及安装验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#alert-snapshot-1017)），详情在 deferred 事务中读取告警、事件和动作的同一快照，保留作业整体提交。schema 初始化有独立门控。游标 ID 绑定为 Guid 参数以匹配 SQLite 的实际存储表示，事件和告警分页均有全页无重复回归。运行中的数据库可能包含 `-wal`/`-shm` sidecar，备份应使用 SQLite 一致性备份或停服/检查点流程，不只复制主文件。负载与回归证据见 [优化台账](../architecture/RelaxKonOS.CodebaseOptimization.Design.md)。

中心使用 Server 本地 SQLite 中独立的 `operational_events`、`operational_alerts`、`alert_actions`、`alert_suppressions` 和 `event_source_checkpoints` 表。迁移由既有 Server storage 机制管理，所有时间 UTC；事件/告警行不得保存 JSON 自由文本、原始异常或领域密钥。

建议默认策略：事件 90 天、已解决告警及其处理动作 365 天、打开/确认/抑制状态永不因普通保留作业删除。到期清理由受控 hosted service 分批执行，并为每批次写 Security Audit；引用仍被安全审计引用时，不删除审计本身。实际保留值做成受验证的 `EventAlerts` 配置，生产环境不得低于上述下限，除非有合规方案和后续独立设计。

中心的应用记录不是 Security Audit 的替代品。以下行为通过 `ISecurityAuditWriter` 写 append-only 审计，并将 `alertId`/安全资源引用作为目标：读取受限详情、确认、人工解决、创建/删除抑制、处理跳转请求、任一从中心触发的领域操作及保留清理。审计写入失败时，确认、人工关闭和抑制**失败关闭**；只读列表可降级但必须显示审计/服务不可用状态。

## 11. 桌面体验与跳转

独立桌面应用 ID 为 `relaxkonos.event-alerts`，单窗口、最小权限声明为读权限；只有用户请求处理动作时再走现有应用权限流程。应用包含：

- 顶部概览：打开、已确认、Critical 计数与最后刷新时间；不是“系统健康百分比”。
- 告警列表：严重性、来源、稳定摘要、持续时间、次数、状态和确认人安全显示名（无权限时不显示）。默认把 Open Critical/Error 放在前面；筛选与排序全部由 Server 支持。
- 详情抽屉：事件时间线、问题码、本地化说明、限长安全证据、关联 operation/correlation ID、处理记录和固定的“打开处理位置”按钮。
- 处理操作：确认、受权限保护的手动关闭和临时抑制；执行前显示影响、期限和审计提示，失败不乐观更新。
- 壳级入口：状态栏/通知区域显示**未确认**的最高级别计数。首次打开或严重性升级可显示一个本地 toast；同一告警在冷却时间内不重复弹出，且 `Acknowledged` 不因普通重复事件再 toast。

跳转使用 `RemediationTargetKind` 枚举和严格 DTO（如 `ApplicationDeployment`、`ApplicationDeploymentOperation`、`Certificate`、`GuardianWorkload`、`DockerOverview`、`TunnelDefinition`、`EventAlertDetail`），由客户端映射到本地 `relaxkonos://` URI 并调用 Shell 的 `IAppActivationService`。

目标 ID 必须是 GUID 或经验证的本地 ID；客户端不解析来自 Server 的 URI、路径、命令或 display text。相关领域应用实现最小 `IAppActivationHandler`：导航到详情/日志/操作，而不绕过原有登录、能力检查、凭据确认或危险操作对话框。

若目标应用不存在、Server capability 关闭或用户没有权限，中心显示原因和可复制 correlation/operation ID；不降级为启动终端或展示原始日志。

## 12. 安全与隐私要求

- 沿用 `IObservabilitySanitizer` 的默认拒绝和 HMAC 引用策略。事件正文只允许每类型白名单字段，单值与总负载有硬上限；未知字段拒绝而非透传。
- 事件类型、问题码、severity、source、跳转种类、资源种类、状态转换全部是封闭枚举/目录；领域调用点不得新造字符串。
- 不以客户端传入 actor/resource/correlation 作为可信记录。actor 从已认证服务端主体取得，correlation 仅以既有规则验证/生成。
- 资源详情、事件证据、关联操作和跳转均重新做领域授权；不能通过猜测 UUID 获得其他用户的资源信息。
- 处理说明视为不可信文本：长度限制、纯文本/安全 Markdown 子集、净化敏感模式，UI HTML 编码；不得写入诊断日志或作为命令参数。
- 抑制必须有最短/最长有效期、理由、创建者和不可删除审计；Critical 的长期抑制需独立权限并醒目显示。
- 源事件可重放且签名/访问由本机 IPC 保护；Guardian 私有协议继续使用 shared secret 与本地 ACL，绝不经 HTTP 暴露。

### 简短威胁模型

| 威胁 | 控制 |
| --- | --- |
| 恶意工作负载或外部程序把秘密写进告警 | 不采集自由文本；仅接受白名单字段、稳定问题码和 sanitizer 输出。 |
| 低权限用户借中心读高权限资源 | `EventsRead` 外加领域资源二次授权；受限事件最小化显示。 |
| 伪造跳转导致任意 URI/路径/命令执行 | Server 只发送枚举 target；客户端本地构造并由 Shell 验证 URI。 |
| 攻击者制造海量失败耗尽库或通知轰炸 | 去重、限流、每源配额、事件保留上限、通知冷却和聚合。 |
| 管理员静默隐藏严重事故 | 强制期限、Critical 限制、醒目 Suppressed 状态和不可变安全审计。 |
| Server/Guardian 重启造成漏报或重复 | 源 checkpoint、幂等来源键、持久事件先写后投影、启动重放与心跳状态机。 |
| 中心数据库不可用掩盖领域事故 | 领域 journal/audit 独立保存；自检开 `source_degraded`，补偿重放，不把副作用当作已回滚。 |

## 14. 测试策略

### 单元与契约测试

- 每个注册事件类型验证 schema、默认 severity、资源类型、payload 白名单、dedupe 与允许状态转换。
- 事件追加/投影在重复投递、并发、时钟相同、恢复先到、存储重启和保留清理下确定性工作。
- 所有 API 验证分页、过滤、上限、授权、Capability 关闭、未知 JSON 字段和版本不兼容；Protocol route/DTO 有编译时调用覆盖。
- sanitizer 测试覆盖 password/JWT/token/私钥/URL query/路径/域名/命令行/异常文本，确保它们不会进入中心库、hub、客户端模型或审计。
- 审计测试覆盖确认、关闭、抑制、受限详情读取和 audit sink 失败关闭。

### 集成与故障演练

- 创建失败的应用部署、恢复失败、后续成功与 Server 重启重放。
- 模拟 ACME 续期连续失败、重试耗尽、即将过期、手动成功续期与证书删除。
- Docker 启停/不可用、操作失败、轮询抖动和恢复；未安装 Docker 不产生 false positive。
- FRP 短暂重连、超过宽限期的断开、RuntimeUnavailable、恢复和用户计划停用。
- Guardian 工作负载启动失败、异常退出、健康检查失败、重启预算耗尽、Agent 管道失联、Agent 崩溃/恢复、受保护 Server 重启失败。
- 多用户、无领域读取权、过期会话、没有 EventAlerts 权限和 SignalR 订阅重连。

### UI 与可用性验证

- 三语下的严重性、状态、问题码说明、空状态、受限状态、离线和降级状态可理解且不溢出。
- 键盘可达、屏幕阅读器标签、列表虚拟化及高对比度主题；1000+ 历史事件分页不卡顿。
- 从每个首批告警跳转到正确应用/资源，确认原应用仍要求其既有权限与危险操作确认。

## 15. 验证记录与限制

Ubuntu 个人版已实测 Core 离线期间故障及恢复信号补录、Agent 暂停后告警与恢复、保留重装及清空基线。系统版已核对投递与心跳检查点。详见[验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。

- 2026-09-29：重新编译服务端检查，使用 `UsePrebuiltServerAssembly=true` 的 `--stack-operations-only` 路径通过 EventAlertChecks 与 Compose 定向检查，覆盖 append/净化/聚合/确认/恢复、Compose 失败与恢复、幂等重放及取消不发布恢复事件。这不证明完整来源采集和故障重放已完成。
- 2026-10-04：桌面构建通过；共享应用 UI 的布局检查通过。此前“客户端无法编译”的环境记录不再作为当前缺口，但布局检查不验证告警后端完整链路。
- 待验证：领域台账裁剪及长时间积压、受保护 Server 重启失败告警、抑制到期通知、容量与性能、Linux Docker 其他独立命令卡死、FRP 和 Windows Guardian 环境，以及桌面详情/处理/跳转流程。

发布验证应记录系统版本、实际命令、结果和脱敏证据。重复投递、服务重启、权限不足、未安装来源与存储降级均需检查；审计不可写时敏感动作必须失败关闭。
