# RelaxKonOS Firewall

> 状态：**原生读取和评审已接入。Linux 可通过独立控制台执行单条 UFW 规则及单方向默认策略变更。Windows 系统版可通过独立控制台管理受限入站规则。防火墙启停和 Windows 全局策略仍阻断**。

Firewall 已接入官方模块 `relaxkonos.firewall`，默认启用。受控 Server 配置设置 `Modules:Firewall:Enabled=false` 并重启后，`IUfwObservation`、`IWindowsFirewallObservation`、`/api/v1.0/firewall/*` 路由与 `server.firewall` 能力一并消失，桌面端因此在这台 Server 上阻止打开该应用。切换前由 Core 只读核对规则与策略共用的未决标记。未决操作、孤立日志文件、已迁移但缺表或无法读取的操作记录会阻止停用启动。主库迁移记录和已启用的规则台账必须是名称与迁移定义一致的 SQLite 普通表。视图、虚拟表或名称大小写变化会阻止停用。模块清单也报告此阻断。首次启动没有数据库时不创建文件，已结案的记录不阻止停用。该开关不移除发布包中的代码，也不会卸载、停用或回滚宿主防火墙的现有规则与策略；需要修改宿主防火墙时必须使用应用内的显式操作与提权流程。详见[模块设计实施记录](../architecture/RelaxKonOS.ModulesAndExtensions.Design.md#firewall-与-system-performance-迁移2026-10-28)。

## P3-02 原生观察

Linux 执行模块的 [IUfwObservation](../../Shared/RelaxKonOS.ServerModule.Firewall.Contracts/IUfwObservation.cs) 提供原生规则读取。通过原有 UfwStatus 端口，依次读取 verbose、numbered、numbered、verbose，比较两次策略和两次有序清单。停用返回 Inactive，读失败返回 Unavailable，两轮不同返回 Changed，缺默认策略、未识别行或编号不连续返回 Partial。仅完整观察携带内部摘要。摘要覆盖注释与顺序，应用不接收原始输出和注释。

每条物理规则单独保留显示编号、方向、动作、地址族、接口、源目标、端口与协议。等价地址归一后标记语义重复项。IPv4 与 IPv6 不因相邻而合并。两轮相同不能排除中途变化后恢复，显示编号、重复标记及内部摘要均不授予写权限。

Windows 从 IWindowsFirewallObservation 经 WindowsObserveRules 端口发出固定的 FirewallObserveWindowsRules 请求。Helper [本机 CIM 读取器](../../RelaxKonOS.PrivilegedHelper/WindowsFirewallObservation.cs) 仅访问本机 root/StandardCimv2 的预定义表。读取规则与配置文件的策略值，按 InstanceID 关联应用、服务、端口、地址、接口及接口类型。显示名仅作展示，控制字符导致该字段缺失。同名规则逐条保留。原生 ID 重复时不关联过滤条件，单表重复匹配也不任选一条。返回的 ReadFilters 标识成功读取的表，过滤条件为 null 时不能推断为不受限制。策略来源字段按提供程序原值保留，不能据此断言本地规则一定生效或可修改。

针对端口、地址和接口别名，只有唯一匹配到过滤器且相应 CIM 属性确认为字符串数组时，Helper 才按 Windows NetSecurity 的显示方式把原生空值投影为 `Any`。零长度数组、类型不符、空白元素、读取失败或关联不唯一不能据此获得修订。存在远端动态关键字或无法确认该字段时，不把静态地址当作完整范围。传输中的过滤器缺失仍表示未知。原生否定标志为空时通常保留未知，规则不可编辑。对独立控制台限定的本机规则，Helper 仅在本地持久存储的完整 v2.33 规则值和六类原生过滤器共同证明正向匹配时才能确认取反为 false。要求原生名称属于专用 GUID 命名空间、单一 IPv4 来源、入站 TCP 非特权单端口、全部配置文件、无额外条件。未知格式、额外字段、显式取反、重复身份、缺失或冲突的过滤器均不能借此取得可编辑范围。应用与服务范围分别使用 `application`、`service`。未匹配到过滤器时对应值为 null，不能取得完整修订。已匹配时仅公开 `restricted` 和 `negated`。前者表示应用路径、包或服务名是否受限，后者取 true、false 或 null。两项均须明确为不受限且不取反，才允许继续核查其他可编辑条件。任何 ICMP 类型限定均不能由当前端口编辑器表示。程序路径、包名及服务名不进入客户端。规则集合可以有修订，同时配置文件因默认动作未配置而没有策略修订。两者均不表示已授权执行。

Windows 网络配置文件按 `MSFT_NetFirewallProfile.Name` 识别域、专用和公用网络。配置文件的 `Enabled` 值 0 表示关闭，1 表示启用，2 表示未配置。未配置和无法识别的值在公开观察中返回空值，不能用于策略审批。单条规则的 `Enabled` 使用独立的原生枚举。配置文件的默认动作未配置时同样保留空值，不推断流量实际放行或拦截。

此操作仅供内部证据采集。单表上限 16384 条，原生响应编码前不超过 8 MiB。规则主表失败时报告不可用，其他表不可读时保留规则并标注缺口。宿主不接受附加写入字段，模块拒绝重复字段、缺字段或来源标志矛盾的响应。涉及 Helper、Core 及共享契约，后续设备验证须部署匹配构建，单独更新执行模块不能覆盖这条链路。

### 模块与 Helper

模块直接实现 Linux 和 Windows 原生快照读取，Core 仅向执行模块提供两个观察指令。UFW 的编号只供显示和变更检测。旧的 COM 清单、规则合并投影、按序号编辑与策略直写均已移除。缺少权限、过滤器不完整、读取期间发生变化和停用状态分别按原生证据报告。任何观察结果都不会直接触发写入。升级时须同步发布共享协议、Core、Helper 和执行模块。

### 生产 HTTP 与 SDK

正式宿主使用 AddFirewallObservation 和 MapFirewallObservation 注册模块代理和 GET /api/v1.0/firewall/rules。请求不带参数。宿主选定平台与连接代次，读取前后核实授权，Windows 在两轮之间再核实。返回 FirewallRuleSet，禁止缓存。无登录、权限不足或当前连接失效时拒绝请求，不提供按行号修改或删除的路由。

桌面通过 IServerFirewallObservation.ObserveRulesAsync 获取这份快照。ServerFirewallObservationCapability 绑定窗口生命周期、服务器连接及 server.firewall.read 权限修订，不要求管理授权。仅接受目标响应对象，不解析规则数组，不自动提权或重试。

跨端验收使用 [ufw clients 隔离场景](../../Tests/Server/ufw-systemd-live.py) 和 [交接驱动](../../Tests/Server/drive_nginx_handoff.py)。桌面 SDK 与移动端各自重新观察原生规则和评审，不能共用评审票或跨设备读取回执。交接后保留观察权限的原客户端仍可读取规则，失去提交与回执权限。移动端校验要求见 [Android 验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。

Windows 系统版的[直连交接驱动](../../Tests/Server/windows_firewall_handoff.py)仅用于独立验收机。需要通过 SSH 核对主机，在局域网部署带本机 IP 证书的自签 HTTPS 测试安装，将同版本 [WindowsSmbServiceAcceptance.ps1](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 存入远端独立目录，预先编译 `Tests/Client/RelaxKonOS.WindowPreviews.Tests` 的 Debug 版本，并按 [Android 验证说明](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md) 准备独立模拟器。由可信渠道读取本次安装的叶证书 SHA-256 大写十六进制指纹。在仓库根目录执行以下命令，将占位符替换成测试环境的值。

```text
python Tests/Server/windows_firewall_handoff.py --config <ssh-config> --ssh-host <alias> --installation <rki-id> --staging <remote-directory> --ip <private-ipv4> --port <https-port> --pin <certificate-sha256> --device <emulator-serial>
```

驱动检查远端地址和脚本摘要，使用有到期时间的临时本地管理员。两端按同一顺序核对动作、方向、协议、本地与远端地址及端口、接口别名，以及应用与服务的限制与否定标志。凭据由驱动生成，无需传入密码。登录使用真实客户端和本机 Windows 身份，按两次交接检查旧会话与旧连接。结束后检查 Core 未重启及账号与配置文件已移除。保留测试安装供后续验收。未验证实际规则变更或流量。

### 规则变更预览

IServerFirewallObservation.PreviewRuleChangeAsync 调用 POST /api/v1.0/firewall/rules/preview。仅 controller 可预览，桌面端同时检查 server.firewall.read 与 server.firewall.manage 及其授权修订。此请求不申请宿主提权，不修改规则。输入为 [FirewallRuleChange](../../Shared/RelaxKonOS.Protocol/Firewall/FirewallRuleChange.cs)。

| 意图 | 必要字段 | 禁止字段 |
| --- | --- | --- |
| Create | expectedRuleSetRevision、desired | ruleRef、expectedRevision |
| Update | expectedRuleSetRevision、ruleRef、expectedRevision、desired | 显示序号、客户端安全断言 |
| Remove | expectedRuleSetRevision、ruleRef、expectedRevision | desired |

desired 仅含动作、方向、协议、源地址、目标地址和端口。仅接受明确地址、规范网络前缀或 any，端口须符合协议。格式错误返回 400，缺少修订返回 428，引用、集合或评审失效返回 409。成功响应返回原意图、受影响的脱敏规则及阻断原因。创建时受影响的原规则为空。双栈关联要求宿主提供伴随规则引用，另行检查两个地址族及其余范围，不根据相邻位置推断。更新 UFW 时，显式源或目标地址必须适用于全部受影响的地址族。双栈关联更新只接受两端均为 any。UFW 对同方向、协议、源、目标和端口的新增请求返回 rule_collision，即使目标动作不同也阻断。更新仅排除当前目标及经核实的伴随规则，不能用重叠插入替代原规则的变更。存在阻断原因时不签发 reviewId 或 expiresAt。

[宿主评审](../../RelaxKonOS.Server/Firewall/FirewallRuleReview.cs) 在检查依赖前后核对集合。策略管理、不能完整表达的范围、冲突、共享引用、无法证明条件写入、管理连接不明、缺独立控制台或恢复依据均阻断。宿主要求所有规则变更具备独立恢复路径。评审最长两分钟，受证据期限限制。再次验证时核对原意图、连接代次、集合、目标、关联、引用、管理通道和恢复证据，不续期。Linux 受限路径在 HostGlobal 复核引用，并在 UFW 锁内再次检查安装引用及原生状态。

### 自动规则归属与引用

[FirewallReferenceLedger](../../RelaxKonOS.Server/Firewall/FirewallReferenceLedger.cs) 使用 HostGlobal 迁移 27 的 firewall_rule_responsibilities。此表只记录部署责任，不参与 GET 观察。绑定键取自主机、平台、策略范围和原生身份。应用与安装实例共同标识引用方。创建回执、发起方、原值、写后状态、当前引用集合、漂移标志和代次受数据保护。插入不覆盖已有记录，后续变更按原回执与上一代次比较更新。

- 新建要求宿主提供与回执对应的独立创建凭据。复用要求前后状态相同。已有外部规则即使被复用和释放，也不产生自动删除权限。
- 平台清空预检要求责任台账是名称准确的普通表。任何一行均触发 `retained=firewall.responsibilities`，包括待核实的漂移、复用和已释放最后一个引用但仍保留创建凭据的记录。检查只判断记录存在性，既不解密凭据，也不改变原生规则。当前没有自动销毁这些证据的入口，需选择保留平台数据卸载。此项独立于操作回执结案和安装器的端口放行责任。
- 释放预览只读。实际释放只更新引用关系。仍有引用、对象缺失、已发生漂移、非引用方或未登记时，不提出删除。只有新建规则最后一个引用释放并核对原生状态后，才可进入移除评审。新引用或代次变化会使旧计划失效，移除前仍需持锁复核。
- 显式变更评审在同一只读事务中检查目标与关联规则。外部来源覆盖缺失、发现引用、创建凭据丢失、记录漂移或无法解密时阻断。引用增加后再释放也会改变修订，旧评审不能复用。
- [Linux 系统版安装器](../../deployment/launcher/src/linux/actions.inc.sh)在 Core 启动前后都能独立运行。它将 Server TCP 放行规则的部署责任记在宿主 root 专有的 `/etc/relaxkonos/ufw-server.json`，按端口和安装 ID 集合去重。该文件独立于 HostGlobal。普通卸载、清空平台数据和停用模块都不释放引用。安装器不会向 Core 写入受保护记录。应用评审仍缺少部署台账覆盖，不能据此放行。
- UFW 使用发行版 Python 前端的原生锁和结构化规则。安装器核对活动状态、地址族、入站 TCP 规则及内核链中的精确匹配数。已有放行只记复用，拒绝或日志策略冲突时停止。新建前先原子写入创建方、随机凭据、预期修订和阶段，完成后重新读取。只有明确请求移除、最后一个引用、凭据和双栈状态相符时才按规则内容删除。回执丢失时只按完整写后事实核销。缺失已登记对象或外部改写需现场检查。历史注释、端口或序号不能证明归属。
- 255 版双栈派发前在独立会话启动恢复子进程。写入者持锁等候就绪。管道意外关闭后子进程重新获取 UFW 原生锁，复核落盘记录、策略摘要、两族有序规则和两条内核输入链。只有写前状态或精确的 IPv4 中间态才可清除未决记录。中间态按原内容撤回新增或按原位置恢复删除，再复读校验。两族都已写完时留给下次显式请求核对。非预期变化、恢复进程同时退出、整机重启或原生工具内部中断都可能留下部分规则和未决记录。此保护范围限于安装器的双栈放行，不能证明管理通道连通。
- 256 版[Windows 系统模式](../../deployment/launcher/src/windows/actions.inc.ps1)为 TCP 端口新建随机名称和独立描述凭据的本地规则。在 64 位 `HKLM\SOFTWARE\RelaxKonOS.Server.Firewall` 中按端口保存创建者、引用方、网络配置、阶段及本地 PersistentStore 原生定义摘要。检查记录键的所有者与写权限，仅信任本机管理员组和 SYSTEM。策略由 NetSecurity 管理，Rules 注册表值仅读取。相同安装重复申请不增加引用。不同配置、过滤器变化、凭据缺失或 creating 未决均拒绝操作。只有显式移除且没有其他引用时才核对原生对象后释放。removing 阶段对象已消失时可核销。分组、显示名或旧名称均不授予修改和移除权限。
- 从第 365 轮起，系统版在复用、释放和最后删除前重新核对本地规则的网络配置、启用状态、方向、动作、TCP 本地端口及完整原生摘要。只接受部署器写出的紧凑 JSON 字符串和规范字段类型，拒绝重复键。释放前检查端口记录是否重复指向同一原生对象。写入前后及核销前比对台账原文。已有 removing 记录仍能查到原生对象时停止，避免重复删除。
- 部署锁只排除并发安装器，Windows 在核对和移除之间不能排除第三方同时改写。上述行为不提供规则对实际流量生效的证明。个人版的专属 Helper 仍按用户 SID 管理，未共用系统版台账。firewalld、nftables 与 iptables 的部署记录未与 UFW 或 HostGlobal 共用。跨后端切换须分别核对。

### 条件执行和中断恢复

[ReviewedFirewallDeployment](../../RelaxKonOS.Server/Firewall/ReviewedFirewallDeployment.cs) 通过宿主接口接入规则执行器。HostGlobal 迁移 28 的 firewall_rule_operations 记录受保护的准备计划和阶段历史。按主机、主体、工作区、设备、应用和平台限制回执读取。原连接断开后，同一归属可重新授权查询。相同操作号和意图只读原回执，换意图或换号复用同一评审被拒绝。

- 先复验评审与授权，受限端准备密封的原生恢复依据。提交 Prepared 后，占用该主机唯一未决槽位，冻结自动规则引用变更。再次核验目标、集合、依赖和提权。准备阶段失败记 NotDispatched。
- 先持久化 Dispatching，再进入原生条件写入。受限端必须在原生锁内比较当前状态，不能保证时拒绝。回执绑定操作号、恢复修订和原生修订。无可信回执保持 Unconfirmed。写后读取与预期一致且允许、拒绝、管理通道三类检查均通过，才能记 Verified。
- 检查失败且当前值仍匹配预期写后值时，先记录 Restoring，再由受限端条件恢复。原值和三类检查复验通过才记 Restored，不能确认时保留 RecoveryRequired 并阻断后续变更。查询可核对受保护历史和受限端回执，不能派发写入或补偿。若独立执行器在 Core 记录写入确认前已恢复，先按操作号、恢复修订和原值核对证据，持久记录 Restoring 后复检三条通路。进入恢复流程后，旧的写入确认不能再使操作转为 Verified。
- 跨进程互斥按操作号区分存活执行者和中断任务，域名与 Compose 分离。单独测试命令为 Server.Tests --firewall-reviewed-recovery-only。规则删除、防火墙停用、默认策略变更各覆盖预备、派发、写后未记回执、原生回执已落盘、独立恢复早于 Core 确认、提交、恢复中、恢复已落盘八个中断点。测试进程使用临时数据库和文件模拟原生效果，未执行系统命令或探测真实连通性。Linux 设备验收另见逐项记录。

### Windows 系统版独立控制台

在受控维护窗口内，管理员可为 Core 服务设置 `Firewall__WindowsGuard__Enabled=true` 并重启。默认关闭。需要配套的 Core、协议和 LocalSystem Helper，模块仍只能观察。主机仅有一个活跃配置文件，已启用防火墙并默认拒绝入站。先确认另有可用的救援通路，暂停其他规则、安装器和组策略写入。

1. 在可信独立对端与服务器管理员之间建立经认证的双向标准流，双方分别执行以下程序。命令行使用相同的九个位置参数。标准输出只传挑战及答复，诊断走标准错误。对端使用对应发布源码中的 [Python 程序](../../RelaxKonOS.PrivilegedHelper/windows_firewall_peer.py)，不在服务器安装包中运行。
   ```text
   privileged-helper\RelaxKonOS.PrivilegedHelper.exe --windows-firewall-guard <id> <source> <server> <allowed> <denied> <management> <target> <before> <after>
   python3 -I -u windows_firewall_peer.py <id> <source> <server> <allowed> <denied> <management> <target> <before> <after>
   ```
2. 新建时生成非零 GUID，使用 32 位小写十六进制。后续更新和删除使用原 ID。source 为对端单一 IPv4，server 为目标主机 IPv4。四个 TCP 端口必须各异且预先有监听，分别用于放行、拒绝、管理和目标探测。目标为 1024 至 65535。前后动作从 `absent`、`allow`、`deny` 中选不同值。只接受全部配置文件上的专用入站规则 `RelaxKonOS-Rule-<id>`，拒绝接管其他规则。
3. 用当前控制端读取规则，选定对应资源和修订，执行预览、精确提权和提交。每次变更单独启动控制台，五分钟内使用。Core 按主体、设备及代次核对资源身份。Helper 通过限本机的受控管道转交操作阶段、操作号、摘要及期限，不能向控制台指定程序、路径或规则内容。
4. [原生执行进程](../../RelaxKonOS.PrivilegedHelper/WindowsFirewallTransaction.cs)在互斥锁内核对本机规则集、目标原值和过滤器、有效策略及部署器引用。写后核对预测值和对端流量。控制台中断或确认超时时，存活的执行进程只能在现场仍完全匹配时撤销写入。原生回执独立保存在受限的 `HKLM\SOFTWARE\RelaxKonOS.Firewall.Guard`，内容为操作号、摘要和结果。平台卸载不回收手工规则及该回执。若 Core 回执未确认，按原参数重启控制台和对端，使用原操作号查询。

互斥锁不能排除外部并发写入。未知规则格式或现场漂移会阻止执行或恢复。断电、执行进程和控制台同时退出、系统命令挂起可能需要人工处理。此路径不支持全局策略或防火墙启停。

#### 原账号无法再登录时核对独立恢复

正常中断后先用原账号和原设备重新登录，按原操作号查询。若账号已删除，其他用户仍无权读取其回执。系统管理员可在 Windows 系统版上复核已经由独立进程恢复的单笔规则操作。

1. 保留操作 GUID、规则 GUID、原始控制台参数和对端。还原原检查所需的网络条件，按原参数启动独立控制台和对端。原值、规则集合、配置文件、引用或探测条件无法核实时，保持未决。
2. 在已启用 WindowsGuard 的 Core 服务上临时设置 `Firewall__WindowsGuard__RecheckRestoredOperation` 为带连字符的操作 GUID。重启 Core。每次启动只在监听就绪后检查一次。完成该次启动后移除这一设置，避免下次启动重复请求。
3. 查看 Core 的 `Confirmed independent firewall restoration` 结果。只有受保护的未决记录、独立 Restored 回执、操作号、恢复修订、完整写前修订和重新探测的放行、拒绝、管理通路全部一致，才会写入恢复阶段并结案。没有符合条件的回执或复核失败均保留原保护。此路径不能执行写入或补偿，不能通过 HTTP 触发，不向新账号转移操作或回执读取权。

#### 新建规则超时后核验原生移除事件

Windows 原生命令可能在客户端超时后写入。控制台等待有上限，独立执行进程继续持有互斥锁直到 NetSecurity 命令实际退出。若控制台已关闭确认管道，进程只能在完整写后值仍匹配时恢复原值。命令挂起期间不得重试写入。

若原生回执仍为 `Unknown`，常规查询继续保留未决状态。仅在新建的专用规则已移除、管理人员已独立核实现场时，支持以下只读核对。

1. 核对原操作号、原规则 GUID、来源、服务器、四个端口和动作。原配置必须为 `absent`，此前的事务进程及 Windows PowerShell 已退出。恢复相同探测环境，按原参数重开独立对端。在管理员控制台原命令末尾追加 `--verify-removal <带连字符的操作号>`。该模式只响应选中操作的回执和复核请求，不能签发评审、写入或回滚。
2. 按上一节临时指定同一操作号并重启 Core。控制台要求受保护原生回执的操作号、参数摘要和恢复修订匹配。Windows 防火墙日志中该 GUID 必须恰有一次创建与一次删除，事件 2097 与 2052 顺序、名称、动作、协议及范围均需匹配。Core 还核对创建时刻不早于受保护台账的派发时间。缺失、重复、乱序、命令尚未结束或任何不确定状态均保留未决。
3. 只有两次原生检查均与写前修订相同、事件记录未变且对端重新核对放行、拒绝及管理通路通过，才会按已恢复的现场结案。此操作不改写原生 `Unknown` 记录，不推断哪个进程删除了规则。更新、删除、策略操作和无法核实历史的规则不适用。

自动化复核需分别运行 Server.Tests 的 `--host-storage-only`、`--observations-only` 和 `--firewall-reviewed-recovery-only`。台账测试验证事件时序、写前修订、管理通路及仅结案一次，观察测试验证授权和读接口，中断测试验证各阶段进程退出后的处理。

### Linux 独立控制台

在系统版配置 `Firewall__UfwGuard__Enabled=true` 并重启 Core。默认关闭。使用同版 Helper 发布目录下的 [ufw_guard.py](../../RelaxKonOS.PrivilegedHelper/ufw_guard.py)。要求 Ubuntu 的系统 Python、UFW 和 iptables，UFW 已启用，默认拒绝入站。操作员须独立核实管理服务、允许服务和预期被拦截的服务均正常监听。只支持单 IPv4 源到任意本地地址的入站 TCP 单端口，动作可从 `absent`、`allow`、`deny`、`reject` 之一变为另一个。更新只改动作。带注释、接口限定、重复或受安装引用保护的目标不授权。

操作员在独立于被测网络的可信控制通道上双向连接以下两个进程的标准输入输出。禁止终端回显及混入日志。guard 在目标系统以 root 运行，peer 在使用指定源地址的独立探测机运行。两端预置同一份参数。以下示例中的地址和端口仅用于隔离网络。

```sh
/usr/bin/python3 -I -u ufw_guard.py guard 192.0.2.2 192.0.2.1 18181 18182 18183 18185 absent allow
/usr/bin/python3 -I -u ufw_guard.py peer  192.0.2.2 192.0.2.1 18181 18182 18183 18185 absent allow
```

- 参数依次为角色、源、目标主机、允许端口、拒绝端口、管理端口、变更端口、原动作、目标动作。前三个探测端口必须互异。每轮使用随机挑战重新建连，只有超时可计为丢弃。TCP 结果只证明该探测点的端口可达性，不验证服务身份。控制通道的独立性由部署者负责。
- `deny` 要求目标 TCP 连接超时。`reject` 要求 Ubuntu UFW 使用 `REJECT --reject-with tcp-reset`，对端收到连接被拒绝，同时 `iptables-save -c -t filter` 中唯一匹配的目标规则包计数恰好增加 1。只有拒绝信号不足以排除监听已经关闭或被其他规则提前拦截。计数不明、计数回退或并发流量造成额外命中时检查不通过。请选择来源固定且没有其他请求的探测时段。此检查不清零计数，也不会把持续变化的计数写入规则修订。
- 一个控制台实例仅允许五分钟内执行一次批准的变更。Core 还必须通过常规评审和专属提权。Helper 与 guard 互验 Unix 对端为 root。请求只允许阶段、操作号、恢复摘要及执行期限。安装器引用文件存在时检查目标端口占用和未决引用。原生比较覆盖 UFW 有序规则、默认状态及用户入站链。UFW 锁只协调使用同一锁的写方，存在直接写内核链的其他控制器时不要启用。
- 保持两端运行至确认终态。guard 在写后独立探测，失败时只在当前状态完整匹配预期时恢复，并保留 root 专用回执于 `/var/lib/relaxkonos-ufw`。Core 从加密台账核对操作归属、恢复摘要、原生修订和新探测结果。guard 重启后，相同配置可读取原回执和复查，不能重放旧授权。guard 每次写入前会派生一个仅用于本次恢复的进程。它保留独立控制台的占用锁，不持有 Helper 连接、公开监听套接字或探测通道。恢复进程无法启动时拒绝派发。
- 写入开始后，若连接检查失败或 guard 在持久确认前退出，恢复进程只在 UFW 锁内复核全部写后状态、安装引用与原未决回执的文件身份和内容后才恢复。回执替换、链接、权限放宽或规则漂移会阻止恢复。已写入成功回执后不能据此再次变更。恢复进程不重放申请，也不签发新授权。
- 原控制台消失后，使用相同配置重新启动 guard 和 peer，再通过原操作号查询。新控制台须核实原生修订和三条通路，才能从未确认变为已恢复。若两个控制台进程一起终止、宿主掉电、进程一直挂起或原生状态无法确认，仍可能保留未决记录。请在独立控制台核实，勿删除回执来解除阻断。

### 提交及回执

- ApplyRuleChangeAsync 向 POST /api/v1.0/firewall/rules/apply 提交 operationId、原始 change 和 reviewId。桌面仅接受本连接、本权限修订下取得的评审实例，尝试提交后不能重复使用。专用 FirewallRuleApply 提权目标为 firewall:rule: 后接操作号（N 格式）、换行和 reviewId 拼接后的 SHA-256 大写十六进制摘要。提权返回后再次核对授权及有效期。明确未发送时抛出 FirewallNotSubmittedException，发送后异常不得自动重试。
- GetOperationAsync 使用 GET /api/v1.0/firewall/operations/{operationId}。两个端点都验证 controller、当前连接和操作归属。同号同意图重放及查询无需再次提权。规则和策略均允许在执行器缺失时读取已有加密回执，相同请求重放只读原记录，未决状态保持不变。新操作缺少执行器时返回 503。404 和 firewall.receipt_unknown 表示无可用回执，不能推定没有执行。响应不缓存，仅包括操作号、阶段、时间以及可用的允许、拒绝和管理路径核验结果。Verified 和 Restored 必须携带三项通过的检查。原生修订、恢复凭据和内部审计历史不外发。

### 启停和默认策略评审

[FirewallPolicyReview](../../RelaxKonOS.Server/Firewall/FirewallPolicyReview.cs) 将 SetEnabled 与 SetDefaults 分开授权，禁止混合参数。评审从同一轮原生观察取得规则集合修订和策略原值。UFW 停用时保留停用事实，因规则不可见而阻断远程启用。Windows 保留三个配置文件各自的值，拒绝未知、排除接口或受限配置。原始 CIM 信息仅供宿主使用。

宿主检查本地管理权、条件写入、管理路径、独立控制台、恢复依据和不同的允许与拒绝探测目标。再次读取集合、复核权限后签发最长两分钟的评审凭据。重新验证不能延长原有效期。策略评审和单条规则评审使用不同的保护用途。Linux 系统版在独立控制台开启并且配置受支持时可提供默认策略证据。评审通过不代表已经验证写后连通性。

[策略协议](../../Shared/RelaxKonOS.Protocol/Firewall/FirewallPolicyContracts.cs) 使用 FirewallSetEnabled 和 FirewallSetDefaults 两种提升能力，目标前缀分别为 `firewall:enabled:` 与 `firewall:defaults:`，摘要算法与规则操作一致。三种操作均需显式申请本次评审对应的目标。系统管理员和已验证会话可在申请时复用身份，执行时仍检查目标及其授权来源。自动授权依赖当前系统管理员资格，记忆授权依赖当前会话中的验证记录。

[策略执行](../../RelaxKonOS.Server/Firewall/ReviewedFirewallDeployment.cs) 与规则执行共用 HostGlobal 的 firewall_rule_operations 唯一未决约束和状态机。二者使用独立的宿主执行器类型、所有者摘要和保护用途。策略请求按变更及评审凭据去重，换操作号不能复用评审。预备后再次核准权限和修订。回执丢失时仅查询原操作，管理路径或允许、拒绝探测失败时只对匹配预期写后修订的现场尝试条件恢复。

### Linux 系统版的 UFW 默认策略

单独配置 `Firewall__UfwDefaultsGuard__Enabled=true` 并重启 Core。此开关默认关闭，与单条规则的开关独立。策略和规则共用独立控制台占用锁，彼此的审批不能互用。使用上述带外双向通道和同版脚本。下面的隔离网络示例将入站默认拒绝改成允许，出站保持允许。改变默认策略会影响所有没有匹配规则的连接，操作前须逐项核对暴露的服务和管理路径。

```sh
/usr/bin/python3 -I -u ufw_guard.py defaults-guard 192.0.2.2 192.0.2.1 18181 18182 18183 18185 deny allow incoming allow
/usr/bin/python3 -I -u ufw_guard.py defaults-peer  192.0.2.2 192.0.2.1 18181 18182 18183 18185 deny allow incoming allow
```

- 最后两个参数是变更方向 `incoming` 或 `outgoing` 和另一方向的原动作。两端均需明确填入原值和目标值。每次只改一个方向，原值和目标值可从 `allow`、`deny`、`reject` 中选不同值。前三个端口仍从对端探测，第四个端口必须与前三个不同且不命中显式规则。入站时它在主机监听，出站时在对端监听。操作员须独立确认监听正常，探测覆盖指定 IPv4 路径。
- 仅在 UFW 独占管理、启用双栈、iptables-nft、日志 low、转发 DROP、默认钩子和前后规则及受支持的配置文件格式下启用。监护进程要求配置目录由 root 管理，文件为 root 所有的单链接普通文件，无扩展属性，权限为 0600、0640 或 0644。存在安装器引用、应用规则责任记录、非标准链布局、未知策略或不匹配的现场时阻断。不能与直接改写内核、配置或其他防火墙控制器并用。
- 默认 `reject` 的配置值为 `REJECT`。内核内置链策略必须为 `DROP`，同时核对对应方向的 `reject` 和 `skip-to-policy` 链。IPv4 应使用 `icmp-port-unreachable`，IPv6 应使用 `icmp6-port-unreachable`。IPv4 目标连接须被主动拒绝，且对应方向的默认拒绝链包计数只能增加 1。若有显式规则提前拒绝、计数不明或额外命中，检查失败。请在无其他默认拒绝流量的时段评审和执行。
- 评审绑定双方向原值、原生状态、探测端点、控制台与恢复摘要。监护进程持 UFW 锁依次原子替换默认配置及两个地址族有变化的用户规则文件，仅更新所选方向的标准日志项。`deny` 与 `reject` 使用相同日志，互换时跳过未变化的文件。随后经 `iptables-restore` 和 `ip6tables-restore` 的 `--noflush` 模式分别提交对应默认动作、跳转、跟踪及日志规则。其间保持 UFW 启用，不重载其他规则。每步均回读配置和两套 filter 表，顺序与其他规则都须匹配预测值。
- 五步之间没有跨文件或跨地址族事务。仅仍持原未决回执的独立恢复进程可从完全匹配某一步的现场逆序恢复。事后恢复须匹配完整写后状态。断电、两个进程一起退出、外部漂移均可能需要人工复核，不能将上述保护视为整机故障恢复。UFW 启停及 Windows 全局策略仍不开放。

### 策略 HTTP 接口

- GET `/api/v1.0/firewall/policy` 返回观察摘要、策略修订、配置列表和 CanReview。观察者可读，控制端仅在集合完整且策略可表达时可发起评审。UFW 停用时保留停用事实。Windows 只输出 domain、private、public 或 unknown，不传原生 ID、排除接口及宿主证据。不能识别或受限的配置不发写修订。
- POST `/api/v1.0/firewall/policy/preview` 提交 action、expectedRevision 和对应的 enabled 或 incoming、outgoing。响应回显原始意图和脱敏原值，阻断时不含有效凭据。调用端不能提交恢复方案。
- POST `/api/v1.0/firewall/policy/apply` 提交 operationId、change、reviewId。GET `/api/v1.0/firewall/policy/operations/{operationId}` 只查询策略回执。两者及预览均要求控制权限，首次执行另需目标匹配的提升授权。丢失应答后只查询原操作号。

桌面 SDK 的 IServerFirewallObservation 提供 ObservePolicyAsync、PreviewPolicyAsync、ApplyPolicyAsync 和 GetPolicyOperationAsync。审批仅接受当前连接中取得的评审对象，按读写权限修订绑定。提权前消费该对象，提权后重查权限和期限。过期或未发送时须重新预览，发送后状态未知时用原操作号查询策略回执。规则和策略使用各自的查询路由。

### 桌面界面

[FirewallObservationView](../../Applications/RelaxKonOS.App.Firewall/Views/FirewallObservationView.axaml) 为内置应用入口。UFW 列出物理编号、地址族、接口、源目标、端口和方向。Windows 显示策略来源类型、规则启用状态、网络配置文件、本地和远端范围、接口及程序或服务限制提示。部分结果列出缺失来源，缺少的端口和地址按未知显示。只有完整且无规则的结果使用空列表提示。停用的 UFW 和跨轮变化分别提示。

刷新仅按相同作用域内非歧义的 ResourceKey 恢复选择。重复项、已消失的引用不续选。读取失败清空数据，切换连接或移除视图时退役当前模型。中英日文案随系统语言刷新。

控制端按服务端授权显示创建、修改和删除操作。预览绑定规则引用和集合修订，逐项列出关联影响，包括双栈规则。修改草稿或预览过期后须重新预览并勾选确认。提交结果未知时保留操作号并阻止重复提交，重新打开后可输入操作号查询回执。查询只发 GET。

策略页按需读取，分别显示 UFW 或 Windows 各网络配置的启停状态及入站、出站默认动作。不同配置值不一致时，下拉框留空，必须明确选择。启停草稿不携带默认动作。预览逐项对比原值及变化，原值不一致、编辑、到期或连接失效均使确认失效。停用 UFW 缺少规则依据时只读。规则与策略页面共用未决操作限制，未确认结果时只能查询当前类型的回执。重新打开后需先进入对应页面再输入操作号。

### 规则引用及集合修订

宿主通过 [FirewallRuleObservation](../../RelaxKonOS.Server/Firewall/FirewallRuleObservation.cs) 将两端结果投影为 [FirewallRuleSet](../../Shared/RelaxKonOS.Protocol/Firewall/FirewallRuleSet.cs)。FirewallRead 仅接受已认证的 observer 或 controller，ObservationScope 还要求宿主提供 Firewall 特性和有效身份，文件专用令牌无权访问。宿主提供连接代次与平台，观察前后核验授权。Windows 对比两轮读取，期间再复核一次。跨轮变化不拼接数据。

- Rules 使用公共观察结构。ResourceKey 即 RuleRef，按主机、主体、工作区、设备、会话、应用、连接代次和平台绑定，仅在当前服务进程内可复用。UFW 以规范化规则内容区分身份，显示编号不参与身份。Windows 以策略来源类型、来源和原生 ID 区分身份。重复项只发当次展示引用，不发单项修订。
- RuleSetRevision 覆盖完整集合及默认策略。顺序变化、成员变化、策略接管或约束变化均需重新观察。部分覆盖保留可读规则，集合及单项修订均为空。停用的 UFW 返回 Unavailable 和 inactive。Windows 单独报告各过滤器覆盖情况，程序路径、服务名、包标识、原生 ID 与策略存储名称不进入客户端结果。
- 完整集合向 controller 提供需要评审的 create 决策。仅非歧义且能完整转换为结构化草稿的本机规则可获得需要评审的 update 和 remove 决策。观察者、受管规则、读取不完整或无法表达限制时不开放对应动作。桌面 SDK 另外检查连接角色和应用权限。操作提示不会替代授权、预览或提权。模块在现有驻留租约内返回共享 DTO，Core 负责授权和投影。

## 生产验收边界

[Windows 规则写入验收](../../Tests/Server/windows_firewall_guard.py)需要可清空的系统版虚拟机、匹配安装的 Helper、已开启的 WindowsGuard 和独立管理路径。将 [控制台脚本](../../Tests/Deployment/WindowsFirewallGuardLive.ps1)和账号测试脚本放入同一独立目录。按 `--help` 指定固定 SSH 配置、安装 ID、证书指纹与测试端点。客户端交接可选 `--clients` 指定隔离模拟器，或用 `--tablet-transport` 指定[隔离平板包](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)。平板直接连接服务器的局域网 HTTPS 地址。仅允许桌面来源探测受测端口。测试前 Public 须关闭，脚本预置定时恢复任务，结束后复核配置、规则及任务。

- 正式模块提供原生观察和评审，未配置 `IFirewallSafetyAuthority` 或对应条件执行器时不得签发可执行评审或派发变更。原先独立的 GET /api/v1.0/firewall/status 和直接写接口均已移除。状态读取统一走受工作区授权的 policy 与 rules。性能探针分别记录策略和规则的覆盖情况，停用只看策略中实际观察到的配置。部署脚本尚未与 Core 共享自动规则的引用台账。
- Ubuntu 系统版实测停用 UFW 会保留停用状态，规则不可用且无写修订。261 版在 Ubuntu 私有网络内实测单条 UFW 规则增改删、切断 Core 端口后自动恢复、Core 与 Helper 同时退出后重查回执。Windows 原生只读测试存在部分覆盖。见[逐项记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。
- [第 392 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-tablet-392)核对 Windows 系统版桌面与实体平板直连写入、双向接管及平台清空后回执保留。
- [第 391 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-tablet-391)核对 Linux 系统版 UFW 规则和双向默认策略的实体平板交接。
- [第 390 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#firewall-retention-390)核对应用责任记录与平台清空解耦，覆盖两种 Linux 模式及 Windows 系统版。
- [第 389 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-handoff-389)核对入站和出站默认主动拒绝的跨端恢复及旧控制端撤权。
- [第 388 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-default-reject-388)核对默认策略主动拒绝、显式规则遮蔽、双栈重载与管理路径恢复。
- [第 380 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-reject-380)核对单条 UFW 主动拒绝、前置规则遮蔽和管理路径恢复。[第 381 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-reject-381)核对桌面 SDK 和 Android 模拟器交接，独立对端依次观察到允许、主动拒绝和移除后默认丢弃。
- [第 377 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-377)在 Windows 系统版实测桌面 SDK 与 Android 模拟器双向接管同一专用规则，对照原生持久存储和四端口 TCP 探测，另验超时后核对移除事件。未覆盖实体手机和整机网络断开。
- [第 376 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-376)在 Windows 系统版实测写入生效后终止 Core，管理端口失联、独立恢复、原账号重新登录查询和已删除账号的受限主机复核。未切断整机网络。
- [第 375 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-guard-375)在 Windows 系统版通过生产 API 增改删专用入站规则，实测 TCP 放行、拒绝和控制台终止后的恢复，平台清空后复核规则与独立回执。未覆盖管理链路中断或桌面与 Android 交接写入。同版回归 Linux UFW。
- [第 374 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-handoff-374)在 Ubuntu 隔离环境以桌面 SDK 和 Android 模拟器分别接管入站、出站默认策略，核对真实 TCP 连接和双栈快照。策略回到原值后，旧控制端保留观察权，原审批失效且无法读取受限回执。
- [第 373 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-defaults-373)实测 Linux 系统版默认入站及出站变更、管理通路丢失后的自动恢复、首个文件替换后终止控制台的分步恢复。IPv6 核对内核和配置，未发起 IPv6 流量。
- [第 372 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-supervisor-372)复验写入后控制台被杀和三个进程同时中断。新控制台取得同一操作的恢复回执并重新探测。
- [第 366 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#ufw-control-366)在独立网络复验 Linux 系统版 UFW 单条规则与管理端口恢复。未覆盖实体网络断连、全局策略写入和 Windows 应用内规则变更。[Windows 系统版部署器测试](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#firewall-receipt-365)仅使用未接入的网络配置，未验证活跃网络上的流量。

### Server资源基线（2026-11-05）

当前Firewall对象/代码释放层级、真实Helper只读测量缺口与验收门槛见[MB-01A报告](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)与[全模块资源清单](../architecture/RelaxKonOS.ServerModuleResources.Inventory.md)。完整宿主启动/闲时与局部业务夹具分开记录；MB-01整体仍开放，不据对象释放、进程关闭或ALC检查声称生产内存下降。

### 完整宿主基线（2026-11-06）

Windows Personal 模式通过真实 Defender Helper 只读状态和规则查询，并在自然休眠后重读。Linux 真实 UFW 只读和 System 模式联合失败各自保留。User Mode 中的 Firewall 门禁和整项缺口见[MB-01B 报告](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。
