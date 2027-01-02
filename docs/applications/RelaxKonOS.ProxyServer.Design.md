# RelaxKonOS 内置代理服务端应用设计

桌面端在取令牌前后检查原窗口绑定与应用授权，导出格式、导出内容和退役回执都要求当前控制权。应用读取、管理、导出权限分别使用对应授权版本。权限在请求期间撤掉再恢复，旧结果仍会被丢弃。服务端已受理的操作按原回执核对。[桌面撤权复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#proxy-workspace-1133)

## 管理会话与受理边界

读取、校验、凭据导出和订阅签发使用各自的读取、管理或导出权限。在取得模块作用域后和返回结果前，服务端复核原账号、工作区、设备、会话和应用。匿名订阅下载继续使用令牌、授权格式与有效期。管理接口禁止缓存，返回前失权不会发送凭据、订阅地址或任务位置。

订阅签发在替换受保护的授权头前复核，令牌摘要和幂等回执随同一代账本发布。提交前被拒绝时不会生成可用订阅。提交后若响应被拒绝，重新授权并以同一账号、同一幂等键和相同内容重试仅返回已有记录，不再发回令牌和地址。需要新地址时先撤销原订阅，再用新键签发。

变更队列在提交预留记录和任务账本之前复核，恢复既有发布任务时在取得工作租约后再次复核。提交前撤权或取消只释放本次新建且尚未受理的预留。进程中断遗留的预留继续绑定原请求。任务受理后，执行和回执持久化独立于 HTTP 连接。若返回阶段失权，重新授权后用原键重试并核对任务结果。运行时卸载不能代替独立的业务数据移除授权。[回环、原生转发与恢复复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-1081)

Linux 系统版卸载时，桌面 SSH 预览单独列出代理到期服务。卸载器会在停服前核对服务标记、文件权限、运行账号及实际进程的可执行文件和参数。无法证明归属，或仍有依赖到期处理的受管 sing-box 注册时，卸载会被阻止。

Linux 系统版的 `relaxkonos-proxy-expiry.service` 和 Windows 系统版的 `RelaxKonOSProxyExpiry` 独立启动 `proxy-expiry-worker`，无 HTTP 监听器，按秒检查到期索引。它使用既有密钥环、受保护的发布记录、审计和本地 Helper，不创建替代密钥。Windows 安装器为到期服务 SID 在 `Proxy`、`Proxy\state` 和 `Proxy\config` 上单独授予不继承的 `ReadAttributes` 和 `Synchronize`，供读取账本和授权头时逐层固定父目录。这三项授权不允许列目录或读取其他文件。写入范围仍限于两个入站子目录和到期审计目录。Core 与工作进程在同一状态目录使用跨进程互斥，进入后重新读取授权与原事务。凭据标识重复、值不符、停用或入站授权缩减时不能继续使用旧授权。发布后回复不确定须以原操作回执和实际摘要核对。

管理端读取、导出、签发订阅和提交队列操作时，如果入站台账缺失对应授权头、与授权头不匹配、无法解密或无法解析，返回 HTTP 409 和 `proxy_server.recovery_required`。当台账和授权头同时缺失，但任一目录仍有卸载封存文件（.uninstall），或台账目录留有到期索引（.expiry 或 .expiry.new）时，读取、到期调度和写入均要求恢复。[两种系统版的恢复与清空检查](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-494)已验证残留文件得到保留。恢复时应核对原安装身份、原始台账与授权头，不能用封存候选自行重建凭据。匿名订阅下载仍统一返回 404。恢复前核对服务状态和最近可信的授权头，确认原安装密钥可用。不要用旧备份覆盖当前授权头。即使一同带上源密钥环，另一实例也不能使用复制的加密台账、到期索引和授权头。

Core、到期服务和孤立任务检查使用安装配置中的 `Observability:InstanceId`（非空 GUID，D 格式）。授权头使用 `RelaxKonOS.ProxyServer.AuthorizationHead.v2` 和该 GUID 的 N 格式作为 Data Protection 用途。缺失或无效的实例 ID 不能打开已有授权或写入新授权。执行器先核对授权头与台账，再采信到期索引。旧格式授权头不再读取，不自动升级或重签。升级前应先在原版本安全停用旧授权并安排重新签发。

实例 ID 不是密钥，也不证明备份新旧。若同时回退实例 ID、密钥环、授权头和匹配的旧台账，系统无法仅凭这些副本识别后续撤销。不要从业务备份覆盖安装身份或授权目录。无法确认撤销进度时应保持停用，核实后重新签发。

系统版支持[停服时导出和比对入站核对值](../../deployment/README.md#离线核对入站授权)。启用中的账本先验证实例绑定的授权头、密文、到期状态和发布结果，再对账本密文摘要与授权头密文摘要的拼接计算 SHA-256。可重建的到期索引不参与摘要，存在时必须与账本一致。已封存的账本改为核对安装绑定的回执、封印和回执密文摘要，不重新启用入站。遇到暂存文件或未完成的事务时，命令拒绝出具核对值，不尝试续跑。

核对值只证明文件与管理员独立保存的那次快照一致。任何后续写入都可能改变核对值，包括业务含义相同的重新加密。命令不能对两个不同的版本排序，也不能验证运行引擎中的配置。恢复期间可通过[Linux 进程环境或 Windows 共享机器策略](../../deployment/README.md#恢复期间在两个服务启动前核对)分别要求 Core 和独立到期进程在启动前核对。Core 在装载模块和启动 HTTP 之前检查，到期服务在注册执行器之前检查。也可配置[独立 HTTPS 保管方](../../deployment/README.md#从独立保管方获取最新入站参照)，让两个进程分别读取与原安装身份绑定的最新登记，CLI 使用 `inbound-checkpoint verify-latest`。Linux 使用独立管理员配置的固定 Unix 套接字中继，保持到期进程的网络隔离。Windows 直接连接。服务默认使用系统信任链，也可由管理员在恢复时提供仅限本次请求的专用根证书。两种方式均核验证书名和预先登记的叶证书指纹，要求响应回送本次随机挑战值。任一配置缺失、静态和在线参照混用、来源不可用或本地代次不匹配时拒绝启动。Windows 系统服务拒绝进程恢复变量，只接受所有者和写权限可信的共享机器策略并在核验结束时复读。恢复策略存在期间，保留和清空卸载均拒绝移除到期执行者。[机器策略与卸载预检](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#policy-1039)记录实测边界。未配置任何恢复来源时没有这项额外检查。保管方必须独立保证登记的最新性。[Linux 双进程实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-source-688)和 [Windows 双进程实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-source-689)使用隔离测试保管方。Windows 历史测试使用已下线的服务环境注入，新机器策略的[实测范围](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-windows-1036)另记。独立 Linux 保管方可使用[本地登记工具](../../deployment/README.md#在独立-linux-保管机上登记)，在前值匹配时追加新值，拒绝已登记值回放。[独立 HTTPS 读取端](../../deployment/README.md#使用独立-https-读取端核对登记库)可在恢复窗口中逐次比对另行保管的最新导出摘要，拒绝登记库整体回到不同核对值的旧版本。它无法为从未登记的快照排序，也无法判断登记库与独立摘要同时回退。

[证书删除](RelaxKonOS.CertificateManager.md#在线删除单张证书)会检查系统版入站草稿、当前发布、回滚和待发布配置。停用入站或删除某条凭据仍会保留配置中的证书引用。

快照按同一个时刻判断全部凭据。凭据停用或当前时刻达到到期时间时，快照、订阅下载、管理导出和发布均视其为不可用。当前台账中重复的凭据编号不能显示为已应用。已发布授权还要核对当前凭据值和授权入站范围。平台清空直接检查受保护的入站台账、预备文件和授权头，独立到期服务在线也不能据此跳过阻断。

到期撤权共用 [ProxyExpiryHandoff](../../RelaxKonOS.Server/ProxyServer/ProxyExpiryHandoff.cs)。每份加密台账在首次实际撤权时分配任务号。Core 和独立服务均可扫描，只有持有发布锁、结清上一笔事务且仍需撤权的执行者能领取。更换执行者时调用通用交接协调器，任务标记为强制执行，不接受暂停。当前与上一笔的执行者及 Helper 操作号同候选一次写入，回读完整台账一致后才下发。普通管理发布和空闲轮询不换手。

领取记录只证明已进入发布流程。收到成功响应并核对配置摘要，或用原操作回执完成恢复后，结案结果与清除待发布候选一同写入。Helper 回复丢失时，另一端按原操作号、原配置与候选摘要核实，不能直接重新发布。接回原事务时保留原执行者，不新增领取。若新到期发生在候选落盘后、调用 Helper 前，撤回候选时一并恢复原领取记录。索引丢失可重建，索引本身不证明授权或执行权。监护服务、计时器和操作系统账号不会因本次交接改变。

桌面端的管理请求绑定打开窗口时的登录会话和服务地址。客户端禁止自动跳转，拒绝最终请求地址与原地址不一致的响应，读取响应内容后再次检查当前会话。

手动启动和重启需要受保护的发布记录，先清理失效授权，再在网络检查及 Helper 状态查询后核对配置摘要与授权有效期。停止服务无需等待到期发布。下载订阅和管理导出在 Helper 确认运行摘要后再次校验到期时间及入站授权。应用、回滚和到期清理都在写入待发布记录前及写入后、调用 Helper 前核对候选凭据。持有发布锁的写入方若发现候选已过期，且尚未发出调用，就撤回本次待发布记录。发出调用后仍按原事务回执恢复，不能假定调用失败。

授权目录中的 `proxy-server.head` 使用宿主密钥环和保留的安装实例 ID 保护，记录最近提交的密文摘要，独立于状态目录中的 `proxy-server.protected` 与到期索引。写入先同步暂存文件，再更新授权记录，最后替换主文件。中断后只接受匹配授权记录的主文件或暂存文件。旧状态、缺少授权记录或缺少密钥时不能导出或使用原凭据。不把授权目录随业务文件回退，整机同步回滚不在此保护范围内。Linux 系统版卸载器在[清空前](../../deployment/README.md)分别检查平台数据内的代理状态和外部授权目录。即使状态目录已空，单独遗留的授权头、临时授权头或停服候选也会阻止平台清空。

命中到期时间到运行时重载完成之间存在调度与执行延迟。密钥、审计或 Helper 不可用时无法保证立即断开连接。当前系统版卸载仍会移除该执行器，存在受管 sing-box 服务注册时必须先解决依赖。Windows 到期服务使用 LocalService 和独立服务 SID，安装器向该 SID 授予两个 inbound 子目录及专用审计目录的修改权；专用管道另用随机密钥，仅接受状态、原发布回执和结构化应用请求，不接收管理管道密钥或 JWT。Core 仍会检查到期，两者共用发布锁。到期发布替换 sing-box 进程会关闭已到期存量连接，但不保证其他授权的存量连接无损继续（Linux 与 Windows 系统版独立到期实机验收见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)）。

组件中心通过安装操作号回查 sing-box 回执。Linux 套接字与 Windows 管道均允许 SingBoxRuntimeQuery 使用已执行的原操作号读取台账；执行、恢复与关闭恢复命令仍受通信层防重放保护。Ubuntu 私有 systemd 环境已验证安装、更新、修复、回退、保留数据重装、清空卸载及传输阶段取消，Windows 管道尚未复测。

桌面组件中心的 sing-box 运行时读取绑定读取许可修订，冻结计划确认与提权重试绑定管理许可修订。等待确认期间撤权再授权，原确认失效。已受理事务仍由宿主处理。

组件中心读取 sing-box 时使用 SingBoxComponentObservation。读取已有归档状态前检查路径和权限，缺失时只返回本次观察，不生成安装 ID、台账或锁文件。观察结果不能作为安装凭据。显式计划继续由原运行时服务取得实际安装身份和修订。

> 对象边界（2026-11-03）：凭据到期调度器每轮临时解析执行服务并释放作用域，入站管理服务不再注册为单例；共享状态锁、原发布/补偿及到期策略保持原权威。Proxy 仍常驻，Core 持久调度交接与代码回收尚未实现，验证证据见[模块边界 §13](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

> 组件中心入口调整（2026-10-24，Linux 系统版已验收，Windows 待验收）：桌面 sing-box 生命周期、版本目录与领域恢复入口已迁入[组件中心](../platform/RelaxKonOS.ComponentCenter.Design.md)，由 CC-03 追踪；代理服务端保留业务配置、发布、服务启停、配置回滚及管理跳转。Android 页面保持其应用内实现。下文领域事务记录仍有效，不能将桌面入口迁移等同于新增平台验收。
>
> 入口收口（2026-10-29）：应用内不再有“组件中心”按钮；依赖只在“设置”页的共享“组件依赖”区显示（组件名、`GET /components/sing-box/state` 的宿主实测状态、前往组件中心）。进入应用时由通用启动门禁检查 sing-box：缺失时提示并可跳转组件中心，待恢复/执行中提示“任务与恢复”，平台不提供视为无需组件，已安装但服务停止仍可打开业务控制台。sing-box 的安装、更新、修复、回退与卸载继续只由组件中心运行时页和其台账执行。

> 状态：首版实现与待验收设计；已实现范围见 §13，真实平台验收尚未完成。
> 模块归属（2026-10-28）：`/api/v1.0/proxy-server/*`、`ProxyServerService` 与凭据过期循环由 `relaxkonos.proxy` 提供（能力 `server.proxy-server`，仍受 System Mode 限制）。`SingBoxRuntimeService`、`ProxyServerStore`、`ProxyServerRuntimeAuthorizationProvider` 留在 Core：组件中心、安装域与任务编排直接驱动 sing-box 的安装、对账与恢复，禁用本界面不会让这些路径失去服务。
> 应用名称：代理服务端 / Proxy Server
> 应用 ID：`relaxkonos.proxy-server`（拟定）
> 首选内核：sing-box；管理端：Avalonia；服务端：RelaxKonOS.Server。
> 目标宿主：Windows / Windows Server、Linux；能力按实际发行版、架构和服务管理方式开放。
> 上游资料核对日期：2026-10-17。

> 生命周期补齐：安装、卸载、版本选择、发布源管理和跨版本升级按 [受管运行时统一规范](../platform/RelaxKonOS.ManagedRuntimes.Design.md) 的 MR-02 追踪，并已取代下文编译期唯一版本清单的长期设计约束：受管归档安装开放 `1.13.0 ≤ v < 1.15.0` 的稳定版（能力 `sing-box-v1`），编译期固定清单仍是默认下载与状态兜底。当前实现边界以 §13 为准。
> 宿主及接线进展（2026-10-18）：新增固定 systemd 宿主、实际配置凭据证明、进程 socket inode 监听核对、Helper 固定生命周期组合、Server 新鲜发布授权和每操作认证通道。固定配置路径与生命周期已共锁，启动前再次核对授权，完整冻结记录不得伪造制品布局或验证证据。安装操作台账/API 和实际阶段进度已接通，支持目标绑定的启动恢复；受管活动修订上的已发布配置发布、启停、开机启动与配置回滚已接通，归档安装的卸载（保留或删除数据）与客户端版本计划页也已接通；公共目录只对 `sing-box-v1` 范围（1.13.0 ≤ v < 1.15.0 稳定版）标为可安装。Debian 检查的范围和数字见[事务证据](../platform/RelaxKonOS.ManagedRuntimes.Transactions.md#linux-固定宿主与进程证明)，systemd 测试程序不构成 sing-box 跨版本或协议验收。
> MR-01/MR-02 进度（2026-10-18）：公共契约、可信目录、制品准备、持久事务、两平台固定服务宿主、实际生命周期、当前授权、配置共锁与 UI 均已接入；Debian 13 x64 常规 614 项通过，另有真实 1.13.21/1.14.3 的 24 项跨版本与 VLESS/REALITY 互通验收。Windows SCM 端到端与其他协议互通矩阵仍未验收，详见 [事务组件](../platform/RelaxKonOS.ManagedRuntimes.Transactions.md)。

> 原生探测依据：[上游 1.14.3 的 version 输出](https://github.com/SagerNet/sing-box/blob/v1.14.3/cmd/sing-box/cmd_version.go)。REALITY 服务端要求 `with_utls`，Hysteria2 要求 `with_quic`，分别由 [REALITY 实现](https://github.com/SagerNet/sing-box/blob/v1.14.3/common/tls/reality_server.go) 和 [QUIC 注册实现](https://github.com/SagerNet/sing-box/blob/v1.14.3/include/quic.go) 的构建门禁核对。Helper 仍须执行目标二进制的原生 check；标签不是配置生效或协议互通的替代证据。常规测试覆盖解析器及可信子进程边界，真实归档验证见下一项，不扩大版本/平台验收范围。
> 原生归档接入进展：`SingBoxArchiveAdapter` 以固定摘要的 Windows x64 1.14.3 通过 12 项真实归档检查，包含程序 version、REALITY 密钥生成及配置 check、同版本修复和授权中断恢复；这些测试的服务仍是测试宿主。Windows 宿主另有实际 PID 表检查，但未操作 SCM。Linux 宿主已补充受控测试程序的 systemd 验证（见上）；生产生命周期/授权提供者及配置共锁已接通，跨版本与协议验收改由 [真实 sing-box 验收](../platform/RelaxKonOS.ManagedRuntimes.Transactions.md#真实-sing-box-跨版本与协议验收) 提供（1.13.21/1.14.3、VLESS/REALITY 双向互通、回退与卸载）。

## 1. 产品定位与边界

让管理员在 RelaxKonOS 中部署代理服务、创建独立连接凭据，并把连接配置交给手机或电脑上的代理客户端。

```text
管理员 → RelaxKonOS 客户端 → Server → 受管 sing-box 服务
手机 / 电脑代理客户端 ── VLESS / Hysteria2 等 ──→ sing-box → 目标网络
```

本应用是主机全局内置管理应用，在应用启动器中以独立入口出现。安装内置管理应用不等于自动下载内核或开放公网端口；首次进入显示运行时未安装状态。

| 现有功能 | 与本应用的关系 |
| --- | --- |
| [代理管理器](RelaxKonOS.ProxyManager.Design.md) | Mihomo 管理宿主出站、订阅、策略组和 TUN；保留原入口和职责 |
| [Squid 网关](../proxy/squid.md) | HTTP 代理网关及其访问控制继续独立管理 |
| 宿主出站代理 | 控制 Server 下载等请求；不自动成为本应用的流量出口 |
| 防火墙、证书、安装操作、审计 | 复用既有模块，通过受约束接口协作 |

独立建立 ProxyServer 业务边界，不把服务端用户、入站和订阅发布塞进现有出站 `IProxyEngine`。仅提取确实通用的安装验证、操作台账与服务控制基础设施。首版只实现 sing-box，暂不添加无实现的多内核切换界面。

本设计不包含手机本地 VPN/TUN、设备自动连接、商业计费、集群调度、任意原生 JSON 编辑、透明代理或自动接管外部 sing-box。Android 只提供已连接服务器上的管理与导出（发布、回滚、运行时、凭据、导出、订阅）；Android 专属交互与支持范围由 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/README.md) 单独维护，见 [代理服务端](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md)。

## 2. 协议与运行时能力

首版目标协议如下。此表定义实施范围，不能直接作为运行时能力响应；每种组合必须在受信任版本和目标平台上验证后开放。

| 协议预设 | 监听传输 | 必需配置 | 首版导出目标 |
| --- | --- | --- | --- |
| VLESS + REALITY + Vision | TCP | 用户 UUID、REALITY 密钥、short ID、握手目标及服务器名称 | VLESS URI、sing-box JSON、Mihomo YAML |
| VLESS + TLS | TCP；可选择 WebSocket | 用户 UUID、证书引用、服务器名称；WS 路径 | VLESS URI、sing-box JSON、Mihomo YAML |
| Trojan + TLS | TCP | 每凭据独立密码、证书引用、服务器名称 | Trojan URI、sing-box JSON、Mihomo YAML |
| Hysteria2 + TLS | UDP / QUIC | 每凭据独立密码、证书引用、服务器名称 | Hysteria2 URI、sing-box JSON、Mihomo YAML |

Vision 不与 WebSocket 组合。REALITY 的私钥仅留在服务端，导出只包含公钥；REALITY 握手目标与对外连接地址分别保存。Hysteria2 的密码按所选客户端格式编码，不能假定不同实现的认证字段完全相同。

TUIC、AnyTLS、Shadowsocks 等为后续独立扩展项，初版不显示可保存但无法运行的表单；XHTTP 及 Xray 专属新扩展不宣称兼容。添加协议时同时补充校验、生成器、客户端导出和互通验证。

运行时能力包括内核版本、构建特性、已验证协议组合、统计支持、平台安装与服务控制支持。统计属于可选能力：上游 V2Ray API 并非默认构建包含，不能仅根据版本号推断可用；缺失时允许代理服务工作，统计显示“不支持”。

内核只选 Server 维护的受信任稳定版本清单，清单固定平台、架构、下载源、摘要和已验证特性。预发布版不作为默认选项。升级按选中版本重新生成和校验当前配置，不维护旧格式解析器、兼容路由或双格式配置。

## 3. 应用页面与主要交互

桌面使用现有内置应用、MVVM、工作区及模态编辑器基础设施，界面文本接入现有多语言与主题系统。主页面展示状态、列表和操作入口；入站、使用者、凭据、订阅基地址、订阅格式与运行时版本选择在独立可滚动弹窗中编辑。关闭保留本地草稿，不自动保存或发布；确认与提权作为编辑弹窗的子模态打开，提交中禁止关闭编辑弹窗。

| 页面 | 内容与操作 |
| --- | --- |
| 概览 | 服务健康、内核版本、当前配置修订、启用入站数、统计可用性、最近失败；安装或创建入站引导 |
| 入站服务 | 协议、监听地址、TCP/UDP 端口、对外地址、启用状态；创建、编辑、停用、删除及发布 |
| 访问凭据 | 名称、所属用户、授权入站、到期时间、状态；生成、轮换、停用及撤销 |
| 连接与订阅 | 选择凭据和客户端格式；显示兼容性、生成二维码、下载配置、签发或撤销订阅 |
| 流量与日志 | 有能力时显示时间范围与采样新鲜度；日志分页、筛选、脱敏；不支持或断联单独展示 |
| 运行时与诊断 | 安装、升级、启动、停止、重启、开机启动、配置验证、回滚和恢复 |

桌面入站、使用者、凭据与订阅基地址弹窗关闭后在当前应用窗口内按表单和记录保留输入，重开时恢复。关闭弹窗后其他请求继续使用原值。放弃修改须确认，取消确认保留当前编辑。手动改回原值不产生草稿。原记录发生变化时显示冲突并禁用编辑，放弃旧草稿后可编辑最新内容。退出应用或会话失效后不跨会话恢复。

桌面凭据编辑器独立记录所属用户。切换用户列表不改变正在编辑的凭据，原所属用户缺失时须显式选择。勾选或撤下入站授权计入未保存修改。名称为空、授权为空、原授权入站缺失、混用不同凭据类型或到期时间无法解析时，编辑器显示原因并禁用保存，保存命令也会在发送前核对。

首次创建流程：选择协议 → 填写监听与对外地址 → 配置 TLS 或 REALITY → 创建或选择访问凭据 → 预览脱敏差异与端口影响 → 校验 → 发布 → 查看本机健康 → 导出客户端配置。

监听地址与对外地址不可混用：`0.0.0.0`、`::` 不能成为分享链接地址。公网域名或 IP 由管理员明确填写，不根据请求 Host 自动推导。端口冲突提示已有监听者；TCP 与 UDP 分别检测，允许同一数字的不同传输端口。

保存草稿不会改变运行服务。发布前展示受影响入站、连接中断风险、凭据撤销效果及待执行的防火墙变更。停用凭据只有在发布并确认运行时生效后显示“已停用”；发布失败显示“待生效”，不能给出已撤销的成功提示。

未安装、已停止、启动中、运行中、降级、故障、恢复待处理分别呈现；API 无法连接不能显示为零流量或空连接。轮询离开页面即停止，操作 ID 可在安装操作或本应用恢复查看。

## 4. 数据模型与状态

所有记录绑定当前受管主机；客户端切换服务器必须切换缓存域。首版每主机一个受管 sing-box 实例，支持多个入站。

| 领域对象 | 关键字段及规则 |
| --- | --- |
| `ProxyServerRuntime` | 安装版本、受管路径、平台能力、观测状态、运行世代、失败问题码 |
| `ProxyServerInbound` | ID、名称、协议预设、监听地址与端口、对外地址与端口、TLS/REALITY 引用、启用状态、修订 |
| `ProxyServerPrincipal` | 代理使用者 ID、显示名、可选 RelaxKonOS 用户关联；不是操作系统账号 |
| `ProxyServerCredential` | ID、principal ID、入站授权集合、凭据类型、secret 引用、启用状态、UTC 到期时间 |
| `ProxyServerSubscription` | ID、credential ID、允许导出格式、token 哈希、有效期、撤销状态；一个 token 只代表一份凭据授权 |
| `ProxyServerConfiguration` | desired/published/applied 修订、配置摘要、运行世代、事务状态、上一个可恢复版本 |
| `ProxyServerTrafficSample` | 运行世代、采样区间、对象 ID、上下行增量、质量及最后成功时间 |

同一使用者可拥有多个设备凭据。UUID、密码和内核统计用户名不使用显示名或邮箱，内部使用稳定且唯一的标识。首版多入站共享凭据仅允许相同认证类型；密码或 UUID 在不同协议间不隐式转换。

数据库存结构化业务对象与秘密引用，秘密通过现有受保护存储加密。密码需可供内核与授权导出使用，不能只保存不可逆哈希；订阅 bearer token 则只存哈希。删除凭据同步撤销其全部订阅。

`desired` 表示已保存草稿，`published` 表示事务发布到受管配置，`applied` 表示当前运行世代已确认加载。进程存活不足以证明 applied；首版由固定受管配置启动并完成健康检查确认，无法确认时保持未知。手工磁盘改动标记漂移并阻止覆盖，需管理员明确重新发布受管配置。

## 5. Server、Helper 与运行时

拟定目录为 `RelaxKonOS.Server/ProxyServer/`、`Shared/RelaxKonOS.Protocol/ProxyServer/`、`Client/RelaxKonOS.Client/Apps/ProxyServer/`。领域服务负责配置、凭据、导出、统计和事务，平台适配器负责固定服务管理。

Linux 使用独立 systemd unit `relaxkonos-sing-box.service` 和专用低权限服务账号。Windows 使用独立 SCM 服务 `RelaxKonOS.SingBox`，通过现有受信任服务宿主运行内核，不能假设普通 CLI 二进制原生支持 SCM。平台不能满足服务宿主约束时返回能力不支持。

Server 不执行用户输入的命令、参数或任意二进制。Helper 仅支持固定的安装、配置校验、原子发布、服务动作和清理操作；在提升权限端再次验证受管路径、版本摘要、所有权、参数和配置。不能通过原生 JSON 注入任意文件读取、脚本、控制端口或服务管理动作。

运行目录、配置目录、证书副本与状态目录使用专属所有权标记和 ACL，与 Mihomo/Squid 隔离。低端口需要的权限由平台适配器最小化授予；默认建议使用未占用的高端口。配置、备份、证书私钥和内核诊断均限制访问并设保留上限。

控制与统计接口只绑定回环地址，且与宿主不受信任进程隔离；如某接口缺少认证，必须采用受限本地 IPC 或宿主访问控制，不能认为回环本身足以保护用户流量数据。做不到时关闭该接口并降级能力。客户端只调用 Server 结构化 API。

外部实例只检测，不修改、不停止。安装、升级使用临时目录、归档路径校验、大小限制和摘要验证。卸载默认保留数据并说明独立服务的处理结果；删除数据先停止实例，再按所有权删除本模块文件和防火墙规则，不清理其他组件。

## 6. 配置发布、失败补偿与撤销

每主机安装、发布、凭据轮换与服务动作共用串行锁，写操作使用修订比较和幂等键。流程如下：

1. 校验权限、预期修订、运行时能力、端口、证书有效性及引用完整性。
2. 从结构化对象生成完整候选 JSON，临时文件使用与正式配置相同的访问限制；日志和普通预览仅使用脱敏投影。
3. 用选中且受验证的二进制执行固定 `sing-box check` 校验；命令超时、有界捕获输出并脱敏。
4. 写持久化事务标记及受保护的上一版本，按管理员选择准备本应用拥有的防火墙规则。
5. 原子替换配置。首版运行中的配置变更统一受控重启；不承诺无损热更新或动态用户 API。
6. 核对运行世代、服务状态、预期 TCP/UDP 监听及可执行的协议探测，确认 applied 后提交事务和收紧旧规则。
7. 失败恢复上一版本、原服务状态和本次自有规则，记录具体补偿结果；恢复失败进入 recovery-required，阻止后续普通写操作。

服务原本停止时，发布只更新 published，不能自行启动或标记 applied。启动时重新校验并完成健康检查。健康检查区分配置检查、本机监听、协议认证和外部可达性；未执行外部探测时不显示“公网可用”。

重启会中断已有连接，界面发布预览必须说明。单用户撤销若发布失败，尝试恢复旧配置意味着该凭据仍可能有效：操作显示撤销失败并告警；提供明确的“停止整个代理服务”紧急操作，由管理员决定是否影响其他用户。禁止自动把失败撤销包装为成功。

Server 重启后扫描未完成事务并核对实际运行态；幂等重放返回原操作，不重复轮换密码或生成 token。备份恢复需要保留服务账号的数据保护密钥，无法解密时阻止启动并给出可操作错误，不静默重建凭据。

## 7. 证书、防火墙和路由

TLS 复用现有证书模块的证书 ID，Server 验证域名、有效期、私钥及算法兼容性；Helper 将所需材料发布到专属受保护路径。证书更新触发校验和受控应用，失败显示仍在使用的证书版本。首版不再内置另一套 ACME 申请流程。

REALITY 使用独立密钥对和 short ID；其握手目标必须通过地址与端口策略校验，并限制配置探测的 SSRF 风险，默认禁止回环、链路本地、云元数据和管理网络目标。

防火墙默认不自动开放。发布预览可选择创建本应用所有权范围内的入站规则，指定接口、来源 CIDR、TCP/UDP 与端口；规则失败时发布不能报告网络配置完成。云安全组、上游 NAT 和域名解析只做提示及显式探测，不宣称自动配置。

首版只支持代理流量直接出站，默认阻止访问回环、链路本地、私有网络及宿主管理地址；规则同时覆盖域名解析后的地址、IPv4 和 IPv6，不能仅匹配请求中的 IP 字面量。管理员可显式添加最小范围目的网络例外，敏感管理端点仍须受保护。

禁止自动继承 Server 的 HTTP_PROXY、Mihomo 策略或 Docker 代理配置。若宿主启用了 Mihomo TUN，必须验证 sing-box 出站进程或专属账号的绕过机制，防止被透明代理截获；无法确认时阻止并行启用并提示处理冲突。服务端首版不修改宿主默认路由或 DNS。

## 8. 连接导出与订阅发布

导出由 Server 根据已应用配置、有效凭据及明确的客户端能力生成。完整 sing-box JSON 和 Mihomo YAML 必须包含必要的出站、选择与路由结构，不能把单个 outbound/proxy 片段标成可直接运行的配置。

UI 先选择目标：VLESS/Trojan/Hysteria2 分享 URI、sing-box 配置、Mihomo 配置；兼容检查不通过返回具体字段和原因，不静默丢弃 TLS、REALITY、flow 或传输参数。不提供“任何客户端通用”的含糊格式。二维码编码分享 URI；内容过长时改为配置下载，不自动上传第三方短链接服务。

普通列表不返回 UUID、密码、token 或完整链接。导出需要独立权限，响应 `Cache-Control: no-store`，界面显式展示、复制或下载；二维码与敏感弹窗关闭后清理临时状态。导出的凭据本身具有连接权限，不能当作普通诊断附件。

订阅使用高熵随机 bearer token（至少 256 位），可单独轮换、到期或撤销。原始 token 只在签发响应返回，丢失后重签。公开读取端点仅有这一种鉴权用途，不复用管理 API 登录；使用 HTTPS、限流和统一失败响应，边缘与 Server 日志都屏蔽 token 路径，禁止第三方分析和缓存。

订阅每次读取只导出 applied 修订中该凭据被授权的入站，并即时核对当前数据库中的停用、撤销与到期状态；未应用、到期、停用、撤销或服务故障时不发布看似有效的新节点。订阅撤销只阻止继续下载，已下载的节点仍能连接；彻底撤销必须同时撤销代理凭据并应用到内核。轮换代理凭据后旧客户端需重新获取配置。

订阅发布基址由管理员配置并校验为 HTTPS，不信任客户端 Host 或任意 Forwarded 头。订阅格式采用显式路由参数，禁止按 User-Agent 猜测格式或维护旧格式回退。

## 9. 统计、到期与配额边界

能提供 V2Ray 统计的受信任构建按稳定内部用户名采集入站、出站及用户流量。是否能可靠归因到所选协议必须通过互通验证；不满足时只显示可验证的总量，不编造逐用户统计。Clash API 不等于设备识别或用户配额接口。

累计统计使用运行世代和单写采集器，持久化高水位与增量；读取计数器不清零，重启或回退造成的计数下降开启新世代，不产生负流量。采样失败显示 stale/unavailable，无法覆盖的时段标记数据缺口。上传/下载以代理使用者视角定义，并以验证流量校准方向。

首版流量仅用于观测，不支持硬流量配额、计费、设备数限制或精确同时在线人数；密码共享和连接数都不能可靠表示设备数。日志默认不记录完整访问目标或载荷。

到期支持 UTC 时间、后台定时检查、启动时补查及到期触发配置发布。由于首版通过受控重启移除过期用户，到期不是内核逐请求鉴权的精确截止点；界面显示“到期待应用 / 已应用 / 失败”，并记录延迟。管理服务停止期间不能保证准时撤销；有严格截止需求时当前设计不宣称支持。

## 10. API 与权限草案

以下均为拟定新契约，实施时在 Shared Protocol 建立唯一 DTO 与路由常量，并同步 Server、客户端、测试和文档。不得增加旧接口别名或兼容解析。

前缀：`/api/v1.0/proxy-server`。主机能力标识拟定为 `proxyServer`，应用入口根据服务器能力和权限开放。读权限复用现有 observer、变更复用 controller 的授权流程；秘密导出另行定义细粒度 policy，不能因可读状态就获得秘密。

| 方法与相对路由 | 契约用途 |
| --- | --- |
| `GET /capabilities`、`GET /status` | 平台、协议、构建特性与观测状态 |
| `GET /runtime/releases`、`POST /runtime/install`、`POST /runtime/upgrade` | 受信任版本选择与安装操作 |
| `POST /runtime/actions/{action}` | 固定枚举 start/stop/restart/enable/disable |
| `POST /runtime/uninstall` | 固定版本运行时卸载。`keepData` 仅控制 Helper 的运行时文件，保留入站业务账本 |
| `GET /configuration`、`PUT /configuration` | 无秘密结构化草稿及 expectedRevision |
| `POST /configuration/validate`、`POST /configuration/apply` | 校验与事务发布 |
| `POST /configuration/rollback`、`POST /recovery` | 已知版本回滚和未完成事务恢复 |
| `GET /principals`、`POST /principals`、`PUT /principals/{id}`、`DELETE /principals/{id}` | 代理使用者；仍有凭据引用时拒绝删除 |
| `GET /credentials`、`POST /credentials`、`PUT /credentials/{id}`、`DELETE /credentials/{id}` | 凭据元数据、创建、授权、到期与撤销 |
| `POST /credentials/{id}/rotate` | 轮换并触发受控发布 |
| `POST /credentials/{id}/export` | 单次授权获取敏感连接配置 |
| `GET /subscriptions`、`POST /subscriptions`、`DELETE /subscriptions/{id}` | 无 token 列表、签发与撤销 |

代理用户和凭据在线删除共用 `DeleteProxyServerRecord` 请求体。删除代理用户时先确认显示名称、ID 和关联账户。服务端在发布锁内复核唯一的代理用户、名称、账户关联和凭据归属。若仍有任何凭据（包括已禁用项）则返回 `proxy_server.principal_has_credentials`。重名不影响按 ID 定位，重复 ID 或修订不符返回 `proxy_server.principal_changed`。删除仅移除这条归属记录，关联账户保留。

单条凭据在线删除要求先读取当前元数据。桌面端与 [Android](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md) 显示名称、ID 和将立即撤销的未撤销订阅数 `subscriptionsToRevoke`。删除请求体必须是 `{"confirmed":true,"expectedRevision":"…"}`，原样回传 `removalRevision`（64 位大写十六进制，ID 不唯一时为空且禁止删除）。缺失确认、格式错误或多余字段返回 400。幂等指纹包含目标和确认内容。

执行时在发布锁内重新核对当前进程签发的校验值，覆盖凭据及密值、使用者、授权入站、关联订阅和当前、回滚及待发布版本中的该凭据。轮换、签发订阅或重启后须刷新再确认，过时请求以 `proxy_server.credential_changed` 失败。成功仅删除草稿凭据并撤销其订阅。已发布配置仍须另外发布变更，保留回滚材料。这一操作不授权平台卸载时清除整份账本。

#### 空入站账本的处置

桌面端在同一空账本上分别提供“移除空入站账本”和“授权卸载时移除空账本”。后者显示配置修订、保留回执数和计划号，授权码默认隐藏。检查主机和权限后再交接，关闭窗口时清空显示并尝试撤销。服务已停止或撤销请求失败时显示结果不确定，需要核对原计划回执。[第 520 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-retirement-handoff-520)已核验 Windows 系统版桌面交接及保留重装。[第 521 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retirement-handoff-521)补验了 Linux 系统版桌面交接和两种系统版的 [Android](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md) 模拟器交接。

两种系统版在保留平台数据卸载时也可以选择空账本。先申请卸载专用评审，核对修订与保留的回执数，再单独确认授权。签发后仍可撤销，且不会立即处置账本。它与其余入站记录共用一个授权位置。停服时 Core 重新核对控制权、会话、文件代次和队列，封存加密回执及校验摘要。第 6 阶段只在原账本、授权头、到期索引及两个候选文件仍匹配时提交。卸载器没有密钥环。持久化处置意图后进程中断，由重启后的服务继续核对并完成原计划。重装后可使用原计划号查询结果。见[第 519 轮两种系统版实机](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retirement-uninstall-519)。

系统版控制端通过[评审、确认和回执接口](../architecture/RelaxKonOS.Protocol.md#入站代理凭据管理)独立处置已清空的账本。确认前检查当前修订和保留的回执数量。原账号在同一工作区可以按计划 ID 核实结果，保留数据重装后仍可查。重新写入业务数据后，幂等记录回到活动账本，原处置回执不再提供。桌面版 1.0.9 在首次加载后取得管理权限时立即更新按钮的可见性与可用性。在入站列表为空、无关联业务记录、订阅基址和未保存的编辑时提供“移除空入站账本”。提交响应丢失时只按原计划号查回执，不自动重复提交。[第 508 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retirement-508)已验两种系统版的接口、保留重装防重放及最终清空。[第 510 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retirement-clients-510)复验两种系统版上的桌面和 Android 模拟器确认流程。

[存储层](../../RelaxKonOS.Server/ProxyServer/ProxyServerStore.Retirement.cs)仅接受无入站、代理用户、凭据、订阅、密钥和订阅基址的账本。当前、回滚或待发布配置、缺少结案结果或交接信息不完整的到期接管记录、未完成的操作、未知字段、未决交接或无法核对的到期索引都会阻止处置。要先按业务对象逐项清理，不能用此操作清除一组仍在使用的记录。

处置在发布锁内重新验证账本、授权头和到期索引的文件身份与摘要。持久化 `proxy-server.protected.retiring` 后，按到期索引、账本、授权头的顺序移除原文件。重启只能继续已确认的同一组文件，发现替换或异常残留时停止。最终仅保留安装实例绑定的加密 `proxy-server.receipts` 和单独目录的摘要文件 `proxy-server.receipts.seal`。Linux 将摘要放在平台数据下的 `proxy/config`，不会在外部授权目录保留有效授权头。回执不含业务配置、密钥和访问令牌。它保留原操作和签发幂等记录，并把配置修订加一。最近一次已结案的到期任务保留任务号、当前和前次执行者与操作号以及结案结果。该记录不会触发到期执行，重新写入时不能丢弃或更改。见[第 512 轮本地测试](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retirement-expiry-512)、[第 513 轮 Linux 系统版到期与重启](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#expiry-rejoin-513)和[第 515 轮 Windows 系统版到期结案与重启](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-expiry-rejoin-515)。队列发布的已提交、已补偿和已拒绝结果按原操作号一起保存，不重复计入回执数。结果缺少对应操作、状态未知或仍在进行时拒绝处置。重新启用账本时必须保留原结果。[第 511 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#retirement-outcomes-511)在本地存储测试中验证这三种结果。[第 514 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#runtime-retirement-514)在 Linux 系统版验证独立到期、固定版本运行时保留与删除文件、逐项移除和重装后重放已提交的发布。[第 516 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-runtime-retirement-516)在 Windows 系统版复验两种文件选项、逐项移除和重装重放。

保留平台数据卸载后，再次写入必须继承全部回执和新的修订下限，新账本提交后才清理回执文件。平台清空的离线预检只核对配对、格式标识、文件身份和摘要，不加载密钥。单独残留的文件、摘要不一致和处置中的文件仍阻止清空。须随安装身份及密钥环保留这两个回执文件，不能依靠同时回退整套文件后的本地副本判断新旧。[中断恢复测试](../../Tests/ProxyServer/InboundRetirementChecks.cs)和[离线预检测试](../../Tests/Server/RelaxKonOS.Server.Tests/ProxyPurgeChecks.cs)覆盖此边界。

#### 停服后的单条入站草稿交接

加密账本支持单独移除已禁用的入站草稿。必须没有凭据引用，包括禁用或过期的凭据，也不能出现在当前发布、回滚或未决发布中。评审绑定草稿 ID、配置修订、完整配置及该草稿的 REALITY 密钥。重复 ID、重复密钥、密钥被其他入站共用或关联不明时拒绝交接。提交只移除该草稿及独占的密钥，配置修订递增，其他草稿、订阅基地址、凭据、用户和证书均保留。不会发布到引擎。存储层覆盖见[加密交接测试](../../Tests/ProxyServer/InboundCredentialTransitionChecks.cs)。系统版控制端可通过[草稿交接接口](../architecture/RelaxKonOS.Protocol.md#入站代理凭据管理)评审和签发一次性授权，在保留平台数据的第 6 阶段使用。凭据、代理用户、订阅和草稿共用一个授权位置。重装后按计划 ID 查询草稿回执。桌面应用 1.0.7 在入站列表选择已保存的停用草稿后，可点击“卸载时删除入站草稿”。须核对配置修订、证书 ID 及专属密钥删除提示。草稿仍有引用时先处理引用，再刷新页面。[第 505 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-draft-505)已验两种系统版的桌面和 Android 模拟器卸载交接、证书引用解除及重装回执。[第 507 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#online-draft-507)另验在线保存完整入站列表时移除一条无引用草稿，修订过期或试图移除仍被凭据引用的草稿均不改变配置。

#### 单条已撤销入站订阅的移除

加密账本支持逐条删除已撤销的订阅。当前服务进程用临时密钥绑定整条记录的修订。删除在发布锁内复核明确确认、撤销状态、目标唯一性、令牌摘要无重复、没有待处理发布以及当前修订一致。删除仅移除该订阅记录，保留凭据、其他订阅和原签发回执。相同签发键的重试不能生成新链接。过期但未撤销的记录仍须先撤销。存储层测试见 [ProxyServer](../../Tests/ProxyServer/Program.cs)。桌面端代理服务端 1.0.5 选择已撤销的订阅后，核对订阅 ID 和凭据 ID，再确认删除。切换选择后需重新确认。服务端通过[订阅移除接口](../architecture/RelaxKonOS.Protocol.md)受理操作，按操作号查询结果。删除会释放一条订阅名额，签发回执仍计入操作限额。

系统版控制端还可通过[卸载接口](../architecture/RelaxKonOS.Protocol.md#入站代理凭据管理)评审订阅及其凭据，明确确认后向保留数据的卸载器交接。第 6 阶段只处理 `proxy.inbound-subscriptions.<订阅ID>`，复核加密账本与评审时一致。重装后按原账号、工作区和计划查询订阅回执。每次只能交接一个入站目标。桌面端代理服务端 1.0.6 和 [Android](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md) 在订阅列表提供“卸载时删除订阅”。对照订阅 ID、凭据 ID 和计划签发授权，关闭窗口时尝试撤销未使用的授权。[第 503 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-subscription-503)已验两种系统版的在线删除和保留数据卸载。[第 504 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-subscription-504)已验原生桌面和 Android 模拟器分别交接给两种系统版。

#### 停服后的单条代理用户交接

加密存储层已支持只移除一个无凭据的代理用户。单元测试覆盖改名、变更关联账户、已禁用凭据引用、重复 ID、发布未决和跨类型同 ID，提交后复核同 ID 的凭据及其他记录仍在。系统版控制端通过[代理用户接口](../architecture/RelaxKonOS.Protocol.md#入站代理凭据管理)评审并明确确认。评审绑定名称、关联账户、当前会话、对象和期限，执行时复核无凭据引用。卸载器在第 6 阶段按 `proxy.principals.<代理用户ID>` 移除该条记录。凭据与代理用户共用一个授权位置，后签发的授权使先前授权失效。两类回执只能经对应接口查询。[两种系统版的离线预检](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-498)拒绝共用回执表上的额外触发器和其他表指向它的外键。关联的系统账户、其他记录和代理引擎均保留。桌面安装清单要求代理服务端应用 1.0.4 或以上。桌面端在代理用户编辑区选择“卸载时删除代理用户”，核对名称、ID、关联账户和计划，按需显示授权码。变更选中项、退出或失去权限后关闭显示并尝试撤销。桌面专项已验证账户不一致、取消、切换选择和撤销。[Android](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md) 已接入代理用户交接。[第 496 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-496)已验两种系统版的在线接口、卸载和两轮重装。[第 497 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-497)已验桌面端和 Android 模拟器分别向 Linux、Windows 系统版交接，重装后所选代理用户已移除，原使用者和两条凭据仍保留。

#### 停服后的单条入站凭据交接

存储层只允许选择已禁用、ID 和密值唯一、没有未撤销订阅且未出现在当前或回滚发布版本中的一条凭据。存在发布中事务或未决代理操作时拒绝。其余使用者、凭据、已撤销订阅、发布材料及幂等回执保留。

服务端在发布锁内核对在线确认值，为新账本和授权头分别加密，内存中保留候选内容。停服封存时重验原文件身份和摘要，在各自目录生成 `.uninstall` 文件。卸载执行方只核对原文件和获准的两个候选摘要，无需读取服务密钥。先将候选账本移入暂存位置，最后一次核对授权后替换授权头并提升账本。此时中断可沿用受保护账本的暂存恢复路径。到期索引按新摘要重建。尚未提交的候选文件没有生效权限，下次写账本会清掉它们。第 6 阶段协调器仅接受保留数据的系统版计划。凭据交接每次选择一条 `proxy.inbound.<凭据ID>`，同一账本的新授权覆盖之前的授权。控制工作区、会话或原文件失效时阻止交接。成功后在消费授权的同一 SQLite 事务写入账号和工作区限定的回执。授权头替换后若未能确认完成则报告 `inbound_removal_uncertain`，须核对实际账本及回执。[交接 API](../architecture/RelaxKonOS.Protocol.md#入站代理凭据管理)以当前控制会话签发最长五分钟的评审，确认后传给[系统版卸载器](../../deployment/README.md)。关闭尚未交接的授权窗口应主动撤销授权。[Linux 系统版](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-490)和 [Windows 系统版](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-491)已验禁用草稿、保留卸载和原身份重装。桌面端在凭据列表选择一条已禁用、未应用且没有未撤销订阅的凭据，点击“卸载时删除凭据”。确认对象、凭据 ID 和计划后，按需显示一次性授权码并保持窗口打开。窗口显示期间核对当前连接、控制权、权限、选中项和期限。主动关闭时尝试撤销，若停服后无法确认撤销状态，应核对卸载回执。桌面专项测试覆盖取消、选中项变化、计划不匹配和撤销。[Android](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md) 已接入卸载授权。桌面与 Android 已通过 [Linux 系统版交接和回执检查](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-492)。[Windows 系统版](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-493)也已通过双端交接、重装与回执检查。两端均使用禁用草稿，Android 采用只读模拟器。

已实施的受管运行时契约与上表不同，按 [受管运行时规范](../platform/RelaxKonOS.ManagedRuntimes.Design.md) 收敛为两组固定路由：`/api/v1.0/managed-runtimes`（`sources`、`sources/{sourceId}/catalog`、`sources/{sourceId}/refresh`、`sing-box/installation`、`sing-box/plan`，以及待恢复事务的 `sing-box/recovery`、`sing-box/recovery/retry`、`sing-box/recovery/stop`、`sing-box/recovery/close`）与既有安装台账 `/api/v1.0/installations/SingBox/{kind}`（`Install`/`Upgrade`/`Repair`/`Rollback`/`Uninstall`）。卸载没有独立的 `/runtime/uninstall` 路由，而是台账的 `Uninstall` 操作；请求只带冻结计划与导出回执操作 ID，不带 URL、可执行路径或原生参数。恢复入口只作用于已存在的失败事务：重试不重新准备、紧急停止不读凭据、关账只在补偿失败且实测服务未运行时成立，详见 [人工恢复入口](../platform/RelaxKonOS.ManagedRuntimes.Transactions.md#人工恢复入口)。取消下载不新增路由，走台账 `/api/v1.0/installations/{operationId}/cancel`：只有主机把当前阶段报为可取消时台账才接受请求，主事务在切换点之前自行中止并把台账落成 Cancelled，界面随之按“已取消”收尾，详见 [下载取消](../platform/RelaxKonOS.ManagedRuntimes.Transactions.md#下载取消)。
| `GET /traffic`、`GET /logs`、`GET /operations/{id}` | 有界分页观测与持久化操作查询 |

公开订阅读取路由拟定为 `GET /api/v1.0/proxy-subscriptions/{token}/{format}`，与管理权限和数据投影隔离。入站增删改由配置草稿统一处理；凭据变更发布前也必须验证其绑定入站存在及协议兼容。

异步变更返回 202、operation ID 和 Location；校验及一次性导出可同步返回。所有有副作用 POST/PUT/DELETE 要求幂等键；创建秘密的重复请求返回原资源和操作元数据，不再次暴露秘密，丢失时走显式轮换。过期幂等键返回冲突而非隐式重复执行。修订冲突返回 409；数据校验返回字段级问题；权限失败与能力不支持分开表达。

订阅签发同步返回 201，并要求 `Idempotency-Key`；同键同请求重放返回原订阅元数据，`token` 为空字符串、`urls` 为空数组，不重复签发或披露秘密。订阅撤销与其他异步变更一致返回 202，客户端按操作 ID 查询结果。

拟定问题码前缀 `proxy_server.*`，至少覆盖 runtime_unavailable、feature_unsupported、config_invalid、revision_conflict、port_in_use、certificate_invalid、credential_apply_failed、export_unsupported、statistics_unavailable、network_conflict、recovery_required。审计仅保存操作者、对象 ID、动作、修订、操作 ID 与结果，不存原生配置、链接或秘密。

## 11. 实施顺序与验收要求

首版分层已落地（见 §13 实施状态），以下是按依赖排序的交付顺序与仍需在真实主机上补齐的验收项：

1. Shared Protocol、独立应用注册、权限及能力发现；受管运行时安装和固定服务宿主。
2. VLESS + REALITY + Vision、结构化配置、凭据、发布补偿和桌面创建流程；打通第一台真实客户端。
3. TLS 证书集成、VLESS TLS/WS、Trojan、Hysteria2，以及逐种格式导出与互通。
4. HTTPS 订阅、轮换撤销、到期调度、可选统计、诊断和卸载恢复。

交付前必须验证：

- Windows SCM 和受支持 Linux systemd 上的安装、启动、重启、开机启动、升级失败回滚及保留数据重装。
- 每种开放协议的生成配置通过目标二进制校验；Android v2rayNG、桌面 v2rayN 及 sing-box 图形客户端按具体版本建立支持矩阵，Apple 客户端另测；不以名称相同代替互通证据。
- TCP/UDP、IPv4/IPv6、端口冲突、Nginx 443 共存、证书过期、DNS 失败、宿主 Mihomo TUN 冲突及外部不可达的状态表达。
- 并发编辑、幂等重放、Server 崩溃、Helper 失联、发布或补偿中断后可恢复；失败不能误报 applied。
- observer 不能读取秘密，越权用户不能导出他人配置；订阅不能访问其他凭据，token 不出现在日志、审计、异常或普通 DTO。
- 停用、到期、删除和轮换真正影响内核连接；撤销失败保持失败状态，紧急停止确实停止代理服务。
- 统计重启、采样缺口和缺失构建特性不伪造数据；保留数据与删除数据只影响本应用拥有的资源。

## 12. 上游依据

上游文档可能包含比选定稳定版更新的字段。实现必须以受信任清单中的确切版本、构建特性与实测结果为准。

- [sing-box 发布记录](https://github.com/SagerNet/sing-box/releases)
- [入站类型](https://sing-box.sagernet.org/configuration/inbound/)
- [VLESS 入站与 Vision](https://sing-box.sagernet.org/configuration/inbound/vless/)
- [TLS 与 REALITY](https://sing-box.sagernet.org/configuration/shared/tls/)
- [Hysteria2 入站与认证兼容性](https://sing-box.sagernet.org/configuration/inbound/hysteria2/)
- [V2Ray API 与构建要求](https://sing-box.sagernet.org/configuration/experimental/v2ray-api/)
- [Clash API](https://sing-box.sagernet.org/configuration/experimental/clash-api/)

## 13. 实施状态

能力标识 `server.proxy-server`，应用 ID `relaxkonos.proxy-server`，路由前缀 `/api/v1.0/proxy-server`，公开订阅前缀 `/api/v1.0/proxy-subscriptions/{token}/{format}`。以下按层记录已实现内容与边界，未列出的条目视为未实现。

| 层 | 已实现 | 边界 |
| --- | --- | --- |
| Shared Protocol | `ProxyServerRoutes`、结构化 DTO、`ProxyServerPresets` 闭集（五预设、UDP/证书/UUID-密码形状）、`SingBoxConfiguration` 的校验、渲染与脱敏投影 | 无 TUIC/AnyTLS/Shadowsocks，无原生 JSON 入口 |
| Server | 草稿/发布/上一版三段修订、`ProxyServerStore` 受保护状态文件、事务发布与回滚、恢复、到期回收、幂等受理记录、订阅签发与匿名读取 | `/traffic`、`/logs` 未实现，能力响应中统计与日志恒为不支持 |
| 特权 Helper | 固定操作：安装/升级/卸载、配置校验、原子发布、服务动作、REALITY 密钥生成 | 不接受任意参数或原生配置 |
| 桌面端 | 概览、入站服务（含编辑器）、访问凭据、连接与订阅、校验；发布/回滚/恢复/运行时/卸载；三格式导出与订阅签发 | 统计与流量页按能力隐藏，操作结果留在状态栏与校验面板 |
| Android | 概览、入站服务（只读）、访问凭据、连接与导出、订阅、记录；操作按 ID 恢复 | 不编辑入站定义、不生成二维码、不签发证书 |

安全不变量由 `Tests/ProxyServer`（服务层：修订冲突、幂等重放与冲突、凭据形状约束、订阅 token 只存哈希、匿名读取与撤销、发布前拒绝导出、到期不夹带草稿、回滚单步、脱敏投影与受保护状态文件）与 Android `ProxyServerRepositoryTest`、`OperationCenterTest` 覆盖。真机验收项（Windows SCM / Linux systemd 安装与升级回滚、端口与防火墙共存、各协议互通矩阵、崩溃与断联恢复）仍需在目标主机执行。

受限联网的 Linux/Windows 宿主可由管理员在 Helper 的固定受保护运行目录放置 `runtime.archive`。安装仍验证当前平台固定版本清单中的大小限制、SHA-256、归档条目和原生版本；缓存不提供自定义下载源或二进制路径。在线下载的四分钟总期限覆盖响应正文。删除运行时文件时同时删除该缓存。两种选项都保留已保存的配置、修订、凭据、密钥、订阅、到期交接记录和防重放回执。只有 Helper 确认运行时已移除才解除当前与回滚发布引用。

2026-10-17 的 Linux systemd、REALITY/Vision 实际连接、轮换/停用/到期、端口冲突补偿及原生配置检查结果见 [验收记录](RelaxKonOS.ProxyServer.Design.md)。该记录单独列出未验收的平台与协议组合，不扩大运行时已验证协议清单。

2026-10-18 起桌面端「运行时」页直接读取签名目录：每个版本分别显示来源可信度、目标支持、配置能力与验证证据，阻止原因就地显示；安装/更新/修复/回退先向宿主申请冻结计划再写入安装台账，卸载分「保留数据」「删除数据」两种确认语义。刷新失败保留上次目录并提示失败，待恢复状态下不提供变更操作。UI 本身不提交 URL、可执行路径或原生参数，也不因目录出现新版本就开放安装。同一页另有「宿主环境」面板，直接展示主机实测的平台、服务宿主、可用空间、受管目录与 IPv6 状态；计划被前置条件拒绝时按条列出未满足项与两侧数值，而不是只显示一个错误码。事务与检查数字见[事务证据](../platform/RelaxKonOS.ManagedRuntimes.Transactions.md)，依赖判定规则见[宿主依赖预检](../platform/RelaxKonOS.ManagedRuntimes.Transactions.md#宿主依赖预检)。

2026-10-24 桌面运行时生命周期入口已集中到组件中心，代理服务端保留业务配置与服务控制。组件中心的 sing-box 版本/卸载草稿已支持客户端重启后恢复，按服务器和用户隔离；恢复不执行宿主请求，预览仍校验实际安装身份、精确版本及当前来源并重新请求冻结计划审批。存储失败会提示并保留当前进程内的选择。实施与测试边界见[组件中心设计](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面草稿跨进程恢复2026-10-24)。

2026-10-24 组件中心支持重新打开后观察已有 sing-box 安装台账任务，展示宿主阶段进度和当前可取消能力。按原 operationId 与 SingBox 服务身份校验，重新观察不发起安装或恢复；关闭窗口只停止本地刷新。取消请求后的最终结果及待恢复状态仍由宿主决定。检查和未验收项见[组件中心设计](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面已有任务重新观察2026-10-24)。

组件中心所需 TaskPlan 只读规划基础已加入：sing-box 安装身份/修订与可信目录核对可产生 no-op 或冲突，并进入确定性摘要。此实现当前仅供内部规划专项，未接入代理服务端或组件中心执行入口，不扩大现有版本、平台或授权范围。详见[TO-01 实施记录](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-01-内部只读核心2026-10-24)。

2026-10-24 桌面组件中心可通过生产只读 TaskPlan 预览核对 sing-box 安装身份/状态修订及当前缓存来源目录。该入口支持读权限观察者，结果在生命周期刷新或会话切换后失效；目录未加载会明确显示未检查。核对不刷新来源、不请求变更计划、不提权或安装，运行时变更继续使用领域冻结计划审批。生产边界与桌面验证见[TO-01 生产接入](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-01-生产只读预览与桌面状态核对2026-10-24)。

2026-10-24 组件中心只读核对使用的 TaskPlan 已接入服务端持久计划和独立有效性记录。保存失败时桌面提示计划配额或存储故障；计划保存、失效和按用户隔离读取不会提交 sing-box 安装台账或取得提权。此项不改变运行时支持范围或已有领域审批流程。证据见[持久冻结计划与有效性](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-01-持久冻结计划与有效性2026-10-24)。

2026-10-24 sing-box 生命周期已加入组件中心 TaskPlan 服务端规划适配（仅提案）：安装、更新、同版本修复、受管保留版本回退及保留/删除数据卸载均冻结明确领域选择与完整制品，查询/领域计划/再次查询核对已发布配置漂移。规划 API 受 controller、sing-box 安装限制和宿主能力约束；不创建提权 grant 或提交安装台账。与安装台账共用唯一 ResourceKeys。桌面当前生命周期执行仍走原有领域冻结计划确认；TaskPlan 审批/TaskRun/Executor 尚未接入。验证与未完成项见[生命周期规划记录](../platform/RelaxKonOS.TaskOrchestration.Design.md#sing-box-生命周期变更规划2026-10-24)。

2026-10-24 组件中心 TaskPlan 的内部审批与 Queued Run 已有耐久身份绑定和单次消费基础，规划审批记录仅允许 sing-box 的明确能力/目标与当前实现修订。同一事务记录审批消费、run 身份和稳定步骤键；没有实际派发、Helper 授权或安装台账提交，生产 `/approve`/`/run` 尚未开放。此阶段不改变代理服务端当前领域审批流程。验证与剩余工作见[内部审批/run 记录](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02to-03-内部审批与-queued-run-原子分配2026-10-24)。

2026-10-24 TaskPlan 内部审批新增实时策略读取与令牌/controller 租约有效期约束，宿主管理员认证结果提供 canonical UID/SID。此基础尚未组合成可调用的 TaskPlan 审批/执行流程，不改变 sing-box 领域生命周期或真实宿主验收结论。验证及剩余工作见[实时审批策略证据](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02-实时审批策略证据2026-10-24)。
2026-10-25 组件中心 TaskPlan 的内部审批已组合实时策略、新鲜管理员认证和冻结领域计划复核；磁盘可用空间变化仍须满足原要求，配置、制品和状态漂移拒绝。仅内部持久审批，无生命周期派发，未改变 sing-box 已有领域审批或真实主机验收结论。见[审批组合记录](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02-审批组合与冻结计划复核2026-10-25)。
2026-10-25 桌面组件中心新增 sing-box 草稿的 TaskPlan 冻结预览，保留草稿并展示数据影响，未调用生命周期派发。现有领域确认流程继续存在，统一任务审批/执行尚待接入。客户端 170 项和三语言 × 明暗布局通过，详见[桌面冻结预览](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面修改型冻结预览2026-10-25)。真实安装、跨版本与协议验收范围保持原记录。
2026-10-25 sing-box TaskPlan 内部派发 journal 将冻结计划绑定到稳定安装键与精确请求摘要，领域台账支持按原键只读找回操作；未调用安装或 Helper，也未接入后台协调器。新增 25 项检查、任务专项共 233 项通过。此阶段不改变真实主机生命周期或协议验收范围，见[派发持久基础](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02-派发意图与领域身份绑定2026-10-25)。
2026-10-25 sing-box TaskPlan 内部只读对账服务可按原键及 operationId 查询领域结果，并交叉核对宿主回执与实际目标。未知结果记 NeedsRecovery，不自动重新执行或恢复。结果持久化与协调夹具新增 24 项、任务专项共 257 项通过；未改变真实安装/协议验收结论。见[任务结果对账](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02-只读结果对账与终态证据2026-10-25)。
2026-10-25 sing-box 运行时增加任务专用执行入口和短期回调授权桥，要求精确 operationId/冻结请求，任务权限与当前已发布凭据/证书授权共同成立；普通领域调用不获得 TaskPlan 权限。逐步授权新增 18 项、任务专项共 281 项通过，包括真实本地 callback 管道撤权拒绝。该入口尚未接到 TaskPlan 工作线程或调度器，没有执行真实生命周期动作，见[阶段授权记录](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02-逐阶段授权与运行时回调桥2026-10-25)。
2026-10-25 sing-box 安装工作线程支持任务专用授权上下文并调用 `ExecuteTaskAsync`，内部派发服务从冻结计划构造请求并复核实时策略。安装台账持久记录 taskOwner，防止普通执行/恢复接管任务。真实协调器/台账加受控领域夹具新增 9 项、任务专项共 290 项通过，未执行真实安装；生产路由与统一桌面执行尚待接入。见[显式步骤派发](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02-显式步骤派发与安装工作线程2026-10-25)。
2026-10-25 sing-box TaskPlan 可在内部显式推进时先重新核对只读步骤并持久记 NoOp，再允许依赖该步骤的变更派发与结果对账；未知结果不重新执行。推进新增 16 项、任务专项共 306 项通过，变更执行使用受控夹具，未改变真实主机验收结论。见[依赖推进基础](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02-只读-noop-与按依赖推进2026-10-25)。
2026-10-25 sing-box TaskPlan 内部取消先保存请求并停止后续派发，再按原任务归属向安装领域投递；不可取消阶段继续等待，任务终态取原回执及实际结果，不把晚到取消覆盖为成功操作的取消。任务专项共 324 项通过（领域执行/取消为受控夹具，未执行实际 Helper 取消验收）。详见[持久取消与投递](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02to-03-持久取消与领域投递2026-10-25)。
2026-10-25 TaskPlan 未受理取消新增安装 admission gate 关闭屏障，防止查询缺失与迟到受理竞态导致取消后创建任务；已受理原操作不被误关。任务专项共 334 项通过（关闭 8 项、工作线程 17 项），执行仍为受控夹具，未扩大真实主机验收范围。见[未受理取消关闭](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02-未受理取消的关闭屏障2026-10-25)。
2026-10-25 sing-box TaskPlan 的审批/排队/推进/历史/取消 HTTP 已接入 Server，所有派发仍走原安装台账、冻结请求和逐阶段任务授权，不生成通用 elevation grant。新增 HTTP 36 项、任务专项共 370 项通过（回环 API + 受控身份/领域适配），未执行真实安装。桌面统一流程与人工恢复仍待接入，见[执行接口记录](../platform/RelaxKonOS.TaskOrchestration.Design.md#to-02to-03-任务执行-http-接入2026-10-25)。
2026-10-25 桌面 sing-box 任务执行客户端已具备严格审批/启动/读取/刷新/推进/取消传输及响应核对，客户端专项 217 项通过（新增 47 项，受控传输）。尚未接到组件中心可见审批/运行界面或关闭重开流程，没有实际生命周期执行。见[桌面执行客户端](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面任务执行客户端2026-10-25)。

2026-10-25 桌面组件中心现已接入统一 TaskPlan 确认、审批、启动、任务状态/取消和持久引用重开。重开只读观察，明确继续后推进；撤销读取/管理权限会撤下推进意图，恢复权限不自动执行。客户端安装专项 246 项通过（受控执行客户端），桌面构建通过；任务专用人工恢复与真实宿主闭环仍待验收，不扩大已有版本或平台验证范围。详见[桌面统一执行与重开边界](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面统一执行与重开权限边界2026-10-25)。

2026-10-25 组件中心 sing-box 任务新增显式恢复结果核对：按原任务归属、operationId、宿主回执与实际安装/配置事实追加持久证据，可核实 Interrupted 后已经发生的结果；不调用领域补偿或重新安装。客户端安装专项 264 项、中英日 × 明暗布局通过。任务专用新鲜恢复授权/补偿协调及真实宿主验收仍待完成，见[桌面恢复核对](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面显式恢复结果核对2026-10-25)。

2026-10-25 桌面 sing-box 人工恢复集中在组件中心：读取原事务详情后显式确认补偿重试、紧急停止或关账，按需重新认证，展示服务状态和恢复请求回执。撤权或切换任务后不接受旧响应；操作响应仍需重新核对任务结果，不能视为成功或继续执行。真实宿主恢复闭环仍待验收。详见[桌面恢复验证](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面人工恢复门禁与回执展示2026-10-25)。

2026-10-25 组件中心任务结果可显式读取服务器保存的原始与恢复核对证据，展示原操作、安装身份、实测版本和宿主回执；查询不刷新宿主或执行恢复。数据保留意图与逐资源证明继续区分，真实宿主验收边界不变，见[历史证据读取](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面历史宿主证据读取2026-10-25)。

2026-10-25 桌面组件中心补充窗口存续期间的本地权限/角色/传输绑定同步，复用 sing-box 运行时在读取/管理门禁、取消和恢复确认/凭据后复核当前权限。撤权清除继续意图，恢复权限不自动执行；服务端授权边界不变，见[桌面权限同步](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面窗口存续期间的权限同步2026-10-25)。

2026-10-25 桌面组件中心生产宿主验收入口已准备，使用同一生产 ViewModel/TaskPlan 客户端执行七步 sing-box 生命周期、持久引用重开与宿主事实核对；工具编译和门禁通过，尚未执行本次真实宿主验收。仅允许无既有业务数据的专用宿主，见[验收要求](../../Tests/Client/RelaxKonOS.Installation.Tests/ComponentCenter.HostAcceptance.md)。

2026-10-25 桌面组件中心的 sing-box 更新列表新增新鲜目录与实测版本门禁。刷新失败、目录过期或安装观察未知时不展示缓存更新候选，也不显示已确认无更新；未安装和外部安装明确说明仅受管安装支持检查。发布源详情仍保留缓存和失败原因，实际变更继续由宿主规划授权，见[更新状态可信度](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面更新状态可信度2026-10-25)。本轮取回测试机既有的 87 项生命周期记录，但缺少仓库提交身份，不作为当前工作树实机验收，见[历史证据范围](../platform/RelaxKonOS.ComponentCenter.Design.md#测试机既有证据核对2026-10-25)。

2026-10-25 当前构建现已通过桌面 TaskPlan 到真实 Helper 的七步 Linux sing-box 生命周期 87 项（1.13.21/1.14.3），Server 重启后的新进程桌面只读复核 28 项通过，来源禁用后也可重开历史任务。最终无安装/配置身份/保留修订/待恢复，测试来源已禁用；源码与实际程序集摘要留证。新增可复现签名来源生成器与阻止生命周期写请求的观察工具，默认客户端回归 381 项通过。故障补偿、执行中断、取消及 Windows 仍待实际验收，见[当前构建证据](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面当前构建真实宿主闭环2026-10-25)。

2026-10-25 桌面组件中心修复取消时后台绑定操作造成的修订竞争：复核原任务/权限后仅读取一次新状态、至多重试一次，撤权后恢复不复活旧意图，迟到响应不覆盖新选择。客户端回归 410 项通过；专用 Debian 13 x64 的排队取消和真实 sing-box 归档传输中取消通过 27 项，核对同操作 Cancelled 回执与无安装/数据/待恢复。晚到取消、执行中断和补偿仍待实测，见[取消范围与证据](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面取消修订竞态与真实传输取消2026-10-25)。

### 组件中心成功提交证据（2026-10-25）

sing-box 成功归档操作保存不可变原操作提交证明；查询指定成功操作时重新检查受管文件摘要、原生版本、自有服务、配置身份与精确状态修订。缺失证明不补写，较晚操作和文件漂移不能复用旧证明判定恢复成功。首次安装和删除数据卸载分别记录提交后的配置摘要或缺失状态。证明规则见[受管运行时](../platform/RelaxKonOS.ManagedRuntimes.Design.md#原操作成功提交证据2026-10-25)，桌面在组件中心任务历史展示证明与缺失原因。实际执行中断和补偿故障仍待实机验收。

当前提交证明构建的桌面 TaskPlan 七步实机验收 94 项与 Server 重启后只读复核 28 项通过；最终 Absent、无配置/待恢复，测试来源禁用，证据见[组件中心](../platform/RelaxKonOS.ComponentCenter.Design.md#桌面原操作成功提交证据2026-10-25)。此结果不包含真正执行中断和补偿故障。

## 桌面 Linux APT 入口（2026-10-30，MR-02）

组件中心 Linux sing-box 入口使用服务器已有 APT 源及明确包名 `sing-box`，不自动增加源；无候选包时提示。安装/更新/保留数据卸载进入统一台账，既有受管归档和外部安装不自动接管。代理领域的归档发布、配置能力和现有验收记录仍只对应原路径；新增 APT 包与配置发布、原生服务配合及真实跨版本/恢复验收待完成，MR-02 不关闭。详见[组件实施进度](../platform/RelaxKonOS.ComponentCenter.Design.md)。

## 2026-11-03 常驻到期责任与后台 scope

Core 唯一到期 worker 每轮独立 scope 使用 `ProxyServerPublicationService`，只依赖 protected store、Helper 与模式；不持有管理 facade、引擎注册表或证书加载图。管理共用同一 store gate、pending 及候选/前态摘要证明，保留发布响应丢失后的对账和补偿。HTTP 排队受理使用 store-only `ProxyServerOperationQueue` 保存原操作者/幂等回执，后台独立 scope 才解析 facade，并完成审计和异步清理后确认终态；幂等重放不构造第二份管理图。Core 到期责任跨管理禁用保留，未知 published state 阻止不安全禁用。Proxy 仍 resident，未证明代码卸载或原生服务进程中断联合验收，详见[Server 边界设计 §19](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

2026-11-04：入站排队操作经共用 `ProxyOperationStore` 取得 coordinator 后台工作租约，直到业务、审计、异步 scope 清理与终态确认完成；清理/落盘失败隔离原 owner。Core 到期及 protected publication 恢复仍按原 gate 和摘要证明执行，管理租约不代替其常驻责任。Proxy 继续 resident；详见[边界设计 §20](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

授权到期由 Core 的唯一 worker 从原加密状态读取截止时间及待恢复标志。未到期且没有待恢复发布时不会构造发布执行器。待恢复和失效凭据仍由原发布协调路径处理。

既有 Linux 测试机的专属 sing-box 验证了 VLESS/TLS 授权到期前可转发、到期后新连接被拒绝、其他授权持续可用。夹具在实际配置切换后丢弃回执，原加密台账复开并恢复且只应用一次。验收范围见边界设计 §51。

专属实例实测确认，切换时既有连接会中断。未到期授权可重新连接，已到期授权的新连接被拒绝。正式 Helper 的同一行为待实机核实。

sing-box 到期扫描可使用与原加密台账摘要绑定的受保护索引。索引不可用时，原台账仍决定授权到期和待确认发布，原发布执行者继续承担恢复责任。

到期调度的加密索引失效时，扫描按原加密台账判断并尝试重建索引。索引写入失败时，原台账仍决定待处理发布和授权到期。Windows Release 专项已验证该路径。

Linux Release 同批次通过持久索引恢复专项和隔离 sing-box 到期实机验收。实际流量验证过期凭据拒绝、保留凭据重连，以及响应丢失后的发布去重。见边界设计 MB-04 到期索引记录。

Linux 隔离验收已覆盖 sing-box 到期发布进程在配置应用后、收到响应前退出。重新打开原加密台账后，从实际配置摘要确认待处理候选，未再次应用配置。见边界设计 MB-04 跨进程恢复记录。

Helper 发布配置时会核对原运行状态。原先运行的 sing-box 若启动后退出，发布失败并尝试恢复旧配置和运行状态。Windows Release 事务回归已覆盖此路径。

上述发布补偿也已通过 Linux 实机复测。专属 sing-box 候选进程开始监听后退出，生产 Helper 恢复旧配置和旧运行状态。测试使用专属进程控制，生产 systemd 和跨进程 Helper IPC 仍待联合验收。

配置发布的停止步骤失败时，Helper 用独立暂存文件补偿，核对旧配置摘要、服务注册、启动策略和运行状态后才确认恢复。Linux 隔离进程验收覆盖了该路径。

专属 sing-box 发布和补偿已通过 Linux Unix socket 传输与 peer UID 验收。测试宿主在同一进程运行 socket 两端，使用隔离 sing-box 进程。独立 Helper 进程联合恢复仍待实机验收。

专属 Helper socket 已通过独立客户端进程复测。发布和补偿跨进程调用通过，客户端在途退出后的原台账恢复仍待联合验收。

专属 Helper 已验证提交后、响应前客户端退出。新连接读取同一持久配置结果，Helper 台账版本和 sing-box 启动次数均只增加一次。Server 原发布台账与该 IPC 故障的联合验收仍开放。

Linux 已联合验证原 Server 加密发布台账和 Helper Unix socket。授权到期候选经 Helper 提交后，客户端在响应前退出。恢复从原候选和 Helper 摘要确认已生效结果，未重复启动 sing-box。

到期发布中断后，新调度进程已在 Linux 隔离验收中从原台账重建缺失索引，通过 Helper 确认已应用候选。恢复没有再次启动 sing-box。

授权到期索引路径存在符号链接时，调度回到原加密台账判断待处理发布，保留链接目标。Linux 隔离回归已验证此行为。

入站队列的原提交和同键回执均在响应执行期间持有独立 Proxy 租约。Windows Release 已验证同键不会再构造业务执行图。

Linux Release 入站队列回归已验证真实客户端断线。响应任务退出前保留租约，后续同键仍返回原 operationId，业务执行图只构造一次。

Linux 隔离实测已覆盖 Proxy 管理模块停用后授权到期。Core 继续执行到期撤销，过期凭据被拒绝，保留凭据可重连，丢失响应后的恢复未再次应用配置。

授权到期发布尚未确认时，Proxy 停用启动门禁继续阻塞。隔离 Linux 实测在原候选按运行时摘要确认后允许启动，配置只应用一次。

停用启动时，门禁使用 Helper 的状态摘要确认原待处理候选并写回原台账。若摘要无法证明候选已应用，启动仍会被拒绝并保留原待处理记录。隔离 Linux 实测覆盖这两条路径，配置只应用一次。

Linux 隔离实测已将停用启动门禁接到 Helper Unix socket。原到期客户端在提交后中断，新进程在 Helper 不可达时保留候选，恢复连接后确认候选且未重发 apply。模块清单诊断保持只读。

Linux 完整 Server 启动实测覆盖两条路径。Helper 不可达时，Server 在监听前退出并保留候选。恢复连接后，以同一台账启动并返回健康响应，Helper 未收到第二次 apply。测试使用专属 sing-box 及私有运行环境。

完整 Server 停用 Proxy 管理模块后，Core 到期 worker 已实测接续处理启动之后的下一条到期授权。Helper 和 sing-box 对每条到期各提交一次配置，原候选确认过程未重复发布。实测覆盖运行时配置切换，后续授权的真实认证流量仍待联合验证。

完整 Server 的 Core 到期接续已通过真实 VLESS TLS 流量验证。管理模块停用后，有效授权仍可转发。到期发布关闭原连接，过期授权被拒绝，长期有效授权可重新连接并继续转发。运行时使用生产生成的配置，测试上游地址仅配置在隔离网络中。

完整 Server 的启动恢复与后续授权到期现已在 Linux 非 root 身份下通过真实 TLS 流量验收。Helper 按实际 UID 接受授权调用，拥有 socket 组访问权但未列入白名单的 UID 被拒绝。测试仅调整专属临时目录和私有状态目录的权限。

Linux 实测使用独立生产 Helper、非 root 完整 Server 和私有 systemd 管理的专属 sing-box。Helper 进程中断期间，sing-box 保持原 PID 并继续转发认证流量。完整 Server 在 Helper 不可达时保留原候选并拒绝启动，重启 Helper 后确认候选并继续处理后续到期。两个到期发布各执行一次。测试清理后，宿主 sing-box 和系统代理状态通过前后核验。

Linux 私有 systemd 的联合验收同时启用系统代理。独立 Helper 中断期间，专属 Mihomo 继续转发。非 root Server 重启后，Core 修正私有代理环境中的竞争值并继续处理入站授权到期，原发布没有重放。测试清理恢复原代理环境，宿主代理文件和恢复记录通过前后核验。

同一 Linux 隔离宿主已联合验证 TUN 恢复、系统代理与授权到期。Helper 中断期间保留 TUN 标记，非 root 完整 Server 重启后由 Core 移除设备并恢复原路由规则。Mihomo 继续转发，入站原候选按台账确认，后续到期各自提交一次。

Linux 系统版独立到期服务在 Core 停止期间通过非 root 工作进程与正式 Helper 切换受管 sing-box，撤销到期授权并关闭旧连接，重启 Core 后受管修订、进程号与原回执不变（实测边界见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#65-版独立到期服务与真实-helper)）。

到期发布的候选落盘后，原任务继续接收 Helper 响应并提交终态。Core 停机等待原任务及异步作用域清理。原受保护台账和到期索引继续承载恢复与调度责任。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

入站管理受理对象随请求解析，原发布台账与准入锁由 Core 持有。活跃 Mihomo TUN 下，已实测 sing-box 发布应答丢失后按原 ID 恢复，原发布键与恢复键返回同一终态，两份授权均继续转发。[入站受理与原回执实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

完整非 root Server 已在隔离 Linux 验证 SIGTERM。真实 Helper 撤销到期授权后，Server 停止监听并等待原回执，持久化后正常退出。重启保留原回执及原生修订，过期授权仍被拒绝，保留授权继续转发。见[完整 Server 排空](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Proxy 管理代次故障隔离时，Core 继续撤销到期的入站授权。原生撤销已生效而 Server 尚未确认时中断，重启按原 Helper 回执结案。过期授权仍被拒绝，保留授权和原 Mihomo TUN 均继续真实转发。见[隔离代次的入站到期实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

固定版本 sing-box 每次切换前在受保护目录持久化操作号、候选摘要、上次发布摘要、实际旧文件摘要及原运行状态。首次发布时可能还没有旧文件，保留文件重装后也可能有旧文件却没有上次发布。恢复必须与当前安装状态、文件和原操作匹配，拒绝或补偿后仍须匹配原文件。原操作在途时，显式恢复只能从本次候选或原文件状态还原，遇到其他内容或缺失原备份会停止。补偿后服务保持停止且关闭开机启动，需通过 Server 重新核对授权后启动。没有原操作证据时保留待核验状态。见[第 517 轮 Linux 系统版](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#fixed-publication-517)和[第 518 轮 Windows 系统版](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-fixed-publication-518)。

受管 sing-box 的入站发布按原 Helper 操作 ID 和候选、旧配置摘要恢复。已提交候选按原回执确认。已补偿或明确拒绝还需核实旧配置。单凭旧配置仍存在，恢复会保留原候选并显示待核验。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

存在可核实的在途证据时，显式恢复可以按原 ID 补偿。已核实仍在运行的原配置继续服务。需要还原的服务保持停止并解除开机启动，后续通过正常启动入口重新校验授权。同一原 ID 重试返回原补偿回执。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

管理发布或回滚中断后，若原操作有匹配的入站证据，恢复请求返回原操作 ID。原发布键和恢复键可查询同一回执。已补偿的发布以 `proxy_server.config_apply_failed` 结案，已提交的发布返回成功。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

完整 Server 的生产 PAM 登录、管理队列和生产 Helper 已在 Linux 联合验证原生发布完成后的响应丢失。Server 重启后恢复原操作回执，真实 sing-box 持续服务，保留和新增授权可转发。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 联合验收也覆盖候选已注册、尚未启动时 Server 和 Helper 中断。恢复原配置并结案原发布后，服务保持停止。经认证的正常启动恢复已有授权的转发，未提交的候选授权被拒绝。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Host 停机关闭管理队列准入，并等待已受理任务写入原终态。隔离 Linux 已验证真实 Helper 响应在途时的 SIGTERM，重启后同键返回原成功回执，保留和新增授权继续转发。见[管理队列停机所有权](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Windows Release 的生命周期回归使用符合平台的 `sing-box.exe` 测试制品入口，验证 Helper 拒绝与签名清单不符的归档布局和验证证据。见[受管运行时回归记录](../platform/RelaxKonOS.ManagedRuntimes.Design.md#2026-11-03-proxy-发布恢复所有权收尾)。

隔离 Linux 联合停机中，真实撤销的原回执先完成入站终态，Server 仍等待独立的 TUN 恢复。重启后按原 ID 核对 Helper 回执，过期授权继续被拒绝，保留授权仍可转发。见[Proxy 联合安全责任](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

入站管理读取、原操作查询和原生校验使用当前 Proxy 代次的前台作用域。该代次负责响应与异步清理，原操作台账仍拥有终态。[入站读取与校验实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

导出格式查询、凭据导出及订阅签发使用同一管理代次的前台作用域。签发令牌仅在首次响应交付，同键读回原订阅元数据。匿名下载仍按令牌校验授权和已应用配置。管理代次因清理失败隔离时，已签发的令牌可以继续下载。Server 重启后同键读取原签发元数据，原令牌仍可使用。[导出和签发实测](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

桌面 Proxy Server 使用独立的 `server.proxy-server.read`、`server.proxy-server.manage` 和 `server.proxy-server.export` 授权。外置 SDK 在管理与导出时分别核对对应应用权限和控制设备角色，在会话切换时取消关联的请求。

桌面应用商店提供官方可选包 `relaxkonos.proxy-server`。联合部署检查 `relaxkonos.proxy` 模块及其 `server.proxy-server` 能力，启动时继续检查当前服务器和 sing-box 组件状态。组件中心负责受管运行时安装与修复。
