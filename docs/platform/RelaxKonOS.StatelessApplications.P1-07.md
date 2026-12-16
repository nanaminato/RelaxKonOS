# P1-07 · 集成测试、阶段验收与 P2 交接

> 状态：已启动离线验收，未放行。首轮候选 862f9b0cc 见[结果和缺口索引](RelaxKonOS.StatelessApplications.P1-07.E0.md)。静态设计基线 3023dfeb1 仅用于对照。

## 1. 验收范围与判定依据

[P1 总方案](RelaxKonOS.StatelessApplications.P1.md)要求验证授权范围内的发现、动作限制、修订冲突、会话隔离、平台偏好与只读卸载预览。验收对象为 A01–A08、C06 和 D01–D05 共 14 个应用入口。以同一用户实际走过的客户端、协议、Server、模块、Helper 与原生资源链路判定，不能只验证各层能够单独返回成功。

| 工作包 | 必须追踪的输入 | 在集成阶段证明什么 |
| --- | --- | --- |
| [P1-01 基线](RelaxKonOS.StatelessApplications.P1-01.md) | P0-L、P0-LU、P0-W、P0-U、P0-F；F01–F06、O01–O06、R01–R05；容量边界 | 有可还原环境、现版对照、敏感数据脱敏清单和真实入口的能力基线 |
| [P1-02 公共观察](RelaxKonOS.StatelessApplications.P1-02.md) | 02-T01–02-T14，共 14 项 | 空、部分、不可用、不支持、拒绝与取消跨层保持区别，撤权后不发布旧结果 |
| [P1-03 组件中心](RelaxKonOS.StatelessApplications.P1-03.md) | 03-T01–03-T13，共 13 项 | 11 个组件 ID 的真实查询、逐产品授权、计划复核、跨端解析和只读性 |
| [P1-04 文件与会话](RelaxKonOS.StatelessApplications.P1-04.md) | 04-T01–04-T14，共 14 项 | 独立包、Git 嵌入、Server 与 SSH 的条件提交和会话所有权 |
| [P1-05 平台状态](RelaxKonOS.StatelessApplications.P1-05.md) | 05-T01–05-T16，共 16 项 | 读取不补写、重置不越界、授权不由索引推断、引导状态隔离 |
| [P1-06 卸载预览](RelaxKonOS.StatelessApplications.P1-06.md) | 06-T01–06-T15，共 15 项 | 四种模式的风险、条件失败顺序、现场缺口、零部署副作用 |

02 至 06 合计 **72 个逻辑用例**。平台、身份、提供者、语言和故障分支需展开成执行行。P1-01 提供环境和输入，不计入这 72 项。第 5 节新增跨模块场景，不替代专项断言。P1-T01–T07 是七项公共验收要求，与 02-T01 等不同，报告必须使用完整前缀。

**边界。** 只承接[总设计](RelaxKonOS.StatelessApplications.Design.md)的 T01 空索引、T02 外部变更、T03 权限、T08 失败恢复和 T09 选择性卸载中已纳入 P1 的部分。T09 在本阶段验证选择展开、影响预测和只读性。新库测试在新建隔离实例上完成，不删除原主库。P0 保留数据重装证据独立归档，P1-07 不执行真实清数据卸载，不据此宣称总设计 T06、任务交接或 P5 已通过。

## 2. 测试环境和可复现数据

### 2.1 运行矩阵

| 环境 | 建议配置与身份 | 必跑项和对照 |
| --- | --- | --- |
| E0 本地自动化 | 按 [global.json](../../global.json) 解析 .NET SDK 10.0.100、latestMinor、非预览；独立临时根、SQLite 与内存仓储、模拟时钟与传输 | 契约、权限、聚合、故障注入、路径纯函数和桌面无头测试。记录实际 SDK、OS、RID 和筛选参数 |
| E1 LinuxSystem | Ubuntu 24.04 x64 隔离机，systemd，非特权 Server、Helper、观察者及管理员。默认根与改址克隆 | P0-L，系统包与归档分支、PostgreSQL 控制根、有效用户文件操作、SSH 预览 |
| E2 LinuxUser | 干净 Linux 克隆，非 root A/B，默认 XDG 与自定义四根各一轮，Guardian 开关分别覆盖 | P0-LU，验证程序根与 state_root/server 不同，私有控制入口、用户范围及宿主能力拒绝。禁止借系统模式补齐权限 |
| E3 WindowsSystem | Windows 11 x64 隔离机，NTFS，LocalService、服务 SID、普通桌面用户和管理员分别采证 | P0-W，Windows MSI 与归档观察、ACL、Junction、本机和 SSH 两个预览入口 |
| E4 WindowsUser | 独立 Windows 克隆，非提升用户 A 和另一 SID 的 B，独立客户端根 | P0-U，个人程序与数据目录、启动项、权限及本机预览不触发 UAC，个人 SMB 步骤跳过 |
| E5 独立 SSH | 不安装 RelaxKonOS Server 的受控 SSH/SFTP 目标，已核验指纹。第二目标提供同名路径和不同内容 | A01、A03、A05、A08 的来源隔离、真实传输能力与指纹变化。不能用模拟上传结果证明条件覆盖 |
| E6 跨端消费 | Windows 和 Linux 桌面制品、对应版本 Android 测试客户端、同一份脱敏组件响应 | C06 状态、动作、忙碌与恢复分类。中、英、日核对新增原因和操作提示。Android 专项步骤按[自有文档](../../Client/RelaxKonOS.Client.Android/docs/)维护 |
| EF 故障副本 | 从已验证的 S1 快照按用例克隆，禁止连接现用主机、生产卷或真实云账号 | P0-F，目录拒读、异常链接、容量不足、响应丢失、旧授权和损坏索引。每项恢复到已知起点 |

这些是首轮样本，不扩大产品支持声明。对候选发布实际支持但上述环境未覆盖的 RID 或提供者，补充对应执行行或记录阻塞。用户模式正确拒绝某项特权操作是可验证的通过结果，不能简单记成不适用。

### 2.2 数据与隔离

1. 沿用 P1-01 的 S0 空机、S1 有业务样本快照。每个平台先独立还原一次，核对登录、原生请求和文件摘要。包、备份、证据置于受测程序根和数据根之外。禁止复制在线 SQLite 单一文件作为一致性备份。
2. 固定 H1/H2、A/B、W1/W2、V1/V2、应用 X/Y、连接代次 g1/g2。工作空间按现有用户归属建模。同一 URL 更换安装身份、同身份更换隧道端口、同名账号更换用户 ID 分开测试。角色至少覆盖 observer、controller、仅有 git 安装声明的 controller 和文件范围凭据。
3. 交叉使用原客户端 C1 与空客户端 C2、保留库 S1 副本与独立新库 N1。四种组合均重新认证，记录哪些值来自 C、DB、独立库、密钥服务和外部文件。新库不导入旧授权；未配置凭据时要求重新授权属于预期。不能将原账号数据不可恢复误判为原生资源不存在。
4. F01/F02 用于身份、设置、告警和合成凭据。F03 准备原生文本、目录 ACL、静态响应和同名异内容文件。F04 保留独立服务与 Guardian 对照。F05 建立同根备份和引用关系。F06 准备可信应用包、指纹、敏感授权和损坏副本。故障样本只置于隔离副本。
5. 先用旧版真实入口测量打开、覆盖、另存和重读；候选版用同一批字节、提供者与权限复跑。记录最大成功值、最小失败值或已测下界。未测量不能写“无容量回退”。

## 3. 仓库测试入口与执行方式

### 3.1 先核实实际运行器

以下 .NET 项目使用可执行测试入口。应从仓库根通过项目路径和 Program.cs 支持的参数运行。单独构建或只执行 dotnet test 不能证明这些分支已进入。多个筛选分支会提前 return，每次只选一个，逐进程保存退出码、实际命中项和跳过原因。下表为基线已有入口，不表示已实现新设计的所有断言。

| 实际入口 | 现有参数或运行方式 | 补充要求 |
| --- | --- | --- |
| [Server 测试](../../Tests/Server/RelaxKonOS.Server.Tests/Program.cs) | --session-valid-only、--components-only、--registry-access-only、--uploads-only、--terminal-contract-only、--user-execution-only、--settings-only | 分次执行。补授权观察、只读副作用、撤权与媒体实际读取。组件分支已有包所有权、Tailscale 规划、生命周期及安装检查 |
| [组件客户端](../../Tests/Client/RelaxKonOS.Installation.Tests/Program.cs) | --component-lifecycle-only、--application-availability-only、--component-refresh-only、--component-selection-only、--vsd-install-storage-only | 分开验证组件视图、启动依赖、迟到响应、选项和应用目录。不能用 live-host 模式代替单元测试 |
| [文件客户端](../../Tests/Client/RelaxKonOS.FileServices.Tests/Program.cs)与[桌面无头检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/Program.cs) | 前者 --editor-write-only；后者 --notepad-only、--project-editor-only、--registry-capability-only、--welcome-only、--fused-apps-only | 增加真实独立包入口计数。现有模型测试注入 writer 不证明实际启动路径。官方包检查另需对应制品 |
| [任务管理器](../../Tests/Client/RelaxKonOS.TaskManager.Tests/Program.cs)、[工作空间](../../Tests/Client/RelaxKonOS.WorkspacePreferences.Tests/Program.cs)、[壁纸](../../Tests/Client/RelaxKonOS.Wallpaper.Tests/Program.cs) | 分别运行对应项目默认入口，核对运行环境和前置条件 | 新增跨窗口、持久化失败和旧修订到达场景，模拟 PID 复用，禁止操作无关进程 |
| [客户端 ServerCenter](../../Tests/Client/RelaxKonOS.ServerCenter.Tests/Program.cs)与[协议 ServerCenter](../../Tests/Protocol/RelaxKonOS.ServerCenter.Tests/Program.cs) | 前者 --auth-cancellation-only、--ssh-cancellation-only，后者 --json-contract-only。两项目同名，必须区分路径 | 注册 P1-06 新纯函数、模拟传输和零写入检查。现有 --linux-ssh-probe 涉及部署路径，不作为只读预览 |
| [受管运行时](../../Tests/ManagedRuntimes/Program.cs)、[Tailscale](../../Tests/Tailscale/Program.cs)、[部署选择验证](../../Tests/Deployment/selective_uninstall_validation_checks.py) | 运行时参数为 component-package-resolution-only，无前导横线。按入口核对 Tailscale 快照与恢复检查。Linux 脚本需 Python 3 和 Bash，另跑 [Windows 选择验证](../../Tests/Deployment/SelectiveUninstallValidationChecks.ps1) | 分层核对请求接受与拒绝、空选删除展开及规范顺序。脚本不验证实际卸载效果 |
| [Android 组件验收](../../Client/RelaxKonOS.Client.Android/docs/features/ComponentCenter.md) | 按 Android 自有说明运行 :app:testDebugUnitTest 下的组件协议、仓储和依赖分类检查 | 共用 .NET 导出的合法与非法样本，核对实际执行的测试类及数量。仅桌面往返通过不足以放行 |

### 3.2 仓库离线矩阵

在仓库根执行 `python -I -B Tests/Stateless/run_p1_offline.py`，需要 Python 3、.NET 10 和项目构建依赖。用 `--suite Tailscale` 或 `--suite Client/RelaxKonOS.ServerCenter.Tests` 单独复测，支持重复指定。运行器仅接受固定测试项目，每个参数独立启动进程。WindowPreviews 的 `--editor-capacity-only` 单独验证 A02、A03 共 44 行样本，运行器按格式和长度重建输入与输出字节，核对两份 SHA-256、每行三次读、零普通写和两次条件写，并核对四种双窗口冲突组合及首个写入者的摘要。行缺失、重复或不符时即使进程退出 0 也记为 unconfirmed。此项使用内存 HTTP 夹具。Tailscale 的 --offline-contracts 和 --quiescence-only 分开执行，后者仍为必测。无参直接执行 Tailscale 测试项目仍保留全量行为。

运行器在每个测试入口执行前后比对测试程序集或 Python 脚本的 SHA-256。静默检测另记 `probeFiles`，覆盖子进程宿主、程序集、deps.json 和 runtimeconfig.json。缺失或摘要变化会中断验收。该入口须恰好输出一次专属成功行，其他通过提示不能代替。摘要只标识测试文件，进程启动失败时不能据此认定守卫已执行。

矩阵还包括 Explorer 默认入口、媒体租约、PostgreSQL、组件启动与安装、SSH 文件浏览、终端标签与断连、服务器监视器，以及 Linux 卸载预览的离线模拟脚本。可用 `--suite Deployment/uninstall_preview_linux_checks.py` 单独运行后者。测试脚本使用当前 Python 解释器并禁用字节码写入。

输出位于本次 .tmp/p1-offline-*/results.json。每个测试记录项目路径、参数、程序集或脚本摘要、启动时间、退出码及通过和跳过提示行数。提示行数不能作为断言数。构建失败不复用旧程序集。非零退出、跳过、容量明细核验失败、其他 .NET 测试缺少通过提示或 Python 未报告实际运行用例都使矩阵返回非零。报告按进程原子替换，结束时重新检查 Git 提交和工作区。仅 completed、fullMatrix、passed 均为 true 且 dirty 为 false 的报告可作为整组离线通过证据。单项复测和带未提交改动的运行仅供定位。无原始日志、凭据或远端主机数据。仍需单独执行部署选择验证、独立发布包、Android 及实机矩阵。

桌面应用布局专项由 `--suite Client/RelaxKonOS.ApplicationLayout.Tests` 运行注册表、任务管理器和文件进度。窗口预览项目还运行设置交互、设置整窗、设备偏好和工作空间环境变量四个独立入口。离线进程移除 RK_TEST_、RK_REVIEW_、RK_CA_、RK_FORWARD_、RELAXKONOS_TEST_ 前缀的环境变量及文件任务和用户执行的外部测试根，防止继承实机验收配置。此措施不代替隔离环境。

07-T13 选择验证在仓库根运行以下命令。PowerShell 使用 7.x，Windows 上的 Python 脚本使用 Git Bash。生成文件校验必须成功，确保 Windows 请求片段与交付脚本一致。

```powershell
./deployment/launcher/Build-Launchers.ps1 -Check
./Tests/Deployment/SelectiveUninstallValidationChecks.ps1
python -I -B Tests/Deployment/selective_uninstall_validation_checks.py -v
dotnet run --project Tests/Client/RelaxKonOS.ServerCenter.Tests -- --uninstall-preview-only
```

客户端的 128 组原始选择与两端各 64 组请求分别对照同一规则。保留数据时系统模式与 WindowsUser 均允许任意子集，删除数据只允许空集或全集。LinuxUser 的请求不携带组件，主动传入非空选择应被拒绝。Windows 脚本以请求字典调用实际解析函数，Linux 脚本以临时 JSON 调用实际读取和解析函数。两端各取 32 组验证引擎选择逻辑，覆盖乱序规范化和删除空选展开四项。WindowsUser 中 SMB 的执行跳过及 LinuxUser 独立引擎的实际行为不由这些解析检查证明。脚本不调用部署入口、真实服务控制或清理。

### 3.3 示例命令

07-T07 可先执行两组独立的 E0 SFTP 检查。使用装有 Paramiko 的 Python 3.11 以上解释器。第一组需要本机已有 OpenSSH sftp-server，直接使用子进程管道和独立临时根，不启动 sshd。第二组需要 Release 测试宿主和本次可信源码构建的应用包及摘要，使用随机回环端口和临时生成的主机密钥。不得将两组结果拼接为实机 E5 验收。

```powershell
python -I -B Tests/Stateless/openssh_sftp_checks.py -v
$runner = 'Tests/Client/RelaxKonOS.WindowPreviews.Tests/bin/Release/net10.0/RelaxKonOS.WindowPreviews.Tests.dll'
python -I -B Tests/Client/verify-ssh-files-sftp.py $runner <包目录>/relaxkonos.codeeditor.roapp
python -I -B Tests/Client/verify-ssh-files-sftp.py $runner <包目录>/relaxkonos.ssh-files.roapp
```

核对独占创建竞争、已存在目标保护、部分上传断开后的实际残留、协商版本与扩展。握手必须拒绝不匹配的主机密钥。普通覆盖成功不代表支持按版本提交。

07-T06 可在 E0 单独验证安装包到回环端点的保存链。按[实施记录 E0-81](RelaxKonOS.StatelessApplications.Progress.md)在隔离目录准备本次可信源码生成的 relaxkonos.notepad.roapp、relaxkonos.codeeditor.roapp、relaxkonos.git.roapp 和各自的 .sha256 文件。不要使用来源不明的包，测试会加载其中的代码。使用默认 bin 输出布局。

```powershell
dotnet build Tests/Client/RelaxKonOS.WindowPreviews.Tests -c Release -m:1
dotnet run --project Tests/Server/RelaxKonOS.Server.Tests -- --installed-editor-loopback <包目录>
```

[回环测试](../../Tests/Server/RelaxKonOS.Server.Tests/InstalledEditorHttpChecks.cs)只监听随机 IPv4 回环端口，通过子进程标准输入发送临时测试凭据。三个安装包分别运行，每个只允许访问一个分配的临时文件。按顺序提交五次不同的条件写，依次验证成功、写前失败、提交后回执丢失、部分写入和外部冲突。三次 503 各允许一次读取复核，仅内容完全一致时清除未保存标记。最后一次冲突必须保留草稿和外部内容。禁止普通写、自动重放和暂存残留。故障由测试服务或响应过滤器注入，该入口独立于默认离线矩阵，不能代替 E1–E5。

同一入口随后启动记事本与代码编辑器两个独立进程，共享一个带中文和空格路径的临时文件。默认编码设为普通 UTF-8，文件带 UTF-8 BOM，检查两端自动识别、CRLF 和中文。过滤器等待双方提交相同基线，再轮换第一写入者。每轮原路径只允许两次读取和两次条件写，核对 200、409、磁盘字节、窗口草稿及脏标记。首个请求等待另一方最多 30 秒。

每轮还要从两个窗口向同一新路径另存不同内容。过滤器等齐两个无期望版本的请求后同时放行。只允许一个 200 和一个 409，检查成功方切换路径、冲突方保留原路径和草稿，并核对原文件、副本和暂存清理。

以下仅是已有入口的调用范例，未在编写本文时执行。仅在准备好的隔离工作副本运行。正式批次按上表补齐并在每条命令失败时记录，不以最后一条的退出码覆盖前面的失败。

```powershell
dotnet build RelaxKonOS.sln
dotnet run --project Tests/Server/RelaxKonOS.Server.Tests/RelaxKonOS.Server.Tests.csproj -- --components-only
dotnet run --project Tests/Client/RelaxKonOS.Installation.Tests/RelaxKonOS.Installation.Tests.csproj -- --application-availability-only
dotnet run --project Tests/Client/RelaxKonOS.FileServices.Tests/RelaxKonOS.FileServices.Tests.csproj -- --editor-write-only
dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests/RelaxKonOS.WindowPreviews.Tests.csproj -- --notepad-only
dotnet run --project Tests/Protocol/RelaxKonOS.ServerCenter.Tests/RelaxKonOS.ServerCenter.Tests.csproj -- --json-contract-only
dotnet run --project Tests/Client/RelaxKonOS.ServerCenter.Tests/RelaxKonOS.ServerCenter.Tests.csproj -- --auth-cancellation-only
```

若解决方案未覆盖受影响的独立项目，另行构建该项目。新测试必须显式接入运行器并能证明断言执行。未实现的测试不得以相近名称的旧测试替代。带安装、升级、卸载、真实主机或提升权限的入口与默认回归分开编排，预览批次不运行这些入口。

## 4. 执行顺序与停止条件

| 批次 | 前置条件 | 操作与退出依据 |
| --- | --- | --- |
| G0 基线冻结 | 候选提交与旧版发布物可定位 | 核对变更清单、协议、RID、包摘要、S0/S1 还原和 F01–F06。缺恢复证据时只做离线检查，不能进入对应实机组 |
| G1 构建与契约 | G0 的源码与依赖已固定 | 构建所有受影响项目。运行公共 JSON、组件嵌套快照、客户端解析、非法输入及角色矩阵。检查测试入口真的执行了新增断言 |
| G2 模拟与故障注入 | G1 契约一致 | 跑 O01–O06、R01–R05、权限与缓存竞争、四模式选择真值表、保存冲突和提交后丢回执。任何可复现越权或意外写入先修复再联调 |
| G3 分平台只读 | G2 无安全阻塞，隔离机可还原 | 先采无操作对照，后执行首次读取、重复刷新、取消与故障，核对原生资源、凭据与审计差异。先验证预览不写入，再允许其他测试更改独立样本 |
| G4 受控写入 | 从相同 S1 另建副本 | 测文件、上传、偏好、索引和授权，明确区分用户提交与后台读取。完成后检查真实文件、权限和持久化结果，不污染 G3 对照 |
| G5 跨端及重启 | G3、G4 已有可复核结果 | 执行第 5 节场景，复测客户端切换、受控 Server 重启、新库、原库和多语言。按 P0 证据核对预览偏差，无回执时记录缺口 |
| G6 汇总与交接 | 所有适用行都有结果 | 汇总失败、阻塞与未运行项，核实证据编号及修复后的复测。按第 7 节逐项作出 P2 放行决定 |

**部署粒度。** 只有 Server 模块发生变化且已安装宿主支持当前契约时，仅发布目标 RID 的变更模块，以测试主机认可的来源签发新版本 .rkmodule，按现有计划上传应用。记录操作回执、运行版本、健康、真实请求、Core 和无关模块可用性。回退后核实上一版本真实提供服务。同版本测试使用现有停止或重启操作，不改版本目录。捆绑执行程序集按加载模型单独更新，必要时重启 Core。共享协议、Core 注册、Helper 或部署变化时部署匹配的受影响组件并注明原因。详见[模块在线生命周期](../architecture/RelaxKonOS.ServerModuleDistribution.Design.md)和[包管理](../architecture/RelaxKonOS.ServerModulePackage.Format.md)。

## 5. 跨工作包集成用例

以下全部待执行。每行按“准备 → 触发 → 独立核对”运行。多个平台共用用例时逐平台记结果，不以一次桌面成功覆盖另一端。

| 编号与追踪 | 场景及操作 | 通过条件 |
| --- | --- | --- |
| 07-T01 · P1-T01，O01–O04 | 模拟成功空、一个空来源加超时、成功项加超时、全部失败、明确不支持、未知组件和取消，贯穿接口解析与界面 | 依次为 Complete、Partial、Partial、Unavailable、Unsupported、授权状态 GET 的 404、无新结果。仅第一种确认当前范围内为空。宿主特性拒绝仍为 403 |
| 07-T02 · P1-T02，O05 | 在 H1/A 的读取未完成时切 H2/B，再分别切工作空间、设备、同服务重连和应用撤权。让旧成功、错误和收尾最后到达 | 新主体看不到旧事实、数量、路径、按钮或通知；旧回调不清新请求状态。客户端禁止发起时请求数为零，服务端整体拒绝时提供者读取数为零 |
| 07-T03 · P1-T02，A04、D01 | 对同一目标比较普通用户、文件 list/read/write、观察者、产品限定 controller 和到期提升。绕开按钮直接提交原领域请求 | 拒绝沿用真实政策，文件令牌不扩展为组件权限。临时许可清除与原服务端令牌有效期分别记录，不能将 UI 清空当作令牌吊销 |
| 07-T04 · P1-T03，C06 | 对 sing-box、mihomo、nginx、tailscale、squid、samba、docker、git、frpc、frps、postgresql 逐个核对注册、授权目标、成功和失败分支 | 11 个 ID 均有实际映射证据，samba 对应 smb，两个 FRP 对应 frp。读取失败不等于未安装，来源不明不自动认领，主机版本或信任修订变更后拒绝旧确认 |
| 07-T05 · C06，03-T07–10 | PostgreSQL 控制目录缺失、Tailscale 已提交且有 pending、任务活动或无法核对、替代依赖可用。相同响应交桌面和 Android | 查询不建目录、不改 ACL、不删除 pending。忙碌、待恢复、待核对和可用替代项判定一致。若现版仍有写入，记录失败，不修改期望 |
| 07-T06 · A02、A03，04-T01–05 | 用真实记事本和独立代码编辑器同时打开 F03，轮换先后保存。Git 项目编辑器和原生工具分别作为外部修改者。另测首次创建和另存覆盖竞态 | 首次提交携原始字节版本，后提交被拒且草稿保留。普通覆盖调用零次。新建目标被抢占时不覆盖，编码、BOM、换行及容量与基线逐入口比较 |
| 07-T07 · A02、A03、A05，04-T06–08、11 | 模拟提交成功但响应丢失、断连、撤权和 SSH 同名目标变化；分别测试 256 KiB 前一字节、边界和后一字节及原可用上限 | 不盲目重发。仅原会话可读时至多读回一次，证据不足保留未确认状态。普通 SFTP 覆盖不能冒充条件写。原能力未达到等价性则阻塞 |
| 07-T08 · A01、A04、A05 | 慢图解码时切到新图；媒体租约撤销后实际读取；上传中切换用户或云连接修订；SSH 改变指纹后重连 | 旧流释放，旧图不发布。租约实际拒绝，其他主体不可追加或结束上传。合法原用户重新授权后可续传，无损完整目标 |
| 07-T09 · A06、A07、A08 | 模拟 PID 复用及提权期间换主机。终端断线重附、Server 重启、转发启动中退出及管理窗口关闭 | 无替代进程被操作；合法重附与新建明确区分，旧输入输出不串流。仅结束所属会话时释放对应监听，不影响其他主体 |
| 07-T10 · D01、D02，05-T01–08 | 空注册表读取两遍，两个客户端从修订 0 并发保存；延迟刷盘，切换壁纸，注入坏 JSON，恢复单组偏好 | 查询无补写。首次保存只有一方成功，旧修订收到冲突。未持久化时不删旧壁纸，不把坏值覆盖为默认；无宿主设置、密钥或其他范围变更 |
| 07-T11 · D04、C06，05-T09–12 | 可信包索引缺失、程序根拒读、部分包损坏、权限文件丢失。Server 离线时重扫，再换 H2 检查依赖 | 合规目录能重建，不完整扫描不覆盖完整索引。未核实的包不激活，不恢复敏感授权。依赖变化不导致删除桌面程序或自动部署 |
| 07-T12 · D05、D02，05-T13–15 | 两个首次配置标记取四种组合，分别保存、跳过、取消，弹窗中切换主体，手动打开 Welcome | 仅两处均未完成且偏好读取成功时自动引导。跳过仅记本地，取消仅本会话，明确保存才更新远端。旧回调零写入 |
| 07-T13 · P1-T04，D03 | 对四模式、两种保留策略、四组件 16 个子集生成 128 组原始输入，再测非法项、UI 联动及本机空选 | 区分可达输入、无效组合和不适用字段。逐层对比 UI、请求、launcher 和脚本。LinuxUser 无四项展开；本机 Windows 删除空选能提示隐含四项 |
| 07-T14 · P1-T05，R01–R03 | 组合数据库与备份同根、父级共享、固定根改址、近似前缀、失效 Junction、挂载点和链接循环 | 已知删除范围与引用风险全部列出，解除链接不误报删目标；拒读和未解析处显式未知，不递归越界 |
| 07-T15 · P1-T06，R04–R05 | 模拟共享漂移、清理程序缺失及第四步 Mihomo 残留。Server 停止而 SSH 可用，随后切主机并注入迟到结果 | 正确标明最早失败、此前可能的副作用和不可达步骤。历史与现场可区分。无隐式提权，不把停止服务等同于未安装 |
| 07-T16 · P1-T07，02-T13、03-T13、05-T16、06-T14 | 分别从组件列表、详情、依赖入口、设置读取、包扫描和卸载预览执行首次观察，随后刷新两次、取消两次 | 每个入口单独满足第 6 节零变更断言。不可把用户主动提交索引重建混入扫描窗口 |
| 07-T17 · A、D 新库与三语 | 用 C1/C2、原库副本和 N1 交叉运行适用 A、D 用例。切换中、英、日检查权限拒绝、冲突、待核对和预览风险 | 核心操作只依赖必要授权。新账号无旧主机私有状态。各语言表达同一动作和风险，不出现裸问题码、秘密、关键提示截断或默认危险操作 |

### 5.1 与当前代码逐项对照的重点

- [组件注册表](../../RelaxKonOS.Server/Components/ComponentLifecycle.cs#L54)未知 ID 与[端点错误映射](../../RelaxKonOS.Server/Endpoints/ComponentEndpoints.cs#L87)明确区分 404 和不支持。不得为满足空列表测试将请求错误改为成功。
- [PostgreSQL 查询前置操作](../../RelaxKonOS.PrivilegedHelper/PostgreSqlOperations.cs#L39)和 [Windows Tailscale 查询分派](../../RelaxKonOS.PrivilegedHelper/TailscaleInstallerOperations.cs#L40)需比对目录、权限与事务证据，不能因方法名为 Query 就免验。
- [独立编辑器入口](../../Applications/RelaxKonOS.App.CodeEditor/CodeEditorPackageApp.cs#L38)、[Git 嵌入入口](../../Applications/RelaxKonOS.App.Git/ProjectEditorViewModel.cs#L31)和[记事本](../../Applications/RelaxKonOS.App.Notepad/NotepadApp.cs#L99)都要记录真实写入器分派。现有 [SFTP 写入](../../Client/RelaxKonOS.Client/Services/ServerCenter/SshExplorerClient.cs#L75)不能作为条件提交通过证据。
- [工作空间读取](../../RelaxKonOS.Server/Settings/WorkspaceSettingsService.cs)、[包扫描](../../Client/RelaxKonOS.Client/Services/Developer/DeveloperPackageManager.cs#L574)和[首次配置](../../Client/RelaxKonOS.Client/ViewModels/Shell/DesktopShellViewModel.cs#L151)分别在启动、登录、读取、明确提交后采集差异，避免用前一步初始化掩盖副作用。
- [现有远端只读方法](../../Client/RelaxKonOS.Client/ViewModels/ServerCenter/ServerCenterViewModel.Operations.cs#L342)会暂存部署请求，[本机 Broker](../../Client/RelaxKonOS.Client/Services/ServerCenter/LocalWindowsDeploymentBroker.cs#L19)可能触发 UAC。预览验收必须证明没有进入这些路径。

## 6. 证据、复测和阶段结论

### 6.1 零变更断言

每个只读场景从同一快照克隆两份，保持相同身份、时间窗口和后台任务。一份不发起操作，一份执行观察。记录执行前、请求返回后、后台队列稳定后三个时点，避免遗漏延迟落盘。

| 层级 | 证据与判定 |
| --- | --- |
| 调用链 | 模拟提供者分别计数。整体拒绝时业务读取零次；只读时安装、计划、恢复、下载、授权变更、配置写入、目录初始化和自动重试写均为零 |
| 部署与客户端 | 预览无 StageAsync、上传、Broker.OpenAsync、sudo 或 UAC、写锁、request.json、操作日志、主机最近使用时间、信任库及凭据库改动。只读扫描不提交索引 |
| 文件与存储 | 对比目标目录、链接、ACL、内容摘要、业务表行与修订、应用指针及操作回执。区分缓存接受和持久化。允许的访问审计、后台采样及系统访问时间单列来源，不能只以活动数据库文件摘要作判断 |
| 原生行为 | 核对真实 HTTP 响应、进程或服务状态、共享权限、监听、证书指纹及合成任务计数。预览窗口不执行重载或重启。需要重启核对的项目另启独立测试阶段 |

### 6.2 结果登记模板

以“候选提交 + 用例 + 平台模式 + 入口 + 身份 + 分支”作为执行行标识。证据按运行号保存在受测数据根之外。记录方式分自动化、模拟、实机和历史对照；结果分通过、失败、阻塞、未执行和不适用。模拟成功不能覆盖真实提供者未测。

| 运行号与候选制品 | 专项 / 集成编号 | 环境与身份代号 | 前置状态及操作 | 预期和实际 | 结果、证据、缺陷及复测 |
| --- | --- | --- | --- | --- | --- |
| 待填 | 例如 03-T07 / 07-T05 | E1、H1、A | 控制根不存在，打开详情两次 | 期望不创建目录，实际待测 | 未执行 |

报告同时列出 72 个专项的已映射数量、展开后的适用执行行数、通过数、各类未通过数、17 个集成场景及 7 项公共要求的结论。不适用须有具体平台或契约依据，不能用环境缺失代替。禁止记录密码、令牌、私钥、原始设备标识、完整主机路径或用户文件正文。

出现越权、隐式提权、非预期删除、静默覆盖、跨主体串用、预览写入或关键风险漏报时停止对应实机链路，先保留脱敏证据再还原。修复后在新候选构建上重跑原失败分支、相邻反例和受影响的消费端。涉及公共协议、作用域或有效用户执行链时重新执行全部相关平台矩阵。不得只保留最后一次成功记录。

### 6.3 P1 通过条件

1. G0–G6 各有证据，受影响项目构建成功，现有回归和新增检查均实际执行。72 个专项与 17 个集成场景均有可追踪结论，全部适用执行行通过，未关闭的失败、阻塞或未执行项为零。
2. P1-T01–T07、14 个应用入口与 11 个组件 ID 有对应证据，支持平台的真实读写、权限、容量、旧响应和零副作用均通过。不可用或拒绝的预期场景必须实际验证其拒绝结果。
3. 对照 P0 的真实差异有明确说明。没有用禁用原有能力、跳过 SSH、隐藏坏包、清空数据或修改测试预期来消除失败。新库测试与保留数据重装分开报告。
4. 交付第 7 节材料，并同步总设计、P1 跟踪状态及相关应用文档。仅完成设计或测试夹具时保持“待验收”。

## 7. P2 交接与试点准入

[P2 的顺序](RelaxKonOS.StatelessApplications.Design.md#6-实施顺序与退出条件)为 B01 Git → B06 Nginx → B05 SMB。P1 通过后仅放行第一个试点。后一个试点可先做只读盘点与样本准备，生产实现按前一试点的验收结论推进。

**共同交付物**

- 可复现候选清单、四种模式的环境和还原记录、P0 与 P1 差异、完整用例到证据索引和未支持范围。
- 已验证的观察摘要及动作样本、O01–O06 错误反例、跨主体与代次夹具、权限和有效用户矩阵。
- 条件提交与冲突恢复样例、容量及文件系统限制、R01–R05 路径风险样本、零写入断言和真实回执对照。
- 每个试点的现有状态来源、要取消的唯一依赖、仍需保留的凭据或所有权、失败恢复方案及原生功能探测。P1 不删除旧表、文件或所有权台账。

| 试点与代码入口 | P2 开工前必须具备 | 试点完成后才能交出的证据 |
| --- | --- | --- |
| B01 [Git 仓库服务](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.cs) | 原登记仓库、未登记仓库、关联工作树、越权目录、外部切分支及旧提交夹具。对照 [GitRegistrationChecks](../../Tests/Server/RelaxKonOS.Server.Tests/GitRegistrationChecks.cs) 和 [GitConflictChecks](../../Tests/Server/RelaxKonOS.Server.Tests/GitConflictChecks.cs) | 无旧登记可打开授权仓库，收藏不授予权限，外部变化可见，冲突不覆盖，构建记录丢失不阻断日常 Git |
| B06 [Nginx 站点](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Sites.cs) | Git 试点结论、真实配置入口与 include 图、同名节点、共享证书、未知指令、ACL 和失败回退副本。对照 [WebServerChecks](../../Tests/Server/RelaxKonOS.Server.Tests/WebServerChecks.cs) | 不依赖 sites.json 发现站点；局部编辑保留未知内容，外部修改拒绝旧提交，校验或重载失败后原 HTTP/HTTPS 请求仍正确 |
| B05 [SMB 平台适配](../../RelaxKonOS.Server/FileServices/SmbPlatformAdapters.cs) | Nginx 试点结论、Linux include 和 Windows 原生共享、共享权限与文件 ACL、台账缺失及漂移样本。对照 [SmbReadChecks](../../Tests/Server/RelaxKonOS.Server.Tests/SmbReadChecks.cs) | 无旧登记仍能观察授权共享，合法账号可访问、未授权账号仍被拒绝。未知归属不触发接管、自动清理或重置全局安全设置 |

**2026-12-15 交接调整。** 按项目方要求，P1 环境受限项延期补验，允许继续 P2、P3 开发。验收仍未通过。[候选记录](RelaxKonOS.StatelessApplications.P1-07.E0.md)保留原始结果。

| 待补项 | 所需环境与复验结果 |
| --- | --- |
| G1–G2 目录链接 | Windows 可创建目录符号链接，Server --components-only 实际执行 linked/nginx.json，通过且无跳过 |
| G1–G2 Tailscale | 允许启动测试 apphost，--quiescence-only 完成握手、真实进程检测和正常退出，再跑完整离线矩阵 |
| G0、G3–G6 实机 | Windows 和 Linux 各系统、用户模式，验证独立 S0/S1 还原，再核验读写、权限、保留卸载重装与新库对照，补齐专项和集成证据 |

延期不授权在现用主机执行卸载，也不免除产品缺陷修复和最终验收。
