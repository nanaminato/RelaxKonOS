# P1-01 · 四种安装模式的 P0 基线与测试夹具

> 关联 [P0 状态清单](RelaxKonOS.StatelessApplications.P0.md)与 [P1 实施方案](RelaxKonOS.StatelessApplications.P1.md)。源码基线 `3023dfeb1`。本文完成脚本核对、测试设计与脱敏样例，**尚未执行实机安装、卸载、重启、容量测量或还原演练**。下文“预期”用于与实测比较，不是通过记录。

## 1. 目的与判定方式

在修改观察、条件写入和卸载预览之前，固定三个参照物：同一版本保留数据重装前后有什么变化，原客户端在哪些边界能正确工作，探测会不会写业务状态。要能区分“程序已移除”“文件仍在”“原账号能读取”“重启后业务仍可用”四种结果。

- **现状基线**记录当前实现，包括已有缺陷。例如卸载后 Guardian 不再执行是当前行为，不能记作独立运行通过。
- **用例通过**要求实测符合本用例断言并留存证据。发现差异记失败，附最小复现和后续责任项。未提供的能力注明不适用依据；环境或权限不足记阻塞。
- **P1-01 退出**要求四种部署模式及故障样本有可复核结果。已知差异可作为基线登记，但不能改写预期来消除失败，也不能把 P5 的目标当成今天已提供的能力。

## 2. 环境与隔离

以下是建议的首轮固定样本，不是产品支持范围声明。每组使用独立、可回滚的虚拟机或克隆，禁止指向日常账号、真实业务主机、共享生产卷或真实密钥。使用同一提交构建的对应 RID 完整 Server 包，记录版本、包摘要和客户端版本。程序包与证据放在卸载范围外。

| 编号 | 主机与身份 | 依赖和变量 | 重点证据 |
| --- | --- | --- | --- |
| P0-L | Ubuntu 24.04 x64，systemd，管理员通过受控提升部署，独立普通用户检验权限 | linux-x64，系统模式，默认根和自定义根各一轮。记录服务用户、UID、组、HOME、Helper、Guardian 选择 | systemd 单元、实际配置入口、data 链接、身份材料、数据库和共享引用 |
| P0-LU | 同发行版的干净克隆，非 root 测试账号 A、另一个普通账号 B，独立 HOME，Linux /proc | Bash、Python 3、curl、flock、realpath、常用 GNU 工具、可用的本机登录环境。默认 XDG 与自定义四根分轮，Guardian 开关各覆盖一次 | UID、四根、清单、socket、进程启动时间、端口、守护任务和日志 |
| P0-W | Windows 11 x64，管理员安装，普通用户验证，NTFS | win-x64，PowerShell、服务管理器、支持 Junction 的本地卷。记录 Server 服务 SID、LocalService、Helper、Guardian 和 ACL | 程序载荷、数据连接、主机配置留存、服务 SID 与密文可读性 |
| P0-U | 独立 Windows 11 x64 克隆，桌面用户 A 非提升启动，另一用户 B 验证隔离 | win-x64，个人模式。允许测试环境按安装器提示单独完成 Helper 的 UAC 操作。记录当前用户 SID、启动项和个人 Helper | LocalAppData 范围、HKCU、个人数据连接、凭据与权限。不得套用系统模式配置备份规则 |
| P0-F | 从上述已验证快照派生的故障副本，每个故障独立还原 | 仅合成数据、受控失效目标和模拟返回值。风险路径优先离线计算 | 失败阶段、剩余状态、已发生副作用、是否能回到快照 |

**准备顺序**

1. 在空机登记 OS 构建、架构、文件系统、时区、登录身份、服务与端口占用、既有目录和挂载。测试网络仅回环或隔离网段。既有目标非空或身份不符时停止，换干净副本。
2. 保存空机快照 S0。校验发布包清单，保留包外部副本。禁用会自动重装或重启被测服务的外部测试编排。管理员和普通用户使用不同的测试凭据。
3. 安装、创建样本并停止并发写入，在一致性点保存 S1。数据库使用受支持的一致性备份或关机快照，不能仅复制活动中的 SQLite 主文件。额外恢复副本放在独立卷，不使用同一 DataRoot 内的备份作为唯一恢复材料。
4. 从 S1 克隆并实际验证可启动、可登录、业务样本可读和权限隔离。通过后才允许在另一副本执行保留卸载。重装失败先保存现场再还原，不在原失败现场混入下一组样本。

## 3. 可复用的测试数据

每轮使用唯一运行号，以下名称均追加运行号。样本清单保留在测试根之外。主机不支持某能力时，保留相同结构的离线夹具并注明模拟，不能替代实机证据。

| 样本 | 准备方法 | 保留与丢失对照 |
| --- | --- | --- |
| F01 用户和设备 | 建立有权主体 A 与受限主体 B，分别创建同名不同值的工作空间设置和书签，A 配对一台测试设备 | 原账号重新登录可读自己的值，B 不可读 A 的私有项。另用空客户端连接，区分设备缓存和 Server 数据 |
| F02 存储与密钥 | 写一条可查询的主库业务记录、一条告警确认和一项由 K 保护的合成凭据。另记录系统审计库是否启用 | 分别验证主库、event-alerts.db、security-audit.db 和凭据实际使用结果。JWT 留存不代表 Data Protection 可解密。无适用凭据功能时报告缺口 |
| F03 文件与原生资源 | 根外创建可写文本、只读副本、带空格和中文的路径、拒绝 B 访问的目录。留一个不由平台管理的静态服务，响应固定运行号 | 对比字节摘要、所有者、ACL 和真实请求。已在内存中的服务需重启后再测，避免缓存掩盖文件丢失 |
| F04 持续任务 | Guardian 启用时设置仅向独立测试目录追加时间和运行号的无害任务。关闭组不注册任务。选一个可验证的原生独立服务作对照 | 卸载前至少观察两个执行周期，停服后跨两个周期，重装后再观察两个周期。区分定义保留、暂停、重复执行和漏执行 |
| F05 根与引用 | 系统模式记录受管与外部资源各一项，优先共享、网站和证书。构造合成 PostgreSQL 数据与备份、MySQL 数据、Compose 挂载、部署 mounts、Guardian 工作目录关系 | 对照 P0 第 1、3 节。实际对象与仅有路径的样本分开标注。路径夹具不得放入正在运行的真实数据库目录 |
| F06 客户端 | 记录 C 下的桌面偏好、授权、主机指纹、应用索引和一个已安装官方包。保留 A 的客户端并准备全新测试配置 | 仅卸载 Server 时 C 不应被清理。空客户端不继承敏感授权。B 的信任缺失不得被解释成远端安装缺失 |

## 4. P0-LU · Linux 用户模式专项

### 4.1 四根、身份与执行链

[bootstrap 用户分支](../../deployment/bootstrap/install-relaxkonos.sh#L94)委托[用户安装包装器](../../deployment/user/install-relaxkonos-user.sh)，实际生命周期由 [relaxkon](../../deployment/user/relaxkon)执行。协议模式为 LinuxUser，安装状态文件的 mode 为 user。此处不能套用 P0 中系统模式 D/server 的公式。

| 根 | 环境覆盖 → XDG 默认 | 程序读写内容 | 保留卸载后 |
| --- | --- | --- | --- |
| U-data | RELAXKONOS_USER_DATA_ROOT → XDG_DATA_HOME/relaxkonos，未设时 ~/.local/share/relaxkonos | server/versions/{版本}、server/current、bin/relaxkon。程序旁的 server/data 链接到 U-state/server | 删除 U-data/server 和 U-data/bin，包括本机启动入口。脚本没有递归删除整个 U-data |
| U-config | RELAXKONOS_USER_CONFIG_ROOT → XDG_CONFIG_HOME/relaxkonos，默认 ~/.config/relaxkonos | appsettings.user.json、listen-host（若配置）、secrets 下的 JWT、Guardian 和可观测性材料 | 保留。核对归属、权限与使用结果，不读取或粘贴秘密值 |
| U-state | RELAXKONOS_USER_STATE_ROOT → XDG_STATE_HOME/relaxkonos，默认 ~/.local/state/relaxkonos | install-state.json、install-manifest.json、server/relaxkonos.db、server/security-audit.db、Guardian 数据、logs、run 下的锁、PID、启动时间与 socket | 保留持久数据，安装记录改为 installed=false。运行文件不得当作存活依据 |
| U-cache | RELAXKONOS_USER_CACHE_ROOT → XDG_CACHE_HOME/relaxkonos，默认 ~/.cache/relaxkonos | 用户缓存和发布包下载相关内容 | 保留；不能用缓存是否存在判断安装状态 |

**路径约束。** [根校验](../../deployment/user/relaxkon#L20)要求绝对路径且不能为 /，规范化后拒绝严格祖先与后代关系。当前比较对相等值直接放行，不能声称已拒绝两个根指向同一路径。相等、符号链接别名和覆盖同一物理目录只做离线风险样例，实机使用四个互不重叠的独立目录。

**身份与观察。** 启动时 Server__Mode=user、Privileges__Backend=disabled，PAM 使用进程内 login。默认回环监听，端口默认 5000，测试选空闲的 15080。服务进程与可选 Guardian 在同一用户上下文启动。检查真实 UID、PID 和 /proc 启动时间，不能仅凭 PID 文件判断。私有目录由脚本设 0700，重点核对 manifest、秘密文件及控制 socket 的实际权限。明确记录无法采集的项。

### 4.2 保留数据重装操作卡

以下是隔离环境操作说明，未在本次任务执行。用外部完整解压包作为 BUNDLE，包内必须包含 Server、Guardian、用户启动器和发布清单校验工具。即使关闭 Guardian 也要满足[完整包检查](../../deployment/user/relaxkon#L177)。以下入口均相对于该包，保留卸载后不能依赖已删除的 bin/relaxkon。

1. **LU-01 环境**。确认 A 非 root，无运行实例或并发生命周期操作。默认组核对四个覆盖变量和 XDG 实际值。自定义组在每次新登录后为同一账号恢复上述四个环境变量，分别指向隔离目录下 data、config、state、cache。仅在安装命令上传根参数不会让后续命令自动记住这些路径。记录端口和监听地址。
2. **LU-02 首装**。从包目录执行 `./deployment/user/relaxkon install --bundle "$BUNDLE" --port 15080 --guardian-enabled true`。另一副本显式使用 false。保留默认清单校验。记录退出码、版本、当前链接目标和 [install-state](../../deployment/user/relaxkon#L126) 的脱敏安装 ID、installed、guardianEnabled、listenUrl。核对 manifest 的 programRoot、configurationRoot、databaseRoot、secretsRoot、logsRoot、cacheRoot、stateRoot 与四根一致。
3. **LU-03 可用性**。在同一环境执行 `./deployment/user/relaxkon status`。按[状态实现](../../deployment/user/relaxkon#L308)分别检查 U-state/run/server.sock 的 /ready 和回环端口 /healthz，二者均通过后再用 A 登录、写入 F01–F04，验证 B 无权读取。核对程序旁 data 的实际目标和 U-state/server 中的主库。采集 T0 并完成 S1 恢复演练。
4. **LU-04 保留卸载**。只在已验证的克隆内，从外部包目录执行 `./deployment/user/relaxkon uninstall --retain-data`。检查 U-data/server、bin 已移除，U-state 与 U-config 仍在，installed=false，安装 ID 保持，原 PID 与启动时间组合已结束，原控制接口和端口不再服务该实例。使用外部启动器复查 status，正常停止分支返回 1，不能把该退出码当作卸载失败。
5. **LU-05 重启**。重启隔离机，以同一 A 登录，复原相同环境变量，先观察是否意外自启。核对外部服务与样本文件，不运行会重建安装目录的命令。区分日志残留和任务真实执行。
6. **LU-06 同版重装**。从外部包重复 LU-02，显式复用原端口及该组 Guardian 选择。核对有效安装 ID、installed=true、current、data 链接、UID、socket 和双健康检查。重新登录后复核书签、权限、告警、合成凭据和任务。若出现空库，先对比四根、HOME、UID 与实际主库，不先建新用户或重新生成秘密。
7. **LU-07 失败路径**。以离线夹具检验缺少状态、清单字段不全、越界记录、端口占用、旧 PID 和同根别名。清数据分支需要显式确认并检查清单范围，保留分支不调用该范围检查。两者均移除程序和 bin，清数据分支另删除 config、state、cache。此项不要求真实清数据。用户模式没有四组件清理步骤。

**专项判定。** 两组的身份、四根、端口和实际数据库均可对应；启动器移除后仍能从外部包重装；普通用户未获得额外系统权限；Guardian 开关与实际进程相符。保留卸载也会停止 Guardian。若状态记录显示已卸载但进程仍在，按失败登记，因为[卸载实现](../../deployment/user/relaxkon#L436)允许 stop 失败后继续。观察夹具不得调用获取生命周期锁的命令替代只读检查，锁操作会创建目录或锁文件。

## 5. 另外三种模式的操作卡

统一按 T0 首装并填充样本 → T1 保留卸载后 → T2 系统重启后、重装前 → T3 使用同包同根重装后采证。记录每一步的时间、退出码和独立业务探测。安装包由测试机外部保留，重装用 install，不能用 repair、upgrade 或恢复旧快照代替。仅保留卸载，不选组件，不传删除数据选项。

### P0-L · LinuxSystem

1. 通过 [Linux bootstrap](../../deployment/bootstrap/install-relaxkonos.sh) 以系统安装身份选择 `--mode system --bundle <完整包目录> --server-port 15080`，固定 Guardian 选择。首轮使用 /opt/relaxkonos 与 /var/lib/relaxkonos，另一个克隆显式传互不包含的安装根和数据根。记录实际生效路径及仍固定在默认位置的组件。
2. T0 检查 [systemd 部署](../../deployment/linux/install-relaxkonos-services.sh)的 Server、Helper 和选装 Guardian，核对服务用户、HOME、程序 data 链接、主库与审计库位置。创建 F01–F06，记录共享权限、站点内容及证书指纹。通过 S1 演练后进入卸载。
3. 从外部包调用[卸载入口](../../deployment/bootstrap/uninstall-relaxkonos.sh)，显式传原 install-root、data-root 和 expected-installation-id。确认实际目标匹配。T1 检查程序与平台单元移除、安装记录未激活、D/deployment/server.env 在原配置存在时以 0600 留存。只核对权限与恢复结果，不输出文件内容。
4. T2 探测外部与受管服务，检查是否仍引用已移除程序。T3 按原参数首装，验证身份、服务 UID、主库记录、密钥可用性、站点实际响应和共享读写边界。自定义根组额外核对 P0 中数据库、代理、FRP 固定根。

### P0-W · WindowsSystem

1. 从 [Windows 安装入口](../../deployment/bootstrap/Install-RelaxKonOS.ps1)选择 `-Mode windowsSystem -BundlePath <完整包目录> -ServerPort 15080`，记录 ProgramFiles 与 ProgramData 下的实际根、当前载荷、服务 SID 和初始 ACL。
2. T0 用管理员及受限用户分别访问测试共享。核对 [Server 安装配置](../../deployment/windows/Install-RelaxKonOSServices.ps1)、程序旁 data Junction 的真实目标和受保护凭据。记录服务的实际登录身份，不把服务 SID 作为登录账号。
3. 使用[卸载脚本](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1)传原模式、InstallRoot、DataRoot 与 ExpectedInstallationId。T1 核对平台服务和程序移除，Junction 已拆离且目标数据仍在。原配置存在时核对 D/deployment/appsettings.host.json 的 ACL，不复制内容到报告。
4. T2 检查重启后的服务、共享与证书引用。T3 同版重装，确认新 Junction、原身份关联、数据库解密、外部服务和权限。若记录仍在但 LocalService 无法访问，登记 ACL 或密钥恢复失败，不当作空库。

### P0-U · WindowsUser

1. 使用未提升账号 A，以 `-Mode windowsUser -BundlePath <完整包目录> -ServerPort 15080` 启动。默认根为 LocalAppData/RelaxKonOS-Personal 下的 program 与 data。个人 Helper 所需授权与启动器运行身份分开记录。
2. T0 按[个人安装器](../../deployment/windows/Install-RelaxKonOSPersonal.ps1)检查用户 SID、当前进程、按 SID 区分的 Helper、HKCU 启动项、data Junction、D/server 和 D/compose。另记录客户端 C 的实际位置，避免混淆同一用户下的两种数据。
3. 仍以 A 非提升运行外部卸载器，明确传 windowsUser、两个个人根和原安装 ID。T1 检查个人实例退出、启动项移除及 Helper 权限收尾。单独记录主机设置和凭据能否恢复，不能预填系统模式 appsettings.host.json 留存结论。
4. T2 重新登录 A，确认是否意外自启。B 不得继承 A 的授权。T3 使用原 A 重装，验证实例唯一、原数据可读、凭据可用、客户端偏好及其他用户不受影响。参考[个人生命周期检查](../../Tests/Deployment/WindowsPersonalLifecycleChecks.ps1)，其中真实 UAC 操作只能在指定隔离环境执行。

## 6. P1-01 测试夹具与断言

### 6.1 授权发现与组件状态

下表每行是一份脱敏输入。H1、H2 为不同主机，A、B 为不同用户，g1、g2 为连接代次。单独记录现版返回值与 P1 预期，不能把拟议 Outcome 写成已上线字段。

| 编号 | 输入 | P1 期望与禁止行为 |
| --- | --- | --- |
| O01 | H1/A/g1，服务与配置两个来源均成功，均为空 | Complete，授权范围内为空。不自动安装 |
| O02 | 同上，服务为空，配置超时 | Partial，零项但显示缺口。不能判断未安装 |
| O03 | 服务含一个可读实例，第二来源无法读取 | Partial，保留授权结果，不披露隐藏路径和数量，禁止批量覆盖 |
| O04 | Helper 离线、全部超时、平台明确不支持三组 | 前两组 Unavailable，后一组 Unsupported。记录当前 State、Modes、Problems，不以 State=null 推导未安装 |
| O05 | 未认证、整请求拒绝、撤权后旧响应、H2/B/g2 登录后收到 H1/A/g1 的结果 | 分测 401、403、取消和迟到响应，旧结果不得进入新会话，不保留越权缓存 |
| O06 | 同组件分别为外部系统包、未知归属、恢复中、存在待办、确认后修订改变 | 从[组件契约](../../Shared/RelaxKonOS.Protocol/ManagedRuntimes/ComponentLifecycleContracts.cs)记录来源、修订、恢复标志、操作引用和按钮原因；不得从读权限推导卸载权。变更冲突用模拟执行器验证 |

### 6.2 路径和故障

| 编号 | 固定输入 | 对照结果 |
| --- | --- | --- |
| R01 | D=/var/lib/relaxkonos，子树 databases/a/data、postgresql-control/backups/a、mysql/b/data，旁路 /var/lib/relaxkonos-components/frp | 前三项落在默认递归范围，最后一项不是 D 的子项，但可能受显式组件动作影响 |
| R02 | 改 D 为 /srv/rk-data，保留默认固定路径，另加 /srv/rk-data-old | 固定路径需分开报告，近似前缀不等于包含 |
| R03 | 符号链接循环、失效 Junction、跨卷挂载、上级共享、无法读取引用、LU 四根别名 | 区分解除链接、目标受影响和未知。记录未核实原因，不跟随越界目录，不用真实删除做证明 |
| R04 | 系统模式删除数据且组件空选、部分选择、仅选择 SMB 并保留数据、Mihomo 残留 | 按[清理代码](../../RelaxKonOS.Server/Installations/ManagedComponentCleanup.cs)对照四项展开、拒绝、单项和前序副作用。个人 Windows 的 SMB 跳过单测。LinuxUser 不复用此顺序 |
| R05 | 安装 ID 不匹配、安装记录缺失、主机指纹变化、Server 停止、SSH 不可用 | 主机验证失败与软件不存在分开，记录哪条通道仍可观察。禁止临时安装探测工具或自动提权 |

**只读测试方法。** 从稳定的 S1 克隆取一次无操作对照，再用同长度观察窗口执行两次查询、两次刷新、两次取消。分别对比授权、服务启停、进程身份、业务配置摘要、权限、安装计划、下载、任务、回执和根目录增删。递增日志、正常访问审计与定时采样按写入方单列，不用整个活动 DB 的字节变化判定业务写入。模拟执行器的变更调用数目标为零；现版不存在的预览只记录夹具，待 P1-06 执行。发现探测自身创建文件或修改状态时保留差异，不将其忽略。

### 6.3 A02/A03 文件编辑容量与冲突

[记事本入口](../../Applications/RelaxKonOS.App.Notepad/NotepadApp.cs)当前调用普通 WriteAsync，[代码编辑器](../../Applications/RelaxKonOS.App.CodeEditor/SdkEditorWorkspaceFiles.cs)使用条件写入。[GitTextFileWrite](../../Shared/RelaxKonOS.Protocol/Git/GitTextFileWrite.cs)的 256 KiB 是条件路径限制，不能直接填写为记事本现有上限。

1. 准备最终字节数为 0、1、262143、262144、262145、524288、1048576 的可丢弃文本，分别覆盖 ASCII、UTF-8 中文、带 BOM 和 CRLF。极小文件仅选可表达的组合。以含 BOM 的最终编码字节数计量，记录摘要。
2. A02、A03 分别在实际支持的 Server 和 SSH 通道做打开、等长修改、保存、另存新文件、关闭重开和原生读回。记录每步是否成功、错误码、返回版本、写后大小与摘要。未提供的通道按能力记录。
3. 相邻成功与失败样本间用等编码可表示长度细分，复测临界值两次。全部成功只记“已验证至少 1 MiB”，不能声称无限制。打开上限、覆盖上限和另存上限分列。
4. 用两个窗口打开同一副本，A 保存后 B 提交旧内容，另测外部替换、同名新建和提交后断连。当前若发生覆盖，记录实际行为和字节证据。P1-04 目标是拒绝过期写入、保留编辑内容且不降低已验证容量。参考[记事本检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/NotepadWorkspaceChecks.cs)。

## 7. 证据记录与验收

每个运行号建立独立证据目录，按环境、T0–T3、故障样本及恢复结果归档。只写相对路径或脱敏代号、权限摘要和匹配结果。禁止归档原始环境、密钥、凭据、数据库、私钥文件、完整请求头或含秘密的日志。密钥验证只写“同一身份可用 / 需授权 / 不可恢复 / 未验证”。

| 运行号 / 用例 | OS、模式、版本、角色 | 时点与操作 | 输入或目标引用 | 预期 | 实际及证据编号 | 判定 / 后续 |
| --- | --- | --- | --- | --- | --- | --- |
| 待填 | 记录包摘要和快照编号 | 每个时点独立一行 | 脱敏路径、关系或样本号 | 对照对应操作卡 | 含退出码、原生探测、应用观察 | 未执行 |

| 检查项 | 通过条件 | 当前状态 |
| --- | --- | --- |
| 环境恢复 | 每个基础环境有 S0、S1 及实际还原证据，原始发布包和恢复副本在卸载范围外 | 未执行 |
| P0-L、P0-W、P0-U | 各有 T0–T3 记录，原身份与授权、业务数据、外部资源、密钥使用和持续任务均逐项核对 | 未执行 |
| P0-LU | 默认与自定义两轮均完成 LU-01 至 LU-06。LU-07 单列离线结果。四根关系、开关、状态记录、双健康和原生业务均有证据 | 未执行 |
| P0-F 和只读断言 | O01–O06、R01–R05 的输入已定义，实测或模拟来源明确，无未解释的业务变更。尚无实现的断言交对应工作包 | 样例已定义，未运行 |
| A02/A03 | 分应用、通道和操作记录最大成功值、首个失败值或已测下界，冲突与不确定回执可复现 | 未测量 |

**交接。** P1-02 接收 O01–O05 和权限样本，P1-03 接收 O06，P1-04 接收容量与冲突记录，P1-05 接收 F01、F06，P1-06 接收四模式路径事实和 R01–R05。对越权、非预期删除、不可恢复或静默覆盖立即停止相关实机分支，保留现场并登记阻塞。缺少实测证据时只标记文档准备完成，不关闭 P0 或 P1-01。
