# 无状态改造验收记录

本轮以 `ed1051746` 为工作区起点。只把实际发生的行为记为通过。执行过某个后端接口，不代表桌面与手机界面都通过。没有测试的格子不计为通过。

## 第 308 至 564 轮按安装模式复核

| 模式 | 应用和已验证行为 | 本轮未覆盖 |
| --- | --- | --- |
| WindowsSystem | [多份定义备份](#backup-batch-563)、[双端多项目 Compose，管道模拟](#windows-compose-batch-562)、[多项目 Compose，管道模拟](#compose-batch-560)、[书签、模板实例、入站用户联合中断与重新授权](#windows-deployment-batch-559)、[密文占用与原文件恢复](#deployment-locked-555)、[独立秘密根与模拟引擎](#deployment-windows-split-553)、[自定义部署根与模拟引擎](#deployment-windows-custom-551)、[单服务保留实例授权与整机卸载，模拟引擎清单](#deployment-windows-542)、[Nginx 首次查询](#windows-nginx-inventory-526)、[Nginx Android 交接](#windows-nginx-android-525)、[Nginx 桌面交接](#windows-nginx-desktop-524)、[Nginx 保留目录恢复](#windows-nginx-recovery-523)、[独立处置 Nginx 保留目录](#windows-nginx-retention-522)、[Android 空账本卸载交接](#retirement-handoff-521)、[桌面空账本卸载交接](#windows-retirement-handoff-520)、[空账本第 6 阶段交接](#retirement-uninstall-519)、[固定发布中断恢复](#windows-fixed-publication-518)、[已发布入站逐项处置](#windows-runtime-retirement-516)、[到期结案和重启](#windows-expiry-rejoin-515)、[双端确认空账本处置](#retirement-clients-510)、[空账本处置和重装](#retirement-508)、[在线移除草稿](#online-draft-507)、[停用入站草稿](#inbound-draft-505)、[已撤销入站订阅双端交接](#inbound-subscription-504)、[系统版接口](#inbound-subscription-503)、[授权顺序与重复记录](#business-order-502)、[HTTPS 书签与历史联合交接](#windows-browser-499)、[入站回执表结构检查](#inbound-uninstall-498)、[双端代理用户交接](#inbound-uninstall-497)、[代理用户独立移除](#inbound-uninstall-496)、[证书与凭据联合卸载](#inbound-uninstall-495)、[入站文件缺失保护](#inbound-uninstall-494)、[双端入站凭据交接](#inbound-uninstall-493)、[入站凭据交接与重装](#inbound-uninstall-491)、[Android 证书授权和卸载](#certificate-uninstall-488)、[桌面证书授权和卸载](#certificate-uninstall-487)、[单张证书交接与重装回执](#certificate-uninstall-486)、[原生桌面授权删除历史并保留书签](#native-history-483)、[历史与书签联合卸载](#history-system-482)、[组件移除后书签回滚与恢复](#windows-bookmark-rollback-480)、[运行中 Nginx 与账号书签联合卸载](#windows-nginx-bookmarks-479)、[Compose 双端交接与自定义目录](#windows-compose-clients-478)、[Compose 授权与模拟引擎](#windows-compose-pipe-477)、[遗留副本与桌面预览](#windows-sqlite-preview-475)、[数据库组恢复](#windows-sqlite-recovery-474)、[桌面代理与备份双端复验](#desktop-proxy-468)、[桌面书签交接](#desktop-bookmarks-467)、[三类撤销和 Android 代理交接](#windows-revocation-466)、[隧道双端交接](#tunnel-windows-462)、[自定义 Compose 存储](#compose-storage-452)、[Android 交接定义备份](#android-backup-451)、[重装身份配对](#identity-pair-448)、[备份密文删除中断](#pending-backup-447)、[自定义备份目录](#custom-backup-446)、[主库文件拒绝删除](#database-stop-445)、[桌面授权删除备份](#backup-desktop-444)、[定义备份卸载交接](#backup-handoff-443)、[程序删除中断](#partial-program-438)、[清空中断与原身份重装](#system-partial-437)、[运行中 Nginx](#running-nginx-434)、[首项程序删除前续跑](#program-retry-432)、[真实 Nginx 移除](#nginx-removal-431)、[桌面隧道授权交接](#tunnel-desktop-430)、[隧道及令牌卸载](#tunnel-uninstall-429)、[桌面代理授权交接](#proxy-desktop-windows-427)、[代理和书签组合卸载](#proxy-uninstall-425)、[书签卸载与重装](#bookmark-uninstall-423)、[归档失败清理复验](#uninstall-staging-422)、[续跑与残留](#win-uninstall-retry-421)、[组件批次与清空](#component-batch-419)、[隧道凭据条件写入](#tunnel-token-418)、[隧道档案删除与清空预检](#tunnel-profile-415)、[Tailscale 全部路由](#tailscale-routes-406)、[安装和凭据授权交接](#installation-control-397)、[SMB 空清单与非空拒绝](#smb-ownership-395)、[跨机转交订阅至平板](#subscription-tablet-394)、[实体平板规则直连交接](#windows-tablet-392)、[防火墙责任记录保留](#firewall-retention-390)、[Tailscale 服务禁用与恢复](#tailscale-disable-386)、[Tailscale 台账清空检查](#tailscale-purge-384)、[清空中断与原身份重装](#purge-revision-383)、[主库原地变更时的卸载协调器](#purge-revision-382)、[防火墙跨端写入与超时后核验](#windows-guard-377)、[Core 监听失联、原身份复查和原账号删除后的结案](#windows-guard-376)、[防火墙规则写入、控制台中断恢复与清空留存](#windows-guard-375)、[防火墙应用与服务约束交接](#firewall-identity-371)、[部署器按端口复核防火墙规则](#firewall-receipt-365)。入站代理[存量连接到期](#windows-expiry-stream-308)。原生 Nginx [在线变更](#nginx-live-311)、[回滚](#nginx-rollback-312)、[清空重装](#nginx-live-purge-313)、[更换主进程后核查](#nginx-master-314)和[人工恢复原配置](#nginx-master-316)。[323–325 版启动和 TLS 失败记录](#nginx-preflight-325)。修复后通过 [HTTPS 在线变更和中断核查](#nginx-tls-326)与[未决时清空重装](#nginx-tls-purge-327)。[主备证书切换和证书目录卸载保护](#nginx-windows-350)、[三工作进程及未决时清空重装](#nginx-workers-351)、[无关进程复用旧主进程 PID 时核查证书切换](#nginx-pid-352)。[SMB 隐藏共享冲突和清空后独立访问](#smb-scope-353)、[SMB 目录身份替换与重装后重新发现](#smb-identity-354)、[桌面本机与 SSH 活动共享预览](#smb-preview-355)、[SMB 同名重建后旧评审失效](#smb-generation-356)、[防火墙配置文件与控制权交接](#firewall-profiles-357)、[原生过滤范围与交接后旧目标拒绝](#firewall-ranges-358)、[Windows 防火墙跨端双向交接](#firewall-handoff-359)、[Guardian 未决启动与控制器接管](#guardian-pending-360)、[362 双台账复核](#guardian-journals-362)、[363 运行中交接](#guardian-live-363) | 防火墙物理断网、新主进程本身取得相同 PID 的实机核查、非空受管 SMB 定义移除 |
| LinuxSystem | [双端多份备份](#backup-clients-564)、[多份定义备份](#backup-batch-563)、[双端交接多个 Compose 项目](#compose-batch-clients-561)、[多项目 Compose](#compose-batch-560)、[程序和数据清理失败](#linux-approval-558)、[660 包保留卸载复验](#purge-approval-557)、[书签、历史与多服务实例联合交接](#deployment-batch-556)、[秘密恢复修复后的多服务复验](#deployment-recovery-554)、[独立秘密根交接](#deployment-split-552)、[自定义备份根回归](#backup-root-550)、[单服务与多服务自定义部署根](#deployment-custom-549)、[多服务 Android 模拟器授权与单卷处置](#deployment-managed-android-548)、[多服务桌面交接和重装后单卷处置](#deployment-managed-desktop-547)、[重装后 Android 模拟器独立销毁保留卷](#deployment-volume-android-541)、[重装后桌面独立销毁保留卷](#deployment-volume-desktop-540)、[Android 交接保留实例](#deployment-android-538)、[桌面交接保留实例](#deployment-desktop-537)、[保留实例卸载重装](#deployment-linux-536)、[空账本双端交接](#retirement-handoff-521)、[空账本第 6 阶段交接](#retirement-uninstall-519)、[固定发布中断恢复](#fixed-publication-517)、[已发布入站逐项处置](#runtime-retirement-514)、[独立到期与重启](#expiry-rejoin-513)、[双端确认空账本处置](#retirement-clients-510)、[空账本处置和重装](#retirement-508)、[在线移除草稿](#online-draft-507)、[停用入站草稿](#inbound-draft-505)、[已撤销入站订阅双端交接](#inbound-subscription-504)、[系统版接口](#inbound-subscription-503)、[授权顺序与重复记录](#business-order-502)、[入站回执表结构检查](#inbound-uninstall-498)、[双端代理用户交接](#inbound-uninstall-497)、[代理用户独立移除](#inbound-uninstall-496)、[证书与凭据联合卸载](#inbound-uninstall-495)、[入站文件缺失保护](#inbound-uninstall-494)、[双端入站凭据交接](#inbound-uninstall-492)、[入站凭据交接与重装](#inbound-uninstall-490)、[桌面和 Android 证书交接](#certificate-uninstall-489)、[单张证书交接与重装回执](#certificate-uninstall-485)、[证书删除、TLS 恢复与重启回执](#certificate-removal-484)、[原生桌面授权删除历史并保留书签](#native-history-483)、[历史与书签联合卸载](#history-system-482)、[非空 WAL 与热回滚日志恢复](#system-sqlite-journals-473)、[三份 SQLite 库恢复](#system-sqlite-recovery-472)、[Compose 自定义目录双端交接](#compose-custom-clients-469)、[桌面代理组合交接](#desktop-proxy-468)、[桌面书签交接](#desktop-bookmarks-467)、[Mihomo 查询和清空复验](#proxy-inventory-465)、[Android 代理组合交接](#proxy-android-464)、[三类授权撤销](#revocation-post-463)、[Android 隧道卸载交接](#tunnel-android-461)、[隧道撤销与重装](#tunnel-post-460)、[双端定义备份交接](#backup-linux-clients-459)、[Compose 客户端交接](#compose-cross-host-458)、[Compose 第 6 阶段与停服后卷漂移](#compose-handoff-455)、[Compose 删源和重装清空](#compose-installed-454)、[自定义 Compose 存储](#compose-storage-452)、[备份授权响应](#android-backup-451)、[重装身份配对](#linux-identity-pair-449)、[自定义备份目录](#custom-backup-446)、[定义备份卸载交接](#backup-handoff-443)、[定义备份独立删除](#backup-removal-441)、[程序删除中断](#system-program-439)、[清空中断与原身份重装](#system-partial-437)、[首项程序删除前续跑](#program-retry-432)、[Nginx 文件保留](#nginx-removal-431)、[隧道和多应用混合卸载](#tunnel-uninstall-429)、[代理和书签组合卸载](#proxy-uninstall-425)、[书签卸载与重装](#bookmark-uninstall-423)、[归档失败清理复验](#uninstall-staging-422)、[跨进程续跑](#uninstall-retry-420)、[组件批次与清空](#component-batch-419)、[隧道凭据条件写入](#tunnel-token-418)、[隧道界面删除与交接](#tunnel-ui-417)、[Guardian 停服心跳](#guardian-heartbeat-416)、[隧道凭据删除与跨端接管](#tunnel-profile-415)、[隧道定义删除与交接](#tunnel-removal-414)、[桌面与移动端同步](#alert-sync-413)、[Android 告警确认](#alert-filters-412)、[网络详情超时](#docker-network-inspect-411)、[卸载归属与跨启动恢复](#worker-uninstall-410)、[SSH.NET 实际采集](#worker-ssh-409)、[桌面卸载预览与监测服务](#worker-preview-408)、[Docker 错误响应与超时](#docker-response-407)、[Tailscale 写入契约与撤权](#tailscale-routes-406)、[应用部署加密定义及卷恢复](#deployment-mobile-405)、[Guardian 加密恢复和清空重装](#guardian-mobile-404)、[Docker API 与清单停服监测](#docker-watch-api-403)、[Docker 监测升级与回退](#docker-rollback-402)、[Docker 停服监测与接回](#docker-standby-401)、[MySQL 初始化拒绝、恢复与中断](#mysql-initialize-400)、[MySQL 安装、维护交接与保留重装](#mysql-maintenance-399)、[PostgreSQL 双集群维护交接和单集群恢复](#postgresql-maintenance-398)、[Samba 共享保留复验](#smb-ownership-395)、[平板恢复跨机订阅](#subscription-tablet-394)、[实体平板双库目录与重装](#database-tablet-393)、[实体平板 UFW 交接](#ufw-tablet-391)、[防火墙责任记录保留](#firewall-retention-390)、[UFW 双向默认拒绝跨端交接](#ufw-handoff-389)、[UFW 默认主动拒绝及回滚](#ufw-default-reject-388)、[Docker 无人登录的清单超时和恢复](#docker-probe-387)、[Tailscale 禁用启动与恢复](#tailscale-disable-385)、[Tailscale 台账清空检查](#tailscale-purge-384)、[清空中断与原身份重装](#purge-revision-383)、[主库原地变更时的卸载协调器](#purge-revision-382)、[UFW 主动拒绝跨端交接](#ufw-reject-381)、[UFW 主动拒绝与管理连接恢复](#ufw-reject-380)、[Docker 请求期间暂停进程](#docker-probe-379)、[Docker 后台引擎信息超时与恢复](#docker-probe-378)、[377 版 UFW 中断与台账复验](#windows-guard-377)、[共享接口更新后 UFW 规则与默认策略回归](#windows-guard-375)、[UFW 默认策略跨端接管](#ufw-handoff-374)、[UFW 双栈默认策略与中途恢复](#ufw-defaults-373)、[UFW 独立控制台中断](#ufw-supervisor-372)、[显式 SMB 保留、清空与重装](#samba-ledger-369)、[独立 Samba 实例拦截](#samba-process-368)、[Samba 服务私有挂载与清空](#samba-namespace-367)。[UFW 原生写入与管理连接断开恢复](#ufw-control-366)。事件告警中心与 Docker 的[停止和恢复](#docker-heartbeat-309)、[异常退出及离线恢复](#docker-heartbeat-310)、[全程离线时补报](#docker-heartbeat-315)、[进程暂停和单元冻结](#docker-suspension-361)、[进程可调度时的引擎信息超时](#docker-info-364)、[四类资源清单超时](#docker-inventory-366)。文件服务[单个 Samba 定义授权移除](#samba-remove-317)、[双端交接](#samba-remove-318)、[多共享中单独移除](#samba-remove-319)、[多共享双端复核](#samba-remove-320)、[多文件中的共享定义移除](#samba-remove-321)和[交接复核](#samba-remove-322)。原生 Nginx [主备证书切换与中断恢复](#nginx-tls-linux-328)。事件告警中心[应用部署与 Compose 补报](#terminal-alert-329)、[模块停用隔离](#terminal-alert-330)、[真实镜像部署补报](#deployment-alert-331)。应用部署[中断后的候选容器核对](#deployment-candidate-332)与[首次检查前的同名替换](#deployment-create-333)。[空目录接回带卷和无卷应用](#deployment-volumes-334)、[保留秘密版本与回滚](#deployment-secrets-335)、[恢复后双会话交接](#deployment-handoff-336)、[停用模块后的秘密目录保护](#deployment-purge-336)、[已集成的 Nginx 站点接回](#deployment-site-338)、[无站点部署复验](#deployment-mounts-338)、[请求执行期间交接](#deployment-control-339)、[定义写入后断连](#deployment-disconnect-340)、[提交后强停 Core](#deployment-atomic-341)、[整批秘密的两次强停](#deployment-publication-342)、[普通应用删除中断](#deployment-removal-343)、[Nginx 站点解绑](#deployment-site-removal-344)、[网站发布冲突和重放](#website-draft-345)、[部署切换与回滚](#deployment-switch-346)、[回滚后接回原容器与草稿](#deployment-switch-347)、[双域名 HTTPS 切换和恢复](#deployment-tls-348)、[证书目录清空保护](#certificate-purge-349)、[Guardian 隔离启动与异常恢复](#guardian-pending-360)、[362 双台账复核](#guardian-journals-362) | 宿主 AppArmor 限制下的 MySQL 初始化、同一停机窗口内多次故障的完整重建、非空的受管 SMB 定义移除 |
| WindowsUser | [659 包跨进程清空批准前后失败](#purge-approval-557)、[564 包跨进程复验](#business-order-502)、[562 包跨进程复验](#personal-browser-501)、[书签与历史停服交接（跨进程测试）](#personal-browser-500)、[防火墙共享预检与模拟操作](#firewall-retention-390)、[共享预检与模拟操作](#tailscale-disable-386)、[Tailscale 回执变化的模拟删除](#tailscale-purge-384)、[卸载协调器程序与模拟删除](#purge-revision-382) | 仍需在非管理员桌面确认专属 Helper 的 UAC |
| LinuxUser | [程序修复、三库恢复与清空](#linux-approval-558)、[660 包保留、重装和清空](#purge-approval-557)、[563 包浏览器交接复验](#business-order-502)、[历史和书签联合卸载及重装回执](#browser-history-481)、[三库及事务日志恢复](#linux-user-databases-476)、[恢复文件与桌面预览](#sqlite-recovery-preview-471)、[清空中断后的主库与日志恢复](#sqlite-recovery-470)、[书签撤销及代理拒绝](#revocation-post-463)、[隧道卸载权限拒绝](#tunnel-windows-462)、[自定义 Compose 存储](#compose-storage-452)、[主库与写前日志变化](#database-reinstall-450)、[重装身份配对](#linux-identity-pair-449)、[主库目录删除受阻](#database-stop-445)、[备份清单丢失后的重装](#backup-orphans-440)、[程序删除中断](#partial-program-438)、[缓存删除失败与原身份重装](#partial-data-436)、[首项程序删除前续跑](#user-retry-433)、[Nginx 文件保留](#nginx-removal-431)、[隧道授权拒绝](#tunnel-uninstall-429)、[代理授权拒绝](#proxy-uninstall-425)、[书签卸载与重装](#bookmark-uninstall-423)、[隧道接口权限拒绝](#tunnel-profile-415)、[Tailscale 全部路由](#tailscale-routes-406)、[防火墙责任记录保留](#firewall-retention-390)、[Tailscale 禁用启动与恢复](#tailscale-disable-385)、[Tailscale 台账清空检查](#tailscale-purge-384)、[主库原地变更与清空中断重装](#purge-revision-382)、[异常待启动记录与恢复](#guardian-user-370)、[Guardian 独立运行、业务加密恢复与卸载，浏览器和注册表交接](#guardian-pending-360)、[362 双台账复核](#guardian-journals-362) | 未验证整机断电或台账与锁文件一起回滚 |

[第 564 轮 Linux 系统版双端交接多份定义备份](#backup-clients-564)。[第 563 轮 两种系统版同一应用的多份定义备份](#backup-batch-563)。[第 562 轮 Windows 系统版跨机交接两个 Compose 项目](#windows-compose-batch-562)。[第 561 轮 双端交接多个 Compose 项目](#compose-batch-clients-561)。[第 560 轮 系统版多项目 Compose 卸载](#compose-batch-560)。[第 559 轮 Windows 联合卸载中断和重新授权](#windows-deployment-batch-559)。[第 558 轮 Linux 两种模式程序与清空中断](#linux-approval-558)。[第 557 轮清空批准与恢复标志核对](#purge-approval-557)。[第 556 轮书签、历史和多服务模板实例联合交接](#deployment-batch-556)。[第 555 轮 Windows 系统版密文写回中断](#deployment-locked-555)。[第 554 轮秘密替换回归与 Linux 多服务复验](#deployment-recovery-554)。[第 553 轮 Windows 系统版独立秘密根](#deployment-windows-split-553)。[第 552 轮 Linux 系统版独立秘密根](#deployment-split-552)。[第 551 轮 Windows 系统版自定义部署根](#deployment-windows-custom-551)。[第 550 轮自定义备份根回归](#backup-root-550)。[第 549 轮自定义部署目录的系统版交接](#deployment-custom-549)。[第 548 轮多服务 Android 模拟器授权与单卷处置](#deployment-managed-android-548)。[第 547 轮多服务桌面授权与重装后单卷处置](#deployment-managed-desktop-547)。[第 546 轮双服务实例和单卷销毁](#deployment-compose-546)覆盖在线与第 6 阶段交接。[第 545 轮双服务保留式卸载与重装](#deployment-compose-545)在 Ubuntu 私有引擎验证原卷和修订恢复。[第 544 轮多服务激活核对](#deployment-compose-544)覆盖原数据库容器被替换的情形。[第 543 轮双服务模板](#deployment-compose-543)在 Ubuntu 私有引擎验证首次安装及 Core 重启。[第 539 轮单卷独立销毁](#deployment-volume-539)在 Ubuntu 私有 Docker 引擎验证删除、回执和同名替换。[第 535 轮保留实例离线授权](#deployment-uninstall-535)在 Ubuntu 私有系统验证至第 6 阶段，后续程序移除刻意拒绝。[第 534 轮 Android 保留实例确认](#deployment-android-534)只计自动化和模拟器。[第 527 轮部署挂载清理](#deployment-mount-527)、[第 528 轮模板重装](#deployment-template-528)、[第 529 轮重装冲突](#deployment-input-529)、[第 530 轮取消清理](#deployment-cancel-530)、[第 531 轮原容器恢复](#deployment-restart-531)、[第 532 轮独立销毁](#deployment-removal-532)与[第 533 轮响应保护](#deployment-desktop-533)中的容器测试只计 Ubuntu 私有系统与独立 Docker 引擎。[桌面浏览器卸载授权专项](#bookmark-desktop-424)只计入客户端自动化。[Compose 单项目源文件删除](#compose-discard-453)使用 Ubuntu 实际引擎与临时 HTTP 宿主，不计入安装模式验收。[Compose 卸载授权双端接入](#compose-clients-456)只计入客户端自动化。[Android 授权弹窗](#compose-android-457)使用模拟器和测试网关。

## 安装与卸载

| 模式 | 发行包与环境 | 已复核 | 未覆盖 |
| --- | --- | --- | --- |
| LinuxSystem | Ubuntu 26.04，Linux x64 06、50、53、55、56、58、59、62、64、65、76、77、79、80、83、84、86、88、89、90、91、92、93、95、96、98、99、100、106、107、108、111、113、117、118、120、122、124、125、126、127、128、129、130、131、132、133、134、135、136、138、139、143、146、148、150、181、193、196、197、200、217、221、222、223、224、225、226、228、229、230、231、232（含隔离验收）、239、241、242、243、[360（隔离启动）](#guardian-pending-360)、[362 双台账复核](#guardian-journals-362) | 243 版经隔离系统启动验证已恢复订阅的档案引用及重启后保护。 242 版验证[清空阻断项](#242-版清空阻断项)中的模块和部署目录。 241 版隔离验证书签评审的控制权交接与并发确认。239 版独立代理配置、运行中操作、TUN 暂存与发布文件逐项阻止清空。232 版隔离回归主备证书切换及三种中断。231 版验证主备证书切换、桌面与 Android 模拟器交接及三种中断核对。230 版验证自定义部署目录跨配置保留。229 版隔离验证证书续期双向交接、断点恢复和密钥恢复。228 版隔离验证 PostgreSQL 备份双向交接与强停后结案。217 至 221、221 至 222、222 至 223、223 至 224、224 至 225、225 至 226、226 至 228、228 至 229、229 至 230、230 至 231 原位升级通过，身份不变，独立服务连续。226 版隔离启动核对订阅及部署目录保留和 Guardian 接回。200 版核对清空前残留草稿及删除途中两次范围变化，重装保留身份。已清空 p5accept，三次重装健康。核对错误 ID、保留依赖 Guardian、嵌套组件及未决事务均在停服前拒绝。保留重装四项身份值一致，清空重装四项均改变。第三方服务状态及主进程连续 | 宿主未选第三方组件。44 版在私有 systemd 中选择移除 FRP 并核对保留与重试，未重启整机 |
| LinuxUser | Ubuntu 26.04，Linux x64 02 至 05、08 至 15、53、55、62、65、77、84、93、95、99、107、121、122、127、128、132、135、148、150、178、195、200、201、224、225、226、230、231、239、241、242、243、[360](#guardian-pending-360)、[362 双台账复核](#guardian-journals-362) | 243 版验证代理模式拒绝与订阅、档案两项保留。 242 版验证[清空阻断项](#242-版清空阻断项)中的模块和书签。 241 版通过书签集合独立评审、保留重装、清空后加密恢复及跨机发送。239 版独立代理配置、运行中操作、TUN 暂存与发布文件逐项阻止清空。231 版保留和清空重装前后，七条 Nginx 请求均被安装模式拒绝。230 版自定义部署目录阻止清空。226 版核对无待处理草稿的订阅及部署目录保留。225 版验证 Registry 交接与条件写，224 版已验证书签保留、明确删除、清空后加密恢复与会话交接。200 版程序已移除后，未决操作和空证书目录替换均阻止数据清空。02 和 15 关闭 Guardian，03 至 05 开启。保留重装沿用身份与密钥，显式清空后重装得到新身份。未确认、嵌套组件、未决事务、保留内置执行器与未交接负载均在停服前拒绝 | 仅支持用户目录内平台卸载，不接管系统组件。14、55、62、77、84、93、107、121、122、127、128、132、135、148 和 150 已验证同版本独立 Guardian 保留与接回。77 版已验拒绝 76 版程序，跨版本交接与整机重启待测 |
| WindowsSystem | Windows 11 Home VMware，Windows x64 04、14、21、22、24、158、161–163、165–167、168、170–176、182、200、222、224、226、227、229、230、231、232、239、241、242、326、[360](#guardian-pending-360)、[362 双台账复核](#guardian-journals-362)、[363](#guardian-live-363)、[375](#windows-guard-375)、[376](#windows-guard-376)、[377](#windows-guard-377) | 376 版原地升级后复核已恢复的未决操作。375 版平台清空后原生拒绝规则与六份执行回执保持原值。[第 327 轮](#nginx-tls-purge-327)验证 326 版未决 HTTPS 站点在清空及重装后保留，旧安装授权隔离。242 版验证[清空阻断项](#242-版清空阻断项)中的模块、书签与订阅组合、代理、隧道及部署目录。 241 版验证真实书签清空前后预检、控制权交接和跨机接收。239 版独立代理配置、运行中操作、TUN 暂存与发布文件逐项阻止清空。232 版独立 Nginx 原生读取和平台清空重装后重新发现通过。231 版原生 Nginx 清单不可用，三条旧接口已退役，普通账户 SMB 拒绝提权，六步清空通过。230 版自定义部署目录切回默认配置并保留重装后阻止清空。229 版停服空扫描、模拟双向交接与清空阻断通过。227 版通过 Windows SMB 服务管道、权限切换与平台清空后的文件读写核对。226 版验证书签与订阅保留重装、单独存在订阅或部署文件时拒绝清空。224 版已验书签保留、3 类卸载中途变更与 Guardian 接回。222 版已验订阅双向交接、策略阻止两种卸载与清空回执。200 版已验晚到未决事务、空证书目录替换、原身份重装和显式组件失败重试。167 版订阅独立运行及真实下载通过。163 版六服务、自动拉起、保留与清空重装通过。两种卸载均可保留独立 Guardian 并在同版本接回 | 24 版验证显式选择 Mihomo 时的拒绝、修复重试与回执。未删除真实第三方组件 |
| WindowsUser | 同一虚拟机，全新普通权限交互会话，Windows x64 04 | 用户确认专属 Helper 的 UAC。启动项、服务、健康检查、两项停服前拒绝、保留重装和清空重装通过。此模式不提供 Guardian | 04 版未选第三方组件，200 版新增验收分支尚未在非管理员交互会话复测，未验证跨账号提权 |

04 版两种 Windows 模式各安装三次，比较安装 ID、JWT 密钥、审计实例 ID 和审计 HMAC 密钥。保留后四项一致，显式清空后四项均改变。独立文件内容不变。末次卸载后复核无测试服务、进程、自启动项、程序和数据目录。临时验收任务已注销。

| 证据 | SHA-256 |
| --- | --- |
| Linux x64 Server 0.3.0-dev.stateless04 | `f6828c44ac5246dd64133f227332ea4322cfe83d284da2e7a27ca0be57115790` |
| Linux x64 Server 0.3.0-dev.stateless05 | `11320cdf066f3a7aa6895d48fe53bf69b9e2cedec9ab2d9488a875a44361ccf2` |
| Linux x64 Server 0.3.0-dev.stateless06 | `30b1c1bf0563e933f3877b69e487da46598f75e48ca29d135566d614b23ff655` |
| Windows x64 Server 0.3.0-dev.stateless04 | `1822e7803324531e5ce994885bb217f089434ab3ecb41e05a9e16103f8524177` |
| 本机 artifacts/stateless-windows-evidence/system.log | `a577219b91f8c9886aa8a36abaa981e1586c2551662757c7c1eacb3def75b0da` |
| 本机 artifacts/stateless-windows-evidence/personal.log | `3d42db1b3147a95af714479f1cdd702f98a848e9cf2debf1a3c5bb7fe7855abe` |

复验使用独立账号或可恢复的空白虚拟机。涉及 Core、共享协议、部署引擎及 Guardian，使用整包覆盖它们的组合行为。04 包生成后新增的 FRPC 代码不在该包实机结论内。

- 在 Ubuntu 使用非 root 测试账号运行 [Linux 验收脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)。参数依次为发行包 ZIP、可信摘要、`true` 和可选的 `--authenticated`。每次出现 `Ready for private PAM input` 时从标准输入读取同一测试账号的一行密码。请求发送前核对 Unix 套接字的对端 PID、UID 和可执行文件。当前脚本在清空后还会以第二个设备身份登录并切回首个设备，启用 Guardian 时共六次登录，关闭时共四次。勿在参数或日志里传递口令。脚本只清理本次生成的临时 XDG 根。
- 在空白 Windows 虚拟机上使用 [Windows 验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，以 `-Bundle` 指向完整解包目录，指定 `-Mode windowsSystem` 或 `-Mode windowsUser` 和 `-ConfirmMachineChanges`。分别使用管理员与普通权限，个人版由交互用户确认 UAC。测试会删除本次创建的实例及数据，检测到已有安装时拒绝运行。可附加 `-ExerciseLatePurgeRefusal` 测试两次晚到变更与原身份重装，并用 `-ExerciseCleanupRetry` 检查有争议的 Mihomo 记录、移除测试记录后重试和外部回执。要求本安装模式的外部回执目录不存在。个人版同时启用两个选项预计需在桌面确认 10 次 UAC。

- [Linux 系统版验收脚本](../../Tests/Deployment/linux_system_stateless_acceptance.sh) 使用已核验的解包目录、预期当前版本和模式参数。`--upgrade-only` 按现有安装 ID 升级，在核对版本与清空预检后退出。`--confirm-purge-and-reinstall` 仅用于明确允许删除现有安装及数据的测试机。脚本要求现有测试机采用 LAN 5000、已开启 Docker 和 Guardian，重装文件权限改用 restricted。当前验收包与安装版本不同时，先按原安装 ID 执行系统升级并核对原身份，再使用同版本卸载器。06 包实测 Nginx、Squid、Docker 主进程未变，Mihomo 与 sing-box 维持原停用状态。未向外部服务写入业务配置。
- [系统版 HTTP 验收](../../Tests/Deployment/linux_system_authenticated.py) 在测试机本地核实 Core 可执行文件和回环 TCP 对端后登录。06 包下 13 个读取接口返回 200。以下按实际观察结果判定。

### 系统版升级与专项实测

因 Core 的操作授权、路由注册和共享契约变化，使用完整 Linux x64 发行包从 06 逐次升级。每次均核实安装 ID、当前版本和健康状态，Docker、Squid、Nginx 主进程未变。

- `0.3.0-dev.stateless07`，SHA-256 `409032e5b0c083b061df2988d17d4331f35feaf53a50a6b2f6670e2a5a0c0ec6`。[Compose 验收](../../Tests/Deployment/linux_compose_stateless_acceptance.sh) 使用已安装的 Docker 29.8.2、Compose 5.6.0、已有 redis:8-alpine 镜像、独立项目和项目卷，未发布端口。通过包校验及摘要固定可信程序，临时 systemd 配置在验收后撤下。两次运行均拒绝旧项目修订和源文件变化（409）、无操作授权的提交（403），按评审授权后由 A 发布到 B，原意图重放和查询返回 Verified，同号换意图返回 409。第二次在移除临时配置并重启 Core 后重新登录，仍能查到原回执。已清理测试容器、网络、卷。未验证掉电、外部卷清理或无人值守的长期配置。
- `0.3.0-dev.stateless08`，SHA-256 `e06398a946bdc80f5760649f73597eb9e386bc3305320ed0fafdefdc326996f1`。14 个读取接口均返回 200。旧 PUT enabled、PUT defaults 和 POST rules 对已登录的空请求返回 404 或 405。UFW 处于停用状态，规则返回 unavailable 与 inactive，策略保留一个停用的 ufw 配置，均无写修订。未启用 UFW 或中断管理连接。Windows 本机只读专项观察到 777 条规则和 3 个配置，覆盖为 partial，未做写入。进程中断恢复使用隔离夹具。

- `0.3.0-dev.stateless09`，SHA-256 `9fa1dd52a6c7f27a0c5b222c3750824841da5aa2759b5316248efe543af5d722`。08 在 LinuxUser 重启后出现排队的 Guardian 客户端断连。09 保留 Unix 监听器，断开空连接后用 4 个客户端并发读取 64 次，未重发已发送请求。Windows 临时 Agent 的同组 IPC 测试也通过。LinuxUser 完整重跑心跳、脚本、保留、显式清空、PAM 重新登录和加密恢复，试验目录已清理。LinuxSystem 升级后重跑 14 个读取接口与旧写入口拒绝测试，均通过。
- 平板隔离包使用生产页面和测试网关。防火墙 14 项、Squid 8 项分别独立运行通过，前者两项首次超时后重跑通过，整组同进程运行未通过。临时包已移除。后续回滚回执分类和提示调整另用单元测试核对，未在该轮设备测试内。

- `0.3.0-dev.stateless10`，SHA-256 `79219496c4bed1fcea0c12798e0603289b35ebbcfe91c3c9c1f32c9a28e07068`。09 的 SignalR 长轮询在创建 PTY 时无法取得当前 HTTP 身份。10 改为从 Hub 连接核对执行身份后传给 PTY 工厂。Ubuntu 个人版和系统版均实测 `/hubs/terminals` 协商、启动、断开、重新枚举、按会话 ID 附加、输出回放、调整尺寸、继续输入和关闭。个人版使用本地 Unix 套接字，系统版用核实对端的回环 TCP。系统版升级后又核对了 14 个 HTTP 接口和三个旧写路由，个人版重跑完整安装与清空流程。
- Windows 通过 `--terminal-windows-only` 和 `--terminal-lifecycle-only`、Explorer 597 项、图片查看器、记事本、SFTP 窗口、转发、终端页签和断开测试。Android 1,995 项单元测试通过，标准调试包与设备测试包均已构建。

- `0.3.0-dev.stateless11`，SHA-256 `2afe56493ccb5da2145dddf293c426daef39f80f42976c6bf65395fa28e2a1fc`。Ubuntu 临时个人版执行登录态验收，覆盖 Guardian 断线期间的故障和恢复、偏好与注册表条件写入、清空前后会话隔离。原令牌仅在已解除目录链接的私有内存文件中跨重装传递。系统版、Squid 和 Nginx 进程未换代。

- `0.3.0-dev.stateless12`，SHA-256 `c7a3bce5aee9061a91d1774b08e357dfcac2d0133b2f3b181b19059fd8706479`。增加已交付序号上界。Ubuntu 临时个人版保留重装后读取相同的两条事件与唯一已恢复告警，清空重装后旧告警和事件均为空。Windows 本机临时 Agent 的 IPC 与断连后并发读取通过。

- `0.3.0-dev.stateless13`，SHA-256 `2041a486d28be51c4642d9d2e8c307f504dc100a65fc849e5843a748a0898b63`。Ubuntu 个人版用 pidfd 暂停临时 Agent，观察到一条打开的告警，继续运行后恢复，故障计数保持 1。保留重装后再次核对故障及恢复事件，清空后重新登录，两个来源的旧事件均为空。系统版从 10 升级，核对 15 个 HTTP 读取接口、三个旧防火墙写入口拒绝、终端重连、Agent 交付游标约束与 Core 健康心跳检查点，Docker、Nginx 和 Squid 主进程保持不变。系统版未暂停 Agent。

- `0.3.0-dev.stateless14`，SHA-256 `b8094cd74afa380102cb7a37d480de3d527280ada2e7a6ae11093470baab1e27`。Ubuntu 个人版用真实发行引擎验证独立 Guardian。引用 Server 目录的任务在停服前阻断保留。普通卸载拒绝未交接负载。分别在保留平台数据及清空平台数据时选择保留 Agent，程序目录消失后仍能认证读取、观测心跳增长。重装后 Agent、子进程 PID 与 IPC 密钥未变，安装 ID 按选择保留或更新。验证子进程不继承 Guardian、JWT、审计和恢复配置。撤销任务后再次清空，两类目录均已删除。
- Windows 本机临时 Agent 通过 `--guardian-agent-live`，含真实子进程失败、私有 IPC 重读和确认清理。Windows 与 Ubuntu 的 `--guardian-monitor-live` 使用随机不存在的服务名和回环端点，实测重启失败进入时间线，健康状态由 503 变成 200 后唯一告警关闭。未让现有系统服务故障。

- Windows x64 `0.3.0-dev.stateless14`，SHA-256 `027605b224bb7e2af7501749d3207c5fffaf401eab3f0dfe098198a8f6b753f7`。系统版三次安装均建立事件库。受控停止 Server 服务后，健康检查自动恢复，Server PID 改变，Guardian 与专属 Helper PID 不变。卸载阻断、保留、清空及末次残留检查通过。
- Ubuntu 14、15 还通过正式 Linux 启动器的卸载、查询和同操作号重放。重装后重放没有重复卸载。启动器 SHA-256 为 `e6a2a96511fc0798b75743da0362641dc0d577a7d4886113002dc70c21379cbd`，个人版引擎为 `e0b3519b33872649dce3f56607f9eb2601a9ec1105abc07a751b2c3225791f28`。ServerCenter 1.0.2 安装包、桌面预览和选择检查通过。
- Linux x64 `0.3.0-dev.stateless15`，SHA-256 `0270f91166c0614939c23af321eec1f0cb53f13724697e9688388b1de26c89b9`。个人版实测登录后导出、拒绝篡改和同 ID 覆盖。清空重装后拒绝跨用途密文，合法定义恢复为停止状态，开机启动已关闭，显式启动和清理通过。系统版 14 和 15 均复核 15 个登录态读取接口、旧防火墙写入拒绝、Guardian 事件库与心跳检查点、终端断线重连。升级前后 Docker、Squid 和 Nginx 主进程不变。

- Linux x64 `0.3.0-dev.stateless16`，SHA-256 `bf559786c5dbd0b3b6899cc5615db32c69267cbfa683b0793e52e0276d0c2f38`。Ubuntu 通过 `--docker-draft-live` 隔离执行器测试，覆盖草稿发布、过期成员、移走源文件时保持运行并拒绝读定义、停止、删除和覆盖、恢复源文件后停止、状态变更时拒绝旧评审、明确删除。系统版旧草稿预览与部署 POST 路由返回 404 或 405。16 版 HTTP 旧评审实际被拒绝，但已有容器使回执误报部分执行。
- Linux x64 `0.3.0-dev.stateless17`，SHA-256 `abcfdfce6b577d72e8b4fafd7bddfb5be8ac49115360191c93213a5f052dc46f`。系统版升级后运行 [登录态脚本](../../Tests/Deployment/linux_system_authenticated.py) 的 `--draft-live` 分支。随机项目复用本地镜像，仅运行 sleep，无宿主端口。预览、缺修订 428、发布、同键复用回执、旧评审失败并保留同一容器 ID、定义回读、确认删除和清理通过。操作日志和测试失败告警留在系统版。再次复核 15 个读取接口、退役路由与终端。Docker 清单恢复为 2 个容器、3 个镜像、4 个网络、0 个卷，升级未替换 Docker、Squid 或 Nginx 主进程。

- Linux x64 `0.3.0-dev.stateless18`，SHA-256 `5ec42111d4714f9fd0329502e15910dec899e2e9d9620f26dae79fc18bd290f2`。证书契约、Core 续期和 ACME 执行器一并更新。Windows 与 Ubuntu 的临时证书库均验证缺少私钥时手动与自动续期被拒绝，损坏材料和指纹不符不能取得续期权限。单独移除账户密钥时在接触 CA 前拒绝且不新建密钥。Ubuntu 通过[私有 Pebble](../../Tests/Server/RelaxKonOS.Server.Tests/run-acme-live.sh) 网络隔离测试，签发、中断回执、传输丢失、跨日键续期恢复及下次扫描持久化通过。脚本核对 7 次订单与 4 次最终签发请求。没有使用公网 CA。
- Android 本轮更新至 2,002 项单元测试全部通过，设备测试 Kotlin 编译通过。后续平板离线，Guardian、Docker 和 ServerCenter 的这些更改没有本轮真机界面结论。Docker 使用本地合成 HTTP 响应，未导出宿主清单。

- 18 版 Ubuntu 系统版升级后核验 15 个登录态接口、Guardian 心跳和终端重连，核对已下线的防火墙和 Docker 草稿旧入口。另用相同已安装的 Server 二进制，在独立网络、挂载和 PID 命名空间运行 [PAM 登录与 ACME 验收](../../Tests/Server/RelaxKonOS.Server.Tests/run-authenticated-acme-live.py)。以下次数以每个独立 Pebble 实例的日志计，原主机 Server、Nginx、Squid 的主进程号未变化。

| 参数 | 验收结果 | 订单 / 最终签发请求 |
| --- | --- | --- |
| `schedule`、`schedule-cancel`、`schedule-ownership` | 自然续期、取消退出和任务归属恢复均保留原扫描和操作回执 | 各 2 / 1 |
| `ari-fallback` | 18 版续期建议从 301 跳转到 404，回退后按计划续期，重启复用回执。229 版禁止跟随跳转，见下文 | 2 / 2 |
| `key-checkpoint` | 断连后收取原响应，原密钥和证书链匹配，错配密钥被拒绝 | 通过原操作标识复核 |
| `recovery-staged`、`recovery-apply` | 恢复前拒绝缺失、链接、变更或不可读的链和错误私钥，恢复后 TLS 握手指纹与已签发证书相符 | 各 3 / 2 |
| `revocation` | 确认吊销后恢复仅清理本地记录，结果未知时不重放。另一 SNI 和既有连接通过复核 | 3 / 3 |

### 19 版 Linux 系统凭据到期

Linux x64 `0.3.0-dev.stateless19`，SHA-256 `dd92e56acf962386fa145194030788bdf3507131fc93f34f050093a215756be6`。Core 启动入口、共享发布锁和系统服务安装器都发生变化，Ubuntu 系统版由 18 整包升级。代理到期服务以非 root 账户运行，启用独立网络命名空间，启动后复核未重启。登录态 15 个接口、已退役接口、Guardian 心跳和终端重连复验通过。Docker、Nginx 和 Squid 主进程未变。

- [独立工作进程](../../Tests/Server/RelaxKonOS.Server.Tests/run-proxy-expiry-live.sh) 在独立网络、挂载和 PID 命名空间内使用临时密钥环、空白代理目录和已安装的 19 版执行文件。没有启动测试 Core。真实 sing-box 1.14.4 只允许转发到回环测试源。到期前有流量，到期后旧连接关闭，旧授权重连被拒，另一有效授权重连成功。Unix 套接字另一端为测试 Helper，应用后返回未确认结果，进程通过原回执及配置摘要确认，应用次数为 1。另用 `--proxy-expiry-live-only /usr/bin/sing-box` 验证第二发布者无法同时进入，杀死持锁进程后可恢复原事务。未替换主机已有的 sing-box 或启动其系统服务。
- 现有 `relaxkonos-sing-box.service` 已停用且没有在运行，受管配置目录缺失。保留与清空两种请求分别单独运行卸载脚本中的 `check_removal`，均以 66 拒绝。服务中心探针返回已注册，原服务进程号未变。未移除残留单元，未在 19 版上继续实际卸载。Windows 的相同阻断仅通过预览回归。

### 20 版授权状态恢复

Linux x64 `0.3.0-dev.stateless20`，SHA-256 `410dcc01deed57a62e76c669f48eedd3786fd83b22597727dbfeb1f991bfa389`。因 Core 和独立执行器共用发布存储、卸载引擎也有调整，由 19 整包升级。重复核验登录态接口、终端、Guardian、服务连续性及两种卸载预检。系统到期服务保持运行，复核时重启次数为 0。

[Windows 临时库](../../Tests/ProxyServer/Program.cs) 已实测撤销订阅后同时重放旧状态和旧索引被拒，授权记录丢失也拒绝。Ubuntu 使用 20 版正式工作进程、独立挂载的授权目录与状态目录、测试 Helper 和真实回环 sing-box。首次测试读取与提交时序有竞态，随后改为取发布锁再检查结果。旧状态和旧索引不能替代当前授权，恢复暂存文件要求与已提交记录完全匹配。到期拒绝、另一有效凭据重新连接和回执核对均通过。此结论以授权目录和密钥环独立保留为前提，不覆盖整机快照一起回退。

[Ubuntu 停服验收](../../Tests/Deployment/linux_system_expiry_continuity.sh) 单独停止 Server 后，Guardian 在约 41 秒内恢复了健康的 Server。Guardian、到期服务、Helper、Docker、Squid 和 Nginx 的进程号均未改变。本轮未重启操作系统。

### 21 版 Windows 系统服务

Windows x64 `0.3.0-dev.stateless21`，SHA-256 `954d054f0c6b91e60f8f4c0abd95e6f666e0513fb86f6709ebb5330aba5afcab`。此次修改涉及安装、服务启动、Helper 与受保护目录，使用完整候选包在干净的 Windows 11 Home 虚拟机执行 [Windows 系统版验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)。单独停止 Server，自动恢复后 Guardian、独立到期服务与 Helper 保持原进程。临时禁用的 sing-box 服务注册在停服前阻断保留与清空两种卸载。移除测试注册后完成保留重装与清空重装，最终检查服务、进程、程序与数据均无残留。

[专用管道检查](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsExpiryPipeChecks.cs) 使用 `--proxy-expiry-pipe` 枚举全部操作并通过随机命名管道验证拒绝读取主机时间。重复密钥、重复 SID、普通用户 SID 与个人版配置均被拒。

### 22 版独立到期检查与重装

- Windows x64 `0.3.0-dev.stateless22`，SHA-256 `0f4d79c5acf165e58b7a1fa5c65767304e3c7f327da81c7f8799fea1fa8d6380`。在同一干净虚拟机再次完成三轮系统安装和移除。工作进程的专用审计密钥从本次安装的审计密钥按独立用途派生。保留重装稳定、清空重装更新，且与 Core 审计密钥不同。服务、进程、程序、数据和测试目录最终无残留。
- 复测时将 [Windows 验收项目](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsExpiryFixture.cs) 按 win-x64 自包含发布，将输出目录内容压缩为脚本同目录的 `stateless-win-fixture.zip`，把 SHA-256 作为 `-ExpiryFixtureSha256` 传给系统版验收脚本。临时 LocalService 使用已有密钥环，在隔离目录生成一条合成过期授权后退出。停服后只放入受保护的业务记录与授权记录。已安装的独立服务自行解密并重建缺失索引，专用审计库出现同一操作及关联 ID 的开始、成功记录。此时 Server 仍然停止。未安装 sing-box，不覆盖运行时发布和断流。
- Linux x64 `0.3.0-dev.stateless22`，SHA-256 `e1f93c083f8563c0073940bfc6e725e12657729ec269067b9b476062f8dd48a5`。因 Core 与系统工作进程共用发布锁和状态检查，从 20 整包升级。Docker、Nginx、Squid 主进程未变。工作进程为非 root，单独网络命名空间，复核时无重启。登录态 15 个接口、终端重连、两种卸载预检均通过。无 Core 的隔离执行器再次通过旧状态回放拒绝、暂存恢复、到期断流、保留授权重连和原回执确认，实际应用一次。
- 空目录回归曾发现停用模块检查会创建锁文件。修正后，`--proxy-subscription-boundary-only` 验证空状态无写入、仅剩授权头仍阻断、缺失或损坏的事务保守处理。代理安全、驻留、配置、观察、卸载与完整服务端模块测试均通过。

### 23 版 Tailscale 原生状态读取

Linux x64 `0.3.0-dev.stateless23`，SHA-256 `3e2e5e2267f559cf93536e1ad1023ce0bbc310c7aae57a6d3f359fb95c3ab57e`。生产路由和读取代理注册在 Core，本次从 22 整包升级。Docker、Squid、Nginx 的主进程不变，到期服务健康。[登录态验收](../../Tests/Deployment/linux_system_authenticated.py) 在 Ubuntu 进程内核对服务状态、本机标识和两个对端标识与 `tailscale status --json` 完全一致，未导出身份明细。匿名请求 401，带查询参数请求 400，成功响应禁止缓存且不再含旧顶层字段。其余 14 个接口、退役路由和终端重连通过。

Windows 主机另运行 [--tailscale-node-pipe](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsTailscalePipeAcceptance.cs)，用隔离的 Helper 子进程、随机命名管道和本机真实服务连续两次观察，结果均为 Running / Connected，服务实例一致。未更改现有个人版 Server、专属 Helper 或 Tailscale 登录状态。

桌面 0.1.1 通过 302 项行为、传输与布局检查，另测 SDK 撤权、访问隔离和切换主机。Android 本地契约测试已区分空列表、对端来源失败、重复标识和受限身份泄露，未在平板验证新接口。生产未签发评审引用。控制与登录写入仍使用原流程，独立管理路径和恢复证据、受审写入及断连恢复未验。

### 24 版 Windows 选择性清理与失败重试

Windows x64 `0.3.0-dev.stateless24`，SHA-256 `4db54aacb0f0451822bcfc7f9fae9713fd08b08238bd6269925f727c01b12eac`。本次变更涉及卸载器、版本定位和预览，在干净的 Windows 11 Home 虚拟机对完整包运行 [WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，参数为 `-Mode windowsSystem -ConfirmMachineChanges -ExerciseCleanupRetry` 和解压后的 `-Bundle` 路径。

- 分别只放入入站记录、暂存文件或授权头，清空请求每次均在停服前被拒。禁用的 sing-box 注册仍阻断两种卸载。停止 Server 后自动恢复，独立到期服务、Helper 和 Guardian 进程号保持不变。
- 保留重装后，在空目录创建合成 Mihomo 记录。未选择该组件时，清空在停服前被拒。显式选择后，真实维护进程报告 `deployment.component_ownership_missing`。Server 和 Guardian 已停止，Helper 和到期服务仍运行。安装记录、原数据和失败回执仍在，未发布外部成功回执。
- 移除合成记录，按原安装标识重试，清空完成。外部成功回执仅含 Mihomo。随后再次全新安装并卸载，复核程序、服务、数据、测试回执与暂存目录已清理。没有安装或删除实际的 Mihomo 运行时。Windows 个人版尚未执行这一组清理测试。
- Linux 另用 [retained_component_checks.py](../../Tests/Deployment/retained_component_checks.py) 在 Ubuntu 的 bubblewrap 命名空间内执行当前卸载脚本。5 项通过，覆盖保留并读取原身份、单独清空、组件顺序、失败重试和停服前阻断。该项使用合成安装记录、模拟 systemd 和模拟组件维护进程，未操作宿主安装。Windows 本机和 SSH 预览检查、Linux 预览 13 项及服务端清理回执检查也通过。

### 25 版部署目录恢复与容器误删防护

Linux x64 `0.3.0-dev.stateless25`，SHA-256 `4e6920e2e7c243da78c14da09d2c0447015a4c6ef78f39108f109852e63d80ad`。改动涉及共享协议、Core 内的部署执行、模块注册和 HTTP 端点，不能只替换解包模块。Ubuntu 系统版从 23 升级到 25，Docker、Squid 和 Nginx 主进程未变。到期执行器运行且重启计数为零。

- 已安装的系统服务经[登录态脚本](../../Tests/Deployment/linux_system_authenticated.py)验证。匿名导出及恢复均为 401。真实 PAM 登录后，缺少确认返回 400，未配置独立密钥时两条路由均返回 409 和 `backup-recovery.key_unavailable`。未在宿主配置长期恢复密钥。15 个读取端点、已退役路由、Guardian 检查点与终端重连通过。UFW 仍停用，SMB 仍不可用。
- 在同一 Ubuntu 主机运行[部署实机检查](../../Tests/Server/RelaxKonOS.Server.Tests/DeploymentRuntimeLiveChecks.cs)。以 `--deployment-runtime-live` 和本地 `busybox:1.37` 的完整镜像 ID 为参数，随测试程序集提供 `Modules/ApplicationDeployments`。使用 Docker 29.8.2、随机回环端口、测试认证与两个临时 HTTP 宿主。复用本地镜像，未拉取。首个宿主部署两次，导出加密描述符后关停。新宿主使用空目录和新平台用户 ID，重新绑定同一个宿主和主体。缺确认、缺密钥、错误主体和篡改均未创建记录。正确恢复保留原容器完整 ID 及两份修订，操作历史为空。同键重放成功，新键重复恢复拒绝。
- 复制标签的第二容器和同名替换分别触发资源冲突与归属拒绝，原负载仍响应。恢复原绑定后按首个修订回滚，复用原端口通过健康检查。显式删除成功，原容器消失后不能靠旧描述符重建。测试结束后原有容器 ID 集合和宿主服务主进程未变。独立测试宿主的临时数据保护密钥随目录清理。共享卷在预检后新增引用的拒绝仅通过模拟引擎验证。
- 本地 `--catalog-update-only`、`--deployment-definition-only`、`--deployment-progress-only`、`--observations-only`、ServerModules 全套和选择性卸载参数 5 项通过。未验证带密钥或卷、站点、目录模板及 Compose 部署的跨安装接回，未验证桌面或手机的部署描述符文件操作。

### 26 版 Mihomo 订阅重新绑定

Linux x64 `0.3.0-dev.stateless26`，SHA-256 `a25b33c1778bf878dd9d50a21e53357bd3cd4132934cb0aa65594a41a77f16d1`。订阅仓库在 Core 中，改动还包括共享协议和 Proxy 模块注册，因此使用整包升级。Ubuntu 生产安装的匿名请求为 401，PAM 控制者未配置独立恢复密钥时，导出和恢复均为 409，问题码为 `proxy.subscription_recovery_unavailable`。重复验证了 25 版的部署权限、15 个读取接口、终端重连和独立到期服务，原 Docker、Squid、Nginx 主进程不变。

Windows 和 Ubuntu 分别运行 [--subscription-recovery-only](../../Tests/Server/RelaxKonOS.Server.Tests/SubscriptionRecoveryChecks.cs)。使用测试认证、两个 HTTP 宿主、空白 SQLite 库和独立数据保护目录。真实模块请求租约下验证 401、403、缺密钥、跨主体、密文损坏、跨站点、缺确认、重名事务回滚和重新绑定。解密检查确认未保存原路径和令牌。新订阅使用新身份，不激活、不制造抓取时间，原活动配置未变，磁盘和审计文件未检出测试令牌。另通过本机存储迁移及订阅边界 44 项。没有访问外部订阅站点、启动 Mihomo 或修改系统代理。持续定时刷新和原生端文件操作待验。

### 27 版 Linux 系统版离线续期

Linux x64 `0.3.0-dev.stateless27`，SHA-256 `9e97d79e2343c347eb2f0ac28a3df40880a8d59e34e83ac8e6162d8d7197ca4a`。涉及程序入口、模块状态、安装脚本与 systemd 单元，使用整包从 26 升级。主机没有托管证书，未向公共 CA 请求签发。

- 在 Ubuntu 运行[停服检查](../../Tests/Deployment/linux_system_expiry_continuity.sh)，参数为版本号、`--confirm-core-stop --check-renewal`。定时器已启用并关联正确的服务。通过 systemd 主动触发，Core 运行时记录 `certificate.renewal_owner_busy`，停止后再次触发记录 `certificate.renewal_not_due`。Guardian 在 43 秒后自动恢复 Core，Proxy 到期执行器、Guardian、Helper、Docker、Nginx 和 Squid 进程未变。恢复后登录、15 个读取端点、部署与订阅密钥拒绝、终端重连均通过。未等待整个 15 分钟定时周期。
- 同一 Ubuntu 在独立网络、挂载和 PID 命名空间运行 [ACME 验收](../../Tests/Server/RelaxKonOS.Server.Tests/run-acme-live.sh) 的 `offline-renewal` 分支，分别用测试程序集和已安装的 27 版 Server。私有 Pebble 及临时 Nginx 处理真实 HTTP-01。PAM 登录初次签发后，Core 持锁、模块关闭均未开新扫描。停止 Core 后单次执行器完成续期，重复触发未再次下单。重启登录查到成功回执和新叶证书指纹。每轮共两张订单、两次完成签发，包含首次签发。
- Ubuntu 隔离卸载 6 项通过，合成正在执行中的续期阻止卸载。实机仅调用只读预检，既有失效 sing-box 注册仍阻断保留和清空。服务中心本机检查通过，Linux Secret Service 往返未在 Windows 执行。待验证 Windows、独立安装的证书模块、停服时操作中断、跨安装密钥恢复及整机重启。

### 28 版 PostgreSQL 计划备份与独立恢复

Linux x64 `0.3.0-dev.stateless28`，SHA-256 `11071a2fc58f160cec0ca5f5e3f2b2d80e7100e06bd7a3d44648c5b675b894ec`。变更覆盖 Core 操作队列、SQLite、Helper 只读投影及系统单元，整包升级。27 版在升级前于 2026-12-24 18:40:30 UTC 实际触发续期计时器并返回持锁退出。

- Ubuntu 26.04 系统版安装后通过登录与读取、权限拒绝、终端重连。运行 [停服检查](../../Tests/Deployment/linux_system_expiry_continuity.sh) 的 `--check-backup` 分支，两个计时服务在 Core 在线时均让出执行权，停服后均无到期任务。46 秒自动恢复，独立到期进程、Guardian、Helper、Docker、Nginx、Squid 的 PID 和重启数不变。18:46:41 UTC 备份计时器自然触发并正常退出。宿主无托管 PostgreSQL 实例。
- 同一主机用 Ubuntu 云镜像密钥环验签最小系统根镜像，断网测试使用私有 PID、挂载及 cgroup 命名空间，未发布端口或挂载宿主目录。容器内以系统软件源安装 PostgreSQL 18.7。第一次初始化停在 Started，因缺少读取其他用户进程可执行文件的能力，未确认成功。停库后从本次容器快照重开断网容器，授予容器内 SYS_PTRACE，核对原进程路径后经原操作恢复完成。原生调度检查 8 项通过。
- [离线备份脚本](../../Tests/PostgreSql/native-offline-backup-smoke.py) 使用 28 版发布的 Server 与常驻 Helper、非特权账号、真实 Unix 套接字。停止 Core 后新授权，执行一次完成停机、物理备份、校验及原实例恢复，重复执行不再改变修订。另起独立目录和套接字的无 TCP 实例，恢复表值 28 及 SELECT 授权。源库改为 99 且撤权后仍保持原修改。重启 Core 核对 SQLite 恰有一条 Completed，操作号和 64 位摘要与 Helper 完全一致。两轮离线和一次在线共 3 份通过恢复验证的自动副本，最后撤销授权、核对无挂起事务，销毁本次容器、快照和下载。未做跨机恢复或整机断电。
- [调度回归](../../Tests/Server/RelaxKonOS.Server.Tests/PostgreSqlBackupAutomationChecks.cs) 25 项通过，覆盖先占位后中断、入队编号、重启重查、手动副本拒绝、失败不重投和策略向前推进后的核对。资源观察与模块完整回归通过。

### 29 版 Linux 系统版持续授权保护

Linux x64 `0.3.0-dev.stateless29`，SHA-256 `cc9e23137e30e6d18a8e531cbf217a7180331c58e355fa55275da102754f6e20`。卸载引擎随发行包更新，从 28 整包升级，Docker、Squid、Nginx 主进程不变。Ubuntu 的 8 项隔离卸载、14 项 Linux 卸载证据和桌面服务中心检查通过。激活的 PostgreSQL 备份策略、未完成的原生事务及运行中的定时服务会阻止移除。主机复核无离线任务阻塞，仍有未核实的失效 sing-box 注册，保留、清空预检均返回 66，未停服。未在该注册存在时强制卸载。后续 80 版已核实该失效单元来源并移出注册目录，见下文。

### 30 版 Tailscale 评审入口

Linux x64 `0.3.0-dev.stateless30`，SHA-256 `106fc0365009223f52700ec4890f2c274c971f2e043703891acc5644b22d3b01`。本次修改 Core 路由、控制台命令和共享协议，因此在 Ubuntu 26.04 系统版执行整体升级。29 到 30 的安装身份未变，Docker、Squid 和 Nginx 主进程保持，独立到期执行器运行正常。SSH 非交互式输入启动恢复控制台返回 77。

使用 [Linux 系统版认证检查](../../Tests/Deployment/linux_system_authenticated.py) 登录实际 Core。状态和控制拒绝匿名访问与查询参数，成功响应带 no-store。已授权状态观察与 CLI 的本机、连接状态和两个对端一致。缺少独立控制台时控制观察不给出身份引用、修订、平台或偏好，五个动作全部返回 `recovery_unverified`。控制和登录两条路径的旧预览、裸确认和旧关账体均为 400，带错误修订的预览为 409。另复核 15 个读接口。SMB 与防火墙仍报告不可用。

本轮通过协调器、真实回环 HTTP、模块集成、桌面 123 项行为与布局、桌面权限与恢复专项以及 Android 2,002 项单元测试和设备测试源码编译。正向分派使用受控替身。没有在已登录的宿主执行断开、退出、重新登录或修改网络偏好。物理控制台见证、真实浏览器挑战、Windows 新版安装和 Android 设备操作仍待验收。

### 31 版 Tailscale 模块和 Helper

Linux x64 `0.3.0-dev.stateless31`，SHA-256 `46b88420fb9625e1c1f890cae8cfacb03fc7947571eeeaa1f249ba11a3fad46f`。共享 IPC、Helper 回执及模块接口同时变更，需成套部署。Ubuntu 系统版 30 升级到 31，身份连续，Docker、Nginx 和 Squid 的主进程未变。已移除未评审执行、直接关账和旧两开关配置。Helper 按原意图核对退出登录回执和人工关账，重开后拒绝把同一证据用于断开连接。

第一次升级后真实状态正常，控制读取返回 `control_unavailable`。安装二进制与发行包一致，原生偏好命令正常，Helper 读取旧记录失败。核实第 30 版 Helper 哈希后，使用其只读回执入口核对七项原意图全部完成，且原控制观察可用、没有未决操作。在 `native.lock` 排他锁内复核文件集合与哈希，将这七对原始文件移入同目录下权限 0700 的 `completed-before-stateless31`，逐项回读验证。登录记录及原生配置未动。此为该测试机的人工归档，不包含旧格式解析或自动迁移。不能据此将其他主机的未知操作当成已完成。

再次运行安装服务认证检查，十五项读取与第 30 版旧请求拒绝检查通过。控制明确返回 `recovery_unverified`，仍有两个真实对端。离线回归包含 77 项原生修订与 Helper 回执、42 项恢复关账、59 项登录协调、38 项 HTTP 和 42 项生产模块边界检查。模块更新、卸载后重载与回滚可重新读取原回执。Android 使用本机回环 HTTP 和合成授权头验证写请求，平板未连接。未在真实组网中执行变更。

## 应用与证据边界

下表的 LinuxUser HTTP 结果均来自 [真实登录与 API 验收](../../Tests/Deployment/linux_user_authenticated.py)。覆盖 30 个官方入口，未列出的安装模式没有该应用的本轮实机结论。

| 类别 | 入口 | 本轮证据与待验行为 |
| --- | --- | --- |
| A | ImageViewer | Windows 桌面实测 SVG 解码、流关闭后绘制、非法输入拒绝、切换 Server 与晚到响应隔离。65 版 LinuxUser 清空重装后 Windows 新进程按原路径读到新尺寸 |
| A | Notepad | LinuxUser 文本原字节版本、保留换行、拒绝旧版本 409。09 新身份重开原文件，已安装桌面包重开冲突文件并再次保存通过。65 版跨重装读取外部新文本通过 |
| A | CodeEditor | LinuxUser 条件字节写入及旧版本 409。已安装桌面包重开、并发保存及另存为通过。65 版跨重装读取外部新文本通过 |
| A | Explorer | LinuxUser 列举和读取原始内容，家目录外拒绝 403。09 建目录、复制、改名、移动和删除保留原文件。65 版 Windows 原生窗口跨重装看到改名后的目录项 |
| A | SshFiles | Windows 桌面通过 SFTP 绑定、主机密钥、同端点新代次和覆盖保护测试。[真实 SFTP](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/SftpRuntimeChecks.cs) 使用 Ubuntu 固定主机指纹，拒绝错指纹与排他创建冲突。断开后清除会话密码及指纹，新会话读回原字节并删除，旧会话失效。未保存长期凭据 |
| A | TaskManager | LinuxUser 对独立 sleep 进程以错误启动时间拒绝终止，再以实测时间确认退出 |
| A | Terminal | 226 轮桌面验证重新登录后丢弃旧外观通知，HTTP 回归验证与 Registry 共享修订。Ubuntu 两种模式均通过 PTY 重连和关闭。Windows 本机 ConPTY 输入输出、调整尺寸、退出与启动失败清理通过 |
| A | PortForwarding | Windows 客户端通过真实 SSH 将本地回环转发至 Ubuntu 临时回环 HTTPS 服务，指纹核对后收到 204。结束本次 SSH 子进程后列表清空且端口可重新绑定。见 [转发检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/PortForwardRuntimeChecks.cs) 的 RK_FORWARD_TEST_DROP_CHILD=1 |
| B | Git | LinuxUser 未登记工作树子目录解析到真实根，引用回读修订一致。09 创建关联工作树，缺修订 428、旧修订 409、脏工作树拒绝移除、清洁工作树可移除，清空后重新发现原仓库 |
| B | Docker | [第 411 轮](#docker-network-inspect-411)停服期间发现内置网络详情超时，Core 接管后独立恢复。[第 408 轮](#worker-preview-408)复验独立监测服务停机与注册移除预览。[407 版 LinuxSystem](#docker-response-407)区分错误响应、成功正文卡住与真正恢复。[第 403 轮 LinuxSystem](#docker-watch-api-403)在停 Core 后检查引擎信息和四类资源列表，并在交接后中止未完成的清单。[第 402 轮](#docker-rollback-402)检查系统版回退清理和再升级。[401 版 LinuxSystem](#docker-standby-401)实测 Core 停服期间独立采样、恢复、去重和停用模块阻断。[387 版 LinuxSystem](#docker-probe-387)验证按需启用后台清单检查，网络和卷列表超时期间引擎信息仍可用。[378 版 LinuxSystem](#docker-probe-378)实测管理员开启后台检查后无登录会话也能完成引擎信息采样，停机时保留监听套接字未触发启动。[366 版 LinuxSystem](#docker-inventory-366)复核原生资源清单超时，区分 HTTP 状态和清单覆盖。[364 版 LinuxSystem](#docker-info-364)核对真实引擎信息读取超时、调用端断开和读取恢复，服务可用性独立。[361 版 LinuxSystem](#docker-suspension-361)复验暂停与单元冻结导致 API 超时、原进程恢复。[329 版 LinuxSystem](#terminal-alert-329)复验 Compose 部分失败与成功恢复告警。[315 版 LinuxSystem](#docker-heartbeat-315)实测平台停机期间的服务中断与恢复补报。系统版 HTTP 清单为完整，2 个容器、3 个镜像、4 个网络、0 个卷与 CLI 一致，隔离 Compose 渲染通过。LinuxUser 403。07 已通过受审发布及 Core 重启回执查询。17 通过草稿改版与旧路由退役。45 通过四种项目操作及容器原地重启后的失效检查。51 至 55 通过设备接管、独立容器七项操作、重名拒绝、派发中断和引擎确认恢复。56 通过网络完整 ID 核验和私有引擎资源归属检查。58–59 已验证网络删除和创建，64 验证独立卷创建与删除，65 验证镜像删除和中断后同标签替换。83 验证按标签和摘要拉取及中断回查。84 验证仓库缺少清单或镜像层时的拒绝与重新评审。95 验证独立容器创建，99–100 验证无标签镜像导入、导出与恢复，105 验证旧构建路由退役。118 在私有 systemd 验证引擎启停、重启和非专属套接字拒绝。桌面清单、弹窗、回查和取消通过。218 轮 SM-X510 已核对 Ubuntu 217 版真实清单、引擎评审和交接撤权。219 轮同一平板通过外部项目选源、文件变化拒绝与重新评审。220 轮已用固定样本实测平板上传、导入评审与撤权。221 版隔离环境实测容器台账异常同时阻止模块停用与清空。未验系统文件选择器与真实归档往返，未从平板发布外部项目 |
| B | Firewall | [第 392 轮 WindowsSystem](#windows-tablet-392)实测实体平板直连更新规则、桌面接回及清空后回执保留。[第 391 轮 LinuxSystem](#ufw-tablet-391)实测 SM-X510 接管单条规则及入站、出站默认策略。[390 版](#firewall-retention-390)实测两种 Linux 模式和 Windows 系统版保留规则归属证据。[第 389 轮 LinuxSystem](#ufw-handoff-389)验证桌面默认主动拒绝、Android 模拟器接回和桌面撤权。[388 版 LinuxSystem](#ufw-default-reject-388)核对 UFW 双向默认主动拒绝、规则遮蔽、重载和管理路径失联恢复。[第 381 轮 LinuxSystem](#ufw-reject-381)桌面 SDK 创建，Android 模拟器接管更新为主动拒绝并移除，原桌面撤权和实际 TCP 行为通过。[380 版 LinuxSystem](#ufw-reject-380)实测 UFW 单条 TCP 主动拒绝、规则命中计数、重启后移除与管理端口失联回滚。[377 版 WindowsSystem](#windows-guard-377)桌面 SDK 新增、Android 模拟器更新、桌面接管移除，核对实际 TCP、回执隔离、旧控制权撤销及超时后的原生事件复核。[第 376 轮 WindowsSystem](#windows-guard-376)实测 Core 退出、管理端口超时、原登录失效、独立恢复与重新登录查回执，验证删除账号后按原操作号核对已恢复的操作。[375 版](#windows-guard-375)在 WindowsSystem 实测受限 TCP 入站规则增改删、独立对端探测、控制台退出恢复及平台清空留存，在 LinuxSystem 回归 UFW。[第 374 轮 LinuxSystem](#ufw-handoff-374)桌面 SDK 与 Android 模拟器完成入站和出站默认策略交接，核对原生规则、控制权和回执隔离。[373 版 LinuxSystem](#ufw-defaults-373)复验默认策略两个方向、管理路径失联与分步恢复。[372b 版 LinuxSystem](#ufw-supervisor-372)实测控制台被杀和三个进程同时退出后的规则恢复与复查。[371 版 WindowsSystem](#firewall-identity-371)复验 491 条规则的程序和服务约束、未知否定状态与双向控制权交接。[366 版 LinuxSystem](#ufw-control-366)复验单条 UFW 规则、Core 真实监听断连、双进程退出及独立恢复。[第 365 轮 WindowsSystem](#firewall-receipt-365)验证部署器的共享、释放和中断保护。[第 359 轮 WindowsSystem](#firewall-handoff-359)验证桌面与 Android 模拟器直连同一系统服务，双向交接和旧连接拒绝通过。[358 版 WindowsSystem](#firewall-ranges-358)完整比对规则和五类范围，否定标志未知时保持只读。[357 版 WindowsSystem](#firewall-profiles-357)核对 491 条规则、三个网络配置文件及交接后旧会话撤权，端口与地址证据不完整。LinuxUser 403。系统版 08 原生读取和旧直写路由退役通过。42 版私有 UFW 已验外部重排失效、同条件异动作拒绝、合成管理连接断开及外部恢复。79 版已退役独立状态读取。80 版已拒绝 12 个旧 Helper 指令，97–98 验证回执查询和无执行器时的拒绝。221 版隔离环境实测规则台账异常阻止模块停用与清空。UFW 启停、Windows 物理断网及全局策略待验 |
| B | Tailscale | [第 406 轮](#tailscale-routes-406)复验三种模式的路由注册、LinuxSystem 旧请求拒绝与接管。[第 386 轮 WindowsSystem](#tailscale-disable-386)复核未决拒绝和禁用后的状态路由。[385 版](#tailscale-disable-385)未结案时拒绝禁用启动。[384 版](#tailscale-purge-384)复验控制和登录台账阻止清空。23 版 LinuxSystem 已切换原生状态契约，本机和 2 个对端与 CLI 一致。Windows 独立进程的真实管道读取通过。30 版已切换生产评审，31 版移除旧模块方法并修复回执重开，在 Ubuntu 验证缺独立控制台拒绝与旧请求退役。真实写入和挑战待验 |
| B | FileServices | [395 版](#smb-ownership-395)验证 Windows 系统版显式清理空归属、非空拒绝、真实共享跨清空保留和 Ubuntu 系统版回归。[369b 版 LinuxSystem](#samba-ledger-369)显式选择 SMB，核对空归属、保留重装、清空及外部 SMB3 读写。[368 版 LinuxSystem](#samba-process-368)复验同机第二个 smbd 指向平台数据时阻止清空。[367 版 LinuxSystem](#samba-namespace-367)验收服务私有挂载、配置重定向拒绝及平台清空后 SMB3 读写。[356 版 WindowsSystem](#smb-generation-356)核对同名共享重建、旧评审作废和重装后的外部共享。[第 355 轮](#smb-preview-355)覆盖 Windows 系统版共享逻辑路径预览。[354 版 WindowsSystem](#smb-identity-354)验证物理目录替换、权限交接和清空后重新发现。[353 版 WindowsSystem](#smb-scope-353)验证临时和持久隐藏共享阻止卸载，根外独立共享在平台清空后保持可读。系统版 SMB 服务未运行、445 未监听，共享观察为 unavailable，不能判为零共享。39–40 版另在私有 systemd 下通过外部共享备注发布、回执恢复、重载失败补偿和 SMB3 实际读写核对。185 版在相同隔离方式下通过授权读写切换、实际 SMB3 传输及失败补偿。91 版拒绝显式移除 SMB。Windows 11 另通过一次性 Helper 外部备注、共享创建和 ACL 切换实测，194 轮增加了真实 SQLite 台账与托管备注恢复。Windows 系统版另验证了删除范围重叠拒绝与无关共享保留。Linux 系统版 193 已核对静态共享重叠、配置替换拒绝及独立共享清空后读写。227 版验证 Windows 系统服务创建与修改、实际读写、两次登录交接与清空重装后独立共享的重新发现。[317 版](#samba-remove-317)已验 Linux 系统版单共享定义授权移除。[第 318 轮](#samba-remove-318)验证跨端移除与控制权交接。[319 版](#samba-remove-319)核对同文件多共享移除、失败补偿和保留项访问。[第 320 轮](#samba-remove-320)验证双端交接和保留项回读。[321 版](#samba-remove-321)验证多个独立文件中的单项移除，[第 322 轮](#samba-remove-322)复核双端交接。Windows 删除定义与非空清理仍只验拒绝 |
| B | WebServers | [352 版 WindowsSystem](#nginx-pid-352)已验无关进程复用原主进程 PID 时的恢复。[351 版 WindowsSystem](#nginx-workers-351)验证三进程 HTTPS 切换、子进程补位、回滚、重启核查及未决时清空重装。[350 版 WindowsSystem](#nginx-windows-350)实测独立 Nginx 在线主备证书切换、错误响应回滚及更换主进程后核查。[348 版 LinuxSystem](#deployment-tls-348)实测两个 HTTPS 站点共用 443 端口，切换和补偿后逐域名核对证书与响应。[346 版 LinuxSystem](#deployment-switch-346)实测同实例两站点共用一次重载，明确失败后补偿。[345 版 LinuxSystem](#website-draft-345)实测站点登记版本漂移时拒绝发布。[344 版 LinuxSystem](#deployment-site-removal-344)实测应用删除时保留相邻路由，撤下唯一根路由后原站点返回 404。35 版 LinuxSystem 已通过 PAM 与 Helper 原生配置读取。私有 systemd 验证未登记站点、越界链接拒绝、外部编辑与重载前后实际流量。37 版通过限定域名发布、重复提交与中断回查。38 版验证旧站点路由退役、受管发布与漂移保护。184 版已测回环端口在线切换与失败恢复。213 版 LinuxSystem 静态 HTTPS 域名和端口变更、SNI 指纹、错误响应回滚通过。215 版 LinuxSystem 完成在线候选、回滚与停服候选的中断核对、同内容文件替换拒绝和独立冲突回执复验。216 版 LinuxSystem 完成桌面与 Android 模拟器双向端口变更、回执读取和旧控制端撤权复验。217 版在上述跨端复验之外通过 LinuxSystem 受管实例八项操作和受管发布的交接撤权检查。安装后刷新旧令牌和注销复验通过。231 版 LinuxSystem 验证原生站点主备证书切换、交接撤权、在线及停服中断核对。LinuxUser 按宿主模式禁用该组接口。232 版 WindowsSystem 验证两个未登记站点、外部改名与重载、停服 SCM 读取及清空后独立 Nginx 保留。[311 版 WindowsSystem](#nginx-live-311)已验停服及在线域名和端口写入、回执中断与清空重装。[第 313 轮](#nginx-live-purge-313)已验在线变更未决时清空平台、重装隔离和接回。[第 316 轮](#nginx-master-316)已验主进程更换后的原配置与候选核查。LinuxSystem 233 版已验受管发布持久回执。[326 版](#nginx-tls-326)实测 WindowsSystem 在线 HTTPS 域名、端口、回滚与中断核查，[第 327 轮](#nginx-tls-purge-327)实测平台清空与重装。[328 版](#nginx-tls-linux-328)复验 LinuxSystem 共用证书校验后的主备切换和中断恢复。外部监听、策略外证书部署和 Windows 新主进程本身复用旧 PID 的实机核查未验 |
| B | Databases | [第 400 轮 LinuxSystem](#mysql-initialize-400)验证受限初始化的原操作恢复、初始化派发后进程丢失禁止重放和已确认目标的启动续跑。宿主 AppArmor 限制仍在。[第 399 轮 LinuxSystem](#mysql-maintenance-399)通过 MySQL 8.4.13 从安装到维护交接、冷备恢复、保留重装及指定实例清空，拒绝错误实例与过期修订。[第 398 轮 LinuxSystem](#postgresql-maintenance-398)实测两个受管集群与外部集群共存，控制端更换后定向停启，离线自动备份及仅恢复目标集群。[第 397 轮 WindowsSystem](#installation-control-397)交接后原会话不能暂存 PostgreSQL 或 MySQL 凭据。[第 396 轮](#postgresql-snapshot-396)本地验证附加查询失败与实例清单不一致时撤回本轮维护资格和计划。[第 393 轮 LinuxSystem](#database-tablet-393)桌面与实体平板读取 PostgreSQL 和 MySQL 目录，保留与清空重装后分别核对授权。228 版隔离 LinuxSystem 通过实际 Core 与停服执行器切换、强停后按原操作核对和防重放。223 版隔离 LinuxSystem 验证 PostgreSQL 18.7 跨时段和替换策略拒绝、停服备份、恢复及在线接回。宿主系统版 PostgreSQL 未发现实例，MySQL 发现一个运行中的原生实例，缺凭据未测连接。结果与 systemd 一致。28 版已在隔离的 PostgreSQL 18.7 实例验证停服自动备份、独立恢复、行和权限对照。112 版在同宿主第二个干净容器恢复数据和授权。199 轮已实测跨机离线恢复 PostgreSQL 普通表，未转移账号和授权。完整实例异机恢复待验 |
| B | Squid | Ubuntu [隔离解析与真实流量](../../Tests/Server/run-squid-isolated-linux.sh) 200、403、407。LinuxUser 未登录 401，登录后 403。隔离进程重载、补偿和两处中断已验。34 版真实 PAM、Helper、systemd 重载、密钥缺失与三种回执重开通过。239 至 240 版已验主配置替换后强停 Helper、两种管理员结案和[桌面与 Android 交接](#240-版-squid-跨端控制权交接)。断电恢复待验 |
| B | Tunnels | [第 418 轮](#tunnel-token-418)验证 LinuxSystem 与 WindowsSystem 凭据写入须携带当前修订，轮换后拒绝旧修订。[第 417 轮](#tunnel-ui-417)复核桌面交接后的界面删除、取消、恢复与旧控制端拒绝。[第 414 轮](#tunnel-removal-414)已验单条定义删除、跨控制会话刷新与独立收据。[第 415 轮](#tunnel-profile-415)已验两种系统版的显式档案与所存凭据移除、清空预检及 Linux 个人版拒绝。Ubuntu systemd 临时实例的真实 Helper IPC、服务换代与 A/B 流量切换通过。44 版已验真实 FRP 独立流量、显式卸载、保留配置和中断重试。46 版已验按实例授权、绑定和撤销。48 版验回环端口受审切换、补偿及 Core 强停回查。Windows SCM、外部后端与 Helper 掉电恢复待验 |
| C | ProxyManager | [第 394 轮](#subscription-tablet-394)Windows 系统版导出，经 Ubuntu 系统版接收，实体平板使用 PAM 恢复和再导出。[306 版](#proxy-profiles-306)两种系统版已验停用档案移除与持久回执，Linux 系统版另验桌面和 Android 模拟器交接，Linux 个人版验证模式拒绝。243 版[订阅与档案引用保护](#243-版订阅与档案引用保护)通过。Ubuntu 系统版重启前后拒绝删除关联档案，个人版拒绝代理请求并保留已有两类数据。226 版 Linux 两模式和 Windows 系统版均验证无待处理草稿时仍保留订阅行。222 版 LinuxSystem 与 WindowsSystem 均通过两份停用草稿跨时段双向交接。26 版系统服务已验缺密钥拒绝，双宿主已验加密订阅定义恢复与同源凭据重绑。195 版两组独立身份及密钥通过离线转交和回环 HTTP 导入。196 轮 Windows 到 Ubuntu 系统版跨机实测通过，重启后重新登录并导出相同定义。桌面和 Android 已接入加密文件备份和恢复，43 版已验 Linux 系统版停服定时任务、在线接回及去重。早期平板系统选择器和直连恢复使用合成登录，桌面原生选择器待验 |
| C | ProxyServer | 19 版 LinuxSystem 独立执行器和回环流量通过，20 版旧业务状态回放被拒。21、22 版 WindowsSystem 独立执行器持续运行、解密重建索引、Helper 读取与卸载保护通过。65、237 版 LinuxSystem 已通过真实 Helper、受管到期发布及 Core 接回。237 版另验双调度停机跨过期限、索引丢失后独立补执行。237 版 WindowsSystem 通过受管到期发布、三次回环 TLS 握手及 Core 接回。238 版 LinuxSystem 通过两次登录及桌面 SDK 与 Android 模拟器的控制权交接、回执互查、导出和手动重启后授权转发。[第 307 轮](#windows-expiry-307)Windows 系统版通过三次到期及接回后的逐凭据转发验证。[第 308 轮](#windows-expiry-stream-308)两次到期时原连接两端均断开。跨机恢复待验 |
| C | Certificates | [350 版 WindowsSystem](#nginx-windows-350)验证更改证书位置后原目录阻止清空，保留重装后继续生效。[349 版 LinuxSystem](#certificate-purge-349)实测证书表为空、停用模块并切换目录后，历史路径中的证书和私钥仍阻止平台清空。[348 版 LinuxSystem](#deployment-tls-348)实测签发两张受管自签证书，拒绝稳定路径下被替换的有效证书和私钥。229 版 Linux 系统版已验同一扫描双向交接、缺回执阻断与私有 CA 换发。Windows 系统版 229 已验空扫描双向交接。18 版材料校验和私有 CA 续期中断恢复通过。27 版 Linux 系统版内置模块已验停服独立续期和重复触发。130、136 版 Linux 系统版已验叶证书与 ACME 账户密钥恢复，Windows 系统版已验停服续期和 Kestrel、受管 Nginx 接回。210 版 LinuxSystem → WindowsSystem 自签证书加密转交和删除后重放保护通过。211 轮 WindowsSystem → LinuxSystem 私有 ACME 链转交、PAM 授权换证、重启握手通过。未转交账户，跨机撤销需人工复核 |
| C | ApplicationDeployments | [第 405 轮 LinuxSystem](#deployment-mobile-405)验证 Android 模拟器恢复两版定义、控制权转移、原容器和挂载连续性。[349 版 LinuxSystem](#certificate-purge-349)复验秘密目录清空保护、控制权交接与三版回滚。[348 版 LinuxSystem](#deployment-tls-348)验证 HTTPS 回滚、接回和证书替换拒绝。[347 版 LinuxSystem](#deployment-switch-347)实测回滚后接回当前站点、独立草稿和历史修订。[346 版 LinuxSystem](#deployment-switch-346)实测切换站点、回滚、撤下根路由和重载出错时恢复原容器。[345 版 LinuxSystem](#website-draft-345)实测修改草稿后阻止网站发布并保留原回执。[344 版 LinuxSystem](#deployment-site-removal-344)实测按发布记录解绑、失败保护与强停后继续清理。[343 版 LinuxSystem](#deployment-removal-343)实测普通应用删除前后强停、原键回查与原卷保留。[342 版 LinuxSystem](#deployment-publication-342)验证提交前撤销整批秘密、提交后恢复全部版本。[341 版 LinuxSystem](#deployment-atomic-341)创建、更新和备份恢复提交后强停，原键重放取回同一应用。[340 版 LinuxSystem](#deployment-disconnect-340)复验创建、更新提交后断连与重启回放。[339 版 LinuxSystem](#deployment-control-339)验证站点、卷和秘密组合接回、请求中途交接和同键异请求拒绝。[338 版 LinuxSystem](#deployment-site-338)实测已有 Nginx 站点和运行中容器接回，配置漂移或站点占用时拒绝。[同包复验命名卷、秘密和回滚](#deployment-mounts-338)。[336 版 LinuxSystem](#deployment-handoff-336)验证旧会话读不到秘密值，新控制端可回滚。[停用部署模块后](#deployment-purge-336)仍保护原秘密目录。[335 版 LinuxSystem](#deployment-secrets-335)验证保留秘密引用、接回和真实回滚。[334 版 LinuxSystem](#deployment-volumes-334)在空数据目录接回运行和停止的带卷应用及运行中无卷应用。[333 版 LinuxSystem](#deployment-create-333)实测创建返回前同名替换时原件和替换件均未启动。[332 版 LinuxSystem](#deployment-candidate-332)实测同名同标签替换时保留容器、拒绝写入，原名恢复后只清理原 ID。[331 版 LinuxSystem](#deployment-alert-331)核对部署回执、目录修订和实际容器，强停 Core 后仅补报事件。[329 版 LinuxSystem](#terminal-alert-329)补报持久操作的失败和恢复。230 版 Linux 两模式和 Windows 系统版已验已登记的自定义部署根在清空前受保护。226 版 Linux 两模式和 Windows 系统版验证默认部署目录单独阻止清空。Ubuntu 已验独立加密描述符、空目录重建、原端口回滚和误删保护。25 版安装服务已验授权与缺密钥拒绝。桌面和 Android 已接入文件恢复。205 轮平板直连 Ubuntu 已验同宿主密文恢复与容器接回。带卷、秘密引用和已有站点接回的图形端仍待验 |
| C | ProcessGuardian | [第 416 轮 LinuxSystem](#guardian-heartbeat-416)验证独立心跳监测与保留 Agent 卸载。[第 404 轮 LinuxSystem](#guardian-mobile-404)验证 Android 模拟器生产登录、清空重装后恢复和停止态交接。[第 370 轮](#guardian-user-370)在 Linux 个人版验证恢复缺少许可的待启动记录后不接管、不启动、拒绝卸载，离线移除测试记录后只启动一次。[第 363 轮](#guardian-live-363)Windows 系统版运行中的同一任务跨两次卸载重装，四个检查点的进程身份和新输出均已核对。[362 版](#guardian-journals-362)验证 Linux 两种模式与 Windows 系统版在清单缺项时阻止移除和保留。Linux 个人版还验证清单外的脚本占用。[360 版](#guardian-pending-360)两种系统版拒绝误回退的待启动记录。LinuxUser 实测独立运行、清空重装后加密恢复并按需启动。LinuxUser 的 HTTP 提交与重复任务 ID、IPC 心跳、跨停服脚本完成、重启复用同一执行者通过。09 和 Windows 临时 Agent 还通过了断开后并发读取。WindowsSystem 已验证服务生命周期和 Server 自动重启。201 版 Ubuntu 个人版验证控制权交接后的管理拒绝和注销后日志协商拒绝。15 实测 LinuxUser 加密定义恢复，桌面权限撤回、取消、超限与回查通过。Android 通过本地 HTTP 契约、文件上限、切换登录和回执丢失保护测试。203 轮平板直连两套 Windows Agent 已验密文恢复和停用回读。桌面原生文件选择器和跨机身份待验 |
| C | ComponentCenter | Windows 目录重建、签名部署恢复、来源停用和 3 语言 × 2 主题通过。76 版 Ubuntu 已验 sing-box 七步变更、传输取消、Core 重启后新进程只读复核。Windows SCM 和其他运行时仍待验 |
| C | Browser | [第 370 轮](#guardian-user-370)在 Linux 个人版复验跨清空书签恢复和会话交接。[362 版](#guardian-journals-362)复验 Linux 个人版加密恢复及会话撤权。[360 版 LinuxUser](#guardian-pending-360)验证外置密钥恢复书签、拒绝旧会话及旧评审。241 版 Linux 两种模式和 WindowsSystem 通过[书签集合清空评审](#241-版浏览器书签清空评审)，个人版验证仅标题变化和错误确认被拒，系统版验证交接和并发提交。225 版 LinuxUser 验证从 Registry 写历史开关也需要当前控制权。224 版已在 Linux 两种模式实测观察端与控制端交接、登出撤权，LinuxUser 另验保留与加密恢复，WindowsSystem 以合成书签验证保留重装和清空拒绝。LinuxUser 05 经两次真实登录验证关闭历史后 409、缺失和错误密钥、元数据篡改、同网址冲突、清空重装后仅恢复书签。桌面 24 组布局及模拟文件选择、取消通过。195 版从 Windows 临时 HTTP 测试端向 Ubuntu 个人版转交 549 条书签通过。241 版[Ubuntu 个人版向 Windows 系统版转交书签](#241-版-ubuntu-个人版向-windows-系统版转交书签)通过。原生文件选择器与 Windows 个人版接收待验 |
| C | EventAlerts | [第 416 轮](#guardian-heartbeat-416)验证 LinuxSystem 在 Core 离线时独立确认 Guardian 停机并在其恢复时解除告警。[第 413 轮](#alert-sync-413)桌面与 Android 先后以 PAM 登录，读取同一告警的打开、确认与自动恢复。[第 412 轮](#alert-filters-412)修正查询枚举，Android 实际确认、旧状态拒绝与自动恢复。[第 411 轮](#docker-network-inspect-411)网络详情独立检查。[407 版 LinuxSystem](#docker-response-407)验证 Core 在线和停服时 Engine 拒绝读取均不能解除超时告警。[第 403 轮 LinuxSystem](#docker-watch-api-403)验证 Core 停服时 API 和清单告警分别产生、去重与恢复。[401 版 LinuxSystem](#docker-standby-401)在 Core 返回前已持久化 Docker 停机与恢复。清单和 Guardian 心跳的时钟回拨重试通过进程内回归。[387 版 LinuxSystem](#docker-probe-387)实测无人登录时清单超时、Core 重启去重及完整读取恢复。[第 379 轮 LinuxSystem](#docker-probe-379)探测期间暂停真实进程，服务告警触发并恢复，API 无重复告警。[378 版 LinuxSystem](#docker-probe-378)后台引擎信息检查跨重启恢复，HTTP 拒绝不解警。[366 版 LinuxSystem](#docker-inventory-366)验证清单告警跨重启及不同列表超时只计一次，完整读取才自动恢复。[364 版](#docker-info-364)复验 Linux 系统版 API 告警跨重启去重，桌面和 Android 分开显示两类故障。[362 版](#guardian-journals-362)复验两种 Linux 模式的 Guardian 事件归并。[361 版 LinuxSystem](#docker-suspension-361)确认进程暂停与单元冻结可重开并恢复同一告警。[360 版 LinuxUser](#guardian-pending-360)停服期间的故障和恢复在重连后归并为一条已解决告警，保留重装后仍可查。[331 版 LinuxSystem](#deployment-alert-331)实测真实部署失败与成功时的告警写入中断和恢复。[329 版 LinuxSystem](#terminal-alert-329)验证部署与 Compose 终态补报、写入中断和重启去重。[第 330 轮](#terminal-alert-330)验证停用模块及新事件库投影基线。LinuxUser 11 关闭 Core 后由 Guardian 记录故障和健康恢复。重启后确认序号 2，HTTP 时间线恰有两条，单一告警已恢复、计数 1。13 实测 Agent 自身失联、恢复与重装。受保护 Server 的重启拒绝及恢复通过隔离检查。WindowsSystem 14 已验受控停服后自动恢复。[309 版 LinuxSystem](#docker-heartbeat-309)已验 Docker 持续停机、Core 重启和恢复。[310 版](#docker-heartbeat-310)已验异常退出和离线恢复。[315 版](#docker-heartbeat-315)已验完全离线的持续停机补报和低于阈值的重启过滤。清单和引擎信息以外的请求独立卡死仍未覆盖 |
| D | Registry | [第 370 轮](#guardian-user-370)复验 Linux 个人版设置同步及旧控制端失权。[362 版](#guardian-journals-362)复验 Linux 个人版双入口修订及登录交接。[360 版 LinuxUser](#guardian-pending-360)复验设置共享修订、旧控制端拒绝及清空重置。225 版 Linux 两种模式验证控制端交接，个人版复核浏览器字段修订及跨接口可见性。LinuxUser 11 真实读写语言字段，和工作区偏好共享修订，过期写入 409。清空后恢复默认，同时外部文件和仓库仍可用。桌面注册表能力测试通过 |
| D | Settings | 226 轮桌面验证偏好、壁纸、布局与应用私有配置的目标核对和会话切换。225 版 LinuxSystem 实测工作区及应用设置交接、刷新和注销，LinuxUser 复核旧控制端不能写偏好。LinuxUser 11 偏好旧修订 409，清空后原访问令牌 401、原工作区 404，重新登录偏好重置。桌面设置、设备设置、环境及桌面动作测试通过。未验证全部高权限授权 |
| D | ServerCenter | [第 410 轮](#worker-uninstall-410)执行端阻止归属不明的两种服务随平台移除。[第 409 轮](#worker-ssh-409)经正式 SSH 传输采集并评估运行中的两项服务。[第 408 轮](#worker-preview-408)补齐桌面 SSH 卸载预览中的 Docker 监测服务，核对五份真实响应与十种预览。[第 402 轮 LinuxSystem](#docker-rollback-402)检查版本切换、实际进程与离线监测注册。[第 401 轮](#docker-standby-401)核对独立监测服务清单、四模式脚本摘要与卸载预览。预览、SSH 契约、身份及回滚自动化通过。实际安装走发行引擎。Linux Secret Service 在独立会话中通过真实写入、读回、清除和空槽复核，完整桌面登录保存操作仍待验 |
| D | AppInstaller | Windows 实测两个进程共享虚拟系统盘，受控解包后强停更新进程，原版本保留、清理与重试通过。跨宿主联合事务中断仍待验 |
| D | Welcome | Windows 桌面 --welcome-only 通过，覆盖实例、用户及设备的首次引导标记。未在全新桌面手动走完引导 |

## FRPC 实机补验

Ubuntu 26.04 使用宿主已安装的 FRP v0.71.0、04 包的独立 Linux Helper、.NET 10.0.16 和 [测试入口](../../Tests/Server/RelaxKonOS.Server.Tests/FrpcLinuxLiveChecks.cs)。没有更新 FRP 版本、替换现有 Helper 或重启 Core。复验时在 root 独占的临时目录准备测试程序集及依赖，在 `helper/` 放入发行包的可执行 Helper 目录，执行 [run-frpc-isolated-linux.py](../../Tests/Server/run-frpc-isolated-linux.py)。脚本会临时登记随机命名的 systemd 服务，要求已存在受管组件账号和完整性收据。测试只允许回环连接，使用临时令牌和单一随机远端端口。

两次通过独立 Unix 套接字调用受管启动操作，再读取运行中实例的脱敏配置，复核本地端口、远端端口与实例引用。第二次调用更换源站且拒绝第一次的引用。每次调用进程退出后，发送不同随机值并核对返回值及源站标识 A、B。停止测试 Helper 后 B 仍可转发。测试实例与临时配置已清除，原有 Core、Helper、Squid 和 Nginx 的主进程未变。此项未使用应用层的评审发布事务。该事务在缺少受控流量探针、重载能力或密钥时禁止切换。

## Squid 在线切换与中断

[隔离脚本](../../Tests/Server/run-squid-isolated-linux.sh) 在 Ubuntu 26.04 使用 Squid 7.2 和 bubblewrap 0.11.1。测试在独立的网络、挂载和 PID 命名空间内使用临时配置、日志和恢复目录。停服实例的条件写入保留 root:proxy 0640，旧 inode 被拒绝。在线测试通过固定的前台主进程接收 SIGHUP，未经过宿主 systemd。

- 12345 → 12346 和 12346 → 12345 都返回 Verified。中间切到 12347 后，测试器在真实 200 后故意不交付证据，事务恢复到 12346 并返回 Compensated。三次分别观察 4、5、4 次请求，按随机标记核对 200、403、代理日志和源站。主进程号不变，旧端口拒绝连接，重复提交未重载。Basic 407 由独立实例验证。
- 切到 12348 后，在回执同步到磁盘、删除待处理记录前终止事务进程。新进程可查询原终态，查询不会清理文件。只有下一次申请写许可时，才在互斥锁内核验相同意图、终态和许可已消耗，清理对应的加密恢复记录。
- 切回 12345 后，在真实请求通过、尚无回执时终止事务进程。重开后即使 200 和 403 仍正常，也只能返回 Reconcile，保留原始恢复记录，拒绝新许可。两处中断均使用 SIGKILL，未模拟断电。宿主 Server、Nginx 和 Squid 进程不变。

## Squid 生产路由和 systemd

Core 路由、共享契约和特权 Helper 均有变化，Ubuntu 26.04 系统版整包从 31 升级至 32、33、34。三版均通过 [PAM 登录检查](../../Tests/Deployment/linux_system_authenticated.py)，包括原生状态与配置读取、退役全量发布路由、匿名拒绝、无确认拒绝、未知操作返回 Reconcile。宿主 Docker、Nginx、Squid 主进程不变。

| 版本 | Linux x64 Server SHA-256 | 隔离系统复验 |
| --- | --- | --- |
| 0.3.0-dev.stateless32 | `adae17a07bb94c028c24eec1ec55f3547915b3aa9749f0379af948b4ffd7b030` | 私有 systemd 中登录和配置观察成功。嵌套 bwrap 不能挂载 procfs，原生校验不可用，未提交 |
| 0.3.0-dev.stateless33 | `3f43e983433d9ad4c3f736edfae47f1fbec5e3ef2a99c54bca2f56dfa9579d34` | 去掉解析器不需要的 procfs，保留独立用户、网络、PID 与只读配置。完整发行包通过以下步骤 |
| 0.3.0-dev.stateless34 | `03cd9667c861ac067ebd2c73a0776344a94825e280853564d445aae5d3153c99` | 移除 Helper 全量写入命令，单独报告监听事务状态。复跑以下步骤，并临时移走日志密钥，状态变为未知，回执要求核对，未自动创建密钥。归还原密钥后恢复原回执 |

[私有启动脚本](../../Tests/Server/run-squid-systemd-linux.sh) 使用临时解包的 Ubuntu systemd-container、只读 /usr 和 dpkg 库、独立根目录和仅有 lo 的网络。运行参数为 systemd-nspawn 可执行文件和已安装版本目录。仅在这个环境内创建临时账户、启用受控探针和操作发行版 squid.service。退出后删除容器文件和临时工具，未安装常驻容器服务。

1. [登录态检查](../../Tests/Server/squid-systemd-live.py) 使用非 root Core、PAM 和正式 Helper Unix 套接字。停止状态下拒绝未确认请求，12345 改到 12346 返回 configurationOnly，保持 inactive，旧评审返回 409。
2. 启动服务后，缺少探针许可的 12346 → 12347 被拒绝。写入私有环境的授权文件后，原请求仍返回同一拒绝回执，文件保持 12346。
3. 新评审确认 12346 → 12345。Helper 通过 systemctl 重载，主进程号不变，旧端口关闭，新端口接受连接。发布前后均核对真实 200、403、访问日志和源站，返回 verified。
4. 单独重启 Core 与 Helper，再次登录，三份回执均与原响应相等，Squid 主进程号不变。验收未对宿主代理切换端口，未测试断电、多监听或远程来源。

## Nginx 原生站点观察

Linux x64 `0.3.0-dev.stateless35` 的 SHA-256 为 `819339e4bd816f2a7ac8388edd3dec14754386561d8d79e3196f17d31c8e818a`。Core 注册、共享协议与 Helper 同时变化，系统版从 34 整包升级。原安装 ID、Docker、Squid 和 Nginx 主进程不变。

- Ubuntu 26.04 的 Nginx 1.28.3 [真实登录检查](../../Tests/Deployment/linux_system_authenticated.py) 验证 1 个运行实例和 1 个磁盘站点，两个来源均完整，匿名请求 401、附带查询参数 400、伪造引用 404。站点响应隐藏路径，未授予写操作。
- [私有 systemd 启动](../../Tests/Server/run-squid-systemd-linux.sh) 第三个参数为 `nginx`。[验证脚本](../../Tests/Server/squid-systemd-live.py) 通过未提权 Core、PAM、Helper 套接字发现两个未登记的虚拟主机。停服和运行时的引用不同，拒绝指向配置树外的链接，仍显示另一站点且无修订。外部修改域名后先观察到磁盘变化，实际 HTTP 流量仍走旧规则。外部 systemctl reload 后验证两个 Host 路由切换，重开 Core 与 Helper 后旧会话引用不可用，新会话重新发现两站点。主进程号未变。此项未使用应用发起变更。
- 桌面 1.2.0 原生实例选择、权限撤销和迟到响应专项通过。移动端本地 HTTP 契约通过。此轮未做两端连接真实服务的界面验收。

## Nginx 受审域名发布

Core 授权、协议和特权操作均有变更，Ubuntu LinuxSystem 使用完整 Linux x64 包升级。宿主未授予写入策略。两次升级后登录和原生读取通过，未改动宿主站点。写入测试复用上节的私有 systemd 脚本，使用相应版本的已安装 Server 和 Helper。隔离期间宿主 Server、Squid、Nginx 主进程号保持不变。

| 版本 | SHA-256 | 结果 |
| --- | --- | --- |
| 0.3.0-dev.stateless36 | `a7a4b84c2b1dd53515041ca9f3a1eeb6d450e109cc0d0b76c69c63c717d3845b` | 失败。原生校验误拒带时间戳的已知警告，返回 422。临时修正校验后停止态首次写入通过，重复请求因 Helper 重放策略未识别该操作返回 502 |
| 0.3.0-dev.stateless37 | `0ffdeaaec1ff25b79cef7acc5b6569a89436fc1fdd01ebcfb88cac4b74a9b8ce` | 完整包通过以下场景。另以默认 Squid 分支复跑真实监听切换和密钥缺失检查 |

1. 两个独立静态虚拟主机，仅允许交换目标站点的两个指定域名。策略缺失、过期修订及伪造评审均返回 409，缺修订返回 428。停服提交仅变更一处名称，保留注释和 0640 权限，返回 DiskVerified，服务仍停止。同编号重试返回原回执且 inode 不变，换评审重用编号返回 409。
2. 启动后错误响应摘要在写前被拒绝，返回 422。在线改回原名得到 Verified。核对原名、新名和对照域名的实际 HTTP 响应，主进程号不变，文件与初始字节完全相同。Core 与 Helper 重启、重新登录后查到同一结果。移走日志密钥后返回 Unconfirmed，未生成新密钥。
3. 在正常 ExecReload 后追加五秒等待。新域名已经承接流量、重载命令尚未返回时对隔离 Helper 发送 SIGKILL，客户端收到 502。重启两个进程后原操作为 RecoveryRequired，加密待核对记录保留，新操作返回 Unconfirmed，未再替换文件或主进程。
4. 此轮未断电，未测试 TLS 写入、线上补偿、Windows 发布或连接真机的客户端确认流程。仅覆盖[本地策略允许的域名变更](../applications/RelaxKonOS.WebServerManager.Design.md#linux-系统版域名和端口发布)。

## Nginx 受管发布与旧站点路由退役

Linux x64 `0.3.0-dev.stateless38`，SHA-256 `363298571d93e509271576d6e2ff90224f0b22cd237c8ea5b9f803682da4c8bd`。Core 路由、共享契约和服务端实例锁变化，使用完整包升级 Ubuntu 系统版。安装身份与 Docker、Squid、Nginx 主进程稳定。独立到期执行器运行，重启数为零。

- [系统版登录检查](../../Tests/Deployment/linux_system_authenticated.py) 核对旧站点列表、保存和删除均返回 404，发布记录拒绝查询参数 400、缺少修订 428、未确认 400。宿主原生观察仍返回一个运行中的实例和一个站点，未授予写入。
- 同上节运行私有 systemd 的 nginx 分支。[verify_publications](../../Tests/Server/squid-systemd-live.py) 通过正式登录和 Helper 创建受管记录。篡改目录授权返回 409，配置文件仍不存在。确认发布后，18085 端口的真实 HTTP 响应与测试目录随机字节一致，重复提交返回 409。保留归属头并从外部追加注释，记录仍可见但修订为空，已有评审和新评审均被拒绝，注释逐字保留。恢复测试文件后重新评审、更新、撤回，站点配置消失，源目录和内容未删。同轮复验 37 版的原生观察、停服与在线写入、密钥缺失和 Helper 中断。宿主服务进程未变化。
- 本机 Server 的 `--nginx-native-only`、`--webserver-only` 和桌面的 `--websites-only` 通过。Android 单元测试 2012 项通过，设备测试编译通过。未实测移动端与桌面连接 38 版的交互。受管发布仍是同步操作，失联后需核对事实，未验证中途停电和并发外部改写原子性。

## Samba 外部共享备注

Linux x64 系统版 0.3.0-dev.stateless39 的 SHA-256 为 `6097c667e3bed1a5ca251e3789706993f3a5ee9fb8f4f0cada776c754eb1e6a4`，40 版为 `cd027f3585a65e7bc5716d7fb2eb989e6c53a8ce0663bed5ccf7574a53defeff`。39 版修改 Core 注册、共享契约和 Helper，40 版增加原子交换与派发前目录复核，两次均使用完整发行包。Ubuntu 宿主安装身份和 Docker、Nginx、Squid 主进程保持不变，独立到期执行器重启次数为零。两版通过[登录检查](../../Tests/Deployment/linux_system_authenticated.py)，宿主未开启 SMB。39 版复验了 nginx 分支。

在 Ubuntu 临时目录下载并解包 systemd-container，以及 samba、smbclient 与缺少的运行依赖到另一目录。将三个测试文件放到同一目录，以 root 执行 `unshare --mount --propagation private bash Tests/Server/run-squid-systemd-linux.sh <systemd-nspawn路径> <安装版本目录> samba <Samba包解压根目录>`。只在私有挂载中叠加 /usr。下载目录限 root 访问，APT 报告 _apt 无法进入而使用 root 下载。没有将 Samba 软件包安装到宿主，也未开放对外监听。

- [SMB3 测试](../../Tests/Server/samba-systemd-live.py) 使用仅有回环接口的独立 systemd、非 root Core、PAM、Helper、testparm、smbd 和 smbclient。原生 include 没有登记，权限有效性仍为未知。缺修订返回 428，伪造评审和评审后追加注释返回 409，拒绝修改只读和移除定义。
- 停服时仅修改原备注，保持 root:root、0640、主配置和其他字节不变。启动后 SMB3 读取随机字节成功，上传被拒。在线修改后主进程未变，客户端列出新备注，下载及拒绝写入再次通过。原操作重放未替换文件，同号不同意图返回 409。重启 Core 和 Helper 并重新登录，按原操作号取回两份回执，旧引用返回 404，最后恢复原始备注。
- 40 版改用 renameat2 交换并核对两份文件。为 smbd 增加仅拒绝新备注的重载检查，实测回执为 compensated，恢复原始字节、SMB3 说明和访问行为，不残留暂存文件。重放未再次发布。未模拟交换瞬间并发写入或断电。
- 本机 Server 的 `--file-services-only` 和桌面 FileServices 专项通过。Android 单元测试 2013 项通过，设备测试编译通过。尚未用两端界面连接此版本实测。仅核验指定测试账号和目录，不能推断任意账号的有效权限。

## 订阅与部署定义的客户端核对

上面的 25 和 26 版接收契约沿用到 40 版。此次只增加桌面 SDK、客户端与测试，未改发行包内的 Core 或 Helper。

- [桌面代理管理](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ProxyWorkspaceChecks.cs) 运行 `--proxy-only`，模拟保存和打开文件，验证只读权限拒绝、超限、取消、HTTP 链接、确认期间撤权和恢复后原订阅仍启用。重新运行 [Server 订阅双实例测试](../../Tests/Server/RelaxKonOS.Server.Tests/SubscriptionRecoveryChecks.cs) 核对同源约束、替换密钥、停用状态及事务冲突。
- [桌面部署](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ApplicationDeploymentsWorkspaceChecks.cs) 运行 `--deployments-only`，核对只读权限、选中目标、已有记录、文件上限、取消、会话失效、固定请求键和回读。只模拟目录清空，不操作宿主容器。
- Android 2018 项单元测试通过，设备测试编译通过。[订阅 HTTP](../../Client/RelaxKonOS.Client.Android/app/src/test/java/app/relaxkonos/mobile/core/net/ProxyHttpTest.kt) 与[部署 HTTP](../../Client/RelaxKonOS.Client.Android/app/src/test/java/app/relaxkonos/mobile/core/net/DeploymentHttpTest.kt) 使用回环服务器和合成数据。复验错误目标、会话切换、独立密钥入口和丢失回执不重发。
- 未实测两端原生文件选择器、真实设备间互导与连接安装服务后的全界面操作。临时测试不在 Ubuntu 常驻服务配置密钥。

## UFW 重排与真实 TCP 对照

Linux x64 系统版 `0.3.0-dev.stateless42`，SHA-256 `96393540d83d16f820ca5e6ddd30e7db49eaa81dcb7f2579e0a01c53a3bb0774`。修改位于 Core 的评审服务，使用完整发行包从 40 直接升级到 42。41 仅在本机构建，42 补上双栈关联更新对自身规则的排除。宿主 UFW 仍停用，Docker、Nginx、Squid 主进程未变。登录态读接口、旧路由拒绝和独立到期执行器验证通过。

运行 `bash Tests/Server/run-squid-systemd-linux.sh <systemd-nspawn路径> <安装版本目录> ufw`。使用发行版默认规则、私有网络、独立 PAM 账号、非 root Core 和 Helper。[测试脚本](../../Tests/Server/ufw-systemd-live.py) 验证网络命名空间与宿主不同且初始只有回环接口，再创建独立对端。没有使用宿主的规则文件、管理网络或长期凭据。

- 40 版初次探测时 UFW 相同条件的反向插入退出码为零，列表仍有原放行规则，内核计数确认连接成功。指定唯一目标地址后触发了实际拒绝。42 版对冲突请求的评审给出 `rule_collision`，不签发评审号。检查现有目标和已证明的双栈关联对象时排除自身。
- 核对停用和启用后的覆盖范围以及默认入站拒绝、出站允许。缺修订 428。外部插入新规则，目标序号改变但语义引用不变，旧规则和策略评审都返回 409。执行授权缺失时，伪造评审提交返回 503，规则文件和策略修订未变。
- 独立对端建立三路 TCP 连接，验证放行、拒绝、模拟管理端口可达。外部插入仅针对管理端口的拒绝，第三路不通，其他两路结果不变。脚本从独立控制端按完整选择条件撤销临时规则，三路结果和两个地址族的文件均恢复。此项没有授权产品在宿主写入规则，仍需实现生产条件执行、独立通道取证和中断后的自动恢复。

## 43 版 Linux 系统版订阅定时刷新

Linux x64 `0.3.0-dev.stateless43`，SHA-256 `f8830d503cc7b5bdcafc497fb6c92218d3c63d68d129de70adc7536bf3047dcf`。改动覆盖 Core 的启动命令、内置模块注册、SQLite 领取记录、systemd 服务、升级和卸载，因此从 42 版整包升级。Ubuntu 安装后的定时器已启用，未设置宿主授权，主动触发时跳过。PAM 登录和 15 项读取复验通过。没有对宿主代理执行刷新。

- 在 Ubuntu 执行 `bash Tests/Server/run-squid-systemd-linux.sh <systemd-nspawn> /opt/relaxkonos/versions/0.3.0-dev.stateless43 subscription <mihomo.gz>`。需要安装对应版本的服务单元。脚本核对 Mihomo v1.19.30 linux-x64 官方压缩包的 SHA-256 `cf06ce2c7d1421bdbda14ee4a5b6046672dc35ebf8eecd8e77504ec3c0ed9a84`，在临时系统中预置二进制与版本指针。没有测试托管安装。
- [私有启动测试](../../Tests/Server/subscription-systemd-live.py) 仅使用隔离网络、临时 HTTPS 证书、四个合成源、非特权 Core、PAM 和真实 Helper。无授权、授权文件可被其他人改写、宿主锁忙及本小时已更新均未下载。停服后仅将隔离数据库的上次更新时间调早。先验证独立命令，再复制已安装的服务与定时器到私有系统，换成测试账户及路径，提供独立环境文件。首次查询已退出的一次性服务未取得有效条件结果，随后启动关联定时器保留服务状态，主动触发得到条件满足、退出码 0 和成功结果。
- 停服时第一份草稿由独立服务更新，第二份在 Core 重启后更新。同一 UTC 小时重复调用及再次重启均未重复抓取。另两份在下载过程中分别模拟外部改写和撤销授权，均拒绝覆盖。核对四份配置仍停用、两条完成与两条失败记录、下载次数和磁盘内容。宿主 Core、Nginx、Squid 主进程不变。未等待完整自然定时周期，未测试整机断电、Windows 或外部执行包。
- 本机通过订阅恢复、代理生命周期、订阅边界、驻留、配置事务、观察、P5 卸载与 ServerModules 检查。Ubuntu 私有挂载下 9 项卸载检查通过，保留授权文件或独立任务运行时拒绝卸载。

## 44 版 Linux 系统版显式移除 FRP

Linux x64 `0.3.0-dev.stateless44`，SHA-256 `0b7a905062be58401b8ab7a0994ad394277c44eb9d77c8515bd87f1266ab84d9`。改动涉及 Helper、Core 的 FRP 维护入口、缓存归属和平台卸载脚本，整包升级 43 版。Ubuntu 原安装的登录、15 项读取、Guardian、到期进程与定时器通过复核。Docker、Squid 和 Nginx 主进程保持不变。没有卸载宿主 FRP。

1. 在 Windows 工作区发布 `dotnet publish Tests/Deployment/IndependentServices.Acceptance -c Release -p:UseAppHost=false -o <suite>`。测试目录内放入名为 `frp.tar.gz` 的 v0.71.0 Linux amd64 官方包，SHA-256 `84f27e39f11169f7adcef8e8b70c9329de17747b1f14dad9fb95eef5682ea716`。Ubuntu 需 .NET 10，安装对应版本的定时任务和发行目录。运行 `bash Tests/Server/run-squid-systemd-linux.sh <systemd-nspawn> /opt/relaxkonos/versions/0.3.0-dev.stateless44 frp <suite>`。只在无外网的临时启动环境执行，使用临时账户、独立可写的 /usr/local 和独立 systemd。首次启动等待不存在的网络上行，已在私有环境关闭等待。
2. [实机脚本](../../Tests/Server/frp-systemd-live.py) 通过生产 Helper 安装固定包，启动一个 FRPS 和两个 FRPC。Core 停止前后两个隧道都返回正确的随机挑战。插入未知文件、改写最后一个服务单元时，维护命令均返回 70，三个服务的 PID 与流量不变。移除首个单元后强制终止本次 Helper 子进程。改写第二份配置时拒绝继续，恢复原值后通过真实套接字和维护入口重试。最初 systemctl 对空匹配返回非零，现改为核验完整枚举成功后再筛选。三个服务均已消失，原程序已移除，0700 保留目录的三个配置摘要一致。再次执行未创建第二份归档。
3. 重新安装相同 FRP 包。在私有系统用临时安装记录、测试账户、真实 Core 与 Helper、发行版的三个定时任务和原版卸载脚本，运行 `--remove-components frp` 并保留平台数据。加入未登记文件时退出 70，程序及 Helper 仍在，FRP 三个服务均活跃。撤回测试文件再次执行成功，程序和 Helper 移除，保留 SQLite、未安装标记、第二份 FRP 配置及仅含 frp 的 0600 成功回执。没有模拟系统断电、未覆盖组件中心图形操作或跨版本升级。
4. [Server 测试](../../Tests/Server/RelaxKonOS.Server.Tests/NetworkProxyTunnelChecks.cs) 在 Ubuntu 普通账号以 linux-x64 启动程序及 Tunnels 执行程序集运行 `--frpc-lifecycle-only`，通过合成双版本、回退、未知缓存文件拒绝、卸载和凭据检查。Windows 另通过 FRPS、FRPC 状态与生命周期、P5 以及 ServerCenter，Linux Secret Service 往返在 Windows 跳过。Ubuntu 私有挂载通过 10 项卸载检查。

## 45 版 Docker 项目操作

Linux x64 系统版 `0.3.0-dev.stateless45`，SHA-256 `1cb9304eb155bb05a60c6d10ce7311f7980942c331d9ab40b618ceb2a353e9e3`。Core、共享契约和执行模块一起升级。Ubuntu 上用 `Tests/Deployment/linux_system_authenticated.py` 的 `--draft-live` 通过 PAM 访问回环接口。

- 从本地镜像创建独立临时项目，不暴露端口，不映射宿主目录。草稿、停止、启动、重启、删除均经 HTTP 评审、提交、轮询核实。验证旧写入口退役、确认绑定和同键回查。容器原地重启后拒绝旧删除评审，取得新评审后删除成功。收尾清单与 CLI 一致，2 个容器、3 个镜像、4 个网络、0 个卷。
- 服务端验证过期、撤权和签名，模块套件通过。桌面验证确认与取消。Android 单元测试 2021 项通过，设备测试源码编译通过。未在两端实机执行这批交互，未重跑专属 Engine 故障测试。

## 46 版 FRPC 单实例授权

Linux x64 系统版 `0.3.0-dev.stateless46`，SHA-256 `efc3d373f2a5324159d06297d0571831b3af0c132d1a15263aea3dedbbe712a9`。变更涉及 Core 授权、SQLite 表和共享契约，Ubuntu 整包升级后在与 44 版相同的私有 systemd 启动环境运行 `Tests/Server/frp-systemd-live.py`。

PAM 管理员通过 HTTP 单独申请 `bind`。未提权、改目标、改截止时间、超期和未确认均被拒绝。同请求得到相同代次。初始空清单变为只显示两条真实隧道中的一条，代理详情不含凭据。旧修订无法绑定，正确修订绑定成功，发布预览返回 403。解绑后重绑再撤销，旧引用失效、旧请求不可重放、草稿仍在，两个客户端和 FRPS 的 PID 未变，双向随机字节探测通过。继续停止 Core、模拟卸载中断、重试和保留数据，均通过。首次测试使用小写合成指纹导致观察失败，已将测试输入修正为生产写入的大写格式。

## 48 版 FRPC 受审回环发布与中断回查

Ubuntu Linux x64 系统版 `0.3.0-dev.stateless48`，SHA-256 `afd811f1ec9d52ea12f526968046bc6866e98cb85d9da4c2cbb9bcfc6635c1fa`。涉及 Core、共享 IPC、防重放、Helper 与恢复日志，使用完整发行包。构建进程设置 `RuntimeFrameworkVersion=10.0.16`。已核对包内 Linux 运行时及 Microsoft.Bcl.Cryptography 为 10.0.16，YamlDotNet 为 18.1.2。47 版原先只读预览占用 IPC 操作编号，未通过提交，已由 48 版修正。运行 44 版相同的私有 systemd 验收入口，使用 48 版原包及重新发布的独立服务测试工具。

- `Tests/Server/frp-systemd-live.py` 用 PAM 登录，在两条真实隧道上只授权第一条的 `publish`。缺少本机策略、未确认和伪造评审均被拒绝。控制端、入口和两个 HTTP 后端均只监听隔离回环。临时密钥与策略在隔离环境内生成，未向宿主发放授权。
- 原后端验证成功，新后端返回错误签名，Helper 换回原目录并重新验证原流量。第二次在目标后端收到探测时对该环境的 Core 发出 SIGKILL。独立 Helper 完成验证和加密落盘，重启 Core 后用原操作号查到 Verified，重复提交未更换进程。随后按新修订切回。共核对 7 次不重复的挑战、3 份 0600 终态回执和恢复后的原配置字节。另一个客户端与 FRPS 的 PID 保持不变。
- 同轮继续通过停服双向流量、移除前漂移阻断、移除中断与恢复、发行版卸载重试。重新使用相同的测试服务编号前显式撤回保留的旧策略。未模拟交换期间 Helper 断电，也未验证 Windows 和外部网络。
- 宿主回环 PAM 回归包含监护心跳、原生清单、退役接口和无控制台写入拒绝。独立 Docker 项目四种动作与无效旧修订重新通过。服务端 23 组回归通过。

## 50 版 Linux 系统版 Guardian 持续运行与交接

Ubuntu Linux x64 系统版 `0.3.0-dev.stateless50`，SHA-256 `51c48a133fdb0e3eb5f46b322af59813fd4902fb7d62c93029d388cfcb60f9cc`。执行路径、systemd 注册、看护逻辑和引导安装器同时变动，使用完整 Server 发行包。49 版首次预检因环境变量解析错误返回 65，已修复并用 50 版完整包复测。

在 Ubuntu 临时目录放入 [启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh)和[验收脚本](../../Tests/Deployment/linux_system_guardian_live.py)。以 root 运行 `bash linux_system_guardian_boot.sh <systemd-nspawn绝对路径> <发行包zip> <sha256>`。测试使用独立 systemd、私有网络和临时根，只读挂载系统程序并覆盖本地程序目录，未使用宿主账户和数据。

- 原包启动后，经核实进程号和 UID 的本地 IPC 创建任务。引用平台目录的定义阻断保留。登记普通 UID 1100 心跳任务后，默认卸载、保留同时移除 FRP、服务文件改动后尝试交接均在停服前拒绝。任务进程校验未继承 Guardian、JWT 和审计变量。
- 分别执行保留数据和清空数据的 `--keep-guardian`。原 Server 程序与配置均已移除。第一轮停留 51 秒，跨越 3 个看护间隔，Server 保持停止。第二轮数据根只留下 Guardian，改用 5001 端口重装在激活版本前拒绝。使用原包与原端口重装，首轮沿用安装身份，次轮新建身份。两轮核对 Agent 与任务 PID、连续追加的心跳和新 Server 健康。撤销任务后普通显式清空通过。
- 宿主 Server、Nginx 和 Squid 的主进程保持不变。独立的文件系统测试 11 项、Linux 卸载预览采集 14 项和桌面服务器中心回归通过。未重启宿主，未验证掉电或 Windows 系统版，Windows 上跳过了 Linux Secret Service 测试。

50 版另已通过 Ubuntu 宿主从 48 版的升级、PAM 登录与 Guardian 事件检查点验证。启用订阅定时器、代理到期执行器和服务健康检查通过，Docker、Squid、Nginx 的主进程未变。两种 Linux 安装模式的启动器参数、全部组件组合和启动器生成一致性回归通过。隔离验收使用的 49 和 50 版远端暂存包均已清理。

## 51 版 Docker 工作区控制权

Ubuntu Linux x64 系统版 `0.3.0-dev.stateless51`，SHA-256 `288941f5351e585184a18c30fd8eb768d6e202fad6490cbcd4458995ac51999f`。涉及 Core 会话、授权策略与 Docker 路由，使用完整包从 50 版升级。服务健康通过，宿主 Docker、Nginx、Squid 主进程不变。

- [登录态脚本](../../Tests/Deployment/linux_system_authenticated.py) 的 `--docker-handover` 在同一账号建立两个不同设备的 PAM 会话。首次控制者查询随机不存在的容器返回 404，第二个设备接管后旧令牌访问相同详情、代理、容器停止与项目评审均为 403，原生清单仍可读。刷新后的观察者同样无法控制。第二设备查询相同详情为 404。两个测试会话注销后均无法继续访问。没有对已有容器发出变更请求。
- `--draft-live` 验证控制者实际部署隔离项目、四种受审动作、旧修订拒绝和重复提交回查。清理后 PAM 回归中清单与 CLI 数量一致。8 组服务端测试及 ServerModules 回归通过。过期和同设备重新授权使用内存仓储测试，未等待真实五分钟超时。
- 本轮验证工作区角色限制。每个可信账号均可控制自己工作区所连接的宿主 Engine，尚无跨账号资源隔离。

## 52 版独立容器评审与条件执行

Ubuntu Linux x64 系统版 `0.3.0-dev.stateless52`，SHA-256 `77155f8d2f660d39638df4e9935908c279fac6da57f4b7b0a2cc24905b676d07`。变更涉及共享协议、Core 路由和宿主 SQLite 第 29 次迁移，使用完整包从 51 版升级。现有 Docker、Squid、Nginx 主进程未变。

- [登录态脚本](../../Tests/Deployment/linux_system_authenticated.py) 的 `--container-live` 使用已有 `redis:8-alpine` 镜像创建两个唯一标签容器，关闭网络，不发布端口，不挂载宿主路径。独立容器验证启动、重启、暂停、恢复、改名、零宽限停止与删除。每次提交的操作号、终态、重复提交和回查相符，Docker CLI 复核进程启动时间、状态、名称和删除结果。带 Compose 项目标记的另一容器保持 created，清理按本轮标签和原始完整 ID 双重限制。
- 旧直接启动及改名路由不再可用。短 ID、未确认、伪造签名、改变强制选项、重启前的旧评审和直接操作 Compose 容器均被拒绝。重新执行 `--docker-handover` 和 PAM 读取回归，清单恢复到原来的 2 个容器、3 个镜像、4 个网络、0 个卷。
- 服务端 8 组、ServerModules、桌面 Docker 提交与对话框测试通过。Android 2,021 项单元测试通过，设备测试编译通过。设备未连接，未计入真机验收。未决记录仍需人工核对。

增加 `--container-live --confirm-restart-core` 单独复测 52 版。容器重启获得成功回执后，先为暂停操作申请评审，再仅重启 Core。核实新 PID、程序路径和实际监听进程后使用同一账户的另一个设备登录，读取原回执返回 403。原设备重新登录按原号查询和重复提交均返回同一份回执，容器的启动时间、状态和名称未变，旧的未用暂停评审返回 409。Guardian、Helper、Docker、Nginx 和 Squid 主进程不变。随后继续验证五种操作并清理两个测试容器。该场景在回执落盘后重启。

### 派发期间强停 Core

同一 Ubuntu 主机用 [隔离启动脚本](../../Tests/Server/run-container-interruption-linux.sh) 和 [中断验证](../../Tests/Server/container-interruption-live.py) 跑 52 版发布文件。脚本依次接收版本目录和 systemd-nspawn 可执行文件路径。使用临时根目录、独立网络、独立机器标识、PAM 账号和数据库。共享宿主 Docker 套接字，须在授权测试机以 root 运行。仅操作随机标签和完整 ID 双重限定的临时容器，使用已有镜像，无外部网络、端口或数据挂载。

容器收到第一次 TERM 并进入延迟退出后，核对加密未决行并向隔离 Core 发送 SIGKILL。容器正常退出，重启 Core 后原设备登录可回查未决回执。外部启动同一容器后，原请求重放只返回原回执，新评审提交被 409 拒绝。TERM 仍只有一次，容器仍运行。清理后核实标签下无残留，宿主 Core、Guardian、Docker、Nginx 和 Squid 主进程不变。此项验证进程中断和防重放，尚未测试整机断电和未决解除。

## 53 版卸载前核对宿主未决事务

Ubuntu Linux x64 发布包 `0.3.0-dev.stateless53`，SHA-256 `3b25d0d928af21fa272389f77a1125fea94112145254e3372ccfcf407a17e059`。变更涉及 Core 离线命令和卸载引擎，使用完整包。宿主安装仍为 52 版。

- [容器执行中断](../../Tests/Server/container-interruption-live.py) 使用 53 版重新验证。派发前允许清空，真实 TERM 和隔离 Core 强停造成未决行后，停服期间与重启后均拒绝清空，原回执可回查且未再次派发。
- LinuxSystem 在 [独立 systemd 系统](../../Tests/Deployment/linux_system_guardian_boot.sh) 和 LinuxUser 在 [独立 XDG 目录](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 各自的临时数据库写入一条合成容器未决记录。两者清空均在停服前返回 66，系统版 Guardian 未脱离。在测试库撤去该行后，两种模式均通过保留重装和清空重装。系统版保留 Guardian，原工作负载进程跨卸载连续运行，错误端口被拒绝。用户版本轮关闭 Guardian。宿主原服务 PID 不变。
- Ubuntu 的 [12 项隔离检查](../../Tests/Deployment/retained_component_checks.py) 使用替身模拟停服后才出现的未决状态，验证组件清理未开始。Windows 本机运行 [PowerShell 预检](../../Tests/Deployment/windows_purge_checks.py)，使用编译后的 Server 与临时 WAL 数据库，仅提取卸载器的检查函数。覆盖未建库、未决、保留、已完成和损坏，未执行本机卸载。Windows 两种模式的新包卸载尚未实测。
- 服务端 9 组、桌面服务器中心、Windows 选择解析及启动器同步检查通过。桌面测试未运行 Linux Secret Service 往返。此检查阻止未决记录被清空，不负责解除未决状态。

## 54 版容器改名重名冲突

Ubuntu LinuxSystem `0.3.0-dev.stateless54`，SHA-256 `d71262fcf13d135aeb8ad40e48835ce0837210069ebd9d13ab10f6ad970d8422`。Core 处理逻辑与已验的 53 版卸载引擎一起整包部署，从 52 版升级。部署前核对四张操作表均无未决标志。服务账号运行离线数据库检查通过。订阅定时器、凭据到期进程运行，Docker、Nginx 和 Squid 主进程不变。

[登录态容器测试](../../Tests/Deployment/linux_system_authenticated.py) 使用 `--container-live`。请求把独立容器改为另一个带 Compose 标签的测试容器的名字。引擎拒绝，结果为 `refused`，两个容器的名称和状态未变。按号回查和重放结果一致。重新评审后改为未占用的名字成功，再次提交旧请求仍只返回拒绝回执。其余六种操作、旧路径拒绝、失效评审和专用资源清理通过。服务端九组回归通过。

升级后另跑 15 组登录态读取、Guardian 心跳、旧路径退役与拒绝用例，Docker API 和 CLI 数量一致。宿主 UFW 为 inactive，SMB 未运行，均未执行在线变更。

## 55 版引擎确认与最终回执分开恢复

Ubuntu 隔离根目录使用 Linux x64 完整包 `0.3.0-dev.stateless55`，SHA-256 `74f302b4c22e4a32afa005a8daffd095e558bbd63dfb1e66f0e2b8d6f1f72573`。变更涉及 Core 端点和宿主加密记录。服务端 9 组回归通过。[隔离中断验证](../../Tests/Server/container-interruption-live.py) 分两次强停独立 Core。

- 已收到引擎确认。仅在临时 SQLite 库用触发器拒绝最终结案写入，容器实际已暂停，提交返回 503。强停 Core 后撤销触发器，将暂停中的容器临时改名。重启后按号查询仍为 `reconcile`，清空仍被阻止。名称还原后重复提交不会结案，原设备回查才得到 `verified`，清空检查恢复通过。外部恢复运行后重放和查询都没有再次暂停。
- 尚未收到确认。容器接收 TERM 并延迟退出时强停 Core。仍拒绝清空，重启不会因目标已退出而认定成功。再次启动该容器后原请求和新请求均未重复停止它。宿主各服务主进程保持，测试容器已清理。

## Linux 桌面 Secret Service

Ubuntu 26.04、.NET 10.0.16。构建 `Tests/Client/RelaxKonOS.ServerCenter.Tests` 后，将测试程序集与依赖放在 Ubuntu 同一目录，以普通用户执行 [临时会话脚本](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/linux-secret-service.sh)，参数为程序集路径与 `--extract-ubuntu-packages`。从 Ubuntu 软件源下载并临时解包 gnome-keyring、libsecret 和依赖，没有安装到系统。脚本使用空 HOME、独立 XDG 目录和新会话总线，核对 Secret Service 的进程号属于本轮启动的密钥环。严格单项入口遇到服务不可用会失败。随机测试槽位的写入、读回一致、清除、清除后为空四项全部通过。未使用账号凭据，未测试桌面界面。

## 55 版宿主部署、跨设备权限与用户模式复验

采用上文 55 版同一完整包。Ubuntu 系统版从 54 升级到 55，升级前后均以服务账号执行离线数据库检查并通过，第三方服务主进程保持。重新运行[系统版登录态检查](../../Tests/Deployment/linux_system_authenticated.py)，容器七项操作、名称冲突、回执重放与清理通过。第二设备接管后原控制端和刷新后的观察端均被拒绝写入，注销后失去观察权限。常规 15 组读取及旧入口拒绝通过。桌面测试通过容器回执不可用时按原号查询一次、确认和取消等用例。Android 2,024 项单元测试通过，设备测试编译通过。两端均未计为界面直连当前主机验收。

另在普通账户独立 HOME 和 XDG 目录执行 [LinuxUser 验收](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，传入发行包路径、SHA-256、`true --authenticated` 和当前 Linux 启动器路径。实测 PAM 登录、设置与注册表共享修订、浏览器加密书签、终端重连、文件编辑、Git 工作树、任务进程身份保护和用户版权限拒绝。Guardian 接受 64 个并发读取，Core 离线期间的两个事件接回后只产生一个已恢复告警。通过启动器分别保留和清空平台数据，两次卸载后独立 Guardian 和同一工作进程均连续运行，原号查询与重放没有重复卸载。清空后旧令牌和工作区失效，外部密钥可恢复书签，Guardian 定义以禁用状态恢复，需显式启动。外部文件与仓库仍可重新发现。临时实例已清理，宿主服务 PID 未变。

## 56 版网络与卷归属保护

Linux x64 完整包 `0.3.0-dev.stateless56`，SHA-256 `61b0db17556eec11252808a1c966862032e04e5410db08fcb762b4a82c5edf6f`。改动涉及 Core 资源策略和 CLI 读取。Ubuntu 使用 [隔离启动脚本](../../Tests/Server/run-container-interruption-linux.sh)，参数依次为解包后的 `payload/linux`、systemd-nspawn 可执行文件和 `--private-resources`。这一模式给独立网络命名空间配置网络管理权限，不绑定宿主 Docker 套接字。启动临时 dockerd，使用新数据根，仅创建内部测试网络与空卷。

- [登录态检查](../../Tests/Server/container-interruption-live.py) 通过。列表 ID 与私有 Engine 返回的完整网络 ID 相同。试图用短 ID、名称或内置网络 ID 删除被拒绝。普通独立网络按完整 ID 删除，普通空卷按名称删除。外部 Compose 网络和带混合大小写归属标签的卷保留，受保护网络接入、挂载与创建时自行声明归属均被拒绝。宿主服务 PID 未变。
- 服务端 10 组回归通过，含应用部署归属与引用检查。测试覆盖现有写入口的归属判断。网络与卷的指令评审、持久回执及旧接口下线仍待完成。

Ubuntu 系统版由 55 升级到 56。升级前后宿主数据库检查通过，第三方服务主进程保持。常规 15 组登录态读取与退役入口复验通过。[系统版检查](../../Tests/Deployment/linux_system_authenticated.py) 在主机内比较网络列表和 CLI 返回的全部 4 个网络完整 ID，逐一相同，只输出核验结果和数量。桌面 Docker 操作测试覆盖短 ID、内置网络禁用和确认框完整 ID。Android 2,024 项单元测试通过，设备测试编译通过。

## 57 版 Docker 模块停用与回执核实

Linux x64 完整包 `0.3.0-dev.stateless57`，SHA-256 `c21a473521d0f1ca9335c500688f456dd70f8722fcc89996c2e6ed028639c68c`。涉及 Core 模块注册和离线数据库检查，使用完整发布包。在 Ubuntu 运行[隔离启动脚本](../../Tests/Server/run-container-interruption-linux.sh)，传入解包后的 `payload/linux` 和 systemd-nspawn 路径，不带可选参数。

- [中断检查](../../Tests/Server/container-interruption-live.py) 在引擎确认已落盘、最终写入失败后强制结束 Core。禁用 Docker 启动被拒绝。原生状态漂移期间保持锁定，恢复目标状态后原号只读回查通过。此时禁用启动成功，清单路由不可用。重新启用后原回执仍可查询，无重复暂停。
- 另一容器收到 TERM、引擎确认尚未落盘时结束 Core，禁用启动和清空平台数据均被阻止。启用启动后重放及同目标新操作均未重复执行。宿主既有服务进程保持。
- ServerModules 全套检查、服务端 10 组回归及本地 Windows PowerShell 离线数据库检查通过。Windows 仅在临时库验证，未运行整机卸载。

## 58 版独立网络删除与跨端回执

Linux x64 完整包 `0.3.0-dev.stateless58`，SHA-256 `92a75089723cefef71c4b25c39b4762a2ee58f3cdf8a290e6a295f3b4b25a117`。涉及共享协议、Core 路由和主库第 30 次迁移，按完整包部署。

- Ubuntu 按 56 版相同参数运行[隔离 Docker 检查](../../Tests/Server/run-container-interruption-linux.sh)和[登录态检查](../../Tests/Server/container-interruption-live.py)。旧网络删除入口返回 405。短 ID、名称、内置和有归属的网络、目标不一致、未确认和篡改评审均被拒绝。同名重建后原评审未生效。新评审删除成功后模拟数据库最终写入失败，强停 Core，检查受保护记录、清空阻断和模块停用阻断。再次同名重建，启动后重放请求只返回未决状态，原号回查确认旧 ID 已不存在，重复确认未触及新网络。宿主服务 PID 未变。
- Ubuntu 系统版从 56 升级到 58，升级前后数据库检查通过。订阅定时器启用，到期服务保持运行，Docker、Nginx、Squid 主进程未变。[系统版登录态检查](../../Tests/Deployment/linux_system_authenticated.py) 常规 15 组读取、4 个网络完整 ID 与 CLI 一致、旧入口 405、短 ID 拒绝。另运行 `--docker-handover` 与 `--container-live`。第二设备接管后旧端及其刷新会话均无法评审、提交或查询网络删除。容器七种操作、重名拒绝和回执重放均通过。
- 全套 ServerModules、10 组服务端回归、Windows 本地 PowerShell 临时数据库检查及桌面 Docker 测试通过。桌面验证选择变化即撤销、超时仅查原号。Android 单元测试 2,025 项通过，设备测试编译通过。桌面和 Android 尚未直连该版做界面验收。已退出容器通过合成原生响应覆盖。

复验使用已安装 58 版的程序副本、私有 dockerd 和导入的空镜像。分别按名称和完整 ID 创建引用目标网络的容器，状态为 `created`，引擎网络详情中活动端点数量为零。确认前新增的这两种引用均使新评审及已有评审的提交返回 409。改为无关容器后评审通过。还验证了无故障时直接取得已完成回执并按号查回。没有启动空镜像容器，没有修改宿主 Docker 数据。

## 59 版网络创建、原生 ID 和故障恢复

Linux x64 完整包 `0.3.0-dev.stateless59`，SHA-256 `d8ad05575f12100f8eb7e6f589d18ed83a012e6b97ca4d5b10a89d764afa826e`。本轮需要 Core、共享协议和主库第 31 次迁移，使用完整包。Ubuntu 系统版从 58 升级，升级前后离线数据库检查通过，Docker、Nginx、Squid 主进程未变，订阅定时器和独立到期服务保持运行。

- [私有 Docker 实测](../../Tests/Server/container-interruption-live.py) 按 56 版的 `--private-resources` 方式执行，安装后又以安装目录的程序副本执行。旧创建入口 405。占用名称、保留名称、不支持的驱动、清单漂移、未确认和篡改均被拒绝。正常创建及重复提交只有一个网络。模拟最终写入失败后强停 Core，核对加密记录、禁止清空及禁止停用。原网络仍在时，回查前拒绝删除，回查后可删除，重放原请求没有重建。原网络被替换时，原操作保持未决，同名网络未被认领。实际创建使用 bridge，其他驱动未实测。
- [登录态检查](../../Tests/Deployment/linux_system_authenticated.py) 常规 15 组读取、旧接口下线、`--docker-handover` 两端控制权和 `--container-live` 七项容器操作通过。两端使用独立登录会话。未对宿主现有网络执行写入。
- ServerModules 全套、服务端 10 组、Windows 本地临时数据库检查、桌面 Docker 及对话框测试通过，覆盖创建取消保留草稿和重试重新评审。Android 2,026 项单元测试通过，设备测试编译通过。当前 Windows 测试虚拟机 SSH 超时，ADB 未发现平板，未计入本版跨端界面直连验收。

## Windows 系统版监护授权的本机验证

Windows 本机通过 `--guardian-read-only` 24 项、`--event-alerts-only` 和 `--guardian-monitor-live`。后者使用临时目录、动态回环端口和不存在的随机服务，验证错误内容拒绝、持有监护文件时无法删除、未授权时不探测、授权后失败告警与恢复、撤销后停止探测。未修改当前安装的服务。

[Guardian 安装器测试](../../Tests/Deployment/GuardianComponentChecks.ps1) 在 PowerShell 7 和 Windows PowerShell 5.1 通过。文件写入、替换、临时文件清理与共享锁使用真实文件系统，权限对象和服务注册使用模拟。另通过 30 项 Windows 运行程序检查、临时目录联接和保留身份检查、两种模式的证书存储检查。整机脚本已增加监护文件核验。虚拟机离线，未验证管理员权限下目录 ACL 生效和实际服务重启。程序及任务保留仍待接入。

## 61 版 Windows 服务注销后的监护和管道

60 版中使用从未注册过的服务名时，健康检查失败，直接打开管道得到错误码 2，不能认定是权限拒绝。61 版改由安装器预先写入服务 SID。Windows x64 完整包 `0.3.0-dev.stateless61`，SHA-256 `e7d1f4e66551b2d4c26a29fe26bfb31f5bbb081fc46e31448ce4228ed696a414`。核对清单中 1,430 个文件的长度和摘要通过。

- 本机执行 [windows_guardian_binding.py](../../Tests/Deployment/windows_guardian_binding.py) 加解包目录，使用随机未注册服务名、真实服务 SID、回环健康地址及包内授权函数。两轮进程启动、暂停、授权、撤销通过。六次普通用户管道访问均返回错误码 5。未注册或操作本机服务。
- `--guardian-agent-live` 加包内 Agent 路径，独立普通管道上认证读取、客户端中断后 64 次并发状态读取、故障工作负载事件重放与确认通过。另通过 Guardian 读取、事件告警和监护回归。管理员服务管道认证、真实服务卸载与重装仍需在虚拟机验收。

## Windows 独立程序和卸载交接的本地验证

[发布测试](../../Tests/Deployment/WindowsGuardianProgramChecks.ps1) 和[交接测试](../../Tests/Deployment/WindowsGuardianHandoffChecks.ps1) 在 PowerShell 7 与 5.1 通过。使用真实临时文件、独占读锁、配置摘要、原子发布和目录清理，模拟服务管理器、进程及 ACL。覆盖锁定文件复用、同版本内容变动、额外目录、注册账户、命令行、配置变动、依赖平台的任务、运行中脚本、保留数据与清空后的交接记录。

[系统版整机脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 已增加保留数据和清空数据两种独立 Guardian 卸载、重装、PID 与配置摘要连续检查。虚拟机未连接，尚未执行这两项实机流程。非管理员本地验证不计入 SCM、系统权限或独立任务实测。

## 62 版 Guardian 交接回归

两种完整包同时包含 Core 的认证探测、安装器和 Guardian 更改。ZIP 清单的路径集合、大小及逐文件 SHA-256 均已核对。

| 0.3.0-dev.stateless62 | 文件数 | ZIP SHA-256 |
| --- | ---: | --- |
| Windows x64 | 1,430 | `e00b5bff1506b090331aafe3e5dda26e6aef296f60bf7be6a4ac0682292f52c3` |
| Linux x64 | 1,425 | `abd0ad4fd5399f5a929fdf4fe0c7017d64dd86f23a7db3f854d931c25520da6a` |

- Ubuntu 系统版以 [systemd 隔离启动](../../Tests/Deployment/linux_system_guardian_boot.sh) 运行[真实服务验收](../../Tests/Deployment/linux_system_guardian_live.py)。环境中伪造的停用状态和错误管道未覆盖文件配置，明确禁用的端点返回 70。未决操作、依赖平台的任务、隐式停服、混合移除和服务注册漂移均在停服前阻断。原负载跨三个监护周期持续写心跳。保留与清空后均接回原 Agent 和原子进程，错误端口被拒绝。宿主 Server、Guardian、Docker、Nginx、Squid 主进程未变，宿主仍运行 59 版。
- Ubuntu 个人版使用临时 XDG 根、`true --authenticated` 及实际启动器。保留和清空两次交接均保持 Agent 和子进程，原号重查不重复卸载。离线故障及恢复投影成一条已解决告警。保留重装身份连续，清空后旧令牌失效、告警库重置，外部书签和 Guardian 工作负载密文恢复，工作负载按停止态恢复后显式启动。临时实例已卸载。
- Windows 本机对包内 Agent 重跑 61 版两组测试，另验证正确、错误、禁用三种配置和环境隔离。桌面服务器中心回归通过，包含本机二次状态核验与保留目录预览。Windows 启动器选择组合和保留参数校验通过。Android 2,026 项单元测试通过，设备测试编译通过。Windows 虚拟机 SSH 仍超时，ADB 无设备，未计入整机或跨端界面验收。

## 64 版本地独立卷的创建、删除与回查

Linux x64 完整包 `0.3.0-dev.stateless64`，SHA-256 `ac10c12c3875cd360cfc5393f199e9acbe0151872fb3938c0338a84829928eed`。本轮修改 Core 端点、共享协议和主库第 32 次迁移。Ubuntu 系统版从 59 升级到 64。升级前后离线数据库检查通过，原 Docker、Nginx、Squid 主进程未变，订阅定时器保持启用且活动，独立到期进程稳定。

- [隔离引擎验收](../../Tests/Server/container-interruption-live.py) 使用与 56 版相同的 `--private-resources` 方式。对专用空卷验证了普通标签、保留标签、篡改、驱动、同名替换、已创建容器引用和旧路由 405。分别在创建和删除得到引擎确认后阻止终态写入，强停 Core，验证密文、停用与清空保护、反向操作被拒绝、回查结案和重复提交无副作用。另一次中断后替换同名卷，原操作保持未决，替换卷未被删除。隔离环境退出后宿主原服务 PID 未变。未消除外部进程在最后一次检查与按名称删除之间替换卷的风险。
- [登录态检查](../../Tests/Deployment/linux_system_authenticated.py) 通过 15 组读取、直接卷写入退役、无效卷名拒绝、`--docker-handover` 双会话切换、刷新和注销及 `--container-live` 七项独立容器操作。宿主卷数量与 CLI 一致，为零，未对宿主卷执行写入。
- 服务端 10 组、ServerModules 全套、桌面 Docker 和对话框回归通过。Android 2,027 项单测均通过，设备测试编译通过。Windows 虚拟机 SSH 超时，ADB 无设备，本版未验 Windows 和平板直连，也未验第三方卷驱动。

## 65 版按完整镜像 ID 删除与中断恢复

Linux x64 完整包 `0.3.0-dev.stateless65`，SHA-256 `0ba6c857c87e09c053e3f10ac33ecbbd067f6747aafe76883413cdbb3ddfa243`。Core 注册、共享协议和主库第 33 次迁移需要整包升级。Ubuntu 系统版从 64 升级至 65，升级前后离线检查通过，Docker、Nginx、Squid 主进程未变，订阅定时器活动，独立到期服务运行。

- [私有 Docker 验收](../../Tests/Server/container-interruption-live.py) 在 `--private-resources` 模式导入空镜像。旧 DELETE 返回 404。短 ID、别名、非小写、强制删除、标签不符、增加标签和创建未运行容器的引用均被拒绝。解除引用后，在引擎确认删除与最终状态落盘之间注入故障并强停 Core。核对加密未决记录、禁止清空和停用，再以同一标签导入不同 ID。重启后原号查询确认原镜像已删除，重复请求没有移除替换镜像。网络和卷中断回归通过。隔离环境已清理。
- [系统版登录态检查](../../Tests/Deployment/linux_system_authenticated.py) 覆盖 15 组读取、旧接口下线、短 ID 拒绝、双会话控制权与注销、独立容器七种操作。宿主 3 个镜像与 CLI 计数一致，未删除宿主镜像。未测无标签、仅摘要及多架构镜像。
- 通过服务端 10 组、ServerModules 全套、Windows 临时数据库卸载预检、桌面 Docker 及对话框回归。Android 2,028 项单测通过，设备测试编译通过。未计入 Windows 和 Android 真机直连。

## 65 版独立到期服务与真实 Helper

使用上一节的 Linux x64 65 版原包，未重新构建生产程序。需要一并安装系统服务、Helper、Core 和独立到期工作进程。宿主已有停用的 sing-box 注册，本次仅在 Ubuntu 私有 systemd 启动环境内操作。网络命名空间只有回环接口，没有默认路由。测试源站地址也只绑定到该接口。

[验收程序](../../Tests/ManagedRuntimes/ProxyOfflineExpiryChecks.cs) 通过现有夹具预置受管归档和两份临时授权。工作进程通过正式的状态目录、授权头和数据保护密钥访问凭据。安装后的 Core 停止，独立服务以非 root 账户经 Unix 套接字调用正式 Helper。两份授权最初均能通过真实 VLESS/TLS 访问隔离源站。到期后旧连接被关闭，旧授权的连接不能到达源站，保留授权继续转发。原生服务的已加载配置摘要与候选一致，受管修订只增加一次，Helper 已提交回执同时匹配原配置和新配置。Core 再次健康后保留同一进程、修订和回执，两种凭据的实测结果不变。

复验在仓库根发布 `Tests/ManagedRuntimes/RelaxKonOS.ManagedRuntimes.Tests.csproj`（Release、linux-x64、自包含），将发布目录作为 `check/` 打入 tar.gz。本次测试工具包 SHA-256 为 `21992d5acc2ed799b37499e9d3a5a52395b54eb17393b1b18b4ab47038bde44b`。在 Ubuntu 使用 [私有启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 及其[检查程序](../../Tests/Deployment/linux_system_expiry_boot.py)，以 root 传入 `<systemd-nspawn> <发行包> <发行包摘要> --managed-expiry <测试工具包> <sing-box-1.14.3-linux-amd64.tar.gz>`。脚本核对固定上游归档摘要 `e2bdf179c15a3652955dc44867e33ca0965c9c9b91b34267dcc5a5d639a5feee`。该测试未经过发布源下载、账户界面签发、整机重启或跨机密钥恢复。Windows 本机另跑 ProxyServer 临时库和进程恢复回归通过。

使用同一 65 版包在第二个全新隔离实例复跑 Guardian 交接。保留与清空两次交接后原工作负载和 Agent 持续运行，服务单元漂移、未决容器操作与错误端点被拒绝。两轮测试结束后，宿主的 Core、Guardian、Nginx、Squid 和 Docker 主进程号均未变，宿主 sing-box 仍未启动。

## Windows 已安装编辑器重开与并发写入

- 执行 Tests/Client/verify-editor-roundtrip.ps1。使用 Release 包安装到测试目录，Avalonia Headless 运行窗口，回环 HTTP 使用用户模式文件端点和测试认证。另在原生 Windows 窗口运行记事本焦点检查。
- Notepad 和 CodeEditor 均通过条件写入、模拟中断 503、写入后丢失回执和外部改写冲突 409。关闭冲突窗口后重开，读到外部版本，按该版本继续保存成功。Git 编辑器通过写入、中断、回执丢失和冲突检查。
- 两个进程交替由记事本或代码编辑器先保存，两轮均为一次 200、一次 409，草稿保留。并发另存为仅创建一个与获胜方内容一致的文件。
- 本次包 SHA-256 为 Notepad c7ebde357be5144e2ba43d5eb0536751b1705d3319cad8119ea8a5e286a903ae，CodeEditor 1720f3b616486cef6b8a3d061d2800de778a63d25fc20a7475b6c1b7a374a928，Git 31ef9b052ced5997541aec32dc44b8508b24711b5e3e896532f5c8824b839d6a。

## 65 版 LinuxUser 清空重装与 Windows 原生文件窗口

- 测试对象为 65 版 Linux 发行包，SHA-256 为 0ba6c857c87e09c053e3f10ac33ecbbd067f6747aafe76883413cdbb3ddfa243。以临时 HOME 和 XDG 目录非特权安装。部署引擎和安装身份属于验收对象，因此使用整包。未更改常驻系统版。
- 在 Windows 构建 Release 版 WindowPreviews.Tests。通过已核验主机身份的 SSH 通道启动 [Linux 检查](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，参数为发行包路径、摘要、false 和 --desktop-files。由 [Windows 控制器](../../Tests/Deployment/desktop_file_sessions.py) 连接标准流。两轮均经 PAM、Unix 套接字对端校验和实际 HTTP 端点。Windows 使用原生 Avalonia 窗口和应用入口，测试会话与只读桥接器转交目录、下载和内容响应。本项不覆盖桌面登录界面、直接网络传输或文件选择器。
- 首次读取后注销，刷新返回 401。清空重装后安装 ID 和身份摘要均变化，旧访问令牌访问 auth/me 返回 401。依据[登录契约](RelaxKonOS.Login.md)，单独注销时访问令牌自然过期，实测此时 auth/me 仍返回 200。
- 再次登录后先逐字节比对原三个文件，再从系统改名、换图和修改文本。另起 Windows 进程，Explorer 只显示改名后的新条目及另两个文件，ImageViewer 由 120×60 变为 180×60 且关窗释放图像，Notepad 和 CodeEditor 均从 first revision 变为 second revision 且无未保存标记。第二轮注销后刷新同样被拒。测试实例、临时主目录和上传目录已清理。

## Windows 应用包安装中断与组件中心

- Release 版 WindowPreviews.Tests 的 --component-center-only 运行[双进程检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/StagingInterruptionChecks.cs)。在临时虚拟系统盘安装 1.0.0，子进程实际解压 2.0.0，在联合部署核验回调处等待。另一管理器启动后旧版本路径不变、子进程和已解压程序集仍在。
- 强停子进程后再次启动，清除已中断的暂存目录和锁文件，未标记和标记不匹配的目录保留。旧版本仍能发现，重试后新管理器读到 2.0.0。此次未连接真实部署后端，未验证切换指针后掉电。
- 同轮应用包目录、模拟远端来源及签名部署恢复、组件中心三语言双主题均通过。登录对象固定在同一测试会话内，另跑 --tailscale-scope-only，确认真实的会话切换仍被拒绝。

## 76 版组件中心原号回查与系统版升级

Linux x64 完整包 0.3.0-dev.stateless76，SHA-256 为 31e515b872fc9d98eed4f8df40fcd8087b125865f622f9e1ee8ad1e8cb1f5219。改动涉及系统 Helper 的 IPC，单独更换模块无法验证此路径。见[复现步骤](../../Tests/Client/RelaxKonOS.Installation.Tests/ComponentCenter.HostAcceptance.md#ubuntu-私有-systemd-启动环境)。

- 65 版私有实例首次安装的宿主操作与 Helper 台账均为 Succeeded，但任务收到 NeedsRecovery 和 task.domain_recovery_required。回查使用的原操作号已被通信层占用。修正后仅放行该运行时的查询复用，写命令仍受原限制。Windows 本机受管运行时测试宿主运行成功，含 35 项生命周期边界、106 项配置事务和 29 项提交后实测检查。下载代理的专用 CA 探针在此机跳过。
- Ubuntu 私有 systemd 环境运行 Linux 桌面 ViewModel 与真实 HTTPS、PAM、sudo 资格、TaskPlan、Helper 及签名来源。正式客户端程序集在无图形界面的测试宿主中运行。94 项检查通过。按实测修订及版本依次为 6 安装 1.13.21，12 更新 1.14.3，18 修复 1.14.3，24 回退 1.13.21，30 保留数据卸载，36 重装 1.13.21 且配置身份一致，42 清空卸载。每次均核对原回执、不可变提交证据和实际状态。最终无待恢复操作。
- 重启私有 Core，用新客户端和新登录重开七份历史任务，28 项检查通过。登录后只允许 GET。另起私有系统验证排队取消和下载 65536 字节后取消，27 项检查通过，原任务身份、重复取消修订及取消回执一致。临时源停用，隔离实例及上传目录已清理。未验证 Windows 管道与切换后的晚到取消。
- 常驻 Ubuntu 系统版从 65 升到 76，安装身份核对和升级前后清空预检通过，Docker、Nginx 和 Squid 主进程不变。独立到期服务正常，订阅计时器启用。登录复验 15 组读取和旧接口拒绝，Docker 与 CLI 计数一致。防火墙停用、SMB 共享不可观察、MySQL 缺连接凭据。常驻宿主未执行 sing-box 安装。

| 实测程序集 | SHA-256 |
| --- | --- |
| RelaxKonOS.PrivilegedHelper.dll | 37c1fbfb74e8cd3f530e8abb729c8522fdee96f6bad84c54a43ff1d2c1fd1e8a |
| RelaxKonOS.Server.dll | 36d2d63924f3908195e5f50518091b5d54acd9d387624e4f08ec97e32b1bd89d |
| RelaxKonOS.Client.dll | 49df067d1f6a10fcbaa8585bb8d7226418b4585d875b05c03d050d534af1a1e9 |
| RelaxKonOS.Installation.Tests.dll | e45db4e2d9ad6a7ba8de690e4ca098f6b82a534033c6174da9d99927f86d9557 |

## 77 版工作区接管、注销和个人版恢复

Linux x64 完整包 0.3.0-dev.stateless77，SHA-256 为 096faa7d62c2472337f523d852fbfae038ecf6a1ea0fd6b15c096ca5e31b54e1。授权策略由 Core 注册，因此系统版和个人版均使用整包。Windows 本地会话、观察、防火墙边界与中断恢复、Docker 观察、Tailscale 专项及独立套件、ServerModules 通过。

- Ubuntu 私有系统版复验组件中心七步变更 94 项、重启只读观察 28 项。常驻系统版从 76 升至 77，清空预检、服务健康、订阅定时器及独立到期进程通过。Nginx、Squid、Docker 主进程未变。登录复验 15 组接口，防火墙仍停用、SMB 共享仍不可观察、MySQL 未提供连接凭据。
- [系统版双设备脚本](../../Tests/Deployment/linux_system_authenticated.py) 使用 --docker-handover。接管后原控制端仍可读取 Docker 清单、防火墙规则和策略、Tailscale 状态、Squid 状态、隧道实例、SMB 状态、MySQL 实例、告警、应用部署目录与 sing-box 组件观察。原令牌和刷新后的观察者均被拒绝执行 Docker 管理、防火墙评审及回执查询、Squid 管理回查。两个会话分别注销后，上述 11 个入口逐一返回 401 或 403。只覆盖这些端点及其具名授权策略，未向宿主防火墙写规则。
- [个人版](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 启用 Guardian、--authenticated 和发行包启动器，四次 PAM 登录通过。核验停服期间心跳、告警去重和恢复、保留与清空后复用同一子进程、启动器同号重放、未决卸载阻断。清空后旧令牌与工作区被拒绝，偏好与注册表重置，原文件和仓库仍可打开。外部密钥恢复书签和禁用的 Guardian 定义，显式启动通过。

## 77 与 76 版 Guardian 交接保护

使用上列两个已校验的 Linux x64 完整包。发行引擎检查保留的执行程序是否与准备安装的程序相同。仅验证不同程序被拒绝，以及匹配版本重新接管。

- [个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 在 true、--authenticated 和启动器路径之后追加 76 版 ZIP 路径及其 SHA-256。Ubuntu 上用 77 版安装器在保留和清空后分别尝试安装 76 版，均返回 64 并明确拒绝程序差异。安装记录、配置、Guardian 归属、IPC 密钥与程序摘要不变，未创建 Server。原进程持续响应，子进程心跳增长。随后 77 版接回、两次卸载回执重放、四次 PAM 登录及加密恢复均通过。
- [系统版隔离启动](../../Tests/Deployment/linux_system_guardian_boot.sh) 传入 77 版包与摘要，再指定 --guardian-mismatch 和 76 版包与摘要。Ubuntu 私有 systemd 中保留和清空后的 76 版安装均返回 66。候选版本会暂存，current 未建立，Core 未启动，交接标记、服务单元、认证配置、程序与注册摘要及安装记录不变。原 Agent 响应 IPC，心跳来自同一非特权子进程，77 版再次接管成功。保留期间另验三个监护间隔，清空后另验更换监听端口被拒。最终卸载清空，宿主服务 PID 不变。

## 79 版防火墙读取收口

0.3.0-dev.stateless79 Linux x64，SHA-256 为 a24aaf40b6279f28a2a2950c64132f80fad6793f37f7ea22a6fb6ffb801075e2。变更涉及 Core 路由和共享协议，在 Ubuntu 将系统版从 77 整包升级至 79。预检、激活与停服任务服务检查通过，Docker、Nginx 和 Squid 主进程保持不变。

- Windows 上 ServerModules 完整套件通过，验证启用与停用模块时旧路径均为 404，原生策略观察可唤醒已释放模块。性能探针编译通过，未重测性能基线。
- [登录验收](../../Tests/Deployment/linux_system_authenticated.py) 确认原 GET firewall/status 返回 404。rules 和 policy 均为 200，UFW 停用，规则不可用，策略保留一个停用配置，禁止评审。双设备复测 11 项读取、接管、管理拒绝和注销撤权。未改宿主规则，未验证断连自动恢复。SMB 共享不可观察，MySQL 仍缺连接凭据。

## 80 版防火墙模块与 Helper 只读边界

0.3.0-dev.stateless80 Linux x64，SHA-256 为 fd1152ba695824d6aa444cea43550b6f986f31a89652a3eb7b9b2186cb43aa66。本次修改共享命令、执行模块接口、Core 注册与 Helper，须同步部署完整包。原有指令编号不重用。

- Windows 开发机通过 Server 八组专项、ServerModules 全套、桌面防火墙专项和签名包加载。每个平台各验证 100 代执行上下文回收、未完成任务保护和取消后释放。Windows 本机只读观察得到 777 条规则、3 个配置文件，只有应用和服务过滤器可核实，按部分覆盖处理。Windows ModuleHost 实机套件仅编译，未连接虚拟机。
- 运行 [私有 systemd](../../Tests/Server/run-squid-systemd-linux.sh) 的 ufw 场景，使用包内 payload/linux。启动探针改为未登录 GET firewall/policy 返回 401，登录后旧 status 返回 404。[独立检查](../../Tests/Server/ufw-systemd-live.py) 用带关联号的单次 Helper 请求验证读取成功、混入路径被拒、12 个旧指令全部以 64 和 InvalidRequest 拒绝。原始规则文件未变。
- 隔离系统中非 root Core 使用实际 Helper 套接字。核验停用、启用、规则冲突、重排失效、缺授权时禁止派发，另用独立对端核验 TCP 放行与阻断、模拟管理连接中断和外部撤销规则后恢复。宿主规则文件摘要及服务主进程未变。产品没有自动恢复执行器。
- 常驻 Ubuntu 79 升 80，预检、健康、独立到期和订阅定时器正常，Nginx、Squid、Docker 主进程不变。登录复查原生读取和旧接口拒绝，UFW 仍停用。接管与注销后复核 11 个观察入口通过。临时上传目录已清理。

### 80 版宿主卸载预检复查

- 使用当前发行包中的 uninstall-relaxkonos.sh，SHA-256 为 9b8765fa9a18c351bbf71dceb88a58456bfd8c5dcc1bfe778453feb48faac4d1。指定当前安装身份，保留和清空两种模式最初都因残留的 relaxkonos-sing-box.service 返回 66。
- 单元文件 SHA-256 为 936465f3bbef490a6d0c1abfb09ba04effbce63defb56e6cd536129a126210ba，与 [SingBoxOperations](../../RelaxKonOS.PrivilegedHelper/SingBoxOperations.cs) 的固定路径 Linux 模板逐字节一致。已验证 root 所有、单一硬链接、无覆盖配置、无反向依赖、停用、无进程和待运行作业。程序目录、受保护状态和授权头均不存在。
- 人工将该文件移至 /root/relaxkonos-orphan-80/relaxkonos-sing-box.service，父目录权限 0700。重新加载 systemd 后已确认该单元未注册。两次预检均进入确认提示，回答 n 后返回 0。Server、Helper、Guardian、独立到期服务、Nginx、Squid、Docker 的主进程不变，登录复查通过。未更改产品卸载保护，未执行本轮宿主卸载。

## 83 版镜像拉取与中断回查

Ubuntu LinuxSystem 从 80 升级至 0.3.0-dev.stateless83，Linux x64 包 SHA-256 为 0e026f04f3397a8eee671fc5cf42e5a641414c52052e74ae5b4bc44e369efede。Core 新增迁移 34、评审路由和加密操作记录，需整体部署。宿主 [登录验收](../../Tests/Deployment/linux_system_authenticated.py) 覆盖 15 项，旧 images/pull 返回 404，非法引用返回 400。容器、镜像、网络、卷数量仍为 2、3、4、0，与 CLI 相符。权限验收覆盖 11 项，受限角色无法评审、提交或查询拉取，两端均注销。

[隔离测试](../../Tests/Server/container-interruption-live.py) 的 image_pull 使用私有 systemd 环境、Docker 29.8.2 和回环临时 Registry v2。测试镜像为空，未启动容器，宿主引擎未拉取。非法仓库、客户端指定镜像源、未确认、篡改计划均在请求仓库前被拒绝。

1. 按标签拉取，拦截 SQLite 最终回执写入，HTTP 返回 503。CLI 已看到镜像，加密记录已保存引擎确认。强停 Core 后清空预检退出 66，禁用 Docker 启动也被阻止。
2. 重启后未结案期间删除镜像返回 409。以原操作号核对本地 RepoDigest，查询和重复提交取得同一核实结果。仓库请求数未增加，清空预检恢复为 0。
3. 评审后移除标签使原计划失效。另按摘要拉取并核实。网络、卷和同标签镜像替换回归通过。

Windows 桌面清单、弹窗及回执丢失后原号查询通过模拟传输验证。未覆盖需登录的私有仓库、外部镜像源或平板操作。引擎未给出可信确认时仍保留待核实状态。

## 84 版镜像拉取的失败回执

Linux x64 包 0.3.0-dev.stateless84 的 SHA-256 为 38938c41d4515f39fd0ccc2391ce7b08a8b2efde04e52822b1ac6be9ad473c8c。用 [私有引擎脚本](../../Tests/Server/run-container-interruption-linux.sh) 的 --private-resources 模式复验。回环测试仓库缺少清单时，本机 Docker 29.8.2 在进度开始前返回 500。清单存在但镜像层缺失时，Engine 在 200 进度流末尾给出一致的错误和错误详情。

两次经 Core 的请求均返回 refused 和 docker.image_pull_refused。CLI 查不到对应标签，原号查询和重复提交收到相同回执，仓库请求数不增加，清空预检均为 0。恢复镜像层后重新评审，得到新操作号。拉取后强停 Core、摘要回查、网络与卷中断回归均通过，宿主五项服务主进程未变。截断帧、错误帧相互矛盾、成功帧指向其他镜像或回读目标变化只做了服务端自动测试。

## 84 版卸载保护、重装和宿主接入

使用上一节同一发行包。七类 Docker 未决记录分别为 Compose、容器、网络删除、网络创建、卷、镜像删除和镜像拉取。每次只向隔离测试数据库提交一条模拟占用，再单独清理。这里只检验卸载前置检查，真实加密回执另见各资源的中断试验。

- [LinuxSystem](../../Tests/Deployment/linux_system_guardian_live.py) 在私有 systemd 启动环境中，七次带保留 Guardian 的清空请求均返回 66。Core 和 Guardian 的 PID 未变，没有生成分离标记。保留重装和清空重装均接回原 Agent 和子进程，卸载期间跨三个监护周期的心跳连续，端口不匹配拒绝激活，最后清空测试安装。宿主五项服务 PID 未变。
- [LinuxUser](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 在临时 HOME 下经 Launcher、PAM 和独立 Guardian 复验。七次清空均返回 66，随后状态检查成功。四次登录覆盖停服故障与恢复合并为一条告警、保留重装与显式清空、旧凭据失效、加密书签和禁用状态的 Guardian 定义恢复、重新打开原文件和仓库。
- [Windows PowerShell](../../Tests/Deployment/windows_purge_checks.py) 使用本机编译的检查程序和临时 SQLite WAL。七种操作均验证保留、未决清空阻断和结案后放行。首次清理临时 DLL 遇到共享冲突，已清除该临时目录，增加限时清理重试，复跑退出 0。仅运行预检函数。未在 Windows 虚拟机执行 84 版卸载。
- Ubuntu 宿主从 83 升级至 84。变更在 Core 内部的引擎响应解析与回执生成，需更新 Server。安装 ID 校验、升级前后清空预检、订阅定时器与独立到期执行器均通过。Nginx、Squid、Docker 的主进程未变。登录核对 15 项，Docker 数量与 CLI 一致，两个会话的控制权切换和注销撤权复核 11 条读取路由。UFW 未启用，SMB 无监听，MySQL 无凭据，未据此判定写入或数据库连接通过。

## 卸载预览与平台数据库路径

服务器中心本机 Windows 读取器、Windows PowerShell 采集器和 Linux 采集器均只核对文件类型。Windows 本机运行 ServerCenter 测试的 --uninstall-preview-only，锁定数据库、缺失数据库、辅助文件是目录、远程采集脚本、四种模式的启动器和引擎摘要检查通过。Windows 远程采集使用本机临时路径和标准输入，未连接虚拟机。

Ubuntu 普通账户运行 [Linux 预览测试](../../Tests/Deployment/uninstall_preview_linux_checks.py) 全部 16 项通过。在 /var/tmp 临时 HOME 下，主文件缺失、主文件或辅助文件为符号链接或目录时均报告阻断。文件权限为 000 的普通文件仍可核对类型。Ubuntu 系统版 84 在本机执行采集器，识别到已知卸载引擎和平台数据库，五项元数据阻断标志均为否。未读取数据库内容，无法据此判定不存在未决事务。

## 86 版组件清理必须显式选择

Linux x64 0.3.0-dev.stateless86 包 SHA-256 为 a6dc00cc15666a5e9ab2de4dff6b06d62c3d19338e0b1494f1a322529a550b73。变更位于 Server 进程入口和维护命令，使用整体发行包。

- [LinuxSystem 私有启动](../../Tests/Deployment/linux_system_guardian_live.py) 和 [Windows 本机临时副本](../../Tests/Deployment/windows_purge_checks.py) 都运行实际 Server 程序。仅环境变量指定清理、遗漏清单、空清单、末尾空项和重复参数均返回 64，未创建额外目录或清理回执。Linux 私有环境的 Server、Guardian 仍为原进程。七类 Docker 未决阻断、三次监护周期和两种重装接回回归通过。
- 私有 systemd 中保留环境变量指定的其他数据根和 FRP 清单，在卸载脚本中只选择 mihomo 并清空测试平台。外部回执仅含 mihomo，检查成功，未写额外数据根。此场景没有安装 Mihomo，仅验证残留检查和组件隔离。Windows 的显式选择、失败后保留、成功回执与目录联接保留测试使用独立目录和模拟维护调用。
- 桌面 ServerCenter 128 组选择和摘要核对通过。Windows 本机卸载弹窗切换至清空后刷新两次仍显示不清理组件，未自动确认或产生操作编号，取消检查两次后仍保持未确认。服务端 15 组非空显式选择、非法输入、P5 计划与宿主存储测试通过。
- Ubuntu 宿主按原安装 ID 从 84 升级至 86，未选择清理任何宿主组件。清空预检、订阅定时器、到期执行器、15 项登录检查和 11 项跨设备权限核对通过，原 Nginx、Squid、Docker 主进程未变。未验证 Windows 虚拟机的完整 86 版卸载，未验证模块进入恢复模式时的拒绝分支。

## 87 版 Windows 嵌套数据库保护

Windows x64 包 0.3.0-dev.stateless87 的 SHA-256 为 17117adc89a673fb0950135da2156a234ebdc318fb636b3c0441e0627b79b7c6。核对 ZIP 中的卸载器、Server EXE 和主程序集与待测发布目录逐字节一致。卸载器的 CRLF 版本 SHA-256 为 9303d30c5ea3bf0e5ec165058316bb2c968652118ad376280beb4391fa0d7f9b，桌面同步核对 LF 和 CRLF 版本。

- 使用 [预检脚本](../../Tests/Deployment/windows_purge_checks.py) 的 --bundle 参数指向该发行目录。独立临时目录中验证了数据根的 databases 和 server/databases 两个位置。保留时放行，清空时拒绝，原文件字节不变。移走测试目录后清空预检恢复通过。旧跳过参数已移除。七类 Docker 未决记录、缺失和损坏的数据库、维护入口五种非法调用均通过。
- Windows 预览本机读取和标准输入 PowerShell 脚本识别两个位置，128 组组合、安装与卸载弹窗回归通过。另行验证保留重装的目录联接、模拟组件回执与 Guardian 交接。
- 已扩展 [两种模式的虚拟机验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)。本轮虚拟机 SSH 超时，未执行该版本整机卸载。预检无权证明实际停服时序或最终删除期间不存在外部并发更改。

## 88 版未决任务与平台清空

0.3.0-dev.stateless88 的 Linux x64 Server ZIP SHA-256 为 dc6899b3526fd61becd3fedca4737b638b09aa09c3cd843ef6c05b8a1697346e，Windows x64 为 e66daad2d0419b6882153106c427dc11a78bedb9080ae5ddb27e803d1536076d。预检属于 Core 维护入口，需更新整套 Server。

- [LinuxSystem 私有 systemd](../../Tests/Deployment/linux_system_guardian_live.py) 依次注入仅领取时段、尚未提交草稿意图的订阅，以及未决数据库备份。执行 --remove-data --keep-guardian 均返回 66，Server 与 Guardian PID 未变，未发生交接。七种 Docker 阻断、三次监护、保留及清空重装接回、无效清单与单选 Mihomo 的残留检查回归通过。
- [Windows 临时目录](../../Tests/Deployment/windows_purge_checks.py) 运行发行程序和卸载器预检片段。覆盖 WAL 中未决领取、备份摘要损坏、已完成领取、两处嵌套目录和五类无效维护调用。未运行该版虚拟机整机卸载。
- 两平台的未决行由测试构造。另用实际 EF 领取接口测试延迟建表、状态转换和同名视图替换，宿主存储、观察、PostgreSQL、订阅恢复、订阅边界及 P5 六组通过。仅已完成并有合法摘要的备份或明确失败的备份可通过此项检查，未验证备份文件可恢复性。
- Ubuntu 宿主从 86 更新至 88，安装身份延续，清空预检和独立执行器检查通过。15 项登录检查及两个会话的 11 项观察权限交接通过。Docker 与本机 CLI 同为 2 个容器、3 个镜像、4 个网络、0 个卷。UFW 未启用，SMB 不可用，MySQL 无凭据，本轮未验证这些应用的实际写入。

## 89 版订阅下载中断

Linux x64 Server 0.3.0-dev.stateless89 的 SHA-256 为 b38fdb6243ba8cc7f81facccaa7caf343ae7dd0e3ebbbb28e8e605d19d753953。变更涉及内置 Proxy、Core 调度与宿主 SQLite 事务，故更新整包。Ubuntu 系统版从 88 升级，清空预检、独立执行器、15 项登录检查及 11 项双会话权限核对通过。

- [私有 systemd 实测](../../Tests/Server/subscription-systemd-live.py) 使用安装后的程序和定时服务、五个临时 HTTPS 订阅源与校验过的 Mihomo v1.19.30。确认源已收到请求、数据库处于下载阶段后强制终止停服执行器。保留授权，连续两次调用独立命令均返回 75，原操作号唯一且状态为 Failed，没有写入意图。源只收到初次导入和中断时的两次请求，原草稿逐字节不变，未激活。
- 停服后由一次性服务完成另一订阅，原时段复查不重取。下载中改动文件、撤回授权均阻止替换。在线接回后处理另一项，重启后五个草稿均未激活，宿主原服务 PID 未变。未模拟主机断电，也未验证在强制退出后撤回授权的恢复。
- 实际 SQLite 测试覆盖执行器不匹配、预留失败时事务回滚、下载关闭与写入互斥、同一时段重领拒绝和冲突意图保护。宿主存储、观察、PostgreSQL、订阅恢复、订阅边界和 P5 六组通过。

## 90 版撤销订阅授权后核对中断下载

Linux x64 Server 0.3.0-dev.stateless90 的 SHA-256 为 20220df1e0c9a8c17e3af7e381579dc34b1e44709933635f77122d1459c43f23。新增 Core 维护入口，Ubuntu 按原安装 ID 从 89 更新整包。系统清空预检、订阅定时器、到期执行器、15 项登录检查和 11 项双会话权限检查通过，第三方进程未重启。

- [私有 systemd 实测](../../Tests/Server/subscription-systemd-live.py) 对六个合成 HTTPS 源执行两次强制中断。保留授权场景与 89 一致。第二次中断后仍有授权时维护命令返回 78，删除授权后错配订阅和操作号均返回 75。仅原编号对首次返回 0，重复执行返回 75。数据库原时段为 Failed，原草稿字节不变，源只收到初次导入及中断的两次请求，未恢复授权。
- 缺少编号、格式错误和多余参数返回 64，Core 持锁时返回 75。原定时服务与在线接回回归通过。未验证外部 Proxy 模块、跨机恢复及 Windows 定时任务。

## 91 版系统 SMB 清理停服前拒绝

0.3.0-dev.stateless91 的 Linux x64 Server ZIP SHA-256 为 5fb55587f67076bec5f672fdd6bbdc9f247f08e03536cd0e5e5dc4e7e4f1a70b，Windows x64 为 9141088ea9c679a3c52eec49fc7908982f943506e020ac9891d21fcecc04a070。两个 ZIP 的卸载器与源码逐字节相同，Server 可执行文件与发布目录相同。安装引擎与桌面核验摘要一起更新。

- [LinuxSystem 私有 systemd](../../Tests/Deployment/linux_system_guardian_live.py) 保留时选择 SMB，清空时选择 FRP 与 SMB。两次均返回 66，Server 和 Guardian PID 未变，定时器仍活动，无分离标记与组件清理回执。七种 Docker 和两类任务领取阻断、跨三次监护、两次重装接回及单选 Mihomo 检查通过。未执行共享移除，当前维护入口无法完整核实所有共享与归属。
- [Linux 隔离文件系统](../../Tests/Deployment/retained_component_checks.py) 首轮 13 项有 7 项失败。测试账户 umask 为 0002，模拟的 Guardian 与备份控制文件允许同组写入。按实际安装权限设置测试文件后，13 项全部通过。此组模拟 systemd 与维护程序。
- [Windows 选择测试](../../Tests/Deployment/SelectiveUninstallValidationChecks.ps1) 验证 64 组启动器请求与 64 组预检，包括个人版跳过。91 版临时目录检查通过，含嵌套目录、任务、WAL 和七种 Docker 事务。桌面四种模式的脚本摘要、卸载预览与弹窗通过。Windows 虚拟机 SSH 超时，整机停服顺序未复验。
- Ubuntu 宿主按原安装身份从 90 升级，清空预检、独立执行器、15 项登录检查及 11 项双会话权限检查通过。未清理宿主 SMB，未验证不选 SMB 时跨共享的物理路径保护。

## 92 版模块恢复与组件清理隔离

0.3.0-dev.stateless92 的 Linux x64 Server ZIP SHA-256 为 9a018285a1157bb14ff7d621844cb4eade89493072f71b350817f1157839600e，Windows x64 为 9aa05d43ad0a7bd9f2ac19940f1544e1f40c0a334cb2aaef718870da9cbe39b2。核对了两份压缩包中的卸载器、Server 可执行文件与主程序集。因改动 Core 维护入口和卸载器，进行整包更新。

- [私有 LinuxSystem](../../Tests/Deployment/linux_system_guardian_live.py) 人工放置模块启动标记，选择 Mihomo 后保留、清空均返回 66。原标记与模块状态不变，Core、Guardian 进程仍在。移走测试标记后选择 Mihomo 并保留卸载，模块状态文件内容、文件号、所有者、权限及修改时间不变，也未创建启动标记。按原安装身份重装并清空通过。无实际 Mihomo 运行时，核对范围为残留检查与清理入口。三次监护与两种接回均通过。
- [Windows 临时目录](../../Tests/Deployment/windows_purge_checks.py) 运行预检与发行版程序。缺失目录未被创建，已有标记未被消费，无清理回执。模块禁用、启动失败、恢复和独占测试的 [模块恢复检查](../../Tests/ServerModules/ModuleRecoveryChecks.cs) 及恢复宿主共 42 项通过。另通过 7 组服务端检查、14 项 Linux 隔离脚本检查、Windows 选择与保留检查、桌面预览和弹窗检查。虚拟机未连接，没有执行该版 Windows 两种整机卸载。
- Ubuntu 宿主从 91 更新，保持安装身份。用 Server 账户在独立进程内指定普通和恢复模式分别得到 0、66，模块状态、进程和启动标记未变。未将正在运行的宿主切换到恢复模式。清空预检、15 项登录检查和 11 项双会话权限核对通过。该版模块预检仅覆盖显式组件清理。

## 93 版清空平台数据前联合核对

0.3.0-dev.stateless93 的 Linux x64 Server ZIP SHA-256 为 047a0654969b84a14e60fb14d84fbc136716536dcbd2e8431b0a852e8a1e7071，Windows x64 为 ad76bafca673c4027171bc16348208e35b837e5feef181798973baf983fcc04e。变更涉及 Core 的 check-data-purge 和模块操作读取，需更新 Server。两个归档中的卸载器、Server 程序及主程序集核对通过。

- Ubuntu 首轮空间不足，非特权用户可用空间为零。LinuxUser 未进入登录阶段，LinuxSystem 隔离启动健康检查失败。逐项比对本地 ZIP 中的发行清单、宿主文件摘要、数据链接、服务和进程引用，移除 58 份不再使用的 06 至 90 版测试程序，保留当时的 92 版与回滚版 91，以及共享数据目录。清理后可用空间约 33 GiB。用原包重跑以下两项。
- [LinuxSystem 私有启动](../../Tests/Deployment/linux_system_guardian_live.py) 在仅清空平台、清空且保留 Guardian、保留并选择组件、清空并选择组件四种情况下放置未决模块启动标记，均在停服前返回 66，未改写标记或模块状态。三次监护、两种接回、单选组件保留重装及最终清空通过。
- [LinuxUser 独立目录](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 模块标记与七类 Docker 事务分别阻止清空。四次登录、旧令牌失效、平台偏好重置、独立密钥与加密书签、禁用恢复 Guardian 定义、冲突拒绝、显式启动及原文件和工作树重开通过。保留与清空两次离线接回均维持原 Agent 和子进程。
- [Windows 发行程序与预检](../../Tests/Deployment/windows_purge_checks.py) 验证数据目录与程序目录的模块状态不能互相替代，缺失或未核实状态阻断清空。42 项模块恢复检查和 7 组服务端回归通过。未验证 Windows 最新版两种整机安装，ADB 未检测到平板。
- 宿主按原安装身份从 92 更新至 93。清空预检、定时器和独立到期执行器、15 项登录检查与 11 项双会话权限核对通过。发布包包含协调器的事务检查，后续仅选独立执行器时分步处理的规则测试未纳入此包。

## 95 版独立容器创建与未决事务

0.3.0-dev.stateless95 的 Linux x64 Server ZIP SHA-256 为 93b055316f4a17729a9b47feca249efda97d41257396661e3e9b4ed5d3d3817f，Windows x64 为 3cc9075bcd1b9b945259ae16efc2e41cafaf38f4ca3143ca77189da538b29f21。部署整个 Server 的原因是 Core 路由、共享协议、宿主数据库版本 35 和清空检查同时变化。

- Ubuntu [隔离 Docker](../../Tests/Server/container-interruption-live.py) 使用独立网络、守护进程、数据库及合成镜像。原创建入口返回 405，宿主路径、受管网络与卷、冒用标签、未显式赋值的环境变量、缺失镜像、确认后标签变化和更换环境变量均被拒绝。确认的容器处于 created，核对了原生命令、环境变量、端口和只读卷。阻断终态写入，强停 Core 后观察到加密未决回执，模块停用和平台清空均失败。重启后拒绝删除，换入同名新容器仍待核实，恢复原 ID 后结案。删除原容器后重交旧确认没有重建。
- 首轮脚本给合成镜像留下第二个标签，后续单标签删除评审返回 409。撤销该测试标签后使用同一发行包重跑，容器、镜像、卷及网络检查全部通过，宿主原服务进程号不变。未模拟整机掉电。卷没有原生不可变 ID，外部并发替换风险仍在。
- LinuxSystem 私有启动和 LinuxUser 独立目录均按八类 Docker 未决事务逐一阻断清空。系统版 Guardian 跨三次监护和两种重装继续工作。用户版四次登录、旧令牌失效、加密书签和禁用恢复定义、文件及工作树重开通过。Windows 发布程序及 PowerShell 在临时目录通过八类事务检查。系统版与 Windows 最初输出仍写七类，循环实际包含八类，已修正提示。
- [Ubuntu 宿主](../../Tests/Deployment/linux_system_authenticated.py) 按原安装身份从 93 升级至 95，Docker、Nginx、Squid 进程不变。预检、订阅定时器、独立到期执行器、15 项登录读取和 11 项双会话交接通过。宿主仅评审现有镜像，未确认返回 400 且无回执，未创建业务容器。CLI 与授权投影均为 2 个容器、3 个镜像、4 个网络和 0 个卷。UFW 未启用，SMB 未运行，未测试 Tailscale 登录。
- 服务端资源、应用目录和存储检查，桌面预览权限及弹窗测试均通过。Windows 虚拟机和 Android 平板均未连通，未重做新版整机安装与移动端实机操作。

## 96 版维护进程中断与停服前阻断

0.3.0-dev.stateless96 的 Linux x64 Server ZIP SHA-256 为 9ef999f4580d1579c8e1097af0d4a32de24fd0f5328974ab8a0d93479d425ecd，Windows x64 为 f553db8efe7b2e00a9eb5d84c30d027c367adc40314a5f8672385bffbbc8faff。维护入口和发行包内的卸载脚本均有变化，按整套 Server 验证。

- [Ubuntu 私有启动](../../Tests/Deployment/linux_system_guardian_live.py) 在两处部署路径分别放置未决记录，保留与清空均返回 66，Core 和 Guardian 进程未变。对无受管 Mihomo 的隔离环境执行足迹检查，监听到写入并关闭待处理文件后向该维护子进程发送 SIGKILL。原选择和权限 0600 保留，未发布成功回执。Core 启动后同选、改选、仅清空均在停服前被拒绝。
- 首次强停后的恢复检查在 Core 尚未确认就绪时收到模块状态拒绝。改为等到健康检查成功且启动标记消失，同一发行包完整重跑通过。仅在隔离环境核实未安装 Mihomo 后人工归档测试记录，再执行保留重装和清空。Guardian 经过三次监护与两种接回，模块文件内容、所有权和文件身份保持一致。未模拟存储掉电，未执行真实业务数据销毁。
- Linux 普通用户运行 16 项预览和 15 项隔离脚本测试。桌面 128 项组合、四种模式脚本摘要、Windows 本地与 SSH 元数据检查、安装弹窗和选择验证通过。Windows 测试脚本变量重名导致首轮中止，修正后使用同一发行包在临时目录验证两处事务路径、八类 Docker 未决操作和模块恢复保护。未进行 96 版 Windows 整机或 LinuxUser 重装。
- Ubuntu 宿主从 95 更新至 96，原安装身份、Docker、Squid 和 Nginx 进程保持，定时器活动且独立到期执行器重启计数为零。清空预检、15 项登录检查、11 项双会话权限交接通过。宿主未执行强停。后续协调器前次回执顺序和连续重试保护为单独的测试驱动变更，未纳入 96 版。

## 97 版防火墙回执与独立恢复顺序

0.3.0-dev.stateless97 的 Linux x64 Server ZIP SHA-256 为 96df5d41eab0007974d1708ca0de819091d7d4779682e373eeda525a73ea532d。变更位于 Core 的 HTTP 入口和加密操作记录，按完整 Server 部署。

- [中断测试](../../Tests/Server/RelaxKonOS.Server.Tests/FirewallCrashChecks.cs) 对规则、启停和默认策略分别强停八次。模拟执行器已恢复、Core 尚未记录写入确认时，凭原操作号、恢复修订和原值复验三条路径后结案。恢复期间收到过期的写入确认不会改判成功。缺执行器仍能按归属读原记录，不能派发新操作。宿主存储、只读、模块边界、恢复四组通过。
- [Ubuntu 私有网络](../../Tests/Server/ufw-systemd-live.py) 验证启用与停用、原生规则重排、同选择器冲突、旧接口下线、伪造提交被拒绝、未知回执返回 404。独立对端的允许、拒绝、模拟管理通路结果从 101 变为 100，外部删除测试规则后恢复 101，规则文件与测试前一致。宿主 UFW 两份规则摘要和五个服务的主进程未变。此项没有验证生产执行器自动恢复。
- Ubuntu 宿主由 96 升级至 97，保持原安装身份与 Docker、Nginx、Squid 进程，订阅定时器活动且到期执行器重启计数为零。15 项登录检查与 11 项双会话权限交接通过。停用的 UFW 未被启用，规则和策略的未知回执均返回 firewall.receipt_unknown，观察者无权回查。Windows 虚拟机 SSH 超时，ADB 未发现平板。

## 98 版防火墙模块停用保护

0.3.0-dev.stateless98 的 Linux x64 Server ZIP SHA-256 为 d80c37a9d08c62283afbdbec6b4f71ae077d64a52b206f8298c92eb4f8a90582。停用时模块执行程序集不会加载，本次修改 Core 启动检查和宿主存储，使用完整 Server 验收。

- [Ubuntu 私有 systemd](../../Tests/Server/ufw-systemd-live.py) 保持 Helper 与启用的 UFW，在隔离数据库注入一条合成未决记录，以防火墙模块停用配置重新启动 Core，进程明确拒绝启动。测试仅将该行标为结案后再次启动，Squid 请求进入认证，规则和策略路由均为 404。Helper 未退出，规则文件内容不变。未决标记用于测试停用判断，不代表真实回执已恢复。
- [模块清单](../../Tests/ServerModules/FirewallResidencyChecks.cs) 在未决和缺表时报告需要恢复，结案后解除，首次读取没有创建库文件，期间未加载执行器或调用 Helper。模块驻留和后台工作共 244 项通过。服务端存储、只读、模块边界和 24 个进程中断点通过，终态允许停用，未确认和仍需恢复继续阻断。伪装成操作表的视图同时被停用和清空预检拒绝。
- Ubuntu 宿主由 97 升级至 98，清空预检、15 项登录读取和 11 项双会话权限交接通过，原安装身份与 Docker、Nginx、Squid 主进程保持。没有在宿主注入未决记录或修改防火墙。未复测新版 Windows 与移动设备。

## 99 版无标签导入与九类 Docker 卸载阻断

0.3.0-dev.stateless99 的 Linux x64 Server ZIP SHA-256 为 c91cfe7aa9d7d63b9d02f549c4d005bd62122d8044d7b35e60cf5b76bdb7caf7，Windows x64 为 8f6cd996086aebcd35077259dd158686ed5a4350cf634ddcf77c8a7108d33dba。共享协议、Core 路由和宿主数据库迁移 36 同时变化，使用完整发行包。

- [Ubuntu 私有 Docker](../../Tests/Server/container-interruption-live.py) 通过 docker save 建立单镜像归档，移除原镜像后将同名标签分配给替换镜像。未确认和修改后的草稿均被拒绝。正式提交只加载原 ID，不带标签，未覆盖替换镜像。阻断最终写入后强停 Core，未决行仍在，清空、模块停用和同 ID 删除均被阻断。重新登录后通过原号回查结案，删除原 ID 后重放不会再次加载。网络、卷、镜像、容器与私有仓库回归通过。宿主现有服务 PID 未变。
- LinuxSystem 隔离启动与 LinuxUser 独立目录分别验证九类未决操作在停服前阻断清空。保留、清空与重装后 Guardian 接回通过。系统版维护进程强停后保留清理意图，用户版四次 PAM 登录验证旧令牌失效、恢复后的书签与禁用定义、文件和工作树。Windows 在临时目录用发布程序与 PowerShell 验证九类阻断，未在 Windows 实机加载镜像。
- Ubuntu 宿主从 98 升至 99，原安装身份与 Docker、Nginx、Squid 进程保持。清空预检、15 项登录读取、11 项权限交接通过。旧导入接口 404，无效归档 400，观察者不能评审、提交或查询导入。未导入业务镜像，未测试 Windows Docker Desktop、移动或桌面导入界面。

## 100 版镜像归档往返

0.3.0-dev.stateless100 的 Linux x64 Server ZIP SHA-256 为 b149a681c7b90e47eb2b837ce1f97bcb99f78b896612e6895398d0f9e88e7288。Core 与共享协议变更，需完整 Server 验证。

- [Ubuntu 私有引擎](../../Tests/Server/container-interruption-live.py) 导出合成镜像，核对配置摘要和标准化的三项 tar 内容。原镜像不存在后导出为 404。以先前导出的字节重新评审、确认、加载并再次导出，两个响应完全相同。标签、短 ID、大写 ID、额外参数和 Compose 归属均拒绝，成功响应禁止缓存。真实 docker save 的独立导入、原回执、中断、网络、卷和容器回归通过，宿主服务 PID 保持。
- [Ubuntu 宿主](../../Tests/Deployment/linux_system_authenticated.py) 从 99 升级至 100，原安装身份、Docker、Nginx 和 Squid 主进程保持，独立到期执行器运行，订阅定时器活动。清空预检、15 项登录读取和 11 项双会话交接通过。旧导出返回 404，短 ID 返回 400，观察者无导出权限。未读取宿主镜像归档。
- 服务端六组通过。归档实测是私有 Linux 引擎的单层镜像，未验证 Windows 引擎、压缩层、多平台清单或大镜像。

## 桌面镜像归档与连接权限

桌面在 100 版协议上共用本地归档检查，服务端在配置解析后仍独立调用归属检查。[DockerSubmissionChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/DockerSubmissionChecks.cs) 用内存 tar 和模拟选择器测试导出期间切换选中行、原行重新选中、上传前取消、评审内容脱敏、确认前撤权和响应超时后单次回查。SDK 只读授权拒绝导出、评审、提交和回查。桌面 Docker 对话框和清单两组、服务端六组通过。未操作真实系统文件选择器，也未将桌面连接到业务引擎导出。

## 105 版独立镜像构建入口下线

0.3.0-dev.stateless105 的 Linux x64 Server ZIP SHA-256 为 ed471f63e86035b64f31bedc5f5886525a3db57715649ef7a6d7fe905b2a11d3。改动涉及 Core、共享协议和应用部署，所以使用完整发行包。

- [私有 Docker 引擎](../../Tests/Server/container-interruption-live.py) 在 Ubuntu 隔离网络中登录后请求旧的服务器目录构建入口，返回 404。镜像归档往返、拉取、容器、网络和卷的中断与回查回归通过。宿主 Docker、Squid、Nginx、Server 和 Guardian 的主进程未变。
- 服务端九组回归及模块驻留 244 项通过。构建上下文测试验证应用和操作标识决定路径、缺少 Dockerfile 及嵌套目录均拒绝。未对模板生成的归档执行真实镜像构建。105 版只用于隔离验证，未升级宿主。
- Android [镜像归档](../../Client/RelaxKonOS.Client.Android/docs/features/DockerResources.md#镜像归档协议) 使用共享协议生成的合成样本和本机 HTTP 服务测试，Debug 单元测试 2035 项通过，仪器测试编译通过。未实测系统文档选择器和真实服务器间传输。

## 106 版 Linux 挂载别名检查

0.3.0-dev.stateless106 的 Linux x64 Server ZIP SHA-256 为 81242c23b33a217f34bb3b2015ec2bce4df4d5ef004d58e51a546653e6167153。改动在独立卸载脚本，使用完整安装包检查发行路径。

- Ubuntu [隔离 systemd](../../Tests/Deployment/linux_system_guardian_live.py) 将 Server 数据目录绑定到包含空格的其他挂载点后，保留 Guardian 的清空请求在停止服务和写入分离标记前以 66 退出。卸载挂载点后，正常保留和清空、重装与原执行器重新连接均通过。宿主服务 PID 保持。
- LinuxUser 首次 PAM 登录及 Guardian 离线事件通过，首次保留卸载失败。只读复查定位到两个 nsfs 挂载，来源为内核命名空间标识，106 版误当成相对路径拒绝。该版未部署到宿主。

## 107 版 Linux 两种安装模式

0.3.0-dev.stateless107 的 Linux x64 Server ZIP SHA-256 为 77e9dbd7d17d8affd3e2d834fc93a7f47e007eb740042f0f93a111c580973b82。修正独立卸载脚本的 nsfs 来源识别，完整包用于验证安装和重装。

- [LinuxUser](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 四次 PAM 登录通过。原来失败的保留卸载和启动器重放成功，清空、重装后原 Guardian 和子进程继续运行，旧工作区与令牌失效，新身份恢复外部密钥加密的书签与禁用的 Guardian 定义，可打开原始文件与 Git 工作树。
- [LinuxSystem](../../Tests/Deployment/linux_system_guardian_live.py) 反向挂载、九类 Docker 操作、订阅与备份待决保护均通过。保留与清空重装后接回 Guardian，强停维护进程后拒绝清空或再次删除。首次运行结束时宿主 PID 检查失败，Server、Guardian、Nginx、Squid 的启动时间落在 Ubuntu 自动更新窗口内。同包重跑后隔离场景和宿主 PID 连续性检查全部通过。
- 四组模拟挂载表检查与 16 项 bubblewrap 隔离回归通过。未覆盖其他挂载命名空间和任意 SMB 路径别名。

## 108 版组件清理回执与升级

维护进程和两端卸载器共同修改，使用完整 0.3.0-dev.stateless108 Server 包。Linux x64 ZIP SHA-256 为 f58ed64c55a22ec8dcc3d978419b83417ae0acfd3399128be200c51d978ed72a，Windows x64 为 d75281118c44a9947731ebcee3a365e5d778d3f5c7baeecd6de150ace2d9d58e。

- [LinuxSystem 隔离启动](../../Tests/Deployment/linux_system_guardian_live.py) 在真实维护进程写入意图后强停，未决标记阻止相同或不同选择和清空。核对并移走该测试意图后，显式 Mihomo 残留检查使用新操作号，完整回执经脚本核验后保存到数据根外。保留和清空重装均接回原 Guardian。宿主 PID 保持。此场景没有安装 Mihomo，不证明已删除托管运行时。
- [Ubuntu 宿主](../../Tests/Deployment/linux_system_authenticated.py) 从 100 版升级到 108 版，安装标识未变，Docker、Nginx、Squid 主进程保持。订阅定时器活动，独立到期执行器未重启，清空预检通过。登录后 15 项读取、旧构建和归档接口 404、11 项控制权交接及注销撤权通过。防火墙未启用，SMB 未运行，Tailscale 缺少独立控制台时拒绝写入。
- Ubuntu bubblewrap 17 项，以及 Windows PowerShell 5.1 和 PowerShell 7 的进程模拟拒绝了同清单的过期成功回执。Windows 发布程序在临时目录通过模块、数据库、九类 Docker 未决操作等预检。未在 Windows 整机操作组件，LinuxUser 不执行系统组件清理。后续协调器对任务交接、目标修订和依赖次序的检查另通过本地七组测试，不计入本次已部署程序。

## 111 版数据库控制目录与 Linux 卸载预检

0.3.0-dev.stateless111 Linux x64 Server ZIP SHA-256 为 f6938f53c5cfa239fe33d8c47a61292af13747656a225215906e2a7da1fb51df。独立卸载器随整包发布，桌面预览同步固定脚本摘要。

- [隔离 systemd](../../Tests/Deployment/linux_system_guardian_live.py) 在数据根与 Server 子目录放置 PostgreSQL、MySQL 合成控制记录，不创建备份，清空均在停服和分离 Guardian 前返回 66。反向绑定挂载、九类 Docker 未决操作、订阅与备份待决保护、维护进程强停与外部审计、保留和清空后重接 Guardian 均通过。
- Ubuntu 宿主从 108 升至 111，安装 ID 和 Docker、Squid、Nginx 主进程未变。升级前后清空检查通过，订阅定时器活动，到期执行器无重启。[登录态检查](../../Tests/Deployment/linux_system_authenticated.py) 的 15 项读取和 11 条观察路由交接、注销撤权通过。UFW 停用，SMB 未运行，Tailscale 无独立控制台时拒绝写入。
- 普通 SSH 账号直接读取系统安装记录被拒绝。提权后运行桌面内嵌的只读脚本，版本、安装 ID、卸载脚本摘要与挂载范围一致，四项阻断标记均为否。两种卸载预检均在确认处输入 n，退出码为 0，Core、Guardian 和上述三个第三方服务的 PID 均未变。没有在宿主再执行删除。
- Ubuntu bubblewrap 18 项、Linux 预览 18 项、模拟挂载表四组与桌面 128 种选项组合通过。预览只检查锁文件元数据，是否持锁仍由卸载器判定。没有验证其他挂载命名空间、远程桌面完整交互或真实数据库恢复。

## 112 版 PostgreSQL 备份配置与独立恢复演练

Linux x64 112 版 SHA-256 为 55e00a96e6877887b3b19a5ec6e2baa94d15b2d86fb95f5aa8fd61ae42f97f3b。改动涉及 Helper，使用完整包内的 Server 和 Helper 在 Ubuntu 26.04 宿主的专用容器中检验。宿主不安装 PostgreSQL。

- 首次在私有 systemd 容器安装签名软件包 18.7-0ubuntu0.26.04.1，初始化后无法读取数据库进程路径。停库后以独立 PID、断网、容器内 SYS_PTRACE 重新启动快照，核对进程路径，经原操作恢复完成。在线调度 8 项、Windows 上 PostgreSQL 60 项、Server 自动化 25 项和观察权限回归通过。
- [离线验收](../../Tests/PostgreSql/native-offline-backup-smoke.py) 核对 Core 在线让出执行权、停服备份与重复执行不再派发。Helper 从备份复制数据与配置，核对实际配置、HBA、ident、私有套接字和无 TCP 监听，重启 Core 后 SQLite 的单条完成记录与 Helper 操作号和摘要匹配。
- [第二个系统根](../../Tests/PostgreSql/native-clean-root-smoke.sh) 自初始化前的干净快照安装同版软件包后断网，无源集群、外部挂载、Core 或 Helper。只经本机管道传入这一次合成备份及其清单。核验逐文件摘要和页校验和后独立启动，表值 28、测试角色有 SELECT，源实例为 99 且已撤销该权限。两容器在同一宿主，未验证跨物理机传输、加密迁移、密钥重绑定或远程 TLS。
- 源容器恢复前分别改动备份的 HBA、自动配置和清单，均拒绝，原数据库在线且无待决事务。复原字节后真实恢复停在 RestoreDispatched，原数据、待切换目录和三份备份保留，数据库未运行。该容器从镜像继承原数据目录，同一 overlayfs 下对镜像内测试夹具目录执行改名返回 EXDEV。此轮原地切换未通过。

## 113 版 PostgreSQL 原地恢复与目录切换

Linux x64 113 版 ZIP SHA-256 为 108442ad5c3eb9e12d3bd9147fc779df3514e517d119579bc827096b2b22cf07。原地恢复使用同一源码发布的自包含测试程序调用真实 Helper 调度入口。测试程序集放置在独立版本目录，脚本内工具路径相应替换。

- [接回检查](../../Tests/PostgreSql/native-offline-backup-smoke.py) 在原 overlayfs 容器恢复 112 版待决操作时，返回 database.restore_storage_unsupported，原记录、服务隔离和两个目录保留。新恢复请求也在派发前调用同一检查，未在全新 overlayfs 容器重测首次提交。
- 在另一断网副本的专用 tmpfs 重现同一待决记录和数据树。向待切换树、原树分别添加未知文件，或额外创建旧目录，均拒绝接回。撤去各项干扰后，按原编号完成两次改名，实际恢复测试行及 SELECT，重放未新建备份，定时授权仍停用。
- 同一副本重新修改测试行和权限，从头执行恢复。HBA、自动配置、清单单项改动均在原库在线时被拒绝。还原文件后正式操作成功，重新启动后读回 28 和授权。没有在两次改名之间断电或模拟任意外部并发写入。tmpfs 不验证断电持久性。
- 已核对标识并销毁四个临时容器、四份临时镜像和测试系统下载。宿主备份计时器活动，最近一次执行成功。PostgreSQL 60 项、自动备份 25 项、观察权限和桌面数据库、权限范围、组件安装三组通过。
- 因 Helper 有改动，Ubuntu 宿主从 111 升至 113 版整包，安装器核验预期安装 ID，保留 LAN 5000，Docker、Nginx、Squid 主进程未变。升级前后清空检查通过，订阅定时器活动，到期进程无重启。登录后 15 项读取与 11 条路由控制权交接、注销撤权通过。宿主无托管 PostgreSQL 实例，真实恢复结果来自上述隔离容器。

## 117–118 版 Docker 引擎启停

Linux x64 117 包 SHA-256 为 4a111861b1593a994dfdf0e4fd77555fc9c439b82e43505b6d9e248b91426929，118 包为 f4879bd3c793bf989b6705bd280ec808f9c3ba4f3bcae0988d939026b1f2f736。本次修改了共享协议、Core 与特权 Helper，需要整包部署。

- Ubuntu 私有 systemd 环境运行 Tests/Server/run-container-interruption-linux.sh 的 --private-engine，用真实 Docker 29 和独立激活套接字。117 版在停机后误将套接字消失归为一般操作失败。118 版修正了固定本机路径的诊断分类并重新执行。
- 118 版拒绝旧请求、作用域不匹配和未确认操作。重启后进程与 systemd 调用标识均改变。停机同时停止专属激活套接字，多次状态读取均未唤醒服务。启动后引擎可用，启用策略不变。给套接字增加第二个监听地址后拒绝停机。宿主既有服务进程保持不变。
- Ubuntu LinuxSystem 宿主从 113 升级到 118，安装身份和第三方服务连续。认证检查验证未确认停机遭拒、两个旧安装路由返回 404，清单和 CLI 计数一致。复验 11 条路由的控制交接、令牌刷新与注销。没有对宿主 Docker 执行启停。
- 本地服务端 Docker 检查、244 项模块检查、桌面网络与控制测试、Android 2040 项单测及设备测试编译通过。尚未验证两端界面实机启停、非 systemd 环境的进程换代或持久化的引擎指令评审。

## 119–120 版 Linux 系统卸载修订

119 版隔离测试发现保留数据分支未定义安装记录路径，未部署。修复后 Linux x64 120 包 SHA-256 为 428dca225d4108632783a5f8b9bc7ff7350f9b06c5268c705e1c1cc956eb5503。改动涉及安装和卸载引擎，需随完整发行包更新。

- Ubuntu 6 组选择解析、20 项 bubblewrap 隔离测试通过。初次检查后逐项换成内容相同的安装记录、Server 可执行文件、服务单元和环境文件，再确认卸载，均以 66 退出且未调用停服。服务附加配置和待重载单元同样阻断。
- 私有 systemd 环境持有部署锁时，安装和清空均返回 66，Core 与 Guardian 进程不变。释放后通过挂载别名、未决事务、数据库控制记录、失效服务配置和维护进程强停验证。保留与清空后均接回原 Guardian 及工作负载。显式选择 Mihomo 的测试只涉及空环境的归属检查。
- Ubuntu 宿主由 118 升级到 120，沿用原安装身份。保留与清空均预检后输入 n 取消。Core、Guardian、Nginx、Docker 与 Squid 五个进程号保持不变。认证路由和 11 条控制交接路由通过。宿主未再次卸载。
- 普通账号 19 项 SSH 预览、桌面专用预览与四种模式脚本摘要核对通过。Linux 预览增加订阅刷新授权与三组定时任务检查，只接受当前激活的维护入口。仍未实现跨进程持久计划授权和完整五维执行。

## 121 版 Linux 个人版目录、选择与卸载复查

Linux x64 包 SHA-256 为 31bc85ff3e648cefff67cc5e4ff5a26aba5338edef6a7c55a3f58ee7df419fa4。改动涉及发行包内的个人版生命周期脚本。在 Ubuntu 普通账号独立 XDG 目录安装，宿主系统版保持 120。

- linux_user_uninstall_scope_checks.py 的四项临时目录测试全部通过。覆盖同路径和嵌套目录、未激活安装、清单硬链接与未决事务检查中替换清单，以及带空格目录的正常清空。
- linux_user_stateless_acceptance.sh 启用 Guardian、认证和远程启动器。四次 PAM 认证成功，六对相同的规范路径、互相冲突的选项和两份记录都与当前激活版本不符时拒绝操作，原进程保持运行。
- 保留和清空后两轮均接回原 Guardian 与子进程，重复请求只取原回执。保留重装后身份、告警保持，清空重装后更换身份、拒绝旧令牌和工作区。外部密钥恢复加密书签和默认停用的 Guardian 定义，复查实际文件和 Git 仓库。
- 配置恢复、挂载检测和四模式桌面卸载预览通过。未验证断电、跨版本接回与其他账号接管。

## 122 版 Linux 清空与 Mihomo 残留

Linux x64 包 SHA-256 为 6fdc8da9cfbb0ad83c7588c86f97550b39c66cc2c4b82d376e434a8c8c1a907f。改动涉及两个安装引擎与桌面预览。

- Ubuntu 临时目录通过系统版 21 项、个人版 5 项和普通账号 SSH 预览 20 项，桌面预览专用测试通过。
- 私有 systemd 在安装数据根和 server 下分别放置受管目录、引擎目录和运行记录。显式选择 frp,mihomo 并清空时六项均在停服前返回 66，内容未变，未写清理回执，Core 与 Guardian 的 PID 不变。首次运行后段测试出现变量名冲突。修正测试脚本后在全新隔离环境用同一发行包重跑，保留、清空、Guardian 接回、维护进程强停、未决事务阻断、重试与空环境残留检查均通过。
- LinuxUser 在独立 XDG 目录验证只有运行记录时也阻止清空。四次 PAM、保留和清空后重装、Guardian 交接、旧令牌失效和外部密钥恢复通过。未在任一环境删除真实的 Mihomo 运行时。
- Ubuntu 宿主从 120 升级到 122 后，保留和清空预检均输入 n，五项服务进程号未变。认证检查、11 条控制权交接、刷新及注销检查通过。

## 123 版 Windows 清空与 Mihomo 残留

Windows x64 包 SHA-256 为 9e8bcd167473926a1ac2c133f1fbc81522fd322d7b87a8bad959b473b36b7627。发布包内卸载脚本与工作区逐字节核对通过。

- Windows PowerShell 和 PowerShell 7 在工作区临时目录执行真实路径预检。分别以无关组件和显式选择 Mihomo 测试数据根与 server 下的受管目录、引擎目录及运行记录，均拒绝清空，文件内容保持不变。64 种启动器组合、32 种脚本规范化、64 项 SMB 检查和 5 类错误请求通过。
- windows_purge_checks.py 使用发布包 Server 可执行文件和临时数据库核实选择 Mihomo 仍拒绝六处嵌套数据。未决模块、计划任务、九类 Docker 操作、两处数据库存储与保留回归通过。桌面本地与 SSH 预览、四模式脚本摘要核对通过。
- 虚拟机 SSH 未连通。未在本机卸载个人版，未将以上结果计作新版 WindowsSystem 或 WindowsUser 整机验收。24 版的原清理失败场景改为保留数据时单独执行，清空时应在停服前拒绝。

## 124 版组件清单与停服前核对

Linux x64 包 SHA-256 为 5795c587d11babf9d9d856169947a32ea5a5ae2d7e007575559d1c99fe3a2c42。Windows x64 包为 0f5a8274fc5cb86bd0fe053fb3fff0a0557d8934f3ff37c7b4b20d659174e377。变更涉及 Core 维护命令和两端卸载引擎，使用完整发行包。新版预检要求同时提供有序组件清单和安装数据根。

- 七组服务端检查通过，包含固定运行时根、安装数据根和 server 下的运行记录、目录与错误类型拒绝。Ubuntu 21 项隔离卸载测试和 20 项普通账号预览通过。桌面专用预览与两版 PowerShell 临时目录检查通过。
- Windows 发布包在临时目录拒绝缺少目标的预检请求。两个位置分别放置受管记录，frp,mihomo 组合以 66 拒绝，单选 frp 的预检仍通过。另验证未决事务、模块状态和六处数据保护。旧版失败后修复流程已调整为停服前核对，无新版整机实测结论。
- Ubuntu 私有 systemd 对六处残留分别验证保留与清空的 frp,mihomo 组合，停服前均拒绝，进程与内容不变。单独停 Core 后模拟预检后新增悬空链接，真实维护命令返回 66，未创建事务或清理回执。另通过维护进程强停、未决事务拒绝、空环境重试、保留及清空重装、Guardian 和工作负载连续性验证。
- Ubuntu 宿主从 122 升级到 124。保留、清空、反序输入 mihomo,frp 三项预检均输入 n 取消，第三项显示规范化的 frp,mihomo。五个服务主进程均未改变，认证访问及 11 条控制权交接和注销复验通过。

## 125 版 Docker 服务修订

Linux x64 发行包 SHA-256 为 `d1b4850f5b865d6bdd0b9a76fd39554f435b28fd1aed154ed22f42d71ce1f5cb`。共享协议、Helper 和 Core 同时变化，使用整包在 Ubuntu 私有 systemd 环境执行 `run-container-interruption-linux.sh --private-engine`。通过运行实例重启、服务和专用套接字同时停止、连续读取状态保持停止、重新启动、额外监听端点拒绝。宿主五个服务主进程未变。未在宿主执行启停。此版为 Helper 下发前的修订检查，未覆盖用户确认期间的外部切换或 OpenRC、SysV。

## 126–127 版引擎评审与回执

共享协议、Core 注册、Helper 合同和 SQLite 主机迁移 37 同时变化，使用完整发行包。Ubuntu 私有网络、PID、挂载及 systemd 环境启动独立 Docker 服务，使用 [引擎生命周期脚本](../../Tests/Server/container-interruption-live.py) 的 `--private-engine` 场景。未对宿主 Docker 发出启停指令。

- Linux x64 126，SHA-256 `999f87bee8e8041b03dee223c495ff447d75d2ee9bfd25b7220aa1b556896e50`。外部重启后旧评审被拒绝且未占用操作号。回执终态写入失败后强停 Core，重启查询成功且未再次重启引擎。停止测试失败，服务与套接字均已停止，但错误要求套接字保持原状态，回执停在 reconcile。仅在一次性环境运行。
- Linux x64 127，SHA-256 `f9e2968440bbede397cbf2642aaa240b453fc137a7ff2ce424be6970c3ebce0b`。按动作核对套接字后重跑通过。旧路由 404、错误范围和未确认 400、改意图与旧修订 409。网络操作阻止重启，重启待核实时阻止卷变更、重复动作、模块停用和清空。核对数据库中受保护记录、终态写入中断、同号查询和重放，重启实例未再次更换。停止后的两次读取保持停机，启动后引擎可达。新增监听端点后拒绝评审。宿主五个服务 PID 未变。隔离系统版逐表验证十类 Docker 未决记录均在停服前阻止清空，保留与清空两次接回独立 Guardian 和原负载。
- Windows x64 127，SHA-256 `07d016c4798032a1f3ac3a69eee1cf2958a817fc4851b56797abfb3c170bec14`。本机临时目录的发行包 apphost 和 PowerShell 脚本通过十类未决记录、WAL、损坏库、组件选择、备份证据与保留测试。未在虚拟机安装此版。
- 服务端六组专项、模块驻留 244 项、桌面 Docker 对话框和权限测试通过。移动端详见 [Android 引擎与镜像源](../../Client/RelaxKonOS.Client.Android/docs/features/DockerEngine.md)。未覆盖 Windows Docker Desktop、OpenRC、SysV 或人工核实缺失动作确认的回执。

Ubuntu 宿主通过固定安装 ID 从 124 升至 127，升级前后清空预检通过，Docker、Squid 和 Nginx 主进程未变。订阅定时器启用并活动，代理到期服务在独立网络中运行。15 个登录态读取入口通过，Docker 数量与本机 CLI 一致。引擎旧路由 404，停止范围不正确或未确认返回 400，未产生操作回执。两个会话在控制权切换及注销时复查 11 个观察入口和 Docker 管理权限。UFW 处于停用状态，SMB 共享清单不可用，Tailscale 没有恢复通道证明，均未执行变更。

LinuxUser 使用同一 127 版包在独立目录进行四次 PAM 登录。十类 Docker 未决记录全部在停服前阻止清空。验证 Guardian 跨保留和清空重装、告警接回、旧身份撤销、书签与 Guardian 定义加密恢复及原生 Git 工作树再次打开。Ubuntu 验收临时目录已清理。

## 128 版受管证书清空计划

卸载器使用本地 Core 的 check-data-purge，变更涉及宿主及数据库检查，需要完整发行包。此计划只覆盖 Server 数据，未验证五维授权执行。

- Linux x64 SHA-256 `4c42dc0e7e6d80ed1ddf606d07f8bf79f0b21935022669b636dbaf7aee832792`。Ubuntu 私有 systemd 运行 [系统版脚本](../../Tests/Deployment/linux_system_guardian_live.py)，ACME 子目录和悬空证书根链接均在停服前阻止清空，独立 Guardian 及原负载通过保留与清空重装。独立 XDG 目录运行 [个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，四次 PAM 登录通过，残留 ACME 材料阻止清空。两种模式均逐表检查十类未决 Docker 操作。
- 同包升级 Ubuntu 宿主 127 至 128，前后清空检查均通过，未执行清空。Docker、Squid、Nginx 主进程不变。订阅定时器启用并活动，代理到期服务重启次数为零。15 个登录态入口、11 个跨会话观察入口与 Docker 管理权限切换复核通过。宿主未写入测试证书。上传包和本轮临时脚本已清理。
- Windows x64 SHA-256 `504b7b570d45e61ed92699495fc6c1c03e5497b0f6a47125ec7474a0633fc680`。本机临时目录运行 [发行包检查](../../Tests/Deployment/windows_purge_checks.py)，三类证书记录分别阻止清空，空 ACME 子目录也会阻止清空。桌面本地与 SSH 只读预览专项通过，Linux SSH 预览 21 项通过。预览只判断材料目录，最终数据库判断由目标机 Core 执行。未在 Windows 虚拟机安装本版。

## 129 至 130 版 Linux 系统版证书恢复

本地命令和宿主续期写入都在 Core，使用完整 Linux x64 发行包。Ubuntu 的 [ACME 脚本](../../Tests/Server/RelaxKonOS.Server.Tests/run-acme-live.sh) 通过独立挂载、网络和 PID 命名空间启动私有 Pebble、Nginx、临时 PAM Helper 和包中的 Server。测试使用临时证书和独立随机密钥，不访问公网 CA、宿主证书或宿主数据库。

- 129 版 SHA-256 `4dd04e275a59cbc5e062fb179bc759675da19bb36f5e21826579f9b70ca3ebd4`。首次签发的私钥恢复和离线续期通过。追加撤销场景时，已续期并绑定 Kestrel 的证书无法再次导出，退出 66。当前索引的创建时间与数据库不同。此版未部署到宿主。
- 130 版 SHA-256 `a9940bb60ef1d9f77bd37b6c38ec9fc2ead6bc8e40b3b03b4d517c4e009cfff1`。保留创建时间后重跑 offline-renewal。Core 持锁时拒绝导出。错误密钥、异安装、密文篡改、修订变动、撤销标记、版本漂移、悬空链接、链变动和已有文件均被拒绝。分别修复版本与 Nginx 两个副本，内容与原件一致，权限 0600。停服续期后登录查新指纹与成功回执。新版本只接受重新导出的包。共两单、两次签发。
- 同包 revocation 场景完成三单、三次签发、两次 CA 撤销。续期切换后原 TLS 连接和另一 SNI 保持可用。撤销确认但本地清理受阻时修复退出 78，清理完成后退出 66，撤销响应丢失时退出 78。均未重建 Nginx 私钥。重启后未知结果保持原回执，无再次撤销。两场宿主 Server、Nginx、Squid 主进程均未变。未验 ACME 账户密钥、外部撤销、整库回滚、跨机或 Windows 恢复。

## 130 版 Docker 控制权交接与宿主升级

[私有引擎测试](../../Tests/Server/container-interruption-live.py) 先核对独立 Docker 数据目录和空容器清单。在服务修订不变时切换设备。前任控制者评审、提交和读取回执均返回 403，新任提交前任的评审返回 409，没有生成回执或更换服务实例。新任自行评审后触发重启，在终态写入失败时强停 Core。首次验收脚本使用另一设备重登，收到 403，原先预期 200 有误。修正用例后验证该设备即使取得控制权也不能查询或重放原操作，清空仍被阻止。原提交设备重登后核验回执，重放返回同一结果，服务实例未再次改变。宿主五个服务的主进程未变。

Ubuntu 宿主 128 升至 130，清空检查前后通过，Docker、Nginx、Squid 主进程保持。订阅定时器启用并活动，代理到期服务独立网络运行，重启次数为零。[系统版脚本](../../Tests/Deployment/linux_system_authenticated.py) 复验 15 个登录态入口、11 个观察入口及引擎评审与回执权限。未向宿主引擎发送已确认的变更。验收上传文件已清理。

## 131 版 Linux 系统版 Docker 代理配置归属

Linux x64 发行包 SHA-256 `62755ae0b866ae92f8b65eab3b4d6da85084dd42202ebaa567a6553cf1dd4ad4`。Core 与 Helper 的写入路径同时变更，使用完整发行包。仅在独立 systemd、私有网络和空数据目录使用 [私有引擎脚本](../../Tests/Server/container-interruption-live.py)，未更改宿主代理或宿主 Docker。

- 确认手写配置、悬空链接、额外硬链接均阻止写入，原生文件改动阻止移除并保留偏好。拒绝带凭据的引擎地址和未确认的停用操作。创建与替换后核对 root、0600、归属属性、服务实例和 CLI 及 API 报告的运行值，移除后复查代理为空。未通过代理转发公网请求。
- 首轮悬空链接导致 systemd 在请求前已把 UnitFileState 标为 bad，进程与调用 ID 未变。改为核对链接创建前后与操作前后两段状态。另一次硬链接测试遇到 /tmp 与 /etc 跨设备，改用同文件系统中的另一目录后全套通过。宿主五个服务主进程未变，临时实例与上传文件已清理。
- 服务端十组专项通过。该包仍含原有 PUT 与 DELETE 路径，不代表已验证按操作评审、未决回执及 Windows Docker Desktop。

## 132 版 Docker 代理原生配置与卸载保护

因 Core 数据库升级至 38、Helper 增加代理观察和按版本写入，联测使用完整安装包。Linux x64 SHA256 为 51107ba29c4c0910f3b8f006de1fd3028ff356782c818227a17f06c9324327d5，Windows x64 为 721de2857eb156427490d64cb2e162143611ae59bd9d25fb1f5945fcb7c95f82。

- Ubuntu 隔离 systemd 的 Docker 引擎生命周期和代理检查通过。LinuxSystem 与 LinuxUser 对 11 张 Docker 操作表逐表构造未决记录，在停服前拒绝。个人版完成四次 PAM 登录、保留与清空重装、Guardian 交接。宿主仍运行 130。
- Windows 发布程序在本机临时目录完成清空保护检查，含 11 张表。未在该版重装 Windows 或操作真实 Docker Desktop。
- 后端 5 项专项、模块 244 项和 Docker 停用专项通过。新增代理日志表和保护检查并不代表该版本已经开放评审写入 API。

## 133 版 Docker 代理评审和中断恢复

Linux x64 包 SHA256 为 b959f8bc2381e3797db6f3b0f312c8ce51877bde87c8746a12474310205efa0e。因涉及 Core 公共协议、路由注册、38 版全局数据库、Helper 原生观察和按版本发布，从 130 升级使用完整系统包。

- Ubuntu 隔离 systemd 运行 [引擎与代理中断脚本](../../Tests/Server/container-interruption-live.py)。旧 PUT 与 DELETE 返回 405。缺字段、Linux 守护进程内嵌凭据、未确认、替换草稿、旧偏好版本、外部文件、软硬链接和内容漂移均被拒绝。创建时让终态落库失败，确认未决记录受保护且阻止清空，强停 Core 后由原控制端按操作号核实。重复提交没有再次重启 Docker。替换、清除和实际引擎读回通过。
- Ubuntu LinuxSystem 宿主保持原安装 ID 升级至 133，继续监听原 LAN 5000。未对宿主引擎提交代理变更。Docker、Nginx、Squid 主进程不变，订阅刷新定时器活动，代理到期服务重启计数为零。清空预检、登录态读取、原控制端管理权限撤销、11 项观察和双会话注销测试通过。验收上传文件已清理。
- 后端十组专项、桌面三组测试通过。Android 调试单测 2,043 项全部通过，实机测试代码已编译。ADB 未发现平板，Windows 虚拟机 SSH 超时，均未进行本版设备验收。LinuxUser 未重装本版。Windows Docker Desktop 活动应用和真实代理上游仍待验证。

## 134 版组件清理回执核对

因维护命令属于 Core，Ubuntu 私有 systemd 使用完整 Linux x64 安装包，SHA256 为 188c7e5f036d69988a7bab92e88a78d3c68f6b60768b9dacecddee82f4d2ece7。宿主继续运行 133。

- [隔离维护测试](../../Tests/Deployment/linux_system_guardian_live.py)暂停仅核对 Mihomo 残留的维护进程，用相同字节的新文件替换首份回执。进程拒绝完成，保留意图及被替换回执。另一次在意图落盘后强停维护进程，同一选择、改选 FRP 和清空均在停服前拒绝。只在核实隔离机没有已安装运行时后，移走测试标记继续。未执行真实 Mihomo 卸载。
- 保留和清空重装后独立 Guardian 和工作负载均接回，订阅、备份和 11 张 Docker 表的未决检查通过。宿主服务 PID 保持不变。
- 临时目录专项覆盖意图和回执的内容修改及同内容替换四种情况，均未执行下一组件。P5 计划和宿主存储专项通过。尚未验证 Windows 实装或五维统一执行。

## 135 版清空预检的文件身份

因 Core 清空命令变更，Ubuntu 两种隔离模式使用完整 Linux x64 包 ed7411795d6ceea50a04bffee11819580a26a5a0aacf3a1a8806360babd68d5e。宿主继续运行 133。

- LinuxSystem 私有 systemd 在运行中直接调用发布程序。父目录符号链接、主数据库硬链接、模块状态硬链接、宿主锁硬链接被拒绝，原文件和在运行的 Core、Guardian 均保留。移除测试别名后恢复正常。回执替换、真实维护强停、保留与清空重装及独立工作负载接回通过。宿主进程保持连续。
- LinuxUser 临时 XDG 目录四次 PAM 登录通过。保留重装延续身份，清空重装拒绝旧令牌和工作区，受保护的书签和 Guardian 定义恢复，重新打开原生文件与 Git 仓库。11 张 Docker 表未决时均阻止清空。
- Windows 本机使用 Debug 程序在临时目录运行 PowerShell 清空保护，三类硬链接、含 WAL 数据库、11 张 Docker 表及保留路径检查通过。未执行 Windows 整机卸载。服务端组件清理、P5、宿主存储专项通过，包括同内容替换使计划修订改变。

## 136 版 ACME 账户密钥离线恢复

本次更改内置证书执行模块的共享契约、Core 账户身份写入和离线入口，需要完整部署。Linux x64 包 SHA256 为 bcfb186cdff9e9851c2efcf9692202be79e5a298f83381edb793c3c36e07fc3d。

- [私有 Pebble 验收](../../Tests/Server/RelaxKonOS.Server.Tests/run-authenticated-acme-live.py)使用隔离网络、挂载和进程空间。先签发再停 Core，导出加密账户密钥，模拟丢失，恢复后核对原始字节与 0600 权限，独立执行续期。重新启动 Core 后看到新证书，原账户的地址、指纹和修订号保持不变。CA 记录两次订单、两次完成。未接触公网 CA。
- Core 占锁、目标已存在、硬链接、可被其他用户读取的文件、替换的私钥、悬空链接、错误恢复密钥、篡改、误用叶证书包、安装身份或 CA 不同、账户修订或绑定信息变化均拒绝。撤销专项另有三次订单及三次完成，覆盖 Kestrel 链、已有连接和独立 SNI、确认撤销后的恢复拒绝及响应丢失后不重复撤销。账户修复依赖本安装的可信数据库，未验证跨机或整机回滚恢复。
- 本机五组证书和存储专项、244 项模块驻留断言通过。Ubuntu LinuxSystem 保持安装 ID 从 133 升至 136，继续监听 LAN 5000。清空预检、订阅定时器、凭据到期服务、登录态读取、控制权交接与注销撤权检查通过。Docker、Nginx、Squid 主进程保持不变。未在宿主导出密钥。临时上传已清理。

## 137 至 138 版显式组件卸载

137 版在本地验证计划不会因选中组件而放弃对保留数据、密钥和嵌套目录的保护。138 版涉及 Core 维护入口和两平台卸载器，使用完整发行包。Linux x64 SHA256 为 edf4392cdb8d01f065b5403107fde5f7fcd0dbd294a0a010aff32b2c6c7cb8bb，Windows x64 为 b2f6ea624c44659934478c47a456f767ea4c9b9f9f0eb1332188373e23f9ee60。

- Ubuntu 私有 systemd 验证按顺序完成五个步骤的回执。替换首份检查点和强制终止维护进程均未错误完成，未决状态阻止重复清理和清空。隔离安装保留和清空重装后，Guardian 与原工作负载接回。显式选择 Mihomo 只检查残留，未删除真实运行时。Linux 隔离脚本 22 项通过。未验证统一执行全部五个卸载范围或中断后自动恢复。
- 宿主 LinuxSystem 核对安装 ID 后由 136 升至 138，继续监听 LAN 5000。升级前后清空预检通过，Docker、Squid、Nginx 主进程未变，订阅刷新定时器活动，代理到期服务运行且无重启。登录态读取、控制权交接、11 个观察入口与双会话注销撤权通过。上传已清理。
- 本机 Windows 发布程序在临时目录拒绝异常选择、路径别名、未决模块和 11 类 Docker 操作等清空请求。Windows PowerShell 5.1 和 PowerShell 7 均拒绝九类异常步骤回执。未执行本机 Windows 整机清理或虚拟机重装。后端组件清理、P5、宿主存储专项和桌面四种安装模式的摘要预览通过。

## 139 版证书历史一致性与实际调度

本版涉及 Core 操作历史和停服入口，Ubuntu 私有 systemd 与私有 CA 使用完整 Linux x64 发布包 5663cd336f6ec06db71b4abab45eb1d2e32ca58752fe64dee328313aff939feb。宿主仍为 138 版。

- [私有 Pebble](../../Tests/Server/RelaxKonOS.Server.Tests/run-authenticated-acme-live.py) 在原账户签发后停止 Core，分别丢弃、清空、复制或更改操作记录。续期和两种密钥导出均被拒绝，未新增 CA 流量。两份记录文件被换作硬链接、符号链接或悬空链接时同样未发起订单。恢复原记录及密钥后续期成功，旧临时路径的链接未被写入，操作和计划文件均为 0600。合计两次订单和两次完成，重启后读回新证书和成功回执。
- 撤销场景另有三次订单和三次完成。真实 TLS 续期保留已有连接和独立 SNI。撤销已确认但本地清理失败时只恢复清理，响应丢失时保留原回执且不重发。未验证历史和数据库同时回退。
- [隔离整机](../../Tests/Deployment/linux_system_guardian_live.py) 复核实际安装的定时器处于活动状态，在停 Core 后两次手动触发同一 systemd 服务，通过安装器创建的数据目录链接写入一次 0600 扫描记录，属主为服务账号，第二次未改写。此场景没有待续期证书，未等待真实 15 分钟周期。保留和清空重装、回执替换及强停保护通过，宿主服务 PID 未变。
- 本机五组证书与宿主存储专项和 244 项模块驻留断言通过。未执行本版 Windows 服务、Linux 个人版或移动端实机测试。

## 桌面 SSH 卸载预览的三组独立任务

Ubuntu LinuxSystem 138 宿主只读复核，未触发卸载。普通 SSH 账号核实三组定时器均活动、各自服务空闲，但无法读取安装身份。通过管理员权限在宿主运行同一份嵌入脚本，完整返回七项集成，离线任务未阻止卸载。未提高桌面 SSH 连接权限，未验证普通账号可以完成整个预览。

Linux 预览 22 项测试通过，覆盖错误标记、目标服务或执行参数被替换、权限不可读，以及个人版不包含系统定时器。桌面四种模式的预览专项通过，含重复资源拒绝、停止与移除阶段及摘要检查。未实际操作桌面窗口。

## Linux 系统服务清单的跨端核对

在 Ubuntu 138 版宿主使用管理员权限运行生成后 Linux 启动器的只读服务清单函数，核对 Server、Helper、代理凭据到期服务、Guardian 和三组独立任务的十个 systemd 单元名称及顺序。未执行安装或切换版本。启动器 SHA256 为 759bc318cf869eae6cf4969ba7ace6ff50a1ec4b74ffc009fa4cd86496ec1438。

启动器探测三项、生成物核对、桌面预览和四种模式的摘要检查通过。Android 调试单测 2,044 项通过，无跳过，设备测试代码编译通过。没有平板实机显示结果。

## 143 版 Windows 系统续期服务与跨端状态

由于涉及 Core 启动入口、服务身份及升级和卸载引擎，使用完整 Windows x64 发行包 8579a7cbaf1ac648144aecc61d1fb467e2d64097d2d4154b7b1aeecfe4ca998d。

- 服务端六组测试通过。在临时数据库直接调用共享扫描入口，核验 Core 占锁、禁用、个人模式、错误路径、预取消、首次完成、第二次不重复、模块设置未改动和锁释放。没有向 Windows CA 申请证书。Windows 发布程序的运行时能力标记存在，两种非服务调用和附加参数均退出 64。临时目录清空保护通过，未在本机安装或卸载服务。
- Windows PowerShell 5.1 和 PowerShell 7 各通过 46 项服务模拟和载荷检查，包括拒绝服务账号或参数不符、隔离敏感配置、缺失服务与已卸载状态。桌面预览测试通过，Windows 系统版核对五个服务，个人版不引入续期服务。Linux 和 Windows 启动器生成物已核对。Android 2,044 项调试单测通过，无跳过，实机测试代码编译通过。
- nanami 的 SSH 连接超时，ADB 未发现设备。Windows 系统版 SCM 注册、服务 SID 权限、停服期间实际续期、旧版本升级失败的回退、Guardian 接回、服务删除与平板页面均未复核。安装器不为缺少新能力标记的旧版本启动续期服务，回滚到这类版本受限。

## 143 版 Linux 系统续期与宿主升级

Linux x64 完整发行包 SHA256 为 b745c9949927cdd7d1b92a6dfb7b0423efa751f94647779839927ccfac5363bb。本轮修改 Core 的离线执行入口和证书历史校验，需部署完整 Server。

- 在私有 CA 下完成两次订单与签发，分别恢复密钥。路径别名、已知历史丢失、清空、重复与篡改均在访问 CA 前拒绝。私有 systemd 中停止 Core，已安装的续期服务经安装器数据链接写入一份扫描记录，同一时段没有重复执行。独立 Guardian 交接、组件中断保护、未决 Docker 操作及证书材料清空保护通过。宿主服务进程未变化。
- Ubuntu 宿主从 138 版按原安装 ID 升级，升级前后数据库清空预检均通过，未清空数据。Docker、Squid 和 Nginx 的主进程号不变。订阅定时器已启用且活动，独立代理到期服务处于私有网络内，观察期内重启计数为零。
- 宿主登录核对 Guardian 心跳、Nginx、Squid、Tailscale、数据库、Docker 清单及旧入口拒绝。两个会话核对 11 个观察入口、控制权交接、刷新和注销撤权。防火墙未启用，SMB 未运行，未执行防火墙变更或公网签发。

## 146 版 Compose 业务数据保留

- 修改涉及 Core 操作记录、离线清空预检和 Windows 服务权限，使用 Linux x64 完整包 bacf5b4754278a5e2dd704e1e4074c90ef361aef68b6fde7fb66465456244397 与 Windows x64 完整包 8c7c6b5edd15c5dd17f3774642246a1b18121561942e0135cc736f8f3839b6ad。
- Ubuntu 私有 systemd 使用发行包安装。将隐藏项目、临时项目、重复字段、硬链接及悬空链接分别放入 Compose 数据目录。直接预检与带保留 Guardian 的卸载均返回 66，Server、Guardian 进程未改变。清除夹具后复测保留与清空重装、独立续期和组件中断，宿主进程不变。
- Linux 个人版默认配置首次失败。首次登录、拒绝 Docker 及 Guardian 并发通过，随后 Core 收到 SIGTERM 后 30 秒未退出。把 DockerCompose__DataDirectory 显式限定到测试用户状态根后，四次 PAM 会话通过，两个目录的隐藏文件及悬空账本均在停服前拦截。该次定位测试不能作为默认安装通过的证据。
- Windows 在临时目录调用发行包程序和两个只读预检函数，两个数据目录分别验证保留、项目目录、硬链接及重复字段。没有运行 Windows 卸载程序。两版 PowerShell 各 49 项服务模拟和权限描述符检查通过。SCM 服务令牌实际写入及权限继承未测。
- 桌面四模式预览、摘要核验和 Ubuntu 23 项预览检查通过，包括锁住操作账本时仍能观察项目目录，未操作真实窗口。后端十组专项通过，包括不同存储实例加载旧文件后不能覆盖替换后的账本，已完成记录可通过清空预检。

## 148 版 Linux 个人版与系统版隔离

Linux x64 完整发行包 SHA256 为 7a2bab882eca271a28197e4fd3cd29f8f4aeacc055cbbe05dc495756ed6398f6。修改涉及 Core 服务注册及模块停用检查，需部署完整 Server。

- 个人版使用默认 Compose 设置，在临时用户目录完成四次 PAM 登录。146 版首次失败的 SIGTERM 停服检查在原 30 秒内通过。Guardian 负载和脚本在 Core 停止期间继续，Core 恢复后核对事件并接回。两个 Compose 目录分别验证隐藏源文件、悬空账本在停服前阻止清空。保留及清空重装、旧令牌失效、加密书签和 Guardian 工作负载恢复、原生文件及 Git 再次打开均通过。
- 系统版在 Ubuntu 私有 systemd 中重测完整安装、保留与清空时独立 Guardian 接回、离线续期、Compose 链接与源文件、十一类 Docker 未决操作和组件维护强制终止。宿主进程未变化。
- 宿主存在 Compose 账本，升级前用原程序及候选程序按 Server 身份分别核验通过。按原安装 ID 从 143 版升级到 148 版后再次通过预检。未删除宿主数据。Docker、Squid 和 Nginx 主进程不变，订阅定时器启用且活动，代理到期服务观察期内无重启。登录核对 Docker、Nginx、Squid、Tailscale、数据库、Guardian、旧入口拒绝与双会话交接及 11 项注销撤权。防火墙未启用，SMB 未运行。
- 后端十组和模块专项 244 项通过，覆盖禁用主机不解析 Compose 存储、不领取恢复任务。未重新执行 Windows 服务安装或 Android 实机操作。

## Windows 升级与回退的离线检查

两版 PowerShell（5.1 和 7）分别运行 WindowsServicePayloadChecks.ps1 的 73 项断言和 WindowsActivationChecks.ps1 的 94 项断言。CertificateUpgradeChecks.ps1 的 10 种策略通过。新旧版本必须都能运行独立续期服务，系统版拒绝缺少布尔能力标记的切换。覆盖候选版本连接点失败、服务注册失败、健康失败、原配置恢复、原服务无法重新激活、证书被替换和错误版本进程。脚本用模拟服务与模拟 PFX，未改动本机服务或证书库。nanami 的 SSH 超时，SCM 实际回退与续期未复测。

## 150 版停服任务与卸载预检

修改跨越 Core 主机锁、包事务、多个独立入口与维护命令，因此使用完整 Server 发布包。宿主安装仍为 148 版。

- Linux x64 Server ZIP SHA-256 为 `924148547529977cd78c4b37ec8f4aaeb98922a87d21bd87fb8e029bfba10655`。Ubuntu 私有 systemd 实例运行 Tests/Deployment/linux_system_guardian_boot.sh 和 linux_system_guardian_live.py。停 Core 后，写入合法的 Applying 包事务，续期、PostgreSQL 备份和订阅刷新服务均以 78 退出。叶证书与 ACME 账户密钥导出均以 66 拒绝，标准输出为空，原账本未改写。这是拦截测试，没有执行真实备份或下载。
- 以服务账户分别验证悬空启动标记、悬空包账本、主机锁与策略文件的额外硬链接，续期退出 78 且未生成扫描记录。清除阻断后两次真实服务启动只生成一条扫描，未连接 CA。保留及清空后 Guardian 接回、维护中断后的卸载阻断通过。宿主 Server、Guardian、Nginx、Squid、Docker 的主进程未变化。
- LinuxUser 在独立临时目录运行 linux_user_stateless_acceptance.sh，开启 Guardian 与认证并传入发行包启动器。四次 PAM 登录，跨停服、保留及清空重装的 Guardian 连续性，旧令牌失效，加密书签与 Guardian 定义恢复，原生 Git 及文件回读均通过。
- Windows x64 Server ZIP SHA-256 为 `6fedcab3df9ac58bd9b013a404fb87550359b21f85a90003bfc101c1d3170252`。windows_purge_checks.py 在独立临时目录使用发布程序通过 14 组检查，包含三个文件的硬链接和重复包字段。未在 Windows 服务管理器下实测。
- 本地通过 Server 的 offline-renewal、managed-component-cleanup、host-storage、certificate-renewal-records、acme-code、certificate-replay 及 ServerModules 的 module-package-transaction、module-residency、module-background-work 专项。

## 151 版 LinuxSystem 订阅刷新

Linux x64 Server ZIP SHA-256 为 1227379a7a4f8631cdce221de4866f097f01e2767138958b32d182780292b9c3。修改涉及 Core 的宿主 SQLite 仓储和停服执行器，使用完整候选包。Ubuntu 宿主仍运行 148 版。Tests/Server/run-squid-systemd-linux.sh 接收 nspawn、已安装的当前版本、subscription、Mihomo v1.19.30 压缩包、候选 ZIP 与 SHA-256。保留宿主已安装的定时服务定义，在私有网络与文件系统中替换路径、账户和执行程序。验证明细见 [订阅实测脚本](../../Tests/Server/subscription-systemd-live.py)。

- 真实 HTTPS 下载并替换未激活的草稿后，SQLite 触发器拒绝时段结案。执行器退出 75，原操作号仍为 Pending，写入意图保留且没有成功回执。撤去故障后通过 systemd 启动服务，用同一操作号结束时段并核对回执。文件字节不变，源站累计仅有导入和刷新共两次请求。
- 验证下载中强停、撤权后指定原任务号及操作号结案、外部修改保护、在线执行者接回、重启无重复下载。宿主服务主进程不变。
- 本地通过主机存储、订阅恢复、订阅后台边界和代理配置回滚专项。文件系统与 SQLite 分开提交，无法确认原文件身份时仍需保留未决状态。

## 跨端恢复的平板复核

在 SM-X510 独立测试客户端上，用系统文件选择器分别保存、读取和确认部署定义、订阅、Guardian 工作负载。三项 JUnit 均通过，仪器进程正常结束。文件使用随机名称，逐字节核对后清理。服务端响应使用模拟网关。该结果与 Ubuntu 真实密钥恢复分别计入，未验证同一份密文在两台设备间的完整往返。

维护检查点写入进程 27416 在保存后按测试流程结束，进程 27570 恢复并核对原操作，仅执行一次回查且未重复提交。准备阶段不计通过，恢复阶段一项 JUnit 通过。测试使用本地模拟维护动作，没有在平板上发起实际服务器变更。复核条件和工具见 [客户端验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。

Docker 界面共 75 项有成功的 JUnit 记录。首组 25 项中 23 项单独通过，另 2 项重跑通过。后 50 项合跑在第 12 项后停滞，逐项启动后 48 项通过，2 项超时，单独复跑这 2 项通过。测试进程曾停在 AndroidX 占位活动，排查时对持续停留的占位活动执行返回，并终止超时的临时测试进程。未把中断或超时计作通过。使用模拟网关，未向真实 Docker 发起写入。Android JVM 单元测试 2,045 项通过，无跳过。

## 156 版 LinuxSystem 撤权后恢复原草稿回执

Linux x64 Server ZIP SHA-256 为 0128a034ec97f4c44b5a3eacad36c347cfb04dea0c4ff31219abc20715664616。变更涉及 Core 入口、停服宿主和 SQLite 仓储，使用完整候选包，在 151 版同一套 Ubuntu 私有 systemd 启动条件下运行[订阅实测脚本](../../Tests/Server/subscription-systemd-live.py)。宿主继续运行 148 版，服务主进程没有改变。

- 真实 HTTPS 下载和草稿替换后注入 SQLite 提交失败。撤去故障，授权仍在时命令返回 78。撤权后以错误阶段、其他操作号、被修改的草稿、硬链接和悬空暂存链接分别复核，均返回 75。
- 恢复原始测试字节并清除测试创建的暂存链接后，原任务号与操作号首次核对返回 0，再次执行返回 75。原时段为 Completed，回执与原操作号相同。草稿内容、inode 和修改时间保持不变，源站请求总数仍为导入和刷新各一次。Core 重启后订阅仍未激活。
- 回归已授权执行器的回执恢复、下载中断与撤权处理、在线接回和防重放。主机存储、订阅恢复和后台边界专项通过。没有证据证明文件已替换时仍保留未决状态，见[离线恢复说明](../proxy/recovery.md)。

## 订阅密文经平板直连恢复

SM-X510 通过 Wi-Fi 直连开发机两个临时 ASP.NET Core 端点。原库与目标库各自使用 SQLite 和 Data Protection 密钥环，业务恢复密钥、宿主和主体标识相同。只开放本次测试的来源地址和临时标识。使用生产订阅导出、恢复处理器和客户端 HTTP 调用。平板将原密文通过系统选择器保存并回读，逐字节一致，补填新来源后确认恢复。实际请求为导出和恢复各一次。目标订阅与草稿分配新标识，保留下载方式，未激活、无更新时间，原活动配置不变。平板一项 JUnit 和宿主数据库断言均通过。

前期临时端口映射曾出现断连和文件选择器超时，失败运行未计通过。最终脚本直接使用私网 IP，不使用端口映射。测试登录和列表为合成数据，未覆盖生产账户、TLS、真实订阅下载、不同宿主身份及跨机密钥交付。复核方式见[客户端验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。

## 158 版 WindowsSystem 安装与独立服务

Windows 11 Home 隔离虚拟机。Windows x64 发行包 SHA-256 为 acd4e8e7408e26f6b799ca26f2feb9b9ad96768cd873dbf33f99ed783e57548d。变更涉及启动入口、服务身份、独立程序和部署引擎，使用完整候选包。[系统版生命周期脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 以管理员身份运行 windowsSystem 模式，正常退出并输出八项通过记录。

- 核验五个服务、LocalService 续期进程、独立配置路径与敏感设置隔离、两个事件库。受控停服后 Server 从 2316 变为 10192 并恢复健康。Guardian 6124、续期服务 9936、到期服务 2352 和 Helper 6104 均未重启。此项只证明服务存续，不证明执行了 CA 续期。
- 代理受保护账本、暂存记录、授权头及禁用的 sing-box 服务注册均在停服前阻止不安全操作。保留重装后安装 ID、JWT 和审计身份不变，清空重装生成独立身份。
- 先后在保留和清空平台数据时单独保留 Guardian。卸载后监护授权消失，其余服务已删除。相同版本重装恢复监护，核对 Guardian PID、运行路径和配置摘要不变。两种模式的安装身份分别保留和轮换。最终移除测试安装，独立标记未受影响。
- 未使用可选到期数据生成器和真实第三方软件卸载。本轮未在 Windows 个人版重复执行。

## WindowsSystem 跨版本激活与回滚

在同一台干净的 Windows 11 Home 虚拟机用 [WindowsSystemUpgradeAcceptance.ps1](../../Tests/Deployment/WindowsSystemUpgradeAcceptance.ps1) 验证。基线 150 版 ZIP SHA-256 为 6fedcab3df9ac58bd9b013a404fb87550359b21f85a90003bfc101c1d3170252，目标为上述 158 版。变更涉及服务安装器及版本切换，两端均使用完整 win-x64 包。

- 150 版在本地回环启用自签名 HTTPS。升级到 158 后，原端口、安装 ID、JWT、审计密钥、PFX 摘要和受限文件访问保持不变，服务及健康检查通过。
- 测试进程在回环地址独占另一个端口，要求回滚到 150 时使用该端口。激活失败，安装器重新激活 158 并报告原版本通过恢复检查。测试另行核对服务路径、安装记录、原监听地址和 TLS 材料。
- 释放冲突端口后正常回滚至 150。五项断言组均通过，最终移除本次测试安装。未覆盖切换中宿主断电、外部 CA 或缺少续期能力标记的早期包。

## Docker 管理模块的正式路由检查

[DockerComposeHttpChecks](../../Tests/Server/RelaxKonOS.Server.Tests/DockerComposeHttpChecks.cs) 直接调用 DockerModule.MapEndpoints 枚举正式注册，核对 13 条读取、19 条管理读取和 28 条 POST，拒绝未列出的路由、重复注册、匿名访问及缺少权限策略。测试用本机 Kestrel 和模拟引擎验证匿名、观察者与管理角色，并对已移除的写入路径发起拒绝检查。Compose、观察、资源、控制及代理五组回归通过。此项属于服务端契约核对，不计作新的引擎实机写入。

## 158 版 WindowsSystem 独立证书扫描

使用上文 158 版安装包重新安装到干净的 Windows 11 Home 虚拟机。仅监听本地回环，禁用 Guardian 以免重新拉起 Core。确认内置证书模块启用，并在 Core 首次扫描前停止 Server。以安装记录中的 ID 和 `-ConfirmMachineChanges` 调用 [WindowsOfflineRenewalAcceptance.ps1](../../Tests/Deployment/WindowsOfflineRenewalAcceptance.ps1)。

- 虚拟机本地时间 00:02:53 启动独立服务，PID 736。00:03:19 确认 Server 已停止且尚无扫描记录。未调整时钟、服务周期或手工创建回执。00:17:53 唯一计划扫描开始并完成。操作和拒绝均为零，模块状态文件摘要未变化。
- 重新启动 Core，等待健康后再观察 75 秒，覆盖首轮调度。扫描回执文件摘要未变，原续期进程仍在，Core 健康。
- 此轮只核验 Windows 独立调度、写入权限和接回，无真实待续期证书。Ubuntu 隔离 CA 的签发证据不能代替 Windows 证书签发与部署。

## 159 版 Windows 部署互斥与卸载

Windows x64 Server ZIP SHA-256 为 9256a9cf3095e6fbc0211228833c7f212a0a574d71e4419260f6a06fc5c8674c。完整包用于验证变更后的安装和卸载脚本。运行[并发测试](../../Tests/Deployment/WindowsLifecycleLockChecks.ps1)时指定 windowsSystem 或 windowsUser 和包内 deployment/bootstrap 目录。父进程持有相同名称的对象，子进程使用不存在的临时安装路径与随机安装 ID 测试修复和卸载，两个入口都在读取安装状态前拒绝。释放后到达安装身份检查，异常退出也释放句柄，未创建这些临时目录。

| 环境 | 结果 |
| --- | --- |
| WindowsSystem，Windows 11 Home 虚拟机 | PowerShell 7 跨进程检查通过。Windows PowerShell 5.1 被虚拟机执行策略阻止，未更改策略 |
| WindowsUser，普通令牌 | 本地 PowerShell 7 和 Windows PowerShell 5.1 空目录用例通过。未操作现有安装，未复测 UAC |
| WindowsSystem，158 升至 159 | 独立扫描验收后原地升级，安装 ID、回执摘要和原监听地址不变，Guardian 仍关闭。按原安装 ID 明确清空后无服务、进程、平台程序和平台数据残留。本轮虚拟机暂存目录已核验并删除 |

两个 PowerShell 版本各通过 94 项激活模拟和 73 项服务程序模拟。证书升级 10 项通过。上述跨进程拒绝未模拟宿主断电。

## 160 版 LinuxSystem 订阅在校验期间撤权

Ubuntu 私有 systemd 使用 Linux x64 Server ZIP 7a3b4fd2fdff06ab2449e30d85285a3947390ee3521ac0a306198909c73548dc。此次修改 Core 内的订阅调度和写入事务，按 151 版方法加载完整候选包。宿主继续运行原服务，PID 未变。

[实测](../../Tests/Server/subscription-systemd-live.py)用 inotify 等待真实 HTTPS 下载结果写完暂存文件后撤权。执行程序返回 75，原草稿逐字节不变，无暂存残留、写入意图或刷新回执。原时段仍归 mihomo.fetch.offline，状态为 Failed。其余下载中撤权、中断结案、回执提交失败与重启接回场景通过。主机存储测试另行断言在校验返回后持有发布锁时复查授权，授权有效时正常完成。已登记的写入意图不因后续撤权自动取消。

## 161–162 版 WindowsSystem 订阅刷新

本次改动涉及 Core、独立服务入口和部署权限，需要完整 Windows x64 Server 包。Windows 11 Home 隔离虚拟机使用 PowerShell 7。桌面卸载预览四模式、Android 服务名称契约、代理驻留、宿主存储、代理配置、订阅恢复及订阅边界测试通过。

| 版本和模式 | 实测结果 |
| --- | --- |
| 161 WindowsSystem | 已复现安装器创建空 engines\mihomo 后卸载器按保留运行时拒绝清空。核实无运行时后只删除本轮创建的三个空目录，按 ID 清理。162 起只在 engines 上设置继承权限 |
| 162 WindowsSystem，启用 Guardian | 六服务运行和 Core 恢复、保留重装及身份稳定通过。保留 Guardian 时因卸载器仍绑定旧脚本摘要而拒绝。未放宽检查，163 同步更新摘要并增加发布前回归 |
| 162 WindowsSystem，关闭 Guardian | [订阅独立运行验收](../../Tests/Deployment/WindowsSubscriptionAcceptance.ps1)通过。使用空白回环安装、内置 Proxy、无现有策略，指定包目录、安装 ID 和 ConfirmMachineChanges。策略存在时保留和清空两项卸载均拒绝，Core 和订阅服务进程未变。停服期间独立服务只将授权的原 Core 下载标为 Failed，未改变模块选择。管理员核对有效授权返回 78，撤权后返回 0。Core 接回后将原离线下载标为 Failed，原三条操作保持唯一，健康检查通过 |
| WindowsUser | 本轮仅运行契约、拒绝交互启动和安装脚本模拟。个人版不注册订阅服务，未重复 UAC 整机验收 |

162 脚本对应提交 c443353de，后续扩展了草稿写入场景。162 包 ZIP SHA-256 为 8d1e85122a0432eb2958285259e2b50aa1b12b98f74c48c9dca2cf00a0ea349b。三条独立测试记录用于模拟下载中断，无关联订阅、URL 或私密材料。上述结果仅证明实际服务和 Core 在授权范围内接管既有时段，未覆盖 Windows 真实 HTTPS 下载、原生校验或写入草稿。

## 163 版 WindowsSystem 六服务安装与 Guardian 接回

Windows x64 Server ZIP SHA-256 为 27bc2a7887bb57e9bd4328f3df7a6bed4270c2790965c6a433b3619b8687f5b4。完整包用于复核卸载器和所绑定的 Guardian 校验脚本。修复后 PowerShell 7 和 Windows PowerShell 5.1 各通过 89 项服务检查，四模式预览摘要和发布包隔离清空测试通过。

- Windows 11 Home 虚拟机运行[系统版验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，使用 windowsSystem、解压后的 Bundle 和 ConfirmMachineChanges。Core 自动恢复期间 Guardian、Helper、到期、续期和订阅服务 PID 未变。入站授权记录、已停用的 sing-box 注册和未决事务均在停服前阻止相应卸载。
- 保留数据重装后，安装 ID、JWT 与审计身份未变。清空重装后身份全部变化。保留 Guardian 的两次卸载分别保留和清空平台数据，重装接回后 Guardian 进程与配置摘要未变。最后卸载清空成功，平台目录外独立标记仍在。
- 在复测中的已运行实例另行执行脚本新增的 Assert-SubscriptionPermissions。专属 SID 在数据库、草稿和日志目录上具备修改权限，对引擎仅可读和执行，对配置和状态仅有读取权限。未发现向该 SID 授予 Core、到期、续期配置，受管证书、Compose、Guardian、入站和到期审计目录的访问规则。此项只核对服务 SID 的 ACL，不证明 LocalService 账户下所有资源均相互隔离。

### 163 版 WindowsSystem 中断写入恢复

系统版卸载后在同一隔离虚拟机安装仅监听回环的新实例，关闭 Guardian，保留内置 Proxy。使用[扩展后的订阅验收脚本](../../Tests/Deployment/WindowsSubscriptionAcceptance.ps1)，在全新 SQLite 插入三条模拟中断的下载和两条模拟已经替换文件但缺少回执的写入。两份未启用草稿均有原操作标记、摘要和获取时间，订阅来源仅填不可解密的占位值。使用专用测试注册表键，不改已有策略。

- 保留、清空卸载均在停服前拒绝。Core 停止时，独立服务仅结案授权范围内的下载和写入。草稿写入补齐原回执，原时段为 Completed，未授权写入仍为 Pending。
- 提升权限的核对命令在下载和写入授权有效时均返回 78。撤权后分别返回 0。原写入变为 Completed，原下载变为 Failed。两份 YAML 摘要不变，获取时间和操作 ID 与原记录一致。
- Core 恢复健康并结案剩余下载，独立服务 PID 未变，仍为原五个时段和两个订阅。测试覆盖回执恢复，未覆盖 Windows 真实来源解密、下载、Mihomo 原生校验及首次写入。
- 已按安装 ID 清空测试安装，核对服务、进程、平台程序和数据、临时策略均无残留。核对三版暂存目录的完整路径、清单和链接后清除。

## 165 版原生校验前的运行时身份

校验器位于 Server 内，Windows 安装脚本也涉及订阅服务的目录权限，因此使用完整包。原生校验仍由内置 Proxy 调用，未替换服务或增加下载源。注册检查 41 项和配置发布检查 23 项通过。

- LinuxSystem，Linux x64 ZIP c811fad192970a21796b219bd2e20fb73a08ff5c19a2cc30cc3d498036cb16af。Ubuntu 私有 systemd 容器首次导入返回 400。将夹具中 sha256sum 的小写摘要改为安装器写入的大写格式后，用同一包重新验收通过。覆盖真实 HTTPS 导入、独立刷新、在途与校验后撤权、手工编辑冲突、进程中断和接回。宿主服务 PID 未变。
- WindowsSystem，Windows x64 ZIP 9f66b7ee4b2703f92d70feb23fcdd4906b5a12118a62d26cb4756ef091467c14。虚拟机确认订阅 SID 在代理根目录仅有非继承的 ReadAttributes。正式服务可解密 LocalService 生成的固定测试来源并领取时段。两条任务均在下载阶段记录为 Failed，未产生草稿写入回执，暂未定位具体失败步骤。管理员直接 HTTPS 读取两份固定测试内容成功，不能证明服务身份下载成功。

### 166 版 Windows 原生校验分层复核

使用清单固定的 Windows x64 归档 mihomo-windows-amd64-v1.19.30.zip，SHA-256 为 22c09fd67673895ef7cd6b1820563918275c3d316f2462b306208675118db3c0。[托管运行时测试项目](../../Tests/ManagedRuntimes/MihomoRegistrationChecks.cs)新增 runtime-mihomo-windows-validator 参数，后接归档路径。在本机临时目录通过真实进程核验有效配置、无效出站和安装记录摘要不匹配。未操作本机已有 Server。

WindowsSystem 166 初次实测使用 ZIP 8f8fa90401421adfa4aaf4bb7b5b12bcb9c583db2e921fe3000a29ff8ac1f104，固定诊断分类确认已下载有效响应，草稿阶段返回 proxy.runtime_integrity_failed。通过宿主存储、代理驻留、代理配置、订阅边界和恢复测试，附带的测试异常地址未进入诊断分类。

同一 166 包重新安装后，仅把订阅 SID 的 Proxy 根目录非继承授权由 ReadAttributes 改为 ReadAttributes 加 Synchronize，其他路径与原生文件不变。Core 停服期间 HTTPS 获取和有效草稿写入成功，无效路由由原生校验拒绝。将安装记录摘要临时置为全零后返回 proxy.runtime_integrity_failed，原文件与回执保持不变。恢复测试记录后 Core 独立写入另一份未激活草稿。通过安装 ID 卸载，未将手工授权作为安装包通过证据。

## 167 版系统订阅集成

Windows x64 Server ZIP SHA-256 为 0448d5e20c150b7af717dffdcac26ff6aad9b685816f3f8774a7aa53d6fc07f6，Linux x64 为 d26b6e9dfc759b5ebda55ebf5ce8702ba2b84de2a28fc607aa6525216f00c465。发布后的订阅执行路径由 Core 与独立服务共用，Windows 还改动了安装器权限，因此使用完整部署。Windows 交互宿主的 PowerShell 7 与 Windows PowerShell 5.1 各通过 90 项模拟服务检查。

- LinuxSystem 使用与 165 相同的独立 systemd 启动环境和真实 HTTPS 测试源。首轮导入、停服刷新、撤权与并发编辑、下载期间强杀、中断时段结案、回执原子提交和在线接回均通过，原宿主服务 PID 未变。
- WindowsSystem 在 Windows 11 Home 虚拟机按[原生订阅验收流程](../../deployment/README.md#在隔离-windows-上验收原生订阅刷新)全新安装。独立测试服务 ZIP SHA-256 为 c6c973672aba0fd841d4b3ed96eed4fcc7b13d2127062399a15bd25489c4321b。未追加手工权限，订阅服务专属 SID 权限核对通过。测试来源由 LocalService 使用本机密钥环加密。订阅策略存在时，保留数据和清空数据卸载均在停服前拒绝。

### 167 版 WindowsSystem 数据库复核

[验收脚本](../../Tests/Deployment/WindowsSubscriptionNative.ps1)核对草稿操作标记、原内容摘要、回执和失败原因。服务从固定公开 HTTPS 响应取得两种输入。只读复查四条记录处于同一 UTC 小时时段。

| 数量 | 执行记录 | 结果 |
| --- | --- | --- |
| 1 | mihomo.draft.offline | Completed，Core 停止，独立服务成功解密、获取、通过原生配置校验并写入非活动草稿 |
| 1 | mihomo.fetch.offline | Failed，未知出站被 Mihomo 拒绝，记录 proxy.config_invalid，无成功回执且原稿未变 |
| 1 | mihomo.fetch.offline | Failed，合成安装记录的程序摘要与实测值不同，记录 proxy.runtime_integrity_failed，未改写原稿 |
| 1 | mihomo.draft.core | Completed，恢复可核验记录后 Core 更新另一条订阅，原时段不重放，没有启用配置或留下暂存草稿 |

Core 接回健康。运行结束后核对临时服务、策略、程序与运行时记录均已撤回，再按安装 ID 清空测试实例。未留下 RelaxKonOS 服务、进程、程序目录或数据目录，三版验收暂存目录均已核验清除。

测试使用官方归档内的真实校验程序，临时安装记录、原始非活动草稿和加密来源数据由测试代码准备。未验收 Windows 上从管理客户端创建订阅、安装第三方服务或启用代理流量。WindowsUser 不安装该执行器，本轮未做 UAC 重装。

## 168 版 WindowsSystem 私有 ACME 离线续期

本轮涉及 Core 传输、内置证书执行程序集、独立服务和系统安装器，采用完整 Windows x64 发布包。ZIP SHA-256 为 `0a2f0b62cae94ff85a3bebe950d585719a7fb60a16035d02496e9591455afa14`。独立验收程序 ZIP 为 `6a36feeb448bf7819bf4f05d8e1cb238c4bff5cd2d5f15aad76442c5956c6ffa`。[复验步骤](../../deployment/README.md#在隔离-windows-上验收私有-acme-离线续期)使用 Windows 11 Home、仅回环监听、关闭 Guardian 和独立 Pebble v2.10.3。测试根证书仅在 ACME HTTP 客户端信任，不注册到 Windows。

- 本机 PowerShell 7 和 5.1 各通过 101 项服务配置检查，另通过 10 项证书升级检查。服务端通过 acme-code、offline-renewal、certificate-renewal-records、certificate-binding、certificate-replay、host-storage、module-domain-boundaries、resident-module-catalog。私有 CA 回环 HTTPS 验证覆盖错误名称、系统默认不信任、跨源、明文与重定向。
- 首轮脚本在 SCM 显示运行时提前停止 Core，遗留 package-startup.json。四分钟后未生成日计划，仅有首次签发的一单，续期未通过。退役该轮专用测试证书与账户，在同一安装重新生成测试 CA。修订后的脚本等待健康和启动标记由 Core 自行清除。

- 第二轮证书 `b5cef031-be53-4dee-a952-ddcae2e10e68`。独立测试程序使用内置 ACME 执行程序集、元数据仓库与证书存储首次签发，提供 HTTP-01 回环文件端点。测试挑战目录显式授予 Core、续期服务 SID 修改权限。账户与有效期 110 秒的测试叶证书均在虚拟机生成。
- 仅启动 SCM 的 RelaxKonOSCertificateRenewal，LocalService，PID 7596。Core 与订阅服务停止。两分钟后自然完成扫描 `fca3a9de-2a42-4080-a701-ed86bc07d633`，零拒绝，唯一续期操作 `fef62d20-0d16-4ec7-9d3f-66a41bc4c680` 成功。Pebble 日志共两次下单、两次完成。新版本从 `b2da56f1022a4e329fb2788e85d689eb` 切到 `9646d0f83a9941bba6f8883326be32b8`。测试程序核对新旧指纹不同、到期时间延长、创建时间不变、私钥可用、文件索引与数据库一致。账户公钥引用和修订保持不变，挑战目录清空，模块选择未变。

- Core 接回后 75 秒健康，续期工作进程保持同一 PID，SQLite 仍只有一次成功尝试。日计划 SHA-256 为 `7097e279496864e988f11d0a28f08fba37467d88de71d4cabbc060e6f79204f4`。独立调用 check-data-purge 返回 66，服务 PID 未变。
- 仅覆盖 WindowsSystem 内置模块。首次申请由测试程序发起，未走管理客户端。未验证公共 CA、真实 Nginx 或 Kestrel 监听器换证、Windows 跨机密钥恢复。WindowsUser 不部署此服务。本轮未重跑 Linux 私有 CA 实机测试。

### 168 版保留重装失败

同一测试安装在证书存在时执行正式清空卸载，按预期停服前拒绝，原 PID 保持不变。保留卸载后账户、两个版本及扫描与操作回执逐文件一致。原版本重新安装后发现 Core 与独立服务都采用了默认 CA，初次保留重装验收失败。原因是卸载器仅导出登录和观测身份。停止对应测试服务，退役本轮隔离账户和测试叶证书。

## 169 版 WindowsSystem 证书保留重装

Windows x64 发行包 SHA-256 为 `e6d91c6bcd2ecaa9153135fadf37eaa9cdbaf198dc40266f1f35fc2bacc10d2b`。修复卸载器，重新完整安装。两版 PowerShell 各通过 106 项部署检查，证书升级 10 项通过。桌面四模式卸载预览和入口摘要检查通过。

- 新安装再次完成两次 HTTP-01 和签发。扫描 `895c07d2-a0e3-44e1-9f1f-046cb80d9836`，操作 `3f97da57-7c59-4ecc-a1cd-ea655b7aac5d`，服务 PID 1316。Core 接回 75 秒后未重放。
- 首次把签发与卸载脚本放在同一 PowerShell 进程运行，已加载的 e_sqlite3.dll 阻止移除程序文件。结束该测试进程后重试保留卸载，部署配置摘要未变，重新安装后已恢复回环 CA。验收脚本现拒绝已加载该库的进程。
- 在独立进程完整重跑[证书保留验收](../../Tests/Deployment/WindowsAcmeRetention.ps1)。有受管证书时正式清空卸载在停服前拒绝。保留卸载后原程序及服务移除。重新安装后同一安装标识、回环端口与私有 CA 策略均保留，Core 健康，独立服务运行。账户、两版证书及密钥、文件索引、扫描与操作回执共 12 个文件的 SHA-256 均未改变，清空预检仍拒绝。此项验证同机保留，不包含跨机恢复或重装后再次访问已退出的测试 CA。

## 170 版 WindowsSystem 停服换发与 Kestrel 接回

本机将 FileCertificateStore 输出的真实 TLS 上下文接入 Kestrel，原 PEM 临时密钥在 Schannel 握手期间报 EOF。改用按服务身份临时导入的密钥容器后，acme-code、offline-renewal、certificate-renewal-records、certificate-binding、certificate-replay 全部通过。改动位于 Core 证书存储，虚拟机使用完整 Windows x64 包 `2de9743e57e7521e30e5f112e62cd5509701bb57eaf42b51396ec2dfa8442338`，握手测试程序包 `60f5765b9bae7bf94dc6200d16c472c5aabeeddcc48c9a8fd3b8a63b4c08dedb`。

- Windows 11 Home 自签回环 HTTPS，Guardian 关闭。测试程序用首次申请的 160 秒叶证书预置 Kestrel 默认绑定，正式 Core 启动后，域名 SNI 与直接 IP 均握手成功并返回 HTTP 200。旧版本 `590a8a210f834b9b9cd804227a9e99c5`。
- 停止 Core 后正式服务 PID 6676 完成扫描 `a8cff1d1-b44f-42e8-ab4e-4fc32f0843a2`，唯一操作 `c75fc6ee-7d7b-4796-933d-64b649e1d6b1` 成功，Pebble 共两单两次完成。Core 重新启动后和接回 75 秒后分别检查，两种连接均出示 `e19920d9e5b3465d81e610a43713d6bb` 对应的新叶证书且 HTTP 200。SQLite 绑定指向新版本，计划未重复执行。仅就绪轮询允许自签，独立握手校验实际指纹、有效期及 SNI 名称。首次部署记录由测试程序创建，不含客户端登录与提交绑定。未覆盖原绑定已经过期后再启动续期的情况。

## 171 版 WindowsSystem 默认选择的版本不一致

完整 Windows x64 ZIP SHA-256 为 `0cb5b8e432ec770698581fe6623cad7fa663d23940f05add39ffc23344185109`。本版调整了 Core 及离线执行器停止时的证书句柄释放。临时测试数据库和真实安装均复现另一项故障。扫描 `85384b7c-d7b4-46df-8b29-a40c0d6044ed` 的操作 `7bb4d188-519e-4acb-a2ae-fd4f1f0367c3` 成功。初始 kestrel 与 kestrel-default 均为 `41c1da7af83e46368128157581e500f3`，修订 1。换发后按证书 ID 只读查询，kestrel 已指向 `6df94aadc4954ede95933676b0ffa3c4`，修订 2，kestrel-default 的当前与上次成功版本仍是初始值，修订 1。服务恢复按证书 ID 选择默认绑定。监听器握手结果不能代替数据库两行的一致性检查。

## Windows 卸载进程自身的映射文件检查

171 版验收后，同一 PowerShell 进程加载 SQLite 退役测试证书并调用正式清空卸载，删除 e_sqlite3.dll 时失败。服务已删除，卸载未完成，重试因预检程序缺文件而拒绝。从校验过的原 ZIP 仅恢复 8 个缺失程序文件，原路径预检通过，使用独立进程完成正式清空卸载。

在 172 版测试机单独验证后续 Windows 卸载器源文件，CRLF SHA-256 为 `2707a8f830dc54770a8c9619d2317d4d621f2aa7bb9d1a2c500c339c7dbfd2ea`，该文件未打入 172 ZIP。[实机脚本](../../Tests/Deployment/WindowsUninstallModuleLockChecks.ps1)传入预期安装 ID、Bundle 和 Uninstaller，在每次调用卸载器时使用无关 ID。未加载和显式释放安装目录中的 SQLite 原生库时均在安装标识检查处拒绝。加载期间更早拒绝调用者占用，不执行卸载。两版 PowerShell 各通过 109 项部署断言，另通过 10 项证书升级和四模式桌面预览。未模拟其他进程的占用，也未验证所有文件锁或中断恢复。

## 172 版 WindowsSystem 证书续期与部署记录复核

Core 的证书部署仓库改为在同一事务内推进当前默认选择的版本，使用完整 Windows x64 发布包 `04f00183a214c2a7403e42e5ef5276e0082fb1582f85c26d59f5b24d2ba0ca88`。测试工具使用 170 版的同一归档。webserver、acme-code、offline-renewal、certificate-renewal-records、certificate-binding 和 certificate-replay 六组测试通过，覆盖续期另一个 SNI 证书不切换默认、默认换发后失败不回退到旧版本。

- Windows 11 Home，正式 HTTPS 安装、Guardian 关闭。首次握手版本 `5c38301eed794390be34f6ba77e74549`。Core 停止，独立服务 PID 6780 完成日计划 `04ab1bee-70f8-4792-a038-7f4bc293c793`，对应唯一成功操作 `bf181cd9-c03d-4b89-9f97-43c2a57fe2f4`。Pebble 共处理两个订单和两次完成请求，包含初次签发。
- 在已安装的 SQLite 数据库中按证书 `ed25d103-e893-4265-8443-917973a6ef62` 只读复查，kestrel 和 kestrel-default 的当前版本与上次成功版本均为 `c2a79235373540cdb8964c71f3969ad9`，修订均为 2。Core 接回 75 秒后，域名 SNI 与直接 IP 的新连接均匹配新证书并得到 HTTP 200。没有重复续期。
- 退役仅本次生成的绑定、证书与账户。另起独立进程，使用上节记录的新版卸载器和实际安装标识执行正式清空，通过。172 版归档自身未包含后续的调用进程 DLL 占用检查。复查无安装服务、进程、程序根和数据根，移除已核对目录清单的 168 至 172 版虚拟机验收文件。未修改开发机已有个人版安装。

以上为 WindowsSystem 内置证书模块、私有 CA 与 Kestrel 实测。未验证公网 CA、Windows Nginx 自动重载、跨机恢复、已过期绑定的自动接回、强制终止后的密钥容器清理，未在此轮重跑 WindowsUser、Linux 或真实客户端首次绑定。

## 173 版 WindowsSystem 独立续期与 Nginx 接回失败

在隔离 Windows 11 Home 的空白 HTTPS 系统版执行 [WindowsAcmeAcceptance.ps1](../../Tests/Deployment/WindowsAcmeAcceptance.ps1)，增加 `-VerifyNginx`。脚本同目录放置 SHA-256 为 `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e` 的 nginx-1.30.6.zip。完整发布包 `824e47b2b453e8275f83638ee890a8d7d13ddadf51ebb7842cf4bf1542aaf274`，测试程序 `5dbc112173e200d5779686607966c602188304ca999c56e5c8811ff38990b862`。为验证安装服务的身份和权限，使用真实 Server 与 Helper。测试进程调用 Helper 解包逻辑，预置站点和绑定，直接启动回环 Nginx。此项不覆盖 Nginx 的 SCM 托管安装或客户端发布。

- PID 2236 的 Nginx 和 Kestrel 首先都通过 SNI 和无 SNI 握手。停 Core 后，独立服务 PID 7544 完成计划 `c528a706-989a-4fac-8f8c-400cffec3f9e`，唯一续期 `85274bdd-061c-4c62-b2c5-b83dbdd96a44` 成功。Core 恢复前 Nginx 仍提供 `8eba6dff90844f738340b8c7861092d4`。
- Core 恢复后 Kestrel 两个选择均换为 `b4de864817bd44288c6c7e4c816577c5`。Nginx 操作 `faa7e5a2-fb05-43db-94f5-8e0fff8ec3dd` 返回 `webserver.reload_not_permitted`，部署记录保留失败且无成功版，握手未通过。实测 PID 文件授予 Server 服务 SID 读取权限，但归档中的 nginx.exe 仅允许系统和管理员访问，Core 无法执行发现所需的 -V。已将重载台账唯一性和幂等键检查加入验收脚本。

## 174 版 WindowsSystem 文件授权复测

Server 与 Helper 使用完整包 `83c4ff778c7ab35c0f9a5e907046ab246010705aaa867d958bddaaf37f6318f8`，测试工具 `668be33c244a6145424d974f28a1a8f609101374399ca45d88af8f716bb60a3e`。这轮沿用前台 Nginx。Helper 新解包与原子替换后，实际 Server 服务 SID 在 nginx.exe 上为 ReadAndExecute，主配置、mime.types、站点配置均为 Read。复查完整性文件未授予该 SID 访问权。八组本地回归通过，包括 Windows 权限、Nginx 原生、WebServer、ACME 执行、独立续期、续期回执、绑定和重放。

初始 Nginx PID 3960 与 Kestrel 均提供 `3bb8f215dc464ff5aad4759d6ac62a06`。独立服务 PID 4124，计划 `80481a9d-b45d-4221-85e5-ebb085dd0efe`，续期 `cb158bfb-6376-4ad1-8e99-3506403eb980`。重连后 Kestrel 切换为 `b22a35aaf87141b0badbc3b8a27c1694`，Nginx 操作 `270a2d1c-4075-47d6-81ba-40d1423aa704` 返回 `webserver.operation_failed`，未通过新证书握手。该错误没有保留可定位到具体调用的异常，不能据此认定失败点。173、174 两次均退出测试进程、移除绑定和临时 Nginx，按测试证书标识退役后按安装标识清空，核实无系统服务和临时目录残留。

## 175 版 WindowsSystem 受管 Nginx 续期接回

Windows 11 Home x64 隔离虚拟机，Guardian 关闭，回环 HTTPS，内置 Certificates 与 WebServer 启用。Core 的运行状态查询和 Helper 的文件权限都已变化，所以使用完整包 `a1b5e84a4ecce3e7fd74ecbf26c542c7502618c8a7c24ac1db1c1cfb8f74f0ad`。测试归档 `bee4ba497d51e2b67a7f09453866b71a5a3b0b327c78f34eeb6e430b5099da67`。使用与 173 版相同的 Nginx 官方包，按 [WindowsAcmeAcceptance.ps1](../../Tests/Deployment/WindowsAcmeAcceptance.ps1) 传入 Bundle、ExpectedInstallationId、FixtureSha256、ConfirmMachineChanges 和 VerifyNginx。另通过组件生命周期与安装来源回归。本地锁定 1.30.6 的回环重载试验通过一次探测失败回滚和两次正常发布，控制站点始终提供预期证书。

1. 测试程序调用 Helper 的解包、原子配置写入与服务启动逻辑。组件服务从单独的测试工具目录复制同源编译的宿主，目录不含 CA 密钥及挑战文件。实机检查 LocalSystem 服务 `RelaxKonOSComponent-Nginx-1FCCF67C9260` 的进程 4260 为 nginx 主进程 3772 的父进程，初始工作进程为 4640。Nginx 与 Kestrel 均提供版本 `cfe7a47150b3473eb010460e26d10b00`。
2. 停止 Core。LocalService 续期服务 PID 4328 在计划 `cfb1b987-7e2a-4609-ba39-c1276129bcc1` 中完成唯一续期 `59c4ed28-96a1-4d3b-8798-d585600d0ae8`。Pebble 共两个订单，两次完成请求，包含首次签发。待部署版本与新证书一致，尚无 Nginx 操作。此时通过原主进程握手仍取得旧证书。
3. 启动 Core 后，安装的 Core 和 Helper 完成一次重载 `1a685b43-ee34-412d-9751-63d96b947bd9`，幂等键包含实例、证书 `7c9514a1-4a85-4ab2-bd12-b54c28ec87fb` 和版本。主进程仍为 3772，工作进程改为 4636。只读复查 SQLite，kestrel、kestrel-default 和 nginx 的当前与上次成功版本均为 `f222a6f4abe244df85a53bff18e05c93`，修订均为 2。Nginx 记录关联上述两条操作，待部署项已清除。
4. 接回 75 秒后两个监听器的 SNI 和无 SNI 握手均核对新叶指纹、有效期和 HTTPS 200 响应。日计划摘要和独立服务进程未变，仍只有一次续期，Core 健康。测试移除站点绑定和独立组件，核对残余宿主 469 个文件与测试工具逐项一致后移入保护目录。退役合成账户及证书后，正式卸载器按安装 ID 清空。复查无安装、组件宿主、运行进程及临时目录残留。

此轮覆盖 WindowsSystem 新安装、私有 CA 及预置站点绑定。初次申请与挑战端点由测试程序提供。未覆盖客户端首次发布、已有实例权限修复、WindowsUser、公网 CA、离线时立即重载、跨机密钥恢复或重载失败后人工恢复。

## 176 版 WindowsSystem 三份台账清空预检

在 Windows 11 Home 隔离机使用新的完整系统包 `63d53c6b4853a857681c62d34ce108d09c8e63b91148d23fba73b6f0616a7201`，因为入口是 Core 的离线维护命令，操作与扫描文件有独立于 SQLite 的检查点。回环 HTTPS，Guardian 关闭，确认无已安装组件和证书。停止 Core、订阅和续期服务后执行 [WindowsPurgeLedgerChecks.ps1](../../Tests/Deployment/WindowsPurgeLedgerChecks.ps1)，传入安装标识、原包目录与 ConfirmMachineChanges。脚本只对不存在的操作文件写入合成记录，检查后按摘要移除。

- 已成功续期但有 Nginx 待部署项时，安装目录中的 check-data-purge 无标准输出并退出 66。原包卸载器在确认提示前拒绝清空，已运行的 Helper 进程与安装记录摘要未变。三个业务写入者此时已停止，未测正在执行的扫描竞态。
- 扫描引用的续期操作缺失、扫描未结束、原生回执待退役分别被拒绝。完整关联的终态三份记录和从未创建记录均返回 0 及唯一输出 purge-check-ok。该结果仅表示允许进入后续卸载步骤。
- P5 协调器、宿主存储、Windows 权限、Nginx 原生、WebServer、ACME 执行、独立续期、续期记录、绑定、重放十组测试通过。新增断言还覆盖重复操作、重复字段、无效 JSON、目录冒充文件、未决撤销、站点恢复状态矛盾与替换同内容文件后计划修订变化。

### 176 版真实台账与跨平台 CLI 对照

同一 WindowsSystem 安装接着用 175 版测试归档再次运行真实 ACME 与受管 Nginx 验收。Core 停止，独立服务 PID 1512 完成计划 `fa72adbb-ca5d-48c2-8e9b-7786ff2347ae` 与唯一续期 `41cddb29-dc56-4fc3-817f-ee62a8f993a0`。Core 接回后操作 `eca28a2a-e9b2-447f-acda-aa028d05668d` 成功。Nginx 主进程 9124 未换，实际握手从 `9925510dc6504e62a9ae322d3d02b523` 切到 `299b99be509f46deb8374fb62f0218a0`。Kestrel 和默认绑定与 Nginx 三条部署记录均为新版本，修订 2。接回 75 秒无重复。

移除验收组件后，仍有证书数据时 check-data-purge 返回 66。停写后仅退役测试证书、私有 CA 账户和三条部署记录，证书、续期扫描及 WebServer 操作文件逐项 SHA-256 均未变化，复查得到 0 和 purge-check-ok。正式系统版卸载清空成功。复查无服务、组件副本或本轮临时目录。此处退役由受控验收脚本完成，不代表已接入通用逐项业务销毁。

[Server 测试程序](../../Tests/Server/RelaxKonOS.Server.Tests/HostStorageChecks.cs) 新增 `--purge-ledger-cli-only`，通过 dotnet exec 调用同构建的 Server 命令行入口，使用测试项目运行时清单和新迁移的临时 SQLite 库。Windows 本机及 Ubuntu 26.04 LTS x64 普通用户各验证 14 次退出 66、2 次退出 0，拒绝时无输出。Ubuntu .NET 10.0.16，临时依赖归档 SHA-256 为 `8bfefb948a6d416ed6453bab5c3e7bf3949bd618b321f67f4b0add69beb94b7f`。核对临时目录已清理，安装中的 Core PID 2627 未变。Linux 本轮只执行 CLI，未运行安装器或卸载。

### 177 版 Linux 个人版分步卸载与停服竞态

Ubuntu 26.04 LTS x64 普通用户运行 [LinuxUser 验收脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)。本次改动涉及 Server 子命令和安装引擎，使用完整 `0.3.0-dev.stateless177` 发布包，SHA-256 为 `bdca1d489e1a8f47dc634890c1800600af5cb65c943e8483fa1a3f106f427f0c`。每轮使用独立 HOME、四个 XDG 根和回环端口。脚本前两项参数为 ZIP 和摘要。下表记录引擎回执中的计划号。Guardian 开启行对应移除其程序，额外核对 executor.guardian 在 platform.binaries 之前。

| 选择 | 保留数据 | 确认清空 |
| --- | --- | --- |
| false | `uplan-c976336a9a574aafbb6593e1b93fa50c`，4 步 | `uplan-85cede795136459ab9d8efbcbdae94a0`，5 步 |
| true | `uplan-39973be0adaf4bba9b9e72767e401f01`，5 步 | `uplan-5017c0cd10504302928475fc2db3a14b`，6 步 |

- 四轮分别通过 12、19、13、21 项检查。两次 false 中，后一次增加停服竞态。两次 true 中，后一次增加 `--fixture deployment/launcher/relaxkonos-deploy.sh`，通过正式启动器执行保留独立 Guardian 的两种卸载，重装后查询原操作均未触发第二次卸载。引擎的阶段回执与启动器操作结果分别核验。
- 保留重装核对安装 ID、密钥摘要和测试数据，清空重装核对新身份及外部文件。11 类未决 Docker 操作、两个 Compose 根的隐藏源文件和悬空台账、未决模块启动、Mihomo 与 ACME 保留材料均在停服前阻断清空。保留 Guardian 时确认独立 IPC 密钥、Agent 和子进程连续，停服期间负载故障和恢复事件由 Core 接回。
- `uplan-069f949cf13f42869957fa9a459f7c74` 使用 pidfd 暂停本轮临时 Core，待其收到停止信号后换入字节相同、文件身份不同的安装清单。恢复进程后卸载退出 66。停写已完成，修订复核失败，独立性检查、程序移除与数据清空均未执行。确认程序和数据库仍在，恢复清单后正常清空。
- Ubuntu 7 项个人版范围检查与 4 项挂载检查、Server 的 P5、宿主存储与清空命令测试、桌面四模式摘要检查通过。临时发布包和日志已清理，宿主系统版 Core PID 2627 未变。未覆盖断电、跨进程恢复、真实业务逐项销毁和其他三个模式的协调器接入。

### 178 版 Linux 个人版移除程序后再检查平台台账

同一 Ubuntu 普通账户使用 `0.3.0-dev.stateless178` Linux x64 完整包，SHA-256 为 `c7a152363bd3c9c6f72b56d91b041d2d375a63e004973ab37ed27d9f34fc7a6c`。协调器在程序移除后仍需执行真实 SQLite、模块、证书、WebServer 及 Compose 检查，因此更新 Server 和引擎后重新打包。每行均使用全新临时 XDG 目录。

| [脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)追加参数 | 通过项 | 保留计划 | 清空计划 |
| --- | --- | --- | --- |
| `false` | 15 | `uplan-0b6f62c7b2f44988b3e3d350f16c50a1` | `uplan-efbce7e6c1e5427a9519414bc5eabb59` |
| `true --fixture <启动器>` | 21 | `uplan-f60ac70f33cc46b987195d0db711331d` | `uplan-cc1066cef2d34ed882f9acdf8db7b044` |
| `true --authenticated <启动器>`，扩展控制权测试前 | 46 | `uplan-377647c2d28a45d497e623ca7b63e3ed` | `uplan-3d2c46bd25ae4f37bb28f8c37dce47cb` |

- 停服时替换同内容清单再次被拒绝，计划 `uplan-46162f4a39f44e0db5ea5bdb185e031a`。计划 `uplan-0d1853dcd71148c8a0712f4e4abdeb69` 在实际删除程序后由测试命令包装脚本向临时 SQLite 库提交一条未决容器操作，无真实容器变更。卸载返回 66，platform.binaries 已完成，CleanPlatformData 返回 `uninstall.user_purge_drift`。数据库、未决行、安装 ID 与密钥摘要均保留。仅删除该行后使用同包重装，安装 ID 和密钥未变，服务健康，最终确认清空成功。
- 正式启动器在保留独立 Guardian 的两种卸载后都支持结果重放。直接引擎另核验 4、5、6 步回执。8 项 Ubuntu 个人版范围检查含错序批准，另通过挂载、四模式桌面摘要、P5、存储与离线命令测试。
- 真实 PAM 四次登录。设置与注册表条件修订、浏览器历史与加密书签、终端重连、文件编辑和冲突、原生 Git 工作树、任务管理器进程身份、Guardian 脚本幂等与离线事件接回通过。Docker、Squid 原生状态和防火墙在个人版拒绝访问。清空后旧令牌和旧工作区被拒，告警记录重置，外置密钥恢复书签及默认停用的 Guardian 定义，显式启动测试进程成功。此处在同一宿主重装，未覆盖跨机密钥迁移。

### 178 版会话接管与 Windows 原生窗口

同一 Ubuntu 主机、同一普通账户、两个 Linux 设备身份。扩展 [PAM 验收](../../Tests/Deployment/linux_user_authenticated.py) 后使用 `false --authenticated` 通过 29 项，保留计划 `uplan-f982e81a2d7c476e8fbdc3e4970118ef`，清空计划 `uplan-0684887356f240c8a6f0ae56cccb9350`。启用 Guardian 并传入正式启动器，`true --authenticated <启动器>` 六次 PAM 登录、48 项检查全部通过，保留计划 `uplan-a245095ce6c94c848bd65e68d04abe73`，清空计划 `uplan-cbb63fa4dcf64d08b961ac8d9baa9b46`。测试后已清理本轮临时发布包、脚本与日志，系统版 Core PID 2627 未变。

- 清空前将访问令牌、工作区、语言和 Git 引用暂存于已解除目录链接的私有 tmpfs 文件。重装后原访问令牌返回 401，新会话对原工作区和 Git 引用均得到 404。按同一路径重新解析后，工作树引用更新，原文件内容和仓库仍可读取。
- 以设备 A、设备 B、设备 A 顺序登录相同工作区。读取告警列表验证活动会话读权限。对随机不存在的告警请求解决，当前控制会话进入业务处理并返回 404，旧会话在鉴权时得到 403，未修改任何告警。A 再次登录仍沿用原设备 ID，只有新会话获得控制权。两端互用 Git 引用均得到 404，原会话可读取自己的引用。B 注销后读取告警返回 403，原引用返回 404，A 新会话仍可管理。该测试使用真实登录和 Unix 套接字，不涉及两台物理设备。
- 使用 `false --desktop-files` 和 [Windows 控制器](../../Tests/Deployment/desktop_file_sessions.py) 通过 SSH 只读桥接执行两轮 [原生文件窗口](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/LinuxFileSessionChecks.cs)。清空后重登，目录从 first.txt 切换到 fresh.txt，图片查看器读取的 SVG 宽度从 120 变为 180，关闭后释放图像，记事本和代码编辑器均显示第二版内容。仅桥接测试目录、文件和图像响应，未验证桌面直接网络登录、选取文件或跨设备保存。

### 179 至 181 版 Linux 卸载协调与挂载检查

本轮涉及 Server 协调子命令、系统卸载引擎和桌面预览，使用完整 Linux x64 Server 发布包。179 版在隔离检查中出现 Python 变量重名，未部署。180 版 SHA-256 为 `1cfe53a11545f6469e39ebc23a880ee36d3e837a100745a62a5e8f1f54b9c713`，私有启动中第一次保留 Guardian 返回 66。诊断副本定位到挂载来源解析，systemd-nspawn 给 /proc/kmsg 和 /proc/sys/kernel/random/boot_id 使用的 tmpfs 来源带内核 `//deleted` 标记。180 版的预检拒绝可能由该误判触发，不作为各项保护通过的证据。

181 版 SHA-256 为 `5e7aa2cfb35d31834acee1a11c10322f58e81a7bc6e8a9f4558dfc9e40dccee6`。系统卸载器的 LF 文件摘要为 `099c91adf2796bbf5b85512d405b9af00aa8f26f225bab2040f66797e20e5fb7`。核对 ZIP 中脚本与工作区一致。原挂载来源仍参与设备与目标核对。五项挂载测试覆盖同设备拒绝、嵌套目标拒绝、歧义来源拒绝和反向绑定。

- Ubuntu 26.04 LTS x64 普通账户通过 26 项 [私有文件系统检查](../../Tests/Deployment/retained_component_checks.py)，使用模拟 systemd 和协调子进程，覆盖 Guardian 拒绝、越序请求、清空拒绝后身份保留、重定向恢复目录和组件回执。另通过 8 项个人版范围检查、23 项桌面 Linux 预览脚本检查。Windows 本地增量构建曾载入旧客户端摘要，重新编译后桌面四模式预览、128 种选择及六组启动器选项测试通过。Server 的 P5、宿主存储和清空命令测试通过。
- LinuxUser 在临时 XDG 目录、Guardian 关闭时通过 15 项。保留计划 `uplan-847aa343254e4d04881d0e44c8d40c3c`，清空计划 `uplan-18e332a7d6ee4f11903dd34ee25d2dcb`。停服替换清单和移除程序后新增未决操作两项阻断及原身份重装再次通过。

### 181 版 Ubuntu 隔离 systemd 与独立 Guardian

[启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 在独立根目录、进程和仅有回环接口的网络中使用 Ubuntu 的 systemd-container 259.5-0ubuntu3.4，工具包 SHA-256 为 `b61524b292ff3784df6dfb4f2fded6e708efc2f4631c879c1b0951a63e5f8a32`。运行 [系统版实测](../../Tests/Deployment/linux_system_guardian_live.py)，使用 181 版完整 Server 包。宿主 Core 在隔离测试前后仍为 PID 2627。

| 选择 | 保留平台数据 | 确认清空平台数据 |
| --- | --- | --- |
| 独立 Guardian 保持运行 | `uplan-4125de228f9649eca94a44d52654f574`，4 步 | `uplan-75081500478e4d3488895a6656f9a557`，5 步 |
| 移除 Guardian，显式选择 Mihomo | `uplan-4281824b980a460b9bda4e1e32a3532d`，5 步 | `uplan-4944de4175814dd99a362e9ace7918dc`，6 步 |

- 通过真实服务和三个定时器的归属及停止检查。保留 Guardian 时，原进程和受监护进程心跳持续，平台程序缺席三个看门狗周期，确认 Core 没有被重新拉起。两种重装均接回原负载，修改端点被拒。停服期间独立证书服务完成一次受保护扫描，没有发起真实 CA 申请。
- 显式选择 Mihomo 仅检查无残留，未卸载真实代理。组件回执在平台计划之外单独核对。相同内容替换组件检查点、终止实际维护进程后的未决意图、部署环境混入额外组件均未导致继续清理。模块状态和归属保留。
- 计划 `uplan-9fc48ca7da1640d2bdc3c622ee3a5376` 通过测试包装命令在删除程序后写入一条未决容器操作。平台程序完成、平台数据失败，错误码 `uninstall.system_purge_drift`。确认安装记录标为已卸载，原三个身份字段保存在 0600 文件中。撤销测试行后直接重装，安装 ID 和三个字段不变。最终计划 `uplan-c98a92db134d49c9a90d408a21aa2b33` 清空成功。没有在宿主制造未决事务或中断维护进程。

### 181 版 Ubuntu 测试宿主升级、清空与保留重装

在授权清空的 Ubuntu 26.04 LTS x64 测试宿主上运行 [系统版验收脚本](../../Tests/Deployment/linux_system_stateless_acceptance.sh)。传入核验后的 181 版发布目录、`0.3.0-dev.stateless148` 和 `--confirm-purge-and-reinstall`。旧版受管证书目录为空，初始清空预检通过。升级后复核原安装 ID、JWT、审计密钥及实例标识的摘要，均未变化。核对实际安装的卸载器与包内文件相同。安装 ID 不匹配与保留 Guardian 同时选择 FRP 卸载均在停服前拒绝。

| 系统版计划 | 阶段 | 结果 |
| --- | --- | --- |
| `uplan-c495010c8ff540c08a00a07e830695cc` | 6 | 移除 Guardian 和平台，清空后重装，四项身份全部更新 |
| `uplan-8243bd95da4a460b82f04c33adff3451` | 5 | 保留数据，重装后原测试文件和四项身份均未变 |
| `uplan-6971c95b90554263bb62b505d6205f5e` | 6 | 再次清空并重装，原测试文件消失，四项身份再次更新 |

未决事务与内嵌 Mihomo 目录均在停服前阻止清空。每次清空核对四个系统服务和三组定时器及关联服务文件已移除。每次重装核对四个系统服务和三组定时器处于活动及启用状态，回环健康检查成功。Nginx、Squid、Docker、Mihomo、sing-box 的 MainPID、ActiveState 与 UnitFileState 在验收检查点均与初始快照相同。最终保留已安装的 181 版，Core PID 282790，LAN 5000、Guardian 和 Docker 访问已启用，文件权限为 restricted。

### 181 版 Ubuntu 宿主重装后的生产接口

[系统版认证脚本](../../Tests/Deployment/linux_system_authenticated.py) 对已安装的 181 版执行 `--docker-handover` 与默认检查，两次退出码均为 0。PAM 输入经 SSH 标准输入传递，登录前在宿主核对 TCP 对端套接字和服务可执行文件。测试使用普通账户的两个设备身份。默认组现在也在结束时注销并核对告警读取撤权。

| 应用或范围 | 核验结果 |
| --- | --- |
| Docker 与控制权 | 接管后旧控制端仍能读取 11 个授权入口，管理动作被拒。刷新为观察者后仍无管理权，两个会话分别注销后观察与管理被拒。引擎重启仅评审，未确认的停止请求未执行。资源清单与本机 CLI 数量一致，旧引擎安装、镜像导入导出及构建、卷、网络和 Compose 草稿直写路由下线。 |
| Nginx 与 Squid | Nginx 原生服务发现、站点图、修订与路径隐藏通过，未提权只提供读取。旧站点路由及 Squid 整份配置写入已下线，未确认发布被拒、未知操作没有成功回执。 |
| 防火墙与 Tailscale | 防火墙读取与宿主状态核对、旧接口拒绝、缺失回执检查通过。Tailscale 读取与宿主状态一致，控制评审和无控制台操作拒绝通过。未执行防火墙断连恢复、Tailscale 登录或退出。 |
| Guardian 与其他读取 | 监护状态、事件日志和 Core 心跳检查点通过。SMB、隧道、PostgreSQL 和 MySQL 观察入口可访问，未由此推断底层实例已登录或可变更。 |
| 业务恢复 | 未提供外部恢复密钥的系统版按预期拒绝订阅及部署描述恢复，未下载订阅。未验证跨机成功恢复。 |

Windows 侧使用 Ubuntu 实际 LAN 地址直连 5000，先核对 SSH 主机密钥与已有会话一致，未使用端口映射。匿名 GET `/api/v1.0/server/host-operating-system` 返回 200 且仅有 kind=ubuntu。server/capabilities、auth/me、docker/inventory 和 webservers/native 返回 401。外部访问 /healthz 与 /ready 返回 404，符合 [回环限制](../../RelaxKonOS.Server/Endpoints/HealthEndpoints.cs)，宿主回环 /healthz 返回 200。该直连验证没有传递登录凭据。回收本轮临时工具、脚本和测试归档后复查当前链接为 181 版，Core 仍为 PID 282790。

### 182 版 Windows 系统版分步卸载和晚到事务

Windows 11 Home 虚拟机，系统版本 10.0.26300，PowerShell 7。Windows x64 Server 包 `0.3.0-dev.stateless182`，SHA-256 为 `8beec2b0d32995392f52cbc2e3733a969e78d6e3b163541aa9c6cd26a2e82020`。本次变更涉及 Server 维护命令和引导脚本，需要完整发行包。解压前在虚拟机核对摘要，使用 [WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 指向完整解包目录，传入 `-Mode windowsSystem -ExerciseLatePurgeRefusal -ExerciseCleanupRetry -ConfirmMachineChanges`。脚本检测到既有实例会退出。11 项检查通过，包括六服务健康、Guardian 自动拉起 Core、未决操作和代理归属在停服前阻断。

| 本次卸载的计划号 | 完成步数 | 观察结果 |
| --- | ---: | --- |
| `uplan-aef1f1f0ba2247b6ada1fc8ac7d5a1a4` | 5 | 移除 Guardian 和平台程序，保留数据。重装后安装 ID、JWT、审计身份和到期凭据审计密钥连续。 |
| `uplan-76621f01bc894ae3bb3b722e70c38bf8` | 5 | 在程序已移除、写回安装记录时注入模块启动标记。第六步按预期拒绝，平台数据目标返回 `uninstall.system_purge_drift`。安装记录显示已卸载，标记与业务哨兵均在。只移除注入标记后，原身份重装通过。 |
| `uplan-481603a42b384120b7aea2c6d29183af` | 6 | 混合组件选择被拒后，撤销模拟的 Mihomo 归属冲突，显式选择该组件重试。独立组件回执仅有该项，五步完成并保存在清空范围外。平台清空后重装使用全新身份。 |
| `uplan-90397b4e4f8849b3b8081d35a238cf51` | 4 | 保留 Guardian 和平台数据，只移除平台程序。原进程和配置摘要跨重装保持一致。 |
| `uplan-d47b4b4f9e2846deb1ee8e66ffb1fb29` | 5 | 保留 Guardian，移除平台程序和平台数据。原 Guardian 进程接回新平台身份，监护授权重新建立。 |
| `uplan-973ce796c5ff4e84a3fb80bda2d75e5b` | 6 | 最终移除含 Guardian 的测试实例，独立文件未变。复查服务、进程、程序和数据根、组件回执测试目录和临时协调器均已清理。 |

每份回执前三步分别为停写、修订复核和独立性检查。故障注入使用 PowerShell 断点，生产路径没有测试开关。测试未移除真实第三方 Mihomo 实例，未模拟断电。完整流程使用 PowerShell 7，Windows PowerShell 5.1 另测两类回执和发布包预检。两种 PowerShell 均通过组件及平台回执合计 18 项篡改拒绝测试。Server 的 P5、存储、清空账本和客户端四模式预览检查通过。

### 182 版 Windows 个人版协调管道

在 Windows 上运行 `python Tests/Deployment/windows_purge_checks.py --bundle <182 版完整解包目录>`。Windows PowerShell 5.1 从引导脚本中只加载管道读写、步骤分派和回执核对三个函数，在临时目录启动发布包中的真实 `coordinate-user-uninstall`。停服、UAC 和删除用本地测试函数记录，台账复核使用临时 SQLite 和模块文件。

保留数据及正常清空的步骤顺序正确。模拟取消授权时平台程序步骤失败，数据步骤记为未执行。在程序步骤写入未决标记后，清空返回 `uninstall.user_purge_drift`，未调用数据动作。带着未决标记再试，停写后的修订核对失败，未进入独立性与删除步骤。本项没有在交互桌面安装或移除专属 Helper。

### 183 至 184 版 LinuxSystem 原生 Nginx 监听端口

使用 Ubuntu 的独立 systemd-nspawn 启动环境、私有回环网络、发行版 Nginx、非 root Core、PAM 与 Helper。Server 和 Helper 的授权与重载判断同时变化，使用完整 Linux x64 Server 包。测试前后宿主的 Core、Guardian、Nginx、Squid、Docker 主进程 PID 一致。宿主仍使用 181 版。

- 183 包 SHA-256 为 `89503baed0b4b2f5e35e465dee5e01896b94982ec678ef275328395c59951200`。第一次端口变更 API 返回 verified，随即发出的独立请求未得到预期正文。这次验收失败。没有记录当时的工作进程集合，无法证明由哪个进程响应。
- 184 包 SHA-256 为 `e5e6ee8456c13191da050dea4f8b5991a3df70d73614265fbca03b3d01afeea9`。重载后核对工作进程换代和全部路由探测期间的进程集合。单工作进程和双工作进程均通过。复现时将包解压到临时目录，执行 [隔离启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)，依次传 systemd-nspawn、解包内 payload/linux 和 nginx。流量与故障断言见 [实机脚本](../../Tests/Server/squid-systemd-live.py)。

| 检查 | 实测 |
| --- | --- |
| 授权范围 | 缺少 AlternatePort 的策略被拒，显式 null 只允许域名变更。对照站点未绑定第二端口时拒绝端口评审。第三端口、错误字段、其他站点引用、混合字段和评审后策略变更均未获准发布。 |
| 在线切换 | 目标站点在 127.0.0.1 的 18084 与 18085 之间往返。双进程场景每次换代检查新旧 PID 集合不重叠。三个 Host 在两个端口上立即连续核对三轮。主进程不变，权限仍为 0640，文件仅监听端口变化，重放未再次写入。 |
| 失败恢复 | 测试单元在加载候选配置后更改探测正文。收到 restored，验证原字节、权限、主进程及六条访问路径。重放和结果查询得到同一回执，单元只记录候选和原配置两次重载，无未决标记。 |
| 恢复边界 | PAM 重登及 Core、Helper 重启后仍可查原操作。密钥缺失时未新建密钥。重载中终止 Helper 后保留加密证据，禁止重放和继续修改。未验证 TLS 变更、外部监听或实际断电。 |

### Nginx 184 端口变更的客户端验收

- Windows 桌面在 [原生站点编辑器测试](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/NativeSiteEditorChecks.cs) 中分别检查只授予域名、只授予端口的界面。端口变更引用唯一监听字段，返回域名差异时不能确认，匹配时显示完整回环地址。Server 和 WindowPreviews 两个测试项目的 `--nginx-native-only` 均通过。该桌面用例使用模拟服务。
- 移动端按 [Android 验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md) 运行，4 项回环 HTTP 测试通过。SM-X510 使用独立测试应用和模拟网关，换主机、用户、工作区、撤权及原身份回查用例通过。安全锁屏导致 Compose 首屏未出现，真机界面项未通过。API 35 平板模拟器上界面与回查两项通过。两个客户端均未据此认定已经直连 184 版完成完整线上发布。
- 隔离应用与仪器测试 APK 的 SHA-256 分别为 `264bb26e16bbb00112dfa1da8baea76b7e75c61c2036d169b0ae696b8dd81beb` 和 `e2e1fb69037926fad81493e85fe1896f0e290a470e40cecae847a5e783b0965b`。复核实机上的摘要后已移除本轮隔离应用并关闭只读模拟器。

## Samba 静态共享只读切换

Linux x64 系统版 0.3.0-dev.stateless185，Server 包 SHA-256 为 `cf85a1e72751b75e02baae0d82c877d44aee114cce9dfd544c70cfa461a1f587`。本次同时修改 Core、Helper 和共享契约，采用完整发行包中的 payload/linux，按[外部共享备注](#samba-外部共享备注)命令在 Ubuntu 私有挂载与网络命名空间启动。临时解包 systemd-container、Samba 与依赖，没有在宿主安装 Samba。前后对比宿主 smbd、Squid、Nginx、Docker、Server 和 Guardian 的 MainPID，均未改变。

- [验收脚本](../../Tests/Server/samba-systemd-live.py)经非 root Core、PAM 登录和 Helper 套接字操作未登记的外部 include。重跑停服备注、在线重载、配置漂移、Core 和 Helper 重启后重查回执及旧引用拒绝，均通过。
- 未配置授权、权限 0644、账号或路径不符、候选摘要不符、重复键及混合字段均被阻断。预览后重写相同授权内容并改变排版，提交返回 409，原始字节和只读行为不变。
- 授权切换为可写后，匿名上传失败，认证 SMB3 新连接上传成功，再次连接下载并逐字节核对。恢复只读后，新连接可读、拒绝写入，已上传文件保留，目录 inode、属主、属组和模式不变，smbd 主进程未更换。回执重放未再次替换文件。
- 为可写配置和备注分别注入 systemd reload 失败，两次都返回 compensated，写后验证和审计通过，恢复原文件及实际只读行为。未覆盖已连接会话的访问撤销、跨机 SMB、Windows 发布、ACL 编辑和共享删除。Linux 用户版没有执行此系统级操作。

## Windows 外部共享备注

Windows 11 家庭版隔离虚拟机，LanmanServer 已运行，445 正在监听，原有普通共享数为零。用 `dotnet publish -c Release -r win-x64 --self-contained true` 分别构建 PrivilegedHelper 和 Server.Tests。测试包 186 的 ZIP SHA-256 为 `754b3aad0260a2e5e1639ec859d8e5e0199f3645f5af13c6fbcc9458e304b00f`，在虚拟机核对后解包。分别以两个可执行文件的完整路径为 `-Helper` 和 `-Tests` 参数，在隔离机管理员 PowerShell 执行 [WindowsSmbRemarkChecks.ps1](../../Tests/Server/WindowsSmbRemarkChecks.ps1)。

- 临时目录限定测试账号访问，共享仅授予该账号读取。通过[生产发布器与一次性 Helper](../../Tests/Server/RelaxKonOS.Server.Tests/WindowsRemarkLiveChecks.cs)对真实外部共享预览。错误的策略证明返回冲突，原备注不变。只传备注的 1004 写入生效，独立观察的 502 指纹符合预期，原始安全描述符摘要不变，重用旧修订被拒。
- 重新预览并恢复原备注，指纹与目录身份和安全证据恢复到原值。用本机 UNC 路径读取探针，文件摘要一致。最后删除测试共享和目录并复核。未安装角色，未更改全机 SMB 配置或防火墙。
- Windows 本地运行 `--smb-samples-only`、`--file-services-only` 通过。第三方改写、健康检查失败和回滚使用注入样本。虚拟机测试没有经过 HTTP 登录、普通用户模拟和安装后的 LocalSystem 管道，Windows 系统版和个人版均未据此判定端到端通过。未覆盖 Windows Server、托管备注、跨机访问和真实故障回滚。

## Windows 共享创建与权限切换

Windows 11 家庭版，在与[外部备注](#windows-外部共享备注)相同的隔离虚拟机和构建方式下运行 [WindowsSmbRemarkChecks.ps1](../../Tests/Server/WindowsSmbRemarkChecks.ps1)，传入两个可执行文件路径并增加 `-Access`。最终测试包 190 在 186 基础包上覆盖同名发布文件，增量 ZIP 的 SHA-256 为 `4d3612a45480a1980c6096ab8659b69be49b030e844e89e22b1d90c18038e548`。Helper 和 Server.Tests 主 DLL 分别为 `de7d656db9987f38da671efe8a392a6d47abe10b143eef103b0abb076562a7a7`、`f211996dd88155a1017ef84187cbc6a5588688e37d906e8bf4d7765a60bf465d`。

| 检查 | 结果 |
| --- | --- |
| 187 创建 | 未通过。系统原始描述符按 DACL、所有者和组排列。预览使用的 .NET 序列化顺序不同。改为预测原生字节顺序，保持完整指纹比较。 |
| 188 写入 | 创建与只读访问通过。1501 更新 ACL 后原备注被清空。写后核验拒绝成功，清理保护也停止。复核唯一共享、路径、授权主体、目录 ACL 和探针后清除测试现场。 |
| 189 修复 | 使用刚复核的 502 行保留其他字段。只读、读写、再只读均通过。PowerShell 首次以权限显示名判断失败，改用实际 SID、ACE 类型、条数和只读掩码 0x00120089 后复测通过。 |
| 190 复验 | 生产注册编译通过。运行两个脚本模式，创建、错误证明拒绝、两次授权变更、备注修改恢复、目录证据和探针检查均通过。用不同的本机 UNC 地址验证读文件、拒绝写、允许写入并核对内容、恢复只读后拒绝写。两次结束均无测试共享和目录残留。 |

[访问测试](../../Tests/Server/RelaxKonOS.Server.Tests/WindowsShareAccessLiveChecks.cs)使用实际创建回执构造内存中的归属记录并调用生产发布器和一次性 Helper。本机 `--file-services-only`、`--smb-samples-only` 分别验证应用层的提权、台账和审计路径以及原生样本。尚未在已安装的 Windows 系统版、个人版或 Windows Server 上通过完整登录和服务管道复验，不据此认定跨机访问、断电回滚或卸载清理已通过。真实用户有效访问的生产回执仍为 configurationOnly。

## Windows 系统版共享路径与卸载

在 Windows 11 家庭版隔离虚拟机部署完整 `0.3.0-dev.stateless191` win-x64 Server 包，SHA-256 为 `683b306126227aacc638aad73b40baa12604505db10f4a5832f48aca747b1cf1`。此次需要验证 Core 注册、Helper 契约和系统服务身份，使用干净安装。仅绑定 IPv4 回环，六项服务运行。监听进程与 Core 服务 PID 一致，Core 未使用 LocalSystem，Helper 以 LocalSystem 运行。健康检查通过。匿名请求列表、能力、待核对操作、创建上下文、属性预览与提交、权限预览与提交均返回 401。按 ID 的 PUT 和 DELETE 返回 404，旧 POST shares 返回 405。未使用系统账号登录，不据此判定已验证认证后的服务管道。

本轮在安装后单独更新[卸载脚本](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1)，实测文件 SHA-256 为 `9a4ed077f0321d7c249ed6e2bbe142a0b81f1aa9b639a0ba3b6093d9c503aac9`。该变更不在上述 191 ZIP 内。运行 [WindowsShareRemovalLiveChecks.ps1](../../Tests/Deployment/WindowsShareRemovalLiveChecks.ps1)，指定该文件、当前安装 ID、`-ConfirmIsolatedMachine` 和 `-PurgeTestInstall`。仅可对可清空的独立测试安装使用。

- 分别在程序和数据根下创建唯一临时子目录、探针和仅向测试账号开放读取的隐藏共享。保留卸载与清空卸载均返回 `deployment.smb_path_in_use`。六个服务 PID 和文件内容未变化。两次重复运行通过。
- 将独立共享放在两个根之外，收到卸载回执，六项服务、程序和数据目录均已移除。共享目录、描述符和通过 UNC 读出的探针均保持不变。脚本最后清理该临时共享并复查，普通共享为零。
- [路径测试](../../Tests/Deployment/WindowsShareRemovalChecks.ps1)在 Windows PowerShell 和 PowerShell 7 验证上下级、同名、目录联接、无关路径、不可读来源和个人版跳过。部署载荷 109 项、Guardian 交接、组件选择、运行时保留和启动器一致性检查通过。未经实测的场景包括停服期间新增共享、硬链接、个人版共享保护与显式 SMB 组件移除。

## 193 版 Linux 系统版卸载与 Samba 共享

在 Ubuntu 的隔离 systemd 启动环境内运行完整 Linux x64 Server 包 `0.3.0-dev.stateless193`，SHA-256 为 `123be6b790fd9e4f3e8da7461c6d990987972820d78fd3a9496583cfb51558cf`。本次修改了系统卸载引导脚本，须使用完整包核对安装身份、停服、协调进程与清空阶段，单独替换 FileServices 模块无法验证这些步骤。

在独立挂载命名空间准备同发行版 Samba、smbclient 及其依赖的独立解包目录，经 `unshare --mount --propagation private bash Tests/Deployment/linux_system_guardian_boot.sh <systemd-nspawn> <zip> <sha256> --samba <解包目录>` 执行[共享用例](../../Tests/Deployment/linux_system_samba_live.py)。私有网络只有回环，未在宿主安装 Samba。完成后复查宿主已有服务 PID 不变。

- 在包含文件中配置不可浏览的隐藏共享，分别指向程序根、正在使用的程序子目录、数据子目录、指向数据的符号链接及数据根的上级。五次均报告 `deployment.smb_path_in_use`。动态路径、homes、丢失的包含文件、copy 及 usershare 文件均报告 `deployment.smb_references_unknown`。Core、Helper、Guardian 和 smbd 主进程号未变。
- 交互确认前用相同内容的新文件替换包含文件，确认后返回 66，未停服。192 版在正常清空时也误报变化，复测发现 daemon-reload 会清空 ExecStart 的上次执行信息。193 版在未预先重载的环境中复验通过。
- 无关共享下正常清空，计划 `uplan-826d9c6022524f3ba649c2e99ed7f6ca` 的六步均为 Completed。程序及数据目录消失，smbd 主进程号、两个配置文件的 inode 和内容保持不变。用临时身份通过 SMB3 取回清空前写入的随机探针，重新上传后逐字节核对一致。

范围限于单个 systemd 管理的静态 Samba 实例和当前挂载命名空间。未验证其他启动方式、额外实例、删除进行中的并发共享变更或显式清理 SMB 组件。该组使用原生 SMB 客户端，不覆盖 RelaxKonOS 登录与共享修改链路。

同一发布包在不传 `--samba` 的独立启动环境复验。保留数据、清空数据并保留 Guardian 的计划分别为 `uplan-90198ad5dba14789b7e49a665fefe4bd` 和 `uplan-278ed6c86fa44272830c5d0ca64075d0`，进程连续并可重新接管。维护进程强停后未决意图阻止再次移除。晚到事务阻止清空，原安装身份与密钥恢复后以 `uplan-a3be189adf2b49fd89e5a546ad61f5b7` 完成六步清空。Ubuntu 另通过 26 项保留组件、6 项选择校验、5 项挂载保护和 6 项共享检查。以上自动检查中的 systemd 替身仅用于保留组件测试，不能替代完整包验收。

桌面端同步了当前 Linux 和 Windows 卸载脚本摘要。`dotnet run --project Tests/Client/RelaxKonOS.ServerCenter.Tests --no-restore -- --uninstall-preview-only` 通过四模式脚本核对、128 种组件选择组合、本机与 SSH 证据检查。系统版未选择 SMB 时也区分引用冲突与证据缺失，后者在详情中提示复核。冲突分支由合成证据覆盖，实际删除范围以卸载器在目标机上的复核为准。

### 桌面卸载预览的共享证据

- Windows 11 家庭版隔离机通过 [WindowsSharePreviewLiveChecks.ps1](../../Tests/Deployment/WindowsSharePreviewLiveChecks.ps1)。在没有 RelaxKonOS 安装、没有普通共享的环境中，Windows PowerShell 5.1 加载当前 [SSH 探针](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/WindowsUninstallFacts.ps1)。逐一创建仅供测试账号读取的隐藏持久共享。程序子目录与数据根分别命中各自范围，同名前缀的相邻目录保持未知。个人版均跳过。探针返回两个可空布尔值，未返回共享名称和路径。删除夹具后复查普通共享数为零。实际注册表命中由 SSH 探针验证，本机 C# 路径比较另由测试覆盖。
- Ubuntu 普通账号按正式探针初始化挂载表，连续两次观察到 smbd 服务与程序均缺失。Linux 预览 24 项全部通过，涵盖服务存在、仅程序存在、无权读取、证据变化和个人版跳过。桌面四模式预览套件复跑通过，拒绝缺失字段和与平台能力不符的值。仅数据根冲突时保留数据不因此拒绝，清空数据时预告停服前拒绝。
- 实机仅执行新增的观察函数，未从桌面界面发起实际卸载。临时共享、物理别名和存在 Samba 实例时的配置分析仍由系统版卸载器复核。

## 194 轮 Windows 托管共享的备注与权限

在独立的 Windows 11 家庭版虚拟机运行 [WindowsSmbRemarkChecks.ps1](../../Tests/Server/WindowsSmbRemarkChecks.ps1) 的 `-Access` 分支。使用 [WindowsShareAccessLiveChecks.cs](../../Tests/Server/RelaxKonOS.Server.Tests/WindowsShareAccessLiveChecks.cs) 自包含 win-x64 发布物，测试程序集 SHA-256 为 `26f3018c8b2530491a6cb3384488a47de20063087d54d2b27357dfb38f6867a0`，沿用 190 轮 Helper 程序集 `de7d656db9987f38da671efe8a392a6d47abe10b143eef103b0abb076562a7a7`。194 是测试轮次，无 Server 安装包变更。

- 在共享目录外单独迁移临时 HostGlobal SQLite 库。用真实台账预留创建操作，Helper 创建仅测试账号可读的共享。每次变更都重新打开台账，核对原始创建操作、原始快照、路径及当前指纹。错误完成号、重复预留、缺失创建记录的备注请求和已被取代的指纹均未获接受。
- 只读时改备注，经 UNC 读回探针且写入被拒绝。切换到读写后恢复原备注，UNC 新建、回读和删除文件通过。恢复只读后可读、不可写。回读校验目录安全证据与精确共享权限，最终指纹与创建时相同。外层脚本独立核对读权限掩码、原始描述与探针摘要。
- 测试结束后复查普通共享为零，测试目录、临时台账与本轮程序包均已清理。该测试直接调用发布器和一次性 Helper，台账预留、回读与完成由测试程序串联。未经过生产登录、服务管道和 HTTP 操作回执。测试清理由夹具核对路径和说明后执行，不构成产品共享删除验收。

## 195 版加密书签从 Windows 转交到 Ubuntu

本轮增加了 Core 的离线命令，须用新 Server 验证启动分派。Windows 源端未安装服务，Ubuntu 使用隔离 HOME 和 XDG 目录安装 Linux 个人版。旧系统服务未参与接收。

| 步骤 | 环境与证据 |
| --- | --- |
| 发送 | Windows 11 家庭版虚拟机使用自包含 win-x64 测试发布物，Server 程序集 SHA-256 为 `d468f685abcf8e8161e63844f4c68174a54280df62360aa40973d144de1ca71d`。回环 ASP.NET Core 书签端点、临时 JWT 身份与内存仓库导出 549 条书签。独立进程执行正式 `business-transfer send`，中间文件 37,819 字节，SHA-256 为 `b0dd7a71ad436e198fb2a35fe41dcf5418ee22b6762521c22cd9d863475fc020` |
| 接收 | Ubuntu 上 `0.3.0-dev.stateless195` Linux x64 完整安装包 SHA-256 为 `d1ef46688cb7fd729b83f8e5d0bcdd85aafeb212a757828a7044038b78753b58`。另设宿主、主体及长期密钥，通过真实 PAM 登录，校验 Unix 套接字对端。接收时使用错误转交密钥返回 66，标准输出为空。原主机文件与中间文件直接提交恢复接口均为 409，列表仍为空 |
| 导入 | 已安装的 Server 执行 `business-transfer receive`，按正常书签恢复请求导入目标密文。预置一个同网址条目，首次增加 548 条、保留 1 条。重复提交新增 0 条、保留 549 条。分页读回 549 个不同网址，本地标题保留，历史为空。完成后清空个人版测试安装，复查 Windows 发送程序、临时密钥目录均已移除 |

复验时使用 [发送端夹具](../../Tests/Server/RelaxKonOS.Server.Tests/BusinessTransferChecks.cs) 的 `--send-bookmarks <目标宿主 UUID> <目标主体 UUID>`，仅通过重定向的标准输入提供本轮专用 32 字节转交密钥的 Base64 单行。测试程序的标准输出是含原密文、转交密文与测试身份的 JSON 夹具。接收端在独立测试账号运行 `bash Tests/Deployment/linux_user_stateless_acceptance.sh <zip> <sha256> false --receive-bookmarks <夹具文件>`。按[接收端脚本](../../Tests/Deployment/linux_user_authenticated.py)提示经私有标准输入依次提供 PAM 认证和同一转交密钥。不要将测试夹具当作真实用户的配置来源。实际使用请按[操作说明](RelaxKonOS.BusinessTransfer.md)独立核对两端身份。本轮未验证 Windows 系统登录及服务、Windows 接收、移动端文件选择和生产密钥交付。

另在本机执行 `--business-transfer-only`、`--subscription-recovery-only`、`--optimization-only`。错误宿主和账号、同机、错密钥、输出密钥指纹不符、修改认证标签、过大或重复书签、跨域及非零撤销水位均拒绝。订阅用两个回环 HTTP 实例和不同的宿主、主体、密钥及 SQLite 库验证。错误来源和直接导入中间文件均未写入数据。转交后重绑同源 URL，生成新停用记录，原活动配置未变更。订阅测试未在两台机器之间传输。

## 196 轮订阅定义从 Windows 转交到 Ubuntu 系统版

- 发送端使用 Windows 11 家庭版上的独立回环 HTTP 实例，临时测试身份、SQLite 订阅库和测试专用来源。调用 [SubscriptionRecoveryChecks](../../Tests/Server/RelaxKonOS.Server.Tests/SubscriptionRecoveryChecks.cs) 的 `--send-subscription <目标宿主 UUID> <目标主体 UUID>`，经重定向的标准输入提供一次性转交密钥的 Base64 单行。Windows Server 程序集 SHA-256 为 `d4639e3d07e5cf700c9b20016e5d5b28f0d80768bec7c1e551e6995c831273a9`。输出 JSON 夹具内的转交密文为 729 字节，摘要为 `fda509cb461b995e0703afa032bbfd2b3e12b419575e10b3d9ba3ed3d27b858f`。
- 接收端使用上一节 195 版 Linux x64 包内的 Core 和 Helper。[隔离启动](../../Tests/Server/run-squid-systemd-linux.sh)参数为 `<systemd-nspawn> <payload/linux> transfer <夹具文件>`。通过单独的标准输入提供 32 字节转交密钥原始值。私有 systemd 网络只有回环，Core 非 root，真实 PAM 账号通过 Helper 登录。首次夹具缺少系统安装器为代理服务账号准备的可写目录，拒绝请求时写审计失败，返回 500。按正式安装目录和权限补齐后重跑通过。
- [实机用例](../../Tests/Server/transfer-systemd-live.py)验证错误转交密钥、直接导入原备份或中间文件、未确认、不同 HTTPS 主机和端口均被拒，未新增配置。新 URL 绑定成功后记录为停用且无下载时间，重复导入为 409。重启 Core 和 Helper、重新登录后读取同一记录，重新导出的定义摘要与转交前一致，宿主、主体和密钥指纹均为接收方。宿主已有服务 PID 未变。
- 本轮未运行 Mihomo 或外部下载，未使用 Windows 系统服务身份，未验证客户端文件选择。目录异常时的 500 未按成功处理。

## 197 版订阅审计故障与恢复边界

本次修改内置 Proxy HTTP 端点和共享问题码。Ubuntu 私有 systemd 启动环境重新加载了完整 Linux x64 包内的 Core 和 Helper，未替换宿主安装。`0.3.0-dev.stateless197` 的 Server ZIP SHA-256 为 `b1ec4c10ad139f3405652153308deff9df3ff89561a7e11fc1dafb6339f1da77`。沿用 196 轮 Windows 测试端重新导出，转交文件 SHA-256 为 `a13d77530b81dcaa265fe690d89d0cebf046f7b072b841f933590dec9abc639e`。

- [系统版接收脚本](../../Tests/Server/transfer-systemd-live.py)暂时将隔离环境的审计文件位置替换为空目录。合法导入返回 503 和 `proxy.subscription_audit_unavailable`，没有创建订阅或配置。恢复真实文件后同一请求返回 201，重复请求返回 409。重启 Core、Helper 和重新登录后记录仍停用，导出内容摘要匹配。成功恢复、重复拒绝、重新备份均写入开始与结果记录，审计不含测试域名或 URL 凭据。宿主服务 PID 未变，Windows 发送程序及临时目录已清理。
- 在本机回环 HTTP 和 SQLite 上另用 [SubscriptionRecoveryChecks](../../Tests/Server/RelaxKonOS.Server.Tests/SubscriptionRecoveryChecks.cs) 注入结束审计故障，收到 503 和 `proxy.subscription_restore_audit_incomplete`。库中只有一条新停用订阅，原活动配置未动。该阶段的故障注入未在系统服务实机重复。
- `--proxy-only` 桌面测试验证两类反馈。Android 编译与 55 项代理相关单元测试通过，其中新增检查区分明确拒绝和已提交后的未决核对，保留标记时二次提交被阻止。未在 Android 实机上注入审计故障。

## 198–199 轮 PostgreSQL 18.7 跨机表数据恢复

使用 [Windows 源端](../../Tests/PostgreSql/portable-source.ps1) 和 [Ubuntu 目标端](../../Tests/PostgreSql/portable-transfer.py)。两端各自初始化一个临时原生集群，仅监听回环。该命令位于 Server 启动分支，使用独立发布的 Core，未部署 Helper、模块或系统服务。安装模式记为离线命令，未覆盖四种安装器、HTTP、桌面或 Android。无宿主服务变更。验收后两端均停库并清除了临时数据库和一次性密钥。

- 198 轮 Windows 源端输出重定向等待问题已在验收脚本修复。首次真正导出因驱动认证选项解析失败而拒绝。199 轮改为驱动接受的 `ScramSHA256`，新增连接字符串往返测试。Windows x64 独立发布 ZIP SHA-256 为 `578f63d1ad4487d2ef4b1e01a0054992b604498ba23a0024afb0425dfee44b35`，Linux x64 为 `4df508199e99fdf54658d0195d08a3311e8e3ca257a10251c3e8f7d8c9c66a54`。
- Windows 11 Home 导出后删除源表一行并停库。两端密文均为 90098 字节，SHA-256 为 `e167485e8060088a24459ca544596d2efa4bc277a2654fc6234dfa54fc2f1e65`。Ubuntu 26.04 的独立集群恢复两表 1025 + 2 行，逐行核对了源端后删行、中文、反斜线、换行、制表符、NULL、二进制、数值、时区、JSONB 和重复行。目标表归目标角色所有，源角色未创建。目标停库、重启再查结果相同。
- 12 组拒绝均返回 66 且 stdout 为空，覆盖错误密钥和数据库密码、源或目标标识不符、同集群、批次不符、篡改、增列、删列、目标非空、第二表撤销 INSERT 和成功后重放。日志核实第二表 COPY 确实因权限失败，第一表行数仍为零。独立核对数据后未做断电或提交应答丢失注入。
- 本地 `--postgresql-only` 通过转交校验与 112 项既有检查（含 25 项调度检查）。本轮只验收[限定逻辑数据](../applications/RelaxKonOS.DatabaseManager.Design.md#异机逻辑数据转交)。既有物理备份仍要求同实例、配置、版本与账号一致，未实现完整实例异机灾备。

## 200 版清空前台账与空目录身份复核

变更位于 Core 的离线清空检查和卸载协调器，Linux 个人版需用包含新 Core 的发行包重装。Ubuntu 26.04 用 [个人版验收脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 在临时 HOME 和 XDG 目录执行，第三个参数为 `false`，未启用 Guardian。`0.3.0-dev.stateless200` 的 Linux x64 Server ZIP SHA-256 为 `b953fb0fe7640ccfa646e4de9afd797335263d10a1c5c9422c42a466313aa6c6`。

| 环境 | 已核实 |
| --- | --- |
| LinuxUser，安装及卸载 | 仅残留订阅草稿前序身份时清空返回 66，原服务仍在运行。11 种 Docker 未决操作、组件台账、证书材料与两个 Compose 位置仍能阻断。保留及重装沿用原身份，清空再装获得新身份，外部文件仍保留。 |
| LinuxUser，删除途中 | 停服时等内容替换安装清单，程序未删。另两次用验收脚本在真实程序删除后分别写入未决容器操作、把空的 managed-certificates 换成另一个空目录。回执均在 CleanPlatformData 返回 `uninstall.user_purge_drift`，计划分别为 `uplan-f1fba79df26a4923bb0d103ead66a5ee` 和 `uplan-8b61aa83955548c78509e3531cb11d38`。两次修复安装均复核了原安装 ID 和密钥摘要，最终清空成功。 |
| Windows 本地预检 | [预检与管道脚本](../../Tests/Deployment/windows_purge_checks.py) 调用实际 PowerShell 函数和 Debug Server。仅剩订阅草稿身份、SMB 台账被视图替代均阻止清空。个人版模拟程序删除后更换空证书目录，数据删除函数未调用。未卸载本机服务。 |
| 本地回归 | `--host-storage-only`、`--purge-ledger-cli-only` 和 `--p5-uninstall-only` 通过。替换两处 Compose 的 managed 或 preview 空目录使清空基准失效。对四个草稿字段和六种同名视图逐一核对拒绝及修复。 |

此处的个人版结果不代表 Windows 整机卸载。目录身份复核仍受最后批准与删除之间的时间差限制。未授权或执行独立业务数据销毁。

### 200 版 Linux 系统版复验

同一 Linux x64 发行包在 Ubuntu [隔离 systemd 环境](../../Tests/Deployment/linux_system_guardian_boot.sh) 执行[系统版脚本](../../Tests/Deployment/linux_system_guardian_live.py)，未修改宿主安装。只有回环接口。核对宿主 smbd、Squid、Nginx、Docker、Server 和 Guardian 服务主 PID 前后一致。

- 仅保留订阅草稿下载时间，或写入未决的订阅、PostgreSQL 任务占用，均在停服前拒绝清空，原 Core 与 Guardian PID 保持不变。
- 计划 `uplan-0157ceaae69844cb8f44c64094414999` 保留平台数据，`uplan-bd00fe5dd6e24386aab0da9e61743447` 清空。两次均显式保留 Guardian，监护任务与 Agent 在重装时接回。另测已安装证书服务在 Core 停止时完成一次受保护扫描，未签发新证书。
- 程序移除后分别在临时系统内注入新的容器事务、替换空证书目录。计划 `uplan-33ac43c052fa44529c5ca450bc5e19d7` 和 `uplan-66480c26a1d34a07af273c9ca338d87c` 均在数据阶段返回 `uninstall.system_purge_drift`。两次均核实原安装 ID 和仅 root 可读文件内三个身份字段，修复后重新安装一致。最后计划 `uplan-d1a78106aef446beb24379c6df4034eb` 清空并移除程序。未模拟断电。

### 200 版 Windows 系统版复验

Windows 11 Home 隔离虚拟机，Windows x64 Server ZIP SHA-256 为 `015df7ff6f8b7e340d250703eb2f77bf5d13e782a5357b728666dffb9a4103f9`。本轮 Core 清空检查与卸载协调器同时变更，使用完整安装包和回环监听。Windows PowerShell 5.1 的默认策略拒绝脚本，未开始安装。保持系统策略不变，改用已安装的 PowerShell 7 执行[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，指定 `-Mode windowsSystem -ExerciseLatePurgeRefusal -ExerciseCleanupRetry -ConfirmMachineChanges`。执行时脚本 SHA-256 为 `65615e5eaf64b9a65fe780f9d1f2b0723ebb486969238c44ab7c6e74bbae0436`。之后扩展了个人版测试选项，个人版未在本轮交互桌面复验。

| 计划 | 验收结果 |
| --- | --- |
| `uplan-53017c84c6c441f78b04429fdf07b847` | 保留数据后重装。安装 ID、JWT、审计实例与密钥一致。受控停 Core 后 Guardian 自动拉起新进程，Guardian、到期执行器和 Helper 身份保持。 |
| `uplan-7b1960fbba814f909928a3374ec12334`、`uplan-78250c6c461d4eec9cbbb326e3d74623` | 程序删除后分别注入未决模块启动标记、替换空证书目录。两次均在平台数据阶段返回 `uninstall.system_purge_drift`，卸载状态和数据标记保留，撤回注入后原身份重装。 |
| `uplan-d3e20e4d56d24edaab587619d2d389f5` | 模拟的 Mihomo 记录阻止混合组件清理，原服务没有重启。移除测试记录后显式选择 Mihomo 再试，外部回执只含该项和五个完成步骤。未移除真实第三方组件。 |
| `uplan-00a343aa67204a959624090de6e3a241`、`uplan-7fea47cedc414254b819ea3a79cf4986` | 保留和清空时均保留 Guardian，重装接回同一进程和配置。清空重装获得新身份。 |
| `uplan-b6b71a761ad8490abf5a1e77dcebca5a` | 最后六步卸载完成，独立文件未改动。另查测试产品服务和进程均为零，程序、数据、外部回执目录均不存在。临时目录已清理。 |

更新后的双模式测试脚本通过 109 项 Windows 部署载荷检查、模拟 Guardian 交接及启动器一致性检查。个人版需要非管理员交互用户在隔离机确认 UAC。

## 201 版 Guardian 控制权与读取权

Linux x64 Server ZIP SHA-256 为 `a713abd2e07286a25da1210e38d8581ce6ac625932e47bfeed3f003fcfd16761`。改动在 Core 的工作区策略、HTTP 端点和 SignalR 日志服务。Ubuntu 26.04 用[个人版安装脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)与[登录态检查](../../Tests/Deployment/linux_user_authenticated.py)在独立临时目录运行，启用 Guardian，传入 `true --authenticated` 和本仓库的发行启动器。首次控制器只允许输入四次 PAM 凭据，第五次登录前中止，已核对停服并清理临时目录。第二次从空目录开始，六次 PAM 登录及脚本均完成。

- 清空重装后恢复停用定义，核对无进程、未开机启动。显式启动后通过本地套接字上的 SignalR 长轮询订阅、读取并退订日志。已有 ID 和跨域恢复拒绝。两种卸载选择均复核独立 Guardian 与同一子进程连续运行及重装接回。
- 同一账户切换两个设备身份。原会话仍可读状态和列表。原控制端在交接后导出、恢复、删除、脚本提交、服务操作均为 403。当前控制端对随机不存在定义的导出为 404，跨域恢复为 409。同设备再次登录后只授予新会话控制权。注销另一设备后，状态、列表和日志协商均为 403。越权拒绝检查使用测试标识或无效请求体，未实际启停原生服务。
- `--session-valid-only` 验证当前设备、登录时刻、租期、撤权及日志接收者移除。`--guardian-read-only` 24 项通过。现场使用同一客户端脚本模拟两组设备身份。未用两台物理终端执行接管，未在断线前后逐帧检查已建立连接的推送。

### 201 轮 Guardian 客户端核对

桌面执行 `--guardian-capability-only`。访问权限、SDK 生命周期、工作区和编辑器检查通过。为已授予管理权限的应用切换到观察端角色，可读取列表，导出、恢复和生命周期操作未发往服务端。恢复控制端后允许提交。接入使用模拟传输，未使用桌面真实窗口验证双设备切换。

Android 的 [Guardian](../../Client/RelaxKonOS.Client.Android/docs/features/Guardian.md) 相关 60 项 JVM 测试通过，常规设备测试和独立进程验收源集均编译通过。SM-X510 处于安全锁屏，本轮未在平板复验界面。

### 202 轮平板文件往返与订阅恢复复验

SM-X510 独立验收包按 [设备验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md) 执行。首次组合执行卡在 Activity 退出，另有一次找不到下载目录中的测试文件。修正测试清理和精确文件搜索后，部署定义、Guardian、订阅三项组合通过（15.372 秒），网关为模拟实现。另跑订阅直连，平板经局域网访问两套临时服务，JUnit 单项和服务端双库、独立保护密钥、一次导入、保持未激活断言均通过。该项使用测试身份，不覆盖生产登录。

### 203 轮 Guardian 直连密文恢复

SM-X510 通过局域网直连 Windows 上的两个临时 Kestrel 实例，未做端口映射。两套 Agent 使用独立进程、数据目录、管道与 IPC 密钥，目标初始为空。分别生成平台用户 ID，绑定同一 SID、宿主、恢复主体和一次性密钥。使用生产 HTTP 处理器、运行身份校验与 Agent。设备测试身份和源列表由测试提供，不含生产登录、TLS、Windows 服务安装或跨机授权。

- 在仓库根目录构建 Server 测试后运行 `dotnet run --project Tests/Server/RelaxKonOS.Server.Tests --no-build -- --guardian-recovery-review RelaxKonOS.Guardian.Agent/bin/Debug/net10.0/RelaxKonOS.Guardian.Agent.exe`。回环验证缺失测试授权时拒绝，首次恢复成功，重复恢复返回 409。
- 按 [设备验收说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md) 执行 Guardian 直连，JUnit 单项 6.9 秒，宿主输出 `PASS device guardian recovery`。导出和恢复各一次，文件逐字节相同，生产接口回读并由目标 Agent 复核唯一工作负载、完整定义、停止状态、无 PID、开机禁用、重启次数为零。Agent DLL SHA-256 为 `a62948e0bd510372ff28b6719ac1a6c805efc5babb8186232e2ebacb353c226a`。
- 同一测试包复验订阅直连 5.248 秒和选择器组合 3 项 17.384 秒，全部通过。部署定义仍缺直连密文恢复证据。

### 204 轮 Guardian 平板交互

SM-X510 独立包初跑在第七项的 Activity 退出阶段停滞，未计通过。与文件选择器共用显式等待销毁的清理逻辑后，`GuardianCancellationFlowTest` 全部 16 项通过（47.067 秒），覆盖暂停和恢复、目标变化、取消、日志撤权与重复确认。再次执行文件选择器组合 3 项通过（18.141 秒）。均使用模拟网关。

### 205 轮平板直连 Ubuntu 部署定义恢复

Ubuntu、Docker 29.8.2、.NET 10.0.16、本地 BusyBox 1.37，镜像 ID `sha256:bdf57e528e45e4433820e045b29b4597825a1c9e38353532d90a01445013f82e`。仅发布 linux-x64 测试程序集与随附的执行模块，不替换已安装 Core 或模块。测试 DLL SHA-256 为 `a2723e6891e13d67fe5283e15567deb195ac91602d23c10ed823b6abc5aa74b7`。临时目录、独立目录库、不同平台用户 ID，共用一次性业务密钥、宿主与主体。使用测试登录，工作负载只监听回环。

- 按 [设备验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md) 启动 `--deployment-device-review`。首次执行未收到完整设备请求，调整标准输入读取顺序后重跑。SM-X510 局域网直连，无端口映射。JUnit 单项 7.119 秒，系统文件逐字节相同，导出和恢复各一次。缺确认、无密钥、错误主体、篡改均未建立目标记录。实际恢复后关闭源端，目标仍指向原完整容器 ID，保留两份修订和当前修订，无伪造操作历史，健康标记正确。不同请求键重复恢复被拒。原端口回滚、同名前缀和容器替换保护、精确删除通过，宿主退出码 0。
- 同一程序集回归 `--deployment-runtime-live`，先关源服务再恢复，同键重放、冲突、回滚、清理均通过。复核 `relaxkonos-ad-` 容器与本轮临时目录均无残留。统一脚本再次通过订阅与 Guardian 实机直连。未覆盖生产登录、跨宿主容器迁移、卷、秘密与外部站点。

### 206 轮订阅与部署定义的控制端限制

Android 生产入口和请求层均要求当前登录为控制端。观察端即使具有服务能力也不能提交部署描述符和订阅备份、恢复，订阅不会写入待恢复记录。见 [部署](../../Client/RelaxKonOS.Client.Android/docs/features/ApplicationDeployments.md) 和 [订阅](../../Client/RelaxKonOS.Client.Android/docs/features/Proxy.md)。角色拒绝由 JVM 覆盖，未在双设备登录下验证撤权。

- 代理、备份恢复、部署和 Guardian 共 40 个测试套件、310 项通过，无跳过。
- SM-X510 隔离构建 APK SHA-256 为 `9d92184bddd9004eecd8ed76ca603905e9a441b353f347b2f3639ed035f5c599`。控制端测试身份下文件往返组合 3 项 17.366 秒，订阅直连 5.139 秒，部署定义直连 4.718 秒。订阅与部署服务端均通过复核，Ubuntu 恢复后回滚、替换保护及清理通过。

### 207 轮桌面部署 SDK 撤权

`--deployments-only` 通过 SDK 专项和 134 条工作区断言。在应用已取得读写授权时，模拟导出请求发出后切换观察端，再交付成功响应，SDK 拒绝将旧响应交给应用。列表仍可读取，新的导出、恢复、归档上传和目录模板安装被拒绝，导出请求数未增加，恢复请求数保持为零。恢复控制端后导出和安装调用通过，更换连接时原作用域失效。本专项采用模拟传输与无头工作区，未验证真实桌面文件选择器及跨设备角色切换。

### 208 版停服后 JSON 台账原地改写

此次修改涉及 Core 的离线清空检查与卸载协调进程，需使用新 Server 包验证删除本体之后的复查。运行 `--purge-ledger-cli-only`、`--host-storage-only` 及 `--p5-uninstall-only` 通过。对模块状态、已成功和已失败的模块包操作、证书操作、续期扫描、WebServer 及两个 Compose 安装位置的台账，在同一文件末尾用等长的空格和制表符互换。两轮 JSON 都合法，修订不同，恢复原字节后修订与原值一致。SQLite 仍按同一快照检查事务，未做整库内容比较。批准与删除之间的并发写入风险仍存在。

- Linux 个人版使用 SHA-256 为 `0a004f04a70fc3b623f5bbc37180dbc5dfde373fdecc95803587ce0fa1cc57b9` 的 linux-x64 包。Ubuntu 隔离 HOME/XDG 运行 [个人版验收](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，第三个参数为 `false`。已删除程序后在原模块状态文件追加空格，设备号、inode 与链接数复核一致。计划 `uplan-d68c5dfa709c4fa69ef9de833f25f420` 的最终清空被拒，保留安装身份，修复后原身份重装通过。新增未决事务和空目录替换两项同时回归通过。
- Linux 系统版使用同一发行包，在单独启动的 [systemd-nspawn 验收环境](../../Tests/Deployment/linux_system_guardian_live.py) 复验未决事务、空目录替换、原地追加三种阻断。原地写入对应 `uplan-33327f4d69594c01b8cffc868b57afeb`，已移除程序，`platform.data` 返回 `uninstall.system_purge_drift`。核对原文件编号和摘要并恢复后，保留三项安装身份重装通过。最终清空六步通过，独立 Guardian、显式组件范围验证通过。Ubuntu 宿主原有服务 PID 未变。
- Windows 系统版在 Windows 11 Home 10.0.26300 隔离机运行 [WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-Mode windowsSystem -ExerciseLatePurgeRefusal -ConfirmMachineChanges`。208 版 win-x64 包 SHA-256 为 `1d082d5c98fa4b878224291c740be797d8a53a17a12d364bcceaa17eb4dbccae`，运行脚本 SHA-256 为 `cee969c08d6a260833a80b8904cfa11d6b9241ef5877ffc14b311e5c8903f9cd`。新增未决事务、空目录替换、模块状态原地追加的计划号依次为 `uplan-3c89f8fcdfff440ca16a08c04f142d7c`、`uplan-ab8354d9a1254bb9a6106e1821e89efc`、`uplan-902f5837779748a1a30e8ebc5867427f`。三次均在程序移除后返回 `uninstall.system_purge_drift`，数据保留，修复后按原身份重装。自动恢复、清空重装换新身份、两种 Guardian 保留及交接、最终清理通过。复查安装目录、服务和测试包均无残留。未选组件失败重试。
- Windows 个人版运行 [发行包预检](../../Tests/Deployment/windows_purge_checks.py)，真实个人版协调器与引导函数对接，停服、程序与数据移除使用模拟动作。同一文件改写后拒绝清空。Windows 部署载荷 109 项及启动器一致性通过。未运行需要交互桌面 UAC 的个人版整机验收。

### 209 轮 Linux 系统版登录与恢复权限

复用 208 版 Linux 发行包，无生产组件变更。在 Ubuntu 执行 [隔离启动器](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--recovery-roles` 分支，参数依次为 systemd-nspawn、发行包、摘要、分支选项。同目录放置 [启动后验证](../../Tests/Deployment/linux_system_guardian_live.py) 和 [登录检查](../../Tests/Deployment/linux_system_authenticated.py)。独立启动环境只有回环网卡，使用专用用户库和临时测试账号。运行安装的 Core、Helper 和 Guardian，真实 PAM 登录两次。未使用宿主账号或宿主密码。

| 登录状态 | Guardian 工作负载、部署目录读取 | 订阅、部署定义、Guardian 各自的导出和恢复 |
| --- | --- | --- |
| 匿名 | 未测 | 六项均为 401 |
| 首个控制端、接管后的新控制端 | 均为 200 | 均到达未配置恢复密钥检查，409 |
| 被接管的原控制端持旧访问令牌 | 均为 200 | 六项均为 403 |
| 原端刷新后的观察端 | 均为 200 | 六项均为 403 |
| 两个会话分别注销后 | 拒绝 | 均拒绝，断言接受 401 或 403 |

卸载计划 `uplan-f81df727c693415f9d7fbb1cc24c0dee` 六步清空通过，宿主服务 PID 未变。此项使用两个测试设备身份访问同一系统，未在两台物理客户端上执行，也未用真实业务密钥进行导入。

## 210 版证书跨机转交与卸载保护

生产变更 `d8b78e2a6`、`bdf1d5d1b` 涉及 Core 离线命令、SQLite 读写、证书工作进程和共享协议，两端均需完整 Server 包。Linux x64 ZIP 的 SHA-256 为 `772AABF83BE2FA5419A03B618266CB606D60D0447D6E7621EDF10A42D0779841`，Windows x64 为 `BAAC9D26C5C4FC3EE51052969CB15F5F8125674BACE5DC86A0E382FDB127193E`。

| 应用与模式 | 实际结果 |
| --- | --- |
| Certificates，Ubuntu 26.04 LinuxSystem | 私有 systemd 启动中使用临时 PAM 账号和安装后的 Helper，在真实 HTTP 入口申请 ECDSA 自签证书。Core 在运行时退出 75，停服后错密钥、错实例、版本、修订、叶摘要或链摘要均返回 66。服务账号导出成功。清空被拒且 Core PID 与证书索引未变。保留卸载五步通过，索引一致。两次跨机运行的保留计划分别为 `uplan-c789b93279eb480d8c9a4a724c2c6cd6` 和 `uplan-f70baf8b860d4c55a150b63b09b178c7`。Ubuntu 宿主既有服务 PID 未变。 |
| Certificates，Windows 11 Home WindowsSystem | 两次导入均验证忙锁、八种核对参数错误、错密钥、密文损坏时无材料落盘。导入后重放被拒且索引不变。首次没有默认部署、续期材料或联系人。测试工具显式调用部署仓库写入绑定，真实 SCM 启动和重启各核验 localhost SNI 与默认入口，四次均匹配源叶指纹且健康检查返回 200。第二次移除测试绑定和材料后重放仍返回 66，证书目录保持空。 |
| WindowsSystem 卸载 | 带证书时清空被拒，原进程和索引不变。移除测试证书和绑定后清空成功，回执 `uplan-c868666f3a7e4df384dfdc348a5f4398`。程序、数据目录和服务均已移除。 |
| 个人版与客户端 | 转交命令只面向系统版。桌面证书应用编译、Android 证书协议单测及 Server 绑定、重放、续期记录、清空台账回归通过。未验证客户端交互换证或个人版 UAC。 |

第二次转交证书 `5e0da056-aa4c-46ea-a967-41c6b77d6d23`，叶 DER 的 SHA-256 为 `48692DDF7B39C41541E3F3B5CA268D211EF5C836283260EBAC3793775628B2D6`。测试使用一次性密钥和临时证书。未验证跨机 ACME 账户、签发方撤销联动、目录发布中断或 Windows 交互部署入口。

复核时先在空白 Windows 系统版以回环 HTTPS、关闭 Guardian 安装。生成 32 字节随机测试密钥，Linux 私有启动外的 root 专用 0700 目录中将目标实例的 UUID 网络序 16 字节与密钥依次写入 0600 的 `input.bin`。执行 [Linux 启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 并传入 nspawn 路径、ZIP、其小写 SHA-256、`--certificate-transfer` 和该目录。核对 `pins.json` 与 [PAM 检查](../../Tests/Deployment/linux_system_authenticated.py) 的输出。以管理员运行 [Windows 验收脚本](../../Tests/Deployment/WindowsCertificateTransfer.ps1)，传入预期安装 ID、核对过的 pins.json 的 Base64、已发布的 [Windows 测试程序](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsAcmeFixture.cs) 路径和 `-ConfirmMachineChanges`。二进制标准输入依次为测试密钥与 `transfer.bin`，测试后清理临时材料。

## 211 轮私有 ACME 证书链从 WindowsSystem 转交 LinuxSystem

两端复用 210 版 Core 和 Server 包，Windows 使用 Windows 11 Home 隔离虚拟机，Ubuntu 26.04 在独立 systemd 启动中接收。测试 CA 和挑战服务只监听 Windows 回环地址，测试域名为 `renewal.mb05.test`。Windows 的管理端 TLS 证书由临时目录 CA 颁发，Pebble 的签发根另行提供给 Linux 握手测试。没有安装全局信任根。

第一轮初始签发及停服换发成功，扫描 `56356b8a-a0e5-490d-b560-0b22cc250aac`，操作 `929efef8-2eba-4c47-9710-bce90037e17f`。读取测试根时 Schannel 报吊销状态未知，重叠导出因宿主锁返回 75。只为该私有 CA 的回环请求保留 CA 和名称校验并按可用性检查吊销。单独复核签发根后，使用同一次换发材料串行转交。Linux 生产 HTTPS 部署操作 `8d3db0a7-361b-43c8-9575-06ea3a616d20` 成功，重启前后两次握手通过。保留卸载回执为 Linux `uplan-a50c4ba416754d75bf0c31a1e04bf292` 和 Windows `uplan-80b0ad3e2df44c66ac60ff45bc51f3d9`，Windows 证书、账户和回执共 12 个文件摘要保持一致。

第二轮从全新安装运行更新后的两端脚本。Windows 脚本 SHA-256 为 `14864F04F98303E431EC3D9D0D6208E746F2007793C37CDBED21412208E342A8`，测试 ZIP 为 `F6A0AD3FC5B028EE7DF76C92CF0F957ED19FA6F21DD9917E33181784335BF62E`。

| 应用与模式 | 实际结果 |
| --- | --- |
| Certificates，WindowsSystem | HTTP-01 首次签发 `7631dfac-25d1-4df4-a673-2736cfa7874c`，默认与 SNI 入口均送出版本 `0efd7e7f9bf84c6eb6f38e5e41b2ee05`。Core 停止时独立服务完成扫描 `ba275646-e1db-4450-aacd-4b49f173c928`，续期操作 `cf1da320-7d41-4ee6-bcd3-ff2e7f400770`。停服导出版本 `9b5ab892420448aa9d52b8c6f459fc04`，修订 3。 |
| Certificates，LinuxSystem | 安装服务账号导入后两份私钥模式均为 0600。完整链与源端摘要相同，重放返回 66，ACME 账户、部署表均为空。通过 PAM 登录查询到 `kind=imported` 和相同指纹。对该证书逐项授权后，续期与吊销仍返回 409 和 `certificate.imported_unmanaged`，未新增操作。HTTPS 部署通过生产接口完成，操作 `8c55667a-6134-4aa4-86e8-7000c5f44d89`。独立信任根、域名、叶证书和健康检查 200 在部署后及 Core 重启后均通过。 |
| P5，两种系统版 | 均拒绝带证书材料清空。Linux 保留计划 `uplan-b53eeac7c1974b6fba45110d64a59377`，宿主既有服务 PID 未变。Windows 保留计划 `uplan-7e3f7920b4a542e0bad7d59e1f6c7d95`，12 个文件逐一比对通过。按安装 ID 清理本轮临时数据后，Windows 服务和 Pebble 进程均为零，程序、数据与验收目录均不存在。 |
| 桌面与单测 | `--certificates-only` 在中、英、日三种语言均验证导入证书可删除、续期与吊销禁用、手动更换提示和切回 ACME 后操作恢复。`--certificate-binding-only` 覆盖非法参数、缺项、重复宿主及非规范摘要。 |

第二轮源叶 DER 和完整链的 SHA-256 分别为 `45ECE742BEA45EC6CD4063FB85251CF3364D2C4281CDF458055D239523928EBC` 和 `C196D165252CECFF2F6C41D3BB1CD9CE8CF5A069E925B855F16A9A222043822F`。

### 复核方法

1. 使用 210 版 Windows 系统版空白回环 HTTPS 安装，关闭 Guardian。在首次扫描前停止 Core、证书续期及订阅刷新服务。按 [Windows 私有 CA 脚本](../../Tests/Deployment/WindowsAcmeAcceptance.ps1) 准备校验过的两个 Pebble ZIP 和 Windows 测试程序 ZIP。
2. 以 Ubuntu root 启动 [隔离环境](../../Tests/Deployment/linux_system_guardian_boot.sh)，参数为 nspawn、Linux ZIP、其小写 SHA-256、`--certificate-import`、root 拥有的 0700 空交换目录。收到 `target` 中的 UUID 后在 Windows 脚本的普通参数之外传入 `-TransferTarget`，由二进制标准输入提供 32 个随机字节。
3. 经已验证的传输通道读取 Windows 输出中 `TRANSFER ` 后的 Base64，解码为含公开根、核对参数和加密包的 JSON。用 0600 临时文件依次写入该轮一次性密钥和 JSON，原子改名为 `incoming`。仅在测试用的 root 私有临时目录中这样交接，结束后销毁。生产转交按[独立密钥与参数要求](../applications/RelaxKonOS.CertificateManager.md#系统版离线转交)分开传递。
4. [Linux 接收端](../../Tests/Deployment/linux_system_authenticated.py) 验证导入、重放拒绝、权限、API 和重启握手。[卸载检查](../../Tests/Deployment/linux_system_guardian_live.py) 复核含材料时清空失败、保留卸载成功和原索引不变。Windows 端脚本在导出后让 Core、续期和订阅服务保持停机。测试后按安装 ID 保留卸载并在隔离机核对及清理临时材料。

此轮仅转交叶证书、私钥和证书链。未转交原账户，未证明外部 CA 的撤销能自动同步，未验证导入发布过程中断电、客户端交互换证或个人版。

## 212 至 213 版 LinuxSystem 原生 Nginx 静态 HTTPS

Ubuntu 26.04 的私有 systemd-nspawn 实例使用发行版 Nginx、双工作进程、非 root Core、PAM 和生产 Helper。配置解析、Helper 的授权和隔离校验、共用探测代码均有变更，因此在临时实例解包运行完整 Linux x64 Server。没有替换宿主安装。213 版运行前后，宿主 Server、Guardian、Nginx、Squid、Docker 的主进程 PID 一致。

| 版本或日志 | SHA-256 | 结果 |
| --- | --- | --- |
| 0.3.0-dev.stateless212 | `38e8d868ba378b30320c7eb1807bab82ac2babecc82e10f8aa50b1c0194b5e12` | 未通过。首次启动测试代码中 socket 局部导入遮蔽全局变量。修正后停服改名通过，在线恢复正确配对后仍返回 422。诊断中 18084 三个域名和 18085 第一个域名均返回 200，下一连接在请求发出前关闭。 |
| 0.3.0-dev.stateless213 | `676c2b5814bb4f1b151aaba8b517016dac1556f3ffd9ee6e7cba88fc2800d448` | 禁止探测时复用 TLS 会话，全部检查通过。 |
| 本机 artifacts/nginx213-live.log | `2b8fc78f8e306b719272e68bd0ad9bf1d0f94f795642b950e265c39a79ae7171` | 包摘要匹配，systemd nginx acceptance 通过，退出 0。 |

复验时在允许启动私有容器的 Ubuntu 主机解包，按 [启动脚本](../../Tests/Server/run-squid-systemd-linux.sh) 的顺序传入 systemd-nspawn 可执行文件、包内 payload/linux 路径和 nginx。脚本在容器临时根目录生成测试证书。两张独立叶证书均覆盖三个域名，另一张仅覆盖首个域名。[接口、故障注入和流量断言](../../Tests/Server/squid-systemd-live.py) 通过实际登录和 Helper 路径执行。

- 未提供 Tls、显式 null 与 HTTPS 配置不符、备用域名不在 SAN、指纹不符、私钥组可读、链接和密钥错配均未获写权限。评审后用相同字节替换密钥文件，原请求返回 409，目标配置不变。
- 停服改名保持 inactive。运行时让磁盘与策略指向另一对合法材料，线上仍服务原证书，正文正确也被拒绝，返回 422。恢复一致后在线改名通过。
- 候选端口切换后注入错正文，收到 restored。配置字节、0640 权限、六条原 SNI 路由和主进程均核对通过。仅记录候选与恢复两次重载，重放未追加重载。撤除注入后在 18084 和 18085 之间往返，保留 ssl 和证书指令。每次换代后连续三轮独立握手核对三域名、两端口的叶证书与正文。Nginx 记录的 TLS 请求至少 36 次，均未复用会话。
- HTTP 回归包含旧站点路由退役、加密回执重启回查和重载中强制终止 Helper 后禁止重放。本次首轮只中断 HTTP，随后分别补验两种协议。
- Server 与 Windows 桌面测试项目的 `--nginx-native-only` 均通过。桌面模拟服务覆盖 TLS 标识与只授权端口的评审。Android 的 `*NativeNginx*` 四项单元测试通过。两个客户端均未直连此隔离实例。LinuxUser、WindowsSystem 和 WindowsUser 未验证此发布路径。外部监听、公共证书链信任、私钥轮换及站点增删不在本次通过范围。

### 213 版 LinuxSystem 重载中断复验

同一个包启动两个独立测试实例，按上节启动脚本在 nginx 后依次追加第四个参数 `https`、`http`，每个实例只做一次强制中断。本机 `artifacts/nginx213-interrupt.log` SHA-256 为 `48c5252c38eb1ab65738f2ece46937de7c2c6e9d23e4d16553f2b4bef4eb51ea`，两个实例均通过，结束后宿主原有服务 PID 一致。

在发行版重载命令后延迟单元返回。等加密未决标记写入、目标文件变化且新旧域名的实际流量均切换后，终止测试 Helper。两次原请求均得到 502。重启 Core 与 Helper 并重新登录，原操作两次查询均为 `recoveryRequired`，切换结果未确认。新操作返回 `unconfirmed`，未决文件保留，配置文件 inode 未变。主进程 PID 不变，最终两个工作进程均在终止前的集合内。两个端口、三个域名的实际访问仍符合已切换配置。

HTTPS 场景另外核对 SNI、对端叶证书、正文和材料目录中各文件的 inode 与内容摘要。未决记录中未找到测试域名、材料路径、私钥标志或叶指纹明文。本轮验证中断后保留证据并阻止重写，未验证人工消除未决状态和整机断电。

## 214 至 215 版 LinuxSystem 原生 Nginx 中断核对

Ubuntu 26.04，Linux x64，发行版 Nginx 与双工作进程。214 版改动了共享回执和特权 Helper，215 版改动了 Helper 对未决操作的处理。两个版本均把匹配的 Server 和 Helper 解包到临时根目录，使用非 root Core、PAM 与真实 Helper。没有覆盖宿主安装。两轮完成后均核对宿主 Server、Guardian、Nginx、Squid、Docker 主进程 PID 未变。

| 证据 | SHA-256 |
| --- | --- |
| 0.3.0-dev.stateless214 Server | `c5d3950c32717ac35c4db3008895bae764c2a53afa437f5e750b4a5fe107adb9` |
| 214 在线核对 artifacts/nginx214-reconcile.log | `0d15bda8b6f64341ca1d827bee3811cfe4b6105f01ff688e9b03328a15a0ebe0` |
| 214 加测停服与漂移 artifacts/nginx214-stopped.log | `2a6613b8700b47c2e74a3f00d195a6eb660e2099ea2c7396203956a096429747` |
| 0.3.0-dev.stateless215 Server | `686ce2bbe24bedac045800dba0ed5f933c32ef5631aad6b9abaa13dccb823ffe` |
| 215 完整复验 artifacts/nginx215-barrier.log | `9f108b368f33b2cdce2ab5a152912ee45f8a34238a79da36cb5abb9e4363a00c` |

在允许创建私有容器的 Ubuntu 测试机上使用 [启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)。按顺序传 systemd-nspawn 可执行文件、解包后的 payload/linux、nginx，第四个参数分别传 https 和 http。每次使用全新容器。214 版完整脚本对应提交 `b864b03d9`，215 版见 [实机断言](../../Tests/Server/squid-systemd-live.py)。[管理员命令与回执语义](../applications/RelaxKonOS.WebServerManager.Design.md#中断后的本机核对)。

- 两种协议分别在候选配置开始提供服务、错误正文触发回滚且原配置恢复流量后终止 Helper。请求返回 502。重启 Core、Helper 并重新登录，原操作为 recoveryRequired，六条路由符合现场。错误编号、相反方向、缺失台账密钥、缺失交换记录和错误探测正文均无法解除未决。恢复证据后核对成功，重复执行不触发重载，目标 inode、主进程和工作进程集合不变。
- 候选和回滚两种现场分别得到 reconciledCandidate 和 reconciledOriginal。原切换与重载结果保持未知。核对后可重新评审并发布，原编号仍能查到核对回执。停服交换后强制终止 Helper，两种协议均可核对候选磁盘状态，服务保持 inactive，探测结果为 null。换成同内容同权限的新文件时拒绝核对并保留未决。
- 214 版在未决期间用另一编号提交，得到 unconfirmed，未提供单独的终态回执。215 版已改为记录新编号的 conflict，返回 409。原请求重提只返回原状态，原编号换评审凭据被拒。核对结束后再次提交被阻止的请求仍为 409，独立回执在后续合法发布后仍可回查。
- 未验证原子交换与留证之间的断电、宿主重启或升级前遗留的未决事务。核对要求原实例和现场证据仍可验证。LinuxUser、WindowsSystem、WindowsUser 未接入此 LinuxSystem 专属命令。

### 215 轮客户端验收

- Server 与 Windows 桌面测试项目的 `--nginx-native-only` 均通过。桌面使用模拟服务，核实候选配置后清空编辑值，核实原配置后保留草稿，两者刷新并解除待查状态，均只提交一次。
- 按 [Android 验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#nginx-任务取消与观察) 执行。五项 JVM 测试与 API 35 只读平板模拟器四项仪器测试通过。隔离网关验证 TLS 标识、两种回执、重建页面后按原编号回查与跨身份隔离。应用和仪器 APK 的 SHA-256 分别为 `2ea4451c4ee7f4cbc7f706933cbc11c3e88f4e0533169eb414ffc1b3c4852a6b` 和 `e443cf0f49ba6652552b67004b4438448aee707e41022a63a5eb7c9d6b1d4428`。本机 artifacts/nginx215-emulator.log 的 SHA-256 为 `fda9156235b3e48e353d2f2fe9e56c7610dfed0ae6158e9a84caaaaf78af4256`。已移除两个独立包并关闭模拟器。客户端均未直连本轮隔离实例，未复测实体平板。

## 216 轮 LinuxSystem 原生 Nginx 跨端控制权交接

215 版在两端均已发布并核对流量后，旧桌面会话仍能取得新评审，驱动程序返回 66。当时没有用旧评审提交。216 版修改了 Core 的授权注册和 WebServer 会话检查，因而在 Ubuntu 私有 systemd 环境部署整套 linux-x64 Server 和 Helper。宿主 Core、Guardian、Nginx、Docker 与 Squid 的进程号保持不变。

| 验收材料 | SHA-256 |
| --- | --- |
| 215 版失败记录 artifacts/nginx216-handoff2.log | `2f46bcf3b662e464357ebd6a7e040ae65ae96e8553b70ee6cd7cfdf298d2782e` |
| 0.3.0-dev.stateless216 Server | `d7bc7f9b78db59f2a4416abb670f18092c3a09154e1ac35ae43995ab5968a604` |
| RelaxKonOS.WindowPreviews.Tests.dll | `9e83d78cd87b3bea0d4da777b7c8d33270b85b7fa8087afcd49b60b1c1c673a9` |
| Android 独立应用 APK | `2ea4451c4ee7f4cbc7f706933cbc11c3e88f4e0533169eb414ffc1b3c4852a6b` |
| Android 仪器 APK | `9f99398c1a14e544a8a4ab27ae5d4d75e1de17d2ecabe77fc91d0879f50e5131` |
| 216 版复验 artifacts/nginx216-handoff-fix.log | `7d7384aa5430ee03a2749c50261bdc0aca047ca300f4bce3eb46e38669201e37` |

1. Windows 无界面测试进程通过生产 AuthSession、NativeWebSitesCapability、HostElevationBroker 使用临时 PAM 账户登录。核对端口差异后将 HTTPS 站点从 18084 切至 18085，查回 verified 回执，再取得改回原端口的评审并保留。
2. Android API 35 平板模拟器使用同一账户登录。确认 18085 与桌面操作编号的回执，经过 Compose 评审和确认改回 18084。确认成功后重新观察，待查记录为空。
3. 桌面旧会话读到 18084 和原回执，不能再编辑域名或端口。用尚未过期的评审提交以及申请新评审均返回 403。注销后原能力不能继续读取。
4. 每步都由隔离环境独立核对目标文件逐字节内容、原 Nginx 主进程及两个端口上三个 SNI 的叶证书和响应正文。两个客户端均连接同一非 root Core。桌面应用权限、选取器和窗口使用测试替身。未测桌面实际窗口、实体 Android、Windows Server 安装模式和跨服务器重连。已移除独立包并关闭模拟器。

复现时在 Ubuntu 测试机以 SSH 用户执行 `mktemp -d /var/tmp/rk-nginx-clients.XXXXXXXX` 得到空目录 shared。将 [启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)、同目录的 squid-systemd-live.py 和 nginx_client_handoff.py 放在一起，执行 `sudo bash run-squid-systemd-linux.sh "$nspawn" "$release/payload/linux" nginx clients "$shared"`。私有网络只启用回环，SSH 用户通过目录内的专用 Unix 套接字访问隔离 Core。无宿主对外监听。

按 [Android 验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#nginx-任务取消与观察) 准备隔离应用并编译桌面 WindowPreviews.Tests。等待 shared 下的 login 文件可读且长度为 64 字节，使用已验证主机的 Paramiko 连接调用 [驱动程序](../../Tests/Server/drive_nginx_handoff.py) 的 `exercise(ssh, shared, desktopExe, adbExe, emulatorSerial)`。该程序使用本机临时回环端口，读取后删除口令文件。核对两端输出、三组独立流量证据和启动脚本退出码，再移除本轮临时目录。clients 模式单独执行，不能替代前述 http 与 https 中断测试。

Server 的 `--nginx-native-only` 和 `--observations-only`、桌面 `--nginx-native-only` 均通过。服务器回归覆盖目录选择期间交接、观察期间撤销成员身份及会话失效。

## 217 轮 LinuxSystem 受管实例权限与原生站点复验

同一 Ubuntu 私有 systemd 启动环境、真实 PAM、非 root Core、Helper 和发行版 Nginx。216 版旧控制端可在交接后执行 `PUT /api/v1.0/webservers/current-nginx`，选择同一实例返回 200。此轮遇到首个失败即停止，未推断其余管理请求的旧版结果。217 版统一 Core 工作区授权注册和 WebServer 路由策略，因此在隔离实例使用完整发行包。

| 证据 | SHA-256 |
| --- | --- |
| 216 版复现 artifacts/nginx217-before.log | `c9dc35d9d20f6bd43a2c1281e97de3d049733716567356631be705dd9da2f18e` |
| 0.3.0-dev.stateless217 linux-x64 Server | `b786c9505c7068b6f82bd30e400b03373fe46bb97a4fb08710e7ee3fbde38fc2` |
| HTTP 和 HTTPS 两次完整启动 artifacts/nginx217-managed.log | `11c59eca7efc1542f4d5aaf1cee0457c23f45c84b2c8f2565f293acfeb190e55` |
| 217 版跨端交接 artifacts/nginx217-handoff.log | `49a25fe2f98e44529b9d3ff9bd0bf3220d5803865f8cb6745057e7db3423f851` |

- 在 [启动脚本](../../Tests/Server/run-squid-systemd-linux.sh) 的 nginx 模式分别以 https、http 为第四个参数执行。[双会话检查](../../Tests/Server/squid-systemd-live.py) 在受管发布评审后用同一账户的另一设备登录。原设备可以读取当前实例、详情与发布记录，发现实例，查询随机任务号返回 404。
- 原设备选择当前实例、测试配置、停服、重载、接入候选实例、取消、补偿集成和补偿 WebRoot 均返回空正文 403，排除了提权提示。发布评审和提交同样被拒，未创建站点文件，记录及修订未变。候选实例和任务操作使用测试标识，只验证入口授权。
- 新设备可选择实例、通过真实配置测试，取消未知任务返回 404。提交前一会话的发布评审得到 409，重新评审后发布成功。两轮继续通过站点退役接口检查、配置漂移、流量回滚、Helper 强停、未决核对与同内容文件替换拒绝。宿主服务进程号未变。
- Windows 本地 Server 测试 `--session-valid-only`、`--host-operation-authorization-only`、`--observations-only`、`--current-nginx-only`、`--webserver-only` 与 `--nginx-native-only` 均通过。路由测试检查实际注册的九个读取或发现入口和八个管理入口。未验证控制权交接与管理请求执行同时发生的竞态、受管发布失联后的持久回执或 Windows 安装模式。
- 使用 216 轮相同桌面程序集与两份 APK 在 217 版上再次执行 clients 模式。桌面改到 18085、Android 读取桌面回执并改回 18084、原设备观察和两项撤权、注销均通过。三个阶段的文件字节、主进程和六条 HTTPS 路由均通过独立核对。已移除两个隔离包并确认模拟器退出。

### 217 轮 LinuxSystem 安装后交接、令牌刷新及清空

使用上表 217 版发行包和 209 轮的 [隔离启动器](../../Tests/Deployment/linux_system_guardian_boot.sh) 执行 `--recovery-roles`。安装脚本启用实际 Core、Helper、Guardian 和受限文件访问。私有账户两次 PAM 登录，测试进程按已安装版本和进程所持套接字核对服务身份。日志 artifacts/nginx217-installed.log 的 SHA-256 为 `c2d967a3d4783aa7244fda3482fcff10ef7fb32c393a3260f6ed2c6889f61dcd`。

- [登录检查](../../Tests/Deployment/linux_system_authenticated.py) 在交接后和刷新旧令牌后均可读取当前 Nginx 选择及原生清单，选择实例、取消任务、受管发布评审与原生端口评审均返回 403。未登录返回 401。两次注销后读写都被拒。使用不存在的目标，仅核验路由权限。Guardian、部署定义、代理订阅的六条恢复路由也通过控制权和注销检查。
- [安装后验证](../../Tests/Deployment/linux_system_guardian_live.py) 核对卸载计划 `uplan-6df7c3b6fc144ee29c4b2b3490caa298`、修订格式、六步顺序及每步目标。冻结写入、复核修订、检查保留项、移除 Guardian、移除平台程序及清空平台数据均完成。失败和未执行列表为空，平台程序及数据根均不存在。宿主原有服务进程号保持不变。
- 同步将两条读取和四条控制端检查接到 `--docker-handover`，本轮未运行该分支。独立业务数据逐项销毁、保留 Guardian 和其他安装模式不在本次卸载范围内。

## 218 轮 Ubuntu LinuxSystem 宿主升级与双设备交接

使用 217 版 linux-x64 Server，SHA-256 为 `b786c9505c7068b6f82bd30e400b03373fe46bb97a4fb08710e7ee3fbde38fc2`。181 版宿主缺少后续 Core 工作区授权注册、WebServer 与 Helper 操作及恢复检查，因此执行完整升级。没有改动运行时版本或组件来源。

- 使用 [系统版脚本](../../Tests/Deployment/linux_system_stateless_acceptance.sh) 的 `--upgrade-only`。先校验安装版本、LAN 5000、Guardian、Docker 权限、服务健康及清空预检。按原安装 ID 升级后再次核对身份、签名和审计密钥与实例标识摘要、当前程序链接、实际进程文件、卸载器内容、服务与三组定时器。Docker、Nginx、Squid、Mihomo 与 sing-box 的主进程号及活动、启用状态不变。脚本在卸载前退出。artifacts/dock218-upgrade.log 的 SHA-256 为 `c4618a349513611ae673ad048ecca51dd618f78921598a77cb818a8eb2e5811d`。
- 在实际安装的 217 版执行 [系统认证脚本](../../Tests/Deployment/linux_system_authenticated.py) 的 `--docker-handover` 和默认分支，均退出 0。两个设备身份使用同一 PAM 用户。交接后 13 条读取路由可用，包含 Web Server 当前实例和原生清单。旧控制端与刷新后的观察者均无法选择实例、取消任务、评审原生站点和受管发布。两端注销后 13 条读取全部失效。Docker 引擎评审、读取回执与刷新撤权检查通过。
- Docker 29.8.2 的 CLI 与服务端观察均为容器 2、镜像 3、网络 4、卷 0。网络完整 ID 一致，创建容器仅评审，未确认请求未建立操作记录。原生 Nginx 清单和站点观察完整。UFW 停用，Tailscale 无独立恢复通道。没有执行宿主防火墙、Tailscale 或 Docker 变更。artifacts/dock218-auth.log 的 SHA-256 为 `bd4e4e2a45423b988d5e7b0d53b06dd7d4695cfa166dd111449ee8105fb34ecf`。

### 218 轮 SM-X510 与已安装的 LinuxSystem 交接

[平板验收方法](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#docker-实机清单与交接) 使用实体 SM-X510、API 36、217 版宿主和 Docker 29.8.2。通过限源、限时的 HTTPS 入口局域网直连，宿主在回环逐次核对已安装 Core 的进程与套接字。登录与会话切换在宿主完成，平板使用一次性验收凭据。没有将 PAM 口令或 Core 令牌传给平板。

- 原有隔离包与首次构建的调试签名不同，更新被拒。核对指纹后用原签名保留数据更新。首次握手在尚未打开登录页时触发未初始化的信任存储，未取得清单。将初始化移至应用启动后，握手和清单通过。
- 注销后首次断言预期 401，实测 403。核对[登录契约](RelaxKonOS.Login.md)和工作区会话检查，访问令牌未自然过期，已失效会话不能读取清单。改为同时断言工作区拒绝和刷新失败。两次注销后分别验证刷新返回 401。
- 完整复验的清单、评审、交接后清单、旧控制端评审、注销后清单依次为 200、200、200、403、403。两次读取与 CLI 一致，容器 2、镜像 3、网络 4、卷 0，概览中逐项可定位。最终容器、镜像和网络完整 ID 及卷名集合均未变。未提交引擎重启。宿主 Docker、Nginx、Squid 进程号分别保持 1831、1420、1687。临时目录和 TLS 材料清理完成，两个隔离包保留。未验 Android 登录页面、外部 Compose 选源和实际写操作。
- 证书、会话和 Docker 相关 JVM 测试 191 项通过，无跳过。隔离应用与仪器包 SHA-256 分别为 `955e1e3c430e5a7f340ecc061ddc07500e8574224ee0b6afc57b5365d2f921da`、`cb9cbb1544e67e82ff73094cd1673f0132f768580e4c661ad23b034c4a79197b`。artifacts/dock218-confirmed.log 的 SHA-256 为 `33ecbea69e83132f75d2399cfa99a045ec72811ed351d9dd842da73606a8e0f0`。

## 219 轮 LinuxSystem 与实体平板的外部 Compose 评审

沿用 218 轮 Ubuntu 217 版和 SM-X510。按[复验步骤](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#在交接前附加外部-compose-选源)使用单次授权的局域网 HTTPS 入口。平板使用生产网关、仓库、列表与弹窗。登录响应由仪器提供，真实 PAM 登录、控制权交接和注销在宿主执行。未验完整工作区导航和 Android 登录页面。

- 首轮选源 200，外部改文件后评审 409。再次选源 200，评审 503。宿主未配置受审 Compose 程序。独立下载官方 docker-compose-plugin 5.6.0-1~ubuntu.26.04~resolute 的 amd64 包，SHA-256 与 APT 索引一致，为 `a0b9c82230ed64bed886f7ac569641fd6aa4e30598c72318ce3bf94cfbe884e6`。包内可执行文件与宿主文件均为 `40343e21ca777173e69cff5dbafeb37c6f81f3b0d57d9e597f036e95eb63e76a`。仅验收期间向 Core 注入程序路径和摘要。
- 两次带临时配置的复验均返回 200、409、200、200。未启动的无卷临时容器使清单变为 3 个容器、3 个镜像、4 个网络和 0 个卷。平板显示 cache 可能替换，现有容器 1、命名挂载 0、发布端口 0。末轮还验证失效提示和结果无需额外滚动可见，改为越级路径后结果消失且不能预览。控制端评审、交接后清单、旧控制端评审和注销后清单为 200、200、403、403。两次注销后刷新均为 401。
- 无项目部署或引擎重启。撤销临时配置并重启 Core 后健康，进程号 603415。原容器恢复为 2 个，全部资源身份恢复。Docker、Nginx、Squid、Guardian 和 Helper 进程号保持 1831、1420、1687、585838、585820。原配置下完整评审仍需管理员配置受审程序。
- Docker、会话与证书相关 JVM 测试 194 项通过，无跳过。最终隔离应用和仪器包 SHA-256 分别为 `6ad71a93301f72ea0a2af9778fc71393d6b6ea05e6ad8ca3742104bff9d6e69c`、`7fe02cf5b7e62bddad818a1f1f31c97f101844a1ebabee5a21e44e0528bab1b4`。artifacts/dock219-final.log 的 SHA-256 为 `aac360dcb5c19ef8762fd5445b5c21332c6f16dd8da39e10d48f1c03da616993`。

## 220 轮 LinuxSystem 与实体平板的镜像归档评审

Ubuntu 上已安装的 217 版 Core 和 SM-X510 按[归档评审步骤](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#在交接前附加镜像导入评审)直连验收。单层合成归档来自共享协议测试，13,824 字节，SHA-256 为 `bab2daa25ac2a753908b9a1f16e959c1bdecc4800393ab46d9ed898dd517a4a7`。使用 219 轮的隔离应用，更新仪器包，后者 SHA-256 为 `e87d8a526ba040f69a0b42443db4742b8f5838f43cf1e2d266b5981b319fc7fe`。

- 控制端经生产网关上传，导入评审 200。两端核对镜像 ID、归档摘要和单层信息，按返回操作号查询 404，同 ID 导出 404。没有提交加载。其他设备接管后原平板读取清单 200，导入评审、导出和引擎评审均为 403。注销后读取 403，两次刷新均为 401。
- 局域网入口只允许固定样本。传输解析本地另验分块、定长上传与七例非法输入。JVM 测试 194 项通过，无跳过。宿主两个容器、三个镜像、四个网络身份及空卷清单不变。未调用系统文件选择器，未读取宿主已有镜像内容，未验证实际导入、导出成功和恢复。artifacts/dock220-final.log 的 SHA-256 为 `e9dbbbaafe1a3e455b3f205edef8037aac2cebf9b70821888a20cdf2d662989f`。

## 221 版模块停用与卸载台账

Core 在存储迁移前执行停用检查，平台卸载也调用同一套 SQLite 台账检查。本轮需要构建完整 Linux x64 Server 包。SHA-256 为 `d0899fff836b833e50f13c6742a8a3aea8a27102d13e662cec4541c5bff2212c`。

- [存储测试](../../Tests/Server/RelaxKonOS.Server.Tests/HostStorageChecks.cs)逐一将 11 张 Docker 操作表和防火墙操作表替换为视图或改动大小写。停用和清空均被拒。用视图替换迁移表时两项停用和清空同样被拒。宿主迁移、离线清空命令、P5 卸载、Compose 四个中断点、防火墙三类操作各八个中断点通过。中断用例使用模拟原生效果。构建零错误，30 条警告位于本次未修改的文件。
- Ubuntu 26.04 使用同版 systemd-container 259.5-0ubuntu3.4 临时解包的 systemd-nspawn。运行[隔离脚本](../../Tests/Server/run-container-interruption-linux.sh)的 `--private-ledgers` 分支，两个参数依次为发行包的 payload/linux 与 nspawn 程序路径。私有根、网络和 PAM 账户内启动系统版 Core 与 Helper，未连接宿主 Docker 套接字。分别以视图代替 docker_container_operations 和 firewall_rule_operations，清空预检返回 66。停用对应模块启动失败，日志符合各自的阻断原因。
- 初次误以为恢复表即可放行，实测连续两次仍为 66，SQLite 辅助文件没有变化。复验确认失败的启动留下 package-startup.json。修复台账后仍拒绝清空，正常启动后标记自动清除，登录成功、已停用的 Docker 清单返回 404，预检恢复为 0。两项均通过。宿主 Core 健康，原有服务进程未变。artifacts/ledger221-confirmed.log 的 SHA-256 为 `89cf0f27335c88b2f6fd9f2c96f2af85b268571ddd9f0e55e46d559de9fed886`。
- Windows 本机以 Debug 程序运行[临时目录预检](../../Tests/Deployment/windows_purge_checks.py)。两张表异常时保留模式通过、清空模式被拒，恢复普通表后通过。WAL、11 张 Docker 台账、组件保留、个人版管道模拟和故障路径通过。artifacts/wp221.log 的 SHA-256 为 `e330d2ded1cadab16b9dfb991f07b35c626b4c05f87728fdd89d0e71e715e200`。未在本机卸载，未执行 Windows 虚拟机个人版 UAC 复验。

### 221 版 Ubuntu 已安装系统版

- [保留升级](../../Tests/Deployment/linux_system_stateless_acceptance.sh)使用 `--upgrade-only` 从 217 原位升级至 221。安装 ID、实例和签名材料不变，活动版本链接与 Core 进程一致，健康检查、三个定时器及升级前后清空预检均通过。Core 进程号 612268，Nginx、Squid、Docker 进程号保持 1420、1687、1831。未在宿主替换台账，未清空或卸载。artifacts/upgrade221.log 的 SHA-256 为 `0e7f66abdd548b557ed32c91fef542b9203c0e51a55d174ef025e96e3e22b0f6`。
- [系统登录与交接](../../Tests/Deployment/linux_system_authenticated.py)两个分支退出 0。交接后原控制端仍能读取 13 个授权入口，管理被拒，刷新后观察者权限不变，注销后 13 个入口全部拒绝。核对原生 Nginx、Guardian 心跳与日志、Docker 清单与未确认不执行，以及旧写入入口下线。UFW 停用，Tailscale 缺少独立控制台，没有执行防火墙变更和 Tailscale 登录。artifacts/auth221.log 的 SHA-256 为 `bd4e4e2a45423b988d5e7b0d53b06dd7d4695cfa166dd111449ee8105fb34ecf`。
- SM-X510 使用 220 轮隔离包复验归档评审、同 ID 导出未找到、交接后两项 403、注销撤权与资源身份不变。artifacts/dock221-archive.log 的 SHA-256 为 `e9dbbbaafe1a3e455b3f205edef8037aac2cebf9b70821888a20cdf2d662989f`。本机离线运行隔离调试包全量 JVM 测试，2,055 项通过，零跳过。artifacts/grad221all.log 的 SHA-256 为 `6401217973344395c219cfe91caea5200b5c3f4a9c7e150abf5e3c7ecf7315af`。

## 222 版系统订阅时段交接

[定时草稿](../proxy/recovery.md#在线与停服执行器交接)在 Linux、Windows 系统版均由 Core 与停服执行器调用。当前到期时段的前一执行者不同时，用通用协调器检查现有领取、目标准入和原始草稿，再登记并回读唯一时段。主机锁仍负责进程间互斥，提交领取后才可发起网络请求。这次修改位于 Core 和独立执行器共用的代码中，因此构建两套完整 Server 包。

- [SQLite 测试](../../Tests/Server/RelaxKonOS.Server.Tests/SubscriptionHandoffChecks.cs)验证仍有下载未结案、复用操作号、领取前撤权、领取后失去授权、取消、时钟倒退、来源不明和两个执行者争用一个时段。未提交的领取回滚，保留上一操作。观察与撤权、宿主存储、订阅恢复、配置回滚、订阅后台 44 项、模块驻留 33 项及 P5 卸载测试通过。
- Ubuntu 26.04 Linux x64 ZIP SHA-256 为 `368cefacd0f8db4d5ec9dbc044726ed461cd21302eb7855981fc25beecb9cf61`。按 151 版步骤复用已安装 221 版订阅服务定义，将 222 版候选包送入独立 systemd 环境。使用私有 PAM、TLS 源站和核对过的 Mihomo v1.19.30。宿主继续运行 221 版，Core 健康，独立服务进程不变。没有安装或替换宿主 Mihomo。
- [Linux 实机用例](../../Tests/Server/subscription-systemd-live.py)在 Core 和定时器均停止时，只将两条已完成记录的槽位各前移一小时并回拨测试订阅更新时间。未修改系统时间或等待自然整点。原 Core 任务交给停服执行器，原停服任务交给 Core。两边均出现交接记录，新增操作号与最终回执一致，原领取与草稿内容逐项核对。参与交接的两个路径各收到导入、首次刷新和接回刷新共 3 次请求，其余 6 个路径各 2 次。重复触发与重启无新增下载，配置未激活。下载中断、暂存后撤权、原回执提交失败、原号核实与外部改文件保护也通过。artifacts/subscription222.log 的 SHA-256 为 `a25eab3ca68eb0e5f27b32ea0f6d6b1e9ada62f57254a761c3a2d4e4f9df94d6`。

- 随后在 Ubuntu 宿主运行 [原位升级](../../Tests/Deployment/linux_system_stateless_acceptance.sh) 的 --upgrade-only，从 221 升至 222。安装身份、实例与签名密钥不变。Core、Helper、Guardian、三个定时器与健康检查正常。清空预检通过，未卸载。Nginx、Squid、Docker 主进程均未改变。宿主未配置订阅授权，测试暂存目录已移除。
- [登录态回归](../../Tests/Deployment/linux_system_authenticated.py) 分别以 --docker-handover 与默认模式运行。核对切换后 13 条观察读取、旧会话管理拒绝、双登出撤权、Nginx 原生资源与退役路由、Guardian、Docker、防火墙及 Tailscale 边界。原位升级与登录态日志见下表。
- Windows 11 Home VMware 全新 WindowsSystem，PowerShell 7.6.11，监听 http://127.0.0.1:15522，Core 与刷新服务使用 LocalService，关闭 Guardian。Windows x64 ZIP SHA-256 为 `6e28537af837dad10acc3a9fd9b824862fec68b31faa26d25bd33e8d7d903baa`。按[隔离 Windows 验收步骤](../../deployment/README.md#在隔离-windows-上验收原生订阅刷新)使用 165、167 版测试服务归档（`c6c973672aba0fd841d4b3ed96eed4fcc7b13d2127062399a15bd25489c4321b`）和官方 Mihomo v1.19.30 归档（`22c09fd67673895ef7cd6b1820563918275c3d316f2462b306208675118db3c0`）。
- 首次运行时验收进程锁住安装目录内的 SQLite 程序集。只读确认无订阅、领取表或测试策略后，将验收脚本改为先逐个核对 5 个程序集摘要，再从外部发行包加载。复跑退出码 0。临时策略使保留及清空卸载均在停服前拒绝。LocalService 生成两个受保护的 httpbingo HTTPS 测试源并退出。停服下载、原生校验成功与失败、错误引擎摘要阻止发布、无效草稿未变和在线导入均通过。
- 两个服务停止后，仅将 4 条原领取中两个已完成时段各前移一小时，回拨对应测试订阅更新时间。分别由 Core 和停服执行器接回对方的草稿。核对新增两个操作号、文件标记、数据库回执及原有记录，共 6 条，未激活配置，无暂存。服务恢复，临时策略、测试服务与引擎移除。此处未统计外部请求次数。
- 核对安装 ID 后明确清空 WindowsSystem，回执 `uplan-2485e7e8763c4146a8ae08c252bcf433` 共 5 阶段通过。程序、服务和临时平台数据已移除。检查绝对路径、无重解析点及包摘要后移除本次传输目录。

| 本地日志（artifacts/） | SHA-256 |
| --- | --- |
| upgrade222.log | `df9d13fd323d617e9735d911c18fd91e44ccceb39195e98dba6341a528d14128` |
| auth222.log | `bd4e4e2a45423b988d5e7b0d53b06dd7d4695cfa166dd111449ee8105fb34ecf` |
| sub222-win-retry.log | `e7761b81f4fc28f5fa2d22fb463020f40cf3448f5a2b829022a690d0b0e9989b` |
| win222-remove.log | `70b4a2a45bc6691bab68cdd8526e12a97163bf6525bde92b2a2d166ce1962126` |

本轮未等待自然跨时段，未测试下载中卸载，也未复验 Windows 个人版。通用交接的生产证据限于订阅调度，不能推及其他 6 类任务或远程交接接口。

## 223 版持续任务暂停与 PostgreSQL 跨时段备份

- [任务约束](../../Tests/Server/RelaxKonOS.Server.Tests/P4StatelessChecks.cs)使用模拟执行者核对全部 7 类任务。强制任务在冻结前拒绝暂停，凭据到期不能改为非强制。普通任务上一批未完成时尝试恢复，恢复失败时要求核对。拒绝同一执行者交接和把结果状态作为请求。未注册的通用任务端点和路由声明已删除。本项为协议和协调器测试。
- [调度用例](../../Tests/Server/RelaxKonOS.Server.Tests/PostgreSqlBackupAutomationChecks.cs)共 27 项通过。[SQLite 并发用例](../../Tests/Server/RelaxKonOS.Server.Tests/DatabaseObservationChecks.cs)另验同实例不同到期时段争用、重开、时钟倒退、无效摘要与不同实例隔离。观察、存储和 P5 卸载回归通过。变更涉及共享协议、Core 和停服入口，使用完整 Linux x64 Server 发行包。
- Ubuntu 26.04 x64，使用 debootstrap 的 resolute 最小系统和 systemd-nspawn 建立专用系统根，无外部数据挂载。Server 包 SHA-256 为 `45d02a4212f2555b356aca8f570621ad05450f0d60f398e754882837fdb1f609`，同源码测试程序压缩包为 `01f78c69fc3a4bc5b74060e14b539fe50048bcef5b4aedf59fba455fa25663bb`。按 [DB-02](../../Tests/PostgreSql/README.md#db-02-product-path-checks) 准备标记、程序集与发行包，在独立 PID 空间内允许核对进程路径。第一次启动联网运行 native-helper-smoke.py，传入测试程序及 --major 18 --initialize-only。签名候选 18.7-0ubuntu0.26.04.1，安装回执与重放、无默认集群、初始化、本地认证、仅回环监听和 SCRAM 均通过，随后停库关机。
- 第二次启动使用 --private-network，检查仅有 lo，启动同一集群后执行[离线备份脚本](../../Tests/PostgreSql/native-offline-backup-smoke.py)。使用实际 Core、非特权执行账号、常驻 Helper 和 Unix 套接字。Core 持锁时停服入口让出。Core 停止后先按停用策略初始化空台账，再授权停机备份。
- 分两次写入单条合成的早一小时时段。第一条是相同策略无入队回执的 Pending，第二条是已替换策略的 Completed，使用 64 位非十六进制摘要。两次均返回 database.backup_unverified 和退出码 75。原集群在运行，修订、授权、备份列表及唯一的测试行未变，无未决维护。每次核对完整记录后仅移除该合成行。未改变系统时钟。
- 随后执行真实备份并校验，重复运行未再派发。修改源库行值为 99 并撤销 SELECT 后，在无 TCP 的独立实例上验证原值 28 和原授权。核对软件包、数据与配置两组文件、清单、页校验和及私有路径。重启 Core，SQLite 仅一条完成记录，操作号和清单摘要与 Helper 相符。关闭授权，两个启动阶段均退出 0。核对挂载、进程根和包摘要后已移除本次临时系统根。宿主未安装 PostgreSQL。
- Ubuntu 宿主升级脚本首次仍期望 221，在安装前停止。核对活动版本 222、服务健康后以正确版本重跑 --upgrade-only，升至 223。保留安装身份、实例和签名密钥，清空预检、三项定时器及健康检查通过。Nginx、Squid、Docker 主进程均未改变。登录用例首次因仍指定 222 在输入凭据前退出。以 223 重跑 --docker-handover 及默认模式均通过，核对交接后旧控制端的 13 项观察、管理拒绝、刷新限制与双登出撤权，以及各应用原生读取和已退役路由。
- 本次 PostgreSQL 实测使用已有领域执行器和 db_backup_claims，未接入通用任务协调器。未验证自然跨小时、真实断电、跨主机物理备份或 Windows 个人版复验。独立恢复在同一系统根的临时集群中完成。

| 证据 | SHA-256 |
| --- | --- |
| native-offline-backup-smoke.py 实测文件 | `45a4ab6295c879178ce1276aa721d2e3ba560ce70e5a439d56cda307766b9944` |
| 隔离根 check.log（销毁前核对） | `fb65d1fca57c8e3117095820193030a4d2d4f71b267d23764bb83c7a803c8d4c` |
| artifacts/db223-native.log（仅保留阶段、版本、通过行） | `cd1e94d08f794259b7fa12b1146a35d3c34246924cedbcb27da665d5693337d6` |
| artifacts/upgrade223.log | `f45c74061abdfd68bffa1feff169481c3d267938e279fddc4faa2862621d0105` |
| artifacts/auth223.log | `bd4e4e2a45423b988d5e7b0d53b06dd7d4695cfa166dd111449ee8105fb34ecf` |

## 224 版浏览器书签保留与跨会话撤权

[Browser](../applications/RelaxKonOS.Browser.md) 此前只要求有效 JWT。现在 12 项接口均通过 AddWorkspacePolicies 核对令牌角色和当前工作区会话。卸载协调器把任一用户仍有书签视为保留项，保留卸载可继续，清空平台数据在停服前拒绝。读取不投影用户标识、标题或 URL。这次改变 Core 路由授权、SQLite 检查及清空协调器，因此发布完整 Server 包。

- 本机构建成功。[HTTP 测试](../../Tests/Server/RelaxKonOS.Server.Tests/OptimizationChecks.cs)覆盖旧控制端、令牌角色为观察端和失效会话。[宿主存储](../../Tests/Server/RelaxKonOS.Server.Tests/HostStorageChecks.cs)实测两名用户各有一条书签，删除其中一条仍拒绝清空，删除最后一条后允许。缺表和视图替代也拒绝。首次停库命令回归发现 SQLite 只读打开会创建空 WAL 和共享内存文件，导致首次检查误报路径变化。追加主库身份、空 WAL 和第二次快照核对后，首次及后续修订一致。优化、观察、宿主存储、独立清空命令和 P5 卸载五组回归通过。
- Ubuntu 26.04，Linux x64 包 SHA-256 为 `41ff2de1529b36eadc7d321bd205426be296915b8efff01d9fbd2807fc0fd516`。在临时 XDG 目录运行 [LinuxUser 用例](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，参数为 ZIP、摘要、false 和 --authenticated。关闭 Guardian，使用 PAM 和实际 Unix 套接字。单条书签阻止清空，Core PID、安装身份、健康状态不变。保留卸载回执 `uplan-2a0cf22e974a4835b93cc40e21d30f78` 共 4 阶段。重装后原身份、签名密钥与书签完整记录一致。
- 当前控制端按 ID 删除唯一测试书签，清空回执 `uplan-2f4d11f3f0c145c0ab06fc0dcd858de2` 共 5 阶段。重装后新身份拒绝旧令牌和工作区，独立密钥恢复原加密书签，历史为空。交接给同账户第二个设备身份后，原令牌仍能读设置、书签与历史，9 项管理动作均返回 403。新会话重新取得控制权后能删除恢复的书签。已注销的会话失去三项读取。测试安装已清理。
- LinuxSystem 宿主从 223 升至 224，身份和密钥保留，定时器、健康检查、独立服务及清空预检通过。使用[登录态脚本](../../Tests/Deployment/linux_system_authenticated.py)的 --recovery-roles、--docker-handover 及默认模式。部署描述符、订阅、Guardian、书签共 8 条备份与恢复路由依次验证未登录、控制权交接、刷新和双登出。此宿主未配置恢复密钥，控制端到达缺密钥检查，观察端在此之前被拒绝。13 条观察路径与原生资源回归也通过。
- [Windows 本地预检](../../Tests/Deployment/windows_purge_checks.py)用临时 SQLite 和实际 PowerShell 函数验证书签阻止清空、允许保留。未卸载开发机程序。
- Windows 11 Home VMware，PowerShell 7.6.11，Windows x64 包 SHA-256 为 `f46bdc7fd2f8823930a102bf37f03fd277b530f9cfa0991edf6ea0b53abc51ab`。空白系统版运行 [WindowsStatelessAcceptance](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，启用 -ExerciseBookmarkRetention、-ExerciseLatePurgeRefusal 和 -ConfirmMachineChanges。使用发行包内 5 个已与安装文件核对摘要的 SQLite 库，直接向空表写一条合成书签。保留卸载前和同版重装后，清空均在停服前拒绝，核对服务 PID、健康检查及书签全部字段。移除精确匹配的测试行后继续。未用 Windows 用户身份登录浏览器。
- Windows 保留回执 `uplan-d9314ca9217a4c42a99ae39ffe8626c3` 共 5 阶段。分别在已移除程序后注入未决事务、替换空目录、原地修改台账字节，三次均记录 5 项完成和 1 项失败，明确拒绝数据删除，同一身份重装成功。随后清空重装获得新身份。Core 自动拉起、独立 Guardian 分别在保留和清空下继续运行并接回均通过。最终回执 `uplan-278bcc9812924fc39a60cc2037225a5e` 共 6 阶段成功，测试程序、服务、数据和传输目录已移除。
- [桌面客户端](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/BrowserCapabilityChecks.cs)使用实际 BrowserClient、认证处理程序和模拟传输，验证观察端不发起修改和备份、获取令牌时更换地址、401 后角色降级、响应期间同账户重新登录及新会话可用。SDK 检查验证更换主机后阻止旧窗口继续调用。未在真实桌面或 Android 界面复验，Windows 个人版仍待桌面 UAC。
- 此轮书签通过当前用户的现有接口删除，卸载器不代删。其他业务域的独立销毁、全流程组合授权及跨进程恢复仍待验证。

| 本地证据（artifacts/） | SHA-256 |
| --- | --- |
| user224.log | `5163cc5c149835aa97036f774ab33b5b57694007763618af4dbfe7132220b040` |
| upgrade224.log | `3bcfdf97cc3ac6f1d6a7c4600b63490962e199ed182e5dd559889ec9757c039a` |
| auth224.log | `74418746a604f165a4d36e5caf1b2848d896c964ebd28dc85a882e86772c89b3` |
| win224.log | `a507c7916c72236507675a4e2ab06b285776c3d24b04d56cd5039c4a61e87f9c` |
| windows-purge224final.log | `979ffc49300f5b5d7fbfa57479e57c526743f4292f866b364d79f88948904555` |
| browser224-client.log | `7085b97f7e07e871906808b3ddcd866ade8dd5ac6f1a213dde5abde833cf9120` |
| check224final--purge-ledger-cli-only.log | `64bd0b822f9698ab0e9f9510ff0f090308e5103100a2ef8ada75da60b994eb24` |

## 225 版设置入口与控制权交接

本次改动在 Core 增加工作区读写策略，覆盖 Registry 11 条、工作区设置 10 条、应用设置 3 条。授权要同时满足令牌角色和当前会话权限，主机提权和资源归属检查继续执行。使用完整 Linux x64 包 `0.3.0-dev.stateless225`，SHA-256 为 `f576810cfce7f95932e2de789b76010b2ec47f8278092b9ea7ed2abcc77ca029`。

- [LinuxSystem](../../Tests/Deployment/linux_system_authenticated.py) 从 224 原位升级，身份与签名密钥保留。经 PAM 登录，两个设备身份交接，旧控制端和刷新后的观察端可读，12 条写路径均返回 403。两次注销后对应会话的读写均拒绝。现任控制端向 Registry 提交无修订的浏览器字段得到 428。其他写请求使用空载荷或不存在的测试目标，本轮不覆盖系统版真实设置变更。
- 首次验收将用户目录读取固定预期为 403，实际主机管理员可读。复验检查 `registry/context` 的用户发现能力、`registry/check-elevation` 结果与实际用户列表授权一致。该项为带提权检查的读取，未将发现用户的能力用于授权写入。八条备份恢复路径、Docker 等 13 项观察路径和常规系统验收也通过。
- [LinuxUser](../../Tests/Deployment/linux_user_authenticated.py) 在独立目录完成 6 次 PAM 校验。交接后旧控制端持正确修订也无法经 Registry 改写浏览器历史开关，工作区偏好写入也被拒绝。当前控制端写入成功，重复使用旧修订返回 409，观察端从 Browser 和 Registry 读到一致结果。保留重装和清空重装后的书签加密恢复复验通过。
- 本机服务器检查通过 Registry 归属与提权、设置持久化、优化、观察权限和宿主存储五组回归。Ubuntu 终检 Core、Helper、Guardian 和三项定时器均运行，Docker、Nginx、Squid 主进程仍为 1831、1420、1687，测试临时目录计数为零。225 版未在 Windows 两种模式或真实客户端界面复验。

| 本地证据（artifacts/） | SHA-256 |
| --- | --- |
| user225.log | `58b237db5ca9175f59077b8c97b4a70b85fd29ad83b261127f0e873a91582e97` |
| upgrade225.log | `e0819a2ecec684ecc760d397e8c5cdfa58b94dad08fa3de927a7915f8f21808b` |
| auth225.log | `7b4c4abf988be48b8addc3daed0dab10121d9fca1d0e868e384477a9bbf1b37a` |
| check225--registry-access-only.log | `049219e9e0b65d5cba41e07b1018c6dd9dff72f86413431d2680ee7b681bab48` |
| check225--settings-only.log | `ebe692dd5fd8549bc7d27182e7fc6287b4438e68789d24649aa90d309c3f36b8` |

## 226 版订阅、部署目录保留与桌面设置会话

Core 在清空平台数据前核对业务数据，改动包含 SQLite 只读快照、卸载协调器及默认部署目录常量，需更新完整 Server 包。发行版本 `0.3.0-dev.stateless226`，Linux x64 的 SHA-256 为 `5131b6a533d2a66e276c66647b5804d04a17f5c26e6cc5d80933cc9e49813ceb`，Windows x64 为 `8e94de7d6facfb6b3cab61f901f25fb40ae4a98c965398bf9b2c3b0d10c1ffb5`。

| 验收对象 | 操作和结果 |
| --- | --- |
| Ubuntu 26.04 宿主 LinuxSystem | [升级脚本](../../Tests/Deployment/linux_system_stateless_acceptance.sh) 用 `--upgrade-only` 从 225 原位升级，实例、安装 ID 及签名秘密保留。经 PAM 复跑 [会话检查](../../Tests/Deployment/linux_system_authenticated.py) 的 `--recovery-roles`、`--docker-handover` 和默认组，均退出 0。终检 Core、Helper、Guardian 和三个定时器均活动，健康检查通过。Docker、Nginx、Squid 仍为 PID 1831、1420、1687。未对运行中的宿主清空。 |
| Ubuntu 隔离 LinuxSystem | [私有 systemd 启动](../../Tests/Deployment/linux_system_guardian_boot.sh) 只启用回环接口。[实测](../../Tests/Deployment/linux_system_guardian_live.py) 合成部署文件、孤立草稿、清除草稿标记后仍保留的订阅行分别阻止清空，退出 66，Core 与 Guardian PID 不变。保留和清空均在独立 Guardian 仍运行时完成接回。Core 停止时续期服务写入一次受保护的扫描记录。 |
| Ubuntu LinuxUser | [个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 使用独立目录、关闭 Guardian、打开 `--authenticated`。部署文件、孤立草稿及仅有订阅时清空均退出 66，服务状态检查成功。移除合成数据后复验书签、偏好、Registry 和 Git，完成六次 PAM 校验。保留回执 `uplan-9d852534f79142d4b91dc9e2197bbc3e`，清空回执 `uplan-db65457b75a649cb84a4f61351faa9bf`。 |
| Windows 11 Home VMware 系统版 | PowerShell 7.6.11 运行 [验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，参数包括 `-ExerciseBusinessDataRetention -ExerciseLatePurgeRefusal -ConfirmMachineChanges`。先验证只有书签时清空被拒，再加入订阅，保留卸载重装后核对身份、书签和订阅。只移除匹配的测试书签，订阅仍阻止清空。移除测试订阅、单独放置部署文件后仍拒绝清空。三类卸载中途变更均在程序删除后拒绝数据清空，随后以原身份重装。两种保留 Guardian 的流程均成功接回。最终重装取得新密钥，测试卸载后服务及进程数为零，程序、数据与验收暂存目录已移除。本次日志只保留通过项，未保存 Windows 回执编号。 |
| Windows 个人版 | 未运行 226。仍需在虚拟机标准权限桌面交互确认专属 Helper 的 UAC。 |

Linux 系统版首次执行只输出最后 25 行。调整成功时的输出筛选后使用同一包再执行，完整日志含部署目录和订阅检查。复跑的未决事务、空目录替换、台账字节变化回执依次为 `uplan-38e9531267f349209758e2b1667aa3a2`、`uplan-e2f827914d78409aa44c7bc56bfae0da`、`uplan-0432f900f4564623b818a93b763ad952`。三次均验证程序已移除、平台数据删除失败和原身份重装。最后 `uplan-44599b580d5c4832bb3f800cc64a5f51` 六项完成。宿主验收临时目录终检计数为零。

### 本机与未通过项

- 服务器 `--host-storage-only`、`--purge-ledger-cli-only`、`--p5-uninstall-only`、`--optimization-only` 通过。核对订阅保留、部署目录身份替换和无效根、无业务内容泄漏、阶段失败及重试。[Windows 预检](../../Tests/Deployment/windows_purge_checks.py) 使用已发布的 226 包验证两个独立保留项，未在开发机执行卸载。
- [桌面工作区](../../Tests/Client/RelaxKonOS.WorkspacePreferences.Tests/Program.cs) 模拟 HTTP 验证目标地址、工作区、令牌不匹配和观察端写入均在取令牌前拒绝，当前登录正常刷新后可连续保存。切换账户会话后旧响应不更新修订或发布终端外观。首次运行测试提前释放本地化服务，延长测试服务生命周期后复跑通过。[应用配置](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/AppSettingsSessionChecks.cs) 另验 401 降级、旧 404 丢弃、条件写和清空，浏览器与 Registry 能力检查通过。
- [设置 HTTP](../../Tests/Server/RelaxKonOS.Server.Tests/SettingsSystemVerification.cs) 使用本机真实 HTTP、测试身份与桌面客户端，验证终端修订与 Registry 冲突、布局并发竞争、壁纸条件上传及下载，另验双连接通知和跨用户拒绝。未通过真实桌面和 Android 界面执行本轮设置交接。
- 三模式的订阅和部署文件均为合成数据，测试仅精确移除自己写入的数据。生产卸载器不会自动销毁订阅或部署目录。自定义部署存储根、各业务域独立销毁和完整组合授权回执仍未验收。

| 本地证据（artifacts/） | SHA-256 |
| --- | --- |
| upgrade226.log | `b30e4cfad975de61b0b4766f0ab99ae621ebf005015c05798a678b358354f2bf` |
| auth226.log | `7b4c4abf988be48b8addc3daed0dab10121d9fca1d0e868e384477a9bbf1b37a` |
| guardian226full.log | `dbdb68c3f4b344b8c6e77ad7354cd96fe6742b636ad37ac63c3131d1011af3f1` |
| user226.log | `eacd5207fbf5ca2d1abcaf64ec3a9be6a21d4913c6376cf27bfac9c594c228ef` |
| win226.log | `2acd19f4148849a1c3fdbb1601866e89a0f37391645733bc78e83edc16429cbb` |
| windows-purge226.log | `e28058b2dbdfbfbc2547936fc75354d88d7788188c4b999ffc5c682cf2f8ea7c` |
| check226--purge-ledger-cli-only.log | `64bd0b822f9698ab0e9f9510ff0f090308e5103100a2ef8ada75da60b994eb24` |
| check226--p5-uninstall-only.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| settings226.log | `ebe692dd5fd8549bc7d27182e7fc6287b4438e68789d24649aa90d309c3f36b8` |
| preferences226.log | `2941d0bc76147fd4ee3eaebafdd44d131d607377fb78b9d458047eae7434e742` |
| client226final--app-settings-session-only.log | `ddc78c1141617cf0e8c06285ec18b63c691839ef34719d325cca735d6275f3b5` |
| client226final--registry-capability-only.log | `3b5a2b933310f568a9cc7eeabc09deb00c7849498a6f3fcfe2b77c19ce81f794` |
| client226final--browser-capability-only.log | `7085b97f7e07e871906808b3ddcd866ade8dd5ac6f1a213dde5abde833cf9120` |

## 227 轮 Windows 系统版 SMB 服务管道与独立共享

Windows 11 家庭版隔离虚拟机，系统版仅监听回环地址。226 版先用 SHA-256 为 `8e94de7d6facfb6b3cab61f901f25fb40ae4a98c965398bf9b2c3b0d10c1ffb5` 的包复现故障。227 版基于提交 `28c8e6af4` 的生产代码，win-x64 Server 包 SHA-256 为 `c9032192192af5c3c70561a4b264017b4de7f1adc61b0cbd72bd28c8dd9e17a6`。Core 创建评审、共享协议和 Helper 同时变更，需要部署完整包。测试通过真实 Windows 登录、Kestrel、系统版 Helper 和 LanmanServer 完成。

### 226 版故障与处置

- 普通用户提交返回 403。管理员首次提交时目录只允许测试账户和测试操作员访问，Helper 记录 `AccessDenied`，操作 `1fcaddee-8a8f-49c6-82e7-eb0969868d05` 留在 unknown，未发现原生共享。
- 为继续在隔离实例复测，在核对操作号、路径摘要、失败审计和共享不存在后，人工清除了这一组测试操作和归属记录，保留原审计至清空。此处没有验证产品自动恢复。之后仅对合成目录授予 LocalSystem 读取与执行权限，创建 `ae53117f-1192-4a23-8ae7-61b6818c15d3` 和备注 `de757722-984a-40b9-97d7-c09aeb6e583e` 成功，两次权限切换通过。清空计划 `uplan-e7832920768f403f854cf356db695bd6` 完成六步。
- 227 版要求用户读取的目录与 Helper 打开的目录一致。提交时重新核对并保持路径句柄。生产代码不修改用户目录 ACL。原生调用阶段的后续拒绝或失联仍可能需要核对未决记录。

### 227 版复核

| 项目 | 结果 |
| --- | --- |
| 普通用户和管理员 | 两者均在目录对 LocalSystem 不可访问时预览被拒，阻断码 `creation_publication_unverified`，无待处理操作。只调整合成目录后普通用户允许预览，提交返回 403 和 `file-services.smb.elevation_required`，按操作号查询返回 404 |
| 第一轮管理员 | 创建、备注和两次权限变更后，只读查询 SQLite 得到 4 条操作，各为第三代、已结案，各有原生和最终审计，无问题码。唯一归属记录无未决操作，无需核对。清空计划 `uplan-468537ed6fc8466292b36720cd294f55` 完成六步 |
| 第二轮管理员 | 创建 `89f5b06c-b488-40ec-9eb1-8e93ada73b23`，备注 `86014029-887d-45b4-8603-0aa6cfd6c5f8`，读升读写 `64c50d81-7e63-4342-ab16-b415f0df3252`，恢复只读 `28cf9fa1-6576-41ad-882e-ae753013cd78`。备注返回 verified，其他三项为 configurationOnly。四项均重放并重查原回执 |
| 有效访问 | 经回环 SMB 读取随机内容并尝试改写，依次拒绝、允许、拒绝，核对本地文件摘要、唯一授权 SID、访问掩码及目录 ACL。只代表该测试账户和目录 |
| 会话交接 | 同一用户第二次以新设备名登录，观察到相同修订，新会话使用旧权限引用返回 404。旧会话仍能读列表，创建上下文和查询回执均返回 403 |
| 移除边界 | `removeDefinition` 预览给出 `creation_continuity_unverified`，提交 409，没有新回执、待处理项或目录变化。显式选择 SMB 返回 `deployment.smb_references_unknown`，Server PID 不变 |
| 清空平台数据 | 保留测试共享，计划 `uplan-99c9bdaa5b93451cbaeccec186edcbd7` 的六步均完成，平台服务及两个根目录消失。LanmanServer PID、共享描述符、备注和目录 ACL 不变。经 SMB 读回原 128 字节探针，写入仍被拒绝 |

| 重新安装 | 新安装 `rki-8282946c8d997d2a16ac37faf21a632d` 完整列出同名同路径、同修订的共享。归属为 noRecord，未托管且无漂移，原操作查询 404。再次经 SMB 核对原文件摘要和只读权限。清理合成共享后只读核对新库，操作、归属、审计三表均为零行 |

### 复测步骤与限制

在隔离虚拟机上使用同版解压包，以管理员 PowerShell 7.4 或更高版本运行 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)。要求系统版默认根目录、HTTP 回环监听、无普通共享且允许清空全部平台数据。先执行普通账户用例，再执行管理用例。第二次调用将清空并重装整套测试实例，使用前核对安装标识与可信包位置。

```powershell
$id = (Get-Content "$env:ProgramData\RelaxKonOS\install-state.json" -Raw | ConvertFrom-Json).installationId
$test = '.\Tests\Deployment\WindowsSmbServiceAcceptance.ps1'
& $test -ExpectedInstallationId $id -ConfirmMachineChanges
& $test -ExpectedInstallationId $id -ConfirmMachineChanges -ExerciseManagement -ConfirmPurgeAndReinstall -BundlePath 'C:\rk227b\bundle'
```

脚本创建随机命名、15 分钟后过期的账户，管理用例临时将其加入本地管理员组。测试结束前只清理符合路径、备注、权限、文件和身份检查的合成资源。若管理用例未指定清空与重装，原生测试共享清理后会留下已结案的归属行，重新测试须使用干净实例。普通账户与管理账户均在虚拟机本地直连。两个设备名代表同一机器上两次独立登录。没有验证物理跨机的 SMB 访问、Windows Server 角色安装、Windows 个人版、桌面或移动端界面，也没有通过产品删除共享或组件。

复测后确认普通共享、测试目录、账户与配置文件均为零。按新安装标识执行清空计划 `uplan-b59f33da46134eceaf1d27fea7ea7598`，六步成功。核对包摘要、路径和解包清单后清理两个临时暂存目录。服务端构建通过，30 条警告，0 个错误。原生样例、文件服务、主机存储三组回归通过。

本地 `artifacts` 下的复核摘要如下。2–4 为 226 版诊断，其中 3 记录发布失败。5–6 为 227 版第一轮，7–8 为最终脚本的普通账户与管理用例。

| 日志 | SHA-256 |
| --- | --- |
| build227.log | `509b7c50ff2e57cf18c10a06fee1ae605f65d5cbf712b947bf009c0f42514c46` |
| check227--file-services-only.log | `e78400186adbc17cc457ff1ffd6fd30edfaf4c7642cc1123f90fbee89e7e2428` |
| check227--host-storage-only.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| check227--smb-samples-only.log | `31804ef3655ef231ef1af1e4d1029eab4158c6ee68d9f6618a2822498e0f4a4a` |
| smb227-2.log | `ec0e3fc41a710dcc727599d1b9820e88ba52c1461ac3523d8681e502c21d03c2` |
| smb227-3.log | `b1304c7acbbecd374a90908550b06ab37d50e7155e0be4b46042c14831962fd5` |
| smb227-4.log | `dbcdf7ef142c803ddc3be0a165381bc0b55a133cfb6e20fddf1749498b14e68b` |
| smb227-5.log | `3dba0ccfca50d855595411c182d8ec96e93ea942b18c10de8064c5057895c0b4` |
| smb227-6.log | `f2b6e99c437e74d3c7ca0d367baab80ba2b34bdc245bf6c0a4d16318f936c412` |
| smb227-7.log | `3dba0ccfca50d855595411c182d8ec96e93ea942b18c10de8064c5057895c0b4` |
| smb227-8.log | `4a4b22a87295acb94eb5b3c823b82f36a9816207c5521e363d699abb0e8b55c0` |
| stateless-win-build227.log | `ccb639a5050949a67903d072cfc6aafa6752af208d2686ca76a20a36535d60b5` |

## 228 版 PostgreSQL 调度交接与中断后结案

生产实现见 `409b889a3`，验收脚本见 `da981d9f2`。交接发生在 Core 负责的共享安装队列预留处，停服命令也要选定执行者。变更跨 Core 和独立入口，使用 Linux x64 完整发行包。未修改数据库观察模块或 Helper 安装流程。

| 项目 | SHA-256 |
| --- | --- |
| 0.3.0-dev.stateless228 Server | `2697db5099180c54a6dcc6b63e5ab8a8fef7e0eec0960ec3bcb2d0afcdf6c571` |
| PostgreSQL 测试程序压缩包 | `87d3fffc1f5208350b2cae1a946c06e707e3bba7043a11d4d584d4c115dd61e7` |
| 最终验收脚本，LF | `28fea90d951ca305022f5ce5487f574e503a9f797c177dc0b48f1193cadb9d9b` |

### 验证条件和边界

- [复测步骤](../../Tests/PostgreSql/README.md#offline-backup-acceptance)使用 Ubuntu 26.04 x64 临时系统根，独立进程空间，无宿主数据目录挂载。原生初始化使用签名源 PostgreSQL 18.7-0ubuntu0.26.04.1，未生成默认集群。确认真实本机认证、回环监听、SCRAM、冻结版本回执和重放。后两次启动均检查仅有 lo。Core 以非特权身份运行，常驻 Helper 经 Unix 套接字接收操作。
- 首次测试外层脚本对所有进程设置了 umask 0077，包安装成功后初始化停在 InitializeDispatched，返回 database.native_failed。两个 root 持有的父目录均为 0700。废弃该测试根，在新系统根上使用安装器的数据根权限 0711 和默认 umask 0022 后通过。未对失败实例放宽权限或手改事务，也未证明该失败能自动恢复。
- 调度脚本直接运行正式 `postgresql-backup-once`。Core 持有宿主锁时，独立入口返回 `database.backup_owner_busy`。合成前一时段 Pending 和替换策略的非法完成摘要均触发退出 75，未修改授权或创建副本。逐次核对并仅移除注入的测试行。
- 在实际到期的首个时段停服备份，重复运行没有新增记录。对源库把 28 改为 99 并撤销 SELECT 后，在无 TCP 的独立集群读取原值与原授权，核对精确包版本、数据文件、配置文件、页校验和与实际使用的私有路径。其余副本由产品执行恢复演练并核对清单。
- 重新授予策略让下个时段立即到期，没有调整系统时钟。执行者依次为停服、Core、停服。每次交接均核对最新操作号、实例、归属、所有已完成占位与 Helper 验证摘要。未到期和重启时归属不变。
- 再次启动同一个临时系统根，保留前三份副本并授权第四份。仅在安装队列已持久化 Succeeded、SQLite 仍为 Pending 且归属 Core 时向脚本启动的 Core 子进程发送 SIGKILL。进程退出后再次确认同一占位仍未决。停服入口两次均返回 `database.backup_not_due`，第一次已按 Helper 的原操作号补记清单摘要。所有者保持 Core，备份集合和原生修订不变。重启没有第五条操作，最后关闭策略。
- 此项覆盖进程在备份成功与台账结案之间的中断。没有验证真实掉电、自然跨小时间隔、异机物理恢复或 Windows 个人版。测试使用系统版正式进程和测试环境配置，不代表个人版或其他数据库引擎。

### 清单独立核验

两个不同的临时系统根分别完成了上述流程。第一次在两阶段间增补了强停脚本，强停操作号为 `4C72D34D-BCE3-46D3-9676-E344A873F989`。另建干净系统根，用最终提交的脚本连续执行三次启动。以下为后一次的实测记录。每次关机后从外部以只读方式打开测试 SQLite，逐一与 Helper 台账及备份目录中 manifest.json 的实际字节摘要比对。最终均为四条 Completed、四个不同策略、最新执行者 postgresql.core、无未决操作且策略已关闭。

| 执行及核对 | 操作号 | 清单 SHA-256 |
| --- | --- | --- |
| 停服首次领取 | `0AD24E3D-07B1-4953-AF12-1F5E04850002` | `13B202AD9B4DB7D2D3B891B4EDA08BBCADF79DBCE2463B35411ABDA5D77F54ED` |
| Core 接回 | `AEDDABB9-2523-4B35-92F3-AF0BDE0AB0D0` | `5B2D7F93F3A0967EACCC800488E018ECABC778A45B9680E5BCF38E137834BF77` |
| 停服再次领取 | `743D66DF-D3CC-428B-BAAF-8C0B184E8080` | `50B42E547CCB6DD81CB0FADB5627EDD8E541BFE37765AF1C260BE283E393A6FC` |
| Core 被强停，停服核对原操作 | `E75A6A23-0CFF-4977-A7F1-7B2702F3DA8B` | `A6CC9D7EBE0801F4D4DA9F6CA1C7228DB4B46D49B7287C10842CA60C59BF1B8F` |

三套临时系统根清理前检查了挂载、进程根、暂存包摘要及 DB-02 标志。清理完成后不保留临时数据库。隔离测试期间宿主 Nginx、Docker、Squid、Core 的主进程号分别保持为 1420、1831、1687、698622。宿主未安装 PostgreSQL 18。

本地 Server 测试构建 0 个错误、30 条警告。PostgreSQL 自动备份 32 项通过，包括故意在事务内改写执行者，确认回读异常会回滚占位、保留原执行者并阻止派发。文件型 SQLite 两个执行者争用同一时段和不同到期时段的观察回归连续通过三轮。另通过主机存储、订阅恢复和 P5 卸载回归。

### Ubuntu 测试宿主原位升级

- 隔离根清理后执行 [Linux 系统版脚本](../../Tests/Deployment/linux_system_stateless_acceptance.sh) 的 `--upgrade-only`。226 升至 228，安装标识、实例标识、签名及审计密钥保持一致，保留 LAN 5000。升级前后清空预检通过，未卸载。核对当前可执行文件、健康、独立服务和三项定时器。宿主 Nginx、Docker、Squid 的主进程号不变。
- 宿主没有 PostgreSQL 实例授权。确认 228 版 Core 在运行后手动启动安装器生成的 `relaxkonos-postgresql-backup.service`，本次 journal 返回 `database.backup_owner_busy`，单元成功退出。Core PID 与健康不变，未创建 PostgreSQL 控制记录。实际停机备份和恢复只在隔离根上进行。
- [真实系统登录](../../Tests/Deployment/linux_system_authenticated.py) 的 `--recovery-roles`、`--docker-handover` 和默认模式共输出 28 条通过记录。覆盖八条备份与恢复路由、两次登录控制权切换、刷新和双注销后的权限、13 条观察路由、工作区与应用配置、Docker、Nginx、Squid、防火墙和 Tailscale 的指定读取、拒绝与退役入口。没有从这些结果推断所有原生写入或图形界面已通过。

本轮本地 `artifacts` 下的复核文件如下。复核日志只记录所需结果，不包含数据库内容或连接凭据。

| 文件 | SHA-256 |
| --- | --- |
| db228-interrupt.log | `ddb689d7f3adc617ac94f9ad29be37dcc365b2f0355550fe93e7e351430421c0` |
| db228-final.log | `3080f61546be40eb21f56a50a1d4fff9c4233dcf843765bbcd1ce9e7277f3612` |
| upgrade228.log | `0c6613a4cfe1727d9685b0bf4402a0fe04acbc02597a48cde07e6e6cd7d31531` |
| auth228.log | `7b4c4abf988be48b8addc3daed0dab10121d9fca1d0e868e384477a9bbf1b37a` |
| check228--postgresql-only.log | `5bdafae17047db7119e9ec316da216deb71d114657b2da7ccf1466160001356e` |
| observe228-3.log | `d99c6277ad93fcc5f9ecabd2ead5424d97e0c80186d9c5c561e2f49f021096c9` |
| check228--host-storage-only.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| check228--subscription-recovery-only.log | `8cc6932eb70dff2300d754e7c94a8af36f51d13abb10de9c764f24372eb91e59` |
| check228--p5-uninstall-only.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |

## 229 版证书续期交接与重启核对

本轮更新 Core 续期调度、停服入口、文件台账以及共用的交接协调器，需要完整 Server 包。版本为 `0.3.0-dev.stateless229`。Linux x64 的 SHA-256 为 `5e1d3feb1d333e6ff2560f85431448c293bd145a01516449d838003b4eafdbd8`。

### Ubuntu 26.04 系统版

[验收入口](../../Tests/Server/RelaxKonOS.Server.Tests/run-acme-live.sh) 和[登录态检查](../../Tests/Server/RelaxKonOS.Server.Tests/run-authenticated-acme-live.py) 使用同一发行包里的 Server、私有 Pebble、临时 Nginx 和临时 PAM 账户。各轮使用独立网络、挂载、IPC 和 PID 命名空间。宿主的用户库和公网 CA 未参与签发。

- `ari-fallback` 首次签发七天证书。Core 到达续期建议查询后强停。在隔离台账注入缺失的关联操作，停服命令退出 75，台账原样保留，没有新查询。恢复原始字节后停服入口沿用扫描编号接手，在第二次查询时强停，尚未创建续期操作。
- Core 再次启动接回扫描 `75c17e9f-e27e-40d9-9e2d-73d22b42328e`，起始时间不变。第三次建议响应被截断，按有效期完成续期 `e158b292-2800-4451-acdb-41266ff52aac`，叶证书指纹变化。替换通知收到 301，客户端未跟随跳转。再次重启检查扫描、回执、指纹和请求序列均未变化。Pebble 共收到两次订单和两次最终签发请求。
- 首轮在替换通知断言失败。18 版脚本预期 301 后有一次 GET 404，当前 [ACME 传输](../../RelaxKonOS.Server/Certificate/AcmeDirectoryTransport.cs) 已禁止自动跳转。保留首次失败记录，改为严格断言仅一次 POST 301，重新完整执行通过。
- 独立 `offline-renewal` 实测持锁、模块停用、历史缺失或被替换、台账别名阻断，以及叶密钥、ACME 账户密钥离线恢复。恢复后沿用原账户完成换发，Core 接回并读到新叶证书。该组单独计两次订单和两次最终签发请求。
- 命名空间测试前后宿主 Core、Nginx、Docker 和 Squid 分别保持 PID 787947、1420、1831、1687。测试目录已清除。宿主通过 [原位升级](../../Tests/Deployment/linux_system_stateless_acceptance.sh) 从 228 更新到 229，保留安装身份、实例和签名秘密。健康检查、定时器、独立服务与卸载预检通过，未卸载宿主。
- 通过 systemd 启动 `relaxkonos-certificate-renewal.service`，日志为 `certificate.renewal_owner_busy`，单元成功退出，升级后的 Core 健康且 PID 不变。Nginx、Docker 和 Squid 仍为原 PID。[登录态脚本](../../Tests/Deployment/linux_system_authenticated.py) 的 `--recovery-roles`、`--docker-handover` 和默认组共 28 项通过。覆盖恢复授权、控制端切换、指定原生读取及退役入口。宿主未实际换发证书。

### Windows 11 Home 系统版

Windows x64 发行包 SHA-256 为 `b5d55ae7ee001afb7afc830633e6de6a8441d773068eece92f01896947931d28`。隔离虚拟机全新安装 `rki-afe3aaafc7e1a52400ee987a446464b4`，使用本地回环 HTTP，关闭 Guardian。首次扫描前停止 Core 和订阅服务，执行 [WindowsOfflineRenewalAcceptance.ps1](../../Tests/Deployment/WindowsOfflineRenewalAcceptance.ps1) 的 `-ConfirmMachineChanges -ExerciseHandoff`，传入该安装 ID。

- 独立 LocalService 进程 2524 在 Core 停止期间按正常周期完成一次空扫描 `1967023b-af25-45e9-bc70-3028f9524a88`。模块清单未变化，Core 恢复后等待 75 秒，独立进程仍在，扫描文件的 SHA-256 不变。
- 在两端都停止且文件摘要一致时，测试脚本只把这条空扫描的完成时间置空以模拟中断。Core 进程 4416 沿用原编号和起始时间完成扫描。再停止两端，以相同方式模拟反向交接。此时调用安装版 `check-data-purge`，无输出且退出 66，扫描文件不变。
- 独立服务进程 3864 接手同一扫描，未重复开批或申请证书。Core 恢复健康，全部已装服务运行。最终扫描文件 SHA-256 为 `567c369a5ef36c5398cf52410d0278d49d03e9a5801064492737e19104f0ce10`。重复只读预检，退出 0 且仅输出 `purge-check-ok`，扫描摘要不变。
- 清空回执 `uplan-0ed2e5f9059c4c8e839db0e21d4b1808` 成功完成五步，已检查服务、进程、安装目录及数据目录无残留。核对发行包和解压文件清单后已清理临时目录。Windows 本轮只覆盖空扫描，未复验实际换发和 Nginx 重载。Windows 个人版需桌面确认 UAC，本轮未执行。

### 229 版复核文件

Server 测试项目构建 0 错误、5 条警告。以下本机 `artifacts` 下的文件包含登录态检查、宿主升级、三次隔离测试的筛选结果和十组回归记录。`cert229-live.log` 中第 1 次是旧跳转断言失败，第 2 次为停服换发，第 3 次为双向交接复跑。

| 文件 | SHA-256 |
| --- | --- |
| auth229.log | `7b4c4abf988be48b8addc3daed0dab10121d9fca1d0e868e384477a9bbf1b37a` |
| upgrade229.log | `495197111bc1048c212e77eab005c3d499e4ca919f3df35593e0074e424879c3` |
| cert229-live.log | `81dc8ecd2fa1ed8844da141be7ff1b435d4217fcb2900c973c1ef8adb6892a23` |
| check229b--acme-code-only.log | `435fc418af1e56e801cd51c4e6694a6439a8823ff7b5782c4c5638a1e70c8391` |
| check229b--certificate-binding-only.log | `c05280e8cdbc009e07f91cb802af476b3805ae81171476f21e7184c404627814` |
| check229b--certificate-renewal-records-only.log | `aa0c4202a69a4bde62cd36bc342003f53a33a2456e9c172dca175d89313d10bc` |
| check229b--certificate-replay-only.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| check229b--host-storage-only.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| check229b--observations-only.log | `fdc3cbd16477d466fa3ff1ddb2892ca172d12bf0bc263831e5a53d99e2e227c9` |
| check229b--offline-renewal-only.log | `3d2075a4698ec1f73823172304f0750cc6aa97501a32a804391c4160951e7b62` |
| check229b--p5-uninstall-only.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| check229b--postgresql-only.log | `5bdafae17047db7119e9ec316da216deb71d114657b2da7ccf1466160001356e` |
| check229b--subscription-recovery-only.log | `8cc6932eb70dff2300d754e7c94a8af36f51d13abb10de9c764f24372eb91e59` |

## 230 版自定义部署目录与平台清空

在 Windows 的临时数据根放置自定义目录和合成 `catalog.json`，把 `ApplicationDeployments__RootDirectory` 指向该目录。229 版安装包内的 `check-data-purge` 返回 0 和 `purge-check-ok`。这次复现只运行预检。230 版同时修改 Core 启动、主机数据库迁移和停服清空命令，因此发布完整 Server 包。

| 发行包 | SHA-256 |
| --- | --- |
| Linux x64 `0.3.0-dev.stateless230` | `59bf01612f858f7fc44d4f2a47fbb1e4c5eaaa5034d1589c0b2b03909f7b59fb` |
| Windows x64 `0.3.0-dev.stateless230` | `2be1457b52a6f18a66cfd42901ef1ab351ca4be951bc7741f011d65ab4145be9` |

四种模式的结果如下。涉及目录内容的现场检查使用合成文件，未使用真实部署机密。

- Ubuntu 26.04 隔离 LinuxSystem 通过[独立 systemd 启动](../../Tests/Deployment/linux_system_guardian_boot.sh)和[系统版验收](../../Tests/Deployment/linux_system_guardian_live.py)。用临时服务配置指定 `data/custom/history`，数据库记录为 `server/custom/history`。撤掉配置并重启 Core，再在旧目录写文件。清空退出 66，Core 和 Guardian 均未停机，文件字节不变。移除测试文件后复验默认目录及保留 Guardian 时的两次卸载接回，回执为 `uplan-143f495f11274ea4a9022b574eecaadd` 和 `uplan-a9e554682d6844af90f295a342d95ad0`。卸载中的晚到事务、空目录替换和台账原地修改均被拦截。最后清空六步成功，回执为 `uplan-6a9cf90e073a48fdaf62a230678a3cf2`。宿主服务主进程未变。
- Ubuntu LinuxUser 运行[个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，独立 XDG 目录，关闭 Guardian。仅首次安装指定自定义目录，后续卸载进程没有该变量。只读查询确认目录已登记，文件存在时清空退出 66，服务仍在运行。移除合成文件后保留卸载四步成功，回执为 `uplan-8983500822ac461690a746abec867cde`。保留重装、明确清空、独立密钥与书签加密恢复通过，清空回执为 `uplan-1d01c786ee1c434d824c12dd5e9a2058`，共六次 PAM 核验。
- Windows 11 Home 虚拟机 WindowsSystem 安装 ID 为 `rki-6c489225535c31e6072f751ba3c4e5db`，本地回环 HTTP，关闭 Guardian。[验收脚本](../../Tests/Deployment/WindowsDeploymentRootAcceptance.ps1) 使用 `-ExpectedInstallationId`、`-Bundle` 和 `-ConfirmMachineChanges`。仅临时设置测试服务的 Environment，恢复默认并重启后再写入旧目录。预检退出 66，正式卸载器在停服前拒绝清空，Core 1164 和 Helper 8304 未变。保留卸载回执 `uplan-71964027bbdb4fb9997b224fd3ef5e05`，四步成功。重新安装同包后安装 ID 和文件摘要不变，旧目录仍阻止清空。仅移除合成目录后预检返回 0，清空五步成功，回执 `uplan-f1455e53ee604c08b766f8597932a586`。已复核程序、数据、服务和进程无残留，清理本轮暂存目录。
- WindowsUser 仍需非管理员桌面和 UAC，本轮未实测。个人版核验范围为存储保护，不涉及启用系统版部署功能。

宿主 LinuxSystem 在隔离测试结束后从 229 原位升级，保留安装身份、实例及签名秘密。只读查询确认主机迁移为 39，`application_deployment_roots` 是普通表，当前默认配置下有零条自定义记录。运行中的进程指向 230 版。健康检查、定时器、独立服务、清空预检和 [28 项登录态检查](../../Tests/Deployment/linux_system_authenticated.py) 通过。Nginx、Docker 和 Squid 的 PID 分别保持 1420、1831、1687。没有在宿主上清空数据。

[存储回归](../../Tests/Server/RelaxKonOS.Server.Tests/HostStorageChecks.cs) 覆盖切换目录、同一路径重复登记、同级与嵌套目录、缺失目录、空目录身份变更、非法路径、视图替换和冷启动。Linux 首轮别名测试过早删除模拟安装链接，随后清理非空临时目录失败。修正测试清理顺序后复跑通过，包括外部符号链接指回平台内目录和登记路径中间层被替换为链接。[Windows PowerShell 测试](../../Tests/Deployment/windows_purge_checks.py) 通过。升级前已从配置撤掉且从未登记的旧目录无法自动发现。未验证对抗有权限直接篡改或删除数据库记录的管理员。

本机 `artifacts` 下的复核文件如下。

| 文件 | SHA-256 |
| --- | --- |
| guardian230.log | `6ccfe86b3a6bc3f683f6b324360d2910f2961325860d67bb1f580d14c740bc41` |
| user230.log | `447d1d29fb0e0b8c54e53dcd467f0f27a32ba6a521e604238fc19165f8a56671` |
| upgrade230.log | `6513cc64c2a3af016ab10525adc49fd3c4cfe9bc6e5c58148b786862ccedbacd` |
| auth230.log | `7b4c4abf988be48b8addc3daed0dab10121d9fca1d0e868e384477a9bbf1b37a` |
| purge230b.log | `7519b179eab1ced632da6733bae4c26bbce0d3d0dd1b8a5c47fe5400d01091bc` |
| cli230b.log | `8ef95fda0af294708b77ca68f26de14c03fabae2000df063b61573e44532555b` |
| check230b--host-storage-only.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| check230b--p5-uninstall-only.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| check230b--purge-ledger-cli-only.log | `64bd0b822f9698ab0e9f9510ff0f090308e5103100a2ef8ada75da60b994eb24` |

## 231 版 Linux 系统版 Nginx 静态 HTTPS 主备证书切换

Linux x64 `0.3.0-dev.stateless231` 的 Server 压缩包 SHA-256 为 `5370918cc5a543e78065e9ccb9f72c6f7b6508d75262c6b54894a849983a448c`。改动涉及共享站点协议、Core、Helper 及两端客户端，使用完整 Server 发布包。原生站点测试运行在 Ubuntu 26.04 上的私有 systemd 启动环境，采用独立网络、非 root Core、PAM 登录、Helper 套接字和实际 Nginx。宿主的 Nginx 未接入测试证书。

- [启动脚本](../../Tests/Server/run-squid-systemd-linux.sh) 的 `nginx certificate` 场景由 [在线检查](../../Tests/Server/squid-systemd-live.py) 驱动。首次运行替换未启用的私钥后得到 403，原断言预期 409。证书字段引用绑定两组材料的身份。改为同时核对 403、原操作编号和 `rejected`，避免把缺少提权当作通过。复跑验证未授权、重复证书、域名不匹配、错误字段和篡改请求均未写入。主备双向切换只改两条路径，文件权限仍为 0640，所有证书及私钥的 inode 和摘要不变。每次核对两个端口、三个域名的新握手、叶证书和响应正文，并复查同编号回执。
- [桌面测试](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/NativeSiteHandoffChecks.cs) 使用正式客户端能力接口及测试权限提供器。[跨端驱动](../../Tests/Server/drive_nginx_handoff.py) 通过 SSH 连接私有实例的 Unix 套接字。桌面切换至备用证书 `d27f144b-5fc9-4746-9e1a-0d845412f2a4`，接着切换至 18085 端口 `9614613c-1569-46d6-a3d4-beff1189a688`。Android API 36 只读模拟器用独立包名登录，读取这两份回执，在 Compose 界面确认切回主证书、再切回 18084。交接后旧控制端可读两份回执，没有证书选择和编辑权限，提交两份尚未过期的评审和发起新评审均返回 403。注销后原能力失效。三个检查点均独立复核配置字节、主进程及六组 SNI 路由。未覆盖实体手机触控或桌面窗口点击。
- 在线切至备用证书的回执为 `75234514-40d8-497e-a008-1d1c295f82da`，切回主证书为 `70c1be36-1478-4605-ab94-a1a2c65d6011`。分别在候选配置生效、补偿恢复后强停 Helper。重启后核对加密未决记录、六组实际流量及回执。操作 `c713ce5a-3e67-462b-9648-eb48851f4344` 确认候选配置，`0c7f8d3f-3f48-4054-88e9-baa319275520` 确认原配置。核对未重发操作。被阻止的新请求单独保存冲突回执。错误的方向、操作号、证据缺失或错误流量均无法结案。
- 停服切换至备用证书时强停 Helper，按 `13b3a764-fbc1-403e-9ee7-6bd0d4c8a8cd` 核对候选磁盘配置，再切回主证书。Nginx 保持停止，重载和探测均无成功声明。另一次中断后以同内容同权限的新文件替换目标，核对被拒绝，原操作仍未决。
- 宿主 LinuxSystem 无原生发布策略。使用 [系统版脚本](../../Tests/Deployment/linux_system_stateless_acceptance.sh) 的 `--upgrade-only` 从 230 升至 231。身份、实例和签名材料保持，Core、Helper、Guardian 和代理到期服务运行。Nginx、Docker、Squid 升级前后的主进程号分别为 1420、1831、1687。PAM 登录后 28 项检查通过，覆盖原生只读、三条旧站点接口、控制权变更、刷新和注销。未在宿主的现有 Nginx 上写入配置。补充站点响应必须显式返回 `certificate: null` 的检查后，28 项复跑通过。
- LinuxUser 通过[个人版脚本](../../Tests/Deployment/linux_user_authenticated.py)的四轮登录检查。实例读取、发现、站点读取、证书评审、提交、回执和受管记录均返回 403 与 `privileged-feature-unavailable`。临时个人版目录关闭 Guardian，保留卸载回执为 `uplan-fb05b34496bc4e1c8d432ec01886e954`，重装身份保持。清空卸载回执为 `uplan-95112451ad1a46289486de78ec941cd7`，重装身份变化。外部密钥与加密书签恢复、旧会话失效和原生 Git 重新打开均通过。
- Windows 11 Home 虚拟机安装 Windows x64 同版系统包，SHA-256 为 `cc6a988d38b8c97b76424d69711ac12a55a8ae1e55928028d2ab5960ef3d4496`。安装号 `rki-1ec5cb791ea5d0fe28fc81165a365c56`。[普通账户检查](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 使用 `-CheckNativeWebServer`，未开启 `-ExerciseManagement`。匿名访问返回 401。登录后清单读取及重新发现均为 `unavailable`，来源问题为 `nginx.inventory_unavailable`，设置了 `no-store`。按引用查询实例或站点均返回 503，路径参数返回 400，旧站点的 GET、POST 和 DELETE 均返回 404。此项只验证服务无法观察时的报告，Windows 原生站点读取和写入仍未通过。同一普通账户评审 SMB 创建后提权被拒绝，无共享或回执残留。测试账户与配置文件已移除。卸载 `uplan-660bfd702b39414a94323dc557fa27fd` 六步均完成，复核程序、数据与服务均不存在，已清理临时包。
- WindowsUser 未复验。仅支持 LinuxSystem 指定布局及预授权证书，未验外部监听、任意证书部署或受管发布的持久回执。WindowsUser 的整机复验仍等非管理员桌面确认 UAC。

本机服务端和桌面 `--nginx-native-only` 回归通过，Android `NativeNginxHttpTest` 六项通过。下表给出本机 `artifacts` 中的日志摘要。

| 文件 | SHA-256 |
| --- | --- |
| native231.log | `896c8f38519dc2a2140c269fe3e973cdc5d114a85444d912e0a0e123988e2dca` |
| desktop231.log | `0f1b5b990c9b75b45cce8ab9e1f122982f61720448192cf50bcfa8f4729b27b3` |
| apk231.log | `110279acb37ef57010b7977b5fca74185149d05050bd4c8fb8c59ad84a9d65e6` |
| tls231-1.log | `76acb4e33215f8a9aaf01944a45402a52e3218ad7e1f27a199f676bd2e0c5606` |
| tls231-2.log | `33b7fe0dd26023f421963c7ecc6f0dc3b824a23d73ac65e3fed19dfa6c34f6ba` |
| tls231-3.log | `eeccf92876cdce61d09b77dda632e739f2bd426ad3cb5d03fcc2f6de21cb2074` |
| cross231-1.log | `81db916880f3b451316f8bf2250811e6747b6b08240bee3964440971642b65c7` |
| upgrade231.log | `3003f18a80e16eccf7d03b06ea9e10c560a1f970791170b9faa8d11b2bf32340` |
| auth231.log | `7b4c4abf988be48b8addc3daed0dab10121d9fca1d0e868e384477a9bbf1b37a` |
| user231.log | `588802a3889835f83a5c1709cd2ad9bcaa55b362bfac40d0f9baa3cb15818625` |
| auth231b.log | `7b4c4abf988be48b8addc3daed0dab10121d9fca1d0e868e384477a9bbf1b37a` |
| win231.log | `f697ea208f172825b6ae7d5a51fea9264d86f9a720d766f08d2de1d9533d651c` |

## 232 版 Windows 系统版原生站点读取和独立 Nginx 保留

231 版 Windows 系统服务对不同执行身份的观察选择了 Helper，Core 实际只向 Linux Helper 请求实例。232 版修改 Core、Helper 和共用进程证据代码，两个系统的复验均使用完整 Server 包。

| 压缩包 | SHA-256 |
| --- | --- |
| Windows x64 `0.3.0-dev.stateless232` | `74012a39c04ccf2b2c0a5fb5e5c7c797d52a328c610542774d8c4189f13a6764` |
| Linux x64 `0.3.0-dev.stateless232` | `9cb7e52bee9df40444de6736567724f22406fb9b20bc1d7d0faf210101da5362` |
| Windows 独立 Nginx 1.30.6 | `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e` |

### WindowsSystem

Windows 11 Home 虚拟机，从没有预装服务、Nginx 和普通共享的环境开始。安装仅监听回环地址的系统版。使用[临时账户驱动](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)的 `-NativeNginxArchive` 参数调用[原生站点检查](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)。从核验后的归档中仅提取 `nginx.exe`，由本机管理员生成两站点配置，使用独立的 `C:\nginx`、回环端口、PID 和工作目录。普通测试账户通过实际 API 登录，未注册站点、未授予管理员权限。

- 空机清单完整且为空，未知引用返回 404，拒绝路径查询，旧站点 GET、POST、DELETE 均返回 404。启动独立主进程后，从当前配置读出两个站点和嵌套 include 的域名。根目录值和证书选择隐藏，写入动作均未开放。
- 改写域名后，实例引用不变，修订变化。重载前观察到新域名，旧域名仍提供目标响应。由测试进程重载后，新旧域名响应交换，主进程不变。错误 PID 使清单不可用，旧站点引用返回 503。越界 include 保留可证实的站点，撤下修订号。启动同一程序的第二个未识别主进程后，原有两站点仍可读，观察降为部分覆盖且无修订号。第二个主进程退出后恢复。
- 退出独立进程后，没有启动依据的外部目录报告不可用。随后只注册停用的直连 SCM 定义，未启动 Windows 服务。观察到停服状态和两个站点的磁盘配置，旧运行引用失效。已移除该临时服务定义。此项未验证运行中的 SCM 托管实例或受管组件启动。
- 另用 `-ConfirmNativePurgeAndReinstall -BundlePath <解包目录>` 测试平台清空与独立进程。初始安装号 `rki-69281071b0891d8de0deda7650a6c70f`，清空回执 `uplan-264455a8a6d7469bab3614b5cf290db1` 六步完成。清空后、重装后分别核对 Nginx 主进程 7540、目录 ACL、五份文件摘要和两个域名的 HTTP 正文。两个检查点均保持一致，未持续采样每个请求。新安装 `rki-1344a6167462e236e38c0a2678607c08` 拒绝旧会话，新登录重新发现两个站点，旧实例引用返回 404。
- 重装后又完整复跑不清空的检查和普通账户 SMB 拒绝提权检查。最终清空回执 `uplan-d9067df4fcf243189661d0844785c41d` 六步完成，核对程序、数据、服务、Nginx、测试账户及配置文件均已移除。清理了虚拟机验收目录。
- 初次启动缺少临时目录，已补齐并先执行 `nginx -t`。原夹具把整站 include 当成字段 include，现以独立域名文件验证字段来源。脱敏断言改为精确匹配配置文件名，避免将来源标识 `nginx.config` 误判为 `nginx.conf`。最终两轮测试脚本摘要与本地文件一致。

### 其他验证与未验范围

- Ubuntu 26.04 私有 systemd 环境的 [Nginx 证书场景](../../Tests/Server/squid-systemd-live.py)通过。在线候选、补偿后原配置和停服候选的中断核对编号分别为 `4d2bccb5-bdf8-4d2b-8a17-957de2ba4f9b`、`b858fbe3-c931-4026-a825-93aaa758efcb`、`ad25c3fc-38ad-43d1-9772-10e095b58f35`。原宿主独立服务 PID 保持，宿主系统版仍为 231。
- 本机服务端 `--nginx-native-only`、`--nginx-ntfs-validation-only`、`--nginx-windows-reload-only` 通过。后两项使用固定摘要的归档与隔离临时目录。Windows 系统版通过实际 API 验证的是只读能力。Windows 系统版原生写入、外部监听、任意证书部署和受管发布持久回执仍未验。WindowsUser 等待交互式 UAC，LinuxUser 未在 232 版重测。

本机 `artifacts` 的复核日志如下。

| 文件 | SHA-256 |
| --- | --- |
| win232.log | `ee2008081241d78c079afd903bdda9d4cd4fd0bd49d2b0e027ed993475117033` |
| tls232-1.log | `aa2c81e98b32dff1dd16b9a1ba7d5e122e7a05122805dc7fb5f51a80f5b4c706` |
| 232-nginx-native-only.log | `896c8f38519dc2a2140c269fe3e973cdc5d114a85444d912e0a0e123988e2dca` |
| 232-nginx-ntfs-validation-only.log | `58ec64615a0ae60fbf0982bd0f5ee24a5b0ff074ad16de9a79eb0fa50323f536` |
| 232-nginx-windows-reload-only.log | `8202944ff2fd02b736da9d38e0ca5ad31778a7b31927483dd313dc05cc00b29c` |

## 233 版 Nginx 受管发布回执和写入中断核对

实现提交 `07f7cd2b3`。Linux x64 `0.3.0-dev.stateless233` Server 包 SHA-256 为 `f1a3d61d32d3f07aac772638a9ed9e675973ae099ebf058eb5407300094e871d`。协议、Core 路由与共享 Web Server 操作台账均有变化，使用完整 Server 包。

### LinuxSystem

- Ubuntu 26.04 的[独立 systemd 启动环境](../../Tests/Server/run-squid-systemd-linux.sh)使用 `nginx publication` 场景。[检查程序](../../Tests/Server/squid-systemd-live.py)通过非 root Core、PAM、Helper 及真实 Nginx 验证。控制端交接后旧会话只能读取，篡改操作号返回 409，缺失操作号返回 400，拒绝发生在台账受理前。创建成功后核对 HTTP 正文和完整时间，通用任务接口查不到发布编号。Core 与 Helper 重启并重新登录后，原回执和列表与重启前相同。
- 修改受管文件后无法取得写入修订。恢复原文件后，测试在操作台账首次出现该编号的 `inProgress` 时对隔离 Core 发送 SIGKILL，客户端未收到响应。重新启动后该编号为 `unconfirmed`，发布记录及配置字节未变。预览和旧提交被拒绝。未明确确认返回 400，过期修订返回 409。按本次读取的修订确认后该编号为 `acknowledged`，不计入成功。下一次更新和撤回各自取得 `committed` 回执，内容目录保留。此轮只覆盖写入前的中断，未模拟主机断电、已落盘但未写元数据或已重载但未落回执。
- [系统版升级](../../Tests/Deployment/linux_system_stateless_acceptance.sh)以 `--upgrade-only` 从 231 升至 233，身份、实例和签名材料保持，健康、定时器、独立服务及清空预检通过。宿主未卸载。[登录检查](../../Tests/Deployment/linux_system_authenticated.py)三次独立 PAM 登录通过权限交接、Docker 交接和主检查，包括不存在的回执与确认入口、额外查询参数、三条旧站点路由拒绝及注销撤权。未在宿主 Nginx 上触发中断。

### LinuxUser

[个人版](../../Tests/Deployment/linux_user_authenticated.py)四轮检查均拒绝九项 Nginx 请求，包括发布回执读取和确认。保留卸载 `uplan-ebae4e9a9d1e4e029f4b8d5d091546d8` 后重装保留身份与状态。清空卸载 `uplan-2b319f4ea631463194a130be23cd70e7` 后使用新身份，独立数据保留。六次 PAM 核对通过。

### 客户端和未验范围

本机服务端 `--nginx-native-only` 验证回执主体与实例隔离、重启、重复提交拒绝、未决阻止清空和矛盾台账拒绝。桌面端 `--websites-only` 通过，包括拒绝不回查、丢失撤回响应后核对同编号与最新列表。Android 三组共 18 项单测通过，设备测试编译成功。双端连接 LinuxSystem 的验收见下节。WindowsSystem 与 WindowsUser 此轮未测，个人版仍需非管理员桌面 UAC。

本机 `artifacts` 复核文件如下。

| 日志 | SHA-256 |
| --- | --- |
| tls233-1.log | `90e1b3a14a1f0dad581570676f76317375bc42451172ef48c1ffbe0fe3653c47` |
| upgrade233.log | `6553073bc4fc334c63a0b99bcf862b94ee77ac90abd580ba17042fca66fd3dd8` |
| auth233.log | `bdfc9bedc6a5e5355bb248f90b27119d8cbb30792dc83a4f5ce8c2a6a4b0c63c` |
| user233.log | `80fbcb4ae0c1bf983ff5ce8477688e94b10e5f12ade696ea0ef3c9b19f38b086` |
| native233.log | `896c8f38519dc2a2140c269fe3e973cdc5d114a85444d912e0a0e123988e2dca` |
| desktop233.log | `939370f0ee538626f6f0c3ac01fa609e1a976816e683510c9ad16a0ab3f22329` |
| android233.log | `0bfbfb475f612c9f74b6d2e4e3525eec1d3e85ce4639101ed914c2e5919effdd` |

### 233 版客户端交接复验

两次使用上述 Linux 包在 Ubuntu 独立 systemd 环境启动，分别执行 `nginx publication-clients` 和 `nginx clients`。测试目录仅允许 SSH 操作账户访问。[本地驱动](../../Tests/Server/drive_nginx_handoff.py)连接[私有套接字](../../Tests/Server/nginx_client_handoff.py)。桌面和 Android 通过不同的 PAM 登录访问同一临时账号。两次验收前后宿主原服务 PID 不变。

| 场景 | 桌面端发起 | Android 接管 | 原会话及服务端核实 |
| --- | --- | --- | --- |
| 受管站点 | [桌面能力接口](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/NativeSiteHandoffChecks.cs)以 `--nginx-live-publication` 评审和创建 `handoff`，回执 `f0f7ac92-8f65-4ebe-8c47-0867e43c014c` | [Android 设备测试](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/websites/NativeNginxHandoffTest.kt)核对创建回执与站点时间，按原修订评审撤回，回执 `c1db15c3-3b20-49ed-bd7e-a64cae8cd05e`，本地待办已清除 | 桌面读到两份回执和空清单，评审被拒，注销后原能力失效。独立检查创建时的文件、HTTP 200 和随机正文。撤回后再次核对无站点配置、18085 端口关闭、内容保留 |
| 原生 TLS | `--nginx-live-handoff` 切换证书 `0823b09e-bcf6-4842-8bbb-2efac5f991f5`，切换端口 `850d812d-5363-41ae-a780-4c7d0b5accaa` | 查询桌面两份回执，在 Compose 界面确认切回原证书和端口 | 桌面仍可读，旧确认和新评审均无权写入。三个阶段各检查相同主进程、精确配置字节及六组 TLS 路由 |

使用只读 API 36 模拟器与独立包名 `app.relaxkonos.mobile.statelesscheck`。受管场景调用生产仓库和 HTTP 客户端，桌面使用测试权限提供器。未覆盖实体 Android、受管发布的完整界面点击、交互式提权或异机账号迁移。本轮结束已关闭模拟器。

| 本机文件 | SHA-256 |
| --- | --- |
| cross233-1.log | `6343adf503975decd1bbd3933eaef7baa3f457145b74aed80511ddcf7cbea467` |
| nativecross233-1.log | `b0e822d15b125c47ec59d68e8141d59ec50090dae18123c6f77c094bb1a3e06c` |
| desktopH233.log | `939370f0ee538626f6f0c3ac01fa609e1a976816e683510c9ad16a0ab3f22329` |
| apk233.log | `c835a2500f942c19a3db0d6a9211360abf69333d5596e838f67b696c2f557806` |
| app-debug.apk | `4ae80c9e13e23e96547e7d32017780ee1d3bdf07d61e9cf338dc6493d059397a` |
| app-debug-androidTest.apk | `c2a0151fc10fee202bbcf68af9d2648ede59cacaf8a156fb4127fc663d6e89ff` |

## 234 版 Windows 系统版 FRPC 服务授权

Windows 11 Home 隔离虚拟机使用 Windows x64 `0.3.0-dev.stateless234`，Server 包 SHA-256 为 `4934219244af0617a9def860735958d12011b4600c92569a494b56b64431d1f4`。改动位于 Core 注册的 FRPC 管理路由，虚拟机原先没有安装平台服务。完整安装后回环健康检查通过，安装编号 `rki-a112da9523a865e69a1e2005019af5b5`。实现提交 `535dba07f`。

### WindowsSystem 通过项

- [测试驱动](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)使用 `-ExerciseFrpcAccess -ExpectedInstallationId <本次安装编号> -ConfirmMachineChanges` 独立场景。正式 Windows 登录创建控制会话。未按服务、请求、权限和到期时间提权时拒绝授权。Windows 拒绝独立发布权限。绑定权限申请不能换成读取权限或其他服务。以同一请求再次提交返回原代次。缺失服务返回 `frpc.instanceUnavailable`，清单没有虚构实例。按原代次提权后撤销访问，清单恢复完整且为空，原请求重放返回 409。新控制端登录后，旧会话可读，授予和撤销均返回 403。
- 首次授权代次 `21e07242-5ce6-4365-87e5-1703056a49e4`，退出时配置文件仍在使用，测试因清理失败退出。核实该配置文件的 SID、路径、创建时间、卸载状态及账号已移除后单独清理。测试增加最多 15 秒等待，保留原目录与身份检查。复验授权代次 `9979f65b-8f9e-4609-a0f8-3f5c26246327`，账号和配置文件自动清理通过。
- 清空回执 `uplan-352f854ffebd422e9b246de551902164` 完成六步。验证程序和数据根目录、平台服务、测试账号及配置文件均不存在。本轮临时工作目录已移除。本机 `--frpc-lifecycle-only` 通过，含服务归属与权限矩阵、状态、绑定竞态、事务补偿和回执重查。

### 未通过及未测项

[独立服务驱动](../../Tests/Deployment/IndependentServices.Acceptance/README.md)通过生产 Helper 请求 `setup-frp`，安装返回 `ManagedRuntime/Frpc/Install: InternalError`。Windows x64 FRP v0.71.0 归档与官方发布页 SHA-256 一致，值为 `9e5062e3e5cf07e67144a3a4acf175ef6a2486f3605dd6cf288bae34ab39819f`。虚拟机 Defender 在 2026-12-27 06:31:38 UTC 和 06:31:41 UTC 对安装临时目录中的 `frps.exe` 记录事件 1116 和 1117，检测名称为 `Trojan:Win32/Kepavll!rfn`，处置事件错误码为 0。未判定是否误报。停止使用该包，未调整防护策略，已移除本机和虚拟机测试副本。未注册 FRP 服务，未发现 FRP 进程或对应监听。

WindowsSystem 的运行中 SCM 服务、进程与 ACL 核实、真实配置读取、实际绑定和隧道流量均未通过实机验收。WindowsUser、LinuxSystem 和 LinuxUser 未在本版重测。WindowsUser 仍需在非管理员桌面确认 UAC。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| frpc234.log | `5dc18251c470c395b0283e243136987d67a73d721b248d36873320173117b0c1` |
| frp-access234-1.log | `26c44c4c0edb90365918b7fe1472291d67d71fdb312296e2cfc0533b158108b8` |
| frp-access234-2.log | `35cdbbaf88577b7aa8634a3bbb809093272cdf8fc0a19bb7c614d1fb3b8bfb4e` |
| purge234.log | `8edc1f9a6ef55681d6fde23fdbaca140daf6a8ae2c2c003bfaef0ba3d305a5a0` |

## 235 版 · 隧道发布回执与卸载保留（2026-12-27）

生产提交 `01ead3460`。变更涉及 Core 的模块停用检查、维护命令和清空计划，使用完整 Server 包。Linux x64 SHA-256 为 `c3c1419bf19eddbb20817d65ade8442706b9adde561eaf9f1b430a4ca875e9bb`，Windows x64 为 `3afb2b634b8a63233f24e37f85c314862f3037d6cf3fabe1a21de5e85233dfed`。Windows 与 Linux 并发构建曾因共享还原目录丢失 linux-x64 目标，改为分开打包。两端均未安装 FRP 可执行文件。

| 环境 | 实际操作与结果 |
| --- | --- |
| Ubuntu LinuxSystem | 233 升至 235，安装身份与密钥保持。定时器、独立服务、清空预检、PAM 登录、八条恢复路由、工作区权限、Docker 交接、Nginx 回执和三条已下线路由通过。未在现役系统上清空。 |
| 同机隔离 systemd LinuxSystem | [检查脚本](../../Tests/Deployment/linux_system_guardian_live.py)在真实表插入无关联凭据，清空被拒。另插入已过期的 Pending 发布，显式移除 FRP 与清空均返回 66，Core 与 Guardian 进程不变。把测试行改为 Restored 后独立清空预检返回 0。保留 Guardian 卸载和清空分别完成 4、5 步，最终清空 `uplan-a23f07251dbf42dd8b9103e182146c54` 完成 6 步。宿主现役服务 PID 未变。 |
| Ubuntu LinuxUser | [个人版](../../Tests/Deployment/linux_user_stateless_acceptance.sh)无 Guardian，6 次 PAM 验证。孤立凭据阻止清空。保留卸载 `uplan-0a5d25b921fb4889885d2f4eabfa8736` 后重装，移除书签后恢复文件仍独立阻止清空，文件和 Server PID 未变。移除测试文件后清空 `uplan-f950cbfaf7b54e5ea2b9b7b02268c67a` 完成 5 步，重装获得新身份。 |
| Windows 11 Home WindowsSystem | [系统版](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)使用 `-ExerciseBusinessDataRetention`。保留卸载 `uplan-4c206507246f43298733ecf0e33918f5` 后身份不变。清除书签和订阅测试行后，单条凭据与单份 FRPC 恢复文件分别阻止清空。移除样本后清空 `uplan-ba4ccf43e2504b3abd0dc6d82b37cf9e`。保留 Guardian 的两条路径均能重接，最终清空 `uplan-152f737d72d74ab0adbf146dfe41b881` 完成 6 步。已确认无平台服务、程序和数据根，测试包已清理。 |
| WindowsUser | 本机临时目录的发布命令与模拟协调器通过。非管理员桌面和专属 Helper 的 UAC 整机复验待办。 |

以上是卸载保护测试。凭据和恢复文件使用合成内容，未以此证明解密、实际发布或 FRP 流量。LinuxUser 不开放隧道管理。Windows 的真实 FRP 安装仍受 234 版所记问题阻断。四表全部缺失按未启用处理，无法据此排除整组被外部删除。Windows 本机首次测试受前序模拟启动标记干扰，隔离后在 Pending 前后分别验证预检通过，确认状态变化生效。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| purge235.log | `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f` |
| managed-component-cleanup-235.log | `57fa308cf0bdbd0a2a252062d54bfde4639748079371e896958550b4f32b2aa4` |
| host-storage-235.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| frpc-lifecycle-235.log | `5dc18251c470c395b0283e243136987d67a73d721b248d36873320173117b0c1` |
| windows-purge235.log | `5036418d7c9aae26cbf0c128efef0254f5d6619ed6c627bc7c888b5a3eb3fda7` |
| upgrade235.log | `f20c348090bc68b447864cf8af40bd5caf314fc1c562626d5e65ca26c0efcd88` |
| auth235.log | `bdfc9bedc6a5e5355bb248f90b27119d8cbb30792dc83a4f5ce8c2a6a4b0c63c` |
| guardian235.log | `54a9d0cc1d56458c898dd472561d2da6d583b4082857b9c65a65adb6db0c8fc7` |
| user235.log | `ad0115ef451d053aab60417bc0be8d88610492a1eb8f91f94896b3eb672cce56` |
| winsystem235.log | `2943035ac967f28018fab8377e596b50d19fde7e9f234497b994828577fb774c` |

## 236 版 · 隧道凭据与控制权交接（2026-12-27）

Ubuntu LinuxSystem 从 235 升级。Core 的 Tunnels 路由、会话复核与共享存储服务均变更，使用完整 linux-x64 Server，SHA-256 为 `0ab0aba2afff2a0e335212df030c8768cad13422d395797cd6cb9acb154bc321`。生产提交为 `49c067561` 和 `41bc60a29`。

- [系统版认证脚本](../../Tests/Deployment/linux_system_authenticated.py)以版本、账号和 `--tunnel-roles` 运行，密码从标准输入接收。仅用于清空预检通过且没有配置的测试主机。PAM 登录后创建回环草稿，设置随机 Token。通过实际维护程序核对清空预检依次为 0、66、66，分别对应初始、仅配置、配置加凭据。仅通过 API 删除该测试配置，预检恢复到 0。
- 第二次登录接管控制权。原会话和刷新后的会话仍看到已配置标志，列表与草稿均不含测试值，单项读取、修改凭据和 FRPS 编辑器返回 403。注销后列表读取被拒。新控制端两种读取均保留原值。列表与 FRPS 状态响应含 no-store。恢复路由、工作区、Docker、Nginx 交接回归通过。
- 本机配置测试在轮换、删除和更换认证方式时强制审计失败，重新读取均保留原配置和原凭据。已配置 FRPS 的 Token 与面板密码隔离由本机夹具验证。实机只读了未配置的 FRPS 状态，未启动 FRP 或外发流量。两种 Windows 模式、LinuxUser、实体移动设备均未在本版重测。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| upgrade236.log | `1bcee1478292b5a6572c5ef5106e06aee4c053806d43b47b8f07f56343095ec5` |
| tunnel236.log | `456203a3ac4c52c9013cf0074942a51114a0d76dec0b0a4d119afd294e846e13` |
| auth236.log | `bdfc9bedc6a5e5355bb248f90b27119d8cbb30792dc83a4f5ce8c2a6a4b0c63c` |
| configuration-values-236.log | `dcd0c8677f19239db7fe75b9e75a31ec37cf69f20f2eb00d3a1e21a3df0f40d1` |
| frps-236.log | `b49f70bdf1af1f630b4f4b517e9715f138de67b191893ccda39667b4f26c55ed` |
| frpc-lifecycle-236.log | `5dc18251c470c395b0283e243136987d67a73d721b248d36873320173117b0c1` |
| purge-ledger-cli-236.log | `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f` |

## 236 版 Server · 桌面与 Android 的隧道交接（2026-12-27）

使用上节 linux-x64 包。桌面提交 `c90736654`、`a54fc443f`、`076a0afbc`，Android 提交 `4c90fff1a`。Windows 桌面和 Android 36 只读模拟器访问同一临时 Ubuntu LinuxSystem，使用独立 PAM 账号和两次登录。未操作实体手机。LinuxUser 不支持特权隧道，WindowsSystem 和 WindowsUser 未在本轮验证为服务端。

1. 在隔离宿主用 [systemd 脚本](../../Tests/Server/run-squid-systemd-linux.sh) 的 `tunnels` 模式启动，第四个参数为 SSH 操作员持有的空目录 `/var/tmp/rk-nginx-clients.<随机串>`，权限 0700。沿用 Nginx 用例的单目标私有套接字，主机无额外对外监听。运行[交接驱动](../../Tests/Server/drive_nginx_handoff.py)的 `exercise(..., tunnels=True)`。登录材料仅经受限文件、标准输入和本机回环发送。
2. [桌面驱动](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/TunnelHandoffChecks.cs)使用真实认证处理器、HTTP 客户端和应用能力接口，测试权限提供器可撤回管理权。创建草稿 `ae216218-9f66-4b81-9720-8509bac87c4c`，端口 18085，修订 1。确认只读委托无 Token，单项编辑被拒。
3. [Android 用例](../../Client/RelaxKonOS.Client.Android/docs/features/Tunnels.md#跨端验收)重新登录、改端口为 18084，旧修订不能用于编辑，轮换 Token 并回读成功。原桌面端看到修订 2，列表不含凭据，单项读取 403。隔离系统三次独立检查主表、密文变化和成功审计数 1、2、2。宿主五项服务 PID 未变。
4. 本轮只验证配置交接。未执行 FRP 安装、发布、服务重启或网络流量验证。首次运行时桌面驱动遗漏生产认证处理器，在客户端阶段失败。接入后在新的临时系统复验通过。Android 初次界面用例缺少 Compose 容器，补齐后复验编辑显示最新值、暂停后清除。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| desk238.log | `13116c5e1b8b45ef43bb4e643c75dc64b5f9375f6b481c45262d61058a4db138` |
| apk238.log | `6720428b6cdb22d6ee8dfbdd8400b11af5189bf1036e4006c3b0a97cf2f57d22` |
| android-ui238.log | `64ea6c09fc6034b80e89f54e7f67beb6d37b5a3829587d614e66fa287d6506e8` |
| tunnelcross236-1.log | `6e33fc5bd57f0b52895843b75e4f1ac13fb1929a0d9aa684377c1816644ff328` |
| tunnelcross236-2.log | `d82d3082c0bf0bde8e8c6652228d9a52b44528f1e40e7eac773d7487bfdb3d9d` |

## 236 版 Server · Android FRPS 专用编辑与审计复验（2026-12-27）

使用相同摘要的 Linux 系统版和新的临时系统，经 API 保存回环 FRPS 配置，确认磁盘文件不含测试 Token 和面板密码明文。桌面和 Android 再次完成 FRPC 草稿交接，配置号 `62ffe080-9766-4d05-820a-fe7162f45197`。原会话三次读取 FRPS 均看到两项凭据已设置，响应不含原值，访问编辑路由返回 403。数据库中成功的 `frps.token.read` 记录数按阶段为 0、1、1。Android 在控制端登录后通过专用接口读取，普通概览中两项均为空。宿主现役服务 PID 未变。

[Android 验证范围](../../Client/RelaxKonOS.Client.Android/docs/features/Tunnels.md#跨端验收)包括 68 项匹配 Tunnel 或 Frps 的单元测试和 3 项 Android 36 模拟器测试，均已通过。测试未安装 FRP，不覆盖 FRPS 启停、实际流量或 Windows 组件。Windows 两模式与 Linux 个人版未重测。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| apk239.log | `b4cafc91ed895b2c28e2dd82644302930fd8acc4872bd1f580f0f378b4b74e7b` |
| android-ui239.log | `3ee959d7a028a61416e3dc768aacf3076c8306cf44b95b14a13e4d2ea8e54634` |
| tunnelcross236-3.log | `67cbdef82cea723357ae06980706e92d6671d6d11e9905ec985ebba0da9c07f3` |

## 236 版 · WindowsSystem 隧道凭据与清空复验（2026-12-27）

Windows 11 Home 隔离虚拟机全新安装 win-x64 Server，SHA-256 为 `636de4004e5ff19ea7e256c14719fdcc5a1d23cd2ec0b1725856e80b7a05f9ca`。本轮涉及宿主路由和共享存储，部署完整包。[Windows 实机脚本](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)使用 `-ExerciseFrpcAccess`，要求安装 ID 匹配、只监听回环、没有普通共享或 FRP 服务。

- 临时系统账号取得授权代次 `394d3837-c379-4c67-a585-37a8af7855e8`，目标与权限变更被拒，缺失实例未被展示。撤销后旧请求重放被拒。
- 通过实际 API 创建配置 `8c005e77-5569-468e-9814-4bc2408122d8` 并写入随机 Token。交接后，原会话列表可见配置标记，凭据为空。单项读取、写入、FRPS 编辑读取以及实例授权和撤销均为 403。新控制端读到原值，核对名称与修订后删除测试配置。清空预检依次为 0、66、0，Server 进程未变。
- 临时账号和配置目录均已删除。清空回执 `uplan-f610d76469cd44daa8588f3a9577ed47` 六步通过，程序目录、数据根和平台服务均已移除。已清理暂存目录。
- 本次没有安装或执行 FRP 归档。Windows 运行中实例、真实绑定和流量仍未通过，原因见 234 版。WindowsUser 专属 Helper 的非管理员桌面验收仍待 UAC。Linux 两种模式的范围见上文。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| waccess236.log | `7e538a15d5534fd73a3315efe55f386f1f29d4f3821f1d71fb68087f852f257e` |
| wpurge236.log | `74b400c2b0d61e0a89b4a24d3f02cabcdd09a1bf42799d01c528742e6b330cc3` |

## 237 版 Linux 系统版入站代理补执行

生产修复 `1b9bde8dd` 同时进入 Core 和独立到期进程，按完整 Linux x64 系统包验证两者与正式 Helper 的协作。发行包 `0.3.0-dev.stateless237` 的 SHA-256 为 `a590dc540d38674c73a462448df0c422142305b4a554bd35b3917ce23995c247`。Ubuntu 宿主保留 236 版，仅私有 systemd 实例安装 237 版。

- Windows 本机运行 `dotnet run --project Tests/ProxyServer`，用可控时钟覆盖订阅或凭据在等待 Helper 期间到期、回滚和应用前拒绝、落盘后派发前撤回、两个独立状态实例竞争只应用一次，并复跑队列进程恢复。此处使用测试 Helper。Server.Tests 的 `--proxy-core-safety-only` 另通过 56 项归属、33 项驻留和 37 项作用域检查。
- 参照[65 版独立到期服务与真实 Helper](#65-版独立到期服务与真实-helper)发布并打包[测试程序](../../Tests/ManagedRuntimes/ProxyOfflineExpiryChecks.cs)，工具包 SHA-256 为 `1439643d2b1e328cc73cf60fe579fc150d40437421f1652e94d59ad6dc483a65`。使用同一固定摘要的 sing-box 1.14.3 和 [私有启动环境](../../Tests/Deployment/linux_system_expiry_boot.py)，只在无默认路由的回环网络内发送真实 VLESS/TLS 流量。
- Core 停止后，三份授权均可访问测试源。第一份到期时原连接关闭，过期重连失败，另两份仍可转发。Helper 记录仅增加一个受管修订，回执前后摘要一致匹配对应配置。Core 恢复后原进程、修订及回执未变。
- 随后停止 Core 和独立服务，给第二份授权设置短期限，删除可重建的到期索引，保留密文、授权头及密钥。跨过期限后运行时修订未变。只重启独立服务，核对非 root 身份、新 PID、补建索引、第二份旧连接关闭、新操作号及相邻配置摘要。两份过期授权被拒，第三份仍正常转发。第二次启动 Core 后未重复发布。原 Helper PID 始终不变。
- 宿主 Server、Guardian、Samba、Squid、Nginx、Docker 的主进程号未变，宿主受管 sing-box 未启动。两套调度器都离线时没有即时撤权保证。凭据由测试程序写入临时加密台账，未覆盖界面签发、跨机撤销、整机断电及 Windows 受管发布。

本地日志 SHA-256 分别为 `expiry241.log` 的 `0f7bff92a02354eb666da5ee26364a2de0776ea2a8016aa37f5276e2fe4804a1`、`proxy-core241.log` 的 `0f8ecc458e658f474c7d7b1f9a7abb6e19b168e36d98b609f89574902e7af28a` 和 `expiry237-live.log` 的 `aae59857dda64cc2d24d4d9ca91cd335996395ff25024de20994cebf6629541e`。

## 237 版 Windows 系统版入站代理到期发布

Windows 11 Home x64 隔离虚拟机，生产修复 `1b9bde8dd`。Core 与到期工作进程共用变更代码，验收还需要实际安装的 LocalService、服务 SID、专用管道、Helper 和 SCM 注册，使用完整 `0.3.0-dev.stateless237` 系统包，SHA-256 为 `de8341d4f23ee74b2b52414fd00facf69add3c62ced5e94bbf3013b8b3959978`。

1. 在干净的虚拟机解压发行包。以 Release、win-x64、自包含发布 [Windows 验收程序](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsManagedExpiry.cs)，将发布目录内容压成 `fixture.zip`。连同清单固定的 `sing-box.zip` 放在[验收脚本](../../Tests/Deployment/WindowsManagedExpiryAcceptance.ps1)同目录。以管理员身份执行该脚本，参数为 `-Bundle <包含 deployment 的发行目录> -FixtureSha256 <测试包摘要> -ConfirmMachineChanges`。脚本要求独立组件目录和平台目录均不存在，安装时关闭 Guardian，限制回环监听，按原安装身份卸载。
2. 最终测试包 SHA-256 为 `61556030b1acd87532ba6be24dc3c92e295e00794fc8ce55066da89c3fac7bcd`。sing-box 1.14.3 Windows amd64 归档 SHA-256 为 `d8b86ef58936dba9230ec6a57ffa4243933f3c14ef4809828b6c553440ed1518`。LocalService 测试服务用现有密钥环创建三份临时授权。测试程序预置受管修订 1 和原生配置，未复制到期索引。
3. 保持 Core 停止，只恢复到期工作进程。正式 Helper 通过专用管道处理第一次到期，完成 SCM 注册，修订 2 的操作号为 `0c154f7e-d29b-41b2-9dd4-702d93f2a0a7`。测试程序启动已注册实例，PID 6072。第二份授权到期触发运行中重载，修订 3 的操作号为 `469039fa-b90b-4e18-a7b1-0dee1737bf6c`，PID 4684。每次比对预期授权集合生成的前后摘要、磁盘配置、已加载身份及原提交回执。
4. Core 恢复健康后，第二次操作号、进程号、进程创建时间和修订均未变化，Helper 及到期进程保持原 PID。启动、运行中重载及 Core 接回后三次回环 TLS 握手均核对域名和测试证书摘要。已移除测试服务、临时授权、受管组件和系统版安装。首轮只验进程及回执，第二轮增加 TLS；两轮本地日志 `win237-verify.log`、`win237-tls.log` 的 SHA-256 分别为 `23bd89d5f8dd1d01f1d96642ea4efca68da474ed56d16ad5e21320a29116c8d0`、`b5bce2f62018c02742f6d42772098e720981283c77a829be6b5495b88cb3c8f1`。

本轮没有验证组件中心发布源下载、版本切换、Windows 按凭据实际转发、跨机撤销保护或 Windows 个人版。Linux 的授权流量证据见[补执行实测](#237-版-linux-系统版入站代理补执行)。

## 238 版 Linux 系统版入站代理登录与手动启停

`e42e48365` 在 Core 的入站代理队列执行手动启动与重启时核对受保护的发布配置。需要验证实际 Core、授权、原操作队列、独立进程和 Helper 的组合，使用完整 linux-x64 系统包 `0.3.0-dev.stateless238`，SHA-256 为 `12414182ff2cb19580efc3c59d40e6b10c80201f1cbeaede0465012272c28320`。Ubuntu 宿主保留原版，仅在两个新建的私有 systemd 实例内安装。两轮结束后宿主服务主进程号均未变化。

- [部署及到期场景](../../Tests/Deployment/linux_system_expiry_boot.py)按[237 版 Linux 流程](#237-版-linux-系统版入站代理补执行)复验两次独立到期及 Core 接回。测试工具包 SHA-256 为 `ef2b2098e283a9cb06fdb19412ad847aca1257914071ea3bd9121587ac94a542`。同目录另放 [HTTP 验收程序](../../Tests/Deployment/linux_system_authenticated.py)，由启动脚本复制到私有环境。后者验证已连接套接字属于本次 Core。一次性 PAM 口令仅在隔离实例的标准输入传递。
- 第一轮验证登录启停，第二轮加入控制权切换。未登录重启返回 401。第二轮原控制端停止的操作号为 `5ae3a69d-ca81-4771-b73d-79942413b9dd`，启动为 `a07a07eb-2f2a-4bbc-ab78-a52224dd6fe1`。同一账户以另一设备身份登录后，旧会话可以回查原操作，重启及有效凭据导出返回 403。刷新令牌后结果相同，注销后无法再读取该回执。
- 新控制端重启操作号为 `8d286149-3b41-48bd-996e-dd1896732b64`。三项操作均核对终态、服务运行情况和同键重试返回原编号。两份过期授权的导出在交接前及重启后均返回 400 和 `proxy_server.credential_unavailable`，有效授权可导出 VLESS URI 且响应携带 `Cache-Control: no-store`。重启后两份失效凭据仍不能访问私有源站，另一份可转发，原生配置修订与到期发布回执未变。
- 本机 [ProxyServer 回归](../../Tests/ProxyServer/Program.cs)另验摘要不匹配、发布记录缺失、最后一次状态查询跨过授权期限时拒绝派发。日志 SHA-256 为 `expiry245.log` 的 `eb92561aafe960e4ffcf348a2076f0ec2e2236b8571575b376f931a00f84f67c`、`expiry238-live.log` 的 `9e30a0b7e583b7a9aa5a56626cedb66dd05df410a0d49d2999ded346cd2fd397`、`expiry238-roles.log` 的 `92e83259c8b963f6b800e2570a972bd4601c3987c4c31de6569e34a9aa8bd5ab`。

本次使用真实 HTTP 登录及服务和合成授权，未覆盖两个实体终端、Windows 238 版或组件中心安装。

## 入站代理桌面传输复核

Windows 本机运行 `dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests --no-restore -- --proxy-only`。桌面生产 HTTP 处理器关闭自动重定向。[传输回归](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ProxyServerTransportChecks.cs)用测试处理器验证 307 跳转、其他地址返回的成功响应、导出期间主机变更均被拒绝。类型化路由、幂等键、SDK 读写和导出权限、会话取消及三语标签也通过。测试没有连接 238 版宿主或真实重定向站点。日志 `proxy-desktop247.log` 的 SHA-256 为 `15ef67912ce904641f92b7b6ab5765e2876b5df3caf8a5bb07235e32343ddab7`。

## 238 版入站代理跨端交接

复用[238 版 Linux 系统版安装及工具包](#238-版-linux-系统版入站代理登录与手动启停)。使用生产 Core、专用到期进程、Helper 和受管 sing-box。临时授权和初始修订由测试程序预置，服务端仍位于无默认路由的私有启动环境。宿主服务 PID 保持不变。

- 复验时把 [Unix 套接字转发脚本](../../Tests/Server/nginx_client_handoff.py) 放在私有启动脚本同目录。为 SSH 操作者创建仅该用户可访问的空目录 `/var/tmp/rk-nginx-clients.XXXXXXXX`，作为 `--managed-expiry` 场景最后一个附加参数。准备就绪后经 [SSH 驱动](../../Tests/Server/drive_nginx_handoff.py) 的 `exercise(..., proxy=True)` 运行 [Windows 桌面 SDK](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ProxyServerHandoffChecks.cs) 和 [Android 模拟器](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md#238-版跨端复验)。连接只在本地回环和私有套接字上转发。
- 首轮桌面成功重启，Android 已读到桌面回执但读取快照失败。修复客户端快照路径后在全新实例通过。桌面成功导出有效授权，两份过期授权均被拒。桌面重启操作号为 `388f55e3-2bd0-476e-9800-422c0935bb13`。Android 登录后确认桌面操作成功，检查三份授权后提交重启 `23c7b06e-9d1b-46fe-8de0-a30abbbe4a5a`。桌面读回该操作成功，尝试导出和重启均返回 403。此交接段 systemd 主进程号先后改变两次，拒绝旧控制端操作时保持不变。
- 随后继续运行登录、幂等启停、刷新与注销检查和真实 VLESS/TLS 流量验证。两份失效授权均不能访问测试源，另一份仍可转发。桌面使用 SDK 与传输客户端，未操作用户窗口。没有在此场景验证 Windows 服务端或个人版。

首轮 `proxycross238-2.log`、复验 `proxycross238-3.log`、桌面专项回归 `proxy-desktop248.log` 的 SHA-256 分别为 `4f3419e4ff43d7881b9ed08c00177d1913f5919f94cc921aa6f789ca16940567`、`b2fa07e68bc4db035366832e096780f79cf04582c84985f660bff7a342a1d0eb`、`5cc44ff00f60b4f4729a819c48b3d01471b657a3be75dd8c6e5b98442897c0b6`。

## 239 版 Squid 原生端口写入中断

使用 Ubuntu 26.04 私有 systemd 启动和独立回环网络。运行 [Squid 验收脚本](../../Tests/Server/run-squid-systemd-linux.sh) 的 `squid` 分支，加载 Linux 239 版发布包的 Core 和 Helper。脚本先确认 PAM 登录、服务停用时的写入、缺少探测授权时拒绝重载、在线重载后 200 和 403 流量、密钥缺失时拒绝返回成功。

[中断场景](../../Tests/Server/squid-systemd-live.py) 在主文件端口由 12345 变为 12347 后强停隔离 Helper。提交返回 503。待核对文件权限为 0600，未检出配置指令及文件名明文。Core 与 Helper 重启并重新登录后，原编号返回 `reconcile`，Squid 主进程号不变，12345 仍可连接，12347 未监听。再申请 12348 也返回 `reconcile`，待核对文件和主文件逐字节不变，前一次成功回执仍可查。宿主六项服务主进程号未变。

仅验证 LinuxSystem 进程中断和重启后的阻断，未模拟机器断电或自动恢复。Linux 包 SHA-256 为 `5c2fe96761f0ddb18860457e6028afe4d84c1dd7f8232167a56cd7124652169e`，本机 `artifacts/squid239.log` 为 `50ba51a05d3146b49bc068bb238b3e8cc3ce08ec0e888429a121a342d0a11ae4`。

## 239 版代理业务数据与平台清空

改动涉及 Core 的 SQLite 清空检查、文件台账核验和卸载计划修订。卸载引擎会调用随安装交付的 Server 检查数据，因此使用完整 Server 包。Linux 版 SHA-256 为 `5c2fe96761f0ddb18860457e6028afe4d84c1dd7f8232167a56cd7124652169e`，Windows 版为 `4bbcecd204f476e3c80699647b1c5ccc7e4f7d1df9fdee2485cd277734aa0a9a`。本次未替换 Ubuntu 宿主的长期运行实例。

逐项放入未激活配置、运行中操作台账、TUN 恢复暂存文件、Mihomo 发布文件，每次仅保留本项，调用真实卸载入口，拒绝后检查原数据和服务。仅撤除本轮样本。文件样本验证平台清空保护，未启动 Mihomo 或建立 TUN。

| 模式与复验入口 | 结果 | 本机 artifacts 日志 SHA-256 |
| --- | --- | --- |
| [LinuxSystem](../../Tests/Deployment/linux_system_guardian_live.py) | Ubuntu 私有 systemd 启动，四次均返回 66，Core 和 Guardian 主进程号保持。另通过预检后新增操作、替换目录及改写文件三种拦截，保留和清空两条 Guardian 接回流程均通过，宿主六项服务主进程号未变。 | guardian239.log `b4e2e46d2e6bb8843bc2d63cbeea26df10569b9eeaf7aff9b9b3f2328c889836` |
| [LinuxUser](../../Tests/Deployment/linux_user_stateless_acceptance.sh) | 独立用户数据目录，四次均返回 66，状态检查通过。保留重装身份不变，显式清空重装身份改变，独立数据仍在。 | user239.log `f3d5499592b60626cd887f1d9c1dca224ac4ff7975d65d0ac5b007068fa319b6` |
| [WindowsSystem](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) | Windows 11 Home 虚拟机，启用 ExerciseBusinessDataRetention。四次均在停服前被拒。保留重装身份、签名和审计标识不变，两种 Guardian 接回均通过，清空重装后密钥变化，最后已移除测试安装。 | win239-check.log `6f889d1475316c2a143d12ddc26ee98d038460c3cc8dcb516d1a45b54c31f44c` |
| WindowsUser | 239 版未运行。需要交互桌面确认专属 Helper 的 UAC。 | 无 |

本机 [Server 集成检查](../../Tests/Server/RelaxKonOS.Server.Tests/ProxyPurgeChecks.cs) 使用 `--purge-ledger-cli-only`。另验仅剩发布选择、台账损坏及重复字段、已结案操作、空锁、同长度内容变化及敏感字段不进入计划。purge251.log 的 SHA-256 为 `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f`。

## 240 版 Squid 原生端口核对结案

LinuxSystem 使用 [私有 systemd 启动脚本](../../Tests/Server/run-squid-systemd-linux.sh) 的 `squid` 分支。管理员核对命令属于 Helper，回执契约同时涉及 Core，使用完整 Linux 发布包提取两者在私有实例运行。SHA-256 为 `c676b8dd14bd60c1eaeae43d7d46fb4be7e1fd628d13551f953ccb713bfc71a9`。宿主的长期运行实例未升级。

[实机检查](../../Tests/Server/squid-systemd-live.py) 在新配置写盘后两次强停 Helper，均先确认 Core 和 Helper 重启、原操作待核对、第二个发布被拒绝。仅 root 可查询待核对编号，普通账号返回 77，错误编号与磁盘或流量不符的选择均返回 66。分别由测试管理员还原原文件、重载候选文件，再经本机核对命令验证，原操作分别返回 `reconciledOriginal` 和 `reconciledCandidate`。同一决定重试成功，相反决定被拒，核对前后主文件 inode、mtime 和主进程号不变。之后新发布通过，重启后仍可查到成功回执和候选核对结果。宿主 Server、Guardian、Samba、Squid、Nginx 和 Docker 的主进程号保持。

首轮验证原配置成功，候选重载返回后第一次 TCP 连接未建立。复验在重载后限时等待新端口并核实旧端口关闭，未修改发布包。未模拟整机掉电，未测试其他发行版。桌面运行客户端与窗口专项，Android 运行两组共 10 项单元测试并构建隔离 APK，未在这两组测试中连接本轮服务。

| 本机 artifacts 文件 | SHA-256 |
| --- | --- |
| squid240.log 首轮 | `5b3c8c636b2419e0a2ee6a5608344b625225d185bf27f5f1082c00160a742b4b` |
| squid240-2.log 复验 | `0af8e03050430650fe284d391b697945a2a31b00d334fd39725edc237296356b` |
| squid254.log Server 专项 | `af85fcf016280e7df0d8cbc6006482a476a0da300fa7695e35be49247b21ffbf` |
| squid254-desktop.log 桌面专项 | `0327171dd29869b3b3dfc567d925e4ecd535d302554ec07138176f341953a3a8` |
| apk252.log Android 测试与构建 | `1472bac1c3182c05a234aa942f7fd130e96bd2ac2df5eca848db48bee71e3b5d` |

## 240 版 Squid 跨端控制权交接

沿用 240 版 Linux 包，在 Ubuntu 26.04 私有 systemd 实例中以 `squid clients` 和私有交接目录启动 [Squid 脚本](../../Tests/Server/run-squid-systemd-linux.sh)。以 [交接驱动](../../Tests/Server/drive_nginx_handoff.py) 的 `squid=True` 模式连接 [桌面 SDK 测试](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/SquidHandoffChecks.cs) 和 [Android 仪器测试](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/squid/SquidHandoffTest.kt)。使用真实 PAM 登录，测试控制端通过 SSH 和回环连接隔离服务。主机长期服务未切换。

| 步骤 | 客户端结果 | 私有实例独立观察 |
| --- | --- | --- |
| 桌面登录、评审和提交 | 操作 `0185a8f8-dbbd-ecf5-d2d4-4ea855b1ad4f` 已验证，原号查询一致。另准备未提交的 18086 评审 | 12345 已关闭，18085 已监听 |
| Android 模拟器登录接管 | 桌面编号只返回 `reconcile`。从现场读取 18085，评审、校验、发布 18084。新编号 `5848b00a-136b-18cf-75eb-5863ec056923` 已验证，回执一致，待核对编号已清除 | 18085 已关闭，18084 已监听 |
| 旧桌面再次操作 | 先前的 18086 提交被拒，重新观察得到 18084，不能预览或查询原管理回执 | 仍只监听 18084。三次核对主文件和套接字均一致，Squid 主进程号保持 |

首轮桌面发布成功，Android 读取现场后在评审解析处失败。修复 UTC 到期时间校验后，使用相同服务包在全新实例复验通过。使用客户端 SDK、仓库与网络接口，未执行图形界面点击或物理移动设备测试。

本机 artifacts 日志的 SHA-256 如下。

| 日志 | SHA-256 |
| --- | --- |
| squidcross240.log 首轮 | `f824af98fba2238dc50b2fa9a64eb2976a0019746697f3ed5494eb41fc67097e` |
| squidcross240-2.log 复验 | `442cd4f4a60a864752635daab326e686abef39a7f23c704391b770123ecf6878` |
| squid255-desktop.log 桌面 | `f1948062182768bbcb1d4a62f0636f1e8239e708a2359a0e44b938f1d1637bdd` |
| apk256.log Android | `ad5de044e8e904ecd77cfdc2ea9563783bd20485b60370b37d246dbdecb96ece` |

## 241 版浏览器书签清空评审

浏览器 REST 端点在 Core 注册，变更涉及共享契约和数据库仓储，使用完整 Linux x64 Server 包在 Ubuntu 26.04 独立用户目录安装。包的 SHA-256 为 `4b6612182c0a4aec67ebc2889b8ddc1c1c1e0f70da9bbe45cd40da9a737b1b35`。

- [WindowsSystem 实机验收](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 使用 `-ExerciseBookmarkRemoval`、安装 ID 和 `-ConfirmMachineChanges`，与共享和隧道场景分开。Windows 11 Home 安装 win-x64 完整 Server 包，SHA-256 为 `9f394b8013a9fbe9a35cb36c5f0edabdad4c66d0495d0fce31d01a2ff2fde62e`。临时普通本地账号两次登录，旧 DELETE 返回 405，原控制端可读，评审与执行返回 403。接替者提交原会话确认、标题变化后旧确认、错误目标和重放均返回 409。已安装程序的 `check-data-purge` 在写入前返回 0，写入后与内容变化导致旧确认被拒后均返回 66，核对单条删除回执后返回 0。已注销并移除临时账号及配置文件。
- [LinuxSystem 实机验收](../../Tests/Deployment/linux_system_authenticated.py) 用同一包在仅有回环网卡的独立 systemd 环境执行 `linux_system_guardian_boot.sh` 的 `--recovery-roles` 场景。两次 PAM 登录后，原会话及其刷新会话仍可读，评审和执行均返回 403。新控制端提交旧会话的确认返回 409。新增第二条后原评审失效，核对两条记录均未丢失。重新评审并发提交两次，分别返回 200 和 409，唯一回执匹配两条删除，重放返回 409，集合为空。六步系统卸载清空通过，原宿主服务 PID 未变。
- [LinuxUser 实机验收](../../Tests/Deployment/linux_user_authenticated.py) 完成六次 PAM 检查。合成书签在停服前阻止清空，保留重装后身份和书签不变。旧的整批 DELETE 接口返回 405。评审后只改标题，旧确认返回 409 且新标题保留。确认其他数据项被拒。重新评审后回执中的计划号、目标和数量一致，重放返回 409。显式清空重装后身份改变，使用独立密钥和备份恢复书签。交接后旧客户端仍可读取三项，十项管理请求被拒绝，注销后不能读取。
- [Server 专项](../../Tests/Server/RelaxKonOS.Server.Tests/OptimizationChecks.cs) 验证 549 条跨分页清空、跨会话拒绝、证明变化、错误数量和错误目标。内存和 SQLite 分别验证已过期的有效证明、内容修改、数量变化、撤权、其他账号保留和重放拒绝。
- [桌面权限](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/BrowserCapabilityChecks.cs) 和[布局](../../Tests/Client/RelaxKonOS.ApplicationLayout.Tests/BrowserChecks.cs) 通过。确认框按完整集合计数，取消保留分页，确认仅影响书签。另验 24 种语言、主题和宽度组合。使用模拟传输，未在图形界面连接本轮主机。

WindowsUser 未用新接口清空集合。一个目标代表当前账号的全部书签。此验证不覆盖其他业务数据，也不证明安装器能直接选择并清除各账号的业务记录。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| winbrowser241.log | `da11a3f2c96d269f64e4705b73e56feb0a6fb38cc306329ff3fd29240915ed6c` |
| roles241.log | `340804865b310c4b4e8bfd2d5d34d60cbbe9ba0aeaeee70caf61fd4104cb8e1d` |
| user241.log | `26988ebe991e818ff8c1732025e46f4949f20ecd177235d3a683b480d6803d48` |
| book258.log | `f8635c977b40732479dc457db1884d681d0b687acd7a37da8bca2406730116cc` |
| book257-desktop.log | `56165f5b7b747b1b3e2569bb4d60ead92909168e3ace89994983cafbc5087e6f` |
| book257-layout-desktop.log | `d022edec6e9f8cbfb01a7c4eb29e30709c2ce2afb41d6a996339f688b1bfcc4a` |

## 241 版 Ubuntu 个人版向 Windows 系统版转交书签

两端使用上节的完整 Server 包。发送端用 [LinuxUser 脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 的 `false --send-bookmarks`，接收端从全新系统安装运行 [Windows 验收入口](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)，指定安装 ID、`-ExerciseBookmarkRemoval -ReceiveBookmarkTransfer -ConfirmMachineChanges`，配套脚本为 [WindowsBusinessTransfer.ps1](../../Tests/Deployment/WindowsBusinessTransfer.ps1)。

首次发送成功，Windows 接收未通过。上项测试已移除本地账号，复用同一安装重启 Core 时，身份预检报告一项 `identity-notfound`，模块启动标记未结案，清空被 `platform.modules` 阻断。仅在本次一次性测试库中核对安装 ID、唯一合成账号的 GUID、用户名和 SID，确认无书签及登录凭据后，停服移除该身份行。正常启动 Core 后预检通过，正式清空和新身份重装成功。重装后的临时脚本归档单独重试。接收场景现要求首次登录前身份预检为空。移除临时账号后须直接走正式清空，其他测试用独立安装。未改变生产身份校验策略，仍待解决已删除系统账号阻止重启的运维问题。

复验通过。Ubuntu 真实 PAM 登录后写入三条合成书签和一条历史，调用正式备份及 `business-transfer send`。转交密文 SHA-256 为 `bae802590d4086d183e70b7486839c67dd45c7869dffb89e45555c393e57dc3a`。源端评审删除三条后清空卸载。两端长期密钥独立，使用 SSH 私有标准输入传递本次合成验收的一次性密钥。

Windows 正式接收命令在错误转交密钥下返回 66，标准输出为空。直接导入原备份或转交包返回 409。目标端重新封装后，普通本地账号的恢复请求新增两条，保留同网址的本地标题一条，重放新增零条、保留三条。逐项核对标题和网址，历史为空。恢复前的清空确认返回 409，预检仍阻止卸载。重新评审后三条清空，预检通过。撤销临时绑定、恢复 Core 健康、移除密钥、账号及配置文件后，系统版清空回执为 `uplan-5cab9c2857694ddebb1389b017cfa692`。程序、平台数据、服务及本次暂存目录均已清理。未覆盖 Windows 个人版、跨机撤销或客户端原生文件选择器。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| cross241a.log | `fb1b3ff33d961d621359e0f6911787327b698ae32ce9f3f72478a7c5a8dd9d26` |
| winrepair241b.log | `333b8ab1092f07b4ad58edb6ef46dd92811ec0ad1a86325e2cbfd3c2b824eda2` |
| winfresh241b.log | `212a3fe349254ef5b1d0011cc123cc1f668defe65b0a1aa6ebb8a594e4869082` |
| cross241b.log | `d7b66697135f0460f759a6274ee83a5a469119d1c0f26ed423e34f19fba3b121` |
| winpurge241.log | `8187114382a347982bd75ae4f6fcc5c1902aa2bc5f8dd832c91477d0cd3c5d69` |
| winclean241.log | `7e43132233763f7635b8d0db86f417602cc088e088b0e4a545c5e03a1017abde` |

## 242 版清空阻断项

`662e368c6` 同时修改 Core 离线命令和平台安装引擎，使用完整 Server 发布包。Linux x64 SHA-256 为 `1683db272ec6e0c0ecd47b869eaa5736d2e84f90e27bbece1ed3608122c28dc3`，Windows x64 为 `a2a0c712eb37b479b2941d5ecbf13109130633553e1a746864aa4410f76def0f`。本次验证停服前预检。停服后发现变化仍由协调器按步骤返回失败回执。

| 环境 | 结果及范围 |
| --- | --- |
| LinuxUser | [隔离用户目录](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 通过六次 PAM 检查。模块启动标记、登录态书签分别显示 `unresolved=platform.modules` 和 `retained=browser.bookmarks`。核对存活进程、身份、内容、保留及清空重装。[普通账号专项](../../Tests/Deployment/linux_user_uninstall_scope_checks.py) 9 项通过，拒绝错配退出码、多行、路径和超长输出。 |
| LinuxSystem | [Ubuntu 私有 systemd 启动](../../Tests/Deployment/linux_system_guardian_live.py) 验证模块和部署目录的明确提示、Core 和 Guardian 未停。首轮在组件回执替换测试建立 inotify 监视时断言失败，具体系统错误未记录。拆分目录和内核调用检查后同包完整复跑通过，不能据此确定首轮原因。复跑验证了回执替换、停服后新增操作、目录替换、文件内容变化、独立运行和接回。最终六步清空 `uplan-adf8124dfd2f4b1b86a7054c2d489d27`，宿主原有服务 PID 未变。 |
| WindowsSystem | [Windows 11 Home 虚拟机](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 启用 `ExerciseBusinessDataRetention` 和 `ExerciseLatePurgeRefusal`。模块启动检查、保留重装后书签和订阅同时列出、释放书签后只剩订阅、独立代理配置和运行中操作、隧道定义及恢复文件、部署目录均通过。拒绝时核对服务 PID 不变。三种停服后变更均被拒绝，保留和清空两种 Guardian 接回通过。最终确认安装目录、平台数据、服务、进程及暂存目录清理。 |
| WindowsUser | 本次未执行桌面安装和专属 Helper 的 UAC 流程。共用脚本的模拟验证不计作个人版实机。 |

[离线命令专项](../../Tests/Server/RelaxKonOS.Server.Tests/HostStorageChecks.cs) 使用 `--purge-ledger-cli-only`，含多项阻断排序及单行输出。[Windows PowerShell 隔离库回归](../../Tests/Deployment/windows_purge_checks.py) 首轮因测试库缺少 `proxy_profiles`、`proxy_profile_publication` 被拒。补全测试结构后，两表分别有记录都会保留代理档案，组合阻断、缺表、WAL、组件及卸载协议回归通过。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| cli242.log | `7de5592d957baede2eda73ca19cff2a1661dfabc27b92aeebc47474c84556ed9` |
| wpcheck242.log | `d58f3be37a7058600991dcc4f8916d78d5b629f0bc5c7fc74c11d325cb5d7fba` |
| wpcheck242b.log | `5036418d7c9aae26cbf0c128efef0254f5d6619ed6c627bc7c888b5a3eb3fda7` |
| scope242.log | `e134a535ec2f6477a0ebd4c40ad3d5dd4e085aea310a9e6faf34d576f013d3d3` |
| user242.log | `cf49aa5d892135942357af80cdb5f5b06d3d1c8ad69646fc14a6d8c3de1f5d75` |
| guardian242.log | `4952f1f57f3a77754fc923402a851d828fd77e990b4c9c5f3335c656cdf39daf` |
| guardian242b.log | `ee7e2a9d25acc175e8a21f2cc6f6a074a3840544dfdf6cc07bb1f592279817b5` |
| winlive242.log | `8e696d027882f621f088eca23ca62ce094b19f483a69a599c5d1910777962723` |
| winclean242.log | `50ac585a02c4898b4b706e0a19bf3910bb02ee8e24a0409b1dc809b0fbc284a9` |

## 243 版订阅与档案引用保护

修复 `7b6bbaf79` 涉及 Core 路由和 SQLite 仓储，Linux x64 完整 Server 包 SHA-256 为 `714560859955dcf9e5ce9b4aeb37114aff6715268d03933525bda653610874f6`。系统测试使用包内 Core 和 Helper，个人版使用随包安装器。未更新常驻宿主的生产进程。

- [HTTP 回归](../../Tests/Server/RelaxKonOS.Server.Tests/SubscriptionRecoveryChecks.cs) 在修复前复现未启用的档案可被删除、订阅无法读回的问题。修复后，原订阅与恢复的停用订阅均拒绝档案删除。使用 `--subscription-recovery-only`、`--business-transfer-only`、`--proxy-configuration-only` 和 `--host-storage-only`。最后一组覆盖两种先后顺序和实际并发写入，断言仅有一方成功，并直接查询 SQLite 核对没有失去档案的订阅。
- [LinuxSystem](../../Tests/Server/transfer-systemd-live.py) 在 Ubuntu 隔离 systemd 中运行，使用仅回环网络、非 root Core、Helper 和真实 PAM。发送端是本机 Windows 的 `RelaxKonOS.Server.Tests --send-subscription` 回环测试进程和正式转交命令。首次驱动日志沿用了虚拟机名称，下表使用已更正标识并更换密钥复跑的日志。729 字节中间密文 SHA-256 为 `62933a60e9cc31d27274f52ddecd705a377ba00a0ce4f777fd7197a32843b162`。错误密钥、错误来源、未确认、审计不可写和重复恢复均拒绝。重新绑定的订阅未激活且无下载时间，删除其档案返回 409。Core 与 Helper 重启并重新登录后，订阅及档案仍可读，重新导出定义摘要一致。再次删除返回 409，两次均写入失败审计。原宿主服务 PID 不变。
- [LinuxUser](../../Tests/Deployment/linux_user_authenticated.py) 首次尝试读取订阅返回 403。核对 [User Mode 路由限制](../../RelaxKonOS.Server/HostMode/UserModeRequestGuardMiddleware.cs) 后，以 `--receive-subscription` 和新密钥复验。离线接收命令完成转换，应用读取订阅和配置、导入有效目标密文、导出及删除档案五项均按模式拒绝，问题类型为 `privileged-feature-unavailable`。空安装清空成功。另在 [独立用户目录](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 的 `--authenticated` 场景执行六次 PAM 登录检查，用合成关联行验证清空返回 66 并同时列出 `retained=proxy.profiles` 和 `retained=proxy.subscriptions`，服务仍在运行。Linux 个人版没有执行应用恢复。
- 此轮未在 Windows 两种安装模式实测接收端。未修复早先已失联的订阅，未验证独立销毁订阅、用户确认回执或跨机撤销。

| 本机 artifacts 日志 | SHA-256 |
| --- | --- |
| sub243-before.log | `5f31f3eff675e098aa8be639dff6aa5da027ab3770e05f69daff42bb1d50e7e8` |
| sub243b.log | `1dbf55a27b29a808a17faf6e7a5763301bf045379ea22c458b779b58a69f309e` |
| host-storage-only-243b.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| business-transfer-only-243b.log | `48ce3607fd0a667e3f429a5bee8541511b45c8c547a34f7a5d0d9de1a709f0c3` |
| proxy-configuration-only-243b.log | `f02c0acb7412df1870f58957033e5fe5e90ec89a78873fef6b1182a3220a81ee` |
| transfer243b.log | `c4b14fc84294e470b0f6b40923942ed431aa55f64ce99c51d43c1a320e03fccf` |
| usertransfer243.log | `f1f0c90d9fb4edc5cc6fa2fec871c4bf2107354438b4161c7d6e5dab087ed371` |
| usertransfer243b.log | `d0f0e253514258bacc796cd30d90609015d2e96f74af4d4c0000fbbe6f8cc83d` |
| user243.log | `26d2f10626fbc9ff2ead098a2c7b5fc1fd142a7487393af80ff012af10ecf8e0` |

## 244 版代理订阅单项移除与回执

因修改 Core 路由、代理服务注册、共享协议和 SQLite 事务，构建完整 linux-x64 Server 包，SHA-256 为 `85c75b5eeb92cf89c35fcff2be12726ba3b372764a68509527fbb149f486f50e`。未替换常驻 Server。

- [本地 HTTP 回归](../../Tests/Server/RelaxKonOS.Server.Tests/SubscriptionRecoveryChecks.cs) 使用 Windows 测试进程和真实 SQLite。初版清除失联订阅时触发行数校验，拆开建表与插入并保留同一事务后通过。覆盖档案改名、激活、确认篡改、跨会话、只读角色、审计不可写、失联清单和移除、未决独立任务、回执冲突回滚、两个并发确认仅一次成功、档案及当前激活项不变。书签共用执行器通过 `--optimization-only` 回归。
- [Linux 系统版](../../Tests/Server/transfer-systemd-live.py) 使用 Windows 回环发送进程和正式转交命令，Ubuntu 私有 systemd 启动、仅回环网络、非 root Core、Helper 和 PAM。加密转交和停用恢复通过。首次重启后旧计划被拒，订阅 ID 确认错误被拒，新增真实定时授权后评审和确认均返回 409。撤销授权后移除一次，重复提交返回 409，审计有成功及失败记录且不含来源和证明。再次重启、重新登录后订阅仍为空，档案和回执不变。宿主服务 PID 保持不变。
- [Linux 个人版](../../Tests/Deployment/linux_user_authenticated.py) 使用独立 XDG 环境安装登录，合法目的端密文恢复和八项关联操作均按模式返回 403，包括四个新增接口。已清空测试实例，仅验证禁用边界。
- Windows 系统版接收端见下节。Windows 个人版未验证，未验证跨设备撤销。平台卸载不自动移除订阅，仍需逐项评审。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| opt244.log | `8ac87c27f3351fc87ff60b401eb1619ea78064d86b5ec9fc17636684e5a7a714` |
| sub244b.log | `32a876f71ab55607af74b9f6093b1d84dacef1bfe78c5409d73ea935dfbb4285` |
| host-storage-only-244b.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| business-transfer-only-244b.log | `fad2a8c099e3d85b5a7cbf5fdd77ddebb1358cf456f942bf517b6ef1df7e217f` |
| proxy-configuration-only-244b.log | `f02c0acb7412df1870f58957033e5fe5e90ec89a78873fef6b1182a3220a81ee` |
| transfer244.log | `5bcec9dc32b5db5c3baa2df0f8c2299c543d0d3d3a1a4506232ffd65b9f451b4` |
| usertransfer244.log | `142eb75fc690954212c90c48c40547fdc2947fda37977c5cc8f5aea3b420246f` |

## 244 版 Windows 系统版订阅接收与清空预检

Windows 11 家庭版隔离虚拟机全新安装，Core 路由、共享协议及服务注册改变，使用完整 win-x64 Server 包 `088d8606abe009f36d80518894f95e7ccd603b30fc87758f75ba131b457ec2b7`。安装 ID 为 `rki-913f67994d5f836477fe8477e90102dd`，仅回环监听，Guardian 禁用，代理模块已启用。未使用个人版桌面提升，也未安装 Mihomo。

- 本地 Windows 回环测试进程通过 `--send-subscription` 导出合成订阅并调用正式转交命令。中间密文 SHA-256 为 `e86e496ea65dd9e2022349e76e23ca76363145498ab4da0f4bdacfeabd59e60a`。通过 SSH 标准输入传送一次性测试材料。[普通账号入口](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 使用 `-ExpectedInstallationId`、`-ReceiveSubscriptionTransfer` 和 `-ConfirmMachineChanges`，调用[接收脚本](../../Tests/Deployment/WindowsBusinessTransfer.ps1)。
- 错误传输密钥、直接恢复源备份和中间密文均拒绝。重新绑定后以停用状态恢复，重复恢复和直接删除档案均拒绝。真实清空预检同时报告 `proxy.profiles`、`proxy.subscriptions`。
- 重启 Core 后重新登录，旧计划和错误确认均拒绝。新计划成功一次，重复提交被拒绝，预检只剩 `proxy.profiles`。再次重启登录后订阅为空，档案 ID、回执和移除时间一致。单独删除测试档案后预检通过。未演练跨设备撤销或移除下载文件。
- 已清除临时系统账号、用户目录、恢复绑定和测试密钥，恢复 Core 健康。本地 `artifacts/win-transfer244.log` SHA-256 为 `1558cb322a6a40b26ad504a87dfe5e4e1cc3a53509ee0af3ff1d0a6ee5a851af`。后续正式卸载清空计划 `uplan-f7833b4ba92443238e52eba804d42b6d` 成功，复核无服务、进程、程序及数据目录，已清理暂存包。
- 桌面客户端提交 `97d2a7fd0` 使用测试仓储完成三语预览及权限、确认和回执验证。上述实机使用真实登录和 HTTP 接口，未通过桌面窗口操作。

## 244 版 Linux 系统版订阅跨端交接

沿用 244 版 Linux x64 发布包。在 Ubuntu 独立 systemd 启动中用非 root Core、Helper 和真实 PAM 运行[转交验收](../../Tests/Server/transfer-systemd-live.py)。第四个参数为测试密文包，第五个参数为 SSH 操作员所有的私有交接目录。一次性测试密钥通过标准输入传入。[驱动](../../Tests/Server/drive_nginx_handoff.py) 选择 `subscription=True`，通过 SSH 连接私有回环服务。中间密文 SHA-256 为 `590f382cdf1543ef4472ac26dc27fc52dffa045e6d2a598fd7a29c926c99fc4d`。

| 操作端 | 通过项 |
| --- | --- |
| [Windows 桌面 SDK](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/SubscriptionHandoffChecks.cs) | 通过正式登录、权限层及 HTTP 仓储读取停用订阅 `e79bbe5a-5e70-4495-ab99-756b1a5c0864`，取得关联档案一致的评审，尚未提交 |
| [Android 模拟器](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/proxy/SubscriptionHandoffTest.kt) | 独立包生产网关登录接管，同一订阅重新评审并移除，按计划 `uplan-f6dc8f9bccbd43caa69a9171131e8423` 查得一致回执，未决标记为空，档案仍停用 |
| 桌面原会话 | 旧确认、重新评审、管理回执请求全部为 HTTP 403。可见订阅为空、档案仍在，随后注销 |
| Ubuntu 接收端 | 三阶段以 SQLite 及观察会话分别复核订阅数 1、0、0，档案未变，后两个阶段只有同一张回执。重启 Core 和 Helper 后新会话按原编号读取成功。宿主服务 PID 未变 |

客户端使用真实仓库、身份和网络请求。没有通过窗口点击，没有验证物理 Android 设备、Windows 个人版或跨主机副本撤销。只读模拟器已退出。独立应用、仪器测试 APK 和桌面验收 DLL 的 SHA-256 依次为 `90fb784ae4b30363bca408f192bba0c7189f8ae40a04f70f9418e581c8b18968`、`98a133f3030e09c4c747d22c1a357b46b000675a32a1d38ba434a843ba921b09` 和 `352c0bb861d715414e9827f092ef334120b2d2057af321f913668c5d0ab2749f`。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| desktop-handoff244.log | `afc1d9476e554dcd65367dd81ed3ffd84f24203cbe3e8caa6b6c4ac67bec8b96` |
| android-proxy244d.log | `e95ebeef30818beff25229121baacd5fb51bf83811430d33989c18af4d81430f` |
| android-proxy-handoff244.log | `1058ff56e24218723b133c61b1feee1594e7c40a0f09e70d727385be51812221` |
| transfer-cross244.log | `c39b249acfe9f1985f23f38ae6b865e8ccc6e6708226a1fc821cf9d84c4fb4d9` |
| transfer244r.log 无客户端分支复跑通过 | `08a38b114472db0b6223cecab0aafc1a7e32222c545d2bd0cb3ad45936cca5cf` |

## 245 版 Docker 未确认操作的人工核实

LinuxSystem 在 Ubuntu 隔离 systemd 环境使用私有 Docker Engine 和回环仓库。因新增 Core 路由、共享协议及加密账本处理，部署完整 linux-x64 包，SHA-256 为 `7a63862eadcad91244ecc35dbb1c30a8541a5319349af8d119bf221a4091bcba`。执行 `Tests/Server/run-container-interruption-linux.sh` 与 `container-interruption-live.py`，退出码 0。LinuxPersonal、WindowsSystem、WindowsPersonal 和两端 UI 未在本轮覆盖。

| 故障注入 | 原操作号 | 结果 |
| --- | --- | --- |
| 容器改名 | `eed02736-2447-494e-8e41-5da8d9094cd2` | 强停、清空与停用拦截、跨设备隔离、会话变化、外部改名、显式接受、加密回查和重放均通过 |
| 容器创建 | `bb378bb4-ad8b-4969-adc3-43933f50f9d5` | 核对当前 ID 通过 |
| 镜像导入、删除、拉取 | `0e4504d3-7508-4413-b4a0-50bf4f2a1f24`、`d5ecf44b-90fc-43c3-a7dc-c2faf6cff60e`、`b68cd6d9-cf70-4008-9436-03371e39285f` | 当前镜像或缺失状态核对通过 |
| 网络创建、删除 | `821b9ecb-4096-46ed-8117-ad5915e3e82d`、`23aa5675-5188-48c2-bb2e-34421c8b1a9d` | 当前网络或缺失状态核对通过 |
| 本地卷创建、删除 | `6bc11dee-1e6b-4c81-92b2-a60af1cf7075`、`59c93206-a7ca-4b29-b502-fe2986e36e34` | 在场和缺失核对通过 |

上述操作在原生写入后阻断确认落盘，最终回执均保留原号且不声称执行成功。事实不符、无法读取、引擎服务、代理与 Compose 不在本次人工结案范围内。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| docker245.log | `bfca4f05c7ec9ef65707377ca8ac6668b78e9826271f0e2076b8b746ee32ccf8` |
| docker-resources-only-245.log | `9c9e132930321207eb8479d5e0ed837e947bbf78779a0f03e4ccc05fe74ee8f8` |
| docker-live245b.log | `e817850c4e8620b11ba4921517d528e7a6caf52ada7167bc739a3278aea93a6e` |

245 版桌面端最初的 245b 日志未覆盖新增用例。重新编译时发现测试桩 Pending 字段重名，修复并增加独立通过标记后，运行 `RelaxKonOS.WindowPreviews.Tests --docker-inventory-only` 通过。使用模拟 SDK 验证目标错配和取消时零写入、确认中撤权清除列表、确认响应丢失后一次原号回查且零次容器指令。日志 `artifacts/desktop-docker245d.log` 的 SHA-256 为 `52bf64adc1ae57b6cf6f79835c5d9a025a8f95cdfad82e253319f58e200721c6`。此项不计入实机 UI。

245 版 Android 离线 `assembleDebug` 和 `testDebugUnitTest --tests '*Docker*Test'` 通过。17 个测试类共 156 例，失败与跳过均为 0。含 HTTP 503 后单次原资源回查、目标错配、评审撤回、会话退出和同号本机标记解除。日志 `artifacts/android-docker245.log` 的 SHA-256 为 `1569915abcb624f8c1d61663ec20760c01a08197f065be8c567d50ac17b1a833`。未计为设备实测。

### 245 版两端向真实引擎提交和核实

沿用上述 LinuxSystem 包与私有引擎。将权限为 0700 的临时 SSH 操作者目录作为 `run-container-interruption-linux.sh` 的第四参数，第三参数使用 `--private-resources`。仅在目录内通过 Unix 套接字转发到隔离 Core。准备独立包名的 Android 调试包及测试包，使用 `Tests/Server/drive_nginx_handoff.py` 的 `exercise(..., docker=True)`。故障触发器仅阻止未决行写入确认，允许显式结案。每个阶段从 Engine 和 SQLite 分别核对原生身份、名称、操作行数和未决标志。

| 环境 | 操作号 | 实际覆盖 |
| --- | --- | --- |
| Windows 桌面连接 LinuxSystem | `4044b029-cc60-44ed-892c-f3c3672f1350` | 真实 PAM 登录、生产 SDK 改名、原号未决回查、概览视图模型查找及接受、非成功终态通过。确认回调用测试代码核对内容，未手动点击窗口 |
| 只读 Android 模拟器连接 LinuxSystem | `71ac21f1-6726-428f-bc75-58fce7d4626d` | 真实登录接管、生产仓库改名、本机未知标记、Compose 资源页查找与点击、弹窗核对目标和原号、接受后标记解除及实际列表回读通过 |
| Ubuntu 隔离 Core 与 Docker | 两次改名 | 每次仅新增一行，原容器 ID 不变，两个新名称均匹配。旧桌面读取 Android 操作收到拒绝。原有服务进程号不变，整个脚本退出 0 |

首轮桌面已通过。Android 测试把背景列表与弹窗中的相同名称同时匹配，断言失败。改为在弹窗内同时检查名称及原号，复跑全部通过。客户端联测仅覆盖改名。没有将模拟器算作实体手机，也没有将 Windows 客户端算作 Windows 服务端。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| docker-cross245b.log | `978287f3d36cbf1439a30d46560a0d946fc14df1bbb5ed5fc5b45b9af6abc36f` |
| android-docker-live245b.log | `4bc57a83e253de3ee52edb53f276a262f5f4907b8e53cb266e51290162f71250` |
| docker-cross245.log 首轮未通过 | `00c2205c8de8fef2c48105e0d8f0ed2f549215613347b9330cb1e926c115f68d` |

### 245 版 Docker 按安装模式复验

新增 Core 路由和共享协议需要使用本次完整包，Linux 包与前述系统版相同。Windows x64 包 SHA-256 为 `210d8df754bfe82ba4fc810137b666d7672a519ed56f005a22d73b54adf026cd`。下表补充本版的拒绝行为，不作跨平台等价推断。

| 模式 | 结果及复核入口 |
| --- | --- |
| LinuxSystem | 真实私有 Engine 通过上述八类资源操作，桌面和 Android 模拟器另测容器改名 |
| LinuxPersonal | Ubuntu 私有 HOME 中执行 `linux_user_stateless_acceptance.sh` 认证模式，6 次 PAM 检查通过。`linux_user_authenticated.py` 对待核实列表、评审和提交分别断言 403。11 类 Docker 未决记录均阻止清空。保留重装与确认清空后更换身份通过 |
| WindowsSystem | Windows 11 Home 虚拟机系统服务 `rki-c2026ee02c0980bae703207cbf26f9be`。使用 `WindowsSmbServiceAcceptance.ps1 -ExerciseMissingDocker` 和一次性普通账户。未登录查列表返回 401，登录后取得控制权，三条路径在无 Docker 引擎时均返回 503 与 `docker.operation_unavailable`，Core 进程不变，Helper 运行。已移除临时账户及配置文件，按安装身份和程序摘要核对后清空卸载，确认无残余服务、进程或安装目录。未测试 Windows 引擎实际变更 |
| WindowsPersonal | 未执行。非管理员桌面和专属 Helper 的 UAC 确认待用户在场 |

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| linux-user245.log | `70bc5452cce61c1ba441d0b9d7378f4b73858d7fe912f324196793cc239b7fb5` |
| win-docker-245.log | `78f142347effd9e2c8626fdd7d35c0521241414fc6a81801bb422deca06ced81` |
| win-docker-uninstall245.log | `cac74d2aef7e7b3536a4b06a6f1bca5ffca5773f4c9557271f3b293431d177bb` |
| win-docker-cleanup245.log | `b55a05da72be4ea2a956fc0aabd49543188b7e482de22511922976ca54d6a946` |

## 246 版已转交 ACME 证书离线吊销同步

修改 Core 的证书离线命令和部署仓库后，构建完整 linux-x64 发行包，SHA-256 为 `fe117bd4e37176a33a8b78bd1a328025c030f39cf33425e291ffdb7ecf5f3aab`。Ubuntu 隔离网络、挂载与 PID 命名空间中运行 `Tests/Server/RelaxKonOS.Server.Tests/run-acme-live.sh` 的 `revocation` 场景。真实私有 Pebble、PAM 和两套独立实例标识与数据库。此轮只计 LinuxSystem，未跨物理机。

- 真实换发 `1cdb3b91-db9c-4f7d-bc2a-9e6d3a5a9c7c` 后，目标端接收并部署叶证书 `ab34c54f-e7e7-41ad-9321-7a2f5f154cf8`，TLS 指纹一致。源端确认吊销 `72c4be06-3d2c-41a2-ad11-44e871302a6d`，本地清理恢复期间没有重复请求 CA。另一张证书响应丢失的操作 `bf6a8a23-ae2f-42ec-974b-388c25dd70d2` 未重放。
- 活动证书与清理未完成时无法导出。原转交包、错误密钥、错误修订、被改写的目标回执均被拒绝。正确通知将元数据改为已吊销，删除 Kestrel 绑定。手动回置旧文件索引后重放同一通知，索引修复且数据库修订不变，原转交包仍不可重放。
- 初次测试把仅有一张业务证书的目标按源端的双证书场景判断，失败于启动证书信任。复跑独立校验域名拒绝与启动证书精确指纹，核对重启后已吊销状态和绑定缺失，退出 0。未覆盖外部 Nginx 换证或自动分发通知。
- 服务端构建 0 错误、30 警告。证书绑定、重放、续期和清空预检均通过。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| cert246.log | `69ea41cb2e83fd6ed46e86813254f78d59aa00c31a5c46b4999dce57712fd4fb` |
| cert246-run.log 首轮未通过 | `0b896a4e8908cd71cbd0dde9e4b87e53fcdcad074221372da061533a13e4be83` |
| cert246-second.log | `841d8d98af645e3c35fcc8bfa272ac466cc365ed9772b187e84d313b2c256e8b` |
| certificate-binding-only-246.log | `59c7b8a6967bf54d4994bcdd185c31b4e8867ba9d59c2eb6c783959d729dbc28` |
| certificate-replay-only-246.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| certificate-renewal-records-only-246.log | `aa0c4202a69a4bde62cd36bc342003f53a33a2456e9c172dca175d89313d10bc` |
| purge-ledger-cli-only-246.log | `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f` |

### 246 版 LinuxSystem 到 WindowsSystem 的吊销通知与卸载保护

同一 Linux 包与完整 Windows x64 发行包（SHA-256 `68acfaa2913f3a00a147f4ccbd643e4b0fd3b4e2dba3c36d2b208d03250388c5`）运行更新后的 Core 命令。Windows 11 Home 虚拟机系统版安装 `rki-5086916c9f53ddea9557b4d1097462b7`，只监听 HTTPS 回环。没有改动开发机已安装的服务。

| 阶段 | 证据与结果 |
| --- | --- |
| Ubuntu 私有 Pebble | `revocation-configured` 模式。续期 `c6b00f24-370c-4966-a85e-15e1c009281e`，证书 `cf0cf40f-be5e-404b-9927-a4e96cd67468`。目标 Windows 实例确认绑定后才调用 CA。已确认的吊销 `907d78e0-b376-4d05-a897-21d074dd939d` 仅派发一次。另一操作 `420ca0ba-1b28-4a69-bf79-387838fa17f6` 丢失 CA 响应，保留原回执且不再派发。未决期间离线通知导出返回 78 |
| Windows 接收与绑定 | [WindowsCertificateRevocation.ps1](../../Tests/Deployment/WindowsCertificateRevocation.ps1) 调用安装目录中的导入命令。仅测试绑定使用 WindowsAcmeFixture。重启后 `baseline.mb05.test` 与默认入口均提供叶指纹 `A0E976783A322788F83047DA62F4FF8D6B40471BF233C4C0BC6E7902041EA946` |
| Windows 接收吊销 | 使用独立通知密钥和原转交参数。导入后重启，两个入口的指纹都恢复为绑定前的 `473F28C5733448F1BF08A067F2B29AEF2B903B50FE7C4866DC0788FA1A5AE070`。握手仅核对专用回环服务上的精确指纹 |
| 首次请求清空 | Windows 引擎以 `certificates.material` 和 `certificates.metadata` 阻止清空，数据保留。吊销不等于删除 |
| 单独删除 | [WindowsCertificateRevocationRemoval.ps1](../../Tests/Deployment/WindowsCertificateRevocationRemoval.ps1) 使用临时管理员和固定启动证书指纹的 HTTPS 登录。核对 ID、域名、指纹、Imported、Revoked 与未绑定后取得 CertificateDelete 授权。操作 `f27dd6f2-e3d0-4571-99b1-4b4907661ec1` 成功，原号 GET 返回 404。已清理测试账户和配置文件 |
| 再次清空 | `uplan-ca89be774be4468e93d4d8e05c1e5857` 的五个阶段均完成。服务、安装根、进程和两端临时验收目录均已清理 |

复验时为 [run-authenticated-acme-live.py](../../Tests/Server/RelaxKonOS.Server.Tests/run-authenticated-acme-live.py) 提供可选的 `RK_TEST_CERTIFICATE_RECIPIENT`，取 Windows 的实例 GUID。驱动通过私有描述符 4 逐轮发送新生成的 32 字节密钥的十六进制行，通过描述符 3 接收包含动作、八项参数和 Base64 密文的 JSON 行。核对目标及密钥指纹后，把八项参数数组的 UTF-8 JSON 转成 Base64 传给 Windows 脚本。标准输入为原始密钥紧接密文。先运行 `import`，再用第一轮记录的启动指纹运行 `import-revocation`。每轮均在远端握手匹配后才通过描述符 4 回复 `accepted` 行。密钥不进入命令行或日志。未设置接收实例时仍执行独立 Linux 目标测试。

LinuxPersonal、WindowsPersonal 不适用系统版离线命令。本轮未测 Windows 向 Linux 发送吊销通知、外部站点接管或实体移动端。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| cert246-win3.log | `f12000f0651367c24ddf362efb6d1a79e42c9599261bdc7b92a1dbe6946965c8` |
| win-docker-uninstall246.log | `41b7a8b340acc1d051838cbeb8744b7fe1b7472002d0756949941c90e58a3762` |
| win-docker-removal246.log | `50c80c9d25b0dbc916d1b0fc5a1cc809e4901ac9f3bd73d30dff44a3c39eb5f0` |
| win-docker-uninstall246b.log | `c1b5f7eaf319810f75c079cb71e081c4fcfabf2ac7cecb640ad5efcdf601e012` |
| win-docker-cleanup246.log | `356763aef8dd3f00227c3c860002caa05cab742592e217ec1ee9dba5be75ccec` |
| cert246-clean.log | `35913c72b2ba8becff815f3f52360d802c533bab16abe919ead82c8de5387969` |

## 247 轮 WindowsSystem 向 LinuxSystem 同步证书吊销

使用两端 246 版 x64 完整发行包。离线导入导出、宿主锁与 SQLite 回执归 Core 管理，需要完整安装。此轮只调整验收程序和文档，没有更改发行二进制。Windows 11 Home 使用独立虚拟机、回环 HTTPS 和临时管理员。Ubuntu 使用独立 systemd-nspawn 启动和安装服务账号。两端通过 SSH 传递测试材料，未安装系统级 CA 信任。复验步骤见[证书管理](../applications/RelaxKonOS.CertificateManager.md#在两台隔离系统版上复验吊销)。

| 工件 | SHA-256 |
| --- | --- |
| Windows Server | `68acfaa2913f3a00a147f4ccbd643e4b0fd3b4e2dba3c36d2b208d03250388c5` |
| Linux Server | `fe117bd4e37176a33a8b78bd1a328025c030f39cf33425e291ffdb7ecf5f3aab` |
| Windows 自包含测试程序 ZIP | `6b7debbca6e49488279d8d3c084636076f1900cfe901e58bb35d219468f056d5` |

前两次尝试均未发出吊销请求。第一套安装已有计划空扫描，Windows 脚本拒绝签发，通过正式清空卸载后立即重装并在首次扫描前停服。第二套完成停服换发和 Linux 部署 `f4e030aa-4990-42f6-934c-1e130aad3a20`。首轮握手成功，重启时在监听就绪前核验 MainPID 与可执行文件失败。未发第二把密钥，源端结束测试，临时账户及配置文件已删除。Windows 保留卸载 `uplan-32ae88e3db9c41828a26840ecd986ee7` 核对 12 个文件摘要一致。接收脚本改为监听就绪后核对新 PID 和执行文件，保留每个 API 请求的套接字归属检查。

第三次使用 Windows 安装 `rki-b8e6d67ebfefcaca2785ccaf023bb881`，源实例 `00085526-9617-4ac7-8c7a-3fbb33bdb522`，目标实例 `719f9b3b-9e63-4d76-b356-16e72448b665`。证书 ID `6293c00f-27ec-43ec-baf6-7f6f8d6a62b5`，完整链 SHA-256 为 `C1DB067860C7BF2DF1F83A2C7DD28A98423EACE0B9C66BC6D5423AAF5BA9423F`。

| 应用、模式 | 已验证行为 |
| --- | --- |
| Certificates，WindowsSystem | 私有 Pebble 完成 HTTP-01 签发，两个入口均送出版本 `22cf6dcfa2b04f749435ba0c352f935a`。Core 停止期间，LocalService 进程 3296 执行扫描 `e26fc13d-68f7-4f7a-b406-d7b5a2b8a2ba`，换发操作 `329829eb-6555-4f73-a6f7-8ca950afc471`。导出版本 `e443d358737d4220bc45391553f979f0`，源修订 3 |
| Certificates，LinuxSystem | 两份私钥权限均为 0600。完整链匹配，未带入账户或绑定。重复导入返回 66。续期与吊销分别授权后仍返回 409，未入队。PAM 控制端的生产 HTTPS 部署 `0d12686b-9ec0-44eb-95ec-d754c83c2753` 成功。首次部署、重启及运行中导入被拒后均通过私有 CA、主机名、叶指纹与健康检查 |
| Certificates，WindowsSystem | 收到目标部署确认后启动 Core。验证 SNI 与默认入口均送出换发版本，未登录查询返回 401。临时管理员登录并授权 CertificateRevoke。操作 `8820db9e-b488-40b1-96df-2b30cef6f47b` 成功，同键重试返回同一操作。停服后用新密钥导出修订 4 的通知，原转交参数前七项不变。已退出登录并清除临时账号与配置文件 |
| Certificates，LinuxSystem | 在线拒绝通知返回 75，停服后误用首次密钥返回 66，原记录未变。应用通知后本地修订仅增加一次至 2，重放不变，旧包导入返回 66。转交回执、原链与私钥保留。重启后 API 显示 revoked，Kestrel 绑定消失。原域名与默认入口均送出启动证书，SHA-256 为 `67032b2512af6ed5769a859e93cc6ef87534087e033cfc4136df1f007bfdd3a1` |
| P5，LinuxSystem | 清空被拒，退出 66，Core PID 和材料索引不变。保留卸载计划 `uplan-eab7e8bfeca74a6697cdb47e8704efcd` 五步完成。Ubuntu 宿主被检查的服务 PID 集合未变 |
| P5，WindowsSystem | 清空因 `certificates.material` 和 `certificates.metadata` 被拒。保留卸载 `uplan-4e81bb9437334080a021a34831c2d751` 成功，12 个文件摘要一致。验收后另按安装与证书编号清理临时数据和测试目录。已复查服务、进程和安装目录均无残留 |

本轮覆盖管理员显式转交。WindowsPersonal 和 LinuxPersonal 不支持该系统版命令。未验证外部站点、自动推送或移动端。共用的 HTTPS 客户端另用模拟响应检查 DELETE 请求幂等键和操作查询，真实删除记录见 246 版。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| cert247-live.log | `4b5e9eea6c960a183fd1c378d093f56d0db15d8a207b2a3de4202667fe9d922a` |
| cert247-b.log | `6d709aa966bf2ab56bd57cd1fa87b88aab788712a5fea153afb02b2230d63ffd` |
| win-docker-retain247b.log | `2cc034c67d5c2224842545ef4872b7f6f60e610d251dcc5a4ec2badb60022f8f` |
| win-docker-fresh247c2.log | `b2c09e39af56f9803905a8d9c6932a09aa1de104989b57b3501af07f4e4fb422` |
| cert247-c.log | `b13b688c0f7c9477858ce0d0264a6e46dfd577ab3ab7347d853579029fb14686` |
| win-docker-purge247c.log | `5af46d9e8ecb9c2693ab3bd8f66c3ce0a2c0c2a3f2ea41b2ec983c8621f8ea4b` |
| win-docker-retain247c.log | `bf4471fec73e08697b22eae8a172121c797e07e0ba30d0efdf6a12c588a54b52` |
| win-docker-clear247c.log | `02bd58621831f924532240561d904a7377818ec94c578e1422f4567afafe6ec1` |
| win-docker-cleanup247c.log | `54768914edec3fa748fd028e69df221529ccb1b81d6cce0c1e5e1ea9291ca25f` |

## 248 轮 PostgreSQL 18.7 双集群转交后只读核验

生产提交 `aa7023ebf` 增加 [postgresql-transfer verify](../applications/RelaxKonOS.DatabaseManager.Design.md#异机逻辑数据转交)。该命令位于 Core 启动分支，独立发布 Linux x64 Core 并直接执行。自包含 ZIP 的 SHA-256 为 `eab464e547d650bb87533fafc436b18eb4d5fa2b0b73b09c6a322d3601fce1c5`。没有替换常驻 Core、Helper 或其他模块。Ubuntu 普通账号在私有目录中解压软件包，每轮用两个独立实例，只监听回环。两轮各建一对集群，合计四个集群均已停机，临时目录和密钥已清除。

| 领域及模式 | 实测结果 |
| --- | --- |
| DatabaseManager，Linux 离线命令 | [原生验收程序](../../Tests/PostgreSql/portable-transfer.py) 在第二轮运行 prepare、send、receive 和 verify。加密包在源端和目标端 SHA-256 均为 `a1d987bad1cdc02877abc62340106165d4f431def005311bc92b58dfe55b867f`。导出后源端删掉一行，目标端仍收到 1,025 行与 2 行，保留重复项。两表属于目标角色，源角色未迁入 |
| 接收 | 12 次拒绝均为 66。含错密钥、错密码、端点错误、同集群、错批次、篡改、增列、删列、目标非空、第二表无 INSERT 权限和重放。第二张表写入失败时第一张表仍为空 |
| 只读核验 | 目标角色撤销 INSERT、UPDATE、DELETE、TRUNCATE 并默认开启只读事务。空目标、篡改、列变化、仅新增索引、错误批次、错误密钥、修改单值、缺少一条重复行共 8 项返回 66。复查错误值和少一行的状态均未被修复。恢复原值及重复次数后，行顺序变化仍通过。重启目标实例后再核验及独立 SQL 均通过 |
| 回归与隔离 | 本地 `--postgresql-transfer-only` 和 `--postgresql-only` 通过，后者含 32 项备份调度检查。实机前后宿主 Server、Nginx、Docker 和 Squid 的 MainPID 检查一致 |

本轮验证同一 Ubuntu 上不同集群的逻辑数据，未注入提交应答丢失。命令只说明目标快照与原包是否一致。跨主机表转交见第 199 轮。Windows 核验、四种安装器的集成、完整实例跨机恢复均未计入本轮通过项。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| pg248-stage.log | `7fed02a7cd2f1926b4f6a5e55230d8db8f15b442c9d6479a700c4002ca898c91` |
| pg248-tests.log | `d2fee01dba3c987717b492dd858474ef5996f72bbcd3005c75633b9b724dd72d` |
| pg248-live.log | `414a01f84a721b1c87df18821b081954e4a134816314c34559ef28d667592b5e` |
| pg248-live2.log | `28387e0fd5a7c7ea82791369f1b1dc688ab804d55318c75eca45b1a533adda86` |
| pg248-regression.log | `5bdafae17047db7119e9ec316da216deb71d114657b2da7ccf1466160001356e` |
| pg248-clean.log | `6843aee2c70138b19bc61a2411082ac4179b0d272571f272376332b68fea05ca` |

## 249–250 轮 PostgreSQL 18 完整物理集群跨机转交

生产提交 `510e4ea95` 在 Core 启动分支接入 [postgresql-cluster](../applications/RelaxKonOS.DatabaseManager.Design.md#整个-postgresql-18-实例的离线加密转交)。采用独立发布的 Linux x64 Core，未替换已运行的 Server、Helper 或模块。源、目标分别为 Ubuntu 26.04 测试机和开发机上独立注册的 WSL 2 临时 Linux 发行版。两个方向都以非 root 账号执行，PostgreSQL 18.7 工具来自同一 Ubuntu 软件源，未安装到宿主。

- 250 轮 Core ZIP 的 SHA-256 为 `4a6bb58bb5259ac7d75ad03e399133862116851c17d8f8573e52ba49d42fba5c`。两端 postgres、pg_controldata、pg_checksums 的合并摘要均为 `88C55050C9D66109B00E98DB4E970C01658F382E3940804B72A0D908A58FFD43`。WSL 根文件系统归档摘要为 `977d3d9c821d32ac5d1b6d3585f65afed1cac03ac0270363b511b0faa155e691`。WSL 启动提示未挂接 localhost 代理、fstab 挂载失败，实测没有挂载 Windows 系统盘。测试材料通过二进制管道传递。
- 249 轮首版 ZIP 为 `4cb73f96a3b483990b828835243128d4473a90f24b248b77dad70465adfaa7c8`，Ubuntu 到 WSL 的集群 `7723949101702586037` 两次私有启动通过。随后限制顶层布局，增加检查点 WAL、非 root 和损坏页等检查。下表为 250 轮同一版程序的结果。

| 方向 | 源端及目标端两次启动的集群标识 | 批次 | 双端一致的密文大小和 SHA-256 |
| --- | --- | --- | --- |
| Ubuntu → WSL 2 | `7723949887634605588` | `4a5f8444-741a-4156-8d20-a6c2f3386e27` | 133478422 字节，`96fd902e02d45b8a0637114e8999b5172e43a84e0c1c1acab252dbae228697d6` |
| WSL 2 → Ubuntu | `7723950289718075411` | `05c7d294-c9bc-43c0-8290-ea8f248f00ae` | 133478303 字节，`1c9699f29bf7f03c2e5edb9a4a524a366b658d485b12e7def552d8afbc76b330` |

| 应用与模式 | 验收范围 |
| --- | --- |
| DatabaseManager，Linux 离线导出 | 每轮创建 warehouse 和 reports 两个库及非默认 schema。运行中、额外根文件、损坏的数据页、缺少检查点 WAL、符号链接和硬链接均拒绝。回到原始停机状态后导出，密文中未检出测试角色及业务标记 |
| DatabaseManager，Linux 离线恢复 | 错源端、错目标、错批次、错控制文件、错工具摘要、错指纹、错密钥、重复帧、缺帧、截断、尾随数据及篡改均返回 66，未发布目标目录。正常恢复后逐文件核对权限、源控制文件摘要与配置隔离。重复恢复到已有目录被拒绝 |
| 原生启动演练 | [验收程序](../../Tests/PostgreSql/cluster-transfer.py) 只用新配置、私有 Unix 套接字及单账号 peer 认证，检查未监听 TCP。显式停用原业务登录并清除口令。两次启动均检查库归属、角色成员关系、表授权、4,096 行及序列、外键与引用行、视图汇总和索引。停用操作由演练程序执行，生产恢复命令不会改写角色 |
| 回归与清理 | 本地 `--postgresql-only` 通过，含路径拒绝、逻辑转交及 32 项自动备份检查。通过 pg_ctl 复核三对集群均已停机，按唯一注册名和磁盘路径注销临时 WSL，确认磁盘已移除。Ubuntu 复核测试目录、指定工件摘要后清除临时集群、工具、密钥和归档 |

上述恢复不涉及在用实例的在线替换。LinuxSystem 和 LinuxPersonal 未走安装器、HTTP 或受管实例接管流程。WindowsSystem、WindowsPersonal 原生进程不支持此离线命令。未验 MySQL 整库转交、跨工具版本、物理断电、持续复制与 PITR。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| pg249-init.log | `0485f889a33dfdada9a400751c9a7c066b5a4829f41812cc02f74383e43b46b1` |
| pg249-root.log | `0d2a34d6625e6a8c5db0a267a793d21152b8ac94157f3da6c43a92c35110f0e8` |
| pg249-source1.log | `399e6cc71c120078d84220cfe63ac5ad6bda3ecfc7e507451a2e2c13d91c0a72` |
| pg249-dest1.log | `323ddc9916064b1211021e4d85196416c7f54774989a60fc5013707f705fe359` |
| pg249-source2.log | `bfbf7b41412d073ab678eb4b02e1b06ce30e401d4eb1d83ae2d39cd17a9ecae3` |
| pg249-dest2.log | `915cd3c87c403579536368e4eebe7710ea6fe13ec3e010f5b623dd47a2af551f` |
| pg249-wreverse.log | `f279a67032c972c8be5658d0fe9fac59fb12a6e01f0908f7b981db7fb3c265aa` |
| pg249-reverse.log | `741dcf30fe6a18572425c050c0382200a0406b28033195c5a1bf9e52be927070` |
| pg250-tests.log | `d06beb4db16e69cb797bf334162eaba4197428d239c13c8491729c508ff3603c` |
| pg249-wcleanup.log | `33222681381c326e376670c8075995ff63040744664b3d5767bf16c629159df0` |
| pg249-cleanup.log | `4ff66d127f053c255f6aa0a8fc5c6e1b8f6747c1b1ad13ceeb9f8f103e696e08` |

## 251–253 轮 MySQL 8.4 整库双向恢复与 PostgreSQL 回归

[离线整库转交](../applications/RelaxKonOS.DatabaseManager.Design.md#mysql-84-整库离线加密转交)使用共享的分块加密和隔离发布流程 `dd0a2dc1a`，MySQL 生产入口 `d4b804bb7`，双机脚本 `7054d5228`。变更位于 Core 启动命令。两端均运行独立的 Linux x64 Core，未替换宿主 Server、Helper 或模块。Ubuntu 26.04 普通账号及 Windows 开发机上新建的独立 WSL 2 Linux 发行版均使用临时提取的 MySQL 8.4.13 包。WSL 启动时报告 localhost 代理未镜像和 fstab 挂载失败，验收通过二进制管道传输，不使用 Windows 系统盘挂载。

- 第 251 轮完成双向恢复。当时的篡改用例同时缩短了输入，不能单独证明等长篡改被拒绝。第 252 轮 Windows 本地目录测试发现归档内的路径分隔符不统一。修正本机路径转为归档路径的过程，保留对外来反斜杠路径的拒绝。
- 第 253 轮独立 Core ZIP SHA-256 为 `ae35f79f6be50714660acbcf62f2d6f6c4d177eaea9bd3bab059b6129b4e4ffa`。MySQL 工具包为 `67481fd16670f38211e666db57d18340901829493c304bea787fd0e458e8730f`，两端 mysqld 和 innochecksum 合并指纹为 `95FE35FE3D3073753713B030D385F076EBFFD83FF9145119F293076A08B227F2`。下表均使用第 253 轮新建的实例。

| 方向 | 源 UUID → 恢复后两次启动的 UUID | 批次 | 两端一致的密文字节数和 SHA-256 |
| --- | --- | --- | --- |
| Ubuntu → WSL 2 | `b857b204-01ed-11f2-a03e-000c291579c3` → `d80a41b7-01ed-11f2-8462-00155d59f96d` | `15bdfb91-e747-4765-9508-a3de129ed5f4` | 196000043 字节，`423b93d5fa981f4f04d76559807bc23e9233f079909c5a3979ddfb40fa94cf49` |
| WSL 2 → Ubuntu | `ba7e008e-01ed-11f2-9e15-00155d59f96d` → `e4700f8c-01ed-11f2-8c0f-000c291579c3` | `803900fd-a1eb-4392-900f-f6aa0a32dcb5` | 196000340 字节，`381dca3029156982056f23950d1dd19ea37b5d6618bf1050278a4c01d6b226bf` |

| 应用及模式 | 实测结果 |
| --- | --- |
| DatabaseManager，MySQL Linux 离线导出 | 源端检查运行中实例返回 66。慢停机后固定清单，移动一张表的物理文件后按原清单导出被拒绝。损坏 InnoDB 页、符号链接、硬链接均拒绝。复原后清单摘要与之前相同 |
| DatabaseManager，MySQL Linux 离线恢复 | 错源、错目标、错批次、错清单、错工具、错指纹、错密钥、等长密文单字符变更、仅保留首帧均退出 66，没有发布目标。完整包成功，重复恢复到相同路径被拒。核对目录与文件的 0700、0600 权限，源 UUID、服务器密钥、CA 私钥及认证私钥隔离 |
| MySQL 原生启动 | [复验程序](../../Tests/MySql/README.md) 在新配置下禁用 TCP 和 X Plugin，使用私有 Unix 套接字及另外提供的测试凭据。首次启动轮换管理员口令并锁定原应用账号。两次均核对 shop 库 1,024 行、外键和关联记录，reports 库视图、汇总及索引，授权、角色关系与三个 CHECK TABLE 结果。生产命令不启动服务或修改账号 |
| DatabaseManager，PostgreSQL Linux 离线回归 | 共享逻辑修改后再次执行 Ubuntu → WSL 2，批次 `b01a21f0-c8db-4ad8-b0d2-47947668e059`，密文 SHA-256 为 `a34a11148b44e4fe80b89e240cc83670b41a5eef93f87fae2420c82aeb9ef382`。源端及两次隔离启动的集群标识均为 `7723953650152086474`。原拒绝路径、停用旧登录、保留数据及权限检查通过 |
| 回归与清理 | Windows 本地 `--mysql-cluster-only`、`--postgresql-only` 通过，含 32 项自动备份检查。宿主 MySQL、Server、Nginx、Squid 的 MainPID 均与测试前相同。核对临时进程停止后，清除 Ubuntu 专用目录与凭据，按注册名和磁盘路径注销本轮 WSL，并核查磁盘移除 |

范围限定为受信任、同工具版本的停机数据目录。LinuxSystem、LinuxPersonal 未经安装器或受管接管验收。WindowsSystem、WindowsPersonal 不支持直接执行该 Linux 命令。未验 Oracle Noble 受管构建、在线切换、复制、断电、跨工具版本和自动凭据轮换。

| 本地 artifacts 日志 | SHA-256 |
| --- | --- |
| my251-engine.log | `25192f6e1759a2a68e06cb96fd2f00819df053facb11cc5dcc8b4a779f27edaa` |
| my251-source1.log | `a57a6a106bef419cf4c1178c0e3c0b6b16675e24ff4ebb95ada985b7f8169403` |
| my251-dest1.log | `08ac24e06587e4924d6130383ffb2092b6dc9a0047230e851c30ef06a7596960` |
| my251-wreverse.log | `9b7b68d2773aca95e6ba4b94282650b24e6bf8307532cbda10da627a02a36d79` |
| my251-reverse.log | `d52a6299712b4514b49a752563f0db2323c5a06e96615fc07fe6cfe717689cd3` |
| my252-tests.log | `550b2fc75a3d670ccc12759e8632496cc3b54b4bcf8b72441e8015e085f49033` |
| my253-tests.log | `f9b972aad5dce818095f91dc9cf81b770032c4cf74e3c24a33aa12d7cfd7acb3` |
| pg253-tests.log | `5bdafae17047db7119e9ec316da216deb71d114657b2da7ccf1466160001356e` |
| my251-source3.log | `30678e1786e5effa4c19f690dc0918c04d7389a43e139b65348574b3ea90af81` |
| my251-dest3.log | `ed3f9e8b3df96f228a683384b5efeb5b666a6be182fddf34f15f6dc0dedc2def` |
| my251-wreverse253.log | `a29a1e79a276e16b1c317872b7bcfe21abc50fe6f9c85c6dfde89129b0a7a2cc` |
| my251-reverse253.log | `9652888aa6558d2b2160aa7aaf7133437378d90ce1cacac5abf1a4b5631fc431` |
| my251-pgsrc3.log | `850a99e96880d078137712e1729e930f1954d2d76381387fbdee8a34db1ca646` |
| my251-pgdest3.log | `8840a0d5195b41f52e36a63b4fe41b66240f4b5505e7ebe7253ec3887d9c782d` |
| my251-wcleanup.log | `9889076e29501d488301f28e1bc57dce959b3c2d290753abe2a8584acf5f078c` |
| my251-cleanup.log | `0d19e267729a6ef6b621a77086d3505a08e1e69359228aa3d6757c6ceb6fac2c` |

### 254 版 · Firewall 部署引用与 UFW 原生规则

生产提交 `b34a8c756`。本轮变更在部署器，使用[独立验收脚本](../../Tests/Deployment/run-ufw-ownership.sh)和[断点检查](../../Tests/Deployment/ufw_ownership_live.py)调用生成的 Linux 启动器中完整的 apply_firewall_choice 函数。测试提供安装身份、端口、选择项和结果输出函数。未重新安装 Core 或 Helper。

| 模式 | 实测和边界 |
| --- | --- |
| Ubuntu Linux 系统版 | systemd-nspawn 独立根与网络，仅有 lo。真实 UFW、iptables 和 ip6tables。停用不启用，外部拒绝不改写，同名外部放行只复用。双栈创建，重复修复引用去重，两个模拟安装 ID 共享，插入无关规则重排后先释放一方不改现场，最后释放只删除原创建对象。 |
| Linux 用户版 | 安装器没有 UFW 管理入口。未在本轮重装。 |
| Windows 系统版、个人版 | 本轮未修改或实测。Windows 自动规则归属仍待接入。个人版整机复验需桌面 UAC。 |

- 双栈写入和删除完成、回执更新之前中断 Python 进程。下次显式操作按现场结案，原生文件不发生第二次改写。第二个端口发生漂移时批量释放在写前终止。权限过宽的记录被拒，丢失台账后不能按随机注释认领。
- 仅 IPv4 写入后中断，254 版保留未决状态，添加与删除重试均不改现场。此时单栈放行仍存在，尚需独立恢复。未覆盖应用内规则和策略变更、独立管理通道或断连恢复。HostGlobal 与部署责任记录未打通。
- 宿主两份 UFW 用户规则文件摘要和受监测服务主进程号保持不变。临时根随测试销毁。日志 `artifacts/fw254-run6.log` 的 SHA-256 为 `2a7e50afe3b0a89f320478d79d1a190f73229d34c53bd2e5850353a3d9b87cf5`。本地部署分支 8 项、探针 3 项、监听地址和启动器生成一致性检查通过。

### 255 版 · Firewall 安装器双栈写入中断恢复

[Linux 系统版验收](../../Tests/Deployment/ufw_ownership_live.py)在 254 版相同隔离条件下运行，改用 SIGKILL 终止写入者。恢复进程由生产部署器在首个原生变更前启动，测试只在指定语句之后插入终止指令。未修改 Server 或 Helper，未整机部署。

- 空规则集首次添加和已有多条规则时添加，均在写完 IPv4 后中断。无需第二次调用，单栈放行已撤回。多规则测试核对两份 UFW 文件字节与原值相同。
- 在目标后再放一条外部规则，释放时只删完 IPv4 即终止。独立进程恢复原顺序、两份规则文件及安装引用，双栈目标均在。另在双栈完成、未落回执时中断，下一次显式请求核对完成，未重复修改。
- 负向用例在首族写完后另插一条模拟管理员规则再终止。补偿被拒，保留两条 IPv4 规则和 adding 记录。后续添加和释放均被拒。测试根已销毁，宿主 UFW 两份文件和服务主进程号未变。`artifacts/fw254-watch3.log` 的 SHA-256 为 `46ef9017d51eb52e40ecf1bcce52497ee778e17d102bd29c680e8bdbbc507a9d`。
- 未验证整机掉电、同一控制组全灭、原生工具执行中途退出或断连后的管理通道。本轮只涉及 Linux 系统版部署路径。应用内规则和策略执行、两种 Windows 模式均未据此判通过。Linux 用户版无此部署动作。

### 256 版 · Firewall 的 Windows 系统版部署归属

生产提交 `272297a7a`。在已核对主机身份的 Windows 11 Home 虚拟机 nanami 上，用 Windows PowerShell 与 pwsh 各跑一次[隔离验收脚本](../../Tests/Deployment/WindowsFirewallOwnershipLive.ps1)。两次从生成的启动器载入正式 Get-StateField、Apply-FirewallChoice 和 Update-ServerFirewallReference。采用两个临时安装 ID，双栈独占临时端口，无监听。未安装 Core、Helper 或更改配置文件的启用状态。

| 路径 | 结果与限制 |
| --- | --- |
| Windows 系统版，当前网络 | 连接的是 Public，防火墙在该配置上已关闭。真实添加入口返回 disabled，未创建记录。未验活动网络实际放行。 |
| Windows 系统版，本地存储 | 直接调用部署函数写入未连接的 Domain，再测 Private 与 Domain 组合。新增和重复修复、不同配置拒绝、共享引用、两次显式释放、旧名称同组外部阻止规则保留均通过。 |
| Windows 系统版，异常现场 | 在移除未结案状态下删除本地测试对象，下一次请求核销。模拟创建未确认、删除归属记录均不能据名称移除规则。外部修改地址过滤器后重新申请或移除均拒绝。未模拟并发外部写入。 |
| Windows 个人版 | 未操作虚拟机桌面，未验 UAC。个人版规则逻辑未改。本地选择分支测试通过。 |
| Linux 两种模式 | 本轮仅变更 Windows 启动器。Linux 系统版见 254–255 版，用户版没有部署防火墙操作。 |

每次结束均清理了测试规则、临时注册表键及上传脚本。日志 `artifacts/fw256-final1.log`、`artifacts/fw256-final2.log` 的 SHA-256 均为 `c00cf0c218338aaa7cefee019cf6f2bf3ef914e1c0b4316c8a2435ccb3dcbbd3`。本机 [Windows 选择分支](../../Tests/Deployment/FirewallChoiceChecks.ps1)及启动器生成一致性检查通过。以上结果不涵盖应用内条件写入、管理路径断连或整机卸载复装。

### 257 版 · Docker 引擎退出后人工核实与卸载解锁

生产代码 `395855c0c`，私有引擎与双端复验 `bc176e486`。本轮涉及 Core 操作台账、原生连接、HTTP 端点与共享协议，使用匹配的 Server 和 Helper 全包。Linux x64 包 SHA-256 为 `ac2fc1253a3d6761848abcdd1377ffdcc69effff0a0824efddf4eedfe0050e25`，Windows x64 包为 `c3d145046a75dd7e24df2b32657d782d7703d947472836b9e2bc41d7821416a7`。

| 模式 | 验收范围和结果 |
| --- | --- |
| LinuxSystem | Ubuntu 私有 systemd-nspawn，独立网络、存储及 Docker。分别运行[直接监听和 systemd 激活](../../Tests/Server/run-container-interruption-linux.sh)的 `--private-resources`、`--private-engine`。两种方式都验证引擎仍存活时拒绝、原进程退出后核实、再次更换引擎后拒绝旧评审、当前状态改变后拒绝旧评审及伪造结果拒绝。宿主受监测服务主进程号未变。 |
| LinuxPersonal | [临时 HOME 的认证安装](../../Tests/Deployment/linux_user_stateless_acceptance.sh)通过 6 次 PAM 检查。[列表、评审、提交](../../Tests/Deployment/linux_user_authenticated.py)均为 403。11 类 Docker 未决记录逐项阻止清空。保留重装后原身份不变，确认清空再装后身份变更。 |
| WindowsSystem | Windows 11 Home 虚拟机 nanami，回环安装 `rki-59c5e65563217753345a7a86538cd003`。[一次性普通账号测试](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)使用 `-ExerciseMissingDocker`。未登录列表 401。登录后没有本机引擎，三个接口均返回 503 与 docker.operation_unavailable。缺失 effect 的请求被拒绝为 400。Core PID 不变，Helper 在运行。已移除账号与配置文件，按安装 ID 和程序摘要核对后清空卸载，无残留进程、服务、安装根或上传目录。未验 Windows 引擎实际变更。 |
| WindowsPersonal | 仍需非管理员桌面和专属 Helper 的 UAC。未执行本版整机验收。 |

[原生断点](../../Tests/Server/container-interruption-live.py)通过 SQLite 触发器阻断引擎确认落盘。容器改名后再被外部改名，返回 diverged。新建卷被外部删除，返回 unchanged 和 absent，前后修订相同。核实前离线清空检查退出 66。拒绝未确认提交。原设备确认后只结案，原操作号回查与重复提交均返回 resolved、success=false。外部容器名不变，卷未被重建，全部结案后清空检查退出 0。原效果吻合时仍按 expected 核实。未覆盖物理主机掉电、原生资源不可读、权限受限的进程证据或已保存引擎确认但无法完成回读的情形。

[桌面应用模型及 SDK](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/DockerResolutionLiveChecks.cs)的操作号为 `9bbe7df4-bd04-40ef-976f-ffac07a53a9a`，[Android 模拟器](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/docker/DockerResolutionLiveTest.kt)为 `787354ed-26f0-4cd7-afba-bc6171edeafd`。两端分别经临时隔离测试通道登录。各自提交改名后由独立测试进程改成第三个名称并重启私有引擎，核对差异警告和现场名称后确认。检查原生容器 ID、外部名称、每次仅增加一条操作记录及无未决项。Android 接管后桌面查对方回执被拒。模拟器已结束。未测实体平板。服务端 `--docker-resources-only`、桌面 `--docker-inventory-only`、Android DockerResource 系列 49 个单元测试及隔离仪器测试均通过。

| artifacts 下的复验日志 | SHA-256 |
| --- | --- |
| dock257-turn1.log | `03dd9870ddcb2dcedc589a08c57192126e6320f720849402cca74cd04bcbf24e` |
| dock257-system1.log | `f1b78392b69559ebf108b43c5c072329c292ee6e597fcc1edefd1ff1a67d1dd2` |
| dock257-cross1.log | `50d041799306d10c33954a3c26ce692f883c6afec6842e5bd3c78fa4c2e1a0bd` |
| dock257-user2.log | `d669c162e1bd0abd9610df68028c97f397ea3e6f8986889f947d3e50d5ba2a92` |
| dock257-win.log | `e10fb745da9b57db5eebde8aa0aaaa02942efc622131100f358634e9a938ed55` |
| dock257-win-clean.log | `8a12d35ddfae6089697352ae504bad1b399a81eacc3096a87beb8b6567530823` |
| dock257-tests.log | `321a97eb1f48ed388dd39a5fe955d5e49373b42b4257214744a846f139a40a37` |
| desktop257cross.log | `2c3f8c18107f29bb75cf1f3b3278194ca5de60505564879e19875f50a88d0b1f` |
| and257.log | `16057de72794cda0c6af66ee302838a996ba10fcb0578e0c3f73fb3d90d2a9dd` |
| and257-apk.log | `b776636cbf4d867a09f4fce350e6a5cbafc9214bf2b82e6ac4629bd601a48eb8` |

### 258–259 版 · Docker 独立插件卷

服务端改动涉及 Core 注册的 Docker 写入端点、原生读取和共享协议，采用完整 Linux x64 Server 包内的 Core 与 Helper。使用 [隔离脚本](../../Tests/Server/run-container-interruption-linux.sh) 的 `--private-volumes`，私有网络、Unix 套接字和数据根。宿主现有服务 PID 保持不变。

| 安装模式 | 本次证据与边界 |
| --- | --- |
| LinuxSystem | Ubuntu 私有 systemd-nspawn，真实 Docker Engine 和 [测试卷驱动](../../Tests/Server/docker_volume_fixture.py)。测的是系统版组件与原生插件协议，未重装宿主。驱动只维护内存元数据，未挂载真实存储，未验证跨主机写入或远端数据恢复。 |
| LinuxPersonal | 本轮未部署。257 版的权限拒绝结果不能证明有权访问插件卷。 |
| WindowsSystem | 本轮使用 Windows 桌面客户端连接 Linux。257 版虚拟机缺少本机 Docker，未验 Windows 引擎写入。 |
| WindowsPersonal | 仍需在非管理员桌面确认专属 Helper 的 UAC，未复验。 |

258 版初测失败。插件创建返回 201，挂载点为空、创建时间为零，终态写入故障用例预期 503 却得到 200。259 版在同一连接回读完整详情，关联实例标签后保存引擎确认。未授权、大小写不符、未安装、未确认与评审后换驱动均未写入。

[中断用例](../../Tests/Server/container-interruption-live.py)阻断终态写入，收到 503 后强停 Core。未决密文中没有明文驱动、卷名或测试标签。停服及停用模块时清空被阻止。重启后按原号查得成功，重复提交没有再次创建，清空检查恢复为 0。原生时间戳变化后旧删除评审返回 409，重评后删除两次提交只触发一次移除。

联调时给隔离脚本传入第 4 个参数，使用 [两端驱动程序](../../Tests/Server/drive_nginx_handoff.py) 连接隔离目录中的临时通道。Windows 桌面通过生产 SDK 评审、创建并查询 `rk-shared`，独立检查 `rkfixture/global`。隔离引擎再次更换进程，Android 只读平板模拟器经生产仓库和 Compose 界面选卷、看到插件风险提示、确认移除。引擎与插件均为空，插件记录一次创建和一次移除。两端各自完成容器改名的未决核实，桌面读取 Android 操作被拒绝。未进行实体平板插件卷测试。

Server Docker 资源组、桌面清单与三语确认框通过。Android DockerResource 与 OperationCenter 共 55 项单测通过。桌面确认框使用测试替身验证提示、取消及实际提交的驱动，真实引擎创建走 SDK。以下为本地 `artifacts/` 日志及安装包 SHA-256。

| 证据 | SHA-256 |
| --- | --- |
| linux-x64 Server 258（初测失败） | `7f658d074000f9c3d08d2477f483c88290f3fc506fb7afe52bc6b4b2d553a27a` |
| linux-x64 Server 259 | `a5645f0d02f326416a3a62f126f2e8e10f3ce393a23996dcfeba9b446a398a61` |
| dock258-driver1.log | `a20bb9e7fee3cfd3a6f55c82f76400e4627bcb5db7d510ff60428d956b9e49e9` |
| dv258-shape2.log | `ddad082bbc65d030cebc7e23e4c78ed6edde474dcce9d94477fb46cd313ba242` |
| dock259-driver1.log | `05a9265df59486a237c890f1aa081ba4dd97d33bd9aafc8ccdc0ffc1cc5cbeb4` |
| dock259-cross1.log | `d5c12f510ac34856c5a7d1b53247a12d9c387efe3c44ce0df07f6c08f28ad894` |
| dock259-tests.log | `92cdcf8e34e5fa674b17652c5692c1b5afb01270e55e0ca8e5dce8ac41e0ed71` |
| desktop259.log | `c16103f76e734b7967628ba89ba17ee1fed3da16d9a4f1f813e50f9c449ae92c` |
| modal259final.log | `7accc177dbd57a1a92b27d3fce23372b4b20c758a3ef9761312ba0f0c432e0cc` |
| and259.log | `4737e2bbf30ea2cb763afc8ce0499de4edc9f5b64c5f3d7e54c3fb57439119a4` |
| and259-apk.log | `e715a9a3ca2a3c27e8bae180d6c3f29d10b86efc7d51b49e5a02d06a6a6a46f7` |

### 260 版 · Docker 独立镜像构建、跨端使用与第 40 版宿主库

改动涉及 Core 原生写接口、共享合同与宿主库迁移。使用完整 Server 发行包，未更新 Ubuntu 宿主的常驻安装。桌面和 Android 仅上传本地 tar，旧服务器目录构建入口仍返回 404。当前支持无联网的单阶段 Dockerfile 和固定输出标签。未验联网、多阶段、跨架构、宿主掉电、并发外部抢写标签以及真实文件选择器操作。

| 安装模式 | 结果与边界 |
| --- | --- |
| LinuxSystem | Ubuntu 私有 systemd-nspawn，真实 Engine、独立存储与网络。构建、流内失败、丢失应答、原生核对、停用保护、两端联调均通过。另在私有 systemd 启动环境安装系统版。12 类未决操作均在停服前阻止清空。保留 Guardian 时工作负载持续三个看门狗周期，保留或清空平台数据后重装均能重新接回原工作负载与 Agent。停服后操作、目录或内容变化阻止清空，恢复安装身份。最终六步清空完成。 |
| LinuxPersonal | 一次性 HOME。登录后构建评审、提交、原号读取均在读取内容前返回 403。12 类未决记录逐项阻止清空。保留重装后身份与书签不变，删除书签并确认清空后身份更换，独立密钥及加密书签仍可恢复。未发起引擎写入。 |
| WindowsSystem | Windows 11 Home 虚拟机 nanami，回环安装 `rki-a6ca314468f33e3450cba15d3f5fa1d4`。匿名回查 401。普通账号登录后本机没有 Docker，构建三接口返回 503 和 `docker.inventory_unavailable`。首次断言误用人工核实的错误码，核对 [DockerModule](../../RelaxKonOS.Server/Startup/Modules/DockerModule.cs) 后修正并复测。人工核实三接口返回 503 和 `docker.operation_unavailable`。Core PID 未变，Helper 持续运行。已删除临时账号与配置文件，核对安装 ID 和程序摘要后清空卸载，服务、进程、安装目录和上传包均无残留。未验 Windows 引擎实际构建。 |
| WindowsPersonal | 本轮未执行，仍需在非管理员桌面确认专属 Helper 的 UAC。 |

#### Docker 构建复核

- [私有引擎脚本](../../Tests/Server/run-container-interruption-linux.sh) 的 `--private-resources` 运行[构建与原生资源回归](../../Tests/Server/container-interruption-live.py)。拒绝目录穿越、远程源、缺失本地基础镜像、未确认、评审后替换内容与同名标签。核对实际 COPY、入口命令、唯一标签和上下文标记。终态写入失败返回 503，强停 Core 后未决密文不含 tar 内容及明文目标。清空预检退出 66，禁用模块和镜像删除被阻止。重启后按原号查得成功，重复提交返回原回执，允许清空。另一次阻断引擎确认落盘，人工确认当前镜像后返回 `resolved`、`success=false`。
- `--private-builds` 单独验证缺失复制源时的流内错误与真实 RUN。首次嵌套 runc 无法应用 cgroup 设备过滤，构建被拒。复测仅为该隔离模式添加 CAP_BPF，禁止绑定客户端通道或宿主引擎。使用 Ubuntu x64 自带的 true、加载器和 libc，无网络执行 `/bin/true` 并回读最终命令成功。宿主现有服务 PID 未变。
- `--private-volumes` 配合临时客户端通道。桌面构建命令选取测试 tar，经生产 SDK 提交。引擎换代后，Android 只读平板模拟器使用清单里的完整镜像 ID 作为 FROM，核对 Compose 确认框并提交。独立检查两个镜像的标签和摘要标记，第二个镜像同时包含桌面及 Android 写入的环境项。构建回执恰好两条，未决为零。容器改名人工核实、回执隔离与插件卷交接回归通过。
- 本地通过资源、宿主库、路由授权、Compose 恢复、引擎控制五组测试，模块停用检查包含新增的未决与完成记录。桌面验证取消、RUN 提示及单次回查。Android Docker 与操作中心 165 项通过，零跳过，隔离 APK 及仪器包编译通过。Windows 临时目录 PowerShell 预检验证 12 类 Docker 未决操作，未操作开发机的现有安装。

以下文件名对应本地 `artifacts/` 日志及发行包，摘要均为 SHA-256。

| 证据 | SHA-256 |
| --- | --- |
| linux-x64 Server 260 | `6cfae330f90604026d6b56242441d54f25531ce8c4e98454f5102100295b5bbc` |
| win-x64 Server 260 | `af1b3b93b7cac1bcdfe22bc1fdeb5113926e49bb9b5b73880fe38ddeb98bac9a` |
| dock260-build1.log | `2e81e359286e0ba61cc083365c344faf410e3f0e6b7f0b2f431b78d75f4191fd` |
| dock260-run1.log | `562747f794c11c3a07ff9dae8df3f317151da586653a88fc56ecc3cb35835131` |
| db260-probe-run.log | `6db922ee1b2eb1a1c7f09de02a3f09d6e64000458652c649a84b6e17c414a885` |
| dock260-run2.log | `63b35616369847cd3f416fecb9ac977d3c572217800fe335bc50678106cee84c` |
| dock260-cross1.log | `8f12db7d7bcf5f596e6cd7cb97c900f387fda4aa6f516b524943f93aec10c516` |
| dock260-guardian1.log | `161dd7805eece6bb2288b07840b6004a9d5f4cb267f5f8945bfe67810cb3773f` |
| dock260-user1.log | `e582526ff90ed794923a8cf76e30bb22dc39cb8b0b269f91eaf5bc48e9f10027` |
| dock260-win-check.log | `aa2647c58312fa8e4eba5221ed4af05a2de891a63b6eb459ca935ebf99b771ad` |
| dock260-win-check2.log | `a115798d22de698afbb1260b2c4fa5e384d4e527d6b69f197d9172261f77a4fb` |
| dock260-win-clean.log | `ddd149581eb8c639ae9a5f177e05e6de8d89151a32177dd5aadf23dbb8edfe28` |
| db260-win-check12.log | `9b2945983468ec1e625824f1da31f93babfdba45950e5f391bfe11062d81a820` |
| db260-docker-resources.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` |
| db260-host-storage.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| db260-docker-compose-code.log | `4f66959f7a4e48a83955153c1dd5fbb3f4d72df285b33ae58d06162e879c3f78` |
| db260-docker-reviewed-recovery.log | `946655e01add6a1f6bf08441634851538cdb95ebd95ba8e503c0e45704acfc5e` |
| db260-docker-control.log | `ca98d42ffb19e509987762404e2afd21f0924b613814c9a23a561431c2b16859` |
| db260-module.log | `c6d691f2fa5269731c35a3aef444837a2d016696bfed1fc0bb55d8b27b6a2af2` |
| desktop260cross.log | `9dbde6f05f74d4de89bc0f4a935a28c4785f57863f6c36202f9e8e71448d5e41` |
| and260-final.log | `411740538d90526209ca25aa923217c704f3a5a3cbdeb94c25d83b5bd52ec8df` |
| and260-apk.log | `9956d1cbee2db2f2bfa8cc5639b9966c34e8ee4e925f6a2d5a4345df5d429743` |

### 261 版 · Firewall · Linux 系统版 · 2026-12-27

- 因 Core 注册、评审、Helper 和共享 IPC 同时变动，使用完整 linux-x64 Server 包 `0.3.0-dev.stateless261`，SHA-256 `b9975a3984eb031c1628fd2294a9a3bed637ff1a0a7f8f95ac1fe118cc8db36d`。在 Ubuntu 上运行 [systemd-nspawn 验收](../../Tests/Server/run-squid-systemd-linux.sh) 的 ufw 场景，非 root Core、独立 Helper、PAM 和真实 UFW，私有网络只连接另一个网络命名空间。宿主既有服务 PID 未变。
- [测试脚本](../../Tests/Server/ufw-systemd-live.py)验证无执行器时阻断、混入额外字段和十二个旧指令拒绝、旧状态路径下线、外部重排使旧修订失效。首轮隔离根文件系统缺少 sudo 配置，提权返回 500。复用已有的 sudo 与 PAM 测试配置后，重跑通过。不提供控制台时无评审票，未专属提权返回 403。对单一 IPv4 源的 TCP 18185 先新增 allow，再改 deny，最后删除，三次均 Verified。同号重放与 GET 返回相同回执。
- 真实删除 TCP 18183 的 allow 后独立对端发现模拟管理端口中断，guard 自动恢复，UFW 两份规则文件与原始字节一致。三项复查通过，重启 Core 与 Helper、重新登录仍能查到相同 Restored。合成未决行阻止停用模块启动，结清后路由消失。该端口是隔离监听器，未切断 SSH 或实际 Core 端口。未覆盖 Windows、Linux 用户版、全局策略、IPv6 写入及客户端联调。
- 本地 Server.Tests 的 firewall-read-only、firewall-reviewed-recovery-only、firewall-boundary-only 通过。中断矩阵使用测试执行器。设备记录 `artifacts/ufw261-two.log` 的 SHA-256 为 `5ea9efc631f2112ec65081f71fb40b3627a55db16c86030f4be846a06cbf0d06`。

### 261 版复验 · Firewall · Linux 系统版 · 真实 Core 监听和双进程退出

同一发布包。仅修改 [ufw 场景](../../Tests/Server/ufw-systemd-live.py)，保留回环 API 作为验收控制端，另将 Core 的真实 Kestrel 监听绑定到隔离 veth 的 192.0.2.1 端口 18183。独立网络命名空间回查 GET /api/v1.0/firewall/rules 返回 401。未接宿主网卡或变更物理机防火墙。

1. 安装器仍引用目标端口时不发票。独立控制台批准移除 18183 时，评审另一条 18181 规则得到 409。完整重跑三次 Verified、真实 Core 监听断连自动恢复及重启后查回执。
2. 再次移除 18183。在原生文件已经移除规则且独立回执仍为 Unknown 时强制终止 Core 和 Helper，原调用断开。两进程均未重启时，独立控制台已记录同号 Restored，规则文件还原，三端口探测为 100。此时 Core 已退出。
3. 关闭独立控制台并重启 Core 与 Helper，真实 API 恢复 401，操作查询仍为 Unconfirmed。用相同配置新启控制台后，只读查询核对持久回执并通过新探测，得到 Restored。同号提交只返回原回执，三端口探测为 101。宿主原有服务 PID 未变。
4. 先使用模拟监听器验证双进程中断，再换成上述真实监听。未模拟整机掉电、控制台本身在变更中崩溃或管理客户端通过断开的 TCP 会话提交。另通过 Server.Tests --observations-only 的权限、评审和 HTTP 恢复回归。

| 本地记录 | SHA-256 |
| --- | --- |
| artifacts/ufw261-loss.log | `dac6ef60027add9a5cf0231798bf31d546cea321da25d0aecaddbe048555a98c` |
| artifacts/ufw261-listener.log | `eb675c1f886acd3805c88da27754c0532e378da08c3dd1131d33446f7ec8a6f9` |
| artifacts/fw261-obs.log | `982d3bf24d40012493dfe5c170ab37df54e399d904baa5c37ea1b68870cfd852` |

### Firewall · Linux 系统版 261 · 桌面与 Android 模拟器交接 · 2026-12-27

复用本节前述 SHA-256 为 `b9975a3984eb031c1628fd2294a9a3bed637ff1a0a7f8f95ac1fe118cc8db36d` 的完整 linux-x64 包，应用及测试端有改动，本轮未更新服务器端。Ubuntu 隔离 systemd-nspawn 中运行非 root Core、Helper、PAM 和 UFW。客户端经仅操作员可访问的 SSH 流连接私有 Core，探测对端使用独立网络命名空间。全程不修改宿主防火墙。复验入口为 [ufw clients](../../Tests/Server/run-squid-systemd-linux.sh)、[客户端交接驱动](../../Tests/Server/drive_nginx_handoff.py) 的 `firewall=True` 与 [独立探测](../../Tests/Server/ufw-systemd-live.py)。移动端准备与验证要求见 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。

| 阶段 | 操作号 | 结果 |
| --- | --- | --- |
| 桌面 SDK 创建放行规则 | `3d8bf6c1-56df-47b6-96d4-e92ff88c5293` | 专属提权，提交与查询同号 Verified。对端成功连接 TCP 18185 |
| Android 接管并修改为拒绝 | `e1773788-111a-461a-97b0-861951c5e794` | 跨设备查桌面回执返回 403。独立检查 UFW 显示 DENY 且对端连接超时，随后批准移除 |
| Android 移除规则 | `40ca9eba-89f4-4b97-a321-030d92f19633` | 使用旧规则和新集合在本端被拒，未分配操作号。新规则身份移除成功，未决记录清空。原始规则文件逐字节还原，端口受默认拒绝保护 |
| 桌面失去控制权 | 无新操作 | 可观察移除结果。查旧回执、新预览、使用仍持有的旧评审提交均被拒 |

代码核查发现 Android 仍依赖退役的独立状态读取，已从生产网关移除。跨设备回执测试最初误期望 404，按服务端的归属拒绝改为严格验证 403。先完成放行和移除两步交接，再增加中间动作变更和独立拒绝探测。桌面 `--firewall-only`、Android 防火墙 33 项单元测试和 15 项 Compose 测试通过。扩展交接后重跑同一隔离启动内的自动恢复、双进程退出和未决记录停用保护，宿主既有服务 PID 未变。

仅覆盖 Linux 系统版后端、桌面 SDK 和 Android 独立包模拟器。真实网络请求通过客户端服务层，Compose 交互测试使用受控数据。未使用实体手机、Windows 或 Linux 用户版后端，未验证全局策略执行。

| 本地记录或产物 | SHA-256 |
| --- | --- |
| ufw261-clients2.log | `fb1533058b3d38a58a72ba065fe9ac189123b0f2c771b03a92992db758d91b46` |
| ufw261-clients3.log | `af75d3586172609f34ce16fc719a42dcff1f7ebd7eee3cd36d71fe2a450887ea` |
| fw262desk-reg.log | `94c68c30178bdee62e716c423d50b34f9b362bbf8f74066b276077ed7c28cc33` |
| andfw-apk.log | `aa275386e701fa4761c2b15754135e305c0513a37c777cab987cc9fc48b35176` |
| fw262ui3.log | `f76202ca45863066fd6cee3b4720e8ad4a2b5b21166fc8362ef7ad00132a2a88` |
| app-debug-androidTest.apk | `abc9ecc150785ad35eb4da841088c574eb62cad47d094057d47cd456ebae4cff` |
| app-debug.apk | `852287a3d942eb508f2f063012d43e5699ec82a37ee496766509fba2de75933b` |

### Docker · 262–263 版多阶段构建 · 2026-12-27

共享评审协议和 Core 构建路径变更，使用完整 linux-x64 Server 包。263 版包 SHA-256 为 `ad75e270df660c917b3ad1cbcda856b10dc0b8cde768380d372ab018d4fc8081`。Ubuntu 上使用独立 systemd-nspawn、私有网络和独立 Docker 存储。宿主原有服务 PID 未变。262 版实测三阶段构建进入 reconcile。独立样本证实经典引擎每阶段都返回一次完整 ID，原实现拒绝第二次确认。263 版按阶段数核对，只取最后一次与标签和上下文标记比对。

| 模式 | 结果与复核 |
| --- | --- |
| LinuxSystem | [隔离入口](../../Tests/Server/run-container-interruption-linux.sh) 的 `--private-builds` 与 [原生断言](../../Tests/Server/container-interruption-live.py) 通过。三阶段按名及序号复制，导出容器检查两个文件的字节、中间文件与变量隔离。拒绝缺失或带 ONBUILD 的中间基础镜像、未知阶段、重复选项。旧目录接口 404。末阶段失败返回拒绝，重复提交复用原回执。离线 RUN 成功。Core 强停、密文未决记录、停用及清空保护、原号重读、丢失确认后的核实均通过。 |
| LinuxSystem 跨端 | `--private-volumes` 配合 [交接驱动](../../Tests/Server/drive_nginx_handoff.py) 的 Docker 模式。桌面 ViewModel 经 SDK 上传两阶段归档并逐项核对确认文案。Android 模拟器通过真实 PAM 登录，以桌面镜像完整 ID 和阶段别名继续构建。原生检查两份标签及上下文标记、桌面环境变量继承、Android 新变量只在第二份成品出现、两条回执均无未决。另核对插件卷交接和改名核实操作的设备隔离。 |
| LinuxPersonal | 263 版登录后确认评审、提交和原号查询均在读取归档前返回 403。未调用引擎。 |
| WindowsSystem | 本轮未测。260 版覆盖缺少引擎，尚无实际构建结果。 |
| WindowsPersonal | 待非管理员桌面确认 UAC，未复验。 |

服务端 `--docker-resources-only`、桌面 `--docker-inventory-only` 和 Android Docker 单测 157 项通过。客户端使用 262 版构建产物，263 版只修订服务端确认处理与测试。移动端步骤见 [Android 验证文档](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。本轮未验实体手机、真实文件选择器、联网构建和断电。

| 本地记录 | SHA-256 |
| --- | --- |
| dock262-multi.log | `9e0485ff0b199097334ed42afd6416949dbd695e4db81ba65379fd519f3c1849` |
| dock262-sample.log | `21ee79e2e799b0d0833574fad7b1bc0f652094acdda35f785b29f887c260636c` |
| dock263-resource.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` |
| dock262desk-reg.log | `baa677798c54b5c76fc2215f2fdd16913bfce8201dfe5cef26e43c2a1aaa33c6` |
| anddocker262-apk.log | `d655b7be3130207a7b9af99678a4eb5cef02041746f6c6519174815d0d8cecf7` |
| dock263-multi263.log | `6775f883276de439df743f151b0c495003c360c5cd220fb718302660ed6cbdf1` |
| dock263-cross263.log | `a4b59e7b20825a59ae0ea012f62d74c55f0935e759a10dddfa7d6dbc21067d06` |

### Docker · Linux 系统版 263 · 插件卷数据读写 · 2026-12-27

复用上述 Linux 发行包，未更新生产组件。使用 [隔离引擎入口](../../Tests/Server/run-container-interruption-linux.sh) 的 `--private-storage`。此模式只允许固定离线工作负载，不接入客户端目录和宿主 Docker 套接字。测试使用 [VolumeDriver](../../Tests/Server/docker_volume_fixture.py) 的私有本地目录和独立创建时间记录。[验收程序](../../Tests/Server/container-interruption-live.py) 在 Core 创建与移除之间用原生 Docker 操作两个容器。

1. 关闭终态写入时强停 Core，检查未决密文、禁止停用与清空。重新接回后只调用一次插件创建。
2. 先取得删除评审，再从无网络容器向卷写入随机内容。直接读取卷内文件核对。容器已退出但仍引用卷时，新评审和旧确认都返回 409，插件没有收到删除。
3. 第一轮只重启独立引擎。第二轮在引擎停止期间关闭插件监听，重新加载插件，从盘上恢复卷身份，核对修订不变。只读容器读回同一内容，插件共收到两次挂载和两次卸载。
4. 模拟创建时间变化后拒绝旧评审。重新评审并重复提交只执行一次移除，检查文件、目录、创建记录与引擎清单均已清空。宿主既有服务 PID 未变。

仅覆盖 Linux 系统版测试驱动和真实本地文件系统，不证明第三方插件、远端存储、多机占用检测或断电恢复。其余安装模式未运行此用例。

| 本地记录 | SHA-256 |
| --- | --- |
| dock263-disk1.log | `99303a546ef9b47fbe6fdf8ea240c5e4bb3e590ebd38b5beb55a2e1cf580572e` |
| dock263-disk2.log | `d03b30d993afbec7d92e36669ec19c617380ca6f8b4bbbd1ad069accbe1dac14` |

### 263 版 · Linux 两种安装模式 · P1–P5 回归 · 2026-12-27

复用本轮 Docker 多阶段构建的完整发行包。安装和卸载需执行发行包内的引导程序。个人版使用一次性 HOME，系统版使用独立 systemd 启动环境，宿主原有服务 PID 未变。Windows 两种模式未参与本次回归。

| 范围 | LinuxPersonal | LinuxSystem |
| --- | --- | --- |
| P1 会话与工作区 | 六次 PAM 登录。验证终端断连重接与回放、文件条件写入冲突、Registry 双路径可见性、控制权交接和旧会话撤权 | 本轮未重做多设备登录 |
| P2 原生资源 | 真实 Git 工作树、脏目录移除拒绝、清空重装后拒绝旧引用并重新观察原文件和仓库。Nginx 九项请求拒绝 | 本轮未重测 Nginx 或 SMB 写入 |
| P3 Docker | 构建三接口与人工核实入口拒绝。Squid、Firewall 原生入口同样受限 | 多阶段构建及卷读写见前两节 |
| P4 独立运行与恢复 | 保留重装后身份与书签一致。清空重装后旧令牌和工作区失效，独立密钥和加密书签仍可用 | 保留 Guardian 卸载后工作负载持续三个看门狗周期。保留或清空其余平台数据后重装均接回同一工作负载和 Agent。Core 离线时独立证书服务写入一份受保护扫描记录 |
| P5 卸载 | 12 类未决 Docker 记录、书签、部署目录、隧道凭据、代理档案与订阅等在停服前阻止清空 | 12 类未决 Docker 记录在停服前阻止清空。维护进程被强停时保留意图。停服后出现未决操作、目录被替换或台账内容被原地修改时均拒绝清空并恢复安装身份 |

[个人版入口](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 与 [登录断言](../../Tests/Deployment/linux_user_authenticated.py) 的保留和清空回执分别为 `uplan-305344d59e0449b59ff3a5aee5d5a97c` 和 `uplan-038413c406b94bfba189252de969c672`。系统版使用 [隔离启动](../../Tests/Deployment/linux_system_guardian_boot.sh) 和 [Guardian 断言](../../Tests/Deployment/linux_system_guardian_live.py)。其中未决记录由验收脚本按类别注入，不能替代每项业务动作的真实中断测试。

| 系统版计划 | 回执 |
| --- | --- |
| 保留 Guardian，分别保留、清空其余平台数据 | `uplan-826a83411d9247cdb597d25f9b8e4b63`、`uplan-5619dc4d3ea44c5aa87d87d17292eac4` |
| 不保留 Guardian，分别保留、清空平台数据 | `uplan-0e24aaf139ef40f7b08b99c0b71fde5a`、`uplan-5916150eefaf435d8f0713f1448858b2` |
| 停服后新增操作、替换目录、改写内容，均拒绝 | `uplan-8db1129e505d4ea0874acb4a1ff1c3c0`、`uplan-c5151e4f57f7467dafc0debe149a520c`、`uplan-a0373998bafc445cbd85c69e197941c8` |
| 最后六步清空完成 | `uplan-83d2e2aad948472e96bfedaa270e8d1b` |

| 本地记录 | SHA-256 |
| --- | --- |
| dock263-user263.log | `fbacb3bfa2767bd4fc05c98dadd06f2501667a1526ac7ff39c3f5b0a2c9434e3` |
| dock263-guard263.log | `9e86d986549efa864edfa05fd1f8e2e1744f2d53b7050cee55bd2964eb5d88d2` |

### 入站代理 · 264 版 Linux 系统版 · 到期撤权双向交接 · 2026-12-27

变更在 Core 和独立到期宿主共同使用的发布服务及独立进程注册中。使用完整 Linux 系统版发行包 `eccb9cb416a5309c5c727276a78302901ab514b0d111bdcc962adb99202d6264`。自包含复验程序压缩包 `8bd477f21fbd82b255fb2509cca6c2d98a553c052ebc5b7b9067ea2965b0f1d3`。使用 [私有 systemd 启动](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--managed-expiry`、[环境检查](../../Tests/Deployment/linux_system_expiry_boot.py)、[真实服务与流量断言](../../Tests/ManagedRuntimes/ProxyOfflineExpiryChecks.cs) 和 [登录检查](../../Tests/Deployment/linux_system_authenticated.py)。网络仅有回环，使用固定摘要的 sing-box 1.14.3 及预置受管归档状态、正式 Helper 与非 root 服务。宿主既有进程没有换代。

任务 `bfe408b3ac12401e880257c8475baed2` 的四份授权最初都通过 VLESS TLS 向私有源站收发数据。三个执行时段的 Helper 回执如下。每笔核对加密台账、原生前后摘要及修订增量。

| 运行的执行者 | 操作号 | 结果 |
| --- | --- | --- |
| 独立服务 | `bb53537ed8e34889bd3ae9944a37ad8b` | Core 停服时完成首次撤权。恢复 Core 后运行时 PID、修订和回执未变 |
| Core | `36b288335ffd4c209bad92a3195aeb63` | 独立服务停止，Core 接续同一任务且引用第一笔，已有连接关闭，第二份过期授权被拒 |
| 独立服务 | `04ee59327918464f83c6af887698ad84` | 双方停机跨过期限且删除索引后，仅启动独立服务，重建索引并引用第二笔。三份过期授权均不能访问源站，保留授权可转发。再次启动 Core 后无重放 |

实测登录后停止、启动和重启，重复提交沿用原号。旧控制端刷新仍无法重启和导出，注销后不能查回执。三份过期授权禁止导出，保留授权重启前后仍可用。首轮本地上传脚本误用字符串路径，尚未启动实测即退出，改正后完整通过。
本地回归包括并发领取、状态变化拒绝、丢失 Helper 响应后由对端按原号结案、停用管理模块后独立执行和强制任务禁止暂停。两种个人版不运行系统版到期服务。本轮没有执行物理断电或覆盖第三方代理实现。

| 本地记录 | SHA-256 |
| --- | --- |
| expiry264-handoff2.log | `072e207512e766d117e524392b939a3c0946c3f8500b730b73c22a6a4bda6685` |
| expiry264-rerun.log | `33c5cb7383e12b7bf74637a7a21a45e23e5e20c7c58b02a8122f5a687c5bf68e` |
| expiry264-core.log | `0f8ecc458e658f474c7d7b1f9a7abb6e19b168e36d98b609f89574902e7af28a` |
| expiry264-observe.log | `e724b1bd32f55841e34a4296e66c0fb2b8b9d8c294459395cb7e8ad08ff4a9fb` |

### 入站代理 · 264 版 Windows 系统版 · 到期撤权双向交接 · 2026-12-27

Windows 11 Home x64 隔离虚拟机。Core 和独立服务的生产注册、共享发布路径与受保护台账均参与，使用完整系统版，限制回环监听，关闭 Guardian。复验入口为 [Windows 系统版脚本](../../Tests/Deployment/WindowsManagedExpiryAcceptance.ps1)、[LocalService 台账核对](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsExpiryFixture.cs) 和 [受管修订与 TLS 核对](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsManagedExpiry.cs)。测试包用 Release、win-x64、自包含发布，压缩输出目录中的文件。与固定版本归档一起按 237 版步骤运行。SCP 连接关闭后，经固定主机指纹的 SSH 标准输入传输，逐件校验。

- 系统包 `c6644d9da66da11f0dea17265ee9759946244f7e38c6c6b550b34452e26399fc`
- 测试程序 `083ecd7070294b613f18ab61db7d70b172961cf317e20b8c705ab4e642e080be`
- 固定版本 sing-box 1.14.3 `d8b86ef58936dba9230ec6a57ffa4243933f3c14ef4809828b6c553440ed1518`

初始四份测试授权。每次撤权后停下两个调度进程，将受保护状态与授权记录复制到测试服务专属目录。LocalService 读取副本核对同一任务 `40d4cabdb3d44f6b9c3546ad02281779` 的当前与前一执行者、操作号、剩余授权数和无未决候选。正式 Helper 每次提交只增加一个修订。每阶段比对预期配置、前后摘要、原生文件、运行中进程加载身份，再通过域名与证书摘要校验回环 TLS 握手。

| 阶段 | 修订 | Helper 操作号 | 受管 PID |
| --- | --- | --- | --- |
| 仅独立服务 | 2 | `d0957f1d-236d-4585-9081-9c3eda20cc5a` | 1312 |
| 仅 Core | 3 | `efc758f9-8603-4277-870a-3046add9c29c` | 6204 |
| 仅独立服务 | 4 | `7f7368ae-2478-4e86-8ab5-1d49f47b742a` | 2664 |
| 两者重新启动 | 4 | `7f7368ae-2478-4e86-8ab5-1d49f47b742a` | 2664 |

重新接回后，原操作号、修订、受管 PID 和创建时间不变。已核对系统服务、临时服务、组件、安装目录与上传目录清理完毕。Windows 仅核对实际 TLS 握手和加载配置，未做按凭据转发或断电测试。Windows 个人版未执行，仍待非管理员桌面确认 UAC。

| 本地记录 | SHA-256 |
| --- | --- |
| expiry264-win-transfer.log | `a26068c01e6043f0f2cbb31525bb67f907b377c2b2d3ee1cb9cd94cc976ebeb0` |
| expiry264-win-handoff1.log | `a2f877d714e3a90a82de4def8dee8b26585e5fd61d3043252dcadf9779d576ca` |
| expiry264-win-clean.log | `16e8d5884c373a59f622fdc487b2414bc7e1aa8c6dd4e043738a5c0ceadc9028` |

### Guardian · 265 版一次性脚本队列交接 · 2026-12-27

Linux x64 完整 Server 发布包 SHA-256 `b4ba298b186acd3b5c0a44fb45188c77da68d01aa530e9fbe64ef5319bec59d4`。本轮改动涉及共享协调器、Core 脚本入口和独立 Agent，在 Ubuntu 的隔离 systemd 实例与单独的普通用户临时 HOME 分别安装整包，覆盖卸载、重装和接回。日志在本地 `artifacts/`，下表中的编号用于复核本次运行。

| 安装模式 | 操作与观察 | 结论 |
| --- | --- | --- |
| Linux 系统版 | 通过 [启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 和 [实机检查](../../Tests/Deployment/linux_system_guardian_live.py) 以 UID 1100 写入 x 后强停整个 Agent 单元。队列 `27043171-9c5b-41ee-add3-9024d5a83b30` 从第 1 代转至第 2 代，前任身份吻合。脚本 `4d4bc919-7166-4179-a145-5b711f584a26` 原号查询为中断，重交仅取回中断结果，改命令被拒。新号追加 y，文件内容恰为 xy。 | 通过。保留数据和清除平台数据两次卸载均保留独立 Guardian，重装后接回同一工作负载。宿主原有服务 PID 不变。 |
| Linux 个人版 | [认证接口](../../Tests/Deployment/linux_user_authenticated.py) 拒绝空 GUID 和相同键下的参数、环境及超时变化。[独立运行检查](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 启用 Guardian 和 `--authenticated`，脚本 `c02402b9-0305-471b-8977-eb00f0ed941c` 在 Core 中断期间完成。另执行 201 次 true 后只保留 200 条结果，查询旧号失败，同请求返回 `guardian.script_result_unavailable`，改环境返回冲突。原标记仍仅一份，领取库保留已结算记录和 32 字节签名。 | 通过。八次 PAM 登录，保留和清除平台数据后接回，清除后加密定义恢复为禁用并显式启动，观察者读权限和撤销检查通过。 |
| Windows 独立 Agent 进程 | [实进程测试](../../Tests/Server/RelaxKonOS.Server.Tests/GuardianReadChecks.cs) 以 `--guardian-agent-live` 指定同次构建的 Agent。更换进程后重排环境键仍得到原回执，改所有者或意图被拒。停机后移走领取库，再启动时新旧脚本均被拒，未重建库，仍能读取工作负载。 | 通过。另跑 `--observations-only`、`--proxy-core-safety-only`、`--guardian-read-only`。 |
| Windows 系统版 | 追加实测时当前服务令牌 SID 通过，账户名核对失败。见 266 版修复和复验。 | 265 版安装后未通过。 |
| Windows 个人版 | 不安装独立 Guardian，个人版安装与 Helper 验收仍需桌面 UAC。 | 脚本换代不适用。 |

系统版首轮在重启后连接旧套接字时失败。复验仅在发送前重试连接，仍检查对端 PID 和 UID。个人版首轮外层工具按七次登录设限，在第八次前退出。核对安装身份与引擎摘要后停服清理，修正上限并完整重跑。

本轮未验证断电，也未验证只杀父进程后遗留子进程的处置。中断记录只阻止再次派发，外部副作用仍需核对。保留的结果存在而领取库丢失时需人工核查。彻底删除独立 Agent 数据后无法对历史键防重放，脚本结果文件不在本轮加密恢复范围。

| 本地记录 | SHA-256 |
| --- | --- |
| g265-common-observations-only.log | `982d3bf24d40012493dfe5c170ab37df54e399d904baa5c37ea1b68870cfd852` |
| g265-common-proxy-core-safety-only.log | `0f8ecc458e658f474c7d7b1f9a7abb6e19b168e36d98b609f89574902e7af28a` |
| g265-common-guardian-read-only.log | `6cae1130e4805e2cb6810b55129070844097903412fb360e5d2c862ae7bf0df2` |
| g265-live2-guardian-agent-live.log | `12ed97c511c1262aebdd3b25fe9494425046551c12b5ea0b70cf9e9a94a457a6` |
| guardian265-user1.log | `fdb881e5282944825948df1be42e529da42f510b1fc3a715011823967b5c4a08` |
| guardian265-user2.log | `2a83f090f9e9753e4eb187ed96c31d2cca4aa47912b8b35dc4d0b0c7a9c90622` |
| guardian265-system1.log | `18de55fe57c6cab787b3fef9f8f190267d388edc52fbc41f028dd6f7052d6679` |
| guardian265-system2.log | `bc88a2505d6df1c2a74a9c7e1249944ab7d07bb004bddbba53b6ef61c7f2c409` |

### Guardian · 266 版服务身份、负载冲突与卸载接回 · 2026-12-27

独立 Agent 的工作负载恢复和 Windows 进程启动校验有改动。通过正式安装引擎部署整包以覆盖系统服务令牌、独立目录、Core 监护绑定、卸载和重装。两端均为 x64 Release，版本 `0.3.0-dev.stateless266`。以下 SHA-256 和本地 `artifacts/` 日志对应这次运行。

- Windows 版 Server 包 `df7cb4f832e1a04293ab7f1e4ab6d5a867e38fc23eafda94159a8fb93f52e1dc`。265 版对照包 `d33b6b2a109936f32d04411cafb1654e898a132ebaa234b5a4902902b3d5a338`。两次上机均核对包与 [Windows 验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 摘要，脚本为 `ede82886d4b8c039aba4303ab166f6d7bd4fcc39750dcceff30bf326f19ade84`。
- Linux 版 Server 包 `80d3e1e837d923528bfab03f2b1fe4798c11b3b3d398c7efe6019f4ab45439f2`。在 Ubuntu 上使用 [systemd 隔离启动](../../Tests/Deployment/linux_system_guardian_boot.sh) 和 [普通用户临时 HOME](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，个人版启用 Guardian 和认证检查。

| 安装模式 | 本次证据 | 结果 |
| --- | --- | --- |
| Windows 系统版 | Windows 11 Home 隔离虚拟机运行 `-Mode windowsSystem -Bundle <解压目录> -ConfirmMachineChanges`。管理员本地 IPC 在发出请求前核对管道服务 PID。脚本 `3446f98d-774e-4461-92a6-c500f62bc7fc` 运行系统自带 whoami /user，检查输出含 LocalSystem SID。Guardian 进程从 4992 换为 6000，Core 保持 4760。 | 通过。保留与清除平台数据各执行一次保留 Guardian 的卸载和重装。脱离与接回四个阶段都取到相同创建时间、结束时间、退出码及逐条输出，改超时均被拒绝。最终卸载并清理。 |
| Linux 系统版 | [实机脚本](../../Tests/Deployment/linux_system_guardian_live.py) 强停单元，队列 `b0fad01f-8c2e-4d5f-9a39-f553d92c5ba6` 从第 1 代转至第 2 代。脚本 `152adade-e23f-4a90-81e2-9cefc56d42d8` 中断。将同一负载 `a8b6cd9c-030e-406a-baba-00eda552a43f` 分别用带与不带连字符的 GUID 写成两条自启动定义。 | 通过。未生成执行标记，拒绝列表和覆盖，文件不变。停服撤下冲突测试文件后恢复空列表，原中断回执可读，Core PID 保持 564。独立卸载、接回及最后清理通过。 |
| Linux 个人版 | 脚本 `e983f410-268f-416a-9fd6-74abea2ca2b7` 在 Core 停服期间完成，201 次后淘汰输出仍拒绝重跑。 | 通过。八次 PAM 登录，卸载保留、清空后重装、定义加密恢复与控制权切换通过。 |
| Windows 独立进程 | [Agent 实进程回归](../../Tests/Server/RelaxKonOS.Server.Tests/GuardianReadChecks.cs) 检查错误账户名、错误 SID、重复 ID、同一 GUID 两种写法、截断定义文件、领取库丢失。 | 通过。损坏定义只阻断负载管理，脚本原回执可读。领取库丢失只阻断脚本，负载仍可读。 |
| Windows 个人版 | 无独立 Guardian 服务。 | 此服务用例不适用。需要桌面 UAC 的个人版安装与专属 Helper 复验仍待执行。 |

265 版 Windows 系统服务首次提交返回 `guardian.run_as_platform_not_supported`。核对服务账户和进程 SID 后按原安装 ID 卸载。266 版以实际令牌的账户名和 SID 同时校验。独立进程用例也先复现了重复定义被当作健康列表的问题。Linux 系统版首轮已通过脚本和冲突用例，后续卸载检查的 inotify_add_watch 返回 ENOSPC。事后只读检查时 /var/tmp 有 27,224,768 KiB 可用、3,611,335 个空闲 inode，inotify 每用户实例和监视上限分别为 128 和 42,805，不能据此还原失败时用量。未调整宿主配置。测试在启动维护进程前仅对该监视申请错误最多等待十秒，未重复执行维护命令。同包单独复跑后核对替换回执、维护进程强停和卸载前后保护均通过。最后清空计划 `uplan-a4d40c1800504ff0a94d3b3b52d0d4f2` 完成六步，宿主现有服务 PID 没有变化。

Linux 个人版首次外层启动器未取得预期包摘要，传输前中止，补入发布摘要才开始复验。

Windows 系统版验证的是服务同身份的本地 IPC、正常重启和脱离接回。未验证普通桌面账户经 HTTP 跨身份启动，未开放该能力。Linux 系统版强停整个服务单元。仅父进程死亡时遗留子进程的归属核对、工作负载与事件观察的统一交接、断电恢复仍待完成。

| 本地记录 | SHA-256 |
| --- | --- |
| guardian266-sys266a.log | `3f9dcb1979c58d52076aea4b9ba93a9e32966106831d5126737bc554264a10cd` |
| guardian266-watch.log | `e279b45c961e4a03f8e8e6318d627eedfdd6389a79d32faab9f4f0390964fd83` |
| guardian265-win-upload.log | `075691abbb076fe26b2d00072d5b3837628c4e4f4bb0f1d859d0f3287324b48f` |
| guardian265-win-system1.log | `30f076adeaeb97a358bb3c07d10291da0dc4f68fc1fc0667e3df1d43ea7de985` |
| guardian266-win-upload.log | `5486ac886a6ed128d43da0ae5297c31d260b49e0792c03fc0b855d170d06b49c` |
| guardian266-win-system1.log | `4910bc48b8a3fd7f71ad0a5316928508bc44b62342cc0ba0aedf8e51eda911d0` |
| guardian266-win-clean.log | `61d52ab227a4c468055cbdea7bdd3bc84c2a4d117301cc296a438e6bc3e386ef` |
| guardian266-sys266b.log | `ad54ffd53e8aaf8311958d18f8478a2caab47a28e73652ed87f0fe040973c812` |
| guardian266-personal266a.log | `e55822311fc41a9b05a469f79e82dec4dcc75e96ce95698351d261fc65a680c0` |
| guardian266-personal266b.log | `8d8a5f65be481c20e768d76e4bd458ed99a52479d211765d5e8282693b85adfb` |
| guardian266-live1.log | `e97770826ff5b04e1c480c51394474218e453036aa154f207d8f3efe875e22c7` |
| guardian266-live3.log | `ff68a0f4ee79afab07c5bd010c47646ea3a6910030f57482bbc6abaa3dc0b9f4` |
| guardian266-guardian-read-only.log | `6cae1130e4805e2cb6810b55129070844097903412fb360e5d2c862ae7bf0df2` |
| guardian266-observations-only.log | `4e9a06ee9717860b2ad785aec23966853cdf6b3e3afa5cbb5a4e0ff413dbb64a` |
| guardian266-proxy-core-safety-only.log | `0f8ecc458e658f474c7d7b1f9a7abb6e19b168e36d98b609f89574902e7af28a` |

### Guardian 与事件告警中心 · 267 版观察者交接 · 2026-12-27

生产接入见 [独立观察者](../applications/RelaxKonOS.EventAlertCenter.md#83-guardian)。Guardian Agent、启动顺序和监护共享实例均已更改。通过整包验证已安装的原生服务、私有 IPC、Core 的实际接回与卸载重装。构建 `0.3.0-dev.stateless267`，x64 Release，SHA-256 如下。

- Linux 版 Server 包 `44b7df79de09eb747267daa32f5b6444ca1834c0984e76db4cc2d5fbba0ef50b`
- Windows 版 Server 包 `a2ac9ef5f99848c11600f0392f67f67b1432abdf86061fb997cdf908a54c85a0`
- Windows 验收脚本 `5743520d347971774fd727b5745d6fc3cab8b0686c7c003c39844046468d4c13`

**两种系统版均通过。** 停止 Core 后，让独立 Agent 观察一次真实进程失败。用只读游标读到故障但不确认，更换 Agent 进程，核对执行者、前任、代次及完整重放的原事件。同一工作负载改为运行正常，健康检查产生恢复信号。直到两条事件都已投递，Core 仍处于停止状态。启动 Core 后，检查 Agent 已无待确认行、Core 来源游标为 2、对应工作负载有两条事件且仅一个已恢复告警，故障次数为 1。

| 安装模式 | 来源实例 | 负载 ID | Agent PID | 观察者代次 | 确认序号 |
| --- | --- | --- | --- | --- | --- |
| Linux 系统版 | `4d92180029574f2bbde4b0382898e4f9` | `6499d80e-6f5f-4193-994e-fe181a8a6200` | 5528 → 5557 | 4 → 5 | 0 → 2 |
| Windows 系统版 | `5a153a61a6444aab989ef15f23d11bbd` | `b4e60a56-d437-4d94-aaf2-c587f26503c0` | 4296 → 4124 | 2 → 3 | 0 → 2 |

- Linux 系统版在 Ubuntu 私有 [systemd 启动环境](../../Tests/Deployment/linux_system_guardian_boot.sh) 运行[实机脚本](../../Tests/Deployment/linux_system_guardian_live.py)。核对 Unix 套接字对端及两条事件的来源键，提前确认未投递序号被拒，重放数据不变。保留与清空后接回、组件维护强停、最终清理均通过，宿主原服务 PID 不变。
- Windows 11 Home 隔离系统版运行 [Windows 验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-Mode windowsSystem -Bundle <解压目录> -ConfirmMachineChanges`，管道服务 PID 与服务管理器一致。使用服务同身份的 where 和回环 ping，SQLite 只读核对。两种保留 Guardian 卸载均接回原脚本，最后移除测试服务、目录和上传文件。
- Linux 个人版用[临时 HOME 和认证流程](../../Tests/Deployment/linux_user_stateless_acceptance.sh)通过。来源 `0a7181e94ce144c5bd8393dcef1a719f`，Agent PID 1503783 → 1506025，第 1 代换至第 2 代。先完成 Core 离线故障与恢复的回补，再同时重启 Agent 与 Core，游标保持 2，空队列未重复投递，已淘汰结果的脚本也未重跑。八次 PAM 登录及原告警跨重装保留均通过。这里验证的是已确认状态接回。
- Windows 个人版没有独立 Guardian 服务。个人版与专属 Helper 的桌面 UAC 复验仍待执行。

[服务端回归](../../Tests/Server/RelaxKonOS.Server.Tests/EventAlertChecks.cs) 的 `--event-alerts-only` 验证旧观察者写入和确认被拒、超过 64 条的积压中末页缺行、最终健康状态矛盾、确认缺行回滚和修复后逐项重放。`--guardian-monitor-live` 对不存在的测试服务验证重启拒绝和 503 转 200 恢复。另跑独立 Agent、读接口和观察边界回归。未覆盖断电、长时间积压性能、其他事件源的独立接管和父进程单独退出后的负载归属。日志位于本地 `artifacts/`。


| 本地记录 | SHA-256 |
| --- | --- |
| guardian267-system1.log | `787330e56facc3f6ffba913a94e3d432de86bd7ba6dd152d19da774f3f236004` |
| guardian267-user1.log | `5bf37134e0894c6198082f44b7207fcaf13db63f373942702fa709200f094d17` |
| guardian267-win-upload.log | `5ce6d72a277b4dd0c1c98cbb5bdfb0adaaffe70a7d721a0e1c61ff8e88ccca00` |
| guardian267-win-system1.log | `bc08ffa308260b23b4f63d47c7a04eadf234550489c636a1c5a5a614b2c73fef` |
| guardian267-win-clean.log | `2ef1bccf11b13ee7b365ef14abfd815b1a40e9dfc7b347bbce8423549c8dd876` |
| guardian267-live1.log | `ff68a0f4ee79afab07c5bd010c47646ea3a6910030f57482bbc6abaa3dc0b9f4` |
| guardian267-a-event-alerts-only.log | `9698c9fdbb8178a262ce6b2dc78ccd96a48bb997b384d324405cdb30fbf33680` |
| guardian267-a-guardian-monitor-live.log | `56225c69352e62e2b575861f90bd35aa80cbf209daaec934aa9211d5591d1634` |
| guardian267-a-guardian-read-only.log | `6cae1130e4805e2cb6810b55129070844097903412fb360e5d2c862ae7bf0df2` |
| guardian267-a-observations-only.log | `e724b1bd32f55841e34a4296e66c0fb2b8b9d8c294459395cb7e8ad08ff4a9fb` |

### 卸载预览 · 267 版平台与独立数据库 · 2026-12-27

[卸载影响](RelaxKonOS.InstallationManagement.Design.md)覆盖四种安装模式。检查之前发现两个问题。保留 Guardian 时，预览把独立性待核实扩展到了排除目录内已知文件，无法区分保留的数据库。四种安装模式登记的启动器和引擎摘要也已过期。核对变更涉及防火墙动作和清空被拒的错误报告。已核对 267 版实际发布目录内两个启动器、安装包内三个引擎与源码一致，Linux 个人版按发布流程使用 LF。当前规则只匹配本次脚本摘要，Windows 脚本允许同一内容的两种换行。未知引擎仍不确认数据库保留。

- [桌面预览回归](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/UninstallImpactChecks.cs) 使用 `--uninstall-preview-only`，首轮命中独立库保留判定，第二轮命中过期的启动器摘要。修正后通过 128 种卸载选择组合及四模式源码摘要。Linux 两种模式分别核对平台清空和独立库保留归属，整体仍提示需要核实 Guardian 独立性。
- [本机 Windows](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/LocalUninstallEvidenceChecks.cs) 个人版夹具锁住平台数据库与告警库并放置同名独立目录，只盘点两份平台数据库。[Windows SSH 通道](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/WindowsPreviewChannelChecks.cs) 将生产探针送入本地 Windows PowerShell，系统版夹具四个文件独占锁定仍能取得元数据。
- [Linux 探针](../../Tests/Deployment/uninstall_preview_linux_checks.py) 在 Ubuntu 普通账号独立临时目录运行 25 项全部通过。含实际无读取权限的数据库、两种模式的目录选择、错误文件类型和禁止读取数据库内容等检查。

本节的预览证据来自测试目录和生产探针，未通过真实桌面界面点击卸载。前一节记录了安装引擎实测。Windows 个人版专属 Helper 仍待 UAC 复验。


| 本地记录 | SHA-256 |
| --- | --- |
| guardian267-preview-client1.log | `30a67bf31a8e8f7b52e946ec14bbef2d4f55094cddc75cabc74ebdcf3b71475e` |
| guardian267-preview-client2.log | `c7030602f83621f417828d7898b0f3c23d23d02730513324b33d63915a120355` |
| guardian267-preview-client4.log | `e6957b2a99171dd36d32de21df16f3077b5e20f7d53d91d4d0be088b1ebf2f24` |
| guardian267-preview-ubuntu1.log | `823f99178966e5df2a407db3cb76bd3299342aad4fbdb741dacbc10db3e1004f` |
| guardian267-preview-packages.log | `8787d060f9e8215d3a99fa90eef514420184fc3991dfeb5cff6c76674f9d752d` |

### Guardian 长期负载 · 268 版控制器交接 · 2026-12-27

[生产变更 88339a7a5](../../RelaxKonOS.Guardian.Agent/WorkloadJournal.cs) 涉及独立 Agent 入口、子进程、服务生命周期、交接事务及卸载后的目录，使用整套 Server 安装包验证。Linux x64 包 SHA-256 为 `d75294cdc67326aa98386588e546fdb8c048ee7e7badbfda9f49b86d12564c4e`，Windows x64 为 `7bdac8bbfff7ef6319aece686303358d00e91aa07ab78fe4f5ff156a5f6d825d`。预览变更 a4deb2387 单独在客户端检查。

| 模式 | 证据 | 判定 |
| --- | --- | --- |
| Linux 个人版 | [普通账号临时 HOME](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 在执行真实登录、201 次脚本完成及平台卸载接回后，强停 Agent，再调用安装引擎 stop 和 start。任务 `55494da4450a43439976b4eecc1c7306` 从第 1 代换至第 2 代。托管进程的应答指向新控制器，同一运行号、PID 1521145 和启动时刻 9068550 不变。旧日志可读并有新增行，测试敏感字段被遮盖，库文件中找不到测试输出原文，删除后原进程退出。 | 通过。保留和清空重装均验证同一独立进程继续执行，8 次 PAM 登录。 |
| Linux 系统版 | [Ubuntu 隔离 systemd](../../Tests/Deployment/linux_system_guardian_live.py) 第一轮验证 Core 停服、三轮监护周期及两种独立卸载接回。第二轮增加控制器退出检查。任务 `c13bf3f0f3fc4fb4ae3251abbee017bb` 正常重启时控制器 5542 → 5582，代次 3 → 4。只向服务主进程发送 SIGKILL 后，控制器 5582 → 5669，代次 4 → 5。实际普通用户子进程依次为 5574、5613、5700。两次均换了运行号，核对时仅最后一次启动的实例存活，重复启动未再换号，删除后退出。 | 单实例恢复通过。服务重启时原 PID 未保持。独立保留重装两条路径均能接回运行中的负载，宿主原服务 PID 未变。 |
| Windows 系统版 | [Windows 11 家庭版隔离虚拟机](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 核对服务账户、路径和进程后强停控制器 8980，新控制器 6596 接回任务 `04fb9d73009347d4b18e33df3cedeea9`，第 2 代换至第 3 代。原 ping 进程 2512 的创建时间不变，同一运行号，日志保留首条并继续增加。再次启动没有重复执行。删除后原进程退出。Core 离线时观察者从第 3 代切换至第 4 代，回放后只有一条已恢复事件。 | 通过。保留和清空重装均接回独立 Agent 和脚本回执。最终无测试服务、进程、部署目录和暂存包。 |
| Windows 个人版 | 不提供 Guardian。独立负载交接不适用。 | 专属 Helper 的整机卸载重装仍待桌面确认 UAC。 |

[隔离进程与账本回归](../../Tests/Server/RelaxKonOS.Server.Tests/GuardianReadChecks.cs) 在本机临时目录启动 Agent 和真实进程，强停控制器并检查创建时间、日志、再次启动和删除。另有 32 项读写及拒绝检查，覆盖撤销未领取启动许可、旧控制器拒写、参数变化导致事务回滚，以及已领取却没有执行结果时阻止启动、重启、覆盖和删除。桌面卸载预览、Windows PowerShell 探针、四模式引擎摘要和 Ubuntu 普通用户 25 项检查通过。预览只取文件元数据。没有交互点击验收或整机断电证据。

| 本地记录 | SHA-256 |
| --- | --- |
| guardian268-live3.log | `10dbf6fada8a40a362cd64049f51bccc3f3c1afd48d70bd947bd6a24138bbf42` |
| guardian268-refusals1.log | `927a4a04ec35708f6b31f7df412f7e5a22c83940affaa04d03a6d60fa4da8e85` |
| guardian268-a-observations-only.log | `d99c6277ad93fcc5f9ecabd2ead5424d97e0c80186d9c5c561e2f49f021096c9` |
| guardian268-a-event-alerts-only.log | `f1c68683cdc954208a8e17b37b3c00d17f109c1f2d0bafaec672ac2a45fc5414` |
| guardian268-a-guardian-monitor-live.log | `e2925f67ba382abfd160fda3a90243775a15bcfd7f1d8de4d9d891ff30766e0e` |
| guardian268-b-p5-uninstall-only.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| guardian268-b-logs-timeline-only.log | `0aab7ab06505b34500208d35914e15c95ded758a2476113981dfb0fcda8c7a85` |
| guardian268-user268a.log | `e177ef5d633a5765d961c3c94f12aa6b233a4910f18145ce53edc39b0aebbb2f` |
| guardian268-system268a.log | `216a34cd045a7080a7c281d202584f63c6616c041a3e580b6d47b13ee041ab87` |
| guardian268-system268b.log | `f5bff7d8fbf9851977a65d7f103c66cf4bdd6c215998092d975f9eeac6c348ad` |
| guardian268-win-system1.log | `0720995dac5dd0b528a19a9665484b2b96e356553af40c5a180eeba4bc508406` |
| guardian268-win-clean.log | `1dd508f9a6ec2dfdbd86f298846b704e1461ab2a0ba1848d53cf4fc1fec3c49c` |
| guardian268-preview-client1.log | `58311d0268c08877f72d185150feaeb28dbc49b4d97186f51b30a50994661f93` |
| guardian268-preview-ubuntu1.log | `aa6fbe9dc27792181619edf52e1ba983d9e7a039e0175f06ae9805538bb627d4` |

### 入站代理 · 269 版凭据有效期及停服撤权 · 2026-12-27

[生产变更 c75ffac7d](../../RelaxKonOS.Server/ProxyServer/ProxyServerPublicationService.cs) 覆盖 Core 与独立到期服务共用的凭据判断，需使用完整系统版包检查安装的服务、Helper 和运行中的 sing-box。两端都使用 1.14.3、独立测试配置和私有源站。受管归档状态由验收程序预置。安装与版本切换不在这次复验范围。

| 模式 | 验收路径与结果 |
| --- | --- |
| Linux 系统版 | [私有 systemd 启动](../../Tests/Deployment/linux_system_expiry_boot.py) 使用 `--managed-expiry`。发行包 `f7795629a339bcb18ad1df2a8a737e55fcaaa7234a63434da92a7bec28d17490`，验收程序 `928a3842744982d356ad6f9ee595ccf10951919f106c7dd6da6cb61bd58ce63b`。四份授权起初均可转发。任务 `905cc82722514e55ba1df23bbaa79d2d` 由独立进程、Core、独立进程依次执行，操作号分别为 `ed375ba26ccb4e9691ed9a992275ac02`、`f4f61f6934e2452c80ddc529bf697b95`、`9948b5d245fd4bb18b030e6b594eefca`。错过到期时刻且缺失索引后仍可补执行。三份过期导出被拒，剩余授权转发及禁止缓存的导出正常。实测交接后旧控制端重启与导出被拒。复核宿主服务 PID 未变。 |
| Windows 系统版 | [Windows 11 家庭版虚拟机](../../Tests/Deployment/WindowsManagedExpiryAcceptance.ps1) 使用发行包 `4fa0d37e194798aed635bc85518321d48a6f59c9e5700e5fc41ed1ed7397a508`，验收程序 `5107c8aeb63482d906985e0f149ceab2a68dff41ecdabe0feeb61191662984be`。三次检查受保护的任务号均为 `1c5dadd3a6bc4f97b6855f8a104007c6`。TLS 流量断言通过。修订 2、3、4 的操作号依次为 `b0c5e1b7-7dc2-48f7-bdf7-6b62a0e2ed92`、`b92bb485-51d2-4692-9e44-350d40e96585`、`824f42c7-40e4-45f5-ad98-ecf8013147d2`。Core 接回后同一进程 2264、修订和回执均不变。测试组件和安装已移除。 |
| 两种个人版 | 不提供此独立系统服务。Windows 个人版 UAC 相关安装复验仍待安排。 |

[代理专项测试](../../Tests/ProxyServer/Program.cs) 检查同一授权在截止前与截止时的状态、重复凭据编号、Helper 调用中跨过时限、发布与回滚。P4 调用实际已发布授权判断，覆盖删除、重复、停用、轮换、入站范围变化、无期限及到期拒绝。P5 通过 `--purge-ledger-cli-only` 验证受保护状态与未决文件阻止清空。未模拟跨机旧备份恢复。首次打包验收程序时缺少 Linux 目标资产，按各自运行时还原后重建通过。

| 本地记录 | SHA-256 |
| --- | --- |
| expiry269-checks1.log | `707d060b8b538a5c968df8c9ab3a8133b58e3300b4d9c935ae2accca0ea1d5eb` |
| expiry269-observations-only1.log | `d99c6277ad93fcc5f9ecabd2ead5424d97e0c80186d9c5c561e2f49f021096c9` |
| expiry269-proxy-core-safety-only1.log | `0f8ecc458e658f474c7d7b1f9a7abb6e19b168e36d98b609f89574902e7af28a` |
| expiry269-purge-ledger-cli-only1.log | `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f` |
| expiry269-handoff1.log | `3af2cc4e1ed5895da8053c3409f4861224ceec5cb8ca0513f0a96df0de02f463` |
| expiry269-win-handoff1.log | `b5ad6ba33ca2d11961eab09a7286a30143d93bf8be13988f3052577851c4a89c` |
| expiry269-win-transfer.log | `b500cf69d81935ba51839a828ef41f758f4c7248ea125e01d0dedf2b3d81b3e6` |
| expiry269-win-clean.log | `e834ff610ae6737e16541b9f18aea025a9b9d0c868948826d8922c1ea50be940` |

### 出站代理 · 269 版外部 Mihomo 与订阅目录 · 2026-12-27

[启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 选择 `--external-mihomo` 并传入 Linux x64 的 Mihomo gzip 文件，固定 SHA-256 为 `ba3ce607747a07f948fc35780e108a4a7c7f552a38b9bd4d115f313ebcb89c20`。使用上一节同一 Linux 系统版包，变化仅涉及验收与移除未被生产引用的测试类型。没有改动运行时安装和更新流程。

[Ubuntu 独立启动](../../Tests/Deployment/linux_system_mihomo_boot.py) 只有回环网络。普通用户启动的外部进程 PID 419 持有独立的 active.yaml。控制接口两次应答中 `external-only` 均选择 DIRECT。Core 从 350 换至 435，外部进程保持运行且配置逐字节相同。[登录检查](../../Tests/Deployment/linux_system_authenticated.py) 在重启前、重启后以及外部进程退出后均验证未登录读订阅被拒，登录后档案和订阅列表均为空。宿主原服务 PID 未变。未测试桌面、移动端或 Windows 对外部运行状态的显示。

首轮在 Core 重启后、HTTP 监听就绪前连接失败。仅在发请求前等待 TCP 建连后，第二轮通过。[配置事务回归](../../Tests/Server/RelaxKonOS.Server.Tests/ProxyConfigurationChecks.cs) 使用测试引擎和实际 SQLite 仓库，激活配置及重新加载控制器不生成订阅，显式登记后只列出该条记录。配置回滚、主机存储与观察授权检查通过。


| 本地记录 | SHA-256 |
| --- | --- |
| mihomo269-live1.log | `1e5ad2d8cd4d8ac9daaa685e86158fe48b170c8ac51b6deb3c85d6c757d3ccf6` |
| mihomo269-live2.log | `26ae76b7331176bc4f5d3f78d6bfe5d7dcad955ce0686596cbc5eb77b5fcb830` |
| mihomo269-observations-only1.log | `ffb579b4b5a190db0cd47c0f4de00a15754d0e7f336f340018b3b983ea2e12a2` |
| mihomo269-proxy-configuration-only1.log | `f02c0acb7412df1870f58957033e5fe5e90ec89a78873fef6b1182a3220a81ee` |
| mihomo269-host-storage-only1.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |

### 组件中心 · 269 版 Linux 系统版 · 2026-12-28

[受管归档测试 b3d789c67](../../Tests/ManagedRuntimes/SwitchChecks.cs) 使用实际提交证明和受保护台账，核对其他主机、组件、安装 ID、落后的状态修订及实测版本或活动修订漂移。切换和提交证明 111 项，移除 17 项，配置事务 106 项，提交后的重新观察 29 项。组件权限回归同时覆盖外部或未知归属、缺失证据、包版本漂移与运行中事务阻止评审。

[独立启动](../../Tests/Deployment/linux_system_component_boot.py) 复用 [桌面生产客户端验收入口](../../Tests/Client/RelaxKonOS.Installation.Tests/ComponentCenter.HostAcceptance.md)，通过 HTTPS 连接完整系统版。使用 269 版安装包 `f7795629a339bcb18ad1df2a8a737e55fcaaa7234a63434da92a7bec28d17490`，测试归档 `4949c9af7e07425784749158b7f213aa1513400feaaee1db1e9de49edf07ad0d`。Server、Helper、测试客户端程序集 SHA-256 依次为 `1016dae839a2b209575567f78a51ba783858b965b655104c888dc0747317ddab`、`5f95230811449f6a6a3e4df9008628753a26cd8b675dac5b629f397533cc1a09`、`b54d771de24b5594ceb629fbe3c5d82754238887ddb768902bc321dd5cc1c057`。两种流程在不同的私有系统中安装，使用已审查的两份 sing-box 归档和本轮签名来源。没有更改运行时安装逻辑。

`--component-center` 通过 94 项。每步核对原任务、持久化回执、提交证明和宿主当前状态。重启 Core 并新建客户端后，通过 28 项只读回查。

| 操作 | 任务 | 状态修订 | 实测版本 |
| --- | --- | --- | --- |
| 首次安装 | `5dbb3b87-4273-4aef-9ee1-0c69d5c916d3` | 6 | 1.13.21 |
| 跨版本更新 | `63aff661-e563-4b9d-b02f-bf547303eb04` | 12 | 1.14.3 |
| 同版本修复 | `97d08316-f5fa-4559-97db-677e70d291a3` | 18 | 1.14.3 |
| 回退 | `f26e86ab-1841-4cc7-9166-e17145ebe6be` | 24 | 1.13.21 |
| 保留数据卸载 | `f68a3330-b3b9-483e-b9a8-fe81cf4577b8` | 30 | 已移除 |
| 重装 | `1774cf1a-e899-4808-b268-998ba1288c6f` | 36 | 1.13.21 |
| 清空测试数据卸载 | `1c62bafc-4603-41ba-9102-dce811adf24b` | 42 | 已移除 |

`--component-cancel` 通过 27 项。排队取消 `1e685e46-a8e2-431d-8980-43dc3bbe0d88` 未推进宿主修订。镜像已发出 65536 字节后取消 `1b5bbaa7-7fbf-42ce-a19b-a91abad60c0d`，回查原操作的取消终态，重复取消保持任务和终态修订。两种流程均核对宿主原服务 PID 不变。未覆盖 Windows 此次版本切换或手动点击桌面控件。

首轮两项的测试包缺少 policy.json 与 catalog.json，在安装前终止。补齐并确认不含发布者私钥后第二轮通过。原脚本截断早期任务输出，第三轮增加任务号和修订核对，完整结果如上。


| 本地记录 | SHA-256 |
| --- | --- |
| component269-observe1.log | `064e6c8eebe5b0da61d50685ac6d86f39c478ca1f6275b1c60b2b1a1a2a3da57` |
| component269-witness1.log | `28ee7778af56bda83c0fc6fbc1fe5b254513c9c2e94c6c6f8bfe184286f005d7` |
| component269-center1.log | `77bc486d0deb5ca3e6e1e9d503f59e2e7181ced611bb6040534fd4e57331dd48` |
| component269-cancel1.log | `77bc486d0deb5ca3e6e1e9d503f59e2e7181ced611bb6040534fd4e57331dd48` |
| component269-center2.log | `9d74a061dba79c91ea5bc808fca024807e1bed5df5bfa82bfde3545ef4cd76f7` |
| component269-cancel2.log | `10b6dbf2cbfad8ebb4023d005cb87631651488c58a8ad0857058bbcda2caa364` |
| component269-center3.log | `606cdb4bbb4e8b6c350a37908223d9e35a9d4d78e2cdf6ec0829010a95d43450` |
| component269-cancel3.log | `c921d64cf5e42650139da645599d63aa9447f5cbbd895ce8f07c8585e21d5d7a` |

### 证书管理与事件告警 · 270 版 · 2026-12-28

Linux 系统版使用独立 PID 和网络命名空间内的 systemd，软件包 SHA-256 为 `3332f2672b399d668e5329573b4d79d2004d82f7c01b30ce47437335bc5a274a`。本轮涉及 Core 内证书存储、事件投影及已安装 Helper 和独立 Guardian 的停服联动，使用完整 Server 包。两次成功运行均复核宿主服务 PID 未变。

- 证书。首次运行把生成一次性恢复输入的 077 掩码带入安装，安装退出 1。限定到生成输入的子进程后，私有账号通过 PAM 和提权接口真实签发，读取证书为自签且自动续期关闭。工作繁忙、错误密钥、主机、版本、修订、叶证书及证书链均拒绝导出。离线加密导出生成非空密文和核对记录。清空退出 66，Server PID 和索引不变，移除程序后索引仍保留，计划 `uplan-ee1f38695477446a869291c32af36f49`。本轮仅验导出端，目标标识随机生成，未跨设备导入。记录末尾 PAM 计数只统计从宿主交互读取口令的次数，私有账号口令在隔离环境内生成。
- 事件。Core 离线期间，Guardian 事件任务 `a697f861f2d84a93bb177095538328a7` 从第 6 代交给第 7 代，进程 5653 → 5714。故障和恢复重放后游标从 0 到 2，落两条事件、一个已恢复告警。长任务控制器正常重启和强停均只有一个新负载；另验独立证书扫描、保留和清空重装。
- 本机进程内回归。Kestrel 解绑后共享证书文件及续期材料仍可读，拒绝撤销、过时或非 ACME 请求。SQLite 重开后先恢复再故障的重复投递没有新增通知或时间线条目。未验证真实外部 CA 续签、删除最后一个站点或所有事件源停机恢复。


| 本地记录 | SHA-256 |
| --- | --- |
| cert269-certificate-binding-only2.log | `9714f750ec89d1d4bc82b1dd45f56d27d071f080228553b6f64df25222d0edfb` |
| cert269-certificate-replay-only2.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| cert269-event-alerts-only2.log | `d86bda677524c3ac65858b87b2dde7aa65f23b23fc5eec0a7e8508019503790a` |
| cert269-observations-only2.log | `982d3bf24d40012493dfe5c170ab37df54e399d904baa5c37ea1b68870cfd852` |
| cert270-export1.log | `82ecec6969661f0ae1e26f50baa846636c3e8cf8ae6576f58138d7316e012bd4` |
| cert270-export2.log | `a282cadebcaee5d7ecd454f65c277f5db63bb2d60ed590fb143ac7a2236b9a76` |
| guardian270-system270.log | `30ddf9fad3ca67cc03eb3dd01f827b439a26549eec91ba485daa9c77307c88d4` |

### Guardian 长任务 · 271 版 · 2026-12-28

[生产改动 c5e0fc89a](../../RelaxKonOS.Guardian.Agent/WorkloadJournal.cs) 涉及独立 Agent 运行台账，需要验证安装后系统服务、托管进程与卸载器的实际行为，因此使用完整系统版。使用同一安装的共享密钥认证运行意图，比较系统开机标识，并排除仍持锁的原托管进程。未按 PID 认领或终止进程。

| 安装模式 | 复验路径 | 结果 |
| --- | --- | --- |
| Linux 系统版 | 包 `906bac544235af9aaf1289d72d2aa197e2b429ee7436a50a4c27b44639deab47`。[启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 传入 systemd-nspawn 路径、包路径、SHA-256 和 `--guardian-reboot`，以同一私有根目录启动两次。[进程核对](../../Tests/Deployment/linux_system_guardian_live.py) 区分 runuser 与普通用户子进程。 | 首轮用 SIGKILL 终止整个 Guardian 服务组，台账仍为运行中。第二次启动核对安装号未变、开机标识不同，启动已安装的 Guardian 服务，任务 `66c77e8adcd74fc884e3fbced9663e19` 第 1 → 2 代，运行号 `79eff891b1f34f7cbfcba183282e8fb7` → `5334c9fe5cdc49a8bb7dff288af0be1b`。两次启动各只写一条子进程记录，重复启动未再创建，删除后两进程退出。清空计划 `uplan-63ee13c0e6a849f4ad6452599618645b` 六步成功。宿主服务 PID 不变。 |
| Windows 系统版 | 包 `54b0b5ffa9f73eea3932cf5b65a1733285f2a2614f2aaf9383775e12e405c4a2`。Windows 11 家庭版虚拟机 [系统版脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 使用 `-Mode windowsSystem -ConfirmMachineChanges`。 | 控制器 4912 → 356，任务 `ea02295aceed4f83aac67eb341b8bd5e` 从 2 → 3 代，开机标识和运行号不变，原 PID 6780、启动时刻和日志连续，删除成功。事件任务 3 → 4 代，两次转换只产生一个已恢复告警。保留与清空平台数据各验独立 Guardian 接回、原脚本回执不变、变更超时拒绝。最终移除并复查服务、进程、安装目录和暂存目录。 |
| Linux 个人版与 Windows 个人版 | 271 版未验。 | Windows 个人版等交互确认，未用系统版结果替代。 |

本机 38 项检查通过，包含修改开机标识但保留原认证、构造不同开机标识但仍有持锁者、已验证上次开机且无人持锁三种情况。前两者拒绝接管，第三种可退役旧运行。Linux 第一次验收错把降权启动器当作实际负载，第二次恢复通过但测试未带安装 ID 到卸载，第三次全程通过。以上不含物理断电、Windows 整机重启、同一次开机内同时丢失控制器和托管进程后的人工处置。


| 本地记录 | SHA-256 |
| --- | --- |
| guardian271-read1.log | `188f63a5e7287a915dc1e265c56f257a21c566b1feafd0e016af7fea33aa8ffa` |
| guardian271-boot1.log | `9a210b5151883490c8a459a35f879112698f9be11d76cd8ec211c5e560a79e1a` |
| guardian271-boot2.log | `1dacd65f227562987db6e7ef0fbd14085e724dfd1753b859ae6c08ace203fa52` |
| guardian271-boot3.log | `11fd322359a8bf16518d755501c3225b987657ab3e10edadaf99192af73acf58` |
| guardian271-win-upload.log | `7fb1ddfde5b974ae08ee589bf3844a8d158395352a8fb49367355d6efc6fcd42` |
| guardian271-win-system1.log | `c05b83e8d85efd0f1f6fa2320b90eb459bf103403006606ea4ff02f7d79eb9aa` |
| guardian271-win-clean.log | `849a3914bbbc4d4af608d65b775dcd4ab661a26e2322b4b612f1de2240505a63` |

### 入站代理异机密文拒绝与未启用 Guardian 的卸载 · Linux 系统版 · 2026-12-28

[服务和客户端 f54893599](../../RelaxKonOS.Server/Endpoints/ProxyServerEndpoints.cs) 将缺少、损坏、不匹配的授权头及台账解密失败归为需要恢复。匿名订阅的 404 行为不变。代理操作提交前即检查入站台账，失败时不排队。测试涉及 Core 的路由、独立到期进程、Helper 和系统服务安装脚本，使用完整服务端包。托管 sing-box 1.14.3 用途仅为验收私有源站流量。

- [双实例启动](../../Tests/Deployment/linux_system_guardian_boot.sh) 使用 `--expiry-replay`、验收程序归档与固定的上游压缩包。两套 Ubuntu 私有 systemd 根目录在任何密钥生成前分开，只有回环网络。验收程序归档 SHA-256 为 `bfb778361a1206846be45408491bc2baa78c2c3af94ec8b82bd01dce16a7b303`。在源端写锁内捕获四份授权仍有效时的密文、到期索引和授权头。随副本交付安装号、测试凭据编号，未交付数据保护密钥。原机经独立进程、Core、独立进程连续处理三次到期，三份授权失效、另一份继续转发。
- [接收端](../../Tests/Deployment/linux_system_expiry_boot.py) 首先验证空台账。先只放置密文和旧到期索引，再加入外来授权头，每阶段都通过 [实际 PAM 登录与 HTTP](../../Tests/Deployment/linux_system_authenticated.py) 对凭据列表、导出、签发订阅、重启执行四项核验。八次均需 HTTP 409 与 `proxy_server.recovery_required`，不重写原文件、不产生候选或受管服务。只移除复核过的测试副本，重启后再确认可读取空列表。
- 272 版包 `7a9272f6d6e4a1958e072c6324756a914c20e94e6ce27cbec98628664f596070`。首轮接收端启动时抢在 HTTP 监听前请求，在测试中增加健康等待。第二、三轮八项拒绝均通过，清空返回 66，第三轮确认部署修订变化。禁用 Guardian 时原安装脚本仍生成环境文件，但无独立 Guardian 移除阶段，导致卸载器在移除平台前发现意外文件。未放松卸载器的修订校验。
- 273 版包 `a8a1334c9c97f8cf7226993aaca044d3a3d4173c64c0ead92f641ba28d8b517a`。[安装器 e6a041a36](../../deployment/linux/install-relaxkonos-services.sh) 在新装未启用 Guardian 时不生成专属密钥及环境文件。源安装 `rki-e4d10d9afcee1114f6220f0a0019a7e7`，到期任务 `dd2c66226eff408caeb8079e1951c993`。接收安装 `rki-966125a31d5ba0723d9d137a2f58ca2e`，八项拒绝与移走副本后读取空列表通过，清空计划 `uplan-9829786c0ca643c2a42cd17826109310` 五步全成功。源端与目标端的临时根目录随私有环境回收。另用相同包启用 Guardian，服务组强停后第二次启动仅恢复一份任务，计划 `uplan-5c76160a80174f13b9bc5c34ef401b6e` 六步全成功。复核宿主服务 PID 未变。
- 本地。配置脚本 3 项、入站代理服务及队列回归通过。桌面 Release 构建通过，6 项已有控件弃用警告。Android 首次误用旧 Gradle 缓存无法离线解析 Kotlin，改用已配置的缓存后编译通过，入站代理相关 18 项单元测试通过。没有执行实体终端界面交互。
- 边界。两套独立安装均运行在同一台 Ubuntu 的隔离启动环境。本次证明没有原密钥时不能靠复制旧文件激活授权。未证明同时迁移原密钥和旧授权头后的撤销保护，未实现由外部可信来源确认最新撤销进度。也未验证禁用 Guardian 的历史安装已有残留文件时的清理。


| 本地记录 | SHA-256 |
| --- | --- |
| expiry272-checks1.log | `34e0e2ae80e74fd8f1e43ce3c2c1ce20886e656d10c843083a85d723770689f1` |
| expiry272-desktop.log | `8ce4ce52fea2a1cb12ac7557a78e812222bff523984683265e85fced74946926` |
| expiry272-android2.log | `ca457e959a5af9a1b6171e388b9422b479905641866720b3730f417239665eb5` |
| expiry272-replay1.log | `0a8ab0ddcbf1c8efe0c96f723d4f560e04956464b61c2727d67687f6e98d4e67` |
| expiry272-replay2.log | `e9d673d8415dfa416232481eb5fe94411ed0aeb31103c94bdc48a2a18bd7b44f` |
| expiry272-replay3.log | `efe5426db3472573c9be7a5b51d86effdd62db0b174ff79a2cbf58575391e64e` |
| expiry273-config.log | `2d79af721e6ae429576d630a00e22848a5d1ce778ea9133dc71c8be1ce683047` |
| expiry273-replay1.log | `4b5d803badd9263b865d5cf9c65e9c7d56f4468c69b5e6ae663a08166c56323e` |
| guardian273-boot1.log | `78e366bb9d1698a92d44230aea09d1ff621ba619a460226028a4d106cac01d03` |

### 入站代理 · 274 版安装身份与独立到期服务 · 2026-12-28

- 变更 `edf938d53` 涉及 Core 注册、后台责任检查与独立执行器，两个系统版均在隔离环境部署完整 Server。运行时使用预置的 sing-box 1.14.3。未测试版本切换。
- Linux 系统版运行 `Tests/Deployment/linux_system_guardian_boot.sh --expiry-replay`。Server 包 SHA-256 为 `7b2660f52302045c87f547f00435ea0ff3854b8b3d84346da25659381954ceaa`，测试程序为 `6ee02e1c5dbcd1a92952ba09ee7c679a7adf380d3fb270756217ad49522d9c5e`。同一 Ubuntu 的两套独立启动环境依次安装，源 `rki-524285d0504c8de74c61872e1cfc9e96`，目标 `rki-24ed7392993197cf3c8f27b825cc754f`。四份授权起初均可转发，独立服务、Core、独立服务依次接手任务 `05e7845d92014e468ee8b55f5c3dd6c7`，补跑缺失索引的过期任务后三份拒绝、一份继续转发。控制权交接后旧控制端不能重启或导出。
- 目标先缺失授权头，再携带源授权头，最后附加同一批临时测试密钥。每组均通过真实登录验证读取、导出、签发和重启四个请求全部返回 409 `proxy_server.recovery_required`，文件未变。最后一组先用源实例 ID 验证同一份旧副本可读出全部四份原授权和到期计划，再用目标实例 ID 验证读取与调度都被拒绝。清除测试副本后可读空列表。无 Guardian 的清空计划 `uplan-5a7a0490b33b48b4a2f8fb86c227e234` 五步成功，宿主服务 PID 保持不变。
- Windows 11 系统版运行 `Tests/Deployment/WindowsManagedExpiryAcceptance.ps1`。Server 包 SHA-256 为 `cbf73e06580fbd32f3e27f6e43c945b54eeab884d7980e9b0a7a9ca48bf21f24`，测试程序为 `04f25fae83d2ee141ce6d0319f3a94eca2021bf158c0c5d5aea3f7bc8d15b92a`。任务 `355ea6adb4864abf89820821aa5d0c88` 三次 TLS 转发检查通过，修订 2、3、4 发布后 LocalService 均拒绝同密钥、不同 ID 的读取与调度。Core 接回时修订 4、操作 `95576a5e-5af4-499c-a729-908a04d81f1a`、运行时 PID 4100 未变。服务注册、组件、安装目录及本轮暂存目录已清理。

- 本地首次回归发现调度路径直接抛出解密错误，统一保护失败类型后通过。Core 安全测试改为等待真实回执查询并持锁核对，启用与停用模块两种场景均通过，复跑通过。任务编排夹具改用独立临时目录获取发布锁后通过。入站代理、代理配置、订阅、运行时授权与安装检查通过。
- 边界。未重跑 Windows 个人版和 Linux 用户版。`WindowsStatelessAcceptance.ps1` 仅核对脚本解析。Windows 负例变更实例 ID，未在另一物理机加载备份。源身份、源密钥和旧授权头连同匹配台账一起回滚时，正向对照能打开旧状态。当前实现不能证明此类备份包含最新撤销，也没有据此放开跨安装导入。


| 本地记录 | SHA-256 |
| --- | --- |
| expiry274-checks1.log | `e49f778b2c51d80e045136812762283f8b2747fd5fd7eca1097fbc4e035de89f` |
| expiry274-checks2.log | `358627543a19043f0fa73ecc55774e68ab4ceeabf71e34c03563ba5f1e3053bc` |
| expiry274-replay1.log | `9b1814cc92ff713fc1c56f46cb67022df5ccf3744276242f0f670af45ec70fb5` |
| expiry274-win-transfer.log | `655b52b60e9084e4ad1cb69efc21163ec45551065a9c45297da4a02745c9d90d` |
| expiry274-win-system1.log | `99216e277e0ca81cf196f6788346902ca92be36aca9eedde455556bb0e467051` |
| expiry274-win-clean.log | `19c6a571096516b2d12ac77909d4c9c76697da0e072e54926f0c4591d5b6f47a` |
| expiry274-proxy-core-safety-only-1.log | `5fa5bcfdca2ea01320c81aea8aad5ad78ebbd04b5084b038d2387229a9c12cdb` |
| expiry274-proxy-core-safety-only-2.log | `57e39a42feb7a66f815b97d2e7de379f6cba3e9f24009185ecd8b15abc93715b` |
| expiry274-core-repeat.log | `57e39a42feb7a66f815b97d2e7de379f6cba3e9f24009185ecd8b15abc93715b` |
| expiry274-proxy-subscription-boundary-only-2.log | `571e04dcc566f02042dd3a66954bb1ccd2c5df3dc3514782e8e9d50886473942` |
| expiry274-proxy-configuration-only-2.log | `f02c0acb7412df1870f58957033e5fe5e90ec89a78873fef6b1182a3220a81ee` |
| expiry274-runtime-authorization-only.log | `3d475986d9449b00a2da6907c8453f6a9cfa7bfa9583f4e6e6796c23b55af438` |
| expiry274-runtime-installation-only.log | `4cec751cf0f1c5b093285b6af9b4761c0172b51d15623ae0dcd16cb416a07e5c` |
| expiry274-tasks2.log | `c9f84fb8853d8a705fd0db072eb166e4d841e72f8924669223a7e9f421338c0f` |
| expiry274-tasks3.log | `a2fb83feb3195b5337cf8ca2e00422db979ffb206ca3bc213d531a4a85fb9e2b` |

### 卸载清空 · 275 版文件占用与同身份重装 · 2026-12-28

- [Windows 卸载引擎 d5e26a93b](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1) 的删除顺序影响安装记录及宿主身份，需要在空白虚拟机安装完整发布包。未选择移除任何第三方组件。系统版包 SHA-256 为 `2e2a2e475f25fe0d8302f00ecd7957e0237c9ec764c73fa054fd3c189a027719`。
- [本地临时目录检查](../../Tests/Deployment/RetainedWindowsComponentChecks.ps1) 在修改前复现根目录文件被占用时身份丢失。改后分别占用根目录与部署目录中的文件，验证 Windows 错误码 32、保留的两个文件字节不变和解锁后删除成功。Guardian 独立保留、Windows 清空阻断及启动器一致性检查通过。
- Windows 11 系统版首次测试到达共享冲突，但脚本没有捕获被 PowerShell 再次包装的异常。核查现场后以保留的 `rki-d4b2ebc69d0d95cbda65970027002c2e` 重装，身份比对、健康检查及新计划 `uplan-f647076268f740a6ba86f537a3db970e` 五步清空通过。此轮未核实失败回执。
- [第二轮验收脚本](../../Tests/Deployment/WindowsPurgeRetryAcceptance.ps1) 核对底层异常、错误码和占用文件路径。重新解包、安装且不启用 Guardian，锁住部署目录的普通文件。计划 `uplan-f4bb2926ddbf46808eefb91f1272b986` 已完成 `platform.binaries`，仅 `platform.data` 失败。核实服务注册、程序目录及数据根下的 server 均已移除，安装记录标记已卸载，保留的实例 ID、JWT 密钥及审计密钥与首装相同。解锁后复用 `rki-0da4eb28e889edd1457afb814316e9c3` 重装，身份复查与健康检查通过。新计划 `uplan-8ac72236d06f4a27beee7e3655d2c4ed` 全部五步成功。再次检查无服务、进程、组件目录、程序或数据根，暂存目录已清理。
- 限制。此处只证明普通文件占用时能保住重装身份。已经删除的业务数据无法恢复。未模拟断电、最后两个身份文件删除期间的中断、第三方组件移除或 Windows 个人版 UAC 操作。Linux 卸载器没有变更。


| 本地记录 | SHA-256 |
| --- | --- |
| purge275-original.log | `c6a899db75acee1662b6f823c6c5317d15882558068c8b3981239b9afc22f682` |
| purge275-after.log | `b2ff515746854ab3dcc6029ac42e48815c13d83b3af36f09413835560e00ab68` |
| purge275-retained2.log | `b65d1c49a87f864302ea06fc00c685edb7477388dab63eb5bce9f426e3bfd331` |
| purge275-publish.log | `a3cd645c805459f3f7c7b2a4fac0205ec54a10bf550ca377c618b2428fd5be85` |
| purge275-transfer.log | `a4cffca0304da670a92361f3df7d160c84cebf3d7be12e9287219f15fe3b557b` |
| purge275-win-system1.log | `471392c53ab57b880bc6820e4fdbad0e586856a876651e1e4b4bfc688b80fc6a` |
| purge275-win-recover1.log | `2891715bef59203cc9fbc3668350934aa151d6302c3078c80615d98844423234` |
| purge275-transfer2.log | `e9665a98bd71b00277702bcab9595585450653a32336ab5beb8ec68f3f4c6817` |
| purge275-win-system2.log | `947312144deddad7f8223d55ccb4a425de340cdeae73944d81ee41a9e5d8dcae` |
| purge275-win-clean.log | `446cd5cd94f672925d3d50ae8f3f3b4449dcbed63fafcfba3ad99e79e912a609` |

### Guardian 长期负载 · 277 版同次开机结案与跨次开机恢复 · 2026-12-28

[生产改动 cb11610c9](../../RelaxKonOS.Guardian.Agent/WorkloadReconciliation.cs) 涉及独立 Agent、托管进程和系统服务登记，在同一 Ubuntu 的私有启动环境安装完整 Linux 系统版，宿主服务保持运行。用 [启动程序](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--guardian-reboot` 模式连续启动两次。[检查程序](../../Tests/Deployment/linux_system_guardian_live.py) 经专用 IPC 登记开机启动任务，分别检查降权启动器、普通用户 Python 子进程、输出、进程号和数据库中的运行号。

- 276 版首次使用的传输脚本仍固定为旧包摘要，在传输前拒绝。改为本次包后，私有环境中 `systemd-run` 缺少系统总线，未运行到核查命令。改用受控进程环境验证退役和接回。277 版改为直接核对已安装的配置及服务文件摘要，另测调用环境污染、登记错误和自动换代。最终 Linux 包 SHA-256 为 `f34f085e5df3db8186ae82795e9f18e8da9efe4f22774af979c458c6b5afdb6d`。
- Linux 系统版任务 `2b27afd27c29470a9d8d474df85e6b05` 第 1 代被整组强停。核实启动器和实际子进程均已消失。服务仍在线、未确认影响、错误运行号、运行锁占用、改写启动应答、环境文件与服务单元任一登记摘要偏移均未退役。命令忽略调用环境中的伪造数据目录与密钥。
- 第 2 代仍在同次开机，拒绝再次启动，启动记录仍只有一条。停服后以原运行号 `233e2eb3f2e54b1aa7927fe58772637e` 确认退出和外部效果，核对同一任务、代次、开机标识及单条退役回执。重复确认被拒，命令没有启动进程。第 3 代按开机定义启动 `96247c72f2514e7ca255412e6c43323b`。重新整组强停，再以相同根目录启动，核对开机标识已变，第 4 代启动 `a001b9e5f2254d029aced3fd6a25deac`。每次重复请求均未派生额外进程。删除定义后六步清空计划 `uplan-dc10b4a53d194f8a81742fff380d09f6` 成功，宿主服务 PID 未变。
- Windows 本机在临时目录运行独立 Agent，控制器强停后验证原 PID、创建时间、输出连续性、重复启动及删除。另通过 38 项 Guardian 回归。未在 Windows 系统服务或两种个人版执行人工退役。
- 边界。只处理有可验证启动应答的 Linux 系统版长期负载，要求管理员另行核实控制组之外的工作及外部副作用。没有证明未知启动、整机断电、PID 复用或外部副作用可自动恢复。退役会删除该运行的日志，保留工作负载定义和退役回执。


| 本地记录 | SHA-256 |
| --- | --- |
| guardian276-boot1.log | `09250b03c7bcdeb1655146e24eeeafcd1805fa5698eb368110614714015eb1af` |
| guardian276-boot2.log | `f32855e05c29eb24baa054a81b92a5b1c6015d68bda23f0c23958e376279d450` |
| guardian276-boot3.log | `bb99a367897d6852e6822f67d93f1cec0143049b3707818d4b221e4593336ab6` |
| guardian277-publish.log | `420e6a32c512d57775015c827ba11d88ab4b4d6a251ec36cc98ee2c221b7264b` |
| guardian277-checks.log | `5d0f1978c37e92af45967a1a95ccf16add1b86289f3f7912f19c2740723a3ee4` |
| guardian277-live.log | `10dbf6fada8a40a362cd64049f51bccc3f3c1afd48d70bd947bd6a24138bbf42` |
| guardian277-boot1.log | `07d0b0a5fae60ef772b5625543a7e1b2db14048b45ab1948d0cc8e514f8db934` |

### Guardian 长期负载 · 278 版同次开机人工核查 · 2026-12-28

[生产改动 715e4f7d7](../../RelaxKonOS.Guardian.Agent/WindowsWorkloadRecovery.cs) 需验证已注册的独立服务、执行账户、运行应答与停服状态。两端均使用包含 Guardian 及安装登记的完整系统包，未替换管理模块。两种系统版在退役事务写入前再次检查服务、原运行锁和进程。

- Windows 11 系统版包 SHA-256 为 `37f53eba0f2a8a905531698ce7cdb9f4ac49e15a4e112ca6c9c8c5a81fc411f5`。先前尝试直接将 PowerShell 登记为负载，按预期的安全限制返回 `guardian.validation_shell_not_allowed`，未完成退役验收。核对安装范围后按计划 `uplan-16617dd0440f496290d3b4741a953d6f` 清空。改用 [专用测试程序](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/Program.cs)，首次未还原 Windows RID 依赖，完成还原后发布通过。以 win-x64 自包含发布目录的内容生成 `fixture.zip`（SHA-256 `09a4ac21cd67c4981b9b79a5df0de602beeba7c5896ba42a2b7c2d37a504d4ad`），和 [测试脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 放在一起。在空白虚拟机以管理员运行 `-Mode windowsSystem -Bundle <解包目录> -GuardianTreeSha256 <测试包摘要> -ConfirmMachineChanges`。
- 新安装 `rki-762c88382ce23b01fb7048eed522fc54` 经真实 IPC 登记测试程序。核对控制器、托管进程、14 秒的父进程和 30 秒的子进程。先后强停控制器和托管进程。原进程 6124 存活、原进程退出但子进程 8712 仍存活时，命令均拒绝结案。两者自行退出后，可以审查原运行。漏传确认、错误运行号、重新加锁、配置末尾增加空格均失败，原记录未变。
- 任务 `dc0379912f7942f0a43d58ec0953f111` 的第 1 代运行 `88140da5853d47738f427ef56bf00e80` 经确认退役，核对单条回执，拒绝重复确认。第 2 代按原定义恢复为 `ab67d4786e6149d3b413bb37a95c1bc5`，重复启动和删除验证通过，Core 仍为 PID 7248。再用另一负载只强停控制器，第 3 代接回 PID 1424，开机标识与进程创建时间未变，日志连续。清空计划 `uplan-f5eab9045fff47599a7a446027953e93` 六步完成。复查无服务、进程、安装目录、测试程序及暂存目录。
- Linux 系统版包 SHA-256 为 `9a37059613ed9a68b16fc7feaa2815d6c05cac8b73470e50497ef611ae36cb3b`。同一 Ubuntu 的私有环境复跑 `--guardian-reboot`。任务 `ba4cc5c716514214a2f26229c0e6d7aa` 第 2 代拒绝重复启动，核查后第 3 代单次恢复。隔离根重新启动后第 4 代单次恢复。六步清空 `uplan-9b1a58af12fa4314a7becd2929c3077d` 成功，宿主服务 PID 未变。
- 本地 `--guardian-read-only` 40 项、`--guardian-agent-live` 临时进程测试通过。Windows 只核对原 PID 和可见直接子进程，不能排除已脱离的其他进程。人工确认仍需核实所有外部影响。未测试整机断电及 PID 真实复用，未在个人版执行。


| 本地记录 | SHA-256 |
| --- | --- |
| guardian278-checks.log | `3792c28f9e5049007bef0f08795774eaa368b1bfaba862810fd950a0b536f87d` |
| guardian278-live.log | `10dbf6fada8a40a362cd64049f51bccc3f3c1afd48d70bd947bd6a24138bbf42` |
| guardian278-transfer.log | `b2344502fa79143e9d70c9667c68a9c8bc5e3cff0abc3943c812f444d61ae632` |
| guardian278-win-system1.log | `f26a141c73b905947f05ea52614ccce1ef1646c689618f47e26df18c26542c5a` |
| guardian278-win-reset1.log | `77bbcca4da243acb7f5f9f9cef0c33216d4b1a20011feedfa5c620f13810cef2` |
| guardian278-fixture-transfer.log | `bc5c27217579ff9e1ff93d2348bc8ddd3c960d1128e22d63451114d4b4e711d2` |
| guardian278-testtransfer2.log | `93c9ddd8d33b889b842e8118307e1b635e70499ac2abe39113a60e3d69e09ec0` |
| guardian278-win-inspect.log | `d8a9d3242b498d42edd5cf14e01aa3437d096e5acbdb5d8afa9a8f816b1bf642` |
| guardian278-win-system2.log | `eba52aca368f0e5ac4a4e8a592889574cdd4fdd2110e0c4db59eca37d89768d2` |
| guardian278-win-clean.log | `acc884aa79f2103a9b36559185c8c752ecabef2759d2d8da7051b2b882e2bb24` |
| guardian278-linux-publish.log | `51ed2d873da4ad57f9ed9cb55c1a2e166f0945955efb9d31ee281937024ea981` |
| guardian278-boot1.log | `e4cda9ac2d1cbd4e33953807ac1803f3f057e39400da11044045357eebf7f6bf` |

### Guardian 长期负载 · 279 版个人版进程组和平台清空 · 2026-12-28

[生产改动 5a74641fc](../../RelaxKonOS.Guardian.Agent/LinuxUserWorkloadRecovery.cs) 涉及独立托管进程的启动、用户目录归属和离线结案。两种 Linux 模式均从完整包安装，SHA-256 为 `451f6c14d8e961b052558960acec39250270f0de9885157248f316b8e358e741`，未单独替换管理模块。

- **Linux 个人版**。在 Ubuntu 普通用户的独立 HOME 和 XDG 目录运行 [用户安装验收](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，传入包、摘要、`true --authenticated`。8 次 PAM 输入检查通过。先验证一次性脚本完成 201 次后已逐出结果的旧键仍不能重放。保留和清空平台数据两种卸载均实测独立任务进程继续运行且原密钥不变。仅杀控制器时任务 `ddaf06a883ab4ae98708508147d1139f` 第 1 → 2 代接回原进程 1670498，进程创建时间、日志连续性和观察者游标核对通过。
- **清空后独立结案**。第 3 代运行 `6149fb9828fa432c8ab93c3f4e32300e` 使用真实普通用户的父子进程。选择保留 Guardian 并再次清空平台，确认 Server、平台状态目录和程序目录均已移除。先后强停控制器和托管进程 1674603。负载 1674615 仍在时被拒，负载退出后只剩同组子进程 1674618 仍被拒。子进程自行退出后可以审查。变更归属文件、改写组号及认证记录、密钥权限改为 0640、替换控制器 PID 为存活 PID、另持运行锁、传入错误运行号或不确认影响均不能结案。恢复原值后离线结案只写一条回执，原号重放被拒，命令未创建平台数据或启动任务。
- **重装**。相同独立目录接回第 4 代，开机标识未变，运行号 `7ba54123c0744e51841dc5be0239d6c9`。重复启动没有额外进程，删除定义后负载退出。套件另验移除 Guardian 的保留计划 `uplan-acad3e44cfee4087802921f201b19f5d` 五步和清空计划 `uplan-73ebaf98573445039d6fc5878e54a356` 六步。新安装恢复的加密 Guardian 定义默认停用，显式启动、旧 Git 引用拒绝、浏览器和 Guardian 撤权均通过。
- **Linux 系统版**。同包以 [隔离启动](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--guardian-reboot` 复验任务 `fd4dff4cc4044dc1b758f33388087b20` 第 2 代拒绝重复启动、第 3 代同次开机恢复、第 4 代跨开机恢复。清空计划 `uplan-03b96c9b644b4808861029e4557f3b4b` 六步完成，宿主服务 PID 未变。
- **边界**。Windows 本地 40 项检查与临时 Agent 实进程测试通过，本版未重跑 Windows 安装。Linux 个人版只自动核对原进程和原进程组。已脱组进程和外部副作用仍须人工核实。未验证跨账户调用、真实 PID 复用或物理断电。未报告启动的记录及缺失组证明的旧运行不允许用此命令结案。


| 本地记录 | SHA-256 |
| --- | --- |
| guardian279-publish.log | `4b8dac097a7dc0ab1da88b45db8d7ebebe0f610043def6b12e1b5a084c273d25` |
| guardian279-user1.log | `20851d5b4dede6ad9ee54d4511c929b5188a3d6b46b1b84289fb77f5becf2b91` |
| guardian279-boot1.log | `84cdc236376aec1e50a2e5b74e527e7124fa5b2b8eeed7a81ff2f77a19e6f498` |
| guardian279-checks.log | `4ea416b5952fcd2bb5eb235705c15dd839d1fa8c1f32ca4ee159896a88bacc9c` |
| guardian279-live.log | `10dbf6fada8a40a362cd64049f51bccc3f3c1afd48d70bd947bd6a24138bbf42` |

### 文件服务 · 第 280 轮 Samba 双端交接与空数据目录 · 2026-12-28

使用验收程序 `3550f80ce`、客户端提交 `e82796187` 和 279 版 Linux x64 发布包，SHA-256 为 `451f6c14d8e961b052558960acec39250270f0de9885157248f316b8e358e741`。本轮修改位于客户端和测试程序。服务端沿用原包的 Core 与 Helper，在 Ubuntu 私有网络和挂载命名空间内启动完整系统版，以便独立验证 PAM、Helper 管道、Samba 重载与平台数据目录切换。宿主未替换模块或服务。

| 应用与安装模式 | 实测结果 |
| --- | --- |
| 文件服务，Linux 系统版，Windows 桌面客户端 | 真实登录后通过桌面 ViewModel 加载外部共享，列表仅缺最终有效访问证据。展示移除证据不足，阻止混合草稿预览。还原备注后通过只读标志评审、确认及主机提权。操作 `b4f79359-c2bc-47d2-b4b4-4ad974bc4fb0` 已验证，审计已记录，无归属台账写入。独立核对 include 精确字节，认证 SMB3 上传和下载成功，匿名上传失败。 |
| 同一系统版，Android 模拟器接管 | 当前设备查询桌面操作返回 404。通过生产仓库重新观察并评审，操作 `85282d62-b5d4-4db3-88e6-b3a8b2282e95` 恢复只读，回查结果一致且本机待处理记录已清除。认证下载与原字节一致，写入被拒。旧桌面登录仍能观察共享，查询原回执、预览和使用交接前的评审提交均返回 403。 |
| 同一系统版，服务重启与平台身份更换 | 保留数据重启 Core、Helper 后原设备能查到两次备注变更结果，重复提交没有重写文件。交接完成后另将测试实例的 Core 数据目录移出，创建空目录并更换实例、签名和审计配置。Core、Helper 停止期间 SMB3 可读且拒写。重新启动后旧登录返回 401，旧操作和共享引用返回 404。新登录重新发现同一外部共享，可修改并恢复备注。主配置和 include 恢复原字节，smbd 主进程号未变，已上传文件保留。 |
| Linux 个人版、Windows 两种服务端模式 | 本轮未测。Windows 个人版待用户在场复验。Windows Server 角色、共享移除和 SMB 组件清理仍未通过。 |

复核使用 [独立系统启动脚本](../../Tests/Server/run-squid-systemd-linux.sh) 的 `samba` 场景，第 4 个参数为解开的 Samba 包根目录，第 5 个参数为 SSH 用户持有、权限 0700 的临时交接目录。按 [客户端驱动](../../Tests/Server/drive_nginx_handoff.py) 的 `exercise(..., smb=True)` 调用 [桌面检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/SmbHandoffChecks.cs) 和 [Android 仪器测试](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/smb/SmbHandoffTest.kt)。[独立检查](../../Tests/Server/samba-systemd-live.py) 在桌面提交、Android 提交、交接完成和更换身份后逐次核对配置、进程和 SMB3 访问。另覆盖重载失败补偿、冲突预防及预授权文件拒绝。宿主服务主进程号保持不变。

两轮均完成交接，第二轮增加空目录复验。表中操作号来自第二轮。日志末尾的 `PAM checks 0` 是外层脚本为个人版交互式输入保留的计数，系统版由实例内和客户端的登录断言核对。桌面文件服务测试、共享对话框检查和 Android 5 组 65 项单元测试通过。交接测试使用真实客户端逻辑和测试确认回调，未覆盖人工点击或实体手机。SMB3 访问在隔离实例的回环接口完成。更换数据目录未运行整机卸载器。

| 本地记录 | SHA-256 |
| --- | --- |
| smb280-desktop.log | `cee9a97e936005521dd8ac9df1906ffffeb2b232c50c07cd8115c67ab5a98f29` |
| smb280-unit.log | `a9bb3d4c5fb7eee82c859f2f8f2bdcc16ce2fee6fb7663556c100b313593344a` |
| smb280-android-summary.log | `b3b527a1b32231ac62f33fe594e1b09278afee455b9f22b0927665c768a51653` |
| smb280-assemble2.log | `6643f0819005d8cb04a858ea60ed7ee2de6dafc97d739d2636b5283c5fd8dd17` |
| smb280-dialog.log | `ca1e372eda33ff21bc55d7ba2aed8743f8e890dd7d053c90723a9f3e7250c1d8` |
| smb280-cross1.log | `0867f7e13abf485bcfba7705afdb361657fe78d3b35872430922edc72880fbbb` |
| smb280-cross2.log | `1fc082e9ce644f180b059d9d286c3c63075a897c9a4cc4f613d5ff1d3475429b` |

### 数据库 · 第 281–282 轮 Linux 系统版多实例与控制目录 · 2026-12-28

原生发现与 MySQL 查询修复 `db652d074`，独立模块观察入口 `67a04ba6a`，复核脚本 `ff3396e70`。实机使用 282 版 Linux x64 Server ZIP，SHA-256 为 `d6fbdc3c87fe1d6fb5f36bc901e2af3b03f7e8a662040d44e8c3958cc3e35f2c`。改动涉及 Core 注册、原生观察及 Helper 查询，因此在独立系统根部署完整 Core 和 Helper。宿主的 Server、Guardian、MySQL、PostgreSQL、Samba、Squid、Nginx、Docker 主进程号未变。

[私有系统启动方法](../../Tests/PostgreSql/README.md#native-discovery-with-a-fresh-platform-identity)使用 Ubuntu 26.04 宿主上的 Ubuntu 24.04 amd64 独立系统根，Ubuntu 软件源签名校验通过。仅回环网络，PAM 登录，非特权 Core 与独立 Helper 通过本地套接字通信。[实机断言](../../Tests/Server/database-systemd-live.py)通过后删除临时根及发布包副本。外层脚本记录的 `PAM checks 0` 为个人版交互式输入计数，系统版登录在实例内完成。

| 应用、模式与现场 | 核对结果 |
| --- | --- |
| PostgreSQL 16.16，Linux 系统版 | 启动两个同版本真实集群，其中一个使用形似受管实例的名称。两个都可见且为运行状态，均无维护授权或备份计划。没有补建 PostgreSQL 控制根。 |
| MySQL 8.0.46，Linux 系统版 | 启动默认单元和带实例标识的单元，各有独立数据与本机套接字。模拟旧版本台账后，对应单元显示漂移，默认单元未继承版本或维护权。损坏台账时保留两行且报告部分覆盖，移除台账后两行仍可见。 |
| MySQL 只读查询，Linux 系统版 | 控制目录缺失、已有空目录、已具备锁和台账三种正常查询均未改变目录及文件快照。缺锁、占锁、权限过宽、台账为符号链接时返回 503，未自动修复。 |
| 数据库可用性与重建，Linux 系统版 | 单停 Helper 后两种引擎的四行仍可见，均为部分覆盖。双停期间和新签名身份、空数据目录启动后，四个独立 SQL 标记值分别保持 5432、5544、41、42，四个数据库进程号不变。旧 MySQL 引用返回 409，两种引擎均拒绝用不存在的凭据签发连接引用。 |
| 独立数据库模块，本机专项 | 两种注册形式均核对四条目录查询、两条凭据入口和三条原生观察路由。无运行代次时三条观察均返回 503。跨代实例和连接引用由观察器测试验证失效。受管主、附加实例的正确维护标记与备份计划隔离用受控 Helper 响应验证。 |
| 未通过或未覆盖 | 未用已签名运行中的独立数据库包在线切换。实机是内置模块，使用原生 SQL 客户端核对真实数据，未通过平台凭据建立 SQL 连接或枚举对象。未验证完整受管数据库正向接回、硬件断电、安装器整机卸载、Linux 个人版及 Windows 两种模式。 |

首次隔离启动遇到 PostgreSQL 空监听参数引号和最小根缺失系统总线的问题，修正后以 Core 账号独立检查服务状态。MySQL 在自定义运行目录无法创建套接字锁，改用各自独立数据目录内的本机套接字。第八次运行通过基础检查，第九次加入独立停 Helper、四套数据独立回读和缺少凭据验证后通过。

回归入口为 `dotnet run --project Tests/ServerModules -- --database-endpoint-boundary` 及 `dotnet run --project Tests/Server/RelaxKonOS.Server.Tests -- --observations-only`。

| 本地记录 | SHA-256 |
| --- | --- |
| database281-module2.log | `2ee30c72e896c5232b9afade528254c68b5aebe834ba41a60e267699814cf2a3` |
| database281-obs2.log | `1bc74bd94aed5bcebc742e6dc2bccf54e5e3296990678dcc4c25816c9866f36b` |
| database281-publish282.log | `e2e239e102de1b7d85496034872e5960449804ce420facdd7eecf3872cec395d` |
| database281-base1.log | `b44ee9db125724af9dbc1fbcfa2f9fa78b143ec24255d88f78d840f2d4cac787` |
| database281-bus.log | `7a83804ebfa2164a9a1413741e4e4c0818fe39bd399b3752397dd62f47f5ac5c` |
| database281-live8.log | `6d68e6a0326ae4d867a3f207aba932002bf808353b695d8800fc9408f65bf423` |
| database281-live9.log | `b828bc91cae660175ef444c39d2a4b4de35ac7bf08da97517d8b4d7ba0b45e9e` |
| database281-cleanup.log | `f28e29cddc30d96d1c0292f1eaf3d6f73ce0514971c1d1009b31c3f977fdbf1d` |

<a id="database-sql-284"></a>

### 数据库 · 第 283–284 轮 Linux 系统版 SQL 授权与 Windows 桌面端 · 2026-12-28

连接引用和按钮 `b95f90736`，部分结果显示 `c43db0267`，Core 驱动及配置 `7807c7f4a`，实机脚本 `2bdf3a9e9`。本轮更改了共享协议、Core 注册、命令入口及驱动依赖，故每次用完整发布包启动独立的 Core 和配套 Helper。284 版 linux-x64 Server ZIP 的 SHA-256 为 `bbb428c45ea4f13932231314b151e4d1d946417942b8d09194ecf9ed2fef62fb`。

复现步骤见[数据库隔离启动](../../Tests/PostgreSql/README.md)和[封装配置说明](../applications/RelaxKonOS.DatabaseManager.Design.md#配置只读连接)。Ubuntu 24.04 私有 systemd 启动使用真实 PAM、非 root Core、Helper、PostgreSQL 16.16 和 MySQL 8.0.46。网络只含回环接口。Windows 测试进程通过 SSH 私有套接字连接受测 Core。TLS 保护的是 Core 到 SQL 的连接。两次桌面联调均通过，第二次增加了表上限和子级请求检查。宿主受监测服务 PID 未变，已移除本次系统根及上传包副本。

| 应用与模式 | 核验结果 |
| --- | --- |
| PostgreSQL，Linux 系统版内置模块 | 授权本地服务与独立登记的回环目标都列出 `public.acceptance`。用相同地址、端口、证书和登录信息换成第二个集群后，原连接读取返回 409，原集群标识无法通过新测试。另行固定第二个标识后读回对象。257 张授权表返回 256 个不同引用，报告 `database.truncated` 和部分覆盖。额外未授权表不可见，子级请求报告不可用。 |
| MySQL，Linux 系统版内置模块 | 指定原生服务返回 `sample`。同机第二实例的 UUID 无法通过原地址核验。签名吊销列表在隔离系统内实际被请求。测试覆盖 Ubuntu 原生 8.0，不代表受管 8.4。 |
| 两种引擎，Linux 系统版 | 重跑四实例和平台身份重建基线。两种引擎都拒绝错误密码、错误服务标识、随机凭据引用和不受信任的证书。另一用户的 PostgreSQL 配置不可见，密钥缺失和 MySQL 绑定名称被改时都不提供凭据引用。维护权保持拒绝，主机控制目录未被创建。 |
| Windows 桌面客户端访问 Linux 系统版 | 实际 AuthSession、SDK、视图模型经 PAM 登录，切换引擎后旧连接清空，分别返回授权表名，撤销测试应用的读取许可后不再显示选择和结果。另用 Avalonia 无头窗口验证三语按钮绑定、无法解密、部分和拒绝状态。未执行桌面整包安装或人工点击。 |
| 独立数据库包，本机专项 | HTTP 测试验证签名包完整性、上传、计划及应用，安装回执为 `AwaitingRestart`，原宿主健康状态保留。代次切换拒绝旧引用由专项验证。未验证实机独立 ModuleHost 包接管和在线换代。 |
| 本轮未覆盖 | Linux 个人版及 Windows 两种 Server 安装模式、Android、跨物理主机 SQL、受管维护正向接回、物理断电和整机卸载。Windows 个人版 UAC 复验仍待用户在场。 |

283 版先遇到 PostgreSQL 字符串引号及 Npgsql 认证方式参数问题。284 版初次 MySQL 未启用 TLS，修正证书位置后驱动仍拒绝无法验证的证书链。补充隔离 CA 的签名吊销列表后通过，未降低证书校验级别。失败运行和临时诊断程序不计入通过结果。

本地命令入口为 Server.Tests 的 `--observations-only`、ServerModules 的 `--database-endpoint-boundary` 和 `--module-package-http-checks`，以及 WindowPreviews.Tests 的 `--database-scope-only` 和 `--database-live`。

| 本地记录 | SHA-256 |
| --- | --- |
| database281-base283.log | `b44ee9db125724af9dbc1fbcfa2f9fa78b143ec24255d88f78d840f2d4cac787` |
| database283-live1.log | `16fb3c857764ac3e018c17435c035c6c6f37a36bd52939b41fcdabf3bc18b5ca` |
| database283-live2.log | `b4ad7b885f2194fa29383c64ef076b7927096eb89859277519a0d26a46444411` |
| database284-package.log | `c61b78afdabee02fa8068a51a2a397bb66b3357e459d560a9395d859da79d08a` |
| database284-driver.log | `660482a285cf4227efac77985c413569ec165ac1a9dde16766005bdf94b3b25d` |
| database284-desktop.log | `de1579e5f7a0cb482f7d29011cd4b185983dac88120a99c64a2d0d40839d2dc5` |
| database284-module.log | `57890c8428ef5ace84b7b8f759a904ed58c095e2ea8e530186d108ef1233ee6e` |
| database284-signed.log | `d42ec378055e76f5f34717135947de02709e6d8faa75fb91243eb2e3cb300aa3` |
| database284-live2.log | `51d7925da6761446c3531a3ac416ef838d93fd469a5fef5d0ea79f94f80b9148` |
| database284-probe1.log | `9588cdbfe0ed8cee2cfed420fd8d095fd949148e9588b68b4435111779d57fea` |
| database284-desktop1.log | `3dff77147a360c4eb960551475e731a8630598b30fd50c4d062c81675e00aa6f` |
| database284-desktop2.log | `4b76f436e6b0b68dccf85ecca6d925c4c93c0e0ac85da12ddbbc37e8a1fa2917` |
| database281-cleanup284.log | `f28e29cddc30d96d1c0292f1eaf3d6f73ce0514971c1d1009b31c3f977fdbf1d` |

<a id="database-windows-285"></a>

### 数据库 · 第 285 轮 Windows 系统版服务保留与重装 · 2026-12-28

Windows 11 Home 隔离虚拟机 nanami。通过已核对主机指纹的 SSH 直连，使用管理员 PowerShell 7 安装 win-x64 Server 285，ZIP SHA-256 为 `f74df786348128cbda3791edc750ea4693a2d1eb4f4b6f2321edbecf35db05a5`。虚拟机开始时没有系统版安装或对应 SCM 服务。本轮验证完整的安装器清空、重装以及新协议，使用完整 Server 包。全程只监听回环地址。

脚本提交 `298151d19`。在没有现存 PostgreSQL、MySQL、MariaDB 服务和普通共享的隔离机安装系统版，使用[普通账号验收入口](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)加 `-ExpectedInstallationId <本次安装号> -ConfirmMachineChanges -ConfirmDatabasePurgeAndReinstall -BundlePath <解包目录>`。该选项会清空系统版并重装。完成后按新的安装号卸载测试实例。[数据库检查](../../Tests/Deployment/WindowsDatabaseObservation.ps1)只创建不启动的测试服务。

| 应用与模式 | 结果 |
| --- | --- |
| PostgreSQL，Windows 系统版 | 空清单确认完成。新增一条禁用的 SCM 登记后发现一行，服务已停止，凭据引用为 null，不可测试、读取对象或维护。伪造凭据不签发连接。 |
| MySQL，Windows 系统版 | 空清单确认完成。MySQL 与 MariaDB 前缀各一条，分别显示为停止的原生服务，不推断维护权、备份或连接。未登录清单请求返回 401。两种引擎的成功响应均验证 no-store。 |
| 系统卸载和重装 | 清空回执 `uplan-0b6af00f559045a6a40e598c32f991e4` 成功，最后一项为 `platform.data`。系统版服务、程序和数据目录移除。三条测试服务的名称、显示名、禁用状态和可执行文件路径保持不变。新安装使用不同安装号，重新登录后三行均恢复可见，逐个用旧引用测试返回 409。 |
| 清理 | 删除本轮测试服务、临时账号和配置文件，再次卸载新系统版并清空，确认程序、数据目录及测试服务均不存在。首次上传的残留接收进程持有未完成文件，经核对进程号、启动时间与命令摘要后停止，复查并移除本轮测试目录。原有个人版目录仍存在。 |
| 未覆盖 | 三条服务均为禁用的 SCM 测试登记，未启动数据库进程，未验证 Windows SQL 驱动、运行中数据库或业务数据保留。未运行个人版安装器和桌面 UAC 流程。本地 `--module-host-checks` 验证通用隔离进程、代次和回收，未计为独立数据库模块在线换代。

| 本地记录 | SHA-256 |
| --- | --- |
| database284-host.log | `aca0c45f1eb77573658abbbda524e81dcaafa62a514169aab07bdd874446944c` |
| database285-package.log | `164fdabad54c0ebc8bf6353c13c90e134c5a8f875b8313b988e3b84d4f68232c` |
| database285-send2.log | `96f0b2c10a3f975dd7f3331d36d69fdcec25dedcda8abae303a926397cf60082` |
| database285-live1.log | `20240aa254a19985a832578ecd9a82a10f04c7614416b71898dc64e07abfebb2` |
| database285-cleanup2.log | `a7e64021a65de6a25f0accf037566de50d3d1f12309e391ed3da080a05d4e0ba` |

<a id="database-module-286"></a>

### 数据库 · 第 286 轮 Linux 系统版独立模块接管与在线回退 · 2026-12-28

[复现步骤](../../Tests/PostgreSql/README.md#signed-database-modulehost-lifecycle-on-a-private-linux-system)及[测试脚本](../../Tests/Server/database-module-live.py)分两次提交，分别为 `45087ac9d` 和 `7e96a855b`。沿用第 284 轮 linux-x64 发布物，Server ZIP SHA-256 为 `bbb428c45ea4f13932231314b151e4d1d946417942b8d09194ecf9ed2fef62fb`。在临时 Ubuntu 24.04 系统根用正式固定启动器、非 root Core、独立 Helper 和真实 PAM 验证。仅为该启动创建只授权数据库模块的签名测试源，使用官方提供方策略，签名后移除临时私钥。未向正式目录发布或改变宿主信任。

| 签名包 | 最后一次桌面联调的操作号 | 安装与核验结果 |
| --- | --- | --- |
| 1.0.0 | `f9a589a9-5a89-40a1-94b7-42ee2e34f90c` | 从随附模块切换到独立入口。上传和计划应用返回 AwaitingRestart。受测 Core 与 Helper 重启后原回执为 Succeeded，独立模块报告运行且健康，MySQL 状态和两种真实 SQL 查询可用。 |
| 1.0.1 | `734b60ae-30f0-4699-942a-627367355d37` | 仅发布新版本数据库观察程序集，包计划应用成功。模块清单、运行版本、健康和摘要一致。旧连接返回 409，新连接读回授权表。 |
| 1.0.2 | `7f09a434-457a-4da9-bf7c-4a705cc96700` | 专用的不健康测试入口，回执为 Failed，问题码 `module-host-update-rolled-back`。原 1.0.1 恢复运行，旧连接返回 409，重新连接后 MySQL 状态、MySQL 表和 PostgreSQL 表均可读。 |

每次重复应用同一包计划都返回原操作号。1.0.0 与 1.0.1 使用同一功能代码的不同程序集版本，发布目录中的数据库入口 DLL 摘要分别为 `7eb2862ed6b6ec662c1643257f4103bfc5a1ffdae61b8f2db6080b335b8b4d89`、`a8ac07747d930cad2b58eae9237060270ef4b84abca8c3cbc812ba310f2bcd43`。三份包的实际归档摘要随每轮签名记录在日志里。含三套发布目录与启动器的传输 ZIP 摘要为 `bcc51862d7d4da984b45d5e0895c125c72991d1c7f0fe0ae78c43c21ba8ba275`。

- 通过管理计划停止和重启 1.0.0。停用期间原生清单和 MySQL 状态返回 503，重启后拒绝旧引用。首次脚本在操作处于 Applying 时提前判失败，修订后按原操作号轮询至终态。
- 在线更新与回退期间分别成功采样 5 次与 8 次书签和代理订阅。Core、Helper 和四个原生数据库进程均保持运行，四份 SQL 标记值不变。回退后再次重启受测 Core 和 Helper，1.0.1 仍为生效版本，三份包回执可查。
- 撤销当前包的代码信任后，清单、旧连接读取和 MySQL 状态均返回 503。重新授权未恢复原代次。显式重启后旧连接返回 409，两种表清单重新可读。Windows 桌面 SDK 与视图模型随后经 PAM 验证两种清单及撤权清除。宿主受监测服务 PID 不变。
- 本轮覆盖独立观察模块。未测试受管数据库正向接回、数据库引擎本身的版本升级、物理掉电或 Android。

| 本地记录 | SHA-256 |
| --- | --- |
| database286-base.log | `b44ee9db125724af9dbc1fbcfa2f9fa78b143ec24255d88f78d840f2d4cac787` |
| database286-publish.log | `401e8d183a8ea23e6a4f7e70dff9d9491258fb1e2065b9327eaded984fd132f2` |
| database286-negative.log | `9e6e9cf1035049b318adc1c86f009a203fa23dde051976f270f17555d2d99bdf` |
| database286-live1.log | `5631e198c24921253ef377b864df71982a4d1ebd3a03817f2e81bc7d04d9d49b` |
| database286-live2.log | `636ceb33c4a7c392ce3fe65f01002c1a6798616aede8cd0b4141213fc370d7b1` |
| database286-live3.log | `396177cd3fd487c369a0f1aa24e2c7b6db46c3608b124d3da4055891a55c274c` |
| database286-desktop.log | `9a749352e20bb81d1b3a4fa002bfff866cf73032f875fac08f8f8dd296174f24` |

<a id="database-personal-287"></a>

### 数据库 · 第 287 轮 Linux 个人版与桌面重装核验 · 2026-12-28

沿用 [284 版发布物](#database-sql-284)。[运行方法](../../Tests/PostgreSql/README.md#linux-personal-installation-with-native-sql)和[个人版脚本](../../Tests/Server/database-user-live.py)提交于 `6110f2b83`。Ubuntu 24.04 临时 systemd 环境完成系统版 SQL 检查后停止测试 Core 和 Helper，保留两套 PostgreSQL 16 和两套 MySQL 8.0 实例。以无附加组的 UID 1100 安装完整个人版，使用独立 XDG 目录，关闭 Guardian。每次核对进程可执行路径、属主、真实 PAM 登录和系统管理请求拒绝。

| 检查 | 回执与结果 |
| --- | --- |
| 首次登录 | 首次精简启动返回 401。在临时系统内启动 `systemd-user-sessions.service` 后复验通过，沿用发布物的 login PAM 栈。 |
| 原生读取 | 未配置时每个引擎发现两个实例，无凭据引用。普通用户运行密封命令，Server 使用当前工作区配置。篡改名称的配置不可解密。Windows 桌面 SDK 经个人版读取两种授权表清单，撤权清除结果。 |
| 保留并重装 | `uplan-482145eb833643c5bff2ef883801f1dc` 完成到程序移除，安装标识、用户和工作区相同。旧 PostgreSQL 连接返回 409，原加密配置重新测试连接后可读取两种表清单。 |
| 清空并重装 | `uplan-611d13720d584dd3af2c88f1bae276bd` 完成到平台数据清理。安装标识和登录作用域已变化。旧令牌收到 401，新登录仍发现四个实例，均无凭据引用，旧 PostgreSQL 连接收到 409。重新密封后两种表清单可读。 |
| 结束清空 | `uplan-8d18d4ba513f48508c4470d5e7cd4666` 完成。三次卸载均独立核对四个数据库主进程 PID 及各自的 SQL 标记值。 |

测试驱动每次启动都重新提供环境中的密文，包括清空后首次启动，证明旧作用域无法自动接回。未验证安装器自动保存数据库配置、宿主密钥销毁或受管维护接管。桌面检查发生在首次个人版安装，重装后由 API 和原生 SQL 客户端核对。 同一版脚本复跑第 286 轮系统版流程通过，1.0.2 的失败回执为 `614b33a0-eb70-4969-aad2-d12791532a1f`，回退后成功查回两个引擎的表。受监测宿主服务 PID 不变，临时系统根及两个传输包副本已清理。

| 本地记录 | SHA-256 |
| --- | --- |
| database286-curl.log | `8279ac7a122bf32b834722014ddbedb5e5e5f41fc0edfaec37232b08b4315f55` |
| database286-pam.log | `191b05a52cadc753bf6bdafbc10f466cb0eba43a5766ab7b6c7219f81de762c7` |
| database286-personal1.log | `9e19cd2ddb36b275c5feb4992c07cf0bb159e1f0aff0a59e35de3872ee63daae` |
| database286-personal2.log | `696e49e5c8aca9ae497e0bb411965e4324441398a9b31de6d1e48910a365e1f0` |
| database286-personal3.log | `d09b9b3043e8a5fe47244855d3dc3143a7db9e4d7a87cd07ae11f30e6507353f` |
| database286-regression.log | `3525568fe3b17444ec249b2896228c22d70cfd5775615c719e638e8cf960e659` |
| database286-cleanup.log | `f28e29cddc30d96d1c0292f1eaf3d6f73ce0514971c1d1009b31c3f977fdbf1d` |

<a id="database-pg-288"></a>

### 数据库 · 第 288 轮 Windows 系统版 PostgreSQL 18.7 · 2026-12-28

脚本提交 `d834fa1b6`。使用 [285 版 win-x64 Server](#database-windows-285) 和独立的 Windows 11 Home 虚拟机。复现见 [Windows 测试步骤](../../Tests/PostgreSql/README.md#windows-system-service-and-postgresql-187)。测试从默认路径的全新系统安装开始，平台只监听回环。原机没有运行中的系统版或数据库服务。为验收完整清空和重装，使用已验收的完整包，不修改已安装版本目录。外部数据库由[临时脚本](../../Tests/Deployment/WindowsPostgreSqlLive.ps1)注册为 NetworkService 手动启动服务，和 Core、Helper 分开运行。PostgreSQL ZIP SHA-256 为 `ead0bbc27fb678fa24dcf86b738981323042abd073c744103bf7f3aed23f9a33`。

| 项目 | 实测 |
| --- | --- |
| 首次发现 | 普通 Windows 测试账号登录。SCM 中的真实 PostgreSQL 服务显示运行中，无自动凭据，维护拒绝。独立原生客户端读回测试值 288。 |
| 连接与表授权 | 一次性任务以 Core 同一 LocalService 账号运行密封命令。未配置测试证书时连接失败，无连接引用。仅在受测服务环境指定 `PGSSLROOTCERT` 后连接验证通过，只读到 `public.acceptance`，未返回 `public.hidden`。没有修改整机证书信任。 |
| 运行中清空 | 首轮 `uplan-d632dbd4bb2c4e569075da5b48a63469`，强化复验 `uplan-52b3361de2894ffa814f4ea3297519f9`，两次清空均完成到 `platform.data`。服务、安装根和数据根移除后原生客户端仍能读取标记值，PostgreSQL 服务和 postmaster 的进程号未变。 |
| 新安装 | 安装号和授权作用域均变化。复验主动重新提供旧密文，发现原服务但无凭据引用，旧连接查询对象返回 409。在新账号作用域重新密封后可再次读取授权表，隐藏表仍不可见。 |
| 禁用服务回归 | 使用相同测试入口省略 PostgreSQL 归档。`uplan-d54a9828f38f42a5bc6593766d401f8a` 清空后保留 PostgreSQL、MySQL、MariaDB 三条禁用的 SCM 登记，重装后重新发现并拒绝旧实例引用。 |
| 清理与边界 | 移除测试账号、配置文件、密封任务及临时服务，按新的安装号再次卸载测试系统版并清空数据。未触发 Windows 个人版 UAC。未验证 Windows MySQL 真实 SQL、受管数据库接管或物理断电。 |

**此前失败与恢复**　精简工具包首次初始化失败，补足临时目录中启动账号的访问权后通过。首次任务重定向失败，调整私有输出文件权限后可执行。最终脚本使用校验过的完整官方 ZIP，仅提取所需工具。第三轮尝试复用了此前已删除临时账号的测试库，Core 重启因身份预检失败。正式清空返回 `unresolved=platform.modules`，保留数据。核对本轮测试安装号、两条合成身份的 GUID、账号和 SID、两项 `identity-notfound`、零书签、零登录凭据后，在停服的临时库事务中仅移除了这两条测试身份。确认预检为空，恢复 Core 后执行正式清空。后续完整验收均从全新安装开始，脚本新增首次登录前的空账号库检查。此操作只处置可清空的验收数据，未修改生产身份策略，当轮未解决在用主机删除系统账号后的运维恢复。后续生产修复与复验证据见[第 289 轮](#identity-review-289)。

已核对临时安装恢复后的清空回执 `uplan-4464b2a4ab134291b0aaea0dd6798549` 及禁用服务回归结束后的清空回执 `uplan-24f3e41684464efcae4ae3771e729176`，最后完成项均为 `platform.data`。确认没有遗留测试服务或密封任务，核对两份 ZIP 摘要后移除了传输目录。

| 本地记录 | SHA-256 |
| --- | --- |
| database288-live1.log | `34d069778a7b62a5c72585aaecaf9e111ea2a6950e7f2cb9bd30ebb54e6ab015` |
| database288-live2.log | `497cfc6182635e49e76eecc008277bb5bffada9a2b101476efaae71c1cd3250b` |
| database288-live3.log | `e0df07ac6f910ea1b47cb7e3b270dd587dee1763647c8459e1db5ed5b3a746a7` |
| database288-live4.log | `243a86772f2bbdc4dbe595debb9a95a541d6e058c048b26e4db55d24ec921139` |
| database288-live5.log | `3265d7e2d40753d4d91f888398e5c2b65ac0ccc0fd14df720af11bb3eaa232e7` |
| database288-disabled.log | `f7a33fd5e0cfc2701c6b3f96b67b3e8783b214e6420986e96a0dec2aa8a43889` |
| database288-cleanup.log | `89077159e74ac2d73e0a79c97985be9c4d5154b36b70ee0cec7a98870162d305` |

<a id="database-matrix-288"></a>

### 按安装模式核对数据库实机范围

| 安装模式 | 原生发现与真实 SQL | 平台退出、清空与恢复 |
| --- | --- | --- |
| Linux 系统版 | PostgreSQL 16、MySQL 8.0 的授权表清单和拒绝分支，[桌面和模拟器联调](#database-android-290)，独立模块回退与撤销信任 | [284 轮](#database-sql-284)停止 Core 与 Helper 并换用新平台身份，[286 轮](#database-module-286)在线换代。[291 轮](#database-system-291)完成正式安装器保留、清空、重装和重新授权，四个实例均持续运行。 |
| Linux 个人版 | 同一组四个实例，无系统 Helper，[桌面和模拟器联调](#database-android-290) | [287 轮](#database-personal-287)正式保留、清空、重装、拒绝旧授权及重新授权。 |
| Windows 系统版 | [292 轮](#database-windows-292)实测 PostgreSQL 18.7 和 MySQL 8.4.13.1 服务、TLS 授权表和拒绝分支。MariaDB 只验禁用服务登记。 | [285 轮](#database-windows-285)和[288 轮](#database-pg-288)清空、重装、拒绝旧引用。288 轮另验运行中 PostgreSQL 进程、数据和重新授权。292 轮两种引擎均验清空重装、授权隔离与重新绑定。 |
| Windows 个人版 | 本组未验 | 等待可确认桌面 UAC 时独立复验。 |

本表仅汇总数据库原生发现与授权观察。受管维护、备份恢复与硬件断电须分别核验。

<a id="identity-review-289"></a>

### 账号删除与工作区恢复 · 第 289 轮 Windows 和 Linux 系统版 · 2026-12-28

第 288 轮 Windows 验收遇到已删除的临时账号导致 Core 不可启动、模块启动状态又阻止清空的问题。生产变更 `23f50ffab` 将首次身份迁移和已完成主机绑定的正常启动分开。已确认消失的原身份进入待人工复核状态，保留原工作区和凭据，安全版本变更和审计在一个事务中完成。再次遇到相同 UID 或 SID 不会自动解除复核。详见[身份绑定和本地维护](RelaxKonOS.AliasLogin.Goal.md)。本轮改动位于 Core 的身份存储启动和离线命令，必须替换 Core，单独更新业务模块无法覆盖。

| 安装模式与发布物 | 运行方式与核验 |
| --- | --- |
| Windows 系统版，ZIP SHA-256 `1adae0359340ed4cf3229b352c4ebe2c8c07d3415a27bd0ab93bb85151457ded` | Windows 11 Home 隔离机，默认安装目录，只监听回环。真实 Windows 服务、普通本机账号和别名，桌面 UAC 无需参与。用[账号测试](../../Tests/Deployment/WindowsIdentityRestart.ps1)和[入口](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)，提交 `85945c4ec`。 |
| Linux 系统版，ZIP SHA-256 `92e79801c4084a86731d47a9a5d05dd1a71839e898dade13318aea080985b468` | Ubuntu 临时 systemd 启动，网络仅有回环接口。使用发布包的非 root Core、Helper 和 Unix 套接字，真实 PAM 和 NSS。仅更改测试系统根中的合成账号。宿主受监测服务进程号不变。身份验收基线提交 `49a9919e4`。 |
| Windows 与 Linux 个人版 | 289 版未实测。未运行 Windows 个人版安装器。 |

**Windows 系统版**　用普通账号和别名分别登录，确认对应同一 SID 与工作区。删除该测试账号，重启 Core，Helper 进程号不变。读操作核对 SQLite 原 SID、工作区、别名修订及密码散列存在性。登录安全版本只递增一次，只出现一条启动隔离事件。旧访问、刷新和别名登录均返回 401。另一账号重新登录仍获得原用户 ID 和工作区。

同名重建获得新 SID 和独立工作区，没有继承别名。停服运行 `auth preflight` 返回 2，三条记录中仅旧绑定报告 `identity-mismatch`。本机恢复命令在提示确认前拒绝用新账号恢复旧绑定。Core 再次启动后，新账号工作区稳定，旧别名仍不可用，未重复写审计。

复现时使用全新安装，先记录安装号。在独立的管理员 PowerShell 进程运行以下测试，待进程退出后按原安装号执行正式卸载和清空。

```powershell
pwsh -NoProfile -File Tests/Deployment/WindowsSmbServiceAcceptance.ps1 -ExpectedInstallationId $expectedId -ConfirmMachineChanges -ExerciseIdentityRestart
```

首次登录与隔离检查通过后，同进程卸载因验收进程已加载安装目录的 SQLite 库而被拒绝。改用新进程，回执 `uplan-0c86407b44dc40da922925f3199907b5` 成功。重新安装后完整复验含停服恢复拒绝，回执 `uplan-7bbb119996d246aabb3f7d2623fdd306` 成功。两次均完成至 `platform.data`，程序、数据、服务和临时账号已清理，未直接修改数据库。

**Linux 系统版**　用[私有启动入口](../../Tests/Server/run-squid-systemd-linux.sh)加[身份与书签验收](../../Tests/Server/identity-systemd-live.py)，书签扩展提交 `be8b3e933`。在有 Squid 文件、systemd-nspawn、Python 3 和 OpenSSL 的 Ubuntu 测试宿主，以 root 从仓库根执行。传入解压后包含 server 和 privileged-helper 的目录。

```sh
bash Tests/Server/run-squid-systemd-linux.sh "$nspawn" "$release/payload/linux" identity
```

- 原账号 UID 1102 通过 PAM 登录，创建一条书签并导出加密备份，取得删除评审。停止测试 Core 与 Helper 并移除账号，重新启动后原用户进入复核，另一账号继续使用原工作区。原访问令牌及刷新请求返回 401。
- 同名新 UID 1103 登录获得新的用户和工作区，读不到原书签。恢复旧备份与提交旧删除评审均返回 409。本机恢复命令拒绝同名新身份。
- 原 UID 和原名返回，PAM 登录仍返回 401。复核期间两次停服检查均返回退出码 66 和 `purge-blocked retained=browser.bookmarks`。错误确认不改变审计或安全版本。用原 GUID 明确确认后恢复原工作区，安全版本从 0 变为 1 再到 2，隔离和恢复各有一条审计。
- 原书签仍在。恢复后旧删除评审继续返回 409。用新评审删除，首次恢复增加一条，再次恢复保留一条。重新评审并删除后停服清空预检返回 0 和 `purge-check-ok`。本项只执行 Linux 清空预检，不包含 Linux 整机卸载。

**本地与限制**　`--alias-only` 通过 80 项，含跨主机拒绝、迁移拒绝、目录服务不可用、审计事务失败回滚和身份再次出现。另通过 `--session-valid-only`、`--host-operation-authorization-only` 和 `--p5-uninstall-only`。真实 PAM 登录由隔离系统内部发起，传输脚本的 PAM 计数仅统计宿主交互式提示。未测真实域账号、LDAP 和实体断电。若相同 UID 与用户名的删除和重建全部发生在两次观察之间，NSS 无法可靠辨别是否仍为原人，管理员仍须在复用 UID 前处理原授权。

| 本地记录 | SHA-256 |
| --- | --- |
| identity289-alias2.log | `7a42eb872b011e030d5116d685ad05a19b014775ba027b3dc7d42f201a7bd7d0` |
| identity289-session.log | `3d86a95ac27585a4810f11841b52da668dbc48e7f84c1edebbb0643b6d08fd85` |
| identity289-host.log | `3eb6942ad195fd536243d7eb5e3162cf8a497dc1ba4f434cee3080799f3f41bc` |
| identity289-p5.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| identity289-build.log | `678352a3928d9b4fb36051f9d3f6ca78d5c98f73ffbfe1c02e355c266e75759a` |
| identity289-live1.log | `986dfdb00e03c3f4ae890f786fe057e700d377443f8b9979e0aee1ef73835079` |
| identity289-live2.log | `6a6e174ee28ef38657d8d8be671b54ca33eb49cca3f6d5f7a69d726750c65c20` |
| identity289-cleanup.log | `83158ec9d0172bf05def511989650a193bb75272100338fb02aa461363ba298e` |
| identity289-linux-build.log | `a7e495b21d61c94d987794bdbd6d16d793ab6d1d3dc20d5b8f5ee934617d6f71` |
| identity289-linux1.log | `fe2969b376cb3975ca39f9e851924c67c1d57d50ca25c55866946f63ea26104c` |
| identity289-linux2.log | `61a9e6df900b965bca80bda12bee4274a34943d87688d56287fbbc898a059223` |

<a id="database-android-290"></a>
### 数据库 · 第 290 轮双端读取与会话隔离 · 2026-12-28

使用第 289 版 Linux x64 发布包（SHA-256 `92e79801c4084a86731d47a9a5d05dd1a71839e898dade13318aea080985b468`），未修改服务端。客户端提交 `59e060345`、`cc9620f05`，验收驱动 `f6164697f`。按[双端测试说明](../../Tests/PostgreSql/README.md)在 Ubuntu 24.04 私有 systemd 启动环境运行 PostgreSQL 16.16 和 MySQL 8.0.46，各两个服务。桌面使用 Windows 生产能力和视图模型，Android 使用 API 36 手机模拟器独立包的 Compose 页面。通过 SSH 私有通道访问同一安装，分别经 PAM 登录，未向局域网开放端口。

| 模式 | 核查与结果 |
| --- | --- |
| Linux 系统版 | 双端均验证无法解锁的凭据不能发起连接，显式测试后只看到各自的 `public.acceptance` 与 `sample`。桌面撤销应用权限、模拟器退出登录后清空结果。服务端另验同端口换库拒绝和截断清单。 |
| Linux 个人版 | 普通用户运行，无系统 Helper。双端重复上述目录与清理检查。保留卸载 `uplan-f4f7d64256694aef845f7aec957ccdee` 后加密绑定可复用，连接须重验。清空 `uplan-e0fdc4fdad0f4674b3cc9351746d1c28` 后拒绝旧令牌和旧连接，重新授权后再清空 `uplan-eddccb5567aa44d084784a231c2e5ca1`。每次独立核对四个数据库 PID 与标记行。 |
| 未覆盖 | 本轮未在 Windows Server 端部署，不代表 Windows 两种安装模式或 Android 实体机通过。双端未持有数据库口令，未测试移动端维护操作。 |

两次均核对宿主已有服务 PID 未变。Android 单测共 2074 项通过，包含 5 项新增协议和会话检查。

| 本地记录 | SHA-256 |
| --- | --- |
| android290-unit2.log | `3c72d0faa7f7fba692f728052c01dfd79bf75abc0556d6c8a3c45819decd7d3a` |
| android290-ui.log | `2940bef37be0d249c872f9e6e8c2e8105506ea3a428569eb0b699a9f130f76f2` |
| android290-apps.log | `3a263b7000609d266003c97f13b734e9255c28d7c6ce349368170522646bb2c1` |
| database290-base.log | `b44ee9db125724af9dbc1fbcfa2f9fa78b143ec24255d88f78d840f2d4cac787` |
| database290-system.log | `74401acaba000b0aca900d2fc193a06ac22c24cee2d791b9668891d499853e02` |
| database290-personal.log | `feada35eb9db584c43e5bb200a65aab06bf634d593a0e941cd7ed395a21a4096` |

<a id="database-system-291"></a>
### 数据库 · 第 291 轮 Linux 系统版正式卸载与重装 · 2026-12-28

[第 290 轮](#database-android-290)同一发布包和客户端，验收脚本 `ca3586369`。按[系统版复现步骤](../../Tests/PostgreSql/README.md#linux-system-mode-release-with-running-databases)使用 `--system-install` 在 Ubuntu 24.04 私有启动环境重新创建两个 PostgreSQL 和两个 MySQL 服务。验证安装器行为需要完整发布包。停掉初始夹具的 Core 和 Helper 后，使用包内正式脚本安装，回环 HTTP、受限文件访问、Guardian 关闭。核对服务进程所有者、执行目录和 Helper 活动状态。桌面和 API 36 模拟器经 PAM 验证同一安装的两个授权目录。

| 操作 | 成功回执 | 核查 |
| --- | --- | --- |
| 保留卸载 | `uplan-deff364e792d4ebf8ba1d608eef7de19` | 安装目录移除。重装后安装号、用户与工作区不变，旧连接返回 409，重新验证后两种引擎均可读。 |
| 清空卸载 | `uplan-e5ea16f8e8084855ab9e2acf0095d59b` | 安装目录和平台数据根移除。重装后安装号与登录作用域变化，旧令牌返回 401，重提旧密文只能看到四个无凭据实例，旧连接返回 409。重新绑定后授权表可读。 |
| 再次清空 | `uplan-b13e6a327e6b40ccbc91ffaf866d0e6b` | 正式清空成功。三次均核对四个数据库服务 PID 与 SQL 标记数据，退出隔离环境后核对宿主已有服务 PID 未变。 |

验收脚本在每次重装后显式提供测试 CA 和同一组加密配置。未验证自动恢复外部配置、受管维护接管或物理断电。首次执行因脚本错误假定服务 UID 等于主组 GID 中断。第二次在最后一次清空时，卸载器拒绝脚本追加的重复环境键。改用实际主组并按各次安装生成的配置替换测试项后，第三次从头执行通过。未更改卸载器校验。已移除私有测试根和上传包副本。

| 本地记录 | SHA-256 |
| --- | --- |
| database290-install1.log | `3f991aa9bf656bfe9d2a76c04b243c47071209bef0199b7b6a6d4741f809d410` |
| database290-install2.log | `8f2c66f0a5856819551032a980f37c1949a4af6dedcb8e8efe1b1b9d46cbbf73` |
| database290-install3.log | `528349fb6ded9dfed506f1b1d881ec8ca9c9d7265fca7afcac8b1c97545ca956` |
| database290-cleanup290.log | `f28e29cddc30d96d1c0292f1eaf3d6f73ce0514971c1d1009b31c3f977fdbf1d` |
| android290-full.log | `ac4db806d43ce28972ac0ee53c0adbc87bc26532b3abbc06f17092ca3b24c505` |

<a id="database-windows-292"></a>
### 数据库 · 第 292 轮 Windows 系统版 MySQL 与 PostgreSQL · 2026-12-28

Core 提交 `deaeb32e3`，验收脚本 `fce1c39f1`。Windows 11 Home 隔离虚拟机，系统版 `0.3.0-dev.stateless292`，win-x64 发布包 SHA-256 `714af944b8a8352436e64f878911463a72d49bc757ddb5dcd5d2106736beee15`。本轮改动 Core 内的数据库连接和配置读取，并核对正式安装器清空行为，使用完整发布包。按 [Windows 数据库验收步骤](../../Tests/PostgreSql/README.md#windows-system-service-and-mysql-84131) 分开安装，平台使用回环 HTTP，数据库使用 TLS。MySQL ZIP 由 Oracle 官网提供，已验证独立签名及脚本锁定的 SHA-256。

| 引擎 | 首次清空 → 重新授权后清空 | 通过项 |
| --- | --- | --- |
| MySQL 8.4.13.1 | `uplan-d368ec11b0e54c6bb8c6285baea6fa6f` → `uplan-77293a8fc2f24b86a780f3bd663b05b3` | 同一个服务监控进程和监听进程、实例 UUID 与标记行。授权表仅 `sample`，未列出 `hidden`。单项 CA 文件内容变化后旧引用返回 409，格式错误后不再发放凭据引用，恢复文件后重新验证成功。 |
| PostgreSQL 18.7 | `uplan-7e116ea502ec45788270ee85c3b6936b` → `uplan-c8580f52631a44ebb25fcf4890c39c28` | 同一个服务进程、postmaster 和标记行。通过服务专用 `PGSSLROOTCERT` 验证连接，只显示 `public.acceptance`。 |

两者均由临时普通账号登录。未授权时无凭据引用，LocalService 封装密文后不受信 TLS 连接被拒绝。第一次清空时服务仍在运行，原生 SQL 标记行可读。重装后重新提供旧密文，新登录作用域未自动获得访问权，旧连接返回 409。重新封装后才恢复读表。最后移除临时数据库、测试用户和测试平台。此项只验证外部数据库观察与授权隔离，不证明受管接管、备份、Windows 个人版或断电恢复。

前两次使用 289 包。首次脚本把服务 PID 当作监听 PID，第二次已核对监控进程与子进程，但 LocalService 临时信任写入失败。两次均清理测试安装。292 包改用 MySQL 驱动的单配置证书文件，保留 `VerifyFull`，未向 Windows 证书库安装信任项。最终核查 LocalService 用户根证书数量为零。

| 本地记录 | SHA-256 |
| --- | --- |
| database292-signature.log | `fd465aa8c7876cdbdb552e770ec07bb55bffb3fe427e5e275972c3a7e48a1736` |
| database292-build.log | `8109b0073aac30b90aedc38ebb96c57611d743a5ddf813cd21f0c0d7ec48fd6a` |
| database292-obs3.log | `30ac9f2084c5e0985961893baaf027a735a2ac70c7cd9f89b8fdda929d7a304d` |
| database292-mysql1.log | `04a6160b90502b9ac59ea65465a341292c6ea7eedc3eea65eed4d2ec2a3ed8be` |
| database292-remove1.log | `a212887dd3f10a344701f6ec401a2c452ca6670d4fd36ded954512cc81421e50` |
| database292-mysql2.log | `c9a59102de5e9f6065c0da9a2c77d4090587663b37040e01e92e8074552bdf1e` |
| database292-remove2.log | `36c83ca4ad80f2f3da4721d59de68a3c802a7eb18690b932de70ac20d54f4084` |
| database292-mysql3.log | `9f0a3fd1a9648f801faf01097d35ae2144f150c546a59a31a5df36d4e03a5b45` |
| database292-postgres1.log | `c8510509628efcecf38242344a26e1dbf3e155dcaba50000fe40b8d23f124b60` |
| database292-cleanup.log | `f4dc15f9c55e69bf1b4a3097ff850ca3321b0e964dca20fde3a1a014416b658c` |

<a id="subscription-transfer-293"></a>
### 订阅定义 · 第 293 轮 Windows 系统版转交到 Ubuntu 系统版 · 2026-12-28

脚本提交 `3479cc2cd`。[跨机订阅转交验收](RelaxKonOS.BusinessTransfer.md#跨机订阅转交验收)使用第 292 版 Windows 系统版和第 289 版 Linux 发布包，SHA-256 分别见[第 292 轮](#database-windows-292)和[第 290 轮](#database-android-290)。本轮只修改测试和文档。复用现有生产接口，未更新模块。Windows 为全新独立安装，Ubuntu 在私有 systemd 启动环境运行非 root Core 和 Helper，结束后宿主服务 PID 未变。

| 环节 | 验收结果 |
| --- | --- |
| Windows 11 Home 系统版 | 首次输入为测试程序生成的合成订阅。普通临时用户通过 SID 绑定，恢复后重新从已安装 Core 导出，正式命令按新的目标主体和独立密钥转交。中间密文 SHA-256 为 `7faff960ea664864e71c35d1b881dfa3df1bfab3c0a3e2b53ab943f27b65cdad`。旧会话、错误确认和重复销毁均被拒绝。订阅移除后档案仍阻止清空，单独删除测试档案后才允许清空。核对临时账号、恢复密钥和绑定均已清理，卸载回执 `uplan-30f52e91dd004186a1968462bbbb9a9f`。 |
| Ubuntu 系统版与 Android API 36 手机模拟器 | 错误转交密钥、直接恢复 Windows 原备份或中间文件、来源不符、未确认和审计不可写均未产生恢复记录。模拟器通过真实 PAM 会话在目标端恢复、拒绝重复、重新导出及退出登录。接收端正式命令使用目标宿主、主体和长期密钥打开再导出的文件，核对载荷摘要一致。 |
| 停服与重启 | Core 和 Helper 重启后新 PAM 会话看到唯一的停用订阅，无下载时间。引用档案不能单独删除。重新授予定时任务时禁止移除。撤销测试策略后单项移除，重启仍能查到回执与保留档案。 |
| 边界 | Android 使用生产仓库与独立测试 APK，未操作系统文件选择器，未使用实体移动设备。本轮未测试真实外网订阅下载、自动启用、个人版接收或其他业务域转交。 |

Android 代理和订阅相关单元测试 103 项通过。记录不包含转交密钥或备份文件。

| 本地记录 | SHA-256 |
| --- | --- |
| android293-apps.log | `150c04fcff3e5bd0c323a7dfd1ed179b1a9ac7c0d6726e8e95ef4ad84c2143a7` |
| transfer293-flow1.log | `d53f082a0ca4941a1bc1fa123519a98f2287cc0acf52c1d00f68c458ae314b81` |
| transfer293-cleanup.log | `8ba76eb9c19c96ef4301ab4babbbdd875fa5cce72c34874807c006d69c9991d4` |

<a id="backup-purge-294"></a>
### 应用部署与定义备份 · 第 294 轮平台清空保护 · 2026-12-28

生产提交 `e277c1b2c`。这次修改了 Core 的 SQLite 启动登记与卸载器离线调用的 `check-data-purge`。需要验证安装器建立的数据链接、停服前检查和重新安装，因此使用完整的 `0.3.0-dev.stateless294` Server 包。Linux x64 包 SHA-256 为 `90e85d1ffb84b864eb5d6ea7591cd0d9741401c8a3713df47e5b9d75f9eee78c`，Windows x64 为 `8d9477e1abbce27b79cace2a537888fde2815145eedc57a4be9c2dd14ca15d7a`。

| 模式 | 实测结果 |
| --- | --- |
| WindowsSystem | Windows 11 Home 虚拟机，回环安装，Guardian 关闭。[验收脚本](../../Tests/Deployment/WindowsDeploymentRootAcceptance.ps1)同时配置部署与备份目录，重启恢复默认配置。默认和旧备份目录分别只留一份测试清单，CLI 退出 66，正式卸载器在停服前拒绝清空。Core 8220、Helper 2044 和文件摘要保持。另以部署目录执行保留卸载 `uplan-2fcc94fd968d45eab90a2731c4bcfe38`，重装身份相同，仍拒绝清空。移走样本后清空 `uplan-9d2c4f44f1ad417681a0e25c93acaf9f` 成功，复核无安装及暂存残留。 |
| LinuxUser | Ubuntu 临时 XDG 根，Guardian 关闭。[个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)核对两条登记，撤销环境变量后分别放入单个测试清单。卸载器退出 66，原 PID、文件内容及运行状态保持。移走样本后完成保留、清空、重装及六次 PAM 验证。 |
| LinuxSystem | Ubuntu 隔离 systemd 启动。[系统版脚本](../../Tests/Deployment/linux_system_guardian_live.py)用第二份 EnvironmentFile 覆盖安装配置，核对两条登记后撤销覆盖并重启。默认和旧备份目录各以单个对象文件分别阻止清空，退出 66，Core 与 Guardian 进程未变，文件内容保持。最终清空 `uplan-3091efb86e374e3ba2c42beec41baf82` 成功，宿主受检服务 PID 保持。 |
| WindowsPersonal | 已将默认备份目录用例加入[个人版共用脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)。本轮未运行，仍需桌面确认专属 Helper 的 UAC。 |

三种实机模式均核对保留项 `application-deployments.state`。实机用的是目录和文件样本。另在本地运行 `--purge-ledger-cli-only`，生产对象存储写出加密定义，独立 CLI 无需恢复密钥即拒绝清空，再由对象存储校验并读回原文。`--host-storage-only`、`--p5-uninstall-only` 通过。这里未验证实机完整备份恢复流程，也不能追溯升级前已撤销且没有登记的自定义位置。

| 本地记录 | SHA-256 |
| --- | --- |
| storage294.log | `b4f03db2da7457a1a431f597f2ba1e3ba36322470575ef64efa50158efa14d40` |
| uninstall294.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| cli294.log | `378654ec7f12de2b4b79b7ca2a14fd92ae1eea02e5a205b919f8c7a5b85db244` |
| purge294-win.log | `66f6766c70b2fae5536ad051dc4363d86095326485670759caa4468d5226b35c` |
| purge294-cleanup.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |
| purge294-system.log | `3e4962562a129c26729a4f9aeb8de7f87eea2aa4687d8c854b37d6613ce0f938` |
| purge294-user.log | `74da2e13dad165df688832cca6a941bc168110452bd1c2fcdd92e0d1fccaaba6` |

<a id="task-purge-295"></a>
### 任务编排 · 第 295 轮未结案运行阻止平台清空 · 2026-12-28

生产提交 `c05c684a0`。本轮同时改动 Core 的任务存储、离线清空检查和共享文件读取，因此部署完整 Server 包 `0.3.0-dev.stateless295`。Linux x64 SHA-256 为 `ef62480a7c4b5ce4a37e7a7327ce099f92d7b3177333431c6e73f5e50468bb50`，Windows x64 为 `9154c12f811729d495d1d38985f031460833c25b894ccbabccc5b52ccbe50679`。

`dotnet run --project Tests/TaskOrchestration -- --purge-fixtures <新目录>` 用生产存储和临时密钥写出五份独立的格式 8 台账。每份在重开后核对加密记录和未结案标记，确认 WAL 已写回。四份未结案样本各只有一个阻断运行，覆盖 Queued、Running、Cancelling 和 NeedsRecovery。第五份只有 Cancelled。每次将单份样本放入全新安装的空任务存储位置，目标机不持有生成样本的解密密钥。

| 模式 | 正式检查和卸载结果 |
| --- | --- |
| LinuxUser | Ubuntu 私有 XDG 目录，使用[个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)参数 `<zip> <sha256> false --task-purge <样本目录>`。四次清空均在停服前退出 66，服务 PID 与台账内容保持。已取消样本允许清空，程序和状态目录已移除。 |
| LinuxSystem | Ubuntu 私有 systemd 启动，[系统版脚本](../../Tests/Deployment/linux_system_guardian_boot.sh)参数 `<nspawn> <zip> <sha256> --task-purge <样本目录>`。四次均拒绝，Core 和 Guardian 主进程未变，独立服务未拆离。保留已取消样本执行清空，六步回执 `uplan-51c7b0dc228d4d3aa7b8049a5abf103b`，宿主受检服务 PID 不变。 |
| WindowsSystem | Windows 11 Home 虚拟机，回环安装，Guardian 关闭。[系统版脚本](../../Tests/Deployment/WindowsDeploymentRootAcceptance.ps1)传入 `-TaskFixtures <样本目录>`。四次拒绝时 Core 4104、Helper 3064 及台账摘要保持。已取消样本允许清空，回执 `uplan-e8c61d506cdd44228d57093a129298d9`，无安装或暂存残留。 |
| WindowsPersonal | 未运行。仍待交互式桌面确认 UAC。 |

三种模式都核对了 CLI 与卸载器的 `unresolved=tasks.runs`。Windows CLI 回归初次发现打开的写句柄会误拦已结案台账，修正后复验在线 WAL、冷启动、内容变化、缺表、视图替换、旧版本、孤立日志和损坏文件。任务编排专项 470 项通过，宿主存储及 P5 卸载回归通过。

[升级影响与信任边界](RelaxKonOS.TaskOrchestration.Design.md#to-03-未结案任务与平台清空2026-12-28)涉及旧格式拒绝和离线标记。格式 7 及更早台账不会自动迁移，需在升级前用原环境处理未完成运行。本轮核验正式卸载路径。实际领域操作使用测试观察结果，未实测真实软件更新中断、断电或跨主机解密执行。

| 本地记录 | SHA-256 |
| --- | --- |
| fixtures295.log | `a44d7e649770d6c3fc06602d70ccd6a0a56e06bcdbd552284474c6f1e4ed2dc6` |
| tasks295b.log | `24b99ee8a393d0164a75de87ea8d4fdf15fd0da14b8419409530e11740554566` |
| cli295b.log | `103e46f6314840642b749b3098e95b5a0e3dca1104bed6694df38b6d1d100bc3` |
| storage295.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| uninstall295.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| purge295-user.log | `b5222ad39447ba82b95ef8ed18dd6507167961cf933c103b6060a76fefd9f663` |
| purge295-system.log | `ccba335c168b985a3c04905594dc19561a935306e2ee68564cacbb7fc6c4348e` |
| purge295-win.log | `d9df34053483190e470ec7eaa8ad8735aa4b7ab87c633f9e39bedb4c12cfd524` |
| purge295-cleanup.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="renewal-alerts-297"></a>
### 证书与事件中心 · 第 296–297 轮独立续期失败与重启补报 · 2026-12-28

生产提交 `b8ae3d72c`。变更涉及 Core 事件中心、证书服务注册和宿主迁移 41。使用完整 Linux x64 Server 包，在 Ubuntu 私有网络、挂载和进程命名空间中运行解包的生产 Server 与 `certificate-renewal-once`，不替换现有安装。域名、Nginx、Pebble 测试 CA 和 PAM 账号均为隔离测试专用。PAM 经测试 Helper 连接，HTTP 请求需重新登录。

| 模式和包 | 实际证据 |
| --- | --- |
| LinuxSystem，296 版 | 首轮脚本读取了列表未提供的版本字段，中止于告警核对。改按契约核对 `alertId` 和 `lastEventId` 后，停服失败 `43cf8d2d-f6d3-42f2-8c19-6949e40a6f89` 与手工成功 `601b0808-f4f2-43f8-b6cd-65ac8d4d4381` 通过。该版没有保留失败时的重试策略，后续以 297 版为准。 |
| LinuxSystem，297 版 | 原证书签发后终止 Core，确认健康端点离线。私有 CA 前的测试代理拒绝新订单。独立执行器在重试上限 1 时登记失败 `60b98883-ea90-48b9-9fe6-476f014e539d`。将上限改为 3 后启动 Core，经正式 API 核对原回执和两条各计一次的开放告警。手工续期 `0abde4f0-9bfd-4ef7-a2e5-286ae48e1bd9` 成功，指纹改变，两条原告警均由来源恢复。再次重启仍为同一对告警、相同最后事件、四条事件。CA 只受理并完成初次签发和手工续期两笔订单。 |
| WindowsSystem | 本轮只在本机临时目录核对迁移 41 下的 PowerShell 清空预检。未复验 Windows 独立续期服务与告警交接。 |
| LinuxUser、WindowsPersonal | 本轮不涉及个人版停服调度，未做个人版实机告警演练。 |

复验使用 [run-acme-live.sh](../../Tests/Server/RelaxKonOS.Server.Tests/run-acme-live.sh) 的第七个参数 `renewal-alerts`。脚本要求隔离启动，调用[认证场景](../../Tests/Server/RelaxKonOS.Server.Tests/run-authenticated-acme-live.py)核对操作、事件及告警，拒绝响应中的测试域名与 CA 原文。此轮没有操作图形客户端或公共 CA，未测到期提醒、吊销和删除后的告警处理。离线期间的事实由续期尝试表保存，事件中心在 Core 恢复后才投递。

296 版包 SHA-256 为 `97d62be331d60111c73310dd2e33e00a52bdd361a7517d95d021fe0eea52f158`，297 版为 `924fcb7060336895dd18281704493a9acc8e2568ed1c6beb6e3945dfa2ec5ab4`。两轮测试目录均已移除。本地另验旧表升级、跨页回补、两条告警之间中断后重试、调高与调低重试上限、宿主存储、卸载及证书回归。

| 本地记录 | SHA-256 |
| --- | --- |
| acme296-test2.log | `d1afc665b641b7ec3caf195e4c1d8a3c0d9a12df4f48666a851b637bf6b28c73` |
| acme296-clean.log | `35913c72b2ba8becff815f3f52360d802c533bab16abe919ead82c8de5387969` |
| acme297-stage.log | `977b94d594bcb3b6a75658ec289586a6db67953d14d6583625157ace0c2c52b0` |
| acme297-run.log | `e6804214d232fefb01738ae8991467aef9c436f8df4604676b8449c5420239ba` |
| acme297-clean.log | `35913c72b2ba8becff815f3f52360d802c533bab16abe919ead82c8de5387969` |
| events297b.log | `c9730b2ba06d410f9a7f2e0dee858bf58e580a46e991c37b484340d458a13355` |
| host-storage-297b.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| purge-ledger-cli-297b.log | `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f` |
| p5-uninstall-297b.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| windows-purge297.log | `9b2945983468ec1e625824f1da31f93babfdba45950e5f391bfe11062d81a820` |
| offline-renewal-297b.log | `6b02e876f0c72188079953d0040b829d276f9ba360e46c19cb27c4c17aa215d2` |
| certificate-replay-297b.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| certificate-renewal-records-297b.log | `aa0c4202a69a4bde62cd36bc342003f53a33a2456e9c172dca175d89313d10bc` |
| certificate-binding-297b.log | `4a7b66f292f77eeda15ecc84cf85e9b5fffeec03c8df4d1b4b76676aa7d91068` |

<a id="renewal-alerts-298"></a>
### 证书与事件中心 · 第 298 轮 Windows 系统版独立续期和重启补报 · 2026-12-28

Windows 11 Home 隔离虚拟机，WindowsSystem，`0.3.0-dev.stateless298`。机器无既有安装，验收涉及 Core、宿主迁移 41、安装器生成的共享配置和 Windows 独立服务，使用完整 win-x64 Server 包，SHA-256 `d580ce671a4d3e8f5843989b75484a0d0d0066bd38be22fbb9cb750229dc8534`。仅监听回环 HTTPS，关闭 Guardian。私有 CA 仅供此轮证书模块和独立服务使用。

复验使用 [WindowsAcmeAcceptance.ps1](../../Tests/Deployment/WindowsAcmeAcceptance.ps1) 和同目录的 WindowsCertificateFixtureClient.ps1。按脚本内的 SHA-256 准备两份 Pebble 压缩包。将 [Windows 夹具](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsAcmeFixture.cs) 以 win-x64 自包含发布，压缩发布目录内容为 `stateless-cert.zip`，此轮 SHA-256 为 `e09ae22992c93c713397b25033be55f774a0b1766c109440f6786f4e235f9b51`。将上述文件放入仅管理员和 SYSTEM 可写的目录。在首次扫描前停止 Core、续期、订阅和代理过期服务，传入 `-ExpectedInstallationId`、`-Bundle`、`-FixtureSha256`、`-ConfirmMachineChanges` 及 `-AlertCredential`。该凭据属于已初始化本地配置文件的一次性控制端测试账号。

| WindowsSystem 步骤 | 实测结果 |
| --- | --- |
| 初次签发和停服 | 私有 CA 为证书 `2523f7db-328d-43ad-a1dc-06a151a34119` 完成 HTTP-01 签发，SNI 和默认入口均为版本 `11f6ce4ee2e741be9a105d0b9b58ac2a`。停止 Core，夹具在发现真实挑战文件后返回 404。 |
| 独立续期 | LocalService 进程 8580 以 `certificate.offline` 完成扫描 `118a7b8c-49f9-4569-ac4a-cd9056608ce9`。唯一操作 `3582f4b4-f293-4520-9831-d1df46a0d9a8` 失败，数据库标记达到上限 1，挑战目录为空。 |
| 补报与恢复 | 撤掉测试端点的拒绝标记，再启动 Core 后原证书仍可握手。经指纹固定的 HTTPS 登录后读到 `certificate.renewal_failed` 和 `certificate.renewal_exhausted`，均为首次打开。经正式 API 手工续期 `6ae15ea4-ac4f-4ade-8795-eff7befabf9a`，重放同一请求键返回相同操作号。原两条告警以 `source-recovered` 解除。 |
| 再次重启 | 独立服务进程未变，扫描文件摘要未变。仍为两次尝试、四条事件、两条已解除告警。告警号和末次事件号未变。两种 HTTPS 入口均返回新版本 `1de7f6503d8f44ddbc9415ff6a9baf05`，两笔部署记录与当前索引一致。 |

临时账号和用户配置文件均已移除。按安装号运行正式卸载器，采用保留数据模式。确认服务和程序已移除、安装号一致、路径无链接后，另行清理隔离测试数据和夹具目录。本轮没有验证卸载器清空证书数据、公共 CA、图形客户端、Windows 个人版或整机断电。

| 本地记录 | SHA-256 |
| --- | --- |
| alerts298-live.log | `fc0f59bb143c428b5b5b7e32e74773d1dab8722a11b83cb83385dfd0586cd7b2` |
| alerts298-uninstall.log | `b4e186c40b818dfe9649b3b4e9b2c1afd2511eb4c1ace1169d18ef058c1e5e4b` |
| alerts298-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="renewal-attempt-299"></a>
### 证书与事件中心 · 第 299 轮 Linux 系统版续期尝试中断 · 2026-12-28

Ubuntu，LinuxSystem，`0.3.0-dev.stateless299`，linux-x64 Server ZIP 的 SHA-256 为 `8a1423fee4d31419eabd4e32e726ac02275f466ab186c962a1549745aa39657e`。Core 和独立执行器共用操作台账与重试记录，使用完整发布包，在与 297 轮相同的独立命名空间内解包运行。沿用测试 Helper、临时 PAM 账号、私有 CA 和回环网络。运行 [run-acme-live.sh](../../Tests/Server/RelaxKonOS.Server.Tests/run-acme-live.sh) 的 `renewal-attempt-recovery` 场景。

- 首次签发后停止 Core。测试代理拒绝续期订单，测试数据库触发器单独保存写入见证并跳过尝试插入。观察到写入后强停专用离线进程，核对尝试表为空。已完成的离线扫描、写入见证与 `pendingAttempt` 所属操作均为 `74727cde-07e0-4a05-ad5c-d09d3d5470da`。
- 移除故障，重试上限从 1 调至 3。Core 启动时补入唯一一笔达到原上限的失败，清除待写标记。登录后查到续期失败和重试耗尽两条告警。手工换证操作 `cd1b1d7d-e782-4942-95c5-ab4ad5457687` 完成，两条告警均解除。重启后无重复。Pebble 仅接受两笔订单，完成两次签发。
- [本地回归](../../Tests/Server/RelaxKonOS.Server.Tests/CertificateOperationReplayChecks.cs)用 SQLite 拒绝插入，另模拟已提交尝试但待写标记仍在。成功和失败两种终态均验证原请求只执行一次、待写时禁止清空与离线接管、补齐后恢复准入。Ubuntu 已移除测试目录。此轮未验证物理断电、Windows 同一中断点、Linux 个人版或图形端。

| 本地记录 | SHA-256 |
| --- | --- |
| acme299-stage.log | `f707ad69f84c3e0570691ffe0ec24ac40b352c613ae4b78684eb2f6ff9246030` |
| acme299-run.log | `bed3c6aaf4ef99cbc80c4156999341381c52e1ff326679f3c85f9cf397224871` |
| acme299-clean.log | `35913c72b2ba8becff815f3f52360d802c533bab16abe919ead82c8de5387969` |
| certificate-replay-299.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| certificate-binding-299.log | `5c22b162eec961d0478b38a27f5b1507a621aae1934c48ed868eca0f41299385` |
| event-alerts-299.log | `c11f517bf5e509715989d9580c70f0ef9495ed1ffc08b4982f788e8171adc892` |
| offline-renewal-299.log | `3d2075a4698ec1f73823172304f0750cc6aa97501a32a804391c4160951e7b62` |
| p5-uninstall-299.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| purge-ledger-cli-299.log | `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f` |
| host-storage-299.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |

<a id="renewal-attempt-300"></a>
### 证书与事件中心 · 第 300 轮 Windows 系统版续期尝试中断 · 2026-12-28

Windows 11 Home 隔离虚拟机，WindowsSystem，`0.3.0-dev.stateless300`。验证 [299 轮](#renewal-attempt-299)的生产变更 `fdd91d3ff`。操作台账和重试存储由 Core 与独立服务共用，使用完整 win-x64 Server 包，SHA-256 为 `21e9640a2868ec35ab294ca2f778dc5dbf1b2e20cb3829fc12f243844b0dedb7`。按 [298 轮](#renewal-alerts-298)准备一次性环境，使用本轮重新发布的夹具，SHA-256 为 `471c2ffcaca0e00cf38009f495cadbced56124b3d014b42fb107ed5dcc073efe`。调用 [WindowsAcmeAcceptance.ps1](../../Tests/Deployment/WindowsAcmeAcceptance.ps1) 时在 `-AlertCredential` 之外加 `-InterruptAttempt`。该场景只用于全新、可销毁的测试安装，临时 SQLite 触发器记录目标操作号并跳过尝试写入。

| 阶段 | WindowsSystem 实测结果 |
| --- | --- |
| 中断 | Core 停止，LocalService 进程 2644 执行扫描 `0cc56e65-38a7-43de-8e08-338f8d4d3724`。挑战返回 404，操作 `bf41b5c3-8f97-4d91-bb08-0d998711b6df` 标记失败。通过 SCM 停止服务并等待原进程退出，确认尝试表为空，写入见证、操作号及待写标记一致。移除触发器和见证表。 |
| 恢复 | 重启同一路径和身份的独立服务，进程号变为 9032。启用挑战响应并启动 Core。原失败操作只写入一次，达到上限的标志为 1，待写标记已清除。两条告警均首次打开。 |
| 手工换证和复查 | 续期 `97f3b7e4-feec-4b9c-a34f-c33a88cefeef` 解除原两条告警。同键重放返回原操作。SNI 与默认入口从 `c686947df6814be0b7904511b02cab7a` 切至 `94ad0d033e304487b276b09f314b0c2f`。Core 再次重启后进程 9032 未退出，仍为一次扫描、两次尝试、四条事件和两条已解除告警。 |

本轮按 SCM 停止服务，期间有等待停服提示。没有验证 Windows 进程强杀、整机断电或个人版。另在开发机验证同操作号的异证书回执不能解除待写状态，离线 CLI 在待写标记有效或损坏时都阻止清空。临时账号和用户配置文件已移除。按安装号保留数据卸载，确认服务和程序退出后单独清理本轮专用数据及测试目录。

| 本地记录 | SHA-256 |
| --- | --- |
| alerts300-live.log | `c87682a685591c797e198f4d5e071fd1543749091b102d4886c27ea7d64653a2` |
| alerts300-uninstall.log | `ff26311eba05a802ec56b75ce900a01cb7d5cf7ce806d9dba5fcddcbe2ef606d` |
| alerts300-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |
| certificate-replay-300.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| purge-ledger-cli-300.log | `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f` |
| host-storage-300.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |

<a id="nginx-native-302"></a>
### 2026-12-28 · 301–302 · Windows 系统版独立 Nginx 停服变更

Windows 11 Home 隔离虚拟机，`windowsSystem`，正式 Core、系统 Helper 与本机回环 HTTP。Core 路由、事务代码和系统 Helper 授权均有变更，且初始无安装，两轮分别全新安装并按安装号清空。302 生产代码见 `d35d1727c`。301 与 302 安装包 SHA-256 分别为 `2fb14759ffefdb2f8fac2903b333480356e3b36a0d4279cfdda6032ae4271b39` 和 `b7dde4ce733c90b84c97543e5184cfb491df864db0430151334de45ad23b267c`。Nginx 1.30.6 压缩包为 `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e`，程序为 `fb41500aa2508f3d9f791e0888c75cacdbf21cd904826ae42a577e762e5858f5`。

用 `Tests/Deployment/WindowsSmbServiceAcceptance.ps1` 指定 `-NativeNginxArchive`、`-ExerciseNativeNginxWrites -ConfirmMachineChanges`，普通临时用户跑一次，增加 `-ExerciseManagement` 以管理员再跑一次。均经真实登录与管道操作。

- 301 首轮把权限名中的 `nginx.config` 误判为配置路径泄露。收紧断言后又发现宿主管理员已有写权限，拒绝用例改用普通账号。此时写入确实返回 403，空历史却误报 200。管理员往返变更通过。
- 302 普通账号写入返回 403，配置和空目录不变。空目录查询返回 404，模拟目录有历史但无密钥时返回 503，查询未生成密钥。管理员验证无策略只读、预览后外改冲突、程序摘要不符时拒绝。
- 两种身份均复查未登记双站点外部改名、重载前后真实流量、错误 PID、越界 include、第二主进程、停服 SCM 来源、禁缓存及三条旧接口 404。写入只对已停止且禁用的独立服务进行。下表每一项均为 `diskVerified`，按原号读取和重放成功，逐次检查文件字节、ACL 及停服状态。

| 版次 | 域名切换 | 端口切换 | 端口恢复 | 域名恢复 |
| --- | --- | --- | --- | --- |
| 301 | `e21d3f04-216d-4b1d-aa3a-41f58093134e` | `c1f1db61-2a88-4162-a5d7-52ec9c78e528` | `1425270d-b296-4820-8974-5d28ad6e68b4` | `093c22de-ec3d-41c9-8f86-b503f531bbd7` |
| 302 | `5e07261c-3693-4fe3-bfb6-6bb7a31b32ef` | `f701eb7f-0cc8-4ca6-a30c-f501d657183f` | `436edc9b-5f6c-42f1-825d-55cc3dc7ca08` | `81505922-dc34-4275-b666-85c12ee5d330` |

临时用户、配置文件、外部 Nginx 和专用日志目录在卸载前由测试清理。301 和 302 清空计划分别为 `uplan-a37450ceae33443e83adf21ca131ce3e`、`uplan-079d1f67d24d4aa2971d4c144d4f153b`，均复查无平台服务、安装目录和测试暂存。开发机 Helper 构建和 `--nginx-native-only` 通过。本轮未覆盖外部日志跨卸载保留、中断核对、断电、客户端 UI、在线变更、Windows 个人版或 Windows Server。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx301-run.log | `644380f14c508e948b98ac890ccb0796cce003264b79c71ec155f1a95186530b` |
| nginx301-retry.log | `3dd20d42436876d3582767315942826515a9ba5043ba7af4ed31c6d3267c50fc` |
| nginx301-ordinary.log | `e273e922b888ea9c46337003d4cbbb537b135be7bed8d3ae3bb53759c451fa92` |
| nginx301-admin.log | `b8ec2e4acd3245557bfb3748b97c394757d01be7917441a837cd4eec63057831` |
| nginx301-uninstall.log | `b906e39b098f6f4b7773a326497c5d117d9a758ff22a7dddc48c8baffab4af03` |
| nginx301-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |
| nginx302-both.log | `d70f245439f31b28734396df58fb41544d9bfb173070f80cda6d52836ba012bd` |
| nginx302-uninstall.log | `a7351e3da39751e7425168814204ccd90648042a8e5ec3157c943c73d6adcb81` |
| nginx302-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |
| nginx301final.log | `d4f9b38a532a4a92aac0a5eccffc87c42e58b83454b9446cf1abbe743eb46519` |

<a id="nginx-recovery-302"></a>
### 2026-12-28 · 302 · Windows 系统版 Nginx 回执写入中断

在前轮已卸载的 Windows 11 Home 虚拟机重新安装同一 302 包，Core 与 Helper 二进制未改。用上述管理员场景增加 `-ExerciseNativeNginxRecovery`。首轮测试按错误目录定位 Helper，安全检查在重启前拒绝。改按安装记录的版本目录与在运行的进程路径比对后重跑。

测试等待正式加密快照出现，在目标回执路径临时创建空目录以阻止最终文件创建。配置已变更，提交返回 `unconfirmed`。撤掉空目录后通过 SCM 重启独立 Helper。两次 Core 均为 1676，CLI 查到原编号，API 查询和重放为 `recoveryRequired`，另一次评审提交返回 409。两次均先用相反结论核对，退出 78 且待处理记录保留。正确核对两次均成功，API 重放与查询一致，ACL 未变、服务未启动。

| 操作 | Helper 进程 | 现场及结果 |
| --- | --- | --- |
| `f0dea1fc-5896-4223-97ce-f4d380444a15` | 5080 → 5460 | 测试在原文件写回最初字节，`reconciledOriginal` |
| `3da1393f-1e90-4f2c-81b3-989827f334d4` | 5460 → 6220 | 保持已写配置，`reconciledCandidate` |

新操作 `c09f0770-eb3b-451c-92e0-28f4050092fb` 改回域名并获得 `diskVerified`。独立 Nginx、测试日志及临时用户已清理。此处模拟回执创建失败后有序重启，未强杀进程或切断电源。保留系统测试安装供下一项复验。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx302-recovery.log | `7324ccbacf4caa3b9c3d156957634141cf8c1d5c506c695f0fa33cffe857fcb0` |
| nginx302-recovery2.log | `47dce899d77bfd41ece18f85cc26764bcc03582cdef7f0a507ebd9b5971ead01` |

<a id="nginx-retention-302"></a>
### 2026-12-28 · 302 · Windows 系统版清空平台后核对 Nginx 未决写入

沿用同版恢复环境。Windows 11 Home 系统安装，Guardian 关闭。在管理员恢复场景增加 `-ConfirmNativePurgeAndReinstall -BundlePath <同版解压目录>`。先完成原配置核对，再保留候选配置的未决快照。每次均按当前安装号执行正式清空和全新安装。首轮 `uplan-54ec7c81036848c196f6821ae3640fc0` 已完成跨安装核对和新写入。脚本注销后直接检查空清单，得到 401，判整轮未通过。修正为重新登录后检查清单，重跑全程。

| 复验步骤 | 实测结果 |
| --- | --- |
| 形成未决记录 | 原配置核对 `e47b26a6-501e-4e57-9408-7e15f4059368` 通过。操作 `26a12157-287c-4be7-8fc1-0954f468df3b` 写入域名后回执创建失败。Helper 从 8812 换为 8220，Core 仍为 2340，查询和重放保留待核对状态。 |
| 正式清空和重装 | `uplan-bd22a86c3c05493193ea71eae7fb0d5a` 五步清空。重装为 `rki-41136ef8f6d99d1a679e3d41c15b50d4`。卸载后和重装后均比对外部程序、配置、策略、密钥、待核对快照五项文件摘要，复查日志目录及配置 ACL、独立服务命令、禁用和停止状态。 |
| 重新登录与本机核对 | 旧会话 401。原 Windows 账号重新登录后收到新站点引用，旧引用返回 404。新提交被未决记录阻止，返回 409。新 Helper 在本机查到原编号并核准候选配置，前后新平台身份查询原号都返回 404。 |
| 新写入和清理 | 新评审 `5d603fbb-297e-479c-ab95-690c3d7b9291` 改回域名，磁盘验证、重放和回查一致。移除测试 Nginx 和专属日志后重新登录确认空清单，已移除临时用户和配置文件。 |

最后按新安装号清空，计划 `uplan-48a69232370c4fe9b6033ee2ace8bb81`。复查无平台服务、安装目录或暂存。本轮验证独立日志在同一系统、同一二进制版本下跨平台重装保留，不覆盖跨机密钥迁移、整机断电、Windows 个人版或 Windows Server。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx302-retention.log | `7f401477391f3d46cf46f5e91f57bbf4989c4e0a555b5bcfa6cbbb14ac06f55f` |
| nginx302-retention2.log | `438fc16e63e82dd1b88a6f9bae31c207021ae7099d3c7e65865e9a793a98d982` |
| nginx302-retention-uninstall.log | `0ebb888bbfb8454c9f3818ffb6117938d94987b948430024e172118bf27f4a34` |
| nginx302-retention-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="nginx-journal-303"></a>
### 2026-12-28 · 303 · Windows 系统版 Nginx 日志事务与进程退出

生产代码 `48db038ab`，Windows 11 Home。变更位于 Helper 和共用 NTFS 事务代码，验收机起始无安装，使用全新 `windowsSystem` 发布包，SHA-256 为 `4cbf963a7cfc482c1fcb8f9c0cba1c5c3b0db112c5955e649f4f74264cf0c404`。独立 Nginx 及测试方法见[302 版](#nginx-native-302)普通用户和[跨重装](#nginx-retention-302)管理员两项。Guardian 未启用。

- 开发机 `--nginx-native-only` 在刷盘后和事务提交前分别中止密钥、快照及回执的创建。未提交文件不可见，重复创建不能覆盖记录。独立测试进程在该位置直接退出，退出码 73。父进程仍能读取原快照，同名回执可补写。`--squid-only` 回归通过。
- 虚拟机普通用户写入被拒，空目录和密钥缺失分别返回 404 和 503。管理员完成四次域名与端口往返修改。两次阻挡最终回执文件创建，Helper 进程 204 → 1220 → 1892，Core 保持 5296。操作 `70529952-2fc5-4d6a-8a6e-de425eb2be27` 核准原配置。
- 操作 `d5b17d9c-a24a-4a93-8818-98cd66224099` 仍待核对时按计划 `uplan-2482094549484cae8addf12fda9b4921` 清空，重装为 `rki-ba4bd07eacf2888018428f6c08c2e84f`。五项摘要与权限不变。旧身份隔离及冲突阻断通过。新 Helper 本机核准候选配置，新操作 `2db2a2af-aaaa-456f-bd08-67d0805bf619` 磁盘验证和重放通过。
- 临时账号、测试服务、日志和站点已清理。最后正式卸载计划 `uplan-2c994ad6eb3b4c529823289bd5b3b8f4`，复查无本轮安装和暂存。进程直接退出限开发机测试程序，虚拟机采用文件创建冲突和 SCM 重启。未实测整机断电、Windows Server、个人版或不支持 NTFS 事务的卷。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx303-helper.log | `d3b96dd64f5fb20aacb066543b30abe9dc2c5d385df62d674e9ba1404cf38eaf` |
| nginx303-final.log | `8d8af792add7c5992f95d5ac4f7438d7381cc22ddf8a63abd707f92d7b5c90c5` |
| nginx303-squid.log | `ebc81bacfbce48c4f8136977a9ed53808dc4e4457014b127cbee6c6d945a8ba8` |
| nginx303-retention.log | `043283ea6c5fbf0b75605108ceb087a783c124d05512109bdb3df8e53534e8bf` |
| nginx303-uninstall.log | `45a098b521faa51eeadf76560641de42985940b9adcf544dde94b4b2c3f76b08` |
| nginx303-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="nginx-squid-journal-304"></a>
### 2026-12-28 · 304 · Linux 系统版 Nginx 与 Squid 日志发布

代码 `85ff1c822`。Ubuntu x86-64 宿主，发布包 SHA-256 为 `843e49f4cae0b26e94f6b3e1f8cc955d224b10960b4444bb17dd9e7757fd9fac`。修改涉及独立 Helper 共用文件写入，模块替换无法验证。将同版 Server 和 Helper 复制到私有 systemd 启动环境，用非 root Core、PAM 和 Helper 套接字验证。未替换宿主安装。以下测试使用一次性文件、测试账号和隔离的服务实例。

- `--host-journal-only` 首轮在 ext4 重复创建时误将已有记录判为未提交内容可见。改为核对此前存在的文件字节保持不变，无旧文件时路径不可见。修正后 ext4 和 tmpfs 都通过。写入进程刷盘后、链接前退出，待处理记录仍可读取，回执可补写。检查密钥、快照、许可和两份回执均为 0600，没有遗留临时名。Windows 开发机也复跑了 `--nginx-native-only` 与 `--squid-only`。
- `Tests/Server/run-squid-isolated-linux.sh` 在独立挂载、网络和 PID 空间验证 200、403 和 407。端口 12345 → 12346 发布成功，切换到 12347 后补偿，再回到 12345。回执持久化后强停可按原操作查询，回执前强停则保留快照、阻止重放和新许可。
- `Tests/Server/run-squid-systemd-linux.sh` 的 `squid` 场景验证停服评审、旧修订拒绝、在线重载、旧端口关闭、Core 和 Helper 重启及缺钥拒绝。两次切换后强停 Helper，旧监听保持可用。普通用户与错误结论被拒，本机 root 分别核准原配置和候选配置，回执重查和后续新发布通过。
- 同脚本的 `nginx` 场景验证停服与在线发现、双站点路由、域名与端口往返变更、重登、缺钥、原控制端撤权和旧路由下线。HTTP 切换和补偿期间分别强停 Helper，六条路由和加密快照保留。候选配置核对 `9e994cc2-1839-4012-aad9-3cb37c3fb0df`，原配置核对 `9a18cedd-1af8-48fd-aa7e-cedec7cd0fe8`。未决期间第二项变更被拒，其冲突回执在结案后仍可查询。字节与权限相同但文件身份变化时拒绝核对。
- 在另一独立启动环境运行 `nginx certificate`，换证中断和补偿中断后，六条 SNI 路由与密钥材料通过核对。候选配置操作 `b3b9e8c1-9a0c-4c75-9c86-8e27c5b51b75`，原配置操作 `1686bdfe-0d6f-4ecd-b1b6-c42ce8889999`。停服换证 `bffc76e8-9944-41ff-aabd-56befb28470b` 仅确认磁盘，未报告重载或流量验证。已恢复主证书。

每轮复查宿主 Nginx 和 Squid 保持活动且 PID 不变，本轮上传和工作目录均已清理。未验证 ARM64、其他文件系统、Linux 个人版或整机断电。本轮没有操作移动端。

| 本地记录 | SHA-256 |
| --- | --- |
| journal304-build.log | `d0baef25a30c64f8a9c28f811a58e83f446dc33835dbc90c60adbaf9dabc6361` |
| journal304-helper.log | `9a1fedfe14650436a8b12727f252e007700a81f7e00e95d93871d7822dba9321` |
| journal304-isolated.log | `d1b2458439ce139f5800193e3e413aaaed3b516370a3b07ba95a6d028a2880b7` |
| journal304-final-build.log | `e4921647d9383c61ef3ae351f1b9606117e6c45b92b01aad96fa10666c179c0d` |
| journal304-retry.log | `1478fe4e6126f77c78cbf4395db92424198207cf2cebe6ad39362d4dbc8520f6` |
| build-linux304.log | `e6bedf4d30a51642e3aec2faf62ae2718e103bc02e100410c8cf986dae7ea42a` |
| journal304-systemd.log | `ad0cfe55c780722e9707c63c3b67b74aacd0ab258f9c1c6799321ad010773297` |
| journal304-tls.log | `6a8a7ec3a463ae7892cc0f5532600fed740c78bea550fad600e79d5b85f60009` |
| journal304-win-final.log | `9c90c2d311fcbdc853a40099301f31d0a77c54913db26d0c07e0094c0943186e` |
| journal304-win-squid.log | `f9b6deecae9d49ce5804ed79273e00a94b1825d46874fd94ef8cfdc5f7492a62` |

<a id="bookmark-receipt-305"></a>
### 2026-12-28 · 305 · 浏览器书签清空回执与控制权

服务端 `4c33dac0a`，涉及 Core 的书签路由、SQLite 仓储和共用协议，单独部署模块无法覆盖。两端都使用全新测试环境和完整发布包。查询使用 `GET /api/v1.0/browser/bookmarks/removal/receipts/{planId}`。继续拒绝重复执行旧计划。

| 环境 | 复验与结果 |
| --- | --- |
| Ubuntu x86-64 系统版 | `run-squid-systemd-linux.sh` 的 `identity` 场景，非 root Core、PAM 与 Helper 私有启动。删除测试账号后同名不同 UID 查不到原回执。经本机恢复原主体和工作区后可查，旧评审仍失效。恢复书签、重新评审清空、停服清空检查通过。重启后另一账号无法读取，原账号重新登录能查到两份回执，末次计划 `uplan-2d27de00af2744c293704cb5fa7292e2`。宿主 Nginx 和 Squid PID 未变。 |
| Windows 11 Home 系统版 | `WindowsSmbServiceAcceptance.ps1` 指定 `-ExerciseBookmarkRemoval -RestartAfterBookmarkRemoval -ConfirmMachineChanges`，原控制端只能读书签，不能查回执。标题变化、换会话、错误目标、重复提交均拒绝。清空检查由阻断转为通过。Core 828 → 804，Helper 保持 3244。重新登录查回 `uplan-dcc6cb5b0225435795fad4a53e0bd92f`。新增书签后重放旧评审被拒，新书签仍在。再次评审清空后撤下临时账号，正式卸载计划 `uplan-42a23d96ace641159a201ed15f9451ee`，复查安装和暂存均已清理。 |
| 开发机服务端 | `--optimization-only` 验证内存及 SQLite 提交前失去控制权的回滚、异常触发器阻断、重新打开数据库、549 条记录全量清空、异用户和工作区隔离、重登换设备查询以及禁缓存。 |
| 桌面 SDK 与浏览器 | `f83ea1df8`。开发机 `--browser-capability-only` 检查按号 GET、无请求体、观察端和中途撤权拒绝。无头 `--browser-only` 模拟删除已提交但响应丢失，第一次查询离线，菜单再次查询成功。一次删除、两次查询，重读后保留新增书签。三种语言共 24 组布局通过。 |

Linux 包 SHA-256 为 `d53dd35c821388bd19970655ecf7091f51b4d7a48fbbd09d7635c65f84f11ab0`，Windows 包为 `d22bdf1d3123382aed2a31be20e4e5db5ce5871f3206cee5d74be4af1d201e39`。网络响应丢失使用桌面测试替身模拟，未拔网线或模拟整机断电。桌面待核对计划仅随当前窗口保留。回执随平台清空，不进入业务备份。个人版和移动端未在本轮复验。

| 本地记录 | SHA-256 |
| --- | --- |
| bookmarks305-retry.log | `818cc412e0cd9d95d7634d9b5962cba2325c5e70f5d67c439952e479df4c7ed4` |
| bookmarks305-final-sdk.log | `3f6400757506a1d29484074e17cf349fd0527c864f4fce5be37e134da15d0abf` |
| bookmarks305-final-ui.log | `e80b430f726e5ec42d029f5928edb39365c2f07ff0f180826b27dc2b87cd464a` |
| journal305-identity.log | `90e074cdc2db9c7216c7b720f24bc7ab6b7d497eee6b2b57cf3f8e2dadc91cf2` |
| bookmarks305-restart.log | `3d33c96756c23213eb9d0d0c1db85a6a1e4b0dfaef48054212a0c9e44e2f71f8` |
| bookmarks305-uninstall.log | `1c95cc25e975e7808cabd1df6b5aa0c21f059335df2dc440cfbeae3ed7878259` |
| bookmarks305-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="proxy-profiles-306"></a>

### 306 版 · ProxyManager 停用档案的独立移除

服务端事务与导入补偿见 `e95cab3fb`，接口、桌面和 Android 切换见 `b65943f90`。改动涉及 Core 注册、共享协议、主机数据库和捆绑的代理端点，隔离实例采用完整 Server 包。测试不安装或移除 Mihomo 引擎。

| 环境 | 结果与复核方法 |
| --- | --- |
| Linux 系统版 | Ubuntu 私有 systemd 启动，非 root Core、Helper 和 PAM。运行 `Tests/Server/run-squid-systemd-linux.sh` 的 `identity` 场景。首次新建档案返回 500，补齐隔离根内服务账号的代理目录后重跑通过。无订阅的停用记录单独阻断清空，旧 DELETE 返回 405，改名后旧审阅及重启前审阅均返回 409。错误 ID、重放和旧 PUT 均被拒。重启后查询到 `uplan-ab1ad2f247f64b7f9e8051f0dfc6de62`，清空预检通过。宿主 Nginx、Squid 的 PID 均未改变。 |
| Windows 系统版 | Windows 11 Home 隔离虚拟机全新安装。`Tests/Deployment/WindowsSmbServiceAcceptance.ps1` 的 `-ExerciseBookmarkRemoval -RestartAfterBookmarkRemoval` 同时核对档案。观察端审阅、执行、查询均为 403。旧 DELETE、修订变化、确认错误、重放与旧 PUT 均被拒。移除后清空检查通过。Core 从 2728 切换到 6972，Helper 保持 1208，回执 `uplan-417a45064ace46e0acef4d4d4a5f6e9e` 仍与原结果一致。卸载并清空回执 `uplan-af3a0104a6eb4c6b9d0db519ff6607cb`，已核对服务、安装根、测试账号和暂存目录清理。 |
| 开发机 | `--subscription-recovery-only`、`--host-storage-only`、`--proxy-configuration-only`、`--proxy-subscription-boundary-only`、受管运行时 `mihomo-profile-only` 和桌面 `--proxy-only` 通过。覆盖撤权时回滚、异常触发器、并发重放、订阅引用、导入补偿、发布锁和客户端回执不符。Android 代理相关单测 104 项通过。 |
| Linux 个人版 | `0582b0948` 的 `linux_user_stateless_acceptance.sh` 参数为发布压缩包、SHA-256、`false --proxy-profile`。独立 HOME、非特权账号、Unix socket 核对进程和 UID 后登录。档案审阅、确认和回执均为 403 且问题类型为 `privileged-feature-unavailable`。该模式不支持代理管理。清空回执 `uplan-76ec4cf4330848d3b38c57e2b94f7a85`，已清理。 |
| 跨端接管 | `124621949` 的 Linux 系统版 `identity clients` 用例与 `drive_nginx_handoff.py` 的 `profile=True` 连用。首次启动早于桌面构建完成，旧程序锁住输出，已终止该轮。重新构建、确认新入口后重跑。桌面生产 SDK 创建并审阅档案 `dd6c3a7a-2ebf-45f9-a99b-087cee554a3b`，Android 36 只读模拟器的独立测试包以同一 PAM 账号接管，重新审阅、移除并查回执。旧桌面会话读取空列表，执行旧确认、发起评审和查回执均为 403。三阶段均核对观察端及 SQLite。重启后新控制端读到原回执 `uplan-2d9b5aaaea36437782bf1df926d9ccb9`。连接经过本机回环和 SSH 私有通道。 |

Windows 个人版等待非管理员桌面确认 UAC。未测试实体移动设备和两个客户端的人工点击流程。此次独立移除仅针对档案记录，不证明 YAML 销毁、在用档案或发布标记移除，也不代表平台卸载引擎可合并执行五维选择。

Linux 包 SHA-256 为 `1f4f5c15b04218eaa5d89c459db61c1d2381c9295831893cfaf53b7c91984043`，Windows 包为 `334fab55f96b6162085ed2284a34a9c70d90f058e5f849c64f5df1cd2d227345`。

| 本地记录 | SHA-256 |
| --- | --- |
| profile306-guard.log | `0061fe61b865c5ce895ae2d4c1588961fda157d55c8f56ce39d74a4466543277` |
| profile306-server.log | `09026ac49dd41cec181883008e03c2145c2167b9f1d2a5fdd55931eb1f448375` |
| profile306-managed.log | `7fc733863541eb73b64ed2171688ec9e13227b12542c4cc55115e12433cb104a` |
| profile306-client.log | `6072ce9cbc38b60fd93818d811c3b0bcfe639a2d989a5ac26b2aeb00ce26903d` |
| profile306-android.log | `5838709b6c60c57ac609dd0b3616298bd39964d5af13ad4e169d724c574752e5` |
| profile306-apk.log | `0733db2a16d98f602dacaee1640a19670073a32a7831339e3e255fd231d1a79d` |
| build-linux306.log | `efe227370d82dda79bc902e41a20a822db7a36a2cf29671656a7e382e9ff6b9b` |
| build-win306.log | `db076cb853a2f4d9c4a15ede593cc6ed8cb1b7c453eeca7ebc37d8011f4b3f6b` |
| journal306-identity.log | `af831c1f9f977fef0088800e8d52bd68c1b3f8b1d39043991167af44033ed301` |
| journal306-identity2.log | `35686afe1f8a3805477e7bf69b99d4e8855ed3ecfcc5612852574c37f792228f` |
| journal306-cross.log | `128641c92a1e5a728c5d15198d581f64f6fb10cc8fc606f91ad194fb4c532c42` |
| journal306-cross2.log | `5a92aa14c565b34c515539ee5d4f5b390342ef75de59958ed9743d6f157cc863` |
| profile306-user.log | `60b6dca90a8ea1b6b56fa0f3c5da673428bbd1f19d4ca9579c602a3fff9765f9` |
| profile306-system.log | `6b8b5c1882cc778824fc184e38a9213b6d15dab9147d53614fa91c8a7186aa46` |
| profile306-uninstall.log | `ecf680098ccaa4cf7606a41e4ccfa8ac97d932c86e6dc82412bab733fa305fe6` |
| profile306-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="windows-expiry-307"></a>

### 第 307 轮 · Windows 系统版入站代理按凭据转发

Windows 11 Home x64 隔离虚拟机，使用第 306 版完整发布包。此次只修改测试。验证依赖全新安装登记、系统 Helper、Core、独立到期服务和真实 SCM 组件，单独更换应用模块无法复现。

按 [237 版测试步骤](#237-版-windows-系统版入站代理到期发布)构建 `6d750951d` 的 [Windows 验收程序](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsManagedExpiry.cs)和[安装测试脚本](../../Tests/Deployment/WindowsManagedExpiryAcceptance.ps1)。使用已核对的 sing-box 1.14.3 固定归档。测试预置受管修订和四份独立授权，未走组件中心下载。每阶段将未占用的文档地址 `192.0.2.147/32` 临时绑定到本机软件回环，限制为 ActiveStore 和 SkipAsSource。探测器核对接口归属、证书摘要、主机名及已加载配置。先用长期授权验证双向收发，再核对每个过期授权关闭连接且接收端没有新连接，最后逐项确认有效授权均能收发。超时不计为拒绝。

| 此轮执行者 | 可转发 / 被拒凭据数 | 修订 | 发布操作号 | sing-box PID |
| --- | --- | --- | --- | --- |
| 独立服务，Core 停止 | 3 / 1 | 2 | `b7401f3c-fec0-4fc2-9812-77554b380535` | 2808 |
| Core，独立服务停止 | 2 / 2 | 3 | `4e95f97f-2ab8-45e7-9174-1416f80848b7` | 8136 |
| 独立服务，Core 再次停止 | 1 / 3 | 4 | `9ac867d5-c6f2-474f-9ad8-331c9cf8cfcf` | 2708 |
| Core 接回，两者在线 | 1 / 3 | 4 | `9ac867d5-c6f2-474f-9ad8-331c9cf8cfcf` | 2708 |

三次密封交接的任务号均为 `23c0b17a8c9a46b1b4224ae17d5348d6`，核对前序操作号和执行者，更换安装身份后读取和调度均被拒。Core 接回没有替换原进程、发布回执、Helper 或到期工作进程。卸载回执 `uplan-94f314d6d8a14bc185fb409d9fb72364`，已核对组件、服务、地址、测试路由和临时目录清理。未测试跨越到期时刻的存量连接、跨机恢复及 Windows 个人版。

| 上传文件 | SHA-256 |
| --- | --- |
| Windows Server 306 | `334fab55f96b6162085ed2284a34a9c70d90f058e5f849c64f5df1cd2d227345` |
| fixture.zip | `272432c9f65399049c99a2c3672ab50b61aaf1f9ce64dcc17cbe5926db917faa` |
| sing-box.zip | `d8b86ef58936dba9230ec6a57ffa4243933f3c14ef4809828b6c553440ed1518` |
| WindowsManagedExpiryAcceptance.ps1 | `739a6df71c212144e320d724c6d35e8763011e5900194bd6f6746b38f913a1b6` |

| 本地记录 | SHA-256 |
| --- | --- |
| expiry307-publish.log | `0c27578f90156a5bc328a080c95ce7c369ace3be2454a151d77e45183352d90e` |
| expiry307-probe.log | `6ac1e7791f92c8d8b1e7ca26b4e75b23f08a4ff8b8688f08ad836a7ad6edd150` |
| expiry307-live.log | `e7e9b3211e812d343b842dfd5c9a48993641ad2b5f5a3304dbd71105cd4455e1` |
| expiry307-clean.log | `f07a5ef6dd74efd9872ab2fc9528dfde58af00e318d2b154e68e15016c96323a` |

<a id="windows-expiry-stream-308"></a>
### 第 308 轮 · Windows 系统版到期时关闭存量连接

Windows 11 Home x64 隔离虚拟机。按[上轮方式](#windows-expiry-307)复用同一 Server 306、固定归档 sing-box 1.14.3 和安装测试脚本，核对三者摘要后全新安装，以覆盖真实 SCM 进程和 Core 停服交接。仅重建 `3c5f2fb6f` 的测试程序，fixture.zip SHA-256 为 `6ad41a475d9d42deab437575814e41e9926972be40bc59f9219cf3bb0022a2a8`。

四份 VLESS/TLS 授权分别在预置时已到期、75 秒后到期、150 秒后到期和长期有效。两个未来期限均先核对原进程和配置，再用即将到期的授权建立连接。到期前两秒在原连接上发起第二次随机数据往返，要求到期前收齐。随后并发等待客户端和接收端关闭，两端都必须在到期后观察到关闭，等待上限为第二次往返后的 25 秒。发布后逐一复测新连接。

| 执行者 | 原连接两端关闭 | 新连接转发 / 拒绝 | 修订 | 发布操作号 | sing-box PID |
| --- | --- | --- | --- | --- | --- |
| 独立服务，Core 停止 | 预置前已到期，未建连 | 3 / 1 | 2 | `c550a0b7-589e-4b8b-811f-ac952e74e863` | 3680 |
| Core，独立服务停止 | 通过 | 2 / 2 | 3 | `8ab1fe4f-b981-47a5-b093-99a1b1f6588d` | 2572 |
| 独立服务，Core 停止 | 通过 | 1 / 3 | 4 | `b989c4bf-6aa0-4966-a141-5248b465f0ce` | 2648 |
| Core 接回 | 无新到期 | 1 / 3 | 4 | `b989c4bf-6aa0-4966-a141-5248b465f0ce` | 2648 |

任务 `5783e5b19eec413e8518a35b4f69a9ee` 三次交接，其他安装身份均无法读取和调度。Core 接回时独立工作进程、Helper 和发布回执保持不变。核对卸载回执 `uplan-3c8a2e901c04457ba5bbdc077b7a552f` 的 platform.data 完成项。临时软件回环地址 `192.0.2.147/32`（ActiveStore、SkipAsSource）、测试路由、服务、组件、安装目录和暂存目录均已清除。

范围限于系统版本机回环。未验其他有效授权的存量连接是否无损、跨机恢复或个人版。

| 本地记录 | SHA-256 |
| --- | --- |
| expiry308-publish.log | `6e33f238bbfbcbe2f4f60e445c0affb52dc0b225d1d21e1ca188a8107b31282b` |
| expiry308-live.log | `2a126e2cdc97dffd71e94e785a994f56f3b01be09828ee1062525d55beb6d94f` |
| expiry308-clean.log | `f153bf2c1a71ab2b8fe0f1b877658101552bbc8627b66c6875a1613c2810008c` |

<a id="docker-heartbeat-309"></a>
### 309 版 · Linux 系统版 Docker 持续停止与恢复告警

生产提交 `f5b21b22b`，测试提交 `c23fb62a1`。Core 事件库、采集器和 Docker 注册均有改动，使用完整的 Linux x64 Server 发布包 `0.3.0-dev.stateless309`，SHA-256 为 `5e2109e0bf2fad1fad86e67f6b691f82fc5e3cde225f8d8b238c19c0b1ad473d`。Ubuntu 独立 systemd 启动，使用发布包中的非 root Core、PAM 登录、正式 Helper 套接字和宿主只读 /usr 中的 dockerd 29.8.2。私有网络仅有 lo，私有 docker.socket、服务、containerd 和 vfs 存储均随实例清理。没有在宿主安装或变更服务。

1. 使用 [run-squid-systemd-linux.sh](../../Tests/Server/run-squid-systemd-linux.sh) 传入 systemd-nspawn 的绝对路径、解包后的 payload/linux 和 docker。执行[隔离测试](../../Tests/Server/docker-alert-systemd-live.py)，采样周期 5 秒，停机阈值 3 次。
2. 仅监听时没有初始告警，启动引擎并通过 CLI 核对版本，PID 84。用只读 SQLite 核对安装实例对应的 docker-heartbeat 检查点为 0。停止 Core 和 Helper 后单独停止 docker.service，激活套接字保持监听。
3. 恢复 Core 和 Helper 后检查点为 1，登录 API 查到唯一告警 `5bc4f8bc-c7e6-4d79-a8de-5e941a8852df`，次数 1。停机中再次重启 Core 和 Helper，17 秒后仍是同一条故障事件和告警，未唤醒引擎。
4. 显式启动引擎，PID 253。检查点为 2，新增唯一恢复事件，原告警已解决且次数仍为 1。两条事件均无诊断正文。前后宿主 Docker、Nginx、Squid 均为活动状态且 PID 未变，上传和测试目录已清理。

本地 `--event-alerts-only`、`--docker-observation-only`、`--docker-control-only` 通过。此次仅证明停服时发生、重新上线时仍存在的停止可被观察。未验停服窗口内已恢复的故障、systemd failed、Windows 或远端引擎。

| 本地记录 | SHA-256 |
| --- | --- |
| docker309-check.log | `d455e763ab85c6cc4f4d9f4a018f792e51ae66bc43ad8667c77f04123630fc49` |
| build-linux309.log | `02c509336aa3bf0d946f508e4e5deb79c0da991fd35c9cb0ea75b4b7104a9a9f` |
| journal309-docker.log | `6cbd9397a3ac091ac404bf8b5f618f521fc6105dde6e4b711991876306cd8221` |

<a id="docker-heartbeat-310"></a>
### 310 版 · Linux 系统版 Docker 异常退出与离线恢复

沿用 [309 版私有环境与命令](#docker-heartbeat-309)，用 `f16d83d84` 的脚本验证 `d68c29eb1`。因 Helper、Core 和共享特权协议同时改动，换用完整发布包 `0.3.0-dev.stateless310`，Linux x64 Server SHA-256 为 `dfdaee623408467e47a0f4b96e2ac64bbcfbf697feacc065d257a3d1b587fc75`。本地事件、引擎控制和代理回归分别使用 `--event-alerts-only`、`--docker-control-only`、`--docker-proxy-only`。

| 检查点 | 私有 dockerd 29.8.2 和 Core 状态 | 经过登录验证的告警 |
| --- | --- | --- |
| 0 | PID 85，连续运行 | 无 |
| 1 | Core 离线时正常停止，接回后再次重启 Core，套接字保持监听 | 打开，次数 1，无重复 |
| 2 | 显式启动，PID 255 | 已解决，次数 1 |
| 3 | 核对主进程后仅向私有服务主进程发送 SIGKILL，systemd 报告 signal、failed、MainPID 0，套接字仍监听 | 重新打开，次数 2 |
| 4 | 停止 Core 和 Helper 后启动引擎，PID 340，重新接回后 PID 未变 | 已解决，次数 2 |

全程为同一告警 `8440fd4b-7db6-4521-9a83-8debe50af437`，按时间核对两次故障与两次恢复，无额外事件或诊断正文。私有实例、临时文件和上传已清理，宿主 Docker、Nginx、Squid 均为活动状态且 PID 未变。未验证在一次 Core 停服窗口内发生且已恢复的故障、API 无响应或 Windows。

| 本地记录 | SHA-256 |
| --- | --- |
| docker310-check.log | `a954581421bd01b7c014c0af88a72e87461cdcd058823ecaf62eab4c0572adc6` |
| build-linux310.log | `bf42b5d02bc1ed9f2db8a1ab08beed730ecbb5fc63d12c7c374aa18155a6d639` |
| journal310-docker.log | `2f05833d0007bc1b413df7354dc63207ec6967691110f9250fff19ef08f63332` |

<a id="nginx-live-311"></a>
### 311 版 · Windows 系统版独立 Nginx 在线改名、切换端口和中断核查

Windows 11 Home x64 隔离虚拟机。使用 `a461d4e82` 的 Windows 系统包，因正式 Helper 增加在线授权、进程观察、重载和恢复，需要部署包含 Helper 的完整版本。Server 311 SHA-256 为 `2af5c9a0787f7bac8763e125d5e4ce2278e3ce1d7c7b6a1b25455dde3a1a2d5c`。独立 Nginx 1.30.6 归档 SHA-256 为 `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e`。本机先通过 `--nginx-native-only` 和 `--nginx-windows-reload-only`，同一进程树的 Job 和独立枚举识别相同的工作进程，换代后旧证明失效。

使用 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 的原生 Nginx 分支，提供临时系统版的安装号、固定归档、`-ConfirmMachineChanges -ExerciseNativeNginxWrites`。按 `9476ec2e5` 的[测试脚本](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)先验普通账号，再加 `-ExerciseManagement -ExerciseNativeNginxRecovery -ConfirmNativePurgeAndReinstall -BundlePath` 和解包目录，验管理员及清空重装。重装后用 `dac9d8c41` 的测试脚本重复管理员检查，去掉平台清空和包路径参数。

普通账号写入在创建密钥或回执前被拒。没有在线授权、程序摘要不符、配置漂移、工作进程被外部重载替换或 HTTP 响应漂移时，均未按旧评审写入。下表的在线操作均核实两个端口各三个 Host、主进程不变、配置字节及 ACL、按原号重放及查询回执不再次换代。

| 变更 | 操作号 | 主进程 | 工作进程 |
| --- | --- | --- | --- |
| first → second | `095a6563-94b0-4920-966c-1dda8007f281` | 3652 | 6072 → 1180 |
| 18280 → 18281 | `508ed797-0773-4d2c-a7d2-69f34e88073d` | 3652 | 1180 → 7520 |
| 重装后中断核查再切回 first | `ed191446-9f4f-47c3-a586-f8490d435795` | 4468 | 3044 → 2144 |
| 再次改为 second | `63944839-96f2-422c-92b1-e09f69f0bc9f` | 4468 | 2144 → 3364 |
| 再次切至 18281 | `2505ebfd-7ef1-42ef-a4d8-cc54276cce10` | 4468 | 3364 → 3680 |

停服变更中断后，清空计划 `uplan-c588f216474242c99ef210d6c2aac927` 五步完成，独立服务定义、程序、配置、策略、密钥及未决快照保留。重装身份 `rki-9d8ba2dbd3857b220347e6c6630f684a` 无法沿用旧会话或读取旧回执。本机核对操作 `17179efe-5927-4ffa-8237-1a2ea4aed214` 后恢复写入。

在线改名操作 `6366d164-1989-4666-b460-78f8db951908` 完成重载后中断最终回执创建。Helper 从 7916 换至 4484，Core 6428 未变。重试显示待核查，其他写入被拒。故意改变响应时本机核查失败，恢复响应后确认候选。工作进程 3044 未变，回执只确认当前探测，未推断历史重载结果。最后按计划 `uplan-4de2c3ed08c64ce38910a54d50104f82` 清空，临时账号、Nginx、服务及目录均已移除。

范围限于单主进程、单工作进程和已授权的静态回环 HTTP。未验主进程退出后的结案、外部监听、Windows 个人版、在线 TLS 或整机断电。311 版未实测候选路由错误后的回滚。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx311-worker.log | `136f419e77d681df78699ab12fb380edbd7b821769dae9c07c39b9051dceeac6` |
| build-win311.log | `ae1766f840a2de389762e5554f2b3755f5e5a29ddd15b20d360dba1a17675e66` |
| nginx311-evidence.log | `4855ad52b6521da121111a6fe408dabb91c69db311fcd0df4bef5348b615793a` |
| nginx311-live.log | `761fb4381340fb36ce3dfcdbf31747b840a7895fe5ee7a53db75eb6a303c4843` |
| nginx311-status7.log | `0f5a43390e12d5e46629da0393a5fb64e9c83153227797a901f0c7874ae06603` |
| nginx311-recovery.log | `6fccf404762eb0efae2d3ce08523d2829dcfce4885f3ed36ef6bc101a3db23fe` |
| nginx311-remove.log | `5ae062c669051396cada7e81290af717cb5d46dd2e726dc62280c57a1199a2dd` |
| nginx311-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="nginx-rollback-312"></a>
### 312 版 · Windows 系统版候选响应失败后的在线回滚

Windows 11 Home x64，发布包 `0.3.0-dev.stateless312`，SHA-256 为 `9aa665dea87d05bbad993d7137e338fcedb572efdde0500bb57aa9360b42532f`。Helper 增加回滚前工作进程复核并修正回执语义，按安装边界部署完整系统包。独立 Nginx 使用 [311 版固定归档及回环策略](#nginx-live-311)。临时安装号 `rki-8271bb3479fa30e6b2c43de41963bda0`。使用提交 `0ed1de1ca` 的 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)，指定 `-NativeNginxArchive`、预期安装号及 `-ExerciseManagement -ExerciseNativeNginxWrites -ExerciseNativeNginxRecovery -ConfirmMachineChanges`。

[回滚测试](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)等待 NTFS 事务实际写入候选内容，再改变目标站点的静态响应。检测到原配置回写才恢复原响应，未直接修改配置或操作日志。操作 `7259d6dd-54fb-4a0f-8ab0-0a2f202d9d79` 的主进程保持 2340，工作进程由 1088 换至 8820。回执为 `Restored`，候选配置与重载通过，候选探测为 false。独立核对原文件字节、ACL、两个回环端口上的六条路由及待核查记录清除。按原号重放及查回执，工作进程不再变化。

继续在同一主进程中断操作 `0cc62352-d813-4020-bc1b-bb6931193b43` 的最终回执创建。Helper 从 6560 换为 6220，Core 保持 8356。响应错误时本机核查被拒，恢复后核对成功，工作进程 2596 不变。接着验证两次域名切换和一次端口切换，工作进程依次为 856、4848、7692。停服服务也通过原内容与候选内容两种中断核查。临时账号、站点和服务定义已移除，保留本次平台安装供下一轮测试。

本机 `--nginx-windows-reload-only`、`--nginx-native-only`、`--nginx-ntfs-validation-only` 和 `--event-alerts-only` 通过。未验恢复重载本身失败、独立主进程退出或断电。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx312-check.log | `f66980293ab49082b21c6501aad3be0c7058bd4c0442a83598dccdb8d611b37e` |
| build-win312.log | `543dede855ef9004c6c1d573c1effe0abf6217d3b648d9c004a0dd097d76aad3` |
| nginx312-status2.log | `cbbf05495e113c4ce127e0572334ed8c8ecfb68818793fbb825adce4ffec5901` |
| nginx312-status3.log | `5e1ef5fc86a7a124bfea229808ff6c4fe8305506e33d944362aeffed8456792f` |
| nginx312-live.log | `fa336333055f209a91a610f7f69460d105710d5e1561ab4f6f64029c4332e054` |

<a id="nginx-live-purge-313"></a>
### 第 313 轮 · Windows 系统版在线变更未结案时清空平台

复用 [312 版测试安装和归档](#nginx-rollback-312)，只更新验收脚本。使用 `56158b298` 的 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)，在上轮参数基础上指定 `-ConfirmNativePurgeAndReinstall -PurgeWithLiveNginx -BundlePath` 和同版解包目录。测试脚本要求管理员模式、显式机器变更确认、独立回环安装和匹配的安装号。

1. 重新验证候选响应错误时的回滚，操作号 `60130f68-e189-435f-8ff3-32d71596143e`。接着在线改名并阻断最终回执，操作号 `41ac0410-e539-4c88-8781-eaea3984b703`。Helper 从 7800 换为 2904，Core 8356 保持不变，按原号查询和重试均为待核查，竞争写入被拒。
2. 清空计划 `uplan-5d64003618784d42834da1963aec63f6` 共五步。清空前、平台移除后和重装后三次检查 Nginx 主进程 6512、工作进程 6780 及其启动时间、六条回环路由、配置与恢复目录 ACL、程序、配置、两份策略、探测文件、PID 文件、日志密钥和未决快照。全部保持不变。核对仅覆盖三个观察时点，未连续测量请求丢失率。
3. 新安装 `rki-8986a2df10c69850dcd147c02fb07d05` 拒绝旧会话，重新登录后旧站点引用及原回执不可读。新身份尝试写入仍返回 409。本机管理员核对候选成功，核查未替换工作进程。新操作 `75f00155-cc3d-4494-8f50-110ba5bc9e14` 恢复原域名，工作进程 6780 → 2708，重放无额外换代。
4. 临时站点、测试账号和配置已清理。最后按 `uplan-cfc6b4de05904b55b46c8a5b9f2e8367` 移除重装平台，核对数据清空和暂存目录清理。未覆盖跨机或 Windows 个人版。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx312-reinstall2.log | `80f2885f7f440f529f9762eb974ce71ed5691dc1a7d23d5b4fc8ab7bd7415dd8` |
| nginx312-online2.log | `bd202051de48d185cca7bea36b0b05dd4837202ee86a61b0aa1592c79005b20a` |
| nginx312-online3.log | `163d63233cb9f7dd87e43746bbd08bb3c75fe03536cdaeac2de6bbfe41d64316` |
| nginx312-remove.log | `b58d79e981e1b4e7be670500fbc389b4fbf357a9a2403aba0308bfec509b8b8f` |
| nginx312-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="nginx-master-314"></a>
### 314 版 · Windows 系统版独立 Nginx 主进程退出后的核查

Windows 11 Home x64 隔离虚拟机。因正式 Helper 的本机命令、授权核对和加密快照结构变化，部署包含 Helper 的完整系统包（代码 `1f364ffa5`，Server SHA-256 为 `654593da01a43bf6bb053d17d5b4347f31f83b084ec4e98c0b8e1bc7a406e22e`），安装号 `rki-4dd549c977a13981f9e578f5f739e6be`。使用[第 311 版](#nginx-live-311)相同的 Nginx 1.30.6 归档和脚本入口。本机通过 `--nginx-native-only`、`--nginx-windows-reload-only` 和 `--nginx-ntfs-validation-only`。

1. 候选响应错误时回滚操作 `37b2385a-9e9c-4294-95e8-4c45a06c905a`，原配置、权限和路由恢复。原主进程在场时核查候选 `8b0809a3-155b-4b2c-95fb-91947db9c709` 成功。
2. 再次阻断最终回执，操作 `53c273c0-0d2c-4e3a-8ee5-f7d46c264046`。Helper 1512 → 4536，Core 4904 未变。独立主进程 4532 退出后，以同一启动参数另起 940。旧引用、未指定新进程、传入工作进程号、变更授权及实际响应不匹配均无法结案。
3. 恢复授权与正确响应后，在本机显式传入 `candidate --new-master 940`，得到 `reconciledCandidate`。CLI 及 API 重放后工作进程仍为 5432。此结果只证明核查时的文件和响应。后续两次改名及一次改端口，工作进程依次换为 9052、4872 和 5696，各次均核对六条路由、配置、权限和重放。停服服务另验原版和候选两种核查。
4. 移除测试站点、账号及用户配置后，以 `uplan-abc0a9141c874136b6d46345c4cf4754` 清空安装。复查无平台服务、安装、数据与临时目录残留。未覆盖旧 PID 已复用、替换后人工恢复原版、在线 TLS、多工作进程或个人版。旧版本有未决变更时，升级前需先用原版本结案。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx314-check.log | `c3b7a6c31575695718fbf3cfa60b7aa8e77c61dd776ba14d23b4bfe433d92c20` |
| build-win314.log | `d063edd4505ea4f5f4f12d87ea60f7a45f5bbbf0d930ca4f701be868958761f7` |
| nginx314-evidence.log | `88ec6b97badee8a8317a23a7498f03defec72cb5b5a0fcf838931f0efd1a6961` |
| nginx314-live.log | `60e3214f68f52b290e0ac94d88a2f92e934b30a5d23490264e176b483f8058fa` |
| nginx314-remove.log | `1f1e7d7d51fa15cb4b48e4573a33dd3c115e1e8a4c5ff1d6ab940f38aefb3c1c` |
| nginx314-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="docker-heartbeat-315"></a>
### 315 版 · Linux 系统版补报完全发生在 Core 和 Helper 停服期间的 Docker 故障

使用 `50568cf0f` 的[验收脚本](../../Tests/Server/docker-alert-systemd-live.py)，按 [309 版](#docker-heartbeat-309)运行 Ubuntu 隔离系统。共享协议、Helper 读取和 Core 事件事务同时改变，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless315`，SHA-256 为 `ec2d3c72e4ecb79fa25379d6f918ab017cb965a9a26c0873c4121c24a7331d65`。先用独立实例核对正常停机和异常退出后的 systemd 单调时间。本地通过 `--event-alerts-only`、`--docker-control-only` 和 `--docker-proxy-only`，覆盖激活时间与范围变化、阈值、时钟倒退、恢复事件插入失败时的整笔回滚、重试和重启去重。

私有 Docker 29.8.2，非 root Core，经 PAM 登录。每 5 秒采样，停止阈值 3 次，离线补报阈值 15 秒，产品默认 45 秒。HTTP 查询全程只有一个告警 `9e687be1-2c63-4bbd-8017-b756ca9f94e0`。

| 检查点 | 真实操作 | 结果 |
| --- | --- | --- |
| 0 → 4 | 重跑 [310 版](#docker-heartbeat-310)正常停机、重启去重、恢复、异常退出及离线恢复。引擎 PID 依次 85、252、338 | 两次故障与恢复，计数 2，已解决 |
| 4 → 6 | 确认 Core 和 Helper 退出，停止引擎，等待 16 秒并复查停机与套接字监听。启动引擎 449，确认检查点仍为 4，再启动平台 | 重新观察后补齐一对事件。核对本地激活检查点与 systemd 一致，告警已解决，计数 3 |
| 6 → 6 | 重启 Core 和 Helper，等待 13 秒，复核激活时间和 PID 449 | 无重复 |
| 6 → 6 | 平台再次停机，短时间内重启引擎，接回后等到 PID 609 的新激活时间落库 | 仍为六条事件，原告警已解决且计数不变 |

私有文件和上传已清理，宿主 Docker、Nginx、Squid 仍活动且 PID 未变。补报使用重新观察时间。未覆盖跨系统启动、同一停机窗口内多次故障的完整重建、引擎 API 无响应或 Windows。

| 本地记录 | SHA-256 |
| --- | --- |
| docker315-check.log | `2f6469f4b258443b9c1b955decabc8508a971bf4741cf115383e0470cb05598a` |
| build-linux315.log | `8bd2ee429256f1fdbf60c27528091ea13a5a73ce1a92438fd7b62673039a91e1` |
| journal315-stamp.log | `219472a0abe3330f1297b07a75e1973d32c8bc1bc8a51c8a8c698b903e3707c9` |
| journal315-docker.log | `62bfe2296d5885a8ce27773cddec21309d3d48458923c47eb80de4eb1e0afa48` |

<a id="nginx-master-316"></a>
### 第 316 轮 · Windows 系统版新主进程分别加载人工恢复的原配置和候选

仅更改[实机脚本](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)（`892637597`）。Windows 11 Home x64 隔离虚拟机上复用 [314 版](#nginx-master-314)的系统包和 Nginx 归档。上次已卸载，核对两份归档后全新安装 `rki-1cc8414711d96efd031654369ec90204`，运行相同入口。两次均先写入候选并阻断最终回执，重启 Helper，核查待决状态、原请求重放与竞争写入拒绝。Core 保持 7892。

| 主进程与操作 | 人工操作与结案 | 重放前后的工作进程 |
| --- | --- | --- |
| 2152 → 6964，`f2b2060d-e8eb-494f-9e6d-e765f0ecf65c` | 主进程退出时恢复原文件，新主进程服务原域名，显式核对 `original` 得到 `reconciledOriginal` | 8496 |
| 6964 → 2832，`02d6c7c6-a579-46cd-89c4-521be6e7db3d` | 保留候选，新主进程服务新域名，显式核对 `candidate` 得到 `reconciledCandidate` | 9036 |

每次按相反结论、旧引用、未指定新 PID、工作进程号、改动授权和错误响应分别验证拒绝。确认前后核对六条回环路由、文件内容、ACL、工作进程和回执，未声称历史重载成功。结案后继续两次改名和一次切换端口。两项停服 SCM 核查也通过。未覆盖旧 PID 复用、多工作进程、在线 TLS 或个人版。

已移除临时 Nginx、账号和用户配置，平台清空计划 `uplan-3669dcc7c8f24958bc30dc1b9fee248f` 完成。复查无平台服务、安装、数据和暂存目录残留。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx316-evidence.log | `8c18c92585864a44433b755c4acd992554a6e8ba351e0ab92b53032df8b49dc3` |
| nginx316-live.log | `690866482581f5f9c85851d7ff6af7bdfc1ce2f7f16793e8f9ca1e81702f6abe` |
| nginx316-remove.log | `17ab9201ec142c685dbafcb12bcccd73d5420e69d94be954b04d548c0d1f4f01` |
| nginx316-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="samba-remove-317"></a>
### 317 版 · Linux 系统版单个外部 Samba 定义的授权移除

Ubuntu 私有 systemd，隔离挂载、网络和进程。使用 `b71f6ff88` 的正式 Core、Helper 和特权协议，三者同时变化，需要完整 Linux x64 Server 包 `0.3.0-dev.stateless317`，SHA-256 为 `65a0d0127058d98d6609497ebc9124bfda61a55bef416c3d1eee8cc5d3426250`。按[早期 Samba 命令](#samba-外部共享备注)调用[系统启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)和[实测程序](../../Tests/Server/samba-systemd-live.py)。按 Ubuntu 包管理器的依赖清单解包系统组件，不在宿主安装 Samba。

| 步骤 | 证据 |
| --- | --- |
| 回归 | 非 root Core、PAM 登录、正式 Helper。停服和在线备注、只读切换、SMB3 上传和下载、匿名拒绝、两种重载失败补偿通过 |
| 授权 | 未授权、授权文件权限过宽、提交前撤权均被阻断。另一 inode 上相同文件字节及同名共享无法复用评审或本机授权。原共享仍可读取 |
| 回滚 | 拒绝只移除定义的重载，回执为 compensated。重新核对原文件、SMB3 广播名称和实际读取。原授权失效，同号重放未写入 |
| 新授权后提交 | 操作 `2e3c61d6-3ff6-42eb-8899-06b8c796bf81` 核验成功，审计已记录。smbd PID 374 未变。入口未变，外部文件保留注释、所有者和 0640 权限。新 SMB3 连接返回 `NT_STATUS_BAD_NETWORK_NAME`，目录 inode、文件 inode 和文件内容不变 |
| 平台重启 | 重启 Core 和 Helper 后共享仍缺失，按原号查询和重放得到相同结果，配置文件无第二次交换 |
| 清理 | 私有文件与上传已清理，宿主 Nginx、Squid、Docker 仍在运行，三者和 smbd 的 MainPID 均未变化 |

本地通过 `--smb-samples-only` 和 `--file-services-only`。桌面程序 `d3199ca07` 的文件服务测试覆盖未保存输入、确认取消、移除后空列表和回执。Android `59fe7a6e6` 的 66 项 SMB 单元测试通过，含授权变化后拒绝提交及丢失回执后按号查询。本轮未证明已有连接立即断开。Windows 共享定义移除、平台组件清理、多共享配置和个人版不在本项通过范围。

| 本地记录 | SHA-256 |
| --- | --- |
| smb317-check.log | `abe6d09a027a54fef850763faea30494992c447096ee0823c531c16cf7d9e8bf` |
| build-linux317.log | `b7cd247452837a50b3efcb88870f8b828d69d978fca271c145cc59931e0af078` |
| journal317-samba.log | `97e9aefe170599f22fca9db2a66d9e82c934c13d4486897497966a7f8963fac8` |
| smb317-client.log | `a49bcfc6a2992592048e1a2d89def8bb4055700fef74f9715673a65bfc56e2fb` |
| smb317-android.log | `1ffd2720d8f361b8193b3d511f55a73463e07518e80837ea6201965ebe1ab84b` |

<a id="samba-remove-318"></a>
### 第 318 轮 · Linux 系统版 Samba 移除与控制端交接

使用 [317 版完整包](#samba-remove-317)，本轮只改测试端与私有启动脚本，宿主未重新部署。服务端脚本先核对同号操作 `c8032617-a5c4-4133-b913-c8be2881d58c` 在平台重启后仍可回查。随后分别为两个客户端在隔离环境重新写回外部测试定义，独立重载，验证可读后，按新修订各授权一次。每次移除和最后一次交接完成后，分别从主机侧验证 smbd 主进程 374、入口和注释、目录与文件 inode、文件内容及新 SMB3 连接的 `NT_STATUS_BAD_NETWORK_NAME`。

| 角色 | 证据 |
| --- | --- |
| Windows 桌面客户端 | 经正式 SDK 登录，使用文件服务 ViewModel 预览、确认、主机提权和提交。操作 `0f8153c4-5dd1-4b5b-b0a8-af383277792d` 返回 verified，审计已记录，无归属台账写入。刷新后列表空，无可复用的移除入口 |
| Android 模拟器 | 接管后查询桌面操作返回 404。生产仓库对重新创建并授权的同名目标重新评审，操作 `c0a38ced-7602-4337-a7be-5e9380d0bb20` 验证成功，按原号回查一致，待处理标记清除。列表为空，磁盘观察覆盖仍可核对 |
| 原控制端 | 可读空列表。查询本端原回执、预览及以新操作号提交交接前的评审均返回 403 |
| 其他模式及边界 | 此处 Windows 为客户端。未验证 Windows 服务端、个人版或 Android 实体设备。测试直接驱动 ViewModel 与仓库，未逐控件点击 |

复核使用 `f4e98937d` 的[系统启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)和[双端驱动](../../Tests/Server/drive_nginx_handoff.py)。启动参数依次为 systemd-nspawn、解包后的 payload/linux、samba、Samba 软件包根目录、SSH 测试用户所有的 0700 临时交接目录、removal。调用 `exercise(..., smb=True, smb_removal=True)`，通过本机回环及 SSH 私有通道访问无外网的隔离实例。桌面构建有 143 条警告和 0 个错误，测试 DLL 的 SHA-256 为 `1785d19d0b158b08561e1da31e62c4d7d0e8689ec29594660ead65d282980ce2`。移动端构建和测试入口见 [Android 文件服务记录](../../Client/RelaxKonOS.Client.Android/docs/features/Smb.md#共享移除交接实测)。

Ubuntu 临时目录和上传已清理，宿主 Nginx、Squid、Docker 的活动状态及主进程号未变，smbd 的 MainPID 未变。已关闭本轮只读 AVD。

| 本地记录 | SHA-256 |
| --- | --- |
| smb318-desktop.log | `41ac05a2eb9a9c3657d44dc3f10be5858c9b93c1704ff6b9317c8681c31b7cee` |
| smb318-apk.log | `d1381784ce8dd9860cb34f9fefc9c8fadcfb9d50633955ecdd2413f32d96053a` |
| journal318-samba.log | `690f0278acae700b3b893d4a3d57b29c36147c0b55d2b10ffa92ab2da2cd4f26` |
| smb318-emu-clean.log | `3fbbfad31ee4bef84f0de44786186df20dacafc796740d427b5111b6867659aa` |

<a id="samba-remove-319"></a>
### 319 版 · Linux 系统版移除多共享配置中的指定定义

Ubuntu 私有 systemd 运行非 root Core、PAM、正式 Helper 和独立 smbd。修改同时涉及 Helper 和 Core 的配置图、发布前授权与写后核对，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless319`，SHA-256 为 `689b2036ffcf809f1f168fa1dfdc667b258256d669e2216a746c5e92836eabfc`。复核使用 `fc2f54599` 的[测试程序](../../Tests/Server/samba-systemd-live.py)，按[317 版](#samba-remove-317)的方式启动。授权文件见[管理员说明](../services/file-services/RelaxKonOS.FileServices.Smb.Administrator.md#单独授权移除-samba-共享定义)。

| 步骤 | 结果 |
| --- | --- |
| 单共享回归 | 未授权、授权文件权限过宽、撤权和原样重建均拒绝。重载失败后恢复。重新授权后 `3a20979c-29fc-4524-a06b-775de92fb5c2` 核验成功 |
| 同一外部文件 | 按顺序设置 Archive、Documents、PublicDocs，目录各异。仅授权 Documents，另两项的提交均为 409。修改 Archive 备注使原评审失效。重复目录、隐藏、访客和未知参数均阻断评审 |
| 重载失败 | `d13883c5-5985-4c33-b889-c58f3961e372` 返回 compensated。整个文件逐字节恢复，三个共享各自通过 SMB3 下载和内容比对 |
| 移除中间段 | `4c80cfe0-e4a0-473b-b5bd-e9959859acaf` 核验成功并记录审计。smbd PID 375 不变。Documents 的新 SMB3 连接返回 BAD_NETWORK_NAME。目标目录与文件 inode 和内容保留。其他段、注释、入口字节及文件属主和权限不变，两个保留共享均可从新连接读取各自的随机文件 |
| 重启及清理 | Core 与 Helper 重启后回查与同号重放结果相等，配置 inode 不变，再次验证三项访问结果。已清理上传和隔离目录。宿主 Nginx、Squid、Docker 保持活动，三者和 smbd 的 MainPID 均未改变 |

本地 `--smb-samples-only` 与 `--file-services-only` 通过，覆盖首、中、末段、UTF-8 签名、换行、注释、剩余路径及修订不匹配。桌面文件服务回归通过。此项仅覆盖单个外部 include 中的独立静态共享。未覆盖跨文件与动态定义、已有连接强制断开、Windows 共享删除或 SMB 组件清理。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux319.log | `56779b2ccb4254fbbb513f46341992d564a7460b02ccf89db2b6a01ffdda57ab` |
| smb319-check.log | `2c418ff9972507e691b5f82f0683bb7835ba56e7767aad586af010b477ce335d` |
| smb319-client.log | `cb13f1c760bc4f194b0066b3682982263262ce36a1a7cacdc986caeab8f06830` |
| smb319-android.log | `a410e804a3a6842c7ea1a66d150314e1c99a026af399db8892f2095e4b2042e8` |
| journal319-samba.log | `93b61a318aeef4a9fba6610441df5bbcf3ebfb9611570a83d067cd955d2351e1` |

<a id="samba-remove-320"></a>
### 第 320 轮 · Linux 系统版多共享的双端移除与交接

复用 [319 版 Linux 包](#samba-remove-319)，按[第 318 轮的交接步骤](#samba-remove-318)运行。使用 `fc2f54599` 的隔离实例、`6924de0b8` 的[桌面程序](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/SmbHandoffChecks.cs)与 `fb098b882` 的[移动端测试](../../Client/RelaxKonOS.Client.Android/docs/features/Smb.md#共享移除交接实测)。测试程序在两端各自执行前恢复三段配置并重新授权 Documents。两次移除各自绑定独立的配置修订。

| 角色 | 复跑结果 |
| --- | --- |
| Windows 桌面客户端 | 选择 Archive 时没有移除入口。选择 Documents 后通过正式 SDK 和 ViewModel 预览、确认、主机提权并提交。操作 `55acc2dd-6c6f-4f65-b709-b027ef741dea` 返回 verified，审计已记录。刷新后只剩 Archive 和 PublicDocs |
| Android 模拟器 | 接管后查桌面回执为 404。仅 Documents 可评审移除。操作 `691ca272-7df9-41f5-bee3-74ed36de4ce8` 核验成功，按原号查回执一致，待处理标记清除。剩余两项修订更新，名称、路径、备注和配置标志等保持不变 |
| 交接后的原控制端 | 仍能读取两个保留共享，原操作回执、预览和按新操作号提交原评审均返回 403 |
| Ubuntu 现场 | 两次提交及最后交接时均从新 SMB3 连接读取 Archive 和 PublicDocs 的不同探针文件并核对内容，Documents 返回 BAD_NETWORK_NAME。smbd PID 374 不变，目标目录和数据保留。临时目录与上传清理完成。宿主 Nginx、Squid、Docker 保持活动，三者与 smbd 的 MainPID 未变 |

首轮的桌面断言检查两个保留共享，成功提示误写为空列表。仅修正提示后重建测试项目并复跑全程。上表采用复跑回执。桌面测试 DLL 的 SHA-256 为 `b09803653ca6b8e4d37bcf5c39799b6213e26a005a575c4bcf9e83829eb62f04`。首次构建有 121 条警告，仅构建测试项目有 81 条警告，均为 0 个错误。只读模拟器已关闭。此轮未测 Windows 服务端、个人版、实体移动设备和逐控件交互。

| 本地记录 | SHA-256 |
| --- | --- |
| smb320-desktop.log | `9fb942900726c04209cc75a8368bb7922b2d405c56188d699ab74b19d02c281e` |
| smb320b-desktop.log | `d4b78c030722775a397298a487409981cd892a8e722bc12aea84ada51d76cd55` |
| smb320-apk.log | `b9a285045cfa2a797b1ea08778c4759758b379d0dc6ae0b666258d338bbf26d1` |
| journal320-samba.log | `4f0f2ad7d3d3aee93a2fcb682306b29af4d704e2dffc9355c5d196d377f1336d` |
| journal320-samba-repeat.log | `67c31fe6ad3f422d96a4ba53c2ce0632d448b7871d5e2c6f43785d74bcad38c2` |
| smb320-emu-clean.log | `3fbbfad31ee4bef84f0de44786186df20dacafc796740d427b5111b6867659aa` |

<a id="samba-remove-321"></a>
### 321 版 · Linux 系统版在多个独立 include 中移除一个定义

Ubuntu 私有 systemd，真实 PAM、非 root Core、正式 Helper 和独立运行的 smbd。配置图与授权检查同时改变，完整 Linux x64 Server 包 `0.3.0-dev.stateless321` 的 SHA-256 为 `a5e7d3f4417ca6727e84d3472e008afdb2ba48e3cd90c1c840e8acb5eb4cbd7f`。按 [317 版](#samba-remove-317) 的启动方式运行 `58e0031e2` 的[现场测试](../../Tests/Server/samba-systemd-live.py)。本地 `--smb-samples-only` 和 `--file-services-only` 通过。重测单共享和同文件多共享后，将 Archive、Documents、PublicDocs 各放在一个文件内，入口从三个独立的全局段按顺序引入它们。

| 步骤 | 结果 |
| --- | --- |
| 边界 | 授权目标是第二个文件内的 Documents，另外两项均拒绝提交。第三个文件原字节重建后，先前的提交返回 409，原授权失效。授权文件误填第一个文件的摘要同样被拒绝 |
| 重载失败 | 操作 `ed400228-1fd4-47d3-a632-96fed8b1ab99` 返回 compensated，目标文件字节恢复，三个共享各自完成新 SMB3 连接的实际读取 |
| 正常移除 | 操作 `4ba2d4f1-7719-42fd-815f-ec4507cbab6a` 验证成功并写入审计。目标配置文件只保留注释，数据和目录保留。主配置和另两个文件的 inode、ctime 及字节均不变。smbd PID 374 不变，Documents 返回 BAD_NETWORK_NAME，Archive 和 PublicDocs 下载内容正确 |
| 重启复核 | 重启 Core 和 Helper 后回查与重放获得相同结果，没有再次交换文件。重复核对实际访问、文件身份及内容通过。宿主 Nginx、Squid、Docker 保持活动且主进程号未变，宿主 smbd 的 MainPID 未变。已清理隔离目录和上传 |

仅适用于[管理员手册](../services/file-services/RelaxKonOS.FileServices.Smb.Administrator.md#单独授权移除-samba-共享定义)中主配置直接引入的静态外部文件。嵌套 include、依赖前段作用域的定义及动态来源均不开放。只读切换仍限单共享。本轮未测 Windows 服务端、两种个人版或组件清理。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux321.log | `8976c48a3ed788d600f0de4cc690ed85ad598b790f37cdcf9fe3d85a0ca4802c` |
| smb321-check.log | `3b49b1f6170ddb799a0328ef36031bf677c81fa248100ca077d764bd9442d899` |
| journal321-samba.log | `de6e21d3be3477ea26fab4ca0b073bc2b309340a7a8def01e49da1a0eb353063` |

<a id="samba-remove-322"></a>
### 第 322 轮 · Linux 系统版多文件共享的双端交接

沿用[第 320 轮](#samba-remove-320)的桌面测试程序集和[Android 测试包](../../Client/RelaxKonOS.Client.Android/docs/features/Smb.md#共享移除交接实测)，已核对三项摘要。用 [321 版](#samba-remove-321) 的 Server 与测试脚本执行 removal 交接。每个客户端登录前均由隔离测试程序恢复第二个文件中的 Documents，重新验证 SMB3 访问并单独授权。

| 复核点 | 结果 |
| --- | --- |
| Windows 桌面客户端 | 仅 Documents 提供移除，操作 `cb9c280e-405f-4e83-865f-ee4745a442af` 核验成功，刷新后只剩 Archive 和 PublicDocs |
| Android 模拟器 | 接管后查询桌面回执为 404。独立操作 `41f07696-9e35-4787-986c-29e0c7f4595c` 核验成功，待处理标记清除。两项保留共享修订更新，其他属性保持一致 |
| 原桌面客户端 | 仍可观察两个保留共享。查询原回执、预览、用新操作号提交旧评审均返回 403 |
| Ubuntu | 两次移除及最后交接后，主配置和两个非目标文件的 inode、ctime 和字节不变。smbd PID 374 不变，两个保留共享分别下载校验通过，Documents 新 SMB3 连接均返回 BAD_NETWORK_NAME，目录和文件保留 |

本轮使用 ViewModel 与仓库测试入口。未验证 Windows 服务端、个人版、Android 实体机和逐控件操作。Ubuntu 运行目录、上传和只读模拟器均已清理。宿主 Nginx、Squid、Docker 均保持活动，三者和 smbd 的 MainPID 均未变。

| 本地记录 | SHA-256 |
| --- | --- |
| journal322-samba.log | `f4e1a0e2a688ee1ccc69f2993495ed8d762caf415a688b40e6855c19331022bb` |
| smb322-emu-clean.log | `3fbbfad31ee4bef84f0de44786186df20dacafc796740d427b5111b6867659aa` |

<a id="nginx-preflight-325"></a>
### 323–325 版 · Windows 系统版启动时序与首次 TLS 评审失败

隔离 Windows 11 家庭版虚拟机，初始没有平台服务、安装目录、Nginx 服务或测试进程。变更涉及系统版安装脚本和正式特权 Helper，使用完整 win-x64 Server 包。以下均为未通过的尝试。

| 版本 | 证据与处理 |
| --- | --- |
| 323 | 首次启动脚本误用 314 版摘要，安装前阻断。修正后两次安装在服务管理器连接超时处中断，7009 对应 30 秒，7000 返回 1053。单独启动同一注册的 Server 用时约 3.4 秒，未将此视为完成安装 |
| 324 | `9b08df102` 新增一次受限重试，立即检查仍未通过。第二次实测记录到 09:14:51.507 安装报错，09:14:51.760 服务显示停止但仍有原进程且未见 7009，09:14:52.725 原进程消失并读到一次超时事件。两版均未生成安装记录，核对包摘要、服务命令、联接与目录后清理本轮残留 |
| 325 | `964a89f09` 改为有界等待，保留原来的重试次数与身份检查。首次启动约 20 秒，五服务运行，未触发重试。已验证站点发现、旧路由拒绝、越界 include 和额外主进程阻断。TLS 未提供评审入口。使用已安装程序集进行隔离诊断，证书对、站点配置、实例和配置图通过检查，授权时序列化匿名对象的 stamp 和 Stamp 引发名称冲突。正式清空回执 `uplan-baffd760b6854b27989876d648db7710`，临时账号及测试目录已清理 |

[服务安装器](../../deployment/windows/Install-RelaxKonOSServices.ps1)没有修改全机超时时间。延迟事件与进程退出、拒绝其他服务或错误路径、重复启动失败均由模拟测试核对。117 项安装载荷、94 项激活和恢复检查及启动器失败检查通过。此处不计在线 TLS 通过。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win323.log | `ee6d6b3e40c75e06743838d9726d9a5d5631347df2954f6e64163de3cf2001c0` |
| nginx323-diag2.log | `7282c6ae407cb7db0afe76a6bc22a5e91c4247a553bae372085972004bf62f46` |
| nginx323-start.log | `f86ff2fae6ac64489715f8852d382b9bdb52e5af02de1e4943564afeaca53e38` |
| nginx323-partial-clean2.log | `882a459ea75a6428d869479cd95b6c52bdfadd785dd2a696a38a947f8984dd4a` |
| build-win324.log | `5a93f926f7efae34fb2047ea84b64e8f97b2892d21bc040c4f50eae31f700560` |
| nginx324-timeline3.log | `fc4bfad3b817e3dca5928414c2c31a5a91a595b788805c0e17ac462c5152205e` |
| nginx324-partial-clean.log | `e8f8debbba7983729480d608356917a2e20456452584e735f777043dc44c2a33` |
| installer325-check.log | `19da36c789838d23e1d2a5a368f3758d3e53faf4868131916a7bf644de5d1842` |
| build-win325.log | `84988c637934a0a9f0ebc2b67718acf43bd22f986374308ba8ee3749b93a86ad` |
| nginx325-status2.log | `52c3f9cdeb762faa4024313d9dc6b10430d4f71bb6968aa45545edfbc1faa722` |
| nginx325-live.log | `2e242ea0bc4886b7e255fd19c1a1d1feb9ec92d624079d997b39a83d21aee43b` |
| nginx325-diag3.log | `783d6de1362be19623485f0362a8734899ce91bed24bc65442a7b188befe27ee` |
| nginx325-remove.log | `9cba638c5597f2f23d19ff20bc0cc26e8c28eb9cccf6d368d8a36f2bd7cf270d` |
| nginx325-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="nginx-tls-326"></a>
### 326 版 · Windows 系统版原生 Nginx 在线 HTTPS

在 Windows 11 Home 虚拟机安装 `0.3.0-dev.stateless326`，win-x64 包 SHA-256 为 `4750ced96115ee24018bfbbb895931b2a4c43bf0d5f43d99b7314aa5b9565456`。Helper 及服务安装器均有改动，因此部署整套 Server。首次启动 Core 6044 正常，未触发 SCM 超时重试。独立 Nginx 1.30.6 压缩包 SHA-256 为 `c6ee35edb0a861063323f709192ae50d1eefaF2ea7d00678bd2b22d8542dc61e`。

[系统版验收入口](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)绑定安装号，启用 `-ExerciseManagement -ExerciseNativeNginxWrites -ExerciseNativeNginxRecovery -ExerciseNativeNginxTls`，指定独立程序包并确认机器变更。[站点测试](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)对回环端口 18280、18281 分别以 first、second、fallback 三个 example.test 子域名进行全新 TLS 握手。每次核对六组 SNI 对应的叶证书指纹与正文，同时核对配置原文、权限和重复提交。

| 操作 | 现场结果 |
| --- | --- |
| 材料与评审 | 错误叶证书指纹、私钥权限过宽和密钥不配对均被拒。相同字节替换密钥文件、工作进程更换、响应变化均使旧评审失效 |
| 候选响应错误 `915a0164-2258-461a-b33e-1c3875c6a768` | 主进程 8784，工作进程 2340 → 7856，恢复原配置、权限和六组响应，重放无二次变更 |
| 最终回执写入中断 `d5b4a386-2aae-450b-810d-f1e82157618e` | Helper 4336 → 8860，Core 不变。未决时阻止竞争编辑，响应不符时拒绝确认。核对候选后工作进程 7824 未变，本机命令和 API 可重查 |
| 新主进程核查原配置 `d9496e62-56d6-42bd-b259-5973c83ed3cc` 与候选 `1fdbde3b-8824-4bd2-958e-b46858f5e6cd` | 主进程 8784 → 3288 → 3992。拒绝旧引用、未指明新主进程、误用工作进程和授权变化。分别核对现场后结案，核查本身未触发重载 |
| 域名 `a1068f07-6455-406f-86c1-82572f83fbe7` 与端口 `bf5763a2-c9c6-4529-ac6e-3cf6852f490f` | 主进程保持 3992，工作进程 4612 → 3768 → 4896。两次变更均通过六组核查 |

停服回归使用 HTTP。未覆盖 Windows 证书切换、外部监听、多工作进程、个人版及桌面和 Android 界面。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win326.log | `ff0946ce805edcd12fb748d61abc9a37b9cbc58f2436128238f3375d28a39ced` |
| nginx326-check.log | `decc3767f6ab0223111bbd85d7fb5b110f034cb804a16a8d311041294bfa3b93` |
| nginx326-status2.log | `87f3bead093c893cfe48fc3941356af4fd12c7dcc781b4c51ff0aa87d78bbb83` |
| nginx326-evidence.log | `2d6e4139745c4831c2891e311fae62e98ddfc129bf01596bfab957ba25f763f2` |

<a id="nginx-tls-purge-327"></a>
### 第 327 轮 · Windows 系统版 HTTPS 编辑未决时清空重装

沿用 326 版包和同一台虚拟机，增加 `-ConfirmNativePurgeAndReinstall -PurgeWithLiveNginx` 并传入原包路径。原安装为 `rki-562d0986368276517dd5c0edc015cd26`。

1. 验证错误响应回滚后，阻断 `734a5601-4cea-49ea-9178-464d1a516602` 的最终回执。Helper 3032 → 2648，Core 6044 保持。重放和竞争写入均被阻止。
2. 正式清空计划 `uplan-3ef64eedb6d24479bfa4a02053efa492` 完成五步。新安装为 `rki-dbe08b3f48896a7822cc7a5bae3cc042`。清空前、清空后和重装后，主进程 3416、工作进程 5592 和六组 HTTPS 路由核查均通过。配置、程序、授权、证书和私钥、独立日志密钥与未决快照摘要均不变，配置和恢复目录权限保持。仅在这些时间点采样。
3. 旧会话返回 401，旧实例引用和旧操作回执返回 404，新评审返回 409。本机按原操作号核对候选后，工作进程未变，新身份仍无法读取旧回执。新评审 `ec342c06-da53-4592-ab30-1da8d6954197` 恢复原域名，工作进程 5592 → 2004，六组响应通过。
4. 单独移除测试站点和临时账号，复核原生清单为空。按新安装号执行 `uplan-888d2789b6814c45abe97dc9ab5fe4af`，确认平台服务、程序与数据目录均已移除，最后核对并清理临时包目录。

| 本地记录 | SHA-256 |
| --- | --- |
| nginx327-evidence.log | `0e91e521d08367ca1d9f791926517d6dd26d4c25122bee57c707ef26f77e45a0` |
| nginx327-remove.log | `43c6c4aafef917f0203b75afc0b0852e1e432a59d8b2a65711a1bb115aefbb5c` |
| nginx327-clean.log | `a2824e8d2fa8baea75da3f9ba482f718b6efc85ed071575f7dc2c62488d13b80` |

<a id="nginx-tls-linux-328"></a>
### 328 版 · Linux 系统版共享证书校验回归

Windows 和 Linux Helper 共用 [NginxTlsMaterial](../../RelaxKonOS.PrivilegedHelper/NginxTlsMaterial.cs) 后，在 Ubuntu 上从 `0.3.0-dev.stateless328` 的 Linux x64 Server 包提取 Core 和 Helper，包 SHA-256 为 `432e759c52a3f0131d21e692b3a5fba7faafb05d93529bacd19e9619396b8b23`。使用[隔离启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)的 `nginx certificate` 参数，在私有网络和 systemd 中运行[站点验收](../../Tests/Server/squid-systemd-live.py)。不替换宿主安装。

- 停服及在线改名、在线端口往返通过。正文正确但实际证书不符时拒绝交换。重载后正文不符时恢复原监听及六组 SNI 路由。未授权组合和同内容替换备用私钥后的旧授权均被拒绝，后者返回 403。
- 切换备用证书 `9ddb1ef5-6dbc-4a8f-94c9-bc7332a90c74`，切回主证书 `14a0d3f7-9c78-4975-8f94-5b619162fa41`。每次均以全新握手核对两个回环端口和三个域名的指纹与正文，证书和密钥文件的 inode 与摘要保持不变。
- 在线切换和回滚期间分别强停 Helper，按原号核查候选 `3b1cdfec-fa6f-41d7-9db5-d4cbc011da22` 和原配置 `4c12ced9-ba6b-42a9-99ae-8bc6466bdcbe`。缺失证据或响应不匹配时保持未决。恢复后幂等回查，竞争请求保留独立冲突回执，新评审可执行。
- 停服操作 `397057f3-c8e2-4ec7-84d6-705d2cbd638b` 核对磁盘后恢复主证书，未启动服务。另一次同内容替换目标配置后，拒绝结案并保留未决证据。
- 退出码为 0。已移除隔离目录和上传文件，宿主 Nginx、Squid、Docker 仍运行且主进程号与开始时一致。该轮未复测双端交接、Linux 个人版或整机断电。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux328.log | `7a953b6a0581bbd3ec9576833e251086e526105e83d1638882d567c323a97298` |
| nginx328-live.log | `1a05b8960bf35a8e682a18b28468d02c64be11431bcff4d47e4ea1b964d7856b` |

<a id="terminal-alert-329"></a>
### 329 版 · Linux 系统版补报应用部署和 Compose 操作结果

在 Ubuntu 私有 systemd 和回环网络内运行 `0.3.0-dev.stateless329` 的非 root Core、Helper 与 PAM。Linux x64 Server 包 SHA-256 为 `4b231004f7b0f58f2397c18f71a15ca8b0baa769b6612b20d256baece1a07781`。改动涉及 Core 的事件存储、启动注册以及两个协调器，因此从同一发布包提取进程文件，没有替换宿主服务。

[测试运行器](../../Tests/Server/RelaxKonOS.Server.Tests/TerminalOperationAlertChecks.cs)的 `--terminal-alert-fixture <不存在的绝对路径>` 通过两种生产存储写入模拟台账。[隔离启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)依次接收 systemd-nspawn、解包后的 payload/linux 目录、`terminal` 和台账根目录。[验收脚本](../../Tests/Server/terminal-alert-systemd-live.py)先通过登录后的 API 建立空事件库基线，停止 Core 和 Helper，放入两份台账并将模拟完成时间设在基线之后。没有执行实际部署、拉取镜像或启动 Docker。

| 现场 | 验证结果 |
| --- | --- |
| 启动补报受阻 | 在隔离事件库中设置临时 SQLite 触发器，禁止写入指定的三条后续事件。两类首次失败均已可见，各有一条开启的告警。受阻事件中包含排在前一条失败之后、尚未被尝试的操作 |
| 解除限制 | 删除触发器后，Core 94 在进程内重试，最终时间线为五条。应用部署告警 `ee49b680-71af-42b4-927f-45377bf75a24` 计数 1。Compose 告警 `180634e1-e5f4-4812-92f0-ab90494956e2` 计数 2，包含部分失败。两条均恢复 |
| 再次启动 | 原操作号、完成时间、事件号与告警号核对通过，取消和中断均未发布。未返回项目名或诊断数组。两份领域台账 inode 和内容摘要未变化 |

本地 `--event-alerts-only` 与 `--stack-operations-only` 通过，另验运行期间即时写入失败唤醒、先到恢复后到旧失败、保留期过滤和已有 Compose 操作恢复。未验证台账裁剪后的补报、物理断电、其他安装模式或双端 UI。

| 本地记录 | SHA-256 |
| --- | --- |
| terminal329-build.log | `5373329b642e8f5daef14f65b15a00bcefbbec4c04f0ad86b267c7c6962101e1` |
| terminal329-event-alerts.log | `f133df503a057819220ba52bd5befd26bf5ad1ce68f9fba2da5ca20c414c958d` |
| terminal329-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| build-linux329.log | `b91d0a5b36f85b0a2e62089409f8defd7cef049ed9c5ec2d820bce72ec8ba6d7` |
| terminal329-live.log | `4323c1d15da408ac4a8c8d90e1d52015933cb1a436ccdab46ee357b4949da74b` |

<a id="terminal-alert-330"></a>
### 第 330 轮 · Linux 系统版停用告警中心和单个来源

同一 329 版包、两份模拟操作台账与新的隔离启动环境。两类采集器均记录了被拒写入，解除限制后 Core 93 补齐五条时间线。部署告警 `20c2a5f1-fed8-47d6-9417-154c1d7cc219`、Compose 告警 `6a7a6b7e-7a98-442d-8def-c547a1b0e822` 已恢复。按配置分别重启并核对 API 和数据库。

| 启动配置 | 实际结果 |
| --- | --- |
| `EventAlerts__Enabled=false`，指定空路径下的新库 | 事件列表返回 404，未创建该库，两份操作台账不变 |
| `Modules__Docker__Enabled=false`，新事件库 | 只补报应用部署的两条事件。早于该库基线，未产生告警 |
| `Modules__ApplicationDeployments__Enabled=false`，另一新事件库 | 只补报 Compose 的三条事件，未产生告警 |
| 恢复两个模块及原事件库 | 原事件号与告警号不变，仍为五条事件、两条已恢复告警 |

两轮均以 0 退出。隔离目录和上传文件已移除，宿主 Nginx、Squid 和 Docker 保持运行，主进程号与开始时一致。此处验证启动配置，未执行运行中的模块热停用。

| 本地记录 | SHA-256 |
| --- | --- |
| terminal330-live.log | `1d7da4c63ec2a3a91baa4a1566c06a11f92857a284f5eb3dff4f45d677e77ed5` |

<a id="deployment-alert-331"></a>
### 331 版 · Linux 系统版真实镜像部署、告警补报和修订回执

继[两份模拟台账](#terminal-alert-329)后，在 Ubuntu amd64 上以 PAM 账户调用创建应用、部署、操作回查和事件中心 HTTP 接口。使用独立网络、systemd、非 root Core、正式 Helper、临时 Docker Engine 及回环镜像仓库。工作进程使用系统自带的 sleep 和依赖库。仅对隔离事件库设置临时拒写触发器。应用目录和操作台账均由生产代码生成。

[入口脚本](../../Tests/Server/run-container-interruption-linux.sh)接收解包后的 payload/linux、systemd-nspawn 路径和 `--private-deployment-alerts`。使用 `systemd-run --quiet --wait --pipe --collect --property=Delegate=yes --property=RuntimeMaxSec=240s` 启动挂载命名空间内的脚本，传入绝对路径。见[部署断言](../../Tests/Server/deployment-alert-live.py)。部署协调器和 Core 操作台账同时变更，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless331`，SHA-256 为 `2a2a1a943b182d0fc0b7ca14bbe9815e7fc972abdf703350c3641da8dd0a5387`。未替换宿主安装。

**未通过的尝试**

- 329 版在普通隔离进程环境成功补报拉取失败，实际创建容器后启动失败。直接启动同一镜像也在应用 cgroup 限制时失败。改用委派 cgroup 的私有 systemd 启动并补齐工作进程依赖库，未关闭生产资源限制。
- 329 版在新环境的部署 `fd9a68ff-d044-4c2c-adbd-161cdda85581` 成功，但修订回执核对失败。代码复查确认普通部署从未写入目标修订。331 版在创建阶段绑定修订 ID 与序号。

**331 版结果**

1. 应用 `ddc2a513-bb51-4182-b771-6f2145310ac0` 的操作 `07278a57-2f0e-4dbb-94d9-8a94a8b1a25b` 拉取缺失清单，返回 `application-deployment.image_not_found`，无修订或容器。即时发布与后台扫描均被拒写。强停 Core，在离线时解除阻断，重启后仅打开告警 `51238c7d-a40f-4b19-9ad1-e2d4b5d4bb84`，同键重提交未访问仓库。
2. 再次阻断告警写入。操作 `54c7ebcf-b454-4b85-aca8-3c4e8bfdc8e4` 部署可运行镜像。目标修订 `aa60d9b6-f121-41d7-a5f8-c555c832339f`、序号 1 与目录一致，容器 `fb014813fb530557f0aeeb4f894220bda3969792a1bb4079d49ca3093cd2ed19` 的应用、修订及操作标签和镜像身份通过核对。解除阻断后 Core 249 进程内完成补报，原告警恢复，计数为 1。
3. 再次强停和启动 Core。失败事件 `efa967cf-217d-4d4d-a72e-f4f99b553c73` 和恢复事件 `82cda746-ee5f-4fe4-ba3a-cfa1cf0c0535` 未变。原号回查和同键重提交未更改操作文件 inode 或摘要，仓库请求数保持 8，工作进程 398 和容器启动时间保持不变。临时文件和上传已移除，宿主 Nginx、Squid、Docker 主进程号未变。

本地目录更新、部署定义、事件告警、Compose 定向回归通过。实机范围为单容器镜像部署，未覆盖部署命令执行过程中的强停、受管 Compose 实机派发、回滚、保留重装、其他安装模式和跨端界面。

| 本地记录 | SHA-256 |
| --- | --- |
| deployment331-live.log | `201063c06b3b3aea51feffec9f15cfa74f5d48aee9be1454d9354b369596da27` |
| deployment331-diag.log | `589d4fbc36748ded0f5df4952d312f8ca0e628ecdf17b9eefad637fbe44fb62b` |
| deployment331-boot.log | `570518ec0083730b14288a07596a584b9dad550b8809f20ab428bfccd2257551` |
| deployment331-build.log | `bf6c7903a379df3a3ff9ba3ec60ae55bd0d5ea65e4557a6f31094c45a43ce354` |
| deployment331-catalog-update.log | `cdf40d9d611778d5e6573ab6c4718362e598005748c0689774fb697c915f1b98` |
| deployment331-deployment-definition.log | `d7a0122626fd93242268804c192c9fc11515a7036839308e74fd3cf8dcc36026` |
| deployment331-event-alerts.log | `7fc550fe04806f86d44d928e29d9beaf926801ce76bca105d7ce9ad2217a75c5` |
| deployment331-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| build-linux331.log | `8ebcfa3fd070ebafb9e54c8da45c65247f74da8fd5449cfd5e8fbf44b089082c` |
| deployment331-fixed.log | `66520b2dee364f4d9f2860c82f405ed4616d18741ae22a9501703185f1ba75cc` |

<a id="deployment-candidate-332"></a>
### 332 版 · Linux 系统版部署中断时核对候选容器

沿用[331 版](#deployment-alert-331)的 Ubuntu 私有 systemd、独立 Engine、回环仓库和 PAM 登录，使用相同入口及参数，执行[扩展断言](../../Tests/Server/deployment-alert-live.py)。Core 恢复协调器、操作台账和共享错误码同时变更，构建完整 Linux x64 Server 包 `0.3.0-dev.stateless332`，SHA-256 为 `155854cd8e564d6a02a40391872777bb3e117090b7ac052564a52f4bd6e171d2`。未替换宿主安装。

- 重跑镜像拉取失败和成功的告警补报，两次强停 Core 后仅两条事件，原告警 `4926deed-e354-45f5-bcf5-83f81052c179` 已解除。已上线工作容器 `aa5480e1aa68` 的 PID 为 384，后续每次启动均核对完整 ID、PID 和启动时间。
- 第二个应用在 HTTP 健康检查期间强停 Core。操作 `ca7b0a3c-cb53-450f-957e-888d8c41489e` 选中第 1 版修订 `fbfafae2-bd0e-4014-bbdc-88af847c00a3`。操作台账保存完整候选 ID `3b33b9a392bd565957434d582eae042413fb668b237102a96686f2cd77f252df`，HTTP 回执未返回该内部字段。
- 在 Core 离线时改名原候选，使用相同名称、镜像和全部标签启动替换容器 `9d82804fd89f222149352097f0d87ae276dbc3a21bbcace5979152b1980d222e`。重启后原操作为 `Interrupted`，恢复码为 `application-deployment.candidate_unverified`，两个容器都继续运行。原键重提返回原回执，新部署和定义修改均返回 409。
- 再次强停并移走替换容器的名称，原候选仍在其他名称下运行。重启后回执、台账 inode 和摘要均不变。第三次强停后恢复原名，重启只移除原候选。回执仍为中断，恢复码变为 `application-deployment.orphaned_resources`，定义可修改并读回。替换容器与工作容器运行信息不变，仓库请求保持 10 次，告警和事件未增加。
- 隔离文件及上传包已清理，宿主 Nginx、Squid、Docker、smbd PID 不变。此轮覆盖首次检查之后的替换，未覆盖创建命令到首次检查之间的替换、含机密或外部站点的接回、其他安装模式及图形界面。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux332.log | `0e5883cc75ee4c293ef3bd3b9175866706b92a80c6eeb023d9a04035087223d1` |
| deployment332-build.log | `c8ced5194373a91fcd5a3f7e9729b43f0f8ae5473b2587d5265ebb65391ebb36` |
| deployment332-catalog-update.log | `c5b18a61a7860824c246bdee903fce99e9afc192c0f736058b70f5017781ce63` |
| deployment332-deployment-definition.log | `d7a0122626fd93242268804c192c9fc11515a7036839308e74fd3cf8dcc36026` |
| deployment332-event-alerts.log | `457fad2fed81f32eab28237270bed7bc5d5440d7820b1c2e853a97061389b9b0` |
| deployment332-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment332-live.log | `24fc8b42d1c1473227bd3172b778a81123858cfd24b76d634b2e86520084faf5` |

<a id="deployment-create-333"></a>
### 333 版 · Linux 系统版在创建与首次检查之间替换候选

复用[331 版环境](#deployment-alert-331)及[332 版中断断言](#deployment-candidate-332)。Core 内部 Docker 接口、执行器与应用部署协调器共同变化，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless333`，SHA-256 为 `d4f4a5090f46d1382f330682ed19ede5b8332b4de353d814e98ad4827e934fa9`，未替换宿主安装。[入口](../../Tests/Server/run-container-interruption-linux.sh)参数保持不变，外层 systemd 的 RuntimeMaxSec 调为 330 秒，隔离启动限 300 秒，测试服务限 260 秒。

- [实机用例](../../Tests/Server/deployment-alert-live.py)只为第三个应用所在的隔离 Core 进程指定临时 Docker 命令路径。脚本先调用系统 Docker 创建真实容器，暂缓返回标准输出。用独立 CLI 改名原容器，复制镜像、名称及全部标签创建另一容器，再将原始输出交还 Core。未改写台账或伪造容器 ID。
- 操作 `f4e2b055-56d7-4876-afe8-ed3143b68315` 中断，恢复码为 `application-deployment.candidate_unverified`。原始输出与台账 ID 同为 `bb5351a8bc358f394ea5254814ab7c099f7ed59908eca95a2c8af1dc9a2fa4a7`，替换容器为 `400e30423f3e41ebb9e8c838428036dd377d3958beb58cca6ad977b611e6d86e`。两者均为 `created`，PID 为 0，启动时间为零值。
- 恢复默认 Docker 路径，强停并重新登录后，查询和同键提交返回原回执，新键部署返回 409，两者均未启动。再次强停并恢复原名，启动后只移除原件，替换件未启动。镜像仓库请求保持 12 次，另外两个运行容器的完整 ID、PID、启动时间均不变。失败和恢复事件各一条，原告警已解除。
- 宿主 Nginx、Squid、Docker、smbd PID 未变，隔离文件及上传包已移除。目录更新、部署定义、告警、Compose 操作与 Docker 模块停用回归通过。空输出、短 ID、重复 ID 和混杂输出仅做本地解析断言。未验证命令超时、未落盘时整机断电、带卷或机密的接回、其他安装模式和图形客户端。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux333.log | `1b88b82eae7e02cbca279bfd334bbd6745daf187b94e2dcfa581f34a19f87d54` |
| deployment333-build.log | `94243afe04c9234f6a00139364f503232e43ac5f1a462ca695a29367e591f75c` |
| deployment333-catalog-update.log | `de7c1f7ddbc6101eb5521e07a56d7f567f8912933ccaeae6c908806e761ca8d1` |
| deployment333-deployment-definition.log | `d7a0122626fd93242268804c192c9fc11515a7036839308e74fd3cf8dcc36026` |
| deployment333-event-alerts.log | `044d71e34f1f4ad87712fecbd604964ed968adc45dc51323b533d36c04051ed8` |
| deployment333-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment333-modules.log | `79709036ecf6b0f69f1bc80d392657233babe7d7da2f441ad55d13c6baad7f6c` |
| deployment333-deactivation.log | `a627d490141c29b4c29eda79fc2db111199804d5f1328459ac76d38930b6ab60` |
| deployment333-live.log | `7a48a55dec1fde62fe90a41f2b7256c9ffad32388e17aaf4ac77c856ef73bfa0` |

<a id="deployment-volumes-334"></a>
### 334 版 · Linux 系统版空数据目录接回带卷和无卷应用

生产改动 `22e2af89a` 涉及 Core 的 Docker 检查接口、备份恢复与应用部署运行时，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless334`，SHA-256 为 `23e7cef64a18bb8b7df90c17fa211bb98f485eba6511fcc6a9ab0d32f856e5bd`。Ubuntu 上沿用[333 版环境](#deployment-create-333)，[入口脚本](../../Tests/Server/run-container-interruption-linux.sh)第三个参数为 `--private-deployment-volumes`，执行[带卷恢复断言](../../Tests/Server/deployment-volume-live.py)。两次运行均在私有 systemd、PAM、非 root Core、正式 Helper、独立 Engine 和回环镜像仓库中完成。密钥置于隔离环境的平台数据目录之外。未替换宿主安装。

1. 首轮应用 `f884b5ea-e4ad-4cd8-8626-14ab61a0f895` 通过创建、两次部署、带卷导出、拒绝共享、移开原数据目录、在空目录登录、接回、重启和幂等回查。原容器 PID 606，恢复前后镜像仓库请求数均为 7。
2. 扩展复验应用 `c5acb2af-c090-4321-aab4-628468b5bbe2`，挂载可写 `/state` 和只读 `/assets`。测试进程在两个独立卷内各写一份随机标记，再通过生产接口创建第二版修订。原卷保留。另一个仅创建、未启动的容器引用其中一个卷时，导出和恢复均返回 409。移除该引用后导出密文 5186 字节，SHA-256 为 `677bf859c49c024a09b3b0ba298e59adbdb2ebcbf1f827dfcf0df8e40d09df63`。
3. 强停 Core 并移开完整数据目录，重新登录后原应用返回 404。未确认返回 400，缺密钥、密文受损和共享引用返回 409，无目录项产生。解除共享后原键恢复返回 201，新键覆盖返回 409。再次重启后原键返回 201，保留修订 `4aba7a45-a140-4315-9987-0e649ae56459` 和 `7176ee58-a74c-4016-98bf-9245804a40a4`，操作历史为空。容器 `53d5f515fda893cf277087fe11ae9d0d24d20d7a92fd6a6ce2a9bc0b93e1e724`、PID 609、启动时间、完整挂载信息和文件 inode、内容摘要均保持不变。
4. 经生产接口停止带卷应用并再次导出。另建运行中无卷应用 `da5845f6-6db3-489e-a722-402fcd785d26`。再次移开数据目录，向带卷应用提交无卷应用密文返回 409。分别接回再重启，带卷容器仍停止，挂载和文件不变。无卷容器 `7cb655002b7579655507235745c1f6e5ebd7c14252a1725f35ac3369efd50001` 仍运行，PID 1473，仓库请求保持 9 次。
5. 两次均移除临时文件与上传包，宿主 Nginx、Squid、Docker、smbd PID 未变。卷身份、读写权限、创建时间变化、共享引用、缺失字段及驱动选项另有[本地断言](../../Tests/Server/RelaxKonOS.Server.Tests/DeploymentVolumeRecoveryChecks.cs)。目录更新、部署定义、告警、Compose 和部署进度五组回归均通过。

仅接回原机现存的独占受管命名卷。[描述符格式已更新](../applications/RelaxKonOS.BackupRecovery.Contract.md#接回原容器挂载的命名卷)，旧文件需要重新导出。卷内容需单独备份。未验证卷数据丢失后的恢复、秘密与站点接回、其他安装模式和图形客户端实机操作。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux334.log | `f991138c55cb83776b9d1a46d8cc451e7d4f9aa4b3034c26251b760f969cc540` |
| deployment334-build.log | `6a10e42dcc8fe7ed0ca44d221bbe225f0bf26d5833ae2ff59a6340486522c952` |
| deployment334-catalog-update.log | `1f14cc27308cfb75bf6157821d345d8cab3d8ac7683ee3bbfb83885df38dc498` |
| deployment334-deployment-definition.log | `d7a0122626fd93242268804c192c9fc11515a7036839308e74fd3cf8dcc36026` |
| deployment334-event-alerts.log | `75efaf1632a5dd01490fa49f71c551132dcf32ea21ce3e0be0c87a423aa2c9c9` |
| deployment334-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment334-deployment-progress.log | `0d31f715eec5d2aff4fed971c7d3e9ff6249782a5e59547045b036159d0a76ad` |
| deployment334-modules.log | `1d09b9c886fab169fd1388d6c53be5adc6bd4d0e51a211becef30993a6b5c2c2` |
| deployment334-live.log | `8a806af85a1648f6320e2418a35c50d4a1ca04492dd615c23d9b8b35c2682f61` |
| deployment334-stopped.log | `ea9da1ae1897da5664f8c91b679130da0a3bf9c85afcccbbc20210f235a86cdc` |

<a id="deployment-secrets-335"></a>
### 335 版 · Linux 系统版接回受保护的秘密引用并回滚

生产改动 `fa9cddb99` 涉及 Core 持久化目录登记、Docker 检查接口、应用部署和恢复回执。使用完整 Linux x64 Server 包 `0.3.0-dev.stateless335`，SHA-256 为 `2623fb8e64515b29ebc5b8d41ebce7668940215d14f1241bdd7314d6804c8ca7`。Ubuntu 隔离环境和启动参数沿用[334 版](#deployment-volumes-334)，第三个参数改为 `--private-deployment-secrets`。运行[随机秘密用例](../../Tests/Server/deployment-secret-live.py)，保留独立恢复密钥、服务账户配置目录和独立秘密目录，移开完整的 Core 数据目录。未替换宿主安装。

- 两次部署分别使用第 1 和第 2 版秘密，修订为 `1477b4ca-57bf-4304-9c81-0aebd0cc708c` 和 `f296c41d-5106-470a-a25f-cbd618494c79`。只更新定义到第 3 版，原容器 `5d8dc290b3532d792c2b1ff3e70015279aa39ec24c0fcd807da9ef8d87166dca`、PID 592 和挂载的第 2 版保持不变。
- 重新登录后原目录项返回 404。轮换前的文件、缺少挂载文件、链接替换、内容修改、权限放宽和秘密台账移走均返回 409，没有创建目录项。
- 恢复原材料后接回，重启后同键回查。断言检查两次回执均无秘密值、保留两个修订、历史操作为空、容器和挂载文件未被替换。随后显式回滚至首个修订，检查新容器读取第 1 版、删除退役物化文件、保留原卷。整套用例退出码 0。首轮日志过滤掉了含敏感关键词的通过行，因此该段以脚本断言和退出码为据。
- 宿主 Nginx、Squid、Docker、smbd PID 未变，隔离文件和上传包已清理。另有[本地回归](../../Tests/Server/RelaxKonOS.Server.Tests/DeploymentSecretRecoveryChecks.cs)验证密钥错误、历史版本缺失、挂载权限与环境指针不符。未验证服务账户和密钥一起丢失后的恢复、全部保留状态被整体回退、外部站点接回、图形客户端或其他安装模式。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux335.log | `c5665fa28a9360132288219ef33419ec5b3a4ad661512fad0841403322c6b2c5` |
| deployment335-build.log | `f84b71738187db87a79c4f9a5806ff29c20162a67256c747d3e3d8a82ad3ae44` |
| deployment335-catalog-update.log | `eeb52e66facfe3e412e51697a04cc86617fb7ecb4fb5d98ed157c2ab33c35522` |
| deployment335-deployment-definition.log | `d7a0122626fd93242268804c192c9fc11515a7036839308e74fd3cf8dcc36026` |
| deployment335-event-alerts.log | `c942be7f3f99656c562e20283069ae1ccde15eadaec293155dcd4a0cdaf1d297` |
| deployment335-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment335-deployment-progress.log | `c387b1e0e87a9fcae44f0283cd99c19fca0e0926cb5dd18269d159f2e7e95ca8` |
| deployment335-modules.log | `a4a4e172ad99d0ced261f11d8ae5fb945ca8da0d5c216fe7a2ec5d2a22f65423` |
| deployment335-live.log | `fb75152ef0ca76b18b73382e89515baa0c1e010e55f4c41f4c64088b08d45ed7` |

<a id="deployment-handoff-336"></a>
### 336 版 · Linux 系统版恢复后交接控制权和读取秘密

服务端读取路径和客户端修复见 `c801022eb`。Core 中的部署管理器、HTTP 授权检查共同变更，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless336`，SHA-256 为 `82d61a0bccfa2c2dc7d0d88250f6cc1e2f75b64204f814a1d25c9474f995e5ab`。沿用[335 版](#deployment-secrets-335)的私有 Ubuntu 系统和启动参数，在[恢复用例](../../Tests/Server/deployment-secret-live.py)中增加两个设备身份的 PAM 登录。两次登录由同一台隔离机上的 HTTP 测试驱动完成。

- 真实应用 `a1daf0e5-8750-4785-9231-35b75018e80e`。修订 `efe3afc4-9872-4fa4-b375-84db34aa563e` 引用第 1 版，活动修订 `23531507-21f5-45d8-ac36-9089d422c413` 挂载第 2 版，待发布定义引用第 3 版。重跑 335 版拒绝场景，在空数据目录恢复并重启。首次及重试回执均不含秘密值。容器 `9869de6ef9c9b6440eb68e8779f4030e7e5db8425b24fd1a69d23b0cb419b1d3`、PID 588、启动时间和物化文件 inode 均未变化。
- 首个控制端读取列表、应用快照和修订，核对当前及历史版本的实际值。第二个设备登录后，以原令牌重读三条路径，保留名称、秘密标志及版本，响应中均无三个测试秘密的正文。原会话导出、按原幂等键恢复和停止操作均返回 403。新控制端读回各版对应值。三条路径均检查禁止缓存。仓库请求仍为 7 次。
- 新控制端显式回滚，容器变为 `2ebf7ace307d9c10e4d686c7c662ab2553cd476cce5a12510d9a4c9a51720983`，挂载秘密第 1 版，沿用原受管卷，退役的物化文件已移除。私有环境和上传包清理通过，宿主 Nginx、Squid、Docker、smbd PID 未变。
- 目录更新、部署定义、告警、Compose、部署进度五组回归及模块和桌面项目构建通过。Android 部署协议、HTTP、编辑和恢复相关单元测试共 37 项通过。未覆盖实体客户端接管、原设备已显示或保存在内存中的内容清除、请求已发出后中途撤权及其他安装模式。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux336.log | `26d793e9fe154b7acba5cd40f17a456e8ce8b28ea0bf10de94d1678dd1f5670e` |
| deployment336-build.log | `65ad65de2d8ddee23187164fad8ca3259470654903d7f322bfdb1f404ca49f38` |
| deployment336-catalog-update.log | `8eb148c93aaf08de358297606350d26e486e045af7edf17799f29b5b7aadce5f` |
| deployment336-deployment-definition.log | `5a70c1a06a2d86cd5a496b5038ff68c3462104e8977a8947e144b997596ee0db` |
| deployment336-event-alerts.log | `6bce0eff22b33dc66367cd602a43a0a5187b8fca394f93e8422b0bcdff7710b4` |
| deployment336-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment336-deployment-progress.log | `ef073300d290149666bfefb22813837420f9f7555984578f6fad1773813d92e0` |
| deployment336-modules.log | `038677350b86b7b575ee49b75ec160ce84eaf9541d34f52ef91fa01dc2b21d23` |
| deployment336-desktop.log | `0a7788150ac3de8cc7ce2a1c2a4527806b5e2d124c338a63d4091cca26b28229` |
| deployment336-android.log | `827eb653f8d4350bf1c817570a28a4cacd58384772c8278f9355b3ddbe02343a` |
| deployment336-live.log | `3d5c20274263187b7ece4be1d65dd46821c43dc2d5a2bb19f3a37049464a6ec5` |

<a id="deployment-purge-336"></a>
### 336 版 · Linux 系统版停用部署模块后保留秘密目录

复用[336 版包和隔离环境](#deployment-handoff-336)。[实机入口](../../Tests/Server/run-container-interruption-linux.sh)使用 `--private-deployment-secrets`。[清空断言](../../Tests/Server/deployment-secret-live.py)在前述恢复用例之前执行。只调用 `check-data-purge` 预检，没有执行卸载和数据销毁。

将 `ApplicationDeployments:SecretDirectory` 设为隔离平台数据树中的独立目录。用生产接口保存带随机秘密的应用，停服并移出默认部署目录。改用外部秘密目录，停用部署模块并重启，应用列表返回 404。再次停服后，确认 SQLite 的 `application_deployment_roots` 仍记录旧相对路径。旧目录中仅有 `secrets.json`，未包含测试秘密明文。

| 停服期间的旧目录 | 预检退出码 |
| --- | --- |
| 原目录保留台账 | 66 |
| 移至平台数据树外 | 0 |
| 在原位置建链接，指向移走的目录 | 66 |
| 移除链接并放回原目录 | 66 |
| 再次移至平台数据树外 | 0 |

预检前后台账 inode 和逐字节内容一致。重新启用模块后，应用 `abed2c2c-7ff6-4092-89f2-b2fbc0225457` 的空数据目录接回、秘密引用、控制权交接和真实回滚再次通过。宿主服务 PID 不变，已清理临时文件和上传包。本地 `--host-storage-only` 与 `--purge-ledger-cli-only` 回归通过。此次未执行 Windows、Linux 个人版或完整安装器清空重装。

| 本地记录 | SHA-256 |
| --- | --- |
| deployment336-purge.log | `d0b51df91feb6b0c7ccad6569a579d7b2f5629415f35bbcee298039cfc2ef950` |
| deployment336-host-storage.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| deployment336-purge-ledger-cli.log | `46815c55f73c67673010d378517d66b9f7594ff80f5af472cb1669274fffbb4f` |

<a id="deployment-site-338"></a>
### 337 至 338 版 · Linux 系统版接回已有 Nginx 站点

生产变更见 `1817d427e`。涉及 Core 备份服务、部署目录、Docker 引擎接口和 Nginx 管理器，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless338`，SHA-256 为 `a06ef6bde63f03496251eafe85a2db264d59c0c88084bb0b7e812bd3bba5d10e`。在 Ubuntu 运行[私有启动脚本](../../Tests/Server/run-container-interruption-linux.sh)，第三个参数为 `--private-deployment-sites`。[验收脚本](../../Tests/Server/deployment-site-live.py)在 systemd-nspawn 的独立文件系统和网络中准备已集成的发行版 Nginx、登记文件和现有路由，启动独立 Docker Engine、真实 Helper 和系统版 Core，通过 PAM 登录调用生产 HTTP 接口。使用私有回环镜像仓库，未使用宿主 Docker 套接字。

- 337 版首次部署未在 75 秒内完成，未取得接回结果。338 版首次打包测试镜像时遇到隔离系统中失效的 Python 链接。测试镜像改为携带顶层标准库普通文件并跳过链接。下列结果来自 338 版第二次运行。两次失败的环境均已清理。
- 先访问原路由 `/prior/`，再创建应用 `31214d54-12b0-4f08-886b-8f60fc99f449`，通过部署操作将站点 `probe.test:18080` 的根路由绑定到 `127.0.0.1:18081`。当前修订 `1dda15d1-9acf-45c7-a7b7-d694c4b08371`，容器 `a55b37a7baf18a4615dac769ac6e0ee7caf766e8e4a7f5e55a311c6594e15b70`，容器端口 8080。独立密文 SHA-256 为 `e2ce61fecdc15fffd167e65c09f229814e12628cc9195503746420cea5541810`，未发现测试域名和应用名明文。
- 强停 Core，移开整个数据目录并创建空目录。停服时和重新登录后核对两条路由。另一个应用定义占用同一站点时接回返回 409，原应用仍为 404。再次用空数据目录启动，依次改动 `sites.json` 的实例 ID、`probe.conf` 上游及 `control.conf` 的注释。每次均返回 409，目录没有新增原应用，磁盘改动未被覆盖，两个 HTTP 请求仍分别得到 200 和预期正文。测试逐次还原文件后重试。
- 原键接回返回 201，新键重复接回返回 409。重启后同键仍返回 201，详情保留当前修订和站点，操作历史为空。第二个设备身份经 PAM 登录后，两会话均读到原容器和站点。旧会话导出和重放均返回 403，新控制端分别返回 200 和 201。
- 核对 Nginx 主进程 94、工作进程 333、容器 PID 295 和启动时间，恢复前后均相同。镜像仓库请求保持 5 次。核对配置树文件内容、inode 和修改时间，未发现接回引起的变化。私有环境及上传包已移除，宿主 Nginx、Squid、Docker 和 smbd PID 保持不变。
- 目录更新、Nginx 原生配置、部署定义、告警、Compose 和部署进度六组回归通过，Server 测试和模块测试项目构建通过。此轮覆盖原机现有 HTTP 站点与运行中容器，未验证停机站点、TLS、受管 Nginx、整机重启、Windows 或图形客户端接回。两个会话由同一台隔离机的 HTTP 测试驱动建立。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux337.log | `5124ee0a91d3bf0a3d91a96fb4efb924c23372667f2c2b6727fcaa3f25a8d089` |
| deployment337-live.log | `4e9a5a0405e318c18c52136c8a52784aa52e8c4e9cade13d6c300ee40c61c625` |
| build-linux338.log | `6604d97a20dfc5da727a78e116ae9114de1814b1fb2047eda19865263daff040` |
| deployment338-build.log | `64b1049a4a28a1d7804b83f28aa01567534d7b28d341918f5979e25b95016ffa` |
| deployment338-catalog-update.log | `db36beadf8901d115ecc805577a2d6c2ab98c7275a03678715b65ac6934bd894` |
| deployment338-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment338-deployment-definition.log | `5a70c1a06a2d86cd5a496b5038ff68c3462104e8977a8947e144b997596ee0db` |
| deployment338-event-alerts.log | `78f106013291b3eb5972fa63249944c6cd2ad12b959a764adb23de6f3be2a2a8` |
| deployment338-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment338-deployment-progress.log | `a359a9b7c53962ebcfb820ed5f6965f319c9aee4a42e6596a8478d54b50d38c4` |
| deployment338-modules.log | `c4c664e976e411e2859a4a4c88ea35f2c43bc6a2f33bdfebf0b2d6e26fbf9230` |
| deployment338-live.log | `6da495bf9be5953a1999f05468a421eaef0e95a1fe10176c01a7e39ffca6112e` |
| deployment338-live2.log | `c82384a03b422b2abf9c0206c6ec6c9b32d7f88e95cbf650ea5249a51ea0768c` |

<a id="deployment-mounts-338"></a>
### 338 版 · Linux 系统版无站点部署复验

使用[同一完整包](#deployment-site-338)验证 Docker 端口核对引入后无站点应用的恢复。用 `--private-deployment-volumes` 和 `--private-deployment-secrets` 分别启动独立系统，复跑[命名卷](#deployment-volumes-334)、[秘密引用](#deployment-secrets-335)、[控制权交接](#deployment-handoff-336)和[离线清空检查](#deployment-purge-336)。

- 应用 `adb3ba5e-09b7-4ad3-a42e-01498a3028df` 的两个受管卷在重新部署后仍由原应用使用。独立密文 SHA-256 为 `5f161e4e9016e60df0ce5c683f7f0c2e8243eba153f73986a288e7536e2febb2`。停机容器共享挂载时导出及接回被拒绝。移除测试共享者后两版修订均恢复，重启同键回放成功，PID 602、文件和挂载未变。明确执行停机后再次接回，应用仍停机。同期接回的无卷应用 `1725407e-702b-43da-93a3-9257867af856` 保持 PID 1461。
- 应用 `9c477131-a310-4adf-9e0e-3239fe065871` 挂载秘密第 2 版，待部署定义引用第 3 版。轮换前密文、物化文件缺失、链接、内容变化、权限放宽和台账缺失均拒绝接回。恢复与重放均隐藏秘密，进程 PID 716 和物化文件不变。控制权交接后，旧会话读取时秘密值隐藏，导出、恢复和停服均拒绝。新会话核对三版，明确回滚至第 1 版，容器变为 `5ba2b04fce7a79caf379e672609bc031161ab873f986159544edf3b0fee07d86`，继续挂载原卷。
- 停用模块后离线清空检查依次返回 `66/0/66/66/0`，保留台账字节不变，拒绝链接。两个环境和上传包均已清理，宿主 Nginx、Squid、Docker 和 smbd PID 未变。此轮未将秘密、命名卷和站点放到同一应用中测试。

| 本地记录 | SHA-256 |
| --- | --- |
| deployment338-mounts.log | `c254e9bddda6f40e28780c647a29917e491405aad7b4bc39a5d2f790da1b722d` |

<a id="deployment-control-339"></a>
### 339 版 · Linux 系统版在部署请求执行期间交接控制权

请求身份修复见 `b6708f553`，控制权复核见 `c5d34c256`。修改了 Core 中的部署和备份 HTTP 入口、写入队列及 Nginx 站点检查，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless339`，SHA-256 为 `7e422cc5be3ccec9f79b20be979c8a1c74a5bf3121c6eb98046ff1ab63d0aea4`。复用[338 版隔离方式](#deployment-site-338)和 `--private-deployment-sites`。[实机用例](../../Tests/Server/deployment-site-live.py)只在私有系统中暂停本次测试的 dockerd，等服务账户启动实际的 Docker 容器列表查询，再以同一 PAM 账号和新设备身份登录，核对两条路由仍能访问并解除暂停。登录来自同一台隔离机上的不同 HTTP 会话。

- 应用 `b5d6d284-6057-429b-a5fa-7ef389cbe6d6`、修订 `8a2a97c3-ce5a-4ad9-999a-cb9d89dc6bd6`，容器 `62814e9b23109fe3d84c9ebf768f8c9ad4e8c1388c1e076abc47d5ad00f69a1a`。同时保留已集成的 Nginx 站点、可写命名卷和只读秘密挂载。导出检查期间交接，原请求返回 403，新控制端导出的密文 SHA-256 为 `592685d0b3181e1f0fdf9382f6a47f8394be0e0bfa61ec3cadb3bc98415dc92e`。
- 更换为空数据目录。复跑占用和配置漂移四组拒绝，再在恢复查询期间交接。原请求返回 403，应用查询为 404，没有写入定义回执文件。新控制端按原键恢复返回 201。重启回放一致。再次交接，两会话均可读站点，仅新控制端能读秘密值、导出和回放。
- 创建另一应用时，目录已提交，正在等待 Docker 观察。此时交接，旧请求返回 403。新控制端同键重试得到原应用 `32f2ae38-6a15-48fc-83e9-7521d422b69b`。更新定义时改请求或应用 ID 均返回 409。创建两份真实定义备份，恢复第一份得到停机副本 `93cdafe9-642b-491a-bd0d-c04f00860023`。同键更换备份 ID 或应用名均返回 409。两条路径原请求都可回放。
- 复核 HTTP 正文，Nginx 主进程 94、工作进程 349 和后端 PID 311 未变，仓库请求保持 5 次。配置、挂载、卷标记和秘密文件身份未变。隔离系统及上传包已清理，宿主 Nginx、Squid、Docker 和 smbd PID 未变。
- 本地 HTTP 测试先复现同键异请求错误回放，修复后通过。另用受控观察延迟验证排队创建在失去控制权后未落库，已完成的创建回执禁止缓存。六组回归和测试项目构建通过。未覆盖实体移动端交接、跨主机接回和已提交后进程崩溃。

| 本地记录 | SHA-256 |
| --- | --- |
| deployment339-before.log | `c0aaf8c9da54576c80b37b8cfbc941eed5002d170d3fc0ad03b4451877855839` |
| deployment339-identity.log | `03d5c4aedcc264b7031ce4306003171bebd99073f5c40ec85c3b5623edda8616` |
| build-linux339.log | `c2f399896a3ab074fb7265a239e6d2dd3af9801b985295a6498a680082a3f1a9` |
| deployment339-build.log | `ff480b413dcff418194944c64ebf27d0945e1f60dbbc54abd5aff9d9b0d8ffb6` |
| deployment339-catalog-update.log | `dd05d735058f5a764a7f934ab45d52184c29f38269bc99c599a49c0a84ef3dad` |
| deployment339-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment339-deployment-definition.log | `feb395c65798f032c0b4b697627956b1f901771cc0e6d8a3da209987251b2b9c` |
| deployment339-event-alerts.log | `e05f31ff3c5343a919a60487dfb7406d3ef684f249efc0410d3b7eb37b650abc` |
| deployment339-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment339-deployment-progress.log | `89ed6153d9c8d4fcceb65514cc4967da4c5649ada5e840110da14ae6a8e96b1c` |
| deployment339-modules.log | `b7ebfcf90a55cbbfb7d030a98c54d85730ae43878c11946f10e0e6fbd7519899` |
| deployment339-live.log | `b479de0ccdf1b565fea94ad950abd3cb04bec3876a22e2600a83b3cc88ed1c30` |

<a id="deployment-disconnect-340"></a>
### 340 版 · Linux 系统版创建和更新提交后断开 HTTP 连接

生产修复见 `caca8017c`。变更涉及 Core 内应用部署管理器的提交和运行状态观察，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless340`，SHA-256 为 `dc8a2fbd4eee64d83e362a8503a08f05f285c5b437bcec7dad37838d3b0f1d46`。按[339 版](#deployment-control-339)复跑组合接回和控制权交接，再由[同一脚本](../../Tests/Server/deployment-site-live.py)在真实 Docker 查询期间关闭客户端连接。此轮仍采用私有 systemd-nspawn、PAM、系统版 Core 和 Helper。

- 本地通过取消读取任务复现创建后秘密被删除，修复后验证取消时保留已提交的版本和回执。真实 Docker CLI 还可能将取消作为读取失败返回，本轮只对修复版进行了实机断连。六组本地回归与两个测试项目构建通过。
- 创建、更新应用 `aff370e9-7167-4f96-a12a-be2758127cfb` 时，在已观察到服务账户发起容器列表查询后分别断开连接。保持私有 Docker 守护进程暂停，核对每个请求均只新增一条脱敏回执，实际状态为 `Unknown`，回执和秘密台账均无测试值明文。恢复守护进程后分别强停并重启 Core，用原键重试。两次均核对原应用 ID、更新时间、秘密版本及其值，分别为第 1 版和第 2 版。应用列表中各次均只有一个对应名称的应用，重放未新增回执。
- 无效端口和同名创建分别返回 400 和 409，秘密台账内容保持不变。同期运行的站点应用 `d2e94a85-39fb-4c0b-bd40-eb8c056fd732` 复验通过，Nginx 主进程 94、工作进程 351、后端进程 313 保持不变，镜像仓库请求保持 5 次。清理完成，宿主 Nginx、Squid、Docker 和 smbd PID 未变。
- 此次强停发生在回执已写入之后。目录提交到回执持久化之间的进程中断、整机断电和其他安装模式尚未验证。

| 本地记录 | SHA-256 |
| --- | --- |
| deployment340-before.log | `4a26ceef2f654dc77eb503aaff22eaed2d3ba18432d4bc7fc602c58b7a329c17` |
| build-linux340.log | `c0233d0e00675c81971f6d834cb7a7ef34dff05ca7414eafe1056795ac549dda` |
| deployment340-build.log | `bc6f692edae02a45c30ea4ee11c3f18e3b3ea28542ac2d1efa444ce74009ecf3` |
| deployment340-catalog-update.log | `bc592c438085cd1355f730b366b03876a8e431788ed3df0412901497f1e2f474` |
| deployment340-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment340-deployment-definition.log | `4577aec2fba59cadd5bb1c5c13aedd604cb3bcb7f67bd87bae3a3f29f0ddeb6e` |
| deployment340-event-alerts.log | `6f02cc787c98eb28ce5567ad601efe563479e4d2cfcfbd75019264ab9b3b5ae6` |
| deployment340-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment340-deployment-progress.log | `eec15d22ddb762685f00521f8cf614b81b4e082dc7659bca372dff24fcd28e36` |
| deployment340-modules.log | `400bd80524b6f85c530ea9cbaac3a462335bb67f32bb3c6db0e16c81fd53c2e1` |
| deployment340-live.log | `eff087f7c8ea606f816941818777780575ba3b48e58e05575d562d2993bee8b1` |

<a id="deployment-atomic-341"></a>
### 341 版 · Linux 系统版在目录提交后、Docker 查询返回前强停 Core

实现与脚本见 `3e908277e`。变更覆盖 Core 内的应用目录、部署与备份入口、回执和操作调度，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless341`，SHA-256 为 `5cf256eb6a14468c2f5e80895334faaeb6e940954b7a2269ffad4b9c7e64ae04`。在[340 版隔离环境](#deployment-disconnect-340)继续使用 `--private-deployment-sites`。[实机用例](../../Tests/Server/deployment-site-live.py)在暂停私有 dockerd 后等服务账号启动容器查询，直接检查同一份 `catalog.json` 内的应用和回执。确认 HTTP 尚未返回后向测试 Core 发送 SIGKILL，核对退出码、请求断开及磁盘内容不变，再恢复 dockerd、重启 Core 并经 PAM 登录。

| 中断请求 | 重新登录后验证 |
| --- | --- |
| 普通定义备份恢复 | 原键取回停机副本 `ee6dcad8-ef77-4a92-ab67-7d70be7beca3`。更换备份或名称均返回 409 |
| 带秘密的定义创建 | 原键取回应用 `d114c114-aae7-4e06-9cce-e7afab9b2f70`，秘密为第 1 版 |
| 同一应用更新 | 保留同一应用 ID 和已提交的更新时间，秘密为第 2 版 |

三次均在重启前后核对只有一条新增回执、对应名称只有一个应用。回执状态为 `Unknown`，秘密值为空。重放保留原 ID 和更新时间，控制端读取的版本和值一致。另复跑断连、交接、站点和组合挂载用例。站点应用 `54577135-34d9-4b1d-ae23-4c2309be1b35` 的 Nginx 主进程 95、工作进程 350、容器 PID 312 和原流量均保留，镜像仓库请求保持 5 次。隔离系统和上传包已清理，宿主 Nginx、Squid、Docker、smbd PID 未变。

本地六组回归及两个测试项目构建通过。用真实目录文件副本模拟模板安装操作已登记、安装回执尚未补齐的情况，确认仅能找回原操作，未二次派发。还验证了六次轮换后回执引用的秘密版本保留，以及重复键、含秘密正文或缺少回执集合时拒绝加载。

[新目录要求](../applications/RelaxKonOS.ApplicationDeployment.Design.md#341-版目录格式)适用于所有安装模式。旧目录不能直接加载。本轮没有验证模板安装时实机断电、在秘密先写入而目录未提交时强停、其他系统或图形客户端。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux341.log | `643bfc7ecfd088729a86f7243e1d1d2f2ae1b4eb9d685c39eb7dffa6fc4cea69` |
| deployment341-build.log | `bba5183c6f75365429997e24f9364c995e268d1a5ce41145b6b9d3c02ea6c113` |
| deployment341-catalog-update.log | `1500b87f91b1a81dfc9c64050d0bae94d33d49d0de7063e6d2e9700ae35ff7bb` |
| deployment341-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment341-deployment-definition.log | `41007cc440e9ef6f82c74f81e1c66be2331039cb0400d7f6040ca7c1b620e2e2` |
| deployment341-event-alerts.log | `ccfb9a44a2645486e2a9c312c2476d779b786c3f75cfca4bc23f54c67b15ef10` |
| deployment341-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment341-deployment-progress.log | `269028b68d9c1d0060d9d975ac7cd9c53d3935cbbc8790a331937061e148b924` |
| deployment341-modules.log | `fc36a9173a742371c2718432b9fb93b86b68733555d7d9b12ce804e5d21d971a` |
| deployment341-live.log | `93927053aff4e1de9a69c6759e688f17a09655af9941fb9c5b05e9323de3e5a2` |

<a id="deployment-publication-342"></a>
### 342 版 · Linux 系统版在整批秘密写入后、替换台账前强停 Core

[批量提交机制](../applications/RelaxKonOS.ApplicationDeployment.Design.md#342-版秘密批量提交)与回归用例见 `a0b016836`。变更涉及 Core 的部署目录、定义入口和秘密存储，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless342`，SHA-256 为 `6be38ee65eb3df2e18fadb76319ee4a324d7abcad4703f2138527e016f5489e2`。沿用 [340 版隔离环境](#deployment-disconnect-340)和 `--private-deployment-sites`。首次执行通过提交前强停，在第二次注册目录监听时失败，未发送更新。改为只监听暂存文件所在目录，重新运行两项。

[实机脚本](../../Tests/Server/deployment-site-live.py)见 `220ec0591`。脚本通过 inotify 观察文件事件，使用 pidfd 暂停测试 Core。两次都在 HTTP 尚未返回、活动台账逐字节未变、暂存文件已存在时检查目录标记及回执数，核对本次 24 个随机值均未出现在目录和暂存密文。随后强停该进程，检查退出码为 −9、连接断开且文件未变。重启并通过 PAM 登录后，先核对文件，再用原键重试。

| 请求 | 强停时 | 重启与重试 |
| --- | --- | --- |
| 创建 | 目录除待处理标记外与原件相同，无新回执 | 暂存文件已撤销，旧台账逐字节不变，应用不存在。重试只创建一个应用 `56e3e35d-e8d6-4fc9-92bf-dc02ee4a76a9`，24 项全部为第 1 版 |
| 更新 | 上述应用已有新定义和一条新回执，回执只含第 2 版引用 | 暂存密文已完整替换活动台账。重试返回原 ID 和原更新时间，24 项全部为第 2 版，未再次写入密文 |

两次均逐项核对名称、值和版本，最终各新增一条回执，无遗留标记或暂存文件。复跑提交后断连、控制端交接、目录提交后强停和带卷站点接回。应用 `edccf030-9a2c-4d1f-ba27-a332b646b71b` 的 Nginx 主进程 94、工作进程 344、容器 PID 309、原卷和只读挂载保持不变。`/` 与 `/prior/` 返回原内容，仓库请求保持 5 次。

同包复验 `--private-deployment-volumes`。应用 `a3b0a818-7071-480c-b5ac-799fa4b92664` 在空目录接回两个修订和原来两个卷，容器 PID 595、文件与挂载均保持不变。错误目标、缺少确认、缺密钥、损坏的密文以及已停止容器占用卷时拒绝接回。停止的应用保持停止，运行中的无卷应用接回后 PID 1452 未变。

`--private-deployment-secrets` 核对应用 `ddfcb040-7c88-408c-89e2-d06cc34c7d88` 的第 3 版定义、第 2 版挂载及两个历史修订。原控制端三种查询均脱敏，导出、接回和停止返回 403。新控制端逐一读回三个版本，真实回滚至第 1 版后沿用原卷。旧描述符、文件缺失、链接、内容或权限变化、缺少台账均被拒绝。切换秘密路径、停用模块后，旧目录原位、移出、链接、复原、再移出时停服预检依次返回 `66/0/66/66/0`，台账身份及内容不变。三组实测的隔离目录和上传包均已清理。宿主 Nginx、Squid、Docker、smbd PID 未变。

本地六组回归通过，Server 和模块测试项目均构建成功。另验含两项秘密的更新在端口校验失败时不落盘，错误密钥、目录内容或密文摘要不符时保留现场并拒绝访问，重复恢复不再改变版本。覆盖范围限于进程强停。未验证写入中途掉电、跨挂载重建、删除应用中断、Windows 和个人版实机或图形端组合恢复。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux342.log | `d7cfd2bae7571a4fa9f489a51262dd1d830cabe4f8f6b8eafce3157c43bfb345` |
| deployment342-build.log | `bb30861d4738d58adc441b2c69b5a831a6b6b28f77762d506038fa201597c2ec` |
| deployment342-catalog-update.log | `661c30718ca7729e882e1c6ac22e8f711a4fcd63cd21e52c313e163cfe2abc65` |
| deployment342-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment342-deployment-definition.log | `41007cc440e9ef6f82c74f81e1c66be2331039cb0400d7f6040ca7c1b620e2e2` |
| deployment342-event-alerts.log | `d5e7d47997e231f55b17b5082b97594e006f4a7e667532ca347b9aa7f0b4b18d` |
| deployment342-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment342-deployment-progress.log | `27d87e4bb0a0e86ff8324503e7681684e8f0725c07102ed6039849bdf6f1e637` |
| deployment342-modules.log | `b7fed167b8cf8c191bbcd17f1b3279b43a4a6b26acbb683fa90aa79325e3028b` |
| deployment342-live.log | `4636d873ec9b5879502f85798865f8d160f5c677e9ab45de289aa3968839d99a` |
| deployment342-live2.log | `6208c8bd0edcc195ae227c99742db47a81e427cbea0dbdb7ed95359ccd0c9d70` |
| deployment342-mounts.log | `5debaa8100ab0fb2c7bb70f779ae98142e582855e7a0f8984304bf0a8b243949` |

<a id="deployment-removal-343"></a>
### 343 版 · Linux 系统版普通应用删除前后强停

[普通应用删除](../applications/RelaxKonOS.ApplicationDeployment.Design.md#343-版普通应用删除)见 `7de07551d`。修改了 Core 的部署目录、秘密、操作协调与 HTTP 准入，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless343`，SHA-256 为 `e86507e14948ba0fe5b498876fc7d0246a156acdeecc09bacf66f088245232ab`。在 [342 版隔离环境](#deployment-publication-342)继续运行 `--private-deployment-sites`。复用同一个私有 Docker Engine 和本地镜像仓库，保留已接回的站点应用，另部署带秘密和命名卷的工作负载。[实机脚本](../../Tests/Server/deployment-site-live.py)暂停测试 Core 后确认已收到删除操作 ID，先核对目录决定、未完成的操作、完整暂存文件和旧台账，再强停、重启并重新登录。

脚本见 `41416fb7f`。工作负载 `72d0c165-a4b9-4303-87ea-616c50627c96` 的秘密目录中加入未声明的文件时，删除以 `resource_conflict` 失败。容器 PID、文件及加密台账均未变。撤回测试文件后按下表执行。

| 强停时机 | 原删除操作 ID | 重启核对 |
| --- | --- | --- |
| 已删除容器并清理只读文件，目录尚未提交 | `b8243afd-0052-4cb8-892c-fe4ec2ab396c` | 操作中断。目录仍保留定义与一个历史修订，两处秘密均可读，台账逐字节不变 |
| 用新键再次删除，已提交目录但密文尚未替换 | `5bf943a2-e65b-4769-a3db-4a4463de585f` | 原操作补记成功，应用和修订移除，其他应用的密文条目逐条不变。查询应用和新键删除均返回 404 |

两次原键重试都返回对应终态，增加删卷选择均返回 409，操作数没有再次增加。目录无未结标记、删除证明和暂存文件。卷内标记文件的 inode 与内容未变。原站点应用 `597f7a41-8f7e-4b45-8462-7ffedbdef8c1` 的 Nginx 主进程 95、工作进程 355、容器 PID 317、两个挂载及两条路由均保留。私有测试系统和上传文件已清理，宿主 Nginx、Squid、Docker、smbd 的 PID 未变。

本地 Server 与模块测试项目构建成功，部署目录、原生 Nginx、定义、事件、Stack、进度及模块边界七组通过。分别用损坏的删除证明、错误密钥和正确的密钥重开同一份目录。前两次保留未结操作，最后一次补记成功。终态已写入但证明尚未清除时再次启动，只清除对应证明。另覆盖修改挂载文件、定义变化、其他操作者重放、模板实例保留式卸载、网站发布回执在应用移除后仍可查询。

本轮未执行显式删除卷、主机断电、删除带站点应用、Windows 或个人版测试。目录提交前已删除的实际容器没有自动重建。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux343.log | `652874f9ccee30d6afe2863321c7094934ce7de2759dc636c431b1d2bb3affdb` |
| deployment343-build.log | `c3586c478dd6c4cd6ab0482e6e426580a7c4ccffa190feca9cb4601db819784f` |
| deployment343-catalog-update.log | `a4533ec4007b26d0197b62c7ad81630465301d707af2a644b522c774663e284c` |
| deployment343-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment343-deployment-definition.log | `41007cc440e9ef6f82c74f81e1c66be2331039cb0400d7f6040ca7c1b620e2e2` |
| deployment343-event-alerts.log | `f218ab6da34aa0194d1091ae13265b8c0fb1bab5d578bfc996390e5ccde04d59` |
| deployment343-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment343-deployment-progress.log | `56fe2abe66c80e835e7c4dadb92bf47693d6b658ef2ae449eb9d36e6b06ffe09` |
| deployment343-module-boundary-milestones.log | `a4019d9b35aefb78af62678e11ccc862e5da0d0495d83800d340f85b9df7f0c9` |
| deployment343-modules.log | `954a69e26261b6a611ef92ba2776242fc640cc552e8b3ab26db28ca28bdb8c7b` |
| deployment343-live.log | `6659c83379e11886064458a4e4c97d4df99913fbd7b9d31c34f3a453b54c8181` |

<a id="deployment-site-removal-344"></a>
### 344 版 · Linux 系统版删除带 Nginx 站点的应用

[站点解绑机制](../applications/RelaxKonOS.ApplicationDeployment.Design.md#344-版站点解绑)见 `c01dc6774`。变更涉及 Core 应用目录、网站发布、Nginx 写入和部署描述符，需要完整 Linux x64 Server 包 `0.3.0-dev.stateless344`，SHA-256 为 `cdc808d1fe1ccd0084ad28218a0faeaf4fa7f1adb6d91c545fc38edb20220bbe`。在 [343 版隔离环境](#deployment-removal-343)运行[站点脚本](../../Tests/Server/deployment-site-live.py)，使用私有 Docker、Nginx、Helper 和 PAM 登录。脚本提交为 `697c5eb8a`。

专项 `--private-deployment-detach` 部署站点应用 `ed1cfa32-1700-42f0-a430-054faeffb5ed`，接回原容器和两个挂载。Nginx 主进程 96、工作进程 345，后端容器 PID 310。

| 操作 | 核对结果 |
| --- | --- |
| 在另一份空目录创建同站点 ID、同端口的未发布草稿，再删除草稿 | 草稿 `04154a75-21b3-4949-8dcb-1d154802efca` 被删除。原站点文件、进程、流量和两个挂载未变 |
| 改动配置上游、只修改登记版本、给独立 include 文件加入无效指令 | 前两次返回 `drift_unowned_resource`，第三次返回 `activation_failed`。容器保持运行，卷、秘密、站点文件与原流量未变 |
| 将草稿改为 `pending` 和 18089，再请求删除 | 实际解绑的是站点 `probe` 的 18081 端口。登记文件版本与目录预记版本相同，原容器仍运行、操作未结时强停 Core。重启后原键查回中断的操作 `e0ad0269-00e1-4396-992a-518b7c323792` |
| 保持已解绑内容，改动登记版本 | 删除被拒，保留容器与秘密。原位恢复版本后新操作 `29cebcd8-e07e-4f49-b2e7-2e75ee3d4c46` 成功，原键查回同一回执。Nginx 工作进程 1575 保持不变，根路径返回 404，`/prior/` 仍返回 200。原卷保留，目标容器及挂载秘密已移除 |
| 单独部署应用 `a6273f59-3bd9-4e2b-8dc4-2f4c1277920d` 并撤下唯一根路由 | HTTP 依次返回 404、200、404。站点仍在，域名和监听端口不变，配置恢复原有内容。相邻站点保持不变 |

综合 `--private-deployment-sites` 首次运行在第二次注册 inotify 监听时返回 ENOSPC，改为共用一个监听。第二次运行在提交决定已记录时没有观察到暂存文件，未满足替换前强停的断言。两次均未执行到最后的站点删除。第三次运行在注册唯一的监听时仍收到 ENOSPC。第四次直接观察目录文件的原子替换和暂存密文的写入状态，保留强停后对操作结果、回执、活动文件与暂存文件的断言，综合复验通过。

- 初始受保护文件为 1,453,942 字节。对应用 `6ebe42c3-daae-4cc2-bce1-656e384eb818` 的两批各 24 个字段，决策前强停后丢弃暂存批次，决策后强停后提升已提交批次，分别核对原键重试得到第 1 和第 2 版。导出、恢复期间转移控制权和断连后重试也通过。
- 普通应用删除的中断操作 `6896da2e-a8f5-470e-a74e-8efc002a98d0` 和已提交操作 `19716df4-fa27-4217-bf72-c8ec4b7cac41` 均按原键重放，保留卷与其他应用的受保护条目。原站点应用 `a13cc6d6-60c1-414a-acee-15337e0d7338` 仍在提供流量。
- 对该站点重复三项失败保护，解绑后强停，查回中断操作 `d50f4839-b073-4d35-b0ec-4ef80c17a1c4`。拒绝解绑后的版本漂移，恢复登记版本后操作 `6b8a09da-8b7b-4c35-b210-dbc6ae14ee33` 完成。Nginx 工作进程从 346 变为 2484，重试时仍是 2484，根路径 404、原路径 200。
- 两次通过的运行均退出 0，已移除私有环境测试文件和上传包。宿主 Nginx、Squid 和 Docker 保持活动，三者及 smbd 的 PID 均未变化。

本地七组回归与模块构建通过。限制包括旧版已绑定站点的目录和描述符缺少发布记录，无法直接使用。修改草稿后跨站点激活仍受限。未实测 Windows、个人版、HTTPS 证书站点删除、重载结果未知时自动恢复或断电。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux344.log | `3912c66278b210c6dfef6403f660702dfc8727397daee2ae8dadf05fa73df070` |
| deployment344-build.log | `49b8852c58ef10203fb6ffac46e1a40aab54f6498e8c307855b6e04d4a143c86` |
| deployment344-catalog-update.log | `a2d133cbe0294e6c16a43e1951e72759bb7309a833fe92d47e0e6e41aa51a3f0` |
| deployment344-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment344-deployment-definition.log | `41007cc440e9ef6f82c74f81e1c66be2331039cb0400d7f6040ca7c1b620e2e2` |
| deployment344-event-alerts.log | `953c4f3e2e695189c0b8bbbc188188b1a09dd88ca82d44a0bafcee026747451c` |
| deployment344-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment344-deployment-progress.log | `c7885f83b37600bf419773048749c381f3fcc89346ec74b7aa4de49c0f38f395` |
| deployment344-module-boundary-milestones.log | `fe3a2d2268c42c1c05ffdddedce3afefe190040c7f1c9f6e78a1765dac063f1e` |
| deployment344-modules.log | `d3ff6938714d7dfe1ffc8df24c3a43b083eba860ab4a2074012472fd0c344523` |
| deployment344-live.log | `8ba90f88b09633b11162ffe24d68c483d153f5d67e781853f428b00b875a7237` |
| deployment344-live2.log | `45d5954cc7b6e3d87ce2e4c8cdd066291d714c505e3fe10fde25b290a3306a73` |
| deployment344-detach.log | `3d9c82a57dfbfdd4e37c1bf61df844d8afee885f094e0f5b87e567e92195ad81` |
| deployment344-live3.log | `afde2235b43f49b31ba7954d208ada7a83297812df332061072f78e8f5e83ea1` |
| deployment344-live4.log | `aabcc3dd4f062a4bd5f96663223d438929586b94e19a7ed252b94d15f5376b73` |

<a id="website-draft-345"></a>
### 345 版 · Linux 系统版网站发布与已部署应用的草稿冲突

[发布与恢复检查](../applications/RelaxKonOS.ApplicationDeployment.Design.md#345-版网站发布与恢复冲突检查)提交 `c69b108b7` 改动 Core 应用目录、网站发布协调器和执行端口，需完整 Linux x64 Server 包。发行包 `0.3.0-dev.stateless345` 的 SHA-256 为 `b911323ed7318964ae28f86ded2d8845407a31e7c22afeae5724ceaa2e7e4e12`。使用[站点专项脚本](../../Tests/Server/deployment-site-live.py)及[私有环境入口](../../Tests/Server/run-container-interruption-linux.sh)的 `--private-deployment-detach`，脚本提交 `7e2a476bb`。

前两次运行在 `POST /api/v1.0/privileged/elevation` 返回 HTTP 500，未进入网站发布。隔离根目录只设了 sudo 组，缺少 sudo 命令链接与专属 Helper 授权配置。第三次补齐私有环境中 sudo 链接、PAM 和仅限测试 Helper 的规则。沿用原包与权限检查，取得测试实例的 `NginxConfigurationWrite` 授权，退出码为 0。三次均已清理临时目录和上传包。宿主 Nginx、Squid 和 Docker 保持运行，三者及 smbd 的 PID 未变。

| 应用和操作 | 实测结果 |
| --- | --- |
| 应用部署 `08dde97e-f725-4e0f-822f-a7e7ca1dbb40` 和备份恢复 | 接回原站点与两个挂载，导出和恢复期间转移控制权时旧请求被拒。Nginx 主进程 93、工作进程 347，后端 PID 310 |
| 网站发布时改动站点登记版本 | 指定随机证书 ID，操作 `223355be-9f77-44db-9526-00e228d47174` 在检查证书之前报告 `website.recheck_required`。站点文件、运行进程与流量不变 |
| 恢复站点版本，草稿改为 `pending` 和 18089 | 新键返回 HTTP 409 与 `website.recheck_required`。旧键返回 202 和原操作的完整终态，按应用查历史仅这一条。流量、文件、进程和受保护数据保持不变 |
| 删除应用、解绑后强停并重试 | 中断操作 `ec5ff42c-364b-4197-9785-ca8d6c7ab8d4`，重试 `aa9ac007-974f-42fd-9fb5-44ba8f3b9a34`。工作进程保持 1609，根路径 404，原路径 200，卷保留。另一个站点的唯一根路由再次验证 404、200、404 |

本地七组回归通过，服务端测试与模块测试构建均有警告、无错误。模块边界用例 MB05 OWNER 43、44 覆盖改草稿后原站点或端口仍然冲突、同 ID 不同实例且端口不同不冲突、新请求拒绝和原回执可查。其他应用改草稿后接回冲突的组合仅在本地检查。此轮未验真实证书切换、签发期间并发编辑、跨站点激活、Windows 及个人版。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux345.log | `e0fa730f13e61520a519849aa9fe2044e43089d942f16e8319a7640ca3dfbd6f` |
| deployment345-build.log | `e3d1a3806a07af4a8aea47c6e985c54e5186c259928e9c1af208245a3b25a57d` |
| deployment345-catalog-update.log | `015968b672ac7ef19c7a4492077c14221267814c93939f3e424d67f6afac463d` |
| deployment345-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment345-deployment-definition.log | `41007cc440e9ef6f82c74f81e1c66be2331039cb0400d7f6040ca7c1b620e2e2` |
| deployment345-event-alerts.log | `bdfc3f383b884690764ba25012c420904fd03e941a3751c6b71dac04afd23005` |
| deployment345-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment345-deployment-progress.log | `149b6de111ea41de83b70755f5a9eccfd9bfae12a76d3d3cc40a856f5a8a68d8` |
| deployment345-module-boundary-milestones.log | `ada8a95a67ac5d67fa156ba27709bf2be382b2347e0f7c79edf6db364eb89779` |
| deployment345-modules.log | `588c63865f874f0931e6b99cc51d54b77ea2d80c4ee7d3dedda5a8705ea6e659` |
| deployment345-site.log | `f7f6cbf91222e1a91c6418c8c173f7b2fd40fb2bf4f4bd0025bbb25c51cabf24` |
| deployment345-site2.log | `d8efad4371f2db167e25412f0852005a4aee9ac92690f0aab77d667bc46615e8` |
| deployment345-site3.log | `734ccca35f372135d8ff4fb367477861717d68876be6200246c62353ea464e18` |

<a id="deployment-switch-346"></a>
### 346 版 · Linux 系统版部署切换站点、重载失败与回滚

[站点切换](../applications/RelaxKonOS.ApplicationDeployment.Design.md#346-版切换站点)实现提交 `a0d787694`，涉及 Core 应用目录、激活流程及 Nginx 发布，需要完整 Linux x64 Server 包 `0.3.0-dev.stateless346`，SHA-256 为 `61a5f632891d1426651ad34cc43e1c56134ab3393c96c384d78e0bf258aff0aa`。[实机脚本](../../Tests/Server/deployment-site-live.py)提交 `1560e671a`，在 Ubuntu 私有 systemd 环境运行 `--private-deployment-detach`。使用真实 Docker 和 Nginx。隔离的 Nginx 单元每次执行 ExecReload 均计数，可在发送重载信号前明确拒绝一次。

应用 `98340c19-9534-4ebb-8308-3606d014496f` 首先发布在 `probe.test:18080`，回环上游为 18088。目标是同一实例的 `sole.test:18086`，新上游为 18089。在每个终态核对两处 HTTP 根路径、原站点的 `/prior/`、Docker 完整容器 ID、站点登记文件、已发布路由和备份文件。

| 操作 | 实测结果 |
| --- | --- |
| 目标不存在 `72a42188-c965-4388-932b-4f26254fab66` | 返回 `proxy_unavailable`，原容器 PID 2266 未变，文件不变，未重载 |
| 第一次重载被拒 `9b9db3f3-3979-4540-8fb7-7a3ec851f30d` | `activation_failed` 和 `previous_instance_restored`。共两次请求，含一次补偿重载。两份配置和登记文件逐字节恢复，原容器重新提供流量 |
| 成功切换 `dbf61d75-32c1-4301-a731-0875d50ba306` | 一次重载，原站点根路径 404，目标 200，原有路径 200。Core 重启后原键返回相同回执，容器 ID 和重载计数保持不变 |
| 回滚 `62a60df1-d9b1-4a73-ac2c-4b82ebb3ecc9` | 一次重载，恢复原修订、原站点根路由和 18088 端口。目标根路径 404，草稿保留 `sole` |
| 清空草稿站点并部署 `898e9d8b-4619-42a6-a8c9-98ed40ae2efd` | 再重载一次，两个根路径都返回 404，原有路径 200。删除无绑定应用时无额外重载，测试容器清空 |

本地七组回归通过。脚本同时复验 345 版网站发布拒绝、解绑强停与重试。退出 0，已清理临时文件和上传包，宿主 Nginx、Squid 和 Docker 保持运行，三者及 smbd 的 PID 不变。容器使用停机替换，未证明无中断切换。此轮未验切换期间断电、重载结果丢失、HTTPS、跨实例切换、Windows 或个人版。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux346.log | `09a623d7c2cf5d72f5c2f0d07e59b84c67d02c6055d10633c4410084d3d51094` |
| deployment346-build.log | `44a6ab7e332ea18168f9548ae4bd7625498297f18f6e5dca0ca7ee758ce7945f` |
| deployment346-catalog-update.log | `567cc2befcfbe0918803df33feacdec6c4d79eb0011138f7999e64361fbe0082` |
| deployment346-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment346-deployment-definition.log | `41007cc440e9ef6f82c74f81e1c66be2331039cb0400d7f6040ca7c1b620e2e2` |
| deployment346-event-alerts.log | `75cccdf4b998a25b301904b15aee2f632b5acec7454edfb3ebaaa9a4bf9e6d93` |
| deployment346-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment346-deployment-progress.log | `0f62cc86edc53d318a97923decf9f21367bc8ff7e67c55e956b29c2c4d6a61e8` |
| deployment346-module-boundary-milestones.log | `016a5eb507e62e046dc5326ec74ff525735f569e017993d39bb2a9bee8f69aa3` |
| deployment346-modules.log | `fc3105669eb85d72445fdb632e3782a97f3fbd6c6de62857c4b4f520b15c5277` |
| deployment346-switch.log | `acc36e8252e2b43968103b681b064c7de5284cdf13e53cacb8481907074949ca` |

<a id="deployment-switch-347"></a>
### 347 版 · Linux 系统版独立描述符接回已回滚的站点和不同目标的草稿

[备份恢复契约](../applications/RelaxKonOS.BackupRecovery.Contract.md#接回已有站点关联)提交 `6125ac648`，变更涉及 Core 应用目录、站点验证和描述符恢复。使用完整 Linux x64 Server 包 `0.3.0-dev.stateless347`，SHA-256 为 `3edde2754212d773f8fdd2e1b10bf7d10bec6d50d4fd5c3094c16fe92dbe0573`。[脚本](../../Tests/Server/deployment-site-live.py)提交 `d11e54f9f`，沿用 [346 版 Ubuntu 私有环境](#deployment-switch-346)和 `--private-deployment-detach`。

- 应用 `7442a951-8796-4c18-9850-aaf005d39e0c` 的切换操作 `df81601b-4054-4934-8e05-8aecb145a791` 成功，回滚操作 `0a4f1380-566d-4628-baf6-736cb0662d67` 恢复原修订、站点 `probe` 和端口 18088。草稿仍指定 `sole` 和 18089。独立加密描述符 SHA-256 为 `836c70605cfa94638e247686ffb6a3a4d28b61088342d43a92b67555de22eed5`。解码后的密文中未发现两处测试域名和完整容器 ID 的明文。
- 停止私有 Core，移走原数据目录并以空目录重新启动。原应用返回 404。创建只占用运行端口 18088 的另一应用草稿，接回请求返回 409 和 `application-deployment.definition_conflict`。再次换为空目录，仅修改运行站点登记版本，请求返回 409 和 `application-deployment.drift_unowned_resource`。两次拒绝后应用仍为 404。
- 还原登记文件后原请求键返回 201，接回原容器、原修订、不同站点的草稿。重启 Core 后原键仍返回相同内容，全部 4 个修订一致，包含不存在的历史目标。核对后端 PID 3290 和完整容器 ID 均未变化，两个站点配置和登记文件逐字节一致，未重载。原站点根路径和 `/prior/` 返回 200，草稿目标根路径返回 404。随后撤下根路由并删除，未额外重载。

本地七组回归和模块构建通过，构建有警告。私有环境退出 0，上传包和临时文件已移除。宿主 Nginx、Squid 和 Docker 保持运行，三者及 smbd 的 PID 不变。此轮复用相同主机、主体与恢复密钥，未验更换身份、跨机搬迁、独立卷内容恢复、Windows 或个人版。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux347.log | `36366eaea18d34cfe7bea72e228ebe123a3eb40196c087d69626acc61e8ae949` |
| deployment347-build.log | `2d436a5b52e1d81694a76dd109c5ac113a1cbf5ec8f11d1c1c9db668ac9e52ae` |
| deployment347-catalog-update.log | `768f8cca473845fc1d5b89087cd9d1708b90e5820f3b83872e338603bb1352b4` |
| deployment347-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment347-deployment-definition.log | `41007cc440e9ef6f82c74f81e1c66be2331039cb0400d7f6040ca7c1b620e2e2` |
| deployment347-event-alerts.log | `e3c792387d72485e594d0ff6ad82fd496116709a48d39126c7452ef3688d5c49` |
| deployment347-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment347-deployment-progress.log | `e4cb9204b1920e2bc3c04f211437881715213816b803e0b801522c15c99d68bf` |
| deployment347-module-boundary-milestones.log | `c2a6153fc16b20d95d015152bf355ed08bccf9a09254a5d86a23c55d98b7a0ae` |
| deployment347-modules.log | `c898bae5d5e7059b80546c1ba20fb638592804bd0fb9a1ef4246c9d20aa0697d` |
| deployment347-switch.log | `4fb21a722c2b456dd5716d2c7fc6044ce702bf3a8a1401683a0ca7408effe5b1` |

<a id="deployment-tls-348"></a>
### 348 版 · Linux 系统版双域名 HTTPS 发布、回滚与恢复

[受管证书检查](../applications/RelaxKonOS.CertificateManager.md#348-版受管证书的稳定文件)提交 `19a4ddf5f`，变更涉及 Core 证书存储、续期重载和站点发布版本，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless348`，SHA-256 为 `51a4208a26285f2e3ac8b7015ba2447219bd0d338632ba0413c401c223c2a073`。[实机脚本](../../Tests/Server/deployment-site-live.py)和[入口](../../Tests/Server/run-container-interruption-linux.sh)提交 `ca10cd70f`，沿用 [346 版 Ubuntu 私有环境](#deployment-switch-346)，运行 `--private-deployment-tls`。

首轮签发和根路由发布、撤下成功，相邻站点登记比对未通过。初始样本缺少保存时补入的默认字段，时间格式也不同。按保存格式补齐样本，保留全字段比对后重跑通过。

- 使用 Server 自签接口签发两张证书。两个站点共用 443 端口，每次通过 SNI 选择域名，核对主机名、叶证书 SHA-256 和 HTTP 响应。`probe.test` 对应 `708f8fb4d105a607ac500d5fefa243009de1800be68318794c64f5e340270e23`，`sole.test` 对应 `ced1923a1fcf39a5ac6e78968fed5a31457637f8f70b92c22bd97fa4cdb832ec`。
- 将 `probe` 的稳定证书和私钥一并换成 `sole` 的有效文件，`nginx -t` 通过。导出与部署均拒绝，未停止原后端，未重载，线上证书保持原值。未知目标也在停机前被拒绝。
- 应用 `c1a3f638-d3ef-494b-8c5c-d49220a351fd` 切换时注入一次重载失败，操作 `3c76fc3f-6e86-4984-a8a6-691675c05df7` 补偿后两个配置文件逐字节一致，登记与容器恢复。操作 `9b1928a1-06cb-49bb-9000-2dd12b5abcd6` 重载一次切到 `sole`，Core 重启后原请求重放结果一致。
- 回滚 `fc9763f5-c757-4063-9aa8-7893aca70afa` 恢复 `probe` 和端口 18088，草稿保留 `sole` 和 18089。独立加密描述符 SHA-256 为 `25f1056555f729bfa540a55e999fd8a6207027374d137722720d572d622b3b22`。移走 Core 原数据目录，保留独立证书目录。端口冲突、登记版本变化及替换证书和私钥均阻止接回。复原后接回原容器，后端 PID 1775 不变，5 个修订和请求重放结果一致。撤下根路由后删除未额外重载。

本地九组回归及模块构建通过，构建有警告。私有环境退出 0，上传包和临时文件已移除。宿主 Nginx、Squid 和 Docker 保持运行，三者及 smbd 的 PID 不变。此轮未涉及外部 CA 续期、手工 PEM、证书目录丢失、跨机恢复、Windows 或个人版。含受管 HTTPS 站点的旧描述符需重新导出。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux348.log | `0135f46dd2d050e1423c531df4fe250108a3e59c0ee97ee4ffacf3505a4d4e82` |
| deployment348-build.log | `f5d9e56071866b30f2863df010fb8eb0d9655810e053528c1c00bf97fddba4b3` |
| deployment348-catalog-update.log | `15423f33d2ede2442a2eb3b6a975b952ce2a88ac1718e6946df1db6fa3d3496b` |
| deployment348-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment348-deployment-definition.log | `41007cc440e9ef6f82c74f81e1c66be2331039cb0400d7f6040ca7c1b620e2e2` |
| deployment348-event-alerts.log | `0f79b9046c7959eb168d9cf98d23f7d8d936cadf969bff73b56d9e85726b3266` |
| deployment348-stack-operations.log | `3e6cd845f0670442413206fd3a529723240c1f3604c139a9b107aaccd928e06b` |
| deployment348-deployment-progress.log | `6420f97558abb742e7c325a7123ddb6f93dcbfc16033deb5bf01b4896569e56d` |
| deployment348-module-boundary-milestones.log | `eafa2215974bce84c4fd72c63d901aba58f7fbee20ce6bc36037e28cebafb4f4` |
| deployment348-modules.log | `cc8cb43244323ffcf69d34d383355d8ea42fabdfbbff2b34bd4801df3563f568` |
| deployment348-certificate-renewal-records.log | `aa0c4202a69a4bde62cd36bc342003f53a33a2456e9c172dca175d89313d10bc` |
| deployment348-certificate-binding.log | `9eb2c88aa803f88f8f43d742f9460bb80905e31a111fd8e62249ce4ffaf8bc5f` |
| deployment348-tls.log | `9129f6358ee7e36ca4ad980b5035ebb27bb331dce145fe8835f9a84c7d003a8b` |
| deployment348-tls2.log | `6be851aefe03513d8add8bf083bb6debe9adba593fa80b4f135aa89279486036` |

<a id="certificate-purge-349"></a>
### 349 版 · 自定义证书目录与平台清空

[存储和卸载预检](../applications/RelaxKonOS.CertificateManager.md#卸载时保留证书)提交 `a8be86fda`，变更涉及 Core 启动、宿主迁移 42 和卸载协调器，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless349`，SHA-256 为 `bdaa1765d2909c9c7e9bfd2e1101560ef77219ee00a24ac5bf387f25bb7307bd`。[实机脚本](../../Tests/Server/deployment-secret-live.py)和[入口](../../Tests/Server/run-container-interruption-linux.sh)提交 `0692d0089`，运行 `--private-deployment-secrets`。

| 环境 | 验证结果 | 边界 |
| --- | --- | --- |
| LinuxSystem，Ubuntu 私有 systemd 和 Docker | Server 自签证书 `f500791f-e0f6-41c8-8590-933106359794`。保留自定义目录，移走原 Core 数据目录。停用证书模块，以原配置和新配置各启动一次，证书接口均返回 404。新库的证书、部署和 ACME 账户表均为空，目录表保留两条相对路径。 | 使用实际 `check-data-purge`，未执行整机删除。旧库丢失后必须重新登记原路径，未登记的历史目录须在清空前人工核对。 |
| Windows 本机临时目录 | [PowerShell 预检](../../Tests/Deployment/windows_purge_checks.py)用实际 Debug 程序与卸载函数。空目录允许清空，放入测试私钥文件后清空返回 66、保留返回 0，文件内容不变。移走后恢复允许。 | 未触碰开发机安装。个人版协调器使用模拟动作，此轮未在 WindowsSystem、WindowsUser 或 LinuxUser 整机复验。 |

Linux 停服后依次检查目录有文件、移出、换成指向移出目录的链接、复原、再次移出，预检退出码为 `66 / 0 / 66 / 66 / 0`。6 份证书文件的相对路径、inode 与摘要均不变。停用应用部署模块并更改秘密目录后，同样五步返回码一致，台账不变。

部署应用 `d84a4a01-b4cd-4b35-b20c-f10c6edc7d51` 挂载秘密版本 2，定义为版本 3。旧描述符、文件缺失、链接、值变化、权限过宽及台账缺失均被拒绝。接回与重放保留进程 PID 848 和原文件，控制权交接后旧会话读取脱敏，无法导出、接回或停止。新控制端核对三版，回滚到版本 1 后沿用原卷。私有环境退出 0，上传包和临时文件已移除，宿主 Nginx、Squid 和 Docker 保持运行，三者及 smbd 的 PID 未变。

本地首次宿主回归发现 Docker 停用检查未识别迁移 42，修正后宿主、清空命令、P5 协调器、证书续期与绑定、Nginx、优化及模块边界八组回归通过。模块构建有警告，零错误。Ubuntu 首轮自签请求因私有环境缺少 Helper 的 sudo 配置返回 500，沿用站点用例限定的 Helper 授权后重跑通过。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux349.log | `5e144c62d22ef82a64ca584e20f1b542a85b0bb2752d60ed30dc1bd150ecf1e4` |
| deployment349-build.log | `5acf12850ecf17a6bc4bb2a711797549a38ae04ee39724bd0bde45b80add18ee` |
| deployment349-host-storage.log | `cbeb9c4e9a334fb9bb0246353362868388ea5aec6f9d847f9e7196b7bda55e7e` |
| deployment349-windows.log | `97b13d0821c48f6f458f1f647d39ec75dcecd821aef7aea2d63418ed8a600987` |
| deployment349b-build.log | `8ecb29636f2bf32e9fb0acfd7b028e3878be6d6618bb6f502648f1c2b5669edc` |
| deployment349b-host-storage.log | `9fa4ae6632a2f3a9685e268b03aeeb0045a8562228d0d781357c2435512e4834` |
| deployment349b-certificate-binding.log | `593ec68e962c4b69eab8f1a0af990c6a68ab37d317ab138af3b6c443d22a8538` |
| deployment349b-certificate-renewal-records.log | `aa0c4202a69a4bde62cd36bc342003f53a33a2456e9c172dca175d89313d10bc` |
| deployment349b-nginx-native.log | `2a29a64efd6db0c17be2c77384096a95564135de7bf99acdc94c83f9755aaef4` |
| deployment349b-purge-ledger-cli.log | `5c94177ed412fa241e6fd6d095abdc4d026f865771ea5740f83b43c361642295` |
| deployment349b-module-boundary-milestones.log | `b0ad530b6d3318817e8b068cfcf36c44aa2b5c0535b362cd1457b033519c775d` |
| deployment349b-modules.log | `c541c0be2472500a7fcea16e695d50a281f392759275afa4286d20994f66f84e` |
| deployment349b-p5-uninstall.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| deployment349b-optimization.log | `3eceb2c1e63b9a68080813f9e62deedc8426fb79be02bcb65ce33316b02b4d00` |
| deployment349b-windows.log | `97b13d0821c48f6f458f1f647d39ec75dcecd821aef7aea2d63418ed8a600987` |
| deployment349-cert.log | `3628fbb391a7299f851059e961088203287644f4e60124fce790ef9e178a4846` |
| deployment349-cert2.log | `8cca85a2d51ec0926890daf018fbe0611727e71d83c6a20232c8a1feeff1853a` |

<a id="nginx-windows-350"></a>
### 350 版 · Windows 系统版主备证书切换、故障恢复与证书目录保留

使用 Windows 11 Home 隔离虚拟机。初始没有 RelaxKonOS 服务和 Nginx 实例。变更涉及 Windows Helper 对原生站点的授权、材料句柄、评审和核查，并需验证宿主迁移 42 与卸载流程，部署完整 win-x64 包 `0.3.0-dev.stateless350`，SHA-256 为 `cb03a9f48e63151e307a383ebfaa249e3c6f7c80a9ee10546fa3d2283abf6c0f`。安装号 `rki-0db5ff8109257e61e36811fe2eaf59be`，仅监听 `127.0.0.1:18550`，关闭 Guardian。独立 Nginx 1.30.6 包 SHA-256 为 `c6ee35edb0a861063323f709192ae50d1eefaF2ea7d00678bd2b22d8542dc61e`。

[生产实现及首轮脚本](../../RelaxKonOS.PrivilegedHelper/NginxWindowsPublication.Policy.cs)提交 `ced920cf1`。从 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 指定安装号、独立 Nginx 压缩包和 `-ConfirmMachineChanges -ExerciseManagement -ExerciseNativeNginxWrites -ExerciseNativeNginxRecovery -ExerciseNativeNginxTls`。本机 HTTPS 授权必须显式给出 [AlternateSha256](../applications/RelaxKonOS.WebServerManager.Design.md#windows-系统版独立进程在线变更)，无切换授权时填 `null`。客户端只能提交目标槽位和字段引用。

- 两个未登记站点从实际配置发现，旧路由三项均拒绝。越界 include、第二个未核实主进程使结果不完整，未返回可写修订。错误指纹、错误私钥、过宽 ACL、重复指纹、当前槽位、错用监听字段和传入文件路径均被拒绝。没有备用授权时仍可评审域名与端口，未提供证书操作。相同内容替换备用私钥后旧评审返回 403，配置、工作进程和在线证书不变。
- 首轮先切域名和端口，再执行 `30427328-6bac-4a4f-882f-4fd581b62dbd` 切到备用，`29b7483d-c04a-4647-90da-c27f630e6242` 切回主证书。主进程 1152，工作进程 8788 → 1976 → 7444。每次均以三个 SNI 和两个回环端口新建六次握手，核对叶证书、主机名和正文，配置逐字节一致，ACL 保持，提交重放与回执查询一致，重放不触发重载。

[自定义目录验收](../../Tests/Deployment/WindowsDeploymentRootAcceptance.ps1)提交 `9a4ece2da`，使用 `-CertificateMaterial`。临时调整 Core 的证书目录，重启后恢复原配置字节并再次重启。向原目录写入无密钥内容的测试文件 `nginx-private.key`，离线预检退出 66，唯一阻断项为 `certificates.material`。执行实际清空卸载也在停服前被拒，Core 1964、Helper 372 和文件摘要未变。保留卸载计划 `uplan-44f2effba176449f9fc50bade685e904` 完成，重装后安装号、版本、监听地址与文件摘要不变，证书目录仍阻止清空。移走测试文件后预检通过。真实签发材料的保留另见 [349 版 Linux 系统版](#certificate-purge-349)。

重装后以[扩展的故障脚本](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)提交 `d561d3cb5` 再执行同一入口。以下故障均直接作用于证书切换。

| 现场操作 | 结果 |
| --- | --- |
| `81f2c267-0c42-4e2d-8cfe-3f2c71c08395` 在候选配置写入后改变探测正文 | 候选探测失败，主进程 9096，工作进程 8148 → 8904。回滚恢复原文件、ACL、证书和全部路由，重放无额外重载。 |
| `dee0e168-4929-463a-b794-3153e1288322` 阻止写入最终回执，停机时复原原文件 | Helper 5152 → 8764，主进程 9096 → 6692，确认原配置时工作进程 1556 不变，结果 `reconciledOriginal`。 |
| `916136d4-896c-4eed-a5d8-709d7798202e` 阻止写入最终回执，保留备用证书 | Helper 8764 → 2568，主进程 6692 → 8708，确认候选配置时工作进程 4592 不变，结果 `reconciledCandidate`。 |

两次回执中断期间 Core 均为 5696。未决状态阻止竞争变更。旧主进程引用、未明确新主进程、误用工作进程、授权文件变化、决定与文件不符及探测正文变化均被拒。复原后本机核查、同号 API 查询与重放一致，回执未声称已确认先前的重载。之后切回主证书并复验域名、端口、双向切换和停服 HTTP，独立 Nginx、测试账号与用户目录均已清理。

最终清空计划 `uplan-db9cfbb2136044819a3d141222353744` 五步成功，最后一项为 `platform.data`。复核服务、安装目录、数据目录不再存在，移除本轮暂存目录。

本地 Helper、服务端测试编译有警告，原生 Nginx 和模块边界回归通过。此次 WindowsSystem 使用回环地址和单工作进程。未验证多工作进程、旧 PID 复用、外部监听、受管实例、WindowsUser、桌面或 Android 界面。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win350.log | `26b19f25b94fd6c6b13195673d97fed98f4d9b2df8ecea89bcc0c9780d6f49b7` |
| nginx350-RelaxKonOS.PrivilegedHelper.log | `f10f14ee2ff74f4da99b71a95537e40c5ad7d0c04194be519185402b61a4da71` |
| nginx350-RelaxKonOS.Server.Tests.log | `ef8c50d213f618dc6fd22ea22ad70890480945269825707e94424f9c30710561` |
| nginx350-nginx-native.log | `2a8082ccf609908c5d57d7b0ce98ac211b968789a5f034a7c6e48a1b639e2437` |
| nginx350-module-boundary-milestones.log | `a53a375304f4a96c69faabd817b0c9556be5d3254e756843ef37a8d55aa91b2f` |
| nginx350-stage.log | `b7e9b4200cfc2aece99d5b6583b9e087b8a8c16f80daa3b5174ecabcdc3ba20e` |
| nginx350-script.log | `8547a1b312199d9b59853cbfbd04312cff523f5a0cb885b564d089c8035c252c` |
| nginx350-live.log | `61a20309127955b729c0e1406f63044e74a42eb83ca973b49d8d9d0abee5f4d4` |
| nginx350-rootstage.log | `0e77f11a90f0e2b7c8d1d65d41dd676330b43fac04f211dfe0ce49840d339c08` |
| nginx350-retention.log | `dc333641e185e780e0a24595260a67cf71d53a1b1ebc2d5581bad0aa80420f5f` |
| nginx350-rotationstage.log | `7cd1b3f4ac96d13322109b37b4fa55df7d2735aaac0e8660c1659ffd6d0d55f3` |
| nginx350-rotation.log | `b8d43dba4532f965242691bdba63b2657f07881632c79f95e719433d78c8959a` |
| nginx350-clean.log | `243e59b063d03f68c09a5c9e3bc351cb872f0af560e422e8ffe3d20a7fda6c45` |

<a id="nginx-workers-351"></a>
### 351 版 · Windows 系统版独立 Nginx 多工作进程

[生产实现](../../RelaxKonOS.Server/WebServer/Native/NginxWindowsWorker.cs)提交 `37ff679ec`。变更涉及 Helper 的静态配置授权、Core 与 Helper 共享的进程和监听核查，部署完整 win-x64 包 `0.3.0-dev.stateless351`，SHA-256 为 `01bb6b433e8778f5c81360d29293afb706db1b872d65d7bbe6597a1f918ddd05`。Windows 11 Home 隔离虚拟机，初始安装号 `rki-8dfa96f03fb7b4757070233f54bce05c`，仅监听 `127.0.0.1:18551`，关闭 Guardian。独立 Nginx 压缩包与 [350 版](#nginx-windows-350)相同。Helper 仅接受明确写出的 1 至 32 个工作进程，重载前核对全部进程，重载后等待全部旧进程退出。

[系统验收入口](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)和[站点脚本](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)提交 `63a4426d0`。使用原安装号、独立压缩包和 `-ConfirmMachineChanges -ExerciseManagement -ExerciseNativeNginxWrites -ExerciseNativeNginxRecovery -ExerciseNativeNginxTls -ExerciseNativeNginxWorkers`，在线配置为三个工作进程，停服 HTTP 回归为一个。

- 双进程预试中，两个端口有时显示同一个所有者，有时显示不同的所有者。第二次预试没有找到端口表外的进程，中止并退出。使用三进程后，首次整套验收在选择子进程后再次读取端口归属，发现该进程已列入其中，在结束子进程前中止。诊断时三个 PID、启动时刻均不变，连续取样仍可得到不同的组内所有者。脚本改为核对相同的监听样本，仍要求两个端口全部由已核实的工作进程持有。
- 实机拒绝配置数量与现场不符的编辑。操作 `1f75104c-a6e9-447b-8ae9-e8a49332ff7e` 评审后，子进程 7496 退出并由 4892 补位，7248 和 7796 及其启动时刻不变。取得相同的端口所有者样本，六组路由仍符合预期。旧评审提交返回 409，未改配置或重载。
- 证书切换操作 `bb4e1589-9360-4f7c-9191-c4bbc5e0fd66` 写入候选后注入响应错误，主进程 2540，回滚恢复原配置、权限及六组响应。阻止写入最终回执后，Helper 重启，Core 6556 未变。操作 `d4f215b2-ba66-4c07-8978-a8833e05eb60` 在主进程 7360 核对原配置，操作 `0053c080-7ed1-417a-87a6-81629582472c` 在主进程 8544 核对备用证书。两次均拒绝错误的决定、授权变化和响应漂移，核查本身没有更换工作进程。
- 域名、端口及主备证书双向切换均成功。主进程 8544 下，切换操作 `fbc2fea1-fe77-48b4-a3d9-fa1e017a754a` 和 `a218ad58-b2de-4b09-b09b-a2164c54153f` 的工作进程依次为 1212、4728、8896 → 3544、8832、8836 → 564、2484、2568。每次新旧进程集合均无交集，六次独立 SNI 握手验证指纹与正文，重放时保留当前进程集合。

[清空重装脚本](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)提交 `902874df2`。在前述参数上增加 `-ConfirmNativePurgeAndReinstall -PurgeWithLiveNginx -BundlePath` 和解压目录。阻断切换到备用证书的操作 `7c3ab52b-a85b-457d-b469-46d3877a5b7f` 写入最终回执。Helper 6048 → 6280，Core 6556 不变。待核查时清空计划 `uplan-e88a12e0d6e74a18a27b642be87c0df5` 五步完成。

在卸载前、卸载后、重装后逐项检查主进程 6188、三个工作进程 4380、7276、9084 及其启动时间，配置、程序、授权文件、证书、私钥、恢复密钥和未决快照的摘要，以及六组 SNI 响应。检查结果一致。新安装号 `rki-26e41ff5ed668bfeb0ac9cf146c4ba38`，旧会话返回 401，旧实例引用与旧回执返回 404。未决时竞争切换返回 409。本机确认候选后工作进程组不变。再以新会话切回主证书，操作 `4cea6992-6c59-4b8f-819a-d0ada455a27f` 成功，工作进程变为 2916、6108、8648，回执重放没有再次重载。

测试账号和独立 Nginx 已移除，最终清空计划 `uplan-a42fd51d29e3481c87bf96378373c531` 五步成功，已核对服务、安装目录、平台数据和测试暂存目录均已移除。

本机原生 Nginx、模块边界及 `--nginx-windows-reload-only` 通过，后者在独立 Windows Job 中对一个和两个工作进程分别验证错误数量拒绝、失效句柄拒绝、回滚、HTTPS 和退出。构建有警告。两份成功的虚拟机日志合计核对 11 次工作进程组整体更换及 5 次现场确认后整组不变。实机只覆盖回环地址和上述进程数。PID 4728 在早先主进程结束后曾被后续工作进程重新使用，但没有在待核查时复用原主进程 PID。未验 4 至 32 个进程、外部监听、受管实例、个人版或客户端界面。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win351.log | `29feffc99b66e92316bdd6e51c4c550e4eda1b6ebda0ed73405c6c356037228b` |
| nginx351-RelaxKonOS.PrivilegedHelper.log | `892f197abde6c371c6845638049576e0b9083e879d54bc71264f951ee43f2289` |
| nginx351-RelaxKonOS.Server.Tests.log | `ca12bc37c5fc9459298dea8a6581ed6d1638aabd4de8ecd9e2f422db00da84d8` |
| nginx351-nginx-native.log | `2a8082ccf609908c5d57d7b0ce98ac211b968789a5f034a7c6e48a1b639e2437` |
| nginx351-module-boundary-milestones.log | `56eae09b407238b7c7abcd42a500c2c560efbe44497d4e525225cec16e1a514d` |
| nginx351-worker-build.log | `e8ae8ae33f4f0431245bb2151cf45d1dd2fcc1cad49dc85b1a3ff8937785eb59` |
| nginx351-worker.log | `7e6de4ec5ccc688b1759650041ae2c12a01da7b25cfef36721a8db76dc7f7061` |
| nginx351-archive.log | `f7c5f8b910d3285116a8b410376320ae7da42ff4d7c4c7637ce2599bd8e04e2f` |
| nginx351-probe.log | `ed660694a2a5cdf2df286d84ae57e41931edda7bb932fb9567d53dd62831c29d` |
| nginx351-child.log | `5fa3a41647b0cb2806da0d0e25e4a76ba9aa8a767bc3c5dd1486dafcdbe43e63` |
| nginx351-three.log | `f94910503ba84f09fdabd053f77c653c1de3ce30e6fd4c5a42903a486c270102` |
| nginx351-stage.log | `e494f7009fad2035a992458467836d18a2d8e0c3cf4ef298c65421602f28476e` |
| nginx351-install.log | `b8ec6e9fd4b6cdf12573c6c81e54a2f5f9bb3edc275d9213e013a43887f58b5b` |
| nginx351-scripts.log | `464903c30f25ae86492383b32ccc5d76311e33d2d090d8f72d2a9543a21d4bc5` |
| nginx351-live.log | `63990e838275c0838a08d4a70bde065d09a1221316b7ed29ae434e53791bbe42` |
| nginx351-stamp2.log | `bfc5cf18db364fad210a77037ef1ae0a6d34d756d66a485369d5cf7f5bce3950` |
| nginx351-workersstage.log | `7cd1b3f4ac96d13322109b37b4fa55df7d2735aaac0e8660c1659ffd6d0d55f3` |
| nginx351-live2.log | `cd69b54dcf4f18eb636f2bbae2257986d4454559420c93bf45ff831cb3301fab` |
| nginx351-purgestage.log | `7cd1b3f4ac96d13322109b37b4fa55df7d2735aaac0e8660c1659ffd6d0d55f3` |
| nginx351-purge.log | `f8ae265bc5c0eb5525bbfe7da2c42ddbb07af957bc6cb7cfc37be3bff7b5723e` |
| nginx351-clean.log | `d169c925a1a84f2e186cc866fff6c586e7aa6414905a58e33c3c6d8efd9e520f` |

<a id="nginx-pid-352"></a>
### 352 版 · Windows 系统版原生 Nginx 恢复时旧主进程号被占用

[核查实现](../../RelaxKonOS.PrivilegedHelper/NginxWindowsPublication.Reconciliation.cs)与[进程时间判定](../../RelaxKonOS.Server/WebServer/Native/NginxWindowsMaster.cs)提交 `3caa51d1d`。涉及 Helper 发布与核查逻辑以及和 Server 共用的进程证据，使用完整 win-x64 包 `0.3.0-dev.stateless352`，SHA-256 为 `f89b27b8d51e0fc5fc2d16516a2f99282a4f7e35c9f75220031ea1656a8c66d8`。Windows 11 Home 隔离虚拟机，安装号 `rki-9da0035b7c1a1db56ccd7505dc70ddf1`，仅监听 `127.0.0.1:18552`，关闭 Guardian。Nginx 1.30.6 压缩包与 [351 版](#nginx-workers-351)相同。

[系统验收入口](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)和[站点脚本](../../Tests/Deployment/WindowsNativeNginxAcceptance.ps1)提交 `fb1e83800`。按安装号和独立压缩包运行，启用 `-ConfirmMachineChanges -ExerciseManagement -ExerciseNativeNginxWrites -ExerciseNativeNginxRecovery -ExerciseNativeNginxTls -ExerciseNativeNginxWorkers -ExerciseNativeNginxPidReuse`。专项在线分支以原主进程退出后系统自行分配 PID 为准，串行启动空输入 sort，最多 3072 次或 75 秒。未命中时仍完成核查，脚本报告未复现。未改写加密快照。

- 三个旧入口已拒绝。证书操作 `ca0a3835-d0cd-46a1-9874-2477aa9e490f` 在写入配置后阻断最终回执。Helper 从 3028 切到 2052，Core 保持 6728。原号查询和重放要求恢复，竞争编辑被拒绝。
- 原主进程 6872 存活时不能作为新主进程。其退出后第 1075 次启动的 sort 获得 6872，UTC 启动 ticks 为 `639340318821334653`。指定它核查返回 78，保留未决状态。旧实例引用、隐式替换、工作进程、变更授权、错误决策和错误响应均未通过。
- 显式指定新主进程 2576 后得到 `reconciledCandidate`，CLI 和 API 回执重放一致。核对六组 SNI 指纹与响应、配置及 ACL，工作进程 4640、7968、9040 未更换，未声称历史重载成功。sort 仍然存活，脚本关闭其输入，确认正常退出。随后操作 `8d4374b5-f71a-4955-a042-eab60887f17d` 切回主证书并确认实际重载。
- 停服 SCM 的域名和端口修改通过，原配置核查 `ca0dfe5e-0965-4b40-963f-8d2eec55573d`、候选配置核查 `93be9709-7a41-4500-8914-642d9ad6f449` 通过。清除临时 Nginx、账号和配置文件后，卸载计划 `uplan-30113a321df842e4a1e0e70db84d9c70` 五阶段完成，平台数据最后移除，未残留服务、未决记录或暂存目录。

本机 Helper 与服务端测试编译有警告，两组原生 Nginx 与模块边界回归均通过。相同 PID 在快照时间前后和相等时的判定由进程测试覆盖，未在虚拟机复现新主进程本身获得原编号。未测系统时钟回调、不可读进程、外部监听、受管实例、WindowsUser 或客户端界面。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win352.log | `dbe230416a65410071fa2bd3cd7b61bcb2f07d9eee69fd7772ae50b29bb817be` |
| nginx352-RelaxKonOS.PrivilegedHelper.log | `0ff302e77fca92f3349925ed2eb71b355db3d1bdf9a23b8c571bdead85ca68a6` |
| nginx352-RelaxKonOS.Server.Tests.log | `570f86493fde37c9fbf602597700fad096fd15fcfb36ece6ff51042513890f41` |
| nginx352-nginx-native.log | `2a8082ccf609908c5d57d7b0ce98ac211b968789a5f034a7c6e48a1b639e2437` |
| nginx352-module-boundary-milestones.log | `a8973e50126c249d197593a8cc57feaf8fcae21a28b125128bf4dd7a01ab7915` |
| nginx352-stage.log | `815ae7176f6df60352a6bbd181bc1b200c6940044c513d1bb07f7e93aca9c451` |
| nginx352-scripts.log | `222ef6b4d757962eb5daa8d4e80234d80077c6b526efa464a49138e7188a2f90` |
| nginx352-install.log | `19dceee36adb0476901912fbcf437b8479e3c9108d984ad92787a804cdee8901` |
| nginx352-live.log | `75e5c20306f73e49722f92d97c2802bc868e38da839bbd3667cd4b4f9c13e84a` |
| nginx352-clean.log | `8f26c5cc89b00aaca1bda124e6200c20de54722cccf26063bada167ef6acd376` |

<a id="smb-scope-353"></a>
### 353 版 · Windows 系统版 SMB 隐藏共享与卸载范围

[卸载预检](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1)提交 `d2212ae25`。变更涉及平台卸载流程，使用完整 win-x64 包 `0.3.0-dev.stateless353`，SHA-256 为 `eca3a89ffbecb3a7813609f09127d7fbbab116b4ec652cd755a12871b2feda31`。Windows 11 Home 隔离虚拟机，安装号 `rki-5a399d19eeff25c5ba0f1e3682359c70`，仅监听 `127.0.0.1:18553`，启用 Guardian。启动后确认六个服务均在运行。包内卸载脚本 SHA-256 为 `a544030461c106c97df485c78ac15e6e04508d24d66becbd4747e3c04ea603d6`。

[实机脚本](../../Tests/Deployment/WindowsShareRemovalLiveChecks.ps1)提交 `a175d1dc4`，使用独立系统安装的包内卸载器、当前安装号、`-ConfirmIsolatedMachine -PurgeTestInstall`。仅在可清空且没有其他普通共享的隔离安装上运行。

- 首次通过六项持久共享检查，因脚本认定临时共享没有注册表项而中止。独立空目录试验在创建时和两秒后都观察到 `Temporary=True`、注册表路径和两种活动共享记录。改为核对原生临时标志和存在的注册表路径，未改动发行包。
- 复验使用程序根和数据根、持久和临时隐藏共享、不选组件及分别选择 `smb`、`frp,smb`，共十二种组合。程序根用保留模式，数据根单选 SMB 用保留模式，其余数据根用清空模式。均返回 `deployment.smb_path_in_use`，服务进程号、共享路径、安全描述符和标记内容未变。
- 清除上述夹具后另建根外隐藏共享。未选择清理组件，卸载计划 `uplan-0926b66ad6c346f9b22ac87e018af285` 六阶段完成，平台数据最后移除。共享路径和安全描述符保持一致，UNC 读回原标记。移除测试共享及目录后复核没有普通共享、平台安装或暂存目录，LanmanServer 仍在运行。
- 本机通过启动器一致性、64 项 SMB 预检决策、目录联接和提供程序缺项等测试。模拟清单验证其他作用域与无其他来源时的临时共享。虚拟机上临时项也能从注册表读取，未实测仅 SMB 提供程序可见的条目、集群、Windows Server、个人模式或 Linux。对没有路径冲突的显式 SMB 清理仍缺少创建连续性证明，继续拒绝，不删除共享。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win353.log | `4de124c118a7217c7e3b361669a9f508835c7c9e59b929f6e2e57bacab6cb317` |
| smb353-stage.log | `5f322c385e055334cdd2cc97bd3da4ae34437e4459326af2bda1c888f47c2031` |
| smb353-install.log | `99b8602f56aa8ca5d2a16a11bf99fb8b571f89b0566643c8a30ba320e1c04954` |
| smb353-scope.log | `35c5955eadeda77da5d9ad7c2ccf3ce7bcf00fdc6e94f29fdfe07a441631c6c5` |
| smb353-script.log | `450508205984166816c4eb3482414668e45816f2470b34ffb4b34b6b6c69f13e` |
| smb353-live.log | `db98e26a8c9ca6b0a421c13da9cef1b979cda3ca743020c8a5e1f188f3838b65` |
| smb353-probe.log | `d07980124613074f7cf6ef8aa3db9240a4c7a9c00f4dbc978fb2ce1dcc35a3cd` |
| smb353-script2.log | `450508205984166816c4eb3482414668e45816f2470b34ffb4b34b6b6c69f13e` |
| smb353-scope2.log | `35c5955eadeda77da5d9ad7c2ccf3ce7bcf00fdc6e94f29fdfe07a441631c6c5` |
| smb353-live2.log | `a449aa117aa48cbdccf72b3a3a31edcffd6d940181cec0b493f4a3b4c3eb41f9` |
| smb353-clean.log | `c717abb38a663037e22129bea2676ae9b3ef3e27c32da08111778f7f95735762` |

<a id="smb-identity-354"></a>
### 354 版 · Windows 系统版 SMB 物理目录身份与独立访问

[清单与写入核对](../../RelaxKonOS.PrivilegedHelper/WindowsSmbNativeOperations.cs)提交 `0d234b5ac`。变更涉及 Helper、Server 和内部协议，部署完整 win-x64 包 `0.3.0-dev.stateless354`，SHA-256 为 `41c9d4fc29ecc1578b636b2331f3c9b564d391e9d09ed100d7a2d9470fb8a103`。Windows 11 Home 隔离虚拟机，安装号 `rki-090660b976898aabac9119a13e04414c`，监听 `127.0.0.1:18554`，启用 Guardian。新版本的原生指纹包含卷号、文件编号和目录创建时间生成的摘要。没有目录身份的旧指纹不再授予写入权。

[服务验收脚本](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)提交 `5ac0097ce`。指定当前安装号、同版本解压目录和 `-ConfirmMachineChanges -ExerciseManagement -ConfirmPurgeAndReinstall`。通过真实本机账号登录，核对 Server 监听归属和 LocalSystem Helper。

- 服务账号无法核对目录时在创建保留前拒绝。创建 `6a065a07-7e81-4787-8029-e7b53dc149a1` 返回 configurationOnly，备注 `6c4973f6-2528-441d-a1d7-df44d3d99bb1` 返回 verified。台账、审计和原号重放一致。
- 保留共享定义，移走空目录。清单仍有该共享，报告 partial 和 `directory_identity_unavailable`，不提供可写修订。同路径另建目录并核对 ACL 完全一致，清单恢复 complete 并报告偏移。旧备注 `ac6791c2-c4af-4a23-96fe-8131094cf885` 与权限 `bfa0cc7b-abeb-46d1-9e6d-816b9017391c` 提交均为 409，查询均为 404，未出现未决项。新备注评审拒绝，描述符、备注和目录权限不变。原目录归位后修订一致，Core 进程不变。
- 授权 `c74d9552-485a-4c93-a746-0ee44bd24666` 和收回写权 `e8b387ff-93d0-489a-b675-2b3369c89512` 核对共享 ACL，并用真实回环 SMB 验证只读、可写、只读。控制权交接后新会话看到同一修订，旧引用失效，旧会话只读。移除定义和显式组件清理仍拒绝。
- 清空计划 `uplan-73951fa5cc544cf78d5ca76eec09b9b1` 完成六阶段，LanmanServer、共享描述符、目录 ACL 与标记内容未变。同版重装 `rki-768c09e8dc7205db4e38ff03f4190f02` 重新发现相同共享与修订，归属 noRecord，旧回执不可见，仍能读取原文件。删除夹具、临时账号和配置文件，最终清空计划 `uplan-850b00fb1ab64d378ad3b0a8426fa7ae` 通过，未残留普通共享、测试目录、安装或暂存目录。

Helper 和测试项目编译有警告，原生 SMB 样本、文件服务和模块边界三组回归通过。目录身份不能证明同一目录上同名共享从未被删除重建。未实测这一情形、旧台账升级、Windows Server、个人模式或跨设备客户端界面。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win354.log | `77801ec3c385c6a659e1ea0463eebf9bbd8b5b95d4c585ef787ae57ed0522c25` |
| smb354-RelaxKonOS.PrivilegedHelper.log | `b4d570cd6b5cad01505aa52211cee6e0d1252851ef0aa8dcb6390a1187cb117c` |
| smb354-RelaxKonOS.Server.Tests.log | `9da3b4a120a3eb0296d7607c2e797a571b7aa603cf8bcc89be6a70c760b46ede` |
| smb354-smb-samples.log | `31804ef3655ef231ef1af1e4d1029eab4158c6ee68d9f6618a2822498e0f4a4a` |
| smb354-file-services.log | `e78400186adbc17cc457ff1ffd6fd30edfaf4c7642cc1123f90fbee89e7e2428` |
| smb354-module-boundary-milestones.log | `846d9b150a99b9feee0d68fa0ff284cab965d05b8fd1740821a334dd1f572a34` |
| smb354-stage.log | `e4c2d1e7a4a8a57d34d32d3fa679ac4258d527ffa457b4b50e6aafde6f1a321b` |
| smb354-install.log | `a89821ce8f187c896fabb25ab2be9d7e9a24dfd29626a7f8cffcde621dd56e26` |
| smb354-script.log | `e5b9ccaeaf11377ce932ec725bb1ee686fd933efa34f001b09a7fceca738c1ee` |
| smb354-live.log | `699e75723cd6be5dc622d270e6c34c7b8197f83210f9bf360df2b2351b9bb9b1` |
| smb354-clean.log | `c136391bdeb8a8262b563d8050a04ef9d0a65afb3a69bb82a4062747523d75da` |

<a id="smb-preview-355"></a>
### 第 355 轮 · 桌面 Windows 本机和 SSH 卸载预览

[本机活动共享读取](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/WindowsActiveShares.cs)、[SSH 探针](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/WindowsUninstallFacts.ps1)和范围判定提交 `e0d613cc6`。此次修改限于桌面端和测试。未安装新的 Server 发行包。两端分别读取活动共享和注册表，只投影程序根及数据根的冲突，未命中保留未知。Windows 系统版显式选择 SMB 时，预览会检查保留的数据根。

- 四模式回归首先发现已登记的 Windows 卸载器摘要过期。核对脚本变更后替换为当前脚本的 LF 和 CRLF 两个摘要。第二次新增换行测试因读文本时丢失 UTF-8 文件头而失败。改为保留文件头后通过，包含已安装和随包来源、未知摘要拒绝、保留与清空的 SMB 范围、预览取消与失效、SSH 身份校验和 Windows 标准输入。当前 CRLF 摘要与 [353 版](#smb-scope-353)包内实测一致。
- [实机脚本](../../Tests/Deployment/WindowsSharePreviewLiveChecks.ps1)提交 `3f8c8d0da`。在没有普通共享和平台安装的 Windows 11 Home 隔离机上用 PowerShell 7 运行，传入 `-ProbePath` 指向上述 SSH 脚本、`-LocalReaderPath` 指向上述 C# 文件，同时指定 `-ConfirmIsolatedMachine -CheckWindowsPowerShell`。夹具现场编译本机读取类。Windows PowerShell 5.1 直接加载测试脚本被执行策略拒绝，未更改策略。随后由夹具创建临时共享，使用与桌面 SSH 相同的 `powershell.exe -NoLogo -NoProfile -NonInteractive -Command -` 方式只读检查。
- 各验一次持久和临时隐藏共享。程序根子目录只命中程序根，数据根只命中数据根，同名前缀相邻目录均未命中。六种组合单独检查活动来源，再检查与注册表合并后的结果。个人模式跳过系统共享，未做 WindowsUser 安装。清理后无普通共享和探针目录，LanmanServer 运行。
- 本轮核对的是实机读取组件及本机四模式判定。没有从桌面界面经 SSH 发起远端卸载，未验证集群或超过 256 个活动条目的场景。物理别名仍交由实际卸载器核实，未授予 SMB 删除权。

| 本地记录 | SHA-256 |
| --- | --- |
| smb355-build.log | `9f916927355d33b5b5bff472c6fa16a647f778c850f25a679647e2ac7c137e5a` |
| smb355-preview.log | `924d7ff7f2322c5c53216479d407e904a1e5b42073ce3c59337426a996e92f80` |
| smb355-fixed-build.log | `42deaa6cfe11519458a6c1abc87a93ede6607ff186adaa335b0ba86bdf0a51de` |
| smb355-fixed-preview.log | `79d65839b9646f37661370fbd8f96efc5d6d0964f2c7f5c248752eb698c8d108` |
| smb355-final-build.log | `d0b30b8ede2a56d9cc009ff85a7bda6496fc3677e85f3d4a6e2c345cdbababdd` |
| smb355-final-preview.log | `1b1c16a60c7f0f262f53d85fa37932ee50db6a85d65a8fead467fccebbe6d275` |
| smb355-stage.log | `3e202194a4f31e7b770d7b4fcff44ed6aa6edb0f67ccceca12a263306ba5f479` |
| smb355-live.log | `1e377e5047e869c00f468bbbaa6828ec6b2ad4a2bd11f4b608d1088f0c468b7f` |
| smb355-live51.log | `d42a2c9c81b798e6ac29bc9ac89e9af73373981e645e6b00ab6601e5baddda28` |
| smb355-stdin.log | `f8bc22f46c3755e0b45e4d38abd47411ac63903302c82d3458bd4c2aaf11349d` |
| smb355-stdin-live.log | `564d8ec160f64b2ed072bd9b1ce83693cb74cf1bb7bb735e3e4b86b7bcde6abf` |
| smb355-clean.log | `9054eff5ef87280797119dcd022bb697bb343d5fb859c4b1494a0a9f7a6babc8` |

<a id="smb-generation-356"></a>
### 356 版 · Windows 系统版 SMB 同名重建与评审失效

[Helper 取证](../../RelaxKonOS.PrivilegedHelper/WindowsShareRegistry.cs)提交 `8d0995feb`，[系统验收](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)提交 `1807a19e5`。LocalSystem Helper 变更需要重新部署完整 win-x64 包 `0.3.0-dev.stateless356`，SHA-256 为 `367e9c17304e915d3fc7a415915459bc4a206c7cc3e610961244d71830383915`。隔离 Windows 11 Home 虚拟机仅监听回环 18556，开启 Guardian。

同名同路径测试共享先删除再重建，注册表中的共享定义和观察到的 MSFT_SmbShare 属性相同，Win32_Share 没有安装时间。此次短时间窗口内四个 SMBServer 日志均未找到匹配项。两轮原生创建、读取、改备注和删除中，Shares 和 Security 项的最后写入时间在重建时改变，单纯读取不变。改备注时只观察到 Shares 时间变化。

- 首次安装 `rki-42c595e4fc3b8ae5dca2997012c6bf90` 通过旧创建评审拒绝与目录替换检查。先做回环访问后，重建前置检查失败，未逐项定位触发条件。清理测试对象与账号，清空计划 `uplan-4ab49ec516d34ad4b27d10e567b12d2c` 通过。复测把重建检查放到回环访问前，保留零连接要求。
- 第二次安装 `rki-16d446c91f84639a6fec62667a66c6f6`。预览后临时占用再释放名称，旧创建 `baf98e9b-a559-42c4-bb15-3f37ad2a3231` 被拒。经授权新建并改备注后，先验证原路径更换目录使评审失效，复原后又在原目录删除并重建相同共享。重建前重复预览的标识稳定，重建后资源和权限修订相同。旧备注 `ae67e033-8e1e-4b1d-824a-1c04d5e4a1d4` 和权限 `ad2b57e0-82eb-461e-889c-a7fe5a77d752` 均被拒。三项旧请求均返回 409，按操作号查询均为 404，无未决项。
- 重新评审后允许读写再恢复只读，实际回环访问及回执重查通过。同账号第二会话取得控制权，旧会话只读。删除定义及显式移除 SMB 组件被阻止。清空计划 `uplan-36bd28c04b854bbb861dc0f2c92bd443` 完成六步。LanmanServer 进程、共享描述符、目录权限和标记文件未变。重装 `rki-3b1779df9d155fd39c281ac583562219` 发现外部共享，修订相同，归属 noRecord，旧回执不可见且原文件可读。清理测试对象、账号和配置文件。复用该安装进行下一轮防火墙修复前比对后，最终计划 `uplan-6ece373d60a343549ecce0c21106a8e6` 完成六步，清除平台及测试暂存目录。

Helper 和测试项目带警告编译，SMB 样本、文件服务及模块边界回归通过。时间戳对整组共享生效，可能使无关评审失效。最后检查与写入之间仍存在竞争，重新评审也无法证明原共享始终存在。Windows 共享删除保持阻断。本轮未测 Windows Server、个人版和移动端。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win356.log | `941fa924d1087e2294b2fb16bb022ef21a56907fc17207ea867e3b1771538d11` |
| smb356-clean.log | `b034fc74751805f4b58d047a6055756e78fdc5cbd0bc41ba3bbbec37ff89729d` |
| smb356-file-services.log | `e78400186adbc17cc457ff1ffd6fd30edfaf4c7642cc1123f90fbee89e7e2428` |
| smb356-generation.log | `7dbafcd049c8cedb8c1f71c2541d1d936f21229225085c401fce129b1ffbe117` |
| smb356-install.log | `85617346b28a3c1f6c9fac91f6146d114aac2803f7c5f09b880bea627c32d8b1` |
| smb356-install2.log | `fba7b4a1c49ff00ee99cc0a711ddd2826ef888452a8ea47faf081f4ae9010679` |
| smb356-live.log | `0a1621e979dfc0f11a6d223139784b6c7a7aa355cb8f1aae400ea03082e40c85` |
| smb356-live2.log | `a7e2b19f08a1d975188d18fc370d2132f7b5a263ebe6b45068c3f95ceacf9c49` |
| smb356-module-boundary-milestones.log | `37f478c69af0479de4c8ce50b072ef8c9ab63391af5a2d2e2865344e37c8f61a` |
| smb356-RelaxKonOS.PrivilegedHelper.log | `b723840a0a483350a7db24710ebd31b8200d85fbddd78d62f55949db59316337` |
| smb356-RelaxKonOS.Server.Tests.log | `8295ac08b20100a23d357dee7c669b56d706c79694714b3b9024301c05569e05` |
| smb356-reset1.log | `96af29c81667628c290f9e436f839fe1fc1907a74aa059dcd21c0013392e483f` |
| smb356-script.log | `e5b9ccaeaf11377ce932ec725bb1ee686fd933efa34f001b09a7fceca738c1ee` |
| smb356-script2.log | `e5b9ccaeaf11377ce932ec725bb1ee686fd933efa34f001b09a7fceca738c1ee` |
| smb356-smb-samples.log | `f9bdaabd53b6b9b145ec658099347a492006e4d5a08ea90cc399f4f18c8a95b1` |
| smb356-stage.log | `21bc39ed3b58034b4fb299b6030683ecd90b94c60229cae7e3e5e7cb9c4f041d` |
| smb356-stamp.log | `be74a88134501e2a61b64199f91e9bb710558f8e23ff04ca87fd3902f94dcd9e` |

<a id="firewall-profiles-357"></a>
### 357 版 · Windows 系统版防火墙原生读取与交接

[Helper 读取](../../RelaxKonOS.PrivilegedHelper/WindowsFirewallObservation.cs)与 [Core 策略](../../RelaxKonOS.Server/Firewall/FirewallPolicyReview.cs)提交 `20ee85a59`，两处均在可独立更新的执行模块之外，重新发布完整 win-x64 包 `0.3.0-dev.stateless357`，SHA-256 为 `1e6e78bbd1362d756d3be4c7810c4d7b1b6e5336f2bc9dc84cd7c5fd81289ce7`。安装 `rki-e62198c1cb62d54bfb4804e8b9d80279` 在 Windows 11 Home 隔离虚拟机回环端口 18557 运行，六个服务启动。复测使用提交 `77738b034` 的[系统脚本](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)，指定 `-ExerciseFirewallObservation`、`-ExpectedInstallationId` 和 `-ConfirmMachineChanges`，调用[原生比对](../../Tests/Deployment/WindowsFirewallObservation.ps1)。使用同一临时管理员的两个登录会话，未调用防火墙写接口。

| 阶段 | 结果 |
| --- | --- |
| 356 版重装后首次实测与追加计数复测 | 两次均未通过配置文件核对。原生与 HTTP 均有 491 条规则，八个来源，三个配置文件。原生 InstanceID 带提供程序前缀，传给只认配置文件名称的 Core 后显示未知。Windows 的配置文件启用枚举为 0 关闭、1 启用、2 未配置。此前将 0 显示为未知、2 显示为关闭。 |
| 357 版读取 | 改用配置文件 Name，单条规则仍按 InstanceID 关联。未登录两路读取均为 401。登录后 491 条规则与原生数量一致，域启用、专用和公用关闭，三者默认入站及出站动作未配置，均与 Get-NetFirewallProfile 逐项一致。成功响应检查 no-store。 |
| 证据和权限 | 原生六类过滤表各有 491 个唯一标识。地址和端口部分字段为空，两来源报告 unmatched_filter。部分覆盖不签发修订，使用占位修订的创建预览返回 409，策略预览报告 incomplete_policy，无评审票据。第二会话引用与第一会话不重叠，同一创建请求仍为 409。旧会话继续读取，规则和策略预览均返回 403，Core 进程不变。没有可供复验的有效旧票据。 |
| 清理 | 临时账号与配置文件清除，最终计划 `uplan-5fc9dbee58b9493f81ec244936fe2fd1` 完成六步，平台数据最后移除，测试服务、安装和暂存目录已清除。 |

Helper 和测试项目带警告编译。开发机非管理员读取 778 条规则，仅应用和服务过滤表可读，三个配置文件识别成功。初版测试将缺字段和未配置预期成同一阻断原因，按实际契约区分 incomplete_policy 和 unsupported_profile 后通过。Windows 原生读取、防火墙只读 IPC、观察授权与 HTTP、评审中断恢复和模块边界通过。本轮没有实测 Windows 个人版、客户端界面或跨设备交接，不证明原生写入、默认策略生效或流量结果。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win357.log | `6e3311afbda9b5205a312b70d444938f60793714d64fa1afcda6dbe1c765ebf8` |
| fw357-cim.log | `b4e1436eaef20ec8560884bd33cc5840f54103f34c1fbb25b67d1487ebc577e5` |
| fw357-clean.log | `7d91b011b2db68e7d474cad8a657d4d69dfc25b51d2aaff42c3c99ccde48fe6f` |
| fw357-enum.log | `789be5176f224746154a4562970ad48b5a24b5bc78d3144029f414d2a40903dd` |
| fw357-fields.log | `f57b1aa3c1df8b6533576ae7f81b2484cb3bff11304222f91835e95bfcf064e1` |
| fw357-firewall-read.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| fw357-fw1.log | `1b3a1b3352f589a0a9dd9ba4e6407998e562914c40101d224dc8eda2506c961b` |
| fw357-fw2.log | `08db7ef9f265c83ae72a524299a574f0dba683c5b3c298c0e49c38d8b2a12156` |
| fw357-fw3.log | `fc9a08ca0ff199b40ed324a970be0872fb210168cbce09118fcb3d59c8492bb5` |
| fw357-install.log | `2ad16975e5ef29503af74fab9a648fee9367f92b201417ebaa956f2d3bbc3e98` |
| fw357-observations.log | `3e50713bee2a7c2ea4147f5f07ac31d6ed1e1da96f2d723cad3bdab28b78c91d` |
| fw357-progress.log | `56ab7b2dd49714244b6d5ee906da9b963f40a00402059f8f9f856ce62a22de29` |
| fw357-RelaxKonOS.PrivilegedHelper.log | `504ef14f213c5ecff07459368fe7247e4cb22c96607d2142db71c6b1c4b279cd` |
| fw357-RelaxKonOS.Server.Tests.log | `719d1984e0ae7f8fc850d54fe3d8f3d9c1cbc508903c08b33a1339013da9946a` |
| fw357-retry-firewall-reviewed-recovery.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| fw357-retry-module-boundary-milestones.log | `d2e02af3993aec8f5eb0f2e3137c15177c0720592c6adf9a9d976a2fcf4d66c2` |
| fw357-retry-observations.log | `d453ba1cb6b5f7ef06141f635bdebdc278d6b6bcc9096324b61f47f9d48712b7` |
| fw357-retry-RelaxKonOS.Server.Tests.log | `8c468da9c92d55fa2ec5c35d3589f99ff1a8c2ba4585a08d2d8cc6dabc1a0b22` |
| fw357-stage.log | `f821280a95bda9d50f9a4dd6c0849d2434dab5419acde48a12e11c28505df75b` |
| fw357-stage2.log | `f821280a95bda9d50f9a4dd6c0849d2434dab5419acde48a12e11c28505df75b` |
| fw357-stage3.log | `ad23055dbb86cf96b859e26e358c49e14f50fc9aaa1661a27d37f009652d2962` |
| fw357-windows-firewall.log | `ec51e453b8af510c273c676976ba862c2c2e2027dcf3bd4ce4e737b8bc6392ec` |

<a id="firewall-ranges-358"></a>
### 358 版 · Windows 防火墙过滤范围和双会话评审

[原生读取](../../RelaxKonOS.PrivilegedHelper/WindowsFirewallObservation.cs)和 [Core 观察](../../RelaxKonOS.Server/Firewall/FirewallRuleObservation.cs)提交 `e09e7f6f8`，两者均在独立执行模块之外，发布完整 win-x64 系统包 `0.3.0-dev.stateless358`，SHA-256 为 `9a9359f83b6bb2dc030b82fced066ff0c82844070cba0aff04a27a4c1083f1f4`。Windows 11 Home 隔离虚拟机安装 `rki-a6be518516e4a7de7733a6338b32f4a6`，六个服务运行，监听回环端口 18558。使用 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 的 `-ExerciseFirewallObservation`、指定安装号与 `-ConfirmMachineChanges`，运行 [66d15c2bb 的逐项比对](../../Tests/Deployment/WindowsFirewallObservation.ps1)。

- 357 版记录的部分覆盖在本机可以定位到已匹配行内的空值。通过与 Helper 同样的 System.Management 读取，端口本地、端口远端、地址本地、地址远端、接口别名的字符串数组属性分别有 252、412、489、307、491 个空值。逐行对照 NetSecurity，全部显示 Any。远端动态关键字在 491 条规则中都是空数组。此映射仅适用于已确认类型、成功唯一关联的五个字段，缺表、关联失败或异常数组不能签发修订。
- 358 版使用真实登录和服务管道，八个来源报告完整，逐条按原生标识排序对照，491 个协议与 2455 项范围均相符。三个网络配置的启用状态与默认动作仍与系统一致。491 条规则的端口否定标志均未知，已有规则不可编辑，移除预览含 `unsupported_scope`。创建预览返回 `evidence_unavailable`，策略预览返回 `unsupported_profile`，都没有授权票据。
- 第二会话取得不同规则引用和集合修订。复用第一次创建请求返回 409，用新修订和旧目标请求移除预览同样返回 409。第一会话仍可读，两个预览均返回 403，Core 进程保持。移除临时账号及其配置文件，清空计划 `uplan-f45ad8e502c3403f97dbb65e643e950e` 六步通过，无残留测试服务、安装或暂存目录。
- 开发机普通权限下读取 778 条规则，仅应用和服务表可读，仍按部分覆盖处理。编译有警告。原生读取、只读接口、观察授权、进程中断恢复及模块边界回归通过。桌面提交 `9b73e5c88` 通过防火墙专项，核对明确排除、未知排除与缺失范围。
- [Android 客户端](../../Client/RelaxKonOS.Client.Android/docs/features/Firewall.md)提交 `39d8543f1`，34 项单元测试通过。API 37 只读手机模拟器以独立验收包验证两项规则展示，再执行包含这两项的 16 项 Compose 交互测试，全部通过。测试使用隔离网关，无真实防火墙写入。模拟器已退出。

未覆盖 Windows 系统防火墙实际写入、动态地址实例、Windows 个人版、桌面与移动端直连该虚拟机或实体移动设备。完整观察只表示约定的观察来源与字段可取得，不能据此推断所有原生约束均可编辑或断言流量结果。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win358.log | `e29c251b5dcfeb0323066a8e073054ffca2cbd0bff9b51a0020ee6921a349d23` |
| fw358-android-count.log | `3e8645aa66957c77b78d7d2c63d1c0b5879e536664eb97ffb6668d7a5bebc014` |
| fw358-android.log | `f867ccea50a9eccdbbeefa1836ab49000ce146ed05f7cc114a41e4255f85861f` |
| fw358-android2.log | `864c434c7a7d0c34d57b1439bb539c4cbc7e78d150ad27bbd3fb5bc0e6caa22c` |
| fw358-apks.log | `7075d51eed8367717e89286088fb951339209d938f210aa19ba9cce3c0536314` |
| fw358-app-install.log | `c8a6c322ac5f2532649829f179d69e47f0d660e4e37c8956518312b13d4a7568` |
| fw358-clean.log | `4ad0906f527d19ab90c59b9bd4022418cbf790f0e38f0ce29db5be5f0318a51a` |
| fw358-compose-all.log | `75e55eacf68f044344e74b02009534cef4a83702ba434b590cb0ca0fd84c6be2` |
| fw358-compose.log | `58963130d78ead31ca6682657c5c01117c5045a9c5bf2e3b49f3e0248cd9b44d` |
| fw358-desktop-build.log | `0d9cc6c800e8371c1b0dcc1026b7110f5506962373d68653b62d0ac4b5ca6afd` |
| fw358-desktop.log | `0155b04a8158c368cba0e47e420695586d2dafd4fc9919c8f68006096fe9bd81` |
| fw358-emu-close.log | `4ec38df53f602bdb47da97df5cde3e6995ea6d54814be3596080436f637fba2b` |
| fw358-firewall-read.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| fw358-firewall-reviewed-recovery.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| fw358-install.log | `81b13561190d7083a4e805e7a4648825cfdde451f539ecb98a75110ffa2e9e60` |
| fw358-live.log | `ea787f6ec590e23c734426670aee4adacd7b11210f3f7e32ff9ae2baf8d8181b` |
| fw358-module-boundary-milestones.log | `e9820afa97aa0b829a0a1324fe81ec892cf0708afdeed15305bf1f806e20cc9c` |
| fw358-native.log | `ae8cee0e3a04829b29495d9a2a85f00e24cec3fdbd4fcb5a36be4fd9ecc037c3` |
| fw358-observations.log | `6378c45f719f41b699eb0806610995fc1adae39291356499b04a5fa63f7d1d71` |
| fw358-progress.log | `0690c3b7614a331ea9d9b49f4c5dc0bc3f19c71acf54c8cfbc91f4e0a2f6c8d7` |
| fw358-RelaxKonOS.PrivilegedHelper.log | `2d4983e1fb11d63c0464d5a90e0443087b1883cc857821485ce8443b76affb23` |
| fw358-RelaxKonOS.Server.Tests.log | `cbec5b8eff3de8c53cd96439a0fccb17ac3d3719b084eceec8bfc8cafd69d913` |
| fw358-scope.log | `1032da151b8603cb32affca816797463c92d56e7d2cd26139516e02cb703c36b` |
| fw358-stage.log | `a520ace52cf88e6c7fe290cd762b375dd7f5e24b85fa4f1217b29933ec315f28` |
| fw358-types.log | `6c59703b221bba714b3567b5e7f64561b31ef8f969821b8955944b1d931cbbca` |
| fw358-windows-firewall.log | `ec51e453b8af510c273c676976ba862c2c2e2027dcf3bd4ce4e737b8bc6392ec` |

<a id="firewall-handoff-359"></a>
### 第 359 轮 · Windows 系统版防火墙 HTTPS 直连与双向交接

[桌面 SDK 入口](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/FirewallHandoffChecks.cs)提交 `3a0a2144c`，[交接驱动](../../Tests/Server/windows_firewall_handoff.py)与[复验说明](../applications/RelaxKonOS.Firewall.md#生产-http-与-sdk)提交 `3adf45d78`。本轮只改验收工具及说明。上轮已清空虚拟机，在原 Windows 11 Home 隔离机重新安装 [358 版](#firewall-ranges-358) 的同一个 win-x64 包，SHA-256 为 `9a9359f83b6bb2dc030b82fced066ff0c82844070cba0aff04a27a4c1083f1f4`。安装号 `rki-4f4bf4089fd9a9e2cc9fbbbce5107a66`，六个服务启动。两端经局域网 IP 直连 18559 端口，无端口映射。用已核对的 SSH 主机读取安装证书的公开指纹，桌面和 [Android 仪器测试](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)均在登录前核对自签证书。

| 操作 | 结果 |
| --- | --- |
| 桌面先登录 | 真实临时 Windows 管理员，原生规则 491 条，创建与启停策略评审均未签发票据。桌面测试入口为防火墙授予 SDK 读与管理权限。 |
| Android 接管 | API 37 只读手机模拟器使用生产网关登录同一账号。按规则顺序比较动作、方向、协议、两端地址与端口、接口别名及相应排除标志的摘要，结果一致。两端修订不同。复用桌面修订返回 409，使用当前修订的创建评审返回 evidence_unavailable。未产生本地未决项。 |
| 旧桌面会话 | 仍可读相同范围，创建和已有规则动作均被禁用，规则与策略预览被拒。首次单向验收及第二次双向验收均通过。 |
| 桌面再次登录 | 第二次验收中桌面退出再登录，取得新集合修订和创建预览资格，原 SDK 连接失效。授权依据仍不足。原 Android 会话的规则范围保持一致，两类预览均为 403，无未决项。 |
| 清理 | 两次均核对 Core 进程未更换、测试账号和配置文件已移除。模拟器不保存快照退出。首次合并清理命令超过远程命令长度限制，拆分执行后清空计划 `uplan-a999e7d2769d46a9aa6553bb5d3f5125` 完成六步，平台数据最后移除。核实无服务、安装目录、数据目录或 18559 监听后清理暂存目录。 |

桌面防火墙回归通过，Android 独立调试包与仪器测试包编译通过。Windows 原生写入仍受阻断。本轮未尝试执行或提权，没有验证流量、Windows 个人版、实体手机、完整桌面界面或实体机断电。测试覆盖当前规则集合，未比较未公开的原生身份。

| 本地记录 | SHA-256 |
| --- | --- |
| fw359-apks.log | `334b1e368f5d68a23deb7d70b94c2f776e2ab72e6cc25cfe31b9a21c8a41da8b` |
| fw359-app-install.log | `2fa74703ce0069807a6610cf30418189f9084ad7e01e78ed290a40fe5036d841` |
| fw359-clean.log | `135273ab6b3133e1ab04ea7a956cf9200cba1df56273da1aa196e25d0372dc2d` |
| fw359-desktop-build.log | `b70ac29814a82295c63524441b81b0f95483c74d33417a66361dd67eb11c76c4` |
| fw359-desktop.log | `0155b04a8158c368cba0e47e420695586d2dafd4fc9919c8f68006096fe9bd81` |
| fw359-emu-close.log | `4ec38df53f602bdb47da97df5cde3e6995ea6d54814be3596080436f637fba2b` |
| fw359-final.log | `7ba12d55eaa4a17005e91d0aa03404016aba079c422a065a0ef89ae0de619e43` |
| fw359-install.log | `eb85990456fc2bf93d1b08b2021b15a8a418ad0c2511415ce65dd81f69a64dfa` |
| fw359-live1.log | `1f5552ae1b4890a9748236a44785cb5e5da57b3d427086002651661007fb2371` |
| fw359-live2.log | `4979078ed252294f45bf142ba7d75f83acd63298612b99cc240e3ab2e10f5994` |
| fw359-preflight.log | `e86f7ba86a029272b85d2d4f488906132db560fb88422b4a777c94d52517fb35` |
| fw359-purge.log | `2ea6afd589f576b1336b4cb66cc588d6fc13c561e98736b4c1bffaa4373a323d` |
| fw359-script.log | `e5b9ccaeaf11377ce932ec725bb1ee686fd933efa34f001b09a7fceca738c1ee` |
| fw359-second-apks.log | `63297c47aa9f600fea63aeebfc7b074327d292bdf9360a6fd27e1f911ffc116c` |
| fw359-second-app-install.log | `c92d1ebfd7332701ce6e557e4a949da46dd16b186d7641185d33610727bb198e` |
| fw359-second-desktop-build.log | `2690c574d5454e1fab5acc761ddc06406d2bc406302c626a3464fdc7027b9395` |
| fw359-second-desktop.log | `0155b04a8158c368cba0e47e420695586d2dafd4fc9919c8f68006096fe9bd81` |
| fw359-stage.log | `c999594a008b116d666b5b158dba4cc34a7d0c2c44ac2ab6fe69f796fe35b181` |

<a id="guardian-pending-360"></a>
### 第 360 轮 · Guardian 启动许可、控制器交接与卸载后恢复

[生产代码](../../RelaxKonOS.Guardian.Agent/WorkloadJournal.cs)与[本机检查](../../Tests/Server/RelaxKonOS.Server.Tests/GuardianReadChecks.cs)提交 `c06ff80cc`。原接管和停止路径按 `pending` 字样直接删除记录。若托管进程已领取许可，PID 尚未写回，状态字段误回退可能导致再次开机启动。现由领取和撤销竞争同一份经认证的许可，领取时清除证明并在提交前独占创建运行锁文件。停止与接管均须确认原签发者、运行号、定义、开机标识、重启次数、空运行字段和锁文件缺失。旧待启动行缺少证明时也会拒绝，未添加旧格式入口。

实机脚本提交 `aca7b28d3`。Guardian 的控制器与独立托管进程共同使用新的内部许可，需发布匹配的 Agent，并经实际安装引擎验证服务与卸载。两种系统版都先停止本次创建的负载，观察其退出，在服务离线时使用原运行号、原启动意图及开机标识构造缺失许可的待启动记录。五个请求均返回 `guardian.workload_ledger_unavailable`，包括列表、启动、停止、重启和删除。移除合成记录仅用于还原隔离测试环境，不能据此删除现场未知运行。

| 环境及复验入口 | 结果 |
| --- | --- |
| Windows 开发机独立目录 | Server.Tests 的 `--guardian-read-only` 通过 55 项。`--guardian-agent-live <Agent 路径>` 启动真实子进程，验证已消费许可的记录回退后同批两行和控制器代次均保留，正常接管仍可持续输出并删除。模块边界里程碑、Windows 组件选择、交接和程序发布检查通过。沙箱内 Git Bash 初始化退出码 3221225794，移至沙箱外运行后 3 项配置检查通过。未操作本机个人版安装。 |
| Windows 11 Home 系统版 | win-x64 发行包 SHA-256 为 `d4b1c5be5e53b7b01b19eff4b3ec87091e8a9d86991797c01a483e9b2f00c0da`。[WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 使用 `-Mode windowsSystem -Bundle <解包目录> -ExerciseGuardianPending -ConfirmMachineChanges`。安装 `rki-a6d37ccce43379223402ff39663c8419`，异常运行 `1a2706ca39ce43d5930dfed6eb798154` 保留在第 1 代。复原后第 2 代自动启动新运行，Core PID 7676 不变。另一个负载在控制器从 3500 换为 7444 后仍为 PID 7012，创建时间和日志起点不变，输出继续追加，删除后确认退出。`uplan-684ece5507b449438a06f9f03fc27bd8` 六步完成，最后清空平台数据。核查无服务、进程、安装与数据目录残留，暂存已删除。 |
| Ubuntu 26.04 系统版 | linux-x64 发行包 SHA-256 为 `a8a1dff393a046db2710e7d878b32986125cf9f500a086a1ca05ef23308b1c70`。[私有启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 搭配[服务检查](../../Tests/Deployment/linux_system_guardian_live.py)，参数为 `<systemd-nspawn 路径> <包> <摘要> --guardian-reboot`。两次隔离启动的任务号均为 `77a7a05548354b3885f54f2e662507a2`。同次启动丢失托管进程时拒绝重领，核验退役后恢复一次。开机标识变化后第 3 代转入第 4 代。注入异常后运行号、签发者、代次、实际子进程启动文件不变，复原后第 5 代恰好新增一行。`uplan-e3eb07015f0a40ac80e1de3dc0a160c7` 六步清空，宿主服务 PID 不变。 |
| Ubuntu 系统版另一次独立安装 | 同一私有启动脚本去掉 `--guardian-reboot`。保留 Guardian 时，保留数据的 `uplan-579fdcb3ff1b4aed8ae62e98caaafacc` 四步、清空数据的 `uplan-be72dd9f3c424699af73f35271dd7f26` 五步均完成，原 Agent 和子进程持续心跳，重装后接回。停 Core 期间两条事件只投影一条已解决告警。另测 Guardian 服务重启和主进程 SIGKILL，子进程依次为 5762、5803、5895，两次都换了运行号，复核时均仅最后一个进程存活。不能据此声称服务重启时 PID 连续。 |
| Ubuntu 系统版清空边界 | 12 类 Docker 未决操作、待执行订阅和 PostgreSQL 备份阻止清空，包事务未决时拒绝续期和备份。Core 离线时证书服务完成一次受保护扫描。卸载期间出现未决操作、证书目录替换或台账原地变化均拒绝最终清空，重装原身份成功。最后 `uplan-4913fd5d12fe479cbad3fc8d40c54faa` 六步完成，脚本复核宿主服务 PID 不变，上传目录已清理。 |
| Ubuntu 26.04 个人版 | 同一 linux-x64 包。[独立 HOME 验收](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 使用 `<包> <摘要> true --authenticated`，经[认证入口](../../Tests/Deployment/linux_user_authenticated.py)完成 8 次 PAM 登录。停 Core 后任务心跳与一次性脚本继续，201 次执行后的旧脚本重放没有产生新副作用。强制结束控制器后子进程与加密脱敏日志连续。两个停服期间事件归并为一条已解决告警，保留重装后仍可查。保留数据与清空数据时分别保留独立 Guardian，重装后同一子进程继续运行。另验完整卸载回执 `uplan-7c6717fab4824835abe62c15a928d111` 与 `uplan-28303869e87f4fcaaeebd7d1711020ea`。 |
| Linux 个人版业务和客户端 | 全量清空后安装身份变化，旧会话和工作区失效。外置密钥恢复书签及 Guardian 定义，定义保持停用，显式启动成功。篡改、冲突及跨域恢复被拒绝。设置与 Registry 共享修订，原控制端失去管理权限，注销后读取也被拒绝。终端 PTY 重连、文件编辑旧修订 409、Git 工作树重发现及任务进程身份检查通过。 |
| Windows 个人版 | 此模式无独立 Guardian。本轮未执行需要非管理员桌面及 UAC 的安装和卸载复验。 |

Windows 首次安装 `rki-a707aa13e23a2c71ae9633a2cba61904` 已通过五项拒绝。脚本在 SCM 报告运行时立即读取子进程，因首份运行报告尚未写回而中断。只读核对确认第 2 代已自动运行，PID 2448。按 `uplan-3ec9db3db0824491b2769d54d67f4bd2` 清空，脚本改为最多等 20 秒，再从全新安装复验通过。

未覆盖整个账本连同锁文件一并回退、同次开机未上报 PID 的未知运行自动退役、已脱离进程组的后代及 Windows 整机断电。Ubuntu 的隔离启动不代表宿主断电。个人版未注入待启动异常。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux360.log | `8d5d173cc549ef3f65985d4eab2a27e5d0c46805b4955b7c60c88446c60a415e` |
| build-win360.log | `8888c917fff402f87c60f0190607b7513f4f253c4dd393815dd57f6c33a41bdb` |
| guardian360-build.log | `d1c37d18592064350c2871ca08ae4458aad2bb117e7736df1d2f40abf5bde048` |
| guardian360-checkpoint.log | `33d3ea474e8b98a03d4dfdd95565c109527856133d74facdc61a4fccbca82e9a` |
| guardian360-clean.log | `bf74dbb5e4e532cf4fb32d5cdcbc1d7b9dcc03d2e94c3d03a96112b547509da7` |
| guardian360-config-rerun.log | `10c7d87d949bb519197de3b826c0bfe1a6b3caad1feb92b69a43c5983ab39f5c` |
| guardian360-deployment.log | `11d9f876109fe45695496ba8aba5bc83fc78573b0300a651507b147f10063eb0` |
| guardian360-diagnose.log | `d643ce51334d9fb8aa4a79d36f8e57f96651eff9be00ff0bad40bdb25ba9f15f` |
| guardian360-guardian-agent-live.log | `8b3bff246301e913bdfcdce0e2f0163122745c875b3b87f7f6da900a9adb61e4` |
| guardian360-guardian-read-only.log | `0127b81a41c24496faa0d9297cb0c4496a57903505bdc4a810ef2cacd05b4d4c` |
| guardian360-installed.log | `a20a722d2580cdcc5a6243f8c020754445d0601203528f2e143fc74f8a7a5d69` |
| guardian360-installed2.log | `5b98b5029e44149f0ec816173a2ffde9b6304f76919c6ac99a1ff918df594cee` |
| guardian360-linuxsystem-full.log | `7b7b3ec1a9e60d7bdbd0f8a60333d9853f3e9601d987b1196b217fdfcd9dd3b6` |
| guardian360-linuxsystem.log | `fba5fbdfd0f57022fd1ea05d98812418e60117aecf8b7e880ce46d01a21e31bf` |
| guardian360-linuxuser.log | `deea8468dae521b2527a823787a9d2b4e91fb87022005c258001a0e258bc70c8` |
| guardian360-module-boundary-milestones-only.log | `419a1bf4360fa5350e9dcb2494b92bf994b11325a8a758df62dfa108737b104f` |
| guardian360-preflight.log | `eb6fe3a9e6a2775941d6cb6a6690f4fbb05d60529c2c8bb257203b686846f0c0` |
| guardian360-progress.log | `877094cd93859acf06d993b7e3f4f6a33da262204cc22bdfa699b7a95f29debe` |
| guardian360-retryclean.log | `72f527101cedb4d213b8226d28ec2a7daa92b7b682f5b82c3be64517f1ecc142` |
| guardian360-stage.log | `c65208c394cc355cd6e6d5fd22ad2bd8b206f741ea38cff8af28075e85db8349` |
| guardian360-stage2.log | `ae30551fca7193c151e15b5b145bc4ae8de70656786930e178fd909f8fea3cc2` |
| guardian360-ubuntu-pre.log | `f9aed1681af3799a382997092a51bfaddebd93896ca9220a0d648eb53608d47b` |

<a id="docker-suspension-361"></a>
### 第 361 轮 · Docker 服务仍在运行时的暂停告警和恢复

生产提交 `fe72fe332`。[Helper](../../RelaxKonOS.PrivilegedHelper/DockerExecutionProbe.cs) 和 [Core](../../RelaxKonOS.Server/EventAlerts/DockerAvailabilityMonitor.cs) 通过新的必填状态区分停机、运行和暂停，未保留旧运行标志。受影响的组件包括共享协议、Helper、Core 采样与事件写入，使用完整 linux-x64 Server 包 `0.3.0-dev.stateless361`，SHA-256 为 `4ed641ecbb1f05fb3ac2220517b8d9daf8ebb183bb47daf35a846ec616b73a6a`。本机 Helper、Server.Tests 构建及 `--event-alerts-only`、`--docker-control-only`、`--docker-proxy-only` 和模块边界里程碑通过。额外检查新样本往返、缺失状态与旧标志拒绝、混合线程和不可核验状态打断阈值。

[实机脚本](../../Tests/Server/docker-alert-systemd-live.py)提交 `8eafc0ad0`。在 Ubuntu 26.04 隔离系统执行 [run-squid-systemd-linux.sh](../../Tests/Server/run-squid-systemd-linux.sh) 的 `<systemd-nspawn 路径> <解包目录>/payload/linux docker`。私有网络只含回环接口，Docker 29.8.2 通过独立的激活套接字运行。Core 使用非 root 身份和真实 PAM 会话，周期 5 秒，故障阈值 3 次。告警 `5fd53ff3-d833-4dc3-9966-bae02bb6eb3e`。只有测试客户端连接引擎执行 `GET /_ping`，生产监测只读 systemd 和 procfs。

| 检查点 | 真实操作与观测 |
| --- | --- |
| 0 → 6 | 重跑 [315 版](#docker-heartbeat-315) 的正常停止、异常退出、停服期间独立恢复和完全离线补报。停机期间激活套接字保持监听，未唤醒引擎。重启平台及低于阈值的短暂停机均未重复计数。 |
| 6 → 7 | 核对健康响应后关闭 Core 和 Helper，用进程句柄暂停私有 dockerd。主进程内核状态为 T，API 三秒内无响应。服务仍为 active/running。平台启动后重开原告警，再次重启后无重复。 |
| 7 → 8 | 恢复原进程，测试请求得到 HTTP 200 和 OK。原告警第 4 次恢复。 |
| 8 → 10 | 冻结整个服务，确认 FreezerState 为 frozen，API 超时。解冻后 HTTP 200。数据库与认证 HTTP 一致，共 10 个事件，一个已解决告警，累计 5 次故障。 |

两次暂停和恢复均为 PID 610，服务调用标识 `d6ce13dd29ef45d891247d841fbc688d` 不变。宿主 Docker、Nginx、Squid 的 PID 不变，临时启动和上传目录已清理。

首次验收的告警 `182fb19b-4392-4847-a86e-6c8259be3ff7` 已通过单进程暂停与恢复。私有环境未启动系统消息总线，随后 `systemctl freeze` 失败。验收脚本改为通过私有 PID 1 的 `/run/systemd/private` 调用 `FreezeUnit` 和 `ThawUnit`，使用同一发行包在全新隔离启动中从头复验。

本轮不覆盖可调度进程内部的 API 卡死。仅凭暂停结束后的进程状态也无法证明每次 API 请求都成功。一次暂停若完全发生在监测离线期间，systemd 激活时间不变，无法重建。Windows 和 Linux 个人版未执行此系统服务用例。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux361.log | `2c48a38bf94527634a20bf67696bb749c59ff0ab2907cb20c3dfa1ace7f13b8b` |
| docker361-docker-control.log | `ca98d42ffb19e509987762404e2afd21f0924b613814c9a23a561431c2b16859` |
| docker361-docker-proxy.log | `3c9e4c19a58478293cae67bff1b4383e2ce0e45f38f6dc93f79f43b23ab9f265` |
| docker361-event-alerts.log | `dd06022ecc87595a02516a38a9fe38094ed6bcc361fd121582fed39c620d3d9c` |
| docker361-live.log | `0e20553ba909a410d38c2f8b34a13fd445f21068ffdc2fbcda9f3bde3f806102` |
| docker361-module-boundary-milestones.log | `e938767944378937a74ddf3af8d1e168e5bb2c8303c05f72bcee1e791338fdcf` |
| docker361-RelaxKonOS.PrivilegedHelper.log | `a4d58229e9a39f1f4260950bc0fa8518ec8389c9f88cf60b743feaeaba3b3a14` |
| docker361-RelaxKonOS.Server.Tests.log | `6c2ae6ad6f68baba4d82f7baf4e40bac1ef470dbce54c8b29450e52707c5dfc6` |
| docker361-retest.log | `deb95f35a60abbbfbc8452fe0b94abd0d0c9ead607c2c941ca650fd065099c22` |
| docker361-wire.log | `f2b8c647610d9d2ba0c8f5cca2d3c8aa7003ac6ce32a2f9f2484f5b4d4633cf1` |

<a id="guardian-journals-362"></a>
### 第 362 轮 · Guardian 卸载前复核运行与脚本台账

[生产检查](../../RelaxKonOS.Guardian.Agent/UninstallCheck.cs)及三种卸载器来自 `e798e81bb`，实机异常用例为 `5ad1bc603`，客户端预览为 `3c7155c3d`。改动涉及独立 Agent、部署引擎和客户端的引擎指纹，因此实机使用完整 `0.3.0-dev.stateless362` Server 包。linux-x64 压缩包 SHA-256 为 `91f262bb01b728cf0fd89ec56b245f7bc0b9c236b1ba6920c94f721d12bc1360`，win-x64 为 `d158844a9c7cb0110cd24d861613b62ff6374e9eb95f0f26ad8bc2b0e8d4f03a`。

| 模式与入口 | 观察结果 |
| --- | --- |
| [LinuxUser](../../Tests/Deployment/linux_user_stateless_acceptance.sh) · Ubuntu 普通账户，Guardian 开启，`--authenticated` | 8 次 PAM 校验。运行中暂时清空工作负载清单，移除与保留均被拒绝。变更定义或插入尚未投影到清单的脚本占用也阻止保留，原服务 PID 不变。保留和清空平台数据两次交接均保持 Agent 与同一子进程。控制器强退后 PID 2324910 连续。移除 Guardian 的保留、清空回执分别为 `uplan-6b237bbed71e4d13be824135aa759bd8` 和 `uplan-92faf42fd000415cb3d94813c34ec86a`。 |
| LinuxUser · 登录、恢复与交接 | 清空后新身份拒绝旧令牌、工作区和 Git 引用。外置密钥恢复书签与停用的 Guardian 定义，显式启动成功。拒绝篡改、覆盖和跨域恢复。设置与 Registry 共享修订，控制权转移后旧端保留授权读取，失去管理能力，注销后读取失败。Core 离线时的两条 Guardian 事件归并为一条已解决告警。 |
| [LinuxSystem](../../Tests/Deployment/linux_system_guardian_boot.sh) · Ubuntu 隔离 systemd 启动，默认全量分支 | [实机用例](../../Tests/Deployment/linux_system_guardian_live.py)隐藏运行任务后两种卸载均在停服前被拒绝，变更定义也阻止保留，心跳继续。保留 Guardian 的两次交接 `uplan-448c1de5b17144ceb4031741fa44504b`、`uplan-7325c4aec41440efb90991485a04d4e5` 均接回运行任务。脚本队列强退后原任务标为中断，后继执行一次。独立测试中控制器重启和强退均产生新子进程。两条事件回放后只产生一条已解决告警。最终六步清空 `uplan-6e712f1deaf54444a8b377122139ee98`，宿主原有服务 PID 未变。 |
| [WindowsSystem](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) · Windows 11 Home 隔离虚拟机，`-ExerciseGuardianPending` | 实际运行证明通过。隐藏清单后移除与保留均被拒绝，子进程与服务未退出。异常待启动记录阻止接管。移除测试记录后恢复，控制器强退后子进程 PID 7484 和日志连续。六步清空 `uplan-e7d7a93a1379421099d490cefd3459cf`。 |
| WindowsSystem · `-ExerciseBusinessDataRetention` | 保留重装后安装标识、JWT 和审计身份稳定。书签、订阅、代理、隧道、部署目录及备份清单分别阻止清空。清空后新密钥不同。脚本 `88e30070-1a42-4987-9a60-587bb9bf0145` 跨服务重启和两次交接保留原回执，拒绝改变超时。保留与清空数据交接回执 `uplan-16b5a03bf34141e394a3e36932b299b7`、`uplan-c72a1e00882c4890a06493c5c0ed7143`。本次交接核对已结束脚本，未携带运行中的 Windows 工作负载重装。最终清空 `uplan-ce6873e297414be8945f479b3c3b9fd9`。已确认无残留服务、进程、安装和数据树，暂存目录已移除。 |
| WindowsUser | 此模式不提供 Guardian。未触发个人版安装、卸载或 Helper 的 UAC，仍待非管理员桌面复验。 |

本地 `Server.Tests` 的 `--guardian-read-only` 通过 70 项，`--guardian-agent-live` 和模块边界里程碑通过。首次真实进程测试在旧进程退出后遇到共享冲突，已改为取得独占锁后再移动测试库并限制重试时间。Windows 模拟交接及 5 项挂载范围检查通过。Windows 上跳过的 9 项普通账户范围测试和 1 项 Linux 预览测试已在 Ubuntu 补跑，两组分别通过 9 和 25 项。

`ServerCenter.Tests --uninstall-preview-only` 首轮发现卸载器指纹过期，更新后通过 128 种选项组合、本机 Windows 与两个 SSH 采集器、四种模式的脚本指纹检查。保留 Guardian 时未结束脚本也会阻止预览通过。客户端仅采集清单，不执行远端 Agent，台账异常可能到执行预检时才发现。128 种组合为规则测试，未逐项在四种安装模式执行。未验证整机断电、已脱离的后代、跨版本交接和所有业务数据的组合销毁。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux362.log | `51ba2dd72d201099102f722d0a329456fabedc3c7e5df839594c702dae0622b9` |
| build-win362.log | `7aa9bbb85a0eac7963dc5b0f17ee2ae5c1f9a3ac0bc0f3d29313ed2b6fb05491` |
| guardian362-build.log | `b754e8f14c4883d7ac6f54e79b2decd397b396ca0f8993c9c91fec99dbd0e256` |
| guardian362-checkpoint.log | `31e86f1431d671992ed115fa9e41f6b408fe77eb44acc34dd6a4883ff8c06113` |
| guardian362-clean.log | `bf74dbb5e4e532cf4fb32d5cdcbc1d7b9dcc03d2e94c3d03a96112b547509da7` |
| guardian362-client-final.log | `ab120bf5240571918520703ec75e4b029cf4a7ed509df3286cbe1fb0c4524772` |
| guardian362-client-first.log | `eb6c69ed5eeac8121b60d9269fc4a839d4bc381032d9cc91c1b501f6d7173ee9` |
| guardian362-client.log | `a47884c014e9990da29141dadaa202ab70da37993453025f3f77e6af1a0838c1` |
| guardian362-deployment.log | `b5777c0e497a5ad68e784f27eebabee8c40e8e499e20eae9638dc6a9e30cae0f` |
| guardian362-guardian-agent-live.log | `8b3bff246301e913bdfcdce0e2f0163122745c875b3b87f7f6da900a9adb61e4` |
| guardian362-guardian-read-only.log | `eef0a08e4bec558fb7dd1edd12698e86b543943cfef85256435d013f0237267c` |
| guardian362-installed.log | `64aae7503c47a12465d893ef9aee2af224e8778cb556485e8240e75ab0028edd` |
| guardian362-lease-first.log | `475e86f706cceff107c73ab1e2c0b0f311aafbc2f1075a4e52f07e762433d844` |
| guardian362-linuxsystem-full.log | `d5c3d45b6ad7b3a4569ed7f55d67034bb59624cae317bc0882ae0c85b8cc5c63` |
| guardian362-linuxuser.log | `eb33d93c6a4ced7c2c349200e7787df4f3bc244f6777ae8c125816820a28f608` |
| guardian362-module-boundary-milestones-only.log | `2c61de2e01fba81a2269474508d2b62e908db8853b385297cdc41752998ee9e0` |
| guardian362-preview.log | `89c7ba5471ef42f346bc8540bf782ca44307a414d210f485ec70c4ca89e0689f` |
| guardian362-scope.log | `669f92fc2a21c8496d5af7ab202c6d5617e3e3f039f9edd9e46976ce36f0d815` |
| guardian362-stage.log | `c93c350904951294528724ba4effaa25ed708d3edcea8995cf63f4e2969daf7a` |
| guardian362-status.log | `b3ac0d7bd11538885a0acaba7968a49212f9a9b5a11e3d1c746a40c0db8744cb` |
| guardian362-ubuntu-preview.log | `8f4023b135a1d502bc28095c01017671f3c5b3856eebb4ad637b94f21c3ab890` |
| guardian362-wfull.log | `ed64bf523636e6d5f1344a3dec510e1f1c6a098e755e0b1bf25eef6a02e4b91f` |
| guardian362-wprogress.log | `3ff774f2aea0e066271b7ce19e365e32e9bfcc29092c03c71af60107f71a3f90` |
| guardian362-wprogress2.log | `22f3f21274c3bf4bda65ee8a7f6e7586fc527538b19e1f150f92410bf6ecde34` |
| guardian362-wprogress3.log | `01eb69863674f139a81ef6fcc8389c566c8443bfa1e0b4a469c6f893a8c1fade` |
| guardian362-wprogress4.log | `cce38fbf5bf68ac19d4cdf98ca245412b14002938f7e4eb185ace7a061299ff4` |

<a id="guardian-live-363"></a>
### 第 363 轮 · Windows 系统版携带运行任务卸载和重装

Windows 11 Home 独立虚拟机，复用[第 362 轮](#guardian-journals-362)相同 SHA-256 的 win-x64 发布包。仅变更[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，提交 `229481cbf`，本机脚本 SHA-256 为 `b2a20702185e2d1b473e57c3894d10d4998c78f51f3c4e0894b4a46ff669917b`。在全新隔离环境运行 `-Mode windowsSystem -Bundle <解压根目录> -ExerciseGuardianHandoff -ConfirmMachineChanges`。工作负载为只访问本机的系统程序，禁用开机启动和失败重启。

| 平台操作 | 执行回执 | 结果 |
| --- | --- | --- |
| 保留数据并保留 Guardian | `uplan-60018f8f449848c486a3a08f20a555c3` | 四阶段完成，平台移除和原身份重装后均有新输出 |
| 清空数据并保留 Guardian | `uplan-abfdb72e67f54ca589632e71bd28a1a4` | 五阶段完成，平台移除和新身份重装后均有新输出 |
| 退役任务并清空测试安装 | `uplan-044ee7240d8f441eaefae8b98a77feee` | 原进程退出，运行表为空。六阶段完成，无服务、程序、数据树和暂存目录残留 |

四个检查点均核对独立服务 PID、配置摘要、子进程 PID 92 及创建时间、运行号 `272ae6c930f642279233c160ce26c6e5`、启动周期和控制器代次 2。脚本 `dd306582-4ca3-4576-af42-7ad1914a254d` 的执行回执始终可查，修改超时后重复提交被拒绝。测试只验证检查点有新输出，未逐行比对全部日志。未做断电、跨版本接管和 Windows 个人版 UAC 验收。

#### 本地日志复核

第 363 轮从仓库根目录运行 `python Tests/Deployment/verify_stateless_evidence.py --since windows-expiry-stream-308` 核对了第 308 至 363 轮共 530 项日志摘要。该参数一直检查到表尾。从第 363 轮开始可传 `--since guardian-live-363`。校验器读取表格首列指定的日志并比较 SHA-256，不输出日志内容。它不核验正文中的压缩包摘要或复现历史设备状态。

第 363 轮使用 `--all` 检查全表时，当时的工作区有 181 份早期日志缺失，返回非零并列出文件名和行号。可找到的 1,004 份全部匹配。早期缺失项只能参考原记录，不能据此重新确认原始结果。

| 本地记录 | SHA-256 |
| --- | --- |
| guardian363-clean.log | `bf74dbb5e4e532cf4fb32d5cdcbc1d7b9dcc03d2e94c3d03a96112b547509da7` |
| guardian363-live.log | `d362c283176c23ea2795c244a65ded9feaa1290294e1290a96646a84ac68db32` |
| guardian363-progress.log | `bb0645c49aea1e4a99b7f48bcbdfe029837f7dc283f7b84665a72367f5ffeb65` |
| guardian363-progress2.log | `6bd33c4e38b3046ed0c07db307161667e516a019bde2d93826cc3290963de84d` |
| guardian363-script.log | `ae30551fca7193c151e15b5b145bc4ae8de70656786930e178fd909f8fea3cc2` |
| guardian363-stage.log | `4a97ffdfd507c8aae968c40aaa5e7d8c0d0c7b9fd0e2c4c712577c6110e0b12b` |

<a id="docker-info-364"></a>
### 第 364 轮 · Docker 引擎信息超时与服务状态分开恢复

生产与客户端提交 `17526e603`。Linux 系统版在[已授权的本机引擎读取](../../RelaxKonOS.Server/Docker/LocalDockerInventoryReader.cs)中核实连接对端，向[独立观察者](../../RelaxKonOS.Server/EventAlerts/DockerApiHealth.cs)报告结果。涉及 Core 模块注册、原生资源授权和事件库，共同使用完整 linux-x64 Server 包 `0.3.0-dev.stateless364`，SHA-256 为 `c39bb831bcaa4cc281e54fe8074d18fd9e761004bee136061db61d44dce99616`。

[启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)使用 `<systemd-nspawn> <解压后的 payload/linux> docker api`。提交 `193e64498` 的[验收用例](../../Tests/Server/docker-api-systemd-live.py)只在 Ubuntu 的独立 systemd 和回环网络中执行。为此次测试的非 root Core 提供隔离引擎的 docker 组权限，在真实 dockerd 的本地授权插件中延迟 `GET /v1.47/info`，通过 PAM 登录，调用 `GET /api/v1.0/docker/inventory`。未更改宿主机组权限。测试结束后宿主 Nginx、Squid 和 Docker 的 PID 未变，上传与实例均已清理。

| 范围 | 核实结果 |
| --- | --- |
| LinuxSystem · Docker | 首次测试插件匹配字段大小写有误，未延迟，库存接口返回 200，该次失败。核实字段为 `RequestUri` 后复验通过。最终用例中首次正常读取建立基线，读取过程中客户端断开，等待 19 秒仍无告警。另两次授权读取各 15.1 秒后返回 503，期间 `/_ping` 均返回 200，dockerd PID 83 未变。 |
| LinuxSystem · EventAlerts | 连续两次超时之间重启 Core 和 Helper。重启后两个服务采样周期未误关闭。两次超时共用告警 `bee051cc-43b0-4fea-8d89-7885d392aca8`，计数为一。随后两次正常库存读取只记录一次恢复。检查点从 0 到 1 再到 2。没有服务停机事件、引擎 ID 或响应正文进入告警证据。 |
| 桌面与 Android | Avalonia 无窗口三语渲染和搜索通过。Android 36 项单元测试通过，API 36 只读模拟器通过一项 Compose 告警列表和详情操作入口测试，退出后已关闭模拟器。界面测试使用本地样本，未在实体机或两端连接本次隔离实例复验。 |
| 本地服务端 | 事件中心、观察权限、Docker 原生观察、资源接口、控制与代理、模块边界里程碑均通过。另验并发请求、服务与 API 的独立基线及恢复。 |

没有主动探测。未获得本机套接字访问权、首次有效基线之前、没有授权读取或仅其他 API 阻塞时，不能据此判断引擎信息超时。Windows 两种模式及 Linux 个人版不注册此观察者。本轮未覆盖整机断电。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux364.log | `1a6de48b024e956a0d62489d0cfaad35a8fecd812e87c12aab6797af5c9a7d8a` |
| docker364-android-final.log | `d665d4a7d0b065544c48297a7a388a6330e9fd9fcca856acab64c1b91b936001` |
| docker364-android.log | `86337c5c31890df06c8c1913de315b5f13d7d66664fbaa4d12edfb86aa300bbc` |
| docker364-build.log | `86310347db4674c4db9458e8d15f546f92595441b90819932dabee3505ee909d` |
| docker364-compose.log | `1bd5ca35e72c26a25de3d74d143aa3b17435ce2eb0b4180d20e225b98ccb8a8b` |
| docker364-desktop.log | `acf90112eccd6f7d4b8e24d2ecd18451feb40a93f237e0804573b291732a0e8c` |
| docker364-device.log | `2060012abd49cc3ef163fdcff656ba78ce11ce17581a482eca57f8f7c8c5e9a1` |
| docker364-docker-control-only.log | `ca98d42ffb19e509987762404e2afd21f0924b613814c9a23a561431c2b16859` |
| docker364-docker-observation-only.log | `0455b2d8b832e02f8eb551e1f95202d2a6c6d8a0a15a842b09ecac610dd064bd` |
| docker364-docker-proxy-only.log | `3c9e4c19a58478293cae67bff1b4383e2ce0e45f38f6dc93f79f43b23ab9f265` |
| docker364-docker-resources-only.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` |
| docker364-event-alerts-only.log | `dd25b5e225fb8269ebb59ea97fc145b935c49cd759eff65d4d1628ffa11948be` |
| docker364-module-boundary-milestones-only.log | `b571a7484babd6e9ad7d7d0fc1756977111328544b5fb0610509137f191e9dfc` |
| docker364-observations-only.log | `2fa7cb391d77a3c74492fff12eda4d21035d07f96e36995947025567cc46bacc` |
| docker364-recheck-build.log | `0de7be82d28f466166f4df79502fe39a04e7a98851116ec9f9f5e4301964f1fa` |
| docker364-recheck-docker-control-only.log | `ca98d42ffb19e509987762404e2afd21f0924b613814c9a23a561431c2b16859` |
| docker364-recheck-docker-proxy-only.log | `3c9e4c19a58478293cae67bff1b4383e2ce0e45f38f6dc93f79f43b23ab9f265` |
| docker364-recheck-event-alerts-only.log | `e97c7ac922fcb3d05b3ac4101d10963b4be443a5321570d84f0bb341dcf78b9c` |
| docker364-recheck-module-boundary-milestones-only.log | `39515e1095fd50590cc78541fe44f70db85e9b78335ad447a450fa68852693e9` |
| docker364-systemd-final.log | `0d3178ce80228cedda98fb544af8d593ff66cbee3f1ffa450233a331db74a212` |
| docker364-systemd.log | `9b93d930cf28a4b0d4175a6fe0e4a0e20ae9fcfdcce07bb85bc09e943c00322e` |
| docker364-systemd2.log | `228591261ce4295c643eeb02ea11458ddcbdeb60476a3440b6358bce715d2d37` |
| docker364-testcounts.log | `6acd8b52d51b855b3ba6320554affca293f7853f9381caa96c3652f0b1565097` |

<a id="firewall-receipt-365"></a>
### 第 365 轮 · Windows 系统版自动防火墙规则的共享与释放

提交 `294765f64`。仅调整部署器和客户端信任摘要。[实机脚本](../../Tests/Deployment/WindowsFirewallOwnershipLive.ps1)从[生成的启动器](../../deployment/launcher/RelaxKonOS-Deploy.ps1)加载实际函数，在 Windows 11 Home 空闲虚拟机运行。未安装 Core 或 Helper。可在同样的空白环境中用 `-Launcher <启动器路径> -TestMachine <虚拟机名>` 复核。使用绑定但不监听的随机端口，未改全局策略或当前网络。

| 检查 | WindowsSystem 结果 |
| --- | --- |
| 配置与归属 | 活动 Public 防火墙关闭，入口跳过写入。未接入的 Domain 规则和 Domain、Private 联合范围经 PersistentStore 校验。重复申请幂等，两个安装依次释放，最后一份引用释放才删除。同显示名外部规则保留。 |
| 错位和漂移 | 原生摘要有效时，改写台账网络范围、把记录移到另一端口均拒绝申请与释放。重复对象、非规范字段及注册表类型、重复键和无效引用阻止释放。实际地址过滤器漂移阻止申请和释放。 |
| 中断与竞争 | 用例在读取真实端口过滤器时注入第二个引用，释放被拒绝且新记录和规则保留。模拟 creating 未决、台账缺失及 removing 仍有对象时均未删除原生对象。对象已由测试移除时才核销 removing。 |
| 复验及清理 | PowerShell 7 和 Windows PowerShell 5.1 各通过 10 项。5.1 首次运行被默认执行策略阻止，随后仅在测试进程使用 RemoteSigned。结束后规则组、台账、服务及上传目录均为空或不存在，三种网络策略与初始值相同。桌面卸载预检、四种模式摘要、Windows 与 Linux 部署器选择测试和生成一致性通过。 |

本轮覆盖自动规则生产函数。检查与修改之间仍有竞争窗口，未验实际流量、断连恢复、应用内任意规则写入、全局策略或 WindowsUser 专属 Helper。

| 本地记录 | SHA-256 |
| --- | --- |
| fw365-choice.log | `d660ad2ca508c017b172de2fb893b778dd545bbd31baefb2fb81c7e264f4ac70` |
| fw365-client.log | `8f1bc264df0e567279776e0fdd8b12e1c678a38627af37c51b568ac439804069` |
| fw365-live.log | `49a7d5fa713fc2d16e1f3943de719a1faf109d3531614f1ffcda1785a9436fea` |
| fw365-post.log | `6156671ab83164f83830990651916c516e139a14f8ba567606a8e899296a0102` |
| fw365-pre.log | `e1e1e76ee6c0601188ce78128ddf0d088a71d77589b1e5a98e495ba2bc2bf3b2` |
| fw365-ps51.log | `e8d8c36483dbdd11e36603c72b679c477727fd5f9c2ac65fbc5dee610fae31f6` |
| fw365-ps51local.log | `49a7d5fa713fc2d16e1f3943de719a1faf109d3531614f1ffcda1785a9436fea` |
| fw365-stage.log | `dd4dff9cff595b2e7e278ee75c6a4f85961315c129250df2997731410b7b332a` |

<a id="docker-inventory-366"></a>
### 第 366 轮 · Linux 系统版 Docker 资源清单和引擎信息分别恢复

生产端与客户端提交 `e43add3bf`，实机用例提交 `20ade69b3`。Core 的 Docker 路由注册、原生读取和事件库同时变化，使用完整 linux-x64 Server 包 `0.3.0-dev.stateless366`，SHA-256 为 `d86a7de60264b88feb2d327df1a127467f6a370a5f3394aa7ab4fcb3d885a886`。两次 Docker 与一次 UFW 测试各用独立的 Ubuntu systemd-nspawn 实例，使用 PAM、非 root Core 和 Helper。每次均复查宿主 Nginx、Squid 和 Docker 服务存活且 PID 不变，清理实例与上传文件。

[Docker 用例](../../Tests/Server/docker-api-systemd-live.py)使用[启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)的 `<systemd-nspawn> <解压后的 payload/linux> docker api` 参数。仅在隔离系统内允许 Core 访问本机套接字，用授权插件延迟指定的真实 Engine API 请求。先验证网络列表，再在新实例运行全部列表。

| 检查 | 最终实例结果 |
| --- | --- |
| 引擎信息 | 调用端断开未报超时。两次 15.1 秒超时之间重启 Core 与 Helper，告警 `ea36553c-87ff-4970-a73f-d9204ff3c4e8` 的计数保持为一。完整读取后恢复一次。 |
| 资源列表 | 网络 15.1 秒，重启后网络 15.3 秒、容器 15.1 秒、镜像 15.2 秒、卷 15.1 秒。引擎信息和 ping 成功，dockerd PID 82 没有变化。五次清单 HTTP 200 的资源状态均为 `unavailable`，只产生一条告警 `93c550a0-66ba-4bcf-872d-3502cb2a92c0`。 |
| 解除条件 | 随后拒绝网络列表读取，清单状态变成 `partial`，告警保持打开。再完整读取两次只有一次恢复。清单检查点依次为 0、1、2，引擎信息告警未重新打开，未报服务停机。 |
| 两端显示 | 桌面中英日三语渲染及独立筛选通过。Android 36 个单元测试和只读模拟器两个 Compose 详情用例通过，模拟器已退出。界面使用样本，未直连本次实例，未验实体机。 |

生产证据限于 Linux 系统版已授权的本机读取。无完整基线、未发起读取、无法确认本机进程、其他独立命令卡住时没有清单超时结论。Windows 两种模式和 Linux 个人版不启用此观察。

<a id="ufw-control-366"></a>
### 第 366 轮 · Linux 系统版 UFW 管理端口与进程中断

[UFW 用例](../../Tests/Server/ufw-systemd-live.py)使用同包及上述启动脚本的 `<systemd-nspawn> <解压后的 payload/linux> ufw` 参数。独立对端通过虚拟网卡访问 Core 实际监听，保留回环控制端。未操作宿主机防火墙。

- 旧状态路由与十二个旧 Helper 指令不可用。无执行授权不能派发，外部插入规则后旧修订失效。单条 TCP 规则经评审、提权后新增、改动作、移除，重复请求取得同一回执。
- 移除管理端口规则后，对端探测失败触发独立恢复，原生文件与规则顺序复原，重启后仍可回查。再次移除，在原生写入后终止测试 Core 和 Helper。两者停机时独立恢复完成，三端口探测为 `100`。重新启动而控制台离线时结果为 `unconfirmed`，恢复控制台后查询为 `restored`，同号提交未二次执行，探测为 `101`。
- 未决日志阻止禁用模块后启动，结案后可禁用且不修改 UFW。全局策略写入、宿主物理网络断开、Windows 应用内写入和 Windows 个人版 UAC 未覆盖。

本机另跑授权、持续任务交接与加密状态边界、SMB 样本、Nginx 原生路由、Tailscale 及防火墙模块边界、Squid、Docker、Guardian、代理订阅与证书重放等测试。以下日志中 `routes366-*` 来自本地回归，`ufw366-live` 和 `docker366-four` 来自上述隔离实例。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux366.log | `28c4c2baa975870953561016a68d1a00df024e604dfbc1e2e0f3371d9410766a` |
| docker366-android.log | `9bf012f8df3d69eb99dc3d0f23e35ac69b2b85208979b55ddd218314fa138424` |
| docker366-build.log | `629dd556d5656a7d966eb28ce8606f5d868ffd27eaa9b0167c7fa0dee37dc592` |
| docker366-closed.log | `2facb42b85e9e3dfce09f31436b7fbb5f41c0dbfa2097ecae92326347e941ff8` |
| docker366-desktop.log | `f8ce825a57f63f028cd7ae19ceac5d92a17b043d1b586e7c0587172ab162bb75` |
| docker366-device.log | `04680ff89e8aa1464a07d018466391063e64f4ca3798cef08ad53770b0848944` |
| docker366-docker-control.log | `ca98d42ffb19e509987762404e2afd21f0924b613814c9a23a561431c2b16859` |
| docker366-docker-observation.log | `0455b2d8b832e02f8eb551e1f95202d2a6c6d8a0a15a842b09ecac610dd064bd` |
| docker366-docker-proxy.log | `3c9e4c19a58478293cae67bff1b4383e2ce0e45f38f6dc93f79f43b23ab9f265` |
| docker366-docker-resources.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` |
| docker366-event-alerts.log | `6d551d5dab4ee483bcbf728e0781bf2ca3c53251ab49c269399a62d8d8d907ea` |
| docker366-four.log | `5c07054f4e04a929cc6b3d2ac40c36f86262a105e9ccd46add4ee81149afba70` |
| docker366-module-boundary-milestones.log | `f9a43f6a2098fb32ef1add3be3ba4980f36900323b4bcdc2d87eb3a70daa703b` |
| docker366-observations.log | `2fa7cb391d77a3c74492fff12eda4d21035d07f96e36995947025567cc46bacc` |
| docker366-systemd.log | `55a7e62e7a5085f3e08abeaeaed2c9a74f12923e41551a20837f2539e4537404` |
| docker366-unit.log | `60da1ca7cdbb64d349826f4d4bc55a15fd810e5b13cd1263f7da9c9392e01939` |
| routes366-certificate-replay.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| routes366-docker-reviewed-recovery.log | `946655e01add6a1f6bf08441634851538cdb95ebd95ba8e503c0e45704acfc5e` |
| routes366-firewall-reviewed-recovery.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| routes366-guardian-read.log | `eef0a08e4bec558fb7dd1edd12698e86b543943cfef85256435d013f0237267c` |
| routes366-module-domain-boundaries.log | `18f181b91eb053fe792a01fe59a3e8365b055b943047d73c2ee5cbfc03f58936` |
| routes366-nginx-native.log | `2a8082ccf609908c5d57d7b0ce98ac211b968789a5f034a7c6e48a1b639e2437` |
| routes366-proxy-subscription-boundary.log | `571e04dcc566f02042dd3a66954bb1ccd2c5df3dc3514782e8e9d50886473942` |
| routes366-smb-samples.log | `f9bdaabd53b6b9b145ec658099347a492006e4d5a08ea90cc399f4f18c8a95b1` |
| routes366-squid.log | `48374e044190d591769e1c024788c081f132e61522c78ad83314e1a5d3c13032` |
| routes366-tailscale-observation.log | `513db9f0fcc570e9f3228953e98b207e8435b0f05ef1abd9b7775ae15116d367` |
| ufw366-live.log | `b18aa4cb0c43af5e4fc278f4bb09ed864064f6689a4ac19ac31cb03daed92d0d` |

<a id="samba-namespace-367"></a>
### 第 367 轮 · Linux 系统版 Samba 私有挂载下的清空保护

[卸载器](../../deployment/bootstrap/uninstall-relaxkonos.sh)与预览摘要提交 `d4057bca9`。[实机用例](../../Tests/Deployment/linux_system_samba_live.py)通过[独立引导脚本](../../Tests/Deployment/linux_system_guardian_boot.sh)的 `<systemd-nspawn> <server.zip> <SHA-256> --samba <解包的 Samba 依赖目录>` 参数运行。仅用私有挂载命名空间和回环网络。变更涉及部署包内的卸载程序，因此在两个独立 Ubuntu 启动环境中分别安装完整 366 和 367 版。367 版 linux-x64 包 SHA-256 为 `c84494b11e9bf98065c6bfccc2723c7550a3730348d49554323e0c53e26bb456`。

| 场景 | 结果 |
| --- | --- |
| 366 版复现 | 测试服务通过 BindReadOnlyPaths 将数据根内的专用测试目录映射到隐藏共享下级。卸载进程看不到标记文件，SMB3 客户端却成功下载并比对字节。预检进入确认步骤，输入否后退出 0，用例按预期失败。未执行清空。 |
| 367 版拒绝 | 同一挂载及另一轮将 include 只读指向不同配置的场景均在确认前返回 66 和 `deployment.smb_references_unknown`。核对 Core、Helper、Guardian、Samba 的主进程未变，标记文件保留。程序目录、数据根、上级目录及符号链接冲突、动态来源、usershares、同字节替换文件也均阻断。 |
| 367 版正常卸载 | 撤去映射，保留独立挂载命名空间。清空计划 `uplan-ae357c0d0c9848a2bf318961cf4de929` 完成六步，程序和数据根消失，Samba 主进程、配置文件身份和内容不变。独立客户端经 SMB3 下载、上传并核对原始字节。两次实例均清理，宿主服务 PID 未变。 |
| 预览与卸载回归 | 桌面 128 种组合与四种模式摘要通过。Windows 预览测试中要求 Linux 普通账号的用例已在 Ubuntu 补跑。初次 Ubuntu Bubblewrap 回归有 22 项因测试安装记录缺少 autoStart 提前返回 65。提交 `0337ec9fa` 更新[安装记录和测试 Agent](../../Tests/Deployment/retained_component_checks.py)，增加 Agent 拒绝时不能停服的断言。复跑 25 项预览、5 项挂载、8 项 Samba、27 项保留组件检查全部通过。 |

覆盖指定 systemd 主进程在核对时的可见挂载。未证明独立启动的其他 Samba 实例、其他命名空间、活动会话历史或核对后发生的变化。系统版显式选择 SMB 组件仍需独立归属证据。未测试 Windows 两种模式与 Linux 个人版的共享清理。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux367.log | `1e52010e9792982be9287fa56601537501ad78a6b48a9fac675befc76ff37484` |
| samba367-after.log | `0ebd035d1b393dbe6a9c16854167d3b47b395c497f7648759f0ef645cf4979e3` |
| samba367-before.log | `e0be8914ca905e7d379dbc514175812a27132cae68e889b738c3df22150ac5b4` |
| samba367-client.log | `8f0f29d04f629d40cf3f0ec5054dc017acded92f7cbf5ac08f4e04bd177713a5` |
| samba367-offline.log | `6a427e915c9f8b6409518f2ff9cce11756c07f46fe2bdceea2fa79a9b5d06ee2` |
| samba367-ubuntu.log | `fcc06f83d29748200afe27cd631ff14964a2ebc8d840de4ee2918bab5b2e2d55` |
| samba367-ubuntu2.log | `5ab717ce3a24678216e4e6f201153f0aecbf8b01242d9063c0ac4b263fc23771` |

<a id="samba-process-368"></a>
### 第 368 轮 · Linux 系统版独立 Samba 实例与卸载

生产与客户端提交 `b94d3d642`，实机用例提交 `4bef5ecb3`。卸载器随完整安装包分发，在[第 367 轮](#samba-namespace-367)相同的私有挂载和回环网络中，以 `--samba` 运行[实机脚本](../../Tests/Deployment/linux_system_samba_live.py)。368 版 linux-x64 Server 包 SHA-256 为 `f2c251caad45d28e3d74f0b5cbec2a8a787575f7b9596fda47402a4879326ed8`，包内卸载脚本与源码逐字节相同。

1. 系统 smbd.service 保持运行。另一套服务使用独立的配置、状态目录和 1445 端口，测试账号通过 SMB3 枚举到指向本次数据根内测试目录的 Second 共享。367 版未阻止卸载进入确认步骤。用例输入否，退出 0，未清空。
2. 368 版首次测试在首条 SMB3 成功记录前异常退出。日志只留有 Traceback，无法定位具体原因。用例随后为服务重启后的首次 SMB3 下载增加就绪重试。保留失败记录。同一包和更新后的脚本在两个新实例中连续通过。第二套 smbd 运行时，卸载在停服前返回 66 和 `deployment.smb_references_unknown`，两个 smbd 及平台服务均未被停止。结束独立测试进程后，计划 `uplan-7767467557874ab5905cf7238d450de8` 和 `uplan-aeec21c3e55d402c9e2de7fe53b361cd` 分别清空平台，原服务进程与配置保持不变，SMB3 下载、上传和内容核对通过。所有临时实例与上传均已清理，宿主 Nginx、Squid、Docker 进程号未变。
3. 最终普通 Ubuntu 账号通过 26 项 SSH 预览、5 项挂载、10 项 Samba 和 27 项 Bubblewrap 卸载检查。桌面 128 种组合、固定 SSH 探针和四种安装模式摘要通过。Windows 上跳过的普通 Linux 用户目录检查已在 Ubuntu 补跑。

只核对当前可见 smbd 可执行文件及其与主服务的关系。发现不明实例后不读取其配置，不中止实例。SSH 预览仅检查可见任务名称等只读证据。未证明其他 PID 命名空间、被改名的程序、核对之后的并发变化，也不具备自动移除 SMB 组件的归属证据。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux368.log | `ad06cc6fda1db5a648673be7f30404d9a3cb62106f6e3f3a81e0657d4b701b25` |
| samba368-after.log | `7121a4cb573e396c06aec362937f26a297e3705d89521524fc2dc1e1e95dea5a` |
| samba368-before.log | `8af89d09d7299783263a995f819709cf34d836ef45f32e2154db3cd2e31e72da` |
| samba368-client.log | `aa2c74ce313078198ee37acfc6484b60ea50f05dff72c03f88de8f631710f110` |
| samba368-confirm.log | `7bc9873fbe7d1a284e9386f2d93cfea22691eae766ea244e060d0364bef8f179` |
| samba368-full.log | `483a33c459ed9d07e020306de36947157d397a991982187f44c2e285f12434ee` |
| samba368-offline.log | `c70f50ae3166bba7307e23e581abf98aff2afb6a37ebd59d9e4e565bfa8598d3` |
| samba368-recheck.log | `6956092349414f42c713fe4137e8b99a46559a97edf3d882131138180029c510` |
| samba368-ubuntu.log | `262f3cdb566a2deb4f05d8658c2f1f7c85d01a30d1e477d327251ea2a86e2975` |

<a id="samba-ledger-369"></a>
### 第 369 轮 · Linux 系统版显式选择 SMB

生产提交 `7e4aa8c98`，实机脚本提交 `e71c5658e`。本次改动涉及 Server 维护入口、内嵌检查和系统卸载器，须部署完整安装包。在 Ubuntu 上用[私有 systemd 启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh)的 `--samba` 模式运行[实机检查](../../Tests/Deployment/linux_system_samba_live.py)，采用独立挂载与回环网络。369 版包 SHA-256 为 `f77e23422e33165b57fbaf210f1fe69edf979edbec4693e50092e690739457aa`。补查台账列、缺失服务时的配置上级目录和停服后挂载后，在全新实例复验 369b 版，包 SHA-256 为 `fb60081a3eef264e2c04560b8ba0b182792dace6dff391ec3c16c953d85316f4`。369b 包内卸载器与仓库 LF 源码一致。

| LinuxSystem 检查 | 369b 版结果 |
| --- | --- |
| 停服前拒绝 | 数据保留时共享仍指向数据根、孤立专属配置、可达文件内专属标记、未决共享操作和 Windows 归属记录均返回 66。组合选择未产生清理回执。独立 smbd、私有挂载、动态来源和确认后替换文件也均被拒绝。 |
| 保留数据 | 显式选择 `smb`。卸载计划 `uplan-74f5def078514ca985f9a97909f58896` 五步完成。组件回执 `a55ebdeb-3395-4fd4-9b28-cfc4d3b740a9` 在数据目录和独立归档中逐字节相同。重装后安装身份一致。 |
| 清空平台 | 输入 `mihomo,smb`。卸载计划 `uplan-879ea97ffec14adda8cce2ad45110e3d` 六步完成。独立回执 `e618bdca-abc1-4438-af61-86ce46e5ebbd` 按 SMB、Mihomo 顺序逐项处理并核验。程序与数据目录已移除。 |
| 外部资源 | 两次卸载前后 smbd 主进程、主配置和包含文件的 inode 与内容保持不变。独立客户端通过 SMB3 认证下载原文件并上传副本，逐字节一致。宿主 Nginx、Squid、Docker 主进程未变。 |

两版均通过上述场景。只证实 Linux 当前没有待删除的受管共享，Mihomo 也没有受管运行时。未删除外部组件，未验证非空归属清理。Windows 系统版仍拒绝显式 SMB 清理，个人模式不清理系统共享。

桌面 128 种组合、四模式摘要、SSH 预览和 Server 组件维护、SMB、观测、模块边界回归通过。Windows 上 Git Bash 在沙箱内初始化失败，沙箱外六组参数检查和启动器一致性通过。Ubuntu 首次挂载冲突测试在读取未创建的服务调用日志时出错。预检提前拒绝后，测试先创建空调用记录，再检查没有停服。普通账户下预览 26、挂载 5、Samba 12、组件保留 27 项通过。

另在独立的 369b 私有启动中运行[完整系统回归](../../Tests/Deployment/linux_system_guardian_live.py)。孤立专属配置使保留和清空均在停服前拒绝。十二类 Docker 未决操作阻止清空，保留 Guardian 时两种数据处置都接回原任务。中断维护后的意图仍能阻止重试和清空。卸载末期操作、目录和内容变化均拒绝清空并恢复身份。最终六步清空计划 `uplan-c99ec5ce5c0e48029f084e5d792bed8e` 成功。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux369.log | `5d5e2ba6cd71470b1c1c4beb97365e8d72c48d0a73fc0a044c5956686af89fc0` |
| build-linux369b.log | `39dd2ef31b9b423042501a0905ee230c5378d52a263f4af626afe1a18d9c50b2` |
| samba369-ubuntu.log | `1a28b7d0532f89b116f9104b56f80b980f9380920be91a92b5e9e4a707ea6e7e` |
| smb369-build.log | `24c248f8bb5989b5bfc3910eef1940964817d1552300621a292ce8045a69cde2` |
| smb369-client.log | `1b1c16a60c7f0f262f53d85fa37932ee50db6a85d65a8fead467fccebbe6d275` |
| smb369-guardian.log | `94ab334d170ff0dd2f1f4c268f2127f811e95bb0fbd7d011623fd48aef9b5828` |
| smb369-live.log | `727bdd52f5014e1c5401e45af13390b257f9267f41f461dcf41771d96efe7117` |
| smb369-live2.log | `46f0b63e20cbfe499add1cfc72a656f8517d6a73f7edb5153953d75b2e963efd` |
| smb369-managed-component-cleanup.log | `8dbb376c1d4de039e8a2b7d753c07eab64639f1c9d22832b801d9e4f5de4a8e2` |
| smb369-module-boundary-milestones.log | `a65a7670882ab07649b1b47a110b63fb6d86ff0f81cb58fbe9e6ae95b095eda2` |
| smb369-observations.log | `2fa7cb391d77a3c74492fff12eda4d21035d07f96e36995947025567cc46bacc` |
| smb369-offline.log | `abcaa837e3a4f6b4a6723d5101587731f1705ba48e1dee23f3cf18d10af6a7fd` |
| smb369-smb-samples.log | `f9bdaabd53b6b9b145ec658099347a492006e4d5a08ea90cc399f4f18c8a95b1` |
| smb369-testbuild.log | `81cbc34a65e3c3836d008f5c6ce86bbf2f7551ca56074872f352f7c13037c51f` |

<a id="guardian-user-370"></a>
### 第 370 轮 · Linux 个人版 Guardian 不完整恢复与业务数据回读

验收提交 `135750017`，使用[第 369 轮](#samba-ledger-369)的 369b 发行包，未改生产代码。在 Ubuntu 普通账户的独立 HOME 和 XDG 目录，运行 [linux_user_stateless_acceptance.sh](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 并传入发行包、摘要、`true --authenticated`。本次使用回环地址和真实 PAM 登录，在同一台机器的不同会话交接。没有进行实体跨设备复验。

首次脚本读运行项时引用了未关联的 supervisor 表字段，未到注入步骤。修正查询后在新目录重跑，8 次 PAM 检查完成，整个脚本退出 0。两次上传目录均已清理。

| 应用 | LinuxUser 实机结果 |
| --- | --- |
| ProcessGuardian | 工作负载控制器被强制结束后第 1 代交接到第 2 代，子进程 2477674 的启动时间及日志连续。原任务和托管进程退出后，在停机的临时台账写入缺少许可的 `pending` 记录 `bf5908efc96b46ad926a07a1f4c661f8`。列出、启动、停止、重启和删除均报 `guardian.workload_ledger_unavailable`。保留数据时两种 Guardian 选择均在停服前返回 66，控制器记录未变、没有新增启动。仅移除测试记录后第 3 代启动一次，新运行号 `26dd89835f4f4b15bbd3057d0f3c4fa0`。 |
| 任务、告警与卸载 | Core 离线期间的失败与恢复合并成一条已解决告警，重装后可读。201 次脚本完成后旧凭据未重复执行。保留五步计划 `uplan-9537c46d662d4f8c8f940004f6ed2f7d`、清空六步计划 `uplan-539fdc9ec96c4f96975657b52ec72b9c` 通过。另验清空平台保留 Guardian、原进程组阻止退役、退役后重装单次恢复。加密任务定义在全新数据库恢复为停用，显式启动成功，错误业务域、篡改及覆盖被拒绝。 |
| Browser、Registry、Settings | 使用外部密钥恢复加密书签。旧访问令牌和工作区失效。两个设置入口可见同一修订。交接后原控制端保留三类浏览器读取，十类管理操作失权，撤销会话后读取也失效。 |
| Explorer、CodeEditor、Git、TaskManager、Terminal | 复验实际文件操作、旧修订 409、关联工作树和脏目录保护、进程身份校验、终端断开和接回。清空重装后旧 Git 引用无效，磁盘文件和仓库可以再次打开。 |
| Docker、Squid、Firewall、Nginx | 只验证个人版权限拒绝。未在个人版操作系统组件。 |

异常注入仅限一次性安装，不提供通过删除真实待启动记录来修复的流程。未模拟整机掉电、完整台账回滚或跨主机身份迁移。

| 本地记录 | SHA-256 |
| --- | --- |
| user370-live.log | `fe43f5f24c6a8953450d9b8369fca63b345ed65d5d1fbf24068a5804355df556` |
| user370-rerun.log | `f24f843d92b55bfce66d6a8c4bcbc572a77beb1273ac2a9860c02a8ecb642424` |

<a id="firewall-identity-371"></a>
### 第 371 轮 · Windows 系统版防火墙应用和服务约束

提交 `e8a6ec461`。原生证据已含应用和服务过滤器的否定标志，原有 Core 投影只保留是否指定程序、包或服务。修改共享协议及 Core 后，更新[桌面 SDK 交接检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/FirewallHandoffChecks.cs)和[移动端交接检查](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。原虚拟机已无安装，须部署完整 win-x64 Server 包，SHA-256 为 `bc7456ca7e51242df6186fd4c9310aa1f4f829aec219d13623c040bb916602fa`。

- Windows 11 Home 上六种 CIM 过滤器各有 491 条，所有 IsNegated 均为 null。未知状态不能取得更新或移除资格。单独的合成测试检查明确排除、程序包限制、缺失字段、ICMP 类型限制及完全不受限的对照项。原生程序路径、服务名及包名不随公开规则传输。
- 安装 `rki-a0e34b05b53fc6cf4f2475b8c5c7a832`，六服务运行。在局域网直连 18559，核对自签证书指纹。用[交接驱动](../../Tests/Server/windows_firewall_handoff.py)核对 491 条规则的公开范围摘要，覆盖应用及服务的限制和否定标志。两端交接后原控制端仍能读取，两类评审均失权，旧修订不能复用，桌面重登淘汰旧 SDK。Core 未重启。临时管理员及用户配置目录均已清理。
- 生产评审未签发写入票据。Windows 尚缺独立控制台执行器、条件写入及连通性恢复证据。未改全局策略，未测试写后流量。Domain 启用，Private 与 Public 关闭，清理时与部署前相同。未执行 Windows 个人版测试。
- 清空计划 `uplan-659a61fb03224a309e224ed54072816a` 六步成功，平台数据最后移除。未残留服务、平台目录、测试端口或暂存目录。临时只读模拟器已关闭。
- 服务端首次新增用例中，可评审的对照项没有 denied 字段，篡改测试未实际替换任何内容。修正为同时覆盖需确认与禁止动作，并断言篡改已发生。观测授权、31 项模块边界、故障恢复、桌面防火墙、34 项移动单元测试和模拟器显示用例均通过。本地 Windows 非管理员原生读取只获得部分证据，未计作完整观察。

| 本地记录 | SHA-256 |
| --- | --- |
| build-win371.log | `8840884749dc28f7c0b6dbd8c38452965726bf1cbd4952caca01848da3fa2ace` |
| fw371-android.log | `0cdf42a945dc29ae08434576123ae7a0529db8f17af947bf2e53b2bea40f0389` |
| fw371-apk.log | `c2272f313d3951c52152bb79eacaafdd455ee5935d4155814cf534ecee907c56` |
| fw371-clean.log | `b5118c2b0943341c55a8874896a5449aec429d51d3d8849b15e78f6afeca4c2d` |
| fw371-emu-close.log | `483d31d727a891b284fe65f3b042180f0dcf884ee845c457e261de7a6e891804` |
| fw371-firewall-boundary.log | `7308ea25619fbf8bbfc08883f1a01cab6a373913dc0ed70f015156a34fe15aec` |
| fw371-firewall-read.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| fw371-firewall-reviewed-recovery.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| fw371-firewall.log | `0155b04a8158c368cba0e47e420695586d2dafd4fc9919c8f68006096fe9bd81` |
| fw371-install.log | `b350517de53ef9b70dec57f8a538e5907211f0fe0dd5fe8105b7266328dff6fc` |
| fw371-live.log | `4979078ed252294f45bf142ba7d75f83acd63298612b99cc240e3ab2e10f5994` |
| fw371-monitor.log | `2c0505fed948a5ca52374c2f0044d31751e4a56c65aeba8113f7fa57896e03b3` |
| fw371-obs.log | `8d916e2d75ce84f045ef1628ebffaec46054adcb09c641723d007526cbb9355c` |
| fw371-observations.log | `0de9538b330b3c572caaf074576c21f3c4b15ff091ed32dd14525310ec6facc4` |
| fw371-obuild.log | `b76196f936fdbb089212bd55f1684564000901fee4ee6b15e9122ed8fbd047bd` |
| fw371-probe.log | `f480d959e8f46267fba4cd49889ea2cfef57a77c6fb6404462b00dd9ed97adce` |
| fw371-progress.log | `1173baf06331018681685eb361f6ce5ef6e72f17b824e208dbf0c57cf8f9a274` |
| fw371-purge.log | `2b81f21cb3c24e2558ccaf2e3dbdcdcd3415481688ad353e0f942a80d3adda5b` |
| fw371-RelaxKonOS.Server.Tests.log | `566dba5d6385bfc122bb17342233890a0d7c5b790ae59ddaf05acacb1b86eb6f` |
| fw371-RelaxKonOS.WindowPreviews.Tests.log | `a159d6de66dcef706ad30f250a7c592f75f8635a187d8a1fc937a89f99a2ac08` |
| fw371-stage.log | `7759e3c8b13b1e345c48e57baf95551da5e760ef9e1b70c2642764acba5d9c8d` |
| fw371-windows-firewall.log | `ec51e453b8af510c273c676976ba862c2c2e2027dcf3bd4ce4e737b8bc6392ec` |

<a id="ufw-supervisor-372"></a>
### 第 372 轮 · Linux 系统版 UFW 独立控制台中断

提交 `c32a5677a` 和 `6387dc029`。变更涉及 Helper 发布目录里的独立控制台，未改模块执行入口。在 Ubuntu 上分别从两个匹配的 Server 包提取 Linux 载荷，使用[私有启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)及 [UFW 验收](../../Tests/Server/ufw-systemd-live.py)执行 `<systemd-nspawn> <解压后的 payload/linux> ufw`。只操作独立网络命名空间的防火墙。两次均使用非 root Core、真实 PAM 与 Helper。宿主 Nginx、Squid 及 Docker 的主进程未变，测试文件与上传目录均已清理。

372 版包 SHA-256 为 `1dd7d94a2b941e17505a122c3a1b1eff3d91cb726c30c5d2f0f5fa59bd3dd147`，单独终止控制台用例通过，操作号 `2519a526-425a-454f-a465-d0498aadc641`。增加文件身份检查和启动失败处理后，372b 版包 SHA-256 为 `4df405309fddd2ea6ecf8e82db43aae7ecc5efdc75cfd5a93c46e2cc86c86081`，包内 `ufw_guard.py` SHA-256 为 `72dfc5a02448cfe0cb5a3f9e34ac9baf9a232a2fcd0c9cd8cae43725de3d6801`，与源码核对通过。

独立对端按允许端口、拒绝端口、Core 管理端口的顺序建立新 TCP 连接。正常时为 `101`。内核和规则文件都不再有管理端口放行规则时，先暂停控制台，在 Core 和 Helper 都存活、原生回执仍为 Unknown 时确认 `100`。

| 372b 版故障注入 | 结果 |
| --- | --- |
| 仅终止控制台，操作 `509e8773-b1ea-493f-b62c-0da514d3fc4d` | 请求得到 unconfirmed。独立恢复进程还原两个规则文件，逐字节一致。端口恢复为 `101`，真实管理入口的匿名请求返回 401。 |
| 同一中断窗口内终止 Core、Helper 和控制台，操作 `954070b9-bc75-4152-b38f-973ff96fb45f` | 原调用连接中断。Core 停机期间规则已经还原，端口仍为 `100`。重启后恢复 `101` 和管理入口 401。 |
| 重查与重复提交 | 两次在没有控制台时查询均保持 unconfirmed。用原配置启动新控制台及对端，再次查询才得到 restored 和三项成功检查。重复提交返回相同结果，未重放写入。 |

同时复验单条规则新增、改动作、移除、外部插入导致旧修订失效、十二条旧 Helper 指令及独立状态路由退役、未决记录阻止禁用。首次运行[普通账户测试](../../Tests/Deployment/ufw_guard_checks.py)时模拟规则缺少位置设置方法，补齐后复跑。最终九项均通过，包括回执原字节替换、引用和规则变化、恢复进程启动失败、确认后失联及恢复读回不符。

未模拟恢复进程和控制台一起被终止、断电、永久挂起或实体网络断开。未验证 Windows 规则写入、全局策略变更和个人版提权。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux372.log | `b9440782dd29a904483a3b532d1befb67974fe536e294c7824b4fe7f136a8397` |
| build-linux372b.log | `06473c91d4b94c36fae3fc99366f54d9d044ea97068844925ae65a224439057d` |
| ufw372-live.log | `03a574d89f5fbaf2e4d9e0bd9e6d48ad5f7bcddc6cf819cc88f7a17e9c80d099` |
| ufw372-live2.log | `27ff58621eba77a4b5155d53fd1541e25f82636f441d80bb15e3898b853d588e` |
| ufw372-unit.log | `d0abe013c31341b6eafca3d0d5da3a46d4cfd2869636701ff5511b5b5fa9a574` |
| ufw372-unit2.log | `de33da41157a2254ee22699b1a34c148872e2be7b1999bab4fb547b44156b467` |
| ufw372-unit3.log | `6e367cd790b9d45fff9588505b30733231105fc0faa24b35a025633bf69a1c0a` |
| ufw372-unit4.log | `86ef3a8d6fa2782ce17619da5581488a694f527d6987c7107decccb6aacfa207` |

<a id="ufw-defaults-373"></a>
### 第 373 轮 · Linux 系统版 UFW 默认策略与中途恢复

提交 `dfc7351cb`、`3969f5051` 和 `e276f3f80`。变更涉及 Core 服务注册、评审、Helper 私有通道和独立控制台，使用匹配的 Linux x64 Server 整包。373 版 SHA-256 为 `7413072f10aee7dbbb5fb373be77853c98ff36e6f9a5fee6c60ee9182f5954cf`。包内 `ufw_guard.py` SHA-256 为 `05a68922d7ece9260fa7df96bd8f90919a4466cc3de57e298b8c68d23c6bc347`，与工作区脚本核对一致。

Ubuntu 上通过[私有启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)执行 `<systemd-nspawn> <解压后的 payload/linux> ufw`。两轮使用非 root Core、PAM、Helper 和独立网络中的 UFW、对端与控制台。[实测脚本](../../Tests/Server/ufw-systemd-live.py)先验证默认关闭时无写权限，随后打开规则与策略开关。策略控制台拒绝单条规则、同时修改两个方向及启停请求。无单次授权时提交返回 403，按操作号和评审凭据申请 FirewallSetDefaults 后执行。同号重复提交和查询返回相同回执。

| 实机检查 | 第二轮操作号和结果 |
| --- | --- |
| 策略变更中途终止 | `5bc44fe9-11f8-4a45-9e67-07cc65eac502`。安装器持有其他端口引用时阻断预览。移除测试引用后，在默认配置原子替换时暂停控制台，确认两个用户文件及两套 filter 表仍保持原值，未决回执为 Unknown。强制终止控制台，独立恢复进程逆序还原，现场与初始快照一致。无控制台时查询为 unconfirmed，按相同参数重新启动后重查为 restored，三项检查均通过。 |
| 入站从拒绝到允许，再从允许到拒绝 | `89252902-2ddd-4728-8bca-1efb08d4f67a`、`118924a2-9920-4ea0-92cf-545846be3c0d` 均 verified。独立对端探测未匹配显式规则的主机 TCP 18185，并分别核查允许、拒绝及 Core 管理端口。 |
| 管理连接依赖入站默认允许时改为拒绝 | `1867e05a-daaa-4072-835b-18b5bef4054b` 为 restored。移除测试管理端口显式放行后先确认真实 HTTP 入口可达。变更后独立探测触发自动恢复，默认配置、两份用户文件和双栈内核清单与变更前一致，管理入口恢复匿名请求 401。Core 重启后仍能查询相同回执。 |
| 出站从允许到拒绝，再从拒绝到允许 | `52ee5b1e-07cd-4080-baa2-90dd6f41b5dc`、`fc79390a-ffd1-4d33-b775-f3a49fd3be72` 均 verified。主机连接对端 TCP 18186。拒绝状态下显式执行一次 UFW reload，双栈清单及文件一致。改回允许后完整快照与基线一致。 |

同包回归单条规则增改删、控制台与 Core、Helper 同时终止后恢复、旧入口退役和未决操作禁止停用。宿主 Nginx、Squid 及 Docker 主进程未变，临时环境与上传文件已清理。Server 观测、只读、策略评审和恢复测试通过。[普通账户监护测试](../../Tests/Deployment/ufw_guard_checks.py)共 12 项，包含五步各中断点的模拟、现场漂移和事后回退拒绝。实机只强制中断了默认策略第一步。

边界见[应用操作说明](../applications/RelaxKonOS.Firewall.md#linux-系统版的-ufw-默认策略)。网络探测覆盖 IPv4，IPv6 只复核文件和内核规则。本轮不覆盖 UFW 启停、reject、其他防火墙管理器并发、掉电、实体网络、默认策略跨端交接及其他安装模式。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux373.log | `4fdba72bd9add9710f00c542681921690979c28ec08ff62835f38058d311c932` |
| ufw373-build.log | `8037193ef14572097c65c4232d305c385f047705e06f755f624194a88f1e6987` |
| ufw373-firewall-read-only.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| ufw373-firewall-reviewed-recovery.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| ufw373-interrupt.log | `d88f59f3df45349a34be4e5b7fa212c4586ac563f63360f9efaeddd9787ce709` |
| ufw373-live.log | `46a44ab3e35fc2f03a2e314087d79b1e19cc4eb3939a495b000a1a60a971950d` |
| ufw373-observations.log | `145b37f9ed9db0753ea9139e26b49dc79fb2adbde98bf35cc2792fff42e13573` |
| ufw373-unit.log | `02b6b1612634d5a67e4c38f3b9299b10e723179bd4206d761eb722be64347b15` |

<a id="ufw-handoff-374"></a>
### 第 374 轮 · Linux 系统版 UFW 默认策略跨端接管

提交 `cf34b3760`、`253e6be28`。本轮变更限于验收工具和文档，复用[第 373 轮发布包](#ufw-defaults-373)，SHA-256 为 `7413072f10aee7dbbb5fb373be77853c98ff36e6f9a5fee6c60ee9182f5954cf`。桌面验收程序集 SHA-256 为 `6a81e681938028a06aa150b02d8991a8cc09029cbcb301b7cb0905d34426cb30`。独立 Android 应用与测试包的摘要见 `fw374-apk.log`。

在 Ubuntu 的独立 systemd 启动环境中分别运行[验收脚本](../../Tests/Server/run-squid-systemd-linux.sh)的 `ufw clients <私有目录> incoming`、`ufw clients <私有目录> outgoing` 及不追加方向的单条规则场景。每轮使用新的私有网络、Core、PAM、Helper、UFW 与对端。由[跨端驱动](../../Tests/Server/drive_nginx_handoff.py)的 `exercise` 传入 `firewall=True`，默认策略验收另传相同的 `firewall_defaults` 方向。通过 SSH 私有套接字和本地回环连接，未开放宿主网络端口。客户端使用[桌面 SDK 验收入口](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/FirewallHandoffChecks.cs)和[Android 独立测试包](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。

| 复跑场景 | 桌面端操作号 | Android 接管操作号 | 现场检查 |
| --- | --- | --- | --- |
| 入站默认策略 | `a9767118-8a6f-4795-92a1-023873a62860` | `f1a16f61-aaec-4182-ae5a-03f674499d80` | 桌面改为允许，对端可连 TCP 18185。Android 改回拒绝，旧控制端复查时仍超时。 |
| 出站默认策略 | `e39701e3-e069-4a74-adee-df297fafbd06` | `a26316ba-69b0-4ee6-9b78-de48308ea64a` | 桌面改为拒绝，主机连接对端 TCP 18186 超时。Android 改回允许，旧控制端复查时仍可连接。 |
| 单条规则回归 | `092d5a4c-8db9-45eb-9c6f-635d3a0c18c0` | `833fc56f-c323-4c5c-95e4-a321634ecd51`、`d7b8bf0c-3868-499f-88d4-5164ecfe96bd` | 桌面创建允许规则，Android 改为拒绝，旧引用移除失败，再使用当前引用移除。 |

默认策略两个方向各自完成以下核对。

- 桌面先读规则及策略，修订一致。保留一次未提交评审，另行评审后申请专属授权并提交，复查 verified 回执及新策略。
- Android 登录接管，读取桌面策略回执返回 403。读到变更后的默认值，另一方向保持不变。用当前快照提交恢复到基线的独立操作，核对本机回执和未决记录。复用变更前快照得到 409，未申请提权，也没有产生新操作号。
- 桌面仍能观察原值及原修订，控制资格已撤销。读取原回执、重新评审和提交保留评审均被拒绝。每个阶段独立比较默认配置、两份用户规则、IPv4 与 IPv6 filter 表，三个控制端口依次为可连、丢弃、可连，Core 匿名请求返回 401。

首次入站、出站交接通过，但两次完整验收均在随后同时终止控制台、Core、Helper 的单条规则恢复中失败。允许端口探测失败，回执停在 recoveryRequired。旧测试服务只监听，未消费排队连接。Ubuntu 普通账户回环对照中，原方式成功 129 次后超时。首次无间隔突发对照的接收端也未通过。改为每次连接后间隔 10 毫秒，持续接收的服务 160 次均成功。验收服务改为持续接收并计数，未更改生产探测超时或恢复通过条件。三次完整复跑的允许端口接收数分别为 131、131、138，拒绝端口均为 0。每轮均通过三进程中断恢复、未决记录阻止停用以及服务主进程一致性检查，临时文件已清理。

Android 防火墙单元测试强制重跑 34 项，失败、错误、跳过均为 0。模拟器另跑一项 Windows 范围展示回归。桌面防火墙专项通过。实测使用 Android 模拟器和 SDK，未覆盖实体移动设备、完整界面操作、IPv6 流量、Windows 防火墙变更、个人版 UAC、UFW 启停或 reject。

| 本地记录 | SHA-256 |
| --- | --- |
| fw374-android.log | `a53df3ca7ede4d03dc910c6fa9e0745f021f48b570eda85cef6108ba3fcbe7e6` |
| fw374-apk.log | `ef233cbe93cf622f5c9e5af71d3d0d805c54b24efbd2c89dd7452a79f2658267` |
| fw374-close.log | `d8fd28b01449422abc19b0fbdc4fa64c19226034e99ebe2782978ba1a6e250f2` |
| fw374-desktop.log | `096f1dc7e4f50197ff43c568cb9f975909eb90d3873e2fde5bbe776307d79333` |
| fw374-firewall.log | `0155b04a8158c368cba0e47e420695586d2dafd4fc9919c8f68006096fe9bd81` |
| fw374-in.log | `6beab0dc9d8df03908017f3a9bee1b7f2a07f71302fcd4b502a9e869b5e8bba5` |
| fw374-in2.log | `547961be439c918358e670503e6090a9018da81405ba6867ee8517aaf51862bd` |
| fw374-jvm.log | `783095d426cf8712d873319b625a291d38c28fabf37ba3147208d2dc7eb8f006` |
| fw374-out.log | `b2f66952bb420ee762cf84d1499e56f5cf1ea0cfa7b2ca6abba4a59667b3113b` |
| fw374-out2.log | `18825e24768aa223f4c96e6c9384f9ddff4477cf9d5741a5177bb44195d71a57` |
| fw374-queue.log | `c2a7ba3e10a1058c9ea5734adf8acd3612b23e7b31b34a9b34f9ed9e3e5f7e11` |
| fw374-queue2.log | `53768a1e8eb950b8a779dfc177baf6cb37609db008cd3722a0dde0a074e3a37c` |
| fw374-rules.log | `dc4bc29e4bf599431e8fa8d8f780aed758384de29f8aa664a09a008e14adab26` |

<a id="windows-guard-375"></a>
### 第 375 轮 · Windows 系统版防火墙写入、恢复与平台清空

提交 `9693e6fc6`、`2cc959017`、`fe0ac5664`。本轮改动包括共享 Helper 协议、Core 注册和原生执行器，两个系统均使用整套匹配的 0.3.0-dev.stateless375 发布包。Windows x64 Server SHA-256 为 `1c0319150430f2875a76baf44a3784a2d625872dd7067bb962c5234e275ade32`，Linux x64 Server 为 `fb4b4b0ef26f5a4b82ab35ca54d1c84f4f0a577587d83c890d078b8ae10ac747`。

#### WindowsSystem · Firewall · P1、P3

Windows 11 Home 隔离虚拟机，安装 `rki-a972d11541c6eb1b62aa1a2d5955ba93`。六项服务运行。仅在该 Core 服务开启 [WindowsGuard](../applications/RelaxKonOS.Firewall.md#windows-系统版独立控制台)。临时管理员登录，固定主机密钥和 HTTPS 证书，局域网 IP 直连。原公用防火墙为关闭。仅在测试窗口启用，预置限来源的管理通路和 12 分钟恢复任务。

复验时将 [控制台夹具](../../Tests/Deployment/WindowsFirewallGuardLive.ps1)及 [临时身份夹具](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)原样放入专用测试目录，按 [驱动](../../Tests/Server/windows_firewall_guard.py) 的 `--help` 指定 SSH 配置、别名、机器名、地址、目录、安装号、证书摘要和端口。第二轮增加 `--hold-deny-for-purge`，仅在隔离测试机运行。对端在独立主机执行正式探测代码，SSH 控制和 HTTPS 走同一物理网络。夹具以独立监听和注册表原值对照请求结果。

| 操作号 | 预期与实测 |
| --- | --- |
| `eb75a450-af01-4b04-925b-48fc58cf5839` | 新建放行，48585 从超时变为连通，verified |
| `0cea249d-44d7-410d-929c-918277ac6b1d` | 更新为拒绝，48585 重新超时，verified |
| `341380a8-d16b-42b0-94a2-4accec879a11` | 删除，持久存储中目标消失，48585 仍超时，verified |
| `3eeb9e79-800d-4cbe-b006-aba5ae63eb03` | 新建后对端已连通，确认前终止控制台。存活进程恢复原值，无控制台时查询 unconfirmed。按原参数重开并查询为 restored，目标消失且重新超时 |

放行对照 48581 和管理端口 18559 在各检查点可连接，拒绝对照 48582 超时。错端口预览被阻断，缺提权提交返回 403，精确提权后提交。每笔均重查回执并用同一请求重试，未再次执行。Core 进程保持，临时身份和用户目录已移除。

#### WindowsSystem · Firewall · P5

第二轮 `caae5073-9804-48b1-b9dc-cd8025697016` 新增放行，`4b4bb73b-b960-40bf-86e5-71909c9872a6` 更新拒绝。保留该规则并恢复原公用配置，移除临时通路和任务。执行正式卸载并清空平台数据，计划 `uplan-504a2e9ff9944beebe15ea624852cac5` 六阶段完成，最后为 `platform.data`。服务、安装与数据目录均已移除。

卸载前后用 PersistentStore 核实 `RelaxKonOS-Rule-f0fce612307c437eac409422c920d05f` 为 Block，逐字核对 FirewallRules 原值，按上述操作号从 `HKLM\SOFTWARE\RelaxKonOS.Firewall.Guard` 读取六条二进制回执并核对结果与 SHA-256。两次输出文件哈希相同。原生回执独立于已清空的 Core 台账。验收结束后再次核对规则全文和各摘要，单独清理测试规则、回执和暂存。首次清理 SSH 命令超长未运行，拆分后通过。

#### LinuxSystem · Firewall 及本地回归

Ubuntu 私有 systemd 环境通过 UFW 单条规则增改删、管理监听失联恢复、分别终止控制台及与 Core、Helper 同时终止、双栈默认策略双向转换、首个文件写入后终止和重启查回执。对端放行 113 次、拒绝端口成功连接 0 次、目标成功 20 次。宿主 Nginx、Squid、Docker 的 PID 未变，上传及私有文件已清理。

首次测试编译的文件引用和局部变量命名错误已修复。通过观察、权限、跨平台身份、模拟中断、31 项模块边界及签名包加载检查。开发机仅只读，778 条规则为部分覆盖。Windows 未测试管理链路断开、跨端写入、外部并发写、全局策略、整机掉电或个人版。UFW 启停、reject 与实体移动端仍待验。

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux375.log | `61244d63092ad3db3ce364fd7247e35c3534580c1d0711077e42af2082f7d1ba` |
| build-win375.log | `4a1862df25958edaafc8613203bad2eec40bc6d67675f60c86794a172fae87d4` |
| fw375-after.log | `e4e0af4729ebf384a0aa676ba1d2ede7bb769c1c45eee54c6263a0ec79db1336` |
| fw375-b1-RelaxKonOS.PrivilegedHelper.log | `a701975129d8c7e20e66967868f73538b3f67e0c5d41cfde6afca5d604df3efc` |
| fw375-b1-RelaxKonOS.Server.Tests.log | `2f03fa30fe8e25230af8dd8ef794cf0d88b826717ec40622d55fd51bb5606138` |
| fw375-boundary.log | `7308ea25619fbf8bbfc08883f1a01cab6a373913dc0ed70f015156a34fe15aec` |
| fw375-build.log | `c1aede43c7178d530d44eb9797699a1c88f655ffc71d7be1fb1aaafbe5023e5f` |
| fw375-buildtest.log | `e1e61e861921e09158703cf7666716523e9db92cd6802e91025f121277ad48e9` |
| fw375-clean.log | `b5118c2b0943341c55a8874896a5449aec429d51d3d8849b15e78f6afeca4c2d` |
| fw375-enable.log | `7360d1e49a899f021bd5cf78ae5c4c4a2ce5724398baea9ebcb06ce91656cb5a` |
| fw375-firewall-read-only.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| fw375-firewall-reviewed-recovery-only.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| fw375-hold.log | `dc4b729bfb02d3d2456b6ed43f578674ad1229ecaedb3f3e4fdab44b03ac1720` |
| fw375-install.log | `b4c67d704b87ff659765fdd8c49613ba4108a06e59f568a6fe5165db2fed6d31` |
| fw375-live.log | `95e899e5f535f1957e720646bf052d4df947769515d03fd5e966d6a246855a37` |
| fw375-monitor.log | `8541de45827735fcdce84691a320aa3b2c796b4bea2caae24569e5b20aad08bf` |
| fw375-native.log | `c43cf10a9c1d50c2d30f5b30d7726e0a3128381e17e9f3cfbcf76a3dbcf99da8` |
| fw375-observations-only.log | `22c1abba802b14e2ad7c3f0a18e2baa799f8e41945bd58b0f5017aea6b2263bb` |
| fw375-postpurge.log | `e385a36e41f842691d8814e51720f1875cb0f1adcd3965e0a04ba70954512921` |
| fw375-prepurge.log | `e385a36e41f842691d8814e51720f1875cb0f1adcd3965e0a04ba70954512921` |
| fw375-probe.log | `2d7e2519e0e5534c923dfe817a539d3d419bb55ac1acd8060ec963bfaab08848` |
| fw375-progress.log | `759dff8f34d3037a67055c34e85ea0e875966c3f4ed5a8a75f98a0424def1034` |
| fw375-progress2.log | `d5e13db976ec7b1e96d3d9decaa294300c2245aebb9bc79eb6b22e431fba0622` |
| fw375-purge-progress.log | `0178a70ea6f8c625b0a821c5046e7ecafa6d433b32f72a81d617a36daf925de7` |
| fw375-purge.log | `705f2c0491d05685b1fb946c28fc2fb2addc296ebaeaa2888b69ca59ad8245e6` |
| fw375-shape.log | `47761747d01c14dfa624b3495cded2bf9b26e36b3db7f597fe6be3bb1f34da36` |
| fw375-shape2.log | `9e5c70f800730a4f2f7fc606234074863e1822d615828e7c012946767e7aad58` |
| fw375-stage-guard.log | `d301967cb1fe5a381ded647eb338d62d22acb89b4daa7a693ad220d245a7ecc9` |
| fw375-stage-purge.log | `a37c12ace1db102738a2433b0ea757949d4b78a342dce1754e9e62abaceef79b` |
| fw375-stage.log | `d2ee390deb2b8984d307c23ecad2356942a2073680d4ce5e781ef60a838edb7c` |
| fw375-tidy.log | `135273ab6b3133e1ab04ea7a956cf9200cba1df56273da1aa196e25d0372dc2d` |
| fw375-tidy2.log | `8179eac7ffbe7e152813df3d42c623ddeae36002863b01735ab85d88714c16b3` |
| fw375-windows-firewall-only.log | `58d7a622fb41e508c7f47cc4e26bd1c082aa8b454f8e076479c4b94654246a4c` |
| ufw375-live.log | `d02a8c7ff0292e6a9ceeac2b1bcf38dc7841496c3145b0c0955746f713135491` |

<a id="windows-guard-376"></a>
### 第 376 轮 · Windows 系统版防火墙管理监听失联和恢复核查

提交 `0b83041f5`、`780cfed76`。在 [第 375 轮](#windows-guard-375)同一隔离环境重新安装 375 版 Windows x64 Server，安装号 `rki-364376ce339b7e610a55d7ea4c1a1f4c`。使用 [直连驱动](../../Tests/Server/windows_firewall_guard.py) 和 [夹具](../../Tests/Deployment/WindowsFirewallGuardLive.ps1)，指定 `--interrupt-core`。测试前检查系统安装、Core 可执行文件、进程句柄和管理监听归属。每次先在独立对端看到目标 48585 从超时变为可连，再在确认前终止该 Core。提交连接断开。放行、拒绝、管理及目标端口依次测得连通、超时、超时、连通。对端将断连后的结果发回控制台，执行进程移除放行，原生规则消失，目标重新超时。SSH 保持，未切断虚拟机网卡。

| 路径 | WindowsSystem 实测 |
| --- | --- |
| 375 版首次查回执失败 | 操作 `f2a26eaa-e5e7-4a9c-b6d2-cbdf2125e033`。Core 从 3576 变为 8336。驱动沿用旧会话收到 403 后清掉临时账号。Windows 事件 2097、2052 和原生回执证明新建后已恢复，Core 只读台账仍为 pending=1、generation=1。这次用户查询未通过 |
| 376 版主机复核 | 变更包含 Core 注册和受保护台账读取，使用整包原地升级，SHA-256 为 `97d70717b182cb12a9df43deec97491546e6372aec3b316fb3231707e80ba00b`，安装号、证书指纹和原记录保留。用 `--witness-restored-rule 671ee744ee274b12bfa19c4c33aeaa95` 重开相同条件，按[主机复核说明](../applications/RelaxKonOS.Firewall.md#原账号无法再登录时核对独立恢复)指定上述操作号。Helper PID 4688 未变。独立对端实测连通、超时、连通、超时，首次查询仍未决，随后 pending=0、generation=3。未向其他用户提供回执 |
| 376 版重新登录 | 修正驱动后用操作 `8784583c-35f3-4f30-aced-776b3217e369` 重做。Core 从 1752 变为 5056，旧会话 403。用原 Windows 账号和设备重新登录，无控制台时 GET 为 unconfirmed。按原参数重开控制台，GET 为 restored。重复查询与同号重试结果一致，目标未再次放行，pending=0、generation=4 |

通过只读连接核对 HostGlobal 的 firewall_rule_operations 操作号、未决位、代次和受保护记录长度。两次原生回执均为 Restored。公用配置已恢复关闭，临时用户、规则和任务均清理。卸载计划 `uplan-6ffbcf6f733c422aa918fb2361fec41a` 六阶段完成，最后清空平台数据，未留下平台服务和目录。独立回执 SHA-256 与清空前一致，复核后单独清除测试回执及两处暂存。

本地通过构建、观察与授权、已恢复操作的受限复核、读指令、进程中断和 31 项模块边界测试及签名包加载。实机仅覆盖 Windows 系统版的受限规则。未测试 Windows 跨端写入、物理断网、整机断电或个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| fw376-recheck.log | `6bc01ba857ceba398d3f84196d4816eb92dfba9544df19e649188d1e8643d8cf` | [原始输出](evidence/fw376-recheck.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-win376.log | `fd7cf7686d8e48cfd6aef5ea2929a237f9dff96343db3e19ec373ad29d103574` |
| fw376-after.log | `a3bad1e8edf90a8da948badcb55b98428f2d8c26ce57f236a8c190bdaba887ca` |
| fw376-archive.log | `3d1c1318a3dd68cf48aec7c7b51afd147c7ce6c1a1f388baec258854e07606a5` |
| fw376-archive376.log | `3d1c1318a3dd68cf48aec7c7b51afd147c7ce6c1a1f388baec258854e07606a5` |
| fw376-audit.log | `8436cae5799fc95c40ca09faa49917bd585e8959df558d2ad4ef0739459d1d0e` |
| fw376-build.log | `7497e8ba646b2505d6d0a30629c42bf5acc9a4c79b97c0af265b235715340b02` |
| fw376-clean376.log | `b5118c2b0943341c55a8874896a5449aec429d51d3d8849b15e78f6afeca4c2d` |
| fw376-clean376u.log | `b5118c2b0943341c55a8874896a5449aec429d51d3d8849b15e78f6afeca4c2d` |
| fw376-dbprobe.log | `8032711fc6ba2c13eee03202cad1d129c5ab6ece59d587abf4eb095cb2693680` |
| fw376-enable.log | `00e0c3a8c488600304ee7de1c3ba18ff0db42e71451baa1a5c72dd0eb9676e44` |
| fw376-firewall-boundary-only.log | `7308ea25619fbf8bbfc08883f1a01cab6a373913dc0ed70f015156a34fe15aec` |
| fw376-firewall-read-only.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| fw376-firewall-reviewed-recovery-only.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| fw376-fixtures.log | `a37c12ace1db102738a2433b0ea757949d4b78a342dce1754e9e62abaceef79b` |
| fw376-install.log | `10d0126cec2783ec1d3fefac3377653763db1881b506e2ea844cf35ba4b7db38` |
| fw376-live.log | `ab7c298a1967a21bf56c2f0de2fea77f82e4bfd62212190c812b0d51268e61e4` |
| fw376-live2.log | `d2f5b9c05f0faea49c6966f9dd55d75ccae6800d1e18cd457385e3919be0bf84` |
| fw376-observations-only.log | `e335c56e0b56eb52627c2f08a2a7ff546bd4ea27809b554c8f49f222f2bef956` |
| fw376-pending.log | `37277d416e1ca4aa9bc7a7a23e27b3c77ed918921fc88e3f3ed49191063fa3cb` |
| fw376-postpurge.log | `cea24eb8c790211d92c2115467d37a10d0eff202c5f966f8fc6f03063df0226a` |
| fw376-progress-upgrade.log | `e8b943fee5e82f20977997364dd0b8643fa001b5ca0dff5f34cf8d2199410c32` |
| fw376-progress-upgrade2.log | `46c40caadf53767f069f1a464864eceebf418bce5fe53892773eee692a21a602` |
| fw376-progress.log | `15d99de5362d34e1c83d619d62024714b0953d1ec2e89dc90cfe214d3eb52f74` |
| fw376-purge.log | `4c53b2124602c81f27237ce44bccd88b37bd9eb58aa045c51849c40b0d357031` |
| fw376-recheck2.log | `e1608cb46e8b39b13ef3634c38a73ef2888b8b331a5febec31779298479fccc7` |
| fw376-upgrade.log | `4b24f25f58949e36a3a7ff046e7fe06f5f28695c43e974ee144bf184e01cef0d` |
| fw376-upgradepending.log | `b69c18cb6a44dd956bd7a3bce941cad0cc3abb3c6f8f3e340699a00286bfa16f` |
| fw376-windows-firewall-only.log | `58d7a622fb41e508c7f47cc4e26bd1c082aa8b454f8e076479c4b94654246a4c` |
| fw376-witness.log | `1e2fe74cd483ce367d430a965144bf30d630a4b1f6a56ef7d64b81a12e008ab6` |

<a id="windows-guard-377"></a>
### 第 377 轮 · Windows 系统版防火墙跨端写入与超时后核验

提交 `0c4bf2386`、`e15507e89`、`26c8ab959`、`fce73d661`。Windows 11 Home 隔离虚拟机，安装号 `rki-f8dd27cf6b5f8deaab49112321766e2c`。沿用[第 376 轮](#windows-guard-376)的发布包首测。涉及 Core 受保护台账与 Helper 独立执行进程，使用正式升级流程更换整套服务，377 版 Windows x64 Server SHA-256 为 `5d1828da230c0dbb4523dfdae8407876e16454f06772c3b1e94546278bb11d07`。升级前后安装号与 HTTPS 证书指纹一致。

#### 首次失败与独立恢复核查 · P3

- 376 版桌面创建操作 `863f3f72-e96e-464d-9155-e5ce68680594` 超时，桌面退出码 152，未取得 Verified。控制台报告 TimeoutException。Windows 事件 2097、2052 表明专用规则 `e5f809dea6f241078397aa186817679e` 被创建和移除，事件记录号分别是 1767、1772。原生回执为 Unknown，Core 为 pending=1、generation=2。无法据此判断由哪个进程移除，首次写入未通过。
- 独立执行进程改为持锁等到系统命令真实退出，避免命令仍可能提交时提前解除保护。增加仅限新建后已移除的[原生事件复核](../applications/RelaxKonOS.Firewall.md#新建规则超时后核验原生移除事件)。未直接修改数据库或重写原生回执。首次升级时解包参数指向错误文件，二次检查阻止使用已存在目录。核对空目录、重解析点和正确包哈希后升级通过，六项服务运行。
- 377 版按原操作号复核，缺少独立控制台时仍为 pending=1、generation=2。使用 [验收驱动](../../Tests/Server/windows_firewall_guard.py) 的 `--witness-restored-rule <规则 GUID> --verify-removal <操作号>`，再以同一操作号触发受限主机核查。原生记录、受保护派发时间、事件顺序、写前修订及三项探测通过。放行与管理端口连通，拒绝与目标端口超时，台账变为 pending=0、generation=4。原生 Unknown 回执 SHA-256 与首次失败时相同。

#### 客户端与原生状态 · P1、P3

桌面验收程序集 SHA-256 为 `d28e1669586e0b2de3ae8763da68ff82a8085e3d74a613e96c1e8f1e657609f2`。Android 使用独立调试包和插桩包，摘要见 `fw377-smallapk.log`。以较小内存参数重启后模拟器实际将内存调整为 4096 MB。首次重跑约束测试时插桩进程崩溃，单独重跑同一测试通过。启用 `RK_FIREWALL_SLOW_APPLY=1` 后，Android HTTP 测试延迟首个规则提交响应 21 秒，验证操作号与单次提交、查询顺序。

使用 `--clients emulator-5582`、[桌面 SDK 验收程序](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/FirewallHandoffChecks.cs)和 [Android 应用服务层测试](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/firewall/WindowsFirewallHandoffTest.kt)。固定 SSH 主机与服务器证书，局域网 HTTPS 直连。三个操作都针对 `RelaxKonOS-Rule-66b0d641738849869e689c6fedaa57c5`，每一步单独启用限定的控制台。

| 操作号 | 结果和交接证据 |
| --- | --- |
| `5504c20b-214f-409b-8890-f7e1a2223a0e` | 桌面 SDK 创建单一来源入站 TCP 放行，查询 verified，规则共 495 条。实际 48585 从超时变为可连接 |
| `4ffa8112-f4e0-4a5b-92e0-e4068da30ab1` | Android 接管后核对公开范围摘要，桌面回执被拒，旧修订 409。更新拒绝并用原操作号核对回执，无本地未决项，目标再次超时。旧桌面仍可读且摘要一致，回执、评审及旧审批提交被拒 |
| `556ed805-225a-4021-a8e2-84945c7f893e` | 桌面重新登录取得新资源引用和修订，旧 SDK 失效，Android 回执不可读。桌面移除并核对 verified，目标规则从持久存储消失，原始摘要恢复。Android 仍可读，原回执和再预览均为 403 |

三个操作的独立回执均为 Applied，Core 台账均为 pending=0、generation=3。各检查点的放行对照和管理端口保持可连，拒绝对照超时。Core PID 不变。验证范围为桌面 SDK、Android 模拟器应用服务、系统版 Server 与独立对端，未验实体手机和逐页操作。

#### 中断恢复和卸载 · P3、P5

另用 `--interrupt-core` 复验操作 `fe72836c-9ea2-4e86-a8f7-cd997ed5c2e3`。写入生效后终止 Core，管理端口超时、目标可连接。独立进程移除放行，目标重新超时。Core 从 8336 换为 3128，原会话被拒。原账号再次登录，无控制台时仍为 unconfirmed，重开后按原操作号查得 restored。同号重试未重放。

五笔台账均已结案。正式清空计划 `uplan-8655d668df6d43e4a7b989f13ed667cc` 完成六阶段，最后为 `platform.data`。服务、安装及数据目录已经移除。独立回执按五个操作号逐个复核清空前后的 SHA-256，包括首笔 Unknown，均保持不变。按哈希分别清理本轮回执和测试暂存。公用配置恢复关闭。

本地通过桌面 `--firewall-only`、Android 防火墙单元测试与独立模拟器约束测试、Server 原生读取、观察授权、进程中断、31 项边界及签名包加载。首次检查新增断言时发现 `--observations-only` 不包含主机台账测试，后以 `--host-storage-only` 确认同一未决记录在事件错序、管理通路失败、原值不匹配时保持保护，有效证据只结案一次。仍未验证整机掉电、物理网络切断、系统命令永久挂起和个人版。

#### LinuxSystem · Firewall 共享接口回归

Linux x64 Server 377 版 SHA-256 为 `5e71101bb03d418c3d1cc3c4045dd9c728fd5eb7798e0f7765f9af74786df77b`。Ubuntu 私有 systemd 网络实测 UFW 规则增改删、管理监听失联恢复、终止独立控制台、同时终止控制台和 Core 与 Helper、入站出站默认策略转换及首个文件落盘后的逆序恢复。重启后回执和原生双栈状态核对一致。放行对照成功 113 次，拒绝对照成功 0 次，目标成功 20 次。未决操作阻止停用启动，结案后停用成功。宿主 Nginx、Squid、Docker 的 PID 保持不变，私有文件和上传包已清理。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| fw377-recheck.log | `b53b7728f2129f0665b485bd0349121ee6106b4f77867ed7bb6f49172ae4ef3f` | [原始输出](evidence/fw377-recheck.txt) |
| ufw377-live.log | `b9fcac1d8701bdc6dbe196ca23c0101f83aec7027af979f40dd6ba718d1d710f` | [原始输出](evidence/ufw377-live.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux377.log | `525b1c7708cc971de2377e06ae5ffcfedb0a0a2af0dbe03f87438aae3f101618` |
| build-win377.log | `e7814a7d2bc40a50005edb71de96c466a034b142b33e71a61bf37da448c696e3` |
| fw377-after.log | `1cc159ce37dcf043bfef62c908fc0ced6683b8b2015480fa2ecc14d298048778` |
| fw377-android.log | `f9c7aa50c0448b35632ad7908cbe3ad67d7949fe275997119588a03ccaaa7fb1` |
| fw377-apk.log | `c07772332e0c55aabfd3573c539a40088036138a54cc5be8d36d2339477d005f` |
| fw377-audit.log | `8f8d94df76289ed18d9b53f2ebdacd5b8bd85917609d19d6605d7c4907c06a40` |
| fw377-auditdata.log | `8f621ccaf5ba2b254739994364f7776c0fb4d68d502c09726ac92d51199bc103` |
| fw377-buildtest.log | `3968003e91e3867acafea2cd87f8c68840b9b9ce7a76ed81a5b8d29c2052c744` |
| fw377-checkupgrade.log | `5a484fae8af26fa80e5d8b86a55c5a1d7f223b681e759d8c559174288b48dd93` |
| fw377-clean377.log | `b5118c2b0943341c55a8874896a5449aec429d51d3d8849b15e78f6afeca4c2d` |
| fw377-clean377u.log | `b5118c2b0943341c55a8874896a5449aec429d51d3d8849b15e78f6afeca4c2d` |
| fw377-desktest.log | `0155b04a8158c368cba0e47e420695586d2dafd4fc9919c8f68006096fe9bd81` |
| fw377-desktop.log | `d98fc6a09f0212e21dc3a806d81c5db7655fc238a5bc44e08949977c88b950dc` |
| fw377-desktopsha.log | `0a9a68a69d238a4340a8e28c54ac5b65edd5fa0a5c8a87bda88ad0103b84d294` |
| fw377-enable.log | `e0ee11d9dfcdb09fd53e5c6645201a57615a09ce58ede83101370e35f721fac0` |
| fw377-eventbuild.log | `068f19fa94f185acf4b61dd1607be3c8463e043454105c1c10ff60ec34ba9940` |
| fw377-events.log | `0b7477c1783908b4183c7ff602f4ed9e90f93fe08bd4090ac1371d4343a35a8e` |
| fw377-eventtest.log | `50c5a5e047c81fc769704120401a88da2385f0b4a32595b172e6744aee90b9b0` |
| fw377-finalcheck.log | `2c91ebf1e84760e60a7f8ed630fd7fd7201eb77346d710c80303fffffe4454e3` |
| fw377-firewall-boundary-only.log | `7308ea25619fbf8bbfc08883f1a01cab6a373913dc0ed70f015156a34fe15aec` |
| fw377-firewall-read-only.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| fw377-firewall-reviewed-recovery-only.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| fw377-install.log | `e06676a0b4087201f587a4e8a057eba9ad052a7619775bee97f9c152ac5c482e` |
| fw377-interrupt.log | `a39480128c35aa438bdf4734adf08578a50ce103f9248ceb3af61d2d0c1bc5e9` |
| fw377-ledger.log | `1f914341baf2d7ff3204c4f1ee1d7956881485e9b40275fa8f1e031ac3c42e87` |
| fw377-live.log | `629784a426811291ec33734fce11663b7d39111e6ebc03b791a89ddb1f634ddd` |
| fw377-live2.log | `12047f9b252a755aebfd93963cfb2a26b32deac7e5d53889b04bb2a584ad5f4e` |
| fw377-memory.log | `bbb84a6394a03862d5a675500e544a0d5d0d6e679eed7167c485333d0c07615d` |
| fw377-missingproof.log | `64fe3a66072b3c47b3c73c1364f98ebfb9cb31ed6f385765128d5dc65941d71d` |
| fw377-observations-only.log | `5465f9a2881d789f5d87e7913a01e504a73575492f839bbc9fc85ce613b4db61` |
| fw377-postpurge.log | `498a8b728c6ecdaa1b7a273011843fe5bc0f2fc28e394d71a6c6410ddc522dc7` |
| fw377-probe.log | `2412087444fe66f88ab1af6a36d4eca3212bc7d00afe92f5673986edd0785bc6` |
| fw377-progress.log | `98dc8c895d00f8a0f8cbfe6de08d7ae10107998644a8527ef0afb2714473e2cb` |
| fw377-purge.log | `a925457ee43ab86492164165d7fae06e472882120de8fc6366555cd9af84fa38` |
| fw377-query.log | `fcbc2fbbb0d4413b2ba2f1d0220983705aca07f8e6d084ae4bee11d03a076443` |
| fw377-reapk.log | `d35e2282924fff336941c539901fc367260ce1cec981839346cc3f80e95c5f6d` |
| fw377-rebuild.log | `e11ef92b7599677f3a51b5b131faad78ebed42b54f625857247b3224c6ef8e6e` |
| fw377-retest.log | `bf7b29ef49b430f20264b8ba8d784a26c72310d4ec84735703657210cadf20eb` |
| fw377-slow.log | `d4bbec98f9b9fde74db0acec2ab267bec8e7fb940b40ac71e641fed169b80a3a` |
| fw377-smallapk.log | `959f1d264e0baa36937b022553f6123ccdda0392bfa8944056a5db5e27662ca3` |
| fw377-stage.log | `c03e0d62e776f57aec786729513493f9a67b351018916165616beab3e6b02fa9` |
| fw377-stageu.log | `c03e0d62e776f57aec786729513493f9a67b351018916165616beab3e6b02fa9` |
| fw377-switch.log | `42c2d61fc129af87c3888dbec30c116cea3e548bd62709863a04511ac0209a9f` |
| fw377-upgrade-probe.log | `f9a50b77bcab377ea4ab83dbb8271ae34801fce39b1ca2da113eac3879e4c757` |
| fw377-upgrade-progress.log | `f4a6e428f283e84a90b8114ad9c9dfadeda88ee3ad1979f726745a7fc54fa4e3` |
| fw377-upgrade.log | `f0dd8e9f38797a42bc5764ce7276c4b0b8c7b36435143be1b4c21e2d13bf2342` |
| fw377-upgrade2.log | `41fcb9ad389d4a45e5fc5c42c7c037472acc7c737658fc91c052bb7a79b74067` |
| fw377-upgrade3.log | `2f28a0baa7e3f5e572dfd075c976240a7fd584943ee719aa2dc16a246268f80f` |
| fw377-verified.log | `c7acfddd0ad8b52ea447aaa1eaabc3775f97d52eebe72e66c23f4d69f6c70674` |
| fw377-windows-firewall-only.log | `58d7a622fb41e508c7f47cc4e26bd1c082aa8b454f8e076479c4b94654246a4c` |
| fw377-witness.log | `21a6656acd4b967c5633a1fe1e951c9f58af6261a4d66579f0bb3ee452e37909` |

<a id="docker-probe-378"></a>
### 第 378 轮 · Linux 系统版 Docker 无登录采样与恢复

提交 `5f177c1e0`、`f9f26d1ff`。Ubuntu 上使用独立 systemd-nspawn 启动环境、私有网络、真实 dockerd、非 root Core 和 Helper。后台采样由 Core 托管且涉及共享的引擎进程核验，使用完整 378 版 Linux x64 Server 发行包，SHA-256 为 `3f7d29db05dc984e3b12e6ed6b40e594ca28840747d76f984b46cbc81ede8810`。没有替换宿主安装。可按[启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)的 `docker api` 参数运行[验收场景](../../Tests/Server/docker-api-systemd-live.py)，核对[实机原始输出](evidence/docker378-systemd.txt)。

#### P4 事件中心与 Docker

- 默认设置下，停止授权读取后 12 秒没有后台请求。另建事件库并开启 `EventAlerts__DockerApiProbeEnabled=true`，不给 Core 套接字权限时 13 秒内未进入 Engine API，也没有 API 基线。
- 恢复测试进程原有 docker 组权限，启动时跳过登录。每 5 秒采样，授权插件延迟引擎信息读取 18 秒，API 检查点从基线 0 进入 1。服务 PID 83 不变。重启 Core 并拒绝读取后仍为 1，放行后自动变为 2。期间没有清单检查点。此时才登录查回单一已解决告警 `c0cfbee0-a8e3-4ce5-8d0d-58eaa1eeeb43`，计数为 1。
- 对照组实测调用端中断不触发 API 超时告警，授权读取两次超时各 15.1 秒，独立的四类资源列表超时跨重启合并，拒绝读取网络列表没有解除告警，完整读取后恢复。
- 单独停止 docker.service 并保持 docker.socket 监听，17 秒后主进程仍为 0，API 检查点保持 2。私有启动环境和上传已清理，宿主 Docker、Nginx、Squid 均为 active，主进程号不变。
- 此项不覆盖外部停机恰好发生在最终检查和连接之间的竞态。未启用后台检查或缺少套接字权限时，没有独立的 API 可用性保证。清单和其他命令仍需实际读取。未验 Linux 个人版与 Windows 两种模式，本项监测仅注册于 Linux 系统版。

#### 日志可复核范围

本轮记录前，全表 114 个文件与摘要一致，1,329 个文件缺失，已找到的文件无摘要变化。第 308 轮起有 674 个文件缺失。旧记录中的通过数只描述当时的环境。可从仓库根目录运行 `python Tests/Deployment/verify_stateless_evidence.py --since windows-guard-376` 核对当前本地连续保留的记录。仓库内的本轮实机输出保留原始字节，运行 `python Tests/Deployment/verify_stateless_evidence.py --tracked` 可只核对表中有链接的仓库副本。该命令不读取本地日志，也不影响 `--all` 对缺失文件的报告。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| build-linux378.log | `517fb6f8b4d0c4bd786058304bf6502b705994dc9a1aea4373f044aba82cad67` | — |
| docker378-build.log | `d538a63e15636015eca3680e3369aafe400d7db6caf4d400915710a95e6f8fac` | — |
| docker378-docker-control.log | `ca98d42ffb19e509987762404e2afd21f0924b613814c9a23a561431c2b16859` | — |
| docker378-docker-observation.log | `0455b2d8b832e02f8eb551e1f95202d2a6c6d8a0a15a842b09ecac610dd064bd` | — |
| docker378-docker-proxy.log | `3c9e4c19a58478293cae67bff1b4383e2ce0e45f38f6dc93f79f43b23ab9f265` | — |
| docker378-docker-resources.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` | — |
| docker378-event-alerts.log | `1c4e9217b1eb027f7153e1e00eef715eeb97697e023dd1f7a6928a88255b296c` | — |
| docker378-systemd.log | `8f8803f65d61cc240f3313c349fb02e94c9e794dd9d8dee9bb76362af9f633fa` | [原始输出](evidence/docker378-systemd.txt) |

<a id="docker-probe-379"></a>
### 第 379 轮 · Linux 系统版后台请求期间暂停 Docker

[第 378 轮](#docker-probe-378)验证了 API 自身延迟。提交 `0e7824e34` 在[同一脚本](../../Tests/Server/docker-api-systemd-live.py)增加进程暂停，沿用同一 Linux x64 Server 包，以新建的独立 systemd 启动环境重跑全套检查。

- P4 复验无登录时的超时和恢复。告警 `a7628b4f-23eb-41f6-bb99-e712a4dd28dc` 已解决，计数 1。此时服务序号 0，引擎信息序号 2。
- 再次启动 Core 和 Helper，跳过登录。确认后台请求已进入授权插件后，核对私有进程号与可执行文件，通过 pidfd 暂停该 dockerd。读取未完成时服务采样仍可工作。检查到进程处于 T，服务序号升至 1，引擎信息仍为 2。
- 恢复同一进程，服务序号升至 2。再次观察到后台读取，独立 ping 返回 200，引擎信息序号仍为 2。停机后保留监听套接字的复验也通过。宿主 Docker、Nginx、Squid 进程号不变，私有环境与上传包已删除。
- 结果只覆盖持续到复核时仍可观测的进程暂停。两个采样点之间的短暂停顿、进程暂停和 API 自身故障同时发生时的完整时间线未验。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| docker379-systemd.log | `6460aaaf197095aa20bc0c980ee29f9a6d3d62871e2340bf4e0fd16b82c47b59` | [原始输出](evidence/docker379-systemd.txt) |

<a id="ufw-reject-380"></a>
### 第 380 轮 · Linux 系统版 UFW 单条 TCP 主动拒绝

提交 `d476e1845`、`923b1306c`。新增 Core 评审和 Helper 目录的独立守护脚本，沿用只读防火墙模块。Ubuntu 私有 systemd 启动环境中使用完整 Linux x64 Server 380 包，SHA-256 为 `088447a85226d0607626bdd6ddf6af2b4571005883c15792bb64cd89be721d97`，核对包内脚本与工作区一致。使用[独立网络和真实 UFW](../../Tests/Server/ufw-systemd-live.py)，另一个网络命名空间作为对端。宿主 Docker、Nginx、Squid 主进程不变，私有环境和上传已清理。

#### P3 原生评审、探测与独立恢复

- 先在 377 版隔离环境直接用发行版 UFW 测得 `REJECT --reject-with tcp-reset`，源为单个 IPv4，对端 TCP 返回 `ECONNREFUSED`。此步仅确认原生格式。380 版走生产评审，目标 18185 存在真实监听。控制台批准 reject 时，deny 申请没有取得评审号。创建操作 `7b6cbaeb-bfd4-4963-b890-6e33b3cade33` 核对授权、重放与回执。
- 在目标规则前插入另一条主动拒绝规则。虽然对端仍然收到拒绝，受评审规则的计数没有增加，移除申请未取得评审号。撤销前置规则后切换为丢弃，再切回主动拒绝，重启 Core 和 Helper 能查回原创建回执。删除后原始规则文件逐字节一致。
- 将 Core 监听端口 18183 从放行改为主动拒绝，独立保护恢复原放行。操作 `c447e9ad-e5a9-4e8d-8359-0de7edb3f775` 返回 Restored，规则文件、三路探测和管理接口 401 均符合原状。原有默认策略、守护进程退出及未决台账阻断用例一并通过。
- 普通账号运行 15 项 Linux 守护测试。Server 观测授权、读取、恢复、Windows 原生只读与 31 项模块边界测试通过。构建有 32 个警告，0 个错误。
- 范围为 Ubuntu UFW 单 IPv4 源、入站 TCP 单端口。计数增加恰好 1 是受控环境证据，并发同源流量无法逐包归因。启停、默认策略主动拒绝、实体移动端和生产网络断连未验。Windows 继续拒绝此动作。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| ufw380-live.log | `62816523aac6d8706f55fdb5eda6b486aef11e77137ff3d84f2405b68cc558c4` | [原始输出](evidence/ufw380-live.txt) |
| ufw380-probe.log | `e784b48eba5547f17f0d71557752f1546523112e58fed6f52e381a2ff4dfa5b9` | [原始输出](evidence/ufw380-probe.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux380.log | `d6e6f6d9fa450386f2599da4f70a38deac5866565a65d8ddd2b94699f21d859d` |
| ufw380-build.log | `c70556f0d638d9acec8a653e87709a091b01d97d612decbb98e550726ec97af1` |
| ufw380-firewall-boundary.log | `7308ea25619fbf8bbfc08883f1a01cab6a373913dc0ed70f015156a34fe15aec` |
| ufw380-firewall-read.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| ufw380-firewall-reviewed-recovery.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| ufw380-guard.log | `38a5ce4d01084a0f4eb7a31aa1d9820bdec43096fee0dbde456431ca2bd38275` |
| ufw380-observations.log | `22c1abba802b14e2ad7c3f0a18e2baa799f8e41945bd58b0f5017aea6b2263bb` |
| ufw380-unit.log | `c60aa69140bb53dcff3b72beb4e57b215d2a82f5b852cae2888259579408bb13` |
| ufw380-windows-firewall.log | `58d7a622fb41e508c7f47cc4e26bd1c082aa8b454f8e076479c4b94654246a4c` |

<a id="ufw-reject-381"></a>
### 第 381 轮 · Linux 系统版 UFW 主动拒绝跨端交接

提交 `adf703383`。沿用[第 380 轮](#ufw-reject-380)发行包，重新创建私有 systemd 启动环境。使用[桌面 SDK](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/FirewallHandoffChecks.cs)和 Android 只读模拟器，通过[交接驱动](../../Tests/Server/drive_nginx_handoff.py)访问同一个 Core。选择 `ufw clients` 的 `reject` 场景。控制客户端与测试机经隔离测试通道交接，TCP 规则由独立网络命名空间的对端核验。具体 Android 操作见[客户端验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。

#### P1 权限与 P3 原生写入

- 桌面创建 `bc1fc202-d839-4899-b424-00e65dc56617`，回执为 Verified。Android 登录接管，另一设备的回执不可读。操作 `2178d6ee-3138-4264-83c8-8dfadeab21d6` 将放行改为主动拒绝，旧引用移除失败，按新观察以 `44ea183a-dcf0-4afd-b3f7-37e6dcc78214` 移除。桌面能读到规则已经消失，但无法再查原回执、重新评审或提交接管前的批准。
- 对端看到 18185 依次可连接、立即拒绝、默认超时。每阶段都核对 UFW、管理接口和基准探测。规则文件恢复原样。完整场景的允许端口接收 180 次，丢弃端口接收 0 次，目标端口接收 28 次。宿主服务进程号未变，临时上传和交接目录已删除。输出中的 `PAM checks 0` 仅统计个人版驱动的额外口令交互，本轮走系统版。
- 单独使用隔离网关运行两项 Compose 编辑器测试，核对两种动作在确认页的区别及旧移除确认失效。交接用例与编辑器用例分别构建测试包，未将二者计为同一次端到端界面操作。模拟器已关闭。未验证实体移动端、物理断网或其他安装模式。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| fw381-handoff.log | `98c4921632b0987f727279aa200c13e5a291712c014d56f93ca40f2919d3c67d` | [原始输出](evidence/fw381-handoff.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| fw381-android.log | `753ab163c218c749c59b76878579ee5ddf2e31df08be15b6caaf83bf5623860a` |
| fw381-apk.log | `79ee767f5f50b6ac0ebe74005ea08c07ea98d0afcebd932067e4c2d29e59ea70` |
| fw381-ui.log | `feaf986a4306b072f0636e36ec9defc53efed6da5943adb5a9759cdb0a61923a` |
| fw381-uipackage.log | `753ab163c218c749c59b76878579ee5ddf2e31df08be15b6caaf83bf5623860a` |

<a id="purge-revision-382"></a>
### 第 382 轮 · 主库原地变化阻断平台清空

提交 `8966cec18`、`8c80a1eb4`、`e79b3a5e2`。协调器属于 Server 本体。Linux 使用完整 382 版 x64 Server 包，SHA-256 为 `cdc6f08c4c075a20262804ed88d21134a3556ff3ff1be71b310bb21603759709`。Windows 使用当前工作区编译的 Debug Server。没有改动开发机的安装。

#### P5 修订与删除阶段

- 先在完整迁移的 SQLite 测试库修改已结案防火墙回执。修复前的 `--purge-ledger-cli-only` 在 WAL 提交后仍得到同一修订。修复后，WAL 和写回主库并截断 WAL 的两种状态各自使原修订失效，连续复读同一状态时修订稳定。冷启动、独立任务库和其他保留项回归通过。修复后本地增量构建 12 个警告，0 个错误。
- [协调器管道检查](../../Tests/Deployment/uninstall_sqlite_revision_checks.py)接收 Server 程序的绝对路径，分别启动个人与系统版的真实协调器。每种模式一项稳定基准，在移除程序前和清空数据前各改动主库、WAL 或未激活的 PERSIST 回滚日志。每次只改变一个文件的字节，文件身份和大小不变。独立预检仍允许新计划，但旧计划返回 66 和对应模式的 `purge_drift`，未授权删除。Windows、Ubuntu 各 14 项通过。使用最小表结构，管道对端模拟删除，未据此判断实际安装已移除。
- [Ubuntu 个人版整套安装引擎](../../Tests/Deployment/linux_user_stateless_acceptance.sh)使用普通账号、一次性 HOME 和独立的四个 XDG 根。关闭 Guardian。实际移除程序后提交 SQLite 元数据变更，主库和现有辅助文件的身份与长度不变。计划 `uplan-32d4fdc6dabf41969b6f03e88bc333f3` 的程序移除已完成，数据清空失败。核对变更仍在、数据库 quick_check 为 ok，复原测试元数据后重装，原安装号和身份摘要一致。未决操作、目录替换和 JSON 原地变化也分别阻止清空并能重装。正常保留、显式清空、外部数据保留和最终清理通过。
- [Windows PowerShell 预检与模拟管道](../../Tests/Deployment/windows_purge_checks.py)及 P5 计划、阻断、失败即停和重试回执测试通过。没有在 Windows 两种模式或 Linux 系统版执行本轮整机卸载。未覆盖最后复核与实际删除之间的外部并发改写、断电续作或大库预检耗时。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| purge382-linux-full.log | `fe008a2e59d398fc4c93596722d66af76fdb4f73dcffc8a95e8c8f2cee5e3c25` | [原始输出](evidence/purge382-linux-full.txt) |
| purge382-windows-full.log | `b5d49f4b6eb5be8d12fec6cb156f4dfd392e456ffa65c4ad1e4fed07f6504104` | [原始输出](evidence/purge382-windows-full.txt) |
| purge382-ubuntu.log | `6d37bb0c21a1960fd3d3980c868b7564dd6361c3906b1ef6d82770bc63852567` | [原始输出](evidence/purge382-ubuntu.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux382.log | `e414c742b777b32785090f5bcae59a3c9f4e17c7502b068b714e14a8d2a06028` |
| purge382-before-build.log | `0718df74bf66cc7a7a1c234030c7926ad9bab8aa7c0a7f692b122d0a19e9d161` |
| purge382-before-cli.log | `27cbb050d3b7b8cfb5ce259d351b839964ea8c01fdd6cde31c021e846ff1e175` |
| purge382-build.log | `afdd3ac6487a3a9395428e70c2e8c7847a1d258209150bd6f5e1cb17cd55173a` |
| purge382-cli.log | `b95b3e14565d7cd0d5e9a930b4f21a672cda7026f645458f4c0108151ca92c6a` |
| purge382-engine.log | `97b13d0821c48f6f458f1f647d39ec75dcecd821aef7aea2d63418ed8a600987` |
| purge382-linux.log | `b6e5cc410068e4ea627771f9858ff0a789c5b4ac93b80120825d9f64a06d0177` |
| purge382-p5.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| purge382-windows.log | `84b6fac816f1530067484f8aec17799635c3aaaa53ccd8c21d6c628429c729be` |

<a id="purge-revision-383"></a>
### 第 383 轮 · Windows 和 Ubuntu 系统版移除程序后复核主库

生产变更见 `8966cec18`，涉及 Core 卸载协调器。两边均通过正式安装引擎部署整包。向已停止的主库提交 SQLite `user_version` 变更，复核文件身份、长度及主库摘要。预期程序移除已完成，`platform.data` 返回 `uninstall.system_purge_drift`。随后确认变更已保留，`quick_check` 返回 ok，恢复测试元数据，核对重装身份并执行最终清空。

- **LinuxSystem** 使用 Ubuntu 私有网络的 systemd-nspawn 和第 382 轮相同的 Linux x64 包。[脚本](../../Tests/Deployment/linux_system_guardian_live.py)提交 `b1a1cd71c`。未决操作、空目录替换、JSON 原地改动和 SQLite 写回四项分别被拒，主库计划为 `uplan-b76f7def40ad4ac2abde2d581ec2badf`。四次重装沿用同一安装号与原身份配置。最终六步清空通过。宿主 Nginx、Squid 和 Docker 进程号未变，临时实例已移除。
- **WindowsSystem** 在 Windows 11 Home VMware 使用 Windows x64 383 版，SHA-256 为 `b9a4a9902a4c963661b272793268a4006ff8d89fe880de23b2f3d49f5bd6a49a`。首轮未决操作、目录替换、JSON 改动逐项拒绝并恢复身份。SQLite 测试误要求 WAL 文件存在，断点动作未成功写入，清空通过。第二次诊断确认缺少辅助文件，持有连接造成清理失败，返回 `uninstall.system_data_failed`。两次均不计入 SQLite 通过项。原安装号、JWT 和审计身份重装核对成功后，已清除失败实例。
- **WindowsSystem 复验** 使用 [PowerShell 脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)提交 `9581fbf23` 的 `-ExerciseSqlitePurgeOnly`。按实测 DELETE 日志模式写入，写入后关闭连接，确认未留下日志。计划 `uplan-2090f4ce9c594484bc07f972f2c94c55` 按预期拒绝清空，原身份重装通过，最终清空计划 `uplan-0148aa57949949c2afa6a1a08ce41e7b` 成功。Windows 仓库副本摘取复验的 PASS 与回执行，去除行尾空格。
- **边界** 本轮 Windows 未在同一次调用中重跑整套用例，也未运行个人版。未模拟写盘过程中断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| purge383-linux.log | `7557cf5961f6c575799c5a38afc642eaeae403e6994c6692812677ad66f009de` | [原始输出](evidence/purge383-linux.txt) |
| purge383-windows-pass.log | `b0e5f7a39ff085120588325970fae9a0d05053f9d75ef72fdf4b88dcc6e3effc` | [原始输出](evidence/purge383-windows-pass.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-win383.log | `03b51c66289596a9acc5742ead34e80633791914adb538b3ec17463fab5ea12c` |
| purge383-dry.log | `34d02cab8413743325a6d7a75ef3582ad44e9a7647dde56bc47c7c0a968ec28f` |
| purge383-recovery.log | `b0de388f4f61191f11ed3442656871a875d64fe2d693a236f21b286bc8bddda4` |
| purge383-vm-post1.log | `73a79b50416a1c296b15a68b7df6b4b7eb750605f2aaf67cd011a7b81a0eb2a1` |
| purge383-vm-post2.log | `ba4bc8b300b57c635396942273857099e3569866a6e59e7727954fe969bd2c14` |
| purge383-vm-post2b.log | `3b7613aeeeaef277687345efd14e27ec288fb8125a961d454be6d9366006aa52` |
| purge383-vm.log | `042debe942ea65c958b5ce64876cdb7e7b4cefe7e9f940689abc5672a570f93e` |
| purge383-windows-b.log | `068e8c1d0d8b9e311d08148cb51a5c2294928173a922add44f49c7a467678cfd` |
| purge383-windows-c.log | `6508bb3360e1053f520cc20d80e81444f28697cc5491504e51d45203af6583a1` |
| purge383-windows.log | `64b671b61f312a000f777971eb708f5bb0e1b46d5f44c6f4fadf09c71cd7e11a` |

<a id="tailscale-purge-384"></a>
### 第 384 轮 · Tailscale 登录和控制未结案阻止清空

生产提交 `52c589524`，整机脚本和协调器测试提交 `3f3a19810`。变更涉及 Core 离线清空命令与模块持久化格式，使用完整 384 版 Server。Linux x64 包 SHA-256 为 `9aaa13d7f0bc8e9f0b63fbef3d2c0faa106d730101b207b0da4e97487df5f6a1`，Windows x64 包为 `423085af861892d7bb5b1788ac78615dba930b48c1c056b0e4e45839d30a5129`。

- **生产边界** 修复前 [清空命令回归](../../Tests/Server/RelaxKonOS.Server.Tests/HostStorageChecks.cs)中，控制库有待处理记录仍返回 0。修复后两份库逐项检查。未结案、目录内缺库、无待处理列和视图替换返回 66，已结案允许通过。改写已结案记录会改变计划修订。增量构建 12 个警告，0 个错误。
- **加密回执** [Tailscale 离线契约](../../Tests/Tailscale/Program.cs)使用真实模块、临时保护密钥和模拟原生操作，核对执行中、已应用、未知、已发出挑战和明确结案后的预检。控制 46、人工恢复 45、登录协调器 62、HTTP 38 项通过。卸载器只读标记，不接触解密密钥。详见[台账约束](../applications/RelaxKonOS.Tailscale.Design.md#平台清空与未决回执)。
- **LinuxSystem** Ubuntu 私有网络 [systemd 验收](../../Tests/Deployment/linux_system_guardian_live.py)依次放入两类未决记录。两次卸载分别返回对应资源名和 66，Core 与 Guardian 的 PID 保持不变。单项结案后独立预检成功。主库原地改动、原身份重装、最后六步清空及宿主服务检查通过。
- **LinuxUser** 普通账号运行[个人版安装引擎](../../Tests/Deployment/linux_user_stateless_acceptance.sh)。两次均在停服前被拒，原进程存活。两份结案样本留在目录内，随后实际保留、重装与显式清空成功。新身份核对及四类清空中断恢复通过。
- **WindowsSystem** 在 Windows 11 Home VMware 运行 [Windows 脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)的 `-ExerciseSqlitePurgeOnly`。两类记录逐项阻断，核对服务 PID 与健康。保留结案样本后，主库原地变化使计划 `uplan-7b35b364ea91494bb685056b3c90c7e2` 被拒。重装身份一致，计划 `uplan-17296571abb34a15b3fc8a0a3ae63f69` 最终清空成功。另核对无安装残留并移除两轮专用临时文件。Windows 安装日志副本仅摘取 PASS 与回执行，去除行尾空格。
- **四种模式** [协调器管道](../../Tests/Deployment/uninstall_sqlite_revision_checks.py)在 Ubuntu 和 Windows 各通过 22 项。每种模式验证稳定基准，分别在移除程序、清空数据前等长改动主库、WAL、回滚日志及两类已结案 Tailscale 回执。新评审通过，旧批准被拒。
- **未验项** 管道只模拟实际删除。WindowsUser 仍需交互式 UAC。三种安装引擎用随机二进制样本模拟台账中的密文列，仅验证离线检查，不代表已向真实节点写入、发起浏览器挑战或验证过加密密文的真实性。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| tailscale384-linux.log | `dd33298eef5680fe3aa2e0047cb5d85768a9b9c85b7bc4820aa62a7e20149c7e` | [原始输出](evidence/tailscale384-linux.txt) |
| tailscale384-windows-pass.log | `ad2d214dcfcfdabe28ac0540d1ac78742a1847af461baab2fae2db369e1cfe52` | [原始输出](evidence/tailscale384-windows-pass.txt) |
| tailscale384-ubuntu.log | `ae118be248f3719b1a4a997d690ce24b573fc859d8cb12fbb155fc21c237deff` | [原始输出](evidence/tailscale384-ubuntu.txt) |
| tailscale384-linux-pipe.log | `0baf8ac3bc84b7b509badd3071fa9535a6d69d850b16c7ef1d74ca281c9e3e3c` | [原始输出](evidence/tailscale384-linux-pipe.txt) |
| tailscale384-windows-pipe.log | `323b74c763b504346f09e21c5b1f09f65c6484101e90dfd6056f2317d87ae314` | [原始输出](evidence/tailscale384-windows-pipe.txt) |
| tailscale384-cli.log | `5d9f1b29e5105cd4a2cbc02b62a3d79232f14e68be543e23bb8182a71dce7361` | [原始输出](evidence/tailscale384-cli.txt) |
| tailscale384-clean.log | `d9a09f739f347b6ef7450311257b216f2f0c2095281928fd050071370d0f8c21` | [原始输出](evidence/tailscale384-clean.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux384.log | `da76426b64e89a0ba83019419b8bc91203c7c0ade589f34f213a916e54c6e360` |
| build-win384.log | `5fd6f249ecc3a6bcb585f94eb338c2fc1e73a536969c29a517672e5c6856b3a7` |
| tailscale384-after.log | `125ed908146c8fb500d0983849be7129f9222b6b98a3e9164de43ca47387fb12` |
| tailscale384-build.log | `26b1db273e8d9fb6a66633613f9c516985f6c855e325ef6a1b93b5e7415f543d` |
| tailscale384-contracts.log | `e229642bd7573e6d5c79fd7e7f8314078cd9bcff99e25bbf99136cfa04703bbb` |
| tailscale384-red-build.log | `b2122d799cc1cbe70426b6d8fde4cf6a458d0afdb95ff2b51e3e4da653222281` |
| tailscale384-red-cli.log | `1d47bf645fc51b83f14c470c757e231ed7c14977fe36f8ac65c42ecea39e8b0b` |
| tailscale384-user.log | `ae118be248f3719b1a4a997d690ce24b573fc859d8cb12fbb155fc21c237deff` |
| tailscale384-windows.log | `dfaa137e1ea4763111134165d4e5dc84709c5441a451aa423152d0aeb110fcb4` |

<a id="tailscale-disable-385"></a>
### 第 385 轮 · Tailscale 模块停用与重新启用

Core 停用检查 `f82b8801d`，Linux 脚本 `61a672974`。本次改变 Core 模块注册和启动检查，需要部署 Server。两种模式均使用 Linux x64 385 版，SHA-256 为 `e7d9aa0a34e4e6d492878b9c37bf622c2a4db11398d32537a4ad6af44572e6d9`。

- **签名模块** 在 [TailscaleBoundaryChecks](../../Tests/Server/RelaxKonOS.Server.Tests/TailscaleBoundaryChecks.cs) 中，原代码在原始控制响应丢失后没有报告恢复阻断。修复后用 `--tailscale-boundary-only` 复验，47 项通过。实际签名包的模块清单与内置模块的禁用启动分别核对。无台账的休眠模块不因检查而激活。控制结果未知和已发出登录挑战都需要恢复，拿到原回执或明确结案后解除。另验独立包换版和回退后的回执重读。外部 Helper 调用由测试实现应答。增量构建 12 个警告，0 个错误。
- **LinuxUser** 使用普通账号、临时 HOME 与独立 XDG 目录，向[个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)传入包、摘要、`false --tailscale-disable`。先验证无台账可禁用。在控制、登录两个目录分别验证缺库不会补建，未决时禁用启动失败，重新启用后健康且原库哈希一致。匿名访问状态路由返回 401。更新测试标记为结案后再次禁用，健康检查通过且原路由返回 404。最终清空通过。
- **LinuxSystem** [临时 systemd 启动环境](../../Tests/Deployment/linux_system_guardian_boot.sh)以 `--tailscale-disable` 运行[服务账号检查](../../Tests/Deployment/linux_system_guardian_live.py)。首次脚本漏登记参数，退出 64，未运行安装。修正后复验与个人版相同的两类缺库、未决阻断、401 和 404。使用临时服务配置停用自动重试，禁用启动失败时核对服务进程退出和具体资源错误。多次启动 Core，Guardian 和 Helper 进程号均不变。移除临时配置，计划 `uplan-d4f5993743504af6bd9845ea1217990d` 六步清空成功。宿主服务和上传目录核对通过。
- **未验项** Linux 安装验收只写入离线标记样本，未操作真实节点或浏览器。Windows 两种安装模式本轮未执行，384 版的 Windows 清空验收没有覆盖此项禁用启动。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| tailscale385-linux.log | `f71b52fbe53f38121861fc8b954c32adad6aeca92bf131d26701c88e1921a3ee` | [原始输出](evidence/tailscale385-linux.txt) |
| tailscale385-ubuntu.log | `1407ab54d7e925c97b2a6fc36b8383a99b3193d8435b3ef211086bd5322077df` | [原始输出](evidence/tailscale385-ubuntu.txt) |
| tailscale385-cli.log | `491acc64cffe6f07172aefd1844e3e787335853fd8918736d2931c5501520e40` | [原始输出](evidence/tailscale385-cli.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux385.log | `cc223d8826ec93be5ecabc6a01cf76070f09851014f4a55f23dc0e4fe4a8a775` |
| tailscale385-build.log | `8f3d4f1ae53a5d961bc98fe18bd7e857df211f20dc9ea0399e71fe0259e7a3b5` |
| tailscale385-linux-args.log | `8ccac16aa7d3810f729af6cf09882cb52689b57031b26f6ccdfcc2c06aea6e13` |
| tailscale385-red-build.log | `34c6b7f858940904cde5405b48a21b705e7f74541a9f2616e3e7879bc2a21999` |
| tailscale385-red-cli.log | `e1c20a6e6e00e9eb21c3249b23ab1c307bb19c4d087c3c89922ea96690e027a0` |
| tailscale385-user.log | `1407ab54d7e925c97b2a6fc36b8383a99b3193d8435b3ef211086bd5322077df` |

<a id="tailscale-disable-386"></a>
### 第 386 轮 · Windows 系统版 Tailscale 禁用启动与清空复验

Windows 11 Home VMware，Core 使用 `f82b8801d`。模块注册和禁用启动检查属于 Core。使用 Windows x64 385 版完整包，SHA-256 为 `1ec280b4e7229bb14a3af827b0b960b339b362b3dc1844486814fb37e31f2060`。验收脚本提交 `437fa2ed1`。

- **WindowsSystem** 在空白虚拟机运行 [WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，选择 `-Mode windowsSystem -ExerciseSqlitePurgeOnly -ExerciseTailscaleDisable -ConfirmMachineChanges` 并传入解包目录 `-Bundle`。仅为临时 Server 服务设置禁用环境，已有同名值时退出。控制和登录未决样本各自触发清空预检拒绝。禁用启动时服务停止，Application 日志 1026 的记录 3751 和 3757 分别对应控制和登录。事件副本含诊断轮次记录。恢复启用后匿名状态查询为 401。样本结案后禁用为 404，再启用为 401。各次对照台账摘要以及 Guardian 和 Helper 的进程号，未发现变化。
- **清空、重装与清理** 同一安装在移除程序后提交等长 SQLite 变更，计划 `uplan-b2634237abf0472f8f8192dfcbfb939a` 被拒绝。保留库完整性、原身份重装和最终清空 `uplan-651f511955fb4c8c9fd5b7c78ce59979` 均通过。另核对服务、进程、注册项、程序和平台数据已移除，独立标记完好。临时包和测试文件已清理。仓库中的 Windows 安装输出摘取 PASS 和回执行，去除行尾空格。
- **诊断过程** 最初的读取摘要测试遇到未关闭的写连接，首次服务恢复遇到 3 秒 HTTP 超时。后续复测发现连接重开后复用旧命令仍然占用文件。失败轮次不计通过。测试改为先释放命令再关闭连接，重开后新建命令，重试启动时的连接失败和请求超时。两个临时实例通过官方卸载器清理后，在第三个全新实例上连续跑完。
- **共享 PowerShell 预检** [windows_purge_checks.py](../../Tests/Deployment/windows_purge_checks.py)传入相同发行目录，直接执行包内预检函数。两类已有目录缺库、记录未决均阻止清空，保留模式不受影响。未创建缺失数据库，未改写待处理记录。结案后预检成功。个人版管道只模拟平台动作，尚未运行非管理员桌面的 WindowsUser 安装和 UAC。未操作真实 Tailscale 设备及浏览器。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| tailscale386-windows.log | `db389177196a66e526c202588382b532321b0869fb67d505594fa3a3b4bb6e56` | [原始输出](evidence/tailscale386-windows.txt) |
| tailscale385-events.log | `0b532cfc55560db0b7fc16a8c221144cf882b9aadefa16015a9d44613253d57c` | [原始输出](evidence/tailscale385-events.txt) |
| tailscale386-engine.log | `bdbaf526869fa9d9f83d026756aed9280fab06c2a382bdeb578923a361af0f7b` | [原始输出](evidence/tailscale386-engine.txt) |
| tailscale385-clean.log | `046fce4ca92b961ed18d12dda7df715b497b97aa81a5bbf3df3d8dc21f67fe41` | [原始输出](evidence/tailscale385-clean.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-win385.log | `767318062ecd3f8284d76ec7e0c44d5c008fbc39585b06c5d78eeb0753927ed8` |
| tailscale385-final.log | `d75e7168eb3aa1188a1c98e6b610aefe1d046f9ac4e2cc88b28705666c3619b5` |
| tailscale385-finish.log | `f04db1458c2a20bbcb7867a254ca0cd0bcc87ec14bd1cfd22a09ba8cba90065d` |
| tailscale385-finish2.log | `03f30d6d84864cf35969747358a211637f86d1012d12eed342686f7301819755` |
| tailscale385-fresh.log | `eb661efd6b8b6ef7e2d5efec2b9af5b1f6a7c318e4b1e9a1f82bc26cccc1690b` |
| tailscale385-pending.log | `5b683dbac90b553bc0bd46eb9a57060ac669e40f5a4508e0eb11ce467574b20a` |
| tailscale385-pending2.log | `118d1b75cfed876280d02a3fc5d0c7a8209b32fe4fa597a51b2bec38ead2c460` |
| tailscale385-probe1.log | `c2193ad759698159558747270357b23237d46925d1b359d93364fb71d65602e2` |
| tailscale385-vm-1.log | `5b8c84c8ff0cd7af1c230ec02858852854e2b2ec4c200c4f5ba70738b0ecc46e` |
| tailscale385-vm-2.log | `1afe5b2188227c95b8e93f87aaffb20e9517e3d346998ca8e25f718b311921ab` |
| tailscale385-vm.log | `ebbff36f7421417b563433e0c2c81c18d41614d43cb8c3906353802f11494553` |
| tailscale385-windows.log | `c4928cc139249b88896904ed73e6e32fef7f15ca750511d44bb91df5e306e794` |

<a id="docker-probe-387"></a>
### 第 387 轮 · Docker 无人登录时独立检查清单超时与恢复

Linux x64 发布包 `0.3.0-dev.stateless387`，SHA-256 为 `b7598541d5269bb24b190192fbfd0428ba5c8d601183168a1b52735fa2589802`。Core 的读取器与事件中心同时变更，使用完整包内的 Server 和 Helper。生产代码与回归用例见 `723216a5d`，隔离脚本见 `73547c0fe`。

- **LinuxSystem** 在 Ubuntu 私有 systemd 环境运行 [run-squid-systemd-linux.sh](../../Tests/Server/run-squid-systemd-linux.sh)，依次传入 systemd-nspawn 路径、解包的 `payload/linux` 和 `docker`。使用非 root Core、Helper 和真实 dockerd，在[测试夹具](../../Tests/Server/docker-api-systemd-live.py)中选择性延迟或拒绝请求。未对宿主执行安装或卸载。
- **Docker 与 EventAlerts** 单独开启 `EventAlerts__DockerInventoryProbeEnabled`。没有套接字权限时既未发起请求也未建立基线。有权限后未登录即取得完整清单基线，引擎信息检查点仍为空。网络列表超时产生序号 1。Core 重启后同时启用引擎信息检查，网络列表读取遭拒仍保留告警。卷列表超时期间引擎信息继续采样，清单序号仍为 1。四类列表全部读完后清单序号为 2。关闭两项主动检查后登录回查，只有一条已恢复的清单告警，发生次数为 1。
- **复验边界** 另复测授权请求下四类列表分别超时、默认关闭、独立引擎信息检查、暂停及恢复进程、保留激活套接字时不启动已停机的服务。宿主 Nginx、Squid、Docker PID 未变，临时文件已移除。未覆盖其余命令独立卡死、Core 停机期间主动采集或其他安装模式。该检查仅对 Linux 系统版开放。
- **本地回归** 运行 Server 测试项目的 `--event-alerts-only`、`--docker-observation-only` 和 `--docker-resources-only`。focused 文件只摘录各命令对应的 Docker PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| docker387-systemd.log | `7a853c5f92a5efe63d6a02959444463a86307f1c8b90a27bf04acd98bafa60ad` | [原始输出](evidence/docker387-systemd.txt) |
| docker387-focused.log | `19cd2757258bb6dd39690ef5bd1c8a30d614a9c4497c4fd4e6cad55558794587` | [原始输出](evidence/docker387-focused.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux387.log | `4ee2a7b766fb3cfec63d39ae1858099463eddc844828c19436359b29fb68dd88` |
| docker387-build.log | `3418d77f5ebb235c29b1be4695ef4fa46ad3f671a35ce1d70f6dc8a8d999f117` |
| docker387-docker-observation.log | `7499a2b8a29cfa051050eb62eb0db57e66f5e718eaaea5df5fe5771dcacdf133` |
| docker387-docker-resources.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` |
| docker387-event-alerts.log | `d7166761be6ac835b4fe5d220c9c2f9b58da4f8f97afad4e2e5f55deedba0b91` |

<a id="ufw-default-reject-388"></a>
### 第 388 轮 · UFW 默认主动拒绝及独立恢复

**LinuxSystem** 使用 `0.3.0-dev.stateless388` Linux x64 包，SHA-256 为 `b81ad9ddff236199f5a164f3300b49d253549424a9366f952f76e6b04890222f`。变更涉及 Core 的评审绑定和 Helper 随附的控制台脚本，使用完整发行包启动两者。生产代码见 `30106b048`，本轮[完整实机脚本](../../Tests/Server/ufw-systemd-live.py)见 `affa5e0e6`。Ubuntu 上运行 [run-squid-systemd-linux.sh](../../Tests/Server/run-squid-systemd-linux.sh)，传入 systemd-nspawn、解包的 `payload/linux` 和 `ufw`。私有网络内使用独立对端、新建 UFW 配置和非 root Core。

- **原生对照** 先在单独的私有环境用 Ubuntu UFW 将两个方向设为 `reject` 并重载，内置策略仍为 DROP。IPv4 与 IPv6 各自使用端口不可达响应，两个方向的 IPv4 TCP 均收到连接被拒绝。probe 文件中的长行截取前 260 个字符。
- **生产路径** 先经 HTTP 把入站从 deny 改为 reject，再把出站从 allow 改为 reject。操作号分别为 `d5d4021d-2444-4a85-b35f-52296842f3f6` 和 `80f9b74d-0b89-4a9d-be7e-9d498d1bf544`。重载前后核对默认配置、两个规则文件和两套内核表。先匹配显式拒绝规则时，尽管错误相同，默认链计数不足，评审未签发。出站经过 deny 恢复 allow，入站回到 deny，原生快照与基准相同。
- **恢复与退役** 移除管理端口显式放行后，入站从 allow 改到 reject 使管理检查失败。独立控制台恢复原策略，操作 `264a6347-98ae-49c9-8c3c-944a61005e99` 在 Core 重启后仍可查到 Restored。另复测中途强停、未决阻止停用、12 个旧指令和旧状态路由未开放。全部探测中放行端接收 205 次，丢弃端 0 次，目标端 26 次。宿主三项服务 PID 不变，临时上传和目录已删除。
- **配套回归** Ubuntu 普通账号运行 [ufw_guard_checks.py](../../Tests/Deployment/ufw_guard_checks.py)，17 项全部通过。本地 Server 测试运行 observations、firewall-read、firewall-reviewed-recovery、windows-firewall 和 firewall-boundary 五组 `--…-only` 检查。Windows 仅为本地回归。本轮不覆盖跨端操作、实体断网、IPv6 对端流量、UFW 启停或其他安装模式。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| ufw388-live.log | `18bc5530831ddb693196d82c9b26e95b615aab5ee9fca949f3188589bd39decc` | [原始输出](evidence/ufw388-live.txt) |
| ufw388-guard.log | `251519a8466172eb18d8d5e85b7f2623274d2e3c9a227d9c4cb3ff327d13378f` | [原始输出](evidence/ufw388-guard.txt) |
| ufw388-probe.log | `7b522f8eb4bfc900ba93c69dfd94c105fd17d28709a300e76ff46c20e01dec01` | [原始输出](evidence/ufw388-probe.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux388.log | `457fb44bcdb08e915803ee3b551220eeda927b09ebe5a5d646b8d6f643ec7748` |
| ufw388-build.log | `5a6c7d136311681649df76a77b0b5c7eb12ca4211c4bb347d3aca3011d6ac2a0` |
| ufw388-firewall-boundary.log | `7308ea25619fbf8bbfc08883f1a01cab6a373913dc0ed70f015156a34fe15aec` |
| ufw388-firewall-read.log | `a8d6761bcdf539798373ebababb05c9f15a6c87c4f562ce20531b8723a2978b0` |
| ufw388-firewall-reviewed-recovery.log | `08489c7db8fe4f4e6137a27125a3e4feddd6a717dc1a376fc7543bc2ef4a73c7` |
| ufw388-observations.log | `a173299c238c0c98507705c5039d25c94d02104219e97202969536d11168af06` |
| ufw388-windows-firewall.log | `58d7a622fb41e508c7f47cc4e26bd1c082aa8b454f8e076479c4b94654246a4c` |

<a id="ufw-handoff-389"></a>
### 第 389 轮 · UFW 入站和出站默认主动拒绝跨端交接

**LinuxSystem** 使用[388 版发行包](#ufw-default-reject-388)与 `a8aec39e5` 的[交接测试](../../Tests/Server/drive_nginx_handoff.py)。分别执行 `ufw clients <private-directory> incoming-reject` 与 `ufw clients <private-directory> outgoing-reject`，每次在独立的 Ubuntu 私有 systemd 环境启动，先用原生 UFW 记录目标配置和规则，再恢复原值。桌面 SDK 和 [Android 模拟器](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)通过隔离通道访问同一 Core，独立对端核对 IPv4 TCP 行为。

| 方向 | 桌面操作 | Android 接回 | 桌面写入后、接回后、桌面复核时对端观察 |
| --- | --- | --- | --- |
| 入站 | `c92354c3-b144-4769-8801-cec6ecbe44fa` | `6260195d-83a8-40b5-9cd6-c903d338793d` | 主动拒绝、超时、超时 |
| 出站 | `a8dd5b65-4d05-4680-b58f-61e9b7e8320e` | `41786f53-5cc9-4d8e-8a22-6c29448a3e7a` | 主动拒绝、放行、放行 |

两轮均核对默认配置、两份规则文件、两套内核表和控制探测 101。接管端不能访问桌面回执，恢复默认策略后再用旧快照提交遭拒，未决记录为空。桌面重读原修订后，旧回执、评审和接管前的批准仍被拒绝。宿主服务 PID 未变，交接目录和上传均已移除。输出中 PAM checks 0 为个人版额外交互次数。本轮未验证实体平板、IPv6 对端流量、物理断网或其他安装模式。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| fw389-incoming-reject.log | `402b943208c4343d3de1b02c47f3018942c440d8504d0c4469850965477d63c6` | [原始输出](evidence/fw389-incoming-reject.txt) |
| fw389-outgoing-reject.log | `d5c296822f92d057c8f9d7cd26d422d07af3e3758dcd875692585e04fd851e48` | [原始输出](evidence/fw389-outgoing-reject.txt) |
| fw389-apk.log | `2ebe401b81acd999b344ef7245222deeec4457768e7b34e38722b6b9fe481aea` | [原始输出](evidence/fw389-apk.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| fw389-android.log | `9492e7fd6c569135a05017c9f929956421e2fde91b75ac5c988476ad6c40682b` |
| fw389-desktop.log | `4fb81695d366fcbdd1880989e472114c33b36671984a6bdd9e5c6093c73c2410` |

<a id="firewall-retention-390"></a>
### 第 390 轮 · 防火墙操作结案与归属证据保留

Core 的 SQLite 预检与卸载协调器见 `5941c74f4`，实机脚本见 `2f551b1b4`。预检在安装引擎调用的 Server CLI 内执行，使用 `0.3.0-dev.stateless390` 两个完整 x64 包。Linux 包 SHA-256 为 `8da870004b666ab22609baf52b5299d0dfde5076484a268f3028d5cfdc62dd73`，Windows 包为 `fbded055423f3113ac9b3693c4a7953022097403a461113e7584373b3394a0fc`。

- **P5 范围** 在新装测试库的空 `firewall_rule_responsibilities` 表写入随机标识、代次 2 和 32 字节占位数据。未决操作为空时仍须在停服前得到 `retained=firewall.responsibilities`。核对标识、代次和内容后仅撤销该测试行。测试不读密文内容，不涉及删除系统规则、安装器放行引用或实际业务记录。此项没有提供自动销毁历史归属凭据的入口。
- **LinuxSystem** 传入 systemd-nspawn、Linux 发行包和 SHA-256 运行 [linux_system_guardian_boot.sh](../../Tests/Deployment/linux_system_guardian_boot.sh)。私有启动环境中，清空被拒时 Server 和 Guardian 进程保持不变。移除合成记录后预检通过。另复测晚到的 SQLite 内容变化、原身份恢复和最终清空。同时复测 Core 离线时独立续期服务写入受保护扫描记录，Guardian 接管事件，保留或清空平台数据后重新接回运行中的工作负载。宿主 Nginx、Squid 和 Docker 进程号未变。
- **LinuxUser** 在临时用户目录执行 [linux_user_stateless_acceptance.sh](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，传入发行包、摘要和 `false`。拒绝时 PID 文件内容与进程均保持不变。另验保留重装、显式清空后新身份与清空中断后的修复。
- **WindowsSystem** 在 Windows 11 Home 虚拟机执行 [WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，指定解包目录和 `-Mode windowsSystem -ExerciseSqlitePurgeOnly -ConfirmMachineChanges`。防火墙责任记录单独阻止清空。后续 SQLite 原地变化令清空停止，原身份重装后完成清空，复核没有残留服务、进程、安装与测试上传。windows-pass 文件只保留原输出中的 PASS 行。
- **WindowsUser** 本地共享 [PowerShell 预检](../../Tests/Deployment/windows_purge_checks.py)通过保留、责任记录存在和视图替换检查。另用[协调器管道](../../Tests/Deployment/uninstall_sqlite_revision_checks.py)核对用户和系统两种模式的修订变化，删除动作均为模拟。个人版未实机安装，尚需交互式 UAC。
- **本地** Server 项目的 `--host-storage-only`、`--purge-ledger-cli-only`、`--p5-uninstall-only` 均通过。缺表、视图和非规范名称均阻止清空。责任台账只按存在性保留，检查不会判断原生规则当前是否在用。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| fw390-linux.log | `efa923566d238a66d1d1e5e931f3b9e9f08bf01e668ce3e01508cac45781a950` | [原始输出](evidence/fw390-linux.txt) |
| fw390-ubuntu.log | `f8e3c5496f8163caccb94db8cf1cbaa7681e63db70db1b293667c6c061e21be2` | [原始输出](evidence/fw390-ubuntu.txt) |
| fw390-engine.log | `df32d9647fa09f583ccddd98379abaf8566aba7415a11f5a3a2ed23a39e63ae4` | [原始输出](evidence/fw390-engine.txt) |
| fw390-pipe.log | `323b74c763b504346f09e21c5b1f09f65c6484101e90dfd6056f2317d87ae314` | [原始输出](evidence/fw390-pipe.txt) |
| fw390-windows-pass.log | `d74b4cc703a05601d39dd19a79a3e2109a46012f3813dddf426edc47c801b432` | [原始输出](evidence/fw390-windows-pass.txt) |
| fw390-clean.log | `4b344ed53ec336dfbef162432d4378919eb04766fe8eecb9d7ab4e27cff6c4e8` | [原始输出](evidence/fw390-clean.txt) |
| fw390-host-storage.log | `55228f7d0f46defafe802543e05f8b8c08f2b28c809a4ed8e195854d24e3f5fd` | [原始输出](evidence/fw390-host-storage.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux390.log | `4ff786f86ee90126238a5c2e6c61b3a8d1c3d384ee49a01621e127420968bb4e` |
| build-win390.log | `d0f1fbbb4f575ef91c874d3dd1dc99a6452bdda8c071d7c0db1ec33635ca0436` |
| fw390-build.log | `4424a06587a1b796e42debebdcbf350b9bd996a1258efc2969af8d4c649f8f9f` |
| fw390-linux-user.log | `f8e3c5496f8163caccb94db8cf1cbaa7681e63db70db1b293667c6c061e21be2` |
| fw390-p5-uninstall.log | `b0da0a24c2668b9a775c56ae2749a28871399eca5a4d65cfdba28dcb73a8c343` |
| fw390-preflight.log | `97cc4d4fa668cd548daf6aefc957df45fc460378f2a199d529136c9236dbefa7` |
| fw390-progress.log | `097ef709f868af5b4552ed57724008e5597c50382a5d52b86055206f15f664d5` |
| fw390-purge-ledger-cli.log | `5d9f1b29e5105cd4a2cbc02b62a3d79232f14e68be543e23bb8182a71dce7361` |
| fw390-stage.log | `b6d0bd2755de32f8ed66ccd3dc15ec1a5a2ff6cd43ab371179469fa58332ec94` |
| fw390-windows.log | `5c8339a6344263ec2ccf39b7099b4b6c123cd50818df26627af4e5dd5e296959` |

<a id="ufw-tablet-391"></a>
### 第 391 轮 · 实体平板接管单条 UFW 规则与双向默认策略

**LinuxSystem** 在 Ubuntu 私有 systemd 环境复用[388 版](#ufw-default-reject-388)与 `19aec3da5` 的[交接驱动](../../Tests/Server/drive_nginx_handoff.py)，分三次启动。桌面 SDK 和 SM-X510 的[隔离平板包](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)使用生产身份登录同一 Core。私有环境通过 SSH 和临时 ADB 回环端口接入。每次按指定传输、主用户和 APK 哈希核对设备。单条规则使用第一次测试 APK，后两次使用增加 Windows 交接入口的第二次构建，三次使用同一应用 APK。

| 场景 | 桌面操作号 | 平板操作号 | 独立对端观测 |
| --- | --- | --- | --- |
| 单条入站规则 | `98c8d07d-d6ee-4587-8877-1f34e777999f` | 更新 `ba3072a2-2094-4deb-bf2b-c8b709cceda8`，移除 `c968fd30-da4c-47a8-b74d-d7fc09ee2a15` | 放行、主动拒绝、超时 |
| 入站默认策略 | `fd6f8d88-b4f3-4c07-8878-9fa162f8c018` | 恢复 `85970e39-97a6-4365-8517-e193d6192994` | 主动拒绝、超时、超时 |
| 出站默认策略 | `700a1c2e-50db-4516-bd32-6a27645a6ccb` | 恢复 `e0d6d6a7-b7dc-47d5-88e9-201687b23a62` | 主动拒绝、放行、放行 |

平板无法读取桌面回执。单条规则用旧引用移除遭拒，重新读取后移除成功。两项默认策略均复核原生配置、双栈过滤表和控制探测。即使返回最初的修订，旧桌面仍无法查询回执、发起评审或使用旧批准。三个通过场次的宿主服务进程号均未改变，临时映射与交接目录已移除。

单条规则首次遇到 ADB 命令失败，入站默认策略首次、出站默认策略前两次交接遇到临时映射丢失。四次中断均未计入通过。核对设备、映射与交接文件后分别从新环境重试。出站最后一次使用 `861c562ae`，桌面写入核对完成后才开通临时映射，再次核对主用户和机型。驱动测试通过 10 项。ADB 中途重启仍会终止本次验收。客户端验证覆盖应用服务层，探测覆盖 IPv4，未验证 IPv6 实际流量、全套界面操作、UFW 启停或物理断网。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| fw391b-reject.log | `0ec5a52f2ab05feb39c013a225984c82872c53b82d6295d6ce02be632ee727b9` | [原始输出](evidence/fw391b-reject.txt) |
| fw391c-incoming-reject.log | `c7103610af0b14e818b0e89b2f68a579e690497c62b348f1bc86a309c8cf7429` | [原始输出](evidence/fw391c-incoming-reject.txt) |
| fw391e-outgoing-reject.log | `1b58cb80aa250bc74f3aaccbed0a18bad54e151d9c5dec1430a5498a9b5ab286` | [原始输出](evidence/fw391e-outgoing-reject.txt) |
| fw391-apk.log | `ffcec8b39b92f062795de4762684d3abed3e33f05f884e4c635af822d167c16d` | [原始输出](evidence/fw391-apk.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| fw391-android.log | `0bb131298825b59a0612364c5f0674effc0fab16eb60d683689a7ffda16831b8` |
| fw391-driver.log | `7b92a2e3516474a61807631433780426db192ea44d0c6416795734623264c73f` |
| fw391-reject.log | `4eb857caac240788c07e66c59e74464c88ae32d325617b610b1644977d201fdc` |
| fw391b-incoming-reject.log | `f5c1adc163c88568d7e8096fb9b9de43b0591cd64935fcbae0c79892f7b401c0` |
| fw391c-outgoing-reject.log | `13ef49f0e825bc055adf4405e264efc97de9fa9022cf87f852d9c71f26364822` |
| fw391d-outgoing-reject.log | `4afdb888152eb060d8bbbff4cf72cb4344237fde169841e7fa9e6aa69eecba69` |

<a id="windows-tablet-392"></a>
### 第 392 轮 · Windows 系统版与实体平板直连交接

**WindowsSystem** 在空白 Windows 11 Home 虚拟机安装 [390 版](#firewall-retention-390)完整 win-x64 发布包，覆盖正式 Core 注册、配套 Helper 和平台清空。仅在此安装开启 WindowsGuard，重启 Core 后原 Helper 进程连续。使用 `e876041b4` 的[独立控制台驱动](../../Tests/Server/windows_firewall_guard.py)与[平板测试包](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。SSH 主机密钥已固定，桌面 SDK 和 SM-X510 通过局域网 HTTPS 直连同一个地址，登录前核对叶证书 SHA-256。未做端口映射。平板仅取得访问管理端口的临时放行，测试规则来源固定为桌面。

| 客户端 | 操作 | 操作号 | 原生存储和独立 IPv4 探测 |
| --- | --- | --- | --- |
| 桌面 | 创建 | `5b03efde-02cb-46c4-991b-7b5c29807310` | 无规则时超时，允许后可连接 |
| 平板 | 接管并更新 | `6953695e-193b-459d-9fa2-9cfbcc2bbda9` | 允许时可连接，拒绝后超时 |
| 新桌面会话 | 接回并删除 | `3d63abb3-4f40-4a92-b007-17eb7289ee08` | 删除前后均超时，原生规则已消失，恢复基线 |

两端核对 495 条规则的公开范围摘要。接管时拒绝旧修订，旧桌面失去审批、预览和回执访问权。新会话无法读取两笔异端回执，桌面接回后平板仅可观察。管理端口和对照端口结果始终符合预期，Core 进程连续。临时账号和配置文件、控制规则、恢复任务均已移除，Public 恢复关闭。

三笔操作均 `pending=0`。正式卸载计划 `uplan-78dc25f987a9426493c948de5970eaef` 完成六项，最后清空平台数据，系统服务与安装目录已移除。三份独立回执逐笔比对 SHA-256 未变，复核后仅清除匹配的测试回执与本轮部署目录。范围限应用服务层、单一来源与端口。未覆盖整机断网、全局策略、个人版或完整界面交互。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| fw392-direct.log | `987b5fe8799c6f4c997455fd6e590dd897ec6e8b43e5e9966808e53b25b17719` | [原始输出](evidence/fw392-direct.txt) |
| fw392-after.log | `ff246d66bcc2125efb395f0dc42694e88709de91863edc5e34f5e30f71b5d96d` | [原始输出](evidence/fw392-after.txt) |
| fw392-purge.log | `f4070ceab8a3916ad88127211f74034a0ec511f2c2c00c2333da1ba9ace4848f` | [原始输出](evidence/fw392-purge.txt) |
| fw392-postpurge.log | `85e8cd51d141df11e8ab6b25bbd382eb3aff0f18a88016dfa9c183b5cf59a7e6` | [原始输出](evidence/fw392-postpurge.txt) |
| fw392-clean.log | `b5118c2b0943341c55a8874896a5449aec429d51d3d8849b15e78f6afeca4c2d` | [原始输出](evidence/fw392-clean.txt) |
| fw392-apk.log | `d24b8765e895543c57359630a891cab457d17af83720b5cb634c53b193036a77` | [原始输出](evidence/fw392-apk.txt) |
| fw392-driver.log | `74b2b9033d6ec2f7f2d605fd27b63dcc362f84384ad33dea3c8020fce81f1151` | [原始输出](evidence/fw392-driver.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| fw392-android.log | `6643f0819005d8cb04a858ea60ed7ee2de6dafc97d739d2636b5283c5fd8dd17` |
| fw392-enable.log | `000d75c3f92c2eb46f55c0ef1c8c4556ea419ca4c7aac452cd3deab9c1d03a6f` |
| fw392-install.log | `758ec33378f9fe2630d8cf270bae97a08b5ad89e1fdc2b2569c67c8a5a9055ed` |
| fw392-preflight.log | `74241c1c9e2eb35b6ec5d619885168359afae380c68c51b22bd11f0da9edfc08` |
| fw392-stage.log | `715907130b0675597029ba7ef09d24a801df2ca129287563ef41390969f415c9` |

<a id="database-tablet-393"></a>
### 第 393 轮 · Linux 系统版双引擎目录、实体平板和重装隔离

Ubuntu 私有 systemd 环境使用签名源准备 PostgreSQL 16.16、MySQL 8.0.46。在[双引擎脚本](../../Tests/Server/run-database-systemd-linux.sh)中选择 `--system-install`，使用[390 版](#firewall-retention-390)完整 linux-x64 包，覆盖正式系统安装、非 root Core、配套 Helper、保留与清空重装。两个 PostgreSQL 和两个 MySQL 原生服务在 Core 及 Helper 停服期间持续响应，四个进程号及标记行保持不变。客户端走隔离通道，数据库驱动使用 TLS。应用及测试 APK 同[第 392 轮](#windows-tablet-392)。

| 阶段 | 实机核对 |
| --- | --- |
| 授权 | 检查私有签名 CRL，其他用户、缺密钥、篡改头部、错误口令及错误实例标识未取得目录访问。 |
| 客户端 | 桌面 SDK 和 SM-X510 [数据库界面测试](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/database/DatabaseLiveTest.kt)只读到授权表 PostgreSQL `public.acceptance` 和 MySQL `sample`。缺密钥时平板没有测试入口，验证连接前没有读表入口。桌面撤权与平板注销后分别清除结果。 |
| 保留重装 | 安装 ID、主体和工作区相同，旧连接返回 409。加密配置可重新建立连接并读取两份目录。 |
| 清空重装 | 安装 ID 与身份范围改变，旧令牌返回 401，旧连接返回 409，实例无凭据引用。重新授权后恢复读取。 |

[安装核对脚本](../../Tests/Server/database-install-live.py)逐次复查引擎和数据，最后移除测试安装。保留回执为 `uplan-38155f291367446d8c4af5d25bced3c7`，两份清空回执见原始输出。临时映射、上传、私有交接目录及本次数据库根已清理，宿主原有服务 PID 未变。本轮覆盖外部原生数据库观察与身份隔离，未覆盖受管实例接管、维护写入、断电恢复或 Windows 个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| db391-live.log | `3c7fef522a357453c53700f0db3d80eef8dfbb06ee1dfbb461ccbdec7617ea4f` | [原始输出](evidence/db391-live.txt) |
| db391-clean.log | `f28e29cddc30d96d1c0292f1eaf3d6f73ce0514971c1d1009b31c3f977fdbf1d` | [原始输出](evidence/db391-clean.txt) |
| db391-base.log | `b44ee9db125724af9dbc1fbcfa2f9fa78b143ec24255d88f78d840f2d4cac787` | [原始输出](evidence/db391-base.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| db391-desktop.log | `c9b7cf338c3b6f9e6e4870f87c64ad21fd7fcb38b9a72f1baaff0133a368cc12` |

<a id="subscription-tablet-394"></a>
### 第 394 轮 · Windows 系统版转交订阅至 Ubuntu 系统版与实体平板

按[跨机订阅转交步骤](RelaxKonOS.BusinessTransfer.md#跨机订阅转交验收)执行。两端使用[390 版](#firewall-retention-390)配套的 Server 和 Helper，覆盖正式身份绑定、重启和 Windows 卸载检查。输入为合成订阅。Windows 系统版运行在独立 Windows 11 Home 虚拟机，Ubuntu 系统版在私有 systemd 环境启动。SM-X510 使用 `156151a87` 的[订阅恢复测试](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#跨主机订阅定义恢复)与 `861c562ae` 的驱动，通过 SSH 和临时回环映射访问目标 Core。移动端不接收转交密钥或两台宿主的恢复密钥。

| 环节 | 核对结果 |
| --- | --- |
| WindowsSystem | 临时普通账号使用 SID 绑定恢复停用的订阅，经当前 Core 导出并转交给新的主机及主体。旧会话、错误确认和重复移除遭拒。单独移除订阅后，保留的档案继续阻止清空。重启后回执与档案仍在。移除测试档案、恢复密钥、绑定与账号后清空，回执 `uplan-c72057f3e03e4fd5877c84651834f49b`。 |
| LinuxSystem | 正式命令接收的中间密文 SHA-256 为 `339f576eee7be26ea702338827b06551ea0295cd9edafb407ffbb1d44f6ccbeb`。拒绝错误转交密钥、来源备份、直接使用中间密文、缺确认及来源变化。 |
| 实体平板 | PAM 登录，来源备份、中间密文与不同来源地址均返回 400。目标密文恢复一次得到停用订阅和未启用的档案，重复请求返回 409。再次导出并注销，安装包内命令以目标身份及密钥验证导出内容的摘要与源订阅一致。 |
| 接回与移除 | 重启后新 PAM 会话读到一条订阅。重新授予定时任务后拒绝移除。解除引用后仅移除一次，重复操作遭拒。重启 Core 与 Helper 后可重新读取回执，档案保留。 |

首次运行完成 Windows 导出和清空，接收端准备阶段缺少本地缓存的容器工具包，未计为跨机通过。第二次从 Ubuntu 软件源临时提取容器工具，接收端拒绝检查通过，平板映射中断，本次交接未通过。最后使用新身份和新密钥从 Windows 重新导出。宿主服务 PID 未变，测试目录、交接文件与临时映射已移除。平板仅移除本次安装的两个隔离包，原有应用包保留。另通过 Server 测试程序的 `--business-transfer-only`、`--subscription-recovery-only`、`--module-boundary-milestones-only`、`--firewall-boundary-only`、`--host-storage-only` 及 `--purge-ledger-cli-only`，其中防火墙 31 项边界检查与签名模块加载均通过。

范围限合成订阅定义与应用服务层，未验证真实订阅源拉取、系统文件选择器、其他业务域或个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| transfer394-live.log | `dd3c4722853fb015cadee93b54699406b0441ed4395d11c6b63c4cf70869d17d` | [原始输出](evidence/transfer394-live.txt) |
| transfer394-clean.log | `b5118c2b0943341c55a8874896a5449aec429d51d3d8849b15e78f6afeca4c2d` | [原始输出](evidence/transfer394-clean.txt) |
| transfer394-apk.log | `5e1aaba46aa880f0b57142b5fb162db6517f420e7c5c6e8f38c511422e5f9e21` | [原始输出](evidence/transfer394-apk.txt) |
| transfer394-tablet.log | `0c387d2b9269c3425568ff083c092f45422a761e831b535009e43441f1961d26` | [原始输出](evidence/transfer394-tablet.txt) |
| transfer394-business-transfer.log | `e3ce0108aee9577546443f074bca526e818e8a5217d27b7062daaeddbad4f48b` | [原始输出](evidence/transfer394-business-transfer.txt) |
| transfer394-purge-ledger-cli.log | `5d9f1b29e5105cd4a2cbc02b62a3d79232f14e68be543e23bb8182a71dce7361` | [原始输出](evidence/transfer394-purge-ledger-cli.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| transfer394-adb.log | `4fcc7e70d4cf651c4f069c40909224799d9687a64dbd4e03968be1da8d9fd411` |
| transfer394-android.log | `4bc57a83e253de3ee52edb53f276a262f5f4907b8e53cb266e51290162f71250` |
| transfer394-firewall-boundary.log | `7308ea25619fbf8bbfc08883f1a01cab6a373913dc0ed70f015156a34fe15aec` |
| transfer394-host-storage.log | `55228f7d0f46defafe802543e05f8b8c08f2b28c809a4ed8e195854d24e3f5fd` |
| transfer394-incomplete.log | `8b7aa5dc453b42fb4c3946255c748b4f27670ca0080954e42bcfd859bb96874d` |
| transfer394-module-boundary-milestones.log | `928ea8a6e763ca86163c31c6bde078fe429e4b1e9e31c1b9b79bb155259274b9` |
| transfer394-progress.log | `091bfcf318e32ce754ad717a5872bbcefc2cd6e3287e609156a4bf0492894a44` |
| transfer394-stage.log | `0adbcb9e602edffc7f617ab6b5c7de39a9933c21ba52b1f1feb550d19340467c` |
| transfer394-subscription-recovery.log | `e8393a60da18d7e380dff75ff92fcbe8a7a34c499050fe8bc0373ffb7588a5df` |
| transfer394-unit.log | `5ba88043e09b02ca733c0f71b9f5123b72432d5437cf4bb750793fbb49501ebf` |

<a id="smb-ownership-395"></a>
### 第 395 轮 · Windows 系统版 SMB 空清单维护与 Ubuntu 回归

2026-12-28，FileServices，P2、P5。生产改动 `d10cb0ad5` 涉及 Core 注册、本地维护命令、两端共用的清理检查和正式卸载脚本，使用 `0.3.0-dev.stateless395` 完整 Server 包。win-x64 与 linux-x64 的 ZIP 摘要分别为 `5de02857b6388ef955fd549c34d7315dfc07f6e9a1190e5963fe7e59668b1dca` 与 `026bf9d955fec65a3168010c4c74d381371acb1690d7d82092925b7ac65d9ce3`。下表的空归属指本安装没有待处理操作、归属记录或 Windows 安全记录。系统可以有独立共享。

| 模式和入口 | 复核结果 |
| --- | --- |
| WindowsSystem · Windows 11 Home 虚拟机 | 初始安装 `rki-3c5cfd26f2cf499adde6c7cb7f90b8a7`。复用 [WindowsStatelessAcceptance](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 中的台账夹具与阻断断言。非空时保留数据选 smb、清空选 frp,smb 都在停服前被拒，六项服务 PID 未变。撤销夹具后得到 `component-check-ok smb-ledgers-empty`。 |
| WindowsSystem · [共享路径保护](../../Tests/Deployment/WindowsShareRemovalLiveChecks.ps1) | 程序根或数据根下的持久与临时隐藏共享共 12 种组合均在停服前阻断。独立隐藏共享位于两根之外，核对安装身份后使用 `-SelectSmb -PurgeTestInstall -ConfirmIsolatedMachine`。组件回执 `896397ae-0bd2-4df1-8a49-34ebc8363826` 五阶段通过，卸载计划 `uplan-f05206dc7cf14bbdb1cb288758714a41` 六阶段通过，最后处理 platform.data。共享及 UNC 读取保留。 |
| WindowsSystem · 保留与重装 | 计划 `uplan-e58c54966bfa4811bb4dbf61155cdc0c` 仅选 smb，内外回执 `626c25d4-b50a-4365-b6d1-ef3b4444c32f` 摘要相同。重装接回 `rki-43877998e6cee0e028a18e311de9f3f1`、原回执与 LanmanServer PID 3140。首次远程命令超长，未执行，拆分安装、保留卸载和重装后通过。rejoin-pass 仅摘录 rejoin 输出中的 PASS 行。 |
| WindowsSystem · [正式服务与 Helper](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) | 使用 `-ExerciseManagement -ConfirmPurgeAndReinstall`。真实登录后创建共享，修改备注，读权限升至读写再降回只读，实测 SMB 读写且目录 ACL 未变。替换目录、原样重建共享后旧评审均失效。控制权交接后旧会话只读。删除定义与显式卸载 smb 均被拒，未产生删除回执。 |
| WindowsSystem · 单独清空平台 | `uplan-003c2dbc55bc4cc4a54dbf8eb4f9e84c` 完成六步，保留共享描述符、目录 ACL 与原文件。新安装 `rki-0f75bb53ee5b8dc3778799b0315e7fa0` 发现外部共享，未取得归属或旧回执。清理测试共享和临时账户后执行 `uplan-e832cdb20e22477abd769f10abf19bdb`。复核原外部回执摘要与服务 PID，清理测试文件后无平台服务、测试监听或临时账户残留。 |
| LinuxSystem · [Ubuntu 独立 systemd 环境](../../Tests/Deployment/linux_system_samba_live.py) | 私有挂载、嵌套 include、第二个 smbd、不可核实来源、未决事务与外来归属均在停服前阻断。同字节更换 inode 后旧移除评审失效。空归属时保留卸载并按原身份重装，随后按顺序清理 SMB 和 Mihomo，记录 `34701f0e-933f-406f-8974-03b63a63b42e` 和 `851d488b-8281-4885-a0b0-5ca80b071904`。独立 Samba 主进程与配置保留，平台清空后仍可认证并通过 SMB3 上传和下载。宿主 Nginx、Squid、Docker 的 PID 未变。 |

本地通过维护命令与台账异常测试、Windows 路径和选择组合检查、12 项 Samba 测试与启动器一致性检查。本轮没有删除非空受管共享，没有验证 Windows Server 角色或个人版 UAC。Windows 同名重建仍缺乏足以安全删除共享的创建连续性证据。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| smb395-ownership.log | `9ea245eaeeeffb40f2c048f95fccf5e56006e116634118ed4c14316041e22ea9` | [原始输出](evidence/smb395-ownership.txt) |
| smb395-live.log | `fcbf4ee7a5f890794ada9aed010826e934f74bf08f2613ddb4aa4577ee8e51d5` | [原始输出](evidence/smb395-live.txt) |
| smb395-retain-result.log | `c0a48aea0c89187ec54c393af8a20fd0c2ee5d0be8d2e6d9e0fe64a48d4a5754` | [原始输出](evidence/smb395-retain-result.txt) |
| smb395-rejoin-pass.log | `4ad5424a25261cf9349b5b450b15437fd067ba2f114a074f081ea52f397f60ec` | [原始输出](evidence/smb395-rejoin-pass.txt) |
| smb395-api.log | `7091cbef7b2f32c548e60733df1685ae1776f32f04558eb1d9d05dd911469677` | [原始输出](evidence/smb395-api.txt) |
| smb395-purge.log | `2724a02d3079fb5aebe650a1ba667e48513a5944241adc42fa789bdec870436b` | [原始输出](evidence/smb395-purge.txt) |
| smb395-clean.log | `eb92cd2ec8a477d5d6adcfe9eca3cb88233cb6cf4a52a83f4811362cddcd1738` | [原始输出](evidence/smb395-clean.txt) |
| smb395-linux.log | `a0340e11087736e0c87f06a9d93a94d21b30890951cc32bb606f9ed9b3897d31` | [原始输出](evidence/smb395-linux.txt) |
| smb395-paths.log | `11826deab915ad863599f62e744b5f9541eaafd3f69c3148af97b2e7e164ea43` | [原始输出](evidence/smb395-paths.txt) |
| smb395-retest.log | `25144c5a569dbf81d6864a24a0d7da20e7e8e1c9a91b80ea7ed679dd0a81a4ed` | [原始输出](evidence/smb395-retest.txt) |
| smb395-select.log | `2333a3a9e7fbe36bc6f2e493d26cb151ba2f7e0d9375d37e0f2fbbaad61385fd` | [原始输出](evidence/smb395-select.txt) |
| smb395-samba.log | `88f312c1e2da83e21cddc80848a541a3a59aec6be14cfe1433819b1074400727` | [原始输出](evidence/smb395-samba.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux395.log | `bff695ee161ba3ccd866ce073f452c29798b4eccdd30bba87abd3bf1d4cdb732` |
| build-win395.log | `f3acb2b457ec9adee2e2a530dc48951f314ba3b58efa37c982ab7c600e2b6c65` |
| smb395-build.log | `051249b0f20e2d600919cf348d71e30687df0d3698a7732a920bbaeace4cb42a` |
| smb395-install.log | `7a1e5428f329505c3787ab0ea8798280b28919d690923bd8ed7bc27be86540b8` |
| smb395-preflight.log | `8663684280fc896569df6bfc60034a9b9afd8b1ec2da26216fb19c00ce5c5681` |
| smb395-rebuild.log | `f137d39e3d125daf38eab6285258bf097d7c7c584c559a5e4d2193f6acee7213` |
| smb395-reinstall.log | `2d0aba4697460fb9ec9d84b463160fa21082ee36018d0b203d503b4db2fe5bc6` |
| smb395-rejoin.log | `2dfcb6262361065ee4825ff05c3105211ffecb39a37c8007aa215d8e996dee2b` |
| smb395-retain.log | `135273ab6b3133e1ab04ea7a956cf9200cba1df56273da1aa196e25d0372dc2d` |
| smb395-stage-api.log | `e5b9ccaeaf11377ce932ec725bb1ee686fd933efa34f001b09a7fceca738c1ee` |
| smb395-stage-tests.log | `22acad502791cd932f2f57669e7261bde297f4acad762e084b7c1db4b0a51052` |
| smb395-stage.log | `9879e66f7945ac31ca8f7ba46c644b6a95876fb3f14f5112bdad5403b0705e48` |
| smb395-unit.log | `25144c5a569dbf81d6864a24a0d7da20e7e8e1c9a91b80ea7ed679dd0a81a4ed` |

<a id="postgresql-snapshot-396"></a>
### 第 396 轮 · PostgreSQL 多实例维护资格与计划的一致性

2026-12-28，P3、P4，本地回归。原代码在第一个实例已通过核验、附加实例查询抛错时，仍发布第一个实例的维护资格与备份计划。新增[回归用例](../../Tests/Server/RelaxKonOS.Server.Tests/DatabaseMaintenanceEvidenceChecks.cs)后，先在原代码运行 `--observations-only` 复现，修复 `1c0d1a41f` 后重跑通过。

同一轮各次读取的实例标识与端口集合必须一致。附加查询中断、清单为空或缺失、项目重复、端口改变时均保留原生候选，放弃本轮维护证据。清单顺序改变或实例修订号不同不会误拒。另跑 `--postgresql-only`，包括 32 项自动备份检查。red-error 为失败日志的异常行，focused 为修复后的对应 PASS 行。本轮使用测试查询宿主，未计为实机维护接管。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| db396-red-error.log | `28075110bd601ba53f848feeecb17c2f7cfb3718fb4042a60892936e74302aed` | [原始输出](evidence/db396-red-error.txt) |
| db396-focused.log | `99dc100fe368e3b214e184ee68255a06b6a8c499650557cc2a9c421b499bf3e6` | [原始输出](evidence/db396-focused.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| db396-before-build.log | `d6d4d7ac213bfb7e542c65c94d314d6d36af339c3ef6594141c46e6b4112f3a1` |
| db396-before-unit.log | `a173299c238c0c98507705c5039d25c94d02104219e97202969536d11168af06` |
| db396-build.log | `a857bd531f9735a34fd399dcf6b45e18dd205c34e40db9f92244b6af2d9ca39d` |
| db396-postgresql.log | `5bdafae17047db7119e9ec316da216deb71d114657b2da7ccf1466160001356e` |
| db396-red-build.log | `c9721b9c2cd6f765483698235dbcb90ba5598a56f79dd799c389ff074249802d` |
| db396-red-unit.log | `17732c0c522b3f5c32f953b0c0bc11dc5038fa36cff02e9c0ff93b42b57c8e04` |
| db396-unit.log | `b098fa92970b7bd25867e1d167be044f8bb14d6ea40cd9099c39c369c4a0ddac` |

<a id="installation-control-397"></a>
### 第 397 轮 · Windows 系统版安装与凭据授权交接

2026-12-28，P1、P3、P5。生产改动 `3f0e27f9e` 位于 Core 安装、组件与凭据路由，需要部署完整 Server。Windows 11 Home 虚拟机使用 win-x64 包 `0.3.0-dev.stateless397`，SHA-256 为 `113784fb764e4ddcf995415406fdf4cbeaf15b681a6ebfd7ad0642ca8d9722f5`。回环监听，安装身份 `rki-5b57e2ce294b17c7b4caa165ac7aa485`，六项平台服务运行。

- [验收脚本](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1)传入本次安装身份、`-ConfirmMachineChanges -ExerciseInstallationHandoff`。短期本地管理员先登录，随后以新设备名再次登录取得控制权。交接前和新控制端的取消请求因缺少幂等键返回 400。原会话交接后对同样的请求返回 403。
- 原会话查询活动任务得到 404，无 PostgreSQL 任务。启动配置、取消、软件包上传、文件引用、PostgreSQL 与 MySQL 凭据暂存共六个写入口均返回 403。注销后原会话查询活动任务返回 403。这些请求只验证入口拒绝，未发送实际数据库密码或执行软件安装。
- 移除临时账户和配置文件。合并清理命令超出 SSH 命令行长度，拆开后用正式卸载器完成计划 `uplan-160aee6b8b00479e942ad0b5ddcc5a9c` 六步清空，platform.data 最后，未留平台服务、监听或测试目录。
- 本地运行 `--observations-only`、`--components-only`、`--postgresql-only` 和 `--module-boundary-milestones-only`。核验同一发起人查询、跨账号回执隐藏、服务权限限制及失效会话。focused 摘录 HTTP 回归与回执检查。未验证个人版、上传过程中换端或已经受理的事务中途撤权。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| db397-focused.log | `6f0fc1f24cb5b1df98e749ba8cc06f74ee9e117ea95111404af2dbfdbbe257bf` | [原始输出](evidence/db397-focused.txt) |
| db397-win-live.log | `f0f14aa5bcaa29c6afae0222a19e4f0a51f0e24f50e5983f144bd8027d0b6820` | [原始输出](evidence/db397-win-live.txt) |
| db397-win-remove.log | `8ac03a5ad5d2d90e6aa98b8b5dd95b0553905ba09e90e473019456d160fc666e` | [原始输出](evidence/db397-win-remove.txt) |
| db397-win-clean.log | `5799ea2547ce230110a8e4a771c3d5ee4970cbfaf934e1e15c6b647bf8ac9b8c` | [原始输出](evidence/db397-win-clean.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-win397.log | `0906a3f097e0596897e6fb8b50afecc42e5122b910f76038dd9a336119627638` |
| db397-build.log | `61a96cb77b4e2f7cb26d8d6fc059a8287bb4f4602ac8013bbe900fc20001d43b` |
| db397-components.log | `43c30aff59bcb9c01ff105894ff78b5d96f9e86a51679a617e90f304236f15e3` |
| db397-http-build.log | `989a7a6ec1805d4e6b08c6892e8c370aeaa6ba1054c1ce79c20123da2cd2107c` |
| db397-http-unit.log | `3dae34c4962857835650eff2797207616969b18c8ba9165724ca06eb5eaea60d` |
| db397-module-boundary-milestones.log | `aa5fc8cf4cb6bbd0f684e991b0e0a5549001b13930f08bcdda62c3dd1448031a` |
| db397-postgresql.log | `5bdafae17047db7119e9ec316da216deb71d114657b2da7ccf1466160001356e` |
| db397-unit.log | `274903dd0084c80786c0835806e9133e67f06989ba0ec55c63f5490330e0cee5` |
| db397-win-install.log | `32c1c95dedc7d48d19bb553f75254ca7fff8d53c1ba9d4718ad8e26289afa158` |
| db397-win-purge.log | `135273ab6b3133e1ab04ea7a956cf9200cba1df56273da1aa196e25d0372dc2d` |
| db397-win-stage.log | `52719e4d7eabde7fc6030f60ea030437b6b7155201444d651f877d089663db98` |

<a id="postgresql-maintenance-398"></a>
### 第 398 轮 · 受管 PostgreSQL 两个集群的控制端交接、离线备份和恢复

2026-12-28，LinuxSystem，Databases，P1、P3、P4。Ubuntu 24.04 私有 systemd 环境，只有回环网络。使用 linux-x64 包 `0.3.0-dev.stateless397`，SHA-256 为 `36c7d202af5f6a0fb83e654416c77dab989d1721cf9d76afe2470991333e10b1`。变更位于 Core 的实例证据处理和统一安装授权（`1c0d1a41f`、`3f0e27f9e`），从完整包启动非 root Core、内置数据库模块和真实 Helper。

**复现条件**　使用全新 Ubuntu 24.04 基础文件系统，保留 APT 签名索引，按[系统测试入口](../../Tests/Server/run-database-systemd-linux.sh)准备依赖，传入 `--maintenance`、systemd-nspawn、解包后的 payload/linux 和基础目录。仅在启动后的临时副本内移除发行版自动初始化的空 main 集群。[测试脚本](../../Tests/Server/database-maintenance-live.py)预置已安装 PostgreSQL 16.16 软件包的控制记录，使用真实版本、制品摘要、二进制和服务模板摘要，不预置实例、操作回执、备份或维护资格。首次引导时 zlib 下载停滞，从同一官方源重试并核对索引摘要后完成。两次独立启动均通过。live1 核对备份和交接，live2 增加表数据及还原对照。输出末尾 PAM checks 是外层脚本响应交互提示的次数，内部登录通过 Helper 和 PAM 完成。

| 检查 | 第二次实测结果 |
| --- | --- |
| 初始化 | 经安装协调器 Initialize 两个集群，端口 55432、55433，逐个通过系统用户私有套接字核对数据目录。回执 `a14b67b2-8f5c-4c50-a05f-f5c892d16891` 和 `9806de0f-36ff-4b1b-8f5e-6c8d019c38c6`。 |
| 独立执行 | 为第一集群配置允许短暂停服、24 小时间隔、保留两份的计划。停止 Core，保留 Helper，以 Core 账号两次运行 `postgresql-backup-once`，先返回 backup_verified，再返回 backup_not_due。重启后只有一个已试恢复的自动备份 `4783246f-32f3-4109-b6da-974a8bd94dd9`，操作号匹配计划。第二集群 PID 未变，未继承备份。 |
| 定向还原 | 两个集群同名表的值分别从 1、2 改为 11、12。用上述备份对第一集群执行 Restore，回执 `912f8838-9072-440c-a1f3-91105be95e5e`，完成时停机且无未决操作。显式启动后读到 1 和 12，另一集群进程保持运行。 |
| 维护资格与控制权 | 新建外部 main 后，两个受管实例均通过核验，只有第一集群显示计划，main 无维护资格。新会话接管后旧会话可查询本人回执和三条实例记录，所有维护动作显示拒绝，六个安装与凭据写入口均返回 403。新控制端只停启第二集群，回执 `28662e90-d5c6-49c6-a3d3-016a82973eae` 和 `01c50c83-b15e-4519-89a4-e6c09965c72c`。第一集群 PID 不变。 |
| 重连与异常 | 重启 Core 和 Helper 后，任务回执、两个数据库进程、表值 1 和 12、维护资格及计划均可核对。逐个改变配置文件，仅对应实例失去资格。还原原字节后恢复。控制台账锁被占用时保留三条原生记录，覆盖不完整且不显示维护资格和计划。解除锁后再次读取恢复。 |

两次运行前后宿主原服务 PID 一致，已清理私有测试根与上传包。此处覆盖已有软件包记录下的初始化和维护交接。未执行产品在线安装软件包、丢失归属后的重新认领、MySQL 受管维护、断电恢复、平板维护或 Windows 个人版复验。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| db398-live1.log | `34f467791e3413001ba1f18180fe4021279982d286eda0c2599e8f41fc46e3db` | [原始输出](evidence/db398-live1.txt) |
| db398-live2.log | `689b1cde7f1a26cce1930b109171c50e68262287987ea71cb607559a01298877` | [原始输出](evidence/db398-live2.txt) |
| db398-clean.log | `f28e29cddc30d96d1c0292f1eaf3d6f73ce0514971c1d1009b31c3f977fdbf1d` | [原始输出](evidence/db398-clean.txt) |
| db398-base.log | `e354647b272395355f9eb51a7c3fa6212e2a8047f7f60c05fae36a626502344c` | [原始输出](evidence/db398-base.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux397.log | `d95df4a7e8f88b10f7f708d92b4212cbee1767e0c2a24155fd8e700ca58857c4` |
| db396-base.log | `4c6e0ff2db3c87a2745e3688734c1a9bad527e47894b19cd5d3fe300c4126168` |
| db398-stage.log | `b47e2b8eafbcbe26a95e698a9fa0c9b38387513b4d617e67b9682415cfdf181f` |

<a id="mysql-maintenance-399"></a>
### 第 399 轮 · MySQL 8.4.13 从空白安装到控制端交接、冷备恢复与卸载

2026-12-28，Databases，LinuxSystem，P1、P3 及受管数据库卸载边界。共享请求契约与 Helper 同时变更（`c3c975db3`），使用完整 linux-x64 包 `0.3.0-dev.stateless399` 启动非 root Core、数据库模块和 Helper，SHA-256 为 `1bb02ee2d8781790332ee0e4378728e8255bc529ff44597493aee92348117cf5`。没有替换常驻宿主的 Server 或数据库。

| 环境 | 结论与对应记录 |
| --- | --- |
| Ubuntu 宿主上的私有 systemd 启动 | **初始化未通过**。live1 成功安装三个包，Initialize 回执 `7f829992-18f3-4f72-82ef-0d4715f478b6` 中断，返回 `database.recovery_required`。live2 至 live4 定位在 InitializeDispatched。同账号可以读写，内核记录显示强制执行的 `/usr/sbin/mysqld` AppArmor 规则拒绝读取 `errmsg.sys` 和新实例数据目录。profile 为内核记录字段摘录及规则状态。未修改宿主策略，未验证原操作续跑。 |
| 临时 WSL 2 下的 Ubuntu 24.04 私有 systemd 启动 | **两次通过**。从同一基础目录加入 systemd-container 和 unzip 后导出，核对基础归档和三个包的摘要。live5、live6 因外层总线未启动提前退出。启用外层 systemd、结束首次配置并启动 D-Bus 后，live7、live8 各用独立副本，内层网络仅有回环接口。下表为 live8。 |
| 本地桌面与契约 | 测试覆盖确认期间同修订号替换实例、失败后保留原目标和幂等键、启停与验证及管理员恢复的必填目标。focused 为 database 与 contracts 输出摘录，后者共 65 项。database-scope 覆盖只读权限、主机切换与凭据暂存隔离。 |

**复现条件**　在无已装数据库的 Ubuntu 24.04 amd64 基础目录内准备[脚本所列依赖](../../Tests/Server/run-database-systemd-linux.sh)，保留 archive.ubuntu.com 的 noble、noble-updates、noble-security 签名索引与 main、universe 的 amd64 Packages。将[固定的三个 Oracle 包](../../Shared/RelaxKonOS.ManagedRuntimes/MySql/MySqlBootstrapPolicy.cs)放在基础目录同级的 mysql 目录。依次传入 `--mysql-maintenance`、systemd-nspawn、解压的 payload/linux 和基础目录。[测试脚本](../../Tests/Server/mysql-maintenance-live.py)通过回环代理提供三套 InRelease 与六份按摘要核对的索引。由 Helper 驱动 APT 验签、安装及核验软件包，起点不预置实例、台账或回执。PAM 登录在内层完成，外层 PAM checks 只统计脚本应答次数。

| 实测项 | 实测结果 |
| --- | --- |
| 目标确认 | 正式 API 安装、初始化并验证实例 `21bdc2ea1aa542709f0808d0980e9351`。Stop 缺实例返回 400，过期修订与错误实例均为 `database.plan_changed`。进程号、台账摘要未变，无待处理操作。 |
| 控制权交接 | 经正式接口建库、暂存随机凭据、创建只读账号并读取 84。第二次登录接管，原会话仍能看实例和本人回执，停服、备份与暂存凭据均为 403。新控制端停启同一实例，原生状态与数据相符。 |
| 备份与恢复 | 外部默认目录阻断备份且未写入意图。移除测试目录后冷备，写入 99，按备份恢复后只读账号读回 84。重启 Core 和 Helper 后 MySQL PID 不变，成功回执、备份清单和行值可复核。 |
| 维护资格 | 单元文件漂移、占锁或缺台账均保留原生行并撤回维护资格。人为写入不一致的待办目标后状态返回 503，原生观察部分可用。还原原始台账字节后恢复资格，未自动认领。 |
| 保留与清空 | 保留卸载后逐一检查三个包已移除，凭据摘要和备份保留。再次重启 Core 与 Helper，回执仍可读。重装后实例、凭据摘要和读数 84 一致。用实例标识明确确认清空，核对包状态、单元、数据、凭据文件、备份目录及原生行都已移除。 |

两端临时环境已清理。本轮只测同版重装、同机恢复和两个 API 会话，未验跨版本升级、整机卸载、物理断电、台账缺失后的归属恢复或实体平板维护。WindowsPersonal 仍待桌面确认。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| my399-live1.log | `8d1968f9d77288b2ee47c41a1ad81fd3f41d4405c00d794bf1a0d6c37d531367` | [原始输出](evidence/my399-live1.txt) |
| my399-profile.log | `d13e9f20d057554195d1f1130752510e6511d1e1749ca22687caa78eed4f6925` | [原始输出](evidence/my399-profile.txt) |
| my399-live7.log | `0886bb429a075253ab1d2f7aeb4f5436a9b7d0be107354b93d6f1cacb94061bf` | [原始输出](evidence/my399-live7.txt) |
| my399-live8.log | `be1a7b991a2910451a4580fcc373015aa9d96433fedbaa78e4bf7e5b2f8f39d6` | [原始输出](evidence/my399-live8.txt) |
| my399-clean.log | `3fd4c90d9feaa677e962a71b19690615ac05f9f462650537b265865008d2f8a7` | [原始输出](evidence/my399-clean.txt) |
| my399-wsl-clean.log | `af35f58a7bfff3ae7987fe69635e1069730fce50413543c728a8db58c90e0e6e` | [原始输出](evidence/my399-wsl-clean.txt) |
| my399-export.log | `fd6192510f6b9146920d51e1a3410200e9db4d8940fc89f2c0d34c7ffc4d3cb2` | [原始输出](evidence/my399-export.txt) |
| my399-focused.log | `adcc3eced534d8225e0ebb0458e4bd9006a0b215ed531415465240047e110f50` | [原始输出](evidence/my399-focused.txt) |
| my399-database-scope.log | `4b3418a5604dbb1fe6f32c899ba7d8a17be9a5336f428fff75eb3a8730cc2f74` | [原始输出](evidence/my399-database-scope.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux399.log | `af8f45f4dbb93a9e0ed81c0bc8cf23649f9b77461064a6d2e6811b4dc4ad71b1` |
| my399-base.log | `e2fcdf63295e1b22389fcfdd3fa53a6ab50f2ccfebe68d6d7e7dd42bafffdcd2` |
| my399-bootnotice.log | `e816706cd44ce0c6c65a7a7938be8103514f7c899694c8240d844f74319b7f98` |
| my399-build.log | `41dadfde55f22f18bc82ca7173f21676e3e670f10f24fba11f451b4a00bce36e` |
| my399-contracts.log | `525750dace5958b9a73511dcaf825e2c2dcbf0200db3d091a1ff54cdaf36e348` |
| my399-database.log | `76b6b631cda170db40fdfa5a7b86b71ae18320f63a2cda3b84aa00508ffdd742` |
| my399-deskbuild.log | `5b6137361dbd72d3d26e0c2475799cc700ccc87b53a722838fdbb1adf35c135c` |
| my399-init.log | `9a5ef84126dbd08dd63bcd5c0d85ae2fa9527ca275704233343de06ad3885d94` |
| my399-initnotice.log | `9919aae7f6ff006905ce3d9039649ace5b0c7c9c245035fa3b4a76e14382b509` |
| my399-live2.log | `2b947a7c9885a640258eb358b32cb65ea2fc8a1eff528590a892995768c7ac17` |
| my399-live3.log | `2ff8e2ad991809f47c1a444db96b12cb8e8177bc5be3dd67cbb3a4b3a3223c8d` |
| my399-live4.log | `d82b029ac916bccbea2cfb62b878b94acc215a8baa971dd3c382b15b96aff143` |
| my399-live5.log | `a0bff02c329feddb82e69c3082eae481a2192a23e74398d052eaa8d11f220bd6` |
| my399-live6.log | `f525862a18e3261bfd0f5fb8278d1c91f2adc877fea0912f3034eceb2625b251` |
| my399-notice.log | `91b919b2d4549d88313eb4465464a0b8e782f7edfb32a163e1fd9baf7762f670` |
| my399-package.log | `e0a116a84a791072ae342edcdee42f0fb95086058ea02c7503bcf4165835cc39` |
| my399-pre.log | `267e87b8931162c74c5e2d97c07a28c3f5e1fc74fded6112dee791de6edb2ff4` |
| my399-progress.log | `2f05c8bc521273e957728ba298361e01a862631992c71987a812cbb06632ab08` |
| my399-progress2.log | `759f72fda4154421b213f478d444d3b538b12845cc2d400abd9a27f1fdbb1275` |
| my399-progress3.log | `5869c3dc131650014a1a0be8a21f7f04a1edd9d96d1a811a0674a2473df5fd17` |
| my399-source.log | `d9909cddcb4fb59936c93aa1b79df93b04145ab842148a70caad5c24578b961f` |
| my399-stage.log | `7f7503a6f699d8800cfcafeb7bc1d0d63c8199d3a5c766bc41101715d8e6bae0` |
| my399-temporary-notice.log | `c85395551c92704296050972b09142f9d1054161e77cd6c90d81ad2a1a444226` |

<a id="mysql-initialize-400"></a>
### 第 400 轮 · MySQL 初始化拒绝、控制权交接、原操作恢复及 Helper 中断

2026-12-28，Databases，LinuxSystem，P1、P3。针对[第 399 轮](#mysql-maintenance-399)的初始化中断，生产改动 `733cddad9` 将可核实的明确失败与未知派发分开。Helper 持久化与恢复逻辑变化，使用完整 linux-x64 Server `0.3.0-dev.stateless400b` 启动非 root Core、数据库模块和 Helper，包 SHA-256 为 `41f70c3f62b2ed8b0dd303d1b4ac1d2d97af6f643662a80584d785a566e25ce9`。早期 400 包仅预传并检查摘要，所有下列运行均使用 400b。

**复现**　沿用第 399 轮的签名索引、固定 Oracle 8.4.13 三包与 Ubuntu 24.04 空白基础目录。使用 `633569414` 中的脚本，按下表选择[系统入口](../../Tests/Server/run-database-systemd-linux.sh)首个参数。[脚本](../../Tests/Server/mysql-maintenance-live.py)每次使用新副本和回环网络，PAM 登录后经生产 HTTP、安装协调器和 Helper 执行。外层 PAM checks 为脚本应答次数。只在副本内改动权限、制造台账或目录异常、终止测试 Helper。两台运行环境使用相同来源的基础文件，分别启动测试，未搬运待办台账。

| 运行环境及参数 | 实测结果 |
| --- | --- |
| Ubuntu 宿主强制 AppArmor，`--mysql-init-denied` | 保护通过，**初始化仍未通过**。操作 `30f0a79b-1ec9-4204-9ca5-9d9d2f9078b9` 首次失败后重启 Core 与 Helper。内核对实例 `68c6029b71c44f959ddc1f40fc82e56b` 的数据目录记录两次拒绝，原操作重试后无成功回执、无已发布实例，原目录仍空。未调整宿主策略。 |
| 同宿主，`--mysql-init-interrupt` | 在 InitializeDispatched 持久化后强制终止 Helper。重启后保留原操作 `e2a377b4-5457-44ed-95b2-7bbfc2769d7d`，状态为 `database.mysql_initialize_uncertain`。显式恢复仍中断，台账字节未变，未注册新单元。两次宿主测试前后核对的常驻服务 PID 均不变。 |
| 临时 WSL 2 内的 Ubuntu，`--mysql-init-recover` | 收紧数据目录祖先的访问权限再还原。重启后新会话恢复操作 `5f5eefed-a981-42b2-af2d-5b6b7ced48c8`，复用原实例 `cf1ce7c49e46421a87a92221a4b210ca` 与目录 inode，原回执和恢复回执同时可核对，修订仅增加一次。再核对时进程号和修订号不变。随后在 Start 的 Prepared 阶段实际终止 Helper，重启后按原实例恢复并读回 84。 |
| 同一临时发行版的新副本，`--mysql-maintenance` | 正常安装、初始化、会话交接、定向停启、冷备恢复 84 → 99 → 84、重启、保留卸载、凭据与数据重装、指定实例清空均通过。故障恢复副本也跑完此流程。 |

两种明确失败环境都实测旧控制端可见待办，恢复返回 403。无关操作号、部分数据、同属主的替换空目录及符号链接均不能接管原操作。另对待办执行阶段与修订做故障注入，非法状态返回 503。桌面在三语资源下通过数据库工作区与范围测试，明确失败提示修复权限后再恢复，未知结果时禁用重试。focused 为 database 和 contractsb 输出摘录，数据库契约共通过 65 项。早期独立中断脚本 `2250d1678` 已补目标标识，本轮强制中断直接作用于发布包内的 Helper。

Ubuntu 临时根和临时 WSL 2 发行版均已清理。本轮未验证变更 AppArmor 策略后的安装，不支持自动认领部分初始化的数据。未测试物理断电、跨宿主接管或 Windows 个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| my400-denied1.log | `ddf64a327618a7f7b63cd57102f0c24b996e1c65814e73ef9f3bb2f3bc4c41c7` | [原始输出](evidence/my400-denied1.txt) |
| my400-profile.log | `1fbf5151054c3d48ccf5cc4e5096bda62aea3af600255b3b33b27489706f0c8a` | [原始输出](evidence/my400-profile.txt) |
| my400-interrupt1.log | `691e552f7133b4c014a459366b10ee5ae227d78c704643422f51bff59a09faa7` | [原始输出](evidence/my400-interrupt1.txt) |
| my400-live1.log | `4063356a5fdd8b9be096841867d2e3d38a061e6173f159230fd24f3eafee4e6f` | [原始输出](evidence/my400-live1.txt) |
| my400-normal.log | `e2e21939b84bf2bee9d33d4e6a9c242d442c1c96df20bc02520ef3e0de89edc8` | [原始输出](evidence/my400-normal.txt) |
| my400-clean.log | `3fd4c90d9feaa677e962a71b19690615ac05f9f462650537b265865008d2f8a7` | [原始输出](evidence/my400-clean.txt) |
| my400-wsl-clean.log | `af35f58a7bfff3ae7987fe69635e1069730fce50413543c728a8db58c90e0e6e` | [原始输出](evidence/my400-wsl-clean.txt) |
| my400-focused.log | `c0b1b7901911b131ba9c9554c7a8a532d1da8732dae93e34bfbde8d1f98c92f5` | [原始输出](evidence/my400-focused.txt) |
| my400-database-scope.log | `4b3418a5604dbb1fe6f32c899ba7d8a17be9a5336f428fff75eb3a8730cc2f74` | [原始输出](evidence/my400-database-scope.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux400.log | `b9d8acea4137df0e1d2af059e1c5fe926cd4c734d8759fe5136a6807294a6eb6` |
| build-linux400b.log | `73f8833f6ef43424f86627fd71eb0782c7206479d5e4ca71df9c16a6ab7446a2` |
| my400-base.log | `e2fcdf63295e1b22389fcfdd3fa53a6ab50f2ccfebe68d6d7e7dd42bafffdcd2` |
| my400-build.log | `820c262cc372baf50df91072a845e04710b61ac02e9256a54b0de8d4cfd8aad9` |
| my400-buildb.log | `764810e706b9917666aabe7f3be9daa226643bcb795085aa4c335fc21ba34f34` |
| my400-contracts.log | `525750dace5958b9a73511dcaf825e2c2dcbf0200db3d091a1ff54cdaf36e348` |
| my400-contractsb.log | `525750dace5958b9a73511dcaf825e2c2dcbf0200db3d091a1ff54cdaf36e348` |
| my400-database.log | `de7adae02472b64967cbca1c01cbca9105ed985e8feb8ca965b49256a25dfa84` |
| my400-deskbuild.log | `50077d05366daf8e86e84e0b4b9a0265f2d69ffb5c6687a395413d4e2ed5b987` |
| my400-export.log | `2cc2bc9577563c04265805760e30833157a720e098d7ba1d02be95d443a32844` |
| my400-init.log | `4524df854f937657174c777a143bb098bb85b9d5262c37d91cc4d842a5037097` |
| my400-notice.log | `e816706cd44ce0c6c65a7a7938be8103514f7c899694c8240d844f74319b7f98` |
| my400-progress.log | `90ffd875d93951a6c04c1f384659fbdfca5b7b72ddcde420dbfca9e1b0d658b4` |
| my400-source.log | `d9909cddcb4fb59936c93aa1b79df93b04145ab842148a70caad5c24578b961f` |
| my400-stage.log | `2dc08061842c2df14fa74b8c23c45b89e81e93c1e9f75c2507c695cb0c777fd0` |
| my400-stageb.log | `2dc08061842c2df14fa74b8c23c45b89e81e93c1e9f75c2507c695cb0c777fd0` |
| my400-temporary-notice.log | `c85395551c92704296050972b09142f9d1054161e77cd6c90d81ad2a1a444226` |

<a id="docker-standby-401"></a>
### 第 401 轮 · LinuxSystem Docker 服务停服监测与卸载交接

2026-12-29，P4、P5。因 Core 入口、宿主锁、共享服务清单和安装器同时变更，构建 Linux x64 完整发布包 `0.3.0-dev.stateless401`，SHA-256 `d40efefe5f1da0d601dcf4b578004a932e3e54c3cc4d80beb30efdf41563774d`。逐字节核对包内两个 bootstrap 脚本和 Linux 服务安装脚本。两组 Ubuntu 测试分别使用全新 systemd-nspawn、独立文件系统、进程和网络。每组退出后复核宿主 Docker、Nginx、Squid 仍在运行且 PID 未变。

- Docker / EventAlerts。在解包目录执行 [Docker 演练](../../Tests/Server/run-squid-systemd-linux.sh) `<nspawn> <payload/linux> docker watch`。[停服断言](../../Tests/Server/docker-watch-systemd-live.py)使用包内单元，按隔离环境替换账户、工作路径和启动依赖。真实 dockerd 29.8.2 与非 root Core 建立基线，第二个独立进程被拒绝。停 Core 后停 Docker，保留激活套接字，序号变为 1。重启监测进程没有重复写入。重新启动引擎后，Core 仍未运行时序号已变为 2。Core 回来后经认证查询得到同一个已恢复告警。持久停用模块后再次停服，序号仍为 2，套接字未激活引擎。
- ServerCenter / LinuxSystem。[安装入口](../../Tests/Deployment/linux_system_guardian_boot.sh) `<nspawn> <zip> <sha256> --docker-watch` 调用[正式安装与卸载流程](../../Tests/Deployment/linux_system_guardian_live.py)。首次停启 Core 后保留数据卸载和重装成功，第二次重启后立即清空返回 66。输出不足以确认拒绝原因。复测在每次重启后等待 `/healthz` 成功，确认 UID 991、独立网络命名空间、实际执行文件与参数，Core 停启未改变监测与 Helper 进程。保留数据卸载 5 步，重装沿用原安装 ID，清空卸载 6 步。两次均移除监测单元、进程和运行目录。未放宽生产卸载检查。
- [卸载保护回归](../../Tests/Deployment/retained_component_checks.py)在 Ubuntu 的 bubblewrap 中使用模拟 systemctl，28 项通过，包括启动参数异常时禁止停服与正常移除先停监测。部署脚本语法、启动器生成一致性、探测 3 项、安装选项 8 项通过。桌面预览先因脚本摘要过期在第 29 行失败。更新 Linux 启动器和卸载器、现有 Windows SMB 卸载器两种换行格式的摘要后，四模式预览与 128 种组合通过。Android 离线依赖不全，正常构建后 `ServerInstallationOptionsWireTest` 4 项通过。
- `evt401-focused` 汇总发布包比对、Android 测试 XML、构建结果以及事件测试摘录。时钟回拨回归先重现清单变更丢失，修复后 `--event-alerts-only` 通过，Docker 清单与 Guardian 心跳在时间恢复后只重试一次。此项未调整实机时钟。
- 边界。仅 LinuxSystem 的被动服务监测完成停服实测，依赖 Helper 仍可用。API 和容器清单主动探测仍需 Core。未验证整机断电、旧包回退和启动未就绪时的清空成功。客户端检查属于自动化，本轮未做 Windows 或 Android 设备安装，Windows 个人版 UAC 复验仍待进行。



| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| evt401-system1.log | `5247f2b6a59d1551335686edc659487d263b65f24a3400757e467b289143ed67` | [原始输出](evidence/evt401-system1.txt) |
| evt401-retain1.log | `6d31b56490b606f511d2fd7473c2a47f5192931d334dca9f09491e8267e6e7c8` | [原始输出](evidence/evt401-retain1.txt) |
| evt401-install1.log | `aa619cb830bbbbe6ed55c087eb4bc20d293fb633736f1d88a38a9542073e1596` | [原始输出](evidence/evt401-install1.txt) |
| evt401-install2.log | `9be95872dd630883b3e6dff157b0b2bb229a7ffe01ca2ebd11c8893cd144ea23` | [原始输出](evidence/evt401-install2.txt) |
| evt401-focused.log | `5bd20b74ae15334cbb1fa93feb3a063014cea4b6766639584b5ac9274e5c56b0` | [原始输出](evidence/evt401-focused.txt) |
| evt401-launcher.log | `92178188d71ef4da3579d559cd70287c8818f6e2437ee268a2a22154b021c9aa` | [原始输出](evidence/evt401-launcher.txt) |
| evt401-center3.log | `1b1c16a60c7f0f262f53d85fa37932ee50db6a85d65a8fead467fccebbe6d275` | [原始输出](evidence/evt401-center3.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux401.log | `3ef88a29e1856fc3239e3c34475f952264d8a5d6fa518b3129a848845b7b0256` |
| evt401-android.log | `4126775164a1d0b1e79be604c83859cc940eb21307df161d3d5b2524464a9219` |
| evt401-android2.log | `fa66a8b76df806192143b16b76bc2b1b9aecc5525e08ec93680df9e68a981524` |
| evt401-android3.log | `3e85c3aeb792aee61dd031bae4b4de2c8188631129b694c30f02c97ec6eeada6` |
| evt401-build-green.log | `64e947617b0a2051aea21fd3abd26c57be2d66f0c7bd606541af4a4c1dd27590` |
| evt401-build-red.log | `f10d4aea830327c10fd076569c757f71204c4651b70ea61c2329a1b578d26f47` |
| evt401-center-build.log | `05c76a7bd64249a6175efd23dc37fdd9cb7fcc851c2d6b08a1b66300af371fb4` |
| evt401-center-rebuild.log | `8cfa05c85d5334c7298d8bd72f77224d9d691d60176c61795bd3b1e914fb69df` |
| evt401-center-rebuild3.log | `6acc8df92c8c19a0dcd47d69ad8943377693f847ada7db224a820cfa16e7521d` |
| evt401-center.log | `d86f0b43f4599b500517cbca53de250545cc617a75a31ecc998c9996c436a9eb` |
| evt401-center2.log | `d86f0b43f4599b500517cbca53de250545cc617a75a31ecc998c9996c436a9eb` |
| evt401-green.log | `792a28090e3c73b1c3e65a9d431cef7fae704fbe1b586247dafb757de79ea1ff` |
| evt401-red.log | `49949dbf94a60f42a4ab4abd34fc2d916c44c06d7299b52ac3c661f94122cf4b` |
| evt401-workerbuild.log | `e943301bce97c40a4a7677be911fd8b80d2c5cc3bdc33ba649bbde963178cf09` |

<a id="docker-rollback-402"></a>
### 第 402 轮 · LinuxSystem Docker 监测单元的升级与回退

2026-12-29，ServerCenter / Docker，P4、P5。沿用[400b](#mysql-initialize-400) 和 [401](#docker-standby-401) 两个已构建的 Linux x64 完整发布包，切换范围包含 Core、Helper 与部署引擎。SHA-256 依次为 `41f70c3f62b2ed8b0dd303d1b4ac1d2d97af6f643662a80584d785a566e25ce9` 和 `d40efefe5f1da0d601dcf4b578004a932e3e54c3cc4d80beb30efdf41563774d`。在 Ubuntu 的独立 systemd-nspawn 中运行[隔离启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) `<nspawn> <401.zip> <401.sha256> --docker-watch-rollback <400b.zip> <400b.sha256>`，由[实机断言](../../Tests/Deployment/linux_system_guardian_live.py)调用正式引擎。

- 按 400b 新装、401 升级、通过已安装引擎回退到 400b、再次升级到 401 的顺序运行。每次都核对安装 ID、记录版本、当前版本链接、Core 进程文件、已安装 Helper 的进程文件与应用程序集内容，并实际请求 `/healthz`。四次均通过。
- 两次进入 401 后均查到对应版本的监测进程、运行锁文件与启动链接。回退后原进程消失，未残留监测单元、启动链接或运行目录，旧版 Core 继续响应。最后清空卸载回执 6 步成功，程序与数据目录移除。宿主 Docker、Nginx、Squid PID 未变，临时文件已清理。
- 第一次因旧版基线断言中断，第二次增加失败行号，确认版本不符。验收函数的默认参数保留了加载脚本时的新版包目录，已显式传入旧版包。复测同时检查 systemd 单元文件和已加载单元列表。未修改发布包。这里只验证这两个版本在隔离系统中的显式回退，未触发升级失败后的自动回退，也未模拟物理断电。


| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| evt402-rollback1.log | `8e0ab4e89e27a0b9079ef35b755ea86611f7b7fec8ed6b1d1f8d5929871a92b8` | [原始输出](evidence/evt402-rollback1.txt) |
| evt402-rollback2.log | `89ebe1400364f68e72432897bd1e7e06dffd0a89bf56d4430c9d2b1060e3054c` | [原始输出](evidence/evt402-rollback2.txt) |
| evt402-rollback3.log | `cb7a6e2830988af899972e17a71d3df7127d3572f755ec2898751e36fbb40919` | [原始输出](evidence/evt402-rollback3.txt) |

<a id="docker-watch-api-403"></a>
### 第 403 轮 · Docker API 与资源清单停服监测

2026-12-29，LinuxSystem，Docker / EventAlerts，P4。变更涉及 Core、离线入口及双方共用的进程间锁，使用 Linux x64 完整发布包。403 的 SHA-256 为 `a88a5210c5c29512966b551417fbc08995059e10d28a8e6a50693cbacad978c4`，403b 为 `3c13ba4253b2501f59d6785da0bbf77d4725ea906a4ee58fafef5fc50616f292`。在 Ubuntu 以[隔离入口](../../Tests/Server/run-squid-systemd-linux.sh) `<nspawn> <payload/linux> docker <场景>` 运行，每次新建独立 systemd、文件系统、进程和网络。监测单元取自包内安装脚本，按隔离环境替换账户、工作路径和启动依赖。使用真实 dockerd 和私有延迟插件。各轮末核对宿主 Docker、Nginx、Squid 进程不变，临时文件清理完成。

- 403 的 `watch` 场景复验[被动监测](#docker-standby-401)，Core 停服期间停机和恢复各写一次，停用模块后不再采样。403 的 [`api` 在线场景](../../Tests/Server/docker-api-systemd-live.py)分别延迟引擎信息、网络、容器、镜像和卷。客户端断连未误报，HTTP 拒绝和残缺列表未误恢复，暂停同一引擎期间仍可采集服务状态。后台探测默认关闭，套接字不可读时没有基线，已停服务未被激活。
- [`watch-api` 离线场景](../../Tests/Server/docker-watch-api-live.py)只向非 root 独立单元提供两个主动开关。Core 在线时独立进程保持空闲，停服后先撤销私有套接字的组权限，确认没有请求和基线。恢复权限，分别延迟网络列表和引擎信息。按引擎信息、清单顺序读取 SQLite 的两个检查点，依次为 0/0、0/1、1/1。两项都超时时重启独立进程，仍为 1/1。分别恢复至 2/1、2/2。再次延迟引擎信息时启动 Core，认证回读两项均只发生一次并已恢复，等待超过读取期限后没有迟到告警。
- 403 初次离线演练成功，Core 含认证恢复耗时 6.4 秒。新增交接断言后，同一 403 包复现容器列表返回后仍请求镜像的缺陷。403b 在相同脚本下通过。测试进程在容器读取期间独占真实 `host.lock`，释放容器响应后未出现镜像请求，清单锁已可独占。释放宿主锁后下一轮恢复查询，未写入异常事件。完整离线序列复验通过，Core 含认证恢复耗时 3.8 秒。两次耗时仅为本次观测。
- 进程内 `--docker-observation-only` 分别在容器、镜像、网络、卷、末次引擎标识请求前撤销执行权，确认不再派发且结果未知。`--event-alerts-only` 和 `--docker-resources-only` 通过。`evt403-focused` 为发布包与脚本比对、两次事件中心输出的摘录。
- 范围。两个主动开关均默认关闭，必须有本机套接字读取权限和可用 Helper。此次仅 LinuxSystem。核对后到实际发送前仍有竞态，在途请求可能已经到达引擎。此次没有复验 Windows Docker Desktop、远端 Engine、其他 API 独立卡死和物理断电。在线完整长测与默认被动回归使用 403，403b 复验离线主动场景和上述进程内检查。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| evt403-live1.log | `6b055a4a3d55f8be18a71609f7e8593b83f228211eb8b315fa5f3c75aaf25bc2` | [原始输出](evidence/evt403-live1.txt) |
| evt403-passive1.log | `1d810a653251e45712e80c014a4024cce91211d2087bd3fdcb5aadad0d2c7a10` | [原始输出](evidence/evt403-passive1.txt) |
| evt403-online1.log | `e787a0b0cc96015bb7fcaa6f2f4cdf29706d15434360f615814ed4d71548fde7` | [原始输出](evidence/evt403-online1.txt) |
| evt403-handoff-red.log | `8e77f24affd5a0d4c81ab0c558eac85bb068eaff3e3d5eff175014fc44b9040f` | [原始输出](evidence/evt403-handoff-red.txt) |
| evt403-handoff-green.log | `6f574c9d4339fdca55e6a16eff31119a43f0b19c98280cdf919894afb195e8a3` | [原始输出](evidence/evt403-handoff-green.txt) |
| evt403-focused.log | `f05b543f9010c5913890f54ecaa560f472ce01f6ee2b87b9b56001e3b0622fd7` | [原始输出](evidence/evt403-focused.txt) |
| evt403-wire.log | `068efda389bc7cd298a3cc2db6d760cad531aeffc0f95891a9969c70edd529db` | [原始输出](evidence/evt403-wire.txt) |
| evt403-resources.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` | [原始输出](evidence/evt403-resources.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux403.log | `5961467e6d75c87af2e907db30fb493631e23eea0ee2ecefae98866524864551` |
| build-linux403b.log | `a42699af2274d7651a340b586871bd61989e8545a3fb60b29495f1126b0c27bb` |
| evt403-build-guard1.log | `941d3fbf367975af6f1dca6beaf978c6654d8330b3a8bce3592444259bb941cf` |
| evt403-build-guard2.log | `760b9f5956efbd08d88144bb76d2b04c872e293017840f71a0d30e26b4a43c54` |
| evt403-guard1.log | `ff75f79180d2522981b8dd70af5e8d65eb05aaa3351cab1eda4384d11e5e6cb2` |
| evt403-guard2.log | `2e9865c27f2c2489fef167ef38d8f261479aa55185361f58ec135941d786bc67` |

<a id="guardian-mobile-404"></a>
### 第 404 轮 · LinuxSystem Guardian 加密定义恢复与清空重装

2026-12-29，ProcessGuardian，P1、P4、P5。仅新增验收代码，沿用 [403b](#docker-watch-api-403) 的 Linux x64 完整发布包，SHA-256 `3c13ba4253b2501f59d6785da0bbf77d4725ea906a4ee58fafef5fc50616f292`。在 Ubuntu 隔离 systemd 启动中安装系统版并启用独立 Guardian，配合 Android 36 x86_64 临时模拟器。见[移动端验收入口](../../Client/RelaxKonOS.Client.Android/docs/features/Guardian.md#恢复链路验收)与[服务端独立断言](../../Tests/Deployment/linux_guardian_mobile.py)。测试经 SSH 访问隔离系统的回环端点。

- 客户端使用生产 PAM 登录和正式 HTTP 路由。加密导出有自启设置的定义，覆盖和篡改均被拒绝。删除原任务后恢复，启动设置关闭、任务停止、无 PID，重复恢复被拒绝。再次导出并注销，旧会话无法继续操作。另一 Linux PAM 会话核对运行身份、命令、工作目录与参数，核实再导出的密文可独立恢复。
- 清空程序和平台数据后，新的安装 ID 在相同 OS 账户及外部宿主和主体绑定下使用错误密钥返回 409，任务列表仍空。原外部密钥可恢复同一密文。重启 Agent 和 Core 后，定义摘要不变，重放被拒绝，未自启。最终回归还只读核实 `workload-runs.db` 中监督任务不变、前任执行者正确、当前执行者变化、代次加一，交接前后运行记录均为零。首次创建监督库不经过交接协调器。
- `live1` 在本机准备阶段被旧脚本的纯数字版本限制拒绝，改为核对 403b 及完整摘要。`live2` 完成第一次往返，`purge1` 与 `purge2` 分别完成清空重装和增加监督记录断言的复验。每次清空均核对六步回执，验收结束后原有宿主服务 PID 未变。测试包、临时 AVD 和远端目录已清理。
- 限制。实体 SM-X510 未连接。模拟器测试覆盖会话、客户端仓库、正式安装和进程重启，未覆盖系统文档选择器交互、实体平板、跨宿主或整机断电。此次没有改变生产恢复权限或支持范围。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| g404-live2.log | `b25c5dc4e7fc406d6d49609a020713525018b8820a7f5aa85f22275f7fe88dfa` | [原始输出](evidence/g404-live2.txt) |
| g404-apks.log | `329d7e6ac68f4314098e2f7725ef5408f0354596f08eaa379d1165adc169fd4c` | [原始输出](evidence/g404-apks.txt) |
| g404-purge1.log | `1ef17ec5e0a3e7f5c9f60555f58ac2379a5777659d9a22e008c9722302224f60` | [原始输出](evidence/g404-purge1.txt) |
| g404-purge2.log | `91a20430d0a94e8c52b9339a2cee3e32d4fc42808db4f8a5d08057834e68b2e1` | [原始输出](evidence/g404-purge2.txt) |
| g404-clean.log | `31877e6e5f82a08d877ea2226c171da315d76e124f73c72db6b3c4256dea9fee` | [原始输出](evidence/g404-clean.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| g404-android.log | `d16172cd1f7e965f0fc93ccafd9148dbd3685941d95fc80056d596f8ba5ff001` |
| g404-live1.log | `c009602120d944981ce092f387a3dfee15a6c0bccb180a748746ed259f811fb2` |

<a id="deployment-mobile-405"></a>
### 第 405 轮 · LinuxSystem 应用部署密文往返与观察端权限

2026-12-29，ApplicationDeployments，P1、P3、P4。沿用 [403b](#docker-watch-api-403) 完整系统版包，SHA-256 `3c13ba4253b2501f59d6785da0bbf77d4725ea906a4ee58fafef5fc50616f292`。本轮仅增加验收。Ubuntu 上用 systemd-nspawn 隔离发布包中的 Core、Helper、真实 dockerd 和镜像仓库，没有绑定宿主 Docker 套接字。见[服务端脚本](../../Tests/Server/deployment-volume-live.py)和[移动端入口](../../Client/RelaxKonOS.Client.Android/docs/features/ApplicationDeployments.md#受管卷恢复与控制权交接验收)。

- 两轮均部署两个修订，核对只读和读写卷。另一个未启动容器挂载原卷时禁止导出。移走整个 Core 数据目录后，未确认、外部密钥缺失、密文损坏或有额外挂载者时均未恢复目录项。
- `live1` 验证 Android 36 模拟器经 PAM 登录并恢复、同键重放成功、同键不同密文返回 409、重新导出与注销。`live2` 追加在线接管。Linux 另一会话登录后，Android 原会话仍可读原修订，同键重放和新导出都返回 403。
- Linux 重启 Core 后按原 BundleId 重放成功。再次移走数据目录，使用 Android 导出的密文恢复，两版顺序和当前版一致，操作历史为空。恢复和重放均未改变容器完整 ID、PID、启动时间、挂载、卷内标记文件 inode 和 SHA-256，未增加镜像请求。停止的应用保持停止，无卷实例进程未变，错误应用被拒绝。两次退出码均为 0，宿主原服务 PID 不变。已清理远端目录、APK 和模拟器。
- 限制。本轮保持外部密钥、主机与主体绑定，复用了原容器及卷。未执行平台卸载、卷内容还原、跨宿主迁移、实体平板或系统文件选择器交互。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| d405-live1.log | `1645b172699aa092b4a2739e9bbab7679917fbfa31b5d8fbc92d8dd4043624cf` | [原始输出](evidence/d405-live1.txt) |
| d405-apks.log | `8bbd546b3b3b3d71186dc6007601d745919da99207415b10157735153f18ff7b` | [原始输出](evidence/d405-apks.txt) |
| d405-apks2.log | `1b33e1321fca5e55a5920b898abb723228a0a9a77c1392e3156bf44c396996c1` | [原始输出](evidence/d405-apks2.txt) |
| d405-live2.log | `966c77b737deaf1d3a9ac85158e8fefb6d7e826b3c5819504944b17846b57b74` | [原始输出](evidence/d405-live2.txt) |
| d405-clean.log | `ddeaa688743397bc8c8ec41e32e52dcafbcae4f5c25459a02225fe72ad35a9c4` | [原始输出](evidence/d405-clean.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| d405-android.log | `85638768b07daaac3a975067b2563316288fc1136ccac8dd85b841cf8e5ce84f` |
| d405-android2.log | `6643f0819005d8cb04a858ea60ed7ee2de6dafc97d739d2636b5283c5fd8dd17` |

<a id="tailscale-routes-406"></a>
### 第 406 轮 · Tailscale 路由、旧写请求与控制权交接

2026-12-29，Tailscale，P1、P3、P5。验收脚本 `d05a65497`。本轮核对[生产注册与现行报文](../applications/RelaxKonOS.Tailscale.Design.md#当前-http-接口与旧写请求)，沿用已发布测试包，未修改生产接口。两种 Linux 模式使用 403b，SHA-256 `3c13ba4253b2501f59d6785da0bbf77d4725ea906a4ee58fafef5fc50616f292`。Windows 使用 397，SHA-256 `113784fb764e4ddcf995415406fdf4cbeaf15b681a6ebfd7ad0642ca8d9722f5`。三种模式均核对 7 个 GET 和 6 个 POST，禁用时 404，启用时匿名访问 401。

- **LinuxSystem**。在 Ubuntu 上用 [隔离启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--tailscale-disable` 和[生产登录断言](../../Tests/Deployment/linux_system_authenticated.py)。前两次分别因普通账号、仅有 sudo 组成员身份而未通过管理员核验。第三次只在临时系统中为测试账号授权实际运行的 Helper 路径。控制端取得 HostNetworkChange 授权后，两类旧准备、执行和结案报文均返回 400。第二个 PAM 会话接管后，原会话状态读取成功，六种写请求均返回 403。过程中未创建两份操作台账。缺库和未决样本分别阻止禁用启动。Guardian 和 Helper 的 PID 保持不变，最终六步清空成功，宿主原服务未重启。
- **LinuxUser**。用 [个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 的 `false --tailscale-disable` 在独立 HOME 中复验。缺库、未决、结案、重新启用及最终清空通过。
- **WindowsSystem**。Windows 11 Home 隔离虚拟机使用 [系统版脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-ExerciseSqlitePurgeOnly -ExerciseTailscaleDisable -ConfirmMachineChanges`。控制与登录未决时均阻止清空和禁用启动，事件 1026 匹配原因。结案后禁用和重新启用时台账摘要、独立服务 PID 不变。程序移除后变更 SQLite 触发预期拒绝，原身份重装成功，后续清空回执成功。已确认无平台进程、服务、程序和数据目录，并清理临时目录。
- **限制**。本轮未测 WindowsUser。只有 LinuxSystem 验证了已认证的旧报文与观察端拒绝。未向真实 Tailscale 节点派发控制、浏览器登录或结案命令。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| ts406-system3.log | `ff2fb94405f2823a2d35f8156f9327879cc8ff5f2ce6b8b7107b2691bf861956` | [原始输出](evidence/ts406-system3.txt) |
| ts406-user1.log | `fd941c92aa58a6ce7e65d3b29b51ecdbaefd1c64ebdfdea503a3887ca973f723` | [原始输出](evidence/ts406-user1.txt) |
| ts406-windows1.log | `ca674ec7f41e8d09a0694501ab44859b3742c81623cf1536f7b6d8e5315b06ae` | [原始输出](evidence/ts406-windows1.txt) |
| ts406-wincheck.log | `718ae3787e42528e4e0fcc1439d34694fe04ede3751f1f3cfe96c74b1303d719` | [原始输出](evidence/ts406-wincheck.txt) |
| ts406-winclean.log | `472b296768c331df86ad29f967cfbb35f3463080ed8d90660733a4b0a0503ffb` | [原始输出](evidence/ts406-winclean.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| ts406-system1.log | `296d930ee9dea7aef3ddfa4c7e5d9258d914d69c26a2cee65cd2708b7750070e` |
| ts406-system2.log | `ed79b50b57d67fda1c4df84c19d9ae0b41e59545f30f388ff1d89bb0f5b3bee0` |
| ts406-wincopy.log | `2c73af47a69e084d7be92b7b644456fc2d0c46590cb590d164194c9820032a0b` |

<a id="docker-response-407"></a>
### 407 版 · LinuxSystem Docker 错误响应与超时判定

2026-12-29，Docker、EventAlerts，P3、P4。生产修复 `cafae8726`。原[本机读取器](../../RelaxKonOS.Server/Docker/LocalDockerInventoryReader.cs)等响应正文缓冲完成才核对状态。收到 503 响应头及一个字节后正文停滞，原清单检查返回 `false`，已有成功基线时会误报超时。改为收到响应头后先核对 HTTP 200，其他状态直接报告读取失败。200 正文与响应头共用 15 秒期限，缓冲上限仍为 16 MiB。

- **受控 HTTP 回归**。[DockerInventoryWireChecks](../../Tests/Server/RelaxKonOS.Server.Tests/DockerInventoryWireChecks.cs) 用 Kestrel 回环服务复现。`red` 在修复前按预期失败。`green` 验证引擎信息和网络列表的 503 停滞、超限声明和调用取消均不当作超时，200 正文未收齐仍报告超时。观察、资源、引擎控制和告警回归通过。构建有既有警告。
- **实机部署**。共享读取器由 Core 和独立监测进程直接使用，需同步验证两者。使用完整 Linux x64 Server 包，SHA-256 `eeeb1cacdcf9db26162a5dbfdce79439c70b2187a2c8cacc59116ff37be0ac3f`，在 Ubuntu 的两个独立 systemd-nspawn 环境运行发布产物，各自使用真实 dockerd 和授权插件。见[隔离脚本](../../Tests/Server/run-squid-systemd-linux.sh)的 `docker watch-api` 和 `docker api` 两种入口。
- **Core 停服**。[独立监测进程](../../Tests/Server/docker-watch-api-live.py)使用非 root 账户。无权访问套接字时没有建立基线。确认两份基线后，在容器列表和镜像列表之间转移宿主锁，余下读取停止，下轮恢复。网络列表和引擎信息分别卡住，检查点从 0/0 到 0/1 再到 1/1。独立进程重启后无重复告警。插件拒绝引擎信息时保持 1/1，允许引擎信息、拒绝网络列表时为 2/1，完整清单成功后为 2/2。仍有探测卡住时 Core 在 3.9 秒后完成认证，两个告警各解除一次，未补入迟到的超时。
- **Core 在线**。[真实引擎断言](../../Tests/Server/docker-api-systemd-live.py)覆盖 PAM 登录、主动取消、默认关闭、套接字无权限和无人登录。引擎信息、网络、容器、镜像和卷列表的超时均为 15.1 秒。跨重启的同类超时仍引用同一告警，HTTP 拒绝和不完整清单未触发解除。完整清单恢复后按原告警核对仅一次。暂停和恢复 dockerd 仅改变服务检查点，停止服务且保持套接字监听 17 秒未触发启动。
- 两轮都返回 0，宿主 Nginx、Squid 和 Docker 服务 PID 保持不变，已清理上传物和临时系统。旧版的 503 半截正文问题由受控 HTTP 服务复现，实机覆盖真实引擎拒绝、请求停滞、服务暂停与交接。未覆盖 Windows 管道、逐容器详情、其他写请求卡住或物理断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| evt407-live1.log | `66d6215119e8e853a259dbaaefffa474d8cf32829ea2df7e768a7d408e3da10b` | [原始输出](evidence/evt407-live1.txt) |
| evt407-online1.log | `1733ba8025accd3b69568e20b34359e6a862353bdf9a9cb663d7df8ae470cf22` | [原始输出](evidence/evt407-online1.txt) |
| evt407-green.log | `8b95dda8a85728123fd5c484688a3c657e6dfc9e7fe1ee02e5305ad76a93838a` | [原始输出](evidence/evt407-green.txt) |
| evt407-docker-resources.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` | [原始输出](evidence/evt407-docker-resources.txt) |
| evt407-docker-control.log | `ca98d42ffb19e509987762404e2afd21f0924b613814c9a23a561431c2b16859` | [原始输出](evidence/evt407-docker-control.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| evt407-build-green.log | `afa866ccda2ac2011707b79b548609c282b674ceb6ee14f0341ec38fc7e7cee0` |
| evt407-build-red.log | `dac16384a85adb521d8a151a76f2b437f4f1265b3a67fbd2a5d892c8589c9c29` |
| evt407-event-alerts.log | `194e4823f8d5a95a4a141a1069c454359786e0d7854e52b567a8f0c9675fcad7` |
| evt407-red.log | `9856b90f537daf9585c67bfddd41bcfad38ecfc25e83fcf4f5ab0883f45eb200` |

<a id="worker-preview-408"></a>
### 第 408 轮 · LinuxSystem 独立服务的桌面卸载预览

2026-12-29，ServerCenter、Docker、ProxyServer，P1、P4、P5。提交 `a39e94e52`。第 401 轮覆盖部署清单和原有预览回归，桌面 SSH 采集和影响评估仍未列出 Docker 独立监测服务。本轮补齐该项，同时核对使用相同二进制的代理凭据到期服务。仅改变客户端和测试，沿用 [407 版](#docker-response-407) Linux x64 完整包。

- [采集脚本](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/LinuxUninstallFacts.py)独立核对两个 systemd 单元，运行中的进程还须匹配账号、程序路径、文件身份、启动时间和完整参数。不可核实的项目显示未知，前后漂移时拒绝整份预览。个人版不读取两个系统服务。Ubuntu 普通账户 28 项测试通过，Windows 跳过的 Linux 个人目录测试由此补验。桌面 `--uninstall-preview-only` 覆盖 128 种组合、SSH 响应解析和四种模式的脚本摘要。
- [隔离启动](../../Tests/Deployment/linux_system_guardian_boot.sh)传入 `--docker-watch --preview-stream`，以私有文件描述符 3 将快照交给 [ServerCenter 测试](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/SshPreviewChannelChecks.cs) 的 `--linux-worker-preview-live` 和当前 Linux 启动器路径。不要打印原始快照。测试系统内以 root 运行脚本，使用 CAP_SYS_PTRACE 读取跨账号进程。正式客户端不会自动提权。
- `live1` 核对采集，`live2` 增加桌面解码和影响评估，`live3` 加入可执行文件身份复验。运行、额外覆盖配置、已停止、重新启动、保留后重装五份响应分别生成保留和清空预览。活动监测服务先停再移除注册，停止时仅预告移除注册，覆盖配置不确认归属。两项服务互不混淆。五步保留卸载、原身份重装和六步清空成功，宿主原服务 PID 未变，临时文件清理完成。
- 本轮使用 SSH 传递测试数据，未通过客户端自身 SSH 连接发起采集，也未操作图形界面。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| preview408-ordinary2.log | `8c2bed5758d0f3d6d5598596ae6eed3a9902be8efeed85823ed1b9a186bb340e` | [原始输出](evidence/preview408-ordinary2.txt) |
| preview408-desktop3.log | `1b1c16a60c7f0f262f53d85fa37932ee50db6a85d65a8fead467fccebbe6d275` | [原始输出](evidence/preview408-desktop3.txt) |
| preview408-live2.log | `a3d43910a52938aa1621a3ea0a11237b245ba2790167b4be01acf85e884faa51` | [原始输出](evidence/preview408-live2.txt) |
| preview408-live3.log | `2e9020360bd53530190a9c8f4865038654b2786374fa1feaec9c42a7c863f68b` | [原始输出](evidence/preview408-live3.txt) |
| preview408-python2.log | `53830ee8a4f15e501373296be870bbbe64505bd3faebca466781d974a157812c` | [原始输出](evidence/preview408-python2.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| preview408-build-desktop1.log | `83c81c18aa10d931173025d0731bb59c8265f7238806b1669090afc4f371a8e5` |
| preview408-build-desktop2.log | `90eb4fef886084717d51ad9edab487feea4bcda2c2c8a0106fd14924b74c07c2` |
| preview408-build-desktop3.log | `d48d12b818e2b2098edab9fd792edee6aae8c63c260e4fec211428511ae863f0` |
| preview408-desktop1.log | `1b1c16a60c7f0f262f53d85fa37932ee50db6a85d65a8fead467fccebbe6d275` |
| preview408-desktop2.log | `1b1c16a60c7f0f262f53d85fa37932ee50db6a85d65a8fead467fccebbe6d275` |
| preview408-live1.log | `25551e72196711c7015a2c0d759d83a6bd76cbc58b652c1eb1185780ceb871a7` |
| preview408-ordinary1.log | `6b47a2f40c74aef037faeb273e9aa60940764b88c079144c9c94459cad035414` |
| preview408-python1.log | `4835bdbe5b67360fdb48e0df0cc697258cceafedf016a9a9223883dcad36bb28` |

<a id="worker-ssh-409"></a>
### 第 409 轮 · 桌面 SSH.NET 读取 LinuxSystem 卸载影响

2026-12-29，ServerCenter、Docker、ProxyServer，P1、P5。测试提交 `081cfd4a8`。使用 [407 版](#docker-response-407) Linux x64 发布包和第 408 轮桌面代码，未改服务端。Ubuntu 隔离 systemd 启动内创建临时 OpenSSH 服务，仅监听隔离回环地址。临时密钥只允许[内嵌预览命令](../../Tests/Deployment/linux_worker_preview_ssh.py)，禁用密码、交互终端和转发。宿主 SSH 配置未调整。

- 使用 [linux_system_guardian_boot.sh](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--docker-watch` 与 SSH 操作账号持有的空目录 `/var/tmp/rk-nginx-clients.<随机字母数字>`，目录权限 0700。等私有 login 文件就绪后，由 [preview_workers](../../Tests/Server/drive_nginx_handoff.py) 接收已验证宿主的 SSH 连接、该目录和 ServerCenter 测试 DLL 路径。只转送 SSH 字节流，不输出 login。结束后移除临时目录与信号文件。
- [桌面测试](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/SshPreviewChannelChecks.cs)通过原生传输连接，核对临时主机指纹，连续两次调用 `IUninstallProbeTransport.InspectAsync`。服务端逐字比较收到的脚本，桌面核对预期安装 ID、版本、启动器和引擎摘要。保留与清空都把运行中的 Docker 监测服务列入平台停机步骤、代理凭据到期服务列入系统集成步骤，并预告移除两项注册。采集前后 Core 和监测进程未重启。
- 独立核对服务状态、额外覆盖配置、停止、重新启动、保留后重装和最终清空均通过。宿主原服务 PID 未变化。退出码 0，已清理测试系统、临时密钥、传输目录和上传物。桌面自动化另验证四模式脚本摘要、SSH 信任变化和严格解码。此项覆盖客户端传输和影响评估，未操作图形界面，也未以权限不足的 SSH 账号复验系统版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| preview409-live1.log | `91679675a7ed19e9b0614b750b9b7b519464365b4584aafb5bad446a17e870a3` | [原始输出](evidence/preview409-live1.txt) |
| preview409-desktop1.log | `1b1c16a60c7f0f262f53d85fa37932ee50db6a85d65a8fead467fccebbe6d275` | [原始输出](evidence/preview409-desktop1.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| preview409-build-desktop1.log | `18f816068533199d591cc9198ee1a234412898534568a3619a4dca42d62749ac` |


<a id="worker-uninstall-410"></a>
### 第 410 轮 · LinuxSystem 停服前归属检查与 Guardian 跨启动复验

2026-12-29，ServerCenter、Docker、ProxyServer、Guardian，P1、P3、P5。提交 `3b56f0ae4`。变更涉及 [Linux 系统卸载引擎](../../deployment/bootstrap/uninstall-relaxkonos.sh) 和桌面内置摘要，使用正式打包流程重新构建 `0.3.0-dev.stateless410` linux-x64 Server 整包，SHA-256 `233fd2482f3a0787a59eaf8c77abf32d969369d0c17368c8e1f8ff408e82991c`。桌面端只认新引擎摘要 `d860c56a49ee0b66b41bf0817d0a912f745178ab11525e32e53382436e7392f2`。每次使用独立 Ubuntu systemd-nspawn 测试根和私有 PID、网络命名空间。测试容器允许跨 UID 核对运行映像，未改宿主的服务权限。

- [后台服务测试](../../Tests/Deployment/linux_system_guardian_live.py)按[第 409 轮](#worker-ssh-409)复跑，真实桌面 SSH 读取安装版本和卸载器，保留和清空均能识别两项服务。仅替换 Docker 监测注册首行，执行保留卸载。恢复后仅将代理到期服务注册账号改为 root，执行清空。两次均重新加载 systemd 配置，未以更改后账号启动进程。两次退出码均为 65，安装记录逐字节不变，未产生 Guardian 脱离标记，修改的文件仍在。Core、Guardian、Helper、Docker 监测、代理到期的 PID 依次保持 410、377、345、358、351。
- 还原注册，验证覆盖配置、已停止与恢复运行三种预览，实际停止并启动 Core。保留卸载五步成功，重装沿用同一安装 ID，清空卸载六步成功。两次独立测试均清理临时上传和私有系统，宿主 Nginx、Squid 和 Docker 保持原 PID。
- 使用 [启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--guardian-reboot` 对同一测试根启动两次。第一次拒绝重放和重复启动。第二次任务 ID 保持不变，代次 3 到 4 只产生一条新运行。存在无效待恢复记录时五种操作均拒绝，移除测试记录后仅启动一次，代次到 5。最后卸载清空六步成功。覆盖两次私有系统启动，未做物理断电。
- Ubuntu 普通账号使用 [bubblewrap 用例](../../Tests/Deployment/retained_component_checks.py)运行真实卸载脚本，模拟 systemd 和协调器，30 项通过。程序移除等待确认时替换服务文件，确认后复查失败，回执标明程序移除失败、数据清理未执行，外来注册、程序和数据库保留。该项时序使用替身构造。
- Ubuntu 普通账号另跑预览 28 项、组件选择 6 项、挂载范围 5 项、SMB 12 项。本机启动器生成一致性检查、探针 3 项及 ServerCenter 的 `--uninstall-preview-only` 通过。桌面 Release 构建 0 错误、16 个警告，涉及空值、平台标注与 Avalonia 资源。未操作实际图形界面，未复验 Windows 个人版。
- 测试汇总日志只保留测试名称、计数与状态等字段。首次 fixture1 的运行器尾行误标为 LinuxUser，已纠正并以 fixture2 重跑全部 30 项，按后一次计数。构建日志只保留本地摘要。


| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| preview410-live1.log | `a271f64b9e3e2b123b4a4a0ab3b90af7278fd5a78dc2a115d83a5f30efb67fac` | [原始输出](evidence/preview410-live1.txt) |
| preview410-reboot1.log | `1097cf9962541c9230e5a43c1c08e620bd83f11b4f9573dfc9e4aa15e1bfa2c5` | [原始输出](evidence/preview410-reboot1.txt) |
| preview410-desktop1.log | `1b1c16a60c7f0f262f53d85fa37932ee50db6a85d65a8fead467fccebbe6d275` | [原始输出](evidence/preview410-desktop1.txt) |
| preview410-fixture2.log | `8a2d46142de045d08b32f4d09f8b31ff005def160eefc027e84b0825bc44557a` | [原始输出](evidence/preview410-fixture2.txt) |
| preview410-reg1.log | `43e88ea8daffcb929f681ac8ed71def3fbe62f2df4056e41dc1483343f93c742` | [原始输出](evidence/preview410-reg1.txt) |
| preview410-probe1.log | `fab33515dc0a718ef0637d9673202ca56d9bb9b86c0f9e3d640cc31070a731e3` | [原始输出](evidence/preview410-probe1.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux410.log | `03d0c391d11ba7ee868b47341e1498791b5216f9eb2b07e1d558ae5fd2af3282` |
| preview410-build-desktop1.log | `f3d27cb91cd40671d1411bc2f41d01194ce70c35c53d86b55b46f89b0c84cc95` |
| preview410-fixture1.log | `c1a175c52f0735ea1754e1740e3244c005968bf7756e95430d6c930853b074c1` |


<a id="docker-network-inspect-411"></a>
### 第 411 轮 · Docker 内置网络详情独立监测与跨进程恢复

2026-12-29，Docker、事件中心，P4。生产提交 `c86552284`，验收驱动 `50b371d4c`。监测进程与在线事件投影共用 Core 代码，按正式打包流程构建 linux-x64 Server `0.3.0-dev.stateless411`，SHA-256 `e7676550f882ca23800d97822ebaff24ded4dfb676d22aba5c8c627409ebde76`。使用 Ubuntu 隔离 systemd 内的非 root Core、Helper、正式服务单元与真实 dockerd。进程均位于私有系统内，已验证清理和宿主 Docker、Nginx、Squid 的 PID。

- [启动脚本](../../Tests/Server/run-squid-systemd-linux.sh)传入 `docker watch-api`，以 [Engine 授权插件](../../Tests/Server/docker-api-systemd-live.py)逐项延迟或拒绝指定 GET。[停服断言](../../Tests/Server/docker-watch-api-live.py)检查 Core 运行时独立进程不抢占，无套接字权限不请求。停 Core 后恢复权限，无登录建立三份基线。
- 只延迟 `GET /v1.47/networks/none` 18 秒，超过 15 秒期限。信息、列表、网络详情检查点序号分别为 0、0、1。改为 Engine 拒绝详情请求后，列表与信息成功均未解除告警。三种故障并存期间重启独立进程，无重复事件。前两种恢复后，第三条仍处于打开状态。
- 引擎信息仍有请求在途时启动 Core，3.8 秒完成 PAM 认证，无迟到误报。Core 只启用 `EventAlerts__DockerNetworkInspectProbeEnabled=true`，确认拒绝不会解除告警。恢复执行后认证 API 读回原告警 `5b23dfce-735c-487a-bd7b-95fd1b5fca40`，已解决、次数 1，无附加证据，无额外引擎信息或清单请求。
- 服务端事件投影与 HTTP、Docker 观察与控制、资源保护、桌面窄屏三语筛选均通过。Android 单元测试 17 项，API 37 手机只读模拟器隔离包 Compose 测试 11 项，均通过。此轮 Android 界面使用测试数据，不包含实体设备、生产接口交接或其他网络与卷插件验证。[移动端说明](../../Client/RelaxKonOS.Client.Android/docs/features/OperationsRecovery.md)。
- alerts 与 androidunit 为测试输出和 XML 中的通过项摘要。androidui1 首行为 API 等级，随后是应用与测试 APK 摘要。服务端及桌面测试工程 Release 构建分别有 32、21 个警告，均无错误。


| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| evt411-live1.log | `ea416822c20b6735dfdcb789414ad8d20d55a5e37371854b8b6bf7870c73d9a9` | [原始输出](evidence/evt411-live1.txt) |
| evt411-alerts.log | `f00f246aa66cac3232a0447b3e22c2b3b74ba5144c1c6ad67a0d5e27daf37f48` | [原始输出](evidence/evt411-alerts.txt) |
| evt411-docker-observation.log | `8b95dda8a85728123fd5c484688a3c657e6dfc9e7fe1ee02e5305ad76a93838a` | [原始输出](evidence/evt411-docker-observation.txt) |
| evt411-docker-resources.log | `0eeb62ba7a7ada9ef750eb1c286840734ee3c7eb064c37d386de601a697b5362` | [原始输出](evidence/evt411-docker-resources.txt) |
| evt411-docker-control.log | `ca98d42ffb19e509987762404e2afd21f0924b613814c9a23a561431c2b16859` | [原始输出](evidence/evt411-docker-control.txt) |
| evt411-desktop1.log | `d8c3245b3f817094674eb92557d1a077b536afc00023303a110e8a91d33e15af` | [原始输出](evidence/evt411-desktop1.txt) |
| evt411-androidunit.log | `7d57e79894c92670a4c65ca1a9638e9515c809ff9bee291b6bdfb66ffc535c98` | [原始输出](evidence/evt411-androidunit.txt) |
| evt411-androidui1.log | `fbb9211d137c3ab5fb2a5c85e61eb021f9ad4bbf6632d8948259cf604ef24b4a` | [原始输出](evidence/evt411-androidui1.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux411.log | `e5d459a57c581765dff48b0be06bd4904dc3e7da0661f93c24358c56d909ab39` |
| evt411-android1.log | `45956f1fb08a95624f54b89514eef8e1cc6a167b0b3f68bea1312793d2eef4c1` |
| evt411-build-desktop1.log | `e6d8767581a10efae57e6c8b6d6aeb81d17598b75bd6bac14bdf2d9c01f9895a` |
| evt411-build-server1.log | `6a834d88f55217cfdc4a2d6bc32f1324503f57a20efa824583787ffcdfc7ea46` |
| evt411-isolated1.log | `a794c14436606c2684f521a9b5238eaa06338968e5f2ea5c7d04f59bf5ae9fda` |
| evt411-server1.log | `2b57dde0b848d16fe3ff089d25b817d1dfed17eca644cedf1441defa0b97ec6f` |


<a id="alert-filters-412"></a>
### 第 412 轮 · 事件中心查询契约及 Android 真实告警确认

2026-12-29，LinuxSystem、EventAlerts、Docker，P1、P4。服务端修复 `9f08b2ea4`，测试 `e2da9c0c8`。Ubuntu 隔离 systemd、真实 Docker Engine、非 root Core、Helper、离线监测服务。沿用第 411 轮的 [启动脚本](../../Tests/Server/run-squid-systemd-linux.sh) 和 `docker watch-api`，本轮传入第五个参数，使用 [AD08-T8](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#ad08android-运维与恢复中心) 的单端路径。

- 先在 411 版复现失败。Android 登录成功，`status=open` 请求在测试第 45 行收到 Problem。服务端 `--event-alerts-only` 使用真实 HTTP 路由复现 `status=open&severity=error` 返回 400。原枚举绑定未采用 JSON 的命名策略。[查询路由](../../RelaxKonOS.Server/Endpoints/EventAlertEndpoints.cs)按响应枚举的 camelCase 名称严格匹配，查询条件可省略。测试验证状态、来源及严重性、未命中返回空集合、多词来源及六种非法输入。contract 为前后日志的相同查询、状态码与测试通过摘要。
- Core 路由变化，按正式流程完整构建 `0.3.0-dev.stateless412` linux-x64 Server，SHA-256 `2da5d94399a3d410ff9743285b8986ec3415d7657e47e1e66f878eecbd29836b`。同一 Android 构建复跑。只开启网络详情检查，停 Core 后由独立服务建立基线并记录超时。保持 Engine 读取拒绝，重启 Core，不提前处理告警。
- API 37 只读手机模拟器，应用自身 PAM 会话与正式仓库读取并确认。旧状态再次提交由客户端写入前复查返回 409。独立只读连接确认 SQLite 中 `f91a62e8-f3e0-4c0d-8783-e5b1d2fd9c8f` 只有一条确认、故障次数 1、检查点仍为 1。解除拒绝后检查点为 2，同一告警已解决。应用核对详情与筛选时间线为相同两条事件，注销后旧会话不能读。未使用实体设备或操作实际图形页面。
- live1 为首次失败，live2 为复跑通过。两次都已移除私有系统、上传物和通信目录，宿主三个服务 PID 保持不变。androidui1 记录 API 等级和两个 APK 摘要。修复后的服务端测试构建 12 个警告，无错误。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| evt412-contract.log | `ab37dccd829fc0872b067b9cd9141aecba6357e253526deb4292d767e00494c3` | [原始输出](evidence/evt412-contract.txt) |
| evt412-live1.log | `f2a88f27d9acdc1bf9b05262edd9525b329b66b6df307e307cae28b8e00139aa` | [原始输出](evidence/evt412-live1.txt) |
| evt412-live2.log | `6ef2ae9c8f5ee2e242d674609e665e2c6dfe7e8fe74286a4077135db566b2a52` | [原始输出](evidence/evt412-live2.txt) |
| evt412-androidui1.log | `3494fa9bab4110611ec56aff254f687d80853da4218bdd3f416177b71961e91f` | [原始输出](evidence/evt412-androidui1.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux412.log | `467b1768dc203d22167879a7e4e22c6c27fcde60c3577e6a3f313696856f13d1` |
| evt412-build-green1.log | `d839b9b764bea968937c8628c3d82f1b139b57a7f95eac47314ee79cd6a3bcab` |
| evt412-build-red1.log | `9787023c66eaf5c9c416589a9354975f36da5e1041763be3254f9fc8c1a35104` |
| evt412-green1.log | `c699581b3bc51d7eb11d1bac6e8188ac4baaeaf2a52e0a2ede62ba2ee5e1682c` |
| evt412-isolated1.log | `a5e0e840bcfd17925f366e992122c630f1ce84038cacb0964f03f83e4c8ed94d` |
| evt412-red1.log | `839e98c3639e0573dfe7413bd3b625d42f4975e1e0a8c76e77991486dfdd1061` |


<a id="alert-sync-413"></a>
### 第 413 轮 · 桌面原会话复核 Android 确认与 Core 恢复

2026-12-29，LinuxSystem、EventAlerts、Docker，P1、P4。测试提交 `e2da9c0c8`。使用[第 412 轮](#alert-filters-412)同一 Linux 发布包和 Android 隔离 APK，重新创建 Ubuntu 私有系统、Docker 引擎、测试身份和事件库。[联调驱动](../../Tests/Server/drive_nginx_handoff.py)的 `docker_alert=True` 模式传入 Windows 桌面测试程序。两个客户端经同一私有通道各自登录。所有凭据均由测试进程传递，未写入输出。

- [桌面端](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/NativeSiteHandoffChecks.cs)使用 AuthSession 和 RemoteEventAlertClient，首次读取未确认的网络详情故障，打开计数 1。Android 使用生产登录、告警列表、筛选时间线、确认与详情读取流程。重复确认被阻止。独立核对事件库确认只记录一次操作后才恢复 Engine 读取。
- Android 核对同一故障的两条事件并注销。桌面使用登录时保留的连接和会话刷新，核对原告警 `b28a494f-0401-48c8-ae30-a8bf1375982b` 的确认时间、不同的末次事件 ID、`docker.network_inspect_recovered`、已解决状态与发生次数 1，打开和已确认计数均为零。SQLite 中的告警 ID 一致，检查点为 2。
- 私有系统、上传文件和交接目录已清理。桌面告警权限、撤权及连接切换自动化另通过。桌面测试工程首次构建局部变量重名，修复后构建 81 个警告、0 错误。覆盖桌面和 Android 生产客户端读写路径，本轮没有操作两端图形界面，未验证实体手机、断网推送或 Windows 服务端。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| evt413-live1.log | `fb5bf3142c994af7070eb9a8a7ed9bbe3a2bb0e77ca552fb993cae9c211e1a06` | [原始输出](evidence/evt413-live1.txt) |
| evt413-capability.log | `cafc9cfbb3e412a40b0d38d66895b0d77c9dbd3c886a1aab8a8ff52a146528b6` | [原始输出](evidence/evt413-capability.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| evt413-build1.log | `254f075ca3cca85bf6624fdaf4e6ee2e5f6157b5853a44c4182dec0985a51cf6` |
| evt413-build2.log | `848bf18d03b06576c2a247a68898487728c5a329c337bb5742372a54efa61f0e` |

<a id="tunnel-removal-414"></a>
### 第 414 轮 · 删除单条隧道定义并跨端核对

2026-12-29，Tunnels，LinuxSystem，P1、P4、P5。生产提交 `50255b7df`，测试提交 `35a39b3c1`。Core 改动涉及路由注册、共享协议和 SQLite 建表，使用完整 Server 包在 Ubuntu 私有 systemd 中启动非 root Core、真实 Helper 与 PAM。414 版先验外部模式，415 版补查旧托管进程，最终包 SHA-256 为 `2a6b5b9c6501a1961840e8518782d61981b14388ad351f2d10e8bfe0c5e682b5`。两轮均未改动宿主服务。

- [单记录测试](../../Tests/Server/tunnel-removal-live.py)通过 `run-squid-systemd-linux.sh` 的 `tunnel-removal` 分支执行。按 ID 直接 DELETE 返回 405。额外字段 400，确认类别错误、替换目标、评审后修改修订及已成功请求重放均为 409，未执行的评审无收据。外部和托管配置均已验。重启 Core 与 Helper 后，删除的定义仍为 404，收据一致，同档案其他定义和原凭据可读。
- [桌面生产 SDK](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/TunnelHandoffChecks.cs)创建两条定义并移除第一条。[Android 隔离仪器测试](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/tunnels/TunnelHandoffTest.kt)在 API 37 模拟器接管，更新端口、轮换凭据、移除第二条并回读凭据。两端分别通过 PAM 登录。桌面原连接刷新读到空列表，再次申请删除被拒。通过 `tunnels` 分支与 `drive_nginx_handoff.py` 的 `tunnels=True` 复现。独立 SQLite 核对三次，已审计收据与剩余定义依次为 1/1、2/0、2/0。
- 双端首轮业务断言通过，外层清理遗漏四个空交接标记及上传包，退出 1。核对固定目录、空文件和包哈希后已清理。补齐外层清理列表，重跑退出 0，上传和交接目录均清除，宿主 Nginx、Squid、Docker PID 未变。首轮失败输出仅保留本地摘要。
- `--tunnels-scope-only`、`--frpc-state-only` 和 `--frpc-lifecycle-only` 通过。SQLite 注入撤权、审计失败、相同修订内容漂移、绑定与未决发布，均阻断删除。Android `*Tunnel*` 单元测试 50 项通过。 另将自包含 linux-x64 测试程序发往 Ubuntu，执行 Windows 本地跳过的 Linux 专用分支。模拟托管运行时仍在工作，重新打开提供程序并传入外部模式仍阻断，停止后放行。
- 本轮没有启动真实转发流量。独立运行与服务接管应对照既有专项记录。档案和凭据本身的评审删除、物理 Android 设备、两种 Windows 安装模式和 Linux 个人版均不计入本轮。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| tun414-live2.log | `aa936c18a542930c45e67e3d09383a2ac081e0e33ac9123051c9f82f1437da9c` | [原始输出](evidence/tun414-live2.txt) |
| tun414-capability.log | `13116c5e1b8b45ef43bb4e643c75dc64b5f9375f6b481c45262d61058a4db138` | [原始输出](evidence/tun414-capability.txt) |
| tun414-mode.log | `db811bfdb10d7c13e4ceca8e0065129761b5ce20e4b0460c0c631894d29b12c8` | [原始输出](evidence/tun414-mode.txt) |
| tun414-state.log | `7d7115e75cb326c0f7af6708fc649fc85f0a13fb5c1d1df4f74f3057ba0d891c` | [原始输出](evidence/tun414-state.txt) |
| tun414-androidui1.log | `2722574751cf82318f98b0fac5fdc9047dd434b250b508216af90e44ba7b27b0` | [原始输出](evidence/tun414-androidui1.txt) |
| tun415-live2.log | `ed97d641b6e13f465327ae546aa7ce96f1eba6bf5cb3512e0d081556fc87ef34` | [原始输出](evidence/tun415-live2.txt) |
| tun415-clean.log | `250b10552bca50c6bb0dbd4051aadabb49198e91aa356818fc4e578cd0e748f3` | [原始输出](evidence/tun415-clean.txt) |
| tun415-linux1.log | `0acbac7353870d6c692cbd52deb18ac387d4e5c500a451865994435209961231` | [原始输出](evidence/tun415-linux1.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux414.log | `49dd3b4a3aa35290630563dd2b9b9d066968ef8d063acb5386beb2624d0f0a77` |
| build-linux415.log | `6e3be277b2cc5ffbf9a0a40f85fdd19ee8600b245619144de205aff6c3113772` |
| tun414-android.log | `7a372def35a6b197c409f4f9c8bc9c3c9b99cf0bff679afd19ea465ac4c40946` |
| tun414-build-a.log | `ffe26235c3fded0b6a3bd6e8db7c86f5723f9ce74dadcbed864d1e158950eb37` |
| tun414-build-b.log | `f2a83803bd003cc176a6d18d4112781a43cd35046f6e0e69576a5e47b01a2c53` |
| tun414-build-desktop.log | `8df9d83d273a7e7573eca9bac37736705689e7e3b4375f8983bd93948474f484` |
| tun414-build-final.log | `9118cebb456a9fc4798dd2019044017c8192eb5cc31121b153f2ebde5415dbe9` |
| tun414-build-handoff.log | `69489302a410b5f2b0edae0683a1e2087819aaee92ec3ed91117dca119e065a1` |
| tun414-build-mode.log | `a86a91587d7783d81cc1f7988f835121d922564aa0c5e620d07c365742c82fd7` |
| tun414-desktop.log | `13116c5e1b8b45ef43bb4e643c75dc64b5f9375f6b481c45262d61058a4db138` |
| tun414-final.log | `db811bfdb10d7c13e4ceca8e0065129761b5ce20e4b0460c0c631894d29b12c8` |
| tun414-isolated1.log | `d8fc3a4ddb56092bb8b43bd7f7c31e94d184481c5f9e9cfad7c1e6cd8a201358` |
| tun414-lifecycle.log | `db811bfdb10d7c13e4ceca8e0065129761b5ce20e4b0460c0c631894d29b12c8` |
| tun414-live1.log | `197a4a383cbef812c1ab645839cd0fad80fdbc798538066acebd0187976e8751` |
| tun415-live1.log | `3dcdb993cb204d0b036bea83e41e75065b9b0633e10a3f2faa57edca7a058b2e` |
| tun415-publish.log | `4ea737387b2e31311dca98571f3a7a34fa90921e25dfcfad8fd3e7b51566f8e6` |

<a id="tunnel-profile-415"></a>
### 第 415 轮 · 档案与凭据显式删除、控制权交接与离线清空预检

2026-12-29，Tunnels，P1、P4、P5。生产和调用方 `e87fa011c`，安装模式验证 `b588dcf99`。416 版变更涉及 Core、SQLite、共享契约与两端客户端，系统验收使用全新 Server 包。Linux x64 SHA-256 为 `89e0f16bec56dfa230ad21bf6838cef0c4c59771bd3a4f6b1b3051fef19f9d22`，Windows x64 SHA-256 为 `79f707182d667e163d575faf45ece605787c321c187232a10e107ab77276e76b`。统一的 `recordId` 配合 `dataId` 区分单条定义和空档案。评审及执行都不隐式停止服务，移除档案时才一并删除其所存令牌。

- **LinuxSystem** 在 Ubuntu 私有 systemd 用[隧道脚本](../../Tests/Server/tunnel-removal-live.py)的 `tunnel-removal` 场景验证。两种直接 DELETE 均为 405，关联定义、类别替换、评审后轮换令牌、失效修订和重放均被拒绝。重启后核对两种收据和剩余凭据。独立查询 SQLite 验被删除档案无孤立凭据且有对应审计。停机执行真实 `check-data-purge`，仍有定义、仅剩档案与令牌时均返回 66 并保留 `tunnels.definitions`，显式清理后即使保留收据也返回 0。未执行宿主清空，宿主三个服务 PID 均未变。
- **跨端** 通过 `tunnels` 场景和 [drive_nginx_handoff.py](../../Tests/Server/drive_nginx_handoff.py) 的 `tunnels=True` 复验。Windows 桌面 SDK 与 API 37 隔离模拟器分别经 PAM 验证，各删除一条定义及一个带令牌的临时档案，保留另一档案并核实轮换后的值。SQLite 三次读取已审计的档案删除数为 1、2、2，已删目标的档案和加密值均为零。旧桌面会话可刷新，无法继续删除。未覆盖物理 Android 和界面点击。
- **WindowsSystem** 在已核验主机指纹的 Windows 11 Home 虚拟机上安装到空白系统，仅监听回环。安装 ID `rki-92b1e9b5b29190e950262a6b2cbe6e6a`。使用 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 的 `-ExerciseFrpcAccess`。第一次验证授权、撤权、交接、凭据隔离和删除。第二次复用同一安装验证两个旧入口 405、引用阻断、定义移除、重放拒绝及空档案清理。清空预检在移除最后一个档案前阻断，移除后放行。按安装 ID 正式卸载并清空测试数据，复核服务、进程、安装根、数据根和临时目录均已清理。
- **LinuxUser** 使用 [个人版测试](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 的 `--proxy-profile` 与真实 PAM 会话。前两次旧请求预期误写为 405。核对宿主中间件先于路由匹配拦截整个前缀后，第三次验证评审、执行、回执和两个旧 DELETE 请求均返回 403 且类型严格为 `privileged-feature-unavailable`。个人版临时安装与上传已清理。该模式只验拒绝。
- **WindowsUser** 需非管理员桌面与 UAC，依用户要求暂缓。没有启动真实 frpc 服务、开放外部转发或模拟断电。初次构建时客户端字段和 SQL 参数类型尚未同步，修正后服务端、桌面和 Android 回归均通过。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| tun416-live2.log | `ff77f965d515f1446b7ad076bce33dd54710d9788ac82011ee258ef0dba35443` | [原始输出](evidence/tun416-live2.txt) |
| tun417-live1.log | `1f67902600fdcba8842dcfb2b2163a36a47479ea077896703ef15b73c42b709e` | [原始输出](evidence/tun417-live1.txt) |
| tun416-windows2.log | `d674b12906e2435e39f7e071223ab97c6e445c338a5f223c1bd07c204006997d` | [原始输出](evidence/tun416-windows2.txt) |
| tun416-uninstall.log | `8b40fef33bf4dcbed9fe10dc52762de90058793261ea0f7ed2556d37824aec24` | [原始输出](evidence/tun416-uninstall.txt) |
| tun416-winclean.log | `472b296768c331df86ad29f967cfbb35f3463080ed8d90660733a4b0a0503ffb` | [原始输出](evidence/tun416-winclean.txt) |
| tun416-user3.log | `655d1614f0c67ded56568281f2e755c26ab01cf4cbc905a66efd313d20d5799d` | [原始输出](evidence/tun416-user3.txt) |
| tun416-lifecycle.log | `225cb0f0577398977591185cbca6de41f54ce25a408e2b24475481911145574c` | [原始输出](evidence/tun416-lifecycle.txt) |
| tun416-desktop.log | `13116c5e1b8b45ef43bb4e643c75dc64b5f9375f6b481c45262d61058a4db138` | [原始输出](evidence/tun416-desktop.txt) |
| tun416-androidui1.log | `6d672657944409479e82217b7cf02ac581b426796433a53bb0a0e6e1785e872d` | [原始输出](evidence/tun416-androidui1.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux416.log | `1a6314a26cb8cf3e7b2bfa6c7ecba0fac1fd6d9fb2d620aff45be0fd93110e53` |
| build-win416.log | `5955c516b55ce968035f85eb28981b175e5d1905f9a1ddcc9452ae1800e07b6f` |
| tun416-android.log | `13870edef8192d5cc0b1fd174a01b65391ac5585e8ee970766349ce258c8a5ec` |
| tun416-build-desktop.log | `664822ab1759933d56369e5649a935b0d6858668cf602b9e988acc33dfb0500b` |
| tun416-build-first.log | `a7132f525d8c9f4462757625dba5e0600413d214c564234b680e7223b2b0144a` |
| tun416-build-second.log | `cc712f821da58cbbe4852fab90fee0970435c4c921a2870a2c298f84f92c936c` |
| tun416-isolated1.log | `7eb4d98a975f1f91df422fcdb658630edcac87710dce9a31fa0f8872386d36bc` |
| tun416-live1.log | `3418997316f4fec13b8b96016fac8a3ded616d120c7ae25f767123d0e45a31bd` |
| tun416-user1.log | `115caa4f9cfa5417de7716a5e31b32b7baa5d5525954468452b4b30255023075` |
| tun416-user2.log | `69adfc23258e66a453b912402872dfc080cfc90c6b88312b3cadc484e76462dd` |
| tun416-wincopy.log | `e11f9b0c55a604159c95a21d647c8225dd6e643bb1d3b345e2d157b9ce5d2806` |
| tun416-windows1.log | `d0f14668904a65a3c97f7ac593b34b8347527209cb1f6046808faf675a587e2c` |

<a id="guardian-heartbeat-416"></a>
### 第 416 轮 LinuxSystem 在 Core 停服时独立监测 Guardian

本轮涉及 P4 的 EventAlerts、ProcessGuardian 和 P5 的平台卸载。改动涉及服务端入口、systemd 服务、安装和卸载引擎，故在 Ubuntu 的私有 systemd-nspawn 中实装完整 linux-x64 Server。容器只有回环网卡。各场景核对宿主 Nginx、Squid 和 Docker 的进程号不变，单独清理临时安装、传输目录和预览通道。

- **发行包和失败记录**。初版 `0.3.0-dev.stateless418` 的 SHA-256 为 `3bbd81f5e8f0ad645e1ae31e140fb8abe057b6794d29f9c98ab3b213d024f9da`。安装健康检查返回 70，跟踪到独立服务解析脱敏组件缺少配置。显式提供脱敏配置并抽出共享心跳状态机后，改测 `0.3.0-dev.stateless419`，SHA-256 为 `d4d82f73e3adfc374ca5bc6dbb562628dd80d47798a51a506ac52b0f984b4b28`。仅 419 计通过。以下场景使用 [隔离启动脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 和 [验收断言](../../Tests/Deployment/linux_system_guardian_live.py)。
- **停服和恢复**。`--guardian-watch` 核对非 root 进程、实际可执行文件、单实例锁和健康基线。临时阻止 Agent 自动拉起 Core，停止两者后直接读 SQLite，心跳序号由 0 变为 1，产生一次告警。重启监测进程再等 26 秒，仍只有一条事件。单独启动真实 Agent 后，Core 仍停机，序号变为 2，告警已解除，累计发生一次且事件只有故障和恢复两条。Core 恢复后再等 12 秒，无重复。首次清空卸载计划 `uplan-64342e570c2c4258a739d1e5abfa14d9` 全部完成。
- **保留 Agent**。第二次完整运行另核对监测进程的网络命名空间与环境变量排除项。保留卸载 `uplan-9143dce4e26b41829893c49c32371d51` 完成四步，Agent PID 不变，监测进程、服务文件、运行目录与平台程序均移除。重装后安装身份和 Agent PID 不变，监测进程重新建立，事件数仍为 2。最后执行 `uplan-5e73eee6a442460694091f7bab867915` 清空，核验测试程序与数据根均不存在。
- **跨版本**。`--docker-watch-rollback` 使用旧包 `0.3.0-dev.stateless400b`（SHA-256 `41f70c3f62b2ed8b0dd303d1b4ac1d2d97af6f643662a80584d785a566e25ce9`），依次安装、升级到 419、回滚、再升级。每次核对安装身份、当前版本、Core 实际程序、Helper 文件与进程和 HTTP 健康响应。两个监测服务随新版本启用，回滚后复核旧进程、注册、开机链接与运行目录均已移除。最后清空卸载通过。
- **远程预览与防漂移**。`--docker-watch` 带私有 SSH 通道，桌面端通过固定指纹的 OpenSSH 分别预览保留和清空，匹配九项集成及已安装引擎摘要。更换 Guardian 监测命令、Docker 监测服务标识或到期服务账户后，卸载均在停止前拒绝，六个 PID 和安装记录不变。还原后完成保留、重装与清空。独立核对 Linux 采集 28 项、卸载 31 项及启动器 3 项。服务端告警、桌面四模式预览和 Android 安装选项契约回归通过。`gwatch419-checks.log` 摘录三项的通过行。`gwatch418-preview419` 和 `gwatch418-rollback419` 的前缀是工作目录编号，两次实际安装的新版均为 419。
- **边界**。LinuxUser、WindowsSystem、WindowsUser 仍由在线 Core 采样。本轮未实测这三种模式的心跳交接，未操作 Windows 个人版 UAC。Android 仅跑契约测试。未模拟整机断电，采样间短暂故障及其他来源仍有待验项。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| gwatch419-live1.log | `fbfb01daa70bd8a95ceb4ba58d5964db13fe2a3656cb10f0984237b80e8d2865` | [原始输出](evidence/gwatch419-live1.txt) |
| gwatch419-live2.log | `d719233d6d5c4139ea26be95804a1f8485fdd98d2b2392dde0fb1cc0ec8d62a0` | [原始输出](evidence/gwatch419-live2.txt) |
| gwatch418-preview419.log | `4e93dbd4e8ddc70a5c6c014477d320828996d0f5bdc4074cb15b24ae4eb27859` | [原始输出](evidence/gwatch418-preview419.txt) |
| gwatch418-rollback419.log | `27558636e9907d1778dd859ddf78b6c8f2439dc4102c838049ec57cd560325a1` | [原始输出](evidence/gwatch418-rollback419.txt) |
| gwatch418-facts2.log | `a6d125343ff03005d49fcdcd33e5caa4b12582caaaab470446f7620a73367144` | [原始输出](evidence/gwatch418-facts2.txt) |
| gwatch418-retained2.log | `d831da8bcfd45a39accaeb3c13688e9fd30f62b470c745d849fc87d104b66428` | [原始输出](evidence/gwatch418-retained2.txt) |
| gwatch419-launcher.log | `86587f7d4209c5a0a776f15d81bf6d5f8df2da58c2d7dfc63f405a79c84a18c5` | [原始输出](evidence/gwatch419-launcher.txt) |
| gwatch419-checks.log | `d024d3a870dea616604dfff0767744968b007369d4b08413586eb3ff3e865461` | [原始输出](evidence/gwatch419-checks.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux418.log | `00308b1a7bea435ef7c3b20d767802d3aef9e0443c8475525bcb33d3a3409eef` |
| build-linux419.log | `5c49f5183224a9510e3221fad9aecc4fd1ae9e5ef4705e3164f3a3f90df6a362` |
| gwatch418-android.log | `8a7794201a4d56f5b97ac03d751dfcf1b3f2024c328fadca9c25cf7603b47ba0` |
| gwatch418-client.log | `5a65d519a601d88930aa70f3155ede64e7169c5225a15edf9a4dce7e1aa76cc3` |
| gwatch418-client2.log | `041d33623de5e6e3f54a944a97d02bb26a5239686d72dd20dce280314f548fde` |
| gwatch418-facts.log | `a12be720b6b64959e3ff57ebabb828aee344c43c4acd302a31c48c57bb742c94` |
| gwatch418-live1.log | `3334d1fff3da82c711356e4bb553d56c21321d3d8a17924bec72ee9669c2393a` |
| gwatch418-live2.log | `9f3555493409a50268077520134252086b3878aab35d476eec9b37ea3451b4ae` |
| gwatch418-live3.log | `f7c03fba1f4f81fece6b49853afd8732d9e4218cc57d85589e9e18c0f3bd26dd` |
| gwatch418-live4.log | `0af98f7000fd7fd1661c4e6c6698b15bb105b9649c04b2427cd6aced98f80403` |
| gwatch418-retained.log | `3e07c885eb28c6071f4017848d0b331da187d4801b2d9be5a01abc5ed5012ee6` |
| gwatch418-server.log | `cbb4d437080c2c71b00e4707744de5137f04375e0562d7eff1c5b3feda805599` |
| gwatch418-server2.log | `ea24ad2cfdb69e844709e50246369a78f1f099d029e8c3f7b6b9fa152a6a7840` |

<a id="tunnel-ui-417"></a>
### 第 417 轮 LinuxSystem 隧道管理界面删除与跨端交接

本轮复核 P1、P5。Ubuntu 私有 systemd 使用 `0.3.0-dev.stateless419` 的 linux-x64 Server 和 Helper，Server 包 SHA-256 为 `d4d82f73e3adfc374ca5bc6dbb562628dd80d47798a51a506ac52b0f984b4b28`。客户端和验收脚本变更，复用上轮发布产物。[交接驱动](../../Tests/Server/drive_nginx_handoff.py)的 `tunnels=True` 场景和[桌面断言](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/TunnelHandoffChecks.cs)连接真实 PAM 会话。移动端操作步骤与测试入口见 [Android 隧道文档](../../Client/RelaxKonOS.Client.Android/docs/features/Tunnels.md#跨端验收)。

- **生产界面和数据库**。桌面 SDK 创建草稿并移除一条定义和一个带令牌的档案。API 37 隔离手机模拟器接管后修改端口，拒绝读取旧修订，轮换令牌。在生产页面核对有关联时无法删除档案，分别执行取消、暂停恢复及确认删除。删除定义后复读原档案的当前令牌，删除临时档案后列表回到保留项。SQLite 三次核对两类已审计移除数分别为 1、2、2，定义剩余数分别为 1、0、0。已删档案无残留凭据。桌面原会话仅能读脱敏列表，访问编辑详情和再次移除均为 403。宿主 Nginx、Squid、Docker PID 不变，私有实例及上传清理完成。
- **复现和修复**。首轮界面路径通过后，额外用模拟网关重放取消前的回调，`stale1` 断言失败，确认旧回调仍可发起删除。修复后 `stale2` 通过，旧确认、旧取消与切换后的回调失效，连续触发当前确认只发送一次，服务端拒绝时保留选择。整组回归发现快速暂停后恢复可能保留确认框，改为收到暂停事件立即清除。两条编辑测试补充关联档案。首次整组执行和另一轮交接重叠，仪器进程中断，该次整组不计通过。第二次整组跑完 22 项，其中 FRPS 停止确认有 1 项失败。共用修复后的确认组件并补充 FRPS 编辑器重载测试，最终串行执行，23 项界面测试全部通过，另有 69 项单元测试通过。`tun420-live3` 为最终跨端运行，`tun420-androiduicompose3` 按顺序记录 API 级别、应用和仪器 APK 的 SHA-256 与安装结果，`tun420-unitchecks3` 由 Gradle 结果 XML 汇总。
- **边界**。只测桌面 SDK、手机模拟器和 Linux 系统版服务。没有连接实体 Android、点击桌面窗口、运行真实 frpc 流量或变更宿主网络。Windows 个人版仍等待非管理员桌面确认。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| tun420-live3.log | `ff9d87973604cc3d0628ecdda9c11fe9652f29f112697e0a63180fe6076f7d8b` | [原始输出](evidence/tun420-live3.txt) |
| tun420-androiduicompose3.log | `54099042606a028332fa9ec82e065e679477299d9c047e590a569ddee91fcc15` | [原始输出](evidence/tun420-androiduicompose3.txt) |
| tun420-compose3.log | `588b3aea3df54d429bd2c17d599b055a29a57bc37385420d3c9e921fafd797d8` | [原始输出](evidence/tun420-compose3.txt) |
| tun420-unitchecks3.log | `09a4e7c113e17c784c2dcc19b31d3694fb33f2869447ad1c17da325bbac8b252` | [原始输出](evidence/tun420-unitchecks3.txt) |
| tun420-stale2.log | `b5c62ed1901682acdfa636ddee32bf0971cbf1a6a0975fe2f8caf783aff29671` | [原始输出](evidence/tun420-stale2.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| tun420-androidui1.log | `bede2e8b2da2c1997bdeb8602fa2a3ceec8aa3ad82c719b7ab005b4034b54213` |
| tun420-androiduicompose.log | `b209f6483bdac32b6da7241500010d4458ad9a272671e1613dc1607100bcd8ed` |
| tun420-androiduicompose2.log | `3082f57dba8bb5a94b5ca400697da9c0454261dedcb1a342725eb18caaef47ab` |
| tun420-androiduistale1.log | `fba9bc9d76999e1cc6425235892c8ca9e50a380542d95ffed6ba4f694c97a64e` |
| tun420-androiduistale2.log | `b209f6483bdac32b6da7241500010d4458ad9a272671e1613dc1607100bcd8ed` |
| tun420-compose.log | `75ef98444ada7a9e5ebd878c2097ee2c6aeb238d9e43afd1d551c558ede596aa` |
| tun420-compose2.log | `bc121bd422c8edf991c86dcee67bb4c5e646bcfa600eac838ef371a4fc8de4f5` |
| tun420-isolated1.log | `a0d51d24da946ef2e67f48d911589e3f858f1e4343f6eccfa2a8371178ca97a7` |
| tun420-isolatedcompose.log | `2d2cc8c0b366b4ad0c9b9293f38444dc4e0ccf6e89a5df24559fadaf9035114f` |
| tun420-isolatedcompose2.log | `f94a5a638d6acba6423a68a3aa5447549f900d01a92d3856defd5d1d2d861ba7` |
| tun420-isolatedcompose3.log | `9b952155aee04940c39e410bd99544f0423086c42b5f9ece05455865112564b9` |
| tun420-isolatedstale1.log | `6643f0819005d8cb04a858ea60ed7ee2de6dafc97d739d2636b5283c5fd8dd17` |
| tun420-isolatedstale2.log | `f3026cd562e6c85b3fcc75773608e7ce3e6f4e316cf9d83f0b783e0138172600` |
| tun420-live1.log | `41383bd0a457e6c416a6fc9132a40863b132e83e6ccc500909fcb904d89035f4` |
| tun420-live2.log | `d273b7c8081bf194a5053b818d241a5bf8bea051f68696dd02eca6d5ea61e719` |
| tun420-stale0.log | `90beb1394631438c2da50e92e6ac2b5cca26b4fd341195a5cb66a57de3e3cbdc` |
| tun420-stale1.log | `c6bf5b1f58ad6e5221c30cb8d775ac8daf84b503593458a3eb820771713e47d4` |
| tun420-unit.log | `904659d33f1591a892fb5db5947f34b4f0876626662c1550c31b12cdc8c1edcd` |
| tun420-unit2.log | `a553ef7584abde2d8fe5b0a9f3620a3f9689d0833b5f337395214b1c1c51d441` |
| tun420-unit3.log | `a00565bff5374a77f7f1c74698e3c7685bff82c29b7cf847beb20ce5f66c7bc0` |
| tun420-unitchecks.log | `09a4e7c113e17c784c2dcc19b31d3694fb33f2869447ad1c17da325bbac8b252` |

<a id="tunnel-token-418"></a>
### 第 418 轮 隧道凭据条件写入及跨端旧修订拒绝

本轮复核 P1、P3、P5。旧的令牌接口只传值，无法识别旧编辑器写入。Core、共享协议、SDK 与客户端统一要求 `expectedRevision`，令牌、档案修订、更新时间与成功审计共用 SQLite 写事务。由于改动涉及 Core 端点、存储事务与共享协议，两种系统版均使用完整 `0.3.0-dev.stateless421` Server 包。

- **LinuxSystem**。linux-x64 SHA-256 为 `b9b42fe03ab2b6800d4fcb8c9674ec1fbb6d0c19927132b21770aca253253b7d`。在 Ubuntu 私有 systemd 用[档案移除脚本](../../Tests/Server/tunnel-removal-live.py)核对缺修订与多余字段均为 400，修订 0 返回 409，首次写入 204 并推进到 2。另一档案在修订 3 完成删除评审后轮换至 4，旧令牌写入、关闭令牌认证、旧修订评审及已签发的旧确认均返回 409。重新读取仍为新值。复核显式清理、两次重启和停机清空预检。首轮输出过滤器隐藏了两条含敏感字段名称的固定提示。保持过滤规则，仅调整提示后完整重跑，见 `token421-live2`。
- **跨端**。[桌面 SDK](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/TunnelHandoffChecks.cs)和 [Android 隔离应用](../../Client/RelaxKonOS.Client.Android/docs/features/Tunnels.md#跨端验收)先后通过 PAM。桌面首次写入后拒绝旧修订重试。API 37 手机模拟器修改端口后轮换令牌，再用轮换前修订写入得到 409 和 `tunnel.revision_conflict`。旧编辑详情失效，新值可回读，删除确认及回到列表通过。原桌面会话使用最新修订仍因失去控制权返回 403。独立读取数据库三次，档案修订依次为 2、4、4，成功令牌写入数为 1、2、2。两次 Ubuntu 场景均核对宿主 Nginx、Squid 和 Docker PID 不变，私有启动与上传已清理。交接日志的 422 是测试任务编号，使用同一 421 包。
- **WindowsSystem**。win-x64 SHA-256 为 `33148279cced5df63dd027ffeb460c96fe5712e34c74cb07ff0c6e404bacb03b`。在已核验 SSH 身份的 Windows 11 Home 虚拟机空白安装，仅监听回环。安装 `rki-8eb5075d7a13cbd65ea407ac075515a3`。使用 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 的 `-ExerciseFrpcAccess` 验缺修订 400、条件写入 204、过期修订 409 和控制权交接后的 403。按修订 2 评审移除空档案，清空预检从阻断转为放行。临时账户已清理，核对版本与安装 ID 后执行卸载计划 `uplan-79bc13b8d53f443f987cf13c67cd2b35`，六步完成，复查服务、进程、程序、数据和暂存目录均无残留。
- **回归与范围**。使用独立数据库上下文复核写入相同值也推进修订，拒绝过期修改，审计异常使写入回滚。桌面编辑失败重试和权限回归、FRPC 状态与生命周期通过，`token421-regression` 摘录通过行。Android 69 项单元测试通过，结果来自 Gradle XML。联合部署测试程序集仅编译。LinuxUser 与 WindowsUser 未在本轮实测。未连接实体 Android，未验证真实外部 FRP 流量、Windows SCM 服务安装或断电恢复。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| token421-live2.log | `4ca3cee797acc818b17f4b8a72beb6ceaf68efeec90f67f420c440f3bf37dfda` | [原始输出](evidence/token421-live2.txt) |
| token422-live1.log | `906f13cc5641641ae9fd0b913d6f1e498d356bd3bb4a7560665d2c3de9c1513a` | [原始输出](evidence/token422-live1.txt) |
| token421-androidui1.log | `9aa69b20da3b9a684286c392024bedd3756b2e1d829d5826a723d635b920a82c` | [原始输出](evidence/token421-androidui1.txt) |
| token421-windows1.log | `c7adc23441691dccae06b525a3ddb1b9fbd6f27cc90f58f098c0c54abec1b85a` | [原始输出](evidence/token421-windows1.txt) |
| token421-uninstall.log | `5f4046b93ba53cd0fc3d8e5773736fb4cff12bd39fef758ed7a7f6e47732de37` | [原始输出](evidence/token421-uninstall.txt) |
| token421-winclean.log | `472b296768c331df86ad29f967cfbb35f3463080ed8d90660733a4b0a0503ffb` | [原始输出](evidence/token421-winclean.txt) |
| token421-unitchecks.log | `09a4e7c113e17c784c2dcc19b31d3694fb33f2869447ad1c17da325bbac8b252` | [原始输出](evidence/token421-unitchecks.txt) |
| token421-regression.log | `0fea2666b06aadce27a373ee8571d14509614686979bba6b7119c4d653881e0b` | [原始输出](evidence/token421-regression.txt) |

| 本地记录 | SHA-256 |
| --- | --- |
| build-linux421.log | `e140c7d4f67ab6c6a09f0ec79b9858deb0f1fb939354d5bed1d6716cd5da2c0b` |
| build-win421.log | `be1ccd080882bb96f0c1fb2bef1f97ea4590f35185b330780e02a120b3ea049a` |
| token421-desktop1.log | `c47f76e09b46409673df776d777fdcaa55eae9f1ca4667cb0cd7e109d59daf96` |
| token421-isolated1.log | `edd0eaddc290b17a30bef09086d32a4ff356bd8b9d4a3ce26bf2a9b730cf0dec` |
| token421-lifecycle1.log | `5e7ed91abc2bf3e8d9ff835bb87a3ae3f16c195463d40c1fff8a7d9ffca9637b` |
| token421-live1.log | `f5ae255ab56892c98c9e8d38e967cd1dca59740b7bfb5ef47ced2e631a00663a` |
| token421-modules.log | `2a147aec4d08b21a4db424f623cf9b50aed124cb42fe73fc2c0f60c0338d026b` |
| token421-state.log | `7d7115e75cb326c0f7af6708fc649fc85f0a13fb5c1d1df4f74f3057ba0d891c` |
| token421-unit2.log | `436028f6bfd3313d245dfe5dda8e12baa22eecc5391ac9e67d6f998810487afb` |
| token421-wincopy.log | `61a668dc2fd65047031a3fbe053309f0d77df6ceb8521d9ce3f79aa054fc9ed5` |

<a id="component-batch-419"></a>
### 第 419 轮 平台复核后执行组件批次并核实逐项回执

P5，生产与回归 `872436d69`，跨系统实机用例 `328ad8e1c`。变更涉及 Server 私有协调命令及安装引擎，使用完整 0.3.0-dev.stateless423 Server。linux-x64 包 SHA-256 为 `1ac7481f8eb588115055a0572f27f1dbe1ac093c804da30735999ad1113febe8`，win-x64 为 `9eb8748ec20ad2d15b6be70c8b9bd18f3e089e9f6a61c50e3889d571109d4b1a`。

| 模式 | 结果与边界 |
| --- | --- |
| LinuxSystem | Ubuntu 隔离 systemd 启动，使用 [--component-uninstall](../../Tests/Deployment/linux_system_guardian_boot.sh)。未决事务在停服前阻断。显式选择 mihomo,frp 后按 frp,mihomo 处理，保留与清空分别核对 7 和 8 条步骤记录，其中 Guardian 和平台程序分开记录。验证内层逐项回执、保留后身份接回和清空。宿主 Nginx、Squid、Docker 进程不变。32 个隔离脚本用例另测组件调用前拒绝和回执篡改。 |
| WindowsSystem | Windows 11 Home 虚拟机，使用 [-ExerciseComponentBatchOnly](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)。相同批次两次卸载均核对内外层回执。保留后安装号和密钥不变。最终服务、程序、数据和测试暂存均移除。 |
| LinuxUser | 普通账户 9 个卸载范围与管道用例通过，固定空清单。本轮没有实装个人版。 |
| WindowsUser | 真实 Windows Server 进程配合模拟卸载动作，覆盖组合成功与回执失败。尚缺非提权桌面和 UAC 整机复验。 |

两台系统版均在无受管 FRP 和 Mihomo 的环境验证。Mihomo 只核对残留。未验证第三方软件实际移除、跨进程续跑、断电或第 6 阶段业务销毁合并。Windows 实机和本地回归副本仅提取 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-423-boot.log | `86b12e9287811900e3b242441dd2e4d6a203735fcb04603ad49828eb8dda757b` | [原始输出](evidence/p5-423-boot.txt) |
| p5-423-winpass.log | `376bcef8531b527688ec8344a7a6fb7fdf445029eddaab59e29fcbe21d2cd7b3` | [原始输出](evidence/p5-423-winpass.txt) |
| p5-423-winclean.log | `6849f172c265e69c653193334f3fc1ac877b1b64f4087d6ce7acc258a8ffb34e` | [原始输出](evidence/p5-423-winclean.txt) |
| p5-423-retain.log | `608933a23f2e21683ff342a199c5c6c0180fc5cc69cdca9d2e8b6c9947e2594a` | [原始输出](evidence/p5-423-retain.txt) |
| p5-423-user2.log | `1eb11d8df8f4caf83fc67800465a6ddb6b2c4bf4208191821b0e9ec762e1749f` | [原始输出](evidence/p5-423-user2.txt) |
| p5-423-winpipes.log | `df32d9647fa09f583ccddd98379abaf8566aba7415a11f5a3a2ed23a39e63ae4` | [原始输出](evidence/p5-423-winpipes.txt) |
| p5-423-regpass.log | `158501c682d0ba119d812b021e5d4f98aca88cdf5422d855e6db578b95b86e82` | [原始输出](evidence/p5-423-regpass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux423.log | `4b53adde76f89803aa245d01eeac800831bc7abb64945c4a350299b339b01df1` |
| build-win423.log | `66fe990fefcc870cd42346a427c6f628dc22d5dcfcf7183e47c7b5fb35ea4cb5` |
| p5-423-winlive.log | `e68fcd342297fdb320d11f886ca76acc552d2f3fc5bdd51fd72f469da17bee6f` |
| p5-423-reg.log | `0a057d54b6c9b11fa0154ae361d7dde86392dc4267f99e2a157306152b7c9a00` |

<a id="uninstall-retry-420"></a>
### 第 420 轮 Linux 系统版确认归档失败后跨进程接续

P5，生产与回归 `1c8b945c3`。Server 私有入口和系统卸载引擎一同变更，因此使用完整 linux-x64 Server 0.3.0-dev.stateless424，SHA-256 为 `050293a147eb04913bbfa062d360d7639950fd36e7c7668ba4b94972ce1cd63a`。在 Ubuntu 私有 systemd 中运行 [--component-uninstall](../../Tests/Deployment/linux_system_guardian_boot.sh) 与[真实安装用例](../../Tests/Deployment/linux_system_guardian_live.py)。

- 复测 FRP 与 Mihomo 空清单项、保留数据重装和清空。检查外部平台记录文件归 root 且权限为 0600。
- 再次安装后选择 Mihomo 残留检查和清空数据。在归档目标创建同名目录，维护进程完成后，平台第 5 阶段返回失败。核对失败回执与持久化内容一致，Guardian、平台程序和平台数据均未进入删除阶段。程序、数据与 Helper 仍在。
- 恢复归档路径后，改变清空选择或改动本地回执一个字节均返回 66。恢复原始回执，按原计划号在新进程续跑。第 4 阶段记为 `SkippedAlreadyCompleted`，第 5 阶段重新核验。归档字节与首次维护一致，最终清空成功，未改变宿主服务。
- 初次隔离脚本测试的模拟 Server 未识别续跑子命令。修正测试替身后 33 项通过。回归副本只保留 PASS 行。

本轮仅验 LinuxSystem 已知失败后的 Mihomo 检查。SMB 仅具备受限续跑实现。其他安装模式、移除真实运行时、无终态回执的中断与断电均未计作通过。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-424-boot.log | `4d996420e0a507256b3b52a65625e0aa506da9278938cbd475c21b538bf30ba1` | [原始输出](evidence/p5-424-boot.txt) |
| p5-424-retain2.log | `a3fd1cbc010139d215016ba7bd7f1235166e645a7b375721e53ba377e2110dbd` | [原始输出](evidence/p5-424-retain2.txt) |
| p5-424-regpass.log | `158501c682d0ba119d812b021e5d4f98aca88cdf5422d855e6db578b95b86e82` | [原始输出](evidence/p5-424-regpass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux424.log | `93a529dc4fb99bbaee2d3e062909817cc71bf05cdca589ffaeb4a8591cd95ee2` |
| p5-424-reg.log | `3dceade134369176fa445b8af979d71132ccfac20c77d3ed98229ab5fd5e32e0` |
| p5-424-retain.log | `323b507d611457c3be1ea21ecc2fbd64016327606402b7ccbd46aa14cebe2c43` |

<a id="win-uninstall-retry-421"></a>
### 第 421 轮 Windows 组件回执续跑及残留复核

P5，生产与回归 `60535373e`。变更涉及 Server 私有命令和卸载引擎，在 Windows 11 Home 验收机部署完整 0.3.0-dev.stateless425 win-x64 包，SHA-256 为 `498489e333aa5b784c8b2617535ee91b6b1717119df76a4f1a36a673436fdf81`。

- WindowsSystem 用 [-ExerciseComponentRetryOnly](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 在无 Mihomo 的安装中制造归档目标同名目录。第 5 阶段失败后安装和授权保留，恢复路径后原计划跨进程接续，通过跳步、核验、组件回执摘要一致及平台清空检查。**首次外部清理检查未通过**。服务、程序和数据已删除，但失败的原子移动留下一个临时回执。核实专用目录、操作号和摘要后手动清除了这个文件，复查通过。未将手动处置计为自动清理通过。
- WindowsUser 通过真实发布包及模拟动作测试一次性授权、计划号、修订、本地回执和受保护文件变化拒绝。首次运行从 PowerShell 7 继承模块路径，Windows PowerShell 找不到内置 Get-FileHash。测试进程改用自己的模块路径后全套通过。没有执行个人版 UAC 卸载。
- 本轮未测 SMB、真实运行时移除、整机断电和切换 Windows 账户。实机输出副本只保留 PASS 行，独立复查和后续人工清理分别记录。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-425-winpass.log | `45597b5a5fa31b1116498e597accca7a951b5efcab18ff0cc103eebf78a3f7c0` | [原始输出](evidence/p5-425-winpass.txt) |
| p5-425-winclean2.log | `160ffbf38602924e81612528a4cfa35528a719cea6c5c727926eb2da40adaf61` | [原始输出](evidence/p5-425-winclean2.txt) |
| p5-425-winpipes2.log | `5938bb6ab1d928ce5787c54fe8ad53ba10fe335220f8205a85bd03d5eff8aafd` | [原始输出](evidence/p5-425-winpipes2.txt) |
| p5-425-receipt.log | `fb1a9c3ef5ae53f6ff67824bb9733ff28a5bab0be8ea78f1fba551d23f39b29d` | [原始输出](evidence/p5-425-receipt.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-win425.log | `f1554fea012a219a409f4e07b2064cb4964c534a5fdce642fa14831a622a80bc` |
| p5-425-winlive.log | `2d7c83b75a7e52c7a0943c6ff2afb03d6b4e295426244a46c202d015af7f1124` |
| p5-425-winpipes1.log | `7215369e229cdfe6278c1edc839e94048435b3560e52aea07e76ec743f8c679b` |
| p5-425-winclean.log | `cf492391e47935efde0c3ec19e6d4a24bfeb677126335961848aa1dd80cb70ee` |
| p5-425-orphan.log | `82395c70f039c93fb5345ee5f9351eebbe6dbdec1ec603df1ff20c5d2962fcec` |
| p5-425-reg.log | `21b6ba4920f74c51cefa68de9365b7cbabdff54ed8aaabe57844c260a920a550` |

<a id="uninstall-staging-422"></a>
### 第 422 轮 组件归档失败后的临时副本清理复验

P5，修复与测试 `ee48a7542`。针对[第 421 轮](#win-uninstall-retry-421)遗留临时回执的问题，Linux 和 Windows 归档写入或原子替换报错时清理本次临时副本。Linux 平台授权记录也处理写入异常。两端测试在恢复归档路径前先检查外部目录，防止最终清理掩盖中间残留。

安装引擎发生变更，使用完整 Server 包 0.3.0-dev.stateless426。linux-x64 SHA-256 为 `40e8aa8b1ab3cfe3af6ca1279d6c79fc1d0b760a039995476c13e41ec766eb76`，win-x64 为 `52fb8c0275b434367a1c924ce854969d5d36e429ddb0b455fb3e24784e72b794`。

| 模式 | 验收结果 |
| --- | --- |
| WindowsSystem | 在原 Windows 11 Home 虚拟机重新运行 `-ExerciseComponentRetryOnly`。故意阻止归档后无临时副本。使用同一计划号重新启动协调器，回执摘要与首次检查相同。清空后独立核对服务、程序、数据与外部目录，不再需要手动清理回执。 |
| LinuxSystem | Ubuntu 私有 systemd 重跑 `--component-uninstall`。复核保留重装、清空、归档失败无临时副本、改变选择与回执均拒绝、同一计划跨进程核验成功。33 项隔离卸载脚本测试通过。 |
| WindowsUser | Windows PowerShell 配合发布包真实进程和模拟卸载动作复核。非提权桌面及 UAC 整机复验仍待进行。 |
| LinuxUser | 组件批次不适用，复核启动器摘要与预览。 |

仅覆盖明确 I/O 失败。进程突然终止、物理断电与存储设备失效仍可能留下临时文件。本轮没有操作真实第三方运行时。Windows 实机和本地专项副本提取 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-426-boot.log | `228066785c37c5eaa36008ca7c525d04178081e851affc29903de8d7ad58bfe3` | [原始输出](evidence/p5-426-boot.txt) |
| p5-426-winpass.log | `0ead889c89f4b4e3619b1e0d7aa77b352462a761f0770e4a48f848bda5527cd4` | [原始输出](evidence/p5-426-winpass.txt) |
| p5-426-winclean.log | `2f7d2815f4c8bf7e22a87aac3d3599acf8778bca9abe0bcc8434c86e0f37dc0f` | [原始输出](evidence/p5-426-winclean.txt) |
| p5-426-retain.log | `e0146e9897029bbaae1356a225a2f48293e25368cee9fd999111e4de8a9c80e5` | [原始输出](evidence/p5-426-retain.txt) |
| p5-426-winpipes1.log | `5938bb6ab1d928ce5787c54fe8ad53ba10fe335220f8205a85bd03d5eff8aafd` | [原始输出](evidence/p5-426-winpipes1.txt) |
| p5-426-regpass.log | `9c4b89ddeaae348476cbf930656ccbf9a3aff7f7290ab1460906a856974207fd` | [原始输出](evidence/p5-426-regpass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux426.log | `44bfea63fe86775971e22be84bbea5c930931ef75ec3289ac599c69c53b54291` |
| build-win426.log | `569b119d99b2a607f4c310eb65c4a6026cc05cb3407a9ec3010ac39edd12a522` |
| p5-426-reg.log | `0b75f9b1579869b85522a8c33f7a6b1eda479365abf99812a63f70f941c35c1d` |
| p5-426-winlive.log | `90355f77477ad5517f80b26105ebebe1fd24f3e7911d94ac59231611ca8ca661` |

<a id="bookmark-uninstall-423"></a>
### 第 423 轮 书签授权进入卸载第 6 阶段

P5。服务端与事务检查 `a84a0cf3e`，平台协调器和引擎 `63de6a97e`，停服交接 `8de758035`，实机脚本 `233423bb0`。本次更改涉及 Core、共享协议、主机生命周期和安装引擎，因此使用完整 Server 包。两种系统版均用一次性普通账号，只有卸载引擎持有系统权限。授权与回执分离，检查结果不包含书签、授权证明或登录材料。

| 安装模式 | 428 版结果 |
| --- | --- |
| LinuxSystem | Ubuntu 私有 systemd 引导、真实 PAM 和服务。拒绝立即清空与卸载证明互用、错误目标和撤销后重放。未授权清空、撤销或书签变动在停服前阻止卸载。保留路径 6 步，重装后读回删除 2 条的原回执。选择 Mihomo、书签、Guardian、程序和平台数据时完成 9 步。外层宿主服务 PID 未变。 |
| LinuxUser | Ubuntu 普通用户独立 HOME 和 XDG，三次 PAM 登录。注销后停服复核失败，独立性核对、书签和程序未执行。重新登录原书签仍在。保留路径 5 步，重装后原回执删除数为 1，随后新建书签并完成 6 步清空。未启用 Guardian。 |
| WindowsSystem | Windows 11 Home 隔离虚拟机。两次拒绝错误授权与未授权清空，服务 PID 未变。保留路径 6 步，重装读回原回执和空集合。选择 Mihomo 和平台清空时 9 步完成。核对服务、程序、数据、外部回执、测试账号及配置目录、两版暂存目录已清理。 |
| WindowsUser | 本地 428 版 .NET 测试主机验证同用户同会话退出信号、停服超时拒绝封存。另有 427 版真实协调器配合模拟操作的回归。未执行个人版 UAC 安装和整机书签卸载。 |

**异常与复验**。427 版 WindowsSystem 在 `ReverifyPlanRevision` 失败。停服后只读检查显示授权仍待用且未到期，唯一合成书签仍在。核对账号、授权主体、标题、网址和数量后单独清除此测试行，再走普通卸载清空。此次清理不计为功能通过。428 版将交接从 `ApplicationStopped` 回调移至托管服务 `StoppedAsync`，在服务停止通知前提交。LinuxUser 的 u1 因测试变量覆盖请求函数、u2 因重启后控制套接字尚未就绪中断。更名并等待套接字健康后以 u3 全程通过为准。未安装实际 Mihomo 进程，组件阶段只覆盖空状态批次。图形端未增加卸载专用书签授权界面。未覆盖其他业务目标、异常断电和带业务授权的续跑。

两种 RID 最终验收包版本为 `0.3.0-dev.stateless428`。linux-x64 SHA-256 为 `9ac9099a38bc01162c9552d3d1e038d8eb7487236b6121fdc8dcfd9e6c70c62b`，win-x64 为 `1e0215c1fd28d7ffbd60466cbd33c5c86aa54767027900f274776e0e4a7a1771`。复现步骤见[部署说明](../../deployment/README.md#bookmark-uninstall)。winpass 和 regpass 只截取原始 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-428-boot.log | `53234da0323d44725355b942ace56f069e8dc0b30b339b754011728396fd0105` | [原始输出](evidence/p5-428-boot.txt) |
| p5-428-u3.log | `82a4195ed2beeef413b59959cc4bf5525343f149985080b8fe56459a1bfdaab5` | [原始输出](evidence/p5-428-u3.txt) |
| p5-428-winpass.log | `e0f53e3d70a2113ea91a596588ce408beac683ba8c1f25bfe50a94fd110c3e5b` | [原始输出](evidence/p5-428-winpass.txt) |
| p5-428-winclean2.log | `5f2826bae92574397bf75e3f1dd1a13d27c44088d22642b021ce617c6d72e8bb` | [原始输出](evidence/p5-428-winclean2.txt) |
| p5-427-winclean3.log | `a5a6748a11ecdc09b32652a4035c8aad694432cd6a64625013bf89a000e62b3f` | [原始输出](evidence/p5-427-winclean3.txt) |
| p5-428-regpass.log | `098664cedd98b6c1f1bb9dbf0b58452b0a4cc43385208b467d0accfb4648039a` | [原始输出](evidence/p5-428-regpass.txt) |
| p5-427-winpipes1.log | `5938bb6ab1d928ce5787c54fe8ad53ba10fe335220f8205a85bd03d5eff8aafd` | [原始输出](evidence/p5-427-winpipes1.txt) |
| p5-427-retain.log | `87ed1c788be44a57fadb28b3362f21d294177a9460493b454a9966498c7c8fb3` | [原始输出](evidence/p5-427-retain.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux427.log | `29434ef63d9063f3a4bad8a9ac6ddafbe414fcb8d998973c36fffdd387e6780e` |
| build-win427.log | `2106356d469571490acfa8b7a77592c529d41cc07848e87ef3cff28058b3217f` |
| build-linux428.log | `3105d222875355e5c820796c77e00c0b38a626fbd5651aa68e25da9b66224ca9` |
| build-win428.log | `5029148c8d917b00b1c7d93ec5051cde4c3a236b4157fdc845fd4ed8046523ee` |
| p5-427-winboot.log | `c33749c4ea8ff93456ef927b7c118409c87db6e8a81d4c2d0deca5022f103d79` |
| p5-427-state.log | `b727eaf6797ab1a98cabc81b1b9fc16d3ef143382476e8c0bdf571d389413643` |
| p5-427-teardown2.log | `71bc33d3c082b2f84d4b68cefb2b6a2a14c6013ead634a6840fc3c2ce1f97f50` |
| p5-427-user.log | `3f2ec92a7886a526a34f2d4b1fb6b5f3f028162407104e6e5fbecd2acd00d83d` |
| p5-428-u1.log | `a0ebcd588ff1dff01a0d0fc052a7ecec3a315c02c4b97fceda1a1780eb4dec2a` |
| p5-428-u2.log | `1301d12f786ea5196d8b99418f10c8605a220919611f004a5e6bcc2275780de2` |

<a id="bookmark-desktop-424"></a>
### 第 424 轮 桌面浏览器卸载授权

P5，`4e7a9ddda`。Browser 1.0.8 使用独立的卸载评审、授权和撤销。授权窗口默认不显示一次性码。关闭时按当前连接尝试撤销，失联提示只提供书签计划号。部署脚本仍需操作者在本机调用。

- WindowPreviews 的 `--browser-capability-only` 使用模拟 HTTP 核对三个请求的路径和方法、观察端拒绝、非法授权标识拒绝及连接替换。
- ApplicationLayout 的 `--browser-only` 检查数量确认、取消、授权不匹配、失联、关闭与隐藏。第一次实际挂载时发现未传入语言上下文。修复后分别渲染中文、英文、日文和明暗主题，500×468 窗口中分行显示系统参数，320×200 下检查撤销按钮可用。另有 24 组浏览器主视图布局通过。
- Server 的 `--p5-uninstall-only` 核对共用授权标识格式后的回归。下面三个仓库文件摘录成功输出。没有将桌面端与远程安装包联机，四种模式均未增加实机计数。系统版与 Linux 个人版的命令行记录见[第 423 轮](#bookmark-uninstall-423)。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-429-cap-pass.log | `5b22c1d81f5c5327ad4ca2ba6ea9d4769d19aecf1fe2026e48b2e3724cf36586` | [原始输出](evidence/p5-429-cap-pass.txt) |
| p5-429-layout-pass.log | `bbc91183b8f91fa5a3d705e98b6843d2c876b660781cefa4ce245617723ec186` | [原始输出](evidence/p5-429-layout-pass.txt) |
| p5-429-server-pass.log | `f565d917e723a8b670f6ac6af300e5609d3207c80689277b33e208d8c6903011` | [原始输出](evidence/p5-429-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-429-cap.log | `0a561951443d6f5ca9c3ca947d592746a0efe1c91cbaf0cca9b141a4196e9126` |
| p5-429d-layout.log | `a341fdd3e8c89760a5ff8f3e43e1e8e7bcf9bf39e820ce78cff0f7eba9524879` |
| p5-429.log | `18205a27315d3a2025bb59c6fdc2729ef4b45bc3fe56a5551dd4b392a5aa50bc` |
| p5-429b-layout.log | `8095a705107c98623a303f85d8f7011106c1dd26ac0006d9d07867bea8b23831` |

<a id="proxy-uninstall-425"></a>
### 第 425 轮 系统版卸载时逐条删除代理档案与订阅

P5。生产代码 `2df10a109`，验收入口 `7e53977cb`。共享协议、Core 停服交接和平台引擎均变更，使用完整 Server 安装。431 版 Linux x64 包 SHA-256 为 `eb786c9b57aecc8fe06146fcff7e45796383582f915d2429efb1c21249d2cd73`，Windows x64 为 `0f6db54a1bba0a3bda29f1aacc45de07d550f01ae6725afecc246b63acdfdd3e`。复跑步骤见[部署说明](../../deployment/README.md#随卸载删除指定代理记录)。

| 模式 | 操作与结果 |
| --- | --- |
| LinuxSystem | Ubuntu 私有 systemd 引导、真实 PAM。拒绝立即删除证明混用、撤销重放、遗漏任一类和重复选择，拒绝前后进程不变。保留数据完成 8 步，审计按计划各有 started 和 succeeded。重装读回书签、档案和订阅三份回执，重新授权并选择 Mihomo 清理和平台清空后完成 11 步。宿主 Nginx、Squid、Docker PID 未变。 |
| WindowsSystem | 隔离 Windows 11 Home 虚拟机、真实普通账号登录。错误授权、无授权清空和遗漏订阅均在停服前拒绝。8 步保留卸载核对顺序和审计，重装后核对三份回执，11 步清空卸载成功。临时账号、配置目录、服务、安装树、数据和上传包已清除。 |
| LinuxUser | 真实用户安装，三次登录均拒绝五个代理卸载接口。注销后中止，重新授权后完成 5 步保留卸载和重装，读回书签回执，再完成 6 步清空。 |
| WindowsUser | 本轮仅有本地发布包与模拟操作、个人版停止信号测试。未执行桌面 UAC 安装、卸载和故障复验。 |

两系统版均使用 HTTP 创建停用档案，直接在空白测试库插入一条合成失联订阅，未下载或解密。通过生产接口评审和授权。清空路径所选 Mihomo 没有运行负载。未覆盖真实订阅下载、活动代理清理或客户端交互。430 版在 Linux 保留路径完整预检后返回 66，同一数据库文件触发通用路径冲突。431 版只对已核实的不同记录放行，专项测试另核对普通路径冲突、审计文件替换、乱序和后续启用时已提交项保留。430 的 33 项 Linux 保护回归与 431 的 Windows 发布包检查分别记录。

winpass、regpass 和 proxypass 仅摘录相应本地日志的 PASS 行。失败和构建日志仅记摘要。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-431-boot.log | `5e2878c438d0dbfa4c86371700107ab0d4ecc7481b8fc7792fb6f1c044f4c0a7` | [原始输出](evidence/p5-431-boot.txt) |
| p5-431-u2.log | `76f5dd3918c0bf03d2d8f41578df86e264c12a53cfbd34bbeb1e001f15893e04` | [原始输出](evidence/p5-431-u2.txt) |
| p5-431-winpass.log | `84fb141f7cb567aad87b5ada57d6c371bd8a4a78f610709105a1ff0ef17dc0ff` | [原始输出](evidence/p5-431-winpass.txt) |
| p5-431-winclean.log | `42148102da35139c5698f40b3dc385644c842401809c9e6deb16689d88ea4ea5` | [原始输出](evidence/p5-431-winclean.txt) |
| p5-431-regpass.log | `5fb213530408182f417ffdfe7ef9d58263e9f5fc8a3358e6cddc6ec8287e6b32` | [原始输出](evidence/p5-431-regpass.txt) |
| p5-431-proxypass.log | `9c4480c7bd22cee1c683c6f4dc1061107c0a479713c7e02534eb13005ebbbccb` | [原始输出](evidence/p5-431-proxypass.txt) |
| p5-431-winpipes1.log | `5938bb6ab1d928ce5787c54fe8ad53ba10fe335220f8205a85bd03d5eff8aafd` | [原始输出](evidence/p5-431-winpipes1.txt) |
| p5-430-retain.log | `4f14b67b0bf739d54b5ceb3d007b5019a88b9aff308044c26b9050f7c87978dc` | [原始输出](evidence/p5-430-retain.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux431.log | `88eea0d001bf7947707917fe5efc2c4fc4d0d7aa065d644a032aac073238825c` |
| build-win431.log | `87b1078f03f147765287f4db20004e9acdd0eecb72e519ae428bf49e5e69599b` |
| p5-431-winboot.log | `b5c977f2c80ed283d4ec478b9571a74a73d6a4ba579c7766d5ca5eed2a2d3939` |
| p5-431-reg.log | `c770ec6039b6c3b257552486df8b18dd402e60a3eb5a1d9690d39293b68e7014` |
| p5-431b.log | `9c4480c7bd22cee1c683c6f4dc1061107c0a479713c7e02534eb13005ebbbccb` |
| p5-430-boot.log | `3834fca6c560917cb53fbcfd7216ff5ae61b98dbf452410181111023b6fe6256` |
| p5-430-boot2.log | `7f0e694b2fd1f259eaca0893045dc38b74edeefe7f7b401766a742a15b09850b` |

<a id="proxy-desktop-426"></a>
### 第 426 轮 桌面代理管理器组合授权

P5。提交 `b809d8a0b`，代理管理器 1.0.1。运行 `dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests -c Release --no-restore -p:RunAnalyzers=false -p:UseSharedCompilation=false -p:BuildInParallel=false -- --proxy-only`。下表摘录组合卸载和 Proxy SDK 检查行。该轮未运行编译器分析器。

- Avalonia 无界面测试覆盖中文、英文、日文的明暗主题。初始不预选，17 项禁止提交，退回 16 项后按勾选顺序显示序号并提交。取消或失去权限不申请授权。授权响应错配时整组不展示，已签发项尝试逐条撤销。正常显示需先手动展开，离开视图后授权码清空，两条记录仍保留。
- 通过实际 RemoteProxyRepository 配合模拟 HTTP 响应核对两种评审路径、原评审与确认 ID、两个撤销请求。能力层拒绝只读身份调用五个新增接口。初次测试遇到过期的嵌入资源和权限收回后失联列表为空，重建资源并在恢复权限后重新查询，复测通过。
- 窗口测试与[第 425 轮](#proxy-uninstall-425)的系统版主机安装验收分别执行。尚未把桌面弹窗取得的授权码交给实机卸载引擎。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-432-desktop.log | `697ed0501766b4ad1f51af59f4bdd2f94cb2e557d9f3a6a40018762d4fc79539` | [原始输出](evidence/p5-432-desktop.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-432e.log | `8c38db85292e26c51b1e4c937e9a0328cf4f6f03c16b93b32bc810e9f13f4d39` |

<a id="proxy-desktop-windows-427"></a>
### 第 427 轮 Windows 系统版桌面代理授权交接

P5，`2fe9b5082`。补齐[第 426 轮](#proxy-desktop-426)桌面授权交接中的停用档案场景。隔离 Windows 11 Home 主机运行自包含的 win-x64 桌面测试包和[第 425 轮](#proxy-uninstall-425)的 431 版系统安装包。要核对真实安装、停服与清空，按[部署说明](../../deployment/README.md#随卸载删除指定代理记录)的 `-ExerciseProxyDesktopOnly` 进行完整安装。Server 包 SHA-256 为 `0f6db54a1bba0a3bda29f1aacc45de07d550f01ae6725afecc246b63acdfdd3e`，本轮桌面压缩包为 `d7596627f01909daaeb2739fe4ffa733aa6805cf7c8ca752d50bc4fc6c36fe1d`，验收脚本为 `9bb29c86423eabc111e8bb0691057ba5842b60e4a0c0dc2c38e3f869f6cd2563`。

1. 真实 Windows 临时账号通过回环地址登录，桌面 SDK 在空白主机上创建两个停用档案。无界面 Avalonia 选择窗口反向勾选，测试回调按记录 ID 和顺序自动确认。先检查授权码控件为空，再展开并将控件值通过重定向管道传给本机卸载脚本。
2. 保留数据时完成 7 步，逐项核对两个 `ProcessExplicitBusinessData` 目标及顺序。重装后重新登录，SDK 确认档案列表为空，两个计划号、档案 ID 和修订都与回执相符。再创建两个档案，重新授权，选择 Mihomo 与清空平台数据，完成 10 步。
3. 已清理账号、配置目录、测试服务、程序、平台数据和暂存包。winpass 只保留 winboot 的 PASS 行。未做人工点击、Windows 个人版 UAC 或真实订阅内容测试。本轮使用测试权限提供器授予 SDK 权限，主机端执行生产登录与控制权限校验。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-433-winpass.log | `3307b90565b8ee1d8235b27225c0806eada0fc2f71064df7360a1d586e46629e` | [原始输出](evidence/p5-433-winpass.txt) |
| p5-433-winclean.log | `c80aef561443baf3388387b159104fd7fc0f08743e0748c700d6c019ac2ac0c4` | [原始输出](evidence/p5-433-winclean.txt) |
| p5-433-start.log | `62b5379850ae737b668fc6429a1bef3538d609c26d1c9dc29b4bbec4c8f3092f` | [原始输出](evidence/p5-433-start.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-433-winboot.log | `06458898860f63413988a18c24470fd1b284270bcc12f5ce65c17a9de16cc84c` |
| p5-433-publish.log | `096448579baf440c48cd57fdfc6c9a0618b5b219657e8322202e98db815971d8` |
| p5-433-copy.log | `8d0e2177d06cc31d64e8b2ac802f703e03d3ff4e07a13d2789a15f2463e9061c` |

<a id="tunnel-transaction-428"></a>
### 第 428 轮 隧道移除事务与数据库结构保护

P5，`b7f62766c`、`d148a5f7a`。本地 Windows 上执行 `Tests/Server/RelaxKonOS.Server.Tests` 的 `--frpc-lifecycle-only` 和 `--p5-uninstall-only`。本轮使用 Release 构建，跳过编译器分析器。tunnel 只摘录五条移除相关的 PASS 行。

- 外层事务撤销后，原定义恢复，审计和回执没有残留。会话切换、目标归属或摘要不符均阻止执行。
- 拒绝同名替换的解绑触发器、附加审计触发器和外来级联。另用唯一索引制造审计插入冲突，复核档案、加密令牌仍在且无删除回执。新评审通过后正常提交。
- 同构建复跑书签和代理授权、协调器、Windows 个人版测试主机退出信号。这里的隧道停止锁使用测试替身，未在整机卸载时执行隧道删除。尚需生产停服复核、专用授权和安装引擎接入。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-435-tunnel.log | `a3ccc9f9ee74d8e59ee8d05dc2fc7795df351cb7b6fcf505d84baa44d863b10e` | [原始输出](evidence/p5-435-tunnel.txt) |
| p5-435-reg.log | `47ead3e91ac7ff9b214b8b27ab641bb96e87b84e09ec4a4ee19040d774e635ce` | [原始输出](evidence/p5-435-reg.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-434b.log | `aed08c6206fb6473eb173214068510cf6c3186d8a21154138620e414a5258ea9` |
| p5-435b.log | `a48812c84b8c42e3bb0f6514b354917a8f870f7ec2fa5fe0b50f7707e8673670` |

<a id="tunnel-uninstall-429"></a>
### 第 429 轮 隧道定义与空档案的卸载交接

P5。生产代码 `63a6080b1`，实机脚本 `3ec49584c`。本次修改 Core 停服交接、隧道接口、共享协议及两个安装引擎，因此完整部署 Server。436 版 Linux x64 包 SHA-256 为 `6390a91e310ae55afee071e9d819af1eea52dd8a3c5cf108be16427c1f18fe12`，Windows x64 为 `62388f906cb895732a81253f61e18707153dbe4119390f8ccc084a22eecfcbf8`。复跑见[卸载说明](../../deployment/README.md#随卸载删除指定隧道记录)。

| 模式 | 已核实 | 边界 |
| --- | --- | --- |
| LinuxSystem | Ubuntu 私有 systemd 环境，真实 PAM 与 Helper。通过 HTTP 创建两个未应用定义和带测试令牌的档案。拒绝授权用途混用、撤销重放、非空档案、重复选择、漏选和错误清空。和书签、代理档案、合成失联订阅共同完成 10 步保留卸载。重装后通过两个定义回执及原令牌摘要断言，再为独立空档案授权，12 步清空通过。宿主三个服务 PID 不变。 | 日志过滤器省略含 token 字样的 Linux 回执提示，第二次签发必须先通过 [tunnel_approvals](../../Tests/Deployment/linux_system_authenticated.py) 的回执和摘要断言。未运行或移除外部 frpc。 |
| WindowsSystem | Windows 11 Home 虚拟机，真实临时账号、SCM 和 Helper。先移除书签和一个定义，7 步保留卸载。重装后查回定义收据与原令牌，单独授权空档案和书签，10 步清空通过。临时账号、配置、服务、程序、数据和暂存目录已清理。 | 两次均在停服前拒绝遗漏隧道的清空。未测试第三方服务或整机断电。 |
| LinuxUser | 三次登录均拒绝三个新增隧道接口和五个代理接口，书签注销保护、5 步保留卸载、重装与 6 步清空通过。 | 个人版无隧道删除入口。 |
| WindowsUser | 仅本地停止信号和模拟引擎流程。 | 未执行本版 UAC 整机复验。 |

另通过 33 项 Linux 卸载保护回归、发布版 Windows 清空检查、128 种组合和 FRPC 生命周期测试。停止证据缺失、同档案两定义共用一次停止检查、授权后令牌变更由本地替身测试覆盖。winpass、regpass 仅保留原始日志的 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-436-boot.log | `0baac2dc59535de49e9445f8fab813ea5151764e7a4393cb966660e84bb41555` | [原始输出](evidence/p5-436-boot.txt) |
| p5-436-user.log | `5377f55bf7e939f0df34670a4a34ab390e98400b4cd373be1b7ea79d86d36f72` | [原始输出](evidence/p5-436-user.txt) |
| p5-436-winpass.log | `94ac0ea16985b5e58f51567aa6c47cf8b80979e2f7613f49456420337db9a127` | [原始输出](evidence/p5-436-winpass.txt) |
| p5-436-winclean.log | `b4a3a5f5945b904ca7fa08e9d7fd3b8cec9f6cae07596c4f2384a658f1e0e8af` | [原始输出](evidence/p5-436-winclean.txt) |
| p5-436-retain.log | `a0af0deda760802ffff9252d6436ea96091538f8ce3e3b33bc841a1bd5fdd62d` | [原始输出](evidence/p5-436-retain.txt) |
| p5-436-winpipes1.log | `5938bb6ab1d928ce5787c54fe8ad53ba10fe335220f8205a85bd03d5eff8aafd` | [原始输出](evidence/p5-436-winpipes1.txt) |
| p5-436-regpass.log | `d50ea789f6d674dfffe4b64deffd6768e11d7a8c9c902106ae0dd3a985936c93` | [原始输出](evidence/p5-436-regpass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux436.log | `ec0ee2e7e1045cc8287ef7e12731663905411cdf2ee6468579d7e13434703256` |
| build-win436.log | `be959c01ffadcf099832645aa3936d169ca9ff9aa86cf287d085977576124650` |
| p5-436a.log | `2adc1b0e52dc04e3e356d2e0b9f4448a86ea3c0e9a76922a31cb03f1f3170c93` |
| p5-436b.log | `05f56f4dfe0902e81a52af3242813c36415076c3da48b5d7ab1ee5855279d6c8` |
| p5-436-winboot.log | `fc3a6c9da76bfd3e04d6bf5061324673179f358f4c89e5d5f9ad1a6ef5d3a152` |
| p5-436-reg.log | `f7cc770e31239ef33aaf27f63729771811354e4ff7592457dbdeeb47b6929b5f` |

<a id="tunnel-desktop-430"></a>

### 第 430 轮 桌面隧道授权与 Windows 本机卸载

P5。隧道管理器 1.1.2 和 SDK `3100e3731`，验收程序 `195ee1712`。使用[桌面交接流程](../../deployment/README.md#随卸载删除指定隧道记录)和 `-ExerciseTunnelDesktopOnly`。验证整机移除及重装，复用第 429 轮的 436 版 Windows Server，包 SHA-256 为 `62388f906cb895732a81253f61e18707153dbe4119390f8ccc084a22eecfcbf8`。439 桌面验收包为 `29eb095474afde3b39348a78f63f16578805ec3c4a425c93c12c17d33adab3f7`，验收脚本为 `e3553b444c50e81e9bf5d5631808b1acac61fc40c681f39d06f5f9629512ef24`。

- WindowsSystem，Windows 11 Home 虚拟机。真实临时用户登录，桌面 SDK 创建两份档案并各写入随机令牌，列表仅显示是否配置，修订均为 2。Avalonia 无界面窗口反向勾选，按预期标识自动确认，显示后从控件读取整串授权码，经专用管道传给原卸载脚本。7 步保留卸载后重装，核对两份回执的操作号、类别、档案标识、修订及空列表。再创建两个档案，10 步清空通过。临时账号、配置、服务、平台文件和暂存均已清理。
- 初次 438 测试使用带空格的非法档案名，未完成签发。只读核对档案、定义和令牌均为零，执行原卸载器清理。439 版改用合法名称，未放宽生产校验。
- 同一客户端包本地验证取消、失效修订、签发中断、拒绝只读权限、按序签发及关闭撤销。共享选择和授权码控件用代理专项复核三语及明暗主题。winpass、proxypass 为原始日志中相应 PASS 行。
- 真实卸载不覆盖人工桌面点击、应用权限授予过程、已连接隧道停止或第三方软件移除。WindowsUser、LinuxSystem、LinuxUser 本轮均未实测桌面交接。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-439-winpass.log | `b1ad9bf739a05d354fc12056b7409d3c2f4a300cd4ee67136554b74448dbe272` | [原始输出](evidence/p5-439-winpass.txt) |
| p5-439-winclean.log | `a3eb9f4172ebddd4316a1e62be347e940fb6bc2ee79f52825fb40d1f6e7c47da` | [原始输出](evidence/p5-439-winclean.txt) |
| p5-439-tunnels-scope.log | `61d47948822e6c34223ae39b273e8e936f5cabad25530235b1d801e76c5ad7ef` | [原始输出](evidence/p5-439-tunnels-scope.txt) |
| p5-439-proxypass.log | `530377e8cae9f328c029e94d28710e4d8ae7afa73f5c8ba57aa468226e495c2e` | [原始输出](evidence/p5-439-proxypass.txt) |
| p5-439-start.log | `62b5379850ae737b668fc6429a1bef3538d609c26d1c9dc29b4bbec4c8f3092f` | [原始输出](evidence/p5-439-start.txt) |
| p5-438-winclean.log | `25858a1405903c618e4d9a82c2fb601a99da44b6f64c792561bea05f5e275532` | [原始输出](evidence/p5-438-winclean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-439-winboot.log | `f1e9c711bcf248b08df4a25f2c5b3dfaa537f54e3f4df43510df670afc30ecc7` |
| p5-439-proxy.log | `343c0ebf806b14155e23107d2254c46eab5c710b45436478f48d04ad5e39eae5` |
| p5-439-publish.log | `9ce50bc8e06ae191d74f29038368c6de4b7b418840f130baafba54082189fd57` |
| p5-438-winboot.log | `610d7852ea2351adeb56ba94a8906d556d4a593c35e2eab1143cda90fef3dad9` |
| p5-438-restore.log | `ddb6cf505ae341c15673b5e82913322c6442ad2880b3b62932e0a18021a7317a` |

<a id="nginx-removal-431"></a>

### 第 431 轮 显式移除受管 Nginx 与站点保留

P5、MR-05。清空预检 `1dbd5c4dc`，组件移除 `9cce1dc40`，[复跑步骤](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)和验收工具 `5af6c1c9a`。Core 离线清空检查和 Windows Helper 均已变更，需更新整套宿主。440 版 Windows x64 Server 包 SHA-256 为 `7cd80ed1434a7b1f0d07a9e2476d3968b34a4f2c7581036c6bd35033a3ee4780`，Linux x64 为 `b566a2895900403b7cccf73e1870d53b8d514136b5f9a98e315b28823d01b271`。LinuxSystem 的 archive 是含测试脚本的传输包摘要。

| 安装模式 | 结果与范围 |
| --- | --- |
| WindowsSystem | Windows 11 Home 虚拟机，临时管理员，真实安装服务及 Helper。上传固定 Nginx 1.30.6 归档，检查安装操作和二进制摘要。保留和显式移除两种组件选择下，合并清空都在停服前拒绝。默认卸载和重装保留程序、配置及测试站点。显式选择 nginx 后程序消失，内外回执一致，配置摘要和站点内容不变。再次重装仍拒绝清空。将保留目录转交独立测试目录后清空成功，复读站点后清理。测试身份、服务、程序、平台数据和暂存均已清理。 |
| LinuxSystem | Ubuntu 私有 systemd 环境。在预建空目录写入模拟站点文件，无归属标记，清空被阻止，三个服务进程和文件不变。移出夹具后复验书签、代理和隧道 10 步保留、重装、12 步清空。宿主 Nginx、Squid 和 Docker 进程不变。 |
| LinuxUser | 隔离 XDG 目录，模拟文件阻止清空，Core PID 不变。复验注销拒绝、书签 5 步保留、重装回执和 6 步清空。 |
| WindowsUser | 本轮仅本地停止信号与共用预检测试，待 UAC 实机复验。 |

Windows 未启动 Nginx 监听，未覆盖运行中服务移除、断电或第三方其他版本。Linux 未卸载 APT 软件包，标记更换仅在本地夹具核验。离线 CLI 另验缺失标记、路径异常、Windows 安装暂存和目录修订。winpass、nginxpass、purgepass 为原始记录中通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-440-winpass.log | `7c68162a45505e7200e19e21b4327bda97cb8a3f3aafea179c3b9cee219aa83b` | [原始输出](evidence/p5-440-winpass.txt) |
| p5-440-winclean.log | `e535ca7279ddc5c433b92c143a2c5cf3d4bcd3a7e9fe3a5615b8c98fb22e3e10` | [原始输出](evidence/p5-440-winclean.txt) |
| p5-440-boot.log | `3ee53bb487a94b9bef53b5acde366e3138601be5becab84832eb46eba11c84d8` | [原始输出](evidence/p5-440-boot.txt) |
| p5-440-user.log | `9f2ed6d9a7053d0a82a7829f89b5dab3b2655851320747e3379a767f38fd423d` | [原始输出](evidence/p5-440-user.txt) |
| p5-440-start.log | `935164e0648a4718595e36edab5742a6291c011010de3c29c61afadb2bae115b` | [原始输出](evidence/p5-440-start.txt) |
| p5-440-nginxpass.log | `7523da2d5f56a001790bec1c422613f5fd808f3aa6c67920d7dcca96265789ae` | [原始输出](evidence/p5-440-nginxpass.txt) |
| p5-440-purgepass.log | `474372a6d74aebf7e11e26ce9266d21404e48ce77105cd65a9621a7f70c582fe` | [原始输出](evidence/p5-440-purgepass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-440-winboot.log | `701eb1d1b827ecc86baa3010367555c6c44ea40b4a09729fc59aeb22ddb79b0b` |
| p5-440-nginx.log | `d927baf8457d3b78998c94688d918aba83852384ce6bbfe9bce3fbab372656d5` |
| p5-440-purge.log | `c5b6029ba05a79c3ffa9b4ab2ca6dc37946cb758c119c231c0ae2721dd4b5563` |
| build-win440.log | `dcab9eaf0a2b051d6d2b04dac330251e201b9049ac6112155044130c68be2e65` |
| build-linux440.log | `c72a70f0beba5e2808deb33b8b6906193dc32fd206dda5f5fdcee5cacd1baa77` |

<a id="program-retry-432"></a>

### 第 432 轮 首项程序删除前拒绝与原计划续跑

P5。Linux 系统版 `e43d8d843`，Windows 两种模式 `91a7d9dea`。卸载协调器与安装引擎协议同时调整，整包部署。Linux x64 441 版 SHA-256 为 `d31157bf3a12a0d387c38a69405b1ea40d44311880756ab8aa05dba890029419`，Windows x64 442 版为 `35d3514bd922e311a8cef97c920f49944631eb33b899a9d24db6d3caca823cd9`。

| 安装模式 | 证据 |
| --- | --- |
| LinuxSystem | [系统引导](../../Tests/Deployment/linux_system_guardian_boot.sh)传入 `--component-uninstall`。Ubuntu 隔离 systemd 中先复验归档错误修复。新安装中核验 Mihomo 检查回执后，测试工具在 Helper 停止时更换空证书目录。授权前拒绝移除 Guardian，Core 与 Guardian 程序仍在。恢复原目录后拒绝改变选择，再以原计划完成 8 步清空，组件回执逐字节一致。另通过 34 项隔离脚本测试。 |
| WindowsSystem | Windows 11 Home，[系统版脚本](../../deployment/README.md#windows-组件回执续跑)使用 `-ExerciseComponentRetryOnly`。首次归档失败，续跑时用脚本断点替换空证书目录，拒绝首项程序删除。相同计划获新授权，恢复目录后再次续跑，原批次跳过、核验重新执行，清空完成。临时文件、服务、程序和数据均已清理。 |
| WindowsUser | 发布包和 Windows PowerShell 的模拟动作测试。无组件时首项删除前阻断和恢复、批准后异常无授权、组件回执和 DPAPI 授权篡改拒绝。未做本轮 UAC 整机复验。 |
| LinuxUser | 本轮未覆盖。 |

仅验证尚未批准任何程序删除的明确拒绝。不包含真实组件变更后的重放、业务记录交接、已删除部分程序或数据、断电和快照回退。winpass、resumepass 只收录通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-441-boot.log | `c7f207fe7a06450d5545cce3bc363edb340c3c634015c493673e1a4d994376bf` | [原始输出](evidence/p5-441-boot.txt) |
| p5-441-retain.log | `6542a7042e6688e19e649cda8b416d38ddc4ab5098eb0a75d94388e7bc323fcf` | [原始输出](evidence/p5-441-retain.txt) |
| p5-441-resumepass.log | `4d907be2ad078bc7fd0e18d03c0f130792a7a3bcddc8232c4dfde670dd3a6b9c` | [原始输出](evidence/p5-441-resumepass.txt) |
| p5-442-winpass.log | `d5a6ed6877da4f775caf5ff07f78eeb9f0701735625b662ad8bb11ae53c038b9` | [原始输出](evidence/p5-442-winpass.txt) |
| p5-442-winpipes.log | `328bdae270c4da56f2b23c0ee722fd0bbe8a2feceaaf6dee2b229c43d5bee2da` | [原始输出](evidence/p5-442-winpipes.txt) |
| p5-442-winclean.log | `c489301ce433ec7ed552bf412b2a25cf7a14a118907272197f73627496e4ce06` | [原始输出](evidence/p5-442-winclean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-441-resume.log | `7af9e50b825941cb8f75e00082d8fd48817485ab22630ac28c15c06d39a643d2` |
| p5-442-winboot.log | `ea28d7d40280e8f85bafe149d1b224375c08ec5bddc79406db5a6986454bcfa6` |
| build-linux441.log | `df4849eb3ae25f11e387c4cbe0064a635ea7d32ace7973086b94bef2ea52d918` |
| build-win442.log | `0fd976ddca97d1a39fcc0050ca3b243f3daac56f5f51681277587dff84492ca5` |

<a id="user-retry-433"></a>

### 第 433 轮 Linux 个人版首项程序删除前拒绝与续跑

P5。代码 `758006eae`，Linux x64 443 版 SHA-256 为 `421d01132807cba3727d2569a3f1a1f428c95d673b71d9b8fd0660b231bfcf08`。协调器与启动器均有修改，使用完整发行包。在 Ubuntu 普通用户下用[验收脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)分别传入 `false --program-retry`、`true --program-retry`，两次使用独立的临时 HOME 与 XDG 目录。

| 模式 | 实测结果 |
| --- | --- |
| LinuxUser 未启用 Guardian | 停服后在批准删除平台程序前写入测试站点，首项拒绝，程序仍在且私有回执与失败输出一致。站点阻止重试，移走后同计划同修订完成 5 步。 |
| LinuxUser 启用 Guardian | 首项变为 Guardian，拒绝时两套程序仍在。重试未消费被站点阻止的回执，移走站点后同计划完成 6 步，两套程序与状态目录均已移除。 |
| 隔离测试 | 普通用户 10 项脚本检查包含错误计划号、过宽权限、符号链接、硬链接、重复字段、错误边界和超限回执。宿主 Nginx、Squid、Docker 的 PID 未变。另跑服务端 P5 与组件清理专项，下列摘录仅保留 PASS 行。 |

本轮无断电，不覆盖已经批准的删除中断。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-443-user.log | `b341350c7a05b942feeaecb6e3af6d22761066c672c0aa637ae7ac8d889ab76f` | [原始输出](evidence/p5-443-user.txt) |
| p5-443-scope.log | `09b862c495f660e51df5fa4bd4d31410b60e07b1c0c84dea8107fb4c553fe691` | [原始输出](evidence/p5-443-scope.txt) |
| p5-443-resumepass.log | `d736b564efc0c06ed8fd1e8681fc7f20999e6271156ac1a037955467f2dede20` | [原始输出](evidence/p5-443-resumepass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-443-resume.log | `3d873938b424fcc27fe93557a44e649d612ad1f8ef80461ae4b2cba68ddb3e0a` |
| build-linux443.log | `8529e1d9bc57c712d2a5c9590c30893a39d464c75ab6353f7bc034055246abd2` |

<a id="running-nginx-434"></a>

### 第 434 轮 Windows 系统版运行中的 Nginx 独立性与显式移除

P5。[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) `f222a7ebf`，参数 `-Mode windowsSystem -ExerciseRunningNginxOnly -ConfirmMachineChanges`，指定已解压的 442 版完整发行包。复用[第 432 轮](#program-retry-432)同一 Windows 包，在空白 Windows 11 Home 虚拟机上实测平台程序卸载和重装。444 是本次暂存编号。测试脚本直接写入回环配置，经受权生命周期 API 启动真实 Nginx 1.30.6。

| WindowsSystem 操作 | 结果 |
| --- | --- |
| 默认保留 | 卸载前、平台程序已移除时和重装后，SCM 独立组件服务保持自动启动，服务 PID 与 Nginx 主进程 PID 未变，回环端口返回 200 与相同测试内容。三次采样未测试连续请求或整机重启。 |
| 显式移除 | 核对组件内外回执、服务不存在、监听关闭、进程退出、程序已移除且配置摘要与站点内容未变。再次安装后保留目录仍阻止清空。转移测试目录后清空平台并复核副本。 |
| 测试清理 | 已移除临时账号和配置文件。独立组件宿主缓存仍在，核对没有其他服务、初始目录不存在、390 个文件与本次包相符后由验收工具单独清理。下列第一份输出仅收录 PASS 行。 |

不覆盖 Linux 包管理器、Windows 个人版和中途断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-444-winpass.log | `9cba970eaf3186d0fb39c6eabd53a7616d0b1370eabc26f3a5f66ce09f7320cd` | [原始输出](evidence/p5-444-winpass.txt) |
| p5-444-winclean.log | `0d44abf3e0d0bf8374d4b9907dbd10b411801fd886f9703fbfddc0a8610ba35f` | [原始输出](evidence/p5-444-winclean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-444-boota.log | `993590e5730222666d0d1fb8e4e1b321afeb136ad0c407867da3611b7b49697b` |
| build-win442.log | `0fd976ddca97d1a39fcc0050ca3b243f3daac56f5f51681277587dff84492ca5` |

<a id="nginx-preview-435"></a>

### 第 435 轮 桌面与 SSH 卸载预览识别 Nginx 存储

P5。代码 `1720480fa`。不变更安装，预览结果只作提示，执行时仍由安装引擎独立检查。

| 渠道 | 范围与结果 |
| --- | --- |
| 本机 Windows 和 Windows SSH 采集脚本 | [服务器中心专项](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/WindowsPreviewChannelChecks.cs)参数 `--uninstall-preview-only`。本机及 PowerShell 标准输入夹具核对空目录、受管目录、保留目录、暂存目录和异常文件。站点文件被独占时仍能判断阻断。通过 128 种选择和四模式引擎摘要检查。使用 Windows 本机临时根，未经过虚拟机 SSH。下列第一份输出摘录 PASS 行。 |
| Linux SSH 采集脚本 | Ubuntu 普通账户运行 [29 项测试](../../Tests/Deployment/uninstall_preview_linux_checks.py)，两种模式均有模拟事实，另用真实私有用户目录检查上级仅可穿越、文件不可读、目录不可读及软链接。未输出站点文件名，清理夹具后宿主服务 PID 未变。 |

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-445-previewpass.log | `a7be0fd39a9b93c0163bf1393ac5fd76c94599fe474f50e52d2434554bb99cb6` | [原始输出](evidence/p5-445-previewpass.txt) |
| p5-445-linux.log | `3e7ca252563bf95b4ed4b75c236ceaa354f77bc77e0ee4cc82a9c83ef20f5f50` | [原始输出](evidence/p5-445-linux.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-445b-preview.log | `5216fae30ed6cec2338703f6c06be018f8922d9d79971a0669354950cf0c0a4a` |

<a id="partial-data-436"></a>

### 第 436 轮 授权清空后的回执与 Linux 个人版缓存删除失败

P5。`3ad11b69a` 和 `1cc057fa4`，协调器和用户启动器变更，部署完整 Linux x64 446 版，SHA-256 为 `c948d6e238fdb047e2d5c0bdc947f1bb9a95e724187c9caa750db06801796602`。

| 模式 | 范围与结果 |
| --- | --- |
| LinuxUser | Ubuntu 私有临时目录，运行[验收脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)参数 `false --partial-data`。停服后将含文件的缓存子目录改为 0500。已授权的数据删除因真实权限错误中止。程序已移除，登记为未安装，失败回执不承诺保留恢复材料。独立核对数据库文件摘要、SQLite quick_check、安装 ID 和密钥摘要均通过。修复权限后原身份重装，新计划完成清空。另以 `true --program-retry` 复验 Guardian 原计划续跑。 |
| Linux 脚本隔离 | 个人版 10 项、系统版 34 项，临时文件与上传清除，宿主服务 PID 不变。 |
| 四模式管道 | [协调器测试](../../Tests/Server/RelaxKonOS.Server.Tests/P5UninstallDecouplingChecks.cs)模拟批准后的清空失败。回执在未批准时与成功清空或批准后失败时取值不同。另跑受管组件专项，摘录 PASS 行。 |

未在 Windows 和 Linux 系统版实机制造本轮权限失败。未覆盖清理数据库中断、删除最后的身份文件或突然断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-446-user.log | `f6125404e5f4d31daba4acf5d27e64795acbf444e6c48ae52330c3ed43694bc7` | [原始输出](evidence/p5-446-user.txt) |
| p5-446b-scope.log | `f71b8718d098092c91b1cc828c0c45416f9775d461af3fd5d41666d52c7ff7c6` | [原始输出](evidence/p5-446b-scope.txt) |
| p5-446-retain.log | `e724bb50d789fe5a75bc962394022186bc99082a336fefed69dacaba49660de8` | [原始输出](evidence/p5-446-retain.txt) |
| p5-446-resumepass.log | `689d60612e2aae9ae2ddf265eab9624da084db59ba3ef0cf8469d09df7bab03a` | [原始输出](evidence/p5-446-resumepass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-446b-resume.log | `0350bba411a449968187df0ddd93423339ffe8a4ab1cd3ec1fc6f9a6036f7974` |
| build-linux446.log | `9b7c29b17c5d277cb6e3eac32da50f288f339764e8491cd9849da3907965a600` |

<a id="system-partial-437"></a>

### 第 437 轮 两种系统版清空中断与原身份重装

P5。协调器回执语义和系统卸载引擎变更，采用完整发行包。Linux x64 447 版 SHA-256 为 `a1540c829789a91bb47283f555af94f4e6b1a8ac5fb2af045eb13fad0db1ec0f`，Windows x64 448 版为 `ca1f228c2b967302deffbf32e2d719aad58af8100cb1a35f953623136ecc82f9`。两次失败均发生在第 8 阶段授权后，回执明确不保证恢复材料完好。修复后按原身份重装，重新确认清空并核对新的计划号。

| 安装模式 | 操作与结果 |
| --- | --- |
| LinuxSystem | `fb20114f0`，[systemd 验收](../../Tests/Deployment/linux_system_guardian_boot.sh)使用 `--component-uninstall`。Ubuntu 隔离 systemd 环境内，以当次 PATH 下的测试包装器注入 Server 目录删除失败。隐藏测试文件已移除，主数据库摘要未变。安装记录标记为已卸载，保留的三项身份与原值相同。另通过 35 项隔离脚本检查和四模式预览引擎摘要检查。 |
| WindowsSystem | `ff066e2eb`，[Windows 验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)使用 `-ExercisePartialDataOnly`。Windows 11 Home 虚拟机中真实句柄禁止删除部署目录内的测试文件。核对共享冲突错误 32、主库已删除、安装记录仍在、JWT 密钥、实例 ID 与审计密钥保留，重装健康且上述身份不变。仅验证主机身份，未恢复已删数据库，未要求定时任务密钥不变。 |
| 清理 | 宿主 Nginx、Squid、Docker 的 PID 不变。虚拟机无平台服务、程序、数据或测试暂存，保留原空归档目录。桌面和 Windows 主测试日志仅摘录 PASS 行。 |

WindowsUser 本轮没有进行桌面安装。未测试最后两个身份文件之间发生断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-447-boot.log | `62cece426604b5bc2fbd710198e2fbdaa53d98f70bae53393ce4f48c22847d65` | [原始输出](evidence/p5-447-boot.txt) |
| p5-447-retain.log | `a35edc75151b9ff87a3963f1fa8d1e4386271294d30b62b4588691268a0a56fd` | [原始输出](evidence/p5-447-retain.txt) |
| p5-447-previewpass.log | `a7be0fd39a9b93c0163bf1393ac5fd76c94599fe474f50e52d2434554bb99cb6` | [原始输出](evidence/p5-447-previewpass.txt) |
| p5-448-winpass.log | `ff283ade98bfc9fec6f9befa9a1f000ed8191b6136246f4e20d7b50c7da11875` | [原始输出](evidence/p5-448-winpass.txt) |
| p5-448-winclean.log | `924cc84e4259ff4e46f0c6033640ad39b8919120f95ab09794b33999bc0e589d` | [原始输出](evidence/p5-448-winclean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-447-preview.log | `35f94bf48c20beaa7ed8c8264c3c9ae46438164ecf396596dfa2e3e5139890cd` |
| p5-448-boota.log | `53a019dab85478c8d8390831bcd8db07f0b1d48af1f019c5063977b955817733` |
| build-linux447.log | `c1946e2de3d7c71481d752bda49f33ca31490ba6cc2a25c696d7833beee7e5e4` |
| build-win448.log | `fa0cde7c4553afbdf1f70b905741d366e1709c7dadc40b7ae94709c5bf1d1b2c` |

<a id="partial-program-438"></a>

### 第 438 轮 Windows 系统版与 Linux 个人版程序删除中断

P5。修改了两个平台的安装引擎，分别采用完整发行包。Windows x64 449 版 SHA-256 为 `c3d7c0569f3f79632d6341b5cffa579cfb62a366c96c454eb55c9af03e73480f`，Linux x64 450 版为 `b7102324dc3fa5ada5b8e7b1c033d6fa4442836305dba000c6df5dbbc3b61730`。两次均核对程序移除失败，平台数据清空未执行。

| 安装模式 | 操作与结果 |
| --- | --- |
| WindowsSystem | `d934c3c54`，[Windows 验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)使用 `-ExercisePartialProgramOnly`。Windows 11 Home 虚拟机中锁住已发布的 Server 程序集。共享冲突时服务与当前版本联接已移除，安装登记为未安装，数据库和标记仍在。释放后同版本重装保留原身份和标记。另复验停服后新增未决操作拒绝数据授权，恢复后新计划清空。 |
| WindowsUser | 仅复验 [PowerShell 管道与清空保护](../../Tests/Deployment/windows_purge_checks.py)，未在桌面执行个人版文件占用验收。 |
| LinuxUser | `b8591e720`，Ubuntu 普通用户运行[验收脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)参数 `false --partial-program` 和 `false --partial-data`。版本子目录 0500 导致实际删除失败。原启动器和校验脚本已丢失。发行包修复拒绝重定向的目录，替换硬链接时独立文件内容不变。原安装 ID、密钥和标记复核通过，健康检查与已修复启动器发起的新计划清空成功。另复验缓存删除失败后的重装。 |

独立 Windows 夹具复验程序和数据文件锁。重新检查桌面四模式卸载引擎摘要，Windows 主验收与桌面日志仅摘录 PASS 行。未验证整机断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-449-winpass.log | `e78c4fc1c98157773dfe9805d00c39723cdca972bc764bce00bd36b710d706c8` | [原始输出](evidence/p5-449-winpass.txt) |
| p5-449-winclean.log | `9c0bc785279ec2887e724a9745a107b04077c9d400a3678b479261cdee7f9946` | [原始输出](evidence/p5-449-winclean.txt) |
| p5-449-tree.log | `e21b9e082a80da270786215dd7d9884fd7a401a8a1491ecd8f86d99a7238502e` | [原始输出](evidence/p5-449-tree.txt) |
| p5-449-winpipes.log | `328bdae270c4da56f2b23c0ee722fd0bbe8a2feceaaf6dee2b229c43d5bee2da` | [原始输出](evidence/p5-449-winpipes.txt) |
| p5-450-user.log | `8ae1b81fb3fd43796580034b5c05098d22930ef7fd56fc0412fa7f70aea28267` | [原始输出](evidence/p5-450-user.txt) |
| p5-450-previewpass.log | `a7be0fd39a9b93c0163bf1393ac5fd76c94599fe474f50e52d2434554bb99cb6` | [原始输出](evidence/p5-450-previewpass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-449-boota.log | `690d5a7c8be01e5c396409700452a3acb93dfb0e7d39a5efb0070fea724e6e6c` |
| p5-450-preview.log | `d8edf36fcfd5069ffb480cb067f021f2ffc841720aa4cacacf73cb26cbc38a17` |
| build-linux450.log | `7234f74a51abf527e0e5bbf3bc14fe0a8f0fb794c66d5bdbc7397fbdd69a023e` |
| build-win449.log | `687faa365b6a600c4b9f8eae9678af8782357542c3ee0cd8966d0c700cbb6d31` |

<a id="system-program-439"></a>

### 第 439 轮 Linux 系统版程序删除中断与桌面预览

P5。代码 `09737d274` 调整系统卸载引擎，使用 Linux x64 451 版完整发行包，SHA-256 为 `9cee4926dc4acc35a663c7f80b4fddddbdc6bdf049f5663c490733cf35ec94e9`。桌面代码 `8271f1355`，452 号记录为测试编号。

| 模式 | 操作与结果 |
| --- | --- |
| LinuxSystem | [systemd 隔离验收](../../Tests/Deployment/linux_system_guardian_boot.sh)传入 `--component-uninstall`。核实当前版本已断开后，测试包装器删除已安装的 Server DLL 并返回失败。程序阶段失败，数据清空未执行，安装记录为未安装，数据库摘要不变。重装同版本并核对原身份、密钥、服务健康和新计划清空。复验组件归档、批准前拒绝和批准后数据目录移除失败。 |
| Linux 隔离脚本 | 37 项通过，包括程序删除失败时替换安装记录，确认不改写新文件。临时文件及上传已清理，宿主 Nginx、Squid、Docker 的 PID 不变。 |
| 卸载预览 | Ubuntu 普通用户 30 项测试通过。Windows 本机和 PowerShell 标准输入测试使用临时目录与独占文件，复验八种业务目录、128 种卸载组合及四模式引擎摘要。桌面日志仅摘录 PASS 行。 |

程序删除失败经过注入，未切断电源。SSH 采集脚本的目录检查未覆盖数据库自定义路径，也未进行实体移动端操作。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-451-boot.log | `ef2b8288785d989518650e73111ab86da3f2a3e575a20bd61e007b55ab8675f0` | [原始输出](evidence/p5-451-boot.txt) |
| p5-451-retain.log | `0aa1a7d9b2f49eda79553c63a1398cd3e35d4066a8b6107a0ea6a8dde1fd8b43` | [原始输出](evidence/p5-451-retain.txt) |
| p5-452-previewpass.log | `4938e915d9515a9d428b79e3cb55f1c3f0627f99226c0185d3e7c827ac57c808` | [原始输出](evidence/p5-452-previewpass.txt) |
| p5-452-linux.log | `331d3664c9a344f196d9fe69bcee414685f34a5547d391364d8fe6ea3f82c914` | [原始输出](evidence/p5-452-linux.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-451-preview.log | `90430f772571e83ca16cfe2be12b8d9c992609fb53e807b3e68e1df43f5b8d86` |
| p5-452-preview.log | `76620bc77e4e8cb5ef393297f5f43a0c65c0699fb6a14645d25fc2e2990e5969` |
| build-linux451.log | `f36cf0c1e59167f15ad2b870fdbe2b86dbbcf978101ed707f5c3dd4ec946e5d0` |

<a id="backup-orphans-440"></a>

### 第 440 轮 定义备份清单丢失后的重装与清空阻断

P5。代码 `6f18ee22f` 修改 Core 内的备份账本与启动协调器。验收覆盖平台卸载和重装，使用完整 Linux x64 453 版发行包，SHA-256 为 `e660a36fe095b6dbae9c7cdfa7bebf1d3672b170fa6750b056947e45016161ce`。

| 模式 | 操作与结果 |
| --- | --- |
| LinuxUser | Ubuntu 私有临时 HOME，运行 [4fd3a7fbb 验收脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 参数 `false --backup-orphans`。停服后在默认备份根放入无清单的模拟密文和暂存文件。重启和保留数据重装后，备份路由均返回匿名 401，安装身份、密钥与两文件摘要一致。两次清空均按 `application-deployments.state` 拒绝，原进程仍运行。单独移出夹具后明确清空成功，独立副本一致。 |
| Windows 本机隔离目录 | `--backup-recovery-only` 验证真实加密读写、超限拒绝、密文变化、同内容替换、写入冲突、清单缺失与重复字段、失败写入和待清理记录的重启处理。部署定义和 P5 卸载专项回归通过。仓库仅摘录测试通过行。 |

Ubuntu 测试没有解密模拟文件，未验证系统版或 Windows 安装，也未模拟断电。首次脚本未等待个人版服务就绪，未取得通过结果。加入健康检查后两次运行通过，仓库记录为提交后的复跑。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-453-orphans.log | `fa98a46645d901b222a8a94c3f7645eb3821dfa89c836bbe66224e90f2d7ae6a` | [原始输出](evidence/p5-453-orphans.txt) |
| p5-453-pass.log | `f3cc191d2aaa465bbd4e60305b0d3cb35caa7bacbbd130a8ff0de5b39ce96b16` | [原始输出](evidence/p5-453-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-453-resume.log | `b48725e7f84f4051b0b0cb01ea4b8d49901e57574b0aba5d05ec8e399beb65cd` |
| build-linux453.log | `2a5467bedc864995092178bffed0ec56e3060d182d3176fbbdc2392caf1f6423` |

<a id="backup-removal-441"></a>

### 第 441 轮 单份定义备份的评审删除与原身份重装

P5。代码 `3fa627768` 修改共享协议、Core 账本和 HTTP 端点。测试包含卸载与重装，使用 Linux x64 454 版完整发行包，SHA-256 为 `77a76260012d89593773b2e0a8f58a0e218aca806593bc7913cbd441279a1db0`。

| 模式 | 操作与结果 |
| --- | --- |
| LinuxSystem | Ubuntu 上的 [systemd 隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh)运行 `--backup-removal`，脚本 `6c47951d9`。使用临时 PAM 身份和独立测试密钥，为一个停止的后台应用创建两份加密定义备份。保留上限为一，第一份密文自动移除。第二份恢复预检通过，确认错误 ID 返回 409，正确确认移除清单和密文，重放返回 409，原应用仍在。 |
| LinuxSystem 重装 | 应用和账本仍阻断清空，三个服务进程号不变。保留卸载并以原身份重装，未配置恢复密钥，原账号重新登录后成功查询回执及来源应用。再次卸载，隔离实例与上传清理完成。宿主 Nginx、Squid、Docker 进程号不变。 |
| Windows 本机临时目录 | HTTP 测试拒绝匿名和只读评审、跨会话提交、恢复占用、文件身份变化和控制权交接。占用密文时返回 202 和待清理回执。释放句柄并重建账本与协调器后移除对象，回执变为完成。仓库副本仅摘录通过行。 |

前两次运行分别因测试定义缺少 HTTP 就绪所需端口、脚本读错应用详情字段而失败。修正测试后完整运行通过。本轮只覆盖在线第 6 阶段删除，未验证平台整机卸载携带该项授权、真实断电或 Windows 安装。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-454-boot3.log | `4336fd18791171fa680492458c4ea16af62b17352c975cbb0c90f678a8adf319` | [原始输出](evidence/p5-454-boot3.txt) |
| p5-454-pass.log | `87cffd84852959ee1e4548e20ebaba834173ddb85728760a52af3252011ceb22` | [原始输出](evidence/p5-454-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-454-resume.log | `7e1cb544bac4cb997c52fccb15f9484acd6e4ffd2ca23bf8fdf733670db02989` |
| build-linux454.log | `901df0b91049c74f45cf99b9223e2c6dfc3b6e69df679bdd9b21b2fe25a9c983` |

<a id="backup-clients-442"></a>

### 第 442 轮 定义备份删除的客户端确认与回执核对

P5。服务端验收见[第 441 轮](#backup-removal-441)。客户端覆盖同一接口的确认、拒绝和断线场景，未直连该轮系统版实例。455 和 457 为本地测试记录编号。

| 端 | 操作与结果 |
| --- | --- |
| 桌面 | `322ad415f`，运行 `--deployments-only`。SDK 拒绝只读权限和观察者。Avalonia 渲染中英日三个页签，验证列表选择、切换应用清空选择、取消和交接不提交。测试传输层模拟响应丢失，按原计划查询到待清理及完成回执，删除只发一次。仓库副本摘录相关通过行。 |
| Android | `690f00cc3`，30 项本地测试和只读手机模拟器的 5 项 Compose 测试通过。模拟网关验证取消、确认、断线和按原计划查询回执。测试包使用独立应用标识。功能说明由 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/features/OperationsRecovery.md)维护。 |

未覆盖实体移动设备、真实跨端控制权交接和整机卸载携带定义备份授权。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-457-desktoppass.log | `d76277b22ccf8380a7b1a94e7b274f0cecbd6e2e7b27d5b13d8a6cd2feac96d6` | [原始输出](evidence/p5-457-desktoppass.txt) |
| p5-455-ui.log | `01f35f1e27c42773da43e3e038d8521ba754841069629003415e4932e11604ab` | [原始输出](evidence/p5-455-ui.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-457-desktop.log | `74f81d02c86af5207113e1aa326e68497576a4e6a62c5dfc45ddd0054767c70e` |
| p5-455-android.log | `e98a8f17c2a7c9ae3d3d7cd21c488f456c7a17359d13246d09e7d89d11b5911c` |
| p5-455-apk.log | `cebfa11e74966e23ba771998f187dbcfa363c38c85d2739dd0b514ecbe63d32e` |

<a id="backup-handoff-443"></a>

### 第 443 轮 两种系统版卸载时移除单份定义备份

P5。代码 `d8442659b` 涉及共享协议、Core 交接、离线执行和两套系统卸载脚本，必须使用完整发行包。Linux x64 458 版 SHA-256 为 `cc657b8ed11c3caf45918b4edc0dcc79e7b31bf8334ec076fb74429234d6ff6c`，Windows x64 459 版为 `5ab466e11d1c6a9a2273c9d546eeaa1c29f9c0b0bb24b95eee5ebc254c05e432`。

| 模式 | 操作与结果 |
| --- | --- |
| LinuxSystem | 运行 [隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--backup-removal`。已验在线和卸载凭据分离、授权撤销和防重放。撤销、同时清空及密文变动在停服前拒绝。复原密文后执行原计划，检查第 6 阶段目标与文件消失，保留重装后原账号可读取两条回执和来源应用。私有实例与上传已清理，宿主三项服务 PID 不变。 |
| WindowsSystem | `91af7b4d1`，Windows 11 Home 虚拟机运行 [验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-ExerciseBackupUninstallOnly`。临时账号创建已校验密文，确认在线端点拒绝卸载评审、错误授权和清空组合在停服前被拒绝，正确授权在程序移除前处理指定对象。无恢复密钥重装后核对原身份、回执和来源，剩余业务目录仍阻止清空。移出测试目录后独立清空。核实程序、服务、平台数据、临时账号与配置目录、上传均已清理。安装过程日志摘录 PASS 行。 |
| 本机专项 | `fa80a9c47` 在这两次打包后增加个人模式的卸载路由限制。460 为回归编号。HTTP 测试模拟允许应用部署的个人宿主，系统版交接评审返回 403，独立在线评审成功。另验撤销、未封存、同内容替换和单次消费。仓库仅摘录通过行。 |

系统版卸载仅支持默认备份目录的一份定义备份。尚未实测个人安装模式的在线删除、客户端直连整机交接、物理断电和跨文件提交期间断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-458-boot.log | `9b4a5ea277ab8f3f0cb60a15d1c41ba95c09fdd337db610efa36e960a6433906` | [原始输出](evidence/p5-458-boot.txt) |
| p5-459-pass.log | `a5e13c50ae638dffd40a82dd9102ec13a0f2c4c42639650dce3289f3821fb60f` | [原始输出](evidence/p5-459-pass.txt) |
| p5-459-clean.log | `40eb0152cee83ab042f959fca71721e7012817ff4a9dad19bb9a7064479a565e` | [原始输出](evidence/p5-459-clean.txt) |
| p5-460-pass.log | `eec9166f8b5ce92dd6dc8e7dd7ab17f902e80868224b604df9d5dc56a8a9bd6c` | [原始输出](evidence/p5-460-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-458-resume.log | `d2d42ac004da7acb319f54f13d1e51f5d1a8800d9974351f4c8972d2321b985d` |
| p5-459-backup.log | `5d7ef022b06ae406e4c3701f2e8e65b79882f5666a038f22143fa03baaca41cf` |
| p5-460-resume.log | `2b061c00a29a40049ebde98700839d456e6af238e21cefbd32436c81634c81e8` |
| build-linux458.log | `81badaa728e3c132ed1ea1d7b3ea776ac03b1abac89c7d11dcfad48f7a8e363a` |
| build-win459.log | `4ba724ff66aad246bd4bb5bc3c92c12def38673b9389fa8f6324caea594e301a` |

<a id="backup-desktop-444"></a>

### 第 444 轮 Windows 系统版桌面授权删除定义备份

P5。桌面端 `103de9889`，网络检查器 `55b22729f`，实机脚本与客户端夹具 `9d190513d`。测试涉及共享协议和整机卸载，需完整安装。Windows x64 Server 464 版 SHA-256 为 `5156eab36be152667614508cac686249879665ada664e8500e8182b242af8225`，win-x64 自包含桌面夹具为 `cd245e91328bdb1e3ec1b3eab364c143e16e8eadd5c392d0767e3014588368e4`。测试脚本 SHA-256 为 `b70e50849dfd188ddfe261cda5b1920fca2b89e1a81c2e36c316570e345d9955`。

| 环境 | 操作与结果 |
| --- | --- |
| WindowsSystem | Windows 11 Home 虚拟机运行 [Windows 验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-ExerciseBackupDesktopOnly`。首轮建数账号退出时因缺少 JSON 返回 415，尚未签发桌面授权。移出隔离目录、按原身份重装清空后修正请求，完整重跑通过。 |
| 实际桌面客户端 | [重定向管道夹具](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/RecordUninstallHandoffChecks.cs)通过本机回环连接运行中的系统版，生产 SDK、工作区命令、HTTP 和 Avalonia 授权窗口参与。确认由测试回调完成。关闭第一笔后重复撤销返回 404。第二笔通过默认空白的控件显式显示并读取，核对 ID 和独立计划，验证错误授权及组合清空均在停服前拒绝。 |
| 整机卸载 | 第 6 阶段只处理指定备份。原身份重装后按计划查询回执，校验无待清理对象、来源应用仍在且能阻止清空。移出夹具后新计划清空，核对测试账号、用户目录、服务与安装目录已移除。发行包暂留供下轮验收。 |
| 本机专项 | 461 录制器对照及拒绝记录，462 服务端定义、离线授权和 P5 回归，463 中英日工作区、权限、错配、失联和撤销。下表为通过行摘录，原始日志仅留本地。 |

尚未验证跨机器桌面交接、LinuxSystem 桌面直连、移动端卸载授权和人工桌面操作。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-461-safe.log | `fd3d517b2838b64c2015bb9539dddb5bcb68484d26b481c2000496b6c4ac4609` | [原始输出](evidence/p5-461-safe.txt) |
| p5-462-server.log | `a584e96cd180c5b454a541c7a1851d1b1427ca33c8ac8c3ddb125ea489d7b221` | [原始输出](evidence/p5-462-server.txt) |
| p5-463-workspace.log | `90ba1fa18569287af6a8b362d3cee934190922ba0dda1ee71c7c1e47cb423748` | [原始输出](evidence/p5-463-workspace.txt) |
| p5-464-desktop.log | `14e8f4994f7cb989b40d7a60b1fd744655ebe971b28f2c13084b87115a511b2b` | [原始输出](evidence/p5-464-desktop.txt) |
| p5-464-verify.log | `dae1da09c516ceb4e8629e610b89b89721ee9c47de17abd67b2c6aea51b981d4` | [原始输出](evidence/p5-464-verify.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-461-desktop.log | `c16838c6d41178e1f0c8134e303ea8cb357bc3657a8e201187ff989a84656304` |
| p5-462-resume.log | `263c229adb82161cfed3df28e3d753a2ae42001114edac69ee910a19e5bf0b97` |
| p5-463-desktop.log | `fc3f9201c1ace76703ad789edd48cf8989966cc5cd9222acef11a378beea3506` |
| p5-464-pass2.log | `617d223ac46e0806ffe56455d07bb92fb81759086bbd12b73113d6cecc64c4e4` |
| p5-464-between.log | `bf6a63e7cf257e0f221a2eb6cfb3d601699270d2142ab90fa584c72fccfe50d1` |

<a id="database-stop-445"></a>

### 第 445 轮 主数据库文件与目录拒绝删除

P5。复用完整发行包验证获准清空后的操作系统错误。Windows x64 464 版摘要见[上轮](#backup-desktop-444)，Linux x64 458 版见[第 443 轮](#backup-handoff-443)。两轮验收使用独立的随机测试标记或安装 ID，仅在临时数据库新建测试表。

| 安装模式 | 操作与结果 |
| --- | --- |
| WindowsSystem | `bd1fa7038`，[Windows 验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)运行 `-ExercisePartialDatabaseOnly`。主库文件允许读写，拒绝共享删除。卸载已移除程序和服务，清空失败时核对错误 32 与第 8 阶段失败回执。释放句柄后与同身份重装后各执行一次 SQLite 完整性检查和测试表查询。重新确认后新计划清空成功。虚拟机服务、数据和两轮暂存均已清理。Windows 仓库副本摘录通过行。 |
| LinuxUser | `ffed8d895`，[隔离 HOME](../../Tests/Deployment/linux_user_stateless_acceptance.sh)运行 `false --partial-database`，停止服务后移除 Server 数据目录写权限。缓存已清除，回执显示清空失败，数据库哈希、身份和密钥保留。恢复权限后与原身份重装后分别核对标记和完整性，新计划清空。另复验 `false --partial-data` 的缓存失败，两次上传均已清理。 |

两例均核对 `recoveryMaterialPreserved=false`。LinuxUser 拒绝的是目录内删除操作，不能确定哪个文件先被尝试。均未模拟写入中断、电源丢失或主库与 WAL 仅剩一部分。WindowsUser 没有在交互桌面执行本轮测试。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-464-db.log | `f26ac25730c715cb060b0cacdca5409de9933e9ae3ffbb3d971214568551467a` | [原始输出](evidence/p5-464-db.txt) |
| p5-464-removed.log | `c58b7fdf8737287290d42045b0339db0fa9d081494a4a5dbed779d0337d04221` | [原始输出](evidence/p5-464-removed.txt) |
| p5-466-user.log | `e7fd51a9384244b508cc3305607e0c93d38f13b8ccfabb77d43fb647d7e55d56` | [原始输出](evidence/p5-466-user.txt) |
| p5-466-cache.log | `d94994fa33cd630cffe0925a8c48277c513d8a64f95191edabe87da9d2576ad0` | [原始输出](evidence/p5-466-cache.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-464-lock.log | `e0e79b6936d73970b46955ac13d5d75cda74be6285b154b1ec2dfe4cacbc2c78` |
| p5-464-clean.log | `9195e4af9b46a8b1a994d0de966d0b26fca1ae4edddc4dc99b50922534c453f8` |

<a id="custom-backup-446"></a>

### 第 446 轮 两种系统版从已登记自定义目录移除定义备份

P5。生产代码 `da23fc44e`，隔离验收 `19198f94c`。修改了 Core、主库读取和离线卸载驱动，需完整发行包。Linux x64 468 版 SHA-256 为 `5020be37075600548c2bed0210b3b2830b049df3ef265c4c8948550ac602c3f5`，Windows x64 469 版为 `76b674a73a6db42d8cc06c0b80bc5a10a16af0d3ddbfd52d5374a817a7d2cf72`。两个平台均检查在线删除与卸载评审不可混用，错误授权与组合清空在停服前被拒绝。完成第 6 阶段后以原身份重装，只配置原目录，不配置恢复密钥，核对同一计划回执与应用。

| 环境 | 操作与结果 |
| --- | --- |
| LinuxSystem | [systemd 隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh)运行 `--backup-custom`。首轮 `Environment` 被安装器的 `EnvironmentFile` 覆盖，未找到自定义目录的密文。第二轮在预检时仍保留临时服务配置，未通过预期阻断原因断言。改用后加载的环境文件，启动后撤下覆盖项并重载 systemd，第三轮通过。确认 `server/custom/backups` 已入主库、默认目录无同 ID 副本，密文改动阻止卸载。另复验 `--backup-removal`。所有运行均删除私有实例与上传，宿主 Nginx、Squid、Docker 进程号不变。 |
| WindowsSystem | [Windows 验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)运行 `-ExerciseBackupCustomOnly`。Windows 11 Home 虚拟机内使用 `data/custom-backups`。核对默认目录无同 ID 副本、自定义位置密文消失、来源应用和清单仍阻止清空。移出夹具后清空，复核账号与配置目录、服务、程序及平台数据已移除。暂存包供下一轮使用。 |
| 本机专项 | 467 回归核对未登记、同级登记、签发后撤销登记、非法路径、同内容替换和真实清单回执。470 复验中英日桌面工作区。Windows 与本机专项仅摘录通过行。 |

卸载只接受默认目录或 Server 数据树内经主库登记的目录。路径由本机清单定位，不从授权或命令行取得。树外备份需另行处置。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-467-check.log | `c289e23b0f63f83901c1cf96514fd104dab32dbf66d6a89b04162bd3f66abba5` | [原始输出](evidence/p5-467-check.txt) |
| p5-468-custom3.log | `8afebcbcb88c4a689431bc5eceac93ae0119d0743ca0a27a51ea80bec3e70d98` | [原始输出](evidence/p5-468-custom3.txt) |
| p5-468-default.log | `1b814f3f75f5f51a419896e48a8438a1d453248e52fe6717d6ea5eef25e558e6` | [原始输出](evidence/p5-468-default.txt) |
| p5-469-custom.log | `709d78184096b3a6fdf8d672db4de9a13d573b5f739ea881d5fb28d2823342c3` | [原始输出](evidence/p5-469-custom.txt) |
| p5-469-verify.log | `1119bb5718b3833f3eb20d8dcdaf48938026aa230731e6d70eb6655d3ab75b01` | [原始输出](evidence/p5-469-verify.txt) |
| p5-470-workspace.log | `90ba1fa18569287af6a8b362d3cee934190922ba0dda1ee71c7c1e47cb423748` | [原始输出](evidence/p5-470-workspace.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-467-resume.log | `3257f1224914e558d6a4944460dfb513b90281d29f7228287de61ea41a59eee7` |
| p5-469-pass.log | `0fbdeeaf9afd89e22d7da355e302f0d2c256a4d5752fe8c626a2ce1de0ec47bb` |
| p5-469-between.log | `1fabec34983f2ce375d39ae849e7286959f94fcf49469d7aaa49b1572a009e85` |
| p5-470-desktop.log | `e45fce6e8303c3acba68d6a25ff974ffe129b20c3b16281c0863a88f2f5eb8b3` |

<a id="pending-backup-447"></a>

### 第 447 轮 清单提交与密文移除之间的中断

P5。WindowsSystem 复用[第 446 轮](#custom-backup-446)完整 Windows x64 469 版。专项 `4f2b127ad` 和 `bdadcd262` 只增加验收与说明。

| 场景 | 操作与结果 |
| --- | --- |
| WindowsSystem | Windows 11 Home 虚拟机运行 [Windows 验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-ExerciseBackupLockedOnly`，实际句柄允许读写但拒绝删除。第 6 阶段返回 `uninstall.system_business_audit_incomplete`，清单已撤下，台账仅一笔回执和待清理记录。密文与程序仍在，程序移除未执行，未发续跑授权。释放句柄并正常启服后，无需恢复密钥即可清理目标，原计划回执不再待清理。旧授权在停服前被拒绝，保留重装后原账号可查回执及来源应用。移出夹具后新计划清空，删除账号、用户目录和两轮暂存。 |
| 本机故障注入 | [离线交接测试](../../Tests/Server/RelaxKonOS.Server.Tests/BookmarkUninstallChecks.cs)在写入清单回执后注入异常，主库事务回滚。重启前主库仍有封存授权，但再次移除被拒绝。无密钥重建协调器，遇到同内容替换保留待清理项，恢复原文件后完成同一笔回执。 |

仓库摘录通过行。这里验证了句柄拒绝删除和跨文件提交中断，未模拟整机断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-469-partial.log | `c0aba4cd1f612d452f5506c477fcd89890c6bfc9778b5d145621373d2088600c` | [原始输出](evidence/p5-469-partial.txt) |
| p5-469-removed.log | `56877f5b60c257e37291ae49e6e4c0414b4efbacab7abfb118984ecf90940c46` | [原始输出](evidence/p5-469-removed.txt) |
| p5-472-interrupt.log | `39b0480d0dd06f219b21d1660b2761bf5a944b40d3bd6c8a052467d87061a382` | [原始输出](evidence/p5-472-interrupt.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-469-locked.log | `12bd167c43bc2fca292b24a75759b0e8c4135a7756d6388d8aa8fa2c37ef44dd` |
| p5-469-clean.log | `56bd709e62880ed159ab5369ee7249509c62ad21647277ddb5b0f101d41cd987` |
| p5-472-resume.log | `9734c476ccda734669f23f283e3b046020023d648dfa0bf3439f2836fa7bb069` |

<a id="identity-pair-448"></a>

### 第 448 轮 Windows 保留登记与主机身份配对

P5。`dd58e2d4b` 同时修改 Windows 安装器和卸载器，使用完整 Windows x64 473 版，SHA-256 为 `7551001192a13dc01e5af5cd1d3d36778328dc11a108012d84440d514b0ea765`。保留登记中写入身份文件的 SHA-256，安装器在复用原 ID 前核验模式、登记、文件内容和身份字段，保持原文件的只读句柄至结束。摘要能发现单独替换文件，不能验证整套文件的来源。

| 环境 | 操作与结果 |
| --- | --- |
| WindowsSystem | Windows 11 Home 虚拟机运行 [Windows 验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-ExercisePartialDataOnly`。主数据库已删除，部署目录的共享冲突中止清空。先将身份文件暂存于原受保护目录，再放入有效但实例 ID 不同的文件，两次重装均在创建程序、服务或数据库前拒绝，原登记未变。恢复原始字节后重装健康，核对安装 ID、实例 ID、JWT 和审计密钥。新计划清空成功，临时包与平台资源已清理。下表仅摘录实机通过行。 |
| Windows 临时目录 | [文件锁专项](../../Tests/Deployment/RetainedWindowsComponentChecks.ps1)仅用临时目录里的真实文件，不触碰本机安装。保持最终登记文件的非共享删除句柄，清空删除身份文件后遇共享错误，安装器拒绝复用剩余登记。另验登记损坏、身份变化、重装持有的只读句柄和 [PowerShell 卸载保护](../../Tests/Deployment/windows_purge_checks.py)。 |
| WindowsUser | 共用重装校验。未在非管理员桌面交互确认专属 Helper 的 UAC，本轮不计实机通过。 |

未模拟突然断电及安装登记和身份文件同步回退。当前安装器要求保留登记携带配对摘要，早期测试包产生的无摘要登记不能直接复用。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-473-idpass.log | `ba8237ac7832646759b01840a0e56bf89e0224a9066d8f929bf1a4e089756635` | [原始输出](evidence/p5-473-idpass.txt) |
| p5-473-removed.log | `0734fb3c179059f719d196a17b85b52d0157897cc303b9e1056fc97b9e891065` | [原始输出](evidence/p5-473-removed.txt) |
| p5-473-local.log | `843e29de0391348fe6ec9fa8bb36e9874bd6b18170344d959d1208636074c789` | [原始输出](evidence/p5-473-local.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-473-idtest.log | `29900c9fbc42396ac45c1daab4fe05dd16e2480edc903b0f7dcd8ceea8866c40` |
| p5-473-clean.log | `da591df08ada430c95830e22242b1a30a51bfc45d885a576196805f1bb737506` |

<a id="linux-identity-pair-449"></a>

### 第 449 轮 Linux 保留登记与重装身份配对

P5。更改涉及安装和卸载流程，两种模式均用完整 Linux x64 包。系统版 `654aa8c13` 使用 474 版，包 SHA-256 为 `d42eab47f6440d0285e0d9838b046eca7bfe45f74b953925121a7d240562366a`。个人版 `29a293946` 使用 475 版，包 SHA-256 为 `5fc116dc2bbb1ced7b03c8687722cdff1d4427106cb1035f56b03ac5bfdc42c3`。系统版记录开头的 archive 摘要对应上传的测试归档。

| 环境 | 操作与结果 |
| --- | --- |
| LinuxSystem | Ubuntu 隔离 systemd 实例运行[组件卸载用例](../../Tests/Deployment/linux_system_guardian_live.py)。获准清空后注入 Server 数据目录删除失败。保留登记不变，先取走再替换 `server.env`，两次重装均在写入程序前被拒，数据库未变。恢复原始文件后复用原身份重装，新计划清空成功。另验部分程序已删除后同版本修复、组件回执与原计划续跑。宿主 Nginx、Squid 和 Docker 的 PID 未变。 |
| LinuxSystem 隔离检查 | Ubuntu 运行 [37 项检查及新增单项](../../Tests/Deployment/retained_component_checks.py)。新增用例拦截最后一次删除安装登记的命令并返回失败，此时身份文件已删除。剩余登记不能用于重装。 |
| LinuxUser | Ubuntu 普通用户、临时 HOME 和 XDG 目录、关闭 Guardian。[个人版验收](../../Tests/Deployment/linux_user_stateless_acceptance.sh)分别通过缓存权限拒绝、缓存已清理后数据库目录权限拒绝。后者对 JWT、实例 ID、审计密钥逐一移走、改写，再尝试重装。共六次拒绝，两份登记与数据库未变。恢复原文件后重装，核对 SQLite 完整性、标记和身份，再经普通保留卸载与重装复核，新计划清空成功。[卸载范围](../../Tests/Deployment/linux_user_uninstall_scope_checks.py)另通过 10 项。 |

已标记未安装的保留登记需要身份摘要。早期测试包产生的无摘要保留登记不能直接复用。摘要用于发现身份文件单独变化。本轮未测整套登记和密钥同步回退、断电或物理磁盘损坏。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-474-boot.log | `1518177ab7cbae907c6f3cdcd9e7935a1e4735744833f05df60d1dafc3e7ffb1` | [原始输出](evidence/p5-474-boot.txt) |
| p5-474-retain.log | `68d74bfb774f501e8bd403430483eceecce8cbc589ed835340b6aa64775da5e4` | [原始输出](evidence/p5-474-retain.txt) |
| p5-474-final.log | `b36524143cb4ab2434a3fd8f8dc8535269af6dcfc37cd7ae87c550c2ffb3f797` | [原始输出](evidence/p5-474-final.txt) |
| p5-475-user.log | `97c767fe9c6de62feb74b6c84684a88962d4fdefce7b4fbfbe52347ad76bb980` | [原始输出](evidence/p5-475-user.txt) |
| p5-475-scope.log | `69a90491c75629dcd3bfc36eb06e6c4022d2b152b23a68ff3fcca40d7da01c56` | [原始输出](evidence/p5-475-scope.txt) |
| p5-475-cache.log | `17c89fd1ac5d4b1a3751757b7432eb7b55e0176b9e954e4859c3ce5b0c02a84e` | [原始输出](evidence/p5-475-cache.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux474.log | `f6ab24df030ab50e0096fa9143d2054e1d5e8c4e13db6f9021b4dc12b1cd0f5e` |
| build-linux475.log | `211633770d098f7f592730f8217bb0bcb13f7b003cb406bb7ac9edb9708c2f0f` |

<a id="database-reinstall-450"></a>

### 第 450 轮 Linux 个人版清空中断后核对 SQLite 文件

P5。`294c7c47b` 修改个人版安装与卸载引擎，使用 Linux x64 476 版完整包，SHA-256 为 `c540d81a66c476945768bd43e7d216ef40c298df6de4eaa5800b91dea6af4a35`。Ubuntu 上以非特权账户运行，使用临时 HOME 和 XDG 目录，关闭 Guardian。

| 用例 | 结果 |
| --- | --- |
| [完整安装](../../Tests/Deployment/linux_user_stateless_acceptance.sh) 的 `false --partial-database` | 缓存已移除，数据库目录真实权限拒绝使清空中断。通过移动主库、只放回前 4096 字节、改写 WAL 或回滚日志分别模拟残缺文件。四次重装均在发布程序之前被拒，安装记录和清单未变。恢复原文件后重装，核对原身份、SQLite 快速检查和标记，再做普通保留卸载与重装。新计划清空成功。 |
| 同脚本的 `false --partial-data` | 缓存删除受阻，核对未确认恢复的回执、主库散列和身份，原身份重装后新计划清空成功。 |
| [11 项卸载范围检查](../../Tests/Deployment/linux_user_uninstall_scope_checks.py) | 使用包内引擎及测试协调器。新增用例在写入事务后、关闭源连接前复制 SQLite 主库与非空 WAL。缓存权限拒绝后分别移走 WAL、截短一个字节，均被拒绝。放回原件后通过重装前置检查，按预期在缺少安装包时停止。SQLite 能从该文件组读出已提交的值。 |

实际拒绝删除发生在缓存或数据库目录。文件缺失在中断后注入，未物理断电。此检查要求同次停服的主库和非空日志，不自动补回缺失数据。普通保留卸载不计算数据库摘要。[部署说明](../../deployment/README.md#核对清空结果)列出所需登记字段。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-476-user.log | `ba96d990a9907b7ab002fe299d10111318446aa5907858aae183c28975477963` | [原始输出](evidence/p5-476-user.txt) |
| p5-476-cache.log | `f044a0d6203bd81ca957b10a4f4ed35310f0951caba27eb83e1589125a9ab229` | [原始输出](evidence/p5-476-cache.txt) |
| p5-476-scope.log | `441873b681a56432368af66a3d81549fef6d0ead65f5cca8aa73967619e18716` | [原始输出](evidence/p5-476-scope.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux476.log | `c57faa985bf842deb80797f559e9198a17c3d1419bbc4fac9e2e7293fbc19316` |

<a id="android-backup-451"></a>

### 第 451 轮 Android 向 Windows 系统版交接单份定义备份

P5。服务端 `2d2442e94`，Android `dd1cb5ce4`，跨机验收 `57a696f12`。涉及 Core 的 HTTP 路由、停服时封存授权与平台卸载引擎，使用完整 Server 包。Linux x64 477 版 SHA-256 为 `0ea33ca5c675be7e18a753091135209161d1af9a007a7e1eae2e664d0114c988`。Windows x64 478 版 SHA-256 为 `89a5d60befb59097b56bd0b16a5f0139cf0ad72d87ab4518de6d8ff43714b380`。使用[跨机验收驱动](../../Tests/Deployment/android_system_handoff.py)和[移动端验证要求](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#定义备份卸载交接)。

| 环境 | 验收结果 |
| --- | --- |
| LinuxSystem | Ubuntu 独立 systemd 实例运行 `--backup-removal`。核对评审、签发和撤销成功响应的禁止存储和禁止发送来源地址响应头。复验在线与卸载评审不可互用、撤销和密文变化阻断、停服后选择性删除、同身份重装与回执。宿主 Nginx、Squid、Docker 进程号未变。该轮客户端为本机脚本。 |
| Android 隔离包 | 17 项 HTTP 测试、15 项编辑器测试通过。API 36 手机模拟器的 6 项 Compose 测试通过，包含取消、再次评审、显式显示、文本语义隔离与撤销。该组界面测试使用测试网关。下表附测试报告摘要和独立调试 APK 摘要。 |
| Android 至 WindowsSystem | 只读 API 36 手机模拟器与独立 Windows 11 Home 虚拟机。Server 只监听回环地址，开发机经 SSH 临时转发。隔离包调用正式登录、备份仓库和 Compose 页面。首次签发后关闭并确认撤销，再次签发取得新的计划与授权。由测试管道交给卸载脚本，错误授权和组合清空均在停服前被拒。第 6 阶段移除指定密文，保留平台数据。停服后关闭对话框，客户端显示结果未知。原身份重装后未配置恢复密钥，按计划查回完成回执并核对来源应用。保留资源仍阻断清空，转移测试夹具后确认清空。临时账号、用户目录、服务、转发和上传包均已清理。 |

自动化在对话框显示授权码后从测试进程的页面状态交接，未测试手工录入或实体移动设备。没有把 Windows 个人版和 Linux 系统版跨机交接计为通过。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-477-boot.log | `21f7768632e37e3d9c949644cf6c5e4f417a91db4a5eb65ebc91df811414c458` | [原始输出](evidence/p5-477-boot.txt) |
| p5-477-compose.log | `bbc00e9803fec290cf6c3956c0081b113776df2d3c89390616758341e5d459b5` | [原始输出](evidence/p5-477-compose.txt) |
| p5-478-android.log | `11444893e3bea30778bf32147398eb8188b0c69c05f5e35c582fe49befd9b8c5` | [原始输出](evidence/p5-478-android.txt) |
| p5-478-live.log | `0ee5f8565aece34785ff9b12d54c2a1ab5a82d83d42471d3298db6a61d2ae1c8` | [原始输出](evidence/p5-478-live.txt) |
| p5-478-clean.log | `cfbd80a503d68b10eba776a66524a99de5d17d0dabdcfb6ff39c5ea2bd67f2e8` | [原始输出](evidence/p5-478-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux477.log | `9ae4b17e605f77cdc04a6b82884737d6ee7856e3270991ba58177a624b1331bd` |
| build-win478.log | `17ded0136b796c4c1380feb1b0e85fcb4a67cf038802664a610d0ce38dc3db58` |
| p5-477-unit.log | `5ae0ac1344bcb669f17007fbeaa24f037fdb27da9653b0eb85ef7fee33d549f9` |
| p5-477-ui.log | `fcf9e5df16a39c17394e887b8afa662f897c85c8320916093b77605f656be94c` |
| p5-477-app.log | `9cb5266575454fba095321f188ebc71b9d12a49eaadf923a50b4602cc5bc251d` |
| p5-478-app.log | `63297c47aa9f600fea63aeebfc7b074327d292bdf9360a6fd27e1f911ffc116c` |
| p5-478-prep.log | `2b9681c36fcbafdb19f61305b32bf07f595bc2a4c14d7ec1d856887155dfed43` |

<a id="compose-storage-452"></a>

### 第 452 轮 自定义 Compose 目录和操作台账清空保护

P5。Core 的存储迁移和清空协调器 `bda73b7cf`，安装验收 `734045b88`。主库结构和离线检查同时改变，需要完整 Server 包。Linux x64 479 版 SHA-256 为 `a81d0a803631b1b911ee8a086528eb33ad0188ae6d417e31eb393b538d5cbbc1`，Windows x64 480 版为 `f4c2ad4c68965f2fae4651cf5ddfe73aafd2aec88629ac74b3c92a80e7bb1a85`。复核方法见[部署说明](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)。

| 环境 | 操作与结果 |
| --- | --- |
| LinuxSystem | Ubuntu 独立 systemd 实例，启用 Guardian。切换到平台数据树内嵌套 Compose 目录，重启后核对主库登记，再还原配置重启。旧目录放入合成源，正式卸载返回 `retained=docker.custom-compose.sources`，Core、Guardian PID 和内容保持。完整隔离验收与最终清空通过，宿主 Nginx、Squid、Docker 的进程号未变。 |
| LinuxUser | Ubuntu 普通用户，临时 HOME 和 XDG，关闭 Guardian。切回默认目录后验证原登记在停服前阻断清空。保留卸载和原身份重装后再次阻断，主进程和样本摘要未变。单独移出测试目录后确认清空，外部源文件完好。 |
| WindowsSystem | Windows 11 Home 虚拟机，回环安装，关闭 Guardian。临时修改受保护的主机配置并逐字节还原，两次启动后原目录仍阻止清空，Core 8332、Helper 2200 和文件摘要保持。保留卸载和原安装 ID 重装后再次核验。移除合成样本后已确认清空，验收包、服务和平台数据已清理。 |
| Windows 隔离检查 | 480 版 apphost 和 PowerShell 引擎对临时目录的新旧 Compose 位置、受管和预览源及损坏台账复核。另用当前构建运行主库迁移、清空 CLI、[26 组管道检查](../../Tests/Deployment/uninstall_sqlite_revision_checks.py)。两种模式分别在程序阶段和数据阶段前替换已登记空目录，原计划均被拒，新的预检可通过。个人版未做桌面 UAC 整机验证。 |

初次 CLI 用例的模拟完成记录仍标记为可取消，按未结案被拒。首次管道测试缺少组件和业务授权两个选择参数，未进入计划。按当前契约修正两处测试后复验通过，未改变拒绝条件。下表 host-pass、cli-pass 和 win-pass 为通过行摘录。

本轮使用合成源文件，没有启动 Docker 工作负载。登记用于保护存储，不授权删除来源或原生资源。未覆盖升级前已经停用且从未登记的自定义目录。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-479-boot.log | `740b0d802bb4389a8d0e26126ea60910f30b3ff52a7f218da90eb361ea56460c` | [原始输出](evidence/p5-479-boot.txt) |
| p5-479-user.log | `b6d61266dada60c1facbf315f4ef1332f426a1eed9afd4cc410db28191b8be52` | [原始输出](evidence/p5-479-user.txt) |
| p5-480-win-pass.log | `51ebbbafadf8be3eac405f562f0cc8c75a0bb9ec786c5e0e65b3a86f319ea2d7` | [原始输出](evidence/p5-480-win-pass.txt) |
| p5-480-clean.log | `657fddf4c204deac6562522f8a14fc75f47e2aec83874f63d482cc9f7f7ac56c` | [原始输出](evidence/p5-480-clean.txt) |
| p5-480-pipes2.log | `c0ad6fe66834757c508d90808933e634c23ab499c602017b7e6422b0b74af623` | [原始输出](evidence/p5-480-pipes2.txt) |
| p5-479-drift2.log | `b7aa31054ec0dec1320795464fabcedcc9aee0e1dae3b1494b10beddb69f0019` | [原始输出](evidence/p5-479-drift2.txt) |
| p5-479-cli-pass.log | `4638ba4acbea44ff6067ccade14d3635897cb367bb7b465ffe6ff4c2317368e0` | [原始输出](evidence/p5-479-cli-pass.txt) |
| p5-479-host-pass.log | `55228f7d0f46defafe802543e05f8b8c08f2b28c809a4ed8e195854d24e3f5fd` | [原始输出](evidence/p5-479-host-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux479.log | `86df576d6005af9207a15a3c6333a7c3edfafde9e2f1bc3ea488fa83723323fb` |
| build-win480.log | `67f5736f5fd4bddbfb0e3f2743ee2250a09f7b9404e4fcb0fd862437a7f95553` |
| p5-479-host.log | `d8e6f9ad93f32559dee7c13fd2a4a172ca5ccd9cad9f93f1e56912c222d02d36` |
| p5-479-cli.log | `1badff2c0f9fb247884d254a1706bcefd8f6686272d09af227bf571cdbfc7077` |
| p5-479-cli2.log | `b32bfbf3e6f25f6237bc059a65d7fffcfeca9b0a58b0ac99b51b0d88d773b378` |
| p5-479-drift.log | `4d331fa9d97ece90df3b6feead481b8506214bb1077666cfea51d93ab3965386` |
| p5-480-live.log | `66be7cd82c8b8b12c9a0edd78979672044b8ce14f86cd84ddea4d5e00caacb9b` |

<a id="compose-discard-453"></a>

### 第 453 轮 单个已下线 Compose 项目的源文件删除

P5。文件身份检查与空目录删除 `177649af0`，双端评审、Core、模块及测试 `f5771cf30`。使用本地构建的 Server 测试程序集和同批 Docker 模块。下表的 481 是测试记录编号。未覆盖正式安装包、系统服务或真实账户登录。

| 环境 | 操作与结果 |
| --- | --- |
| Ubuntu x64，Engine 29.8.2，Compose 5.6.0 | [实际执行器](../../Tests/Server/RelaxKonOS.Server.Tests/DockerComposeExecutionChecks.cs)通过 `--docker-draft-live` 在空目录创建随机项目前缀 `rkdraft` 加 32 位小写十六进制标识。使用已缓存的 `redis:8-alpine`。运行中与停止后的项目均拒绝删除源文件。下线保留源文件。额外容器绑定项目目录、保留项目卷、独立卷绑定目录均使删除或评审被拒绝。原有两个容器的 ID 与状态不变，卷清单前后相同。 |
| Ubuntu 临时 HTTP 宿主 | [生产路由与操作协调器](../../Tests/Server/RelaxKonOS.Server.Tests/DockerChecks.LiveStacks.cs)使用测试控制身份及租约。缺少确认返回 400，目录多出文件返回 409。独立确认后收到 202，项目目录移除。从磁盘重读成功回执，原键重放返回同一操作。试验结束后清理临时目录。 |
| Windows 开发机 | `--docker-compose-code-only` 核对引擎、内容、身份、额外文件漂移。第二份文件被占用时首份已删除，报告部分失败并拒绝再次签发评审。`--module-boundary-milestones-only`、`--backup-recovery-only` 和 `--p5-uninstall-only` 通过。 |
| 客户端自动化 | 桌面 `--docker-inventory-only` 覆盖未选中在线项目时按名称确认与编辑目标失效。Android 3 个单测套件共 57 项通过，包含零引用约束和独立请求恢复。 |

下表 pass 为通过行摘录，android-report 由 Gradle 的 JUnit XML 汇总。未测试客户端实机点击、Windows Docker Engine、跨引擎引用与平台离线第 6 阶段合并执行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-481-docker-live.log | `0a3461d102e98e004c02c6a3a77a790454d8913092ec7308ce68e857d2b3124a` | [原始输出](evidence/p5-481-docker-live.txt) |
| p5-481-compose-pass.log | `eac07b180eb7c56273d75d1048021710ce35227b58cf5bce9e245a3343a28550` | [原始输出](evidence/p5-481-compose-pass.txt) |
| p5-481-desktop-pass.log | `1e7ffdf7ee00226ae6d5f399336b7cfdbaf46b511f700c95b07676bfcd26637b` | [原始输出](evidence/p5-481-desktop-pass.txt) |
| p5-481-android-report.log | `ed9e8f3b5d881040c1f35870bf652df18714fdf9d1981e133de980d65cb237af` | [原始输出](evidence/p5-481-android-report.txt) |
| p5-481-boundaries-pass.log | `d350b616b512bd1df4fbe8ad5420344e0feaa41bdc03e74d408713ead7a6491d` | [原始输出](evidence/p5-481-boundaries-pass.txt) |
| p5-481-backup-recovery.log | `6f569d96d5104b982b54ffe548431961d2477e7c2e49f86f6a67a719bbe41333` | [原始输出](evidence/p5-481-backup-recovery.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-481-docker.log | `139acfb77531ea5d3c99ae8075bfa9424091e4ebf12c38513ea4312e616c03f5` |
| p5-481-docker-desktop.log | `559b5903147b88071f63fcf860ff6e6f8a3bb59005b0a61d4b13c4eb2e8ca3c6` |
| p5-481-android.log | `8347e3a91e4d91d90424c4717953da810922fbe5c9cff56415ca7719a07d7a34` |
| p5-481-boundaries.log | `effe66be6291595ab19ee64e25bd82663d11f71537819b4e592e47eff66ecdeb` |
| p5-481-p5-uninstall.log | `27fd0fb1366948ff2ba44d553e8aee781918369b716a2437adcf627abfcc0399` |

<a id="compose-installed-454"></a>

### 第 454 轮 Linux 系统版安装后的 Compose 评审与清空

P5。生产实现 `177649af0`、`f5771cf30`，验收 `267f22189`。本次同时更改了 Core、协议与内置执行程序集，需要完整安装。Linux x64 Server `0.3.0-dev.stateless482`，SHA-256 为 `11a1d088f19239f516665f997851f6b03ae4ef61b23ec3c6ae9dd3d564ebf968`。复验入口见[部署说明](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)中的 `--compose-discard`。

| 环境 | 验收与结果 |
| --- | --- |
| Ubuntu，LinuxSystem | 在独立的 systemd-nspawn 系统内安装 Server、Helper 和 Guardian，启用 Docker 访问。隔离引擎只导入宿主缓存的 `redis:8-alpine`。临时 PAM 账户通过安装后的 HTTP 路由部署、停止、启动、重启、下线随机项目，核对进程持有的连接与每次操作回执。运行中及停止后都拒绝删源。 |
| 保留及重装 | 下线后源文件仍在，清空以 66 拒绝，三个服务 PID 不变。保留卸载完成 5 步。重装后再次拒绝清空。三份文件与操作台账的 inode 和摘要与保留卸载前一致，从已安装服务重读原下线回执。 |
| 独立删除与清空 | 原进程评审、未确认提交、跨动作评审、额外文件、同内容换文件及硬链接均未获准删除。新控制会话明确确认后，重放请求返回同一终态回执。目录中仅剩操作账本和空预览目录。新清空计划完成 6 步，程序和数据目录均移除。宿主容器 ID 与状态不变，Nginx、Squid 和 Docker 服务 PID 不变，隔离引擎无残留容器及卷。 |

前两次隔离引擎准备将宿主 OCI 索引摘要误作 VFS 配置摘要，改为从导出包提取并核对配置摘要。第三次已删除项目，测试漏计预览产生的空工作目录，补充精确目录断言后第四次全程通过。未放宽生产预检。本轮在线删除发生在平台卸载前，卸载完成的六个步骤不含 `ProcessExplicitBusinessData`。未覆盖离线第 6 阶段授权、Windows 引擎或客户端实机点击。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-482-boot4.log | `f5a88369d78003a8aaaf9121b05f3dfbe797dd9556c25a56e0ffd7bd861a9f5d` | [原始输出](evidence/p5-482-boot4.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux482.log | `3a6b643927c8bdccf5756c4cb7642fe14cc76fa5f20493c7f45bdba8bbbc40f2` |
| p5-482-boot1.log | `63de96dbcf5217dc0f55de3b5b8ce901745faca9870d58f4c124a457aa52adde` |
| p5-482-boot2.log | `1fd42e4b5968607783129c226f7825eafcf7e52380a33d8167733d2cf3e10597` |
| p5-482-boot3.log | `993fac9cb21d656cc765ff82f44bbfdd4eb16fee724defd283a71737792f5cd3` |

<a id="compose-handoff-455"></a>

### 第 455 轮 Linux 系统版 Compose 第 6 阶段交接和停服后的卷引用

P5。协议、Core 和 Linux 卸载器 `edbfc5b05`，停服后故障注入 `56c3d5ad3`。授权、Web 路由、离线协调器和安装脚本均有变更，使用完整 Linux x64 Server `0.3.0-dev.stateless483`，SHA-256 为 `1cbe46521b59f160ccedb556b6589d9edcc964aea87a2c6b1305634842142e3d`。通过 [Ubuntu 隔离引导](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)安装，使用真实 PAM 控制会话和独立引擎。

| 环境 | 验收与结果 |
| --- | --- |
| LinuxSystem 默认目录，`--compose-uninstall` | 未确认、跨用途评审、已撤销或被替换的授权、重复选择、合并清空、Docker 策略缺失和先出现项目卷均被拒绝。有效授权经 Core 停服封存，保留卸载的回执明确包含 `ProcessExplicitBusinessData` 及对应项目标识。移除原项目目录并保留同一 inode 和摘要的账本。重装拒绝重放，新清空计划通过。 |
| LinuxSystem 自定义目录，`--compose-uninstall-custom` | 启动后核对主库登记 `server/custom-compose`。单独在 Core 正常退出且 PID 已归零后创建项目卷，冻结步骤失败，回执列明第 6 阶段未执行。程序和源文件保留。撤除该卷、重启服务后旧授权失效，新授权完成指定文件移除。重装后另行清空通过。 |
| 自动化 | Windows 开发机通过 Docker HTTP 权限与操作生命周期、文件归属与账本漂移、P5 和模块边界测试。Ubuntu 的 `retained_component_checks.py` 通过 38 项隔离回归。两轮系统实测中宿主容器 ID 和状态未变，宿主 Nginx、Squid、Docker 进程 PID 未变。 |

首次默认目录用例将缺失安装策略预期为 66，实际按不可读安装状态拒绝并返回 65。修正用例后复验。下表 pass 为通过行摘录，boot 和 custom 为过滤敏感输出后的运行记录。仅验证 Linux 系统版保留数据卸载。尚未覆盖 Windows 引擎、桌面和移动端的卸载授权交接、删除过程中断电与跨引擎引用。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-483-boot2.log | `56ae0e1e3c83cfc2892f0f3413fcfba0c34995747b22dfdcf85a136894686c59` | [原始输出](evidence/p5-483-boot2.txt) |
| p5-483-custom1.log | `c2aa4b2c5014ebf30b8baa3c4154c03adbbb3315ece4327dee64b02b02954d24` | [原始输出](evidence/p5-483-custom1.txt) |
| p5-483-component.log | `f729ec17efe7fba644774f9b492969a5fbbd9f727ea5a6c7d609d78788477887` | [原始输出](evidence/p5-483-component.txt) |
| p5-483-compose-pass.log | `c8445c38a9ce09662ad5e3e9f0fcca382494c2c9043ad0aec660587a1c4a61b9` | [原始输出](evidence/p5-483-compose-pass.txt) |
| p5-483-uninstall-pass.log | `27fd0fb1366948ff2ba44d553e8aee781918369b716a2437adcf627abfcc0399` | [原始输出](evidence/p5-483-uninstall-pass.txt) |
| p5-483-boundaries-pass.log | `d350b616b512bd1df4fbe8ad5420344e0feaa41bdc03e74d408713ead7a6491d` | [原始输出](evidence/p5-483-boundaries-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux483.log | `de0271ee862e70a7abc639e8367fdd058c8d79e7e54b9e3006a3a83f29c909e6` |
| p5-483-boot1.log | `c5a2956086717ca315fd400c642657a10b0ff1dc8f8e08d7295dd87132aeb1cb` |
| p5-483-docker2.log | `662dbea86603455a136adf99131ee704108951c4c06a1b6f80af2b21c25229de` |
| p5-483-p5-uninstall.log | `27fd0fb1366948ff2ba44d553e8aee781918369b716a2437adcf627abfcc0399` |
| p5-483-module-boundary-milestones.log | `d9fc9ba16165c708c4a4779c0a9946bb28f6a4175f5a1eb28308c173d0d6eb14` |

<a id="compose-clients-456"></a>

### 第 456 轮 Compose 卸载授权双端接入

P5。桌面 `fd88442a8`，Android `d8fdce4e8`。服务端安装与停服后执行证据见[第 455 轮](#compose-handoff-455)。本轮仅核验客户端代码和模拟 HTTP 交互。

| 环境 | 验收与结果 |
| --- | --- |
| Windows 桌面 | `--docker-inventory-only` 通过。模拟传输核对权限、原登录连接、POST 请求体和禁止缓存。视图模型覆盖改名再改回、项目摘要或计划不符、过期、关闭后撤销、签发和撤销响应丢失。 |
| Android 隔离构建 | `ComposeUninstallTest`、`DockerViewModelTest`、`DockerComposeRecoveryTest`、`DeploymentHttpTest` 合计 54 项通过。回环 HTTP 服务验证授权和撤销参数、响应保护和撤销状态码。视图模型覆盖切换登录、暂停、延迟签发、超时清除和不明结果。仪器测试源码编译通过。 |

下表 desktop-pass 为测试通过行摘录，android-report 由 Gradle 的 JUnit XML 汇总。未计入设备点按、跨机交接或新增安装模式。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-484-desktop-pass.log | `1b560cf158480c9a190364e7a0177f2c12bd2c4c1b6f9b94251976d1324c6362` | [原始输出](evidence/p5-484-desktop-pass.txt) |
| p5-484-android-report.log | `a5f935a9c10c40d1ee987e0930ac83476cbdaa9e6827b2aeac3340133481010e` | [原始输出](evidence/p5-484-android-report.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-484-docker-desktop.log | `c8eb1a76becdd730a11180195784c49cd4757a435e1249b7c9613e03493edd49` |
| p5-484-android.log | `7c64878535f8cc7ee2ef6555e6f123c2dd7fe85f6ee188dfc88603c2771501b8` |

<a id="compose-android-457"></a>

### 第 457 轮 Android Compose 卸载授权取消、关闭与退后台

P5。客户端和仪器测试 `262833eb0`。按[移动端验证要求](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)在只读 API 36 手机模拟器运行隔离调试包。首次点按发现成功撤销仍弹错误框，已改为行内提示。回归另发现底层项目名与新建弹窗同名，已区分字段并限定弹窗测试的查找范围。

| 范围 | 最终结果 |
| --- | --- |
| 仪器测试 | `DockerRefreshFlowTest` 14 项及 `DockerConfirmationLifecycleTest` 4 项全部通过。输入已下线的项目名，取消时未签发。再次确认后默认隐藏，显式显示后文本语义树仍不包含授权码。主动关闭、Activity 进入 STARTED 后恢复分别只撤销一次，均清除弹窗并显示成功提示。 |
| 本地回归 | 第 456 轮的 4 组 Android 单元测试共 54 项再次通过。 |

下表 avd-checks 附两个 APK 的 SHA-256 和仪器输出，android-report 汇总 Gradle 的 JUnit XML。使用测试网关，未验证实体设备、Linux 系统版跨机交接或杀进程后的撤销。模拟器已关闭。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-485-avd-checks.log | `7fcff42582c3a3de6b0dd444d0765a5ff14036a9343449727268d0ab4e325e6f` | [原始输出](evidence/p5-485-avd-checks.txt) |
| p5-485-android-report.log | `a5f935a9c10c40d1ee987e0930ac83476cbdaa9e6827b2aeac3340133481010e` | [原始输出](evidence/p5-485-android-report.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-485-avd-final.log | `bca79beda99eb57a307161e4f6b142d61ce7225e55dd50c669b607a391e1f909` |
| p5-485-final-apk.log | `85d38565085d63ba41d837a92703fd121ff6b4e2d1fb73bfeec2782d99b7d010` |

<a id="compose-cross-host-458"></a>

### 第 458 轮 桌面和 Android 向 Linux 系统版交接 Compose 卸载授权

P5。时间边界修正 `fc896ed48`，桌面弹窗验收 `1c834d023`，跨机引导 `d48238c94`。使用[客户端交接驱动](../../Tests/Deployment/linux_uninstall_clients.py)和[隔离引导](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)。两次在 Ubuntu 临时 systemd 实例内从零安装 Linux x64 Server `0.3.0-dev.stateless483`，SHA-256 为 `1cbe46521b59f160ccedb556b6589d9edcc964aea87a2c6b1305634842142e3d`。本轮修改客户端与验收脚本。复用第 455 轮完整包是为了重走安装、停服与重装，不涉及模块替换。

| 范围 | 验收与结果 |
| --- | --- |
| 时钟边界 | Android 首次实测收到评审 HTTP 200 但拒绝显示。模拟器时钟落后约 1 秒。新增用例在服务端到期时间为本机当前秒加 302 秒时复现。双端保留原凭据并接受最多 5 秒正向偏差，本机期限仍封顶 5 分钟。桌面 `--docker-inventory-only` 通过，Android 4 组单测共 55 项通过。 |
| Windows 开发机到 Ubuntu | 通过回环 SSH 通道使用桌面认证、权限层和实际项目清单，自动确认指定名称，检查 Avalonia 授权控件初始为空、按需显示、关闭清除。首次关闭撤销成功。第二次从控件取码，等卸载完成后关闭，显示撤销结果未知。使用测试窗口和程序化确认，未人工操作完整桌面。 |
| Android 到 Ubuntu | 只读 API 36 手机模拟器，隔离调试包执行 `ComposeHandoffReviewTest.linuxSystem`，使用 PAM 控制会话和真实仓库。输入已下线项目名，核对计划、确认、主动撤销、重新签发和显式显示。第二次保留授权弹窗到第 6 阶段执行完，停服后关闭并提示撤销结果未知。 |
| 两次 LinuxSystem | 独立 Docker 引擎、默认目录。保留卸载和重装后源文件仍在。拒绝已撤销授权、重复选项、合并清空、缺少 Docker 策略和新项目卷。有效授权的卸载回执含 `ProcessExplicitBusinessData` 和对应项目摘要。三份源文件移除，重装后安装身份、台账文件身份和摘要保持，旧码重放被拒，最终清空成功。宿主 Nginx、Squid 和 Docker 保持运行且进程号不变，宿主容器标识和状态未变。 |

下表含两次引导输出、桌面测试通过行、Android JUnit XML 汇总和客户端二进制摘要。未覆盖实体移动端、其他引擎、Windows 服务端或自定义目录跨机交接。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-487-desktop.log | `284fd1d7a8dad730b6c36c02117b593a8d6bb4bda1c7689f5189669de3326c76` | [原始输出](evidence/p5-487-desktop.txt) |
| p5-487-android.log | `28fb6bbd43974e68963dcee721ff88d37a56e8cc666e3f16d667239f09cd9cb5` | [原始输出](evidence/p5-487-android.txt) |
| p5-487-desktop-pass.log | `8ed69c990a5d0a1c15f079864df3cda096898bc239e9eaf10b946fa4a1b12ff9` | [原始输出](evidence/p5-487-desktop-pass.txt) |
| p5-487-android-report.log | `88bf630458964aa8f335aff2681ccd4f4adf5ba7c11707368c25b246297fbcfb` | [原始输出](evidence/p5-487-android-report.txt) |
| p5-487-builds.log | `63ff17512499bc897eeb6f3890a527afe76f2d872fef82603062e4da9fc0c1f8` | [原始输出](evidence/p5-487-builds.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-487-fix-docker-desktop.log | `6e197a252323c5fed9a3cd97b14d7067480d096fcf4b9ebd220f339e61c32b31` |
| p5-486-clock-after.log | `7b777f8a8e71c00e8f59cdf2672dd2f20f48e17f0639a1317efb5b1fa06281cc` |

<a id="backup-linux-clients-459"></a>

### 第 459 轮 双端向 Linux 系统版交接单份定义备份

P5。客户端 `8cb2b7eca`、[隔离引导与交接驱动](../../Tests/Deployment/linux_uninstall_clients.py) `5d13f5640`、同一应用多份备份选择 `a6b8c14b0`。按[验收说明](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)在 Ubuntu 临时 systemd 实例使用完整 Linux x64 Server `0.3.0-dev.stateless483`，SHA-256 为 `1cbe46521b59f160ccedb556b6589d9edcc964aea87a2c6b1305634842142e3d`。验收覆盖安装、停服与原身份重装，未更换模块或生产二进制。

| 环境与模式 | 结果 |
| --- | --- |
| Windows 开发机 → LinuxSystem | `--backup-desktop` 和 `--backup-custom-desktop` 各自从空安装开始。桌面认证、权限层和视图模型核对应用与备份 ID。自动确认后关闭第一份授权并复核撤销，再次签发时从实际弹窗取码，等停服删除完成后关闭。 |
| Android → LinuxSystem | `--backup-android` 和 `--backup-custom-android` 分别通过。只读 API 36 模拟器使用隔离调试包、真实 PAM 会话和备份编辑页面。检查列表、确认完整备份 ID、主动撤销、重新签发、显式显示，保留弹窗至卸载完成。双端停服后均提示撤销状态未知。 |
| 四次 LinuxSystem | 先撤销准备脚本的授权并退出登录。平台清空、已撤销授权、合并清空或密文被更改均在停服前遭拒。客户端交接后，卸载回执第 6 阶段的目标为指定备份。重装未配置恢复密钥。验证安装身份不变、原计划不能重放、原应用仍可读、目标已消失，按客户端签发的计划号查到清理完成的回执。 |
| 已登记自定义目录 | 每次保留同一应用的两份已验证备份，选择较早一份。卸载后和无恢复密钥重装后核对另一份密文的文件身份与逐字节内容。原清单保持不变，备份列表只列出这一份备份。 |
| 共用驱动回归 | Android 另跑 Compose 交接。核对源文件删除、台账保留、重放拒绝和最终清空。五次引导中宿主 Nginx、Squid、Docker 进程号未变。 |

下表 488 对应默认目录客户端构建，489 对应支持多份选择的构建。两个 custom 日志及 Compose 回归使用后者。builds 包含 APK 与桌面程序集摘要和 Android 单测汇总，backup-pass 是桌面 `--deployments-only` 通过行摘录。未实测实体移动端、Windows 个人版或物理断电。本轮针对 Linux 的引导未重新执行 Windows 系统版交接。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-488-desktop.log | `6c54bd82a906d8c93f30736ab8450a5291677b89af19b6e9a11570a2a2783937` | [原始输出](evidence/p5-488-desktop.txt) |
| p5-488-android.log | `05ffba50f8239f53f6e32220df2ef5efeb3fee53bf5ce3b604455e1ffbf7f1d7` | [原始输出](evidence/p5-488-android.txt) |
| p5-488-custom-desktop.log | `b8e923047eda26c94161d5576daea4c5540ac78e81cc6778bc17930d04d1de02` | [原始输出](evidence/p5-488-custom-desktop.txt) |
| p5-488-custom-android.log | `aeefe751b27ae3fe598b0e16aeffb63746a311d1b76d241b9db4874220fbf16b` | [原始输出](evidence/p5-488-custom-android.txt) |
| p5-488-compose-android.log | `3cc3de5ce46a5af1b556e65a7e3def224cb4b4620abcbbbf195d8d6252876dee` | [原始输出](evidence/p5-488-compose-android.txt) |
| p5-488-builds.log | `717ee297c1f6982c5a5b4f91628cc7099c9414d3abc9ed6a8d2730df8053711f` | [原始输出](evidence/p5-488-builds.txt) |
| p5-489-builds.log | `c14d2d36018acdfd943c88659da664f6d048178975d2acef6dcc82c123af3a90` | [原始输出](evidence/p5-489-builds.txt) |
| p5-488-backup-pass.log | `aa9ed9f23283ce715c0c3b1e05efce56ca8a2a5bac760acf8d67285089c75ddf` | [原始输出](evidence/p5-488-backup-pass.txt) |
| p5-489-backup-pass.log | `aa9ed9f23283ce715c0c3b1e05efce56ca8a2a5bac760acf8d67285089c75ddf` | [原始输出](evidence/p5-489-backup-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-488-apk.log | `a9092d219b02449dd75416a3230720b57451f5c6a75df429037610b944bdb29a` |
| p5-489-apk.log | `e3d289da094b71b3e71f5cd7177614a0352a3357fe7f400add82396f171aae87` |
| p5-488-backup-desktop.log | `fe0e2b2c5f8bfb84655015d1da575b3a926151c1ad25e4b34d51226c4b407f15` |
| p5-489-backup-desktop.log | `580f0b9a84e7f8de9e36640a66074c66a28b1524a0be1648c0ed36b512c0eb43` |

<a id="tunnel-post-460"></a>

### 第 460 轮 隧道卸载撤销与 Android 单项授权

P5。协议、Server 和桌面端 `a7a72bac6`，Android 入口 `aad123f0d`。因共享契约及 Core 路由变更，使用完整 Linux x64 Server `0.3.0-dev.stateless490`，SHA-256 为 `d574df5e575def1ee44ee5e58dd106f056b6462084b887a65264542d1cc3f694`。在 Ubuntu 临时 systemd 实例按[安装验收流程](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)执行两次 `--tunnel-uninstall`。

| 环境与模式 | 结果 |
| --- | --- |
| LinuxSystem | [认证检查](../../Tests/Deployment/linux_system_authenticated.py)验证评审、签发、撤销三项 POST 的响应头。撤销码只在 JSON 正文。畸形码和带查询的请求返回 400，首次撤销 204，重复撤销 404。评审用途串用、签发重放以及非空档案均被拒绝。 |
| LinuxSystem 卸载与重装 | 两条定义与书签、代理数据一起交接。重复或漏选使预检失败。保留卸载后原身份重装，核对两个操作回执和原令牌摘要。随后授权空档案并清空卸载。第二轮输出保留了脱敏的令牌摘要比对结论。宿主 Nginx、Squid、Docker 结束时仍在运行且进程号不变，已移除临时上传目录。 |
| 本地自动化 | Server 的 FRPC 与 P5 测试、桌面 `--tunnels-scope-only`、Android 四组共 20 项单元测试通过。包含拒绝缺失保护头、请求体与记录绑定、关闭和签发竞态、撤销回包丢失、权限及会话变化。Android 设备测试仅完成编译，使用 [Android 操作说明](../../Client/RelaxKonOS.Client.Android/docs/features/Tunnels.md#在系统版-server-卸载时删除一条记录)复验时需另记设备和主机。 |

本轮 Linux 实例通过脚本调用生产接口，未覆盖两客户端向主机交接、WindowsSystem 新版接口或两种个人版的拒绝路径。以下本地专项日志取通过行，Android 摘要取自 Gradle JUnit XML。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-490-desktop-pass.log | `828addeabf1bca7594b2d9fb1566baa083aa44400da69d58f510bb4e920e03ac` | [原始输出](evidence/p5-490-desktop-pass.txt) |
| p5-490-android-report.log | `2ab7b2f8df6398c199bec6f06f5423872aac696bc744eba1559116c75acf2fe7` | [原始输出](evidence/p5-490-android-report.txt) |
| p5-490-frpc-pass.log | `87a5e347f8c240acf603fe11e88a35d93f43306ec9b1f2a7bd1044b46f3f39c8` | [原始输出](evidence/p5-490-frpc-pass.txt) |
| p5-490-uninstall-pass.log | `27fd0fb1366948ff2ba44d553e8aee781918369b716a2437adcf627abfcc0399` | [原始输出](evidence/p5-490-uninstall-pass.txt) |
| p5-490-tunnel.log | `9e6a05b0d6dd263fa2b6ca670e37a7c9fb24e724a3c699c5f86ea25e88f71084` | [原始输出](evidence/p5-490-tunnel.txt) |
| p5-490-tunnel-repeat.log | `62fe846c9ca155555c350eb48045949bbee4c9bcb9897369bfda33209c65345a` | [原始输出](evidence/p5-490-tunnel-repeat.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-490-tunnel-desktop.log | `86e37c8c201efabe331a852685f0076cbc3ad922ebc704cbe375c2975424e73f` |
| p5-490-android.log | `50bc34c96ebb5c78359cd8735ab5cd024c72b48c8a8fc23506e85d0dc7da07d3` |
| p5-490-frpc.log | `d532bfce1c1338dffaaf2d087797bf2cc4ba32d48e8d14881f7fde5feb25856f` |
| p5-490-uninstall.log | `27fd0fb1366948ff2ba44d553e8aee781918369b716a2437adcf627abfcc0399` |

<a id="tunnel-android-461"></a>

### 第 461 轮 Android 向 Linux 系统版交接单条隧道记录

P5。Android 客户端及设备测试 `b0e375233`，[Linux 卸载驱动](../../Tests/Deployment/linux_uninstall_clients.py) `08eff3853`。按[隔离验收说明](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)运行。API 36 只读手机模拟器通过 SSH 回环转发访问 Ubuntu 临时 systemd 实例。复用第 460 轮的 Linux x64 Server `0.3.0-dev.stateless490`，SHA-256 为 `d574df5e575def1ee44ee5e58dd106f056b6462084b887a65264542d1cc3f694`。本轮只改 Android 和验收程序。分别从空安装验证完整卸载、原安装身份重装和清空。

首次定义验收的主机检查通过，Android 仪器测试退出失败，该次不计通过。主线程订阅会话时立即收到当前用户，访问尚未初始化的授权状态触发空指针异常。调整初始化顺序，要求测试先观察到首次会话再操作。重建两个 APK 后从头复验。

| 场景 | 结果 |
| --- | --- |
| 两次 Android → LinuxSystem | 准备会话退出后使用真实 PAM 登录。确认首次签发和主动撤销，再次签发的操作编号和授权码均不同。撤销码和有漏选项的清空请求在停服前遭拒，Core、Guardian 和 Helper 进程号未变。第二份授权保留至第 6 阶段执行完毕，关闭后报告撤销结果未知。 |
| `--tunnel-definition-android` | 两条定义中选一条。仅目标进入第 6 阶段，保留同档案另一条定义和原档案令牌。 |
| `--tunnel-profile-android` | 两个空档案中选择一个。所选档案和对应密文一起删除，另一档案保留。 |
| 两次重装 | 保留令牌密文逐字节相同。重装后拒绝重放，按移动端操作编号读回目标、类别及修订，核对剩余记录 ID 与原令牌摘要。另行在线删除保留记录后清空。宿主 Nginx、Squid、Docker 结束时仍在运行且进程号未变。 |

另验 20 项单元测试，以及令牌编辑和安装确认两个暂停场景。已清理私有交接目录、上传目录和临时模拟器。未覆盖实体手机、Windows 主机的移动端授权或个人版。设备操作要求见 [Android 验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#隧道定义和空档案卸载交接)。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-491-definition-fixed.log | `d58391b055e0a64cc81e6850f73c9fee7a6f5a1377a7b82c7027c68d3b2bfd59` | [原始输出](evidence/p5-491-definition-fixed.txt) |
| p5-491-profile.log | `5fa3f06c56ed6071fe9ca18e950f6b76fc0ae8297777f6a0cc135e100afe2c2f` | [原始输出](evidence/p5-491-profile.txt) |
| p5-491-android-report.log | `2ab7b2f8df6398c199bec6f06f5423872aac696bc744eba1559116c75acf2fe7` | [原始输出](evidence/p5-491-android-report.txt) |
| p5-491-pause.log | `f008848c9cccd6804b816834ccc9acb0072c7548f564fbe86c2870c431fd85d6` | [原始输出](evidence/p5-491-pause.txt) |
| p5-491-builds.log | `34d0c5649b12a7c30ea216cb680ea9a553023261777aadb530a5d85bcd8c144b` | [原始输出](evidence/p5-491-builds.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-491-fixed-apk.log | `fc679bfc7bcff1121c62a7745160315531f782cb31358e27bb4e8f5c6d9af137` |
| p5-491-definition-1.log | `e0b19d21062c382836b03e95a38d9d8e600011b500e794768adc2183d382d4df` |

<a id="tunnel-windows-462"></a>

### 第 462 轮 Windows 系统版隧道交接与 Linux 个人版权限拒绝

P5。Windows 验收及移动端用例 `57d0d04e1`，[共用驱动](../../Tests/Deployment/android_system_handoff.py) `4211c7962`，生产代码沿用 `a7a72bac6`、`aad123f0d` 和 `b0e375233`。按[隔离验收说明](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)使用 Windows 11 Home 虚拟机及只读 Android API 36 模拟器。第 460 轮改动涉及共享契约和 Core，Windows 使用完整 x64 Server `0.3.0-dev.stateless492`，SHA-256 为 `394c33350a9ed6cdd16fafc7a6c763dc8178b7c67e17368dfff5bc9c06a34869`，解包后逐项校验 1,434 个文件。Linux 个人版使用第 460 轮的 Linux x64 Server `0.3.0-dev.stateless490`，SHA-256 为 `d574df5e575def1ee44ee5e58dd106f056b6462084b887a65264542d1cc3f694`。

| 环境与模式 | 结果 |
| --- | --- |
| WindowsSystem 接口 | `-ExerciseTunnelUninstallOnly` 两次确认响应禁止缓存和发送来源。带查询的撤销请求返回 400，正常撤销 204，重复撤销 404，原评审重新签发 409。书签和定义按顺序删除，重装核对两类回执及原令牌。第二次选择书签和空档案完成清空。 |
| WindowsSystem 桌面 | `-ExerciseTunnelDesktopOnly` 自包含桌面程序通过实际 SDK 和弹窗交接，验证反向选择顺序和隐藏授权码。保留卸载后读到两份档案回执，列表为空。清空场景再次通过。 |
| Android → WindowsSystem | `--kind tunnel-definition` 选同档案两条定义中的一条，`--kind tunnel-profile` 选两个空档案之一。两次均使用独立临时普通账号，先注销准备会话，再从 Android 登录。撤销码和漏选记录的清空请求在停服前被拒。第 6 阶段只提交指定记录，停服后均只剩预期档案的一份密文且内容不变。按原身份重装后拒绝重放，按移动端操作编号核对目标和修订，查验未选记录与原令牌，在线清理剩余记录后清空。 |
| Android → WindowsSystem 备份回归 | `--kind backup` 通过实际确认窗口签发、撤销并重新授权。第 6 阶段删除指定密文，重装核对计划回执和源应用，完成隔离数据交接及清空。 |
| LinuxUser | Ubuntu 临时 HOME 和独立 XDG 目录，未启用 Guardian。`false --bookmark-uninstall` 的三次 PAM 登录均验证隧道评审、签发、POST 撤销返回 403 和主机权限拒绝类型。注销阻止执行，新的书签卸载及重装回执、最终清空均通过。 |

归档的验收输出不含授权码。Windows 已检查服务、账号、用户目录、安装及数据目录清理，移除专用上传目录并关闭临时模拟器。本轮未覆盖 Windows 个人版的桌面 UAC 和实体移动设备。 接口与桌面日志的仓库副本仅取通过行，完整本地输出摘要列在下表。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-490-tunnel-user.log | `199882d45c822caf2588ee5c3b3d2971011768d3092a908032c1d35b3177d081` | [原始输出](evidence/p5-490-tunnel-user.txt) |
| p5-492-windows-api-pass.log | `3a9fca16e3d7402da2cdacf6fd86031db187944598e07e2906f256caeba69f92` | [原始输出](evidence/p5-492-windows-api-pass.txt) |
| p5-492-windows-desktop-pass.log | `f99220234b3c6008b1ccd7460b092765fb91d01e7737ddcaa9123d6a30eab747` | [原始输出](evidence/p5-492-windows-desktop-pass.txt) |
| p5-492-android-definition.log | `7cd587128a45d4716547d61c51961ff3e2d716bd3873cfb24e358f1976db7fa1` | [原始输出](evidence/p5-492-android-definition.txt) |
| p5-492-android-profile.log | `00018ce3b87925e80e2b4c7c237f1bb8e9dd86a73bd2b86a93bbf026e6dda7f5` | [原始输出](evidence/p5-492-android-profile.txt) |
| p5-492-android-backup.log | `0ee5f8565aece34785ff9b12d54c2a1ab5a82d83d42471d3298db6a61d2ae1c8` | [原始输出](evidence/p5-492-android-backup.txt) |
| p5-492-builds.log | `c2f1d8150013903098ce7d03193fd0cb5759d9e05018d9e01c3d054da1a8c87c` | [原始输出](evidence/p5-492-builds.txt) |
| p5-492-clean.log | `740d07baae092fc7784ced3f2ef0bab9ceeeb44617e3c8c528d802cd84d9552a` | [原始输出](evidence/p5-492-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-win492.log | `2ca20ef080908f6135f35d9ae80f43f8183d1d33698ea6dcffde7837dd5e1920` |
| p5-492-publish.log | `18b4c967d4719e16ccd2375912055ddc8b5d9afc769952f1967d41f5e4865084` |
| p5-492-apk.log | `63297c47aa9f600fea63aeebfc7b074327d292bdf9360a6fd27e1f911ffc116c` |
| p5-492-windows-api.log | `f10e44e459ccdb196b5941c5f46a3f5929b5f09e30232ecc8f46e77ac39204f2` |
| p5-492-windows-desktop.log | `a0e9fc710f26161ad9294a06c9e6fc4995c6188e14ea54d4f585be8225996daf` |

<a id="revocation-post-463"></a>

### 第 463 轮 书签、代理和单份备份的授权撤销

P5。生产接口、客户端、验收驱动和文档 `ed26241d4`。因共享协议、Core 路由和离线授权校验共同变更，使用完整 Linux x64 Server `0.3.0-dev.stateless493`，SHA-256 为 `a79c8d663a1e7d6068f0a04482968ba96c7a3648dec89c376252af15368cbcad`。按[验收流程](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)验证[固定路径 POST 撤销](../architecture/RelaxKonOS.Protocol.md#平台卸载授权撤销)。授权码只通过 JSON 正文提交，保留原安装、控制会话和目标范围约束。

| 环境与模式 | 结果 |
| --- | --- |
| Ubuntu LinuxSystem | 临时 systemd 实例运行 `--tunnel-uninstall`。书签、代理档案和订阅均验证错误格式、错误类别、查询参数、多余字段返回 400，撤销成功 204，重复撤销 404。评审、签发及撤销成功响应验证禁止缓存和发送来源。与隧道组合保留卸载后重装，核对书签和两份代理回执，再清空。 |
| Ubuntu LinuxUser | 独立 HOME 和 XDG 目录运行 `false --bookmark-uninstall`。三次 PAM 登录验证书签撤销成功、拒绝查询和重放，代理撤销受主机模式限制返回 403。注销中止、保留卸载、重装回执和最终清空均通过。 |
| 桌面 → LinuxSystem | `--backup-desktop` 通过真实控制会话在默认目录撤销一份备份授权并重新签发。主机验证畸形请求和重复撤销，停服前拒绝已撤销授权、与清空组合和密文漂移。第 6 阶段移除所选对象，原身份重装后核对回执和源应用。 |
| Android → LinuxSystem | `--backup-custom-android` 在只读 API 36 模拟器通过相同拒绝及回执检查。选择已登记目录中两份备份的较早一份。重装后不使用恢复密钥，核对未选密文、文件身份、清单和列表。两端均在完成交接后关闭窗口，显示撤销结果未知。 |

本机验证桌面书签、代理、备份、隧道和网络诊断，Server 的 FRPC 与 P5 专项，以及 Android 的三组 34 项单元测试。专项通过行及 Gradle XML 摘要随仓库保存。宿主 Nginx、Squid 和 Docker 结束时运行且进程号未变，已移除临时上传目录并关闭模拟器。Windows 492 版早于本次接口变更，尚未复验新的三类撤销接口。未覆盖实体手机。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-493-mixed.log | `161af9199fb25e3bfdbe09caef575d26dcc27c8f46bfe42c5af92c80c680ea66` | [原始输出](evidence/p5-493-mixed.txt) |
| p5-493-personal.log | `ed8b5531f32f07a15d77245c7fc0ac36066dd5b9bac90c177cd6100f4071d0cd` | [原始输出](evidence/p5-493-personal.txt) |
| p5-493-desktop.log | `54be10b262721712adc0ae7467a21b8eab79a15ca857c53d1a5403402975e254` | [原始输出](evidence/p5-493-desktop.txt) |
| p5-493-mobile.log | `0f88652b3cfe5ad0aac7b558b0d6187e7f6826db189901354b3c9d7acb8d896a` | [原始输出](evidence/p5-493-mobile.txt) |
| p5-493-checks.log | `e59dc96df960ca50eb94f73c75fb98041bf0f7828874eba214dbd8e9782e015e` | [原始输出](evidence/p5-493-checks.txt) |
| p5-493-android-report.log | `9bf09491f1901e5abfd930bc6a6e439b8a096091c8cd548402a0162db9be987b` | [原始输出](evidence/p5-493-android-report.txt) |
| p5-493-builds.log | `ba37029305141e9f8dca603788d131db30ae3eff6609b814931c813d2c9ac2f3` | [原始输出](evidence/p5-493-builds.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| build-linux493.log | `000be7fb24401d620dcf6ecd2243b1301408a71a01412b2a442c9ef3676a899e` |
| p5-493-browser-capability.log | `5fc24827bf08681ae78ba1f8a97897b405f89bb1b1213e464d42702655f79920` |
| p5-493-proxy.log | `68e2e8cd39a0a78b97d180ce9a6b0cf1d0bee0c69d5652dc176b81504b12c4ba` |
| p5-493-deployments.log | `0f6709bb4516e62c11ffb4a57919b745122fab2500589b506798391ef85422ea` |
| p5-493-tunnels-scope.log | `9a395f55f1b883f17fe6834c62a6fbef80dac9ac667b6640c637730ef5f12910` |
| p5-493-network-inspector.log | `f33bd1b891c3b537fec9448ea016356d58ea0ead0c8004c2d4566f4fe4401968` |
| p5-493-uninstall.log | `27fd0fb1366948ff2ba44d553e8aee781918369b716a2437adcf627abfcc0399` |
| p5-493-frpc.log | `17cf49397d45c20dd3cfa074d54d41e08f62494e5dd90e4d724d38633a44f923` |
| p5-493-android.log | `bb9d1f84c4068b22406c303d176fd00c288db20ee14a1b0c57b5b2d81999f3cd` |

<a id="proxy-android-464"></a>

### 第 464 轮 Android 向 Linux 系统版交接代理组合

P5。接口和仓库 `3425579f8`，生产交互与单测 `812f6a8d4`，[跨机驱动](../../Tests/Deployment/linux_uninstall_clients.py)与验收 `0f29291b4`。服务端未改，复用第 463 轮 Linux x64 Server `0.3.0-dev.stateless493`，SHA-256 为 `a79c8d663a1e7d6068f0a04482968ba96c7a3648dec89c376252af15368cbcad`。在 Ubuntu 私有 systemd 实例运行 `--proxy-android`，使用只读 API 36 模拟器和[隔离应用](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#代理档案和失联订阅卸载交接)。

| 环境与模式 | 结果 |
| --- | --- |
| Android 专项 | 4 个测试类 63 项通过。覆盖响应防缓存头、过期和错配、旧交互、部分签发、迟到应答、首项撤销失败后继续撤销、最早过期。 |
| Android → LinuxSystem | 通过 HTTP 建立两个停用档案，单独注入一条失联订阅占位记录，不下载内容。注销准备会话后用 PAM 登录，先取消，再签发两码、关闭撤销并重新签发。两枚撤销码各自被拒，漏选档案时清空被拒，三个进程 PID 不变。保持窗口至第 6 阶段完成，停服后关闭提示撤销结果未知。 |
| LinuxSystem 重装 | 先失联订阅、后目标档案，各自按顺序写入开始和成功审计。原身份重装、拒绝重放、按移动端计划号查两份回执、未选档案保留均通过。剩余档案单独在线删除。 |
| LinuxSystem 清空受阻 | 首轮最后清空返回 66。业务预检通过，进入移动端流程前不存在的 `managed-mihomo` 目录已有 Helper 安装台账。复验普通清空和附带 Mihomo 检查的清空均在停服前拒绝。保留卸载后原台账 inode 和摘要不变。该版本未通过无残留清空，隔离实例由引导程序回收。 |

宿主 Nginx、Squid、Docker 保持运行且 PID 不变。未覆盖实体 Android 设备、Windows 代理移动端交接或个人版。本轮记录保留卸载和清空保护，未将隔离实例回收计作产品清空。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-494-retention.log | `490b6bf4599c2be4361b8a934bf6d21c3d58bb169c2a9afa78bdb8166c4e7dcf` | [原始输出](evidence/p5-494-retention.txt) |
| p5-494-android-report.log | `0e36e7e4cebc2f292a527f02e488ea7988af2701552d60f7b8d521b4798aa45d` | [原始输出](evidence/p5-494-android-report.txt) |
| p5-494-builds.log | `d9c249554553104350aad87f9b718930a7e00105c876d058e5f8b6b8f0f327e1` | [原始输出](evidence/p5-494-builds.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-494-android.log | `4a840ad14147fca32ae4d052da4305ba521f6be9ce38c516a3b98eabb14fb268` |
| p5-494-client.log | `f3c7421ca55ce21275a886b8fb6d22685eda9af38baa9c707571a2eed8b17c70` |
| p5-494-proxy.log | `152d20c986f58ee7649d275f271823ec68e6b7321f9f778c6a3edf97cb04b665` |
| p5-494-reason.log | `d5c7a94f37107f7f8251690fd164b3dd340ced66e25ec0f3c82e6c56e95ef635` |

<a id="proxy-inventory-465"></a>

### 第 465 轮 Mihomo 只读观测和 Linux 清空复验

P5。[第 464 轮](#proxy-android-464)的清空阻塞已在空主机复验解决。生产和专项测试 `c621b5107`，双场景驱动 `62244f65e`。因修改 Server 代理状态读取和独立 Helper 资源观测，使用完整 Linux x64 Server `0.3.0-dev.stateless495`，SHA-256 为 `52ed00ddf47be67eec693784bb3f9ca09049375f2dd44022551c92a6d6a5a053`。沿用第 464 轮的隔离 Android API 36 应用和 Ubuntu 私有 systemd 环境，每次从全新实例开始。流程见[部署验收](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)。

| 模式 | 实测 |
| --- | --- |
| LinuxSystem 空主机 | `--proxy-android` 普通概览和资源查询、撤销和重新授权均未生成 `managed-mihomo`。第 6 阶段按先订阅后档案的顺序提交。按原身份重装，核对两份回执和剩余档案，单独删除剩余档案后执行六步清空，程序和数据目录均消失。 |
| LinuxSystem 已登记 | `--proxy-retained-android` 先从安装管理取得安装身份，无需下载或实际安装 Mihomo。台账 inode 和摘要在交接、重装和最后保留卸载后相同。普通清空及附带组件检查的清空均在停服前返回 66。 |
| 两场共同检查 | 两码分别撤销后拒绝使用，未选相邻档案时拒绝清空，三个服务 PID 不变。重装后拒绝批次重放。客户端在停服后提示撤销结果未知。宿主 Nginx、Squid、Docker 保持运行和原 PID。 |
| 专项 | Ubuntu 普通用户运行 `runtime-mihomo-resources` 共 22 项通过。测试包 SHA-256 为 `6bf18f2a62d3954adfb8a4c0d7433cba37b482c21f668637d297a53dae069528`。Windows 本机受管运行时测试集退出 0，摘录非空套件，含 61 项 Mihomo HTTP 检查。该主机缺少进程级 CA 覆盖能力，跳过下载代理的可信传输探测。 |

本轮范围为未登记或已登记且无实际运行时的 Linux 系统版。没有验证已运行的第三方进程、实体手机或 Windows 个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-495-clean.log | `112558bd41e4aedad5ee46c2a96897d8734f14202a6be07d507bcdb0485ac597` | [原始输出](evidence/p5-495-clean.txt) |
| p5-495-registered.log | `4bf3fa5b7939fbf783483874b6de9a38c601dd1ddce168760192bdc10c1e0d83` | [原始输出](evidence/p5-495-registered.txt) |
| p5-495-resource.log | `07734ec7f4fd851cbba94087bb8a542fd0fe5237223beb6b353985a70c1b32fe` | [原始输出](evidence/p5-495-resource.txt) |
| p5-495-managed-summary.log | `5ac8a60d0e9d042e2e5fb2f752c55e6c5607798871f7f6411500a85ce280a725` | [原始输出](evidence/p5-495-managed-summary.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-495-release.log | `2aac3277f9ada4581f8c27218e5f18f9d062895684e137b28b7a4c3c28d4f68b` |
| p5-495-mr-publish.log | `d22ccd4aa6fda1c97d591c6d5d0f6db00c9ababd040b61530a8754cd5791185a` |
| p5-495-managed.log | `8ba6bd171d434feb114e7a0d6965839e330e48394d7efa8ebde7a3eb6f1b6e95` |

<a id="windows-revocation-466"></a>

### 第 466 轮 Windows 系统版三类授权撤销与 Android 代理交接

P5。Windows 11 Home 隔离虚拟机运行完整 x64 Server `0.3.0-dev.stateless496`，SHA-256 为 `3287bce63e5ec901495f63aeac4094b8e4b26d579db8743c1c9c9192d59075d7`，解包后核验清单 1,433 项。上次 Windows 交接使用的 492 版早于 [Core、共享协议和撤销接口变更](#revocation-post-463)，因此更新完整安装包。[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)的接口检查使用 `587bf303b`，Android 代理驱动使用 `b862830fb`，虚拟机执行移动端场景的脚本包含 `e1f2d760a` 的桌面用例。

| WindowsSystem 场景 | 判定依据 |
| --- | --- |
| `-ExerciseProxyUninstallOnly` | 先保留数据，再按原账号登录核对书签、档案和订阅三份回执，重新建档后执行清空。两轮均核对评审、签发及撤销的防缓存和来源策略。畸形码、跨类别码、查询参数与额外字段返回 400，固定 POST 撤销 204，重复撤销 404，复用被撤销的评审签发 409。 |
| `-ExerciseBackupUninstallOnly` | 单份定义备份通过相同撤销检查。伪码和清空组合在停机前被拒。保留卸载在第 6 阶段删除目标。无密钥重装后原身份、回执与源应用匹配，源应用仍阻止清空。夹具移交到隔离目录后再重装清空。 |
| [Android 模拟器](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#代理档案和失联订阅卸载交接) `--kind proxy` | 只读 API 36 模拟器登录 VM 临时普通账号。档案由 HTTP 创建，失联订阅由隔离库占位行模拟。两枚撤销码和漏选记录的清空分别在停服前被拒。第 6 阶段依次删除失联订阅、停用档案，逐条核对开始和成功审计。重装后按原计划号检查两份回执、相邻档案及原身份，拒绝重放。单独在线移除剩余档案后清空。 |

Windows 接口输出只收录通过行，移动端记录不含仪器测试原始输出。未覆盖实体手机或 Windows 个人版 UAC。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-496-api-pass.log | `1f5c95a68347b16cdc83ad6f634dca75530834c11e1fa5f1520bb68bb9a1db12` | [原始输出](evidence/p5-496-api-pass.txt) |
| p5-496-android-proxy-pass.log | `a4cc30f0b93ff30aeb0c063f80136f0c534d45fa310bea5eaef482a1ae33bc1a` | [原始输出](evidence/p5-496-android-proxy-pass.txt) |
| p5-496-builds.log | `57944e6661a7bb152619aa0a0c6557172b68c3313eb0ab30804c6c8ff40a8bcd` | [原始输出](evidence/p5-496-builds.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-496-release.log | `e3ca878b842b562c19cabeaa7d9d706cfa672a179473e59f5a9022341f6db217` |
| p5-496-apk.log | `138ebe38b63bde25a80706b3661005f6b52fe6a312fb6ce7e8d2f126b64ea8aa` |
| p5-496-api.log | `962cc5edcc17fb6ffb18a6e1da6ad45432895a5fd5166378c2b09c2710886e11` |
| p5-496-android-proxy.log | `a4cc30f0b93ff30aeb0c063f80136f0c534d45fa310bea5eaef482a1ae33bc1a` |

<a id="desktop-bookmarks-467"></a>

### 第 467 轮 桌面浏览器交接账号书签

P5。使用 [Avalonia 无头桌面检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/RecordUninstallHandoffChecks.cs)，由登录账号的真实 SDK 创建和读取两条书签，驱动视图模型和授权控件。Windows 11 Home 系统版沿用[第 466 轮](#windows-revocation-466)的 496 版，桌面包取自 `e1f2d760a`。Ubuntu 隔离系统沿用 495 版（SHA-256 为 `52ed00ddf47be67eec693784bb3f9ca09049375f2dd44022551c92a6d6a5a053`），Linux 交接检查取自 `5b35b48e1`。本轮只更改验收程序，保留和清空测试均需要安装完整系统版。

| 安装模式 | 已核对 |
| --- | --- |
| WindowsSystem | `-ExerciseBookmarkDesktopOnly` 取消确认后重新评审，授权默认遮蔽，显式显示并关闭后撤销。旧码失效，新码由私有管道交给卸载器。保留卸载 6 步，重装沿用原身份，拒绝重放，桌面 SDK 按计划号查到两条书签的回执且账号列表为空。重新创建后再授权，清空卸载 9 步，移除临时账号及其配置。 |
| LinuxSystem | `--bookmark-desktop` 通过临时账号登录，撤销码及无有效授权的清空在停服前被拒。保持第二次授权界面至第 6 阶段，确认关闭后的撤销结果未知提示包含原计划号。重装后核对原身份、重放拒绝、两条书签回执与空列表，最后清空。宿主 Nginx、Squid、Docker 的进程号未变。 |

Windows 日志副本仅收录通过行。桌面使用自动驱动的确认响应，未进行人工点选。两个系统版的结果均不计入 Windows 个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-496-bookmark-pass.log | `1216b571e1b4411fe2dec97eeef72a56e11d98fda2e5ca01b675c47a7b770e46` | [原始输出](evidence/p5-496-bookmark-pass.txt) |
| p5-497-confirmed.log | `9caa70a28ed31f0d2910bf6e6e046acc6ed4291c672a1fb8db641b453ef174d1` | [原始输出](evidence/p5-497-confirmed.txt) |
| p5-497-builds.log | `5773644b60ca5e99c79fdd623998f4747b0283d7873ad25aab63b604372c0b76` | [原始输出](evidence/p5-497-builds.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-496-bookmark.log | `a9a3c6730dfddec62eb527229725efb57122c2f5f79fc05cc3ffedc668903233` |
| p5-496-browser-publish.log | `bd86211b9a5398dc991949006481e591676da25cef4558172150c4e9f15bbbbf` |
| p5-497-final-build.log | `cb6d836a9f430b960ced5951da0f6a6eaa20381ec8e1a70b3539be92f7754542` |

<a id="desktop-proxy-468"></a>

### 第 468 轮 桌面代理组合交接与 Windows 备份双端复验

P5。系统版安装包及 Windows 桌面包沿用[第 467 轮](#desktop-bookmarks-467)，Android 模拟器包沿用[第 466 轮](#windows-revocation-466)。Ubuntu 跨机代理使用 `280f975fa` 的[无头桌面程序](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/RecordUninstallHandoffChecks.cs)。本轮针对卸载与重装，复用已有整包，未单独替换模块。

| 模式与客户端 | 已核对 |
| --- | --- |
| WindowsSystem 桌面代理 | `-ExerciseProxyDesktopOnly` 以逆序勾选两份停用档案。授权码默认遮蔽，读取显示控件后经私有管道提交。保留卸载 7 步，原身份重装后拒绝重放，桌面 SDK 核对两份回执及空列表。再建两份档案，清空卸载 10 步。 |
| LinuxSystem 桌面代理 | `--proxy-desktop` 从两个 HTTP 创建的停用档案和一条模拟失联订阅中先选订阅，再选指定档案。关闭首批授权后两码分别被拒，未选档案阻止清空。保留卸载按勾选顺序写入每项的开始、成功审计。停机后关闭授权窗口，界面告知撤销结果未知。原身份重装后拒绝重放，核对两份回执及未选档案。在线移除剩余档案后清空。查询未生成 Mihomo 安装记录。 |
| WindowsSystem 桌面及 Android 模拟器备份 | `-ExerciseBackupDesktopOnly` 与 `--kind backup` 分别选择已校验的定义备份，撤销后再授权。停服前拒绝无效授权及组合清空。保留卸载在第 6 阶段移除所选备份。无恢复密钥重装后，原身份、回执和源应用均匹配。源应用仍阻止清空，单独移交测试数据后才完成清空。 |

Windows 日志仅收录通过行。Windows 虚拟机上已核对无残留安装、服务与本轮测试账号，按清单与摘要核对后移除本轮上传目录。上述结果未覆盖 Windows 个人版、实体手机或外部真实订阅源。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-496-desktops-pass.log | `f39a053f56058a509a0b938cb1c81adf1eb43ea7242225aa634c7037382de3ce` | [原始输出](evidence/p5-496-desktops-pass.txt) |
| p5-498-desktop.log | `dc8f12b3d2134a65a849c365adcd764ecefd1e8479487605a14c6985fbc712b8` | [原始输出](evidence/p5-498-desktop.txt) |
| p5-496-android-backup-pass.log | `0ee5f8565aece34785ff9b12d54c2a1ab5a82d83d42471d3298db6a61d2ae1c8` | [原始输出](evidence/p5-496-android-backup-pass.txt) |
| p5-498-builds.log | `2d201995cea4677f5323b062f3b8c3ce305249f1aa8a79a07bbce73f79d53f2c` | [原始输出](evidence/p5-498-builds.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-496-desktops.log | `c78ffb09ae9aae6a584fded6ff806cd774c4ac03080f219a18c4281202ce4f64` |
| p5-498-build.log | `cace6f24c8a82a5e2d5ef10acfed627327902b5de8d5612e6e3c083a7566aaf1` |
| p5-496-android-backup.log | `0ee5f8565aece34785ff9b12d54c2a1ab5a82d83d42471d3298db6a61d2ae1c8` |

<a id="compose-custom-clients-469"></a>

### 第 469 轮 Linux 系统版自定义 Compose 目录的桌面与 Android 跨机交接

P5。沿用[第 458 轮](#compose-cross-host-458)的两种客户端流程，使用 `99a33c177` 的[隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh)和[验收程序](../../Tests/Deployment/linux_system_guardian_live.py)。两次均在 Ubuntu 隔离 systemd 实例从零安装 Linux x64 Server `0.3.0-dev.stateless495`，SHA-256 为 `52ed00ddf47be67eec693784bb3f9ca09049375f2dd44022551c92a6d6a5a053`。本轮改动验收脚本，复用完整安装包以验证安装、保留卸载、重装和清空。

| 目标 | 核对结果 |
| --- | --- |
| 目录登记与重装 | 在数据根的 `server/custom-compose` 中创建项目并下线。首次卸载保留文件。按默认配置重装后，已登记目录仍阻止清空。再次启用自定义目录，核对默认目录没有同名项目，原目录四个文件的身份与摘要不变。 |
| Windows 开发机和只读 API 36 模拟器分别交接 | 桌面无头程序用 `--compose-custom-desktop`，Android 仪器测试用 `--compose-custom-android`。各自以普通账号登录，核对项目后关闭并撤销首份授权。新授权保留到第 6 阶段完成，停服后关闭时提示撤销结果未知。 |
| 两次卸载与清空 | 拒绝撤销码、合并清空、重复参数、缺失 Docker 访问策略和新增项目卷。有效授权只删除目标项目源文件，保留已结案台账。再次重装确认安装身份、台账文件身份与摘要不变，拒绝旧码重放。最后清空成功。独立 Docker 引擎无残余容器或卷，宿主容器标识与状态不变，Nginx、Squid、Docker 服务进程号不变。 |

本次新增卷检查发生在停服前，停服后注入卷的独立检查见[第 455 轮](#compose-handoff-455)。未验实体手机、Windows 服务端或其他引擎。两次私有交接目录和本轮上传目录均已清理，模拟器已关闭。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-499-desktop.log | `d6dcaa68c61f77b01f062b184c1be54eefdc8b59a4ec91c7d6f3348e93940e8f` | [原始输出](evidence/p5-499-desktop.txt) |
| p5-499-android.log | `df1e4aae361c90cf3ea7b317ba57619af870e73d9eff1c17d89ea9753f08ec9f` | [原始输出](evidence/p5-499-android.txt) |
| p5-499-builds.log | `a0c2086c50250764cd1858a51640fedadf2c50567f19439d435b9dd6e7a1d00d` | [原始输出](evidence/p5-499-builds.txt) |

桌面构建日志与[第 468 轮](#desktop-proxy-468)共用。

<a id="sqlite-recovery-470"></a>

### 第 470 轮 Linux 个人版清空中断后的 SQLite 恢复

P5。引擎与测试 `4a8c33e8b`。部署引擎本身有变化，需要以完整发行包测试安装、卸载和重装。Ubuntu 普通账号在独立临时 HOME 和 XDG 目录使用 `0.3.0-dev.stateless500` Linux x64 Server，Guardian 关闭。SHA-256 为 `fb1271ef8689de3e39ee480c18e62ede5f33c766a10b60ea70ffaaaebd83e121`。核对 ZIP、包内 [relaxkon](../../deployment/user/relaxkon) 与工作区引擎字节一致。

| LinuxUser 验收 | 结果 |
| --- | --- |
| [整包验收](../../Tests/Deployment/linux_user_stateless_acceptance.sh) `false --partial-database` | 停服后写入标记，以真实目录权限拒绝删除。缓存已清，程序已移除，清空回执失败，未声明恢复完成。核对暂存文件为当前用户独占、0600、单链接。缺少或替换三份身份文件均被拒。模拟丢失主库，分别移走和截断暂存，重装均被拒。已有主库截断或出现异常 WAL、回滚日志时不覆盖。恢复暂存后移除测试主库，重装按原身份补回，暂存已清理，SQLite 快速检查和标记正确。再保留卸载、重装并核对原密钥。新计划清空成功。 |
| 同脚本 `false --partial-data` | 缓存阶段的权限拒绝不产生数据库暂存，核对主库摘要、密钥和原身份，重装后用另一份新计划清空。 |
| [安装引擎专项](../../Tests/Deployment/linux_user_uninstall_scope_checks.py) | 14 项通过。使用测试协调器。真实 SQLite 未合并 WAL 和主库均丢失后，补回整组并读到事务值。模拟回滚日志缺失时保留现存主库的 inode。另验损坏、链接、目录重定向、权限放宽、错误身份、缺少安装包及预存同名文件时的拒绝。 |

上传与临时 HOME 已清理。整包中主库丢失由测试脚本在权限失败后单独模拟。没有物理断电，未覆盖临时副本形成之前或清除之后的文件丢失，未验独立审计库或其他安装模式。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-500-user.log | `1075a4c6328dcfcdebc1b1c3c4985c98c85c866379f691950b72333948303c12` | [原始输出](evidence/p5-500-user.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-500-release.log | `0750975d73f3e681a0d65c17d1ff661398aa75601724d691fb263d8a994ff3fc` |

<a id="sqlite-recovery-preview-471"></a>

### 第 471 轮 Linux 个人版卸载预览识别残留的恢复文件

P5。桌面采集逻辑和回归测试 `e9011bc8a`。本轮只更改桌面与测试，沿用[第 470 轮](#sqlite-recovery-470)的安装引擎。

- Ubuntu 普通账号运行 [31 项检查](../../Tests/Deployment/uninstall_preview_linux_checks.py)。临时 HOME 使用有效安装清单、权限为 000 的同名文件和断开的符号链接。两者均使安装范围检查失败。模拟目录、管道、权限不足和两次采集间新增该项，确认只读元数据，结果不返回该路径。
- Windows 开发机运行 `RelaxKonOS.ServerCenter.Tests --uninstall-preview-only`，包括 128 种选项组合、SSH 采集、Windows 本机和 PowerShell 预览以及四模式引擎摘要。核对生成的桌面程序集嵌入了变更后的 Python 采集脚本。下表桌面记录仅收录通过行。

本轮未手工操作桌面窗口。Ubuntu 使用临时目录和测试清单，未在正常安装的服务器中写入异常恢复文件。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-501-preview-linux.log | `c60e5930953b8922ef9b34226617daa246e1eafbb0bd02d62aa7c00d77b21ec8` | [原始输出](evidence/p5-501-preview-linux.txt) |
| p5-501-preview-pass.log | `4938e915d9515a9d428b79e3cb55f1c3f0627f99226c0185d3e7c827ac57c808` | [原始输出](evidence/p5-501-preview-pass.txt) |
| p5-501-embedded.log | `34f619140bbe6f6316337203843482a0a5b05ff8a511f1e4bf644b8ceccb565d` | [原始输出](evidence/p5-501-embedded.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-501-preview.log | `a2c6d18db07de7ed5ffd8ae133f90eb058f6e3367484b311432ce15e3132e3bf` |

<a id="system-sqlite-recovery-472"></a>

### 第 472 轮 Linux 系统版在清空中断后恢复三份 SQLite 数据库

P5。[安装](../../deployment/bootstrap/install-relaxkonos.sh)和[卸载](../../deployment/bootstrap/uninstall-relaxkonos.sh)引擎改动 `98b32318a`，需重建整包。Ubuntu 隔离 systemd 实例使用 Linux x64 Server `0.3.0-dev.stateless502`，SHA-256 为 `85463dee835077bab000b00ee42203d0f02a239812b1ec61ef64e930a1987bf0`。核对包内两份引擎摘要，脚本与源码一致。

| LinuxSystem 范围 | 复核结果 |
| --- | --- |
| [完整安装及卸载](../../Tests/Deployment/linux_system_guardian_live.py) | `--component-uninstall` 通过临时命令包装器在批准清空后对删除 Server 目录返回失败。卸载回执显示清空失败，未声明已恢复。主库、审计库、事件库均已暂存，核对 root 专用 0600 文件、服务账号、各库字节数和摘要。 |
| 重装拒绝 | 缺失或替换身份密钥时拒绝。移除测试主库后，暂存缺失、截断、权限放宽或存在额外硬链接均在发布程序前阻止重装。主库路径被重定向或已有内容截断时不覆盖。 |
| 恢复及新计划清空 | 移除三份测试库，以原路径重装，核对原身份、密钥和服务健康。恢复文件均归原服务 UID 和 GID 所有，权限为 0600，服务账号执行三次 SQLite 快速检查均正常。暂存文件已清理，随后新计划清空。复验程序 DLL 部分删除后跳过清空、同版本重装和新计划清空。 |
| 隔离脚本 | [bubblewrap 回归](../../Tests/Deployment/retained_component_checks.py) 39 项通过，覆盖同名残留在停服前拒绝、组件回执和失败后保留。使用测试账号映射及模拟的 systemctl。两次验收均清理上传与临时目录，宿主 Nginx、Squid 和 Docker 进程号未变。 |
| 桌面预览 | `2125323d8`。Ubuntu 普通账号 32 项检查通过，包含两种模式下恢复文件存在、不可读和采集中发生变化。Windows 开发机复验 128 种组合、四模式摘要和 SSH 采集，核实内嵌脚本内容。 |

删除失败和后续丢失文件是分开注入的。停服时三份数据库均没有非空 WAL 或回滚日志，本次未验证系统版恢复非空日志、其他业务目录或物理断电。未验证 Windows 数据恢复。下表桌面日志只收录通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-502-system.log | `94f3b280844c3e1503f4ab05563e7778839232772ca7750e39095ca79b1e573a` | [原始输出](evidence/p5-502-system.txt) |
| p5-502-retain.log | `413e7e5bec9431e7a26b7659041660e8281b647fda1a273a8e0a7487b973ec06` | [原始输出](evidence/p5-502-retain.txt) |
| p5-502-preview-linux.log | `1137aa2c6c146e5c931354508d1cb096e5c5f2608ae01df3d5ad3c0f613b0011` | [原始输出](evidence/p5-502-preview-linux.txt) |
| p5-502-preview-pass.log | `4938e915d9515a9d428b79e3cb55f1c3f0627f99226c0185d3e7c827ac57c808` | [原始输出](evidence/p5-502-preview-pass.txt) |
| p5-502-embedded.log | `430176b4b75de39e561530cfd30f81b95252e4f73f30ebeb4e0bd553772d98f9` | [原始输出](evidence/p5-502-embedded.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-502-release.log | `e01bda96ea74cd9a4f9494c403de9ab46076f3660e356589fc20c2a074fe0ecd` |
| p5-502-preview.log | `63451ce870e395d04f0899f7aa88fe9f7167fbce2e0ee4becc3089b81adbdb46` |

<a id="system-sqlite-journals-473"></a>

### 第 473 轮 Linux 系统版在清空中断后补回非空 WAL 和热回滚日志

P5。[隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh)和[验收脚本](../../Tests/Deployment/linux_system_guardian_live.py) `1e8e31176`。使用 `--database-recovery` 场景。沿用[第 472 轮](#system-sqlite-recovery-472) Linux x64 502 版完整安装包，重新创建 Ubuntu 隔离 systemd 实例。只改变测试，安装和卸载用包内原始引擎。

1. 停止临时实例内的写入服务。以服务账号在事件库测试表提交一行，在审计库测试表提交 180 行，再开启事务把 180 行的值从 7 改成 99。连接进程直接退出。忽略日志只读核对时，事件库还没有新行，审计库已有部分未提交的改动写入数据库文件。
2. 正式卸载器批准清空并完成暂存后，测试包装器只删除 `event-alerts.db-wal`、`security-audit.db-journal` 并返回失败。核对回执为 `CleanPlatformData` 失败。暂存清单中两库和两日志的摘要与卸载前一致，两库原文件仍在。
3. 放入冲突的回滚日志，重装拒绝，既未补写 WAL 也未覆盖该日志。移除冲突文件后，以原身份重装。通过服务账号查询，事件库只在 WAL 中提交的记录可读，审计库 180 行全部恢复到已提交版本，两库 `quick_check` 均通过，暂存已移除。新计划清空成功。

宿主 Nginx、Squid 和 Docker 保持运行，进程号未变，测试目录和上传已清理。本轮没有物理断电，未在主库上注入热日志。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-503-journals.log | `e097fd5365b3c91d165303421e501df63adba96b8ffdabdd0eab0acc7078fb6d` | [原始输出](evidence/p5-503-journals.txt) |

<a id="windows-sqlite-recovery-474"></a>

### 第 474 轮 Windows 系统版在数据库删除前后分别中断清空并按原身份重装

Windows 11 Home 隔离虚拟机，PowerShell 7，WindowsSystem。本轮修改了安装、卸载和整包文件清单，须从空机安装完整 Server。在每次安装前核对 `0.3.0-dev.stateless504` 的 win-x64 包 SHA-256 `85cfae23aa560af53680d172f413f393e4793d37a4844c4b1907f6632656f206`，以及清单内 1,434 项文件和 [Windows 验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) SHA-256 `6089d02980f4b5d3aef1e154a0e46cbef281be5a0f5e18a8e0b08c096ebf93f5`。两个场景均从健康安装开始，在主库写入随机标记。

1. `-ExercisePartialDataOnly` 以文件占用阻止删除部署目录中的普通文件。平台程序和原主库已删除，数据清空失败，回执未承诺恢复。核对登记与副本摘要，分别移开和替换主机身份，再分别移开和截断数据库副本，四次重装均在写入程序、注册服务或创建主库前拒绝，登记未变。
2. `-ExercisePartialDatabaseOnly` 以共享读写、禁止删除的句柄占用主库。核对程序移除成功和清空失败，关闭句柄后原库通过 `quick_check`，测试标记可读。
3. 两次均在恢复原件、解除占用后重装。核对安装 ID、JWT 密钥、实例 ID 与审计密钥相同，健康检查通过，主库随机标记可读，`quick_check` 成功，临时副本已移除。新计划号不同于失败计划，最终程序、平台数据和服务均清空，虚拟机测试目录已移除。

本地 Windows 普通用户在隔离目录用 Windows PowerShell 5.1 和 PowerShell 7 各跑一次[文件恢复检查](../../Tests/Deployment/WindowsDatabaseRecoveryChecks.ps1)和[事务日志检查](../../Tests/Deployment/windows_database_journal_checks.py)。让 SQLite 写入进程直接退出，先忽略日志确认 WAL 中的事件尚未写进主文件、审计库已有部分未提交修改。制造冲突后拒绝补写，消除冲突后恢复两份日志，各文件摘要与原件一致。事件已提交行可读，审计库 180 行回滚到提交值，三库完整性检查通过。这部分只测个人版共用函数。WindowsUser 整包及 UAC、整机断电、其他平台文件恢复仍待验。

实机与桌面日志只收录 PASS 行，另列完整本地日志摘要。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-504-data-pass.log | `a8c2356bddadfe2c6d324c174d362eea86fa3b93da1080b6894f12a208c03b03` | [原始输出](evidence/p5-504-data-pass.txt) |
| p5-504-database-pass.log | `3e7218e5022f501cacfab736a56b12c0b01a431435505b421757529af302e1dd` | [原始输出](evidence/p5-504-database-pass.txt) |
| p5-504-clean.log | `eeb1ae564eaf5eab5448cb3063ad534e8ca9cd3cf06eeedece0b6f7b3e15ad05` | [原始输出](evidence/p5-504-clean.txt) |
| p5-504-journals.log | `3ffae95485e9a8f22e35555139ad2854def5029a4c40cfb285ef21931dec326b` | [原始输出](evidence/p5-504-journals.txt) |
| p5-504-local.log | `98b08a9a225572e82f92f1114541a2b43792c3da6147bce48f5e2293bc230e3b` | [原始输出](evidence/p5-504-local.txt) |
| p5-504-guard.log | `c0ad6fe66834757c508d90808933e634c23ab499c602017b7e6422b0b74af623` | [原始输出](evidence/p5-504-guard.txt) |
| p5-504-preview-pass.log | `4938e915d9515a9d428b79e3cb55f1c3f0627f99226c0185d3e7c827ac57c808` | [原始输出](evidence/p5-504-preview-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-504-release.log | `a7cbcbe68c8d72acaaf8d454a8459a3e0e49e0b79410ce1bdb5f590353a7723d` |
| p5-504-data-raw.log | `6ea79b2b3d1e8efd4f7fc26d884450568bfbcdf373bbf63873b00b8e189c9bf8` |
| p5-504-database-raw.log | `8f1e82a22a0ad11091c38b999afc3f0f74fb8afd7a2f0babc715399a5546e185` |
| p5-504-preview.log | `0dd4cbc2fefa24fd0456b315cbc3f054e39f84ab5923efc4bdb4b5caffe504dc` |

<a id="windows-sqlite-preview-475"></a>

### 第 475 轮 Windows 系统版已安装卸载器与桌面端拒绝遗留数据库副本

Windows 11 Home 隔离虚拟机，PowerShell 7，WindowsSystem。为检查安装后实际复制的卸载器与恢复脚本，从空机部署完整 win-x64 Server `0.3.0-dev.stateless505`。包 SHA-256 为 `ff9100da63ffb48adab773d11dee235638fcf2f617eca959140d7cae1cedca65`，清单 1,434 项逐一复算。[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) SHA-256 为 `29e653ee436439767a595e3b045ca4c1bf35ebcb523f615562c693a1534d48c0`，使用 `-ExercisePartialProgramOnly`。

1. 校验已安装的卸载器与包内文件一致。在已安装状态下独占打开 `deployment/.purge-sqlite`，分别请求保留和清空。两次都收到预期拒绝，服务和健康检查通过，安装登记摘要与测试文件内容不变。
2. 移除占位文件后占用程序 DLL。已安装卸载器移除服务并断开当前版本，遇到真实共享冲突，回执确认程序清理失败、平台数据清空跳过。原版本重装后核对身份和保留标记。
3. 再次卸载，在程序已删除时引入未决事务。清空被拒绝，核对回执与原身份重装，最后以新计划成功清空。已检查并清理虚拟机测试目录。

本地桌面测试覆盖本机读取器与通过标准输入运行的 SSH 探测脚本，两者遇到独占文件或同名目录都判为范围冲突，移除后恢复。两种 Windows 模式均检查保留、清空和不可读状态，编译产物内的脚本逐字节核对。SSH 采集脚本在本地子进程执行，本轮未操作 WindowsUser 的 UAC 或远程桌面界面。实机与预览只收录 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-505-program-pass.log | `ca9d95053b02e7c74be5033f21507f54f9e05596278ad4c2cd4dec67a5a70f4f` | [原始输出](evidence/p5-505-program-pass.txt) |
| p5-505-clean.log | `9dbb3e562847ba382c2edfbf8f4a2a7f183d759dee22b293b26565e4bd7ae31b` | [原始输出](evidence/p5-505-clean.txt) |
| p5-505-preview-pass.log | `4938e915d9515a9d428b79e3cb55f1c3f0627f99226c0185d3e7c827ac57c808` | [原始输出](evidence/p5-505-preview-pass.txt) |
| p5-505-guard.log | `c0ad6fe66834757c508d90808933e634c23ab499c602017b7e6422b0b74af623` | [原始输出](evidence/p5-505-guard.txt) |
| p5-505-local.log | `1d74602aed976595c7eeb129a9bf166b5fe9cb19f9ac17299d029672f632cc4f` | [原始输出](evidence/p5-505-local.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-505-release.log | `c5eef0ec11ebcbf0c70a4871d0248f8ad881db9e7fc559ef06735cfbe2975655` |
| p5-505-program-raw.log | `fad89823e2ed74520d699e71ee90cc2bf6a7248e69061b3cfd1b311122afb299` |
| p5-505-preview.log | `d7d4729ac0b7353a0e05c8eab72df01e1adb42834306f827d108a8647e59cc65` |

<a id="linux-user-databases-476"></a>

### 第 476 轮 Linux 个人版在清空中断后恢复主库、审计库、事件库与非空日志

Ubuntu 非特权账号，临时 HOME 和独立 XDG 根，Guardian 关闭。LinuxUser 安装、卸载和重装都由用户启动器执行，本轮修改此启动器，因此从完整 linux-x64 Server 包安装。版本 `0.3.0-dev.stateless506`，包 SHA-256 为 `fb981f954b1794266fcbf93d92b1a45fcb6e1202136e541287ad322b5e47b4bb`，解包的启动器 SHA-256 为 `a078816886e8b3592c95290dde2a1c71eb2e98fc86565928c0f8372f36c005f8`。

1. [用户目录测试](../../Tests/Deployment/linux_user_uninstall_scope_checks.py)通过 15 项。分别以事件库、事件库 WAL 和审计库回滚日志制造冲突，在补写任何文件之前拒绝，保留冲突文件。解除冲突后核对所有文件内容与权限。
2. [整包测试](../../Tests/Deployment/linux_user_stateless_acceptance.sh)停服后，按库名和安装标识分别写入三份不同标记。将 Server 数据目录设为只读，使获准清空在程序与缓存删除后失败。核对失败阶段、恢复标志、记录和密钥。身份文件缺失或被替换、暂存缺失或截断、主库或日志被改写时拒绝重装。移除三库，放入冲突的事件库，确认重装未补写主库及审计库，也未覆盖冲突文件。移除冲突后以原身份重装，三库均为单链接、0600，标记和 `quick_check` 通过，暂存已删除。普通保留后再次重装、核对，使用新计划清空成功。
3. 另以缓存子目录只读触发更早的清空失败。此时未创建数据库副本，原主库摘要和密钥未变，按原身份重装与新计划清空成功。
4. 同包复跑三库测试，额外让 SQLite 写入进程直接退出。只看主文件时，事件表中尚无已提交记录，审计库已有部分未提交页面。核对清空中断前后两份非空日志的摘要未变，再移除三库及两份日志。重装后可读 WAL 中提交的事件，审计库 180 行全部回到已提交值，普通保留重装后再次核对。已移除临时上传和测试根。此项模拟进程异常退出，未做物理断电。

桌面卸载预览回归通过，核对四种模式的启动器与引擎摘要。预览日志只收录 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-506-user.log | `c329bc1bbf4ac556772728f730c1c38794a507e9a982db9b12fa17fbe7b1095f` | [原始输出](evidence/p5-506-user.txt) |
| p5-506-journals.log | `c1b5f5c1a05cfdb9c22c9d60e2886468fce7a0856d4c050492e4e5eb5fd01098` | [原始输出](evidence/p5-506-journals.txt) |
| p5-506-preview-pass.log | `4938e915d9515a9d428b79e3cb55f1c3f0627f99226c0185d3e7c827ac57c808` | [原始输出](evidence/p5-506-preview-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-506-release.log | `302ba5635ec54a9e4f0738c65e8a14a7fb0cf8f25240853699a1633d99bf07ca` |
| p5-506-preview.log | `f0e01433b0d76333e4133e29bf126515b9b7d7e7ef1ba13e55cd066a768f53d4` |

<a id="windows-compose-pipe-477"></a>

### 第 477 轮 Windows 系统版交接 Compose 源文件授权与只读引擎管道测试

Windows 11 Home 隔离虚拟机，PowerShell 7，WindowsSystem。改动涉及 Core 的授权、离线复核和 PowerShell 引擎，需安装完整 win-x64 Server `0.3.0-dev.stateless507`。包 SHA-256 为 `736d804f49a02c3f5d1cfb7c2f536988ad1317bc7030362235ceb6501e4c7cf0`，复核清单 1,434 项，最终[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) SHA-256 为 `388c57bacd0d164c50018a596e944399f80b01837182cf8bdb27fc3f5777d73d`。参数 `-ExerciseComposePipeOnly`。现场没有 Docker 服务、CLI 或现有引擎管道。Windows 服务、账号、HTTP、文件、安装器与卸载协调器均为实机执行，引擎只返回预设的只读响应。

1. 首次运行失败。测试管道按 Network SID 拒绝访问，使通过 SSH 登录的管理员在本机也无法连接。服务保持运行，不能将这次拒绝记为发现了项目卷。核对合成文件后清空，改用管道的本机连接限制和管理员、Server 服务 SID 访问规则，增加卷响应计数断言。同一发行包从空机重测。
2. 在默认目录建立两个项目，用临时账号登录完成评审、签发、撤销。已撤销授权、合并清空与合并续跑都被拒绝。模拟卷带有选中项目标签，确认预检实际读到该卷，卸载被拒绝且服务进程号未变。移除模拟引用后复用有效授权。累计 12 次连接、92 次 GET。
3. 保留卸载的第 6 阶段先于程序删除，回执目标为选中项目名的摘要。仅该项目目录消失，同级项目三份文件及操作台账摘要不变。原安装身份重装后拒绝重放。将另一份测试项目移出数据根，执行新计划清空并再次核对该项目，清理临时账号、用户配置和测试目录。
4. 本地 Windows 独立管道专项覆盖双次读取、容器、网络、卷、挂载、配置文件、工作目录、未知路径、外部驱动、清单警告、引擎及资源变化共 12 个拒绝用例与一次授权删除。两种 PowerShell 均核对参数组合、共享上限及回执目标替换。桌面实际授权窗口显示两种参数且默认隐藏授权码。Android 的 32 项单测通过，API 37 手机模拟器单独验证两种参数显示、主动关闭和退后台撤销。已关闭只读模拟器。

本轮未验证真实 Windows Docker Engine、Windows 自定义目录、桌面或移动端直连 Windows 的 Compose 交接。客户端自动化使用各自的测试会话。下表的 PASS 行、单测统计及界面输出从本地日志提取，完整日志另记摘要。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-507-composepipe-pass.log | `775646dbbcf78faf7846cd8c45d97ff8d9ef6cf378a97a5f51ea45950ee3b8f5` | [原始输出](evidence/p5-507-composepipe-pass.txt) |
| p5-507-clean.log | `d64ab6edec73dadc0768f5d2d2e83cb3d124e9df6e2803e9db0d9547632b0d0c` | [原始输出](evidence/p5-507-clean.txt) |
| p5-507-server-pass.log | `d225352d0d685e59e2a2425a478c8f13640352843c6c883ed08719609b7fca6c` | [原始输出](evidence/p5-507-server-pass.txt) |
| p5-507-parser.log | `e9a523e68caa84d9d07a788e9309d607fb1c74fd8daf23249d58ac61ddcf08d0` | [原始输出](evidence/p5-507-parser.txt) |
| p5-507-guard.log | `c0ad6fe66834757c508d90808933e634c23ab499c602017b7e6422b0b74af623` | [原始输出](evidence/p5-507-guard.txt) |
| p5-507-desktop-pass.log | `5c7b5c3606b7f2c05b6585a1c8edce1c2a01136b73633bea47c0e8e13a9dd2ad` | [原始输出](evidence/p5-507-desktop-pass.txt) |
| p5-507-mobile.log | `1101e8fa9c3f3432785cbe7d64608b873e4a38b78a3348be2ba103d384492846` | [原始输出](evidence/p5-507-mobile.txt) |
| p5-507-preview-pass.log | `4938e915d9515a9d428b79e3cb55f1c3f0627f99226c0185d3e7c827ac57c808` | [原始输出](evidence/p5-507-preview-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-507-release.log | `240dca257921d924fad245e19f80d60782ef65f0297236cae2f483a1e26bf818` |
| p5-507-first-refusal.log | `a303736ef83cad811c7e7801fe527a795da4a7ea3810666ccee5f1b45e2dbb1e` |
| p5-507-composepipe-raw.log | `32eafae067b9e019ab4ebd28975d9ce0efbba0cb303f7923a5b813b54b8e38cd` |
| p5-507-desktop.log | `e925a769af90291477c3be37d836886a344999f057d3507b8d798dcf42861176` |
| p5-507-server.log | `dc065c98a5ae29055f9c0c5a82f489047560fce36d3a711dc51bc7b3ad68a61a` |
| p5-507-preview.log | `4938e915d9515a9d428b79e3cb55f1c3f0627f99226c0185d3e7c827ac57c808` |
| p5-507-android.log | `23a511c034f64ea883eba279ddb8c0cdb94469ef4e17ebd7942f6d52ff41a9e2` |
| p5-507-android-build.log | `b82fcced360d31d13b2c522dd19b0839570f1aab19a319eb40d3ec275320409d` |
| p5-507-android-ui.log | `1bc8d452079ae9b2a12f1ba6826f8f85bd4f3c8d73a52024da491786182d7e7e` |

<a id="windows-compose-clients-478"></a>

### 第 478 轮 Windows 系统版桌面与 Android 交接自定义目录中的 Compose 项目

Windows 11 Home 隔离虚拟机，PowerShell 7.6。需真实安装、停服、删除程序、重装与清空，因此两次从空安装开始，均使用[第 477 轮](#windows-compose-pipe-477)同一完整系统版发行包 `0.3.0-dev.stateless507`。脚本将测试项目放在数据根内两级自定义目录中，仅临时向这次安装的 Server 提供只响应固定版本和清单查询的模拟 CLI。引擎检查使用仅接受本机连接的只读测试管道。认证、服务、HTTP 接口、卸载计划、文件操作及重装均在 WindowsSystem 上执行。

| 路径 | 观察结果 |
| --- | --- |
| 虚拟机本机桌面端 | `-ExerciseComposeDesktopOnly` 启动自包含 Avalonia 测试程序。实际登录并刷新清单，首次显示授权后关闭，再次签发不同计划。窗口一直保留到程序卸载完成，关闭时显示撤销结果未知，两次显示内容均清除。只读引擎管道记录 12 个连接和 92 个 GET。 |
| Android 模拟器跨机 | 只读 Medium_Phone，API 37，隔离调试包。通过临时 SSH 回环转发访问虚拟机上的真实系统服务，ADB 私有控制通道传递测试材料。核对控制者登录、原生清单、镜像查询、撤销与二次签发。选择的项目已从运行清单下线。卸载完成后关闭弹窗，确认代码已清除且界面提示撤销结果未知。 |
| 两条路径分别执行 | 已撤销的授权、合并清空、合并续跑以及存在项目卷均在停服前被拒绝，服务进程号不变。解除模拟卷引用后，用同一有效授权执行保留卸载。第 6 阶段回执指向选中项目的名称摘要并先于程序移除，选中目录消失，同级项目和操作台账摘要不变。原安装身份重装后拒绝重放，恢复默认配置后保留项目仍阻止清空。把合成的保留项目移出安装数据树后重新清空，再次核对其内容并清理。 |

Android 初次验收在第一次评审时中断，未签发授权。第二次复现时追加只读评审诊断，返回 HTTP 503。模拟器与宿主相差约 0.7 秒。检查发现模拟管道缺少 Android 原生清单使用的镜像查询，遇到未定义请求会停止响应。两次都核对测试源文件与安装身份后独立清理。补充固定的只读镜像响应，增加客户端原生清单成功与服务端镜像查询计数断言，移除临时诊断后从空安装复测。复测的 Python 驱动逐项断言登录、清单及撤销，未单独打印这三行。提交前仅恢复了这三行进度输出。

桌面端和移动端两轮的[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) SHA-256 分别为 `ad363319104c77dd37efd09d920af47e4bed140460fdcbdea3df77d1d3397b9e` 和 `623b4e51d5c8b15251387824c58c4fd323fe345a9b46f995a16e728d19150c34`。桌面包 `4c8991d83b995a128ca053cf6d3aebf143d294ea9335d3470e48ba21f46e3b83`，Android 隔离应用 `ccf3f5def9accbcba88b57a9245f85ac186cac6e4dffbe1e9e14730c5b69afa9`，最终测试 APK `c0714aeb0c131674ba233e7366541c998fdbe2f3962935c2a583eb686a01e200`。桌面测试额外产生两份预览日志，按名称独立核对，原始 601 个发布文件逐项校验。未验证真实 Windows Docker Engine、跨机桌面、实体手机或个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-508-composedesktop-pass.log | `e96100f5b492514910c8d87729a1e593eee468e5e40a1100e7332ff8f093058e` | [原始输出](evidence/p5-508-composedesktop-pass.txt) |
| p5-508-swap.log | `76214328a4656d4942dd6d3e54a8cca15278d267f0f4724941c1a4d019560e87` | [原始输出](evidence/p5-508-swap.txt) |
| p5-508-preflight.log | `be7f857f7abdc004e5f2b103ce0be455132023c6a91507f30e77660f34b9422f` | [原始输出](evidence/p5-508-preflight.txt) |
| p5-508-android-handoff.log | `9ecd1765e56d9e056fce7313643d89470a7a58e0c42e3d1e53a60b9969a6ab93` | [原始输出](evidence/p5-508-android-handoff.txt) |
| p5-508-clean.log | `58e386e5022a5db53b3ccb0beedb9cf4fb3746174ddb1e2de2498c3cdeee38a6` | [原始输出](evidence/p5-508-clean.txt) |
| p5-508-emulator-stop.log | `6da65c7b05c7030850ff7cb655c0928ee1d17d8e8c3aa447b7d09b3de394323f` | [原始输出](evidence/p5-508-emulator-stop.txt) |
| p5-508-local.log | `cf13432a6b8c515046b7ae60ae475d0ab157ba492b7847645b94e61ea7a0f51d` | [原始输出](evidence/p5-508-local.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-508-composedesktop-raw.log | `26d1370a771924aaccc51f51b2e616656c72fba26465edaa3fe94d93e82b701d` |
| p5-508-desktop-build.log | `6c4171a2232dfae34aaa079fa32000895e6f596d3e4c9194b51d75961ad2e8a4` |
| p5-508-android-build.log | `a29a9e8a0fc4de67464d85e9b49ed0eba4079aed06992f8fb06f0dec90e27313` |
| p5-508-composeandroid.log | `d63af4f1aef93a294e59c311584e96defe166a732d3fb3e6ffcc8ee79ee81e98` |
| p5-508-reset.log | `431978673674ecd7d9018b3ef158030d7cabad27c4da13b2ef955b6fb5e238fb` |
| p5-508-mobile-recheck.log | `6f7d59ac511cda2aa2bbd6dcf8853054d51a0a83214e233cad3356da16510320` |
| p5-508-skew.log | `07937891a2d0da80297ebc64eee19f3b2336d2cbe328c26777b359bf3b7d8fbd` |
| p5-508-resetb.log | `8aeaf31cfa20b35e47c77531ddace1e8580f1ffbc66e32d7181d935297b78475` |
| p5-508-mobile-build.log | `63297c47aa9f600fea63aeebfc7b074327d292bdf9360a6fd27e1f911ffc116c` |

<a id="windows-nginx-bookmarks-479"></a>

### 第 479 轮 Windows 系统版移除运行中的 Nginx 并删除账号书签

Windows 11 Home 虚拟机。复用[第 477 轮](#windows-compose-pipe-477)完整 `0.3.0-dev.stateless507` 发行包，重新核验 1,434 项清单。操作涉及停服、独立组件、卸载程序和同身份重装，使用整机安装。[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 传 `-ExerciseNginxBookmarkOnly`，SHA-256 为 `aa34345cee72f2794dfe38a2c8fc10ba6b9d64458650703e1ff258d08422c485`。上传 Nginx 1.30.6 归档 `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e`，核实安装回执及程序摘要。写入回环测试站点配置，通过受权生命周期接口启动真实 SCM 服务。临时本机管理员在同一账号创建一条测试书签。

| 操作 | 结果 |
| --- | --- |
| 默认卸载与重装 | 未选择 Nginx 或书签，回执未含两类移除步骤。卸载前、程序离线时和重装后，自动启动的组件服务及 Nginx 主进程号未变，HTTP 三次返回 200 且站点内容一致。重装后账号书签内容不变。 |
| 联合计划停服前检查 | 显式选择 Nginx 并提交已撤销的书签授权，整份请求被拒绝。再次签发后附加平台清空，因须保留站点而被拒绝。两次拒绝均检查服务进程号与站点响应，随后核对书签完整、无新增组件回执。 |
| 有效授权与保留卸载 | 复用后一次有效授权，按顺序执行八步。第 4、5 步移除 Nginx 并验收组件回执，第 6 步处理 `browser.bookmarks`，最后移除 Guardian 和平台程序。内外组件回执字节一致，组件服务、进程、监听及程序已移除。保留目录中的配置摘要和站点内容未变。 |
| 再次重装和清空 | 核实安装身份和密钥不变。原账号按书签计划查到删除一项的回执，列表为空，原授权不能重放。保留站点仍阻止清空。单独转交合成站点后清空平台，再核对转交内容。已清理账号、用户配置、暂存目录及逐文件匹配本次安装包的独立组件宿主缓存。 |

本轮使用实际 WindowsSystem 运行时。三次 HTTP 采样不能证明切换期间连续可用。未注入组件已移除但书签事务失败的故障，未覆盖 WindowsUser、Linux 包管理器或中途断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-509-nginxbookmark-pass.log | `07fdf238a9c64196b4f2b45b481467974be4a83fae0228a45d76b3fee1a13ba2` | [原始输出](evidence/p5-509-nginxbookmark-pass.txt) |
| p5-509-host.log | `117ec7d59f30bb917ac0da468aa7be7fff50cc2c4ef664cdbbbfd06e75595451` | [原始输出](evidence/p5-509-host.txt) |
| p5-509-clean.log | `d64ab6edec73dadc0768f5d2d2e83cb3d124e9df6e2803e9db0d9547632b0d0c` | [原始输出](evidence/p5-509-clean.txt) |
| p5-509-local.log | `58af2175a53994a585f6437da24d3dfffc32563a2d8a6c369f1a63be3962b205` | [原始输出](evidence/p5-509-local.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-509-nginxbookmark-raw.log | `583686d92032a5fe8a584d6005e07b4303707981ba3f2eb660fc12799a66ef44` |

<a id="windows-bookmark-rollback-480"></a>

### 第 480 轮 Windows 系统版组件已移除后书签回执冲突与恢复

Windows 11 Home 隔离虚拟机。沿用[第 479 轮](#windows-nginx-bookmarks-479)的完整 507 版 Server 和 Nginx 1.30.6，重新校验 1,434 个清单文件。因需核对平台程序与服务注册在卸载中断后仍能使用，从空安装执行整机流程。[Windows 验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 参数为 `-ExerciseNginxBookmarkConflictOnly`，SHA-256 为 `74756221d60f1b211787d58b211076f1aba968bb9bebbd0bcd74db6be23ec78f`。

1. 通过 HTTP 创建并立即删除一条测试书签，建立正常回执。创建第二条书签，默认卸载并重装，验证实际 SCM 组件服务、主进程、回环站点和第二条书签保留。撤销的授权和带平台清空的请求仍能在停服前阻止联合操作。
2. 在新建的测试数据库上临时添加每用户唯一的书签回执索引。生产执行器先处理运行中的 Nginx 并核对组件回执，再进入书签事务。插入第二份回执与前一份冲突。执行回执报告五步完成，`ProcessExplicitBusinessData/browser.bookmarks` 返回 `uninstall.system_business_conflict`，Guardian 和平台程序未执行，未签发续跑凭据。
3. 六个原平台服务保留注册并处于停止状态。停服数据库仍有一条书签、一份先前成功的回执和一份未消费的封存授权。Nginx 服务、进程、监听及程序已移除，保留站点和配置。移除测试索引并启动原平台服务，核对身份、密钥、书签和旧回执。失败计划的业务回执查询返回 404。启动后封存授权记录已清空，重放被拒绝。
4. 重新评审，另立仅含书签的计划。成功卸载后组件回执字节不变，未重做组件步骤。再次重装，按新计划核对删除一项、列表为空和重放拒绝。保留站点仍阻止清空，移出测试目录后完成清空和环境清理。

另运行 [Server P5 专项](../../Tests/Server/RelaxKonOS.Server.Tests/BookmarkUninstallChecks.cs)，用第二个账号核对同类故障下的内容隔离和新授权。实机只使用一个临时账号。本次为确定性的 SQLite 约束冲突，未模拟介质损坏或断电，未在个人版或 Linux 重测。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-510-conflict-pass.log | `bd4582273e2f8cbeb76b40b12659fbfddb49fa960034496603dc8b5371c66b88` | [原始输出](evidence/p5-510-conflict-pass.txt) |
| p5-510-host.log | `117ec7d59f30bb917ac0da468aa7be7fff50cc2c4ef664cdbbbfd06e75595451` | [原始输出](evidence/p5-510-host.txt) |
| p5-510-clean.log | `d64ab6edec73dadc0768f5d2d2e83cb3d124e9df6e2803e9db0d9547632b0d0c` | [原始输出](evidence/p5-510-clean.txt) |
| p5-510-local.log | `733f963002f4012483dbfed55ff67a7e01c83ed5600f5b974ad479470351a6dc` | [原始输出](evidence/p5-510-local.txt) |
| p5-510-server-pass.log | `b1cbb1ee833bcdab397ef4534987d1624ba14515e677bae066128c294ff077a6` | [原始输出](evidence/p5-510-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-510-nginxbookmarkconflict-raw.log | `1e2f23e636a51d1698eee4a93947b93a26b92c22e3c2ec499f1a84a04961ce22` |
| p5-510-server.log | `700c3d534c6179bc1b94420eb89091c318f18083f7cf1f6fbe9173e75f04dbda` |

<a id="browser-history-481"></a>

### 第 481 轮 Linux 个人版浏览历史独立评审、保留卸载与清空

Ubuntu 普通用户，独立临时 HOME、XDG 目录和 Unix 套接字。因改动涉及 Core、共享协议、SQLite 清空预检和卸载引擎，使用完整 `0.3.0-dev.stateless513` Linux x64 Server，SHA-256 为 `3eaf5f6c01aa859e829308c204117c7ed69b255d72d37e644b7f82584c057bbf`。生产代码截至 `7500e5fa6`，使用 `5a9e5e41d` 的[个人版脚本](../../Tests/Deployment/linux_user_stateless_acceptance.sh)和[认证检查](../../Tests/Deployment/linux_user_authenticated.py)，参数为包、摘要和 `false --bookmark-uninstall`。脚本验证本地套接字的进程及用户，三次通过标准输入认证。

1. 对同一网址再次记录访问，条数不变，旧评审执行返回 409。原集合 DELETE 返回 405。在线重新评审后删除一条，查询回执成功，错误确认和重放均被拒绝。只留历史记录时，清空预检报告 `browser.history`，Core 仍可读取原记录。
2. 在线和卸载证明互用、跨类别撤销和撤销后重放均被拒绝。分别签发书签和历史授权后注销，正常停服后在复核阶段停止，两项删除与程序移除均未执行。重启读回一条书签和两条历史。
3. 重新授权，保留卸载共六步，第 6 阶段先处理书签再处理历史。原目录重装后，两个计划号分别查到删除一条和两条的回执，两个列表为空。再次写入并分别授权后，七步清空成功。已检查临时安装和上传目录清理。

另在 Ubuntu 运行个人版引擎和模拟协调器的 17 项隔离测试。首轮发现内嵌 Python 的括号错误，修复后全部通过。Server 专项在临时 SQLite 库验证第二项变化时保留首项回执、拒绝跨账号清空并要求重新授权。桌面端仅运行本地权限和布局测试。本轮未以真实桌面窗口发起卸载。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-513-live.log | `17864f47ac600d14768465a1b510bc241d763d579be31677e3520068e5a8ed5d` | [原始输出](evidence/p5-513-live.txt) |
| p5-511-history-pass.log | `c0ae78d727db432840cbbe8ce087a4a69ab05c238d10b829cb60a05137e41c0b` | [原始输出](evidence/p5-511-history-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-512-linux.log | `f09d6fa3cefe29a2b1e31137e27107f072804a34533f5a6f8b6a8fd3117f14ca` |
| p5-511-history.log | `f8b8abc06f9685cedb81bb3947886a0246b5483935fe45e368d3a7dee0a34d45` |
| p5-511-http2.log | `5f72e2d4e15207087fb88ef3a75c55f69008f1c60ffb9ec11fc44102cfd6385c` |
| p5-511-layout2.log | `3a89d030f1be62029ee134de80fc9ca83014ef76f3d520b32ca6fa76fd91557e` |
| p5-511-cap2.log | `ada9c862a65ed7baa88b1c6983818eb6fdcc06c20ab751713ba788f54c031a22` |
| p5-511-winchecks.log | `814469955665c4886fd4066dfad2b91f9373fd2c6994303b63eb71016b38cba0` |
| p5-511-purge.log | `960fc8945e93872341755ff0bb1984ef332bebad724f86b39bc58844336877d3` |
| p5-513-pack.log | `6fab38e0f346718b7263acb52cea512a56bead649fe81c7745dc1bb3c1539977` |

<a id="history-system-482"></a>

### 第 482 轮 Windows 和 Linux 系统版历史与书签联合卸载

生产代码截至 `7500e5fa6`，认证和验收脚本见 `114ca68af`。因生产改动涉及 Core 的授权交接、共享契约、数据清空和卸载引擎，本轮安装完整 Server。两台测试环境各用一个临时普通账号。未使用桌面窗口或 Android 发起授权。

| 安装模式 | 实机操作与核对结果 |
| --- | --- |
| WindowsSystem | Windows 11 Home 隔离虚拟机，使用 [Windows 验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-ExerciseBookmarkUninstallOnly`。完整包 `0.3.0-dev.stateless514` win-x64 的 SHA-256 为 `88ec24b785cd8fcfc4b8426b9afcd60f7cab52d3d683e000fa3afe9f91ba3075`，脚本为 `c737d05f8dafdb580802e8f1fe09fbe2ddbe3d600d9ec3000fbe7f95b3a9cf97`。仅有历史时，未授权清空在服务停止前被拒绝。旧 DELETE 返回 405，重复访问使原评审失效，在线清空回执可查询且拒绝重放。删除书签一条、历史两条，重装后分别核对回执和空列表。已核对临时账号、用户配置、服务、程序和平台数据清理，另行删除本轮暂存目录。 |
| LinuxSystem | Ubuntu 的隔离 systemd-nspawn 使用[第 481 轮](#browser-history-481)的同一 513 包，[引导脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 选用 `--bookmark-uninstall`。对相同网址的再次访问使原历史授权失效。只选书签或只选历史清空时都被拒绝，Server、Guardian、Helper 进程号保持不变。删除书签两条和历史一条，重装后两个回执均可查询，两个列表为空。宿主 Nginx、Squid 和 Docker 保持运行，进程号未变，临时目录和上传件已移除。 |

两种模式都验证了错误用途、撤销和重放拒绝。保留卸载七步，重新安装后写入新数据并分别授权，带组件复核的清空卸载十步。两次均按书签、历史顺序核对第 6 阶段目标和后续程序移除。该项不计为实际运行的第三方组件卸载。Linux 副本取本地输出的 PASS 行，去掉采集器连续重复打印的同一行，保留两次计划号。Windows 副本为回传的 PASS 行。Windows 个人版仍待非管理员桌面与 UAC 验收。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-514-live-pass.log | `42bda73ae56a76d766f565faaf6a53086552d6fadc43a5e300fe350b9d79e958` | [原始输出](evidence/p5-514-live-pass.txt) |
| p5-515-linux-pass.log | `c30ba0c5054d9572c8679d7d542cf10122eb60aea4cf382f9201aa934a6a76f1` | [原始输出](evidence/p5-515-linux-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-514-pack.log | `5109314b85f0395b88ba8da2d9edf98f55d50ce3382f0b0749dc7b96de6fde72` |
| p5-514-live.log | `42bda73ae56a76d766f565faaf6a53086552d6fadc43a5e300fe350b9d79e958` |
| p5-515-linux.log | `3dec9e79599eb2535ff1c1cce5f4d5f4cf3db63cb1c86bfd589c12554e91d99c` |

<a id="native-history-483"></a>

### 第 483 轮 原生 Windows 桌面交接历史授权并保留书签

使用[第 481 轮](#browser-history-481)的 Linux x64 Server 513 和[第 482 轮](#history-system-482)的 Windows x64 Server 514。未更换 Server 代码。为验证实际停服交接、保留卸载和重装回执，分别在隔离实例完整安装。验收脚本见 `9a1a31f58`。Windows x64 自包含桌面验收 ZIP 的 SHA-256 为 `82aeb4ce13bb4feddfa088083e95eb4ac53f747c629d850433f421838a492773`，[Windows 脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 为 `894483960644b0f9499a929f925f0a52cb3b9375fd721c8a72f2003986db520f`。

[桌面程序](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/RecordUninstallHandoffChecks.cs)通过真实登录、外部应用权限代理和 Browser SDK 创建一条书签和两条历史。确认清空期间再次记录相同网址，集合未删除且访问计数变为 2。随后先取消卸载确认，再在原生窗口核对 HWND、两套卸载参数、授权码默认隐藏、主动显示、撤销关闭和字段清空。重复撤销返回 404。第三次确认后保持窗口打开，经私有通道交接新授权。停服后关闭窗口，客户端只能提示按计划号核对撤销结果。保留卸载只授权历史，保留书签。重装后核对原安装身份、旧授权重放拒绝、历史回执删除数量 2、空历史列表和书签原 ID、标题、网址。

| 安装模式 | 现场与结果 |
| --- | --- |
| LinuxSystem | [隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh) 使用 `--history-desktop`，[客户端驱动](../../Tests/Deployment/linux_uninstall_clients.py)使用 `kind="history"`。Windows 客户端经 SSH 私有通道接入 Ubuntu 上的隔离 systemd 服务。已撤销的授权、未授权清空和只授权历史的清空均在停服前被拒绝。保留卸载后由原账号经 HTTP 复核，移除测试书签后完成清空。宿主 Nginx、Squid、Docker 进程号未变，已清理临时目录。另复跑原书签交接场景。 |
| WindowsSystem | Windows 11 Home 隔离虚拟机，`-ExerciseHistoryDesktopOnly`。桌面进程与系统服务在同一虚拟机。保留书签阻止了仅授权历史的清空。保留卸载后由桌面 SDK 复核原记录，按 ID 删除测试书签，再用新历史和新授权完成清空。临时账号和配置、服务、程序、平台数据和本轮暂存目录已清理。 |

本次自动调用正式视图模型命令，通过回调确认并读取原生窗口控件，窗口透明以保护授权码。未验证人工点击、像素显示、完整桌面包加载或 Windows 个人版 UAC。Linux 原书签回归使用无头窗口。仓库副本仅保留通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-516-live-pass.log | `05aa052b2e520c80704a0905ce0137bec1d760f61f08e7ec66c93efdcb175ac8` | [原始输出](evidence/p5-516-live-pass.txt) |
| p5-516-linux-pass.log | `052e54d5eae1bff23adc8c8965753d5aad520c08410af64e6376ddc4811ae618` | [原始输出](evidence/p5-516-linux-pass.txt) |
| p5-517-bookmark-pass.log | `580abdd1399663e7df90291a409c43d19203d0b7573204a72204fef037f9bfab` | [原始输出](evidence/p5-517-bookmark-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-516-live.log | `05aa052b2e520c80704a0905ce0137bec1d760f61f08e7ec66c93efdcb175ac8` |
| p5-516-linux.log | `06faebc9654c3cc9df5a7859dc33c0138abdffc8a636f18a5cc17955de231ed2` |
| p5-517-bookmark.log | `74a139a4d1b4e622659bcebf6f3f5c5166e3d0d31361c37b4af1426a7fcbc706` |
| p5-516-publish.log | `92bf25b576a50c8fcf8d5656c230e485df9019f64de002236b893c713d3fc2f3` |

<a id="certificate-removal-484"></a>

### 第 484 轮 Linux 系统版在线删除单张证书与 HTTPS 恢复

生产代码 `8ce0cd032`、`94693b981`，验收脚本 `d726287df`。宿主 Core、共享 Protocol、提权目标和证书存储都发生了变化，且要检查整机清空预检与卸载，使用完整 Linux x64 Server 0.3.0-dev.stateless520，ZIP 的 SHA-256 为 `efabe33a6243fbe2681b5643a3eacee6ee170a588725327a71c53234000ac213`。在授权的 Ubuntu 宿主上用[隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh)的 `--certificate-removal` 启动一次性 systemd-nspawn。仅在隔离实例创建 PAM 测试账号并授权实际安装的 Helper。验收流程见[引导后检查](../../Tests/Deployment/linux_system_guardian_live.py)及[认证请求](../../Tests/Deployment/linux_system_authenticated.py)。

| 场景 | LinuxSystem 实测 |
| --- | --- |
| 签发和清空保护 | 私有回环 HTTPS，以安装生成的启动证书为信任锚。签发一张本地自签名证书。平台清空同时报告证书材料与元数据保留，退出 66，Core、Guardian 和 Helper 的 PID 未变。 |
| 绑定和评审 | 记录换绑前的评审，部署到默认 Kestrel 绑定，核对实际 TLS 叶指纹和修订变化。缺失精确授权返回 403，旧授权目标及缺少修订的请求返回 400。对换绑前的修订取得精确授权后，旧评审操作失败，回执为 `certificate.removal_changed`，TLS 仍提供已部署的证书。 |
| 不明文件 | 在证书目录新增测试文件，详情不再提供删除评审。先前的授权不能跨修订提交。按原评审修订重新取得匹配的授权后，操作以 `certificate.material_unavailable` 失败，文件和握手指纹保持不变。 |
| 删除和恢复 | 移除测试文件后确认评审与换绑后的修订一致。用新请求键删除，目录消失，详情 404，列表为空，TLS 恢复到原启动证书。相同请求键和修订返回原操作，改用已获授权的另一修订返回 409。主动重启 Core 后重新登录，仍须重新取得精确授权，再次取回同一个成功回执。Guardian、Helper 进程未重启。最终完成清空卸载并回收实例和上传文件，宿主 Nginx、Squid、Docker 进程号未变。 |

519 版首轮缺少隔离测试账号调用 Helper 的权限，补充后发现普通管理员会话在未单独授权删除时可入队。520 版改为按证书号和修订精确授权后复验通过。仓库副本来自 520 版含重启的复验，仅取通过行并按原顺序去重。

本机通过服务端 `--certificate-binding-only`、`--certificate-replay-only`、`--host-operation-authorization-only`，桌面 `--certificates-only`。Android 证书及 WebPublishingWire 专项 89 项单元测试通过。此轮覆盖在线独立删除及随后平台清空，未执行卸载第 6 阶段证书交接。未覆盖其他安装模式、实机双端界面、公共 CA、真实 Nginx 站点或断电恢复。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-520-restart-pass.log | `5b58ad4bc60820ebb8433c8f173682f40b30dded2b9b8a4751fa2f24dfdcd67e` | [原始输出](evidence/p5-520-restart-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-520-restart.log | `371329bf61773a5cb4a8e81b8a24336f007a2c0c6784619fb9ac39963472ccbe` |
| p5-520-linux.log | `f317942a6f26985da3008ca8599b8e22f9420703e31602bfe4c06103bbcf595c` |
| p5-520-pack.log | `2e5d3e499b08d7358b0e648e27df16bf45dcc1af6f97dfe596da33ab485cef9d` |
| p5-520-binding.log | `4e3a1b4366efddb35242ff347471cd964dd782925f970968184fb44f7222f360` |
| p5-520-authorization.log | `3eb6942ad195fd536243d7eb5e3162cf8a497dc1ba4f434cee3080799f3f41bc` |
| p5-520-replay.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| p5-520-desktop.log | `33f8b9fcc8268f72686daf8fcd1fe9462efa8c15b97ded3cf9c1e0a4d4da0006` |
| p5-519-android2.log | `13529c13c05558c8ee8e627bb02032d3e64259e76248bac6806e8b5dd012dd2c` |

<a id="certificate-uninstall-485"></a>

### 第 485 轮 Linux 系统版第 6 阶段单张证书交接

生产提交 `9304ff5ee`，实机脚本 `3d626743f`。本轮改变了宿主 Core、共享协议、控制端授权、停服后的协调器和卸载引擎，使用完整 Linux x64 Server 0.3.0-dev.stateless521，ZIP 的 SHA-256 为 `20ce83298b52e538529b800d66dc50f2865fdcbc784b212205c420930e546543`。在 Ubuntu 测试宿主使用[隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh)的 `--certificate-uninstall`，实例仅有私有回环网络。使用真实 PAM 账号、系统服务、专属 Helper、[HTTPS 请求](../../Tests/Deployment/linux_system_authenticated.py)和[平台卸载器](../../Tests/Deployment/linux_system_guardian_live.py)。

| 现场检查 | LinuxSystem 结果 |
| --- | --- |
| 材料和授权 | 安装后签发本地证书，直接清空因证书元数据及材料被拒绝。换绑后验证握手叶指纹，旧评审不能删除新绑定。另签发一张保留证书。未确认、篡改主域名、缺少对应计划的管理员授权、重用评审都无法签发有效授权。第一份授权撤销后再次撤销返回 404，第二份计划在执行前查不到回执。 |
| 停服前检查 | 使用已撤销授权返回 66，合并清空返回 64。Core、Guardian 和 Helper 的进程号保持不变。 |
| 保留卸载 | 平台计划 `uplan-fef35bf0c3414e478bc68ecc533e520d` 的第 6 阶段回执与所选证书号一致。程序已移除，平台数据保留。被选目录不存在，另一张证书的稳定路径私钥文件 inode 未变。 |
| 重装与回执 | 安装身份相同，旧授权重放返回 66。原账号读取业务计划 `uplan-d65f991aba4a406ab9953a80480694e5`，回执仅含计划号、所选证书号和已删除版本数 1。原详情 404，Kestrel 未再注册该证书。保留证书的 ID 和 SHA-256 指纹未变。 |
| 回收 | 单独评审并在线移除保留的测试证书，再按 `uplan-d7bf9d0e5cb8499a97f99b5385b183d6` 完成清空。私有系统、暂存目录和上传包已清理，宿主 Nginx、Squid 和 Docker 的进程号未变。 |

本机 `--p5-uninstall-only` 覆盖默认及已登记自定义目录、拒绝未经登记的根、封存时授权失效、异常台账、触发器、单次消费及回执账号隔离。`--host-operation-authorization-only` 验证同一证书和修订的在线删除授权不能代替卸载授权，另一份计划也不能复用。Windows 只运行[参数和回执检查](../../Tests/Deployment/WindowsComposeUninstallChecks.ps1)。未覆盖 Windows 系统版整机、桌面或 Android 交接、外部站点、公共 CA 和断电。仓库实机副本仅取通过行并按原顺序去重。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-521-first-pass.log | `20cc8ab763d81ad403c365b3d0d0dcfd41be90a7cddb5bca246d493fa5d69720` | [原始输出](evidence/p5-521-first-pass.txt) |
| p5-521-shell.log | `3889a8f8f97fcc19bb00edd908d1b88aa9f6962c13ff06abd1f36c86724ea04c` | [原始输出](evidence/p5-521-shell.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-521-first.log | `db4a5c01e99ef69bf15aeaefac5bd93b807c82a01c95b8995d2ccf0f3181dd96` |
| p5-521-pack.log | `708ed98cddc838639f33115e03d3b22389c8fdc42b9c3a080962f0023dd3ecc4` |
| p5-521-p5.log | `054a6c5e0b47dd732bbca7777829f13e7c104672581c455c757280235d112ffa` |
| p5-521-authorization.log | `d15cd3814c223eacc8d2c7eb04c2deb5e930268f148de08e3bca5192be448d72` |
| p5-521-binding.log | `7d364b9cb7721d52142d1ee6590c488d4bb1bd67c0cf6dd57edccef4f1cd22fa` |

<a id="certificate-uninstall-486"></a>

### 第 486 轮 Windows 系统版单张证书交接和回执

生产提交 `9304ff5ee`，脚本 `1ffdfbd54`。Core、共享协议和停服后的卸载协调器均有变化，需完整部署。Windows 11 家庭版隔离虚拟机安装 Windows x64 Server 0.3.0-dev.stateless522，ZIP 的 SHA-256 为 `7878b5a2bf947a6bcd3dad958ee4be5fd5e4f127913fee7b2d45a9f8643641c9`。在[系统验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)中使用 `-ExerciseCertificateUninstallOnly`，以临时本地管理员登录，[HTTPS 客户端](../../Tests/Deployment/WindowsCertificateFixtureClient.ps1)按 SHA-256 指纹校验证书。

| 现场检查 | WindowsSystem 结果 |
| --- | --- |
| 在线保护 | 初始 HTTPS 可用，签发一张自签名证书并切为默认，重新连接验证新指纹。在线删除缺少授权返回 403，缺少修订号返回 400，旧评审提交后任务以 `certificate.removal_changed` 结束，新指纹仍有效。 |
| 授权与停服 | 另签发一张保留证书。未确认、篡改域名、缺少指定计划提权、重复签发、二次撤销和提前查回执均被拒绝。撤销的授权或有效授权与清空混用时，六项服务的进程号未变。 |
| 第 6 阶段 | 平台计划 `uplan-d778c54e6fa24319bc2134a0c39c2210` 只处理指定证书，程序与该证书目录已移除，另一张证书目录内各文件 SHA-256 集合不变。 |
| 重装与清理 | 保留安装身份，按引导证书指纹重连，拒绝重放。业务计划 `uplan-9a75cdb0706946abbfdd289c49a53a72` 返回同一证书号、删除 1 个版本。已删详情 404，Kestrel 登记已清除。另一张证书的 ID 和指纹不变，独立评审后在线删除，再清空。测试账号、配置文件、安装目录、服务、平台数据和暂存目录已清理。 |

本轮只覆盖系统版回环 HTTPS 和真实脚本交接。未使用个人版、桌面授权窗口或 Android 界面。仓库副本仅包含通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-522-live-pass.log | `7dec320f65c2eb38321a2f1f28b0d28b11b2a84fc691860ce365ba7353d250b7` | [原始输出](evidence/p5-522-live-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-522-live.log | `7dec320f65c2eb38321a2f1f28b0d28b11b2a84fc691860ce365ba7353d250b7` |
| p5-522-pack.log | `4bdc4864a0c7731f82455c17a5453fdcaf654aa510a0397628504366fc15e090` |

<a id="certificate-uninstall-487"></a>

### 第 487 轮 Windows 桌面证书授权与系统版卸载

桌面提交 `1fe069a7d`，验收脚本 `f855f23c3`。在 Windows 11 家庭版隔离虚拟机使用[系统验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)的 `-ExerciseCertificateDesktopOnly`。本轮验证平台卸载、Core 停服封存和同身份重装，使用完整 Server 0.3.0-dev.stateless522，ZIP 的 SHA-256 为 `7878b5a2bf947a6bcd3dad958ee4be5fd5e4f127913fee7b2d45a9f8643641c9`。Windows x64 自包含[桌面验收程序](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/CertificateUninstallHandoffChecks.cs)的 ZIP 摘要为 `c1032dfa72a67f42caf3afb44955d1c804a4a614441d197a8d20d29488965d1f`。

| 现场检查 | WindowsSystem 结果 |
| --- | --- |
| 连接和评审 | 先验证第 486 轮的 HTTPS 换绑及拒绝路径。临时管理员从原生 HWND 启动桌面证书管理器 1.0.4，按当前默认证书指纹登录。证书清单有两张。确认回调核对主域名、指纹、默认绑定影响及计划号，第一次取消。 |
| 授权与撤销 | 桌面使用实际权限层、HTTP 客户端和管理员提权。授权码默认隐藏，界面同时列出两种系统版的参数。显示后关闭首个弹窗，码被清空，重复撤销返回 404。重新签发后仅从显示控件经私有管道交接。先前脚本签发和桌面撤销的两份授权均在停服前被拒绝，服务进程号未变。 |
| 卸载和重装 | 平台计划 `uplan-725ad7c5261243409541f37b09b8a6c5` 的第 6 阶段仅移除所选证书，另一张证书文件哈希不变。停服后关闭窗口，控件清空并提示撤销结果未知。重装后核对引导 TLS、安装身份、旧授权拒绝和业务计划 `uplan-e5d00a62288249aea98705cd3f190297` 的单版本删除回执。 |
| 回收 | 单独评审后在线移除剩余测试证书，清空安装。临时账号、配置文件、服务、平台目录及测试暂存目录均已移除。 |

测试程序自动选择证书和确认评审，在透明窗口内读取生产弹窗控件。重装回执由 HTTPS 脚本读取。未覆盖人工操作、个人版和 Linux 连接。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-525-live-pass.log | `83d9aabc53d1df07e1179df9a60103cec41a0297fb261050b07ad4765e14454e` | [原始输出](evidence/p5-525-live-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-525-live.log | `83d9aabc53d1df07e1179df9a60103cec41a0297fb261050b07ad4765e14454e` |
| p5-525-publish.log | `1322b51d8896ca2225f888140a5f08fc10cbea0a4adfdde008ff50e34a904c24` |

<a id="certificate-uninstall-488"></a>

### 第 488 轮 Android 证书授权与 Windows 系统版卸载

应用提交 `23df4255e`，测试提交 `68eee9104`。Windows 11 家庭版隔离虚拟机运行完整 Server 0.3.0-dev.stateless522，ZIP 的 SHA-256 为 `7878b5a2bf947a6bcd3dad958ee4be5fd5e4f127913fee7b2d45a9f8643641c9`。真实停服、平台卸载及重装需完整部署。用[系统版驱动](../../Tests/Deployment/android_system_handoff.py)的 `--kind certificate` 连接只读 Medium_Phone 模拟器的[证书交接用例](../../Client/RelaxKonOS.Client.Android/app/src/androidTest/java/app/relaxkonos/mobile/ui/manage/certificates/CertificateHandoffReviewTest.kt)。独立调试 APK 的 SHA-256 为 `a74cbebe6980d41657544ffc346e920a3a4cd7237937d250ba648245cde8cc30`，本轮通过的测试 APK 为 `b3312d3e915f673b3f1adcaf1d4d5b114c25245019a44aa9f904f705f90009c5`。

首轮登录检查未通过。应用对每条 HTTPS 连接使用自身的信任管理器，测试端设置进程默认 TLS 工厂无法确认新证书。已通过线上评审逐张清理首轮的两张测试证书并卸载。复验从空白安装启动，使用应用内匿名探测和指纹评审，在指定计划提权时由测试程序提供临时管理员凭据。

| 现场检查 | WindowsSystem 结果 |
| --- | --- |
| 连接和选择 | 实际服务完成换绑，测试端核对 HTTPS 叶指纹，Android 控制端登录并在两张证书中选择默认证书。 |
| 界面交接 | 取消评审、首次签发并撤销、重新签发和显示通过。由私有管道交接当前弹窗的授权对象。已撤销和已替换授权均在停服前被拒绝。 |
| 卸载与关闭 | 平台计划 `uplan-f01e74e881fc4025bd367708715c0fad` 仅处理目标证书，另一张证书目录的文件哈希未变。停服后关闭窗口，应用清空授权并提示撤销结果未知。Android 仪器测试 1 项通过。 |
| 重装与回收 | 重装身份相同，引导 TLS 恢复，旧授权重放被拒。业务计划 `uplan-d31718c344424d70be950250bd56ac05` 对应所选证书和一个版本。另一张证书核对后在线移除，随后清空安装。临时账号、虚拟机暂存目录、ADB 及 SSH 转发已清理。 |

核对回执使用 Windows 端 HTTPS 脚本。未覆盖物理手机、人工输入、个人版或公共 CA。首轮日志仅记录摘要，通过轮仓库副本仅保留通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-526-android-trustlive-pass.log | `370a4441cacfa9246470ca93147cb0ecd96ea933861fe3902fadea155fab9fc0` | [原始输出](evidence/p5-526-android-trustlive-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-526-android-live.log | `70ee7a77042bed0ef0d38c60d56cd9d77db0a47f9e6cf2a1214d7f7812e7489b` |
| p5-526-android-trustlive.log | `370a4441cacfa9246470ca93147cb0ecd96ea933861fe3902fadea155fab9fc0` |
| p5-526-android-trust.log | `a5e0e840bcfd17925f366e992122c630f1ce84038cacb0964f03f83e4c8ed94d` |

<a id="certificate-uninstall-489"></a>

### 第 489 轮 Linux 系统版的桌面和 Android 证书交接

[驱动与测试程序](../../Tests/Deployment/linux_uninstall_clients.py)提交 `ed4cc7a7b`，生产提交 `9304ff5ee`、`1fe069a7d`、`23df4255e`。在同一 Ubuntu 宿主上依次创建两个独立的 systemd 隔离实例，分别执行[完整引导](../../Tests/Deployment/linux_system_guardian_boot.sh)的 `--certificate-desktop` 与 `--certificate-android`。两次都验证 Core 停服封存、平台卸载器和重装，使用完整 Linux x64 Server 0.3.0-dev.stateless521。ZIP SHA-256 为 `20ce83298b52e538529b800d66dc50f2865fdcbc784b212205c420930e546543`。Windows 自包含桌面验收程序主 DLL 的 SHA-256 为 `31aced2df8519c69d26d3f22d0db4dada49d3f7155d73e2e3416603e6193cc8f`。Android 使用只读 Medium_Phone 模拟器和隔离包名，本轮仪器测试 APK 的 SHA-256 为 `d6633d4f58caf71e17400d7d92b7bd3db5508927edd62d6157d8d862a8ac66db`。

| 客户端 | 保留卸载计划 | 业务回执 | 最终清空计划 |
| --- | --- | --- | --- |
| Windows 原生桌面 | `uplan-5c6d77632af240b08f6bbb29933e8d44` | `uplan-c7ddd42f649c420b8ae01e3ba9c3f4fd` | `uplan-4d1eee99352b463fb001c189d04d6888` |
| Android 模拟器 | `uplan-d323d407714f41788586df18610caade` | `uplan-2506c65c30fd4701ac4893fdf49d0ff8` | `uplan-ce90ecf3197442bfbcbe60676e18068d` |

两次均先通过第 485 轮的自签名签发、清空阻断、Kestrel 换绑、旧评审拒绝和接口授权检查。客户端按隔离实例提供的叶指纹登录，检查清单和默认绑定，取消一次评审，再签发、撤销、重新签发。桌面由确认回调选择并从实际显示控件取码。Android 由 Compose 仪器测试操作界面，核对显示状态后读取当前弹窗授权对象。两端都经私有通道交接。之前会话的授权、已撤销授权和混用清空均在停服前失败，Core、Guardian、Helper 进程号未变。

第 6 阶段移除指定证书目录，保留另一张证书的稳定路径私钥文件 inode。停服后窗口清空授权并提示撤销结果未知。安装身份不变，旧授权重放被拒。原账号通过 HTTPS 脚本读取单版本回执，确认已删证书不再登记、另一张证书 ID 和指纹不变。单独评审及在线删除剩余测试证书后清空安装。两次隔离引导均退出成功，宿主 Nginx、Squid、Docker 进程号未变。上传目录、交接目录、临时转发和只读模拟器已清理。

仅覆盖系统版、隔离 PAM 账号和本地自签名证书。未覆盖实体移动设备、人工输入、公共 CA 或断电。仓库副本保留通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-527-desktop1-pass.log | `8dd007d5e3b5ecc9b1828c55a7ba74ab8798438ae4a5e7ba4c7aa9b1ae9edd36` | [原始输出](evidence/p5-527-desktop1-pass.txt) |
| p5-527-android1-pass.log | `073b32692deadb90f148e122c477c64bda22554907281c461e9a36ec29edbd22` | [原始输出](evidence/p5-527-android1-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-527-android1.log | `9b06b37053672e32207f7ee20afbacb3cef9c4c044501ec218592a9eee26c717` |
| p5-527-desktop1.log | `764219a435649834f00fe39d007e7410c3a84949e5da9d0097db697cce86de29` |
| p5-527-publish.log | `2b7cb4985530a4c071c1b406c09d22a241308146a4605d415a5368cc9aa3a5b8` |
| p5-527-android-linux.log | `f43a5bf1ddf550ba15a5f9fed1bcde13ee3b23575fcbec4c86c46f8642f764dd` |

<a id="inbound-uninstall-490"></a>

### 第 490 轮 Linux 系统版入站凭据交接与重装

生产提交 `8efc985b9`、`294edd619`、`3df601ad1`、`44118ba49` 及响应头与验收脚本 `84eba80f9`。在 Ubuntu 的临时 systemd-nspawn 实例运行[引导脚本](../../Tests/Deployment/linux_system_guardian_boot.sh)的 `--inbound-uninstall`，使用真实 PAM 和回环 TLS。共享协议、Core、账本与卸载器一起变更，安装完整 Linux x64 Server 0.3.0-dev.stateless533，ZIP SHA-256 为 `18ae1782cc73cbc0f36c0757eae235b283fd39171883724be06b58108c76bf93`。

- 最初两次 REALITY 草稿尝试未通过配置保存。该预设生成密钥依赖已安装的 sing-box，实例没有安装引擎。通过的测试使用禁用的 Trojan 入站和占位证书 ID，只核对未发布的凭据，不验证监听、实际流量或已发布材料清退。
- [在线检查](../../Tests/Deployment/linux_system_authenticated.py)创建三条凭据，先拒绝无请求体及密值轮换前的旧确认，再按新修订删除一条。启用凭据、修改评审名称、未确认和已撤销评审均被拒绝。
- [卸载检查](../../Tests/Deployment/linux_system_guardian_live.py)验证已撤销授权和清空组合在停服前被阻止，原服务 PID 不变。保留计划 `uplan-a4a2259446524b158d3f428df546ac1f` 的第 6 阶段只选择获准凭据。原安装身份重装后，旧授权不可重放，保留项 ID 与启用状态正确，账号和工作区查到 `uplan-d1bb762242984691a498ceec14d3cfed` 回执。
- 最后保留卸载，销毁临时实例并清理上传文件，宿主 Nginx、Squid、Docker 的 PID 未变。以下副本保留每种 PASS 输出首次出现的行，去除采集器重复转发。桌面与 Android 卸载窗口另验。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-533-linux3-pass.log | `2d20508370db832c8a82d266f66de66e509573de14fdc1b72ba3fa6e57bddba6` | [原始输出](evidence/p5-533-linux3-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-533-pack.log | `88b0c6c7119345d25f1a149dc21c7ef724d57a97a93dd9c491dbe92f418b339f` |
| p5-531-p5.log | `0820c477c84dd544bf0092211a61765927e1b9f401f47902417b60129b14db36` |
| p5-531-proxy.log | `2ee1ccc7b878ab696c246d39da7d893b246c6c79f08a39e2a093493863baa58a` |
| p5-528-android-tests.log | `a9a1879d8a4a1edd1e58347b8848ed1c05f8e5c0c7d316f966c99e9ac9a5ac0f` |
| p5-528-desktop.log | `ad119e65ed3675e8b96a255bfce045d5e7af0ba989315d95cc705997713a6902` |

<a id="inbound-uninstall-491"></a>

### 第 491 轮 Windows 系统版入站凭据交接与重装

使用 Windows 11 Home 独立虚拟机、PowerShell 7.6.11、临时本地账号与回环 HTTPS。生产版本对应 `84eba80f9`，[验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)提交 `48acebc5f`，参数 `-Mode windowsSystem -ExerciseInboundUninstallOnly -ConfirmMachineChanges`。共享协议、Core、加密账本和卸载脚本共同变更，故安装完整 Windows x64 Server 0.3.0-dev.stateless534，ZIP SHA-256 为 `4e260f6fe5a1a36134dd0925652d5b591176dbbf288db1fdc792a3a18ed4e044`。

- 从空安装开始，核对包、脚本和 HTTPS 测试客户端摘要。禁用的 Trojan 入站草稿使用占位证书 ID。确认无请求体和已轮换的在线删除失败，按最新修订删除成功。启用凭据、未确认、已撤销或已消费授权均不可执行，清空数据组合在停服前被拒绝。
- 保留卸载计划 `uplan-7d7605ec9a34478b90e68e600c855e5d` 第 6 阶段只包含所选的入站凭据。原安装身份重装后，重放授权失败，查询到 `uplan-c9b6b32964b44a3faffbd48decf36587`，凭据 ID 匹配，另一条启用且未发布的凭据保留。
- 产品验收以重装核对结束。随后保留卸载，脚本核对安装 ID 与无链接路径，只移除测试生成的账本、到期索引和授权头，重装后执行新清空计划。临时账号、用户配置、服务、程序、数据和上传目录均已清理。下表副本仅提取两份日志的 PASS 行。
- 未覆盖个人版、已发布材料回收、代理流量或真实客户端授权窗口。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-534-win-pass.log | `36c70b652bb83cf7e9bb6236a1e2307f95e01b791ec986dd5ebc905d9c279c9b` | [原始输出](evidence/p5-534-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-534-pack.log | `38a5e3eab4780ae0d95baaff2ad115f85ea03c850a0eb68bfdcb091b1d38764a` |
| p5-534-win1.log | `834ad89652f037a307abe3af46abb2199453ce50927183beb8282093e7b30ba9` |
| p5-534-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="inbound-uninstall-492"></a>

### 第 492 轮 桌面与 Android 向 Linux 系统版交接入站凭据

桌面提交 `e6ee00a8a`，Android 提交 `d93e5a5e2`，[客户端与驱动](../../Tests/Deployment/linux_uninstall_clients.py)提交 `57a4daea6`。在两个独立的 Ubuntu systemd-nspawn 实例分别执行 `--inbound-desktop` 和 `--inbound-android`。为复核 Core 停服、Helper 卸载与重装，复用[第 490 轮](#inbound-uninstall-490)的完整 Linux x64 Server 533。客户端经私有回环转发、HTTPS 叶指纹核对与 PAM 登录。

| 客户端 | 保留卸载计划 | 业务回执 | 最后一次保留卸载 |
| --- | --- | --- | --- |
| Windows 原生桌面 | `uplan-1fa624ab37a145bda39e06d05d84ec23` | `uplan-feb20b2e8a924c9c921b3f776221a219` | `uplan-99a481f80f9740a2a52bb211223fd50b` |
| Android 只读模拟器 | `uplan-21b8a52725ad4725ac72f04fefc24b39` | `uplan-23bfb054eba5414ea78ed1f761d0fe4e` | `uplan-2fc4025785b8402a941d22596a44bf95` |

- 桌面在隐藏原生窗口内加载工作区，确认回调依次取消和确认，从显示控件取码。验收程序 DLL SHA-256 为 `638b548cf237433e90cbcd8ec96a6d26594bf5e74efcee0e9ad97fd1fc0e0afe`。
- Android 使用 Medium_Phone 和独立包名，Compose 仪器测试操作按钮，核对显示状态后读取当前授权对象。应用与测试 APK SHA-256 分别为 `98cc0a1afe842f159f1aa78661b480b27be80dcf83cdc2c4d366b90a5f410ee5` 和 `ce07e9d15370b399a7262d31f35fa46886dc40a87aa258efacc86dd36b3edb0f`。三项模拟网关界面测试通过。首次在线交接时另一测试应用切到前台，Activity 暂停，授权保持检查失败。保留后台清码逻辑，使用同一 APK 前台重跑通过。
- 两端均取消一次评审，再签发、撤销和重新签发。先前授权、已撤销授权与清空组合在停服前被拒绝。第 6 阶段只处理指定未发布凭据。停服后关闭窗口，授权被清除并提示撤销结果未知。原身份重装后，脚本核对业务回执、同级凭据和重放拒绝。两次引导均退出成功，临时交接目录、上传目录及转发已清理，宿主 Nginx、Squid、Docker 进程号不变。
- 仅覆盖禁用草稿。未验实体手机、人工输入或代理流量。仓库副本各提取 16 行 PASS。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-537-desktop1-pass.log | `efd57a78fed8a17514c0caa19f14e78d7f27f9e24d998845f25d65a9ac6ae236` | [原始输出](evidence/p5-537-desktop1-pass.txt) |
| p5-537-android2-pass.log | `32b0af2070fb54d163cef1f01bed1cf9bdce6c187f908fa757e1aaf9ef457181` | [原始输出](evidence/p5-537-android2-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-537-desktop.log | `ffb165fd300bbf687754420aa93af47096220fe1662fcdf1dd5cd700ecaf33a9` |
| p5-537-android-isolated.log | `f3c7421ca55ce21275a886b8fb6d22685eda9af38baa9c707571a2eed8b17c70` |
| p5-536-flow2.log | `b8983ffe8ba38cdefbe9b30256981d7076873bb3fc84c04d713a94fe71a9e1c6` |

<a id="inbound-uninstall-493"></a>

### 第 493 轮 桌面与 Android 向 Windows 系统版交接入站凭据

在 Windows 11 Home 隔离虚拟机上复用[第 491 轮](#inbound-uninstall-491)的完整 Windows x64 Server 534，验证共享 Core、独立到期服务和卸载器。客户端对应[第 492 轮](#inbound-uninstall-492)的提交和相同的 Android APK。Windows 自包含桌面验收包 SHA-256 为 `863adface2d6074194166f49805f032aeac074eac3b97eec821d7e87d595264b`。使用 [Windows 脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)的 `-ExerciseInboundDesktopOnly` 和[移动端驱动](../../Tests/Deployment/android_system_handoff.py)的 `--kind inbound`，提交 `0519f58b9`。桌面轮脚本 SHA-256 为 `674fefc852a0970af0d1101dc85438246c06718a5a1e1e5a876f6b324cdc1bbe`，补充 Android 证书身份后为 `45116506c35bc9fa314dad73c2e29cb35bb201e374d8f6a2a618f89ce6a8600b`。

| 客户端 | 保留卸载计划 | 重装后的业务回执 |
| --- | --- | --- |
| 虚拟机内原生桌面 | `uplan-b1859551aeee4c8a8da10c3eddd0d09b` | `uplan-f7d108348cad49488ee6c43323f2f926` |
| 跨机 Android 模拟器 | `uplan-470638dd4efd465c9ad2f2151e2f9ea1` | `uplan-32e8297eede24a99996dc6aaa5a3cd4f` |

- 两端分别使用空安装、临时 Windows 账号和固定叶指纹。桌面自动响应确认并读取显示控件。Android 首轮通过指纹审查后登录失败，默认引导证书只列出 localhost。为测试证书增加回环 IP 的 SAN 后，同一 APK 使用原有主机名校验完成登录。通过 Compose 操作确认和显示按钮，核对弹窗后经私有通道取码。
- 首轮失败后保留卸载，清理测试账本、索引与授权头。正常停服还封存了两份候选文件，重装后的清空预检报告 `proxy.inbound` 并保留数据。复核安装记录及文件清单后再次保留卸载，单独清理这两份测试候选并重装清空。表中清理记录只用于说明失败轮处置。
- 两个通过轮均核对已撤销和已替换的授权在停服前被拒绝。第 6 阶段只处理所选未发布凭据，窗口关闭后清除授权码并提示无法确认撤销。重装身份保持不变，原授权无法重放，脚本通过 HTTPS 核对回执、目标 ID 和保留项。确认清理测试材料后重新安装并按新计划清空。虚拟机临时账号、暂存目录、转发和只读模拟器已清理。
- 仅验系统版、禁用草稿和自动化操作。未覆盖个人版、实体手机、实际代理流量或已发布材料。仓库副本提取各轮 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-538-desktop-pass.log | `2dfd8fcd544800224a61939b0527c7adda579d3f7e25d95971565a50b198d279` | [原始输出](evidence/p5-538-desktop-pass.txt) |
| p5-541-android-pass.log | `03a65bcc65bf60cb2d997540732b2475b8d48fa370b644c979d54530ed1452cd` | [原始输出](evidence/p5-541-android-pass.txt) |
| p5-539-cleanup-pass.log | `809d92af1d775d2acf4ab527ccd780762fbf835c206f508fa0ec49467bb7b34b` | [原始输出](evidence/p5-539-cleanup-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-538-publish.log | `75c3cdc88ff4e2f197def587fcd6b210be55eb943023fd258814d3125eda7097` |
| p5-539-android-live.log | `2982ba87d72b21dd568d1abfa7846ea134b0de333341fd9a145385ac2a9d8e09` |
| p5-539-recovery.log | `55b73d6d6b7bcdeaf52a701237ff3f6760f4d52c87b3b57cba00441c9345567b` |

<a id="inbound-uninstall-494"></a>

### 第 494 轮 两种系统版在入站账本缺失时保护残留文件

[第 493 轮](#inbound-uninstall-493)清理中出现原文件已移除、两份候选单独保留的状态。本地先复现原文件均缺失时将残留候选当作空库的错误。修复 `4b79e826b` 后，独立候选账本、候选授权头、到期索引及其临时文件均触发恢复要求。读、到期调度和写入检查通过，原文件字节保持不变。执行 ProxyServer 回归、Server 的 `--purge-ledger-cli-only` 和 `--p5-uninstall-only` 通过。

跨 Core、到期服务、重装和平台卸载器，故分别部署完整 x64 Server。Windows 使用[系统版验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) `-ExerciseInboundUninstallOnly`，提交 `c4ae3fda0`。Ubuntu 通过[临时隔离引导](../../Tests/Deployment/linux_system_guardian_boot.sh)执行 `--inbound-uninstall`，包含 [Linux 卸载器](../../deployment/bootstrap/uninstall-relaxkonos.sh)和接口验收更新 `112e93f4c`。

| 模式 | 版本与 ZIP SHA-256 | 通过的检查 |
| --- | --- | --- |
| WindowsSystem | 0.3.0-dev.stateless542 `b1f91ab0a5f7d926793b548753a4d44ce5bdb82ff1da57159c3b4556ae28bdd3` | 逐一放置四种残留文件。读取凭据和提交主体变更均返回 409 及 `proxy_server.recovery_required`，清空在停服前被拒绝，进程号和测试文件摘要不变。每次核对后只删除测试文件，空清单恢复。 |
| LinuxSystem | 0.3.0-dev.stateless544 `94c942c11349b72bbedf0ca5925e7d5a4edd824d8952aac10b034a1e721fc246` | 分别放置外部授权目录下的候选、临时、正式授权头及数据树内的候选账本、到期索引。五次清空均以 `proxy.inbound` 拒绝，Core、Guardian、Helper 与独立到期服务 PID 不变。仅有外部候选授权头时，通过 PAM 与 TLS 验证读取及入队均返回上述 409。 |

两种模式随后完成禁用草稿的正常授权和第 6 阶段处理。Windows 卸载计划 `uplan-2ab842e1cd1345e2af160c6762fb44b3`，重装业务回执 `uplan-3a03e06572e34024883f731b9e94a203`。Linux 卸载计划 `uplan-19219250b094486193194982627e8e7c`，重装业务回执 `uplan-64007443378d453681c06bbf6428d9a9`。两次均核对安装身份、同级保留和重放拒绝。Windows 已清理临时账号、服务、程序、数据及暂存文件。Linux 最后保留卸载并销毁临时实例，宿主 Nginx、Squid、Docker 进程号未变。

测试在隔离环境构造残留文件，未模拟物理断电或完整身份与全部材料同时回退。仓库副本只收录 PASS 行，Linux 去除重复转发。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-542-win-pass.log | `0b1206ae797a76869d74accce1bf5d80cf6990154c92ccff9d14b357b0c82790` | [原始输出](evidence/p5-542-win-pass.txt) |
| p5-544-linux-pass.log | `6febd228ac8fce5a3808ee2df18504957746faccdad4bae7f202975d1a49a09f` | [原始输出](evidence/p5-544-linux-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-540-red.log | `85e5338d1723b2eb684544454fc1e5815561dfba3b712f5b0a51928c822d01bd` |
| p5-540-proxy.log | `23c6cd34d60125d8a306d44312a4aa2ce4bcaaa860c06726789aec9b3dd76423` |
| p5-540-purge.log | `1763d2f2f777879487abc5f5a7f88576c5126927a209a20a72f193a0d29d5f2f` |
| p5-540-p5.log | `86dbf82f5e74c09f4800f803c1402869cfaf8d144afe6d6d94732652e5ab483a` |
| p5-542-pack.log | `47a5d6e01c26225abea471a46c459cdfd35ddd89abe8bece853d0e239b22673e` |
| p5-544-pack.log | `e7402f7a34807a7dd433c13c350ed47aa35d588298f49183a48cf6d46bb3cd33` |

<a id="inbound-uninstall-495"></a>

### 第 495 轮 跨应用引用与证书、入站凭据联合卸载

生产提交 `4c5d58e68`，[Linux 隔离引导与 HTTP 检查](../../Tests/Deployment/linux_system_guardian_live.py)提交 `fdea946c6`，[Windows 系统版脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)提交 `84f0abdc8`。证书管理器、入站存储、停服封存和离线协调器共同变更，使用以下完整 x64 Server 安装包。

| 模式与参数 | 版本 | ZIP SHA-256 |
| --- | --- | --- |
| LinuxSystem，Ubuntu systemd-nspawn，`--inbound-uninstall` | 0.3.0-dev.stateless546 | `6166eb9003c337ae4b931a041211686a88864d6d01c607bdd59dbb2a7982baec` |
| WindowsSystem，Windows 11 Home 隔离虚拟机，`-ExerciseInboundUninstallOnly` | 0.3.0-dev.stateless547 | `0a88c788251cbcddb0a45227d2306783fdbb9fc5eacaedb1506ae158e628f67b` |

两个实例均从空安装启动，通过真实系统账号、回环 HTTPS 与指定资源提权签发两张自签名证书。先评审并授权其中一张，再将它加入禁用的 Trojan 草稿。此时详情不再提供删除评审，申请卸载评审被拒，按旧修订提交的在线删除以 `certificate.material_unavailable` 失败，指纹未变。

- 以旧证书授权搭配有效凭据授权，以及以另一张有效证书授权搭配已撤销的凭据授权，两种请求均在停服前整体失败，服务 PID 未变。
- 重新选择未引用的证书和一条已停用且未发布的凭据。第 6 阶段先处理指定证书、再处理指定凭据。原身份重装后两个旧码各自重放被拒。另一张证书的指纹保持不变，仍受入站引用保护。启用的另一条凭据 ID 和状态不变，两个业务回执分别匹配所选对象。

| 模式 | 平台卸载计划 | 证书回执 | 入站凭据回执 |
| --- | --- | --- | --- |
| LinuxSystem | `uplan-e45db87579a440b18119dcdf3cfd93c5` | `uplan-8d03af5cee744abab241f4ca379b0ce7` | `uplan-d7bf7be41113421ca0ab2d34a11465b6` |
| WindowsSystem | `uplan-e7642160465542a09062032e5a479312` | `uplan-74901f87323e4f7d8db1b4071646bce6` | `uplan-18f6d392972c492bb4ab667246b60291` |

Linux 联合验收最后保留卸载并销毁临时实例。另起独立实例运行 `--certificate-uninstall`，没有入站配置时完成 Kestrel 换绑、单证书交接、同身份重装及新计划清空。两次均确认宿主 Nginx、Squid 和 Docker 进程号未变。Windows 在组合验证结束后保留卸载，核对并移除合成入站账本、授权头和索引，重装后通过新评审在线删除剩余测试证书，再清空测试安装。临时账号、服务和暂存目录已清理。

系统环境只验证了草稿引用。当前发布、待发布、回滚版本的引用使用本地加密状态样本验证。未覆盖实际代理流量、外部手工引用、跨目标执行期间断电或双端同时打开授权窗口。仓库副本保留 PASS 行，Linux 去除采集器重复转发。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-547-win-pass.log | `a42220aa9e275285923264a1ed31581e35f2aec1fe8c82eaa50eab99c618b57e` | [原始输出](evidence/p5-547-win-pass.txt) |
| p5-546-linux-pass.log | `60b6900f911e29f2bbdbbda7120f0c8577081975046a6c43a98e559e003d3091` | [原始输出](evidence/p5-546-linux-pass.txt) |
| p5-546-leaf-pass.log | `a8b621484c06804142f6e39bc58bb33775980bf698181f1b38785abe8e3d7c79` | [原始输出](evidence/p5-546-leaf-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-545-binding2.log | `fbdcfbf3fa4b7b2af020847db74e7e778e6a4ea62d0af8e3eb0d791d5f5da788` |
| p5-545-p52.log | `86dbf82f5e74c09f4800f803c1402869cfaf8d144afe6d6d94732652e5ab483a` |
| p5-545-proxy.log | `7608737552d110fb420df55bed0d38ef671dc25cc77bf4ea581e939e4ecda284` |
| p5-545-offline-renewal.log | `3d2075a4698ec1f73823172304f0750cc6aa97501a32a804391c4160951e7b62` |
| p5-545-certificate-renewal-records.log | `aa0c4202a69a4bde62cd36bc342003f53a33a2456e9c172dca175d89313d10bc` |
| p5-545-certificate-replay.log | `79c176cf88c1bb3d4161d5048b158512e5e59bfc0f8408a09a4c44b97c216918` |
| p5-545-acme-code.log | `6b9cff6728ccd68b1e035a227d667f398e75e15da180fac9198512a1b0564021` |
| p5-546-pack.log | `19d1cfaaeb320828a987cef10c1fad471195339f9033d347d795fdee8c18ffae` |
| p5-547-pack.log | `5f5d02549cda2091646c5886debd63f898a7338f6b36a192a69fc6c5c3b2f1d9` |

<a id="inbound-uninstall-496"></a>

### 第 496 轮 入站代理用户单独移除和两次重装

在线删除提交 `084995c0f`，加密账本提交 `a4fb86f6f`，授权、离线提交和回执提交 `b8bac89f6`。变更覆盖共享契约、Core 停服交接和卸载器，使用完整 x64 Server 包。沿用第 495 轮两个隔离环境，通过系统账号和 HTTPS 接口执行。Linux 脚本提交 `7189d6d0f`，Windows 脚本提交 `008b9c8a6`。

| 模式与参数 | 版本 | ZIP SHA-256 |
| --- | --- | --- |
| LinuxSystem，Ubuntu systemd-nspawn，`--inbound-uninstall` | 0.3.0-dev.stateless551 | `92b8f920ad8b8debd6154aded688248937647c024b445f76b3be2186abd5429d` |
| WindowsSystem，Windows 11 Home 隔离虚拟机，`-ExerciseInboundUninstallOnly` | 0.3.0-dev.stateless552 | `2538fcc76cb896106cf73234601e72dab40ad2364c4c4ad5b1b4d3a9a1a4d83f` |

1. 首次卸载联合移除未引用的证书与禁用凭据。按原身份重装后读取对应回执，检查保留的凭据和证书。按凭据计划查询代理用户回执返回 404。
2. 对仍有凭据的代理用户，在线删除与卸载评审均失败。新建无凭据用户，确认后改动关联账户，旧的在线删除和授权请求均失败。缺少确认时请求被拒，重新读取修订后只删除所选用户。
3. 新建第二个无凭据用户，跨类型撤销被拒。撤销后申请新授权，旧授权与清空数据组合均在停服前被拒。保留数据卸载的第 6 阶段只处理已确认的 `proxy.principals.<ID>`。再次重装保留原安装身份，拒绝重放。分别查询两种计划回执，仍有凭据的用户及归属关系完整，凭据接口无法读取代理用户回执。
4. Linux 清理隔离实例并核对宿主 Nginx、Squid、Docker 进程号不变。Windows 清除测试安装、临时用户、配置文件和暂存目录。

本轮只验系统版 API 和平台卸载。桌面 `8fc072875` 与 Android `ab4a07998` 仅计本地专项回归，客户端交接窗口、个人版和代理引擎流量另行验收。仓库副本只保留去重的 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-551-linux-pass.log | `8c1f86d34e5191b65da8aa3136bd8df6381200e14fe3d0b7f7aefa1526009ccc` | [原始输出](evidence/p5-551-linux-pass.txt) |
| p5-552-win-pass.log | `eac82f479477ab25869c84690fa3147c1095d21ab0073035bcde81ff71579798` | [原始输出](evidence/p5-552-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-548-proxy.log | `7a3ec02e59a06679e37662d6271364342eaf5c20cfdfa2eeab5b78eb03424e4c` |
| p5-549-proxy.log | `59b07d3668dcc6a6a817a7f0c15be1f7414e036e219df1ace0fb59ab0ab9f785` |
| p5-550-server.log | `5afffb7b4da98277e32867c2af3f8a89893d88962b1f49fabeeb0b63f396af28` |
| p5-551-pack.log | `2263ad6671b9e683a156b4cc32b2fba4952a16daadcffccddc0749dbbd52cfaf` |
| p5-551-linux1.log | `9d59f274c5494c71fd3fcae75a336a46e08e64b78f21dbfaac896391146c14ba` |
| p5-552-pack.log | `fe1f1dda148c50b4f745edaf0c31c68f226958d4402d9292efbff6632fba748f` |
| p5-552-win1.log | `aebed7c47eebb1278d304d17aabc52fbbe722cd8f008efebad8c56bdfea24d0c` |
| p5-552-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-553-desktop.log | `add2081c2d229b0b2340ed6c6ec41461f62c596d6d92c5e84adc7220722df230` |
| p5-554-android-isolated.log | `44fda963b01a4e9927a4e5a1aa1adb252dfabd25a9cc0c9ab8c2e3ac1e221f3a` |

<a id="inbound-uninstall-497"></a>

### 第 497 轮 桌面与 Android 在两种系统版交接未使用的代理用户

[第 496 轮](#inbound-uninstall-496)验证了接口与平台执行。本轮复用 Linux 551 和 Windows 552 的完整 Server 安装包，验证客户端选择、取消、撤销、停服与重装。客户端应用提交 `8fc072875` 和 `ab4a07998`。桌面窗口和 Android 测试及 [Linux 驱动](../../Tests/Deployment/linux_uninstall_clients.py)提交 `43f939c40`，[Windows 平台脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)和[跨机驱动](../../Tests/Deployment/android_system_handoff.py)提交 `54767c897`。

| 目标系统 | 客户端与启动参数 | 交接和重装结果 |
| --- | --- | --- |
| Ubuntu systemd-nspawn | Windows 原生窗口，`--principal-desktop` | 通过 |
| Ubuntu systemd-nspawn | Android 只读模拟器，`--principal-android` | 通过 |
| Windows 11 Home 隔离虚拟机 | 机内桌面窗口，`-ExerciseInboundDesktopOnly -InboundPrincipal` | 通过 |
| Windows 11 Home 隔离虚拟机 | 跨机 Android 只读模拟器，`--kind principal` | 通过 |

各轮独立安装。控制端通过 HTTPS 登录，核对唯一的无凭据目标及关联账户。取消评审后重新申请，关闭首次授权窗口并撤销，再次确认并提交显示的授权码。旧授权在停服前被拒。第 6 阶段只移除选中代理用户。停服后窗口清除授权码并报告无法确认撤销。重装核对原安装身份、旧授权重放被拒、按原计划和类型查询回执、两条凭据及其使用者完整。Linux 驱动在回环上使用临时 SSH 转发，收尾核对宿主服务进程号未变。Windows 清除测试安装、临时账户和暂存目录。

桌面使用测试宿主加载应用和真实窗口，通过命令执行确认，未验桌面应用商店分发。桌面验收 ZIP 的 SHA-256 为 `81e37b31d6add865cb9e189c6634e3386024fb4f1392c869bcf9dbcee45765f5`。移动端使用独立包名的模拟器，[移动端测试范围](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md)另记。本轮未启动代理引擎，未覆盖实体手机、个人版或异常回执表。初跑的输出过滤器省略了回执断言结果，Linux 两组均复跑并保留下表所列通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-555-desktop-pass.log | `517596e2d5653f049600c93408edf55149856d264698b19007e6e1441f6eb058` | [原始输出](evidence/p5-555-desktop-pass.txt) |
| p5-555-android-pass.log | `fca4526565bc08c2073fb45062964e8a66360853d6bb13861a1e385a2ced40ba` | [原始输出](evidence/p5-555-android-pass.txt) |
| p5-556-desktop-pass.log | `923182e2af51b0b69089ea291c751ac36f123591ec1f0b62eb4ed56fbc793150` | [原始输出](evidence/p5-556-desktop-pass.txt) |
| p5-557-android-pass.log | `097ba2822af8080b8cf9c7c02efcd6ab90205c8274a1fcc6a94d14cfe5d9c82e` | [原始输出](evidence/p5-557-android-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-555-publish.log | `3d2ff98e07f8d1e3acedb3713ceba782dd090ef6dc50a687de96685a2b254234` |
| p5-555-android-isolated.log | `16cbad82c148d7188d494b8d1b371fd82f21c5449d7aa391327f2b00988c31a2` |
| p5-555-desktop2.log | `acbc72c7c3175048258f3bd5ba47acf1a5c09baf95c10741a964647c10a02b5d` |
| p5-555-android2.log | `f8a69a1d12fcf449987b5db43e353da0f9c844f92724d1105092e9432863d5b2` |
| p5-556-win1.log | `b5d127384be95ceed815ad7998e1ff6a1a44f208dd710c984aafa5f51ad36d0c` |
| p5-556-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-557-pre.log | `043a42b92cea01fa2b11b5df2f11e42b2063ca26c9fa8d33bdf592cdd12be2e9` |
| p5-557-android1.log | `0eb82b22709bff2d4563463086ebf2c60b71d06071da5696aaced04a27fc2061` |
| p5-557-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="inbound-uninstall-498"></a>

### 第 498 轮 入站回执表结构变化阻止离线删除

第 496 轮将入站凭据与代理用户回执存入共用的 `inbound_removal_receipts` 表。复查发现[离线执行器](../../RelaxKonOS.Server/Stateless/OfflineBusinessRemoval.cs)检查触发器和外键时仍使用旧表名。`778c05cab` 修正了检查对象并增加 Server 回归，`84c08cb18` 在两个系统版的隔离卸载脚本中复现。此项涉及停服前预检和卸载协调器，重新构建完整 Server。

| 安装模式 | 发行包 | ZIP SHA-256 |
| --- | --- | --- |
| LinuxSystem，Ubuntu systemd-nspawn | 0.3.0-dev.stateless558 linux-x64 | `f577e5b9443faded614370bb766942a2300d772f47def6575a5bb95392b20c08` |
| WindowsSystem，Windows 11 Home 隔离虚拟机 | 0.3.0-dev.stateless559 win-x64 | `b156f0e635415209d86fa9ddfffa15c3be01b90503e5a996350ff700ca2014d0` |

先执行第 496 轮的证书和凭据联合卸载，重装后核对已存在的入站回执。为一条未使用的代理用户记录取得授权。在隔离测试库先加入无副作用的插入触发器，核对卸载被拒后删除触发器，再加入一张引用回执计划 ID 的空表，核对卸载被拒后删除该表。两次拒绝均核实服务进程号未变。恢复后同一授权可完成第 6 阶段，第二次重装能读回两份不同类型的回执，原使用者和关联凭据仍在，已消费的授权不能重放。仓库收录去重的 PASS 行。

本轮执行系统版接口和卸载器，客户端窗口证据见[第 497 轮](#inbound-uninstall-497)。未测试物理断电或个人模式。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-558-linux-pass.log | `47e8f0d11da35043893e57cddb1fe9e49fa544f1cd88716e4c44e62be40de678` | [原始输出](evidence/p5-558-linux-pass.txt) |
| p5-559-win-pass.log | `154a4dc13a1c75d8f4d37871c6e5e5972755b7e2e4db467b00f8d450dbfbd953` | [原始输出](evidence/p5-559-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-558-server.log | `fa2f11e56b8607b65a72cba6848ce225b0d88a0ba2233723f5dc760c445e3c87` |
| p5-558-pack.log | `e556c66119cfa04d1be8ea8b7b08ae5f094f218a7a86cdb2d09c1a34eee959e3` |
| p5-558-linux1.log | `c7fa3399175a5e4189c2593fa52afceabfb99938a8ac46baf04cb5bb47539b28` |
| p5-559-pack.log | `be2e5da224904d4c943da58b16603db0b166a7a412a7e2d53492b76cbcf7276b` |
| p5-559-win1.log | `d73eb7a9d5a9f2a69e530412e804f75ae282e424ed6fe776797cbe42074309ad` |
| p5-559-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="windows-browser-499"></a>

### 第 499 轮 Windows 系统版经 HTTPS 联合交接书签和历史

在 Windows 11 Home 隔离虚拟机上复用[第 498 轮](#inbound-uninstall-498)的 `0.3.0-dev.stateless559 win-x64` Server 包，ZIP SHA-256 为 `b156f0e635415209d86fa9ddfffa15c3be01b90503e5a996350ff700ca2014d0`。560 是测试暂存编号。首次生成的校验命令误改了预期脚本摘要，解包前中止。更正预期值后核对包和两份脚本，再以 `-Mode windowsSystem -ExerciseBookmarkUninstallOnly` 运行。实测主脚本 SHA-256 为 `7e80b23562362f8c9563b40cdc2e5deaaf3ef91564d3574b1e4cf3b08a4332ce`，HTTPS 辅助脚本为 `686268b1880926623dfacb0151b6bafec61af1ba6a851e99a5a4232145a97d20`。提交 `ba89d4038` 还补充了个人版专用的进程、回执断言和 HTTP 客户端变量初始化。

系统版使用临时普通账号，核对回环端口所属进程和 HTTPS 证书指纹。历史重复访问后旧评审失效。缺少历史授权时清空被拒，服务进程保持不变。保留卸载按书签、历史顺序完成，共七步。重装核对安装标识、密钥、两份回执和两个空集合，旧授权在停服前被拒。重新写入并分别授权后，含 Mihomo 检查的十步清空成功。临时账号、服务、程序、数据与暂存目录已清理。仓库保留两次安装和清理输出中的 PASS 行。

个人版仅运行 [PowerShell 断言测试](../../Tests/Deployment/WindowsPersonalBrowserChecks.ps1)和 Server 的 `--p5-uninstall-only` 测试。前者模拟进程与监听信息，后者用当前用户的测试进程验证停止信号。未执行个人版交互桌面的安装、UAC、真实账号交接和重装。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-560-win-pass.log | `a0b0e67e062981f58e7281bfd4b34719cd0d4460fd75ce95774ad7e8f13a932b` | [原始输出](evidence/p5-560-win-pass.txt) |
| p5-560-personal.log | `6270655ca8d777388078ca301f5617cfbea52bf82ecd14b5da154000044fe4ef` | [原始输出](evidence/p5-560-personal.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-560-win2.log | `a1f780c132075260ab8d8cb769759ca4beb38d253598ae75c2144d8738c70abf` |
| p5-560-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-560-server.log | `04395691f01aadeb04afbeabe63d3ef5b39d996b21134e236afa6b1fddfc5d0b` |

<a id="personal-browser-500"></a>

### 第 500 轮 Windows 个人版停服与卸载协调器跨进程测试

本机 Windows x64，代码 `11a7e0ec9`。使用 [WindowsPersonalBrowserHandoffChecks.ps1](../../Tests/Deployment/WindowsPersonalBrowserHandoffChecks.ps1) 在临时目录启动测试宿主。宿主使用合成控制端会话和正式的 SQLite 用户表、主机表、书签和历史授权逻辑，挂载 `WindowsPersonalStop` 和 `BusinessUninstall`。另一个进程运行 Release 构建的 Server，执行 `coordinate-user-uninstall`。测试调用[个人版停止函数](../../deployment/windows/RelaxKonOSPersonalRuntime.ps1)和 Windows 卸载器的计划交互与回执校验函数。安装修订、机器范围检查和实际移除程序、数据目录的动作由测试替身提供。

修复前，原启动句柄确认进程退出码为 0，按 PID 取得的进程对象却未能确认正常退出。修复后，先取得句柄，再发停服信号并等待退出。PowerShell 7 跑通保留六步和清空七步，Windows PowerShell 5.1 作为停止脚本宿主另跑保留六步。三次均完成授权封存、书签和历史两次数据库提交，已用授权再次交给协调器时以 66 退出，未生成新计划。另测更换登记路径时拒绝发信号，恢复正确路径后让测试宿主以 7 退出，运行记录保留，协调器拒绝后续移除。

这是跨进程集成测试。未接触本机已有安装，未安装 Helper，未验证非提权交互桌面登录、UAC、真实程序和数据目录移除或重装。第 499 轮所用的 559 包不含本次停服修复，个人版整机验收需要新包。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-561-handoff7.log | `a509be236713e908a2eee1680ca5bbaa4b9f97bf19678e72d428efe0d3d17ba4` | [原始输出](evidence/p5-561-handoff7.txt) |
| p5-561-deploy.log | `34343ee5e194e177ac9b6e7da66508d1b5eec003b9e75b34fe29b4c3145c5300` | [原始输出](evidence/p5-561-deploy.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-561-build6.log | `f9559a2a9bd909189863e0e0b20174cb84554dc7e69467505fcefb20c3a39fa1` |
| p5-561-server-final.log | `4b92316200fff736d28c9938b2861c604ba9c0e041cefc9e1db924ce5dff7173` |

<a id="personal-browser-501"></a>

### 第 501 轮 Windows 个人版停服修复的发行包复验

使用提交 `d114bd55a` 的源码重新打包。修复位于安装时部署的 [RelaxKonOSPersonalRuntime.ps1](../../deployment/windows/RelaxKonOSPersonalRuntime.ps1)，需生成完整 Windows Server 包。版本 `0.3.0-dev.stateless562 win-x64`，ZIP SHA-256 为 `a138e6e64ed86ecffb5056f5b387deccde837f1d3fe4d6488dc37f11fee41782`。

逐项比对 ZIP 和测试目录中的个人版运行脚本、卸载脚本、Server EXE 和 DLL。两份脚本另与源码比对。用 [WindowsPersonalBrowserHandoffChecks.ps1](../../Tests/Deployment/WindowsPersonalBrowserHandoffChecks.ps1) 的 `-Bundle` 指定该目录，调用包内停止脚本、卸载计划交互函数和自包含 Server 协调器。复测[第 500 轮](#personal-browser-500)的两种保留路径、清空路径、重放、登记变化和非零退出，均通过。

测试宿主、账号、机器操作的范围与第 500 轮相同。未在非提权桌面安装此包，个人版 UAC 和整机验收保持待验。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-562-bundle1.log | `5bafe35c114c1b53504caada6994c9927e96075438d91d2a88492994d1c51b6a` | [原始输出](evidence/p5-562-bundle1.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-562-pack.log | `95d946041483f35d0521f16767fafa207fa598a2684a4f8f0cf8581b312ece21` |

<a id="business-order-502"></a>

### 第 502 轮 第 6 阶段授权顺序与重复目标

修复前，两个系统版入口都按固定顺序交接，离线协调器只核对浏览器两类授权的先后顺序，直接调用时其他类别乱序还能进入数据库核验。新增测试在修复前复现。提交 `8897b3c70` 将类别顺序和同类重复记录检查提前到数据库打开前。两种系统版入口均以逆序参数组合十个目标验证规范顺序，并保留出站代理与隧道各自的传入次序。Server 专项另覆盖全部类别边界、两项账号授权和 16 个系统记录名额。实机脚本为 `09abd77cb`。变更涉及 Core 的卸载协调器，重新构建完整 Server 包。

| 隔离环境 | 包版本 | ZIP SHA-256 |
| --- | --- | --- |
| Ubuntu systemd-nspawn 及 Linux 个人版临时 HOME | 0.3.0-dev.stateless563 linux-x64 | `3d1640e917d3479b074a29aafca10f0b81eaedf02277f66aeca47d98266603c5` |
| Windows 11 Home 系统版虚拟机及本机跨进程夹具 | 0.3.0-dev.stateless564 win-x64 | `857534ee2623abfb8e0771e4fb295d5563f715796ef82dc21a15eb847c55724c` |

两套系统版安装后运行各自的协调器。用合成码和不存在的测试目录核对四次拒绝。证书在入站凭据前，顺序正确但没有授权台账，退出 66。反转这两个类别、将隧道放在出站代理前、为同一订阅提交不同授权时分别退出 64。均无计划输出，未创建测试目录，受检服务进程号不变。随后使用当前控制端签发的授权，按[第 498 轮](#inbound-uninstall-498)流程复验联合卸载、代理用户单独交接、两次重装、已用授权和回执。Ubuntu 宿主的 Nginx、Squid 和 Docker 进程号保持不变。系统版仓库副本只收录去重的 PASS 行。

Linux 个人版使用同一 Linux 包和普通账号，运行 `--bookmark-uninstall`。核对未标记的 Nginx 文件阻止清空、访问同一网址使旧历史评审失效、退出登录后不能沿用授权。书签和历史按顺序提交，保留六步，重装后查到原账号的两份回执。重新授权后七步清空通过，私有测试文件已清理。仓库保留 PASS 行。

Windows 个人版使用同一 Windows 包按[第 501 轮](#personal-browser-501)复测。停服及交接通过，专属 Helper 和交互式整机安装仍待验。十项目标组合只验证参数解析，不代表本轮执行了十项同时删除。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-563-parser.log | `e1902ecb624ad74e85d333f0235eb639edda899a46095392960294cfb6347d9e` | [原始输出](evidence/p5-563-parser.txt) |
| p5-563-linux-pass.log | `d0fc681b66400e7984cb42a67b8e778aa4d2fa1dda031885bc962e52ffc26616` | [原始输出](evidence/p5-563-linux-pass.txt) |
| p5-564-win-pass.log | `703c6633244df199b6e92a14d90aad677bde59486a573e623fc8080a9031442e` | [原始输出](evidence/p5-564-win-pass.txt) |
| p5-563-user-pass.log | `ba804b533e303ba2e636af111d7cc5dd4433df85a0b9076256a8306794d89291` | [原始输出](evidence/p5-563-user-pass.txt) |
| p5-564-bundle1.log | `e51ff9fadbfb8376ecea903a352641d13e98f6aeacdf6f8903d7478dd9265a2b` | [原始输出](evidence/p5-564-bundle1.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-563-after.log | `b0658923d45391fe2dba9d88642e45270d3825ad0fb364c5b7cb738b82b4fdab` |
| p5-563-pack.log | `0b553f426930ac82f8a57d9964cd86193ca2d72015b0fc314801c892a1af0f99` |
| p5-564-pack.log | `a3a4287b6fe7f6e1838b48d2b432c5369207000e96c28f65641a796906f66e65` |
| p5-563-linux1.log | `d9ffdff671bfcaafe542e1e01051347ae3e403b38230746ae23e7c57dda161db` |
| p5-564-win1.log | `35515e5202be95846e2619033884710d200cf56e5bdf2071ffc25a3772909a84` |
| p5-564-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-563-user1.log | `4f00e17a4fc3b038abebf12f24e8e585172d84b2bdbd5c81c6ed969540e68f39` |

<a id="inbound-subscription-503"></a>

### 第 503 轮 已撤销入站订阅的在线删除与第 6 阶段交接

加密账本和在线调用见 `d453c58f9`、`2e85adf14`，系统版授权及离线协调器见 `f000113cc`，实机脚本见 `c49d9d9bd`，双端交接入口见 `5f5436674`。本轮涉及共享协议、Core 端点、离线协调器和两种卸载脚本，使用完整 Server 测试包。

| 安装模式 | 隔离环境和包版本 | ZIP SHA-256 |
| --- | --- | --- |
| LinuxSystem | Ubuntu systemd-nspawn 0.3.0-dev.stateless568 linux-x64 | `aad2c98ee2e9ac8fdae9afb4f17b5e5981e90c61f366b51cdd292bd542786110` |
| WindowsSystem | Windows 11 Home 虚拟机 0.3.0-dev.stateless569 win-x64 | `4bd24d1fb4bd2042dc957e3da90d84416bbab6d9c3772de6ce5302d9514cb516` |

两套系统版复验[第 502 轮](#business-order-502)的类别顺序、证书与入站凭据联合卸载、代理用户单独移除。第二次重装后在未发布的凭据上签发三条订阅。拒绝未撤销条目的卸载评审和未确认的在线删除。撤销两条，在线删除第一条后原链接返回 404，原签发键返回 `proxy_server.subscription_not_found`。第二条在另一种授权接口无法撤销，通过正确接口撤销后该授权无法卸载。重新授权仍拒绝与清空数据一起使用。核对停服前拒绝、第 6 阶段只移除选中订阅、第三次重装后安装身份不变、拒绝重用授权和原签发键、凭据与代理用户接口查不到订阅回执。第三条订阅及关联凭据、之前的凭据和代理用户回执均保留。Windows 还核对第二条的旧链接返回 404。Ubuntu 宿主 Nginx、Squid 和 Docker 进程号不变，Windows 测试安装及暂存文件清理完成。

本轮使用控制端 HTTPS 请求和包内卸载器。未发布代理配置，没有验证曾可用的公开订阅在删除前后的网络切换。个人版不开放此授权。仓库副本保留去重后的 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-566-proxy-pass.log | `5257d6ae2c58ff24ffd118fd41410ddf100a2b0bcfefd2babe385a52ef5cc9ca` | [原始输出](evidence/p5-566-proxy-pass.txt) |
| p5-567-server-pass.log | `68c77974d150ccc56aeb476b55cb843d081ff63c88dd6e9386b0352edf671f75` | [原始输出](evidence/p5-567-server-pass.txt) |
| p5-567-parser.log | `79eef3d506dd591b372afc5492dcc613f101c219695c23a19d6ae7011eb41966` | [原始输出](evidence/p5-567-parser.txt) |
| p5-568-linux-pass.log | `2b73f820bbc9f4b9d36dcadc40fae351b24603c82a2aefc21b92a5a6f5f236d1` | [原始输出](evidence/p5-568-linux-pass.txt) |
| p5-569-win-pass.log | `6fc0a4f3d2780aa68c0da221285f8d04cdd556bc8e7698c6f459754064e38250` | [原始输出](evidence/p5-569-win-pass.txt) |
| p5-570-desktop-pass.log | `0cd7eec1a62dcd5ff6e6b455cbf464cd67ba62ac700ed8b5e7ca8805fbe5e1b6` | [原始输出](evidence/p5-570-desktop-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-566-proxy.log | `cb9668fb6a444fc1655f5b5383db92a53b68068f72475111cb302c6506425d46` |
| p5-567-server.log | `c65ceefefc1c9a597e2fc65afbf734da146859d2574b182750f5ba4f4c07cd1e` |
| p5-568-linux1.log | `8eeabcad2e53697e50166e560d285dccda63fa3b70be03948b66c4eadae0ef48` |
| p5-569-win1.log | `8d1d4c5af564fe9a596c9358cb39edbf90d9e9dff051e04625785bd6aa3dfb8e` |
| p5-569-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-570-desktop.log | `3f5e3222bb52c8e304efe52c5e85705337b5eabe63d8c911ed78e7fe2b24f19c` |
| p5-570-android1.log | `528cfa8116ecb9ded296fbcc77f923e95990de9cadad2a1b2a9a3c4ecd743fc4` |

<a id="inbound-subscription-504"></a>

### 第 504 轮 桌面与 Android 分别交接单条已撤销入站订阅

沿用[第 503 轮](#inbound-subscription-503)的两个 Server 包，生产交接界面见 `5f5436674`，测试入口和参数见 `5625b8605` 及[部署说明](../../deployment/README.md)。每组独立安装，创建两条凭据和两条归属相同凭据的订阅。只撤销其中一条，先通过 HTTPS 对该条签发一份授权，再由客户端取消评审、确认签发、关闭并撤销、重新评审和显示新的授权。验证先前授权和已撤销的授权均不能停服，保留数据卸载只提交选中目标。停服后客户端隐藏授权并提示撤销结果不确定。重装后复核安装身份，拒绝重用授权，核对订阅专属回执、未选择的订阅、两条凭据和原代理用户。

| 客户端 | LinuxSystem 568 | WindowsSystem 569 |
| --- | --- | --- |
| 原生桌面 1.0.6 | 本机 Windows 工作区连接 Ubuntu 临时 systemd 实例 | 在 Windows 11 Home 虚拟机启动工作区 |
| Android 独立测试包 | 只读 Medium_Phone 模拟器连接 Ubuntu 临时 systemd 实例 | 同一模拟器重置独立测试包后连接 Windows 11 Home 虚拟机 |

桌面 ZIP 的 SHA-256 为 `a972c1353b6a9c7a6f5604972c0f95b8c8fedbe356e96262b5c6a6a2775b7ea8`。Android 应用和设备测试 APK 的 SHA-256 分别为 `303a7f6b0ff73ebf5b32d99144cfe1d1b414503a8f83b7be6f9133230c055d0b` 和 `bfec9dfc3939fc6a1e449d2eda5d4a4314140b025bf893052501e3f5f70017fb`。Android 访问服务使用固定证书指纹和临时回环转发，授权交接走私有通道。Linux 首次 Android 运行停在凭据 ID 文字断言，尚未提交删除。测试改为检查完整确认文案后重跑通过，应用 APK 未变。未使用实体 Android 设备。桌面通过实际工作区的命令和授权窗口操作，测试代码接管了确认回调和卸载参数传递。

服务端专项 `ba6a38ae0` 另验第二次预检后添加订阅回执表触发器或来自其他表的外键。两者均阻止提交，原账本不变，去除干扰后同一授权可提交，前后回执均可查。此项只在本地临时库执行。下列仓库副本只含成功运行的 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-571-desktop-pass.log | `af948bbfeb7362f034f2c8285927f82c4b5250be34b04b0cdd504e6e20c24aaa` | [原始输出](evidence/p5-571-desktop-pass.txt) |
| p5-571-android-pass.log | `2c8e91d2ee4dfbd2101893410024cb1b29905893407eec91955d1a9c43d00825` | [原始输出](evidence/p5-571-android-pass.txt) |
| p5-572-win-pass.log | `613c722c8a32ae0965efbabdbcd1032145621282de1d7df376aa9ce97a043c3e` | [原始输出](evidence/p5-572-win-pass.txt) |
| p5-573-win-pass.log | `a90a1e13e22b0326692609f31f31c4582d65d75747dae4e1bbf766713213318c` | [原始输出](evidence/p5-573-win-pass.txt) |
| p5-574-server-pass.log | `95c857803d6b5b83b9158edea37d7b847af7f12756a9f1e3678ff89ed6676676` | [原始输出](evidence/p5-574-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-571-desktop1.log | `048ee9e055ce80e6950fe72b84c120b0ccaac0f25d57afaf1102bdb441dae132` |
| p5-571-android1.log | `802cbc4e4b07bc99796fc70ddcf498a8ae335be2d1b138f4738dd06f81ae96d1` |
| p5-571-android2.log | `aaf93fc75f597cbbce4b5cf4b56dc89f2317a83613de6525cfe30bdf55741de6` |
| p5-572-win1.log | `6e95d6887249a09edcda7ee8a71b94c076eab2ca64f4d96075deac9a79efb6b3` |
| p5-572-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-573-pre.log | `3af58f9d60b232a5c1c24c4978976532be739086164ed4a509d950a50b8318cb` |
| p5-573-win1.log | `467f6b55585afb586a8ecab4bc5a6567a08f7da0d5dc7e4c68c07c71a8a8c008` |
| p5-573-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-574-server.log | `5bbcabe55c68ca672329e16374e6b011d6304245c33f8983151c28750c6a79cf` |

<a id="inbound-draft-505"></a>

### 第 505 轮 停用入站草稿在两种系统版的双端卸载交接

草稿与专属密钥处理见 `f9fcce79c`，卸载契约、回执及引导脚本见 `dc36aa506`，生产界面和验收入口分别见 `e0edb9eef`、`d44e64701`。本次涉及 Core、共享契约和离线卸载，须安装完整 Server 包。四次独立安装均先在线删除一条停用凭据，再用保留数据卸载删除一条停用入站草稿。原 Linux 输出中的 `removed one draft` 指向凭据路由，本轮未在线删除入站草稿。启用的凭据和被引用的草稿不能交接。草稿修订已变、未确认或被篡改的评审均被拒绝。客户端取消评审后重新确认、撤销并再次签发，旧授权及已撤销授权不能停服。清空平台数据不能携带草稿授权。第 6 阶段只提交选中草稿，停服后客户端隐藏授权并提示无法确认撤销结果。

| 客户端 | LinuxSystem 577 | WindowsSystem 578 |
| --- | --- | --- |
| 桌面 1.0.7 | Windows 工作区连接 Ubuntu 临时 systemd 实例 | Windows 11 Home 虚拟机运行工作区 |
| Android 独立测试包 | 只读 Medium_Phone 模拟器连接另一临时实例 | 同一模拟器通过临时转发连接 Windows 11 Home 虚拟机 |

重装后安装身份一致，旧授权不能复用。草稿回执可查，配置修订加一，另一条入站、两条凭据及原证书保留，证书引用已解除。Windows 两组另行确认后才删除测试证书。Windows 隔离夹具单独清理测试账本，再验证全新安装和清空卸载。此操作不代表产品支持整份入站账本销毁。Ubuntu 宿主 Nginx、Squid、Docker 进程号未变。桌面使用实际工作区和授权窗口，确认回调及向卸载器传参由测试接管。Linux 桌面首次输出过滤掉含凭据字样的成功行，改用不触发过滤的描述后完整重跑。Android 使用设备测试操作界面，未用实体手机。REALITY 专属密钥和共享密钥保护只在本地加密存储夹具验证。

Linux 和 Windows Server ZIP 的 SHA-256 分别为 `9e972fd0cae0dcd0be9dce82839e8953f5653693ab0b0e885ec6ffe6cae5920e`、`6ec4eec2ff9ae386fb50cb21b98607c1da49f39b56def4b498e9cd30f7d8284b`。桌面 ZIP 为 `931e65f24e2a27806de5c70bf10b756d1e789aeec6fb03b3ece8535a4781b5dd`，Android 应用和测试 APK 分别为 `c76f45c97d2ff05a1b7c81b9178c71cd2c8ca83cdf4e20f79cec2b9845ed771f`、`7546d05408a37e3d5bf4e342d954739623a429c927f64f5efe87b46554909da4`。下表仓库副本仅含通过的检查行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-575-proxy-pass.log | `27d2834b74eccbd3e75582d0ab35d710aa57a7e73b38c8c2535bf3dad37ce54f` | [原始输出](evidence/p5-575-proxy-pass.txt) |
| p5-576-server-pass.log | `3bfbfcfcf4384b324734aa3da582cd288e9139211f40cfe6b738237e47537c8f` | [原始输出](evidence/p5-576-server-pass.txt) |
| p5-576-parser.log | `c44bc8418e55538cb5201c9f6cf3c5fbe90b9075d7563de7dedc0d26cb7d26ed` | [原始输出](evidence/p5-576-parser.txt) |
| p5-579-desktop-pass.log | `05e1b5195591ded86f7559a499d87e376c4b300821b794fa386e408858e9ee3f` | [原始输出](evidence/p5-579-desktop-pass.txt) |
| p5-580-desktop-pass.log | `2649c44c44e363790f190bae13e41edd4514e96f883c9f6d64735cb9a1d73609` | [原始输出](evidence/p5-580-desktop-pass.txt) |
| p5-580-android-pass.log | `d9d7784e7df381a3c58a0eaee9596447d4ed57a5d53f632affbebe1e08577b38` | [原始输出](evidence/p5-580-android-pass.txt) |
| p5-581-win-pass.log | `e1851f94d0d817d80af8c9fba10be148baee089c741938fb9de1b7bb24880d35` | [原始输出](evidence/p5-581-win-pass.txt) |
| p5-582-win-pass.log | `4e606e30f72040ae1d169f09af51b36061eae8cee47facec309c8a10a5039beb` | [原始输出](evidence/p5-582-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-575-proxy.log | `225a330e3a7f3d66aa824aacbf5de5b19a3f32a94c458090ddb83f021ce9361a` |
| p5-576-server.log | `979bb67a4ee1abb9371341c63a26cf1012cba7acf11e504e22082b115ec85f63` |
| p5-579-desktop.log | `f62cae593b8030ac1f0172876f108485b9fff98b3c95c73aa3192dc3ea92f479` |
| p5-579-android1.log | `bc1469b8d0813bea8ecfe0dc3cf39673ebfb9e9495705e3726f8328ad66a65f9` |
| p5-580-desktop2.log | `c9a41735c2069d7f7e358a77e0e553f9661de5e465fd6a44614b415422bd7619` |
| p5-580-android1.log | `bc8d61b9bfe412366543ac16904c14ecba0e9acfaf490c52adf144c835e3c1c2` |
| p5-581-win1.log | `a199760a691345cf085f8c3bd553c5df7996fa9c3746bd95993671979399d6c7` |
| p5-581-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-582-pre.log | `4463e62ec3b3f346f77f36e29f91d2d78b6fb8af004943f128666b28a47b9879` |
| p5-582-win1.log | `40d22161197c1206339c40a8b047793dbd4069eedef9bd533ace722c79818acd` |
| p5-582-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="proxy-preview-506"></a>

### 第 506 轮 卸载预览识别孤立的代理文件

[桌面端卸载预览](../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/)及测试见 `4fae61efe`。Windows 临时目录分别运行本机读取器与 SSH 通道使用的 PowerShell 脚本，保持测试文件独占打开。入站交接暂存、大小写不同的授权头、未完成的操作记录和配置备份均阻止清空，移除这些文件后可区分无残留的目录。独立的 Mihomo 运行状态判断不变。

在 Ubuntu 普通账号下运行同一份嵌入式 Python 脚本的全部 34 项测试。真实 LinuxUser 临时目录中的代理文件无需读取内容，目录不可读时结果未知，悬空链接按名称命中。LinuxSystem 外部授权头路径只用模拟目录验证。未修改宿主安装或实际执行清空。仓库副本保留两次运行的通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-583-center-pass.log | `8ea524266e9b98036905903941b4baff005300ad276bc1081466fbee93484f44` | [原始输出](evidence/p5-583-center-pass.txt) |
| p5-583-ubuntu-pass.log | `264124f449efc3ef67b43717a5a0970af34a28d476ca405404a5e6af6dd6f81a` | [原始输出](evidence/p5-583-ubuntu-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-583-center2.log | `ef4dddca14532cac9559479d778809827685865ca646bab05bd18a161f83dbe1` |
| p5-583-ubuntu1.log | `aab1a60a2497f959f653c12e3aca365307317b946d866a9d904207e00f76d67d` |

<a id="online-draft-507"></a>

### 第 507 轮 两种系统版在线移除草稿后再单独交接另一条草稿

补验[第 505 轮](#inbound-draft-505)未覆盖的在线配置保存。使用相同的 577、578 Server 包及桌面包，测试脚本见 `a77fcb9e6`。在 Ubuntu 临时 systemd 实例和 Windows 11 Home 虚拟机分别创建三条停用入站。第一条由凭据引用，后两条共用一张测试证书。通过 `PUT /api/v1.0/proxy-server/configuration` 提交完整配置，先用旧修订尝试去掉第三条，再用当前修订尝试去掉第一条。两次操作分别返回修订冲突和凭据引用错误，重新读取的配置未变。再按当前修订保存前两条，逐项核对配置仅减少第三条且修订加一，原两条凭据和证书引用保留。

随后由原生桌面确认第二条停用草稿的卸载交接。两种系统版分别重装并核实第 6 阶段回执和剩余配置。Windows 另行确认后删除测试证书并清理隔离安装，Ubuntu 宿主三个服务的进程号不变。在线保存由测试客户端直接请求，并未操作桌面编辑器或 Android。输出中的 `enabled draft` 和 `enabled target` 均指已启用的凭据。仓库保留本次原始通过行，脚本已进一步明确提示中的对象。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-584-desktop-pass.log | `1e31de456271a8cd6e33486d59eaa32074fe8beae9ff876fe6b1244f00917188` | [原始输出](evidence/p5-584-desktop-pass.txt) |
| p5-585-win-pass.log | `839b1b35c43016423ca0a5a31363d8a0b3a84df3a812cc78e52bb6a056b3c884` | [原始输出](evidence/p5-585-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-584-desktop1.log | `ff2f648b0ce6a80356fc0545da7805e4fe72a96be1254524728a6b35ceb77a53` |
| p5-585-win1.log | `9387a776112a14aeac53b94e1d135f98cd90a4c1dc1452db1aad1d765c15b5dc` |
| p5-585-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="retirement-508"></a>

### 第 508 轮 系统版空入站账本处置、保留重装和最终清空

[空入站账本的处置](../applications/RelaxKonOS.ProxyServer.Design.md#空入站账本的处置)见 `dbb852794` 和 `a6afc1889`。验收脚本见 `5878f2198`。涉及共享接口、Core 加密存储和离线清空预检，使用完整系统版包。Linux 587 和 Windows 588 Server ZIP 的 SHA-256 分别为 `839fdb4ebeb171b965c268f2567d7c21d937b00ac4d9492b2596e13b6f7c2031` 和 `0f997e8ee0dc7b35679f0e6799c0f3cc5001dba332fe8c940ba76a9ce3510e3b`。

| 安装模式 | 环境 | 验收结果 |
| --- | --- | --- |
| LinuxSystem | Ubuntu 私有 systemd 实例 | 原安装身份、回执和操作号保留。外部授权目录已无授权头。最终清空后无程序和数据，宿主 Nginx、Squid、Docker 进程号未变。 |
| WindowsSystem | Windows 11 Home 虚拟机 | 复核安装身份、回执、操作号和成对文件后清空。确认服务、数据、程序、测试账号及暂存目录均已移除。 |

两组均先用[第 505 轮](#inbound-draft-505)的桌面测试包交接单条草稿。重装后使用真实 HTTPS 接口依次确认删除测试证书、停用并移除凭据、移除代理用户、清空最后一条入站及订阅地址。仍有业务数据的账本不能处置。保存新修订后，旧评审、未确认请求、修改过的回执数量均被拒绝。确认后原账本、到期索引和授权头消失，加密回执和摘要配对，重复确认失败。再次保留卸载并重装后，原草稿回执和空账本处置回执均可查。重发原配置保存请求返回同一操作号，未重建活动账本，随后正常清空平台。两组都没有由夹具删除原账本文件。

首轮 Linux 内部检查完成后，外层启动脚本仍匹配旧的保留卸载结束语，退出码为 1。修正草稿用例结束条件后完整重跑，退出码为 0。下表只收录通过批次的 PASS 行。存储层中断点通过本机临时文件模拟，未进行物理断电。桌面版 1.0.8 的新处置命令见 `acf5ad384`，通过本地 HTTP 夹具测试，包括撤权和响应丢失查回执。上表的空账本确认由验收脚本直接调用，本轮未实测该命令或 Android 处置界面，未覆盖正在发布的代理配置和个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-586-proxy-pass.log | `a9bf0fdb1792f23c3033e0b83e33736f3a45268cbf327f2a52591458b3f24cbf` | [原始输出](evidence/p5-586-proxy-pass.txt) |
| p5-586-purge-pass.log | `83c5321c26075ec2631adac35b427478345ee2dc28e0e2a7453dc96b70a6c13d` | [原始输出](evidence/p5-586-purge-pass.txt) |
| p5-586-server-pass.log | `010d377654b37e1b65278877fbc25ec1e4231f860c7bb945e636d4166c7c8329` | [原始输出](evidence/p5-586-server-pass.txt) |
| p5-587-linux-pass.log | `b951a12a7930ee0ffe507445a842aac340e9c5f4b722b8f6355764ab2a4982b0` | [原始输出](evidence/p5-587-linux-pass.txt) |
| p5-589-win-pass.log | `b77317d274f8cab4c90457377a3a2d66d6450f6d274c3e2679e7dcedf2fa6170` | [原始输出](evidence/p5-589-win-pass.txt) |
| p5-590-desktop-pass.log | `ee57e08be6835c175388195477dbc0a5aa3298c6bf2f7a3b8aab76f376b5fcda` | [原始输出](evidence/p5-590-desktop-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-586-proxy4.log | `102baab0c31e6819e122fa5e009a8e53a9ba69190c885303f05529b39cbe53b8` |
| p5-586-server1.log | `6488634303e901bb9a48e5045490987c469110f1e805c391108a729cd5eb0673` |
| p5-586-server2.log | `d5bf82d9f65761380272ade0fe98b19da011aead98def129d65e3226716e7b17` |
| p5-587-desktop2.log | `40c9aca5d174e629f434e37232bb8e2a3a1d6105de4ee3e5b00bf8076fb28e98` |
| p5-589-win1.log | `8e9f8176bfc50dfab8dc9af36f54755e981698e639e700ccd1e66ef2ebcdeca2` |
| p5-589-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-590-desktop1.log | `1e86dbae8bdb3f83d91ade87a8c6b157220c3b71e2818aeaa531d23d2ddfadd7` |

<a id="retirement-preview-509"></a>

### 第 509 轮 空账本客户端确认与预览

[Android 处置流程](../../Client/RelaxKonOS.Client.Android/docs/features/ProxyServer.md)见 `fb346febc`。首次单元测试编译缺少 JSON 测试导入，补齐后 Gradle 离线执行两个专项类共 31 项，零失败、零跳过，并编译设备测试。下表 Android 副本为核对 JUnit XML 的用例名、总数、失败数和 Gradle 构建结果后生成的摘要。未运行设备界面。

桌面卸载预览见 `b3e10e0b1`。在本机 Windows 分别用本地读取器和 SSH 通道使用的 PowerShell 脚本操作临时夹具。单独的回执或校验文件、待写入文件会阻止清空，成对文件即使被独占打开也能按目录项识别。Ubuntu 普通账号执行 34 项检查，无跳过。LinuxUser 夹具使用不可读文件和悬空链接，LinuxSystem 使用模拟目录。两端副本只保留通过行。预览不会验证文件内容或替代[离线清空的配对与摘要检查](#retirement-508)。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-591-android-pass.log | `922712cec5bd3aba8a6096f1defd0bbc13df165f903416025525ed41d55ac290` | [原始输出](evidence/p5-591-android-pass.txt) |
| p5-592-center-pass.log | `c168e0f6fe491891ae716fbbd3b1f16079fe9d5602a32b79ce0f337c7d690cd0` | [原始输出](evidence/p5-592-center-pass.txt) |
| p5-592-ubuntu-pass.log | `264124f449efc3ef67b43717a5a0970af34a28d476ca405404a5e6af6dd6f81a` | [原始输出](evidence/p5-592-ubuntu-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-591-android2.log | `8fc24b33886251b49639d1d8542ef04c517fc6d80217d53ea3e271cfdc1cc1fb` |
| p5-592-center1.log | `273a1cc9b25e6fad2da62bb667cd990f9d94f03b33d8e731efbfce750f064261` |
| p5-592-ubuntu1.log | `aab1a60a2497f959f653c12e3aca365307317b946d866a9d904207e00f76d67d` |

<a id="retirement-clients-510"></a>
### 第 510 轮 两种系统版由客户端确认移除空入站账本

本轮沿用[第 508 轮](#retirement-508)的 Server 包。Ubuntu 使用独立 systemd 实例，Windows 使用 Windows 11 Home 虚拟机。测试先保存一份空配置，确认仍有活动账本时平台清空受阻。四组均从工作区核对修订 1、保留 1 条回执和计划号，取消第一次评审，再用新计划确认处置。保留数据卸载并按原身份重装后，已取消计划返回 404，已确认计划的回执为修订 2、保留 1 条。重复保存返回原操作号，账本与授权头未重建，加密回执和摘要配对。最后通过产品卸载入口清空测试安装。

| 安装模式 | 桌面端 1.0.9 | Android 独立测试包 | 清理检查 |
| --- | --- | --- | --- |
| LinuxSystem | Windows 桌面跨机操作通过 | 只读模拟器通过 | 临时文件和实例移除，宿主 Nginx、Squid、Docker 进程号不变 |
| WindowsSystem | 虚拟机本机桌面通过 | 只读模拟器跨机通过 | 测试账号、配置文件、程序、服务、数据及暂存目录移除 |

桌面程序在隐藏的真实窗口调用工作区按钮绑定命令和确认框命令，Android 使用 Compose 界面点击。桌面验收 ZIP、Android APK 和设备测试 APK 的 SHA-256 依次为 `162b31c64e1905377ed59607b5f9ef7a3b86a1e905f48b856b750addbf58335c`、`90c3b94535e9a86fb5b0b2e199b71c2906ffdaa0a5a13bbdd31dc56882500713`、`c9919e71c68879f6557cf3661c5a8895e5ff07023984a6274c14b5e16a35b084`。

Ubuntu 桌面首次复验暴露出先加载配置再取得管理权限时按钮可见但不能操作。修复权限通知并补回归后重新发布，完整重跑通过。Windows 首轮正确拦截清空，但脚本期待后续检查的提示。核对安装与文件后经产品接口确认空账本并正常清空，改为核对最先命中的具体文件，再从干净安装重跑通过。下表仅收录通过批次的检查行，省略带计划号的卸载输出。未覆盖个人版、物理移动设备、正在发布的配置或整份非空账本。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-593-proxy-pass.log | `ee57e08be6835c175388195477dbc0a5aa3298c6bf2f7a3b8aab76f376b5fcda` | [原始输出](evidence/p5-593-proxy-pass.txt) |
| p5-593-desktop-pass.log | `c002666ee8770b82f5aac349c8e0164f69b54e55b4de471925764813bb5ace33` | [原始输出](evidence/p5-593-desktop-pass.txt) |
| p5-593-mobile-pass.log | `2fffd635fc46c7be9fd3ff67f10be8753b324e20b6101e9313a323a8f053ea97` | [原始输出](evidence/p5-593-mobile-pass.txt) |
| p5-594-win-pass.log | `924651ebf8ac2352593c580c9edbefe96f3ae24088a4fe5d99a2d29b3eef964c` | [原始输出](evidence/p5-594-win-pass.txt) |
| p5-595-win-pass.log | `3debf74cfe3665b5af97a2f9aa2a17971769c365aa479d677bf97ec3cfc269f6` | [原始输出](evidence/p5-595-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-593-publish4.log | `4777d8c4b8fc5f4433924fa3f5403dd35ac586393d4d638acb548813d670498f` |
| p5-593-proxy1.log | `a802988ad0f7234843c3159b715c03e7bc4a63f8d0c918102183f9d21ec7f661` |
| p5-593-android1.log | `0316b8fa8f44f67b17719fab08f46611062910c331b607d8930ac3421d84ef56` |
| p5-593-desktop3.log | `1c14258229365b71af99e748d527fc669f8f44b65ea1437ccce61a836af904b7` |
| p5-593-mobile1.log | `7c4f6adf971e1cfebda809c8aab2c1fcca8eca591bcc6aeb81737a0787f1e30c` |
| p5-594-win2.log | `a1f6d8a6bcd276c565f420c3db8b13772c00392284675eb16aa094ffeeea0e4f` |
| p5-594-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-595-pre.log | `1301f53a8227952a5bd7d9d56ee080633cb192854f90d07e3bcd5c81e0d73ba9` |
| p5-595-win1.log | `0bc043d5e3fe71027042fde1b298fe906de9f41f916b8db801f26811ba52ad11` |
| p5-595-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="retirement-outcomes-511"></a>
### 第 511 轮 空账本中的队列发布结果

改动 `29a43ee59` 解决已结案的队列发布结果持续阻止空账本处置的问题。本机 `Tests/ProxyServer` 使用独立目录，分别写入已提交、已补偿和已拒绝的发布结果。持久化处置意图后重新打开，原操作结果随加密回执保留，没有重复计数。丢失或改变结果时拒绝重新启用账本，按原结果写回后可恢复。正在进行的结果、未知枚举、缺少对应操作号以及空标识均遭拒绝。

Server 的 `--p5-uninstall-only` 与 `--purge-ledger-cli-only` 回归均通过。下表仅摘录不含操作号的检查行。[第 510 轮](#retirement-clients-510)的 587 和 588 包早于这次改动。两种系统版在真实发布后清空、实际到期任务交接记录的处置、运行中发布与非空账本均未在本轮验收。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-596-proxy-pass.log | `a9846f0ea22f104b0839fecf081e3f7218ea093802a9ba58700df942a2c13c3d` | [原始输出](evidence/p5-596-proxy-pass.txt) |
| p5-596-server-pass.log | `010d377654b37e1b65278877fbc25ec1e4231f860c7bb945e636d4166c7c8329` | [原始输出](evidence/p5-596-server-pass.txt) |
| p5-596-purge-pass.log | `83c5321c26075ec2631adac35b427478345ee2dc28e0e2a7453dc96b70a6c13d` | [原始输出](evidence/p5-596-purge-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-596-proxy1.log | `2856d999ae471912e81ca8cb3696d0d3354cb5c646fe525edca927f401765c83` |
| p5-596-server1.log | `6a0b78e84175259bb9d9adaaf49dc149782a430d5c46044484e761fc7c3dd647` |
| p5-596-server2.log | `f1dcb0bfba8f246031427dc47a2ab008b56bb0caff6b341cf6655e8b034e2456` |

<a id="retirement-expiry-512"></a>
### 第 512 轮 到期任务结案信息与空账本处置

`c66a5c484` 将到期任务结案结果与清除待发布候选一起写入加密账本。本地代理专项在模拟 Helper 丢失响应后检查到任务尚未结案。接手方核对原操作回执，保持原执行者和操作号，未重发发布。另用独立文件构造已提交、已补偿及已拒绝三种结果，验证空账本处置中断恢复、重开与重新启用。重新写入时丢失或替换历史会被拒绝。任务号或操作号为空、执行者未知、前次交接信息残缺、结果未知或仅有领取记录时均不能处置。

Linux 与 Windows 到期验收工具在本机完成 Release 编译。Windows 首次编译发现证书夹具仍按 ID 调用旧删除接口，改为解除测试绑定后评审材料并按修订删除，再次编译通过。本地证书绑定专项通过，覆盖修订复核、多版本移除和入站引用阻断。此轮未在安装后的独立服务上验证新增的结案检查，也未在 Windows 虚拟机执行更新后的证书夹具。通过批次摘录省略带操作号的输出。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-597-proxy-pass.log | `8447a9b559866a94df1490b5ec50dbb88350066eb84c0a1108a540c5b9f12c7d` | [原始输出](evidence/p5-597-proxy-pass.txt) |
| p5-597-cert-pass.log | `a1bee2da743e4e30b537b05f40eb30df8ad68d32d87cfe8c3496ddb653990ac2` | [原始输出](evidence/p5-597-cert-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-597-proxy1.log | `2388d1cf55c9393d9fd042bc77b310bbe39d679dda48bf07b10cfa64b0c2f5a1` |
| p5-597-linux1.log | `952a66109419ee2acd028adf9a44ffdc615af0488900d68b58fd3ffb3949a180` |
| p5-597-windows2.log | `a6d46056ff1affcd8e2bd8a4a2b189de100620cc963f2f4c3b8c990e5d6c0cb5` |
| p5-597-server1.log | `9fb578901c53d16fc7a6ce3cf486347e3ed7657e469ac0d415f4b6b9d70b01bc` |

<a id="expiry-rejoin-513"></a>
### 第 513 轮 Linux 系统版到期任务结案与真实转发

针对 `c66a5c484` 的 Core 和独立到期进程共享代码，重新打包并安装 Linux x64 系统版 598。Server 包 SHA-256 为 `e70b1b46e9ad847f542b00168eb41a76b7bfd810eec3daf51ff42021f1099182`，独立验收工具为 `96f207819c54c10bb4e304f5ec305cf6e27f31225c298a0d67df71f65663aa68`。使用清单中 SHA-256 为 `e2bdf179c15a3652955dc44867e33ca0965c9c9b91b34267dcc5a5d639a5feee` 的 sing-box 1.14.3。宿主为 Ubuntu，systemd 私有实例只启用回环网卡。预置受管归档状态和测试授权，安装后的 Helper、Core、非 root 工作进程与原生服务共同执行。

四条授权均能访问私有目标。停止 Core 后，工作进程完成第一笔撤权，既有连接断开，保留凭据仍可访问。Core 回归后保持原操作、进程与修订。依次由工作进程、Core、工作进程执行撤权，检查原任务号、前任执行者和操作号、Helper 回执、每次增加一个配置修订，以及账本中的提交结果。停止服务错过期限且缺少索引时，工作进程单独恢复。再次接回 Core 并通过真实账号发起启停、重启后，三条过期凭据仍被拒绝，剩余一条可转发。宿主受监控服务的进程号未变。仅摘录通过的检查，操作号已替换。

本轮还在本机对 `403f0bf5c` 运行代理专项。模拟 Helper 返回不确定结果时保留发布引用，两种运行时文件选择都保留完整业务记录、修订与回执，重复请求只执行一次。该改动晚于 598 包。598 的转发证据不包含平台清空、固定版本运行时卸载或 Windows 服务。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-598-live-pass.log | `505058ca7599e65bab6b58f8fa6fcfba97f401edb6bd5ad483acbacff2b17302` | [原始输出](evidence/p5-598-live-pass.txt) |
| p5-599-proxy-pass.log | `d961ae6553dd488326d10480e6425cd7e1fa59a24d49b0b6197bfd9dfcf27d95` | [原始输出](evidence/p5-599-proxy-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-598-pack.log | `d126f7b430e439134f504c78f175ba6a4aeb5c1dfa3f3722d975a773478c1f35` |
| p5-598-fixture.log | `5e254a362844288429cf6a87c04cd2a808890221340f1831d8494e60eb306738` |
| p5-598-live1.log | `066adfb4bc6cdce4b30597526d02a7be1295674d9e2cd252260482b5bb0e756a` |
| p5-599-proxy2.log | `5bf82a6019385195986731c16e0b97a20d0b3bcd2d9288c11335f335d0b80e38` |

<a id="runtime-retirement-514"></a>
### 第 514 轮 Linux 系统版固定版本运行时与入站账本独立移除

在 Ubuntu 临时 systemd 实例全新安装 Linux x64 系统版。599 与 600 的 Server 包 SHA-256 分别为 `70fb7cd08685f9c7857a983d24e1f19a7b548839d852bc4c873f8f575aab7365`、`6facb6f9a6e1bb2c4b2d99b364979ea1a031dc815ca9fab6abca385c634c761c`。Server 需要包含运行时卸载队列的改动 `403f0bf5c`，600 还需要部署更新后的平台卸载脚本。已逐字节比对 600 包内该脚本和仓库版本。只在隔离实例向固定缓存放入[第 513 轮](#expiry-rejoin-513)同一份受信任归档，通过正式 API 安装与启动 sing-box 1.14.3。未修改宿主的同名服务。

- 在真实 HTTPS 控制会话创建一张临时证书、入站草稿、代理用户和凭据。发布后用回环 TLS 握手核对叶证书指纹。先保留文件卸载，确认配置和缓存仍在，再安装、发布并删除运行时文件。两次都核对注册与程序已移除、草稿修订和用户凭据保留、引用中的证书不能删除、非空账本不能处置。
- 分别停用、评审并移除凭据和代理用户，保存空配置，单独授权删除证书。确认处置空账本后，核对加密回执与摘要。保留平台数据卸载、原身份重装，再提交两次发布和两次运行时卸载的原请求，得到四个原操作号，活动账本未重建。
- 599 版在最终清空返回 66。复跑确认仅剩固定目录的空 `state/instance.lock`。600 版逐阶段核验锁文件和目录，在临时占用锁、恢复配置、额外状态符号链接、锁有硬链接四种情况下均拒绝清空，Core、Helper、到期工作进程保持原进程号。移除测试干扰后完成平台清空，核对程序和数据目录均已移除。
- 扩展复跑时使用两条凭据，首次在重启后过早读取 Core 进程号导致测试中止。改为等待新进程身份、监听套接字归属和匿名请求的 401 响应均核对成功后再登录。全新实例复跑通过。Core 停服期间，独立工作进程保持原进程号，原生配置的授权从两条降至一条。Core 重启未再次重启 sing-box。API 确认原凭据仍生效、临时凭据已失效，之后两种卸载均保留两条凭据。
- 本轮覆盖成功发布与到期接管后的逐项移除。未验证整份非空账本直接销毁、已补偿或拒绝的发布结果在实机重装后的恢复，也未覆盖其他安装模式和受管归档事务。桌面执行专项测试，Android 仅构建。仓库副本摘录去重后的 PASS 行，失败轮只登记本地日志摘要。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-600-runtime-pass.log | `92ed56328028201452dfb19b0461342e6741ded7171192988838c4dbcc19801f` | [原始输出](evidence/p5-600-runtime-pass.txt) |
| p5-600-expiry-pass.log | `101dcfa1f2c3687e3f89c8f0adb901d8d74bbf5db34a9f86d2fd1e57669e4409` | [原始输出](evidence/p5-600-expiry-pass.txt) |
| p5-600-preview-pass.log | `932c8a17d953a9c9c4c651894588a622a2198e4fbdd41562b5601f0a7f3fbb8e` | [原始输出](evidence/p5-600-preview-pass.txt) |
| p5-600-desktop-pass.log | `ee57e08be6835c175388195477dbc0a5aa3298c6bf2f7a3b8aab76f376b5fcda` | [原始输出](evidence/p5-600-desktop-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-599-pack.log | `ecc1f13ea45ccbc719f84086721cdc5c2754ea8ab1d0f90d76303ecbaeaa2fb3` |
| p5-600-pack.log | `dc1ffa3b2e888db6d5f6e76bb7c5ecd336521cd305f28c8cc843eb5bb8c229a6` |
| p5-600-live1.log | `05f99691e2e75241413cb3885a0deae08a2b26f096c2eecd8aee5f66259a285b` |
| p5-600-live2.log | `4a3f881c5910c0addbd82832534fa9c3ef20a860c79971229fb02ef7deba0221` |
| p5-600-live3.log | `2702f3ecb2792d19f704c149248ce08978782fb3be2f4135a383b22c8b66d66f` |
| p5-600-preview2.log | `da29408dc6d296c708dfe31a6bc2fdb1bff4b1e4c65bf9430c2144603bfec774` |
| p5-600-desktop1.log | `091f42e3e703c7116c6b868545f59a85dbecaab2a4a13165d5cd8a88b76ba341` |
| p5-600-android1.log | `a3b4a7eaf419cebec7ba0396b5f20cf2e310cd41132379b3f551df9a6282e525` |

<a id="windows-expiry-rejoin-515"></a>
### 第 515 轮 Windows 系统版到期执行权交接与结案核验

在全新 Windows 11 Home x64 虚拟机使用 [WindowsManagedExpiryAcceptance.ps1](../../Tests/Deployment/WindowsManagedExpiryAcceptance.ps1) 复验[第 308 轮](#windows-expiry-stream-308)的真实 VLESS/TLS 转发，并增加 [LocalService 密封结案检查](../../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/WindowsExpiryFixture.cs)。Core 和独立到期进程都要读取更新后的交接记录，使用完整 601 版系统安装包。Server、测试程序和固定 sing-box 1.14.3 归档的 SHA-256 依次为 `c4783e32bf3e7b721b283e75c2494027c29209717f4dd08467e9ec716e24b8c8`、`8443e8e89de852dd3ddeec7329897a33f998473df80433d7786b5a348cc739db`、`d8b86ef58936dba9230ec6a57ffa4243933f3c14ef4809828b6c553440ed1518`。

- 预置四条授权，只复制密封账本和授权头，未复制到期索引。独立工作进程、Core、独立工作进程依次单独执行。成功转发依次为 3、2、1 条，被拒绝依次为 1、2、3 条。后两次到期前验证双向数据，过期后存量连接两端均关闭。
- 每次执行后停下两端，核对同一任务的不同操作号、已提交结果、前后执行者与剩余授权数。相同密钥环换用其他安装身份无法读取和调度。最后同时运行时仍是修订 4、同一操作和原生进程，工作进程与 Helper 未被替换。
- 移除测试注册、组件、平台及暂存目录。账本由测试服务预置并清理，此轮未验证在线逐项移除或个人版。仓库摘录 PASS 行，核对任务与操作号后隐藏标识。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-601-expiry-pass.log | `ef80304fe4003496d627c120e467b6817ae5f70a1df41c47dd101e1187020112` | [原始输出](evidence/p5-601-expiry-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-601-pack.log | `9e76fdf94b0e2d85003c8f27ec4a93676851974fe155871d383557a974847298` |
| p5-601-fixture.log | `ba13fcf314f1dc5ba7518869e28de183acce9061c6c62e2f17f993405bbc1ab8` |
| p5-601-win1.log | `a777ebe2c3a7006feef3c2329702370e6d69082902d6f0079c3790d4641ba2b7` |
| p5-601-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="windows-runtime-retirement-516"></a>
### 第 516 轮 Windows 系统版已发布入站逐项移除

在清空的 Windows 11 Home 虚拟机重新安装[第 515 轮](#windows-expiry-rejoin-515)同一 601 版 Server 和同一固定摘要归档。602 是测试目录序号。验证涉及 Server 队列、Helper 注册及平台卸载，使用完整系统版。按[入口说明](../../deployment/README.md)运行 `-ExerciseInboundRuntimeOnly`，测试代码 `635dcc9e2`。

- HTTPS 控制会话签发临时证书，创建入站、代理用户和一条凭据。两次发布均在回环核对实际 TLS 叶证书。分别保留和删除运行时文件，核对 SCM 注册、程序和安装标记消失，配置和缓存符合选择。两次均保留原草稿、代理用户、已启用的凭据以及证书引用，凭据不再生效，非空账本不允许处置。
- 停用并删除凭据，移除代理用户，清空草稿，单独确认删除证书，处置空账本。保留卸载前后均核对密封摘要，原身份重装后核对处置回执，原保存、两次发布及两次卸载返回原操作号，四次发布或卸载仍为成功。未重建活动账本。通过产品入口清空平台，脚本另行移除本次创建的组件测试目录、临时账号、用户配置和暂存目录。
- 仅覆盖固定版本运行时成功请求的重放。未注入响应丢失、拒绝或补偿，未验证个人版、受管归档卸载或整份非空账本直接销毁。独立到期使用上轮的单独场景。仓库摘录 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-602-runtime-pass.log | `fca3b495e4d1c42f6d7ae366e799309b2f5694e1df95afcdf5ddf1674a502d1f` | [原始输出](evidence/p5-602-runtime-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-602-win1.log | `2c3bf1a8a2d816980fbf3ecbc73f9af5bd90ff5571e5fa0f778707e824e845ad` |
| p5-602-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="fixed-publication-517"></a>
### 第 517 轮 Linux 系统版固定版本入站发布的拒绝、提交与补偿

在 Ubuntu 私有 systemd 实例安装 Linux x64 系统版 603，Server 包 SHA-256 为 `0cc20ac731af184e39f005aa20b5bdfd6f677b961cdf17ba3ad5f0cc774199a0`。生产改动 `76083997a` 涉及 Helper、协议和两端共用的发布证据，使用完整 Server。测试 `9494c23f4` 延续[第 514 轮](#runtime-retirement-514)的固定归档和 HTTPS 入口。使用真实队列和原生 sing-box，未改写操作库、账本和 Helper 回执。

- 首次发布用空目录阻止候选写入，核对无上次发布摘要的拒绝回执。解除干扰后按原操作恢复，终态为配置发布失败，未落地配置。
- 既有发布正在切换时，按服务主进程、可执行文件和已打开的进程描述符核验，只终止隔离安装的 Core。Helper 在后台完成切换，回执候选摘要等于当前文件摘要。重启后通过原操作号恢复成功，组件进程号保持切换完成后的值。
- 重新启用临时授权形成不同候选，阻止提交标记写入，使自动补偿也无法写回原标记。确认回执在途。解除干扰后显式恢复，原操作以配置发布失败结案，文件恢复到原摘要，服务停止且未启用开机启动。
- 逐项移除、空账本处置和保留重装后，原发布键和恢复键仍返回原操作号及对应结果。两次运行时卸载重放和平台清空通过。宿主服务进程号未变。未覆盖整机断电、受管归档或个人版。
- 本地测试覆盖首次发布、保留文件和既有发布三种起点的四类状态，拒绝错误操作号、漂移和无效记录。受管服务 16 项和入站队列测试通过。仓库副本选取不含操作标识的 PASS 行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-603-runtime-pass.log | `387ea11bf7238204e462fd766d37f99fbd47adc962f6696c2ec0d013840ebf29` | [原始输出](evidence/p5-603-runtime-pass.txt) |
| p5-603-managed-pass.log | `beb4edd763e8f13f4dcfe1cf97000a8ca1cb42ca809fb0828ca0c8f59891a866` | [原始输出](evidence/p5-603-managed-pass.txt) |
| p5-603-proxy-pass.log | `4031513364b679a5c7fe3cd3bf9d9e3da37541a05a14340cd53fb55786d29096` | [原始输出](evidence/p5-603-proxy-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-603-pack.log | `f2b9667505f59ca7fbb0bd22fbf795ddc3228a72413f68f55589c0355d6c7459` |
| p5-603-live1.log | `7cd09199ea704235f756c9f48d96ee8eaa248abf1f09b29dde5e18d12ac124ee` |
| p5-603-managed1.log | `65465e49dc5bbf65bf959c1e45ae4343f0b1ba860154a8353efbffe544fd8447` |
| p5-603-proxy1.log | `8cc162414ab743c6baecfaeee58c72faa67464daa38b180fde66b85d3ee9414d` |

<a id="windows-fixed-publication-518"></a>
### 第 518 轮 Windows 系统版固定版本入站发布的拒绝、提交与补偿

全新 Windows 11 Home x64 隔离虚拟机安装 604 系统版。沿用[第 516 轮](#windows-runtime-retirement-516)的 HTTPS 测试和固定归档。生产改动 `76083997a` 同时影响 Helper 回执及共享契约，需要完整系统包，SHA-256 为 `d302514da82beec27464d2299192eea8ef4423bcf946746ac24f4319bcf931ba`。通过 `8941847ca` 的[运行时用例](../../Tests/Deployment/WindowsInboundRuntimeFixture.ps1)验证 Windows SCM、原生 sing-box 和产品队列。

- 首次发布候选写入被阻止，没有原发布摘要，解除故障后恢复原操作的失败结果。随后正常发布和保留文件卸载均通过。
- 再安装并发布，在新的发布处于在途状态时，按已安装版本的可执行路径、SCM 服务进程号和进程句柄终止测试 Core。Helper 完成切换，已提交摘要与磁盘一致。重启 Core 后使用原操作号恢复，SCM 组件进程未再次更换，回环 TLS 叶证书匹配。
- 增加未发布授权，阻止发布标记写入，使 Helper 无法完成自动补偿。解除干扰后按原操作显式补偿。旧文件摘要恢复，服务实际停止，SCM 启动方式为手动，未发布授权没有生效。分别移除额外授权和运行时文件。
- 逐项移除业务记录并处置空账本。保留重装后逐项核对保存、发布、恢复、卸载请求的原操作号及结果，验证平台清空。脚本单独清除本轮测试组件目录、账号、用户配置和暂存目录。记录是 PASS 行摘录。未覆盖 Windows 个人版、断电或受管归档事务。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-604-runtime-pass.log | `f88bb7a8bde0133f64283176d05fd89fd646218fc13536eea31273f37294f186` | [原始输出](evidence/p5-604-runtime-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-604-pack.log | `bfe9471defee14885d65a24edc9d6b82355e01e77ce23d0af068b820ad220697` |
| p5-604-win1.log | `dcfcb5057b54d6d541f9e2c5b21de16c87642160b66c15e47f0be82c6f174244` |
| p5-604-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="retirement-uninstall-519"></a>
### 第 519 轮 空入站账本的第 6 阶段交接

生产提交 `9ef7fcb5d`，整机脚本 `18f94d51b`。改动涉及 Core 停服封存、共享契约、离线协调器和两个平台的卸载入口，采用完整系统版安装。[执行参数](../../deployment/README.md)为 Linux `--retire-uninstall` 和 Windows `-ExerciseRetirementUninstallOnly`。Ubuntu 临时 systemd 实例安装 605，Linux x64 包 SHA-256 为 `ca50353f31611377c50b6c5675894d3e33f74d6eb5b52c3eb12d8d23532abd40`。Windows 11 Home 隔离虚拟机安装 606，Windows x64 包 SHA-256 为 `a05d0fd6114665963e1256d72d54d9c40ca130489d288e0fd0e6b66492cf903e`。

- 两端均通过 HTTPS 保存空配置，核对修订 1 和一份回执。在线确认与卸载授权不能交换评审，未确认不能签发。撤销首份授权后另行申请，处置尚未执行，原账本仍会阻止直接清空。已撤销的授权在停服前被拒绝。Linux 另验组合清空拒绝，原服务进程号未变。
- 有效授权经正常停服，核对唯一第 6 阶段目标与所选计划匹配。卸载后无活动账本与授权头，密封回执摘要匹配。按原身份保留重装，已用授权不能再次执行，已撤销计划查不到回执，已执行计划的配置修订为 2，保留一份回执。原保存请求返回同一操作号，未重建活动账本。随后通过产品入口清空。Linux 宿主受监测服务进程号未变，Windows 测试用户和暂存目录已移除。
- 本机核对两套脚本的参数、相同业务状态重新加密造成的代次变化、封存文件替换、交接前取消与中断恢复。持久意图改名后中断为文件级模拟，错误摘要在删除前被拒绝，恢复原件后重启读取完成处置。未做整机断电。仓库摘录已筛选的 PASS 行。
- 本轮为系统版 API 验收，不覆盖客户端交接界面、非空账本直接删除或个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-605-retire-pass.log | `9a080cb012d4527d2ddc8982d05e28ad4405c92f75e98f3479d08c39510820dc` | [原始输出](evidence/p5-605-retire-pass.txt) |
| p5-606-retire-pass.log | `8e5d4373c0da36268162f5f0a9fac77fdccb83e83c410d0918acd3161c66ad82` | [原始输出](evidence/p5-606-retire-pass.txt) |
| p5-605-server-pass.log | `9bb1988b68e976eda073217d6882690ab79d5dbec944be743ac39312550f9d9b` | [原始输出](evidence/p5-605-server-pass.txt) |
| p5-605-proxy-pass.log | `39d6e7fce1377bd7f78eb9f6265afc89282e615ba6b15ae0b552d745f0ca4d46` | [原始输出](evidence/p5-605-proxy-pass.txt) |
| p5-605-selection-pass.log | `8cf1a715921485514f6d3a460fffa6b5cc4707e7ba9b03e8cfc7f0c91e5470b7` | [原始输出](evidence/p5-605-selection-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-605-pack.log | `58e088331b06b06f2ea6f9481fa831fb4bf9f5526c59cf7f44b308f3ad629e19` |
| p5-606-pack.log | `cd46d06a52bb105ddba6503dfc2b541e4dd5b1adee5b76641d923a82d29ef2a3` |
| p5-605-live1.log | `df8c60e540e433b6eadb1494f34f559501451599ca6c70481b1f43a6f21cf619` |
| p5-606-win1.log | `6f4f0256daa317488f17a6d707c0c9f41c6f0f9bb8ddf91815a41d2f1fb1ab8c` |
| p5-606-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-605-test2.log | `fef32e2d9a1aed04cc9ce8e89a75382b1a5eca838c7198864bc8753dae098090` |
| p5-605-proxy3.log | `3ff5f48b361b9f94a4f9120854c132c1d3a633d5ec0b28253443cb7d27ffffb2` |
| p5-605-sh.log | `e6e103d0b781fe4db5990daa6d921e93ec141692f119c92a8f8e5fa1861daf8e` |
| p5-605-ps.log | `7ddb99931d58d0cadbe0ebdd169fd9495ffec9369133286219654faa3205ce92` |

<a id="windows-retirement-handoff-520"></a>
### 第 520 轮 Windows 系统版桌面端空入站账本交接

Windows 11 Home 隔离虚拟机 nanami，系统版第 607 轮暂存目录，复用第 519 轮的 606 包（SHA-256 `a05d0fd6114665963e1256d72d54d9c40ca130489d288e0fd0e6b66492cf903e`），桌面验收程序归档 SHA-256 `f52eeac18f6013fe91cb04cc60c2859458379bd1025f9605439356639c1481d9`。本轮必须实际停服、卸载和保留数据重装，使用完整系统包。桌面测试通过固定证书的本机 HTTPS 访问该安装，在原生窗口中驱动 ProxyServerWorkspace 和交接对话框。评审确认由测试程序应答，无人工点击。

- 在线和卸载评审不能混用，空配置仍阻止平台清空。取消后未提交，首个交接码关闭后撤销，后续选择取代旧授权。核对默认隐藏和主动显示后，将界面显示的授权交给卸载脚本。
- 已撤销的授权在停服前被拒绝。最终授权只提交指定的第 6 阶段目标。停服后关闭窗口，已清空显示并报告撤销结果不确定。
- 保留数据重装后，回执和校验文件均存在，已消费的授权被拒绝。取消的计划查不到回执，确认的计划有回执，重放原保存请求返回原操作号。已通过产品入口清空隔离安装，并清理临时用户、配置文件和已校验的暂存目录。
- 本机桌面专项检查通过 14 项。以上设备记录仅覆盖 Windows 系统版桌面交接。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-607-win-pass.log | `e9088b62821306a401f2fa89184982c9b87f65d59f12545d8017885e4c7c32b4` | [原始输出](evidence/p5-607-win-pass.txt) |
| p5-607-desktop-pass.log | `e53c0637693bf58ee8b562c3c76585377a50b0a5594f85a0dd5ff05e0ecfa7b0` | [原始输出](evidence/p5-607-desktop-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-607-win1.log | `0767a7e7ff867ce45cdb6653fd8eb3510a6f344e75e4dfa8f84f2d257a198ddf` |
| p5-607-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-607-desktop1.log | `afc06e69fc02dfe089bdc20dbbdd4b771f3967a516ade3a5ee925c03d6a8d145` |
| p5-607-publish.log | `9f4ca88538c0d5e68606ca762ab53dc3e05f988b18495bcc7835d5abcc97f5ca` |

<a id="retirement-handoff-521"></a>
### 第 521 轮 两种系统版空入站账本卸载交接复验

本轮需要走完整停服、卸载、保留数据重装和最终清空，复用[第 519 轮](#retirement-uninstall-519)的 Linux 605 和 Windows 606 系统包。桌面程序使用[第 520 轮](#windows-retirement-handoff-520)归档的同一构建，Android 使用只读 Medium_Phone 模拟器及独立包名。应用 APK 的 SHA-256 为 `92eb0dfe0a35d24b652d9d0cc40617f080f9148e5aa191ec9744b850794584ee`，最终测试 APK 为 `8e6274393dcd7e920e1f2ca483c04a017b3dff691560c084a62330b1a58654a2`。

| 安装模式 | 桌面 | Android | 清理核对 |
| --- | --- | --- | --- |
| LinuxSystem | Windows 桌面跨机通过 | 模拟器跨机通过 | 两次独立 Ubuntu 临时系统均已移除。宿主 Nginx、Squid、Docker 进程号不变 |
| WindowsSystem | [上轮本机桌面通过](#windows-retirement-handoff-520) | 模拟器跨机通过 | nanami 上的第 610 轮隔离安装和暂存目录已移除 |

两端均通过固定证书的 HTTPS 连接，交接通道临时建立并在结束时关闭。先取消评审，再签发并关闭首份授权，最后保留第二份授权至卸载。服务端拒绝已撤销及已取代的授权。停服后关闭交接窗口，界面清空显示并报告撤销结果不确定。重装后核对封存文件和授权不可复用，已取消计划无回执，已确认计划保留回执，重放原保存请求返回原操作号。

Android 首次对 LinuxSystem 运行时（本地记录 p5-609-android1.log），测试在查找显示按钮时失败，未计入通过。测试改为分别检查授权结果与界面节点出现后，两种系统版复验通过。Android 本地仓库与视图模型单测共 32 项通过。以上结果不覆盖实体移动设备或个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-609-desktop-pass.log | `a951a6d0865bf1602833ea7bb09f362dd8442c0d2aa2c444f416124103a88333` | [原始输出](evidence/p5-609-desktop-pass.txt) |
| p5-609-mobile-pass.log | `34b7c5acd3e507dc69d778d61660e0e2722229b99ef52d5a55cccee61c2dde46` | [原始输出](evidence/p5-609-mobile-pass.txt) |
| p5-610-win-pass.log | `db220045d182c6641192bbad3665a1b0838580bce83b8b84ada28a6df800b5be` | [原始输出](evidence/p5-610-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-608-android1.log | `8e5ee6ee19ee19cabcde42adb601cdf8ef7b94ecf060063b40c1aef042607a4d` |
| p5-609-android1.log | `709a3d9d067c69d02373fc6d810620615137ec1f009095824e49a0b66b634d71` |
| p5-609-android2.log | `a794c14436606c2684f521a9b5238eaa06338968e5f2ea5c7d04f59bf5ae9fda` |
| p5-609-android3.log | `6643f0819005d8cb04a858ea60ed7ee2de6dafc97d739d2636b5283c5fd8dd17` |
| p5-609-desktop1.log | `3691223de0ddee515c2b801f07036c267ab6908f37025995a3de028404acba2b` |
| p5-609-android4.log | `5e817fdf5ed37d8f892a69ba31212b6c7c55a255aedad7c29512e89e22e0e713` |
| p5-610-pre.log | `a873700c412d439d12a7dab736a1f3314dbabfb44831dbb3038f89c4ece5239f` |
| p5-610-win1.log | `736fc8174dad80d208308021367852b3f0732282f7904e8f0eb04de9b2eb79ee` |
| p5-610-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="windows-nginx-retention-522"></a>
### 第 522 轮 Windows 系统版独立处置已移除程序的 Nginx 保留目录

Windows 11 Home 隔离虚拟机 nanami。Core 新增受控接口，Helper 在程序移除时记录原目录范围，Windows 卸载器增加独立选项，使用 612 完整系统版包（SHA-256 `e09b476c41525b2de50c85069fb66c5eac657c0dc5d12832a3ef32e6180314db`）和固定归档 Nginx 1.30.6（SHA-256 `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e`）。使用 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -ExerciseNginxRetentionOnly` 的专用临时账号及仅回环的测试服务。

1. 上传并安装真实程序。两次清空请求都在停服前被拒绝。默认卸载后保留程序和站点，原身份重装前后，独立服务及主进程未更换，站点 HTTP 200。
2. 明确选择组件移除后，监听关闭，内外组件回执吻合，程序消失，配置和站点仍与原内容相符。平台重装后仍拒绝清空。Helper 保留记录与接口返回的目录编号、修订及数量一致。
3. 未确认、篡改数量与撤销的授权均被拒绝。授权后对站点文件等长改写或独占打开，卸载均在停服前被阻断。恢复原字节并释放占用，重新核对配置和站点，原授权只提交指定目录的第 6 阶段。
4. 原身份保留数据重装后，取消计划没有回执，确认计划的目录编号和修订匹配，不可重用授权，清单为空。最终清空完成。组件共用宿主缓存按设计保留。验收前已确认该缓存不存在，结束后单独核对 403 个条目及无引用服务，按验收环境清理。已移除临时账号及专用暂存目录。

本机另验 NTFS 文件替换、备用流、硬链接、写入占用、授权范围、回执回滚与归属、脚本选择顺序和数量限制。未覆盖旧保留目录、Linux、个人版、桌面或 Android 操作、删除过程中断电及部分提交后的恢复。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-612-win-pass.log | `2bd9a11dab8b08693bb5ceaa19bff783007fda9a891faccaaa13bcfefbe9eee8` | [原始输出](evidence/p5-612-win-pass.txt) |
| p5-612-server-pass.log | `5ec92a8d40cc816cdbc3d5e87a6c9447460748aeb0548e4c22500ca76a3719cb` | [原始输出](evidence/p5-612-server-pass.txt) |
| p5-612-selection-pass.log | `1afa8693801c1728b7c3f578f1d8d0cfac4dc29d2090fce16bf8f250c5ff14c1` | [原始输出](evidence/p5-612-selection-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-612-win1.log | `5dc3e851ec66434e8b79dc82c57bad21437238bc6223618e5014000b8bad4475` |
| p5-612-cache.log | `92b747aa390ac50ef7366d3474950b0a710d474349eab115afdcd9ffd3e1183a` |
| p5-612-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-612-pack.log | `0b6850b758a317e03486b4ff6ab3fdfa7c76dba1fad9d78ef3dddd8452590c6a` |
| p5-612-test3.log | `2960974e1b0cc6f5e4f809f5c239110ac2596b1b854f0dd32bcc5c9b0505f01f` |
| p5-612-selection.log | `1afa8693801c1728b7c3f578f1d8d0cfac4dc29d2090fce16bf8f250c5ff14c1` |

<a id="windows-nginx-recovery-523"></a>
### 第 523 轮 Windows 系统版 Nginx 保留目录中断恢复

Windows 11 Home 隔离虚拟机，全新系统版 0.3.0-dev.stateless615，真实 Nginx 1.30.6。Core 增加受保护的移除记录并改变离线事务和清单契约，需要完整 Server 包。沿用[第 522 轮](#windows-nginx-retention-522)的自动服务、回环 HTTP、保留重装、显式组件移除和原站点核对。执行 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -ExerciseNginxRecoveryOnly`，各次中断前均先探测删除访问，要求 Windows 报告共享冲突。第 6 阶段失败后检查恢复材料、服务注册、后续阶段未执行，恢复原服务，重新认证并拒绝旧授权。

| 中断位置 | 实机结果 |
| --- | --- |
| 锁定 logs 子目录 | 站点样本已删除，核验文件尚在，原计划无回执。新授权不能删除后来加入的文件，新增文件内容不变 |
| 锁定原根目录 | 仅余原空目录。用同名新建空目录替换后被拒绝，原计划仍无回执 |
| 锁定恢复记录 | 目录消失，原回执已提交。旧授权和整机清空被拒绝。新授权只清理恢复记录，重装后原回执可查、撤销的计划无回执、清单为空、已用授权被拒绝 |
| 收尾 | 正式清空成功，删除临时测试账号与配置。无服务注册后逐项比对测试包的 403 项组件缓存，再单独清理缓存与暂存目录 |

失败记录也保留摘要。613 首次运行的恢复记录没有可用访问规则，删除首文件前停止，37 个原文件仍在。改用受保护核验文件的访问规则。615 首次脚本只打开属性句柄，未在目标位置制造共享冲突，不能作为部分移除通过依据。两次均先核实安装身份和测试目录再单独清理。615 第二次从同一压缩包全新安装并通过。这里验证受控文件锁和服务恢复，未模拟突然断电。

服务端专项 28 项通过。桌面 `--current-nginx-only` 窗口和模拟 HTTP 测试通过，Android 三组 23 项单元测试及应用、仪器测试包编译通过。双端与该虚拟机的真实界面交接尚未覆盖。[Android 使用说明](../../Client/RelaxKonOS.Client.Android/docs/features/Nginx.md#windows-系统版-nginx-保留目录)。仓库副本仅保留去重后的 PASS 行和 Android 测试结果 XML 摘要。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-613-server-pass.log | `c6585880dd26d7152d2b227d10401a70b9bd4668008fd5dc19cf04b063339fe5` | [原始输出](evidence/p5-613-server-pass.txt) |
| p5-614-desktop-pass.log | `a6470009677d9d74c7cc723a31de4c037dc7ac8725c7b35a0714be195b63512a` | [原始输出](evidence/p5-614-desktop-pass.txt) |
| p5-615-win-pass.log | `0144e5b106fa89cb26ce694abcce2f3301757b8994a48852fea6cc88a36de790` | [原始输出](evidence/p5-615-win-pass.txt) |
| p5-616-mobile-pass.log | `0fa38a29ec138144226fbadba6e3885ac81c0b4a8a8aac5d80c71fb4fe49a41a` | [原始输出](evidence/p5-616-mobile-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-613-win1.log | `0baa133f82ede18783a5087bac3e72c0f7e665661ea31e69a2827a2bd37ade55` |
| p5-613-test3.log | `1294e58ca471fd56fcc2c468bf796d7dbe353f3c5b38fb5a54650433a7fa0519` |
| p5-614-desktop2.log | `90489be770c5fb39793b183cf5f4c9970c3c205a04f195cb90e18edea2f1669a` |
| p5-615-win1.log | `0e8d267705de7dd599ef2ac598ebe6f4f704286a4e49def8bf0b1dfde2654a51` |
| p5-615-win2.log | `5d27c4533a29e1e33065cab0d038521ed61208069223938fce10e476f55d2dbc` |
| p5-615-cache.log | `92b747aa390ac50ef7366d3474950b0a710d474349eab115afdcd9ffd3e1183a` |
| p5-615-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-615-pack.log | `e267541cd8ab697cb65d63ce951a9dd2518865e50b8aa66b80c8511ac0c8c83b` |
| p5-616-android2.log | `a8d3ac1ed88a1fdf4f2b4fa8284e50161237a87b83b6d68d12d1f04b766f1898` |

<a id="windows-nginx-desktop-524"></a>
### 第 524 轮 Windows 系统版 Nginx 桌面交接

在 Windows 11 Home 虚拟机重新安装 [615 服务端](#windows-nginx-recovery-523)，使用固定指纹的回环 HTTPS 和 Windows x64 自包含桌面验收包 617，压缩包 SHA-256 为 `56bfd7f472fa344354c7ab54fd5a82b8478a5c9fd2d03bd71342a4b1bd5819bc`。同机运行 `-ExerciseNginxDesktopOnly`。该轮要跨越整机卸载与保留重装，沿用原服务端包，未更换组件实现。

- 真实 Nginx 1.30.6 服务与站点经历默认保留重装，主进程、SCM 服务进程和回环 HTTP 200 均保持。显式移除后，站点、配置及核验记录仍在。文件锁及等长修改在停服前阻断。
- 在原生 HWND 的 Web Server 应用实例页展开保留目录，选择同一编号。确认回调先取消再确认，实际授权窗口初始隐藏授权，显示后关闭并撤销，再申请新授权。卸载器拒绝已撤销授权和早先的 API 授权。新授权经私有管道交给第 6 阶段，仅删除对应目录。关闭时显示值清空。
- 原身份重装后重新登录，在新窗口读取空清单并按原计划号查到匹配的编号和修订。服务端另验已用授权失效、取消的 API 计划无回执，最终清空平台。临时账号、单独核验的组件缓存和暂存目录均已清理。

客户端测试使用真实窗口与命令，脚本提供确认回调，未覆盖人工交互、跨机桌面连接或从窗口发起中断恢复。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-617-win-pass.log | `1b6a32166b0426894f714356192211b33eed1ce1d0d503f6faf464cde8293271` | [原始输出](evidence/p5-617-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-617-win2.log | `a64acaf7d1eb12cce026e6405899d531a390931a49f49210fd23ccdef6b0d1ab` |
| p5-617-cache.log | `92b747aa390ac50ef7366d3474950b0a710d474349eab115afdcd9ffd3e1183a` |
| p5-617-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-617-publish1.log | `612f53f60029fa692681e39961cbe6443eb3e1bd7b9d5a3f16b5b2298c8cc802` |

<a id="windows-nginx-android-525"></a>
### 第 525 轮 Android 交接 Windows 系统版 Nginx 保留目录

Windows 11 Home 虚拟机重新安装 [615 服务端](#windows-nginx-recovery-523)以覆盖整机保留、组件移除、第 6 阶段和重装。使用 `android_system_handoff.py --kind nginx`、`-ExerciseNginxAndroidOnly` 和[隔离 Android 仪器测试](../../Client/RelaxKonOS.Client.Android/docs/features/Nginx.md#windows-系统版-nginx-保留目录)。仅使用已核验的测试虚拟机和只读 Medium_Phone 模拟器。

- 使用真实 Nginx 1.30.6。平台卸载和重装前后，回环 HTTP 返回 200，服务与主进程身份一致。程序显式移除后仍有站点和受保护清单，内容变化和打开的文件阻断卸载。
- Android 通过临时私有回环连接核实 TLS 指纹，控制端登录后打开实际 Compose 交接面板。按编号选中目录并核对修订，取消一次评审，申请并撤销一份授权，重新确认并显示另一份授权。Windows 拒绝前一份授权及先前的 API 授权。
- 第 6 阶段只移除获批目录。服务端已离线时关闭面板，显示过的授权清空，撤销状态保持未确认。仪器测试通过。Windows 脚本用原身份重装后查询原计划回执，核对编号和修订，确认清单为空、已用授权失效，最终清空平台。临时连接、组件缓存和测试目录均已清理。

该轮只验证交接面板，未覆盖从 Android 首页导航、在 Android 端重装后手工查询回执、实体设备或中断恢复界面。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-618-win-pass.log | `1e14f807a988b5243c09df54e7391aee647401002befeb38f04358b3ee947adf` | [原始输出](evidence/p5-618-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-618-win1.log | `73629dc6cc4608ca020e7105f039e6e98436fce7e28722ef59b468e2699e8250` |
| p5-618-cache.log | `92b747aa390ac50ef7366d3474950b0a710d474349eab115afdcd9ffd3e1183a` |
| p5-618-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |
| p5-618-android1.log | `82ec6b5b431b8bddcd397ff23b6d0003ec786fa35a5f302447ce2049776f0f31` |

<a id="windows-nginx-inventory-526"></a>
### 第 526 轮 Windows 系统版 Nginx 首次查询和安装后回归

Windows 11 Home 虚拟机首次安装 0.3.0-dev.stateless619。清单入口属于 Core，复验跨越整机卸载和重装，使用完整包。原先先检查目录是否脱离使用，未曾安装 Nginx 的机器会提前访问不存在的目录。现在先检查路径，只有确认目录不存在才直接返回空数组。已存在的路径仍需检查类型、链接、权限、占用和身份。

- `-ExerciseNginxRetentionOnly` 在安装 Nginx 之前确认存储目录不存在。控制端登录后查询得到 HTTP 200 和空数组，查询结束后目录仍不存在。
- 接着安装 Nginx 1.30.6。经保留卸载、重装、显式移除组件、等长内容变化与锁定检查、仅移除已授权目录，原身份重装后能查回执。撤销计划无回执，已消费授权不可重放。最终清空通过，临时账号、单独核验的组件缓存和测试暂存目录已清理。
- 本机 `--p5-uninstall-only` 29 项通过，包括缺失的父目录、同名文件与使用中目录。Windows 卸载选择和启动器解析检查通过。证据副本只保留通过行。本轮使用 API 与卸载器，桌面与 Android 交接结果对应 [524](#windows-nginx-desktop-524) 和 [525](#windows-nginx-android-525) 使用的 615 包。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-619-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-619-server-pass.txt) |
| p5-619-selection-pass.log | `457832c914bfc9a6716b5338c39820bf07974db9bf5ba929a4cb213d7165a81d` | [原始输出](evidence/p5-619-selection-pass.txt) |
| p5-619-win-pass.log | `ae051e9eacbef948aa32cc2dfa0237a49f74f43aec433f104f322243fdb1d25b` | [原始输出](evidence/p5-619-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-619-test1.log | `e48d25e37f734db2a892628865392a99af531e041670aefc0a29bee9bcaee376` |
| p5-619-selection.log | `1afa8693801c1728b7c3f578f1d8d0cfac4dc29d2090fce16bf8f250c5ff14c1` |
| p5-619-bootstrap.log | `2333a3a9e7fbe36bc6f2e493d26cb151ba2f7e0d9375d37e0f2fbbaad61385fd` |
| p5-619-pack.log | `f761dd24835941e99b5693ddfab564b31886f03938cde34c0ce1e180f79b638e` |
| p5-619-win1.log | `1ca474b0da0d9bbacf6b064afcdb4ec6edad40d6239746cdcbf3e76dbdb638b5` |
| p5-619-cache.log | `92b747aa390ac50ef7366d3474950b0a710d474349eab115afdcd9ffd3e1183a` |
| p5-619-clean.log | `f0d4117b55057f026f3fff100ebb7d7229169b95d3d15f5d48a41ab048c47e7c` |

<a id="deployment-mount-527"></a>
### 第 527 轮 Ubuntu 独立 Docker 引擎的部署秘密挂载清理

使用 0.3.0-dev.stateless620 linux-x64 完整包。挂载清理和应用部署执行服务编入 Core，需要核对该版本的 Core 和 Helper。沿用 Ubuntu 上的 `systemd-nspawn` 私有系统和 `run-container-interruption-linux.sh --private-deployment-secrets`。不连接宿主 Docker 套接字。本轮只计隔离系统里的实际进程、文件和容器，未对宿主执行平台卸载。

- 新建普通应用，生成三个秘密版本。恢复前后核对真实运行容器、文件身份及只读挂载。旧控制端不能导出、恢复或停止，新控制端核对三个版本。回滚至第一版，容器更换，前一修订的挂载已释放，沿用原命名卷。
- 在当前修订的挂载目录加入陌生文件，通过部署删除接口提交请求，确认操作以资源冲突结束，容器 PID、启动时间、秘密文件及陌生文件均未改变。移走测试文件后重新申请删除，核对挂载目录和容器均已消失，命名卷仍在，应用查询返回 404。同键重放返回同一操作号。
- 首次运行在证书预检的旧断言处停止。迁移 42 登记证书目录，迁移 43 已新增 Compose 目录表。修订夹具后重新核对两次迁移、证书登记、目录移动和链接阻断。两次均清理临时环境，宿主 Nginx、Squid、Docker 的主进程号及 smbd 的进程号记录未变。
- 本机 Windows `--catalog-update-only` 另验陌生文件、子目录、独占文件锁和内容变化，保留其他修订和加密版本，按原修订重新生成挂载输入。仓库副本只含测试结论，真实标识已省略。

仍待实测模板应用的保留式卸载与候选容器清理失败分支。普通应用删除不会授权第 6 阶段销毁部署实例目录。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-620-private-pass.log | `561b8121a0312177d9bfa356a832d577bbaf4c39c2b5e72674c91da1587da0c2` | [原始输出](evidence/p5-620-private-pass.txt) |
| p5-620-catalog-pass.log | `7df30950a4938a3be048cf06aa0dd2ab6b7cba976ffea32cfeb46d579d0c4db1` | [原始输出](evidence/p5-620-catalog-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-620-private1.log | `925a1cced2838bc9c948bb1ce0e90a53725d0f194d412894efa89654d0bfacc9` |
| p5-620-private2.log | `81d6423b2e0726783da2fb7d78f7cd0f31b46b446e47745876396bba080f7311` |
| p5-620-catalog2.log | `5a09be76cd21420072fa2a67573ca0b465ab2d672ac39fba0470c67a59acd9a0` |
| p5-620-pack.log | `25ad0d42c5baff84550ccc63307b536da9a93a5a81fd7e65da7e27dcec650ae4` |

<a id="deployment-template-528"></a>
### 第 528 轮 Ubuntu 独立 Docker 引擎的单服务模板保留卸载

沿用[第 527 轮的 620 linux-x64 整包及构建记录](#deployment-mount-527)。使用 `run-container-interruption-linux.sh --private-deployment-template`，在私有系统的 Core 副本中新增一个仅供验收的单服务模板，镜像固定为回环仓库中现场构建的 HTTP 工作负载摘要。未改动发行目录中的正式模板，未连接宿主引擎。

- 通过目录安装接口部署一个含秘密字段与命名卷的模板。首次运行误把管理会话按契约读回配置值判作失败。修正测试后分别核对授权会话的原值与版本、Docker 检查结果不含明文、只读挂载与文件权限。
- 分别加入陌生文件、等长改写秘密内容，两次卸载均以资源冲突结束。检查原容器 ID、PID、启动时间、文件身份和现场内容未变。恢复输入后正常卸载，容器和挂载修订目录消失，命名卷及标记内容保留。
- 强制终止并重启私有 Core，同键重放返回原操作号，实例仍为保留状态，未重建挂载。按原修订重装，新容器使用原秘密版本和原命名卷，卷内数据一致。测试文件已清理，宿主 Nginx、Squid、Docker 主进程号与 smbd 进程号记录未变。

本轮没有覆盖重装前挂载目录被占用、候选容器清理失败、多服务模板或整份实例独立销毁。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-621-private-pass.log | `fbb87b1fd57e5699c10fecd2707174b917170c914141c5005534633a6268b51e` | [原始输出](evidence/p5-621-private-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-621-private1.log | `7dbce9dc1b43c60ed2f83d32fc75b4896f1cbfddb2213664541d7d4069ad6b5e` |
| p5-621-private2.log | `ba21c7c02e0962a279ff97b7291a4a1ae771e140bbf73574c5979319cf8c4c0f` |

<a id="deployment-input-529"></a>
### 第 529 轮 重装前的挂载目录冲突与普通应用回归

生产改动见 `8ad12ca77`。挂载写入与容器切换在 Core 中执行，使用完整的 0.3.0-dev.stateless622 linux-x64 包，SHA-256 为 `2656ef45d25c301ef21d916c09948e909b8c808a18bbb784081a211eb29a4676`。在 Ubuntu 分别运行 `--private-deployment-template` 和 `--private-deployment-secrets`。两次均启动私有系统、Core、Helper 与实际 Docker 引擎，未连接宿主套接字。

- 单服务模板保留卸载并重启 Core 后，把原修订路径替换为指向命名卷的目录链接。重装以资源冲突结束，卷内没有新增秘密文件，链接仍在。移走链接，建立同名修订目录并放入同长度的异值文件。重装再次被拒绝，原文件内容、inode 和修改时间均未改变。两次均确认没有容器，修订仍为保留状态，卷内标记不变。移走冲突后重装成功，原秘密、修订与卷内数据均恢复。
- 普通应用复跑三版秘密、恢复、控制权交接、回滚、未知文件阻断和删除重放。宿主 Nginx、Squid、Docker 主进程号与 smbd 进程号记录未变。测试系统和临时上传已清理。
- Windows 本机 `--catalog-update-only` 验证完整输入复用不改写、空目录和异值文件拒绝、文件占用与重新生成。`--p5-uninstall-only` 输出 29 项通过。仓库副本仅保留测试结论，真实标识已省略。

本轮不覆盖 Windows Docker、系统安装器离线销毁部署实例、多服务模板、候选容器移除失败或写入中途物理断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-622-private-pass.log | `e58d27a382f8e27353788c8b0da2614aa5f05260286824aaeaa3702acdeb2678` | [原始输出](evidence/p5-622-private-pass.txt) |
| p5-622-catalog-pass.log | `6a9e29590038f8a2af3580af6c3b3e2f7a3c9fb46bf7e16128bafb38c5a06700` | [原始输出](evidence/p5-622-catalog-pass.txt) |
| p5-622-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-622-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-622-private1.log | `3023ded47d08013b6bc26b57c5666999f28da0eeff20e35ddd4194c5900b65cf` |
| p5-622-catalog2.log | `afd02e8905a84ea4f70635a0eed332742148c7bdaf7677c9090e08a29a0fa0da` |
| p5-622-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |
| p5-622-pack.log | `6304fbcffcff95d8fcc1a5125614f42bc75620dc330919af2caf7f6b2b2dad97` |

<a id="deployment-cancel-530"></a>
### 第 530 轮 取消模板重装时的候选清理与中断回执

修复及夹具见 `fe01a5c94`。执行与恢复逻辑由 Core 承载，使用 0.3.0-dev.stateless623 linux-x64 整包，SHA-256 为 `9f3c30acaf63a9f576a71b500479b582c49197adc2823f9985f2186980aed685`。沿用 Ubuntu 的 `--private-deployment-template`，在命名卷放入测试标记，使临时 HTTP 工作负载保持运行并等待就绪。在健康检查阶段通过应用部署接口取消。

- 第一次取消后核对终态为 `Cancelled`，候选容器和挂载目录均已移除，实例仍为保留状态，卷内标记完好。
- 第二次仅在独立系统内临时限制私有引擎套接字访问，使工作者无法完成候选清理。操作以 `Interrupted` 结束，恢复码为 `application-deployment.retained_outcome_unknown`。恢复原权限后核对候选仍运行，秘密文件的 inode、内容与卷内标记均未变。强制终止并重启私有 Core，重新读取原操作，核对中断状态与恢复码。新键重装返回 409 和资源冲突，容器与文件均保留。
- 未改动宿主套接字。临时系统和上传已清理。宿主 Nginx、Squid、Docker 主进程号与 smbd 进程号记录未变。Windows 本机部署目录专项与 29 项 P5 检查通过。

本轮实测保留模板重装。尚未验证普通部署、回滚在相同取消故障下的重启核对，未验证多服务模板、物理断电或人工解除待核对状态。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-623-private-pass.log | `b8fd90be7fdfc30678e0836cbb82b8d06d87548a1433cdf420dc13dfc9313f8e` | [原始输出](evidence/p5-623-private-pass.txt) |
| p5-623-catalog-pass.log | `6a9e29590038f8a2af3580af6c3b3e2f7a3c9fb46bf7e16128bafb38c5a06700` | [原始输出](evidence/p5-623-catalog-pass.txt) |
| p5-623-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-623-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-623-private1.log | `2555cda9bb92ac131dfbcaf10a32c0c9ef46989cbd4e37ed46eea1d6bbe10105` |
| p5-623-catalog1.log | `66c18827cf263c24e13384205558d99fa71f991db57c74fb61e6640a4c23cb09` |
| p5-623-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |
| p5-623-pack.log | `e010cce412c1938ba8868279d5ad7b9b04cc32e1450e8da8bbf0c70de11ee098` |

<a id="deployment-restart-531"></a>
### 第 531 轮 普通部署与回滚取消后的原容器恢复

生产修改与夹具见 `237eb6347`。恢复路径在 Core，使用 0.3.0-dev.stateless624 linux-x64 整包，SHA-256 为 `4aecae4977db4a4977f0cb4f12b7b290d97c4720192833b959bceb998d9f815e`。沿用 Ubuntu 私有系统与独立 Docker 引擎，在 `--private-deployment-template` 中复跑第 530 轮后，新建独立的普通 HTTP 镜像应用并部署两次。

- 普通部署和回滚分别在健康检查阶段取消。临时限制私有套接字访问时，两次都保留候选和秘密输入，恢复码为 `application-deployment.candidate_unverified`，新回滚返回 409。普通部署在重启 Core 后移除自己的候选与挂载，核对原容器完整 ID、运行状态、原修订、秘密文件 inode 与内容。
- 回滚取消后先停止测试候选，独占测试端口，再重启 Core。候选挂载消失，原容器未运行，恢复码仍为待核对，新回滚仍返回 409。释放端口并再重启 Core，原容器按原 ID 运行，原秘密与文件身份不变。两次中断记录均保留 `Interrupted`，确认恢复后恢复码为 `application-deployment.previous_instance_restored`。
- 初次测试在夹具绑定端口时发生系统错误。夹具改为允许前一次连接的 TIME_WAIT，并对地址占用做有时限的重试，不与活动监听器共享端口。完整复验通过。两次均清理测试文件，宿主 Nginx、Squid、Docker 主进程号与 smbd 进程号记录未变。Windows 本机部署目录专项及 29 项 P5 检查通过。

本轮验证单容器的运行与绑定，未把 Docker 运行状态当作业务健康检查结果。未涉及多服务模板、离线销毁整份部署实例和真实断电。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-624-private-pass.log | `9e686998071e9c3bc9605fa4bf7f522b8df8a6ad74a65ff2f6e00e57df535847` | [原始输出](evidence/p5-624-private-pass.txt) |
| p5-624-catalog-pass.log | `6a9e29590038f8a2af3580af6c3b3e2f7a3c9fb46bf7e16128bafb38c5a06700` | [原始输出](evidence/p5-624-catalog-pass.txt) |
| p5-624-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-624-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-624-private1.log | `5194450e1157c796126432d3c860563ef9246e637a081e4efd4959645cb7bea5` |
| p5-624-private2.log | `62926abe7adb233a72f97b5f1678252ce2b5d73cb442dd00a19dd881f2c789df` |
| p5-624-catalog1.log | `786db8887bf7dc6b5308ed84b8833aba8676e9cfc0ccc35fd7dd5508571b36ef` |
| p5-624-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |
| p5-624-pack.log | `2c67734845fd5b2c5c4d6e661dd1384b0e9fb66f79298f6042cebdbf7fbc2b14` |

<a id="deployment-removal-532"></a>
### 第 532 轮 在线独立销毁一个保留模板实例

生产代码见 `56823ed35`。API、共享协议、部署目录和秘密存储需要随 Core 更新，使用 0.3.0-dev.stateless625 linux-x64 完整包，SHA-256 为 `855687c6436fe79fd9106ba636c129a4c8dc9f5e4f19bb962bba9ef14f43351e`。Ubuntu 执行 `run-container-interruption-linux.sh --private-deployment-removal`，使用第 528 轮的私有系统、临时单服务模板与独立 Docker 引擎。

- 保留卸载一个实例，再安装同模板第二个实例。后者运行期间不能发起销毁评审。修改目标名称或计数返回 409。交接后，旧控制会话提交返回 403，新控制会话使用旧评审返回 409。重新评审，额外创建一个名称无关但带目标 ID 标签的停止容器，销毁被拒，原修订仍在。
- 移除测试容器后提交原计划，同计划重放得到同一回执。重启 Core 后再次按实例和计划号查询回执，原实例查询返回 404，原安装键重放返回 409。检查部署目录、修订、定义回执和秘密台账，目标记录均已移除。核对保留卷与标记仍在，第二个容器的 PID 和秘密值均不变。宿主服务主进程号记录不变，测试文件已清理。
- 本机 Windows 部署目录专项另测评审字段变化、提交时管理权丢失、残留挂载、秘密轮换、回执工作区隔离和已移除 ID 拒绝复用。P5 卸载专项 29 项通过。

本轮仅计在线第 6 阶段的实例记录与密钥销毁。未执行平台卸载，未删除 Docker 卷、镜像或备份。未验证多服务模板、桌面和 Android 界面、跨主机或离线授权。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-625-private-pass.log | `241d28ac1421509edc3fd3cf649c2d3170879548ae75a353a2a00bc68555c237` | [原始输出](evidence/p5-625-private-pass.txt) |
| p5-625-catalog-pass.log | `273b9b9f6ad534cd75d9873dd5788ab8406f5cfd35e0d2bab350a4eb7a5be074` | [原始输出](evidence/p5-625-catalog-pass.txt) |
| p5-625-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-625-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-625-private1.log | `6ac40c6431248f4c1878dafd7aff21a4ba0b2a77ac70e06eaf2035f355ffedb5` |
| p5-625-catalog3.log | `9f7bbc49857ad57d007390f716120f1fca02a2c87a10ee19a896545fdda7041e` |
| p5-625-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |
| p5-625-pack.log | `6b3772dc197b1e4388b7dc163ae98ec3f44d6f251ac62ac840fdc9cc5ef32306` |

<a id="deployment-desktop-533"></a>
### 第 533 轮 保留实例桌面销毁与响应保护

桌面接入见 `269843c07`。本机运行窗口预览测试的 `--deployments-only` 与 `--network-inspector-only`。分别在中文、英文、日文工作区检查取消、控制权变化、选中项变化、错误修订、响应丢失、异目标回执及后续原计划回执。错误回执保留查询入口，后续查询不重复提交销毁。SDK 仅有读取权限或处于观察者状态时拦截三项请求。诊断记录测试覆盖三个独立销毁路由和原有受保护路由。仓库仅保留相关输出。

为复核 Core 新增的响应头，使用 0.3.0-dev.stateless627 linux-x64 完整包，SHA-256 为 `57584b8317127fd9f57d1bd31065cdcb52e3647fc60c120e63f66af47a9acb56`。Ubuntu 私有系统重新运行第 532 轮，并对评审、销毁、原计划重放和重启查询的成功响应要求 `Cache-Control: no-store` 和 `Referrer-Policy: no-referrer`。全部通过。

桌面使用测试传输，Ubuntu 使用真实 Core 与私有 Docker 引擎。两项分开计入，不作为桌面直连 Ubuntu 的端到端证明。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-627-private-pass.log | `241d28ac1421509edc3fd3cf649c2d3170879548ae75a353a2a00bc68555c237` | [原始输出](evidence/p5-627-private-pass.txt) |
| p5-626-desktop-pass.log | `270734b8e23716555ff8752c6354a30f3468c2be68b4b3b2fcaa23d57fb4a0de` | [原始输出](evidence/p5-626-desktop-pass.txt) |
| p5-626-inspector-pass.log | `ed0a573036ce99656e26535bfd0767c9fe928740ae69ad73550e0bbd19dc9664` | [原始输出](evidence/p5-626-inspector-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-627-private1.log | `d167fb78111f7d4d819ce5334b17f26288188b3dc28074f25fd9b6fa01ead14c` |
| p5-626-desktop2.log | `b346ea9db1e5595a515ad4d076f3b5d609425f1b5e202a9955bc991c85b39e7c` |
| p5-626-inspector.log | `7cafb8d06372cf00164c198c8eec872c60ff0c2cd2efecaf21581aa13edf4eb7` |
| p5-627-pack.log | `0599a089c85e743a020d48df2660a523ac2e495a13406dc5ef06b7d48683b2c4` |

<a id="deployment-android-534"></a>
### 第 534 轮 Android 保留实例销毁确认与回执恢复

[Android 应用部署](../../Client/RelaxKonOS.Client.Android/docs/features/ApplicationDeployments.md)与测试见 `ad2747431`。离线构建隔离应用与测试 APK。四组 JVM 测试共 45 项通过，涵盖本机 HTTP 响应保护和请求字段、浏览器选中项与前台检查、错误回执、控制请求存储及仓库回归。仓库副本从 JUnit XML、仪器测试记录与清理结果汇总，不包含审批证明。

在只读 Medium_Phone 模拟器中运行一项 Compose 仪器测试。确认界面显示目标，语义树中没有证明。Activity 转入后台并恢复时旧确认消失，写入次数为零。再次评审和确认后，模拟提交响应丢失，核对一次写入、一次原计划查询以及待查状态清除。已卸载两个专用包并关闭模拟器。

本轮仪器测试使用测试网关。第 533 轮的真实 Ubuntu 服务端验证另计，未验证 Android 直连该服务、实体设备或卸载授权交接。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-628-android-pass.log | `3e15be317e16a03b100deae19d6f6d438092c38a920ec45bd3e9db8c41a1bcec` | [原始输出](evidence/p5-628-android-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-628-android1.log | `c05b6565ca2f17fe2384f2093fe6e870041193274c2d1213e56911d8ced654ab` |
| p5-628-android2.log | `95f659082931dbc1e8e640c4027fc26bc3e12caf2327165abad30c30be12901b` |
| p5-628-instrument1.log | `4f845e3e2792438f7fdcbaedfee10e6fdd2b85cd52b13d136e0053afb7566489` |
| p5-628-clean.log | `3e54e7b44e395cc6100c9553272abee979e2aa2c35b36f5a7c5281207c006932` |

<a id="deployment-uninstall-535"></a>
### 第 535 轮 系统版保留实例授权与停服后销毁

代码见 `01a1d9ce9` 和 `27036a09c`。变更跨 Core、协议、发布恢复和安装脚本，构建 0.3.0-dev.stateless629 linux-x64 完整 Server 包，SHA-256 为 `596c0882af46fa1f061977584698e641ab14ad6c0f0064d1ada8ccaea952757b`。Ubuntu 运行 `run-container-interruption-linux.sh --private-deployment-handoff`，使用私有 systemd、真实 Core、Helper、Docker 引擎和临时模板。部署目录通过版本目录下的 data 链接接入，秘密台账使用默认位置。

- 交接与立即销毁的评审互用均返回 409。签发后撤销、合并清空平台、强杀 Core 后重启，原授权均未通过离线检查。再次授权并正常停服。添加名称无关但带实例标签的停止容器、在操作台账末尾追加空格分别阻止执行，恢复后检查通过。
- 调用发布包的 `coordinate-system-uninstall`，测试驱动回应冻结、版本和独立性检查。第 6 阶段只完成选中的实例。驱动刻意拒绝后续程序移除，整机结果为失败，失败对象仅为程序文件。原授权不能重放。重启后核对实例回执、原安装键失效、实例和秘密台账、保留卷标记，第二个容器 PID 和秘密不变。宿主 Nginx、Squid、Docker 主进程未变。
- Windows 本机部署专项覆盖目录决策写入后中断、错误密钥拒绝、正确密钥恢复、控制权丢失及授权顺序。P5 卸载专项 29 项通过。Windows 脚本另验系统版限定、参数排序、上限和回执，未安装服务。

本轮计入私有系统中的离线执行器和授权验证。未通过整机安装器执行卸载重装，未验收 Windows 系统版实装、外置秘密、桌面和 Android 交接、多服务模板或独立卷销毁。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-629-private-pass.log | `a1af1f8e3b46ba11aa8d4c813e8dcae5c58b0de4fff35db9313e1983494c7264` | [原始输出](evidence/p5-629-private-pass.txt) |
| p5-629-catalog-pass.log | `ffc2906387c378501226c6753d647e91bb923c75170b0b84f8c2043e2c28bba5` | [原始输出](evidence/p5-629-catalog-pass.txt) |
| p5-629-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-629-server-pass.txt) |
| p5-629-win-pass.log | `9b371a9ef91c57aef3facbd29c80664cd42f71079e351ca1cb74a0b146b36c00` | [原始输出](evidence/p5-629-win-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-629-private1.log | `a291f1d0ed8fad72acf461f8894e21d27be9af8f6daf38ef377136243a027478` |
| p5-629-pack.log | `5b44d38672f92739af09026cdd37c4bd3ed49d279f152a1783f23eb47a314452` |
| p5-629-catalog4.log | `afa4ca5ae4f9af87d68e85023d1a8946132077251dd30b3d9cdad5607151c285` |
| p5-629-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |
| p5-629-win.log | `9b371a9ef91c57aef3facbd29c80664cd42f71079e351ca1cb74a0b146b36c00` |

<a id="deployment-linux-536"></a>
### 第 536 轮 LinuxSystem 保留实例整机卸载和重装

使用第 535 轮同一份 629 完整 Server 包，Ubuntu 运行 `linux_system_guardian_boot.sh --deployment-uninstall`。私有 systemd-nspawn 内运行系统版安装器、Core、Helper、Guardian 和独立 Docker，私有 PAM 账户通过真实 HTTP 接口办理授权。宿主 Docker 套接字未挂入。

- 首轮嵌套容器启动失败，未进入卸载。将隔离环境的网络与设备过滤能力对齐已验证的私有引擎用例后，用原包重跑。临时模板目录只读挂入测试服务的挂载命名空间。经部署、保留式卸载，撤下挂载并重启已安装服务，此后使用安装包原始目录办理交接。
- 同时指定清空数据、重复传入实例授权均在停服前被拒绝。单独传入授权，核对整机计划六个步骤的顺序、状态和目标。确认程序目录移除，平台数据仍在，实例、修订、定义快照和密文版本均已清理，操作台账仍在。
- 用同一完整包重装，核对原安装身份、实例查询 404、按实例和计划号查询回执成功、唯一命名卷及标记字节保持原样。重放旧授权被拒，重装后的 Server 主进程不变。试验目录和上传包清理完毕，宿主服务进程号不变。

本轮只计 LinuxSystem 默认目录、单服务模板、HTTP 授权和正式脚本卸载重装。未覆盖双端授权界面、WindowsSystem、独立卷销毁或重启物理主机。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-630-linux-pass.log | `36134bd0a4666026539a8708f89d7881060bb4c0d1c067b9540c9e090443696e` | [原始输出](evidence/p5-630-linux-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-630-linux1.log | `a2e12fc36cf0a2e615511bff8d5d04602a6ac7da9564d1b4274a22d231b9b304` |
| p5-630-linux2.log | `4240f3e1007320a0c579e6f6f296f9581edf57edffb66441ab5d2001f98f2c85` |

<a id="deployment-desktop-537"></a>
### 第 537 轮 桌面授权 LinuxSystem 卸载保留实例

桌面代码见 `aaeb45894`。沿用第 536 轮的 629 发布包和隔离系统，运行 `linux_system_guardian_boot.sh --deployment-desktop` 与 `linux_uninstall_clients.py`。Windows 桌面预览测试进程通过临时 SSH 回环通道连接实际安装的 Core。使用桌面权限层、远程客户端、部署工作区命令和真实 Avalonia 授权控件，确认操作由测试驱动完成。

- 登录并读到指定保留实例。首次关闭授权窗口，重复撤销返回 404。第二次授权核对不同的授权码，检查控件初始隐藏，勾选后只从界面控件读取授权码。保持窗口至正式整机卸载完成。Core 已停时，窗口关闭后提示无法核实撤销结果。核对卸载步骤、原身份重装、实例回执、保留卷及拒绝重放。通道、临时文件和上传目录已清理，宿主服务进程号不变。
- 桌面本机首轮 MSBuild 子进程提前退出，重试遇到预编译 XAML 缺失。单独重建部署应用后，部署工作区和网络诊断专项通过。三种语言核对取消、选择和控制权变化、错误修订、错配授权、响应丢失、关闭撤销及待确认的立即销毁禁止再次授权。诊断测试覆盖评审、签发和撤销路径。

本轮仅计桌面工作区向 LinuxSystem 交接。未覆盖物理设备人工点击、Android、WindowsSystem 卸载、跨主机恢复或卷销毁。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-631-desktop-pass.log | `083c2736d2908daa628afb95d95f396d8a8798301bc53de9d894524486829987` | [原始输出](evidence/p5-631-desktop-pass.txt) |
| p5-631-inspector-pass.log | `76c8c810451d611208e43f3f9b2c3f4c8c065b4fc3e2597612bf96d436ca3538` | [原始输出](evidence/p5-631-inspector-pass.txt) |
| p5-631-handoff-pass.log | `9db515b62ad081de5620acdd2ae66db2e8a9a9d2e28c7955d8d8ab344362fe5a` | [原始输出](evidence/p5-631-handoff-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-631-desktop3.log | `c24054757daaf70c7155a8468949b3733f46eefa88e2239e77a17df5dcf32438` |
| p5-631-inspector.log | `1ffb95725bcf4367acfb227c48e8eba8d32c49b26571c4263e17952892549661` |
| p5-631-linux1.log | `1137b114011c4ad75db2d5fa511e637a468e808fbc5036a06d7c8bfd5461cbd4` |
| p5-631-app.log | `a615a6453eaab40327f817833982d4c52a3908bdbce6daf771d64683bf7f49ad` |

<a id="deployment-android-538"></a>
### 第 538 轮 Android 模拟器授权 LinuxSystem 卸载保留实例

Android 代码见 `69a8e3269`，功能说明由 [Android 应用部署](../../Client/RelaxKonOS.Client.Android/docs/features/ApplicationDeployments.md) 维护。沿用第 536 轮的 629 包和私有系统，运行 `linux_system_guardian_boot.sh --deployment-android`。只读 Medium_Phone 模拟器使用隔离包，通过 SSH 临时回环通道连接真实 Core。

- 仪器测试使用 Android 登录会话、部署仓储、浏览器和生产授权对话框。首次签发后让 Activity 进入后台再返回，核对撤销结果和授权清除。第二次核对计划和授权均已变化，点击显示，通过测试专用本地套接字将对应的计划与授权交给隔离系统。正式脚本通过六步卸载，关闭窗口后确认撤销结果未知。重装核对身份、回执和卷内容，原授权重放被拒绝。
- 部署浏览器、控制请求、控制日志和 HTTP 四组单元测试共 46 项通过。原有立即销毁的暂停和回执恢复仪器用例也通过。试验结束已移除测试包、关闭只读模拟器并清理临时通道和上传文件，宿主进程号不变。

本轮只计模拟器授权对话框与 LinuxSystem，未覆盖实体手机、从桌面图标进入的完整导航、WindowsSystem 卸载或独立卷销毁。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-632-android-pass.log | `0504a32d106267bcee6b58c687a24691c5636a039537888d94be308bd02be828` | [原始输出](evidence/p5-632-android-pass.txt) |
| p5-632-handoff-pass.log | `dea67558e8d51f186475b70d3cc057a89b9d53d0c46bf51914c62d422cea5d26` | [原始输出](evidence/p5-632-handoff-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-632-android1.log | `d9f3fbf71cc10ffe71c0a4864d0e8713bcfc000715c0fa0224588ebc80a8f84f` |
| p5-632-instrument1.log | `d2a4c8696696f1a1f3dc2c6693d66740233c4c0377b5d8b37c5ff8f022bde58c` |
| p5-632-linux1.log | `1682a02ed36b7bdf2639fac25a59e6ae9996edb17e6038acec72b85d1bc86b61` |
| p5-632-clean.log | `3e54e7b44e395cc6100c9553272abee979e2aa2c35b36f5a7c5281207c006932` |

<a id="deployment-volume-539"></a>
### 第 539 轮 已销毁实例的单卷评审、删除与同名替换

代码见 `93e1dffd9` 和 `923f67bd9`。部署目录、引擎连接、协议和 Core 路由同时变更，构建 0.3.0-dev.stateless633 linux-x64 完整 Server 包，SHA-256 为 `4bbaa2cbf09193ca376b4bc1e6e138480d55d9bdb209edcd094b0788e8e5b99c`。Ubuntu 私有 systemd-nspawn 内使用独立 Docker 引擎执行 `run-container-interruption-linux.sh --private-deployment-removal`，本轮不计为系统安装器验收。

- 保留式卸载单服务模板，在实例未销毁时列表为空且评审返回 409。在线销毁实例、重启后查询保留卷。转移控制权、改确认卷名、改实例计划号、停止容器使用该卷或直接绑定挂载目录，均未获准删除。标记和回执状态不变。
- 删除一卷，核对目录消失、同一计划重复请求返回原回执。按原标签重建同名卷再重放请求，重启后回执可查、新卷标记仍在，相邻实例的 PID 和秘密未变。第二次完整运行还对相邻测试实例单独卸载并销毁定义，在卷评审后首次提交前用同名、同标签、不同创建时间的卷替换。旧评审提交和重新评审均返回 409，查询未执行计划为 404，两个替代卷的标记均完好。宿主 Nginx、Squid、Docker 主进程未变。
- Windows 本机目录专项验证卷证据、跨工作区隔离、重开台账后结果未知禁止重试、明确拒绝后旧评审失效、成功终态。第一次新增回执测试写到共享目录触发后续安装测试的过期写入保护，改为在独立副本模拟重启后全组通过。P5 卸载专项 29 项通过。未注入 Docker 实际响应丢失，未验证最终检查和删除之间的外部并发替换。桌面、Android 和 Windows 引擎另验。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-633-private-pass.log | `5f8be978780bfd36adc5852467e321ac05b6e3e496ea3e7bc89b5265db30758a` | [原始输出](evidence/p5-633-private-pass.txt) |
| p5-633-catalog-pass.log | `350d29c5e69d38f7024a42deb344790998b125e949ce42b1de2bb18157e1349f` | [原始输出](evidence/p5-633-catalog-pass.txt) |
| p5-633-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-633-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-633-private1.log | `448a9ef3cd5ba7bfa244558c5242131e04d52f1ceb4f6b4fea06dd39face61f2` |
| p5-633-private2.log | `7433b934d2f49a64477b373a237c831d8fac002d186730f0ce3a5a67eabe7c4f` |
| p5-633-pack.log | `9f374e52f99b9e4db4f03fd558bf65ef3c0388f029198da83335bc066f349b7d` |
| p5-633-catalog4.log | `fcd1d7d0ed6d202728b2c16c8e3880b3cd226661164a28d40d3bf26005f59c89` |
| p5-633-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |

<a id="deployment-volume-desktop-540"></a>
### 第 540 轮 LinuxSystem 整机重装后从桌面独立销毁保留卷

桌面实现见 `282c79fab`。使用第 539 轮的 633 发布包，执行 `linux_system_guardian_boot.sh --deployment-volume-desktop`。Ubuntu 私有 systemd 和独立 Docker 引擎运行正式安装器、Core 和 Helper。Windows 桌面预览进程通过临时 SSH 回环通道连接重装后的真实服务。使用桌面权限层、远程客户端、部署工作区和 Avalonia 卷选择控件，确认回调由测试程序驱动。

- 创建并卸载单服务模板。由服务端接口签发实例授权，整机卸载第 6 阶段清除定义和秘密版本。重装后核对安装身份、实例回执、卷标记和原授权失效。
- 桌面工作区没有可选应用，独立清单仍显示原卷名和实例 ID。第一次选择卷并取消，服务器没有删除记录。第二次确认后查询成功回执，Docker 列表为空且原挂载目录已消失。再次重启 Core，从独立会话复核卷回执、实例计划号与列表一致。宿主 Nginx、Squid 和 Docker 的主进程号保持不变。
- 三语言桌面工作区专项验证取消、失去控制、评审错配、响应丢失只查询一次、结果未知或错配不得报成功，以及已删除或待核实的条目不可再确认。网络诊断初次使用旧测试程序集，重新编译后覆盖含四条新路径在内的 18 项请求和响应排除检查。

仅计 LinuxSystem 和桌面自动化。未覆盖人工操作、Windows 引擎、Android 卷管理、断电或多服务模板。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-634-desktop-pass.log | `8a5425ec145c0156c342de8e79ea2a18718f816970549e5e098afbd465f8278d` | [原始输出](evidence/p5-634-desktop-pass.txt) |
| p5-634-inspector-pass.log | `9830e78e4d0bea407c8300ec26792c1339093f586153601f3598417fdd4b1a40` | [原始输出](evidence/p5-634-inspector-pass.txt) |
| p5-634-handoff-pass.log | `253e595ee1047aeaf61602aef79b4e623ddb8d633a2508bcff27626227e1034b` | [原始输出](evidence/p5-634-handoff-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-634-desktop2.log | `93b1b1235a019cb17d4da23877e8ed405cf1fb284a0dabdc780681855ed6b2c3` |
| p5-634-inspector2.log | `dc41cc344c7a215cbc72875787c68fe77940f927e949306ae9f09e2deba7cce8` |
| p5-634-rebuild1.log | `84aabed621e5a36e75f99db04d0084646005b59140492c7fa1c25e4cdd36161a` |
| p5-634-linux1.log | `85753b0d1be276573ca2c7e1aa6f2addb63cd632540e526336ca057fd5da6a27` |

<a id="deployment-volume-android-541"></a>
### 第 541 轮 LinuxSystem 整机重装后从 Android 模拟器独立销毁保留卷

代码见 `1ef7fe072`，功能范围见 [Android 应用部署文档](../../Client/RelaxKonOS.Client.Android/docs/features/ApplicationDeployments.md)。使用第 539 轮的 633 发布包，重新执行 `linux_system_guardian_boot.sh --deployment-volume-android`。Ubuntu 私有系统中由实际安装器完成单服务模板实例的系统版授权卸载和原身份重装。Windows 宿主启动只读 Medium_Phone 模拟器，通过 SSH 临时通道连接隔离 Core。

- 重装后核对实例已删除、原卷与回执保留、原授权失效。模拟器登录后在实例列表为空时打开生产卷管理控件，核对原实例和完整卷名。首次进入确认界面后将 Activity 切到后台再恢复，确认按钮消失。重新打开列表并评审，确认删除，检查成功提示、重开列表的终态回执及删除入口消失。
- 服务器核对目录和 Docker 卷已消失，重启 Core 后从另一会话查询对应计划，实例计划和卷回执与清单一致。宿主 Nginx、Squid 和 Docker 主进程未变。移除临时上传、通道和隔离测试包，关闭模拟器。
- Android 部署和 HTTP 专项共 47 项，另运行一次实例评审暂停与响应丢失的模拟器回归。单卷通信测试覆盖缓存保护、实例计划错配、确认请求、回执错配和三种执行结果。未在真实 Docker 删除时注入传输中断。

本轮仅计 LinuxSystem 与 Android 模拟器联调。未验证实体移动设备、Windows 引擎、跨主机卷迁移或多服务模板。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-635-android-pass.log | `679c5732a0f6e6f6e41ed427cc53871b9acfc5d7ce94ac1515e1ff2d5ea7f641` | [原始输出](evidence/p5-635-android-pass.txt) |
| p5-635-handoff-pass.log | `4bdd2417fc02ce1418d25868d1a7e54256695ecbad4fadef7820e797c47b19cb` | [原始输出](evidence/p5-635-handoff-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-635-android1.log | `038ea1c1cd8f9f937e59412398c78c20b69495400f63e13f4b1a554f480ae4da` |
| p5-635-instrument1.log | `b8d91613ed8737e5b3232e115f49a39c4aeb7d597dbf1856c782105be1b2664a` |
| p5-635-linux1.log | `c494162a6ba5dc2ecae7718e67f30047e2fcd97e75770a2225c4792b6eb06269` |
| p5-635-clean.log | `3e54e7b44e395cc6100c9553272abee979e2aa2c35b36f5a7c5281207c006932` |

<a id="deployment-windows-542"></a>
### 第 542 轮 WindowsSystem 已保留单服务模板的授权、整机卸载和回执恢复

代码见 `fed0d9d11` 和 `eeae02810`。Windows 11 Home 隔离虚拟机，使用完整 win-x64 系统版 `0.3.0-dev.stateless636`，SHA-256 为 `ad1eac1b2caf19698d7c6542aeddfc6fb1f5288462feb12e64a0d51f249cc47a`。验证包含系统服务安装、停服、第 6 阶段、卸载程序和同身份重装，需整机安装。

- 目录模板新安装受 Linux x64 限制。使用服务器测试项目的 `--export-retained-deployment <全新文件路径>`，在生产保留逻辑完成后导出合成的目录、操作和秘密台账，未携带原保护密钥或挂载明文。测试 ZIP 的 SHA-256 为 `31a3ada01aa99286f9840cf255c728808a7fe82b4e0a0ccb5d7cf22add5719bd`。将其放在验收脚本同目录，命名为 `retained-deployment.zip`。首次本地 SSH 包装命令解析失败，未启动安装，修正后完整运行。
- [WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 使用 `-Mode windowsSystem -ExerciseDeploymentUninstallOnly -ConfirmMachineChanges`。虚拟机未提供 Docker CLI，使用仅对测试服务生效的只读 CLI 及本机管道夹具，模拟 Linux 引擎清单和引擎 ID 变化。真实安装的 Core 通过认证接口评审、签发、撤销并重新授权。交接评审不能用于立即销毁。撤销后、合并清空平台、合并恢复计划或更换引擎均在停服前被拦截，服务进程号不变。
- 正式卸载器的第 6 阶段只移除目标实例、一个修订和一份测试密文。相邻实例及其两份修订仍在，核对相邻密文和操作历史文件摘要。恢复原安装身份后通过新登录查询原实例回执。拒绝重放和直接清空。停服卸载后将合成的剩余目录移交至测试工作目录，再安装、清空并核对移交的操作历史。临时账户、配置文件、程序、数据和本轮临时目录已清理。
- 本轮仅计 WindowsSystem 保留记录的实际授权与安装器交接。未在 Windows 安装运行目录模板，未验证原密文解密、真实 Windows Docker 或卷删除。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-636-win2-pass.log | `a8b491090987fd38883710553f492f795b2915ce8bc0bf9a30e16aa4859a5d9c` | [原始输出](evidence/p5-636-win2-pass.txt) |
| p5-636-catalog1-pass.log | `598dccb3a8fef9cfc57276baed4f80cf9db09750652da0c098881c8f629101ea` | [原始输出](evidence/p5-636-catalog1-pass.txt) |
| p5-636-selection-pass.log | `9b371a9ef91c57aef3facbd29c80664cd42f71079e351ca1cb74a0b146b36c00` | [原始输出](evidence/p5-636-selection-pass.txt) |
| p5-636-clean-pass.log | `2c65624c01ced3a7110eaeb52f9304be6400939f330f845ad85c4eae009673ae` | [原始输出](evidence/p5-636-clean-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-636-win2.log | `54aad4f6f974fdd5c3ef6a3502aba73b0d66bd58913e8e180a30f5f223883927` |
| p5-636-pack.log | `bcb75a2fee6374021e5f390f88047e4d29506d5d1768d8fb387c5d432e42df74` |
| p5-636-catalog1.log | `1ed08af4c8b436c1d2b2521f973215dd110e293491049d8ae7f2b90b384b9b3d` |
| p5-636-selection.log | `9b371a9ef91c57aef3facbd29c80664cd42f71079e351ca1cb74a0b146b36c00` |
| p5-636-clean.log | `2c65624c01ced3a7110eaeb52f9304be6400939f330f845ad85c4eae009673ae` |

<a id="deployment-compose-543"></a>
### 第 543 轮 双服务模板首次安装与 Core 重启

使用第 539 轮 633 完整包，Ubuntu 私有 systemd-nspawn 系统中运行独立 Docker 29.8.2 和 Compose 5.6.0。执行 `run-container-interruption-linux.sh <解压包> <nspawn> --private-deployment-compose`，只在临时系统启用受管 Compose 预览。测试目录发布包含 Web 和数据库两个服务，共用按摘要固定的临时 Python 镜像。Web 通过服务名连接私网内的 SQLite 测试进程，两个进程用同一秘密的不同环境变量名校验请求。

- 前几次运行先后暴露临时 Compose 目录、测试镜像依赖和私有系统 DNS 缺项。第 7 次 Docker 已报告成功，Web 无法解析数据库服务名，应用操作保持待核验。补全私有系统内 iptables 的符号链接后通过。
- 最终运行从目录安装，核对数据库没有发布端口，Web 回环入口写入并读回随机标记，秘密账本不含该明文。重启 Core 后核对原修订、两个运行容器的完整 ID、卷名和业务标记。宿主服务状态见输出。
- 只覆盖 Linux x64 隔离引擎上的预览安装和 Core 重启。未运行多服务卸载、重装、卷销毁或系统安装器。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-637-private-pass.log | `d62d8958bdcbe5843062d5a10bdd1d6f6d838381d5968ef849c5ae6d0710049a` | [原始输出](evidence/p5-637-private-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-637-private7.log | `e51360681f48ba3dd6d99bf07a437c1daab79959685b70dd4734f48b9840d117` |
| p5-637-private8.log | `927da17466fbc1b3281760962e3984e13935a972f256498230bc9ee693193c74` |
| p5-637-private9.log | `ae0d14902624e5479f86fb016a576ce5549ac25c953cdf51212e268b1bb2b845` |

<a id="deployment-compose-544"></a>
### 第 544 轮 双服务原生身份绑定与健康同名数据库替换

生产代码见 `ceeebf8a3`。Core 的应用目录、启动核对和本地引擎清单读取器均有变更，重新构建完整 0.3.0-dev.stateless638 linux-x64 Server 包，SHA-256 为 `6396beb331a5d322525a84f788fad8f4e953920ddb7eedcda90d3affdbf779b1`。在第 543 轮的隔离模式中复用双服务模板，保持预览默认关闭，仅在私有系统显式开启。

- 安装、业务写入与 Core 重启通过。读取私有目录确认保存了加密绑定，公开实例响应不含该密文。停 Core，仅把原应用操作恢复到激活未结案状态，保留 Docker 回执和实际资源。启动后同一操作成功，原密文、完整容器 ID 和业务标记未变。
- 再次注入上述账本状态，只在私有引擎移除原数据库容器。使用相同名称、标签、镜像、私网别名、秘密和原卷创建新容器。启动 Core 前已通过 Web 读回原标记。启动后原操作中断并带有 `application-deployment.managed_compose_outcome_unknown`，原绑定未改，Web 仍可读回标记。这里模拟了结案窗口，未测随机断电。
- 本地专项还核对了卷创建时间变化、读写模式变化与密文损坏。P5 卸载专项 29 项通过。本轮只证实多服务激活与恢复，尚未验证多服务卸载重装、系统安装器和跨端操作。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-638-private-pass.log | `0581b9c9b04f53ee2a755a199c5291aa8182f6021dbc3e507db4f1d30e5bd545` | [原始输出](evidence/p5-638-private-pass.txt) |
| p5-638-catalog-pass.log | `94a3a7bbb4489b5d31f41fa2c1a3a7004145f10be473028e6560b622f8a94d56` | [原始输出](evidence/p5-638-catalog-pass.txt) |
| p5-638-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-638-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-638-private1.log | `395e506035088b345541ed072430335b15ca1bbd681dc7bb9dce3937cea03a19` |
| p5-638-pack.log | `481f07876d2d440209edad089a6b647b463b68c09d13c5e21794eaaf0ec4dd93` |
| p5-638-catalog2.log | `b742c2eb79855fb63d60fc3f0bd8afb21e40ac001127782a97f88c03f2db87d2` |
| p5-638-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |

<a id="deployment-compose-545"></a>
### 第 545 轮 双服务模板保留式卸载和原修订重装

代码见 `243ce9437`、`4f3d534cd`。应用和 Docker 两份账本、Core 目录恢复及引擎读写均有变更，构建完整 0.3.0-dev.stateless640 linux-x64 Server 包，SHA-256 为 `8d25c4974e0ed009f83977b325a011f57df8e657c7c326bfb8b5ba2f04b1237f`。使用第 543 轮的隔离方式和双服务测试模板。预览开关只在临时系统内开启。

- 创建已停止的第三方容器并只读挂载数据库卷，确认保留式卸载失败，两个原服务的 ID 不变且业务仍能读回标记。解除引用后调用正式实例删除接口，确认原容器和私网消失，数据库文件、命名卷、原修订、秘密账本和加密绑定保留。启动核对后重放相同请求返回原应用操作。
- 用已停止的容器直接绑定卷目录，重装被拒绝。解除引用后调用原修订重装接口，核对两个新容器、相同数据卷、同一修订和原业务标记，秘密账本字节未变。重启核对新绑定后重新验证同名数据库替换拦截。
- 各结案边界通过停 Core 后只改临时应用操作账本模拟。测试镜像在私网中运行 SQLite 测试进程和 Web 进程。此轮覆盖真实 Docker 与 Compose、Core API 和重启核对，未覆盖跨端 UI、随机断电、多服务实例独立销毁或整机卸载。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-640-private-pass.log | `8791b35d405dce48fdb75324fdd06936889a3bb7b18adacb1ca532970848bb2f` | [原始输出](evidence/p5-640-private-pass.txt) |
| p5-640-catalog-pass.log | `18f6f095a05f39691588aa70044633f65a6bbd52415cbc2f24722c67408c1670` | [原始输出](evidence/p5-640-catalog-pass.txt) |
| p5-640-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-640-server-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-640-private1.log | `ede45a353953c21c7e5fb5518d2409f20b677a15826583b92bda714b56780be4` |
| p5-640-catalog1.log | `ed4f001e954b41a6a017e73b1b423c47f50e829f89430986cb13a4e0f2a7cf57` |
| p5-640-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |
| p5-640-pack.log | `6c5309fe25d9d4dfb925f72f571cc699ccc0c5d0e3a901c105fae0224a20e15f` |
| p5-639-catalog3.log | `01b29bc9b991cebf5af59ec7c12e01867a7a2d475b52430bb0ed82ac7edd54cb` |

<a id="deployment-compose-546"></a>
### 第 546 轮 双服务实例在线销毁、单卷处置与停服交接

代码见 `0688c9900` 和 `a6f564827`。应用目录、Docker 原生清单、Core 和离线卸载检查均有变更，重新构建完整 0.3.0-dev.stateless642 linux-x64 Server 包，SHA-256 为 `68c674b44781a68fe01ca82c059ab3c438c1329de3c3e2b7cbc31e1570b761c2`。使用 Ubuntu 私有系统、独立 Docker 29.8.2 与 Compose 5.6.0 运行 `run-container-interruption-linux.sh <解压包> <nspawn> --private-deployment-compose-removal`。临时目录启用受管预览，两个实例分别拥有 Web 卷和数据库卷。

- 在线销毁前核对两个服务的卷计数，拒绝失效控制会话、篡改评审、停止容器占用、绑定目录占用和额外项目卷。销毁后重启核对原回执、修订与秘密版本消失、两个卷保留，邻居进程与业务标记不变。再单独处置数据库卷，复查残留项目网络及挂载阻断、原回执和同实例 Web 卷。
- 第二个实例由卸载协调器交接。停服后注入额外挂载、改名容器和账本漂移分别阻断。第 6 阶段按原授权提交一次，故意拒绝后续程序移除。重启核对原回执和两个可独立管理的卷，另一个实例保留的卷仍在。此轮未执行完整系统安装器。
- 目录专项、P5 卸载 29 项、桌面三种语言工作区和 Android HTTP 测试通过。客户端结果为本地自动化，未计入实机交接。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-642-private-pass.log | `9b366e39c9e8800353a42d6380125bb32659b84e38e629291c2d3d4019426f14` | [原始输出](evidence/p5-642-private-pass.txt) |
| p5-642-catalog-pass.log | `faee213583b88d98ef608bfe0e12ec6e2b5a3d766ddd7857c630e7c44768badf` | [原始输出](evidence/p5-642-catalog-pass.txt) |
| p5-642-server-pass.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` | [原始输出](evidence/p5-642-server-pass.txt) |
| p5-642-desktop-pass.log | `619b821c49e8283013b3d5363a1df745b9d660624979b23c2597ea9674a487d7` | [原始输出](evidence/p5-642-desktop-pass.txt) |
| p5-642-android-pass.log | `6870de1dc6a78020da39484feff59d928ee836884367d9b422c655be6a473285` | [原始输出](evidence/p5-642-android-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-641-catalog2.log | `86800dc1677298900dce47223400337112236e3a6d4b5d71a6b2ddd8802f1663` |
| p5-642-pack.log | `f1e064d0f06a400ad0bedc27756fb06798533d47ec839d9ab4e0b9f061e8e1d2` |
| p5-642-private1.log | `81be49e860e814d512b242f607189401ca4dd567966c31808a312ea7bc5a9800` |
| p5-642-catalog2.log | `1a45a5d72e97568bd5ac63bcbd0292bb566c1d9d0eac42219c2f3268e0875972` |
| p5-642-server.log | `a229aa3768f455b148d554c8846559dac9d6c6c7ca75c8707d00b6a5bbe77100` |
| p5-642-desktop1.log | `ee7c5572685376a1472cb624a546350fb0598855a594d5079a783a3364b7ade6` |
| p5-642-android1.log | `66acac52789ba7f9b6231f08fca3fe5c14c488b97227fe266b1020f5735ba25c` |

<a id="deployment-managed-desktop-547"></a>
### 第 547 轮 多服务桌面授权与重装后单卷处置

复用第 546 轮 642 完整 Server 包。在 Ubuntu 的独立 systemd-nspawn 系统中使用真实 LinuxSystem 安装器和私有 Docker 引擎，临时开启多服务预览。从 Web 入口把随机标记写入未对外发布的数据库，再保留式卸载，移除临时目录和开关。重启服务后进行以下核验。

- `--deployment-managed-desktop` 使用桌面测试窗口登录、核对实例并撤销首次授权。第二次授权保持到第 6 阶段，服务停机后撤销结果显示为不确定。安装器拒绝整库清空与重复授权参数，按确认目标销毁实例，移除程序后重装。核对原安装身份、原回执、秘密和修订清空、卷内 SQLite 标记、拒绝重放。
- `--deployment-managed-volume-desktop` 单独运行一次，实例交接由 API 授权。原身份重装后从桌面工作区打开保留卷，核对名称与实例 ID，先取消再确认。核对原卷已移除，Core 重启后同一计划回执仍可查。
- 两轮使用 Windows 上的 Avalonia 测试窗口、生产客户端与隔离 LinuxSystem。仅在测试服务挂载命名空间加载临时模板。宿主服务和临时上传目录检查见输出。未涉及 Windows 安装器或实体移动设备。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-643-handoff-pass.log | `276eab0fb382a7e2a05dacaad90b5c115fe596b1c2a3e041c668815a8dfeb41d` | [原始输出](evidence/p5-643-handoff-pass.txt) |
| p5-644-handoff-pass.log | `5597a24d2d225734c1373a81bd5e4d5973304b737682aa25d619d1fa9d103c4e` | [原始输出](evidence/p5-644-handoff-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-643-linux1.log | `b5eca1977e0c6bae3f04440fac390fe21fe65cc693c5f0e9d492ef96379520da` |
| p5-644-linux1.log | `3118674cc00723966f751cd74ba542c185a5bd339740a6f20a137b44475dba22` |
| p5-643-desktop1.log | `8ac5a7f104c71bd716401f4feefda7dc52dc75538b8e593f4396b02956b56ff7` |

<a id="deployment-managed-android-548"></a>
### 第 548 轮 多服务 Android 模拟器授权与单卷处置

复用第 546 轮 642 完整 Server 包。在 Ubuntu 的独立 systemd-nspawn 系统中使用真实 LinuxSystem 安装器和私有 Docker 引擎，临时开启多服务预览。从 Web 入口把随机标记写入未对外发布的数据库，再保留式卸载，移除临时目录和开关。重启服务后进行以下核验。

- `--deployment-managed-android` 使用独立包和只读 Android 手机模拟器，登录、核对实例、撤销首次授权，第二次授权保持到第 6 阶段。服务停止后撤销结果为不确定。LinuxSystem 完整移除程序并重装，核对原安装身份、实例销毁回执、数据库业务标记和拒绝授权重放。
- `--deployment-managed-volume-android` 另起一次隔离系统，实例交接由 API 授权。原身份重装后在 Android 工作区核对原卷名和实例 ID，退出前台丢弃首次确认，再打开、确认删除。核对卷消失和重启后同一计划回执。
- 仅覆盖模拟器与隔离 LinuxSystem。未在实体手机、平板及 Windows Docker 主机上执行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-645-handoff-pass.log | `79a51830b25fc52d0959192869da293bab6fc3efabfa34c47f946e4d8c77c8da` | [原始输出](evidence/p5-645-handoff-pass.txt) |
| p5-646-handoff-pass.log | `4a97ff5511b0fc9a4513886cc725be7fff9abccd8d2761a2a9ebb4ac060ddcba` | [原始输出](evidence/p5-646-handoff-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-645-linux1.log | `8a5b72e0cafdd6f66f4f97b23b212d41b10d63fe5b147607d89cb687f0afdf1a` |
| p5-646-linux1.log | `4d0ffecaf73ef162ad7a993d0ab00d15a82971bc1b373cfbd4c13ad3d1e34f1c` |
| p5-645-android1.log | `85e70c430c13191183d2fecf346e791d09369640adc648dbb79dfadb572d7a37` |
| p5-645-clean.log | `e9b21a678cd1ea9a92e1545ec0f869e31dfafa0d1e3f1f27c30958ebf789b320` |

<a id="deployment-custom-549"></a>
### 第 549 轮 Linux 系统版的自定义部署目录

生产变更 `38eb83c95` 涉及 Core 授权、数据库登记和离线协调器，构建 Linux x64 Server 完整包 `0.3.0-dev.stateless648`，SHA-256 为 `dbf74367678417518cae0a3122a1e97e7e52aadf7ba05f954bee1b0f6714ed87`。本机运行 Server.Tests 的 `--catalog-update-only`、`--backup-recovery-only` 与 `--p5-uninstall-only`，覆盖根目录登记与撤回、授权丢失、目录提交后中断、原密钥重开、备份及组合选择。

- 在 Ubuntu 上分别用 [隔离系统脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--deployment-custom-uninstall` 与 `--deployment-custom-managed-uninstall` 启动独立系统和私有 Docker。部署根配置为 `data/custom/retained-apps`。真实安装模板并保留式卸载，移除临时模板和多服务预览设置，重启后核对原卷。
- 单服务首轮遗留临时 systemd 配置，返回 66，无法证明登记缺失的处理。复验在授权前撤下测试配置并重新加载单元，运行中的 Core 继续使用已配置的目录。在默认目录写入三份内容相同的台账副本，撤回自定义根登记，要求卸载器明确报告业务授权检查失败，核对 Server 进程和两处台账不变。
- 恢复登记后，两个场景都通过第 6 阶段。核对原目录的实例、修订和秘密已移除，默认副本逐字节不变。移走测试副本后按原安装身份重装、恢复自定义配置，核对作用域内回执、保留卷和旧授权重放拒绝。多服务场景另从数据库读回经 Web 写入的标记。
- 两次隔离系统都已清理，宿主服务进程未变。未覆盖外置秘密、Server 数据树外的部署根及 Windows 实际引擎。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-648-checks-pass.log | `3a303bddf04c98290340755fdcadaa15d2eb0984c5dd2bd4568238b45082239b` | [原始输出](evidence/p5-648-checks-pass.txt) |
| p5-648-custom-pass.log | `086b5da9de03ae7c22d19be798f1e38f752ea9f407f3329953b6ac8bd8348503` | [原始输出](evidence/p5-648-custom-pass.txt) |
| p5-649-custom-pass.log | `8abb4322d4f2914eec6ed0208545bfea6b1ba75010050375b38c68fe4310d898` | [原始输出](evidence/p5-649-custom-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-648-core.log | `1e7e534bbf7c13e13a9e3dd51bec6ada0144bb278407d958122e28406d0c6c70` |
| p5-648-build.log | `3d1188de0d4b75cfa55dfce92b5eb9e6620a530fa72219a6bc76a6cbf7146248` |
| p5-648-catalog-update.log | `51553df08da6a932a7fe4c5051b658eddda5d4004e2a43ddf9af2401f25bd0a4` |
| p5-648-backup-recovery.log | `6f569d96d5104b982b54ffe548431961d2477e7c2e49f86f6a67a719bbe41333` |
| p5-648-p5-uninstall.log | `0a42bba9029b87397195dabfe64e3fb7a38c92b1e6ec5f9b7be8cbb05e89a28b` |
| p5-648-pack.log | `b53f6ad032626b199832f374854867097bbfe0bb84d68ea7dbe8bb366acae764` |
| p5-648-linux1.log | `83cecdad326e3b13fec511fc9323d4a2814c03611f5fb09711e5b78885ffe704` |
| p5-648-linux2.log | `3c619ea30cd2575326319bbf0a8d11e8f0b7908878e8b0c8e6feebcb8b3f4f38` |
| p5-649-linux1.log | `5c87227031dd81e06a725c8a5b0616f71f44f6b4865c57c2240d4a00c2487217` |

<a id="backup-root-550"></a>
### 第 550 轮 Linux 系统版自定义备份根回归

第 549 轮的 Core 将定义备份与模板实例的目录定位合并到 [DeploymentStorageRoots](../../RelaxKonOS.Server/ApplicationDeployments/DeploymentStorageRoots.cs)。用同一 648 完整包在新的 Ubuntu 隔离系统运行 [`--backup-custom`](../../Tests/Deployment/linux_system_guardian_boot.sh)。

- 验证加密备份、自动保留、在线单份删除、用途隔离与撤销。核对原登记和默认位置没有副本。选择清空、授权失效或密文与评审不符时在停服前拒绝。
- 第 6 阶段只删除选中的定义备份，先于平台程序移除。使用原身份重装，在没有恢复密钥的情况下恢复原目录配置，原控制账号能查询回执与源应用。这项检查不验证解密备份。
- 完成保留卸载与私有系统清理，宿主服务进程未变化。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-651-backup-pass.log | `0e4c8d3981a6d0ab693579d82505802e6efe8b16625f343ef90b89eb478b5be6` | [原始输出](evidence/p5-651-backup-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-651-linux1.log | `c7c0183fddee874bbd1e1a37dbdb4859d0a488e1a5955ae045f5386b20931843` |

<a id="deployment-windows-custom-551"></a>
### 第 551 轮 Windows 系统版自定义部署目录与重装

Core 与离线协调器变更 `38eb83c95` 需要完整 Server 包。使用 `0.3.0-dev.stateless650` win-x64，SHA-256 为 `181d9aa8c552f42a820cae9498aa1919787e460dc1c8a56ba023338fcae216cc`。Windows 11 Home 隔离虚拟机没有 Docker CLI，使用第 542 轮的合成台账（ZIP 摘要 `31a3ada01aa99286f9840cf255c728808a7fe82b4e0a0ccb5d7cf22add5719bd`）、只读 CLI 和管道测试清单。覆盖真实 Windows 安装器、服务、离线协调器和数据目录，不证明真实引擎或 Windows 新装模板可用。

- 在 [WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 选择 `-Mode windowsSystem -ExerciseDeploymentCustomOnly -ConfirmMachineChanges`。首次本地驱动的预期脚本摘要不正确，校验拒绝，未开始安装。按本地文件重新核对且保留三份输入的摘要检查后执行。
- 只为测试服务启动设置 `ApplicationDeployments__RootDirectory=data/registered-deployments`，恢复注册表后执行授权。核对撤销、在线与卸载用途隔离、清空组合、旧计划组合和引擎身份漂移拒绝。安装器在第 6 阶段删除一份保留实例、修订和秘密，另一实例的密文及操作台账保持不变。
- 以原安装身份重装、恢复目录配置，检查默认位置没有目录台账，原账号读回原计划回执。旧授权不能重放，剩余数据阻止清空。保留卸载后将测试剩余台账移到独立路径，再安装并清空，核对移出的操作文件。最终检查测试账号、服务、程序、数据和验收目录清理结果。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-650-custom-pass.log | `1d27fd7efc08efa18f2240818d9cf409c04fbc42116d6f49165afa416bacb003` | [原始输出](evidence/p5-650-custom-pass.txt) |
| p5-650-clean.log | `0c8dd80211ea60825ab720ae4317b26d10b6d9088061c124662bce71e5a838ef` | [原始输出](evidence/p5-650-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-650-pack.log | `16be201ba2417fdc04c00d3c5b5724d7efee679f780ac94786111074650bed02` |
| p5-650-win1.log | `b8de64a2fd9584180cec2047f05ff3e6e6eaec37e706fea6f57fac4f40b11a48` |
| p5-650-win2.log | `a1e3436a547e8c02ef0b716853054c0e2fe4843f4d833e08ae88c8798c5271b3` |

<a id="deployment-split-552"></a>
### 第 552 轮 Linux 系统版独立秘密根

`4331be676` 改动 Core、授权封存和离线协调器，使用完整 Linux x64 Server 包 `0.3.0-dev.stateless652`，SHA-256 为 `1e34a3cca69f73a9306b05877cb42726d31535111050c0c5c3d169a3c6473d9c`。本地目录、备份和 P5 专项测试覆盖部署根与秘密根同目录、分开存储、登记丢失、目录改名、挂载残留和中断恢复。

- [独立系统脚本](../../Tests/Deployment/linux_system_guardian_boot.sh) 提供 `--deployment-split-uninstall`（默认部署根，单服务）和 `--deployment-split-custom-managed-uninstall`（自定义部署根，多服务）。两个 Ubuntu 隔离系统均使用真实 Docker，秘密根在各自的 Server 数据目录下独立登记。原始授权在服务运行时签发，卸载时已撤下临时配置。
- 依次撤回秘密根登记、切换目录权限至 `0750`、换入内容完全一致的新密文文件。各次都核对业务授权拒绝和原进程仍在。自定义部署根还验证了撤回部署根登记和保留默认位置的同内容副本。
- 恢复原文件和目录权限后，第 6 阶段清除原秘密台账内的选中记录，确认新文件权限为 `0600`，部署目录没有同名秘密文件。重装后按原配置查询回执，核对保留卷、安装身份和拒绝重放。多服务额外核对 Web 写入的数据库标记。宿主服务进程未变，临时系统与上传已清理。
- 本轮实机覆盖停服前的替换和正常提交。销毁决定写入后、秘密文件替换前的异常属于单独的恢复场景。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-652-checks-pass.log | `b669ae782a82c56dcceda1ca91e30af661c810eef531a69760a9d8ae12cd368a` | [原始输出](evidence/p5-652-checks-pass.txt) |
| p5-652-split-pass.log | `cc164d5f9aab36790136b9c47748f891bd239c01a3fcfa7f5a314287a1e37e68` | [原始输出](evidence/p5-652-split-pass.txt) |
| p5-653-split-pass.log | `c6522b50b2ac5743bc7025181d8791b32595c357b5f4fd3ddc47ffb06bfd15ef` | [原始输出](evidence/p5-653-split-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-652-core.log | `be7468bd0a67791dfe392da9b99f16df8b7f87d9d1c21bb2cfffde78f5cd7678` |
| p5-652-build.log | `7a6538a7383836e94d0b0749d55456c2a33521c1b96daf681cfb939ace24935e` |
| p5-652-catalog-update.log | `042faa02fbc0f07127f06ee31b68fa16285e181c86b5c753cb71c30a53e0f7c3` |
| p5-652-backup-recovery.log | `6f569d96d5104b982b54ffe548431961d2477e7c2e49f86f6a67a719bbe41333` |
| p5-652-p5-uninstall.log | `0a42bba9029b87397195dabfe64e3fb7a38c92b1e6ec5f9b7be8cbb05e89a28b` |
| p5-652-pack.log | `c972f70552d3cf0259f230a98c75d568b0ffb5478b9aa90717c9062bd051c55e` |
| p5-652-linux1.log | `6d0621b25610af577a8f4e2294aebc3767493c8cc9278e26fc74e7e1eb1cffb8` |
| p5-653-linux1.log | `1873754a357d21df2985f3ac5c8dd35db2d48104366b6029d62d14a2bdef930d` |

<a id="deployment-windows-split-553"></a>
### 第 553 轮 Windows 系统版分别登记秘密与部署根

Core 授权和离线协调器变更 `4331be676` 使用完整 win-x64 Server 包 `0.3.0-dev.stateless654`，SHA-256 为 `2e3c8770a2022f6b654acd7d7f664a24ff7ebb8923231dc4d5b3418d9e52b207`。在 Windows 11 Home 隔离虚拟机上，按 [Windows 验收脚本](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-ExerciseDeploymentSplitOnly` 运行。复用第 542 轮的合成台账和只读模拟引擎，未安装真实 Docker。

- 将定义和操作台账放在自定义部署根，将两个实例的密文放在独立的秘密根。签发授权后换入相同内容的新文件，确认卸载在停服前被拒绝。恢复原文件，核对引擎漂移拒绝和正常卸载。
- 第 6 阶段只移除授权实例和对应密文，保留另一实例及其秘密、修订和操作台账。按原身份重装并恢复两处配置，在原账号下核对回执和拒绝重放。配置的两处目录之外未写入默认目录台账或同名秘密文件。
- 剩余数据阻止清空。将两处台账移入独立验收路径后重新安装并清空，核对移出的操作和秘密文件摘要。最终已清理账号、服务、安装目录及测试输入。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-654-split-pass.log | `1cf70bad90c29f461cf63c6c26d9add02b85b0aaeb2fb8fd5ce075a5991f04d6` | [原始输出](evidence/p5-654-split-pass.txt) |
| p5-654-clean.log | `0512e526c012c55461c7536d0e478d15a47581c7c90a1354aeba837e8b164222` | [原始输出](evidence/p5-654-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-654-pack.log | `78d317bb8d7e1d0f68bc901fe058f613cbf5197be4d56ff0c7e52796d057e0dc` |
| p5-654-win1.log | `012f29c9420ae2814f0bda6dddec2cfa861e75d7ad6337712b562944693e5d57` |

<a id="deployment-recovery-554"></a>
### 第 554 轮 秘密台账中断恢复回归与 Linux 多服务复验

原决定绑定秘密目录与变更前后的台账摘要。若在目录决定持久化后中断，重启时仍可能改写内容相同的另一个文件。在 `4331be676` 的实现上用 [DeploymentRemovalChecks](../../Tests/Server/RelaxKonOS.Server.Tests/DeploymentRemovalChecks.cs) 增加替换测试，实际观察到副本字节改变。修复 `a3d2cb76f` 在保护的决定中加入原文件身份。

- 本机分别覆盖默认与自定义部署根、秘密同目录与分开存储。提交决定后模拟中断，分别验证错误密钥、同内容副本、挂载残留和独立目录改名不会得到已完成回执。还原原文件后接续删除。另行模拟密文已原子替换但未清除决定，验证只清除决定且密文文件身份保持不变。目录、定义备份和 P5 三组本地测试通过。
- 重建 Linux x64 Server 完整包 `0.3.0-dev.stateless656`，SHA-256 为 `c2a52444551609422944c6f90507ab8da077cacdbaf571c8f3d67428a5628ea7`。在独立 Ubuntu 系统用 `--deployment-split-custom-managed-uninstall` 复验真实 Docker 多服务卸载、秘密目录与部署目录独立登记、预检拒绝、重装回执、保留数据库标记及授权重放拒绝。已清理临时系统，宿主服务进程未变化。本次 Linux 实机未制造文件写回中断。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-655-checks-pass.log | `5bfa1e778cf7a05db5416a9d5b590a3c481b924d52ec70d979deb270a3453c93` | [原始输出](evidence/p5-655-checks-pass.txt) |
| p5-656-split-pass.log | `c6522b50b2ac5743bc7025181d8791b32595c357b5f4fd3ddc47ffb06bfd15ef` | [原始输出](evidence/p5-656-split-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-655-red-build.log | `0f2642f7fbf183275499a0bfd6d2f376a3dedcb7bd86e812d76080d1ffaead69` |
| p5-655-red-catalog-update.log | `c455e879ab727bdca408e6be978856865f9eaa4d8f228d2094098c43dff87692` |
| p5-655-core.log | `564aa2eeabaf0216f326b224d33612c2834d8bf8f90b5c6137ba416142314a0b` |
| p5-655-build.log | `4738a59c82ba367b3070b1dae549af61fd99da25e4589df13b0e02cdaa033287` |
| p5-655-catalog-update.log | `ee226ff1bc2cb9a106ebd1003263a00b4bb79a10184b2c26f98ab05b55309929` |
| p5-655-backup-recovery.log | `6f569d96d5104b982b54ffe548431961d2477e7c2e49f86f6a67a719bbe41333` |
| p5-655-p5-uninstall.log | `0a42bba9029b87397195dabfe64e3fb7a38c92b1e6ec5f9b7be8cbb05e89a28b` |
| p5-656-pack.log | `98857904c0fd052e33e42cdf259bf799ed93edc8c790a8a2278f7126115a9d77` |
| p5-656-linux1.log | `1f4824b9d04c3eb7cbeafb230512ad3db4ac5dfbe39fd44ada0c15f7d243a9db` |

<a id="deployment-locked-555"></a>
### 第 555 轮 Windows 系统版秘密写回中断与原文件恢复

修复 `a3d2cb76f` 影响 Core 和离线写回，使用完整 win-x64 Server 包 `0.3.0-dev.stateless655`，SHA-256 为 `34e10eb059d3a762e866e828fb026c9e659c87566c21d4c332b18be2a9c45ad3`。在 Windows 11 Home 隔离虚拟机用 [`-ExerciseDeploymentLockedOnly`](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，部署根与秘密根分别登记。Docker 清单及初始记录仍为第 542 轮的只读模拟引擎和合成台账，文件句柄冲突、服务启停、协调器和整机卸载均为实测。

1. 只读句柄允许读取密文但拒绝原子替换。确认目录已有原计划的移除决定，密文文件未变。第 6 阶段对选中实例返回 `uninstall.system_deployment_removal_uncertain`，未执行程序移除。
2. 释放句柄，移走原文件，在相同位置放入逐字节副本。重新启动，原账号查询计划收到 HTTP 503，目录决定和副本内容保持不变。停服后换回原文件，重启查询同一计划得到 HTTP 200 且实例 ID 与计划号相符，待发布决定已清除。旧授权重放被拒绝。
3. 保留卸载后确认另一个实例的密文与操作记录不变。用原身份重装、恢复两处配置，核对原回执和剩余数据对清空的阻断。移出测试剩余目录后完成安装、最终清空并核对移出的文件。测试账号和临时文件已清理。

本轮用文件占用模拟写回失败，不覆盖整机断电或真实 Windows Docker 引擎。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-655-recovery-pass.log | `38bb7d2b6ba567acc27b8d9b8f7c7cbbfac20297b26bb44e208a0d17f6282a78` | [原始输出](evidence/p5-655-recovery-pass.txt) |
| p5-655-clean.log | `0647bf4d6f93085f2a63ca2a4ab63f1a4a281f08b0c5736af6e64e4748972a6e` | [原始输出](evidence/p5-655-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-655-pack.log | `61237e0639ea8cbfdf83d8adfa33e3e57033cd2e33d3a45e98e8613bdb9f3fcf` |
| p5-655-win1.log | `1dfdce3797caf890083d483bcf68970276eaaf6cfdfbdd29c9fc7ad30bace563` |

<a id="deployment-batch-556"></a>
### 第 556 轮 Linux 系统版书签、历史和多服务模板实例联合交接

使用第 554 轮的 656 完整包，在独立 Ubuntu 系统执行 [`--deployment-batch-uninstall`](../../Tests/Deployment/linux_system_guardian_boot.sh)。真实 Docker 部署 Web 和数据库服务。关闭预览后在同一会话对已保留实例、一条书签与一条历史分别取得卸载授权。实际传给平台脚本的参数顺序为模板实例、历史、书签。

- 联合预检分别撤回秘密根和部署根登记，另测秘密目录权限变化和同内容文件替换。均在停服前被拒绝。恢复原状后使用原三份授权执行，核对完整八步回执，第 6 阶段按书签、历史、实例处理三个目标，之后移除平台程序。
- 恢复原安装身份和两个存储根，按原账号与三份计划号核对回执。书签和历史均为空，各自回执只确认删除一条。部署实例不存在，数据库卷和业务标记保留。逐项重放三份授权均被拒绝，Server 进程未变。临时系统和上传已清理。
- 本次覆盖预检失败及完整成功路径。各项分别提交，未验证中间一项失败时的跨项续跑或回滚。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-657-batch-pass.log | `d75618e8be18882d4f1314f440622dfe0eb2b05fbd2d57abb89a26d73102c86e` | [原始输出](evidence/p5-657-batch-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-657-linux1.log | `668a869ac33cf6b121eaa25ba1a86574fbdd69799c3fe2b141ba3bfb7e4ba0ae` |

<a id="purge-approval-557"></a>
### 第 557 轮 清空批准与恢复标志核对

第 8 阶段拒绝批准和批准后局部失败都可能留下失败回执。原 Windows 卸载器会接受在程序移除阶段失败却声称已批准清空的回执。`613102fe8` 在四种安装模式的卸载器中记录实际收到的清空批准。只有 `recoveryMaterialPreserved` 为布尔值且与批准状态相反，才输出核实后的执行回执。校验不会恢复已删除的数据。

本次变更涉及随安装包分发的卸载器。使用 Windows x64 Server 659（SHA-256 `cec5eb5b549f253a13b0350e87da4b8396a622f81e7f91c661f02c65e5f536a2`）和 Linux x64 Server 660（SHA-256 `eb053873a86880c5c457397a4ee6145e55e82b35827a84f5ed3c76da3300a127`）。

- Windows 在本机临时目录运行[个人版跨进程测试](../../Tests/Deployment/WindowsPersonalBrowserHandoffChecks.ps1)，用包内协调器和停服脚本交接书签与历史。分别在发出清空请求之前和收到批准之后拒绝本地范围检查。两次都已完成六步，失败目标均为平台数据，恢复标志分别为 true 和 false，旧授权均无法重用。另验两种 PowerShell 停服方式下的保留与清空，以及非零退出拒绝。程序与数据移除使用测试替身，未覆盖专属 Helper 的 UAC、整机清理或重装。
- Ubuntu 临时目录的普通用户回归 19 项、隔离命名空间的系统版回归 41 项通过。模拟协调器给出与实际批准相反的标志时，两种卸载器均拒绝输出可信回执。Windows 回执变异测试还覆盖字段缺失和字符串替代布尔值。
- LinuxUser 用 660 包在临时 XDG 根登录并执行保留卸载，重装后核对两类回执，再经新授权执行清空。LinuxSystem 在独立系统与真实 Docker 下复验第 556 轮八步保留卸载，三份回执可读，数据库标记保留。两种环境均已清理。系统版此处实测保留路径，清空失败由隔离回归覆盖。
- 仓库保留专项输出。Linux 系统版摘录通过行，个人版摘录不含计划号的通过行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-659-boundary.log | `49eb1b08c0cba361915e9fc2fea69c179dc59cde810857d9f0f57bd8768180e5` | [原始输出](evidence/p5-659-boundary.txt) |
| p5-659-receipt.log | `b9992ac72566697921bd368ccf2640d38ff1e8ab858fb075d362922b8fac1be6` | [原始输出](evidence/p5-659-receipt.txt) |
| p5-659-pipes.log | `814469955665c4886fd4066dfad2b91f9373fd2c6994303b63eb71016b38cba0` | [原始输出](evidence/p5-659-pipes.txt) |
| p5-659-retain1.log | `8d1e8e10e704dd6eec342f292116d2087b8c5ab6a98ab9f37a5c890813182538` | [原始输出](evidence/p5-659-retain1.txt) |
| p5-659-scope1.log | `2e4e1e1636b5fcbe1df19f1a056521da21bc453da0d991070f0f369509276480` | [原始输出](evidence/p5-659-scope1.txt) |
| p5-660-system-pass.log | `d75618e8be18882d4f1314f440622dfe0eb2b05fbd2d57abb89a26d73102c86e` | [原始输出](evidence/p5-660-system-pass.txt) |
| p5-660-user-pass.log | `46b1d9140e237cfa55502ace37d61f735c2114b5c6c2c47c1287f30aeda97d22` | [原始输出](evidence/p5-660-user-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-659-pack.log | `d2e6ba138911833d534018fcd195c65fe65bfda94b59d31c3b1f732daef37d35` |
| p5-660-pack.log | `c9f87198f50980d2c581e9dfe12bcf6619384a74d3c3ae9f6321c2acbb0d4825` |
| p5-660-linux1.log | `bbc436694d6d0f66805be02c2f65ee3bacd2e1ef154169e89e64b3103582186c` |
| p5-660-user1.log | `3e1642246440aa78e889d296c792a1d497bccccc3ecc6bf81731f7ee1f304790` |

<a id="linux-approval-558"></a>
### 第 558 轮 Linux 两种安装模式的程序删除中断与清空中断

沿用[第 557 轮](#purge-approval-557)的 Linux x64 Server 660 包。核验的是部署脚本和安装身份恢复，需要安装完整的 Server。两种模式均从新环境开始，逐次核对阶段、清空批准、原安装身份与恢复后健康状态。

- LinuxUser 在两个临时 XDG 环境分别运行 [`--partial-program` 和 `--partial-database`](../../Tests/Deployment/linux_user_stateless_acceptance.sh)。实际收紧目录权限。删除程序中途失败，清空未执行，恢复标志为 true。同版本修复先拒绝重定向目标，再恢复启动器与校验器，独立文件内容未变。
- 第二次在缓存已移除后拒绝删除数据库目录。清空已批准，恢复标志为 false。安装拒绝丢失或替换的身份文件、残缺快照、已有数据库和事务日志冲突。原身份重装恢复主库、审计库、事件库和缺失的日志。事件库只存在于 WAL 的提交仍可见，审计库的 180 条未提交修改完成回滚。核对各库标记和 `quick_check` 后，以新计划清空。
- LinuxSystem 在独立系统中运行 [`--component-uninstall`](../../Tests/Deployment/linux_system_guardian_live.py)。验证 FRP 和 Mihomo 的保留与清空组合，回执归档失败后原计划可核验已完成批次并跳过重复执行，变更选择或篡改回执被拒绝。随后只在测试进程的命令查找路径注入文件删除失败。程序移除中断时跳过清空，恢复标志为 true。批准清空后删除 Server 数据目录失败时恢复标志为 false。分别核对归档回执、数据库与安装身份，恢复原安装后重新清空。
- 仓库收录通过行，个人版输出隐去随机计划号。临时文件和上传包已清理，宿主既有服务进程未变化。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-662-recovery-pass.log | `c954753002823aa2c4267b0304aa1770a7312336a5ffc551e0662bf21819561e` | [原始输出](evidence/p5-662-recovery-pass.txt) |
| p5-663-recovery-pass.log | `6b39b818ebba67892450941008a0713115bdadbe91dae0746441d73fd3e2284a` | [原始输出](evidence/p5-663-recovery-pass.txt) |
| p5-664-recovery-pass.log | `45bc782bf08987d9548cdeaabfecb2c952f1170b291548b3d050eac3586429ca` | [原始输出](evidence/p5-664-recovery-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-662-linux1.log | `ffc128b2054b3d0d01c853c48a6e768d9f855c1496354e9d5dd0434758b3b4a7` |
| p5-663-user1.log | `dfb6c95f4778512c82314e438119204bfec7ed3158b945d0b7dbb74ffd40ff96` |
| p5-664-user1.log | `d47ff898029b8ba606014a0e05101947df214ff150a11f5185fbf080b1382eff` |
| p5-659-selection.log | `463992df2720f29f6f4570e2f27e87dfba6e687c089f8dedc4a11dfca1d2deb9` |

<a id="windows-deployment-batch-559"></a>
### 第 559 轮 Windows 系统版联合卸载在中间目标失败后处理剩余项

Windows 11 Home 隔离虚拟机使用[第 557 轮](#purge-approval-557)的 659 包，661 为本次暂存编号。使用 [`-ExerciseDeploymentBatchOnly`](../../Tests/Deployment/WindowsStatelessAcceptance.ps1) 安装系统服务、执行卸载并按原身份重装。部署台账来自合成样本，Docker CLI 与管道提供只读模拟清单。浏览器和入站用户通过实际服务创建，文件占用与平台卸载均在虚拟机内执行。

1. 同一会话确认一条书签、一个已保留部署实例和一个无凭据的入站用户。允许读取密文但暂时禁止替换。第 6 阶段书签已提交，部署目录已记录处置决定，密文未改写，该项返回 `uninstall.system_deployment_removal_uncertain`。入站用户、Guardian 和平台程序均列为未执行。
2. 换入内容相同的密文副本并启动服务，查询部署回执返回 503。恢复原文件后再次启动，按原计划号读到部署回执。两次均能读取书签删除回执，书签为空，入站用户的标识、名称、关联和凭据数量未变。用于删除评审的进程内校验值已更新。入站用户原计划始终没有回执。
3. 原三份授权均被拒绝。只为入站用户重新评审和授权，以新计划处理剩余项并卸载程序。重装后原书签与部署回执可读，入站用户仅有新计划的回执。清空先受保留的加密入站账本阻断。核验完毕后单独清理测试账本、移出同级实例并以新计划清空，核对同级密文及操作记录未变。
4. 首次尝试把进程内校验值当成持久字段比较，第二次预期部署目录会先于入站账本阻止清空。两次都在断言处中止，单独清理了安装与测试文件。修正测试后从空白虚拟机完整复验。下表收录最终通过行与清理记录，另列各次本地日志摘要。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-661-batch-pass.log | `2ca5e43e5806d10717c8f98326db71253e9229c1d898ef7ceb4bd4c2b7aa2279` | [原始输出](evidence/p5-661-batch-pass.txt) |
| p5-661-clean.log | `55443be62947d475a361661e2c165371503251b81597f0c05ee1a54e879baed1` | [原始输出](evidence/p5-661-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-661-win1.log | `f6adf8dd1852d1edb0719b87b38ebf64e2a8842211eaa75958d6747895a39c90` |
| p5-658-win1.log | `9baf51c60ecbb8368eaa2f20e191ded6c931c1b98e34c52487c662a7420665a4` |
| p5-658-reset4.log | `cee0d587b7a40e46dbf783975b4d2f26739ee154f20b9b28d5220b53028c8375` |
| p5-658-clean.log | `a7b66c3ae0155c1771e0a32dfcf0d8c2f9fc0f9fe61d7818732c431d1825715f` |
| p5-659-win1.log | `2c118df4d8c5c3f29bf98fad2ac20e469a8035337f8c29adeeb7a994f8286829` |
| p5-659-reset1.log | `64318ee28665a56c697f712935b4a703917e76e5490281ccec21888adb5659f1` |
| p5-659-clean.log | `032d6a4b80834e87962e7ae844cba5fbeb8bcf0b795b3575ca4133bf86b2e059` |

<a id="compose-batch-560"></a>
### 第 560 轮 系统版逐项目授权和批量移除 Compose 源文件

对应 `010550548`。Core 离线执行器和捆绑卸载脚本同时变更，两个隔离环境都安装了完整 Server 包。Linux x64 `0.3.0-dev.stateless665` 的 SHA-256 为 `370288872c2c09e3f3ce441fc932b97887ffb230ff7a89a48640274c7c6f09f8`，Windows x64 `0.3.0-dev.stateless666` 为 `da50ca69eac67defc467c5b6f72c44d2dcf9298ca5e409ee476222256cad455d`。

- LinuxSystem 在 Ubuntu 的 systemd 隔离实例上使用独立的真实 Docker Engine，经 PAM 登录并部署、下线三个项目。保留卸载、同身份重装后，在同一个控制会话内逐项确认。重复项目、末项授权失效、权限丢失和新卷均在停服前拒绝。有效的两个项目按传入顺序移除，第三个项目和共享回执库保留。再次重装后，两个旧授权分别重放均失败，第三个项目继续阻止清空。单独在线复核并删除第三个项目后，重新清空成功。宿主容器状态和既有服务进程核对通过。
- WindowsSystem 在 Windows 11 Home 虚拟机上使用实际安装的服务、API、目录、回执库及卸载器。只读模拟管道响应 180 次 GET。重复项目、撤销最后一项和模拟项目卷都阻止卸载。两个目标依次移除，未选择的项目及回执库保留，重装后两个授权均不能重放。已清理临时账户、安装和测试目录。此项未覆盖真实 Windows Docker Engine。
- Server 和两套脚本检查覆盖 16 项、重复目标及共享限额。桌面测试及 Android 36 模拟器检查新版参数、授权码隐藏和撤销。此轮批量授权来自控制 API，两个界面各次对话仍只交接一个项目。个人版未开放 Compose 源文件卸载。下方副本只摘取验收结果行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-665-batch-pass.log | `8a3d092bef1075613e04c13f9911abf67d96a2202d19c0e4c3d930467af3b82f` | [原始输出](evidence/p5-665-batch-pass.txt) |
| p5-665-validation-pass.log | `dece35eec206f412f4b4d48f0d97938bdce3bc49f0257f3c72c619aa7d7ddef7` | [原始输出](evidence/p5-665-validation-pass.txt) |
| p5-666-batch-pass.log | `f451a2f305a41887c55a8d518e396f3da068cb4ccbc43807efb92444562f4316` | [原始输出](evidence/p5-666-batch-pass.txt) |
| p5-666-clean.log | `e4c7f3c07980a668647bf6b721654dd96081a8df6020f96b5700ec7b6280c004` | [原始输出](evidence/p5-666-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-665-linux1.log | `68ae941ddb013f620eba47bff35ae9c15bd47ff1ff480fc91e11ae95b3a36ba9` |
| p5-665-pack.log | `99cd86797bab90cac235a4eeca8de842e5ddd45f4ef89232f77169c77f4f0fba` |
| p5-665-verified-docker-compose-code.log | `0e17c1dbd8238a60dfc114c29e1f580c70c5f913f4317eb02a1ab7625a860a6b` |
| p5-665-verified-p5-uninstall.log | `0a42bba9029b87397195dabfe64e3fb7a38c92b1e6ec5f9b7be8cbb05e89a28b` |
| p5-665-client.log | `3000e170123908798278fcfe74bb7cf225bbd9b5c4c27a46fbe5fe5b886f0f37` |
| p5-665-android.log | `56831298506ec8dd493ae0d98e6f0c8603537c3f0f38bcf47d26230307af6f17` |
| p5-665-instrument.log | `35cc7871522d3c731fdf0d6e7f89530ab5728d1624a87cf62a744ac9c39a0b65` |
| p5-665-apk.log | `b5d4e3c64fec6948d4cfeff51ab840e9e7a91d577a85a0204856dbb626249f4b` |
| p5-666-pack.log | `6c54a9d1a3065b473fc29b13c8760b3cf41f4d1545ac3ff798a9a7851d6ad0bf` |
| p5-666-win1.log | `a806341c6587cd733c99f2076acaf2e861ccb526c59fa9bfcdd4b99f63405cb1` |
| p5-665-linux-selection.log | `5e559533af08bd303d224cb82f129fa2dfd579571f46029c3d63f6d690728cf7` |
| p5-665-windows-selection.log | `dfa8be4727a544582f332c210bda81a5fc403a10d26259e379b6336104cc04fb` |

<a id="compose-batch-clients-561"></a>
### 第 561 轮 桌面和 Android 模拟器交接多个 Compose 项目

桌面端 `5ef29a939` 和 [Android 端](../../Client/RelaxKonOS.Client.Android/docs/features/DockerCompose.md) `18799a854` 分别由 `b22245ce1` 和 `fb883b05d` 的验收入口驱动实际授权窗口，在独立的 Ubuntu systemd 隔离实例上运行。沿用[第 560 轮](#compose-batch-560)的 Linux x64 `0.3.0-dev.stateless665` Server 包，上传前核对 SHA-256。此次只改动客户端和验收入口，Server、模块及卸载器均未变更。

- 两轮均使用独立 Docker Engine 和三个已下线的真实项目。桌面使用 Avalonia 测试窗口及生产视图模型，Android 使用只读手机模拟器及独立包名。均通过私有连接登录并取得控制权，核对原生清单，按输入顺序逐项确认两个项目。关闭第一批授权窗口后重新确认，第二批授权码及计划号与第一批不同。卸载器拒绝旧码、重复项目、清空组合、权限缺失及新增卷，三份源文件均保留。
- 第二批授权窗口保持到第 6 阶段结束。停服后关闭，客户端把撤销结果列为未知。相同身份重装后，核对共享台账和未选项目，整批及逐项重放均失败。第三个项目仍阻止清空，单独在线复核删除后才清空成功。宿主服务进程、容器及临时文件核对通过。
- 另用隔离网关验证中途取消、末项签发结果未知、逐项撤销和隐藏授权码。[移动端验证要求](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)对应的测试包括 26 项视图模型测试、2 项协议测试和 2 项模拟器界面测试。以下只摘取结果行。
- 本轮不覆盖实体手机、Windows 系统版双端多项目交接或真实 Windows Docker Engine。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-668-client-pass.log | `ee7f5fa859768e9b1f20aa65d832f91e3b10fca65995c783501811e6c2ce73b2` | [原始输出](evidence/p5-668-client-pass.txt) |
| p5-670-client-pass.log | `31e6c8db7eff3f6db4adb9c61506013cfd221c8a60742f7fb9aebfae252f39af` | [原始输出](evidence/p5-670-client-pass.txt) |
| p5-669-validation-pass.log | `e25d790b5eb2b2fa73065ed56350a02475ab4ff811aa29a53c50ff0f5f8482bd` | [原始输出](evidence/p5-669-validation-pass.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-667-client.log | `25319813e391ae999e8e210f73a41f169f282855da8be41f329d25c296c15424` |
| p5-668-client.log | `25319813e391ae999e8e210f73a41f169f282855da8be41f329d25c296c15424` |
| p5-668-linux1.log | `96c32789999a97e9250699bd82ea444b797a616c2904aaa46f9a551f2d2944c7` |
| p5-669-android.log | `656c4233f68d7965a0de59c5a8505213cdec12c66dfb0886ad0dbfb017b8adc0` |
| p5-669-apk.log | `e66231b02bd708b6c8848bb80dd5d67646b0e4f70b1517103773345fb56e148a` |
| p5-669-instrument.log | `fff362d30c763512f4d17bb47b0a48ed018981c9f7f311a352006edfe1e74a55` |
| p5-670-apk.log | `6643f0819005d8cb04a858ea60ed7ee2de6dafc97d739d2636b5283c5fd8dd17` |
| p5-670-linux1.log | `71bd5b1c06312c6a842257b3b61684bc1773de0afe6975941208503b9dfe8eb6` |

<a id="windows-compose-batch-562"></a>
### 第 562 轮 Windows 系统版跨机桌面和 Android 模拟器交接多个 Compose 项目

验收入口对应 `f1fe13505`。两轮独立安装都使用[第 560 轮](#compose-batch-560)的 Windows x64 `0.3.0-dev.stateless666` Server 归档。脚本与归档摘要在远端核对，两次安装之间重新比对 1,435 个解包文件。Windows 11 Home 虚拟机没有 Docker，清单来自临时只读命名管道和模拟 CLI。实际使用 Windows 系统服务、临时普通用户、生产客户端与授权 API、文件、卸载脚本、回执和原身份重装流程。跨机访问通过主机密钥已固定的 SSH 通道连接虚拟机回环服务。

- [跨机桌面窗口](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ComposeUninstallLiveChecks.cs)和 [Android 模拟器](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)分别按输入顺序确认两个已下线的项目。撤销首批并重新签发后，驱动和虚拟机分别核对两个项目的标识、授权顺序和四个互不相同的授权码。桌面首轮准备时误传两个独占场景开关，脚本在安装前拒绝。改用各自独立的批量场景入口后通过。
- 重复项目、末项已撤销、清空组合、续跑和模拟卷都在停服前被拒绝。有效批次在第 6 阶段按输入顺序删除两个目标，第三个项目和操作台账的文件摘要不变。客户端保持授权窗口直到移除完成，停服后关窗报告撤销结果未知。
- 按原身份恢复默认配置，整批和单项重放均失败，已登记自定义目录中的第三个项目继续阻止清空。验收脚本单独移出第三个测试项目，核对平台清空未影响它后再清理测试副本。此轮没有验证真实 Windows Docker Engine、实体手机或个人版。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-671-desktop2.log | `70e2c08a210b63404521eb707e64b80753f020d04d48382f469173c2085e2297` | [原始输出](evidence/p5-671-desktop2.txt) |
| p5-671-android1.log | `d37edddd1aa908a2041e26abc0a6e0b82f6af9818084649a15b264267c00b7b0` | [原始输出](evidence/p5-671-android1.txt) |
| p5-671-verify.log | `5477c67a8eb7a4347927f8b0eb38595afb76e8670496de8c63e3719063352ed5` | [原始输出](evidence/p5-671-verify.txt) |
| p5-671-check.log | `0fe3b1e292cddea56e7b5acc9369782179fb124299d8160f8c36a4cccbf6a760` | [原始输出](evidence/p5-671-check.txt) |
| p5-671-clean.log | `6ae1a806c3e9318612ddd1c0bcded34d165be2ecbf973d7fbf99cf1a38de9066` | [原始输出](evidence/p5-671-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-671-client.log | `25319813e391ae999e8e210f73a41f169f282855da8be41f329d25c296c15424` |
| p5-671-apk.log | `9492e7fd6c569135a05017c9f929956421e2fde91b75ac5c988476ad6c40682b` |

<a id="backup-batch-563"></a>
### 第 563 轮 两种系统版按授权顺序移除同一应用的两份定义备份

Core 账本复核和两套捆绑卸载器同时变更，使用完整 Server 包。生产代码及 Linux 验收对应 `3b3b91334`，Windows 验收对应 `302c3bda5`。Linux x64 `0.3.0-dev.stateless673` 的 SHA-256 为 `1d267b677e407c8ecb977124df45eaa1591d9d1718aa0b61218b85472f16e98f`，Windows x64 `0.3.0-dev.stateless674` 为 `e5191c97487917d9e0c843d5a8b6de4e4c451e03fb1dea8203a740f0f25ce071`。两个系统均由原控制会话逐份调用生产 API 确认，通过复数参数交接。此轮未覆盖桌面和手机批量交接。个人版不开放备份卸载授权。

- 先在原代码上复现两份独立授权无法组成一个计划。Server 专项检查覆盖未封存授权、缺失最后一个密文、替换同内容清单、原地改写未选记录、第一项提交后另起进程重放第二项以及双回执。两套脚本验证 16 项顺序、重复选择、清空组合和跨类型限额。
- LinuxSystem 首次实机测试使用 672 包，有效批次返回 66。带诊断重跑确认第一份已移除，第二份仍在，独立预检拒绝了已变化的账本。修复后，首项前的预检仍核对整批。后续备份由持有本轮已提交修订的同一个执行器核验，另起进程的脚本继续预检其他类别。
- Ubuntu 隔离实例使用 673 包，Windows 11 Home 虚拟机使用 674 包。各自在自定义备份目录创建同一应用的三份已校验备份。重复项、无效末项、清空组合及末项密文变化在停服前被拒绝。恢复后按最新、最早的顺序移除两份。保留平台数据并按原身份重装，不提供恢复密钥，确认两份回执均不再等待清理、整批和逐项重放失败，中间一份仍单独列出。两端核对了其密文内容，Linux 还核对了文件身份。
- Linux 在复核后执行保留卸载，隔离实例和上传目录已清理。Windows 先保留卸载，单独移出测试应用和备份目录，再重装清空，最后清理测试副本与临时账号。以下仅收录结果行。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-673-backup-pass.log | `568c9bf8f97aef25646d016b9632d636979e36d9888b00c64e80ec2d8ff9220c` | [原始输出](evidence/p5-673-backup-pass.txt) |
| p5-674-backup-pass.log | `700648d765894f3bd99f7182ab7afba83315472e9be88b3c7284a135d134836d` | [原始输出](evidence/p5-674-backup-pass.txt) |
| p5-672-backup-checks.log | `3061c69578eed64eb69215d2f58d3a72b7dd167ad43b7faf872e620c61bb59c2` | [原始输出](evidence/p5-672-backup-checks.txt) |
| p5-674-clean.log | `28eb072b21d9f41ca47191009853944377791a6101b08cf1dd3ce235daf48acc` | [原始输出](evidence/p5-674-clean.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-672-red.log | `ff34023b681a2940faacebabbc4f95af30cc6dac5185c9e20313acbe5fe0a475` |
| p5-672-core.log | `f276f7d88489a7abca7b7f08887157fa0b5b8eaa316c222c7f9fc5861c040d93` |
| p5-672-recovery.log | `6f569d96d5104b982b54ffe548431961d2477e7c2e49f86f6a67a719bbe41333` |
| p5-672-client.log | `de71555b0806fdf6b13ade9ab18b8ca91191a3aa012cb3e7bb30700b5174a720` |
| p5-673-windows-selection.log | `bf4429af99d521af9699aa017f64411a4874bf011da0b575f46ac1e94c3f2763` |
| p5-673-linux-selection.log | `05fbd641e65866dd35f50aa4a3ee240e6467fcedce114b83e2a8ec7d3490851f` |
| p5-672-linux1.log | `14edd788822ce2588b625898ae7547ae7cd9bdc73ced993c324032886fbbae1f` |
| p5-672-linux2.log | `ac3101aa78e376eac2c9bba0a01df772ca266c508125790652b484d418465348` |
| p5-673-linux1.log | `7a96a1ae331cb51b50018af6feb2ccce6ccae5d141cefc10ad626d06551aa9a5` |
| p5-674-win1.log | `f9204657e38f802267a9969e76bca146e1380aee65743b5985a0de906f5d2673` |
| p5-673-pack.log | `e75b7b272955aca84537d3aa5573a6384f1b235e3b32a25bac4614e39c8c9203` |
| p5-674-pack.log | `e001001e2c49321014d1dd0a75061ba640f9c5f098d12598fe16bf1f87c60e6d` |

<a id="backup-clients-564"></a>
### 第 564 轮 Linux 系统版双端交接同一应用的多份备份

沿用[第 563 轮](#backup-batch-563)的 Linux x64 673 包，摘要相同。此次只改客户端和验收程序。桌面客户端对应 `4b6556474`，Ubuntu 脚本对应 `937bdde61`，Android 对应 `32e358929`，跨机桌面入口对应 `cce19a9a0`。两端分别连接全新 Ubuntu 隔离系统，在已登记的自定义目录生成同一应用的三份已校验定义备份。

- 桌面端由 Avalonia 测试程序操作实际选择和授权显示控件，评审确认由程序按 ID 顺序检查。Android 端通过只读模拟器操作 Compose 窗口。两端均勾选最新、最早两份，关闭首批授权，重新评审并签发。通过私有通道核实两张新计划与原备份逐项对应。测试预置的两张已撤销授权分别被拒绝。
- 重复项、无效末项和末项密文变化均阻止整批执行。还原密文后按指定顺序移除两份。Server 停止后客户端关闭窗口，撤销结果未知。原身份无恢复密钥重装后，两份独立回执均无待清理项。中间一份仍是唯一列出的备份，原文件身份和内容未变。旧码重放被拒。宿主原有服务进程未变，临时目录和通道已清理。
- 桌面专项检查覆盖中途取消、重复选择、末项签发响应丢失和部分撤销失败。Android 备份单元测试覆盖读写、评审及撤销，另在模拟器运行单份授权与多选退后台两项界面测试。未覆盖实体手机。
- 首次联调中，验收程序误用备份 ID 作为安装 ID，安装身份校验阻止卸载。修正后桌面第二次通过。统一跨机入口时与本机测试入口重名，第三次在登录前退出。区分入口后用两个回环登录请求核对分派，第四次完整复跑。下列仓库副本仅保留通过记录，失败日志摘要单列。

| 本地记录 | SHA-256 | 仓库副本 |
| --- | --- | --- |
| p5-675-backup-pass.log | `2e444d4227416b6a651d4e874dafe3be452fa368f89d5f1aba40360bef898d11` | [原始输出](evidence/p5-675-backup-pass.txt) |
| p5-676-backup-pass.log | `f449bc27aaf9e4cc7b412d8301d71aed9abafbe6ef960466687b7e1318a0f4a8` | [原始输出](evidence/p5-676-backup-pass.txt) |
| p5-677-backup-checks.log | `41e1a2185eca54ea9aa87e4e1f62f3b2e6dfbd175723118ab5cf81cd44fd3ef0` | [原始输出](evidence/p5-677-backup-checks.txt) |

| 其他本地记录 | SHA-256 |
| --- | --- |
| p5-675-client.log | `7b505d3785ef825352b2650b4bc81fc9b29b07761116a6f945d64f075676fd7e` |
| p5-675-linux1.log | `d052fceb71b36fda04f2451e5f00d8df64937eb6f27ec3f3f02913b570b87cbd` |
| p5-675-linux2.log | `e2a077b409fdc013b14eda5e7697f3540b77e1a36c1d0ae67bdd2ec8a1a187c5` |
| p5-675-linux3.log | `67aacf752b178b926e91687192f0f27059e1887d0b904fa59eda0389c00f6a25` |
| p5-675-linux4.log | `c56b15e9ec5cef3757a693a38fcf63fb00d0373a35dd8084f2b15e88727807a8` |
| p5-676-linux1.log | `9f9d03867b02a290b4adae3d8bd9b621995842d336b16d2f865a8ed6ffe25339` |
| p5-676-instrument.log | `520bb172705e0666ccebebecc0b0e1630e904e1f0fed4ce8783545c32b3c5fc3` |
| p5-676-android.log | `424e91edc5c09f651f22254023f241abc707cfb1c7b9bf27589d03dff9ff07c8` |
| p5-676-apk.log | `0ea6ae35ddeeced9dc6bdae3c7bcddd572ec317ee9cb39a645db2bc25cfc9305` |
| p5-677-client.log | `7b505d3785ef825352b2650b4bc81fc9b29b07761116a6f945d64f075676fd7e` |
| p5-677-smoke.log | `d66e401744c6c39de0598b8bfbedb275c818440331032511bf6f8676c271c2d5` |
| p5-677-checks.log | `8cfab4ee21157b72020e6b104fdf1244dde1edfbbecb215ed3f08502bd0a8631` |
