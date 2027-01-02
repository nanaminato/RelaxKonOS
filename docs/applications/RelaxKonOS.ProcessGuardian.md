# RelaxKonOS ProcessGuardian 设计

桌面端提交与返回时复核应用权限版本。日志订阅在交付每一批内容前检查读取权限，空闲时每 500 毫秒检查一次。授权失效会取消底层订阅并清空暂停时的日志及筛选缓存。会话取消同样清空窗口，普通临时网络故障仍保留原内容供重连。[桌面撤权复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#proxy-workspace-1133)

[交接与独立监测核验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#watch-handoff-1096) 事件队列、工作负载控制器、脚本队列的交接描述使用 Agent 当前令牌 SID 或 Linux 有效 UID，不依赖账号显示名称。任务自身的运行账号与授权仍由各自的执行器核对。

Windows 系统版的标准 `RelaxKonOSGuardian` 在恢复工作负载和脚本后另开只出不进的 `relaxkonos-guardian-heartbeat` 管道。拒绝网络访问，SYSTEM 具有完全控制权，`RelaxKonOSTunnelWatch` 服务 SID 只有读取权。每个连接在工作负载控制锁内取一次 status，健康发送 1，异常发送 0。观察端在读取前后核对 SCM 中正在运行的独立服务进程号。超时、服务退出、身份不符或无有效响应均视为探测失败。停用 Core 时沿用[事件告警中心的连续采样与恢复规则](RelaxKonOS.EventAlertCenter.md)。保留 Agent 卸载平台后观察服务随平台移除，不需要撤销或重发管理密钥。

本地管理 IPC 按请求串行执行。Unix 在连接结束后断开客户端并保留监听套接字，避免丢弃已入队连接。读取请求行和发送回执各有 10 秒期限，调用方断开不会重派命令。脚本用原任务号核对执行结果。Windows 独立进程与 Ubuntu 个人版的断连、并发读取及重启证据见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。

> 内置进程守护管理器。它统一管理由 RelaxKonOS 声明和守护的后台程序，并以只读/受控方式管理现有 `systemd` 单元和 Windows SCM 服务；不是任务管理器的替代品。

一次性脚本任务使用同一独立 Guardian Agent，但不进入工作负载重启策略。`/api/v1.0/guardian/scripts` 接受结构化可执行路径、参数、工作目录、环境、超时和逐次授权的 `RunAs`；Agent 按请求者的稳定 OS 身份隔离任务，保存退出码与有界输出，支持查询和取消。HTTP 或手机断线不停止任务；Agent 重启后把未完成记录标为 `interrupted`，不自动重跑。该接口要求 Agent 可用，且宿主 OS 实际允许目标账户执行。
>
### 卸载前的运行证据

Linux 个人版、Linux 系统版和 Windows 系统版卸载器在检查任务清单后，调用已安装的 Agent 执行 `--check-uninstall keep|remove <绝对状态目录>`。这条只读命令不启动服务、不接管控制器、不创建缺失的库。成功必须同时返回零和单行 `guardian-uninstall-ok`。卸载器在停止平台写入前检查，并在移除可执行文件前复查。未启动过且没有 Guardian 运行证据的可选组件可直接移除。

- 检查 `workload-runs.db`、`script-claims.db` 的文件身份、表结构和控制器记录。缺库、异常链接、未结算的脚本占用或无法归属的运行锁都会阻止卸载。脚本的 `interrupted` 表示不再自动重放，无法单独证明所有后代进程都已退出。
- 移除 Agent 要求工作负载运行表为空。保留 Agent 时，每个运行项都要与当前启动周期、控制器、已安装注册、定义及运行证明匹配，并且仍持有运行锁。待启动、停止中、状态不明或定义已变更的运行项需要先处理。
- 运行证明与清单依赖检查分别执行。清单为空无法覆盖台账里的运行项，运行证明有效也无法允许工作负载依赖即将被删除的平台文件。客户端预览只提供初步判断，最终由宿主在执行时复核。

### 事件观察者换代

负载探测和受保护 Server 监护使用同一个 [事件观察者](RelaxKonOS.EventAlertCenter.md#83-guardian)。Agent 在恢复自启动工作负载前取得事件库所有权。若连续性校验失败，保留事件库并拒绝读取和确认，工作负载与脚本继续按各自的启动条件运行。此时事件读取返回 `guardian.event_journal_unavailable`。

### 长期负载的控制权交接

独立 Agent 取得目录排他锁后，先核对所有定义，再通过 `ContinuousTaskHandoffCoordinator` 在 `workload-runs.db` 的同一写事务中核对控制器、任务号、代次与运行意图，登记新旧执行者并回读。原生服务仍由系统服务管理器控制。首次使用时若已有开机启动定义或未核清的运行锁却找不到账本，拒绝接管。定义与活动运行不匹配也会阻止工作负载域写入。事件和脚本有各自的账本。

每次启动先占用唯一运行号。托管进程通过标准输入接收该次运行的定义和专用密钥，只有从 `pending` 唯一转入 `starting` 才能启动。控制器换代或取消启动时只撤销可验证的未领取许可。许可绑定运行号、定义、系统启动标识、签发控制器和重启次数。托管进程在同一个 SQLite 写事务中消费许可并创建独占运行锁文件，提交后才启动子进程。若记录退回 `pending` 却缺少有效许可、有残余运行字段或存在运行锁文件，接管会回滚，停止也不能据此报告成功。旧版未领取记录没有该证明，同样拒绝接管。若整个账本和锁文件一起被回滚，当前机制不能单独证明历史。托管进程持有子进程句柄、运行锁和输出管道，复核执行身份，响应当前控制器的查询和停止请求。控制器核对运行意图、目标执行者、PID 的认证应答与运行锁。不会依据账本中的 PID 打开或终止进程。最近 500 行脱敏日志用独立派生密钥进行 AES-GCM 加密，已确认退出后仅在当前控制器内存中保留末次日志。原有定义快照仍受目录权限保护，日志加密不覆盖定义文件。

正常停服请求停止受管负载。仅控制器意外退出且托管进程仍存活时，新控制器可以接回原进程和日志。托管进程也丢失、无法确认是否已启动或账本不可核验时，不会自动再启动、覆盖或删除未决负载。每个活跃负载新增一个托管进程。

启动意图的认证摘要绑定开机标识。Linux 读取 `/proc/sys/kernel/random/boot_id`。Windows 通过 [NtQuerySystemInformation](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntquerysysteminformation) 读取 [SystemBootEnvironmentInformation](https://ntdoc.m417z.com/system_information_class) 的 [BootIdentifier](https://ntdoc.m417z.com/system_boot_environment_information)。Windows 原生接口不可用、返回长度不符或标识为空时，拒绝领取，避免根据系统时钟估计是否重启。对已越过启动许可阶段的未决记录，仅当原意图认证通过、两次开机标识确实不同且原托管进程没有持锁时，才在接管事务中自动退役旧运行号。按定义决定是否开机启动。旧运行的输出随记录一起清除。Windows 整机非正常断电、退避间隔跨进程精确延续仍须单独验证。

#### Linux 系统版同次开机人工核查

若控制器和托管进程一同退出，开机标识未变，旧运行仍处于 `running`，当前控制器会拒绝重复启动。此时由本机管理员核实外部进程和任务效果。确认 Guardian 服务已停止或失败，并安排好其他受管任务的停服影响。以下命令使用默认安装目录，自定义数据根须使用该根下的已安装程序。

```bash
agent=/var/lib/relaxkonos/guardian/program/RelaxKonOS.Guardian.Agent
sudo "$agent" --inspect-interrupted-workloads
```

核查结果给出负载 ID、原运行号、启动器 PID 和开机启动选项。PID 可能对应 runuser。核查目录锁、运行锁、系统服务及整个服务控制组，在原 PID 命名空间确认启动器不在。若服务组之外仍有子进程或外部操作未完成，应保留记录，不执行下一步。空列表只表示没有符合条件的运行记录，不能证明所有任务安全退出。

仅当已独立确认进程树退出、已核实外部副作用且接受下次启动时按原定义执行，才将核查得到的 32 位运行号赋给 `run`，执行以下命令。

```bash
sudo "$agent" --retire-interrupted-workload "$run" --verified-exit-and-effects
```

该命令无需传递密钥。它重新核对安装器登记的环境文件和服务文件摘要、开机标识、进程与控制组命名空间、定义及启动应答。核查失败或运行号已退役时返回 66。成功时在同一事务写入 `workload-runs.db` 的 `retirements` 回执并删除对应运行记录及其日志，保留定义。命令不启动、停止或认领进程。恢复服务前再次检查自动启动选项。尚未报告启动的 `starting` 记录不允许用此命令退役。

系统采用包含运行环境的应答认证，并在新建运行库中建立退役回执表；不解析旧格式应答，不自动修改旧库，缺少回执表时不能执行人工退役。

#### Linux 个人版同次开机人工核查

[Linux 个人版实机检查](../../Tests/Deployment/linux_user_stateless_acceptance.sh)在独立的临时用户目录验证缺少许可的 `pending` 记录。此时控制器不能接管，任务操作报告 `guardian.workload_ledger_unavailable`，保留数据时无论是否保留 Guardian 都会拒绝卸载。真实安装遇到该状态时应保留台账与运行锁，不能手动删行。下述人工核查只适用于满足条件的已启动任务。

每个长期负载的托管进程运行于[独立会话和进程组](https://man7.org/linux/man-pages/man2/setsid.2.html)。托管进程在启动子进程前，把组号及其认证摘要写入该运行的 `.run-<运行号>` 锁文件并同步到磁盘。认证范围包括本次运行、定义、开机标识、普通用户 UID、PID 命名空间、安装归属摘要和独立目录的位置与 inode。不能用另一个安装的锁文件填补丢失的证据。

使用原安装用户和独立目录里的程序。默认位置如下，自定义数据根时将第一行替换为实际安装根。即使卸载时保留了 Guardian 且已清空平台数据，也无需重新安装 Server 或提供共享密钥。

```bash
data="${XDG_DATA_HOME:-$HOME/.local/share}/relaxkonos"
agent="$data/guardian/program/RelaxKonOS.Guardian.Agent"
"$agent" --inspect-interrupted-workloads
```

核查要求能独占控制器锁与原运行锁。独立根目录、状态目录和运行目录必须是当前用户的私有目录（0700），归属文件和密钥必须为同一用户所有的普通单链接文件（0600）。若控制器 PID、原负载 PID 或原进程组仍存在，或不能确证退出，则拒绝结案。使用[信号零检测](https://man7.org/linux/man-pages/man2/kill.2.html)时不会向进程发送信号。运行组号会在退役事务内再次验证。

确认所有脱离进程组的工作都已退出，并核实外部操作及再次启动的影响后，才将检查返回的原运行号赋给 `run` 并执行下列命令。

```bash
"$agent" --retire-interrupted-workload "$run" --verified-exit-and-effects
```

命令只对已报告启动且能够证实退出的长期负载结案。不要删除锁文件或重建密钥来解除阻断。成功后会保留定义和退役回执。按原目录重装并启用 Guardian 或重新启动时，开机启动定义会再次运行。该流程不适用于一次性脚本，也不自动认定外部工作已经完成。

#### Windows 系统版同次开机人工核查

使用已注册的 `RelaxKonOSGuardian` 服务程序提供相同的本机核查命令。仅供提升权限的管理员使用。先核实服务已停止，并确认服务程序和配置路径属于当前安装。示例使用默认安装目录，版本号从安装记录读取。

```powershell
$record = Get-Content -Raw -LiteralPath "$env:ProgramData\RelaxKonOS\install-state.json" | ConvertFrom-Json
$agent = Join-Path $env:ProgramFiles "RelaxKonOS\guardian-service\$($record.version)\RelaxKonOS.Guardian.Agent.exe"
& $agent --inspect-interrupted-workloads
```

命令核对 SCM 停止状态、LocalSystem 服务注册、启动命令中的程序和配置路径、启动应答绑定的程序路径和配置摘要。管理员无需提供共享密钥。使用 [Windows 进程快照](https://learn.microsoft.com/en-us/windows/win32/api/tlhelp32/ns-tlhelp32-processentry32w)核对原 PID 和父进程 ID，不会打开或停止账本指向的进程。原 PID 被复用、原进程仍存活或可见的直接子进程仍在，均不能结案。无法根据快照排除已脱离的后代和外部工作。

仅在独立确认整棵进程树和外部操作都已结束后，将审查结果中的原运行号赋给 `$run`。确认开机启动选项符合预期，再执行下面的命令。

```powershell
& $agent --retire-interrupted-workload $run --verified-exit-and-effects
```

成功时仅结案该运行并保存回执。服务恢复时按保留的定义启动。不要自动确认或将核查输出批量送入结案命令。配置发生变化、启动未经确认、检查返回非零或记录不完整时，应保留现场继续核查。两种系统版在事务提交前都会重复检查服务状态、运行锁和进程。Windows 个人版没有该独立服务。

### 一次性脚本的领取与换代

提交时必须提供非空 GUID 作为 `Idempotency-Key`。Core 按当前会话和控制权校验调用方，核对运行身份，交给独立 Agent。Agent 先在独立数据目录的 `script-claims.db` 领取规范任务号，再保存排队结果并启动进程。领取表保存任务号、执行者、状态和使用 IPC 密钥计算的 HMAC-SHA256 摘要。摘要绑定主体、可执行文件路径、逐项参数、工作目录、按键排序的环境变量、超时、运行账号和稳定身份。领取库不保存这些输入原文和脚本输出。调用者应使用原号查询未知结果。

- 同号且同意图的已验证请求取回原结果。主体或意图变化返回 `guardian.script_conflict`。变更 IPC 密钥也会导致旧摘要无法复用。
- `scripts.json` 是有界结果记录，仍可含程序路径和输出。目录权限须限制到服务或用户。最近 200 条以外的已完成记录可被淘汰，活动任务不淘汰。旧号仍受领取表约束。结果不在时返回 `guardian.script_result_unavailable`，不再启动进程。每个任务号的领取记录随独立目录保留。删除整个 Guardian 状态后不再有这些证明。
- 进程换代时，Agent 先取得 `.owner.lock`，在 SQLite 写事务内核对前任队列和保留结果的任务号，把未结案领取记为中断，再通过通用协调器更换执行者、递增代次并回读。旧任务不自动重跑。中断不能证明外部副作用是否已发生或所有子进程都已退出。
- 领取时把本机内核启动标识与队列、任务号、意图摘要和执行者绑定，用 IPC 密钥单独计算 HMAC。脚本已启动但无法确认退出时，结果记为 `interrupted`，原因是 `guardian.script_exit_unverified`。正常等待只核对直接进程退出，不能据此判断自行脱离的后代或远端副作用。
- 保留和移除 Guardian 都要通过 `--check-uninstall`。领取后尚未启动也可能中断。同次系统启动内，重启 Agent、等待超时或裁剪结果均不能解除中断占用。只有原主机切换到新内核启动标识，且 Agent 成功核对原领取证明并接管后，领取才转为 `retired`。历史仍显示中断，旧任务号不能复用。不要把克隆目录当作原主机重启证明。


<a id="script-closure"></a>
### 脚本结案和卸载复核

- 领取表要求 `boot`、`boot_proof`、`closure`，队列表要求 `binding`。新队列独占创建同目录的 `script-claims.key`，Linux 权限为 0600。队列标识与密钥绑定。正常退出确认和跨启动退役在更新状态的同一事务写入结案证明，覆盖队列、任务、签名、执行者、启动标识、原领取证明和结案类型。未确认的任务不生成结案证明。
- 脚本接管和两种卸载检查逐条核对已结案记录。替换密钥、复制其他任务的证明、伪造终态或缺件均不放行。损坏时接管事务回滚，卸载检查只读，不自动补密钥。保留 Guardian 时必须一起保留领取库和证明密钥。密钥不随业务定义导出。证明针对已存在的记录，不能据此判断整套目录是否被回滚。详见[1013 验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#guardian-closure-1013)。
- 旧表没有兼容读取或自动迁移，不能通过新版脚本接管和卸载预检。对未解决的领取更换 IPC 密钥也会使接管失败。部署时需核对 Agent、安装包和数据版本。Linux 双启动验证入口为 `linux_system_guardian_boot.sh` 的 `--guardian-reboot` 场景。
- 若结果文件存在（包括空数组）但领取库缺失、损坏或无法核对，Agent 拒绝脚本请求并返回 `guardian.script_ledger_unavailable`。排查时保留现场，在 Agent 停止后核对同一份受保护目录、领取库和结果文件。不能从裁剪后的结果重建完整领取历史。工作负载和事件仍独立运行。脚本领取和输出不随工作负载定义导出。

> 当前状态：**已实现**独立 Guardian Agent 可执行体、本机认证 IPC、工作负载声明持久化、启动/停止/重启/删除、退出退避、健康检查、审计，以及 Windows/Linux 的服务部署脚本。`RunAs` 已实现为工作负载的声明字段、Server 一次性管理员认证和 Linux Agent 的受控 `runuser` 启动；Windows 跨账户令牌启动、内置 Server/Agent 的服务账户变更、正式安装包、可视化安装向导、日志轮转和完整原生服务管理仍待完成；Server 不会替代 Agent 守护任何用户工作负载。
>
> 当前 Agent 启动时必须由宿主配置 `RELAXKONOS_GUARDIAN_SHARED_SECRET`。仓库现提供 Windows/Linux 部署脚本，用于一次性注册 Server 和 Agent 系统服务、生成受 ACL 保护的配置及 IPC 密钥；最终安装包应调用这些脚本，最终用户无需手动把 Agent 配置成服务。客户端服务器中心已接入安装与维护流程，并调用发布包中的部署引擎注册系统服务；真实宿主验收见[服务器中心](../platform/RelaxKonOS.ServerCenter.Goal.md)。用户可登记任意位置的现有绝对可执行文件，或填写 Agent `PATH` 中的程序名；工作目录仍必须为绝对路径。Agent 仍拒绝 `cmd`、PowerShell、`sh` 和 `bash` 作为隐式 shell 入口。

> **面向的对象是用户后台工作负载，而非 RelaxKonOS.Server。**例如，自包含 .NET 应用可直接登记发布后的可执行文件；依赖运行时的 .NET 应用可登记绝对路径或 Agent `PATH` 中的 `dotnet` 并将 `MyApp.dll` 作为独立参数；Spring Boot 可登记绝对路径或 Agent `PATH` 中的 `java` 并使用 `-jar`、`app.jar` 等独立参数。路径不再有 Guardian 白名单；实际访问权限由目标运行账户和宿主 OS 决定。RelaxKonOS Server 的健康监控是安装程序创建的受保护基础设施规则，不会出现在用户可编辑的 workload 列表中。

### 工作区权限

已登录的工作区观察端和控制端可查询状态、定义、任务、日志、审计及可用的原生服务。日志使用 `GuardianRead`，首次查询前、订阅返回前、每个任务的轮询前和发送变化后的快照时复核工作区读取权。即使日志不变或 Agent 没有响应，失效订阅也会在下次轮询前移除。去重缓存只保存结构化快照的摘要。注销当前会话时中断其日志连接。控制设备切换后，仍有读取权的原会话可继续观察。

桌面应用还要同时拥有 Guardian 读取与管理授权和控制端角色，才可执行管理命令。只授予应用权限不改变设备角色。

工作负载增删改、启停与重启、加密定义导出和恢复、脚本提交或取消、原生服务操作及 Agent 安装计划均要求 `GuardianManage`，按请求核对当前会话、控制设备、授予时刻与租约。应用管理授权、操作系统身份与提权要求继续独立检查。控制权变更前已提交的任务可能继续运行，结果不明时先查询原任务。拒绝管理操作不会撤销已有的独立工作负载。

### 加密导出与恢复

桌面 HTTP 客户端校验用户、设备、登录、工作区和服务地址，写入另需当前控制权。恢复、重启等请求收到 401 后不随令牌刷新重发。先核对工作负载状态和操作回执。见[桌面包与 Agent 验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#workspace-recovery-1129)。

桌面端只将完整的 `guardian.workload` 密文快照交给文件选择器。选择后先检查封装，再请求确认。确认期间文件缓冲区的修改不参与提交。失去管理权限后丢弃迟到的成功和失败提示。参见[客户端与恢复验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#definition-clients-1127)。

Guardian 定义恢复只接受撤销水位为零的定义包。即使密钥、主体与宿主匹配，携带非零撤销水位的包也会在写入前被拒绝。见[恢复与清理验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#definition-watermark-1125)。

Server 在读取 Agent 定义并完成加密后、向目标 Agent 提交恢复前重新核对控制权和外部密钥绑定。提交前撤权会拒绝请求。已经发送给 Agent 的操作不能由这次检查撤回。

手机操作见 [Android 进程守护](../../Client/RelaxKonOS.Client.Android/docs/features/Guardian.md#加密定义)。

桌面端在工作负载菜单中选择“导出加密定义”，把单个 `.rkguardian` 文件保存到平台目录外。工具栏“恢复工作负载”接受不超过 256 KiB 的密文。操作要求读取和管理权限。恢复前按[独立恢复配置](RelaxKonOS.Browser.md#独立书签恢复)重新绑定同一宿主、系统账户、主体及外部密钥。密钥和加密文件分开保管。目标程序、工作目录及依赖由用户独立保留。

- `POST /api/v1.0/guardian/backups/{id}` 只允许本人运行身份的工作负载。定义可能包含敏感参数。备份不含进程、日志、脚本队列或受保护的 Server 规则。
- `POST /api/v1.0/guardian/restore` 校验工作负载用途、主体和定义。Agent 在互斥区拒绝已有 ID，禁用开机启动，保存后保持停止。用户核对程序及参数后另行启动。请求结果不确定时先刷新列表核实。
- Linux [个人版](../platform/RelaxKonOS.InstallationManagement.Design.md#linux-个人版独立-guardian)和[系统版](../platform/RelaxKonOS.InstallationManagement.Design.md#linux-系统版独立-guardian)均可在卸载时显式保留独立运行的 Guardian。重装接回同一执行者后，无需重复导入。

### Linux IPC 权限

系统部署中 Guardian 以 root 运行，Server 以独立服务账户运行。Guardian 的 systemd unit 设置 `Group` 为 Server 的服务组，并使用 `UMask=0007`；本地命名管道对应的 Unix 套接字由 root 拥有，仅 root 和该服务组可连接，不向其他用户开放。安装器随服务账户生成这一配置；用户态部署仍由同一 UID 使用私有权限。Server 将 IPC 权限拒绝转换为 `guardian.agent_permission_denied`，客户端提示修复服务器安装后刷新，而不是未处理的 HTTP 500。

### Windows 系统版的 Server 监护授权

系统服务安装器先保护 Guardian 数据目录，再把系统计算的 Server 服务 SID 写入 `protectedServerMonitor.serverServiceSid`。即使服务已经注销，Agent 仍可用该 SID 创建受限管道。Windows 监护配置缺失服务 SID 或格式无效时启动失败。安装器在服务启动并比对运行程序后，发布 `server-monitor.enabled`。内容是服务名和回环健康地址，两行均以 LF 结束，编码为无 BOM 的 UTF-8。Agent 每次检测都核对这两行与内存中的监护配置完全一致。文件缺失、不可读、被替换为链接或内容不符都会暂停对 Server 的检测和重启，不停止用户工作负载。检测和服务重启期间保持只读句柄，安装器等待句柄释放后才可撤销。Windows 维护停服时先停止 Guardian，避免旧监护进程拉起正在停用的 Server。

该授权只负责监护开关。Windows 系统版将发布包的 Guardian 文件复制到独立目录，逐文件比对 SHA-256 和访问权限后才发布。相同版本只能复用相同文件。系统版可用 [卸载交接](../platform/RelaxKonOS.InstallationManagement.Design.md#windows-系统版独立-guardian) 保留同版本执行者。

### Windows 正式部署布局

Windows 部署脚本默认采用以下布局。它只注册服务和生成机器配置；发布/安装包必须先将两个 self-contained 发布产物放到对应位置。

```text
C:\Program Files\RelaxKonOS\
├── server\RelaxKonOS.Server.exe
├── guardian\RelaxKonOS.Guardian.Agent.exe  # 输入文件
└── guardian-service\<version>\RelaxKonOS.Guardian.Agent.exe  # 服务运行目录

C:\ProgramData\RelaxKonOS\
├── guardian\guardian.json       # 安装程序生成，ACL 保护
├── guardian\server-monitor.enabled  # 安装器核验运行程序后发布
└── workloads\                    # 用户的受守护应用发布目录
```

在管理员 PowerShell 中运行 `deployment\windows\Install-RelaxKonOSServices.ps1 -GuardianVersion <发布版本>` 即使用这套默认布局。若 Server 监听端口不是 `5000`，传入 `-ServerPort <端口>`。framework-dependent .NET 或 Java 可直接登记绝对路径的 `dotnet.exe` / `java.exe` 与应用发布目录。
>
> - 即时进程查看与结束任务：[`RelaxKonOS.TaskManager.md`](./RelaxKonOS.TaskManager.md)
> - 安全与权限提升：[`RelaxKonOS.Security.md`](../platform/RelaxKonOS.Security.md)
> - 内置应用通用约束：[`RelaxKonOS.BuiltInApplication.Conventions.md`](../development/RelaxKonOS.BuiltInApplication.Conventions.md)

---

## 1. 定位和边界

`RemoteProcessGuardian`（应用 ID：`relaxkonos.processguardian`）提供“定义 → 验证 → 部署 → 启动 → 健康检查 → 自动恢复 → 日志/审计 → 停用”的服务化闭环。它借鉴 PM2 的进程清单、启动恢复、生态配置与实时日志，以及 systemd/Windows 服务的启动类型和依赖模型。

PM2 将守护进程清单持久化并在主机重启后恢复，且支持实时及落盘日志。[PM2 Process Management](https://pm2.io/docs/runtime/guide/process-management/) [PM2 Log Management](https://pm2.io/docs/runtime/guide/log-management/)

任务管理器面对“主机当前所有可见进程”，可直接结束；守护管理器面对“已登记的工作负载”，关心所需状态、退出原因、重启预算、依赖和启动恢复。两者必须互相链接，但不得共享可变状态或绕开各自权限。

### 1.1 v1 范围

| 项目 | 说明 |
|---|---|
| Guardian workload | 可执行文件、脚本解释器或受控命令；工作目录、参数、环境引用、`RunAs` 运行账户、启动依赖、重启策略、健康检查、日志策略 |
| 生命周期 | 验证、启用/禁用、启动、优雅停止、强制停止、重启、重载（仅声明支持时）、开机恢复 |
| 可观测性 | 当前/期望状态、PID、退出码、重启次数、CPU/内存、健康结果、事件时间线、stdout/stderr 实时与历史日志 |
| 原生服务 | 列表、详情、启动/停止/重启、启动类型读取；通过适配器管理，而不将服务配置伪装成 Guardian 定义 |
| 安装 | 安装或修复 **RelaxKonOS Guardian Agent**（不是任意第三方应用）；用户工作负载由 Agent 部署和守护，Server 与 Agent 自身作为受保护内置项管理 |

不支持在 v1 中把已有任意进程“接管”为守护对象、编辑系统关键服务、储存运行账户密码、在客户端启动宿主进程，或把 Windows `.bat`/shell 文本直接注册为服务。

---

## 2. 运行模型

为确保 Server 重启或用户登出后仍能守护工作负载，守护功能不能依附在 `RelaxKonOS.Server` 进程内。目标架构是一个独立的本机 `RelaxKonOS.Guardian.Agent`：Ubuntu 上为受限 systemd service，Windows 上为 Windows Service。Server 以仅限本机、相互认证的 IPC 向 Agent 下达结构化命令；Agent 才是子进程父级和日志捕获者。

```text
RemoteProcessGuardian (Client UI)
       │ HTTPS + JWT
RelaxKonOS.Server: Guardian endpoints
       │ 授权 / 验证 / 审计 / 定义仓储
       │ local authenticated IPC
RelaxKonOS.Guardian.Agent
       ├─ Supervisor（子进程、重启、日志、健康检查）
       ├─ systemd adapter (Ubuntu)
       └─ SCM adapter (Windows)
              └─ workload / native service
```

Agent 的身份和 IPC 端点不得被普通用户读取或连接。Agent 只接受来自已验证 Server 的请求，拒绝原始 shell 命令；Server 也只能将通过验证的 `ProcessDefinition` 编译为 `LaunchSpec`。

### 2.1 状态机

```text
Draft → Validated → Disabled ⇄ Starting → Running ⇄ Degraded
                           │       │          │
                           │       └→ Stopping → Stopped
                           └──────────────────→ Failed

Failed -- restart budget available --> Backoff → Starting
Failed -- budget exhausted ---------> CrashLoop
```

- **desired state** 由用户动作或“开机启用”决定；**actual state** 由 Agent 事件决定，不能由 UI 乐观伪造。
- 优雅停止先发送平台适当的终止请求，等待 `StopTimeout`，超时后才允许经确认的强制终止整个子进程树。
- 每次启动记录 generation；同 PID 复用或旧事件不得覆盖新 generation。

### 2.2 守护定义

Windows 启动脚本或工作负载时，以 Agent 当前令牌核对 SID 和账户名（短名或完整账户名）。服务环境中的机器账户名不能代表本地令牌。两项必须同时匹配，未启用跨账户启动。

Agent 读取和发布 `workloads.json` 时核对单链接普通文件、文件身份和 SHA-256 摘要，最大 16 MiB，与保留运行的卸载检查一致。Linux 还要求文件归执行账号所有，组和其他用户不可写。读取列表、导出定义、启动和变更前核对已加载版本。文件原地改变或替换后，旧 Agent 拒绝这些操作。显式停止已跟踪的进程仍可用。发布前重新核对旧版本，落盘后读回新版本再返回成功。目录仍须限制写权限，应用层复核不能替代对其他写入者的排他控制。发布后读回失败不能推断写入已回滚，须先核对现场再决定是否重试。

临时缺少可执行文件或工作目录不会释放定义 ID。受影响的负载保留资源问题码，无法启动时不分配进程号。保存或删除其他定义不会移除它。补齐资源后可以重新请求启动。备份读取遇到不可核实的快照返回 HTTP 503，只有确认负载不存在才返回 404。恢复回执核对完整定义，包含参数顺序、身份、健康检查和停用的开机启动标志。

Agent 在启动任何负载前检查整份 `workloads.json`。重复 ID（含同一 GUID 的不同写法）返回 `guardian.definition_conflict`，无法读取、反序列化或未通过定义结构与身份校验的文件返回 `guardian.definitions_unavailable`。此时状态接口仍显示 Agent 在运行，并携带问题码。负载列表和变更均被拒绝，原文件保留。脚本、审计、已有事件读取和 Server 监护独立运行。停下 Agent、核对并修正文件后再启动。正常运行时也拒绝用另一种 GUID 写法新增同一负载。

`ProcessDefinition` 是 Protocol 中版本化、可审计的声明，最小字段如下：

| 组 | 字段 |
|---|---|
| 标识 | 系统生成且不可变的 `Id`、用户可读的 `Name`、显示名/描述本地化键、标签、DefinitionVersion；不记录 Owner |
| 启动 | `ExecutablePath`、结构化 `Arguments[]`、`WorkingDirectory`、`Interpreter`、环境变量（值或 SecretReference）、`RunAs` |
| 可用性 | `EnabledOnBoot`、依赖项、`RestartPolicy`、最大重启次数、窗口期、退避上限、启动/停止超时 |
| 健康 | 无/进程存活、HTTP(S)、TCP；间隔、超时、连续失败阈值、初始宽限期 |
| 日志 | 捕获 stdout/stderr、结构化格式、单文件大小、保留数、保留天数、脱敏规则 |
| 安全 | 保存后的可执行文件绝对路径与存在性、目标账户实际访问权限、能力标记、配置修改所需确认级别 |

参数永远是数组而不是命令字符串，禁止 shell expansion、`cmd.exe /c`、`sh -c` 等隐式解释器。脚本必须明确选择已批准解释器和绝对路径。敏感环境变量只存 `SecretReference`，由 Agent 在启动瞬间从 OS 安全存储解析，API、数据库、日志和 UI 一律只显示占位符。

`Id` 是工作负载的机器标识，用于路由、持久化和审计；创建时自动生成，编辑时不可修改。`Name` 是用户填写、可变更的显示名称，可重复但应保持便于运维人员识别。创建与编辑界面只暴露 `Name`，技术 ID 仅在诊断或审计详情中按需展示。

### 2.3 `RunAs`：简化授权模型

`RunAs` 指定子进程实际使用的宿主 OS 账户，不是 RelaxKonOS 内部角色。创建工作负载时默认填入当前登录用户的规范化宿主身份。旧定义缺失该字段时标记为“需要迁移”：在下一次编辑、启用或启动前，界面必须要求显式选择 `RunAs`，不能悄然继续继承 Guardian 的服务账户，也不能自动改成编辑者。Linux 使用登录名（包括 `root`），Windows 使用规范化的本机/域账户标识；Server 必须先通过 `IIdentityProvider` 解析账户是否存在、已启用且属于当前平台，不能把自由文本直接交给启动器。

授权规则刻意保持为两条，不引入账户白名单、工作负载到账户映射或新的 RBAC：

| 请求者 | 目标 `RunAs` | 是否需要再次输入管理员凭据 |
|---|---|---|
| 任意已登录用户（包括 `root`/宿主管理员） | 自己 | 否 |
| 任意已登录用户（包括 `root`/宿主管理员） | 任意其他有效宿主账户（包括 `root`/`Administrator`） | 是 |

管理员认证对话框不按平台预填账户；任何跨账户指定都必须在该次提交中输入实际管理员密码。Server 立即通过统一 `IHostAdministratorAuthenticator` 验证凭据和当前宿主管理资格，并只把成功/失败结果用于本次定义变更。密码不写入定义、SQLite、审计、日志、浏览器存储或 Agent IPC，也不缓存为令牌；失败时不泄露账户是否存在。

用户工作负载不设 Owner、路径根或逐工作负载 ACL：任意已登录 RelaxKonOS 用户均可创建、修改、启动、停止、删除任意工作负载，也可停止 RelaxKonOS 自身登记的工作负载。`RunAs` 是唯一的额外认证点；管理员密码只授权这一次跨账户保存，不会在之后的启动、重启或开机恢复时再次索要。

Agent 只接受 Server 已批准、已规范化的目标身份，并在启动前再次检查可执行文件、工作目录、日志目录的实际访问权限。Linux 启动器以受控的补充组、UID/GID 切换后 `exec`；Windows 启动器只能使用 OS 可获得的非交互式主令牌。若平台无法为目标账户安全取得该令牌、账户被禁用，或路径 ACL 不允许访问，则拒绝启动并返回稳定问题码；不得为绕过该限制向用户索取、保存或转发目标账户密码。这里的“可任意指定”指授权策略不另设账户白名单，仍以宿主 OS 的账户状态与执行权限为最终边界。

RelaxKonOS 内置程序（包括 RelaxKonOS.Server 和 Guardian Agent）也支持同一套 `RunAs` 决策，但它们属于受保护内置项：其账户配置保存于安装器管理、ACL 保护的主机配置，而不写入用户工作负载定义；变更后必须显示受影响服务并明确确认重启。为它们指定其他账户时同样需要一次管理员认证。任何用户工作负载都不能借此修改 Server/Agent 的服务定义或取得原生服务控制能力。

---

## 3. 平台适配与安装

| 能力 | Ubuntu | Windows |
|---|---|---|
| Guardian Agent | `relaxkonos-guardian.service`，由 systemd 在开机启动 | `RelaxKonOSGuardian` Windows Service，SCM 管理 |
| workload 启动 | 独立托管进程按参数列表启动，跨用户使用 runuser | 独立托管进程使用结构化 `ProcessStartInfo` 启动，按持有的进程句柄停止进程树 |
| 原生服务读取/控制 | `systemctl`/D-Bus 适配器，白名单单元 | `ServiceController`/SCM 适配器，白名单服务 |
| 重启语义 | Agent 统一执行；不依赖单元 `Restart=` | Agent 统一执行；不伪造每个 workload 为 SCM 服务 |
| 安装/修复 | 包管理器安装 Agent unit，`systemctl enable --now` | 签名安装包注册 Agent service；SCM 设置自动启动 |

Windows 的 SCM 支持服务的 `auto`、`demand`、`disabled`、`delayed-auto` 等启动类型和依赖；设计只在原生服务适配器中映射这些含义，不把它们错误映射为普通进程。[sc.exe create 参考](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/sc-create)

### 3.1 安装流程

1. 首次服务器安装可选择或跳过 Guardian；之后使用服务器中心的“组件”页补装或移除。进程守护应用在 Agent 未安装或未配置时提供“打开服务器中心”。服务器中心暂不可用时可原地重试。找不到服务器中心时，用户可选择“打开应用安装器”查找服务器中心。
2. 组件页读取宿主安装选择与进程运行状态；提交前重新核对安装身份和配置。
3. 固定 SSH 启动器或本地宿主提权通道执行 `configure`，使用当前版本包内的 Agent，不由 Server HTTP 请求执行安装命令。
4. 所选 Agent 必须通过认证 IPC 状态检查；普通修复和升级保留组件选择、定义与日志。
5. 配置失败恢复旧监听和组件选择；移除停止工作负载并保留定义与日志。Windows 个人模式当前不支持 Guardian。

完整规则见 [安装管理设计](../platform/RelaxKonOS.InstallationManagement.Design.md)。

运行用户和服务账户仍是安全边界。`RunAs` 依 §2.3 的规则授权，并始终以非交互式后台进程运行：Windows 服务位于 Session 0，不能假定可访问交互桌面；Linux 需处理账户不存在、被禁用和补充组初始化。管理员认证只证明“允许本次指定目标账户”，不替代 OS 对启动令牌、文件 ACL、符号链接和实际执行权限的检查。

---

## 4. UI、接口与数据

桌面宿主在 Guardian 请求期间监听连接失效。切换账号、工作区、登录会话或服务器时取消在途调用，即使切回原账号，也不再交付旧请求的成功回执。运行身份的管理员确认框在连接失效或所属窗口关闭时取消，程序和工作目录选择也会丢弃失效后返回的路径。取消客户端请求无法撤销服务端已接收的操作，恢复或修改结果不明时请先核对任务列表。

从桌面包 `1.1.5` 起，连接失效会分别关闭 Guardian 任务窗口和独立日志窗口。已经打开的系统文件选择器可能仍在屏幕上，失效后返回的文件不会用于新恢复请求。备份导出在打开输出和截断文件前复核窗口与管理权限。已开始的写入没有回滚保证。

日志窗口支持选择和复制文本，长行自动换行。Ctrl+F 选中筛选词，Esc 清空筛选。筛选在本地匹配整行，忽略大小写。暂停显示时仍接收日志，保留当前阅读内容与最新快照。恢复显示后沿用筛选词，即使已断开也能查看断开前的最新快照。同一会话内日志流断开后，选择“重新连接”可在原窗口重新订阅同一任务，保留筛选条件。遇到临时连接故障（例如 HTTP 503）时可继续阅读原日志。手动或自动重连在协商时收到 HTTP 401 或 403，客户端会停止这次重试，清空显示内容和暂停缓存，退出暂停并提示访问被拒绝。服务端主动结束订阅本身只表示断开。

首次订阅与自动重订阅共用相同的快照接收规则。若订阅请求尚未返回时已收到日志推送，桌面保留推送内容，丢弃该次迟到的订阅应答。判断依据是本次订阅期间是否收到推送，不依赖日志时间戳。窗口关闭或连接失效时，日志流停止等待访问令牌，已发出的会话刷新由认证服务继续处理。

#### Linux 系统版日志断线验收

使用具备 .NET 10、ASP.NET Core 10、iproute2 和 systemd-nspawn 的隔离 Ubuntu。在仓库根目录构建测试客户端，使用全新输出目录，归档仅包含测试所需的托管程序集与 .NET 运行配置。将 `nspawn`、`bundle`、`sha256` 设为 nspawn 绝对路径、可信 Linux x64 Server 包绝对路径和对应 SHA-256。服务端脚本使用独立 systemd、临时根目录和私有网络。

```bash
tests=Tests/Client/RelaxKonOS.WindowPreviews.Tests
dotnet build "$tests" -c Release
peer=$(mktemp --suffix=.tgz)
(cd "$tests/bin/Release/net10.0" && tar czf "$peer" -- *.dll RelaxKonOS.WindowPreviews.Tests.{deps,runtimeconfig}.json)
sudo systemd-run --quiet --wait --pipe --collect --property=Delegate=yes \
  --working-directory="$PWD" unshare --mount --propagation private \
  bash Tests/Deployment/linux_system_guardian_boot.sh "$nspawn" "$bundle" "$sha256" --guardian-stream "$peer"
```

默认示例用 `--guardian-stream` 安装系统版 Server 和独立 Guardian。将该选项替换为 `--guardian-stream-user` 可复验个人版。个人版由 UID 1100 的普通用户安装，通过 `configure --network lan` 在隔离网络内开启监听，核对 Core 和 Agent 的属主、可执行文件、启动时间及 Agent 管道的对端身份。两个模式均生成一次性 PAM 账号口令，经标准输入交给普通用户运行的桌面客户端。HTTP 仅用于无默认路由的两端测试网络，测试网卡为 `rkcore` 与 `rkpeer`。检查断线前后连接、任务日志、两次独立登录与单一会话撤销，核对失效会话的窗口重新订阅被拒绝后清空暂停日志，随后删除任务并清空卸载。系统版核对阶段回执，个人版核对启动器退出结果、两个进程及安装和状态目录均已移除。脚本清理临时系统，客户端归档由调用方保管。

Windows 系统版在空白虚拟机上用 PowerShell 7 运行 [WindowsStatelessAcceptance.ps1](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，指定 `-Mode windowsSystem -Bundle <解包目录> -ConfirmMachineChanges -ExerciseGuardianStream`。先将 RelaxKonOS.WindowPreviews.Tests 的 win-x64 自包含发布文件放在脚本旁的 `desktop` 子目录。测试使用回环管理接口和临时普通账号，在两个独立登录中订阅同一作业。首个登录被服务端撤销后，第二个仍应收到新标记，原登录不能再订阅或保留暂停的历史日志。脚本会卸载该次安装并删除测试数据。范围及输出见[第 774 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#guardian-windows-774)。

桌面端按 Ctrl+F 查找任务，空格分隔的关键词可分别匹配任务名、ID、PID、运行账户、程序路径和工作目录。按 ↓ 进入首个匹配项，Esc 清空筛选。刷新沿用当前关键词。

桌面端任务列表优先展示名称、操作、状态和 PID。点击名称旁的“…”或按 Shift+F10 打开任务菜单，先显示日志和编辑入口，再列出运行控制，删除单独分组。Esc 返回操作按钮。只读用户可以查看日志。运行账户与文件访问说明可在新建按钮的提示中查看。

启动、停止或重启后自动刷新列表，按任务 ID 选中仍存在的目标并滚入视野。自动刷新保留操作反馈，读取失败时另行显示读取错误。未收到明确结果时，先检查任务状态。手动刷新只读取当前状态，不重新提交操作。

新建和编辑任务时，保存会定位第一个空白必填项。填写后提示消失。保存期间暂停编辑，失败后保留草稿并在按钮上方显示原因。长提示可独立滚动。

桌面端可从任务行的操作菜单直接启动。停止和重启前各确认一次，显示任务名称、ID 和中断影响。确认后重新检查列表中的目标及管理权限。提交后重新读取任务状态并定位到同一任务，结果不确定时不自动重试。

桌面端删除守护任务前显示一次确认，列出名称和 ID，说明停止任务并删除配置的影响。取消、窗口关闭、管理权限失效或当前列表中的目标被替换时不提交。删除失败时保留错误，成功后重新读取列表。

Agent 在自己的数据目录保存 `workload-events.db`，独立记录 GUID 工作负载故障与恢复。私有 IPC 只交付状态变化，Core 通过持久游标确认，详见[告警回补协议](RelaxKonOS.EventAlertCenter.md#83-guardian)。未配置健康检查的工作负载不以启动请求成功作为已恢复证据。

### 4.1 信息架构

```text
概览（运行数 / 异常 / 最近事件）
├─ 受守护工作负载（列表、筛选、批量安全操作）
├─ 新建 / 编辑向导（命令、生命周期、健康、日志、审查）
├─ 原生服务（只读默认；按许可控制）
├─ 日志与事件
└─ Agent（状态、安装/修复、版本、诊断）
```

编辑向导的最后一步是不可绕过的“审查”：显示规范化后的可执行路径、每个参数、可访问路径、端口健康检查、重启预算、秘密引用数量，以及 `RunAs` 的请求账户、实际账户和权限检查结果。只要把 `RunAs` 改为非当前登录身份，审查页就在提交前显示管理员账户/密码的一次性认证框（账户不按平台预填）；认证框不支持“记住密码”。启动/停止/重启的单项操作可立即执行；批量操作和强制停止要求展示影响列表。

### 4.2 服务端契约（拟定）

Protocol 放于 `Shared/RelaxKonOS.Protocol/ProcessGuardian/`，仅以 DTO、路由和问题码暴露。拟定端点：

| 方法 | 路由 | 权限 |
|---|---|---|
| GET | `/api/v1.0/guardian/status` | `server.guardian.read` |
| GET/POST | `/api/v1.0/guardian/workloads` | read/manage |
| GET/PATCH/DELETE | `/api/v1.0/guardian/workloads/{id}` | read/manage |
| POST | `/api/v1.0/guardian/workloads/{id}/{start|stop|restart|reload}` | `server.guardian.manage` |
| GET | `/api/v1.0/guardian/workloads/{id}/logs` | read |
| GET | `/api/v1.0/guardian/services` | `server.services.read` |
| POST | `/api/v1.0/guardian/services/{id}/{action}` | `server.services.manage` |
| POST | `/api/v1.0/guardian/agent/installation/{plan|execute}` | `server.guardian.install` |

创建或更新定义时，`RunAs` 是持久化字段；任何用户为其他账户指定 `RunAs` 时，POST/PATCH 都额外携带一次性的管理员认证数据。认证错误统一返回 `guardian.run_as_admin_authentication_failed`，缺少认证返回 `guardian.run_as_admin_authentication_required`；账户无效、平台无法启动或路径无权访问分别使用不同问题码，不能把密码或账户探测细节返回给客户端。

当前实现的定义读取及成功 upsert 回执携带完整 `Definition`，upsert 的回执来自 Agent 此次实际持久化的规范定义。`GET /workloads`、工作负载日志与审计读取失败返回显式问题（Agent 不可用等为 503，工作负载不存在为 404），不以成功空数组替代失败。日志 Hub 初次读取失败不注册订阅，后续读取失败保留上次快照；客户端可根据独立状态读取显示过期事实。

`IProcessGuardianService`（Server）和 `IGuardianAgentClient`（IPC）实现两层边界。当前实现以受共享机密认证的本机 named pipe（Unix 上由 .NET 映射为本机 socket）传递一行 JSON 请求/响应；`GuardianAgent:SharedSecret` 必须由受保护的宿主配置注入，Agent 从 `RELAXKONOS_GUARDIAN_SHARED_SECRET` 读取，绝不写入仓储或 HTTP DTO。

调用超时、取消、断线和幂等键必须贯穿两层；Agent 事件通过 Server 过滤后使用 SignalR 推送。只有日志尾部/增量事件可流式传输，历史日志按游标分页并应用大小限制。

`ProcessDefinition`/`LaunchSpec` 增加已规范化的 `RunAs` 标识及实际生效身份的只读回显。用于任何跨账户指定的管理员账户名和密码是一次性 HTTP 请求数据：只在 Server 的 HTTPS 边界内校验，绝不进入 `ProcessDefinition`、`LaunchSpec`、SQLite、重放快照或 Agent IPC。Agent 不重新解释 UI 权限规则，只验证 IPC 对端、目标账户与平台启动条件；这样 Server 是唯一的授权决策点，Agent 是唯一的进程创建者。

SQLite 是声明、审计和历史摘要的数据来源；Agent 在本机持有可重放的最小运行快照，以便 Server 不可用时仍按已批准定义恢复。Agent 恢复 Server 连通后上报 generation、实际状态和未上送事件，由 Server 幂等合并。原始日志留在 Agent 的受限目录，按策略滚动；数据库只保存索引、校验和短摘要。

---

## 5. 权限、可靠性和验收

[实时日志](../architecture/RelaxKonOS.Protocol.md#guardianlogs-hubhubsguardian-logs)在工作区内按登录和应用身份订阅。交出控制权后保留有效的观察权限。服务端读取前固定本轮订阅，读取后逐个复核，重连不接收前一次轮询结果。每个订阅仅记录上次交付的快照摘要，发送失败不会推进该订阅的摘要。日志内容不变也会检查权限。撤权时移除对应订阅，并向仍连接的客户端发送访问终止通知。桌面清空暂停内容并停止自动重试。见[回环与撤权复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#guardian-logs-1105)。

Guardian HTTP 请求通过公共观察作用域核对主机、主体、工作区、设备、登录和应用身份。只读请求要求当前观察权限，管理请求还须持有控制权。身份解析与运行账号授权完成后再次检查脚本和定义写入资格。备份与恢复还要求独立恢复密钥绑定和稳定运行身份不变。响应禁止缓存。等待 Agent 时注销、切换请求主体或失去所需控制权，服务端拒绝交付结果。

已受理脚本的生命周期由 Agent 管理。原请求中断或收到拒绝回执时，不能据此认定任务未执行。应以原任务号重新查询，重试同一意图时沿用原幂等键。见[独立运行、加密恢复及卸载预检](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#guardian-session-1104)。

新增权限：

| 权限 | 允许内容 |
|---|---|
| `server.guardian.read` | Agent、工作负载、日志和事件的只读访问 |
| `server.guardian.manage` | 创建/修改定义、启停/重启受守护工作负载、日志策略 |
| `server.guardian.install` | 安装、修复、升级 Guardian Agent |
| `server.services.read/manage` | 现有系统服务的读取/控制；与 Guardian 权限分离 |

- `RunAs` 不新增权限名：只按 §2.3 判定“自己/一次性管理员认证”，不引入账户白名单、Owner 或逐工作负载 ACL。
- 创建、修改 `RunAs`、每次启动结果和实际生效身份均写入审计；管理员认证仅记录“已验证管理员身份”和管理员账户标识，不记录密码或可复用凭据。
- 除 §2.3 所定义、通过安装器受保护配置修改的内置程序 `RunAs` 外，禁止用户用 Guardian 改写 RelaxKonOS 自身、SSH、登录、网络、防火墙、Docker 等受保护服务；其他受保护服务仍需未来显式白名单和专门的高风险策略。
- 工作目录必须是存在的绝对路径。运行文件可填写存在的绝对路径，也可填写不含路径分隔符的程序名（如 `dotnet`、`java`）：Agent 仅从自身服务启动环境的绝对 `PATH` 条目中解析它，解析成功后立即将结果规范化为绝对路径并持久化。不会加载交互式 shell 或用户 profile；Linux 的 `runuser` 启动会继承该环境。因此后续启动不依赖 `PATH` 顺序，也不会因同名程序替换而改变目标。日志路径和健康检查 URL 仍做规范化与访问权限验证。没有 Guardian 路径白名单，符号链接、网络共享、临时目录是否可用由目标账户的 OS 权限及实际启动结果决定。
- 日志需速率限制、大小上限、轮转和敏感值清洗；健康检查不得携带未掩码的 URL 密钥。
- 因配置无效、权限不足、二进制缺失、退出非零、健康检查失败、重启耗尽而失败时，界面显示稳定问题码与下一步建议，审计留完整安全诊断。

实施顺序：先实现 Agent 安装/IPC/status 与只读工作负载；再实现定义校验、启动/停止/重启、日志和状态机；接着实现 §2.3 的 `RunAs` 身份解析、一次性管理员认证、平台启动器和审计；再加重启/健康/开机恢复；最后接入原生服务适配器和 UI 向导。验收必须在 Ubuntu 与 Windows 各验证 Agent 重启、主机重启、崩溃退避、进程树清理、日志轮转、Server 暂时不可用、权限拒绝、秘密脱敏、审计重放，以及以下 `RunAs` 场景：任意用户指定自己、任意用户指定他人但管理员认证成功/失败、账户或路径不可用、受保护 Server/Agent 账户变更需确认重启。
