# 内置应用无状态化与独立运行规范

本文定义 RelaxKonOS 内置应用的无状态化边界、公共观察与写入模型、各领域原生资源管理规则、持续任务交接与独立加密恢复，以及五维卸载解耦规范。

---

## 生产接入核对

| 阶段 | 已进入实际执行路径 | 仍需核实或补齐 |
| --- | --- | --- |
| P1 公共边界 | [第 392 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-tablet-392)核对 Windows 系统版平板直连和两次接管后的旧授权撤销。[第 391 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-tablet-391)实测平板接管 UFW 后旧审批失效。[第 389 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-handoff-389)核对 UFW 入站与出站默认策略交接后原修订恢复但旧控制端仍被撤权。[第 381 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-reject-381)实测 Linux 系统版 UFW 规则接管后，原桌面不能继续查询回执、评审或提交旧批准。[377 版](RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-377)Windows 防火墙跨端写入验证旧控制端撤权与异端回执隔离。[第 374 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-handoff-374)在 Linux 系统版复核旧控制端在策略恢复原值且修订相同时仍失去评审、提交和回执权限。[第 359 轮](RelaxKonOS.StatelessApplications.Acceptance.md#firewall-handoff-359)在 Windows 系统版由桌面 SDK 与 Android 模拟器经 HTTPS 双向交接，旧会话保留读取、失去两类防火墙评审资格，重新登录使原 SDK 失效。[339 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-control-339)在 Linux 系统版执行导出、接回及创建期间交接控制权，拒绝旧会话，按提交状态核对目录和回执。[336 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-handoff-336)实测 Linux 系统版应用部署控制权交接后，旧会话在列表、详情和修订中只能读取秘密版本，不能导出、恢复或停服。[第 318 轮](RelaxKonOS.StatelessApplications.Acceptance.md#samba-remove-318)在 Linux 系统版验证桌面与 Android 模拟器分别授权移除同名共享，接管后旧控制端失去原回执、评审和提交权限。[289 版 Windows 与 Linux 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#identity-review-289)已实测删除系统账号后隔离旧身份、保留工作区和同名新账户授权分离，工作区权限、观察作用域、文件条件写入、平台偏好和四模式卸载预览，226 轮桌面应用私有配置、偏好、壁纸、布局与终端设置请求校验当前登录和设备，225 版 Linux 系统版验证 Registry、工作区及应用设置 24 条路径的会话权限，Linux 个人版验证 Registry 写入浏览器偏好及修订冲突，Linux 个人版同一账户两个设备身份交接时的 Guardian、告警权限与 Git 引用隔离，Linux 系统版 PAM 登录后八条备份与恢复路由的控制端交接、刷新及注销，216–217 版原生 Nginx 的桌面与 Android 模拟器控制权交接和受管实例八项管理操作的撤权，231 版双端证书和端口切换与原控制端只读回查，233 版桌面创建受管站点、Android 撤回及旧控制端回查两份回执，236 版 Linux 与 Windows 系统版交接后隔离隧道 Token，Linux 系统版另验刷新和注销，238 版 Linux 系统版入站代理经桌面 SDK 与 Android 模拟器双向回查真实重启回执，交接后旧控制端重启和导出被拒，[306 版](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-profiles-306)已验代理档案跨端交接、原控制端撤权和重启查回执。244 版已验桌面订阅评审、Android 模拟器接管移除及桌面旧计划、评审和回执权限撤销 | 各客户端在真实设备上更换主机、撤权和重新连接时的行为 |
| P2 原生试点 | [395 版](RelaxKonOS.StatelessApplications.Acceptance.md#smb-ownership-395)实测 Windows 受管共享修改、控制权交接及清空平台后按外部共享重新发现。[356 版](RelaxKonOS.StatelessApplications.Acceptance.md#smb-generation-356)实测 Windows 系统版 SMB 同名重建后旧创建、备注与权限评审失效，仍不能证明创建连续性。[354 版](RelaxKonOS.StatelessApplications.Acceptance.md#smb-identity-354)实测 Windows 系统版 SMB 绑定物理目录身份，目录缺失保留清单，替换使旧评审失效。清空重装后以外部共享重新发现。[352 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-pid-352)实测 Windows 系统版无关进程占用旧主进程号时核查 HTTPS 证书切换。[351 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-workers-351)验证 Windows 系统版三进程 HTTPS 编辑、证书切换、回滚和中断恢复。[350 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-windows-350)验证 Windows 系统版在线主备证书切换、回滚及中断恢复。[348 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-tls-348)核对 Linux 系统版双域名 HTTPS 切换、重载补偿和按域名返回的证书。[346 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-switch-346)实测 Linux 系统版同实例切换两个站点、拒绝重载后恢复和回滚。[345 版](RelaxKonOS.StatelessApplications.Acceptance.md#website-draft-345)实测 Linux 系统版网站发布时核对站点登记版本、草稿和原回执。[344 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-site-removal-344)实测 Linux 系统版从已集成的 Nginx 解绑应用路由及保留站点。[326 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-tls-326)实测 Windows 系统版 HTTPS 域名和端口变更、SNI 指纹和正文核查、失败回滚及主进程更换后结案。[328 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-tls-linux-328)复验 Linux 系统版主备证书切换、Helper 中断与本机恢复。[319 版](RelaxKonOS.StatelessApplications.Acceptance.md#samba-remove-319)实测同一外部文件中按授权移除指定共享，其他共享保留并可访问。[321 版](RelaxKonOS.StatelessApplications.Acceptance.md#samba-remove-321)实测三个独立引入文件中仅交换目标文件，非目标文件重建使旧授权失效。[第 322 轮](RelaxKonOS.StatelessApplications.Acceptance.md#samba-remove-322)复核双端交接。[第 320 轮](RelaxKonOS.StatelessApplications.Acceptance.md#samba-remove-320)验证桌面与 Android 模拟器交接及原控制端撤权。[317 版](RelaxKonOS.StatelessApplications.Acceptance.md#samba-remove-317)实测 Linux 系统版单共享原生定义授权移除、重载失败补偿、数据保留和重放。[314 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-master-314)已验主进程退出后显式核对新主进程与候选。[第 316 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-master-316)另验人工恢复原配置后在线结案。[311 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-live-311)已验 Windows 系统版独立 Nginx 在线域名与端口变更、流量及回执中断核对。Git 工作树解析，Linux Nginx 静态 HTTP 和 HTTPS 域名、回环监听端口、两组预授权证书切换、中断后本机核对，232 版 Windows 系统版读取 Nginx 进程与停服服务配置，302 版实测 Windows 系统版按本机策略变更已禁用停服站点的域名与回环端口，[303 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-journal-303)在 NTFS 上事务创建密钥、快照与回执，验证写入进程退出及跨平台重装核对，233 版 Linux 系统版实测受管发布持久回执、Core 中断与按修订确认，SMB 备注、只读标志的条件变更，280 轮 Linux 系统版桌面与 Android 接管、恢复只读及更换平台身份后重新发现外部共享，227 版 Windows 系统服务经登录与 Helper 管道创建共享、修改备注、变更权限并交接控制权 | Windows 新主进程本身复用旧 PID 的实机核查、Nginx 其他字段、策略外证书部署与外部监听，非空 SMB 归属清理、Windows 共享移除与 Windows Server 角色实测 |
| P3 其他原生资源 | [第 393 轮](RelaxKonOS.StatelessApplications.Acceptance.md#database-tablet-393)在 Linux 系统版核对双引擎目录、实体平板授权与注销及重装后旧连接失效。[第 392 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-tablet-392)实测 Windows 系统版受限规则的 SM-X510 直连写入。[第 391 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-tablet-391)核对 UFW 单条规则及两方向默认主动拒绝的实体平板交接。[第 389 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-handoff-389)实测 UFW 默认主动拒绝的桌面和 Android 模拟器接管。[388 版](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-default-reject-388)核对 Linux 系统版 UFW 默认主动拒绝、双栈重载与管理通道失联后的回滚。[第 386 轮](RelaxKonOS.StatelessApplications.Acceptance.md#tailscale-disable-386)复核 Windows 系统版 Tailscale 禁用启动、事件和恢复。[385 版](RelaxKonOS.StatelessApplications.Acceptance.md#tailscale-disable-385)在 Ubuntu 两种安装模式验证未结案时 Tailscale 拒绝禁用启动，恢复启用后可访问受保护路由，结案后禁用生效。[第 381 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-reject-381)桌面与 Android 模拟器实测 UFW 单条规则从放行到主动拒绝及移除。[380 版](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-reject-380)实测 UFW 单条 TCP reject 与 deny 互换、前置拒绝规则阻断评审及管理通道中断后恢复。[377 版](RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-377)在 Windows 系统版实测桌面与 Android 模拟器双向接管写入、原生事件核验和真实流量。[第 376 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-376)实测 Windows 系统版管理监听失联、原身份重新登录核查与账号删除后的受限结案。[375 版](RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-375)实测 Windows 系统版受限 TCP 入站规则增改删、真机对端流量与控制台中断恢复，回归 Linux UFW。[第 374 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-handoff-374)实测 UFW 默认策略入站、出站各自跨端接管。[373 版](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-defaults-373)在 Linux 系统版实测 UFW 入站和出站默认策略、断连恢复与分步中断。[372b 版](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-supervisor-372)在 Linux 系统版实测写入后终止控制台以及同时终止 Core 和 Helper，恢复原规则及管理通道。[371 版](RelaxKonOS.StatelessApplications.Acceptance.md#firewall-identity-371)在 Windows 系统版保留应用及服务范围的否定状态，拒绝丢弃限制的编辑，复验 491 条规则和双向交接。[366 版](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-control-366)复验 Linux 系统版单条 UFW 规则增改删和 Core、Helper 均退出后的恢复。[第 365 轮](RelaxKonOS.StatelessApplications.Acceptance.md#firewall-receipt-365)在 Windows 系统版验证部署器复用和移除自动规则时的端口、配置、引用与中断保护。[第 359 轮](RelaxKonOS.StatelessApplications.Acceptance.md#firewall-handoff-359)验证 Windows 系统版防火墙 491 条规则的两端范围一致、旧修订拒绝。[358 版](RelaxKonOS.StatelessApplications.Acceptance.md#firewall-ranges-358)实测 Windows 系统版 491 个协议和 2455 项过滤范围，规则集合取得修订，未知排除条件仍阻止编辑。交接后新修订搭配旧引用被拒。[357 版](RelaxKonOS.StatelessApplications.Acceptance.md#firewall-profiles-357)实测 Windows 系统版防火墙配置文件、规则数量与交接撤权，部分覆盖时拒绝评审授权。Docker 分项评审、263 版 Linux 系统版多阶段离线构建与桌面和 Android 模拟器接续构建、263 版 Linux 系统版验证测试插件落盘、占用拒绝、从磁盘重建卷记录和引擎重启后只读复挂，259 版 Linux 系统版通过测试卷插件验证桌面 SDK 创建与 Android 模拟器删除、245 版 Linux 系统版实测八类操作的未确认效果核实及桌面和 Android 模拟器的容器改名核实、实体平板外部 Compose 选源及文件变化复核、清单、引擎与镜像归档评审撤权，防火墙读取与评审、261 版 Linux 系统版受限 UFW 规则增改删、桌面 SDK 创建与 Android 模拟器接管修改和移除、Core 监听端口断连与 Core/Helper 双进程退出后的自动恢复、254–255 版 Linux 系统版 UFW 安装引用、条件移除及双栈部分写入恢复、256 版 Windows 系统版本地防火墙规则归属与共享释放，Tailscale 原生状态和控制计划，Squid、FRPC 受限发布，234 版 Windows 系统版 FRPC 单实例授权、缺失实例与撤权，236 版桌面与 Android 模拟器在 Linux 系统版完成草稿交接、修订冲突与凭据轮换，282 版 Linux 系统版四个数据库实例的独立观察、Helper 失联及更换平台身份后的重新发现，284 版 Linux 系统版和 Windows 桌面端实测按用户与工作区授权的 PostgreSQL 与 MySQL 表清单、撤权清除和同端口换库拒绝，285 版 Windows 系统版清空重装后重新发现三项禁用的数据库测试服务，286 轮 Linux 系统版实测独立数据库模块在线换代、健康失败回退与代码信任撤销，287 轮 Linux 个人版实测授权表清单、保留与清空重装，288 轮 Windows 系统版实测运行中 PostgreSQL 的授权表、清空与重装后重新授权，[290 轮两种 Linux 模式对接 Windows 桌面与 Android 模拟器](RelaxKonOS.StatelessApplications.Acceptance.md#database-android-290)，[291 轮 Linux 系统版核对四个 SQL 服务跨保留与清空重装](RelaxKonOS.StatelessApplications.Acceptance.md#database-system-291)，[292 轮 Windows 系统版双引擎 TLS 表清单与重装隔离](RelaxKonOS.StatelessApplications.Acceptance.md#database-windows-292)，PostgreSQL 18 普通表跨机恢复 | Docker 联网构建、第三方卷插件存储后端、原进程退出无法证明或当前资源无法观察时的未确认操作，Windows 防火墙物理断网、全局策略、UFW 启停，Tailscale 实际登录，受管数据库维护正向接管、Windows 个人版数据库联调及平板维护操作 |
| P4 持续任务与恢复 | [第 394 轮](RelaxKonOS.StatelessApplications.Acceptance.md#subscription-tablet-394)验证 Windows 系统版 SID 授权导出，Ubuntu 系统版接收后实体平板以 PAM 登录恢复订阅，重启后新会话接回。[387 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-probe-387)验证 Linux 系统版在无人登录时独立检查 Docker 清单，跨 Core 重启保留列表超时并在完整恢复后结案。[第 379 轮](RelaxKonOS.StatelessApplications.Acceptance.md#docker-probe-379)在 Linux 系统版后台读取期间暂停 dockerd，独立的服务告警正常触发和恢复。[378 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-probe-378)实测 Linux 系统版管理员开启后台检查后，无客户端登录时的引擎信息超时可跨 Core 重启去重并自动恢复。[第 370 轮](RelaxKonOS.StatelessApplications.Acceptance.md#guardian-user-370)在 Linux 个人版验证缺少待启动许可时拒绝接管和卸载，恢复后仅启动一次，另验加密任务跨清空恢复。[366 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-inventory-366)实测 Linux 系统版四类 Docker 资源清单超时、跨重启去重和完整读取自动恢复，独立于引擎信息及服务状态。[364 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-info-364)实测 Linux 系统版 Docker 进程正常调度时授权读取引擎信息超时，跨 Core 重启去重并由下一次成功读取恢复。[第 363 轮](RelaxKonOS.StatelessApplications.Acceptance.md#guardian-live-363)Windows 系统版同一任务与脚本回执跨平台卸载和重装。[361 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-suspension-361)实测 Linux 系统版 Docker 服务仍为 active 时的暂停、冻结和原进程恢复，告警跨重启去重。[360 版](RelaxKonOS.StatelessApplications.Acceptance.md#guardian-pending-360)Windows 和 Linux 系统版 Guardian 只撤销可验证的待启动许可，异常记录阻止接管。Linux 个人版复验加密定义恢复、按需启动和控制端撤权。[348 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-tls-348)验证 Linux 系统版接回时拒绝被替换的受管证书，复原后保留运行容器、站点和草稿。[347 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-switch-347)实测 Linux 系统版使用加密描述符接回回滚后的站点、容器和不同目标的草稿。[344 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-site-removal-344)实测 Linux 系统版先解绑原 Nginx 路由再删除后端，核对解绑中断后的站点版本和保留项。[343 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-removal-343)实测 Linux 系统版删除普通应用时按目录决定保留定义与密文或补记原操作成功。[342 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-publication-342)实测 Linux 系统版按目录提交记录撤销或恢复整批秘密。[341 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-atomic-341)实测 Linux 系统版定义和回执同时落盘，创建、更新、普通备份恢复在观察期间强停后可重放。[340 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-disconnect-340)实测 Linux 系统版提交后断连保留配置版本，重启同键回放。[339 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-control-339)同一运行中应用接回站点、卷和秘密挂载。[338 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-site-338)验证 Linux 系统版接回运行中容器和原 Nginx 站点，恢复期间保留原有路由，站点冲突和配置变化时拒绝。[335 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-secrets-335)核对 Linux 系统版秘密引用和只读挂载，接回后回滚到原版本。[334 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-volumes-334)验证 Linux 系统版独立密文在空数据目录接回原容器及其独占命名卷，保留运行和停止状态。[333 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-create-333)实测 Linux 系统版按创建命令回执核对首次检查，替换后阻止启动并保留原操作。[332 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-candidate-332)验证 Linux 系统版部署中断后核对原候选容器，同名替换或原容器改名时阻止清理和新写入。[331 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-alert-331)实测 Linux 系统版真实部署的失败与恢复补报，两次强停 Core 后原号查回执，运行容器不变。[329 版](RelaxKonOS.StatelessApplications.Acceptance.md#terminal-alert-329)实测 Linux 系统版应用部署与 Compose 操作台账补报、告警写入受阻后的重试及重启去重。[第 330 轮](RelaxKonOS.StatelessApplications.Acceptance.md#terminal-alert-330)验证停用边界与新库投影基线。[309 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-heartbeat-309)通过 Linux 系统版 Docker 持续停止、重启去重与恢复，采集未触发套接字激活。[310 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-heartbeat-310)复验并覆盖异常退出与离线恢复。[315 版](RelaxKonOS.StatelessApplications.Acceptance.md#docker-heartbeat-315)已验 Core 和 Helper 全程离线时最近一次持续停机的补报、去重和短暂停机过滤。[第 308 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-expiry-stream-308)通过 Windows 系统版 Core 和独立服务到期后存量连接两端关闭验证。[第 307 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-expiry-307)通过 Windows 系统版入站凭据三次到期交接及逐项转发核对。[299 版](RelaxKonOS.StatelessApplications.Acceptance.md#renewal-attempt-299)实测 Linux 系统版离线续期尝试写入中断，Core 按原策略补记，手动换证解除告警。[300 版](RelaxKonOS.StatelessApplications.Acceptance.md#renewal-attempt-300)在 Windows 系统版验证待写期间通过 SCM 重启独立服务，Core 单次补写并清除标记。[298 版](RelaxKonOS.StatelessApplications.Acceptance.md#renewal-alerts-298)实测 Windows 系统版独立服务停服续期失败、Core 补报和手工换证解除两条告警。[297 版](RelaxKonOS.StatelessApplications.Acceptance.md#renewal-alerts-297)实测 Linux 系统版停服续期失败、上限变更后补报、手工续期解除告警和重启去重。各领域独立执行器，279 版 Linux 个人版实测清空平台后[进程组退出与离线核查](../applications/RelaxKonOS.ProcessGuardian.md#linux-个人版同次开机人工核查)、重装仅启动一份，278 版 Windows 系统版实测同次开机原进程或子进程仍在时拒绝结案、[本机人工核查](../applications/RelaxKonOS.ProcessGuardian.md#windows-系统版同次开机人工核查)、原号重放拒绝和重新启动，Linux 系统版同版复验，277 版 Linux 系统版已验同次开机强停服务组后拒绝重放、按原运行号[人工核查结案](../applications/RelaxKonOS.ProcessGuardian.md#linux-系统版同次开机人工核查)及跨开机单次恢复，274 版 Linux 系统版目标安装在附加源密钥后仍拒绝旧授权，Windows 系统版验证三次到期发布和不同实例的读取、调度隔离，271 版 Linux 系统版在隔离环境强停整个 Guardian 服务组后用相同根目录再次启动，验明单次恢复及清空，Windows 系统版实测控制器换代时开机标识不变，268 版 Linux 个人版和 Windows 系统版强停 Guardian 控制器后验证同一负载和日志接回、幂等启动及删除，同版 Linux 系统版验证服务正常重启与主进程强停后单实例恢复，267 版 Linux 和 Windows 系统版均在 Core 离线时跨进程接回未确认故障并投影一次恢复，Linux 个人版双进程重启保留已确认游标，266 版 Linux 系统版脚本强停换代与重复负载启动保护、Linux 个人版 201 次完成后防重放、Windows 系统版服务换代与两种卸载接回脚本回执，264 版 Linux 和 Windows 系统版实测入站凭据到期由独立服务、Core、独立服务依次领取同一任务，237 版 Linux 系统版入站代理停机漏过期限、索引丢失后独立恢复和两次 Core 接回，同版 Windows 系统版通过专用管道完成停服期间的受管发布与运行中重载，系统版订阅定时任务双向交接，PostgreSQL 同实例跨时段和替换策略的未决备份阻断、228 版在线与停服备份交接及强停后按原操作核对，248 轮 Linux 双集群普通表转交后只读核验与重启复核，250 轮 PostgreSQL 18 和 253 轮 MySQL 8.4 同工具版本完整物理实例在 Ubuntu 和 WSL 2 间双向加密转交与隔离启动，229 版 Linux 系统版证书扫描双向交接与私有 CA 续期、Windows 系统版空扫描双向交接，书签、Guardian 定义、订阅和普通镜像部署的加密恢复，书签和订阅定义跨宿主转交，[293 轮 Windows 系统版经 SID 导出、Ubuntu 系统版由 Android 模拟器经 PAM 恢复订阅](RelaxKonOS.StatelessApplications.Acceptance.md#subscription-transfer-293)，243 版订阅写入与档案删除在 SQLite 互斥，241 版 Linux 个人版真实登录导出并在 Windows 系统版普通账号下接收书签，Linux 系统版叶证书和 ACME 账户私钥离线修复，Windows 系统版私有 ACME 停服换发及恢复后 Kestrel 和受管 Nginx 接回，210 版两种系统版间的自签证书和私有 ACME 叶证书链加密转交，246 版两种系统版之间双向转交私有 ACME 叶证书并离线同步已确认吊销，SNI 与默认握手均恢复启动证书 | 原身份、密钥、旧授权头与台账整体回退后的撤销核查、未报告启动的运行、已脱离的后代及 Windows 整机断电、清单与引擎信息以外的请求独立卡死、其他监测源的停服覆盖、订阅以外业务域的实体移动端生产身份恢复、受管数据库接管及断电恢复 |
| P5 卸载 | [395 版](RelaxKonOS.StatelessApplications.Acceptance.md#smb-ownership-395)Windows 与 Linux 系统版显式选择 SMB，空归属时保留重装和清空均成功，发现归属记录时整组拒绝。[第 393 轮](RelaxKonOS.StatelessApplications.Acceptance.md#database-tablet-393)核对数据库授权与原生数据在保留和清空重装后的边界。[第 392 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-tablet-392)复核三笔跨端写入回执在平台清空后逐字节保留。[390 版](RelaxKonOS.StatelessApplications.Acceptance.md#firewall-retention-390)验证 Linux 两种模式与 Windows 系统版独立保留防火墙规则责任台账。[384 版](RelaxKonOS.StatelessApplications.Acceptance.md#tailscale-purge-384)验证 Tailscale 控制和登录未结案时停止平台清空。Windows 系统版与 Linux 两种模式实测，四种模式另验回执变化后原批准失效。[第 383 轮](RelaxKonOS.StatelessApplications.Acceptance.md#purge-revision-383)在 Ubuntu 和 Windows 系统版实际移除程序后，验证同长度主库变更使清空失败，修复后沿用原身份。[第 382 轮](RelaxKonOS.StatelessApplications.Acceptance.md#purge-revision-382)在四种安装模式的实际协调器中验证 SQLite 主库、WAL 和回滚日志原地变化阻断旧计划。Linux 个人版另验程序移除后主库变动、清空失败和原身份重装。[377 版](RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-377)Windows 系统版核对超时操作及跨端写入后五笔结案，清空前后独立回执一致。[第 376 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-376)两笔恢复操作结案后通过六阶段清空，独立回执哈希不变。[375 版](RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-375)清空 Windows 系统安装后，专用入站拒绝规则及六份原生回执逐字节保持。[369b 版](RelaxKonOS.StatelessApplications.Acceptance.md#samba-ledger-369)在 Linux 系统版显式选择 SMB，空归属通过保留和清空，外部共享仍可访问。[368 版](RelaxKonOS.StatelessApplications.Acceptance.md#samba-process-368)核对独立启动的 smbd 阻止清空。[367 版](RelaxKonOS.StatelessApplications.Acceptance.md#samba-namespace-367)验证 Linux 系统版对 Samba 服务私有挂载的预检和清空后共享读写。[第 365 轮](RelaxKonOS.StatelessApplications.Acceptance.md#firewall-receipt-365)复核 Windows 系统版自动规则最后引用、未决删除与并发改写。[362 版](RelaxKonOS.StatelessApplications.Acceptance.md#guardian-journals-362)三种有 Guardian 的模式在停服前复核运行和脚本台账。客户端预览区分工作负载与未结束脚本，宿主执行时复核运行证明。[360 版](RelaxKonOS.StatelessApplications.Acceptance.md#guardian-pending-360)复验 Linux 两种模式保留独立 Guardian 跨两种卸载与重装，Windows 系统版异常恢复后六步清空。[第 355 轮](RelaxKonOS.StatelessApplications.Acceptance.md#smb-preview-355)实测桌面 Windows 本机和 SSH 预览的活动共享读取，复核当前卸载器摘要和保留数据时显式选择 SMB 的范围。[353 版](RelaxKonOS.StatelessApplications.Acceptance.md#smb-scope-353)实测 Windows 系统版十二种 SMB 路径冲突、停服前拒绝及清空后根外共享独立访问，尚不能按创建归属删除共享。[351 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-workers-351)实测 Windows 系统版清空重装期间外部 Nginx 三个工作进程、证书与未决快照保持不变。[350 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-windows-350)验证 Windows 系统版历史证书目录阻止清空并在保留重装后继续保护文件。[349 版](RelaxKonOS.StatelessApplications.Acceptance.md#certificate-purge-349)验证 Linux 系统版停用证书模块、切换目录后的清空保护，并在 Windows 临时目录执行预检。[336 版](RelaxKonOS.StatelessApplications.Acceptance.md#deployment-purge-336)实测 Linux 系统版变更秘密目录并停用部署模块后，保留台账或链接均阻止平台清空。[第 327 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-tls-purge-327)实测 Windows 系统版清空重装后独立 HTTPS 站点和未决快照保留，新安装隔离旧会话与回执。[第 313 轮](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-live-purge-313)在 Windows 系统版验证清空平台后独立 Nginx 仍提供原路由、重装隔离及接回。[306 版](RelaxKonOS.StatelessApplications.Acceptance.md#proxy-profiles-306)在 Linux 和 Windows 系统版验证停用代理档案的独立审阅、移除、回执和清空阻断解除。[305 版](RelaxKonOS.StatelessApplications.Acceptance.md#bookmark-receipt-305)在 Linux 与 Windows 系统版验证书签清空回执跨重启查回、权限隔离和清空检查。[302 版 Windows 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-retention-302)在清空重装后由本机管理员核对保留的 Nginx 未决变更，新平台身份不能读取旧回执。[295 版](RelaxKonOS.StatelessApplications.Acceptance.md#task-purge-295)在两种 Linux 模式和 Windows 系统版验证四类未结案任务阻止清空，已取消任务可清空。[294 版](RelaxKonOS.StatelessApplications.Acceptance.md#backup-purge-294)在两种 Linux 模式和 Windows 系统版实测默认及历史自定义目录中的独立部署备份均在停服前阻止清空，289 版 Windows 系统版实测账号删除后重启、重建和清空，Linux 系统版实测待复核期间书签阻止清空及原工作区恢复后重新评审删除，[数据库四模式记录](RelaxKonOS.StatelessApplications.Acceptance.md#database-matrix-288)中 Linux 个人版与 Windows 系统版清空重装时原生数据库进程及数据不变，279 版 Linux 个人版实测保留 Guardian 并清空平台后无 Core 结案和重装，275 版 Windows 系统版实测普通数据已删除时文件占用导致清空失败，同身份重装后按新计划清空，273 版 Linux 系统版已验未启用 Guardian 的五步清空和启用时的六步清空，各平台安装引擎的保留与清空、显式组件清单、协调器的数据子目录清空计划与组件阶段执行、Windows 和 Linux 四种安装模式的分步执行、清空前台账复核与书签、订阅、默认及已登记的自定义部署目录保留、235 版隧道发布回执、凭据与恢复目录保护，Docker 和防火墙模块停用时的普通表检查与 Guardian 独立保留，260 版 Linux 两种模式均实测 12 类 Docker 未决操作阻止清空，系统版保留 Guardian 后两种重装路径均可接回工作负载，227 版 Windows 系统版清空时保留独立目录的托管共享与文件，重装后识别为外部共享，232 版 Windows 系统版清空和重装时保留外部 Nginx 主进程与配置并重新发现站点 | 241 版 Linux 两种模式和 Windows 系统版已验证当前账号的书签集合单独评审和销毁。244 版 Linux 和 Windows 系统版已验单条代理订阅移除、档案保留和重启后查回执。平台引擎合并执行其他业务数据项仍未贯通，226 版两种 Linux 模式和 Windows 系统版已验订阅及默认部署目录阻止清空，230 版三种模式已验自定义部署目录，239 版两种 Linux 模式与 Windows 系统版已验独立代理档案、运行中操作、TUN 暂存及发布文件逐项阻止清空，235 版三种模式已验隧道凭据，隔离 Linux 系统版已验未决发布，升级前已弃用且从未登记的目录仍须人工核对。208 版 Linux 两种模式及 Windows 系统版已复验停服后事务、空目录替换与 JSON 台账原地改写阻断。Windows 个人版仍需整机复验 |

[按应用、安装模式和发行包查看实测证据](RelaxKonOS.StatelessApplications.Acceptance.md)。以下规则中未列入实测的行为仍须逐项验证。

## 1. 核心原则与状态分类

### 1.1 架构原则

- **宿主实际资源为权威来源**：内置应用日常管理直接建立在宿主原生 API、服务定义、真实配置文件与容器引擎之上。全新安装 RelaxKonOS 并重新完成认证与授权后，无需导入旧平台数据库即可发现并管理权限范围内的既有资源。
- **目录生命周期隔离**：平台程序、平台数据、可重建缓存、组件维护记录、独立业务数据分别声明根目录，严禁嵌套在会被另一生命周期递归清理的目录内；清理前核验真实路径、符号链接/Junction、挂载边界与共享引用。
- **只读零副作用**：所有观察/发现操作严格只读，不触发安装、自动登记、重写配置、接管归属、补建密钥、启动服务或自动恢复任务。
- **发现、编辑、维护三权分离**：能否发现资源、能否安全修改字段、能否卸载或自动清理软件由不同证据独立判定，互不推导；外部资源无需纳入安装管理即可按权限操作，来源未知禁止自动认领。

```mermaid
flowchart LR
    subgraph Host["宿主权威事实层"]
        Native["原生服务 / 配置文件 / 系统 API"]
        Containers["容器引擎 / 运行时"]
        BizData["独立业务数据与恢复密钥"]
    end

    subgraph Platform["RelaxKonOS 平台层"]
        Obs["ObservationScope\n(只读发现 / 零副作用)"]
        Write["条件写入与评审执行器\n(修订校验 / 独立恢复日志)"]
        PlatformState["平台自身状态\n(偏好 / 身份 / 安装台账)"]
    end

    Host -- "实时观察 (Complete / Partial / Unavailable)" --> Obs
    Write -- "原生校验 + 原子替换 + 探测" --> Host
    PlatformState -. "清空平台数据不影响宿主与业务" .-> Host
```

### 1.2 应用状态四类划分

| 类别 | 覆盖应用（30 个官方入口） | 权威来源与无状态规则 |
| --- | --- | --- |
| **A. 核心功能无状态（8）** | ImageViewer, Notepad, CodeEditor, Explorer, SshFiles, TaskManager, Terminal, PortForwarding | 新会话无需旧应用数据即可操作原资源；缓存/窗口/PTY 可丢弃。文件编辑走原字节 SHA-256 条件写入（冲突 `409`）；TaskManager 绑定 `PID + ExpectedStartTime` 防 PID 复用；SSH 凭据与主机信任按客户端/会话隔离。 |
| **B. 原生资源管理（9）** | Git, Docker, Firewall, Tailscale, FileServices(SMB), WebServers(Nginx), Databases, Squid, Tunnels(FRPC) | 日常枚举与运行状态从原生资源恢复；草稿、收藏、凭据、维护收据与历史独立分存，缺失时不隐藏或覆盖原生资源。 |
| **C. 必要业务状态（8）** | ProxyManager(Mihomo), ProxyServer(sing-box), Certificates, ApplicationDeployments, ProcessGuardian, ComponentCenter, Browser, EventAlerts | 将可发现事实与不可推导的业务意图/密钥/收据/游标分离；后者提供独立加密导出恢复或重配路径，缺密钥仅降级相关能力，禁止伪造新密钥或历史。 |
| **D. 平台自身状态（5）** | Registry, Settings, ServerCenter, AppInstaller, Welcome | 仅保存平台偏好、身份、主机信任、安装事务与首次引导标记；清空平台数据不改变外部业务资源、不重置宿主系统设置、不自动恢复敏感授权。 |

---

## 2. 公共观察与授权边界

### 2.1 服务端 `ObservationScope` 与统一观察契约

- **`ObservationScope`**：仅由服务端内部创建，绑定 `HostId`、`ActorId`、`EffectiveUser`、`AuthorizationScope`、`SessionGeneration`、`ProviderId`；客户端不可覆盖身份、权限或任意扫描根。
- **工作区当前授权**。具名的 Web Server、Docker、防火墙、Tailscale、隧道、数据库、SMB、代理、运行时、应用部署、Guardian 及事件告警策略通过 AddWorkspacePolicies 注册。Guardian 的日志订阅及更新使用工作区读取权，定义导出与恢复均使用管理权。读取要求活动会话、账号安全版本、工作区归属与设备身份一致。管理动作另核对控制端令牌、当前控制设备、签发对应的登录时刻和租约有效期。接管后旧设备仍可在会话内读取已授权的投影，不能凭旧角色管理。Tailscale 对端明细还要核对当前控制权及提权。会话注销或 Core 重启后，具名策略拒绝旧会话。单独使用认证或文件能力的入口遵循各自契约。
- **统一返回模型**：
  - `Observation<TItem>`：包含 `Outcome`（`Complete` / `Partial` / `Unavailable` / `Unsupported`）、`Items`、`Sources`、`ObservedAtUtc`。
  - `ObservedResource<T>`：包含 `ProviderId`、`ResourceKey`、`Origin`、`Revision`、`Value`、`Actions`。
  - `ActionDecision`：`Action`、`Availability`（`Allowed` / `RequiresConfirmation` / `Denied` / `Unknown`）、`ReasonCode`（非 `Allowed` 必填稳定原因码；未返回的动作默认不可调用）。
  - `ObservationIssue`：`SourceId`、`Code`、`Retryable`（禁止泄露堆栈、原始命令行、密钥或未授权路径）。
- **防误判语义**：
  - 仅 `Complete` 且枚举范围明确时，空列表才可判定为“授权范围内无资源”。
  - `Partial` 保留可信子集并显式列出缺口，禁止全量替换、依据缺失触发初始化或批量删除。
  - 未登录或整体无权直接返回 `401`/`403` 且**零提供者调用**；目标不存在返回 `404`；取消不合并为 `Complete`。

### 2.2 修订校验、条件写入与客户端作用域失效

```mermaid
sequenceDiagram
    autonumber
    participant Client as 客户端 (Scoped)
    participant Server as 服务端协调器
    participant Journal as 独立恢复日志
    participant Native as 宿主原生服务/配置

    Client->>Server: 1. 观察资源 (ObservationScope)
    Server->>Native: 只读探测与文件图解析
    Native-->>Server: 资源事实 + Revision
    Server-->>Client: Observation + ActionDecision

    Client->>Server: 2. 预览与评审 (ExpectedRevision)
    Server-->>Client: 最小差异 + 限时签名 ReviewId

    Client->>Server: 3. 确认提交 (ReviewId + ExpectedRevision)
    Server->>Server: 实例锁内复核权限、目标身份与 Revision
    Server->>Journal: 持久化原值与恢复记录
    Server->>Native: 原生校验 -> 条件原子替换 -> 重载与功能探测
    alt 校验失败
        Server-->>Client: 拒绝切换 (保持原状)
    else 生效/探测失败
        Server->>Native: 仅当当前文件 == 本次写入值时条件回退
        Server-->>Client: 失败回执 (不覆盖第三方外部修改)
    else 原生成功但平台台账写入失败
        Server-->>Client: Published / Reconcile (按 OperationId 回读终态)
    else 全部成功
        Server-->>Client: 终态回执与审计记录
    end
```

- **HTTP 错误语义**：非法输入 `400`，缺少必需修订 `428`，目标/修订/评审变化 `409`，撤权 `401`/`403`。
- **客户端作用域失效**：客户端将观察与草稿绑定到主机、会话、角色、权限代次与请求轮次。发生权限变更、提权到期、用户/主机切换、断连重连或关窗时，立即取消旧请求、丢弃迟到响应并清空草稿引用、评审与缓存。桌面端原生观察能力使用禁用自动重定向的独立 `HttpClient`，防止 Bearer 令牌随重定向泄露。

---

## 3. 各应用领域原生资源管理规范

### 3.1 原生资源管理域（B 类）

| 应用域 | 权威来源与发现边界 | 写入与安全约束 |
| --- | --- | --- |
| **Git** | 通过 `POST /git/worktrees/resolve` 以有效系统用户直接解析工作树（支持关联工作树与子目录归一，禁止越出授权根）；`favorites` 仅作用户偏好 | 移除强制仓库登记依赖；`WorktreeRef` 绑定实例、主体与物理身份；构建历史与凭据分存 |
| **WebServers (Nginx)** | 从启动参数与真实配置入口递归解析 `include` 文件图，以 `server` 块为观察单位（脱离 `sites.json`） | 保留注释、顺序与未知指令；复杂正则/变量/共享 include 降级只读；仅支持唯一可定位字段的最小补丁 + 校验 + 重载 + HTTP/TLS 探测；删除不删目录与共享证书 |
| **FileServices (SMB)** | Linux 解析实际 `smb.conf` 及可达 `include`；Windows 分离读取共享属性、共享安全描述符与 NTFS ACL | Linux 经 `testparm` 校验并保真局部修改；所有权台账仅作清理依据而非可见性前提，禁止为改说明重建共享；常规枚举与自动清理候选分离 |
| **Docker** | 以授权 Engine 身份实时观察容器、镜像、网络、卷；Compose 标签仅作项目线索 | Compose 原文件缺失时保留容器只读观察，禁用依赖完整定义的重建与批量清理；禁止反向生成覆盖源文件；默认不删共享卷与外部网络 |
| **Firewall** | Linux UFW 与 Windows 防火墙按原生规则身份与 `RuleSetRevision` 观察与预览 | 规则和策略按独立修订评审，已下线独立状态读取、按序号写入、直接创建、启停和默认策略的旧路由；执行前重枚举定位并拒绝重排/重复歧义；启停与默认策略独立评审防失联；自动规则按创建方与引用计数隔离 |
| **Tailscale** | 节点身份以原生服务状态与 `BackendState` 为准 | 日志缺失不影响展示已登录节点；登录挑战限时且仅发起者可见；恢复前先核对原生状态防重复操作；平台卸载/重装不退出节点 |
| **Squid** | 原生解析配置入口与 `include` 文件图，按原序保留多声明 ACL、否定条件与未知指令 | 已下线全量覆盖路由（`POST /configuration/apply`）；独立监听补丁经 Bubblewrap (`bwrap`) 无网只读沙箱执行 `-k parse` 校验，共享锁 + 独立 AES-GCM 恢复日志 + 权限保留原子替换 + `systemctl reload`；生产入口要求显式确认，在线更新还要求授权的回环探针和源站、日志双重证据。Linux 本机管理员可以通过 [Helper 核对命令](../proxy/squid.md#linux-本机管理员结案)核实原配置或候选配置并结案 |
| **Tunnels (FRPC)** | 四类状态分离：用户草稿、原生运行实例、受保护密钥、绑定与审计；独立服务与 Server 子进程分别取证 | 配置在受信端脱敏投影并清零缓冲；单目标授权（`FrpcAccessStore`）与草稿绑定（`FrpcBindingStore`）分存；发布经一次性登记 + 令牌版本复核 + 独立 AES-GCM 恢复日志（`FrpcRecoveryJournal`）+ `0600` 原子替换 + 流量验证；删草稿或解绑不停止服务 |
| **Databases** | PostgreSQL（`/etc/postgresql/{major}/{name}` 等）与 MySQL（`mysql.service` 等）按原生服务、容器候选、显式远端三类来源隔离观察，禁止扫网段 | `ConnectionRef` 绑定作用域与真实服务端身份防同端口替换；缺密钥返回 `KeyUnavailable` 且不重置账号；维护权仅限具备已核实维护证据的原生服务；PostgreSQL 备份通过 `PostgreSqlBackupClaimLedger` 在 SQLite 按 `(ScheduleId, InstanceId, DueAtUtc)` 原子去重；试恢复禁止在源库执行。另有[离线逻辑转交](../applications/RelaxKonOS.DatabaseManager.Design.md#异机逻辑数据转交)，仅限不同 PostgreSQL 18 集群和已准备的匹配空表 |

### 3.2 必要业务状态域边界（C 类）

- **ProcessGuardian** 已接入[工作负载定义的加密导出和停止态恢复](../applications/RelaxKonOS.ProcessGuardian.md#加密导出与恢复)。独立 Agent 通过数据目录的排他锁控制并发。卸载与接回由各安装引擎核对服务、程序、配置和工作负载依赖。GuardianHandoffBoundary 只有测试调用。
- **ComponentCenter** 按组件使用发现结果、安装台账、版本与归属检查。实际覆盖见[受管运行时跟踪表](RelaxKonOS.ManagedRuntimes.Design.md)。[受管归档提交证明](../../Shared/RelaxKonOS.ManagedRuntimes/RuntimeArchiveCommitWitness.cs)只对应本机同一安装、组件、目标与成功回执。历史证明不能替代当前原生版本、活动修订及配置核对。[组件中心操作判断](../../RelaxKonOS.Server/Components/ComponentObservationService.cs)分别核对安装来源、身份、权限和进行中的事务。可进入评审并不授权自动清理或执行回滚。
- **Certificates** 已接入[Linux 系统版停服续期](../applications/RelaxKonOS.CertificateManager.md#linux-系统版停服期间续期)。同一安装可[修复当前叶证书私钥](../applications/RelaxKonOS.CertificateManager.md#linux-系统版离线修复当前叶证书私钥)，须保留 SQLite 和证书链。CertificateStore 对照当前 ACME 记录与所请求的版本、状态、域名、指纹及版本私钥决定能否续期。解绑 Kestrel 不删除共享材料，未接入按站点引用联动删除证书。
- **ProxyManager (Mihomo) & ProxyServer (sing-box)**：外部 Mihomo 仅有运行 YAML 与控制 API 时只展示运行态，禁止虚构订阅定义。已登记的订阅可[独立备份定义并重新绑定来源](../proxy/recovery.md#跨安装恢复订阅定义)，Linux 系统版支持[按 ID 授权的停用草稿更新](../proxy/recovery.md#linux-系统版定时更新草稿)。sing-box 的生产保护由独立到期服务、Helper 与卸载脚本承担。269 版 P4 直接调用 [ProxyServerPublicationService](../../RelaxKonOS.Server/ProxyServer/ProxyServerPublicationService.cs) 核对授权有效期、凭据唯一性、值与入站范围。平台清空由 [ProxyPurgeEvidence](../../RelaxKonOS.Server/Stateless/ProxyPurgeEvidence.cs) 检查入站台账、预备文件与授权头。269 版 Linux 系统版在 [外部 Mihomo 实机检查](../../Tests/Deployment/linux_system_mihomo_boot.py) 中核对独立进程、控制接口与 YAML，Core 重启前后以及外部进程退出后，平台的配置档案和订阅仍为空。273 版 Linux 系统版在两个独立安装间验证旧授权副本缺少授权头或携带外来授权头时均不能读取、导出、签发或重启。274 版在同一 Ubuntu 的两套安装间复验，随附原密钥环时目标实例仍拒绝旧授权。Windows 系统版也已验相同密钥、不同实例 ID 下的读取与调度拒绝。整套身份和授权记录同步回退仍无法识别。
- **ApplicationDeployments**：普通镜像实例可凭[独立加密描述符](../applications/RelaxKonOS.BackupRecovery.Contract.md#独立部署描述符)恢复目录和修订。只接回原容器，核验完整 ID、规范名、修订标签和镜像 ID。发现进程、名称前缀或复制标签都不足以回滚或删除。[受管命名卷](../applications/RelaxKonOS.BackupRecovery.Contract.md#接回原容器挂载的命名卷)须由原容器独占并匹配密文中的卷身份摘要。[秘密版本](../applications/RelaxKonOS.BackupRecovery.Contract.md#接回保留的秘密版本)按独立保管的密文台账和活动容器只读挂载接回。定义文件不含秘密正文和卷内容。站点及受管模板仍须单独恢复。
- **Browser** 的读取和管理逐次核对当前工作区角色。交接后，旧控制端可读取本用户的数据，不能再变更、备份或恢复。关闭历史后客户端停止上报，服务端拒绝新历史写入。独立加密备份仅含 HTTP(S) 书签，不导出或恢复历史、会话和 Cookie。见[宿主配置与恢复步骤](../applications/RelaxKonOS.Browser.md#独立书签恢复)。
- **EventAlerts**：`EventAlertBoundary` 的 `CanProject` 已接入事件存储。空库持久化投影基线，早于基线或已有告警最新时间的信号仅进入时间线。Guardian 在 Core 停机时保存工作负载故障和恢复信号，Core 将来源游标、事件与告警变更放在同一个事务中，提交后才回传确认。已通过重开持久库后倒序重放故障与恢复的回归，时间线和通知数均保持不变。296 版起，Core 还从证书续期尝试表补读停服期间的结果，并按操作号和类型去重。297 版的宿主迁移 41 将达到上限的证据与尝试同时提交，清空评审要求已完成迁移，见[续期告警](../applications/RelaxKonOS.EventAlertCenter.md#82-证书)。Linux 系统版 [Docker 状态采集](../applications/RelaxKonOS.EventAlertCenter.md#84-docker)按安装身份保存运行基线和状态，315 版可在同次开机时补报最近一次有完整时间证据的持续停机。329 版起，应用部署与 Compose 采集器还会按原操作号和完成时间[补报保留的终态](../applications/RelaxKonOS.EventAlertCenter.md#81-应用部署)，已裁剪的操作无法重建。

---

## 4. 持续任务交接与独立加密业务状态保险库

### 4.1 持续任务交接与单执行者去重

停服续期、证书密钥命令、PostgreSQL 备份和订阅刷新共用模块准入检查。执行者只打开既有的独占主机锁，在锁内核对文件身份并读取模块策略与包操作。启动标记（含悬空链接）、未终结的模块或包操作、重复字段及多重硬链接均阻止执行。组件卸载预检可在 Core 持锁时只读检查，执行前重新独占并核对。安装器的 data 链接允许解析一跳。这些检查依赖安装目录权限与写入者遵守主机锁，不提供多个文件间的原子快照。

协议定义了 7 类持续任务域。它们分别是 `CertificateRenewal`、`DatabaseBackup`、`SubscriptionUpdate`、`ProxyCredentialExpiry`、`GuardianWorkload`、`GuardianScript`、`EventAlertWatch`。

[系统版订阅调度](../proxy/recovery.md#在线与停服执行器交接)在前后两个时段的执行者发生变化时调用通用协调器。SubscriptionSlotHandoff 在当前授权和宿主排他锁的范围内为单个时段实现 ITaskHandoffHost。SQLite 写事务冻结并发领取，核对终态和目标条件，登记并回读本次唯一领取。核对失败时回滚，提交前不下载。这里的下一次触发指当前已经到期的时段，交接不修改系统定时器。授权和领取不通过远程请求转移。已删除未接入的通用任务列表及交接路由声明。

[通用交接协调器](../../Shared/RelaxKonOS.Protocol/Stateless/ContinuousTaskHandoffCoordinator.cs)只依赖任务宿主，Server 和独立 Guardian Agent 引用同一程序集。订阅和备份使用 SQLite，证书使用现有扫描文件。证书交接在宿主排他锁及扫描仓库互斥区内执行。以待领取的扫描编号为任务标识，核对关联的续期操作与未关联的同键回执。发布前核对读取时的文件标识，发布后回读原扫描编号、执行者及操作集合。未完成的扫描不换请求键。详见[证书续期](../applications/RelaxKonOS.CertificateManager.md#续期所需的独立材料)。

这七类任务均有生产交接路径。图中的备份调度适用于 PostgreSQL，事件观察适用于 Guardian 来源。备份以实例为任务标识，Host 在获取当前策略并通过安装队列准入后，用安装操作号在 SQLite 写事务内预留。执行者变化时，`PostgreSqlBackupHandoff` 核对上一操作、到期时间、占位和最新执行者，通过才提交。它不切换系统计时器，也不在安装队列的锁内请求 Helper。[入站代理到期](../applications/RelaxKonOS.ProxyServer.Design.md)由 Core 和独立服务在跨进程发布锁内接续。执行者变化时，ProxyExpiryHandoff 复核上一笔事务、当前授权快照及目标，先将领取与候选按同一操作号加密保存并回读，再请求 Helper。未确认时只能核对原事务，空闲扫描不换手。[Guardian 一次性脚本](../applications/RelaxKonOS.ProcessGuardian.md#一次性脚本的领取与换代)以 Agent 目录中的队列为交接单位，SQLite 领取与输出裁剪分离。重启接管保留队列号，未结案任务标记中断，原号不会再启动进程。[Guardian 事件观察](../applications/RelaxKonOS.EventAlertCenter.md#83-guardian)以事件来源实例为任务号，工作负载探测和 Server 监护在一个进程内共享观察者。Agent 取得目录锁后在 SQLite 事务中核对游标、积压与故障状态，再接管同一来源。Core 离线期间仍可记录转换。[Guardian 长期负载](../applications/RelaxKonOS.ProcessGuardian.md#长期负载的控制权交接)按独立目录接管控制权。每次运行由单独的托管进程持有，控制器换代后须通过本次运行的应答才能报告进程在线。Linux 与 Windows 接管已领取的运行时，若开机标识不同，须验证原运行意图且证明原托管进程不再持锁，才可根据开机启动设置重新调度。证书续期和数据库备份使用宿主排他锁。Guardian 停服事件由 Core 接回后合并。

- **安全强制约束**。协议要求凭据到期任务标记为强制执行。`SecurityMandatory == true` 的任务（如 `ProxyCredentialExpiry`）不能声明已暂停，协调器在冻结前拒绝暂停请求。普通任务暂停需要冻结成功且上一批已结案。冻结后发现未结案时尝试恢复原执行者。交接请求只允许切换到不同执行者或明确暂停。
- **SQLite 槽位去重**：表 `p4_task_claims` 以 `(TaskId, SlotUtc)` 为复合主键（`OperationId` 唯一，`State ∈ {Pending, Completed, Failed}`），通过 `INSERT OR IGNORE` 原子领取槽位，在保留该表时防止重复领取。生产订阅调度使用该表，PostgreSQL 备份另用 db_backup_claims 记录时段及清单摘要、db_backup_executors 记录实例最近一次领取。[自动备份调度](../applications/RelaxKonOS.DatabaseManager.Design.md)在同一写语句中检查同实例旧记录和领取新时段。未决或已完成但摘要格式无效时，替换策略也不能绕过检查。显式清空后不会保留旧时段记录。

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Frozen: 1. FreezeExecutorAsync 冻结旧调度
    Idle --> Blocked: 冻结失败 (保持 Idle)
    Frozen --> VerifiedBatch: 2. VerifyLastBatchCompleted\n3. VerifyTargetReady
    Frozen --> Idle: 核对失败 -> ResumeExecutorAsync 回退成功
    Frozen --> Reconcile: 核对失败 -> 回退失败
    VerifiedBatch --> Activated: 4. ActivateExecutor\n5. VerifyNextTrigger 成功 (HandedOff)
    VerifiedBatch --> Idle: 激活失败 -> ResumeExecutorAsync 回退成功
    VerifiedBatch --> Reconcile: 激活失败回退失败 / 触发核实失败 (Blocked)
```

### 4.2 独立加密业务状态保险库（`EncryptedBusinessStateVault`）

书签与订阅定义已接入[跨宿主离线转交](RelaxKonOS.BusinessTransfer.md)。只接受撤销水位为零、通过相应应用校验的载荷。转交文件使用独立域，源和目标两端分别核对宿主、主体与输出密钥指纹。常规 HTTP 恢复仍按当前账号绑定校验。

- **密钥模型**：使用独立管理的 **32 字节恢复密钥**（`KeyFingerprint = SHA256(key)` 64 位大写十六进制）；长度错误或指纹不匹配返回 `KeyUnavailable`，**严禁生成替代密钥伪装恢复成功**。
- **域隔离 AES-256-GCM** 使用 12 字节随机 Nonce 和 16 字节 Tag。AAD 是固定结构的 UTF-8 JSON，按顺序包含 Purpose（`RelaxKonOS/P4/state`）和完整 Manifest，连同 UTC 创建时间、密钥指纹与载荷摘要一起认证。只接受版本 1。校验明文 SHA-256 后清零明文字节缓冲区。
- **单调撤销水位（`RevocationWatermark`）**：恢复校验顺序为 `ScopeMismatch` → `KeyUnavailable` → `RevocationConflict`（当 `bundle.RevocationWatermark < currentRevocationWatermark` 时拒绝，确保旧备份绝不复活已撤销凭据）→ `IntegrityFailed` → `Restored`。

---

## 5. 五维卸载解耦与强制阻断执行器

### 5.1 五维独立选择（`DecoupledUninstallSelection`）

目标流程由 `UninstallPlanCoordinator.BuildPlan` 生成绑定宿主修订（`PlanRevision`）的可审阅计划，列出每项资源的路径/服务名、所有者、依赖者、动作、停机影响、恢复方式与不可逆后果。五个维度完全独立，**清空平台数据绝不隐式选中任何第三方组件或业务数据**：

配置档案与订阅各有独立的确认和回执。306 版的 [ProxyProfileRemoval](../../RelaxKonOS.Server/Proxy/ProxyProfileRemoval.cs) 在任务队列、发布锁和 SQLite 写事务内核对停用状态、订阅与发布引用及完整档案修订。执行器只接收 `proxy.profiles`，删除一条记录，提交前复查授权并在同一事务写入最小回执。运行服务和 YAML 不在选择中。清空检查仍会阻断其他档案和发布记录。平台清空不会触发记录移除。

241 版浏览器的清空操作把当前账号的完整书签集合作为一个独立目标。评审绑定主体、工作区、设备、会话、数量、全部内容修订、操作号和两分钟有效期。证明使用本次 Server 进程的临时保护密钥。执行只接受同一控制会话对 `browser.bookmarks` 的明确确认。[BookmarkRemoval](../../RelaxKonOS.Server/Stateless/BookmarkRemoval.cs) 在内存锁或 SQLite 写事务内构造仅含该业务数据项的计划，交给 `UninstallPlanCoordinator.ExecuteAsync` 复核并执行，提交前再次验证授权。回执只包含计划号、目标和删除数量。该记录级计划不接受目录、组件或卸载选项。平台清空仍逐次检查所有账号的书签，不会代为确认。[305 版](RelaxKonOS.StatelessApplications.Acceptance.md#bookmark-receipt-305)将 SQLite 清空回执与书签删除置于同一事务。当前控制端可在同账号、同工作区重新登录后按计划号查回。回执不含书签内容，随平台数据一起清理。其他业务数据项及多维组合执行仍需分别接入。

平台的卸载和清空路径仍由各平台安装引擎校验与执行。128 版的 check-data-purge 调用 UninstallPlanCoordinator.ReviewPlatformPurge，使用 BuildPlan 生成只读清空计划。146 版扩展到平台数据根下的两个 Compose 目录，项目及工作目录内容纳入保留检查。数据库和模块未决事务、受管证书材料与证书记录纳入同一计划。计划修订包括 Server 数据目录及其祖先的身份、SQLite 数据库与辅助文件、模块状态、锁和包操作文件的身份，以及阻断项。检查前后复核身份，拒绝多重硬链接和路径替换。208 版还从经身份核对的文件句柄读取模块状态、模块包操作、证书操作与扫描、WebServer 和 Compose 台账，将内容摘要纳入复核。JSON 字段相同而字节不同也会改变修订。摘要仅用于计划比较，不能证明台账真实。382 版起，主库 relaxkonos.db、WAL 和回滚日志在读取台账前后均使用已核对身份的句柄计算整文件摘要。即使结案状态不变，原地改写相同长度的内容也会改变计划修订。共享内存文件含读取时会变动的索引槽，只核对身份。锁文件仍只核对身份。允许已有 SQLite 写入句柄，检查期间发生的写入可能需要等待稳定后重新预检。检查成本随这些文件的总大小增长。首次只读打开正常关闭的 WAL 数据库时，SQLite 可能创建空 WAL 和共享内存文件。仅在三种辅助文件此前都不存在、新 WAL 在再次检查前后均为零字节、主库身份及两次检查结果一致时接受新文件对。随后按取得的文件身份继续复核。该检查无法排除检查间隙的并发写入，也不授权删除。显式组件清理在每次调用前后使用固定目录、文件身份与字节复核意图和逐项回执，发现变化时阻止下一步并保留现场。它不能防止宿主管理员在最后一次核对与重命名之间并发写入。138 版显式组件清理复用 ExecuteAsync 的阶段执行和回执。主体仍是本地授权的维护进程，仅执行本次清单，不能接收外部计划或上次回执。五维合并授权、跨进程续执行及独立业务数据销毁尚未贯通。

模块停用和平台清空在各自的 SQLite 只读事务内读取主库表清单。迁移记录及所需的 Docker、防火墙操作台账必须是名称与定义完全一致的普通表。停用检查发生在启动迁移前，按已记录的版本核对台账。清空要求当前版本和完整台账。防火墙规则责任表也必须是规范名称的普通表。存在任何责任记录时按 `firewall.responsibilities` 保留，操作已结案不产生移除归属证据的授权。bookmarks 表必须存在且为普通表。平台清空还会两次核对平台数据树内的代理状态目录、操作文件身份和内容摘要，按生产台账解析规则识别未决操作。入站授权、Mihomo 发布与配置文件独立保留。检查范围不包含数据根外的 Linux 系统配置。独立的代理配置或发布选择会以 `proxy.profiles` 阻止清空，缺表或用视图替代也会阻止清空。任一用户仍有书签时，browser.bookmarks 作为保留项阻止清空，不影响保留卸载。检查仅判断记录存在性。即使没有待处理草稿，proxy_subscriptions 中的订阅也作为 proxy.subscriptions 保留。默认 application-deployments 或 backup-recovery 目录有任何内容时保留 application-deployments.state，空目录的文件系统身份纳入清空修订。迁移 39 在 SQLite 宿主启动时登记平台数据根内的自定义部署目录。294 版起，同一事务还登记自定义部署定义备份目录。卸载按同一数据库快照取得历史相对路径，将现存祖先、空目录或缺失路径与目录身份纳入修订，任一目录非空均保留部署业务数据。配置切换不会移除旧登记。无法由此追溯升级前已经弃用且从未登记的路径。详见[部署存储保护](../applications/RelaxKonOS.ApplicationDeployment.Design.md#自定义根与平台清空)。启动失败留下的模块启动标记也会阻止清空。修复台账后须完成正常启动并复核未决操作。

Windows 安装与卸载脚本在提权完成后、读取安装记录前创建命名互斥对象。系统版按整机、个人版按用户 SID 隔离，同一范围跨会话共享。创建新对象的进程持有句柄直到本次操作及清理结束。对象已存在时拒绝继续，调用方应重新读取安装信息后发起新操作。该机制约束使用当前脚本的操作，不提供崩溃后自动续作。

Windows 两种模式在命名互斥锁内启动独立的卸载协调进程。系统版在 Program Files、个人版在 LocalAppData 新建随机目录，只复制当前发行版的 Server 程序、依赖说明、运行配置和顶层 DLL。协调器从该目录启动，避免锁定待删除的版本目录。引擎核对程序、数据和 Server 目录的卷号与文件编号、当前版本链接、安装记录和主要程序文件摘要。系统版还绑定服务命令、账户与启动类型。停止写入后复核，独立 Guardian 交接或删除与平台程序移除分步确认。个人版只在移除程序阶段请求专属 Helper 的 UAC。

385 版起，[Tailscale 模块停用](../applications/RelaxKonOS.Tailscale.Design.md#控制和登录未结案时的模块停用)复用同一台账检查，未结案记录阻止禁用启动，保留原操作的恢复入口。

384 版起，[Tailscale 控制和登录台账](../applications/RelaxKonOS.Tailscale.Design.md#平台清空与未决回执)分别保存与加密文档一同写入的待处理标记。清空前检查两份台账，未结案、缺库或缺标记时拒绝。现有目录和数据库的身份、主库与持久日志摘要参与清空修订。卸载器不会更改节点登录状态。

295 版起，平台清空还会只读复核[任务编排](RelaxKonOS.TaskOrchestration.Design.md#to-03-未结案任务与平台清空2026-12-28)的独立 SQLite 库。未结案运行、未知格式、缺表、异常日志或无法核对的文件阻止清空。主文件、WAL 与回滚日志的身份和摘要参与修订，共享内存文件只核对身份。首次冷读可生成空 WAL 和共享内存文件，复读必须确认状态稳定。该检查不授予卸载器取消任务或解密台账的权限。

清空前，协调器在停服后建立台账基准，每项删除开始前再次检查。平台程序移除前保存重装身份和允许保留的证书策略，程序移除后将原安装记录标成已卸载。若此时发现新的未决事务，数据清空步骤失败，已确认的程序移除仍记入回执。排除未决事务后可按原身份重装。成功清空时上述身份随数据一同删除。协调器退出后核对并回收临时目录。强行终止进程时临时目录可能残留。

Linux 系统版的安装、升级、修复、配置、回滚和卸载引擎在解析系统根前独占 /run/relaxkonos-bootstrap.lock。锁不可用时拒绝继续。卸载从首次预检到退出持有锁，在确认后首次停服前、停止定时器后、停止 Core 后以及删除服务和程序前核对同一轮修订。修订包括规范路径、选择项、程序与数据根、当前版本链接、安装记录、主要可执行文件、服务与定时器文件和环境文件的文件系统身份。目录只核对身份和权限，普通文件额外核对大小、修改与元数据变更时间。发现替换、额外 systemd 配置或待重载单元时停止。修订只在本次进程内保存，不能冻结第三方写入，也不包含所有业务目录内容。

Linux 个人版对四个 XDG 根分别解析实际路径。相同、嵌套或解析为文件系统根的目录不能用于生命周期操作。当前安装记录不接受目录名中的控制字符、双引号和反斜杠。卸载默认保留数据，不能重复或混用 --retain-data 和 --delete-data。只有 --delete-data 可配合 --confirm-delete-data。停服前后核对安装记录、清单、目录身份、当前激活链接和可执行文件。明确清空时还会在平台未决事务检查后复核同一轮修订。若停服后出现变化，保留文件供核实，服务可能已停止。

Linux 个人版卸载由安装引擎持有 launcher.lock，并通过私有管道启动已安装 Server 的 `coordinate-user-uninstall` 子命令。引擎在停服前核对计划号、修订、数据选择与 Guardian 选择。协调器依次请求停写、修订复核和保留项独立性核验，再按选择移除 Guardian 程序和平台程序。只有明确确认清空才会进入平台数据阶段。引擎自行核对动作顺序和目标，程序删除后再次核对剩余目录、挂载及安装记录身份。保留独立 Guardian 时，最后清空平台数据仍须保留 Guardian 目录和运行进程。

明确清空时，停服前先运行 check-data-purge，停服后在协调器进程内重新检查 SQLite、模块、证书、WebServer 和 Compose 状态。停服可能引起 SQLite 写回，因此仅在停服后建立清空复核基准。200 版将 managed-certificates 以及两个 Compose 根下的 managed、preview 空目录身份纳入基准，目录的出现、消失或替换均会使原基准失效。208 版在每次批准删除前同时复核上述 JSON 台账的内容。349 版把数据树内的[已登记自定义证书目录](../applications/RelaxKonOS.CertificateManager.md#卸载时保留证书)纳入同一基准，并在停用模块和更改存储位置后继续核对。每次删除前引擎先核对本地范围，再等待协调器核对该基准并批准当前动作。即使安装目录里的程序已删除，协调器仍在运行。发现新的未决事务或文件身份变化时，当前动作失败，错误码为 `uninstall.user_purge_drift`。清空基准仅在进程内持有，回执的 planRevision 标识安装范围。批准与实际删除之间仍有时间差，外部进程不受生命周期锁约束。

Linux 系统版由持有 /run/relaxkonos-bootstrap.lock 的卸载器核对安装记录、服务与定时器归属、独立负载和挂载。在确认后、停服前再次核对，按 systemd 记录的 Server 账户通过私有管道运行已安装的 `coordinate-system-uninstall`。协调器不接收待删除路径清单。卸载器按本地选择依次停写、复核、检查独立性、移除选中的 Guardian 及平台程序、按需清空。每一步只能请求本地预定动作。某步失败时保留退出码，后续删除停止。引擎在校验计划号、修订、阶段、目标和结果后输出 `uninstall-execution` 回执。部署启动器另行记录整体操作结果。

系统版在停服前计算移除 Guardian 和平台程序后应有的两组文件身份，核对剩余的安装记录、数据目录和保留的 Guardian。清空时协调器在停服后及各删除步骤之前检查台账。移除平台配置前将原身份的三个字段保存到仅 root 可读的 deployment/server.env，确认清空时随平台目录移除。显式第三方组件仍使用独立组件计划与持久化回执。冻结期间先停 Core 并保持 Helper 可用，组件回执验证失败阻断平台移除。该流程没有跨计划原子性或断电自动恢复，组件操作可能已部分生效。

两种 Linux 引擎及桌面预览均检查挂载来源与目标。对 systemd-nspawn 在 /proc 上挂载的临时文件，允许 tmpfs 的规范绝对来源带内核 `//deleted` 标记。仍然检查挂载目标。删除范围与这类不确定来源位于同一文件系统时拒绝执行，其他类型或路径中的非规范分隔符也会阻断卸载。

引擎在校验完成后输出一行 `uninstall-execution <JSON>`，其中 completed、failed 和 notExecuted 区分已完成、失败和未执行的步骤。步骤失败停止后续删除，管道中断或回执不符也会报错。进程退出、已删除的程序或部分清空的目录不会自动回滚。该回执仅覆盖本次本地执行，未提供跨进程断点续跑、四个根目录的原子事务或逐项业务数据销毁。

1. **平台程序**（`RemovePlatformBinaries`）
2. **平台数据**（`RemovePlatformData`）
3. **独立执行器**（`RemoveIndependentExecutors`，脚本支持 `--keep-guardian`/`-KeepGuardian`）
4. **显式第三方组件**（`RemoveComponents`，默认保留业务数据）
5. **显式逐项确认的业务数据**（`DestroyBusinessDataIds` + `ConfirmedBusinessDataIds`）

### 5.2 四类强制阻断规则

本地组件清理命令必须由卸载脚本显式传入非空清单。无选择时卸载脚本不启动清理命令。直接调用时缺少清单、空项、重复或未知名称会在启动前以 64 拒绝。环境变量不能补充目标或修改维护数据根。处于模块恢复模式时拒绝清理并返回 66。

存在任意阻断项时 `CanExecute == false`，脚本在破坏前返回 `exit 66` 且零服务被停：

| 阻断类别 | 触发条件 |
| --- | --- |
| `PlatformBinaryDependency` | 保留的持续任务或独立执行器（如 Guardian）仍指向待删平台二进制、Helper、环境文件或工作目录；或移除安全强制任务执行者前未交接/撤销 |
| `PlatformDataSafety` | 存在未核对事务（`UnresolvedTransactionIds`）；保留组件/业务数据的加密密钥仍由平台独占；保留目录嵌套在平台数据清理根内（如 `managed-mihomo`、`databases`） |
| `ComponentSafety` | 目标身份不明、缺少可信归属或安装收据校验未通过；状态不可读；存在未处理的共享依赖者 |
| `BusinessDataSafety` | 缺少逐项显式确认；存在活跃共享引用；目标修订漂移；前次清理回执不完整 |

协调器将组件程序和组件数据分别处理。即使明确选择移除组件，也必须保护其保留目录和独占密钥。平台程序与数据清理根不能覆盖保留资源，待销毁的业务数据项之间不能重叠。计划按目标操作系统识别路径，拒绝相对路径、文件系统根与不明确的层级。该检查只能证明路径字符串之间的关系，执行时仍须核对真实目录、文件标识及挂载关系。

组件维护的 ComponentCleanupDriver 在调用组件前由 UninstallPlanCoordinator.ExecuteAsync 顺序完成独占意图、复核修订、检查范围与保留条件。修订绑定本轮操作号、回执路径、目录身份和规范顺序的组件名。驱动只接受同一进程内的原始计划。组件回调仍须核实原生归属和安装凭据，计划修订不代表已核对原生文件内容。该驱动禁止执行平台卸载、移除独立执行器或销毁业务数据。平台脚本仍负责其他维度。

每个组件分别记录执行与核实阶段。中途明确失败时列出已完成、失败、未执行的阶段及目标。只有所有阶段都完成时才签发与最终回执字节绑定的完成证明。两端脚本还要核对 Execution 的计划号、修订号、阶段顺序、目标、成功状态和空失败列表。此流程不允许从重试回执跳过核验。

组件清理在执行第一项前独占创建 server/deployment/pending-transaction.json，写入操作号和完整的有序选择并刷盘。回执先发布空的未成功状态，逐项替换。只有最后一项也成功后才标记整体成功。未决标记和每次检查点共用操作号。Linux 刷新文件及对应目录，完成后再清除未决标记。仅在维护进程成功退出并提供本次完整回执的 SHA-256、组件清单和逐项结果均核对通过时，卸载器才归档同一份回执字节并继续删除程序或数据。该核对依赖本机受信维护进程，不能代替五维计划授权。明确返回失败时保留失败回执并停止后续步骤。进程被强停、执行抛出异常或回执写入失败时保留未决记录。系统版和 Windows 个人版的显式组件清理在停服前同时检查数据根和 server 下的部署记录，保留数据也检查。桌面本机和 SSH 预览单独列入该条件。

未决记录仅证明存在未核实操作。管理员应在原机器核对操作号和清单、组件原生状态、组件自身的恢复记录及已落盘的步骤回执，核实前禁止重放或清空。没有自动结案或整机断电后的文件系统持久性保证。已知失败后的重试仍依赖组件自身的幂等性，完整计划的逐项断点恢复尚未接入安装脚本。

124 版的显式组件预检同时接收安装数据根与完整选择。保留数据时选择 Mihomo 也要核实组件根、数据根与 server 下的残留。停服后在维护锁内先检查完整清单，执行到 Mihomo 时再查一遍。若预检时已经能识别残留，同批 FRP 和 Nginx 不会先被移除。检查不能阻止其他管理员在执行中创建新文件，不能保证跨组件原子回滚。

92 版将显式组件清理与模块启动分离。卸载脚本停服前只读核对已有模块状态，清理时在宿主锁内重查。维护入口不消费包启动标记、不执行回滚、不把未决操作记作启动失败、不改写模块状态文件或目录权限。检查针对选择组件的任务，单独保留或清空的策略另行核对。

Linux 系统版和 Windows 两种模式即便显式选择 Mihomo，也会阻止清空包含其受管目录、引擎目录或运行记录的平台数据。Linux 个人版在状态、配置、缓存及状态的 server 子目录检查同类残留。维护进程只做残留检查，不承担受管运行时删除。

Linux 系统版清空数据前检查安装数据根和其 server 子目录下的 postgresql-control 与 mysql-control。控制目录包含实例、授权、备份或其他文件时，即使没有数据库内容目录，也会阻止清空。仅允许空目录或单个空闲、零字节、root 所有且无其他硬链接的普通 lock 文件。实际卸载器检查文件锁，SSH 预览只检查目录和文件元数据，不能证明执行时没有并发任务。

369b 版 Linux 系统卸载器在显式选择 SMB 时，即便保留数据也核对两个根。当前 Linux 没有创建受管共享的生产入口。只有无专属配置与标记、无未决共享操作、无 Windows 归属及安全台账记录，并且原生来源可完整核实时，才可确认待移除集合为空。停服后维护进程从编译资源提取同一段检查代码，复查两次共享、配置版本、挂载视图与数据库文件身份。此步骤不删除外部共享。Windows 系统版显式选择 SMB 时，只有实际共享与删除范围无重叠、原生引用可核实、所有共享操作已结案且 Windows 归属及安全记录为空，才可完成维护。停服后重复读取持久和活动共享的逻辑路径、卷路径及台账。Windows 系统版卸载脚本现已独立检查共享路径，覆盖持久配置、活动磁盘共享及用户创建的隐藏共享。按规范化路径与卷 GUID 路径比较待删目录及其上下级，停服前和删除阶段重查。Linux 系统版在没有 Helper 时也能从 smbd.service、运行进程、受控配置及 testparm 投影检查普通与隐藏共享的路径。配置文件身份和内容、服务实例、目标目录身份参与卸载版本核对。重载时由 systemd 清空的上次执行时间和子进程号不参与比对。动态或无法确认的来源阻止继续。桌面对摘要匹配的 Windows 系统版脚本预告拒绝，Linux 系统版提示仍需主机核查。系统版未选择 SMB 时仍需核实共享路径。Windows 本机与 SSH 预览分别报告持久共享与程序根、数据根的逻辑冲突，清空或显式选择 SMB 时纳入数据根。Windows 未命中时仍须核实活动共享及物理别名。Linux SSH 预览仅在 smbd.service、默认程序和可见的 smbd 任务均缺失且未检测到进程表隐藏时报告未发现引用。系统版卸载器核实可见 smbd 的可执行文件、到服务主进程的父子关系和挂载命名空间。独立实例、失去主进程的工作进程、隐藏进程表或无法验证的 smbd 阻止清空。共享名称、路径和配置内容不进入预览响应。个人版跳过系统 SMB。Linux 系统和用户卸载器按当前挂载命名空间的设备号、文件系统内源路径与挂载点检查删除范围。除目标内部挂载点外，其他挂载位置映射到同一目录、其上级或子目录也会阻止卸载。nsfs 的内核命名空间标识不是源目录，仍检查其挂载位置。SSH 卸载预览在读取前后比较挂载表的设备、源和目标，只返回受影响的删除范围，不返回主机的挂载路径。Linux 系统版另在 smbd.service 主进程使用独立挂载命名空间时，于 testparm 前后比对受影响路径的设备、绑定源、挂载位置和目录或文件身份。服务视图中单独挂入共享下级的目录、重定向配置和不能排除中间符号链接改向的路径会阻止卸载。通用挂载表检查不枚举所有进程的命名空间或硬链接，不能替代完整共享归属检查。

SQLite 主机迁移 37 为引擎启停单独保留全机唯一的未决操作。受审的容器、网络、卷、镜像和 Compose 发布在同一个 SQLite 写入语句中检查引擎是否空闲。引擎操作反向检查上述未决回执。未决时拒绝模块停用和平台清空。迁移 38 新增独立的 docker_proxy_operations 表。代理和引擎变更都须排除其他未决 Docker 操作，Compose 与其他资源同时排除未决代理操作。旧库可在启动时完成迁移，迁移前不能通过清空检查。存储检查不覆盖尚未改用操作回执的直接写入、外部 CLI 或应用部署。迁移 40 将独立构建纳入上述互斥和清空检查。镜像 ID 在构建完成前未知，未决期间与拉取、导入和删除互斥。

93 版要求清空目标下的 module-management 目录、host.lock 和 state.json 可核验。启动标记存在、模块或包操作未完成、状态不可读均阻止清空，无需选择任何组件。检查直接使用安装记录指定的 Server 数据目录，程序目录中的其他状态不能代替。模块文件与 SQLite 分别读取，二者没有跨文件原子快照，卸载器在停服后重查。

146 版的离线清空检查同时核对数据库目录的父目录下 docker-compose 与 compose 两个安装位置。未决操作、无法确认终态或无法读取的操作账本阻止清空。项目源文件及非空工作目录按保留的业务数据处理，未随平台选中。空的 managed 与 preview 工作目录及仅包含可核实终态的账本允许继续检查。预检不调用 Docker，不恢复任务。该检查覆盖安装器配置的目录，不会扫描管理员在其他位置创建的 Compose 项目。

清空协调器在 SQLite 之外直接读取证书、扫描和 WebServer 的实际 JSON 台账，并把文件身份纳入计划修订。续签成功但尚未部署的 Nginx 检查点、未决撤销与密钥恢复、挑战清理、扫描未结束或引用不存在的续期操作、原生回执未退役、站点检查点与终态矛盾均阻止清空。拒绝重复操作号、重复请求键、损坏台账和链接，不启动恢复或解密。没有扫描引用时允许从未创建的台账缺席。各台账独立读取，身份复核不能代替跨文件事务或证明历史文件未被删除。

53 版新增离线命令 `RelaxKonOS.Server check-data-purge <绝对数据库目录>`，只读打开该目录的 `relaxkonos.db`，不启动宿主、不迁移、不解密业务载荷。命令核对宿主架构版本和同一 SQLite 快照里的容器创建与变更、Compose、网络创建和删除、卷、镜像拉取和删除、SMB、防火墙未决标志，Windows SMB 待核对标志、订阅草稿操作号与撤销状态、证书和 Web 服务操作的完成时间。88 版还在同一只读事务中核对按需创建的 p4_task_claims 与 db_backup_claims。这两张按需创建的表尚未创建不阻断。235 版在同一读事务内用 PRAGMA main.table_list 检查 27 张必需表、两张独立可选表及按组建立的四张 FRPC 表，拒绝视图、虚拟表、影子表和大小写不符的同名替代。FRPC 只接受未下发的 Ready 和已结束的 Verified、Rejected、Restored。待核对的发布也阻止模块停用和组件清理。订阅草稿的操作号、当前和前序身份、下载时间都必须为空，撤销标志必须为零。已有调度记录仅允许 Completed 和 Failed，完成的备份还须有 64 位大写十六进制清单摘要。异常结构、未决状态或缺失摘要阻止清空。仅核验通过时返回 0 和 `purge-check-ok`。读取失败、数据库缺失、链接、版本不符或有未决工作时返回 66。242 版将只读计划的阻断项按序去重，输出 `purge-blocked` 和一个或多个 `retained=资源标识`、`unresolved=资源标识`，分别表示清空范围内仍须保留的数据，以及未结案或无法核实的状态。仅输出协调器生成的分类与固定资源标识。安装引擎只展示符合单行格式、每项不超过 64 字符且最多 64 项的拒绝详情，其他异常输出统一视为检查失败。详见[卸载预检处置](../../deployment/README.md)。此检查不证明加密回执的真实性，也不能代替各领域的恢复流程。

### 5.3 失败即停 8 阶段执行顺序

计划生成时复制所选清单，区分大小写，拒绝清单外的执行器、重复项与无对应目标的确认。宿主修订、资源身份不完整或重复，以及销毁目标没有有效修订时，计划不可执行。移除平台程序时，保留任务须有独立执行器证明并能在清单中定位。存在共享依赖时，依赖方必须先于被依赖组件移除，避免中途失败留下失去依赖的服务。第七阶段的每个独立执行器单独执行并以 executor.<ID> 记录结果，仅当显式选择平台程序时才执行 platform.binaries。仅移除执行器不能触发平台程序删除。Linux 两种安装模式已使用协调器执行第 1 至 3、7 和可选的第 8 阶段。系统版显式组件清理另有第 4、5 阶段的独立回执。Windows 两种安装模式仍由各自引擎处理 Guardian。

```mermaid
flowchart TD
    S1["1. FreezeConflictingWrites\n冻结冲突写入"] --> S2["2. ReverifyPlanRevision\n复核计划与宿主修订"]
    S2 --> S3["3. VerifyRetainedIndependence\n核验保留项独立性"]
    S3 --> S4["4. ProcessExplicitComponents\n处理显式选择的第三方组件"]
    S4 --> S5["5. VerifyComponentReceipts\n逐项核对组件清理回执"]
    S5 --> S6["6. ProcessExplicitBusinessData\n销毁逐项确认的业务数据"]
    S6 --> S7["7. RemovePrograms\n移除无依赖平台程序与已选执行器"]
    S7 --> S8["8. CleanPlatformData\n清理已确认平台数据"]

    S1 -. 失败即停 .-> Halt["中止后续破坏性步骤\n保留恢复材料\n回执区分 Completed / Failed / NotExecuted"]
    S4 -. 失败即停 .-> Halt
    S6 -. 失败即停 .-> Halt
```

协调器重试先核对前次回执的计划号、修订、步骤顺序、目标、状态和完整性。冻结写入后还要求执行驱动以本地授权记录核对计划和最新回执。已完成的不可逆项标记为 `SkippedAlreadyCompleted`，本次重试若在更早的修订检查失败也保留这些记录。该流程目前由测试驱动验证，未提供生产授权存储或完整的五维执行驱动。

ServerCenter 只读预览（覆盖 LinuxSystem / WindowsSystem / WindowsUser / LinuxUser 四种安装模式）与卸载脚本保持一致的解耦规则与启动器/引擎 SHA-256 摘要校验。

Windows 系统版的本地和 SSH 预览单独核对续期服务的 LocalService 账号、当前版本路径及精确参数。普通服务名称查询不能代替卸载归属检查。

Linux 系统版 SSH 预览分别列出证书续期、PostgreSQL 备份和订阅刷新三组定时器与服务。只有核对系统单元路径、文件权限与首行标记、加载状态、定时器目标、当前版本执行命令并确认无在途服务后，才预告停止活动定时器和删除关联单元。执行命令及单元内容留在宿主上。预览前后重复核对三组状态。无法读取归属时显示未知，不能因此认定卸载安全。

---

### 5.4 实机验收范围

本轮各发行包的摘要、Windows 11 Home 两种模式的验收结果、Ubuntu 登录态实测及 30 个入口的未验项见[逐项记录](RelaxKonOS.StatelessApplications.Acceptance.md)。以下早期候选包的范围仅适用于对应版本。

- LinuxSystem 在 Ubuntu 26.04 LTS 通过 T04、T05、T06。LinuxUser 通过 [独立目录验收](../../Tests/Deployment/linux_user_stateless_acceptance.sh)，使用 `0.3.0-dev.stateless02` Linux x64 发行包，SHA-256 为 `fc6e44178619746f9d335f02ac8b01e73d9a48e48321ce398eb66a234135a61b`。关闭 Guardian 后验证三次健康启动、未确认清理拒绝、嵌套组件与未决事务阻断、保留重装后的安装 ID 与密钥连续性、显式清空后的新身份及外部文件保留。用户模式不支持选择系统组件。该包包含 Core、共享协议和 Helper 改动，验收使用独立发布包，未覆盖后续 Docker 接入。
- [Squid 隔离验收](../../Tests/Server/run-squid-isolated-linux.sh) 在 Ubuntu 26.04、Squid 7.2 和 bubblewrap 0.11.1 上验证真实解析、条件替换、属组与模式、拒绝旧 inode、重开日志与幂等重放。独立 Squid 进程分别验证 200、403 和 407，关联同次请求的访问日志和本地受控源站。另在独立网络、挂载和 PID 命名空间通过真实前台主进程 SIGHUP，验证两次在线切换、一次补偿、两处 SIGKILL 后重查和禁止重发。未重载宿主服务。
- Docker 29.8.2 的 `--docker-inventory-live` 结果与本机 CLI 一致，共 2 个容器、3 个镜像、4 个网络、0 个卷。Compose v5.6.0 通过隔离配置渲染。此项没有执行容器变更。

- LinuxUser 在同一 Ubuntu 主机使用 `0.3.0-dev.stateless03`（SHA-256 `e7097e093404042a9ac52232eed6c5c6e82a2ea34fd1d57a7cea0a252613a639`）开启 Guardian。运行 `bash Tests/Deployment/linux_user_stateless_acceptance.sh <zip> <sha256> true`。通过本地认证 IPC 登记工作负载和一次性脚本，单独停止测试 Server，核对至少 6 次心跳、脚本完成、原 Guardian 和子进程 PID 连续、Server 换 PID，以及相同脚本 ID 重放。两种保留阻断均发生在停服前，撤销负载后保留重装、显式清空及新身份重装均通过。宿主已有 Server、Nginx 和 Squid 主进程未变。未验证重启操作系统后自动恢复、客户端提交或其他五类调度任务。

## 6. 当前待补齐缺口

- **跨端契约**：继续按领域核对客户端接入和真实服务响应，移动端边界见 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/README.md)。
- **专项实机补验**：
  - [304 轮 Linux 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-squid-journal-304)的 Nginx 与 Squid 在 Linux 匿名文件上准备密钥和日志内容，刷盘并复核后发布。已验 ext4、tmpfs 写入进程退出和独立 systemd 实例强停恢复。Nginx 35–37 版已接入原生读取和 Linux 系统版限定域名变更。Ubuntu 已验证外部重载、停服写入、在线切换和 Helper 中断回查。38 版已退役旧站点读写接口，并验证受管发布记录与原生配置漂移保护。184 版已实测系统版双回环端口切换和探测失败后的原配置、原流量恢复。213 版在 Ubuntu 私有 systemd 启动环境完成静态 HTTPS 域名和端口变更、证书错配拒绝、六组 SNI 核对与回滚。只允许预先授权的证书和密钥。215 版已实测运行和停服时的本机中断核对、文件身份漂移拒绝及未决期间单独记录被拦截请求的冲突回执。216 版实测两端交接后旧控制者保留观察与原生回执读取能力，未过期评审提交和新评审均被拒绝。217 版已实测受管实例与发布的双设备交接，旧控制端不得选择实例、测试配置、操作服务、取消任务、补偿或提交评审。231 版接入静态 HTTPS 主备证书切换，实测桌面和 Android 模拟器分别切换证书及端口。交接后旧控制端失去证书字段与编辑授权，可查询两个原编号。仅可选择本机管理员预先绑定的两组材料。232 版 Windows 11 系统版从独立 Nginx 进程和停服 SCM 定义读取原生站点，已实测外部改名、重载前后流量、错误 PID、越界 include 与第二个主进程下的部分覆盖。[302 版 Windows 系统版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-native-302)通过正式 Helper 对已停止且禁用的独立 SCM 实例执行静态 HTTP 域名和回环端口切换，回执只证明磁盘验证通过。当时在线实例只读。[同版独立复验](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-recovery-302)在最终回执创建失败后重启 Helper，分别核对原配置和候选配置。[311 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-live-311)增加独立进程在线变更，[312 版](RelaxKonOS.StatelessApplications.Acceptance.md#nginx-rollback-312)已实测候选探测失败时恢复原站点。233 版受管发布按评审编号持久记录，桌面和 Android 可查原回执。未决操作阻止写入与清空。宿主核实现场后，原主体可明确确认当前修订。其他字段、策略外证书部署和磁盘已写但元数据未提交时的自动恢复待完成。Squid 34 版已在隔离 systemd 启动环境通过 HTTP 发布和在线重载。239 版已在主文件替换后强停 Helper，重启后同一操作仍待核对，旧端口可连且第二次写入被拒。240 版已验证管理员分别核实原配置与候选配置、拒绝不匹配的现场、幂等结案及新发布。同版桌面与 Android 模拟器先后发布端口，实测新控制端不能读取桌面专属的结案状态，旧控制端保留观察但无法再提交评审或查询管理回执。整机断电恢复仍待验。Docker 已在 Ubuntu 系统版通过受审发布与重启回执查询，17 已退役旧草稿预览与部署入口。45 版项目启停、重启和删除已接入会话评审和原生修订，Ubuntu 已验证旧确认拒绝及幂等回查。51 版已验证 Docker 设备控制权切换、角色限制和注销撤权。52 版已验证独立容器七种变更与回执重查。54 版实测重名拒绝后可重新评审。55 版实测持久化引擎确认后的回查结案和无确认时的防重放。57 版实测未决操作阻止模块停用。58 版已退役网络直接删除入口，验证了同名替换、加密回执和中断恢复。59 版已退役网络直接创建入口，验证了清单漂移、创建 ID 核实和回查前的删除保护。64 版已退役独立卷的直接创建和删除入口，实测双方共享的卷名占用、标签核对和中断后同名替换保护。65 版已退役镜像直接删除入口，按完整摘要和单一引用评审，在私有引擎验证了原号回查与同标签新镜像保护。83 版已下线镜像直接拉取，验证了按标签和摘要评审、拉取、Core 强停后的摘要回读与原号重放。95 版独立容器创建使用本地镜像和网络完整 ID，已验证中断恢复、同名替换拒绝和未决时的删除保护。99 版已退役镜像直接导入，私有引擎已验证单镜像无标签加载、原标签保护和中断后的回执核实。已下线按服务器路径构建镜像的直写接口，保留应用部署的内部归档构建。118 版已验证 systemd 引擎启停、进程换代和专属套接字约束。127 版已下线引擎直接启停入口，验证短期评审、服务实例变化、加密回执与中断恢复。133 版下线代理直接保存与清除，已验证评审、原生配置归属、加密回执与中断恢复。245 版实测容器、镜像、网络和本地卷的原设备人工核实。缺少引擎确认时可接受与原意图相符的现状，原操作成功标志仍为假。257 版 Linux 系统版在原引擎退出且可复读现场时，原设备也能按当前修订明确接受未变化或与预期不同的结果。直接监听和 systemd 套接字激活都验证了二次进程变化、外部改动和伪造结果拒绝。独立卷已支持宿主显式授权的插件驱动，以真实 Engine 和测试 VolumeDriver 验证元数据变更与回执恢复。263 版由隔离插件接入本地文件系统，实测两个容器先写后读和移除，重建插件并重启引擎后卷修订不变。260 版已用上传的归档独立构建镜像，实测固定本地基础镜像、Core 中断后按原号核验和未确认操作结案。263 版已实测多阶段本地基础镜像、阶段间复制、最终镜像核对和跨端接续构建。联网构建未支持。第三方插件及跨主机存储验证、现场不可读及缺少进程退出证据的未确认操作仍需处理。
  - SMB 39–40 版已验证 Linux 外部共享备注的停服写入与在线重载、真实 SMB3 访问、重载失败补偿和回执重查。185 版验证单共享只读切换、SMB3 认证写入与恢复只读。Windows 11 通过外部共享备注修改和恢复的原生 API 实测。Windows 11 另通过一次性 Helper 创建共享、切换 ACL 和 SMB 实际访问。280 轮在隔离系统版 Ubuntu 上实测桌面端和 Android 模拟器交接，原生 Samba 共享在 Core 与 Helper 停止时保持访问，空目录及新签名身份启动后重新发现外部共享，旧登录、旧回执和旧引用均不可用。194 轮使用实际 SQLite 创建收据验证读权限和读写权限下的托管备注变更与恢复。227 版 Windows 11 系统版已验证真实登录与服务管道、用户与服务目录核对、共享条件创建、备注、两次权限切换、回环 SMB 实际读写及两个会话间的控制权交接。Windows 移除定义因无法证明创建连续性被拒绝，显式清理组件仅可确认受管集合为空。非空归属、未决记录或引用不明时继续拒绝。
  - Firewall 已接入原生观察和评审。模块只获得 UFW 与 Windows 原生读取，Core 可通过 Helper 联系独立 UFW 或 Windows 控制台，已移除按序号写入和直接修改策略的指令。Ubuntu 已验证停用状态、隔离启用、重排拒绝和对端断连，Windows 已验证部分覆盖。261 版 Linux 系统版实测独立探测、单条 UFW 入站规则条件提交、真实 Core 监听端口断连及强制终止 Core 与 Helper 后的独立恢复和重启查回执。同包完成桌面 SDK 创建、Android 模拟器修改及移除、同号回执核对和旧控制端撤权。373 版 Linux 系统版通过独立开关接入单方向 UFW 默认策略，按两方向原值及完整评审复核，实测 allow 与 deny 双向转换及中断恢复。第 374 轮由桌面 SDK 提交、Android 模拟器改回，核对新旧控制权和双栈原生快照。375 版 Windows 系统版已验证独立控制台限定的单一来源入站 TCP 条件写入和中断恢复。376 版实测 Windows 系统版 Core 监听失联后的恢复，以及原账号删除后的独立回执复核。377 版由桌面 SDK 创建、Android 模拟器更新、桌面重新接管并删除，另验证创建后移除的成对事件与对端证据。[第 380 至 381 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-reject-381)已验 UFW 单条入站 TCP 主动拒绝及跨端接管。[388 版](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-default-reject-388)已验证默认策略主动拒绝、规则命中和回滚。[第 391 轮](RelaxKonOS.StatelessApplications.Acceptance.md#ufw-tablet-391)与[第 392 轮](RelaxKonOS.StatelessApplications.Acceptance.md#windows-tablet-392)补验了两种系统版的实体平板写入。Windows 物理断网、全局策略和防火墙启停仍待验。
  - FRPC 的 Linux 独立服务 IPC 与回环流量切换已验证。44 版已验证独立配置保留、平台显式选择 FRP 卸载与 Helper 中断重试。46 版已在 Linux 系统版验证管理员精确授权、原生观察、绑定、撤权与原隧道连续性。48 版系统服务已验限定回环 TCP 端口切换、失败补偿和 Core 强停后从 Helper 回执恢复。234 版 Windows 系统版已验证授权、缺失服务不返回实例、撤权和旧控制端拒绝。真实服务安装被 Defender 拦截。Windows SCM/ACL、非回环后端、Helper 交换中断电与客户端实机操作仍需补验。
  - 入站代理在确认运行摘要后复查订阅和凭据有效期，发布前再次校验候选授权。管理端与独立执行器共用发布锁和同一授权判定，见[入站代理设计](../applications/RelaxKonOS.ProxyServer.Design.md)。
  - Linux 系统版 19 的独立凭据执行器已在无 Core 的隔离环境通过到期、真实流量和回执核验。20 版通过独立授权目录拒绝旧业务状态及其到期索引。Windows 系统版 21 已验独立服务跨 Core 重启和卸载保护，22 已验停服期间解密重建索引并通过专用管道访问 Helper。65 版 Linux 系统版已验证独立服务经真实 Helper 执行受管 sing-box 到期发布，以及 Core 接回后的原回执和真实流量。237 版 Windows 系统版已验受管运行时到期发布、三次回环 TLS 握手和 Core 接回。269 版 Linux 与 Windows 系统版均已验四份凭据的实际转发、三次到期撤权和剩余授权继续转发。273 版已验不同密钥的目标安装拒绝旧副本，274 版在 Linux 系统版复验随附源密钥的旧副本，目标实例拒绝使用，Windows 系统版三次到期发布后均拒绝其他实例读取和调度。未验证独立物理机恢复，完整安装身份和授权头一起回退仍需外部撤销证据。25–27 版已验证普通镜像部署目录恢复、Mihomo 订阅定义重新绑定、Linux 系统版内置证书模块的停服续期。28 版已验证 PostgreSQL 18.7 停服自动备份、清单与操作编号一致、独立副本的数据和授权。112 版在同宿主第二个干净容器使用备份配置、数据和清单恢复测试行与授权。113 版已用独立文件系统验证原地恢复及未决事务重试，并拒绝叠加文件系统上的原地恢复。43 版已验证 Linux 系统版内置 Proxy 的停服订阅草稿刷新、授权撤回、并发修改保护和在线接回。130 版已验证 Linux 系统版当前证书的两份私钥恢复、续期换版和真实私有 CA 撤销后拒绝修复。136 版验证了 Linux 系统版离线恢复已有 ACME 账户密钥，原账户完成下一次续期。143 版已接入 Windows 系统版独立续期服务，已验证执行入口、安装器模拟及发布程序拒绝非服务调用。158 版已实测 Windows SCM 注册、停服期间独立完成一次空扫描、Core 接回后无重复执行。162 版已实测 Windows 系统版按注册表授权调度，停服期间处理未决订阅下载、撤权后人工核对、Core 接回及避免重放。163 版已实测 Windows 停服后授权写入补齐原回执、撤权后核对已替换草稿和 Core 接回去重。167 版 Windows 系统版实测通过加密来源解密、真实 HTTPS 下载、Mihomo 原生校验、离线与在线写入草稿，验证无效路由和程序摘要不匹配时保留旧稿。168 版 Windows 系统版在 Core 停止时完成私有 ACME 到期换发及回执写入。170 版通过 Windows Kestrel 实际监听器换发前后的 SNI 和默认握手。172 版同时验证绑定和默认选择的成功版本与修订一致。175 版实测 Core 停止时受管 Nginx 继续提供旧证书，Core 恢复后同一主进程重载，两个监听器均通过新证书握手。199 轮已验 Windows → Ubuntu PostgreSQL 18.7 限定普通表的加密转交和独立重启复查。210 版已验证 LinuxSystem → WindowsSystem 的自签证书转交、删除后阻止重放和两次 HTTPS 启动。211 轮使用同版 WindowsSystem 独立续期取得私有 ACME 新版本，已在 LinuxSystem 实测导入、授权部署和重启握手。246 版已接入已转交 ACME 叶证书的离线吊销同步，同一 Ubuntu 隔离环境内的两套独立宿主身份已验绑定撤下、索引修复和重启握手。LinuxSystem → WindowsSystem 已验私有 CA 吊销通知、重启后 SNI 与默认入口回退、保留证书阻止清空、显式移除后重新卸载。247 轮验证 WindowsSystem 停服换发后向 LinuxSystem 转交，再通过 Windows 控制端授权吊销。LinuxSystem 已验通知重放、旧包拒绝、保留文件与两个入口的重启握手。250 轮已验证 PostgreSQL 18 同工具版本的完整物理集群双向跨机恢复。仅恢复到新目录，旧账号停用和隔离启动由演练程序完成。253 轮 MySQL 8.4 在两个方向均验证独立清单复查、停机加密转交、源 UUID 与密钥隔离及两次启动，新配置下复核两库数据和授权。两类引擎均未验证受管实例自动接管和物理断电恢复。
  - 桌面和 Android 已接入订阅与部署定义的加密文件导出和恢复。桌面模拟文件选择与 Android 回环 HTTP 已验。SM-X510 已通过三类定义的系统文件选择器往返，网关使用合成数据。另用临时 ASP.NET Core 实例经局域网直连验证同一份订阅密文跨端恢复，密钥与主体均为测试专用。203 轮 SM-X510 直连同一 Windows 宿主的两套独立 Guardian Agent，通过生产接口加密导出和恢复，验证完整定义与停止状态。205 轮平板直连 Ubuntu 两套临时服务，部署定义加密恢复后核对原容器、两份修订、回滚和防误删。上述直连使用测试登录。[第 394 轮](RelaxKonOS.StatelessApplications.Acceptance.md#subscription-tablet-394)另用 Windows 与 Ubuntu 两种系统版的独立身份和密钥，在实体平板补验订阅定义跨主机恢复及再次导出。
  - Windows 系统版 182 已通过显式选择 Mihomo 的归属失败和重试、清空前台账变化阻断及原身份重装。208 版 Windows 系统版及 Linux 两种模式已核实空证书目录替换或模块台账原地改写使清空基准失效。275 版 Windows 系统版已验部署目录中的文件占用、清空失败回执、保留身份重装和重新清空。Windows 真实第三方组件移除、清理中途断电、最后两个身份文件删除期间的中断、个人版失败重试仍待验。LinuxSystem 已实测 148 升级至 181、清空、保留与重装，隔离启动还验证清空被拒后的原身份重装。263 版 LinuxUser 复验保留重装与清空后外置密钥和加密书签恢复。LinuxSystem 复验保留 Guardian 时两种卸载和运行中接回。两种模式均复验 12 类 Docker 未决操作阻止清空。LinuxUser 已实测 178 版书签和 Guardian 定义跨清空恢复。LinuxUser 14 已实测保留运行中的独立 Guardian。LinuxSystem 50 已验证保留和清空两种卸载后的 Guardian 持续运行与重装交接。WindowsSystem 158 已实测独立 Guardian 的保留、监护撤销与同版本交接，保留及清空平台数据两种模式下进程均连续。
  - Tailscale 已在 23 版切换状态读取，Ubuntu 验证通过，桌面和 Android 已同步读取契约。30 版 HTTP 与 31 版模块的控制和登录只接受评审计划，Ubuntu 已验证拒绝缺少独立控制台的操作与旧格式请求。384 和 385 版已补清空及模块停用检查。真实设备写入与浏览器交接仍待完成。Docker 管理模块已通过正式路由清单检查，未注册旧直接写入入口。该检查不覆盖其他领域对引擎的内部调用。
