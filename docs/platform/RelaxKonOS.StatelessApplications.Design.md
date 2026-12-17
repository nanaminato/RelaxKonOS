# 内置应用无状态化与独立运行规范

本文定义 RelaxKonOS 内置应用的无状态化边界、公共观察与写入模型、各领域原生资源管理规则、持续任务交接与独立加密恢复，以及五维卸载解耦规范。

---

## 1. 核心原则与状态分类

### 1.1 架构原则

- **宿主实际资源为权威来源**：内置应用日常管理直接建立在宿主原生 API、服务定义、真实配置文件与容器引擎之上。全新安装 RelaxKonOS 并重新完成认证与授权后，无需导入旧平台数据库即可发现并管理权限范围内的既有资源。
- **目录生命周期隔离**：平台程序、平台数据、可重建缓存、组件维护记录、独立业务数据分别声明根目录，严禁嵌套在会被另一生命周期递归清理的目录内；清理前核验真实路径、符号链接/Junction、挂载边界与共享引用。
- **只读零副作用**：所有观察/发现操作严格只读，不触发安装、自动登记、重写配置、接管归属、补建密钥、启动服务或自动恢复任务。
- **发现、编辑、维护三权分离**：能否发现资源、能否安全修改字段、能否卸载或自动清理软件由不同证据独立判定，互不推导；外部资源无需纳入安装管理即可按权限操作，来源未知禁止自动认领。

```mermaid
flowchart LR
    subgraph Host["宿主权威事实层"]
        Native["原生服务 / 配置文件 / 系统 API"]
        Containers["容器引擎 / 运行时"]
        BizData["独立业务数据与恢复密钥"]
    end

    subgraph Platform["RelaxKonOS 平台层"]
        Obs["ObservationScope\n(只读发现 / 零副作用)"]
        Write["条件写入与评审执行器\n(修订校验 / 独立恢复日志)"]
        PlatformState["平台自身状态\n(偏好 / 身份 / 安装台账)"]
    end

    Host -- "实时观察 (Complete / Partial / Unavailable)" --> Obs
    Write -- "原生校验 + 原子替换 + 探测" --> Host
    PlatformState -. "清空平台数据不影响宿主与业务" .-> Host
```

### 1.2 应用状态四类划分

| 类别 | 覆盖应用（30 个官方入口） | 权威来源与无状态规则 |
| --- | --- | --- |
| **A. 核心功能无状态（8）** | ImageViewer, Notepad, CodeEditor, Explorer, SshFiles, TaskManager, Terminal, PortForwarding | 新会话无需旧应用数据即可操作原资源；缓存/窗口/PTY 可丢弃。文件编辑走原字节 SHA-256 条件写入（冲突 `409`）；TaskManager 绑定 `PID + ExpectedStartTime` 防 PID 复用；SSH 凭据与主机信任按客户端/会话隔离。 |
| **B. 原生资源管理（9）** | Git, Docker, Firewall, Tailscale, FileServices(SMB), WebServers(Nginx), Databases, Squid, Tunnels(FRPC) | 日常枚举与运行状态从原生资源恢复；草稿、收藏、凭据、维护收据与历史独立分存，缺失时不隐藏或覆盖原生资源。 |
| **C. 必要业务状态（8）** | ProxyManager(Mihomo), ProxyServer(sing-box), Certificates, ApplicationDeployments, ProcessGuardian, ComponentCenter, Browser, EventAlerts | 将可发现事实与不可推导的业务意图/密钥/收据/游标分离；后者提供独立加密导出恢复或重配路径，缺密钥仅降级相关能力，禁止伪造新密钥或历史。 |
| **D. 平台自身状态（5）** | Registry, Settings, ServerCenter, AppInstaller, Welcome | 仅保存平台偏好、身份、主机信任、安装事务与首次引导标记；清空平台数据不改变外部业务资源、不重置宿主系统设置、不自动恢复敏感授权。 |

---

## 2. 公共观察与授权边界

### 2.1 服务端 `ObservationScope` 与统一观察契约

- **`ObservationScope`**：仅由服务端内部创建，绑定 `HostId`、`ActorId`、`EffectiveUser`、`AuthorizationScope`、`SessionGeneration`、`ProviderId`；客户端不可覆盖身份、权限或任意扫描根。
- **统一返回模型**：
  - `Observation<TItem>`：包含 `Outcome`（`Complete` / `Partial` / `Unavailable` / `Unsupported`）、`Items`、`Sources`、`ObservedAtUtc`。
  - `ObservedResource<T>`：包含 `ProviderId`、`ResourceKey`、`Origin`、`Revision`、`Value`、`Actions`。
  - `ActionDecision`：`Action`、`Availability`（`Allowed` / `RequiresConfirmation` / `Denied` / `Unknown`）、`ReasonCode`（非 `Allowed` 必填稳定原因码；未返回的动作默认不可调用）。
  - `ObservationIssue`：`SourceId`、`Code`、`Retryable`（禁止泄露堆栈、原始命令行、密钥或未授权路径）。
- **防误判语义**：
  - 仅 `Complete` 且枚举范围明确时，空列表才可判定为“授权范围内无资源”。
  - `Partial` 保留可信子集并显式列出缺口，禁止全量替换、依据缺失触发初始化或批量删除。
  - 未登录或整体无权直接返回 `401`/`403` 且**零提供者调用**；目标不存在返回 `404`；取消不合并为 `Complete`。

### 2.2 修订校验、条件写入与客户端作用域失效

```mermaid
sequenceDiagram
    autonumber
    participant Client as 客户端 (Scoped)
    participant Server as 服务端协调器
    participant Journal as 独立恢复日志
    participant Native as 宿主原生服务/配置

    Client->>Server: 1. 观察资源 (ObservationScope)
    Server->>Native: 只读探测与文件图解析
    Native-->>Server: 资源事实 + Revision
    Server-->>Client: Observation + ActionDecision

    Client->>Server: 2. 预览与评审 (ExpectedRevision)
    Server-->>Client: 最小差异 + 限时签名 ReviewId

    Client->>Server: 3. 确认提交 (ReviewId + ExpectedRevision)
    Server->>Server: 实例锁内复核权限、目标身份与 Revision
    Server->>Journal: 持久化原值与恢复记录
    Server->>Native: 原生校验 -> 条件原子替换 -> 重载与功能探测
    alt 校验失败
        Server-->>Client: 拒绝切换 (保持原状)
    else 生效/探测失败
        Server->>Native: 仅当当前文件 == 本次写入值时条件回退
        Server-->>Client: 失败回执 (不覆盖第三方外部修改)
    else 原生成功但平台台账写入失败
        Server-->>Client: Published / Reconcile (按 OperationId 回读终态)
    else 全部成功
        Server-->>Client: 终态回执与审计记录
    end
```

- **HTTP 错误语义**：非法输入 `400`，缺少必需修订 `428`，目标/修订/评审变化 `409`，撤权 `401`/`403`。
- **客户端作用域失效**：客户端将观察与草稿绑定到主机、会话、角色、权限代次与请求轮次。发生权限变更、提权到期、用户/主机切换、断连重连或关窗时，立即取消旧请求、丢弃迟到响应并清空草稿引用、评审与缓存。桌面端原生观察能力使用禁用自动重定向的独立 `HttpClient`，防止 Bearer 令牌随重定向泄露。

---

## 3. 各应用领域原生资源管理规范

### 3.1 原生资源管理域（B 类）

| 应用域 | 权威来源与发现边界 | 写入与安全约束 |
| --- | --- | --- |
| **Git** | 通过 `POST /git/worktrees/resolve` 以有效系统用户直接解析工作树（支持关联工作树与子目录归一，禁止越出授权根）；`favorites` 仅作用户偏好 | 移除强制仓库登记依赖；`WorktreeRef` 绑定实例、主体与物理身份；构建历史与凭据分存 |
| **WebServers (Nginx)** | 从启动参数与真实配置入口递归解析 `include` 文件图，以 `server` 块为观察单位（脱离 `sites.json`） | 保留注释、顺序与未知指令；复杂正则/变量/共享 include 降级只读；仅支持唯一可定位字段的最小补丁 + 校验 + 重载 + HTTP/TLS 探测；删除不删目录与共享证书 |
| **FileServices (SMB)** | Linux 解析实际 `smb.conf` 及可达 `include`；Windows 分离读取共享属性、共享安全描述符与 NTFS ACL | Linux 经 `testparm` 校验并保真局部修改；所有权台账仅作清理依据而非可见性前提，禁止为改说明重建共享；常规枚举与自动清理候选分离 |
| **Docker** | 以授权 Engine 身份实时观察容器、镜像、网络、卷；Compose 标签仅作项目线索 | Compose 原文件缺失时保留容器只读观察，禁用依赖完整定义的重建与批量清理；禁止反向生成覆盖源文件；默认不删共享卷与外部网络 |
| **Firewall** | Linux UFW 与 Windows 防火墙按原生规则身份与 `RuleSetRevision` 观察与预览 | 已下线按数字序号写路由（`PUT/DELETE /rules/{number}`）；执行前重枚举定位并拒绝重排/重复歧义；启停与默认策略独立评审防失联；自动规则按创建方与引用计数隔离 |
| **Tailscale** | 节点身份以原生服务状态与 `BackendState` 为准 | 日志缺失不影响展示已登录节点；登录挑战限时且仅发起者可见；恢复前先核对原生状态防重复操作；平台卸载/重装不退出节点 |
| **Squid** | 原生解析配置入口与 `include` 文件图，按原序保留多声明 ACL、否定条件与未知指令 | 已下线全量覆盖路由（`POST /configuration/apply`）；独立监听补丁经 Bubblewrap (`bwrap`) 无网只读沙箱执行 `-k parse` 校验，共享锁 + 独立 AES-GCM 恢复日志 + 权限保留原子替换 + `systemctl reload`；无受控探针时拒绝伪造代理访问证据 |
| **Tunnels (FRPC)** | 四类状态分离：用户草稿、原生运行实例、受保护密钥、绑定与审计；独立服务与 Server 子进程分别取证 | 配置在受信端脱敏投影并清零缓冲；单目标授权（`FrpcAccessStore`）与草稿绑定（`FrpcBindingStore`）分存；发布经一次性登记 + 令牌版本复核 + 独立 AES-GCM 恢复日志（`FrpcRecoveryJournal`）+ `0600` 原子替换 + 流量验证；删草稿或解绑不停止服务 |
| **Databases** | PostgreSQL（`/etc/postgresql/{major}/{name}` 等）与 MySQL（`mysql.service` 等）按原生服务、容器候选、显式远端三类来源隔离观察，禁止扫网段 | `ConnectionRef` 绑定作用域与真实服务端身份防同端口替换；缺密钥返回 `KeyUnavailable` 且不重置账号；维护权仅限具备已核实维护证据的原生服务；PostgreSQL 备份通过 `PostgreSqlBackupClaimLedger` 在 SQLite 按 `(ScheduleId, InstanceId, DueAtUtc)` 原子去重；试恢复禁止在源库执行 |

### 3.2 必要业务状态域边界（C 类）

- **ProcessGuardian**：区分 `NativeService` 与 `IndependentAgent`；`GuardianHandoffBoundary` 仅在旧执行者已停止或同执行者续任时授予独占控制权，确保平台停服后受控工作负载与计划任务持续运行。
- **ComponentCenter**：实时发现软件并独立核验安装收据；`ComponentReceiptVerifier` 使用主机密钥对 `HostId|ComponentId|Version|PreviousVersion|Origin` 做 HMAC-SHA256 校验，缺收据、伪造收据或外部版本漂移均降级为 `Unknown` 并关闭 `CanAutoCleanup`/`CanRollback`；仅 `Managed` 且版本一致、存在不同 `PreviousVersion` 时允许回滚。
- **Certificates**：公钥信息可重建，私钥/签发账户/续期关系独立保护；`CertificateIndependenceBoundary` 禁止对缺私钥或外部续期证书发起续期，且仅当证书被唯一站点引用（`ReferencingSites.Count == 1`）时允许随站点移除。
- **ProxyManager (Mihomo) & ProxyServer (sing-box)**：外部 Mihomo 仅有运行 YAML 与控制 API 时只展示运行态，禁止虚构订阅定义；ProxyServer 凭据受 `ProxyServerIndependenceBoundary` 约束，跨停服到期后仍拒绝访问，持久撤销集防止旧备份复活已撤销凭据，存在到期凭据且无独立到期执行器时阻断声称可安全保留的卸载。
- **ApplicationDeployments**：`DeploymentCatalogRecovery` 支持无平台索引时从独立部署描述符重建目录；纯外部进程（`VerifiedDescriptor == false`）仅可观察，禁止回滚与删除。
- **Browser**：`BrowserStateBoundary` 确保关闭历史后零落盘；书签导入导出仅携带 `http://`/`https://` 条目，不导出或恢复会话与 Cookie。
- **EventAlerts**：`EventAlertBoundary` 在空库时建立当前时间基线（`EstablishBaseline`）防止历史日志风暴，并按 `DedupKey` 去重与静默过滤。

---

## 4. 持续任务交接与独立加密业务状态保险库

### 4.1 持续任务交接与单执行者去重

`ContinuousTaskHandoffCoordinator` 覆盖 7 类持续任务域：`CertificateRenewal`、`DatabaseBackup`、`SubscriptionUpdate`、`ProxyCredentialExpiry`、`GuardianWorkload`、`GuardianScript`、`EventAlertWatch`。

- **安全强制约束**：`SecurityMandatory == true` 的任务（如 `ProxyCredentialExpiry`）在协议反序列化与协调器层双重禁止降级为 `ConfirmedPaused`（返回 `Blocked` / `handoff.securityMandatoryCannotPause`），必须保持运行、完成交接或先安全撤销授权。
- **SQLite 槽位去重**：表 `p4_task_claims` 以 `(TaskId, SlotUtc)` 为复合主键（`OperationId` 唯一，`State ∈ {Pending, Completed, Failed}`），通过 `INSERT OR IGNORE` 原子领取槽位，保证并发与重装下同一槽位至多执行一次。

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Frozen: 1. FreezeExecutorAsync 冻结旧调度
    Idle --> Blocked: 冻结失败 (保持 Idle)
    Frozen --> VerifiedBatch: 2. VerifyLastBatchCompleted\n3. VerifyTargetReady
    Frozen --> Idle: 核对失败 -> ResumeExecutorAsync 回退成功
    Frozen --> Reconcile: 核对失败 -> 回退失败
    VerifiedBatch --> Activated: 4. ActivateExecutor\n5. VerifyNextTrigger 成功 (HandedOff)
    VerifiedBatch --> Idle: 激活失败 -> ResumeExecutorAsync 回退成功
    VerifiedBatch --> Reconcile: 激活失败回退失败 / 触发核实失败 (Blocked)
```

### 4.2 独立加密业务状态保险库（`EncryptedBusinessStateVault`）

- **密钥模型**：使用独立管理的 **32 字节恢复密钥**（`KeyFingerprint = SHA256(key)` 64 位大写十六进制）；长度错误或指纹不匹配返回 `KeyUnavailable`，**严禁生成替代密钥伪装恢复成功**。
- **域隔离 AES-256-GCM**：12 字节随机 Nonce + 16 字节 Tag，AAD 绑定 `RelaxKonOS/P4/state/{Domain}/v{SchemaVersion}/{HostId}/{SubjectId:D}/{BundleId:D}/{RevocationWatermark}`；加解密后立即 `CryptographicOperations.ZeroMemory` 清零明文缓冲并校验明文 `PayloadDigest`（SHA-256）。
- **单调撤销水位（`RevocationWatermark`）**：恢复校验顺序为 `ScopeMismatch` → `KeyUnavailable` → `RevocationConflict`（当 `bundle.RevocationWatermark < currentRevocationWatermark` 时拒绝，确保旧备份绝不复活已撤销凭据）→ `IntegrityFailed` → `Restored`。

---

## 5. 五维卸载解耦与强制阻断执行器

### 5.1 五维独立选择（`DecoupledUninstallSelection`）

卸载前由 `UninstallPlanCoordinator.BuildPlan` 生成绑定宿主修订（`PlanRevision`）的可审阅计划，列出每项资源的路径/服务名、所有者、依赖者、动作、停机影响、恢复方式与不可逆后果。五个维度完全独立，**清空平台数据绝不隐式选中任何第三方组件或业务数据**：

1. **平台程序**（`RemovePlatformBinaries`）
2. **平台数据**（`RemovePlatformData`）
3. **独立执行器**（`RemoveIndependentExecutors`，脚本支持 `--keep-guardian`/`-KeepGuardian`）
4. **显式第三方组件**（`RemoveComponents`，默认保留业务数据）
5. **显式逐项确认的业务数据**（`DestroyBusinessDataIds` + `ConfirmedBusinessDataIds`）

### 5.2 四类强制阻断规则

存在任意阻断项时 `CanExecute == false`，脚本在破坏前返回 `exit 66` 且零服务被停：

| 阻断类别 | 触发条件 |
| --- | --- |
| `PlatformBinaryDependency` | 保留的持续任务或独立执行器（如 Guardian）仍指向待删平台二进制、Helper、环境文件或工作目录；或移除安全强制任务执行者前未交接/撤销 |
| `PlatformDataSafety` | 存在未核对事务（`UnresolvedTransactionIds`）；保留组件/业务数据的加密密钥仍由平台独占；保留目录嵌套在平台数据清理根内（如 `managed-mihomo`、`databases`） |
| `ComponentSafety` | 目标身份不明、缺少可信归属或安装收据校验未通过；状态不可读；存在未处理的共享依赖者 |
| `BusinessDataSafety` | 缺少逐项显式确认；存在活跃共享引用；目标修订漂移；前次清理回执不完整 |

### 5.3 失败即停 8 阶段执行顺序

```mermaid
flowchart TD
    S1["1. FreezeConflictingWrites\n冻结冲突写入"] --> S2["2. ReverifyPlanRevision\n复核计划与宿主修订"]
    S2 --> S3["3. VerifyRetainedIndependence\n核验保留项独立性"]
    S3 --> S4["4. ProcessExplicitComponents\n处理显式选择的第三方组件"]
    S4 --> S5["5. VerifyComponentReceipts\n逐项核对组件清理回执"]
    S5 --> S6["6. ProcessExplicitBusinessData\n销毁逐项确认的业务数据"]
    S6 --> S7["7. RemovePlatformBinaries\n移除无依赖平台程序与已选执行器"]
    S7 --> S8["8. CleanPlatformData\n清理已确认平台数据"]

    S1 -. 失败即停 .-> Halt["中止后续破坏性步骤\n保留恢复材料\n回执区分 Completed / Failed / NotExecuted"]
    S4 -. 失败即停 .-> Halt
    S6 -. 失败即停 .-> Halt
```

重试时先核对前次回执，已完成项标记为 `SkippedAlreadyCompleted`，不重复执行不可逆步骤。ServerCenter 只读预览（覆盖 LinuxSystem / WindowsSystem / WindowsUser / LinuxUser 四种安装模式）与卸载脚本保持一致的解耦规则与启动器/引擎 SHA-256 摘要校验。

---

## 6. 当前待补齐缺口

- **Android 端契约同步与单测**：补跑 Android 端 Kotlin 单测并同步各领域原生观察契约。
- **专项实机补验**：
  - Squid `bwrap` 沙箱原生校验、受控代理访问证据与独立恢复目录断电恢复（Linux 实机）。
  - FRPC 独立服务 IPC、Windows SCM/ACL 独立服务与真实隧道流量切换。
  - 持续任务跨停服实机周期验证，以及 C 类业务状态加密导出/恢复的生产级 UI 与端点接入。
  - WindowsSystem、WindowsUser、LinuxUser 模式的五维解耦卸载与重装实机闭环（LinuxSystem 已在 Ubuntu 26.04 LTS 完成 T04/T05/T06 闭环）。
  - Docker / Tailscale 等其余领域旧写路由破拆与跨端同步。
