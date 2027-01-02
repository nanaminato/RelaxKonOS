# RelaxKonOS SMB 运维基线

本文件冻结首轮 SMB 控制面的宿主支持矩阵和安全边界。它不改变
`RelaxKonOS.FileServices.Smb.md` 的范围，并遵循[受管安装服务 Goal](../RelaxKonOS.InstallationServices.Goal.md)的公共安装任务契约。

部署、回滚、诊断和卸载步骤见 [SMB 管理员指南](./RelaxKonOS.FileServices.Smb.Administrator.md)。

Windows 共享创建完成名称预留后会重新枚举。若清单完整、目标名称仍空闲，但其他共享变化导致父修订不一致，服务端在调用 Helper 创建前停止。审计成功且原预留逐字段匹配时，只释放本次未派发的名称，回执记为冲突。客户端须重新读取和评审。遇到同名对象、清单不完整、预留被替换或审计失败时保留待核对状态。此规则不授权移除原生共享。

共享操作只有在进入终态时才在 `protected_record` 的加密正文前写入 32 字节 SHA-256 校验值。输入依次是操作号、所有者摘要、目标摘要和代次组成的固定 JSON 对象，以及完整密文。待处理操作保留加密的恢复信息，终态回执去掉恢复信息。在线分页先鉴别记录再筛出待处理项，每页最多 32 个操作号。目标预留在同一 SQLite 写事务中核验该目标此前各账号的记录，无法核实时回滚，不派发原生写入。

组件检查和平台清空没有服务密钥，在同一只读快照中逐行检查操作号、摘要、终态代次 1 至 3 和密文校验值。校验值用于发现错位或损坏，不能防止拥有数据库写权限者重算校验值或回滚整个库。在线仍需服务密钥验证密文内的操作和阶段。旧终态记录缺少校验值时不接受为结案依据，涉及它的在线读取、同目标写入、组件清理和平台清空会被拒绝。保留原主库及密钥供核对，不要手改标记或清除记录。详见[终态核验](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-terminal-1037)。

Windows 和 Samba 的操作日志按操作号、所有者、目标、代次、待处理标记及上一版密文一起条件更新。若同代密文被替换，旧执行方不能覆盖证据或解除目标占用。重启后的观察结果不用于自动重发。见[预留与恢复记录验证](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-reservation-1032)。

Windows 共享观察与平台离线清理共用台账结构检查。在线观察还要解密核验已完成的创建回执，修改预留、完成和撤销未派发的修改也要在写事务内重验。主机库第 47 版在线读取还要核验当前状态凭据。缺少或无法解密凭据时保留现场，禁止为恢复管理权直接改写台账。离线结构检查不授予共享管理权，非空归属阻止要求台账为空的组件清理。[状态与卸载回归](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-state-1072)。[创建凭据实测](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-creation-1071)。共享 ID、名称、规范化名称、路径摘要、创建操作及原始和当前摘要必须一致。创建预留只有在待执行操作等于创建操作时才能缺少原始摘要，此时当前摘要必须为空。修改预留必须保留两个摘要。待执行操作与待核对标志必须同时存在或同时解除。损坏记录使归属来源失败并阻止清空，仍可保留数据。完整记录可结案，仍会阻止要求零归属的组件清理。已移除全机安全策略台账的业务读写接口，卸载检查仍保留对存量记录的只读核验。详见[第 1028 轮实测](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-receipt-1028)。

## 本轮验收记录（2026-09-10）

- Goal 0：已审计 Protocol、Host elevation、Linux one-shot Helper、Windows LocalSystem pipe、HostGlobal ledger、审计、应用注册和本地化；本文件冻结支持矩阵、固定资源、超时与保留期，并记录了威胁处理。
- Goal 1：SMB-only Client↔Server DTO、路由和 `SmbLifecycleAction` 均在 `RelaxKonOS.Protocol`；Server/Client 只引用该路由常量。`SmbManage` 授权精确绑定 `smb:managed` 与 JWT `jti`，有效期五分钟。
- Goal 2–5：所有 SMB 特权请求均经封闭的 Helper operation；检测、固定包/服务动作、Linux 受管 include 事务、Windows API/ledger/snapshot、Samba credential 及无秘密审计均已接通。Helper 不提供 shell、PowerShell、通用命令、任意 service/package/path/SID 或通用配置写入。
- Goal 6：内置 App 使用 typed client；Linux 凭据 UI 仅在 capability 启用时显示，Windows 不暴露密码/账户操作。SFTP、FTP/FTPS、WebDAV、NFS 未注册任何 DTO、Provider 或 UI。
- 自动化验收：`dotnet build RelaxKonOS.sln -c Debug -m:1 -p:UseSharedCompilation=false` 与 `RelaxKonOS.Server.Tests --file-services-only` 均通过；测试替身覆盖 resolver 的 fail-closed 行为、协议锁派发和 Windows security snapshot/drift。

Goal 7 的真实宿主 mutation / 第三方客户端测试**尚未在此开发机执行**：必须在隔离 Debian/Ubuntu 与 Windows Server 2019+ VM 按下文测试矩阵执行，不能用当前 Windows 开发环境、root 或 LocalSystem 权限替代。这是受控集成验证的部署前置条件，不影响 CI 中不需 root/LocalSystem 的自动化检查。

## 支持矩阵

| 宿主 | 最低要求 | 固定资源 | 允许共享根 |
| --- | --- | --- | --- |
| Debian 12 / Ubuntu 22.04、24.04、26.04 | systemd、Samba 4（`smbd`） | `samba` 包、`smbd`、`/etc/samba/smb.conf` 中唯一 RelaxKonOS marker、`/etc/samba/relaxkonos.conf` | 任意已存在的真实目录 |
| Windows Server 2019+ | LanmanServer、SMB Server API | LanmanServer、由 HostGlobal ledger 标记的 share/ACL/security snapshot | 任意已存在的本地目录 |

Samba 安装只使用发行版的受信任默认仓库和固定的 `samba` 包；不会接受仓库、包名或版本。Linux 健康检查为 `testparm`、`smbd` active 与 TCP 445 listening；Windows 为 API 回读、LanmanServer 状态和 TCP 445。

Windows 系统版由 LocalSystem Helper 使用 NetShareEnum、NetShareGetInfo、NetShareAdd 和 NetShareSetInfo 读取、创建共享并评审更新备注与权限。普通清单请求只接受操作号及协议元数据。Helper 在各页前后复核 LanmanServer 的 Shares 与 Security 注册表时间。变化时丢弃跨越变化的页面，已有页面仅供查看。缺少可核实的起始时间时最多展示首个成功页。默认共享、隐藏共享和特殊类型不进入编辑流程。

NetShareSetInfo 在使用 SHARE_INFO_502 时可能返回成功但忽略路径变更。平台不提供改路径或删除后重建的操作。目录身份、共享配置摘要、注册表时间和平台创建回执均不能证明共享从未被删除并同名重建，Windows 共享移除保持禁用。原位更新后须核对原生结果，无法确认归属时保留记录供核实。

该宿主行为可用 `Tools/verify-windows-share-path.py` 在目标 Windows 主机上复验。

Windows SMB Server 全局安全状态通过 Helper 固定绑定的 `MSFT_SmbServerConfiguration` 只读检测。服务启停、共享创建和更新均不会修改协议版本、身份验证或空会话设置。

检测到策略不符合基线时，状态查询报告 `file-services.smb.windows_security_configuration_required`。原策略台账保留，普通操作不读写它。当前没有全机策略变更入口，未来需单独授权、预览全机影响并保存恢复证据。

Samba 用户列表、启用/禁用和密码更新路由只在 Linux 进程映射。Windows Server 不映射这些路由，也不显示相关 UI；Windows 只将既有 local/domain SID 用于 share ACL，绝不读取、设置或保存 Windows 帐户密码。

每一个 SMB 写事务最多等待 30 秒，持有 SMB 单协议锁，并保留操作与审计记录 90 天。审计只保存 actor、JWT `jti` 的不可逆引用、操作 ID、受控资源 ID/路径哈希、结果、problem code、时间和 Helper 协议版本；绝不保存密码、原始配置、完整路径或 SID/display name。

实现中的 `smb_audit_entries` 是 HostGlobal 表；Endpoint 在 install、生命周期、share CRUD 和 Samba credential 操作完成后写入该表。密码请求仅被映射到一次 Helper 调用，审计资源为 username 哈希而非密码或 principal。

提交到本地 Helper 的已签名 SMB mutation 不继承 HTTP request 的取消 token；它只受 Helper transport 的固定超时约束。这避免浏览器/Client 取消或连接中断时把正在写入、验证或回滚的事务显示为已取消。

## 威胁处理

输入校验拒绝控制字符、换行、`[global]`、`include`、`=`、路径分隔符、option 前缀和默认 Windows share。Helper 再次校验所有固定枚举、用户名、share、路径和 SID，且没有 command、shell、PowerShell、任意服务/包/路径/SID 或通用配置写入字段。

Linux 已撤销私有共享列表创建指令。读取旧配置不会触发写入。Linux 系统版接入外部静态共享的非空备注替换、单独授权的只读切换和[独立授权的定义移除](RelaxKonOS.FileServices.Smb.Administrator.md#单独授权移除-samba-共享定义)。私有 Helper 查询必须显式指定 RemoveDefinition，移除与属性修改互斥。移除限定到一个获授权的目标，允许主配置从显式全局段直接引入多个独立文件。配置图修订包含所有共享和源文件身份，只有目标文件进入交换。Helper 按段移除，保留其他段字节并核对重新展开的参数和归属。Core 回读要求目标消失，保留的共享与评审时逐项一致且全部绑定写后修订。移除后即使列表为空，也要用新一次原生读取的 smbLinuxRevision 核对落盘文件、服务和配置图修订。审计动作为 share-remove-definition。Helper 与 Server 需同步升级。仅当 samba.disk 读取成功且唯一缺口为 effective_access_unverified 时允许在部分列表上评审。Helper 重新生成和验证候选，核对来源图，使用 renameat2 的 RENAME_EXCHANGE 交换并验证新旧文件，无法证明旧文件匹配时保留现场。Core 独立核对实际写后修订、目录、备注和磁盘标志。其他字段不开放。移除后仍保留配置文件，不能从列表为空推断所有连接已断开。Windows 每次写前读取实际对象与完整描述符摘要。旧的简化指纹、待核对记录或外部改动会阻止覆盖。写后回执须与独立读取一致，删除后不按名称重建。两者均将端口冲突、TOCTOU、Helper/pipe 认证失败、JWT jti/target/capability/TTL 不匹配和回滚失败映射为稳定 problem code。

## 受控集成测试

CI 的无 root/Linux Samba、无 LocalSystem/Windows Server 环境不执行真实安装、TCP 445、`testparm`、Samba password backend、Windows SMB API/ACL 回滚或第三方 SMB 客户端传输测试。Ubuntu 隔离 systemd 下的实测范围见[无状态验收](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#samba-外部共享备注)。Windows 11 隔离虚拟机的[外部备注](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-外部共享备注)和[权限切换](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-共享创建与权限切换)实测使用一次性 Helper。Windows Server 及服务管道仍待验。自动化单元测试覆盖契约、授权、验证、锁、Helper allowlist 与 fake transport 的失败路径。

`Tests/Server/RelaxKonOS.Server.Tests/FileServiceChecks.cs` 不要求 Samba、root、LocalSystem 或 TCP 445，验证 SMB-only provider resolver、未注册 provider 的 fail-closed 状态、连接信息以及 Manager→Provider 生命周期派发。
可单独执行它和 SMB 契约验证：`dotnet run --project Tests/Server/RelaxKonOS.Server.Tests/RelaxKonOS.Server.Tests.csproj -c Debug --no-build --no-restore /p:UsePrebuiltServerAssembly=true -- --file-services-only`。

当前开发容器还禁止 Kestrel 绑定测试回环 socket，因此现有 `RelaxKonOS.Server.Tests` 的 HTTP settings smoke test 会在 socket bind 阶段失败；这不是 SMB 服务或协议测试结果。上面的 File Services 专用测试可正常编译和执行。

该容器的 .NET SDK 10.0.400 还缺少 `Microsoft.NET.SDK.WorkloadAutoImportPropsLocator` / `Microsoft.NET.SDK.WorkloadManifestTargetsLocator` 的 SDK 目录；这会使 Avalonia Client 的 MSBuild 以零诊断失败，需在完整桌面 SDK 环境重新构建 Client。

## 集合读取失败边界

SMB 共享和 Samba 用户读取必须区分成功空集合与 Helper 失败/缺失输出/损坏 base64 或 JSON。后者返回稳定 problemCode 的 HTTP 503，不作为空集合；Linux 共享变更依赖读取现有受管配置，读取失败即停止，不能生成覆盖配置。自动化证据见 `SmbReadChecks` 和 `--file-services-only`。Android 当前流程由 [Android SMB 文件服务](../../../Client/RelaxKonOS.Client.Android/docs/features/Smb.md) 维护。
