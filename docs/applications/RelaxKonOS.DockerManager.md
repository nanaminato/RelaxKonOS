# RelaxKonOS DockerManager 设计

Docker 管理路由在请求开始时固定观察范围。Compose 读取在取得模块租约后、序列化前复核权限。交互式草稿部署和项目操作在取得工作租约后、创建持久回执前再检查控制权，项目操作还要重新验证评审。已受理的工作独立执行。来源卸载授权在检查引擎和文件后重新核对发起会话。见[交接与撤权验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#compose-access-1086)。

统一日志时间线和单项容器日志都要求 Docker 控制权、完整的 64 位小写十六进制容器 ID 和相同的本机引擎授权。编排项目历史只需要读取权，应用部署托管的容器从部署来源查询。见[来源授权与交接验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#timeline-source-access)。

## 原生清单与 Compose 评审

桌面应用窗口保存登录、工作区和连接地址。共享 Docker 客户端为每次请求绑定会话，获取令牌前后复核授权修订，拒绝重定向、自动重发和请求体诊断采集。资源变更、镜像源写入、Compose 授权与撤销都要求控制权。共享客户端可服务新窗口，旧窗口不能跟随登录切换。代理编辑另核对原评审会话。传输层返回错误键，应用负责翻译。见[桌面授权、原生盘点与任务恢复](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-workspace-1139)。

交互清单和目录读取在同一引擎连接上执行。每次读取引擎身份、容器、镜像、网络、卷之前，以及最后一次身份核对后，均复核请求的 Docker 观察范围。Compose 来源选择、预览和发布前的源文件复读还要求管理权和原文件执行身份，发布复读另核对本次提升授权。权限失效返回 403，停止后续读取，不交付部分清单。该检查不依赖额外的引擎请求，也不取消已派发的独立任务。见[逐次撤权验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-scope-1113)。

桌面端读取清单时，任一并行请求被拒都要撤下已有资源和选择，禁止把拒绝显示为空清单。短暂读取故障保留禁用行，重新读取成功后才允许操作。容器详情、日志、统计、网络和卷详情只接受当前选择对应的回包。镜像、网络和卷删除在评审和确认后都核对选择版本，切回原对象也需重新确认。见[客户端验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-clients-1031)。

原生清单、目录、资源操作、冲突处置、镜像导出与 Compose 评审和应用在引擎授权调用前后复核当前 Docker 观察作用域。写入和管理读取还复核管理策略。来源选择与预览同样检查有效用户文件作用域。若派发前的最终复核发现权限变化，已预留操作以拒绝结案，不能凭同一操作号重新派发。

容器端口绑定不得重复。发布端口须有可解析的 IP 地址，未发布端口不应携带绑定地址。网络驱动和作用域均须非空。不符合要求的来源不能用于完整目录或确认后台恢复。见[本机实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-grants-1030)。

Docker Desktop 的端口列表可能为 null。网络明确禁用时可直接确认为空。完整观察与 Compose 回读对仍在运行且未使用主机或其他容器网络的容器，按完整 ID 在同一连接读取容器详情。每次补读前复核交互授权，同一列表共用 15 秒补读期限。ID、名称、运行状态和网络模式必须一致，自动发布须关闭，配置绑定为空，运行时端口映射必须是空对象。字段缺失或证据不符仍拒绝完整结果。补读不向调用方返回环境变量，也不计为列表超时。后台清单和独立列表探测只读原列表，不执行补读。运行中容器的端口列表为 null 时，若网络模式指向列表内同名网络，且网络与端点编号都是完整的 64 位小写十六进制值，可确认列表响应健康。端口仍为未知，不生成资源修订，也不授权变更。见[双容器与来源锁实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-probe-1116)。

数据库管理器仅在具备 Docker 读取权限时读取本机容器清单，并按镜像来源提示候选。它在同一连接上依次请求 info、containers/json?all=1 和 info，逐次复核访问权。该查询不读取容器详情，不推断端口为空，也不会改变全量清单告警的恢复状态。其他容器的端口信息不完整时仍能发现符合条件的数据库。见[混合容器复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-neighbor-1115)。见[来源隔离和实际 SQL 探测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-containers-1103)。参见[断网实测与负例](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-observation-1024)。

参与协作的任一 Core 进程有 Git 构建或取消清理未退出时，评审后的引擎变更和 Compose 发布在创建回执前返回 HTTP 409 `docker.engine_busy`，项目、应用和模板任务在排队前返回已有的操作冲突，目录安装还会在创建应用定义前检查。更新纯偏好可继续，撤销已应用的引擎代理仍需互斥。读取、评审和重取已有回执不占用写入名额。冲突解除后可用原请求重试，服务端仍会复核授权、时效和现场。

项目任务从排队前一直持有执行权到异步执行作用域释放，后续只读轮询不阻塞 Git。同一 Core 中的多个 Docker 写入共享执行权，仍受项目和资源约束。最后一个写入退出前，其他 Core 的新写入均返回冲突。该限制也适用于指向不同套接字的 Core，因为路径不能证明引擎不同。Windows 用全局命名互斥体。Linux 要求同时取得网络命名空间内的抽象 Unix 套接字和共享的 `/dev/shm` 目录锁。两个 Core 只要处于同一网络命名空间，或能看到同一个 `/dev/shm`，就会互相排斥。网络和共享内存挂载都隔离时，不能据此保证互斥。Linux 的 [Git 构建和镜像清理命令](RelaxKonOS.GitClient.md)在 Core 异常退出后仍可通过共享的 `.native` 目录锁阻止新写入，直到持锁描述符关闭。外部 CLI 不参与，进程退出释放执行权也不证明原生命令已完成。[应用保留卷的独立移除](RelaxKonOS.ApplicationDeployment.Design.md#7-发布事务)同样参与互斥，并校验容器列表、详情和卷清单。

[Compose 执行入口](../../RelaxKonOS.Server/Docker/DockerComposeExecution.cs)的构造参数是 `DockerComposeExecutionContext`，由 Core 提供项目数据目录及 Linux 子命令锁目录。队列外直接调用部署或项目操作时，[服务](../../RelaxKonOS.Server/Docker/DockerComposeService.cs)同样先申请写入权。队列仍持有外层执行权直到对账结束。预览、查询和单独移除源文件不会启动写引擎的命令。

Linux 上，普通和受管项目的 `compose up`、普通项目的 `compose down` 和按项目容器 ID 执行的 `start`、`stop`、`restart` 与 Git 及[普通应用部署的 CLI 写入](RelaxKonOS.ApplicationDeployment.Design.md#7-发布事务)共用[子进程握手](../../ServerModules/Shared/LinuxDockerCommand.cs)。需要 `/usr/bin/flock` 支持 `--no-fork` 并有 `/bin/sh`。子命令取得共享锁且收到 Core 放行后再执行，缺少依赖或取锁失败时中止。Core 消失后，共享同一 `/dev/shm` 的其他 Core 仍需等待持锁的文件描述符关闭。该机制不能判断已脱离 CLI 的插件或引擎后台任务是否结束。

桌面 Docker 能力在调用前固定所需授权的修订，返回前再次核对连接、会话、授权和修订。只读调用只需要读取权，变更和管理回执需要读取与管理两项授权，Compose 选源、评审与发布另需文件读取权。期间撤权再授权也会拒绝把旧结果交给应用。已经派发的变更可能仍在服务端完成，应查询原回执或重新读取当前状态，不能据此重发。

Docker 管理模块启用时，`GET /api/v1.0/docker/inventory` 使用当前主机 Docker CLI 选定的本机端点。Linux 支持 `unix:///var/run/docker.sock`，Windows 支持 `npipe:////./pipe/docker_engine` 与 `npipe:////./pipe/dockerDesktopLinuxEngine`，按选定管道连接。Windows Compose 源卸载仍只接受标准 docker_engine 管道。已确认 Docker Desktop Linux 引擎使用标准卷目录时，将盘符绑定源与虚拟机清单的 `/run/desktop/mnt/host/<盘符>/` 路径逐段比对，来源漂移、路径穿越和共享路径均拒绝清理。远程上下文、未知引擎和主机权限不足时拒绝提供清单。每次读取在同一连接上核对引擎 ID，返回前再核对会话与端点。资源或项目覆盖不全时保留可信子集，禁止推断其余资源已删除。

资源管理页通过 GET /api/v1.0/docker/inventory/catalog 一次读取四类显示行。该入口要求 DockerRead 并使用同一套本机授权与引擎身份检查。容器和网络使用完整 ID，镜像按仓库与标签展开，大小以字节显示，创建时间使用 UTC。卷显示名称、驱动和挂载点。四类响应全部有效才返回结果，拒绝替换连接、卷警告、重复身份和不完整数据。标签字典、命令和 Compose 源路径不进入显示行。桌面端从同一次返回更新四组列表。引擎状态、单项详情和写入前的评审仍单独读取。原先四个列表 GET 已移除，失败后不回退到 CLI 列表。

状态、统计、详情和日志查询在命令前后重验工作区权限与本机端点。除可在守护进程停机时读取的状态外，还要核对 Engine ID。查询子进程显式固定本机端点，不继承覆盖它的 DOCKER_CONTEXT。桌面 SDK 对容器、网络和卷详情、日志、代理状态、Compose 草稿预览、原始定义和操作诊断同时要求读取权与管理权。容器和网络只接受完整小写 ID，统计也须返回相同 ID。卷按精确名称核对。

在 `/api/v1.0/docker/compose` 下，`POST /source` 绑定用户显式选择的文件，`POST /review` 以捕获的原始字节生成评审，`POST /apply` 要求同一项目修订、评审和操作级提权，`GET /operations/{operationId}` 查询回执。部署需要 SQLite 日志。管理员须配置 `DockerCompose:ReviewedExecutablePath` 为受保护的独立 Compose 可执行文件绝对路径，并通过 `DockerCompose:ReviewedExecutableSha256` 指定已独立核实的摘要。缺少固定版本或摘要不匹配时禁止渲染和发布，不搜索 PATH。内联草稿仅用于新建或更新归属明确的本地项目。外部项目须独立选源。

未登录时，登录提示窗口提供“重新打开”和“关闭”。登录服务器后选择“重新打开”，旧窗口关闭后由宿主按当前连接重新启动 Docker 管理器。Esc 或“关闭”仅关闭提示窗口。

2026-11-18：主机出站下载的 `NO_PROXY` 不再直接传给 .NET 正则式 `WebProxy.BypassList`。下载工厂按域名、通配符、IP/CIDR 和端口匹配排除项，HTTP/HTTPS 分别选择已配置代理，凭据通过 `ICredentials` 交付；不改变 Docker 引擎或构建层的原环境变量格式。真实 HTTP 代理、排除与失效拒绝回归通过。此修复由 Nginx 官方归档下载初始化失败触发，实机部署及验收边界见[组件中心进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。

> MB-05A（2026-11-04）：Compose 栈协调器已采用同一驻留协调器的 resident 工作 owner。异步准入在持久 queued 之前取得真实租约，任务先登记再启动，覆盖 Compose、观察和终态持久化；Stop 关闭准入并等待真实 Task，等待超时不清除保护。未知终态写入失败隔离该代 owner 并阻止新副作用，不自动重放 Compose。Core Engine/安装/代理端口和外部容器不随管理生命周期停止。此阶段不是动态休眠、程序集卸载或生产内存收益验收，真实 Engine 的部署/观察/修复/幂等/卷生命周期和工作排空已验收，重启与故障联合矩阵仍开放；整体进展由[模块边界设计](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)拥有。

> Docker Manager 是桌面官方应用，管理 **RelaxKonOS.Server 所在宿主机** 的本地 Docker Engine。桌面通过 SDK 调用服务端 Docker 管理 API。

Developer 配置将 Docker Manager 列为交互式安装项。用户从应用安装器的官方应用列表获取归档并确认联合部署计划。应用包要求服务端 `relaxkonos.docker` 模块提供 `server.docker`。已启用且健康的兼容模块可复用。若服务端没有兼容模块，也没有可用的可信模块制品，计划会报告缺少依赖。Docker Engine 的运行时安装由组件中心单独处理。

**P3-01 隔离接口**

以下接口由启用 Docker 管理的宿主注册。三个 POST 的桌面 SDK 通过 ServerDockerRead、ServerDockerManage 和 ServerFilesRead 三项权限及其授权修订复核。缺少文件读取授权时不能直接选源。

| SDK / HTTP | 请求 | 结果 |
| --- | --- | --- |
| SelectComposeSourceAsync · POST /api/v1.0/docker/compose/source | target 含 projectRef 和 expectedRevision，selection 含 root、files、environmentFiles 和 profiles | sourceRef、sourceRevision、expiresAt。路径仅在此请求提交 |
| ReviewComposeSourceAsync · POST /api/v1.0/docker/compose/review | 同一 target 和 sourceRef。禁止附加路径及配置 | 返回脱敏服务影响、sourceRevision 和评审期限。存在阻断问题时仅给出 issues，不签发 reviewId |
| ApplyReviewedComposeAsync · POST /api/v1.0/docker/compose/apply | operationId 和 intent（target、sourceRef、reviewId） | 仅返回 operationId、phase、updatedAt。相同编号不同意图返回 409 |
| GetReviewedComposeOperationAsync · GET /api/v1.0/docker/compose/operations/{operationId} | 无请求体，仅要求 Docker 读与管理权限 | 复核当前身份、Engine 与操作归属。404 表示未知，不代表从未执行 |

新部署额外核验 DockerComposeDeploy。临时授权目标为 docker:compose: 加操作编号（N 格式）、换行和 reviewId 三者拼接后的 SHA-256 大写十六进制摘要。授权不扩展文件访问。服务端命中已有同意图回执直接返回，不重读源文件或再次执行。响应丢失后只按原编号查询，仅 Verified 表示已独立核实。禁止将 Unconfirmed、CompletionRecorded、查询失败或编号不符视作成功或自动重发。

GET 对已结束操作直接返回存档。对未决操作，若派发者仍持有互斥锁，只返回已知阶段。取得锁后重新读取操作并复核授权。未派发的 Prepared 可落为 NotDispatched。已进入派发但缺少完成凭据时保持 Unconfirmed。凭据存在时只通过清单读取接口核对 Engine 和容器完整成员证据，匹配后才记为 Verified。恢复可更新内部回执，不修改 Engine，不读取项目源，不提权。核对期间连接变化会拒绝返回结果。

隔离执行器 LocalReviewedComposeHost 使用评审时固定的 Compose 二进制摘要、按序文件字节、显式环境文件及 profile。仅允许本机 Docker 默认管道或 Unix 套接字。暂存后再次读取完整清单，每次读取前检查请求取消、评审期限、管理权、文件身份和本次提升授权，核对受连接代次约束的资源修订摘要，再核验权限与到期时间。日志从 Prepared 转为 Dispatching 后才允许启动进程。暂存或授权失败记为 NotDispatched，已进入派发但缺少可靠结果时保留未核实状态。

Linux 上执行独立程序的 `up` 也需先取得引擎写入权，再由子命令持有共享锁。握手完成后通过 `/usr/bin/env -i` 只传入隔离工作目录、Docker 端点和禁用隐式环境文件所需的固定变量。独立 Compose 仍按已核对的绝对路径执行。预览和 `ps` 保持独立只读调用。Core 异常退出后，其他共享同一 `/dev/shm` 的 Core 会拒绝新写入，直至持锁描述符关闭。

Linux 上的 [Compose 输入](../../RelaxKonOS.Server/Docker/LinuxComposeInputs.cs)通过 `memfd_create` 创建。每份 YAML 和环境文件各占一个无目录项的内存文件，权限 0400。写入后禁止改写、扩大、缩小和修改封印。预览、发布和发布后的成员查询均使用固定的 `/bin/bash` 脚本，先从 Core 的 `/proc` 文件描述符取得各自的只读句柄，再通知 Core。得到放行后，独立 Compose 从自己的描述符读取输入。文件内容不出现在命令行中。最后一个句柄关闭后内核回收文件。需要支持密封内存文件、可访问父进程描述符的 procfs 及 Bash 的动态文件描述符。无法封印或交接时停止执行。

强制结束 Core 可能留下空的私有工作目录。内存文件不保证禁止操作系统换页，也不保护 Compose 交给引擎的业务参数。Windows 独立 Compose 的 YAML 和显式环境文件由 Core 通过本机命名管道提供。管道禁用远程连接，访问权限只授予当前账号，每次写入前核对正在运行的 Compose 子进程 PID。切换到下一条命令时重新绑定进程。CLI 可重复打开输入，参数中只传管道名。私有工作目录仍需可创建和删除，创建失败时终止执行。管道不保护已交给子进程或引擎的数据。

Windows 已用固定摘要的 Compose 5.5.1 实测配置渲染和派发前强制终止。中断后可能留下空目录，管道名回收可能略晚于进程退出。[Windows Desktop 实机验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#compose-dispatch-1114)已验证请求取消后独立完成 up、ps 和替换核对。回执重查在引擎身份、容器、必要的命名卷及补充详情读取前逐次核对管理和读取权限，不要求重新提升或访问源文件。正式服务进程中断和两种安装模式仍待验。

执行参数固定为 `up --detach --no-build --pull never --wait --wait-timeout 120`，要求镜像已在本地，不请求删除孤立容器、卷或网络。成功后在同一工作目录运行 `ps --all --quiet --no-trunc --orphans=true`。只接受完整且不重复的容器 ID，必须与执行端独立读取的项目成员完全一致。保留的孤立成员须与执行前的 ID 和成员摘要一致。操作日志另行读回验证。外部程序仍可能在最后一次观察后修改资源，Engine 端没有跨命令事务。Ubuntu 系统版已在独立项目执行受审发布，并在 Core 重启后查询原回执。外部卷保护和中断后残留清理仍需实测，见[验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。

**卷保护范围**。评审把每个服务的逻辑卷名解析成 Compose 默认的项目级实际卷名，并保留容器挂载路径和读写模式。执行前，已有目标卷必须同时满足 local 驱动和作用域、明确无驱动选项、项目和逻辑卷标签匹配、已有使用者且每个使用者均在本次计划的相同服务和挂载中。停止的容器也计入。拒绝同名闲置卷、外部共享卷和来源不明的卷。执行后逐项比对挂载集合与已有卷身份。加密回执只保存卷证据摘要，恢复时重新读取容器和卷，发现卷重建、证据缺失或外部使用者时保持未核实。创建时间精度由 Engine 决定，身份一致不能证明卷内数据未变。真实数据仍须用隔离环境的内容校验验收。

桌面试点在影响清单后要求显式勾选确认。修改输入、关闭编辑器或评审到期会撤销确认。SDK 在发送前调用 RequestGrantAsync，重新检查连接与三项授权修订，未取得授权时抛出 ComposeAuthorizationException，不发送部署请求。提交后无确定响应时显示项目和可复制的操作编号，关闭编辑器、刷新清单仍保留该编号。结果未核实期间禁止再次部署，仅允许 GET 查询。窗口退役清除内存中的编号，重新打开后可在资源清单下方粘贴原操作编号（带连字符的 GUID），仅按当前授权查询。编号不识别时可更正。匹配到未核实的操作后锁定该编号，直到返回 Verified 或 NotDispatched。客户端不持久化历史。

选源、评审与新部署都要求服务器 controller 身份、选定 Engine、独立文件授权与普通 OS 身份。未授权返回 401/403，缺修订返回 428，非法输入返回 400，引用过期或目标漂移返回 409，读取不可用返回 503。响应不携带 YAML 和变量内容。失效后保留同一作用域的本地输入供重新选择，不自动重试。

Compose 选源使用用户执行协议 1.18 的 FileReadPinnedSet。宿主独立核验 DockerRead、文件读取权限和有效 OS 用户，读取前后复核连接范围。每组最多 16 个有序定义文件与 16 个显式环境文件，合计不超过 1 MiB。未选中的 .env 不自动加载。文件读失败不尝试以服务身份或提权通道重读。选源引用绑定用户身份、目录和文件实体、文件内容、项目和连接代次。选源失败不会切换到服务账号读取。

`IServerDockerResources.ObserveInventoryAsync` 通过 `GET /api/v1.0/docker/inventory` 读取同一轮 Engine 资源与 Compose 成员快照。正式 Docker 模块已映射。桌面资源清单与 Android 概览都使用此响应。应用需要 ServerDockerRead，宿主还会检查 DockerRead 和已选 Engine，读取后复核授权及连接代次。资源和项目各自携带覆盖状态。卷占用者和项目成员使用同批容器引用，客户端拒绝悬空引用，缺少源文件不产生部署权限。

桌面 Docker Manager 通过 SDK 控制已安装引擎、读取代理状态和管理当前账户的镜像源。运行时安装由组件中心处理，主机代理写入由桌面设置处理。

桌面 Compose 项目的启动、停止、重启、删除均先显示评审，核对项目名称、修订及影响范围。等待确认时禁用其他项目变更命令。切换项目或刷新后须重新确认。删除保留命名卷。

桌面容器的启动、停止、重启、暂停、恢复、删除和改名都需要评审。确认框显示目标名称、完整 ID、修订摘要及操作号。变更列表选择或刷新会使原确认失效。改名对话框固定打开时的目标。桌面只允许删除已停止或尚未启动的容器。断连后按原操作号查询，无法核实的结果不能当作成功。

服务端在同一个本机 Engine 连接上检查身份、配置和进程启动时间，使用完整 ID 派发并查询当前状态。带有 `relaxkonos.*` 或 `com.docker.compose.*` 标签的容器不可直接操作。评审签名绑定登录、端点、操作号、名称、动作、强制选项和修订，有效期最多五分钟。改名不会重建容器。删除使用 `v=0` 保留卷。

SQLite 版本 29 的 `docker_container_operations` 保存加密的原始状态摘要、变更和回执。同一 Engine 和容器最多一笔未决操作。同一操作号与评审重复提交返回原回执。查询必须匹配用户、工作区、设备和引擎。只有 `verified` 表示核验通过。`refused` 表示派发前拒绝，或 Engine 对改名返回 409 且同一连接复核原容器修订完全未变。重名拒绝回执不会锁住下一次评审。其他冲突、回读断线或修订漂移均不能据此解除未决状态。`dispatching` 和 `reconcile` 都需核实，执行器不会重发。Engine 返回 204 后先持久化加密确认，再回读终态。已收到确认但未写完终态时客户端看到 `reconcile`。原设备按操作号查询，在没有活动派发者、权限仍有效且同一引擎和完整容器 ID 的原生后置条件满足时，可将已确认操作结为 `verified` 并解除占用。桌面应用在响应丢失、操作回执不可用或返回 `reconcile` 时按原号回查一次，不重新派发。重放提交只读取已有回执。没有持久化确认的操作不能根据当前状态推断成功。Docker Engine 不提供与外部操作者共享的条件事务，最后一次核对与执行之间仍可能发生外部变更。

桌面停止或重启引擎前说明对运行中容器的影响，提交按钮标明“停止引擎”或“重启引擎”。未接入确认窗口、取消或确认时引擎已不可用，均不发送操作。确认、提交和回读期间禁用其他引擎命令。启动沿用直接执行流程。资源列表刷新失败时保留成功读取的引擎状态，旧资源行仍禁止操作。若引擎状态请求失败，三个引擎命令均不可用，刷新成功后按实际状态恢复。

> **模块归属（2026-10-28）**：容器/镜像/网络/卷编辑、Compose、栈操作协调器、引擎生命周期与 Docker 代理界面归官方模块 `relaxkonos.docker`，默认启用；设置 `Modules:Docker:Enabled=false` 并重启后，`/api/v1.0/docker/*` 与 `server.docker` 能力消失，桌面 Docker Manager 因缺少该能力在启动前被拒绝。**引擎传输本身留在 Core**：应用部署、Docker 运行时安装、Nginx/Mihomo/FRP 与受管运行时下载都直接使用 `IDockerEngineService`、`IDockerRuntimeInstaller`、`IDockerProxyResolver` 与 `IOutboundHttpClientFactory`，禁用管理界面既不会卸载 Docker，也不会让这些下载意外走直连。详见[模块设计实施记录](../architecture/RelaxKonOS.ModulesAndExtensions.Design.md#docker-模块与引擎传输边界2026-10-28)。
停用 Docker 模块时，Core 在同一 SQLite 只读事务中检查主库迁移表和该版本要求的操作表。表名须与迁移定义一致，只接受普通表。缺表、视图、虚拟表、大小写不同、提前出现的后续版本台账或未决记录都会阻止停用。清空预检还要求当前版本的全部台账齐备。修改配置不会清除操作回执。

> **停用门禁（2026-10-28）**：Compose 栈操作账本（`stack-operations.json`）留在 Core，并被 Host 的停用门禁读取。若账本里还有 `Queued`/`Running` 的操作，`Modules:Docker:Enabled=false` 会让 Server **拒绝启动**并打印具体操作 ID 与项目名——先启用模块让协调器把操作对账成 `interrupted`，再停用即可。账本不可读同样按「状态未知」阻止，不会为了允许停用而清账。
>
> 当前状态：**已实现**本机 Engine 状态、容器/镜像/网络/卷列表、容器生命周期与安全的原地重命名，以及网络、卷和容器的只读详情查看。Compose 编排支持项目列表、定义预览、`up` 部署、服务查看、项目级启动/停止/重启/删除，以及**持久 Stack 操作记录**（断开请求、App 被回收或服务端重启后仍可查询结果、按项目互斥、幂等重放与部分失败分类）。编排会展示 Compose 文件来源；点击来源可路由至内置文件浏览器。RelaxKonOS 部署的 Compose 文件与操作账本保存在服务器受管目录，停止后的项目仍会显示。桌面端已接入 Ubuntu Docker Engine 安装与可恢复任务进度；终端、流式统计和审计仍为**设计中**。
>
> - 架构与内置应用边界：[`RelaxKonOS.Architecture.md`](../architecture/RelaxKonOS.Architecture.md)
> - 协议契约规则：[`RelaxKonOS.Protocol.md`](../architecture/RelaxKonOS.Protocol.md)
> - 权限与危险操作：[`RelaxKonOS.Security.md`](../platform/RelaxKonOS.Security.md)
> - 内置应用通用约束：[`RelaxKonOS.BuiltInApplication.Conventions.md`](../development/RelaxKonOS.BuiltInApplication.Conventions.md)

---

## 1. 目标、范围与非目标

受管应用容器、网络和卷由应用部署负责变更。Docker 管理器按实际资源名称和归属标签拒绝直接变更，通过别名提交的容器及网络操作先解析到 Engine ID。管理器创建容器支持命名卷和匿名卷，应用网络、应用卷和宿主绑定挂载由服务端准入拒绝。Compose 预览和部署核对解析后的有效资源名、标签及挂载，部署执行通过校验的解析结果，并单独保留提交源。见[容器应用平台设计](../platform/RelaxKonOS.ContainerApplications.Design.md)。

`RemoteDockerManager`（应用 ID：`relaxkonos.docker`）面向单台 RelaxKonOS Server，覆盖 Docker Engine 的完整日常运维闭环：发现或安装运行时、验证、镜像和容器生命周期、Compose Stack、网络与卷、日志/终端、资源统计、备份与审计。

设计参考了 Portainer 的环境、Stack、模板、镜像仓库与按角色授权的组织方式，以及 Docker Engine 的版本化 API；但 v1 **只管理本机单一 Engine**，不实现 Swarm/Kubernetes、多节点代理或远程 TCP Docker API。

Docker Engine API 本身是面向 daemon 的版本化 REST API；Compose 用于描述多容器服务、网络和卷。[Docker Engine API](https://docs.docker.com/reference/api/engine/) [Compose 文件参考](https://docs.docker.com/compose/compose-file/) [Portainer 文档](https://docs.portainer.io/)

### 1.1 v1 必须交付

| 领域 | 能力 |
|---|---|
| 运行时 | 检测版本、API 兼容性、运行状态、根目录、存储/驱动、Linux/Windows 容器模式、资源与警告；可执行安全预检和受确认的安装/启动/升级流程 |
| 容器 | 列表、搜索、详情、创建、启动、停止、重启、暂停、删除、重命名、复制、日志、资源实时统计、文件/挂载/环境变量/端口/网络查看、受控终端 |
| 镜像 | 搜索/拉取、导入/导出、标签、独立构建（上传 tar）、历史、删除与未使用项清理预览 |
| Stack | 新建、从 Compose 粘贴/上传/受信 Git 源部署、编辑、校验、`up/down/redeploy`、查看服务和变量；保留部署来源与上次成功版本 |
| 网络与卷 | 列表、详情、创建、连接/断开容器、导入/导出卷、删除前依赖检查 |
| 安全与可追溯 | 最小权限、敏感值脱敏、危险操作确认、操作审计、失败可诊断但不泄漏密钥 |

### 1.2 明确不在 v1 范围

- 不开放 `tcp://0.0.0.0:2375`，不把 Docker Unix socket 或 Windows named pipe 转发给 Client。
- 不代替镜像仓库、密钥管理器、CI/CD、Kubernetes 或 Swarm 控制平面。
- 不自动删除容器、镜像、卷、网络或 Docker 数据目录；“清理”一律先生成影响预览。
- 不承诺 Docker Desktop 的安装许可、Windows Server 的容器运行时选择，或任意第三方脚本的安全性。

**部署和工作区授权**

Docker Manager 只适合受信任的管理员使用。工作区的设备角色不能隔离同一台主机上的不同租户。每个账号的登录设备可以获得自己工作区的控制权。请勿将同一 Engine 的管理服务开放给不受信任的账号。

- 服务端先核对会话、账号、工作区和设备。当前会话的 `observer` 和 `controller` 可以读取原生清单、基础列表和统计。
- 写入、主机代理配置、容器详情与日志、卷和网络详情、镜像导出、项目定义及诊断要求 `controller`。还要核对工作区登记的设备、授予时间和有效期。当前登录授予五分钟控制权，过期后需重新登录，刷新令牌不会延长授权。另一个设备接管会使原令牌失去管理权限，注销后原会话也无法继续观察。
- 服务端在访问接口时检查权限。项目评审与提交另外核对会话和修订。独立容器创建和已有容器的七种变更都要求评审和回执。镜像导入仅支持下述单镜像归档。引擎启停使用服务实例评审。独立镜像构建使用客户端选择的上下文归档。已移除直接指定服务器目录和 Dockerfile 的 HTTP 构建入口。只有应用部署的归档工作流可从模板生成构建上下文，按应用 ID 和操作 ID 选择专用目录。
- 创建只使用本地已有的镜像标签、摘要或完整镜像 ID。缺少镜像时须单独评审拉取。只接受本地桥接网络或 none。命名卷须已存在，使用 local 驱动且没有驱动参数。匿名卷写成绝对容器目录。端口使用宿主端口、冒号和容器端口，可指定 127.0.0.1 或 0.0.0.0 及 tcp 或 udp。环境变量要求显式赋值。评审绑定完整草稿和原生修订，客户端用本地草稿补入 change 字段。提交前复核镜像、网络、卷并向本地引擎发送结构化请求。已确认的操作按容器 ID、镜像 ID、网络、卷及 created 状态核实，缺失引擎确认时禁止重发。Docker 卷缺少不可变 ID，外部并发替换仍有检查与执行之间的窗口。

---

## 2. 体验与信息架构

主窗口使用左侧导航和右侧工作区，初始尺寸 `1180 x 760`。没有 Engine 时只显示“开始使用”页；安装、升级、切换容器模式等长任务采用任务抽屉与可恢复进度，不冻结窗口。

```text
概览
├─ 运行时与安装
├─ 引擎控制          启动 / 停止 / 重启整机 Docker 引擎（需确认）
├─ Containers       列表 / 详情 / 创建
├─ Stacks           Compose / 模板 / 部署历史
├─ Images           本地镜像 / 拉取 / 导入与导出
├─ Networks
├─ Volumes
├─ 网络代理          守护进程层与构建层的 HTTP/HTTPS 代理
├─ Registries       仅保存连接元数据；凭据引用安全存储
├─ Events & Audit
└─ Settings         显示、刷新、日志与危险操作偏好
```

容器详情固定分为“概览、日志、终端、检查、挂载、网络、环境、事件”页签。操作按钮按当前状态显示；例如停止中的容器不可重复停止。删除、强制停止、重建 Stack、镜像/卷清理必须展示影响对象、不可逆性和确认文本。

### 2.1 从安装到管理的流程

```text
打开应用 → 连接本地 Engine
   ├─ 成功 → API 版本协商 → 功能探测 → 概览
   └─ 不可用 → 读取平台/虚拟化/磁盘/权限预检
                    ↓
              选择安装方案并阅读影响
                    ↓
         用户确认 + 宿主 OS 提权委托
                    ↓
            安装或启动 → hello-world 验证
                    ↓
              Engine 已连接 → 正常管理
```

安装向导只生成并展示将要执行的计划；执行前要求已授权的管理员会话确认。它不收集 sudo、Windows 管理员或 Registry 密码。任何失败保留步骤结果、已修改组件和官方恢复链接。

### 2.2 平台支持矩阵

| 平台 | v1 管理方式 | 安装策略 | 备注 |
|---|---|---|---|
| Ubuntu 22.04/24.04/26.04 LTS | 本机 Unix socket `/var/run/docker.sock` | 官方 APT 仓库安装 `docker-ce`、CLI、`containerd.io`、Buildx、Compose 插件，分别使用 jammy/noble/resolute | 先检查冲突包、防火墙和现有数据；Docker 文档特别指出 Docker 发布端口会绕过部分 UFW/firewalld 规则，必须在向导中警告。 |
| Windows 10/11 | 本机 named pipe `npipe://./pipe/docker_engine`；应用部署器只接受 Linux 容器模式 | 内置引导要求用户从官方渠道安装已获许可的 Docker Desktop，并选用 WSL 2 后端 | **单交互操作员开发路径**：Docker Desktop 所有者、Server 进程和登录的宿主账户必须是同一 Windows 用户；不建议在任意 WSL 发行版中手工安装 Docker Engine。 |
| Windows Server | 管理已安装且经能力探测合格的本机 Engine-compatible runtime | **不自动安装**；运行时供应商、容器模式与许可由管理员明确选择后再增加专用安装提供方 | 防止将桌面安装器误作为生产服务器自动部署方案。 |

Ubuntu 方案以 Docker 官方安装文档为唯一命令来源；该文档要求先移除冲突包，推荐官方 APT 仓库，并以 `hello-world` 验证。[Docker Engine on Ubuntu](https://docs.docker.com/engine/install/ubuntu/) Windows 端 Docker Desktop 的安装需要选择 WSL 2 或 Hyper-V 后端。[Docker Desktop on Windows](https://docs.docker.com/desktop/setup/install/windows-install/)

桌面端连接 Linux 服务器且状态为 `docker.not_installed` 时，点击顶部状态按钮会确认安装影响，再向通用安装 API 提交 `DockerInstallationRequest(Confirmed: true)`。底部显示安装进度、操作日志与可恢复任务，完成后刷新 Docker 状态。

自动安装仅支持 Ubuntu 22.04/24.04/26.04 的 x64/ARM64 主机，需已部署特权 Helper 并通过 `--docker-access` 授权 Server 服务账户；其他 Linux 发行版由服务端拒绝。首次授予 Docker 组权限后可能需要重启 RelaxKonOS Server，界面保留对应提示。

Windows 10/11 的 Docker 不可用时，Docker Manager 的状态按钮会直接打开内置引导：检查 WSL 2/虚拟化，安装并启动 Docker Desktop，选择 WSL 2 backend，确认 Linux containers 模式，然后刷新 Engine 状态。

该引导不自动安装 Docker Desktop、启用 WSL、接受第三方许可或配置 Windows Server。Docker Desktop 的 WSL 2 容器与镜像不跨 Windows 用户共享；它不是供服务账户或另一名 RelaxKonOS 登录用户代管的系统 Engine。

开发时必须用 Docker Desktop 所有者启动 Server，并用该同一宿主账户登录；不同账户只能做不含 Docker 的 Helper/文件边界测试。Windows Docker Desktop 路径用于开发、个人自托管和验证；无人值守或生产部署优先使用独立 Linux 主机或 VM。

---

## 3. 架构

```text
RemoteDockerManager (Client 本地 UI)
   │ IRemoteDockerClient / HTTPS + JWT
   ▼
Docker endpoints (RelaxKonOS.Server)
   │ 授权、验证、审计、任务编排
   ▼
IDockerEngineService ── IDockerRuntimeInstaller ── IDockerComposeService
   │                         │                         │
   ├─ Docker Engine API       └─ UbuntuInstaller /      └─ 受限 docker compose
   │  Unix socket / pipe         WindowsGuidedInstaller    命令执行器
   └─ API 协商、流式日志/统计/事件
```

### 3.1 服务端边界

- `IDockerEngineService` 是唯一可访问 Docker 的业务边界，封装 API 版本协商、列举、生命周期操作、stream 和错误映射。
- `IDockerComposeService` 只接受结构化 `StackDefinition`，在服务器受控工作目录写入 Compose 源文件，调用经过白名单构造的 `docker compose` 子命令；不得拼接用户 shell 字符串。已部署的 Compose 源默认放在 Linux `/var/lib/relaxkonos/docker-compose`、Windows `C:\\ProgramData\\RelaxKonOS\\docker-compose`，绝不写入安装目录或项目源码；管理员可通过绝对路径配置 `DockerCompose:DataDirectory` 覆盖。开发环境默认使用当前用户的 LocalApplicationData 目录。
- `DockerStackOperationCoordinator` 是 `IDockerComposeService` 的**唯一调用方**：端点只提交请求和读取记录，执行、幂等、按项目互斥、结果分类与重启核对都归它。任何绕过协调器直接调用 Compose 的路径都会重新引入“HTTP 断开即失去结果”的问题。
- `IDockerRuntimeInstaller` 返回 `InstallationPlan`，再由独立的受提权宿主操作执行器运行。安装器永远不能自行提升权限。
- Linux socket、Windows named pipe、CLI 路径和平台判断全部封装在 Provider 内；Endpoint、Client 和 ViewModel 不出现平台分支或 Docker CLI 命令。
- Docker 原始错误转为稳定问题码，例如 `docker.not_installed`、`docker.permission_denied`、`docker.api_incompatible`、`docker.conflict`，细节仅写入管理员审计。

### 3.2 协议与端点

`DockerModule.MapEndpoints` 注册 13 条普通读取、21 条受管理权限保护的读取和 32 条 POST。下表中 manage 同时需要读取和管理权限。完整清单由 [DockerComposeHttpChecks](../../Tests/Server/RelaxKonOS.Server.Tests/DockerComposeHttpChecks.cs) 直接枚举正式模块注册结果，检查 HTTP 方法、路径、重复项、匿名访问和授权策略。已安装且未隔离的模块使用相同的路由注册。检查范围仅限 Docker 管理模块，不包括其他领域经宿主内部接口执行的部署、镜像构建或软件安装。

请求和响应类型、枚举与路由常量见 `Shared/RelaxKonOS.Protocol/Docker/`。

| 方法 | 路由 | 权限 | 说明 |
|---|---|---|---|
| GET | `/api/v1.0/docker/status` | `server.docker.read` | 状态、能力、安装建议，不含密钥 |
| GET | `/api/v1.0/docker/inventory` | read | 原生资源清单和修订 |
| GET | `/api/v1.0/docker/resolutions/pending` | manage | 列出原设备未确认的资源类型和操作号 |
| POST | `/api/v1.0/docker/resolutions/review` | manage | 按原号核对当前原生效果 |
| POST | `/api/v1.0/docker/resolutions/apply` | manage | 明确接受现状，原操作成功标志保持为假 |
| GET | `/api/v1.0/docker/inventory/catalog` | read | 同一 Engine 上的完整容器、镜像、网络和卷显示清单 |
| GET | `/api/v1.0/docker/containers/{id}` | manage | 容器详情，托管容器不返回环境变量 |
| GET | `/api/v1.0/docker/containers/{id}/stats` | read | 容器资源使用情况 |
| POST | `/api/v1.0/docker/container-creations/review` | manage | 评审本地镜像、网络和卷，不回显命令或环境变量 |
| POST | `/api/v1.0/docker/container-creations/apply` | manage | 原始草稿、评审及显式确认 |
| GET | `/api/v1.0/docker/container-creations/operations/{operationId}` | manage | 同设备按原号查询，核验创建 ID |
| POST | `/api/v1.0/docker/container-changes/review` | manage | 核对独立容器并签发限时评审 |
| POST | `/api/v1.0/docker/container-changes/apply` | manage | 按评审提交并回读运行状态 |
| GET | `/api/v1.0/docker/container-changes/operations/{operationId}` | manage | 按原操作号查询回执 |
| GET | `/api/v1.0/docker/containers/{id}/logs` | manage | 读取有限尾部，禁止读取应用托管容器日志 |
| GET | `/api/v1.0/docker/stacks` | read | Compose 项目列表；`stacks/{name}/services` 读取项目服务 |
| GET | `/api/v1.0/docker/stacks/{name}/definition` | manage | 读取项目定义 |
| POST | `/api/v1.0/docker/compose/source` | manage | 选择源文件并核对预期修订 |
| POST | `/api/v1.0/docker/compose/review` | manage | 核对来源引用和服务影响 |
| POST | `/api/v1.0/docker/compose/apply` | manage | 提交已评审的变更 |
| GET | `/api/v1.0/docker/compose/operations/{operationId}` | manage | 查询原回执 |
| POST | `/api/v1.0/docker/compose/drafts/review` | manage | 用服务端的 `docker compose config --format json` 解析定义，返回服务/命名卷/网络与 `definitionVersion`。**不落地任何改动**，是操作者批准的对象 |
| POST | `/api/v1.0/docker/compose/drafts/apply` | manage | 提交部署（携带 `definitionVersion` 与 `Idempotency-Key`），返回 `202` + 持久操作记录 |
| POST | `/api/v1.0/docker/compose/projects/{name}/{action}/review` | manage | start/stop/restart/delete/discard 返回项目修订、资源计数和五分钟评审凭据 |
| POST | `/api/v1.0/docker/compose/projects/{name}/{action}/apply` | manage | 提交评审、明确确认与 `Idempotency-Key`，返回 `202` 和持久操作记录 |
| GET | `/api/v1.0/docker/stacks/{name}/operations`、`.../operations/active` | read | 项目操作历史（最新在前）与当前活动操作 |
| GET | `/api/v1.0/docker/stack-operations/{id}` | read | 单次操作记录 |
| GET | `/api/v1.0/docker/stack-operations/by-request` | read | 按当前发起者及请求键查询 |
| GET | `/api/v1.0/docker/stack-operations/{id}/diagnostics` | manage | 脱敏、限长并标记截断的诊断输出 |
| POST | `/api/v1.0/docker/stack-operations/{id}/cancel` | manage | 请求取消；仅仍在活动的操作可取消 |
| GET | `/api/v1.0/docker/image-exports/{imageId}` | manage | 以完整镜像 ID 导出可评审的无标签归档 |
| POST | `/api/v1.0/docker/image-builds/review` | manage | 核对上传内容、基础镜像与输出标签 |
| POST | `/api/v1.0/docker/image-builds/apply` | manage | 在本机引擎构建已评审上下文 |
| GET | `/api/v1.0/docker/image-builds/operations/{operationId}` | manage | 核实原生镜像 ID 与上下文摘要 |
| POST | `/api/v1.0/docker/image-imports/review` | manage | 校验本地镜像 ID、归档和各层摘要 |
| POST | `/api/v1.0/docker/image-imports/apply` | manage | 仅加载评审过的单镜像，不赋予标签 |
| GET | `/api/v1.0/docker/image-imports/operations/{operationId}` | manage | 按原操作号核对引擎确认和原生镜像 |
| POST | `/api/v1.0/docker/image-pulls/review` | manage | 按账户镜像源评审单一标签或摘要 |
| POST | `/api/v1.0/docker/image-pulls/apply` | manage | 核对原评审与确认，按操作号提交 |
| GET | `/api/v1.0/docker/image-pulls/operations/{operationId}` | manage | 查询原回执，使用记录的仓库核实摘要 |
| POST | `/api/v1.0/docker/image-removals/review` | manage | 检查完整镜像 ID、引用和归属 |
| POST | `/api/v1.0/docker/image-removals/apply` | manage | 确认后按 ID 删除，保留父层 |
| GET | `/api/v1.0/docker/image-removals/operations/{operationId}` | manage | 按原操作号核实结果 |
| POST | `/api/v1.0/docker/network-creations/review` | manage | 核对名称和驱动，签发五分钟评审 |
| POST | `/api/v1.0/docker/network-creations/apply` | manage | 提交评审并核对引擎分配的 ID |
| GET | `/api/v1.0/docker/network-creations/operations/{operationId}` | manage | 同设备按原号查询创建回执 |
| GET | `/api/v1.0/docker/networks/{id}` | manage | 网络详情 |
| POST | `/api/v1.0/docker/network-removals/review` | manage | 核对本地独立网络和引用，签发五分钟评审 |
| POST | `/api/v1.0/docker/network-removals/apply` | manage | 确认后按完整 ID 删除并验证 |
| GET | `/api/v1.0/docker/network-removals/operations/{operationId}` | manage | 回查同一设备的删除回执 |
| GET | `/api/v1.0/docker/volumes/{name}` | manage | 卷详情和占用情况 |
| POST | `/api/v1.0/docker/volume-changes/review` | manage | 核对卷和容器引用，签发五分钟评审 |
| POST | `/api/v1.0/docker/volume-changes/apply` | manage | 确认后创建或删除独立卷 |
| GET | `/api/v1.0/docker/volume-changes/operations/{operationId}` | manage | 同设备按原操作号回查 |
| GET | `/api/v1.0/docker/proxy` | read/manage | DockerProxyStatusDto，含偏好 revision，禁止缓存 |
| POST | `/api/v1.0/docker/proxy/review` | read/manage | DockerProxyReview，仅 operationId、revision、expiresAt、reviewId |
| POST | `/api/v1.0/docker/proxy/apply` | read/manage | DockerChangeReceipt，成功后重新读取状态 |
| GET | `/api/v1.0/docker/proxy/operations/{operationId}` | read/manage | DockerChangeReceipt，核实已确认变更，不重发命令 |
| POST | `/api/v1.0/docker/engine-changes/review` 和 `/apply` | `server.docker.manage` | 整机引擎实例的短期评审与确认 |
| GET | `/api/v1.0/docker/engine-changes/operations/{operationId}` | `server.docker.manage` | 读取原操作回执，不重执行 |

长任务（拉取、构建、部署、导入导出、安装）返回 `OperationId`，以通用 SignalR 任务通道推送阶段、百分比、可本地化消息键和终态。日志与终端必须设置最大帧、速率限制、取消和断连清理；浏览器/客户端不保留 raw Docker stream。

**Compose 操作不依赖推送通道**：它由 `DockerStackOperationCoordinator` 在发起请求的 HTTP 调用之外执行，结果写在宿主上的 `stack-operations.json`（与 Compose 源同目录，原子替换 `*.tmp` → `File.Move`）。SignalR 只是可用时的加速手段——没有它（例如 Android 客户端）客户端按持久记录轮询即可拿到同一答案，断线或服务端重启后也能补读。

### 3.2.1 持久 Stack 操作的语义边界

- **偏移/结果的唯一真相是服务端记录**，客户端不从自己的请求推断“部署成功”。
- **幂等键绑定请求指纹**：`Idempotency-Key` 相同但请求不同（例如换了一份 YAML）返回 `docker.stack_idempotency_conflict`；不会把一次批准套用到另一份文档。桌面客户端在回执未知时为同一项目和定义版本的重试复用键，请求变了就换键。直接收到回执或通过原请求查到对应回执后，后续主动发起的新操作使用新键。核实到排队或运行状态时，编辑器保留草稿并等待再次核实，不允许重复提交。
- **按原请求核实回执**：`GET /api/v1.0/docker/stack-operations/by-request` 携带原 `Idempotency-Key` 请求头，按主机、账号、工作区和应用标识共同确定发起者，只查询现有账本，不创建或重放操作。同一范围可换设备和登录会话，不按旧账号单字段回查。项目历史及按操作编号读取仍遵循原有读取策略。404 不能证明原请求从未提交：请求可能仍在处理，旧终态记录也可能超过账本保留上限。
- **草稿版本**。控制者先调用 `compose/drafts/review`。桌面与手机只提交已显示的 `definitionVersion`，编辑后必须重新评审。这个不透明值绑定项目名、文档、Engine ID、目录、已有源文件与解析结果摘要、容器 ID 及状态、网络和卷集合。缺版本拒绝 428，文档变更拒绝 409。工作线程和执行器复核目标，漂移时回执为 `docker.stack_definition_changed`。同幂等键和请求仍可查询原回执。
- **项目操作**。桌面和 Android 均先显示当前项目、动作、修订和容器、网络、卷数量。评审绑定会话、项目、动作及修订。修订包含引擎、项目定义与归属、原生成员和容器运行时间。执行前重新观察，原地重启也使旧评审失效。查询既有请求请使用原幂等键，切勿自动重新评审后重发。
- **归属与清理**。服务端只从自己的项目目录读取 `compose.source.yaml` 和 `compose.resolved.yaml`，核对 `compose.receipt` 和成员配置路径。不得从容器标签读取任意路径的内容。原文件丢失、来源不一致或缺回执的旧项目仍可在清单中观察，拒绝草稿覆盖和项目级操作。删除需明确确认，只用已核验的本地定义执行 `down`。不按标签强删，也不请求清理孤立服务、命名卷和外部网络。文件发布中断导致三份内容不一致时阻断后续修改，需核查实际资源。Engine 与文件系统之间没有跨系统事务。
- **按项目互斥 + 全局并发上限**：同一项目同时只有一个活动操作（`docker.stack_operation_conflict`）；`DockerCompose:MaximumConcurrentOperations`（默认 2）限制不同项目同时执行的数目。
- **结果是观察到的服务状态**，不是命令退出码。命令成功但服务未达目标状态，或命令失败但有容器残留，都是 `partialFailed`；`RecoveryProblemCode` 只在需要操作者决策且能补充 `ProblemCode` 时出现，二者永不同值。**不声称整组原子回滚**；恢复旧定义也不等于回滚数据迁移。
- **重启核对不重放**：进程停止时仍活动的操作在下次启动被核对为 `interrupted`（`docker.stack_interrupted`），记录观察到的服务并给出恢复动作；引擎失联绝不上报为成功。
- **删除项目保留命名卷**：`compose down` 不带 `--volumes`；卷引用与 `docker.volume_in_use` 见 §3.3。

### 3.3 持久化边界

Docker Engine 仍是容器、镜像、卷、网络和运行状态的数据来源；RelaxKonOS 不复制这些实体到 SQLite。SQLite 仅保存：

- Stack 草稿、已部署 Compose 内容的加密版本快照、来源和部署结果；
- Registry 配置元数据及对 OS 安全存储中机密项的引用；
- 用户偏好、可恢复任务摘要和审计记录；
- `docker_proxy_settings`（宿主全局单行表，`CHECK(settings_id = 1)`）中的 Docker 代理偏好；代理 URL 可能内嵌 `user:pass@`，故经 DataProtection（purpose `RelaxKonOS.Docker.ProxySettings.v1`）加密后落库，`no_proxy` 与各开关明文保存。见 §3.5；
- 管理器不保存 Docker socket、daemon TLS 私钥、Docker Desktop 账户令牌或明文 `.env` 秘密。

### 独立删除已下线项目的源文件

第 6 阶段离线清理在最后一次平台预检后重新核对整个项目文件集和目录身份，再检查授权与取消状态，随后标记删除开始。Windows 在同一次引擎检查的两次清点间比对卷返回的元数据、容器与网络标签和容器挂载，任一变化均拒绝。相同名称和完全相同的元数据不能证明卷从未重建。删除按文件执行，开始后仍可能部分失败。见[预检与本机受阻记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#compose-preflight-1107)。

桌面 Docker 编排页允许输入已下线项目的准确名称，评审并单独删除平台为该项目保存的三份文件。项目 `delete` 仅执行 `compose down` 并保留源文件。清空平台不会自动发起 `discard`，也不会替用户移除卷或网络。

1. 控制者调用 `POST /api/v1.0/docker/compose/projects/{name}/discard/review`。在当前配置的受保护根目录下，项目必须只有 `compose.source.yaml`、`compose.resolved.yaml` 和 `compose.receipt`，且凭据与项目名及两份内容一致。凭据是内容校验值，目录的写权限仍须限制在可信身份。拒绝应用保留名、工作目录、链接、跨挂载子目录、额外条目、缺失与不匹配的文件。
2. [模块](../../ServerModules/RelaxKonOS.ServerModule.Docker/DockerComposeExecutor.Discard.cs)限定本地 Docker 端点。要求同名项目没有任何容器、网络或卷。检查其他容器的配置路径、工作路径、绑定挂载和本地卷的绝对设备路径，拒绝目录重叠。单次最多核查 4096 个容器和 4096 个卷，清单变化或读取失败时停止。核查只覆盖所选 Engine 可见的路径，不能排除其他 Engine、外部存储别名或宿主外部程序的并发修改。
3. 确认后向同一路径的 `apply` 提交评审与独立的幂等键。[Core](../../RelaxKonOS.Server/Docker/ComposeSourceRemoval.cs)核对登录、评审有效期、引擎、目录与文件身份和内容摘要。按项目互斥，提交后不支持取消。按文件核对删除，最后只移除原项目空目录，保留操作账本。重试同一请求返回原回执。进入文件删除后失败按部分失败处理，残缺文件集不再发放评审，须人工核实。平台清空仍须重新预检。在线操作的凭据不能用于第 6 阶段。

### 卸载时删除 Compose 项目源文件

在 Linux 系统版、Windows 系统版和 Windows 个人版中，若 Server 和卸载器均有本机 Docker 访问权限，控制者可逐个评审已下线项目的源文件，明确授权在保留平台数据卸载时一并移除。项目容器、网络、卷必须已由操作者单独处理。此操作不调用 `down`。支持平台数据树内的 `docker-compose`、`compose` 和主库登记的自定义 Compose 根目录。整个操作台账必须可核实且全部已结案。台账、目录和文件身份以及内容修订都会参与评审。

[Windows 个人版第 669 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-compose-669)已在非提权桌面用只读模拟管道验证项目卷引用阻止卸载、两个项目按序移除、未选项目及台账保护和重装后授权重放拒绝。[本机管道复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#compose-recheck-1147)在清单核验阶段受阻，真实卸载仍待验证。

桌面 Docker 管理的 Compose 页可按移除顺序输入 1 至 16 个已下线的不同项目名，以半角逗号分隔。直接在线删除仍限一个项目。选择“授权卸载时删除”。逐项确认项目、修订摘要和计划号。所有项目确认后才会签发授权。任一项签发异常均不显示整批授权码，并尝试撤销所有已取得且与目标匹配的授权。改名或刷新后须重新评审。客户端容许签发端时钟最多快 5 秒，提交的到期时间保留服务端原值。评审和授权码显示共用本机最长 5 分钟的期限，服务端期限更短时以较早者为准。一次性授权码默认隐藏，只在原控制者仍具备读取和管理权限时按需显示。关闭后尝试撤销未用授权。签发或撤销结果不明时，先查卸载回执并等待到期，客户端不会自动重试。

1. `POST /api/v1.0/docker/compose/sources/{name}/uninstall/review` 返回项目名、计划号、修订、评审凭据和有效期。凭据绑定原登录会话和卸载用途，有效期五分钟。
2. 确认后向同目录的 `authorize` POST 原始 `review` 和 `confirmed: true`。返回的 `authorizationId` 仅用于[卸载器](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)的 Linux 参数 `--compose-authorizations` 或 Windows 参数 `-ComposeAuthorizations`。实际到期时间还受登录及控制租约约束。新授权覆盖同一项目旧授权。撤销时向 `POST /api/v1.0/docker/compose/sources/uninstall/revoke` 提交 `authorizationId`。避免把授权值放入日志或 URL。
3. [卸载协调器](../../RelaxKonOS.Server/Stateless/OfflineBusinessRemoval.cs)先验证选择、主库归属和引擎状态。Core 排空后复查控制权并封存授权。停服后必须重新取得本机 Engine 状态，核对同一引擎、零引用及文件、操作账本证据。离线执行时，整批安全检查结束后再读取一次引擎，要求与检查前的引擎修订、零引用结果一致，再核对项目文件、根目录登记、台账和授权。Windows 在同一个管道连接上完成这两次观察，共 16 次 GET，共用原超时预算。第 6 阶段回执目标为 `docker.compose-sources.` 加项目名 SHA-256 的前 32 位小写十六进制字符。授权仅允许使用一次。删除中断时应先核实文件和回执，不能推定已回滚。重新启动 Server 会撤销未用授权。
4. 卸载器接收一份以半角逗号分隔的授权码列表。每个项目必须各自取得授权，与其他非浏览器记录共用 16 个名额。不能用同一项目的新旧授权重复选择。按列表顺序执行，停服前任一授权无效会拒绝整批。执行中遇到失败则停止，先前已完成的删除不会回滚，未执行项在重启后需要重新授权。桌面授权窗口按输入顺序显示项目和计划号，按最早期限关闭。选择显示后可直接复制以逗号分隔的整批授权码，关闭会逐项尝试撤销。接口调用者也须在同一有效控制会话中分别取得授权。
5. 仅保留数据卸载允许使用该授权。不得与 `--remove-data` 或 `--resume-plan` 合并。重装后须重新预检平台清空。平台数据树外的目录和 Linux 个人版不接受这项授权。

Windows 在线评审和签发要求系统版的服务账号或个人版的安装所有者已选中本地 `npipe:////./pipe/docker_engine`。[引擎复核](../../RelaxKonOS.Server/Docker/WindowsComposeUninstall.cs)只通过此管道读取信息，卸载器不会执行 Docker CLI，个人版安装所有者必须能在不提权的情况下读取该管道。每次观察在同一连接上读取两轮容器、网络和卷，并比较前后引擎 ID。项目标签、配置路径、工作目录或挂载重叠都会阻止删除。无法证明引用范围的虚拟机内部路径、重定向目录、有设备选项的卷、非本地驱动、清单警告及连接更换也会阻止删除。仅在删除前完成核对，不会冻结其他 Docker 客户端。

### 平台清空时保护 Compose 源文件

Core 在 HostGlobal 迁移 43 建立 `docker_compose_roots`。启动时将平台数据树内的自定义 `DockerCompose:DataDirectory` 登记为相对路径，最多 128 项。删除配置或关闭模块不会撤销已有登记。登记表不保存 Compose 文件内容，不构成删除许可。

清空预检和停服后的复核都检查 `docker-compose`、`compose` 和已登记的目录。已登记的自定义目录下有源文件、预览残留或其他未知内容时，返回 `retained=docker.custom-compose.sources`。未决操作、台账无法核实或路径异常时阻止清空。只有已结案的操作历史和空目录可以随平台数据清空。目录身份与台账摘要参与卸载计划修订。保留卸载不会删除这些文件。需先单独交接来源，核对工作负载和持久化路径，再重新评审清空。平台数据树外的独立目录和升级前已弃用且从未登记过的旧目录须人工核对。

**Stack 操作账本**不走 SQLite，而是宿主上的 `stack-operations.json`，与 Compose 源同目录（`DockerCompose:DataDirectory`，`DockerComposePaths` 是两者唯一的路径来源）：

- 记录 200 条操作与 1000 条审计（先淘汰最旧的**终态**操作，活动操作永不被裁剪），审计行随后按仍在册的操作过滤，因此不会出现指向已消失操作的审计；
- 按项目取历史、按 `Idempotency-Key` 的哈希查重放、按项目哈希做互斥；操作者只存 SHA-256 引用，ID 和幂等键都不落原文；
- 诊断输出在写入口即用 `ProxyLogSanitizer` 逐行脱敏、单行限 512 字符、最多保留末 120 行；丢弃了行首就写入 `DiagnosticsTruncated`，读者不会把日志尾部误当全量；
- 单次写入是 `*.tmp` 写完 `Flush(true)` 后 `File.Move(overwrite)`；写失败即整库 fail-closed（`docker.stack_store_unavailable`），不会留下半份账本；
- 打开时校验每条记录的结构（GUID、项目名、枚举、四类 64 字符引用、服务字段长度上限），任一不合法按不可用处理而不是带着坏数据继续运行。

**卷保护**。详情通过 `docker ps --all --filter volume=<name>` 列出引用。评审和提交直接检查同一引擎全部容器的挂载，已创建和已停止的容器也算占用。`compose down` 不带 `--volumes`，所以删除项目后卷仍在。

容器日志合并 Docker CLI 的 stdout/stderr，有统一 UTC 时间前缀时按前缀排序，再保留请求尾部；单行最多 512 字符，裁剪或可能截尾时 `Truncated` 为 true。

资源读取采用完整当前事实：容器/镜像/网络/卷列表与统计的 CLI 失败返回 `503` 及实际问题码，不伪造成功空集合；成功但表格列数错误或缺少 ID 同样拒绝。卷引用查询失败禁止继续删除。容器、网络、卷 inspect 的所有权标签必须为当前 Docker 的对象或显式 null；缺失/损坏不能解释为无所有者。`DockerNetworkDetailsDto.Labels` 是共享 REST 必需字段，桌面详情显示该字段。镜像删除接受 Engine 列表提供的完整 `sha256:` + 64 位十六进制 ID，名称/镜像引用拒绝以 `-` 开头的选项文本。

### 3.4 Docker Hub 镜像源

镜像源在 Docker 管理器的“镜像源”页面按 RelaxKonOS 账户配置，而不是写入宿主机的全局 `daemon.json`。用户可维护多个 HTTPS、Docker Hub 兼容的 registry host，并选择其中一个或“默认”。

评审只接收 imageReference。服务端使用当前账户选择，将 mysql:8.4 解析为 docker.io/library/mysql:8.4 或选定镜像源下的 library/mysql:8.4。显式指定的其他仓库保持原样。根据 [Docker Engine v1.47 的 images/create 参数](https://github.com/moby/moby/blob/v27.5.1/api/swagger.yaml#L8692-L8707)，省略标签时显式提交 latest，避免拉取全部标签。摘要单独作为选择器，不能同时指定标签。

桌面显示请求的引用、评审修订和操作号，确认后再提交。原 POST images/pull 已移除。评审绑定会话、Engine 身份、实际仓库、当前镜像 ID、标签和仓库摘要。派发前重读，选源变化或原标签指向别处时拒绝。经识别的应用托管镜像禁止覆盖。使用本机 Engine 套接字，未接入私有仓库凭据助手。

主机迁移 34 增加独立加密拉取台账。未决拉取和移除互斥，未决操作阻止模块停用和清空。只有 Engine 返回完整的成功进度流、持久化摘要确认并从同一仓库的原目标回读匹配摘要后才标记 verified。失去确认的请求不得重发，已记录确认但缺少最终结果时，原号查询只读取本机 Engine。镜像源切换后仍核对原仓库。无持久化确认时仍需人工核实。不承诺阻止外部操作者在最后核验与派发之间更改标签。

拉取结束帧中的镜像引用必须与评审后的实际目标一致。若 Engine 在进度开始前返回单条 500 错误，或下载中以互相匹配的 error 与 errorDetail.message 结束，须等响应完整结束，再核对目标镜像仍与评审时相同。两项均满足才返回 refused，客户端可以重新评审。截断、冲突、摘要后报错、目标变化或回读失败保留待核实状态。回执不保存仓库错误原文。拒绝只针对目标镜像引用，无法证明引擎缓存没有下载过镜像层。

### 3.5 网络代理

在只能经代理出网的环境中，Docker 需要两处独立的代理配置，二者使用完全不同的宿主机制，因此状态按层分别报告，而不是合并成一个“代理已启用”布尔值：

| 层 | 作用 | Linux | Windows（Docker Desktop） |
|---|---|---|---|
| `Engine`（守护进程层） | 镜像拉取等守护进程自身的出网 | 写 `/etc/systemd/system/docker.service.d/http-proxy.conf` drop-in，再 `systemctl daemon-reload` + `try-restart docker.service` | Docker Desktop 忽略 `daemon.json`，改为编辑 `%APPDATA%\Docker\settings-store.json`（键 `ProxyHTTPMode`/`OverrideProxyHTTP`/`OverrideProxyHTTPS`/`OverrideProxyExclude`），前后 `docker desktop stop`/`start`，写后回读该文件校验取值确实落盘 |
| `Build`（构建层） | `docker build` 的构建期出网 | Server 在 `docker build` 上追加**无值** `--build-arg`（`HTTP_PROXY`/`http_proxy`/`HTTPS_PROXY`/`https_proxy`/`NO_PROXY`/`no_proxy`），代理值放在该子进程的环境变量里；不写宿主文件、不进镜像 `Config.Env`、不出现在命令行 | 同左（`docker build` 的机制与平台无关） |

Linux 系统版从 131 版开始对守护进程的代理配置执行以下检查。

- 只有内置 Helper 创建的单一 http-proxy.conf 可替换或移除。创建需要独占目标位置，不能覆盖管理员配置。现有文件须为 root 所有、权限 0600、单一硬链接。Helper 通过扩展属性 user.relaxkonos.docker-proxy 核对设备号、inode 与文件内容。文件系统须支持扩展属性及 renameat2。缺少属性的旧文件、手工复制的文件、额外配置与被改动的文件均须先由管理员核实。只含代理变量的管理员配置仍可参与软件包身份核验，该核验不授予编辑权。
- Helper 和引擎启停共用互斥锁。DockerEngineProxyObservation 返回运行实例、目录与原生文件合成的修订值及配置存在标志。DockerEngineConfigureProxy 必须带上该修订值，缺失或不匹配就拒绝写入。替换或移除时先固定目录和文件身份，再原子交换或移走，核对新旧文件后才清理。遇到交换结果不明时保留现场。重新加载后核对单元、实际加载路径和服务实例，已在运行的服务才尝试重启。引擎已停止时拒绝发布。原生移除失败时保留偏好，结果不明时锁定操作供核实。重载或重启失败后可能需要人工核对磁盘与活动状态。
- Linux 守护进程层拒绝带 @ 的代理地址，以免将内嵌凭据写入 systemd 环境。另行配置的构建和下载代理不受该限制。代理接口响应禁止缓存。关闭已应用的引擎层需要显式确认。保存和清除均使用评审接口。

- **代理来源**：`Custom`（运维填写 URL）或 `ManagedProxy`（复用内置代理运行时，即 mihomo 的 mixed-port 监听）。内置来源不落库任何 URL，避免切回自定义时复活过期值；解析时对 `127.0.0.1:{MixedPort}` 做 TCP 监听探测，不可达则判定失败关闭（`docker.proxy.problem.managed_proxy_unavailable`），不会把守护进程指向无人监听的端口。
- **单一解析器**：`IDockerProxyResolver` 是两层唯一的取值来源（带 5 秒缓存 + 保存后 `Invalidate`），原生写入和偏好落库分步执行。两步之间中断时须核对未决操作，不能假定状态一致。
- **构建层无须宿主操作**：`DockerCliEngineService` 在 `docker build` 上追加**无值** `--build-arg HTTP_PROXY`（六种拼写），代理值由同一次解析写入该子进程的环境变量。两半必须成对使用（`DockerBuildProxy` 是唯一实现），无值写法让 `docker` 自己从环境变量取值，因此凭据不会出现在命令行（`ps`、任务管理器、shell 历史都看不到），也不会像 `--build-arg NAME=value` 那样被带进进程列表。该层不写宿主文件，也不写入镜像的 `Config.Env`。只有 build 命令会读代理配置，其余 docker 命令保持继承环境不变。`docker compose` 栈路径**不在覆盖范围内**，原因见本节末。
- **凭据处理**：代理 URL 可能内嵌 `user:pass@`。服务端加密存储；**返回界面时不做掩码** —— 已保存的偏好与守护进程自报的有效值都原样返回，只在日志、审计、问题码与层诊断中经 `DockerProxyValidation.MaskProxy` 去掉 userinfo。掩码只面向“非操作者”的读者：若把掩码值回填进表单，下一次保存就会把真实凭据改写成 `***`，等于损坏配置。特权 Helper 也从不回显收到的值（读回校验用文件内容比对而非 `systemctl show`，后者会打印环境变量）。
- **宿主全局**：Docker daemon 是机器资源而非租户资源，故配置为单行表、以最后一位获授权写入者为准，不采用镜像源的每用户模型；`updated_by` 仅用于可追溯。
- **确认与回读**。用 GET 返回的 `revision` 构造 `{action, expectedRevision, settings}`。`save` 须提供全部九个设置字段，`clear` 必须显式传 `settings: null`。评审只返回操作号、快照修订值、到期时间和签名。客户端显示影响提示，确认后将原草稿作为 `review.change` 加回并传 `confirmed: true`。五分钟后或偏好、控制权、受管来源、原生事实变化时须重新评审。
- **中断恢复**。写入前将操作预留到 `docker_proxy_operations`。加密记录不含代理地址或绕过名单的原文。仅安装引擎层或移除已接管引擎层时才写宿主，原生操作接受后再保存或删除偏好。验证需要匹配确认时的偏好修订值。涉及引擎层时还须验证原生版本更替和配置存在性，安装时须确认活动层生效。只凭当前状态不能补造缺失的确认。客户端收到 `verified` 后重新读取状态，响应丢失时按原号核实。`dispatching` 和 `reconcile` 不代表成功，未决时阻止冲突写入、停用及数据清空。
- **读取 Docker Desktop 自身的配置**：Docker Desktop 始终让守护进程连到它自己的内部代理（`docker info` 报 `http.docker.internal:3128`），并把该内部代理的上游动态指向运维填写的地址。因此守护进程的自报值在该平台**永远看不到真实上游**。`IDockerDesktopProxyReader` 直接读取 `settings-store.json` 的 `ProxyHTTPMode` 与 override 键，页面单独展示“Docker Desktop 正在使用的代理”，并提供一键导入表单。
- **“已写入”不等于“已生效”**：守护进程层写入成功后状态先为 `RestartRequired`，再由回读判定。判定依据按平台区分：
  - **Docker Desktop**：以 `settings-store.json` 中实际保存的上游是否等于解析值判定（比较前归一化首尾空白、末尾 `/` 与大小写）。相等 → `Applied`；manual 模式但上游不同 → `RestartRequired` + `docker.proxy.detail.desktop_upstream_differs`；仍是 `system` 模式 → `RestartRequired` + `docker.proxy.detail.desktop_restart_pending`。这样不会因为“守护进程报了个非空代理”（那个代理其实是 Docker Desktop 的内部中转）而误判为已生效。该判定不依赖守护进程是否在运行。
  - **原生 Linux**：只有 `docker info` 回报非空 `HttpProxy`/`HttpsProxy` 才升级为 `Applied`，否则 `RestartRequired`。
- **为什么 Docker Desktop 改代理不需要重启引擎**：Docker Desktop 的 vpnkit 内部代理会在上游变更时**动态重配**，而守护进程指向的地址（内部代理）始终不变，所以引擎进程不需要重启（Docker 官方《How Docker Desktop Networking Works Under the Hood》即此结论）。相对地，原生 Linux 守护进程是从 systemd 单元的启动环境读取 `HTTP_PROXY`，属于启动期配置，必须重启 `docker.service` 才生效。本功能在 Windows 上因此只需重启 Docker Desktop 应用本身；这一步不可省略的原因不是引擎，而是**该应用在退出时会用内存中的设置覆盖 `settings-store.json`**，所以必须先停它再写、写完再启动。无法停止时拒绝写入。文件已写入但应用未能重新启动时，尝试恢复并提示核对状态。
- **平台限制**：Linux 经特权 Helper 写入（路径、单元名与命令行均为常量，不接受任意路径/命令，不构成通用提权面）；Windows 只查当前交互进程所属用户的 Docker Desktop 配置目录。系统服务会话不读写其他账号的设置。目录里须有且只有一份已知设置文件，且路径无重解析点。超过 1 MiB、键重复、代理项类型异常或停机期间内容变化时拒绝写入。停机前核对 Docker 后端所属会话、进程与设置文件的组合修订，落盘前重新核对摘要，保留未知 JSON 字段，回读模式、HTTP、HTTPS 与绕过名单。其余平台报 `Unsupported`。Windows Server 上的 Docker Desktop 不属于受支持路径，见 §2.2。

#### 构建层：为什么用无值 `--build-arg`（2026-09-20 实测）

实测环境：Windows + Docker Desktop，docker client/server 29.8.0、buildx 0.37.0、Compose v5.5.1。验证方式是把 `env | grep -i proxy` 写进 Dockerfile 的 `RUN` 步骤，逐个机制实测。

| 目标 | Docker Desktop 自身设置 | 客户端进程环境变量 | `--build-arg NAME=value` | 无值 `--build-arg NAME` | `~/.docker/config.json` 的 `proxies` |
|---|---|---|---|---|---|
| 守护进程拉镜像 | ✅ 该设置本身就是这一层 | — | — | — | — |
| `docker build`（BuildKit） | ❌ | ❌ | ✅ | ✅ | ✅ |
| `docker build`（经典构建器，`DOCKER_BUILDKIT=0`） | ❌ | ❌ | ✅ | ✅（该模式已弃用：构建时会打印 legacy builder 将被移除的警告） | ✅ |
| `docker compose build` | ❌ | ❌ | ✅ | ✅ | ✅ |
| `docker compose up` 自动构建 | ❌ | ❌ | 无此参数 | 无此参数 | ✅ |
| `docker run` 容器内环境变量 | ❌ | ❌ | — | — | ✅（副作用） |
| 凭据去向 | Docker Desktop 设置文件 | 仅进程内存 | **命令行可见**（`ps`、任务管理器、shell 历史） | 仅进程内存 | **宿主文件明文** |

选定的是“客户端环境变量 + 无值 `--build-arg`”这一组合：

- 客户端环境变量本身**不生效**（上表那一列的 ❌ 就是它的全部作用面），但它是无值 `--build-arg` 的取值来源：`docker` 解析无值参数时从自己的环境读取，因此值不会出现在命令行上。两半由 `DockerBuildProxy` 一起产生，禁止分开使用。
- 不选 `--build-arg NAME=value`：功能相同，但会把带凭据的 URL 写进命令行，本机任何用户可见。
- 不选 `config.json` 的 `proxies`：它一处覆盖构建、compose、自动构建与容器运行时，但 ① 代理以明文写进宿主文件（而 Docker Desktop 自己也会重写该文件）；② 它同时把代理注入**之后创建的每个容器**的环境变量（实测 `docker run` 容器会多出六个变量），本产品要承载用户容器，等于顺手改了别人的运行期网络。
- **`docker compose up` 的自动构建覆盖不到**：`up` 不接受任何 build 参数（`--build-arg` 只在 `compose build` 上，而本服务只跑 `up`），Compose 也不会把客户端环境变量转给构建。栈里带 `build:` 的服务需先独立构建镜像，或在 Compose 文件里自行声明 `build.args`。`DockerComposeService` 因此不做任何注入：保留一个已被实测否定的空操作，只会假装覆盖了这条路径。
- `docker info` 在 Docker Desktop 上恒报 `http.docker.internal:3128`（no_proxy 为 `hubproxy.docker.internal`），**不含真实上游**，不能用作生效判据——这也是引入 `IDockerDesktopProxyReader` 的原因。
- **代理地址必须能被构建容器访问**：构建步骤运行在容器里，`127.0.0.1`/`localhost`/`::1` 指向容器自身。实测该平台上，构建沙箱里既连不上宿主 `127.0.0.1`，也连不上 `host.docker.internal`（该别名在此环境只解析出 IPv6 `fdc4:f303:9324::254`，而构建沙箱没有 IPv6 路由，只有回环；同一别名在普通容器里可以连通）。因此内置代理（地址即 `127.0.0.1:{MixedPort}` 的监听端口）**用在构建层不会生效**：该层仍报 `Applied`（构建参数确实已传入），但附带 `docker.proxy.detail.build_loopback_unreachable` 警告，提示改用构建容器能访问的地址（例如宿主机的局域网地址）。

```text
客户端「网络代理」页 ──HTTPS+JWT──► /api/v1.0/docker/proxy
                                        │
                             IDockerProxyService
                          │            │            │
        IDockerProxyResolver   IDockerEngineProxyConfigurator   IDockerDesktopProxyReader
           （两层唯一取值）        （唯一的平台分支点）              （只读 Docker Desktop 上游）
                                        │
                       Linux: PrivilegedHelper → systemd drop-in
                       Windows: Docker Desktop settings-store.json
                       Build 层: DockerBuildProxy → docker build --build-arg（值走子进程环境，不落命令行）
```

### 3.6 引擎生命周期控制

引擎启停与重启影响宿主上的全部容器。管理端通过 /docker/engine-changes/review 取得当前服务实例的评审。评审绑定主机、用户、工作区、设备、应用、会话、本地端点、操作号、动作及实例修订，最多有效五分钟。评审和回查不连接 Engine。Core 重启后未提交的评审失效。

| 动作 | Linux（原生守护进程） | Windows（Docker Desktop） |
|---|---|---|
| `start` | 特权 Helper 在 systemd 上执行 `systemctl start docker.service`；在 OpenRC/SysV 上执行固定的 Docker 服务动作 | `docker desktop start` |
| `stop` | `systemctl stop docker.service`，使用专用激活套接字时同一事务停止 `docker.socket`。在 OpenRC/SysV 上执行固定的 Docker 服务动作 | `docker desktop stop` |
| `restart` | `systemctl restart docker.service`；在 OpenRC/SysV 上执行固定的 Docker 服务动作 | `docker desktop restart` |

- 评审必须包含 action 和 stopActivationSocket。只有 stop 要求后者为真。提交原评审和 confirmed=true。CLI 指向非本机端点、实例或会话变化时拒绝。Windows 按当前会话中 Docker Desktop 后端进程及启动时间核对，无法区分会话时拒绝。
- **Linux init 识别**：控制路径先确认 systemd 运行时存在；没有 systemd 时依次使用固定的 OpenRC、`/etc/init.d/docker` 或 SysV `service docker` 入口。Docker 首次安装仍仅支持文档列出的 Ubuntu + systemd 路径，但已运行的原生 Docker 引擎不应因 init 系统不同而被误报为平台不支持。
- 后台 API 监测和交互式引擎信息、清单读取共用[提交前的进程复核](RelaxKonOS.EventAlertCenter.md#84-docker)。等待事件库写锁期间服务被替换、原进程退出或请求已取消时，旧采样不能为新进程建立健康基线或改变告警状态。
- 原生资源授权以及交互式观察、目录读取前后核对引擎身份时，会将已核实本机进程的超时和后续成功交给[事件中心](RelaxKonOS.EventAlertCenter.md#84-docker)。已有成功基线时，15 秒的读取超时产生 `docker.api_timeout`，与服务停机分别计算。调用方取消、没有套接字权限和远程上下文不产生该告警。交互清单需前后身份一致、四类读取完整才可用该批结果恢复引擎信息告警。清单中的某类列表超时会分别更新该类列表和清单汇总检查点。独立进程已上报的同类故障可由完整交互清单恢复。详见[交接验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-list-handoff-1146)。见[身份读取回归](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#docker-info-1112)。默认没有后台连接。管理员可设置 `EventAlerts__DockerApiProbeEnabled=true` 并重启对应服务，连续两次确认服务运行后按现有权限探测本机引擎信息。仅启用该项时，探测与授权读取共用引擎信息检查点，不读取资源清单。若第三方恰在最后检查与连接之间停机且保留激活套接字，仍有触发 systemd 激活的风险。
- Linux 系统版在相同授权范围内独立记录 `docker.inventory_timeout`。容器、镜像、网络或卷列表的单次读取超过 15 秒时，即使引擎信息仍可用，也会在已有完整清单基线的前提下报告清单超时。只有超时确认后发起的完整四类资源读取才能自动解除。引擎信息和清单均不会因其他并发请求先成功而漏报超时。引擎信息和清单读取先核对 HTTP 状态。错误状态不会因正文停滞被判为超时，成功响应的正文与响应头共用读取期限。HTTP 200 仍需检查观察结果，不完整时不能推断资源已移除。
- Linux 服务采样与引擎请求分别计时。Helper 两秒内未提供有效样本时，本轮不能确认服务状态或提交依赖这次确认的引擎告警。详见[事件中心](RelaxKonOS.EventAlertCenter.md#84-docker)。
- 管理员可在 Linux 系统版另行设置 `EventAlerts__DockerInventoryProbeEnabled=true` 并重启对应服务，以便无人登录时检查四类资源列表。默认关闭。十五种后台探测均可由 `relaxkonos-docker-watch.service` 在 Core 停止后独立执行，修改共用服务环境文件后应重启两者。该项使用执行账户现有本机套接字权限，同一连接前后核对引擎身份。只汇报健康结果，与交互观察共用清单告警。两次身份读取不用于判断 `docker.api_timeout` 是否恢复。启用前请评估完整清单的开销和上述套接字激活风险。见[事件中心](RelaxKonOS.EventAlertCenter.md#84-docker)。
- 可单独设置 `EventAlerts__DockerVersionProbeEnabled=true` 监测本机引擎版本请求，默认关闭。Core 和独立监测服务均可执行。版本请求有成功基线后超时产生 `docker.version_timeout`，只有后续有效的版本响应可自动解除。检查不调用 Docker CLI，不记录版本内容，不改变引擎配置。
- 本机存活检查由 `EventAlerts__DockerPingProbeEnabled=true` 启用，默认关闭。请求为不带版本前缀的 `HEAD /_ping`，只检查响应头，不查询清单。已建立成功基线、进程身份可核实时，15 秒内未收到响应头产生 `docker.ping_timeout`。同一检查再次成功可自动解除。此检查独立运行，不代表某次 Git 构建能够连接或完成。
- Linux 系统版在原安装维护期间保留符合[配置规则](../../deployment/README.md#linux-watch-policy)的显式监测选项。卸载后另行启用主动检查，保留数据不会自动重新授权读取。
- Linux 和 Windows 系统版可在 EventAlerts 下分别启用 DockerContainerListProbeEnabled、DockerImageListProbeEnabled、DockerNetworkListProbeEnabled、DockerVolumeListProbeEnabled。默认关闭，每项单独读取一次对应的容器、镜像、网络或卷列表，沿用原生清单校验。完整清单和单项检查同时启用会重复读取对应列表。Windows 独立监测仅支持原生 docker 服务，不接受 Docker Desktop 转发管道。
- 网络详情另有独立检查开关 `EventAlerts__DockerNetworkInspectProbeEnabled=true`，默认关闭。它只读取本机内置 `none` 网络详情，使用同样的服务身份、15 秒期限与进程核验。已有成功基线后读取超时产生 `docker.network_inspect_timeout`。列表成功不会解除这条告警。内置网络详情恢复不代表全部资源可用。
<a id="docker-target-probes"></a>

Linux 系统版支持六项独立的本机目标检查，默认均不设置。管理员在共用服务环境文件中指定每项的单个目标后，重启 Core 与 `relaxkonos-docker-watch.service`。只对已明确选定的目标发出固定 GET，无需为此开启资源列表检查。

| 设置 | 读取范围 | 成功条件 |
| --- | --- | --- |
| `EventAlerts__DockerContainerInspectId` | 容器详情 | 完整 ID 一致，状态非空 |
| `EventAlerts__DockerContainerStatsId` | 一次容器统计，`stream=false&one-shot=true` | 完整 ID 一致，含有效采样时间、CPU 和内存统计对象 |
| `EventAlerts__DockerContainerLogsId` | `GET /v1.47/containers/{id}/logs?stdout=true&stderr=true&follow=false&tail=0` | HTTP 200，Docker raw-stream 或 multiplexed-stream，无内容编码，正常结束且正文为空 |
| `EventAlerts__DockerImageInspectId` | 本机镜像详情 `GET /v1.47/images/{id}/json` | 返回同一完整镜像 ID、非负整数大小和类型为 layers 的 RootFS |
| `EventAlerts__DockerTargetNetworkInspectId` | 本机网络详情 `GET /v1.47/networks/{id}` | 完整 ID 一致、范围为 local，网络名与驱动非空且无控制字符，若返回 Containers 则须为对象 |
| `EventAlerts__DockerVolumeInspectName` | 命名卷详情 | 名称一致，驱动及范围均为 local |

日志接口只请求零行，不跟随输出。声明非空正文时直接放弃，无预告长度时最多检查首个字节，收到任何正文即停止。不会把日志内容、目标或请求路径写入事件。此检查独立于容器详情与统计，其他接口可用不能解除日志接口超时。

镜像目标只接受 `sha256:` 加 64 位小写十六进制的镜像 ID。检查不解析标签，不拉取镜像，也不执行容器。容器和网络目标均须使用 64 位小写十六进制 ID。指定网络检查不接受名称和短 ID，与内置 `none` 检查分别计时和恢复。卷名限 2 至 255 个 ASCII 字母、数字、下划线、点和短线，首字符须为字母或数字。只指定本机 local 卷。检查复用本机身份核验、单次 15 秒期限及跨进程互斥。容器和镜像详情响应可能包含敏感环境信息，监测只向事件中心提交健康结果。调用方取消、目标消失、拒绝访问或身份不符都不能解除告警。改变目标会重新建立基线，卷按名称区分。移除设置后需重启两进程停用对应检查。

- Linux 系统版卸载时，桌面 SSH 预览单独列出 Docker 监测服务。服务运行时先于 Core 停止，服务已停止时只列移除注册。卸载器核对管理标记、文件权限、服务账号、启动参数和运行进程。无法证明归属时拒绝卸载。移除监测服务不清理 Docker 引擎、容器、镜像或卷。
- [事件中心](RelaxKonOS.EventAlertCenter.md#84-docker)使用独立的 DockerEngineAvailability 查询。它复用服务和激活套接字检查，返回必填的服务执行状态（`Inactive`、`Running`、`Suspended`）、启动与单元范围摘要及 systemd 单调时间。暂停采样只供告警使用，不改变服务控制修订。确认整个线程组停止或单元被冻结时，服务仍可能报告 active，但不能据此清除不可用告警。Core 恢复时可补记同一次系统启动内最近一段达到阈值的完整停机。Helper 与 Core 需同时更新。主进程为零且服务和子状态同时为 failed 时可作为告警证据。引擎控制和代理发布仍拒绝该状态，告警查询不提供操作修订。
- systemd 路径串行执行固定服务动作。只接受已加载且无需重载、没有排队任务的 docker.service。运行时核对主进程、/usr/bin/dockerd 和 InvocationID。只有服务要求 docker.socket、套接字仅触发该服务且监听 /run/docker.sock 时才会联动。未使用激活套接字的服务仅操作自身。其他触发关系、非标准程序位置或状态不明均拒绝。启动和重启后要求新服务实例运行，停止后要求服务不再运行且专用套接字不再监听。前后核对单元路径、覆盖文件路径和启动策略。Helper 在动作前重新读取本次启动标识、服务实例及服务和套接字状态变更时间，修订不一致则拒绝。OpenRC/SysV 通过固定入口、唯一 dockerd 进程、标准 PID 文件和进程启动时间复核运行实例。无法证明状态时拒绝。观察不连接 Docker API。外部管理程序仍能在最终检查与命令之间改变状态。
- **不改变开机策略**：这些动作不会 `enable`/`disable` 单元，也不会改动宿主上的任何配置文件，仅改变当前运行状态。
- 桌面仅在状态为 `docker.unavailable` 时允许用户点击启动。停止与重启在取得评审后弹出确认框。提交前重新核对权限与状态。收到同号 verified 回执后还要刷新，启动或重启要求引擎可用，停止要求 `docker.unavailable`。传输失败时只按原号查询。
- SQLite 先保留全机唯一未决记录，执行确认与最终观察分开加密落盘。重启后仅在已持久保存的动作确认与当前实例修订相符时结案。没有确认、观察矛盾或状态未知的记录继续阻止新动作、其他受审资源写入、模块停用和平台清空。相同操作号和原评审返回已有回执，换意图拒绝。此锁不覆盖外部管理员、引擎代理设置及应用部署。
- **与安装流程的区别**：`DockerEngineInstall` 只负责首次安装与权限授予，安装后需要重启的是 RelaxKonOS Server 自身（见 `docker.access_restart_required`），不是引擎；本节的三个动作不涉及安装。

客户端结果约定沿用 Docker Manager 既有的“HTTP 200 + 结果 DTO”风格：状态对象同时携带两层结果、守护进程自报的有效值与问题码；仅当偏好本身不合法（`DockerProxyValidationException`）时返回 `400` 与 ProblemDetails，客户端读取其中的 `problemCode` 并本地化，未映射的码原样显示而不是被吞掉。

---

Windows 系统版可通过 [Docker 服务监测](RelaxKonOS.EventAlertCenter.md#84-docker) 独立记录原生引擎停服与恢复。只检查服务状态时不打开管道。独立服务使用与 Core 一致的监测配置，支持跨进程去重。[部署参数与验收条件](../../deployment/README.md#docker-watch-windows)

## 4. 安全、权限与审计

桌面包 0.3.7 声明 Docker 读取、管理、组件读取及服务器文件读取四项权限。Compose 来源选择、审阅和提交同时检查 Docker 读取、管理和文件读取。组件读取用于依赖设置。运行时安装权限不在该应用包的清单中。桌面 SDK 对管理调用在发出前、授权返回后和接收结果时检查控制端角色及授权版本。连接失效时关闭管理窗口，取消窗口所属的交互，不向引擎或已受理的后台操作发送停止命令。

Docker daemon 的控制权相当于宿主机高权限。故默认原则是“只读可见、按操作授权、明确确认、审计可查”。新增目录权限：

| 权限 | 允许内容 |
|---|---|
| `server.docker.read` | 状态、资源清单、容器统计、项目服务和一般操作记录 |
| `server.docker.manage` | 配合读取权查看详情、日志、代理、定义与诊断，预览草稿，执行受审变更、导入导出及引擎启停与重启 |
| `server.docker.install` | 生成并执行 Docker 运行时安装、启动、升级计划 |

- `manage` 不蕴含 `install`；任何删除、强制停止、主机网络/特权容器、Docker socket 挂载、host PID/IPC、`--privileged` 或高危端口发布均须二次确认并说明风险。
- 表单里的 `password`、token、secret 和整个敏感环境变量值默认掩码；日志、审计和异常不得回显它们。代理 URL 的 userinfo（`user:pass@`）按同一规则处理，但**面向操作者的界面是例外**：该值必须原样返回，否则表单回填后再保存会把真实凭据改写成掩码。因此掩码只作用于日志、审计、问题码与诊断信息，见 §3.5。
- 应用只接受 local transport。若将来增加远程 Engine，必须使用 TLS、证书轮换、允许列表、显式环境配置及单独权限，不能复用本机默认。
- 审计事件最少记录操作者、时间、目标、动作、确认方式、结果和关联 `OperationId`；记录命令模板/结构化差异，不记录秘密。
- **输入卫生：不接受的文档必须拒绝，而不是替换**。Compose 定义在准入阶段被逐行检查，拒绝宿主文件系统与越权相关条目（`build`、`privileged`、`cap_add`/`cap_drop`、`devices`、`network_mode`、`pid`/`ipc`/`userns_mode`、`external`、bind mount 的绝对/相对来源、`/var/run/docker.sock` 与 Windows named pipe）并返回 `docker.compose_feature_unsupported`。变量引用同样被拒绝（`docker.compose_variable_unresolved`）：`docker compose config` 会把未设置的变量**静默替换为空串并 exit 0**，而本服务不提供变量输入面，放行等于让操作者批准一份、执行另一份；`$$` 是 Compose 的字面美元转义、注释不参与插值，两者都不算引用。准入不是第二个 Compose 实现：通过后仍由 `docker compose config` 做权威解析。

---

## 5. 实施顺序与验收

1. 定义 Protocol DTO/路由、权限和 `IDockerEngineService`，实现只读 status/containers/images/networks/volumes。
2. 实现 Unix socket 与 named pipe Provider、API 版本协商和 Ubuntu/Windows 探测；在对应宿主上验证 Unix socket 与 named pipe 传输。
3. 交付容器详情、日志、统计、生命周期和审计，再交付镜像/网络/卷。
4. 增加 Compose 校验、Stack 部署与任务流；先支持本地文本/上传，再支持经过凭据引用的 Git 来源。**已完成**：定义预览（`compose/drafts/review`）、持久操作账本与协调器、项目级动作、取消、诊断、卷引用检查与 `delete` 保留命名卷；桌面与 Android 都消费同一持久契约。
5. 最后增加 Ubuntu 安装器和 Windows 引导安装器；安装、升级和回滚均须在干净 VM 中验证。

验收至少覆盖 Ubuntu 22.04/24.04 与 Windows 的可用 Engine：无 Engine、权限不足、API 不兼容、拉取失败、断流重连、Compose 失败回滚、运行中资源删除冲突、机密脱敏和审计完整性。代理功能另需覆盖：内置来源不可达时失败关闭、无确认时不下发守护进程层、写入后待重启与重启后生效两种状态、以及凭据在界面/日志/审计中的脱敏。任何平台仅在“安装 + hello-world + 管理 CRUD + 重启后恢复 + 卸载/故障路径”通过后才标记为支持。

Stack 操作的**无 Docker 依赖**部分已由 `RelaxKonOS.Server.Tests` 的 `PASS DOCKER STACK` 覆盖（路由与动作表、名称/版本/问题码规则、账本持久化与重开、幂等回放与冲突、按项目互斥、诊断逐行脱敏与限长、成功/部分失败/失败分类、确认删除、取消、重启核对不重放）。

**真实 Engine** 部分由同一套件的 `PASS DOCKER STACK LIVE` 覆盖（`--stack-live-only`，需要本机 `docker` 与 `alpine:3.20`，无 Engine 时明确 SKIP 而不是假通过）。它在真实 Compose 宿主上端到端跑：解析 → 部署一个「一服务常驻、一服务立刻退出」的项目 → 分类为 `partialFailed` 并记录真实观察结果 → 用修复后的定义更新为 `succeeded` → 同键同文档回放不新建操作 → 停止项目后卷仍被引用且拒绝删除 → 删除项目后命名卷保留、无引用时才可释放。**这项校验发现了两个只有在真实宿主上才会暴露的缺陷**：`ListServicesAsync` 与 `ListAsync` 的 `--format` 模板把标签名写成 `\"name\"`（面向 shell 的转义），而该参数是直接进 `ProcessStartInfo.ArgumentList` 的，Docker 因此以 `failed to parse template: unexpected "\\" in operand` 退出 1、观察结果恒为空——真实宿主上每一次成功部署都会被误判为部分失败，停止项目也不会出现在列表里；改为正确的模板引号后修复。另一个：普通未设置变量（`${NAME}` / `$NAME`）会被 `docker compose config` 静默替换为空串且 exit 0，定义会被「批准一份、执行另一份」，现在在准入阶段以 `docker.compose_variable_unresolved` 拒绝（见 §4「输入卫生」）。

Ubuntu 系统版已通过带认证的 HTTP 往返（`202` 和轮询），见[实机验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。Android/iOS 真机矩阵仍未执行。

## 桌面执行状态与日志

参考 VS Code 的状态栏与输出面板，以及 JetBrains Services 工具窗口，将任务状态和日志分层组织。Docker、证书与 Web 服务管理器使用窗口底部的统一交互：默认只占一行（38 个逻辑像素），显示简短任务、执行进度和日志入口。长消息省略显示，悬停可查看完整内容。日志默认隐藏，点击入口向上展开 180 个逻辑像素的输出区域，再次点击收起；打开或收起日志都不会停止任务。结束后保留结果和日志，Docker 可关闭已结束的状态记录。

Compose 操作轮询持久操作记录与诊断快照，阶段变化记入日志，快照更新替换旧输出以避免重复。命令输出的可见时间取决于服务端诊断记录的更新时机；这不是逐行输出流。客户端持续观察到终态，不会因本地十分钟观察期限而把仍在运行的任务显示为结束。证书与 Web 服务管理器的日志记录带时间的阶段与结果消息。

参考资料：
- https://code.visualstudio.com/docs/editing/getting-started/userinterface
- https://www.jetbrains.com/help/idea/using-services-tool-window.html

### 组件中心只读状态（2026-10-25）

组件中心通过既有 Docker 状态接口显示 API 可用性和实测版本，不推导系统包所有权，也不把 API 不可用显示成未安装。Windows 宿主上的 Linux 引擎仍使用宿主平台标记。组件安装迁入与版本事务仍未实现，跟踪见[组件实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。


### 桌面安装入口（2026-10-26）

本应用的宿主组件安装已移至组件中心，应用内不再提供安装、更新、修复、回退或卸载入口，也不保留常驻横幅；设置页的共享“组件依赖”区显示宿主实测状态并提供跳转（Project Editor 为“工具 → 组件依赖”）。业务配置与服务管理保留。各平台安装能力、冻结计划与台账路径见[组件中心实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。此项仅集中入口，不扩大运行时、信任来源、多版本更新或平台验收范围。

### 栈操作中断与原回执恢复（2026-11-06）

服务端取消或超时后先清理本地 Docker CLI 并排空输出。原执行或观察的作用域清理无法核实时，协调器重启后保留原回执、恢复租约和同项目写入门禁。已保存排空证明的观察操作可读取真实 Engine 并按原 operationId 记录 Interrupted。相同请求和幂等键始终读回原回执。Engine 已接受的动作可能在 CLI 断开后完成。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。


2026-11-06 MB-05 隔离预检：当前共享测试机的只读复核确认普通测试账户无 Docker socket 权限且非特权 user namespace 创建失败。独立 Engine daemon 重启、整个 Server 进程故障和真实 HTTP 响应排空仍待验收。 [验收台账 §50](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

以下早期记录保留当时的实测终态。当前版本对原 `Applying` 回执使用本节末的清理门禁。


Windows Release 已通过 Docker 跨进程回执夹具。真实测试进程在持久 Running 回执和受控部署见证写入后被终止，新进程保留原 operationId 并记录 Interrupted，同键请求返回相同回执且没有新增部署见证。真实 Engine 故障验收仍见边界设计 §45/50。

同一 Release 源码在既有 Linux 测试机分别通过跨进程回执夹具和真实 Engine 专属项目中断续核。操作 ID、制品摘要和清理结果见边界设计 §50。

既有 Linux 测试机已通过真实 Engine 与 Docker 工作进程崩溃联合验收。原 CLI 和容器状态得到独立确认后，恢复协调器以原 operationId 持久化 Interrupted，重复请求不再次停止容器。证据和验收范围见边界设计 §50。

MB-05 已在既有 Linux 测试机验证专属 Engine 重启后的容器与命名卷连续性。专属 daemon 和 containerd 使用独立 socket 与数据目录。原容器按 restart policy 重新运行并读取原卷内容，测试资源随后清理。原操作回执与 daemon 中断的联合验收仍开放。见边界设计 §54。

MB-05 也验证了独立 Engine 在真实停止操作期间中断。daemon 重启后，协调器按原 operationId 持久化 Interrupted，同键重试未增加停止日志。见边界设计 §54。

专属 dockerd 的 SIGKILL 路径也已通过实机恢复。daemon 以 137 退出，重启后按原 operationId 取回 Interrupted 回执，恢复前后的停止次数一致。见边界设计 §54。

MB-05 在隔离 Engine 上通过了 Docker HTTP 客户端断开验收。响应头写出前断开连接，已接受的真实停止操作继续到终态持久化，同一 HTTP 幂等键重试返回原 operationId，未再次停止容器。见边界设计 §54。

HTTP 断开场景已使用生产 Docker resident 工作租约复测。终态事件仍在租约保护下，持久化后排空。见边界设计 §54。

Docker stack 的 HTTP 202 回执在响应执行期间持有独立工作租约。Linux 专属 Engine 验证了客户端断开、业务终态已落盘且响应仍在执行的路径。响应任务退出后归还租约，同键重试仍返回原操作。

Linux 隔离 Engine 已通过完整 System Mode Server 的认证回执验收。匿名请求被拒绝，通过专属 PAM Helper 登录后执行真实停止，重启并重新登录后同键取回原终态，停止只执行一次。

完整 Server 实机复测覆盖了客户端未读取原停止响应。按原幂等键确认受理后关闭连接，重启并重新认证仍取回原 Succeeded 回执，停止未重放。

完整 Server 已通过停止仍在执行时的强制中断验收。Engine 已接受停止且原回执仍为 Running 时终止 Server，重启并重新认证后同键取回原 Interrupted 回执，停止未重放。

完整 Server 重启前重新启动同一专属容器后，已验证原键重试仍返回原中断回执，且容器保持运行。按原 operationId 的查询也返回同一回执。

MB-05 Compose 的执行图在原协调器持久化准入后按操作创建，异步清理结束后才写终态。Linux 私有 Engine 强制中断与完整 Server 经认证停止请求中断均通过原回执恢复验收。恢复只观察容器状态，同键重试未再次停止容器。Docker 管理模块保持 resident。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Docker Engine 离线时，服务列表返回 `503 / docker.unavailable`。Server 启动后保留等待核验的原栈操作，原键仍返回原回执，同一项目的新变更返回 HTTP 409。Engine 恢复后，原协调器读取项目状态并以原 operationId 写入 Interrupted。完整认证 Server 与私有 Engine 联验通过。见[Engine 离线启动对账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

变更命令返回后若 Engine 暂时无法提供观察，原操作保持 Running / Observing。进入只读恢复后，Server 继续观察原项目，直到能以原 operationId 记录 Interrupted。同项目的新变更在此期间返回 HTTP 409。完整认证 Server 已在私有 Engine 上通过首次观察实际断线验收。见[变更后的观察中断](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

用户取消已派发的变更时，若 Engine 暂时无法观察，原操作继续显示 Running / Observing。Server 完成原 CLI 清理并等待只读观察，以原 operationId 写入 Interrupted。同项目在观察恢复前保持互斥。完整认证 Server 已在私有 Engine 上验证首次观察取消、观察断线及原回执接续。见[取消与观察断线](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Compose 列表、预览、定义与服务读取在认证后取得工作租约。CLI 与输出清理、实际响应及作用域结束后归还租约，无法核实 CLI 清理时保留故障责任。见[Compose 只读 HTTP 工作责任](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Compose CLI 执行、文件处理和输出解析使用按需加载的程序集。最后一个执行作用域结束 30 秒后可卸载，新工作会唤醒执行代码。容器由 Engine 持续管理，原操作回执与恢复由 Server 台账负责。见[Compose 独立执行程序集](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 私有 Engine 已实测在 `docker stop` 仍运行时取消。CLI 退出后，Engine 若暂时无法观察，原操作继续占用项目写入门禁和工作租约。恢复后原 ID 只读结案，同键仍返回原回执。见[变更 CLI 在途取消](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Compose 命令退出但进程或输出清理仍无法确认时，原操作保留活动回执和项目写入门禁。Server 重启后仍可按原键及原 ID 查看回执。即使此前未请求取消，原变更或原观察清理缺证据时也会继续保留门禁。Engine 的容器快照不足以证明原 CLI 和输出已排空。见[原观察输出中断实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

容器应用平台的受管 Compose 派发复用操作账本。受管回执按应用实例和原操作键查询，管理器禁止取消。受管容器的检查响应省略环境值，日志入口在读取前拦截，只接受完整容器 ID，拒绝别名和缩写。双服务目录安装及应用账本的关联恢复进度见[容器应用平台进度](../platform/RelaxKonOS.ContainerApplications.Design.md)。

恢复观察再次中断时，同一原回执与恢复租约跨第三代 Server 保持。同项目新写入继续被拒绝，直至可按原 ID 核对排空证明。见[恢复观察再次中断实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

### 独立网络与卷的归属

镜像删除只接受完整小写摘要与列表显示的 `repository:tag`，无标签时显式核对 `<none>`。引擎必须返回相同 ID，最多一个标签和一个同仓库摘要。多标签、受管归属标签、任何状态容器的引用和不明引用都阻止提交。五分钟评审通过后再次读取，删除固定 `force=false` 和 `noprune=true`。只解除标签不算删除成功，须收到原 ID 的 `Deleted` 记录并读回该 ID 不存在。恢复时只查原 ID，同名标签的新镜像不会被再次删除。外部工具仍可能在最后一次核查与执行间改动标签。旧按路径直接删除接口已退役。

网络列表使用 `docker network ls --no-trunc`。独立删除只接受与当前详情一致的完整 64 位小写十六进制网络 ID。内置网络、存在连接的网络和有引用的卷均拒绝直接删除。带有 `com.docker.compose.` 或 `relaxkonos.` 标签的网络与卷不能由独立容器接入或通过独立删除入口移除，前缀匹配忽略大小写。创建独立容器和卷也不能声明这些标签。

独立卷默认用 `local`。如需插件卷，宿主管理员先在 Docker 上配置专用、可信的卷驱动，再给 Server 设置 `Docker__StandaloneVolumeDrivers__0=rkfixture`（示例别名，按实际替换），重启 Server。每个别名只配置一次，区分大小写，可带标签。桌面创建时填写这个别名，删除时沿用原生卷详情的驱动。两次确认都提示插件卷风险。应用不安装插件，不接受驱动参数，也不放宽容器挂载或 Compose 卷的限制。

仅接入能完整列举卷、提供稳定创建时间及挂载点的独占后端。插件可报告 `local` 或 `global`，不支持集群卷。驱动名称不能证明插件来源，管理员要保证插件及其存储边界可信。当前引擎看不到其他主机的使用者。删除前须在存储端确认没有其他主机依赖此卷，删除可能永久销毁远端数据。

`volume-changes` 评审绑定卷名、驱动、动作（`create` 或 `remove`）、创建标签和当前原生修订。最多允许 32 个普通标签，拒绝重复键和保留键。带驱动选项或应用归属的卷不能删除。确认前重读，按引擎和卷名共用一个未结操作位置，未核实的创建也会阻止删除。删除不强制，成功后确认卷已不存在。旧直接创建和删除入口已下线。

Docker 对已存在的同名卷也可能返回 201。创建时追加随机标签 `io.relaxkonos.volume-instance`，比对返回的完整标签和原生元数据摘要，确认记录加密落盘后才允许通过原操作号核实。外部程序替换卷后若摘要不同会保持待核实。Docker 没有按不可变 ID 条件删除卷的接口，最后一次读取和删除之间仍有竞态。同一秒创建、元数据完全相同的外部卷也可能无法区分。

网络创建按名称、驱动及本地引擎网络列表评审。支持引擎声明可用的 bridge、ipvlan、macvlan 和 overlay，overlay 还要求 Swarm 管理能力。普通创建入口不接受保留名称。桌面再次确认时展示名称、驱动、修订和操作号，取消后保留输入。确认后复核清单，写前占用对应名称。引擎返回 201 后把实际 ID 写入加密记录，同名资源只在 ID、驱动和作用域均与该次创建一致时才能结案。待核实期间禁止平台删除该名称下的网络。旧网络 POST 入口已移除。

网络删除评审绑定 Engine、完整网络 ID、名称、驱动、作用域和原生详情修订。仅接受本地独立网络，排除入口、配置专用网络和已停止容器保留的引用。桌面确认框展示名称、完整 ID、修订摘要和操作号。服务端在同一引擎连接上复查后按完整 ID 删除。Docker 未提供原子条件删除，外部并发写入仍可能发生。只有持久化了引擎成功响应且回读确认原 ID 消失，才可判定删除成功。新建的同名网络不继承旧操作。确认响应尚未落盘时进程退出，保留未决状态并阻止停用和清空。旧网络 DELETE 入口已移除。

### 引擎确认丢失后的人工核实

桌面 Docker 概览中选择“查找本设备待核实操作”，按操作号选择“核实当前状态”。取消不会解除占用。刷新工作区或重新读取引擎后应重新获取列表。确认对话框会提示原操作成败仍未知。

有读取和管理权限的原设备可用 `GET /api/v1.0/docker/resolutions/pending` 查找本工作区、本主体和引擎的未确认项。范围包括容器变更与创建、网络创建与删除、镜像构建、导入、拉取与删除、独立卷变更。不包含引擎服务、代理或 Compose。已保存引擎确认的项继续按原操作号回读。

把原资源类型和操作号提交到 `POST /api/v1.0/docker/resolutions/review`。核对原动作、目标、当前状态、可用的原生 ID 和名称、变更前及当前修订。评审必须携带 `effect`。当前事实满足原操作的效果校验时返回 `expected`。即使名称和有关属性都吻合，也无法据此认定资源由这次请求创建。核实只解除占用，不认领资源。

若不符合原效果，只有在已证明派发时的本机引擎进程退出、当前仍是同一引擎 ID 且可读时，才可评审。与原始修订相同为 `unchanged`，其他情况为 `diverged`。这两个结果都要求另行人工接受。评审绑定替代进程，再次更换进程或资源修订变化时须重新评审。Core 重启、等待超时和客户端断线均不构成引擎进程退出的证据。核实接口不会重启 Docker。

[进程证据](../../RelaxKonOS.Server/Docker/DockerProcessStamp.cs)来自本地 Unix 连接的对端凭据以及宿主启动标识、PID 命名空间和进程身份。systemd 代管套接字时，只有已连接的本机套接字报告对端为 root 的 PID 1，才核对标准 PID 文件、专用服务控制组与 fd 激活参数。若文件缺失或服务账号无权读取，改为从 cgroup v2 的 docker.service 直属进程中识别唯一的 dockerd，交叉核对进程归组、程序名、root 身份和激活参数。两次进程选择必须一致，最多核对 128 个直属进程。可读但矛盾的 PID、符号链接或多个候选均不能作为替代凭据。独立健康探测仍需先读取标准 PID 文件，不能因此启动服务。证据只写入受保护操作记录，不向客户端提供进程信息。Linux 同一次系统启动内必须在相同 PID 命名空间核对原编号与替代引擎编号不同。原 PID 已不存在，或进程级 `pidfd` 明确报告整组退出，才允许评审不符合原效果的现场。后者适用于父进程尚未回收已退出的引擎。只看到僵尸状态、权限错误、轮询超时或进程号被存活进程复用均不足以证明退出。无法读到必要证据、原生检查失败、资源归属受限或 Windows 管道缺少进程证明时，不能按不匹配的结果解除占用。已持久化引擎确认的操作仍只能按原操作号自动核对。

[Windows 命名管道核对](../../RelaxKonOS.Server/Docker/DockerProcessStamp.Windows.cs)只接受直接服务于管道的本机引擎。通过实际连接取服务端进程号，核对 SCM 中名为 `docker` 的独立进程服务处于运行状态、管道进程号与服务一致、会话为 0、映像名为 `dockerd.exe`，且两次观察的进程身份一致。仅保存进程号和创建时间。复核时要求独立的替代服务，原进程对象已发出退出信号且创建时间一致，或在完整进程清单中已不存在。无法取得进程句柄本身不能证明退出。Docker Desktop 代理、跨虚拟机转发和一般管道服务不提供此证明。真实 Windows 原生 Docker 服务仍待实机验收。

用户明确接受后，将完整评审及 `confirmed=true` 提交到 `POST /api/v1.0/docker/resolutions/apply`。服务端重新核对当前会话、授权、评审有效期及引擎事实，只更新加密记录。回执为 `resolved`、`success=false`、`docker.current_state_accepted`。响应丢失时按资源原操作号查询。该动作从不重发 Docker 指令。

### 模块停用与未决回执

停用前与禁用启动时检查后台任务、项目执行记录和 SQLite 中的受审容器、网络、卷、镜像（含构建）、引擎、代理与 Compose 回执。任何未决项、无法读取的账本或缺少主库的日志文件均阻止停用。首次启动尚未创建主库且无旁文件时，检查不会创建数据库。保留模块运行以便原设备核实回执。核实后可停用，重新启用仍可按原号查询。

## 独立镜像构建

在镜像页选择“构建镜像”，选取不超过 16 MiB 的未压缩 tar。只打包需要的文件，例如在干净的目录中运行 `tar --format=ustar -cf ../demo.tar Dockerfile demo`。根目录的 `Dockerfile` 可以写成

```dockerfile
FROM scratch
COPY demo /demo
ENTRYPOINT ["/demo"]
```

确认上传前检查整个归档，移除密钥、私密文件与仓库元数据。归档内容和构建指令可能进入引擎缓存和镜像层。评审核对 SHA-256、文件数、按阶段排列的基础镜像和输出标签。只对可信内容确认构建，`RUN` 将执行代码。客户端可取消上传或最终确认。构建不启动成品容器。

服务端在内存中重建普通文件归档。最多 1024 项，路径仅含 ASCII 字母、数字、点、下划线、短横线和分隔符，长度至多 100。拒绝链接、越界、重复路径、`.git` 与 `.dockerignore`。每个 FROM 可使用本机 `sha256:` 完整镜像 ID、`scratch` 或已经声明的阶段名。最多 32 个阶段，名称以 ASCII 小写字母开头，其余可含小写字母、数字、短横线、下划线，总长最多 63，禁止重名或取名 scratch。任何阶段的本地基础镜像均须存在，不能受管或带 ONBUILD 指令。Dockerfile 最大 64 KiB，逐行支持 COPY、RUN、WORKDIR、ENV、EXPOSE、USER、CMD、ENTRYPOINT 和 STOPSIGNAL。跨阶段复制只允许 `COPY --from=名称` 或 `COPY --from=序号` 引用之前的阶段，序号从 0 开始，不带前导零。拒绝远程 ADD、外部镜像复制源、其他指令选项、续行与语法指令。引擎使用 `networkmode=none`，不传代理、构建参数或宿主路径。应用部署的模板构建另有执行路径。

多阶段示例只把指定文件复制进成品，前面阶段的文件仍可能进入构建缓存。

```dockerfile
FROM scratch AS source
COPY demo /staged
FROM source AS prepared
ENV BUILD_ONLY=yes
FROM scratch
COPY --from=prepared /staged /demo
ENTRYPOINT ["/demo"]
```

评审的 `stageBases` 按 Dockerfile 顺序列出每个阶段最终引用的本地完整镜像 ID 或 scratch。上例返回三个 scratch。客户端逐项与本地归档对照。任何阶段出现 RUN 都要显示执行提示。

输出固定为 `rk-build:<归档 SHA-256 小写十六进制>`。已存在同名输出时拒绝新评审，提交前重读。引擎 API 不提供标签的原子条件写入，需避免外部工具同时写该标签。经典引擎必须为每个阶段按顺序提供一个完整确认 ID，数量与评审的阶段数一致。只用最后一个 ID 核对原生标签、ID 与 `io.relaxkonos.build-context`。只有中间阶段成功不能证明成品存在。缺少、多出、格式错误或相互矛盾的确认不得标记成功。不确定结果按原操作号核实。第 40 版宿主库用 `docker_image_build_operations` 存放受保护记录，去除上传内容。未决构建阻止镜像拉取、导入、删除、模块停用和清空。构建中断不自动重放。

## 单镜像归档导出与导入

原 GET images/{id}/export 已移除。导出与导入共用 DockerImageImport 结构。控制者只能用完整镜像 ID 从当前本机引擎读取。导出前后复核工作区和引擎，传输全程使用同一条原生连接。Core 先核实配置归属，再在内存中限量读取、核实原生内容并重建无标签归档。响应禁止缓存，不使用宿主临时归档。原来的 64 MiB CLI 导出已收紧至导入所支持的 16 MiB，超出范围的归档或受管镜像拒绝导出。

原 POST images/import 已移除。控制者提交 DockerImageImport，包含完整的 sha256 镜像 ID 和 Base64 编码的 Docker save 归档。当前仅接受 16 MiB 内的普通 tar、单份 manifest.json 镜像条目、Linux amd64 或 arm64 配置、1 至 128 层未压缩内容。配置摘要必须等于镜像 ID，每一层的摘要必须与配置中同位置的 diff_id 一致。拒绝重复路径、外层链接、扩展头和受管标签。其他工具生成的归档可能超过此范围。

服务端只将核对后的配置与各层写到新的固定路径，重建不带标签的 manifest.json。其他清单、仓库和原始标签不会交给引擎。归档校验不证明镜像来源可信，也不会启动容器。评审返回镜像 ID、原归档摘要、层数、修订、操作号、有效期和评审凭据。确认时以 Bind 绑定原始草稿。评审不回显归档，受保护的操作记录仅保留身份与请求摘要等核验信息。

应用前复核会话、本机引擎和镜像 ID 空缺。已有镜像拒绝导入。拉取与导入互斥，同一 ID 的删除与导入互斥。引擎明确确认镜像 ID 后，还要回读同一无标签、无仓库摘要且无受管标记的镜像。缺确认或状态变化时保持未决，查询不重发归档。HostGlobal 迁移 36 新增导入操作表，未决状态阻止模块停用和平台数据清空。桌面镜像页提供导入和导出。导入先在本地核对 tar 文件，征得上传整份归档的同意后才发送给当前服务器评审。确认前对照镜像 ID、归档摘要、层数与有效期。丢失响应只回查原操作号。导出前后核对控制权和权限，选中行发生变化即作废，保存前还会核对归档与返回的镜像 ID。Android 的支持范围见[镜像归档协议](../../Client/RelaxKonOS.Client.Android/docs/features/DockerResources.md#镜像归档协议)。

### Compose 操作记录的文件边界

Server 从配置的真实目录读取 stack-operations.json。目录链接、非常规文件、多硬链接和不可读的记录会阻止启动恢复与新操作。首次没有记录时可为新项目建立账本。写入在同目录独占创建随机临时文件，刷盘后替换，Linux 同步目录。加载后原文件丢失或文件身份发生变化会拒绝覆盖并停止接收变更。此检查面向文件替换，不能证明同一文件内容从未被原地改写。

Windows 系统安装器对 docker-compose 目录设置受保护的权限。SYSTEM 和管理员保留完全控制，仅 Server 专属服务 SID 获得可继承的修改权限。续期服务和代理到期服务没有随 LocalService 账号共享该授权。安装时拒绝目录重解析点。两版 PowerShell 已验证内存权限描述符，实际文件权限继承和服务写入待虚拟机复核。

平台清空预检在两种安装目录核对 Compose 账本。项目内容、隐藏文件、遗留的临时文件和未完成操作均会阻止清空。空工作目录和仅含可核实终态的历史不阻止清空。保留平台数据时不会用此检查阻止卸载程序。

桌面卸载预览通过 Linux SSH、Windows SSH 或本机 Windows 仅读取两个目录的文件名和属性。发现项目目录、额外文件或非空工作目录时提示清空受阻。预览不会打开源文件和操作账本。账本内容与终态在执行前由安装器单独核对。

主机能力判定禁止 Docker 时，Core 不解析 Compose 目录，不打开操作账本，也不领取启动恢复任务。此规则适用于 Linux 个人版，防止其接管同机系统版的工作。主机支持 Docker 时，即使管理模块被禁用，停用检查仍需核对操作账本。两种情况均保留 SQLite 的未决操作检查。
