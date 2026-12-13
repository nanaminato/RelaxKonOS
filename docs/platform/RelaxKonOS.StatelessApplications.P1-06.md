# P1-06 · 服务器中心只读卸载影响预览实施设计

> 状态：待实施。源码基线 `3023dfeb1`。本文细化 [P1 第 4 节](RelaxKonOS.StatelessApplications.P1.md)，承接 [P0 现状盘点](RelaxKonOS.StatelessApplications.P0.md)、[P1-01 四模式夹具](RelaxKonOS.StatelessApplications.P1-01.md)及 [P1-02 授权边界](RelaxKonOS.StatelessApplications.P1-02.md)。所有预览类型、界面和测试均为设计，尚未执行主机探测或卸载。

## 1. 目标与非目标

D03 在用户确认卸载前回答四个问题：实际向哪台主机的哪个安装发请求；本次选项会展开成哪些操作；哪些程序、业务数据、凭据引用和持续任务会受影响；哪些判断缺少证据。用户应能在 Server 停止时经已有部署通道获得有限信息。

- P1-06 只读取已获授权的事实并在客户端计算。保留当前服务端、启动器和卸载脚本的行为，包括删除平台数据与四组件联动的限制。P5 才实施生命周期解耦。
- 不创建部署任务、计划、批准、回执、恢复点或执行令牌。不新增 ServerDeploymentKind、Server HTTP 路由、Helper 特权操作或常驻代理。预览不自动申请 sudo、UAC、主机信任或新凭据。
- 预览失败不伪装成“无影响”，也不新增强制先预览才能卸载的条件。现有安装身份、权限、确认和执行前复核继续生效。风险警告不能替代现有拒绝，预览的成功也不能证明执行一定成功。
- 面向桌面服务器中心的 SSH 目标和登录页本机 Windows 维护入口。Linux 通过现有 SSH 目标覆盖系统和用户模式。未发现的本机入口不凭空增加。Android 的共同判断规则见第 7 节。

## 2. 当前实现与读写分界

| 实际路径 | 静态检查结果 | 接入要求 |
| --- | --- | --- |
| [ServerCenterViewModel](../../Client/RelaxKonOS.Client/ViewModels/ServerCenter/ServerCenterViewModel.cs#L521) | 选 DeleteServerData 自动勾选四项，取消任何一项会清除删除数据。SelectedComponents 顺序为 smb、nginx、frp、mihomo。CanUninstall 沿用 CanMaintain 的历史探测与安装条件 | 预览同时显示用户意图、界面联动和实际发送内容。不能把 LastVerified 当成本次证据。预览不回写 HasLastProbe 或改变命令可用性 |
| [远端维护流程](../../Client/RelaxKonOS.Client/ViewModels/ServerCenter/ServerCenterViewModel.Operations.cs#L146) | 先解析凭据、连接、Probe，部分 Linux 场景再携 sudo 凭据探测。正式请求以现场模式和安装 ID 构造。LinuxUser 的 RemoveComponents 置空；RemoveFirewallRules 仅对 Firewall 动作设置 | 不调用 PerformInstalledOperationAsync 进行预览。卸载没有独立防火墙清理选项，不能显示一个不存在的复选框 |
| [ExecuteReadOnlyAsync](../../Client/RelaxKonOS.Client/ViewModels/ServerCenter/ServerCenterViewModel.Operations.cs#L342) 和 [ServerCenterDeploymentClient](../../Client/RelaxKonOS.Client/Services/ServerCenter/ServerCenterDeploymentClient.cs) | 新建操作 ID，StageAsync 创建私有暂存目录，上传启动器和 request.json，再执行并写客户端操作日志 | 仅复用既有结果中的脱敏事实；禁止借用现有 Probe、Status 命令路径生成新预览 |
| [连接解析器](../../Client/RelaxKonOS.Client/Services/ServerCenter/ServerCenterConnectionResolver.cs#L170) | 按 HostId 的连接重载握手成功后会 UpsertAsync 更新 LastUsedAtUtc | 复用已验证会话或抽出无持久化连接路径，预览不改变主机列表顺序、信任库和凭据库 |
| [本机维护窗口](../../Client/RelaxKonOS.Client/Views/Login/LocalServerMaintenanceWindow.cs)及[本机安装器](../../Client/RelaxKonOS.Client/Services/ServerCenter/LocalWindowsServerInstaller.cs#L40) | 本机有删除数据和二次确认，MaintainAsync 复核已评审快照，构造请求时不传 RemoveComponents。删除数据时空选择仍会触发脚本默认联动 | 本机预览必须揭示隐式四项。不能把“没有组件选择 UI”解释为“保留全部组件” |
| [LocalWindowsDeploymentBroker](../../Client/RelaxKonOS.Client/Services/ServerCenter/LocalWindowsDeploymentBroker.cs#L19) | 打开系统模式部署会话可使用 runas，执行会写请求文件。本机 StatusAsync 也会打开部署会话 | 使用当前进程令牌直接读取有限元数据。窗口既有维护行为与预览新增行为分别计数 |
| [部署请求契约](../../Shared/RelaxKonOS.Protocol/ServerCenter/ServerDeploymentRequests.cs)和[操作快照](../../Shared/RelaxKonOS.Protocol/ServerCenter/ServerDeploymentContracts.cs) | 记录模式、目标和保留选项，不能完整表达目录引用与脚本分支 | 不修改执行协议。新类型是客户端内部模型，不能反序列化为可执行部署请求 |

**判定依据的层次。** 先看客户端如何组织输入，再看 launcher 请求校验、权限和安装身份预检，最后才分析实际选中的引擎。直接运行 bootstrap 的行为与经 launcher 调用的行为可能不同。本设计以用户正在使用的入口为准。

## 3. 架构及接口

```mermaid
flowchart TD
    UI[服务器中心或本机维护窗口] --> Capture[冻结当前选择与主机身份]
    Capture --> Gate[核验连接、信任与代次]
    Gate --> Windows[本机 Windows 只读检查]
    Gate --> Remote[已验证 SSH 固定探测]
    Windows --> Facts[受限事实与来源问题]
    Remote --> Facts
    Facts --> Rules[匹配 launcher 与引擎规则]
    Rules --> Evaluate[纯函数求选择、步骤、引用与风险]
    Evaluate --> Publish[复核目标和请求代次]
    Publish --> Report[分组展示影响及未知项]
    UI -->|用户另行确认| Existing[现有卸载执行流程]
```

### 3.1 拟议接口

放在 `Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/`。以下为逻辑签名，平台读取器不引用视图模型；评估器不接收网络、文件、进程或时间服务。

| 类型或方法 | 输入与返回 | 不变量 |
| --- | --- | --- |
| UninstallPreviewRequest | EntryPoint、TargetRef、ExpectedMode、ExpectedInstallationId、Retention、RequestedComponents、EffectiveRequestComponents、SelectionOrigin、Generation | 入口区分 RemoteSsh 和 LocalWindows。使用现有模式及保留枚举。目标由已选主机或已评审快照绑定，不接受用户提供的路径、命令或凭据 |
| PreviewTargetBinding | 稳定主机标识、端点及信任修订、实际账号引用、连接代次、预期安装 ID、模式、已核实的根引用 | 不把临时端口、显示名、同一 IP 或相同版本当成安装身份。未确认字段允许缺失，但不能据此选中另一个安装 |
| IUninstallEvidenceReader.ReadAsync(binding, ct) → UninstallEvidence | LocalWindowsEvidenceReader 或 SshEvidenceReader，按目标系统委派给固定事实检查器 | 只收目标绑定，不接受是否删除等执行指令。取消后关闭自有通道，借用通道不主动断开 |
| UninstallEvidence | ObservedAtUtc、身份和模式、安装状态、根集合、程序锚点、服务状态、引擎标识、组件证据、资源引用、来源摘要和缺口 | 仅在授权范围内产生。每项附来源、观察时间、可信等级。禁止把整个快照、环境、原始命令输出或数据库行塞入结果 |
| RootEvidence / ResourceReference | 逻辑根、规范化标识、对象类型、物理目标、卷或挂载信息、可见性；消费者、被引用对象、用途和运行阶段 | 原始路径只在内部授权范围内参与比较。证据缺失不用空字符串代替。UI 通过稳定别名引用 |
| IUninstallRuleSetResolver.Resolve(entry, mode, launcher, engine) | 匹配规则版本、支持的步骤与识别依据 | 规则由仓库受检版本建立。未知版本仅作条件推断，绝不执行远端脚本来了解其行为 |
| UninstallImpactEvaluator.Evaluate(request, evidence, rules) | 纯计算返回 Selection、Steps、Impacts、Issues、Coverage、Disposition | 相同规范输入得到相同稳定排序与结果。不得调用现有卸载函数或改变选项 |
| UninstallPreviewCoordinator.RefreshAsync(request, ct) | 捕获票据，读取、评估并发布带 PreviewId、输入摘要、采集时间和规则标识的结果 | PreviewId 仅关联客户端展示，不是 operationId。重复刷新不写操作历史。UI 状态变动时旧票据失效 |

### 3.2 结果模型

- **Coverage** 复用 P1-02 的 Complete、Partial、Unavailable、Unsupported，范围为当前模式规定且实际获授权的检查。没有查询权限、未覆盖的引用和截断结果必须明确提示。完整表示规定项已读，不代表宿主不存在其他未知依赖。
- **Disposition** 为 ExpectedRefusal、Conditional 或 Indeterminate，分别表示已知前置条件不满足、当前已知条件下可能进入执行、关键依据缺失。另列执行身份差异，例如普通用户无法查看系统目录，正式流程可能另行提升，此时不能断言正式执行必然失败。
- **Step** 含序号、动作、前置条件、可能副作用、失败原因和可达性。可达性区分已知会进入的分支、仅前序成功才可能发生、已被前序条件挡住。预览绝不显示“已执行”。
- **Impact** 含资源类别、消费者、脱敏位置、后果、严重度、依据和步骤编号。后果使用删除、停止、保留、失去引用、无法判断。证据分现场观测、当前规则推导、历史提示和未确认。一个资源可同时出现“文件保留”和“自动任务停止”。
- **Issue** 含固定问题码、可重试性、来源与用户可采取的核实动作。区分身份变化、读取被拒、记录损坏、路径异常、规则未知、检查超时和覆盖不完整。不得向未授权者展示隐蔽路径、账号或隐藏对象数量。

## 4. 各平台探测机制

### 4.1 共同约束

1. 捕获主机、平台、账号、已知安装标识和选项。若只有过期历史，可明确标注“仅根据上次记录推断”，不能用历史证明现场有无数据。发现多个候选模式时要求明确目标，不能自动以另一身份或另一模式继续。
2. 本机按现有桌面用户权限读取。远程复用[主机指纹校验](../../Client/RelaxKonOS.Client/Services/ServerCenter/ServerCenterSshTransport.cs)和已验证连接。主机首次连接、指纹变化、凭据不可用时停止，不接受新指纹，不试用维护 sudo 密码，不触发自动登录或写 LastUsedAtUtc。
3. SSH 只允许内置固定检查项，接口接受枚举和结构化目标，不向应用开放 RunAsync 命令字符串。建议 Linux 用不生成字节码的固定内存检查程序，Windows 使用无配置文件的固定只读检查或现有只读传输能力。路径和主机值不能拼进命令。缺少运行条件时报告未知，不传脚本文件、不缓存工具、不调用安装器。现有 RunAsync 汇总输出，后续应在传输层限流，不能先无界读取再截断。
4. 建议首版预算为单次检查 5 秒、整轮 20 秒、单份元数据 256 KiB、整轮输出 1 MiB、最多 256 条引用、链接最多 8 跳。这些是拟议默认值，不是现有产品限制。超额停止该来源并标记 Partial，目标身份无法验证则停止相关采集。不得全盘递归、进入网络挂载或以试写文件验证权限。
5. 读取 install-state.json 仅提取允许的字段。环境文件、个人凭据、私钥、保护密钥只查授权范围内的存在性及访问条件。不能通过打开业务 SQLite、实例化可能建库的 Store、执行 Git 或加载用户配置代码探测。已有授权清单不足以证实服务引用时明确未知。
6. 先核验启动器来源和实际引擎候选。引擎优先级按当前入口的暂存包与已安装候选计算。预览不能为了读取引擎而创建暂存包。版本或摘要不足时标示“按已知规则估算”。采集开始和结束复核安装标识、模式和路径指向，发生变化整轮作废。

SSH 响应的 unverified 仅列出检查未完成的资源类别，truncated 表示已触及检查上限并遗漏结果。无权限、路径类型异常和超额不能解释为不存在。报告可同时列出已确认的对象和同类别的未知影响，不输出未核实的路径。

两种 Linux 模式的内置检查均以父目录句柄定位叶节点。读取定位器、安装状态、用户清单和 PID 标记前核对属主与写权限，打开后先比对句柄元数据再读取。读取文件或枚举目录后复核句柄及原父目录下的名称，比较设备、inode、模式、属主、属组、长度、修改和状态变化时间。已发现的定位器中途消失时拒绝采用默认根目录。可选资源出现漂移时按对应类别标为未核实。复核不能保证整台主机在预览期间处于同一时间点。

### 4.2 LinuxSystem · SSH

数据库探测在 D 与 /var/lib/relaxkonos 两处分别检查 databases、mysql 实例下的 data，postgresql-control/backups、mysql-control/backups 下的实例目录，以及 MySQL 实例下的 remote-tls。仅核对符合实例标识规则的路径，不打开业务库或备份文件。目录存在不能证明备份有效。

系统模式的 deployment 证据分别表示服务器环境文件、Guardian 环境文件、Helper 配置、工具目录、平台 sudo 规则、PAM 文件及其管理标记、数据根下已有服务器环境副本。只对固定 PAM 文件核对卸载脚本要求的整行标记。环境、策略、证书和数据库不读取内容。探测不到的权限范围按未知处理。保留数据时区分复制与覆盖已有副本，删除数据时副本随数据根处理。其他模式的 deployment 为 null。

依据 [Linux 根定位](../../deployment/launcher/src/linux/host-facts.inc.sh#L2)、[引擎选择](../../deployment/launcher/src/linux/engine.inc.sh#L63)、[启动器卸载](../../deployment/launcher/src/linux/actions.inc.sh#L317)及[系统卸载脚本](../../deployment/bootstrap/uninstall-relaxkonos.sh)。

- 根按实际请求已绑定的覆盖值、受信 /var/lib/relaxkonos-deployment-location/roots.json、默认 /opt/relaxkonos 与 /var/lib/relaxkonos 逐级解析。检查定位器链接、root 所有权及组和其他人写权限。定位器拒读或损坏不能默默套默认根。下文 R 表示程序根，D 表示数据根。
- 核对 D/install-state.json 的 installed、mode、installationId、installRoot 和路径关系。核对 R/current 的版本指向、支持的程序标记与 current/deployment/bootstrap/uninstall-relaxkonos.sh。引擎由 launcher 先考虑包内版本。区分 launcher 已核对安装 ID 与引擎自身是否收到该参数。
- 仅查询可见的 systemd 单元及状态，核对 Server、Guardian、Helper 与独立组件。记录 R、D、/usr/local/lib/relaxkonos、平台 sudoers、受管 PAM 文件及 /etc/relaxkonos 下部署配置的处理。普通保留时仅在原 server.env 存在时推断会复制到 D/deployment。/etc/relaxkonos/proxy 的保留不能证明 P0 所列引擎和密钥仍在。
- 分别检查 D 内数据与 /var/lib/relaxkonos 下固定数据库、备份、代理和证书目录，不因改址忽略默认位置。另查 /var/lib/relaxkonos-components/frp 跨根影响。无法读受保护证据时列出缺口。

Linux 两种模式的固定探测脚本从 /proc/self/mountinfo 按路径段比较删除范围，mounted 仅返回存在挂载点的范围类别，不返回挂载地址或卷内容。系统模式比较 Program 和 Data，用户模式比较 UserServer、UserBin、Config、State 和 Cache。评估器只对当前选项实际涉及的范围提示严重且影响未知。探测前后挂载表变化时结果失效。Windows 的该字段为 null，不能解释为没有挂载点。

### 4.3 LinuxUser · SSH

用户模式按引擎实际生成的七个清单字段核对。programRoot 对应数据根下 server，configurationRoot 对应配置根，secretsRoot 对应配置根下 secrets，databaseRoot 和 logsRoot 分别对应状态根下 server 与 logs，cacheRoot 和 stateRoot 分别对应缓存根与状态根。清单缺失或路径明确越界时按已知脚本规则判断删除数据预检失败。路径仍落在某个根下，但字段错位、安装标识或版本不符时提示不确定。保留数据不套用删除专用的清单拒绝条件。

依据 [用户根定位](../../deployment/launcher/src/linux/host-facts.inc.sh#L29)、[用户引擎](../../deployment/launcher/src/linux/engine.inc.sh#L39)和[用户模式卸载](../../deployment/user/relaxkon#L436)。

- 以实际 SSH 非 root 用户的 HOME、XDG 目录和用户定位器 `$XDG_STATE_HOME/relaxkonos-deployment/user-roots.json` 为依据。未设 XDG_STATE_HOME 时用 ~/.local/state。按 launcher 的优先级取得 data、config、state、cache，不能直接使用客户端 HOME 或四个环境默认值。launcher 调用用户引擎时显式传这四个根。
- 核验 state_root/install-state.json 和用户安装 ID，区分协议 LinuxUser 与记录 mode=user。程序候选为 data_root/server/current/user/relaxkon。删除数据时检查 install-manifest.json 中 programRoot、configurationRoot、databaseRoot、secretsRoot、logsRoot、cacheRoot、stateRoot。区分脚本检查的包含关系与预览额外发现的相等根、别名及异常指向。
- 两种选择都停止用户进程并移除 data_root/server 和 data_root/bin。保留时仍在的主库是 state_root/server/relaxkonos.db，配置与缓存也保留。删除时还会递归处理 config_root、state_root、cache_root。不能标成删除整个 data_root，不存在四组件清理步骤。
- 核对 UID、PID 与启动时间的可读证据。不能调用会获取生命周期锁的操作。脚本允许 stop 失败后继续，所以程序删除与进程确实退出分别报告。安装记录改写不证明任务已停止。

### 4.4 WindowsSystem · 本机或 SSH

本机和 SSH 通过 windowsConfiguration 分别记录源配置与 D/deployment/appsettings.host.json 的存在性，Linux 返回 null。系统模式依次检查 current、runtime、程序根下的 server/appsettings.host.json。仅保留数据且识别到程序时推断配置复制，已有副本提示可能覆盖。个人模式检查版本目录内的配置，保留数据也不预测该复制。配置、证书和审计数据库只检查文件属性，不打开正文。

依据 [Windows 根定位](../../deployment/launcher/src/windows/host-facts.inc.ps1)、[引擎选择](../../deployment/launcher/src/windows/engine.inc.ps1)、[预检](../../deployment/launcher/src/windows/preflight.inc.ps1)及[卸载脚本](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1)。

- 本机使用已评审快照中的根与当前账号可见的状态互证；SSH 按 launcher 解析覆盖值、ProgramData/RelaxKonOS-Deployment/roots.json 和 ProgramFiles、ProgramData 下的 RelaxKonOS 默认目录。拒绝把 ReparsePoint 定位器当成可信来源。本机非提升看不到受保护字段时展示部分证据，不能调用部署 Broker 获取更高权限。
- 检查 installationId、已安装标识、模式、版本和 R 下 versions、current、runtime、已知程序标记，核验安装根及 D/server 目标。按各载荷的 server/data 判断 Junction 是否为预期链接，区分解除连接和递归删实际目标。Windows 引擎候选在 R/deployment/bootstrap/Uninstall-RelaxKonOS.ps1，不能套 Linux 的 current 路径。
- 只查询三个平台服务的存在性、运行状态和宿主关联。保留数据时，已识别载荷且主机配置存在才显示复制 appsettings.host.json 至 D/deployment 的条件。不得读取内部 JWT 或审计密钥。遇外来 Junction 时，提示检查发生在服务处理之后，不能断言此前没有变化。
- 未识别程序时脚本可警告并保留 R；数据清理是独立后续分支，不能因此推断 D 安全。系统模式正式操作的管理员要求与当前预览权限分开表达。

### 4.5 WindowsUser · 本机或 SSH

- 按目标非提升用户的 LocalAppData/RelaxKonOS-Personal/program 和 data 定位。核对 SID、windowsUser 记录、个人根范围、启动项和个人 Helper 关联。SSH 用户的 LocalAppData 不代表交互桌面用户。目标账号不符时停止读取该用户私有信息。
- 显示个人实例停止、所选组件维护、[个人权限卸载](../../deployment/windows/RelaxKonOSPersonalPrivileges.ps1)、HKCU 启动项和载荷清理的先后关系。入口要求非提升，但个人 Helper 清理可能另触发 UAC。预览不调用该流程。
- 个人模式仍受四项选择约束，其中 SMB 在维护实现中跳过。单列 D/server、D/compose、个人 Proxy、Junction 和密钥依赖。不得套用系统服务删除或系统模式主机配置复制的预期。管理员 SSH 会话执行个人模式的限制按预检单列。

## 5. 选择展开、风险判断与失败顺序

### 5.1 模拟三个层次的选择

先保存用户最近一次明确动作，再一次性捕获联动后的界面快照，最后计算线上请求和引擎实际选择。不得只把 4 个 bool 读两遍推断用户意图。规则来源为 [Linux 请求校验](../../deployment/launcher/src/linux/request.inc.sh#L393)、[Windows 请求校验](../../deployment/launcher/src/windows/request.inc.ps1#L131)及两端 bootstrap 脚本。

| 输入 | 实际效果与预览文案要求 |
| --- | --- |
| 系统模式或 WindowsUser，保留数据，组件空选 | 不触发四项维护。仍会停止平台进程、移除程序及适用的系统集成。不能说所有任务照常运行 |
| 保留数据，显式选一项或多项 | 仍执行选中的组件步骤，按固定顺序过滤。明确“保留平台数据”不保证选中组件或共享定义保留 |
| 远端勾选删除数据 | 界面联选四项，除 LinuxUser 外发送四项。取消一个组件会撤销删除数据，其余勾选仍可能执行，必须刷新结果 |
| 本机 Windows 删除数据，组件空选 | MaintainAsync 不传组件列表。launcher 传删除和确认参数，引擎展开四项，标注“卸载脚本自动包含” |
| 非 LinuxUser，删除数据且显式部分选择 | 当前正常界面一般不会形成此组合。对协议样本按 launcher 和引擎层分别验证拒绝，不静默补满 |
| LinuxUser | 组件选项不适用，线上 RemoveComponents 为空，无四项展开。异常请求按实际 launcher 校验报告，不能推导用户引擎会执行组件维护 |
| 重复、未知项、尾逗号、缺确认、非卸载动作带组件 | 逐平台按请求校验顺序处理，保留被拒的原因，不以客户端排序、去重或大小写转换掩盖非法输入 |

**组件名称必须对应现行卸载器。** 仅支持 smb、nginx、frp、mihomo。组件中心的 samba、frpc、frps 等不能原样作为卸载参数。未进入四项清单的数据库、证书、sing-box 或部署数据仍可能随目录删除。防火墙单独维护选项不会自动变成卸载步骤；已有个人权限清理的影响需另列证据。

### 5.2 目录与依赖判断

构建三组事实：即将停止或删除的对象；仍需保留的资源与消费者；每条引用的生效时点（当前运行、重启或重载、下次计划任务、恢复时）。对每个候选执行以下判断：

1. 使用目标系统的规范化规则与目录段判断相等、祖先、后代和无关。绝对根、空值、非法控制字符、无法验证的路径不参与肯定结论。Windows 处理卷、大小写和重解析点，Linux 区分大小写、符号链接和挂载。不能用客户端系统的 Path.GetFullPath 解释另一平台的路径。
2. 比较逻辑删除范围和实际物理目标。删除链接本身不能等同删除链接的目标。挂载点、链接循环、跨卷目录和属性不可读分别产生问题，不能跟随递归。共享目录包含 D 和 D 包含共享目录都要检出；/srv/rk-data-old 与 /srv/rk-data 无包含关系。
3. 以脚本实际动作为准。命中删除根内的资源报告直接影响；消费者留在外面、依赖目标被删时报告引用断裂；仅服务被停时报告执行中断。未读取到配置内容不能断言没有引用。不能凭目录名推断安装所有权。
4. 固定路径由目标确认后才标为存在。P0 中有路径规划但现场未读取时写“可能位于清理范围，尚未核实”。主数据与备份同根要报告两项及共同失效原因，不能把同根备份当作可恢复保障。

| 风险等级 | 判定示例 | 必须展示 |
| --- | --- | --- |
| 严重 | 受管 PostgreSQL、MySQL 数据或本地备份处于递归删除范围，证书私钥和密钥材料被删除，保留服务无法继续执行授权到期 | 影响对象、触发选项、可达条件、独立备份或执行者是否已核实 |
| 高 | 共享定义被移除，站点失去证书，Compose 挂载或应用部署 secrets/mounts 消失，服务账户或 Helper 依赖中断 | 受影响消费者、可能首次出现故障的时点、原生核查方式 |
| 中 | 运行历史、索引或审计记录丢失，独立组件留下未识别目录，重装后管理依据不足 | 可重建性、仍需保留的凭据或安装收据 |
| 提示 | 仅删除已识别的程序载荷、解除已核实的 Junction、保留外部目录 | 与真实业务数据的区别，避免把保留目录解释成可运行 |
| 未确认 | 访问受限、模式或规则版本未知、安装标识变化、引用列表被截断 | 与风险等级分开展示。不能把未知折算成低风险或用“未发现”替代 |

### 5.3 按可达步骤分析部分失败

[维护入口](../../RelaxKonOS.Server/Startup/MaintenanceStartup.cs)与 [ManagedComponentCleanup](../../RelaxKonOS.Server/Installations/ManagedComponentCleanup.cs)仅用于静态规则对照，预览不得调用。正式清理按步骤写 D/server/deployment/component-cleanup.json，首个失败后返回。已通过的步骤没有跨组件整体补偿。

| 顺序 | 现有动作 | 预览中的条件与限制 |
| --- | --- | --- |
| 0 | 请求验证、安装发现、独占锁、身份与权限预检 | 不获取真实锁。无法确认执行时的竞争，提示现场可能变化。此处已明确拒绝时不把后续删除显示为必然发生 |
| 1 | 选组件时 LinuxSystem 与 WindowsSystem 先停 Server、Guardian，保留 Helper 支持清理；WindowsUser 先停个人实例 | 找不到清理程序、无法读取配置或后续清理失败时，平台也可能已停。LinuxUser 走独立分支 |
| 2 · smb | 个人模式跳过。Linux 缺受管 include 时跳过。其他情况核对共享与 D 重叠、Windows 台账和漂移，逐项删除符合条件的共享 | 共享定义与目录内容分别列出。同一组件内也可能部分完成。仅看 /etc/samba/relaxkonos.conf 存在不能推断实际共享清单 |
| 3 · nginx | 调用受管安装移除，区分个人模式 | 是否可移除取决于所有权与安装状态。外部站点、证书副本和权限单独核对，禁止把全部 Nginx 站点列为必删 |
| 4 · frp | 受管运行时操作与 frpc 状态核对，必要时移除受管客户端 | 可能影响默认 D 外的实例。没有可靠状态时不猜测 frps、frpc 及外部隧道的最终状态 |
| 5 · mihomo | 检查 Linux /var/lib/relaxkonos/managed-mihomo、代理状态下 mihomo-runtime.json、旧引擎 versions 是否非空 | 检出对应残留时可返回 deployment.component_ownership_missing。此分支不删除台账持有的引擎。早先步骤可能已执行 |
| 6 | 核对成功回执、名称顺序和逐项结果，随后执行程序与系统集成清理 | 缺失、失败或不完整回执会阻止后续正常清理。历史回执不能当作本轮证明。外来 Junction 等错误还可能发生在停止服务之后 |
| 7 | 递归删除 D 或保留数据并更新安装状态，正式入口再核对卸载结果 | 删除仅在前序条件通过时可达。未检测到平台安装不等于所有依赖正常、所有残留已清理或数据可恢复 |

**示例报告：LinuxSystem，删除平台数据，发现主库与备份同根，同时存在受管 Mihomo 根。**

- 选择展开为 smb、nginx、frp、mihomo。按现场路径确认 PostgreSQL 业务目录与备份均在 D 内，若到达删根步骤将同时受影响。
- 若前面步骤成功且残留仍在，预计在 Mihomo 核对处停止，本轮正常路径不会继续删除 D。这不能撤销此前的共享移除或服务停止。
- 若无法读取 Nginx 所有权，另标明可能更早失败。用户取消删除数据后还需复查其余组件勾选，不能以一次失败推断零影响。

## 6. 客户端改造

### 6.1 远端服务器中心

- 在 [ServerCenterManagementDialog.axaml](../../Applications/RelaxKonOS.App.ServerCenter/Views/ServerCenterManagementDialog.axaml#L101) 卸载区域加入独立“检查卸载影响”入口、刷新及取消。拟新增 ServerCenterViewModel.UninstallPreview.cs，维护 Idle、Reading、Ready、Partial、Unavailable、Stale 和错误原因。读取时不借用部署操作 ID、维护进度或安装日志。
- 打开面板只用已有只读快照给出明确标注的初步说明。用户主动检查才连接。勾选变化同步作废旧评估，联动结束后只做一次纯计算。对同一绑定且来源仍有效的事实可内存复用；新选择超出现有采集范围时列缺口并提供刷新，不悄悄探测。
- 先显示目标模式、安装标识短引用、采集时间和覆盖度，再列联动选项、严重风险、条件步骤、保留项、持续任务和未知项。展开详情显示判断依据和引用关系。LinuxUser 隐藏不适用的组件区，WindowsUser 说明 SMB 的实际跳过行为。颜色之外提供文字等级与可访问名称。
- 对照 [ServerCenterViewModel.Operations.cs](../../Client/RelaxKonOS.Client/ViewModels/ServerCenter/ServerCenterViewModel.Operations.cs) 的正式请求构造。当前代码设置 Confirmed=true，不能把这一字段视为用户看过预览的证据。明确区分刷新、取消预览和卸载命令，不把 Enter、关闭面板或预览完成绑定到卸载。
- 目标切换、信任变更、凭据变更、发生维护、关闭弹窗或已知安装版本变化时取消读取、清空关联状态。新目标不能看到旧路径。组件选项在正式执行前变化时不得混用不同时点的 Retention 和 SelectedComponents，按同一份选择快照核对并显示差异，保留现有最终授权与身份复核。

### 6.2 本机 Windows 与共用交接

- [LocalServerMaintenanceWindow](../../Client/RelaxKonOS.Client/Views/Login/LocalServerMaintenanceWindow.cs)在卸载模式显示同一风险模型。沿用已有删除二次确认，刷新不勾选、不代替确认。切换删除选项和已评审目标变化时使旧预览失效。安装器的 StatusAsync、MaintainAsync 与 Broker 仍只服务于原维护路径。
- 本机预览不要求启动已停止的 Server；远端预览不向服务器应用 API 请求额外权限。保留主机信任约束。操作记录和真实卸载后核验始终与预测报告分开。
- 本期不扩展共享部署线协议。Android 现有 [ServerMaintenanceOptions](../../Client/RelaxKonOS.Client.Android/app/src/main/java/app/relaxkonos/mobile/servercenter/ServerMaintenanceOptions.kt) 作为相同输入的对照消费者，核验 LinuxUser 空选及 retention 语义。移动端若另行接入，复用脱敏测试向量，专属交互、实现和进度只放[Android 自有文档](../../Client/RelaxKonOS.Client.Android/docs/)。桌面通过不代表 Android 已提供预览。

## 7. 实施顺序与代码范围

| 工作项 | 代码与依赖 | 退出条件 |
| --- | --- | --- |
| 06-1 固定基线 | 对照 [launcher 源码](../../deployment/launcher/src/)、两端 bootstrap、用户引擎和现有入口，记录 P1-01 R01–R05、引擎来源与预期步骤 | 四模式各有脱敏样本。脚本、生成 launcher 和发布物版本差异可追踪，未知规则不能标完整 |
| 06-2 纯计算 | 客户端新增请求、事实、规则匹配、选择展开和步骤评估；抽取实际选择构造的纯逻辑 | 输入顺序稳定，模拟选择与现有请求一致，不依赖文件系统或网络 |
| 06-3 路径与风险 | 新增平台路径比较、依赖关系和证据缺口归类 | 同根备份、父子目录、挂载、别名、外部引用和前序失败的离线断言全部通过 |
| 06-4 只读来源 | 先接本机 Windows，再接 [SSH 接口](../../Client/RelaxKonOS.Client/Services/ServerCenter/ServerCenterSshContracts.cs)、连接解析和固定探测，按模式扩展 | 零上传、零提升、零业务写入；拒绝和超时可复现；Server 停止时可独立读取有限事实 |
| 06-5 客户端 | 远端管理对话框、服务器中心视图模型、本机维护窗口、依赖注入和中英日文本 | 同一结果在两入口使用一致术语，旧回执不会覆盖新目标，默认操作及二次确认不变 |
| 06-6 集成验收 | 运行下列自动化和隔离主机读取测试。交给 P1-07 前比对计划与 P0 已有真实回执 | 已覆盖路径和限制可复核，不以真实删除证明预览正确。未取得实测证据不能关闭该项 |

部署脚本、安装器、Helper 与维护清理代码在本阶段主要是判断依据，不为方便预览添加试运行变更路径。若后续确需更改契约，应同步更新所有调用方、样例、测试和文档，不添加旧格式或备用执行通道。

## 8. 验收标准

### 8.1 自动化和平台场景

优先在 [ServerCenter 测试](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/Program.cs)中注册纯函数、模拟传输与界面测试。对照 [Linux SSH 探测](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/LinuxSshProbeChecks.cs)、[本机 Windows 安装](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/LocalWindowsInstallationChecks.cs)、[主机指纹](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/HostKeyReviewChecks.cs) 及 [部署测试](../../Tests/Deployment/) 现有样本。以下均为待执行用例。

| 编号 | 输入与操作 | 通过条件 |
| --- | --- | --- |
| 06-T01 | 四模式 × 两种保留选项 × 四组件 16 种子集，另测客户端可产生的联动序列 | 分别断言界面、请求、launcher 与引擎层。区分直接协议样本和实际不可达组合。LinuxUser 不执行四项，本机删除空选展开四项 |
| 06-T02 | 重复、未知、尾逗号、部分删除、缺确认和错误动作；对照[现有选择验证](../../Tests/Deployment/selective_uninstall_validation_checks.py) | 拒绝阶段与实际规则一致，未改写原输入，不出现可执行计划 |
| 06-T03 | LinuxSystem 默认根、受保护定位器、改址、服务停止、缺引擎或安装 ID 不一致 | 解析优先级正确。拒读不套默认值，服务离线不等同未安装，已知拒绝和未知分开 |
| 06-T04 | LinuxUser 默认 XDG、用户定位器、四根覆盖、相等根、清单越界，分别保留和删除 | 程序、bin、主库、秘密及缓存分别判断。清单检查适用条件正确。相等根是风险提示，不伪造脚本拒绝 |
| 06-T05 | WindowsSystem 本机与 SSH，正常 Junction、外来目标、损坏链接、未识别程序载荷 | 解除链接不误报删目标。外来链接提示可能已有前序变更，未识别 R 不推导 D 安全。本机无 UAC 调用 |
| 06-T06 | WindowsUser 当前用户、另一 SID、提升身份、取消个人 Helper 清理的历史样本 | 不跨用户读取，SMB 步骤跳过，个人启动项与权限提示正确。预览自身不申请提升 |
| 06-T07 | R01：默认 D 内 PostgreSQL 数据、备份、MySQL 数据，D 外 FRP | 三个直接命中和同根备份风险均列出。FRP 仅按显式维护与依赖判断，不误归入 D |
| 06-T08 | R02、R03：改址、同名前缀、反向包含、挂载点、链接循环、未知卷和无权限引用 | 近似前缀不误报，跨根与共享关系不漏报；不能确认的路径不递归、不标安全 |
| 06-T09 | R04：SMB 漂移、清理程序缺失、第四步 Mihomo 残留，分别注入 | 显示最早可判定的失败点、可能已停的服务和此前可能生效的步骤。未达到的删根操作为条件风险 |
| 06-T10 | R05：主机指纹变化、无凭据、已知安装 ID 冲突、Server 停止但 SSH 可用、SSH 失效 | 不更新信任、不尝试其他账号、不复用历史充当现场。Server 停止时允许有限预览 |
| 06-T11 | 保留程序外的站点、证书、共享、容器、守护和定时任务，引用即将移除的目标 | 能区分当前运行、重载、重启和计划触发时的风险。未知执行者不能标成持续服务 |
| 06-T12 | 切换主机、登录身份、保留策略、组件选择、关闭窗口，旧响应和错误逆序到达 | 旧票据不发布，不清除新请求状态。无跨主机路径泄露，无隐式卸载或确认 |
| 06-T13 | 规则版本未知、输出超限、非预期结构、部分来源超时、调用者取消 | 显示受限或不可用；取消不生成新结果。恶意或无效字段只作数据，不执行、不原样渲染 |
| 06-T14 | 远端及本机分别执行首次检查、刷新两次、取消两次，比较同长度无操作窗口 | 满足下节全部零副作用断言，原维护授权、选项、身份校验和按钮条件无回退 |
| 06-T15 | 复用 P0 已有保留卸载结果与受控故障回执，对照预测逐项核验 | 每个差异能定位到来源、规则版本或实际执行时变化。若尚无该平台回执，明确标记未实测，不以模拟替代 |

### 8.2 只读性与交付证据

- 模拟传输记录连接、允许的只读检查及失败次数。断言 StageAsync、UploadAsync、部署 ExecuteAsync、RunWithInputAsync 提权、Broker.OpenAsync、卸载与组件维护、主机 Upsert、信任写入和操作日志 RecordAsync 均为零。预览不取得部署写锁，不生成 request.json、操作 ID 或新的部署历史。
- 隔离机以 P1-01 的四种环境分别采集前后差异。核对远端暂存目录、部署日志、安装状态、定位器、业务目录、锁与回执，检查服务、账号、权限、防火墙和任务未发生预览引起的变更。客户端对照主机列表、凭据、信任和安装历史。正常 SSH 登录审计、系统访问时间及后台采样按来源单列，不能声称操作系统完全没有日志。
- 每例记录提交、平台、入口、脱敏主机和安装引用、执行身份类别、脚本版本、输入选择、展开结果、事实来源、覆盖度、风险、步骤及差异。禁止归档原始环境、密钥、凭据、完整 SSH 输出、真实业务目录内容和未脱敏路径。
- 发生预览触发部署、越权读取、隐式提权、关键业务删除风险漏报、错误主机展示、把未知标成安全或把失败标成零改动时阻止通过。实测、模拟、失败、阻塞、未执行和不适用分别统计。本阶段不以运行真实卸载来验证预览，P5 才负责验证新卸载语义。
