# P1-02 · 公共观察结果与权限边界实施设计

> 状态：待实施。源码基线 `3023dfeb1`。承接 [P1 公共边界方案](RelaxKonOS.StatelessApplications.P1.md) 与 [P1-01 基线夹具](RelaxKonOS.StatelessApplications.P1-01.md) 的 O01–O05。本文区分现行代码和拟议接口，不代表已有端点已接入或实机验收已通过。

## 1. 本阶段交付边界

观察指在当前权限范围内读取一组事实，并说明来源是否完整、能否据此做决定。例如服务查询成功返回零项，配置查询超时，界面应显示“服务列表为空，配置尚未核实”，不能据此开放覆盖安装。

| 本阶段交付 | 明确留到后续 |
| --- | --- |
| 共享结果类型、组合规则、线格式样本和不变量校验 | P1-03 将摘要和动作接入 ComponentStateView，同步全部构造点、客户端与嵌套快照 |
| 服务端请求作用域、受权来源计划、纯聚合器和动作判断接口 | 不新增资源扫描路由、安装 API、权限表、辅助服务或通用写接口 |
| 桌面端请求代次、失效和显示规则，模拟提供者与授权反例 | P1-04 改记事本，P1-05 核对平台数据，P1-06 实现卸载预览 |
| O01–O05 合约测试与 P1-03 消费样例 | 不切换真实组件生命周期，不删除元数据，不改变卸载脚本和现有信任范围 |

可用模拟提供者开展本阶段。涉及真实主机的联调仍需对应 P0 的隔离环境及恢复证据。P1-01 未实测项保持未验证，不能用下文样例替代现场记录。

## 2. 当前权限链与设计约束

| 现有入口 | 从代码确认的行为 | P1-02 的约束 |
| --- | --- | --- |
| [AppPermissionEvaluator](../../Framework/RelaxKonOS.Core/Applications/AppPermissionModel.cs#L95)、[JsonAppPermissionManager](../../Client/RelaxKonOS.Client/Services/AppPermissions/JsonAppPermissionManager.cs) | 校验已知能力、应用身份与 Manifest 声明。生效范围内显式拒绝优先，其次用户或临时许可，再交默认策略。桌面管理器有临时许可及持久化决定 | 观察不得顺便弹出授权、续期或改写决定。桌面许可只约束客户端调用，不能替代服务端授权 |
| [IAuthSession](../../Client/RelaxKonOS.Client/Services/Auth/IAuthSession.cs) | ServiceId 是稳定连接标识，EffectiveBaseUrl 可随 SSH 隧道变化，提供 StateChanged | 缓存与响应归属不能仅按 URL、端口或用户名判断。重连时即使 ServiceId 相同也要丢弃旧请求 |
| [认证注册](../../RelaxKonOS.Server/Startup/AuthenticationServiceRegistration.cs#L198)、[文件策略](../../RelaxKonOS.Server/Files/FileAuthorizationPolicies.cs) | 文件策略接受 User 和 FileCapability。文件令牌需具备对应 list、read、write 或 manage 范围，普通用户按既有认证与资源边界处理 | 不假定 manage 隐含其他范围，不要求普通用户携带文件令牌字段。文件能力不得扩展到组件、部署或管理端点 |
| [文件令牌签发](../../RelaxKonOS.Server/Endpoints/AppCapabilityEndpoints.cs#L24)、[JwtTokenService](../../RelaxKonOS.Server/Identity/JwtTokenService.cs#L73) | 认证用户申请指定应用和范围，文件令牌含 sub、workspace_id、device_id、app_id、security_version、jti、类型与范围。没有普通会话的 sid、amr 或角色 | 仅消费认证中间件验证后的声明。普通请求体中的 AppId 不能证明应用身份。不能推断服务器独立核验了桌面授权记录 |
| [SessionValidityService](../../RelaxKonOS.Server/Identity/SessionValidityService.cs#L33) | IsValid 核对主体、安全版本及适用身份字段；IsLiveSession 另查持久会话、状态、用户及认证方式。所有者设备登录另验设备 | 两者含义不同。保持各领域既有的实时会话要求，不能对文件令牌统一调用需要 sid 的检查，也不能用普通 IsValid 代替提权所需的活跃会话 |
| [有效用户解析](../../RelaxKonOS.Server/UserExecution/UserExecutionContextResolver.cs)、[身份上下文](../../RelaxKonOS.Server/UserExecution/UserExecutionContext.cs) | Resolve 从认证主体回查用户和系统身份并检查执行资格。身份不可用、不匹配、平台不支持均有领域错误 | 只有依赖用户身份的来源才解析系统用户。失败不得退回 Server 进程身份或自动提权。禁止从查询参数接收 UID、用户名、主目录或角色 |
| [组件端点](../../RelaxKonOS.Server/Endpoints/ComponentEndpoints.cs#L17)、[运行时策略](../../RelaxKonOS.Server/Startup/AuthenticationServiceRegistration.cs#L218) | RuntimeRead 接受 controller 和 observer，RuntimeManage 仅 controller。当前状态端点调用适配器 StateAsync，计划使用管理策略 | 读权限仅说明可以看。管理角色还要通过宿主、来源、目标及事务限制。控制器身份不证明软件归属 |
| [ServerModeEndpointFilter](../../RelaxKonOS.Server/HostMode/ServerModeEndpointFilter.cs) | 当前宿主不支持所需特性时返回 403，类型为 privileged-feature-unavailable | 保留现有拒绝响应。只有请求已获准、领域适配器明确声明不能提供能力时才使用结果内 Unsupported |

**重要限制。** 客户端清除某项许可会阻止新的应用调用并移除本地结果，但不能据此宣称已经签发的独立文件令牌在服务端即时失效。其有效期和安全版本仍由现有认证链决定。P1-02 不新增吊销协议，不将客户端代次当成可验证的服务端会话版本。测试分别记录两层结果。

## 3. 调用顺序与信任边界

```mermaid
sequenceDiagram
    participant A as 应用及桌面宿主
    participant E as 已有领域端点
    participant S as 服务端作用域工厂
    participant P as 只读提供者
    participant M as 聚合和动作判断
    A->>A: 核对声明和当前许可，捕获请求代次
    A->>E: 领域查询与既有凭据
    E->>E: 认证、端点策略、宿主特性及参数校验
    E->>S: 当前主体、服务端绑定的领域规则
    S->>S: 验证适用身份，裁剪可观察范围
    alt 整体拒绝或身份不可确认
        S-->>E: 既有领域失败，禁止探测
        E-->>A: 对应错误，无资源集合
    else 作用域有效
        S->>P: 限定查询及授权来源
        P->>M: 逐来源事实与已分类问题
        M->>M: 检查证据、动作前提与可披露字段
        M-->>E: 当前范围的结果
        E-->>A: 领域响应
        A->>A: 重验会话、许可、代次后显示
    end
```

授权先于枚举。已知不属于调用者范围的对象不进入计划、总数、警告或来源列表。若用户请求的整体范围无法授权，返回既有拒绝结果。若允许查询但无法建立完整授权范围，拒绝该请求或按已有领域故障返回，不得假定范围为空。已经授权的来源在读取期间遇到局部访问限制时，只有在来源可披露且主体仍有效时才保留其脱敏问题。整体验证失效则丢弃全部结果。

## 4. 共享协议定义

### 4.1 类型与约束

拟新增 [Shared/RelaxKonOS.Protocol/Common](../../Shared/RelaxKonOS.Protocol/Common/) 下的 ObservationContracts.cs。以下为逻辑类型，字段按[现有 JSON 约定](../../Shared/RelaxKonOS.Protocol/Common/RelaxKonOSJsonOptions.cs)使用 camelCase，枚举为字符串。无需改变全局序列化设置。

| 类型 | 必填字段 | 约束 |
| --- | --- | --- |
| ObservationOutcome | Complete、Partial、Unavailable、Unsupported 四选一 | 不定义默认成功。缺省、数字或未知枚举值均不得解释为 Complete |
| ObservationSourceStatus | Succeeded、Failed、Unsupported 三选一 | Succeeded 允许零条或带非致命缺口。Failed 表示没有可信结果。Unsupported 需要明确的平台或提供者证据 |
| ObservationIssue | SourceId: string，Code: string，Retryable: bool | 只允许固定来源标识与已知问题码。Retryable 表示允许用户再次读取，不自动重试写入、授权或安装 |
| ObservationSource | SourceId: string，Status，Issues: 只读列表 | 一个计划来源恰有一项。Issue 的 SourceId 必须一致。失败和不支持至少带一个问题，成功来源带问题会降低总体完整度 |
| ObservationSummary | Outcome，ObservedAtUtc: DateTimeOffset，Sources: 只读列表 | 时间由服务端 TimeProvider 在收集完成时给出，采用 UTC。来源非空、唯一、按计划顺序，禁止返回被过滤的来源占位符 |
| ActionDecision | Action: string，Availability，ReasonCode: string? | Action 来自领域固定动作集合。Allowed 时原因显式为 null，RequiresConfirmation、Denied、Unknown 必须给稳定原因。重复或未声明动作拒绝使用 |
| ObservedResource<T> | ProviderId、ResourceKey、Origin、Revision: string?、Value: T、Actions | 仅供需要通用集合的领域。Key 在当前主机及提供者内定位，Origin 是事实来源，不代表所有权。Revision 是可空的不透明比较值，不取代领域原有强类型版本 |
| Observation<TItem> | Summary，Items: 只读列表 | 只包含当前授权范围内的成功项。列表不可为 null，不允许 null 元素。Unavailable、Unsupported 的 Items 必须为空 |

与 P1 总设计的对应关系：Outcome、ObservedAtUtc、Sources 放入唯一的 Summary；领域单体响应直接嵌入该摘要，不同时保留顶层重复字段。状态、动作和资源键使用领域原有标识。P1-03 的 ComponentStateView 仍仅以 State 表达组件事实，现有 long Revision 原样保留，不额外套一层 Items。

所有字段包含可空字段都要求在线上显式出现。对新契约使用局部必填约束和枚举校验，拒绝结构矛盾、未知动作值和空来源。新问题码无法本地化时只显示通用原因并禁用相关动作，不能回显原始文本。不得为旧格式补默认“读取成功”。P1-02 先用测试样本验证，不提前更改线上响应。

### 4.2 示例：零项且信息不完整

```json
{
  "summary": {
    "outcome": "partial",
    "observedAtUtc": "2026-12-13T00:00:00Z",
    "sources": [
      { "sourceId": "service", "status": "succeeded", "issues": [] },
      {
        "sourceId": "configuration",
        "status": "failed",
        "issues": [
          { "sourceId": "configuration", "code": "observation.timeout", "retryable": true }
        ]
      }
    ]
  },
  "items": []
}
```

该样本固定为 O02。客户端先判断请求是否成功，再判断摘要，最后看条目数量。显示“服务列表为空，配置尚未核实”，可重新读取。不能显示“未安装”、启用覆盖安装或用空集合清除已有配置。

### 4.3 失败语义

| 边界 | 表达方式 | 处理 |
| --- | --- | --- |
| 请求无有效凭据或策略拒绝 | 保持 401、403 和现有认证挑战，适用时沿用 [ProblemDetails](../../Shared/RelaxKonOS.Protocol/Common/ProblemDetails.cs) | 不包装成成功结果，不返回隐藏目标或来源数。撤销当前显示，不自动改用其他身份 |
| 非法查询、授权范围内目标确实不存在、写修订冲突 | 沿用领域 400、404、409 | 与集合成功零项区分。冲突需重读，不重放旧写入 |
| 来源超时、依赖离线 | 优先复用领域码，否则 observation.timeout、observation.dependencyUnavailable | 可重试。来源级限时可归类，调用者取消不可归类 |
| 来源局部拒绝、损坏、缺密钥、身份歧义 | observation.sourceDenied、invalidData、keyUnavailable、identityConflict，后三项同样使用 observation. 前缀 | 不自动重试，不暴露原始路径、账号、证书内容、令牌或后台异常。歧义项不可变更 |
| 领域明确不支持 | 领域码或 observation.unsupported | 说明限制。缺适配器注册、未知提供者、服务失败均不能直接作为平台不支持的证据 |
| 整体传输失败、认证服务故障、意外异常或契约不合法 | 沿用领域错误和现有异常处理；客户端标记读取失败 | 不将已有 5xx 强制转成 200。模拟聚合器可生成 Unavailable，最终 HTTP 映射由具体端点决定 |

## 5. Server 内部接口与聚合算法

### 5.1 拟新增接口

放在 `RelaxKonOS.Server/Observations/`，与现有负责日志和审计的 Observability 分开。作用域与执行身份不进入共享协议或桌面 SDK。以下签名用来约束输入输出，不要求领域模块直接引用 Server 实现程序集。

| 类型或逻辑签名 | 职责与依赖 |
| --- | --- |
| ObservationPolicy | 服务端注册的 ProviderId、可用来源、动作集合、所需授权策略、宿主特性、执行身份类型、是否要求活跃会话。不可由客户端传入或覆盖 |
| IObservationScopeFactory.CreateAsync(principal, policy, ct) → ScopeResult | scoped 服务。复用现有认证结果、IAuthorizationService、IServerModeResolver 和按需注入的 IUserExecutionContextResolver。返回成功上下文或可映射的领域拒绝，拒绝结果不携带半成品作用域 |
| ObservationScope | 本次请求专用的主机身份、主体 ID、适用的工作空间和设备、认证种类、服务端已核实范围、可选应用 ID、可选有效用户及权限有效边界。只在受信进程内流动，不含原始令牌或客户端代次 |
| IResourceObserver<TQuery,TItem>.ObserveAsync(scope, query, ct) → Task<Observation<TItem>> | 验证查询与授权范围交集，建立来源计划，调用领域只读入口。跨 ModuleHost 保持既有调用契约，只传领域允许的最小参数，不转发完整 ClaimsPrincipal |
| SourceRead<T>.ReadAsync(boundQuery, ct) → SourceResult<T> | 每个提供者只接收已绑定目标。成功返回事实，已知失败返回固定问题。严禁调用 PlanAsync、ExecuteAsync、修复、注册、目录创建、下载、写密钥或持久化索引 |
| ObservationAggregator.Combine(plan, results, observedAtUtc) | 纯函数。校验来源、去重、判定完整性，结果不依赖完成顺序。不得注入数据库、网络、文件系统或直接读系统时钟 |
| IActionDecisionEvaluator.Evaluate(action, facts, authority, prerequisites) → ActionDecision | 使用领域授权检查结果及该动作所需证据。无权改变授权或启动操作。返回值只供界面解释 |

执行身份明确分为 HostRead 与 EffectiveUser。前者仅调用允许的宿主只读入口，不能借此读取用户文件。后者必须取得有效 UserExecutionContext。需要额外提升的读取没有有效提升时返回拒绝，不在观察中发起授权。现有安全审计照常记录，不把审计写入当作修改业务状态。

### 5.2 完整度真值表

先验证计划非空，来源唯一且全部在白名单内。未授权的范围在构建计划前排除。合法的零资源通过一个成功的权威枚举来源表示，不能对空计划直接使用“全部成功”。缺失、重复、计划外结果均是内部契约错误，终止本次发布，不能用默认成功补齐。

| 收集条件 | Outcome | 对资源和界面的影响 |
| --- | --- | --- |
| 全部 Succeeded，无任何缺口 | Complete | 可展示已核实的事实。零项仅表示当前范围为空，不证明整个主机没有安装 |
| 至少一项 Succeeded，另有失败、不支持或成功中的缺口 | Partial | 保留可见成功事实，即使为零项。显示不完整，不开放依赖全量的动作 |
| 无 Succeeded，至少一项 Failed | Unavailable | 即使其他来源明确不支持，也优先说明读取失败。无当前条目 |
| 全部明确 Unsupported | Unsupported | 说明能力限制，不初始化 |
| 主体失效、调用方取消、连接代次过期 | 不产生新结果 | 取消其他工作，丢弃迟到值，禁止把取消当成来源超时 |

同一提供者用稳定原生键去重。相同事实只保留一次，重复键且事实冲突时标记来源缺口，隔离歧义对象，保留不冲突项。跨来源同名不能推断同一对象，除非领域提供可靠关联依据。列表截断、未读取完分页或仅有部分可披露证据时不能用当前页零条证明整体为空。优先沿用领域原有分页边界。

## 6. 动作判断与客户端失效

### 6.1 动作判断顺序

每个动作声明依赖的权限、来源、目标修订、所有权要求及是否需确认。先判断资源是否可披露，不可见的资源和动作不得下发。其余按下表从上到下选择首个满足的结果。领域策略可进一步限制，不可放宽既有授权。

| 判断条件 | Availability | 原因示例或处理 |
| --- | --- | --- |
| 权限明确拒绝、宿主禁止、动作不支持、已确认处于互斥恢复状态 | Denied | 复用领域拒绝码。无权时不附带更深层的版本、安装或恢复信息 |
| 不知道能否执行、来源缺失、修订不可信、所有权无法证明 | Unknown | observation.insufficientEvidence。禁用动作，说明需要重新读取的前提 |
| 已有明确授权与完整证据，领域还要求用户确认 | RequiresConfirmation | 允许打开原有确认流程，不自动提交，不代替批准或提升 |
| 所有依赖已核实，领域允许直接进入操作流程 | Allowed | ReasonCode 为 null。提交端仍须重新验证 |

- Partial 不允许全量替换、自动清理或通过缺失推导创建。单项动作只有在所需来源全部可靠、该目标唯一且写入端能独立复核时才可开放。Unavailable 和 Unsupported 都不开放依赖该状态的变更。
- 安装所有权与资源可见性独立。未知归属限制依赖所有权的维护能力，不阻止其他已授权的原生读取。外部系统包按[系统包授权设计](RelaxKonOS.PackageOwnership.Design.md)判断。
- 客户端取本地应用许可与服务端决定的交集，只能收紧。服务端未返回动作、客户端不认识动作或决定不合法时禁用。不能借另一应用已获许可、已有高角色或旧快照恢复动作。
- 界面状态不是凭证。即使调用者跳过 UI，提交端仍按原写策略、主机身份、目标和当前修订校验。P1-02 不引入能兑换为执行许可的观察令牌。

### 6.2 桌面请求生命周期

拟在 Client 的 Services 下增加请求协调器。每个视图或查询槽独立持有一份当前请求，默认不共享结果缓存。仅限内存，关闭视图注销事件并取消请求。

| 方法 | 约束 |
| --- | --- |
| Begin(queryKey) → ReadTicket | 先查当前有效许可，捕获 ServiceId、已知服务器身份、用户、工作空间、设备、会话代次、应用、许可修订及查询目标。每次刷新增加局部请求序号，取消同槽旧请求 |
| Invalidate(reason) | 先使旧票据失效，再取消进行中的请求。身份变化、权限丢失、断连、提升失效、应用卸载或上下文销毁同时清理旧数据和动作 |
| TryPublish(ticket, result) → bool | 在界面提交的同一串行上下文内比较当前绑定、代次、请求序号和实时许可。任一不符丢弃，旧请求的错误或 finally 也不得覆盖新请求的加载状态 |
| Dispose() | 解除事件订阅、释放定时器和取消源。不得继续保留用户事实、原始凭据或可执行回调 |

[桌面权限接口](../../Client/RelaxKonOS.Client/Services/AppPermissions/IAppPermissionManager.cs)当前能查决定与修改授权，没有统一的授权变化事件。拟增加只读变更订阅与权限修订快照，由现有管理器实现。SetStatus、SetGranted、AllowSession、Clear、Replace 的实际生效变化在锁内推进修订，锁外通知。避免委托转调造成重复通知。只传应用、能力和修订，不传密钥、路径和完整授权记录。使用有效决定，不能仅检查 GetUserDecision。

临时许可到期不是一次显式写入。根据最近的有效期安排失效并重新评估，在请求开始、回到前台、发布结果和进入动作时再次检查。时钟由测试注入。若提升窗口结束后仍有基础读权，清除高权限结果后重新以基础范围读取。用户授权提示只由明确的交互触发，后台刷新遇到待询问状态时停止读取。

同范围短暂网络故障可保留最后成功结果，必须标明观察时间和过期状态，禁用依赖它的变更。新的 Partial 不得拼入旧事实冒充完整。401、403、撤权、角色或目标变化清空旧结果。过期值不能写回 DB、生成计划或导出为当前清单。

## 7. 后续代码范围和改造顺序

以下路径是后续实施落点，本次不创建任何代码文件。新增文件名为建议名。使用现有项目内的测试运行方式并将新增检查注册到相应测试入口，不能只增加未被调用的检查类。

| 工作项 | 主要落点 | 完成后可验证的结果 |
| --- | --- | --- |
| 02-1 固定现状 | [认证注册](../../RelaxKonOS.Server/Startup/AuthenticationServiceRegistration.cs)、[现有安全检查](../../Tests/Server/RelaxKonOS.Server.Tests/ServerCoreChecks.Security.cs)、[文件检查](../../Tests/Server/RelaxKonOS.Server.Tests/FileDownloadChecks.cs) | 先补角色、凭据类型、文件范围、宿主 403 的现状测试。记录真实返回与 O01–O05 输入。此步不改策略 |
| 02-2 共享契约 | Shared/RelaxKonOS.Protocol/Common/ObservationContracts.cs，拟新增 Server 测试 ObservationContractChecks.cs | 固定 O02 JSON、必填字段、UTC、枚举、空数组和动作校验。保持 [ProblemDetails](../../Shared/RelaxKonOS.Protocol/Common/ProblemDetails.cs) 与全局 JSON 约定不变 |
| 02-3 服务端作用域 | 拟新增 Server/Observations 下的 ObservationScope、ObservationScopeFactory 和启动注册。复用[会话校验](../../RelaxKonOS.Server/Identity/SessionValidityService.cs)、[系统用户解析接口](../../RelaxKonOS.Server/UserExecution/IUserExecutionContextResolver.cs)、[宿主特性](../../RelaxKonOS.Server/HostMode/) | 作用域工厂与观察器按请求解析，不在单例保存主体。纯聚合器无请求状态。模拟端点按真实认证策略验证，生产环境不注册测试路由 |
| 02-4 聚合与决定 | 同目录的 IResourceObserver、SourceResult、ObservationAggregator、ActionDecisionEvaluator；拟新增 ObservationAggregationChecks.cs 和 ObservationAuthorizationChecks.cs | 确定性测试通过，来源超时与取消分开。模拟适配器记录读取和变更次数，明确拒绝时读调用为零 |
| 02-5 桌面隔离 | [认证会话](../../Client/RelaxKonOS.Client/Services/Auth/IAuthSession.cs)、[应用授权服务](../../Client/RelaxKonOS.Client/Services/AppPermissions/)、[桌面注册](../../Client/RelaxKonOS.Client/Services/Bootstrapper.cs)，拟新增 ObservationRequestCoordinator。协调器不回写认证对象 | 对接会话和许可变更，补临时授权到期、快速刷新、旧响应和关闭窗口用例。若新增接口成员，同步实现、测试替身及依赖注入 |
| 02-6 集成与交接 | [组件生命周期](../../RelaxKonOS.Server/Components/ComponentLifecycle.cs)、[组件客户端](../../Client/RelaxKonOS.Client/Apps/ComponentCenter/ComponentPackageFreeze.cs)只做消费验证。[组件测试](../../Tests/Server/RelaxKonOS.Server.Tests/ComponentLifecycleChecks.cs)与[客户端检查](../../Tests/Client/RelaxKonOS.Installation.Tests/ComponentLifecycleClientChecks.cs)作为对照 | 用模拟组件事实验证摘要投影。保持现有生产 ComponentStateView 及路由，P1-03 再一次性切换真实消费者 |

02-1 → 02-2 → 02-3 → 02-4 为服务端顺序。02-5 可在 02-2 后准备，02-6 等待前述用例通过。若实现中必须修改已发布给仓库调用方的契约，当次统一更新全部生产者、消费者、测试、示例和文档，不添加旧字段别名、回退路由或双格式解析。Android 专项实现说明仅进入[客户端文档](../../Client/RelaxKonOS.Client.Android/docs/)。

## 8. 测试矩阵和验收标准

### 8.1 夹具

复用 P1-01 的 H1、H2、A、B、g1、g2。增加工作空间 W1/W2、独立应用 X/Y、相同显示名称但不同原生标识的两个对象。角色、应用许可与宿主模式分别变化，不把 A 永久绑定为管理员。所有令牌和密钥使用测试环境生成的合成值，报告只保留凭据种类、作用域名称及判定结果。

模拟提供者支持成功零条、成功有值、部分结果、来源拒绝、来源超时、整体取消、顺序反转和延迟完成。用可控时钟和完成信号驱动，不靠固定睡眠制造竞争。记录读调用数、授权检查结果、发布次数、取消标记，以及初始化、计划、执行、修复、下载、授权和目录写入次数。

### 8.2 用例

| 用例与关联 | 操作 | 通过条件 |
| --- | --- | --- |
| 02-T01 · O01 | 两个已授权来源都成功且无对象 | Complete，Items 为空，来源齐全。只显示范围内为空，自动变更次数为零 |
| 02-T02 · O02 | 一个成功零条，另一个超时；交换完成顺序 | 两次均与第 4 节样本语义一致，Partial，禁止覆盖安装和全量清理 |
| 02-T03 · O03 | 成功来源含可见对象，另一个可披露来源局部拒绝。另测来源本身不可披露 | 第一组保留成功值及脱敏原因。第二组不枚举被排除来源，不出现其名字、数量、路径或问题占位 |
| 02-T04 · O04 | 全部超时、Helper 离线、失败混合不支持、全部明确不支持、宿主特性拒绝 | 前三组聚合为 Unavailable，第四组 Unsupported。最后一组沿用宿主 403，不调用提供者 |
| 02-T05 · O05 | 缺认证、普通观察者直接调用管理策略、控制器但领域拒绝、撤权后刷新 | 按层返回 401、403 或领域拒绝。整体未授权时读取零次，变更零次。客户端旧数据已清空 |
| 02-T06 · 文件范围 | 普通用户、仅 list、仅 read、仅 write 的文件令牌分别请求不同文件策略和组件读取 | 逐策略验证，文件令牌不要求普通 sid、不获得额外范围或组件权限。普通用户仍受系统文件权限约束 |
| 02-T07 · 身份 | 使用失效安全版本、已撤销所有者设备、已过期持久登录会话和无法解析的有效系统用户 | 对照 [SessionValidChecks](../../Tests/Server/RelaxKonOS.Server.Tests/SessionValidChecks.cs) 与[执行身份检查](../../Tests/Server/RelaxKonOS.Server.Tests/ServerCoreChecks.UserExecution.cs)。实时会话要求不能被绕过，失败时不回退进程身份 |
| 02-T08 · 应用许可 | 未声明、身份不符、显式拒绝与临时允许并存、决策待询问、到期前后、授权清空 | 按现有求值优先级执行。拒绝时客户端不发请求，不弹授权框。已在途结果失效，过期界面不展示敏感信息 |
| 02-T09 · 竞争 | H1/A/W1/X 请求阻塞后换 H2、B、W2、Y 或重连同一服务；旧响应最后完成。另测同槽连续刷新及关闭 | 各变化独立测试。旧响应发布零次，最新成功只发布一次，旧错误不清除新视图或改变其加载标记 |
| 02-T10 · 取消与失效 | 区分调用方取消、来源级超时、短暂离线、401 和 403 | 取消不产生结果。超时按来源计。短暂故障仅同范围可显示过期值；401、403 清空，不触发写入 |
| 02-T11 · 契约反例 | 空计划、缺失或重复来源、未知枚举、缺少原因、伪造完整度、失败来源携带可见对象 | 校验失败，不产生可操作结果，不补默认成功。使用公共 JSON 选项往返验证合法样本 |
| 02-T12 · 冲突与动作 | 同名不同键、相同键不同事实、缺修订、安装归属未知和恢复中分别输入 | 不误合并或认领。矛盾项被隔离，按规则输出 Unknown 或 Denied。允许查看不自动允许维护 |
| 02-T13 · 只读 | 对成功、失败和取消各重复两次，比较状态和调用计数 | 计划、执行、秘密生成、下载、创建目录、授权变更及业务写入均为零。访问审计与正常后台活动分开举证 |
| 02-T14 · 交接 | 投影 [ArchiveComponentAdapter](../../RelaxKonOS.Server/Components/ArchiveComponentAdapter.cs) 的 StateUnavailable 与 [PostgreSqlComponentAdapter](../../RelaxKonOS.Server/Components/PostgreSqlComponentAdapter.cs) 的明确平台不支持 | 即使两者 State 都为 null，也分别得到 Unavailable 和 Unsupported。O06 的真实按钮与提交集成留到 P1-03 |

### 8.3 退出条件

- 契约、服务端、桌面三组新增检查都已接入可运行的测试入口，受影响项目构建通过，原认证、文件、执行身份及组件测试无回归。测试报告注明实际执行的筛选项，不能用编译成功替代断言。
- 保存用例编号、提交、平台、凭据种类、授权范围代号、预期与实际结果、读取和变更计数、脱敏响应及证据位置。测试输出不得保存 JWT、系统用户主目录、完整命令行或私有对象名。
- O01–O05 均有自动化证据。跨用户显示、拒绝后仍探测、错误空状态、隐式提升、意外写入、将未知动作当允许均阻止阶段通过。未执行和环境阻塞项单列，不视为通过。
- 交付 P1-03 的摘要和动作样例、P1-04 的文件权限矩阵、P1-05 的失效用例、P1-06 的只读断言。P1-02 完成不表示真实卸载、业务恢复或令牌吊销机制已验证。
