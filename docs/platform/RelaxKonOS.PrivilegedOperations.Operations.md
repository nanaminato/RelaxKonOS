# RelaxKonOS Privileged Helper 运维指南

本指南适用于以最小权限账户运行的 `RelaxKonOS.Server`。Server 不应以 root、
LocalSystem 或 Administrator 身份运行；所有成功的宿主特权操作必须有 Helper transport
审计记录。

## 登录身份与操作授权

System Mode 中，只有经宿主系统认证且当前策略仍有效的管理员/root 可免重复密码；Alias 与普通用户通过所选有效管理员取得精确、五分钟、令牌绑定授权。账户输入不按平台猜测 root/Administrator。Linux 管理员资格是允许该 NSS 账户以 root 执行固定 Helper 的 sudoers 委托；Server 服务账户自身的启动规则不代表登录用户有管理权限。Windows 按 canonical SID 查询 Administrators 成员，不依赖英文账户/组名。撤权后的下一次操作重新检查；Helper 故障拒绝执行，不改用高权限 Server。

Windows 当前用户自己的环境变量按 SID 归属授权，系统 store 单独授权。防火墙变更不再携带密码，仅在统一提权入口认证；跨账户 Guardian/脚本仍需本次显式管理员审批。User Mode 不提供特权授权。

## Linux

使用发布包中的 `deployment/linux/install-relaxkonos-services.sh` 安装。安装程序会：

- 创建 `relaxkonos-server` 系统账户；
- 将 Helper 发布目录、`/etc/relaxkonos/privileged-helper.json` 与策略文件设为 root 所有且 Server 用户不可写；
- 将手动 grant、管理员自动路由、root 会话的文件根分别写入
  `/etc/relaxkonos/privileged-helper-roots`、`privileged-helper-roots-administrator`、
  `privileged-helper-roots-root`；服务 ID 写入 `/etc/relaxkonos/privileged-services`；
- 安装并启用 `relaxkonos-privileged-helper.service`：以 root 常驻，只监听
  `/run/relaxkonos/privileged.sock`（`root:relaxkonos-server`、`0660`）。Server 通过该 socket
  发送带版本/能力握手的封闭操作请求，不再为每次特权操作启动 `sudo`；
- `privileged-helper.json` 的 `allowedUids` 只包含 Server 服务账户的 uid，Helper 还会在每次连接上
  用 `SO_PEERCRED` 重新核对调用者 uid；
- sudoers 只剩两个过渡性入口：`--user-execution` 与 `--user-terminal`。普通文件/终端执行迁移前
  仍按每次调用启动一次性 root worker；无参数特权协议不再写入生产 sudoers。

`relaxkonos-server.service` 通过 `After=`/`Wants=relaxkonos-privileged-helper.service` 排序但不强依赖：
Helper 停掉时普通 Server 功能继续运行，特权功能返回 `privileged-helper-unavailable`。

### Linux 系统代理

Mihomo 系统代理需要同步部署 Server 与 Helper 协议 1.2。`LinuxSystemProxyRead` 返回能力；`LinuxSystemProxyApply` 仅接受启用标记、本机 IP、端口、绕过选项及守护标记，不接受路径、用户 ID、程序或命令。无 Helper 的环境显示不可用，不切换到高权限 Server。代理关闭时，Helper 不可用不会阻断无关 Mihomo 设置保存；启动恢复仍会重试。

环境提供者要求可安全解析的 `/etc/environment` 和已配置默认文件读取的 PAM 栈。桌面发现使用 `/usr/bin/loginctl`；GNOME 要求 `dconf`、`dbus-run-session`，KDE 要求成对的 `kreadconfig6/kwriteconfig6` 或版本 5 及 `dbus-send`、`dbus-run-session`，并需 `getent`、`env`、`runuser`。

缺少已检测桌面的必要工具会拒绝启用。桌面写入在对应 NSS 用户身份下执行，使用默认 HOME、`.config` 和 `/run/user/<uid>/bus`；注销后的恢复可创建临时用户 D-Bus 会话。其他桌面、远程图形会话与自定义 XDG_CONFIG_HOME 不作为桌面支持范围。

Helper 独占 `/var/lib/relaxkonos-system-proxy/recovery.json`，目录 0700、文件 0600，不能放进 Server 可写数据目录；其中可能含原代理地址，应按受保护宿主配置对待。与机器环境编辑共用互斥锁及条件写入，保留非代理键。启用/变更先写恢复意图；关闭按键恢复仍归本应用管理的值，不覆盖外部新值。失败保留恢复记录，下一次关闭或 Server 启动重试；恢复完成才删除记录。卸载/迁移前先关闭系统代理并确认恢复成功，不手动删除未完成的记录。

终端变量在新 PAM 登录生效；桌面应用是否立即使用代理取决于其 GNOME/KDE 集成，可能需要重启应用。独立 systemd 服务仍使用服务配置，Docker/下载代理由宿主出站页管理。实现依据 [GNOME 代理 schema](https://raw.githubusercontent.com/GNOME/gsettings-desktop-schemas/master/schemas/org.gnome.system.proxy.gschema.xml.in)、[KDE KIO 重新配置接口](https://raw.githubusercontent.com/KDE/kio/master/src/core/scheduler.cpp) 和 [KConfig 工具](https://raw.githubusercontent.com/KDE/kconfig/master/src/kreadconfig/kwriteconfig.cpp)。真实 Linux 桌面联网尚待验证。

### Docker 访问（显式选择）

Docker Unix socket 的控制权近似 root 权限，因此部署默认**不会**把 Server 服务账户加入
`docker` 组。若确定要让 Docker Manager 管理本机 Engine，必须在 System Mode 安装时显式传入
`--docker-access`：

```bash
sudo deployment/bootstrap/install-relaxkonos.sh --mode system --bundle /path/to/release --docker-access
```

安装器会将这项选择写入 root-only 策略文件；若 Docker 已安装，会将 `relaxkonos-server` 加入
`docker` 组并重启 Server。若 Docker 由 RelaxKonOS 之后安装，Helper 在安装后执行同一固定授权，
并将安装任务标为“需要重启”；重启 `relaxkonos-server` 后再刷新 Docker 状态。未选择该选项时，
Docker 安装会在修改主机前拒绝执行。

安装后检查：

```text
systemctl status relaxkonos-privileged-helper relaxkonos-server relaxkonos-guardian
ls -l /run/relaxkonos/privileged.sock
sudo -u relaxkonos-server sudo -n /usr/local/lib/relaxkonos/privileged-helper/<apphost> --user-execution
```

socket 必须是 `root:relaxkonos-server`、模式 `0660`；若为其它属主或 `0666`，不要启动 Server，
先用安装脚本重建。第三条命令没有 JSON 请求时必须失败；它只证明 sudoers 仍指向固定 apphost 的
过渡性 user-execution 入口，不能用于执行命令。sudoers 只匹配这两个固定入口，不要添加通配符、
shell、额外参数或可由 Server 选择的命令路径。

### 文件访问配置

安装器对三类授权来源默认都使用 `restricted`。手动 grant 与管理员来源默认仅允许：

```text
/etc/relaxkonos
/var/lib/relaxkonos
```

root 会话范围在此基础上增加 `/root`。实际第二个根以安装时的 `--data-root` 为准。
Linux System Mode 文件路由规则见 [宿主管理员身份与执行路由 Goal](./RelaxKonOS.HostPrivilegeRouting.Goal.md)。

可在常规安装参数之后明确选择下列模式：

```bash
# 默认；适合生产环境。
sudo deployment/linux/install-relaxkonos-services.sh ... --file-access restricted

# 从审查过的白名单文件安装策略。
sudo deployment/linux/install-relaxkonos-services.sh ... \
  --file-access whitelist \
  --file-roots deployment/linux/privileged-helper-roots.example

# 仅将 root 会话范围设为整机；不会扩大标准用户临时 grant。
sudo deployment/linux/install-relaxkonos-services.sh ... --root-file-access full

# 管理员会话使用独立白名单。
sudo deployment/linux/install-relaxkonos-services.sh ... \
  --administrator-file-access whitelist \
  --administrator-file-roots /path/to/admin-roots
```

`whitelist` 文件每行一个绝对目录；空行和以 `#` 开头的注释会被忽略。可从
[`privileged-helper-roots.example`](../../deployment/linux/privileged-helper-roots.example)
复制后删除不需要的条目。一个根目录会授权其所有子路径的读取、写入、删除、移动、复制、上传和创建目录。
因此不要将 `/`、`/etc`、`/home` 或 `/tmp` 写入生产白名单；尤其不要把 `/etc/ssh` 加入通用文件操作，
否则有权限使用文件功能的用户可读取 SSH 主机私钥。

三个来源各有 `--file-access`、`--administrator-file-access`、`--root-file-access` 参数，均可取
`restricted|whitelist|full`，白名单文件分别用 `--file-roots`、`--administrator-file-roots`、`--root-file-roots` 指定。
只扩大一个来源不会自动扩大另两个来源。`full` 将 `/` 写入对应策略；尤其 `--root-file-access full`
意味着信任 Server 进程提交的 root 会话来源标签。Helper 目前不能独立验证会话证明，已被攻陷的
Server 可伪造来源并获得该策略范围内的封闭文件能力。只有接受这项部署风险时才可启用整机范围，
并继续保持 Server 服务账户没有通用 sudo 或 shell 授权。

开发安装脚本也支持相同参数。例如，调试受保护文件流程时可以使用独立夹具：

```bash
sudo deployment/linux/install-relaxkonos-privileged-helper-development.sh "$USER" \
  --file-access whitelist \
  --file-roots deployment/linux/privileged-helper-roots.example
```

该开发脚本会写入同三份系统策略文件，也支持上述管理员和 root 的独立参数；不要在同时运行生产
Server 的主机上将任何来源切换为 `full`。

若增加受保护文件根或可控制服务，修改前必须进行安全审查；策略文件必须保持
`root:root`、`0600`。重装服务会根据所选模式重建文件策略。

## Windows：客户端授权与宿主执行分离

Windows 的 UAC 确认只发生在部署/更新 Helper，或开发者启动管理员控制台 Helper 时。日常文件、Nginx、受管 FRP 操作不再要求用户操作宿主 Windows，也不使用 `runas`、ShellExecute 或启动 UAC 进程作为失败后的重试。Server 保持普通权限；客户端管理员凭据只用于认证和签发授权，不会改变 Server 的 Windows token。

- 客户端使用宿主 Windows 管理员账户和真实账户密码获得授权；Windows Hello PIN 和 Alias 密码不满足该挑战。已登记 owner-device 会话按既有设备密钥规则授权非文件能力。
- 管理员密码挑战通过 `LogonUser(LOGON32_LOGON_INTERACTIVE)` 验证，再检查管理员身份或 UAC limited token；令牌随即关闭，不用于执行或 impersonate。普通登录仍使用 network logon。管理员挑战账户需具有本地交互登录权；UPN 原样传入且 domain 为 null，`MicrosoftAccount\邮箱` 保留显式账户域。此选择依据 [LogonUser 文档](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-logonuserw) 和 [UAC 网络令牌限制](https://learn.microsoft.com/en-us/troubleshoot/windows-server/windows-security/user-account-control-and-remote-restriction)。
- 授权保存在 Server 内存，绑定当前 access-token jti、subject、capability 和规范目标，约 5 分钟。有效范围内复用，退出/撤销后失效。授权过期不终止已经启动的受管进程；后续变更必须重新授权。
- 文件继续使用文件专用入口和 Helper 文件根策略。账户未满足普通执行条件、SID 不一致、Helper 缺失等错误不能靠提权重试掩盖。Windows 管理员文件会话目前仍使用显式文件授权；Linux 的自动管理员文件路由不直接移植到 Windows。
- Nginx 的受管安装、卸载、配置/元数据文件写入、配置测试、启停和 reload 交给 Helper。安装/配置/启停分别检查 `NginxInstall`、`NginxConfigurationWrite`、`NginxLifecycle` 的精确目标授权。
- Windows 受管 frpc/frps 由独立 SCM 服务持有进程和脱敏日志，Helper 只管理服务；每个 frpc profile 对应独立服务。Linux 受管 FRP 使用独立 systemd unit。启动/停止检查 `FrpLifecycle`，frpc 目标为拥有者的 profile GUID（D 格式），frps 目标为 `frps`。安装/修复/回滚/卸载仍检查 `FrpInstall`。Server 不用自己的低权限 token 重试这些受管操作；外部 FRP 可执行文件仍仅以 Server 普通身份运行，不进入特权路径。

Helper 协议直接升级为 **1.5**；Server 与 Helper 必须同时更新。运行时请求只携带固定 runtime/action、受管版本与结构化 FRP 配置，不接受 executable、arguments、shell、环境变量或任意 PID。Windows Nginx 特权操作仅支持 Helper 安装的受管实例；外部实例不自动导入或提升。

Helper 独立校验软件来源：Nginx 仅从固定 nginx.org HTTPS 发布地址获取官方 ZIP；上传 ZIP 必须与 Helper 获取的同版本官方包完全一致，因此该校验需要联网。FRP ZIP 必须匹配 Helper 管理员配置中的版本/RID/SHA-256 信任清单，默认清单与当前发行配置一致。新的 FRP pin 必须同时更新 Server 与 Helper 配置；不能由 HTTP 请求提交 hash 或下载 URL。上传/暂存包只能从 `runtimeArchiveRoots` 读取，拒绝链接、路径越界、超限和 ZIP traversal。

受管程序与完整性清单只允许 LocalSystem/Administrators 写入，Server SID 只读。FRP 的解密运行配置只保存在 Helper 私有目录，日志只返回不含凭据的固定摘要。Nginx 配置禁止加载模块、脚本/环境注入、越界 include 和越界日志写入；通用文件授权不能覆盖这些程序、配置或完整性清单，静态站点 `sites/` 内容仍受文件授权及文件根策略管理。

Helper 和 Server 停止时保留独立组件服务；状态、PID/启动时间核验、脱敏日志和 appliedIdentity 通过服务持久化记录及系统服务管理器查询，不依赖 Helper 内存。Windows 宿主、配置及状态位于 `%ProgramData%\RelaxKonOS-Components`，以 Job Object 约束子进程；Linux FRP 位于 `/var/lib/relaxkonos-components/frp`，使用受限专用账户和固定 unit 名。

详见 [独立组件服务进度](../services/ServerProcessSupervision.md)。

Helper 配置中的可选固定路径为 `nginxRoot`（默认 `%ProgramData%\RelaxKonOS\webserver\nginx`）与 `runtimePrivateRoot`（默认 `%ProgramData%\RelaxKonOS\privileged-runtimes`）。

Server 的 `NginxManaged:InstallationRoot` 若非空，必须与前者一致。Nginx 安装还会保护其父目录以固定安装位置；自定义根及其父目录必须专用于 Helper，不能指向源码、用户工作目录或 Server 数据目录。`runtimeArchiveRoots` 为 Server 内容目录下的 `data/runtimes/frp` 和 `data/webserver-packages`，与普通文件提权白名单分开。

部署安装器写入这些包入口；开发控制台示例见 [开发调试指南](../development/RelaxKonOS.Develop.md)。

本次验证覆盖 Server/Helper/桌面客户端构建、Android 提示单元测试、受限配置、授权范围、调用方预置伪造完整性清单及缺失 Helper 的拒绝行为。真实 Windows 10/11 管理员控制台、LocalSystem 服务及受管进程重启矩阵仍须在对应宿主验收；此处不把编译成功等同于实机通过。

## Windows Server

使用提升的会话运行 `deployment/windows/Install-RelaxKonOSServices.ps1`。它会安装：

- `RelaxKonOSPrivilegedHelper`：LocalSystem Windows Service；
- `RelaxKonOSServer`：LocalService，启用 service SID；
- `RelaxKonOSGuardian`：安装器声明的 Guardian 服务。

Helper 仅监听本机命名管道。管道 ACL 仅包含 LocalSystem、Administrators 和 Server
service SID；每条消息还必须通过安装时生成的共享密钥 HMAC 验证。`helper.json` 只能由
LocalSystem 与 Administrators 读取；Server 仅能读取自身 `appsettings.host.json` 中的密钥。
同一 operation ID 在十分钟内只能处理一次；客户端必须为新的操作生成新 ID，重复 ID 会被
Helper 以冲突结果拒绝而不会再次执行。
安装脚本还会把 Helper apphost 的 SHA-256 写入该受保护配置；Helper 启动时必须匹配该
清单，完整性不匹配时不会监听管道。升级或修复 Helper 必须重新运行安装脚本，不能直接
替换可执行文件。

安装后检查服务状态和 Event Viewer 中 `RelaxKonOSPrivilegedHelper` 的事件。若 Helper
缺失、密钥不匹配或协议版本不匹配，Server 必须返回 Helper 不可用，不能回退为启动提升的
可执行文件。

### Windows 文件访问配置

`Install-RelaxKonOSServices.ps1` 默认使用 `-FileAccess restricted`，仅允许
`%ProgramData%\RelaxKonOS`。在提升的 PowerShell 会话中将 $version 设为发布清单中的版本，再选择文件权限范围。

```powershell
# 默认的最小权限策略。
.\deployment\windows\Install-RelaxKonOSServices.ps1 -GuardianVersion $version -FileAccess restricted

# 从 JSON 白名单文件加载受管目录。
.\deployment\windows\Install-RelaxKonOSServices.ps1 -GuardianVersion $version `
  -FileAccess whitelist `
  -FileRootsFile .\deployment\windows\privileged-helper-roots.example.json

# 授权安装时所有已就绪的本地卷（C:\、D:\ 等）；不包含 UNC 网络共享。
.\deployment\windows\Install-RelaxKonOSServices.ps1 -GuardianVersion $version -FileAccess full
```

白名单文件必须是 JSON 字符串数组，且每项为绝对 Windows 或 UNC 路径；可从
[`privileged-helper-roots.example.json`](../../deployment/windows/privileged-helper-roots.example.json)
复制并仅保留所需目录。白名单根及其所有后代可用于读取、写入、删除、移动、复制、上传和创建目录。
不要添加 `C:\`、`C:\Windows`、用户配置文件根目录或存放私钥的目录，除非所有有文件功能权限的
RelaxKonOS 用户都可信。`full` 不是单次管理员提升，而是放宽整个文件接口；仅应在隔离测试环境使用。

日常开发可改用 `RelaxKonOS.PrivilegedHelper.exe --console --config <debug-config>`。这不是降低
生产权限模型的替代品：控制台配置必须单独创建并显式启用，管道只允许"启动 Helper 的账户"以及在
`developerUserSids` 中显式列出的身份；其协议、HMAC、
重放保护和操作分发器与服务模式相同。生产安装目录中的 `helper.json` 不能用作控制台配置，且部署
配置不得设置任何控制台调试开关。控制台模式必须从管理员终端启动；未提权时以退出码 77
拒绝启动，且不会输出监听成功提示。管道创建失败也会直接导致启动失败。

## 共享密钥轮换与升级

在维护窗口重新运行相同版本的签名安装脚本。脚本生成新的随机密钥、更新受保护配置并按
Helper、Guardian、Server 顺序重启服务。不得手工把密钥复制到用户配置、日志、数据库或
HTTP 请求中。

升级前记录当前 Helper 和 Server 发布版本；升级失败时恢复匹配的一对发布目录与受保护
配置，然后先启动 Helper，确认健康后再启动 Server。

## 故障排查

- `privileged-helper-unavailable`：检查 `relaxkonos-privileged-helper.service`、发布目录所有者、
  socket 属主/模式、`privileged-helper.json`、策略文件与（仅 user-execution）sudoers 规则。
- `invalid-protocol`：Server 与 Helper 协议版本或握手能力不匹配；同版本升级 Server/Helper，不要
  放宽校验。
- `elevation-required`：客户端需要为当前 JWT、相同 capability 和精确资源重新进行宿主管理员认证。
- `access-denied` / `resource-not-allowed`：不要放宽 socket ACL、调用者 uid 列表或 sudoers；
  检查 Helper 策略根、allowlisted 服务 ID 和受管实例 ID。
- `manual_host_action_required`：该能力尚未有安全的封闭模型，必须在宿主操作系统中按官方
  文档执行，不得把命令放入 Server 配置。

审计日志只包含 operation ID、operation、资源哈希、结果和问题码；若发现密码、JWT、
共享密钥、文件内容或完整命令行，应视为安全缺陷并立即轮换相关密钥。

## Windows firewall operations

`FirewallWindowsStatus` and `FirewallWindowsRules` return structured JSON facts. `FirewallWindowsSetEnabled`, `FirewallWindowsSetDefaults`, `FirewallWindowsCreateRule`, `FirewallWindowsReplaceRule` and `FirewallWindowsDeleteRule` accept only the dedicated firewall fields. Helper rejects unrelated request fields. Native COM operations manage all three profiles and the marker-owned `RelaxKonOS Firewall` rule group; there is no shell execution. The public API requires a scoped review and one of `FirewallRuleApply`, `FirewallSetEnabled` or `FirewallSetDefaults`. Missing safety evidence blocks dispatch.
