# 内置应用无状态化 P1 · 公共边界实施方案

> 状态：待实施。基线代码 `3023dfeb1`。承接[总设计第 6 节](RelaxKonOS.StatelessApplications.Design.md)与 [P0 状态盘点](RelaxKonOS.StatelessApplications.P0.md)。文中的新增类型、问题码、测试和界面行为均为拟议设计。当前没有新增接口或变更卸载行为。

## 1. 范围、前置条件和交付物

P1-01 的环境、测试数据、操作卡与交接要求见[四种安装模式的 P0 基线与测试夹具](RelaxKonOS.StatelessApplications.P1-01.md)。实测进度以该文档的验收表为准。

P1-02 的契约字段、结果判定、服务端作用域、桌面请求失效及 O01–O05 验收见[公共观察结果与权限边界实施设计](RelaxKonOS.StatelessApplications.P1-02.md)。

P1-03 的 11 个组件 ID、适配器读取边界、权限映射、协议切换和 O06 验收见[组件中心接入设计](RelaxKonOS.StatelessApplications.P1-03.md)。

P1-04 的 A01–A08 改造、编辑器真实入口、Server 与 SSH 提交能力和会话失效验收见[文件条件写入与会话隔离设计](RelaxKonOS.StatelessApplications.P1-04.md)。

P1-05 的 D01、D02、D04、D05 读写边界、默认值、索引重建、首次配置及验收见[平台状态隔离设计](RelaxKonOS.StatelessApplications.P1-05.md)。

P1-06 的 D03 本机与 SSH 探测、四模式卸载步骤、风险判断和只读验收见[服务器中心只读卸载影响预览](RelaxKonOS.StatelessApplications.P1-06.md)。

P1-07 的专项覆盖、实际测试入口、跨应用场景、验收证据与 P2 交接条件见[集成测试与阶段验收方案](RelaxKonOS.StatelessApplications.P1-07.md)。

P1 解决三个容易导致误操作的问题。读取失败时不能显示“没有资源”；用户确认后目标变化时不能继续写入；删除平台数据之前要能看见受影响的程序、业务文件和持续任务。

| P0 证据 | P1 交付 | 留给后续阶段 |
| --- | --- | --- |
| B05、B06、B09 的管理列表依赖元数据，空列表含义不明确 | 统一观察结果、来源、完整度和动作原因，C06 先接入，提供 P2 可复用的测试样例 | P2、P3 才改 Git、Nginx、SMB 等实际发现和编辑逻辑 |
| A02 普通写入，A03 有条件写入接口但独立包保存未注入写入器，A06 已用启动时间 | A01–A08 完成会话边界核查，补齐文件冲突和身份变化处理 | 不重写文件系统，不承诺恢复已结束的会话 |
| D01–D05 分属主库、设备、桌面目录和远端安装状态 | 验证缓存隔离、偏好重置、安装发现、敏感授权与信任重建 | 不批量搬迁用户数据，不清理现有登记 |
| B07 数据与备份同根，C03、C04、C05 有跨目录引用和后台执行依赖 | D03 提供四种安装模式的只读卸载影响预览，标明证据缺口 | P4 交接执行者和密钥，P5 才改变删除范围、脚本及执行条件 |
| C06 安装所有权、来源信任与日常可见性不同 | 组件中心展示实际状态及按动作计算的限制，沿用现有计划和执行校验 | 不授予新权限，不新增软件安装、修复或回滚能力 |

**启动条件。** P0 的静态清单可支撑协议评审、模拟数据和测试准备。P0-L、P0-W、P0-U、P0-F 仍未实测。进入影响实际主机的联调前，先完成对应隔离环境、快照回退演练和原行为采证。P1 不以静态推断替代 P0 退出证据。部署差异先回填 P0，再确定默认路径和授权边界。

**额外发现。** [安装模式枚举](../../Shared/RelaxKonOS.Protocol/ServerCenter/ServerDeploymentEnums.cs)还定义 LinuxUser。[用户模式脚本](../../deployment/user/relaxkon#L436)将程序根和状态根分开。新增 P0-LU 补测，不能把 LinuxSystem 的目录公式用于 LinuxUser。

## 2. 公共架构

```mermaid
flowchart TD
  UI[应用界面] --> Gate[桌面应用权限与会话]
  Gate --> API[已有领域端点及服务端授权]
  API --> Scope[绑定主机、主体、有效系统用户与范围]
  Scope --> Adapter[领域只读适配器]
  Adapter --> Read[原生状态或受管证据]
  Read --> Result[观察结果与来源问题]
  Scope --> Policy[动作判断]
  Result --> Policy
  Policy --> UI
  UI --> Write[已有写入或变更计划入口]
  Write --> Check[重新授权、复查目标和修订]
  Check --> Commit[现有领域执行器]
  Center[服务器中心] --> Probe[本机或 SSH 只读探测]
  Probe --> Impact[客户端纯计算卸载影响]
  Impact --> Center
```

### 2.1 三条路径与职责

1. **观察**。客户端只传业务目标和已有筛选参数。Core 用认证上下文、设备或会话、主机模式、有效系统用户、应用权限和文件范围构建请求级作用域。领域适配器只读事实，在服务端过滤越权内容后返回。无权用户不能通过结果数量、异常路径或能力原因推断隐藏对象。
2. **变更**。界面只用动作判断解释按钮。现有端点再次授权，在原有实例锁或提供者的条件写入边界内核对目标及修订。读取不触发变更计划、登记、目录初始化、自动修复、下载或刷新信任。后台恢复逻辑与观察调用分开；发现现有读取附带恢复时先隔离副作用。
3. **卸载预览**。服务器中心通过部署通道读取，允许 Server 已停止。探测端只返回限定范围的证据，客户端按当前脚本规则评估。预览没有执行句柄，不调用组件计划或清理方法。预览不可用时展示缺失原因，不绕过也不改变现有确认流程。

**最小公共层。** 只共享状态语义、原因和判断约束。进程、文件、组件分别保留已有目标身份与修订类型。不增加全局资源表、通用 CRUD 端点、后台全盘扫描或必须运行的发现服务。本地 SSH、窗口偏好等无需绕行 Server。领域状态仍由领域模块解释。

### 2.2 生命周期与缓存

P1 默认按请求读取。已有缓存或界面保留上次成功值时，至少绑定主机身份、连接代次、主体、有效系统用户、授权范围、提供者及目标。权限变更、提权到期、用户切换、断连重连和主机身份变化立即清空相关结果并取消旧请求。迟到响应按代次丢弃。失败时仅可在同一有效授权范围内展示带采集时间的旧值，标为过期且禁用依赖它的写操作。权限拒绝后不保留旧值。禁止用过期数据形成新计划。

## 3. 接口设计与复用规则

下表为拟议逻辑签名。协议类型只含可公开字段，服务端内部的授权上下文、真实路径证据和密钥对象不进入共享 DTO。对现有协议采用单一当前格式，在同一变更内更新全部调用方、序列化测试、示例和文档。

### 3.1 只读观察结果

| 契约 | 字段与规则 |
| --- | --- |
| `ObservationScope`（Server 内部） | HostId、ActorId、EffectiveUser、AuthorizationScope、SessionGeneration、ProviderId。由服务端创建，请求体不得覆盖身份或权限 |
| `IResourceObserver<TQuery,TItem>.ObserveAsync(scope, query, ct)` | 返回 `Observation<TItem>`。只接受领域已验证的查询，不允许客户端指定任意扫描根、命令或运行身份 |
| `Observation<TItem>` | Outcome、Items、Sources、ObservedAtUtc。来源数组只列授权范围内计划读取的来源，记录来源标识、结果和问题码。Items 只含成功观察的事实，不用 null 条目表示失败 |
| `ObservedResource<T>` | ProviderId、ResourceKey、Origin、Revision、Value、Actions。Key 仅用于当前主机和提供者内定位。Origin 表示证据来源，不能代替安装所有权。缺少可验证修订时禁止依赖修订的编辑 |
| `ActionDecision` | Action、Availability、ReasonCode。Availability 为 Allowed、RequiresConfirmation、Denied、Unknown。除 Allowed 外必须有稳定原因。未返回的动作默认不可调用，不推断支持 |
| `ObservationIssue` | SourceId、Code、Retryable。优先沿用已有领域问题码，补充缺口用 observation.*。界面按码本地化，不传异常文本、原始命令行、密钥或未授权路径 |

| Outcome | 产生条件 | 界面和写入规则 |
| --- | --- | --- |
| Complete | 所有必需来源成功，允许零条 | 仅此时空集合可展示“当前授权范围内未发现资源”。安装资格仍由安装计划判断 |
| Partial | 至少一个来源成功，另有来源失败或身份冲突，即使成功来源为零条 | 展示成功项和缺口。禁止全量替换、依据缺失创建、批量删除。单项操作只有独立复核全部前提后才可执行 |
| Unavailable | 无可用来源，超时、离线、损坏、缺密钥或不可解析 | 显示未能确认和重试条件，不生成空配置。多个失败原因逐来源保留 |
| Unsupported | 宿主或已安装模块明确不提供此能力 | 显示平台或模块限制，不提示初始化，不把缺权限归类为不支持 |

整个请求未登录或无权时沿用 401/403，不返回资源集合。目标已知且授权可见时，单项不存在沿用领域 404。来源内部拒绝仅在可披露时给出脱敏原因。取消不发布结果，不能合并为 Complete。已有 409 冲突走重读和重新确认，格式错误、服务不可用保持领域错误语义。全局传输失败与成功响应中的 Partial 分开测试。

**合并示例。** 已授权的服务枚举成功但返回零项，配置入口读取超时，结果为 Partial、零项、一个超时原因。界面提示“服务列表为空，配置尚未核实”。禁止给出“可覆盖安装”。若两个入口均成功且无资源才显示空状态。同名不同路径不自动合并，证据矛盾标为待核实。

### 3.2 组件中心 C06 首次接入

[ComponentStateView](../../Shared/RelaxKonOS.Protocol/ManagedRuntimes/ComponentLifecycleContracts.cs#L89)已有 State、Modes、Problems、固定版本、操作引用和软件包变化信息。[ComponentEndpoints](../../RelaxKonOS.Server/Endpoints/ComponentEndpoints.cs)对状态读取和计划使用不同策略，并要求宿主支持特权操作。

- 保持 `ComponentRoutes.StatePattern` 的 GET 路径和现有读策略。扩展当前 ComponentStateView，增加必填 Observation 摘要（Outcome、Sources、ObservedAtUtc）和 Actions。State 仍为唯一的组件状态载荷，不再复制一份通用 Items。Problems 保留领域诊断，来源与动作引用同一问题码，不维护相互矛盾的两套判断。
- [IComponentLifecycleAdapter.StateAsync](../../RelaxKonOS.Server/Components/ComponentLifecycle.cs)提供事实。新增内部 `ComponentObservationService.ReadAsync(componentId, scope, ct)` 负责汇总，结合宿主特性、适配器支持、授权策略、来源、恢复状态与证据完整度生成决定。适配器必须明确区分成功确认未安装和无法查询。State 为 null、版本为空或无适配器都不能单独证明未安装。
- 逐个审核 [Components](../../RelaxKonOS.Server/Components/) 下 Archive、HostPackage、Frp、Mihomo、Nginx、PostgreSql、SingBox、Tailscale 的实际注册和读取路径。未注册、平台不支持、Helper 离线、存在 PendingOperationId、外部包变化分别构造样例。禁止为补齐摘要调用 PlanAsync 或 ExecuteAsync。
- 查看、配置编辑、启停、安装、更新、修复、回滚和卸载分别判断。组件中心只返回其负责的动作，业务动作留在对应领域。只读策略通过不等于 ManagePolicy 通过。RecoveryRequired 限制冲突变更，保留已授权的核对和恢复入口。外部系统包遵循[系统包授权设计](RelaxKonOS.PackageOwnership.Design.md)，未知来源不自动认领。
- 提交沿用 ComponentPlanRequest 的 HostId、ComponentId、ExpectedRevision、来源和信任修订、目标版本及幂等键。过期后废弃旧确认，不自动改用最新版本。遵循[受管运行时规范](RelaxKonOS.ManagedRuntimes.Design.md)。P1 不改变原有版本切换和回退事务。

### 3.3 写入修订与身份

| 对象 | 复用接口 | 必须处理的边界 |
| --- | --- | --- |
| 普通编辑文件 | [SDK WriteConditionalAsync](../../Framework/RelaxKonOS.App.SDK/ServerFilesContracts.cs)、[ConditionalFileWriteRequest](../../Shared/RelaxKonOS.Protocol/Files/ConditionalFileWrite.cs) | expectedVersion 字段必传。null 仅表示独占新建，覆盖传读取时原始字节 SHA-256。成功取返回 Version，409 text-file-changed 映射 Conflict |
| 进程 | [SystemMonitorEndpoints](../../RelaxKonOS.Server/Endpoints/SystemMonitorEndpoints.cs) 的进程 ID 与 ExpectedStartTime | 终止和提权重试都绑定用户原先确认的实例。无法取得启动时间或进程已替换时要求重新选择 |
| 受管组件 | ComponentState.Revision 和当前计划 | 不将数字修订转成文件摘要。主机变化、来源变化、恢复中、旧批准和幂等键冲突均须独立验证 |
| 预览、窗口与偏好 | 连接代次、输入摘要、当前选择及作用域 | 只用于屏蔽迟到结果。不能作为服务端写入凭证 |

**A02 的具体改法。** [NotepadApp](../../Applications/RelaxKonOS.App.Notepad/NotepadApp.cs)目前封装普通 WriteAsync。[NotepadViewModel](../../Applications/RelaxKonOS.App.Notepad/NotepadViewModel.cs)的文档递增计数用于界面并发，不能检测外部修改。参照 [CodeEditor](../../Applications/RelaxKonOS.App.CodeEditor/SdkEditorWorkspaceFiles.cs) 接入条件写入。

1. 打开时在解码前计算原字节版本，绑定主机、连接、规范目标及本次文档。编码、BOM、换行和未保存文字与基线分别维护。
2. 保存原路径带原版本。另存新文件传 null。明确覆盖已有目标前读取该目标版本并重新确认。读取失败或无读权限时禁止把失败当作新建。目标在确认后出现或内容已变化时保留编辑缓冲，提供重读或另存副本。
3. 成功后仅更新对应文档基线。请求期间用户继续输入时保留脏标志。回执不确定时沿用原有读回核实，仅同一授权与目标、字节匹配时才能确认。明确冲突不自动重发，不降级为无条件写入。
4. [ConditionalFileEditor](../../RelaxKonOS.Server/Files/ConditionalFileEditor.cs)和 [GitTextFileWrite](../../Shared/RelaxKonOS.Protocol/Git/GitTextFileWrite.cs)现有上限为 256 KiB，[端点](../../RelaxKonOS.Server/Endpoints/FileEndpoints.cs)另有请求体限制。实施前测量记事本实际可编辑上限。若已支持更大文件，先补足带条件的有界流式提交并覆盖全部调用方，再切换记事本，不静默缩小能力。原实现为同一文件句柄内校验后写入，不能据此宣称断电原子性；跨进程替换和中断分别测试并记录平台限制。

5. [ExternalAppContextFactory](../../Client/RelaxKonOS.Client/Services/AppPermissions/ExternalAppContextFactory.cs#L1067)在文件服务不支持 IEditorFileWriter 时返回 Unavailable。分别验证 Server 和 SSH 通道。不能因切换 SDK 调用而丢失已有 SSH 编辑能力；若通道缺条件写支持，先在该提供者内解决并验证，不能用先读后普通覆盖冒充条件提交。

## 4. D03 只读卸载影响预览

### 4.1 接口与交互

预览放在服务器中心卸载选项旁。主机、安装模式、保留选项或组件勾选变化时立即作废旧结果。用户主动刷新时重新探测。预览不自动提权，不执行部署、上传工具、创建远端目录、写操作回执、启停服务或修改配置。可记录正常访问审计，内容不得含秘密。

| 拟议类型或方法 | 输入或输出 |
| --- | --- |
| `UninstallPreviewRequest` | 入口、目标绑定、安装模式与标识、数据保留策略、用户选择及实际请求组件。防火墙单独维护选项不属于当前卸载请求，不接受任意扫描路径 |
| `IUninstallEvidenceReader.ReadAsync(target, ct)` | 分本机 Windows 与已验证 SSH 通道。复用已有 Probe、Status 和安装快照中的只读事实。缺项用固定只读检查器补齐，不能从现有只读方法名推断没有副作用。若依赖工具上传或新授权，返回缺证据 |
| `UninstallEvidence` | 主机与安装身份、模式、脚本版本或摘要、已验证根、目录关系、服务身份与引用、可见组件证据、来源时间及缺口。仅在授权范围内读取路径元数据或已知字段。禁止读取私钥内容、完整环境文件、数据库业务行或无界目录树 |
| `UninstallImpactEvaluator.Evaluate(request, evidence)` | 无 I/O 的纯函数。输出 PreviewId、ObservedAtUtc、输入摘要、Coverage、Selection、Steps、Impacts、Issues。PreviewId 只标识一次展示，不能提交执行 |
| `UninstallImpact` | 资源类别、脱敏位置、依赖者、动作、原因、证据等级及后果。动作区分删除、停止、保留、失去引用、无法判断。证据区分直接观测、脚本规则推导、未知 |

**展示规则。** 将“当前脚本会拒绝”“若执行到该步会删除”“保留文件但停止执行”“无法核实”分栏。同一目标可同时有多条影响。缺失安装记录、主机不匹配、权限不足、脚本版本未知、路径解析失败分别给出原因。预览证据不足不显示安全结论。不得把新预览当作执行授权，既有脚本校验即使预览通过也必须执行。新发现的风险在 P1 仅警示，测试不得在真实业务机上继续危险操作。

### 4.2 模式矩阵与算法

| 模式 | 脚本依据 | 必须在预览中体现 |
| --- | --- | --- |
| LinuxSystem | [bootstrap 卸载器](../../deployment/bootstrap/uninstall-relaxkonos.sh) | R、D、服务单元、Guardian、Helper、server.env 留存条件、D 外固定目录与显式组件清理 |
| WindowsSystem | [PowerShell 卸载器](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1) | 识别的载荷、三项服务、Junction 预期目标、主机配置留存条件、删除数据的额外确认 |
| WindowsUser | 同一 PowerShell 脚本的个人分支 | 当前用户、非提升要求、LocalAppData 根、个人权限和启动项。个人模式 SMB 步骤跳过，不套用系统服务删除或系统配置备份 |
| LinuxUser | [用户模式入口](../../deployment/user/relaxkon) | 分别解析 data、config、state、cache 根及覆盖值。两种选择都删除 data_root/server 和 bin，DB 位于 state_root/server。删除数据另查确认及清单范围，再处理 config、state、cache。无四组件选择联动 |

1. 校验连接、安装标识和模式，读取实际脚本适用规则。展示原始选择与脚本展开后的选择。除 LinuxUser 外，删除数据且空选择会展开四项，部分选择与删除数据冲突。保留数据但显式选组件仍可清组件。非法、重复和未知组件按脚本及请求校验分别报告。
2. 对比逻辑路径和解析后路径，使用平台路径比较规则与完整目录段，不能用字符串前缀判断父子关系。识别符号链接、Junction、挂载点和跨卷目标。区分解除链接和删除目标，未核实的链接不得跟随扫描。对自定义根和固定根都做检查。
3. 将每个删除候选与受保护资源双向比较。至少包括 PostgreSQL 数据和本地备份、MySQL 数据、SMB 共享、证书私钥及站点引用、Compose 定义和绑定挂载、部署 mounts、代理配置和密钥、Guardian 程序与执行目录、FRP 外部实例。不能枚举的消费者明确列为未知，不能用目录存在推断所有权。
4. 按 [ManagedComponentCleanup](../../RelaxKonOS.Server/Installations/ManagedComponentCleanup.cs) 的 SMB → Nginx → FRP → Mihomo 顺序列出可能副作用。只模拟，禁止调用 RemoveAsync、RunAsync 或任何卸载方法。遇到前置失败区分已可能执行的步骤和条件未满足的后续步骤。Mihomo 只检查残留，不能显示已删除。即使组件步骤失败也提示先前停止的服务和已处理项需要复核。
5. 单独报告服务停止对备份、续期、脚本、授权到期和告警的影响。未验证独立执行者时标注“持续执行未确认”。汇总时保留全部风险，不能用后一步拒绝清理掩盖前序影响。

**验收样例。** LinuxSystem 默认 D 为 /var/lib/relaxkonos，已确认存在 databases/…/data 和 postgresql-control/backups，用户选删除数据且组件为空。预览须显示四项隐式选择、两条潜在业务删除、数据库没有专属清理步骤。若另有 managed-mihomo 残留，同时展示预计中止、先前三项可能改动、最终删根依赖清理成功。此例仅作逻辑测试，不执行卸载。

## 5. 涉及代码与工作包顺序

下表列出后续预计触及的入口。标为核查的部分仅在测试暴露差距时修改。每个工作包合并时同步更改受影响的生产者、调用方、契约、样例、测试和本地化，禁止双格式解析、旧别名和备用路由。

| 顺序 | 范围与源码入口 | 交付和退出条件 |
| --- | --- | --- |
| P1-01 基线与测试夹具 | [P0 清单](RelaxKonOS.StatelessApplications.P0.md)、[部署测试](../../Tests/Deployment/)、[ServerCenter 测试](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/) | 先归档四种模式的脱敏路径关系、身份、读失败和组件状态样本。补 P0-LU，建立“观察不写入”断言和原容量基线。未完成实测的项目保持待验 |
| P1-02 公共结果与权限 | 拟新增 Shared/RelaxKonOS.Protocol/Common 下的观察摘要与动作决定，Server 内部新增请求作用域及聚合器。核查 [UserExecution](../../RelaxKonOS.Server/UserExecution/)、[应用权限](../../Framework/RelaxKonOS.Core/Applications/AppPermissionModel.cs)和[客户端能力封装](../../Client/RelaxKonOS.Client/Services/AppPermissions/) | 先用模拟提供者覆盖结果真值表、权限丢失、过期响应和取消。无依赖业务数据库的新表 |
| P1-03 组件垂直接入 | [组件契约](../../Shared/RelaxKonOS.Protocol/ManagedRuntimes/ComponentLifecycleContracts.cs)、[生命周期注册](../../RelaxKonOS.Server/Components/ComponentLifecycle.cs)、[端点](../../RelaxKonOS.Server/Endpoints/ComponentEndpoints.cs)、[桌面状态与计划](../../Client/RelaxKonOS.Client/Apps/ComponentCenter/ComponentPackageFreeze.cs)、[可用性判断](../../Client/RelaxKonOS.Client/Apps/ComponentCenter/ApplicationAvailability.cs) | 与所有适配器同步切换。内部读取返回领域事实，统一在边界生成必填摘要与决定，禁止用默认 Complete 填空。核查 [Tailscale 嵌套快照](../../Shared/RelaxKonOS.Protocol/Tailscale/TailscaleInstallationContracts.cs)、Android 的 Components.kt、ComponentRepository.kt 及调用方。Android 说明只放[自有文档](../../Client/RelaxKonOS.Client.Android/docs/) |
| P1-04 文件与会话 | [Notepad](../../Applications/RelaxKonOS.App.Notepad/)、[CodeEditor](../../Applications/RelaxKonOS.App.CodeEditor/)、[SDK](../../Framework/RelaxKonOS.App.SDK/ServerFilesContracts.cs)、[文件端点](../../RelaxKonOS.Server/Endpoints/FileEndpoints.cs)、[有效用户文件服务](../../RelaxKonOS.Server/UserExecution/UserExecutionFileService.cs)、[进程终止流程](../../Client/RelaxKonOS.Client/Apps/TaskManager/ProcessTerminationFlow.cs) | P1-02 后可与组件接入独立推进。先做条件写和能力等价测试，再改 A02。对其余 A 类以回归测试为主 |
| P1-05 平台状态隔离 | [Registry](../../RelaxKonOS.Server/Registry/)、[Settings](../../RelaxKonOS.Server/Settings/)、[包目录](../../Client/RelaxKonOS.Client/Services/Developer/DeveloperPackageManager.cs)、[权限文件](../../Client/RelaxKonOS.Client/Services/AppPermissions/JsonAppPermissionManager.cs)、[欢迎偏好](../../Client/RelaxKonOS.Client/Services/DesktopWelcomePreferenceStore.cs) | D01、D02、D04、D05 恢复偏好及重扫时不动外部资源，不恢复无依据授权。索引损坏时从可信包重新验证，未知包不自动激活 |
| P1-06 服务器中心预览 | [部署请求](../../Shared/RelaxKonOS.Protocol/ServerCenter/ServerDeploymentRequests.cs)、[现有快照](../../Shared/RelaxKonOS.Protocol/ServerCenter/ServerDeploymentContracts.cs)、[部署客户端](../../Client/RelaxKonOS.Client/Services/ServerCenter/ServerCenterDeploymentClient.cs)、[本机 Windows](../../Client/RelaxKonOS.Client/Services/ServerCenter/LocalWindowsServerInstaller.cs)、[SSH](../../Client/RelaxKonOS.Client/Services/ServerCenter/ServerCenterSshTransport.cs)、[界面流程](../../Client/RelaxKonOS.Client/ViewModels/ServerCenter/ServerCenterViewModel.Operations.cs) | 先做纯函数和四种夹具，再接只读提供者和 UI。预览类型优先留在客户端，不增加部署执行枚举。禁止复用会触发执行的卸载命令。现有脚本及维护入口仅作为比对依据 |
| P1-07 集成验收 | [Server 测试](../../Tests/Server/RelaxKonOS.Server.Tests/)、[安装测试](../../Tests/Client/RelaxKonOS.Installation.Tests/)、[桌面测试](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/)、[任务管理器测试](../../Tests/Client/RelaxKonOS.TaskManager.Tests/) | 完成下一节矩阵和受影响项目构建。对新增问题码核对中、英、日显示。记录未支持环境、证据位置和后续阶段，更新总设计跟踪状态 |

## 6. 可执行验收标准

下列项目均待执行。每条保留用例编号、提交、平台模式、权限、输入、预期、实际、脱敏证据和结果。失败用例应同时验证没有不期望的写入。涉及原生状态的测试用原生命令或 API 独立确认，不能只检查 UI。

### 6.1 公共边界与预览

| 编号 | 输入或故障注入 | 必须满足 |
| --- | --- | --- |
| P1-T01 | 全成功空、部分成功空、部分有值、全部超时、适配器明确不支持、未知组件、取消 | 对应 Complete、Partial、Partial、Unavailable、Unsupported、授权状态 GET 的 404、无结果。仅第一项出现确认空状态，任何失败都不触发安装 |
| P1-T02 | 只读用户、会话切换、撤权、提权到期、旧用户响应晚到 | 状态不跨身份泄露。绕过 UI 直接提交仍被原写策略拒绝，记录中无敏感路径和秘密 |
| P1-T03 | C06 外部包、未知归属、恢复中、Helper 离线、来源或版本在确认后变化 | 逐动作显示原因。Plan 与执行拒绝不匹配修订。读取次数不引发计划、升级、清理或秘密生成 |
| P1-T04 | 四种安装模式分别组合保留、显式选择、空选择删除、部分选择删除、无效参数 | 展开顺序、拒绝原因、保留配置与脚本匹配。不支持组件选择的模式不生成四项动作。比较[现有选择验证](../../Tests/Deployment/selective_uninstall_validation_checks.py) |
| P1-T05 | 默认 D、改址 D、近似同名前缀、反向包含、链接循环、失效 Junction、无法读挂载、DB 与备份同根 | 所有已知重叠均报告，不误判相邻目录。不可核实时给出缺口，不跟随越界链接，不输出秘密 |
| P1-T06 | 第四项残留、共享漂移、主机断连、切换目标、Server 已停止 | 预测正确的停止位置和前序影响。过期结果不显示为当前结论。部署通道可用时仍可做有限预览 |
| P1-T07 | 对同一夹具重复预览、刷新、取消各两次 | 模拟执行器的变更调用次数为零。真实隔离机前后对比配置、服务状态、规则、权限、任务和回执均无业务变化，访问审计单列 |

### 6.2 应用专项

| 对象 | 操作与判定 |
| --- | --- |
| A01 ImageViewer | 清缓存后替换源图重开，显示新内容，文件夹无新增旁路元数据 |
| A02 Notepad | 两端打开同一文件，先保存一端，另一端收到冲突且未保存文字仍在。新建竞态、另存覆盖、断连回读、保存中继续输入分别验证。扩展 [NotepadWorkspaceChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/NotepadWorkspaceChecks.cs) |
| A03 CodeEditor | 对 BOM、换行、编码、256 KiB 上下界和取消分别验证。冲突后原文件不变。A02 与 A03 交叉写也必须检测到冲突 |
| A04 Explorer | 新身份读取目录遵循原 ACL，旧媒体租约不可复用。中断上传不覆盖完整目标，云端恢复须重新验证凭据 |
| A05 SshFiles | 未安装 Server 的 SSH 目标可用。目标指纹变化须重验，旧连接缓存不得跨主机使用 |
| A06 TaskManager | 进程退出后复用 PID，普通及提权重试均不得终止替代进程。重开实时指标不依赖旧库 |
| A07 Terminal | 重启后可建立新 PTY。旧会话引用失效，跨用户无法读取旧输出 |
| A08 PortForwarding | 关闭会话释放监听。清偏好后不恢复活动转发，本机设置无密钥且未创建远端常驻服务 |
| D01 Registry | 两个工作空间使用同名键，切换后不串读。空注册表不清宿主资源，不触发业务初始化 |
| D02 Settings | 修改宿主实际设置后刷新，重置个人偏好不回写宿主，不重置其他用户。区分主库、运行设置文件和操作日志 |
| D03 ServerCenter | 新客户端添加已有服务器，旧安装历史与现场冲突时不重复安装。SSH 主机与平台身份分别重验。另须通过 T04–T07 |
| D04 AppInstaller | 移除索引保留包文件，合规包可重建目录，篡改包不激活，清权限后不继承敏感授权，不删除用户应用数据 |
| D05 Welcome | 分别核对工作空间完成位和本机账号标记。仅两者都未完成时自动引导。跳过或关闭不安装组件、不修改远端配置 |

### 6.3 P1 退出与 P2 交接

1. 公共 T01–T07、A01–A08、D01–D05 和 C06 读取与变更边界在适用环境通过。无权、未知和空结果分别有自动化反例。所有支持的传输路径无编辑能力回退。未执行、阻塞或不适用分别标明，不算通过。
2. 对照总设计 T01–T03、T08、T09 的 P1 子集留证。用隔离的新身份和新主库验证 A、D。预览测试不执行真实删除，不能据此宣称全新卸载重装 T06 或持续执行交接已完成。
3. 变更涉及共享协议或 Core 时按实际范围部署匹配版本并说明原因。仅服务模块变化时按仓库最小部署要求验证签名包、运行版本和健康。新增组件相关行为同步更新对应应用文档和受管运行时跟踪项。
4. 向 P2 交付观察契约、能力判断样例、授权隔离夹具、冲突测试及路径风险清单。Git 首先验证无登记发现，Nginx 验证配置节点修订，SMB 验证文本与原生 API 两种权限边界。P1 不提前删除 GitRepositories、sites.json 或 SMB 台账。
