# RelaxKonOS 部署引擎与维护者指南

Windows 10/11 个人电脑可同时运行 Server 与 Client，具体步骤见[个人电脑使用指南](./WindowsPersonalComputer.md)。Windows 桌面登录页的本机管理入口默认个人模式，也可选择系统模式。个人模式在原用户会话中运行部署引擎，安装和维护通过 UAC 配置独立的特权助手；日常使用无需 UAC，本机首次授权和网络设备配对无需 SSH。

普通用户从客户端的服务器中心安装和维护服务端。本文保留部署引擎、打包与手动诊断，供维护者使用；官网安装入口统一见[安装指南](https://relaxkon.com/docs/zh-CN/latest/getting-started/installation)。

官网与自定义 HTTPS 安装包下载在私有暂存目录内输出临时 `transfer.json`：当前 `operationId`、实际写入的 `bytes`、可空的 `total`（HTTP Content-Length）和 `active`。Linux/Windows 启动器约每 250 ms 原子替换该文件，下载结束写入 `active: false`；客户端约每 750 ms 读取并验证操作编号、字段与大小范围。

该文件不包含 URL 或凭据，仅用于传输进度，读取或写入失败不改变权威操作回执；下载完成后客户端继续展示执行与核验阶段。移动端体验规范见 [Android 服务器中心](../Client/RelaxKonOS.Client.Android/docs/features/ServerCenter.md)。

## 安装参数与客户端对应关系

桌面与 Android 使用同一结构化请求。下表覆盖 Windows / Linux System Mode 引导脚本及 Linux User Mode 生命周期安装入口的全部专用参数；PowerShell 通用调试参数与 `--help` 属于维护者诊断。

| 引擎参数 | 客户端输入或自动处理 |
| --- | --- |
| `-Language` / `--language` | 自动跟随客户端中、英、日语言；启动器固定语言枚举 |
| `-Action` / `--action` | 首次安装、升级、修复、回滚由客户端操作决定；卸载调用独立引擎 |
| `-Mode` / `--mode` | Linux System、Linux User、Windows System 或按预检自动选择 |
| `-BundlePath` / `--bundle` | 本地 ZIP 上传或服务器绝对 ZIP 路径，经安全解压后传递本次私有发布目录 |
| `-ReleaseUri` / `--release-uri` | 自定义 HTTPS ZIP 下载来源，由启动器下载后传给安装引擎 |
| `-ReleaseSha256` / `--release-sha256` | 自定义 HTTPS 来源必填的 SHA-256；官方来源自动取得描述符摘要 |
| `-ReleaseCatalogBaseUri` / `--release-catalog-base` | 可选 HTTPS 发布目录地址；留空使用官网稳定通道；两种模式共用同一发布目录 |
| `-InstallRoot` / `--install-root` | 系统模式的程序绝对目录 |
| `-DataRoot` / `--data-root` | 系统持久数据目录或用户模式程序／数据根 |
| `--config-root` / `--state-root` / `--cache-root` | 用户模式的配置、状态、缓存绝对目录；留空使用 XDG 默认值 |
| `-NetworkProfile` / `--network` | 系统模式仅本机／LAN；用户模式默认 loopback，可通过用户配置目录的 `listen-host` 文件选择 `0.0.0.0` |
| `-ServerPort` / `--server-port` / `--port` | 1–65535；初装默认 5000，升级向导从已有监听地址取得端口 |
| `-CertificateMode` / `--certificate-mode` | 系统模式无证书、自有 PFX 或自签名；客户端另外支持把 PEM 证书链与私钥转换为 PFX |
| `-CertificatePath` / `--certificate-path` | 客户端选择证书文件后安全上传的私有暂存路径 |
| `-CertificatePassword` | 证书密码输入，不在审阅页显示；实际通过私有密码文件传递 |
| `-CertificatePasswordFile` / `--certificate-password-file` | 客户端自动生成并上传私有密码文件，生命周期结束清理 |
| `-SelfSignedIdentities` / `--self-signed-identities` | 逗号分隔的自签名证书名称 |
| `-FileAccess` / `--file-access` | 系统模式受限／白名单／全部文件 |
| `-FileRootsFile` / `--file-roots` | 白名单目录逐行输入；启动器生成 Windows JSON 数组或 Linux 逐行策略文件 |
| `--administrator-file-access` / `--administrator-file-roots` | Linux 系统模式管理员身份的独立范围及白名单 |
| `--root-file-access` / `--root-file-roots` | Linux 系统模式 root 身份的独立范围及白名单 |
| `--docker-access` | Linux 系统模式显式 Docker 授权，默认关闭 |
| `--allow-unsupported-system` | Linux 显式允许非标准系统，仍执行架构、权限与依赖检查 |
| `-ExpectedInstallationId` / `--expected-installation-id` | 客户端读取并核对既有安装身份，阻断过期操作 |
| `-NonInteractive` / `--non-interactive` | 自动启用；最终确认由客户端审阅页及维护确认界面承担 |
| `--skip-file-checks` | 由来源策略控制：用户文件省略逐文件摘要，官网包强制校验；自定义 HTTPS ZIP 必须核对用户指定的归档摘要。客户端不提供跳过官网校验的开关 |

配置目录定位分别保存在 Windows `%ProgramData%\RelaxKonOS-Deployment\roots.json`、Linux System `/var/lib/relaxkonos-deployment-location/roots.json` 与 Linux User 默认 XDG 状态下的 `relaxkonos-deployment/user-roots.json`。后续探测、修复、更新、回滚和卸载读取这些定位及安装状态，不假定默认目录。定位由受管身份写入，保留数据卸载后也保留定位。部署锁与回执仍使用固定宿主目录，不随自定义数据根漂移。

### 卸载请求重放与回执

Windows 和 Linux 启动器在各自的部署日志目录中按操作编号登记请求摘要。两个客户端同时提交同一编号时，只有成功登记的进程可以开始操作和写入回执。Windows 读取期间允许替换回执文件，查询读取的是替换前或替换后的完整记录。Linux 在同一目录写入临时文件，同步后用硬链接登记，不支持硬链接或目录同步时拒绝开始操作。

校验失败不会覆盖原回执。同一编号改为另一种有效保留策略会返回 `server-deployment.idempotency_conflict`。重放完全相同的请求只返回已有回执。若摘要已经登记但尚无回执、回执已清除，或已有记录缺少摘要，启动器返回 `server-deployment.recovery_unknown`。此时应按原编号回查并核对实际安装状态，不能据此判断卸载成功或失败。清除历史会保留摘要，摘要缺失时拒绝清除对应记录。

Windows 和 Linux 卸载在取得部署写锁后进入预检、快照、停服和收尾阶段。启动器意外退出时，新版启动器查询原操作或重放完全相同的请求，会尝试独占已存在的部署锁。取得锁后重新读取仍处于上述阶段的运行中回执，将其登记为 `interrupted`。锁被占用、锁文件缺失或操作仍在请求校验和取锁阶段时保持原回执。Linux 核对日志文件的归属和操作编号，在锁内重新读取，再同步写入并原子替换回执。中断编号沿用原操作号，后续回查直接返回已登记的终态。中断仅表示启动器未能确认终态，底层引擎可能还在运行。应先检查引擎、服务、安装登记和保留数据。查询不会重新执行卸载。

Windows 系统版与个人版共用文件白名单读取逻辑。使用 `-FileAccess whitelist` 时，`-FileRootsFile` 应指向 UTF-8 JSON 文件，顶层是至少包含一条绝对 Windows 路径或 UNC 路径的一维字符串数组。单条路径也要用数组。Windows PowerShell 5.1 和 PowerShell 7 都会保留中文和路径内的空格，拒绝单个字符串、嵌套数组和相对路径。

远程卸载会把已核对的原安装编号传给引擎。两个平台都在引擎退出成功后回查登记。保留数据须读到同安装编号、同版本、已卸载的登记，有身份摘要且没有待恢复的数据库摘要。清空数据须确认登记已移除。缺失、不可读、类型错误、含重复字段或作用域不匹配的保留登记都会导致操作失败。可使用原操作编号重新查询部署日志。引擎退出后的核对失败不会撤销已执行的移除步骤。

在无安装残留的隔离 Windows 虚拟机内，可用管理员 Windows PowerShell 5.1 或 PowerShell 7.5 运行 `Tests/Deployment/WindowsLauncherRemovalAcceptance.ps1 -Bundle <解压后的发行目录> -Launcher <独立启动器路径> -ConfirmMachineChanges`。脚本使用当前 PowerShell 宿主启动安装器、独立启动器和回执查询进程。它会安装系统版、保留数据卸载、重装并清空本次安装。它核对两条白名单路径、重装前后的身份、终态事件、独立进程读取的回执和磁盘结果。部署日志保留在系统部署日志目录。

个人版在隔离虚拟机的普通权限桌面运行同一命令并加 `-Mode windowsUser`，不加 `-ExerciseTunnelWatch`。两次安装及两次卸载通常需要确认四次专属 Helper 的 UAC。个人版启动和健康检查按 UTF-8 读取 `runtime.json`，校验程序完整路径、进程 ID 和启动时间。普通进程以无 BOM 的 UTF-8 写入授权请求，提权进程读取后，脚本逐项比对白名单中的英文和中文路径，并检查个人启动项、服务和卸载协调器目录。仅在接续同一台机器上已保留卸载的个人版测试时才指定 `-RetainedTestId <原测试安装 ID>`。脚本检查安装登记及重装前后的身份，最后会清空该测试安装的数据。

Linux 系统维护在完成 sudo/su 认证后，以同一提权身份读取系统目录定位；定位目录仅 root 可进入时也能维护，不放宽目录权限。部署进程在受理后意外退出时写入失败终态，不能留下“正在执行部署动作”的运行中回执。2026-10-24 已通过路径提权选择、显式路径、异常退出及已有终态保留回归检查；Debian 13 普通 SSH 账号通过真实 su 认证读取 root 专属定位目录验证通过，未把此读取验证视为完整安装验收。

发布制品分为 `client` 与 `server` 两种包。`server` 包包含 Server、Guardian Agent、权限助手和平台部署引擎；Linux 包同时包含用户 launcher。两种模式共用服务端包，由显式安装选项决定模式。用户模式仅部署 Server、同 UID Guardian 和用户 launcher，不安装权限助手、sudoers 或系统服务；`client` 包只包含桌面 Client。

Guardian 是可选部署组件，发布包仍携带同版本文件。首次向导可取消“安装进程守护”；之后在服务器中心的“组件”页选择并应用即可补装或移除，定义与日志保留。Windows 个人模式不支持 Guardian。升级、普通修复和回滚继承安装记录的 `guardianEnabled`，不会自动补装未选择的组件。

“安装设置”可修改监听端口和本机 / 局域网访问，现有 TLS 身份与文件权限保持不变。独立 `configure` 动作使用已安装版本，无需重新下载包；应用失败尝试恢复原监听与组件选择，恢复失败保留失败回执。端口变更不自动移动防火墙规则，可按新监听端口显式执行防火墙修复。

命令行：Windows 首次安装使用 `-GuardianEnabled false`；Linux System 使用 `--guardian-enabled false`；Linux User 使用 `relaxkon install --guardian-enabled false --bundle PATH`。系统模式后续配置使用 `-Action configure` / `--action configure`，配合端口、网络和 Guardian 选择；Linux User 使用 `relaxkon configure --port PORT --network loopback|lan --guardian-enabled true|false`。客户端通过固定启动器校验安装 ID、确认和独占锁。详细规则见 [安装管理设计](../docs/platform/RelaxKonOS.InstallationManagement.Design.md)。

引导安装器会先把三个组件的完整 publish 输出复制到持久安装目录（Windows 默认 `C:\Program Files\RelaxKonOS`，Linux 默认 `/opt/relaxkonos`）；服务绝不会指向临时下载目录或离线介质。Linux System Mode 把每个版本及其配套部署引擎发布到独立的 `versions/<版本>` 目录，完整复制成功后才停止服务并用 `current` 符号链接原子切换，因此升级不会把新版覆盖到在用的版本目录；失败回滚也始终使用目标版本自己的部署引擎。

## 发布包布局

PowerShell 构建 Linux ZIP 使用 Python 3.8 或更新版本写入 Unix 文件权限。解包后，客户端与服务端入口、ModuleHost 和部署脚本可直接执行。

服务端发行会生成同级 `RelaxKonOS-<version>-<runtime>-application-deployments-module-publish/`，其中的执行程序集与该轮 Server ZIP 内随附程序集一致。发布独立模块时，以该目录执行 `modules pack-package`，声明 `server.application-deployments` 能力，再发布签名归档及目录。

在 PowerShell 构建中添加 `-ExternalModules application-deployments,git,docker`（需要 Python 3），或在 Bash 的 `server` / `all` 参数后添加 `application-deployments,git,docker`，可生成省去所选随附程序集的 Server ZIP。可选模块为 `application-deployments`、`git`、`docker`、`certificates`、`webserver`、`proxy`、`firewall`、`tailscale`、`tunnels`、`system-performance`、`terminal`，以及仅适用于 Linux 的 `database`。选择 `certificates` 时须同时选择依赖它的 `webserver`。每个所选模块的签名输入保留在同级目录。Certificates 的签名输入同时包含 ACME 执行依赖。WebServer 的签名清单须声明 Certificates 的版本范围。随包的 `ModuleManagement:DefaultDisabledModules` 将所选模块排除在默认启用集合之外。使用 `deployment` 权限时，安装签名包后通过 `Modules:<模块名>:Enabled=true` 启用并重启，模块名为 `ApplicationDeployments`、`Git`、`Docker`、`Certificates`、`Webserver`、`Proxy`、`Firewall`、`Tailscale`、`Tunnels`、`SystemPerformance`、`Terminal` 或 `Database`。使用 `managed` 权限时，默认值只用于初始化，之后通过组件中心的模块管理操作启用。在 Linux System Mode 外置 Proxy 时，启动前应运行生产 Helper 并确保 systemd 可检查 Mihomo 服务归属。归属不可验证或存在未决责任时，现有启动保护会阻止启动。外置 Docker 管理模块时，应用部署仍通过 Core 的 Engine 传输访问 Docker。切换已有实例到精简布局前，应先停用所选模块或安装独立签名包。验证变体时使用独立版本标记或输出目录，以区分同名的默认发行包。

Linux x64 和 ARM64 的 `server` 和 `all` 发行构建会在输出目录生成同级的 `RelaxKonOS-<version>-<runtime>-database-module-publish/`。该目录是独立 Databases 观察模块的签名输入，位于 Server ZIP 和发行清单之外。发布时使用 [模块打包命令](../docs/architecture/RelaxKonOS.ServerModulePackage.Format.md#离线打包命令) 为目标 RID 制作 `relaxkonos.database` 的 `.rkmodule` 和签名目录。发行脚本本身无需模块签名密钥。

Linux System Mode 的精简发行可把 `database` 加入外置模块列表。此选项移除随附数据库观察程序集并默认停用 Databases。启动前由生产 Helper 核对未决数据库责任。安装独立签名观察包后即可通过模块管理启用。凭据密文、安装台账及自动备份调度继续使用宿主权限和生命周期。

Windows 与 Linux 均可把 `system-performance` 加入外置模块列表。此选项移除随附原始性能数据源并默认停用 System Performance。安装目标 RID 的签名包并启用后，Core 继续管理采样历史和推送。

```text
manifest.json
deployment/verify-release-inventory.py
payload/windows/{server,guardian,privileged-helper}/...
payload/linux/{server,guardian,privileged-helper}/...
deployment/windows/Install-RelaxKonOSServices.ps1
deployment/linux/install-relaxkonos-services.sh
```

`manifest.json` 和下载描述文件使用 `schemaVersion: 1`，并明确标记 `packageKind`（`client` 或 `server`）；示例见 [release-manifest.example.json](./release-manifest.example.json)。

JSON 清单是唯一的逐文件清单，列出包内除 `manifest.json` 外每个文件的长度和 SHA-256；Linux System Mode 安装器与 User Mode launcher 用 Python 3 重算摘要并精确比对文件集合，拒绝缺失、额外、重复或不安全路径，不再依赖独立的 `manifest.sha256`。

线上安装由发布页同时提供 ZIP 的 SHA-256，安装器在解压前检查它。服务器中心按来源处理：官网包在服务器下载并核对官方 ZIP 摘要及逐文件清单；用户选择的本地或服务器 ZIP 不要求官方摘要、不计算逐文件摘要，仍检查包类型、RID、必要文件、版本和安全解压布局。当前发布包不要求签名密钥，也不生成签名伴随文件。

System Mode 升级、普通修复和回滚默认沿用已安装的 TLS 证书及密码，保留客户端信任的证书身份。只有修复时显式要求重新生成自签证书，或提供新的自有 PFX，才替换证书；升级不隐式生成新证书。

发布前可用仓库内的检查工具复核服务器 ZIP：

```powershell
dotnet run --project ./deployment/packaging/RelaxKonOS.ReleaseVerifier -- verify ./artifacts/RelaxKonOS-0.1.0-win-x64-server.zip server win-x64
```

服务器中心部署脚本随客户端内置：桌面使用嵌入资源，Android 使用 APK assets。源码按职责维护在 `launcher/src/`，客户端构建和发布打包按清单合并成单个脚本，目标主机不需要源码模块；维护和验证方式见 [部署入口源码说明](launcher/README.md)。无需放置外部 `launcher/`、设置发布目录环境变量或准备目标 RID 的 `release-verifier`。Windows 使用系统 PowerShell/.NET，Linux 使用 Bash 和 Python 3 完成严格 JSON 解析及安全 ZIP 解压。

Linux 系统模式在未上传新发布包的维护操作中，从 `/opt/relaxkonos/current/deployment/bootstrap/` 读取当前版本的安装和卸载引擎。桌面端必须同时核对操作终态回执及随后读取的宿主状态：失败回执显示实际失败原因；卸载只有在操作成功且状态确认 `installed=false` 时显示成功，保留数据不等于仍然安装。

Linux 系统版自动启动同时启用 `relaxkonos-certificate-renewal.timer`。停服时的续期前提与暂停办法见[证书管理器](../docs/applications/RelaxKonOS.CertificateManager.md#linux-系统版停服期间续期)。同时启用 `relaxkonos-postgresql-backup.timer`，每 5 分钟检查[已授权的 PostgreSQL 计划](../docs/applications/RelaxKonOS.DatabaseManager.Design.md#42-自动停机恢复点与保留策略)。两项任务和 Core 共用独占锁。升级和卸载会拒绝中断正在运行的离线服务。

<a id="linux-watch-policy"></a>
### Linux 系统版监测设置的保留范围

在 `/etc/relaxkonos/server.env` 中每行写一个 `EventAlerts__` 设置，文件保持 root 所有、权限 0600。配置、升级、修复和回滚会保留事件中心总开关、Docker 探测开关和目标、采样参数、FRPC 定义和服务 ID。布尔值使用小写 `true` 或 `false`。Docker 和隧道采样间隔为 5 至 60 秒，Docker 停止确认次数为 2 至 10。容器与网络 ID 是 64 位小写十六进制，镜像 ID 还需 `sha256:` 前缀。卷名长 2 至 255 位，以英文字母或数字开头，其余只允许英文字母、数字及 `_.-`。隧道两个 ID 同时设置，使用带连字符的非零 UUID。

不使用引号、跨行值、重复键或自选 Docker 地址。引导程序会检查目标和适用的回退安装器。遇到不能保留当前策略的版本，部署会在停服前拒绝切换。设置为 false 的开关也保留。安装器重新计算数据库路径，不会把任意附加环境变量复制给服务。外部恢复密钥和入站恢复策略继续按各自的独立配置管理。

卸载程序并保留数据时，保留的身份文件只含原有三项平台身份。重装后需要重新选择主动监测目标。监测参数没有写入身份备份。此规则只涉及安装器管理的 `server.env`，不删除独立的管理员配置。

Linux 系统版可按需启用 `EventAlerts__DockerContainerListProbeEnabled=true`、`EventAlerts__DockerImageListProbeEnabled=true`、`EventAlerts__DockerNetworkListProbeEnabled=true`、`EventAlerts__DockerVolumeListProbeEnabled=true`，容器、镜像、网络、卷分别采样，默认均关闭。修改后同时更新 Core 与独立进程的服务环境。

Linux 系统版随自动启动选项管理 `relaxkonos-docker-watch.service`。它以 Server 服务账户运行 `docker-watch-worker`，使用私有网络和本机 Helper，在 Core 停止时继续[采集 Docker 服务状态](../docs/applications/RelaxKonOS.EventAlertCenter.md#84-docker)。默认被动监测不连接 Docker 套接字。管理员可按需启用 `EventAlerts__DockerPingProbeEnabled`（存活检查）、`EventAlerts__DockerApiProbeEnabled`（引擎信息）、`EventAlerts__DockerVersionProbeEnabled`（版本）、`EventAlerts__DockerInventoryProbeEnabled`（资源清单）和 `EventAlerts__DockerNetworkInspectProbeEnabled`（内置网络详情）。这些主动检查均默认关闭，要求服务账户已有本机套接字读取权限。若希望在线和停服期间采用相同配置，修改共用的 `server.env` 后重启两个服务。启用前请评估套接字激活竞态和清单开销。停用 Docker 模块后停止采样。卸载前核对单元路径、启动命令和覆盖配置，先停独立监测，再停 Core。保留数据和清空数据都会移除该单元。回退到不包含此命令的发布包时停用并移除受管单元。

Linux 系统版的 `relaxkonos-proxy-expiry.service` 和 Windows 系统版的 `RelaxKonOSProxyExpiry` 随安装、升级与卸载管理，单独停止 Server 不会停止凭据到期检查。Windows 使用 LocalService、单独的服务 SID 和专用 Helper 管道。Linux 和 Windows 系统版卸载前均检查受管 sing-box 服务注册，存在时保留数据和清空数据均被阻断，避免失去凭据到期检查。个人版不接管系统服务。

Linux 系统版固定路径 `/var/lib/relaxkonos/proxy-server` 在删除运行时文件后可能仅剩 `state/instance.lock`。平台清空逐阶段复核目录和锁的身份，要求两个目录均归 root 所有且组和其他用户无写权限，锁须为 root 所有、权限 0600、单链接的空普通文件，且可以独占加锁。最终只解除该文件的链接并移除空目录。其他内容、额外链接、仍在使用的锁、非固定路径或仍注册的服务均会阻止清空。桌面预览只查元数据，锁占用由卸载器实测。

Windows 系统版的安装与卸载会对照当前安装记录核对七类服务。即使两个进程都指向同一份 RelaxKonOS.Server.exe，也必须分别符合该服务的任务命令或监听地址。安装后核对运行账户及开机方式。卸载前先验证核验脚本摘要，再检查现有注册、进程路径、完整命令及运行账户。已停止的服务应没有进程。若出现不一致，先核实实际注册和安装记录，不能只凭 HTTP 健康状态继续操作。参见[服务核验与实测范围](../docs/platform/RelaxKonOS.InstallationManagement.Design.md#windows-运行版本核验)。

Windows 系统版卸载在停止每个需移除的运行中服务前核对服务登记，并取得原进程句柄。复查登记与 PID 后才请求停服。服务控制管理器报告已停止后，卸载器最多再等待原进程 30 秒。进程未退出、归属不符或状态无法核实时中止后续移除。请先核对服务与回执，避免在进程尚未退出时删除程序文件。该检查不能排除其他进程占用文件。

Windows 系统版卸载在冻结写入时暂时禁用本次要停止的服务，防止[已排队的故障恢复](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-changeserviceconfig2w)再次启动它们。选择组件清理时，Helper 保留到完成清理核验才冻结。保留的 Guardian 和独立组件不参与冻结。正常报错退出时只对本次更改且注册信息仍匹配的服务恢复原启动方式，不主动拉起服务。若卸载进程被强制终止，尚未删除的服务可能保持禁用。核对安装身份后可重新执行卸载，或用原安装包修复并核对启动方式。

默认系统卸载保留组件的二进制、配置、托管标记、数据库、共享所有权记录和 Guardian 定义。Windows Nginx、Mihomo、FRP 使用独立 SCM 服务；Linux FRP 使用独立 systemd unit。卸载 Server/Guardian/Helper 不停止这些独立组件，原路径重装按持久化托管记录和实际服务状态恢复管理。

清空平台数据前，四种安装模式都检查主库中的 SMB 终态回执，系统版 SMB 组件检查也核对同一份日志。仅把待处理位改为 0 不能结案。旧终态缺少当前校验值时须保留数据和服务密钥，勿删除操作记录。详见 [SMB 日志格式与核验边界](../docs/services/file-services/RelaxKonOS.FileServices.Smb.Operations.md)。

Linux Mihomo 保留 systemd 策略和 `/etc/relaxkonos/proxy/`，重装不擅自启动或重启组件。Nginx 和 SMB 的系统服务、配置与共享保持原状。独立于平台数据目录的 Nginx 站点和 Squid 配置在平台清空后仍由原服务使用。可在隔离 Ubuntu 上用[系统版私有启动脚本](../Tests/Deployment/linux_system_guardian_boot.sh)的 `--native-services`（系统版）或 `--native-services-user`（普通用户运行个人版）场景核对保留、清空与重装期间的直连和代理访问。卸载时可以保留平台数据，也可以显式请求清空。平台数据与第三方组件分开选择。

保留数据卸载把系统部署配置存入数据根的受保护 `deployment/` 目录，原路径重装复用其中的 JWT 密钥、审计实例标识和审计签名密钥。Windows 删除程序目录前显式断开指向持久化 Server 数据的 junction。数据保护密钥仍由原服务账户的宿主 Data Protection 提供者保管；不要删除或更换服务账户及其密钥目录。组件现有状态查询核对实际运行时、Nginx 托管标记和 SMB 所有权，保留记录不代表进程仍在运行。Mihomo 和 Nginx 的固定宿主路径是特权操作契约的一部分，不随自定义通用数据根移动。

### 随卸载删除当前账号的浏览历史

桌面 Browser 1.0.11 的控制端通过[历史卸载评审](../docs/applications/RelaxKonOS.Browser.md#卸载时删除本账号的历史)签发单独的授权。Linux 系统版和个人版使用 `--history-authorization "$historyApproval"`，Windows 两种模式使用 `-HistoryAuthorization $historyApproval`。请勿把授权码写入日志或脚本。

可以单独传入历史授权，也可同时传入书签授权。第 6 阶段先处理书签，再处理历史。每项单独提交和记录回执。即使选择保留平台数据，也会删除明确授权的记录。清空平台时，其他账号的记录仍会阻止清空。失败后核对 `ProcessExplicitBusinessData` 中的 `browser.history` 和 `browser.bookmarks`，已提交的项不会回滚。处理剩余项需重启服务重新评审，不能与续跑参数共用。

<a id="bookmark-uninstall"></a>

### 随卸载删除当前账号的书签

Windows 个人版专属 Helper 的 `helper.json` 从创建临时文件时起即禁止继承，管理员组拥有文件，SYSTEM 和管理员组可完全控制，安装用户仅有读取权。重装和移除前检查原件是否只读、被占用或有多个硬链接。移除时在停服务前复核摘要，保留该文件的删除句柄，程序清理成功后才标记删除。重装发布新配置失败时须核实原件，发布后出错则在候选摘要匹配时恢复原始字节。配置不明时先检查服务、配置和程序目录，不能仅凭配置存在判定已恢复。

Windows 个人版移除专属 Helper 时只清理受保护的 `payload`、`payload.previous`、`module-host` 和 `helper.json`。保留数据和清空平台数据均保留 `%ProgramFiles%\RelaxKonOS-Personal\<SID>` 下的 `webserver`、`runtimes` 与其他同级内容。仅当目录为空时删除 SID 目录。程序子树内发现重解析点时拒绝清理。保留目录不表示 Helper 仍在运行，须按服务、程序与配置分别核实。

在无 RelaxKonOS 服务的隔离 Windows 11 虚拟机，用管理员 PowerShell 7.5 或更高版本运行 [专属 Helper 文件保留验收](../Tests/Deployment/WindowsPersonalHelperAcceptance.ps1) 的 `-Bundle <已核对摘要的整包解压根目录> -ConfirmMachineChanges`。脚本创建一次性本地普通账号和配置目录，在该 SID 下安装实际服务，检查文件权限和配置占用时拒绝重装、移除，验证解除占用后重装和无效监听地址触发的旧配置恢复。两轮移除都核对保留文件，最后清理测试样本和账号。它直接调用已提权的脚本，不覆盖桌面 UAC 或 Server 停服。

Linux 系统版的 Nginx 存储初始化可在测试机以 root 运行 `python3 Tests/Deployment/linux_nginx_storage_checks.py`。它读取安装器的实际初始化逻辑，在私有临时目录使用系统的 nobody 账号编号检查权限、重装和归属变更，不安装服务或调用包管理器。 追加 `--harness <已核对摘要的 Linux 自包含 RelaxKonOS.Server.Tests 路径>` 可复验 Helper 清单，测试使用模拟包回调，独立核对凭据权限和保留内容，再以非特权账号复验部分删除及两种回执中断。该账号需能遍历测试程序目录并读取和运行已核对的程序。

如需加验 Windows 个人版 Nginx 保留目录，先在仓库运行 `dotnet publish Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests -r win-x64 -c Release --self-contained true -o <测试程序目录>`。在同一台干净虚拟机核对整包、测试程序及两个验收脚本的摘要，将 [Nginx 验收脚本](../Tests/Deployment/WindowsPersonalNginxAcceptance.ps1) 和官方 `nginx-1.30.6.zip`（SHA-256 `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e`）与专属 Helper 验收脚本放在同一目录。确认没有 Nginx 服务或进程，再为上面的命令追加 `-NginxOwnerHarness <测试程序目录>`。

测试程序在管理员进程内使用临时普通账号令牌访问文件和管道，固定的提权程序从该账号的受保护安装目录运行。验收包括实际安装和移除、回环 HTTP 重载及原操作回查、同名同正文的两张临时测试证书往返换绑（换绑前旧回执失效且流量仍用上次证书，换绑及回查后均使用新握手核对 SNI、指纹及正文）、同一证书库 ID 原路径换证后旧操作查询和重放均拒绝、占用私钥时拒绝确认并在释放后按原号复核、普通账号无法读取受保护的重载证明、操作号或配置或工作进程不匹配时拒绝确认、清单被改动时拒绝、管理员进程分别持有可读但禁止共享删除的 MIME 表和目录证明时拒绝及释放后接受、首次回执提交失败、换身份拒绝和原身份重新确认。它使用单独的 SQLite 样本和模拟的业务授权检查，不覆盖实际卸载授权签发、非提权桌面进程或 UAC。

Windows 个人版在交接业务授权时，由卸载引擎核对运行记录中的可执行文件和启动时间，保留进程句柄后通知当前用户的 Server 正常退出。30 秒内未确认退出码为 0 时，保留运行记录并中止后续步骤。再次操作前先核对运行状态和删除回执。

在隔离的 Windows x64 虚拟机上，可以用 PowerShell 7.5 或更高版本运行 [个人版跨进程测试](../Tests/Deployment/WindowsPersonalBrowserHandoffChecks.ps1)。用 `-Bundle` 指向解压后的 Windows Server 包根目录，`-Bin` 指向同一代码版本的 Server.Tests Release 输出目录。测试用临时主库和三份加密备份，分别用 PowerShell 7 和 Windows PowerShell 发出停服信号。核对书签、历史和两份定义备份的回执顺序、剩余密文及授权重放。测试替代了机器级操作，仍须在非提权桌面另验个人版安装、专属 Helper 和重装。

先由该账号的当前控制端按[浏览器卸载评审](../docs/applications/RelaxKonOS.Browser.md#在平台卸载时删除本账号书签)单独授权。短期 `authorizationId` 只传给本机卸载引擎，避免写入脚本、历史或日志。直接调用引擎时使用以下选项。

| 模式 | 追加参数 |
| --- | --- |
| Linux 系统版 `uninstall-relaxkonos.sh`、个人版 `relaxkon uninstall` | `--bookmark-authorization "$approval"` |
| Windows 系统版、个人版 `Uninstall-RelaxKonOS.ps1` | `-BookmarkAuthorization $approval` |

保留平台数据时，这项操作也会删除获批书签。未提供参数时不会删除书签。清空平台数据还须通过其他业务数据及所有台账的检查。卸载第 6 阶段提交后，即使后续移除程序失败，书签也已删除。核对 `ProcessExplicitBusinessData` 的 `browser.bookmarks` 行。保留平台数据时还可在重装后查询该账号的书签回执。授权不可用于 `--resume-plan` 或 `-ResumePlan`。桌面浏览器 1.0.11 可从书签侧栏的列表菜单获取授权码。图形卸载入口尚未提供传入此码的选项。

Windows 个人版带此授权时，从原账号和桌面会话执行。引擎核对进程路径、PID 和创建时间后请求正常停服，等待最多 30 秒。等待超时或停止信号不可用时终止计划，不会强制结束进程来完成授权。系统版由服务管理器请求停服。Core 在请求处理结束后、报告已停止前封存授权，停服取消时不交接。

### 随卸载删除指定代理记录

Linux 系统版、Windows 系统版和 Windows 个人版可组合删除已授权的代理档案和订阅。可在桌面代理管理器 1.0.1 的订阅页使用“卸载时删除…”，也可从 [Android 代理管理器](../Client/RelaxKonOS.Client.Android/docs/features/Proxy.md#平台卸载授权) 选择记录，或按[代理逐条授权流程](../docs/applications/RelaxKonOS.ProxyManager.Design.md#平台卸载时删除指定代理记录)取得短期授权码。Linux 系统版追加 `--proxy-authorizations "$codes"`，两种 Windows 安装均追加 `-ProxyAuthorizations $codes`。用英文逗号连接 1 至 16 个互异目标的授权码，不加空格。只在可信主机上使用，注意进程参数可能对本机其他账号可见。避免在日志、脚本和命令历史中保存授权码。

可以同时提供书签和历史授权。引擎先删除获批的书签和历史，再依次处理代理记录。即使选择保留平台数据，已授权并提交的记录也会永久删除。清空平台数据时，遗漏任何保留项都会阻止清空。核对 `ProcessExplicitBusinessData` 的 `proxy.profiles.<记录ID>` 和 `proxy.subscriptions.<记录ID>` 行，ID 为 32 位小写十六进制。后续失败不会回滚已提交项。需要重启服务重试时，应重新核对剩余记录并授权。

### 随卸载删除 Git 构建凭据或历史

按[构建记录与卸载授权](../docs/applications/RelaxKonOS.GitClient.md#构建记录与卸载授权)逐项评审和确认。Linux 系统版和个人版使用 `--git-authorizations LIST`，Windows 两种模式使用 `-GitAuthorizations LIST`。用半角逗号连接凭据与历史的授权码，保留选择顺序。仅适用于保留平台数据的新卸载计划。重装后分别按计划号查回执。请勿将授权码写入日志或工单。

### 随卸载删除指定隧道记录

Linux 系统版使用 `--tunnel-authorizations "$codes"`，两种 Windows 安装均使用 `-TunnelAuthorizations $codes`。在桌面隧道管理器或 [Android 隧道详情](../Client/RelaxKonOS.Client.Android/docs/features/Tunnels.md#在-server-卸载时删除一条记录)中选择“卸载时删除…”，确认后显示整串授权码。保持窗口打开直到交接完成。也可以通过[隧道管理接口](../docs/applications/RelaxKonOS.FRP_Integration.Implementation.md#平台卸载时处理隧道记录)逐项授权。用英文逗号连接同一主机的授权码，避免写入文件、历史记录或日志。仅在可信的本机使用，其他具备权限的用户可能看到进程参数。

两种系统版按书签、浏览历史、Git 构建记录、出站代理、隧道、定义备份、Compose 项目源文件、模板实例、证书、入站目标、Nginx 保留目录的顺序执行。Windows 个人版跳过入站目标。Linux 个人版只支持前三类。书签和浏览历史各占一项，其余类别合计最多 16 项。Git 构建记录、出站代理、隧道、定义备份、Compose 源文件和证书各自按传入顺序逐项提交。同一记录不能重复选择。核对 `tunnels.definitions.<记录ID>` 和 `tunnels.profiles.<记录ID>`，记录 ID 是 32 位小写十六进制。保留数据时也会删除明确选择的记录。含定义的档案不能与其定义一并删除。未选档案、定义、令牌或绑定仍会阻止清空。清空前先处理保留项，重新读取档案并授权。

### 随卸载销毁一个已保留的模板实例

在应用部署窗口完成[实例卸载授权](../docs/applications/RelaxKonOS.ApplicationDeployment.Design.md#整机卸载中的实例销毁)，保留窗口到交接结束。Linux 系统版使用 `--deployment-authorization "$code"`，Windows 系统版和个人版使用 `-DeploymentAuthorization $code`。仅在可信本机交接，避免记录授权码。此操作要求保留平台数据，不能与旧计划续跑组合。核对第 6 阶段目标 `application-deployments.instances.<实例ID>`，ID 为 32 位小写十六进制。实例定义和加密秘密将被销毁，Docker 命名卷、独立备份及其他实例会保留。

部署和操作台账须同目录。秘密台账可保留在此处，或通过 `ApplicationDeployments:SecretDirectory` 使用预建的独立绝对路径。自定义部署根和独立秘密根都须在 Server 数据目录下并已登记，两个目录不能互相包含。Linux 独立秘密根权限须为 `0700`。卸载器不接收路径。预检拒绝时请核对原登记和实际目录，避免复制台账到默认位置。重装后使用原安装身份、密钥与相同的部署根和秘密根配置查询回执。

### 清空平台数据和选择组件

`--remove-data` / `-RemoveData` 仅请求删除平台数据。Windows 数据根下的 `webserver` 或 Linux 的 `webserver/nginx` 有内容时以 `webserver.nginx` 阻止清空。主机迁移 44 起，Server 启动时还会登记平台数据根内的自定义 Nginx 存储目录。恢复默认配置或保留重装后，已登记目录仍须核实，非空时须先独立移交站点。升级前已经停用且从未登记的目录须人工核对。即使选择移除组件也先保留数据，核实[受管 Nginx](../docs/applications/RelaxKonOS.WebServerManager.Design.md#平台清空与受管-nginx)和业务文件后再处理清空。隧道配置、定义、凭据、独立实例绑定和平台内的 FRP 配置、恢复材料或运行目录内容均阻止清空。未决 FRPC 发布或不完整的独立实例台账也阻止显式移除 FRP。可保留数据卸载平台，待恢复原发布后重新核对。Windows 仍需同时指定 `-ConfirmRemoveData`。四种模式的离线检查均要求 SQLite 清空检查涉及的台账是普通表，订阅草稿不得残留操作号、身份、前序身份、下载时间或撤销标记。未单独授权删除的书签、订阅定义及默认 application-deployments 目录下的任何内容都会阻止清空，任一项存在时请选择保留数据卸载。停服建立基准后，即使默认部署目录、证书材料目录或 Compose 的 managed、preview 目录仍为空，替换目录也会导致本次清空停止。应核实更改来源后重新检查，已删除的程序不会自动恢复。Windows 数据目录内存在受保护的入站状态、暂存文件、授权头或归属待核实的 managed-mihomo 目录时，会阻止清空。

Linux 系统版清空时，卸载脚本还会单独检查 `/etc/relaxkonos/proxy`。只要保留了 `proxy-server.head` 或同名前缀的临时、封存文件，即使数据目录检查通过也会报告 `proxy.inbound` 并保留安装身份。该目录属于组件，平台卸载不删除其中的文件。请保留数据卸载并核对[原安装的入站账本和授权头](../docs/applications/RelaxKonOS.ProxyServer.Design.md)，不要删除残留文件来绕过检查。

`--remove-components` / `-RemoveComponents` 单独指定要清理的组件。系统版选择 `smb` 时，即便保留数据也核对程序根和数据根。共享重叠报告 `deployment.smb_path_in_use`，引用无法核实报告 `deployment.smb_references_unknown`。Windows 和 Linux 系统版仅在能够证明没有归属本安装的共享时通过此步骤。发现归属记录或无法核实时，在停服前拒绝整个选择。其余选择按 Nginx、FRP、Mihomo 的顺序处理。进入清理时停 Server 和 Guardian，保留 Helper，Windows 使用安装记录指定版本的 Server 执行本地维护。发现 Mihomo 运行记录、受管目录或引擎目录嵌套在待清空数据根下时，停服前阻断。显式选择 Mihomo 也不能解除此限制。维护进程仅检查残留，受管运行时应先在组件中心核实归属。

受管理 Nginx 使用已有卸载器。Windows 显式移除后保留 `webserver/nginx-retained-*` 下的站点和配置。Linux 移除受管包后只清除核实过的归属标记。两端都需单独核对保留文件。系统 Nginx 的集成锚点和共享路径需要独立核查。平台不卸载宿主 SMB/Samba。Linux 系统版在运行中的 smbd 使用独立挂载命名空间时，还会比较两边的共享及其下级挂载、静态配置、usershares、服务程序和卸载范围。相关视图不一致、无法读取或不能排除中间符号链接改向时返回 `deployment.smb_references_unknown`。详见 [Samba 卸载诊断](../docs/services/file-services/RelaxKonOS.FileServices.Smb.Administrator.md#故障诊断与卸载)。即使未选择 SMB，系统版也会核对本机共享引用。清空前须另外核实各共享的实际路径，先迁出位于待删除数据根内的共享数据。个人 Windows 安装仅清理本安装的组件，跳过系统 SMB 与其他 Nginx 实例。

Linux 系统版清空数据前检查安装数据根和其 server 子目录下的 postgresql-control 与 mysql-control。控制目录包含实例、授权、备份或其他文件时，即使没有数据库内容目录，也会阻止清空。仅允许空目录或单个空闲、零字节、root 所有且无其他硬链接的普通 lock 文件。实际卸载器检查文件锁，SSH 预览只检查目录和文件元数据，不能证明执行时没有并发任务。 需要保留这些记录时使用保留数据卸载。

Linux 系统版和 Windows 两种模式在停服前确认组件选择。私有协调命令的最后一个参数为按 smb、nginx、frp、mihomo 排序的逗号分隔清单，未选组件时传 `none`，Linux 个人版只接受 `none`。卸载器核对计划中的相同选择，先停写、复核修订与保留条件，再请求维护进程处理整个批次。平台回执的 `ProcessExplicitComponents` 和 `VerifyComponentReceipts` 使用相同的 `batch.<清单>` 目标。批次内已完成、失败与未处理的项目分别查看组件回执。明确清空数据时，调用组件维护前也要重新核对停服后的数据修订。

任何组件清理失败、标记损坏、共享外部修改、Server 无法停止或维护入口缺失，都中止卸载并保留程序、Helper 和数据。失败前已完成的清理不会回滚，停止的 Server 也不会自动重启；修复冲突后可重试卸载，或手动启动 Server 继续维护。清理回执保存在 `server/deployment/component-cleanup.json`；完整回执与未决标记共用本次操作号。维护进程在每个组件执行前后、发布下一步回执前和解除未决标记前，重新核对本次意图和已写入回执的目录身份、文件身份、单链接和完整字节。文件被同内容副本替换也会中止。中断后保留现场供人工核实，不自动重放。全部成功后，维护进程输出唯一一行 `cleanup-ok <SHA-256>` 作为完成凭据。卸载器核对回执原始字节、非空操作号、组件顺序和逐项结果，缺失、重复或错配均停止，不能复用上次同一清单的成功回执。写入或替换归档失败时，卸载器尝试移除本次创建的临时副本，保留原始组件回执。进程被强制终止时仍需核对临时文件。校验通过后将已核对的同一份字节原子写入 Linux `/var/lib/relaxkonos-deployment/component-cleanup.json` 或 Windows `%ProgramData%\RelaxKonOS-Deployment\component-cleanup.json`（个人安装使用 `%LOCALAPPDATA%`），之后移除程序，并按原选择决定是否清空平台数据。

组件清理的最终回执包含 Execution，记录计划号、修订号、已完成、失败和未执行的阶段。卸载器只接受同一操作号、同一有序组件清单的完整回执。前三步是 FreezeConflictingWrites、ReverifyPlanRevision、VerifyRetainedIndependence。此后每项组件都必须依次出现 ProcessExplicitComponents 和 VerifyComponentReceipts。缺少阶段、顺序错乱、使用已跳过状态或混入其他目标都会阻止归档和卸载。组件计划不能隐式删除程序、业务数据或独立执行器。Windows 可运行 Tests/Deployment/ComponentReceiptChecks.ps1 单独验证回执解析。

部署行为验证可在支持用户命名空间且安装 bubblewrap 的 Linux 上运行 `python3 Tests/Deployment/retained_component_checks.py` 和 Windows 下的 `Tests/Deployment/RetainedWindowsComponentChecks.ps1`、`Tests/Deployment/ManagedWindowsCleanupChecks.ps1`；清理中止及回执验证使用 Server 测试工程的 `--managed-component-cleanup-only`。

128 版起，平台清空会保留证书管理器的业务状态。若 server/managed-certificates 有任何条目、目录类型或访问权限无法核实，或主机数据库仍保存证书、ACME 账户、部署记录，则拒绝清空。请选择保留数据，核对证书、账户私钥和使用方后再单独处理。不要通过删除账本绕过预检。空目录和单独的 server/certificates/bootstrap.pfx 不触发此项。桌面预览检查目录但不打开数据库，最终以卸载器检查为准。

93 版起，仅清空平台数据也必须通过模块事务检查。四种安装模式都用已登记的 Server 数据目录执行 `check-data-purge`。未完成的模块或包操作、未确认的启动、缺失或无法核实的模块状态都会阻止清空。保留数据且不清理组件时不触发此项检查。

清空预检通过时，已登记的 Server 返回 0 和单行 `purge-check-ok`。242 版拒绝时返回 66，输出一行 `purge-blocked`，后接按字典序排列、以空格分隔的阻断项。四种安装模式均在停服前显示这些标识。未获得有效通过结果时保留数据。出现 `Purge check failed` 时先核对当前安装的 Server 是否能够运行并返回规范结果。

| 阻断项示例 | 操作建议 |
| --- | --- |
| `unresolved=platform.modules` | 检查 Core 启动故障、模块或包操作回执。若启动因账号归属检查失败，先用 `auth preflight` 核对身份。恢复正常启动后再检查，保留原始启动标记。 |
| `unresolved=platform.database` | 检查库和台账完整性及各应用的未决操作，按对应领域的恢复流程结案。 |
| `retained=firewall.responsibilities` | 请保留数据卸载。防火墙规则归属或引用记录仍在，已完成的操作回执不能授权销毁这些记录。不要手工删表或据此删除系统规则。参见[防火墙归属说明](../docs/applications/RelaxKonOS.Firewall.md#自动规则归属与引用)。 |
| `retained=browser.history` | 可保留数据卸载。清空平台前，各账号需在浏览器的历史菜单中分别评审并确认清空。关闭历史记录可防止再次写入。书签备份不包含历史。 |
| `retained=browser.bookmarks` | 可保留数据卸载。确需清空时，各账号先导出需保留的书签，再由该账号的当前控制端评审并确认清空。 |
| `retained=proxy.subscriptions`、`retained=application-deployments.state` | 先在对应应用核对订阅、部署及其备份。保留这些资源时选择保留平台数据。 |

同时出现多个阻断项时逐项处理再运行预检。检查过程中若无法继续读取，仍可能有其他未列出的阻断项。通过预检后，协调器仍会在停服及删除前复核。

清空预检还会在登记的 Server 数据目录只读核对 certificate-operations.json、certificate-renewal-runs.json 和 webserver-operations.json。未完成的续期扫描、缺失关联的续期操作、待部署证书、未决撤销、原生站点恢复和待清理的服务回执都会阻止清空。先在原安装核对相应业务回执并完成恢复。检查不启动扫描，不触发重载，也不删除记录。

清空预检要求规范且不经过符号链接或重解析点的 Server 数据根。读取前后核对目录、主数据库、现有 WAL、共享内存和回滚日志、模块状态与宿主锁、可选模块包操作文件的文件系统身份。多重硬链接、同名替换、必需文件缺失或可选文件在两次检查间出现或消失时拒绝清空。请先检查实际路径、占用进程和未决操作，勿直接删除日志或锁文件。该检查不会冻结并发写入。

显式组件清理在停服前运行 `--contentRoot <Server目录> --maintenance=check-component-state --maintenanceDataRoot <安装数据根> --maintenanceComponents <有序组件清单>`。不接受省略数据根或清单的旧调用。预检只读核对现有模块目录、状态、启动标记和模块包操作，不启动网络服务、不创建缺失状态、不改写权限。恢复模式、未结束的操作或未完成启动均阻止组件清理。包含 Mihomo 时还要核对固定运行时根和安装数据根，存在残留、链接或无法验证时阻止整个选择。Windows 和 Linux 系统版选择 `smb` 时还会核对现有主库的版本、共享操作和 Windows 两张台账。只有无未决操作且无 Windows 归属或安全记录时才输出 `component-check-ok smb-ledgers-empty`。此时通用确认行无效。其他清单通过预检后输出 `component-check-ok`。停服后的实际清理取得宿主锁并再次核对。需要恢复时先按模块或运行时恢复流程处理，禁止通过删除标记来放行卸载。

卸载脚本按固定顺序调用 `--contentRoot <Server目录> --maintenance=remove-managed-components --maintenanceDataRoot <已核验数据根> --maintenanceComponents <组件清单>`。清单仅接受 smb、nginx、frp、mihomo 的非空子集，使用英文逗号分隔。缺失、空项、重复项或未知组件会在初始化前返回 64。环境变量和配置文件不能代替命令行选择或改写清理目录。不移除任何组件时跳过此命令。维护入口不启动 HTTP 服务，仅允许 root/管理员或已配置的 Windows 个人安装所有者执行，必须在原 Server 已停止且原部署配置与 Helper 仍可用时运行。

普通 SSH 账户通过 sudo 维护系统安装时，已安装引擎的文件和可执行权限检查也必须使用同一次经验证的 sudo 身份。部署目录仅 root 可遍历时，不能用普通 SSH 用户的 `test -x` 判断引擎缺失；无法通过 sudo 或 su 提权，或脚本实际缺失时仍须拒绝操作。

SSH 私有解压目录使用 `0700/0600` 权限；发布到系统模式安装目录后，必须让服务账户可遍历程序目录并读取运行库和程序集，同时保持程序文件仅 root 可写。程序的 `server/data` 必须链接到持久化的受管服务器数据目录。修复部署脚本后必须重新制作 Server ZIP，因为安装实际执行的是 ZIP 内的版本化引擎，仅更新桌面客户端不会更新旧 ZIP 中的安装器。安装器等待 HTTP/HTTPS 健康端点最多 60 秒，不能用 systemd 的 active 状态替代健康检查成功。

安装来源使用当前请求契约：`officialStable` 不上传 ZIP，由服务器读取官网描述符、下载并自动校验；`localBundle` 上传用户选择的 ZIP，`stagedPackageName` 为必填；`remoteBundle` 通过 `remotePackagePath` 引用服务器绝对路径，直接读取，不下载回客户端或重新上传。

用户文件无需 `packageDigest`。所有来源仍拒绝路径穿越、重复 ZIP 路径、符号链接、不匹配的架构或包类型，并只将包解压到本次操作的私有目录。Linux 引擎对用户包使用 `--skip-file-checks`，仅省略摘要比对；官网包保留摘要检查。

打包脚本仍导出 `artifacts/launcher/` 中的两种脚本，供维护者手动使用，但客户端运行不依赖这个目录。仓库的 `RelaxKonOS.ReleaseVerifier` 仍可用于发布前检查，不再发布或上传它作为安装依赖。

操作记录和独占锁保存在暂存目录之外，因而不同客户端和断线后的新暂存目录仍会读取同一回执：Windows 已提升管理员操作为 `%ProgramData%\RelaxKonOS-Deployment`（未提升账号的只读探测使用 `%LOCALAPPDATA%\RelaxKonOS-Deployment`），Linux 以 root 直接运行启动器时为 `/var/lib/relaxkonos-deployment`，以普通账号启动时为 `${XDG_STATE_HOME:-$HOME/.local/state}/relaxkonos-deployment`，包括由该账号通过 `--run-with-sudo` 执行系统版引擎的场景。重新连接应使用原账号和原状态目录。卸载数据时也保留该操作日志，以便查询卸载回执。

维护者用下列命令制作一个自包含的单平台发布包（会同时生成 ZIP、`.sha256`、清单与下载描述符）：

```powershell
./deployment/packaging/New-RelaxKonOSRelease.ps1 -Version 0.1.0 -Runtime win-x64
```

Linux System Mode 则运行：

```bash
./deployment/packaging/package-relaxkonos.sh 0.1.0 linux-x64 Release
```

客户端打包宿主需要 Python 3。Linux Bash 打包还需提供 `zip`、`sha256sum` 与 `stat`。PowerShell 和 Bash 客户端打包均在生成 ZIP 前核对目标 RID、桌面入口架构、官方归档、预装配置和桌面依赖边界。可用同一命令复核解包后的客户端发布目录。
PowerShell 和 Bash 客户端打包脚本还会使用构建主机上的 .NET 运行模块契约检查。脚本在写出 ZIP 之前，核对每个新生成的官方桌面归档声明的必需模块、能力和显式契约版本是否由当前 Core 随附模块提供。

```powershell
python Tests/Client/verify-desktop-distribution.py --publish-dir <客户端发布目录> --rid win-x64
```

客户端支持便携 ZIP、Windows RelaxPack Setup 和 Windows MSIX。打包和升级流程见 [ClientDistribution.md](./ClientDistribution.md)。Linux 客户端通过便携 ZIP 分发。

两者都会分别产出 Client 与 Server ZIP、`.sha256` 和同名 `.json` 下载描述文件。统一的 Linux 服务端包可单独生成：

```bash
./deployment/packaging/package-relaxkonos.sh 0.1.0 linux-x64 Release ./artifacts server
```

System Mode 与 User Mode 共用对应平台和架构的 `*-server.zip` 或其解压目录；安装时选择运行模式。

Linux 服务端发布包必须包含 `deployment/verify-release-inventory.py`。若操作诊断中出现 `can't open file .../verify-release-inventory.py` 和退出码 `65`，说明发布包不完整，应使用上述打包脚本重新生成 ZIP，并同步更新 `manifest.json` 文件清单、ZIP 校验值和下载描述文件；不要通过跳过校验来修复。服务器中心在解包前检查这个必要文件。

Linux System Mode 使用 SSH 用户及 sudo 安装时，安装后的防火墙探测和规则添加也必须通过同一 sudo 身份执行。防火墙诊断失败会写入该操作的受限诊断附件；主机防火墙未启用时，成功回执的 `firewallStatus` 为 `disabled`，不会启用防火墙或添加无效规则。

Linux 系统版的安装、升级、修复、配置、回滚和卸载引擎在解析系统根前独占 /run/relaxkonos-bootstrap.lock。锁不可用时拒绝继续。卸载从首次预检到退出持有锁，在确认后首次停服前、停止定时器后、停止 Core 后以及删除服务和程序前核对同一轮修订。修订包括规范路径、选择项、程序与数据根、当前版本链接、安装记录、主要可执行文件、服务与定时器文件和环境文件的文件系统身份。目录只核对身份和权限，普通文件额外核对大小、修改与元数据变更时间。发现替换、额外 systemd 配置或待重载单元时停止。修订只在本次进程内保存，不能冻结第三方写入，也不包含所有业务目录内容。

Linux 个人版通过 Bash 直接读取 `/proc/<pid>/stat` 启动时间，记录 Server 与 Guardian 的进程身份。核对时同时检查进程所有者和执行文件。若 `status` 报告身份无法核实，请先核对当前进程、启动时间与原记录，不要据此重复启动或终止进程。

Linux 个人版对四个 XDG 根分别解析实际路径。相同、嵌套或解析为文件系统根的目录不能用于生命周期操作。当前安装记录不接受目录名中的控制字符、双引号和反斜杠。卸载默认保留数据，不能重复或混用 --retain-data 和 --delete-data。只有 --delete-data 可配合 --confirm-delete-data。停服前后核对安装记录、清单、目录身份、当前激活链接和可执行文件。明确清空时还会在平台未决事务检查后复核同一轮修订。若停服后出现变化，保留文件供核实，服务可能已停止。

Linux 系统版在部署锁内对安装记录读取两次快照，确认发布或切换版本前记录和身份文件仍一致。只采用顶层配置，拒绝重复字段、无效版本、与网络或证书配置不符的监听地址。记录和服务身份文件都必须是 root 所有、0600、无其他硬链接且不超过 64 KiB 的普通文件。活动安装缺少当前版本链接时，仅允许修复按记录恢复链接。指向其他版本时应先核实原始安装记录和程序目录。

Linux 个人版直接卸载可传 `--expected-installation-id rki-<32 位小写十六进制>`。该选项只能传一次。引擎持有生命周期锁后，在卸载范围检查中将其与登记和清单逐次比对。编号不符时不启动协调器，原安装保留。

Linux 个人版生命周期命令使用私有运行目录内的 `launcher.lock`。既有锁必须为当前用户所有、权限为 0600、无其他硬链接的空普通文件。引擎只读打开并取得排他锁，再核对所持描述符与目录项。拒绝时不会清空锁文件或修改它的权限。卸载通过私有管道启动已安装 Server 的 `coordinate-user-uninstall` 子命令。引擎在停服前核对计划号、修订、数据选择与 Guardian 选择。协调器依次请求停写、修订复核和保留项独立性核验，再按选择移除 Guardian 程序和平台程序。只有明确确认清空才会进入平台数据阶段。引擎自行核对动作顺序和目标，程序删除后再次核对剩余目录、挂载及安装记录身份。保留独立 Guardian 时，最后清空平台数据仍须保留 Guardian 目录和运行进程。

明确清空时，停服前先运行 check-data-purge，停服后在协调器进程内重新检查 SQLite、模块、证书、WebServer 和 Compose 状态。停服可能引起 SQLite 写回，因此仅在停服后建立清空复核基准。每次删除前引擎先核对本地范围，再等待协调器核对该基准并批准当前动作。即使安装目录里的程序已删除，协调器仍在运行。发现新的未决事务或文件身份变化时，当前动作失败，错误码为 `uninstall.user_purge_drift`。清空基准仅在进程内持有，回执的 planRevision 标识安装范围。批准与实际删除之间仍有时间差，外部进程不受生命周期锁约束。

### Windows 组件回执续跑

直接调用 `Uninstall-RelaxKonOS.ps1` 时，如果平台回执报告 `VerifyComponentReceipts` 失败，且组件维护已成功，可以在核实本机状态和修复归档路径后，用原 Windows 账户和同样的安装模式重新执行原命令，并追加 `-ResumePlan <原回执的 planId>`。系统版支持只含 smb、mihomo 的清单，个人版支持仅选择 mihomo。个人版仍须从非提权桌面启动。

清空计划还可在第一项程序删除批准前续跑。仅限未保留 Guardian、未选择业务记录，且第一项 `RemovePrograms` 由系统版 `uninstall.system_purge_drift` 或个人版 `uninstall.user_purge_drift` 明确拒绝的计划。可不选组件，或只带上述检查批次。若有批次，必须已执行成功且通过核验。先确认变化来源、检查待清空范围并恢复现场，再显式指定原计划号。重新停服后重建清空基准。程序操作获批后发生错误或平台数据已部分删除时不能用此方式续跑。

一次性授权文件为安装根下的 `uninstall-retry.dpapi`，由 Windows 当前账户保护。原本地组件回执、计划号、安装修订、服务登记和数据选择必须一致。停写后复核并消费授权，如有组件检查会再次核验回执，最后按原选择移除程序和数据。普通卸载一旦开始停写就撤销旧授权。不要复制、还原或修改授权文件。进程中断、未决事务或缺少核实过的失败回执时需人工核对。

可在空白隔离虚拟机上单独运行 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle <解压目录> -ExerciseComponentRetryOnly -ConfirmMachineChanges`。脚本先制造组件回执无法归档，再在原计划重试时替换空证书目录，核对第二次被拒绝的位置、续跑授权更新和最终同计划清空。个人版更改为 `windowsUser` 并在普通用户桌面按提示确认。

### 核对清空结果

Linux 和 Windows 的系统版与个人版卸载器会记录第 8 阶段是否收到 `data approved`，再与回执中的 `recoveryMaterialPreserved` 核对。字段缺失、类型错误或与本地批准记录矛盾时停止处理，不输出已核验回执，也不据此创建重试授权。校验发生在执行后，无法撤销已完成的删除。

卸载回执的 `recoveryMaterialPreserved` 为 false 时，引擎已获准清理平台数据。此时即使 `succeeded` 为 false，也可能已删除部分文件。禁止用该回执续跑。先核对注册记录、主机身份材料、数据库与组件回执，再决定是否按原身份重装。成功清空也返回 false。true 只说明计划未授权清空平台数据，已明确授权的业务操作可能已提交。

Linux 个人版若在 `RemovePrograms` 阶段部分删除，先核对安装登记、原版本目录、配置、密钥和数据库，排除占用或权限错误。原版本目录与安装记录仍在时，可以用相同版本的可信完整发行包执行 `<发行包>/deployment/user/relaxkon repair --bundle <发行包>`。修复会启动服务。核对身份、站点和任务后再决定是否重新卸载。不要从已残缺的版本目录中运行修复。

Linux 个人版仅在新装、没有安装记录和清单、没有待恢复副本且存储为空时创建三份身份文件。启动、升级、配置、回滚和修复前，核对当前安装状态、四处目录、版本、清单、身份文件和活动版本链接。修复允许重建缺失的链接。遇到不一致或待恢复的清空副本，先按原身份检查和恢复，不得用维护命令覆盖保留登记。停止命令仍可独立执行。

Linux 个人版把三份身份文件的组合摘要写入未安装登记。重装前核对安装记录、清单和三份原始文件，缺失或改写时停止，不再给原 ID 生成替代密钥。恢复时须同步恢复安装记录、清单、JWT 密钥、实例 ID 和审计密钥。

[隔离 VMware 客机](../Tests/Deployment/linux_power_fixture_vm.py)默认执行两次正常关机并分别冷启动。Linux 个人版追加 `--user`。个人版正常关机测试还会在首次卸载的数据库暂存进程写完文件头时使其退出，确认未发布残缺副本、卸载回执报告失败、重装后仍保留原身份和三个数据库标记。此步骤仅在普通关机测试执行。先按[制镜脚本](../Tests/Deployment/linux_power_fixture_image.sh)生成专用空白系统盘，传入同一目录下尚不存在的 `test-*` 子目录、完整 Server ZIP、其 SHA-256 及 `--vmrun` 可执行文件路径。需要 pycdlib 和 VMware Workstation。仅在已获得两次虚拟断电授权且接受该新测试盘损坏风险时，才能额外指定 `--confirm-two-hard-power-cuts`。此选项可与 `--user` 组合。两种模式均在删除数据库目录后和删除安装记录前暂停，个人版使用 tmpfs 通知客机管理进程。硬关机模式仅同步验收阶段记录，依靠卸载器自行同步安装数据。该测试不模拟存储设备内部写入中断。

选用 `--block-error` 可在同一隔离环境验证真实块写入失败。此项与硬断电互斥，使用客机内新建的 tmpfs 镜像、ext4 和 device-mapper。分别在清空数据库目录、重装恢复时同步父目录、移除安装登记时切入错误映射。恢复测试会在隔离目录内创建并立即移除空目录，确保父目录有待提交的元数据。每次要求内核报告目标设备写入失败，重新挂载后复核实际数据。恢复故障还须核对暂存副本与未安装登记的摘要，系统版额外核对卸载台账，再重试安装。客机正常关机。

Linux 两种安装模式在从暂存副本恢复时，先核对数据库目录并同步其父目录，再补回缺失文件。上次恢复留下的目录也必须重新同步。父目录同步失败会中止重装并保留暂存副本，排除磁盘或文件系统故障后再试。

Linux 两种安装模式在清空数据库目录后同步所在目录，再移除临时副本。副本删除也必须同步成功，才能开始移除身份文件。系统版在删除 `deployment/server.env` 及其目录后分别同步，个人版在移除配置根和安装清单后分别同步。两种模式都在删除安装登记后同步状态目录，若移除整个状态目录还会同步其父目录。任何一步同步出错都将中止清空。请同时核对回执、剩余文件和挂载点，已删除的文件可能无法恢复。最后一次同步失败时，即使路径已不可见也不能认定卸载成功。

可在装有 `strace`、允许跟踪自己子进程的 Linux 普通账号下运行以下故障测试。系统版夹具还需 bubblewrap 和用户命名空间。用例在临时目录中让指定目录的 `fsync` 返回 I/O 错误，核对中断位置与恢复材料。缺少 `strace` 时跳过这些用例。

```bash
python3 Tests/Deployment/retained_component_checks.py -v -k test_sync_
python3 Tests/Deployment/linux_user_uninstall_scope_checks.py -v -k test_sync_
```

Linux 两种模式在清空数据库时，对已有的主库、审计库和事件库获取非阻塞 POSIX 排他记录锁，要求原件可读写且文件系统支持记录锁。系统版在读取原件后加锁并复核文件，保持同一进程和锁描述符执行删除。个人版从第一次计算摘要起复用加锁的描述符，直到删除结束。现有 SQLite 事务占用时会中止数据清空，保留数据库和安装身份，已经移除的程序需要重装。先让占用方正常结束事务，再核对原件与登记。不要手删 WAL 或回滚日志。此保护针对遵循 POSIX 锁的 SQLite 客户端，不能阻止直接改写文件、替换目录或新建原先不存在的数据库。

Linux 系统版在清空获得批准后，移除 Server 数据目录前将停服的 `relaxkonos.db`、已有的 `security-audit.db`、`event-alerts.db` 及相应非空 WAL、回滚日志写入数据根的 `.purge-sqlite`。临时副本包含原始数据库内容，仅允许 root 访问（0600），请勿上传。未安装登记的 `purgeDatabase` 绑定服务账号 UID、GID、文件大小和摘要，普通保留卸载将此项写为 null。系统版先同步匿名副本，再发布并同步含摘要的安装登记，回读登记和保留身份后才将副本链接到正式路径。登记替换前退出时原库仍在，旧登记下不会出现未登记副本。登记已同步但尚未链接时，重装逐项核对原库。副本链接并同步后，系统版再次核对登记文件身份和内容、保留身份摘要、副本及目录，并复核三组原库及日志的文件标识、大小和变更时间。发现新增日志或原件变化就停止，不删除 Server 数据目录。重装要求未安装登记中有此字段，不会自动接纳早期测试版缺少该字段的登记。使用同一挂载并预留整组数据库大小的空闲空间，文件系统需支持 `O_TMPFILE`，且 `/proc/self/fd` 可用。暂存失败会停止数据库移除，更早阶段已移除的程序和文件不会自动恢复。

遇到 Server 数据删除中断时，保持停服，保留原路径、服务账号、安装登记、`deployment/server.env` 与临时副本。先核对回执和剩余数据，排除故障后从可信完整包执行 `--action install`。安装器验证发行清单后、发布程序前核对登记、账号、暂存与现存文件。仅补回缺失项，权限为 0600，归原服务账号所有。恢复前会尝试独占锁定现存数据库。若其他 SQLite 连接仍持有读写事务，重装会在补回文件前停止。请关闭占用连接后重试。新恢复的数据库在链接到原路径前就加锁，所有库的锁保持到副本移除且父目录同步完成。现存文件变化或路径重定向会中止重装。没有临时副本时必须能逐项验证原件。请从可信的同次停服备份恢复，勿手改摘要。复核完整后移除临时副本。恢复不包含独立 Guardian、其他应用目录或已成功清空的数据。现场核对方法见 [Linux 系统版隔离验收](../Tests/Deployment/linux_system_guardian_live.py) 的 `--component-uninstall` 场景。

在同一[隔离引导](../Tests/Deployment/linux_system_guardian_boot.sh)的三个位置参数后追加 `--database-recovery` 可单独复验非空日志。测试会停止临时实例的写入进程，以服务账号在事件库和安全审计库内创建测试表。卸载获准清空后，测试包装器只删除 WAL 和回滚日志并返回失败。重装前检查冲突文件是否阻止写入，重装后核对事务和数据库完整性。接着删除整个 Server 目录，使用 `strace` 在删除恢复副本前让数据根同步返回 EIO，核对失败回执、原身份与副本权限。第二次重装后再次检查事务和服务启动。后续三轮分别在写入登记时增加非空日志、替换登记前终止暂存进程、链接副本前终止暂存进程。核对冲突拒绝、原库和原安装身份可恢复后，再使用新计划清空。

[个人版完整安装包脚本](../Tests/Deployment/linux_user_stateless_acceptance.sh)的 ZIP 路径和 SHA-256 后追加 `false --sync-failure`，可在普通账号的独立 XDG 目录中复验同一故障点。脚本核对主库、审计库和事件库的独立标记及 SQLite 完整性，确认重装后安装标识与密钥未变。后续两轮在链接副本时分别加入测试日志和替换成同内容的新登记文件。复核清空中止、原件仍在和重装恢复，再验证正常清空不影响目录外文件。这两组整包测试都要求测试环境支持 `strace` 的系统调用错误注入。

以上两套整包验收还需将 [SQLite 并发探针](../Tests/Deployment/linux_purge_sqlite_probe.py) 与测试脚本放在同一目录。仅在隔离测试实例运行。程序移除后，探针以事件库属主开启写事务，检查清空拒绝后能提交并在重装后读回。随后在实际删除入口用独立进程分别打开三库，要求所有写入均收到 `SQLITE_BUSY`。探针主动中断本次删除，以便复核重装、原数据和后续清空。

Linux 个人版获准清空后，在未安装登记的 `purgeDatabaseSha256` 中保存同次停服的 `relaxkonos.db`、已有的 `security-audit.db`、`event-alerts.db` 及各库非空 `-wal`、`-journal` 的组合摘要。普通保留卸载将此字段写为 null，不复制数据库。空日志和 SQLite 可重建的 `-shm` 索引不参与摘要。

删除 Server 数据目录之前，启动器在私有状态根用 `O_TMPFILE` 写入权限为 0600 的匿名文件。校验整组摘要并同步文件后，才通过 `/proc/self/fd` 链接到 `.purge-sqlite`，不会覆盖已有同名文件。写入中断时未发布的文件随进程退出释放。链接后的目录同步失败会中止删除并保留原库。个人版在删除前重新计算停服库和非空日志的组合摘要，并核对登记文件身份与原始字节、安装清单内容、密钥组合摘要和副本文件身份。原来没有数据库时也检查是否出现新库或非空日志。复核失败会保留现场，重装前需先核实并解决冲突。重装时如果副本仍在，将同时核对原库与副本。其中包含数据库原始字节和身份绑定信息，须按数据库原件保护，不要上传或共享。所在文件系统需有容纳整组文件的可用空间。暂存失败会中止清空。缓存等更早阶段已删除的内容不会还原。Server 数据目录删除成功后即移除临时文件，再删除密钥。

若清空在删除 Server 数据目录期间中断，请保持停服，先排除权限或空间问题，再以原账号和原 XDG 路径从完整发行包执行 `install`。启动器核对安装登记、身份密钥、暂存文件和仍存在的数据库文件。仅补回缺失的数据库文件和非空日志。补写要求同一挂载、支持 `O_TMPFILE` 的文件系统和可用的 `/proc/self/fd`。补写前须取得现存数据库的独占锁。请先关闭占用数据库的 SQLite 连接，若取锁失败，重装会保留原件和暂存文件。新数据库写入并同步后先加锁再链接到原文件名。复核整组摘要、登记和身份密钥后移除暂存文件，同步状态目录后才释放数据库锁。中断时留下的有效暂存可以在下一次重装时重新核对。

如有文件内容变化、链接异常、暂存损坏或缺少必要原件，重装将停止。保留故障现场，从可信的同次停服备份核对并恢复，不要拼接不同时间的文件或手改摘要。此机制覆盖上述三库和日志，无法恢复其他业务目录、密钥或已成功清空的数据。

Linux 个人版在获准清空后先将安装登记更新为未安装，依次处理缓存、一般配置和状态，之后才处理执行器数据、Server 数据库目录、身份密钥和安装记录。清理缓存时因权限不足失败，须先核对数据库、配置与密钥，修复权限后可按原安装身份重装。后续目录内发生的部分删除无法整体回滚，勿通过修改回执强制重试。

Windows 若已移除平台服务并断开当前版本，安装登记会在递归清理程序目录前更新为未安装。此时若 `RemovePrograms` 的 `platform.binaries` 因共享冲突失败，清空数据不会执行。核对失败回执、服务、当前目录联接、安装 ID、所保留的主机身份和数据库。确认是原安装后，释放占用并用原版本发行包和原根目录重新安装。不要把部分删除的程序当作完整版本启动或用原计划重复清理。

Windows 卸载后，未安装状态的 `install-state.json` 用 `retainedIdentitySha256` 绑定同次保留的 `deployment/appsettings.host.json`。重装时两份文件需要匹配原安装模式和摘要，安装器持有只读句柄到操作结束。如果清空在删除身份文件后中断，即使主库已经删除，也会拒绝只用剩余登记重建身份。先按卸载回执核对剩余数据。需要沿用原身份时，从可信备份恢复配套的登记、身份和数据库，勿自行补写摘要。摘要用于检测文件错配，不证明备份来源。

Windows 在已安装状态下发现遗留数据库副本时，保留和清空两种卸载均会提前拒绝。请先核实副本来源与安装登记。桌面本机和 SSH 预览只检查此项的文件元数据。

Windows 系统版和个人版在清空数据获准后、删除第一份数据前，将停服后的主库、存在的审计库和事件库及其非空 WAL、回滚日志复制到受限文件 `deployment\.purge-sqlite`。清空前须为这组文件留出额外磁盘空间。副本含原始数据库字节，创建时即指定受限 NTFS 权限、独占访问和关闭时删除。核对完整副本并写入、回读安装登记后才撤销删除标记。关闭后按路径重新打开，核对副本摘要，并按相同规则重新计算停服库、WAL 和回滚日志的组合摘要。在这次复核时发现原库或日志变化会停止清空，保留已登记的副本和现场文件。重装时不覆盖冲突文件。先核对写入来源和两个版本，恢复匹配的数据集后再重试。若写入进程在撤销标记前退出，原库仍在，未提交的副本随句柄关闭而清除。不支持更改关闭时删除标记的文件系统会阻止清空。重装继续拒绝未登记的副本。安装登记的必填字段 `purgeDatabaseSha256` 在普通保留时为 null，进入清空时记录包含模式、安装 ID 与身份摘要的整组副本摘要。清空成功会移除副本。

Windows 安装器、个人版登录启动和卸载器共用安装登记读取逻辑。登记须为不超过 64 KiB 的单链接普通文件，按 JSON 解码后的字段名称检查重复。校验安装范围、版本、上一版本、Guardian 与自启动布尔值、访问模式，并要求监听地址与网络及证书模式相符。个人版登录启动还会核对当前版本的主机配置和三项身份字段。保留和清空两类卸载均在停服前校验活动身份，保存时按原摘要再次打开。清空原库前重新核对保留登记，写入和回读快照登记期间持有保留身份文件的只读句柄。

进入实际删除步骤后，再按摘要打开并持有安装登记、保留身份和恢复副本。对已有的主库、审计库、事件库及其 WAL 和回滚日志申请读取与删除权限，只允许其他进程共享读取。用这些句柄复算整组摘要，全部通过才逐个标记为关闭时删除。若有成员被占用或内容已变化，保留整组原件并停止清空。标记删除期间出错可能只删除部分文件，重装仍需核对副本。后续递归清理遇到重新出现的同名成员就停止，删除副本前检查 Server 数据目录没有重现。此保护不覆盖绕过 Windows 共享规则的底层写入。

从副本重装时，安装器先以可读取、可删除的句柄打开副本。若其他进程不允许删除，重装在补写任何缺失成员前停止。请保持服务停止，关闭占用副本的程序，再用同一份发行包重试。核对已有文件时持续禁止写入和替换，新恢复文件用独占句柄写入并改名。所有成员都复核通过后，通过原句柄标记副本为关闭时删除并关闭它，最后才释放各成员的句柄。

Windows 安装器和卸载器共用安装登记写入逻辑，卸载器还用它保留宿主身份文件。临时文件在创建时即限制为 SYSTEM 与当前个人账号或管理员组可访问，并设置关闭时删除。完整写入、刷新和回读核对后才通过同一独占句柄发布正式文件名。原先没有文件时禁止覆盖后来出现的同名文件。已存在的多链接文件和重解析点会阻止发布。关闭句柄时清除临时名称，仅在正式文件只剩一个链接且摘要一致时继续。

卸载器在服务注销后、移除任何版本的 Server 数据目录链接和 `current` 链接前，先检查所有版本的链接目标，按发布时的摘要重新打开保留身份文件，写入并核实未安装登记。拆除程序期间持有这两个文件的只读句柄，拒绝写入与替换。若身份文件不符或登记无法发布，程序链接仍保留。此时已有服务可能已注销，不能据此认定服务仍正常。若登记已发布但卸载中断，可用同一版本的完整包在原目录重装，由安装器处理剩余链接。

本路径要求支持同目录的 NTFS 硬链接发布。写入或发布受阻时停止，不会先删除旧登记或改用原位覆盖。进程在发布前退出时保留旧文件，发布成功后退出则留下完整的新文件。可在临时目录运行 `python Tests/Deployment/windows_registration_exit_checks.py` 检查两种 PowerShell 宿主。此保证限于单个文件的进程退出，不能保证突然断电或多个文件同时提交。空间不足时先在同卷腾出空间，保留安装登记、身份文件、数据库及已登记副本。

在空白、隔离的 Windows 虚拟机上，用管理员 PowerShell 7 运行 `Tests/Deployment/WindowsPurgeRetryAcceptance.ps1 -Bundle <解压目录> -ConfirmMachineChanges -ExerciseIdentityPreflight`。脚本在首次安装后依次加入重复字段、错误类型和临时主机配置硬链接，分别请求保留和清空，检查原服务进程号、健康和登记内容。随后占用数据文件，检查清理失败、重装及新计划清空。使用 `-InterruptAt AfterSnapshotRecord` 时，在快照摘要登记后、回读前核对保留身份仍不可写并退出。收到退出码 76 后以相同参数加 `-VerifyInterruption` 复验原库与重装。两种测试应分开启动。

在空白 Windows 测试虚拟机上可用 `Tests/Deployment/WindowsPurgeRetryAcceptance.ps1 -Bundle <解压目录> -ConfirmMachineChanges -InterruptAt BeforeDetach` 验证登记发布后、首条链接移除前的进程退出。返回码 76 表示到达断点。另起管理员 pwsh 进程用相同参数加 `-VerifyInterruption`，核对登记、身份、停机库和链接后重装并清空。用 `AfterDataDetach` 可检查仅数据链接已移除的中断点。两个断点都不涉及虚拟机断电。

Windows 两种模式在冻结阶段、停服前检查各版本的数据链接并分别预写保留身份和未安装登记。临时文件从创建时起使用私有权限，写入后刷新并复核摘要。安装器核对原登记的字节摘要并保留替换所需的文件句柄，直到协调器批准移除程序。若此时发现文件被占用、只读或登记已变，卸载在停止原服务之前拒绝。未发布的临时文件随句柄关闭清理。正式移除程序时先发布身份，注销服务后再发布未安装登记并核对两份文件，最后断开链接。仍可能在注销后因卷故障或中断而需要人工修复。

仅在空白隔离 Windows 虚拟机上，使用同一脚本的 `-ExerciseRegistrationLock` 代替 `-InterruptAt`。分别占用安装登记和保留身份，各验保留数据、清空数据，检查回执的 `FreezeConflictingWrites` 失败且程序和数据均未删除，逐项核对原服务进程、启动方式、安装身份、链接及健康。释放占用后直接用新计划清空。

Windows 系统版选择 `-KeepGuardian` 时，先检查 `guardian\handoff.json` 是否已产生。若回执显示 `platform.binaries` 因登记文件共享冲突失败、`platform.data` 未执行，且原登记仍为已安装、程序与数据链接完好，请先解除占用。交接期间普通卸载和 `-Action repair` 均会被拒绝。核对原安装 ID、版本、路径及监听地址，用该 ID 作为 `-ExpectedInstallationId`，重新执行带 `-KeepGuardian` 的卸载，省略 `-RemoveData`，以新计划保留平台数据。确认成功后用同版包、原路径和监听配置重新安装，保持 Guardian 和自动启动开启。不要手动删除交接文件。此流程只适用于上述失败阶段。

可在空白隔离虚拟机运行 `Tests/Deployment/WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle <解压根目录> -ExerciseGuardianHandoff -ConfirmMachineChanges`。测试会创建本机回环任务，检查登记占用后重试、保留与清空两种交接、任务连续输出和脚本回执，最后删除测试任务及平台安装。

可在空白 Windows 隔离机单独运行 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle <解包目录> -ExerciseLateJournalOnly -ConfirmMachineChanges`。个人版改用 `windowsUser` 并在普通桌面确认 UAC。脚本在卸载器写入数据库摘要、回读安装登记前设置断点，以独占新建方式加入一份非空测试日志。追加 `-JournalAtRemoval` 可单独复验更晚的写入。此时断点设在副本校验结束后、执行递归清理前，脚本再次核对登记和副本摘要才创建日志。两种时点均预期清空停止，重装拒绝覆盖冲突文件。核对安装登记、副本摘要和测试文件后，脚本只删除自己创建的日志，再以原身份重装并逐库核对标记与完整性。测试文件用于改变文件集合，不模拟真实事务。现场恢复时请勿照此删除数据库日志。

可在本地用 `Tests/Deployment/WindowsPurgeStorageChecks.ps1` 检查登记占用与重试。在隔离 Windows 虚拟机的管理员 PowerShell 中，用 `Tests/Deployment/WindowsPurgeVolumeAcceptance.ps1 -ConfirmDisposableVolume` 为两种模式分别创建 160 MiB 测试 VHDX。脚本只在新盘上限制容量，核对 NTFS 空间不足、重新挂载和重试，结束后卸载并删除测试盘。它也检查保留身份已预写而第二份安装登记写入失败时，两个原件不变、两处临时文件均已清理。两种模式使用合成数据和卸载器的生产登记函数，执行到删除入口即停止。此检查不安装服务，不验证桌面 UAC。

在同一隔离环境下，另行运行 `Tests/Deployment/WindowsPurgeVolumeAcceptance.ps1 -ConfirmDisposableVolume -ExerciseBackingStore` 可检查动态虚拟盘扩容失败。每种模式分别在新建的 512 MiB 外层测试卷上创建 768 MiB 内层 VHDX。仅限制外层卷的可用空间，让内层在有余量时分别中断副本和 WAL 写入。脚本要求系统事件日志中出现本次测试盘的磁盘错误，释放空间并重挂后验证原件、已登记副本与还原文件，再重试并核对摘要。验证范围限于虚拟存储故障，实体介质损坏和物理断电仍需单独验收。

清空中断后解除占用，使用同模式与原目录重装。安装器在发布程序前检查整组文件，已有文件必须匹配，只补齐缺失成员。每个成员先在同目录独占写入，回读摘要后通过同一句柄改名，禁止覆盖。改名成功后才取消关闭时删除，并再次请求刷盘，成功后才继续恢复下一成员。清空前的副本也须在取消关闭时删除后再次刷盘并重新打开校验，失败即停止清空。写入或改名过程中退出可从副本重试。核对完整数据库组后才移除副本。已登记摘要但副本缺失时，先核对原库和日志仍完整且匹配。若原件缺失或不符，须先从可信备份恢复完全匹配的数据库组。遇到副本损坏、授权范围扩大或内容冲突时请保留现场，禁止删除登记来绕过检查。此机制不恢复其他数据，也不保证最后移除副本、身份和登记时断电可恢复。

在隔离 Windows 虚拟机中可单独运行 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle <解压目录> -ExercisePartialDataOnly -ConfirmMachineChanges`。脚本持有部署目录测试文件的句柄，让 Windows 拒绝删除该文件。它会删除测试数据库，验证身份文件被移开或替换、副本缺失、截断或被只读进程禁止删除均阻断重装，再恢复原文件，验证安装 ID、JWT 密钥、实例 ID、审计密钥和三份 SQLite 数据，最后用新计划清空。使用 `-ExercisePartialDatabaseOnly` 可在主数据库允许读写但拒绝删除时检查失败回执，释放句柄后先核对原主库。两种场景均在停机前向主库、审计库和事件库写入各自的随机标记。若审计库或事件库尚未创建，脚本会在写入标记时初始化该测试库。重装后以只读方式逐库核对标记和 `PRAGMA quick_check`，并检查恢复副本已移除。仅限空白隔离环境，此用例会新建测试表并最终清空整套数据。改用 `-ExercisePartialProgramOnly` 可先验证已安装的卸载器在发现遗留副本时拒绝保留与清空，再于主程序被锁时检查登记与重装，并复验数据删除授权前的未决事务拦截。个人版须使用 `windowsUser` 并在非管理员桌面确认 Helper 的 UAC。

### Linux 个人版续跑

普通用户在原安装的 XDG 环境运行 `relaxkon uninstall --delete-data --confirm-delete-data --resume-plan <原计划号>`。仅在退出码 66、失败回执为首次程序移除前的 `uninstall.user_purge_drift`、且已查清并消除冲突时使用。请先确认受保护的内容已妥善保留。不能同时保留 Guardian 或授权删除书签。目录仍有受保护内容时预检会继续拒绝。

`$XDG_STATE_HOME/relaxkonos/run/uninstall-retry.json`（默认位于 `~/.local/state/relaxkonos/run/`）由启动器在锁内写入，权限 0600。勿手工编辑。启动器核对安装修订与原回执，停服后再次核对并消费，重复全部检查和批准步骤。启动新计划将废止旧回执。普通用户可控制自己的文件，该记录不能抵御同一账户回滚目录。已批准部分删除、断电或未明确记录的中断仍需人工核实。

Linux 系统版已停服并移除服务登记后先断开当前版本。若随后移除程序目录返回失败，卸载器只在安装根的当前版本未重新出现，且数据根、安装登记与重装身份文件的元数据和文件标识仍一致时，才把安装登记标为未安装。核对原程序目录、服务单元、安装登记和密钥后，可用相同发行包与原路径重新安装。登记被替换或中途断电时不得据此推断重装安全。

Linux 系统版卸载后，安装登记通过 `retainedIdentitySha256` 绑定私有的 `deployment/server.env`。重装前检查配对文件与权限。程序删除受阻而保留服务配置时，还要核对其中的三项身份字段。文件丢失或不匹配时，请从可信备份成对恢复，勿手动补写摘要。

Linux 系统版先处理普通数据及部署目录中的辅助文件，随后删除 Server 目录、保留的 `deployment/server.env` 和 `install-state.json`。显式保留 Guardian 时不清理其子树，最后删除身份前再次核对程序和服务状态。删除 Server 目录失败时，即使仍有原身份也要单独核对数据库，已删除的数据不能靠重装找回。

### Linux 系统版续跑

系统卸载器在 `/var/lib/relaxkonos-deployment/uninstall.json` 保存最近一次计划和核实后的结果，文件权限为 0600。新计划会覆盖旧记录。状态 `running`、未决事务和中途断电都需要人工核实，不能用作续跑凭证。不要修改授权文件或组件回执。

仅接受 `state` 为 `finished`、有完整失败回执、明确保留恢复材料且未选择业务记录的计划。先在原机器核对原因并处理，以下两种情况可以续跑。

- 组件执行成功，在 `VerifyComponentReceipts` 阶段明确失败。原清单只含 `mihomo`、`smb` 或两者。修复归档目录等问题后仍须复核同一份本地回执。
- 清空复核在第一项 `RemovePrograms` 授权前因 `uninstall.system_purge_drift` 拒绝。必须没有已完成的程序删除步骤。移除 Guardian 时第一项是 `executor.guardian`，未安装 Guardian 时是 `platform.binaries`。不支持保留 Guardian 的计划。可以不选组件，或已有上述纯检查批次的成功执行及核验回执。查明目录或台账变化，先核对所有需要保留的内容。续跑会在停服后重新建立清空基准。不得用续跑处理不明写入、已发出删除批准后的错误或部分删除。

在原 `uninstall-relaxkonos.sh` 命令上追加 `--resume-plan <原回执的 planId>`，沿用原安装号、路径、数据处理选择和组件清单。确认时重新检查清空范围。如有组件检查，执行器重查清单和原始回执，只在确认授权后跳过该批次的重复调用，再次核验回执。FRP 和 Nginx 尚不能独立证明中断后没有新安装，拒绝按前次完成记录跳过处理。该选项仅供直接调用系统卸载脚本。

Linux 系统版由持有 /run/relaxkonos-bootstrap.lock 的卸载器核对安装记录、服务与定时器归属、独立负载和挂载。在确认后、停服前再次核对，按 systemd 记录的 Server 账户通过私有管道运行已安装的 `coordinate-system-uninstall`。协调器不接收待删除路径清单。卸载器按本地选择依次停写、复核、检查独立性、移除选中的 Guardian 及平台程序、按需清空。每一步只能请求本地预定动作。某步失败时保留退出码，后续删除停止。引擎在校验计划号、修订、阶段、目标和结果后输出 `uninstall-execution` 回执。部署启动器另行记录整体操作结果。

系统版在停服前计算移除 Guardian 和平台程序后应有的两组文件身份，核对剩余的安装记录、数据目录和保留的 Guardian。清空时协调器在停服后及各删除步骤之前检查台账。移除平台配置前将原身份的三个字段保存到仅 root 可读的 deployment/server.env，确认清空时随平台目录移除。显式第三方组件仍使用独立组件计划与持久化回执。冻结期间先停 Core 并保持 Helper 可用，组件回执验证失败阻断平台移除。该流程没有跨计划原子性或断电自动恢复，组件操作可能已部分生效。

两种 Linux 引擎及桌面预览均检查挂载来源与目标。对 systemd-nspawn 在 /proc 上挂载的临时文件，允许 tmpfs 的规范绝对来源带内核 `//deleted` 标记。仍然检查挂载目标。删除范围与这类不确定来源位于同一文件系统时拒绝执行，其他类型或路径中的非规范分隔符也会阻断卸载。

引擎在校验完成后输出一行 `uninstall-execution <JSON>`，其中 completed、failed 和 notExecuted 区分已完成、失败和未执行的步骤。步骤失败停止后续删除，管道中断或回执不符也会报错。进程退出、已删除的程序或部分清空的目录不会自动回滚。该回执仅覆盖本次本地执行，未提供跨进程断点续跑、四个根目录的原子事务或逐项业务数据销毁。

Linux 系统版在保留或清除数据前都要确认入站恢复已结束。先确保业务可以安全脱离恢复来源，再解除 Core 和到期服务中的恢复变量，包括环境文件、直接设置和传递的变量，重新加载单元并确认两项服务状态。停用独立恢复中继并确认 /run/relaxkonos-inbound-checkpoint.sock 已释放。不要删除仍在使用的套接字。SSH 预览检查服务覆盖配置、重载状态和中继路径，不读取私有环境文件。执行端仍会独立检查。见[分模式验收](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#policy-1040)。

Linux 系统版只调用当前版本的 Server 执行显式组件清理。省略 --remove-components 表示不选组件，显式空值、重复传参、重复组件或带换行的名称均拒绝。Linux SSH 预览还会检查订阅刷新授权文件，及续期、订阅刷新和 PostgreSQL 备份的服务与定时器。预览不能替代执行前检查。

Linux System Mode 发布安装目录时，显式把安装、卸载和服务部署脚本设为 `0755`，避免 Windows 制作的 ZIP 经普通解压后没有执行位。服务器中心通过 Bash 执行安装与卸载引擎，按实际执行身份检查文件存在且可读；安装包缺少卸载引擎时，在安装前拒绝该包。

现有安装若遇到 `no System Mode uninstall engine is available on this host`，应先检查 `/opt/relaxkonos/current/deployment/bootstrap/uninstall-relaxkonos.sh` 是否存在，以及经 sudo 执行时能否读取；脚本存在但没有执行位时，可将其权限修复为 `0755` 后重新发起卸载。

## 离线核对入站授权

仅适用于 Linux 和 Windows 系统版。使用生产安装的 Server 可执行文件、服务账号、原安装配置和密钥环。Linux 继承服务单元的 HOME 和 `/etc/relaxkonos/server.env` 环境（含 `Observability__InstanceId`），Windows 读取程序目录中的 `appsettings.host.json`。不要把密钥或环境文件内容作为命令行参数。先隔离入站流量，停止负责拉起服务的 Guardian、Core 与到期服务，确保没有其他写入者或正在进行的卸载。核对过程不会自动停服。

1. 在已知可信的源安装上，确认撤销已生效、发布和回执已完成。备份时执行 `RelaxKonOS.Server inbound-checkpoint export > checkpoint.new`，使用新的空闲文件名。只有退出码为 0 才将该文件交给独立保管方，按安装身份登记并防止旧版本覆盖。授权变动或撤销后要重新取得最新值。切勿直接重定向到唯一的可信副本。
2. 恢复时从独立保管方取回最新参照，在启动任何服务前执行 `RelaxKonOS.Server inbound-checkpoint verify < checkpoint.trusted`。示例重定向适用于 Bash 或 Windows 的 cmd.exe，Windows 程序名加 `.exe`。保留原始字节，格式为 ASCII 前缀 `RK-INBOUND-1-`、64 个大写十六进制字符和一个 LF。不要经过文本管道或编辑器转换。
3. 核对成功返回 0，不输出业务数据。64 表示参数或重定向错误，66 表示未能确认一致，可能是记录缺失、状态未完成、密钥或版本不匹配。非零退出、参照不可信或无法证明它是最新版本时，保持隔离，调查撤销与发布记录。不要在恢复目标上重新导出作为参照。核对一致后仍要检查运行引擎及当前到期情况，再恢复流量。

[Linux 系统版实测](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-checkpoint-672)使用服务账号和组、原 HOME 及实例 ID 即可，核对不需要传入 JWT 或 Helper 秘密。Windows 安装器将配置和入站目录访问权授给专用服务 SID，仅以普通 LocalService 运行缺少该权限，管理员会话也不能代替服务密钥环。Windows 的离线导出和比对命令仍待在服务身份下实测，不要放宽目录权限。Windows 系统版安装和保留重装期间，安装器仅向到期服务 SID 增加 `Proxy`、`Proxy\state` 与 `Proxy\config` 三个目录本身的读取属性和同步权限，供服务逐层核对路径。这些权限不继承到其他文件或子目录。离线核对由管理员执行。只有显式配置下述独立 HTTPS 来源时，服务才会在启动前查询保管方。[入站账本设计](../docs/applications/RelaxKonOS.ProxyServer.Design.md)说明了覆盖范围。

### 恢复期间在两个服务启动前核对

恢复窗口内可要求系统版 Core 和独立到期服务各自验证同一个参照。此时仍需隔离引擎流量，保持 Guardian 和其他自动拉起程序停用。先完成离线核对，再从独立保管的文件读取已验证的单行内容，去掉末尾的一个 LF，Linux 单元和离线命令把剩下的 77 个 ASCII 字符作为进程环境变量 `RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT` 的值。不要将参照写进随业务备份一同恢复的配置。

[Linux 两个单元已实测](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-startup-673)。可在 `/run/systemd/system/relaxkonos-server.service.d/` 和 `/run/systemd/system/relaxkonos-proxy-expiry.service.d/` 下分别创建专用临时配置，内容为 `[Service]` 段的 `Environment=RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT=…`，将省略号替换为同一份核对值。仅用管理员所有的文件。执行 `systemctl daemon-reload` 后再启动两个单元。应同时核实 Core 的 HTTPS 健康状态和独立到期进程。若核对失败，先停止两者和自动重启，再核实各自的配置、密钥和授权记录。切勿单纯取消核对以恢复流量。

- 环境变量存在时，内容为空、格式错误、账本不一致或不能确认密钥和实例身份均拒绝启动。退出码为 66。每个进程只核对自己启动时读到的文件，不会等待另一个进程通过。若其中一个先处理了到期事件，另一个可能因账本更新而拒绝启动，必须重新核实最新状态。
- 两者启动成功并核实授权、到期和引擎状态后，移除本次添加的临时配置并重新加载单元。正常运行期间不要长期固定同一个参照。环境变量未设置时按原有方式启动，临时配置也不会跨重启保留。外部保管方和恢复流程仍需保证最新参照可用并在每次恢复时注入。

#### Windows 系统服务共享恢复策略

Windows SCM 下的 Core 与独立到期服务只读 64 位视图 `HKLM\SOFTWARE\RelaxKonOS` 的 `InboundRecovery` 值。请在两个服务及 Guardian 停止、业务流量隔离时由管理员独占配置。服务读取机器策略时核对所有者和访问控制。仅 Administrators、SYSTEM 或 TrustedInstaller 可拥有和写入该键，服务账号须能读取值和权限。已存在但权限不可信的键会阻止恢复检查，即使值为空或缺失也不能用作可信来源。此值不随业务数据恢复。禁止在 SCM 服务或机器环境保留下述四个恢复变量，检测到任意一个均退出 66。先将两个进程一同更新到支持共享策略的版本，旧版不会读取此值。

在 64 位管理员 PowerShell 中，先通过可信渠道取得原安装的规范小写实例 ID 和已核实的参照或 HTTPS 来源。只选一种 `REG_MULTI_SZ` 顺序写入，HTTPS 各字段要求见下表。不要通过命令行实参或日志传递参照。

```powershell
$path = 'HKLM:\SOFTWARE\RelaxKonOS'
$machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
try {
    $acl = [System.Security.AccessControl.RegistrySecurity]::new()
    $acl.SetSecurityDescriptorSddlForm('O:BAD:P(A;;KA;;;BA)(A;;KA;;;SY)(A;;KR;;;LS)')
    $policy = $machine.CreateSubKey('SOFTWARE\RelaxKonOS',
        [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, $acl)
    $policy.Dispose()
} finally { $machine.Dispose() }
# 仅新建键应用上述权限。已有键须独立核实归属和访问控制。
Get-Acl -LiteralPath $path | Format-List Owner, AccessToString
$rows = [string[]]@($instanceId, $checkpoint)
# 在线核对时改用以下顺序，系统信任库模式省略第四项
# $rows = [string[]]@($instanceId, $url, $pin, $caDer)
New-ItemProperty -LiteralPath $path -Name InboundRecovery -PropertyType MultiString -Value $rows -ErrorAction Stop | Out-Null
```

不要覆盖已有策略。保留卸载和清空卸载都要求先完成恢复并撤下该值，格式损坏也不能跳过。桌面本地和 Windows SSH 预览仅检查值是否存在。两个服务每次启动各自读取同一个值，核对安装身份及账本后再次读取，发现变化即拒绝。注册表值跨服务和机器重启保留。核实两个服务、引擎和当前授权后，在解除隔离前复核值仍属于本次操作，用 `Remove-ItemProperty -LiteralPath $path -Name InboundRecovery -ErrorAction Stop` 撤下策略。值缺失表示正常启动，故必须独立保管配置并防止整机恢复同时撤掉策略。检查失败时保留隔离和策略。此检查不替代保管方对最新代次的独立确认。

### 从独立保管方获取最新入站参照

Linux 和 Windows 系统版可在恢复窗口内自动查询保管方。管理员仍须在可信源完成导出和登记，由独立保管方按实例保存最新值、防止登记回退，并提供下述 HTTPS 接口。请先隔离引擎流量并停用自动拉起，在业务备份之外配置以下两项必填字段。Linux 单元和离线命令使用环境变量，Windows 服务使用上节的共享策略。

| 环境变量 | 要求 |
| --- | --- |
| `RELAXKONOS_INBOUND_RECOVERY_URL` | 固定地址 `https://keeper.example.org/v1/inbound/<实例 ID>/latest`。使用规范小写主机名，非默认端口可显式填写。实例 ID 必须与受信任源安装的 `Observability__InstanceId` 一致，使用带连字符的小写 GUID。不得带用户信息、查询或片段。 |
| `RELAXKONOS_INBOUND_RECOVERY_TLS_SHA256` | 通过独立渠道核实的保管方 TLS 叶证书 DER 字节的 SHA-256，64 个大写十六进制字符。服务账号还须信任证书链，证书名称须匹配主机。换证时需同步更新两项服务的指纹。 |

默认使用服务账号的系统信任库。内网保管方可另设可选变量 `RELAXKONOS_INBOUND_RECOVERY_CA_DER`，仅为这次请求指定唯一受信任根。值为单张根证书公有 DER 的标准单行 Base64，最多 8192 字符。根的颁发者和主体名称须相同，须有关键 CA 基本约束及证书签名用途。不要传入私钥、PEM 或证书包。此时只信任指定根，服务端应提供完整中间链。客户端不下载证书、不查询吊销列表，仍核验有效期、服务器用途、主机名和预登记的叶证书指纹。请使用短期证书，疑似泄露时立即停用旧指纹并通过独立渠道换证。该变量不能单独配置，恢复结束时与地址和指纹一起移除。

在与服务相同的安装身份、配置和密钥环境中执行 `RelaxKonOS.Server inbound-checkpoint verify-latest`。退出 0 表示当前本地状态与这次在线读取一致。来源缺失、只配置一项、同时设置手工参照、请求失败或比对不符均返回 66。核对命令不会写入文件或打印参照。Linux 两个服务都必须单独注入上述环境变量。Windows 离线命令不读取 SCM 策略。服务以各自的安装身份在启动前独立读取，每次核对共用 15 秒时限。未配置恢复来源时仍按正常模式启动。保持流量隔离，直到两项服务和运行引擎均通过核实。

保管方接口需满足以下要求。

- 接受固定路径的 HTTPS GET。客户端不使用系统代理、Cookie、认证凭据或重定向，不上传本地核对值。请求携带 `Cache-Control: no-cache, no-store` 及本次随机生成的 `X-RelaxKonOS-Challenge`。保管方应通过网络访问控制限制读取方。
- 每次从可信的最新登记读取，返回 HTTP 200、`Content-Type: application/octet-stream`、`Content-Length: 78` 和 `Cache-Control: no-store`。用同名响应头原样返回本次挑战值。正文是原始单行导出文件，含一个 LF，不压缩、不使用分块传输。
- 客户端拒绝重放的完整响应，无法判断保管方是否把旧值重新作为最新值发布。保管方的登记权限、代次管理和防回退存储仍须独立于恢复目标。来源不可达时，系统不会退回缓存或手工参照。

#### 在独立 Linux 保管机上登记

[登记工具](linux/inbound_checkpoint_registry.py)由保管方单独部署，使用 Linux、Python 3.10 或更高版本和 SQLite 3.37 或更高版本。它只做本地登记与读取，不开放网络写入，也不随 Server 安装。每个安装实例使用独立的数据库。保管方须在恢复目标之外维护可信实例清单，保护登记权限和存储，限制 HTTPS 服务只能通过受控的只读接口取得已登记值。不要根据请求参数拼接文件名或执行命令。

在安全的本地文件系统上为登记账号预建权限为 0700 的专用目录，所有上级路径均由可信账号控制。数据库由工具以 0600 新建。使用绝对路径，拒绝数据库符号链接或硬链接。以下 Bash 示例假定 `instance` 来自独立核实的安装身份，`first.ref` 与 `second.ref` 是可信源按时间顺序先后完成导出的文件。不要用恢复目标上传的文件自动更新登记。

```bash
set -euo pipefail
umask 077
registry=/opt/keeper/inbound_checkpoint_registry.py
db=/srv/keeper/private/inbound.db
python3 -I "$registry" enroll "$db" "$instance" < first.ref
cat first.ref second.ref | python3 -I "$registry" advance "$db" "$instance"
python3 -I "$registry" latest "$db" "$instance" | cmp - second.ref
```

- `enroll` 仅在首次登记时执行。文件已存在时拒绝，首次创建中断需人工核查。缺库、空库或实例不符时，读和更新均不会重新登记。
- `advance` 要求按原始字节依次提供预期前值与新值。只有库中最新值与预期前值相同、且新值从未登记时，才在同一事务中追加。保留全历史。并发冲突或结果不明时，先重新核实最新登记和源端变更顺序，不能自动替换前值重试。
- `latest` 每次打开只读连接，在同一快照核实连续序号和实例，向管道或文件写出含 LF 的 78 字节。操作员用它复核登记结果。`at-head` 另从标准输入读取左补零到 19 位的预期登记序号和 LF，在同一读取事务中核对最新序号。只有退出码为 0 且收到完整输出才可使用。其他情况应拒绝读取，不返回上一次结果。命令拒绝时返回非零且不打印核对值。
- 这项检查能拒绝已登记旧值和基于过期前值的写入。核对值本身不含顺序，保管方仍须验证新值来源和时序。未登记过的旧备份、整库回退、历史尾部被删除及保管账号失陷，均需在工具之外防护。请独立保留不可覆盖的登记记录并核实存储代次。严禁将保管库与应用副本一起还原。

#### 使用独立 HTTPS 读取端核对登记库

[InboundCheckpointKeeper](linux/InboundCheckpointKeeper/Program.cs)供 Linux 保管机在受控恢复窗口内单独运行。它仅为固定的安装实例提供上述 GET 接口。读取端调用随发布目录携带的 `inbound_checkpoint_registry.py at-head`。每次请求都核对实例和最新登记序号，并对返回的完整 78 字节计算 SHA-256，与启动时的独立凭据比较。即使数据库被换成结构完整的旧副本，当前摘要仍能阻止旧值被发出。

**分离登记与摘要保管。** 从可信安装导出并核实登记顺序后，在可信源对每份导出计算摘要，分别通过独立渠道交给摘要保管员。禁止从待验证的登记库补算。以下示例使用两个新文件，内容各为 64 个小写十六进制字符和一个 LF。

```bash
set -euo pipefail
umask 077
set -C
sha256sum < first.ref | cut -d' ' -f1 > first.sha256
sha256sum < second.ref | cut -d' ' -f1 > second.sha256
```

将 [custody.py](linux/InboundCheckpointKeeper/custody.py) 单独放在摘要保管机的只读程序目录。用独立非 root 账号运行，登记账号和恢复目标均不得访问其存储。每个实例使用预先创建的 0700 私有目录，路径必须绝对且无符号链接，各级目录只能归 root 或摘要账号所有，组及其他用户不可写。使用支持文件锁和目录同步的本地文件系统。按已在外部确认的登记序号依次执行，首次登记和后续追加都不会覆盖已有文件。

```bash
set -euo pipefail
umask 077
tool=/opt/custody/custody.py
history=/srv/custody/private/"$instance"
python3 -IB "$tool" enroll "$history" "$instance" 1 < first.sha256
cat first.sha256 second.sha256 | python3 -IB "$tool" advance "$history" "$instance" 2
```

`advance` 只接受当前摘要和未使用的新摘要。并发更新通过目录锁串行化，按序独占创建 0400 文件并同步。遇到中断、空洞、重复、权限错误或多余文件，先核实独立存档，勿清空历史重新登记。启动本次恢复窗口前，从外部可信记录取得最新序号，用 `deliver` 输出一次凭据。通过受保护的单向渠道直接交给读取端标准输入，不开放保管目录。以下命令中的 `verified_receipt` 是本次窗口专用的新文件，传送后按保管流程处理。

```bash
set -C
python3 -IB "$tool" deliver "$history" "$instance" 2 > "$verified_receipt"
```

Linux Server 包仅携带登记工具 `inbound_checkpoint_registry.py` 和部署脚本、配置样例。独立保管服务从仓库单独发布，项目源码、`bin` 和 `obj` 目录不进入 Server 包。使用 .NET 10 SDK 在仓库根目录运行以下发布命令。保管机需要 ASP.NET Core 10 运行时、`/usr/bin/python3` 和前述 SQLite 版本。将完整发布目录部署到保管方管理的只读路径。读取进程按登记账号运行，建议在独立挂载命名空间内将登记目录、程序和 TLS 材料全部只读挂载。私钥只供该服务使用。仅在隔离管理网对明确指定的恢复主机开放，避免代理或共享出口地址冒充客户端。IP 限制不验证用户身份。

```bash
dotnet publish deployment/linux/InboundCheckpointKeeper -c Release --self-contained false \
    -p:UseAppHost=false -o artifacts/keeper
```

在保管机通过可信渠道核实本次恢复所用的实例 ID、允许读取的来源 IPv4、证书和独立摘要后启动。参数依次为监听 IPv4、端口、允许来源 IPv4、实例 ID、数据库绝对路径、服务器 PEM 证书绝对路径和对应的 PEM 私钥绝对路径。标准输入必须是 122 字节，依次为小写带连字符的实例 UUID、空格、19 位左补零的正十进制序号、空格、64 位小写十六进制摘要和一个 LF，随后关闭。原裸摘要输入已下线。读取端和配套登记脚本必须一起更新。下面的地址仅供示例。叶证书需匹配 URL 的主机名或 IP，应用侧登记的证书指纹与此处的导出摘要用途不同。

```bash
dotnet /opt/keeper/InboundCheckpointKeeper.dll 192.0.2.10 8443 192.0.2.20 \
    "$instance" "$db" /etc/keeper/server.pem /etc/keeper/server.key < "$verified_receipt"
```

启动后输出 `ready` 和实际端口。缺库、读取失败、登记值与独立摘要不符时返回 HTTP 503，不返回核对值。日志中 `registry refused` 表示核对未通过，`registry served` 表示已写出匹配值。服务没有 HTTP 写入接口。恢复完成后停止监听。变更登记前先停用旧窗口。更新后重新独立核实并携带新凭据启动。凭据在启动时读取，不会自动轮换。目录权限不能防止摘要账号或管理员恶意覆盖，最新序号仍须在独立渠道核实。若旧库与独立摘要同时回退，或可信源未及时登记最新撤销，该机制无法发现。此时须保持隔离并人工核实。

#### Linux 系统版的套接字中继

Linux 到期服务启用了 `PrivateNetwork=yes` 和 `RestrictAddressFamilies=AF_UNIX`。请保留这些限制。Linux 上的 CLI、Core 和到期服务都通过固定路径 `/run/relaxkonos-inbound-checkpoint.sock` 连接独立保管方，TLS 在调用进程中完成。Windows 系统版直接连接 HTTPS。Linux 中继只转发字节，不负责选择参照、终止 TLS 或提供证书。必须由恢复管理员在应用数据目录外配置，指向 URL 对应的同一主机与端口。

以下为配对的临时 systemd 单元示例。系统需要提供 `systemd-socket-proxyd`，请替换主机名，核实可执行文件路径和受限账号。将单元分别保存为 `/run/systemd/system/rk-source.socket` 和同名的 `.service`，仅允许管理员写入。

```ini
[Socket]
ListenStream=/run/relaxkonos-inbound-checkpoint.sock
SocketUser=relaxkonos-server
SocketMode=0600
RemoveOnStop=yes
```

```ini
[Service]
User=nobody
Group=nogroup
NoNewPrivileges=yes
ExecStart=/usr/lib/systemd/systemd-socket-proxyd keeper.example.org:443
```

执行 `systemctl daemon-reload` 与 `systemctl start rk-source.socket`，再用服务身份核对。完成验证和恢复后移除两个业务服务的本次临时环境，停止中继套接字与服务，移除临时单元并重新加载。临时单元不会保留到下一次启动。

#### Linux 恢复窗口跨重启时的配置

仅在受控的恢复窗口内使用。停用 Guardian 和其他自动拉起程序，并保证重启后仍隔离引擎流量。把上述中继单元放到仅限管理员修改的 `/etc/systemd/system/`。为 `relaxkonos-server.service` 和 `relaxkonos-proxy-expiry.service` 各自建立同名加 `.d` 的目录，在目录中放置独立的 `checkpoint.conf`，不要覆盖已有文件。两份配置都使用同一可信地址与叶证书指纹。示例如下，须替换占位值。

```ini
[Service]
Restart=no
Environment=RELAXKONOS_INBOUND_RECOVERY_URL=https://keeper.example.org/v1/inbound/<实例 ID>/latest
Environment=RELAXKONOS_INBOUND_RECOVERY_TLS_SHA256=<叶证书指纹>
```

使用私有 CA 时在两份文件中另设上述专用根变量。保管方登记、信任配置和中继配置应独立于待恢复副本。若重启会覆盖这些文件，必须由独立运维系统在服务启动前恢复并核实。两个服务同时缺少全部恢复变量时会按普通模式运行。

每次启动按以下顺序操作。

1. 在保持隔离时检查两份服务的实际生效配置，确认上述来源和指纹一致，未被其他单元配置或环境文件覆盖。重新加载单元配置，启动 `rk-source.socket`。私有网络中的到期进程仍通过原有 Unix 套接字访问中继。
2. 分别核对实际进程、Core HTTPS 健康、到期处理状态和保管方请求记录。连接中断或核对不通过时保留现场。修复来源后再启动两个服务。不能用取消校验的方式放行。
3. 恢复完成后撤下本次专用配置和中继单元，重新加载，检查原来的重启策略并复原自动拉起设置。恢复写入后需重新取得和登记最新值。

## 官方在线来源

安装器默认从 `https://downloads.relaxkon.com/relaxkonos/stable/latest/{rid}.json` 读取当前稳定版，其中 `{rid}` 是 `win-x64`、`win-arm64`、`linux-x64` 或 `linux-arm64`。

该描述文件包含 ZIP 的 HTTPS 地址和 SHA-256；将通过验证的版本描述文件同步为 `latest/{rid}.json`，即可完成稳定版切换，无需修改安装器。Linux User Mode 与 System Mode 共用 `latest/{rid}.json`，其 `packageKind` 必须为 `server`。

## 反向代理与分块上传

大文件上传走**分块会话**（`POST`/`PATCH`/`GET`/`DELETE /api/v1.0/files/uploads...`），设计与实现规格见 [RelaxKonOS.FileUpload.Design.md](../docs/architecture/RelaxKonOS.FileUpload.Design.md)。每个请求只承载一个分片，所以对中间层反而友好；但**必须显式放宽下面这几个值**，否则代理的默认上限会以新的形式替代服务端原本的上限：

```nginx
location /api/v1.0/files/uploads/ {
    client_max_body_size 12m;        # ≥ 服务端下发的 chunkSize（普通 8 MiB / 提权 6 MiB，提权路径还会被 base64 放大 4/3）+ 信封余量
    client_body_timeout 120s;        # 单分片内两次写入之间的间隔，不是整个文件的耗时
    proxy_request_buffering off;     # 关键：不要先把整个分片缓冲下来再转发
    proxy_buffering off;
    proxy_read_timeout 120s;         # 与客户端的 60 秒分片停滞看门狗同一量级
    proxy_send_timeout 120s;
}
```

- 只对 `files/uploads` 前缀放宽，其余 API 保持既有严格值。
- 仓库自带的 Nginx 管理器对 `DisableBuffering` 路由已输出 `proxy_request_buffering off`（`RelaxKonOS.Server/WebServer/NginxWebServerManager.cs`），所以"关闭缓冲"是既有能力，不是为上传新加的概念。
- 用 IIS/ARR、Caddy、Traefik 或云负载均衡时按同一组语义配置。**任何把单请求上限设得低于一个分片（8 MiB）的中间层都必须检查**：它的失败模式不是"传不了大文件"，而是"每个分片都被拒，上传永远停在第一片"。
- 单发快路径（`POST /api/v1.0/files/upload`）在服务端显式声明了 16 MiB 上限，客户端只在 ≤ 4 MiB 时才走它，因此上面的 `12m` 不影响小文件。
- **User Mode 不需要这组配置**：Server 只绑定 `127.0.0.1`，控制套接字不经代理；远程连接走 SSH 本地转发时转发的是原始 TCP，也不存在代理缓冲。

## Windows

管理员 PowerShell 中运行：

```powershell
& .\deployment\bootstrap\Install-RelaxKonOS.ps1 -BundlePath 'D:\RelaxKonOS-release'
```

直接运行安装器即可获取官方稳定版。也可以传入 `-ReleaseUri` 与必须的 `-ReleaseSha256` 安装指定 ZIP，或用 `-BundlePath` 进行离线安装。`-NonInteractive` 会同样使用官方稳定版；默认仅监听 `127.0.0.1:5000`、只允许权限助手访问 RelaxKonOS 数据目录。

安装器会自动准备安全审计：生成安装实例编号和审计完整性密钥、创建受保护的审计数据库与运行日志目录，并在修复或升级时保留它们。无需输入或保存任何审计密钥；只有需要接入企业日志平台或改变默认保留策略时才需要高级部署配置。

离线介质可直接是发布目录或 ZIP 文件，例如：`Install-RelaxKonOS.ps1 -BundlePath E:\media\RelaxKonOS-0.1.0-win-x64.zip`。安装前会校验 Windows 架构与包内 `runtime` 是否相符。

## Linux

System Mode（需要 root）使用显式模式：

服务器中心可由普通 SSH 管理账户显式选择 Linux 系统模式：安装前验证 sudo 或 su 密码和权限，部署引擎和系统状态读取通过同一提权身份执行。向导中的 管理员密码留空时使用 SSH 登录密码；密码只通过 SSH 标准输入传递，不写入命令、请求或日志。无需 root SSH 登录或配置免密 sudo。暂存与操作日志保留在原 SSH 账户下，安装器不会改变这些目录的所有者。

桌面操作记录选中后显示操作 ID、阶段、问题码和完整摘要；“从宿主刷新所选操作”同时通过固定的 Linux `--diagnostics OPERATION_ID` 或 Windows `-DiagnosticsOperationId` 读取至多 64 KiB 部署日志。日志仅在当前界面显示，不写入本地索引，并遮盖密码、secret、token 和 authorization 字段。安装向导打开时，工作区隐藏重复进度条，由向导显示“安装中”和一个进度条。

Linux 安装结束（成功或失败）会清理当前操作的解压目录、本次上传的 `server.zip`、官方包下载文件和证书暂存，保留 SSH 用户的回执与日志；服务器来源的原始 ZIP 不删除。解压前按 ZIP 未压缩大小加 64 MiB 余量检查暂存分区容量；用户配额仍以实际写入返回的 `EDQUOT` 为准，并报告 `disk_quota_exceeded`，分区耗尽报告 `disk_space_insufficient`。旧版客户端遗留的 `/tmp/relaxkonos-deploy.*` 目录需要检查后清理，不能把配额失败归类为包清单损坏。

```bash
sudo ./deployment/bootstrap/install-relaxkonos.sh --mode system --bundle /mnt/RelaxKonOS-release
```

直接运行安装器即可获取官方稳定版。也可传入 `--release-uri URL --release-sha256 SHA256` 安装指定 ZIP，或用 `--bundle` 进行离线安装。Linux 权限助手不是常驻服务：Server 账户只能通过固定的 sudo 规则执行 root-owned Helper；Server 和 Guardian 则是 systemd 服务。

System Mode 安装会自动创建 `/var/log/relaxkonos/runtime` 和审计数据库，并在 root-only systemd 配置中生成、保存审计完整性密钥。管理员不需要手工设置 `InstanceId`、路径或 HMAC 密钥；重装和升级会保留已有值。

离线介质可直接是发布目录或 ZIP，例如：`sudo ./install-relaxkonos.sh --bundle /media/usb/RelaxKonOS-0.1.0-linux-x64.zip`。安装器会验证包的架构、systemd、`sudo`/`visudo`/`openssl`，并仅默认接受 Debian 12/13、Ubuntu 22.04/24.04/26.04、Linux Mint 21/21.1/21.2/21.3/22/22.1/22.2/22.3（Ubuntu 版）；其他系统必须明确传入 `--allow-unsupported-system`。

局域网模式将 Server 绑定到 `0.0.0.0`。安装/升级向导与修复页面提供默认不勾选的“添加服务器 TCP 端口防火墙规则”。只有用户选择后才为当前监听端口添加入站规则；Windows 使用当前网络的已启用防火墙配置，Linux System 使用已开启的 UFW、firewalld、nftables 或 iptables。

规则持久化；nftables 需要活动的 nftables 服务和 `/etc/nftables.conf`，iptables 需要 `netfilter-persistent`，不满足时操作明确失败，不自动安装防火墙工具。防火墙未开启时提示用户且不添加规则、不启用防火墙。普通服务器检查不修改防火墙。公网部署请选择反向代理模式（默认本机监听），并由反向代理终结 HTTPS。

Windows 系统版只在当前已启用的网络配置上申请独立规则。部署器将安装引用记录在 64 位 `HKLM\SOFTWARE\RelaxKonOS.Server.Firewall`。原有同名规则保持不变。请在卸载前按需显式移除。若切换网络配置或规则被外部修改，先核对本地策略与记录。个人版由专属 Helper 单独处理。

Linux 系统版通过 UFW 添加规则时，要求发行版的 Python UFW 前端支持原生锁。安装器在 `/etc/relaxkonos/ufw-server.json` 保存 root 专有的安装引用，复用现有放行不会改注释。显式移除会释放当前安装在各端口的引用，保留外部规则和仍被引用的规则。请在卸载前按需执行移除。发现漂移、部分写入或不可信记录时，核对 UFW、内核链及该文件后再操作。丢失记录无法凭规则名自动找回归属。切换防火墙后端前请先处理原后端规则。详见[防火墙应用说明](../docs/applications/RelaxKonOS.Firewall.md)。

Docker 管理默认关闭，因为 Docker socket 等同高权限主机控制。只有需要 Docker Manager 时，才在 System Mode 命令末尾明确追加 `--docker-access`；安装器会授权 Server 服务账户并重启 Server。Docker 尚未安装时也会先创建系统组并添加成员，使后续安装 Docker 能被运行中的 Server 直接访问。旧部署在后续安装时才添加组权限的，需要重启 `relaxkonos-server.service` 后刷新验证连接。

### Linux User Mode（无 sudo）

先解压 `*-server.zip`，然后以目标 Linux 账号运行：

```bash
./deployment/user/install-relaxkonos.sh --mode user --bundle /path/to/RelaxKonOS-0.1.0-linux-x64-server
"${XDG_DATA_HOME:-$HOME/.local/share}/relaxkonos/bin/relaxkon" start
"${XDG_DATA_HOME:-$HOME/.local/share}/relaxkonos/bin/relaxkon" status
```

User Mode 仅写入该账号的 XDG 数据、配置、状态和缓存目录；它只绑定 `127.0.0.1`，不创建 systemd system unit、不修改 PAM、sudoers、防火墙或 `/etc`。远程连接请使用 SSH 本地转发。`relaxkon upgrade`、`stop` 和 `uninstall` 使用相同的用户态目录；没有 user systemd 或 linger 也可以使用这些命令。

User Mode 也会在该账号私有的 XDG 配置目录自动生成并保存审计实例编号和密钥；用户无需执行额外步骤。
# Recover a Linux system installation

If the server and Guardian are running but `/var/lib/relaxkonos/install-state.json`
is missing, run host preflight in the desktop Server Center, enter the sudo password
when required, and choose **Recover installation**. This uses the fixed SSH repair
operation in Linux System Mode and does not require another release ZIP.

Recovery checks root ownership and write permissions of the deployed version and
configuration, service executable paths and accounts, the managed database and data
link, effective listening address, TLS configuration, file access policies, and an
HTTP 200 response from the local health endpoint. Only after all checks pass does it
atomically publish a schema 2 installation record with a new installation identity.
Existing records are never overwritten. Data, services, and certificates are preserved.
The installed certificate is recorded as custom so later repair preserves its identity;
no previous version is inferred from unrelated directories.

If verification fails, inspect the repair operation's diagnostic details. A stopped
or inconsistent installation must be repaired before its managed state can be recovered.

## 桌面 HTTPS 证书信任

桌面登录在发送凭据前探测登录端点。遇到有效但未受系统信任的自签名证书时，显示服务器地址、主题、签发者、有效期和 SHA-256 指纹，由用户选择信任或取消。确认记录保存于本机应用数据目录的 `RelaxKonOS/servercenter/tls-certificate-pins.json`，仅适用于相同服务器地址、端口和证书指纹，不修改操作系统信任库。登录、API、上传和 SignalR HTTP/WebSocket 连接共用该记录。证书变化时停止连接并展示新旧指纹重新确认；过期、主机名不匹配或其他证书链错误仍拒绝连接。拒绝 HTTPS 证书后不会自动降级到 HTTP。

## 修复局域网自签证书

服务器中心的“修复当前安装”重新应用当前版本的服务配置并执行健康检查，默认保留现有 TLS 证书。
局域网 IP 改变时，可勾选“修复时重新生成局域网自签证书”，填写访问用的 IP 或域名（逗号分隔），例如
`localhost,127.0.0.1,192.168.1.5`，然后执行修复。此操作适用于 Linux/Windows 系统服务安装，
会替换安装证书并重启服务；客户端需要核对并重新信任新证书。未勾选时保持原证书。
修复保留已记录的监听地址、端口及数据，不自动将局域网监听切换为回环监听。
此功能需要包含上述更新的客户端与服务器部署脚本；旧安装应先升级服务器部署脚本所在的版本。

独立服务的路径、服务标识、协议版本和实机验收清单见 [独立组件服务进度](../docs/services/ServerProcessSupervision.md)。Windows 专用宿主入口随 Helper 发布，组件安装时复制完整发布目录到独立宿主目录；Server 与 Helper 必须使用本轮协议 1.0。

旧版本的 Helper 子进程不采用兼容接管：升级停止旧 Helper 后，按当前接口重新启动组件以注册独立服务。Linux FRP 安装来源由 root 写入 `/etc/relaxkonos/frp-archive-root`，Helper 对上传包执行发布 SHA-256 校验，只从固定 FRP 发布资产导入两个运行时二进制。

### Linux 发行版适配验证

Debian 13 与 Linux Mint 的安装预检、发布清单和 Samba 权限助手使用相同的支持范围。Mint Debian Edition（LMDE）不在本次支持范围内；不会仅凭 `ID_LIKE=ubuntu/debian` 放行其他发行版。Linux 仍需 systemd、glibc、PAM，以及所选功能需要的 APT/UFW 等依赖。发行版识别的自动检查不替代目标系统上安装、升级、登录、终端及系统管理功能的实机验收。

Docker Engine 内置安装使用固定的官方 APT 软件源：Debian 13 → Debian Trixie，Mint 21.x → Ubuntu Jammy，Mint 22.x → Ubuntu Noble。仍需在安装时显式授权 Docker 访问；已存在的外部运行时和冲突软件包不会自动接管或卸载。参考 [Docker Debian 安装说明](https://docs.docker.com/engine/install/debian/)和 [Mint 版本基础](https://linuxmint.com/download_all.php)。

Linux SSH 提权支持 sudo 和 su：先验证当前账号的 sudo 授权，失败后使用同一管理员密码尝试 `su` 到 root。Debian 禁止 root SSH 登录且普通账号没有 sudo 授权时，可填写 root 密码进行检查和系统维护。探测字段 `privilegeElevationAvailable` 表示存在 sudo 或 su 工具，实际授权在执行时验证。su 命令参数按 Bash 参数逐个转义，部署引擎标准输入为 `/dev/null`；密码不进入命令、文件或日志。提权命令总是在当前账号 `PATH` 之前补上标准管理目录 `/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin`：`su` 不重置环境，而非登录 SSH 会话的 `PATH` 通常到 `/usr/bin:/bin` 为止，否则以 root 运行的引擎会把 `/usr/sbin` 下已安装的 `visudo` 等工具判为缺失并拒绝安装。系统安装仍需 sudo/visudo 供运行时 Helper 使用，缺少依赖时按预检提示安装。

## Windows 系统版证书续期服务

系统版安装器将 RelaxKonOSCertificateRenewal 注册为 LocalService，启用独立服务 SID，随自动启动选项设置启动方式。安装时复制独立的模块选择和存储配置，不复制 JWT、Guardian 或 Helper 凭据。服务能写入受管证书目录、Server 数据目录下的直接文件（包括共用的 SQLite 数据库）并使用 LocalService 的模块管理锁。它与 Core 属于同一数据库信任范围。该服务没有 Helper 管道授权。个人版不注册此服务。

升级、修复和卸载会停止该服务。安装器检查运行时配置中的 RelaxKonOS.CertificateRenewalService 标记，拒绝向缺少此能力的旧程序注册该命令。回滚目标也需要具备此能力。服务启动验证会核对固定参数、运行账号与进程路径。尚未在 Windows SCM 上确认实际续期。

## Linux 系统版持续任务与切换

切换前核对入站到期、Docker、Guardian 心跳、FRPC、证书续期、PostgreSQL 备份、订阅刷新七项能力。Server 的 runtimeconfig.json 必须有对应布尔标记，服务安装脚本必须包含配套的启动命令。安装检查目标，配置检查当前版本，带包修复检查新程序和保留的服务安装脚本，升级和回滚还检查切换失败时要恢复的版本。缺少能力时在暂停定时器前拒绝，不会通过删除监控服务或定时器来继续切换。SSH 启动器拒绝使用缺少当前检查的系统引擎。直接安装服务也需要随包的 deployment/verify-release-inventory.py。

不要把入站恢复变量写进安装器会重新生成的 server.env、Core 或到期服务主文件。按下文的恢复说明将同一套配置分别交给两个独立的 systemd drop-in，核对两项服务后再部署。检测到生成文件中仍有恢复配置时，先处理这些配置。预检不会代替业务恢复验证。

自动启动只决定下次开机行为。本次部署会启动所选服务和三项定时器，逐项检查当前活动状态和开机策略。关闭自启后重启主机会中断这些任务，安排维护前请确认需要持续运行的任务有后续启动计划。见[验收范围](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#workers-1042)。

## Linux 系统版服务名称核验

启动器在读取已安装实例的状态和结果时，按固定名称查询 systemd 的 FragmentPath。仅列出配置路径位于 /etc/systemd/system 且名称匹配的 Server、Helper、代理凭据到期服务、Docker、Guardian 心跳与 FRPC 监控服务、证书续期、PostgreSQL 备份及订阅刷新的三组定时器和一次性服务。Guardian 还需安装记录标记启用。服务名称只说明查询到相应单元，不表示单元健康、任务完成或可授权卸载。未安装的实例和 Linux 个人版返回空清单。

### Windows 系统版订阅刷新

Windows 个人版与系统版切换版本时，安装器锁定来源和父目录并核验活动主机身份，缺失或无效时中止切换。两种模式的主机配置、系统版的 Helper 配置及续期、订阅、代理到期和隧道监测配置均在本地 NTFS 同目录创建带受保护访问控制列表的临时文件，写入后原子替换。SYSTEM 与当前个人版用户或系统版管理员组有完全控制权。系统版仅为对应服务 SID 额外授予所需配置的读取权，`helper.json` 不添加服务读者。

升级和回滚先从读取安装记录的同一文件句柄计算摘要，候选服务通过健康检查后，安装器在替换记录前复核原件。发布失败时，只有还能打开、锁定并确认原记录完全一致，才重新激活切换前的版本并检查健康。若记录已经改变、无法读取或回查结果不确定，请先核对安装记录、`current` 联接和实际服务路径，再决定如何恢复，勿直接重试卸载。个人版登录启动项在记录提交后更新，启动项写入失败不会回退已提交的版本。这里覆盖可捕获的升级与回滚错误，不保证突然断电后自动恢复。

在 Windows 上用 `Tests/Deployment/WindowsConfigurationPublicationChecks.ps1` 验证临时目录的配置保护和占用处理。跨版本实机验收仅在空白 Windows 测试机上用管理员 PowerShell 7.5 以上执行 `Tests/Deployment/WindowsTunnelWatchActivation.ps1 -PreviousBundle <旧包解压目录> -Bundle <新包解压目录> -ConfirmMachineChanges`。两个版本都须包含独立监测服务。测试真实安装和移除系统版并清空本次测试数据，使用本机回环与合成目标，不连接 FRP 对端。在另一轮空白环境中加上 `-ExerciseFailedActivation`，将改测升级后回滚时监测配置被占用，检查服务自动恢复、安装记录不变、解除占用后重试成功和完整卸载。另可加 `-ExerciseRecordLock` 在第一次回滚时以只读方式占用安装记录，验证候选通过健康检查后提交失败、原服务恢复与解除占用后重试。两个开关可同时使用。

Windows 系统版安装 `RelaxKonOSTunnelWatch`，使用 LocalService、独立服务 SID 和 `appsettings.tunnel-watch.json`。标准 Guardian 服务启用时安装器写入 `GuardianHeartbeat=true`，告警开启时该服务在 Core 停服期间独立记录 Guardian 心跳。未配置隧道目标时 Helper 不开通监测管道，不向观察进程提供管理密钥。隧道、Guardian 和 Docker 均关闭时服务待命。要启用隧道离线监测，在当前版本受保护的 `server\appsettings.host.json` 的 `EventAlerts` 节设置 `TunnelDefinitionId` 和 `TunnelServiceId`，可将 `TunnelSampleSeconds` 设为 5 至 60 之间的整数。两个 ID 分别取自受管定义和它绑定的实际服务。用当前完整包的安装器对同一安装执行 `-Action configure`，核对服务和 Core 的健康状态。删除两项 ID 后重新执行配置即可停用。单独设置 Core 进程环境变量不会授权离线服务。需要默认事件库 `data/event-alerts.db`。

服务配置仅允许管理员、系统和该服务 SID 读取。启用时，监测进程以只读方式查询主库并写入事件库。与续期和订阅服务一样，SQLite 及其旁文件需要 Server 数据目录的直接文件修改权限，授权不传入业务子目录。安装器生成独立管道密钥，Helper 仅返回指定实例的运行与登录状态、启动时间及应用身份。保留卸载保存公开目标、采样间隔和启用开关，重装时重新生成密钥。个人版不安装此服务。

<a id="docker-watch-windows"></a>
Windows 系统版 Docker 监测默认关闭。只读服务状态监测使用 `EventAlerts.DockerServiceProbeEnabled`。启用时设置为 JSON 布尔值 true。可用 `DockerStoppedSamples` 指定连续停服次数，范围 2 至 10，默认 3。单独设置次数或采样间隔不会启用监测。该模式只读本机 SCM 和运行进程信息，不要求访问 Docker API 管道。

在受保护的 appsettings.host.json 的 EventAlerts 下设置 DockerPingProbeEnabled、DockerVersionProbeEnabled、DockerApiProbeEnabled、DockerInventoryProbeEnabled、DockerContainerListProbeEnabled、DockerImageListProbeEnabled、DockerNetworkListProbeEnabled、DockerVolumeListProbeEnabled、DockerNetworkInspectProbeEnabled 中所需的布尔值。DockerSampleSeconds 取 5 至 60 的整数。指定资源检查只接受 DockerContainerInspectId、DockerContainerStatsId、DockerContainerLogsId、DockerTargetNetworkInspectId 的 64 位小写十六进制 ID，DockerImageInspectId 的完整 sha256 ID 或 DockerVolumeInspectName 的本地卷名。删除不再需要的键后重新执行 -Action configure，核对 Core 和独立服务的配置。仅开启 Docker 不会向服务分发 Helper 密钥。需要默认事件库。主动 API 探测还需要两个服务身份都能直连本机原生 docker 服务。Docker Desktop 代理不满足此条件。

空白测试机可在 WindowsTunnelWatchActivation.ps1 的正常升级与回滚流程中增加 -ExerciseDockerWatch，检查开启 Docker 服务状态和 ping 后再禁用时两份配置、私有 ACL 和隧道通道撤销。该检查不能证明请求已送达引擎。

安装器检查 Server 的 `RelaxKonOS.DockerServiceAndApiWatch`、`RelaxKonOS.TunnelWatchService` 和 `RelaxKonOS.GuardianHeartbeat` 布尔标记。启用 Guardian 时还须检查 Agent 的同名心跳标记。升级与回滚还会检查当前版本是否能在切换失败后恢复运行，不支持该服务的包不能用于该版本对的直接切换。先验证保留卸载和重装所需的业务凭据与安装身份，再计划跨此边界的部署。可在空白 Windows 测试机运行 [WindowsLauncherRemovalAcceptance.ps1](../Tests/Deployment/WindowsLauncherRemovalAcceptance.ps1)，传入完整解包目录 `-Bundle`、启动器路径 `-Launcher`、`-ExerciseTunnelWatch` 和 `-ConfirmMachineChanges`。该检查使用不存在的测试定义，不验证真实 FRPC 登录。

161 起安装 RelaxKonOSSubscriptionRefresh，使用 LocalService、单独的服务 SID 和 appsettings.subscription.json。服务与 Core 共用 SQLite，允许写 Server 数据目录的直接文件、代理配置的 profiles 子目录和代理日志。服务不具备 Helper 管道权限。仅在管理员[授权订阅](../docs/proxy/recovery.md#windows-系统版定时更新草稿)后运行任务。卸载前须撤回授权。

系统版安装和修复检查候选程序，升级和回滚同时检查当前与目标程序的能力。除证书、订阅和监测服务标记外，Server 的 runtimeconfig.json 必须包含布尔值为 true 的 `RelaxKonOS.InboundRecoveryPolicy`。无法执行共享恢复策略的旧包不能作为升级时的回退版本或回滚目标。Windows 个人版不安装这两个服务。

### 在隔离 Windows 上验收原生订阅刷新

使用 Windows 11 x64、PowerShell 7.6 管理员会话和空白虚拟机。全新安装 Windows 系统版，使用回环 HTTP、内置 Proxy 和 SQLite，关闭 Guardian。验收脚本要求指定安装 ID，不要在已有业务数据、代理程序或订阅授权的机器上运行。

1. 将 [Windows 测试项目](../Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests/RelaxKonOS.ModuleHost.Windows.Tests.csproj)按 win-x64 自包含发布，压缩输出目录内的文件为 stateless-feed.zip。在构建机上取得该文件的 SHA-256。
2. 下载[仓库清单](../Shared/RelaxKonOS.Protocol/Proxy/MihomoRuntimeManifest.cs)指定的官方 mihomo-windows-amd64-v1.19.30.zip。使用文件名 stateless-mihomo-windows-amd64-v1.19.30.zip。与上述测试归档和 [WindowsSubscriptionAcceptance.ps1](../Tests/Deployment/WindowsSubscriptionAcceptance.ps1)、[WindowsSubscriptionNative.ps1](../Tests/Deployment/WindowsSubscriptionNative.ps1) 一同放到虚拟机上仅管理员和 SYSTEM 可写的目录。
3. 运行 WindowsSubscriptionAcceptance.ps1，传入 -Bundle 解压后的 Server 包目录、-ExpectedInstallationId 本次安装 ID、-NativeFixtureSha256 构建机上的测试归档摘要和 -ConfirmMachineChanges。省略 -NativeFixtureSha256 会选择独立的中断恢复用例。两次测试需要各自全新的安装。
4. 发行包解压位置必须在安装与数据目录之外。脚本核对 SQLite 组件摘要后从发行包加载，避免当前 PowerShell 锁住安装目录。存在订阅策略时，保留和清空两种卸载都要被策略检查拒绝，且服务进程不变。脚本使用临时 LocalService 和已有密钥环加密两条公开测试来源，随后退出并删除测试服务。订阅测试仅请求 httpbingo.org 的固定 HTTPS 测试内容，路由示例不含账号与凭据。脚本校验官方包摘要后放置临时版本文件和合成安装记录，直接写入测试数据库，使用实际服务验证离线和在线刷新。没有通过安装 API 安装或激活 Mihomo 服务。
5. 在 Core 和订阅服务停止后，脚本只对两条已完成的测试记录回拨一个时段并调整测试订阅更新时间。分别由停服执行器和 Core 接回，核对新旧操作号、回执及草稿内容，确保配置保持停用。全程不调整系统时间。
6. 核对测试策略、临时服务和版本目录均已移除。脚本会启动 Core 并保留测试记录。226 版起，仍有测试订阅会阻止清空。复核后可按本次安装 ID 保留数据卸载，下一次测试使用新的隔离环境。若运行时目录出现意外内容，应先核实来源。

### 在隔离 Windows 上验收私有 ACME 离线续期

仅在可清空的 Windows 11 x64 测试机，以 PowerShell 7.6 管理员运行 [WindowsAcmeAcceptance.ps1](../Tests/Deployment/WindowsAcmeAcceptance.ps1)。使用全新 WindowsSystem 版本、回环 HTTP 或自签回环 HTTPS、关闭 Guardian。首次健康检查通过立即停止 RelaxKonOSServer、RelaxKonOSSubscriptionRefresh、RelaxKonOSCertificateRenewal，确认未产生扫描记录。不要对已有证书或账户的安装运行此脚本。

1. 发布 Tests/Server/RelaxKonOS.ModuleHost.Windows.Tests，使用 Release、win-x64、自包含模式，将输出目录的内容压缩成 stateless-cert.zip，单独记录 SHA-256。
2. 在仅管理员和 SYSTEM 可写的目录放入脚本、测试程序 ZIP 和 Let's Encrypt Pebble v2.10.3 的 pebble-windows-amd64.zip、pebble-challtestsrv-windows-amd64.zip。两个工具的归档摘要固定在脚本内。使用空闲的回环端口 5002、8053、8055、14000、15000。
3. 指定原安装包展开路径 -Bundle、实际安装标识 -ExpectedInstallationId、测试程序包摘要 -FixtureSha256 和 -ConfirmMachineChanges。脚本重新调用系统服务安装器生成私有 CA 配置，测试服务端点仅在回环监听。临时测试进程提供 HTTP-01 文件端点，测试程序用内置 ACME 实现申请首次证书。第二次申请由安装的续期服务执行。
4. 检查换发前后版本、账户引用、证书与密钥匹配、扫描和操作 ID、Core 接回后的健康状态及回执。测试结束后会停止临时进程并清除测试 CA 的 HTTPS 服务端私钥。短期业务证书、账户和回执保留在测试安装中，平台清空预检应拒绝。验收完恢复虚拟机快照，或单独退役本次测试数据和安装。

自签 HTTPS 模式使用 localhost 和 127.0.0.1 作为引导身份。首次签发有效期 160 秒，验收工具通过生产仓库预置 Kestrel 默认绑定。临时启动 Core 并用域名 SNI 和直接 IP 分别验证首次叶证书，再次停服，等独立服务换发。Core 接回后两类新连接都须出示新版本的 SHA-256 指纹并通过 /healthz。回环就绪轮询允许自签证书，独立握手核验仍检查实际叶证书的指纹、有效期和 SNI 名称。

停服换证与到期补报使用独立的一次 HTTPS 安装。给 `WindowsAcmeAcceptance.ps1` 增加 `-ExpiryCredential`，传入仅本机使用的临时测试管理员 PSCredential。不要和手动重试、转移、撤销或 Nginx 选项组合。还需空闲回环端口 14002。目录转发程序固定连接本轮 Pebble 叶证书，只移除目录中的可选 `renewalInfo`，保留 ACME 原始请求地址、User-Agent、订单和 HTTP-01 验证。

本组两张证书的有效期都设为 86,580 秒，Core 和独立服务用相同的一天提醒期。首次绑定后用 HTTPS 检查尚无告警，停 Core 等待 LocalService 首次扫描。扫描必须先记录旧证书进入提醒期，再由同一服务完成换证。恢复 Core 后检查默认监听和 SNI 证书、续期操作、关联扫描编号的提醒和恢复事件。再次重启 Core 后复查事件、告警编号及扫描记录不变。不要调整系统时钟。

在 HTTP 模式的同一隔离安装继续运行 [WindowsAcmeRetention.ps1](../Tests/Deployment/WindowsAcmeRetention.ps1)。传入相同的 -Bundle、-ExpectedInstallationId、-ConfirmMachineChanges，并用 -CertificateId 指定首次签发输出的测试证书 ID。此脚本会实际调用清空卸载并预期拒绝，然后执行保留卸载和原包重装。仅在专用、可清空的测试机上执行。核对两个版本、账户、日计划和操作回执的文件摘要，以及 Core 和独立服务的 CA 配置。测试程序已退出，重装后不提供持续可用的 CA 或 WebRoot 服务。

必须从新的 PowerShell 进程启动保留重装验收。签发脚本加载了安装目录中的 SQLite 原生库，同一进程继续卸载会占用 DLL。

Windows 正式卸载入口在提权和停服之前核对当前 PowerShell 进程已经映射的模块路径。如果模块来自安装根或本次要清空的数据根，先退出占用文件的进程，再从新进程运行卸载。该检查覆盖调用者自身已映射的 DLL，不能检测其他进程的全部文件锁。

Windows 和 Linux 的平台卸载共用私有管道命令 `coordinate-system-uninstall` 和 `coordinate-user-uninstall`。Server 依据运行系统选择路径规则，拒绝重叠的程序与数据目录。Windows 个人版不接受系统 Guardian 选项。调用端负责核对实际文件身份和服务归属。

Windows 两种模式在命名互斥锁内启动独立的卸载协调进程。系统版在 Program Files、个人版在 LocalAppData 新建随机目录，只复制当前发行版的 Server 程序、依赖说明、运行配置和顶层 DLL。协调器从该目录启动，避免锁定待删除的版本目录。引擎核对程序、数据和 Server 目录的卷号与文件编号、当前版本链接、安装记录和主要程序文件摘要。系统版还绑定服务命令、账户与启动类型。停止写入后复核，独立 Guardian 交接或删除与平台程序移除分步确认。个人版只在移除程序阶段请求专属 Helper 的 UAC。

在两种 Windows 模式中，卸载引导程序用同一 PowerShell 宿主另起[临时目录管理进程](windows/RelaxKonOSUninstallWorkspace.ps1)。它独占创建本次目录，核对卷号、文件编号和副本摘要，并保持副本只读。引导程序在启动协调器前核对目录身份。正常结束或引导程序异常退出使标准输入管道关闭，管理进程随后清理自己复制的文件。只处理本次创建并核对过的单链接文件，不递归删除目录，不扫描历史目录。遇到共享冲突时，先核对并清理其余副本，再轮流重试受阻文件，共用 30 秒的重试时限。存在未清理的副本时仍报告清理失败。若有外来文件、共享冲突持续超过重试时限、目录被替换或管理进程也被终止，可能仍需人工核实。主机突然断电不保证临时目录自动清理。清理错误不表示已执行的移除操作被撤销，请先核对卸载回执和实际安装状态。

普通用户可运行 `python Tests/Deployment/windows_uninstall_workspace_checks.py --bundle <解压后的同版 Windows Server 目录>`，核对占用释放、重名保护、外来文件和父进程退出。使用真实个人版协调器与临时路径，停在冻结请求，不调用实际服务操作。个人版另由外部进程占用协调器 EXE 和主 DLL，在引导进程退出后检查其余副本先移除、两份文件释放后目录消失。系统版中断复验可使用 `-InterruptAt BeforeDetach`。要同时注入文件占用，仅在空白隔离虚拟机以管理员 PowerShell 7 运行 [WindowsCoordinatorLockChecks.ps1](../Tests/Deployment/WindowsCoordinatorLockChecks.ps1)，传入 `-Bundle <解包目录> -ConfirmMachineChanges`。脚本会安装系统版，在数据联接移除后占用同样两份副本并中断引导进程，检查清理结果后验证保留身份、重装并清空测试安装。

清空前，协调器在停服后建立台账基准，每项删除开始前再次检查。平台程序移除前保存重装身份和允许保留的证书策略，程序移除后将原安装记录标成已卸载。若此时发现新的未决事务，数据清空步骤失败，已确认的程序移除仍记入回执。排除未决事务后可按原身份重装。成功清空时上述身份随数据一同删除。协调器退出后核对并回收临时目录。强行终止进程时临时目录可能残留。

### 在隔离环境验收组件和业务数据卸载

验证已停用的 Compose 自定义目录时，Linux 个人版在 `Tests/Deployment/linux_user_stateless_acceptance.sh` 的包和摘要后传入 `false --compose-storage`。Linux 系统版的默认隔离启动验收也会短暂覆盖目录并恢复默认。Windows 系统版在空白虚拟机以回环地址、关闭 Guardian 安装后运行 `Tests/Deployment/WindowsDeploymentRootAcceptance.ps1 -ComposeStorage -ExpectedInstallationId <安装号> -Bundle <包目录> -ConfirmMachineChanges`。脚本完成后保留已重装的实例，须另用同一安装号确认清空。详见[清空保护](../docs/applications/RelaxKonOS.DockerManager.md#平台清空时保护-compose-源文件)。

Linux 个人版使用[个人版验收脚本](../Tests/Deployment/linux_user_stateless_acceptance.sh)，在包和 SHA-256 后传入 `false --backup-orphans`。脚本使用独立临时 HOME，停服后写入无清单的模拟密文和暂存文件，重启与保留数据重装后检查摘要、原身份及清空阻断，最后移出测试夹具并清空安装。该场景不要求恢复密钥，也不验证解密。

<a id="certificate-uninstall"></a>

两种系统版可在保留数据卸载时通过[入站凭据评审与授权](../docs/applications/RelaxKonOS.ProxyServer.Design.md#停服后的单条入站凭据交接)移除一条已停用且没有发布、回滚或有效订阅引用的凭据。也可选择一条[无凭据的代理用户记录](../docs/applications/RelaxKonOS.ProxyServer.Design.md#停服后的单条代理用户交接)、一条[已撤销的入站订阅](../docs/applications/RelaxKonOS.ProxyServer.Design.md#单条已撤销入站订阅的移除)或一条[已禁用且无引用的入站草稿](../docs/applications/RelaxKonOS.ProxyServer.Design.md#停服后的单条入站草稿交接)。也可使用[空账本的卸载专用评审](../docs/applications/RelaxKonOS.ProxyServer.Design.md#空入站账本的处置)封存回执并处置空账本。五类共用一个授权位置，最近的授权生效。Linux 传入 `--inbound-authorization <authorizationId>`，Windows 传入 `-InboundAuthorization <authorizationId>`。这一项排在证书之后，与其他记录共享 16 项上限。禁止与清空数据或恢复计划组合。核对第 6 阶段的凭据目标 `proxy.inbound.<32 位 ID>`、代理用户目标 `proxy.principals.<32 位 ID>`、订阅目标 `proxy.inbound-subscriptions.<32 位 ID>`、草稿目标 `proxy.inbound-drafts.<32 位 ID>` 或空账本目标 `proxy.inbound-retirement.<计划号中的 32 位 ID>`，并核对重装后的对应计划回执。不要把一次性授权写入日志。

Linux 系统版和 Windows 两种模式通过[逐张证书卸载评审](../docs/applications/RelaxKonOS.CertificateManager.md#卸载时逐张授权删除证书)取得一次性授权后，Linux 传入 `--certificate-authorizations <id[,id...]>`，Windows 传入 `-CertificateAuthorizations <id[,id...]>`。每张叶证书单独授权，按执行顺序用半角逗号连接，不重复选择同一证书。仅支持保留数据卸载，不与清空或续跑合并。每张证书各占一项，与其他记录共享 16 项上限。证书在模板实例之后、入站目标之前处理。仅在受控终端传递授权，避免记录参数。第 6 阶段报告材料移除结果不确定时，须先检查文件与回执。

Windows 个人版双证书交接使用隔离虚拟机上已有的一次性本地管理员账号，在非提权桌面用 PowerShell 7.5 或更高版本运行 `Tests/Deployment/WindowsStatelessAcceptance.ps1 -Mode windowsUser -Bundle <解包目录> -ExerciseCertificateUninstallOnly -ConfirmMachineChanges`。通过安全提示输入当前账号密码，或用 `-PersonalOwnerPassword` 提供 SecureString。脚本按证书和评审修订申请权限，不更改个人版账号组。两次安装与两次卸载需在桌面确认专属 Helper 的 UAC。检查 Kestrel 换绑、两个独立移除回执、保留证书文件摘要、身份与授权重放，最后用新计划清空本次安装。[第 668 轮](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-certificate-668)已通过个人版普通桌面验收。

组合授权时先确认入站草稿、当前发布、回滚版本和待发布配置均未引用所选证书。删除凭据不解除证书引用。签发证书授权后若编辑过入站账本，须重新评审。任一授权在停服前失效都会阻止整份请求。停服后按目标分别提交，第 6 阶段先处理证书，再处理凭据，后项失败不会撤销前项。重装后按两个业务计划号分别核对回执。

代理用户客户端专项使用 Linux 隔离引导参数 `--principal-desktop` 或 `--principal-android`，驱动 `linux_uninstall_clients.py` 的 `kind` 取 `principal`。Windows 系统版桌面脚本使用 `-ExerciseInboundDesktopOnly -InboundPrincipal`，移动端驱动 `android_system_handoff.py` 使用 `--kind principal`。两种系统版均使用独立测试账号和引导证书。验收要求卸载后代理用户回执只对应选中记录，两条凭据和原使用者均保留。

已撤销订阅的客户端专项使用 `--subscription-desktop`、`--subscription-android` 和 `linux_uninstall_clients.py` 的 `kind="subscription"`。Windows 系统版分别使用 `-ExerciseInboundDesktopOnly -InboundSubscription` 和 `android_system_handoff.py --kind subscription`。仅在隔离环境运行。核对评审中的订阅 ID 与关联凭据、取消、撤销和旧授权拒绝。重装后只应通过订阅接口查到目标回执，另一条订阅、两条凭据和原使用者均须保留。

停用草稿的客户端专项使用 `--draft-desktop`、`--draft-android` 和 Linux 驱动的 `kind="draft"`。Windows 系统版分别使用 `-ExerciseInboundDesktopOnly -InboundDraft` 和移动端驱动的 `--kind draft`。隔离环境会生成一张短期自签名证书，验证有凭据引用的草稿不可选，修改确认内容或重新保存配置后不能沿用旧评审。交接完成后，核对选中草稿的回执、递增后的配置修订、未选草稿和两条凭据。确认原证书指纹未变，且可重新评审删除。Windows 脚本随后以单独的证书授权清理测试证书。

空入站账本处置使用独立的系统版用例。Linux 启动参数为 `--retire-desktop` 或 `--retire-android`，驱动使用 `kind="retire"`。Windows 桌面用 `-ExerciseInboundDesktopOnly -InboundRetirement`，Android 驱动用 `--kind retire`。在全新的隔离安装保存一次空配置并确认清空预检仍阻止卸载。客户端核对修订、回执数和计划号，先取消再发起新的评审并确认。保留数据重装后，取消的计划应无回执，已确认的计划应有回执，原保存请求应返回同一操作号且不重建活动账本。最后通过产品卸载入口清空测试安装。

Linux 系统版可将默认受管目录的单次授权交给 `--nginx-retention-authorization ngx-…`，仅可用于保留平台数据的全新卸载计划。授权属于最后一个业务目标，不能与清空或旧计划续跑同时使用。中断后先在同一安装下重新登录并核对原计划回执，按[恢复步骤](../docs/applications/RelaxKonOS.WebServerManager.Design.md#独立处置-linux-系统版保留内容)重新授权。

在安装了发行版 nginx 包的 Ubuntu 上，可用私有挂载命名空间运行 [systemd 隔离引导](../Tests/Deployment/linux_system_guardian_boot.sh)，在包摘要后追加 `--nginx-retention`。由 root 通过 `unshare --mount --propagation private` 启动脚本。测试使用独立网络、可写的 /usr 覆盖层和仅含 nginx 的 dpkg 数据库副本。站点和归属标记由夹具创建。依次核对真实卸包、保留重装、HTTPS 授权、撤销与内容变动拦截、按项删除、重装查回执、重放拒绝和最后清空。该用例不覆盖组件中心安装或升级。

另一次独立启动可将参数换成 `--nginx-component`。还需发行版 nginx-common 包的元数据以核实服务单元的归属。取得提权授权后经 HTTPS 查询组件状态、冻结已安装的包、核对程序摘要，通过安装任务移除 nginx。检查重复请求返回同一操作号，核对组件回执和服务进程号，再走保留重装与独立处置。

跨端验收使用 `--nginx-desktop` 或 `--nginx-android`，之后附 SSH 操作者独占的 `/var/tmp/rk-nginx-clients.<随机串>` 空目录（权限 0700）。与私有启动并行调用 [交接驱动](../Tests/Deployment/linux_uninstall_clients.py) 的 `exercise`，指定 `kind="nginx"` 和单个客户端。通过私有套接字转接隔离系统的 HTTPS，核对自签名证书指纹。测试在客户端取消评审、签发后撤销、再次签发，保持交接界面直到平台移除，检查授权隐藏和撤销结果提示。随后在重装后的服务端按原计划核对回执。不要把临时目录内容或授权原文写入日志。

要在平板交接后由桌面端查原回执，使用 `--nginx-android-desktop` 和同样的私有目录。驱动传入 `kind="nginx"`、`tablet_transport` 和 `receipt_desktop`，分别指定专用平板和桌面测试程序集。桌面端在重装后创建新会话，按本次平板的计划号和目标编号核对回执修订及空清单。

Windows 两种模式可在移除 Nginx 程序后，单独选择[一个已核验的保留目录](../docs/applications/RelaxKonOS.WebServerManager.Design.md#独立处置-windows-保留目录)。取得目录专属授权后传入 `-NginxRetentionAuthorization <authorizationId>`，排在所有其他记录之后并计入 16 项上限。个人版须保持专属 Helper 可用，卸载时在非提权桌面为受保护目录额外确认一次 UAC。五分钟授权期限不会延长。仅支持保留数据的新卸载计划。请勿将授权写入日志、脚本或工单。Windows 隔离机验收用 `-ExerciseNginxRetentionOnly`，首次安装 Nginx 前必须没有 Web Server 存储目录，并验证清单查询不会创建目录。旁置固定摘要的 `nginx-1.30.6.zip`。系统版另用只读命令逐一验证文件和目录证明可读却不共享删除时被拒，释放后原授权可用，服务进程未重启。个人版用 `-Mode windowsUser`，从本机管理员的普通权限桌面运行，按提示确认专属 Helper 和目录处理。脚本使用在线安装接口移除 Nginx 组件，核对原始配置摘要与样例首页的目录条目，不改写受保护的目录。占用场景只调用只读预检，须先验证第二次打开发生共享冲突。可在专属 Helper 运行、只存在一个无中断记录的测试保留目录时，由普通所有者运行 `RelaxKonOS.ModuleHost.Windows.Tests.exe --inspect-personal-nginx-retention`。退出码 69 表示普通账号请求独占后仍允许其他读取者，不能据此判定 Helper 错误接受了被锁文件。

两种模式均可另选 `-ExerciseNginxRecoveryOnly`。此项允许保留启动器的 `deploy.lock` 和 `operations` 历史，结束时核对文件名和摘要。已有组件清理回执仍会阻止测试。脚本依次锁定子目录、根目录和恢复记录，验证停服后的部分移除、仅剩空根目录和原回执已提交三个阶段。每次中断后重启原 Core，重新登录，拒绝旧授权，按最初计划号查回执并申请新授权。系统版还验证新增文件和同名空目录替换。个人版需在普通桌面配合约 8 次 UAC，保留原专属 Helper 和受保护目录权限，每次重启后用只读 `check-data-purge` 核对清空被阻止。若配置文件仍允许第二个读者打开，单独标记该共享冲突预检为 `SKIP`。目录中断按实际失败回执和磁盘状态判断。不要用整机清空代替恢复。

如需补验普通桌面文件占用，在隔离测试机为 `-Mode windowsUser -ExerciseNginxRetentionOnly` 或 `-ExerciseNginxRecoveryOnly` 加上 `-WaitForNginxReader`。看到 `READY WindowsUser waiting for exclusive MIME reader` 后，由同一账号的管理员进程在 60 秒内只读独占唯一测试目录中的 `conf\mime.types`（`FileAccess.Read`、`FileShare.None`）。先确认目录位于 `%ProgramFiles%\RelaxKonOS-Personal\<当前 SID>\webserver\nginx-retained-<32 位标识>`，各级没有重解析点，文件与测试归档相同。普通桌面检测到共享冲突后仅执行只读预检。看到 `PASS WindowsUser locked Nginx configuration refused by read-only preflight before stop` 后立即释放文件，失败或超时也要释放。普通桌面须在 30 秒内确认可读，用同一授权复查成功，核对摘要、Helper 和 Core 进程后才继续卸载。未能复现共享冲突会中止本次测试。

`-ExerciseNginxDesktopOnly` 在同一类隔离虚拟机运行，另需旁置 `WindowsCertificateFixtureClient.ps1`、`desktop` 目录中的自包含 Windows x64 窗口验收程序及其依赖。程序只通过专用管道交接输入，按本次安装的叶证书指纹连接回环 HTTPS。验收覆盖目录选中、取消确认、隐藏和撤销授权、卸载器拒绝旧授权、使用新授权移除、重装后在新窗口查回执。Android 使用 [隔离交接脚本](../Tests/Deployment/android_system_handoff.py) 的 `--kind nginx`，同样需要固定摘要的 Nginx 归档与 HTTPS 夹具。不得把一次性登录材料或授权码写入命令行和日志。

空账本第 6 阶段验收在全新隔离的系统版执行。Linux 使用 `linux_system_guardian_boot.sh "$nspawn" "$bundle" "$digest" --retire-uninstall`，Windows 使用 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle "$bundle" -ExerciseRetirementUninstallOnly -ConfirmMachineChanges`，旁置 `WindowsCertificateFixtureClient.ps1`。需要从客户端发起时，Linux 改用 `--retire-uninstall-desktop` 或 `--retire-uninstall-android`，并追加私有交接目录，驱动使用 `kind="retire-uninstall"`。Windows 桌面端改用 `-ExerciseInboundDesktopOnly -RetirementHandoff` 并指定桌面验收程序，Windows 的 Android 驱动使用 `--kind retire-uninstall`，对应 `-ExerciseInboundAndroidOnly -RetirementHandoff`。先关闭交接窗口核对撤销，再重新授权交给卸载器，停服后关闭窗口应清空授权码并提示撤销结果不确定。用例通过 HTTPS 验证评审用途隔离、撤销和反复提交，核对停服后第 6 阶段目标、回执和摘要文件、重装后授权失效与原操作号，最后清空测试安装。

Linux 系统版已发布入站的处置用 `linux_system_guardian_boot.sh "$nspawn" "$bundle" "$digest" --inbound-runtime "$sing_box_archive"`。仅在全新隔离实例执行，最后清空测试安装。第五个参数是固定 SHA-256 的 sing-box 1.14.3 Linux amd64 归档。用例核对 TLS 叶证书、Core 停服期间独立到期和重启接管，分别验证保留与删除运行时文件时入站业务记录仍在。测试在固定缓存下短暂阻止候选和发布标记写入，另在 Helper 切换过程中按已核对的进程描述符终止隔离实例内的 Core。分别验证拒绝、补偿和成功结果按原操作号恢复。随后逐项移除业务记录，处置空账本，保留重装并核对原操作号和结果。最后验证锁被占用、配置残留、额外链接和共享锁阻止清空，以及仅余合规空锁时清空成功。

Windows 系统版对应入口为 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle "$bundle" -ExerciseInboundRuntimeOnly -ConfirmMachineChanges`，在空白 Windows x64 隔离虚拟机用管理员 PowerShell 7.5 或更高版本启动。脚本旁放置 `WindowsCertificateFixtureClient.ps1`、`WindowsInboundRuntimeFixture.ps1` 和固定摘要的 sing-box 1.14.3 Windows amd64 归档 `sing-box.zip`。此用例要求组件目录不存在，使用回环端口 24443。核对 TLS 叶证书、两种运行时文件选项、独立移除与重装重放。此用例还会阻止两次指定文件写入，另在发布中通过核验过的进程句柄终止测试 Core。核对原发布操作与恢复请求的结果，补偿后检查 SCM 仍为手动启动且服务已停止。通过产品入口清空平台后，测试脚本另行清理本轮新建的组件目录。独立到期、存量连接与 Core 接管由 `WindowsManagedExpiryAcceptance.ps1` 单独验证。

Windows 系统版联合验收在空白隔离虚拟机运行下述脚本的 `-ExerciseInboundUninstallOnly` 场景。Linux 系统版使用隔离引导脚本的 `--inbound-uninstall`。两个场景先用合成授权和不存在的测试数据目录调用包内协调器。核对顺序正确但没有授权记录时退出 66，入站排在证书之前、隧道排在代理之前或同一订阅重复选择时退出 64，均无计划输出且服务进程保持不变。随后生成两张自签名证书和禁用的入站草稿，先检查旧授权和旧删除评审失效，再验证未被引用的证书与一条凭据联合卸载。重装后检查在线删除和关联账户变化，单独授权移除一条无凭据的代理用户，再次重装后核对两类入站回执与保留的归属关系。同一凭据签发三条订阅，其中两条撤销。在线删除第一条，再由卸载器单独移除第二条。第三次重装后核对原签发键失效、第三条订阅和凭据不变，按类型查询三份入站回执。随后验证[启动时的入站核对](#恢复期间在两个服务启动前核对)。[Windows 系统版](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-inbound-startup-674)通过两项新装服务各自的临时进程环境验证旧参照与当前参照。[Linux 系统版](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-startup-673)固定原参照并分别启动旧账本与当前账本。

Windows 系统版证书专项在空白隔离虚拟机用 PowerShell 7.5 或更高版本运行 `Tests/Deployment/WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle <已解压的完整包> -ExerciseCertificateUninstallOnly -ConfirmMachineChanges`。同目录放置 `WindowsCertificateFixtureClient.ps1`。该脚本会创建临时本地管理员、安装回环 HTTPS 服务，按指纹校验 Kestrel 换绑，检查旧评审、重复选择、末项授权撤销和目录变化，按指定顺序移除两张证书并保留平台数据。重装后验证两份回执、单独和整批重放拒绝以及第三张证书后，单独在线删除剩余测试证书并清空测试安装。

桌面证书交接改用 `-ExerciseCertificateDesktopOnly`，其他参数不变。将同一仓库的 Windows x64 自包含 `RelaxKonOS.WindowPreviews.Tests` 发布到脚本同目录下的 `desktop` 子目录。测试在原生 HWND 内启动证书管理器，通过回调确认评审，使用真实提权流程和授权弹窗。授权码从显示控件经私有管道交接。脚本检查已撤销和已替换授权在停服前失效，卸载后关闭弹窗并检查码已清空，再重装验证业务回执。

Windows 系统版证书与 Android 联测使用 [Android 系统版驱动](../Tests/Deployment/android_system_handoff.py) 的 `--kind certificate`，调用 `-ExerciseCertificateAndroidOnly`。两张证书使用 `--kind certificate-batch` 并指定 `--device <模拟器序列号>`、`--desktop <RelaxKonOS.WindowPreviews.Tests.dll>` 或[实体平板专用参数](../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#在实体平板上交接证书和入站卸载授权)，驱动调用 `-ExerciseCertificateRemoteBatchOnly`。依次选中未绑定证书和当前 Kestrel 叶证书，关闭首次交接后核验两张旧授权被拒绝，重新签发后验证目录变更阻断、按序移除、重装后分别取回回执与保留第三张证书。暂存目录需同时提供上文的 HTTPS 客户端、系统验收脚本、完整安装包及解压目录。驱动使用已核验的 SSH 别名、私有回环转发和临时 ADB 通道，核对 Kestrel 叶指纹后交接。详见[Android 证书验收要求](../Client/RelaxKonOS.Client.Android/docs/features/Certificates.md#系统版卸载授权)。

Linux 系统版使用 `--certificate-batch-desktop <私有目录>` 或 `--certificate-batch-android <私有目录>`，依次勾选未绑定证书和 Kestrel 默认证书，核对两次提权、关闭撤销、再次交接和重装后两份回执。单张场景在 [systemd 隔离引导](../Tests/Deployment/linux_system_guardian_boot.sh)中分别使用 `--certificate-desktop <私有目录>` 和 `--certificate-android <私有目录>`，通过 [Linux 驱动](../Tests/Deployment/linux_uninstall_clients.py) 的 `kind="certificate"` 交接。使用与 Compose 联测相同的私有目录及 SSH 约束。服务端在隔离实例内通过 PAM 测试账号签发两张自签名证书，并将其中一张设为 Kestrel 默认。客户端核对该叶证书指纹，撤销首份授权，再交接新计划。平台验证旧授权失效、另一张证书的文件保留、安装身份、重放拒绝和回执后清空测试安装。

Linux 系统版、Windows 系统版和 Windows 个人版可通过 [Compose 项目卸载授权](../docs/applications/RelaxKonOS.DockerManager.md#卸载时删除-compose-项目源文件) 取得一次性授权，Linux 传入 `--compose-authorizations <列表>`，Windows 传入 `-ComposeAuthorizations <列表>`。列表是以半角逗号分隔的单个字符串，每个已下线项目使用单独的授权码。项目不得重复，与其他非浏览器目标共用 16 个名额。预检核对全部目标，第 6 阶段按传入顺序逐项提交。后续项目失败时先核对已完成项，再为剩余项目重新授权。不能合并清空或续跑。Windows 要求 Server 和卸载器均可读本机 Docker 引擎管道。个人版由安装所有者在非提权桌面执行。Linux 卸载器核对安装记录、root 管理的 Docker 访问策略和服务账户实际组成员资格，仅向此次业务预检与协调进程保留已获授权的 Docker 组。引擎不可达、出现引用或项目证据变化时停止。授权值不应写入命令历史和日志。

卸载时移除已校验定义备份，请逐份取得[专用卸载授权](../docs/applications/RelaxKonOS.BackupRecovery.Contract.md#卸载时移除定义备份)。Linux 系统卸载脚本传入 `--backup-authorizations <列表>`，Windows 系统版和个人版均传入 `-BackupAuthorizations <列表>`。Windows 个人版支持单选或按[业务记录处理顺序](../docs/platform/RelaxKonOS.StatelessApplications.Design.md#第-6-阶段可独立选择的业务数据)组合选择。不要在公开日志里记录授权值。按移除顺序用半角逗号连接授权码，不能重复选择同一备份。与其他非浏览器目标共用 16 项上限。限默认备份目录和 Server 数据树内已登记的备份目录，不能同时清空数据或续跑旧计划。没有授权时继续保留。重装后可按原计划查询回执。

要用 Android 控制端交接单份备份或单条隧道记录，先按[隧道交接](../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#隧道定义和空档案卸载交接)或[备份交接](../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#定义备份卸载交接)准备隔离模拟器。仅在已核准安装、重装、清空的空白 Windows 系统版虚拟机上运行。用带已核实主机密钥的 SSH 配置，准备 `C:\rk<编号>`，将本地同一份 `WindowsStatelessAcceptance.ps1` 和已核验的 `server<编号>.zip` 上传到其中，解包到新的 `bundle` 子目录。使用 PowerShell 7 和仅回环转发。不要手工调用内部开关 `-ExerciseBackupAndroidOnly` 或 `-ExerciseTunnelAndroid`，这些分支需要驱动提供的私有管道。在开发机仓库根目录执行以下命令。

```text
python Tests/Deployment/android_system_handoff.py --kind backup --device emulator-<编号> --host <SSH别名> --ssh-config <配置路径> --release <编号> --sha256 <包摘要> --confirm-machine-changes
```

隧道场景将 `--kind backup` 改成 `--kind tunnel-definition` 或 `--kind tunnel-profile`，每次从空安装开始。检查撤销后拒绝、保留密文、同身份重装后的原回执和未选记录，以及旧码重放拒绝。脚本检查模拟器、隔离测试包和安装材料，创建临时普通账号。完成后核对安装目录、服务、测试账号与平台数据均已移除，再清理上传目录。若连接中断先核对机器现状及回执，避免重复卸载。

Windows 个人版的定义备份整机验收使用空白 Windows 虚拟机和本地测试账号的非管理员交互桌面。将 `WindowsCertificateFixtureClient.ps1` 与验收脚本放在同一目录，并与个人版数据根放在同一卷。通过 PowerShell 7.5 或更高版本运行 `WindowsStatelessAcceptance.ps1 -Mode windowsUser -Bundle <解压目录> -ExerciseBackupBatchOnly -ConfirmMachineChanges`，也可以用 `-ExerciseBackupUninstallOnly` 单验默认目录。在隐藏输入提示中输入当前测试账号密码，或从本地传入 SecureString 类型的 `-PersonalOwnerPassword`。三次安装与三次卸载均需在桌面确认专属 Helper 的 UAC。脚本使用固定证书指纹的本机 HTTPS 连接，核对当前账号、进程与控制权，不创建或删除个人版账号。[第 667 轮](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-backup-batch-667)已验个人版自定义目录的单份在线删除、批量移除、重装和清空，未单独执行默认目录场景。

两种 Windows 版本的上述两个场景均先单独在线删除一份备份，拒绝重复提交。保留卸载后重装，分别核对在线删除与卸载删除的回执。仅在当前一次性测试范围内移出测试目录并执行最后的清空。

Windows 系统版可在空白隔离虚拟机通过 PowerShell 7.5 或更高版本运行 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle <解压目录> -ExerciseBackupUninstallOnly -ConfirmMachineChanges`。脚本与数据根须在同一卷。使用 `-ExerciseBackupLockedOnly` 会占用已评审的密文，检查清单已提交而文件未删除时第 6 阶段停止、程序保留、无密钥启动清理和旧授权拒绝。改用 `-ExerciseBackupCustomOnly` 时使用 `data/custom-backups` 并在重装后仅配置目录。跨机使用 `android_system_handoff.py --kind backup-batch`，选择 `--desktop <RelaxKonOS.WindowPreviews.Tests.dll 路径>` 或 `--device <模拟器序列号>`，沿用同一 SSH、安装包和整机确认参数。脚本以 `-ExerciseBackupRemoteBatchOnly` 运行。控制 API 独立验收使用 `-ExerciseBackupBatchOnly`，在同一自定义目录内建立三份备份，检查重复项、无效末项和末项密文变化，按最新、最早的顺序移除两份。重装后核对两份独立回执、逐项和整批重放拒绝、中间一份的密文摘要及清单。改用 `-ExerciseBackupDesktopOnly` 时，在脚本旁的 `desktop` 目录放置 win-x64 自包含的 `RelaxKonOS.WindowPreviews.Tests` 发布输出，使用同一套隔离流程。该场景通过生产 SDK 读回目标、关闭并撤销第一笔授权，再从默认隐藏的 Avalonia 授权窗口读取第二笔，经私有管道交给卸载器。使用限时本地账号和临时密钥，核对错误授权拒绝、停服时移除指定备份、保留重装和回执。最终移出两个测试目录再独立清空平台，清理测试账号和夹具。

测试模板实例交接时，Linux 系统版在[独立引导系统](../Tests/Deployment/linux_system_guardian_boot.sh)中使用 `--deployment-uninstall`（单服务）或 `--deployment-managed-uninstall`（受管多服务）。自定义根分别使用 `--deployment-custom-uninstall` 和 `--deployment-custom-managed-uninstall`。后两项会在临时系统内撤回登记并核对停服前拒绝，恢复登记后检查第 6 阶段、默认目录副本和重装回执。独立秘密目录分别使用 `--deployment-split-uninstall`、`--deployment-split-managed-uninstall`、`--deployment-split-custom-uninstall` 和 `--deployment-split-custom-managed-uninstall`，额外检查秘密根登记、访问权限和同内容文件替换。`--deployment-batch-uninstall` 使用独立秘密根和自定义部署根，将书签、历史与多服务实例的授权倒序传给卸载器，重装后逐项检查回执和旧授权重放。只在隔离环境执行。

Windows 个人版在没有 Docker 的一次性桌面虚拟机使用 `-Mode windowsUser -Bundle <解压目录> -ExerciseDeploymentUninstallOnly -ConfirmMachineChanges`。用 PowerShell 7.5 或更高版本，配套 `WindowsCertificateFixtureClient.ps1` 和下述合成台账。脚本与数据目录需在同一卷。当前本地测试账号在非提权桌面启动，使用隐藏输入提示或 SecureString 类型的 `-PersonalOwnerPassword`。三次安装和三次卸载分别需要专属 Helper 的 UAC。默认场景使用同一目录。改用 `-ExerciseDeploymentLockedOnly` 时分别登记部署目录和秘密目录，锁定密文以阻止第 6 阶段替换文件，核对 Core 已停、专属 Helper 未重启。测试先用相同内容的不同文件重启，确认回执不可用，再恢复原件并按原计划查询。模拟管道只允许当前所有者，模拟 CLI 只供本次测试 Server 首次读取清单。原身份重装后核对回执与未选实例，再移出未选实例并清空。[第 670 轮](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-deployment-670)已验个人版普通桌面的分离目录占用恢复，默认目录场景仍待验。

单服务保留台账需要停用时记录的引擎摘要。缺少该字段的旧保留台账无法通过目录校验。以下合成台账和 Windows 管道替身必须使用同版本测试代码生成，不能用于真实主机。见[台账导出核验](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#retention-engine-1064)。

Windows 系统版在没有 Docker 的空白测试虚拟机使用 PowerShell 7.5 或更高版本。先通过 Server.Tests 的 `--export-retained-deployment <新文件路径>` 生成合成台账，命名为 `retained-deployment.zip`，放在[验收脚本](../Tests/Deployment/WindowsStatelessAcceptance.ps1)同级。指定 `-Mode windowsSystem -Bundle <解压目录> -ConfirmMachineChanges` 后，选择 `-ExerciseDeploymentUninstallOnly`（默认目录）、`-ExerciseDeploymentCustomOnly`（自定义目录）或 `-ExerciseDeploymentSplitOnly`（分别登记部署根与秘密根）。可另起一次测试，选择 `-ExerciseDeploymentLockedOnly`，在第 6 阶段阻止写回秘密文件，检查程序保留、恢复时拒绝同内容替换、恢复原文件后再查询回执。用 `-ExerciseDeploymentBatchOnly` 验证同一故障发生在书签与入站用户之间时的部分提交。重启后核对书签和部署回执，重新授权未执行的入站用户，检查重装后只有新授权对应的入站回执。脚本会安装、卸载、重装及清除测试数据。这些场景均使用只读模拟清单与本地管道，不覆盖真实 Docker。

Windows 系统版在空白、已配置本地 Docker 管道访问的隔离测试机上，使用 PowerShell 7.5 或以上版本运行 [Windows 卸载验收](../Tests/Deployment/WindowsStatelessAcceptance.ps1)，传入 `-Mode windowsSystem -Bundle <解包目录> -ExerciseComposeUninstallOnly -ConfirmMachineChanges`。只创建测试用的已下线项目源文件。验收会创建临时账号、安装并卸载系统版、执行重装与最终清空。

在没有安装 Docker 的专用空白虚拟机可改传 `-ExerciseComposePipeOnly`，通过仅允许本机服务与管理员访问的临时只读管道提供固定清单。此场景另行检查项目卷阻止卸载。它只验证协议与平台交接，不能证明真实 Docker Engine 的兼容性。

在上述无 Docker 的空白虚拟机上，改传 `-ExerciseComposeBatchOnly` 验证两个独立项目授权的顺序、撤销、重放和未选项目保护。此项也使用只读模拟管道。

Windows 个人版的两个场景都在一次性本地账号的非管理员桌面运行，使用 PowerShell 7.5 或更高版本，配套 `WindowsCertificateFixtureClient.ps1`。脚本与数据根需在同一卷。传入 `-Mode windowsUser -Bundle <解包目录> -ConfirmMachineChanges`，根据环境选择一项。

- 已启用本机 Docker 管道的隔离系统使用 `-ExerciseComposeUninstallOnly`。安装所有者须能在不提权时读取管道。
- 无 Docker 的空白虚拟机使用 `-ExerciseComposeBatchOnly`。只读管道限本机当前所有者，只有测试 Server 启动期间临时指定引擎地址。不会修改系统版服务配置。

脚本通过隐藏输入提示或 `-PersonalOwnerPassword` 接受 SecureString，使用证书指纹固定的 HTTPS 连接。两次安装与两次卸载需要专属 Helper 的 UAC。脚本核对个人版 `compose` 目录、原身份重装、未选项目、授权重放与最后清空。[第 669 轮](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-compose-669)已验非提权桌面的只读模拟管道场景，实际引擎仍待验证。

在同样的空白虚拟机上验证桌面端交接时，将 Windows x64 自包含的 `RelaxKonOS.WindowPreviews.Tests` 发布目录放在验收脚本同级的 `desktop` 目录，改传 `-ExerciseComposeDesktopOnly`。测试通过 .NET Framework 4 的 C# 编译器生成只响应固定版本和清单查询的模拟 CLI，仅临时加入测试 Server 的服务环境。它在自定义的两级目录创建两个测试项目，检查桌面端首次撤销、再次签发、选中项删除、原身份重装及保留项目阻止清空。

跨机验证两个项目时，使用 `android_system_handoff.py --kind compose-batch`，保留上文的 SSH 别名、测试目录编号、包摘要和整机验收确认参数。传入 `--desktop <RelaxKonOS.WindowPreviews.Tests.dll 路径>` 运行跨机桌面窗口，或传入 `--device <模拟器编号>` 运行 Android。驱动分别选择 `-ExerciseComposeRemoteDesktopBatchOnly`、`-ExerciseComposeAndroidBatchOnly`。两者都使用隔离虚拟机里的只读管道和模拟 CLI。交接前校验两轮授权码与输入项目逐一对应、顺序不变且互不重复。重装恢复默认配置后，保留的第三个项目仍须阻止清空。可单独运行 `python Tests/Deployment/compose_handoff_checks.py` 检查驱动的授权校验。

验证 Android 交接时，在相同条件下使用上面的 `android_system_handoff.py --kind compose`，脚本会选择 `-ExerciseComposeAndroidOnly`。按[移动端验证要求](../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)准备隔离包。账号和授权码仅通过私有管道交接。运行前应校验已解包的 Server 清单。结束时核对两条临时转发均已关闭。

Linux 系统版可向 [systemd 隔离引导](../Tests/Deployment/linux_system_guardian_boot.sh)的三个位置参数后追加 `--compose-discard`。需在允许启动独立 Docker 实例的 Ubuntu 测试机执行，要求本地 `/run/docker.sock`、`docker` 组、Docker CLI、Compose、dockerd 和已缓存且没有隐式卷的 `redis:8-alpine`。验收从宿主导出该镜像，核对配置摘要，在私有网络、PID 和挂载命名空间运行独立引擎。仅将该引擎的套接字绑定到临时系统。安装器开启 `--docker-access`，PAM 用户创建并下线随机项目，确认源文件阻止清空，保留卸载和重装后重新评审删除，再核对平台清空回执。改用 `--compose-uninstall` 时，额外核对撤销、重复、替换、策略撤回及新增卷的拒绝，执行保留数据卸载的第 6 阶段，并在重装后检查拒绝重放。追加选项改为 `--compose-uninstall-custom` 时使用已登记的自定义目录，并在 Core 退出后创建临时项目卷，核对冻结失败、业务步骤未执行及重启后的新授权。验收不会使用宿主的 Server 登录态。工作目录和独立引擎在退出时清理。

多项目验收改用 `--compose-batch-uninstall`，通过独立引擎部署并下线三个项目。检查末项无效时整批拒绝，成功时按传入顺序移除两个项目，重装后第三个项目继续阻止清空，需另行复核。

跨机逐项确认两个项目时，使用 `--compose-batch-desktop <私有目录>` 或 `--compose-batch-android <私有目录>` 和同一 `linux_uninstall_clients.py` 的 `compose` 场景。先关闭授权窗口验证两个旧码失效，再保持窗口打开交接两项新授权。

跨机验收改用 `--compose-android <私有目录>` 或 `--compose-desktop <私有目录>`。自定义目录使用 `--compose-custom-android <私有目录>` 或 `--compose-custom-desktop <私有目录>`，按默认配置重装后先核对登记目录仍阻止清空，再启用该目录进行客户端交接。停服后注入新卷的单独检查使用 `--compose-uninstall-custom`。保留仓库内 Tests/Deployment 与 Tests/Server 的相对位置。用已验证的 SSH 会话在 Ubuntu 创建空目录 `/var/tmp/rk-nginx-clients.<随机字母数字>`（归该会话用户所有，权限 0700）。后台执行上述隔离引导，在同一会话调用 [linux_uninstall_clients.py](../Tests/Deployment/linux_uninstall_clients.py) 的 `exercise(ssh, root, boot, kind="compose", device=...)` 或 `exercise(ssh, root, boot, kind="compose", desktop=...)`。`boot` 是执行引导的 Future。移动端使用[隔离模拟器](../Client/RelaxKonOS.Client.Android/docs/development/Verification.md)，桌面传入已构建的 `RelaxKonOS.WindowPreviews.Tests.dll`。单次引导只验证一个客户端。退出时检查 Future 的成功状态和引导日志，清理本次创建的私有目录。

客户端从真实项目列表核对项目已下线，评审并撤销一次，重新评审并保持窗口到第 6 阶段结束。Linux 端拒绝已撤销的授权，执行另一次授权后核对删除范围、台账、重装身份、拒绝重放与最终清空。凭据经私有通道传递，不打印管道数据或保存客户端原始错误，禁止将套接字暴露在宿主网络。

Linux 系统版向 [systemd 隔离引导](../Tests/Deployment/linux_system_guardian_boot.sh)追加 `--backup-removal`。使用 `--backup-batch` 或 `--backup-batch-desktop <私有交接目录>`、`--backup-batch-android <私有交接目录>`（客户端实际选择、取消撤销后重新签发）在已登记自定义目录内生成三份已校验备份，先验证重复项、末项撤销和密文变化均阻止整批，再按指定顺序移除最新和最早的两份。重装时不提供恢复密钥，分别查两份回执、重放旧码并复核中间一份的文件身份与内容。改用 `--backup-custom` 时检查 `data/custom/backups` 登记与卸载，重装只保留目录设置。仅在一次性实例生成测试密钥，按一个应用保留一份定义备份，测试主动删除、拒绝重复提交、清空阻断、停服交接、卸载时单份移除及不配置恢复密钥的原身份重装。结束时销毁隔离实例。

客户端交接使用 `--backup-android <私有目录>` 或 `--backup-desktop <私有目录>`。自定义目录改用 `--backup-custom-android` 或 `--backup-custom-desktop`，并传入相同类型的私有目录。这两种客户端场景把同一应用的保留上限设为两份，先确认超限轮换，再让客户端选择其中较早的一份。卸载后及无恢复密钥重装后都要检查另一份密文的文件身份和内容，重装后还核对其清单和应用备份列表。按上文 Compose 的方式调用 [Linux 交接驱动](../Tests/Deployment/linux_uninstall_clients.py)，将 `kind` 设为 `"backup"`。准备数据的脚本先撤销授权并退出登录。客户端须在新控制会话确认同一应用和备份，主动撤销一次后重新签发。卸载时拒绝已撤销授权和密文变化。重装后校验原身份、旧码拒绝重放、目标不存在、原应用仍可读，并按客户端计划号查询删除回执。

复核卸载时删除书签可使用以下专项入口。系统版用空白一次性实例，个人版用全新的普通用户测试目录。均需真实安装、停服和清空。

- Linux 系统版在 [systemd 隔离引导](../Tests/Deployment/linux_system_guardian_boot.sh)的包摘要后追加 `--certificate-removal`。只在一次性私有系统内安装，使用 PAM 及专属 Helper 完成自签名证书签发、保留预检、Kestrel 换绑、按评审授权删除、TLS 握手、重启 Core 后按原请求键恢复回执和清空卸载。该模式不访问公共 CA。
- 同一隔离引导追加 `--certificate-uninstall` 可验收第 6 阶段。创建三张本地证书，为未绑定证书和默认 HTTPS 证书分别签发授权。核对重复选择、末项撤销和目录漂移均在停服前拒绝。按指定顺序删除两张后重装，逐张查回执并拒绝旧授权。第三张证书的密钥内容和文件身份须保持不变，最后另行评审清理。
- Linux 系统版在 [systemd 隔离引导](../Tests/Deployment/linux_system_guardian_boot.sh)的包摘要后追加 `--bookmark-uninstall`。只在隔离环境生成短期 PAM 身份。书签场景同时核验历史授权、重复访问后的失效、漏选任一类别时保留原服务进程、保留卸载与重装后的两份回执。
- Linux 个人版向[个人版验收脚本](../Tests/Deployment/linux_user_stateless_acceptance.sh)传入包、摘要和 `false --bookmark-uninstall`。覆盖历史单项阻止清空、同网址访问导致评审失效、在线清空回执以及书签和历史两项授权。三次就绪提示分别对应注销中止、保留卸载与重装后查询回执并再次授权清空。仅向标准输入提供本机测试账号凭据。
- Windows 两种模式使用 [WindowsStatelessAcceptance.ps1](../Tests/Deployment/WindowsStatelessAcceptance.ps1) 的 `-ExerciseBookmarkUninstallOnly`，指定解压包位置 `-Bundle` 和 `-ConfirmMachineChanges`。在空白隔离虚拟机使用 PowerShell 7.5 或更新版本，将 [WindowsCertificateFixtureClient.ps1](../Tests/Deployment/WindowsCertificateFixtureClient.ps1) 放在脚本旁。脚本核对回环监听进程和自签证书指纹，经 HTTPS 检查旧评审失效、授权撤销、漏选拒绝、保留卸载、重装后两份回执和旧授权重放，再用新计划清空测试安装。
  - 系统版使用管理员窗口和 `-Mode windowsSystem`。脚本创建限时普通账号，退出时核对并删除该账号和配置目录。
  - 个人版使用一次性本地测试账号的非提权交互桌面和 `-Mode windowsUser`。在本机隐藏输入提示中键入当前测试账号密码，或由本地调用方以 SecureString 传入 `-PersonalOwnerPassword`。安装、卸载和重装期间需在桌面确认专属 Helper 的 UAC。脚本核对账号 SID、会话、程序、启动时间、Helper、登录启动项和回执，不创建、提权或删除当前账号。仅运行 [WindowsPersonalBrowserChecks.ps1](../Tests/Deployment/WindowsPersonalBrowserChecks.ps1) 可用临时数据测试异常分支，不会安装任何服务。
  - 跨进程检查在 Windows x64 仓库根目录执行 `dotnet build Tests/Server/RelaxKonOS.Server.Tests -c Release`，再从 PowerShell 7.5 或更新版本执行 `./Tests/Deployment/WindowsPersonalBrowserHandoffChecks.ps1`。传入 `-Bundle <已核验的 Server 解压目录>` 可改用包内的个人版停服脚本、卸载器和 Server 协调器。测试宿主使用临时目录、合成控制端会话和 SQLite，实际执行停服脚本与卸载协调器。分别在第 8 阶段申请清空前和收到批准后拒绝本地范围检查，核对回执的恢复标志、此前已提交的两项和旧授权拒绝。程序、数据目录移除由测试替身记录，未操作真实安装或专属 Helper。

验证 [Git 构建凭据和历史](../docs/applications/RelaxKonOS.GitClient.md#构建记录与卸载授权)时，使用上述 Windows 两种模式的空白隔离虚拟机、证书测试脚本和相应权限。将 `-ExerciseBookmarkUninstallOnly` 换成以下一项。两组都会保留数据重装，最后清空测试安装。历史使用预置的已结案记录，无需运行镜像构建。

- `-ExerciseGitStorageOnly` 逐项在线移除凭据和历史，核对重复提交、重启后回执及旧幂等键冲突。[个人版第 665 轮](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-history-665)涉及两次安装和两次移除专属 Helper。
- `-ExerciseGitUninstall` 在凭据在线移除后，另选一条凭据和一条历史，分别签发卸载授权。核对第 6 阶段的顺序以及重装后拒绝旧授权。[个人版第 652 轮](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-git-652)涉及三次安装和三次移除专属 Helper。

要核对受管 Nginx 的保留和移除，在空白 Windows 系统版虚拟机上使用 PowerShell 7.5 或以上版本，将 `nginx-1.30.6.zip` 放在验收脚本旁。脚本与数据根须位于同一卷，确保本机没有 Nginx 服务、进程或已有站点。安装包 SHA-256 须等于 `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e`。单独运行 `WindowsStatelessAcceptance.ps1 -Mode windowsSystem -Bundle <解压目录> -ExerciseNginxOnly -ConfirmMachineChanges`。测试会创建限时本机管理员，经回环接口上传安装包并安装，不启动监听。首次发布后，在配置已切换时强制结束这台测试机上的 Core，检查停服回退和按原修订确认，再分别在更新和撤回时锁住 `sites.json`，检查失败回执、重启 Core 后的记录和原操作编号。检查默认保留重装、显式选择、组件内外回执、保留文件阻断清空和转移测试站点后的平台清空。验收工具仅在核实夹具后清理本轮测试站点。将上述选项换为 `-ExerciseRunningNginxOnly` 可核对运行中的独立组件。此项在测试实例中写入只监听 127.0.0.1 临时端口的配置，经授权的生命周期接口启动，核对 SCM 自动启动、主进程、HTTP 站点响应和显式移除后的监听状态。启动后将测试实例的 PID 文件临时改为同一程序的工作进程编号和空值，检查两次状态均为未知，恢复原字节后重新核对运行状态与站点响应。随后保留一个限速下载，在同一端口加入新路由并通过生命周期接口重载。检查两代工作进程共存期间操作仍在运行，断开下载后原服务和主进程保持不变、旧工作进程退出、新工作进程提供原站点及新增路由。要验证丢失回复后的恢复，单独改用 `-ExerciseNginxReloadRecoveryOnly`。该项使用额外的回环 HTTPS 监听和临时自签证书，须将 `WindowsCertificateFixtureClient.ps1` 与脚本放在一起。在两代工作进程共存时检查证书和私钥无法写入，随后强制结束测试 Core。Helper 确认换代后在证书尾部追加换行，再启动 Core，核对仍未确认。恢复原字节后按原操作号、配置图摘要、证书指纹和第一次换代的工作进程身份复核。另可单独运行 `-ExerciseNginxWithdrawalRecoveryOnly`。先通过发布接口在停服时创建一条记录，启动时只加载回环对照站点。随后在磁盘上纳入发布目录并提交撤回，原记录的通配监听不会启动。旧配置已转为回退文件、元数据暂存、工作进程排空中时结束测试 Core。恢复后核对原撤回回执、暂存字节、目录清理和同一代工作进程。须使用无其他组件的隔离测试机。组件共用的版本化宿主不属于站点或平台程序，验收结束后单独核实。

要覆盖真实监听站点的发布、更新和撤回，单独改用 `-ExerciseNginxPublicationRecoveryOnly`。要求测试虚拟机有一个本机非回环 IPv4 地址。此项会在动态端口创建 IPv4 通配监听，启动前将 Nginx HTTP 访问限制为 127.0.0.1，仅提供随机测试标记。脚本分别通过回环和本机网卡地址检查正文及 403 拒绝，不改变防火墙。每次交接期间均会终止测试 Core，更新时额外独占暂存文件，检查未确认状态和原文件，释放后再重启 Core。最后核对站点端口关闭和回环对照站点存活。系统事件日志须记录三次 Core 异常退出（7031）和 60 秒重启延迟。脚本在默认卸载的独立性检查处暂停，跨过最后一次重启时间，对六个服务采样，要求全部已禁用、停止且进程号为零。

要验证证书库绑定，改用 `-ExerciseNginxCertificatePublicationOnly`。需要同目录下的 `WindowsCertificateFixtureClient.ps1`，系统版隔离机的 TCP 443 必须空闲。脚本沿用上述访问限制，额外启用 HTTPS 通配监听，使用自签名测试证书。为避免主域名唯一约束，两张证书分别以 `create.example.test` 和 `update.example.test` 为主域名，均覆盖 `published.example.test`。额外用第一个主域名发起冲突签发，核对失败回执、按 ID 读取 404 和未创建证书目录，删除两张有效证书后再核对同一失败操作。发布、更新均在重启后核对原站点记录中的证书 ID 和实际 SNI 握手的 SHA-256 指纹。撤回后检查 443 已关闭，按各自评审修订删除两张测试证书。不要在生产主机运行。

另可单独运行 `-ExerciseNginxBlankProviderOnly`。此项沿用上述系统版证书发布条件，在测试安装的 Core 主机配置中将 `Storage:Provider` 设为一个空格并重启 Core，完成后恢复配置原始字节。仅在空的续期尝试表中为自签名叶证书插入一条模拟失败记录，供 API 核对连续失败数和重试时间。创建、换证和撤回重启后只读检查 SQLite 的操作结果、证书总数及当前站点绑定，删除两张证书后核对空清单和原失败操作。该记录由最终整机清空一并移除。此项不验证外部 CA 或实际续期请求。

同样条件下改用 `-ExerciseNginxBookmarkOnly`，用真实运行的回环站点和一条临时账号书签检查联合卸载。先默认卸载并重装，核对站点与书签均保留。然后撤销一份授权，确认即使显式选中 Nginx 也不得进入停服。另签一份授权，验证站点保留仍阻止平台清空。使用有效授权和 `-RemoveComponents nginx` 保留卸载，核对第 4、5 阶段处理软件并核实回执后才进入第 6 阶段。重装后验证书签回执、内容、重放拒绝及保留站点。

`-ExerciseNginxBookmarkConflictOnly` 使用同一隔离环境，额外通过正常接口预先生成回执，并在本次新建的测试数据库上临时限制同一账号只能写一条书签回执。在组件核验后让书签回执写入失败，核对执行回执的已完成、失败及未执行项，检查停服数据库后撤除测试索引。仅用于一次性测试库。

实际恢复时先读 `uninstall-execution`。若 Nginx 的组件处理和回执核实已经完成，书签步骤报告 `uninstall.system_business_conflict` 且 Guardian、平台程序均未执行，先核实组件回执、保留站点和原安装身份。排除数据库故障后启动原服务，核对健康状态、账号书签和回执。需要继续时重新评审并签发授权，使用新计划处理剩余目标，无需再次选中 Nginx。原计划不提供 `-ResumePlan` 续跑凭据。

Linux 两种模式的书签卸载验收还会放入无归属标记的模拟站点文件，验证清空被拒绝且服务进程不变。

Windows 个人版使用空白隔离虚拟机和当前测试账号的非管理员桌面，通过 PowerShell 7.5 或更高版本运行 `WindowsStatelessAcceptance.ps1 -Mode windowsUser -Bundle <解包目录> -ExerciseTunnelUninstallOnly -ConfirmMachineChanges`，配套 `WindowsCertificateFixtureClient.ps1`。使用隐藏提示或 SecureString 类型的 `-PersonalOwnerPassword`。两次安装和两次卸载需确认专属 Helper 的 UAC。脚本核对本机 HTTPS 证书指纹、进程归属和重装身份。只使用已停止的草稿和空档案，不需安装 FRPC。[第 666 轮](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-tunnel-666)已通过保留卸载、重装和清空。

要核对卸载时删除隧道记录，Linux 系统版可传入 `--tunnel-uninstall`，Windows 系统版可单独使用 `-ExerciseTunnelUninstallOnly`。脚本通过 HTTP 创建停用定义和带测试令牌的档案。先保留数据卸载，再重装核对定义回执和令牌，最后单独授权删除空档案并清空。

Windows 系统版的 Android 代理组合交接使用上面的 `android_system_handoff.py`，将 `--kind backup` 改为 `--kind proxy`。驱动调用 `-ExerciseProxyAndroidOnly`。先注销负责创建两份档案和一条合成失联订阅的临时账号会话，再从[隔离应用](../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#代理档案和失联订阅卸载交接)登录。分别拒绝两枚撤销码和不完整清空。按选择顺序核对失联订阅和档案的审计、重装回执及未选档案，再单独移除剩余档案并清空。

桌面代理组合交接可在 Linux 系统版使用 `--proxy-desktop <私有目录>` 和 `kind="proxy"`，指定 `desktop=<桌面验收 DLL>`。沿用桌面书签的驱动要求。桌面客户端先查失联订阅，从三个候选项中只勾选失联订阅和指定停用档案。关闭首批授权后再次签发。卸载端逐个拒绝撤销码，再按勾选顺序处理新授权，按原安装身份重装并核对两份回执和另一档案，最后清空。

Android 代理组合交接使用 `--proxy-android <私有目录>` 和 [Linux 交接驱动](../Tests/Deployment/linux_uninstall_clients.py) 的 `kind="proxy"`。沿用 Compose 交接的私有目录、SSH 和引导要求。用[隔离模拟器](../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#代理档案和失联订阅卸载交接)授权失联订阅和一个停用档案。夹具只在私有实例中插入失联订阅占位行，不下载订阅。档案通过生产接口创建。分别验证两个已撤销码和不完整清空均在停服前拒绝，保留卸载按勾选顺序写审计。原身份重装后核对拒绝重放、两份回执及相邻档案，再单独删除剩余档案。普通代理页不得在空主机上创建 Mihomo 安装台账，该场景须最终清空。另以 `--proxy-retained-android <私有目录>` 复跑，准备会话先通过安装管理取得 Mihomo 安装身份。对该场景，两种清空尝试均须在停服前拒绝，移动端交接前后和保留卸载后均核对原台账文件身份和摘要。

Android 跨机验收分别使用 `--tunnel-definition-android <私有目录>` 和 `--tunnel-profile-android <私有目录>`。按 Compose 交接相同的目录、SSH 和引导要求调用 [Linux 交接驱动](../Tests/Deployment/linux_uninstall_clients.py)，指定 `kind="tunnel"` 和[隔离模拟器](../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#隧道定义和空档案卸载交接)。每次从空安装开始。先验证已撤销授权和漏选记录的清空请求不会停止服务，再执行保留卸载，核对指定目标的第 6 阶段回执及保留凭据密文。按原身份重装后拒绝重放，按移动端操作编号查询回执，检查同档案另一条定义或另一份档案及其凭据，最后显式删除剩余记录并清空。

Windows 个人版验证书签、出站档案和失联订阅时，使用空白虚拟机、一次性本地测试账号和非管理员桌面，在 PowerShell 7.5 或更高版本运行 `WindowsStatelessAcceptance.ps1 -Mode windowsUser -Bundle <解包目录> -ExerciseProxyUninstallOnly -ConfirmMachineChanges`。配套 `WindowsCertificateFixtureClient.ps1`，通过本机隐藏提示或 SecureString 类型的 `-PersonalOwnerPassword` 提供测试账号密码。使用固定证书指纹的 HTTPS，核对进程和所有者，检查个人目录的两项审计及三份业务回执。两次安装与两次卸载需桌面确认专属 Helper 的 UAC。[第 656 轮](../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-proxy-656)已验证非活动配置和孤立订阅的保留卸载、重装与清空。

要验证书签和代理记录组合删除，Linux 系统版改用 `--proxy-uninstall`，Windows 系统版改用 `-ExerciseProxyUninstallOnly`。各模式通过控制 API 创建停用档案，并在隔离库写入一条合成失联订阅。重装后检查三份回执，再执行清空。Windows 系统版同时检查书签、代理档案和订阅授权的响应头与固定路径 POST 撤销。分别核对格式、错误类别、查询参数和多余字段被拒绝，成功撤销后不能重复撤销或沿用原评审签发。单份定义备份的 `-ExerciseBackupUninstallOnly` 执行同组撤销检查。

验证桌面授权与本机脚本交接时，使用空白的 Windows 系统版隔离虚拟机。在受信的构建目录执行 `dotnet publish Tests/Client/RelaxKonOS.WindowPreviews.Tests -c Release -r win-x64 --self-contained true -o <输出目录>`。将产物放在验收脚本旁的 `desktop` 子目录中。先核对脚本、客户端和 Server 包的 SHA-256，单独指定 `-ExerciseProxyDesktopOnly -Mode windowsSystem -Bundle <解压目录> -ConfirmMachineChanges`。该入口会创建临时普通账号，用 Avalonia 无界面窗口反向勾选新建的两个停用档案，按预期 ID 自动确认，通过重定向的子进程管道将控件中的授权码交给真实卸载引擎。重装后核对安装身份、已消费授权的拒绝和两个计划号，再以清空模式复验。请勿记录子进程的标准输入输出。

Linux 系统版的桌面书签交接使用 `--bookmark-desktop <私有目录>`，按 Compose 桌面交接的目录和 SSH 要求调用 [Linux 驱动](../Tests/Deployment/linux_uninstall_clients.py)，指定 `kind="bookmark"` 和 `desktop=<桌面验收 DLL>`。临时 PAM 账号初始必须没有书签。先撤销一次，再从控件交接新授权。验收引擎拒绝旧码和未授权清空、保留卸载、按原身份重装、拒绝重放，最后用同一账号核对删除数量为 2 的回执和空书签列表，再清空测试安装。

原生历史授权专项使用同一份 Windows x64 自包含桌面验收程序。Windows 系统版在隔离虚拟机运行 `-ExerciseHistoryDesktopOnly`。Linux 系统版使用 `--history-desktop <私有目录>` 和 `kind="history"`，由 Windows 端通过上述 Linux 驱动交接。两种场景均要求全新测试账号。程序通过原生 HWND 承载透明的授权窗口，不在屏幕显示一次性码。它使用真实 SDK 上报访问，在确认期间重复访问同一网址，核对旧评审失效，再依次取消、撤销、重新签发并交接。仅授权历史时，有书签会阻止清空。保留卸载后核对安装身份、已用授权、历史回执和原书签 ID、标题及网址。只删除该测试书签后清理安装。程序通过回调自动确认和读取控件，未模拟人工操作。

单独使用 `-ExerciseBookmarkDesktopOnly` 验收[桌面浏览器书签交接](../docs/applications/RelaxKonOS.Browser.md#清空书签与卸载)。桌面程序在同一临时普通账号创建两条书签，先取消确认，再从弹窗显示并撤销授权，核对重复撤销返回 404。重新签发后仅从只读控件向私有管道传递授权。保留卸载后核对原安装身份、重放拒绝、本账号清空回执和空列表，再用新书签及新计划执行清空卸载。

单独指定 `-ExerciseTunnelDesktopOnly` 可用同一套 Windows 桌面验收工具验证隧道授权。每次创建两个空档案并写入随机测试令牌，检查列表只返回配置标记和修订 2。反向选择两个档案后，脚本核对卸载顺序和重装后的两份操作回执，再创建两条新记录验证清空。

使用空白隔离 Windows 虚拟机运行 [Windows 卸载验收](../Tests/Deployment/WindowsStatelessAcceptance.ps1)。使用 PowerShell 7.6 和 -ExerciseBusinessDataRetention 在空表写入合成书签和订阅。验证保留重装前后拒绝平台清空，分别核对并移除测试行，再核对仅有部署目录文件时也拒绝清空。系统版加 -ExerciseLatePurgeRefusal 可在程序已删除、写回安装记录时注入未决模块事务，检查平台程序成功而清空失败的回执、未决事务保留与原身份重装。可同时传 -ExerciseCleanupRetry 核对显式组件的独立回执。

### Windows 清空中途失败

卸载器先移除程序并写回已卸载记录。清空时先保存数据库组并更新登记，再删除普通数据，最后依次处理数据库副本、`deployment\appsettings.host.json` 与 `install-state.json`。若文件被占用导致 `platform.data` 失败，先核对回执、安装 ID、保留的主机配置和剩余文件，确认占用已解除。原记录显示已卸载且身份完整时，可按原模式和目录重新安装，核实身份与服务健康后再提交新的清空计划。若记录或身份缺失，先人工核查，不要把残留目录当作全新安装。

数据库组以外的数据删除后无法自动回滚。仅在空白 Windows 测试虚拟机上使用 [系统版清空重试验收](../Tests/Deployment/WindowsPurgeRetryAcceptance.ps1)，传入解包目录 `-Bundle` 和 `-ConfirmMachineChanges`。验证恢复副本登记的进程中断时，另选 `-InterruptAt BeforeSnapshotRecord` 或 `-InterruptAt AfterSnapshotRecord`。在单独的 `pwsh` 进程中运行，预期退出码为 76。再用相同参数追加 `-VerifyInterruption` 检查原件、重装和完整清空。两种登记中断均不允许叠加硬断电。

### Windows 系统版卸载中的共享路径

桌面端预览在本机调用 [NetShareEnum](https://learn.microsoft.com/en-us/windows/win32/api/lmshare/nf-lmshare-netshareenum) 的 [503 级别](https://learn.microsoft.com/en-us/windows/win32/api/lmshare/ns-lmshare-share_info_503) 读取各作用域的活动共享，SSH 预览通过 `MSFT_SmbShare` 补充注册表证据。两者各自最多检查 256 个活动条目，能确认程序根或数据根的逻辑路径冲突。没有发现冲突时仍保留未知状态，物理别名交给实际卸载器复核。普通保留模式只考虑程序根，选择 SMB 组件时还考虑数据根。个人版跳过系统共享观察。预览不会为此申请提权。

Windows 系统版即使未选择清理 SMB，也会在停服前和移除阶段检查本机持久共享配置和活动磁盘共享。保留数据时检查程序根，清空数据时还检查数据根。共享与删除范围相同或互为上下级时报告 `deployment.smb_path_in_use`。无法可靠读取目录或共享信息时报告 `deployment.smb_references_unknown`。服务运行时同时读取 `MSFT_SmbShare` 和 `Win32_Share`，检查用户创建的隐藏共享、临时共享和带作用域的磁盘共享。仅排除系统默认的盘符管理共享。缺少默认作用域的 IPC$ 或 SMB 提供程序不能识别的资源会阻止卸载。卸载程序不会自行修改共享或 ACL。请先核实引用，必要时由管理员独立调整共享后重新预览。

此检查使用 Windows 本机名称与卷路径，不能证明硬链接、其他主机、进程外并发修改或所有 SMB 组件的归属。个人版不获取系统共享配置。Windows 系统版显式选择 `smb` 时，两种卸载均检查程序根和数据根。停服前要求安装的 Server 明确确认没有待处理的归属或安全记录，所有共享操作均已结案。停服后维护进程使用编译时嵌入的共享检查代码，再核对两次原生引用及数据库文件身份。只有核实待移除集合为空才能完成该步骤。归属记录非空时保留共享和台账，禁止绕过检查或手动删表。详见 [SMB 管理员指南](../docs/services/file-services/RelaxKonOS.FileServices.Smb.Administrator.md)。

Linux 系统版会在停服前、确认后及移除阶段独立检查 `smbd.service`。运行中的服务须能核实主进程和配置入口。卸载器检查当前可见的 smbd 进程，要求可执行文件、工作进程的父子关系及挂载命名空间与该服务一致。未找到服务时仍检查独立进程。仅支持受 root 控制的 `/etc/samba/` 下静态配置及包含文件。脚本将普通和隐藏共享的配置路径及实际目录与程序、Helper、配置和待清空的数据范围逐一比较。路径重叠时报 `deployment.smb_path_in_use`，无法确定或复核时报告 `deployment.smb_references_unknown`，退出码均为 66。

动态目录、用户共享、`[homes]`、`[printers]`、缺失的包含文件和无法核实的启动参数都会阻止自动卸载。请由管理员核实生效配置、迁出受影响的共享并重新发起卸载。此检查不修改共享。发现另一套 smbd、进程表对检查者隐藏或证据不足时阻止卸载。不会接管独立配置，也不能证明其他 PID 命名空间、改名后的服务或已断开连接的历史。SSH 预览不提权，只在未发现单元、默认程序和可见的 smbd 任务时报告未发现引用。

显式选择 `smb` 时，Linux 系统版还会拒绝专属配置 `/etc/samba/relaxkonos.conf`、活动配置中的专属标记以及服务缺失时遗留的默认配置或 usershares 目录。停服后再次核对配置和挂载。Server 维护进程从编译资源读取同一段检查代码，独立复查两次原生引用和台账。成功回执表示已核实没有待移除的受管共享。外部共享、配置、目录、账户和 Samba 服务保持原状。桌面预览会提示仍需主机核实。
