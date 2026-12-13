# P2-03 · SMB 原生共享与管理权限分离

本文细化 [P2 §5](RelaxKonOS.StatelessApplications.P2.md) 的 B05。现状依据 [P0](RelaxKonOS.StatelessApplications.P0.md)、[SMB 应用说明](../services/file-services/RelaxKonOS.FileServices.Smb.md) 和下列源码。以下接口、策略和测试均为拟议设计，尚未实施或验收。允许先在隔离副本验证枚举，生产切换依赖 [P1-07](RelaxKonOS.StatelessApplications.P1-07.md)、B01 和 [B06](RelaxKonOS.StatelessApplications.P2-02.md) 放行。

## 1. 边界与现状

重装平台并重新授权后，应能列出受支持的普通共享。以宿主原生定义回答“配置了什么”，以服务和网络访问证据回答“现在能否访问”，以当前身份及目标能力回答“允许改什么”，以可核实的创建证据回答“能否移除”。四个判断独立。允许保留账号、共享安全策略、必要审计、操作恢复证据和可核实的所有权记录。丢失平台数据库会失去部分管理依据，无须为了查看而重建台账。

| 现有代码 | 核对结果 | 本次设计要求 |
| --- | --- | --- |
| [FileServiceManager](../../RelaxKonOS.Server/FileServices/FileServiceManager.cs)、[服务抽象](../../RelaxKonOS.Server/FileServices/Abstractions.cs) | ListSharesAsync 在无 provider 时返回空数组。变更由管理层分配新 GUID | 用带范围的观察结果区分空与不可读。首次意图即确定操作号，断连可查 |
| [SmbProviders](../../RelaxKonOS.Server/FileServices/SmbProviders.cs)、[平台适配器](../../RelaxKonOS.Server/FileServices/SmbPlatformAdapters.cs) | 两端均调用 ReadManagedSharesAsync。Linux 创建、更新、删除都走 ApplySharesAsync 整表提交。Windows 读取叠加台账，创建、更新、删除及生命周期可调用 EnsureServerSecurityAsync | 拆分枚举、单项变更及全局策略。扩大读取范围前先隔离旧写入消费者 |
| [Helper 入口](../../RelaxKonOS.PrivilegedHelper/Program.cs#L1081)、[主配置](../../RelaxKonOS.PrivilegedHelper/SambaMainConfiguration.cs)、[受管段](../../RelaxKonOS.PrivilegedHelper/SambaShareConfiguration.cs) | Linux 仅读 /etc/samba/relaxkonos.conf，缺文件返回空。应用配置涉及 TryEnsureManagedInclude、整份受管文件、testparm 与服务操作 | 从实际入口只读建图，普通操作禁止顺带建立锚点、改全局或重写全部共享 |
| [Windows 原生操作](../../RelaxKonOS.PrivilegedHelper/WindowsSmbNativeOperations.cs)、[台账](../../RelaxKonOS.Server/FileServices/WindowsSmbOwnershipLedger.cs) | NetShareEnum 已枚举有路径的非隐藏对象。ReadPermissions 仅投影允许项，多个缺失分支返回空。两端 Snapshot 未含描述及完整描述符。改路径会触发删除再创建 | 原始安全证据与展示字段分开，独立计算原生修订。禁止通过全量 DTO 更新外部共享 |
| [清理](../../RelaxKonOS.Server/Installations/ManagedComponentCleanup.cs#L106) | Linux 缺专属 include 即提前返回。其余路径用同一列表检查数据根 D 并按 Managed 删除 | 全量路径风险与可信自有候选分开，任何业务列表均不能直接驱动清理 |

本阶段不调整软件安装、更新、角色部署、软件源及平台卸载脚本。不将组件安装状态当作共享事实。保持 [P1-03](RelaxKonOS.StatelessApplications.P1-03.md) 的维护边界，涉及运行时生命周期的后续调整遵循 [受管运行时设计](RelaxKonOS.ManagedRuntimes.Design.md)。

## 2. 02a 只读发现

### 2.1 公共管线

1. [FileServiceEndpoints](../../RelaxKonOS.Server/Endpoints/FileServiceEndpoints.cs) 先校验认证、FileServices 特性、FileServicesRead 和目标范围。按 [P1-02](RelaxKonOS.StatelessApplications.P1-02.md) 构建 ObservationScope，固定主机、主体、连接代次、系统或用户模式及有效身份。整体拒绝不调用提供者。Helper 只在已授权范围内读取，不能把其系统权限转授调用者。
2. IFileServiceProvider.ObserveSharesAsync(scope, ct) 返回原生事实、来源与缺口。管理层按范围限制字段，独立查询创建凭据并计算动作。读取不建立专用目录、不补写台账、不运行安装或安全修复、不加载配置、不连接用户共享试写。审计与业务写入分开记录。
3. 服务状态、共享列表、权限、台账及账号分开汇报。无适用平台为 Unsupported，应有来源但 Helper 离线或全部读取失败为 Unavailable，有可信子集且来源有缺口为 Partial。仅 Complete 且范围明确时显示确认空。附加台账故障单列，不抹掉原生枚举结果。取消直接结束，不能转换为空集合。
4. 系统模式沿用受限执行通道。Linux 用户模式仅在有效身份可读且允许的范围内展示配置，Windows 用户模式仅在现有平台能力允许时读本机普通共享。无提供者时明确不支持，不提升、不另起服务、不把用户模式变成系统写入通道。Windows 桌面版不因可枚举就开放 Windows Server 角色安装。其他平台无适配器时禁写。

### 2.2 Linux Samba

| 步骤 | 探测与判定 |
| --- | --- |
| 确定入口 | 结合受信服务定义、覆盖项、实际 smbd 参数和已知安装布局核对配置入口，包括显式配置参数。/etc/samba/smb.conf 只作已核实默认入口。服务停止时可显示已确认磁盘定义。包装脚本、多个入口或服务与进程不一致时标记歧义，禁止猜测发布目标 |
| 建立来源图 | 按读取顺序解析 global、共享段与静态 include，保留调用位置、段上下文、键的原拼写和别名、重复顺序、续行、注释、编码、换行及字节范围。按目标版本的路径语义解析，不能确认相对基准时报告缺口。专属文件只有从入口可达才参与生效判断 |
| 控制范围 | 逐跳检查规范路径、物理文件身份、链接及授权目录。按当前递归栈识别循环，重复引用保留每个上下文。建议每入口最多 32 层、512 文件、16 MiB、5 秒，并限制重复展开次数。超限、无权、入口读取中变化均不得确认完整 |
| 计算视图 | 分列段内显式值、全局继承值、可验证有效值和来源。区分 read only 与 writable 等反向别名，保留 valid users、read list、write list 和组映射的来源。无法解析时标未知，不把展开值回填源文件。可选受限原生校验只能验证已授权入口，不运行配置中的任意命令 |
| 识别特殊来源 | homes、printers、动态替换、条件 include、重复段、copy 继承、registry、usershare 等不能静态证明时标为动态、只读或未覆盖。无法判定是否还有其他共享时返回 Partial，禁止据此判重、删除或清理。目录 ACL 与 Samba 配置单列，未读取 ACL 时不能承诺实际可写 |

示例中主文件定义全局只读并引入 team.conf，后者包含两个段。甲段仅有 comment，乙段显式覆盖只读。修改甲段描述应只影响该值，甲段仍显示继承，乙段原文不变。若新增动态 include 可能覆盖甲段，原评审失效。缺少 relaxkonos.conf 不影响两个段的展示。

### 2.3 Windows SMB

1. 在本机授权边界内使用现有 NetShareEnum 502 分页，处理 ErrorMoreData、续传游标和缓冲释放。中途失败保留已确认项并标记不完整。按宿主、服务范围及原生名称规则判重，保留原始大小写。排除 IPC$、以 $ 结尾和无路径对象，普通列表只展示可支持的磁盘共享。特殊类型不进入写路径。隐藏名称不得通过错误、数量或候选列表泄漏。
2. 单项使用 NetShareGetInfo 重新读取路径、备注、类型、属性和共享安全描述符。读取目录物理身份，另按授权取得 NTFS 权限摘要。区分描述符不可读、无 DACL、空 DACL、含拒绝项、继承或无法解析 SID。保留原始 ACE 顺序和掩码参与比较，普通接口只发脱敏摘要。不得把简化的 ReadOnly 或 GuestAllowed 当作账号实际访问结论。
3. 独立叠加 smb_windows_ownership_ledger 的创建记录、PathHash、SnapshotHash 及待核对标志。smb_windows_server_security_ledger 只属于全局策略。台账缺失、读取失败、摘要不符和记录有而系统对象消失分别报告，不伪造共享行。原快照覆盖不足时不能自动升级为完整证明。
4. 同名重建需核查原生变化证据与创建连续性。名称、相同路径及相同摘要无法排除完全同值重建。若平台不能提供可信代次或连续变更记录，明确标注不能证明连续性，拒绝依赖该证明的旧意图及清理。重新观察只恢复当前可核实的日常动作，不恢复旧所有权。

## 3. 权限和所有权

### 3.1 动作判定

服务返回逐项 ActionDecision，区分当前允许、需提升、拒绝与证据未知。只有明确允许或具备可申请提升条件的动作才展示对应入口。客户端不能放宽。管理必须具备 FileServicesManage 和目标读取范围，原生变更继续校验 HostElevationCapability.SmbManage 及现有 smb:managed 提升目标，并额外绑定主机、主体、动作、目标及评审。提升凭据本身不能证明所有权。

| 原生证据 | 查看 | 局部编辑 | 移除定义 | 清理候选 |
| --- | --- | --- | --- | --- |
| 有可信创建收据、身份连续且快照一致 | 授权字段 | 仅支持字段 | 单独评审确认 | 还须全量引用检查 |
| 外部普通共享，来源、身份和影响可证明 | 可见 | 允许安全字段，不产生创建记录 | 禁止 | 禁止 |
| 无创建记录或台账离线 | 可见，标注归属未证实 | 仅能证明无需归属且可独立复核的低风险属性。不能排除漂移时禁写 | 禁止 | 禁止 |
| 记录漂移、待恢复、同名重建疑点 | 显示差异 | 暂停，禁止自动重建快照 | 禁止 | 禁止 |
| 复杂权限、继承不明、来源缺口 | 可见部分和原因 | 禁止依赖缺失证据的字段，影响范围不明时整项只读 | 禁止 | 禁止 |
| 系统、隐藏、动态对象 | 保持隐藏或仅显示范围提示 | 禁止 | 禁止 | 禁止 |

### 3.2 操作分界

- **属性**。首版外部共享仅开放可唯一定位的描述。Linux 额外允许明确、单一、无相互覆盖的显式只读值，需独立展示权限影响。禁止用一般属性变更修改名称、路径、访客策略、账号列表、安全描述符或目录权限。Windows 改路径涉及重建，首版停用该入口并明确提示能力收窄。
- **共享权限**。独立预览和确认，只对可完整表达且有可信证据的自有目标开放。Linux 校验相关用户组、读写列表和继承，Windows 按 SID 和完整原始描述符核对。[WindowsSmbShareSecurity](../../RelaxKonOS.PrivilegedHelper/WindowsSmbShareSecurity.cs) 无法无损表示时只读。禁止把未知项转为空列表保存。
- **账号和目录**。保留已有 Linux Samba 本地账号启停与改密专用请求，禁止回显、记录口令或自动创建系统账号。Windows 不增加账号管理。Unix ACL、chown、chmod 和 NTFS ACL 修改不在共享操作内。创建引用已授权现存目录，目录不存在或访问条件不足时给出原因。
- **全局和服务**。从普通创建、编辑、移除和服务启停中拆出 EnsureServerSecurityAsync。[WindowsSmbServerSecurity](../../RelaxKonOS.PrivilegedHelper/WindowsSmbServerSecurity.cs) 变更需要独立授权、全机影响预览、原值与恢复证据。Samba 全局 include 或安全参数同理。没有独立入口时拒绝自动修改。服务控制、安装、账号及共享动作各自判断，互不授予。

## 4. 接口与数据契约

统一调整 [SmbContracts](../../Shared/RelaxKonOS.Protocol/FileServices/SmbContracts.cs)、[FileServiceProtocol](../../Shared/RelaxKonOS.Protocol/FileServices/FileServiceProtocol.cs)、[FileServiceApiRoutes](../../Shared/RelaxKonOS.Protocol/FileServices/FileServiceApiRoutes.cs) 与端点。下表为拟议的唯一目标契约，相对 FileServiceApiRoutes.Smb。沿用现有状态、连接、账号及服务动作的职责。

| 方法和路由 | 输入与返回 |
| --- | --- |
| GET /capabilities | FileServiceCapabilitiesDto 拆出原生枚举、创建、配置校验、权限读取、权限变更、服务控制和账号管理能力。移除 ManagedSharesSupported 混合开关，动作还须检查目标证据 |
| GET /shares | ObserveSharesAsync 返回 Observation<FileShareItem>。集合携带 Summary、来源覆盖、创建范围引用及父修订，单项复用 ObservedResource、Revision 和 Actions |
| GET /shares/{shareRef}/permissions | 仅返回授权可见的共享权限、目录权限、继承与缺口，提供独立权限修订。不可读的部分明确标未知 |
| POST /shares/preview | PreviewShareChangeAsync 接收 ShareChangeIntent，返回 ReviewId、有效期、脱敏差异、受影响目标、重载与访问影响、可验证范围和阻断原因。无需写入生产配置 |
| POST /shares/apply | ApplyShareChangeAsync 接收原意图、ReviewId 和客户端首次生成的 OperationId，返回 ShareChangeResult。替换原 POST /shares、PUT 和 DELETE /shares/{shareId} |
| POST /shares/{shareRef}/permissions/preview 与 /apply | 仅使用专用权限意图，绑定权限修订、目标修订和明确主体差异。不得接收目录 ACL 或账号变更。未实现无损处理的平台不开放 |
| GET /operations/{operationId} | 按原主机、主体与权限查询执行阶段、原生提交、回读、台账、审计、补偿状态及重新观察指示。无记录不能推断未提交 |

**目标引用和修订。** FileShareItem 包含 ShareRef、Name、受限 Path、Description、来源、可表达字段、OwnershipEvidence、Drift、权限摘要和服务证据。引用由服务端签发，绑定作用域、原生身份及观察代次，禁止把显示名称或客户端路径作为任意操作目标。Linux 修订覆盖入口、完整影响图、文件与目录身份、原始字节、段位置和继承链。Windows 覆盖服务范围、名称、路径及物理身份、备注、属性、原始安全描述符和可核实的变化代次。权限意图另覆盖相关目录安全证据。使用带版本的确定性长度编码和摘要，服务端与 Helper 共用测试向量，禁止按展示顺序或旧简化快照比较。

**意图与结果。** Create 指定父范围引用、ExpectedRevision、目录引用、名称、初始属性及明确初始访问策略，要求完整判重、独占创建和可持久化收据。Patch 指定 ShareRef、ExpectedRevision 和非空类型化字段补丁。RemoveDefinition 仅含目标与修订，不接受文件删除参数。禁止重复字段、全量 UpsertFileShareRequest 和任意配置文本。ReviewId 绑定主体、连接、操作、目标、修订、差异摘要及计划，建议 5 分钟过期。修改草稿、权限或修订均须重新评审。

缺修订 428，非法组合 400，未认证或无权 401/403，范围内单项缺失 404，原目标变化、评审失效或同号异意图 409。进行中返回 202 与查询位置。结果分别报告已验证、仅配置已提交、冲突、拒绝、已补偿、结果未知和待核对，附独立的 NativeCommitted、LedgerState、AuditState、VerificationState。不得把原生成功但台账失败压缩成一个 false。

**执行端。** 修改 [IPrivilegedSmbOperations](../../RelaxKonOS.Server/FileServices/IPrivilegedSmbOperations.cs)、[PrivilegedOperationContracts](../../Shared/RelaxKonOS.Protocol/Privileged/PrivilegedOperationContracts.cs)、Helper 分派及请求校验。按种类拆分 ObserveNativeShares、ReadShareEvidence、ValidateChange、ApplyChange 和独立清理复核。每次只传受限引用、操作种类、版本、允许字段和操作号。Helper 重新解析目标并校验操作范围，拒绝自由命令、任意文件名、整表替换和未经授权的字段。收紧 [SmbValidators](../../RelaxKonOS.Server/FileServices/SmbValidators.cs) 对名称、值、目录与主体的校验。清理接口仅供受信安装流程，无业务 HTTP 路由。

## 5. 02b 条件提交与故障恢复

### 5.1 公共顺序

1. 授权后生成脱敏预览。创建列出目录和初始访问策略，删除明确说明现有连接可能受影响且目录数据保留。权限变化列出新增与撤销的主体，不在预览中应用、授权或试写。
2. 提交检查操作号并按主体、主机与意图摘要去重。沿用管理层变更互斥，覆盖共享、权限、服务和清理协调。Linux 按配置入口及共享源文件串行，Windows 按服务及规范共享名串行，全局动作与单项互斥。锁内重新授权并重读原生目标、父范围、台账和权限，重算评审差异，Helper 紧邻执行再复核。
3. 先写受保护的最小恢复记录，包含操作号、执行阶段、目标、原值和预期写后摘要。缺少必要持久化能力时禁止开始。读取不依赖该记录。进程锁无法阻止第三方工具，不能可靠保护目标时降级只读，不能宣称原生接口具备原子比较交换能力。
4. 原生操作后重新枚举、单项复核并检查服务。变更自有目标仅在旧证据相符且写后状态符合预期时更新快照。外部 Patch 不写所有权。新建需具备按操作号可核实的创建收据，Linux 收据关联入口、文件、段及原生摘要，Windows 关联共享身份和描述符摘要。自有定义移除核实消失后才关闭对应记录。
5. [FileServiceAudit](../../RelaxKonOS.Server/FileServices/FileServiceAudit.cs) 保留 smb_audit_entries 和端点 CancellationToken.None 的断连后审计语义。记录主体、操作、脱敏目标、差异摘要、最终阶段和问题码，不记密码、原始描述符或完整配置。已受理操作由执行端收尾，断连后只按原号查询。重启按阶段比对原值、预期值和当前值，不自动重放。
6. 台账或审计失败时显示“系统已变更，记录待核对”，冻结依赖记录的动作。不得重复创建、将外部变更认领为自有或因审计失败直接删除成功创建的共享。补偿仅在目标仍匹配本次写后证据时执行，出现第三方变化时保留现场并转待恢复。

### 5.2 Linux 发布

- 只对可逆定位的单文件段执行字节补丁。新建仅在管理员明确选择、已授权、入口可达且无共享上下文歧义的位置插入独立段。检查所有有效来源中的同名冲突。移除仅删除有证明的目标段，保留其他段、文件、全局 include 和内容目录。
- 生成隔离候选，保留所有者、模式及 ACL，验证原始差异未超出评审。受限调用现有 testparm 校验完整候选入口和引用，不能仅验证片段。无法重现绝对 include、缺少可信工具或配置语义不明时禁写。真实切换前再次检查图、目标路径、链接及授权。
- 同卷安全替换后重新校验真实入口。运行中仅重载正确服务并复核状态，停止时不启动，仅报告磁盘结果。校验失败不发布，切换后重载或验证失败则核对写后摘要，安全时恢复原文件并重验旧配置、服务与访问。禁止用旧备份覆盖后续外部修改。

### 5.3 Windows 发布

- 描述变更使用经目标平台实测的仅备注更新方式，禁止进入现有 ApplyShare 的描述符重建或 RequiresRecreateForPath 分支。提交前后比较路径、共享安全描述符、目录 ACL 和全局设置。不能无损保持时关闭编辑。
- 新建仅使用独占原生创建，已存在即冲突，不降级为更新。显式权限变更仅修改已评审的共享安全范围。移除前按原生名称、身份连续性、路径、快照及收据重验，仅移除已授权定义。目标已消失时先核对操作，不按名称删除新对象。
- 属性补偿只写回本次修改的字段。删除后若同名被占用、旧策略无法完整恢复或身份存疑，不覆盖、不自动重建，标待恢复。发现目录 ACL 或全局策略意外变化时阻断放行并单独核查。

两端均区分配置回读、服务可用与真实访问。日常操作不收集用户网络密码，不以端口开放推断可读写。没有授权的网络样本时标记访问未验证，验收必须在隔离环境完成正反向访问。

## 6. 卸载与数据根保护

按 [P1-06](RelaxKonOS.StatelessApplications.P1-06.md) 分两次独立查询，不以业务页面可见范围作为卸载依据。

| 内部查询 | 判定与输出 |
| --- | --- |
| ObserveShareReferencesAsync | 受限检查器核对全部可能引用 D 的来源，包括外部、隐藏、动态及无台账对象。仅向预览提供必要的风险摘要。若隐藏或动态来源无法安全核对则报告未知并阻止相关数据清理。系统管理共享单列覆盖事实及风险，不能因其不可编辑而忽略 |
| ListOwnedForCleanupAsync | 只取有可信创建收据、当前身份连续、快照一致、无漂移且无待恢复的自有定义。与当前原生集合交叉核验，记录孤立、无法确认或目录交叉时阻断相关候选。空候选不证明 D 可删除 |

复用并测试 SharedPathOverlapsDataRoot，按平台大小写、分隔符边界和物理目标判断共享等于 D、包含 D、位于 D 内及链接绕向。相似前缀不能误报。缺 Linux 专属 include 最多说明该线索缺失，不能跳过风险检查。个人模式保持既有清理跳过边界。明确选择清理时仍要执行前重验两组证据，禁止顺带删除目录、恢复全局策略或更改账号。现有安装脚本无法表达时阻断对应操作并交 P5，本阶段仅以模拟执行器验证候选。

## 7. 客户端改造

| 代码范围 | 改造与交互 |
| --- | --- |
| [SDK](../../Framework/RelaxKonOS.App.SDK/ServerFileServicesContracts.cs)、[能力代理](../../Client/RelaxKonOS.Client/Services/AppPermissions/ServerFileServicesCapability.cs)、[远端客户端](../../Client/RelaxKonOS.Client/Apps/FileServices/RemoteFileServicesClient.cs) | 贯通观察、权限明细、预览、提交与查询，保留错误码、取消和操作号。读与管理分别检查，不能将未知响应转换为空或自动重试写入 |
| [FileServicesViewModel](../../Applications/RelaxKonOS.App.FileServices/FileServicesViewModel.cs) | 移除 ManagedSharesSupported 对列表加载的门控，拆开 CanManage、CanEditShare、删除、账号与服务动作。去除 EditShareAsync 的 Managed 硬限制，SaveShareAsync 不再使用 SameShare 比较替代服务器条件写入 |
| [Views](../../Applications/RelaxKonOS.App.FileServices/Views/) | Overview 区分服务、配置和可用能力。Shares 显示来源、归属、漂移、权限完整性与禁用原因。ShareDialog 区分新建和字段补丁。Confirmation 显示精确差异、访问和重载影响。Users 保持独立权限。更新中英日资源 |
| [FileSharePermissionEditor](../../Applications/RelaxKonOS.App.FileServices/FileSharePermissionEditor.cs) | 分开展示共享权限和目录权限。缺失、继承、拒绝、未知 SID 及不支持的组合以只读摘要呈现，不自动补默认允许项。显式权限提交使用独立意图 |
| [应用包](../../Applications/RelaxKonOS.App.FileServices/manifest.json)及其他调用方 | 核对能力声明、宿主注册及版本。同步切换 Android 的 Smb.kt、SmbRepository.kt、SmbScreen.kt 和相关契约测试，平台特有设计仅在 [Android 自有文档](../../Client/RelaxKonOS.Client.Android/docs/) 维护 |

打开页面分别获取状态、能力、共享与授权可读的账号。单一来源失败不清空其他事实。按主机、账号、连接代次及请求序号丢弃迟到结果。相同作用域刷新失败时旧列表明确标为过期并禁写，切换作用域立即清除引用、草稿和审批。只读用户不显示可提交的权限编辑器。

编辑时记录原引用及修订，仅提交脏字段。预览后再确认和按需提升，改动草稿即取消旧评审。409 保留同作用域草稿并重新获取事实，展示差异后由用户重新评审。断连或结果未知时禁用重复提交，重连核对原操作并刷新，禁止按同名行推断成功。移除按钮明确写“移除共享定义，保留目录和文件”。

## 8. 实施顺序与发布

| 工作包 | 交付范围 | 进入下一步的条件 |
| --- | --- | --- |
| 03a-1 | 固化当前列表、写入、清理及审计测试，隔离整表写入和卸载消费者 | 新枚举结果无法进入旧 ApplySharesAsync 或 Managed 删除循环 |
| 03a-2 | Linux 入口图与 Windows 原生证据、作用域引用和修订 | 无专属文件或台账可读，动态及隐藏范围保守处理 |
| 03a-3 | 管理层观察、台账叠加、动作判定、风险与候选模拟，客户端只读原型 | S01、S07 与 X01–X03 通过，观察零业务写入 |
| 03b-1 | 条件意图、预览、提升、Helper 复核和操作记录 | 旧修订、越权、同名重建及全局副作用测试通过 |
| 03b-2 | Linux 局部发布与 Windows 原生局部写入、受限权限变更、补偿及审计 | S02–S06、X04–X05 与实际访问证据通过 |
| 03b-3 | 各端交互、契约测试、应用说明、隔离重装与恢复演练 | 全部适用行通过，提交 P2-04 集成 |

以上是隔离开发顺序。正式切换一次更新协议、Server、受影响的模块注册与包、Helper、SDK、桌面、移动调用方、替身、示例和说明。删除旧共享写路由、旧字段及整表契约，不做双解析或回退。历史台账仅保留原始证据，不据旧格式自动认领。切换前排空操作，有未决变更时阻断。因共享契约与 Helper 均受影响，测试时记录匹配部署范围和原因。失败先冻结写入、核对原生状态再恢复匹配的软件组合，禁止以旧库覆盖实际共享。

## 9. 验收矩阵与交接

从仓库根运行 `dotnet run --project Tests/Server/RelaxKonOS.Server.Tests -- --smb-samples-only`。该入口执行现有读取失败保护及[隔离样本自检](../../Tests/Server/RelaxKonOS.Server.Tests/SmbNativeSamples.cs)。CreateSamba 在新建临时目录生成纯外部入口、带受管片段的独立入口、重复段与重复键、动态、循环、缺失、空配置和路径重叠输入。以该目录作为样本相对路径基准，Start 与 End 是外部段中唯一备注值的 UTF-8 字节区间，右端不含。重复键不作为可写目标。未通过 testparm 验证的样本不能用于实际服务发布。

WindowsPages 在 Windows 内存中构造三页九个合成对象，覆盖普通、隐藏、系统、不可读、缺失或空 DACL、拒绝与继承 ACE。原始描述符仅用于二进制比较，不解析主机账号，不修改 NTFS 权限。其他平台明确跳过此组。样本中的名称不证明归属。03-T01、03-T04、03-T06 至 03-T08、03-T12 仍需要生产提供者和隔离主机验证，实际访问另按 03-T09 执行。

沿用 [P1-01](RelaxKonOS.StatelessApplications.P1-01.md) 和 P1-07 的 E0–E6、EF、H1/H2、A/B。在隔离 Linux Samba 和 Windows Server 上验证系统模式，补用户模式与不支持平台。对照原库、清空可重建索引、独立新库重新授权。准备平台创建、外部普通、受保护、无权及漂移对象，一个无关服务，三个独立网络账号和专用测试文件。保存原文摘要、共享描述符、目录权限、全局策略、服务状态及内容清单。故障与卸载只在可恢复副本执行。

| 编号 | 步骤 | 验收标准 |
| --- | --- | --- |
| 03-T01 · S01/X01 | Linux 仅留可达原生段，Windows 移除测试台账，换库重新授权 | 普通共享按范围完整可见，无登记、默认授权或清理资格 |
| 03-T02 · X02 | 切换无提供者、Helper 离线、超时、权限不足、部分成功和完整空 | 状态明确，整体拒绝不触发提供者，账号查询失败不抹掉共享 |
| 03-T03 · X03 | 刷新和取消各两次，切换主机、账号、连接并延迟旧响应，运行预览 | 无跨作用域数据。配置、台账、ACL、目录、服务和账号零变更，必要访问审计单列 |
| 03-T04 · S02 | 混合全局继承、静态 include、注释和重复键，编辑唯一描述，再加入动态段和循环 | 原始差异仅目标字节，继承不展开，缺口阻止不安全写入和误判空 |
| 03-T05 · S02/S06 | Linux 目标同名、创建、停止状态发布、候选校验失败及重载失败 | 无覆盖或隐式启动。校验失败不切换，回退后检查原值及旧账号访问 |
| 03-T06 · S03 | Windows 分页枚举外部、自有、隐藏及复杂 DACL 共享，修改可安全编辑的备注 | 隐藏范围不扩大，无删除重建。共享描述符、NTFS ACL、全局策略逐项不变 |
| 03-T07 · S03/S05 | 对可表达自有目标单独修改共享权限，再尝试编辑拒绝、继承或未知主体 | 仅评审权限变化，不可表达时拒绝，不改目录或账号，撤销后新会话生效 |
| 03-T08 · S04/X04 | 评审后外改路径、备注、权限、源链接、同名重建或提升到期 | 原请求不执行，归属无自动修补。缺修订 428，已知修订冲突 409 |
| 03-T09 · S05 | 从独立客户端断开旧会话，分别用读写、只读、无权账号访问已有样本并尝试写专用文件 | 读写成功且回读一致，只读可读不可写，无权无法读取，拒绝操作无残留。复核无关共享 |
| 03-T10 · S06/X04 | 提交后断连、丢回执，同号重复查询及提交，另发同号异意图 | 最多执行一次，原号可核对，异意图被拒，断连后仍有审计结果或明确缺口 |
| 03-T11 · S06/X05 | 原生成功后台账或审计失败，重启；补偿前外改同一目标 | 明示已提交与待核对，不重复创建、不误删、不覆盖后续写入。恢复后复核服务与访问 |
| 03-T12 · S07 | 模拟 D 等于、包含、被包含、相似前缀、链接、隐藏、无权及无专属 include | 外部引用不漏报，未知阻止相关清理。模拟执行器只收到具备全部证明的自有候选，无真实删除 |
| 03-T13 · S04/S07 | 隔离测试中显式移除自有定义，另试外部、漂移、缺收据和同名替换 | 仅专用自有定义消失，原目录、文件内容和权限不变，其余拒绝 |
| 03-T14 · X06 | 保留业务资源，按预览在隔离副本停止 Server、卸载、重启、重装、重新授权 | 分阶段核对外部网络访问和目录清单。无法安全执行则记录阻塞交 P5，不绕过脚本 |

测试落点包括 [SmbReadChecks](../../Tests/Server/RelaxKonOS.Server.Tests/SmbReadChecks.cs)、[FileServicesLiveChecks](../../Tests/Server/RelaxKonOS.Server.Tests/FileServicesLiveChecks.cs)、[Server 测试入口](../../Tests/Server/RelaxKonOS.Server.Tests/Program.cs) 的 --file-services-only 和隔离 live 检查，以及[客户端测试](../../Tests/Client/RelaxKonOS.FileServices.Tests/)中的 ReadRecoveryChecks、安装路由及新动作矩阵。新增双端摘要一致性、配置字节金样、Helper 拒绝、审计故障、清理模拟及跨端线协议测试。

每行记录平台版本、模式、身份类别、来源覆盖、操作号、原生前后摘要、正反向访问、服务对照和恢复结论，禁止保存口令。未测、阻塞和不适用单列。适用行全部通过且现有回归无退化后关闭 B05，向 P2-04 移交证据、平台限制及 P5 阻塞项。误授权、静默覆盖、共享数据丢失、误清理或虚报成功均阻断放行。
