# P1-03 · 组件中心接入公共观察结果与权限边界

> 待实施设计。静态基线 `3023dfeb1`。承接 [P1 总方案](RelaxKonOS.StatelessApplications.P1.md)、[P1-01 测试夹具](RelaxKonOS.StatelessApplications.P1-01.md) O06 和 [P1-02 公共契约](RelaxKonOS.StatelessApplications.P1-02.md)。拟议接口尚未写入代码，尚无实机验证结论。

## 1. 本阶段决定

把已有组件状态读取作为公共观察机制的第一个实际使用方。用户打开组件中心时，应能分辨“确认未安装”“检测到外部安装”“当前无法核实”“需要恢复”和“有任务正在进行”。同一台机器上，观察者和有安装权限的管理员可见相同的授权事实，动作不同。刷新不能创建控制目录、变更权限、回收事务或发起安装计划。

本阶段覆盖 C06、依赖组件的应用启动判断及现有桌面和 Android 消费者。保留组件中心与业务应用的分工。组件安装状态不能代替站点、共享、隧道、数据库实例或代理账户的发现。P1-03 不接管外部实例，不新增可安装版本，不改变业务目录、卸载选择或回滚规则。

**前置条件。** P1-02 的作用域、结果校验、动作判断和客户端失效规则应先具备可运行的测试证据。可先准备下文的原始事实样本及副作用检查。实机联调按 P1-01 对应平台完成快照和恢复，不能以本设计代替 P0 验收。

## 2. 注册、权限与现有调用链

[HostServiceRegistration](../../RelaxKonOS.Server/Startup/HostServiceRegistration.cs#L111) 注册 10 个 ID，[DatabaseServiceRegistration](../../RelaxKonOS.Server/Startup/DatabaseServiceRegistration.cs#L10)另注册 PostgreSQL。共 11 个 ID，涉及 7 个具体适配器类和一个抽象归档基类。[ComponentLifecycleRegistry](../../RelaxKonOS.Server/Components/ComponentLifecycle.cs)按区分大小写的 ID 建表，拒绝未知注册项与重复注册。组件清单、安装服务、应用入口和运行时产品名称不能互相替代。

| 组件 ID | 注册实现 | 现有安装权限目标 | 主要证据或平台分支 |
| --- | --- | --- | --- |
| sing-box | SingBoxComponentAdapter | singbox | Linux 归档与系统包，其他平台走归档基类 |
| mihomo | MihomoComponentAdapter | mihomo | Linux 发布台账、官方引擎目录、系统包；Windows 引擎状态 |
| nginx | NginxComponentAdapter | nginx | Linux nginx 包；Windows 受管归档及外部集成候选 |
| tailscale | TailscaleComponentAdapter | tailscale | Windows MSI；其他平台交包适配器判断 |
| squid | HostPackageComponentAdapter | squid | squid、/usr/sbin/squid、squid.service |
| samba | HostPackageComponentAdapter | smb | samba、/usr/sbin/smbd、smbd.service 及 acl |
| docker | HostPackageComponentAdapter | docker | docker-ce、dockerd、docker.service 及配套包 |
| git | HostPackageComponentAdapter | git | git、/usr/bin/git，无 systemd 服务要求 |
| frpc | FrpComponentAdapter | frp | 客户端版本视图，联合检查 frpc 与 frps |
| frps | FrpComponentAdapter | frp | 服务端版本视图，联合检查 frpc 与 frps |
| postgresql | PostgreSqlComponentAdapter | postgresql | Helper 的 PostgreSqlQuery、主机能力与操作记录 |

权限目标按 [ManageRights](../../RelaxKonOS.Server/Endpoints/ComponentEndpoints.cs#L67) 和 [InstallationEndpoints.Target](../../RelaxKonOS.Server/Endpoints/InstallationEndpoints.cs#L89) 计算，不能通过组件 ID 直接拼接。MySQL 在数据库启动注册中有安装服务，当前没有对应的通用组件适配器。P1-03 不伪造 mysql 状态或注册别名。SMB 的组件 ID 是 samba，FRP 两个组件共用 frp 授权，但资源键仍各自独立。

### 2.1 读、计划、执行分别校验

- [ComponentEndpoints](../../RelaxKonOS.Server/Endpoints/ComponentEndpoints.cs) 的状态 GET 使用 RuntimeRead，计划 POST 使用 RuntimeManage，两者均受 PrivilegedOperations 宿主特性限制。[认证注册](../../RelaxKonOS.Server/Startup/AuthenticationServiceRegistration.cs#L218)允许 observer 和 controller 读，仅 controller 可通过管理角色策略。
- POST 还检查路由与请求的 ComponentId 一致、ManageRights 映射存在、CanInstall 通过。现行 CanInstall 对 controller 在没有任何 installation:install 声明时不进一步限制产品；一旦有这类声明，须命中目标。观察动作必须按原逻辑求交，不得将无声明解释为无权限，也不得省略声明限制。
- [安装提供者注册表](../../RelaxKonOS.Server/Components/ComponentInstallerProviders.cs)按模式选择 apt、archive 或 download。安装和更新还要匹配目录及平台，其他变更可依赖已存的领域事实。观察阶段只检查静态支持与已读证据，不调用提供者的规划或执行路径。
- [状态契约](../../Shared/RelaxKonOS.Protocol/ManagedRuntimes/ComponentLifecycleContracts.cs#L81)中的 Ownership、RecoveryRequired、PendingOperationId、Modes、Problems 各自独立。单看 State 是否为空、Problems 是否为空或版本是否为空均不够。未知组件的状态读取沿用 404；计划先检查路由与权限，不能为统一返回 404 而绕过 400 或 403。

## 3. 目标调用链与接口调整

```mermaid
flowchart TD
    Get[已有组件状态 GET] --> Auth[端点认证、RuntimeRead、宿主特性]
    Auth --> Scope[请求级 ComponentObservationService]
    Scope --> Reg[ComponentLifecycleRegistry.Require]
    Reg --> Reader[适配器读取组件事实]
    Reader --> Sources[只读 Helper 或运行时查询]
    Sources --> Facts[事实、来源结果与领域诊断]
    Facts --> Summary[公共完整度聚合]
    Summary --> Decisions[当前主体的动作判断]
    Decisions --> View[ComponentStateView]
    View --> UI[组件中心与应用依赖判断]
    UI --> Plan[显式用户操作才进入既有计划流程]
    Plan --> Recheck[重新授权、重新读取、核对冻结计划]
```

### 3.1 内部事实与对外视图区分

| 拟议接口或类型 | 定义及责任 |
| --- | --- |
| IComponentLifecycleAdapter.ReadFactsAsync(ct) → Task<ComponentObservationFacts> | 直接替换当前面向视图的 StateAsync。只返回宿主事实。保留 ComponentId、Modes、PlanAsync、ExecuteAsync。现有单例适配器不保存 HttpContext、主体、授权、结果缓存或请求代次 |
| ComponentObservationFacts | ComponentId、可空 ComponentState、Modes、领域问题、受信归档及 PinRevision、操作引用、InstalledPackage、外部变化和记录版本，另含本次适用来源计划、逐来源结果、归属是否已核实和动作所需证据。仅服务端内部使用 |
| IComponentObservationService.ReadAsync(componentId, scope, ct) → Task<ComponentStateView> | 请求级服务。端点通过 P1-02 工厂建立 HostRead 作用域，按注册表解析适配器，校验事实与目标，聚合来源，依据当前主体计算动作，再生成唯一公开视图 |
| ComponentManagementAuthorizer | 将现有 CanManage 的产品映射和 CanInstall 判断提取为共享判定。观察时另查 RuntimeManage，计划入口继续执行授权策略。不可把 GET 变成必须有管理权才能查看 |
| ComponentActionPolicy | 纯判断。输入当前组件、宿主、可达模式、授权、事实与摘要。输出按动作及适用模式的决定。不得为探测按钮调用 PlanAsync、ExecuteAsync、目录刷新、下载或恢复 |
| TailscaleInstallerSnapshot | 当前 [Helper 契约](../../Shared/RelaxKonOS.Protocol/Tailscale/TailscaleInstallationContracts.cs)嵌入 ComponentStateView。拟替换 View 为只含 MSI 状态、模式、问题、操作引用的安装事实，保留 VerifiedOperationId 与 InstalledRelease。Helper 不构造用户动作或伪造 Complete |

**内部调用迁移。** 在同一变更中将 FRP、sing-box、Mihomo 的计划自查、Tailscale 计划与执行复核、[Nginx 安装路径](../../RelaxKonOS.Server/Installations/RuntimeInstallationServices.cs#L92)改为读取事实。计划读取不能使用已经按某个用户裁剪的界面视图，且必须校验必要来源完整性。同步调整 [TailscaleInstallationService](../../RelaxKonOS.Server/Installations/TailscaleInstallationService.cs)、Helper、特权协议序列化及所有测试替身。内部事实类型不能反向依赖 Server 程序集，跨进程只放所需的专用 DTO。

### 3.2 对外协议

保留 ComponentRoutes.StatePattern、PlanPattern、ReleasesPattern 及既有授权。只扩展状态 GET 的当前返回格式，不添加观察旁路。ComponentStateView 新增两个必填字段：

| 字段 | 拟议类型 | 约束 |
| --- | --- | --- |
| observation | ObservationSummary | 使用 P1-02 的 outcome、observedAtUtc、sources。状态单体不增加 Items。时间由 Server 收集完成后给出，不能作为事务修订 |
| actions | IReadOnlyList<ComponentActionDecision> | 每项由 mode 与 P1-02 的 decision 组成。mode 为 ComponentSourceMode，组件级动作显式传 null。同一 mode 和 action 组合唯一。缺项默认不可执行 |

保留原有 componentId、state、modes、problems、pinnedArchives、pinRevision、committedOperationId、pendingOperationId、installedPackage、externalPackageChange、recordedPackageVersion 的业务含义。每次核对路由 ID、外层 ID、非空 State 的 ID 和目标主机。HostId 仍取领域计划要求的值，不能代替客户端 ServiceId 或认证身份。来源摘要只含可披露的固定 ID 与问题码，不传原始 Helper 输出、内部路径、秘密或异常。

示例为 **O06 中外部软件包的新增字段片段**，省略原有字段。已完整识别软件包，当前账号只有读取权。示例中的原因码为拟议值。

```json
{
  "observation": {
    "outcome": "complete",
    "observedAtUtc": "2026-12-13T00:00:00Z",
    "sources": [
      { "sourceId": "systemPackage", "status": "succeeded", "issues": [] }
    ]
  },
  "actions": [
    {
      "mode": "systemPackage",
      "decision": {
        "action": "update",
        "availability": "denied",
        "reasonCode": "component.manageDenied"
      }
    }
  ]
}
```

客户端按[公共 JSON 约定](../../Shared/RelaxKonOS.Protocol/Common/RelaxKonOSJsonOptions.cs)校验必填字段、枚举、来源唯一性和摘要一致性。缺失 observation、重复动作、目标错配或未知决定值均不可生成可操作状态。不增加旧格式回退。Problems 继续表达领域限制，来源问题描述读缺口，动作原因解释单个按钮；同一问题复用稳定代码并在 UI 去重。

### 3.3 状态投影不变量

| 情况 | 输出与动作 |
| --- | --- |
| 所有适用来源成功且结果一致 | Complete。仅有权威的否定证据才可输出 Absent。Complete 也可伴随 External、RecoveryRequired 或管理策略拒绝 |
| 部分来源失败，仍有可信事实 | Partial。可显示已验证对象与来源缺口。若决定归属的来源缺失，使用 Unknown 或 null，不能保留推测的 Absent。缺失修订依据时不拼造 State |
| 所有来源失败或无可信结果 | Unavailable，State 为 null。若端点本来抛出异常并返回 HTTP 错误，保持现有错误边界，不要求改成 200 |
| 适配器明确不支持平台 | Unsupported，State 为 null，保留可披露的 Modes 和原因。宿主过滤器的 403 不转换为 Unsupported |
| 未完成事务 | 同时展示 PendingOperationId 与 RecoveryRequired 的实际含义。已知运行中显示忙碌，已确认需要人工恢复显示恢复入口。证据不足显示待核对，不能只凭 pending 推断必须人工恢复 |
| 版本存在但软件包身份无法验证 | 可显示实测版本。若身份读取失败，来源标有缺口；若完整调查确认不符合身份要求，保留领域阻止码。两者都不能启用依赖该身份的登记或破坏性操作 |

适用来源按平台与实际分支生成。命中可靠的高优先级来源后，若领域规则允许结束，则未调用的低优先级来源不写成成功或失败。高优先级来源失败后继续读取独立来源，必须保留前面的失败。内部任意分支的未捕获异常仍按 [RespondAsync](../../RelaxKonOS.Server/Endpoints/ComponentEndpoints.cs#L87) 映射。调用方取消不生成新观察。

## 4. 适配器逐项改造

### 4.1 共用包与归档

**[HostPackageComponentAdapter](../../RelaxKonOS.Server/Components/HostPackageComponentAdapter.cs)**。Linux 调用 ComponentPackageQuery，核对包名，映射 InstalledVersion、Managed、RecoveryRequired、候选与已安装包身份。现行 StateProblems 会加入 BlockingProblem 和 PackageIdentityUnverified。Helper 的 [QueryComponentPackageAsync](../../RelaxKonOS.PrivilegedHelper/ComponentPackageOperations.cs#L97)还会读取登记、历史操作和原始提交依据。

1. 将系统包事实读取与映射抽离为可复用函数，所有调用方共用同一身份校验和问题分类。来源标识 systemPackage。只有 Helper 可独立区分索引、安装事实与收据失败时才拆分来源。无法拆分的失败不伪造已安装版本。
2. 非 Linux 的该分支明确不支持。区分明确不支持、包索引不可达、返回包名错配和安装身份不可信。Helper 返回不支持某操作时还要核实平台与 Helper 契约是否匹配，不能把部署版本不一致当作系统未安装。
3. 保留 ExternalPackageChange、RecordedPackageVersion、InstalledPackage 及两类操作 ID。外部包管理器变更版本时按包身份重验，不能只凭版本差异撤销管理。没有候选版本可以阻止更新，但不得据此把已安装包改为 Absent。
4. 逐项使用 [HostPackageDefinitions](../../Shared/RelaxKonOS.ManagedRuntimes/ComponentPackages/HostPackageDefinitions.cs) 校验。squid 不读取用户代理账号；samba 不按共享数量推断安装；docker 核验 docker-ce 对应目标，不把其他引擎或仅 CLI 视为同一受管包；git 不要求存在服务单元。辅助包不完整应说明影响，不推断主程序消失。

**[ArchiveComponentAdapter](../../RelaxKonOS.Server/Components/ArchiveComponentAdapter.cs)**。保留 RuntimeId 与 ComponentId 一致性校验、台账 HostId、StateRevision、实测版本、Ownership 和恢复标记。RuntimeLifecycleException 当前归为 StateUnavailable，迁移后不能变成 Absent。来源为 runtimeArchive。基类通用 ExecuteAsync 明确拒绝执行，存在计划能力也不能显示直接执行按钮。涉及领域协调器或批准任务的动作仍走原有授权流程。

### 4.2 多来源运行时

| 实现 | 当前决策链 | 改造与专项样例 |
| --- | --- | --- |
| [SingBoxComponentAdapter](../../RelaxKonOS.Server/Components/SingBoxComponentAdapter.cs) | Linux 先看归档，已受管或待恢复时返回归档并标 ExecutionUnavailable，其余读取 APT。其他平台走归档基类 | 区分“已确认归档不适用”和“归档读取失败”。前者可使用包事实，后者即使 APT 为空也只能报缺口。当前 Modes 可为系统包而实际 State 为归档，分别显示实测来源与可用维护路径，不允许包操作覆盖归档 |
| [MihomoComponentAdapter](../../RelaxKonOS.Server/Components/MihomoComponentAdapter.cs) | Linux 依次核对发布台账、官方归档引擎、系统包。官方引擎要求 Managed、完整性确认及版本。Windows 直接读取 statusReader，其他平台走基类 | 使用 runtimeArchive、officialEngine、systemPackage 表达实际执行的分支。把官方引擎返回 null 的原因拆成确实不存在、非受管、完整性未知及读取失败。前序失败不能被末尾包查询成功抹掉。Windows 未验证且非明确 NotInstalled 时保持 Unknown，不用订阅或 YAML 推断安装 |

高优先级来源确定归属且阻止其他来源维护时，不需要为了填充状态而扫描所有提供者。若两条已经取得的证据指向不同实际安装，保留冲突原因，不将两个版本拼成同一个可写目标。原有修订不覆盖新证据时，计划与执行需重新核对该证据，不能仅靠摘要时间判断。

### 4.3 Nginx

[NginxComponentAdapter](../../RelaxKonOS.Server/Components/NginxComponentAdapter.cs) 的 Windows 声明与执行分支均需按代码核对，不能沿用文件头中“尚未实现”的旧描述。

- Linux 使用 nginx 包解析。现状复用包 Map，但成功返回时 Problems 传空列表。改为共用包状态诊断，保留安装身份、外部变更、待办和提交证据。分别验证安装、更新和卸载的已有支持，不能用 Linux 的动作填充 Windows。
- Windows 读取 nginxArchive，已安装按 Helper 事实映射；受管归档未安装时再查 integrationCandidates。候选存在标记 External，候选读取失败标记 Partial 或请求失败，不可显示 Absent。保留 Releases 与 PinRevision。当前 Windows 计划只接受 Install，不能因归档可见开放更新、回滚和卸载。
- 组件查询不得触发站点创建、修改 include 或读写 sites.json 来补安装状态。专项样例为“站点列表为空但有外部 Nginx”“归档为空且候选失败”“固定版本变化后旧确认失效”。

### 4.4 FRP 两个入口

[FrpComponentAdapter](../../RelaxKonOS.Server/Components/FrpComponentAdapter.cs)对 frpc 和 frps 分别注册。每次状态查询先取 Helper 的 FrpArchiveCatalog，再按 RID、版本、摘要、来源、格式与大小限制求受信交集，随后查两个运行时。来源拟定为 archiveCatalog、frpcStatus、frpsStatus。

- 只有两端均 NotInstalled 且无版本，才有成对缺失的证据。只有两端 Available、完整性均通过且版本一致，才可判定成对受管。单边缺失或版本错配保留 Unknown 与恢复提示，不能把当前选中一端的成功当作整对成功。
- 目录不可用时若两个状态可独立安全读取，可展示实测版本并标 Partial，禁止依赖版本目录的变更；如果无法独立读取，保留 Unavailable。可信交集为空与目录读取失败是两件不同的事。
- 返回所选 ID 的版本，保留覆盖两端的 Revision 和单独的 PinRevision。两端状态或目录修订改变时废弃关联的冻结计划。可在同一授权请求内复用联合采样，禁止跨账号复用动作结果。两个 ID 的安装权限目标都是 frp。

### 4.5 PostgreSQL

[PostgreSqlComponentAdapter](../../RelaxKonOS.Server/Components/PostgreSqlComponentAdapter.cs)用 PostgreSqlQuery 读取状态，安装计划另发 PostgreSqlInstallPlan。保留数据库领域错误、Supported、Managed、Installed、外部安装、原生 Revision 和 PendingOperationId 的区分。仅在可确认的原生否定结果下报告 Absent。无效编码、Helper 离线或带有未核实错误的空状态不能认定为未安装。

**只读接入阻塞项。** [PostgreSqlOperations](../../RelaxKonOS.PrivilegedHelper/PostgreSqlOperations.cs#L39)在分派查询前创建控制目录、设置 Unix 权限，并以 OpenOrCreate 打开锁文件。必须先拆出只读入口。缺少控制根时允许受限的原生只读检查，不创建目录补证据；权限或归属异常只报告，不修复。读取已有事务时采用不会创建文件的同步方式，前后版本不一致则返回待重读。保留原写入和恢复操作的锁及权限校验。只读请求不调用初始化、备份或计划。

Linux 包架构及发行版能力以实际支持判断为准，不能把 Map 中的固定目标扩展为所有 Linux 架构。组件入口仅表示 PostgreSQL 软件安装情况，不代表数据库实例为零或允许初始化。MySQL、备份调度和账号管理不纳入此状态 GET。

### 4.6 Tailscale

[TailscaleComponentAdapter](../../RelaxKonOS.Server/Components/TailscaleComponentAdapter.cs)在 Linux 走 tailscale 系统包，Windows 经 TailscaleInstallerQuery 读取 MSI 快照。保留已装发布版本和 VerifiedOperationId 的原始语义，新查询关联 ID 不能冒充已验证操作回执。Windows 计划当前只支持安装、更新、卸载并要求保留数据。观察不得请求下载、刷新发布源、启动登录或更改节点状态。

**只读接入阻塞项。** [TailscaleInstallerOperations](../../RelaxKonOS.PrivilegedHelper/TailscaleInstallerOperations.cs#L40)在 switch 前准备控制根、获取锁，并可能在 current 与 pending 匹配且核验通过后删除 pending.json。查询分支须在这些写入前独立分派。仅读取并核对已存在的证据，报告“已提交、待核对”或真实待办。删除、修复和关账只能由现有获授权的变更或恢复路径执行。迁移时验证任务重放和原操作回执仍能正确识别，不得重复运行 MSI。

### 4.7 统一只读审计

从 HTTP 入口向下跟踪每条路径到 Helper 和原生工具，涵盖首次打开、刷新、后台依赖检查、取消与异常。检查目录创建、ACL、锁文件、待办清理、恢复重放、包索引刷新、网络下载、签名信任写入和启动服务。以上两项是已定位的副作用，其余分支尚未据此证明只读。对比无操作窗口，审计日志和正常后台采样单列。不要通过取消事务锁或跳过完整性校验换取只读结果。

## 5. 动作、权限与计划一致性

### 5.1 判断顺序

先验证整体可读性，再求服务端产品权限、适配器实现、当前平台支持、安装来源、恢复状态和动作依赖的交集。复用 P1-02 的 Denied → Unknown → RequiresConfirmation → Allowed 判定顺序。对不可见资源不返回动作；对可见但无管理权限的组件只返回权限限制，不泄露隐藏诊断。客户端可以进一步限制，不能扩大权限。

| 动作标识 | 观察阶段可决定的条件 | 仍须由原流程决定 |
| --- | --- | --- |
| install | 当前模式明确支持，目标已核实不存在，关键来源无缺口，无冲突任务 | 具体发布、原生包候选、目录及信任修订、下载和安装确认 |
| update | 实例身份可核实，来源允许该路径。版本选择尚未完成时只能进入选择流程 | 是否真实跨版本、目标兼容性、冻结摘要及提交时重测。同版修复不能报升级 |
| uninstall | 安装归属或外部包明确授权，目标唯一，支持保留数据 | 当前引用、确认范围、保留选项和真实操作回执。不得只因更新候选缺失就禁止独立可执行的安全卸载 |
| register | 仅已支持登记的系统包，身份完整且当前命令有权 | 再次确认同一包身份，沿用现有登记入口，不能自动登记。该标识不是新增 RuntimeChange |
| repair、rollback、recover | 仅在该领域已有对应执行路径且证据足够时出现 | 原有领域恢复、版本、批准与回执规则。recover 不等于重新执行安装。无实现的动作不下发 |

动作是进入相应流程的能力，不保证某个版本一定可安装。不能把未读取的远端目录当作已验证。外部包按[系统包授权设计](RelaxKonOS.PackageOwnership.Design.md)处理，登记、更新和保留数据卸载分别确认。归档或 MSI 不套用外部系统包例外。观察不开放任何现有实现未支持的产品能力。

### 5.2 保存确认边界

1. 用户选择动作时重读同一主机、组件和模式。核对动作可用、身份及相关修订。旧视图、旧审批和失败前的快照都不能作为新授权。
2. 沿用 ComponentPlanRequest 的 ComponentId、HostId、ExpectedRevision、Mode、SourceId、ExpectedSourceRevision、ExpectedTrustRevision、ReleaseId、RequestedVersion、KeepData、IdempotencyKey。不同模式遵守各自现行约束，不把 PinRevision 和 State.Revision 混用。
3. POST 仍执行策略和逐产品授权。适配器计划和提交必须重新验证决定性来源，不能只依赖 UI 禁用。若新增证据未包含在原修订里，需在领域复核或纳入修订，不能用 observedAtUtc 补足。变化后显示冲突，撤销原确认并重新选择。
4. 注册表的 PlanAsync、ExecuteAsync 继续经提供者分派，安装操作及任务审批保留原执行路径。遵循[受管运行时规范](RelaxKonOS.ManagedRuntimes.Design.md)和[事务规范](RelaxKonOS.ManagedRuntimes.Transactions.md)。不以 Allowed 取代授权、可信来源、原子切换或回滚验证。

## 6. 客户端改造

### 6.1 桌面端

| 落点 | 现状与改造 |
| --- | --- |
| [ComponentPackageFreeze.cs](../../Client/RelaxKonOS.Client/Apps/ComponentCenter/ComponentPackageFreeze.cs) | StateAsync 走 GET。当前部分冻结流程遇到任意 Problems 即拒绝，状态缓存以组件 ID 索引。切换为校验完整视图后按所选动作判断，保留原目标与冻结校验。未经明确分类的阻止码不得默认为可操作 |
| [ComponentCenterHostWorkspace.cs](../../Client/RelaxKonOS.Client/Apps/ComponentCenter/ComponentCenterHostWorkspace.cs) | 将来源缺口、实际版本、外部变化、当前任务、恢复要求及动作原因分开显示。确认弹窗再次检查同一连接和组件，切换主机或撤权立即清空旧冻结结果 |
| [ApplicationAvailability.cs](../../Client/RelaxKonOS.Client/Apps/ComponentCenter/ApplicationAvailability.cs) | 现有 Classify 先检查 RecoveryRequired 再查 PendingOperationId。统一改用下节判定。多个候选中已确认可用者优先，其余未知或恢复状态不能被另一候选的缺失掩盖 |
| [应用入口](../../Applications/RelaxKonOS.App.ComponentCenter/)与桌面宿主 | 保留 Manifest 请求和运行时权限交集。按钮绑定与命令执行都检查同一决定。原因码提供中、英、日文本，未知码用安全通用提示；不把原始异常详情写入 UI |

依照 P1-02 的请求协调器绑定连接代次、ServiceId、主体、设备、工作空间、应用和组件 ID。列表批量刷新与详情单项刷新要共享目标级先后次序。旧请求的成功、错误或收尾均不得覆盖新宿主。仅同授权范围的短时故障可保留标明时间的旧值，不得据此冻结计划。401、403、权限丢失和身份变化立即清空相关结果。

### 6.2 跨客户端行为与 Android 调用面

Android 当前由 [Components.kt](../../Client/RelaxKonOS.Client.Android/app/src/main/java/app/relaxkonos/mobile/core/net/Components.kt) 手工解析状态，[ComponentRepository.kt](../../Client/RelaxKonOS.Client.Android/app/src/main/java/app/relaxkonos/mobile/data/ComponentRepository.kt)负责读取和计划，[ComponentDependency.kt](../../Client/RelaxKonOS.Client.Android/app/src/main/java/app/relaxkonos/mobile/ui/manage/components/ComponentDependency.kt)先判断待办再判断恢复。当前通用变更集合为安装、更新、卸载。接入时同步调整解析、仓储、依赖判定、界面消费及测试数据，不因 Server 下发更多动作而扩展移动端执行范围。Android 专属实现、交互和进度仅维护在[Android 自有文档](../../Client/RelaxKonOS.Client.Android/docs/)。

两端必须共享的判断规则如下。

| 事实 | 组件中心 | 业务应用入口 |
| --- | --- | --- |
| 已核实操作仍在运行，即使 RecoveryRequired 也为真 | 显示进行中；不开放冲突变更 | 给出任务状态，不重复安装 |
| 已核实需要恢复，且无仍在执行的冲突任务 | 显示恢复原因和已有授权入口 | 不把故障显示为缺少依赖 |
| 只有 PendingOperationId，无法证明任务仍在运行或已结束 | 显示待核对；保留引用，禁止冲突写入 | 不推断恢复完成或组件缺失 |
| Complete 且明确 Absent | 显示当前模式未安装；安装按钮另验权限 | 仅当所有可替代依赖都确认缺失时才给出缺失引导 |
| External 或已确认存在 | 显示实际来源与受限动作 | 按业务权限继续原有使用路径，无需先登记 |
| Partial、Unavailable、Unsupported 或宿主拒绝 | 分别显示缺口、读取失败、平台能力或权限原因 | 不把管理能力缺失等同于软件缺失；不绕过应用授权，不将未知写成已就绪 |

**任务证据来源。** PendingOperationId 是关联键，不是运行证明。优先复用已授权的安装任务查询与原操作回执核对状态。只有任务 ID、服务和当前目标匹配时才采用其结论。不可读、跨用户、引用陈旧或查询超时均使用待核对分支，不向观察者暴露其他账号的任务详情。

## 7. 实施顺序与变更边界

| 顺序 | 工作项 | 退出条件 |
| --- | --- | --- |
| 03-1 | 固定当前注册集合、ManageRights、平台模式、状态样本、内部 StateAsync 调用和客户端构造点。记录 O06 当前差异 | 11 个 ID 全覆盖。模拟提供者、真实业务只读探测和部署变更分开留证 |
| 03-2 | 先隔离 PostgreSQL 和 Windows Tailscale 查询副作用，核查共用包、归档及恢复路径 | 首次查询、重复查询、取消和失败不写控制根或清理事务。原授权恢复路径仍能核对回执 |
| 03-3 | 实现请求级观察服务和内部事实模型。先迁移四个共用包，再迁移 Nginx、FRP、双来源归档、PostgreSQL 和 Tailscale | 注册表无重复，内部计划和执行不再依赖用户视图。逐个样例验证来源优先级与失败保留 |
| 03-4 | 同步切换 Helper 快照、公共协议、Server 端点、桌面、Android、测试替身和序列化样本 | 生产者和消费者按单一格式构建，完整度、动作及嵌套快照往返通过，无旧字段解析或备用路由 |
| 03-5 | 接入动作解释、请求失效、任务核对和应用入口，补齐本地化及模拟并发 | 同一事实在两端不产生矛盾的缺失、忙碌、恢复判断。无权或过期结果不能进入确认 |
| 03-6 | 执行回归、隔离主机只读测试及计划冲突验证，更新实施证据和运行时跟踪项 | 下表逐项有结果。按平台记录未支持、失败、阻塞和未执行，不能用编译结果代替功能验证 |

以上是同一次接口升级内的开发顺序，不能发布只完成一半的协议。共享协议、Core 注册和 Helper 都受影响，联调需部署匹配版本的 Server 与相关 Helper，并记录原因。仅后续独立模块修改才按最小模块部署规则执行。同步更新[组件中心进度](RelaxKonOS.ComponentCenter.Progress.md)、受管运行时及对应应用文档，不能提前把本设计标成已完成。

## 8. 验收矩阵

以下均为待执行用例。复用 P1-01 的 O01–O06、H1/H2、A/B 双用户及连接代次夹具。新增系统包身份完整、身份缺失、外部变化、待办活跃、回执已提交、恢复中及权限受限样本。对每个 ID 至少提供一组支持路径和一组失败或不支持路径。

| 编号 | 输入及步骤 | 通过条件 |
| --- | --- | --- |
| 03-T01 | 枚举 ComponentIds、生产注册表、ManageRights 及清单对应关系，注入重复、未知和未注册 ID | 当前 11 项逐一匹配，frpc/frps 映射 frp，samba 映射 smb。重复拒绝，授权读取未知 ID 为 404，缺少权限映射不能允许管理 |
| 03-T02 | observer、无限定 controller、仅有 git 安装声明的 controller、文件令牌、宿主特性禁用分别 GET 与 POST | 读取与操作独立，限定账号不能计划其他组件。拒绝时不调用适配器。路由和请求组件不一致按现有检查返回错误 |
| 03-T03 | 四个共用系统包逐项测试无安装、外部、受管、包名不符、包身份缺失、索引离线、已安装版本变化 | 不用空版本猜测未安装，不把缺候选当移除。只有已核实身份和授权才允许原有登记或维护 |
| 03-T04 | sing-box、Mihomo 归档受管、待恢复、读取失败后 APT 空、官方引擎有效与完整性未知 | 高优先级权威来源不被覆盖，前序失败不丢失。Partial 不开放冲突安装。Windows Mihomo 与 Linux 路径分别验证 |
| 03-T05 | Linux Nginx 包诊断，Windows 归档、外部候选、候选失败和 PinRevision 变化 | 问题码不丢失。外部存在不报告 Absent，候选失败不确认空，Windows 不开放不支持的变更 |
| 03-T06 | FRP 两端均缺、同版完整、单边缺失、版本不符、目录失败及信任交集为空 | 两入口各显示正确版本，成对归属一致。未验证来源不能进入安装，另一端或固定版本变化使旧计划失效 |
| 03-T07 | PostgreSQL 无控制目录、已有目录权限异常、损坏结果、平台不支持、外部实例和待办 | 无新目录、锁文件或权限修改。读取异常不报告未安装，明确不支持与 Helper 离线有不同结果 |
| 03-T08 | Windows Tailscale 无根、current 与 pending 一致、事务未决、回执不匹配；Linux 读取包 | 查询不清 pending、不准备根、不启动 MSI。原操作核验仍绑定正确 ID，Linux 不走 MSI |
| 03-T09 | 同一份状态 JSON 在两端解析；删必填字段、伪造内部 ID、重复动作及缺少原因，另测 Helper 快照往返 | 合法输入决定一致，非法输入不能形成可操作状态。Helper 无用户授权字段，旧协议不被静默接收 |
| 03-T10 | 同时设置 pending 和恢复标记，分别模拟任务活动、确定停止需恢复、任务不可读；再加入一个可用替代项 | 忙碌、待核对、恢复分开。存在可用替代项不引导重复安装；只有全部确认缺失才显示缺失 |
| 03-T11 | 同组件跨 H1/H2、跨账号切换，批量和详情逆序返回，撤权后旧确认继续提交 | 过期结果不覆盖新视图，旧动作不复用，服务端仍拒绝越权变更。不得跨会话泄露操作引用 |
| 03-T12 | 显式计划后改变宿主、修订、来源、信任、固定版本、包身份或恢复状态，再提交原确认 | 逐项拒绝不匹配的目标或要求重读。无自动重选、无重复执行，不产生虚假升级或回滚记录 |
| 03-T13 | 从列表、详情、启动依赖入口分别执行首次读取、两次刷新、失败与取消 | 模拟变更、计划、下载及恢复调用均为零。隔离主机比对目录、权限、台账、pending、服务与网络副作用。访问审计单独说明 |

### 8.1 测试落点与证据

- Server 以 [ComponentLifecycleChecks](../../Tests/Server/RelaxKonOS.Server.Tests/ComponentLifecycleChecks.cs)、[ComponentCatalogChecks](../../Tests/Server/RelaxKonOS.Server.Tests/ComponentCatalogChecks.cs) 为入口，补生产 DI 集合断言、端点权限及原始事实夹具。单独验证运行时观察、计划和执行的调用计数。
- Helper 复用 [Tailscale 序列化](../../Tests/Tailscale/TailscaleSerializationChecks.cs)与[恢复检查](../../Tests/Tailscale/TailscaleRecoveryChecks.cs)。补充控制根不存在、无写权限和待办不变的前后对照。只读测试与获授权的恢复测试使用不同副本。
- 桌面覆盖 [ComponentLifecycleClientChecks](../../Tests/Client/RelaxKonOS.Installation.Tests/ComponentLifecycleClientChecks.cs)、[ComponentCenterAccessChecks](../../Tests/Client/RelaxKonOS.Installation.Tests/ComponentCenterAccessChecks.cs)、[ComponentCenterWorkspaceChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ComponentCenterWorkspaceChecks.cs)。Android 同步 ComponentRepositoryTest、ComponentDependencyRulesTest、FakeGateway 和协议样本。
- 每条记录提交、平台模式、组件 ID、来源、角色和授权范围代号、观察结果、动作与原因、端点状态、只读差异、测试方式和结果。禁止记录令牌、私钥或原始凭据。Linux 与 Windows 系统模式验证实际支持路径；用户模式按实际宿主特性验证拒绝或受限能力。
- 阻止通过的情形包括误报未安装、越权管理、读取改写事务、丢失来源失败、旧确认误执行、跨用户展示、两端消费不一致。只有声明支持的适配器分支和真实部署证据均能核对后才关闭 P1-03。
