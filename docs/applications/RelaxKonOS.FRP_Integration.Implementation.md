# FRP 集成规范

读取已保存的凭据时，密钥不可用返回 HTTP 503 和 `tunnel.secret_unavailable`，观察者仍可读取是否配置。FRPS 更新先验证本次要保留的令牌和仪表盘密码均可解密，失败时不替换配置文件。重开后未读取服务状态前，编辑已有配置保留未知状态。外部 FRPC 由 Server 持有，其原生 TOML 是运行文件，可能含明文凭据，须限制目录权限。应用档案使用加密凭据，不能用 TOML 替代缺失的密钥。见[真实回环验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#frp-live-1085)。

FRPC 在档案锁内复核运行模式与登录权限。每次读取用一条 SQLite 查询取得档案、定义和凭据密文，Helper 配置与生效指纹使用同一份密文。启动前再次核对快照，编辑冲突返回 409，撤权返回 403。外部配置在校验完成后再核对，拒绝时删除本次暂存文件。已调度的 Helper 操作与本次审计不依赖 HTTP 客户端保持连接，成功启停分别记录 `profile.apply` 和 `profile.stop`。这不提供请求重放保证，断连后应先重新读取实际状态。见[调度检查](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#frpc-dispatch-1084)。

隧道档案和定义创建时不指定修订，更新时提供当前正整数修订。凭据写入、档案和定义与审计在同一 SQLite 事务提交，提交前复核当前工作区管理权。FRPC 启停预检只读运行模式。FRPS 在替换加密配置前复核管理权，交互式启停在调用 Helper 前复核，Windows 还检查短期提权。已受理的组件事务由安装协调器控制停止步骤。若提交后读取权限失效，响应返回 403，重新登录后先查询修订或回执再决定是否重试。见[验证范围](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#frp-access-1083)。

Windows 安装时，Helper 与 Server 根据 [Win32 错误 225、226](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-) 或对应文件 I/O HRESULT 识别系统防护拦截。Helper 返回 `FileBlockedByProtection`，安装台账使用 `tunnel.runtime_security_blocked`，桌面安装面板与隧道应用均提示检查宿主保护历史。文件缺失、访问被拒、校验失败或错误消息中出现防护名称都不能单独证明发生拦截。若安全软件已异步移除文件而只留下文件缺失错误，仍需在宿主核对事件。未自动为归档或安装目录添加例外。

Server 子进程的原生观察使用运行中的 `FrpTunnelProvider` 保留的句柄。宿主通过 `FrpRuntime:ObservedChildPath` 指定规范化的绝对路径，通过 `FrpRuntime:ObservedChildSha256` 独立指定该可执行文件的 SHA-256。归档校验值与可执行文件校验值分开。重启 Server 后配置生效。缺少固定值时该进程没有可验证的原生观察结果，配置档、进程号或文件名均不能授予观察权限。

Windows 在启动期间固定映像并保留启动证明，Linux 复核运行映像与参数。SQLite 的授权、绑定和发布表由启用隧道模块的启动流程建立，新库没有默认授权。实际观察仍要求单目标授权。[Ubuntu 独立服务验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#frpc-实机补验)覆盖 Helper IPC、真实回环流量切换和旧引用拒绝。评审发布要求重载能力、双端流量证据和预置恢复密钥，缺少条件时禁止切换。Windows 独立服务、Helper 在切换中断电以及非回环服务的发布仍待验收。

RelaxKonOS 保存隧道期望状态并管理 FRP 进程，网络流量由独立的 `frpc` 和 `frps` 转发。`frpc` 可连接第三方 `frps`。启动、登录和局域网 API 独立于隧道状态。运行时通用规则见[受管运行时设计](../platform/RelaxKonOS.ManagedRuntimes.Design.md)。

## Windows 版本与安装来源

组件中心的 frpc/frps 共用同一个上游发行归档，版本选择读取 fatedier/frp 的 GitHub Releases 并匹配 Windows x64/arm64。支持服务器下载、本机下载后上传、本机文件、服务器文件及官方下载链接；手动提供文件时不要求联网下载对照包或预登记版本摘要，输入的版本仍须与两个程序的原生版本一致。安装写入原有 FRP 台账，Helper 保存实际导入程序的完整性信息；启用服务继续使用既有配置验证、固定服务身份与应用授权。Linux 的固定归档能力范围未在本次扩展。

官方目录与四种来源的客户端接线已经验证；没有执行本次 Windows 真实安装、跨版本切换、取消/补偿故障或协议互通，不扩大已有主机验收范围。详见[组件中心进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。

## 已实现的控制平面

- `Shared/RelaxKonOS.Protocol/Tunnels` 负责 JSON 协议和路由常量。所有会话的 Profile 列表和 FRPS 状态只提供凭据是否已配置，不解密凭据。控制端须经管理授权打开单个 Profile 或 FRPS 编辑器才能读取保存的凭据。生成 TOML 和受保护密钥载荷不公开。
- Server 将 FRP 服务端配置文件和隧道期望状态按 JWT 主体范围持久化至 SQLite，并使用乐观修订检查和唯一远端端口约束。运行时/进程状态保持主机本地，不属于 Workspace 偏好。
- Token 通过专用写入接口或 FRPS 配置更新保存，以 ASP.NET Core Data Protection 加密；返回凭据前复核当前会话的 TunnelsManage 权限，隧道接口禁止缓存响应。FRPS 编辑读取继续保留审计，日志和审计不记录凭据正文。
- `TunnelsRead` 允许 Controller 和 Observer 会话读取安全状态；`TunnelsManage` 需要 Controller 会话。策略同时识别原始 JWT `role` 与框架映射的角色声明，且从不信任客户端 app id。配置文件、隧道和 Token 变更写入不含请求正文或 TOML 的脱敏审计记录。
- 外部运行时检测只接受规范绝对文件路径，检查存在性和可执行状态，并且只通过 `ProcessStartInfo.ArgumentList` 调用 `<固定路径> --version`。检测期间不会修改、启动、升级或终止外部可执行文件。
- 应用配置文件会按配置文件串行化工作，写入私有临时 TOML，调用 `<固定路径> verify -c <固定临时路径>`，然后替换托管配置并以参数列表启动 RelaxKonOS 拥有的 `frpc` 子进程。验证或启动失败会返回稳定问题代码并保留/恢复上一配置。停止操作使用已保存的进程对象及 PID/启动时间检查，绝不按名称查找或终止进程。

## 支持的配置范围

仅接受 `tcp`、`udp`、`http` 和 `https` 期望状态。生成器使用封闭架构：服务端主机/端口、Token 认证、TLS 启用、本地主机/端口、远端端口/域名以及每个代理的传输压缩/加密。它不会输出 `includes`、插件、环境替换、任意 TOML、任意命令参数、OIDC、STCP、XTCP、visitor 或 `frps` 设置。

桌面隧道管理器作为官方可选应用包（relaxkonos.tunnels）交付，可从应用商店安装。启动要求当前 Server 提供 server.tunnels 能力。读取和管理权限分别授权，FRP 运行时仍在组件中心管理。

Avalonia 隧道管理器是包含“概览、隧道、FRP 服务器、运行时”页面的单窗口工作区。桌面传输层拒收含凭据的列表和 FRPS 状态，也拒收重复档案、重复定义和标识错配的编辑回执。保存时核对定义所属档案、新建修订 1 或更新后的下一修订。派发时复核工作区及授权，写请求遇到 401 不自动重发，隧道请求禁用正文诊断采集，详见[验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#tunnel-credentials-1134)。桌面 SDK 对摘要继续脱敏，宿主控制权不授予只读应用凭据访问权。列表、日志和隧道定义编辑器使用不含 Token 的配置摘要。打开配置编辑器时单独读取当前配置。隧道客户端将请求绑定到创建请求时的登录会话，禁止自动跟随重定向。配置文件和隧道编辑器在独立窗口打开；每个服务器行可打开独立的自动刷新日志窗口，因此可同时查看多个服务器日志。它会为每个请求使用已认证会话的绝对 Server URL（从不依赖未设置的 `HttpClient.BaseAddress`），支持配置文件/隧道期望状态 CRUD 和显式外部运行时探测，profile 编辑器可显示和编辑已保存的 Token。运行时安装除了 Server 端确认检查外还需 UI 中明确确认。

## 运行时信任与发布操作

托管运行时变更使用统一 `POST /api/v1.0/installations/Frp/{Install|Upgrade|Repair|Uninstall}`，需要 Controller、宿主授权、显式确认和稳定幂等键。安装/升级/非回滚修复指定固定版本；回滚为 Repair + rollback。

响应、活动查询、按 ID 恢复与取消遵循公共 Installations 契约。安装支持宿主下载、经 `/installations/Frp/file-reference` 暂存的服务器归档、经 `/installations/Frp/package` 上传的手机归档；请求只带 FileReferenceId，包引用只支持 Install。

运行时安全状态读 `/tunnels/runtime`，下载信息读 `/tunnels/runtime/download?version=...`，指定外部文件探测为 POST `/tunnels/runtime/external/detect`。

使用宿主固定信任清单的安装来源必须匹配当前 RID、HTTPS 官方 GitHub 发布 URL、固定 64 字符 SHA-256 与受支持归档格式。归档先进入私有临时文件，解压前必须与信任清单 SHA-256 匹配；没有 latest 或旧 runtime/managed 安装路由。

安装管线以有界流下载到私有临时文件，解压前验证 SHA-256，拒绝路径穿越、符号链接/设备条目、过大条目及意外归档内容，只解压 `frpc` / `frps`，检查 `frpc --version`，再以原子替换私有 `state.json` 指针激活新版本。旧版本保留在独立版本目录中；回滚会在切换指针前再次验证旧 `frpc`。下载、校验和、解压或健康检查失败都不能替换当前版本。

随附的 `appsettings.json` 固定了 FRP `v0.71.0` 的 Linux x64/arm64 与 Windows x64/arm64 资产及 GitHub 发布 SHA-256。主机没有匹配 RID 条目时返回 `tunnel.runtime_release_not_configured`，而不是下载未验证二进制；绝不可将发布版本选为“latest”。

Server 验证套件使用本地 `tar.gz` 夹具和可替换 HTTP 客户端，覆盖成功安装、当前/上一版本切换、回滚、错误校验和拒绝、意外归档内容拒绝及“期望状态 → `frpc verify` → 进程启停”、修改后尚未应用、重新应用、脱敏日志和 Token 生命周期。它不需要网络下载或本地安装的 FRP 二进制。

FRP 官方配置参考将 `frpc verify -c <config>` 作为此处使用的验证协议。官方发布页会公布逐项 SHA-256；公开托管安装器前，发布清单必须复制这些值。实际工作时必须重新验证上游兼容性和生命周期信息，不能从本文推断版本。

## 运维

系统版可为单个受管定义和服务 ID 启用[登录告警](RelaxKonOS.EventAlertCenter.md#85-隧道)。采样只读，不启动、停止或重新应用实例。Linux 系统版在 Core 停机后由独立服务 `relaxkonos-tunnel-watch.service` 接手，Windows 系统版只在 Core 在线时采样。

独立 frpc 的登录快照按当前进程内最后一条明确的登录成功、连接失败或认证失败记录判定。Helper 协议及 Windows 组件状态文件统一使用必填的 `Login` 枚举（`Unknown`、`Connected`、`ConnectionFailed`、`AuthenticationFailed`）。更新时需同步部署 Server、Helper 与 Windows 组件服务宿主，并由新宿主重新生成进程状态。普通活动不改变登录结果，每条日志只输出该条对应的固定摘要。Windows 组件服务在子进程切换时清空状态与日志，忽略旧子进程的迟到输出。Linux Helper 按当前启动、单元、服务运行编号和主进程号查询最近 200 条日志，读取后复核进程启动时间与路径。缺少可用日志或没有明确记录时不推断已连接。登录成功仅表示控制连接的最近一次登录结果，不证明代理端口可达或连接仍存活。

私有生成文件位于 Server 内容根目录下的 `data/tunnels/frp/<profile-id>`；Unix 上目录权限收紧为 `0700`，TOML 和备份文件为 `0600`。运行时版本和状态指针同样是私有的。Windows 使用服务账户的数据目录，部署时必须以 ACL 只允许该账户访问。

绝不修改 Defender。被隔离或缺失的运行时会报告为不可用；RelaxKonOS 认证和 LAN API 不依赖 FRP。运行时 stdout/stderr 会被读取并限制为每配置文件 200 行脱敏日志，专用读取端点绝不返回生成配置或凭据。只有 FRP 报告成功登录服务器后状态才变为 `Connected`；可识别的认证失败显示为断开，而不会伪造健康状态。

应用时记录 profile revision、排序后的隧道 ID/revision 和受保护 Token 版本的内存 SHA-256 指纹；它不公开、不持久化，不包含明文 Token。运行中修改任何关联期望状态后，列表投影为 `SavedNotApplied`，缺少已应用指纹时为 `Unknown`，禁用隧道不显示 `Connected`。重启后 Helper 的进程状态不能单独证明当前期望状态已应用。子进程日志/退出回调只更新仍属于当前 profile 的原进程实例，旧实例迟到事件不得覆盖替代实例。`Connected` 不证明每个代理注册或公网可达。

236 版中 Profile、隧道定义和 Token 的变更与相应审计使用同一 SQLite 事务。切换认证方式或删除配置时，凭据清理和配置写入一同提交。Profile/隧道创建和修改、Token、应用、停止为同步 API，没有 operation ID 或幂等键；丢失响应须核实当前事实，不能宣称自动安全重放。运行时安装的长任务和稳定键是不同契约。专项检查 `--frpc-state-only` 与 `--frpc-lifecycle-only` 使用本地夹具，真实 frps、公网与 Windows Helper 仍需对应环境验收。Android 交互与实现范围由 [Android FRP 文档](../../Client/RelaxKonOS.Client.Android/docs/features/Tunnels.md) 维护。

## 托管 frps 配置、版本与进程事实

frps 为宿主级资源，配置包含 bind 地址/端口、允许端口/范围、可选 HTTP/HTTPS vhost、强制 TLS、Token 和可选 Dashboard 地址/端口/账号/密码。配置保存要求 confirmed 和原 expectedRevision（首次 0），锁内 CAS 成功后推进保存 revision；冲突 409 并记录失败审计。

配置文件直接要求当前 revision 字段，不解析旧格式。Token/dashboard 密码限制为有界单行值，由 Data Protection 保护；空白替换保留旧秘密。控制端 PUT 和编辑器 GET 返回保存的 Token 和 Dashboard 密码，编辑器直接显示。Controller 编辑 GET 继续记录读取审计。

DTO 同时返回保存 revision 和活跃进程的 appliedRevision；保存不重启，旧进程保持旧 appliedRevision。已运行的 Start 若版本不匹配不会隐式应用，要求显式 Stop/Start；成功 Stop 返回 Disconnected。各监听使用其实际绑定 IP 探测占用，包括独立 Dashboard 地址；失败返回稳定问题码。进程生命周期由系统服务管理器持有，只有确认服务停止后才清理运行时和管理记录；外部 FRP 程序仍以普通 Server 身份运行并随 Server 停止。

Windows FRPS/FRPC 使用独立 SCM 服务，Linux 使用独立 systemd unit，每个 FRPC profile 对应一个实例。Helper 仅执行受限服务管理，Server/Helper 退出不停止独立实例。服务持久化保存 appliedIdentity：FRPC 使用配置指纹，FRPS 使用保存 revision；Server 重启后按服务实际状态读取应用证明，不再凭内存推断 Unknown。

缺失/外部修改的服务配置拒绝覆盖，Running 仍不证明公网连通。详见 [独立服务进度](../services/ServerProcessSupervision.md)。

`--frps-only` 使用隔离 SQLite/Data Protection 和独立服务传输替身，覆盖保存/应用版本、Server 退出后实例保留、重新创建管理器后的状态/版本恢复、显式停止、秘密审计及占用拒绝。`--independent-component-services-only` 检查实例命名隔离、路径边界和结构化应用证明。真实 SCM/systemd、FRP 协议与重启验收仍需要隔离主机。

### 组件中心入口

组件中心将 frpc 与 frps 分为独立目录项；frpc 读取程序探测，frps 只读服务状态，不能用 frpc 版本或保存配置代替 frps 程序安装证明。 安装、更新和卸载从组件中心发起，隧道管理器负责业务配置及服务启停。

## Linux 更新与卸载

平台卸载脚本须在命令行逐项传入维护清单。只有清单明确包含 frp 时才调用 FRP 维护入口。清空平台数据或设置环境变量都不能代替选择。

Linux Helper 在首次应用配置后若启动失败，会停用并移除本次 systemd 单元及其应用证明。已有实例仍走原配置回滚。隔离 Linux x64 systemd 实测覆盖端口占用、清理、重试和原有实例回滚。

frpc/frps 的 Linux 直接下载面板增加受管更新、保留业务配置卸载，复用 FRP 领域安装台账。两项都作用于整个 frpc/frps 包；更新要求所选 pin 的版本更高，Server 与 Helper 同时认可来源及摘要；卸载无需选择归档版本。执行先停止受管隧道及 frps，更新完成后由业务入口重新启动。旧版本默认 URL 并非缺少按钮的唯一原因，原计划与面板也只开放首次安装；本次不取消 pin 信任门禁、不自动扩大版本目录。新增包生命周期仍待真实 Linux 跨版本和中断恢复验收，MR-04 不关闭。详见[组件实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。

### Linux 系统版保留配置卸载

固定归档 v0.71.0 的 Helper 持有组件锁后核对版本收据、两个程序摘要和完整实例清单。每项要求配置与实例记录齐备、单元正文与声明一致、无覆盖配置，运行中还要校验主进程映像。未知条目、额外服务或文件漂移导致拒绝。组件中心的 Linux 卸载把停止独立服务交给同一个 Helper 事务。平台维护入口也走该事务，即使已经没有 Server 本地版本指针。Server 清除缓存前后核对完整性清单，只移除经过核验的文件。

卸载写入 `/var/lib/relaxkonos-components/frp-removal.json`，保存原服务及开机启动状态、配置与记录摘要。中断后禁止新安装和启动。先核对现场再显式重试原卸载，不能直接删记录。已移除的服务不会重新启动。成功后在 `/var/lib/relaxkonos-components/frp-retained-<操作编号>/` 留下完成记录和原配置，目录权限为 0700。配置可能含密钥，只允许管理员处理，重新安装不会自动启用这些配置。卸载不删除专属系统账户。使用 Helper 独立安装且平台内没有关联定义、凭据或恢复材料时，未选中 FRP 的平台卸载或清空会保留独立服务。新安装可以通过 Helper 重新核对进程和应用证明，不会自动重建平台内的隧道定义。验收步骤见[运行中 FRP 选择性卸载](../../Tests/Deployment/IndependentServices.Acceptance/README.md#在-ubuntu-私有系统中验证选择性卸载)。停服中断重试不提供自动恢复原服务的保证。

Ubuntu 隔离 systemd 使用真实 FRPS 和两个 FRPC 复核停服期间流量、未知文件、最后一项配置漂移、Helper 中断及显式重试。见[实机记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。固定归档测试不覆盖跨版本更新。

## Linux 系统版独立实例发布

管理员通过 [实例授权接口](../architecture/RelaxKonOS.Protocol.md) 给当前用户和设备单独发放 `read`、`bind` 或 `publish`。后者包含前者的权限。解绑和撤销只改平台记录。启用发布策略后，配置档的直接启动和停止不能绕过该策略。管理员撤回策略前应先核对回执，存在未决发布时服务变更和显式移除均被阻断。

目前只支持已核实的 systemd 客户端、回环 FRPS 和一个回环 TCP 代理。只允许在两个预先声明的 HTTP 后端间切换。服务器地址、端口、代理名、传输设置、令牌和其他配置都必须保持一致。Helper 在本机按原配置计算替换后的内容，与草稿摘要比对。Core 的发布命令不传 TOML、令牌、文件路径或可执行命令。

管理员在 `/var/lib/relaxkonos-components/frpc-publications/<小写无连字符服务ID>/` 预置 root 所有的 0700 目录。以下文件均为 root 所有，权限为 0600，父目录不允许非 root 写入。

- `policy.json` 严格使用 `{"ServerPort":17099,"RemotePort":19090,"First":19999,"Second":19998}` 这样的结构。四个端口须不同且在 1024–65535 内，分别为控制端、代理入口及两个后端。服务目录和策略在卸载时按独立组件规则处理。重用服务编号前应核对并撤回旧策略。
- `journal.key` 与 `probe.key` 是分别生成的 32 字节随机密钥。恢复密钥不交给后端。为两个受控后端单独部署探测密钥。Helper 经代理端口请求 `GET /.well-known/relaxkonos-frpc/<nonce>`，挑战为 64 位大写十六进制。后端使用自身监听端口组成 ASCII 文本 `frpc/v1/<十进制监听端口>/<nonce>`，以探测密钥计算 HMAC-SHA256，响应 HTTP 200 和原始 32 字节。禁用重定向、环境代理和连接复用。

Helper 在生命周期锁内验证原流量，使用独立服务身份执行 `frpc verify`，写入 AES-GCM 保护的恢复记录，再原子交换包含 `active.toml` 和 `instance.json` 的目录。配置保持 root 与专用组可读的 0640，恢复记录为 0600。切换会重启该实例并短暂中断连接。新进程、配置与流量均通过后才确认。失败时仅当原目录和候选目录均未漂移才换回，再验证原流量。Core 中断后用原操作号读取 Helper 回执。Helper 自身中断时，保留未决记录和现场，无法核实的操作禁止自动重放。

## Windows 系统版独立实例观察

当前控制端的管理员可按[实例授权协议](../architecture/RelaxKonOS.Protocol.md)对指定的组件服务授予读取或绑定权，撤权需要同一服务编号和原授权代次。宿主决定服务类型，不接受路径、服务名称或其他客户端指定的进程。授权不等于服务存在。读取时 Helper 核对 SCM 注册、受保护的程序与配置、启动时间、父子进程以及已应用的配置标识。Windows 不授予独立服务发布权。

## 平台卸载与发布恢复

Windows 个人版移除专属 Helper 时保留同级 `runtimes` 子树，包括 FRP 程序和实例配置。清空平台数据不改变此边界。独立选择 FRP 组件时仍按原有的归属和发布核查执行。

235 版检查隧道模块停用、停用后启动、显式移除 FRP 组件和清空平台数据。四张独立实例表按组创建。整组未创建可继续，缺表、表被替换、未知发布状态和 `Pending` 均阻断。授权过期、撤销或删除草稿都不能替代发布回执。`Ready` 尚未下发，`Verified`、`Rejected`、`Restored` 已结束。此项只读检查不解密凭据，也不证明目标配置正确。

清空平台数据还要求服务端配置、隧道定义、凭据与实例绑定为空。渲染目录、独立恢复材料、托管 frps 数据和平台内 FRP 运行目录有内容时保留数据。需要先在应用中核对发布状态，或选择保留数据卸载。显式移除组件仍单独核对归属与依赖。Linux 系统版及 Windows 两种模式在平台计划复核后才执行包含 FRP 的组件批次。涉及 FRP 的清单不接受 Linux 系统版或 Windows 两种模式的跨进程跳步恢复。组件回执未通过时保留平台程序和数据，FRP 的单项结果见[组件清理记录](../../deployment/README.md)。

### 单条隧道定义删除

415 版起使用[隧道协议](../architecture/RelaxKonOS.Protocol.md)的评审、执行和收据查询。先停止所属档案对应的 frpc，处理所有绑定和未完成的发布。两个阶段均与应用和停止共用档案锁，Windows 与 Linux 同时核实 Helper 进程状态，避免档案改为外部模式后遗漏旧托管进程。执行时复查定义和配置的内容摘要、归属、修订及会话权限。只有定义、审计和收据一起提交才算完成。其他定义、配置、密钥和原生文件保留。配置档案本身的删除是独立操作。

定义和空档案的立即移除共用一条事务内执行路径。评审保护内容包括用户、工作区、运行模式、目标、到期时间和内容摘要。调用方持有已停止实例的锁并开启事务，执行器再次检查归属、绑定、未完成发布和摘要。事务提交前的回执不能用于宣告成功。外层回滚会同时恢复定义并撤销审计和回执。评审和删除都检查八张关联表的类型、删除触发器和入站外键。只允许既有的档案解绑触发器和绑定表到档案的级联关系，存在实际绑定仍会拒绝删除。未知触发器、额外级联、审计插入失败均不得留下删除结果。平台卸载也会在持有写事务时调用相同的执行器。

### 平台卸载时处理隧道记录

桌面隧道管理器 1.1.2 在服务器和隧道列表提供“卸载时删除…”入口。刷新两份列表后，按执行顺序勾选记录，核对名称、标识、修订以及令牌去留，再确认授权。没有默认选项。已连接或正在启动的档案下不列出定义。是否确实停止且可以删除由主机复核。

[桌面 SDK](../../Framework/RelaxKonOS.App.SDK/ServerTunnelContracts.cs) 的 `ReviewUninstallAsync`、`AuthorizeUninstallAsync`、`RevokeUninstallAsync` 和 `GetRemovalReceiptAsync` 均需读取和管理权限。授权码默认隐藏。显示后将整串交给本机卸载脚本，保持窗口打开。关闭时尝试撤销，断线或撤权后不能保证撤销成功。签发结果不明时不重试，先核对卸载回执并等待授权过期。

在开启隧道模块的 Linux 系统版或两种 Windows 安装上，由当前控制会话调用[卸载评审和授权](../architecture/RelaxKonOS.Protocol.md)。与立即移除使用同样的记录选择和确认字段，分别请求 `POST /api/v1.0/tunnels/uninstall/review` 和 `POST /api/v1.0/tunnels/uninstall/authorize`。保留 `operationId` 用于核对回执。授权码 `authorizationId` 仅交给[本机卸载脚本](../../deployment/README.md#随卸载删除指定隧道记录)。停服前可向 `POST /api/v1.0/tunnels/uninstall/revoke` 的 JSON 正文提交 `authorizationId` 撤销，成功返回 204。三项交接请求的成功响应均要求 `Cache-Control: no-store` 和 `Referrer-Policy: no-referrer`。授权码不进入 URL。撤销和重复签发后需要重新评审。

定义和档案是分开的目标。授权删除定义会保留档案和令牌。删除档案要求其下已经没有定义，同时删除其保存的加密令牌。含定义的档案须先处理定义，再读回档案并评审。不会自动停止、解绑、修改外部配置或删除原生文件。

两种系统版和 Windows 个人版均在 Helper 停止前请求 Server 正常退出。Windows 个人版由安装所有者在原桌面会话执行。停服交接时按档案获取一次停止锁，复核 Helper 状态、会话、授权期限和数据修订。不能证明进程已停止的档案不交接。离线驱动逐条重查主库身份、主体和工作区、记录版本、内容摘要、绑定及未决发布，原子提交删除、审计、收据和授权消费。保留数据后可以在同一工作区按 `operationId` 查询原收据。整库清空会删除回执。

[第 666 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-tunnel-666)在 Windows 个人版普通桌面上先授权删除停用草稿，保留数据重装后核对草稿回执与连接档案中的测试令牌。随后单独授权移除空档案并清空测试安装。该场景没有运行 FRPC。

### 令牌与档案的条件写入

421 版的独立凭据入口 `PUT /api/v1.0/tunnels/profiles/{profileId}/secret` 要求同时提供 `token` 和 `expectedRevision`。桌面编辑器使用最近一次读取或保存档案得到的修订。在 SQLite 写事务中，服务端核对归属和当前修订，写入加密值，更新档案时间并把修订加一，再写成功审计。成功返回 204。缺少修订或有未知字段返回 400，修订不符返回 409。即使令牌内容相同，成功写入也使旧的档案编辑、移除评审和发布输入失效。若结果不明，重新读取前不要用新的修订自动覆盖当前令牌。

### 空档案与所存令牌删除

416 版统一使用 `dataId`、`recordId`、`profileId` 和 `revision`。确认档案删除后，服务端复核档案归属、修订、加密令牌、绑定、发布和停机状态。任何关联定义都阻断删除。凭据已变化、操作失去控制权或审计失败时整笔回滚。服务停止和原生文件处理均由独立操作完成。平台清空预检继续以 `tunnels.definitions` 汇总整个隧道领域的保留原因，该汇总不授权批量清理。
