# P2 · Git、Nginx 与 SMB 原生资源管理试点实施方案

> 状态：设计待评审，尚未进入生产实现或实机验收。源码基线 `3023dfeb1`。承接[无状态化总设计](RelaxKonOS.StatelessApplications.Design.md)、[P0 状态清单](RelaxKonOS.StatelessApplications.P0.md)及 [P1-07 交接条件](RelaxKonOS.StatelessApplications.P1-07.md)。文中拟议类型、路由、动作和测试均不是当前可用能力。

## 1. 阶段目标与准入

P2 要证明管理员可在全新平台身份下重新授权，直接管理权限范围内仍存在的资源。三个试点依次验证目录型资源、原生文本配置、跨平台共享与所有权。验收时分别回答“能否发现”“能否安全修改”“能否自动清理”，不能把第三项当作前两项的先决条件。

| 试点 | 移除的强依赖 | 保留的必要状态 | 空平台库后的目标 |
| --- | --- | --- | --- |
| B01 Git | 打开仓库和后续操作必须存在 GitRepositories 行 | 可选收藏、构建记录、凭据、会话内工作树引用 | 选择有权访问的原工作树即可操作，收藏为空不表示没有仓库 |
| B06 WebServers | 站点列表与编辑依赖 sites.json、受管模式和元数据时间戳 | 安装证据、证书及续期关系、发布任务、最小恢复快照 | 从入口配置与 include 恢复站点视图，复杂语法保真降级 |
| B05 FileServices | Linux 只读专属 include，Windows 编辑依赖拥有台账 | 可信创建收据、系统修改前值、审计与未完成操作 | 原生共享可见，可安全表达的授权操作可用，归属不明禁止自动清理 |

**准入顺序。** 当前 P1-07 尚未放行。可以准备静态清单、接口评审与隔离样本。只有 P1 的适用执行行通过、四种环境可还原、跨用户及只读证据齐全后，才启动 B01 生产改造。B01 通过后进入 B06，B06 通过后进入 B05。后续试点可预先准备只读样本。本文不把 P1 的 72 项专项和 17 个集成场景视为已执行。

**非目标。** 不取消 Core 身份库，不承诺旧用户凭据自动恢复，不强制扫描全盘，不自动迁移外部配置。软件安装、版本、发布源与卸载仍受[受管运行时设计](RelaxKonOS.ManagedRuntimes.Design.md)和[系统包授权设计](RelaxKonOS.PackageOwnership.Design.md)约束。P2 只防止扩大既有清理范围，平台卸载选项与数据根解耦仍归 P5。

## 2. 公共架构与接口约束

```mermaid
flowchart TD
    C[应用入口及客户端] --> E[领域端点]
    E --> S[认证、宿主能力、有效身份与目标范围]
    S --> R[只读发现与原生事实]
    R --> O[观察摘要、资源引用、修订及动作]
    O --> C
    C --> M[明确变更意图]
    M --> V[重新授权并复核目标与修订]
    V --> W[领域执行器或受限 Helper]
    W --> P[校验、提交、实际功能探测]
    P --> A[结果、审计与必要恢复证据]
    R -.可选补充.-> L[收藏、安装收据、历史]
```

### 2.1 从 P1 复用什么

| 输入 | P2 接入点 |
| --- | --- |
| [P1-01](RelaxKonOS.StatelessApplications.P1-01.md) 的 H1/H2、A/B、原库与新库、快照和故障副本 | 每个试点至少包含一个外部创建资源、一个平台创建资源、一个无权对象和一个无关对照服务 |
| [P1-02](RelaxKonOS.StatelessApplications.P1-02.md) 的 ObservationScope、ObservationSummary、ActionDecision | 授权后确定来源。Complete、Partial、Unavailable、Unsupported 与整体 401/403、授权单项 404、取消分别处理。只有 Complete 且枚举范围明确才展示确认空 |
| [P1-03](RelaxKonOS.StatelessApplications.P1-03.md) 的组件事实与维护授权 | git、nginx、samba 安装状态只用于软件维护提示。无受管包、组件读取失败或外部安装均不能替代业务资源检查 |
| [P1-04](RelaxKonOS.StatelessApplications.P1-04.md) 的条件写入、代次与结果未知处理 | Git 文件保留原字节版本，配置与共享使用领域修订。回执丢失先核对原目标，不自动重放 |
| [P1-05](RelaxKonOS.StatelessApplications.P1-05.md) 的数据归属 | 收藏、上次选择与显示偏好可独立重置。清空它们不删除资源、不重写配置表、不恢复授权 |
| [P1-06](RelaxKonOS.StatelessApplications.P1-06.md) 的引用关系与路径风险 | 检查工作树、站点根、证书、共享与安装根、数据根的交叉引用。发现外部对象不向自动清理清单追加条目 |

### 2.2 统一结果，分领域执行

下列是后续拟议的逻辑签名。领域 DTO 位于 Shared/RelaxKonOS.Protocol 各自目录。跨模块接口置于已有 Contracts 程序集，不使模块依赖 Server 实现。复用 P1-02 的 Observation<TItem> 与 ObservedResource<T>，不增加第二套状态枚举或全局资源登记表。

| 字段或接口 | 规则 |
| --- | --- |
| Summary、Items | 摘要说明本次授权范围和有效来源。只有可信事实进入 Items。未读到收藏、台账或站点别名不抹掉原生事实。问题码不含秘密、未授权路径或原始配置 |
| ResourceKey、ProviderId、Origin | 分别用于定位、标明提供者与事实来源。客户端只回传服务端签发的引用。服务端仍复查主机、主体、路径与原生身份。名称、GUID、目录标记和端口都不能独立证明所有权 |
| Revision | 覆盖执行该操作必须稳定的原生证据。使用确定性编码、作用域和版本标识，不按 UI 排序、采集时间或平台行号生成。没有可靠比较依据时禁用对应写入 |
| Actions | 分开返回查看、修改、创建、删除、控制服务、变更权限和管理收藏等当前领域支持的决定。未返回或 Unknown 的动作不可用。界面只能进一步收紧 |
| 变更请求 | 携带目标引用、适用的 ExpectedRevision、明确字段变更及原操作关联。创建使用父范围或目录修订和独占条件。高影响操作附带已评审差异的标识，不能把观察结果当作批准 |
| 变更结果 | 区分已验证成功、冲突、拒绝、未确认、需恢复。返回新事实或重新读取指示。缺必需修订按 428，格式非法 400，原目标或修订已变 409。领域原有授权和错误处理保持一致 |

对 Partial 结果只允许依赖证据完整且可独立复核的单项动作。缺少全局冲突检测、关联文件、完整 ACL 或所有权证明时，分别关闭对应动作。普通用户文件读写使用有效系统身份；特权变更由受限 Helper 在执行端重新解析身份与目标。禁止通过通用命令或任意路径写入扩大权限。

### 2.3 一致性与存量切换

- 读取不初始化、登记、改权限、刷新凭据、修复台账或加载新配置。缓存最多保存授权范围内的观察结果。重连、角色变化、提升到期及目标替换使旧结果失效。
- 配置变更按实例串行，与组件版本切换、集成、发布和证书替换协调。异步锁不能代替文件版本检查。提交前复核引用集合、原始字节及目标身份，外部变化后要求重新评审。变更前保存最小恢复依据，敏感快照受保护，有明确保留期。
- 写入后必须有原生读取或业务探测。若失败，只补偿仍与本次写入一致的部分。外部后续改动不得回滚，补偿不完整标记待恢复并保留冲突证据。客户端断连不等于执行失败。
- 旧环境切换前用旧版导出所需收藏、站点业务意图、授权和收据，核对新旧清单差异。无法还原的发布关系由用户重新确认。新版本不双读旧业务定义，不以旧表或 JSON 作为发现失败时的替代来源。旧文件不在首次扫描时删除。回退使用已验证的整套匹配制品和必要备份。

## 3. P2-01 · B01 Git 工作树直接打开

工作树引用、授权解析、命令与锁、收藏存储、客户端切换及专项验收见 [P2-01 Git 工作树直接打开与仓库登记解耦](RelaxKonOS.StatelessApplications.P2-01.md)。

### 3.1 调用链与影响范围

[GitEndpoints](../../RelaxKonOS.Server/Endpoints/GitEndpoints.cs#L36)目前用 GET/POST repositories 列举和登记。[LocalGitRepositoryService](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.cs#L61)的列表、详情和后续查找访问 storage。登记先在目标目录执行 rev-parse --is-inside-work-tree，再创建 GUID 并写入登记行。仅改列表会导致明细、工作区和后续命令仍找不到仓库。

[HostGitRepositoryStorage](../../RelaxKonOS.Server/Git/HostGitRepositoryStorage.cs)还承担凭据相关读写，不能整体移除。[HostGitRepositoryAccess](../../RelaxKonOS.Server/Git/HostGitRepositoryAccess.cs)逐调用解析身份，Helper 与直接执行共享 [UserExecutionGitPolicy](../../Shared/RelaxKonOS.Protocol/UserExecution/UserExecutionGitPolicy.cs)。保留身份和命令约束，另为观察建立更小的只读操作集合。

### 3.2 拟议契约

| 接口 | 输入与返回 | 目标行为 |
| --- | --- | --- |
| POST /git/worktrees/resolve | GitResolveWorktreeRequest(Path) → GitWorktreeSnapshot | 只读解析用户选择的绝对目录。使用请求体避免将路径放入 URL。返回本工作树引用、规范根、分支或 detached 状态、版本证据和允许动作，不写登记 |
| POST /git/worktrees/discover | GitDiscoverRequest(Roots, Depth, Cursor) → Observation<GitWorktreeItem> | 可选的受限搜索。只检查明确授权的根；限定深度、数量、总时间和分页。分支拒读或扫描中断标缺口，不把当前页空解释成全盘无仓库 |
| GET/POST/DELETE /git/favorites | 列举、显式添加及按 FavoriteId 移除收藏 | 将原登记概念收敛为用户偏好。保存显示名和定位提示，不保存分支等动态事实。删除收藏不删除工作树、配置或凭据 |
| 现有仓库操作路由 | 路由参数改为 WorktreeRef，领域请求按需携带头指针、索引或文件版本 | 所有调用直接解析原生工作树。收藏 ID 永远不能直接作为命令目标。删除登记和注销语义，不保留旧 ID 解析分支 |
| IGitWorktreeResolver 与 IGitFavoriteStore | ResolveAsync、DiscoverAsync、ResolveForOperationAsync 与独立的收藏增删查 | 将原 IGitRepositoryService 的目标查找与凭据存储拆开。控制台、冲突解决、工作区、同步、远端及工作树操作统一使用解析器 |

路由均相对于现有 API 版本前缀。WorktreeRef 建议为客户端不可解释的短期引用，绑定当前服务器实例、授权主体和工作树物理身份。由受信宿主解析，模块不能缓存 ClaimsPrincipal。重启或引用失效后按用户选择重新解析；不得要求恢复旧数据库，也不自动把同一路径的新仓库当成原目标。

### 3.3 执行细节

1. **解析。** 在同一有效系统用户下核对选择目录、Git 返回的顶层工作树、实际 git-dir 与 common-dir。子目录打开归一到工作树根。若根超出可访问范围则拒绝扩展。支持 .git 文件指向的关联工作树；共享 common-dir 的两个工作树保持不同引用。嵌套仓库和子模块分别授权。裸仓库可识别但本期不提供工作树编辑。
2. **只读。** 默认不递归搜索全盘，不执行 fetch、构建、子模块初始化或远端凭据请求。检查现有状态命令是否写索引或触发外部进程，使用受控读取配置，禁用可选索引刷新和不必要的外部执行。验证 HEAD、工作区、索引、配置及 refs 前后无业务变化。不得为读取而自动设置信任目录。
3. **并发。** 读分支与写文件使用不同修订。文件写入沿用原字节版本；暂存和提交复核选定路径、HEAD 与索引；切换分支和合并复核工作区；推送重验上游与已确认目标。不能只用 HEAD 判断未暂存文件未变。外部 checkout、文件移动或目录重建时拒绝旧提交。
4. **客户端。** [GitClientViewModel.Projects](../../Applications/RelaxKonOS.App.Git/GitClientViewModel.Projects.cs)将登记与自动登记改为打开、另行收藏。区分未收藏、路径不可达、非工作树与无权。收藏为空仍可直接打开。重连重新授权，旧控制台、编辑器和命令结果不得进入新工作树。
5. **同步修改。** [GitApiRoutes](../../Shared/RelaxKonOS.Protocol/Git/GitApiRoutes.cs)、[GitDtos](../../Shared/RelaxKonOS.Protocol/Git/GitDtos.cs)、[服务契约](../../Shared/RelaxKonOS.ServerModule.Git.Contracts/IGitRepositoryService.cs)、[工作区端点](../../RelaxKonOS.Server/Endpoints/GitWorkspaceEndpoints.cs)、[模块实现](../../ServerModules/RelaxKonOS.ServerModule.Git/)、[远端客户端](../../Client/RelaxKonOS.Client/Apps/Git/RemoteGitClient.cs)和 Git 应用一起切换。逐项核查 [构建端点](../../RelaxKonOS.Server/Endpoints/GitBuildEndpoints.cs)的独立权限、构建历史与凭据键，不将能打开仓库视为获得构建或发布权限。

**B01 退出条件。** 新库、无收藏时可完成打开、状态、历史和授权文件操作。两个关联工作树独立，删除收藏后操作仍有效。原有 Git 冲突、推送预览与有效用户执行测试无回退。未通过前不启动 Nginx 生产切换。

## 4. P2-02 · B06 Nginx 原生配置驱动

配置探测、接口切换、客户端、发布恢复和验收步骤见 [P2-02 Nginx 原生配置发现与管理解耦](RelaxKonOS.StatelessApplications.P2-02.md)。

### 4.1 现状与改造边界

[实例发现](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Discovery.cs)有固定可执行文件候选，现有 InstanceId 由程序路径摘要生成。同一二进制可服务不同配置入口，不能仅凭 exe 路径决定写入对象。[站点管理](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Sites.cs)限制 Integrated 或 Managed，使用 [GetSitesDirectory](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Configuration.cs#L236) 定位 relaxkonos.d，读取 sites.json 并生成站点 conf。缺少 JSON 可能显示空列表。[站点协议](../../Shared/RelaxKonOS.Protocol/WebServers/WebServerSiteContracts.cs)目前以 ExpectedUpdatedAt 参与并发判断。

目标以实际加载入口可达的配置文件为准。列表不得要求用户先集成或创建专属目录。区分磁盘声明、最近验证结果和运行中的服务，未知是否已重载时不得标为已生效。

### 4.2 接口和身份

| 拟议类型或方法 | 输入与结果 | 边界 |
| --- | --- | --- |
| INginxInstanceDiscovery.ObserveAsync | 服务定义、允许检查的进程及已知安装线索 → 实例观察结果 | 以主机、服务标识、可执行文件身份、有效前缀和配置入口区分实例。只用 PID 或 exe 不足以定位。同一入口有歧义时列出候选，禁写 |
| INginxConfigurationReader.ReadGraphAsync | 已授权实例引用 → 入口、文件集合、include 边、匹配集合、原始字节、节点范围及诊断 | 图和原始配置留在受信执行端。对外只发脱敏字段和定位引用，不返回私钥或完整敏感指令 |
| ListSitesAsync(instanceRef) | 当前 SitesPattern 的 GET → Observation<WebServerSiteItem> | 以 server 块为观察单位，允许多监听、多域名、无 server_name、同名项；返回可编辑字段、来源、磁盘修订和生效证据 |
| PreviewSiteChangeAsync | 目标节点或明确新建位置、ExpectedRevision、变更字段 → 脱敏差异、受影响文件及站点、校验能力与原因 | 只计算差异，不写临时生产配置、不改变 ACL 或重载。需暂存的真实原生校验归正式提交 |
| ApplySiteChangeAsync / DeleteSiteAsync | 目标引用、ExpectedRevision、已评审差异标识、操作 ID → 新观察或恢复结果 | 直接替换 ExpectedUpdatedAt。保留时间作展示。删除是删除选定配置节点，绝不顺带删除站点根目录、证书、上游或包含其他节点的文件 |

节点引用由实例、文件物理身份、include 上下文与语法位置构成。偏移量和节点序号只在原修订内有效。版本覆盖受影响的入口、源文件、继承上下文、共享片段及通配符匹配清单。文件新增、删除、链接换向、同一文件经不同上下文引用均需使旧评审失效。新建时校验目标是否被实际入口引用，不主动追加全局 include。

### 4.3 原生解析与最小编辑

1. 从受信服务定义、实际启动参数或明确选定的配置入口确定路径。外部自定义二进制不因被扫描到就获得特权执行资格。缺权限时返回缺口，不自动登记或创建配置锚点。
2. 解析器保留字节范围、注释、空白、引号、转义、块层级、原指令顺序及未知节点。按 Nginx 实际前缀语义解析相对 include，保留通配符展开顺序。限制文件数、累计字节数、深度与时间，检测循环、越界及不可读来源。不能用正则拆分整个配置或用 DTO 重绘用户文件。
3. 首轮支持独立 http/server 块中可唯一定位的字面量字段，如基础监听、域名、静态根和简单反向代理。仅修改明确选择的源节点。复杂正则、变量、map、共享 include、条件跳转、动态证书路径及不可确认继承关系默认只读，给出具体原因。不把 stream、mail 或被注释的指令识别为网站。
4. 对外部实例，允许有权限的管理员编辑可证明安全的字段，不修改安装归属。只允许在已有、获授权、未产生共享副作用的配置入口内新建。需要创建新的集成锚点时走单独授权的集成流程，不在扫描或普通保存中隐式执行。
5. [WebServerEndpoints](../../RelaxKonOS.Server/Endpoints/WebServerEndpoints.cs#L72)保留宿主 WebServer 特性与按实例 NginxConfigurationWrite 提升。预览不可绕过读取范围。真正写入时重新检查当前实例、授权目录及真实文件身份。授予站点目录读取权限是独立系统变更，不能由修改 root 字段自动触发。

### 4.4 提交、恢复与调用方

- 取得实例锁后重读完整影响集，重新生成差异并比较。以同卷暂存、受保护快照和可核对操作记录准备变更，保持原权限与所有者。候选校验必须覆盖真实入口与引用，不能只验证站点片段。无法安全构建等价验证环境时禁止自动发布。
- 切换后按目标实例再次校验，再选择正确的服务重载。原本停止的实例不自动启动。运行中通过实际 Host、端口、路径、TLS 证书或受控上游样本验证，另查无关站点。第三方修改或回执不确定时先核实，不重复发布。
- 检查失败时按公共恢复规则回退文件并重新校验与加载，验证原 URL 和证书仍可用。共享引用、恢复失败或无法辨别当前版本时停在待恢复，不报告已回滚。多文件变更无法提供可核对补偿时首版限制为单一可独立修改文件。
- **必须一起切换的消费者**：[IWebServerManager](../../RelaxKonOS.Server/WebServer/IWebServerManager.cs)、[并发检查](../../RelaxKonOS.Server/WebServer/WebServerSiteConcurrency.cs)、[证书续期](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.CertificateRenewal.cs)、[网站引导](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.WebsiteBootstrap.cs)、[直接执行](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.DirectExecution.cs)、[发布收据](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.WebRootReceipts.cs)与[网站发布服务](../../RelaxKonOS.Server/WebsitePublishing/)。不完整图不能当作空站点启动引导。证书文件路径或域名相同不能自动恢复旧部署授权，续期必须验证独立部署关系。
- [WebServerMetadataRepository](../../RelaxKonOS.Server/WebServer/WebServerMetadataRepository.cs)中的当前选择、审计和快照按用途保留。旧站点 JSON 不参与新列表、并发或保存。历史 ID 关联无法唯一证明时要求重新绑定，不按站点名称猜测。同步切换[远端客户端](../../Client/RelaxKonOS.Client/Apps/WebServers/RemoteWebServerClient.cs)和[站点界面模型](../../Applications/RelaxKonOS.App.WebServers/WebServerManagerViewModel.cs)。

**B06 退出条件。** 无 sites.json 且没有旧平台数据库时，支持范围内的外部站点可见。一次局部编辑有原始差异、完整配置校验、真实请求及失败恢复证据。未理解内容保持不变。证书续期与网站引导无误关联，未完成前不切换 SMB 生产路径。

## 5. P2-03 · B05 SMB 原生共享与管理权限分离

各平台探测、共享与目录权限、条件提交、清理隔离及验收见 [P2-03 SMB 原生共享与管理权限分离](RelaxKonOS.StatelessApplications.P2-03.md)。

### 5.1 两个平台的实际差异

- [FileServiceManager](../../RelaxKonOS.Server/FileServices/FileServiceManager.cs)存在无提供者返回空列表的路径。[Linux 提供者](../../RelaxKonOS.Server/FileServices/SmbProviders.cs#L22)从 ReadManagedSharesAsync 读取并以整表 ApplySharesAsync 提交。Helper 只读 [/etc/samba/relaxkonos.conf](../../RelaxKonOS.PrivilegedHelper/Program.cs#L1081)，文件不存在时返回空集合。不能直接把扩大后的全量列表传给旧序列化器。
- [Windows 原生操作](../../RelaxKonOS.PrivilegedHelper/WindowsSmbNativeOperations.cs#L77)已经列举有路径的非默认共享；当前排除 IPC$ 及名称以 $ 结尾的共享。提供者用 [WindowsSmbOwnershipLedger](../../RelaxKonOS.Server/FileServices/WindowsSmbOwnershipLedger.cs) 的 PathHash 和 SnapshotHash 标记 Managed 与 Drifted。更新要求台账命中且匹配，并可能调用 EnsureServerSecurityAsync。
- [FileServicesViewModel](../../Applications/RelaxKonOS.App.FileServices/FileServicesViewModel.cs)当前用 ManagedSharesSupported 决定是否加载列表，部分编辑逻辑只允许 Managed。必须同时修改发现能力、服务端校验与客户端动作绑定，仅改 UI 无法解除耦合。

### 5.2 接口与动作矩阵

| 拟议接口 | 改造规则 |
| --- | --- |
| FileServiceCapabilitiesDto | 将 ManagedSharesSupported 对发现和写入的混合判断拆为原生枚举、创建、配置校验、权限查看及服务控制等能力。缺提供者时显示未支持或不可用，不能返回成功空集合 |
| IFileServiceProvider.ObserveSharesAsync | 适配器返回原生共享、提供者来源和问题。管理层按当前授权叠加台账、计算动作，返回 Observation<FileShareItem>。台账不可读不抹掉原生事实 |
| FileShareItem | ShareRef、Name、Path、配置来源、Revision、OwnershipEvidence、Drift、配置可表达程度、权限摘要及 Actions。不可见字段不默认成空权限或可写 |
| PreviewShareChangeAsync / ApplyShareChangeAsync | 明确 Create、Patch 或 RemoveDefinition，提交目标或父范围修订、变更字段、期望摘要和操作关联。移除共享定义不删除目录或数据。修改 ACL、账号、口令和全局安全设置各有独立入口 |
| IPrivilegedSmbOperations 及 Helper 契约 | 拆分原生枚举、单目标复核、受限局部写入、只读验证与有凭据的清理。Helper 复核目标、操作种类及原生版本，不接受任意配置文件或自由命令 |
| ListOwnedForCleanupAsync | 独立返回有创建依据、当前身份和快照均相符的候选。与常规列表分开。漂移、证据缺失、共享目录相交或来源不完整时拒绝危险清理 |

| 状态 | 查看与日常编辑 | 删除和平台卸载 |
| --- | --- | --- |
| 已核实平台创建且未漂移 | 在当前授权和能力内编辑 | 显式移除需确认。自动清理仍须复核可信凭据和所有引用 |
| 外部创建、来源和字段可核实 | 按权限允许局部编辑，不登记为自有 | P2 默认不开放外部定义删除，不进入自动清理。后续如有明确授权需求另行评审 |
| 记录漂移、归属不明或 ACL 不完整 | 展示可证明部分，阻止需要缺失证据的变更。不得用新快照自动消除漂移 | 禁止自动删除、恢复全局设置或认领 |
| 系统保留、隐藏或动态共享 | 保持当前受保护和隐藏范围，动态对象按能力提示 | 不开放写入或清理 |

### 5.3 Linux Samba

1. 从实际 Samba 服务入口解析 smb.conf、可达 include、全局默认与独立共享段。保留原文位置、重复键顺序和继承来源。[SambaShareConfiguration](../../RelaxKonOS.PrivilegedHelper/SambaShareConfiguration.cs)只用于明确支持的受管语法，不把专用注释标记当成外部共享的必备条件。
2. 支持静态、单一来源、可逆定位的字段修改，例如描述和可核实的只读设置。重复共享名、动态 include、homes、printers、外部后端、无法准确解释的用户组与 ACL 组合降级只读。原生有效值与源文件位置分开展示，不能把展开后的全局默认写入每个共享。
3. 新建先检查所有有效来源中的同名冲突。只在管理员明确选择并具备安全写入条件的位置创建。若需要更改全局 include 或服务安全参数，单独说明变更和重载影响。普通共享编辑不自动调整用户、目录所有者、文件模式或全局策略。
4. 切换前复核文件集合与段修订，按原生校验能力检查完整候选，例如受限调用 testparm。提交后复查实际服务并以授权和拒绝账号分别访问。失败按预期摘要恢复，不能重写所有外部共享或覆盖新的第三方修改。

### 5.4 Windows SMB

1. 使用原生共享名及主机定位对象，按平台规则判重。将共享属性、共享安全描述符和 NTFS 权限分开读取。台账只证明创建和恢复依据，实际权限来自系统。权限读取失败不能显示为“没有限制”。
2. 变更前由 Helper 重读共享路径、属性和相关安全描述符，与评审时的原生修订比较。外部共享优先支持可无损保留安全描述符的局部属性修改。不能精确表达继承、拒绝项或主体时禁用相应权限编辑。禁止为了修改说明而删除重建共享。
3. 将 [WindowsSmbServerSecurity](../../RelaxKonOS.PrivilegedHelper/WindowsSmbServerSecurity.cs) 的全局变更与单共享写入分开。[WindowsSmbShareSecurity](../../RelaxKonOS.PrivilegedHelper/WindowsSmbShareSecurity.cs)的变更不得隐式写 NTFS ACL。修改失败只恢复本次修改且仍匹配的内容。外部改动不补记为平台创建。
4. 对自有共享，原生提交后回读并更新可信快照。台账写失败时记录“系统已变更、归属待核对”，禁止盲目重试创建或把成功写入报告成未发生。无可信收据时永不自动清理。

### 5.5 API、客户端与卸载隔离

[FileServiceEndpoints](../../RelaxKonOS.Server/Endpoints/FileServiceEndpoints.cs)保留 FileServices 宿主特性、FileServicesRead、FileServicesManage、SmbManage 提升和操作审计。既有请求断开后的审计不能丢失。同步调整 [SmbContracts](../../Shared/RelaxKonOS.Protocol/FileServices/SmbContracts.cs)、[服务抽象](../../RelaxKonOS.Server/FileServices/Abstractions.cs)、[平台适配器](../../RelaxKonOS.Server/FileServices/SmbPlatformAdapters.cs)、[特权接口](../../RelaxKonOS.Server/FileServices/IPrivilegedSmbOperations.cs)、[桌面调用方](../../Client/RelaxKonOS.Client/Apps/FileServices/RemoteFileServicesClient.cs)和 Android 的 Smb.kt、SmbRepository.kt、SmbScreen.kt。列表展示来源、漂移和各动作原因，不能继续以 Managed 单一布尔值控制全部能力。

[ManagedComponentCleanup.RemoveSharesAsync](../../RelaxKonOS.Server/Installations/ManagedComponentCleanup.cs#L106)当前使用业务列表、共享路径交叉检查和 Managed 过滤。改造时保留独立的全量引用风险检查，并使用单独的可信清理候选集。不能仅用自有候选检查 D 的路径相交，否则会漏掉外部共享。Linux 缺专属 include 也不能据此推断没有外部目录引用。若当前脚本不能安全表达新范围，阻塞对应清理路径并提交 P5 处理，不放宽现有删除保护。

## 6. 实施顺序与版本切换

| 工作项 | 涉及范围 | 完成条件 |
| --- | --- | --- |
| P2-00 准入与旧版对照 | 复核 P1-07，登记 API、包、Helper、模块版本，保存旧库和独立恢复副本 | P1 已放行，三套脱敏样本能还原。列明旧元数据独有的名称、权限、发布关系和未完成事务 |
| P2-01a Git 解析 | 有效身份、工作树引用、指定目录与受限枚举 | 未登记仓库、关联工作树、越权目录、取消及只读性测试通过 |
| P2-01b Git 调用切换 | 服务接口、工作区、历史、冲突、控制台、客户端、收藏与凭据分离 | 通过 G01–G06 和公共矩阵，复测 Git 嵌入编辑，不再按登记行授权 |
| P2-02a Nginx 观察 | 多实例、配置图、原文保留、授权范围与只读视图 | 样本解析、复杂语法降级、无元数据发现和零写入通过 |
| P2-02b Nginx 发布 | 差异、实例锁、原生校验、发布恢复、证书续期、网站引导及客户端 | 通过 N01–N07 和公共矩阵，真实站点与对照服务可用 |
| P2-03a SMB 枚举 | Linux 原生配置、Windows 原生 API、台账覆盖和能力判断 | 外部共享不依赖台账可见，未知来源不能误归属，现有清理范围未扩大 |
| P2-03b SMB 变更 | 局部修改、提升、审计、快照、恢复、清理候选和跨端协议 | 通过 S01–S07 和公共矩阵，正反向访问及目录数据完整性可复核 |
| P2-04 集成与交接 | 三试点共同重装、外部变更、身份隔离、故障与重启 | 归档支持矩阵、失败记录及限制，将可复用契约与测试交给 P3 |

每个试点可在隔离分支先验证只读原型，但接口切换须同步更新 Server、Shared、模块、Helper、桌面与实际存在的移动端调用方、测试替身、示例和应用说明。不得发布旧新双路由、旧字段解析或旧状态回退。同步维护 [Git 文档](../applications/RelaxKonOS.GitClient.md)、[Web 服务器设计](../applications/RelaxKonOS.WebServerManager.Design.md)、[SMB 说明](../services/file-services/RelaxKonOS.FileServices.Smb.md)。Android 专属细节仅维护在[自有文档](../../Client/RelaxKonOS.Client.Android/docs/)。

仅改变可独立更新的模块时，按[模块生命周期](../architecture/RelaxKonOS.ServerModuleDistribution.Design.md)使用签名测试包、最小发布和实际健康探测。涉及共享契约、Core 注册、Helper 与部署时按影响范围部署匹配版本并记录原因。版本目录保持不可变。生产切换前必须演练恢复，不能因试点失败而回写过时的数据库覆盖现有宿主状态。

## 7. 集成测试与验收

环境、专项覆盖映射、跨应用用例、共同重装及 P3 放行条件见 [P2-04 集成测试与验收方案](RelaxKonOS.StatelessApplications.P2-04.md)。

### 7.1 环境和共同场景

沿用 P1-07 的 E0–E6 与 EF，至少覆盖 Linux 和 Windows 系统模式，用户模式按支持范围验证真实能力与明确拒绝；另测 Server 停止后的原生访问。使用独立测试账号、有效身份、受限身份、主机和客户端副本。每个试点以现有库、清空可重建索引、独立新库三种状态对照。使用快照恢复，禁止在现用主机直接删除元数据或执行清数据卸载。

| 编号 | 输入与动作 | 通过标准 |
| --- | --- | --- |
| X01 | 原库与独立新库重新授权后分别读取同一批原生资源 | 已知、支持且可见的样本无漏项、无重复。新身份不继承旧授权、凭据或安装权 |
| X02 | 权限不足、来源超时、Helper 离线、平台不支持、空结果和部分成功 | 状态分明，无空配置覆盖、自动登记或提权。整体无权时不调用领域提供者 |
| X03 | 刷新、取消各两次，交换主机、账号和连接代次，延迟旧响应 | 无旧事实串用。原生配置、ACL、服务、目录和业务记录无写入，必要访问审计单列 |
| X04 | 确认后外部修改、目标替换、提升到期、回执丢失 | 过期意图不执行，原生事实可核对。不重复提交，不覆盖后来变更 |
| X05 | 在切换、验证、审计或恢复环节注入失败并重启 | 可确认旧版继续服务或明确待恢复。无关模块及服务可用，恢复不复活撤销权限 |
| X06 | 在隔离副本保留业务资源重新安装平台，使用 P1-06 预览检查关联根 | 逐项核对卸载前、卸载后、重启和重装结果。程序外资源能独立工作。受当前平台卸载耦合影响的项明确阻塞，不绕过脚本或宣称 P5 通过 |

### 7.2 Git

| 编号 | 操作 | 必须满足 |
| --- | --- | --- |
| G01 | 打开未登记仓库及其子目录，移除收藏后再次打开 | 归一到同一工作树，不创建强制登记。收藏变化不动 .git 或工作文件 |
| G02 | 两个关联工作树、子模块、嵌套仓库、裸仓库和普通目录 | 工作树互不串用，裸仓库不提供工作树写入，非仓库和权限错误可区分 |
| G03 | 授权边界内的子路径指向范围外，或工作树被同名目录替换 | 重新核对顶层目录与原生身份，不能跨界执行或复用旧引用 |
| G04 | 连续刷新状态和历史，存在未提交文件 | 读前后索引、配置和引用无业务改动，不拉取网络数据、不执行构建 |
| G05 | 外部切分支、改变暂存区、两个编辑器同时保存 | 各操作按实际依赖发现冲突。旧编辑不覆盖，新草稿保留 |
| G06 | 清空收藏与构建历史，移除远端凭据，重新打开项目 | 本地浏览和获授权编辑可用，远程动作提示重新授权，构建和推送权限不扩大 |

### 7.3 Nginx

| 编号 | 操作 | 必须满足 |
| --- | --- | --- |
| N01 | 同一程序不同入口，外部站点无 sites.json，旧 JSON 与实际配置矛盾 | 识别实例与实际 server 块，不依据旧文件恢复或覆盖，不把候选站点误认为已生效 |
| N02 | 多域名、多监听、嵌套和通配 include、循环及无权文件 | 完整样本正确枚举。不可读或循环标缺口，不触发空站点引导 |
| N03 | 在含注释、正则和未知指令的文件中修改一个安全字段 | 差异仅限目标范围，其他内容原样保留。复杂共享节点拒绝不安全编辑 |
| N04 | 预览后新增匹配文件、替换链接或外部编辑同一配置 | 原修订失效，未提交或重载，要求重新评审 |
| N05 | 校验失败、重载失败、健康探测失败、补偿前再被外部修改 | 校验失败不切换。可回退时旧站点真实请求成功；冲突时保护外部改动并报告待恢复 |
| N06 | 两站点共用证书，续期关联缺失，删除其中一项定义 | 不自动认领续期、不删证书和目录。核对另一站点实际 TLS 指纹与路由 |
| N07 | 原服务停止、管理员授权过期、发布请求断开 | 不自动启动，不绕过授权，按操作关联核对结果。失败不重复发布 |

### 7.4 SMB

| 编号 | 操作 | 必须满足 |
| --- | --- | --- |
| S01 | Linux 仅有原生共享，无 relaxkonos.conf；Windows 缺少所有权台账 | 授权范围内的普通共享仍可见，未自动登记，不开放无证据清理 |
| S02 | Linux 混合全局继承、静态 include、动态段和外部注释 | 仅目标字段变化，未知来源只读，其他共享和全局设置保持不变 |
| S03 | Windows 外部共享、受管共享、隐藏共享与复杂安全描述符 | 保留系统保护范围。共享权限、文件 ACL 与全局设置分别核验，不为编辑普通属性重建共享 |
| S04 | 修改前外部改共享路径或权限，台账不符、同名共享重建 | 拒绝旧变更及清理，不自动用当前值修复所有权 |
| S05 | 分别用允许读写、只读和无权账号进行真实网络访问 | 允许的操作成功，只读用户不能写，无权用户仍被拒绝；撤销后新会话按新权限验证 |
| S06 | 原生变更成功但台账或审计失败，Linux 原生校验失败或重载失败 | 明确实际提交情况，不重复创建或误删。补偿后重新读取并验证访问 |
| S07 | 外部共享包含 D、共享指向 D 内、相似前缀、无权读取和漂移 | 全量风险检查不遗漏外部引用。清理候选只含有证明且无漂移的自有项。测试用模拟执行器核对候选，不删除真实共享 |

### 7.5 测试落点、证据和 P3 交接

- Git 扩展 [GitRegistrationChecks](../../Tests/Server/RelaxKonOS.Server.Tests/GitRegistrationChecks.cs)、[GitConflictChecks](../../Tests/Server/RelaxKonOS.Server.Tests/GitConflictChecks.cs)及[项目编辑器检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ProjectEditorChecks.cs)。用新的直接打开契约替换旧登记预期。
- Nginx 扩展 [WebServerChecks](../../Tests/Server/RelaxKonOS.Server.Tests/WebServerChecks.cs)、[进程恢复检查](../../Tests/Server/RelaxKonOS.Server.Tests/NginxProcessRecoveryChecks.cs)和[桌面实例检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/CurrentNginxChecks.cs)。另建原文差异样本和隔离站点。
- SMB 扩展 [SmbReadChecks](../../Tests/Server/RelaxKonOS.Server.Tests/SmbReadChecks.cs)、[FileServicesLiveChecks](../../Tests/Server/RelaxKonOS.Server.Tests/FileServicesLiveChecks.cs)和[客户端读取恢复](../../Tests/Client/RelaxKonOS.FileServices.Tests/ReadRecoveryChecks.cs)。原生访问使用合成数据、受控账号和隔离网络。
- 所有新增检查接入实际运行入口。记录提交与制品摘要、平台、用例、原生样本代号、授权范围、来源摘要、前后差异、命令计数、原生探测、恢复和未解决项。配置、凭据、账号和真实路径脱敏。模拟、实机、历史对照分别记账。
- 共 26 个逻辑场景，X01–X06 在每个试点分别执行。适用执行行全部通过，现有回归无退化后才关闭对应试点。越权、静默覆盖、读取写入、误认领、误删、恢复失败却报告成功均阻止通过。未执行、阻塞或不适用不得计为成功。
- 向 P3 交付可复用的原生发现接口、配置保真样本、权限判定、所有权与清理分离规则、真实故障恢复证据及平台限制。Git 的工作树引用不能直接充当其他组件身份，Nginx 与 Samba 的解析器只共享事务和测试方法，不共用语法模型。

**目前结论：仅完成设计；P1 退出证据、P2 生产实现和上述测试均待完成。**
