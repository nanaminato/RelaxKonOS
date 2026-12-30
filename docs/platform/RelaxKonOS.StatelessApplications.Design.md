# 内置应用无状态化与独立运行规范

本文定义 RelaxKonOS 内置应用的无状态化边界、公共观察与写入模型、各领域原生资源管理规则、持续任务交接与独立加密恢复，以及五维卸载解耦规范。

---

## 生产接入状态

> 逐轮实机验收流水账、发行包 SHA-256 与各应用实测证据统一归档于 [逐项实测记录](RelaxKonOS.StatelessApplications.Acceptance.md)，本文仅维护当前生效的设计规范、安全边界与未闭环缺口。

| 阶段 | 当前已进入生产路径 | 仍需补齐（详见 §6） |
| --- | --- | --- |
| P1 公共边界 | `ObservationScope`、工作区控制权交接与旧控制端撤权、账号删除身份隔离、条件写入与修订冲突校验、桌面与 Android 跨端授权隔离 | [实体平板更换主机、注销撤权与重连](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-reconnect-575)、[桌面与实体平板同步 Docker 告警](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-alert-594)已验，待补物理断网和其他业务域 |
| P2 原生试点 | Git 工作树解析、Linux/Windows Nginx 原生配置图解析与限定字段（域名、回环端口、预授权主备 TLS 证书，两平台均可选 IPv4 或 IPv6 回环）条件写入与回滚、Linux/Windows SMB 原生共享观察、备注/只读/权限变更与移除、[Windows 新主进程复用旧 PID](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-master-reuse-655)后的 TLS 变更核实 | Nginx 其他字段与外部监听、非空 SMB 归属清理与 Windows 共享移除 |
| P3 其他原生资源 | Docker/Compose 受审变更与离线构建、Linux UFW 与 Windows 受限防火墙规则/默认策略跨端写入与断连恢复、Tailscale 原生读取、受审操作和旧写请求拒绝、Squid/FRPC 受限发布、PostgreSQL/MySQL 独立观察与授权目录、Linux 受管 PostgreSQL 双集群与 MySQL 8.4.13 的维护权限交接、MySQL 空目录初始化恢复与不确定派发保护 | Docker 联网构建与第三方卷插件、Windows 防火墙物理断网/全局策略与 UFW 启停、Tailscale 真实登录、MySQL 在宿主 AppArmor 限制下的初始化、数据库归属恢复与 Windows 个人版联调 |
| P4 持续任务与恢复 | 7 类持续任务单执行者交接、独立服务停服执行（证书续期、订阅刷新、入站代理到期、PostgreSQL 备份、Guardian 负载与脚本、Linux 系统版 Guardian 心跳和 Docker 服务、引擎信息、版本、四类资源清单及内置网络详情监测与事件补报）、书签/订阅/Guardian/部署定义加密导出恢复，书签与订阅定义支持跨宿主转交 | 整机断电恢复、入站支持[离线和启动前核对](../../deployment/README.md#离线核对入站授权)，已接入[独立 HTTPS 保管方读取](../../deployment/README.md#从独立保管方获取最新入站参照)。已验[前值匹配登记和已知旧值回放拒绝](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-register-690)。已验[Windows 双服务直连独立 Linux 保管端](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-keeper-692)，独立摘要未回退时拒绝旧库。仍需验证受保护摘要的独立托管、其余 Docker 请求和其他监测源的停服覆盖。[Guardian](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-guardian-592)和[部署定义](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-deployment-recovery-593)已验实体平板仓库恢复。[共用 TLS 测试配置复验](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-repeat-596)通过，系统文件选择器还待验 |
| P5 卸载 | Linux/Windows 四种安装模式的保留与清空卸载协调、`check-data-purge` 只读预检、SMB/挂载命名空间/SQLite/JSON 台账/模块状态防漂移保护、独立 Guardian 保留与重装交接、书签、代理档案与订阅独立销毁，[浏览历史全量评审、在线清空回执和平台清空预检](../applications/RelaxKonOS.Browser.md#清空历史记录)，浏览历史的桌面独立卸载授权及第 6 阶段处理、[Linux 个人版历史与书签联合卸载](RelaxKonOS.StatelessApplications.Acceptance.md#browser-history-481)及[两种系统版联合卸载](RelaxKonOS.StatelessApplications.Acceptance.md#history-system-482)，[原生桌面向两种系统版交接历史授权并保留书签](RelaxKonOS.StatelessApplications.Acceptance.md#native-history-483)，隧道定义和凭据档案分别评审删除，显式组件批次复核与受限续跑，桌面端向两种系统版交接账号书签，桌面与 Android 向两种系统版交接代理记录、多份定义备份和隧道记录，双端向 Linux 系统版交接默认和自定义目录中的 Compose 项目源文件，向 Windows 系统版交接自定义目录中的项目（模拟引擎）、第 6 阶段书签删除和系统版代理、隧道记录、定义备份的选择性删除，Compose 单项目源文件独立在线删除与两种系统版保留卸载第 6 阶段交接，系统版叶证书逐张授权与批量交接接口及 [Linux 系统版第 6 阶段和重装回执](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-485)、[Windows 系统版第 6 阶段和重装回执](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-486)、[桌面连接 Windows 系统版完成证书交接](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-487)、[Android 连接 Windows 系统版完成证书交接](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-488)、[双端连接 Linux 系统版完成证书交接](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-489)、证书桌面及 [Android](../../Client/RelaxKonOS.Client.Android/docs/features/Certificates.md#系统版卸载授权) 授权窗口、[入站代理单条凭据在线删除复核及系统版第 6 阶段交接接口](../applications/RelaxKonOS.ProxyServer.Design.md#停服后的单条入站凭据交接)、[Linux 系统版凭据交接与重装](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-490)、[Windows 系统版凭据交接与重装](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-491)、[双端连接 Linux 系统版完成入站凭据交接](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-492)、[双端连接 Windows 系统版完成入站凭据交接](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-493)、[两种系统版入站文件缺失保护](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-494)、[两种系统版证书与入站凭据联合卸载](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-495)、[无凭据代理用户在线删除和系统版卸载 API](../applications/RelaxKonOS.ProxyServer.Design.md#停服后的单条代理用户交接)（[两种系统版通过](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-496)，[双端交接通过](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-497)）、[已撤销入站订阅在线删除和系统版卸载交接](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-subscription-503)（[双端交接](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-subscription-504)）、[停用入站草稿系统版双端交接](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-draft-505)和[在线配置移除](RelaxKonOS.StatelessApplications.Acceptance.md#online-draft-507)、桌面和 [Android](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md) 入站凭据交接窗口、两种系统版的空账本处置及固定版本运行时卸载独立性、[Windows 系统版 Nginx 保留目录的独立移除](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-retention-522)与[中断恢复](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-recovery-523)、[模板实例独立销毁和保留卷单独处置](../applications/RelaxKonOS.ApplicationDeployment.Design.md#独立销毁已保留的模板实例)、[Git 构建凭据](../applications/RelaxKonOS.GitClient.md#构建源凭据的单项移除)和[已结案历史](../applications/RelaxKonOS.GitClient.md#单条构建历史移除)逐项移除、跨重启回执及清空保护、多服务模板的 Linux 系统版卸载交接（[桌面](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-managed-desktop-547)、[Android 模拟器](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-managed-android-548)） | [Windows 个人版 Git 双授权和凭据在线移除](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-652)已验。[Windows 个人版书签与历史](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-browser-653)已验保留与清空。[Windows 个人版出站代理记录](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-proxy-656)已验非活动配置和孤立订阅。[Windows 个人版单份定义备份](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-backup-660)已验密文占用、无密钥重启和重装。[Git 单条历史在线移除](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-history-665)已验。[隧道草稿和连接档案](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-tunnel-666)已验分别授权。[定义备份](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-backup-batch-667)已验单份在线移除和自定义目录内三选二。[叶证书](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-certificate-668)已验两份按序移除和未选材料保留。[Compose 源文件](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-compose-669)已验模拟引擎管道下的整机交接。[保留实例](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-deployment-670)已验合成台账与模拟引擎下的占用恢复。还需验证 Windows 真实 Docker 引擎、个人版其余失败恢复及 Linux 和 Windows 个人版清理断电。[Windows 系统版主库清理后](RelaxKonOS.StatelessApplications.Acceptance.md#windows-db-cut-649)和[最终记录删除前](RelaxKonOS.StatelessApplications.Acceptance.md#windows-record-cut-650)虚拟断电已验。[Linux 系统版两次虚拟断电](RelaxKonOS.StatelessApplications.Acceptance.md#linux-cut-647)已验。Nginx 保留目录独立删除已接入 Windows 两种模式，[系统版回归](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-review-661)通过，[个人版](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-nginx-lock-662)已验在线组件卸载和目录保留，[续验](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-nginx-resume-663)通过独立目录移除和重装。[文件删除共享预检](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-sharing-664)已验系统版整机及个人版专属 Helper，个人版新版完整桌面流程待复验 |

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
- **工作区当前授权**。具名的 Web Server、Docker、防火墙、Tailscale、隧道、数据库、SMB、代理、运行时、应用部署、Guardian 及事件告警策略通过 AddWorkspacePolicies 注册。统一安装的变更和取消要求当前控制权，交接后发起人可在有效工作区会话中查询本人回执。Guardian 的日志订阅及更新使用工作区读取权，定义导出与恢复均使用管理权。读取要求活动会话、账号安全版本、工作区归属与设备身份一致。管理动作另核对控制端令牌、当前控制设备、签发对应的登录时刻和租约有效期。接管后旧设备仍可在会话内读取已授权的投影，不能凭旧角色管理。Tailscale 对端明细还要核对当前控制权及提权。注销成功或 Core 重启后，原用户令牌无法继续访问普通 API、连接 Hub 或续期。独立登录不受另一次注销影响，见[第 574 轮](RelaxKonOS.StatelessApplications.Acceptance.md#session-revocation-574)。文件能力令牌遵循独立认证契约。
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
| **Firewall** | Linux UFW 与 Windows 防火墙按原生规则身份与 `RuleSetRevision` 观察与预览 | 规则和策略按独立修订评审，已下线独立状态读取、按序号写入、直接创建、启停和默认策略的旧路由；执行前重枚举定位并拒绝重排/重复歧义；启停与默认策略独立评审防失联；自动规则按创建方与引用计数隔离 |
| **Tailscale** | 节点身份以原生服务状态与 `BackendState` 为准 | 日志缺失不影响展示已登录节点；登录挑战限时且仅发起者可见；恢复前先核对原生状态防重复操作；平台卸载/重装不退出节点 |
| **Squid** | 原生解析配置入口与 `include` 文件图，按原序保留多声明 ACL、否定条件与未知指令 | 已下线全量覆盖路由（`POST /configuration/apply`）；独立监听补丁经 Bubblewrap (`bwrap`) 无网只读沙箱执行 `-k parse` 校验，共享锁 + 独立 AES-GCM 恢复日志 + 权限保留原子替换 + `systemctl reload`；生产入口要求显式确认，在线更新还要求授权的回环探针和源站、日志双重证据。Linux 本机管理员可以通过 [Helper 核对命令](../proxy/squid.md#linux-本机管理员结案)核实原配置或候选配置并结案 |
| **Tunnels (FRPC)** | 四类状态分离：用户草稿、原生运行实例、受保护密钥、绑定与审计；独立服务与 Server 子进程分别取证 | 配置在受信端脱敏投影并清零缓冲；单目标授权（`FrpcAccessStore`）与草稿绑定（`FrpcBindingStore`）分存；发布经一次性登记 + 令牌版本复核 + 独立 AES-GCM 恢复日志（`FrpcRecoveryJournal`）+ `0600` 原子替换 + 流量验证；删草稿或解绑不停止服务 |
| **Databases** | PostgreSQL（`/etc/postgresql/{major}/{name}` 等）与 MySQL（`mysql.service` 等）按原生服务、容器候选、显式远端三类来源隔离观察，禁止扫网段 | `ConnectionRef` 绑定作用域与真实服务端身份防同端口替换；缺密钥返回 `KeyUnavailable` 且不重置账号；维护权仅限具备已核实维护证据的原生服务；PostgreSQL 备份通过 `PostgreSqlBackupClaimLedger` 在 SQLite 按 `(ScheduleId, InstanceId, DueAtUtc)` 原子去重；试恢复禁止在源库执行。另有[离线逻辑转交](../applications/RelaxKonOS.DatabaseManager.Design.md#异机逻辑数据转交)，仅限不同 PostgreSQL 18 集群和已准备的匹配空表 |

### 3.2 必要业务状态域边界（C 类）

- **ProcessGuardian** 已接入[工作负载定义的加密导出和停止态恢复](../applications/RelaxKonOS.ProcessGuardian.md#加密导出与恢复)。独立 Agent 通过数据目录的排他锁控制并发。卸载与接回由各安装引擎核对服务、程序、配置和工作负载依赖。[WorkloadSupervisor](../../RelaxKonOS.Guardian.Agent/WorkloadSupervisor.cs) 启动时调用 [WorkloadJournal.TakeOverAsync](../../RelaxKonOS.Guardian.Agent/WorkloadJournal.cs)。新库初始化监督记录，已有库通过协调器在同一写事务内检查上一批，调用 [GuardianHandoffBoundary](../../RelaxKonOS.Guardian.Agent/GuardianHandoffBoundary.cs) 核实独立 Agent 的控制权，再按旧执行者与代次条件更新并复核。[第 404 轮](RelaxKonOS.StatelessApplications.Acceptance.md#guardian-mobile-404)记录清空重装、Android 模拟器导出的密文恢复和 Agent 重启后一次交接。
- **ComponentCenter** 按组件使用发现结果、安装台账、版本与归属检查。实际覆盖见[受管运行时跟踪表](RelaxKonOS.ManagedRuntimes.Design.md)。[受管归档提交证明](../../Shared/RelaxKonOS.ManagedRuntimes/RuntimeArchiveCommitWitness.cs)只对应本机同一安装、组件、目标与成功回执。历史证明不能替代当前原生版本、活动修订及配置核对。[组件中心操作判断](../../RelaxKonOS.Server/Components/ComponentObservationService.cs)分别核对安装来源、身份、权限和进行中的事务。可进入评审并不授权自动清理或执行回滚。
- **Certificates** 已接入[Linux 系统版停服续期](../applications/RelaxKonOS.CertificateManager.md#linux-系统版停服期间续期)。同一安装可[修复当前叶证书私钥](../applications/RelaxKonOS.CertificateManager.md#linux-系统版离线修复当前叶证书私钥)，须保留 SQLite 和证书链。CertificateStore 对照当前 ACME 记录与所请求的版本、状态、域名、指纹及版本私钥决定能否续期。解绑 Kestrel 不删除共享材料。[在线删除单张证书](../applications/RelaxKonOS.CertificateManager.md#在线删除单张证书)已核对材料与 SQLite 登记的 Nginx 绑定。系统版另行核对入站代理草稿、已发布、回滚和待发布配置的引用。[第 495 轮](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-495)已验新引用使早先授权失效，未被引用的证书可与单条凭据联合交接。桌面与 Android 从详情确认删除范围和修订。[Linux 系统版已验收在线删除、TLS 恢复和重启后回执](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-removal-484)。[逐张证书授权和第 6 阶段交接](../applications/RelaxKonOS.CertificateManager.md#卸载时逐张授权删除证书)已接入服务端、卸载脚本、桌面和 Android。[Windows 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-windows-568)与 [Linux 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-clients-567)均已通过桌面和只读 Android 模拟器的多张证书交接及重装回执检查。
- **ProxyManager (Mihomo) & ProxyServer (sing-box)**：外部 Mihomo 仅有运行 YAML 与控制 API 时只展示运行态，禁止虚构订阅定义。已登记的订阅可[独立备份定义并重新绑定来源](../proxy/recovery.md#跨安装恢复订阅定义)，Linux 系统版支持[按 ID 授权的停用草稿更新](../proxy/recovery.md#linux-系统版定时更新草稿)。sing-box 的生产保护由独立到期服务、Helper 与卸载脚本承担；持续任务直接调用 [ProxyServerPublicationService](../../RelaxKonOS.Server/ProxyServer/ProxyServerPublicationService.cs) 核对授权有效期、凭据唯一性、值与入站范围，平台清空由 [ProxyPurgeEvidence](../../RelaxKonOS.Server/Stateless/ProxyPurgeEvidence.cs) 检查入站台账、预备文件与授权头。跨安装副本缺少授权头、携带外来授权头或实例 ID 不匹配时均拒绝读取、导出、签发、调度与重启；整套身份和授权记录同步回退仍无法识别。
- **ApplicationDeployments**：普通镜像实例可凭[独立加密描述符](../applications/RelaxKonOS.BackupRecovery.Contract.md#独立部署描述符)恢复目录和修订。只接回原容器，核验完整 ID、规范名、修订标签和镜像 ID。[第 405 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-mobile-405)在 LinuxSystem 验证 Android 模拟器与 Linux 互相恢复密文、接管后原控制端禁止重放和导出。发现进程、名称前缀或复制标签都不足以回滚或删除。[受管命名卷](../applications/RelaxKonOS.BackupRecovery.Contract.md#接回原容器挂载的命名卷)须由原容器独占并匹配密文中的卷身份摘要。[秘密版本](../applications/RelaxKonOS.BackupRecovery.Contract.md#接回保留的秘密版本)按独立保管的密文台账和活动容器只读挂载接回。定义文件不含秘密正文和卷内容。站点及受管模板仍须单独恢复。
- **Browser** 的读取和管理逐次核对当前工作区角色。交接后，旧控制端可读取本用户的数据，不能再变更、备份或恢复。关闭历史后客户端停止上报，服务端拒绝新历史写入。独立加密备份仅含 HTTP(S) 书签，不导出或恢复历史、会话和 Cookie。见[宿主配置与恢复步骤](../applications/RelaxKonOS.Browser.md#独立书签恢复)。
- **EventAlerts**：`EventAlertBoundary` 的 `CanProject` 已接入事件存储。空库持久化投影基线，早于基线或已有告警最新时间的信号仅进入时间线。Guardian 在 Core 停机时保存工作负载故障和恢复信号，Core 将来源游标、事件与告警变更放在同一个事务中，提交后才回传确认。Linux 系统版的[心跳进程](../../RelaxKonOS.Server/Startup/GuardianWatchHost.cs)在 Core 停服时独立检查 Guardian Agent，使用同一告警检查点。保留 Agent 卸载时单独移除监测服务，见[第 416 轮](RelaxKonOS.StatelessApplications.Acceptance.md#guardian-heartbeat-416)。Core 同时从证书续期尝试表补读停服期间的结果并按操作号和类型去重（宿主迁移 41 将达到上限的证据与尝试同时提交，清空评审要求已完成迁移，见[续期告警](../applications/RelaxKonOS.EventAlertCenter.md#82-证书)）。Linux 系统版 [Docker 状态采集](../applications/RelaxKonOS.EventAlertCenter.md#84-docker)按安装身份保存运行基线和状态，Core 停服期间由独立进程取得宿主锁后通过 Helper 被动采样，按同一检查点写入中断和恢复。已启用的引擎信息和清单探测也可在 Core 停止时执行，每类后台读取单独互斥。独立进程在清单的后续请求前和提交结果前重新核对执行权。Core 和 Helper 同时停服时仍支持同次开机补报最近一次有完整时间证据的持续停机。应用部署与 Compose 采集器按原操作号和完成时间[补报保留的终态](../applications/RelaxKonOS.EventAlertCenter.md#81-应用部署)，已裁剪的操作无法重建。

---

## 4. 持续任务交接与独立加密业务状态保险库

### 4.1 持续任务交接与单执行者去重

停服续期、证书密钥命令、PostgreSQL 备份、订阅刷新和 Linux 系统版 Docker 离线监测共用模块准入检查。执行者只打开既有的独占主机锁，在锁内核对文件身份并读取模块策略与包操作。启动标记（含悬空链接）、未终结的模块或包操作、重复字段及多重硬链接均阻止执行。组件卸载预检可在 Core 持锁时只读检查，执行前重新独占并核对。安装器的 data 链接允许解析一跳。这些检查依赖安装目录权限与写入者遵守主机锁，不提供多个文件间的原子快照。

协议定义了 7 类持续任务域。它们分别是 `CertificateRenewal`、`DatabaseBackup`、`SubscriptionUpdate`、`ProxyCredentialExpiry`、`GuardianWorkload`、`GuardianScript`、`EventAlertWatch`。

[系统版订阅调度](../proxy/recovery.md#在线与停服执行器交接)在前后两个时段的执行者发生变化时调用通用协调器。SubscriptionSlotHandoff 在当前授权和宿主排他锁的范围内为单个时段实现 ITaskHandoffHost。SQLite 写事务冻结并发领取，核对终态和目标条件，登记并回读本次唯一领取。核对失败时回滚，提交前不下载。这里的下一次触发指当前已经到期的时段，交接不修改系统定时器。授权和领取不通过远程请求转移。已删除未接入的通用任务列表及交接路由声明。

[通用交接协调器](../../Shared/RelaxKonOS.Protocol/Stateless/ContinuousTaskHandoffCoordinator.cs)只依赖任务宿主，Server 和独立 Guardian Agent 引用同一程序集。订阅和备份使用 SQLite，证书使用现有扫描文件。证书交接在宿主排他锁及扫描仓库互斥区内执行。以待领取的扫描编号为任务标识，核对关联的续期操作与未关联的同键回执。发布前核对读取时的文件标识，发布后回读原扫描编号、执行者及操作集合。未完成的扫描不换请求键。详见[证书续期](../applications/RelaxKonOS.CertificateManager.md#续期所需的独立材料)。

这七类任务均有生产交接路径。图中的备份调度适用于 PostgreSQL，事件观察适用于 Guardian 来源。Docker 监测使用宿主锁、每类主动检查的进程间锁与事件检查点，见[服务与 API 监测](../applications/RelaxKonOS.EventAlertCenter.md#84-docker)。[407 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-response-407)在读取引擎信息和清单时先确认 HTTP 状态，错误正文停滞不会触发超时告警。备份以实例为任务标识，Host 在获取当前策略并通过安装队列准入后，用安装操作号在 SQLite 写事务内预留。执行者变化时，`PostgreSqlBackupHandoff` 核对上一操作、到期时间、占位和最新执行者，通过才提交。它不切换系统计时器，也不在安装队列的锁内请求 Helper。[入站代理到期](../applications/RelaxKonOS.ProxyServer.Design.md)由 Core 和独立服务在跨进程发布锁内接续。执行者变化时，ProxyExpiryHandoff 复核上一笔事务、当前授权快照及目标，先将领取与候选按同一操作号加密保存并回读，再请求 Helper。未确认时只能核对原事务，空闲扫描不换手。[Guardian 一次性脚本](../applications/RelaxKonOS.ProcessGuardian.md#一次性脚本的领取与换代)以 Agent 目录中的队列为交接单位，SQLite 领取与输出裁剪分离。重启接管保留队列号，未结案任务标记中断，原号不会再启动进程。[Guardian 事件观察](../applications/RelaxKonOS.EventAlertCenter.md#83-guardian)以事件来源实例为任务号，工作负载探测和 Server 监护在一个进程内共享观察者。Agent 取得目录锁后在 SQLite 事务中核对游标、积压与故障状态，再接管同一来源。Core 离线期间仍可记录转换。[Guardian 长期负载](../applications/RelaxKonOS.ProcessGuardian.md#长期负载的控制权交接)按独立目录接管控制权。每次运行由单独的托管进程持有，控制器换代后须通过本次运行的应答才能报告进程在线。Linux 与 Windows 接管已领取的运行时，若开机标识不同，须验证原运行意图且证明原托管进程不再持锁，才可根据开机启动设置重新调度。证书续期和数据库备份使用宿主排他锁。Guardian 停服事件由 Core 接回后合并。

- **安全强制约束**。协议要求凭据到期任务标记为强制执行。`SecurityMandatory == true` 的任务（如 `ProxyCredentialExpiry`）不能声明已暂停，协调器在冻结前拒绝暂停请求。普通任务暂停需要冻结成功且上一批已结案。冻结后发现未结案时尝试恢复原执行者。交接请求只允许切换到不同执行者或明确暂停。
- **SQLite 槽位去重**：表 `p4_task_claims` 以 `(TaskId, SlotUtc)` 为复合主键（`OperationId` 唯一，`State ∈ {Pending, Completed, Failed}`），通过 `INSERT OR IGNORE` 原子领取槽位，在保留该表时防止重复领取。生产订阅调度使用该表，PostgreSQL 备份另用 db_backup_claims 记录时段及清单摘要、db_backup_executors 记录实例最近一次领取。[自动备份调度](../applications/RelaxKonOS.DatabaseManager.Design.md)在同一写语句中检查同实例旧记录和领取新时段。未决或已完成但摘要格式无效时，替换策略也不能绕过检查。显式清空后不会保留旧时段记录。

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

书签与订阅定义已接入[跨宿主离线转交](RelaxKonOS.BusinessTransfer.md)。只接受撤销水位为零、通过相应应用校验的载荷。转交文件使用独立域，源和目标两端分别核对宿主、主体与输出密钥指纹。常规 HTTP 恢复仍按当前账号绑定校验。

- **密钥模型**：使用独立管理的 **32 字节恢复密钥**（`KeyFingerprint = SHA256(key)` 64 位大写十六进制）；长度错误或指纹不匹配返回 `KeyUnavailable`，**严禁生成替代密钥伪装恢复成功**。
- **域隔离 AES-256-GCM** 使用 12 字节随机 Nonce 和 16 字节 Tag。AAD 是固定结构的 UTF-8 JSON，按顺序包含 Purpose（`RelaxKonOS/P4/state`）和完整 Manifest，连同 UTC 创建时间、密钥指纹与载荷摘要一起认证。只接受版本 1。校验明文 SHA-256 后清零明文字节缓冲区。
- **单调撤销水位（`RevocationWatermark`）**：恢复校验顺序为 `ScopeMismatch` → `KeyUnavailable` → `RevocationConflict`（当 `bundle.RevocationWatermark < currentRevocationWatermark` 时拒绝，确保旧备份绝不复活已撤销凭据）→ `IntegrityFailed` → `Restored`。

---

## 5. 五维卸载解耦与强制阻断执行器

### 5.1 五维独立选择（`DecoupledUninstallSelection`）

目标流程由 `UninstallPlanCoordinator.BuildPlan` 生成绑定宿主修订（`PlanRevision`）的可审阅计划，列出每项资源的路径/服务名、所有者、依赖者、动作、停机影响、恢复方式与不可逆后果。五个维度完全独立，**清空平台数据绝不隐式选中任何第三方组件或业务数据**：

配置档案与订阅各有独立的确认和回执。[ProxyProfileRemoval](../../RelaxKonOS.Server/Proxy/ProxyProfileRemoval.cs) 在任务队列、发布锁和 SQLite 写事务内核对停用状态、订阅与发布引用及完整档案修订；执行器只接收 `proxy.profiles`，删除单条记录并在同一事务写入最小回执，不涉及运行服务和 YAML，平台清空不会触发记录移除。

浏览器的清空操作把当前账号的完整书签集合作为独立目标。评审绑定主体、工作区、设备、会话、数量、全部内容修订、操作号和两分钟有效期，证明使用本次 Server 进程的临时保护密钥；执行只接受同一控制会话对 `browser.bookmarks` 的明确确认。[BookmarkRemoval](../../RelaxKonOS.Server/Stateless/BookmarkRemoval.cs) 在锁与 SQLite 写事务内构造单目标计划并交由 `UninstallPlanCoordinator.ExecuteAsync` 执行，同事务写入不含书签内容的最小回执（随平台数据一起清理），当前控制端可在同账号同工作区重新登录后按计划号查回。平台清空仍逐次检查所有账号书签，不会代为确认。通过[卸载专用评审](../applications/RelaxKonOS.Browser.md#在平台卸载时删除本账号书签)，当前控制端也可将此操作交给平台计划第 6 阶段。SQLite 主机停服时复核原会话并封存短期授权，启动时废弃残留授权。离线驱动校验数据库身份、授权、控制租约、账号安全版本和书签全集，在同一事务中删除获批书签、写入回执、消费授权。合并清空时，每种被保留的数据都须有完整授权。其他账号的书签仍会阻止清空。

系统版的第 6 阶段可以组合一个账号的书签、停用且无引用的代理档案、符合条件的订阅和[已停止的隧道记录](../applications/RelaxKonOS.FRP_Integration.Implementation.md#平台卸载时处理隧道记录)。[在线授权](../../RelaxKonOS.Server/Stateless/BusinessUninstall.cs)按资源核对当前控制端，在停服后封存。[离线执行](../../RelaxKonOS.Server/Stateless/OfflineBusinessRemoval.cs)核对同一数据库、审计文件、发布与操作台账，逐条校验授权和剩余集合。只有本次已核实的互异行目标可以共用同一数据库路径。普通路径重叠、其他资源依赖和未选记录的保护不变。[桌面隧道管理器](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-desktop-430)可按顺序评审和授权，关闭时尝试撤销未交接的授权。[第 460 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-post-460)已验证 Linux 系统版通过固定 POST 路径撤销授权并重装，[第 461 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-android-461)已验证 Android 模拟器向 Linux 系统版分别交接一条定义或一个空档案。[第 462 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-windows-462)已验证 Windows 系统版的桌面和 Android 模拟器交接及 Linux 个人版三项拒绝。尚未覆盖实体手机和 Windows 个人版复验。隧道定义、档案和令牌的停服交接与重装见[第 429 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-uninstall-429)。代理和书签组合卸载与 Linux 个人版权限拒绝见[第 425 轮](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-uninstall-425)。桌面端组合授权的窗口和 HTTP 测试见[第 426 轮](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-desktop-426)，Windows 系统版桌面授权交接见[第 427 轮](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-desktop-windows-427)。书签、代理和单份定义备份通过[固定 POST 路径](../architecture/RelaxKonOS.Protocol.md#平台卸载授权撤销)撤销授权，授权码只放在 JSON 正文中。[第 463 轮](RelaxKonOS.StatelessApplications.Acceptance.md#revocation-post-463)已在 Linux 系统版复验三类撤销，个人版已验书签及代理权限边界。[第 464 轮](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-android-464)已验证 Android 模拟器向 Linux 系统版交接失联订阅和停用档案。[第 465 轮](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-inventory-465)修复首次打开代理页登记 Mihomo 安装身份的问题，并复验空主机清空和既有台账保留。[第 466 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-revocation-466)已在 Windows 系统版复验书签、代理和备份的撤销接口与 Android 代理组合交接。[第 467 轮](RelaxKonOS.StatelessApplications.Acceptance.md#desktop-bookmarks-467)已验证桌面浏览器向两种系统版交接账号书签。[第 468 轮](RelaxKonOS.StatelessApplications.Acceptance.md#desktop-proxy-468)已验证桌面代理向两种系统版交接，并复验 Windows 系统版桌面和 Android 模拟器的备份交接。每个目标独立提交，后续失败保留已完成项。清空前还要复核其他台账及全部阻塞项。见[代理记录授权](../applications/RelaxKonOS.ProxyManager.Design.md#平台卸载时删除指定代理记录)。

主机迁移 45 在 Core 启动时登记平台数据树内的自定义 Git 构建目录。离线清空同时检查默认目录和历次登记，按[构建台账](../applications/RelaxKonOS.GitClient.md)区分未决操作、构建凭据和已结案历史，绑定目录身份及原始台账内容。停用模块或改回默认路径不会取消保护。登记仅覆盖迁移后实际启动时的配置，不追溯已经丢失的历史路径。

Git 的两种移除均需在对应的构建目录处于启用状态时单独评审并确认。仅有回执和防重复派发记录的台账可以随平台数据清空。清空后无法再查询这些回执，也不再保留原幂等键。保留数据卸载可使用[专用卸载授权](../applications/RelaxKonOS.GitClient.md#构建记录与卸载授权)，由停机后的卸载协调器逐项核对、移除并记录回执，未选中的业务记录继续保留。

| 安装模式 | 构建源凭据 | 已结案历史 |
| --- | --- | --- |
| LinuxSystem | [配置复位、在线移除、重启查回执](RelaxKonOS.StatelessApplications.Acceptance.md#git-removal-633) | [移除、重启、旧键拒绝](RelaxKonOS.StatelessApplications.Acceptance.md#git-history-636)，[桌面命令联调](RelaxKonOS.StatelessApplications.Acceptance.md#git-picker-639) |
| LinuxUser | [同名重建与保留重装](RelaxKonOS.StatelessApplications.Acceptance.md#git-removal-633) | [保留重装、回执与旧键拒绝](RelaxKonOS.StatelessApplications.Acceptance.md#git-history-637) |
| WindowsSystem | [保留重装与在线移除](RelaxKonOS.StatelessApplications.Acceptance.md#git-removal-635) | [停服前拦截与重启查回执](RelaxKonOS.StatelessApplications.Acceptance.md#git-history-640) |
| WindowsUser | 待非提权桌面和专属 Helper 的 UAC 验收 | 待同机验收 |

表中历史接口使用已结案样本。[私有 BuildKit 实机验证](RelaxKonOS.StatelessApplications.Acceptance.md#git-history-636)单独覆盖实际构建、移除后镜像保留和防重复派发。

[第 588 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-storage-588)验证主机迁移 44 登记平台数据树内的自定义 Nginx 目录，恢复默认配置后仍按原登记阻止误清空。非空目录、不可核实的路径和已批准后的目录替换分别触发保留、未决或修订不符。此项不会赋予卸载器清理站点的权限。[第 591 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-storage-windows-591)已在 Windows 系统版复验配置重置、保留重装和独立移交站点后的清空。

平台的卸载和清空路径由各平台安装引擎校验与执行。[主库 45 版回归](RelaxKonOS.StatelessApplications.Acceptance.md#schema-634)已覆盖 Docker 停用与重新启用、SMB 权属数据库检查和离线清空。数据根内的[受管 Nginx 存储](../applications/RelaxKonOS.WebServerManager.Design.md#平台清空与受管-nginx)即使缺少标记也独立阻止清空。[第 435 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-preview-435)核对桌面和 SSH 预览。`check-data-purge` 调用 `UninstallPlanCoordinator.ReviewPlatformPurge`（基于 `BuildPlan`）生成只读清空计划，覆盖平台数据根下两个默认及已登记的自定义 Compose 目录、数据库与模块未决事务、受管证书材料与记录。计划修订纳入 Server 数据目录及其祖先身份、SQLite 主库/WAL/回滚日志整文件摘要（基于已核对身份的文件句柄，原地等长改写也会改变修订；共享内存与锁文件核对身份）、模块状态/锁/包操作以及证书、WebServer、Compose JSON 台账的身份与内容摘要，拒绝多重硬链接与路径替换。首次只读打开正常关闭的 WAL 数据库时，仅在辅助文件此前不存在、新 WAL 在前后检查均为零字节且主库身份一致时接受新文件对。显式组件清理复用 `ExecuteAsync` 的阶段执行与回执，在每次调用前后复核固定目录、文件身份与字节，变化时中止并保留现场。跨进程续跑目前覆盖部分明确的回执核验失败及 Linux 系统版和两种 Windows 模式首项程序删除授权前的清空复核拒绝。书签的第 6 阶段已在[第 423 轮](RelaxKonOS.StatelessApplications.Acceptance.md#bookmark-uninstall-423)完成两个系统版和 Linux 个人版的授权、停服、卸载与重装验收。

模块停用和平台清空在各自 SQLite 只读事务内读取主库表清单，要求迁移记录及所需的 Docker、防火墙操作台账、防火墙规则责任表（存在记录时按 `firewall.responsibilities` 保留）和 `bookmarks` 表均为名称与定义一致的普通表。平台清空同时两次核对平台数据树内的代理状态目录、操作文件身份与摘要，独立保留入站授权、Mihomo 发布与配置、代理配置/发布选择（`proxy.profiles`）、订阅（`proxy.subscriptions`）以及非空的默认或已登记自定义部署/备份目录（`application-deployments.state`，宿主启动时经迁移 39 登记自定义部署与备份目录，配置切换不移除旧登记）。启动失败留下的模块启动标记也会阻止清空。

Windows 安装与卸载脚本在提权完成后、读取安装记录前创建命名互斥对象（系统版按整机、个人版按用户 SID 隔离，跨会话共享），对象已存在时拒绝继续。Windows 两种模式在互斥锁内将当前发行版 Server 复制到随机临时目录启动独立卸载协调进程，避免锁定待删版本目录；引擎核对目录卷号与文件编号、版本链接、安装记录与主程序摘要（系统版另绑定服务命令、账户与启动类型），分步确认 Guardian 交接/删除与平台程序移除，退出后回收临时目录。

Tailscale 模块停用与平台清空复用同一台账检查：未结案、缺库或缺待处理标记时阻止禁用启动或平台清空，现有目录与库摘要参与清空修订，卸载器不更改节点登录状态（见[Tailscale 设计](../applications/RelaxKonOS.Tailscale.Design.md#平台清空与未决回执)）。平台清空同时只读复核[任务编排](RelaxKonOS.TaskOrchestration.Design.md#to-03-未结案任务与平台清空2026-12-28)的独立 SQLite 库，未结案运行、未知格式、缺表或异常日志均阻止清空，卸载器不取消任务也不解密台账。

清空前，协调器在停服后建立台账基准，每项删除前再次复核；程序移除前保存重装身份与允许保留的证书策略，程序移除后标记原安装记录为已卸载；若此时发现新未决事务则数据清空失败并保留已确认的程序移除回执，排除后可按原身份重装，成功清空时随数据一同删除。

Linux 系统版生命周期引擎独占 `/run/relaxkonos-bootstrap.lock`，从首次预检到退出全程持锁，并在停服前、停定时器后、停 Core 后及删服务/程序前复核同轮修订（路径、选择项、目录权限、文件大小/时间、systemd 单元与环境文件身份），发现替换或待重载单元即停止。Linux 个人版对四个 XDG 根解析真实路径（禁止相同、嵌套或为文件系统根，禁止控制字符/引号/反斜杠），默认保留数据，不能混用 `--retain-data` 与 `--delete-data`（仅后者可配 `--confirm-delete-data`）。

Linux 个人版由安装引擎持 `launcher.lock` 通过私有管道启动 `coordinate-user-uninstall`，系统版由持 `/run/relaxkonos-bootstrap.lock` 的卸载器按 systemd Server 账户通过私有管道启动 `coordinate-system-uninstall`。明确清空时，停服前先运行 `check-data-purge`，停服后在协调器内重新建立清空基准（含 SQLite、模块、证书与自定义证书目录、WebServer、Compose 目录及 JSON 台账内容），每次删除前复核，漂移时以 `uninstall.user_purge_drift` 失败。系统版移除平台配置前将原身份三字段保存到仅 root 可读的 `deployment/server.env`（确认清空时一并移除），显式第三方组件由平台计划调度嵌套的组件计划与回执，校验失败阻断平台移除。两种 Linux 引擎与桌面预览均核对挂载来源与目标（允许 `systemd-nspawn` 在 `/proc` 上带 `//deleted` 的 tmpfs 临时文件，但同文件系统仍拒绝）。校验完成后输出 `uninstall-execution <JSON>`（区分 `completed`、`failed`、`notExecuted`），步骤失败即停，不自动回滚。

1. **平台程序**（`RemovePlatformBinaries`）
2. **平台数据**（`RemovePlatformData`）
3. **独立执行器**（`RemoveIndependentExecutors`，脚本支持 `--keep-guardian`/`-KeepGuardian`）
4. **显式第三方组件**（`RemoveComponents`，默认保留业务数据）
5. **显式逐项确认的业务数据**（`DestroyBusinessDataIds` + `ConfirmedBusinessDataIds`）

### 5.2 四类强制阻断规则

本地组件清理命令必须由卸载脚本显式传入非空清单。无选择时卸载脚本不启动清理命令。直接调用时缺少清单、空项、重复或未知名称会在启动前以 64 拒绝。环境变量不能补充目标或修改维护数据根。处于模块恢复模式时拒绝清理并返回 66。

存在任意阻断项时 `CanExecute == false`，脚本在破坏前返回 `exit 66` 且零服务被停：

| 阻断类别 | 触发条件 |
| --- | --- |
| `PlatformBinaryDependency` | 保留的持续任务或独立执行器（如 Guardian）仍指向待删平台二进制、Helper、环境文件或工作目录；或移除安全强制任务执行者前未交接/撤销 |
| `PlatformDataSafety` | 存在未核对事务（`UnresolvedTransactionIds`）；保留组件/业务数据的加密密钥仍由平台独占；保留目录嵌套在平台数据清理根内（如 `managed-mihomo`、`databases`） |
| `ComponentSafety` | 目标身份不明、缺少可信归属或安装收据校验未通过；状态不可读；存在未处理的共享依赖者 |
| `BusinessDataSafety` | 缺少逐项显式确认；存在活跃共享引用；目标修订漂移；前次清理回执不完整 |

协调器将组件程序和组件数据分别处理。即使明确选择移除组件，也必须保护其保留目录和独占密钥。平台程序与数据清理根不能覆盖保留资源，待销毁的业务数据项之间不能重叠。计划按目标操作系统识别路径，拒绝相对路径、文件系统根与不明确的层级。该检查只能证明路径字符串之间的关系，执行时仍须核对真实目录、文件标识及挂载关系。

平台计划在停服前绑定规范顺序的组件清单。Linux 个人版只允许空清单。其他引擎冻结写入时只为选中的组件保留所需的 Helper，复核安装修订和独立性后，再发起一次完整维护请求。第 4 阶段记录批次目标 `batch.<清单>`，确认清空时在调用前再次核对停服后的数据修订。第 5 阶段核对本次进程提供的摘要和逐项回执，归档后停止 Helper。批次内的部分成功以组件回执为准。外层回执区分组件执行失败与回执核实失败，均阻止移除 Guardian、平台程序和数据。业务记录删除仍独立执行。

组件维护的 ComponentCleanupDriver 在调用组件前由 UninstallPlanCoordinator.ExecuteAsync 顺序完成独占意图、复核修订、检查范围与保留条件。修订绑定本轮操作号、回执路径、目录身份和规范顺序的组件名。驱动只接受同一进程内的原始计划。组件回调仍须核实原生归属和安装凭据，计划修订不代表已核对原生文件内容。该驱动禁止执行平台卸载、移除独立执行器或销毁业务数据。平台脚本仍负责其他维度。

每个组件分别记录执行与核实阶段。中途明确失败时列出已完成、失败、未执行的阶段及目标。只有所有阶段都完成时才签发与最终回执字节绑定的完成证明。两端脚本还要核对 Execution 的计划号、修订号、阶段顺序、目标、成功状态和空失败列表。此流程不允许从重试回执跳过核验。

组件清理在执行第一项前独占创建 server/deployment/pending-transaction.json，写入操作号和完整的有序选择并刷盘。回执先发布空的未成功状态，逐项替换。只有最后一项也成功后才标记整体成功。未决标记和每次检查点共用操作号。Linux 刷新文件及对应目录，完成后再清除未决标记。仅在维护进程成功退出并提供本次完整回执的 SHA-256、组件清单和逐项结果均核对通过时，卸载器才归档同一份回执字节并继续删除程序或数据。该核对依赖本机受信维护进程，不能代替五维计划授权。明确返回失败时保留失败回执并停止后续步骤。进程被强停、执行抛出异常或回执写入失败时保留未决记录。系统版和 Windows 个人版的显式组件清理在停服前同时检查数据根和 server 下的部署记录，保留数据也检查。桌面本机和 SSH 预览单独列入该条件。

[第 422 轮](RelaxKonOS.StatelessApplications.Acceptance.md#uninstall-staging-422)在两个系统版复验平台卸载器归档组件回执发生 I/O 错误时清理当次临时副本，保留本地组件回执供核实。Linux 授权记录发布也执行相同的临时文件清理。未决记录仅证明存在未核实操作。管理员应在原机器核对操作号和清单、组件原生状态、组件自身的恢复记录及已落盘的步骤回执，核实前禁止重放或清空。没有自动结案或整机断电后的文件系统持久性保证。已知失败后的重试仍依赖组件自身的幂等性，完整计划的逐项断点恢复尚未接入安装脚本。

显式组件预检同时接收安装数据根与完整选择：保留数据时选择 Mihomo 也须核实组件根、数据根与 `server` 下的残留；停服后在维护锁内先查完整清单，执行到 Mihomo 时再查一遍，预检已识别残留时不先移除同批 FRP 与 Nginx。显式组件清理与模块启动分离：停服前只读核对模块状态、清理时在宿主锁内重查，不消费包启动标记、不执行回滚、不改写模块状态或权限。无论是否显式选择 Mihomo，包含其受管/引擎/运行记录的平台数据均阻止清空（维护进程只做残留检查，不删受管运行时）。

Linux 系统版清空前检查数据根及其 `server` 子目录下的 `postgresql-control` 与 `mysql-control`：仅允许空目录或单个空闲零字节、root 所有且无硬链接的普通 lock 文件；实际卸载器检查文件锁，SSH 预览只查元数据。

显式选择或未选择 SMB 时均须核实共享路径与归属：
- **Linux 系统版**：无受管共享生产入口，仅当无专属配置/标记、无未决操作、无归属/安全台账且原生来源（`smbd.service`、运行进程、受控配置、`testparm` 投影与私有挂载命名空间）可完整核实时，才确认待移除集合为空，不删除外部共享；独立或无法验证的 `smbd`、隐藏进程表、独立挂载入共享下级或重定向配置均阻止清空。
- **Windows 系统版**：独立检查持久配置、活动磁盘共享及隐藏共享的规范路径与卷 GUID 路径，停服前和删除阶段重查；仅当无重叠、原生引用可核实、操作已结案且归属/安全台账为空时才可完成维护。个人版跳过系统 SMB。
- **挂载边界**：Linux 系统与用户卸载器按当前挂载命名空间的设备号、源路径与挂载点核查删除范围；共享名、路径与配置内容不进入预览响应。

SQLite 互斥与离线清空核验：
- 宿主迁移 37/38/40 分别把 Docker 引擎启停、代理变更（`docker_proxy_operations`）与独立构建纳入全机互斥与清空检查；未决期间拒绝模块停用与平台清空。
- `module-management` 目录、`host.lock`、`state.json` 不可核验、存在启动标记或未完成操作时阻止清空（停服后重查）。
- 离线清空检查同时核对数据库目录父目录下的 `docker-compose` 与 `compose` 两个位置、[登记的自定义 Compose 目录](../applications/RelaxKonOS.DockerManager.md#平台清空时保护-compose-源文件)，以及 SQLite 之外的证书、扫描与 WebServer JSON 台账（未部署检查点、未决撤销/密钥恢复、挑战清理、台账损坏或矛盾均阻止清空）。
- 离线命令 `RelaxKonOS.Server check-data-purge <绝对数据库目录>` 只读打开 `relaxkonos.db`（不启动宿主、不迁移、不解密），在单读事务内用 `PRAGMA main.table_list` 核对 27 张必需表、2 张按需可选表（`p4_task_claims`、`db_backup_claims`）及 4 张 FRPC 表（拒绝视图/虚拟表/影子表/大小写不符），校验所有未决操作、FRPC 状态（仅允许 `Ready`/`Verified`/`Rejected`/`Restored`）、订阅草稿状态与备份 64 位大写十六进制清单摘要。核验通过返回 `0` 与 `purge-check-ok`；阻断时返回 `66` 并输出 `purge-blocked` 与按序去重的 `retained=<id>` / `unresolved=<id>`（安装引擎仅展示单行、单项 ≤ 64 字符且最多 64 项的拒绝详情，详见[卸载预检处置](../../deployment/README.md)）。

### 5.3 失败即停 8 阶段执行顺序

计划生成时复制所选清单，区分大小写，拒绝清单外的执行器、重复项与无对应目标的确认。宿主修订、资源身份不完整或重复，以及销毁目标没有有效修订时，计划不可执行。移除平台程序时，保留任务须有独立执行器证明并能在清单中定位。存在共享依赖时，依赖方必须先于被依赖组件移除，避免中途失败留下失去依赖的服务。第七阶段的每个独立执行器单独执行并以 executor.<ID> 记录结果，仅当显式选择平台程序时才执行 platform.binaries。仅移除执行器不能触发平台程序删除。Linux 两种安装模式已使用协调器执行第 1 至 3、7 和可选的第 8 阶段。Linux 系统版和 Windows 两种模式将显式组件批次纳入第 4、5 阶段。[第 419 轮](RelaxKonOS.StatelessApplications.Acceptance.md#component-batch-419)验证两个系统版的空组件批次、保留重装和清空。Windows 的 Guardian 选择也由同一个平台协调器调度，本机引擎核对服务与文件并执行。

```mermaid
flowchart TD
    S1["1. FreezeConflictingWrites\n冻结冲突写入"] --> S2["2. ReverifyPlanRevision\n复核计划与宿主修订"]
    S2 --> S3["3. VerifyRetainedIndependence\n核验保留项独立性"]
    S3 --> S4["4. ProcessExplicitComponents\n处理显式选择的第三方组件"]
    S4 --> S5["5. VerifyComponentReceipts\n逐项核对组件清理回执"]
    S5 --> S6["6. ProcessExplicitBusinessData\n销毁逐项确认的业务数据"]
    S6 --> S7["7. RemovePrograms\n移除无依赖平台程序与已选执行器"]
    S7 --> S8["8. CleanPlatformData\n清理已确认平台数据"]

    S1 -. 失败即停 .-> Halt["中止后续破坏性步骤\n保留恢复材料\n回执区分 Completed / Failed / NotExecuted"]
    S4 -. 失败即停 .-> Halt
    S6 -. 失败即停 .-> Halt
```

`recoveryMaterialPreserved` 表示本计划尚未批准清空平台数据。第 8 阶段发出批准前置为 false，即使没有收到引擎的成功确认也保持 false。成功清空同样返回 false。四种安装模式的卸载器均独立核对实际收到的第 8 阶段批准与布尔值是否一致。批准前拒绝和批准后删除失败都可能显示为同一阶段失败，不能只凭阶段名称判断可恢复性。回执标记为 false 或存在已完成的清空步骤时，协调器拒绝用该回执重放。true 不能证明外部文件完好，也不恢复已经提交的第 6 阶段业务删除。[第 558 轮](RelaxKonOS.StatelessApplications.Acceptance.md#linux-approval-558)在 Linux 两种安装模式复验了程序删除中断和已批准清空后的数据删除中断。

协调器重试先核对前次回执的计划号、修订、步骤顺序、目标、状态和完整性。冻结写入后还要求执行驱动以本地授权记录核对计划和最新回执。已完成的不可逆项标记为 `SkippedAlreadyCompleted`，本次重试若在更早的修订检查失败也保留这些记录。[Linux 系统版已验证](RelaxKonOS.StatelessApplications.Acceptance.md#uninstall-retry-420)一种有明确失败回执的续跑路径。Windows 系统版和个人版也已接入回执核验失败后的受限续跑。Linux 个人版不接受显式组件批次。书签可与组件批次、程序、独立执行器及平台数据组合，带书签的计划不允许跨进程续跑。

Linux 系统版撤下服务单元后先断开当前版本。删除程序目录返回失败时复核当前版本联接未恢复，按数据根、安装记录与重装身份的设备号、文件号、权限、属主、大小与状态变更时间检查替换。匹配时更新为未安装，允许核对后同版本重装，不继续删除数据。[第 439 轮](RelaxKonOS.StatelessApplications.Acceptance.md#system-program-439)验证了明确返回失败后的重装。

Linux 系统版清空时保留安装登记和重装身份到最后，按项检查删除结果。先清普通数据与部署辅助文件，再清 Server 目录。保留独立 Guardian 时继续核对服务是否运行。根目录或部署目录仍有意外条目时不进入最后两项删除。[第 437 轮](RelaxKonOS.StatelessApplications.Acceptance.md#system-partial-437)分别在 Linux 系统版和 Windows 系统版核对不同失败点后的身份与数据。

Linux 系统卸载器持部署锁，将安装修订、操作号、保留选择、Guardian 选择和有序组件清单写入 root 私有的 `/var/lib/relaxkonos-deployment/uninstall.json`。原子替换前刷盘，替换后刷新目录。新计划使上一个续跑授权失效。仅在核实协调器退出码和阶段结果后才将最后一次回执及本进程获得的组件完成凭据写入完成记录，完成记录也可能是失败结果。

如果本次组件维护已完成，平台在核实组件回执阶段明确失败，且原清单只有 SMB 或 Mihomo 检查，管理员可按[卸载说明](../../deployment/README.md#linux-系统版续跑)显式指定同一计划。先核对清单、安装修订、本地回执和权限，再通过私有管道提供上一份回执。冻结写入后再次核对授权文件摘要及组件回执并将授权切换为执行中。仅跳过已完成的组件批次，重新核对逐项回执，重新建立停服后的清空基准。另支持清空复核发现变化、尚未批准第一项程序删除时的原计划续跑。[第 432 轮](RelaxKonOS.StatelessApplications.Acceptance.md#program-retry-432)验证了 Linux 系统版、Windows 系统版和个人版管道。只接受首项 `RemovePrograms` 的 `uninstall.system_purge_drift`，不接受保留 Guardian 或业务记录授权。无组件检查时要求前三步完整，有纯检查批次时还要求原批次和核验两步均成功。续跑时重新停写、重新核验保留项和回执并逐次请求删除批准。没有完整失败回执、存在未决记录、计划范围变化或已执行程序删除时拒绝续跑。需要信任本机管理员和文件系统，未防范整机快照被同步回退。

Linux 系统版在清空获准后将主库、已有的独立安全审计库及事件告警库和各自的非空日志写入[根用户专用临时副本](../../deployment/README.md#核对清空结果)。安装记录绑定原服务账号和文件摘要。若 Server 数据目录移除中断，重装按原安装身份核对同次暂存与现存文件，只补回缺失项，恢复到服务账号名下。清空成功不保留副本。[第 472 轮](RelaxKonOS.StatelessApplications.Acceptance.md#system-sqlite-recovery-472)验证三库缺失后的重装、服务账号完整性检查和新计划清空。[第 473 轮](RelaxKonOS.StatelessApplications.Acceptance.md#system-sqlite-journals-473)验证事件库已提交的 WAL 与审计库未提交的热回滚日志在删除中断后均能补回，事务结果与原提交一致。

Linux 个人版在旧版本目录与登记仍在时，可从同版本完整包执行 [repair](../../deployment/README.md#核对清空结果)。包内清单校验后按文件替换 Server、Guardian、用户启动器和清单校验脚本，拒绝重定向的目标，避免截断具有其他硬链接的原文件。修复按文件发布，整个目录没有事务保证。

Linux 个人版获准清空后先按[第 450 轮](RelaxKonOS.StatelessApplications.Acceptance.md#database-reinstall-450)的方式在未安装登记中绑定停服主库、已有的审计库、事件库及各自非空 WAL、回滚日志的组合摘要。缓存清理后、删除 Server 数据目录前，在私有状态根同步写入[临时数据库副本](../../deployment/README.md#核对清空结果)。若目录移除中断，使用发行包重装时按原安装身份和密钥摘要复核整组文件。只补回已缺失的文件，不覆盖被改写的文件。通过整体摘要复核或原目录删除成功后移除副本。此机制不恢复其他目录和密钥。[第 470 轮](RelaxKonOS.StatelessApplications.Acceptance.md#sqlite-recovery-470)已在 Ubuntu 临时 HOME 复验主库缺失、暂存损坏、现存文件变化与新计划清空。[第 476 轮](RelaxKonOS.StatelessApplications.Acceptance.md#linux-user-databases-476)补验同次清空中断后三库及非空 WAL、热回滚日志的恢复。

Linux 个人版通过[启动器续跑](../../deployment/README.md#linux-个人版续跑)。只允许清空时第一项程序删除批准前的 `uninstall.user_purge_drift`，未安装 Guardian 时核对平台程序，移除 Guardian 时核对执行器。不带任何组件或业务数据授权。启动器持有生命周期锁，核对私有目录、文件归属与权限、单链接、计划号和修订，停服后核对回执摘要并消费。协调器复验所有步骤，无跳过项。[第 433 轮](RelaxKonOS.StatelessApplications.Acceptance.md#user-retry-433)覆盖启用和停用 Guardian。

Windows 个人版交接书签或历史时，停服脚本核对运行记录中的路径与进程路径一致，在发送退出信号前取得进程句柄，等待正常退出并核实退出码。无法确认正常退出时保留运行记录，中止交接。单独卸载平台程序时仍由原有停止流程处理。[Windows 个人版书签与历史](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-browser-653)已在非提权桌面验收。

Windows 系统版停止运行中的平台服务前取得进程句柄并再次核对服务登记和进程号，服务报告停止后还须确认原进程已退出。Windows 移除程序时先保存重装身份，移除平台服务和启动登记，断开已核实的版本与数据目录联接。在递归移除程序文件前登记为未安装，避免文件占用导致重装被旧登记阻止。未完成的程序移除会阻止数据阶段，不签发原计划续跑授权。

Windows 直接调用卸载脚本时可用 [ResumePlan](../../deployment/README.md#windows-组件回执续跑) 接续。系统版允许纯 SMB 与 Mihomo 检查，个人版仅允许 Mihomo。安装根下的 `uninstall-retry.dpapi` 在第 5 阶段明确核验失败，或第 7 阶段授权前因清空复核变化而拒绝第一项程序删除，且回执通过核实时创建。后一种可以不选组件，要求没有业务记录授权、未保留 Guardian 且没有已完成的程序删除。当前 Windows 账户通过 DPAPI 保护原计划号、批次、完成凭据与失败回执，并将安装修订作为附加熵。该修订含安装配置、数据根、服务登记和卸载选择。协调器启动时与停写后均核对本地记录及组件回执。停写后消费授权，新卸载也会在停写前撤销上一次授权。只有再次明确失败才可签发新的授权。正常清空后组件回执仍位于外部归档目录。该机制不能抵抗同一账户整体恢复旧文件。

ServerCenter 只读预览（覆盖 LinuxSystem / WindowsSystem / WindowsUser / LinuxUser 四种安装模式）与卸载脚本保持一致的解耦规则与启动器/引擎 SHA-256 摘要校验。

Windows 系统版的本地和 SSH 预览单独核对续期服务的 LocalService 账号、当前版本路径及精确参数。普通服务名称查询不能代替卸载归属检查。

Linux 系统版 SSH 预览还会分别核对 Docker 独立监测服务与代理凭据到期服务。两者和 Core 使用同一个程序。[只读采集](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/LinuxUninstallFacts.py)检查单元路径、首行标记、文件权限、服务账号、当前版本及完整启动参数。运行中还需核对主进程用户、启动时间、可执行文件身份和命令行。已停止时要求主进程号为零。两次采集不一致则放弃本次结果，无法核实的项目显示未知。无需额外登录服务或提升 SSH 账号权限。没有进程读取权限时不能承诺服务会被移除。

桌面端在本机 Windows 和 SSH 卸载预览中，按名称检查代理配置、状态及各自的入站子目录。保留的入站密文、授权头、未完成的写入和代理发布文件会阻止清空。Linux 系统版还检查 `/etc/relaxkonos/proxy` 里的授权头。目录无法核实时不能判定可清空。预览还会核对空入站账本的回执与校验文件是否成对出现在指定目录，单独残留或处置未完成时阻止清空。预览不读取上述文件内容，执行时仍须通过离线摘要校验和清空预检。见[第 506 轮](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-preview-506)和[回执配对预览](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-preview-509)。

[第 440 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-orphans-440)已验 LinuxUser 重装。定义备份的保留策略通过私有账本登记待清理文件，只清理文件身份和密文摘要匹配的单个对象。清单丢失后的启动和重装会保留孤立密文与暂存残留，清空平台时继续按 `application-deployments.state` 阻断。详见[备份恢复契约](../applications/RelaxKonOS.BackupRecovery.Contract.md)。

桌面本机与 SSH 卸载预览核对 Windows 两种模式数据根的 `deployment/.purge-sqlite`，SSH 预览还核对 Linux 个人版状态根、系统版数据根的 `.purge-sqlite`。已安装状态下出现这一项时，保留卸载和清空均按范围不符处理。只取元数据，不跟随链接、不传输文件内容或路径。读取失败时标为未知，两次观察结果不一致时放弃本次预览。

桌面卸载预览在 Windows 本机与两种平台的 SSH 采集脚本中检查默认部署、备份、隧道和代理档案存储。目标包括 Server 下的 `application-deployments`、`backup-recovery`、`tunnels/frp`、`tunnels/recovery`、`runtimes/frp/frps`，以及平台数据根下的 `privileged-runtimes/frp`、`runtimes/frp` 和 `proxy/config/profiles`（Windows 的代理目录名为 `Proxy`）。非空时预告清空会被拒绝。预览不打开业务文件，不读取数据库登记的自定义路径。实际卸载仍由引擎复核全部阻断项。

[桌面影响评估](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/UninstallImpactEvaluator.cs)将运行中的 Docker 监测服务列入平台停机步骤，在移除系统集成时删除其服务注册。已停止的仅列出注册移除。代理凭据到期服务与 Helper 一同在系统集成阶段停止。两种 Linux 系统版数据保留选项都适用，个人版不检查这两项系统服务。[第 408 轮](RelaxKonOS.StatelessApplications.Acceptance.md#worker-preview-408)复验真实服务启停、归属异常与保留重装，[第 409 轮](RelaxKonOS.StatelessApplications.Acceptance.md#worker-ssh-409)验证桌面 SSH.NET 客户端和内嵌采集命令。[第 410 轮](RelaxKonOS.StatelessApplications.Acceptance.md#worker-uninstall-410)确认 LinuxSystem 卸载引擎遇到标记或服务账号不符会在停服前退出。清空流程收到程序移除确认后复查部署修订与停机状态。

Linux 系统版 SSH 预览分别列出证书续期、PostgreSQL 备份和订阅刷新三组定时器与服务。只有核对系统单元路径、文件权限与首行标记、加载状态、定时器目标、当前版本执行命令并确认无在途服务后，才预告停止活动定时器和删除关联单元。执行命令及单元内容留在宿主上。预览前后重复核对三组状态。无法读取归属时显示未知，不能因此认定卸载安全。

---

### 5.4 实机验收证据

按应用、安装模式、平台与发行包摘要分类的逐轮实机验收记录统一维护于 [RelaxKonOS.StatelessApplications.Acceptance.md](RelaxKonOS.StatelessApplications.Acceptance.md)（含 LinuxUser 独立目录脚本 `Tests/Deployment/linux_user_stateless_acceptance.sh` 与 Squid 隔离脚本 `Tests/Server/run-squid-isolated-linux.sh` 的实测记录）。

#### 第 6 阶段可独立选择的业务数据

表中轮次链接对应安装、授权、执行与重装的验收范围。“宿主不支持”表示该模式不提供对应业务能力。“未开放”表示没有可执行的独立删除入口。“待验”表示引擎已接入，缺少该模式的完整实机记录。[Windows 账号移除验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)的 Git 构建记录双授权、书签与历史联合场景、书签与出站代理或隧道联合场景、定义备份单份和多份交接、Compose 单项目和双项目交接、单个保留模板实例的默认目录交接与独立秘密目录占用恢复、双叶证书交接场景已支持两种模式。系统版使用独立临时账号，个人版使用非提权桌面的本地实例所有者账号。[第 500 轮](RelaxKonOS.StatelessApplications.Acceptance.md#personal-browser-500)已验证真实停服信号、授权封存和两项数据库提交，机器操作使用测试替身。[第 501 轮](RelaxKonOS.StatelessApplications.Acceptance.md#personal-browser-501)用 562 包内脚本和协调器复验通过。[第 557 轮](RelaxKonOS.StatelessApplications.Acceptance.md#purge-approval-557)用 659 包核对了个人版清空批准前后两类范围拒绝。[第 582 轮](RelaxKonOS.StatelessApplications.Acceptance.md#personal-browser-582)在隔离 Windows 上使用 695 包验证了两种 PowerShell 的停服交接和范围拒绝。[第 599 轮](RelaxKonOS.StatelessApplications.Acceptance.md#personal-backup-599)用 719 包复验书签、历史和两份备份联合交接，核对未选密文与重放拒绝。书签、历史和备份各自的交互式 UAC 与重装实测见下表，三者同批交接仍只有跨进程结果。[个人版异常分支测试](../../Tests/Deployment/WindowsPersonalBrowserChecks.ps1)仅核对进程归属、监听、预检连续性和回执判断。单项通过不代表应用的所有状态都可清除。

| 业务目标 | Linux 系统版 | Windows 系统版 | Linux 个人版 | Windows 个人版 |
| --- | --- | --- | --- | --- |
| 当前账号书签集合 | [423](RelaxKonOS.StatelessApplications.Acceptance.md#bookmark-uninstall-423) | [423](RelaxKonOS.StatelessApplications.Acceptance.md#bookmark-uninstall-423)、[运行中 Nginx 与书签组合](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-bookmarks-479)、[499](RelaxKonOS.StatelessApplications.Acceptance.md#windows-browser-499) | [423](RelaxKonOS.StatelessApplications.Acceptance.md#bookmark-uninstall-423) | [书签与历史联合卸载](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-browser-653) |
| 当前账号历史集合 | [482](RelaxKonOS.StatelessApplications.Acceptance.md#history-system-482) | [482](RelaxKonOS.StatelessApplications.Acceptance.md#history-system-482)、[499](RelaxKonOS.StatelessApplications.Acceptance.md#windows-browser-499) | [481](RelaxKonOS.StatelessApplications.Acceptance.md#browser-history-481) | [联合卸载与重装](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-browser-653) |
| Git 构建源凭据与已结案历史（分别授权） | [双授权](RelaxKonOS.StatelessApplications.Acceptance.md#git-uninstall-641) | [双授权](RelaxKonOS.StatelessApplications.Acceptance.md#git-uninstall-642) | [双授权](RelaxKonOS.StatelessApplications.Acceptance.md#git-uninstall-641) | [双授权](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-652)、[单条历史在线移除](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-history-665) |
| 出站代理档案与订阅 | [平板记录交接](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-records-586)、[425](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-uninstall-425) | [723 联合卸载](RelaxKonOS.StatelessApplications.Acceptance.md#windows-proxy-603)、[平板记录交接](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-win-records-590)、[425](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-uninstall-425) | 宿主不支持 | [非活动配置与孤立订阅](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-proxy-656) |
| 已停止的隧道定义与空档案 | [平板记录交接](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-records-586)、[429](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-uninstall-429) | [724 联合卸载](RelaxKonOS.StatelessApplications.Acceptance.md#windows-tunnel-604)、[平板记录交接](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-win-records-590)、[429](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-uninstall-429) | 宿主不支持 | [停用草稿和空档案](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-tunnel-666) |
| 应用部署定义备份 | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-backup-578)、[双端批量](RelaxKonOS.StatelessApplications.Acceptance.md#backup-clients-564)、[多份备份](RelaxKonOS.StatelessApplications.Acceptance.md#backup-batch-563)、[443](RelaxKonOS.StatelessApplications.Acceptance.md#backup-handoff-443)、[自定义位置](RelaxKonOS.StatelessApplications.Acceptance.md#custom-backup-446)、[共用目录定位后复验](RelaxKonOS.StatelessApplications.Acceptance.md#backup-root-550) | [独立回执](RelaxKonOS.StatelessApplications.Acceptance.md#windows-backup-600)、[实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-win-backup-589)、[双端批量](RelaxKonOS.StatelessApplications.Acceptance.md#backup-windows-565)、[多份备份](RelaxKonOS.StatelessApplications.Acceptance.md#backup-batch-563)、[443](RelaxKonOS.StatelessApplications.Acceptance.md#backup-handoff-443)、[自定义位置](RelaxKonOS.StatelessApplications.Acceptance.md#custom-backup-446) | 宿主不支持 | [占用恢复](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-backup-660)、[在线移除与三选二](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-backup-batch-667) |
| 已下线的 Compose 项目源文件 | [平板自定义目录](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-compose-custom-585)、[实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-compose-577)、[双端多项目](RelaxKonOS.StatelessApplications.Acceptance.md#compose-batch-clients-561)、[多项目](RelaxKonOS.StatelessApplications.Acceptance.md#compose-batch-560)、[455](RelaxKonOS.StatelessApplications.Acceptance.md#compose-handoff-455)、[458](RelaxKonOS.StatelessApplications.Acceptance.md#compose-cross-host-458) | [721 双项目复验](RelaxKonOS.StatelessApplications.Acceptance.md#windows-compose-601)、[双端多项目](RelaxKonOS.StatelessApplications.Acceptance.md#windows-compose-batch-562)、[多项目](RelaxKonOS.StatelessApplications.Acceptance.md#compose-batch-560)、[477](RelaxKonOS.StatelessApplications.Acceptance.md#windows-compose-pipe-477)、[478](RelaxKonOS.StatelessApplications.Acceptance.md#windows-compose-clients-478)，引擎管道模拟 | 宿主不支持 | [双项目](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-compose-669)，模拟管道，真实引擎待验 |
| 单个已保留的模板实例（保留数据卷） | [平板交接](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-deployment-587)、[独立秘密根](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-split-552)、[自定义部署根](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-custom-549)、[单服务](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-linux-536)、多服务[桌面](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-managed-desktop-547)与 [Android 模拟器](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-managed-android-548) | [722 模拟引擎](RelaxKonOS.StatelessApplications.Acceptance.md#windows-instance-602)、[单服务合成台账及只读模拟引擎](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-windows-542)、[模拟引擎下的自定义根](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-windows-custom-551)、[独立秘密根](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-windows-split-553)、[中断恢复](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-locked-555)、[联合卸载中断](RelaxKonOS.StatelessApplications.Acceptance.md#windows-deployment-batch-559)，真实引擎待验 | 宿主不支持 | [独立秘密目录与恢复](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-deployment-670)，合成台账和模拟引擎，默认目录与真实引擎待验 |
| 叶证书（按张授权） | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-tablet-571)、[双端](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-clients-567)、[多张证书](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-batch-566)、[485](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-485)、[489](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-489) | [725 双证书](RelaxKonOS.StatelessApplications.Acceptance.md#windows-leaves-605)、[实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-handoff-572)、[双端](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-windows-568)、[多张证书](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-batch-566)、[486](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-486)、[488](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-uninstall-488) | 宿主不支持 | [双叶证书](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-certificate-668) |
| 已禁用且无发布、回滚或未撤销订阅引用的入站凭据 | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-inbound-576)、[490](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-490)、[492](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-492) | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-inbound-576)、[491](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-491)、[493](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-493) | 宿主不支持 | 宿主不支持 |
| 无凭据的代理用户 | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-principal-579)、[496](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-496)、[497](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-497)、[498](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-498) | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-principal-579)、[496](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-496)、[497](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-497)、[498](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-498) | 宿主不支持 | 宿主不支持 |
| 单条已撤销入站订阅 | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-subscription-580)、[503](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-subscription-503)、[504](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-subscription-504) | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-subscription-580)、[503](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-subscription-503)、[504](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-subscription-504) | 宿主不支持 | 宿主不支持 |
| 已禁用且无引用的单条入站草稿 | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-draft-581)、[505](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-draft-505) | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-draft-581)、[505](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-draft-505) | 宿主不支持 | 宿主不支持 |
| 空入站账本及其回执封存 | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-handoff-572)、[519](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-uninstall-519)、[双端交接 521](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-handoff-521) | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-handoff-572)、[519](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-uninstall-519)、[桌面交接 520](RelaxKonOS.StatelessApplications.Acceptance.md#windows-retirement-handoff-520)、[Android 521](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-handoff-521) | 宿主不支持 | 宿主不支持 |
| 有 Helper 核验记录的单个已移除 Nginx 保留目录 | [非特权账号恢复](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-resume-611)、[卸载重装和 HTTPS 回执](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-handoff-612)、[桌面与实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-clients-614)、[平板授权后桌面查回执](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-cross-615) | [实体平板](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-nginx-583)、[522](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-retention-522)、[中断恢复 523](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-recovery-523)、[桌面 524](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-desktop-524)、[Android 525](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-android-525)、[首次查询 526](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-inventory-526)、[共享预检](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-sharing-664) | 宿主不支持 | [专属 Helper 和恢复记录](RelaxKonOS.StatelessApplications.Acceptance.md#personal-nginx-607)、[普通桌面分段验收](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-nginx-resume-663)、[共享预检](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-sharing-664)，新版桌面恢复待验 |

[Linux 个人版的宿主能力](../../RelaxKonOS.Server/HostMode/ServerModeResolver.cs)排除了代理、隧道、应用部署、Docker、证书和 Web 服务。[入站发布](../../RelaxKonOS.Server/ProxyServer/ProxyServerService.cs)仅支持系统版。两种个人版不接收入站目标。[第 606 轮](RelaxKonOS.StatelessApplications.Acceptance.md#personal-helper-606)已核对 Windows 个人版专属 Helper 服务移除时保留受保护的站点和运行时样本，Windows 个人版另可授权提权进程单独处置有核验记录的保留目录，需在主机上额外确认 UAC。Linux 系统版对具备初始目录凭据和有效清单的默认受管目录开放独立评审及服务账号离线处置，已验[桌面与实体平板交接](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-clients-614)。

[离线执行器](../../RelaxKonOS.Server/Stateless/OfflineBusinessRemoval.cs)先核对授权组合。按书签、浏览历史、[Git 构建凭据和历史](../applications/RelaxKonOS.GitClient.md#构建记录与卸载授权)、出站代理、隧道、备份、Compose、模板实例、证书、入站目标、Nginx 保留目录的顺序接收，[类别乱序或同一记录重复选择时在打开数据库前拒绝](RelaxKonOS.StatelessApplications.Acceptance.md#business-order-502)。Git 两类记录按传入顺序处理。出站代理、隧道、备份、Compose 和叶证书也各自保持选择顺序。书签和浏览历史可各选一项，其余记录合计最多 16 项。[第 556 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-batch-556)验证了 Linux 系统版书签、历史和多服务模板实例按此顺序执行，各自持有回执。[第 559 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-deployment-batch-559)验证 Windows 系统版联合卸载的中间项中断。重启后须按项核查回执，未执行的入站用户经新授权单独处理。Windows 个人版跳过入站目标。Linux 个人版仅接受书签、浏览历史和 Git 构建记录，[第 641 轮](RelaxKonOS.StatelessApplications.Acceptance.md#git-uninstall-641)已验证凭据和历史双授权。两种系统版及 Windows 个人版中，每份定义备份、每个 Compose 项目和每张叶证书各占一项，模板实例限一项。[第 566 轮](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-batch-566)已验两种系统版按控制 API 的独立授权顺序删除两张叶证书并保留第三张。入站凭据、代理用户、已撤销入站订阅、停用草稿和空入站账本合计限一项。两种系统版和 Windows 个人版可在这 16 个名额内选择一个有受保护核验记录的 Nginx 保留目录。Git 构建记录、备份、Compose、模板实例、证书、入站目标和 Nginx 保留目录只能用于保留平台数据的卸载。销毁模板实例会保留卷。删除某个卷需在重装后单独在线评审和确认。入站目标共用同一代加密账本，新授权会替换旧授权。

[清空预检](../../RelaxKonOS.Server/Stateless/UninstallPlanCoordinator.cs)还会检查运行任务、未决操作、外部资源依赖和保留数据。[已撤销入站订阅的在线和卸载删除](../applications/RelaxKonOS.ProxyServer.Design.md#单条已撤销入站订阅的移除)保留原签发回执。两种系统版的[空入站账本处置](../applications/RelaxKonOS.ProxyServer.Design.md#空入站账本的处置)支持独立在线确认和[卸载专用授权](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-uninstall-519)，保留数据时继续保留防重放回执。[第 508 轮](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-508)已验两种系统版的处置、保留重装防重放及最终清空。[第 510 轮](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-clients-510)覆盖桌面和 Android 模拟器主动取消、重新确认与重装核对。[第 511 轮](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-outcomes-511)和[第 512 轮](RelaxKonOS.StatelessApplications.Acceptance.md#retirement-expiry-512)补充了发布结果和到期任务结案历史的本地验证。[第 514 轮](RelaxKonOS.StatelessApplications.Acceptance.md#runtime-retirement-514)在 Linux 系统版整包验证了独立到期、两种运行时卸载、逐项移除和成功发布的重装重放。[第 516 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-runtime-retirement-516)在 Windows 系统版核对两种固定版本运行时卸载、逐项移除和重装后的操作号。[第 517 轮](RelaxKonOS.StatelessApplications.Acceptance.md#fixed-publication-517)和[第 518 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-fixed-publication-518)已在 Linux 与 Windows 系统版覆盖固定版本发布的拒绝、提交、补偿、原操作恢复和处置后重放。上表没有覆盖含业务数据的整份入站账本、仍在运行的代理配置、整个应用部署数据目录、Linux 自定义 Nginx 存储或缺少核验记录的旧目录的销毁。防火墙责任记录必须先按规则归属处置，不能把它作为普通业务清理项。

## 6. 当前待补齐缺口

### 6.1 代码缺口与实机缺口

“待实机”只涵盖已有入口的场景。某一场景通过后，仍须按平台、安装模式及客户端区分覆盖范围。尚无证据表明已经实现的能力不归入“待实机”。

| 阶段 | 仍需实现或补齐的代码 | 已有实现，待实机或故障复验 |
| --- | --- | --- |
| P1 公共边界 | [第 710 轮](RelaxKonOS.StatelessApplications.Acceptance.md#desktop-cert-scope-710) 覆盖桌面证书操作的回执核对与旧会话取消隔离。[第 711 轮](RelaxKonOS.StatelessApplications.Acceptance.md#cert-clients-711) 补测桌面独立历史窗口、设置换绑与 Android 证书恢复和取消，仍缺设备联测。当前没有确认的新公共契约缺口。各业务域仍需逐项核对生产调用方是否遵循同一作用域和修订规则 | 真实断网后的重连与会话失效，以及证书、Docker 告警和 Nginx 重装回执以外的跨端同步 |
| P2 原生试点 | [第 703 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-ipv6-703)已验 Linux 原生 Nginx 的 IPv4 与 IPv6 单地址族回环发布、同端口跨族冲突和原操作拒绝重放。[第 704 轮](RelaxKonOS.StatelessApplications.Acceptance.md#win-ipv6-704)已验 Windows 系统版两种回环地址、跨族占用与冲突重放、共享监听、证书回滚和中断恢复。仍需扩展可评审字段和外部监听范围。Windows 独立 Nginx 已按[两组工作进程容量](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-slots-648)限制在线编辑，[系统版整包复验](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-capacity-654)已确认 30 个工作进程可连续换代，31 和 32 个进程只读。受管发布已接入[元数据自动恢复](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-metadata-recovery-616)，已接入运行中 Linux 系统包的[重载回执](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-tracked-publication-619)，已验[重载前回退](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-pre-reload-620)。Linux 系统包已支持[无终态时的停服确认](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-publication-seal-622)。Windows 受管实例已接入配置切换前回退和重载待核实状态，已验[停服发布元数据恢复](RelaxKonOS.StatelessApplications.Acceptance.md#win-nginx-publication-623)和[配置切换中断回退](RelaxKonOS.StatelessApplications.Acceptance.md#win-nginx-switch-624)。Windows [进程证据冲突](RelaxKonOS.StatelessApplications.Acceptance.md#win-nginx-status-625)时拒绝判定已停服。[第 677 轮](RelaxKonOS.StatelessApplications.Acceptance.md#managed-nginx-drain-677)已验系统版生命周期重载等待旧工作进程排空。[第 678 轮](RelaxKonOS.StatelessApplications.Acceptance.md#managed-nginx-proof-678)已验重载中断 Core 后按原操作号、配置图和工作进程身份恢复。站点发布已接入相同回执。[第 679 轮](RelaxKonOS.StatelessApplications.Acceptance.md#managed-nginx-withdraw-679)实测运行中撤回停服时创建的记录，重启后按原回执完成元数据交接。[第 680 轮](RelaxKonOS.StatelessApplications.Acceptance.md#managed-nginx-live-680)实测系统版在线首次发布、更新和撤回的回复丢失恢复。[个人版专属 Helper](RelaxKonOS.StatelessApplications.Acceptance.md#personal-nginx-reload-682)已验普通账号重载、回查及配置变化后拒绝确认。[第 705 轮](RelaxKonOS.StatelessApplications.Acceptance.md#personal-tls-705)已验个人版专属 Helper 上两张临时证书往返换绑、SNI 指纹与重载回执。[第 706 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-material-706)已验 Windows 系统版跟踪重载过程中证书和密钥写入拒绝、证书字节漂移使 Core 重启后保持待核实、还原后按原操作号恢复。个人版已验专属 Helper 与文件证书库配合时同路径换证使旧操作失效。[第 707 轮](RelaxKonOS.StatelessApplications.Acceptance.md#managed-cert-publication-707)已验 Windows 系统版站点经正式 API 绑定和更换库内证书，三次 Core 中断后按原操作恢复，撤回后可删除两张证书。其他非发行版实例仍缺切换中断恢复。Windows SMB 缺少支持非空归属清理与共享移除的创建连续性证明 | Windows 个人版 Nginx 完整 Core 发布中断及证书库绑定恢复，以及 Windows Server 上已开放的 SMB 操作 |
| P3 其他原生资源 | Docker 已验[原进程退出但尚未回收](RelaxKonOS.StatelessApplications.Acceptance.md#docker-exited-626)。[systemd 套接字激活时的受限 PID 文件](RelaxKonOS.StatelessApplications.Acceptance.md#docker-activation-627)已验。[Windows 直连原生服务的进程凭据](RelaxKonOS.StatelessApplications.Acceptance.md#docker-peer-628)已接入。[Git 构建已固定本机 Docker 地址](RelaxKonOS.StatelessApplications.Acceptance.md#git-engine-629)，已验[真实 BuildKit 构建、取消与崩溃恢复](RelaxKonOS.StatelessApplications.Acceptance.md#git-buildkit-630)。[Git 构建](../applications/RelaxKonOS.GitClient.md)已固定 Unix 套接字并检查同路径重新绑定，[清理时替换套接字](RelaxKonOS.StatelessApplications.Acceptance.md#git-socket-657)已验。已验[同一监听套接字切换响应进程](RelaxKonOS.StatelessApplications.Acceptance.md#git-responder-675)，[第 676 轮](RelaxKonOS.StatelessApplications.Acceptance.md#git-relay-676)已验每条 CLI 连接的探测与响应中途换手。仍需处理已连接描述符转交后的首个请求、代理内部换后端、缺少可信进程凭据或现场不可读的操作，[第 693 轮](RelaxKonOS.StatelessApplications.Acceptance.md#git-docker-writes-693)已约束同一 Core 的 Git 构建与 Docker 原生评审写入、Compose 和模板任务。[第 694 轮](RelaxKonOS.StatelessApplications.Acceptance.md#git-docker-http-694)在 Linux 系统模式下实测 Git 与 Docker 卷两个登录入口并发提交、冲突后原评审重试和删除后重放。[第 695 轮](RelaxKonOS.StatelessApplications.Acceptance.md#docker-git-http-695)反向实测容器收到停止信号后拒绝新构建，正常退出后接受原请求。[第 696 轮](RelaxKonOS.StatelessApplications.Acceptance.md#engine-core-696)已验同一 Linux 网络命名空间内两个独立 Core 的双向 HTTP 冲突以及 Windows 测试进程退出后的释放。[第 697 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deploy-build-697)实测普通应用部署拒绝在 Git 取源时排队，同键重试成功，移除应用保留构建镜像。[第 698 轮](RelaxKonOS.StatelessApplications.Acceptance.md#detached-volume-698)已验独立删除保留卷与构建冲突、无关命名卷、停止容器的卷引用和绑定路径。外部调用、不同网络命名空间与异常退出后的原生残留任务仍需单独处理。[数据库单份台账丢失恢复](../applications/RelaxKonOS.DatabaseManager.Design.md#linux-受管实例的台账恢复)已接入 Linux Helper 本机命令，已验同机单份恢复，跨主机和多份同时缺失不在该入口范围内 | Windows 原生 Docker 服务替换与操作核实、防火墙物理断连与启停、Tailscale 真实节点登录和授权、FRPC 的 Windows 服务与 ACL、受 AppArmor 限制的 MySQL 初始化、数据库平板维护 |
| P4 持续任务与恢复 | [第 708 轮](RelaxKonOS.StatelessApplications.Acceptance.md#cert-registration-708)已验 Windows 系统版证书登记冲突先于文件写入、重启后失败操作可回查且无未登记证书。[第 709 轮](RelaxKonOS.StatelessApplications.Acceptance.md#blank-cert-provider-709)在 Windows 系统版验证空白配置下的证书、操作结果、站点绑定和模拟续期重试读取均使用同一 SQLite 库。[Docker 版本请求](RelaxKonOS.StatelessApplications.Acceptance.md#docker-version-651)已验独立监测、停服超时、重启去重与 Core 接手恢复。[第 701 轮](RelaxKonOS.StatelessApplications.Acceptance.md#docker-alert-handoff-701)已修复四类 API 在观察者反复交接后漏报的问题，双进程共库回归通过。[第 702 轮](RelaxKonOS.StatelessApplications.Acceptance.md#docker-watch-702)已用新版整包在隔离 Linux 系统环境复验真实 Docker 四类超时、独立观察进程重启和 Core 接手。继续扩大停服期间可独立监测的来源和请求范围，[第 672 轮](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-checkpoint-672)已验 Linux 系统版三次重装后以服务账号核对入站授权，[Linux 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-startup-673)已验 Core 和到期进程拒绝交接前的旧账本，[Windows 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#windows-inbound-startup-674)已验两进程拒绝旧参照。[第 688 轮](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-source-688)已验 Linux 两个已安装服务分别向 HTTPS 测试保管方查询、拒绝旧台账与恢复。[第 689 轮](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-source-689)已验 Windows 系统版双服务在线读取、拒绝旧参照和恢复。[第 690 轮](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-register-690)已验 Linux 上独立登记进程拒绝旧值回放和过期写入。[第 691 轮](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-reboot-691)已验 Linux 系统版两次隔离启动间保留配置，中继不可用时拒绝启动。[第 692 轮](RelaxKonOS.StatelessApplications.Acceptance.md#inbound-keeper-692)已验 Windows 系统版经测试网直连 Linux 保管端，独立摘要与登记库不符时拒绝读取。仍需验证受保护的独立摘要托管、物理重启与 Windows 跨重启部署 | 物理断电与独立机器恢复，系统文件选择器交接密文。仓库级恢复和进程重启的结果不能代替这些检查 |
| P5 卸载 | [Git 构建凭据和历史](RelaxKonOS.StatelessApplications.Acceptance.md#git-purge-631)已阻止平台误清空，[单条凭据](../applications/RelaxKonOS.GitClient.md#构建源凭据的单项移除)已接入在线评审、删除和回执，[Linux 两种模式](RelaxKonOS.StatelessApplications.Acceptance.md#git-removal-633)已验在线移除和回执恢复。[Windows 系统版已验在线移除和回执恢复](RelaxKonOS.StatelessApplications.Acceptance.md#git-removal-635)，桌面项目选择页已接入移除和回执查询，[单条构建历史](../applications/RelaxKonOS.GitClient.md#单条构建历史移除)已接入服务端评审、移除、回执与防重复构建检查。[真实 BuildKit 与 Linux 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#git-history-636)已分别核对镜像保留和历史 HTTP 接口。[桌面项目选择页](RelaxKonOS.StatelessApplications.Acceptance.md#git-history-638)支持从最近记录选取或按操作编号评审移除。[Git 卸载授权](../applications/RelaxKonOS.GitClient.md#构建记录与卸载授权)已接入 Core、离线执行和三套卸载脚本。[Linux 两种模式](RelaxKonOS.StatelessApplications.Acceptance.md#git-uninstall-641)已验双授权保留卸载、重装与原回执。[Windows 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#git-uninstall-642)已验双授权卸载及保留重装。[Windows 个人版 Git 双授权和凭据在线移除](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-652)已验。[桌面 Git 项目选择页](RelaxKonOS.StatelessApplications.Acceptance.md#git-uninstall-643)已接入按序选择、评审、确认、限时显示与关窗撤销，已在 Ubuntu 系统版核对授权撤销。[Linux 个人版](RelaxKonOS.StatelessApplications.Acceptance.md#git-history-637)已验移除历史后的保留重装。[桌面和 Ubuntu 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#git-picker-639)经 SSH 私有通道验证两类移除与回执，确认环节使用自动回调。[Windows 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#git-history-640)已验历史移除、重启后查回执和旧键拒绝。[Windows 个人版](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-history-665)已验单条历史在线移除、重复请求、重启后回执和旧键拒绝。Linux 系统版已核对 [Nginx 程序归属标记](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-marker-608)、[新建存储目录凭据](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-storage-609)和[模拟包回调下的 Helper 清单](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-inventory-610)，已接入默认目录独立评审、处置与回执及组件中心的包移除路径，已核对[平台卸载中的真实包移除与授权交接](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-handoff-612)和[组件中心冻结计划执行及幂等回执](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-component-613)，[跨端交接](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-clients-614)已验。§5.4 中“宿主不支持”的组合不列入实机缺口。保留卷目前在重装后独立评审，平台卸载不连带删除 | [Linux 个人版和 Windows 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#git-storage-632)已验 Git 构建凭据保留重装，Windows 个人版已验非提权桌面、专属 Helper 的 UAC 和 Git 凭据保留重装，已验[Windows 个人版书签与历史](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-browser-653)联合卸载。[Windows 个人版出站代理记录](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-proxy-656)已验联合卸载、保留重装和清空。[个人版最后一份备份被占用](RelaxKonOS.StatelessApplications.Acceptance.md#personal-backup-locked-658)已验跨进程部分提交和无密钥恢复，[系统版](RelaxKonOS.StatelessApplications.Acceptance.md#system-backup-locked-659)和[个人版普通桌面](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-backup-660)均通过单份备份占用整机复验。[个人版隧道草稿与连接档案](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-tunnel-666)已分两轮核对保留、重装和清空。[个人版定义备份](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-backup-batch-667)已验单份在线移除、两份联合授权和未选密文保留。[个人版双叶证书](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-certificate-668)已验换绑、独立回执及授权重放拒绝。[个人版 Compose](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-compose-669)已验模拟管道、两项有序移除和未选项目保留。[个人版模板实例](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-deployment-670)已在模拟引擎下核对分离目录的密文占用、恢复、保留重装和回执。尚未单跑默认目录场景。Nginx 普通桌面[分段验收](RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-nginx-resume-663)已核对目录移除和重装，尚需在新版普通桌面复验中断恢复。[Windows 系统版卸载进程中断](RelaxKonOS.StatelessApplications.Acceptance.md#windows-interruption-644)已验主库删除后的重装和仅剩安装记录时拒绝重装。[Linux 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#linux-reboot-645)和[Linux 个人版](RelaxKonOS.StatelessApplications.Acceptance.md#linux-user-reboot-646)已验两处同步后正常关机与冷启动。[Linux 系统版两次虚拟断电](RelaxKonOS.StatelessApplications.Acceptance.md#linux-cut-647)通过。[Windows 系统版主库清理后虚拟断电](RelaxKonOS.StatelessApplications.Acceptance.md#windows-db-cut-649)已验。[Windows 系统版最终安装记录删除前虚拟断电](RelaxKonOS.StatelessApplications.Acceptance.md#windows-record-cut-650)已验。[第 681 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-scm-recovery-681)已验 Windows 系统版冻结后跨过 Core 排队重启，独立组件仍运行。[第 686 轮](RelaxKonOS.StatelessApplications.Acceptance.md#linux-purge-sync-686)已验 Linux 系统版和个人版删除主库目录后同步返回 EIO，整包重装恢复数据库。另在隔离脚本用例中核对副本、密钥、安装登记与根目录删除后的同步失败。[第 687 轮](RelaxKonOS.StatelessApplications.Acceptance.md#linux-user-cold-687)已复验 823 整包在 Linux 个人版的两处正常关机和三次冷启动。[第 699 轮](RelaxKonOS.StatelessApplications.Acceptance.md#user-block-699)已验 Linux 个人版删除主库目录和安装记录后，ext4 回写失败、重挂恢复与残缺身份拒装。[第 700 轮](RelaxKonOS.StatelessApplications.Acceptance.md#system-block-700)已验 Linux 系统版同盘台账写入失败和旧计划拒绝，并复验个人版。还缺真实 Windows Docker 引擎、两种个人版断电、Windows 块写入故障及写入中的物理断电验证 |

缺少权属证据的旧目录、运行中的代理配置和未结案的防火墙责任记录继续阻止相应清理。不得为了扩大可选范围而按路径猜测归属。

### 6.2 按应用跟踪

- **跨端契约与移动端**：[第 413 轮](RelaxKonOS.StatelessApplications.Acceptance.md#alert-sync-413)已验证桌面与手机模拟器对同一 Docker 告警的状态同步。[第 575 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-reconnect-575)已验证实体平板在 Ubuntu 与 Windows 系统版之间切换登录、注销撤权与续期，覆盖证书清单。[第 594 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-alert-594)已验桌面原会话观察实体平板确认 Docker 网络详情超时告警及自动恢复。[第 615 轮](RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-cross-615)已验 Linux 系统版重装后桌面新会话查到平板发起的 Nginx 保留内容移除回执。其他领域及物理断网后重连仍待实测；移动端边界见 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/README.md)。
- **WebServers (Nginx) & Squid**：
  - Nginx：[Windows 状态核对](RelaxKonOS.StatelessApplications.Acceptance.md#win-nginx-status-625)已验工作进程编号与空 PID 文件。[Windows 新主进程复用旧 PID](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-master-reuse-655)已验独立实例的候选配置核查。尚缺限定域名/回环端口/预授权主备证书以外的其他字段编辑、策略外证书部署、外部监听、Windows 个人版受管站点发布丢失回复后的实机核实及其他非发行版服务的配置切换中断恢复。[第 623 轮](RelaxKonOS.StatelessApplications.Acceptance.md#win-nginx-publication-623)已验 Windows 系统版停服时首次发布和更新、撤回的元数据恢复。[第 624 轮](RelaxKonOS.StatelessApplications.Acceptance.md#win-nginx-switch-624)在更新切换后终止测试 Core，核对回退和待核实回执。[第 616 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-metadata-recovery-616)已验 Linux 系统版受管站点更新与撤回在重载确认、元数据提交前中断，重启后核对现场并完成原操作。[第 617 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-create-recovery-617)补验首次创建和候选文件已转正时的恢复。[第 618 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-ledger-isolation-618)复验台账损坏时 Core 登录可用，Web Server 拒绝返回站点清单与回执，隔离后 Core 可正常退出。[第 619 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-tracked-publication-619)已验 Linux 正在运行的系统包在重载前封存元数据，重载完成但 Core 未收到结果时凭 Helper 回执恢复。[第 620 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-pre-reload-620)补验 Linux 发行版站点创建、更新和撤回切换配置后、派发重载前中断时恢复原文件和修订。[第 621 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-publication-state-621)已验 Linux 系统包停服时的创建、更新、重启回查与撤回，PID 证据矛盾时拒绝按停服提交。[第 622 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-publication-seal-622)已验发行版重载没有终态时，管理员核对现场并停服后显式确认，保留受理标记或补建占位，拒绝迟到重载。
  - Squid：整机断电恢复验证。
- **Docker**：联网构建、第三方卷插件与跨主机存储验证、现场不可读或缺少进程退出证据时的未确认操作处置，以及非 Docker 模块对引擎内部调用的边界收口。[第 626 轮](RelaxKonOS.StatelessApplications.Acceptance.md#docker-exited-626)已验 Linux 上父进程暂未回收已退出的 dockerd 时，核对内核退出信号并按原编号评审容器与卷。[第 627 轮](RelaxKonOS.StatelessApplications.Acceptance.md#docker-activation-627)补验标准 PID 文件缺失或仅 root 可读时，凭已连接的本地 systemd 套接字及 cgroup v2 唯一直属引擎核对派发进程。[第 628 轮](RelaxKonOS.StatelessApplications.Acceptance.md#docker-peer-628)验证 Windows 私有管道进程身份和 Linux 实机回归，尚缺 Windows 原生引擎的实机正向核实。
- **FileServices (SMB)**：Windows 非空归属清理与受管共享移除（创建连续性证明）、Windows Server 角色实测。
- **Firewall**：Windows 防火墙物理断网、全局策略以及防火墙启停实机验证。
- **Tunnels (FRPC)**：[第 414 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-removal-414)已验 LinuxSystem 单条已停止且无绑定的定义删除、保留凭据与跨端接管。[第 415 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-profile-415)已验 LinuxSystem 和 WindowsSystem 的档案与所存令牌评审移除，LinuxUser 已验宿主拒绝。[第 417 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-ui-417)已验桌面交接后模拟器界面删除。[第 418 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-token-418)两种系统版验证令牌条件写入，轮换推进档案修订并使先前的编辑与移除评审失效。[第 586 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-records-586)和[第 590 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-win-records-590)已验两个系统版实体平板交接空档案和已停止的定义。[第 683 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-frp-protection-683)记录 Windows x64 v0.73.0 在执行前被 Defender 拦截，合成回执验证安装失败原因传递。待验 WindowsUser、Windows SCM/ACL 真实服务安装（需通过宿主安全检查的可信制品）、非回环后端、Helper 交换中断电恢复、桌面界面和实体移动设备的运行时操作。
- **Tailscale**：真实节点登录、浏览器授权交接、实际控制写入和 Windows 个人版实测。[第 406 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tailscale-routes-406)核对现有写契约、旧请求拒绝与模块禁用。
- **Databases & ProxyServer & 持续任务**：
  - 数据库：[第 684 轮](RelaxKonOS.StatelessApplications.Acceptance.md#database-authority-684)已验双引擎维护回执矛盾时保留原生行并撤回维护资格，Ubuntu 实际运行的外部 MySQL 在无台账观察进程中仅可见。[第 685 轮](RelaxKonOS.StatelessApplications.Acceptance.md#database-control-685)已验 PostgreSQL 主、附加集群及 MySQL 单份台账丢失后的同机恢复。须预先导出、原密钥仍在且引擎运行。受 AppArmor 限制的 Ubuntu 已验安全拒绝，未通过正常初始化。无可信材料的实例仅发现。仍缺 Windows 个人版联调、平板维护操作与物理断电恢复。
  - 持续任务与恢复：独立物理机恢复、完整安装身份/密钥/授权头与台账同步回退后的独立保管和跨重启强制注入、未报告启动的运行与已脱离后代进程、Windows 整机断电、除 [Docker 引擎信息、清单和内置 none 网络详情](RelaxKonOS.StatelessApplications.Acceptance.md#docker-network-inspect-411)外的其他请求卡死、其余监测源的停服覆盖，以及实体移动端通过系统文件选择器交接密文。Linux 已验订阅、Guardian 和两版带卷部署的生产会话与仓库。
- **五维卸载与业务数据销毁**：
  - [部署秘密挂载清理](../applications/RelaxKonOS.ApplicationDeployment.Design.md)在模板保留卸载前和按修订释放时核对挂载文件。[第 527 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-mount-527)核对了真实 Docker 回滚及普通应用删除。[第 528 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-template-528)验证了单服务模板保留式卸载与重装。[第 529 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-input-529)验证了重装时目录链接和异值文件阻断、普通应用回归。[第 530 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-cancel-530)验证了保留模板重装期间正常取消，以及候选清理受阻后跨重启阻止继续写入。[第 531 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-restart-531)验证普通部署和回滚在清理受阻后的启动核对，以及端口冲突解除后恢复原容器。[已保留的单服务模板实例](../applications/RelaxKonOS.ApplicationDeployment.Design.md#独立销毁已保留的模板实例)已接入在线第 6 阶段销毁，保留 Docker 命名卷与备份。[第 532 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-removal-532)已核对真实容器、跨会话拒绝和重启回执。[桌面工作区](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-desktop-533)已接入评审、独立确认和回执查询。[Android 应用部署](../../Client/RelaxKonOS.Client.Android/docs/features/ApplicationDeployments.md)已接入在线销毁。[系统版离线交接](../applications/RelaxKonOS.ApplicationDeployment.Design.md#整机卸载中的实例销毁)支持默认部署目录和 Server 数据目录下已登记的自定义部署根，秘密台账可在同目录或 Server 数据目录下已登记的另一独立目录。[第 549 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-custom-549)在 Linux 系统版验证了两种模板的自定义目录交接，登记丢失会在停服前阻断。[第 535 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-uninstall-535)在 Ubuntu 私有系统验证停服和第 6 阶段回执，[第 536 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-linux-536)完成 LinuxSystem 安装器卸载和原身份重装。[第 537 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-desktop-537)通过桌面授权窗口完成 LinuxSystem 卸载交接。[第 538 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-android-538)通过 Android 模拟器完成 LinuxSystem 卸载交接。[第 539 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-volume-539)在 Ubuntu 私有引擎验证单服务模板保留卷的独立在线销毁。[第 540 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-volume-desktop-540)从桌面工作区独立销毁 LinuxSystem 重装后保留的卷。[第 541 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-volume-android-541)从 Android 模拟器完成同一链路。[第 542 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-windows-542)完成 WindowsSystem 已保留记录的实际整机卸载、重装与回执查询，使用合成台账和只读 Docker 清单夹具。[第 543 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-compose-543)完成双服务预览模板首次安装和 Core 重启。[第 544 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-compose-544)验证多服务激活绑定和同名数据库容器替换拦截。[第 545 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-compose-545)验证预览模板的双服务保留式卸载、原修订重装和外部挂载阻断。[第 546 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-compose-546)验证多服务实例和卷的独立销毁与停服后的第 6 阶段授权交接。[第 547 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-managed-desktop-547)验证桌面交接、LinuxSystem 完整卸载和重装、保留数据库卷处置。[第 548 轮](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-managed-android-548)通过 Android 模拟器完成 LinuxSystem 多服务实例卸载授权与重装后单卷处置。[第 584 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-volume-584)已在实体平板上独立处置单服务和多服务模板的重装后保留卷。[第 587 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-deployment-587)已验两种模板实例的实体平板卸载交接。仍需 Windows 个人版交接与真实 Windows 引擎验证。
  - [单份定义备份](../applications/RelaxKonOS.BackupRecovery.Contract.md#独立移除已校验的定义备份)已接入在线第 6 阶段与持久回执。[第 563 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-batch-563)已验两种系统版在同一账本上按顺序移除两份备份并保留第三份，授权通过控制 API 取得。桌面端与 Android 均支持同一应用的多份备份逐项确认。[第 564 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-clients-564)已验两端到 LinuxSystem 的顺序交接。[第 565 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-windows-565)复核两端到 WindowsSystem 的同一场景。[第 441 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-removal-441)已验 LinuxSystem 独立删除和原身份重装，[第 442 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-clients-442)已验桌面与 Android 交互，[第 443 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-handoff-443)已验 LinuxSystem 和 WindowsSystem 默认目录的单份卸载授权。[第 444 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-desktop-444)已验 WindowsSystem 本机桌面授权。[第 446 轮](RelaxKonOS.StatelessApplications.Acceptance.md#custom-backup-446)已验两种系统版在 Server 数据树内已登记的自定义备份目录。[第 447 轮](RelaxKonOS.StatelessApplications.Acceptance.md#pending-backup-447)已验 WindowsSystem 密文被占用和本机清单提交后主库回滚。[第 451 轮](RelaxKonOS.StatelessApplications.Acceptance.md#android-backup-451)已验 Android 模拟器至 WindowsSystem 的跨机交接。[第 459 轮](RelaxKonOS.StatelessApplications.Acceptance.md#backup-linux-clients-459)已验桌面及 Android 模拟器到 LinuxSystem 的默认与自定义目录交接、同应用两份备份的选择性删除、无密钥重装后的回执和保留项。实体平板已核对[Ubuntu](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-backup-578)和[Windows 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-win-backup-589)交接两份定义备份，仍需 WindowsUser 在线删除、卸载交接与停电恢复。其余业务数据项的独立销毁界面/端点与第 6 阶段接入平台计划、[第 438 轮](RelaxKonOS.StatelessApplications.Acceptance.md#partial-program-438)和[第 439 轮](RelaxKonOS.StatelessApplications.Acceptance.md#system-program-439)以外的程序部分删除恢复，以及各模式临时副本覆盖范围外的数据库部分删除恢复。Windows 两种模式已接入[停服数据库组恢复](../../deployment/README.md#windows-清空中途失败)，覆盖主库、审计库、事件库及非空 WAL 和回滚日志。[第 474 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-sqlite-recovery-474)已验 WindowsSystem 主库被占用与主库已删除两条恢复流程。个人版整包待验。[第 450 轮](RelaxKonOS.StatelessApplications.Acceptance.md#database-reinstall-450)已验 Linux 个人版在主库或日志变化后拒绝重装、手动恢复原件后复核。[第 445 轮](RelaxKonOS.StatelessApplications.Acceptance.md#database-stop-445)已验 WindowsSystem 主库文件被占用、LinuxUser 数据目录权限拒绝后的重装与新计划清空。
  - [第 431 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-removal-431)已在 Windows 系统版实测未启动的受管 Nginx 移除和站点保留。[第 434 轮](RelaxKonOS.StatelessApplications.Acceptance.md#running-nginx-434)补验同一模式下运行中的 Nginx。[第 479 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-bookmarks-479)已验 Windows 系统版运行中 Nginx 与账号书签联合卸载、撤销后的整份请求拒绝和同身份重装后的两类保留检查。[第 480 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-bookmark-rollback-480)补验 Nginx 已移除后书签回执冲突，原事务回滚，重新启动并按新授权处理剩余目标。[第 523 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-recovery-523)已验证 Windows 系统版 Nginx 保留目录的三处中断与原计划回执。[第 524 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-desktop-524)通过 Windows 系统版桌面交接与重装后窗口查询。[第 525 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-android-525)通过 [Android 模拟器交接](../../Client/RelaxKonOS.Client.Android/docs/features/Nginx.md)，Windows 重装后由 API 核回执。[第 583 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-nginx-583)补验实体平板授权、撤销、停服处置与重装回执。[第 569 轮](RelaxKonOS.StatelessApplications.Acceptance.md#frp-running-569)在 Ubuntu 系统版核对了两条真实回环隧道在平台卸载、清空和新身份重装后仍可传输，以及明确选择 FRP 后的服务移除和配置保留。[第 570 轮](RelaxKonOS.StatelessApplications.Acceptance.md#mihomo-running-570)已验 Ubuntu 系统版保留外部 Mihomo 进程、控制器与 YAML，平台清空后新安装未自动导入。[第 595 轮](RelaxKonOS.StatelessApplications.Acceptance.md#native-services-595)在 Linux 系统版验证独立 Nginx 与 Squid 的主进程、服务配置和业务请求跨保留卸载、清空与重装保持正常。[第 597 轮](RelaxKonOS.StatelessApplications.Acceptance.md#personal-process-597)补验 Linux 个人版无 awk 时的进程识别、保留卸载和清空，两个外部服务仍独立可用。[第 598 轮](RelaxKonOS.StatelessApplications.Acceptance.md#personal-guardian-598)验证该环境下留驻的 Guardian 在平台重装后仍为原进程。仍需核对其他运行中的组件、其他第三方组件移除、清理中途断电、最后两个身份文件删除期间的断电，以及 Windows 个人版整机与失败重试复验。[第 448 轮](RelaxKonOS.StatelessApplications.Acceptance.md#identity-pair-448)已验 Windows 系统版缺失或替换身份文件后拒绝重装，本机临时目录已验最后一个登记文件删除失败。[第 449 轮](RelaxKonOS.StatelessApplications.Acceptance.md#linux-identity-pair-449)已验 Linux 两种模式保留身份配对、原文件恢复后重装与重新清空。
  - [Compose 项目源文件](../applications/RelaxKonOS.DockerManager.md#独立删除已下线项目的源文件)可按名称单独在线评审并删除，要求所选引擎无项目资源和可见的路径引用。[第 453 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-discard-453)已验证 Ubuntu 引擎与 HTTP 回执。[第 454 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-installed-454)已验 LinuxSystem 正式安装流程、PAM 登录、保留重装、独立删除和新计划清空。[两种系统版保留卸载第 6 阶段](../applications/RelaxKonOS.DockerManager.md#卸载时删除-compose-项目源文件)已接入逐项目授权与多项目交接、撤销与停服后的引擎和文件复核。[第 455 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-handoff-455)已验默认和自定义目录、停服后新增卷拒绝、重装拒绝重放。桌面和 [Android](../../Client/RelaxKonOS.Client.Android/docs/features/DockerCompose.md) 已接入逐项确认、批量授权和关闭撤销。[第 561 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-batch-clients-561)已验双端分别向 LinuxSystem 交接两个项目，未选项目继续阻止清空。[第 456 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-clients-456)已验客户端自动化。[第 457 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-android-457)已验 Android 模拟器的主动关闭和退后台撤销。[第 458 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-cross-host-458)已验桌面和 Android 模拟器向 Ubuntu LinuxSystem 默认目录交接并卸载。[第 469 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-custom-clients-469)已核对上述双端向 Ubuntu 系统版交接已登记自定义目录中的项目。[第 477 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-compose-pipe-477)用只读测试管道完成 Windows 系统版服务与第 6 阶段的端到端交接。[第 478 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-compose-clients-478)核对 Windows 系统版本机桌面和跨机 Android 模拟器交接、自定义目录、同级保留及重装，Docker CLI 和管道均为只读模拟。[第 562 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-compose-batch-562)已验 Windows 系统版跨机桌面和 Android 模拟器分别交接两个项目，使用只读模拟管道和 CLI。[第 577 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-compose-577)已验实体平板向 Ubuntu 系统版交接两个真实项目。[第 585 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tablet-compose-custom-585)已验平板接回自定义目录后移除两个项目并保留第三个项目。Windows 个人版交接、真实 Windows Docker 引擎和其他引擎仍待验。
  - [第 452 轮](RelaxKonOS.StatelessApplications.Acceptance.md#compose-storage-452)验证默认配置恢复后仍保护已登记的 Compose 目录。升级前已弃用且从未登记的自定义部署、Compose 和 Nginx 目录仍须人工核对。
