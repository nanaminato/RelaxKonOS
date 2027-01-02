# RelaxKonOS GitClient 模块设计

工作区观察端可读取引擎、收藏与工作树，发现目录、解析路径和导出补丁也允许观察端以 POST 请求。工作树变更、收藏增删、凭据账户的读取与变更都要求当前工作区控制权。服务端依据令牌角色和当前登录在工作区的实际权限共同判定。收藏与凭据在 SQLite 提交前复核，失败回滚。本机命令已执行时应重新读回。见[控制权交接验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#git-workspace-1132)。

引擎探测、凭据账号操作、工作树读取、目录搜索、路径解析、收藏操作和补丁导出在进入处理器和返回结果前均核对同一观察范围。范围包含宿主、用户、工作区、设备、登录、应用与有效执行身份。范围失效返回 403 并丢弃已读结果，响应禁用缓存。目录搜索在扫描期间也要保持列目录权限。工作树引用只在原范围内有效。

工作树写操作在入口和响应前核验文件写入权限，克隆、初始化和增删链接工作树核验文件管理权限。经过宿主写锁的操作取得锁后再次检查权限和原观察范围。工作树请求在启动本机 Git 命令、向 Helper 派发命令和执行文件操作前重复核对。请求中一旦观察到撤权，恢复权限也不能继续该请求。宿主只接受显式接收仓库宿主的[当前执行模块入口](../architecture/RelaxKonOS.ServerModulePackage.Format.md)，旧包需重新构建。见[逐次授权和入口验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#git-entry-1120)。已派发的命令可能在权限失效前完成，收到 403 或引用失效的 404 后应重新解析并读取原生状态，不能自动重放。工作树引用路由在返回操作结果前复查根目录、管理目录和公共目录身份。[写入与控制台验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#git-write-scope) · [LinuxUser 安装包双登录与构建卸载](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#linux-user-1012)

桌面 Git SDK 在读取时订阅连接失效。即使旧地址在响应前恢复，也取消本次读取。请求绑定登录、设备、用户、工作区、服务和地址，管理请求要求控制权。返回时复核应用权限版本。Git 的非 GET 请求遇到 401 不自动重发，禁用自动重定向，请求正文不进入网络诊断。详见[工作树授权验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#git-response-scope)。

> P2-01 已将登记和工作树操作分离。打开、克隆和切换项目不会创建收藏。既有登记行保留在原库，不自动读取或导入。升级前请独立保存旧数据库和保护密钥，按需导出名称和路径。新库只建收藏表，不建 Git 登记表。

相对 API 前缀，GET /git/favorites 读取当前登录用户的偏好，POST /git/favorites 通过请求体 worktreeRef 和 displayName 显式收藏。DELETE /git/favorites/{favoriteId}?revision=... 缺版本返回 428，格式错误返回 400，未匹配返回 409，删除成功返回 204。SDK 列表要求 Git 读取权限，写入要求同时具备 Git 管理权限。服务端要求实时登录、文件读取范围及主体隔离。

选择器仅在用户主动选定搜索目录时调用 DiscoverWorktreesAsync。请求体 roots 限 1 至 4 个绝对路径，maxDepth 为 0 至 3，续页提交相同参数与 cursor。服务端按有效用户身份检查目录，每页最多 50 项、1,000 次目录处理或 5 秒。GitDiscoveryPage 包含 observation 与 nextCursor。候选不携带授权引用。结果不完整时显示提示，取消搜索清空候选。单次搜索最多记录 4,096 个不同工作树，单目录最多枚举 65,536 项。达到硬上限时报告不完整，可缩小范围重新搜索。游标仅在当前服务进程和原登录作用域有效，单次使用，两分钟过期，每会话最多保留 4 个，全局 64 个。

暂存、提交和还原要求在确认前从同一份 GitStatusDto 调用 Review(paths)，将结果放入请求体 expected。该对象包含 statusRevision 和与 paths 同序的 contentRevisions。只提交索引时 paths 和 contentRevisions 均为空。服务端在写锁内重新读取状态和选中路径的原始字节。缺前提返回 428，格式错误返回 400，修订变化返回 409。冲突后刷新列表，保留草稿，由用户重新确认。按字面路径执行，不能用目录或通配符批量选择未评审的文件。

变更行的 contentRevision 为小写 SHA-256 或 absent。链接、非普通文件、超过 128 MiB 的文件及无法核验的条目缺少内容修订，不能按该路径暂存、还原或提交。取消暂存只核对索引状态。只读状态检查会分批读取变更文件，成本随变更字节数上升。外部进程不受宿主锁控制，复核与 Git 命令之间仍有竞争窗口。

远端配置通过 GET /git/worktrees/{worktreeRef}/remotes 返回 GitRemoteSnapshot，包含 configVersion 与 items。读取列表前后两次配置摘要必须一致。新增、修改和删除分别用 POST remotes、PUT remotes/{name} 和 DELETE remotes/{name}，查询参数 expectedConfigVersion 必须来自打开编辑或确认对话框前的列表。服务端在共同仓库锁内复核，缺失 428，非法 400，版本变化 409。客户端重新加载后由用户决定是否再次编辑。配置摘要覆盖有效 Git 配置，其他配置变化也可能触发刷新。多条 Git 命令按序执行，后续命令失败时应核对真实配置。

抓取时锁内重查配置摘要，拉取时锁内重查完整工作区摘要。workspaceRevision 包含 statusRevision、有效配置版本、引用名称与对象及符号目标、变更文件路径与内容修订。引用输出大于 4 MiB 或无法核验任一变更文件时，完整工作区修订不可用。缺失修订 428，格式错误 400，已变化 409。提供凭据后仅对同一项目和同一版本重试，切换项目后丢弃。拉取前本机无法预知远端将返回的新提交，原生 Git 负责同步和冲突检测。

分支创建、删除、改名、跟踪设置、检出、合并、还原提交、重置、创建标签、变基、拣选、暂存栈操作和应用补丁统一要求查询参数 expectedRevision。其值取自确认前的 GitStatusDto.workspaceRevision。SDK 在取消令牌前传入该版本。服务端取得共同仓库与工作树锁后重新读取状态，缺版本返回 428，格式错误返回 400，版本变化返回 409 并要求重新评审。补丁文件位于工作树外时，其内容不在该摘要内。

> server.git 2.3。POST /git/worktrees/resolve 在正文中传入绝对路径。GET /git/worktrees/{worktreeRef} 和对应子路由按当前会话重新核验工作树。工作树引用仅供当前登录使用，不写入最近项目或收藏。Server、Git 模块、Helper、SDK 和应用包必须配套更新。

> 2026-12-15 · P2-01 执行环境。仓库服务直接执行和 Windows、Linux Helper 启动 Git 前清除继承的 GIT_* 变量，随后按策略配置进程和本次凭据。status、rev-parse 等检查关闭可选锁、按需拉取、文件监视器与凭据助手。显式写操作仍使用 Git 必需的锁。部署此变化需同步更新执行模块、共享协议程序集和 Helper。该策略不能单独保证任意仓库配置下零写入或零联网，工作树身份、授权与登记解耦仍在实施。

> 2026-11-03 内存边界：Git 仓库、CLI 与构建实现已迁到 `ServerModules/RelaxKonOS.ServerModule.Git/`，由原 `relaxkonos.git` 运行时按代次加载/释放；台账格式、权限、静态路由和后台租约沿用当前契约。Host 通过窄端口持有元数据存储、当前身份、Helper 和冲突文件访问，仓库业务代码不再引用 EF/Server 实现。真实仓库与执行 DLL 的循环回收已验证，未宣称生产内存收益或真实 BuildKit 生命周期已验收。发布必须包含 `Modules/Git/RelaxKonOS.ServerModule.Git.dll` 及共享契约，缺失时调用明确失败；详见[边界实施记录](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

> **模块归属（2026-10-28）**：Git 客户端与源码构建归官方模块 `relaxkonos.git`，默认启用。设置 `Modules:Git:Enabled=false` 并重启后，`IGitRepositoryService`、`GitBuildService`、`/api/v1.0/git/*`（含 workspace/build 路由）与 `server.git` 能力一并消失，桌面项目编辑器因缺少该能力在启动前被拒绝。部署域通过 `IDeploymentImageBuildSource` 端口询问某次源码构建能否作为镜像来源，因此禁用 Git 时部署返回 `application-deployment.git_build_unavailable`(503)，不会误报「找不到镜像」，也不会改用归档来源。该开关不删除服务器上的仓库、构建账本或项目文件；详见[模块设计实施记录](../architecture/RelaxKonOS.ModulesAndExtensions.Design.md#git-模块与部署端口拆分2026-10-28)。

> `relaxkonos.git` 的桌面入口为项目编辑器。文件树、草稿保护和条件保存见[项目编辑器规范](RelaxKonOS.GitEditor.Specification.md)。

> 内置项目编辑器：参考 IDEA 的项目工具窗口与 MyGit 的变更审阅流程，每个项目拥有独立窗口。文件编辑经 Files API，仓库选择、分支切换、提交、拉取（含冲突解决）、推送、历史和 Revert 等经 Git REST API；服务端以有效宿主身份执行，复用宿主权限。
>
> - 架构原则见 [`RelaxKonOS.Architecture.md`](../architecture/RelaxKonOS.Architecture.md)
> - 项目当前状态见 [`RelaxKonOS.md`](../README.md)（§6 内置应用）
> - 内置应用开发约束见 [`RelaxKonOS.BuiltInApplication.Conventions.md`](../development/RelaxKonOS.BuiltInApplication.Conventions.md)
> - 桌面外壳与窗口管理见 [`RelaxKonOS.Desktop.md`](../desktop/RelaxKonOS.Desktop.md)
> - 登录与身份认证见 [`RelaxKonOS.Authentication.md`](../platform/RelaxKonOS.Authentication.md)（GitClient 复用 `IAuthSession` JWT）
> - 通信协议契约见 [`RelaxKonOS.Protocol.md`](../architecture/RelaxKonOS.Protocol.md)（§Git DTO 与路由）
> - 安全设计见 [`RelaxKonOS.Security.md`](../platform/RelaxKonOS.Security.md)（§不存储凭据 / 危险操作确认）
> - 服务端持久化见[存储说明](../platform/RelaxKonOS.Storage.md)，收藏、受保护凭据和构建记录各自管理。

---

## 1. 定位

路径解析和 Git 操作在有效系统身份下执行。System 模式通过用户执行助手访问当前登录账号的目录，User 模式使用进程身份。目录不可访问时拒绝打开，不扩大范围。

探测使用调用主体的执行身份，通过固定 Git 查询读取顶层、管理目录、公共目录和 HEAD。子目录可定位到顶层，关联工作树保留独立管理目录。探测本身不登记仓库。裸仓库、引用损坏与无法验证的目录均阻止初始化。Problem 使用固定问题码，客户端不解析 stderr。普通目录须通过 Git 状态与配置查询、有效身份下的路径实体及祖先仓库标记检查。遇到不可访问或不确定的目录拒绝签发初始化修订，最多检查 128 层。打开普通目录保持文件模式。

显式初始化时，由 SDK 管理权限、服务端文件管理策略和当前登录约束请求。先解析目录，在确认后提交 POST /git/init，正文含 path 与 expectedDirectoryRevision。修订绑定当前宿主、登录范围和目录链。缺失返回 428，格式错误返回 400，目标变化或忙碌返回 409。获取目录锁后再核对目录、祖先和 Git 结果。成功后重新解析，既不登记也不收藏。外部进程不受宿主锁约束，最后一次检查与 Git 执行之间仍有竞争窗口。

GitClient 是项目编辑器的 Git 领域模块；项目壳与共享文件编辑组件一起提供编辑、审阅、提交的连续工作流。

- **架构归属**：§6.2 Remote Service Application —— UI 完全在 Client 本地渲染；仓库状态、提交历史、分支列表与变更结果**数据来源在 Server 端通过 `git` 实时采集**（不持久化运行时状态，每次请求都是当下快照）。
- **复用宿主 OS 权限**：Server 的 Git 操作使用有效身份执行；System/Helper 模式以登录账号绑定的宿主身份执行，User 模式使用当前进程身份。SSH 使用宿主 Git/SSH agent；HTTPS 的交互与保存范围见下述凭据说明。
- **凭据边界**：不管理 SSH 私钥。现有 HTTPS 推送与本轮克隆可由用户输入凭据，经短期 askpass 传给子进程；只有用户选择保存时，才按用户和远程主机通过 Data Protection 加密存储。System Mode 下凭据随 `GitExecute` 请求的 `gitCredentials` 交给 Helper，由其在完成身份降权后生成一次性 askpass 脚本（用户执行协议 `1.18`，Server 与 Helper 必须同版本部署）；Windows Helper 使用受限 S4U primary token 和 `CreateProcessAsUserW` 执行同一 `GitExecute` 合约。

用户执行协议 1.13 为工作树文本提供 GitTextRead 与 GitTextWrite。Server 与 Helper 同步部署。两种请求均绑定根目录实体和相对路径，目标须为已存在的单链接普通文件。读取后复查会话与目标。写入需要文件写权限及原始字节版本，先获取公共目录和工作树锁再复查。缺失版本返回 428，版本不一致返回 409。原地写入不保证崩溃原子性，外部程序也不一定遵守平台锁。

用户执行协议 1.12 新增仅接受目录路径的 `GitDirectoryIdentity`。本机和 Helper 在有效用户身份下读取 Windows 卷与文件 ID 或 Linux 设备号与 inode。拒绝路径中的链接与非目录。结果仅用于宿主内的实体比较，不能授予访问权，也不保证后续 Git 进程打开路径期间未发生替换。
- **跨平台抽象**：与 `IIdentityProvider` / `ISystemMetricsProvider` 同模式——`IGitRepositoryService` 接口 + 平台无关的 `LocalGitRepositoryService`（`git` CLI 在 Windows/Linux 行为一致），仅在探测 `git` 可执行文件路径与 shell 启动环境时按宿主 OS 处理。平台差异封装在服务之后，Server 端单一代码库跨 Ubuntu + Windows Server。

**核心功能（MVP 范围）**：

| 功能 | 能力 | 数据源 |
|------|------|--------|
| 主动搜索 | 选定目录后按页发现候选，打开时重新解析 | `POST /api/v1.0/git/worktrees/discover` |
| 仓库选择 | 打开目录或从收藏重新解析 | `POST /api/v1.0/git/worktrees/resolve` |
| 工作区状态 | 已暂存/未暂存/未跟踪/冲突文件清单 + 当前分支 + upstream 落后/领先计数 | `GET /api/v1.0/git/worktrees/{worktreeRef}/status` |
| 分支管理 | 本地+远程分支列表、切换(checkout)、新建、删除 | `GET/POST/DELETE /api/v1.0/git/worktrees/{worktreeRef}/branches` |
| 提交 | 对请求路径暂存并使用 `git commit --only` 提交，不附带其他已暂存文件 | `POST /api/v1.0/git/worktrees/{worktreeRef}/commit` |
| 拉取 | 当前分支 fetch+merge/fetch+rebase；未检出分支可仅安全快进更新 | `POST /api/v1.0/git/worktrees/{worktreeRef}/pull` |
| 推送 | 推送当前或指定本地分支到指定 remote/分支，无需 checkout；目标分支不存在时由推送创建 | `POST /api/v1.0/git/worktrees/{worktreeRef}/push` |
| 推送预览 | 待推送提交与文件；目标分支尚未存在于远端时同样可算出（用于推送对话框） | `GET /api/v1.0/git/worktrees/{worktreeRef}/push/preview` |
| 提交历史 | log 列表（hash/作者/时间/消息）+ 单提交详情 | `GET /api/v1.0/git/worktrees/{worktreeRef}/log` |
| Revert | 反向提交指定 commit | `POST /api/v1.0/git/worktrees/{worktreeRef}/revert` |
| Diff | 单文件 diff（工作区/已暂存/某提交） | `GET /api/v1.0/git/worktrees/{worktreeRef}/diff` |
| 冲突解决 | 三栏编辑、逐块选择、逐文件暂存与独立继续/中止 | `POST /api/v1.0/git/worktrees/{worktreeRef}/resolve` |

**尚未支持**：交互式 rebase 编辑、submodule 深度管理、标签删除/注释标签、远程分支删除、PR 的应用内审阅/创建、跨重启最近记录。普通 rebase、cherry-pick、stash、轻量标签列表/创建、工作树、补丁导出/应用及托管平台浏览器链接已接入，见末尾当前实现说明。

---

## 2. 嵌入方式

`GitClientWorkspace` 作为 `UserControl` 嵌入 `RemoteWindow`；中央编辑器持续存在，侧边与底部工具区独立切换：

```text
GitPackageApp (IExternalRemoteApplication)
    |
    AppContext.ShowWindow("项目编辑器", view, bounds=1180x760)
    |
    WindowManager.Create → RemoteWindow
    |
    GitClientWorkspace (UserControl)
        ├── 项目与分支标题栏、文件/Git 工具栏
        ├── Project / Commit 工具区 + 持续存在的多标签 CodeEditorView
        └── 可收起的 Git 工具区（日志 / 分支 / 远程 / 概览）
```

`GitPackageApp.ActivateAsync` 从应用 SDK 取得受权限和会话约束的 Git、文件、语言及窗口能力。项目编辑协调器通过 `IEditorWorkspaceFiles` 访问文件。每个窗口负责自己的项目和编辑会话，窗口关闭后释放协调器、编辑资源和刷新计时器。

---

### 日志页交互

- 双击左侧「本地分支」中的分支名称，将日志历史的分支下拉框同步设为该分支，并通过同一筛选流程加载提交。保留搜索、作者、日期与路径条件；不执行 checkout，不修改当前工作区分支。
- 单击仅选择分支；分组与远程分支双击不触发此本地分支快捷操作。检出仍由分支右键菜单执行。
- 筛选工具栏按可用宽度折叠：日期、作者、分支、路径依次把放不下的条件移入「更多筛选」浮层，搜索框优先保留并在必要时收窄，工具条不出现横向滚动。被折叠且已生效的条件在浮层入口显示强调点；所有条件仍可访问。提交行分两层显示主题与短 SHA、作者、日期，悬停可查看完整主题与时间；无匹配记录时显示提示。
- 日志页仅展示真实提交信息，不使用固定 HEAD/master/origin/master 徽章标记提交。

## 3. 协议契约（`Shared/RelaxKonOS.Protocol/Git/`）

沿用 Protocol 约定（`sealed record` + `[property: JsonPropertyName]`，零 PackageReference）。

### 3.1 路由（`GitApiRoutes.cs`）

路径含 `/api/v1.0` 前缀，Server 注册路由与 Client 拼接 URL 共用：

```text
Favorites          = /api/v1.0/git/favorites                         (GET, POST)
Worktree           = /api/v1.0/git/worktrees/{worktreeRef}         (GET)
Status             = /api/v1.0/git/worktrees/{worktreeRef}/status            (GET)         # 工作区状态
Branches           = /api/v1.0/git/worktrees/{worktreeRef}/branches          (GET, POST)   # 列表 / 新建
BranchByName       = /api/v1.0/git/worktrees/{worktreeRef}/branches/{name}  (DELETE)      # 删除
Checkout           = /api/v1.0/git/worktrees/{worktreeRef}/checkout          (POST)        # 切换分支
Commit             = /api/v1.0/git/worktrees/{worktreeRef}/commit            (POST)        # 提交
Pull               = /api/v1.0/git/worktrees/{worktreeRef}/pull              (POST)        # 拉取
Push               = /api/v1.0/git/worktrees/{worktreeRef}/push              (POST)        # 推送
PushPreview        = /api/v1.0/git/worktrees/{worktreeRef}/push/preview      (GET)         # ?localBranch=&remote=&remoteBranch= 待推送提交
Log                = /api/v1.0/git/worktrees/{worktreeRef}/log              (GET)         # 历史
Diff               = /api/v1.0/git/worktrees/{worktreeRef}/diff             (GET)         # 文件 diff
Revert             = /api/v1.0/git/worktrees/{worktreeRef}/revert            (POST)        # 反向提交
Conflicts          = /api/v1.0/git/worktrees/{worktreeRef}/conflicts         (GET)         # 操作状态和冲突路径
Conflict           = /api/v1.0/git/worktrees/{worktreeRef}/conflicts/file    (GET)         # ?path= 单文件版本
ConflictOperation  = /api/v1.0/git/worktrees/{worktreeRef}/conflicts/operation (POST)       # continue / abort
Resolve            = /api/v1.0/git/worktrees/{worktreeRef}/resolve           (POST)        # 标记冲突已解决
Fetch              = /api/v1.0/git/worktrees/{worktreeRef}/fetch             (POST)        # 仅抓取
```

### 3.2 DTO

| DTO | 字段 | 说明 |
|-----|------|------|
| `GitWorktreeSnapshot` | WorktreeRef / RootPath / DisplayName / HeadKind / Branch / HeadObjectId / Upstream / ConfigVersion / Revision / Actions | 当前工作树 |
| `GitFavoriteDto` | FavoriteId / DisplayName / PathHint / Revision | 私有收藏 |
| `GitStatusDto` | StatusRevision / WorkspaceRevision / Branch / Upstream? / Ahead / Behind / Staged / Unstaged / Untracked / Conflicts | 工作区状态聚合 |
| `GitFileChangeDto` | Path / OldPath? / Status (Modified/Added/Deleted/Renamed/Copied/Untracked/Conflicted) / Staged (bool) | 单文件变更项 |
| `GitBranchDto` | Name / IsRemote (bool) / IsCurrent (bool) / IsDefault (bool) / Tracking? / Ahead / Behind | 分支项 |
| `GitCommitDto` | Sha / ShortSha / Author / AuthorEmail / AuthorDate / Committer? / Subject / Body? | 提交项 |
| `GitCommitDetailDto` | Sha / Author / Date / Subject / Body / Parents / ChangedFiles | 单提交详情 |
| `GitDiffDto` | Path / OldPath? / Patch / Additions / Deletions / Binary (bool) | 单文件 diff 文本与统计 |
| `GitOperationResult` | Success / Operation / Conflicts (list of path) / Message? / RequiresCredentials (bool) / CredentialHost? | 操作结果（pull/push/merge/revert 通用） |
| `GitConflictFileDto` | Path / Status / OursVersion? / TheirsVersion? | 冲突文件项 |
| `AddGitFavoriteRequest` | WorktreeRef / DisplayName | 显式收藏 |
| `GitCommitRequest` | Expected / Message / Paths (要暂存的文件) / Amend (bool) | 提交请求 |
| `GitBranchCreateRequest` | Name / StartPoint? / Track (bool) | 新建分支 |
| `GitPullRequest` | ExpectedRevision / Strategy (Merge/Rebase) / Remote? / Refspec? / Branch? / Credentials? | 拉取策略；`Branch` 指定未检出的本地分支时，服务端 fetch 后仅允许快进该 ref |
| `GitPushRequest` | ExpectedRevision / Credentials? / LocalBranch? / Remote? / RemoteBranch? | 推送选项；显式 refspec 支持在 HEAD 位于 a 时推送 b |
| `GitCheckoutRequest` | Branch / CreateIfMissing (bool) | 切换请求 |
| `GitRevertRequest` | Sha / NoCommit (bool) | 反向提交请求 |
| `GitResolveRequest` | Paths / ContinueMerge (bool) | 标记冲突已解决 |

`Status` 枚举用稳定字符串（与 Firewall/Process 的 `Status` 同风格），不传本地化文案。

---

## 4. 服务端

同一台主机上参与协作的 Core 进程之间，Git 新构建与 Docker 的原生变更评审提交、Compose 评审发布、项目操作、应用部署和模板安装互斥。构建在核对已有回执后、写入排队记录前申请执行权。冲突返回 HTTP 409 `git-build.busy`，不占用请求键。执行权一直保留到构建任务退出，包含取消后的镜像清理。查询和同键重取原回执不触发第二次构建。

Core 无法仅凭套接字路径证明两个入口背后是不同引擎，因此私有路径也参与互斥。Windows 用全局命名互斥体。Linux 在同一网络命名空间内使用抽象 Unix 套接字，并通过共享的 `/dev/shm` 协调不同网络命名空间的写入。两项检查都通过才派发。外部 CLI、网络和共享内存目录都隔离的 Core、未接入的入口和进程崩溃后仍在运行的原生任务需要另行核实。

Linux 要求 `/dev/shm` 归 root 所有并设有粘滞位。每个有效 UID 在其中保留两个权限为 0555 的只读空目录，分别为 `RelaxKonOS.LocalEngineWrites.<UID>` 和同名追加 `.native` 的目录。首次创建时，先在带随机后缀的隐藏目录上设置并核对权限，再以禁止覆盖的改名操作发布。发布前中断留下的隐藏目录不参与互斥。Core 对自己的主目录取得非阻塞独占锁，先检查所有其他 UID 的主目录，再对包括自身 UID 在内的所有 `.native` 目录尝试非阻塞独占锁。目录不存放 PID、凭据、任务或回执。进程退出时内核释放锁，保留空目录供后续复用。入口是链接、权限或归属异常、目录不可访问时拒绝写入。Core 或子命令运行期间不得移除或替换这些目录。

Linux 的 Git 执行模块通过 `GitExecutionContext.NativeWriteDirectory` 接收 Core 提供的子命令锁目录。执行 `buildx build` 和失败清理的 `image rm` 时，要求系统提供支持 `--no-fork` 的 `/usr/bin/flock` 和 `/bin/sh`。子进程取得共享锁后通知 Core，收到放行信号才用 `exec` 启动 Docker。固定脚本通过位置参数原样传递命令参数。锁不可用、握手失败或放行前管道关闭时不会执行 Docker。构建凭据仍通过进程环境传递。

Core 被强制终止后，只要 Docker CLI 仍持有该描述符，看到同一 `/dev/shm` 的新 Core 就会拒绝 Git 构建和 Docker 写入。CLI 退出后，即使执行权恢复，也不能断言 BuildKit 后台工作已经结束。原账本中的不确定派发仍要求核实，不能删除历史或换键重发。

### 4.1 跨平台抽象（`RelaxKonOS.Server.Git/`）

与 `IIdentityProvider` / `ISystemMetricsProvider` 同模式——接口 + 单一 CLI 实现（`git` 在 Windows/Linux 行为一致，平台差异仅在可执行文件探测与启动环境）：

```text
IGitRepositoryService (接口)
    │
    └── LocalGitRepositoryService (Singleton, 依赖 IHostGitCli)
          ├── 工作树引用：宿主内存，绑定登录范围和目录实体
          ├── 所有 git 操作：捕获 stdout/stderr + exit code → GitOperationResult
          ├── 目标校验：有效身份下核对工作树、管理目录与公共目录
          └── 凭据：SSH/宿主助手；HTTPS 使用现有受保护 askpass 流程（Helper 限制见正文）
```

`IHostGitCli` 仅负责解析 `git` 可执行路径（Linux 用 `which git` / 常见路径 `/usr/bin/git`；Windows 用 `where git` / PATH 探测），**不**硬编码盘符或注册表。命令参数以**结构化数组**传递（`ArgumentBuilder`），不拼接 shell 字符串（符合约束 §4 路径与命令规则）。

**注册与寿命**：`Startup/Modules/GitModule.cs` 在根容器注册 `IGitRepositoryService` / `IGitBuildService` 的租约代理，具体 `IHostGitCli`、仓库服务和构建服务由 `GitModuleRuntime` 的私有容器按需创建。不同运行时代次通过宿主共享仓库写锁。业务调用和持续工作结束后才允许释放对象，下次请求创建新代次。根容器不能直接注册这些具体实现为常驻单例，否则会绕过驻留边界。

源码构建在写入队列记录前取得当前代次的独立后台租约。HTTP 返回或断连不取消已受理构建，重复幂等键返回原记录，不创建第二个工作租约。租约持续到终态台账、操作自有镜像清理及命令进程收尾完成；宿主停止通过独立令牌触发中断并等待清理，记录 interrupted，与用户显式取消区分。台账无法读取时 CanUnload 阻止释放；终态持久化或进程收尾无法确认时保留恢复阻止，不能靠重新加载实例伪装干净。

命令执行器在取消或输出处理失败后先终止并等待 CLI 子进程退出，再向调用方返回。Linux 私有 BuildKit 已验证真实构建、取消后的操作标签清理及 Server 进程中断后的原回执。模块停用预览、提交重检及禁用启动只读检查同一台账。queued、running、派发或进程清理结果未知的 interrupted 以及损坏台账均阻止停用。清理租约持续到实际收尾结束。只读检查保持原记录，未收尾记录通过模块目录显示。台账读取和写入上限为 32 MiB，重复字段和未知状态均拒绝。见 [BuildKit 联合证据](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

### 4.2 `git` 调用与 porcelain 输出

所有读取用 `git` 的 machine-readable porcelain 格式，不解析人类文案：

| 操作 | git 命令（结构化参数） | 解析 |
|------|------------------------|------|
| status | `git status --porcelain=v2 --branch` | 解析 `# branch.head` / `# branch.ab` / `1/2 <xy> ... <path>` |
| 分支列表 | `git for-each-ref --format='%(refname:short)\t%(upstream:short)\t%(upstream:track)' refs/heads refs/remotes` | 按制表符切分 |
| log | `git log --pretty=format:'%H%x00%h%x00%an%x00%ae%x00%aI%x00%s%x00%b%x00' --date=iso-strict -n 200` | 按 NUL 切分 |
| diff | 工作区：`git diff --no-color [--cached] -- <path>`；提交：`git show --format= --no-color <ref> -- <path>`；未跟踪：`git diff --no-index -- /dev/null <path>` | 原始 patch 文本 + `--stat` 计数；`ref` 始终表示该提交相对父提交（根提交相对空树） |
| 当前分支 | `git rev-parse --abbrev-ref HEAD` / detached 用 `git rev-parse --short HEAD` | |
| ahead/behind | `git rev-list --left-right --count <upstream>...HEAD` | `left\tRight` |
| 推送预览 | `git rev-list --count <local> --not <目标引用>`；目标引用不存在时 `<local> --not --remotes=<remote>` | 目标 ref 缺失 ≠ 没有待推送提交；推送用显式 refspec，会创建该分支 |

**写操作**（commit/checkout/pull/push/revert/merge）：捕获 exit code + stderr + 是否进入冲突状态（`git status --porcelain=v2` 含 `u` 行 = 冲突）。

推送确认必须带预览的 revision，字段名 expectedRevision。摘要绑定工作树身份、本地提交、分支、目标远端、目标分支、有效配置与本机的远端跟踪引用。未出生分支的 revision 为空，不允许确认。提交前在锁内复核，配置或引用改变返回 409，需重新预览。凭据确认沿用同一版本。推送用已核验对象 ID 作为 refspec 的源，不使用强制推送。预览不会联系远端，无法证明服务器端实际分支未变化。网络回执丢失时应先重新核验远端。

**推送预览的基线**（`GET .../push/preview` → `GitPushPreviewDto`）：先按 `branch.<name>.pushRemote`/`.remote`/唯一 remote/`origin` 解析目标 remote，再按 `branch.<name>.merge` 或本地分支名解析目标分支。目标 `refs/remotes/<remote>/<branch>` 存在 → 只算它缺少的提交；不存在 → 算该 remote 尚不包含的提交（`--not --remotes=<remote>`），因为推送会新建该分支。**不要用 `GitBranchDto.ahead` / `GitStatusDto.ahead` 判断"是否可推送"**：它们来自 `%(upstream:track)`，本地分支没有 upstream（从未推送过）时恒为 `ahead 0`，这正是"推送对话框显示 0 个提交"的成因。

**并发与 index.lock**。已有仓库的写入口按有效用户读取公共目录、工作树根及管理目录的实体标识，先锁公共目录，再按稳定顺序锁工作树和管理目录。宿主按等待者和持有者计数回收锁。三秒等待超时返回 busy。锁内重读以上标识和所选目录，变化时返回 worktree_changed。保留 Git 自身的索引锁与引用检查。

**凭据**：Git 保持非交互环境。HTTPS 推送、克隆、抓取和拉取返回 `RequiresCredentials` 时，桌面可请求用户输入并重试；密码通过短期 askpass 环境传递，不进入命令行，按用户意愿加密保存。fetch、pull 及非当前分支更新复用同一用户为有效 HTTPS 下载地址保存的凭据；按分支 remote 或显式 remote/URL 解析，不使用单独的 pushurl，并计入 Git 的 insteadOf 重写。未保存的输入仍仅用于当次操作。System Mode（Helper 后端）的显式凭据随 `GitExecute` 请求的 `gitCredentials` 下发，Helper 在降权后生成一次性 askpass 脚本，因此推送对话框在该模式下同样可用。

### 4.3 危险操作预检

| 操作 | 预检 | 确认 |
|------|------|------|
| 删除分支 | 检查是否当前分支（拒绝）/ 是否未合并（`git branch --merged` 返回不含该分支则告警） | 未合并分支删除前客户端二次确认 |
| 强制 push | MVP 不暴露 `--force` | 不支持 |
| checkout | 工作区有未提交变更且会覆盖时，`git checkout` 失败 → 返回冲突文件列表 | 客户端提示先提交或 stash（stash 见 §8） |
| revert | 若会产生冲突，返回冲突文件，不自动提交 | 客户端提示冲突需手动解决 |
| 取消收藏 | 按当前用户、收藏 ID 和修订号删除偏好，工作树不变 | 独立操作 |

Windows 直接执行与 Linux 共用无 BOM、LF 换行的 `#!/bin/sh` askpass 脚本；Windows 由 Git for Windows 自带的 shell 执行，避免 CMD 的 BOM、代码页与特殊字符展开破坏凭据。回归测试通过真实 `git credential fill` 验证普通凭据、中文及 shell 特殊字符，禁用宿主 credential helper，不访问真实凭据库或远端。Windows Helper 同样使用该脚本，并在目标用户私有临时目录中创建；Git 以用户 primary token 启动，挂入 kill-on-close Job Object 后才运行，超时、输出超限或 Helper 退出时回收整个进程树。Helper 模式不以 Server 的 PATH 判定 Git 可用性；Windows Helper 从目标用户的 PATH 解析绝对 `git.exe` 路径，版本探测在其家目录执行。普通用户令牌原生集成测试，以及 Windows Server 2022 上普通用户与 Administrator 的真实 LocalService → LocalSystem → S4U Git 专项均已通过，详见 [Windows Helper Git 验收](RelaxKonOS.GitClient.md)。S4U 网络登录下的 OS Credential Manager 不可用，应用显式/加密保存凭据的 push/clone 已实测；不保证交互 SSH agent 或映射盘可用，HTTPS fetch/pull 已补齐应用保存凭据的复用，并通过同一测试主机的真实 HTTPS 拉取验收。

**审计**：所有写操作记录操作者、时间、仓库、动作、结果（不记录 commit message 之外的文件内容、不记录凭据）。

### 4.4 REST 端点（`RelaxKonOS.Server.Endpoints/GitEndpoints.cs`）

全 `RequireAuthorization()` + `server.git.read` / `server.git.manage` 权限校验，错误统一 RFC 7807（与 Docker/Firewall 端点同风格）：

| Method | Route | 用途 |
|--------|-------|------|
| GET / POST | `/api/v1.0/git/favorites` | 列表 / 显式收藏 |
| POST | `/api/v1.0/git/worktrees/discover` | GitDiscoverRequest | GitDiscoveryPage，需读取和列举权限，游标失效返回 409 | JWT |
| POST | `/api/v1.0/git/worktrees/resolve` | 读取原生工作树 |
| GET | `/api/v1.0/git/worktrees/{worktreeRef}` | 复核工作树 |
| DELETE | `/api/v1.0/git/favorites/{favoriteId}?revision=…` | 取消收藏 |
| GET | `/api/v1.0/git/worktrees/{worktreeRef}/status` | 工作区状态 |
| GET | `/api/v1.0/git/worktrees/{worktreeRef}/branches` | 分支列表（local+remote） |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/branches` | 新建分支 |
| DELETE | `/api/v1.0/git/worktrees/{worktreeRef}/branches/{name}` | 删除分支 |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/checkout` | 切换分支 |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/commit` | 提交 |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/fetch` | 仅抓取，expectedConfigVersion 取自远端列表 |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/pull` | 拉取（merge/rebase），expectedRevision 取自工作区状态的 workspaceRevision |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/push` | 推送 |
| GET | `/api/v1.0/git/worktrees/{worktreeRef}/push/preview` | 待推送提交预览（query: localBranch, remote, remoteBranch, limit） |
| GET | `/api/v1.0/git/worktrees/{worktreeRef}/log` | 提交历史（query: limit, skip） |
| GET | `/api/v1.0/git/worktrees/{worktreeRef}/diff` | 文件 diff（query: path, staged, ref） |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/revert` | 反向提交 |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/resolve` | 保存选定版本/编辑结果并暂存 |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/stage` | 仅暂存指定文件，要求 expected |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/unstage` | 提交 paths，expectedStatusRevision 取自列表返回的 statusRevision，仅取消暂存指定文件。缺版本 428，格式错误 400，索引或状态改变 409，刷新后重新选择 |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/restore` | 从索引（或指定提交）还原指定文件，要求 expected |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/reset` | 提交 `sha`、`mode`（仅 `soft` 或 `mixed`）、`expectedHead`（完整提交号）和 `expectedBranch`（分离时为空字符串），并携带 `expectedRevision`。服务端在仓库写锁内复核工作区修订、分支和 HEAD，变化时拒绝重置。撤销仅适用于当前 HEAD，与日志筛选和排序无关。 |

`Program.cs` 注册：`app.MapGitEndpoints()`。

> **持久化范围**。项目选择器只保存显式收藏，提交、分支、历史与差异实时读取。

---

## 5. 客户端

### 5.1 客户端 HTTP（`IServerGit` / `RemoteGitClient`）

- typed HttpClient（`Bootstrapper` 注册 `services.AddHttpClient<IServerGit, RemoteGitClient>()` + NetworkDiagnosticsHandler + AcceptLanguageHandler）。
- **不 mutate `HttpClient.BaseAddress`**（避免共享实例并发竞态），每请求用 `IAuthSession.ServerUrl` 构造绝对 URI。
- `Authorization: Bearer {AccessToken}` 从 `IAuthSession.Tokens` 取；未登录抛 `InvalidOperationException`。
- 路由常量共用 `GitApiRoutes`，`{id}`/`{name}` 用 `Uri.EscapeDataString` 替换，禁止硬编码字符串。
- 失败读 `ProblemDetails` 抛 `RelaxKonOsAuthException`（与 `TaskManagerClient` / `DockerClient` 同源模式）。
- JSON 用 `RelaxKonOsJsonOptions.Default`。

### 5.2 应用入口（`GitPackageApp`）

`relaxkonos.git.roapp` 声明 Git Server 模块、`server.git` 能力及 Git 和文件权限。Developer 配置提供交互式安装，通过应用安装器审阅并提交联合部署计划。官方包支持多窗口，每个窗口载入独立的工作区。

未连接 RelaxKonOS Server 或缺少 Git 读取权限时，入口显示本地化提示。连接可用时，入口创建项目选择器并加载个人收藏，通过 SDK 打开远程文件选择器及模态对话框。

### 5.3 ViewModel（`GitClientViewModel`）

`CommunityToolkit.Mvvm`（`[ObservableProperty]` + `[RelayCommand]`）。

**刷新机制**：

- `DispatcherTimer`（10s 间隔，低于 TaskManager 的 2s——Git 操作不频繁且写操作串行）触发 `RefreshStatusAsync`。
- `StartAsync()`：加载仓库列表 → 选首个仓库 → `RefreshAllAsync`（status + branches + log）+ 启动定时器（若 `IsAutoRefresh`）。
- `Stop()`：停止定时器（View `Unloaded` 时调用）。
- **重入保护**：`Interlocked.CompareExchange(ref _refreshing, 1, 0)`——上一次刷新未完成时跳过本次 tick。

**状态结构**：

```text
GitClientViewModel
    ├── Repositories: ObservableCollection<GitProjectItem>   # 仓库列表（左上选择器）
    ├── SelectedRepository: GitProjectItem?                  # 当前仓库
    ├── ActivePage: GitClientPage (Overview/Workspace/Log/Remotes)
    ├── Status: GitStatusDto?                                  # 工作区状态
    │     ├── StagedFiles / UnstagedFiles / UntrackedFiles / ConflictFiles
    │     └── Branch / Upstream / Ahead / Behind
    ├── Branches: ObservableCollection<GitBranchDto>            # 分支列表
    ├── Commits: ObservableCollection<GitCommitDto>           # 历史列表
    ├── SelectedCommit: GitCommitDto?                          # 选中提交
    ├── CommitDetail: GitCommitDetailDto?                      # 选中提交详情（变更文件列表+parents+作者等）
    ├── CommitChangedFiles: ObservableCollection<GitFileChangeDto>  # 选中提交的变更文件树
    ├── SelectedFile: GitFileChangeDto?                        # 选中文件
    ├── FileDiff: GitDiffDto?                                  # 当前文件 diff
    ├── StatusText: string                                     # 状态栏文案
    └── IsBusy: bool                                           # 操作进行中
```

**命令映射**：

| 命令 | 动作 | CanExecute |
|------|------|-----------|
| `RefreshCommand` | `RefreshAllAsync` | SelectedRepository != null && !IsBusy |
| `SwitchRepositoryCommand` | 切换仓库 + 重新加载全部 | Repositories 非空 |
| `CheckoutCommand` | `POST checkout` (branch) | SelectedRepository != null && !IsBusy |
| `CreateBranchCommand` | 弹新建分支对话框 → `POST branches` | SelectedRepository != null && !IsBusy |
| `DeleteBranchCommand` | 二次确认 → `DELETE branches/{name}` | SelectedBranch != null && !IsCurrent |
| `CommitCommand` | 从提交面板提交选中的路径，成功后刷新工作区 | 仓库可用、读取正常、已选择文件、有非空说明且未在准备或执行操作 |
| `CommitAndPushCommand` | 提交成功后打开推送预览，需另行确认推送 | 与 `CommitCommand` 相同 |
| `PullCommand` | `POST pull` (Merge/Rebase 选择) → 冲突则进冲突视图 | HasUpstream && !IsBusy |
| `PushCommand` | 打开预览并读取 `GET push/preview`。仅当前目标预览成功且有新提交或需创建分支时允许确认 | CanManage |
| `FetchCommand` | `POST fetch` | SelectedRepository != null && !IsBusy |
| `RevertCommand` | 二次确认 → `POST revert` → 冲突则进冲突视图 | SelectedCommit != null && !IsBusy |
| `StageCommand`/`UnstageCommand` | `POST stage` / `POST unstage` 暂存调整 | SelectedFile != null |
| `ViewDiffCommand` | `GET diff` | SelectedFile != null |
| `ResolveConflictCommand` | 采用整个 ours/theirs 或删除文件 → `POST resolve` | 已加载冲突且空闲 |
| `AddFavoriteCommand / RemoveFavoriteCommand` | 添加或移除个人收藏 | server.git.manage 权限 |

**冲突解决流程**：`pull`/`merge`/`revert`/checkout 等操作返回 `Conflicts` 非空时刷新并弹出多文件冲突解决窗口。通过 `GET conflicts` 读取真实操作类型和精确路径，`GET conflicts/file?path=…` 读取 base/ours/theirs/工作区结果。三栏编辑器支持逐冲突块采用 ours/theirs/双方、整文件采用、删除以及手动编辑。`POST resolve` 使用 `{ path, revision, choice, content }` 保存并暂存单文件；全部解决后独立调用 `POST conflicts/operation`，请求 `{ operation, action: "continue" }`。中止使用 `action: "abort"` 并要求界面确认。推送若因非快进被拒绝，会先弹出 merge/rebase/cancel 选择；整合同样产生冲突时会打开该窗口。无操作状态（如 squash）时解决后在工作区提交，不执行 rebase。详见 [冲突可视化设计](RelaxKonOS.GitClient.ConflictResolution.md)。

### 5.4 视图（`GitClientWorkspace.axaml`）

模拟 Windows 风格（用户偏好），与 DockerManagerWorkspace 同构的三段式布局：

- **顶部标题栏**（`#122344` 深色）：左侧 🌿 图标 + 应用名 + 副标题；右侧仓库选择 ComboBox + 当前分支 Badge + upstream 落后/领先指示 + 「⟳ 刷新」按钮。
- **左侧导航**（190px，`#EEF3FA` 浅色）：概览 / 工作区 / 日志 / 冲突解决 / 远程 五个导航按钮（`NavigationButton_Click` 切换 `ActivePage`，高亮激活页）。
- **右侧内容区**（`ScrollViewer` + `ContentControl`，按 `ActivePage` 切换子视图）：
  - **概览页**：仓库卡片（名称/路径/当前分支/upstream/远程 URL）+ 状态摘要卡片（已暂存/未暂存/未跟踪/冲突计数 + ahead/behind）+ 快捷操作按钮（拉取/推送/提交/新建分支）。
  - **提交面板**显示暂存、未暂存、未跟踪和冲突文件。点击路径查看差异。同一路径的暂存和未暂存条目共享勾选状态，提交使用磁盘内容。未跟踪文件显示为相对空文件的新增内容。
  - **日志页**（原分支+历史合并，三栏统一视图，选中文件时展开第四栏 diff）：
    - 左栏（220px）：分支/标签树（HEAD、本地分支分组、远程分支分组），支持右键菜单：新建分支、切换、重命名、删除、推送、拉取、更新、设置跟踪分支、显示与工作树差异、复制分支名。
    - 中栏：提交列表（带时间图元、hash、作者、时间、消息、分支标签），支持搜索过滤（文本/哈希、用户、日期、路径），右键菜单：复制修订号（SHA）、创建补丁、签出修订、在修订版中显示仓库、与本地比较、将当前分支重置到此处、还原提交、撤销提交、编辑提交消息、Fixup、压缩到、删除提交、压缩提交、交互式变基、推送此前所有提交、新建分支、新建标记。
    - 右栏（280px）：上半部分为提交变更文件树（按文件夹分组，显示状态图标）；下半部分为提交详情（SHA、作者、日期、消息正文、所在分支标签）。
    - **diff 栏（默认折叠）**：点击右栏文件树中的文件，在该页最右侧展开 `GitDiffPane`，显示该文件相对父提交的 diff（旧/新双列行号、整行增删底色、`+N/−M` 统计），带加载中状态和关闭按钮；切换提交时自动收起。第四栏宽度为 `1.5*` 星值、与中栏共享剩余空间，关闭时两列都归零，三栏布局与之前完全一致。推送预览中的文件树仍打开模态窗口。
  - **冲突解决页**（冲突时显示）：冲突文件列表 + 每文件 ours/theirs 选择 + 继续/中止合并按钮。
  - **远程页**：多远程仓库管理（添加、修改、删除 remote，配置 push/pull URL）。

`Border.card` 样式选择器统一卡片外观（与 DockerManagerWorkspace 同风格）。

### 5.5 对话框（`GitClientDialogs.cs`）

复用 `AppContext.ShowDialogAsync` 模式（与 `DockerManagerDialogs` 同构）：

| 对话框 | 用途 | 返回 |
|--------|------|------|
| `ShowCreateBranchDialogAsync` | 分支名 + 起点 + 是否 track | `GitBranchCreateRequest?` |
| `ShowPullDialogAsync` | merge/rebase 策略选择 | `GitPullRequest?` |
| `ShowResolveConflictDialogAsync` | 冲突文件 + ours/theirs 选择 | `GitResolveRequest?` |
| `ShowFavoriteDialogAsync` | 显示名和路径 | `GitFavoriteInput?` |
| `ShowConfirmAsync` | 危险操作二次确认 | `bool` |

### 5.6 diff 视图（`Framework/RelaxKonOS.UI/TextEditing/Diff/`）

diff 的解析与渲染与对话框解耦，放在共享控件目录里，不再由弹窗内联实现：

| 文件 | 职责 |
|------|------|
| `DiffDocument.cs` | 模型：`DiffDocument / DiffFile / DiffHunk / DiffLine`，每行同时保留去掉标记的 `Text` 与原文 `Raw`（`PatchIndex` 指向 `DiffFile.RawLines`），后者是后续按行生成子 patch 的输入 |
| `GitPatchParser.cs` | 状态机解析：缺省计数、`\ No newline`、`/dev/null` 两侧、rename/copy、binary、C 风格八进制路径（按 UTF-8 字节解码）、CRLF、被 200KB 截断的半个 hunk（`DiffHunk.IsComplete`） |
| `DiffRowMap.cs` | 把 `DiffFile.RawLines` 投影成编辑器文本 + 逐行 `DiffRow(Kind, OldNumber, NewNumber)`，保证「一行 patch = 一个文档行」 |
| `DiffView.axaml(.cs)` | 只读渲染宿主：AvaloniaEdit `TextEditor` + 双行号边距 + 全宽行背景 + 行内着色 |
| `DiffStyle.cs` | 从主题令牌（`SuccessColor`/`DangerColor`/`AccentColor`/`TextTertiaryColor`）解析出带 alpha 的行色带；**不含任何颜色字面量**，令牌缺失时不画带而不是退化成硬编码颜色 |
| `DiffLineNumberMargin.cs` | 从 `AbstractMargin` 派生的双列行号栏（旧号 / 新号），按改动侧着色 |
| `Applications/RelaxKonOS.App.Git/GitDiffPresentation.cs` | 呈现模型（路径、`+N/−M`、二进制/空/截断提示、解析后的 `DiffDocument`），由 `GitDiffPane` 消费 |
| `Applications/RelaxKonOS.App.Git/Views/GitDiffPane.axaml` | diff 面板本体（标题栏 + 提示 + `DiffView`），日志页内嵌栏与模态窗口共用；`CanClose` 为真时自带 ✕ 并发 `CloseRequested` |

宿主有两个，同一份面板：日志页的第四栏（`IsInlineDiffOpen` 驱动，关闭时列宽归零）；以及 `GitDiffDialog`——只有工作区页和推送预览这类脱离日志页的场景才弹窗。

两个必须守住的不变量：

1. **一行 patch 对应一个文档行**。渲染器按文档行号索引 `DiffRowMap`，任何插入行（例如文件之间的分隔行）都会让底色与行号错位。
2. **颜色只在绘制时解析**。调色板与系统样式切换是整本资源字典替换，构造期缓存笔刷会让已打开的 diff 停在旧配色；`DiffStyle.Reload` + `Redraw()` 负责重取。

暂缓项：语法高亮（需要把 hunk 内容按文件语言正确分片后再着色，直接对 patch 文本跑 tokenizer 会把 `@@`/`---` 当代码）、按 hunk 折叠、行级暂存（需新增服务端 `apply` 端点与子 patch 生成）、工作区页把 diff 也改成内嵌（该页目前仍是文件列表 + 提交框，没有可放面板的位置）。验证放在 `Tests/Client/RelaxKonOS.GitDiff.Tests`（`--render-only` 走 headless Skia，断言行色带覆盖行号栏与右边缘、双列行号都有墨迹、切换调色板后已打开视图会重绘、面板标题/统计/✕ 绑定生效、日志页展开与收起第四栏）。

---

## 6. 数据流

### 6.1 启动与刷新流

```text
StartAsync
    ├── GET /api/v1.0/git/favorites (JWT) → Repositories
    ├── SelectedRepository = Repositories.FirstOrDefault()
    └── RefreshAllAsync (Interlocked 重入保护)
          ├── GET status      → Status (StagedFiles/UnstagedFiles/UntrackedFiles/ConflictFiles)
          ├── GET branches    → Branches
          └── GET log         → Commits

DispatcherTimer (10s tick) → RefreshStatusAsync (仅 status，轻量)
```

### 6.2 提交流

在提交面板内选择路径并填写说明。刷新保留仍存在的路径选择，读取失败时保留上次列表并暂停提交。切换仓库时，当前编辑器窗口按仓库保留说明草稿，重置勾选和修订选项。

1. 选择「提交」或「提交并推送」。勾选「修订上次提交」时需额外确认。
2. 处理未保存的编辑器文档。取消、保存失败、切换仓库或提交内容选择改变时中止本次提交。
3. 向 `POST /api/v1.0/git/worktrees/{worktreeRef}/commit` 发送 `GitCommitRequest(expected, message, paths, amend)`。失败时保留说明和勾选。成功后清空本次说明与选择并刷新。
4. 仅「提交并推送」打开推送预览，关闭预览不会撤销已经完成的本地提交。预览区分服务器返回的提交总数与实际列出的条数，文件汇总仅覆盖已列出的提交。

### 6.3 拉取与冲突解决流

```text
用户点「拉取」
    ↓
ShowPullDialogAsync → GitPullRequest(strategy)
    ↓
POST /api/v1.0/git/worktrees/{worktreeRef}/pull (JWT)
    ↓
GitOperationResult
    ├── Success=true                              → StatusText="已拉取"；RefreshAllAsync
    ├── Success=false && Conflicts 非空            → 打开多文件冲突解决对话框
    │     ├── 列出冲突文件（每个 ours/theirs）
    │     ├── 用户逐文件选择 → ShowResolveConflictDialogAsync
    │     └── POST resolve(path, revision, choice, content) → POST conflicts/operation(operation, action)
    │           ├── Success → RefreshAllAsync
    │           └── 仍有冲突 → 继续显示冲突视图
    └── RequiresCredentials=true → 显示 CredentialHost → 输入 HTTPS 账号与令牌 → 保留原目标重试一次；取消则停止
```

### 6.4 分支切换流

```text
用户在分支页选中分支 → 点「切换」
    ↓
POST /api/v1.0/git/worktrees/{worktreeRef}/checkout?expectedRevision={workspaceRevision} (JWT, branch)
    ↓
GitOperationResult
    ├── Success=true            → StatusText="已切换到 {branch}"；RefreshAllAsync
    └── Success=false && Conflicts → 刷新并打开冲突解决对话框
```

### 6.5 Revert 流

```text
用户在历史页选中提交 → 点「Revert」
    ↓
ShowConfirmAsync("将创建反向提交，撤销 {shortSha} 的变更？")
    ↓
POST /api/v1.0/git/worktrees/{worktreeRef}/revert?expectedRevision={workspaceRevision} (JWT, sha)
    ↓
GitOperationResult
    ├── Success=true                → StatusText="已 Revert"；RefreshAllAsync
    └── Conflicts 非空              → 打开冲突解决对话框（同 §6.3）
```

---

## 7. 关键技术坑

1. **保护 Git 凭据**：不处理 SSH 私钥；HTTPS 令牌仅经已认证连接用于短期 askpass，用户选择保存或在账号管理中显式保存时，使用 Data Protection 按用户、主机与账号绑定加密。账号列表不返回令牌，不写入命令行或诊断日志。
2. **关联工作树并发**。同一宿主进程内不同入口共享目录锁，关联工作树因公共目录相同也会互斥。读取不持写锁。
3. **porcelain 解析而非人类文案**：所有 `git` 输出用 `--porcelain=v2` / `--pretty=format` / `--for-each-ref --format` 等机器可读格式，按 NUL/制表符切分，不解析人类文案（避免本地化 git 输出导致解析失败）。
4. **路径越权防护**：所有 `git` 命令的 `cwd` 设为本次复核的工作树 `Path`；diff/commit 的 `<path>` 参数必须 `Path.IsPathRooted` 后判断是否在仓库根下（`Path.GetRelativePath` 不抛异常即合法），禁止 `../` 越权到仓库外。
5. **危险操作确认**：删除未合并分支、revert、checkout 覆盖未提交变更均需二次确认（`ShowConfirmAsync`）；MVP 不暴露 `git push --force` / `reset --hard`。
6. **冲突状态机**：`pull`/`revert` 可能进入冲突状态（`git status --porcelain=v2` 含 `u` 行）。冲突时弹出冲突解决窗口，未解决完不允许其他写操作（`IsBusy` 或 `HasConflicts` 门禁）。
7. **DispatcherTimer 生命周期**：View `Unloaded`（窗口关闭/卸载）时必须调 `viewModel.Stop()` 停止定时器（`DispatcherTimer` 不会随视图卸载自动停止）。`RefreshStatusAsync` 用 `Interlocked` 重入保护防止请求堆积。
8. **锁的寿命**。`GitWriteCoordinator` 位于宿主，模块卸载不会销毁另一调用正在等待的锁。
9. **detached HEAD**：`git status --porcelain=v2 --branch` 的 `# branch.head` 为 `(detached)` 时，`IsDetached=true`，客户端禁用分支操作并提示「当前处于 detached HEAD，请先 checkout 分支」。
10. **工作树校验**。服务端复核登录和文件读取权限，重新查询根目录和 Git 元数据，旧引用不能重定向到同路径的新实体。
11. **实时状态**。分支、提交、差异由 Git 查询。宿主重启后必须重新解析。
12. **diff 安全边界**：diff 文本可能很大，`GitDiffDto.Patch` 服务端截断（默认 200KB，超出则 `Truncated=true` + 仅返回 `--stat`），客户端只读展示，不执行 patch。二进制文件 `Binary=true`，不返回 patch。
13. **编译验证**：`dotnet build RelaxKonOS.sln -c Debug` 必须 0 错误。

---

## 8. 后续演进

> 标注 [右键菜单已占位] 的项：客户端日志页三栏（分支树/提交列表/变更文件树）已绑定对应命令，但其中高级 Git 子系统尚未具备服务端 API；点击会在状态栏说明当前不可用。

### 8.1 分支树右键菜单（左栏）

- **重命名分支（已实现）**：`POST /worktrees/{worktreeRef}/branches/{name}/rename`，允许当前本地分支重命名；远程分支不在此入口操作。
- **合并分支**：`git merge <source>`。冲突时沿用 `GitOperationResult.Conflicts` 通道弹出多文件冲突解决窗口（与 pull/revert 同构）。
- **普通变基（已实现）**：`POST /worktrees/{worktreeRef}/rebase`，将输入引用解析为提交后执行；冲突沿用现有继续/中止流程。交互式 todo 编辑仍未实现。
- **设置跟踪分支（已实现）**：`PUT /worktrees/{worktreeRef}/branches/{name}/tracking`，支持自定义上游及解绑。
- **与工作树比较（已实现）**：通过分支 comparison 接口加载变化文件，标题栏入口打开日志面板呈现结果。

### 8.2 提交列表右键菜单（中栏）

- **创建补丁（已实现）**：`POST /worktrees/{worktreeRef}/patch`，导出工作树、索引或所选提交的统一文本补丁；在新标签中另存为 `.patch`，不是包含邮件元数据的 format-patch。
- **[右键菜单已占位] 签出修订（detached）**：`git checkout <sha>`。复用现有 checkout 接口，传入分支名=SHA 且 `CreateIfMissing=false`，进入 detached HEAD 状态；UI 需同步禁用分支写操作。
- **重置 / 撤销提交**：已支持 `POST /worktrees/{worktreeRef}/reset` 的 `--soft` 与 `--mixed`；工作区「重置 HEAD」可选择重置暂存区（mixed，默认）或保留暂存状态（soft）。两种模式都保留工作区文件。点击「继续」后仍需核对分支和目标引用并确认。日志中的「重置到此处」使用 mixed，「撤销提交」仅允许当前 HEAD 并使用 soft，保留暂存内容。`--hard` 仍不暴露。
- **[右键菜单已占位] 编辑提交消息**：`git commit --amend -m <newMsg>`，当前 `POST /commit` 已有 `Amend` 参数，需校验是 HEAD 提交（无未暂存变更或允许 amend+暂存）。
- **[右键菜单已占位] Fixup / 压缩到 / 删除提交 / 压缩提交**：均基于交互式 rebase（`git rebase -i <sha>^`），后续与 8.1 的变基一起补齐；动作分别对应 fixup/squash/drop/squash 行。
- **[右键菜单已占位] 交互式变基**：`git rebase -i <startPoint>`，需返回 todo 列表供客户端编辑，再 `POST /rebase/continue` 提交 todo 文本。
- **[右键菜单已占位] 推送此前所有提交**：`git push <remote> <sha>:<branch>`，当前 push 接口仅支持当前分支 → upstream，需扩展指定源/目标 refspec。
- **新建标签（已实现）**：`GET/POST /worktrees/{worktreeRef}/tags`，目前创建轻量标签；提交右键可预填目标 SHA。
- **cherry-pick（已实现）/ rebase -i（未实现）**：前者通过 `POST /worktrees/{worktreeRef}/cherry-pick` 应用选中提交，并复用冲突生命周期；后者仍需交互式编辑器。
- **tag 管理**：标题栏分支弹窗已显示标签并支持检出；删除、注释标签及签名仍待实现。
- **历史搜索 / 责怪 (blame)**：当前仅 log + 搜索过滤。后续加 `git log -S`（按 diff 内容搜索）/ `git blame <path>`（逐行最后修改人+SHA），右栏文件右键菜单补充「显示 Blame」。

### 8.3 变更文件树右键菜单（右栏）

- **[右键菜单已占位] 在新标签页中显示差异**：纯 UI 增强（与主窗口同窗口内开新 Tab），当前 diff 弹窗/侧栏模式；需扩展 Shell Tab 容器或复用 CodeEditor 打开 patch。
- **[右键菜单已占位] 将之前版本与本地版本进行比较（三元 diff）**：当前 diff 仅支持两两比较；三元 diff（父提交 vs HEAD vs 工作区）后续调用 CodeEditor 做三方合并视图。
- **[右键菜单已占位] 编辑源 / 打开仓库版本**：复用 CodeEditor / 已存文件管理器，仓库版本（旧内容）需先写入临时文件再打开，临时文件生命周期由 Workspace 缓存。
- **还原所选更改**：已支持 `POST /worktrees/{worktreeRef}/restore`；默认从索引还原工作树，也可通过 `source` 指定提交。所有路径均在服务端校验必须位于仓库根目录。
- **[右键菜单已占位] 优选所选更改 / 将所选更改提取到单独的提交**：交互性提交重排，基于 `git add -p` / interactive add，后续与 reset --soft + recommit 组合实现；当前提交接口 `Paths` 字段仅支持全文件暂存。
- **[右键菜单已占位] 删除所选更改**：等价于还原 + 工作区删除，需二次确认（工作区文件将被覆盖/删除）。
- **[右键菜单已占位] 从修订中获取**：`git show <sha>:<path>` 将指定提交版本的文件内容提取到工作区（可选另存路径），与「打开仓库版本」同用 show 命令。
- **文件历史（已实现）**：设置日志路径筛选并调用带 path 查询的 log 接口。
- **[右键菜单已占位] 显示对父项的更改**：当前 diff 默认相对 HEAD；对于多父提交（merge commit），需支持选择相对第 1 父 / 第 2 父，`GET /diff` 接口新增 `parent` 参数（1-based）。

### 8.4 其它后续演进

- **stash（已实现）**：`GET/POST /worktrees/{worktreeRef}/stashes` 提供列表、保存（含未跟踪文件）、应用并保留、应用并移除、显式删除；按选中 SHA 重新核对，恢复失败保留记录。
- **submodule**：当前未含。后续按需新增（`.gitmodules` 探测 + submodule add/init/update/sync）。
- **内置冲突编辑器（已实现）**：现有多文件三方冲突解析器支持逐块选择、编辑、暂存和独立继续/中止；本轮新变基/cherry-pick/stash 冲突复用其入口。
- **多远程管理（已实现）**：现有远程页支持添加、编辑及移除远程；标题栏和 Git 菜单均有入口。
- **强制 push / reset --hard**：MVP 不暴露（危险操作）。后续在「高级」对话框二次确认暴露，写入审计日志。
- **LFS 指针文件**：当前未特殊处理。后续探测 `.gitattributes` 的 LFS 配置，diff 时对 LFS 指针文件跳过内容展示（显示「LFS 对象」占位）。

---

## 9. AI Agent Rules

> 实现与维护本模块时必须遵守的规则。

1. **数据来源**。服务端按有效用户实时读取工作树，用户收藏仅作定位提示。
2. **跨平台抽象**：与 `IIdentityProvider` 同模式——`IGitRepositoryService` 接口 + `LocalGitRepositoryService` 实现，平台差异（`git` 可执行路径探测）封装在 `IHostGitCli`。Server 端单一 CLI 实现跨 Ubuntu + Windows Server（`git` 行为一致）。
3. **宿主协调**。执行模块通过 `IGitRepositoryHost` 访问实体和写锁，不能在每个仓库服务实例中单独建锁。
4. **复用 `IAuthSession` JWT**：`IServerGit` 不持有独立凭据；未登录时 `GitPackageApp.ActivateAsync` 弹提示窗，不崩溃。`RemoteGitClient` 每请求检查 `State == Authenticated`。
5. **Git 凭据隔离**：HTTPS 凭据不得进入命令行或诊断日志，保存必须尊重用户选择并通过既有 Data Protection 用户/主机范围隔离；不处理 SSH 私钥。有效身份和 Helper 限制见 §4.2。
6. **不 mutate `HttpClient.BaseAddress`**：每请求用绝对 URI，与 `TaskManagerClient` / `DockerClient` 同模式。
7. **路由常量共用 `GitApiRoutes`**：Server 注册路由与 Client 拼接 URL 必须用同一常量，`{id}`/`{name}` 用 `Uri.EscapeDataString` 替换，禁止硬编码字符串。
8. **DTO 用 `sealed record` + `[property: JsonPropertyName]`**（Protocol 约定），JSON 用 `RelaxKonOsJsonOptions.Default`。
9. **porcelain 而非人类文案**：所有 `git` 输出用 `--porcelain=v2` / `--pretty=format` / `--for-each-ref --format` 机器可读格式，不解析本地化人类文案。
10. **路径越权防护**：所有 `git` 命令 `cwd` = 工作树根；`<path>` 参数校验在仓库根下，禁止 `../` 越权。
11. **危险操作确认**：删除未合并分支、revert、checkout 覆盖需二次确认；MVP 不暴露 `--force` / `reset --hard`。
12. **错误统一 RFC 7807**：Server `Results.Problem(..., type: "https://relaxkonos.app/problems/git-" + suffix)`；Client 解析 `ProblemDetails` 抛 `RelaxKonOsAuthException`，VM catch 后写 `StatusText`。
13. **DispatcherTimer 生命周期**：View `Unloaded` 时必须调 `viewModel.Stop()` 停止定时器。`RefreshStatusAsync` 用 `Interlocked` 重入保护。
14. **国际化三语言**：所有可见文案用 `loc:Loc` 绑定 key，`en-US`/`zh-CN`/`ja-JP` 同步新增，key 层级 `git.*` 隔离。
15. **编译验证**：`dotnet build RelaxKonOS.sln -c Debug` 必须 0 错误。

---

## 10. 验收矩阵

| 场景 | 验收点 |
|------|--------|
| 仓库列表 | 登录后显示收藏列表；切换仓库刷新全部状态 |
| 工作区状态 | 修改文件后 status 显示未暂存；暂存后移到已暂存栏 |
| 提交 | 输入消息 + 暂存文件 → 提交成功 → 历史出现新提交 |
| 分支新建/切换/删除 | 新建分支 → 切换 → 历史正确；删除未合并分支有确认；删除当前分支被拒 |
| 拉取(无冲突) | upstream 落后时 pull → 成功 → ahead/behind 归零 |
| 拉取(冲突) | 制造冲突 → pull → 弹出冲突解决窗口 → 选 ours/theirs → 继续 → 成功 |
| 推送 | 提交后 push → 成功 → upstream 领先归零；凭据缺失时提示而非崩溃 |
| 历史 | log 显示 hash/作者/时间/消息；选中提交显示变更文件 |
| Revert | 选中提交 → 确认 → 成功 → 历史出现反向提交；冲突时进冲突页 |
| 权限 | 仅有 read 权限的用户：写操作按钮禁用 + 提示 |
| 未登录 | 未登录弹提示窗，不崩溃 |
| 跨平台 | Ubuntu + Windows Server 均能列仓库/提交/拉取（git 行为一致） |
| 三语言 | 切换 en-US/zh-CN/ja-JP 所有文案更新 |
| 断线/取消 | 操作中窗口关闭不崩溃；服务端信号量正确释放 |

## 共享文本编辑契约

`GET /api/v1.0/files/text?path=` 与 Git `text-file` 读取统一返回 `TextFileDto`：`path/content/version/encoding/bom/newline`。`version` 是原始字节 SHA-256；`encoding` 为 `utf-8/utf-16le/utf-16be/utf-32le/utf-32be`，`newline` 为 `lf/crlf/cr/mixed/none`。

UTF-16/32 必须有 BOM，无 BOM 只读取严格 UTF-8。内容保留换行，编码后最多 256 KiB，拒绝二进制控制字符和非法 Unicode。

`PUT` 必须提交 `content/expectedVersion/encoding/bom`，以有效宿主身份校验并保存；版本不匹配返回 409。`POST /api/v1.0/files/text?path=` 使用 `content/encoding/bom` 新建目标；同目录暂存后以不覆盖 Move 发布，已存在目标拒绝。Git 的路径仍限制在既有仓库工作树并拒绝符号链接。

Server、Helper 使用当前 user-execution 1.5 协议，`FileReadText` 在实际文件读取端实施固定 256 KiB 上限，`FileWriteIfMatch` 实施条件写入；不接受旧协议或降级成无条件覆盖。读取/条件保存不使用 root 或临时提权兜底。

现有桌面 CodeEditor 的通用内容接口不因此自动获得条件保存能力；本条定义新 text 路由和 Git text-file 的当前契约。Android 交互行为由 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/features/TextEditor.md) 维护。

## 工作区复核版本与普通身份冲突 I/O

当前 `GitBranchDto.sha` 是分支精确尖端；`GitStatusDto.configVersion` 是有效 Git 配置的 SHA-256 摘要，包括全部 fetch/push 地址、分支映射和 refspec，不返回配置正文；`GitDiffDto.version` 对未截断的原始二进制 patch 输出计算 SHA-256，在截断/二进制显示时仍保护隐藏内容。

新字段为当前必需契约，Protocol、Server、桌面 DTO 调用方和 Android 同步采用，没有旧格式默认或双解析。diff/stat/numstat 都使用字面路径、禁用外部 diff/textconv；命令错误不返回伪空差异。历史使用 NUL 字段保留多行正文，空历史仅接受确实不存在的 unborn HEAD；Unicode/C-style 引号和重命名两端保留精确文件名。

冲突工作区快照/编辑写入使用当前 1.5 的封闭 `GitConflictSnapshot` / `GitConflictWrite` 请求，Path 是服务端仓库根、FileName 是不含 `.git`/父级/绝对路径的相对文件名；Linux 降权 worker、Windows impersonation 和本地同身份后端使用同一 `GitConflictFileAccess`。

读取流式计算原始字节哈希，文本内容最多 200 KiB；编辑写入检查期望哈希，缺失目标仅 CreateNew，不覆盖并发创建的文件，符号链接/子模块不在编辑支持范围。删除/采用一方由普通用户 Git 执行。System Mode 不借用其他 Server 身份或缓存提权兜底；读取失败拒绝处理。

仓库锁只协调 Server 内请求，客户端预读和文件条件写入不提供跨外部 Git/整个仓库的原子事务。

`config --list --null` 仅用于有效配置摘要，封闭 Git policy 仍拒绝任意 config 写入。配置可含凭据，原始输出不返回 HTTP DTO、不进入诊断日志；Android 当前支持边界由 [移动端功能精简](../../Client/RelaxKonOS.Client.Android/docs/design/MobileSimplification.md) 维护。

## 标题栏菜单与工作区扩展（2026-10-24）

- 简要模式为菜单按钮、前进/后退、项目按钮与分支按钮；点击展开详细菜单，离开且子菜单关闭后收起。窄窗口的详细菜单横向滚动，文件/编辑/视图/导航/代码/重命名文件/工具/Git/窗口/帮助入口使用实际能力。
- 项目弹窗提供新建空目录项目、打开目录、从版本控制克隆、当前项目、会话内最近项目及其他收藏项目，显示路径和分支；切换前复用保存/放弃/取消保护。不是 Rider 的 `.sln` 模板生成器，也没有跨窗口项目激活列表。
- 分支弹窗按截图提供操作搜索、更新/提交/推送、新建/检出、最近/本地/远程/标签树、路径分组、跟踪名称和会话收藏；叶节点打开以该分支为目标的菜单，Enter 可检出。项目与分支最近记录、收藏仅在当前窗口会话内保留。
- Git 菜单按截图分组增加标签、普通变基、HEAD soft/mixed reset、工作树/stash 管理、日志、补丁和当前文件操作。GitLab/GitHub/Gitee/Azure DevOps 子菜单在存在对应远程时启用，打开仓库或合并请求网页；不声称拥有应用内 PR/API 集成。

新增契约位于 `GitWorkspaceContracts.cs`，路由均使用 `GitApiRoutes`：

| 方法 | 路径（前缀 `/api/v1.0/git`） | 行为 |
|---|---|---|
| GET / POST | `/worktrees/{worktreeRef}/tags` | 轻量标签列表/创建 |
| POST | `/worktrees/{worktreeRef}/rebase`、`/worktrees/{worktreeRef}/cherry-pick` | 验证引用后执行，复用冲突处理 |
| GET / POST | `/worktrees/{worktreeRef}/stashes` | 列表及 save/apply/pop/drop，操作现存记录时使用 SHA |
| GET / POST | `/worktrees/{worktreeRef}/linked-worktrees` | 列表只展示可重新核验的同仓库工作树。创建需传 expectedRevision（workspaceRevision），目标父目录须已存在，目标路径须未占用。可选新分支，留空则 detached |
| POST | `/worktrees/{worktreeRef}/linked-worktrees/remove` | 传入 path 及 expectedRevision（列表中该项的 removalRevision）。主工作树、当前工作树或已锁定项无移除修订。锁内复核目录身份、HEAD 和分支，拒绝含未跟踪、忽略文件或未完成原生操作的目标，不使用 force |
| POST | `/worktrees/{worktreeRef}/patch` | 导出完整文本补丁，超过 200 KiB、二进制或非 UTF-8 内容拒绝导出 |
| POST | `/worktrees/{worktreeRef}/patch/apply` | 输入服务器上补丁的绝对路径；先 check 再 apply，不使用 unsafe-paths |
| POST | `/clone` | 克隆至服务器上的目标绝对路径；返回操作结果与目标路径，随后重新解析，可提示 HTTPS 凭据重试 |

所有变更使用有效身份和仓库级写锁；读结果在项目切换后丢弃，延迟对话框不得改变其他仓库。仓库锁无法协调外部 Git 进程或多个宿主进程的跨工作树事务，克隆仍受既有 30 秒 Git 进程超时约束。Windows 本地临时仓库验证结果与远程/Helper 尚未验收的范围见 [实施记录](RelaxKonOS.GitEditor.Specification.md)。

## 底部 Git 多标签与日志

底部支持多个日志、文件历史、控制台和仓库管理页并存；“+”新建日志，菜单可复制当前日志或切换标签。每个日志独立保留引用、作者、日期、路径、搜索条件、选中提交、文件、滚动和显示选项。关闭、隐藏恢复与最大化不会混淆标签内容；仓库变更共享忙碌保护，关闭后的迟到读取不会重新打开标签。

日志采用分支/标签树、提交图、变更文件树与提交详情四区布局，提交行固定 26 DIP。图线来自真实父提交关系，缺失或被筛掉的父节点显示截断线；HEAD、分支和标签按真实 SHA 标识。支持路径历史、引用/作者/日期/文本筛选、正则/大小写、列显示、文件状态和单击选择/双击打开差异、独立差异预览。默认日志覆盖全部引用，每次查询最多 100 条，图元数据最多 500 条；没有无限历史索引。

新增 `GET /worktrees/{worktreeRef}/graph?reference=` 返回 `sha/parents/isHead`，`GET /worktrees/{worktreeRef}/console?after=` 返回 `sequence/timestamp/command/output/error/exitCode`，均位于 `/api/v1.0/git` 并按用户和仓库校验。注释标签解析为目标提交。Android 继续使用既有日志接口。

控制台记录按观察范围及工作树的根、管理和公共目录原生标识隔离。宿主向模块传递范围摘要，缺少范围时不记录也不返回历史。普通命令执行前后目标必须一致，克隆仅在成功后按目标目录归档。替换同一路径下的仓库不会继承历史。更新时须同步部署宿主、Git 契约和模块。

控制台显示服务端实际完成的 Git 领域命令及结果，支持换行、滚动到底部和清空。记录不含日常查询/配置输出，去除显式密码与 URL 凭据/查询参数；内存最多保留 500 条，每字段最多 8192 字符，客户端文本最多约 256k 字符。记录随服务端重启消失，不是交互终端或实时流式进度；清空和关闭不会回放已消费记录。

布局参考 [IDEA Git 工具窗口](https://www.jetbrains.com/help/idea/version-control-tool-window.html) 与 [Log 页面](https://www.jetbrains.com.cn/en-us/help/idea/log-tab.html)。完整 IDE 的索引、跨重启标签恢复及所有历史操作不属于当前实现。


### 多 Git 主机与账号

桌面克隆、推送、拉取、抓取与非当前分支更新共用服务端 HTTPS 账号存储，支持 GitHub、GitLab、Gitee、Azure DevOps 及自建 Git 服务。账号按登录用户、规范化主机和端口隔离，每个主机保留多个用户名及一个默认账号；有效远程 URL 带用户名时精确选择该账号，缺失账号时不会切换为其他用户。用户名按大小写精确匹配。

项目选择页、Git 菜单和远程管理页提供「Git 账号」入口，可新增账号、更新令牌、切换默认账号和删除；编辑时令牌留空表示保留已有密钥。删除默认账号后自动选择一个剩余账号。API 和客户端仅获取公开账号信息，令牌使用 Data Protection 加密，并绑定登录用户、主机及用户名；客户端不保留窗口令牌缓存。用户未勾选保存时只用于当次操作；网络操作成功后才保存勾选的凭据。账号管理中的显式保存直接写入账号存储，不声称验证了远端令牌。

「抓取全部远程」逐个远程执行，每个目标独立解析账号并在需要时提示一次认证；失败或取消时停止，已成功抓取的结果保留。远程管理页可以单独抓取选中的远程。认证提示显示服务端实际解析出的 HTTPS 主机。fetch/pull 和 clone 通过 Git 的 `ls-remote --get-url` 解析 `insteadOf`；push 使用 `remote get-url --push --all` 解析推送目标，避免拿下载地址的令牌用于不同的 pushurl。单个 remote 的多个 pushurl 只有 HTTPS 主机、端口和用户名一致时才能共用凭据；不同身份的推送目标需配置为独立 remote。

新增账号 API 位于 `/api/v1.0/git/credential-accounts`：`GET` 返回 `id/host/username/isDefault` 列表，`PUT` 接受 `host/username/password?/isDefault`，`DELETE /{accountId}` 删除账号。`POST /worktrees/{worktreeRef}/fetch` 必须提交 `GitFetchRequest(remote?, credentials?)`；`GitPullRequest` 新增 `credentials`，`GitOperationResult` 新增 `credentialHost`。保存格式直接升级为每主机多账号，旧单账号文档不会被读取或转换，需要重新录入；服务端与桌面应同步升级。不增加兼容路由或双格式解析。

SSH 继续使用宿主 SSH 配置，HTTP 和本地传输不附带 HTTPS 令牌。GitHub、GitLab、Gitee、Azure DevOps 菜单打开对应仓库和 PR/MR 网页，Gitee 同时提供议题入口。自建服务使用通用 Git 传输；任意自建域名的品牌判断和应用内托管平台 API 集成不属于当前能力。

验证入口：`Tests/Server/RelaxKonOS.GitWorkspace.Tests` 覆盖真实本地 Git、Helper 请求凭据、多主机/端口/用户隔离、多账号默认选择、更新删除、加密存储和重新创建服务后的复用；`Tests/Client/RelaxKonOS.WindowPreviews.Tests --project-editor-only` 覆盖逐远程抓取、认证重试/取消和账号管理；`Tests/Client/RelaxKonOS.GitDiff.Tests --all` 包含账号界面的浅色/深色渲染检查。这些自动化不代表各公网平台已逐一实机验收。


### 桌面安装入口（2026-10-26）

本应用的宿主组件安装已移至组件中心，应用内不再提供安装、更新、修复、回退或卸载入口，也不保留常驻横幅；设置页的共享“组件依赖”区显示宿主实测状态并提供跳转（Project Editor 为“工具 → 组件依赖”）。业务配置与服务管理保留。各平台安装能力、冻结计划与台账路径见[组件中心实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。此项仅集中入口，不扩大运行时、信任来源、多版本更新或平台验收范围。

2026-10-29：Project Editor 没有设置页，依赖区从“工具 → 组件依赖”以对话框打开；“Git 引擎不可用”对话框不再有安装按钮，只保留重新检测与退出，并说明安装只在组件中心进行。进入应用时通用启动门禁读取 `GET /components/git/state`：缺失时提示并可跳转，未知/无权限不跳转。Windows 仍只观测已有 Git 程序，组件中心不声明可安装版本。

构建运行时在调用 BuildKit 前先持久化派发检查点。重启时，能证明未派发且无预检 CLI 清理责任的记录沿用原 ID 并持久化为 interrupted，同键只读回原结果。已可能派发、预检中断或缺少检查点的记录继续保留恢复门禁，仍可查询原回执。能证明未派发的记录收尾后可按正常门禁唤醒或卸载 Git。见[构建派发恢复台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。


### Server资源基线（2026-11-05）

当前Git资源所有权、真实本地CLI/手动休眠与再唤醒测量见[MB-01A报告](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)与[全模块资源清单](../architecture/RelaxKonOS.ServerModuleResources.Inventory.md)。完整宿主启动/闲时与局部业务夹具分开记录；MB-01整体仍开放，不据对象释放、进程关闭或ALC检查声称生产内存下降。

### 完整宿主基线（2026-11-06）

Windows 与 Linux 完整宿主均实测了认证后的仓库列表、300 秒自然 Dormant 和第二代唤醒。本轮使用空仓库列表，非空工作树与真实构建属于独立验收。[MB-01B 报告](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)


2026-11-06 MB-03 预检复核：测试账户创建非特权 user namespace 仍失败。真实构建中的取消、断连、原回执恢复及 ALC 联合验收等待专属 rootless builder 和受信 HTTPS 仓库。 [验收台账 §50](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

Git 构建只接受报告单一指定容器端点的专用 remote builder。Linux Release 已验证相似容器名和附加节点在准入前被拒绝。[私有 Engine 上的 rootless BuildKit](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#git-buildkit-630)已验受信 HTTPS 构建、取消清理和中断恢复。

### 构建请求与工作区控制权

`/api/v1.0/git/builds` 下的构建源凭据、远端引用、历史、单条回执、启动与取消均要求部署管理权限和当前工作区控制权。服务端按用户、工作区、设备和原登录复核，响应禁止缓存和传递引用来源。观察者不能读取构建台账或借用构建源凭据。这与普通 Git 工作树的只读观察分开。

创建凭据和受理新构建时，执行模块在临时台账刷盘后再次核对授权。控制权失效返回 403，未受理的任务不会派发。台账被外部替换返回 503，保留外部修改。准入阶段逐次检查构建器和 Git 远端查询权限。已持久化受理的构建由模块工作租约保护，断开请求不会主动取消已受理的任务。控制权交接后，由新的控制端按原操作号或幂等键查询结果。取消须在执行模块锁内复核，旧端无法取消任务。

宿主与 Git 执行模块须使用同一版 `IGitBuildService` 契约。在线授权回调只用于准入和主动取消，后台执行不持有请求授权作为运行条件。见[签名请求与构建交接验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#git-build-access-1148)。

### 构建源凭据的单项移除

`server.git` 2.3 的构建源凭据接口位于 `/api/v1.0/git/builds/credentials`，与 Git 仓库账号分开。使用当前控制会话调用下列接口。评审、执行与回执的成功响应均禁止缓存和传递引用来源。

| 相对路由 | 行为 |
| --- | --- |
| `POST /{credentialId}/removal/review` | 取得两分钟内有效的评审，包含 `planId`、`dataId`、`credentialId`、`expiresAt` 和 `proof`，不含名称或凭据内容 |
| `POST /{credentialId}/removal/apply` | 提交完整 `review`、`confirmedDataId`（固定为 `git.credentials`）及与路径一致的 `confirmedCredentialId`。成功回执只含计划号、数据类别和凭据编号 |
| `GET /removal/receipts/{planId}` | 同一用户和工作区可在原存储中查询回执。凭据已移除后，同名重建的凭据具有独立编号 |

评审绑定当前进程、用户、工作区、设备、会话、凭据编号和台账内容。Git 模块在提交前复核权限及原台账，删除一条凭据和写入回执使用同一次文件替换。正在查询该凭据的引用、构建进行中、清理未确认或其他台账写入使原评审无法执行时，先核实原回执，再按新状态评审。有效期内重放已经成功的请求会读回原回执。进程重启后请按计划号查询，重新执行需要新评审。变更不删除构建产物、构建历史或仓库账号，也不撤销远端颁发的令牌。

桌面项目选择页的「构建源凭据」可手动刷新当前存储中的列表。桌面 SDK 调用要求应用获得 Git 读取和管理权限，服务端仍执行部署管理授权。选择移除后，按名称、凭据编号和计划编号确认。评审过期、编号不符或取消确认时不会提交。响应不确定时先保留计划编号，在原存储中查回执，无需重新提交。关闭窗口后可手动输入原计划编号。只按回执中的凭据编号更新列表，同名凭据互不影响。

### 单条构建历史移除

在构建列表中取得操作编号。只有当前用户已结案的记录可移除。构建仍在运行、清理未确认或需要恢复时拒绝评审及执行。服务端使用部署管理授权，执行前再次检查。评审凭证与构建源凭据删除分开，不能互换。

| 相对 `/api/v1.0/git/builds` 的路由 | 行为 |
| --- | --- |
| `POST /{operationId}/removal/review` | 对当前台账的一条历史生成两分钟有效的评审。核对 `dataId=git.history`、`operationId` 和 `planId` |
| `POST /{operationId}/removal/apply` | 提交原 `review`、`confirmedDataId=git.history` 与 `confirmedOperationId`。在同一次写入中删除构建详情及日志并保留回执 |
| `GET /history/removal/receipts/{planId}` | 同一用户及工作区按计划号查询。返回计划号、数据类别及操作编号。执行响应丢失时可在原存储查询 |

移除后，原操作编号无法再作为新部署的构建来源。镜像、现有部署及其修订记录、仓库和凭据不变。台账保留回执归属及原幂等键的摘要，当前台账内再次提交该键返回 HTTP 409 和 `git-build.idempotency-conflict`，不会重新构建。平台清空会一并移除这些防重复记录。

[Windows 个人版第 665 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-history-665)在普通桌面使用预置的一条已结案记录，验证在线评审、类别不匹配时拒绝、重复提交、重启后查回执和旧键冲突。该场景未启动实际镜像构建。

在桌面项目选择页展开「构建历史」，刷新后可选择最近 200 条中的一条，也可以直接输入完整操作编号。项目编辑器按编号重新读取记录，只在取得终态记录和匹配评审后显示确认框。核对仓库、引用、提交、操作编号和计划编号。确认时变更编号会取消本次提交。若连接中断，请在「构建历史」中按计划编号查回执。查询不会再次提交删除。桌面 Git 读取与管理权限和服务端部署管理授权均生效。

### 平台清空与 Git 构建存储

平台清空前，Core 离线检查默认的 `data/git-builds` 与主机迁移 45 起登记在平台数据树内的自定义构建目录。服务启动时固定构建配置，变更后需重启。切回默认目录或停用 Git 不会撤销旧登记。平台树外的独立目录不属于本次清空范围。

- 只有空目录、尚未创建的目录或不含凭据和构建记录的合法台账可以通过这项检查。
- 进行中、派发结果未知、清理未确认、台账异常或存在临时文件的目录返回 `unresolved=git.builds`。清空评审不会恢复构建、调用 Docker 或改写回执。
- 构建凭据及已结案历史分别返回 `retained=git.credentials` 和 `retained=git.history`。当前存储中的构建凭据和已结案历史可分别在线移除，只有移除回执和幂等键摘要时可清空。仍有保留项时可以保留数据卸载，并单独授权卸载器移除选定记录。

Git 构建仅在 Linux 选择本机 Docker。显式设置 `DOCKER_CONTEXT` 会阻止新构建，未设置 `DOCKER_HOST` 时只接受当前配置唯一指向 `unix:///var/run/docker.sock`。私有套接字需显式提供 `unix:///绝对路径`，路径分段仅允许 ASCII 字母、数字、点、下划线和短横线，拒绝单独的点和双点。CLI 子进程移除继承的上下文、TLS 选项、`BUILDX_BUILDER` 和 `BUILDKIT_HOST`。

[GitBuildSocket](../../ServerModules/RelaxKonOS.ServerModule.Git/GitBuildSocket.cs) 在预检前以 `O_PATH | O_CLOEXEC` 固定选定的 Unix 套接字，后台任务接管同一个文件描述符，清理完成后释放。每次命令开始和正常返回时用 `statx` 复核原路径的文件类型、设备号和 inode。即使原路径在命令内被重新绑定，模块仍经固定的描述符连接到原套接字。

每次调用 Docker 都创建一条独立的[本机转发路径](../../ServerModules/RelaxKonOS.ServerModule.Git/GitBuildRelay.cs)。CLI 和 Buildx 的 `--host` 与 `DOCKER_HOST` 共同指向该命令专用的 `unix:///proc/<pid>/fd/<fd>`。服务账号需能创建临时目录，子进程需能读取该引用。模块在启动命令前解除临时套接字的目录项，只接受同一系统账号的本机连接，每次命令最多同时处理 32 条连接。命令结束时关闭监听和转发连接，等待读写任务退出后再回收描述符。

Linux x64 和 arm64 上的 [GitBuildResponder](../../ServerModules/RelaxKonOS.ServerModule.Git/GitBuildResponder.cs) 在命令边界和每条上游连接上发出不带凭据的 `HEAD /_ping`。探测限时 3 秒，要求 16 KiB 以内的完整 HTTP/1.1 200 响应头。响应来自首次核对的进程后才允许在该连接上转发 CLI 请求。Docker 访问策略需允许此请求和连接复用。模块用 `SO_PASSCRED` 和 `recvmsg` 核对每段上游数据的进程、用户和组凭据，并通过原 `pidfd` 检查进程存活。进程退出、发送者改变或身份无法确认时，拒绝继续使用本次操作的端点。不能证明已派发构建的镜像已清理时，保留 `git-build.image-cleanup-unverified`，阻止释放和重复派发。

[第 675 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#git-responder-675)验证了命令边界上的换手。[第 676 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#git-relay-676)补验单次命令中途更换响应进程、关闭同命令的其他空闲连接及真实 BuildKit 构建。进程检查只证明本机发送者的一致性，不验证首次选择的引擎是否可信，也不覆盖同一代理进程内部换后端。另一进程接管已经完成探测的连接后，在它发送第一段数据之前仍可能接收请求。已经送达引擎的写入不能依靠关闭连接撤销。

Linux 私有 Engine 的 rootless BuildKit 已通过受信 HTTPS 源构建、在途取消与清理、原操作中断恢复。构建门禁检查唯一 remote 节点、容器资源、指定网络及挂载限制。已派发结果未知时，同键返回原 Interrupted 回执，新键仍受保护。见[真实 BuildKit 验收](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

完整认证 HTTP 已实测客户端丢弃受理响应后按原键查询。真实构建继续运行，终态及日志按原 ID 可读。见 [Git HTTP 实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

### 构建记录与卸载授权

`server.git` 2.3 支持在保留平台数据的卸载中处理构建凭据和已结案历史。使用部署管理权限及当前控制会话，在对应的存储配置生效时调用 `/api/v1.0/git/builds/uninstall/` 下的 POST 接口。仅支持安装数据树内的默认目录及本机登记过的自定义目录。调用方不能指定文件路径。

1. 向 `review` 提交 `dataId` 和 `recordId`。前者取 `git.credentials` 或 `git.history`，后者分别为凭据 ID 或构建操作 ID。评审返回 `planId`、`target`、`expiresAt` 和 `proof`。在线移除的评审不能用于卸载。
2. 核对类型和记录后，向 `authorize` 提交原样的 `review` 与单独确认的 `confirmedTarget`。授权返回计划、目标、`authorizationId` 和截止时间。评审有效期两分钟，授权还受会话和控制租约限制。重复提交同一评审会失败。重新授权同一目标会替换旧授权。
3. 放弃操作时向 `revoke` 提交 `authorizationId`。成功返回 204。请勿把授权、证明或登录凭据写入日志。
4. Linux 系统版卸载脚本和个人版 `relaxkon uninstall` 接受 `--git-authorizations LIST`，Windows 两种模式接受 `-GitAuthorizations LIST`。按预期顺序传入逗号分隔的授权，凭据以 `gcr-` 开头，历史以 `ghr-` 开头。记录类授权合计最多 16 项，同一类型和 ID 只能选一次。禁止与清空或恢复旧卸载计划合用。

桌面 Git 项目选择页提供「卸载时移除构建记录」。应用需要 Git 读取和管理权限。可按执行顺序勾选凭据和已结案历史。列表以最近记录为主，也可先在「构建历史」中填入更早的操作编号，再打开授权窗口。逐项核对类型、名称或仓库、记录编号及计划编号后统一确认。保留窗口并按需显示一次性授权码，使用最早截止时间。关闭窗口会尝试撤销所有已知授权。若中途失联，先检查卸载回执，在原授权过期前避免再次提交。

授权本身不会删除记录。正常停机时 Core 再次验证并封存授权，卸载器随后验证账号、安装、台账身份和内容，按顺序更新记录和回执。每项独立提交。中途失败时请核对卸载回执与重装后的原计划回执，尤其是 `git_removal_uncertain`。查询方式与在线移除相同。只有本次执行自身已经核实的写入可以推进同一批的台账版本。重新启动后不能继续使用旧授权。删除历史不会删除构建镜像。
