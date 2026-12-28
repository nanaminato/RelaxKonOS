# RelaxKonOS SMB 管理员指南（V1）

RelaxKonOS 管理 SMB 的控制面，不转发、不代理、不检查 SMB 文件数据。客户端必须直接连接 Samba 或 Windows SMB Server，例如 `\\host\\share` 或 `smb://host/share`。

## 部署前置条件

| 平台 | 受支持宿主 | 服务账户与 Helper |
| --- | --- | --- |
| Linux | Debian 12、Ubuntu 22.04/24.04/26.04，systemd，Samba 4 | Server 以普通账户运行；root-owned one-shot Helper 通过最小 sudoers 规则运行。 |
| Windows | Windows Server 2019+，LanmanServer | Server 以普通服务账户运行；只允许该服务 SID 访问的 LocalSystem named-pipe Helper 运行系统 API。 |

Server 本身不应以 root、Administrator 或 LocalSystem 运行。Helper 不监听网络端口，不接受 shell、PowerShell、可执行文件、参数、任意 service/package/config path 或 SID 输入。

首次 Linux 安装由 Helper 从受信任默认 APT 源安装固定 `samba` 包；Windows Server 安装由 Helper 通过 Windows Server Manager WMI 部署 API 启用固定 `FS-FileServer` role。该操作不接受 role 名、源、参数或命令文本；客户端 Windows 不支持此安装。防火墙不由本模块更改：TCP 445 冲突和防火墙状态只会显示为诊断。

Windows 仅检测主机 SMB 安全策略。服务控制与共享操作不会自动禁用 SMB1、启用 SMB2 或重设空会话列表。请由主机管理员独立核对策略。Server 和 Helper 须同时升级。

创建 Windows 共享前，当前用户必须能读取目录权限，系统服务必须能打开路径各级目录，并读取和遍历目标目录。若预览显示 `creation_publication_unverified`，请核对目录路径、服务账户访问权限及 SMB 策略，然后重新选择目录并预览。产品不会自动修改目录 ACL。预览只检查创建条件，实际网络访问仍须用指定账户经 SMB 验证。

## 共享列表覆盖范围

Windows 枚举中断或台账不可用时仍展示已确认的共享。Linux 系统模式从已核实的 smbd.service 入口读取原生配置，无需专属文件。仅支持 /etc/samba/ 下可核实的绝对 .conf 路径。包装脚本、无法确认的启动参数、相对 include 或动态共享可能导致列表不完整或不可用。未知配置显示为不确定状态。

Linux 的列表仅能核对磁盘定义，不能证明账号实际访问权限。当列表唯一缺口为有效访问权限未核实时，可以单独评审未登记共享的已有备注，或按下述授权评审只读标志。其他缺口阻止该操作。部分列表不能用于新建或修改权限。移除单个外部定义另需本机专门授权，见下文。服务和账号操作独立。请勿将空白列表视为主机没有共享。Helper、服务端、SDK 和桌面应用需要同步更新。

选择共享后可点“访问权限”查看共享与目录两组证据。Windows 的无 DACL、空 DACL 和未读到 DACL 分别显示。目录权限未知时，请勿据此判断某个账号一定能访问。列表引用五分钟后或服务端重启后失效，请刷新后重试。切换共享或刷新不会保留旧权限结果。

查看目录权限还需要文件读取授权及有效的普通系统账号。Windows 仅检查本地固定磁盘，Linux 显示八进制模式位及扩展 ACL 是否存在。链接、无法解析的账号或访问被拒绝时目录权限可能未知。不会自动提权。请同步部署使用用户执行协议 1.18 的 Server 与 Helper。

## 所有权与共享根

Linux 原生共享可以指向现有真实目录。应避免暴露系统目录。以下是此前使用的专属配置标识，观察到这些标识本身不授予修改或清理权限。

- `/etc/samba/smb.conf` `[global]` 中唯一的 RelaxKonOS include marker；
- `/etc/samba/relaxkonos.conf` 及其原子暂存/备份文件；
- 带稳定 ID 的 share sections。

Linux 备注变更在既有、非专属的静态定义中替换一处明确的 comment。不得清空备注或夹带只读、访客、路径或账号变更。文件需要由 root:root 所有，不能有链接或扩展属性。Server 与 Helper 需要一起更新。

Windows 可共享任意已存在的本地目录，仍拒绝 reparse-point 路径。共享磁盘根目录或系统目录可能暴露敏感信息。HostGlobal ownership ledger 保存由 RelaxKonOS 创建的 **share name**、路径哈希和实际 API readback snapshot。`ADMIN$`、`C$`、`IPC$` 和任意 `$` share 永远不可管理。资源被重命名、删除、替换、路径或 ACL 改变时标记 drift，返回 `file-services.smb.reconciliation_required`，而不会覆盖外部改动。

允许 share ACL 并不等同于 Unix/NTFS 文件系统 ACL 允许。V1 只检测并显示控制面规则，不修改 chown/chmod/Unix ACL/NTFS ACL。

Windows 系统版将目录身份纳入共享修订。即使路径和权限完全一致，替换目录仍会使已登记的共享显示偏移。目录不存在或无法核验时，原生列表仍可显示共享，但没有可写修订。请核对实际目录和创建记录。升级前未绑定目录身份的旧指纹不会自动取得管理权。请同时升级 Server 和 Helper。

Windows 共享的创建、备注和权限预览可能因同机其他共享变化而过期，即使目标名称、目录和权限看起来没有变化。请刷新清单，重新核对目标和授权后再提交。系统无法确认同名共享是否一直存在，仍会阻止从平台删除共享。

Windows 仅在新建共享时设置名称和路径。编辑时这两个字段与目录选择器锁定，提交到其他目标的请求会被拒绝。若共享已被外部移除，请刷新清单重新核对，更新操作不会自动重建共享。

## 事务与恢复

Linux 先复核配置来源、服务状态、目录权限、修订和差异，再用 testparm 验证候选。Helper 原子交换文件并核对两个文件的身份、模式和内容，异常时保留未核实的旧文件供人工检查。停服时只验证磁盘定义，服务运行时还要重载并核对主进程和 TCP 445。重载失败且现场符合本次写入时才尝试恢复。失联后按原操作号查询，不能用再次提交来代替核验。

Windows 每次写入：读取 NetShare 实际对象/security descriptor → 验证 ledger/snapshot 与 SID → 通过受限 `NetShare*` API apply → readback/LanmanServer/TCP 445 health check。已有共享在变更前按原指纹条件写入待核对标记。更新与创建要求 Helper 写后指纹和 Server 独立回读一致。更新健康检查失败时仅在写后指纹仍匹配时使用原始描述符尝试还原。删除后核验失败不会自动重建。已有记录未完成核验时保留待核对标记。不要手工编辑 ledger 来“接管”外部 share。

一旦 typed Helper 请求提交，HTTP 取消不会中断事务；它受 Helper 固定超时限制。管理者应刷新状态和审计，而不是假设客户端关闭意味着操作撤销。

## 身份、密码与审计

Linux 只列出已有、合格的本地用户；启用、禁用或设置 Samba password 不创建/删除宿主用户。密码仅穿过一次 TLS 请求与一次 Helper stdin/API 调用，不出现在 GET、日志、异常、数据库、审计或重放 payload。

Windows principal 必须是现有 SID，且只能用于 share ACL；V1 不管理 Windows 账户、组或密码。

成功或失败的管理操作写入 HostGlobal `smb_audit_entries`：actor、哈希化 JWT `jti`、operation ID、action、资源哈希、结果、problem code、Helper protocol version 与时间。审计保留 90 天；不保存明文路径、SID、显示名、密码或 Samba 配置。

## 故障诊断与卸载

Linux 系统版卸载前，先核对 `smbd.service` 的主进程、配置入口和所有静态 include。服务可以通过 `BindPaths` 或 `BindReadOnlyPaths` 看到卸载进程看不到的文件。即使共享目录本身相同，共享内部也可能另行挂载了平台数据。遇到 `deployment.smb_references_unknown` 时，可通过以下只读命令核对主进程和两边的挂载视图。只在本机查看输出，挂载表可能包含私有路径。

```sh
pid=$(systemctl show smbd.service -p MainPID --value)
if [ "$pid" -gt 1 ]; then
    readlink /proc/self/ns/mnt
    sudo readlink "/proc/$pid/ns/mnt"
    cat /proc/self/mountinfo
    sudo cat "/proc/$pid/mountinfo"
fi
```

核实是否还有单独启动的 smbd。即使默认服务状态正常，也要分别核实各实例使用的配置、共享目录及客户端连接。卸载器发现不属于该服务的 smbd 会停止，保留所有实例和平台数据。\n\n对比挂载表中的设备号、文件系统内源路径和挂载位置。独立命名空间中的挂载编号可以不同。核实服务实际使用的目录及配置，迁出需保留的文件并验证新连接读写后再复核。私有视图中无法排除中间符号链接改向的共享路径会阻止卸载。此检查不授权删除共享、账号或宿主软件包。

- `file-services.smb.helper_unavailable`：确认 Helper 已按平台安装、Linux sudoers 规则/Windows service SID 和 pipe shared secret 完整；不要通过放宽 sudoers 或 pipe ACL 解决。
- `file-services.smb.detection_failed`：检测未能确认 Samba 是否已安装；这不是“共享配置无效”或安装成功的结论。检查 Helper 后刷新；只有状态明确为 `NotInstalled` 时才会启用安装操作。
- `file-services.smb.port_in_use`：使用现有宿主诊断识别占用 TCP 445 的服务；本模块不终止其他服务。
- `file-services.smb.configuration_unmanaged`：恢复唯一 include marker 或将管理员配置保持为外部配置；不要手动粘贴 RelaxKonOS fragments 到多个位置。
- `file-services.smb.reconciliation_required`：检查 Windows share API 实际状态与 ACL，选择保持外部修改或在 UI 中重新确认新的受管资源；不要编辑数据库账本。
- `file-services.smb.system_account_not_found`：先在宿主操作系统中准备用户；V1 不提供账户创建。

系统模式下，卸载维护必须先核对所有共享对数据根的引用，再独立核对创建收据。业务列表、Windows 台账或 Linux 专属 include 都不能单独授权删除。Windows 系统版显式选择 SMB 时，即使保留数据也会核对程序根和数据根。卸载程序核对注册表持久项，并在服务运行时读取 SMB 原生提供程序和 Win32 共享清单。已确认的路径冲突返回 `deployment.smb_path_in_use`。找不到可信的共享证据、台账缺失、存在未决共享操作、Windows 归属或服务安全记录时，显式选择会在预检阶段返回 `deployment.smb_references_unknown`。即使共享已经消失，也不能凭名称或路径跳过未结案记录。停服后维护进程再独立核对两次共享路径、卷路径和台账。只有核实受管集合为空才可完成 SMB 步骤，回执中的成功表示无需移除任何共享。外部共享、文件、ACL 和 LanmanServer 均保留。清空平台数据不会自动选择 SMB。只有显式选择 smb 才会触发此维护步骤。请保留数据和共享，勿手动绕过失败回执。个人模式仍跳过该步骤。

Linux 系统版目前只修改或经单独授权移除既有外部定义，未提供创建受管共享的入口。选择 `smb` 时，即使保留数据也要确认共享与程序根和数据根均无重叠。发现 `/etc/samba/relaxkonos.conf`、可达配置中的专属标记、未决共享操作或 Windows 归属及安全记录时停止。服务缺失但留有默认配置或 usershares 目录也会阻止此选择。请核对来源和未决操作，勿删除台账来绕过预检。停服后维护进程两次复查共享和台账，只有确认没有待移除的受管定义才会写入成功回执。

此维护步骤不会删除 share、marker、专属配置、Samba 包、宿主用户、共享目录或 Windows File Server role。SFTP、FTP/FTPS、WebDAV 和 NFS 均不属于 V1。

## Desktop file service pages

The desktop selects controls from the connected server's SMB capabilities, not the desktop operating system. Overview shows the provider, service version, runtime status and selectable connection prefixes. Append the share name to connect. Installation is available only for a server reporting installation support and a not-installed runtime. Start is enabled when stopped; stop/restart when running.

Shares uses localized columns, including permissions, ownership and configuration drift. Only managed shares can be edited or removed. Removing a share requires confirmation and retains directory contents. Use any existing directory with SID principals on Windows, or system usernames on Linux. Windows offers common groups in a dropdown and accepts custom SIDs. Sharing drive roots or system directories may expose sensitive data. Symbolic links and reparse points remain rejected. Guest access is independently read-only; authenticated principals retain their configured write access unless read-only for all users is enabled. Share names support Unicode letters, numbers, and spaces.

The Samba users page exists only when the server advertises Samba credential support. Select an eligible system account to change credentials. Windows uses its native security principals and has no Samba password page. Mutations remain locked throughout administrator authorization and refresh the server state after completion. Chinese, English and Japanese resources cover columns, runtime states and SMB problem codes.

Run desktop control-plane regression checks with `dotnet run --project Tests/Client/RelaxKonOS.FileServices.Tests`.

### Guest and authenticated write access

“Allow guest read-only access” is independent of “Read-only for all users”. On Windows, explicit read/write rules remain writable while anonymous and Builtin Guests receive read access and a deny rule for mutation rights, including when Everyone has write access. The global read-only option also applies to Administrators; no implicit administrative write ACE is added.

Samba uses a read-only default plus an explicit write list for authenticated usernames when guests are enabled. The fixed guest account is `nobody`; it cannot be granted write access, and guest-enabled write rules accept individual system usernames. With global read-only enabled the write list is explicitly empty. The managed format stores the requested global read-only setting separately from Samba's effective default so reloading preserves the distinction. Existing host and client authentication policies and filesystem ACLs still determine whether a guest can connect and read files.

### Sharing outside the default directory

Enabling a share outside `D:\RelaxKonOSShares` (Windows) or `/srv/relaxkonos-shares` (Linux) opens a confirmation dialog owned by the share editor. Continue proceeds to administrator authentication; Cancel closes the warning without saving or enabling the share. The server accepts existing directories outside these defaults. Administrator authentication uses a system modal that covers the desktop, including the share editor.

Windows share and service operations no longer issue a separate server-security mutation. Host policy is inspected during status checks. Share snapshot checks still apply.

## 只读标志授权

默认拒绝访问变更。Linux 系统版仅支持运行中的独立 smbd。管理员检查实际共享、账号、目录权限与两种配置，确认允许该账号写入后，才在主机上创建 `/etc/samba/relaxkonos-access.json`。使用 root 所有的普通单链接文件，权限 0600，最多 4096 字节。父目录由 root 控制，路径不得经过符号链接。删除文件将阻止新的切换，已有配置不会自动恢复。

JSON 对象必须恰有以下六个大小写敏感的字符串字段，禁止重复键。摘要为完整原始文件字节的 SHA-256，使用大写十六进制，保留空白和换行。

| 字段 | 对应内容 |
| --- | --- |
| `Share` | 唯一静态共享名 |
| `Path` | `/srv/` 下的一级目录 |
| `User` | `valid users` 中唯一的非 root 账号 |
| `EntrySha256` | `/etc/samba/smb.conf` 的摘要 |
| `ReadOnlySha256` | 共享定义文件含 `read only = yes` 时的摘要 |
| `WritableSha256` | 同一文件只将该值改为 `no` 时的摘要 |

共享名、目录末段和账号均以 ASCII 字母开头，最多 64 位，只含 ASCII 字母、数字、下划线和连字符。主配置的 global 段需有 `security = user`、`server role = standalone server` 和一次静态 include，可另设 workgroup、netbios name、interfaces、bind interfaces only、smb ports。被包含文件只定义此共享，显式设置 path、valid users、read only、guest ok 为 no、available 为 yes，可另设 comment、browseable 和 create mask。参数不得重复或续行。额外的读写列表、继承和动态配置均不在授权范围。

每次仅改只读标志，须重新预览、确认访问影响并通过主机提权。修改备注或任何受约束字节后，需要管理员重新审查并更新摘要。请用新建 SMB 会话核对真实访问。该操作不会改目录 ACL、管理 Samba 密码或断开已有连接。

## 单独授权移除 Samba 共享定义

仅适用于 Linux 系统版、运行中的独立 smbd 和外部静态共享。先检查 `/etc/samba/smb.conf`，将所有全局设置放在首条 include 之前，文件末尾从 global 直接引入一个或多个外部配置文件。每条后续 include 前必须单独写一行 `[global]`，防止前一文件最后一个共享的作用域延续。每个外部文件可含多个静态共享。每段均须有显式的可用、禁止访客和只读或可写设置，允许浏览，使用前节的单账号和 /srv 目录约束。各段路径必须不同。专属配置、隐藏或动态共享、外部文件内的全局段、嵌套引用、混合指令和停止的服务均不接受移除授权。每次只能授权一个目标，只读切换仍限单共享。

1. 以管理员身份在主机上核对入口、共享文件、共享名称、用户、路径和当前连接，确认可以停止共享。保存原配置以备人工恢复。用 `sha256sum` 分别计算入口和共享文件的完整摘要，按大写十六进制填写。
2. 从当前服务器的共享列表读取目标 `resource.revision`。在主机上独立创建 `/etc/samba/relaxkonos-remove.json`，仅允许 root 所有的 0600 普通单链接文件，父目录由 root 控制。按下表填写单个 JSON 对象，键名区分大小写，所有键均为必填字符串。禁止额外字段、重复键及超过 4096 字节的文件。

| 键 | 取值 |
| --- | --- |
| Share | 目标共享名 |
| Path | 共享目录绝对路径 |
| User | 唯一获准访问的本地账号 |
| EntrySha256 | smb.conf 摘要 |
| DefinitionSha256 | 目标所在外部文件的完整摘要，含同文件内所有其他共享和注释 |
| Revision | 当前共享修订，绑定来源文件身份和正在运行的服务实例 |

3. 刷新清单，检查评审中唯一的差异为移除指定定义，确认保留目录、影响访问且需要重载。确认并提升权限后才会执行。变更或撤回授权后必须重新评审。完成后移除授权文件。服务重启、任一引入文件变化或同名重建、交换成功或补偿恢复后，原修订失效。
4. 用新的 SMB3 连接核实共享已不可达，并核对目录和文件未变。分别检查其余共享的配置及新连接读写行为。已有连接可能仍然可用。需要恢复时，由管理员核实当前配置后恢复备份并验证、重载。结果未知时先按原操作号查回执和现场，避免重复提交。

此授权仅允许移除指定的静态定义，保留注释、空行、配置文件、目录、账号与数据。平台卸载器不会使用此授权。Windows 共享仍需证明创建连续性。

## Windows 共享权限

只允许有创建凭据、目录和共享证据完整且未发生漂移的共享。按 SID 评审增删和读写变化。读写允许修改文件，不含更改权限和取得所有权。带完全控制、拒绝、继承、重复 SID 或非标准掩码的既有描述符不会被转换后覆盖。修改共享 ACL 不会修改目录 ACL。

提交后检查台账、审计与配置回读，使用实际账号新建 SMB 连接验证访问。仅有 configurationOnly 回执不能推断已有连接或其他账号的访问。待核对时应先查原操作号，不可删除重建共享来消除告警。
