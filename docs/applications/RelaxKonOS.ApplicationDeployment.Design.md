# RelaxKonOS 容器化应用部署设计

> 本文统一维护应用部署的设计、当前实现、测试矩阵与验证记录。
> 应用包目录与受管多服务实例的后续架构见[容器应用平台设计](../platform/RelaxKonOS.ContainerApplications.Design.md)。
>
> 冻结日期：2026-09-19。

[桌面部署向导](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-clients-1095) 在操作失败且附带恢复结果时分行显示两项本地化消息，仍按原操作读取诊断。移动端见 [Android 应用部署](../../Client/RelaxKonOS.Client.Android/docs/features/ApplicationDeployments.md)。

[单容器清理 1092](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-compensation-1092) 统一使用非强制移除，防止检查之后已重启的工作负载被强制清理。中断恢复与激活失败回退共用候选清理，停止前后比对操作、应用、角色、修订及序号、镜像、完整容器 ID 与所处阶段的名称。只在停止成功并读到 created 或 exited 时移除。

[卸载实测 1088](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-deletion-1088) 覆盖单容器删除。已绑定的应用缺少原容器时停止卸载，需人工核对引擎与资源。无绑定草稿只取得只读 CLI。删除在同一端点按顺序授权一次强制停止和一次移除，停止失败不再移除。移除前复查完整 ID、修订、标签、名称与停止状态，移除后核对引擎及脱离状态。失败不会自动重建已移除的容器。

[启停与重启验收 1087](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-lifecycle-1087) 覆盖普通单容器应用。命令固定本地端点，原生检查前后核对引擎身份，检查完整 ID、规范名称、受管归属、应用、候选角色和修订。重启只允许按顺序各执行一次停止与启动。提交前验证实际状态，启动后还须通过就绪检查。外部进程仍可能在检查和命令之间修改 Docker 资源。
>
> 本文冻结第一阶段（M1–M5）的领域模型、协议、状态机、模板契约、持久化与恢复语义、客户端形态和测试策略。协议一经本文冻结即直接生效：按根目录 `AGENTS.md`，首个正式发布前不保留旧路由、别名、双格式解析或兼容适配器，契约变更在同一次改动内更新全部仓库调用方。

## 桌面部署观察与回执边界

桌面 HTTP 客户端绑定登录、设备、工作区、用户和服务地址。备份和保留卷列表，以及备份、目录和保留卷移除回执都要求控制权。收到 401 时，带幂等键的定义恢复可按原键和原字节重试一次。归档上传、授权撤销及其他未带键的变更不自动重发。归档使用流式传输，源文件由调用方持有。每次读取前后复核应用授权版本与工作区控制权，即便调用方没有提供进度回调。已送达的数据无法撤回，服务器仍需复核授权和暂存归属。日志订阅刷新必须匹配原登录对象和设备。参见[包验收与故障注入](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-transport-1130)。

桌面部署 SDK 在请求开始时记录读取授权版本。管理请求同时记录管理授权版本。交付响应和上传进度前重新核对原连接、角色及相应授权版本。撤销后重新授予只允许新请求。上传进度、日志和连接回调在存在同步上下文时回到调用方的上下文交付。实时日志在投递和执行时分别检查，防止排队期间已失效的回调更新窗口。日志重连核对服务、实际地址、会话、账号、工作区和操作 ID。停止观察只取消该日志连接对共享令牌刷新的等待。

桌面部署向导从提交定义起使用同一个观察令牌。关闭后忽略迟到的定义和操作回执，禁止接续发布和订阅。撤权时停止轮询并清空实时日志、失败诊断和截断标志。诊断必须匹配操作、应用、操作类型、阶段与问题码。关闭观察不会发起取消服务端任务的请求。

操作台账只接受服务端当前序列化格式。每条操作的资源锁由台账按应用 ID 生成，调用方不再提交资源列表。同一应用存在多个阻止变更的操作时拒绝加载。每次读取核对目录和文件身份、单链接及完整文件摘要。发布使用独占的新临时文件，落盘后检查新旧内容并替换，Linux 同步父目录。文件缺失、替换或内容变化将使当前存储实例停止提供操作和回执，返回 503。应保留现场并核实原件后再重开。摘要用于检查加载后的变化，不能替代独立签名或防回退存储。[跨平台文件与目录重装验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-ledger-1099)

定义创建与更新、目录安装和升级、部署、回滚、重装、启停及删除使用观察范围中的账号作为审计主体。请求指纹绑定主机、账号、工作区和应用身份，不包含设备与会话。同账号在另一工作区复用已留存的同一幂等键会收到冲突。原工作区换设备后，具备当前管理权的同一主体可按原键和原请求重试。旧指纹不做兼容匹配。操作台账发现重复幂等引用或操作与审计的主体、应用、类型、资源不一致时拒绝加载并保留原件。[部署回执与台账核验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-owner-1098)

启动、停止和重启均提交用户所见应用的完整 `updatedAt` 作为 `expectedUpdatedAt`。协调器在定义锁内核对后才预留新任务，执行器再核对一次。原请求携带原幂等键重试时优先返回既有操作。新键配旧版本将被拒绝，必须刷新并重新选择动作。连续停止和启动应使用停止后的新版本。[版本冲突与回执验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-lifecycle-1069)

回滚和目录重装均绑定用户确认时的应用定义版本及目标修订 ID。相同修订仍存在时，定义变更也会使旧确认失效。确认后不得直接用最新读取的时间替换原值。原请求重试必须保留时间、修订 ID 和原幂等键。[跨端修订确认验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#revision-confirmation-1070)

桌面工作区在停止、重启、回滚、删除和重装确认返回时复核明细版本和原选中行。回滚还要求原修订仍被选中。切换应用后不采纳上个应用的迟到回执。SDK 对部署、模板更新、回滚、启停、重启、删除和重装的回执核对操作类型。模板更新按服务端返回的 Deploy 类型校验。[桌面向导与工作区验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-wizard-1068)

桌面 SDK 的 `WatchLogs` 使用 `DeploymentLogConnectionState` 区分连接中、实时接收与访问终止。普通断线可重连。服务端每 500 毫秒核对当前订阅，观察作用域失效时发送仅含原操作 ID 的撤回通知。桌面另在无消息期间检查本地授权版本。收到本操作的撤回通知、协商返回 401 或 403、订阅被拒或本地授权发生替换时，向导清除日志和截断标记。原观察停止接收和补读。重新授权后需开启新观察。REST 状态读取独立检查，日志终止不代表部署终止。操作消失或操作、应用、种类不匹配时，向导也会停止订阅并清空日志。服务端撤回投递失败后只重试撤回，成功后仅移除原订阅。见[撤回与重连验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-1051)。

快照的应用、修订、操作历史和活动操作须归属请求目标。部署窗口核对返回的操作 ID、应用 ID 和操作类型。找不到操作或返回其他应用的终态时保留最后一次已知状态，禁用该回执的取消入口，等待重新读取。取消回执不得覆盖切换后的应用。诊断只有在操作、所属应用和类型匹配时才展示。客户端失去观察权限无法推断服务端任务已经停止，也不自动重发变更。

## 1. 目标、范围与非目标

### 1.1 本阶段交付

在既有 Docker 能力之上建立**应用部署领域**：把「现成镜像 / Java 可执行 JAR / .NET 发布归档 / Python 项目归档」变成一台受 RelaxKonOS 管理的、可回滚的容器化应用。

交付的形状是**停机替换**（stop-and-replace）的发布事务：新实例发布成功并通过对就绪检查后，才删除旧实例并把候选容器改名为规范名称；任一步失败都尽力恢复上一实例与站点配置，且恢复结果与原始错误分开上报。

### 运行实例身份和丢失目录恢复

部署描述符恢复只接受撤销水位为零的定义包。即使密钥、主体与宿主匹配，携带非零撤销水位的包也会在写入前被拒绝。见[恢复与清理验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#definition-watermark-1125)。

列表与详情共享枚举结果，并对同名容器执行 inspect 核验。替换、启停、回滚和删除使用与目录及修订匹配的完整容器 ID。候选激活时一起提交修订和运行绑定。禁止从名称或标签推断先前的运行绑定。同名替换时实际状态为未知，拒绝读取替换容器日志。删除前检查额外实例，显式删卷时在停服前和真正删除前均核对卷名称、驱动、角色、应用归属及共享引用。

目录丢失时，符合条件的普通镜像应用可以[从独立部署描述符接回](RelaxKonOS.BackupRecovery.Contract.md#独立部署描述符)。独立描述符要求核对[现有命名卷](RelaxKonOS.BackupRecovery.Contract.md#接回原容器挂载的命名卷)。仅在原守护进程和容器身份匹配、原容器仍独占应用的本地卷时恢复定义及修订，卷内容需单独备份。涉及秘密时，须[保留原版本、服务密钥环和挂载源](RelaxKonOS.BackupRecovery.Contract.md#接回保留的秘密版本)。带站点应用可在原容器运行时[接回已有站点关联](RelaxKonOS.BackupRecovery.Contract.md#接回已有站点关联)。首次只指定站点 ID 时要求唯一匹配，已绑定的代理更新和移除只查原实例。变更草稿的站点 ID 时清除草稿关联的实例和域名，保留实际发布的[站点绑定](#344-版站点解绑)。外部容器不能通过登记名字或复制标签取得操作权。桌面 SDK 在调用管理接口前和收到响应后均核对当前连接的控制端角色、读取和管理授权。观察端保留已授权的列表读取，不能导出或恢复描述符、上传归档或安装目录模板。

### 1.2 明确不在本阶段

- Git / 源码构建、多阶段编译模板。
- 自定义多服务拓扑、自动切流、自动触发部署。受管预览仅接受[目录声明的多服务拓扑及依赖](#受管-compose-预览的激活与中断核对)。
- 远程 Docker Engine、Windows 容器、集群。
- 任意 Dockerfile 上传。
- 任意宿主目录挂载（只支持受管命名卷）。
- 数据库迁移：镜像回滚不撤销持久化数据变化，第一阶段不自动执行迁移。
- 特权容器、Docker socket 挂载。

### 1.3 与 Goal 的一处偏离（已知缺口）

Goal §2 把「单服务 Compose 项目」列入第一阶段范围，实施清单 I06 亦如此表述。本次实现**未**采用 Compose 作为发布载体：发布事务的停机替换、有界就绪检查、候选容器改名与失败回滚无法用 Compose 表达为事务，故运行时直接组合 `IDockerEngineService` 的容器原语。`IDockerComposeService` 未被本领域调用。

因此「以既有 Compose 项目为输入进行部署」**未实现**，已在进度文档登记为缺口，不计入完成项。`IDockerComposeService` 仍可由 Docker 管理器独立使用。

## 2. 领域模型与持久化

### 2.1 三个聚合

| 聚合 | 语义 | 可变性 |
| --- | --- | --- |
| `ApplicationRecord` | 操作者的**意图**：名称、来源类型、工作负载类型、期望状态、就绪级别、端口/绑定地址、资源上限、数据卷、配置、可选站点关联、当前版本指针、观测到的运行时绑定 | 可变（`Update`） |
| `RevisionRecord` | **不可变**的已发布版本：绑定实际镜像身份（image id）、启动定义、配置快照（含机密版本引用）、平台、模板版本、输入校验值 | 不可变；只有 `Number` 在发布时由存储分配 |
| `DeploymentEntry` + `DeploymentAudit` | 持久后台操作及其审计轨迹：幂等引用、请求指纹、资源锁、状态/阶段/进度、稳定问题码、恢复问题码 | 仅由协调器追加式推进 |

关键约束：**镜像标签只作输入与展示**。`ApplicationRecord` 记录的是意图，`RevisionRecord.ImageId` 才是绑定；本地构建若拿不到 registry digest，记录 image ID 而**不编造 digest**。

`ApplicationRecord` **不包含**来源（archive 引用 / image 引用 / 入口参数）。来源由已发布修订绑定，因此定义可编辑而不会暗示重新构建；`CreateApplicationRequest` / `UpdateApplicationRequest` 因此不携带 `source`。

### 2.2 持久化布局

根目录 `ApplicationDeploymentOptions.RootDirectory`（默认 `data/application-deployments`，相对 `ContentRoot`）：

| 路径 | 内容 | 写入方式 |
| --- | --- | --- |
| `catalog.json` | 应用、修订与最近 500 条定义写入回执 | 临时文件 + `flush(true)` + 原子 `File.Move(overwrite)` |
| `secrets.json` | 机密密文（DataProtection 保护） | 同上 |
| `operations.json` | 操作条目 + 审计 | 同上 |
| `staging/` | 受限上传暂存（`{id}.archive`） | 流式写入 + 边写边校验上限 |
| `build/` | 每个归档构建操作一份上下文，构建完成后保留最近 20 份非活动上下文 | 目录 |
| `mounts/{appId}/{revisionId}/` | 该修订的机密物化文件（posix 0600） | 按修订隔离 |

#### 341 版目录格式

`catalog.json` 要求包含 `receipts` 集合。缺少该集合、键重复或回执内含秘密正文时，服务端拒绝加载并保留原文件。旧目录不能直接使用，服务端不合并旧的独立回执文件。升级前请保留整套原目录、秘密文件及服务账户密钥环。符合[独立部署描述符条件](RelaxKonOS.BackupRecovery.Contract.md#独立部署描述符)的应用应先逐一导出，使用新的空目录接回。不满足接回条件的应用需要另行安排重建，不能直接清空原数据。

#### 342 版秘密批量提交

创建和编辑定义时，服务端先在内存中准备本次轮换的全部版本。字段无效、同名或定义冲突时丢弃整批草稿，现有台账和版本号不变。没有新增秘密版本的请求只提交目录。

有新增版本时，服务端先在原 `catalog.json` 写入受 Data Protection 保护的 `secretPublication`，再在秘密目录创建唯一的 `secrets.{id}.stage` 并刷盘。标记绑定目录内容摘要、秘密目录身份以及新旧密文文件摘要。新定义、相应脱敏回执与已提交标记同时替换原目录，随后原子替换 `secrets.json`，核对新文件，最后清除标记。普通配置与秘密值遵循各自的存储规则。

服务重启时先处理未结标记。目录仍是原版且活动文件未变，撤销匹配的暂存文件。目录已提交时完成替换或核对已替换的文件。同键重试按目录回执处理。密钥不匹配、目录身份变化、暂存文件只写了一部分或摘要不符时保留现场，拒绝访问未结目录。请保留原目录、秘密目录及其暂存文件和密钥环，核对整组文件后再重启。不要单独删除标记或按扩展名清理暂存文件。该机制处理服务进程中断，未验证主机掉电或存储损坏后的恢复。

#### 343 版普通应用删除

普通删除要求当前控制会话提供有效用户、工作区、设备和会话身份。服务器从认证声明取得归属，请求体不能指定接收者。相同用户与工作区可在重新登录后凭原键和原请求查询删除回执。切换工作区不能重放该操作。目录提交同时删除应用、修订和历史定义回执快照，保留已退役的幂等键摘要。删除后不能借旧的创建、修改或接回请求重读配置。短期中断恢复证明结案后可以清除，长期移除记录保留。

默认删除先在原容器仍挂载时封存活动修订的命名卷证据。只有目录删除事务提交后，才能在“保留卷”查询和单独评审这些卷。记录中的原实例计划号为删除操作 UUID 的 32 位小写形式加前缀 `uplan-`。取消或中断后已封存的卷仍不可单独删除。若后续改为显式带卷删除，清理前必须再次匹配全部既有证据，成功后不留下已清理卷的处置入口。未挂载且从未封存的历史卷不按名称补录。[Windows 两种模式验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ordinary-retained-volumes)。

生成秘密挂载输入时先核对受保护台账。对有秘密字段的修订，服务仅复用文件集合、权限、内容和版本均通过恢复核验的目录。新建时按已核验的父目录逐级创建，修订目录与文件都要求独占新建。Linux 使用目录句柄和相对路径，修订目录和文件权限分别为 0700、0600。Windows 固定上级目录并拒绝重解析点。生成后再次核对输入才允许停止旧容器。目录不完整、链接、陌生条目或内容变化会使操作失败，保留现场，不用候选容器的清理逻辑处理这类冲突。没有秘密字段的修订不创建挂载目录。[第 529 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-input-529)在 Ubuntu 的私有系统中验证了目录链接和异值文件阻断重装、冲突移除后恢复及普通应用回归。

普通应用删除先核对加密台账与本次读取的内容。挂载目录中只允许现存修订声明的机密文件。停止容器前先检查目录、文件身份及内容，清理时再次核对，逐文件移除后仅删除空目录。陌生条目、链接或内容变化会阻断删除。已部署模板实例采用保留式卸载。停容器前先检查当前修订的秘密挂载目录与台账。清理时再次核对，只释放该修订声明且内容匹配的输入文件，保留模板定义、修订、加密秘密版本和命名卷。切换修订、回滚和失败恢复也按单个修订核对，其他修订的文件不随之清理。

挂载清理遇到陌生文件、嵌套目录、链接、文件变更或删除失败时报告冲突或恢复失败，不递归删除。旧容器需要恢复时先恢复其运行与绑定，再清理候选挂载。候选容器移除未成功时不继续释放它的输入。切换已提交后清理失败须按操作记录核对，不自动撤销已提交的激活。原秘密版本可用于重新生成已释放的输入。普通应用删除还会在目录事务内处理自己的加密记录。[第 527 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-mount-527)验证了独立 Docker 引擎中的修订回滚、陌生文件阻断、普通应用删除和保留命名卷。[第 528 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-template-528)通过临时单服务模板核对同长度内容变化阻断卸载、Core 重启后重放与按原修订恢复秘密和命名卷。

### 独立销毁已保留的模板实例

单服务模板进入保留状态前，服务端要求原容器仍在，并核对完整容器 ID、规范名称、应用与修订标签。它先读取所选本机引擎的 ID 摘要，停止和删除前复核，删除后再检查同一引擎的两份清单和逐项详情。只有核对通过才释放当前修订的挂载输入，在同一次目录写入中清除运行绑定并保存 `retainedEngine`。记录中只存引擎 ID 的 SHA-256 摘要。原容器已消失、引擎变更或检查失败时不能据空清单认定停用成功。若已发生原生操作，仍须核对实际资源。

单服务模板重装只使用一次选定的本机 Docker 端点执行预检、就绪检查、创建、启动、改名和失败补偿。每次写入前重新读取引擎 ID，核对保留摘要。创建命令带 `--pull=never`，只接受原修订的完整镜像 ID、候选名称和本次操作标签。每个重装客户端只允许创建一次。后续命令仅针对创建回执中的完整容器 ID，可改名为该实例的规范名称。改名后复核容器仍在运行、标签与 ID 一致，提交时再次比较保留记录。详见[固定端点与创建回执验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#reinstall-1065)。

重装按原修订的声明顺序读取已认证卷凭据。缺少凭据、凭据校验失败或已有销毁尝试时拒绝重装。创建前检查原引擎、卷身份、占用和路径重叠。请求只允许原修订的数据卷和按配置生成的只读密钥目录。启动和改名前通过原生清单复核候选容器、操作标签、卷来源、目标路径及读写模式，防止同名卷被重新创建后误用。[原卷验证范围](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#reinstall-volumes-1066)

重装客户端在创建前读取当前加密台账，核准修订目录、文件清单、权限与每个密钥版本的内容，保留目录身份和该应用密钥记录的摘要。启动及改名前再次核对这些证据，并从原生容器清单确认只读绑定的来源和目标。没有密钥的修订不接受绑定挂载，有密钥的修订只允许该目录绑定至 `/run/relaxkonos/secrets`。额外挂载、错误类型、可写挂载或密钥证据变化会中止操作。补偿删除候选时仍核对原引擎与创建回执，避免因挂载漂移而无法清理候选。清理文件前另行核验所属修订与内容，冲突时保留现场。[密钥目录验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#reinstall-bind-1067)

重装前、创建前、激活前及失败补偿入口会检查保留引擎。成功激活清除该保留摘要。独立销毁、整机卸载评审及离线读取也会复核。单服务保留记录缺少摘要时目录校验失败，不从当前引擎推断旧记录的归属。受管多服务模板使用独立加密激活绑定。见[实测与限制](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retention-engine-1064)。

先经普通卸载进入 `Retained`。独立销毁只处理一份应用定义、全部保留修订、配置回执快照和对应的加密秘密版本。镜像、命名卷、独立备份、历史操作与其他实例保留。单服务模板按定义和修订中声明的不同卷名计算保留卷数。受管多服务模板按所有服务的原卷身份记录计算，检查加密激活绑定、原始引擎和卷集合。残留同项目网络、容器、额外卷、缺卷或使用方会阻止销毁。移除后不能再从该实例发起重装。

评审和确认通过受支持的本机端点读取原生清单。单服务模板先核对引擎支持的 Linux 工作负载平台，在同一连接上读取全部容器、逐项检查，再复查清单和引擎 ID。任一阶段发现实例标签、规范名称或同前缀容器都会阻止删除。评审证明绑定引擎 ID 摘要，签发后切换引擎必须重新评审。卸载授权还要对系统端点独立检查，两处引擎必须一致。旧证明作废，已提交的回执仍可按原计划查询。见[保留实例销毁验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retained-1063)。

1. 评审返回实例 ID、名称、当前修订、修订数、秘密版本数、保留卷数、计划号、到期时间和证明。证明只在签发进程和当前用户、工作区、设备、会话内有效，时限两分钟。
2. 提交原评审并明确确认实例 ID 和名称。两次请求都要求管理权，检查运行中或结果待核对的操作、站点绑定、残留挂载和引擎里包括改名、停止在内的容器。销毁在定义与秘密存储写锁内使用第 6 阶段执行器，再核对控制权和评审内容。应用目录变更、秘密轮换、证明不符或发布冲突时拒绝。
3. 目录和加密秘密按同一发布决定提交。保留 `removals` 回执及旧定义写入的幂等键摘要，拦截旧安装请求。重复提交以计划号为准。重启或更换控制设备后，原用户在原工作区以当前管理权按目标 ID 与计划号查询。未提交的评审需要重新生成。

桌面应用在保留实例的更多操作菜单中提供“永久删除实例”。窗口仍有效、仍控制原服务器并保持同一选中项时才能确认。提交后遇到响应丢失，仅查询原计划回执。未能确认时，在窗口状态栏保留查询操作，即使列表刷新后目标已经消失也能查询。此窗口只在内存中保留待查的目标与计划号。三项接口的成功响应均禁止缓存并设置 `Referrer-Policy: no-referrer`。桌面网络诊断排除整段 `/catalog-removal/` 请求和响应。

### 独立销毁普通应用或模板保留的命名卷

只支持本机 Docker 引擎上无选项的 local 卷。普通应用默认删除和模板保留式卸载在原容器仍挂载时，核对容器完整 ID、修订、挂载位置、读写属性与卷归属。引擎 ID、原生卷名、创建时间、挂载点和完整标签形成身份摘要，使用平台数据保护密钥按实例和卷键封存。卷名无法单独授权。没有捕获记录的卷继续保留，不从游离卷补录。密钥丢失后拒绝销毁。

1. 管理者通过 `GET /api/v1.0/application-deployments/catalog-removal/volumes` 查看当前用户和工作区已销毁实例的卷、原实例回执号以及最近一次尝试。实例仍存在时不提供卷销毁。列表包括有终态回执的历史项。
2. 在此路径下向 `/{applicationId}/{key}/review` 发起 POST，再向同级 `apply` 提交原评审、确认的实例 ID 和完整卷名。两分钟内仅签发进程和原控制会话可执行。评审绑定原实例计划、卷身份和上次明确拒绝的计划。服务端两次均检查引擎、原生卷详情、卷列表、运行中和停止的容器及其挂载，阻止原卷引用和可见的绑定路径重叠。检查和删除共用单一连接，拒绝重新连接或强制删除。
3. 卸载协调器第 6 阶段只选择这一卷。在发出删除前持久化 `Unverified`。Docker 返回 409 时记录 `Rejected`，可重新评审。仅当返回 204 且同一引擎复查为 404 时记为 `Removed`。其他不确定结果保留 `Unverified`，不得再发起删除。按同级 `receipts/{planId}` GET 查询，HTTP 200 只表示取得回执，必须检查结果字段。

单服务卷名为 `relaxkonos-ad-<实例 ID 前 12 位>-<卷键>`，受管多服务卷名为 `relaxkonos-ca-<完整 32 位实例 ID>_<卷键>`。实例 ID 采用不带连字符的小写十六进制。两种卷使用隔离的数据保护用途。多服务卷只有通过原项目标签与卷键核验、且没有残留项目网络和服务时才允许处置。已经销毁实例的各卷可以分别处理。

桌面端从应用部署窗口底部的“保留卷…”打开历史列表，即使最后一个实例已删除也可访问。选择单卷评审后核对完整卷名与原实例 ID。控制权或连接变化、评审过期、身份不符时中止。响应丢失时仅查询原计划，未核实和已成功的记录均不显示删除入口。重新打开列表可以读取服务器上的最近一次尝试。

Docker 本地卷没有不可变 ID，也不支持按身份摘要原子删除。保留前等待引擎时钟跨过创建时间所在秒，减少同秒重建歧义。外部管理员仍可能在最后一次检查和删除之间替换同名卷，或通过别名路径引用目录。操作时应暂停其他卷管理写入。此流程不对外部备份、宿主直接文件访问或其他存储驱动作出独占保证。

### 整机卸载中的实例销毁

桌面端在保留实例的更多操作中选择“授权卸载时销毁…”。核对名称、实例 ID、修订数、秘密版本数和保留卷数后确认。授权窗口默认隐藏授权码，勾选后才能查看。用服务器本机卸载脚本接收该码，保持窗口打开直到卸载完成。关闭窗口会尝试撤销，若服务已停止，桌面端无法确认撤销结果，应核对本机卸载回执。授权响应丢失时不自动重新签发。

LinuxSystem、WindowsSystem 和 WindowsUser 支持向整机卸载器交接一份已保留的单服务模板实例。LinuxSystem 也已接入受管多服务模板的实例交接。[桌面授权与重装后单卷处置](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-managed-desktop-547)验证了关闭预览并撤下模板后仍能核验原实例。授权和停服时要核对原激活记录与完整卷集合。离线检查只从已封存快照中的目录读取卷身份，在实际提交前重新检查同一引擎、项目资源及挂载，保留全部命名卷及其独立处置记录。新安装目录模板要求 Linux x64 Server 和 linux/amd64 引擎。Windows 仅支持交接已有的单服务保留记录。在线评审和卸载都要求可核对的本机 Linux 容器引擎。个人版安装所有者还需在非提权状态下读取该引擎。定义和操作台账共用 Server 数据目录下的默认部署根或已登记的自定义部署根。秘密台账可与它们同目录，也可放在 Server 数据目录下另一个已登记的独立目录。两个目录不得互相包含。独立秘密根使用 `ApplicationDeployments:SecretDirectory` 指定的物理绝对路径，Linux 要求权限为 `0700`。秘密或部署根位于 Server 数据树之外时，可在卸载前使用在线销毁。Linux 个人版不提供应用部署。自定义根交接已在 [Linux 系统版真实引擎](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-custom-549)和 [Windows 系统版模拟引擎](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-windows-custom-551)核对。独立秘密根交接见 [Linux 系统版](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-split-552)和 [Windows 系统版模拟引擎](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-windows-split-553)。默认保留业务数据，销毁 Docker 卷需要另行评审。

1. 在 `/api/v1.0/application-deployments` 下向 `/applications/{applicationId}/catalog-removal/uninstall/review` 发起 POST，再将完整的评审、确认名称和确认实例 ID 以 `CatalogRemovalRequest` 提交到同级的 `authorize`。在线销毁证明与交接证明不可互用。授权的有效期取评审、会话和控制权剩余时间中的最短值。
2. 交接成功后将授权标识交给 Linux `--deployment-authorization` 或 Windows `-DeploymentAuthorization`。不得写入日志或审计正文。只能选一个实例，排在 Compose 源文件后、证书前。不得与清空平台数据或恢复旧计划组合。停服前可将 `CatalogUninstallRevoke` 提交到 `/catalog-removal/uninstall/revoke` 撤销。重新签发会取代同一实例的旧授权。
3. 正常停服时再次检查会话、控制权、文件和本地 Docker 引擎。进程被强杀不会交接。授权分别绑定部署根和秘密根的路径摘要，卸载参数不接收路径。签发、停服封存、离线预检与提交时，在核对授权的数据库事务内按摘要查找两个原目录。独立秘密根不能与同批其他业务目标重叠。自定义位置登记丢失、目录身份变化、路径经过链接时拒绝，即使默认位置存在内容相同的台账也不会切换。授权时若登记目录跨越 Server 数据目录下的挂载点，或无法重新核对文件身份，返回 HTTP 409，不向离线执行器交接。离线执行器核对三份台账的文件身份与摘要，确认没有残留挂载、同名容器或带该实例标签的容器。引擎不可读时停止。第 6 阶段回执的目标为 `application-deployments.instances.{实例 ID 的 32 位小写十六进制}`。
4. 目录文件先原子提交实例移除回执和 Core 预先保护的秘密发布决定，再按实例过滤密文台账。中断后须使用原密钥、部署根和秘密根。Core 校验决定、目录台账摘要、部署根和秘密根的路径与目录身份、两处目标挂载残留、操作台账的文件身份和内容摘要，以及秘密台账的前后摘要。操作台账丢失、内容变化或被同内容副本替换时，密文替换前后都必须保留待处理决定，回执查询返回 503。还原原件后，按原计划号复核恢复结果。若仍需改写密文，只接受原秘密文件，即使内容相同也拒绝替换文件。见[本地中断回归](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-recovery-554)和 [Windows 系统版文件占用实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-locked-555)。若已原子写入目标内容，只完成决定清理，不重复替换。决定无法验证时禁止继续使用未完成的台账。[Windows 个人版整机脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)已增加 `-ExerciseDeploymentLockedOnly`，用分离的部署与秘密目录核对密文占用、替换、原件恢复及保留重装。[第 742 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#linux-managed-retirement-742)已在 Linux 系统版验证双服务模板在密文替换前后的恢复。操作台账换成相同内容的副本时，实例回执和保留卷列表均返回 503。同批已完成的书签和历史回执仍独立可查。还原操作台账原件后，已替换的密文无需再次写入，保留卷中的数据库标记跨重装仍可读取。[第 741 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#linux-retirement-context-741)已在 Linux 系统版用真实单服务模板和 Docker 命名卷验收跨挂载点授权拒绝、密文目录失去写权限后的中断、恢复及原身份重装。[第 740 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retirement-context-740)已在 Windows 系统版验证原密文配合同内容操作台账副本时拒绝恢复，还原原台账后按原计划返回回执。模拟 CLI 和管道用于评审和停服交接，重启核对不依赖模拟 CLI。此次变更调整了受保护的待处理决定格式，旧版待处理决定无法由新版验证。[第 670 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-deployment-670)已在个人版普通桌面验证分离目录、停服中断和原件恢复。[第 792 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-colocated-792)在默认目录核对按实例移除、重装回执和未选实例的清空保护。[第 793 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-ledger-793)另验独立秘密目录中断后，恢复原密文但替换操作台账仍拒绝出具回执，恢复两份原件后按原计划完成。这三轮使用合成台账和模拟引擎，未验证真实 Windows Docker 引擎。安装器报告结果不确定时，应保留数据和原密钥，在相同安装身份下按原计划号查询实例回执，单独核对整机卸载的后续阶段。

普通应用删除定义、修订和对应密文版本时，服务端复用[批量提交](#342-版秘密批量提交)。目录提交时在 `deletions` 写入由服务密钥环保护的证明，绑定应用、操作 ID 与请求指纹。操作台账写入成功终态后才清除证明。重启时，仍在清理阶段的原操作只有在证明匹配、应用已移除且秘密台账中没有该应用时才据此补记成功。证明无法解封或不匹配时保留原操作与证据，不重复派发删除。

目录提交前中断会保留定义、修订及其加密版本。已删除的容器、机密挂载文件、手动选删的卷和站点变更不由目录事务还原。请先查询操作及实际资源，再决定是否用新键重新提交。默认保留命名卷。平台卸载不会调用本接口。

#### 自定义根与平台清空

从主机数据库迁移 39 开始，SQLite 宿主在存储初始化时使用与部署服务相同的 `ApplicationDeployments:RootDirectory`。安装器设置的 `data` 链接先映射到实际的 Server 数据目录。落在平台数据根内的自定义目录以相对路径登记到 `application_deployment_roots`。切回默认配置、选择另一目录或停用部署模块不会取消旧目录的保护。[部署定义备份](RelaxKonOS.BackupRecovery.Contract.md#3-存储与密钥)的自定义目录也在同一事务中登记，两类目录共享记录上限。两个默认目录始终单独检查。自定义 `ApplicationDeployments:SecretDirectory` 位于平台数据树内时同样登记，变更配置和停用部署模块后仍检查旧目录。真正独立于平台数据根的外部目录不写入此表，平台数据清空指令不会以它为删除目标。

卸载预检只在平台数据根内逐层核对路径。目录有任何条目即保留 `application-deployments.state` 并阻止清空。缺失或空目录的现存祖先及目录身份参与计划修订。无法核对的链接、非法记录或缺表也会阻止清空。目录表最多记录 128 个不同的自定义相对路径，超过时拒绝启动新的配置。卸载器不从这些记录获得删除业务数据的权限。

本检查不能自动发现升级前已从配置中移除、从未登记过的旧自定义目录。升级前应清点这些目录并将需保留的业务数据迁出平台数据根。程序安装目录及其版本子目录也不应用作业务存储。

三个账本全部**失败即关闭**（fail-closed）：文件不可读、JSON 非法或违反不变式时，构造期即置 `unavailable`，此后**所有变更**抛 `application-deployment.store_unavailable`（503），而不是用空账本静默覆盖操作者状态。只读查询同样被拒绝，避免在损坏状态上做决策。

账本不变式（加载时逐条校验）：

- 应用 `Id`/`Name` 唯一；名称符合容器资源命名规则。
- 修订属于已存在的应用，`Id` 唯一，同一应用内 `Number` 唯一。
- 操作 `Id` 唯一；审计条目必须引用存在的操作。
- 一切请求指纹、幂等引用、资源锁、操作者引用均为 64 位大写十六进制 SHA-256。

### 2.3 有界化

不做有界化，账本会随操作数无界增长。策略：

- **修订**：每应用保留 `MaximumRevisionsPerApplication`（默认 20）个最新修订，但**当前版本永不淘汰**，保证回滚目标始终存在。
- 单容器的内部 `CreateContainerAsync` 从 Docker 创建命令的标准输出读取单个完整 ID，写入操作台账后才按名称和标签核对同一 ID。命令超时、成功输出无法识别或首次核对不通过时保留资源，禁止启动或清理同名替换容器。操作查询不返回这个内部字段。Core 重启时，普通部署和回滚只有在名称、完整 ID、应用归属、角色、操作、修订 ID、序号和镜像 ID 均核对通过时，才会按 ID 停止和移除候选。候选仍在但已改名，或同名容器无法核实时，回执为 `Interrupted`，恢复码为 `application-deployment.candidate_unverified`。保留实例与机密文件，阻止后续写入和模块停用，下次启动再核对。恢复旧容器时按原绑定确认完整 ID 和名称，启动失败或复查未运行均继续阻止写入。[第 531 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-restart-531)核对了普通部署和回滚取消后的原容器，以及端口占用时的恢复回执。若同一候选已提交激活，按目录绑定核查运行实例。保留数据重装中断仍按原有的结果未确认规则处理。
- 受管 Compose 从子操作回执恢复时也核对目录中的修订序号，序号不符时不激活。
- 单容器部署、回滚、保留数据后的重装以及受管 Compose 在进入 `Creating` 时，把目录中的修订 ID 和序号一并写入 `targetRevisionId` 与 `targetRevisionNumber`。后续阶段和终态保留该目标。受管 Compose 派发前必须核对同一修订。创建前的镜像拉取失败没有目标修订。操作目标只能证明当时选择的修订，当前激活状态仍须核对应用目录与容器（实机验收见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)）。
- **操作**：保留最多 500 条**终态**操作，活动操作永不淘汰——因此裁剪不会丢掉启动核对仍需推理的工作。
- **审计**：最多 2000 条，先按「操作是否仍存在」过滤再按时间裁剪，维持「审计必属于某操作」的不变式。
- **构建上下文**：保留最近 20 份。
- **暂存**：`StagingLifetimeMinutes`（默认 20）过期即清理，且只清理本存储自己的暂存文件。

## 3. 协议冻结

### 3.1 路由

基址 `ApplicationDeploymentApiRoutes.Root = /api/v1.0/application-deployments`。

| 方法 | 路由 | 语义 | 策略 |
| --- | --- | --- | --- |
| GET | `/templates` | 四个模板的能力描述 | Read |
| GET | `/catalog` | 可信、版本化的应用用途模板目录（不含可执行脚本） | Read |
| GET | `/catalog/{templateId}/{templateVersion}` | 一个精确发布的受限字段与维护说明 | Read |
| GET | `/catalog/{templateId}/{templateVersion}/topology?hostPort=…` | 双服务包的只读 Compose 拓扑校验和回环端口、依赖、卷布局预览 | Read |
| POST | `/catalog/install` | 用精确模板版本和显式宿主端口创建定义并排队首次部署 → `202` | Manage |
| GET | `/applications/{id}/catalog-update?templateVersion=…` | 精确模板版本与当前定义/修订的只读更新预览 | Read |
| POST | `/applications/{id}/catalog-update` | 确认预览中的精确目标镜像、当前修订和定义时间，保留定义、秘密引用与卷并排队升级 → `202` | Manage |
| GET | `/image-tags?repository=` | Docker Hub 公共仓库的最近 20 个非 `latest` tag；其他仓库保留手动填写 | Read |
| GET | `/applications` | 应用列表（含观测状态） | Read |
| POST | `/applications` | 创建应用定义 | Manage |
| GET | `/applications/{id}` | 应用快照（应用 + 修订 + 近期操作 + 活动操作） | Read |
| PUT | `/applications/{id}` | 替换应用定义 | Manage |
| POST | `/applications/{id}/catalog-removal/review` | 评审单个已保留实例，不改变资源 | Manage |
| POST | `/applications/{id}/catalog-removal/apply` | 提交 `review`、`confirmedApplicationId` 和 `confirmedName`，同步返回销毁回执 | Manage |
| GET | `/applications/{id}/catalog-removal/receipts/{planId}` | 查询持久回执 | Manage |
| DELETE | `/applications/{id}` | 必须提交确认时完整的 `expectedUpdatedAt` 和 `confirmed=true`。普通应用删除记录，已部署目录实例卸载后保留实例、活动修订、卷及秘密版本 → `202` | Manage |
| POST | `/applications/{id}/catalog-reinstall` | 提交确认时的 `expectedUpdatedAt` 与保留修订 ID，核对原镜像和自有卷后重装 → `202` | Manage |
| GET | `/applications/{id}/revisions` | 修订列表 | Read |
| GET | `/applications/{id}/operations` | 该应用的近期操作 | Read |
| GET | `/applications/{id}/logs` | 有界脱敏日志 | Read |
| POST | `/applications/{id}/deploy` | 发布新修订 → `202` | Manage |
| POST | `/applications/{id}/rollback` | 携带同一快照的 `expectedUpdatedAt` 与目标修订 ID 回滚 → `202` | Manage |
| POST | `/applications/{id}/start` \| `/stop` \| `/restart` | 携带所见定义的 `expectedUpdatedAt`，接受后返回 `202` | Manage |
| GET | `/operations/{operationId}` | 操作状态 | Read |
| GET | `/operations/active?applicationId=` | 该应用的活动操作 | Read |
| POST | `/operations/{operationId}/cancel` | 请求取消 | Manage |
| POST | `/uploads` | 受限归档上传（multipart） | Manage |
| POST | `/file-references` | 按当前用户读取文件并暂存副本，返回引用 ID | Manage |

普通部署删除在预检前选定受支持的本地 Docker 端点。后续 CLI 读取、停止、移除和卷清理都使用该端点。CLI 写入只允许针对原记录的完整容器 ID 执行立即停止和移除。没有容器绑定时不允许写容器，日志读取实例也不接受写命令。卷仍需独立核对引擎身份、归属、创建时间和占用。[两种 Windows 模式的隔离宿主验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-mounted)使用同一应用测试停服存活、日志与显式带卷删除。

部署列表、详情与后台单项观察共用本机引擎身份核对。列表只读取一次容器清单，按完整 ID 检查容器。每次检查前及整批返回前核对端点与引擎 ID。引擎变化时整批运行状态未知，不据此报告丢失。HTTP 读取在引擎调用之间复核观察授权，读取中被替换的部署记录只返回新定义，不沿用旧状态。见[部署和网站发布验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-1062)。

容器日志与统一时间线使用同一部署读取入口。它独立于 Docker 管理模块，固定到受支持的本地引擎端点，检查引擎 ID、部署更新时间、当前修订、完整容器 ID、规范名称和归属标签。清单与详情必须匹配完整 ID。尚无绑定、没有当前修订或受管 Compose 不提供单容器输出时返回空尾部。绑定失配或引擎读取失败返回 409，统一时间线保留仍可核实的操作记录并标记容器尾部未核实。桌面刷新撤下旧输出，拒绝应用、修订、容器或行数不匹配的回执。

部署路由在执行前捕获原登录的主机、账号、工作区、应用、设备与会话，禁止缓存。发回前核对主体、原会话及当前权限，目录拓扑在模块租约内序列化前完成核对。管理操作及读取配置明文的响应还须持有控制权。SignalR 操作日志订阅保存原登录的观察作用域，每轮验证原会话仍有效，失效时解除订阅。同一连接切换操作时只向当前订阅发送。见[部署日志和实机验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#phone-deployment-logs)。

删除用 `ApplicationPattern`：`DELETE` 请求不会把复杂参数推断为请求体，故显式标注 `[FromBody]`。它与其他破坏性动作一样是**长操作**，返回 `202` 与 operationId。

表中所有路由都是**组内相对模式**（`*Pattern` 常量）。服务端一律用 `ApplicationsPattern` 等相对常量注册，客户端才用绝对常量（`Applications = Root + "/applications"`）拼接 URL：`MapGroup` 只做字符串拼接，组内传入绝对常量会得到前缀重复的路径并让客户端收到 404。详见 [`RelaxKonOS.Protocol.md`](../architecture/RelaxKonOS.Protocol.md) §5。

### 3.2 用途模板目录契约

`ApplicationCatalogTemplateDto` 是唯一的用途模板描述。它必须携带稳定 `id`、精确 `version`、发布者和 `source`，以及由服务端目录校验结果写入的 `trusted`。客户端只将 `trusted: true`、已知 `schemaVersion`、已知字段类型（`text`、`number`、`enum`、`secret`）、满足所需 capability 且与 Docker OS/架构相符的条目开放安装；这些检查只帮助用户，服务端在 `POST /catalog/install` 时仍按 ID/版本重新验证。目录字段不会携带脚本、Dockerfile、宿主路径或 UI 代码。

安装成功后，`ApplicationDto` 和其不可变 `ApplicationRevisionDto` 都保留 `catalogTemplateId` 与 `catalogTemplateVersion`。目录刷新或模板撤回只影响后续操作准入。升级提交使用预览中的精确目标 ID、版本、`expectedTargetImageReference`、完整定义版本、当前绑定版本和当前修订 ID（必传，允许显式 null）。目标包的 `upgradeFrom` 须匹配已提交来源的版本和不可变镜像。

预览包含镜像差异、更新说明和阻断原因，不携带秘密。更新只选择受信目录镜像，保留用户定义与秘密版本；若当前定义不满足目标模板的端口/工作负载/必需挂载、字段和最低资源，先显式编辑定义。目录版本不会静默作用于实例；实例模板绑定只在修订激活成功时提交，失败保留旧绑定，回滚恢复所选修订绑定。

当前目录没有新版本时返回 `application-catalog.already_current`。模板首次安装必传 `hostPort`（1–65535），保持 loopback 绑定，以满足 HTTP 就绪检查。

#### 受管 Compose 预览的激活与中断核对

仅在 Linux x64 本地引擎显式开启 `ApplicationDeployments__EnableManagedComposePreview` 后开放多服务目录安装。两份操作账本关联后，Core 核对服务、镜像、标签、私网、发布端口和 HTTP 探针。随后通过同一条本地 Docker 连接核对网络成员、各服务完整容器 ID、实际镜像、挂载源、目标和读写模式。仅接受无设备选项的本地命名卷。卷指纹包括引擎、名称、挂载点、创建时间和排序后的标签。

Core 将引擎标识摘要、网络 ID、各服务 ID 与卷指纹按实例、修订和定义绑定，用独立用途的数据保护器加密，与活动修订一起原子写入目录。公开 DTO 不带该密文。已激活且操作尚未结案时，启动核对要求观察结果与原绑定一致。资料损坏、原生身份漂移或证据不足均保持待核验，不重派 Compose。容器 ID 能识别同名重建，Docker 本地卷仅有原生元数据指纹，无法区分全部元数据相同且创建时间精度内完成的替换。实例独立销毁后才允许按保留卷流程分别评审和删除。

受管预览在保留式卸载前还会核对引擎时间已跨过原卷创建所在秒。原修订激活时采集的每个服务卷指纹按实例和卷键分别封存，与 Retained 状态同一次写入目录。重装时核对这一组记录与原加密绑定完全一致。数据库等非 Web 服务的卷也包含在内。

受管预览的实例删除只接受已确认且保留卷的请求。原修订和秘密版本须可读取。派发前和取得项目执行权后均核对原容器、私网、卷及其他使用方。按依赖逆序通过同一条本地引擎连接停止并移除完整 ID 对应的容器，按完整 ID 移除网络，保留卷。应用操作关联 Docker 删除回执和原激活密文摘要。引擎返回成功且复核服务、私网消失和原卷仍独占后，实例进入 Retained。中断核对只使用原回执，无法判明时保留写入限制。重装通过 `catalog-reinstall` 显式指定原修订，沿用同一目录发布、平台、各服务镜像 ID、配置和秘密版本。首次预检与 Docker 取得项目执行权后都须核对原卷没有新增使用方、同名项目没有重新出现。创建后复核引擎和卷指纹、健康探针，通过后把新一代容器和私网身份连同本次 Docker 回执 ID 加密绑定到同一修订。旧安装或卸载回执无法代表新一代实例。不具备可信原修订和原卷证据时阻止重装。[第 545 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-compose-545)已在 Ubuntu 私有引擎验证双服务模板保留式卸载和重装。

### 3.2 权限

| 权限 ID | 含义 |
| --- | --- |
| `server.application-deployments.read` | 查看应用、修订、操作历史、有界日志 |
| `server.application-deployments.manage` | 创建、部署、启停、回滚、删除 |

服务端授权策略沿用现有角色边界（与 FileServices/Tunnels/Proxy 一致）：

- `ApplicationDeploymentsRead`：已认证 + `controller` 或 `observer`。
- `ApplicationDeploymentsManage`：已认证 + `controller`。

宿主能力：`ServerHostCapabilitiesDto.ApplicationDeployments`；描述符常量 `server.application-deployments`；宿主特性 `ServerHostFeature.ApplicationDeployments`。

**LinuxUser 不提供应用部署。** 服务端 `ServerModeResolver.Supports` 将 Linux 个人版的 Docker 和应用部署能力一并关闭，`Describe()` 调用相同判断。WindowsUser 允许这些主机能力，实际入口还取决于启用模块与本机引擎访问权。

### 3.3 问题码

`ApplicationDeploymentProblemCodes` 全部以 `application-deployment.` 为前缀，客户端本地化，**不把 Docker 原始命令文本作为产品提示**：

- 账本与输入：`store_unavailable`、`invalid_request`、`application_not_found`、`operation_not_found`、`revision_not_found`、`permission_denied`、`idempotency_required`、`idempotency_conflict`、`resource_conflict`、`name_conflict`、`confirmation_required`、`not_cancellable`、`already_active`。
- 预检：`engine_unavailable`、`engine_not_installed`、`platform_unsupported`、`port_unavailable`、`port_conflict`、`disk_full`、`elevation_required`。
- 输入处理：`file_reference_unavailable`、`archive_unavailable`、`archive_too_large`、`archive_unsafe_entry`、`archive_too_many_entries`、`archive_expanded_too_large`、`archive_content_invalid`、`image_reference_invalid`、`image_not_found`、`image_platform_mismatch`、`registry_authentication_failed`、`registry_unreachable`、`entry_point_invalid`、`runtime_mismatch`、`dependency_install_failed`、`build_failed`、`secret_version_missing`。
- 运行时：`container_create_failed`、`container_start_failed`、`container_stop_failed`、`container_remove_failed`、`health_check_failed`、`health_check_timeout`、`activation_failed`、`proxy_validation_failed`、`proxy_unavailable`、`volume_create_failed`、`volume_remove_failed`、`staging_cleanup_failed`。
- 结果：`failed`、`cancelled`、`interrupted`、`not_supported`。
- 恢复（与原始错误分开上报）：`candidate_unverified`、`retained_outcome_unknown`、`recovery_unknown`、`previous_instance_restored`、`orphaned_resources`。
- 漂移：`drift_container_missing`、`drift_container_externally_modified`、`drift_image_missing`、`drift_volume_missing`、`drift_unowned_resource`。

### 3.4 严格请求契约

来源 DTO（`DeploymentSourceInputDto`）及请求（`CreateApplicationRequest`、`UpdateApplicationRequest`、`DeployApplicationRequest`、`RollbackApplicationRequest`、`ApplicationLifecycleRequest`、`DeleteApplicationRequest`、`CreateDeploymentFileReferenceRequest`、`InstallCatalogApplicationRequest`、`UpdateCatalogApplicationRequest`）全部标注 `[JsonUnmappedMemberHandling(Disallow)]`：未知字段一律**拒绝**而非忽略，因此契约不能被静默扩展。

`DeploymentSourceInputDto` 的成员集合本身即安全边界——它**无法表达** shell 片段、Dockerfile、宿主路径或任意构建参数：

```
imageReference, baseImage, archiveReferenceId, runtimeVersion,
programEntry, arguments[], selfContained
```

## 4. 状态机、阶段与进度

### 4.1 操作状态

`Queued → Running → { Succeeded | Failed | Cancelled | Interrupted }`

- `Succeeded`：激活完成，账本已切换到新修订。
- `Failed`：失败，且 `problemCode` 保留原始原因；若恢复也失败，另以 `recoveryProblemCode` 上报，**不覆盖**原始错误。
- `Cancelled`：客户端请求取消，且在安全边界内生效。
- `Interrupted`：进程停止或启动核对发现半途操作；**不重放**。

### 4.2 阶段

`Queued → Preflight → Preparing → (Pulling | Building) → Creating → HealthChecking → Activating → Completed`，另有 `Deactivating`、`CleaningUp`、`RollingBack`、`Failed`、`Cancelled`、`Interrupted`。

`Pulling` 与 `Building` 分离，因此进度不必猜测字节来自 registry 还是本地构建。

### 4.3 进度语义

`DeploymentOperationDto.Progress` 只报告**阶段内已验证的字节数或工作量**。**无可靠分母时为 `null`**，UI 显示实时部署日志而非伪造累计百分比。当前实现的所有阶段上报均为 `null`；账本加载时校验 `Progress` 与阶段的配对（仅 `Pulling`/`Building`/`Preparing`/`HealthChecking` 允许非空）。

向导通过 SignalR `/hubs/application-deployment-logs` 订阅 operation ID，显示阶段、Docker 镜像层状态及 `build --progress=plain` 的实时输出。stdout/stderr 在命令结束前逐行读取，兼容回车进度行；每条消息经脱敏，最近 300 行有界保留，最多每秒推送两次有变化的快照。

客户端按版本去重，连接失败自动重试，重新订阅补回服务端当前内存尾部；关闭向导只停止观察，不取消后台部署。内存日志不跨 Server 重启保留，操作终态的有界诊断尾部继续写入账本。镜像拉取显示 Docker 实际提供的各层状态，不声称具有全局下载百分比。

本地归档上传独立显示已发送字节/总字节、百分比、平均速率和取消按钮；不可读取长度的流仅显示已发送字节，不伪造分母。100% 表示请求正文已写出，仍需等待服务器暂存确认。网络诊断不预读取此二进制正文；上传超时为 1 小时，普通部署 API 为 30 秒。

### 4.4 确认语义

部署、回滚、强制启停和删除按以下条件检查确认。

| 请求 | 条件 | 未满足时 |
| --- | --- | --- |
| `DeployApplicationRequest` | `confirmed = true` | `confirmation_required` 400 |
| `RollbackApplicationRequest`、`ReinstallCatalogApplicationRequest` | `confirmed = true`，非空 `revisionId` 与完整 `expectedUpdatedAt` | 无效请求或缺少确认 400，过期定义 409 |
| `ApplicationLifecycleRequest` | 必传非默认 `expectedUpdatedAt`，`force` 为真时必须 `confirmed` | 缺少版本或确认 400，版本变化 409 |
| `DeleteApplicationRequest` | 必传完整 `expectedUpdatedAt` 和 `confirmed=true` | 缺字段、默认时间或未确认返回 400，版本冲突返回 409 |

创建与更新定义不携带 `confirmed`：它们不触达运行实例。

`UpdateApplicationRequest.expectedUpdatedAt` 必传，直接提交原 `ApplicationDto.updatedAt` 的完整 DateTimeOffset，不截断小数精度；缺失/默认值拒绝（400），写入锁内比较不一致返回 `application-deployment.definition_conflict`（409）。活动应用操作返回 `resource_conflict`。定义写入仍携带幂等键；相同键和同一载荷重试返回原回执，不重复轮换秘密。名称、运行参数、卷和配置只替换定义，来源/模板身份和不可变当前修订不在此请求中变更。

`DeployApplicationRequest.expectedUpdatedAt` 同样必传，使用当前定义/创建回执的完整时间。Coordinator 在 Catalog 读取锁内核对版本并预留操作，定义编辑在同一锁内检查活动操作，关闭预览与排队之间的覆盖间隙；执行前再核对版本。相同幂等键先匹配原指纹，返回原操作，既有定义变化不阻断已经确认的同一请求重放。缺失/默认版本 400，过期版本 409；所有桌面、Android 创建、Git 与新修订调用直接采用此契约。

机密轮换保留当前定义及所有保留修订引用的版本，并保留最近三个版本；只裁剪此次应用/变量的版本，不用该变量的引用集合裁剪别的应用或变量。

## 5. 模板契约

模板只生成**构建定义**与**启动定义**，绝不各自复制容器管理逻辑。

```csharp
interface IApplicationTemplate
{
    ApplicationSourceKind Kind { get; }
    string TemplateVersion { get; }
    ApplicationDeploymentTemplateDto Describe(ApplicationDeploymentOptions options);
    DeploymentPlan Validate(DeploymentSourceInputDto source, ApplicationRecord definition,
                            ApplicationDeploymentOptions options, string inputReference);
    Task<(string EntryPoint, string[] Arguments)> PrepareBuildContextAsync(
        DeploymentPlan plan, string contextDirectory, ApplicationRecord definition,
        ApplicationDeploymentOptions options, CancellationToken cancellationToken);
}
```

| 模板 | 构建 | 运行入口 |
| --- | --- | --- |
| `Image` | 拉取并解析实际镜像身份 | 镜像默认入口 |
| `JavaJar` | JRE 基础镜像 + 校验过 `Main-Class` 的可执行 JAR，非 root 用户 | `java -jar` + 受控参数 |
| `DotNetPublish` | 读 `*.runtimeconfig.json`（tfm / 自包含 / 框架依赖 / ASP.NET 角色）与 `*.deps.json`（RID）选基础镜像，写 Dockerfile | `dotnet App.dll` 或自包含入口 |
| `PythonProject` | 固定 Python 镜像，构建期安装 `requirements.txt` | 用户指定模块/入口，不假定 Web 框架 |

硬约束：

- 基础镜像必须是**固定版本行标签**；`:latest` 一律 `image_reference_invalid`（`IsPinnedImageReference`）。
- **不调用宿主 Java / Maven / Gradle / dotnet SDK / Python**；一切工具来自镜像。RelaxKonOS Server 自身的运行依赖不属于该限制。
- 本机构建镜像标签由输入指纹派生：`relaxkonos-ad/{appName}:b{inputReference[..12].ToLowerInvariant()}`，同一输入必得同一标签，不同输入不可能静默复用上次构建。
- 模板返回的 `DeploymentPlan` 已是**校验过的类型化输入**，不是原始客户端负载。

模板版本记录在 `RevisionRecord.TemplateVersion`，因此后续模板演进可被回滚目标识别。

## 6. 输入处理

### 6.1 上传与文件引用

- `POST /uploads`：multipart 流式写入暂存区，**边写边校验** `MaximumArchiveBytes`（默认 512 MiB），超限即 `archive_too_large`，并删除半成品。
- 上传请求只含一个名为 `file` 的首段，由 `MultipartReader` 直接写入暂存，不使用 `ReadFormAsync` 的额外整包缓冲。此端点的请求上限为归档配置上限加 64 KiB multipart 开销；生产环境反向代理/IIS 的请求大小及超时限制仍需同步配置。
- `POST /file-references` 通过当前用户的文件服务打开所选文件，把内容复制到部署暂存区。已移除直接登记服务器路径的内部接口，清理只涉及副本。
- 上传和文件引用使用同一归属规则，绑定主机、账号、工作区与应用。复制前后核对控制权，复制期间失权则撤销新引用。部署新请求在分配操作前核对归属，后台打开时再检查一次。其他工作区不能打开或移除此副本。已受理请求可按原键和原工作区重取回执，无须再次上传。
- **宿主路径永不进入部署请求或操作记录**：请求只携带引用 ID。

### 6.2 解压安全（`ApplicationArchiveExtractor`）

拒绝：外部条目、链接、路径穿越（含 `.`/`..` 段与绝对路径）、符号链接模式、条目数超 `MaximumArchiveEntries`（默认 20000）、路径深度超 `MaximumPathDepth`（默认 32）、**声明大小**与**观测展开总量**超 `MaximumExpandedBytes`（默认 2 GiB）。

观测总量按实际写出字节累计，不信任 ZIP 中央目录的声明，因此压缩炸弹在展开过程中即被截断。

### 6.3 构建上下文

Core 验证请求并打开当前操作者的暂存归档。所选 Application Deployments 执行程序集通过 `PrepareBuildContextAsync` 完成限额解包、校验 Java、Python 或 .NET 发布文件、写入构建文件及返回启动命令。Core 保留经过验证的启动参数与构建操作回执，并通过既有 Docker 边界提交构建。随附程序集和签名安装包遵循同一入口契约，旧版签名包需按当前契约重新构建和签名。
每次归档构建前，执行程序集重新创建分配的上下文目录。清理或重建失败时返回 `build_failed`，避免把之前构建的文件混入新镜像。归档构建结束后，Core 在锁内把活动目录集合交给执行程序集的 `PruneBuildContexts`，执行程序集保留活动目录及最近修改的 20 个非活动目录。

删除应用时，Core 在同一把锁内传入已删除应用的 ID。执行程序集只清理该应用的非活动构建目录。

只有声明的文件进入构建上下文。目录位于 `build/{applicationId:N}-{operationId:N}`，正在准备或提交 Docker 构建的上下文不参与保留清理。`PublishRoot` 只识别「单一顶层目录」的常见包装形式。**识别出的这层包装目录会被解包（`UnwrapPublishRoot`），使构建上下文根目录与发布根目录是同一个目录**：Docker 引擎拿到的是解压根目录，而各模板生成的 Dockerfile 也都写在这个根目录下、并以「相对上下文」的路径引用载荷（`COPY requirements.txt`、`COPY . /app`）。

若保留包装层，载荷会整体落在 Dockerfile 相对路径的下一级，表现为构建期 `COPY` 失败（`build_failed`），或通配复制成功但载荷深了一层、声明的入口点起不来。凭据与无关宿主文件不进入镜像层。

归档中的 `Dockerfile` 与 `.dockerignore` 均不属于受信任输入：模板覆盖 Dockerfile，并生成自己的无排除 `.dockerignore`，保证已校验的发布文件都会进入 `COPY`。以 .NET 为例，生成的构建步骤还会在切换非 root 用户前执行 `test -f /app/{assembly}.dll`（self-contained 时检查可执行文件），缺少入口文件会在构建阶段失败，而不会生成空镜像后等到就绪超时。

## 7. 发布事务

应用部署和 Git 构建使用 Core 的本机 Docker 写入互斥。日常定义读写不占用引擎。新部署、回滚、启停、重启、删除与重装在检查原请求后、排队前申请执行权。目录安装在分配定义前就要申请，并在提交安装回执前交给后台任务。冲突时返回 409 `application-deployment.resource_conflict`，没有创建排队记录，可在占用解除后重新提交同一请求。已有操作仍按原请求键读取。

[Core 的 Docker CLI](../../RelaxKonOS.Server/Docker/DockerCliEngineService.cs)在启动镜像拉取、归档构建、容器创建、改名和生命周期命令、卷创建和删除前再次申请写入权，覆盖直接调用和恢复清理。已有外层名额仍由协调器持有。读取引擎状态、容器详情与日志不占用名额。Linux 上写命令沿用[子进程握手](../../ServerModules/Shared/LinuxDockerCommand.cs)，宿主配置的可执行文件路径和参数均按独立参数传递。Core 异常退出后，只要 CLI 仍持锁，共享同一 `/dev/shm` 的其他 Core 就无法接管。不能仅凭 CLI 退出推定引擎已完成任务。

独立移除已退役实例留下的数据卷也在此范围内。查询原回执不受影响。新移除请求必须在预留删除回执前取得执行权，直到收到引擎答复并核对卷状态后才释放。

删除前在同一条引擎连接上两次列出全部容器，中间逐个检查详情。无关命名卷的列表项可能含空的 `Source`，其卷名和挂载目标必须与详情一致，详情中的绝对路径还必须与卷清单一致。检查覆盖已停止的容器。引用目标卷、绑定重叠路径、详情缺失源路径、挂载发生变化或清单无法相互核对时拒绝删除。

启动核对可能需要清除未提交的候选容器，或恢复之前的容器。若引擎正由 Git 构建或其他 Core 写入占用，保留原记录及应用写入限制，让宿主继续启动。后台每隔半秒重试申请，取得执行权后按原现场恢复，停服时取消等待。不会把一次冲突记成部署失败。执行权只协调参与该机制的 Core，Linux 上覆盖同一网络命名空间或共享同一个 `/dev/shm` 的进程。详见 [Git 构建执行权](RelaxKonOS.GitClient.md)。

### 7.1 停机替换序列（`ActivateRevisionAsync`）

```
有站点变更时，先核对新旧站点和 Nginx 配置
  → 确保数据卷存在
  → 物化该修订的机密文件（secrets.Materialize）
  → 若上一实例在运行：优雅停止
  → 以「候选」角色与名字创建候选容器（stopped，不自动启动）
  → 启动前将候选容器完整 ID 写入操作台账，保留旧实例绑定
  → 启动候选
  → 有界就绪检查（HTTP 或进程级）
  ── 临界区开始（此后不再提供取消）──
  → 上一容器改名为恢复保留名
  → 候选容器改名为规范名称
  → 有站点变更时，校验并重载 Nginx，提交当前修订、运行绑定和站点记录
  → 删除已保留的上一容器
  → 无站点变更时，提交当前修订和运行绑定
  → 释放退役修订的机密物化文件
```

容器名与卷名：

- 规范容器名 `relaxkonos-ad-{appId[..12]}`，候选用同名 `-cand` 后缀，数据卷 `{容器名}-{卷名}`。
- 名字由应用 ID 派生且**跨修订稳定**，因此「替换」表现为改名而非命名漂移。

### 7.2 失败与恢复

候选启动失败或站点写入明确失败且已恢复时，`RestorePreviousAsync` 删除候选容器，释放候选修订的机密文件，并在上一实例原本运行时重新启动它。站点结果无法确认或激活已经提交后发生故障时保留候选，见[站点切换](#346-版切换站点)。

恢复结果**单独上报**：

- 恢复成功 → `recoveryProblemCode = previous_instance_restored`。
- [恢复失败](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-recovery-1094)时保留原始 problemCode，状态为 Interrupted。普通部署与回滚报告 candidate_unverified 并阻止新写入，宿主启动时重核。保留式重装报告 retained_outcome_unknown，不自动重试。仅在核对原容器 ID 与实际状态后才确认原实例恢复。
- 从未有过上一实例 → 账本绑定清空并记为已恢复。

因此「部分成功」永远不会被呈现为成功，原始错误也永远不会被恢复结果顶替。

### 7.3 回滚

回滚用旧镜像与旧配置引用**重新部署**（走同一条 `ActivateRevisionAsync`），并在触碰任何资源之前验证：

1. 目标修订存在且不是当前版本（否则 `already_active`）。
2. 旧镜像仍存在（`image_not_found`）。
3. 目标修订引用的每个机密版本仍可解封（`secret_version_missing`）。
4. 宿主端口可用（`port_unavailable`）。

删除确认绑定所选应用和定义的完整时间戳。入队前在定义锁内比对，执行前再核对。换应用或版本改变需重新确认。结果不明时使用原键、原时间戳和原卷选项回放，禁止取最新版本代替。删除完成后可按原请求取回已提交的回执。

数据卷默认保留。只有普通应用显式指定 `deleteVolumes=true` 才清理已声明的受管命名卷。停止容器前在本地引擎连接上记录卷身份，清理前复核整个目标集，逐卷检查使用者、创建时间、挂载点、标签和守护进程。只有同一连接收到 204、回读 404 且引擎身份未变化才认定该卷已删除。多卷删除不是原子事务。数据库迁移不因回滚而撤销。

### 7.4 取消

- 取消只在安全边界提供（`Cancellable`）。进入激活/恢复临界区后 `Cancellable = false`，请求取消返回 `not_cancellable`。
- 取消请求只做三件事：记录 `cancel-requested`、把 `Cancellable` 置假、取消工作者的 `CancellationTokenSource`。
- **只有工作者**确认取消并释放资源。已请求取消后 `Reporter` 不再写入任何阶段，因此被取消的操作不会在取消记录之后再获得阶段。
- 取消后清理候选资源，**保留旧版本与数据**。只有候选清理与原状态恢复通过才确认取消。如果恢复失败，操作以 `Interrupted` 结束。普通部署和回滚使用 `application-deployment.candidate_unverified`，保留模板重装使用 `application-deployment.retained_outcome_unknown`。处于待核对状态的操作继续阻止后续写入。[第 530 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-cancel-530)核对了独立 Docker 引擎中保留模板的两条取消路径与重启后的操作记录。

### 7.5 启动核对与恢复

`ApplicationDeploymentCoordinator` 是 `IHostedService`。启动时扫描活动操作：

| 记录的持久状态 | 结论 |
| --- | --- |
| `Queued` | 进程在工作者启动前即终止 → **无副作用**，记为 `Interrupted`，无恢复码。 |
| `Running` | 交给 `RecoverAsync`：删除候选容器、释放中断修订的机密物化文件；规范容器仍在则按期望状态重启并重新绑定，否则清空绑定并报 `orphaned_resources`。 |
| 有受管 Compose 派发意图 | 以原应用实例 ID、原应用操作 ID、计划摘要和秘密版本引用查 Docker 账本。若找到底层回执，保存原 Docker 操作 ID。业务结果待核验期间，应用回执保留 `managed_compose_outcome_unknown` 并阻止写入。缺失回执也保留门禁，恢复不重派，也不执行单容器清理。 |

底层回执已成功时，恢复用原目标修订核对所有服务的 Engine 镜像 ID、归属、网络、数据卷、端口及 Web 就绪，再提交原修订。验收开关默认关闭，只有已保存目录安装回执的工作者才可派发双服务安装。当前实现与实机证据见[容器应用平台进度](../platform/RelaxKonOS.ContainerApplications.Design.md)。

**半途的部署永不重放。** 结论不确定即标为 `Interrupted`，禁止盲目重复发布。

确定性拒绝（域/策略不允许）映射为 `Failed` 而非 `Unknown`；只有**结果丢失**才是 `Unknown` 且禁止重放。

## 8. 机密与配置

### 8.1 存储

`ApplicationDeploymentSecretStore` 用 ASP.NET Core DataProtection（purpose `RelaxKonOS.ApplicationDeployments.Secrets.v1`）加密；持久文件中只有密文。每个应用、名称组合保留最近三个版本以及当前定义、保留修订和保留回执引用的所有版本。可选的 `ApplicationDeployments:SecretDirectory` 将 `secrets.json` 与 `mounts/` 放在独立目录，其他台账仍使用部署根。

`ApplicationConfigRecord` 只在账本里保存 `SecretVersion`，**绝不保存值**。

### 8.2 投递（本设计的关键决定）

机密以**服务端物化的只读文件**投递，而不是环境变量值，也不是「每修订一个机密卷」：

- 激活前 `Materialize(appId, revisionId, configuration)` 只把**声明的**机密条目写成文件，目录为 `mounts/{appId}/{revisionId}/`，在类 Unix 上以 owner-only（目录 0700、文件 0600）创建。
- 容器创建时以 `{目录}:/run/relaxkonos/secrets:ro` 只读挂载，且**仅当该修订确实声明了机密条目时才添加挂载**。
- 环境注入 `{NAME}_FILE=/run/relaxkonos/secrets/{NAME}` 指针，而非值。

收益：机密正文不进入容器创建请求、不进入进程列表、不进入 `docker inspect` 结果。每修订一个目录使回滚目标在被淘汰前始终可读；激活成功后 `ReleaseMaterialized(退役修订)` 只删除那一个目录，绝不触碰其他修订。

### 8.3 配置校验

- 名称须匹配环境变量命名规则。
- 非机密值 ≤ 4096 且**不含控制字符**（控制字符可让值突破环境变量列表边界）。
- 更新时允许只提交既有 `secretVersion`（表单直接显示已保存的值），也允许提交新值以轮换；创建时**必须**提供值。

## 9. 受管资源、所有权与漂移

### 9.1 标签

每个受管容器与受管命名卷都带：

```
relaxkonos.managed=true
relaxkonos.owner=application-deployment
relaxkonos.application-id={appId}
relaxkonos.application={name}
relaxkonos.revision-id={revisionId}
relaxkonos.revision={number}
relaxkonos.operation-id={operationId}
relaxkonos.role={workload|candidate}
```

`IsManaged(labels)` 是所有权判定的唯一依据：`managed == true` **且** `owner == application-deployment`。
在执行删除、启停或卷清理前，还必须验证 `relaxkonos.application-id` 等于目标应用 ID；确定性资源名仅用于发现，不能作为归属证明。

### 9.2 漂移

`ApplicationDto.actualState` 由**真实容器**推导，而不是账本：

- 引擎不可达 → `Unknown`（不可达不是「已停止」，不得伪装）。
- 容器 `running` → `Running`；`restarting` → `Starting`；`created`/`paused` → `Stopped`；`exited` 且期望运行 → `Failed`；`dead`/`removing` → `Failed`。
- 容器不存在且从未部署 → `Unknown`；期望运行却不存在 → `Missing`；否则 `Stopped`。

`driftProblemCode`：

- 引擎不可达 → `null`（观测未知不等于漂移）。
- 期望运行但容器缺失 → `drift_container_missing`。
- 名称匹配但标签不属于本应用 → `drift_unowned_resource`（**不自动接管无标签资源**）。
- 容器状态与记录意图不一致 → `drift_container_externally_modified`。

**因操作者要求而停止的容器不是漂移**，因此期望状态参与比较。

列表页只做**一次**容器列举（避免 N 次调用），按确定性名称匹配，`ownedByUs` 取真；详情页额外 inspect 校验所有权标签——名称冲突正是在那里暴露。该折衷在代码注释与本节中明确记录。

### 9.3 清理边界

普通部署删除只允许移除已绑定的当前容器。名称前缀只用于发现候选项，须复核清单、详情和归属标签。发现同一应用还有其他受管容器时拒绝删除。卷按当前定义与历史修订中的声明逐项核对，默认保留。复用、接回和清理普通应用卷均要求八个创建标签完整。单凭资源前缀或应用 ID 无法证明卷的创建来源。

删除前必须 Engine 可达，否则记录会被删掉而容器继续以未跟踪的孤儿身份运行。

## 10. 可选反向代理集成

`IApplicationDeploymentProxyIntegration` 通过 Nginx 管理器操作明确指定的站点。没有已发布的路由且修订未选站点时无需 Web Server。

- `PrepareAsync` 在停止原容器前确认原站点、目标站点、配置文件和修订。
- `PublishAsync` 在候选就绪并获得规范名称后应用路由，持有站点发布锁直至应用目录提交。
- `WithDetachedRouteAsync` 在删除应用时核对和解除绑定。

宿主代理通过**回环地址映射端口**访问容器；容器内 localhost 不等于宿主 localhost，因此健康检查与代理上游都指向 `127.0.0.1:{hostPort}`。

### 346 版切换站点

普通应用部署或回滚时，修订可以选择原 Nginx 实例中的另一个已登记站点，也可以清空站点选择。目标已有静态目录、根路由、其他应用绑定、重复监听域名，或原站点版本与发布记录不符时拒绝切换。切换前先检查整个配置，候选就绪后在同一发布锁内再核对修订。容器仍采用停机替换，期间可能短暂断流。

切换只改变新旧站点的根路由。原站点的其他路径保留，无静态内容时根路径返回 404。先保留配置文件副本，再检查新配置并请求一次重载。确认发布后一起写入两个站点的登记记录，核对文件和登记内容后提交应用目录，最后清理备份和旧容器。回滚使用历史修订的站点和端口，保留草稿。草稿与当前发布目标不一致时，需要核实并更新草稿后再发布网站。[带站点的部署描述符](RelaxKonOS.BackupRecovery.Contract.md#接回已有站点关联)可以同时保留原站点的运行修订和另一个站点的草稿。

遇到明确失败时检查待恢复文件和副本，恢复原配置及登记内容，必要时请求补偿重载。若无法确认重载或恢复结果，或目录提交后清理失败，保留候选并记录 `candidate_unverified`。Core 重启后，已提交的带站点候选须是唯一的原应用容器、运行中且绑定和站点配置核对通过，才能认定激活已完成。遇到未知结果须检查原操作、容器、配置副本、登记内容及实际流量。跨 Nginx 实例的切换尚未支持。使用受管 HTTPS 站点时还会在准备切换和提交期间核对[证书版本和实际文件](RelaxKonOS.CertificateManager.md#348-版受管证书的稳定文件)。

### 344 版站点解绑

应用发布成功时，`catalog.json` 中的 `publishedRoute` 与当前修订、容器绑定一起提交。网站发布和引导证书绑定也记录实际实例 ID、站点 ID、回环端口、含更新时间的站点摘要及移除根路由后的预期内容摘要。仅填写站点 ID 的草稿没有解绑权限。旧目录若有站点实例绑定但缺少这项证据，无法直接加载。升级前应保存原安装全套数据及可重建的定义，旧的带站点描述符不能在当前版本中接回。

修改草稿不会改变已发布的端口和路由归属。同一实例下可以[切换站点](#346-版切换站点)。删除时只使用上次发布记录，先核对原实例、站点配置和 Nginx 实际文件。缺少原站点、站点版本变化、其他应用已绑定或配置不一致时拒绝删除。应用定义、秘密及容器仍保留。

服务在 Nginx 发布锁内复核配置修订，记录即将写入的站点版本，再移除唯一指向原回环端口的 `/`。保留站点、证书及其他路由。移除最后一条路由后，无静态根的站点使用 Nginx 的 404 响应。普通站点编辑仍要求内容。校验或重载失败时阻止后续容器和卷清理。

解绑后再次核对站点版本、剩余内容和配置文件，持有发布锁直到应用清理结束。在解绑已提交、应用仍存在时中断，先查原操作，再按实际状态决定是否用新键继续删除。只有站点版本和预期内容都匹配时才能跳过重复解绑。发生部分写入或结果无法确认时请保留现场核查。删除中断不会自动恢复对外路由。

### 网站发布账本

发布、回执、清理与恢复使用公共发布观察授权。账号、工作区、应用和主机共同确定回执归属，同一所有者换设备后仍可使用原幂等键重取回执。应用历史、站点时间线和应用时间线先按发起人过滤再截取条数。跨所有者查询、恢复和清理返回 404。发布冲突与停用检查仍覆盖所有任务。

`data/website-publications.json` 仅保存由 ASP.NET Core Data Protection 保护的整份发布账本密文，使用主机密钥环和账本绝对路径区分用途。更换服务身份、丢失密钥或改变路径可能导致无法读取。旧明文、错误密钥、损坏数据均阻止写入及模块停用，不自动清空或降级。恢复前应保留原路径、密钥环、服务身份和账本。该文件用于本机恢复，不能替代应用定义、证书和数据卷的独立备份。

### 345 版网站发布与恢复冲突检查

网站发布依据已发布的站点记录核对实例、站点和回环端口。有当前修订时还核对容器端口、主机端口和绑定地址。草稿改变这些端口或已发布的站点，或目录已记录解绑版本时，新发布返回 HTTP 409 和 `website.recheck_required`。查询原操作和使用原键重试仍可得到原回执。其他应用的描述符也不能接管原站点或端口。

网站发布发现登记站点与已发布记录不一致时，操作在证书处理前失败。等待证书期间若应用记录变化，写站点前会中止。站点写入后再次核对应用记录，避免覆盖新草稿。若在此期间原站点已被替换且补偿无法确认，请核对原回执、站点和实际流量，冲突发布仍受阻。

## 11. 并发、幂等与取消

### 11.1 幂等

独立实例销毁使用已签发的计划号去重。其余变更动作要求 `Idempotency-Key` 头，1–128 个可打印 ASCII 字符，否则 `idempotency_required`（400）。

- 键按 `Reference(actorReference + "\n" + key)` 归一到**操作者范围**，因此两个操作者用同一个字面键不会互相冲突。
- 请求指纹是对**类型化请求**做的 SHA-256 归一（`Fingerprint`），不是对原始客户端 JSON。
- 同键同请求 → 返回既有操作（`created = false`），不重复副作用。
- 同键**不同**请求 → `idempotency_conflict`。

创建、更新、普通定义恢复和独立描述符接回在提交定义时同时保存请求身份和脱敏快照。写入按提交先后保留最近 500 条，同键回放不会延长保留期。初始快照中的实际状态为 `Unknown`，观察成功后只补充运行状态和漂移码，原定义和修订引用保持不变。创建和更新回执引用的秘密版本在后续轮换时保留。应用删除仍按删除策略处理秘密。

[普通应用删除](#343-版普通应用删除)后，当前有管理权限的原操作者可在操作台账保留期内用原键和原请求取回同一操作。服务端先核对回执，再查定义。同键修改目标、确认状态或删卷选择返回 409。删除已完成且定义已移除后，新键返回 404。删除指纹包含确认状态，旧版删除请求不能沿用原指纹重放。

模板安装先随应用写入请求身份，原部署操作登记后再补操作回执。单容器及受管 Compose 任务均等操作回执写入后才开始派发。若补写前中断，原键重试只能关联原应用、原操作者、原幂等键和请求指纹均匹配的既有操作。缺少原操作时返回 409，保留目录供核对，不重新发起部署。操作执行结果仍由操作台账记录。

### 11.2 资源锁

每次操作声明资源集 `application-deployment:{appId:D}`，存储侧取 SHA-256 后按序存放。

- 同一应用的活动操作互斥 → `resource_conflict`。
- **不同应用可安全并行**（锁集不相交）。

### 11.3 并发上限

`MaximumConcurrentOperations`（默认 4）在**写入操作记录之前**判定：超限即 `resource_conflict`，避免留下一条永远不会被执行的 `Queued` 记录。

### 11.4 客户端断开

操作由后台工作者执行，与 HTTP 请求生命周期无关：**客户端断开不终止任务**。重连后通过 `GET /operations/{id}` 或 `GET /operations/active` 恢复观察。实时事件（若引入）只作通知，持久记录才是权威来源。

## 12. 客户端形态与信息架构

### 12.1 形态决定

客户端形态为**独立内置应用**：`Client/RelaxKonOS.Client/Apps/ApplicationDeployments/`，与既有 Docker 管理器分离。

理由：Docker 管理器是**底层资源**视图（容器/镜像/网络/卷），应用部署是**意图**视图（定义/修订/操作/日志）。把两者塞进同一个内置应用会让底部导航同时承担两种心智模型，并让「应用」的授权范围与 Docker 的授权范围纠缠。分离后：

- 导航、授权（`server.application-deployments.read/manage`）、本地化命名空间各自独立。
- 两者共享 Server 的 Docker 边界，但不共享 UI 状态。

### 12.2 向导

```
部署来源 → 模板/版本 → 程序入口 → 端口/配置/数据卷/资源
        → 可选域名与证书 → 部署预览 → 操作进度
```

向导只提交**定义**（`POST /applications`），随后单独提交**部署**（`POST /applications/{id}/deploy`，带幂等键与 `confirmed`），两者职责分明，重试语义清晰。

### 12.3 工作区与详情页

工作区是**列表 + 详情**两栏：左侧列出全部应用（观测状态点、名称、状态 · 来源 · 当前版本、漂移摘要），顶部是"新建部署"与计数；右侧是选中应用的详情。窗口窄于 900 像素时两栏改为两页——打开在列表页，选中应用自动进入详情页，详情页左上的"全部应用"返回列表且不丢选中。页脚状态栏承载加载/操作结果与"忙"指示，错误另外在详情页顶部以提示带呈现，因此刷新失败不会只留一句状态文字。

详情页的阅读顺序固定为：身份（名称、来源与版本、状态药丸）→ 提示带（被拒的操作、漂移）→ 事实面板（访问地址与容器端口、就绪判定、容器名、当前版本、期望状态、域名）→ 动作 → 版本／操作／日志页签。

- 动作只提供与观测量相符的生命周期按钮（运行中给重启与停止，未运行给启动），首次发布前不给生命周期动作；存在进行中的操作、载入中或忙碌时所有写入整体禁用。删除是唯一留在"⋯"溢出菜单里的破坏性动作。
- **回滚在版本页签底部**：选中非当前版本即命名目标并启用回滚，选中当前版本改为"这是当前正在运行的版本"并隐藏按钮；没有选中时给一句如何回滚的说明。
- 操作页签按记录的终态用成功／失败／进行中三色药丸区分，失败行同时给出问题码文案与（若有）恢复结果，并可展开该步骤的原始输出。
- 版本行给程序入口、环境变量、数据卷加字段标签，空字段不渲染空行。
- 读取失败时不回滚已加载的内容：列表、版本与操作保留在屏幕上，失败在提示带与状态栏同时说明。

错误使用稳定问题码 + 三语本地化（en-US / zh-CN / ja-JP），本地化键空间 `application-deployment.*`，其中问题码键为 `application-deployment.problem.*`。客户端**不显示 Docker 原始命令文本**。

界面回归由 `Tests/Client/RelaxKonOS.WindowPreviews.Tests` 的 `--deployments-only` 检查覆盖（三语、窄窗口两页、空服务器、运行中操作、读取被拒、深色外观），截图输出到 `preview-qa/application-deployments/`。

> 客户端实现状态见进度文档 I11；本地化键见 §12.4。

### 12.4 本地化键

| 文件 | 新增内容 |
| --- | --- |
| `Localization/{culture}/application_deployment.json` | 应用全部界面文本 + `application-deployment.problem.*` 问题码文案 |
| `Localization/{culture}/application.json` | `application.relaxkonos.application-deployments.display_name` / `.description` |
| `Localization/{culture}/permission.json` | `permission.server.application-deployments.read.*` / `.manage.*` |

`Tools/verify-localization.py` 要求三语言**键完全对齐**，因此新增键必须在三种语言同时补齐。

## 13. 安全、权限与审计

- **无特权容器**：不提供特权模式，不挂载 Docker socket。`DockerContainerCreateRequest` 的受管路径不接受这些选项。
- **非 root 模板默认**：生成的 Dockerfile 创建并切换到非 root 用户；数据目录权限在模板内验证。
- **资源上限**：`DockerContainerResourceOptions` 在创建时设置 CPU / 内存 / PID 上限，null 表示**模板默认**，绝不被解释为「无限制」。
- **日志轮转**：默认 `json-file`，`max-size=10m`、`max-file=3`；允许的日志驱动是闭集（`json-file`、`local`、`journald`、`syslog`、`none`）。
- **重启策略**：`unless-stopped`。
- **结构化参数**：一切 Docker 调用传结构化参数，**不拼接 shell 命令**；容器入口与参数用数组表达并按模板校验。
- **日志脱敏与长度限制**：应用日志行经 `ApplicationDeploymentLogSanitizer`（复用 Mihomo 域的 `ProxyLogSanitizer`，上限 512 字符）处理后返回；tail 被限在 1–1000。
- **审计**：记录操作者引用、目标应用、操作类型、结果、operation ID 与资源锁；**不保存凭据与原始构建输出**。操作者以 SHA-256 引用形式存储，不回传明文标识。
- **授权范围**：读日志、取消任务、访问上传引用都检查资源权限；应用管理**不能绕开 Docker 高权限边界**（LinuxUser 不开放此入口）。

## 14. 实施顺序与映射

| 阶段 | 交付内容 | 对应实施项 | 本次状态 |
| --- | --- | --- | --- |
| M1 | Protocol、权限、模型、持久化与操作状态机 | I01–I04 | 已实现待验证 |
| M2 | 镜像部署、资源归属与恢复 | I05、I06（Compose 部分未实现） | 已实现待验证 / 部分缺口 |
| M3 | 受限上传、Java/.NET/Python 模板 | I07–I09 | 已实现待验证 |
| M4 | 客户端向导、日志、版本操作、可选站点 | I10、I11 | I10 已实现待验证；I11 见进度文档 |
| M5 | 平台验收、帮助文档、Goal 收口 | I12 | 文档收口进行中；**平台验收未执行** |

### 14.1 服务端文件落点

| 文件 | 职责 |
| --- | --- |
| `ApplicationDeploymentEnums.cs` / `ApplicationDeploymentContracts.cs` / `ApplicationDeploymentOperationContracts.cs` / `ApplicationDeploymentApiRoutes.cs` / `ApplicationDeploymentProblemCodes.cs` / `ApplicationDeploymentRequests.cs` | 协议冻结 |
| `ApplicationDeploymentModels.cs` | 领域记录、账本模型、模板接口、选项 |
| `ApplicationDeploymentValidation.cs` | 命名、校验、标签、容器/卷/镜像名派生 |
| `ApplicationDeploymentCatalogStore.cs` | 应用与修订账本（原子提交、有界修订） |
| `ApplicationDeploymentSecretStore.cs` | 机密密文存储 + 物化/释放 |
| `ApplicationDeploymentOperationStore.cs` | 操作账本 + 审计（幂等、资源锁、有界） |
| `ApplicationArchiveSafety.cs` | 安全解压 |
| `ApplicationDeploymentStagingStore.cs` | 受限暂存与文件引用 |
| `ApplicationTemplates.cs` | 四个模板与模板目录 |
| `ApplicationDeploymentRuntime.cs` | 唯一把计划变成真实 Docker 资源的边界 |
| `ApplicationDeploymentProxyIntegration.cs` | 可选反向代理应用/回退/摘除 |
| `ApplicationDeploymentMapper.cs` | 记录 → DTO 投影（机密值的唯一出口把关） |
| `ApplicationDeploymentManager.cs` | 定义 CRUD、修订/操作/日志读取、观测视图 |
| `ApplicationDeploymentService.cs` | 发布/回滚/生命周期/删除编排 |
| `ApplicationDeploymentCoordinator.cs` | 操作生命周期、幂等、并发、取消、启动核对 |
| `Endpoints/ApplicationDeploymentEndpoints.cs` | HTTP 表面 |

分层方向是单向的：`Endpoints → Coordinator → Service → {Runtime, Stores, Templates}`；`Manager` 只读与定义写入，从不启动工作负载。

## 15. 验证策略与边界

编译与受控单元/契约测试验证对应的实现行为；真实 Docker、平台授权、恢复和端到端交互须单独验收，不能由接口存在或构建通过推定。当前已有 HTTP/传输层专项以及隔离 .NET 镜像构建和启动证据，详见 §19；完整场景和环境记录见 §17–18。

仍需验证：

- 真实 Engine 的完整拉取、构建、激活、取消、回滚、日志及故障矩阵。
- 无宿主 Java/.NET/Python 工具链的隔离 Linux 宿主全流程。
- DataProtection 跨进程重启解封与密钥环持久化。
- 反向代理站点写入、校验失败回退及客户端向导完整交互。
- 声明的 `linux/amd64`、`linux/arm64`、`linux/arm` 平台矩阵。

## 16. 后续项

- Compose 输入部署（§1.3 缺口）。
- 磁盘容量预检（`disk_full` 已定义但当前仅由 Engine 错误映射，未主动探测）。
- `drift_image_missing` / `drift_volume_missing` 的主动核对（问题码已定义，当前由列表/详情观测路径覆盖容器漂移）。
- 完整平台验收与帮助文档、用户文档入口。

## 17. 验证矩阵

以下保留 T01–T15 稳定编号。2026-09-19 的完整场景矩阵未执行；2026-09-20 已有部分 HTTP/传输层专项与隔离 .NET 镜像证据（见 §19），不能继续笼统声称全部没有测试，也不等于整组通过。每行是一组验收场景，不代表一个测试方法；拆分后须保留原 ID 与子用例关联。

| ID | 层级 | 场景与预期 | 编写状态 | 执行状态 | 证据 |
| --- | --- | --- | --- | --- | --- |
| T01 | 单元/契约 | DTO 往返、未知字段、非法入口/端口/资源/引用拒绝，全部调用方使用新契约 | 完整覆盖待补 | 完整场景未验收 | — |
| T02 | 单元/存储 | 版本不可变、状态原子写入、损坏账本明确失败、密钥正文不落账本 | 完整覆盖待补 | 完整场景未验收 | — |
| T03 | 集成 | 幂等重试只创建一次，同键异请求冲突，同应用变更互斥、跨应用安全并行 | 完整覆盖待补 | 完整场景未验收 | — |
| T04 | Engine 集成 | 镜像部署成功；认证失败、断网、镜像不存在、OS/架构不匹配明确失败；固定镜像身份 | 完整覆盖待补 | 完整场景未验收 | — |
| T05 | 单元/集成 | 越界路径、链接、解压炸弹、超限、过期/跨身份文件引用拒绝；暂存清理不伤其他资源 | 完整覆盖待补 | 完整场景未验收 | — |
| T06 | Engine 集成 | Java JAR、.NET Web/Worker 发布包运行；错误入口与不匹配运行时诊断；不调用宿主工具链 | 完整覆盖待补 | 完整场景未验收 | — |
| T07 | Engine 集成 | Python Web/Worker 构建运行；锁定依赖、安装失败与入口失败；重启不再安装依赖 | 完整覆盖待补 | 完整场景未验收 | — |
| T08 | Engine 集成 | 就绪成功/超时/崩溃；失败发布不激活；回滚恢复旧版本及配置，数据卷保留 | 完整覆盖待补 | 完整场景未验收 | — |
| T09 | 故障注入 | 拉取/构建/创建/激活阶段取消、断客户端和重启 Server；不重复副作用、不残留永远 Running | 完整覆盖待补 | 完整场景未验收 | — |
| T10 | 安全集成 | 越权查询/日志/取消拒绝；密钥和凭据脱敏；无特权或 socket 注入；构建上下文不泄露宿主文件 | 完整覆盖待补 | 完整场景未验收 | — |
| T11 | Engine 集成 | 资源限制、日志轮转、宿主重启恢复；识别外部修改/删除，清理仅处理本应用受管资源 | 完整覆盖待补 | 完整场景未验收 | — |
| T12 | 站点集成 | 无代理可部署；回环端口/容器网络正确；证书绑定；代理校验或重载失败恢复旧配置 | 完整覆盖待补 | 完整场景未验收 | — |
| T13 | 客户端 E2E | 四种来源向导、错误展示、任务重连、日志和回滚；三语完整；真实进度与未知进度区分 | 完整覆盖待补 | 完整场景未验收 | — |
| T14 | 平台验收 | 无应用工具链的 Linux 宿主完成镜像、Java、.NET、Python 全流程；记录实际平台版本 | 完整覆盖待补 | 完整场景未验收 | — |
| T15 | 故障/运维验收 | 磁盘不足、端口冲突、Daemon 不可用、旧镜像/密钥缺失和恢复失败可诊断；卸载保留数据 | 完整覆盖待补 | 完整场景未验收 | — |

## 18. 环境与验证记录

环境 ID 应记录 OS/架构、Docker Engine/Compose、Server/Client 提交与测试 SDK 版本、宿主应用工具链存在情况。记录环境信息时不得附带凭据。

| 环境 ID | 平台与版本 | 用途 | 可用性 | 备注 |
| --- | --- | --- | --- | --- |
| E01 | 历史开发工作区（Windows，win32 宿主），.NET SDK 10.0.400 | 构建与静态校验 | 可用 | 仅用于编译与本地化校验；**不推定 Docker 可用** |
| E02 | 隔离 Linux 宿主，发行版/架构待登记 | 真实 Engine 与无宿主工具链验收 | 待准备 | T04–T12、T14、T15 必需；完整平台矩阵尚未登记验收环境 |

| 日期 | 运行 ID | 提交/变更 | 环境 | 测试 ID/命令 | 结果 | 证据位置/后续动作 |
| --- | --- | --- | --- | --- | --- | --- |
| 2026-09-19 | — | 设计与验证记录初始化 | — | 无产品测试 | 未执行 | 历史设计记录；文档检查不计功能验收 |
| 2026-09-19 | B01 | 协议冻结 + Server 领域层与端点实现 | E01 | `dotnet build RelaxKonOS.Server/RelaxKonOS.Server.csproj -c Debug -p:UseSharedCompilation=false` | 通过（0 警告 0 错误） | 编译通过不等于验收；仅证明可构建 |
| 2026-09-19 | B02 | 客户端内置应用实现 | E01 | `dotnet build Client/RelaxKonOS.Client/RelaxKonOS.Client.csproj -c Debug -p:UseSharedCompilation=false` | 通过（0 警告 0 错误） | 同上；运行期行为未验证 |
| 2026-09-19 | B03 | 三语本地化新增 | E01 | `python Tools/verify-localization.py` | 通过（3238 键全语言一致） | 仅证明键一致性，不证明界面文本正确性 |
| 2026-09-19 | B04 | 全解决方案构建 | E01 | `dotnet build RelaxKonOS.sln -c Debug -p:UseSharedCompilation=false` | 通过（0 警告 0 错误） | 同上 |
| 2026-09-19 | — | T01–T15 | E02 缺失 | 见测试矩阵 | 全部跳过 | 跳过原因：当前环境无 Docker；不计通过 |
| 2026-09-20 | B05 | 修正集合路由：服务端改用相对常量 `ApplicationsPattern`（`ApplicationDeploymentEndpoints.cs`）、协议新增该常量并登记命名约定（`RelaxKonOS.Protocol.md` §5） | E01 | `dotnet build RelaxKonOS.Server/RelaxKonOS.Server.csproj -c Debug -p:UseSharedCompilation=false`；再以临时程序调用 `MapApplicationDeploymentEndpoints()` 枚举真实路由表 | 通过（0 错误 / 2 条既有 CA1416 警告；枚举出的 19 条路由与 Design §3.1 及客户端常量逐条一致，`GET/POST /api/v1.0/application-deployments/applications` 不再带重复前缀） | 路由表输出见本行说明；不证明运行期行为（无 Docker），仅证明路径注册正确 |

每次测试运行补充：实际命令或手工步骤、预期与实际、通过/失败/跳过数、退出码（适用时）、脱敏日志或报告路径。只写“测试通过”不构成证据。

## 19. 专项验证与实现修正

- 2026-09-20：修复 .NET Web/Worker 发布包的单一包装目录未成为 Docker 构建根目录的问题。保留的真实上下文显示 DLL 位于 `relaxkonos-ad-dotnet-web/DotNetWebDemo.dll`，旧服务生成的入口却是 `/app/DotNetWebDemo.dll`；实际故障镜像内确认存在 .NET/ASP.NET Core 10.0.12，故“No SDKs were found”只是 dotnet 找不到目标后附带的 SDK 分支提示，并非运行时缺失。部署在生成 Dockerfile 前解包唯一包装目录（Linux/Windows 分别使用正确的文件/目录移动 API）；模板同时覆盖不受信任的 `.dockerignore`，并在构建时断言入口文件已复制。候选容器若已退出则立即读取并持久化/实时推送最近 200 行日志，返回 `health_check_failed`，不再误报 `health_check_timeout`。专项回归已复现包装目录和排除型 `.dockerignore` 并通过；再以故障部署保留的真实 `DotNetWebDemo` 发布文件构建和启动隔离镜像，容器保持 Running 且监听 `0.0.0.0:8080`。验证容器、镜像和临时上下文均已清理。
- 2026-09-20：新增 SignalR 实时部署日志及本地归档上传字节/百分比/速率/取消 UI；客户端和服务端直接流式传输，禁用上传正文诊断缓冲，服务端显式按配置限制大小。专项命令 `dotnet run --project Tests/Server/RelaxKonOS.Server.Tests/RelaxKonOS.Server.Tests.csproj -p:OutputPath=D:/RelaxKon/RelaxKonOS/artifacts/deployment-progress-tests/ -- --deployment-progress-only` 已通过：32 MiB+123 字节真实 HTTP 上传及内容完整性、单调字节进度、传输中取消、配置超限与错误 multipart 拒绝、增量 Docker 输出读取、SignalR 权限拒绝/实时推送/脱敏/断线补回 300 行。首次测试因测试宿主遗漏 DI 注册失败，补齐后通过；补充超限测试发现提前拒绝可能重置上传连接，生产客户端和测试均启用 `Expect: 100-continue` 后重跑通过。Client 构建通过（0 警告/0 错误），Server 构建通过（既有平台兼容性警告）。这些是 T05/T09/T10/T13 的部分 HTTP/传输层证据，不等同于完整测试矩阵通过；真实 Docker 镜像拉取/构建及桌面视觉端到端仍未执行。
- 2026-09-19：修正静态审查发现的发布语义：.NET `runtimeOptions` 解析、修订快照回滚、候选接管时的旧实例恢复保留、容器/卷精确所有权标签校验、阶段取消与饱和时的幂等重试；Python 要求锁定依赖。真实 Docker 验收仍未执行。
- 2026-09-20：修正集合路由重复前缀：`ApplicationDeploymentEndpoints` 的集合读/写端点改用相对常量 `ApplicationsPattern`（新增于 `ApplicationDeploymentApiRoutes`），消除 `MapGroup` 前缀重复导致的恒 404；在 `RelaxKonOS.Protocol.md` §5 与设计文档 §3.1 补充"绝对常量仅客户端、`MapGroup` 内只用 `*Pattern`"的约定与本次实例；记录验证 B05。运行期行为与 Docker 验收仍未验证。

列表、应用详情与修订读取均禁止缓存，读取运行状态后复核当前管理权限。仅有读取权限时，普通配置保留原值，秘密项保留名称、标志和版本，`value` 为 `null`。控制端可读取秘密正文并在编辑器回填。定义创建、更新、模板安装及两种恢复在取得写入队列执行权后检查当前控制权。模板安装还在预检后复核。已提交的操作可以继续完成，返回结果前若控制权已转移，原会话收到 403。新控制端应先检查当前定义，再用同一账号、原键和原请求查询结果。创建和更新只在最终授权通过后读取回执引用的秘密版本。定义写入响应禁止缓存。

创建失败且尚未写入目录时，清理该次创建暂存的秘密。创建或更新已提交后，Docker 状态查询被取消时仍保留定义、秘密引用和幂等回执，回执中的实际状态为 `Unknown`。重连后用原键和原请求重试，另行刷新详情取得当前运行状态。目录与脱敏回执在同一次原子替换中写入，见[幂等](#111-幂等)。

更新定义的幂等键绑定调用者、应用 ID 和完整请求体。换应用或改变草稿后沿用原键返回 409。持久回执只含秘密版本引用。创建与更新的同键回放按原版本取值，独立描述符恢复及其回放始终隐藏秘密值。日志、审计和定义备份不记录秘密正文。提交相同值和相同秘密版本保留该版本，修改值才轮换。

网站发布在站点应用成功后，停机仍等待应用目录关联或原有补偿完成。恢复按原 operationId 记录 Interrupted，同键请求返回原回执。验收范围见边界设计 §50。

应用记录删除后，发布请求仍可用原身份和幂等键获取既有回执。对已删除应用发起新的发布会返回 404。

网站发布在等待实际 HTTPS 验证响应期间持有工作租约。停机排空验证请求后，原活动回执留待恢复；同键重试复用原回执。回环 TLS 验收范围见边界设计 §50。

如果站点应用后的目录关联失败且补偿无法确认，原发布回执会保留待核对责任。同一应用或同一 WebServer 和域名的冲突发布会被拒绝，原键仍可查询原回执。

站点配置阶段中断时，原发布回执会标记站点结果待核对，并阻止冲突发布。同键请求仍返回原回执。

## 平台清空时的部署目录

Core 复核默认 Server 数据根下的 `application-deployments` 目录和[已登记的自定义目录](#自定义根与平台清空)，包括切换配置后留下的旧秘密目录。只要存在任意目录项，包括目录台账、秘密文件、暂存文件和构建目录，`application-deployments.state` 即阻止平台清空。检查只核对目录身份和是否有内容，不解析文件。空目录被替换会改变清空修订。保留数据卸载仍可使用。检查范围限于平台数据根内，预检不删除容器、卷或部署记录。
