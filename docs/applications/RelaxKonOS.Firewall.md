# RelaxKonOS Firewall

> 状态：**已实现（Linux UFW / Windows Defender Firewall）**。Windows 系统模式与 Windows 10/11 个人模式均支持。

Firewall 已接入官方模块 `relaxkonos.firewall`，默认启用。受控 Server 配置设置 `Modules:Firewall:Enabled=false` 并重启后，`IHostFirewallService`、`/api/v1.0/firewall/*` 路由与 `server.firewall` 能力一并消失，桌面端因此在这台 Server 上阻止打开该应用。该开关不移除发布包中的代码，也不会卸载、停用或回滚宿主防火墙的现有规则与策略；需要修改宿主防火墙时必须使用应用内的显式操作与提权流程。详见[模块设计实施记录](../architecture/RelaxKonOS.ModulesAndExtensions.Design.md#firewall-与-system-performance-迁移2026-10-28)。

## P3-02 隔离观察

Linux 执行模块的 [IUfwObservation](../../Shared/RelaxKonOS.ServerModule.Firewall.Contracts/IUfwObservation.cs) 仅供隔离验证。通过原有 UfwStatus 端口，依次读取 verbose、numbered、numbered、verbose，比较两次策略和两次有序清单。停用返回 Inactive，读失败返回 Unavailable，两轮不同返回 Changed，缺默认策略、未识别行或编号不连续返回 Partial。仅完整观察携带内部摘要。摘要覆盖注释与顺序，应用不接收原始输出和注释。

每条物理规则单独保留显示编号、方向、动作、地址族、接口、源目标、端口与协议。等价地址归一后标记语义重复项。IPv4 与 IPv6 不因相邻而合并。两轮相同不能排除中途变化后恢复，显示编号、重复标记及内部摘要均不授予写权限。正式 API 仍使用下述现有路径。生产界面与条件写入待接入。

Windows 试点从 IWindowsFirewallObservation 经 WindowsObserveRules 端口发出固定的 FirewallObserveWindowsRules 请求。Helper [本机 CIM 读取器](../../RelaxKonOS.PrivilegedHelper/WindowsFirewallObservation.cs) 仅访问本机 root/StandardCimv2 的预定义表。读取规则与配置文件的策略值，按 InstanceID 关联应用、服务、端口、地址、接口及接口类型。显示名仅作展示，控制字符导致该字段缺失。同名规则逐条保留。原生 ID 重复时不关联过滤条件，单表重复匹配也不任选一条。返回的 ReadFilters 标识成功读取的表，过滤条件为 null 时不能推断为不受限制。策略来源字段按提供程序原值保留，不能据此断言本地规则一定生效或可修改。

此操作仅供内部证据采集。单表上限 16384 条，原生响应编码前不超过 8 MiB。规则主表失败时报告不可用，其他表不可读时保留规则并标注缺口。宿主不接受附加写入字段，模块拒绝重复字段、缺字段或来源标志矛盾的响应。涉及 Helper、Core 及共享契约，后续设备验证须部署匹配构建，单独更新执行模块不能覆盖这条链路。

### 隔离 HTTP 与 SDK

试点宿主使用 AddFirewallObservation 和 MapFirewallObservation 注册模块代理和 GET /api/v1.0/firewall/rules。与正式宿主分开装配，不同时映射两种规则接口。请求不带参数。宿主选定平台与连接代次，读取前后核实授权，Windows 在两轮之间再核实。返回 FirewallRuleSet，禁止缓存。无登录、权限不足或当前连接失效时拒绝请求，不提供按行号修改或删除的路由。

桌面试点通过 IServerFirewallObservation.ObserveRulesAsync 获取这份快照。ServerFirewallObservationCapability 绑定窗口生命周期、服务器连接及 server.firewall.read 权限修订，不要求管理授权。仅接受目标响应对象，不解析规则数组，不自动提权或重试。生产应用未切换。

### 隔离规则变更预览

IServerFirewallObservation.PreviewRuleChangeAsync 调用 POST /api/v1.0/firewall/rules/preview。仅 controller 可预览，桌面端同时检查 server.firewall.read 与 server.firewall.manage 及其授权修订。此请求不申请宿主提权，不修改规则。输入为 [FirewallRuleChange](../../Shared/RelaxKonOS.Protocol/Firewall/FirewallRuleChange.cs)。

| 意图 | 必要字段 | 禁止字段 |
| --- | --- | --- |
| Create | expectedRuleSetRevision、desired | ruleRef、expectedRevision |
| Update | expectedRuleSetRevision、ruleRef、expectedRevision、desired | 显示序号、客户端安全断言 |
| Remove | expectedRuleSetRevision、ruleRef、expectedRevision | desired |

desired 仅含动作、方向、协议、源地址、目标地址和端口。仅接受明确地址、规范网络前缀或 any，端口须符合协议。格式错误返回 400，缺少修订返回 428，引用、集合或评审失效返回 409。成功响应返回原意图、受影响的脱敏规则及阻断原因。创建时受影响的原规则为空。双栈关联要求宿主提供伴随规则引用，另行检查两个地址族及其余范围，不根据相邻位置推断。更新 UFW 时，显式源或目标地址必须适用于全部受影响的地址族。双栈关联更新只接受两端均为 any。存在阻断原因时不签发 reviewId 或 expiresAt。

[宿主评审](../../RelaxKonOS.Server/Firewall/FirewallRuleReview.cs) 在检查依赖前后核对集合。策略管理、不能完整表达的范围、冲突、共享引用、无法证明条件写入、管理连接不明、缺独立控制台或恢复依据均阻断。当前隔离实现保守地要求所有规则变更具备独立恢复路径。评审最长两分钟，受证据期限限制。再次验证时核对原意图、连接代次、集合、目标、关联、引用、管理通道和恢复证据，不续期。当前原生身份绑定、部署来源覆盖、条件写入能力及通道证据由隔离夹具提供，引用复核使用临时 SQLite。正式执行端、真实管理通道探测、持久恢复和启动后验证均未放行。

### 自动规则归属与引用

[FirewallReferenceLedger](../../RelaxKonOS.Server/Firewall/FirewallReferenceLedger.cs) 使用 HostGlobal 迁移 27 的 firewall_rule_responsibilities。此表只记录部署责任，不参与 GET 观察。绑定键取自主机、平台、策略范围和原生身份。应用与安装实例共同标识引用方。创建回执、发起方、原值、写后状态、当前引用集合、漂移标志和代次受数据保护。插入不覆盖已有记录，后续变更按原回执与上一代次比较更新。

- 新建要求宿主提供与回执对应的独立创建凭据。复用要求前后状态相同。已有外部规则即使被复用和释放，也不产生自动删除权限。
- 释放预览只读。实际释放只更新引用关系。仍有引用、对象缺失、已发生漂移、非引用方或未登记时，不提出删除。只有新建规则最后一个引用释放并核对原生状态后，才可进入移除评审。新引用或代次变化会使旧计划失效，移除前仍需持锁复核。
- 显式变更评审在同一只读事务中检查目标与关联规则。外部来源覆盖缺失、发现引用、创建凭据丢失、记录漂移或无法解密时阻断。引用增加后再释放也会改变修订，旧评审不能复用。
- 现用部署脚本未切换。[Windows 系统模式](../../deployment/launcher/src/windows/actions.inc.ps1) 的分组与名称、[Linux](../../deployment/launcher/src/linux/actions.inc.sh) 的 UFW 注释与序号都不足以证明创建归属。现有 firewalld 记录也不会导入为本表的创建凭据。真实部署端尚须在创建时记录受信证据并验证安装实例与规则的关联，不能从历史命名推断。

### 条件执行和中断恢复

[ReviewedFirewallDeployment](../../RelaxKonOS.Server/Firewall/ReviewedFirewallDeployment.cs) 目前仅接入隔离执行器。HostGlobal 迁移 28 的 firewall_rule_operations 记录受保护的准备计划和阶段历史。按主机、主体、工作区、设备、应用和平台限制回执读取。原连接断开后，同一归属可重新授权查询。相同操作号和意图只读原回执，换意图或换号复用同一评审被拒绝。

- 先复验评审与授权，受限端准备密封的原生恢复依据。提交 Prepared 后，占用该主机唯一未决槽位，冻结自动规则引用变更。再次核验目标、集合、依赖和提权。准备阶段失败记 NotDispatched。
- 先持久化 Dispatching，再进入原生条件写入。受限端必须在原生锁内比较当前状态，不能保证时拒绝。回执绑定操作号、恢复修订和原生修订。无可信回执保持 Unconfirmed。写后读取与预期一致且允许、拒绝、管理通道三类检查均通过，才能记 Verified。
- 检查失败且当前值仍匹配预期写后值时，先记录 Restoring，再由受限端条件恢复。原值和三类检查复验通过才记 Restored，不能确认时保留 RecoveryRequired 并阻断后续变更。查询可核对受保护历史和受限端回执，不能派发写入或补偿。
- 跨进程互斥按操作号区分存活执行者和中断任务，域名与 Compose 分离。单独测试命令为 Server.Tests --firewall-reviewed-recovery-only。规则删除、防火墙停用、默认策略变更各覆盖预备、派发、写后未记回执、原生回执已落盘、提交、恢复中、恢复已落盘七个中断点。测试进程使用临时数据库和文件模拟原生效果，未执行系统命令或探测真实连通性。真实受限执行器尚待接入。

### 试点提交及回执

- ApplyRuleChangeAsync 向 POST /api/v1.0/firewall/rules/apply 提交 operationId、原始 change 和 reviewId。桌面仅接受本连接、本权限修订下取得的评审实例，尝试提交后不能重复使用。专用 FirewallRuleApply 提权目标为 firewall:rule: 后接操作号（N 格式）、换行和 reviewId 拼接后的 SHA-256 大写十六进制摘要。提权返回后再次核对授权及有效期。明确未发送时抛出 FirewallNotSubmittedException，发送后异常不得自动重试。
- GetOperationAsync 使用 GET /api/v1.0/firewall/operations/{operationId}。两个端点都验证 controller、当前连接和操作归属。同号同意图重放及查询无需再次提权。404 表示无可用回执，不能推定没有执行。响应不缓存，仅包括操作号、阶段、时间以及可用的允许、拒绝和管理路径核验结果。Verified 和 Restored 必须携带三项通过的检查。原生修订、恢复凭据和内部审计历史不外发。

### 启停和默认策略评审（隔离宿主）

[FirewallPolicyReview](../../RelaxKonOS.Server/Firewall/FirewallPolicyReview.cs) 将 SetEnabled 与 SetDefaults 分开授权，禁止混合参数。评审从同一轮原生观察取得规则集合修订和策略原值。UFW 停用时保留停用事实，因规则不可见而阻断远程启用。Windows 保留三个配置文件各自的值，拒绝未知、排除接口或受限配置。原始 CIM 信息仅供宿主使用。

宿主检查本地管理权、条件写入、管理路径、独立控制台、恢复依据和不同的允许与拒绝探测目标。再次读取集合、复核权限后签发最长两分钟的评审凭据。重新验证不能延长原有效期。策略评审和单条规则评审使用不同的保护用途。当前证据由测试夹具提供，尚未接入生产接口或真实受限执行器。评审通过不代表已经验证写后连通性。

[策略协议](../../Shared/RelaxKonOS.Protocol/Firewall/FirewallPolicyContracts.cs) 使用 FirewallSetEnabled 和 FirewallSetDefaults 两种提升能力，目标前缀分别为 `firewall:enabled:` 与 `firewall:defaults:`，摘要算法与规则操作一致。三种操作均需显式申请本次评审对应的目标。系统管理员和已验证会话可在申请时复用身份，执行时仍检查目标及其授权来源。自动授权依赖当前系统管理员资格，记忆授权依赖当前会话中的验证记录。

[策略执行](../../RelaxKonOS.Server/Firewall/ReviewedFirewallDeployment.cs) 与规则执行共用 HostGlobal 的 firewall_rule_operations 唯一未决约束和状态机。二者使用独立的宿主执行器类型、所有者摘要和保护用途。策略请求按变更及评审凭据去重，换操作号不能复用评审。预备后再次核准权限和修订。回执丢失时仅查询原操作，管理路径或允许、拒绝探测失败时只对匹配预期写后修订的现场尝试条件恢复。

### 策略 HTTP 接口（仅隔离宿主）

- GET `/api/v1.0/firewall/policy` 返回观察摘要、策略修订、配置列表和 CanReview。观察者可读，控制端仅在集合完整且策略可表达时可发起评审。UFW 停用时保留停用事实。Windows 只输出 domain、private、public 或 unknown，不传原生 ID、排除接口及宿主证据。不能识别或受限的配置不发写修订。
- POST `/api/v1.0/firewall/policy/preview` 提交 action、expectedRevision 和对应的 enabled 或 incoming、outgoing。响应回显原始意图和脱敏原值，阻断时不含有效凭据。调用端不能提交恢复方案。
- POST `/api/v1.0/firewall/policy/apply` 提交 operationId、change、reviewId。GET `/api/v1.0/firewall/policy/operations/{operationId}` 只查询策略回执。两者及预览均要求控制权限，首次执行另需目标匹配的提升授权。丢失应答后只查询原操作号。

桌面 SDK 的 IServerFirewallObservation 提供 ObservePolicyAsync、PreviewPolicyAsync、ApplyPolicyAsync 和 GetPolicyOperationAsync。审批仅接受当前连接中取得的评审对象，按读写权限修订绑定。提权前消费该对象，提权后重查权限和期限。过期或未发送时须重新预览，发送后状态未知时用原操作号查询策略回执。规则和策略使用各自的查询路由。

### 试点界面

[FirewallObservationView](../../Applications/RelaxKonOS.App.Firewall/Views/FirewallObservationView.axaml) 仅供隔离宿主使用。UFW 列出物理编号、地址族、接口、源目标、端口和方向。Windows 显示策略来源类型、规则启用状态、网络配置文件、本地和远端范围、接口及程序或服务限制提示。部分结果列出缺失来源，缺少的端口和地址按未知显示。只有完整且无规则的结果使用空列表提示。停用的 UFW 和跨轮变化分别提示。

刷新仅按相同作用域内非歧义的 ResourceKey 恢复选择。重复项、已消失的引用不续选。读取失败清空数据，切换连接或移除视图时退役当前模型。中英日文案随系统语言刷新。

控制端按服务端授权显示创建、修改和删除操作。预览绑定规则引用和集合修订，逐项列出关联影响，包括双栈规则。修改草稿或预览过期后须重新预览并勾选确认。提交结果未知时保留操作号并阻止重复提交，重新打开后可输入操作号查询回执。查询只发 GET。生产入口仍未切换。

策略页按需读取，分别显示 UFW 或 Windows 各网络配置的启停状态及入站、出站默认动作。不同配置值不一致时，下拉框留空，必须明确选择。启停草稿不携带默认动作。预览逐项对比原值及变化，原值不一致、编辑、到期或连接失效均使确认失效。停用 UFW 缺少规则依据时只读。规则与策略页面共用未决操作限制，未确认结果时只能查询当前类型的回执。重新打开后需先进入对应页面再输入操作号。

### 规则引用及集合修订

隔离宿主通过 [FirewallRuleObservation](../../RelaxKonOS.Server/Firewall/FirewallRuleObservation.cs) 将两端结果投影为 [FirewallRuleSet](../../Shared/RelaxKonOS.Protocol/Firewall/FirewallRuleSet.cs)。FirewallRead 仅接受已认证的 observer 或 controller，ObservationScope 还要求宿主提供 Firewall 特性和有效身份，文件专用令牌无权访问。宿主提供连接代次与平台，观察前后核验授权。Windows 对比两轮读取，期间再复核一次。跨轮变化不拼接数据。

- Rules 使用公共观察结构。ResourceKey 即 RuleRef，按主机、主体、工作区、设备、会话、应用、连接代次和平台绑定，仅在当前服务进程内可复用。UFW 以规范化规则内容区分身份，显示编号不参与身份。Windows 以策略来源类型、来源和原生 ID 区分身份。重复项只发当次展示引用，不发单项修订。
- RuleSetRevision 覆盖完整集合及默认策略。顺序变化、成员变化、策略接管或约束变化均需重新观察。部分覆盖保留可读规则，集合及单项修订均为空。停用的 UFW 返回 Unavailable 和 inactive。Windows 单独报告各过滤器覆盖情况，程序路径、服务名、包标识、原生 ID 与策略存储名称不进入客户端结果。
- 完整集合向 controller 提供需要评审的 create 决策。仅非歧义且能完整转换为结构化草稿的本机规则可获得需要评审的 update 和 remove 决策。观察者、受管规则、读取不完整或无法表达限制时不开放对应动作。桌面 SDK 另外检查连接角色和应用权限。操作提示不会替代授权、预览或提权。模块在现有驻留租约内返回共享 DTO，Core 负责授权和投影。

## 定位与范围

Firewall 是 RelaxKonOS 的内置宿主防火墙编辑器。它读取并修改宿主防火墙的启用状态、默认入/出站策略和编号规则；Linux 使用 UFW，Windows 使用 Windows Defender Firewall。操作只接受结构化字段；Linux 不导入 iptables/nftables 配置，Windows 只编辑本应用管理的规则。

## 用户流程

1. 登录后，Shell 根据 `server.firewall` 能力和 Linux/Windows 平台显示应用。
2. 应用读取 UFW 状态和编号规则；UFW 未安装、命令不可用或缺少特权时显示稳定问题码。
3. 应用分"概览"和"规则"两页。概览用状态药丸（已启用／未启用／不可用／读取中）和事实表（后端、版本、入站策略、出站策略）描述宿主；服务动作按现状只提供一个：已启用时只有"停用防火墙"（描边危险动作），未启用时只有"启用防火墙"（主动作），Windows 后端因三个配置可能不一致而同时提供两者。规则表显示编号、动作（允许／拒绝／限速三色标签）、方向、协议、IP 版本、来源、目标和端口，`any` 显示为本地化"任意"，可按编号、地址、端口或动作筛选；选中一行在表下列出该规则的完整读回语句。UFW 为任意地址规则自动生成的相邻 IPv4/IPv6 项会合并显示为一条逻辑规则，更新或删除时会一起处理。
4. 默认策略是可放弃的草稿：只有与宿主上报值不同时"保存默认策略"才可用，并就地显示"入站：拒绝 → 允许"的差异；选择拒绝时额外提示会中断当前管理会话。启用、停用、保存默认策略和删除规则都先经确认对话框，拒绝确认不会发出任何请求；成功写入后立即重新读取宿主，并按规则编号恢复选中行。
5. 新增和编辑规则在模态弹窗内完成：来源、目标和端口留空表示任意，端口必须是单值或"起始:结束"范围，协议为任意时端口也只能是任意。字段问题就地显示，校验未通过时提交按钮不可用，弹窗同时以表格相同的句式预览将要提交的规则。宿主拒绝时在弹窗内给出可读原因（例如规则编号已不存在），草稿保留，不显示原始问题码。页面始终提示这些变更可能中断当前会话。
6. 只读授权、宿主不可用（例如未安装 UFW）与 Windows 三个配置不一致各有独立提示；只读时写入动作禁用并说明原因，不可用时写入动作整体隐藏。
7. 经系统账户认证的 root/宿主管理员无需重复输入密码；每次变更重新检查当前管理员策略。普通用户及 Alias 会话经统一授权入口验证所选管理员账户，取得 `firewallChange` + `host/firewall` 的五分钟、令牌绑定授权后重试一次。操作确认仍保留；变更请求不携带密码。

## 架构边界

`IHostFirewallService` 的根注册是租约代理，首次获准的业务调用才创建平台服务对象；只有真实 Task 完成后归还租约；取消请求本身不提前结束非合作执行。目录、能力读取及被认证、部署能力或提权检查拒绝的请求不加载平台服务。无活动租约时允许按策略或管理员显式尝试释放对象，下次调用创建新代次。

该边界没有模块自有后台任务、Hub、流式结果、计时器或恢复台账，7 个方法都返回已完成物化的 DTO；唯一调用方为静态 Firewall 端点。当前 `IHostFirewallService`、共享错误与 Firewall 专有 Host 端口位于 `RelaxKonOS.ServerModule.Firewall.Contracts`，Linux/Windows 平台 facade 位于独立 `RelaxKonOS.ServerModule.Firewall` 程序集。Host 每代使用 collectible ALC 加载当前唯一 ABI，根容器不引用实现 Type；模块只借用 `IFirewallHostOperations` 和字符串/枚举日志端口。Core 适配器仅把封闭 Firewall enum/字段映射到原特权传输，不向模块开放通用特权操作。释放不会销毁这些共享服务。Helper 的串行操作和操作系统规则继续由原所有者负责；休眠不卸载 UFW、不停止 Windows Firewall、不变更规则，也不重放已提交的特权请求。Linux 静态解析正则随执行程序集代次进入可回收上下文；释放请求与 GC 已观察回收分开。生产仅保留弱引用并限制最多4个尚未回收的旧上下文，不强制全局 GC；超限拒绝新代次，不切回根 DI。Host 重新创建已知共享异常、取消异常和有界未知失败，不跨边界携带原异常/Inner/私有栈到调用方或日志缓存。当前验证由模块边界里程碑记录拥有；仍没有生产内存收益、冷启动或真实宿主写操作中断矩阵的证明。

| 层 | 职责 |
| --- | --- |
| Protocol | `Firewall*` DTO 与 `/api/v1.0/firewall/*` 路由，传输结构化策略和规则，不传 shell 命令。 |
| Client | Avalonia 本地窗口、状态和操作确认；`IServerFirewall` 经统一 `IHostElevationBroker` 授权并带 JWT 调用服务端。 |
| Server | `IHostElevationSessionStore` 统一检查动态管理员资格或精确临时授权；`IHostFirewallService` 为宿主防火墙边界。 |
| Linux Provider | `LinuxUfwFirewallService` 经 `IFirewallHostOperations` 请求封闭 Firewall 操作，由 Host 适配器发送原 `FirewallUfw*` 请求；Helper 使用固定 UFW 路径，规则的动作、方向、协议、端口和 IP/CIDR 均经过白名单/范围校验。 |

## 平台与权限

| 平台 | 状态 | 说明 |
| --- | --- | --- |
| Linux Server（UFW 已安装） | 已实现 | 通过 root-owned helper 管理。RelaxKonOS Server 仅获准以 `sudo -n` 调用该 helper。 |
| Linux Server（无 UFW） | 不支持 | 返回 `firewall.ufw_not_installed`，不会尝试安装或切换后端。 |
| Windows 系统／个人模式 | 已实现 | WindowsFirewallService 经 Helper 的 FirewallWindows* 固定操作调用 Windows COM API。 |

Linux 部署脚本会安装 root:root 的统一 `RelaxKonOS.PrivilegedHelper`，并创建仅允许 Server 服务账户无密码调用该固定 apphost 的 `sudoers` 规则。Helper 不是常驻进程，只接受版本化的封闭 `FirewallUfw*` operation，并再次校验参数后才执行 UFW。应用绝不把用户密码传给 `sudo`，也不接受任意命令。Helper 或其权限缺失时返回 `firewall.privileged_proxy_required`。

安装脚本默认创建 `relaxkonos-server` 系统账户并以其运行 Server；可用第五个参数指定已有账户（例如开发机上的 `nanami`）。脚本可重复执行：它会修复 helper、sudoers 规则、服务单元和运行数据目录权限，而不会自动启用 UFW。

## 安全与错误行为

- API 需要 JWT；变更端点检查当前宿主策略或当前令牌的 `firewallChange` / `host/firewall` grant。缺少授权返回 `firewall.elevation_required`；管理员认证问题码由统一提权入口返回。
- 已删除 `credentialConfirmation` 及 DELETE 请求体，密码只发送至统一管理员认证入口，不保留旧格式。管理员账户必须通过 PAM 与固定 Helper 的 root sudoers 资格检查；不能只凭用户自己的有效密码授权。
- 不接受 shell 字符串。协议仅允许 `allow`/`deny`/`reject`/`limit`、`in`/`out`、`tcp`/`udp`/`any`、合法端口（或范围）和 IP/CIDR（或 `any`）。来源、目标和端口留空时按 `any` 处理，界面会给出格式示例。
- 修改规则使用受限的 `replace` helper 子命令：先删除该编号，再以相同编号插入经过验证的新规则，从而保留其他规则的相对顺序；它不接受任意 UFW 参数。
- UFW 原始 stderr、密码及规则以外的敏感信息不回显给客户端；日志只记录退出状态。
- 编号规则读取失败返回 HTTP 503 与稳定 `problemCode`，不把 Helper 拒绝或不可用映射成成功的空规则集合。
- 本版本不持久化配置副本；UFW 是唯一数据来源。刷新、断线重连后重新读取主机状态。

## 验收

- Linux + root：状态、规则读取和全部变更不显示密码输入；已启用时“启用”不可用，已禁用时“禁用”不可用。
- Linux + 非 root 管理员：无需重复密码，撤权后停止自动授权。
- Linux + 普通用户 / Alias：通过有效管理员账户精确授权；非管理员的有效密码不能获得权限。
- Linux + 无 UFW / 无特权：应用稳定显示不可用/需要特权代理，且不执行替代命令。
- Windows：登录后的桌面与开始菜单显示 Firewall；缺少 Helper 时显示不可用；策略受组策略限制时拒绝写入。
- 三种语言切换后，应用名称、按钮、提示与错误文案均使用对应语言资源；规则表的动作、方向、协议与"任意"标签随语言切换，不暴露 UFW 记号。
- 默认策略与宿主一致时无法保存；改动后出现"有未保存的修改"，改回宿主值后消失；拒绝确认时宿主状态不变。
- 删除规则、启停防火墙与保存默认策略都先显示确认；宿主拒绝时弹窗保留草稿并给出原因。

## Windows Defender Firewall

Windows 后端只管理 `RelaxKonOS Firewall` 分组及 `RelaxKonOS.Firewall.<编号>` 名称的规则，编号稳定，不随删除其他规则改变。系统、第三方与部署向导规则不在编辑列表中。新规则适用 Domain/Private/Public 三个配置；启停与默认策略也同时应用于三个配置。默认策略不一致时 Server 返回 null，UI 不把它当作统一策略。

允许／阻止、入／出站、TCP／UDP／任意协议、IP/CIDR、单端口与范围均在 Server 和 Helper 校验；Windows 不支持 reject/limit，任意协议只能使用任意端口。入站端口是本地端口，出站端口是远程端口。Helper 使用原生 COM 接口，不运行 PowerShell 或用户命令。变更通过统一 `FirewallChange` + `host/firewall` 精确授权。

Helper 串行执行操作；规则替换在添加失败时尝试恢复旧规则，配置变更失败时尝试恢复原值。此过程不是操作系统事务，失败后必须重新读取事实。组策略限制或 Helper 不可用时返回失败。原生读检查已在 Windows 执行；真实主机启停、默认策略和规则变更仍需在隔离测试主机验收。


### Server资源基线（2026-11-05）

当前Firewall对象/代码释放层级、真实Helper只读测量缺口与验收门槛见[MB-01A报告](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)与[全模块资源清单](../architecture/RelaxKonOS.ServerModuleResources.Inventory.md)。完整宿主启动/闲时与局部业务夹具分开记录；MB-01整体仍开放，不据对象释放、进程关闭或ALC检查声称生产内存下降。

### 完整宿主基线（2026-11-06）

Windows Personal 模式通过真实 Defender Helper 只读状态和规则查询，并在自然休眠后重读。Linux 真实 UFW 只读和 System 模式联合失败各自保留。User Mode 中的 Firewall 门禁和整项缺口见[MB-01B 报告](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。
