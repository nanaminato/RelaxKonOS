# RelaxKonOS 内置代理管理器实现规范

桌面组件中心的 Mihomo 运行时与 sing-box 共用授权检查。读取许可变化后重新获取安装事实，管理许可变化后须重新确认冻结计划。客户端许可变化不撤销宿主已受理的事务。

组件中心区分归档发布台账、官方版本指针和系统包。MihomoComponentObservation 不初始化归档状态。官方版本核对不访问控制器、不从订阅内容推测归属。新版本经原安装流程成功激活后，在现有版本指针中同时保留 ExecutableSha256。此摘要用于验证本机文件是否仍与激活时一致，不能代替发布源或包验证。没有摘要或摘要不一致时不自动认领，已有版本目录不能仅凭目录名作为可信安装输入复用。

> 2026-11-03 任务责任门禁：Proxy 禁用检查同时读取活动任务、保留的失败 scope 和持久 operation ledger；损坏/未知执行责任拒绝禁用与新键受理，检查不改台账也不启动任务。原 publication pending 门禁保留；持续安全责任的跨禁用交接仍未完成，Proxy 继续 resident。见[边界设计 §18](../architecture/server-module-evidence/Proxy-Publication.md#18-proxy-任务准入停机与禁用责任门禁2026-11-03mb-04-部分)。

> 2026-11-03：共享设置观察已改为 Core 的 `IProxySettingsReader` / `ProxySettingsReader`，Docker、运行时下载和安装材料选择不再依赖设置管理实现；系统代理对账与 TUN 控制分别由 `MihomoSystemProxyReconciler`、`MihomoTunRuntimeController` 执行，设置 writer 按调用创建；三者继续共用原发布锁，受管写入/对账仍核验当前身份。损坏元数据拒绝回落默认值，首次安装在凭据/发布意图前以 `runtime.settings_drift` 拒绝。Proxy 的 guard、TUN 恢复与授权到期职责未交接，聚合模块仍常驻，未宣称休眠或生产内存收益。接口与共享读取见边界设计 §12；guard 审计见 §14，当前 TUN/writer 引用、恢复/补偿及锁竞争验证见[边界实施记录 §15](../architecture/server-module-evidence/Proxy-Safety.md#15-tun-运行控制与设置写入执行边界2026-11-03mb-04-部分)。

> 2026-11-03 订阅后台边界：排队刷新/激活仅传值，独立 scope 覆盖业务、审计与异步释放，原台账跟踪至终态持久化；Host 停机等待已受理工作，清理/终态确认失败保留恢复责任。发布补偿与权限不变，Proxy 仍 resident；模块工作租约尚未实现，见[边界设计 §17](../architecture/server-module-evidence/Proxy-Subscriptions.md#17-订阅后台任务独立作用域与完整寿命2026-11-03mb-04-部分)。

> 2026-11-03 发布恢复续核：Core worker 每轮临时解析对应发布协调器，完整等待恢复与异步 scope 释放后再重试；profile 持久选择、SQLite 操作标记和原补偿权威不变。安装/人工恢复仍有独立根引用，订阅排队执行尚无模块工作租约，Proxy 保持 resident。详见[边界设计 §16](../architecture/server-module-evidence/Proxy-Publication.md#16-发布恢复临时作用域与-profile-执行图审计2026-11-03mb-04-部分)。

> 2026-11-02：组件中心的 Mihomo 列表、平台/架构与官方归档入口已由[本地 manifest](../platform/RelaxKonOS.ComponentCatalog.Design.md) 声明；GitHub Releases 与制品选择已经过通用注册表，固定仓库与资产身份仍独立核对；安装仍走原代理运行时/发布协调器和安装台账，不由 manifest 执行命令或授信。未新增真实安装、跨版本和恢复验收。

> 文档类型：应用设计与实现规范

> 模块归属（2026-10-28）：本应用的 HTTP 面（`/api/v1.0/proxy*` 与 Squid 网关 `/api/v1.0/gateway-proxy/*`）以及引擎适配、生命周期、订阅下载、TUN 安全、操作/审计台账由 `relaxkonos.proxy` 提供（配置键 `Modules:Proxy:Enabled`，默认启用，能力 `server.proxy`/`server.gateway-proxy`）。mihomo 运行时与发布台账、代理设置、sing-box 运行时留在 Core：安装域、任务编排、组件中心与 Docker 出站代理直接依赖它们，所以禁用模块既不会改变 Docker 构建使用的代理，也不会停止中断发布的恢复。代价是系统代理守卫与代理服务器凭据过期循环随模块停止，停用前请先在界面里关闭系统代理与 TUN。

> 2026-10-27 Windows 安装入口：组件中心直接从 MetaCubeX/mihomo 的 GitHub Releases 提供当前架构的正式版本，可选择服务器/本机下载、本机/服务器文件安装，也可打开官方下载链接自行取得文件。文件安装不要求签名目录注册，原生版本、解压边界和配置检查在后台完成。安装调用已有独立 SCM 宿主，保留配置/控制器凭据，失败进入既有恢复路径；不再把仅 Linux 的签名运行时页面显示给 Windows 用户。Linux 原有签名运行时不变。代码与界面/HTTP 测试通过，尚未实测本次 Windows 真实服务安装、跨版本或 TUN 行为，见[组件实施进度](../platform/RelaxKonOS.ComponentCenter.Progress.md)。
> 模块名称：RelaxKonOS Proxy Manager
> 首选代理核心：Mihomo  
> 主客户端：Avalonia  
> 服务端：.NET 10  
> 目标平台：Windows / Windows Server / Ubuntu / Ubuntu Server  
> 首要运行模式：TUN  
> 状态：代码级能力已实现，发布级平台验证仍有缺口。当前能力与限制见 [实现说明](RelaxKonOS.ProxyManager.Discovery.md)，平台检查见 [跳过测试登记](../testing/RelaxKonOS.ProxyManager.SkippedTests.md)。

---

## 受管运行时公共目录接入进度（MR-03，2026-10-20）

### 2026-10-20：受管下载路由与有界重试（平台层）

受管下载现在只走两种路由：直连，或宿主已保存的下载代理偏好（`ApplyToRuntimeDownloads`）。路由由 Server 解析成 `RuntimeDownloadProxy`，只在取字节的动词（目录刷新、`*RuntimeExecute`）上随操作传给 Helper；Helper 复校验后才连接，路由不进冻结计划、幂等摘要或台账，因此换路由不会作废已受理安装，内核运行时自己的出站代理也不继承该值。偏好启用但不可用返回 `runtime.download_proxy_unavailable`，不静默退回直连；非法值返回 `runtime.download_proxy_invalid`。

传输层故障自动重试 3 次（500 ms→1500 ms 退避，`Retry-After` 封顶 10 s，受 45 s/4 min 总时限约束），每次重试把目标截断回起始偏移；证书不受信任（`runtime.source_tls_invalid`）、地址/重定向拒绝、4xx 与超限一律终态，新增稳定码 `runtime.source_unavailable` 表示“已按上限重试仍不可用”。代理凭据只在 407 挑战后发往代理连接，源站请求仍只带 `User-Agent`；`noProxy` 按主机名边界与端口匹配，命中即直连。

首版按朴素注入在默认 DI 里接到 `MihomoRuntimeService` 上，实测启动即失败：`MihomoRuntimeService → IRuntimeDownloadProxyProvider → IDockerProxyResolver → IProxySettingsService(MihomoSettingsService) → MihomoConfigurationPublicationService → MihomoRuntimeService` 形成构造环。改为在组合根以工厂延迟取得 resolver（路由只在受理操作时读取），并把默认注册检查改成同时注册真实 `DockerProxyResolver`，让该环一旦回归就会在构造期失败。

指定 `192.168.1.7` Debian 13 x64 上，受管运行时常规检查 **1344 项**通过，其中下载专项 **60 项**（真实 CONNECT 代理与真实 HTTPS 源站，见[下载路由与自动重试](../platform/RelaxKonOS.ManagedRuntimes.Transactions.md#下载路由与自动重试)）。测试机已升级为 `0.1.0-dev20261020-mr03e`（system 模式、LAN、自签证书含 `192.168.1.7`、三类文件策略 full、Guardian 与自启开启、`/healthz` 200、LAN `host-operating-system` 200）。成功路径的两条断言需要进程能采纳测试 CA，本机不具备该环境，按 SKIP 记录。

### 2026-10-20：生产 HTTP/独立 Helper 全生命周期与资源包

指定 Debian 13 x64 上通过生产 HTTPS、PAM 提权、Server 安装台账及独立 Helper 进程验证 `v1.19.10 → v1.19.30` 更新、同版本 Repair、回退、保留数据卸载/重装和删除数据卸载。增强验收共 **81 项**，包含每个动作的冻结计划/键、同键重放同一操作、无未确认发布、实测程序/配置身份、首次安装不启动/不开机启动、更新恢复运行、保留数据重装维持配置与凭据身份，以及五次真实 mixed 监听 HTTP 转发。命令与可信来源准备见 [生产 HTTP 验收](../../Tests/ManagedRuntimes/ProductionHttpAcceptance.md)。配置为 DIRECT 基线，不代表 provider/TUN 支持。

真实部署另发现并修复 GEO 资源来源错误：Linux 安装器把 Helper 复制到 `/usr/local/lib/relaxkonos/privileged-helper`，其资源准备此前假定相邻 Server 目录，返回 `runtime.resource_source_missing`。Helper 现在把编译期闭合的五项 GEO 文件打入自身 `Assets/Mihomo/GeoData` 发布载荷，仅从当前组件目录读取并再次校验摘要，不回退探测 Server 路径。正式资源路由实测返回正确活动修订及五个长度/摘要，重复准备身份不变；专项检查 **16 项**，全部托管运行时常规检查 **1274 项**通过。

测试机当前为 `0.1.0-dev20261020-mr03c`，系统模式、三类文件策略 full、原 IP SAN 自签证书保留，Server/Guardian 运行。验收使用管理员显式 inspect/confirm 的本地测试源，精确授权 `192.168.1.7/32:18443`，签名私钥留在准备机；验收完成已以信任修订 2 禁用来源、保留高水位/历史、停止镜像、撤下验收临时 CA 与 TLS 私钥。最终实测 Mihomo 单元不存在、无待恢复事务，不把测试源当作生产官方来源。

Android 完整 Debug APK 和单元/设备测试 Kotlin 源码已编译通过；完整 Gradle 运行时 classpath 迁移到该 Debian 测试机后，**1566 项 JVM 测试**通过。证书握手回调夹具已允许 JDK PKIX 用 null 请求默认签名提供者，仍调用真实证书签名验证；设备界面尚未执行；Android 当前交互与验证规则继续由 Android 文档维护。provider/凭据资源分发、TUN 网络事务及 Windows 端到端仍未完成，不能把 Linux 基线生命周期验收扩大为全部 MR-03 交付。

### 2026-10-20：Android 当前契约与生产通道核验

Android Mihomo 已接入来源/目录、实测安装观察、计划预览、精确冻结计划台账提交与命名恢复；旧 `MihomoInstallationRequest`、包引用与已删除下载路由调用移除。安装 journal 使用计划已有幂等键，未知提交不能被新计划替换。当前 API 的运行时枚举采用 camelCase，与 Server 实际响应一致，不增加双格式解析。Android 专属交互与验证规则见 [功能说明](../../Client/RelaxKonOS.Client.Android/docs/features/Proxy.md) 和 [验证要求](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。

指定 Debian 13 x64 测试机 `192.168.1.7` 已部署 `0.1.0-dev20261020-mr03`（Server/Helper/Guardian 当前源码的 Linux 自包含构建），系统模式，普通/管理员/root 文件策略均为 full，HTTPS 证书包含该 IP 的 SAN；内核 nftables 实测无规则表，旧 iptables 防火墙工具未安装。生产 HTTP 经 PAM 登录及独立 Helper 验证来源、安装/依赖/恢复观察、旧请求拒绝、计划缺源/不存在安装拒绝与恢复提权门禁，共 12 项通过。

此前 Android 增量 Kotlin/Compose 编译及 65 项专项 JUnit 已通过；当前完整 Debug APK 构建与生产 HTTP 生命周期证据见上节。Android 设备交互仍独立验收，不能由 JVM 或宿主 API 测试替代。

### 2026-10-19：生产台账注册切换（Server + 桌面）

`IInstallationService` 的 Mihomo 注册现为 `MihomoRuntimeInstallationService`，旧固定清单安装器 `MihomoInstallationService` 与 `MihomoInstallationRequest` 一并删除：台账 `POST /api/v1.0/installations/Mihomo/{kind}` 只接受携带冻结计划的 `ManagedRuntimeInstallationRequest`，缺计划、计划运行时/动作/制品绑定不符、幂等键不符都在受理前拒绝，不存在旧请求解析或备用执行入口。`IProxyRuntimeManager` 同时去掉下载、安装、回退与卸载成员，保留只读观察，外部探测由独立的管理作用域持有；`/proxy/runtime/download` 路由删除。维护期的组件清理不再自行删除运行时目录，只要受管根或旧状态仍存在就返回 `deployment.component_ownership_missing`，由受管台账移除。

代理状态不再依赖旧安装器自己的状态文件：`MihomoRuntimeManager.GetAsync` 在本地状态缺失时投影 Helper 实测的受管安装事实（归属、实测版本、控制器可达性），无法测量时返回 `proxy.runtime_state_unknown` 而不是“未安装”。启动/停止/重启仍走同一 `relaxkonos-mihomo.service`，配置与设置发布此前已走受管事务，因此代理工作区在不改变日常操作的前提下切换到受管运行时。

桌面 Proxy Manager 新增“运行时”页（复用 Proxy Server 的运行时页面与 `IMihomoRuntimeCatalogClient`）：列出已确认版本、阻止原因、目标差异，执行前取得 Host 计划，安装/更新/修复/回退/卸载都经同一台账，支持取消下载、待恢复重试/紧急停止/操作员关账。旧“安装托管运行时／从服务器文件安装／自行下载／回退／卸载”按钮改为进入该页面。Android 已在 2026-10-20 切换到当前冻结计划契约，客户端详细行为由 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/features/Proxy.md) 维护。

2026-10-26 起该页本身也并入组件中心：Proxy Manager 工作区不再渲染独立运行时页，“运行时”导航与“设置 → 运行时”只提供“在组件中心管理依赖”的跳转；“订阅”页缺少运行时的横幅按钮同样只做跳转，不再出现“安装托管运行时”或上传安装包的字样。Mihomo 的选择、冻结计划、审批与台账执行只在组件中心内进行，Proxy Manager 只读取运行时状态与既有操作进度。此变更不改变运行时契约、安装台账或领域权限。

2026-10-29 起工作区不再保留“组件中心”导航项与订阅页跳转按钮：Mihomo 的依赖只在“设置”页共享“组件依赖”区显示（组件名、宿主实测状态、前往组件中心），进入应用时由通用启动门禁统一检查。启动门禁读取 `GET /components/mihomo/state`，缺失时提示并可跳转，待恢复/执行中给出“任务与恢复”，平台不提供视为无需组件。应用内仍无安装、更新、修复、回退或卸载命令。

### 2026-10-19：受控 GEO 资源预备（离线、编译期摘要）

`POST /managed-runtimes/mihomo/resources`（统一 API 前缀下）要求 RuntimeManage、Mihomo 安装权限与目标为 `mihomo` 的 MihomoInstall 提权，并在发布 Gate 内拒绝未确认提交（409 `runtime.publication_unconfirmed`）。请求不携带路径、URL 或选择：可放置的集合由 `Shared/RelaxKonOS.ManagedRuntimes/MihomoGeoDataFiles.cs` 的编译期摘要表固定（`geoip.metadb`、`geoip.dat`、`geosite.dat`、`country.mmdb`、`GeoLite2-ASN.mmdb`），Server 原有 GEO 服务与 Helper 共用同一张表，任一侧都不能自行扩大集合。

Helper 从自身版本目录的 `Assets/Mihomo/GeoData` 读取，逐文件核对长度与 SHA-256 后才落地：包内资产被替换返回 `runtime.resource_digest_mismatch`，文件缺失返回 `runtime.resource_source_missing`，链接路径返回 `runtime.linked_path_forbidden`，未安装返回 `runtime.installation_absent`，有未完成事务返回 `runtime.recovery_required`。写入对象是预置基线 `seed-data` 与当前活动修订的 `data/<revisionId>`：基线让后续安装/更新的候选数据与原生 `-t` 预检看到同一份已校验数据，活动修订让正在运行的服务直接可用。文件整份临时写入后原子改名、按 0644 落地，已一致的文件不重写，旧副本被替换整份。Server 只接受闭合集合内的报告，越界名称按无效 Helper 响应处理。

边界：本操作**不下载任何内容**，也不处理 provider 订阅、证书与私钥——它们仍属受控分发层。桌面/Android 尚无该操作入口，`MihomoGeoDataService` 仍服务旧的固定清单运行时目录。

在指定 `192.168.1.7` Debian 13 x64 上常规 **1269 项**通过（GEO 资源 **11**、HTTP **41**、Helper/Server 集成 41），真实 `native-mihomo-systemd` **167 项**通过。日志为 `/home/nanami/mr03-resources-full-final-20261019.log`、`/home/nanami/mr03-resources-systemd3-20261019.log`。生产安装已换为 `0.1.0-dev20261019-mr03b`：`/healthz` 200，新路由已上线并在无提权时返回 403 `elevation-required`；该测试机账户不在管理员组，未做提权后的生产调用。

### 2026-10-19：紧急停止与操作员关账 HTTP

公开 `POST /managed-runtimes/mihomo/recovery/stop` 与 `POST /managed-runtimes/mihomo/recovery/close`（统一 API 前缀下）与重试共用同一门禁：RuntimeManage、Mihomo 安装权限及目标为 `mihomo` 的 MihomoInstall 提权，缺任何一项都不触达 Helper。请求只携带精确操作 ID，不接受计划、路径或来源；关账还须显式 `confirmed`，缺失按 `runtime.recovery_confirmation_required`（400）拒绝。两条动作都不创建新的用户台账。

停止是安全动作：它要求 Helper 停自己拥有的单元并回报实测观察，保留原生事务台账与 Server 发布记录，因此 Server 仍有未确认提交时也允许执行。关账只结算原生台账、不结算 Server 提交；同一操作存在 Server 未确认提交时返回 409 `runtime.publication_unconfirmed`，否则关掉原生事务会留下永远无法确认的发布。发布权威不可读返回 409 `runtime.publication_state_invalid`，不据损坏文件放行。

客户端 `RemoteRuntimeCatalogClient` 现按运行时选择各自闭合的停止/关账路由，不再把这两条动作限定为 sing-box；桌面 Mihomo 页面尚未接入恢复面板。

在指定 `192.168.1.7` Debian 13 x64 上常规 **1249 项**通过（HTTP **34**，此前 22；Helper/Server 集成 39），真实 `native-mihomo-systemd` **167 项**通过。日志为 `/home/nanami/mr03-recovery-verbs-full3-20261019.log`、`/home/nanami/mr03-recovery-verbs-systemd-20261019.log`。生产安装已换为 `0.1.0-dev20261019-mr03`（Linux system 模式、自签证书含 `192.168.1.7`、三种文件访问范围均为 `/`、无防火墙规则）：实测 `/healthz` 200、LAN 可达、`GET /mihomo/installation` 与 `/recovery` 返回实测事实、无提权的关账返回 `elevation-required` 403。生产安装注册、客户端版本入口、资源分发与 TUN 网络事务仍待完成。

### 2026-10-19：命名恢复 HTTP 入口

公开 `GET /managed-runtimes/mihomo/recovery`（统一 API 前缀下）要求 RuntimeRead；`POST /managed-runtimes/mihomo/recovery/retry` 要求 RuntimeManage、Mihomo 安装权限及目标为 mihomo 的 MihomoInstall 提权。请求只携带精确操作 ID。`MihomoRuntimeRecoveryService` 在同一发布 Gate 内检查 Server Pending：分派安装、配置或卸载的原意图恢复；不匹配 ID 立即拒绝，不访问 Helper。没有 Server Pending 时才调用 Helper 原事务恢复。受理后不因 HTTP 断开中断对账，不重新准备制品、安装或生成凭据。响应代表原生及 Server 提交的组合结果，不能将原生成功但 Server 未提交报告为成功。

默认 DI 已接入恢复协调器；Linux 常规 **1233 项**通过（卸载发布/宿主组合 **92**、HTTP **22**、Helper/Server 集成 **35**），覆盖只读公开查询、权限/提权拒绝、空/冲突操作 ID，以及保留与删除数据的已提交原生卸载返回丢失后经命名恢复完成 Server 提交。真实 systemd **167 项**通过，包含实际卸载返回丢失及宿主清理失败后，通过该命名恢复协调器完成提交且不重复卸载。日志为 `/home/nanami/mr03-recovery-endpoints-full-20261019.log`、`/home/nanami/mr03-recovery-endpoints-systemd-20261019.log`。桌面/Android 尚未接入新恢复 UI，生产安装注册/版本入口仍待整体替换；此入口不等于生产多版本更新交付。紧急停止与操作员关账当时仍未开放 Mihomo HTTP，已由上方“紧急停止与操作员关账 HTTP”节推进。

### 2026-10-19：卸载宿主代理清理与公开恢复状态

卸载发布现在必须冻结 `MihomoSettingsPublication`：读取并校验原设置及文件摘要，候选仅将 `SystemProxyEnabled` 置为 false，保留其余偏好。加密 Pending 的 removal 必须包含此设置意图，拒绝缺失或改变其他字段的状态，不提供旧格式回退。坏设置在原生卸载开始前拒绝。

原生卸载成功并核对精确回执、实例及状态修订后，Server 通过所有权感知宿主代理事务清理自己拥有的代理，再原子保存设置；再次核对 Helper 的缺席状态与同一回执，最后清理匹配镜像并确认发布权威。即使原偏好已经关闭，也必须取得宿主清理证明。外部修改的代理值保留；原生补偿时不修改宿主或设置。宿主失败、Helper 暂不可用、返回丢失、设置漂移或确认窗口中断保留同一 Pending，启动对账只补齐剩余提交，不重复卸载，不覆盖后续编辑。

公开运行时观察同时反映 Server 的未确认发布：原生已卸载但宿主提交未完成时，仍显示命名待恢复事务；原生存在不同操作则保留冲突身份。发布权威损坏时撤回归属/活动版本证明并返回未知，不能显示为正常未安装。内部编排单独读取 Helper 实测事实，不能使用公开投影自证提交。恢复查询也合并 Server 待提交的操作身份，不把原生已完成误报为无需恢复；保留实际冲突身份，不从发布意图虚构失败补偿或原生阶段。损坏权威保留已有原生恢复事实并报告状态无效。

指定 `192.168.1.7` Debian 13 x64 常规检查 **1220 项**、真实 `native-mihomo-systemd` **165 项**通过，其中卸载发布/宿主组合 **88 项**、HTTP/恢复观察 **16 项**。宿主检查运行真实 `LinuxSystemProxyTransaction` 所有权及补偿算法，后端为隔离内存实现，未修改机器实际桌面/环境代理；原生验收覆盖真实卸载返回丢失、宿主清理失败、重建 Server 启动恢复及保留重装不重新启用代理。Server 的 `--host-storage-only`、`--proxy-configuration-only`、`--system-proxy-only` 回归通过。最新常规日志为 `/home/nanami/mr03-recovery-observation-full-20261019.log`；卸载组合日志为 `/home/nanami/mr03-host-removal-full-20261019.log`、`/home/nanami/mr03-host-removal-systemd-20261019.log`。

本节完成 Server 卸载宿主提交边界；独立 Helper IPC、生产安装注册/变更 HTTP、桌面与 Android 当前调用者、资源分发和 TUN 网络事务仍待整体接通，未开放生产多版本更新。以下各节为阶段证据，旧的“卸载宿主代理联动待完成”由本节取代。

### 2026-10-19：运行时计划与安装台账组合（生产注册待同步切换）

已增加 `MihomoRuntimeInstallationService`，复用 `ManagedRuntimeInstallationRequest`、`InstallationCoordinator` 和现有操作文件/资源互斥，不增加另一份用户台账。验证明确计划的运行时/动作/制品绑定、确认与幂等键；安装走候选材料引导/发布确认，卸载走专属发布对账，更新/修复/回退走当前已确认材料与 Helper 归档事务，不调用固定版本清单、上传引用、草稿或直接控制器重载。动作仍由 Helper 复核完整冻结制品/信任/状态修订。

台账恢复在同一发布 Gate 内区分 Server 命名安装/卸载 Pending 与普通 Helper 程序事务；已成功的原生安装/卸载还必须核对 Server 对应确认记录及实测配置身份，不能凭 Helper 成功回执或进程存活推断发布完成。没有回执也要取得 Helper 实例锁后才能记录未开始。实例忙或 Helper 暂不可用重试原操作，不重新安装。返回消息丢失时读取原事务证据完成对账，受理后的此项对账不受 Server 停止 token 中断；关机期间也不把已提交成功误写为中断。

取消走请求交付，worker 等待原生取消/补偿结果，只有 Host 报告可取消时才提供按钮；Root 已取消按 Cancelled 落账。新增明确的 `InstallationInterruptedException`，将原生中断与失败、用户取消分别记录；启动恢复也允许受信任域返回已证明的 Cancelled。恢复未完成保留发布/Helper Pending 并报告相应问题码，不抹掉恢复事实。台账仅含请求摘要/阶段/问题码，发布 YAML、控制器秘密和授权通道不进入操作文件。

在指定 Debian 13 x64 上，最终常规 **1159 项**通过，其中安装发布/台账组合 **86 项**、默认注册构造 **5 项**。组合检查覆盖成功/失败/取消/中断、幂等重放、消息丢失、停止 token 与消息丢失竞态、协作取消交付、程序变更不调用安装引导、未开始及 busy 后的命名恢复。真实 `native-mihomo-systemd` **158 项**通过：实际首次安装丢失响应后，由持久 Running 台账启动对账确认；后续 Repair、1.19.10→1.19.30 Update、Rollback、保留数据 Uninstall、保留材料 Install 均经台账 Start 执行，每次丢失真实 Helper 返回消息仍核对原回执/发布状态，实测阶段进入原台账，未重复执行变更。测试依然不自动启动首次安装服务或启用开机启动。沙箱夹具现显式将脚本换行为 LF，避免 Windows 源码换行让 Linux shebang 变为 `/bin/sh\r`；生产沙箱权限没有放宽。

准确边界：适配器已作为具体类型注册以验证默认依赖构造，**尚未替换生产 `IInstallationService` 的 Mihomo 注册**。隔离测试显式选用新适配器，实际 Helper 生命周期仍在测试进程内，未覆盖独立 Helper 传输或生产 HTTP/PAM。正式注册切换必须同一变更同步升级桌面/Android 当前调用者、移除旧固定清单安装请求；没有增加备用 HTTP 入口、旧新请求双解析或兼容适配。宿主代理卸载联动、资源分发、客户端版本界面和 TUN 网络事务仍待完成。日志为 `/home/nanami/mr03-ledger-full-20261019.log`、`/home/nanami/mr03-ledger-systemd-20261019.log`。生产安装未替换，本机 `https://127.0.0.1:5000/healthz` 实测 200。

以下各节保留分阶段证据；“安装台账尚未接通”现指生产注册与客户端入口尚未切换，不能将本节组合验收宣称为生产端到端交付。

### 2026-10-19：活动档案元数据纳入发布提交

受管档案激活现在将 `MihomoProfilePublication` 写入加密 Pending 的必需 `profile` 字段（无选择变更时显式 null），冻结目标档案 ID/修订/创建时间与原活动档案 ID/修订/创建时间，并参与配置发布请求摘要。不读取或解析缺少该字段的旧状态。候选 YAML 及运行时计划继续独立冻结，恢复不从后续草稿重新生成候选。

Host-global SQLite 迁移 **16** 新增单行 `proxy_profile_publication` 提交标记，保存操作 ID、档案 ID、预期/提交修订、配置身份与完整选择意图摘要。元数据提交在一个 SQLite 事务内复核目标档案及原活动选择，切换活动标志、递增目标修订并写入同一操作标记。任何一步失败整体回滚元数据；同一操作的精确标记只核对已提交选择，不重复递增修订。不同操作、配置身份/意图变化、删除/改名修订冲突或同 ID/同修订重建但创建身份变化均不能冒充原选择。此表是当前选择的内部提交证明，不是新增用户操作台账。

`MihomoConfigurationPublicationService` 在实测 Helper 成功并核对候选凭据后提交档案元数据，完成后再次核对 Helper 实例/修订/回执，最后确认发布权威。`ProxyConfigurationTransactionService` 不再在权威确认之后单独调用无操作标记的 `SetActiveAsync`。数据库临时失败或已提交响应丢失保留原 Pending；启动恢复核对原 Helper 回执并补齐/核对 SQLite 标记，不再次切换服务。真实冲突继续待恢复，不覆盖后续编辑。无需改变候选 YAML 的重复选择也持久提交选择意图，但不执行原生事务、不伪造 Helper 回执。

本轮在 `192.168.1.7` Debian 13 x64 的常规检查通过 **1104 项**（Server 配置发布 **85**、真实 SQLite 选择事务 **19**）；最终 `native-mihomo-systemd` **149 项**通过，原生专项新增真实 SQLite 标记失败时元数据回滚但 HTTP 服务保持、重建 Server 启动恢复完成选择、相同配置选择不触发原生切换，详见 `/home/nanami/mr03-profile-systemd-20261019.log`。常规日志为 `/home/nanami/mr03-profile-full-20261019.log`。另通过 Server `--host-storage-only`、`--proxy-configuration-only` 与 `--system-proxy-only`，覆盖迁移/原有档案库以及原配置/系统代理回归。Helper 仍为测试进程内边界，尚未验证独立 IPC 或生产 HTTP/PAM。生产安装保持原版本，本轮未部署替换。

以下设置与档案发布段落保留分阶段记录；其中“活动档案元数据尚无自动对账”已由本节推进。资源分发、卸载宿主代理联动、安装/恢复变更 HTTP、台账/UI 和 TUN 网络事务仍待完成。

### 2026-10-19：受管设置发布与中断对账

`MihomoSettingsService.UpdateAsync` 已对有已确认发布的受管安装接入公共配置发布事务。候选仅从当前 Published 派生，保留当前 TUN 激活与排除范围，使用现有只读控制器凭据；冻结实测安装/程序/状态修订及设置意图。`MihomoPendingPublication.settings` 为当前加密状态的必需字段（无设置变更时显式为 null），保存旧设置文件摘要、旧设置与候选设置，参与幂等请求摘要，不解析缺字段旧格式。持久状态读取再次验证候选设置能从旧 Published 精确生成同一份候选 YAML，不能把其他配置与设置意图混合。

原生切换成功后，在发布共锁内依次核对精确 Helper 回执、替换 Server 配置镜像、复核当前候选授权、通过原有所有权感知宿主代理适配器应用设置，再以私有文件和原子改名持久保存设置；再次核对 Helper 身份/修订后才确认发布权威。宿主代理失败、设置文件写入失败或响应丢失保留同一 Pending，启动恢复重读冻结意图及同一 Helper 回执，继续剩余步骤，不重新执行原生切换、不回写无关设置、不提前报告成功。原生补偿失败继续使用原有恢复门禁；原生已补偿则不应用候选设置。应用设置的宿主代理失败属于 Server 提交待恢复，不能据此伪造 Helper 的 RecoveryRequired/成功回执。

当候选 YAML 与旧发布字节完全一致（例如只修改订阅信任选项），同样持久保存设置意图、复核凭据/配置镜像/安装修订并完成宿主/设置提交，但不调用 Helper 配置切换、不重启服务、不伪造原生回执。启动系统代理对账已允许健康已确认受管安装，Pending、坏设置、凭据撤销或实例漂移仍拒绝。TUN/透明代理网络切换继续不支持；完整 GEO/provider/凭据分发、活动档案元数据对账、卸载时宿主代理联动、安装台账/版本 UI 仍待完成。

最终代码在指定 Debian 13 x64 主机通过 **1071 项常规检查**，其中 Server 配置发布事务 **71 项**；`native-mihomo-systemd` **146 项**。新增覆盖设置成功/原生补偿、响应丢失、宿主失败后中断恢复、无关设置漂移保护、坏设置/凭据拒绝、已有候选设置文件的提交中断窗口、冻结设置与候选不匹配、缺少当前 settings 字段拒绝，以及无需原生切换的宿主设置变更。真实专项新增设置入口改变监听并实际转发 HTTP、宿主设置失败后启动对账、设置文件/权威确认，以及仅改订阅信任时 Helper 状态修订和原生调用数保持不变。宿主代理副作用使用记录适配器及失败注入，未修改测试机实际系统代理；Helper 生命周期仍在测试进程内，未覆盖独立 IPC/生产 HTTP/PAM。日志为 `/home/nanami/mr03-settings-full-20261019.log` 与 `/home/nanami/mr03-settings-systemd-20261019.log`。本次仍以隔离测试包验收，生产安装未替换。 同机 Server 回归 `--proxy-configuration-only` 与 `--system-proxy-only` 均通过，覆盖原有激活/回滚、系统代理能力/PAC 门禁、持久化失败补偿、守护并发及 Pending 阻塞。

以下档案接线及 2026-10-18 段落保留分阶段证据；“设置尚未接线”已由本节推进，其余未完成项仍有效。

### 2026-10-19：应用配置档案发布接线

`ProxyConfigurationTransactionService` 对已确认的受管 Mihomo 发布接通实际档案保存/激活：保存只做有界结构及资源/网络门禁，不调用旧固定清单引擎、不准备旧数据目录；激活在同一发布 Gate 内读取现有凭据与宿主设置，冻结当前 Helper 安装/程序/状态修订及旧候选摘要，再经 `MihomoConfigurationPublicationService` 的持久事务完成目标原生校验、切换、健康核对及 Server 镜像/权威确认。受理后事务不随客户端取消；丢失响应保留 Pending 交由现有启动恢复，不直接回写旧配置或推断成功。只有实测确认后更新活动档案元数据；元数据写入失败报告待恢复，不撤销已提交运行时发布。该元数据尚无独立自动对账，不能称为档案元数据与运行时的跨存储原子提交。

凭据读取只使用 `ReadExistingAsync`，撤销/缺失不生成替代秘密。未知/损坏权威、已有 Pending、Helper 配置漂移及待恢复均拒绝写入。未完成受控资源分发前，文件 provider/证书/密钥引用明确不支持；TUN/透明代理网络切换继续拒绝。未建立发布权威的已有路径没有因此取得新运行时所有权。设置、TUN、系统代理写入及安装台账/版本 UI 仍待后续接线，尚未开放生产多版本更新。

验收使用指定的 `192.168.1.7` Debian 13 x64：常规 **1045** 项通过，Server 配置发布事务由 34 增至 **45** 项，新增应用保存不触达固定运行时、实测成功/补偿/响应丢失、凭据撤销与资源/TUN 拒绝。`native-mihomo-systemd` 由 141 增至 **143** 项，新增应用 `ApplyAsync` → 真实 Helper 生命周期 → systemd 服务的监听变化/HTTP 转发，以及原生无效规则拒绝后保留旧配置与档案选择；档案元数据使用记录夹具，Helper 仍在测试进程内，未覆盖独立 IPC 或生产 HTTP/PAM。测试完成清理测试自有服务与运行时根。

运行命令：`RelaxKonOS.ManagedRuntimes.Tests mihomo-publication-only`（45 项）；`RelaxKonOS.ManagedRuntimes.Tests`（1045 项）；`TMPDIR=/var/tmp RelaxKonOS.ManagedRuntimes.Tests native-mihomo-systemd <1.19.10.gz> <1.19.30.gz>`（143 项）。远端日志为 `/home/nanami/mr03-application-full-20261019.log` 和 `/home/nanami/mr03-application-systemd-20261019.log`。本次用隔离测试包验证，现有生产服务仍为 `0.1.0-dev20261018-mr03`，未将测试二进制覆盖到生产安装。实测现有部署为 Linux system 模式，三种文件访问范围均为 `/`，nftables 空规则，自签证书 SAN 已含 `192.168.1.7`。

以下为 2026-10-18 的分阶段实现记录；其中“实际配置发布尚未接线”已由上述有范围的档案发布接线推进，其他未完成项仍有效。


版本生命周期遵循[公共设计](../platform/RelaxKonOS.ManagedRuntimes.Design.md)。当前已有 Mihomo 的签名目录、单文件 gzip 解包、严格 `v` 标签及 `mihomo-v1` 稳定版能力范围（`1.19.0 ≤ v < 1.20.0`）；目录发布者不能扩大配置支持范围。

已增加 `/managed-runtimes/mihomo/installation` 观察及 `/managed-runtimes/mihomo/plan` 冻结计划 HTTP 入口（均带当前 API 版本前缀）。观察使用 RuntimeRead，计划同时要求 RuntimeManage 和 Mihomo 安装权限，并受系统模式宿主能力限制；计划不执行变更、下载或取得控制器凭据。Server 发布 Pending 在调用第二个 Helper 之前阻止新计划。10 项真实 Kestrel HTTP 检查使用测试认证主体和模拟 Helper，覆盖匿名/仅管理权限/错误安装目标/正确权限、未知状态保留、非法来源与扩展路径字段拒绝、无来源卸载计划、User Mode 拒绝和待发布阻塞；不等于生产 PAM/JWT 或安装 HTTP 端到端验证。实际安装台账/客户端当前仍需替换，未增加旧请求解析或备用执行入口。

终态观察现每次核对固定宿主归属、停止时的程序/配置/数据权限、登记程序与数据路径、不可变程序字节身份、配置摘要和运行进程的已应用配置身份；异常返回 Unknown 并撤回当前版本/活动修订证明，不沿用台账中的“未安装”或“已验证版本”。FIFO 等特殊文件在打开哈希流前拒绝。未结束事务保留其持久阶段事实，不把合法切换中的暂态当作外部接管。查询不改配置/服务或状态修订；计划在同一实例锁内重测，只有可证明的非受管归属变化才更新归属并递增修订，使旧计划失效，不自动接管服务或文件。

恢复另有固定单元的停止证明。单元须处于停止状态、PID 为零且无在途 systemd 作业。该证明只供紧急停止与关账核验。程序权限或映像异常时，恢复状态同时保留完整性问题和单元是否停止；紧急停止/人工确认关账不要求先恢复坏程序或重新授权凭据。真实专项新增停止服务的可写程序拒绝、异常程序权限下的单元停止证明与紧急停止；模拟边界另覆盖外部服务出现/消失、观察失败、字节/配置/应用身份漂移、特殊文件及关账后不虚报健康。

`MihomoRuntimePreparation` 已组合保护账本授权、完整冻结版本记录比较、制品下载/解包、目标原生版本/平台测量及当前 Server 生成配置的 `-t` 校验。仅允许当前宿主、固定服务宿主和精确的 `mihomo`/`mihomo.exe` 入口；原生检查后重查信任与配置身份，失败或取消清理本次暂存。调用者仍须持有安装锁并提供保护目录；该组件不注册服务、不切换活动版本，也不是客户端可直接调用的执行授权。

`MihomoArchiveAdapter` / `MihomoRemovalAdapter` 已接入公共归档切换/移除事务，提供完整冻结记录、当前配置授权、声明的构建特性、依赖与版本排序门禁，以及安装、跨版本更新、同版本修复、显式回滚、补偿、命名恢复和卸载。回滚/卸载失败后的重启必须重新核对当前配置授权及制品信任，不能恢复已失效的发布。观察/计划 HTTP 已接入，实际变更仍未接当前安装台账/客户端。

`MihomoRuntimeLifecycle` / `MihomoRuntimeOperations` 已提供 Linux 固定作用域的查询、计划、执行、配置发布、恢复、取消、紧急停止与确认关账闭合入口，并在通用 Helper 分发器中登记。入口拒绝混合路径/来源字段、跨运行时冻结计划与通道、错误 operationId 和多余确认字段；配置计划只允许专属 `MihomoRuntimeConfigure` 操作，不能夹带到其他 Mihomo 或 sing-box 操作。观察失败保持未知，不初始化为未安装。程序计划和执行共用包含 1 GiB 数据修订空间的依赖要求。取消组件统一为 `RuntimeCancellation`，sing-box 与 Mihomo 分别在自己的保护根和操作 ID 下使用，不保留旧类型别名。

新鲜授权现由共享的 `RuntimeAuthorizationServer<T>` / `RuntimeAuthorizationClient.ReadAsync<T>` 传递。当前唯一格式的描述符强制携带 `RuntimeId`，HMAC v2 上下文绑定运行时、通道、操作、角色和 nonce；sing-box 调用者与测试同步改用当前契约，拒绝跨运行时冒用，不解析 v1。`MihomoPublishedRuntime` 为保护的本机回调材料，包含 YAML、构建标签、精确监听和控制器凭据；不会进入普通状态、冻结计划或操作台账，诊断字符串脱敏，传输与 Helper 均核对结构和大小。

Server 的 `MihomoPublicationStore`、`MihomoRuntimeAuthorizationProvider`、`MihomoRuntimeService` 组合已实现，**已在默认 DI 注册，实际应用写入及变更 HTTP 尚未切换**。发布状态以 Data Protection 加密，使用当前修订和命名事务区分待发布、已确认与已补偿；确认须提供固定 Helper 实测的配置身份，未确认状态不能授权程序切换。授权每次重读已确认状态，核对 Server 自有 active.yaml 的字节身份及现有控制器凭据，租期 30 秒，不读取无关草稿、不创建秘密。生命周期服务全程持有发布域门锁，回调不重复获取锁；配置、设置与 TUN 写入方已共用门锁，仍须替换实际发布调用并完成确认流程后才能开放生产入口。现有秘密存储新增只读 `ReadExistingAsync`，不会创建或修复文件。

共享 `RuntimeArchiveConfiguration` 已实现配置专属的持久事务核心：冻结安装/宿主/程序修订、旧与候选配置摘要及预期状态修订，共用归档实例锁和回执；只变更配置身份，不重新下载程序或新建程序修订。切换点之前可取消，之后必须完成或补偿。恢复不重做准备、不生成秘密；先停止候选、重新授权旧配置，再恢复并核验服务、开机启动和自有资源，核验成功后才提交旧身份。补偿失败持久保留待恢复状态，阻止新配置发布、程序切换和卸载。操作员关账仍须明确确认且服务实测停止，关账不把旧配置恢复或候选健康标成成功。当前状态格式要求显式 `configuration` 字段（无事务时为 null），不兼容缺该字段的旧账本。

`MihomoConfigurationAdapter` 已组合该核心与真实固定宿主：准备使用 seed-data 沙箱，实测停止服务后将有界数据完整复制到暂存目录，再原子改名为操作的正式备份，未完成副本不能用于恢复。提交数据变更标记后才校验/应用候选；备份缺失且已有变更标记时拒绝恢复。补偿先从保留备份准备完整替换，再恢复活动数据与旧配置；重试不消耗备份。原生校验不写入运行中的活动数据。配置发布保留原程序修订和数据路径，数据备份由操作回执保留，尚未自动裁剪。配置预检额外预留两份 1 GiB 数据空间，仍须独立完成资源准备。

配置回调使用专属 `MihomoConfigurationAuthorization`，显式命名原发布操作并分别提供旧/候选授权，适配器与持久事务 ID 比较。恢复通道可以有新的请求 ID，但不得改换原发布目标；普通生命周期 grant 与配置 grant 不能互相解码。候选授权被撤销不妨碍单独授权的旧配置补偿，旧授权撤销则保持停止/待恢复。认证通道在回复前准备下一监听，避免 Unix 上连续读取连接到正在关闭的旧监听；授权提供者仍串行执行。

`MihomoConfigurationPublicationService` 已组合 Server 待发布授权、Helper 配置执行、结果核验、Server 文件镜像与加密发布权威的确认/补偿。全程持有发布 Gate，接受后不随客户端取消中断；传输丢失保留待发布状态。恢复从加密状态重读完整冻结计划，以同一操作的 Helper 回执、安装/活动程序修订、配置身份和待恢复状态对账，不按进程存活或响应缺失推断成功。Helper 成功后先原子替换 Server 镜像再确认；该窗口内专属待发布授权只接受冻结的旧/候选镜像摘要，普通运行时授权仍拒绝待发布状态。补偿结果必须实测旧身份后才能 Abort。若 Server 已接受但 Helper 尚未启动，恢复必须经过 Helper 实例锁并再次观察原状态修订，单独记为 NotStarted，不伪造 Helper 回执。最近一次配置结果仅保留请求摘要和确认/未启动标志供幂等核对，操作记录仍以 Helper/现有安装台账为准。当前加密状态要求显式的 pending configurationPlan 和 lastConfiguration 字段，不解析缺字段旧格式。

`MihomoRuntimeAuthorizationProvider.ReadConfigurationAsync` 每次重读命名待发布事务与现有控制器凭据，分别授权旧/候选材料；凭据轮换不能授权已撤销的一侧，不创建秘密。Server 编排已通过真实 systemd 服务组合验收，**默认 DI 与启动恢复已接通，变更 HTTP 与实际配置/设置发布调用仍未替换**；首次安装已有专属 Server 编排及真实服务组合证据，但默认安装台账/HTTP 入口仍需接线。

默认注册现包含发布权威、授权提供者、运行时/发布编排及 `MihomoPublicationRecoveryService`。启动恢复处理已有命名配置/安装事务；空状态不联系 Helper，不从旧 active.yaml 自动接管或生成秘密。实例忙或 Helper 暂不可用时等待后重试同一事务，已经需要人工处理的结果保留 Pending 并结束自动循环。配置服务、设置与 TUN 写入及系统代理守护已改用同一个发布 Gate；尚未替换的新发布调用不能走旧的文件覆盖路径绕过权威：Pending/不可读状态返回待恢复，健康受管发布返回该直写方式不支持，不误报安装故障。这是写入隔离与启动恢复，**不是**默认应用发布链路已全部替换；旧固定运行时管理、应用安装入口及资源传递仍待整体替换。

首次安装已有专属授权边界：`MihomoInstallationAuthorization` 绑定原操作 ID、完整冻结安装计划摘要及候选材料。Helper 只在同一持久 Install 事务（原程序修订为空，切换后活动修订只能属于该操作）内选择此授权；普通/配置/安装三类 grant 不能互相解码。保留数据重装还要求候选配置身份等于保留身份，不能借重装发布无关配置。恢复可用新通道，但仍绑定原安装事务和计划。真正没有旧配置/旧服务的首次安装在候选撤销后允许停止并清理本次资源、补偿到实测未安装；这不恢复或启动任何撤销配置。有旧配置/程序时仍重新核对其授权。

Server 的加密 Pending 已可保存专属 installationPlan（当前格式必须显式存在，可为 null，不能与 configurationPlan 并存），`ReadInstallationAsync` 每次重读冻结计划和当前凭据，只签发命名候选，绝不提前建立 Published。已有发布的保留重装还要求材料完全一致。`InstallUnderGateAsync` 提供专属类型化安装调用；普通 `ExecuteAsync` 拒绝未经安装发布引导的 Install。`MihomoInstallationPublicationService` 已接通安装确认/幂等/补偿/中断编排，启动服务按 installationPlan 分派恢复；默认应用安装台账和 HTTP 尚未替换，不能称为应用首次安装端到端完成。

安装编排接受后持久保存完整冻结目标，成功必须核对同一操作回执、安装 ID/宿主/目标、该操作的活动修订、目标实测版本和候选配置身份；安装前不创建已确认发布或 Server 镜像，确认时才创建私有镜像。响应丢失保留 Pending；启动恢复先核对同一回执，缺回执/有事务时进入 Helper 命名恢复并复测状态，不重跑下载或安装。未开始结果须经过 Helper 实例锁并核对原状态修订，不伪造回执。首次失败恢复至未安装时不留下已确认发布或镜像；已有保留发布的重装保留原材料。未知现有 Server 文件禁止接管或覆盖，镜像写入后的中断只接受已冻结候选摘要。lastInstallation 显式保留最近安装请求摘要及确认/未开始标志，当前状态格式必须含此字段；安装成功和失败重放均不重新执行目标。真实验收从无已确认发布开始，安装后模拟响应丢失，通过重建 Server 和启动恢复完成确认；没有用预置 Published 绕过首次安装。

每个程序修订对应独立 `data/<revisionId>`。准备检查使用保护的 `seed-data`；更新/修复在实测服务停止后复制最新数据，再用目标二进制检查，失败版本不会写入旧修订的数据。显式回滚从目标的保留修订复制数据，回退会放弃较新修订的缓存/选择变化。复制限制为 1 GiB、4096 项和 32 层目录，拒绝链接及 FIFO 等特殊文件，写入私有文件。磁盘预检包含这部分独立空间。保留数据卸载保留数据修订、配置、原有 Server 凭据引用与保护的 `retained-data.json` 来源记录；重装核对格式与版本，拒绝将较新数据交给较旧二进制。删除数据卸载清理这些副本与来源记录。当前不自动裁剪保留的数据历史。

Linux 固定宿主为 `LinuxMihomoArchiveHost`：`/var/lib/relaxkonos/managed-mihomo` 和 `relaxkonos-mihomo.service`。保护根与旧的 Server 可写 proxy 目录分开；不接管既有外部/旧注册。宿主核对根所有权、精确 unit/程序/数据路径、程序摘要、真实进程参数与启动身份、systemd 本次加载的配置凭据，以及归属该 PID 的混合端口和控制器监听。健康检查还要求本机控制器凭据正确、报告版本匹配，限制正文大小和总耗时，不使用代理或跟随重定向。服务只开放自身数据目录写入，限制设备和能力；当前不授予 TUN 的网络权限。原生 `-t` 在 systemd 临时沙箱执行：宿主与输入只读、候选数据可写、私有临时目录、无网络/设备特权，不在检查中下载 GEO/provider 资源；这些资源须预先准备。

配置路径策略现由共享 `MihomoYaml` / `MihomoConfigurationPolicy` 实现。YamlDotNet 18.1.0 只用于结构解析/生成，限制单文档 4 MiB、64 层、10 万解析事件/展开节点及 4 MiB 展开文本；拒绝循环/前向/重复锚点、重复键及非支持标签，按 YAML 合并优先级展开锚点和合并键，保留字面量与显式标量类型。Server 的控制器、DNS、运行时和 TUN 重写已使用该结构，不再逐行猜测根键；控制器附加监听、UI 下载/目录等字段也归 Server 所有。无效配置映射为应用错误，不输出原始 YAML。

Helper 从实际 YAML 重新派生控制器、监听、TUN/透明代理网络需求和必需构建标签，核对回调声明；不能用假监听、假 secret 或假的“无需网络切换”标志通过门禁。资源只允许保护数据目录下的 `proxy_providers/`、`rule_providers/`、`certificates/`、`keys/` 相对路径，拒绝绝对路径、穿越、链接与 FIFO 等特殊文件；区分 WebSocket URL 路径、WireGuard 内联密钥与真正的文件引用。本地 proxy provider 内的节点及已知传输层凭据同样检查，资源总数最多 128，单文件最多 16 MiB，provider YAML 为 4 MiB 且严格 UTF-8。HTTP provider 必须先由 Server 受控准备成文件，不能在 root 原生检查或服务启动中自行下载；缺资源明确拒绝。自定义入站列表暂不属于已验证的监听/健康适配范围，不能绕过门禁开启。这里交付的是结构和范围门禁，**不是** GEO/provider/凭据文件的自动准备、完整性分发或协议互通。

2026-10-18 在 Debian 13 x64 测试机 192.168.1.7 上通过：

- 常规 1034 项，其中首次安装授权 17 项（持久 Install 绑定/保留身份/三类 grant 分离/Server 冻结候选及撤销）、数据修订 11 项、授权 34 项（含配置/普通 grant 严格分离、命名恢复及 64 次连续读取）、Server 发布权威/组合 33 项、Server 配置发布事务 34 项、Server 安装发布事务 32 项、Server 卸载发布事务 34 项、默认 DI 4 项、Mihomo 生命周期/观察/恢复边界 38 项、HTTP 10 项；YAML/配置路径策略 34 项覆盖规范化语义、合并优先级、锚点/标签/规模边界、TUN 派生、监听与凭据声明、资源路径、本地 provider 内层引用和特殊文件。Server 事务检查覆盖成功/补偿幂等、回执冲突、丢失已提交响应、待恢复补偿、未启动核对、镜像替换后的中断窗口、无关文件漂移、独立凭据撤销与启动恢复（空状态/补偿/busy 重试/人工处理）；使用真实加密文件/授权管道及模拟 Helper。共享配置事务 90 项另覆盖逐阶段失败、取消边界、跨动作阻塞、实例锁、损坏状态拒绝与关账，并以子进程在切换点直接退出验证重启恢复。Server 测试的 `--proxy-configuration-only` 在同一主机通过现有配置激活/回滚回归。
- `TMPDIR=/var/tmp RelaxKonOS.ManagedRuntimes.Tests native-mihomo-systemd <1.19.10.gz> <1.19.30.gz>` 共 141 项：26 项归档/准备，39 项真实二进制配合模拟宿主的事务/补偿/恢复/卸载门禁，47 项 Helper 生命周期/配置入口、systemd 及本地 HTTP 转发，8 项 Server 配置发布编排配合真实服务的确认/响应丢失对账/幂等/原生拒绝补偿，6 项首次安装发布/丢失安装响应/启动确认/重放，11 项 Server 卸载发布/响应丢失/启动对账/镜像删除中断/保留材料重装，4 项原生沙箱隔离。首次安装另验证错误冻结计划授权不创建服务、候选撤销后补偿为未安装；配置专项验证真实监听变更/HTTP 转发、保留程序修订、停止后的数据快照、FIFO 导致快照中途失败后的补偿、候选授权撤销后的配置/数据恢复、旧授权撤销时停止并保留事务、以新通道恢复原事务，以及停止服务发布时保留开机启动。高频显式重启曾实测触发 systemd start-limit-hit；固定宿主在核验归属的显式启动中处理失败锁存，仅对实测限流结果重试一次，不禁用自动重启限流。真实操作经 Helper 计划/执行/配置/恢复入口与逐操作的类型化授权通道，使用隔离签名目录及已发布配置夹具；Helper 入口在测试进程内调用，未覆盖独立 Helper 进程传输或默认生产 HTTP/台账路径。另覆盖安装后不启动/不启用开机启动、1.19.10→1.19.30 更新、同版本修复、回退、数据隔离、独立开机启动、错误控制器凭据、保留数据卸载/重装和删除数据卸载，以及实测阶段/无秘密回执。测试结束移除测试自有 unit 和运行时根。
- 不注册持久 Mihomo 服务的 `native-mihomo-archive` 命令执行前两组（65 项）；原生检查仍需 root/systemd 沙箱。`/tmp` 为不足 1 GiB 的 tmpfs，无法满足真实数据修订磁盘预检，因此真实归档验收使用磁盘上的 `/var/tmp`。

版本范围是配置能力声明，真实二进制证据仅覆盖上述两版；HTTP 混合监听转发不证明所有出站协议或 TUN 互通。

准备门禁阶段已将测试宿主升级至服务端包 `0.1.0-dev20261018-mr03`（Linux system 模式），安装器完成 Server `/healthz` 和 Guardian IPC 核验。TLS SAN 包含 `192.168.1.7`，沿用升级前证书；普通/管理员/root 文件访问范围均为 `/`，nftables 无规则。本节随后新增的事务/沙箱通过独立测试宿主执行，尚未接入该生产安装；部署与健康证据不替代 Mihomo 服务事务验收。

首次安装材料选择已由 `MihomoInstallationBootstrapService` 在发布共锁内实现并注册：首次生成当前设置的 DIRECT 基线、TUN 关闭且无 GEO/provider 资源；待发布重试与保留安装复用冻结/已确认材料，不重新生成凭据。测试包含启用 DNS 的基线，并通过两个真实版本的 systemd 专项；默认安装台账和客户端接线仍待完成。

卸载已增加 `MihomoRemovalPublicationService`：命名冻结计划与旧发布材料一起持久保存，成功须核对同一实例的实际成功回执、递增修订、移除状态及保留/删除配置身份，再保留材料或删除精确匹配的 Server 镜像和加密发布材料。失败只在原安装/配置实测恢复后补偿确认；响应丢失与镜像删除中断由启动恢复对账，不重跑卸载。应用拥有的设置和规范控制器凭据继续保留。默认 DI/启动恢复已注册；默认安装台账及客户端尚未切换。

MR-03 仍在实施：生产 `MihomoRuntimeManager` 尚用固定清单；新 Server/Helper 组合的实际配置/设置/HTTP 发布接线、GEO/provider/凭据资源的受控准备和完整性分发、TUN 网络恢复边界、更新/修复/回滚/卸载台账与客户端版本选择尚未完成，Windows 端到端未验收。当前实际配置或授权声明涉及网络切换时，适配器在停止现有服务之前拒绝；不能借普通程序更新绕过网络恢复。尚不能作为生产多版本更新交付，现有固定版本重装仍不能称为升级。

# 1. 文档目的

面向手机、电脑提供代理服务的应用另见 [代理服务端应用设计](RelaxKonOS.ProxyServer.Design.md)（sing-box，尚未实现）。本文中的引擎扩展指宿主出站代理管理，不包含该独立应用的入站、代理使用者和订阅发布模型。

本文定义代理管理器的职责、接口与安全边界：

```text
Proxy Manager
代理管理器
```

该模块负责在 RelaxKonOS 所管理的当前主机上安装、配置、启动、停止、监控和升级代理核心，并通过 RelaxKonOS Avalonia 客户端提供完整管理 UI。

第一阶段仅正式支持：

```text
Mihomo
```

但架构必须允许未来增加：

```text
sing-box
Xray
其他 headless proxy core
```

禁止把模块实现成：

```text
MihomoManager
ClashManager
```

整个功能必须围绕：

```text
IProxyEngine
```

建立抽象。

Mihomo 只是第一种 Engine。

---

# 2. RelaxKonOS 既有架构约束

实现过程中必须遵循 RelaxKonOS 已确定的架构，而不是为了 Proxy Manager 建立第二套体系。

主要约束：

```text
Client
    Avalonia
    MVVM
    RelaxKonOS-owned workspace/modal infrastructure

Server
    .NET 10
    Windows + Linux

Communication
    RelaxKonOS API

Platform abstraction
    Windows/Linux 差异封装在 Server

Privilege
    RelaxKonOS 统一权限系统
    RelaxKonOS 统一 elevation workflow
```

Avalonia 是 RelaxKonOS 的主要客户端实现。

Flutter 客户端即使存在，也不得影响本模块的领域模型和 Server API 设计。

本规范主要要求：

```text
RelaxKonOS.Client
RelaxKonOS.Server
RelaxKonOS.Shared / Contracts
RelaxKonOS.Helper（如现有）
```

---

# 3. 核心设计原则

Proxy Manager 必须遵循以下原则。

## 3.1 Client 永远不直接连接 Mihomo

禁止：

```text
Avalonia
    │
    └── http://server:9090
             │
             ▼
          Mihomo
```

正确结构：

```text
Avalonia
    │
    │ RelaxKonOS API
    ▼
RelaxKonOS.Server
    │
    │ localhost / local IPC
    ▼
Mihomo
```

Mihomo Controller 默认只允许本机访问。

例如：

```yaml
external-controller: 127.0.0.1:9090
```

或者未来 Windows 可考虑：

```text
Named Pipe
```

Linux 可考虑：

```text
Unix Domain Socket
```

RelaxKonOS Client 不应知道 Mihomo Controller secret。

---

# 4. 总体架构

目标结构：

```text
┌─────────────────────────────────────┐
│          RelaxKonOS Avalonia          │
│                                     │
│ Proxy Manager                       │
│                                     │
│ Overview                            │
│ Proxies                             │
│ Profiles                            │
│ Rules                               │
│ Connections                         │
│ DNS                                 │
│ Logs                                │
│ Settings                            │
└───────────────────┬─────────────────┘
                    │
             RelaxKonOS API
                    │
                    ▼
┌─────────────────────────────────────┐
│          RelaxKonOS.Server            │
│                                     │
│ ProxyManager                        │
│                                     │
│ ├── ProxyEngineManager              │
│ ├── ProxyRuntimeManager             │
│ ├── ProxyProfileManager             │
│ ├── ProxySubscriptionManager        │
│ ├── ProxyConnectionManager          │
│ ├── ProxyRoutingManager             │
│ ├── ProxyDnsManager                 │
│ ├── ProxyRecoveryManager            │
│ ├── ProxySecurityManager            │
│ └── ProxyAuditService               │
│                                     │
│             IProxyEngine            │
│                    │                │
│        ┌───────────┴──────────┐     │
│        ▼                      ▼     │
│  MihomoEngine          future engine│
└────────┬────────────────────────────┘
         │
         │ localhost API
         ▼
┌─────────────────────────────────────┐
│              Mihomo                 │
│                                     │
│ TUN / DNS / Rules / Proxy           │
└───────────────────┬─────────────────┘
                    │
                    ▼
              Operating System
```

---

# 5. TUN 是一级功能

本模块不得按照传统桌面 Clash GUI 的思路：

```text
System Proxy = main
TUN = optional advanced feature
```

RelaxKonOS 的设计应按照：

```text
TUN = primary server-wide proxy mode
Listener Proxy = secondary mode
RelaxKonOS-only Proxy = scoped mode
```

定义以下运行模式：

```csharp
public enum ProxyOperatingMode
{
    Tun,
    ListenerOnly,
    RelaxKonOSOnly
}
```

第一阶段至少实现：

```text
Tun
ListenerOnly
```

RelaxKonOSOnly 可以第二阶段实现。

---

# 6. Mihomo TUN 基础配置

初始生成配置可以采用：

```yaml
mode: rule

external-controller: 127.0.0.1:9090

tun:
  enable: true
  stack: mixed
  auto-route: true
  auto-detect-interface: true

dns:
  enable: true
```

注意：

这只是配置生成器的基础模板。

不得直接硬编码成为不可修改配置。

Mihomo 当前 TUN 支持 Windows 和 Linux；`auto-route` 可以自动将流量路由进入 TUN。Linux 还支持 `auto-redirect`，该功能依赖 `auto-route`。citeturn938106search3turn938106search4

因此平台能力模型必须存在：

```csharp
public sealed record ProxyPlatformCapabilities
{
    public bool SupportsTun { get; init; }

    public bool SupportsAutoRoute { get; init; }

    public bool SupportsAutoRedirect { get; init; }

    public bool SupportsDnsHijack { get; init; }

    public bool SupportsNamedPipeController { get; init; }

    public bool SupportsUnixSocketController { get; init; }
}
```

例如：

```text
Windows
    TUN                 YES
    auto-route          YES
    auto-redirect       NO

Linux
    TUN                 YES
    auto-route          YES
    auto-redirect       YES
```

UI 必须根据 capability 显示选项。

不得在 Avalonia 中判断：

```csharp
if (OperatingSystem.IsLinux())
```

平台判断属于 Server。

---

# 7. Mihomo 运行时生命周期

Windows 使用独立 SCM 服务持有 Mihomo。Server 保持 LocalService 身份，通过认证的本机命名管道请求固定生命周期动作；Helper 只管理服务，不持有 Mihomo 子进程。

```text
Windows SCM
    ↓
RelaxKonOSComponent-Mihomo-<scope>（LocalSystem 独立宿主）
    ↓
mihomo.exe
```

宿主发布目录复制到 `%ProgramData%\RelaxKonOS-Components\host\<hash>`，不依赖 Server/Helper 的安装目录。Helper 与 Server 共享 Mihomo 发布信任清单，Helper 独立校验官方 ZIP 并导入受保护的服务二进制。

独立宿主验证二进制摘要，以 Job Object 约束子进程树；Helper 停止、更新或卸载不终止独立服务。SCM 管理开机启动和失败恢复，Server 不获得通用提权执行能力。实现与隔离主机验收状态见 [独立服务进度](../services/RelaxKonOS.IndependentComponentServices.Progress.md)。

Linux 保持独立 systemd 服务：

```text
systemd
    ↓
mihomo.service
```

平台不强行共享相同的服务语义；两者都必须在 TUN 操作前后保留网络恢复机制。

---

# 8. Helper 的职责边界

RelaxKonOS 已经存在/计划存在权限提升体系。

Proxy Manager 不得把 Helper 扩展成：

```text
RelaxKonOS root shell daemon
```

或者：

```text
ExecuteAnythingAsRoot(command)
```

禁止提供类似：

```csharp
RunPrivilegedCommand(string command)
```

这样的通用接口。

---

# 9. Helper 只允许处理明确的特权操作

Proxy Manager 可以申请以下明确操作：

```text
InstallProxyRuntime
RemoveProxyRuntime

InstallProxyService
RemoveProxyService

StartProxyService
StopProxyService
RestartProxyService

ReplaceProxyBinary

WriteProtectedProxyConfiguration

RestoreNetworkConfiguration

RepairProxyService

SetProxyServiceStartup
```

对应接口必须是强类型：

```csharp
Task InstallProxyServiceAsync(...);

Task RemoveProxyServiceAsync(...);

Task StartProxyServiceAsync(...);

Task StopProxyServiceAsync(...);

Task RepairProxyNetworkAsync(...);
```

不能变成：

```csharp
Task ExecuteAsync(string executable, string arguments);
```

---

# 10. 日常运行不应频繁触发提权

理想生命周期：

第一次：

```text
User
  ↓
Enable TUN
  ↓
RelaxKonOS detects Mihomo not installed
  ↓
Permission check
  ↓
Elevation request
  ↓
User approval
  ↓
Helper
  ↓
Install Mihomo
Install system service
Create protected directories
Initialize config
  ↓
Done
```

以后：

```text
User
  ↓
Enable / Disable
  ↓
RelaxKonOS.Server
  ↓
Service Manager
  ↓
Mihomo
```

不应该每次：

```text
Enable TUN
    ↓
UAC / sudo password
```

运行时安装完成后，Linux 由 systemd 持续运行；Windows 由长期运行的
`RelaxKonOS.Server` 进程宿主持续管理。

---

# 11. RelaxKonOS 权限 ≠ OS 权限

必须保留两层权限。

```text
RelaxKonOS authorization
            +
OS privilege/elevation
```

即使 Mihomo 已经以：

```text
root
LocalSystem
```

运行，也不能意味着任意 RelaxKonOS 用户都可以控制它。

建议能力：

```text
proxy.read

proxy.manage

proxy.profile.read
proxy.profile.manage

proxy.subscription.read
proxy.subscription.manage

proxy.connection.read
proxy.connection.close

proxy.rules.read
proxy.rules.manage

proxy.tun.read
proxy.tun.manage

proxy.runtime.read
proxy.runtime.manage

proxy.recovery.execute
```

其中危险权限：

```text
proxy.tun.manage
proxy.runtime.manage
proxy.recovery.execute
```

必须经过 RelaxKonOS Server authorization。

---

# 12. Built-in App 权限模型

Proxy Manager 是 RelaxKonOS：

```text
Built-in Application
```

因此不采用第三方 Installed App 的普通授权流程。

但：

```text
Built-in
```

不等于：

```text
Unlimited permissions
```

Built-in App 可以声明其系统能力：

```text
Network.Proxy.Read
Network.Proxy.Manage
Network.Proxy.Tun
Network.Proxy.Runtime
```

最终权限仍由：

```text
Authenticated RelaxKonOS user
    ↓
role / permission
    ↓
Server authorization
```

决定。

Client 不负责最终授权。

---

# 13. 配置文件不能完全结构化重写

不要尝试第一版把整个 Mihomo YAML 转换成 RelaxKonOS DTO。

原因：

Mihomo 配置格式：

```text
proxies
proxy-groups
rules
rule-providers
proxy-providers
dns
tun
sniffer
hosts
listeners
```

非常复杂，而且会持续演化。

推荐：

```text
Raw Configuration
        +
RelaxKonOS Managed Overlay
```

---

# 14. Profile 模型

例如：

```csharp
public sealed record ProxyProfile
{
    public Guid Id { get; init; }

    public string Name { get; init; } = "";

    public string EngineId { get; init; } = "mihomo";

    public string ConfigFile { get; init; } = "";

    public bool Managed { get; init; }

    public Guid? SubscriptionId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}
```

RelaxKonOS 管理：

```text
profile metadata
subscription relation
active profile
runtime state
managed TUN overlay
managed controller configuration
```

Mihomo 自己继续管理完整 YAML。

---

# 15. 配置修改流程必须事务化

沿用 RelaxKonOS 对系统配置的标准策略：

```text
Read
 ↓
Validate
 ↓
Backup
 ↓
Write temporary file
 ↓
Validate new configuration
 ↓
Commit
 ↓
Reload / Restart
 ↓
Health check
```

如果失败：

```text
Rollback
 ↓
Restart
 ↓
Health check
```

禁止：

```text
直接覆盖 config.yaml
然后希望 Mihomo 能启动
```

---

# 16. Mihomo 配置验证

更新配置前调用 Mihomo 自身的配置验证能力。

抽象：

```csharp
public interface IProxyConfigurationValidator
{
    Task<ProxyConfigurationValidationResult> ValidateAsync(
        ProxyEngineRuntime runtime,
        string configuration,
        CancellationToken cancellationToken);
}
```

如果失败：

```text
do not commit
```

返回：

```csharp
public sealed record ProxyConfigurationValidationResult
{
    public bool IsValid { get; init; }

    public IReadOnlyList<ProxyConfigurationError> Errors { get; init; }
}
```

---

# 17. 配置目录

## Windows

建议：

```text
C:\ProgramData\RelaxKonOS\Proxy\
```

结构：

```text
Proxy\
├── engines\
│   └── mihomo\
│       ├── current\
│       └── versions\
│
├── profiles\
│
├── subscriptions\
│
├── runtime\
│
├── backups\
│
├── logs\
│
└── state\
```

---

# 18. Linux 目录

推荐遵循 Linux 目录语义：

```text
/etc/relaxkonos/proxy/

/var/lib/relaxkonos/proxy/

/var/log/relaxkonos/proxy/

/opt/relaxkonos/proxy/
```

例如：

```text
/etc/relaxkonos/proxy/
    configuration metadata

/var/lib/relaxkonos/proxy/
    profiles
    subscriptions
    runtime state
    backups

/var/log/relaxkonos/proxy/
    logs

/opt/relaxkonos/proxy/engines/
    mihomo binary
```

具体目录应通过已有 RelaxKonOS PlatformPaths abstraction 实现。

不得在业务代码中散布绝对路径。

---

# 19. Engine 抽象

创建：

```csharp
public interface IProxyEngine
{
    string EngineId { get; }

    string DisplayName { get; }

    Task<ProxyEngineCapabilities> GetCapabilitiesAsync(
        CancellationToken cancellationToken);

    Task<ProxyRuntimeStatus> GetStatusAsync(
        CancellationToken cancellationToken);

    Task ValidateConfigurationAsync(
        string configPath,
        CancellationToken cancellationToken);

    Task ReloadAsync(
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ProxyGroup>> GetGroupsAsync(
        CancellationToken cancellationToken);

    Task SelectProxyAsync(
        string groupName,
        string proxyName,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ProxyConnection>> GetConnectionsAsync(
        CancellationToken cancellationToken);

    Task CloseConnectionAsync(
        string connectionId,
        CancellationToken cancellationToken);
}
```

生命周期安装不要完全塞进 `IProxyEngine`。

建议单独：

```csharp
IProxyRuntimeManager
```

因为：

```text
Engine API
```

和：

```text
binary lifecycle
```

是两个领域。

---

# 20. Runtime Manager

```csharp
public interface IProxyRuntimeManager
{
    Task<ProxyRuntimeInfo> GetInstalledRuntimeAsync(
        string engineId,
        CancellationToken cancellationToken);

    Task InstallAsync(...);

    Task UpdateAsync(...);

    Task RollbackAsync(...);

    Task UninstallAsync(...);

    Task VerifyIntegrityAsync(...);
}
```

必须支持：

```text
Managed Runtime
External Runtime
```

---

# 21. Managed Runtime

Managed Runtime 表示：

```text
RelaxKonOS download
RelaxKonOS verify
RelaxKonOS install
RelaxKonOS update
RelaxKonOS rollback
RelaxKonOS remove
```

RelaxKonOS 必须保存：

```text
engine
version
architecture
download source
checksum
install time
previous version
```

---

# 22. External Runtime

外部版本探测在启动前记录原操作和执行者身份。当前 Proxy 代次持有请求及清理责任，取消或超时后仍等待原进程树退出、标准输出和标准错误排空。清理缺少确证时保留原记录，后续探测返回 503。Linux 专属环境已验证仅 Server 中断时原执行者可自行排空。重启后的 Server 缺少原退出见证时仍维持门禁。专属 Linux 已确认 PID 1 能保存固定执行者的原 invocation 终态，正常版本响应会核对原操作 ID。固定执行者区分派发前退出与派发后排空。Linux 系统模式经认证 Helper 派发固定宿主单元。Server 核对原 PID、UID 与启动时刻后，经专属 Unix 连接把版本探测路径交给同 UID 执行者。宿主确认原执行者正常退出且原 cgroup 已排空后，在释放原单元前封存可信终态。启用重启后的探测请求可以按已绑定的原 ID 对账；触发对账的请求仍返回 503。Server 存活时丢失宿主派发终帧，原请求关闭执行连接并持有租约，按原 ID 核验后仍返回 503。只有 Helper 持久登记、原执行者的未派发终态及原 cgroup 排空都能核验时，才清理原门禁。原登记或终态缺失时继续待核验。受管安装、发布和 TUN 恢复继续由各自原台账负责。[探测实测](../architecture/server-module-evidence/Proxy-Observation.md#外部-mihomo-版本探测的独占执行与重启门禁)

允许管理员指定：

```text
mihomo
```

已由操作系统安装。

例如 Linux：

```text
/usr/bin/mihomo
```

RelaxKonOS 只进行：

```text
detect
validate
control
```

不得擅自：

```text
overwrite
upgrade
uninstall
```

External Runtime UI：

```text
Runtime

Type
External

Path
/usr/bin/mihomo

Version
1.x.x

Managed updates
Unavailable
```

---

# 23. Runtime 下载安全

禁止：

```text
download latest
execute immediately
```

Managed Runtime 必须：

```text
Download
 ↓
Verify expected artifact
 ↓
Verify checksum
 ↓
Write versioned directory
 ↓
Validate executable
 ↓
Atomic switch current runtime
```

失败：

```text
keep current runtime
```

更新必须支持 rollback。

---

# 24. 不修改 Windows Defender

RelaxKonOS 不得为了 Mihomo：

```text
disable Defender
add global Defender exclusion
disable SmartScreen
```

如果操作系统阻止某个二进制：

RelaxKonOS 应显示诊断信息。

不能偷偷修改安全策略。

---

# 25. Mihomo Controller

Controller 必须默认为 local-only。

建议：

```yaml
external-controller: 127.0.0.1:9090
secret: "<generated>"
```

secret：

```text
Server only
```

不得返回 Client。

REST 调用：

```text
Avalonia
    ↓
RelaxKonOS
    ↓
Mihomo
```

RelaxKonOS Server 提供自己的 DTO。

不得直接：

```text
return mihomo json
```

给 Client。

---

# 26. Controller Secret

Secret：

```text
randomly generated
minimum sufficient entropy
protected on disk
never logged
never returned through normal API
```

例如：

```csharp
ISecretStore
```

管理。

Client UI 永远不需要展示。

---

# 27. TUN 网络安全是最高优先级

远程服务器最大的风险不是代理失败。

而是：

```text
启用 TUN
    ↓
route changed
    ↓
RelaxKonOS connection enters proxy
    ↓
proxy unavailable
    ↓
RelaxKonOS disconnected
    ↓
server unreachable
```

因此必须实现：

```text
Management Traffic Protection
```

作为 TUN 的核心基础设施。

---

# 28. Management Traffic Protection

默认必须保护：

```text
Loopback

RelaxKonOS Server listening endpoints

active RelaxKonOS client source

default gateway

local LAN

configured management network

SSH management path

RDP management path
```

具体哪些流量可安全旁路需要由平台层计算。

不要仅靠 UI 写几个固定 CIDR。

---

# 29. Active Session Protection

Server 应知道当前 RelaxKonOS Session：

```text
RemoteAddress
LocalAddress
LocalPort
Protocol
```

启用 TUN 前生成：

```text
ManagementRouteSnapshot
```

至少保存：

```csharp
public sealed record ManagementRouteSnapshot
{
    public IPAddress ClientAddress { get; init; }

    public IPAddress ServerAddress { get; init; }

    public IPAddress? Gateway { get; init; }

    public string? InterfaceId { get; init; }

    public DateTimeOffset CapturedAt { get; init; }
}
```

TUN activation plan 应验证：

```text
current management route will remain reachable
```

---

# 30. 不可删除的 System Bypass

规则层可以展示：

```text
System Rules
```

例如：

```text
RelaxKonOS Management
DIRECT

Loopback
DIRECT

LAN
DIRECT
```

这些规则必须：

```text
non-editable by default
```

高级管理员可以关闭保护，但必须：

```text
explicit warning
explicit privilege
audit event
```

第一版甚至可以完全不允许关闭。

安全优先。

---

# 31. TUN 启动流程

禁止：

```text
change route
start proxy
```

正确顺序：

```text
Validate profile
 ↓
Validate runtime
 ↓
Check service
 ↓
Check controller availability
 ↓
Resolve outbound interface
 ↓
Capture network snapshot
 ↓
Generate protected TUN config
 ↓
Persist recovery marker
 ↓
Start / Reload Mihomo
 ↓
Wait for controller
 ↓
Wait for TUN
 ↓
Verify proxy outbound
 ↓
Verify RelaxKonOS management connectivity
 ↓
Mark TUN Active
```

---

# 32. Recovery Marker

在改变网络配置之前写：

```text
proxy-network-recovery.json
```

至少包含：

```text
previous runtime state
previous profile
previous route information
previous DNS information
activation timestamp
operation id
```

如果 RelaxKonOS.Server 在启动时检测：

```text
unfinished activation marker
```

必须进入：

```text
Recovery evaluation
```

不得直接忽略。

---

# 33. 自动恢复

以下情况考虑执行自动 rollback：

```text
Mihomo fails to start

Controller unavailable

TUN interface unavailable

default route invalid

health check fails

management route validation fails
```

流程：

```text
Stop proxy
 ↓
Restore previous config
 ↓
Restore network
 ↓
Start previous state
 ↓
Verify
```

---

# 34. Emergency Disable

必须提供独立操作：

```text
Emergency Disable TUN
```

作用：

```text
Disable Mihomo TUN
Restore networking
Restore DNS
Restore safe route
Keep profiles intact
```

该操作不等价于：

```text
Uninstall Mihomo
```

API：

```text
POST /api/proxy/recovery/disable-tun
```

需要：

```text
proxy.recovery.execute
```

权限。

---

# 35. Server 启动自检

RelaxKonOS.Server 启动时检查：

```text
Mihomo runtime running?
Controller reachable?
TUN expected?
TUN exists?
configuration state consistent?
unfinished operation?
recovery marker?
runtime version?
```

产生：

```csharp
ProxyHealthState
```

---

# 36. 状态模型

禁止只使用：

```text
Running
Stopped
```

使用：

```csharp
public enum ProxyRuntimeState
{
    NotInstalled,

    Installing,

    Stopped,

    Starting,

    Running,

    Reloading,

    Stopping,

    Updating,

    Recovering,

    Degraded,

    Failed
}
```

TUN 独立：

```csharp
public enum ProxyTunState
{
    Disabled,

    Enabling,

    Enabled,

    Disabling,

    Recovering,

    Failed
}
```

这样允许：

```text
Mihomo Running
TUN Failed
```

而不是错误地把整个 Engine 标记为 stopped。

---

# 37. Health 状态

定义：

```csharp
public sealed record ProxyHealth
{
    public ProxyRuntimeState RuntimeState { get; init; }

    public ProxyTunState TunState { get; init; }

    public bool ControllerReachable { get; init; }

    public bool NetworkReachable { get; init; }

    public bool ManagementRouteSafe { get; init; }

    public string? ErrorCode { get; init; }
}
```

---

# 38. 错误必须稳定编码

API 不应只返回：

```text
"Failed"
```

例如：

```text
PROXY_RUNTIME_NOT_INSTALLED

PROXY_CONFIG_INVALID

PROXY_SERVICE_START_FAILED

PROXY_CONTROLLER_UNAVAILABLE

PROXY_TUN_CREATE_FAILED

PROXY_TUN_PERMISSION_REQUIRED

PROXY_ROUTE_CONFLICT

PROXY_DNS_CONFIGURATION_FAILED

PROXY_MANAGEMENT_ROUTE_UNSAFE

PROXY_RUNTIME_INTEGRITY_FAILED

PROXY_RECOVERY_REQUIRED
```

Avalonia 根据 ErrorCode 国际化。

Server message 主要用于诊断。

---

# 39. API 设计

建议前缀：

```text
/api/proxy
```

---

# 40. Overview API

```http
GET /api/proxy/status
```

返回：

```json
{
  "engine": "mihomo",
  "runtimeState": "Running",
  "tunState": "Enabled",
  "profile": "Default",
  "mode": "Rule",
  "version": "...",
  "uploadBytesPerSecond": 0,
  "downloadBytesPerSecond": 0,
  "activeConnections": 0
}
```

---

# 41. Runtime API

```text
GET    /api/proxy/runtime

POST   /api/proxy/runtime/install

POST   /api/proxy/runtime/update

POST   /api/proxy/runtime/rollback

DELETE /api/proxy/runtime
```

Runtime mutations：

```text
proxy.runtime.manage
```

---

# 42. Lifecycle API

```text
POST /api/proxy/start

POST /api/proxy/stop

POST /api/proxy/restart
```

---

# 43. TUN API

```text
GET  /api/proxy/tun

POST /api/proxy/tun/enable

POST /api/proxy/tun/disable
```

Enable 请求建议：

```json
{
  "profileId": "...",
  "managementProtection": true
}
```

第一版：

```text
managementProtection
```

应始终强制为 true。

字段只是为未来扩展保留时，也不要允许客户端关闭。

---

# 44. Profiles API

```text
GET    /api/proxy/profiles

GET    /api/proxy/profiles/{id}

POST   /api/proxy/profiles

PUT    /api/proxy/profiles/{id}

DELETE /api/proxy/profiles/{id}

POST   /api/proxy/profiles/{id}/activate

POST   /api/proxy/profiles/{id}/validate
```

---

# 45. Groups / Nodes

```text
GET /api/proxy/groups
```

返回：

```csharp
ProxyGroupDto
{
    Name
    Type
    Selected
    Proxies[]
}
```

切换：

```text
POST /api/proxy/groups/{group}/select
```

Body：

```json
{
  "proxy": "..."
}
```

---

# 46. Connections

```text
GET    /api/proxy/connections

DELETE /api/proxy/connections/{id}

DELETE /api/proxy/connections
```

Avalonia 应支持实时刷新。

如果 RelaxKonOS 已有 WebSocket / streaming infrastructure：

复用。

不要专门建立另一套 socket framework。

---

# 47. Logs

```text
GET /api/proxy/logs
```

实时日志：

优先复用 RelaxKonOS 已存在的：

```text
event stream
websocket
streaming API
```

禁止建立：

```text
ProxyWebSocketManager
```

如果 RelaxKonOS 已有统一 event transport。

---

# 48. 日志脱敏

以下内容禁止进入普通日志：

```text
subscription URL token

Authorization

Mihomo controller secret

proxy password

UUID

private key

WireGuard private key

authentication header
```

定义统一：

```text
ProxyLogSanitizer
```

所有：

```text
Mihomo logs
HTTP logs
audit detail
exception detail
```

通过 sanitizer。

---

# 49. Subscription

Subscription 是敏感数据。

模型：

```csharp
public sealed record ProxySubscription
{
    public Guid Id { get; init; }

    public string Name { get; init; } = "";

    public SecretReference UrlSecret { get; init; }

    public DateTimeOffset? LastUpdated { get; init; }

    public TimeSpan? UpdateInterval { get; init; }

    public bool Enabled { get; init; }
}
```

API 不返回原 URL。

返回：

```text
https://example.com/********
```

或者：

```text
Configured
```

---

# 50. Subscription 更新流程

```text
Download
 ↓
Validate HTTP response
 ↓
Parse / identify config
 ↓
Validate Mihomo configuration
 ↓
Backup current profile
 ↓
Commit
 ↓
Reload
 ↓
Health check
 ↓
Rollback on failure
```

禁止下载后直接覆盖当前配置。

---

# 51. DNS

TUN 模式必须把 DNS 作为独立状态显示。

Avalonia：

```text
DNS

Status
Enabled

Mode
Fake IP / Redir Host / ...

Hijack
Enabled

Listen
...

Cache
...
```

第一版不需要完整实现所有 Mihomo DNS 参数编辑。

采用：

```text
Common Settings
+
Advanced Raw Config
```

---

# 52. Windows 特殊实现

创建：

```text
IProxyPlatformService
```

Windows：

```text
WindowsProxyPlatformService
```

负责：

```text
Windows Service integration

network adapter inspection

route snapshot

DNS snapshot

management route validation

TUN diagnostics

firewall diagnostics
```

不要把：

```text
sc.exe
netsh
PowerShell
```

散落在业务层。

---

# 53. Linux 特殊实现

Linux：

```text
LinuxProxyPlatformService
```

负责：

```text
systemd

ip route

ip rule

nftables / iptables diagnostics

DNS environment

network interface detection

TUN availability
```

Mihomo 当前 `auto-redirect` 仅 Linux 可用，并且依赖 `auto-route`。citeturn938106search3turn938106search4

UI 只有在 Server capability 返回：

```text
SupportsAutoRedirect = true
```

才显示。

---

# 54. Linux TUN 检测

检查：

```text
/dev/net/tun
```

存在性。

必要时验证系统是否允许创建 TUN。

容器环境应返回：

```text
Unsupported
```

或：

```text
PrivilegeMissing
```

而不是简单显示：

```text
Failed
```

---

# 55. Windows TUN 诊断

Server 至少能够区分：

```text
runtime missing

service permission failure

TUN adapter creation failure

firewall interference

route failure
```

Mihomo 官方当前文档对 Windows TUN 防火墙场景也明确要求确保核心程序允许通过防火墙。citeturn938106search3

RelaxKonOS 可以提供诊断提示。

不得未经明确设计自动：

```text
disable firewall
```

---

# 56. Firewall 集成边界

Proxy Manager 第一阶段：

```text
detect
diagnose
recommend
```

而不是：

```text
automatically rewrite firewall
```

未来如需要修改防火墙：

必须调用 RelaxKonOS 已存在/未来的 Firewall Manager。

不能：

```text
Proxy Manager
    ↓
直接写 nftables
```

形成另一套 firewall subsystem。

---

# 57. Route 操作边界

同样：

Proxy Manager 可以拥有：

```text
route safety abstraction
```

但不要演化成第二套 Network Manager。

公共网络能力应逐渐下沉：

```text
RelaxKonOS.Network
```

Proxy Manager 调用它。

---

# 58. Avalonia 页面结构

导航：

```text
Network
├── Interfaces
├── Firewall
├── DNS
└── Proxy
```

Proxy 内：

```text
Overview

Profiles

Proxies

Rules

Connections

DNS

Logs

Settings
```

---

# 59. Overview 页面

建议布局：

```text
┌───────────────────────────────────────────────┐
│ Proxy                                         │
│                                               │
│ ● Running                                     │
│                                               │
│ Engine      Mihomo                            │
│ Version     x.x.x                             │
│ Profile     Default                           │
│ Mode        Rule                              │
│                                               │
│ TUN         Enabled                           │
│ DNS         Healthy                           │
│ Route       Protected                         │
│                                               │
│ ↓ 42.8 MB/s        ↑ 5.2 MB/s                 │
│                                               │
│ Connections         128                       │
│                                               │
│ [Stop] [Restart]                              │
└───────────────────────────────────────────────┘
```

---

# 60. TUN 状态卡片

必须单独展示：

```text
TUN

Status
Enabled

Interface
Mihomo

Stack
Mixed

Auto Route
Enabled

Management Protection
Enabled

Outbound Interface
eth0

[Disable TUN]
```

失败时：

```text
TUN
Failed

Management route could not be protected.

[View Details]
[Emergency Restore]
```

---

# 61. 节点页

```text
Proxy Groups

GLOBAL
  Japan-01            42ms
  Japan-02            65ms
  Singapore-01        88ms

AUTO
  Selected: Japan-01
```

功能：

```text
Select
Latency test
Search
Filter
```

不要第一阶段重复实现 MetaCubeXD 所有高级功能。

---

# 62. Connections 页面

字段：

```text
Host

Source

Destination

Network

Rule

Chain

Upload

Download

Start Time
```

支持：

```text
Search
Filter
Close connection
Close all
```

---

# 63. Profile 页面

列表：

```text
Default
Subscription
Custom
```

编辑仍然使用 RelaxKonOS 已有的：

```text
custom desktop modal
```

不能突然使用系统原生对话框。

---

# 64. 创建 Profile Modal

字段：

```text
Name

Source
○ Local Configuration
○ Subscription

Engine
Mihomo
```

如果 local：

```text
configuration editor
```

如果 subscription：

```text
URL
update interval
```

---

# 65. 删除确认

使用 RelaxKonOS modal infrastructure：

```text
Delete Profile?

Default

This operation does not uninstall Mihomo.

[Cancel]
[Delete]
```

如果删除 active profile：

必须阻止或者要求先切换。

不要静默切换。

---

# 66. Settings 页面

建议：

```text
Runtime

Engine
Mihomo

Runtime type
Managed

Version
...

[Check Update]
[Rollback]
```

然后：

```text
Startup

Start proxy with system
ON

Enable TUN automatically
ON
```

然后：

```text
TUN

Stack
Mixed

Auto Route
ON

Auto Detect Interface
ON

Auto Redirect
ON      Linux only
```

然后：

```text
Safety

Management Traffic Protection
ON
Locked
```

---

# 67. Advanced Configuration

必须允许高级用户查看：

```text
Raw Mihomo YAML
```

但保存前：

```text
validate
backup
commit
reload
health check
```

UI：

```text
Advanced Configuration

[Editor]

[Validate]

[Save & Reload]
```

---

# 68. MVVM 结构

例如：

```text
Features/
└── Proxy/
    ├── Views/
    ├── ViewModels/
    ├── Models/
    ├── Services/
    ├── Repositories/
    └── Navigation/
```

不要：

```text
ProxyPage.axaml.cs
3000 lines
```

ViewModel 也不要变成 god object。

建议：

```text
ProxyOverviewViewModel

ProxyProfilesViewModel

ProxyGroupsViewModel

ProxyConnectionsViewModel

ProxyDnsViewModel

ProxyLogsViewModel

ProxySettingsViewModel
```

---

# 69. Client Repository

```csharp
public interface IProxyRepository
{
    Task<ProxyOverview> GetOverviewAsync(...);

    Task StartAsync(...);

    Task StopAsync(...);

    Task RestartAsync(...);

    Task EnableTunAsync(...);

    Task DisableTunAsync(...);

    Task<IReadOnlyList<ProxyProfile>> GetProfilesAsync(...);

    ...
}
```

HTTP 实现：

```text
RemoteProxyRepository
```

ViewModel 不直接：

```text
HttpClient.GetAsync(...)
```

---

# 70. Localization

不得在代码中增加：

```csharp
"Enable TUN"
"Proxy failed"
```

作为最终 UI 文本。

遵循 RelaxKonOS 现有资源体系。

例如 key：

```text
proxy.title

proxy.status.running

proxy.status.stopped

proxy.tun.title

proxy.tun.enable

proxy.tun.disable

proxy.tun.managementProtection

proxy.error.routeUnsafe

proxy.recovery.emergencyDisable

proxy.runtime.install
```

---

# 71. Theme

所有界面：

```text
use existing RelaxKonOS theme resources
```

禁止 Proxy Manager：

```text
hard-coded color
hard-coded dark theme
hard-coded Clash color scheme
```

控件使用 RelaxKonOS 已有：

```text
Card
Button
Toggle
StatusBadge
Modal
Tab
DataGrid
```

若不存在，再建立通用组件。

不要建立：

```text
ProxyButton
ProxyCard
```

除非组件确实只适用于代理领域。

---

# 72. 审计

以下操作必须产生 Audit Event：

```text
Install runtime

Update runtime

Rollback runtime

Uninstall runtime

Start proxy

Stop proxy

Enable TUN

Disable TUN

Emergency restore

Change active profile

Modify configuration

Update subscription

Change proxy node

Close connections
```

尤其：

```text
Enable TUN
Disable TUN
Recovery
Runtime install/update
```

属于高价值事件。

---

# 73. Audit 信息

记录：

```text
User

Session

Host

Operation

Engine

Profile

Result

Timestamp

CorrelationId
```

禁止记录：

```text
subscription URL token
controller secret
proxy password
```

---

# 74. Operation / Correlation

长任务：

```text
Install

Update

TUN enable

Recovery
```

应使用统一 operation id。

例如：

```text
OperationId
```

Client 可查询进度。

不要通过 HTTP request 一直挂着几十秒。

如果 RelaxKonOS 已经有 Job/Operation infrastructure：

直接复用。

---

# 75. 安装流程

Managed Mihomo：

```text
User Install
 ↓
Check RelaxKonOS permission
 ↓
Resolve platform / architecture
 ↓
Download artifact
 ↓
Verify
 ↓
Elevation request if required
 ↓
Install versioned runtime
 ↓
Install OS service
 ↓
Create config
 ↓
Start without TUN first
 ↓
Controller health check
 ↓
Mark Installed
```

推荐第一次安装时：

```text
TUN OFF
```

安装成功后再执行独立：

```text
Enable TUN
```

这样容易区分：

```text
runtime problem
```

和：

```text
network problem
```

---

# 76. 启用 TUN 流程

```text
EnableTunCommand

1 authorization

2 validate runtime

3 validate profile

4 validate service

5 collect current network state

6 determine outbound interface

7 calculate management protection

8 validate route plan

9 write recovery marker

10 generate managed config overlay

11 apply configuration

12 start/reload Mihomo

13 wait controller

14 detect TUN interface

15 verify route

16 verify DNS

17 verify outbound network

18 verify RelaxKonOS management path

19 clear activation transaction

20 report Enabled
```

任何步骤失败：

进入：

```text
rollback
```

---

# 77. 禁用 TUN 流程

```text
1 authorization

2 write recovery transaction

3 disable TUN

4 reload Mihomo

5 wait TUN disappearance

6 verify OS routes

7 verify DNS

8 verify management route

9 clear transaction
```

---

# 78. Stop Proxy 与 Disable TUN 区别

必须定义清楚。

```text
Disable TUN
```

可以：

```text
keep Mihomo running
```

用于 Listener 模式。

而：

```text
Stop Proxy
```

代表：

```text
stop the managed Mihomo runtime
```

UI 不要混为同一个 toggle。

---

# 79. Startup

服务器重启后：

Linux 由 systemd 负责 Mihomo 启动；Windows 由 Server 的既有启动策略启动
`RelaxKonOS.Server`，再由其进程宿主恢复 Mihomo。

RelaxKonOS Server 启动之后：

```text
discover current state
```

而不是假设：

```text
RelaxKonOS stopped
=> Mihomo stopped
```

这是重要状态恢复原则。

---

# 80. Fail-safe Startup

如果配置显示：

```text
TUN expected enabled
```

但是 RelaxKonOS 检测：

```text
recovery marker exists
```

则优先：

```text
Recover
```

不要直接再次启用。

"TUN expected enabled" 必须由引擎自述（控制器读取的 `tun.enable`）决定，不能由恢复标记推导：标记只表达事务是否完成。未完成的标记一律要求恢复；已完成的标记若与引擎自述矛盾，视为运行时被事务之外的方式重配过，此时先执行完整恢复流程（关闭运行时 TUN 并确认受保护的管理路由），成功后才允许丢弃该标记并重新启用，失败则继续拒绝。

---

# 81. Engine Capability

定义：

```csharp
public sealed record ProxyEngineCapabilities
{
    public bool SupportsTun { get; init; }

    public bool SupportsRules { get; init; }

    public bool SupportsProxyGroups { get; init; }

    public bool SupportsConnections { get; init; }

    public bool SupportsDns { get; init; }

    public bool SupportsSubscriptions { get; init; }

    public bool SupportsReload { get; init; }
}
```

以后 sing-box 接入不允许修改 Avalonia 页面业务判断：

```text
if engine == mihomo
```

应该：

```text
if capability.SupportsConnections
```

---

# 82. 禁止 Engine 泄漏

以下类型禁止进入 Client：

```text
MihomoProxyGroupResponse

ClashConnection

MihomoConfig
```

必须转换：

```text
ProxyGroupDto

ProxyConnectionDto

ProxyProfileDto
```

这样第二 Engine 才不会污染 UI。

---

# 83. 第一阶段范围

必须实现：

```text
Proxy built-in app

Mihomo runtime detection

Managed Mihomo runtime

External Mihomo runtime

Install

Uninstall

Start

Stop

Restart

OS service integration

Mihomo controller integration

Status

TUN enable

TUN disable

TUN safety protection

Profile list

Profile activation

Raw YAML editing

Config validation

Proxy groups

Proxy selection

Connections

Logs

Basic DNS status

Recovery

Audit

Permissions
```

---

# 84. 第一阶段非目标

第一阶段不要实现：

```text
sing-box

Xray

full YAML visual editor

rule provider visual designer

proxy provider visual designer

full firewall management

full routing table editor

full DNS server manager

traffic statistics database

multi-host centralized proxy orchestration

automatic proxy purchase

subscription marketplace

MetaCubeXD clone
```

保持范围。

---

# 85. 第二阶段

以后可以增加：

```text
Subscriptions

automatic subscription refresh

latency testing

rule visualization

per-application integration

RelaxKonOS-only proxy

Git proxy

Docker proxy

APT proxy

system proxy integration
```

---

# 86. 第三阶段

实现：

```text
SingBoxEngine
```

用于验证：

```text
IProxyEngine abstraction
```

是否真正成立。

如果接入 sing-box 时需要大规模修改：

```text
Avalonia ViewModels
RelaxKonOS API
domain model
```

说明第一阶段 Engine abstraction 失败。

---

# 87. 单元测试

至少：

```text
ProxyRuntimeManagerTests

ProxyProfileManagerTests

ProxyConfigurationTransactionTests

ProxyRecoveryManagerTests

ProxyPermissionTests

ProxySecretSanitizerTests

MihomoEngineTests

ProxyRoutingProtectionTests
```

---

# 88. 配置事务测试

覆盖：

```text
valid config

invalid config

write failure

reload failure

controller timeout

health check failure

rollback success

rollback failure
```

---

# 89. TUN 安全测试

必须重点测试：

```text
remote client IP preserved

LAN preserved

gateway preserved

management route conflict detected

invalid outbound interface rejected

Mihomo crash during activation

RelaxKonOS.Server crash during activation

machine reboot during activation
```

---

# 90. Windows Integration Tests

覆盖：

```text
Windows Server

install service

remove service

start

stop

restart

TUN creation

route health

restart OS

runtime update

runtime rollback
```

---

# 91. Ubuntu Integration Tests

覆盖：

```text
systemd

headless Ubuntu

/dev/net/tun

TUN startup

auto-route

auto-redirect capability

restart OS

runtime update

runtime rollback
```

---

# 92. 无 UI 环境测试

Proxy Manager Server 功能不得依赖：

```text
desktop session

DISPLAY

DBus desktop session

Windows interactive user session
```

Ubuntu Server 无 GUI：

```text
must work
```

Windows Server 无 GUI：

```text
must work
```

Client 在另一台机器运行即可。

---

# 93. 安全要求

必须做到：

```text
Mihomo controller not exposed publicly

controller secret not returned to client

subscription secret encrypted/protected

logs sanitized

runtime verified

dangerous operations authorized

privileged operations strongly typed

TUN recovery available

management route protected
```

---

# 94. 禁止设计

Codex 不得实现：

## 禁止 1

```csharp
RunAsRoot(string command)
```

## 禁止 2

```text
Client -> Mihomo controller directly
```

## 禁止 3

```text
Mihomo Controller 0.0.0.0
```

默认暴露。

## 禁止 4

```text
Disable Windows Defender
```

## 禁止 5

```text
Disable firewall
```

## 禁止 6

```text
Enable TUN without recovery state
```

## 禁止 7

```text
Enable TUN without management traffic protection
```

## 禁止 8

```text
Store subscription token in normal log
```

## 禁止 9

```text
Hard-code OS commands throughout business layer
```

## 禁止 10

```text
Avalonia directly knows Mihomo JSON
```

---

# 95. Codex 实现方式

Codex 不得一次性重写 RelaxKonOS。

实施必须：

```text
incremental
reviewable
buildable
testable
```

每一个阶段完成后：

```text
build
test
```

再继续。

---

# 96. Codex 开始前检查

Codex 首先必须检查现有：

```text
solution structure

Server service architecture

authorization system

elevation/helper implementation

platform abstraction

service manager

HTTP API conventions

error response conventions

operation/job framework

audit framework

secret storage

localization

theme system

modal system

navigation

repository/service patterns
```

不得假设不存在。

如果已有：

```text
IServiceManager
```

必须复用。

不要创建：

```text
ProxyServiceManagerForWindows
```

重复已有基础设施。

---

# 97. 实现 Phase 0

仅调查，不进行大规模修改。

输出：

```text
docs/applications/RelaxKonOS.ProxyManager.Discovery.md
```

内容：

```text
Relevant projects

Existing abstractions

Reusable services

Permission system

Elevation path

Service management

Platform layer

UI conventions

Required new components

Potential conflicts
```

完成之后开始 Phase 1。

---

# 98. Phase 1：Domain + Contracts

实现：

```text
Proxy domain models

DTO

capabilities

runtime state

TUN state

error codes

interfaces
```

暂时：

```text
no UI
no Mihomo download
```

要求：

```text
build passes
tests pass
```

---

# 99. Phase 2：Mihomo Adapter

实现：

```text
MihomoEngine

Controller client

status

groups

select proxy

connections

logs

config validation
```

Controller：

```text
local only
```

测试 Adapter。

---

# 100. Phase 3：Runtime

实现：

```text
detect external Mihomo

managed runtime directory

install

service install

start

stop

restart

uninstall
```

Windows/Linux 分平台。

---

# 101. Phase 4：Profile

实现：

```text
profile metadata

active profile

config read

config validate

transaction write

backup

rollback
```

---

# 102. Phase 5：TUN

实现：

```text
network snapshot

management protection

recovery marker

enable

disable

health check

rollback

emergency restore
```

这是整个功能风险最高的 Phase。

不要与 UI 同时实现。

先 Server test。

---

# 103. Phase 6：API

实现：

```text
status

runtime

lifecycle

profiles

groups

connections

tun

recovery
```

全部：

```text
authorization protected
```

---

# 104. Phase 7：Avalonia

加入导航：

```text
Network
    Proxy
```

实现：

```text
Overview

Profiles

Proxies

Connections

Logs

Settings
```

遵循已有：

```text
MVVM

Repository

Theme

Localization

Modal
```

---

# 105. Phase 8：Audit + Security

完成：

```text
audit

secret masking

controller security

permission tests

runtime verification
```

---

# 106. Phase 9：Integration Tests

在：

```text
Windows

Ubuntu
```

执行实际 TUN 测试。

特别验证：

```text
启用 TUN 后 RelaxKonOS 当前连接不会断开
```

这是发布的必要条件。

---

# 107. Phase 10：Documentation

增加：

```text
docs/proxy/

architecture.md

mihomo.md

tun.md

recovery.md

security.md
```

用户文档：

```text
安装

启用

配置

TUN

恢复

故障排查
```

---

# 108. 验收条件

只有同时满足以下条件才视为第一阶段完成。

## Runtime

```text
[ ] Windows 可以安装 Mihomo

[ ] Ubuntu 可以安装 Mihomo

[ ] 可以使用 External Runtime

[ ] 可以 Start

[ ] 可以 Stop

[ ] 可以 Restart

[ ] 可以 Update

[ ] Update 失败不会破坏现有版本
```

## TUN

```text
[ ] Windows TUN 可用

[ ] Ubuntu TUN 可用

[ ] Enable TUN 有权限检查

[ ] Disable TUN 正常

[ ] management protection 生效

[ ] TUN 失败能够 rollback

[ ] 有 Emergency Restore
```

## Remote Management

```text
[ ] 开启 TUN 后 RelaxKonOS 当前连接保持可用

[ ] Client 不直接访问 Mihomo

[ ] Controller 不暴露公网

[ ] Controller secret 不返回 Client
```

## Profiles

```text
[ ] 创建

[ ] 编辑

[ ] Validate

[ ] Activate

[ ] Delete

[ ] Rollback
```

## Proxy

```text
[ ] 查看 groups

[ ] 查看 nodes

[ ] 选择 node

[ ] 查看 connections

[ ] close connection

[ ] 查看 logs
```

## Security

```text
[ ] subscription secret protected

[ ] logs sanitized

[ ] Runtime verified

[ ] privileged API strongly typed

[ ] authorization tests pass
```

## UI

```text
[ ] Avalonia MVVM

[ ] Existing RelaxKonOS Theme

[ ] Existing localization

[ ] Existing modal system

[ ] No Mihomo-specific DTO leaks into UI
```

---

# 109. Definition of Done

Proxy Manager 的第一阶段最终体验应为：

```text
RelaxKonOS
    ↓
Network
    ↓
Proxy
```

管理员可以：

```text
Install Mihomo

Choose profile

Start proxy

Enable TUN

Select proxy node

Inspect connections

Inspect logs

Restart

Disable TUN

Recover network
```

在：

```text
Windows
Ubuntu
```

均可完成。

服务器本身不要求存在 GUI。

---

# 110. 最终架构目标

最终关系必须保持：

```text
RelaxKonOS Avalonia
        │
        │ RelaxKonOS API
        ▼
RelaxKonOS.Server
        │
        ├── Authorization
        ├── Audit
        ├── Proxy Domain
        ├── Runtime Management
        ├── Network Safety
        └── Platform Abstraction
                 │
                 ▼
            IProxyEngine
                 │
                 ▼
              Mihomo
                 │
                 ▼
                TUN
                 │
                 ▼
          Operating System
```

而权限提升关系是：

```text
RelaxKonOS.Server
       │
       │ explicit privileged operation
       ▼
RelaxKonOS privileged subsystem/helper
       │
       ├── install service
       ├── remove service
       ├── protected runtime update
       └── emergency network recovery
```

而不是：

```text
RelaxKonOS.Helper
       │
       └── everything requiring admin forever
```

Helper 应继续保持：

```text
small
auditable
strongly typed
least privilege
```

Proxy Manager 的业务逻辑、Mihomo Controller 操作、Profile 管理、节点选择、Connections 和普通配置逻辑全部留在：

```text
RelaxKonOS.Server
```

而不是 Helper。

---

# 111. Codex 最重要的执行规则

> 不要为了快速实现代理功能破坏 RelaxKonOS 已有架构。

优先：

```text
reuse
extend
abstract
test
```

而不是：

```text
duplicate
special-case
hard-code
```

任何需要：

```text
root
administrator
LocalSystem
```

权限的功能，都必须首先判断：

```text
是否真的需要 privilege？
```

如果不需要：

```text
keep it in RelaxKonOS.Server
```

如果需要：

```text
use existing elevation architecture
```

不得扩大 Helper 权限范围来换取开发便利。

最终设计应允许以后添加：

```text
SingBoxEngine
```

时仍保持：

```text
RelaxKonOS Avalonia
RelaxKonOS API
Proxy domain model
```

基本不变。

---

# 112. Codex 首条执行指令

将本文档放入仓库后，可以向 Codex 下达：

```text
Read this Proxy Manager implementation specification completely.

Then inspect the existing RelaxKonOS repository and its architecture before
making changes.

Pay particular attention to the existing permission/elevation system,
service management abstractions, platform abstractions, Avalonia MVVM
patterns, theme/localization infrastructure, modal infrastructure,
API conventions, audit infrastructure and operation/job infrastructure.

Do not create parallel implementations when equivalent RelaxKonOS
infrastructure already exists.

Start with Phase 0 only.

Create `docs/applications/RelaxKonOS.ProxyManager.Discovery.md` describing how this specification
maps onto the actual repository.

Do not begin the full implementation until the discovery document is
complete.

After discovery, implement the phases incrementally. Keep every phase
buildable and testable.

Mihomo is the first engine, but no UI or domain contract may depend directly
on Mihomo-specific response types.

TUN is a primary feature. Remote management connectivity protection and
network rollback are mandatory requirements, not optional enhancements.

Do not introduce a generic privileged command executor.
```

## 验证与发布边界

### 自动化测试

- **协议/纯函数**：DTO 无秘密序列化、problem code、状态迁移、路径与 Profile 校验、YAML/日志脱敏、版本选择、SHA-256、归档条目与大小限制、平台能力和 management-route plan。
- **Runtime/服务**：替换 HTTP、进程、文件系统、时间和平台适配器，覆盖 External 只读检测、下载失败、归档穿越、错误 RID、服务失败、超时、cancel、active/previous 回滚和 interrupted operation。
- **配置/恢复**：有效/无效配置、临时写入失败、reload/Controller/health timeout、回滚成功/失败、recovery marker、Server crash/reboot 与 Emergency Disable。
- **Endpoint/安全**：认证、read/manage/dangerous policy、Idempotency-Key、operation 状态、审计、secret refusal、敏感日志与 error detail。测试不得连接真实 Controller 或下载生产 Runtime。
- **Client**：repository 路由/认证、本地化动态更新、命令重入/取消、权限禁用和异常状态呈现；不模拟 Controller 协议。

### 手工验证矩阵

当前环境未执行的、需要特权和隔离网络的 平台测试，逐项记录在
[`docs/testing/RelaxKonOS.ProxyManager.SkippedTests.md`](../testing/RelaxKonOS.ProxyManager.SkippedTests.md)。
在该清单全部完成前，Proxy Manager 不得标为 V1 完成。

| 场景 | 需要确认的结果 |
|---|---|
| Windows / Windows Server Managed | 受验证 Runtime、SCM 服务、启动/停止、升级/回滚与无 TUN 首次健康检查均成功；Defender 不被修改。 |
| Ubuntu / Ubuntu Server Managed | systemd、受保护目录、`/dev/net/tun`、服务生命周期、升级/回滚和无 GUI 运行均成功。 |
| External Runtime | 仅检测用户已有 Runtime；显式受管时仅控制 RelaxKonOS 创建的服务/实例。 |
| TUN 成功路径 | 当前 Client、RelaxKonOS 监听端点、网关、LAN、SSH/RDP 仍可达；DNS 和出口状态真实。 |
| TUN 失败与恢复 | 无效接口、Controller 不可用、运行时崩溃、Server crash 和 reboot 后，marker 能驱动安全恢复或显式 recovery-required。 |
| 安全/权限 | 未授权用户无法获取 Controller/订阅凭据、raw YAML 或执行危险操作；日志、审计和诊断无秘密。 |

### 发布级完成定义

Proxy Manager 仅在以下条件全部满足后才可标为 V1 完成：

1. 范围内的功能、安全与平台验收均通过，且 V1 非目标没有被隐式实现或承诺。
2. Mihomo Controller 仅本机访问；Avalonia 从不直连 Controller，Controller secret 和其他凭据不进入 Client/API/日志/审计/异常。
3. Runtime 经过固定清单和 SHA-256 验证；更新不覆盖可用版本，失败可回滚；External Runtime 不被擅自接管。
4. 所有配置写入均验证、备份、原子提交、reload/restart 与健康检查；失败不破坏最后一个可用配置。
5. TUN 有管理流量保护、网络快照、recovery marker、全局锁、自动/紧急恢复，并已在 Windows 与 Ubuntu 上证明不切断 RelaxKonOS 管理连接。
6. Server 逐操作授权、幂等长操作和无秘密审计均落实；AppPermissions 不作为最终授权。
7. 没有通用 command executor、shell 拼接、公开 Controller、Defender/Firewall 绕过或业务层散布 OS 命令。
8. Avalonia 应用采用既有 workspace、MVVM、typed repository、主题、本地化和 modal 模式，且 UI 真实呈现失败、恢复与权限状态。

### mihomo 组件通用接口（2026-10-25）

mihomo 新增通用组件状态/计划适配，复用发布感知领域服务；与 sing-box 共用归档准入与运行时身份核对。直接组件执行保持拒绝，安装、卸载和配置仍由领域发布协调器拥有；尚未接入批量 TaskPlan。实现与验证范围见[组件实施进度](../platform/RelaxKonOS.ComponentCenter.Progress.md)。


### 桌面安装入口（2026-10-26）

本应用的宿主组件安装已移至组件中心，应用内不再提供安装、更新、修复、回退或卸载入口，也不保留常驻横幅；设置页的共享“组件依赖”区显示宿主实测状态并提供跳转（Project Editor 为“工具 → 组件依赖”）。业务配置与服务管理保留。各平台安装能力、冻结计划与台账路径见[组件中心实施进度](../platform/RelaxKonOS.ComponentCenter.Progress.md#桌面组件安装入口统一2026-10-26)。此项仅集中入口，不扩大运行时、信任来源、多版本更新或平台验收范围。


### Windows 官方版本列表本机辅助（2026-10-27，MR-03/04/05）

桌面客户端先通过已认证组件状态读取服务器系统及架构，再并发启动服务器与本机官方版本查询，采用首先返回的非空、目标架构匹配列表；失败或空结果继续等待另一侧，成功后取消剩余请求。两侧复用固定官方发布源解析和按组件/RID 缓存，刷新同时作用于两侧。本机使用 .NET 默认系统代理设置，不能以本机架构替代服务器架构。会话变化、权限拒绝及未知目标不允许借本机查询绕过。

此修改只改善版本发现；服务器官方版本发现目前未接入宿主下载代理偏好。Nginx 使用 nginx.org，Mihomo/frpc/frps 使用 GitHub API，后者网络不可达或限流均可能失败；未取得目标服务器网络诊断前，不断定为缺少代理。未执行本次真实服务安装或跨版本验收。


2026-10-27（MR-03/04/05）：桌面“我要自己下载”在未解析出版本或刷新失败时显示并打开当前组件固定的官方发布页面；已选择有效版本时打开具体归档地址。没有浏览器打开处理器或组件不支持官方下载安装时禁用命令，避免可点却无动作。此改动只涉及手动下载导航，不改变安装校验及平台支持范围。


2026-10-27（MR-03/04/05）：Windows 官方安装卡片调整为先选来源，再选择版本或文件，最后安装。本机文件通过系统文件选择器上传，服务器文件通过服务器文件浏览器建立文件引用，界面显示选中文件名或路径。文件来源在选择文件前禁用安装，隐藏在线版本列表并要求输入文件实际版本；切换来源或组件清空文件引用，异步选择完成后核对当前选择修订与权限。中英日文及主题使用公共资源。此改动不扩大运行时支持和实机生命周期验收范围。

## 桌面 Linux APT 入口（2026-10-30，MR-03）

组件中心 Linux mihomo 入口使用服务器已有 APT 源和明确包名 `mihomo`；无候选包时提示，不自动加源。受管包更新/保留数据卸载、恢复复用通用包台账。Windows 官方下载与文件安装保持独立；已有受管归档及外部包不自动接管。尚未执行真实 Linux 包安装、跨版本更新、代理配置发布配合及中断恢复验收，不扩大此前归档路径的证据，MR-03 保持实施中。详见[组件实施进度](../platform/RelaxKonOS.ComponentCenter.Progress.md)。


## mihomo 官方版本发现修复（2026-10-31，MR-03）

桌面组件中心从宿主已认证状态取得目标，在系统包与官方制品边界将 APT `amd64` 转为下载 RID `x64`。GitHub 元数据使用 HTTP 压缩、每页 5 条（最多三页），取得首批匹配稳定版即停止；默认只显示近期可用版本，其他稳定版本继续通过手填版本和固定官方 tag 解析。客户端总查询上限 95 秒，失败区分超时、限流/拒绝、网络、平台、权限及组件状态；不放宽固定仓库、资产名称、摘要和安装校验。自动化与原服务器只读网络对照已完成，尚未部署这次修改或执行真实生命周期验收，具体证据见[组件实施进度](../platform/RelaxKonOS.ComponentCenter.Progress.md#cc-02--mr-03mihomo-官方版本发现修复2026-10-31)。

## 2026-11-03 常驻执行与安全所有权

订阅、运行启停、TUN 和 Squid 排队操作使用独立 async scope，受理只传固定操作/数据及操作者值，执行、审计、异步释放和终态确认由根台账完整跟踪。scope 清理失败保留 owner，关闭等待取消不会撤销已受理工作。历史台账按需读取，不在根服务永久缓存。Core 唯一承担系统代理 guard、同代 TUN 启动恢复及持续 Mihomo 发布恢复；关闭管理功能不能撤销其安全承诺。发布 pending、原共享 gate、人工阻塞和补偿规则保留，不自动重放订阅/prepare/install。当前仍为 resident，不声明真实网络、DLL 回收或生产内存收益；完整所有权及验证范围见[Server 边界设计 §19](../architecture/server-module-evidence/Proxy-Publication.md#19-proxy-常驻责任与完整执行寿命收尾2026-11-03)。

Squid 配置发布沿用原队列 ID 调用 Helper。请求响应或终态无法确认时，同键原请求返回原操作和待核验阶段，完成时间为空。更改同键发布内容或操作者会被拒绝。待核验时禁止新变更和停用 Proxy，Squid 继续由原系统服务运行。状态页面仍可读取当前配置摘要，但发布确认要求原操作证据。

查询原操作或重试同键时，原队列可按 ID 读取 Helper 的持久回执。只有候选与原记录一致、当前配置摘要仍匹配、原生待清理标记已移除时，才确认原成功或已回滚的原失败。查询不重发配置或重载。证据缺失或漂移时继续等待核验。见[原回执实机证据](../architecture/server-module-evidence/Proxy-Squid.md#原成功与回滚回执)。认证查询与原队列分别持有租约，恢复查询在途时再次中断仍可在重启后按原 ID 结案。见[恢复查询实机证据](../architecture/server-module-evidence/Proxy-Squid.md#原发布回执查询在途时再次中断)。

Squid 的启动、停止、重启、重载、启用和禁用使用原队列 ID 与动作调用 Helper。Helper 在派发前保存执行记录，命令成功并持久化原回执后才确认。查询和同键提交只按原记录核对，原回执缺失时阻止新变更及 Proxy 停用。软件包安装、更新和卸载统一由组件中心的安装台账执行。固定 Linux APT 升级已验证原应答丢失后按原 ID 恢复，同键返回同一终态。见[Squid 包回执证据](../architecture/server-module-evidence/Proxy-Squid.md#固定-squid-包升级的原回执)。 如果 dpkg 已完成升级而 Helper 未保存原终态，重启后同键仍指向原安装操作，Squid 状态继续显示待核验，阻止新的包变更。见[终态缺失证据](../architecture/server-module-evidence/Proxy-Squid.md#apt-在途且原终态缺失时的包门禁)。 保留数据卸载仅移除 Squid 软件包，保留配置和数据。原应答丢失后可按原卸载 ID 查询终态，同键重试返回同一回执。见[卸载实测](../architecture/server-module-evidence/Proxy-Squid.md#保留数据卸载的原回执)。 首次安装已验证固定签名包的单次下载、真实服务启动和原安装回执恢复。见[首次安装实测](../architecture/server-module-evidence/Proxy-Squid.md#首次安装的原回执)。Squid 升级及[首次安装与保留数据卸载](../architecture/server-module-evidence/Proxy-Squid.md#首次安装与保留数据卸载的恢复查询再次中断) 的首次恢复查询应答再次中断时，Core 安装台账保留原操作。下一次启动只读查询同一 Helper 原回执，再开放安装 HTTP。实测同键返回原终态，每个包变更只执行一次。见[恢复查询实测](../architecture/server-module-evidence/Proxy-Squid.md#软件包原回执查询在途时再次中断)。

固定升级实测在两次重启后按原安装 ID 和同键返回同一终态，APT/dpkg 与 Helper 记录仅有一次实际包变更。测试机已再次核对专属可写根、独立包台账和同一签名制品。整机掉电验收需要独立断电环境。见[现机预检与原升级证据](../architecture/server-module-evidence/Proxy-Squid.md#固定升级的现机原回执复验)。

Squid 账户变更将原队列 ID 与绑定操作者和请求的 HMAC 传给 Helper。原队列和原生回执不保存请求口令。Helper 只在账户文件及重载结果已确认后写入成功终态。相同操作者与相同请求可用原键取回原 ID，改换口令的同键请求返回冲突。认证签名密钥轮换后，原操作仍可通过原 ID 查询，台账不重绑旧请求键。见[账户原回执实机证据](../architecture/server-module-evidence/Proxy-Squid.md#账户口令变更的原回执)。

Squid 配置、状态、账户读取、预览和原生校验使用当前 Proxy 管理代次。该代次故障隔离时，这些请求返回模块不可用。启用重启后可按原回执继续读取。[观察路由实测](../architecture/server-module-evidence/Proxy-Squid.md#squid-观察路由的管理租约)

Squid 状态响应已送达时，原代次仍负责请求作用域清理。清理失败会隔离同一代次，原 Squid 发布回执继续由原队列核对。[状态响应后清理实测](../architecture/server-module-evidence/Proxy-Squid.md#squid-状态响应后的清理责任)

Squid 原回执查询在清理恢复作用域失败时返回 `503 / module-recovery-blocked`。原代次保留失败作用域，原队列保持待核验及新变更门禁。启用 Proxy 重启后可按原 ID 核对 Helper 回执并完成原操作。[恢复查询清理实测](../architecture/server-module-evidence/Proxy-Squid.md#squid-原回执查询的清理故障)

Squid 已在新端口转发、Helper 却在保存终态前退出时，重启后仍显示原配置发布待核验。同键返回原操作，新发布和禁用启动继续受阻。实际监听与配置摘要供只读核对。见[Helper 中断实机证据](../architecture/server-module-evidence/Proxy-Squid.md#helper-在原生效果生效后中断)。

2026-11-04：排队 Proxy 工作在持久 queued 前取得真实驻留工作租约，覆盖审计、异步清理和终态确认；失败 owner 隔离，不丢失恢复责任。订阅转换迁入独立 bundled 程序集，仅共享文本 ABI；按调用创建 collectible ALC，未引入私有实现静态引用。Core guard/TUN/到期/补偿责任保留，Proxy 仍 resident。完整当前事实见[边界设计 §20](../architecture/server-module-evidence/Milestones.md#20-linux-modulehost-目标修复proxy-工作租约与订阅独立代码2026-11-04)。

订阅转换的活动/待回收代码代次最多 16 个，达到上限时转换失败，GC 自然回收后可重新准入；长期无法回收需安排宿主恢复，不能靠无限重载积累代码。生产不强制 GC，整个 Proxy 仍常驻。预算及验证范围见[边界设计 §21](../architecture/server-module-evidence/Proxy-Subscriptions.md#21-订阅转换待回收代码预算2026-11-04mb-04-部分)。

2026-11-04 续核：独立转换器及共享契约已有构建期依赖守卫，防止误加 Host、其他实现或未设计的私有依赖。Windows/Ubuntu 26.04 各 28 项驻留检查通过，包含保留失败异常和 100 轮转换后的代码回收；此证据不等于整个管理模块休眠或生产内存下降。当前范围见[边界设计 §22](../architecture/server-module-evidence/Proxy-Publication.md#22-proxy-依赖守卫与测试机回收续核2026-11-04mb-0204-部分)。

既有 Linux 测试机已在私有网络命名空间验证真实 TUN 中断。原管理路由不可核实时保留恢复 marker，恢复路由后原操作完成，旧恢复引用不会影响新 TUN 会话。验收范围见边界设计 §51。

TUN 自动恢复和紧急停用均要求可核实的原 marker。marker 损坏或管理路由身份不完整时保留证据并报告待恢复，防止以未知快照变更网络。

Linux 私有命名空间的 TUN 恢复已通过实际 Mihomo 控制器续核。管理工作进程崩溃后，专属 Mihomo 持续可达，原 marker 驱动真实设备移除和路由核对。验收范围见边界设计 §51。

TUN 已由持久配置、实际控制器及设备状态共同确认关闭时，路由恢复重试不再重载 Mihomo。控制器或设备状态未知时仍保留原恢复责任。

真实 Mihomo 自动路由已在私有网络命名空间验证。管理网关继续走原接口，恢复后策略规则回到基线，原恢复重试不会再次重载。

真实 Mihomo TUN 已在私有命名空间接收并应答 UDP DNS 请求。恢复后原 DNS 目的地址返回原默认路由，宿主解析器配置不参与。

Linux 系统代理真实文件后端已通过私有挂载中的进程崩溃恢复。原台账恢复受管键，保留其他写入者的新值，重复停用不会再次改写。

Linux 系统代理 guard 的环境值已匹配且所有权已确认时，不再重复改写环境文件和台账。发现竞争写入时仍按启用的 guard 策略对账。

Linux 系统代理 guard 和崩溃恢复已在私有挂载中经独立 Helper 的真实 Unix socket 复测通过。正式服务身份和桌面会话验收继续开放。

Linux 系统代理独立 Helper 已验证现有非 root Server UID 可申请受管操作，同组未授权 UID 仍会被拒绝。

Linux 系统代理周期 guard 与停用恢复已在独立 Helper 夹具中使用实际非 root Server UID 验证。

Mihomo 的 Core 发布恢复扫描现在使用加密调度索引。索引匹配时无需解密完整发布台账。索引失效时读取原待处理操作，恢复仍使用原发布事务和锁。Windows Release 发布事务回归通过，Linux 实机联合复测仍开放。

Mihomo 持久调度索引已通过 Linux Release 事务回归，覆盖损坏索引重建、索引不可写和原待处理身份保留。生产 systemd 与动态休眠仍待验收。

Mihomo 发布台账被目录占用或读取失败时保留未知责任。Linux Release 事务测试验证此时调度器不会重放发布。

Linux 实机已验证，Mihomo 待处理发布阻止竞争的 TUN 重载，原设备和恢复 marker 保留。索引重建仍发现原发布，确认发布未执行并关闭后，原 TUN 恢复只执行一次禁用重载。

TUN 重载必须核对控制器实际状态。未知结果保留原恢复标记。Linux 隔离测试丢弃真实禁用响应，后续确认原状态并恢复管理路由，禁用只重载一次。

隔离 Linux 已同时覆盖禁用请求未送达与已应用但响应丢失。控制器仍报告启用时保留原恢复标记，确认禁用后再等待管理路由恢复。

系统代理 guard 完成启动恢复后，禁用 guard 的扫描只读取轻量设置。启用 guard 时仍在原发布锁内重新核验设置并对账，启动恢复失败继续重试。Linux Release 已验证空闲路径不构造对账执行图。

TUN 路由恢复后由 Core 启动 worker 读回原标记并自动完成收尾的路径已通过 Linux 隔离验收。原 Mihomo 继续运行，禁用 reload 未重复。

同一 Core TUN 恢复 worker 已在 Linux 实测跨管理路由故障持续重试。路由恢复后关闭原标记，禁用重载未重复。

系统代理空闲优化后，隔离 Linux 的非 root guard 和专属 Helper IPC 已复测通过，原恢复台账及竞争编辑保护均通过。

Proxy 管理队列的 HTTP 202 回执在执行响应期间持有独立工作租约。原业务任务及其持久状态由既有队列继续负责。

Core 已捕获 TUN 恢复代次后，暂时不安全的标记路径不会终止恢复 worker。Linux 实机确认原标记与管理路由恢复后，同一 worker 完成收尾且未重放禁用重载。

Proxy 停用检查会核对原驻留协调器的活动租约。业务或 HTTP 回执仍在执行时阻止停用，后续检查仍核对原持久安全责任。

Linux 隔离宿主已验证通过停用门禁且 Proxy 管理图缺席时，Core TUN worker 仍可接续原标记，等待安全路径恢复并完成收尾。动态休眠仍待验收。

Proxy 管理停用后，Linux 非 root Core guard 仍通过专属 Helper 对账并从原 journal 恢复。隔离测试确认管理注册表缺席，停用检查与 guard 共用发布台账。

Proxy 停用启动时，Server 对原台账中已受理的 Mihomo 配置发布执行一次恢复。原回执和运行时状态核对成功后启动继续。Helper 忙或结果仍未知时，启动保留原待处理记录并拒绝继续。Linux 私有 systemd 已验证真实提交和原生拒绝补偿后的响应丢失，不重发候选配置。独立 Helper IPC 与完整非 root Server 的该组合仍待联合验收。

独立生产 Helper 的真实 IPC 已验证完整非 root Server 的两条停用启动路径。已终态失败的配置按原回执确认。候选已转发后 Helper 中断时，启动门禁保留原待处理操作，Helper 恢复后只执行一次补偿并恢复旧端口，原 Interrupted 回执持久化。只读查询可以复用原 operationId，配置请求仍由原事务和传输层校验。

TUN 安全服务常驻，控制器和 HTTP 客户端只在实际观察或切换期间创建。Linux 完整 Server 的恢复实测确认，原 TUN 标记和路由仍由 Core 接续处理，Mihomo 转发和系统代理持续可用。

Linux 隔离实测覆盖 TUN 激活重载已应用、持久标记尚未完成时的进程崩溃。完整 Server 以原标记关闭 TUN，验证管理路由和策略规则，同时保留 Mihomo 转发、系统代理 guard 和入站授权到期。证据见[模块边界台账](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-完整-server-接续在途-tun-激活)。

直接 TUN 激活先在原发布锁内通过发布准入，再持久化安全标记并开始配置变更。拒绝准入不产生待恢复的 TUN 操作。已经持久化的原标记继续由 Core 核验和补偿，Linux 真实设备及完整 Server 回归均通过。证据见[模块边界台账](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-tun-发布准入与恢复标记)。

已确认的受管 Mihomo 发布在 Linux 私有 systemd 实测中拒绝直接 TUN 激活。原 Helper 补偿回执、Mihomo PID、真实转发和管理路由保持可核验，门禁未生成恢复标记或发送控制器请求。见[模块边界台账](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-已确认受管发布的真实-tun-门禁)。

Core TUN worker 可在同一 Server 进程内接手未完成关闭。关闭前持久化原标记，管理路由故障时保留同一 ID。Linux 私有网络实测确认路由恢复后只核验并结清原标记，不重复禁用，已经完成的当前会话继续运行。受管发布下的 TUN 网络事务仍由现有门禁阻止。见[模块边界台账](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-core-接续运行期-tun-恢复)。

Linux 上 Core 在替换直连 TUN 恢复标记后同步状态目录及其父目录，关闭完成并删除标记后同步状态目录。原标记的内容、恢复 ID 和所有者沿用已有格式。受管发布的 TUN 准入仍要求原生网络事务及持久效果归属。

专属 Linux systemd 夹具已验证 Mihomo 使用既有 TUN 描述符时，无需网络管理能力或可见的 TUN 设备节点即可转发实际流量。应用的受管 TUN 仍受准入门禁保护。生产 Helper 的原生事务和按原 ID 恢复由后续验收覆盖。见[描述符交付证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受限-mihomo-的-tun-描述符交付)。

专属夹具进一步覆盖描述符交付与停止命令已生效、原执行进程尚未写终态时的中断。设备归属不符时保留原记录与真实转发。生产配置事务已持久记录旧配置恢复成功时，具名恢复只续接剩余清理并结清原回执，保留已恢复的 Mihomo 进程。见[双中断核对证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-tun-原生效果的双中断核对)及[配置清理续接证据](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-受管-mihomo-已恢复后的清理续接)。

生产配置恢复会在原台账记录停止派发，重试先核对固定受管服务是否已停止。尚未核实时保留原待恢复状态。显式应急停止持有同一实例锁，服务确认停止后可用原 ID 继续恢复配置。受管 TUN 准入仍以原生设备和网络效果归属实证为门槛。

Linux 直连 TUN 使用 `iproute2` 读取默认网关及管理端点的内核路径。Core 在原标记保存接口、下一跳、源地址、路由表与类型，恢复时重新核对。默认网关仍在但管理端点已改道时，原标记继续待恢复。运行时的激活和关闭都接收同一 Core 操作 ID。缺少内核路由读回工具时，Linux 不宣告 TUN 可用。

Helper 的 Linux 原生 TUN 描述符实现在私有 systemd 夹具通过独占打开、同操作 ID、双向对端凭据及内核设备核对。测试启动器将收到的描述符交给同一 PID 的受限 Mihomo，保留原记录并在两处强制中断后核对管理选路、配置身份、真实转发和退出。生产受管 TUN 的固定单元及网络归属仍待接入，准入门禁继续生效。见[Helper 描述符实机证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-helper-原生-tun-描述符交付)。

Helper 在专属夹具内已验证原操作 ID 标签、TUN 地址及单一精确 IPv4 路由的写入和只读归属核对。设备标签冲突或路由丢失时，恢复保留原记录和 Mihomo 进程。见[设备和路由归属证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-helper-tun-设备和精确路由归属)。

原归档操作的 TUN 检查点已在专属夹具内验证。写入在原实例锁内绑定制品修订、配置摘要、管理选路基线、设备和进程身份。半写记录及重复停止派发保留待核验，生产普通配置补偿遇到该记录时进入网络事务门禁。见[归档检查点证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-helper-tun-原归档操作检查点)。

固定受管单元的 TUN 启动已在私有 systemd 中验证。Helper 在 systemd 启动前落盘原派发，启动器校验进程、凭据和描述符，终态后重启被拒绝。生产归档事务的执行和恢复仍待接入，受管 TUN 准入门禁继续生效。见[固定单元证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-mihomo-固定-tun-单元)。

归档宿主已在隔离实机完成设备准备、原描述符交付和具名停止。管理选路或设备证据漂移时保留原记录及进程。停止派发中断后只读确认原效果退出，生产归档事务授权与调用待接入。见[交付与具名停止证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-helper-接管-tun-交付与具名停止)。

同键重试已在隔离实机通过真实归档事务验证。候选已转发但原事务待核验时返回原 ID，具名恢复结束后取回同一原操作回执。见[同键回执证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-tun-归档事务同键回执)。

冻结 TUN 意图已通过原发布计划摘要、加密台账和新鲜授权回读联合验证。描述符模式拒绝篡改的目标及 Mihomo 自动路由。生产意图生成与配置事务调用待接入，受管 TUN 准入门禁继续生效。见[冻结意图证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-冻结-tun-意图授权)。

生产归档配置适配器已在私有 systemd 实测调用固定 TUN 宿主，两次中断后按原操作恢复旧配置、数据和监听。生产公开发布与成功提交门禁继续生效，生产意图生成、规则及 DNS 归属和提交后生命周期待接入。见[生产适配器恢复证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-生产归档配置适配器的-tun-恢复)。

Server 规划器已在非特权进程中生成固定描述符配置和意图。Helper 以原 Server UID 核对管理选路，单独影响该 UID 的策略变化会保留待核验。生产受控范围来源、发布入口、规则及 DNS 归属待接入。见[管理 UID 复核证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-server-生成-tun-意图及管理-uid-复核)。

Helper 已验证单个精确 IPv4 目标的专用路由表和策略规则归属。同优先级外来规则阻止恢复写入。原规则删除中断后只读确认缺席，原回执继续可读。DNS 写入归属及生产准入仍待验收。见[策略规则证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-tun-策略规则归属及删除中断)。

受管 TUN 的可选分流 DNS 已在私有 resolver 验证。Helper 仅为原接口设置分流域和目标 DNS，Mihomo 显式关闭默认 DNS 劫持。原接口退出后只读确认其 DNS 缺席，其他链路设置保持原样。生产准入和成功提交门禁继续生效。见[分流 DNS 证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-tun-分流-dns-归属)。

Linux 受管 TUN 试运行的固定范围文件为 `/etc/relaxkonos/mihomo-tun-network.json`，字段为 `device`、`address`、`destination`、`serverUserId` 及可选 `dnsRoutingDomain`。源与目标各为一个规范 IPv4 地址。文件及父目录由 root 持有，组与其他用户无写权限，目录需要允许 Server 遍历，文件需要允许 Server 读取。安装流程不创建该文件。宿主管理员更新时使用原子替换，策略缺失、格式无效或与冻结意图不一致时拒绝新候选。已派发操作按原配置及原生归属证据恢复。公开发布与成功提交继续受门禁保护。见[宿主范围证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-宿主范围)。

归档配置事务可将活动 TUN 归属与原成功回执一起持久保存。Helper 查询从固定单元和原生检查点复核当前效果，外部漂移时报告当前归属未知，同时保留历史回执。专属 Linux 夹具仅在验证成功写入时通过生产候选验证器，公开发布和生产成功提交仍受门禁保护。见[活动归属实机证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-提交态归属)。

Linux Helper 的 `MihomoRuntimeTunStop` 接收具名停止 operationId 与原发布 ID，绑定停止目标的原生执行。停止进程和移除原规则的派发均在原检查点持久记录。停止确认后保留原配置、历史发布回执及独立停止回执。见[具名启停实机证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-认证-http-具名启停回执)。

原进程已经退出时，管理选路漂移仍会阻断具名停止的清理或结案。如果原规则尚未删除，保留规则及原检查点。如果原删除已经派发，选路恢复后只读核对规则缺席，再完成同一停止回执。见[具名停止路由门禁](../architecture/server-module-evidence/Proxy-Safety.md#具名停止的管理选路门禁)。

删除派发已落盘而同值规则仍存在时，原停止继续待核验。Helper 只在确认规则缺席后结案，重复请求沿用原操作。见[内核删除命令前的中断门禁](../architecture/server-module-evidence/Proxy-Safety.md#内核删除命令前的中断门禁)。

停用计划和禁用启动也核对原 Helper 停止状态。进程已经退出但路由清理仍待核验时，两处继续报告原停止 ID。精确选路恢复且原 Helper 完成清理后，禁用启动才可通过。见[完整 Server 停用门禁](../architecture/server-module-evidence/Proxy-Safety.md#进程退出后的模块停用门禁)。

原生检查点被截断或内部进程身份冲突时，Helper 保留历史发布回执，当前归属报告为未知。停用计划和禁用启动按原发布 ID 保留门禁，即使原进程仍能转发。精确记录恢复后可重新核验。见[检查点损坏的停用门禁](../architecture/server-module-evidence/Proxy-Safety.md#原生检查点损坏时的停用门禁)。

Helper 也拒绝重复或未定义的检查点字段，含此类字段的记录继续受原操作门禁保护。正常检查点的写入格式保持。见[检查点字段核验](../architecture/server-module-evidence/Proxy-Safety.md#拒绝歧义检查点字段)。

停用计划和禁用启动还要求原发布的成功见证与实际配置身份匹配。见证缺失或不匹配时，两处继续报告原发布 ID。恢复精确见证后可重新核验。见[成功见证停用门禁](../architecture/server-module-evidence/Proxy-Safety.md#成功见证缺失或不匹配时的停用门禁)。

Helper 的具名启动与重启同时接收原发布 ID、新执行 ID 及临时授权回调。新派发核对已发布配置、宿主网络范围和受信制品，原成功回执继续可查。应答丢失时，同执行 ID 读取原阶段并核对实际效果，待核验期间拒绝新的执行和普通停止。公开入口继续受门禁保护。见[具名启动与重启证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-提交后具名启动与重启)。

提交态 TUN 移除沿用受管归档移除入口。Helper 只接受已完成原生清理的停止态。保留数据时保存原配置及数据来源，显式清除数据时删除配置和可变数据。两种模式都保留原发布回执、执行历史及不含配置正文的原生检查点。部分撤销或部分清理时继续按原移除 ID 待核验。见[提交后移除证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-提交后移除)。

保留数据移除已经在 Helper 完成而 Server 尚未确认时，禁用 Proxy 的启动按原移除 ID 拒绝。原协调器核对回执并恢复原宿主代理值后，禁用启动仍需核对保留配置和当前缺席。保存的宿主代理设置为禁用时，Core guard 用同一原移除见证完成启动对账。配置漂移、Helper 不可用或见证不匹配时继续待核验。见[保留数据移除实机证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-保留数据移除与禁用启动)。

完整安装 HTTP 可为已具名停止的受管 TUN 生成保留数据移除计划。实机验证匿名和普通 PAM 账号均无法在缺少管理员授权时提交，拒绝不建安装记录，也不派发移除。真实管理员提权后已验证原生卸载完成、原应答未交付时的同键在途回执，以及重启按原 ID 确认。重启后按原 ID 读回成功终态，同键返回同一终态，跨 Helper 代次仅派发一次卸载。见[管理员卸载重启复验](../architecture/server-module-evidence/Proxy-Safety.md#重启后原安装-http-回执与单次派发)。见[安装 HTTP 准入](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-保留数据移除的安装-http-准入)。

Linux Server 内部发布协调器已接入冻结 TUN 意图、原发布回执恢复和 Proxy 工作租约。root 宿主范围文件须显式设置 `allowManagedPublication` 才能受理内部发布及提交，默认关闭。客户端公开入口待联合验收。见[Server 发布与回执证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-server-发布协调)。

Linux 非 root Server 可经固定 AF_UNIX 通道调用独立 Helper，按原发布 ID 恢复受管 TUN。提交后的具名启停和重启复用该通道及原发布授权。客户端公开入口和同键 HTTP 仍待联合验收。见[分进程实机证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-af_unix-发布与恢复)。

Linux 受管启用、停用及紧急停用使用现有认证 TUN 路由。首次启用仅处理当前活动 Mihomo 档案，并要求宿主范围显式允许发布。客户端断连后，使用相同键查询原队列操作；同键改换操作者、动作或档案会返回冲突。受管停用由 Helper 核对当前归属并停止，已提交的配置保持可供再次启用。见[认证 HTTP 实机证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-认证-http)。完整认证 Server 已验证 DNS 派发前原候选真实转发及中断补偿。Helper 补偿已落盘而应答丢失时，队列继续保留原租约，重启后凭原回执关闭同键操作。见[完整认证队列实机证据](../architecture/server-module-evidence/Proxy-Safety.md#完整认证队列的零-dns-补偿与工作租约)。

Server 重启后，尚待 Helper 核验的受管 TUN 操作保留原 ID 和空完成时间。首次启用保留 `managed_tun`，具名启停保留 `managed_tun_action`。恢复完成前的新键会收到 `proxy.operation_interrupted`。如果 Helper 按原发布 ID 补偿并确认恢复了旧配置，原启用操作终止为 `proxy.config_apply_failed`。如果具名启停已在 Helper 确认，Server 通过原队列 ID 只读确认同动作回执并结案。具名再启动的原分流 DNS 发送端未确认时，即使当前流量和 DNS 可用，原 Helper 执行和 HTTP 回执仍待核验。若原 DNS 发送端的退出见证已全部保存，查询原操作可接续核对原配置和网络，按原 ID 写回成功终态。见[原执行恢复实测](../architecture/server-module-evidence/Proxy-Safety.md#具名再启动的-dns-发送端已确认)。Helper 已保存终态而 Server 尚未收到应答时，再次启动只查询原 Helper 终态，同键继续指向原执行。见[恢复应答中断实测](../architecture/server-module-evidence/Proxy-Safety.md#具名启动恢复应答再次中断)。见[具名再启动实测](../architecture/server-module-evidence/Proxy-Safety.md#具名再启动的分流-dns-应答未知)。

原 Helper 已提交但 Server 尚未确认时，管理选路漂移会保留原待核验回执，即使当前仍能通过原 TUN 转发。恢复精确管理选路后，Server 在启动时按原 ID 核验配置身份、归属和 Helper 见证，再确认原发布。见[管理选路漂移实机证据](../architecture/server-module-evidence/Proxy-Safety.md#管理选路漂移后的原发布确认)。

这一窗口中，原成功见证缺失或配置摘要不匹配同样阻止结案。原键继续返回同一待核验操作，Server 保留旧镜像并拒绝新键。恢复精确见证后，Server 可以只读核对原 Helper 回执并完成发布。见[原发布见证门禁](../architecture/server-module-evidence/Proxy-Safety.md#成功见证缺失或不匹配时的原发布恢复)。

Linux Helper 先同步原见证及父目录，再替换原发布成功回执所在的主台账。主台账尚无同一原成功回执时，孤立见证继续保留供原操作核验。见[见证落盘顺序](../architecture/server-module-evidence/Proxy-Safety.md#原成功见证的目录持久化顺序)。

受管 TUN 激活前，Helper 先同步记录原操作和候选配置身份的台账目录。同步失败时保留原待核验回执，同键请求仍由原操作裁决。见[激活前目录同步门禁](../architecture/server-module-evidence/Proxy-Safety.md#激活前的原事务目录同步门禁)。

恢复调用也先同步原事务台账。同步失败时，Helper 返回同一操作的待核验结果，保留原记录及待执行的补偿。见[补偿前目录同步门禁](../architecture/server-module-evidence/Proxy-Safety.md#补偿前的原事务目录同步门禁)。

原配置通过还原核验后，Helper 先同步已还原检查点，再清理临时材料。中断后按原操作 ID 续接时，Helper 只读复核旧配置身份、原服务状态及已记录的 TUN 网络还原证据。漂移或证据不足时保留原待核验和临时材料。复核通过后完成剩余清理并返回原回执。见[跨进程还原复核](../architecture/server-module-evidence/Proxy-Safety.md#清理前的跨进程还原复核)。

TUN 发布或补偿的原终态只有在 Helper 主台账目录同步后才可用于确认。同步失败时，原操作保持待核验并阻止后续变更。目录可同步后，由查询取得原回执并按既有规则确认。见[终态目录同步实机证据](../architecture/server-module-evidence/Proxy-Safety.md#原终态替换后的目录同步)。

TUN 补偿在重新启动旧服务前同步还原数据树、数据替换的父目录及旧配置的父目录。同步失败时保留原快照和原待核验，由原操作续接。见[原配置与数据的还原落盘顺序](../architecture/server-module-evidence/Proxy-Safety.md#原配置与数据的还原落盘顺序)。

旧服务注册还原中断时，Helper 按原操作的持久记录核对注册文件与 systemd unit。可证明的中间状态由原操作继续，文件漂移或启动结果未知时保持待核验。见[原服务注册的跨进程还原](../architecture/server-module-evidence/Proxy-Safety.md#原服务注册的跨进程还原)。

候选 TUN 注册中断时，若原检查点仍为 `Intent`，Helper 核对原管理选路、活动配置摘要、候选网络效果缺席及原注册记录后，可还原旧配置和服务。同键查询继续使用原操作回执。见[候选注册中断与原启动准入](../architecture/server-module-evidence/Proxy-Safety.md#候选注册中断与原启动准入)。

候选服务启动派发前中断时，Helper 仅凭原操作的已核验规则见证清理残留专用规则。已记录删除派发时，只核对原规则是否缺席。未知效果继续保持原待核验。见[候选启动派发前的原规则回收](../architecture/server-module-evidence/Proxy-Safety.md#候选启动派发前的原规则回收)。

候选启动已派发、描述符尚未派发时，原 Helper 需取得原启动发送端成功退出的见证，并核对 systemd 无未完成任务、候选进程和设备均已退出，方可按原操作清理。未知结果继续保留待核验。见[启动已派发且描述符未交付的原操作恢复](../architecture/server-module-evidence/Proxy-Safety.md#启动已派发且描述符未交付的原操作恢复)。

描述符派发后若原接收进程已退出，Helper 在原启动、进程、网络及配置证据相符且尚未派发 DNS 时，可按同一操作恢复旧服务。仍运行的候选继续受原恢复门禁保护。见[描述符派发未确认且原进程已退出](../architecture/server-module-evidence/Proxy-Safety.md#描述符派发未确认且原进程已退出)。

DNS 派发后若候选退出，Helper 先核对原 DNS 发送端退出见证及原解析器设置，再清理原规则并还原旧服务。解析器换主、设置漂移或发送端结果未知时保留原待核验。见[DNS 派发后候选已退出的原解析器核验](../architecture/server-module-evidence/Proxy-Safety.md#dns-派发后候选已退出的原解析器核验)。

分流 DNS 只完成部分变更且候选已退出时，原操作须证明已派发的发送端均退出，其余调用尚未派发，才可继续原恢复。见[分流 DNS 部分变更的原证据](../architecture/server-module-evidence/Proxy-Safety.md#分流-dns-部分变更的原证据)。

候选仍运行时，Helper 只有在原进程、配置、管理选路及分流 DNS 已确认部分均相符时，才按原操作记录并派发停止。恢复同一操作时按原停止派发记录续接，未派发的 DNS 调用保持未派发。见[分流 DNS 部分变更时停止原候选](../architecture/server-module-evidence/Proxy-Safety.md#分流-dns-部分变更时停止原候选)。

完整 Server 重启后，如果部分 DNS 写入缺少原发送端退出见证，同键仍指向原待核验操作，新键继续受阻。原见证恢复后，由原协调器持有工作租约直到补偿、终态持久化和清理结束。未派发的 DNS 调用不会补发。见[完整认证队列实测](../architecture/server-module-evidence/Proxy-Safety.md#完整认证队列的部分-dns-补偿与工作租约)。 即使 resolver 已显示第二条设置生效且发送进程已退出，缺少原发送端结果仍须保持原候选、原回执与新变更门禁。见[未知发送端结果实测](../architecture/server-module-evidence/Proxy-Safety.md#原-dns-发送端结果未知时的完整队列门禁)。

描述符已交付而 DNS 尚未派发时，Helper 使用描述符交付前保存的原解析器基线核对停止准入。原基线缺失或设置漂移时保留原待核验。见[DNS 派发前停止已接收描述符的候选](../architecture/server-module-evidence/Proxy-Safety.md#dns-派发前停止已接收描述符的候选)。

Helper 尚未提交且原候选仍在转发时，管理选路漂移也会阻止原补偿停止候选进程。同键保留原待核验回执。精确选路恢复后，原操作重新核验归属并补偿一次。见[原补偿门禁实机证据](../architecture/server-module-evidence/Proxy-Safety.md#管理选路漂移时拒绝原补偿派发)。

受管 TUN 的网络归属包含原启动 ID、网络命名空间链接与内核 cookie。链接相同而 cookie 不符时保留原门禁，缺 cookie 的历史检查点或 Helper 无法读取内核 cookie 时也保持待核验，同键仍指向原操作。见[缺失或不可读 cookie 实测](../architecture/server-module-evidence/Proxy-Safety.md#缺少或无法读取内核-cookie-时的原回执)。见[内核 cookie 实测](../architecture/server-module-evidence/Proxy-Safety.md#内核网络命名空间-cookie-绑定原所有权)。

受管 TUN 切换在首次停止旧服务之前保存原网络归属。若中断时停止尚未派发，恢复会核对原配置和旧服务健康，并按原 ID 结束操作。归属不符时原服务及回执继续受保护。见[首次停止前实测](../architecture/server-module-evidence/Proxy-Safety.md#首次停止前持久化原网络归属)。 首次停止已记录派发但结果尚未知时，同键仍返回原待核验回执，新变更受阻。 首次停止绑定原 systemd 进程。即使同一服务单元已有替代进程，原信号仍只指向原进程描述符，原操作保持待核验。见[原进程归属实测](../architecture/server-module-evidence/Proxy-Safety.md#首次停止锁定原-systemd-进程)。原停止完成后，恢复按同一原操作核对并恢复旧服务。见[首次停止派发后的实测](../architecture/server-module-evidence/Proxy-Safety.md#首次停止派发后的原回执恢复)。 补偿启动后，原回执须核对旧配置服务的进程见证。只有启动派发记录，或同配置服务已被替换时，同键继续返回原待核验回执。见[补偿启动进程实测](../architecture/server-module-evidence/Proxy-Safety.md#补偿启动的进程见证与替换门禁)。 首次进程观察也要求当前 systemd 调用 ID 与原启动作业的 journal 证据一致。Helper 复核 journal 原记录的 PID 1 身份、启动 ID、单元、作业 ID、完成结果和时间范围。缺少原作业证据、记录含歧义或进程已更换时，原回执保持待核验。见[原启动作业实测](../architecture/server-module-evidence/Proxy-Safety.md#补偿启动作业绑定首次进程观察)。补偿启动已保存原 systemd 作业 ID、完成应答尚未交付时，重启按同一作业核对 PID 1 日志和旧配置进程，确认后才结束原操作。原宿主发送端在独立 systemd 单元持锁保存首次启动应答。整组 Helper 停止后，原发送端仍可保存同一应答，供替换 Helper 只读核验。发送端处于异网络命名空间时拒绝领取原操作，重启保持待核验。见[发送端归属实测](../architecture/server-module-evidence/Proxy-Safety.md#补偿发送端处于异网络命名空间)。见[整组 Helper 停止实测](../architecture/server-module-evidence/Proxy-Safety.md#整组-helper-停止后的原发送端接续)。发送仍在途时，紧急停止和关账暂时返回忙。原应答已写入暂存时，重启可用同一记录继续核对原作业。 [原发送端实测](../architecture/server-module-evidence/Proxy-Safety.md#原补偿启动发送端保存首次应答)应答与原暂存证据均缺失或证据含歧义时，Helper 无法确认原作业 ID。即使旧配置服务已经提供真实流量，原回执仍待核验且新键被拒绝。见[首次应答中断实测](../architecture/server-module-evidence/Proxy-Safety.md#补偿启动首次应答未知)。见[作业完成应答中断实测](../architecture/server-module-evidence/Proxy-Safety.md#补偿启动作业完成应答中断)。接续的 Helper 若在不同命名空间，即使原候选仍可转发，也保留原操作待核验和新变更门禁。回到原命名空间后按原 ID 核对原候选、管理选路及配置，再继续原补偿。见[异网络命名空间恢复实测](../architecture/server-module-evidence/Proxy-Safety.md#helper-网络命名空间换代时的原所有权门禁)。

Linux 完整 Server 已用 PAM 登录签发的 JWT 验证受管 TUN 发布及停用。正常停机等待已受理的具名停用收到 Helper 响应、写入审计并持久化原队列终态后退出。重启仍可按原键取得原回执，再次启用沿用已确认发布。见[完整 Server 停机证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-完整-server-的受管-tun-停机排空)。

Helper 已提交具名停止而 IPC 终帧丢失时，存活 Server 先保留原队列的待核验记录。按原 ID 查询核对同一 Stop 回执后结案，同键和重启后均返回原终态。再次启用实测沿用已确认配置，管理选路、上游 HTTP 和分流 DNS 均通过。[具名停止终帧丢失实测](../architecture/server-module-evidence/Proxy-Safety.md#server-存活时丢失具名停止终帧)

具名启动已生效但启动和查询终帧均丢失时，原 ID 和同键保留待核验，新键继续受阻。原回执恢复交付后，队列按原 ID 结案。实测 Server 重启前后，同一 Mihomo 进程保留管理选路、配置身份和实际流量。[具名启动终帧丢失实测](../architecture/server-module-evidence/Proxy-Safety.md#server-存活时丢失具名启动和查询终帧)

具名停止在异步作用域清理期间继续占用原工作租约。正常停机等待清理完成后保存终态。Server 在该阶段被强制终止时，重启后按原 ID 只读核对已提交的 Helper 回执。同键返回同一终态，实测停止只执行一次。[作用域清理与恢复实测](../architecture/server-module-evidence/Proxy-Safety.md#完整-server-的具名停止作用域清理与恢复)

具名停止的异步清理失败后，Proxy 隔离故障执行，同键响应暂不可用，新键及停用继续受阻。启用 Proxy 重启后，原队列按原 ID 核对已提交的停止回执。[清理失败实测](../architecture/server-module-evidence/Proxy-Safety.md#具名停止清理失败的同代隔离)

具名停止的原生操作及清理完成后，若 Server 无法保存队列终态，原 Running 记录继续保护准入。实测恢复写入条件后，故障代次仍受隔离，启用 Proxy 重启后再按原 ID 核对 Helper 回执。[终态写入失败实测](../architecture/server-module-evidence/Proxy-Safety.md#具名停止终态写入失败的同代隔离)

若异步清理与终态写入同时失败，失败作用域由原 Proxy 代次保留。原 Running 记录继续保护停用及新变更准入。恢复写入条件并启用 Proxy 重启后，同键返回按原 ID 核验的终态。[双故障实测](../architecture/server-module-evidence/Proxy-Safety.md#具名停止清理与终态写入同时失败)

恢复查询读到原 Helper 回执后若无法保存终态，查询返回 `module-recovery-blocked`，原待核验记录继续保护准入。恢复写入条件并启用 Proxy 重启后，原队列按同一 ID 核对回执。[恢复查询写入失败实测](../architecture/server-module-evidence/Proxy-Safety.md#恢复查询终态写入失败的同代隔离)

Squid 发布恢复写回故障导致 Proxy 管理面隔离时，Core 系统代理 guard 仍能修复宿主漂移，原受管 TUN 继续转发。Squid 待核验记录继续阻止禁用启动。[跨域故障实测](../architecture/server-module-evidence/Proxy-Squid.md#squid-恢复写回故障与-core-tun-连续性)

概览的能力读取和订阅下载分别在各自的管理作用域执行。活跃 TUN 下已实测概览和下载选项，并从私有源下载两个草稿，持续核对原活动档案和转发。[管理作用域实测](../architecture/server-module-evidence/Proxy-Observation.md#平台能力与订阅下载适配器作用域)

订阅刷新、运行时与具名 TUN 的请求受理作用域可在响应后释放。原队列继续持有执行、清理和回执责任。同键查询沿用原队列 ID。活跃 TUN 下已验证真实刷新只下载一次，以及具名启动应答丢失后的原 ID 恢复。[后台受理与执行实测](../architecture/server-module-evidence/Proxy-Subscriptions.md#后台受理对象与执行闭包分离)

系统代理 guard 与受管停用共用发布锁。若 guard 已派发，停用保留原队列及租约，等 guard 响应后继续。sing-box 到期由独立责任方排空。已在同一次 SIGTERM 验证三者的响应顺序、原生状态和重启回执。见[同次停机证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-与-proxy-安全责任同次停机)。

停用 Proxy 管理模块的计划、应用及禁用启动都会核验已确认受管 TUN 的原发布和当前 Helper 归属。Helper 不可用、设备归属漂移或存在原生待核验执行时，计划保留 `module-recovery-blocked`，启动拒绝并给出原发布或执行 ID。已确认的运行或停止不改变原运行时所有权。具名启动待核验时，停用计划、应用和禁用启动均保留原执行的门禁。结案后应用停用计划，禁用启动继续核对并保留同一具名执行和真实流量。见[具名启动停用实测](../architecture/server-module-evidence/Proxy-Safety.md#具名启动的模块停用门禁与禁用接续)。静态启用与禁用管理面的隔离资源差值已单列 Server、Helper 和 Mihomo。见[活跃具名 TUN 配对测量](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-活跃具名-tun-的管理面配对测量)。空闲、PAM 与原具名运行时查询的 Helper 隔离成本已单列，见[只读成本分解](../architecture/server-module-evidence/Proxy-Observation.md#活跃-tun-的-helper-只读成本分解)。原具名查询的本机输出管道已验证在请求完成时关闭。见[管道关闭实测](../architecture/server-module-evidence/Proxy-Observation.md#本机查询的输出管道关闭)。具名 TUN 运行态查询在一次调用内复用通过验证的进程身份，并继续核对原制品、配置、管理选路及 DNS 归属。见[核验复用实测](../architecture/server-module-evidence/Proxy-Observation.md#复用具名-tun-查询的进程核验)。见[模块停用门禁](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-受管-tun-模块停用门禁)。

已在 Linux 完整 Server 验证认证停用计划经重启生效后，原 Mihomo 继续转发，Core guard 仍纠偏，sing-box 仍按到期时间撤回授权。禁用态停机等待两个 Core 响应，重启后原回执与持久状态保持。见[禁用态安全交接](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-禁用-proxy-管理入口后的安全交接)。

停用准入用独立的只读回执端口按原发布 ID 核对 Helper。若当前网络归属、磁盘配置或原提交见证无法核验，继续保留停用门禁。恢复可信证据后按原发布重新核对。[只读回执验收](../architecture/server-module-evidence/Proxy-Safety.md#停用准入的独立-tun-回执读取)

查询具名启动时，原队列先读取同一 Helper 回执。仍待恢复且归属相符时才继续原启动的恢复，恢复作用域清理结束后才确认原终态。恢复应答中断后，已持久化的原生终态可在重启后按原 ID 只读核对。[恢复作用域实测](../architecture/server-module-evidence/Proxy-Safety.md#具名启动的原队列恢复作用域)

若具名启动的恢复作用域清理失败，查询返回 `503 / module-recovery-blocked`。原代次保留失败资源，停用和新变更继续受门禁保护。启用重启后按原启动 ID 只读核对已持久化的 Helper 回执，再确认队列终态。[清理故障实测](../architecture/server-module-evidence/Proxy-Safety.md#具名启动恢复作用域的清理故障)

历史启动回执描述原操作的结果。停用准入另行核对当前管理选路及原生归属。选路漂移时仍可按原 ID 读取已持久化的成功回执，停用计划和禁用启动须等当前归属恢复可核验。[历史回执与当前选路实测](../architecture/server-module-evidence/Proxy-Safety.md#具名启动历史回执与当前管理选路漂移)

TUN 恢复状态将 Helper 的当前观测与原发布 ID、配置身份比对。证据不齐或不相符时显示待核验，原操作回执仍按原 ID 查询。[Core 状态读取实测](../architecture/server-module-evidence/Proxy-Safety.md#core-tun-安全状态的独立回执读取)

具名 TUN 回执、运行时概览和组件状态使用原生归属查询。安装详情另行取得宿主环境报告，包含平台、服务宿主、可用空间、受保护目录和 IPv6。[查询成本实测](../architecture/server-module-evidence/Proxy-Observation.md#原回执查询与安装环境探测)

运行时概览和组件状态通过独立只读投影合并原发布台账与 Helper 观察结果。存在未确认的发布时保留待核验，Helper 返回冲突的原操作时保留其 ID，台账不可读时撤回所有权和版本证明。组件归档计划沿用原计划入口。

官方归档的原生配置校验在 Proxy 请求作用域内执行，与状态和安装共用原版本锁。取消校验后，原进程和输出排空，再允许读取或安装继续。[校验实测](../architecture/server-module-evidence/Proxy-Observation.md#官方归档的原生校验作用域)

概览和组件状态使用独立的官方运行时读取器。状态读取沿用原版本指针，控制器探测在当次调用结束后释放作用域。安装台账继续负责官方归档派发及终态。实际派发持有独立执行作用域，恢复按原安装 ID 只读原操作标记，已有中断终态沿用原键。 归档准备阶段取消或版本探测超时后，先等待原进程退出及输出排空，再完成原安装清理。 Linux 组件中心的 Mihomo 安装使用签名计划或冻结的软件包，官方版本和文件直装适用于 Windows。已有受管归档或原归属无法核对时，Linux Helper 拒绝直接安装、移除和控制固定单元。[门禁实测](../architecture/server-module-evidence/Proxy-Safety.md#固定-mihomo-单元的直装所有权门禁)[实机证据](../architecture/server-module-evidence/Proxy-Observation.md#官方归档版本探测的进程与输出排空)[实机证据](../architecture/server-module-evidence/Proxy-Observation.md#官方归档安装与运行时状态读取)

Linux 停用 Proxy 或按禁用配置启动时，即使 Server 发布投影缺失，仍会核对原 Helper 台账。原活动发布或未决操作会以原 ID 显示在停用阻止项中，归属无法核验时继续待核验。 Helper 回执丢失时继续拒绝停用和禁用启动，后续可读回原归属。空宿主收到明确无责任回执后可按禁用配置启动。[实机证据](../architecture/server-module-evidence/Proxy-Safety.md#server-发布投影缺失时的原-helper-责任)

安装详情、恢复状态和 GEO 资源的 GET 使用同一只读端口。安装详情包含宿主环境报告，恢复状态继续显示原操作归属。存在待发布操作时，GEO 资源读取按原发布锁返回待核验。[实机核对](../architecture/server-module-evidence/Proxy-Observation.md#安装详情恢复状态和-geo-资源的只读入口)

GEO 资源放置已派发后，Core 等待原 Helper 终帧或传输终止。应答丢失后可通过只读 GET 核对原活动修订及每个文件的状态和摘要。[断开恢复实测](../architecture/server-module-evidence/Proxy-Observation.md#活动-tun-的-geo-资源放置与应答丢失)

Helper 在两个制品之间退出后，重启仍按原修订分别显示已验证和缺失文件。部分放置显示为尚未配置完成，原 TUN 状态继续由原发布裁决。[部分放置实测](../architecture/server-module-evidence/Proxy-Observation.md#活动-tun-的-geo-部分放置中断)

显式直连设置补偿继续使用原操作和已登记的补偿 ID。待执行补偿需要当前 Proxy 工作租约，HTTP 响应和异步清理完成后才归还。已有终态按原回执返回。[实机证据](../architecture/server-module-evidence/Proxy-Publication.md#显式直连设置补偿的-http-工作租约)

紧急停止和确认关账沿用 Core 的原事务入口。原生请求已派发后，客户端取消不会截断 Core 对 Helper 终帧的等待。关账应答丢失后，重新提交同一已确认的原操作 ID 可读回原关账终态。[实机证据](../architecture/server-module-evidence/Proxy-Safety.md#core-应急停止与原关账回执)

完整认证 HTTP 实测中，客户端断开后，Server 停机仍等待原紧急停止终帧和请求异步清理。启用重启继续展示原待核验事务，原归属门禁保持。[停机实测](../architecture/server-module-evidence/Proxy-Safety.md#core-应急停止的-http-断开与停机排空)

完整 PAM 验收中，确认关账的 Helper 终帧丢失后，HTTP 返回 503。重启 Server 和 Helper 后重新提权，提交原操作 ID 可读回已保存的关账终态。Server 发布未决时仍拒绝关账。[关账实测](../architecture/server-module-evidence/Proxy-Safety.md#core-关账的认证-http-原终态)

活跃 TUN 的四对隔离测量确认回执正文较小，CPU、延迟及驻留差值随窗口变化。[配对测量](../architecture/server-module-evidence/Proxy-Observation.md#活跃-tun-的回执与安装清单配对测量)

DNS 写入已生效但应答未确认时，重启可按原操作和原 resolver 身份只读确认效果。resolver 换代后相同设置及真实流量仍保留待核验，Helper 未重发写入或派发停止。见[应答中断与换代证据](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-tun-dns-应答中断与-resolver-换代)。

Linux 私有网络通过真实 Mihomo 激活后的取消验收。设备和规则已生效时取消安全任务，原恢复标记由 Core 接手，激活和禁用各重载一次，管理路由和规则恢复。此路径使用直接 TUN 安全任务。见[模块边界台账](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-实际-tun-激活期间取消与同进程补偿)。

Core TUN worker 停止接收新扫描后，等待已发出的禁用请求、实际路由核验和原标记清理。停机等待方的期限不会打断已开始的恢复。如果控制器或管理路由仍无法核实，保留原标记供后续核验。见[模块边界台账](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-core-tun-恢复的停机排空)。

系统代理 guard 停机时排空已派发的对账任务，Helper 响应返回前保留原发布锁。停机本身不会撤销系统代理设置。Linux 已验证真实环境改写、原日志恢复及外部修改保留。见[模块边界台账](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-core-系统代理-guard-的停机排空)。

Mihomo 发布恢复调度器停机时等待已开始的原回执核验、应用台账写入和异步作用域清理。恢复仍按原 operationId 与 Helper 证据执行。见[模块边界台账](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-core-mihomo-发布恢复的停机排空)。

Mihomo 状态读取按调用使用独立控制器，启动就绪检查在一次检查期间复用同一个控制器。安装与移除的执行作用域由原安装台账适配器按需创建。状态刷新不会触发配置发布或服务启停，原发布锁、系统代理、TUN 与恢复责任仍由 Core 持续负责。见[模块边界台账](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-mihomo-运行时与安装执行作用域)。

隔离 Linux 的空状态配对测量将概览与运行时读取列为下一项执行图审计对象。该证据覆盖认证请求后的 Server 驻留窗口。见[配对数据与限制](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-proxy-管理面的配对驻留基线)。

Proxy 概览使用单独的请求作用域，从原档案库读取当前选中项，并按连接详情的记录规则统计活动连接。只有连接详情请求才映射地址、规则、链路和时间。概览沿用原控制器认证、健康状态和 TUN 恢复状态。

概览和详情以流式方式读取同一 Mihomo 连接快照，最多投影前 2,000 条记录。快照完整验证后才返回计数或明细。默认 5 秒控制器期限覆盖响应体，单条记录或待解析片段上限为 256 KiB，整个响应上限为 32 MiB。超限、截断和无效 JSON 返回控制器响应错误。请求取消继续传递给读取任务。

完整认证 HTTP 的真实连接与管理进程重启由私有 Linux systemd 夹具验收。连接详情和概览计数复用原控制器，实际转发与系统代理日志继续由各自的运行时和 Helper 负责。见[模块边界台账](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-完整认证-server-的-mihomo-活动连接)。

隔离 Linux 的 512 条真实连接负载已完成缓冲与流式版本的配对测量。读接口结果与原连接集合一致。内存数据、延迟与适用范围见[验收台账](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-512-条真实连接的配对测量)。

连接快照解析器在最后一次响应读取与清理结束后闲置 30 秒具备卸载条件。旧代待回收数量达到上限时继续复用当前可用代次。控制器认证、系统代理、TUN 和发布恢复由原服务持续负责。见[模块边界台账](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-快照解析代码的闲时释放)。

Linux 完整认证 HTTP 已验证解析代次在同一 Server 进程内闲时卸载，下一次概览和详情请求加载新代次。原代理连接持续转发，Mihomo 进程、发布修订和原系统代理所有权日志保持一致。Proxy 管理模块继续常驻。

Mihomo 概览读取一次 Core 恢复状态。概览与独立运行时 GET 重叠时，共享在途运行时判定及可用的版本探测。若原运行时判定跳过版本探测，只有概览再读取控制器健康。见[跨路由运行时采样](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-跨路由运行时采样)。控制器拒绝认证时，运行时仍可显示 Running，管理健康显示认证失败，连接数为零。若 Core 存在待恢复责任，健康继续显示恢复状态。

Linux 隔离环境以真实受管 Mihomo 验证探测次数及控制器 401。完整认证 Server 重启及连接解析器卸载与重载期间，原连接持续转发。验收范围见[模块边界台账](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-概览的单次观测)。

概览与详情的两版配对测量共用同一受管 Mihomo 和 512 条真实代理连接。六轮均核验运行时完整性，全部原连接完成转发，原发布与恢复回执保持一致。Proxy 管理模块保持常驻。隔离负载的内存及延迟数据见[配对测量](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-受管-mihomo-概览的配对驻留测量)。

概览和连接详情的认证 HTTP 请求持有原 Proxy 工作租约，直至控制器读取、响应和读取作用域清理结束。重叠概览共用一次在途采样，各自持有响应租约。最后一个概览读者断开才取消该次采样，随后请求等待清理完成后取得新样本。见[重叠概览采样](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-重叠概览采样)。验收边界见[HTTP 工作责任](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-概览和连接详情的-http-工作责任)。

概览计数与连接详情投影共用同一可回收读取代次。概览只取得计数，详情保持原协议。投影代次释放后，已返回的连接详情仍可使用。见[连接计数与详情投影](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-连接计数与详情投影随代次释放)。

概览直接扫描连接 ID 所需的 JSON token，完整快照校验和详情协议保持原规则。隔离 Linux 两版共用同一受管 Mihomo 和 512 条原连接，全部完成转发。Proxy 管理模块继续常驻。见[计数配对测量](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-概览按-json-token-计数)。

完整 Server 停机时，Core 会等已受理的 Mihomo 发布恢复读完原 Helper 回执并持久化清理。隔离 Linux 已验证 SIGTERM、重启及原 Mihomo 持续转发。见[完整 Server 排空](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-完整-server-在真实-mihomo-回执等待时排空)。

系统代理 guard 即使在 Proxy 管理面停用时仍由 Core 运行。隔离 Linux 已验证真实 Helper 写入后遇到 SIGTERM，Server 等待原响应，重启核对保留代理值和归属记录，原连接持续转发。见[系统代理 guard 排空](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-完整-server-的系统代理-guard-停机排空)。

隔离 Linux 已验证 TUN 恢复的 SIGTERM 排空。真实设备已撤销而控制器确认仍在途时，Core 保留原标记，收齐确认并核验管理路由后清理。重启未重发 reload，原代理连接持续转发。见[真实 TUN 停机排空](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-完整-server-的真实-tun-停机排空)。

订阅下载仍由 Host 校验地址、路由与 TLS。已授权响应流由可回收代次限长读取、严格解码和转换，流清理后卸载。隔离 Linux 验证了真实分段下载和下一次读取加载新代次。见[订阅响应体执行边界](../architecture/server-module-evidence/Proxy-Subscriptions.md#mb-04-订阅响应体的可回收执行边界)。

完整认证 Server 的未激活订阅刷新已验证真实分段响应、转换代次释放、原档案更新和持久回执。重启同键返回原成功回执，未再次下载或派发配置。见[完整认证订阅队列](../architecture/server-module-evidence/Proxy-Subscriptions.md#mb-04-真实受管-mihomo-的完整认证订阅队列)。

单条活动订阅刷新在受管 Mihomo 中使用同一队列和 Helper 操作 ID。Core 对账确认配置和原回执，原刷新时间随档案一起提交。查询原操作或重试原键可在原证据存在时读到持久终态，缺少证据时保留中断责任。隔离 Linux 已验证 Server 重启和只丢失原生回执两条路径，均未再次下载或派发配置。见[活动订阅终态恢复](../architecture/server-module-evidence/Proxy-Subscriptions.md#mb-04-活动订阅刷新恢复原队列终态)。

若 Mihomo 拒绝候选且 Helper 证明已恢复上一配置，重启后同键可读取原 Failed 回执。隔离 Linux 验证了旧配置转发、原订阅时间与单次原生派发。见[活动订阅补偿回执](../architecture/server-module-evidence/Proxy-Subscriptions.md#mb-04-活动订阅原生失败与补偿回执)。

真实 Helper 的原发布回执在途期间，连接详情的解析代次可闲时卸载，后续认证读取加载新代次。隔离 Linux 验证前后观察到同一条真实连接，Core 继续完成原发布恢复，Server 排空退出后该连接收到源站响应。见[读取代次与原发布恢复](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-读取代次闲时卸载与原发布恢复)。

重叠的认证连接详情请求共用一次 Mihomo 控制器读取和投影，各 HTTP 响应分别受工作租约保护。最后一个读者取消后，后续请求等待原采样清理，再读取新快照。控制器错误仍返回 HTTP 503。见[重叠连接详情采样](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-重叠连接详情采样)。

流量与日志读取使用同样的响应工作租约。流量返回原控制器指标与错误字段，日志保留脱敏和本地诊断，控制器流和请求作用域均完成清理后才释放工作责任。见[流量与日志读取租约](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-流量与日志读取租约)。

Mihomo 流量速率来自实时流量样本，累计上传、累计下载和内存来自同一份有界连接快照。读取统计时只解码所需的根级字段，连接详情按独立请求取得。见[流量累计量读取](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-流量累计量使用有界连接快照)。

Mihomo 连接详情从有界快照返回连接 ID、端点、规则、代理链和开始时间。候选投影及实机资源测量见[连接详情按需解码评估](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-连接详情按需解码评估)。

桌面概览以两秒间隔请求流量，每个工作区最多持有一个在途请求。离开概览时取消，重新打开后等待原请求结束，丢弃迟到结果。见[流量轮询排空](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-桌面-mihomo-流量轮询排空)和[高连接数流量轮询基线](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-高连接数流量轮询基线)。

服务端认证后将重叠的流量请求合并为一次 `/traffic` 样本与一次连接快照读取。一个客户端断开时，其余客户端仍能收到该样本。最后一个客户端断开后取消并排空采样，后续请求读取新样本。每个 HTTP 响应都有独立的工作租约，采样结束后释放控制器作用域。见[重叠流量采样](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-重叠流量采样)。

运行时、代理组、路由和 DNS 读取的工作责任覆盖控制器读取、响应和清理。代理组仍按配置顺序显示。观察响应完成后由当前管理代次继续清理。清理故障时同代七条观察路由均返回 503，启用重启后恢复读取。[观察作用域实测](../architecture/server-module-evidence/Proxy-Observation.md#mihomo-观察-http-作用域与故障隔离)见[控制面读取责任](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-运行时与控制面读取责任)。

四条控制面接口已用相同的 512 条真实连接和配对请求复测。各轮返回结果一致，Server 峰值 PSS 和延迟变化未形成稳定改善。见[控制面读取配对测量](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-控制面读取配对测量)。

桌面路由和 DNS 状态通过 `GET /api/v1.0/proxy/controller-config` 一次读取。两项结果来自同一份 Mihomo 配置样本，分别携带问题码。路由设置仍通过原 PUT 保存。见[路由和 DNS 单次采样](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-路由和-dns-单次采样)。

合并前后对比了同一批 512 条真实连接上的认证请求，路由与 DNS 结果一致。合并后配置请求减半，隔离负载的 35 秒 PSS 较低，Server CPU 增加。见[配置合并读取配对测量](../architecture/server-module-evidence/Proxy-Observation.md#mb-04-mihomo-配置合并读取配对测量)。

停用管理面时，TUN 的真实禁用确认与入站到期回执可同时在途。到期终态完成后，原 TUN 标记仍保留至路由验证和清理结束。重启由原 guard 核对系统代理归属，Mihomo 原连接继续转发。见[Proxy 联合安全责任](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-同次停机的-proxy-安全责任与恢复)。

设置保存使用原鉴权、响应与发布台账。调用方断线后，已受理的受管发布继续由原 operationId 对账。直连设置替换活动文件后继续完成写入或补偿，系统代理 guard 等待同一发布锁。见[设置写入工作租约](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-proxy-设置写入的工作租约)。

档案激活和配置应用在原工作租约内完成执行、审计和响应。直连配置替换活动文件后继续核对 reload 并完成档案写入或补偿。受管配置应用用原发布回执和原档案意图恢复选择。见[档案发布工作租约](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-proxy-档案发布的工作租约)。

直连 Mihomo reload 响应丢失时，档案与设置保留原磁盘配置和应用元数据，并返回待恢复。运行中的 Mihomo 可能已经应用候选配置，控制器恢复可达后仍需要核实其状态。见[直连 reload 回执丢失](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-mihomo-直连-reload-回执丢失)。

直连档案与设置在切换前持久保存原操作和磁盘检查点。Server 重启会还原仍匹配的磁盘候选并保留待恢复状态，后续配置写入被拦截。系统代理 guard 与 TUN 紧急禁用仍可接续。见[直连 reload 持久检查点](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-mihomo-直连-reload-持久检查点)。

排队订阅刷新、激活和批量刷新在原后台工作租约内按需加载执行代码。一个批次内的响应体转换和分项调度共用该次执行，实际任务及异步清理结束、原终态或待核验责任落盘后才释放。启动恢复和同键请求继续按原队列、分项 ID 与发布或草稿证据核对。见[订阅后台执行图](../architecture/server-module-evidence/Proxy-Subscriptions.md#mb-04-订阅后台执行图的可回收交接)。

Linux 已实测受管订阅激活的候选完成真实转发后停止。原 Helper 恢复旧配置，Server 重启按原激活 ID 读回失败，原活动订阅和候选草稿均保留。见[切换后的订阅激活补偿](../architecture/server-module-evidence/Proxy-Subscriptions.md#mb-04-受管-mihomo-切换后的订阅激活补偿)。

受管订阅激活期间，候选已经转发但 Helper 尚无终态时中断，重启由原发布恢复器按原激活 ID 核对并完成具名补偿。原活动订阅和草稿保持，同键返回原失败回执。原生只读查询超时仍保留待核验责任。见[Helper 中断实测](../architecture/server-module-evidence/Proxy-Subscriptions.md#mb-04-受管订阅激活期间-helper-中断)。

Linux 端口切换待核验时，guard 只有在原 Helper 应用回执与真实候选监听均得到核对后，才按已保存规则继续使用候选端口。旧监听恢复后可接续原策略。guard 的独立维护与原操作回执分开记录。见[guard 监听切换](../architecture/server-module-evidence/Proxy-Safety.md#mb-04-系统代理-guard-监听切换)。

Linux 直连监听补偿丢失应答时，再次确认原补偿可只读核对原配置摘要、认证控制器和新旧监听。证据吻合后用同一补偿 ID 完成宿主策略恢复。存在其他配置变化或候选监听仍活动时，原操作保持待核验。见[补偿效果对账](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-直连监听补偿应答丢失的效果对账)。

直连 Mihomo 档案激活与设置写入共用按需加载的执行代码。原发布检查点、系统代理归属和应用回执由 Server 保持。控制器应答丢失时，同一原操作继续等待核验，后续恢复按原 ID 读取证据。见[直连档案与设置发布执行器](../architecture/server-module-evidence/Proxy-Publication.md#mb-04-直连档案与设置发布执行器)。

运行时、概览、连接及流量在当前 Proxy 代次内合并同时在途的读取。每次采样与各 HTTP 响应分别持有租约，概览复用同代次的运行时采样。最后一个读者取消后，下一次读取等待原控制器任务及其清理完成。[只读合并器的代次归属](../architecture/server-module-evidence/Proxy-Observation.md#只读合并器的代次归属)

概览执行器在该代次中组合活动档案、恢复状态、平台能力和只读控制器观测。运行时采样已核对可达性时，概览复用该结果。控制器可达时，概览读取当前连接计数。[概览执行器边界](../architecture/server-module-evidence/Proxy-Observation.md#概览执行器的代次边界)

概览的读取编排与连接解析共用可回收代码代次。两类读取都排空后，代码才进入闲置释放，后续读取按需加载。已经返回的概览结果可独立保留。[代码回收实测](../architecture/server-module-evidence/Proxy-Observation.md#概览与连接读取共享可回收代码)

概览读取失败且作用域完成清理时，后续读取可正常进入。异步清理失败时，原采样保留资源，Proxy 管理请求受恢复门禁保护，Core 继续负责原 TUN 与系统代理的安全责任。[读取故障验收](../architecture/server-module-evidence/Proxy-Observation.md#概览读取失败与清理隔离)

设置写入与应用配置发布由 Proxy 管理作用域解析。Core 在管理入口关闭时仍通过原发布锁和原回执执行具名恢复，并保留原生 TUN 与系统代理的安全责任。[发布与恢复端口验收](../architecture/server-module-evidence/Proxy-Publication.md#应用配置写入与-core-恢复端口)

Core 调度器按原 ID 恢复已受理的受管 TUN 发布。管理队列仍按自己的原 ID 读回终态，未结案的受管网络发布继续阻止禁用启动。[Core 恢复实测](../architecture/server-module-evidence/Proxy-Safety.md#core-受管-tun-发布恢复与管理代次)

管理代次故障隔离时，Core 仍可持久化受管 TUN 的原发布结果。管理查询维持准入门禁，启用重启后由原队列读回原管理终态。[故障代次实测](../architecture/server-module-evidence/Proxy-Safety.md#管理代次已故障隔离时的-core-恢复)

首次受管 TUN 启用使用原 Proxy 队列的管理执行作用域。该作用域保护派发和原终态清理，Core 继续持有发布台账。[管理执行作用域实测](../architecture/server-module-evidence/Proxy-Safety.md#受管-tun-管理执行作用域)

受管 TUN 的显式重试要求 Mihomo 安装权限、对应提权及原操作 ID。显式受管 TUN 重试在原发布结案后继续持有同一工作租约，直到 HTTP 响应和执行作用域异步清理完成。清理失败时原代次保留租约并拒绝新管理执行。原队列的同键提交仍返回原管理回执。完整 PAM 提权路径已实测原补偿生效但响应尚未确认时中断，重启后按原 ID 和同键恢复。 [显式重试实测](../architecture/server-module-evidence/Proxy-Safety.md#完整-server-的-pam-提权与原-tun-补偿)

设置更新、档案配置应用和档案激活由当前 Proxy 代次持有前台作用域。请求断开后，已经受理的原事务仍按原回执收尾。作用域清理失败时，该代次保留工作租约并拒绝新管理调用。[前台配置写入实测](../architecture/server-module-evidence/Proxy-Publication.md#前台配置写入的原代次)

后台订阅激活占用发布锁时，等待中的前台设置写入可独立取消和排空。原订阅操作仍持有自己的工作租约和回执责任，重启按原 ID 核对结果。[订阅与前台写入实机证据](../architecture/server-module-evidence/Proxy-Subscriptions.md#订阅持锁与前台写入独立排空)

前台设置写入先占用发布锁时，后台订阅保留原队列 ID 和工作租约，取得锁后才派发。前台异步清理期间，后台可保存自己的终态并归还租约。[前台持锁实机证据](../architecture/server-module-evidence/Proxy-Subscriptions.md#前台持锁与订阅独立排空)

订阅导入、列表、下载选项和原内容读取由当前 Proxy 代次持有前台作用域。源站下载、持久草稿、响应和清理在各自请求范围完成。[前台订阅实测](../architecture/server-module-evidence/Proxy-Subscriptions.md#订阅前台导入与读取的管理作用域)

订阅导入和队列刷新各自持有源站连接，批量刷新可在该次操作内复用连接。下载正文和原作用域清理完成后关闭连接池。直连、系统代理和 TLS 信任选择继续按各自设置执行。[连接清理实测](../architecture/server-module-evidence/Proxy-Subscriptions.md#订阅源站连接的原作用域清理)

档案列表、读取、创建、修订和删除使用当前管理代次的前台作用域。修订仍按原档案的期望修订核对。[档案实测](../architecture/server-module-evidence/Proxy-Publication.md#档案管理的前台作用域)

控制器分组选择、路由切换、延迟探测和连接关闭由当前管理代次持有前台作用域。路由切换使用 Mihomo 原生模式更新，实测切换后可读回该模式。[控制器实测](../architecture/server-module-evidence/Proxy-Observation.md#mihomo-控制器前台管理作用域)

TUN 和恢复状态的管理 GET 各持当前 Proxy 代次的一项工作租约，覆盖 Core 安全状态读取、响应和作用域清理。代次故障隔离时返回 HTTP 503，宿主安全调度继续由 Core 负责。[状态响应实测](../architecture/server-module-evidence/Proxy-Observation.md#tun-与恢复状态的管理响应租约)

Proxy 管理代次故障时，组件中心的 Core 恢复查询及授权紧急停止仍按原受管操作核验。紧急停止确认原服务状态，原发布未决时关账仍受门禁保护。[授权恢复实测](../architecture/server-module-evidence/Proxy-Safety.md#proxy-隔离后的-core-授权紧急恢复)

Core 入站授权到期处理与活动 TUN 已在同一故障代次联验。入站撤销原应答被中断并在重启后确认期间，原 TUN 进程、配置、管理选路和真实 HTTP/DNS 转发保持。见[联合实测](../architecture/server-module-evidence/Proxy-Safety.md#proxy-代次隔离后的入站到期与活动-tun)。

同一隔离代次中，Core guard 仍按原代理策略修复漂移。guard 与入站到期的原 Helper 应答均在途时中断 Server，重启后已修复的代理文件及原 TUN 保持，实际代理转发通过。见[三项安全职责联验](../architecture/server-module-evidence/Proxy-Safety.md#proxy-代次隔离后的-guard-到期与-tun-联合接续)。

桌面 Proxy Manager 作为官方可选包 `relaxkonos.proxy` 在应用商店提供。安装由联合部署检查 `relaxkonos.proxy` 服务端模块及其 `server.proxy` 能力。TUN 与常规管理分别授权。打开系统代理设置时，可授权读取服务器网络地址以显示候选地址。
