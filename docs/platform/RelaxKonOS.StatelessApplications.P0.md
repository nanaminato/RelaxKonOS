    # 内置应用无状态化 P0 · 当前状态与卸载影响清单

> 基线代码为 Git `3023dfeb1`，编号沿用[无状态化设计第 4 节](RelaxKonOS.StatelessApplications.Design.md)。这是现状静态盘点，未执行安装、删除、重启或密钥恢复。Windows 与 Linux 的保留数据重装仍待实测。本文不授权在现用主机上验证删除路径。

## 1. 先看三个会改变实施顺序的发现

1. **Linux 默认数据根内有实际数据库文件。** [PostgreSQL 初始化规划](../../Shared/RelaxKonOS.ManagedRuntimes/PostgreSql/PostgreSqlInitialization.cs)把数据放在 `/var/lib/relaxkonos/databases/{instanceId:N}/data`，备份放在 `/var/lib/relaxkonos/postgresql-control/backups/{instanceId:N}`。[MySQL 规划](../../Shared/RelaxKonOS.ManagedRuntimes/MySql/MySqlBootstrapPolicy.cs)使用 `/var/lib/relaxkonos/mysql/{id:N}/data`。这三个位置均在 Linux 默认 DataRoot 内。卸载维护清单不含这两个数据库引擎。若这些路径实际存在且脚本通过前置检查到达递归删根步骤，**业务数据和本地备份都在删除范围**。这不是已发生事故的报告。应先在 P1 的只读预览识别重叠，不能等到 P5 才核对。
2. **保留数据不等于保留执行能力。** 平台卸载会停止系统模式 Guardian。保留 workloads.json 不能保证进程继续被拉起。Server 内的调度器也随进程停止。另有配置在 /etc 下而密钥、证书或版本在 DataRoot 内的情况，必须按引用链核对。
3. **卸载失败不等于零改动。** 组件清理逐项落回执，失败即停，无跨组件整体撤销。Mihomo 步骤只检查残留。较早步骤可能已移除共享或组件，后面拒绝清理时即使主库仍在，也必须重查真实资源。

## 2. 路径、身份与证据口径

以下为代码默认值或安装器写入值。路径相对于实际运行实例解析，分隔符统一写成 /。检查时记录逻辑路径和解析后的物理路径，不能用默认值代替主机证据。

| 记号 | 实际来源与写入身份 | 卸载边界 |
| --- | --- | --- |
| R、D | 程序根 InstallRoot、数据根 DataRoot。Linux 默认为 /opt/relaxkonos、/var/lib/relaxkonos。Windows 系统模式默认 ProgramFiles/RelaxKonOS、ProgramData/RelaxKonOS。个人模式以传入参数和 install-state.json 为准 | 普通卸载删除已识别的 R，保留 D。删除数据选项通过检查后递归删除 D。自定义根不自动改变所有硬编码路径 |
| S | [Linux 服务安装](../../deployment/linux/install-relaxkonos-services.sh)将 Server 程序旁 data 链至 D/server，默认服务用户 relaxkonos-server，HOME 为 D/server-home，Helper 以 root 运行。[Windows 系统安装](../../deployment/windows/Install-RelaxKonOSServices.ps1)建 Junction，Server 为 LocalService 并授予服务 SID 权限。[个人安装](../../deployment/windows/Install-RelaxKonOSPersonal.ps1)也建 Junction，使用当前用户权限 | 表中 S 指 ContentRoot/data 在标准部署下的落点 D/server。开发运行或覆盖配置时需重新解析。Windows 删除载荷前检查并拆离数据连接 |
| DB | [StorageOptions](../../RelaxKonOS.Server/Storage/StorageOptions.cs)默认 data/relaxkonos.db，安装器指定 S/relaxkonos.db。[EF 模型](../../RelaxKonOS.Server/Storage/Sqlite/RelaxKonOSDbContext.cs)与直接 SQL 仓储共存 | 包含登录、设备、工作空间和业务表。清库导致重新建立身份，关联原用户 ID 的记录不能仅凭同名账号恢复。另有独立数据库 |
| K | [HostDataProtection](../../RelaxKonOS.Server/Secrets/HostDataProtection.cs)设置应用名 RelaxKonOS.Server。此处没有指定固定密钥环目录。实际持久化位置和可解密性依赖部署、服务身份及保护机制 | 保留 DB、密文或 server.env 均不足以证明 K 可恢复。不能把 JWT、审计秘密和 Data Protection 密钥环当作同一份材料 |
| P、Q | [ProxyPlatformPaths](../../RelaxKonOS.Server/Proxy/Platform/ProxyPlatformPaths.cs)的 P 在 Linux 为 /var/lib/relaxkonos/proxy，Windows 系统为 ProgramData/RelaxKonOS/Proxy，个人为 LocalAppData/RelaxKonOS-Personal/data/Proxy。Q 为 Linux /etc/relaxkonos/proxy 或 Windows P/config | P 按系统和模式计算，不跟随任意 D。Linux 的 Q 在默认 D 外，P 在默认 D 内。仅保留 Q 不能证明引擎或控制密钥可用 |
| C | [ClientDataPaths](../../Client/RelaxKonOS.Client/Services/ClientDataPaths.cs)取 [DeveloperProfile.DataDirectory](../../Client/RelaxKonOS.Client/Services/Developer/DeveloperProfile.cs)，按客户端选定根和调试配置解析。桌面用户写入，部分凭据交由系统密钥服务 | Server 卸载脚本不以 C 为清理对象。下表假设根互不重叠。换设备、删客户端数据和卸载服务端是三种不同事件 |

**读表方式。** 每项列出主要持久化对象或明确的会话边界、写入方 → 读取方、身份或密钥依赖、卸载与丢失影响。默认由 Server 身份写 S/DB，桌面用户写 C，原生资源由相应系统用户、服务或 Helper 改动。是否可见仍取决于应用权限与有效系统身份。表中“清 D”仅指脚本最终执行删根时的路径影响，不能据此推断脚本一定成功，也不能推断保留的服务一定可启动。未发现独立表仅限所列路径，不排除共享审计、缓存和操作系统自身记录。

## 3. 逐应用读写与清理清单

### A · 文件和会话

| 编号与入口 | 位置、写入方 → 读取方 | 身份、清理与丢失结果 |
| --- | --- | --- |
| A01 [ImageViewer](../../Applications/RelaxKonOS.App.ImageViewer/ImageViewerViewModel.cs) | 原图在用户选择的服务器路径。文件服务 → 查看器解码，重试路径和加载状态在窗口内 | 文件读权限。关窗丢失显示状态，未见该链路写原图或旁路清单。原图若在被删根内仍有风险 |
| A02 [Notepad](../../Applications/RelaxKonOS.App.Notepad/NotepadApp.cs) | ServerFiles.ReadAsync → 编辑缓冲 → WriteAsync 写回原路径 | 同一用户文件读写权限。断开后未保存内容不能从 DB 找回，已保存文件随实际目录处理 |
| A03 [CodeEditor](../../Applications/RelaxKonOS.App.CodeEditor/CodeEditorViewModel.cs) | [包入口](../../Applications/RelaxKonOS.App.CodeEditor/CodeEditorPackageApp.cs)接入文件能力，编辑模型加载、保存用户文件。窗口设置与文本内容分离 | 按文件授权。服务端删库不能恢复未保存缓冲，也不专门删除外部工程。未将设置界面视为项目数据库证据 |
| A04 [Explorer](../../RelaxKonOS.Server/Files/UploadSessionStore.cs) | 文件操作写宿主路径。上传服务读写默认 S/file-uploads/index.json 和暂存内容，[媒体租约](../../RelaxKonOS.Server/Files/MediaLeaseStore.cs)由访问链路校验。[云上传](../../ServerModules/RelaxKonOS.ServerModule.CloudStorage/CloudUploadSessions.cs)另写 ModuleDataPath/uploads 下的分片与同 ID JSON | 用户、租约和云提供者授权不同。会话结束需重建访问，清 D 可丢续传记录。ModuleDataPath 需按模块实例定位，不能据分片推断远端对象已删除 |
| A05 [SshFiles](../../Framework/RelaxKonOS.UI.SshFiles/Views/) | SSH 文件通道读写目标机路径，连接借用 D03 的主机信任和凭据，传输进度由客户端窗口持有 | 目标 SSH 账号决定权限。卸载 Server 不主动清理远端文件。清 C 或换主机后信任和凭据须重验 |
| A06 [TaskManager](../../RelaxKonOS.Server/SystemMonitor/) | 操作系统进程和[性能采样](../../RelaxKonOS.Server/SystemPerformance/) → 监控界面，管理动作直接作用于目标进程 | 按进程权限。停服丢实时采样，已结束的进程不会因恢复 DB 而复活。未见以平台进程表驱动运行的路径 |
| A07 [Terminal](../../RelaxKonOS.Server/Terminal/TerminalSessionManager.cs) | PTY 与 [TerminalSession](../../RelaxKonOS.Server/Terminal/TerminalSession.cs) 管输入输出和用户会话。Shell 可自行写用户主目录与命令涉及的文件 | 有效系统用户。停服不能保证 PTY 延续，Shell 历史及已执行命令的副作用不由卸载器回退 |
| A08 [PortForwarding](../../Client/RelaxKonOS.Client/Apps/PortForwarding/PortForwardingSettingsStore.cs) | [Bootstrapper](../../Client/RelaxKonOS.Client/Services/Bootstrapper.cs)注入 C/port-forwarding.json，设置存储读写本机偏好，活动监听及密钥不写该文件 | 桌面用户及 SSH 会话。删 C 丢偏好。断开转发需重建连接，文件存在不证明监听仍在 |

### B · 原生资源及受管副本

| 编号与入口 | 位置、写入方 → 读取方 | 身份、清理与丢失结果 |
| --- | --- | --- |
| B01 [Git](../../RelaxKonOS.Server/Git/HostGitRepositoryStorage.cs) | 仓库登记写 DB.GitRepositories → [按用户列举](../../ServerModules/RelaxKonOS.ServerModule.Git/LocalGitRepositoryService.cs)。凭据相关记录写 DB.AppSettings 的 relaxkonos.git.internal。Git 操作读写工作树和 .git。[构建服务](../../ServerModules/RelaxKonOS.ServerModule.Git/GitBuildService.cs)另写默认 S/git-builds/builds.json | 登记按 UserId 隔离，文件权限及远程凭据另验。清 D 会丢列表、凭据关联和构建记录，外部工作树仍可存在。不能只备份 GitRepositories |
| B02 [Docker](../../RelaxKonOS.Server/Docker/DockerCliEngineService.cs) | CLI 读写 Docker Engine。[Compose 执行器](../../ServerModules/RelaxKonOS.ServerModule.Docker/DockerComposeExecutor.cs)在配置根下写临时 managed、preview 和按项目命名的目录。[操作记录](../../RelaxKonOS.Server/Docker/DockerComposePaths.cs)为 stack-operations.json。系统安装根 D/docker-compose，Windows 个人 D/compose。DB 另有 ImageMirrors 和 docker_proxy_settings | 依赖引擎访问权限。临时目录由执行器收尾。清 D 可丢定义、变量来源和操作记录，不能从容器标签完整反推。绑定挂载指向 R/D 时需另查真实数据 |
| B03 [Firewall](../../ServerModules/RelaxKonOS.ServerModule.Firewall/) | LinuxUfwFirewallService 和 WindowsFirewallService 读取原生规则，经宿主及 [Windows 特权操作](../../RelaxKonOS.PrivilegedHelper/WindowsFirewallOperations.cs)等写系统规则。未见独立业务规则库 | 依赖管理员或授权代理。规则与 DB 独立。平台部署自身创建的规则及个人模式权限清理由部署路径另行处理，不能据清库判断网络已恢复 |
| B04 [Tailscale](../../RelaxKonOS.Server/Tailscale/TailscaleStatusCommand.cs) | 原生 status 输出 → 状态页。[操作日志](../../ServerModules/RelaxKonOS.ServerModule.Tailscale/TailscaleOperationJournal.cs)与[登录日志](../../ServerModules/RelaxKonOS.ServerModule.Tailscale/TailscaleLoginJournal.cs)分别写 S/tailscale-operations/operations.db、S/tailscale-login/operations.db | 节点凭据归原生服务。清 D 丢两套流程证据，不等同于节点登出。运行时若在 D 内还需核查程序路径 |
| B05 [FileServices](../../RelaxKonOS.Server/FileServices/SmbPlatformAdapters.cs) | Linux Helper 读写 /etc/samba/relaxkonos.conf 的受管段及共享定义。Windows 原生共享与权限另配 [DB 台账](../../RelaxKonOS.Server/FileServices/WindowsSmbOwnershipLedger.cs) smb_windows_ownership_ledger、smb_windows_server_security_ledger。审计写 smb_audit_entries | 共享账号、目录 ACL、服务全局设置互相独立。选择 smb 时会删除符合条件的受管共享，清 D 丢台账。删除共享定义与删除共享文件须分别核对，见第 4 节 |
| B06 [WebServers](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Configuration.cs) | 配置旁 conf.d 或已认领 include 下的 relaxkonos.d，站点保存写 [sites.json 和站点 conf](../../RelaxKonOS.Server/WebServer/NginxWebServerManager.Sites.cs)，列表读 JSON。[DB](../../RelaxKonOS.Server/WebServer/WebServerMetadataRepository.cs)含 webserver_current_nginx、webserver_config_snapshots。S/webserver-operations.json、[S/website-publications.json](../../RelaxKonOS.Server/WebsitePublishing/WebsitePublicationStore.cs)跟踪操作 | Helper 可授静态目录读权限，站点引用 C03 文件。Linux 安装器另建 D/webserver/nginx。缺 JSON 可返回空列表，清 D 还可能断证书引用。选择 nginx 调用受管安装移除，不能假设所有 conf 都在 D 下 |
| B07 [Databases](../../RelaxKonOS.Server/Databases/) | [凭据库](../../RelaxKonOS.Server/Databases/PostgreSqlCredentialStore.cs)经 K 保护 S/database-secrets/{引用}.json。Helper 读写 [PostgreSQL 台账](../../RelaxKonOS.PrivilegedHelper/PostgreSqlInstances.cs) postgresql-control/state.json、instance-*.json，配置 /etc/postgresql/{major}/{name}，数据和备份见第 1 节。[MySQL 维护](../../RelaxKonOS.PrivilegedHelper/MySqlMaintenance.cs)另涉及 /var/lib/relaxkonos/mysql-control 和 mysql 子树 | 数据库账号、原生服务用户、Helper 与 Server 不同。[备份调度](../../RelaxKonOS.Server/Databases/PostgreSqlBackupScheduleHost.cs)从 Helper 取到期项。停 Server 影响调度，清 D 可同时丢数据、凭据、台账、备份。外部数据库按实际位置单列 |
| B08 [Squid](../../RelaxKonOS.Server/GatewayProxy/SquidGatewayService.cs) | Server 读写 P/state/squid-configuration.json。[Helper](../../RelaxKonOS.PrivilegedHelper/SquidOperations.cs)操作 /etc/squid/squid.conf、relaxkonos.previous.conf、relaxkonos.pending，另有 relaxkonos-publications 和 relaxkonos-lifecycle 记录 | 账号后端与配置快照分离。清 D 可丢 Server 侧基线，而 /etc 下变更和操作证据仍在。卸载四项不含 Squid，不能据此推断独立运行正常 |
| B09 [Tunnels](../../RelaxKonOS.Server/Tunnels/FrpTunnelProvider.cs) | DB.TunnelServerProfiles、TunnelDefinitions 按用户读，TunnelSecrets 由[K 保护](../../RelaxKonOS.Server/Secrets/DataProtectionSecretStore.cs)，另有 TunnelAuditEntries。普通生成路径 S/tunnels/frp/{profile}/frpc.toml。[Linux Helper](../../RelaxKonOS.PrivilegedHelper/LinuxFrpServiceManager.cs)使用 /var/lib/relaxkonos-components/frp 下 versions 和 instances/{key} 的 active.toml、instance.json、.helper-integrity.json | 独立目录位于默认 D 外，选择 frp 仍会主动执行运行时移除。清库丢用户映射、定义和秘密，不能由相同名称重新认领。配置文件可能含敏感值，禁止直接附入验收材料 |

### C · 独立业务、执行与历史

| 编号与入口 | 位置、写入方 → 读取方 | 身份、清理与丢失结果 |
| --- | --- | --- |
| C01 [ProxyManager](../../RelaxKonOS.Server/Proxy/ProxyProfileRepository.cs) | DB.proxy_profiles、proxy_profile_publication、[proxy_subscriptions](../../RelaxKonOS.Server/Proxy/ProxySubscriptionRepository.cs) → [发布器](../../RelaxKonOS.Server/Proxy/Mihomo/MihomoPublicationStore.cs) → Q/active.yaml。P/state 下有 mihomo-publication.protected、proxy-operations.json。[控制器](../../RelaxKonOS.Server/Proxy/Mihomo/IProxyControllerSecretStore.cs)读写 S/proxy-controller.secret | 订阅秘密和控制密钥依赖 K。实际 YAML 无法还原订阅和待发布差异。Linux 另查 /etc/relaxkonos/mihomo-tun-network.json 等宿主变更。清理分支见第 4 节 |
| C02 [ProxyServer](../../RelaxKonOS.Server/ProxyServer/ProxyServerStore.cs) | Server 读写 P/state/proxy-server.protected 及 .expiry 调度文件，含主体、平台用户关联、凭据与入站授权。[sing-box Helper](../../RelaxKonOS.PrivilegedHelper/SingBoxManagedRuntime.cs)维护已安装实例根下 config.json、候选与前版 | 业务密文依赖 K，运行配置不能证明撤销与过期意图。停服需实测到期行为。sing-box 不在四项清单内，Linux /var/lib/relaxkonos/proxy-server 仍与默认 D 重叠 |
| C03 [Certificates](../../RelaxKonOS.Server/Certificate/CertificateStore.cs) | 安装器指定 S/managed-certificates。证书目录含 current.json、versions/{版本}/certificate.pem、fullchain.pem、private.key 以及 nginx-fullchain.pem、nginx-private.key。签发和续期读写 DB.certificate_records、acme_account_records、certificate_deployment_records、certificate_renewal_attempts，另有 [S/certificate-operations.json](../../RelaxKonOS.Server/Certificate/CertificateOperationStore.cs)、S/certificate-renewal-runs.json | 文件权限保护私钥，订单密钥另用 K。与 Server 启动证书 S/certificates 区分。清 D 可能同时删除版本、私钥和站点引用文件。普通卸载也会停止 Server 内续期执行，需检查实际加载的证书 |
| C04 [ApplicationDeployments](../../RelaxKonOS.Server/ApplicationDeployments/ApplicationDeploymentCatalogStore.cs) | 默认 S/application-deployments，部署服务写 catalog.json、operations.json、definition-mutations.json，[秘密存储](../../RelaxKonOS.Server/ApplicationDeployments/ApplicationDeploymentSecretStore.cs)写 secrets.json 并在 mounts/{应用}/{修订} 物化文件供发布版本使用 | 受保护值需要 K。挂载内容和源密文分开核查。清 D 可能同时断运行时文件引用、发布定义和回滚依据。进程仍存在不能证明可重启 |
| C05 [ProcessGuardian](../../RelaxKonOS.Guardian.Agent/WorkloadSupervisor.cs) | Agent 按 DataDirectory 读写 D/guardian/workloads.json、audit.jsonl，[脚本调度](../../RelaxKonOS.Guardian.Agent/ScriptTaskSupervisor.cs)另写 scripts.json。Server 经[命名管道](../../RelaxKonOS.Server/ProcessGuardian/NamedPipeProcessGuardianService.cs)交互，原生服务另由系统管理 | 区分 Agent 身份与指定运行账号。系统模式卸载移除 Guardian 服务，保留 D 也不能保证重启或定时执行。清 D 进一步丢定义，外部脚本文件按真实路径判断 |
| C06 [ComponentCenter](../../RelaxKonOS.Server/Installations/InstallationOperationStore.cs) | 安装协调器读写 S/installation-operations.json，[上传文件](../../RelaxKonOS.Server/Installations/InstallationFileReferenceStore.cs)在 S/installation-packages，任务计划用 [S/task-plans.db](../../RelaxKonOS.Server/TaskOrchestration/TaskPlanStore.cs)。[运行时来源](../../RelaxKonOS.PrivilegedHelper/RuntimeSourceProtection.cs)使用 Linux /etc/relaxkonos/runtime-sources 或 Windows ProgramFiles/RelaxKonOS-RuntimeTrust | Helper 验证的来源和安装证据不能由客户端草稿代替。组件路径分散，例 [FRP](../../RelaxKonOS.Server/Runtimes/FrpRuntimeManager.cs)还有 S/runtimes/frp/state.json、版本完整性文件，与 B09 的 Helper 目录不同。清 D 后即使程序还在也可能无法核对版本与事务 |
| C07 [Browser](../../RelaxKonOS.Server/Storage/Sqlite/SqliteBrowserRepository.cs) | [端点](../../RelaxKonOS.Server/Endpoints/BrowserEndpoints.cs)经仓储读写 DB.Bookmarks、History。网页显示依赖[客户端控件](../../Applications/RelaxKonOS.App.Browser/Views/BrowserMainView.axaml.cs) | 平台用户书签和访问历史随 DB。清 D 不等于清除客户端 WebView 的会话与缓存，其位置取决于平台控件，需单验 |
| C08 [EventAlerts](../../RelaxKonOS.Server/EventAlerts/EventAlertStore.cs) | 事件采集、告警动作与查询共用 [EventAlertsOptions](../../RelaxKonOS.Server/EventAlerts/EventAlertsOptions.cs)默认 S/event-alerts.db，含 operational_events、operational_alerts、alert_actions、alert_suppressions、event_source_checkpoints | 与主库、S/security-audit.db 不同。只换 DB 可能留下旧告警和身份关联，清 D 则丢检查点与静默记录。停服期间采集缺口、重启后重放范围需实测 |

### D · 平台与设备

| 编号与入口 | 位置、写入方 → 读取方 | 身份、清理与丢失结果 |
| --- | --- | --- |
| D01 [Registry](../../RelaxKonOS.Server/Storage/Sqlite/SqliteRegistryRepository.cs) | [注册表端点](../../RelaxKonOS.Server/Endpoints/RegistryEndpoints.cs)及设备、工作空间配置经缓存仓储访问 DB.RegistryKeys、RegistryEntries | 平台用户和工作空间作用域。重启缓存与删除持久键不同。清 D 丢平台键值，不等价于 Windows 注册表清理 |
| D02 [Settings](../../RelaxKonOS.Server/Startup/WorkspaceServiceRegistration.cs) | 工作空间服务读写 DB.Workspaces、AppSettings 和[壁纸目录](../../RelaxKonOS.Server/Storage/WorkspaceWallpaperStore.cs)。运行设置在 S/server-runtime-settings.json，[操作日志](../../RelaxKonOS.Server/Settings/SettingsOperationJournal.cs)在 S/settings-operations/operations.db。客户端另有 C/client-language.json | 用户配置、主机配置和服务身份分开。清 D 可能使上传壁纸和关联同时消失，不会撤销所有已生效的系统修改。仅重置 DB 可能留下运行配置和事务 |
| D03 [ServerCenter](../../Client/RelaxKonOS.Client/Services/ServerCenter/HostTargetStore.cs) | 客户端写 C/servercenter/host-targets.json、pinned-host-keys.json → 连接和部署。 [SSH 凭据](../../Client/RelaxKonOS.Client/Services/ServerCenter/SshCredentialStore.cs)为 Windows 同目录 ssh-credentials.bin 加当前用户 DPAPI，macOS Keychain 或 Linux Secret Service。远端安装器另写 D/install-state.json | 桌面账户、SSH 主机信任和平台设备授权分离。卸载 Server 不清客户端记录，历史可能过期。换用户复制 bin 不能证明可解密 |
| D04 [AppInstaller](../../Client/RelaxKonOS.Client/Services/Developer/DeveloperPackageManager.cs) | [虚拟盘](../../Client/RelaxKonOS.Client/Services/VirtualSystemDrive/VirtualSystemDrive.cs)默认 C/SystemDrive，包管理器写 Programs/External 与 System/external-catalog.json。[授权管理器](../../Client/RelaxKonOS.Client/Services/AppPermissions/JsonAppPermissionManager.cs)读写 C/app-permissions-v2.dat 或 .json。[应用数据](../../Client/RelaxKonOS.Client/Services/AppPermissions/AppDataManager.cs)另有 C/app-data/{appId} | 客户端授权、应用包和 Server 依赖分开。卸载 Server 不卸桌面包，但可使后端模块不可用。清 C 可能丢包、目录索引、授权和本地数据，不能只恢复 catalog |
| D05 [Welcome](../../Client/RelaxKonOS.Client/Services/DesktopWelcomePreferenceStore.cs) | [桌面首次配置](../../Client/RelaxKonOS.Client/ViewModels/Shell/DesktopShellViewModel.cs#L151)检查工作空间完成位和 C/desktop-welcome.json 的账号标记 | 任一标记为真即跳过自动引导。清 C 不清工作空间完成位，删除服务端数据也不直接重置本地标记。独立 Welcome 应用可手动打开 |

### 共享依赖与交叉检查

- **登录和设备**。DB 中 Users、LoginCredentials、Devices、OwnerDeviceKeys 与客户端设备私钥及记住的连接相互关联。保留旧 C 而新建 DB 时，检查旧设备和旧会话是否失效，不用旧登录失败推断服务数据已丢失。
- **模块加载**。S/module-management 下的 [module-trust.json](../../RelaxKonOS.Server/Startup/ModuleTrustStore.cs)、[privilege-plans.json](../../RelaxKonOS.Server/Startup/ModulePrivilegePlanStore.cs)及包目录关系到已安装模块可用性。Linux 还有 /etc/relaxkonos 下的模块策略。业务文件存在、模块成功加载、用户有权查看分别留证。
- **路径引用**。从 B06 的证书、C04 的挂载、B02 的 bind mount、C05 的命令和工作目录反向查 R、D、S、P。记录消费者、目标路径、实际账户、读取权限、是否运行时必需及重启时必需。进程已缓存文件时应额外检查下次重载。
- **恢复材料**。区分 DB 备份、单独 SQLite 库、受保护文件、系统密钥服务和用户文件。备份位于被删目录内时不算独立恢复副本。只登记密钥来源、验证结果和引用标识，不记录秘密值或导出明文。

## 4. 现行卸载与保留数据重装基线

### 4.1 平台分支

| 分支 | 卸载写入和删除 | 下一次安装的读取路径与待证事项 |
| --- | --- | --- |
| [Linux 系统模式](../../deployment/bootstrap/uninstall-relaxkonos.sh) | 检查根目录、安装记录及归属。停止并移除 Server、Guardian、Helper 的 systemd 单元，删除 R、/usr/local/lib/relaxkonos、指定 sudoers 和有标记的 PAM 配置。保留数据时将存在的 /etc/relaxkonos/server.env 以 0600 保存至 D/deployment/server.env，删除原服务环境与 Helper 配置。对 /etc/relaxkonos 只尝试删空目录 | [服务安装器](../../deployment/linux/install-relaxkonos-services.sh#L351)从现有或留存环境读取身份信息，重建 S 链接及服务。已有安装记录保留 installationId 并标记 installed=false。需核验实际服务 UID、HOME、密钥环和共享目录访问 |
| [Windows 系统模式](../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1) | 移除三项系统服务。已识别程序且保留数据时，查找 current、runtime 或直接 server 下的 appsettings.host.json，存在则复制到 D/deployment 并限制 ACL。核对并拆离程序下的 data 连接后删除 R。保留记录时写回未安装状态 | [安装器](../../deployment/windows/Install-RelaxKonOSServices.ps1#L207)优先现有主机配置，否则检查留存文件。需核验服务 SID、LocalService 解密、Junction 指向与 ACL，不能只看 DB 存在 |
| [Windows 个人模式](../../deployment/windows/Install-RelaxKonOSPersonal.ps1) | 卸载脚本要求非提升身份、当前用户 LocalAppData/RelaxKonOS-Personal 下的根及 windowsUser 记录。停止个人实例，执行个人权限卸载并移除 HKCU 启动项。系统模式复制主机配置的条件不适用 | 个人安装器在程序旁写 appsettings.host.json 并连接 D/server。需单独核实重装后的身份材料、个人权限、启动项和 D/compose，不能直接沿用系统模式结论 |

### 4.2 显式选择组件与删除数据

两端脚本在未指定组件却要求删除数据时，都会选择 smb、nginx、frp、mihomo，并拒绝删除数据时只选部分组件。Windows 还要求 ConfirmRemoveData。仅选择组件也可触发清理，即使保留 D。未选组件的普通卸载不执行下面四步。

[维护入口](../../RelaxKonOS.Server/Startup/MaintenanceStartup.cs)核验执行身份和数据根，调用[ManagedComponentCleanup](../../RelaxKonOS.Server/Installations/ManagedComponentCleanup.cs)。按以下顺序筛选所选项，每步更新 S/deployment/component-cleanup.json，异常或失败停止后续步骤。脚本核对成功、名称顺序和逐项结果。不要将暂存回执视为完成证明。

| 顺序 | 执行动作 | 失败或保留边界 |
| --- | --- | --- |
| 1 · SMB | 个人模式跳过。Linux 缺少受管 include 时不碰其他 Samba 安装。检查共享路径与 D 重叠、Windows 所有权及漂移后，逐项请求删除受管共享 | 不一致可中止。检查覆盖列出的共享，不能推及数据库目录、容器挂载或其他应用引用 |
| 2 · Nginx | 调用 RemoveOwnedInstallationAsync，传入个人模式标记 | 目标为有归属的安装。外部站点、目录授权和证书引用仍需独立核对 |
| 3 · FRP | 执行受管运行时操作，并检查受管 frpc 状态，必要时执行其卸载 | 可能修改 D 外的实例，不能用 D 是否保留判断结果 |
| 4 · Mihomo | 检查 Linux /var/lib/relaxkonos/managed-mihomo、P/state/mihomo-runtime.json 和旧版本目录 | 发现残留返回 deployment.component_ownership_missing。此处不删除台账管理的程序。前三项可能已有副作用，失败后还要检查服务是否仍处于停止状态 |

**需要核实的范围差异。** 默认 D 内资源可能被递归删除，却没有对应的组件清理步骤。反过来，自定义 D 外的固定路径可能保留配置和敏感文件。脚本成功仅说明所选维护步骤返回成功。既不能据此证明操作系统无残留，也不能证明未列出的业务仍可运行。

## 5. P0 实测交接与退出条件

四种模式的环境、样本、操作卡与证据模板见 [P1-01 基线与测试夹具](RelaxKonOS.StatelessApplications.P1-01.md)。LinuxUser 下程序位于 data_root/server，主库位于 state_root/server/relaxkonos.db。保留卸载移除 data_root/server 和 bin，保留配置、状态及缓存。不能照搬第 2 节的系统模式路径或四组件清理逻辑。

以下为待执行基线，尚未创建或还原测试机。只在可还原的隔离副本进行。当前任务不操作现有主机。优先参考[选择参数检查](../../Tests/Deployment/selective_uninstall_validation_checks.py)，该检查不能代替实际卸载。

| 编号 | 环境与样本 | 采证点 | 当前状态 |
| --- | --- | --- | --- |
| P0-L | Linux 系统安装，含外部与受管实例、数据库样本、共享、证书、Guardian 任务 | 保留数据卸载前、卸载后、重启后、原路径重装后分别验证原生请求、服务身份、安装 ID、密钥可用性、资源数量和权限 | 未执行 |
| P0-LU | Linux 用户安装，非 root 账号，默认 XDG 与自定义四根，Guardian 开启和关闭 | 按 LU-01 至 LU-07 核对四根、安装清单、进程与控制套接字、原库和同版重装，异常路径仅用隔离夹具 | 未执行 |
| P0-W | Windows 系统安装，含受管与外部共享、站点及客户端授权 | 同四时点检查服务 SID、Junction、ACL、共享访问、保存的主机设置和凭据解密 | 未执行 |
| P0-U | Windows 个人安装，同一桌面用户和独立 C | 同四时点检查个人目录、登录、旧会话、启动项、Compose 文件及个人代理路径 | 未执行 |
| P0-F | 隔离副本中建立固定路径与自定义 D 的交叉引用，准备共享重叠及 Mihomo 残留样本 | 先只读比对实际路径和递归删除范围。另在快照副本验证清理拒绝、前序副作用、回执及服务恢复，禁止使用真实业务数据 | 未执行 |

每台测试机先记录操作系统、安装模式、版本、安装选项和快照编号。独立于 R/D 保存可恢复副本，在隔离副本验证恢复后再做卸载。每条记录采用下列字段，敏感路径和身份脱敏，秘密仅记录引用及能否解密。

| 用例 / 应用编号 | 时点 | 逻辑位置 → 实际路径 | 谁写 / 谁读 / 运行身份 | 引用者与密钥验证 | 原生探测 / 应用观测 | 清理步骤与回执 | 差异及恢复结果 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 待填 | 安装前后分行记录 | 含链接、挂载及配置覆盖 | 含有效用户 | 不填秘密值 | 记录数量、权限、状态及脱敏摘要 | 标明未执行或逐项结果 | 通过、失败、阻塞或不适用原因 |

P0 记录现有行为，即使发现服务中断或状态丢失也应原样记录，不以设计目标替换实测值。完成条件为 30 项静态清单与注册项一致、各部署模式有可还原环境和保留数据重装证据、已核对实际密钥环及路径覆盖、差异均关联后续阶段。**当前完成静态清单与脚本基线，尚未满足整个 P0 的退出条件。**
