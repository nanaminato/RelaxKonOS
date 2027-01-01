# 安装组件、设置与修复

更新日期：2026-10-25。服务器中心安装管理的实施规范；Android 页面细节由 Android 自有文档维护。

组件中心的统一入口设计见[组件中心](RelaxKonOS.ComponentCenter.Design.md)。其 CC-07 仅聚合自身组件的状态与维护入口；Server/Guardian/Helper 的部署、升级和修复仍由本文及服务器中心负责，不能依赖正在替换的 Server 执行自身升级。该聚合尚未实施。

## 产品入口

管理安装分为详情、组件、安装设置和维护。首次安装提供 Guardian 可选项；后续在组件页补装或移除。进程守护应用的未安装状态链接到组件管理，同一个部署流程处理两个入口。

桌面服务器中心的 SSH 系统安装向导不再要求选择文件范围或填写白名单，WindowsSystem / LinuxSystem 默认管理所有本地文件。Linux 向安装器同时提交手动授权、宿主管理员和 root 三类 `full` 策略，Windows 提交本地磁盘 `full` 策略；自动模式预检最终选择系统安装时也采用该设置。确认页显示全部本地文件及身份权限说明。普通操作继续遵循登录用户的 OS 权限，特权操作继续校验现有授权来源，不因扩大路径范围而跳过认证。LinuxUser 与 WindowsUser 保留原有用户模式权限策略；维护页及命令行仍可显式配置受限范围。

WindowsSystem、LinuxSystem 和 LinuxUser 支持 Guardian；WindowsUser 当前不支持，界面不得提供不可执行选项。发布包继续携带同版本 Guardian 文件，选择决定是否部署与启动，不决定包内文件是否存在。

## 状态与操作

安装记录保存 guardianEnabled，升级与普通修复继承已有选择。显式配置操作修改选择；未安装、停止、故障和未知必须区分。实际服务列表依据安装记录返回，能力矩阵只描述支持范围。

配置通过现有固定 SSH / 本地提权部署通道执行，必须校验安装 ID、获取独占锁并保存操作记录。配置不下载新版本；补装使用当前版本文件。移除前确认工作负载将停止，定义和日志默认保留。

普通修复恢复所选组件，不隐式补装未选 Guardian，不更改监听地址、权限和证书身份。重新生成证书是显式高级修复动作。

## 安装设置

安装设置支持监听端口、本机 / 局域网访问、Guardian 选择、系统模式文件访问策略与白名单，以及可核实的自动启动选择。设置先读取宿主记录，不用 UI 默认值覆盖未知信息；白名单从受保护的 Helper 策略读取，读取失败不允许保存该策略。目录迁移和安装模式转换使用专门流程。

系统模式自动启动决定服务是否随系统启动，不停止本次正在运行的 Server；Windows 个人模式控制当前用户登录启动。PrivilegedHelper 保持系统服务可用。Linux User 不提供系统级自动启动和系统文件权限编辑。

防火墙添加和移除使用独立 `firewall` 动作，校验安装 ID、锁和回执，不重启 Server。只操作可证明属于安装器的规则：Windows 精确名称与 Group、UFW/iptables/nft 的受管标记、firewalld 的受保护 rich-rule 所有权记录。既有 firewalld 无标记端口规则不被认领或删除；不启用宿主防火墙。更改端口后显式移除旧受管规则，再为新端口添加。

配置提交显示当前值与目标值以及重启影响。配置变更失败应恢复原配置；不得在实际验证前发布新安装状态。网络或证书变化后重新核对连接地址和证书信任。

## 修复验收

修复展示涉及组件与重启影响。分别验证 Server 健康及所选 Guardian 的运行 / 认证 IPC；Server HTTP 健康不能代替 Guardian 健康。Linux User 同时核验私有控制 socket 和 TCP 健康。保留 JWT、审计身份、Guardian 定义和日志。

不提供 ZIP 时重新应用已部署服务与配置；提供 ZIP 时恢复程序文件。包必须匹配当前版本、运行架构和安装模式，恢复前校验完整文件清单及哈希，只复制声明的程序文件，不遍历持久数据链接。桌面本地入口流式上传本地 ZIP，SSH / Android 接收宿主上的 ZIP 绝对路径。版本不匹配或清单损坏拒绝执行，不隐式升级。当前不提供自动逐文件诊断或目录迁移。

### Windows 部署互斥

安装、升级、配置、修复、回滚和卸载使用相同的命名对象检查。系统版对整机生效，个人版对同一用户 SID 的所有登录会话生效。冲突在读取安装记录前返回错误。操作结束或进程退出后由系统回收句柄。重试前应重新核对安装身份和未决事务。互斥不代替安装 ID 校验、组件回执、卸载前复核或故障恢复。旧版本的独立脚本和用户在原生管理工具中进行的更改不受这一检查约束。

## 实施检查

- 首次不选 Guardian，Server 正常运行且不启动 Guardian。
- 补装后 IPC 可用；移除停止工作负载并保留定义。
- 升级、修复及回滚保持组件选择。
- 设置读取失败禁止保存；安装 ID 变化禁止旧窗口写入。
- 网络配置失败恢复原监听配置和运行状态。
- WindowsUser 不显示 Guardian；LinuxUser 不承诺系统级开机启动。

实施进展和未完成验收必须单独记录，不将本规范视为已实现证明。

## 当前实施范围与验证

当前代码已接入上述组件、安装设置、独立防火墙和同版本包修复入口，覆盖桌面本地管理 / SSH 管理 / Android 维护。共享请求包含 `configure`、`firewall`、可空 `guardianEnabled` / `autoStart`：null 保留选择，false 跳过、移除或禁用启动。宿主快照分别返回选择和进程运行状态；进程运行状态不等同于认证 IPC 健康。

安装记录必须显式保存组件选择；缺少该字段时不猜测为已选择，也不通过旧格式解析或迁移适配继续维护。预发布旧记录需按当前安装契约重新部署；Linux 记录丢失时可从可信宿主配置恢复选择。

部署成功时对所选 Guardian 执行宿主本地 `guardian-health` 认证 IPC 检查。指定主机配置或环境文件时仅读取该文件，未指定时读取进程环境。必须显式启用并提供管道名和密钥，未启用或认证失败返回 70。配置失败恢复原监听地址、启动选择、组件选择与文件白名单，恢复核验失败明确要求处理，不发布目标状态。

受控验证包括协议序列化、Linux 参数映射、Windows 注册 / 移除分支、三种模式配置失败恢复、跳过 Guardian 的安装记录恢复、本地配置提交前状态复核、桌面视图回归、Guardian IPC 读取及 Android 维护契约测试。桌面 / Server / Android 构建已通过；图像编解码已迁至 SkiaSharp，Server 不再残留 ImageSharp 依赖告警。

2026-10-14 在用户授权的 Debian 13 x64 主机验证：系统模式跳过 Guardian、补装认证 IPC、以普通 UID 运行工作负载、移除停止工作负载并保留定义、升级与普通修复保持选择、同版本 ZIP 恢复损坏 DLL；端口冲突后的监听、自动启动、组件与白名单恢复；独立 nft 删除仅移除受管规则且保留另一规则。通过 nanami 的 SSH 会话验证 Linux User 首次安装、Guardian 配置、连续维护与同版本程序恢复。测试使用独立业务数据目录，没有移除旧业务数据。

Linux User 的 TCP 与私有 socket 均通过真实检查，LAN 配置后从开发机访问受保护 API 得到预期的认证要求；本机健康端点保持仅 loopback 可访问。最终测试版本为 `0.1.0-dev20261014-05`。系统模式 DLL 再次恢复后核对监听、组件、启动、权限设置、JWT / 审计身份以及 Guardian 定义保持不变。Linux 专用锁和数据链接恢复回归测试在主机通过。

真实 Windows 系统 / 个人模式、宿主重启后自动启动以及完整客户端登录重连仍需独立验收。该测试机 root SSH 登录关闭、nanami 没有 sudo 权限；系统模式通过已授权的 `su` 管理会话运行固定启动器，普通用户模式使用 nanami SSH，未声称桌面系统模式 SSH 提权链路已验收。Windows 个人模式不支持 Guardian。Linux User 发布包包含 Server 与 Guardian，不包含系统 Helper。


## 发布包完整性问题（2026-10-24）

已复现本地 `RelaxKonOS-0.1.3-linux-x64-server.zip` 在更新准备阶段被拒绝：归档中没有 `deployment/user/relaxkon`，属于不完整的当前服务器发布包。Linux 系统与用户模式共用服务器发布包，因此系统模式也要求携带此入口；不得删除校验或对旧布局增加兼容分支。应使用当前打包脚本重新构建完整发布包，不向旧版本归档混入其他修订的脚本。

修复跟踪：Linux 启动器对缺少必需组件返回明确的重新打包提示，详细缺失路径保留在操作诊断；PowerShell 与 Bash 打包入口在生成清单和归档之前检查必需入口，防止遗漏用户模式目录后仍成功输出发布物。`package_source_checks.py` 与 `release_inventory_checks.py` 共 23 项通过，包含缺失用户入口的启动器拒绝与两个打包入口的回归检查。该证据仅覆盖包准备，不代表已在用户服务器完成升级。

## 运行版本与发布版本一致性（2026-10-24）

Debian 13 实机发现 0.1.4 已发布、Helper 已更新，但 Server/Guardian 的遗留 systemd drop-in 将 ExecStart 固定在旧的 gitfix 目录。旧 Server 与新 Helper 的用户执行协议版本不同，目录列表和快捷位置请求被拒绝。0.1.4 包内 Server、Guardian、Helper 的协议程序集 SHA-256 一致，安装目录也匹配发布包。

已备份并移走两份旧启动覆盖，重载 systemd 后重启所选服务，确认实际进程路径均为 0.1.4；nanami 登录、根目录/家目录/文档列表和七个快捷位置恢复，Server HTTP 与 Guardian 认证 IPC 健康通过。独立临时目录中真实身份解压 100 个小文件约 2.87 秒，RoyalTerminal-main.zip 的 718 项约 3.07 秒，测试目录已清理，原包未改动。这是单台主机的验收时间，不作为跨平台性能保证。

后续系统模式部署的健康检查同时读取 systemd MainPID 和 `/proc/<pid>/exe`，核对实际 Server 与所选 Guardian 的可执行文件属于目标发布版本。即使旧进程的 HTTP 健康正常，也不能发布成功状态；错误说明要求检查 ExecStart/WorkingDirectory 覆盖。不会自动删除用户自定义 drop-in，也不保留旧协议兼容解析。新增 6 项路径核验回归、原有 2 项配置失败恢复检查及 Bash 语法检查通过。此脚本改动在仓库，已发布的 0.1.4 归档保持原样。

### Linux 持续任务与版本切换

[系统版切换检查](../../deployment/README.md#linux-系统版持续任务与切换)在停服前核对候选程序及对应安装脚本。升级、回滚还要验证故障时恢复的版本。切换后独立监控服务必须运行目标程序，定时器和服务逐项验证活动状态与开机策略。关闭自动启动仍要保证本次运行。使用旧版引擎的系统安装或卸载请求在 SSH 调度前返回 not_supported。个人版不注册这些系统任务。见[按模式验收](RelaxKonOS.StatelessApplications.Acceptance.md#workers-1042)。

### Windows 运行版本核验

系统版启动 Server 超时时，安装器最多额外调用一次 Start-Service。只接受本次启动以来系统日志中唯一对应服务的 Service Control Manager 7009 事件。最多检查 12 次，间隔 500 毫秒，等待事件可读和原进程退出。每次发现该事件后都要确认服务已停止、PID 为零、命令行与安装目标相同且账户为 LocalService。若仍有相同命令或无法读取命令行的 Server 进程，则继续等待。证据缺失、注册不符、事件重复或再次启动失败时，安装仍失败。该处理不修改系统级超时时间，后续进程版本和健康核验保持不变。

Windows 系统版核对 Core、代理到期、证书续期、订阅刷新、FRPC 监测、特权 Helper 及选中的 Guardian。安装和卸载共用 `deployment/windows/RelaxKonOSDeploymentVerification.ps1`。新装拒绝接管同名服务，Guardian 单独核对保留交接。升级、回滚、配置和修复在调度前对照当前安装记录检查已有注册和运行进程。Helper 与 Guardian 使用 LocalSystem，其余使用 LocalService。Helper 必须自动启动，其余跟随开机选项。关闭开机自启仍要求当前进程已运行。

安装后和 HTTP 健康检查通过后均核对完整注册命令、启动方式、服务 PID、实际可执行路径、进程命令行及 GetOwnerSid 返回的运行身份。核验后复读服务登记。任一项不符或不可读均不能确认激活。失败沿用升级回退与配置恢复流程。个人 Helper 启动及失败恢复也会验证进程和服务身份。

个人模式核对 `runtime.json` 的目标执行路径、PID、实际进程路径和启动时间，防止旧记录、旧版本或 PID 复用。独立启动命令不再直接复用仍在运行的其他版本；正常部署先安全停止已记录的旧实例再启动目标版本。个人 Helper 的配置和实际进程由现有 UAC 管理员安装步骤核验，检查失败进入现有 Helper 恢复分支，个人 Server 不因此提权。日期核验同时适用于 PowerShell 5.1 的 JSON 字符串和 PowerShell 7 的 DateTime 值。

Windows Server 发布包必须携带共享核验脚本，缺失时拒绝生成发布物。bootstrap 保留 UTF-8 BOM，确保 PowerShell 5.1 正确解析多语言文本。系统卸载器只运行与固定摘要相符的核验脚本。桌面本机和 SSH 预览只检查注册账户及命令，进程身份由执行端核对。详见[分模式验收 1043](RelaxKonOS.StatelessApplications.Acceptance.md#identity-1043)。

## 业务卸载预检

LinuxSystem 执行端核对入站恢复变量和独立中继，SSH 预览限于中继路径及服务配置元数据。个人版不查询这两项系统服务。见[分模式验收 1040](RelaxKonOS.StatelessApplications.Acceptance.md#policy-1040)。

WindowsSystem 的本地预览、远端预览和执行端均检查入站恢复与订阅刷新机器策略。任一策略仍存在时，保留与清除都须先解除策略，不能通过写入无效值绕过。个人版不依赖这些机器策略。见[分模式验收 1039](RelaxKonOS.StatelessApplications.Acceptance.md#policy-1039)。

安装引擎调用 `check-business-uninstall <server 数据目录绝对路径> <有序授权列表> <retain|delete> <安装模式>`。最后一个参数按实际安装传入 `windowsSystem`、`windowsUser`、`linuxSystem` 或 `linuxUser`。缺少模式、宿主平台不符、附加参数或相对路径返回 64。拒绝业务授权或清空条件时返回 66 和 `business-check-blocked`。通过时返回 0 和 `business-check-ok`。

[预检与执行器](../../RelaxKonOS.Server/Installations/PlatformUninstallDriver.cs)在制定计划前均使用 [InspectForMode](../../RelaxKonOS.Server/Stateless/OfflineBusinessRemoval.cs) 检查选择范围和 Nginx 保留目录归属。预检只读，后续执行仍须按安装记录锁定模式、核对停机封存和每一份授权。引导脚本与 Server 必须同步更新。

## Windows 安装身份与数据目录

Windows 系统版和个人版通过 `RelaxKonOSDatabaseRecovery.ps1` 核对安装记录、活动主机配置与保留的身份文件。首次安装发现非空的 `server` 数据目录、保留身份或清空恢复副本时，拒绝生成新的平台身份。只有一个 SQLite 日志文件也会阻止安装。直接调用服务或个人版安装脚本时，检查先于停止旧服务、设置目录权限和申请专属 Helper。

已有记录必须符合当前格式，模式、安装 ID 格式、版本和两处根目录都要核实。JSON 对象内不允许重复字段，包含转义和大小写差异。重装在发行包校验和交互确认后再次读取记录，若内容发生变化则在恢复前停止。记录和身份文件以单链接普通文件打开。保留卸载后，仅在未安装记录绑定的 SHA-256 与保留身份文件相符时，才将其交给服务安装脚本。已安装状态下活动配置缺失或无效时，禁止用此前保留的密钥继续配置。

这些检查不证明完整目录和身份被一起回退时的时间顺序，也不提供安装目录迁移功能。

## Linux 系统版安装身份与数据目录

系统版首次安装在校验发行包前后检查身份。缺少 `install-state.json` 时，只要仍有活动或保留的 `server.env`、清空恢复副本或非空的 `dataRoot/server`，安装器就停止，不发布程序。单独调用服务安装脚本时，若没有身份文件，脚本在创建服务账号前拒绝接管现有安装记录、恢复副本或非空数据目录。处理此类拒装时，应核对原安装目录、记录和身份材料，保留现场。

保留数据后重装要求记录的安装、数据目录均匹配，格式版本为 2，字段不重复，保留身份文件摘要一致。校验发行包前后取得的安装 ID 必须相同。安装完成时，系统版用独占创建的 0600 文件写入记录，同步文件后原子替换，再同步所在目录。最后一步失败时，命令不会报告安装成功，但程序可能已经运行，新记录也可能可见。

系统版清空前先将数据库写入匿名临时文件，再同步带文件摘要的未安装登记。登记和保留身份回读成功后才能发布 `.purge-sqlite`。若进程在替换登记前退出，原库仍在，保留卸载登记仍有效。若在替换后、链接副本前退出，重装需逐项验证现有数据库及日志。没有对应登记的副本仍会阻止重装。详见[数据库清空与整包验收](../../deployment/README.md#核对清空结果)。

## Linux 个人版安装记录落盘

`deployment/user/relaxkon` 在私有状态目录中分别发布 `install-state.json` 和 `install-manifest.json`。每次写入独占创建随机名称的 0600 文件，复核目录和文件身份，再在同一目录内原子替换。安装、保留数据卸载和清空数据前登记身份均使用这条路径。固定的 `.new` 文件不参与发布。

首次分配安装 ID 以及启动时补建缺失的身份文件，都要求 `stateRoot/server` 为空或尚未创建。即使主库已不存在，剩余的审计库、告警库、SQLite 日志和其他业务文件也禁止重新绑定身份。已有安装记录必须能按 JSON 读取，解析失败时禁止生成新的安装 ID。

保留数据后重装沿用原来的四个 XDG 根目录。恢复前核对安装记录与清单的格式版本、模式、安装 ID、程序版本和全部记录路径，拒绝重复键和同时含有已安装标志与卸载摘要的矛盾记录。恢复主库副本后重新核对两份记录，再删除副本。此入口不支持借重装迁移目录。

文件同步失败时不会替换旧记录。替换后若目录同步失败，新记录可能已可见，命令仍返回失败。两份文件逐一提交，中间发生中断时，重装仍需核验安装身份、清单和保留密钥。清空数据前若安装记录未能同步，不继续删除数据库。副本发布后，删除原库前还需确认登记文件仍是本次写入的文件且内容一致，清单和密钥摘要未变。即便替换文件内容完全相同也会中止这次清空。重装时独立核验现有登记、密钥和停服库。普通 Linux 账户可运行 `python3 Tests/Deployment/linux_user_uninstall_scope_checks.py -v` 复核。

## Linux 个人版独立 Guardian

选择启用 Guardian 后，个人版在数据根下建立 `guardian/`。运行文件放在 `program/`，业务状态与活动记录分别放在 `state/` 和 `run/`，私有 IPC 密钥存于 `ipc.secret`。目录与 UID 及四个规范化 XDG 根绑定，和 `server/`、`bin/` 分开。启动器单独设置工作目录和环境，任务不继承 Guardian 的 IPC 密钥。

- `relaxkon uninstall --retain-data --keep-guardian` 保留平台身份、独立 Agent 和已核实的任务。
- `relaxkon uninstall --delete-data --confirm-delete-data --keep-guardian` 清空平台身份和配置，保留独立 Agent 及其数据。应在同一账号和根目录，使用相同 Guardian 程序的发行包重新安装并启用 Guardian。重装会核对原进程和 IPC 身份。
- 远程卸载在 `linuxUser` 和 `linuxSystem` 下以 `guardianEnabled=true` 选择保留，其余卸载请求为 null。引擎在停服前和删除前检查归属、运行状态、程序内容、任务声明路径、未决事务及挂载。存在进行中的脚本或直接引用平台目录的任务时拒绝保留。检查无法推断外部脚本运行时自行读取的文件。
- Windows 两种模式在停服前、停服后和实际清空前均检查平台数据根及其 server 子目录。任一位置存在 databases 项都会阻止清空。卸载器不再提供跳过此检查的开关，保留平台数据时不触发清空检查。
- 清空平台数据不会增加组件选择。预览仅列出显式选择且适用于当前模式的维护项。Windows 个人版跳过 SMB，本机 Windows 卸载面板和 Linux 个人版不提交组件清单。
- 本机 Windows 和 SSH 卸载预览分别读取 Guardian 工作负载清单和脚本清单。保留 Guardian 时仍检查未结束脚本，清单无法核实会标为不确定。预览不执行宿主 Agent，也不打开运行库。Linux 两种模式和 Windows 系统版由卸载引擎在停服前和移除程序前[核对运行与脚本台账](../applications/RelaxKonOS.ProcessGuardian.md#卸载前的运行证据)，未通过即停止。
- 清空平台数据时，两种 Linux 和两种 Windows 卸载引擎均调用当前安装的 Server 离线检查数据库。停服前和停服后重复检查，未决工作或数据库不可读时保留数据并停止后续清理。选择保留数据时跳过此项。客户端卸载预览只核对元数据。数据库缺失，或数据库、现存的 -wal、-shm、-journal 为目录或链接时，预览提示清空将被阻止。无权核实则标注未知。预览不打开数据库，不能代替执行时的未决事务核验。检查范围见[平台数据保护](RelaxKonOS.StatelessApplications.Design.md#52-四类强制阻断规则)。
- 默认卸载遇到已登记工作负载会拒绝。撤销工作负载后，保留数据卸载会移除独立运行文件并留下密钥和业务状态，显式清空会移除整个独立目录。个人版没有配置整机启动任务。

## Linux 系统版独立 Guardian

全新系统版选择 `--guardian-enabled false` 时不会生成 Guardian 共享密钥或 `/etc/relaxkonos/guardian.env`。此时卸载计划没有独立 Agent 程序移除阶段，平台移除前仍须复核文件身份。已有的注册文件不会因关闭选项被覆盖，无法核实归属的残留会阻断卸载。

启用时，系统模式将 Agent 单独部署到 `<dataRoot>/guardian/program/`，由 root 持有。systemd 使用独立的 `relaxkonos-guardian.service` 与 `/etc/relaxkonos/guardian.env`。升级涉及服务注册、执行路径、卸载器和看护逻辑，须部署完整 Server 包。运行中的旧版须先升级，不能拿新版卸载器直接处理旧目录。

使用 `--keep-guardian` 需要已启用 Guardian 和自动启动，不能同时传入组件删除清单。默认卸载在有工作负载时拒绝。保留时逐项核对程序清单、环境与服务文件摘要、注册位置、主进程、认证 IPC、工作目录和参数。进行中的脚本、挂载、变更过的服务文件和直接引用平台目录的任务都会阻断交接。外部脚本运行时另行打开的文件仍须操作者核实。

保留时先写入 root 专用的 `/etc/relaxkonos/guardian.detached`，看护进程暂停重启 Server，继续监督任务。显式清空仅留下数据根中的 `guardian/` 以及对应系统服务、配置和交接记录。重新安装应选择相同程序根、数据根、监听地址和相同内容的 Guardian，并开启自动启动。激活版本链接前比对交接记录，健康与认证 IPC 通过后才移除记录。需要调整版本时先用匹配的包接回，再执行正常升级。

### Windows 系统版订阅刷新

Windows 系统版桌面本机和 SSH 预览读取 64 位注册表机器策略，核对 InboundRecovery 和 SubscriptionRefresh 值是否存在。策略存在时，保留或清空数据的卸载均在停服前拒绝。删除值后需另行核对在途写入和原回执。无法读取策略时预览不确定。服务身份核对使用当前安装版本路径、LocalService 和固定命令参数。详见[订阅恢复说明](../proxy/recovery.md#windows-系统版定时更新草稿)。

### Windows 系统版独立 Guardian

桌面端本机维护和 SSH 服务器中心均可选择保留 Guardian。本机要求已核验安装、启用、运行和自启动，SSH 提交前再取状态并核对安装 ID 与版本。卸载影响预览排除独立目录并标注仍需执行器核验依赖。

卸载预览将 Guardian 独立目录下的 `script-claims.key` 归为凭据，仅读取文件元数据。领取库和密钥只有其一、或者只剩脚本投影时，未观察到活跃脚本也不能认定空闲。保留 Guardian 时密钥与独立数据库均标明由 Agent 继续使用。最终卸载由 Agent 核对结案证明。[1013 预览与安装验证](RelaxKonOS.StatelessApplications.Acceptance.md#guardian-closure-1013)

预览对 Core 的 `server/event-alerts.db` 和 Guardian 独立目录内的 `workload-events.db`、`script-claims.db`、`workload-runs.db` 分开取文件元数据。Linux 个人版的三份独立库位于 `guardian/state`，两种系统版位于 `guardian`。Windows 个人版只检查 Core 的库。清空平台数据且保留 Guardian 时，已核对的独立数据库在摘要中以 Guardian 为使用者，明细标注独立目录。平台告警投影随平台数据清除，独立 Agent 不会重发旧 Core 已确认的历史。引擎摘要、路径或归属不可核实时，预览仍有不确定项。预览不会读取这些数据库的内容，也不会代替实际卸载前检查。

系统版引擎 `Uninstall-RelaxKonOS.ps1 -KeepGuardian` 保留 `InstallRoot\guardian-service` 和 `DataRoot\guardian`。显式清空平台数据时仍保留上述程序、任务、日志、IPC 凭据和交接记录。普通卸载不会保留服务，个人版不支持 Guardian。

- 必须启用 Guardian 和自动启动，不可同时移除组件。卸载前比对发布包与独立程序、所有者和权限、SCM 服务账户与命令行、实际进程、配置和认证 IPC。仅可保留系统账户的独立工作负载。程序及工作目录不得通过链接或平台目录解析，含路径、变量或文件名等无法证明独立的参数及未完成脚本会阻断保留。
- 撤销 Server 监护后停 Core，复查任务、进程和配置摘要，再将交接记录原子写入 Guardian 目录。程序根仅保留独立服务子目录，平台版本目录和部署脚本移除。清空前仍执行数据库未决操作检查。
- 使用同版本、同程序和数据根、同端口及 HTTP 或 HTTPS 方案重装，开启自动启动和 Guardian。保留既有服务的 IPC 配置，不重启进程。重新认证、核对 PID 和平台健康后完成交接。跨版本先接回原版，再通过受管升级。实际 SCM 与权限验收见[无状态验收记录](RelaxKonOS.StatelessApplications.Acceptance.md)。
