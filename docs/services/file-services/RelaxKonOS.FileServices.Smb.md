# RelaxKonOS SMB 文件服务

桌面端通过工作区请求边界复核原登录、设备、工作区及服务地址。未决操作列表、操作回执和所有管理动作要求控制权。认证刷新后不重发 POST 或 PUT。提权和设置密码请求禁止诊断正文采集。核对提交结果时，先查询原操作或重新观察共享。见[桌面与 Windows Helper 验收](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#native-collection-1131)。

> Linux Samba 与 Windows Server SMB 的控制面代码及自动化检查已有实现；隔离 VM 的真实共享访问、授权和恢复仍需验收。本文定义当前 SMB 范围；其他协议的长期设计见 [File Services 规格](RelaxKonOS.FileServices.Specification.md)。
>
> 操作流程见 [SMB 运维](RelaxKonOS.FileServices.Smb.Operations.md)，宿主管理员与共享根规则见 [SMB 管理员指南](RelaxKonOS.FileServices.Smb.Administrator.md)。

## 1. 应用范围与边界

共享列表在管理能力查询完成后再次核对请求身份与活动会话，再签发共享引用。创建、字段与权限评审、派发和回执查询统一经 `CaptureManagementAsync` 核对读写策略、观察范围与活动会话。等待授权期间更换请求身份会拒绝本次访问。已接收任务的独立收尾与结果披露分开处理。[验收记录](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-authorization)

打开文件服务时若尚未登录或连接已失效，连接服务器后可在提示窗口选择“重新打开”，由宿主按当前会话启动文件服务。SSH 会话不提供 SMB 管理入口，提示窗口只提供关闭。按 Esc 关闭提示不会重新启动应用。

`relaxkonos.file-services` 通过官方桌面包安装，Developer 配置提供交互式安装入口。该应用发现、配置和管理**由 Samba 或 Windows SMB Server 实际提供**的宿主机 SMB 服务，并呈现状态、共享、账户能力和连接信息。归档要求服务器公布 `server.file-services` 宿主能力。

数据面必须始终保持在 RelaxKonOS 之外：

```text
Windows Explorer / macOS Finder / smbclient / NAS
                    │ SMB
          ┌─────────┴─────────┐
          ▼                   ▼
    Samba (smbd)    Windows SMB Server (LanmanServer)
          │                   │
          └─────────┬─────────┘
                    ▼
              Host file system

RelaxKonOS Client → Server → PrivilegedHelper  # 仅管理和状态控制
```

因此 V1 必须具备：

- Samba 或 Windows SMB Server 的可用性、版本、服务状态、管理状态和健康状态的真实检测。
- 受支持 Linux 发行版上的受控 Samba 安装；安装源、包名和包管理器在 Server 平台适配层固定，Client 不传递包名或命令。Windows Server 使用固定的 File Server role（`FS-FileServer`）和 `LanmanServer`；安装仅由受限 Helper 调用 Windows Server Manager WMI 部署 API 完成，不接受 feature 名、源、参数或命令文本。
- 服务启动、停止、重启；Linux 额外支持安全 reload。所有写操作使用已存在的受限 Helper transport。
- 只管理 RelaxKonOS 拥有的 Samba 配置片段和共享；读到的系统实际配置是状态数据来源。
- 创建、修改、禁用和按平台能力移除 RelaxKonOS 托管 SMB 共享；支持只读、禁用、描述、guest 开关以及用户/组的 Read 或 ReadWrite 访问规则。
- Linux：列出、启用/禁用已存在的宿主本地账户的 Samba 凭据，并只允许设置或更改 Samba 密码，绝不读取或回显密码。Windows：使用现有 Windows local/domain account 或 group 的 SID 作为 share ACL principal，不管理 Windows 帐户或密码。
- Linux 使用 `testparm` 验证、原子配置应用、配置备份、reload 后端口/服务健康检查，以及失败回滚；Windows 使用受限系统 API 的 preflight、受管资源快照、apply、服务/端口健康检查和失败回滚。
- 明确显示 SMB 连接示例（如 `\\host\share` 与 `smb://host/share`），但不启动客户端、不代理或上传文件。
- 管理审计、稳定 problem code、每协议串行化和测试替身；所有管理操作经 Server 授权与短期主机管理员能力授权。

V1 不包括：

- SMB、NetBIOS、NTLM、Kerberos 或任何文件传输协议/客户端实现；Server 不承接字节流、断点续传、锁或传输进度。
- SFTP、FTP、FTPS、WebDAV、NFS，或任何这些协议的 DTO、Provider、Endpoint、App 页面和 AppPermission。
- 任意宿主账户的创建、删除、组成员关系、Unix ACL/chown/chmod 管理。SMB 账户只关联**已经存在的本地宿主账户**；未来若要管理宿主账户，必须另行审查身份、密码和权限模型。
- 自动添加、防火墙规则修改或端口转发。File Services 只能诊断 TCP 445 和给出防火墙应用的受控入口；Firewall 仍是独立子系统。
- 管理管理员手写的 Samba share 或任意 `smb.conf` 字段；不接管现有未标记配置，也不覆盖完整 `smb.conf`。
- 让 RelaxKonOS 帐户自动成为 Samba/Unix/Windows 帐户，保存普通密码配置，或通过 Helper 运行 shell、`systemctl`、`smbpasswd`、`testparm`、PowerShell 或 Windows command 的任意文本命令。

## 2. 产品与安全决定

| 决定 | V1 行为 |
| --- | --- |
| 平台 | Linux：Debian/Ubuntu 系 + systemd + Samba 4。Windows：Windows Server 2019+、`LanmanServer` 与 Windows `SmbShare` 管理能力。其他平台/发行版返回明确“不受支持”，不猜测其 service/package 命令。 |
| 服务后端 | Linux 为 `smbd`；Windows 为 `LanmanServer`。`nmbd`/WS-Discovery、域控制器/AD 管理、打印服务和 cluster/Scale-Out File Server 不在范围。 |
| 安装 | Linux 仅由平台适配器选择固定受信任包与固定包管理器，Helper 接受 `SmbPackageInstall`，不接受包名、版本、仓库、参数或 shell 文本。Windows Server 的同一封闭操作仅安装固定 `FS-FileServer` role；不支持客户端 Windows，也不接受 role/feature 名、源、参数或 shell 文本。 |
| 管理模式 | 两平台按原生清单展示共享，权限和归属分别判断。Linux 允许条件修改外部共享备注和经单独授权的只读标志，私有配置不再提供独立读写入口。Windows 创建须经条件提交，历史台账不能授权覆盖外部共享。 |
| 配置数据来源 | Linux 为已解析、已验证的 Samba 实际配置；Windows 为 SMB 系统 API 返回的实际 service、share、share ACL 与 server configuration。数据库只保存 ownership、审计和操作记录，不能成为 shares 的第二个 Desired State。 |
| 身份 | Linux 的 Samba user 关联现有本地系统账户；Windows share ACL 使用现有 local/domain account 或 group SID。它们都不是 RelaxKonOS 登录账户；本轮不管理任何宿主账户或密码，Linux 的 Samba password backend 设置是唯一例外。 |
| 默认安全策略 | 建议禁用 SMB1，最低协议 SMB2，Windows 仅检测全机策略，guest 默认关闭，匿名写入禁止；SMB3 encryption 只在后端与 Windows Server 版本明确支持时声明/配置，不能伪造“已加密”。 |
| 防火墙 | 只读诊断或跳转到现有 Firewall 应用；不由 Samba Provider 写 UFW/nftables/iptables。 |
| 特权模型 | Server 保持最小权限。Linux 的写配置、安装、服务控制和 Samba password backend 经 root-owned Helper；Windows 的 share/ACL/service 操作和全机安全状态读取经现有 LocalSystem named-pipe Helper。HTTP Endpoint、ViewModel 和 Manager 均不得启动特权进程或 PowerShell。 |

所有新线协议与本地 Helper contract 均直接采用本文定义的当前接口。项目尚未正式发布，不保留旧路由、旧 DTO 字段、兼容别名、双格式解析或 legacy Provider adapter；同一提交必须更新全部仓内调用方、测试、示例和文档。

Windows 适配器的能力依据 Windows Server 的 SMB Share / SMB Server 管理面：系统能够读取/创建 share、授予 share access，并只读核对 SMB server 安全策略；实现必须通过受限的编译绑定 API，而非把这些管理命令当作可拼接的 PowerShell 文本。

[Microsoft 的 SMB Share 文档](https://learn.microsoft.com/en-us/powershell/module/smbshare/new-smbshare?view=windowsserver2025-ps)与 [SMB server security 文档](https://learn.microsoft.com/en-us/windows-server/storage/file-server/smb-security)仅用作能力与行为参考，不构成对任意 Windows 命令执行的授权。

## 3. 架构与职责

### 3.1 分层

共享清单、目录权限、主机状态和变更流程在首次授权时记录当前请求的主体对象。后续每次复核同时检查主体引用、策略与活动会话。请求中途即使换入相同登录声明的另一主体，也不能继续派发或取回结果。已派发的操作按原主体完成审计，后续请求经重新授权后可按操作号读取回执。见[验证记录](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-request-1106)。

```text
Avalonia File Services App
  → typed IFileServicesClient (Protocol DTO only)
  → /api/v1.0/file-services/smb endpoints + Server policy
  → IFileServiceManager (protocol-neutral orchestration and per-protocol lock)
  → IFileServiceProviderResolver → IFileServiceProvider
      ├─ LinuxSambaFileServiceProvider → ISambaPlatformAdapter
      └─ WindowsSmbFileServiceProvider → IWindowsSmbPlatformAdapter
  → IPrivilegedOperationTransport
  → Linux: root-owned one-shot Helper → Samba/systemd/package manager
  → Windows: LocalSystem named-pipe Helper → SMB API/LanmanServer
```

`IFileServiceManager` 负责选择 Provider、授权后的工作流顺序、同协议互斥、操作结果和审计协调；它不得引用 Samba 可执行文件、Samba 配置段名、Windows registry/CIM 类型或平台命令。两个 Provider 都将中性的 SMB 模型映射为各自后端语义，但不得把 `ProcessStartInfo`、shell、PowerShell 或特权文件 I/O 直接散入 Provider。

只有平台适配器和 Helper 可以了解固定的 Samba/systemd/package-manager 或 Windows SMB/service/API 细节。

SMB 状态、能力、连接信息和 Linux 用户列表按当前会话、设备、账号与工作区读取。Server 在读取前和返回成功或错误结果前分别核对作用域，响应禁止缓存。服务启停、重启及 Samba 账号变更在审计预检后、等待协议锁并取得能力后分别复查管理权和提权。派发前撤权会阻止调用。已经派发的操作仍以原调用人写审计，返回前再次核对管理作用域，失权后不返回原生操作结果。

首轮仍建立窄的 Provider 边界，避免未来协议进入 Manager 的 `if (protocol == ...)` 分支；仅注册 `Smb` 协议，Resolver 在支持的平台选择 Linux Samba 或 Windows SMB Provider。SFTP/FTP 类型在各自协议设计明确前不创建。

建议落点：

```text
Shared/RelaxKonOS.Protocol/FileServices/
  FileServiceProtocol.cs                  # V1 仅 Smb
  SmbContracts.cs                         # 无 Samba-specific DTO 名称
  FileServiceApiRoutes.cs
  FileServiceProblemCodes.cs

RelaxKonOS.Server/FileServices/
  Abstractions/IFileServiceProvider.cs
  Abstractions/IFileServiceProviderResolver.cs
  Abstractions/IFileServiceManager.cs
  FileServiceManager.cs
  Smb/LinuxSambaFileServiceProvider.cs
  Smb/WindowsSmbFileServiceProvider.cs
  Smb/ISambaPlatformAdapter.cs
  Smb/LinuxSambaPlatformAdapter.cs
  Smb/IWindowsSmbPlatformAdapter.cs
  Smb/WindowsSmbPlatformAdapter.cs
  Smb/IPrivilegedSmbOperations.cs
  Smb/PrivilegedSmbOperations.cs
  Smb/SmbValidators.cs
  Smb/SmbAudit.cs
  FileServiceProviderResolver.cs

RelaxKonOS.Server/Endpoints/FileServiceEndpoints.cs
RelaxKonOS.PrivilegedHelper/Smb/             # parser, transaction and typed operation handlers
Client/RelaxKonOS.Client/Apps/FileServices/  # UI, typed client proxy and localization
```

实际目录可遵循仓库当前命名而微调，但不能把业务放进 `Program.cs`、Endpoint、ViewModel 或现有 Explorer 的 `IFileService`。Explorer 的本地文件浏览 API 与本模块的宿主 SMB 服务控制是不同职责；二者不得互相扩展为隐式依赖。

### 3.2 对外协议与中性模型

所有 Client↔Server 数据类型、路由常量和 JSON 名称放在 `Shared/RelaxKonOS.Protocol/FileServices`，Protocol 继续保持零 `PackageReference`。首轮公开模型使用 `FileServiceProtocol.Smb`、`FileServiceStatusDto`、`FileServiceCapabilitiesDto`、`FileShareDto`、`FileSharePermissionDto`、`FileServiceUserDto`、`FileServiceOperationResultDto` 和连接信息 DTO；禁止 `SambaShareDto`、`SmbConfDto`、Samba 命令输出或 Linux process error 出现在 HTTP 响应。

最小路由族固定为（`install` 和 `users/*` 由 capabilities 标记为仅 Linux Samba 可用；Windows 不显示或调用它们）：

```text
GET    /api/v1.0/file-services/smb/status
POST   /api/v1.0/file-services/smb/install
POST   /api/v1.0/file-services/smb/start
POST   /api/v1.0/file-services/smb/stop
POST   /api/v1.0/file-services/smb/restart
GET    /api/v1.0/file-services/smb/shares    # Observation<FileShareItem>
GET    /api/v1.0/file-services/smb/shares/{shareRef}/permissions    # SharePermissionDetails
POST   /api/v1.0/file-services/smb/shares/{shareRef}/permissions/preview    # SharePermissionIntent -> SharePermissionPreview
POST   /api/v1.0/file-services/smb/shares/{shareRef}/permissions/apply      # ApplySharePermissions -> ShareChangeResult
POST   /api/v1.0/file-services/smb/shares/creation-context    # ShareCreationLocation -> ShareCreationContext
POST   /api/v1.0/file-services/smb/shares/preview    # ShareChangeIntent -> ShareChangePreview
POST   /api/v1.0/file-services/smb/shares/apply      # ApplyShareChange -> ShareChangeResult
GET    /api/v1.0/file-services/smb/operations/pending?after={guid}    # Guid[], optional exclusive cursor
GET    /api/v1.0/file-services/smb/operations/{operationId}    # ShareChangeResult

GET    /api/v1.0/file-services/smb/users
POST   /api/v1.0/file-services/smb/users/{username}/enable
POST   /api/v1.0/file-services/smb/users/{username}/disable
PUT    /api/v1.0/file-services/smb/users/{username}/password
GET    /api/v1.0/file-services/smb/connection
```

读操作要求 `FileServicesRead`，变更要求 `FileServicesManage`；安装、服务生命周期、配置/共享和凭据变更还必须验证当前 JWT `jti` 的精确 `HostElevationCapability.SmbManage`、目标 `smb:managed` 的五分钟授权。扩展现有 elevation enum、Endpoint 和 session-store 测试时，应直接迁移当前契约，不增加独立密码确认或宽泛“file services admin”票据。应用权限控制客户端 SDK 调用，HTTP 端点独立执行服务器授权。

共享属性与移除预览要求 FileServicesRead 和 FileServicesManage，不触发主机提升。SDK 方法为 PreviewShareChangeAsync。请求使用当前观察返回的 shareRef 与 expectedRevision。kind 为 patch 时 patch 对象仅接受 description 和 Linux 的 readOnly，省略表示保持原值，空字符串表示清空备注。kind 为 removeDefinition 时不得附带 patch。拒绝重复键、大小写变体、路径、账号、权限和空补丁。缺失修订返回 428，旧修订或目标变化返回 409，无效引用返回 404。

桌面端在 SMB 受支持、运行或停止且 `nativeSharesSupported` 为真时独立读取共享。`shareCreationSupported` 和 `sharePermissionChangeSupported` 分别控制创建和授权变更，均须完整列表。`configurationValidationSupported` 仅表示可评审，不能证明可发布。`sharePermissionReadSupported` 控制详情，`serviceControlSupported` 控制启停。服务端在互斥区内复核直接写入能力。桌面端要求 Samba 备注和只读设置分开评审。混合草稿保留两个字段，恢复任一字段后方可重新评审。共享详情区分无法证明创建连续性和证据不完整的移除限制。已移除按 ID 删除的路由。Windows 缺少创建连续性证据，仍只允许评审。Linux 系统版以 `shareRemovalSupported` 表示平台能力，仅当本机单独授权精确的运行中外部定义时才提供移除评审入口。详见[移除授权](RelaxKonOS.FileServices.Smb.Administrator.md#单独授权移除-samba-共享定义)。

桌面端仅在运行中的 Samba 返回同一修订的可见静态外部共享、唯一覆盖缺口是有效访问权限且仅当前目标提供 removal_review_required 动作时显示「预览移除共享」。存在未提交修改时禁止移除。确认前比对共享名、目录保留、访问影响、服务重载和授权要求。刷新、切换或修改使旧评审失效。冲突后不会恢复移除意图。未确认结果只按原操作号查询。

桌面端为有修订且无漂移的外部共享以及具备创建凭据的 Windows 共享提供变更预览。只发送改动的备注及 Samba 已知的只读标记。返回差异必须与原值和草稿一致。界面显示目录保留、访问影响、重载需求及阻断原因。切换行、修改草稿、刷新或结束会话使旧预览失效。遇到 409 或 404 时，窗口单独保留原值与修改字段并自动刷新。刷新失败时保留草稿，禁止恢复。只有新列表的提供方、标识、名称、路径均一致且所需字段可读时，才允许用户对照原值、现场值、草稿后显式恢复。匹配不能证明创建连续性。恢复只复制修改字段，不复用旧评审。窗口会话结束立即清除草稿。

桌面端仅在列表完整、评审未过期、没有阻断项且服务端明确要求确认及主机提升时允许提交。确认框展示名称、路径和精确差异。确认和提升后各检查一次当前会话、权限、选择、草稿版本与评审期限。一次生成一个操作号，提交原评审及意图。生产环境尚无通过验收的发布器，因此实际预览仍阻止提交。

断连或回执缺失后，同一窗口保留操作号并暂停管理操作。用户可按原操作号查询并刷新现场，不会重放请求。操作号错配、审计缺口或原生已提交但核验未完成时保持冻结。仅配置生效和完整验证分别提示。窗口会话结束清除本地状态，新窗口可通过“查找未决操作”重新查询。

`ListPendingShareOperationsAsync` 需要读取和管理权限，读取前后重新校验会话及授权。按主机、用户、工作区、设备和应用限定范围，只返回经过解密及索引一致性检查的未决操作号。按 GUID 的 N 格式升序每页最多 32 条，首请求省略 after，后续传上一页最后一个非空操作号。分页期间记录可能变化，重新查询首页可发现落在旧游标之前的新记录。结果禁止缓存。查找由用户主动发起，不参与原生共享的观察流程。列表为空不能证明某个操作成功，选择记录后仍需查询原操作回执。

评审标识绑定短期共享引用、意图、目录证据、候选摘要、差异与阻断原因，过期时间不超过列表引用。返回字段级差异、目录保留、访问影响和重载提示。Linux 的非空备注或只读标志可以单独提交。后者还要求运行中的 smbd 和[本机授权](RelaxKonOS.FileServices.Smb.Administrator.md#只读标志授权)。评审本身不授予执行权限。

条件提交通过 ApplyShareChangeAsync 发送 operationId、reviewId 和原 intent。只有读取及管理授权均有效时才查询同号操作。相同请求返回已有回执，同号不同意图返回 409。新请求在 SMB 互斥锁内重新检查登录、提升、目标、修订、目录和候选。未放行的候选返回 409，不写入操作记录。该通道覆盖 Windows 创建、外部共享属性和具备创建凭据的 Windows 共享备注。Linux 与 Windows 分别注册 Samba 属性和 Windows 备注发布器。

<a id="unsent-reservation"></a>
Windows 归属台账只接受满足创建入口规则的共享名称。读取、预留、修改、释放及结案均执行同一校验。即使 ID、名称和规范化名称相互一致，含尾点等非法名称的回执也不能证明归属。此时保留原生清单，归属来源失败并阻止平台数据清空。外部共享的原生名称不受平台创建规则过滤。见[台账与原生清单验收](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-1052)。

Windows 创建、托管备注和权限修改在操作日志预留前固定审计主体。派发后请求身份变化，核验和审计沿用原主体，新主体拿不到原操作结果。原主体可按原操作号查询，重放不重复派发。

Windows 创建成功结案时，受保护的操作日志保留共享名、规范路径摘要和初始快照的联合摘要，清除恢复参数。在线读取已创建记录时，在同一 SQLite 快照内按创建操作号核验日志、原操作者绑定、提交、审计和配置验证结果。缺少新凭据的历史记录、密钥不匹配或摘要替换均使归属不可用，原生观察仍可返回。修改预留及结算分别在写事务内重验。主机库第 47 版还用独立 Data Protection 用途保护共享 ID、名称、路径摘要、创建操作与初始快照、当前快照、待处理标志和操作号的联合摘要。创建预留、修改预留与结算同步写入状态凭据，撤销空预留也先验证。升级保留旧行，不为历史明文补发凭据。此机制不能发现完整旧行连同有效密文一起回放，也不能证明同名原生共享的实例连续性。

台账预留后，如果当前执行过程能确认尚未调用发布器，且最后一次授权或目录复核拒绝派发，先记录拒绝审计，再按完整预留条件撤销。创建仅删除本次操作没有创建回执的空预留，修改仅清除待处理标记并保留创建和现有快照。旧操作号仍返回拒绝。共享名碰撞、预留被替换、审计失败、发布器已经接收请求或进程中断时不得据此释放。该处理不删除原生共享，也不证明同名共享的创建连续性。[回归证据](../../platform/RelaxKonOS.StatelessApplications.Acceptance.md#smb-unsent-1015)。

Windows 备注变更统一走字段评审。权限编辑器锁定备注，Server 与 Helper 已移除全量更新，权限更新保留原生备注。托管备注评审号绑定创建操作、初始摘要和当前快照。执行前先条件标记台账，再复核权限、目录与操作范围。只有独立回读符合预期、发布器验证通过且原生结果已审计时才条件完成台账。最终记录另行审计。托管成功回执要求 ledgerState 为 recorded，外部成功回执要求 notRequired。原生提交后任何核验、台账或审计缺口都不能报告完整成功。

桌面权限编辑器仅对完整观测、归属已确认且允许编辑的 Windows 共享开放。打开时读取目录与共享 ACL 证据，绑定当前短期引用和双修订。仅允许编辑 SID 与授权，名称、路径、备注、访客、启用和全局只读字段不可在这里更改。保存时只发送发生变化的 SID，确认框显示主体、原授权和新授权。收到拒绝、修订不符或草稿变化时不提交。发生断连后按首次操作号核实，不重新发送。Server 和桌面 SDK 均已删除按 ID 全量更新。

通过评审后先保留目标及操作号，再派发。客户端断开后继续记录原生结果、重新观察、核对目录和审计。原生提交与访问验证、审计完成分别记录，丢失响应不重放。外部共享属性变更不建立所有权记录。SDK 调用方遇到不确定结果应查询原操作号。

HostGlobal v24 新增 smb_share_operations。记录仅用于条件变更的去重、核对与恢复，普通观察不查询该表。操作号全局唯一，未决操作在同主机、提供者和规范共享名下互斥。记录使用主机 Data Protection 密钥保护，阶段推进按代次条件更新，结束后移除恢复原值。无法访问 SQLite 或密钥时不能依赖内存替代持久记录。

SMB 变更要求已有持久审计库。同步变更和条件提交在派发前检查现有 SQLite 审计表，禁用连接池，不创建缺失文件，不回退内存队列。库无法打开、表缺失或使用 memory 时返回 HTTP 503 和 `file-services.smb.audit_unavailable`，本次未派发。检查不会为后续写入提供成功保证。审计插入与 90 天保留清理使用同一事务。

同步操作执行后审计失败返回 HTTP 503 和 `file-services.smb.audit_incomplete`，同时保留 operationId、operationSucceeded 和 operationProblemCode。此时不得自动重发。条件提交的记录失败继续通过 ShareChangeResult 的阶段、原生提交、台账和审计状态表示。普通观察和预览不查询审计表。

GetShareOperationAsync 同时要求 FileServicesRead 和 FileServicesManage，核对主机、主体、工作区、设备和应用。当前实例处理中返回 202 和查询地址。未知结果单独返回，NativeCommitted 允许为空。无对应记录或其他主体返回 404，存储不可用返回 503。响应不含恢复原值、目标名称或评审内容。现有直接写入不生成新式回执，未查到记录不能据此判断是否已经写入。

查询其他服务实例遗留的未决记录时只读观察现场，返回 200 及 RecoveryObservation，区分原修订、预期修订、其他修订、未找到和证据不足。只在来源完整时判断缺失。未派发或已确认提交但未收尾的记录报告待核对，派发后失去回执的记录报告未知。修订相同不能证明操作归属。查询不会恢复写入、自动补偿或解锁目标。

密码更新请求只在 Linux Samba capability 启用时存在；它在 TLS 请求体中短暂存在，映射为 Helper 的一次性强类型请求后立即丢弃。Windows 不提供密码相关 Endpoint 或 UI。密码不得进入日志、审计、异常 detail、DTO、持久化实体、operation replay payload 或 UI state。

所有 API 返回小写点分的稳定 problem code，例如 `file-services.smb.not_installed`、`file-services.smb.port_in_use`、`file-services.smb.configuration_invalid`、`file-services.smb.configuration_unmanaged`、`file-services.smb.share_conflict`、`file-services.smb.system_account_not_found`、`file-services.smb.windows_api_unavailable` 和 `file-services.platform_unsupported`。

### 3.3 Helper contract 与最小权限

在既有 `PrivilegedOperationKind` / `PrivilegedOperationRequest` 中增加封闭的 SMB 操作及结构化字段，而非复用通用 `FileWrite` 或 `NativeServiceAction`：

```text
SmbDetect
SmbPackageInstall                           # Linux Samba or the fixed Windows Server FS-FileServer role
SmbServiceAction(action = Start | Stop | Restart | Reload)
SmbObserveLinuxShares                       # Linux only, fixed service, no caller-supplied path
SmbPreviewLinuxPatch(targetId, expectedRevision, description?, readOnly?) # Linux only, no live configuration writes
SmbPublishLinuxPatch(operationId, smbPublication) # one field and reviewed evidence
SmbObserveWindowsShares                     # Windows only, SmbWindowsInventory(Complete, Items)
SmbPreviewWindowsRemark(name, expectedRevision, description) # Windows only, read-only
SmbApplyWindowsRemark(query, evidence, operationId) # Windows only, 1004 setter with bound receipt
SmbPreviewWindowsPermissions(name, expectedRevision, changes) # Windows only, before/after fingerprints and policy proof
SmbApplyWindowsPermissions(query, evidence, operationId) # Windows only, operation- and proof-bound receipt
SmbPreviewWindowsCreation(managedShare, operationId) # Windows only, candidate fingerprint and policy proof
SmbCreateWindowsShare(managedShare, evidence, operationId) # Windows only, exclusive NetShareAdd
# Windows removal is unavailable without proof of creation continuity.

SmbSetUserEnabled(username, enabled)        # Linux Samba only
SmbSetUserPassword(username, password)      # Linux Samba only; input never enters results/audit
```

该列表表达形状，不要求按名字保留现有 flat request；实现应把 SMB 请求建模为明确的 typed payload，Helper 再次校验协议版本、operation ID、用户名/SID、share 名、路径、principal、访问级别、允许的固定系统资源和操作前置条件。

Windows Helper 只能调用经编译绑定的 Windows SMB/Service/ACL API（或等价的受限系统 API），不能接受或拼接 PowerShell 文本。两平台都不得接受 `executable`、arguments、command、shell、working directory、environment、任意 package/service id、任意 config path 或未受限的 base64 配置文本。

Linux Helper 固定拥有的资源仅包括受支持发行版中的 Samba 包、`smbd` 单元、主配置文件的唯一 RelaxKonOS include marker、`/etc/samba/relaxkonos.conf`（或最终冻结的等价 root-owned 路径）、该文件的备份/临时文件和 Samba password backend。

Windows LocalSystem Helper 固定拥有的资源仅包括 `LanmanServer`、Windows SMB Server configuration、由 ownership ledger 标识的 Windows shares 及其 share ACL；不得修改 NTFS ACL、Windows 帐户、组、任意注册表项或非托管 share。

Server 服务账户、Client、普通文件 Explorer 与任何用户输入都不能扩大这些资源范围。

### 3.4 配置所有权、验证与恢复

Linux 的共享变更绑定单个目标和原生配置图修订。移除授权绑定指定名称、目录、账号、整个配置文件及运行实例。其他共享的改动也会使授权失效。入口可从独立的 global 段直接引入多个外部文件，每个文件允许多个独立静态段。Helper 仅移除目标文件内的目标段头和参数，不创建或移动全局锚点。Server 与 Helper 须同步更新。

专属文件变更必须与已核实的 smbd.service 入口一致。现有配置与候选分别按主文件和专属文件建图，要求只存在一个从 global 到专属文件的静态引用，拒绝动态来源、跨来源混合段及重名段。验证副本按 include 参数字节区间替换目标，保持其余字节，交给 testparm 校验。切换前、重载前后和补偿时都复核服务入口、进程身份与配置文件。服务身份发生变化时不向新实例重载，不用旧配置覆盖现场。

服务明确停止且入口可以核实时，变更和补偿均只验证配置文件，不启动服务、不重载、不声明运行验证成功。服务运行时才重载并验证健康及实例一致性。Helper 成功回执 `SmbLinuxWriteReceipt` 必须携带匹配的操作号与 configurationOnly。同步 HTTP 回执 `FileServiceOperationResultDto` 必须返回布尔字段 configurationOnly，值为 true 表示只确认磁盘配置。此字段为 false 也不能证明远端用户的有效访问权。Helper、Server 与客户端需要配套更新。

Server 严格解码 Windows 观察结果。描述符摘要和目录标识即使不可读也要显式返回 null。缺失必需字段、未知字段、空权限项、与权限投影矛盾的标志或 Helper 自报托管归属均导致读取失败。托管归属由 Server 独立核对。

Windows 使用独立的 `SmbObserveWindowsShares` 读取本机 NetShareEnum 502 分页。只返回普通磁盘共享，排除隐藏名称与特殊类型。普通项无名称或路径时跳过该项并标记结果不完整。每页前后核对共享配置与安全描述符注册表时间。检测到变化时不纳入该页。首次就读不到时间时只保留首个成功页供查看。以上情形以及失败页、重复游标、重复名称或超过预算均标记 Complete=false。完整性仅描述这次普通列表枚举，不能用于证明卸载安全。业务列表保留部分结果。覆盖不足时桌面关闭共享变更入口。

Windows 外部备注预览通过 [NetShareGetInfo](https://learn.microsoft.com/en-us/windows/win32/api/lmshare/nf-lmshare-netsharegetinfo) 复核 502 原始描述符和 1005 标志，排除 DFS、隐藏共享及不可逆的空备注。评审绑定目标修订、预期修订、标志及服务器安全策略摘要。Helper 只返回预期修订和证明摘要。任一证据变化均需重新预览。

Windows 备注事务只向 [NetShareSetInfo 1004](https://learn.microsoft.com/en-us/windows/win32/api/lmshare/nf-lmshare-netsharesetinfo) 传递备注。健康检查失败时仅在现场仍精确匹配预期结果时恢复旧备注，随后再次核对。写入已确认但回读失败或出现第三方变更时保留待核对状态。Helper 接收单独的 SmbWindowsRemarkWrite，按操作号、预期写后修订和策略证明核对回执。Core 在派发前复查普通用户的目录证据，之后独立核对修订和目录。该 API 没有原子条件写入保证。Windows 11 隔离实测覆盖外部共享与一次性 Helper，Windows Server、服务管道与托管共享仍需分别验证。

`ObserveSharesAsync` 通过 SDK 和 HTTP 返回 `Observation<FileShareItem>`，不接受旧数组。每项包含 `ObservedResource<FileShareDto>`、归属证据及共享权限可读性。Windows 将原生枚举与台账分列，区分未登记、待核对、已记录和未知。台账失败不隐藏原生行，孤立记录不补造共享。只读主体的管理动作由端点拒绝。当前修订不证明物理目录和同名共享的身份连续性。

Windows 归属台账及 SMB 条件操作记录仅打开已存在的 HostGlobal SQLite 文件。查询使用只读连接，变更使用读写连接，两者均禁用连接池，初始化由 HostGlobal 迁移负责。库缺失、不可访问或使用 memory 提供程序时，Windows 归属来源报告不可用，原生枚举成功的共享仍可查看，归属为未知。此时不能授权依赖台账的创建、更新或删除。更换数据库后不会从旧连接继承任何共享归属或操作回执。

列表和权限详情经 FileServicesRead 校验，在读取前后核对主机、主体、工作区、设备和活动登录会话。ResourceKey 是五分钟有效的只读 shareRef，绑定当前作用域、观察代次、共享身份字段、修订和归属状态。服务端仅保存进程内签名密钥，重启后旧引用失效。无效或过期引用返回 404，重新观察后目标不匹配返回 409，来源不可用返回 503。引用不授权写入。

SDK 的 GetSharePermissionsAsync 仅接收 shareRef。Windows 详情区分无 DACL、空 DACL、存在 DACL、拒绝和继承标记。Linux 共享规则仅返回可核实的配置标志。不会根据共享规则推断账号对目录的实际访问。

目录读取另外检查 files.read、登录会话与有效系统身份。仅使用用户执行协议 1.18 的 FileDirectorySecurity，路径取自重新观察的目标，禁止提权重试。Windows 仅接受本地固定盘目录，在模拟用户身份下逐级打开并拒绝重解析点，返回 DirectoryAcl。Linux 在降权后逐层 openat，拒绝符号链接，返回 UnixDirectory 的模式位、访问 ACL 与默认 ACL 存在标记。原始描述符、扩展属性和目录身份不进入 HTTP 响应。

先读目录，再重新核对共享和目录。身份或摘要变化返回冲突。没有目录证据时标记未知，完整权限修订为空。仅在来源完整且共享与目录证据均可核实时生成 PermissionRevision。此修订不能授权写入。

Linux 系统模式通过独立的 `SmbObserveLinuxShares` 只读观察。Helper 核对 systemd 合并后的 smbd.service 命令、运行时主进程可执行路径与参数。仅接受直接执行 /usr/sbin/smbd 的已知参数组合。默认入口须由编译信息确认。停止时只接受无需环境变量展开的固定入口。前后复核服务状态及来源文件。

只读取 /etc/samba/ 下的绝对 .conf 路径。逐层 openat 禁止跟随链接，核对 root 属主、写权限、普通文件和链接数，使用设备号、inode、变更时间和字节摘要复核。相对 include、动态来源、重复定义与参数歧义不能证明完整。普通列表排除隐藏、特殊和路径未知的定义，不输出任意指令或原始账号规则。未被引用的专属文件不进入列表。

Linux 属性预览由受限 Helper 在内存中生成。目标是系统观察得到的磁盘标识，修订同时包含入口、服务实例和配置图。仅支持唯一且显式的备注及只读字段。候选需重新解析并复核其他字段，返回变更前后摘要、重载提示或阻断原因。可执行的候选需要在隔离副本上通过 testparm。预览不写现场配置，不重载。只读变更的评审摘要还绑定授权文件身份与内容，Helper 在提交及交换前复查。

当前结果仅描述磁盘配置。DiskFlags 的可空值表示静态只读、可用及访客配置，未知值由桌面三态显示，不证明实际访问权。目录 ACL、动态覆盖和身份连续性仍未核验，返回 Partial，不授予管理权。入口或文件身份无法核实则返回 Unavailable。

静态图无缺口时，根据段头和段内参数来自的实际文件判定来源。只出现在普通文件中的段为 noRecord，允许请求属性预览。只出现在已从入口读取的 /etc/samba/relaxkonos.conf 中的段为 dedicatedFile。跨两类文件或有图缺口时为 unknown。文件类别参与图修订，文件位置不构成创建凭据，专属及未知来源均不能走外部属性补丁。目录证据缺失时禁止提交。部分列表仅允许有效访问未核实这一处缺口，且只适用于已通过单字段校验的磁盘补丁或获单独授权的定义移除。 桌面选中共享后分别显示配置来源、归属证据、现场变化及权限缺口，不以 Managed=false 推断外部定义。

外部属性预览要求实际入口路径与来源图一致，仅接受允许范围内的绝对路径和无重复物理身份的文件。按捕获的文件字节重新展开整棵候选树，检查段顺序、引用上下文、参数位置与目标值。隔离验证副本仅按字节范围重定向实际 include，重新解析后核对完整结构和所有非 include 参数。验证副本与待发布原文分离。预览只在内存生成副本，不启动工具或写入磁盘。

外部属性事务在校验前、校验后及替换时核对整图和服务身份。写后以暂存文件的物理身份和回读修订重新绑定目标，其他文件仍须与评审时一致。切换后脱离客户端取消令牌，正式入口或重载检查失败时先验证原配置候选，再核对本次写后状态才允许补偿，补偿后仍需重新验证。无法归属的变化进入待核对，不按路径覆盖。该流程已接入隔离测试，不授予生产发布权限。

Linux 文件适配器从已核验服务入口重新生成候选，要求目标、旧修订、前后摘要及重载要求与原评审相符。仅允许 /etc/samba 下现有普通配置文件，逐跳无跟随打开，核对设备、inode、变更时间及字节。专属文件不能经外部路径替换。当前仅支持 root:root、单链接、无扩展属性且无特殊模式或组及其他用户写权限的目标。临时文件与目标同目录，确认权限、设备、字节和当前身份后替换，同步目录，并按暂存 inode 再次核实现场。无法保留扩展 ACL 或安全标签的文件拒绝变更。该内部适配器没有对外派发入口，仍需隔离 Linux 环境验证竞态、元数据、重载与访问。

执行阶段的 SambaTestparm 使用固定 /usr/bin/testparm，核对程序及父目录的所有者、类型和写权限。候选验证在 /tmp 下独占创建随机 0700 目录，按顺序写入 0600 文件，运行隔离主入口，丢弃工具输出，超时结束进程。验证后逐个回读字节，并在退出时清理本次文件。正式发布和回滚均重新校验真实入口，服务健康检查使用核实过的服务配置路径。专属共享变更已接入该校验，外部属性发布仍未开放。

在具备可信 testparm 的隔离 Linux 环境运行 `dotnet run --project Tests/Server/RelaxKonOS.Server.Tests -- --smb-testparm-only`。该用例以内存入口生成隔离文件，要求有效配置通过、子文件非法安全模式被拒绝，不启动服务或修改现有配置。

子 include 拒绝访问、无法解码、缺失、动态展开、循环或超限时保留已核实的静态段，报告覆盖缺口。未展开的内容可能改变段上下文，后续参数在遇到显式段头前不归入原共享。存在缺口时禁止生成写入候选。主入口本身不可读、已读取文件复核失败或读取期间发生变化时不返回可信列表。

Helper 对原始安全描述符做 SHA-256 摘要，区分不可读、无 DACL、空 DACL 和非空 DACL，并单列拒绝与继承标记。允许项投影不能证明有效访问。HostGlobal 的共享指纹覆盖名称、路径、备注、描述符摘要、权限状态、连接上限和原生权限字段。瞬时连接数不参与比较。旧摘要不自动重新登记。指纹不能证明同名重建后的身份连续。Server 与 Helper 须同步升级。

Windows Helper 的原生清单行要求显式返回 `DirectoryIdentity`。它是逐级打开本地目录，拒绝重解析点后，由卷序号、文件编号和创建时间生成的摘要。无法打开时字段为 null，Server 保留共享和可读 ACL，标记 `directory_identity_unavailable`，不签发该共享的修订。该内部字段不发给客户端。目录 ACL 仍由请求用户身份单独读取。

创建、原生观察、备注与权限的前后修订都包含该目录摘要。Helper 在写入和补偿期间保持目录与各级父目录的句柄，持有句柄后重新核对共享指纹。同路径替换目录将使旧评审失效，并使原创建收据对应的共享显示偏移。旧指纹不回填，也不按名称重新领用。Server 与 Helper 须同步升级。同一目录上的共享被删除后按原定义重建仍无法区分，因此不开放删除。

Windows Helper 在评审创建、备注和权限时读取固定注册表项 `HKLM\SYSTEM\CurrentControlSet\Services\LanmanServer\Shares` 与可选子项 `Security` 的最后写入时间。它们参与评审证明，不写入资源指纹或归属台账。取证前后、提交复核和原生写入前均检查，无法读取必要证据或发现变化就停止。备注和权限在写后持续不健康时，补偿还要求两次写后观测的时间一致，并在恢复前复核。时间戳覆盖整组共享，其他共享变更也可能使评审失效。时间相等不能排除同名重建，最后一次检查与系统写入之间也没有原子保证。重新评审可能接受内容完全一致的新共享，不能据此授权删除。

Helper 回传必填的 `PermissionProjectionLossless`。仅对包含 1 至 128 个不重复 SID、无访客、拒绝或继承项的非空 DACL，尝试按客户端可见顺序重建描述符。整个二进制结果须与现场逐字节一致，包括所有者、组、控制位、掩码与 ACE 顺序。不能无损还原时仍展示可读信息，权限编辑返回 `permissions_not_representable`。Server 在登记写入前检查，Helper 重新取证后再检查。该证据只判断当前授权能否表示，不证明所有权、实际访问、目录授权或写入审批。主体差异意图须绑定权限修订。

独立权限评审要求读和管理授权、有效短期引用、完整观察、可无损表达的自有 Windows 共享及匹配的创建收据。请求中的 `expectedRevision` 来自共享，`permissionRevision` 来自权限详情。每项 `changes` 必须显式给出 `sid`、`before`、`after`。授权值限于 `read`、`readWrite` 或表示不存在的 null。缺修订返回 428，重复字段、目录 ACL、口令或重复主体返回 400。Helper 只读单项并计算候选指纹。服务端复核会话、授权、目录、共享及收据，变更返回 409。评审签名绑定原意图、作用域引用、归属、候选证据和执行决定。当前 `permission_publication_unverified` 表示尚未开放独立提交，按 ID 替换共享的 PUT 已撤销。

独立权限提交使用 `operationId`、`reviewId` 与原始 `intent`。提交路径在共享互斥区内核验授权、提权、评审与审计可用性，操作日志按共享目标排他，权限摘要覆盖操作种类、引用、评审号和主体差异。相同请求只返回已有回执，同号异意图返回 409。写后检查完整授权列表、备注、目录证据、候选指纹及原归属记录。核验失败保留待核对标记，禁止把原生提交判为已验证。Windows 生产注册启用权限发布器。仅有可核实创建回执、原生共享与目录复核通过、描述符可无损表达时允许提交。成功回执使用 configurationOnly，有效网络访问仍需单独验证。

权限变更的加密恢复记录仅保留涉及的 SID 和原权限（null 表示原先无授权）、目标与前后指纹，不保存无关授权、共享备注或原始描述符。待核对记录跨进程保留，完成时清除恢复内容。HTTP 操作回执不含主体明细。

Windows Helper 在评审和执行准备时核对共享标志、服务状态、全局安全策略摘要及 SID 解析，拒绝 DFS 或无法解析的主体。候选摘要和以上策略证据参与评审。只接受授权差异。Helper 使用派发前刚核对的原生行构建 [NetShareSetInfo](https://learn.microsoft.com/en-us/windows/win32/api/lmshare/nf-lmshare-netsharesetinfo) 502 调用，保留名称、类型、备注、目录和使用限制。客户端无法指定这些字段。隔离 Windows 11 实测发现 1501 写入会清空原备注，已撤下该路径。健康检查持续失败时，仅在目标和策略仍匹配写后状态时恢复原描述符。系统接口不提供原子比较交换，写后发现漂移必须待核对。

新建和权限预览按系统 502 回读顺序生成自相对描述符，先写 DACL，再写所有者和组。摘要覆盖实际原始字节。读权限为 Read 加 Synchronize，读写为 Modify 加 Synchronize，均不授予更改权限或取得所有权。已有完全控制、自定义掩码、非预期顺序或无法完整往返的描述符不能通过此编辑器重写。

Helper 回执必须匹配操作号和评审指纹。丢失或不匹配时报告未知。已写入但现场异常时保留原生提交事实和待核对状态。补偿时按原始指纹、完整原授权、目录及待处理记录核验，审计和台账完成后返回 `compensated`，桌面端提示原配置已恢复。配置写入不证明网络用户可访问。

账本只定义“是否允许本模块修改/删除此资源”，不是 share Desired State：每次变更均先从 Windows API 读取实际对象，发现 share 被删除、改名、替换、路径或 ACL 在外部变更时，显示 drift 并要求用户重新确认或解除管理，绝不静默覆盖。系统默认管理共享（如 `ADMIN$`、`C$`、`IPC$`）和 cluster share 永远不可管理。

Linux 配置事务在持有 SMB protocol lock 时严格执行：

```text
读取并验证当前主配置/托管 include
→ 生成候选托管 include（固定序列化，不接受原始 Samba 指令）
→ 写私有临时文件（root-only）
→ testparm 验证完整候选配置
→ 保留原字节，复核主配置及 include 后替换专属文件
→ smbd reload
→ 检查 service active、TCP 445 listening、testparm
→ 成功并审计
```

切换前失败不改原文件。切换后校验、重载或健康检查失败时，Helper 只在确认主配置与本次写入的 include 未发生漂移时尝试恢复，先验证再恢复并重新加载。未知结果要求人工核对。持久恢复与外部原生共享的局部发布仍待 P2-03b 验收。

Windows 创建预览要求用户会话与 LocalSystem Helper 分别打开目标目录。用户身份读取 ACL，Helper 只核对本地固定磁盘目录的属性和遍历权限。Helper 以卷号、文件标识和创建时间计算 `DirectoryIdentity`，与 `Fingerprint`、`Proof` 一起作为必填创建证据。证明绑定目录标识、共享配置与系统策略。Server 核对用户和 Helper 的目录标识，缺少证据或不一致时以 `creation_publication_unverified` 拒绝发布。提交时 Helper 再次核对证明，从卷根到目标目录逐级拒绝重解析点，并以不含 `FILE_SHARE_DELETE` 的共享模式持有各级目录句柄直至原生调用和回读结束。句柄不能阻止 ACL 或主机策略变动，实际发布失败仍须按回执核对。

Windows 创建在 SMB 互斥区内核对原生清单和归属，独占保留名称并调用 NetShareAdd。名称已存在时返回冲突，不转为覆盖。Server 与 Helper 须同步升级。条件创建使用公共评审和提交。桌面 SDK 已移除原直接创建方法，Android 已改用条件提交，服务端已撤销直接创建入口。

桌面创建仅在支持 Windows 共享创建且原生清单完整时开放。目录超出建议范围时先提示暴露风险，随后获取创建上下文并按名称、路径、描述、初始策略和逐项授权核对预览。确认后提权，草稿、观察代次、会话或有效期变化均停止提交。回执不明时关闭编辑器并按首次操作号核对，普通刷新不会解除未决写入。

创建上下文是只读请求。请求严格限定 name 和 path，需同时具备共享读取、管理和普通用户文件读取权限。Windows 原生与归属来源均完整时，按名称排序，以带版本和长度的二进制编码计算父范围修订。名称冲突、部分覆盖或目录身份变化均不签发引用。响应包含 parentRef、expectedRevision、directoryRef、expiresAtUtc。目录引用使用进程密钥加密名称、路径与普通用户目录证据，并绑定本次父引用。五分钟到期，跨会话、重启或混用引用均失效。探测不创建目录、不保留名称、不新增归属记录。Linux 尚不签发创建上下文。

公共 `POST /shares/preview` 接受 `kind=create`、`parentRef`、`expectedRevision` 和 `creation`。创建对象要求 directoryRef、name、description、readOnly、enabled、guestAllowed、permissions。初始授权采用 principal 和 access（read 或 readWrite），不能用重复 SID、隐式访客 SID 或空策略代替。名称须与签发时一致。禁止传入 path 或 shareRef。缺少父修订返回 428，过期或不匹配的引用返回 404，清单、名称或目录变化返回 409。预览确认目录、初始属性和每个主体的访问级别。缺少执行端或有效策略证据时返回 creation_publication_unverified，禁用状态的创建也不开放。

Windows 条件创建提交时按操作号和意图摘要去重，在写入前记录父范围修订与预期原生指纹，保留名称后重新枚举并仅排除本次对应的待定归属记录。原生同名对象始终参与判重。再次检查用户目录证据、会话、提权、引用及名称保留记录后才调用独占新增。收到匹配回执并独立回读一致后，先审计原生结果，再完成归属登记并审计最终结果。成功返回 configurationOnly，不推断实际网络访问。未知回执、第三方替换或原生审计缺失时冻结该目标，不自动重试、删除或认领。

HostGlobal v25 为 Windows 所有权表增加创建操作号、首次回读摘要、待核对操作号和规范共享名。旧记录不补造凭据。Helper 只读准备候选，核对 SID 和服务状态并绑定初始授权、原生候选指纹及全局策略。写入前独占保留名称与操作号，冲突时不调用新增接口。该条记录在完成前不能证明归属。Helper 的 SmbWindowsWriteReceipt 返回操作号、原生指纹和策略证据。Server 比较操作号、路径、名称及独立回读指纹后，才允许以原操作号条件完成登记。后续更新不覆盖创建摘要。共享评审提交在审计库预检后、申请操作号前再次校验当前会话、工作区管理权和提权。预检期间失去授权时不占用操作号。创建或更新时，规范名与原名不一致的预留记录不能作为归属证据。更新在目录复查后、派发前还要重新读取待核对记录。原生回读和审计完成后，Server 在单条条件更新中比较共享标识、原名、规范名、路径摘要、写前指纹、创建操作号、首次回读摘要、待核对操作号和核对标记。新建的首次摘要必须仍为空，已有记录的首次摘要必须与写前一致。任何一项变化都不能结案。已派发的操作保留原生执行结果并转入待核对，重放不会再次写入。此检查不证明同名重建前后的共享是同一对象。派发后发生断连仍继续核对，回读失败或完成登记失败保留待核对状态。Server、Helper 和 HostGlobal 迁移须同步部署。

已有记录的更新在调用 Helper 前按原指纹条件标记待核对。更新与新建核对 Helper 返回的写后指纹与 Server 独立回读。回读不符不能刷新台账。更新健康检查失败仅在现场匹配本次写后指纹时尝试恢复原始描述符和共享属性。Windows 目前无法证明共享身份连续性。移除预览明确返回 creation_continuity_unverified，移除动作不可用，直接删除请求也不会触达 Helper。新建后健康检查失败时保留现场，不按名称自动删除。新建未取得可靠回执时不得确认归属，不释放原保留记录。

Windows API 的共享权限与 NTFS ACL 分别检查、分别显示，share ACL 允许访问不意味着文件系统访问一定成功。

共享路径必须为存在的绝对目录，位于受支持宿主的允许共享根目录内，且不得为 Linux 的 `/`、`/etc`、`/root`、`/proc`、`/sys`、`/dev` 或 Windows 的系统盘根、Windows 目录、Program Files、ProgramData、RelaxKonOS 私有配置目录及其他冻结的敏感目录。

对路径、现有父级和目标均做规范化、符号链接/reparse-point 检测及边界验证；share 名、说明、用户名和 principal 拒绝控制字符、换行、Samba section/option 注入、路径分隔符和 option 前缀。协议权限与实际文件系统权限分别检测、分别显示：Samba rule 或 Windows share ACL 允许写入不意味着 Unix ACL 或 NTFS ACL 一定允许写入。

## 4. 验证与平台边界

Linux 系统版整包可用 [隔离启动脚本](../../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--samba` 场景复验。传入 systemd-nspawn、整包、SHA-256、`--samba` 和解包后的 Samba 目录，在独立挂载命名空间中运行。客机只启用回环网络。真实 PAM 会话在普通账号下可读取状态、能力、连接信息与 Samba 用户列表。仅为测试账号授予执行指定 Helper 的 sudo 权限后，系统按请求重新判定自动授权。服务操作核对 systemd 主进程，账号启停另用 SMB3 客户端验证。移除权限后，同一会话仍可读取状态，停服返回 403。注销后旧令牌读写均返回 401。后续卸载检查继续验证外部共享与数据保留。

自动化测试至少覆盖：

- Protocol JSON、路由与 problem-code 稳定性；任何响应序列化都不包含密码、Samba-native 类型、Windows CIM/registry 类型或安全 descriptor。
- Provider resolver、Manager per-protocol lock、授权 jti/capability/target/TTL 隔离、Endpoint policy 与 elevation-required 路径。
- share、username、group/SID、描述、路径、symbolic link/reparse point、敏感目录、port 和 permission validators；特别覆盖换行、`[global]`、`include`、`=`、控制字符、option injection 和 Windows default share/SID 边界。
- Linux managed include parser/serializer、marker 冲突、external drift、`testparm` failure、atomic apply、rollback；Windows ownership ledger、share/ACL snapshot、drift、API apply/reconciliation；两平台 health 状态转换。
- Helper 对每个 SMB operation 的 allowlist、Linux 系统账户/Windows SID 检验、固定 package/service/API 资源、请求大小/超时/operation ID、secret redaction 和 fail-closed 行为。
- fake adapter/transport 的 install、service、share、Linux credential、Windows ACL/security 和审计集成测试；CI 不要求 root、LocalSystem、真实 Samba、Windows SMB 或 TCP 445。

隔离 VM 手工验证至少覆盖：Linux 的 Samba 未安装/安装、stop/start/restart、Samba password 改动、主配置人工 drift、无效 share 配置回滚；Windows 的 `LanmanServer`、share/ACL CRUD、外部 share/ACL drift、全机安全策略在共享操作前后保持一致；两平台均验证只读/读写 share、关闭 guest、Windows Explorer 或 `smbclient` 的真实访问、445 被占用、Server 非 root/LocalSystem 运行、Helper 不可用和授权过期。

不要在开发机或生产服务器首次验证 root-owned Helper 或 LocalSystem SMB mutation。

SMB V1 只有同时满足以下条件才可标记完成：

1. 功能、安全与平台验收全部满足，且 Linux/Samba 与 Windows Server SMB 支持范围清楚可操作。
2. RelaxKonOS 是 SMB 控制面而非数据面：没有协议栈、代理、传输会话或文件客户端实现。
3. 所有特权变更经封闭、版本化的 Helper contract；无 shell、任意服务/包、任意路径或 generic config-write 接口。
4. Linux 托管配置先验证后原子应用，Windows 受管 share/ACL 先 snapshot 再 apply；失败时保留或恢复最后一个已知可工作状态；管理员未托管配置/share 不被覆盖。
5. Windows SMB1 状态检测、guest/anonymous-write 安全默认值、路径边界、系统账户验证和文件系统权限提示均已落实。
6. 密码和其他秘密不出现在 API、Client 状态、日志、审计、异常或普通持久化中。
7. UI/API/审计中的状态可反映实际 Samba 或 Windows SMB 服务与配置，不把“请求已接受”伪装为“SMB 已健康”。
