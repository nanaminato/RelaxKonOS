# P2-02 · Nginx 原生配置发现与管理解耦

本文细化 [P2 §4](RelaxKonOS.StatelessApplications.P2.md) 的 B06。当前为设计稿，接口、限制和测试均待实施。[P0](RelaxKonOS.StatelessApplications.P0.md) 描述现状，[P1-07](RelaxKonOS.StatelessApplications.P1-07.md) 放行且 [P2-01](RelaxKonOS.StatelessApplications.P2-01.md) B01 验收通过后才启动生产切换。02a 先验证只读发现，02b 再开放受限编辑与发布。

## 1. 改造边界与代码依据

重装后，使用新身份重新授权即可看到原生入口可达的 HTTP 站点。配置文件决定磁盘声明，服务和请求证据决定运行状态，安装收据决定维护范围。三个判断独立。用户可以仅查看外部站点，明确获得权限后修改可安全定位的字段，全程无需登记实例、接入集成或创建 relaxkonos.d。

以下文件名以 [Server/WebServer](../../RelaxKonOS.Server/WebServer/) 下的 NginxWebServerManager 分部类为主。

| 当前入口 | 代码依赖和风险 | 目标职责 |
| --- | --- | --- |
| [主类](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.cs) DiscoverAsync、[Discovery](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Discovery.cs) | 受管布局加固定候选，InstanceId 只散列程序绝对路径，FindOwnedIncludeDirectory 逐行找 http 下 conf.d | 分离安装线索、运行实例和配置入口。既有锚点匹配仅用于明确集成检查 |
| [Configuration](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Configuration.cs)、[Sites](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Sites.cs) | 列表要求 Integrated 或 Managed，ReadSitesAsync 从 GetSitesDirectory 下读 sites.json，缺失可返回空。保存使用 IntegrationGate、操作屏障、ExpectedUpdatedAt 和按 ID 命名的 conf，删除涉及备份与重载 | 以入口图枚举，修订控制局部写，保留待恢复操作屏障。普通保存不调用 EnsureSiteIncludeAnchorAsync 或 WriteSitesAsync |
| [主类清理循环](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.cs#L66) | 遍历 DiscoverAsync 和 ReadSitesAsync 后逐项 DeleteSiteAsync，再处理锚点 | 先切断清理对业务枚举的依赖，禁止把新增发现范围送入旧删除循环 |
| [元数据](../../RelaxKonOS.Server/WebServer/WebServerMetadataRepository.cs)、[发布记录](../../RelaxKonOS.Server/WebsitePublishing/WebsitePublicationStore.cs) | webserver_current_nginx、webserver_config_snapshots、webserver-operations.json、website-publications.json 各有用途 | 选择可丢，快照、操作、部署关系按用途保留。记录不可用不掩盖原生站点，无法保障恢复时禁写 |

旧 conf 仍按真实 include 读取，孤立 conf、旧 JSON、生成注释和历史选择均不能证明生效、授权或归属。新路径不导入、修补、双写或自动删除旧 JSON。保留原生配置、证书与站点内容，不调整安装、版本、更新或卸载策略。维护行为继续遵守[受管运行时设计](RelaxKonOS.ManagedRuntimes.Design.md)，实际涉及生命周期变更时同步跟踪项和应用文档。

## 2. 02a 配置探测

### 2.1 先确定实例，再读入口

1. 按 [P1-02](RelaxKonOS.StatelessApplications.P1-02.md) 确定主机、连接代次、主体、有效系统身份、特性与可读范围。INginxInstanceDiscovery.ObserveAsync(scope, ct) 只查询授权来源。整体拒绝时不调用提供者。读取不运行候选程序，不自动执行 nginx -T、-t 或 -V，不写日志目录、配置、选择项或集成标记。
2. Linux 系统模式结合允许读取的 systemd 单元、覆盖项、启动参数、主进程及其实际程序。Windows 系统模式结合服务定义、可证实的包装器子进程、启动目录与参数。两端补充受管布局和 FindNginxExecutables 线索。用户模式只看本身份允许的服务、进程及显式授权入口，禁止自行转到系统 Helper。无权、服务停止、未安装、检查超时分开记录。
3. 按平台参数规则解析 -p、-c、-g 和启动目录，分别记录运行前缀、主配置路径及配置前缀。缺省值只取自可核实的安装信息或受信启动定义。封装脚本、未展开环境变量、全局参数影响未知时列候选和缺口，不执行脚本、不猜目录。手选入口只接受授权文件选择引用，允许看磁盘，未绑定真实实例时禁发布。
4. 用主机、服务或启动来源、程序物理身份、有效前缀、入口身份和影响配置的参数区分实例。核实同源后合并服务和进程，保留来源列表。同 exe 不同 -c 必须分行。停止时可读已确认服务入口，运行参数与服务定义分歧时分别显示运行线索和下次启动入口。PID 复用、服务重建或程序替换使旧引用失效。
5. 观察分三列。磁盘显示可达声明和修订，校验显示对应修订的最近结果，运行显示进程及最近一次业务探测时间与范围。仅有进程、校验通过、看到文件或收到重载回执均不足以认定当前修订已生效。外部修改后旧证据仅进历史。

### 2.2 图、解析与缺口

INginxConfigurationReader.ReadGraphAsync(scope, instanceRef, ct) 在受信执行端建立只读快照。每个文件记录打开后的物理身份、路径解析链、字节摘要、编码和原文。词法层保留注释、空白、换行、引号、转义、变量和字节范围，语法层记录指令、参数、分号、块和父子关系。未知指令原样保留，无法判定结构时报告不完整，禁止正则重绘整个文件。

- 从主配置按出现顺序展开 include。相对 include 以已确认的主配置目录为基准，不能随嵌套文件切换。其他路径按对应指令语义解析。按目标平台验证通配匹配顺序，记录模式、目录身份和有序命中列表，包括零命中。显式缺文件与合法空匹配分别处理。
- 每条边保留调用位置及上下文。按当前递归栈的文件身份检测环，重复引用复用字节但保留每次展开。逐跳核验授权根、链接、重解析点和最终句柄，越界不读。读完再次检查身份、摘要和匹配集，变化则丢弃不一致视图并提示刷新。
- 建议初值为每实例深度 32、文件 512、展开边 2048、累计原文 16 MiB、耗时 5 秒。枚举匹配和重复展开也计预算。超限、不可读、循环、解析失败均给脱敏问题码及可用子集。取消直接结束。能读部分时 Partial，无可信来源时 Unavailable，平台不支持时 Unsupported。只有 Complete 且范围明确才能确认空。
- 只将 http 上下文中的 server 块投影为站点。保留 listen 与 server_name 各自的有序集合、缺省项、IPv6、TLS、location 和字段来源，避免虚构监听与域名配对。stream、mail、upstream 中的 server 不计入。共享片段、继承值、变量、正则、复杂 location 和未知语义按字段降级，不能确定影响范围时整块只读。不得向客户端返回原文、私钥、凭据或未授权路径。

示例样本中 nginx.conf 的 http 引用 conf.d/*.conf，命中 a.conf 和 b.conf。a 内两个同名 server 共享 snippets/tls.conf，b 是一个无域名 server。应显示三个块，TLS 片段不可在单站编辑器修改。预览后即使只增加 c.conf，原评审也失效。删除 sites.json 不改变任何一行。

### 2.3 引用与修订

- InstanceRef、SiteRef、FieldRef、CreateTargetRef 均为服务端签发的作用域引用。SiteRef 绑定实例、文件身份、include 调用链、语法位置及修订，FieldRef 再限定指令与参数范围。重连、账号变化、提升失效、目标变化后重新观察。持久选择只存可重验的实例线索，禁止持久化短期引用作为授权。
- 首版保守使用完整实例图修订。对版本号、实例证据、入口、按展开次序的边与匹配集合、文件身份、链接目标及原始字节摘要做确定性长度编码和摘要。创建再覆盖父目录身份及目标不存在条件。禁止用 mtime、站点名、行号或 DTO 相等替代。跨实例共用源文件时建立反向索引，无法证明独占则禁改。
- 配置读取权限、允许变更字段、实例控制权、站点目录 ACL、证书部署权、软件维护权分别判定。Partial 可看已确认节点，首版关闭依赖全图的创建、修改、删除、引导及自动发布。即使图完整，缺可信校验器、恢复能力或目标证明也禁用对应动作。

## 3. 接口与协议切换

统一修改 [WebServerApiRoutes](../../Shared/RelaxKonOS.Protocol/WebServers/WebServerApiRoutes.cs)、[实例契约](../../Shared/RelaxKonOS.Protocol/WebServers/WebServerContracts.cs)、[站点契约](../../Shared/RelaxKonOS.Protocol/WebServers/WebServerSiteContracts.cs)、[WebServerEndpoints](../../RelaxKonOS.Server/Endpoints/WebServerEndpoints.cs) 和 [IWebServerManager](../../RelaxKonOS.Server/WebServer/IWebServerManager.cs)。下表为拟议接口，路径相对 WebServerApiRoutes.WebServers。复用 P1 的 Observation<T>、ObservedResource<T>、Summary、Revision、Actions，不再返回裸列表。

| HTTP 与方法 | 输入 | 返回和约束 |
| --- | --- | --- |
| GET 集合、POST /discover，ListAsync、DiscoverAsync | 当前范围，主动发现可附授权入口引用 | Observation<WebServerDto>，统一只读管线。Items 带实例引用、来源、入口摘要、管理模式和独立动作 |
| GET /{id}、/{id}/status、/{id}/sites，ListSitesAsync | id 为 InstanceRef | 分别返回实例详情、运行证据、WebServerSiteObservation。站点附 SiteRef、来源摘要、监听和域名集合、字段值与可编辑范围、修订及验证证据。集合附可选创建目标和父修订 |
| POST /{id}/sites/directory-reference，ChooseDirectoryAsync | 服务器文件选择器选定的目录 | 仅在文件与独立发布范围均授权时返回加密 RootRef 和到期时间。站点请求不接收原始路径，不写 ACL |
| POST /{id}/sites/preview，PreviewSiteChangeAsync | SiteChangeIntent | 返回 ReviewId、到期时间、脱敏差异、影响文件与站点、校验及重载计划、阻断原因。无生产暂存、ACL 修改或重载 |
| POST /{id}/sites，ApplySiteChangeAsync | Create 或 Update 意图、ReviewId、OperationId | 新建或局部修改，取代 UpsertSiteAsync。返回 SiteChangeResult |
| DELETE /{id}/sites/{siteId}，DeleteSiteAsync | 路径为 SiteRef，请求体含 Delete 意图与同样的评审、操作标识 | 路径与意图严格一致。返回 SiteChangeResult，替代仅 204 的删除结果 |
| GET /operations/{operationId} | 原主机、授权主体和操作号 | 扩展现有操作查询，返回阶段、是否切换、校验与探测摘要、恢复状态及重新观察提示。无记录不能推断未执行 |

SiteChangeIntent 包含 Kind、ExpectedRevision 和互斥目标。Create 传 CreateTargetRef 与受限模板值，Update 传 SiteRef 和非空字段补丁数组，每项为 FieldRef、操作和类型化值，Delete 仅传 SiteRef。拒绝重复字段、任意路径、原始指令及客户端提供的字节偏移。移除 ExpectedUpdatedAt，[并发检查](../../RelaxKonOS.Server/WebServer/WebServerSiteConcurrency.cs) 比较原生修订，时间仅展示。

ReviewId 绑定主体、实例、代次、目标、修订、规范化意图、精确差异摘要及验证计划，建议 5 分钟过期。预览要求可读相应内容和管理权限，提交保留 WebServer 特性与实例级 NginxConfigurationWrite 提升，在执行端复查。提升目标使用解析后的唯一实例身份。缺修订 428，格式错误 400，未认证或无权 401/403，授权范围内单项不存在 404，修订、目标、评审变化或同号不同请求 409，切换前校验失败 422（ValidationFailed）。禁止退回旧 ID、旧路由别名或双格式解析。

SiteChangeResult 以 OperationId 关联，区分已验证成功、仅磁盘已校验且未加载、拒绝、冲突、已恢复、结果未确认、待恢复。进行中返回 202 和查询位置。相同主体同号同内容只查原结果。响应丢失或取消后先核对操作与当前修订，不自动重放。GET/PUT current-nginx 按当前引用重新解析选择，旧选择不能唯一匹配时请用户重选。同步调整状态、测试、重载、集成及生命周期入口的目标解析，不给外部实例追加维护权限。

## 4. 02b 最小变更、校验与恢复

### 4.1 编辑能力

| 意图 | 首轮允许 | 必须拒绝或另走流程 |
| --- | --- | --- |
| 修改 | 独立块中唯一可定位的字面量监听端口、域名参数、静态 root、简单 location 的固定 proxy_pass。按参数范围逆序替换，重新解析核对语义差异 | 复杂监听选项、变量、继承或共享值、重叠补丁、无法保真编码。沿用 [SiteValidation](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.SiteValidation.cs) 的值校验并增加上下文转义、冲突和目标范围检查 |
| 新建 | 已授权且唯一可达的 http 插入点，或既有独占通配目录下由服务器分配的未占用文件。候选图中必须恰好出现一次 | 无入口、名称冲突、共享目录影响未知时禁用。不创建专属目录或全局锚点，不隐式接管 |
| 删除 | 仅移除已确认独立 server 块的字节区间，保留外部注释、同文件其他块，最后一块删除后保留文件 | 不删证书、目录、共享片段、上游或部署记录。先提示关联，仍受发布任务依赖时阻断 |

预览须列出替换前后脱敏值、文件和行区间、对其他站点的影响、服务状态及验证目标。原文保留区逐字节比较，差异超出评审范围即拒绝。修改 root 不附赠目录授权，缺访问权时提示单独申请并重新预览。

### 4.2 提交事务

1. 先核实操作号和授权。沿用 IntegrationGate 与 HasPendingConfigurationBarrierAsync，建立统一实例互斥，关联物理文件按固定顺序锁定，集成、版本切换、发布、证书替换与重载共用协调入口。锁内重读完整图、服务状态和有效权限，重算差异。外部编辑器不受进程锁约束，切换前仍须复核。
2. 首版一次仅允许一个物理配置文件变化。保存受保护的原字节、属性、所有者、ACL、前后摘要、原服务状态和操作阶段。新建记录原先不存在。暂存和备份不得命中任何 include。恢复快照仅执行身份可读，建议终态后 7 天按策略清理，待恢复期间保留，普通日志仅存脱敏摘要。
3. 使用受信且匹配目标的程序、前缀、启动参数和身份，在隔离视图将候选映射到原位置，校验完整入口。核对绝对与相对 include、通配集合、模块、证书及访问语义，隔离测试产生的日志等副作用。禁止只对临时片段执行 -t。平台无法构造等价视图或程序来源不可信时只读。
4. 校验成功后复核目标、链接、父目录、修订、提升和评审。执行端仅接受限定操作，同卷条件替换或独占创建，保留安全属性。无法防止目标被替换时拒绝。切换后重读确认仅预期字节发生变化，再对真实入口校验。原停止实例仅报告磁盘已验证，绝不启动。运行状态不明或无法精确控制实例时阻止发布。
5. 运行中仅重载选中实例，按评审计划向受控本机监听发送指定 Host、端口、路径、SNI 的请求，核对内容标识、TLS 指纹或受控上游响应，同时检查无关站点。删除需确认旧路由消失，防止默认站点的 200 被误判。校验、重载回执和请求证据分别保存。
6. 切换前失败无生产写入。切换后失败先核对图、文件身份和本次写后摘要，仍匹配才恢复原文件或撤销本次独占创建，重新校验并按原运行状态重载、验证旧路由。出现第三方变更、重载结果不明或补偿失败时保护现场，保留屏障和恢复证据。重启根据操作阶段及原值、候选值、当前值核对，不能证明时转人工处理。审计落盘失败不得返回已验证成功。

### 4.3 其他写入者和清理边界

- [DirectExecution](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.DirectExecution.cs)、[WebRootReceipts](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.WebRootReceipts.cs)、[模块执行器](../../ServerModules/RelaxKonOS.ServerModule.WebServer/)及[执行契约](../../Shared/RelaxKonOS.ServerModule.WebServer.Contracts/)统一传递目标证明、修订与操作号。[特权接口](../../RelaxKonOS.Server/WebServer/IPrivilegedNginxOperations.cs)和 [Helper](../../RelaxKonOS.PrivilegedHelper/) 复核真实目标。核对 NginxReloadExecutor、NginxReloadReceipts、NginxFirstWebsite、WindowsNginxStaticSiteAccess，不提供任意命令或路径写入。
- [WebsiteBootstrap](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.WebsiteBootstrap.cs) 和[网站发布](../../RelaxKonOS.Server/WebsitePublishing/)将两次空列表判断改为完整、可授权、无冲突且修订一致。引导临时块须由本次操作收据和内容证明，完成时只替换该块。失败按本次差异恢复，取消回写 JSON。无可用插入点时明确转入独立集成流程。
- [CertificateRenewal](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.CertificateRenewal.cs) 和[续期协调](../../RelaxKonOS.Server/WebServer/NginxCertificateRenewalCoordinator.cs) 从独立部署绑定验证证书身份、目标、授权和所有使用方。重新解析节点后再校验、重载和验证每个受影响域名。缺绑定、仅路径相同或历史 ID 歧义时禁止自动部署。
- 清理只能消费独立维护计划和已验证归属证据。旧清理调用若无法证明范围则阻断并报告，不将观察列表、旧 JSON、锚点或生成标记单独作为删除凭据。按 [P1-06](RelaxKonOS.StatelessApplications.P1-06.md) 展示配置、证书与站点根对安装根和数据根的依赖。

## 5. 客户端改造

| 范围 | 实施内容 |
| --- | --- |
| [SDK](../../Framework/RelaxKonOS.App.SDK/ServerWebServersContracts.cs)、[能力代理](../../Client/RelaxKonOS.Client/Services/AppPermissions/ServerWebServersCapability.cs)、[远端客户端](../../Client/RelaxKonOS.Client/Apps/WebServers/RemoteWebServerClient.cs) | 全链传递观察结果、取消、预览、操作号、条件错误与恢复状态。读、管理和提升分开检查。原先的 null、空列表、布尔成功不能承载新语义 |
| [WebServerManagerViewModel](../../Applications/RelaxKonOS.App.WebServers/WebServerManagerViewModel.cs) | LoadSitesAsync 保留摘要和来源。拆分 CanManageSites 为逐项动作，取消 Integrated 或 Managed 对列表和字段的统一限制。生命周期按钮继续检查独立能力。切换实例、账号或连接时取消旧任务并丢弃迟到响应 |
| [视图](../../Applications/RelaxKonOS.App.WebServers/Views/) 与 [WebServerSiteDraft](../../Applications/RelaxKonOS.App.WebServers/WebServerSiteDraft.cs) | InstancesPage 区分候选、已定位和当前选择。SitesPage 展示来源、重复名称、磁盘与运行差异、缺口及只读原因。SiteDialog 保留原始字段引用，只提交脏字段。SaveErrorDialog 区分冲突、未知及待恢复，更新中英日资源 |
| [组件中心选择](../../Client/RelaxKonOS.Client/Apps/ComponentCenter/ComponentNginxSelection.cs) 和[应用清单](../../Applications/RelaxKonOS.App.WebServers/manifest.json) | 重验当前选择，禁止自动选中同名实例。核对 server.web-server 依赖、宿主注册、模块与应用包匹配。同步更新仓内调用、示例、测试和文档。Android 的 WebServerRepository、WebServerSites、WebServerManagement 及协议测试一起切换，专项说明归 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/) |

SaveSiteAsync 和 DeleteSiteAsync 均走编辑、预览、确认、按需提升、提交、查询、重新观察。草稿变化立即作废预览。409 保留草稿并展示最新差异，用户重新选择目标后再确认。未确认时禁用重复提交，替换按 UnverifiedSiteName 推测成功的逻辑。仅按操作号、新修订及重新解析的引用定位结果。列表刷新失败允许显示标明时间的旧视图，同一作用域内只读，跨作用域立即清空。

## 6. 实施顺序

| 工作包 | 依赖与交付 | 放行条件 |
| --- | --- | --- |
| 02a-1 | 固化当前样本、所有 ReadSitesAsync 和写入消费者，先隔离清理、引导和续期 | 外部站点无法进入旧清理链，缺证据时拒绝 |
| 02a-2 | 实现实例观察、文件图、词法与投影、修订和权限决策 | 多实例和原文样本通过，无 JSON 可发现，探测零写入 |
| 02a-3 | 在隔离构建内贯通契约、只读端点和客户端，写入口保持关闭 | 观察矩阵和迟到响应通过，复杂配置准确降级 |
| 02b-1 | 实现字段补丁、创建与删除边界、差异评审、条件冲突 | 原文差异、权限与并发测试通过 |
| 02b-2 | 接入锁、校验、受限执行、恢复及所有联动消费者 | 真机故障注入、重启恢复、证书和引导测试通过 |
| 02b-3 | 完成各端提交交互，一次切换契约、模块、Helper、应用和测试文档 | 全矩阵通过并归档后才切换 P2-03 生产路径 |

02a 与 02b 是开发验证顺序，不部署混合协议。切换前排空旧操作，未完成恢复时阻断。跨共享契约、Core 和 Helper 的测试记录整套部署原因。出现回归先关闭写入并核对原生状态，再回退匹配的软件组合，禁止以旧 JSON 覆盖磁盘或恢复旧写路径。

## 7. 验收与证据

Windows 隔离执行可用 Server.Tests 的 `--nginx-ntfs-validation-only <归档绝对路径>` 和 `--nginx-windows-reload-only <归档绝对路径>`。两者仅接受 WindowsManagedRuntimeDefaults 中 SHA-256 匹配的归档。前者验证停止实例，后者在专用 Windows Job 内使用单工作进程与动态 IPv4 回环端口，执行配置校验、切换、重载、业务失败补偿、删除和重复操作检查。需要支持文件事务的 NTFS 工作目录。临时配置使用测试生成的独立入口，运行测试另含 HTTPS 对照站点和临时自签证书。未覆盖生产服务、任意模块与外部证书路径。

可先运行 `python -I -B Tests/Stateless/nginx_configuration_samples.py -v` 自检[隔离样本](../../Tests/Stateless/nginx_configuration_samples.py)。后续集成测试可在独立空临时目录构造 ConfigSamples。primary 和 secondary 分别表示两个入口目录。blocks 保存主样本的三个 HTTP 块，位置为从零开始、右端不含的原文字节区间，root_span 只覆盖参数值。edges 是按构造顺序记录的预期展开边。dependencies 仅按已知布局核对通配命中、文件实体和字节摘要，不能替代被测解析器。snapshot 用于比较完整样本目录，忽略访问时间，不证明 ACL 未变化。

cases 内各个 .conf 独立作为入口，越界用例的授权根限定为 cases。脚本仅生成输入和核对预期，不启动服务。样本中的证书路径是占位符，stream 依赖模块支持。进行实际语法与路由验收前须在隔离实例准备受信模块、测试证书和匹配的前缀。02-T01 至 02-T04、02-T06 至 02-T08、02-T11 的应用发现、权限裁剪、预览冲突和发布结果仍须单独验证。

沿用 [P1-01](RelaxKonOS.StatelessApplications.P1-01.md) 和 P1-07 的 E0–E6、EF、H1/H2、A/B。Linux、Windows 系统模式做真实服务测试，用户模式按实际能力验证允许和明确拒绝。仅在快照副本比较原库、清空可重建索引、独立新库重新授权。准备外部安装、受管安装、无权对象和独立对照服务。预先保存文件摘要、权限、链接、服务状态、站点响应标识和 TLS 指纹。

| 编号 | 操作 | 必须观察到的结果 |
| --- | --- | --- |
| 02-T01 · N01/X01 | 去掉或伪造 sites.json，换新库，刷新同一入口 | 可达块完全一致，孤立文件不出现，无目录初始化或历史权限继承 |
| 02-T02 · N01 | 同一程序启动两个不同入口，另留停止服务和手选候选 | 不合并、不串重载，无法确认实例时只读，候选不标已生效 |
| 02-T03 · N02 | 运行 §2.2 样本，加嵌套相对引用、多监听、IPv6、stream | 三个 HTTP 块及来源正确，其他上下文不误计 |
| 02-T04 · N02/X02 | 分别注入循环、越界、无权、超限、Helper 离线、整体拒绝和真实空 | 缺口可区分，整体拒绝零提供者调用，仅完整空允许继续评估引导 |
| 02-T05 · X03 | 两次刷新取消，跨账号、主机和代次延迟返回，执行预览 | 无串用。配置、ACL、选择、目录、业务记录和服务不变，必要访问审计单列 |
| 02-T06 · N03 | 在含注释、转义、不同换行、正则和未知指令的样本修改独立字段 | 仅目标字节不同，共享或无法证明安全的字段拒绝，实际路由符合预期 |
| 02-T07 · N03 | 在已有入口新建，测试重名、无入口、删除同文件一个块 | 新块仅命中一次，冲突禁写，删除后其余内容逐字节不变，未授 ACL |
| 02-T08 · N04/X04 | 预览后增删匹配文件、换链接、保持时间戳改字节、并行提交 | 旧评审冲突，无第二次写入或重载，缺修订返回 428 |
| 02-T09 · N05 | 制造候选错误、隔离视图不等价、切换后校验失败 | 前两项不切换，后一项安全恢复，原站及对照请求通过 |
| 02-T10 · N05/X05 | 注入重载失败、健康失败、补偿前外部改写、审计失败和阶段性重启 | 可恢复时验证旧路由。外部改动保留，不能确认时阻断后续写入，不报成功 |
| 02-T11 · N06 | 两站共证书，移除部署关系后触发续期，再删除一个定义 | 无自动认领，不删证书或站点目录，另一站 TLS 指纹和路由正确 |
| 02-T12 · N07/X04 | 停止服务后提交，另测提升过期、断连、同号重试 | 不自动启动，过期不写，按原操作查询，最多一次提交 |
| 02-T13 · N02/X05 | 引导期间外部新增站点，模拟临时块被改、收据丢失 | 禁止空站误判、覆盖、误补偿或回填 JSON |
| 02-T14 · X06 | 预览卸载影响，在隔离副本保留业务资源，停止 Server、卸载、重启、重装并重新授权 | 逐阶段核对外部路由与文件，外部配置不进入清理范围。依赖平台根导致的阻塞单列，不宣称 P5 通过 |

扩展 [WebServerChecks](../../Tests/Server/RelaxKonOS.Server.Tests/WebServerChecks.cs) 和现有 --webserver-only 入口、[NginxProcessRecoveryChecks](../../Tests/Server/RelaxKonOS.Server.Tests/NginxProcessRecoveryChecks.cs)、[CurrentNginxChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/CurrentNginxChecks.cs)，补图解析金样、原字节差异、跨端协议及隔离服务测试。每行记录版本、平台模式、有效身份、数据状态、操作号、前后摘要、脱敏差异、校验、业务请求、对照与恢复结论。静态检查不能替代真实请求。所有适用执行行和原有回归通过方可关闭 B06，阻塞、未测及不适用分别记录。
