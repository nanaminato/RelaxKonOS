# Squid HTTP 代理网关

桌面端允许观察端读取账户和配置。预览、原生校验、账户变更、生命周期操作及桌面操作查询要求工作区控制权。窗口绑定原登录、用户、设备、工作区、服务与地址，在取令牌后、派发前和返回时复核。授权版本变化使原调用失效。客户端不跟随重定向，不自动重发，调用方可按原幂等键核对已受理操作。[桌面撤权复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#proxy-workspace-1133)

状态：已实现后端 API、Avalonia 内置应用与 Android 管理应用。软件安装与卸载由组件中心管理，主机恢复由管理员操作；Ubuntu 26.04 / Squid 7.2 的包管理、配置、服务控制与 HTTP/CONNECT 已实机验证；Debian 等其他发行版及故障恢复场景仍需分别验收。

## 定位与架构

Squid 管理其他客户端经本机访问 HTTP/HTTPS 的入口；Mihomo 管理出站代理运行时。Squid 独立使用 `GatewayProxy` 协议和 Server 服务，不注册为 `IProxyEngine`，不改变 Mihomo 的订阅、TUN 或系统代理。

```mermaid
flowchart LR
    Client[管理客户端 / API] --> API[Gateway Proxy API]
    API --> Renderer[结构化校验与配置预览]
    API --> Ledger[监听变更评审与回执]
    Ledger --> Helper[受限 Privileged Helper]
    Helper --> Parse[squid -f candidate -k parse]
    Parse --> Config[备份 / 原子替换 squid.conf]
    Config --> Reload[systemctl reload squid.service]
    LAN[代理客户端] --> Squid[Squid HTTP / CONNECT]
    Squid --> Internet
    Squid --> Parent[可选 HTTP parent / Mihomo HTTP 端口]
    Parent --> Internet
```

官方说明：`http_access` 按顺序匹配；parent proxy 配合 `never_direct` 禁止绕过上游直连。实现遵循 [http_access](https://www.squid-cache.org/Doc/config/http_access/)、[ACL](https://www.squid-cache.org/Doc/config/acl/) 和 [Cache Hierarchy](https://wiki.squid-cache.org/Features/CacheHierarchy)。当前配置语法面向 Squid 5–7；其他版本不承诺兼容，实际应用必须通过本机解析器。参见 [配置指令索引](https://www.squid-cache.org/Doc/config/)。

## 已实现与后续阶段

| 能力 | 当前状态 |
| --- | --- |
| 状态：平台、已安装、运行、开机启动、配置归属、配置 SHA-256、恢复标记 | 已实现 |
| 结构化配置预览和独立原生语法校验，返回有界诊断 | 已实现 |
| 监听 IP / 1024–65535 端口 / 来源 CIDR | 已实现 |
| 域名白名单、黑名单，拒绝优先；HTTPS CONNECT 仅 443 | 已实现 |
| HTTP parent，上游不可用时不降级为直连 | 已实现 |
| 原生端口发布、可验证的重载、条件补偿和未决变更阻断 | Ubuntu 26.04 私有 systemd 启动与独立进程中断测试已验 |
| start / stop / restart / reload / enable / disable | 已实现，固定 squid.service |
| 操作 ID、幂等键、controller 写权限、observer 读权限、审计 | 复用现有基础设施 |
| 软件包安装 / 卸载 | Android 在应用内提供 APT 安装和卸载；桌面只在组件中心提供；卸载保留配置 |
| 编辑器读取结构化状态、desired/published 修订与磁盘漂移 | 已实现主机级持久化；尚未接入用户级 Configuration Registry，不宣称运行时 applied |
| Avalonia / Android 独立应用入口与编辑器 | 已实现配置表单、预览、校验、发布、服务控制和操作查询；Android 文档见其自有目录 |
| Basic 用户与密码哈希管理、凭据轮换 | 已实现独立账号创建、重置、启用／禁用、删除；桌面访问控制页 |
| access.log 解析、脱敏、保留策略、SignalR、统计 | 后续阶段；Squid 自身仍写标准 access.log |
| Firewall 来源限定规则及所有权清理 | 后续阶段；当前不会修改防火墙 |
| 从 Mihomo 当前有效配置自动发现 HTTP 端口并跟踪变更 | 后续阶段；当前手工填写 HTTP parent |
| 磁盘缓存、透明代理、SSL Bump、ICAP/eCAP、多实例、Windows Squid | 不在当前阶段；Windows 无 Squid 发行版，故不计划移植 |

运行时应用证明、日志和防火墙联动尚未实现。Android 产品设计和实现进度只维护在 `Client/RelaxKonOS.Client.Android/docs/`。

## 安全与配置语义

- 默认监听 `127.0.0.1:3128`，来源为 IPv4/IPv6 loopback。非 loopback 监听必须设置 `allowRemoteClients: true`，来源集合不能为空，禁止 `/0`。这不是公网暴露授权；管理员仍需限制来源和防火墙。
- 所有 allow 都与来源 ACL 相交；配置最后总有 `http_access deny all`。没有原生文本、任意路径、shell 或任意 service 参数。
- 先拒绝 manager、80/443 以外的目标端口、443 以外的 CONNECT、loopback/link-local/组播目标，再拒绝黑名单，最后处理来源与白名单。未设置白名单时，允许来源可访问未被拒绝的域名。
- `example.org` 匹配该域名；`.example.org` 使用 Squid 的域及子域语义。拒绝 `*.example.org`、URL、文件路径、换行及其他原生语法。国际域名先转换成 ASCII/Punycode。
- HTTP parent 支持主机名、IP 与端口，不支持 SOCKS 或上游认证。同监听端口的 parent 被保守拒绝以减少自循环；跨主机/跨端口循环仍须由管理员避免。
- 不开启 TLS 解密或磁盘缓存。CONNECT 是隧道，无法提供 HTTPS 内容审计。来源 CIDR 不是设备身份认证。Basic 代理认证不加密客户端到 HTTP 代理的凭据，即使目标为 HTTPS；应使用可信 LAN 或加密隧道。
- Helper 再次验证结构化数据并重新渲染。固定 `/usr/sbin/squid`、`/usr/bin/systemctl`、`squid.service` 和 `/etc/squid`；相关配置路径必须是 root 所有、非符号链接且不可被 group/other 写入的普通文件/目录。
- Linux User Mode 的 host 操作限制覆盖 `/api/v1.0/gateway-proxy`。Windows 可查询不支持状态，不能执行 Squid 变更。
- Squid 5–7 只有类 Unix 版本，没有可维护的 Windows 移植，因此 Windows 宿主不提供网关的安装、配置与服务控制。为避免用户只能看到"应用消失了"，Server 在**每个**可判定网关契约的平台都下发 `server.gateway-proxy`（Linux User Mode 除外，那里连特权 Helper 都没有）；客户端据此**保留应用入口**，窗口内用"不支持该服务器"状态说明本机无法提供网关，所有配置与服务动作保持禁用。

## 原生监听端口事务

全量配置发布路由已下线。结构化编辑器用于预览和语法校验。变更端口从当前服务对应的配置图开始，仅接受主文件中的单条简单 `http_port`，变更范围为 1024–65535，保留原地址、注释、其他指令、属组与权限。客户端只能提交服务端给出的资源引用、修订、目标端口和评审结果。缺少完整观察或预览授权时只读。

1. 预览绑定主机、会话、设备、主体、工作区、模块代次与原生修订，有效期两分钟。隔离校验使用发行版 Squid 与 bubblewrap 的只读候选文件树，无网络或 procfs。提交前再次核验授权、修订和相同候选摘要。
2. 管理者确认后提交 `report` 和 `confirmed=true`。操作号为 validationId 前 32 个十六进制字符按 UUID 的文本顺序分组。Server 重启后原评审失效，原主体、工作区、设备与应用仍可在同一主机查询原回执。
3. Helper 与服务、账号、组件操作共用 `/etc/squid/relaxkonos.lock`。恢复目录 `/var/lib/relaxkonos-squid-recovery` 要求 root 独占 0700，密钥和文件为 0600。AES-GCM 保护待处理镜像、许可与回执。非空目录缺少密钥时禁止重新初始化。只读核对不创建密钥。304 版起，在同一目录用 `O_TMPFILE` 写入匿名文件，刷盘并复核目录后用 `linkat` 发布，再同步目录。文件系统须支持匿名临时文件，Helper 须能通过 `/proc/self/fd` 建立链接。发布不覆盖已有许可、快照或回执。待核对时保留整个目录，不删除标记、不自动重发。
4. 停止时只更新配置。在线切换需主机管理员预先批准，固定的 `/etc/squid/relaxkonos-probe.enabled` 文件内容为 `loopback 18081 18082 18083` 加一个 LF。只支持显式绑定 127.0.0.1 的监听。受控源站占用回环端口 18081、18082 和按需使用的 18083，分别要求 200、403 和启用 NCSA 时的 Basic 407。由代理日志和本地源站共同核对一次性标记。仅在已有访问控制符合测试约定时启用。缺少可信日志或无法取得证据会阻断发布。
5. 在线切换前后验证实例与代理请求。若发布后未通过，则仅在候选文件图和实例仍匹配时恢复并复核。响应丢失时查原操作号。配置已写入、代理请求通过、已补偿和待核对是不同结果。[Ubuntu 验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#squid-生产路由和-systemd)

## 启动失败诊断与监听地址预检

- 端口发布保持原监听地址不变。停止时只能验证配置，不能确认将来启动时的端口可用性。
- **启动失败按证据命名**：`systemctl` 只报告 unit 失败，Squid 自己的 errno 在 unit 日志里。Helper 在动作失败时把 systemctl 输出与 `journalctl -u squid.service -n 40 -o cat` 一并作为证据回传（不把日志行交给客户端），Server 用 `SquidFailureClassifier` 判定：`EADDRINUSE` → `squid.listener.port_in_use`，`EADDRNOTAVAIL` → `squid.listener.address_unavailable`，其余保持 `squid.process.failed`。Squid 对两种失败都会打印同一句 `Unable to open HTTP Socket`，因此只在看到具体 errno 时才改名，绝不根据这句话猜测。
- 服务操作仅在受管配置与磁盘一致时引用保存的监听地址和端口。端口变更依赖原生图观察。
- 失败诊断不自动重启服务，不把原始日志文本发送给客户端。

## API

管理接口使用已有登录令牌，根路径为 `/api/v1.0/gateway-proxy/squid`。服务和包事务的原生观察使用 `GET /native/status`。维护流程需要综合恢复标志时读取 `GET /configuration` 的 `status.recoveryRequired`。单独的 `GET /status` 已下线。

登录主体、工作区、设备、会话和应用在请求执行前与返回前复核。账号和服务操作还在任务账本提交前复核管理权限。若提交后失权，客户端收到空体 403，服务端仍执行已受理任务。重新授权后使用原账号、原幂等键和相同请求内容取回原任务，不要为同一次操作另建请求键。[路由、任务和原生文件复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#squid-access-1082)

| 方法 / 相对路径 | 权限 | 请求与结果 |
| --- | --- | --- |
| GET `/configuration` | ProxyRead | `SquidConfigurationSnapshot`：最后提交配置、desired/published 修订、发布摘要、最近错误及实时 Helper 状态 |
| POST `/configuration/preview` | ProxyManage | `SquidConfiguration` → `valid/configuration/errors`；校验结果均为 200，不调用 Helper |
| POST `/configuration/validate` | ProxyManage | `SquidConfiguration` → `valid/problemCode/diagnostics`；校验结果均为 200，只原生解析，不发布 |
| GET `/native/configuration` | ProxyRead | `SquidConfigurationObservation`，原生配置文件与 include 的有序观察，不读取平台草稿 |
| GET `/native/status` | ProxyRead | `SquidRuntimeObservation`，服务状态、恢复标记与包事务信号 |
| POST `/native/listener/preview` | ProxyManage | `SquidListenerIntent` → `SquidListenerReview`，绑定当前会话、资源和修订 |
| POST `/native/listener/validate` | ProxyManage | `SquidListenerReview` → `SquidListenerReport`，由 Helper 在隔离环境验证候选配置，不写入 |
| POST `/native/listener/apply` | ProxyManage | `SquidListenerSubmission` → `SquidListenerReceipt`，必须明确确认 |
| POST `/native/listener/receipt` | ProxyManage | `SquidListenerQuery` → `SquidListenerReceipt`，仅查询当前主体的原操作号 |
| POST `/lifecycle` | ProxyManage | `{"action":"reload"}` 等 → 202 / operationId |

服务操作必须提供 1–160 字符的 `Idempotency-Key`。同一键只提交一个操作；不同配置或动作请使用新键。台账使用 `squid:` 键命名空间、`squid.*` 操作类型；202 的 `Location` 指向现有 `/api/v1.0/proxy/operations/{id}`，轮询至终态。台账和审计不保存原生配置、诊断或密码。validate 在请求中执行，诊断最多保留两个流各 8192 字符，单个进程超时 30 秒。

本地默认配置的 preview/validate 请求体：

```json
{
  "accessMode": "ipWhitelist",
  "bindAddress": "127.0.0.1",
  "port": 3128,
  "allowRemoteClients": false,
  "allowedNetworks": ["127.0.0.1/32", "::1/128"],
  "allowedDomains": [],
  "deniedDomains": [".blocked.example"],
  "upstream": null
}
```

结构化配置只用于预览和校验，HTTP 接口不提供整份配置替换。链到 Mihomo 时将 upstream 设置为 `{"host":"127.0.0.1","port":7890}`，并确认这确实是该主机的 HTTP/mixed 监听端口；不依赖硬编码默认端口自动推断。

## 客户端使用

桌面 Squid 以官方可选包 `relaxkonos.squid` 提供。应用商店在安装时联合检查 `relaxkonos.proxy` 服务端模块与 `server.gateway-proxy` 能力。安装后，应用，在所有声明 `server.gateway-proxy` 的服务器上可见（Windows 与 Linux 系统模式；Linux 用户模式没有特权 Helper，不声明）。Windows 上打开只会看到"不支持该服务器"提示，配置与服务动作全部禁用（前提是特权 Helper 正常应答；Helper 缺失或不可达时窗口显示"不可用"，不把部署故障说成平台限制）。服务器预装发行版 Squid 后，打开应用，编辑监听地址、来源 CIDR、域名 ACL 和 HTTP parent，预览并按需原生校验。原生配置页单独提供监听端口预览、校验、确认发布和原回执查询。

桌面窗口采用与 mihomo 管理器一致的侧栏导航，分为运行状态、代理入口、域名规则、HTTP 上游、访问控制、配置发布和设置七页。阻断说明集中显示在运行状态页顶部，不再占据所有页面；底部状态栏始终保留当前状态。固定动作栏提供放弃修改、原生校验和预览，生成预览后自动切到配置发布页。监听、域名、上游、访问模式和账号通过各张卡片右上角的动作按钮打开独立可滚动弹窗，对话框标题取自该卡片，主页面不铺开输入框。关闭弹窗保留本地配置草稿，账号密码清空；只有保存、应用或确认动作才提交。切页保留编辑草稿；窗口宽度低于 620 像素时侧栏折叠为菜单。

运行状态页显示服务状态、恢复标记和组件入口。编辑器保留本地草稿，提供预览和校验。原生配置页按 include 顺序显示实际声明。历史整份配置的摘要不会覆盖原生观察。

桌面操作逻辑的约束：

- 服务事实（运行、开机启动、期望/发布修订、磁盘一致性）与草稿分离。刷新时，未修改的表单跟随新的已保存配置，旧预览和校验详情一并清除。有本地修改时保留输入，包括尚未填完的字段。读取失败后保留上次成功读取的比较基准，不再声称当前配置与服务器一致。只有草稿和已保存配置不同时才能“载入已保存配置”。
- 桌面端停止或重启 Squid 前提示代理中断影响，按钮明确显示“停止”或“重启”。确认期间暂停其他写入，取消、权限失效或状态快照变化均不提交。完成后读取宿主状态。创建账号时就地提示用户名格式、重名和密码错误。编辑已有账号时固定用户名，提交成功后返回列表，关闭弹窗清空输入。已保存配置或草稿需要密码时，最后一个启用账号只能重置密码。删除代理账号前显示用户名，确认后再次核对所选账号。
- 生命周期操作仍受原有受管标记限制。原生监听端口变更不会把主机配置标为已接管。
- 结构化草稿由共享 `SquidConfigurationRenderer` 校验。编辑后上次校验结果失效。未提供整份覆盖入口。
- 原生配置页须先预览、再校验，只有通过校验且评审仍有效时显示确认按钮。回复丢失后可查原回执。
- 阻断提示与动作栏承载结果：待确认操作带上操作 ID 和继续查询按钮；成功、失败与传输错误显示在固定动作栏，宿主事实不会被一次被拒绝的写入清空。

客户端通过 `server.squid.read` 和 `server.squid.manage` 访问原生配置。观察者只读。账号与服务操作仍用请求键和操作号跟踪。端口发布使用独立回执。桌面端待核对信息只保存在当前窗口，切换会话会清除旧主机的表单和回执。

Android 当前行为、持久化待确认记录和验证要求见 [Android Squid](../../Client/RelaxKonOS.Client.Android/docs/features/Squid.md)。

## 编辑器状态与发布记录

已有 `squid-configuration.json` 记录结构化编辑器上次提交的配置、修订和摘要。此文件缺失时，原生入口仍从 Squid 解析资源。整份配置的服务端写方法、Helper 命令和接管参数均已删除。已存在的队列责任仅可查询历史回执，不再发起旧写入。

GET `/configuration` 返回 `state`、实时 `status` 和 `matchesPublishedConfiguration`。受管文件摘要一致不代表运行时已采用或通过了流量核验。Helper 不可用时返回 503。

恢复查询确认 Helper 原发布后，可以先写入发布投影。原队列终态保存失败时，原操作继续保护新变更和模块停用。启用 Proxy 重启后按原 ID 结案。[恢复写回故障实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

## 部署与验收

在独立 Linux 测试环境中使用发行版 Squid，部署同一版本的 Server 和 Helper。先审阅访问规则与探针约定。

开发机检查：

```powershell
dotnet build RelaxKonOS.Server/RelaxKonOS.Server.csproj --no-restore
dotnet build RelaxKonOS.PrivilegedHelper/RelaxKonOS.PrivilegedHelper.csproj --no-restore
dotnet run --project Tests/Server/RelaxKonOS.Server.Tests/RelaxKonOS.Server.Tests.csproj --no-restore -- --squid-only
```

专项测试覆盖注入输入、空/非法集合、远程监听 opt-in、无约束 CIDR、ACL 顺序、IPv6、上游不直连、协议 round trip、服务到 Helper 的结构化边界和原生诊断传播。它不执行 Linux 原生命令。端点检查同时验证 200 结构化校验结果、必需请求键、重复提交只执行一次、操作终态及发布回读。

桌面专项检查：`dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests/RelaxKonOS.WindowPreviews.Tests.csproj --no-restore -- --squid-only`，覆盖权限、编辑保留、替换确认、原键原正文重试、恢复限制、按服务状态与接管状态启用的动作、就地字段问题、预览过期标记、预览后自动滚动到渲染结果和宽/窄窗口渲染。QA 截图输出到测试目录的 `preview-qa/`（`squid.png`、`squid-compact.png`、`squid-tall.png`、`squid-notices.png`、`squid-preview-scroll.png`）。

当前验收范围见[原生监听事务](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#squid-生产路由和-systemd)。以下场景按部署环境单独复核。

1. observer 可读状态、不可 preview/validate/lifecycle；匿名访问拒绝；Linux User Mode 拒绝网关 API。
2. validate 成功不改 squid.conf，不 reload；解析失败返回诊断，旧配置哈希不变。
3. 仅修改主文件的监听端口，另行确认 include、ACL、文件属组及权限保持。
4. 用 `curl --noproxy '' -x http://127.0.0.1:3128 http://example.com` 和 HTTPS URL 验证普通 HTTP 与 CONNECT；验证来源白名单、域名拒绝和 CONNECT 非 443 拒绝。
6. 运行与停止状态分别验证，未通过重载时核对补偿结果和待核对阻断。
6. 运行/停止两种状态分别 apply；reload 故障恢复原始配置；恢复也失败时 pending 保留，后续 apply 拒绝。
8. 在提交前后中断进程，核对恢复标记、原回执和未确认时的写入阻断。
8. 进程在发布窗口中断后状态显示 recoveryRequired；按恢复规程恢复，再验证可重新应用。

实现入口：`Shared/RelaxKonOS.Protocol/GatewayProxy/`、`RelaxKonOS.Server/GatewayProxy/`、`RelaxKonOS.Server/Endpoints/GatewayProxyEndpoints.cs`、`RelaxKonOS.PrivilegedHelper/SquidOperations.cs`。

### 桌面软件包控制

服务端 `POST /lifecycle` 仍提供 `install` / `uninstall` 动作（要求 `ProxyManage` 与 `Idempotency-Key`，经现有操作队列查询结果）；2026-10-29 起桌面应用不再提供安装/卸载 UI，改由组件中心调用同一路由。运行状态页保留启动、停止、重启、重载与开机启动切换，并在完成后刷新状态。确认对话框期间锁定重复提交；取消不会发送请求。平台不支持、只读、已有待确认操作或恢复标记时不允许安装和卸载。

自动包管理按 `/etc/os-release` 的 `ID`、`VERSION_ID` 和仓库共享的发行版清单判定，明确支持 Debian 12、13，Ubuntu 22.04、24.04、26.04，以及清单内的 Linux Mint 21.x、22.x。还须存在 `/usr/bin/apt-get` 和 `/usr/bin/systemctl`，不能仅凭 `ID_LIKE=debian` 将未知衍生版判为支持。状态契约的必需字段 `packageManagementSupported` 返回实际检测结果；桌面据此禁用安装、卸载并给出说明，配置与服务控制仍按各自条件判断。Helper 在执行时再次检查同一条件，仅调用固定 APT 路径和固定 `squid` 包名。安装先更新包索引，再以非交互方式安装并保留现有配置；单个包管理步骤最长十分钟。发行版安装脚本可能启动默认服务，安装后需检查实际状态，再预览和接管配置。其他发行版仍可通过管理员安装后使用现有配置与服务控制。

卸载先停止 `squid.service`、禁用开机启动，再执行 `apt-get remove --yes squid`，不执行 purge 或 autoremove，保留 `/etc/squid` 文件及服务端保存的编辑配置。卸载中断或失败不会自动重启服务；以刷新后的主机状态为准。软件包操作与配置及服务操作共享 Helper 文件锁；安装成功必须检测到固定二进制，卸载成功必须确认其已移除。Ubuntu 26.04 / Squid 7.2 的安装、卸载保留配置和服务控制已实测；Debian 12、13 等其他发行版仍需独立实机验收。

服务控制以及卸载前的停止／禁用操作使用三分钟超时，以覆盖 Squid 默认 30 秒的连接排空期和 systemd 的停止、启动时间。配置原生解析和状态探测仍使用短超时。

软件包操作派发后若 Helper 的 IPC 终帧丢失，Core 安装队列按原安装 ID 只读查询 Helper，并核对原提交与当前包身份。确认后用原 ID 结案，同键返回同一终态。缺少可核对的原回执时保留待核验，未完成的原生事务继续受包准入门禁保护。

Ubuntu 26.04 专属环境已验证固定包首次安装、升级和保留数据卸载的终帧丢失恢复。首次安装验证一次下载和实际服务启动，卸载验证配置和数据保留。[实机矩阵](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

首次安装和保留数据卸载的原应答与首次恢复查询应答均丢失时，重启继续按原安装台账 ID 查询。两条路径均已验证同键返回同一成功终态，包变更只派发一次。[恢复查询再次中断实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

### 访问控制与独立代理账号

`SquidConfiguration.accessMode` 是必需的当前协议字段：`ipWhitelist`（仅 IP）、`password`（仅账密）、`passwordAndIpWhitelist`（账密＋IP）。仅账密模式允许空来源列表，不输出来源 ACL；组合模式先拒绝不在白名单内的来源，再进行账号认证，密码不能绕过 IP 限制。域名与目标端口／地址限制在所有模式下保留。IP 模式不要求账号。认证模式在原生校验与应用时要求至少一个已启用账号，缺失时拒绝，绝不自动退回无认证模式。

`GET /accounts`（ProxyRead）仅返回 `username`、`enabled`。`POST /accounts`（ProxyManage＋幂等键）接收独立的 `create`、`setPassword`、`setEnabled`、`delete` 动作，仍通过操作队列报告结果。用户名限 1–64 个 ASCII 字母、数字、点、下划线和连字符，首字符必须为字母或数字；密码限 8–128 个非控制字符。创建或重置才接收密码，其他动作不接受密码。账号操作保存后重载发布，与未提交的配置模式草稿分开。认证生效时禁止禁用或删除最后一个启用账号；先新增可用账号，或明确应用 IP 模式后再删除。代理账号不复用系统登录账号。

密码只经认证的 HTTPS 管理 API 和 Helper 标准输入传输，不写入配置状态、预览、操作回执、审计内容或桌面持久文件。请求的诊断字符串将密码替换为 `[redacted]`。桌面提交后清空密码框；不确定请求仅在当前窗口内存中保留原请求和幂等键。关闭或会话失效清除该内存，已提交的服务器操作继续运行。

Helper 在 root-owned `/etc/squid/relaxkonos-users.json`（0600）保存随机独立 salt、100000 轮 SHA-512 crypt 哈希；NCSA 文件 `/etc/squid/relaxkonos.passwd` 只包含启用账号，以 root:proxy 0640 供发行版 `/usr/lib/squid/basic_ncsa_auth` 读取。使用 `credentialsttl 1 seconds`，账号变更后重载，凭据空闲缓存设为一秒。已有已建立 CONNECT 隧道不会被密码重置主动终止，后续新请求重新认证。哈希实现与发行版 NCSA helper 兼容，不增加 Apache 或第三方密码工具依赖。原生行为参考 [Squid NCSA 认证](https://wiki.squid-cache.org/ConfigExamples/Authenticate/Ncsa) 与 [认证参数](https://www.squid-cache.org/Doc/config/auth_param/)。

账号文件与 NCSA 文件发布共用 Squid 排他锁，生成 root-only 哈希备份，先写恢复标记再原子替换；重载失败时恢复原文件并重新重载，恢复失败保留标记。账号事务标记明确要求同时恢复 `relaxkonos-users.json.previous` 和 `relaxkonos.passwd.previous`（原先不存在的文件应删除），检查权限及认证行为后再移除标记。不可按单一 squid.conf 配置事务盲目处理账号事务。卸载保留这些文件与备份。

### 组件中心只读接入（2026-10-25）

Squid 新增组件中心只读状态面板，显示领域安装/服务/待恢复事实；无程序版本，也不将配置受管当成包所有权。 可信版本与安装事务尚未迁入，详见[组件实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。


### 桌面安装入口（2026-10-26）

本应用的宿主组件安装已移至组件中心，应用内不再提供安装、更新、修复、回退或卸载入口，也不保留常驻横幅；设置页的共享“组件依赖”区显示宿主实测状态并提供跳转（Project Editor 为“工具 → 组件依赖”）。业务配置与服务管理保留。各平台安装能力、冻结计划与台账路径见[组件中心实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。此项仅集中入口，不扩大运行时、信任来源、多版本更新或平台验收范围。

桌面 Squid 工作区分别请求读取和管理授权。已有 Proxy 授权的用户首次打开 Squid 工作区时需授予对应权限。

## 原生监听发布中断

在 239 版 Ubuntu 隔离实例上，主文件已写入新端口但 Helper 在重载前中断。重新登录后，原操作回执要求核对，旧端口仍可连接，新的发布无法覆盖现场。请同时核对磁盘配置、运行中的监听和原操作号。保留独立恢复目录及其密钥。见[实机记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#239-版-squid-原生端口写入中断)。

### Linux 本机管理员结案

在受影响的主机上以 root 执行 `RelaxKonOS.PrivilegedHelper --squid-reconcile pending`，取得待核对的操作号。核对原评审、主配置、引用文件、服务和实际代理流量。按本机变更流程恢复原配置或完成候选配置的启用。核对命令只验证当前状态并写回回执，不替换配置，不重载服务。

- 已恢复原配置时执行 `RelaxKonOS.PrivilegedHelper --squid-reconcile <操作号> original`。成功后回执为 `restored / reconciledOriginal`。
- 已启用候选配置时执行 `RelaxKonOS.PrivilegedHelper --squid-reconcile <操作号> candidate`。成功后回执为 `published / reconciledCandidate`。

命令在排他锁内根据受保护的原文件和当前引用文件重建评审修订，校验候选摘要和所选内容，执行原生解析，复查实例与完整修订。运行中还需按预先授权验证受控代理流量。停服时只核实配置。返回 0 表示结案或同一决定已结案，可从原会话主体查询回执。64 表示参数错误，77 表示非 root，66 表示未找到对应待核对项或无法核实。实例变更、引用文件漂移、密钥缺失或证据不一致时保留恢复目录，禁止手工清除待核对文件。
