# P2-01 · Git 工作树直接打开与仓库登记解耦

> 设计待评审，源码基线 `3023dfeb1`。承接 [P2 三个试点](RelaxKonOS.StatelessApplications.P2.md) 的 B01、[P1-07 准入条件](RelaxKonOS.StatelessApplications.P1-07.md) 和 [P0 状态清单](RelaxKonOS.StatelessApplications.P0.md)。下文的接口版本、路由和验收用例均为提案。未修改生产实现，未执行实机验收，P1 尚未放行。

## 1. 目标与边界

用户选择一个已有项目目录后，项目编辑器直接解析原生工作树。只要身份和文件范围允许，用户无需写入平台登记即可浏览状态、查看历史、编辑文件和执行获授权的 Git 操作。关闭窗口、取消收藏或重装平台不改变工作树。重装后需重新认证、授权和选择目录，不承诺从磁盘推导用户曾收藏哪些项目。

| 对象 | 权威来源 | 生命周期 |
| --- | --- | --- |
| 工作树、HEAD、索引、分支、提交、远程配置 | 当前有效系统用户可访问的原生 Git 仓库 | 随原生资源。平台刷新不能更改内容 |
| 工作树引用 WorktreeRef | Server 在授权解析后签发的临时定位引用 | 限定主机、主体、会话和目标身份，不写主库或项目目录。失效后重新解析 |
| 收藏 FavoriteId | 当前用户显式保存的路径提示、显示名及版本 | 独立可删除。不能作为命令 ID、访问权、安装收据或工作树所有权 |
| 写锁与原生修订 | 物理工作树及共享 Git 元数据的身份、操作涉及的真实状态 | 锁仅保持到操作结束；修订只用于比较。二者均不能使用收藏 ID |
| 用户凭据、构建和发布依据 | 原有受保护凭据、构建历史、发布授权 | 单独管理。取消收藏不撤销凭据、不取消构建、不删除制品 |

**不在本期内。** 不自动遍历全盘，不改 Git 安装来源或版本生命周期，不自动获取远端数据，不将 SSH 纯文件连接升级成 Git 执行通道。裸仓库仅识别并解释限制。本期解除的是业务操作对登记行的依赖，Core 认证和权限仍按当前部署工作。

## 2. 当前调用链与必须一起修改的耦合

| 现有入口 | 实际行为 | 改造要求 |
| --- | --- | --- |
| [项目选择](../../Applications/RelaxKonOS.App.Git/GitClientViewModel.Projects.cs#L100) | ProbeAndOpenAsync 已经能探测路径，成功后按路径查 Repositories，未命中则自动 RegisterRepositoryAsync | 探测成功直接打开。无权、超时和明确非仓库分流，不能统一进入初始化提示 |
| [模块服务](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.cs#L61) | ListAsync、FindAsync、AddAsync、RemoveAsync 维护登记。ProbeRepositoryAsync 调用 rev-parse，部分失败被压成 false。登记使用新 GUID | 用一次原生解析返回工作树和可用操作，停止自动写表。保留独立明确的初始化意图 |
| [公共查找](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.cs#L260) | GetRepoOrThrowAsync 再按 id 和 userId 查 storage。只改首屏后续命令仍失败 | 全部操作改用同一个工作树解析器，不容许通过旧行回查路径 |
| [写锁](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.Execution.cs#L76) | WithWriteLockAsync 的键是 repoId，多处先查库再进入锁 | 改为宿主持有的物理目标锁。新引用、不同窗口和访问同一仓库的不同用户不能产生独立锁 |
| [控制台](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.Console.cs) | 队列按用户、绝对路径和序号筛选，最多保留 500 条。读取时仍查登记 | 绑定主体和工作树实体，防止同路径替换后显示旧仓库输出。保留长度限制和凭据脱敏 |
| [Host 存储契约](../../Shared/RelaxKonOS.ServerModule.Git.Contracts/IGitRepositoryHost.cs) | IGitRepositoryStorage 同时管理登记、凭据读取和编辑事务 | 将收藏和凭据分成两个端口，解析器不得依赖任一存储。保留凭据编辑串行化和模块租约边界 |
| [数据库模型](../../RelaxKonOS.Server/Storage/Sqlite/RelaxKonOSDbContext.cs#L277)及[启动 SQL](../../RelaxKonOS.Server/Startup/StorageStartup.cs#L147) | 两处均定义 git_repositories，按用户建立索引 | 同时切换模型与新库建表逻辑，避免新库继续生成旧表。旧库内的物理行不在此次切换自动删除 |
| [入口与能力](../../Applications/RelaxKonOS.App.Git/manifest.json) | MultiWindow 应用声明 server.git.read/manage、server.files.read/write、server.components.read，并要求 server.git 1.0 | 读工作树不再要求管理权。编辑文件与 Git 写操作分别校验。新协议和应用包同步发版 |

## 3. 工作树身份、授权与并发

### 3.1 从目录到原生工作树

```mermaid
sequenceDiagram
    participant UI as 项目编辑器
    participant Host as Server 与授权层
    participant Git as Git 执行模块
    participant OS as 有效用户执行后端
    UI->>Host: 提交选择目录
    Host->>Host: 验证主体、会话、读取范围
    Host->>Git: 解析已授权目录
    Git->>OS: 只读核对根、git-dir、common-dir 和 HEAD
    OS-->>Git: 原生事实或分类失败
    Git-->>Host: 工作树身份与摘要
    Host-->>UI: 工作树引用、观察结果和动作
    opt 用户另行收藏
        UI->>Host: 以当前引用创建收藏
    end
    UI->>Host: 目标引用、操作和期望修订
    Host->>Host: 重验权限、锁定目标、复核修订
    Host->>Git: 执行已核实操作
    Git-->>UI: 原生复查结果或待核对状态
```

1. **捕获范围。** 使用 [P1-02](RelaxKonOS.StatelessApplications.P1-02.md) 的请求作用域。有效系统用户通过 [HostGitRepositoryAccess](../../RelaxKonOS.Server/Git/HostGitRepositoryAccess.cs) 按调用解析。路径必须在目标宿主上完全限定且合法。禁止先以 Server 服务账号调用 Directory.Exists 来判断普通用户私有目录是否存在，禁止身份解析失败后改用服务账号。
2. **解析物理目标。** 在同一执行身份下用受限的原生 Git 读取确定工作树顶层、实际 Git 目录、公共 Git 目录和 HEAD 状态。可按支持的 Git 版本组合 rev-parse 的 --is-inside-work-tree、--is-bare-repository、--show-toplevel、--absolute-git-dir、--git-common-dir 等固定查询。相对输出按实际工作目录解释。路径保留合法空格，不能按空白拆分。禁止仅以 .git 目录存在判定仓库。
3. **重新检查边界。** 对选择目录、规范工作树、git-dir 和 common-dir 分别验证可访问性、实体及授权范围。允许在明确许可内识别 .git 文件指向的关联工作树和子模块。选择子目录时若顶层超出范围，不得返回父目录详情或自动扩大根。外部元数据目录可有专门的 Git 访问权，不能因此让文件编辑器浏览该目录。工作树外链接、未知重解析点及循环无法安全验证时停止该项。
4. **区分失败。** 明确非仓库、裸仓库、未出生分支、detached HEAD、权限拒绝、目录消失、损坏元数据、Git 不可用与超时分别表达。不能把任意非零退出码或 HEAD 查询失败视为普通目录或空仓库。不能靠解析本地化错误文本作为唯一依据。只有确认非仓库时才显示可选的初始化；仍须明确确认和管理权。
5. **只读限制。** 当前 [UserExecutionGitPolicy](../../Shared/RelaxKonOS.Protocol/UserExecution/UserExecutionGitPolicy.cs)同时允许读写子命令。拟在原策略内增加只读操作分类和参数约束，由宿主选择固定查询，禁止客户端传命令行。直接执行与 Helper 使用一致策略，抑制可选索引写入、外部扩展执行、交互凭据和按需联网。仓库需额外信任时仅提示，不自动改 safe.directory。读取配置和远端地址先脱敏，不能把秘密、查询参数或原始错误串送入控制台。

### 3.2 三种键与失效规则

| 键 | 拟议实现 | 失效和拒绝 |
| --- | --- | --- |
| WorktreeRef | 宿主按请求签发带独立前缀的随机短句柄，内存中保存受限映射。绑定服务器实例、主体、会话、设备、授权范围及工作树实体。跨模块只传已验证的最小上下文 | 使用有上限的空闲过期和绝对过期，参数按实测确定。注销、权限收缩、重启、目标替换后拒绝旧引用。不复用或重定向到同名仓库 |
| FavoriteId | 不含路径的独立标识，仅按当前用户查询。指向定位提示，不指向活动会话 | 删除只影响收藏。打开收藏仍须重新解析，不以收藏行存在作为权限证据 |
| WorktreeKey / CommonKey | 仅宿主内部。优先使用卷与稳定文件身份，结合规范根、git-dir 和 common-dir 核对，按宿主文件系统规则比较 | 同一物理根的不同路径共用目标锁。关联工作树分别持有工作树键，共用公共键。实体身份不能可靠复核时不得对旧引用写入 |

句柄由宿主维护，避免可卸载模块持有长期主体、EF 上下文或运行时对象。映射丢失后只需重新解析，不阻断原生资源。发起读或写时重新验证授权，不能仅凭随机句柄放行。句柄不写收藏、深链、窗口持久化或诊断日志。访问其他主体句柄时返回与不可见目标一致的结果，不披露存在性。

**并发规则。** 保守方案为所有 Git 变更先按 CommonKey 加锁，涉及工作目录时再按 WorktreeKey 加锁，多目标按稳定顺序获取，失败释放已持有的锁。宿主协调器覆盖不同模块代次和窗口，锁项按引用计数释放。锁内重读实体和操作前提。外部 Git 进程不遵守平台锁，仍须使用 Git 自身的原子引用更新、索引锁及冲突检查。不得删除用户的 index.lock，也不能宣称跨进程所有变更都具有统一事务。

## 4. 接口切换

### 4.1 共享协议与路由

以下路径相对项目现有 API 版本前缀。拟将 [GitApiRoutes.CapabilityContractVersion](../../Shared/RelaxKonOS.Protocol/Git/GitApiRoutes.cs) 从 1.0 升至 2.0，HTTP 全局版本前缀不因此变化。路径使用请求体传递。取消 /git/probe、/git/repositories 的登记、注销及按登记 ID 查询语义，不保留旧路由或双格式解析。

| 方法与路径 | 输入 → 返回 | 语义 |
| --- | --- | --- |
| POST /git/worktrees/resolve | GitResolveWorktreeRequest(Path) → GitResolveResult | 只读。返回 Kind、Observation、可空 Worktree 和诊断。明确非仓库可返回普通目录结果；失败不得生成可写引用 |
| POST /git/worktrees/discover | GitDiscoverRequest(Roots, MaxDepth, Cursor) → Observation<GitWorktreeCandidate> | 用户主动选择有限搜索。候选仅用于展示和重新解析，不为结果页全部签发长期引用 |
| GET /git/worktrees/{worktreeRef} | 当前引用 → GitWorktreeSnapshot | 复核工作树详情。当前分支和上游来自真实查询，不能从收藏推断 |
| GET /git/favorites | 当前主体 → GitFavoriteDto 列表 | 只读偏好，不隐式遍历收藏路径或连接远端。失败不阻断直接打开 |
| POST /git/favorites | AddGitFavoriteRequest(WorktreeRef, DisplayName) → GitFavoriteDto | 显式收藏，使用服务端解析出的实际根。按用户与规范目标幂等判重，关联工作树可分别收藏 |
| DELETE /git/favorites/{favoriteId} | 当前用户收藏 ID 与期望修订 → 无内容或冲突 | 只移除对应收藏。路径失效也能清理自己的收藏，禁止据此删除工作树 |
| POST /git/init | GitInitRequest(Path, ExpectedDirectoryRevision) → GitOperationResult | 保留显式初始化操作，替换当前路径查询参数。确认后重查目录、父仓库和并发创建，成功后重新 resolve，不自动收藏 |
| /git/worktrees/{worktreeRef}/… | 迁移原仓库子路由的 HTTP 方法与业务载荷，增加必要的操作前提 | 统一由 WorktreeRef 定位。关联工作树的列表、创建与移除可用子资源 linked-worktrees，避免与本次工作树发现混淆 |

[GitEndpoints](../../RelaxKonOS.Server/Endpoints/GitEndpoints.cs)内有直接写出的路由；[GitWorkspaceEndpoints](../../RelaxKonOS.Server/Endpoints/GitWorkspaceEndpoints.cs)还存在 Guid.TryParse。两处及客户端统一使用共享路由构造器。与仓库引用无关的引擎状态、用户凭据和 /git/builds 保持原领域身份。不得把日志中的提交 SHA、构建 ID 或操作 ID 当成工作树 ID 一并替换。

### 4.2 数据模型与服务端职责

- **GitWorktreeSnapshot** 使用 WorktreeRef、RootPath、DisplayName、HeadKind、Branch、HeadObjectId、Upstream、ConfigVersion、Revision、Actions。分支无提交时 HeadObjectId 为空；detached 有对象 ID 但不虚构分支。未读出的统计以未知表达，不能当成零。git-dir、common-dir 的物理标识仅在受信端保存。
- **GitFavoriteDto** 包含 FavoriteId、DisplayName、PathHint、Revision。独立表 git_favorites 仅存偏好，按主体隔离；不存 WorktreeRef、原始远端秘密、分支或变化数。读取收藏失败与成功空列表分开。旧表不作为新收藏的透明来源。
- **IGitWorktreeResolver** 提供 ResolveAsync、DiscoverAsync 和 ResolveForOperationAsync。模块通过 [IGitRepositoryHost](../../Shared/RelaxKonOS.ServerModule.Git.Contracts/IGitRepositoryHost.cs)取得宿主绑定目标和锁租约，不持久化身份。将 [IGitRepositoryService](../../Shared/RelaxKonOS.ServerModule.Git.Contracts/IGitRepositoryService.cs) 的 Guid 仓库参数替换为专用引用类型，用户身份仍由认证上下文确定。
- **IGitFavoriteStore / IGitCredentialStore** 分别负责收藏和现有 CredentialsAsync、FindCredentialAsync、BeginCredentialUpdateAsync。现有 [HostGitRepositoryStorage](../../RelaxKonOS.Server/Git/HostGitRepositoryStorage.cs)分拆后保留凭据事务和保护材料。故障注入时即使收藏存储不可用，本地操作也不能间接调用它。
- **GitOperationPreconditions** 由各动作声明必需字段，复用已有 [GitDtos](../../Shared/RelaxKonOS.Protocol/Git/GitDtos.cs) 的 ConfigVersion、文件版本及冲突 Revision。缺失必要修订返回 428，格式错误 400，授权范围内目标变化 409，过期引用要求重新选择。权限、范围或会话失效按既有 401/403 和不可见目标策略处理。忙碌、依赖不可用与提交结果未知分别给稳定原因，禁止统一转成“不是仓库”。

### 4.3 操作矩阵

| 操作族 | 比较依据和提交规则 |
| --- | --- |
| 状态、历史、图、日志、差异、标签和控制台 | 重验引用与读权。日志分页绑定当前仓库和查询快照，历史变化后重新定位。不得隐式 fetch |
| 工作区文本、冲突解决 | 使用 [P1-04](RelaxKonOS.StatelessApplications.P1-04.md) 的原始字节版本与路径范围。冲突处理同时验证索引阶段和当前冲突修订，保留 [现有二次复核](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.Conflicts.cs) |
| 暂存、取消暂存、还原、提交 | 复核 HEAD、索引及选定路径的内容或缺失证据。提交对象发生变化时重新评审，不将其他窗口新暂存的文件带入旧确认 |
| 分支、标签、切换、合并、变基、拣选、回退、暂存栈与补丁 | 比较目标引用、HEAD、影响的工作区和原生操作状态。并发变化拒绝旧意图，冲突保留原生 Git 状态供用户处理，不自动清理 |
| 远端编辑、同步、推送 | 比较 ConfigVersion、远端身份、上游、已确认的本地及远端对象。沿用推送预览和凭据确认。远端拒绝或网络回执丢失后先重新确认，不盲目重试 |
| 关联工作树创建与移除 | 验证共同仓库、目标根及路径归属、使用中的分支和未保存变更。移除是独立显式操作，不能由取消收藏或关闭窗口触发 |
| 构建与部署 | [GitBuildEndpoints](../../RelaxKonOS.Server/Endpoints/GitBuildEndpoints.cs) 和 [GitBuildService](../../ServerModules/RelaxKonOS.ServerModule.Git/GitBuildService.cs)保留自身目标、构建账本、凭据和发布策略。打开仓库不授予构建、推送或部署权 |

## 5. 客户端交互与代码范围

### 5.1 打开与收藏分开

| 用户动作 | 客户端流程与结果 |
| --- | --- |
| 启动项目编辑器 | 并行读取引擎与收藏的可用信息，独立记录错误。空收藏显示“打开文件夹”和可选搜索，不显示“系统没有仓库” |
| 选择已有工作树或其子目录 | 复用 PrepareEditorAsync 的未保存内容确认。resolve 成功后绑定工作树，文件树显示规范项目根并保留原选择位置。只读用户也能打开，不触发收藏写入 |
| 选择普通目录 | 保留纯文件夹编辑。仅确认非仓库并获得明确同意后执行初始化，完成后重新解析。Git 不可用时提示文件模式，不能把无法读取的仓库初始化为新仓库 |
| 新建项目、克隆完成、打开关联工作树 | 现有命令成功后按实际目标路径重新解析。失败时不生成空收藏、重复克隆或把原工作区替换为不完整结果 |
| 收藏、打开收藏、取消收藏 | 只在用户主动点击时写收藏。失效路径保留可移除的提示，不自动猜测新目录。取消收藏后正在使用的标签和操作保持原目标 |
| 切换工作树或主机 | 先处理未保存草稿，再作废旧票据、取消刷新与日志分页、清除旧命令目标。切换失败不混用两个项目的数据。重新解析成功后才启用变更命令 |
| 原工作树被移动、替换、删除或权限撤销 | 停止基于旧引用执行，保留原主体未保存内容并提示重新选择。查不到原目标不能作为新建或覆盖的依据 |

### 5.2 客户端实现落点

- [IServerGit](../../Framework/RelaxKonOS.App.SDK/ServerGitContracts.cs)、[ServerGitCapability](../../Client/RelaxKonOS.Client/Services/AppPermissions/ServerGitCapability.cs)、[RemoteGitClient](../../Client/RelaxKonOS.Client/Apps/Git/RemoteGitClient.cs)一起替换 Probe、Register、Unregister 和 ListRepositories，统一引用类型与路由。解析、搜索、详情和收藏读取使用读能力；显式收藏增删沿用当前管理许可，不能因此限制只读打开。文件选择及编辑继续检查文件能力。服务端独立执行认证和资源授权，不信任客户端标志。
- [GitClientViewModel](../../Applications/RelaxKonOS.App.Git/GitClientViewModel.cs)拆开 Favorites、DiscoveryResults、ActiveWorktree 和各自加载状态。删除“列表刷新后按登记 ID 重新选中”的假设。每个窗口拥有独立代次，详情、工作区、分支、推送预览、冲突和控制台响应均校验原票据。禁止在日志中记录原始用户目录、完整远端地址或工作树句柄。
- [Projects](../../Applications/RelaxKonOS.App.Git/GitClientViewModel.Projects.cs)、[对话框](../../Applications/RelaxKonOS.App.Git/GitClientDialogs.cs)、[项目选择弹窗](../../Applications/RelaxKonOS.App.Git/Views/GitHeaderProjectPopup.axaml.cs)移除强制登记和“注销仓库”文案，明确“取消收藏”“关闭项目”“移除关联工作树”的不同后果。检查命令可用性、快捷键、空状态和中英日文本。
- [ProjectEditorViewModel](../../Applications/RelaxKonOS.App.Git/ProjectEditorViewModel.cs)及 [GitTextEditor](../../RelaxKonOS.Server/Git/GitTextEditor.cs)一起改造。后者当前按 repositoryId 取仓库再解析相对路径。改为先解析工作树引用，再约束目标路径和文件权限；不能用收藏路径直接拼接。文件读写仍使用有效用户和条件写入，不在新模型里重复实现编码或普通覆盖。
- [Git 工作区界面](../../Applications/RelaxKonOS.App.Git/GitClientViewModel.Workspace.cs)及同目录的 WorkingTree、History、LogSessions、Remotes、Push、Conflicts、Credentials 分部逐一清点 ID 语义。用户凭据以当前账号作用域读取，不能随活动仓库引用迁移给其他用户。

### 5.3 搜索、权限和错误呈现

默认仅解析用户选定的一处目录。主动搜索先核验指定根和可访问范围，设置深度、总目录数、单页容量和时限；首轮建议上限为 4 个根、深度 3、每页 50 个候选、单轮 1,000 个目录或 5 秒，压测后调整。达到预算时返回截断说明与作用域绑定的续页游标，不返回全量空结论。默认不进入 .git 元数据、循环链接、越界挂载及已确认项目内部。嵌套工作树可单独选中，不能误报为父工作树。搜索只采必要事实，不对所有候选执行完整 status。

整个请求无权时遵守原端点拒绝语义。某个已授权来源局部不可读时标记 Partial，不泄露隐藏目录数量和名称。收藏源不可用只影响收藏区，Git 可执行文件不可用只影响 Git 功能，工作树损坏不开放初始化。服务端问题码映射为本地化说明，提供重新选择、重新授权、刷新或保留草稿等与问题匹配的动作。

## 6. 存储、模块与实施顺序

### 6.1 旧环境与发布边界

- 在旧环境保留数据库及保护密钥的独立可恢复副本。需要的名称和路径可在切换前由旧版导出供用户核对。新版本只写当前收藏数据结构，不扫描旧行自动登记、不建立迁移适配器、不双读。旧收藏可能需要手动重新选择；首次运行不删除旧表。新增收藏表必须同时覆盖新库创建与现有库启动建表路径。
- 同步检查 [GitModule](../../RelaxKonOS.Server/Startup/Modules/GitModule.cs)、[InstalledGitModule](../../RelaxKonOS.Server/Startup/InstalledGitModule.cs)、[CollectibleGitExecution](../../RelaxKonOS.Server/Git/CollectibleGitExecution.cs)、[Git 执行程序集](../../ServerModules/RelaxKonOS.ServerModule.Git/)和 [Git 应用包](../../Applications/RelaxKonOS.App.Git/manifest.json)。当前模块注册和已安装包匹配均使用能力版本常量。更新应用依赖、发布元数据、测试包、模块激活及恢复样本，旧契约不匹配时明确拒绝，不走备用路由。
- 本方案涉及 Core 端点、Host DI、共享协议、模块契约和应用包，不能只替换执行程序集完成首次切换。按影响范围部署匹配的 Server 与客户端。只有实际改变 Helper 契约或行为时才联动部署 Helper。记录完整部署原因；后续仅模块变化按[模块生命周期](../architecture/RelaxKonOS.ServerModuleDistribution.Design.md)使用签名包、操作回执、健康检查与真实业务探测，保持版本目录不可变。
- 回退时停发新操作，核对正在执行的 Git 命令、构建任务和未确认结果，恢复匹配版本的程序与必要平台备份。不得还原过期工作树快照来撤销用户新增提交。旧平台无法看见新收藏的影响必须提前说明。

### 6.2 工作包

| 顺序 | 代码与交付 | 退出条件 |
| --- | --- | --- |
| 01-1 基线与准入 | 核对 P1-07，以原库、新库和无收藏测试副本固定访问链、锁行为及能力清单 | 旧版探测和自动登记行为可复现，P1 证据完整，已归档状态与回退方案 |
| 01-2 原生解析 | Git 模块、Host 访问、有效用户执行策略、只读结果和引用失效 | 子目录、关联工作树、裸仓库、权限失败和搜索取消测试通过。只读调用不写表或 Git 索引 |
| 01-3 命令与并发 | 替换 GetRepoOrThrowAsync 和 Guid 锁；逐项迁移 [执行](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.Execution.cs)、[工作区](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.Workspace.cs)、[推送预览](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.PushPreview.cs)、文本编辑和控制台 | 不同入口对同一实体互斥，关联工作树共享操作按同一顺序锁定，过期目标无法提交 |
| 01-4 存储与契约 | 分离收藏和凭据，切换 EF 与启动 SQL、路由、SDK、模块代理和权限封装 | 新库无需 git_repositories。写入收藏失败仍可打开。旧 GUID 和旧接口不再被接受 |
| 01-5 真实客户端 | 项目选择、文件树、命令、标签、重连、三语提示、安装声明和应用测试 | 从正式应用包直接打开不调用登记，跨窗口刷新不串用，Git 与普通文件模式可明确区分 |
| 01-6 集成与交接 | 运行下一节矩阵、原有回归及受影响模块恢复测试，更新[Git 应用说明](../applications/RelaxKonOS.GitClient.md)、[编辑器规格](../applications/RelaxKonOS.GitEditor.Specification.md)和[进度](../applications/RelaxKonOS.GitEditor.Progress.md) | 适用分支逐项通过，形成 B06 可复用证据。未满足条件时不放行 |

01-2 至 01-5 是同一破坏性升级的内部开发顺序。共享接口、调用方、测试替身和示例同一变更交付，不能单独上线依赖未切换的半套协议。

## 7. 测试与验收

### 7.1 环境与样本

可先在仓库根运行 `python -I -B Tests/Stateless/git_worktree_samples.py -v` 准备并自检[隔离样本](../../Tests/Stateless/git_worktree_samples.py)。需要支持 switch、worktree 和 rev-parse --path-format 的 Git。脚本在独立临时目录创建私有 HOME 和仅本地文件协议的测试远端，不向项目仓库写入引用，不推送。每次完成后清理样本。后续集成测试可在新建的临时目录中构造 NativeSamples，使用 snapshot 对比调用前后的原生状态。快照只在内存保留，比较内容摘要、文件实体、大小、模式与修改时间，忽略读取本身可能改变的访问时间。快照不证明 ACL 未发生变化。

这些检查提供 01-T03 至 01-T05、01-T07、01-T09、01-T10、01-T12 的部分输入和对照。旧登记数据、有效身份、拒读、链接、跨进程并发以及正式包和服务调用仍须在相应验收环境独立验证。

沿用 [P1-01](RelaxKonOS.StatelessApplications.P1-01.md) 和 P1-07 的 E0–E4、EF。Linux 系统模式重点覆盖服务账号不能遍历但有效用户能打开的私有目录，用户模式覆盖本地身份直接执行，Windows 核对大小写规则、目录链接、驱动器和账户边界。E5 纯 SSH 只核实不误启 Server Git 能力。每条记录标注实际后端、版本、包摘要和适用性。

在隔离目录生成合成样本：普通非仓库、未提交仓库、两个提交的主工作树、关联工作树、detached HEAD、嵌套仓库、子模块、裸仓库、损坏元数据、受限目录、同名替换目录。文件覆盖空格、中文、未暂存、已暂存、冲突和编码边界。用专用测试远端验证同步，禁止向真实项目推送。

### 7.2 验收矩阵

| 编号与 P2 对照 | 操作 | 必须满足 |
| --- | --- | --- |
| 01-T01 · G01 | 新库、无收藏，从正式包打开已有仓库及其子目录 | 规范根一致，打开、状态、历史不写收藏，不依赖旧行，不创建专属目录 |
| 01-T02 · G01/G06 | 收藏、重复收藏、取消收藏、重开、收藏查询异常 | 判重符合当前用户范围。活动工作树不失效，原生文件和凭据未被删除，列表异常不阻断打开 |
| 01-T03 · G02 | 主工作树与两个关联工作树分别打开，另测嵌套和子模块 | 工作树根、HEAD 与索引各自准确，共享元数据操作互斥，无越界自动发现 |
| 01-T04 · G02 | 普通目录、未出生分支、detached、裸仓库、Git 缺失、坏配置 | 状态分别表达。仅明确非仓库且用户确认后调用 init；失败不登记、不重试初始化 |
| 01-T05 · G03 | 私有 HOME、拒读目录、外部 git-dir、越界链接、工作树同路径替换 | 使用有效主体而非 Server 账号。无法确认授权或实体变化时拒绝写入，错误不披露隐藏根 |
| 01-T06 · G03 | H1/A 的引用用于 H2/B，原主体注销、权限收缩、重启及模块重载 | 不跨主体复用，不以旧 GUID 回查。合法用户可重新解析，失效后旧请求不能发布或自动重放 |
| 01-T07 · G04 | 只读打开、刷新、分页及取消各两次，与无操作窗口比较 | HEAD、refs、索引、配置、工作树内容及权限无变化，无收藏新增、凭据调用、后台构建或联网 |
| 01-T08 · G04 | 指定搜索根，注入超时、权限缺口、分页和目录循环 | 结果完整度准确，预算耗尽可解释。用户未选择的根不扫描，无跨主体续页 |
| 01-T09 · G05 | 两窗口分别从目录和收藏打开同一目标，阻塞首个写操作后提交第二个，再对关联工作树修改共享引用 | 锁按物理身份协调，第二请求等待后重新检查或明确忙碌。无同时修改、锁泄漏或旧确认生效 |
| 01-T10 · G05 | 外部切换分支、暂存另一文件或更改冲突阶段，再提交原意图 | 过期操作被拒，原生变更保留。不会提交新增暂存内容或覆盖新的冲突解决结果 |
| 01-T11 · G05 | 项目编辑器与记事本交叉修改，提交后断连，再换工作树 | 文件冲突保留草稿。未确认提交不重复发送，迟到结果不改变新标签或控制台 |
| 01-T12 · G06 | 移除测试凭据、变更远端或上游，重用旧推送预览 | 本地操作仍可用。旧远端确认失效，缺凭据需重新授权，无非预期推送 |
| 01-T13 · G06 | 构建历史缺失、普通用户尝试访问构建或部署、模块停用时有任务 | 工作树读与构建历史解耦，原构建授权与后台任务保护不回退，不将收藏 ID 当作制品来源 |
| 01-T14 · X01/X06 | 原库副本、独立新库和保留业务数据的隔离重装后分别重新认证与选目录 | 相同授权条件下原生事实一致。无旧授权继承。未引入平台数据根之外的新强制状态 |
| 01-T15 · X02–X05 | 旧应用包与新模块不匹配、只读应用、工作树失效、锁超时及模块健康恢复 | 契约不匹配明确拒绝，权限失败无副作用。恢复后真实 Git 请求、Core 和无关模块均可用 |

### 7.3 测试落点与放行

- [GitRegistrationChecks](../../Tests/Server/RelaxKonOS.Server.Tests/GitRegistrationChecks.cs)改为工作树解析和收藏独立测试，保留原有效用户、凭据与重启场景。[GitConflictChecks](../../Tests/Server/RelaxKonOS.Server.Tests/GitConflictChecks.cs)当前还会调用登记检查；同步更新该调用和 [GitPushPreviewChecks](../../Tests/Server/RelaxKonOS.Server.Tests/GitPushPreviewChecks.cs) 的服务构造。现有 [Server 测试入口](../../Tests/Server/RelaxKonOS.Server.Tests/Program.cs#L865) 的 --git-conflicts-only 与 --push-preview-only 分次执行。新增用例须注册进实际运行器。
- 桌面覆盖 [ProjectEditorChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ProjectEditorChecks.cs)、[GitDockChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/GitDockChecks.cs)、[正式应用包检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/OfficialRoappChecks.cs)及真实激活流程。故障注入分别计数原生 Git 读取、写入、收藏、凭据、网络与构建调用。
- 核查 [ServerModules 入口](../../Tests/ServerModules/Program.cs)、[联合部署](../../Tests/ServerModules/JointDeploymentAcceptance.GitAndTunnels.cs)、[模块恢复](../../Tests/ServerModules/ModuleRecoveryHostChecks.cs)和[性能探针](../../Tests/Performance/HostProbe/Program.cs)中的旧路由与 DTO。以应用实际打开和状态读取作为业务探测，不能只看健康端点或收藏列表。
- 每条证据登记候选提交、环境、主体代号、执行后端、输入样本、期望与实际、原生变化摘要和恢复情况。不得附加真实路径、未脱敏远端、令牌或仓库正文。模拟、实机、阻塞、未执行与不适用分别说明。
- 全部适用的 15 项专项、P2 公共 X01–X06 及 G01–G06 原始要求通过后，交付 B06 可复用的目标解析、权限裁剪、稳定锁、修订冲突和只读验证夹具。Git 的引用不能直接当作 Nginx 配置节点身份。任何登记强依赖、误初始化、跨用户访问、凭据泄露、并发覆盖或原功能回退均阻止放行。

**当前判定：仅完成设计。P1 准入、P2-01 实现及上述验收均待完成。**
