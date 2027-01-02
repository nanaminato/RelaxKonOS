# RelaxKonOS WebServerManager / Nginx 集成设计

## 工作区与实例管理

实例管理路由使用公共观察作用域，按请求校验主机能力、账号、工作区、设备、会话和应用，返回前重新核对并禁止缓存。回执所有者取主机标识、账号 ID、工作区 ID 和应用 ID 的组合摘要，允许同一所有者换设备重连。显示名不参与匹配，旧显示名回执不回退认领。跨所有者查询、取消或补偿返回 404。原生站点变更、网站发布各自使用独立回执。

候选接入、生命周期、重载在队列锁内再次检查控制权及目标提权。补偿在锁内复核配置写入授权，取消核对控制权。配置测试在发现实例后、执行命令前复查控制权。后台执行只持有已受理的任务信息，不依赖发起请求的授权回调。

桌面宿主把当前实例选择限定在组件中心的 `IHostWebServers`，从应用 SDK 的 `IServerWebServers` 移除 `SelectCurrentNginxAsync`。读取当前实例仍由应用共享。桌面管理命令、原生站点评审及提交均检查控制端角色。提权等待期间撤销再授予权限会使原操作失效。退出登录时清空所选实例和相关状态，已受理的服务器操作按原操作编号查询。

实例管理接口在请求入口按当前设备、会话和控制租约核对工作区权限。工作区成员可以读取当前实例、观察状态、发现实例和查询本人在当前工作区发起的实例管理任务。选择当前实例、执行配置测试、接入候选实例、生命周期操作、重载、两种补偿及任务取消要求当前控制权。配置测试可能执行 Nginx，因此也属于管理操作。交接不会自动撤销已受理的后台任务。操作所需的提权、确认和幂等键检查仍各自生效。

## 原生站点读取

启用 WebServer 模块后，统一用 `GET /api/v1.0/webservers/native` 读取或刷新原生实例清单。原生发现的重复 POST 路由已删除。相同前缀下 `GET /{id}` 核对单个会话引用，`GET /{id}/sites` 展示该实例实际配置可达的 HTTP 站点。请求不接受查询参数，响应禁止缓存。外部修改可在重载前被观察到，主进程在线不证明已加载当前配置。登记表不是此读取的来源。

按实例查询时，完整清单确认缺失才返回 404。清单不完整且无法找到目标，或读取配置后丢失清单证据，返回 503。清单完整且发现实例在读取中消失或发生分歧时返回 409。工作区成员资格在采样期间丢失则先返回 403。Helper 返回的混合操作结果不得作为原生清单。

读取要求有效会话、当前工作区成员身份和文件读取权限。选择站点目录、评审与提交变更、受管发布还要求文件写权限及当前工作区控制权。选择目录另需列举权限。设备交接后，旧控制端若仍有读取权限，可以重新观察站点并按原编号查阅该工作区的原生变更回执。重新观察不再提供域名、端口或证书编辑操作，并隐藏证书选择与字段引用。尚未过期的评审、旧令牌中的控制者角色和提权授权均不能替代当前控制权。

Linux 系统版 Helper 仅检查系统 nginx.service、/usr/sbin/nginx 与 /etc/nginx 配置树，使用 Debian 布局的默认前缀和配置入口。sites-enabled 可通过单层链接指向同树 sites-available 下的普通文件。读取固定链接和目标，配置图再次核对物理身份及内容。无法确认时报告不完整，不给出可写修订。Helper 仅向 Core 返回脱敏的实例和站点投影。桌面 Web Server Manager 1.2.0 的“原生站点”页使用这个入口。受管部署与网站发布仍有独立记录。

### Windows 系统版原生读取

Core 与登录用户身份不同时，Core 通过专属管道让 Helper 读取实例和站点。Helper 仅检查本机策略指定的 Nginx 目录、`%ProgramFiles%\nginx` 和 `C:\nginx`。每个实例各自限定在自己的 `conf` 目录内。程序、安装根和配置根要求受管理员或 SYSTEM 保护。固定目录以外的进程路径不会扩展权限。默认只读。下文列出的停服实例可在本机授权后作有限变更。证书切换和在线重载仅限下文单独授权的独立进程。

- 对名为 `nginx` 的直接 SCM 服务，读取服务定义、参数和运行状态，运行时核对服务 PID、映像路径、进程创建时间和命令行。已停止的服务可按声明的配置入口读取磁盘，仍报告已停止。
- 对直接启动的实例，核对受保护的 `logs\nginx.pid`、进程映像、创建时间与实参。`-p` 和 `-c` 须解析为该安装根与 `conf\nginx.conf`。平台目录另核对受管标记和程序完整性，只有布局证据时进程状态为未知。
- 读取配置前后复核实例身份。发现未能关联的同名进程时撤下全量修订。无法核实任何实例时报告不可用，按引用读取返回 503。完整清单中不存在的引用返回 404。越界 include 只能得到不完整的站点观察。主进程存在不能证明磁盘改动已被加载。

### Windows 系统版停服站点变更

仅系统服务的 Helper 接受此操作。Windows 个人版、控制台调试宿主、受管目录以及多实例或覆盖不完整的观察均保持只读。运行中的独立实例须按下方在线变更要求单独授权。当前支持名为 `nginx`、已停止且启动类型为禁用的直接 SCM 服务。程序须为 `C:\nginx\nginx.exe` 或 `%ProgramFiles%\nginx\nginx.exe`，参数为 `-p <安装根> -c conf/nginx.conf`。进程、服务与配置来源须一致。

本机管理员在实例的 `conf\relaxkonos-publish.json` 放置下列策略。路径、配置和程序须由管理员或 SYSTEM 控制，不接受链接。将示例中的程序摘要替换为本机已核验的 `nginx.exe` 的小写 SHA-256，压缩包摘要不能代替程序摘要。第二个端口可填 `null`，所有字段都必须存在。

```json
{
  "First": "first.example.test",
  "Second": "second.example.test",
  "DefaultHost": "fallback.example.test",
  "ListenAddress": "127.0.0.1",
  "Port": 18280,
  "AlternatePort": 18281,
  "AllowNamePort": false,
  "ExecutableSha256": "fb41500aa2508f3d9f791e0888c75cacdbf21cd904826ae42a577e762e5858f5"
}
```

必填 `ListenAddress`，可选 `127.0.0.1`、`::1` 或本机的 RFC 1918 私有 IPv4、`fd00::/8` 范围内的 IPv6 唯一本地地址（ULA）。IPv6 策略值采用小写规范压缩形式，不含括号或区域标识。站点配置在地址外加方括号，如 `[::1]:端口` 或 `[fd87:3::1]:端口`。不接受 `Loopback` 旧字段、通配、映射、公网或非标准十进制地址。客户端只能在批准的端口之间切换，不能更换监听地址。

Windows 系统版的私有 IPv4 在线变更、证书切换和对端直连见[第 773 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-private-773)。同轮 IPv6 中断恢复使用回环，尚未在 Windows 验证 ULA 发布。

两种系统版都要求私有地址唯一归属一块已启用的非回环网卡。IPv4 排除所在子网的网络与广播地址（/31 和 /32 例外）。ULA 的接口前缀长度须为 8 至 128。Windows 要求地址状态为 Preferred。Linux 在当前网络命名空间核对 ULA 和网卡名称，拒绝暂定、重复地址检测失败及已弃用的地址。策略仅允许编辑已存在的精确监听。对照站与目标站必须使用同一地址。Helper 在评审及执行时检查本机地址，在线探测同时核对监听归属并将源和目标绑定到同一地址。地址消失后需恢复配置并重新评审。此授权不会增加监听套接字、修改网卡或放行防火墙。私网其他设备的实际可达性仍取决于网络和访问策略。

配置入口限 256 KiB 内的独立静态 HTTP 配置。第一站点为每个批准的端口提供默认响应，第二站点只能使用其中一个端口及一个目标域名。只允许下列指令，站点根目录是相对安装前缀的单段名称。注释和排版原样保留。

```nginx
worker_processes 1;
events {}
http {
    server { listen 127.0.0.1:18280; listen 127.0.0.1:18281; server_name fallback.example.test; root fallback; }
    server { listen 127.0.0.1:18280; server_name first.example.test; root site; }
}
```

本机管理员另行创建 `%ProgramData%\RelaxKonOS-NginxNative`，禁用权限继承，仅允许 SYSTEM 和 Administrators 完全控制。此目录独立于平台安装与数据目录，保存受 ACL 保护的本地密钥、加密的待处理快照和按操作号索引的加密回执。保留整个目录才能回查，不要单独删除密钥或未结案记录。日志目录也必须支持 NTFS 事务：首次创建密钥、保存待核对快照和写入最终回执时，先写入并刷盘，经目录复核后再提交事务；每项单独提交，已有文件不得覆盖。配置变更和回执写入之间中断时仍需本机核对。只读查询在空目录中不会初始化新密钥，未知操作返回 404，目录有历史但缺失密钥时返回 503。

通过现有原生站点评审、提交及回执接口变更配置。策略必填布尔值 `AllowNamePort`。为 `false` 时一次只改一个字段。为 `true` 时必须指定不同的备用端口，并允许将目标站的域名和端口合并为一次变更。缺少该字段或策略无效时只读。提交要求当前控制权、文件写权限和针对实例的 `NginxConfigurationWrite` 提权。Helper 在私有临时前缀内使用经摘要核验的程序对候选和实际写入的配置副本运行 `nginx -t`。提交前重新评审，使用 NTFS 事务复查文件身份、安全描述符和原始内容。事务能力不可用时拒绝写入。磁盘验证通过仅返回 `DiskVerified`，不会启动服务或声称已验证流量。若写入后校验明确失败，在身份和内容仍一致时按原字节回滚。无法确定结果时保留证据，阻止后续写入。

在本机提升权限后用已安装的 Helper 运行 `--nginx-reconcile pending` 查询待核对操作号。现场确认当前文件应为原内容或候选内容后，运行 `--nginx-reconcile <操作号> original` 或 `--nginx-reconcile <操作号> candidate`。此命令核对本机安装配置、程序、服务状态、策略及文件内容，再验证磁盘副本，只登记核查结果，不写入 Nginx 配置或重载服务。

### Windows 系统版独立进程在线变更

直接启动的独立实例支持域名和端口变更。在线 HTTPS 还可授权目标站在主证书和备用证书之间切换。沿用上方的受保护目录、二进制摘要、启动参数、发布策略、单文件静态配置和回执目录。不允许存在同名 SCM 服务，且必须能从受保护的 PID 文件核对唯一主进程。配置解析和现场核查允许显式指定 1 至 32 个工作进程。在线编辑只允许 1 至 30 个工作进程。实测 Windows Nginx 1.30.6 最多容纳 60 个工作进程，重载时新旧两组需要同时存在。31 或 32 个进程时仅可观察，不能评审、提交或派发重载，已有未决操作仍能核查。停服实例不需要同时容纳两组进程。`worker_processes` 必须为无引号、无前导零的十进制正整数，不接受 `auto`。该字段只供核对，客户端不能修改。Helper 检查创建时间、父子关系、程序路径和每个授权监听端口的实际归属。主进程的直接子进程数量必须与配置一致。不同端口可以归属同组的不同工作进程。Helper 同时读取 IPv4 和 IPv6 的 TCP 监听表，每个批准端口都要有监听，地址必须和策略一致。共享套接字可以对应多条记录，每条记录都须归属该组。另一地址族、通配地址或其他网卡上存在同端口监听时也不允许编辑。有其他无法核对的 Nginx 进程或监听者时拒绝变更。

管理员在默认站点和目标站点的根目录各放置一个不同的、无敏感内容的 `relaxkonos-probe` 静态文件。在同一个受保护的 conf 目录另建 `relaxkonos-reload.json`，必填 `ControlSha256`、`SiteSha256` 和 `Tls`。前两项分别为默认与目标站点响应正文的 64 位小写十六进制 SHA-256。两个摘要必须不同。域名使用小写。移除此授权文件会撤下在线编辑入口。仅在没有未决变更时调整策略和探测文件。

本机 HTTPS 授权格式要求：HTTP 写明 `"Tls": null`，漏填时不允许发布。HTTPS 的 `Tls` 对象包含必填字符串 `ControlSha256` 和 `SiteSha256`，分别是默认和目标叶证书 DER 的 SHA-256，小写 64 位十六进制。外层两个摘要仍绑定正文。HTTPS 还须在 `Tls` 内显式填写 `AlternateSha256`。不允许切换时填 `null`。允许切换时填备用叶证书的同格式摘要，必须与默认站和主证书的摘要均不同。缺少此字段的旧 HTTPS 授权不再接受。

- HTTPS 限在线独立进程。两个站点的每个 listen 均使用策略指定的地址及端口并加上 `ssl`，IPv6 地址加方括号，每站显式配置一对证书及私钥。以 `C:/nginx` 为安装前缀，默认站使用 `ssl_certificate C:/nginx/conf/tls/fallback.pem;` 和 `ssl_certificate_key C:/nginx/conf/tls/fallback.key;`，目标站主证书使用同目录的 `site.pem` 与 `site.key`，备用证书使用 `alternate.pem` 与 `alternate.key`。路径必须与前缀一致，使用正斜杠、无引号的绝对路径。禁止混合监听、变量、继承和额外证书指令。两个站点的根目录必须是前缀下实际存在且受保护的目录，不能使用 conf、链接或别名。
- tls 目录须关闭 ACL 继承，目录与文件只允许 SYSTEM 和本机 Administrators 访问，禁止链接。证书链使用 PEM，最多 16 张、总计不超过 1 MiB。未加密的 PEM 私钥只含一项且不超过 16 KiB。叶证书须与私钥配对且在有效期内，不能是 CA，若有增强密钥用法须允许服务器认证。默认站 SAN 覆盖三个域名，目标站 SAN 覆盖两个可切换域名。
- 评审绑定全部已授权证书和私钥的身份、内容及本机授权，包括尚未启用的备用证书。目标站主备证书都须覆盖两个可切换的域名。提交期间保持文件及路径句柄，验证前缀不复制私钥。每次 HTTPS 探测使用指定 SNI、新握手和授权的叶证书指纹，另核对主机名、有效期及正文。私钥、证书路径及原始配置不进入普通站点响应。
- 只有已授权且全部材料验证通过的在线目标站才提供 `previewCertificate`。使用站点返回的 `certificate.fieldRef` 和另一槽位的名称 `primary` 或 `alternate` 提交单项 `certificate` 变更。评审显示切换前后的槽位，绑定当前工作进程。Helper 同时替换目标站的证书链与私钥指令，核对配置并重载。原目标域名和端口的叶证书须变为授权的新指纹，正文不变。其余域名和端口的证书和正文均须保持原值。默认站不可切换。

评审时要求每个批准的端口对三个 Host 的 `/relaxkonos-probe` 均返回 HTTP 200 和预期摘要。评审绑定所有工作进程的 PID、启动时间和授权文件。Windows 连续读取同一个共享套接字时，可能返回不同的组内进程。即使端口表未列出某个子进程，也要核对其身份。任何一个子进程退出或被替换，均须重新评审。提交时重新核对后写入。Helper 从私有前缀使用固定摘要的程序和已核实的主进程号发送重载信号。只有全部旧工作进程退出、同一主进程的工作进程数恢复至配置值、监听归属和所有路由响应均通过复核才登记 `Verified`。重载已确认但流量不符时，在候选文件仍匹配的情况下恢复原字节，再重载并验证原路由。恢复成功时返回 `Restored`，其中 `probePassed` 表示候选配置的探测结果。候选响应不符时该值为 false。

重载结果不明时保留未决记录。上面的本机核查命令还会验证与当前磁盘配置对应的端口和响应，回执只记录当前验证结果。

原主进程退出后，普通核查仍会拒绝。管理员先用原启动参数独立恢复 Nginx，确认新主进程及预期文件内容，再于提升权限的本机终端运行 `RelaxKonOS.PrivilegedHelper.exe --nginx-reconcile <操作号> candidate --new-master <新主进程号>`。如已人工恢复原配置且流量一致，选择 `original`。该选项仅用于核对当前状态，不能重新执行变更。核查要求新主进程启动晚于待核查快照且实例指纹已变化，旧 PID 如仍存在，其当前进程也必须严格晚于快照启动。程序身份、参数、配置身份、ACL、两份授权和内容摘要均吻合。启动时间不可读、等于或早于快照、主进程身份不明或响应不一致时保留现场。Windows 将旧 PID 分配给其他进程或新主进程时，仍须显式指定当前主进程。核查前后复核主进程及全体工作进程，不发送重载信号。

加密的待核查快照同时记录原独立主进程号，不解析旧格式快照。已有最终回执时，相同操作号与结论只返回历史结果，不能用于证明当前进程状态。外部日志和配置随主机保留，平台清空重装不会解除未决写入阻塞；新平台身份不能读取原操作回执，须由本机管理员用新安装的 Helper 核对现有配置后再重新发现站点并提交新评审。本机独立测试已覆盖 4 和 30 个进程的重载、回滚，以及 31 和 32 个进程的拒绝派发。Windows 系统版整包已验[30 至 32 个工作进程的在线编辑边界](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#nginx-capacity-654)、[4 个工作进程换代和新主进程复用原 PID 后的证书核查](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#nginx-master-reuse-655)。[Windows 系统版运行中首次发布、更新和撤回](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#managed-nginx-live-680)已验证中断 Core 后按原操作恢复。站点仅允许回环访问。[个人版专属 Helper](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#personal-nginx-reload-682)已验通过普通账号管道重载，核对回环正文和原操作回执。外部访问、个人版完整发布中断和整机断电待验。其余逐轮实测记录见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。

## Linux 系统版域名、端口和证书切换

管理员可为独占的静态站点配置本地策略。默认只读。域名、监听端口和证书均可单独切换。只有明确授权时才可在同一操作中更改域名和端口。当前 `nginx.conf` 的 http 块须仅通过 `include /etc/nginx/conf.d/*.conf` 引入两个文件，每个文件有一个静态 server 块、一个明确 root、一个单值 server_name，无 location。目标只有一个明确地址的监听，对照站点必须在每个授权端口上各有一个同地址监听。在线发布时，Helper 同时检查 IPv4 与 IPv6 监听表。每个端口只能有一个与策略一致且由该主进程持有的监听套接字。同端口存在另一地址族的监听也拒绝交换。首次归属核对时已明确拒绝的操作在移除竞争监听后也不能重放，须重新评审。链接只用于观察。对照站点文件名须按序排在目标之前。

Linux 的 `nginx -t` 会实际尝试绑定地址。私有地址校验由一次性专用线程先创建独立的网络命名空间，确认命名空间已改变后，仅在其中的 lo 上配置同一地址的 IPv4 /32 或 ULA /128。校验器继承这个无对外接口的网络，仍在 bubblewrap 内以 65534 身份、无能力集校验原配置。回环配置继续使用 bubblewrap 创建的隔离网络。隔离或绑定失败时拒绝发布。

`/etc/nginx/relaxkonos-publish.json` 由 root 持有，权限 0600，最多 8192 字节。JSON 对象严格区分大小写，不允许重复或额外字段。

| 字段 | 内容 |
| --- | --- |
| ListenAddress | 必填字符串。指定 `127.0.0.1`、`::1` 或本机唯一的 RFC 1918 私有 IPv4 地址或 `fd00::/8` ULA，限制同上。缺少字段或与站点监听不符时只读。 |
| Target、Control | 目标与对照的 .conf 文件名，主名仅允许 ASCII 字母、数字、连字符和下划线 |
| First、Second、DefaultHost | 两个可互换名称及固定对照域名，三者互异 |
| Port、AlternatePort | 两个键均必填。Port 为 1024 到 65535 的整数。AlternatePort 为 null 时关闭端口变更，填写同一范围内不同的整数时可切换端口。缺少键或策略与实际监听不符时只读。 |
| Path | 静态 HTTP 或 HTTPS 探测路径，例如 /probe |
| AllowNamePort | 必填布尔值。为 true 时必须已配置 AlternatePort，允许同一次评审变更域名和端口。为 false 时保留单项变更。 |
| SiteSha256、ControlSha256 | 两个站点各自返回 200 时验证的正文 SHA-256，使用不同的 64 位小写十六进制字符串 |
| Tls | 必填。纯 HTTP 使用 `null`。HTTPS 对象必须同时包含 `Site`（主证书）、`Control`（对照证书）和 `Alternate`（备用证书）。不开放证书切换时写明 `"Alternate": null`。缺键时只读。 |

HTTPS 要求两个站点的所有监听都显式使用匹配策略的 `listen IPv4地址:端口 ssl;` 或 `listen [IPv6地址]:端口 ssl;`。每个 server 块各有一条直接声明的 `ssl_certificate` 和 `ssl_certificate_key`，使用 `/etc/nginx/tls/` 下的绝对路径。HTTP 层继承、变量、链接、混合监听或多套证书只提供观察。域名或端口变更保留原有 TLS 指令和监听参数。

每个非空证书对象各含三个必填字段。`Chain` 和 `Key` 只填文件名，首字符为 ASCII 字母或数字，其余可含 ASCII 字母、数字、点、连字符和下划线，最长 128 字符。`LeafSha256` 是首张证书 DER 字节的 SHA-256，使用 64 位小写十六进制。证书文件最多 1 MiB、16 张 PEM 证书。私钥为单个无口令 PEM 块，最多 16 KiB，root 持有，权限 0400 或 0600。只有证书与私钥匹配、叶证书在有效期内、非 CA 且用途允许服务端认证时才能评审。目标证书的 SAN 须覆盖 First 和 Second，对照证书还须覆盖 DefaultHost。

备用证书与主证书适用相同的校验规则。启用切换时，六个文件名须各不相同，三张叶证书的指纹也须各不相同。两个目标证书的文件身份均参与授权。即便只替换了未启用的私钥文件，旧字段授权也失效。切换在一次配置交换中同时修改目标站点的两条证书路径，保留其他配置字节，不写入证书和私钥文件。在线探测要求目标的叶证书变为指定证书，响应状态与正文保持一致，对照路由的证书和正文均不变。

Helper 将文件身份纳入评审，隔离检查只读挂载获准的文件。运行中按 Host 发送 SNI，每个端口、每次探测都要求全新握手，核对叶证书指纹、域名、有效期和正文。指纹由本机管理员指定，允许私有证书。此核验不证明公共 CA 信任链有效。更换材料后须重新评审。

两种系统版的目标站点在授权联合变更时返回 `previewNamePort`，同时保留 `previewName` 和 `previewPort`。当前控制者选中同一站点后，按顺序提交两个 `changes`，第一项为 `serverName` 和目标 `name`，第二项为 `listenPort` 和整数 `port`。两项各自附带本次观察的 `fieldRef`。必须同时切换到另外的授权域名和端口，不允许调换顺序、改变地址或附加证书。整个操作只有一份评审、一个操作号、一次配置交换。在线核验覆盖两个端口上的三个域名。新组合应命中目标，原组合应回到默认站点，仅改域名或仅改端口的两个组合应始终命中默认站点。HTTPS 仍核对对应的叶证书和响应正文。

官方桌面应用通过 `IExternalAppContext.NativeWebSites` 获取 `INativeWebSites`。观察中允许的 `previewName` 和 `previewPort` 分别开放域名和监听端口。站点投影必含 `certificate`，未授权时为 `null`。仅当 `previewCertificate` 允许且证书字段可直接编辑时，以 `kind=certificate`、该字段的 `fieldRef` 和另一项 `certificateSlot`（`primary` 或 `alternate`）提交。评审只显示 `Certificate` 的前后选择。文件路径、密钥和指纹不进入客户端协议。端口变更提交 kind 为 listenPort、目标监听的 fieldRef 和整数 port。只有策略中的另一个端口可通过评审，不能改变监听地址。桌面 1.2.3 确认前按顺序核对每项域名、监听或证书差异的字段、原值和目标值，端口差异必须保留完整监听地址。控制者通过 POST `/{id}/sites/preview` 评审，确认后以原意图、评审编号和唯一操作编号 POST `/{id}/sites`。提交需要实例范围内的 `NginxConfigurationWrite` 授权。以 GET `/operations/{operationId}` 回查。所有相对路径均基于 `/api/v1.0/webservers/native`。

Helper 在隔离环境运行 nginx -t，复核原始文件身份后原子交换。停服只确认磁盘，不自动启动。在线需核对所有授权端口均由同一主进程独占监听。重载前记录工作进程 PID 和启动时刻，重载后要求新旧工作进程集合不交叠。对每个授权端口分别探测三个 Host 的响应，探测前后工作进程集合须保持一致。域名或端口切换仅允许目标路由发生预期变化。证书切换只允许目标路由的叶证书指纹变化。回滚重载同样核对工作进程和原有路由。恢复目录为 `/var/lib/relaxkonos-nginx-recovery`，密钥与加密事务记录需一并保留。Helper 通过 `O_TMPFILE` 在同目录创建匿名文件，刷盘并复核目录身份后以 `linkat` 发布，随后同步目录，要求文件系统支持匿名临时文件并允许通过 `/proc/self/fd` 建立链接。无法确认发布时保留现场并核对原操作，不会用半份文件覆盖既有证据。若结果未知或要求恢复核对，先核对原编号、配置和实际服务，禁止用新编号重放。

未决操作保留原编号。相同身份和原请求重提时只能取得待核对状态或已有回执。使用已占用的编号更改请求会收到冲突。不同编号的新请求若在旧操作未决期间到达 Helper 并取得发布锁，会被明确拒绝，返回 409，保存独立的 conflict 回执。旧操作完成核对后，这个编号仍不能触发发布。若无法取得锁或读取台账，仍须核查原编号。

### 原生变更回执的阶段核对

[回执契约](../../Shared/RelaxKonOS.Protocol/WebServers/SiteChangeResult.cs)要求终态的 `stage` 与结果枚举名一致，包括大小写。例如在线成功为 `outcome=verified` 和 `stage=Verified`，切换、校验、重载和探测均须成功。停服成功不能声称重载或探测。判为 `restored` 必须有切换和原变更失败的证据。失败可以发生在切换后的校验、重载或探测，失败步骤以后的结果须为空。回退后对原配置的验证不会覆盖这些字段。

| 返回结果 | 允许的阶段及证据 |
| --- | --- |
| `inProgress` | 仅限执行中的阶段，只有此结果的 `refreshRequired` 为 false。准备和切换中无结果，已切换只确认切换，重载中还需确认校验，已重载还需确认重载。回退中的阶段须携带原变更失败的证据。 |
| `unconfirmed` | Core 上次记录到 `Switching`、`Reloading` 或 `RestoringService`，沿用该阶段已有证据。Helper 仅返回 `Unconfirmed` 时四项证据均为空。 |
| `recoveryRequired` | Core 上次记录到 `Switched`、`Reloaded`、`Restoring` 或 `RestoredDisk`，沿用该阶段已有证据。Helper 仅返回 `RecoveryRequired` 时四项证据均为空。 |

阶段未知、结果矛盾或后续证据越过失败步骤时，调用方拒绝这份回执，保留原操作号用于回查。控制权交接后，旧会话可按读权限查看同一工作区的原回执，尚未到期的评审仍须通过当前的写权限检查。

### 中断后的本机核对

原操作返回 `recoveryRequired` 时，先暂停其他配置维护。Linux 系统版管理员可在已安装的 privileged-helper 目录以 root 身份运行以下命令。先用第一行取得本机未决操作号，与客户端记录及现场配置核对。核对后将编号填入变量 `operation`。最后一行的末尾参数根据期望核对的现场选择 `candidate` 或 `original`，分别表示本次候选配置或发布前配置。

```sh
./RelaxKonOS.PrivilegedHelper --nginx-reconcile pending
read -r operation
./RelaxKonOS.PrivilegedHelper --nginx-reconcile "$operation" candidate
```

- 只接受固定的系统 Nginx 实例与当前未决编号。管理员命令和发布共用独占锁。Helper 不写回站点、不发起重载，也不启动停服实例。
- 交换完成后留存与请求绑定的加密文件身份记录。候选配置须有原子交换记录，回滚后须同时有候选与恢复记录。尚未交换时只能核实原配置，要求原修订、身份和路径证据全部匹配。仅复制相同字节或手工重建文件无法通过。若交换和留证之间中断且身份已改变，保留未决状态。
- 核对实例、策略和材料身份、文件权限与内容，检查没有排队的单元任务，在隔离环境运行 `nginx -t`。运行时还须通过套接字归属、工作进程稳定性及全部路由探测。前后复查不一致时保留现场。
- 成功返回 0，持久化原编号的回执，再解除阻塞。相同编号及方向重复核对只确认已有回执。查询未决编号时无未决返回 66，参数错误返回 64，非 root 返回 77，无法核实或记录时返回 78。未通过时保留密钥、事务目录与现场，禁止手工删除未决标记或用新编号重放。
- 客户端通过原编号查询。终态 `reconciledCandidate` 与 `reconciledOriginal` 表示核对时的配置。两者的 `switched` 与 `reloadConfirmed` 均为 null，`validationPassed` 和 `refreshRequired` 为 true，`probePassed` 在线为 true、停服为 null。桌面端核实候选后清空编辑值，原配置仍在时保留草稿，下一次发布须重新评审。

## P2-02b · 隔离站点评审与提交

以下完整编辑能力仅在隔离验收服务注册。生产环境仅开放上节列出的子集，参见 [P2-02](../platform/RelaxKonOS.StatelessApplications.Design.md)。

- 实例观察中的 ProcessState 仅描述进程证据。Running 需要唯一主进程代次，Stopped 需要服务管理器确认，Unknown 只读。运行中评审必须包含业务探测与重载，停止实例仅校验磁盘。进程存在不代表已加载当前修订。
- POST `/{id}/sites/directory-reference` 将服务器文件选择器选定的目录换为有效期十分钟的 RootRef。目录必须位于执行端已获发布许可的范围内，且调用方拥有文件读取、列举和写入授权。服务端按当前系统身份核验目录，不自动授予 ACL。切换实例或会话、替换目录、撤权或进程重启后需重新选择。评审不能晚于引用到期。
- POST `/{id}/sites/preview` 接收 SiteChangeIntent。目录和上游值不回显。调用方只提交当前作用域的引用，评审五分钟内有效。
- POST `/{id}/sites` 接收 ApplySiteChangeRequest，包含 OperationId、ReviewId 和原创建或更新意图。DELETE `/{id}/sites/{siteId}` 使用相同请求结构，强制删除意图和路径一致。提交要求会话写权限和当前实例 NginxConfigurationWrite 提升。缺少修订返回 428。切换前校验失败返回 422 和 ValidationFailed 回执，未修改磁盘配置，不触发权限重试。
- GET `/operations/{operationId}` 在主机、主体、工作区、应用和执行身份范围内查询 SiteChangeResult。重复提交已登记的进行中请求返回 202 和 Location，同号异内容返回 409。响应丢失后先查询，查无结果不能证明未执行。
- Switched、ValidationPassed、ReloadConfirmed、ProbePassed 记录候选配置的执行证据，空值表示没有确认。Restored 表示补偿完成，DiskVerified 表示停止实例仅通过磁盘验证。Unconfirmed 与 RecoveryRequired 均保留屏障，客户端按 Outcome 判断结果，不能只看 HTTP 状态码。

桌面视图通过 INativeWebSites 消费 WebServerSiteObservation。完整观察中的 preview 动作允许选择变更，直接写入仍受禁。单次可修改一个明确字段、提交一个静态站点模板或删除一个独立块。桌面能力代理使用服务器文件选择器，仅把短期引用传给编辑器。评审展示行号、脱敏差异、重载要求和截止时间，改动草稿后须再次评审。

提交时生成操作号。连接中断后只查该号，未确认时锁定编辑。当前窗口在同一授权上下文切换实例时保留各自待查操作号，关闭或撤销授权时清除。冲突后保留文本草稿并取消目标选择。提交后的重新观察失败时旧列表显示原观察时间，禁用编辑。生产支持上节限定的域名和端口操作。目录选择、跨窗口恢复和其他原生写入尚未接入生产。

## P2-02a · 首站引导核验

Linux 系统包的现有首站引导流程新增只读检查。读取 /etc/nginx/nginx.conf 可达配置，要求完整图、唯一 HTTP 目标通配入口、零站点及零命中。无法核实的链接、权限或缺失依赖会阻止引导。首次写入前以及暂存后重新核验修订，原有锚点、服务、端口、特权校验和重载回执检查仍然生效。移除临时站点时复核唯一可达站点、操作内容与回执。发布执行器收到不可用的站点列表时停止。站点列表与发布绑定尚未切换到原生接口。

## P2-02a · MR-05 系统集成清理边界

平台卸载必须显式选择 nginx 才会进入此检查。只清空平台数据不会选择 Nginx，缺少组件选择的维护命令在初始化前退出。

RelaxKonOS 组件批量清理中的 Linux 系统集成检查不再调用 Nginx 发现、业务站点删除、锚点移动或重载。仅核对 /etc/nginx/conf.d 下已知的集成入口、暂存文件、回滚文件与 relaxkonos.d。发现遗留对象、目录为链接或无法完成检查时，返回 webserver.configuration_changed 并保留现场。旧 sites.json、文件注释和当前观察列表均不提供删除权。清理收据应保留阻断结果，等待独立维护计划核实归属。个人模式及具备独立受管安装标记的卸载分支未修改。未在现用主机执行卸载。

网站发布在确认上游运行时，复核部署目录中的目标仍允许发布，并使用包含归属结论的容器状态。普通应用必须匹配已绑定的完整容器 ID、名称、应用与修订标签。同名替代容器即使运行且保留原标签也无法通过。见[归属和中断验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#deployment-1062)。

> MB-05A（2026-11-04）：网站发布协调器已用异步准入和真实 resident 工作租约保护 queued 到实际业务/终态持久化收尾；注册先于执行，Stop 关闭准入并等待实际 Task，超时不提前释放。未知终态写入失败隔离当前代并阻止新副作用。启动仍按原规则把未完成发布标为 interrupted，不重放证书或站点写入。Core `IWebServerManager`、Nginx 共享操作账本与已发布站点继续独立存续；本项不表示 Core Nginx 执行器已可休眠，也不证明真实 Nginx/证书故障或生产内存收益。整体状态由[模块边界设计](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)拥有。

> 2026-11-02：Nginx 的组件中心元数据已迁入[本地 manifest](../platform/RelaxKonOS.ComponentCatalog.Design.md)，Linux APT 与 Windows 归档通过既有领域路径处理。官方页版本发现/有限模板选择及通用冻结计划/执行经 provider 派发，仓库、制品、冻结期望、所有权与 Helper 校验保持权威；目录不是新的可信来源，也不代表新增实机生命周期验收。

2026-10-30（MR-05）：Ubuntu 26.04 x64 经组件冻结计划与生产安装台账安装 `1.28.3-2ubuntu1.12` 成功，受管提交操作 ID、原回执、`nginx -t` 与默认站点 HTTP 200 验证通过。Helper APT 解算明确要求 SHA-256，修复默认 MD5 URI 计划被拒绝的问题，未降低验证要求；修复已部署到本次测试宿主。此证据仅为首次安装，不覆盖跨版本更新、卸载或补偿，详见[实机记录](RelaxKonOS.Tailscale.Design.md)。

> **模块归属（2026-10-28）**：`/api/v1.0/webservers/*`、`/api/v1.0/website-publications/*`、站点发布事务与其后台协调器归官方模块 `relaxkonos.webserver`，默认启用，并硬依赖 `relaxkonos.certificates`。**Nginx 的读状态与 conf.d 集成实现留在 Core**（`IWebServerManager`/`NginxWebServerManager`），因为应用部署的站点发布、组件中心的 Nginx 组件状态与安装域都直接使用它；禁用本模块只是不再提供 Web Server Manager 界面与站点发布事务，不会停止或修改现有 Nginx 及其站点配置。详见[模块设计实施记录](../architecture/RelaxKonOS.ModulesAndExtensions.Design.md#certificate-与-webserver-模块2026-10-28)。

> 当前逐组件实施状态与 Nginx 平台边界见[组件中心实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)；下文历史切片的验收范围保持原记录。

站点配置和 WebRoot 候选文件使用不匹配 `*.conf` 的临时名称。替换前检查现有配置，替换后测试候选配置，成功才允许重载。Windows 文件名保留 `.conf.stage` 以触发 Helper 内容检查，Linux 使用 `.stage`。

停用检查使用主机密钥只读打开 `data/website-publications.json`。模块未注册时也要检查，未决发布和无法读取的账本都阻止停用。检查不改写发布状态，诊断保留操作 ID 和阶段，省略域名。可用 `GET /api/v1.0/server/modules` 查看 `orphanedWork` 与 `requiredBy`。协调器恢复时保留原操作 ID 和中断阶段，尚未确认的站点变更仍需核验。见[网站发布账本](RelaxKonOS.ApplicationDeployment.Design.md#网站发布账本)。

> 2026-10-27 当前 Windows 日常安装入口：组件中心从 nginx.org 下载页提供多版本选择，默认稳定分支；支持服务器下载、本机下载后上传、本机文件、服务器文件及官方下载链接。已有文件不要求建立签名目录或先联网重下归档；Helper 仍限制归档路径/大小并执行原生版本与配置检查。安装后版本由实际 `nginx -v` 报告，不依赖是否存在固定归档计划回执。旧的单一默认归档仍是原受保护固定归档路径的配置，不再限制日常版本选择。此次未新增覆盖已有 Nginx 的升级事务，真实服务安装/切换尚未验收，见[当前进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。

> 状态：**Nginx Provider V3 已实现**。除发现、配置测试、集成、受管安装和生命周期管理外，一个 RelaxKonOS 站点现在可同时服务静态目录、SPA 回退和多个路径前缀的反向代理；创建、修改、删除都会先执行 `nginx -t`，再重载或回滚。站点可绑定证书管理器中已有的证书；私钥仍只保留在服务器本地。证书的签发与自动续期后触发重载仍可在后续阶段进一步自动化。

## 1. 设计背景

RelaxKonOS 是一个仅管理当前主机的服务器管理程序，后端采用 .NET 10，支持 Windows 和 Linux。

在证书管理器设计中，已经确定以下原则：

- 证书签发与证书部署分离。
- RelaxKonOS 自身作为 ACME Client。
- Nginx / IIS / Apache 只作为证书部署和 HTTP-01 暴露路径的可选集成对象。
- 不要求 RelaxKonOS 自己长期占用 TCP 80。
- 不应把 Nginx 作为 RelaxKonOS 的强依赖。

因此，Web Server 管理模块应设计为一个通用的 Web Server 抽象层，其中 Nginx 只是第一个完整实现的 Provider。

---

## 2. 核心设计目标

### 2.1 不强依赖 Nginx

RelaxKonOS 的核心功能必须可以在以下场景正常工作：

- 没有安装 Nginx。
- 只有 IIS。
- 只有 Apache。
- 用户自行维护现有 Nginx。
- RelaxKonOS 仅使用 Kestrel 提供 HTTPS。
- 后续接入 Caddy、OpenResty 等其他 Web Server。

因此，不建议把核心架构命名或设计为：

```text
RelaxKonOS
   ↓
NginxManager
   ↓
所有 Web 功能
```

推荐：

```text
RelaxKonOS
   ↓
WebServerManager
   ↓
IWebServerProvider
   ├── Nginx
   ├── IIS
   ├── Apache
   └── ...
```

当前实现对应关系：

```text
HTTP endpoints / Certificate modules
              ↓
IWebServerManager
              ↓
WebServerManager                 ← 产品无关的发现聚合与实例路由
              ↓
IWebServerProvider
              └── NginxWebServerManager  ← Nginx 的探测、配置测试、集成和重载
```

因此，**Web Server 管理器是入口和调度层，Nginx 管理器是其中一个 Provider**。其他模块只依赖前者；新增 IIS、Apache 或 Caddy 时，注册新的 Provider 即可，不需要改变 API 调用方。

---

## 3. 总体模块结构

推荐结构：

```text
RelaxKonOS.Server
│
├── WebServer
│   │
│   ├── IWebServerManager.cs
│   ├── WebServerManager.cs
│   │
│   ├── Models
│   │   ├── WebServerInstance.cs
│   │   ├── WebServerCandidate.cs
│   │   ├── WebServerCapabilities.cs
│   │   └── WebServerManagementMode.cs
│   │
│   ├── Providers
│   │   ├── Nginx
│   │   │   ├── NginxWebServerProvider.cs
│   │   │   ├── NginxDetector.cs
│   │   │   ├── NginxRuntime.cs
│   │   │   ├── NginxConfigurationManager.cs
│   │   │   ├── NginxInstaller.cs
│   │   │   ├── NginxSiteProvider.cs
│   │   │   ├── NginxConfigRenderer.cs
│   │   │   └── NginxCertificateDeployer.cs
│   │   │
│   │   ├── IIS
│   │   └── Apache
│   │
│   └── Deployment
│       └── CertificateDeploymentCoordinator.cs
│
├── Certificate
│   ├── CertificateManager.cs
│   ├── Acme
│   ├── Challenges
│   ├── Storage
│   └── Renewal
│
└── Platform
    ├── Windows
    └── Linux
```

---

## 4. Web Server 的两种管理模式

未受管 Nginx 只作为一次性发现候选项，用于让管理员决定是否创建集成；它不是管理模式、不会作为 Web Server 实例持久化，也不会出现在实例或站点管理中。管理员确认集成后，实例直接进入 `Integrated`。

管理模式只有：

```csharp
public enum WebServerManagementMode
{
    Integrated,
    Managed
}
```

### 4.1 Integrated

RelaxKonOS 与现有 Web Server 集成，但不拥有它。

典型原则：

- 不负责安装。
- 不负责升级。
- 不负责卸载。
- 不全面接管主配置。
- 只管理 RelaxKonOS 自己创建的配置片段。

例如：

```text
/etc/nginx/
├── nginx.conf
├── conf.d/
│
└── relaxkonos.d/
    ├── relaxkonos.conf
    ├── acme.conf
    └── sites/
```

RelaxKonOS 只拥有：

```text
/etc/nginx/relaxkonos.d/*
```

这是推荐的默认集成模式。

---

### 4.2 Managed

Nginx 由 RelaxKonOS 安装并完整管理。

支持：

- Install
- Upgrade
- Start
- Stop
- Restart
- Reload
- Config
- Site
- HTTPS
- Uninstall

Windows 示例：

```text
C:\ProgramData\RelaxKonOS\
└── webserver\
    └── nginx\
        ├── nginx.exe
        ├── conf\
        ├── logs\
        └── ...
```

---

## 5. Provider 架构

不建议让其他模块直接依赖 `INginxManager`。

推荐通用 Provider：

```csharp
public interface IWebServerProvider
{
    string ProviderId { get; }

    WebServerType Type { get; }

    Task<WebServerDetectionResult> DetectAsync(
        CancellationToken cancellationToken);

    Task<WebServerRuntimeStatus> GetStatusAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task<TestConfigurationResult> TestConfigurationAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task ReloadAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);
}
```

Nginx：

```csharp
public sealed class NginxWebServerProvider
    : IWebServerProvider
{
}
```

未来：

```text
IISWebServerProvider
ApacheWebServerProvider
CaddyWebServerProvider
```

---

## 6. 能力接口拆分

不要把所有能力都塞到 `IWebServerProvider`。

建议按能力拆分。

### 6.1 生命周期

```csharp
public interface IWebServerLifecycle
{
    Task StartAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task StopAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task RestartAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task ReloadAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);
}
```

### 6.2 安装

```csharp
public interface IWebServerInstaller
{
    Task<WebServerInstallResult> InstallAsync(
        WebServerInstallOptions options,
        CancellationToken cancellationToken);

    Task UpgradeAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task UninstallAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);
}
```

### 6.3 配置

```csharp
public interface IWebServerConfiguration
{
    Task<TestConfigurationResult> TestAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task<WebServerConfigSnapshot> BackupAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task RestoreAsync(
        WebServerInstance instance,
        WebServerConfigSnapshot snapshot,
        CancellationToken cancellationToken);
}
```

### 6.4 站点

```csharp
public interface IWebSiteProvider
{
    Task<IReadOnlyList<WebSiteInfo>> ListAsync(
        WebServerInstance instance,
        CancellationToken cancellationToken);

    Task<WebSiteInfo> CreateAsync(
        WebServerInstance instance,
        WebSiteDefinition site,
        CancellationToken cancellationToken);

    Task UpdateAsync(
        WebServerInstance instance,
        WebSiteDefinition site,
        CancellationToken cancellationToken);

    Task DeleteAsync(
        WebServerInstance instance,
        Guid siteId,
        CancellationToken cancellationToken);
}
```

---

## 7. WebServerInstance 与 Provider 分离

Provider 表示一种实现能力。

Instance 表示当前机器上实际存在的 Web Server 实例。

```csharp
public enum WebServerType
{
    Nginx,
    OpenResty,
    IIS,
    Apache,
    Caddy,
    Unknown
}
```

```csharp
public sealed record WebServerInstance
{
    public required Guid Id { get; init; }

    public required WebServerType Type { get; init; }

    public required string ProviderId { get; init; }

    public required WebServerManagementMode ManagementMode { get; init; }

    public required string ExecutablePath { get; init; }

    public string? MainConfigPath { get; init; }

    public string? ConfigDirectory { get; init; }

    public string? Version { get; init; }

    public bool IsRelaxKonOSManaged { get; init; }
}
```

不要把系统限制为单个 Nginx。

同一主机理论上可能同时存在：

```text
/usr/sbin/nginx
/usr/local/openresty/nginx/sbin/nginx
C:\ProgramData\RelaxKonOS\webserver\nginx\nginx.exe
```

内部推荐统一使用：

```csharp
IReadOnlyList<WebServerInstance>
```

即使 V1 UI 只选择一个活动实例。

---

## 8. NginxDetector

建议定义：

```csharp
public interface IWebServerDetector
{
    Task<IReadOnlyList<WebServerCandidate>> DetectAsync(
        CancellationToken cancellationToken);
}
```

Nginx 检测来源：

1. PATH 中的 nginx。
2. 常见 Linux 安装路径。
3. systemd nginx.service。
4. systemd openresty.service。
5. Windows PATH。
6. RelaxKonOS Managed Nginx。
7. 已运行的 nginx 进程。

Linux 常见路径：

```text
/usr/sbin/nginx
/usr/local/nginx/sbin/nginx
/usr/local/openresty/nginx/sbin/nginx
```

Windows 可检测：

```text
C:\nginx\nginx.exe
C:\Program Files\nginx\nginx.exe
C:\ProgramData\RelaxKonOS\webserver\nginx\nginx.exe
```

最终应执行类似：

```text
nginx -V
```

以确认：

- 是否为 nginx。
- 版本。
- prefix。
- conf-path。
- modules-path。
- 编译参数。

---

## 9. 不自动接管已有 Nginx

RelaxKonOS 首次发现已有 nginx 时，不应该自动修改配置。

推荐流程：

```text
发现到未受管 Nginx
   ↓
用户明确确认集成
```

只有用户明确同意，才进入：

```text
Integrated
```

只有用户明确选择安装 RelaxKonOS 管理版本，才进入：

```text
Managed
```

---

## 10. 配置 Ownership

建议给配置引入 Ownership：

```csharp
public enum ConfigOwnership
{
    UserOwned,
    Shared,
    RelaxKonOS
}
```

规则：

### UserOwned

```text
只读
```

例如：

```text
/etc/nginx/nginx.conf
/etc/nginx/conf.d/foo.conf
```

### Shared

```text
可以修改，但必须备份并验证
```

### RelaxKonOS

```text
RelaxKonOS 可以完全管理
```

例如：

```text
/etc/nginx/relaxkonos.d/*
```

这样可以避免删除站点、卸载 RelaxKonOS、配置恢复时误伤用户配置。

---

## 11. 配置目录策略

对于现有 Nginx，建议只做一次最小侵入式修改：

```nginx
include /etc/nginx/relaxkonos.d/*.conf;
include /etc/nginx/relaxkonos.d/sites/*.conf;
```

之后所有 RelaxKonOS 配置都进入：

```text
/etc/nginx/relaxkonos.d/
```

不要持续修改：

```text
/etc/nginx/nginx.conf
```

对于 RelaxKonOS Managed Nginx，则可以完全拥有配置结构。

---

## 12. 配置修改必须事务化

不要采用：

```text
写配置
↓
reload
```

推荐：

```text
生成配置
    ↓
Backup
    ↓
写临时文件
    ↓
nginx -t
    ↓
成功？
 ┌──┴───┐
Yes     No
 │       │
Commit  Rollback
 │
reload
 │
成功？
 ┌──┴───┐
Yes     No
 │       │
Finish  Rollback
```

推荐抽象：

```csharp
public interface IConfigTransaction
{
    Task<ConfigTransactionResult> ExecuteAsync(
        Func<CancellationToken, Task> mutation,
        CancellationToken cancellationToken);
}
```

Nginx 典型过程：

1. Snapshot
2. Mutate
3. `nginx -t`
4. Commit
5. Reload
6. 失败时回滚

---

## 13. Nginx 内部拆分

推荐：

```text
Nginx/
│
├── NginxWebServerProvider.cs
│
├── Detection/
│   └── NginxDetector.cs
│
├── Runtime/
│   ├── INginxRuntime.cs
│   ├── LinuxNginxRuntime.cs
│   └── WindowsNginxRuntime.cs
│
├── Installation/
│   ├── NginxInstaller.cs
│   ├── LinuxNginxInstaller.cs
│   └── WindowsNginxInstaller.cs
│
├── Configuration/
│   ├── NginxConfigurationManager.cs
│   ├── NginxConfigValidator.cs
│   ├── NginxConfigTransaction.cs
│   └── NginxConfigRenderer.cs
│
├── Sites/
│   └── NginxSiteProvider.cs
│
└── Certificates/
    └── NginxCertificateDeployer.cs
```

`NginxWebServerProvider` 作为 facade，不承载全部细节。

---

## 14. Windows / Linux 差异

核心逻辑不要到处写：

```csharp
if (OperatingSystem.IsWindows())
{
    ...
}
else
{
    ...
}
```

建议通过平台实现隔离差异。

### Linux

可能使用：

```text
systemctl start nginx
systemctl stop nginx
systemctl reload nginx
```

或者原生命令：

```text
nginx
nginx -s quit
nginx -s reload
```

### Windows

对于 RelaxKonOS Managed Nginx，可以由 RelaxKonOS Service 负责 nginx 进程生命周期。

```text
RelaxKonOS Service
    ↓
nginx.exe
```

Windows 官方 nginx 本身不需要成为 RelaxKonOS 的核心系统服务依赖。

---

## 15. 与 CertificateManager 的关系

不要设计：

```text
CertificateManager
    ↓
NginxManager
```

推荐：

```text
CertificateManager
       │
       │ CertificateIssuedEvent
       ▼
CertificateDeploymentCoordinator
       │
       ├── KestrelCertificateDeployer
       ├── NginxCertificateDeployer
       ├── IISCertificateDeployer
       └── ApacheCertificateDeployer
```

定义：

```csharp
public interface ICertificateDeployer
{
    string TargetType { get; }

    Task<CertificateDeploymentResult> DeployAsync(
        ManagedCertificate certificate,
        CertificateDeploymentTarget target,
        CancellationToken cancellationToken);
}
```

这样 CertificateManager 不知道 Nginx 的存在。

---

## 16. Certificate 与 Deployment 分离

不要在 CertificateRecord 中加入：

```text
NginxSiteId
NginxConfigPath
```

推荐单独建立：

```text
CertificateDeploymentRecord
```

例如：

```text
Id
CertificateId

TargetType
TargetInstanceId
TargetResourceId

Status
LastDeployedAt
LastError
```

这样一张证书可以同时部署到：

```text
Certificate
   ├── RelaxKonOS Kestrel
   └── Nginx
```

---

## 17. HTTP-01 与 Nginx 的关联

证书管理器继续保持：

```text
IHttp01ChallengeProvider
├── DirectHttp01ChallengeProvider
└── WebRootHttp01ChallengeProvider
```

WebRoot 只负责写 challenge 文件。

例如：

```text
Linux:
  /var/lib/relaxkonos/acme-challenge/

Windows:
  C:\ProgramData\RelaxKonOS\acme-challenge\
```

然后额外增加：

```csharp
public interface IHttp01WebServerIntegrator
{
    Task<Http01IntegrationResult> EnsureConfiguredAsync(
        WebServerInstance instance,
        string domain,
        string webRootPath,
        CancellationToken cancellationToken);

    Task RemoveAsync(
        WebServerInstance instance,
        string domain,
        CancellationToken cancellationToken);
}
```

Nginx 实现仅负责暴露：

```nginx
location /.well-known/acme-challenge/ {
    root /var/lib/relaxkonos;
}
```

核心关系：

```text
Certificate
     │
     ▼
IHttp01ChallengeProvider
     │
     ▼
challenge file
```

以及：

```text
WebServer
     │
     ▼
IHttp01WebServerIntegrator
     │
     ▼
Nginx / IIS / Apache
```

两者由 Coordinator 协调，不直接相互依赖。

---

## 18. 站点模型

不要使用：

```text
NginxSite
```

推荐统一：

```csharp
public sealed record WebSiteDefinition
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required IReadOnlyList<string> Domains { get; init; }

    public required IReadOnlyList<WebSiteBinding> Bindings { get; init; }

    public string? StaticRootPath { get; init; }

    public bool SpaFallback { get; init; }

    public required IReadOnlyList<WebSiteProxyRoute> Routes { get; init; }

    public Guid? CertificateId { get; init; }
}
```

每个代理路由：

```csharp
public sealed record WebSiteProxyRoute
{
    public required string PathPrefix { get; init; }

    public required Uri Upstream { get; init; }

    public bool DisableBuffering { get; init; }
}
```

静态根目录与路由不再是互斥的“站点类型”。静态站点只填写 `StaticRootPath`，纯代理站点只填写 `Routes`（用 `/` 覆盖整个站点），整合站点可以同时填写两者。NginxProvider 负责把通用模型 Render 为 nginx 配置。

站点还可选择为每个监听端口写入 IPv6 listener；启用 HTTPS 后可将 HTTP 请求重定向到 TLS listener。这样同一张 SAN 或通配符证书会绑定到该站点的所有域名。

选择静态目录后可显式授予 Nginx worker 读取权限。保存时先校验路径格式与站点定义，再由权限助手校验目录并授权，最后由 Server 复查目录存在性与符号链接；避免私有父目录使 Server 在授权前误判目录不存在。

Linux 使用 POSIX ACL，给 worker 读取内容、穿越父目录的权限，并给实际 Server 服务账户父目录穿行权限；不修改所有者，也不授予写入权限。`/etc`、`/proc`、`/sys`、`/dev`、`/run` 与 `/root` 不可作为目标。

Windows 使用 NTFS ACL，给启动托管 Nginx 的 Helper 身份读取和执行权限，给机器配置中的 Server/开发客户端 SID 目录属性读取与穿行权限。内容目录的继承规则覆盖后续文件，并显式处理已有受保护子目录与文件；保留原有所有者、继承保护和拒绝规则，不新增写入权限。仅支持已存在的本地目录，不允许卷根、UNC、Windows 系统目录、Helper 私有运行时以及 Nginx 程序/配置目录（允许 `sites` 子目录），拒绝目标、父路径或内容树中的重解析点。内容树最多包含 100,000 个目录和文件。

未来 IISProvider 可以将同一模型转换为 IIS Binding / Rewrite 配置。

---

## 19. WebServerCapabilities

为了避免前端判断：

```csharp
if (server.Type == WebServerType.Nginx)
{
    ...
}
```

推荐：

```csharp
[Flags]
public enum WebServerCapabilities
{
    None                = 0,

    Lifecycle           = 1 << 0,
    Reload              = 1 << 1,
    Configuration       = 1 << 2,
    Sites               = 1 << 3,
    ReverseProxy        = 1 << 4,
    Https               = 1 << 5,
    Http01Integration   = 1 << 6,
    Logs                = 1 << 7,
    Install             = 1 << 8,
    Upgrade             = 1 << 9,
    Metrics             = 1 << 10
}
```

例如：

```text
Integrated Nginx
──────────────
Configuration      ✓
Reload             ✓
Sites              ✓
Install            ✗
Upgrade            ✗
Uninstall          ✗

Managed Nginx
──────────────
Configuration      ✓
Reload             ✓
Sites              ✓
Install            ✓
Upgrade            ✓
Uninstall          ✓
```

---

## 20. 建议的数据模型

### 20.1 WebServerInstanceRecord

```text
Id
ProviderId
Type
DisplayName

ExecutablePath
MainConfigPath
ConfigDirectory

Version

ManagementMode
Status

CreatedAt
UpdatedAt
```

### 20.2 WebSiteRecord

```text
Id
Name

WebServerInstanceId

Type
Domains
Enabled

ManagedByRelaxKonOS

CreatedAt
UpdatedAt
```

### 20.3 CertificateDeploymentRecord

```text
Id
CertificateId

TargetType
TargetInstanceId
TargetResourceId

Status
LastDeployedAt
LastError
```

### 20.4 WebServerConfigSnapshot

```text
Id
WebServerInstanceId

Reason
Path
Hash

CreatedAt
```

---

## 21. Source of Truth 原则

RelaxKonOS 自己创建的站点：

```text
SQLite / Domain Model
        ↓
WebSiteDefinition
        ↓
NginxConfigRenderer
        ↓
*.conf
```

即：

```text
Database = Source of Truth
Nginx Config = Generated Artifact
```

对于用户原有 Nginx 配置：

```text
用户自有 Nginx 配置 = Source of Truth
```

RelaxKonOS 只在显式集成后管理自己的配置片段。

不要把所有 nginx.conf 解析后强行当作 RelaxKonOS 数据库。

---

## 22. 状态模型

Runtime 状态：

```csharp
public enum WebServerState
{
    Unknown,

    NotInstalled,
    Installed,

    Starting,
    Running,

    Reloading,
    Stopping,
    Stopped,

    InvalidConfiguration,

    Failed
}
```

集成状态：

```csharp
public enum IntegrationState
{
    None,

    Candidate,

    Integrated,

    Managed,

    Broken
}
```

示例：

```text
RuntimeState = Running
IntegrationState = Candidate
```

表示发现到未受管 Nginx；它只可用于发起显式集成，尚未进入产品管理范围。

```text
RuntimeState = Running
IntegrationState = Integrated
```

表示用户已有 Nginx，RelaxKonOS 只管理自己的配置片段。

---

## 23. API 建议

读取实例列表时，Server 逐个调用提供程序枚举当前实例。组件中心手动刷新和自动刷新使用同一个 GET。配置测试、取消和保留目录授权需要控制权。桌面端对未带幂等键的管理请求只发送一次，缺失实例列表时报告读取失败。见[原生资源验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#native-collection-1131)。

```text
GET /api/v1.0/webservers
```

状态：

```text
GET /api/v1.0/webservers/{id}/status
```

列出可集成候选项：

```text
GET /api/v1.0/webservers/integration-candidates
```

启用集成：

```text
POST /api/v1.0/webservers/integration-candidates/{candidateId}/integrate
```

测试配置：

```text
POST /api/v1.0/webservers/{id}/config/test
```

Reload：

```text
POST /api/v1.0/webservers/{id}/reload
```

站点：

```text
GET    /api/v1.0/webservers/{id}/publication-records
POST   /api/v1.0/webservers/{id}/publication-records/preview
POST   /api/v1.0/webservers/{id}/publication-records/commit
GET    /api/v1.0/webservers/{id}/publication-records/operations/{operationId}
POST   /api/v1.0/webservers/{id}/publication-records/operations/{operationId}/acknowledge
```

### 受管发布记录

受管发布描述平台生成的配置及其版本。原生站点清单独立读取。桌面 SDK 使用 `ListPublicationsAsync`、`PreviewPublicationAsync`、`CommitPublicationAsync`、`GetPublicationReceiptAsync` 和 `AcknowledgePublicationAsync`。

1. 读取 `records` 与联合修订 `revision`。服务核对可执行文件身份、配置图、锚点、发布目录包含的文件集合、逐字渲染结果、挑战配置和记录版本。原生文件不符或无法核实时，仍可查看可读取的发布记录，修订为空。缺少发布记录不能接管已有文件。
2. 评审提交 `expectedRevision`。创建或更新附 `definition`。创建时 `expectedUpdatedAt` 留空，更新需传原始站点 ID 与完整更新时间。撤回只附 `withdrawId` 和 `withdrawUpdatedAt`。评审结果绑定服务端随机生成的 `operationId`、登录作用域、实例、完整意图、站点 ID、名称、目录授权影响及五分钟截止时间。
3. 提交 `intent`、`review` 与 `confirmed: true`。在实例变更锁内重新核对当前身份、提权、原生图与记录。缺少修订返回 428，旧修订、评审不匹配或版本冲突返回 409。成功返回 `operationId`、`siteId`、`record` 和 `withdrawn`。撤回仅移除生成配置及记录，保留内容目录和证书。
4. 第一次可能修改锚点、目录权限或文件前，服务端在 Web Server 操作台账写入 `inProgress`。回执仅含操作号、结果、撤回标记与保存时间，不保存签发的命令、证书或配置正文。进入台账前拒绝的请求没有回执。提交失联时查同一实例和原编号，禁止重发。仅当 `committed` 与当前可核实的记录时间一致，或已提交撤回且当前记录不存在，客户端才恢复成功。回执不证明当前流量或目录权限。
5. 对经评审的站点创建、更新或撤回，Core 在同目录写入本次操作专用的 `sites.<操作号>.stage`。核对候选字节和完整配置图后，先在操作台账持久化由宿主数据保护密钥保护的恢复凭据，再提交 `sites.json`。凭据绑定实例、原操作者、操作号和方向，包含原文件及候选文件的身份、安全属性和内容摘要、站点 ID、证书绑定处理标记和提交后的联合修订。不得把新创建的同内容文件当作原件。
   - Linux 发行版 Nginx 在切换站点配置前，先把候选配置写入不匹配 `*.conf` 的同目录暂存文件，并封存[重载前的回退凭据](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.PublicationUndo.cs)。撤回没有候选配置。凭据绑定原联合修订、原配置、候选配置、原元数据和候选元数据。此时中断，启动时先在内存中按原文件身份重建配置图，核对完整修订与服务空闲状态。确认一致才移动文件，移动时不覆盖目标。再次核实恢复后的文件、原图和记录后，清除本次暂存文件。回退不派发重载，因锚点和读权限等步骤可能已执行，仍保留 `unconfirmed`，须按第 7 步确认。
   - Linux 系统包完成文件切换和配置检查后，以一次台账写入替换回退凭据。只允许保留相同文件身份和发布范围的单向转换，转换后不再根据旧配置自动回退。仅在服务已确认停止时直接进入元数据提交。Helper 在检查前后确认无待处理服务作业，并两次读取 systemd 的服务状态和默认 PID 文件。系统服务运行时主进程号必须吻合，非空 PID 必须对应发行版程序和相同的进程启动时刻。遇到未决的服务状态、PID 异常或 Helper 失败，Core 返回运行状态未知，不按停服处理，也不跳过重载确认来提交元数据。运行中则在发出重载前记录须核实的原生结果。[重载流程](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.PublicationReload.cs)核对更新或撤回前的配置文件身份，凭据绑定须核实的重载及回退文件。Helper 使用同一操作号记录 systemd 作业，只有本次成功回执才能完成提交。失联后保留候选内容和回退文件，启动恢复只读原回执并检查服务无待处理作业，禁止再发重载。缺失、错号、失败或仍在处理的回执不触发自动提交。
   - [Windows Helper](../../RelaxKonOS.PrivilegedHelper/WindowsManagedRuntimeHost.cs)仅在全新解包暂存树中为官方样例的唯一 `http` 和 `mime.types` 入口追加 `include conf.d/*.conf;`，预建两层目录，保持原有访问控制和安装检查。拒绝已有同名目录、重复入口及不识别的布局。已有安装须由管理员复核配置，发布接口不会擅自改写主配置。
   - Windows 受管实例切换前也封存回退凭据，并记录原文件在 Windows 通配符展开中的位置。只有 Helper 确认已停止，且旧图和文件身份均通过检查，才可恢复未发送的变更。配置检查通过且停服时可直接提交元数据。运行时在发送重载前持久化待核实状态，收到同号成功回执后才能封存相同配置图。回复丢失时只用原操作号查询。站点发布在 Core 启动时复核，显式重载在待恢复期间每五秒复查。恢复待核实发布时，Core 在处理候选配置图和元数据之前、处理成功后各按原操作号查询一次 Helper。两次都必须确认原主进程、工作进程代次和配置输入仍与成功回执一致，才可补交。复查期间进程换代或单次依赖查询超时，仍保留该操作的待核实状态，不重新派发重载。若元数据已经转正，下一次恢复会按原检查点核对正式文件。[Windows 进程测试和回执复查](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#nginx-recheck-1014)。无确证时不回退、不补交、不重发。人工确认未决站点发布须在主机停服并核对磁盘，原主体明确确认时还要复核 Helper 停服状态、配置图和授权。Helper 只在服务运行且服务登记、子进程启动时间、程序路径和 PID 文件一致时允许重载。重载期间保持程序、主配置和主进程句柄，按受管程序路径和父进程核对工作进程。主配置须明确给出 1 至 30 的无引号十进制 `worker_processes`，无顶层 include 且省略该项时按默认值 1 检查。数量不符、无法确定数量或超出双代容量时不发送信号。信号命令成功后，等待最多 12 秒核对全部旧进程正常退出、新一代数量一致且均在派发至旧代退出期间启动，复查同一服务和主进程。[第 677 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#managed-nginx-drain-677)已实测系统版生命周期接口在限速下载期间等待旧进程退出及新路由生效。换代证据只证明本次进程交接，不证明每个域名的响应或证书正确。服务过渡、运行时证明缺失或停服后同路径程序仍存在时，不能推断已经停服。其他实例仍在配置检查和必要的重载成功后暂存元数据。
   - Windows 受管实例的生命周期重载和站点发布在 `ManagedRuntimeRequest` 中使用非空 `nginxReloadId`。该字段仅适用于 Nginx 的 `Reload` 和只读 `Status`。Helper 在实例根的受保护文件 `.helper-last-reload.json` 保留最近一次跟踪操作。派发前原子写入操作号、主进程身份和配置图及 TLS 文件的联合摘要，通过交接检查后才写入全体工作进程的 PID 和启动时间。查询和派发在首次打开前检查程序、主配置及目录的访问控制和重解析点，查询复核当前程序、配置图、服务、主进程及整代工作进程。进程已更换、图有变化、只写入待核实记录或回执丢失均不能据此确认。下次跟踪派发会替换此文件，历史操作结果由 Core 台账提供。[系统版重载中断实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#managed-nginx-proof-678)已核对新 Core 返回原结果，未再次换代。[运行中撤回测试](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#managed-nginx-withdraw-679)核对了原配置回退文件、暂存元数据摘要和重启后的原操作号。撤回对象是停服时生成的记录，监听流量来自独立回环站点。该文件不承担历史重放防护，不能替代 Core 的排他、幂等和授权检查。
   - [Windows 系统版站点换证中断验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#managed-cert-publication-707)通过站点 API 创建、更新和撤回，复核重启后的证书 ID、首个接替进程、实际 SNI 握手指纹与撤回后的证书释放。个人版完整 Core 仍待验。
   - 跟踪重载遍历展开后的 `ssl_certificate` 与 `ssl_certificate_key`，相对路径均从主配置的 `conf` 目录解析。派发到确认期间固定路径、文件身份和只读句柄，复核完整内容。回执仅持久化联合摘要。同路径换证或同内容换文件后，旧回执不能确认当前交接。查询因占用失败时可在释放后按原号重查。证书有效期、域名和密钥配对继续由证书库和 Nginx 检查，重载回执本身不证明外部 HTTPS 流量。
   - Helper 只核对实例 `conf` 及管理员在本机配置的 `nginxTlsRoots`。两种 Windows 安装模式均显式登记本安装的 `server\managed-certificates`。其他本地证书目录需由管理员提前加入并重启 Helper。额外目录最多 16 个，使用本机盘符绝对路径，禁止卷根。配置中的路径大小写应与授权一致。变量、越界、链接、共享写入或读取失败时不签发成功证明。每次最多 256 个不同文件，证书链上限 1 MiB，私钥上限 16 KiB。
   - 已确认的发布先写入业务结果和待清理标记，再清理 Helper 的终态详情。Helper 保留原编号占位以阻止重放。清理中断后只重试回执清理，完成前阻止平台清空。
6. [启动恢复](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.PublicationRecovery.cs)在操作台账加载后运行。若台账不可用，不再申请恢复任务。恢复结果持久化失败时，Web Server 停止接受操作并保留恢复责任，Core 的其他服务可以继续启动。台账加载或启动恢复持久化失败时，显式隔离原租约并记录错误，停机不再重复抛出该启动异常。未能隔离和后台任务执行失败仍按失败处理。仅在凭据、文件及配置图核对一致时，补交暂存记录或核实已提交记录。若旧文件尚在，先移入同编号的 `.rollback` 文件，再以不覆盖目标的方式移入候选文件。再次核对完整图、文件及必要的证书绑定后，按原编号写入 `committed` 并清除恢复凭据。恢复不改写站点配置，不重复授权目录、发布或重载。该机制只适用于此处的受管发布接口，应用部署、网站发布和原生字段修改各有独立事务。
7. 未产生凭据即中断、宿主密钥丢失、文件已替换或配置图变化等无法证明完成的提交进入 `unconfirmed`。原主体在同一工作区重新登录可查，列表返回 `pendingOperationId`。待核实期间拦截配置写入、服务维护和平台清空。先刷新并核对磁盘、记录和实际服务。磁盘与记录不一致时须先在宿主处理差异，不能直接确认。当前控制者以原身份重新取得写权限和提权，确认当次联合修订，结果为 `acknowledged`，历史操作仍未证实成功。通用任务接口不接受此编号。
   - 已派发 Linux 发行版重载且没有原终态时，先在宿主停服并核实现场，处理磁盘与站点记录的差异，再按当前修订确认。确认接口不会替管理员选择文件、改写站点或再次执行重载。仍在运行、存在待处理作业、凭据无法解封或原生记录指向不同编号或操作时，保留待核实。
   - Helper 的 [NginxSealPublicationReload](../../RelaxKonOS.PrivilegedHelper/NginxReloadReceipts.cs) 与原生受理共用同一服务锁，仅接收原操作号。无终态时保留原受理记录，整个记录丢失时创建空占位，防止迟到的同编号请求执行。已有终态时仅返回原结果，业务确认落盘后再清理详情。Core 在 Helper 返回后再次检查权限和完整修订。确认后的回执仍为 `acknowledged`，不写入虚构的更新时间。已隔离的操作号不能用于新的发布。
8. 网站发布和应用部署代理仍在服务内部传递原始版本，补偿只允许处理自己写入的版本。

## 24. 创建可组合站点流程

例如：

```text
relaxkon.com
 ├── /             → /srv/relaxkon/frontend/browser（SPA）
 ├── /api/         → http://127.0.0.1:5062
 ├── /relaxkonos/  → http://127.0.0.1:5062（无缓冲）
 └── /apt/         → http://127.0.0.1:5062（无缓冲）
```

流程：

```text
Avalonia
   │
   ▼
Website API
   │
   ▼
WebSiteManager
   │
   ├── 检查域名
   ├── 检查端口、路径和路由冲突
   ├── 保存 WebSiteDefinition
   │
   ▼
IWebSiteProvider
   │
   ▼
NginxSiteProvider
   │
   ▼
NginxConfigRenderer
   │
   ▼
生成 temporary config
   │
   ▼
nginx -t
   │
   ├── Failed
   │      ↓
   │   Rollback
   │
   └── Success
          ↓
       Commit
          ↓
       nginx reload
```

---

## 25. 证书部署流程

```text
Avalonia
   │
   ▼
CertificateManager
   │
   ▼
ACME
   │
   ▼
CertificateStore
   │
   ▼
CertificateIssued
   │
   ▼
CertificateDeploymentCoordinator
   │
   ▼
NginxCertificateDeployer
   │
   ▼
修改 RelaxKonOS-owned site config
   │
   ▼
nginx -t
   │
   ▼
reload
```

CertificateManager 本身不需要知道 Nginx。

---

## 26. 已有 Nginx + HTTP-01 流程

已有 Nginx 占用 80 时：

```text
CertificateManager
       │
       ▼
WebRootHttp01ChallengeProvider
       │
       ▼
acme-challenge directory
```

Nginx 只负责：

```text
/.well-known/acme-challenge/*
```

映射到对应目录。

RelaxKonOS 不需要停止 Nginx，也不需要自己抢占 80。

---

## 27. 分阶段开发顺序

### 第一阶段：基础 Web Server 抽象

优先实现：

```text
WebServerInstance
IWebServerProvider
WebServerManager
NginxDetector
NginxRuntime
WebServerManagementMode
WebServerCapabilities
```

目标：

- 能发现 Nginx。
- 能查看状态。
- 能区分 Integrated / Managed。
- 能安全执行 Reload / Test。

---

### 第二阶段：配置事务与站点

实现：

```text
NginxConfigurationManager
NginxConfigTransaction
NginxConfigRenderer
NginxSiteProvider
WebSiteDefinition
```

目标：

- 创建可组合的静态、代理或整合站点。
- 自动生成 RelaxKonOS-owned 配置。
- 支持 nginx -t。
- 支持自动回滚。
- 支持 reload。

---

### 第三阶段：证书自动部署

实现：

```text
CertificateDeploymentCoordinator
NginxCertificateDeployer
IHttp01WebServerIntegrator
```

目标：

- 证书续期后自动部署到 Nginx。
- HTTP-01 WebRoot 自动集成。
- 保持 CertificateManager 与 Nginx 解耦。

### 第三阶段补充：续期后的 Nginx 自动重载

证书续期更新稳定 PEM 路径。启用 WebServer 模块并使用 SQLite 时，Server 为引用该证书的 RelaxKonOS 受管站点协调重载，同一实例的多个站点共享一次操作，站点配置保持。未集成的发现候选项不进入目标列表。

现有显式轮换路径通过独立的续期和重载回执管理。生产 Helper 的原生回执确认后可恢复原重载终态；只有新证书握手证据时，重载保持待核验。见[Nginx 显式证书轮换](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

```text
CertificateOperation(renew) succeeded
        │
        ▼
NginxCertificateRenewalCoordinator
        │  从续期台账接管证书版本，按独立证书部署绑定选择目标
        ▼
按 Nginx instanceId 分组并过滤 Integrated / Managed
        │
        ▼
原 WebServer reload 操作
        │  复核版本与配置 → 确认运行状态 → nginx -t → reload
        ▼
写入 certificate_deployment_records 与 WebServerOperation
```

HostGlobal v23 的 nginx_certificate_bindings 在显式 TLS 保存或网站绑定回执核实后记录实例、站点、证书与部署摘要。关闭 TLS 或删除站点撤销对应绑定。普通 HTTP 站点不为续期创建记录。空库和旧 sites.json 不会自动授权重载，升级前已有站点需由管理员核对并显式重新保存 TLS 配置。未绑定时原配置继续存在，证书续期成功不表示服务已载入新证书。

重载前以当前可达原生图核对部署文件的物理身份和原始字节、证书链及密钥指令、全部绑定域名与额外引用。校验后再次比对图修订、绑定及证书版本。部分图、歧义、额外同路径消费者或配置漂移阻断自动重载，不读取私钥内容。跨实例别名、原生链接和重载后的实际 TLS 服务仍需实机验证。绑定写入与 Nginx 配置不属于一个原子事务，写入中断需核对实际配置与绑定。

续期在原台账持久化成功版本。WebServer 操作按实例使用 `certificate-renew:{certificateId}:{version}` 幂等键和 `renewal-worker` 执行者。自动操作使用现有 Helper 或固定参数执行路径，无需用户会话授权。已停止、站点配置漂移或证书版本失配时，原操作记录未执行重载的原因。

`certificate_deployment_records` 关联原续期和原重载 ID，保存目标版本、协调器最近确认的成功版本及问题码。首次接管前的历史部署保持原有证据范围。配置检查或重载失败后，新 PEM 与成功续期回执保留，管理员可处理失败原因后显式重载。原生结果未知时，同一原重载保持待核验，后续对账只读原生回执。

Linux 系统包 Nginx 的实际验收见[续期自动部署台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。桌面和 Android 的独立 Nginx 部署状态展示及其他平台实机矩阵仍待完成。

WebServer 管理模块停用期间，证书仍可续期，Nginx 继续使用其已加载的证书。重新启用管理模块时，协调器可从证书台账接续尚未准入的原续期。Linux 实测覆盖这期间的 Server 进程中断及重新启用后的单次重载。见[准入前进程中断](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

管理模块启用时，重载台账的准入写入失败会保留工作租约和恢复阻塞，Nginx 继续提供已加载的证书。原进程终止并恢复写入后，协调器用证书台账中原有目标只准入一次重载。见[目标检查点恢复](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

自动重载的排队回执已落盘且实际执行尚未派发时，重启按原 operationId 持久化 `Failed / interrupted`。隔离 Linux 验证 SQLite 投影故障和后续重启，原生重载次数保持，Nginx 继续提供已加载的证书。见[派发前的原回执恢复](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

---

### 第四阶段：跨 Web Server 扩展

增加：

```text
IISWebServerProvider
ApacheWebServerProvider
CaddyWebServerProvider
```

验证 WebServer 抽象是否合理。

---

## 28. 最终架构

```text
┌──────────────────────────────────────────────────────┐
│                  Avalonia Client                     │
└───────────────────────┬──────────────────────────────┘
                        │
                        ▼
┌──────────────────────────────────────────────────────┐
│                   RelaxKonOS API                       │
└──────────────┬───────────────────────┬───────────────┘
               │                       │
               ▼                       ▼
     CertificateManager         WebServerManager
               │                       │
       ┌───────┼───────┐        ┌──────┼─────────┐
       │       │       │        │      │         │
      ACME   Store  Renewal   Nginx   IIS     Apache
       │
       ▼
 Certificate
       │
       ▼
CertificateDeploymentCoordinator
       │
       ├─────────────┬─────────────┐
       ▼             ▼             ▼
    Kestrel        Nginx          IIS
    Deployer       Deployer       Deployer
```

HTTP-01：

```text
CertificateManager
        │
        ▼
ChallengeCoordinator
        │
        ├── Direct HTTP-01
        │
        ├── WebRoot HTTP-01
        │        │
        │        └── IWebServerChallengeIntegrator
        │                    │
        │             ┌──────┴──────┐
        │             ▼             ▼
        │           Nginx          IIS
        │
        └── DNS-01
```

---

## 29. 最终结论

RelaxKonOS 不应该被设计成：

> RelaxKonOS 自带 Nginx。

也不应该变成：

> RelaxKonOS 是一个 Nginx 管理面板。

更合适的定位是：

> **RelaxKonOS 能够发现本机 Web Server，并根据用户授权选择监控、集成或者托管；Nginx 是第一个完整实现的 Web Server Provider。**

推荐关系：

```text
                  RelaxKonOS
                     │
             WebServer Abstraction
                     │
          ┌──────────┼──────────┐
          ▼          ▼          ▼
        Nginx       IIS       Apache
       可选        可选        可选
```

Nginx 推荐默认策略：

```text
已有 nginx
    ↓
发现到未受管 Nginx
    ↓
用户允许
    ↓
Integrated
    ↓
RelaxKonOS 只管理 relaxkonos.d/
```

如果没有 Nginx：

```text
没有 nginx
    ↓
用户选择“安装 Nginx”
    ↓
Managed
    ↓
RelaxKonOS 完整管理
```

这一设计保持了以下原则：

- Web Server 与 RelaxKonOS 核心解耦。
- Nginx 是可选 Provider，而不是基础依赖。
- 证书签发与部署解耦。
- HTTP-01 与具体 Web Server 解耦。
- 用户原有配置默认不被接管。
- RelaxKonOS 自己创建的资源有明确 Ownership。
- 配置修改全部经过验证、备份和回滚。
- Windows 与 Linux 平台差异被封装在实现层。
- 为 IIS、Apache、Caddy 等未来扩展保留稳定边界。

---

## 30. 落地约束（当前管理员模式）

### 30.1 管理员运行与特权边界

RelaxKonOS 当前服务于单台服务器的网站管理员。WebServerManager 是内置可信管理功能，不使用 User / Workspace / `AppPermissions` 的细粒度授权；Web Server 实例、站点和配置快照均是**宿主机全局资源**。

发现和只读状态可以在当前进程具有读取权限时运行。集成、安装、升级、卸载、写配置、重载、启动/停止和证书部署只允许 RelaxKonOS 以管理员身份运行时执行。权限不足时返回稳定问题码并要求管理员以更高权限重新启动/安装 RelaxKonOS：

```text
webserver.admin_required
webserver.config_elevation_required
webserver.lifecycle_elevation_required
webserver.install_elevation_required
```

客户端不得收集 sudo/UAC/服务账户密码，也不得把请求参数拼接为 shell 命令。Linux 使用参数数组和明确的 systemd/nginx 可执行文件；Windows 使用 SCM 或受控进程 API。任何高权限执行器只能接受本模块定义的结构化操作和允许的路径，不能成为通用命令执行入口。

### 30.2 Provider、能力与输入校验

`IWebServerProvider` 仅描述 Provider 能力；实际可用能力由 `WebServerInstance + ManagementMode + 当前权限` 共同决定。未受管 Nginx 仅作为集成候选项，不构成 `WebServerInstance`，不得宣称具备“管理站点/修改配置/重载”的能力；`Integrated` 的站点写入仅可修改 RelaxKonOS ownership 的目录。

卸载以实例的 `CanUninstall` 为准：受管安装支持卸载；已接管、使用 `/usr/sbin/nginx` 与 `/etc/nginx/nginx.conf` 且宿主提供 APT 的系统安装也支持通过公共安装契约卸载，Server 执行前重新核实接管状态。外部自定义实例不支持卸载。

`WebSiteProxyRoute.Upstream` 不是可直接写入 Nginx 的任意 URI。服务端必须拒绝 URI 凭据、控制字符、未知 scheme 和未声明端口，规范化主机名并在解析后再次校验地址，防止 DNS rebinding。当前版本仅支持显式确认的 `http`/`https` 上游；对 loopback、私网、链路本地和元数据地址的代理采用管理员可见的策略，不能让站点表单成为 SSRF 或内网扫描接口。路径前缀必须是以 `/` 开头的受限路径，静态根目录必须是服务器上存在、非符号链接的绝对目录。

### 30.3 可验证的配置事务

`NginxConfigTransaction` 必须在每个 WebServerInstance 上串行运行，采用以下不可分割流程：

1. 解析实际 `nginx -V` 的 `--conf-path` 与 include 图；只允许在确认属于 `http {}` 上下文的位置写入一次 RelaxKonOS include。
2. 对主配置和 RelaxKonOS-owned 文件记录 hash、inode/文件标识与版本；若外部修改与快照不一致则中止并要求重新读取，不覆盖用户变更。
3. 在与最终文件相同文件系统的受控 staging 目录生成所有文件，拒绝相对路径、越界路径和符号链接。
4. 通过使用该 staging 文件图的明确 `-c`/`-p` 参数执行 `nginx -t`；不得只测试尚未引用临时文件的旧主配置。
5. 用原子 rename 提交 RelaxKonOS-owned 文件，再执行 reload 并验证退出码和运行状态。
6. 失败时恢复磁盘上的前一版本；注意 Nginx reload 失败通常继续运行旧 worker，因此“运行中配置”和“磁盘配置”都必须报告并分别恢复。每一步写入 OperationId、快照 ID、问题码和脱敏诊断。

删除站点只能删除带有 RelaxKonOS ownership 标记且 hash 匹配的文件，永不递归删除用户目录。受管安装卸载可删除专用安装目录；APT 系统安装卸载在确认停机和配置删除影响后，由 Helper 清除固定 Nginx 系统包及其包配置，不递归删除用户站点内容目录。

### 30.4 Protocol、异步操作与审计

所有 WebServer DTO、枚举、路由常量和序列化规则位于 `Shared/RelaxKonOS.Protocol/WebServers/`。Endpoint、Client 和 UI 不硬编码 API 字符串或平台命令。发现、读取状态和测试可同步返回；安装走统一 Installation 契约，集成与生命周期（包括 reload）使用 `Idempotency-Key` 和持久化操作。当前站点修改/删除采用上文同步版本校验契约，客户端通过事实回读核实未知结果；若后续将其转为持久化操作，必须同步所有调用方，不能将当前同步响应包装成虚假的操作：

```text
OperationId
State: queued | running | succeeded | failed | cancelled
Stage
ProblemCode
SnapshotId
StartedAt / CompletedAt
```

Client 可轮询 operation 或订阅后续定义的事件契约；断线、窗口关闭和重试不应重复执行变更。审计记录管理员、操作、目标实例/站点、确认、结果、快照和 OperationId，不记录私钥、完整 Nginx 配置秘密或命令行中的敏感值。

### 30.5 持久化与迁移

`WebServerInstanceRecord`、`WebSiteRecord`、`CertificateDeploymentRecord` 和 `WebServerConfigSnapshot` 都属于 HostGlobal 作用域。需补充：schema version、乐观并发 revision、Provider 版本/检测时间、所有权标记、配置内容版本、当前/上次成功部署版本、操作状态和保留期。

新增表和索引必须通过版本化 SQLite migration 创建；不可依赖 `EnsureCreated()` 对既有数据库追加表或列。站点与部署记录应有外键/唯一约束（实例 + 规范化域名/绑定、证书 + 目标），配置快照需限制数量和大小，并记录不可恢复/外部修改状态。

### 30.6 Kestrel 与证书协作

WebServerManager 不拥有 Kestrel 的证书或监听配置。证书签发完成后仅通过 `CertificateDeploymentCoordinator` 调用目标 Deployer；Kestrel 的首启、原子证书版本切换、SNI/端口绑定、热加载、健康检查和失败回退由 CertificateManager 文档定义。Nginx Deployer 只能修改 RelaxKonOS-owned 站点/挑战片段，部署失败不能破坏已有有效证书配置。

### 30.7 平台范围、UI 与验收

V1 支持目标为 **Ubuntu 24.04 LTS** 与 **Windows Server 2016 及以上**。V1 仅交付 Nginx 的发现/只读状态和经管理员确认的最小集成；Nginx 安装、升级、卸载、IIS、Apache、Caddy 和自动 HTTPS 部署均为后续阶段，除非在两个目标平台完成验证。

UI 必须使用 `webserver.*` 三语言本地化 key，显示管理模式、实际能力、权限不足、用户配置变更冲突、风险确认、操作进度和可恢复建议。验收至少覆盖：两平台检测；未集成候选项不写入；Integrated 的 include 上下文；并发修改锁；`nginx -t` 失败；reload 失败回退；取消/断线重连；管理员/非管理员降级；以及配置、日志和审计的秘密脱敏。

受管 HTTPS 站点保存还需证书 Issued/Active、处于有效期内且 SAN 覆盖全部域名绑定；规范化 IDN/IP，单层通配符不覆盖 apex、多层或 IP。校验在版本检查后、权限/include/配置副作用前执行，不可用返回 `webserver.site_certificate_not_usable`，不覆盖返回 `webserver.site_certificate_domain_mismatch`。宿主 PEM 路径模式不通过元数据推断有效期或客户端信任。

Linux 静态目录自动授权依赖 `acl` 软件包（`/usr/bin/setfacl`）。保存时缺少依赖返回 `webserver.site_acl_package_required`，客户端提示管理员在服务器执行 `sudo apt-get install acl` 后重新保存并保留草稿。此失败不会写入站点配置或元数据。通过内置 APT 流程安装 Nginx 时一并安装 `acl`。

### nginx 冻结安装接入台账（2026-10-25）

Linux nginx 首次冻结安装从组件中心经产品提权进入统一安装台账，提供原键幂等提交、资源排他、阶段进度与重开观察。无台账 component execute 路由已删除；重启时不以当前健康推导原任务成功，返回中断待核对。Windows、包补偿及逐依赖制品证明尚未完成，详见[实施范围与验证](../platform/RelaxKonOS.ComponentCenter.Design.md)。


## Linux 当前 Nginx 与桌面入口（2026-10-26）

CC-01：Linux 桌面组件中心提供当前 Nginx 的发现、外部实例显式集成与选择；安装沿用组件中心已有冻结包计划。选择通过 `GET/PUT /api/v1.0/webservers/current-nginx` 存入宿主全局 SQLite（迁移 17），同一宿主的客户端共享；只允许选择已受管或已集成的 Nginx。未显式选择且只有一个实例时直接使用；多个实例须选择，已保存实例消失后保持不可用，不切换到其他实例。

桌面端停止和重启前显示当前程序路径及站点中断影响。启动、停止、重启和重载在授权后重新读取实例运行状态及当前选择。仅已停止的实例可启动，其他三项要求仍在运行。状态不符或无法确认时不提交，并刷新状态。当前实例切换时清除旧操作目标。

Linux 桌面 Web 服务器管理器隐藏实例选择、发现、集成、安装和卸载入口，提供组件中心跳转；保留服务器状态、配置检查、启停/重载和站点管理。窗口打开与刷新时读取当前选择，并每三秒检查变化，变化时清空旧站点目标并重新读取。未配置或不可用时提示到组件中心处理。Windows 入口保持现有行为。此变更不增加系统包更新、回滚或补偿能力，也不改变外部实例的所有权。Android UI 仍按 Android 自有文档追踪，当前尚未完成 Linux 桌面实机验收；相关实机验收记录见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。


### 桌面安装入口（2026-10-26）

本应用的宿主组件安装已移至组件中心，应用内不再提供安装、更新、修复、回退或卸载入口，也不保留常驻横幅；设置页的共享“组件依赖”区显示宿主实测状态并提供跳转（Project Editor 为“工具 → 组件依赖”）。业务配置与服务管理保留。各平台安装能力、冻结计划与台账路径见[组件中心实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。此项仅集中入口，不扩大运行时、信任来源、多版本更新或平台验收范围。

### Windows 可用版本修复（2026-10-27）

未提供 `NginxReleases` 的 Helper 配置现在使用内置固定版本 1.30.6；显式空列表仍表示管理员禁用候选，显式列表仍完全替换默认列表。归档地址为 `https://nginx.org/download/nginx-1.30.6.zip`，SHA-256 为 `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e`。已用 nginx.org 官方公开密钥核验归档分离签名，签名者指纹 `D6786CE303D9A9022998DC6CC8464D549AF75C0A`，并在 Windows 执行 `nginx.exe -v` 实测为 1.30.6。默认列表随本次构建发布，版本检查读取宿主批准列表，不抓取上游最新版或修改已部署的显式信任策略。

客户端保留空列表的来源修订，清除失效版本选择；缺少批准版本显示宿主策略要求，检查失败撤下旧安装计划。此项只修复版本候选和计划准入，未实测服务安装、跨版本更新、卸载或回滚。部署需更新 Client、Server 和 Helper；仅更新客户端不能给旧 Helper 增加默认归档。


2026-11-06 MB-05 隔离预检：测试机有共享 Nginx 实例。应用层中断验收须另用专属配置、PID、回环端口及测试证书，检查原发布回执与实际 HTTPS 服务连续性。 [验收台账 §50](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

既有 Linux 测试机已通过专属 Nginx 的真实重载及操作工作进程崩溃恢复。生产操作台账以原 operationId 持久化 interrupted，重试后原实例持续服务，实际重载仍为一次。完整 provider、网站发布与 CA 连续性继续开放，见边界设计 §50。

直接 WebServer 操作取消接口返回当前回执。客户端继续轮询原操作，实际任务及清理结束后才观察到终态。停机打断时保留原活动记录供启动恢复，详见边界设计 §50。

WebServer 直接操作在显式启动恢复完成后开放。台账不可读取或恢复不可确认时，操作入口保持关闭并保留恢复责任。原回执仍按 operationId 恢复，见边界设计 §50。

Nginx 生命周期和重载会先按原请求身份恢复回执，再检查实例是否可发现。既有 Linux 测试机通过生产 provider 与独立 Nginx 重载的跨进程复测，详见边界设计 §50。

MB-05 在既有 Linux 测试机验证了隔离 Nginx 的 TLS 连续性。真实 reload 后终止管理工作进程，原 master 继续提供 HTTPS。恢复原回执和重试未增加 reload。TLS 配置由测试夹具提供，生产站点绑定与发布联合恢复仍待验收。见边界设计 §53。

生产站点保存入口已在隔离 Linux Nginx 验证本地证书文件绑定。生成配置通过真实检查和一次重载，TLS 客户端验证对端证书并读取站点内容，站点元数据可读回。证书仓库 ID 绑定和网站发布中断恢复仍待实机联合验收。见边界设计 §53。

同一隔离 Nginx 验收也覆盖证书仓库 ID 绑定。站点元数据保留证书 ID，生成配置引用稳定 PEM 路径，重载后客户端通过新证书访问站点。见边界设计 §53。

网站发布已通过隔离 Nginx 的 Verifying 阶段崩溃恢复实机验收。重启按原 operationId 持久化 Interrupted，同键取回原回执，已发布站点继续代理 HTTPS，应用关联保留，发布重载只执行一次。见边界设计 §53。

MB-05 也验证了真实 Nginx 已重载、站点元数据和应用关联尚未写入时的恢复。重启保留原操作及 website.site_application_unverified，已生效的 HTTPS 路由继续服务，同键重试未重载或补写元数据。见边界设计 §53。

WebServer 操作和网站发布的 HTTP 202 在响应执行期间持有 WebServer 模块租约。Windows Release 专项通过，新增路由的实机断线验收仍开放。

Linux Release 回执回归及隔离 Nginx 发布恢复已通过。发布故障经协调器入口注入，HTTP 实机断线排空仍开放。

Linux 隔离 Nginx 已验证网站发布恢复后的生产 HTTP 同键响应。客户端断线后，租约保留到响应退出，重试返回原中断回执，已有 HTTPS 路由继续服务且发布重载未重复。

网站发布 HTTP 断线复测也覆盖应用关联已提交的 Verifying 阶段。恢复保留原关联与 HTTPS，原回执提示重新检查，发布只重载一次。

独立 Nginx reload 的生产 HTTP 回执也通过 Linux 断线验收。原管理实例从发现移除后，同键仍返回原中断回执。响应执行退出后归还租约，原 HTTPS 服务继续运行，reload 未重放。

网站发布以原持久台账准入，并在原工作租约内创建执行作用域。恢复或同键查询直接返回原回执。Linux 隔离 Nginx 已验证配置提交和 HTTPS 验证中的进程崩溃。恢复保留原回执与现有 TLS，未追加发布重载。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

直接 Nginx 操作在原 WebServer 台账准入后创建执行作用域，完成任务和作用域清理后提交终态。清理无法确认时保留原活跃回执。Linux 隔离实测覆盖重载后进程中断、同键恢复和 HTTP 断线排空，原 HTTPS 保持，重载一次。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 完整 Server 实机复测通过管理员登录、真实集成 Nginx reload、管理进程强制中断及原回执恢复。同键和原 operationId 返回原中断回执，原 Nginx 持续服务 HTTPS，reload 只执行一次。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

系统包 Nginx 通过完整 Server、生产 Helper 和私有 systemd 的真实重载中断验收。Server 与 Helper 被终止期间，原 master 持续提供已更新的 HTTPS。重启后按原 ID 和同键返回原中断回执，实际重载一次。自然停机和取消排空见下文。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 系统包 Nginx 的重载请求提交给生产 Helper 后，取消或自然停机等待原响应。实机验证取消回执在原 reload 完成后才落盘，SIGTERM 后原作业结束才退出，重启未追加 reload。Helper 自身超时后的作业对账仍开放。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 系统包直接重载在派发前持久化原检查点。生产 Helper 超时、连接丢失或 Server 在原响应前退出时，原 ID 和同键可查询待核验回执，同实例新后台操作暂缓。Linux 专属 systemd 已验证三条路径及一次实际重载。原生成功终态查询和解除待核验门禁见下文。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 系统包直接重载现在可以在重启后按原 ID 对账。生产 Helper 持久化原 systemctl 成功证据后，Server 只读核验并完成原回执，同键不会重载。缺少匹配证据时继续显示待核验。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 系统包重载的原回执对账覆盖明确成功及原生作业明确失败。响应丢失后读取原 ID，原 HTTPS 持续，原作业只尝试一次。Helper 无原作业终态证据时仍显示待核验。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 系统包受管 Nginx 的启动、停止与重启使用原 `operationId` 查询。启动或重启仍会先启用服务。作业派发后取消会等待实际结果，确认成功或失败后保存终态。同键查询返回原操作。Helper 应答丢失时 Server 只读取匹配动作的原持久回执，证据缺失时显示待核验，并拒绝同实例新的后台变更和站点写入。见[启停与重启验收](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 系统包重载的原回执保存在 Server。原终态持久化后，Helper 压缩原详情并保留防重放标记。清理确认丢失时，存活 Server 按原 ID 重试清理，工作租约持续到确认落盘。停机仍待确认时，由重启后的同一工作 owner 接续。旧 ID 在 Helper 重启后仍拒绝重载，待核验记录保留详情。见[清理确认验收](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 外部 Nginx 的直接重载保留工作租约到实际命令结束和终态落盘，之后执行程序集可闲时释放。已派发但缺少原命令确认的操作在重启后仍待核验。同键返回原回执，暂时拒绝同实例的新变更。外部 Nginx 进程继续由原设施管理。见[外部重载结果待核验](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

完整 Server 的认证网站发布已在既有 Linux 测试机通过生产 Helper、私有 systemd、实际 Nginx 和独立 Docker 上游的联合验收。配置阶段中断恢复原 `website.site_application_unverified` 回执且应用尚未关联。真实 HTTPS 探测期间中断恢复原 `website.recheck_required` 回执并保留应用关联。两条路径都保持现有 TLS 与上游服务，重启和同键查询未再次 reload。测试使用认证证书路由生成的专属自签证书。公共 CA 与发布的联合中断仍待验收。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

未指定证书 ID 时，自动签发使用所选 Nginx 的 WebRoot HTTP-01。发起者须同时具备所选实例的 `NginxConfigurationWrite` 与 `CertificateIssue`（目标 `certificates/issue`），并确认 CA 能通过申请域名的 TCP 80 到达该实例。已启用的集成或已记录 HTTP-01 的同域名站点沿用原挑战路由。

已集成、正在运行且尚无受管站点的 Linux 系统包 Nginx，可在发布时自动建立首站的 IPv4 挑战路由。Helper 必须确认 80 和 443 当前均未被监听，且磁盘配置也没有占用这两个端口。临时路由仅提供原域名的挑战目录，其余请求返回 404。签发成功后由同一发布将临时配置替换为站点 TLS 配置，保留站点的 HTTP-01 路由用于续期。无法核实前置条件时，在创建 CA 订单前返回 `website.acme_webroot_required`。

临时配置写入前，发布台账已记录原操作的站点责任。原生重载中断后，同键取回原回执。启动恢复保留临时配置及原 Helper 证据，新发布和直接覆盖仍受核验门禁约束。

具备应用部署管理权限和目标 Nginx 配置权限的操作者，可向原发布发送 `POST /api/v1.0/website-publications/operations/{operationId}/cleanup-bootstrap`。清理须确认原生重载结果、原文件内容和证书任务已结束。原回执追加 `bootstrapCleanupOperationId` 与 `bootstrapCleanedAt`。清理请求或 Server 中断时，再次提交同一路径接续同一清理，原发布状态保持。已确认的 CA 验证拒绝在挑战清理后走同一流程。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

同等授权下，`POST /api/v1.0/website-publications/operations/{operationId}/resume-bootstrap` 可用本地已成功落盘的原证书完成 TLS 绑定。原中断阶段必须为证书阶段，当前应用和临时路由须通过核验。原回执保留中断状态，并记录 `bootstrapResumeStartedAt`、`bootstrapBindingOperationId` 与 `bootstrapResumedAt`。已完成续接的重复请求读取原回执。

绑定期间再次中断时，再次提交续接会核对原绑定 ID 的 Helper 成功回执、正式配置摘要、原证书指纹、应用上游和原备份。证据匹配时只补写站点与应用关联并清理备份，原生重载和 CA 请求无新增。缺少证据或内容已变更时返回 `website.recheck_required`，保留原配置和回执。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

自动建立 WebRoot 的首次正式 TLS 绑定也记录 `bootstrapBindingOperationId`。首次绑定重载期间中断后，同一续接 API 使用原成功回执补写本地关联。正常首站发布返回 Succeeded，保留绑定 ID。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

发布进行期间，同一应用或同一 Nginx 实例内的同一域名只允许一个发布操作。不同应用尝试同时发布到该域名会收到 `409 / website.operation_conflict`。原请求使用同一个幂等键仍可读取原回执。

首个独立 Nginx 站点可先保存 HTTP 配置，再执行实例的 `EnableAcmeHttp01` 操作。空实例会返回 `webserver.acme_no_managed_sites`。若启用操作在原生重载期间中断，同键查询返回原操作回执。后续签发需先独立核验该域名的 HTTP-01 路由，再发起新的证书请求，签发成功后可将证书绑定到原站点。

Linux 系统包 Nginx 的 WebRoot 启用中断后，Server 用原站点 Helper 回执和配置摘要核对清理。证据不足时保留原操作待核验，站点更新返回 `webserver.site_save_failed`。已派发站点核对完成后，未派发的站点保持原配置，父操作报告中断。见[WebRoot 逐站点回执](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

向 `POST /api/v1.0/webservers/operations/{operationId}/compensate-webroot` 提交 `{"confirmed":true}`，可为已有 Helper 失败回执的 Linux 系统包 WebRoot 操作发起具名补偿。需要原实例的 Nginx 配置写入授权。原生作业须空闲，活动文件与备份须匹配原摘要，且暂存文件须不存在。受理和重复请求均返回原父操作及同一个 `compensationOperationId`。核验补偿成功并清理后，原操作仍为 Failed，问题码为 `webserver.site_reload_failed`。证据不足时操作继续待核验。见[WebRoot 具名补偿](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

签发和清理完成后才进入站点配置。管理进程在签发中断时，原发布与证书回执可关联查询，证书台账负责清理原挑战文件和查询原 CA 订单。同键请求返回原发布回执。实机证据见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

站点发布修订同时记录[受管证书版本](RelaxKonOS.CertificateManager.md#348-版受管证书的稳定文件)。稳定路径的证书与私钥发生替换时，即便 Nginx 配置测试通过，发布和部署接回仍须核对实际材料。

应用部署可以在[同一 Nginx 实例切换应用根路由](RelaxKonOS.ApplicationDeployment.Design.md#346-版切换站点)。两处站点共用一次配置检查和重载，保留原站点及相邻路径。

网站发布在创建新操作前会[核对已发布的站点和当前修订](RelaxKonOS.ApplicationDeployment.Design.md#345-版网站发布与恢复冲突检查)。原站点登记版本变化时，发布在处理证书前失败并保留回执。网站引导恢复与清理检查其他应用占用时也会读取原发布记录。

取消原证书操作后，网站发布等待证书回执终态，并按实际结果结束。若在签发阶段停止 Server，原证书任务继续排空，启动恢复将未完成发布标为 Interrupted。已知的原订单仍可通过原证书操作只读查询。

专属 WebRoot 挑战文件内容无法与原摘要匹配时，证书操作保留清理责任和原订单。网站发布同键仍返回原中断回执，现有 Nginx 与 TLS 继续服务。见[挑战文件归属验收](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

网站发布及具名首站恢复按需加载执行程序集。实际执行和终态提交结束、最后一个作用域释放后进入 30 秒闲时卸载窗口。站点转发、TLS 与原回执继续由 Nginx 和 Server 原服务负责。见[网站发布独立执行程序集](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

获准的直接 Nginx 重载与网站发布共享按需加载的 WebServer 执行代次。命令、原终态和 Helper 回执清理全部完成后，最后一个作用域释放并开始闲时计时。原 ID 的同键查询和启动对账由 Server 台账处理。闲时执行代码卸载期间，Nginx 保持站点转发和 TLS。见[直接重载独立执行程序集](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

显式启用 HTTP-01 按需加载 WebServer 执行代码。Linux 系统包 Nginx 的每个站点以独立 Helper ID 跟踪 reload。应答丢失时，Server 按原 ID 查询并核对备份，原父操作可通过同键继续读取。

Linux Nginx 集成在锚点提交前保存原操作与主配置快照。Server 重启后按原 ID 查询 Helper，并核对当前锚点与快照。同键请求返回原回执。缺少成功证据或配置漂移时保持待核验，拒绝同实例新的后台变更。见[Nginx 集成检查点](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

可向 `POST /api/v1.0/webservers/operations/{operationId}/compensate-integration` 提交 `{"confirmed":true}`，为已由 Helper 明确记录失败的原集成操作发起具名补偿。需要原实例的 Nginx 配置写入授权。Server 核对锚点、原快照、站点依赖和原生作业状态。受理后原回执关联唯一 `compensationOperationId`，重复请求读取同一回执。成功补偿保留原 Failed 状态并返回 `webserver.integration_compensated`。缺少证据时原操作继续待核验。见[集成具名补偿](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

## Windows 安装管理员验证（2026-11-18）

组件中心的 Nginx 安装使用统一主机管理员授权弹窗，可选择管理员账号。验证失败时显示对应的凭据或管理员权限提示，取消不提交后续安装；验证成功后以原操作键重试同一安装请求。授权拒绝发生在安装任务受理之前，不能作为 Nginx 下载失败或安装器失败的证据。授权重试与取消已有客户端回归验证，本次尚未完成真实安装验收。

### 下载代理排除项（2026-11-18）

Windows 官方归档下载使用 Core 出站下载工厂。已保存的主机、域名、通配符、IP/CIDR 和端口排除项按 `NO_PROXY` 语义匹配，不作为正则表达式；HTTPS 下载使用 HTTPS 代理设置。安装执行异常以原操作 ID 写入脱敏运行日志，公开安装回执仍使用领域问题码。实际配置已复现并修复通配符造成的下载初始化异常，代理 HTTP 回归及本机升级健康检查通过；用户暂不重试安装，真实 Nginx 下载、安装和启动尚未验证。

### Windows Nginx 端口冲突提示（2026-11-19）

Windows 安装任务遇到监听端口不可用时，组件中心会显示端口号，并指引用户确认占用方、调整 IIS 站点绑定或改用空闲端口，然后重新检查配置。

桌面组件中心在 Nginx 安装失败后提供服务停止入口，适用 Windows 和 Linux 系统宿主。用户须核实端口占用方、从运行中的候选服务中选择目标、确认停止并完成该服务的管理员授权。Windows 提供 IIS 的 W3SVC 停止操作，Linux 只列出宿主通过 GuardianNativeServices:AllowedServiceNames 配置的服务，Helper 仍独立核验 `/etc/relaxkonos/privileged-services` 允许名单。候选列表不是端口归属检测结果。停止后提示重新检查 Nginx 配置。

### Windows 受管实例的文件权限

Helper 解包到暂存目录时，为配置的读取者 SID 显式授予 nginx.exe 读取执行权限，供 Core 使用 -V 发现实例。conf 内文件只允许读取，Helper 原子替换配置时按最终路径创建权限。完整性记录、归档收据和 FRP 私有配置不使用该授权。目录的继承规则不能替代文件创建时的 ACL。此变更不扫描或修改已有实例，不增加安装源或多版本能力。

Windows 受管 Nginx 的状态、启动前后检查、配置变更以及证书重载都通过 Helper 的 ManagedRuntime Status 查询。Helper 核对独立组件服务、配置、进程启动时间和可执行路径。缺少状态或请求被拒绝时显示 Unknown，禁止据此启动或认定无需重载。由命令行单独拉起的同名进程即使有 PID 文件也不能作为该服务的运行证明。受管实例续期接回的实机验收范围见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)，客户端首次发布、旧文件权限升级与外网监听器换证仍待验。

### 平台清空与受管 Nginx

Windows 个人版的受保护 `webserver` 目录位于专属 Helper 的 SID 目录中。移除 Helper 时保留该目录，包括当前实例、站点与已移除实例的保留目录。清空个人版平台数据不授权删除这些文件。需处置其中一个已核验的保留目录时，在保留平台数据的新卸载计划中单独授权。

[Windows 整机验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)支持在隔离个人版桌面运行 `-Mode windowsUser -ExerciseNginxRetentionOnly -ConfirmMachineChanges`。需要使用本地管理员账号的普通权限令牌，并在脚本旁放置指定摘要的 Nginx 1.30.6 归档。通过回环 HTTPS 安装和卸载组件，用主配置和 MIME 类型表的摘要对照保留目录。普通账号无权读取样例首页内容，仅检查目录条目的类型与长度。脚本检查授权撤销和拒绝与清空混选。仅在第二次打开确实出现共享冲突时执行占用拒绝测试，否则明确跳过。在单独确认目录移除后复核重装回执和最终清空。专属 Helper 移除后仅允许 SID 目录下留空的 `webserver`。[个人版分段实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-nginx-resume-663)通过，续验期间使用独立管理员进程提供只读占用。该脚本不写入受保护站点，不覆盖系统版运行中站点测试。

[平台预检](../../RelaxKonOS.Server/Stateless/UninstallPlanCoordinator.cs)对安装数据根内的 Nginx 存储做两次目录身份和占用检查。Windows 检查 `webserver`，包括正式实例、并列的安装暂存和其他遗留内容。Linux 安装器预建空的 `webserver/nginx`，检查该目录内容，不要求服务账号能列出上级目录。

自定义 `NginxManaged:InstallationRoot` 在启动时使用与受管实例相同的路径解析规则。主机迁移 44 建立 `nginx_storage_roots`。Core 在启动写入服务前登记落在平台数据树内的自定义目录，最多保留 128 个相对路径，重复启动不重复登记。切回默认配置和停用模块不会取消已有登记。离线清空预检对每个目录做两次核对，空目录也参与修订。目录与 Windows 的保留目录边界重叠时同样阻止处置。登记不授予组件维护权或业务删除权。

升级前已经停用且从未登记的自定义路径无法通过当前配置找回。首次清空前须单独核对原配置与备份。若仍需保留文件，可先保留数据卸载，或确认组件已停用后把文件转移到平台数据根外并核验副本。

桌面本机 Windows、Windows SSH 和 Linux SSH 卸载预览检查上述默认位置。自定义登记以主机卸载预检为准。只检查目录是否有条目，不读取站点文件或回传文件名。权限不足时不能断言清空安全。

非空时以 `retained=webserver.nginx` 阻止清空，路径不可验证时以 `unresolved=webserver.nginx` 阻止。无归属标记也须保护。目录身份和是否非空同时进入卸载修订及业务记录删除前后的复核。显式选择组件不会跳过预检。需要保留实例时选择保留数据卸载。清空前先独立处理组件，核对站点、配置及日志。

### 显式删除受管程序时保留站点

Windows 独立组件服务使用平台程序根之外的版本化宿主。保留数据且未选择 Nginx 时，平台卸载保留该服务与站点。显式移除 Nginx 不回收组件共用的宿主缓存。

与[本账号书签](RelaxKonOS.Browser.md#在平台卸载时删除本账号书签)一起移除时，程序和书签要分别选定。停服前核对两项请求，组件移除和回执核实通过后才处理书签。后续业务数据操作失败不会自动还原已移除的程序。书签授权也不能允许删除站点。若组件已经移除而书签回执写入失败，先检查组件的归档回执与保留目录。按[联合卸载恢复步骤](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)重新核对剩余目标。

Windows Helper 停止并移除已核实的组件服务后，检查目录树没有重解析点，再次核对 `nginx.exe` 的受保护安装摘要。只删除该文件，将同一卷上的剩余目录改名为 `webserver/nginx-retained-<随机标识>`。原配置、站点、日志和原始安装凭据留在原有 ACL 下，不自动接回。保留目录内的凭据仅供核对，不能证明程序仍已安装。删除后改名失败会返回失败，原目录可能已无程序，须先核对现场。

Windows Helper 在删除程序前和保留目录改名后分别核对同一目录的身份、相对名称、空目录、文件身份和内容摘要。两次一致时在保留目录创建仅管理员和 SYSTEM 可写的 `.helper-retained.json`，记录目录编号、身份、摘要、文件数、目录数和总字节数。该记录不包含名称清单和文件内容。核验限制为 4096 个条目、32 层子目录和 256 MiB 文件内容。硬链接、重解析点、备用数据流、打开的写入者、同名记录或无法读全等情况不会生成新的有效记录。原有路径安全检查仍可在移除前拒绝操作。

核验记录只证明保留时的范围。它不能替代业务处置授权，也不解除平台清空阻断。旧保留目录和缺失或不完整的记录不能根据名称补发。

Linux 系统版[安装器](../../deployment/linux/install-relaxkonos-services.sh)首次在默认存储根创建空的 `webserver/nginx` 时，在其受保护的上级目录以 root 身份独占创建 `.nginx-storage`，权限为 `0440`，服务组可读。凭据包含服务账号和组编号、设备号、inode 和精确创建时间。重装时复核原目录和凭据，凭据不符或对应目录缺失会中止。没有可靠创建时间、使用 root 身份或自定义数据根时不签发该凭据。此前存在的空目录和非空目录均不补登记。

该凭据仅证明平台创建了这个空目录。它不确认后续写入的文件归属，不允许删除目录，也不包含系统的 `/etc/nginx`。

经 Web Server 的系统包移除入口或组件中心的冻结包移除事务，默认受管目录有创建凭据时，Helper 在执行 `dpkg --remove nginx` 前及成功返回后分别[核对清单](../../RelaxKonOS.Server/WebServer/LinuxNginxRetention.cs)。要求程序由存在变为缺失，标记与文件树均未被替换。仅接受同一挂载、同一服务账号和组的普通单链接文件与目录，不接受符号链接、组或其他人可写的条目。最多 4096 项、32 层目录、合计 256 MiB。核对相对路径、文件和目录的创建身份与文件摘要。

存在非空文件且核对一致时，Helper 以 root 身份独占写入 `.helper-retained.json`，服务组只读。记录包含随机编号、初始目录身份、修订、文件和目录数量、总字节数与各项指纹，不写入文件名或正文。Server 在成功后单独移除程序标记。已有清单会阻止受管重装。若包已移除但后续核验失败，保留现有材料供人工核对。系统集成目录、自定义根及无创建凭据的旧目录均不据此取得处置授权。组件中心路径仍在包事务锁内核验安装身份、停止服务、调用 dpkg 和检查程序消失，Server 再通过原操作号核对成功回执后释放原标记。失败或回执未确认时保留标记供核对。

### 独立处置 Linux 系统版保留内容

桌面端在 Web Server 实例页展开“Nginx 保留目录”。[桌面与平板交接记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-clients-614)涵盖撤销、内容变化和停服后的处理。[重装后按原计划号查回执](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-cross-615)可核对来自另一端的处置结果。默认受管根下存在有效清单且程序、PID 文件和程序标记已消失时，使用[保留目录接口](../architecture/RelaxKonOS.Protocol.md#受管-nginx-保留目录)获取评审与单次授权。站点、证书部署、未结束的操作或其他登记根目录重叠会阻止处置。先核实备份和外部引用，使用 `--nginx-retention-authorization` 交给保留平台数据的系统卸载器。仅处理默认目录内这份清单中的内容，保留最外层空目录和安装器创建凭据。

[离线处置](../../RelaxKonOS.Server/WebServer/LinuxNginxRetention.Removal.cs)以服务账号执行，先持久登记原计划、原账号与工作区在当前数据库的绑定和修订。删除时复核文件身份、摘要和授权，子目录仅在为空时移除。清单保留至 SQLite 原计划回执、授权消费及结案同时提交。中断后需要同一身份重新评审，剩余文件必须是原清单的子集，授权后的变化要求重新评审。若回执已提交仅可清理原核验记录，不能重复删除数据。

Linux 受管安装仍由包管理器移除程序。安装时[核对归属标记](../../RelaxKonOS.Server/WebServer/NginxPackageMarker.cs)。已有有效标记原样保留，缺失时只允许独占新建。配置验证失败时只清理本次新建、仍能核对身份的标记。无效标记不能当成未受管的系统集成入口继续移除。

移除时从停服前开始持有标记的文件描述符，在包移除前和返回成功后复核父目录链、挂载、单链接文件身份和原始字节。同内容替换也会中止，包已移除时不会自动重新安装。原目录内的其他文件保留。默认受管目录符合条件时，Helper 对照卸包前后清单，发布只读记录供重新登录后独立评审。参见[Linux 系统版整包卸载和重装](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-handoff-612)和[组件中心冻结包移除](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#linux-nginx-component-613)。不承诺包管理器对其自身管理文件的行为。

两条程序移除路径都没有授权销毁保留文件。先独立备份并核对站点和密钥，再处理平台清空。Windows 的 `nginx-retained-*` 和中断安装暂存仍会阻止清空。

### 独立处置 Windows 保留目录

移除程序后，在原安装身份下使用[保留目录接口](../architecture/RelaxKonOS.Protocol.md#受管-nginx-保留目录)。先确认选中目录中的站点、配置、日志和秘密均已备份且不再供外部使用。[尚未安装过 Nginx 时](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-inventory-526)，查询返回空列表，不会创建存储目录。清单展示 Helper 移除程序时记录的目录编号、修订和数量，在线 Core 不会代替管理员读取私有材料。确认后把授权交给保留平台数据的 Windows 卸载器。旧目录缺少核验记录时不能按目录名删除。

桌面端在 Web Server 实例页展开“Nginx 保留目录”。使用 HTTPS 连接，由有管理权限的控制端读取目录，按编号选择后核对修订、数量、原计划号与恢复范围。授权默认隐藏，交接期间保持窗口打开，在 Windows 管理员终端把授权传给 `-NginxRetentionAuthorization`。关闭时尝试撤销未使用的授权。失联或撤销结果不明时按原计划号查询回执。受支持的服务端安装模式由 Core 最终校验。[第 524 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-desktop-524)已验同机桌面窗口交接与重装后查询。

Windows 个人版处置计划绑定原账号和默认平台数据库。专属 Helper 的 `webserver` 目录在平台数据根之外。清空预检和桌面本机、SSH 预览检查该用户 SID 目录下的 `nginx-removing-*` 与 `.removing-*`。前者记录正式移除决定，后者可能是尚未发布的暂存文件。存在任一种时请保留数据，先核对原计划和回执。主机清空预检返回 `unresolved=webserver.nginx`。清空检查不读取站点内容或删除外部文件。普通保留目录本身不构成平台数据根的删除目标。

[第 795 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#personal-nginx-recovery-795)已在 Windows 个人版普通桌面验证子目录、空根目录与回执提交后日志被占用。三次重启均需新授权，原计划号始终可查，前两次未提交回执，第三次已提交。该轮普通账号请求独占后仍可再次读取，跳过配置文件占用预检。[第 797 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#personal-nginx-reader-797)由管理员只读独占原 MIME 表，普通桌面验证共享冲突时拒绝、释放后同一授权通过，Helper 和 Core 进程未改变。此处验证保留目录处置，不涵盖运行中站点发布中断。

个人版使用当前非提权所有者的数据库、专属 Helper 与固定 SID 目录。Helper 的认证管道只复核文件树，不回传文件名或内容。实际处置时需在本机额外确认一次 UAC。提权进程固定为已核验的专属 Helper，双方核对连接进程，提权端另核对调用者 SID。未批准、失联、过期或复核失败时停止。数据库回执提交成功后才清理受保护的恢复记录。[第 662 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-nginx-lock-662)与[第 663 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-nginx-resume-663)已分段验证个人版在线卸载、独立目录授权、UAC、重装回执和清空。

要求没有现用实例或安装暂存、未决 Web Server 操作、已登记站点、证书部署及重叠的部署、证书或 Compose 根目录。Windows 系统版由卸载器、个人版由专属 Helper 在停服前重新读取内容。首次移除和中断恢复都按正式移除所需的读取、删除权限和只共享读的方式逐个打开现存文件（含见证文件），随即关闭。允许读取却不共享删除的占用会阻止停服。预检不设置删除标志，不创建移除日志，也不保留句柄。目录占用及预检后新出现的占用仍须在实际移除时处理。[第 664 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-sharing-664)已验系统版整机与个人版专属 Helper 的共享拒绝和原清单重试。第 6 阶段在同一数据库事务中登记回执并消费授权，逐项核对受保护目录、单链接文件、流和摘要并取得全部文件的删除句柄，然后按句柄删除文件，最后只移除身份一致的空目录。单独选择一个目录不会递归清理同级内容。[第 522 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-retention-522)已验 Windows 系统版真实站点、保留目录文件变化和锁定、按授权移除及重装回执。

报告 `nginx_removal_uncertain` 时保留平台数据和原数据库，恢复原安装的服务，由原账号和原工作区的控制端重新读取清单。首个文件删除前，卸载器会在同级目录写入受保护的 `nginx-removing-<编号>.json`，记录原始数量、目录和核验文件身份、计划号、归属摘要及逐项摘要，不保存文件名清单、站点内容或授权码。不要手工编辑、移动或删除恢复记录。清单中的数量始终指原评审范围。

- 尚无原计划回执时，重新确认并获取新授权。卸载器仅允许继续移除原清单中身份及内容一致的剩余项。增加文件、替换目录或变更归属都会阻断。核验文件已消失时只允许同一空根目录或目录已移除。
- 已有原计划回执时，只能在目录确已消失后重新授权清理对应恢复记录。新授权有独立计划号，查回执仍用原计划号。[第 523 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-nginx-recovery-523)已验三处文件锁中断与重装后原回执。恢复记录无法验证时保持阻断，不能把目录缺失单独当成成功依据。
