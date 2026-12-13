# P1-05 · 平台状态隔离实施设计

> 待实施。基线代码 `3023dfeb1`。本文承接 [P0 清单](RelaxKonOS.StatelessApplications.P0.md)、[P1 总方案](RelaxKonOS.StatelessApplications.P1.md)、[P1-01 的 F01、F06](RelaxKonOS.StatelessApplications.P1-01.md)及 [P1-02 权限边界](RelaxKonOS.StatelessApplications.P1-02.md)。现状为静态核对，新增接口和验收结果尚未实现或验证。

## 1. 范围与完成目标

本阶段负责 D01 Registry、D02 Settings、D04 AppInstaller、D05 Welcome。D03 ServerCenter 的卸载影响计算和四种安装模式预览留给 P1-06。这里仅核对重置或扫描不会改动 D03 的主机列表、SSH 凭据、主机信任、部署记录及远端安装。

平台数据应能按所有者和用途分别处理。用户重置当前工作空间的辅助功能时，只应改变该组偏好。重建桌面应用索引时，只能据可信证据恢复应用目录，不能恢复敏感许可。打开欢迎应用不应触发首次桌面配置。平台重新初始化后，原生资源是否存在仍交由各领域判断。

| 操作 | 允许写入 | 明确禁止 |
| --- | --- | --- |
| 查看注册表、读取偏好、刷新宿主设置 | 读取方内存，现有必要访问审计 | 补写默认值、修复坏数据、推进修订、执行系统设置 |
| 用户明确保存或恢复一组偏好 | 当前作用域内经校验的目标字段、对应修订和必要审计 | 全库删除、跨用户恢复、清除凭据、顺带更改网络或服务 |
| 发现本地包 | 只读候选及内存诊断 | 运行程序集、安装依赖、清权限、删目录或写索引 |
| 明确提交索引重建 | 验证通过的内存目录和派生索引 | 改包指针、重装、回滚、自动授予权限或处理卸载队列 |
| 重置引导状态 | 指定设备和账号的本地标记，或经独立确认的工作空间引导字段 | 初始化组件、触发部署、重置其他显示偏好或影响另一账号 |

**前置条件。** 以 P1-02 的身份绑定、权限修订、过期响应过滤和错误语义为基础。P1-01 的真实环境尚未验证时先做隔离夹具。无需等待 P1-04 文件写入改造，也不假定后续组件已经能脱离主库恢复。

## 2. 状态归属与公共规则

### 2.1 状态清单

路径记号沿用 P0。S 指标准部署下的 Server 内容根 data 的实际落点，C 指 ClientDataPaths.Root。Linux 用户模式须按 P1-01 的 U-state/server 解析 S。桌面用户、本次连接、平台用户、工作空间和设备不是同一身份。

| 状态 | 当前来源与作用域 | 缺失、损坏或重置的处理 |
| --- | --- | --- |
| 用户键、工作空间键、设备键 | DB.RegistryKeys、RegistryEntries，按 UserId、Scope、ScopeId、Path 和值名定位 | 明确不存在的已知设置可显示默认值；自定义键不存在保持不存在；损坏保留原文并报告 |
| 桌面、终端、窗口布局、Explorer、浏览器偏好 | [工作空间注册表](../../RelaxKonOS.Server/Registry/WorkspaceConfigurationRegistry.cs)的固定 JSON 根，子字段是投影 | 以对应根文档为并发单位。禁止为每个页面再存一份同名状态 |
| 设备呈现设置 | [DeviceConfigurationRegistry](../../RelaxKonOS.Server/Registry/DeviceConfigurationRegistry.cs)下的终端间距、同步和注册表外观 | 仅当前用户当前设备。设备缺失不能降级到用户或工作空间 |
| 应用配置 | [AppSettingsEndpoints](../../RelaxKonOS.Server/Endpoints/AppSettingsEndpoints.cs)通常读 AppSettings，Explorer 的 workspace/view 特例走注册表 | 重置仅处理明确定义的偏好，不能把 Git 内部凭据、连接信息等当成可抛弃设置 |
| 运行参数与其审计 | [ServerRuntimeSettingsStore](../../RelaxKonOS.Server/Settings/ServerRuntimeSettingsStore.cs)管理 S/server-runtime-settings.json，含 InstanceId 和 Revision | 缺文件时当前构造函数会创建新实例记录。拟将初始化限定在明确的宿主启动边界；普通查看、重置个人设置不生成新实例 |
| 宿主变更、任务和环境 | [HostSettingsEndpoints](../../RelaxKonOS.Server/Endpoints/HostSettingsEndpoints.cs)、[设置操作日志](../../RelaxKonOS.Server/Settings/SettingsOperationJournal.cs)及原生系统状态 | 只读刷新使用实时来源；个人重置不提交主机计划、不清除 S/settings-operations/operations.db |
| 桌面程序、目录索引、授权和私有数据 | C/SystemDrive/Programs/External、C/SystemDrive/System/external-catalog.json、C/app-permissions-v2.dat 或 .json、C/app-data/{appId} | 仅索引可由包重建。程序、来源证明、许可和应用数据分别维护 |
| 首次配置与欢迎应用 | WorkspacePreferences 的 DesktopDisplay.HasCompletedFirstTimeSetup、本机 C/desktop-welcome.json、独立的 Welcome 应用入口 | 两个标记影响首次配置。清一个不等于另一个被清，手动打开欢迎应用不应改写任一标记 |

### 2.2 请求归属和读写分流

```mermaid
flowchart TD
    UI[用户操作] --> Bind[捕获当前身份和目标范围]
    Bind --> Read[只读查询]
    Read --> Check{可核实结果}
    Check -->|已保存| Value[显示实际值和修订]
    Check -->|确认缺失| Defaults[展示默认投影或空结果]
    Check -->|损坏或不可用| Issue[保留现场并显示原因]
    Value --> Intent[用户明确选择变更]
    Defaults --> Intent
    Intent --> Gate[重新授权并复核目标和修订]
    Gate --> Commit[提交单一作用域的变更]
    Commit --> Ack[分别确认接受与持久化]
```

- Server 使用已认证主体、服务端解析的目标用户与 ScopeId。客户端以 ServiceId、ServerInstanceId、会话代次、当前主体、目标主体、工作空间、设备、权限修订和资源地址隔离远端结果。授权切换、提权过期或连接变化时先撤销旧票据，丢弃旧响应和旧事件。
- C 下的程序目录、语言和设备首启标记属于桌面用户配置。不能为了按远端主机隔离视图，重复安装同一个桌面包或搬迁本地文件。远端依赖是否就绪按连接单独核验。
- 只读观察与用户确认后的保存分别调用。合法缺失、权限拒绝、损坏、查询失败、过期数据分别处理。禁止捕获所有异常后返回可保存的空字典或默认对象。
- 既有协议仍按各自授权范围返回。只有需要多来源摘要的客户端扫描复用 P1-02 聚合语义，不将每个设置接口统一包装成资源列表。不得新增跨域的“全部恢复默认”接口。

## 3. D01 Registry · 地址、默认值与持久化

### 3.1 实际读写链

[RegistryEndpoints](../../RelaxKonOS.Server/Endpoints/RegistryEndpoints.cs) 的键和值列表会调用 EnsureWorkspaceDefaults。工作空间初始化覆盖 Terminal、Desktop、Explorer、Browser 和 WindowManager，设备初始化也会 CompareExchange。字段编辑经 [RegistryConfigurationFields](../../RelaxKonOS.Server/Registry/RegistryConfigurationFields.cs) 将字段地址映射回 JSON 根。[登录路径](../../RelaxKonOS.Server/Endpoints/AuthEndpoints.cs#L246)另有默认初始化调用。仅删除一个 GET 中的写入不足以解除耦合。

[StorageStartup](../../RelaxKonOS.Server/Startup/StorageStartup.cs) 在 SQLite 模式使用单例 [CachedSqliteRegistryRepository](../../RelaxKonOS.Server/Registry/CachedSqliteRegistryRepository.cs)，同时作为后台服务刷盘。EntryKey 已包含用户、范围、范围 ID、路径和值名。CompareExchange 在缺失时以 0 比较，写入后生成新 Revision，AppliedRevision 由后续持久化确认。内存模式另有实现。保留这些既有键和并发语义，不能把内存接收误报为磁盘保存完成。

### 3.2 拟议接口与处理顺序

| 接口或调整 | 输入、输出与不变量 |
| --- | --- |
| RegistryAccessResolver.Resolve(principal, targetUserId, scope, operation) | Server 内部返回已核实的 RegistryTarget 或既有拒绝结果。复用 TryScopeId、用户与工作空间归属、RegistryManage 的目标检查。用户枚举授权不能代替修改特定用户的授权 |
| RegistryDefaultProvider.TryProject(target, rootPath) | 纯函数，从 [RegistrySchema](../../RelaxKonOS.Server/Registry/RegistrySchema.cs) 和现有默认定义投影已知值，不调用 Upsert、CompareExchange 或 EnsureDefaults。不替自定义键造值 |
| RegistryValueSnapshot | 区分 Stored 和 Default，返回值、Revision、可空 AppliedRevision、受管字段来源。默认投影 Revision=0，AppliedRevision=null，无虚构更新时间。未知键保持原列表或不存在语义 |
| RegistrySettingsReader.Read(target, address) | 先查真实根并校验类型、JSON、模式版本与范围。仅可信缺失才投影。列表允许逐根标记不可读，不能把坏根隐藏成空树；单项损坏沿用领域错误，拒绝自动覆盖 |
| 现有 IRegistryRepository.CompareExchange | 首次明确保存使用 expectedRevision=0，其他修改使用读取的根修订。字段修改从同一份根快照进行 Patch 和整体校验，只提交一次。两位编辑者修改不同字段仍共享同一修订 |

1. 将读取所需的默认值构造从 EnsureDefaults 提取出来。查询列表、字段描述和单项时复用同一默认逻辑。真实记录优先，虚拟键与真实键去重。虚拟根不可执行删除、改名。首次编辑只创建目标根，不能初始化其余四组。
2. 用户作用域的 ScopeId 为目标用户。工作空间按现行 FindByUserId 获取并验证所有者。设备仅允许本人且 device_id 合法。两工作空间测试应按当前模型使用两个用户各自的工作空间，不假定已经支持同一用户任意切换多个工作空间。跨用户管理必须分别检查目标、提升有效期和动作。
3. 盘点自定义键改名、删除值、DeleteKeyTree 的现行约束。偏好重置不调用树删除。缺少并发前提的破坏性操作不得被重置接口间接触发。保留工作空间受管根与用户自定义目录之间的保护规则。
4. [SettingsChangesHub](../../RelaxKonOS.Server/Hubs/SettingsChangesHub.cs)按 UserId 和 WorkspaceId 或 DeviceId 匹配订阅。保留只发送修订的方式。接收端按地址和连接代次重新读，不把事件当成设置值。旧修订不覆盖新值，同修订后到的持久化确认仍须处理。提升管理其他用户时不擅自订阅对方事件。
5. 登录首次初始化若保留，限定为明确的新空间创建，不得对每次登录和重新连接无条件补全。以现有空间缺少部分键为独立测试，防止在 GET 前已补写而掩盖问题。

## 4. D02 Settings · 分域重置与冲突处理

### 4.1 需要一起调整的调用面

| 当前实现 | 改造要求 |
| --- | --- |
| [WorkspaceSettingsService.Read](../../RelaxKonOS.Server/Settings/WorkspaceSettingsService.cs)缺少 Desktop 时插入默认值，Save 要求正修订 | Read 走纯投影。Save 与 [WorkspaceEndpoints](../../RelaxKonOS.Server/Endpoints/WorkspaceEndpoints.cs) 同步接受明确的首次创建语义，不能只改其中一层 |
| [WorkspaceConfigurationRegistry.Read](../../RelaxKonOS.Server/Registry/WorkspaceConfigurationRegistry.cs#L33)对缺失或解析失败调用 Write；终端与布局读取对校验失败还会写回默认值 | 移除三处读取补写，分别表达未配置、有效、损坏。现有损坏文档不允许以默认值自动覆盖 |
| [Explorer 设置特例](../../RelaxKonOS.Server/Endpoints/AppSettingsEndpoints.cs#L26)读取前 EnsureDefaults，PUT 使用 If-Match 和 CompareExchange | 共用 Explorer 根修订。默认投影返回数值 ETag 0；首次保存要求对应 If-Match。普通 AppSettings 不随特例统一改变 404 或写入语义 |
| [ShellSettings](../../Client/RelaxKonOS.Client/Services/ShellSettings.cs)、[客户端保存](../../Client/RelaxKonOS.Client/Services/WorkspaceSettings/WorkspaceSettingsService.cs) | 读取并保留来源与修订，确认回执只作用于原会话和原草稿。切换用户后不将原窗口草稿带入新账号 |
| [Settings 页面](../../Applications/RelaxKonOS.App.Settings/Views/)及 [SettingsViewModel](../../Client/RelaxKonOS.Client/Apps/Settings/ViewModels/SettingsViewModel.cs) | 按实际保存边界列字段白名单。重点检查 AccessibilityPageContent、DailySettingsPageContent 及 SSH 桌面偏好，明确同一页面中属于本地和远端的不同值 |

### 4.2 修订与重置协议

- 拟在 [WorkspacePreferencesDto](../../Shared/RelaxKonOS.Protocol/Workspace/WorkspacePreferencesDto.cs)及[注册表契约](../../Shared/RelaxKonOS.Protocol/Registry/RegistryContracts.cs)中明确默认投影与已保存记录的区分。数值 0 仅表示已确认没有持久根的创建前提，不能由读取失败、缓存为空或客户端未初始化推算。缺少必需修订仍为 428，负数为 400，并发变化返回 409；Explorer 的 If-Match 格式错误保留现有校验。
- 已有终端和布局接口若没有携带修订，改成带 Value、Revision、PersistedRevision 的单一当前快照，写入携带 ExpectedRevision。同步替换端点、客户端、共享 SDK 与测试，禁止旧请求无条件写回。字段保存不可绕过根文档校验。
- 客户端拟引入 PreferenceResetIntent，包含目标范围、设置组、选定字段、来源修订和捕获的连接票据。只在客户端组织确认，不接收任意 JSON 路径作为服务端权限。展示变更前后差异后按现有领域接口提交。已为默认则不写入，不生成新修订。跨域操作拆成独立确认与结果，不能宣称跨文件和主机事务原子提交。
- 重置辅助功能只改变辅助功能字段。重置桌面外观不触碰首次配置完成位、应用授权、凭据和主机参数。SSH 桌面沿 [DesktopShellViewModel](../../Client/RelaxKonOS.Client/ViewModels/Shell/DesktopShellViewModel.cs#L338) 的本地偏好路径处理，不把当前挂起的远端工作空间当作写入目标。
- 当前切换自定义壁纸后会尝试删除旧图片。缓存接收新值时旧图片仍可能被磁盘版本引用。改为确认目标修订已持久化且旧图片不再被引用后再尝试清理。提交失败、修订冲突或刷盘失败不删原图。清理失败单独提示，不回滚已确认的偏好。
- 有效值缺失只展示默认值。已知文档损坏时禁用普通保存，保留可诊断状态。显式修复须另行核对原始证据，P1-05 不用重置冒充修复。宿主时间、网络、环境与 Server 运行配置通过独立的授权入口处理，刷新与个人重置不调用这些写入入口。

## 5. D04 AppInstaller · 索引可丢弃，授权不可推导

### 5.1 实际装载链

- [AppInstaller](../../Client/RelaxKonOS.Client/Apps/AppInstaller/AppInstallerApp.cs)由 [BuiltInApplicationRegistry](../../Client/RelaxKonOS.Client/Services/BuiltInApplicationRegistry.cs)提供。内建描述符发现另走 [ApplicationCatalogScanner](../../Client/RelaxKonOS.Client/Services/VirtualSystemDrive/ApplicationCatalogScanner.cs)。ScanAndRegisterBuiltInsAsync 会先调用 seeder，不能直接当作外部包只读扫描入口。
- [DeveloperPackageManager](../../Client/RelaxKonOS.Client/Services/Developer/DeveloperPackageManager.cs#L574)加载 external-catalog.json 后，启动扫描先清空内存目录，再枚举 Programs/External，跳过 .staging 和无效 ID。若根目录不可读，扫描记录诊断并返回。启动流程仍会继续清理、注册、保存目录和重试依赖释放。**根不可读可能被保存成空索引。**
- [ReadPointerAsync 与 ReadVersionAsync](../../Client/RelaxKonOS.Client/Services/Developer/DeveloperPackageManager.Direct.cs#L306)检查 current.json、versions/{versionId}、app.relaxkonos.json、manifest.json 及保留 ID 的 package-origin.json，校验入口、ID 和权限模型。ValidateManifest 已要求版本 2。初始化中另有拒绝旧模型后清授权和删目录的防御分支，不能据此断言每个坏包都会被删除。重扫不应进入任何删除分支。
- [官方包校验](../../Client/RelaxKonOS.Client/Services/Developer/OfficialDesktopPackages.cs#L43)有预设渠道、.roapp 文件、摘要及 VerifyFrozenAsync 等要求。安装时验证下载包与重扫时核对解压文件是两个不同证据。仅凭可编辑的来源 JSON、包 ID 或描述符相互匹配，不能证明全部可执行文件仍与受信包一致。
- [JsonAppPermissionManager](../../Client/RelaxKonOS.Client/Services/AppPermissions/JsonAppPermissionManager.cs)按 AppId 管理持久和临时决定。加载函数在部分缺失、模型不匹配或 JSON 异常时产生空集合，而[权限求值器](../../Framework/RelaxKonOS.Core/Applications/AppPermissionModel.cs#L95)还会使用默认策略。清空记录并不自动证明所有敏感能力已拒绝。

### 5.2 拟议内部接口

| 接口 | 输入与输出 | 边界 |
| --- | --- | --- |
| IInstalledPackageScanner.ScanAsync(scope, ct) | 固定的虚拟盘程序根 → PackageScanResult，含 P1-02 摘要、候选、问题、扫描代次及指针指纹 | 不接受任意目录，不改变在线目录，不执行程序集，不触发修复 |
| IPackageEvidenceVerifier.VerifyAsync(candidate, ct) | 候选、受信来源依据、固定版本 → Verified、Unverified、Invalid 及原因 | 区分安装授权、来源可信、内容一致和依赖兼容。读取失败不当作篡改定论 |
| PackageCatalogCoordinator.CommitAsync(scan, expectedGeneration, ct) | 复查所属桌面配置、目录代次和当前指针后发布不可变快照，返回内存结果和缓存保存结果 | 与安装、升级、卸载和回退串行协调。旧扫描不得覆盖新指针，不因索引写失败删除程序 |
| PermissionSnapshotReader.Read(appId, identity) | 记录状态、授权适用身份、权限模型、许可修订与有效决定 | 只读。缺失、不可解密、损坏、拒绝和未请求分开。不能自动重建用户确认 |

### 5.3 重建与激活顺序

1. **固定范围。** 由宿主取得 [VirtualSystemDrive](../../Client/RelaxKonOS.Client/Services/VirtualSystemDrive/VirtualSystemDrive.cs) 的外部程序目录和当前代次。区分已确认空目录、根缺失、拒绝、部分枚举与取消。启动首次创建目录与手动重扫分开。
2. **构造候选。** 读当前指针后只验证所指版本。校验路径边界、链接、清单、入口、权限声明及来源。不得按最新修改时间挑选版本，不自动切到 previousVersionId。发现重复身份、无效入口或目录越界时隔离该候选，保留原文件。
3. **验证内容。** 官方包优先复用与已安装版本精确匹配的可信发布物及清单，核对实际载荷集合与逐文件摘要，包括入口及可加载依赖。若现有发布证据不足，后续安装阶段需留存由可信渠道验证、可独立核实的内容清单。与程序同目录且可一并改写的自报摘要不能作为唯一凭据。仅有新版发布物时不拿新版替代旧版。开发直装、本地包按原渠道政策核验，不能因位置或名称而升级为官方来源。
4. **处理不完整结果。** Complete 时才可整体替换索引。Partial 只展示已核验项目及缺口，不覆盖完整磁盘索引。Unavailable、取消、代次变化不提交。旧索引可作为过期提示，不能让未核验项目继续获得新激活。确认根为空也不得清授权、私有数据或远端依赖。
5. **提交与执行分离。** 重核 current.json 和内容身份后原子保存派生索引。缓存只读时仍可使用已核验的内存结果，明确记录未落盘。激活前再核对版本、来源、权限和依赖，保留原兼容性检查。扫描本身不得调用 CreateLoaded、安装后端模块、清理 .staging、释放依赖或启动应用。已有维护任务归各自生命周期执行并独立记账。
6. **授权隔离。** 不从清单 requestedPermissions、外部索引、旧版本目录或同名应用恢复许可。明确拒绝优先，过期临时授权不能复活。来源或信任主体变化、权限新增或无法证明授权连续性时，新增敏感能力必须重新授权。授权文件损坏时保留原件，禁止默认策略自动放行受影响的敏感权限。已运行应用发现身份变化时停止发放新能力，按原窗口退出机制保护未保存内容，不在扫描回调里强制删除或卸载。

重扫只能重建本地应用事实。跨端依赖另见 [JointAppDeploymentService](../../Client/RelaxKonOS.Client/Services/Installation/JointAppDeploymentService.cs) 与 [P1-03](RelaxKonOS.StatelessApplications.P1-03.md)。Server 离线或更换主机只改变依赖可用性，不应移除桌面程序。

## 6. D05 Welcome · 欢迎入口与首次桌面配置

[WelcomeApp](../../Applications/RelaxKonOS.App.Welcome/WelcomeApp.cs)提供记事本、文件管理器、设置和安装器的跳转按钮。首次配置由 [DesktopShellViewModel.TryTriggerFirstTimeSetupAsync](../../Client/RelaxKonOS.Client/ViewModels/Shell/DesktopShellViewModel.cs#L151) 与 [ShellRuntime](../../Client/RelaxKonOS.Client/Services/ShellRuntime.cs#L604) 驱动，不能用 WelcomeApp 的窗口测试替代。现行逻辑检查工作空间标记和[本机偏好](../../Client/RelaxKonOS.Client/Services/DesktopWelcomePreferenceStore.cs)，任一为真就跳过。对话框返回且会话仍匹配时会将完成位置真，返回未保存时还会触发后台保存。

| 工作空间完成位 | 当前设备账号标记 | 已成功读取偏好时的自动行为 |
| --- | --- | --- |
| 否 | 否 | 允许显示首次配置，单会话只打开一个 |
| 否 | 是 | 本设备不再自动打开，不改远端 |
| 是 | 否 | 不自动打开。删除本地文件不能覆盖工作空间决定 |
| 是 | 是 | 不自动打开，不重复写入 |

**拟议变更**

- 本地标记由当前 ServiceId 和用户名拼接摘要改为带版本的结构化身份键，绑定稳定服务、可验证的服务实例、用户 ID 和设备 ID。ServiceId 使用 [IAuthSession](../../Client/RelaxKonOS.Client/Services/Auth/IAuthSession.cs) 的稳定标识，不取临时隧道端口，不把整个路径强制转为大写。实例不可核实时仅记当前会话，不能猜测旧身份。旧偏好键不做双读或迁移，可能重新出现一次引导。
- 将 HasCompleted、MarkCompleted 的裸字符串参数改为 WelcomeScope，增加 Read、MarkCompleted、ClearCurrent 的明确结果。对同一桌面配置串行读改写，以临时文件替换，保留其他账号标记。文件损坏或读取被拒绝时不按空列表覆盖。清单只含偏好，不能用于登录或授权。
- 将首次配置的布尔回调改成 Saved、Skipped、Cancelled 三种结果。仅 Saved 通过正常偏好保存提交远端完成位。Skipped 仅记当前本地身份，Cancelled 仅抑制本会话重复打扰。保存冲突不记录完成。手动打开 Welcome、关闭窗口或点击跳转按钮均不触发配置保存或组件安装。
- 在读取偏好前、弹窗前、保存前和结果回传时核对同一主体及代次。工作空间读取失败时不出现可覆盖已有设置的空白引导。需要再次查看时优先提供单次手动打开，不自动清除两处标记。全局桌面偏好重置默认保留引导位。

## 7. 实施顺序与工作范围

| 工作项 | 代码范围与依赖 | 交付检查 |
| --- | --- | --- |
| 05-1 固定现状 | P1-01 的 F01、F06，注册表仓储、配置端点、桌面包启动及首次引导回调 | 对比冷启动、登录、首次读取、重复刷新各自产生的写入，不能把启动副作用混入查询 |
| 05-2 D01 | Server/Registry、RegistryEndpoints、AuthEndpoints、Storage、SettingsChangesHub，Shared 协议与注册表消费者 | 默认投影可读、首次并发保存仅一方成功、设备和跨用户提升边界不变 |
| 05-3 D02 | WorkspaceEndpoints、AppSettingsEndpoints、WorkspaceSettingsService、壁纸存储、ShellSettings、设置页和终端及布局调用方 | 同一设置只有一份权威修订。冲突不覆盖、刷盘失败不删旧图片，个人重置不调用宿主写操作 |
| 05-4 D04 | DeveloperPackageManager 及 Direct、DesktopDependencies 分部，OfficialDesktopPackages、虚拟盘、权限管理和 AppInstaller | 只读扫描、证据验证、索引提交和安装维护各自可测。先补可信证据再开放重建后的激活 |
| 05-5 D05 | DesktopWelcomePreferenceStore、DesktopShellViewModel、ShellRuntime、首次配置对话框、Welcome 应用回归 | 依赖 05-3。四种标记组合和三个回调结果均有覆盖，跨账号回执被丢弃 |
| 05-6 集成 | 真实启动入口、隔离客户端配置、Server SQLite 和内存仓储、相关协议测试 | 逐项执行第 8 节，记录重启、换服和权限失效结果，向 P1-06 提交无副作用断言 |

05-4 可在 05-1 后独立推进。涉及修订或返回类型变化时，须在同一变更中同步服务端、共享协议、客户端、应用包、测试替身、示例和文档，不设置旧格式回退。修改前检索全部调用方，Android 专项说明归[客户端自有文档](../../Client/RelaxKonOS.Client.Android/docs/)。本阶段不要求更换部署脚本或清空实际数据。

## 8. 验收矩阵

**测试环境。** 使用隔离客户端根 C1/C2、两台逻辑主机 H1/H2、用户 A/B 各自的工作空间 W1/W2、A 的两台设备 V1/V2。用同名设置、不同值检验串读。补同一 URL 更换 Server 实例、同名新用户、新会话、提权到期及隧道换端口。真实 SQLite 与内存仓储分别跑适用场景；内存模式不承诺跨进程持久化。包夹具只在临时虚拟盘内复制和修改，不接触在线程序和真实凭据。

| 编号 | 操作与故障注入 | 通过条件 |
| --- | --- | --- |
| 05-T01 | 空注册表分别读取键、值、Desktop、Explorer、Terminal、WindowManager 和设备偏好两次 | 能呈现已知默认值；无新增键值、写事件、修订、刷盘请求或运行时初始化。普通未知键仍为空 |
| 05-T02 | W1/W2 放同名键，A 在 V1/V2 使用不同设备设置。跨用户查看后撤销提升，延迟旧响应 | 设备与工作空间互不串读。提权失效立即清除越权结果，不接收其他用户的通知 |
| 05-T03 | 两个调用方读取同一虚拟根，以 0 并发首次保存；再通过设置页和注册表字段并发编辑 | 各轮只有一个提交成功，另一方 409 并保留草稿。不创建其他默认组，拒绝缺失或非法前提 |
| 05-T04 | 注入损坏 JSON、结构不合法、仓储不可用、读权限不足 | 错误不变成可提交的默认值。原始记录、修订和文件不变。无后台自动修复 |
| 05-T05 | 连续保存两个修订，延迟第一个刷盘及通知，模拟持久化失败后重试并重启 | 旧回执不回退视图，未持久化时不显示已落盘。恢复后按最终成功修订读取，其他范围不受影响 |
| 05-T06 | 分别重置辅助功能、日常偏好、设备外观，另测 SSH 桌面与普通会话切换 | 只命中白名单字段。首次引导位、用户收藏、凭据、授权、远端设置及其他设备保持原值，除非是本次明确选中的字段 |
| 05-T07 | 通过原生途径修改隔离主机设置后刷新，再执行个人重置 | 可读时展示实测值。调用日志中主机配置提交、网络变更、计划创建和服务控制均为零 |
| 05-T08 | 变更自定义壁纸，模拟并发冲突、刷盘失败、快速切回和清理失败 | 仍被正式版本引用的图片可读，未持久化时不删除，清理失败不丢已确认偏好 |
| 05-T09 | 删除或损坏外部目录索引，保留可信版本和载荷，断开 Server 重扫两次 | 可从可信证据重建相同清单，无重复注册。程序指针、授权和私有数据不变，不启动程序或远端部署 |
| 05-T10 | 程序根不可读、仅个别子目录拒绝、索引只读、扫描中取消及升级切换指针 | 不以空或部分结果覆盖完整目录。旧代次不能提交，过期条目不能自动激活。缓存写失败有明确诊断 |
| 05-T11 | 篡改入口或依赖文件，伪造保留 ID 来源，自报摘要，错误版本指针、目录越界、缺可信发布物 | 不执行、不注册为可启动的可信包、不自动降版或清目录。区分证据不足与已确认损坏 |
| 05-T12 | 清空或损坏授权文件，切换包信任来源、增加敏感权限或等待临时许可到期 | 无敏感权限静默恢复，用户拒绝不因重扫丢失，损坏文件不被空集合覆盖，受影响应用须重新确认 |
| 05-T13 | 四组引导标记组合逐项启动，再仅清当前本地标记 | 行为符合第 6 节。远端为真时不自动重开，不修改其他账号记录或远端字段 |
| 05-T14 | 分别保存、跳过、取消，写入失败、弹窗中切换账号，手动打开 Welcome 并关闭 | 仅明确保存可修改当前工作空间，跳过仅当前设备，取消仅当前会话。旧回调不发布，不产生组件安装或授权 |
| 05-T15 | 分别使用原 C 加新 Server、全新 C 加原 Server、同地址新实例及相同 ServiceId 换隧道端口 | 正确区分本地偏好、远端数据、设备信任和包依赖。旧授权不因账号同名恢复，换端口不导致重复安装 |
| 05-T16 | 对以上读取、默认预览和扫描执行首次、重复、取消，与同时间无操作窗口对照 | 除允许的审计外无业务写入。D03 主机列表和信任、宿主原生资源、其他账号的设置和目录均无非预期变化 |

### 8.1 测试落点与交接

- D01 扩展 [ServerCoreChecks.Registry](../../Tests/Server/RelaxKonOS.Server.Tests/ServerCoreChecks.Registry.cs)、[RegistryAccessChecks](../../Tests/Server/RelaxKonOS.Server.Tests/RegistryAccessChecks.cs) 和 [RegistryCapabilityChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/RegistryCapabilityChecks.cs)。覆盖公开端点及真正的缓存刷盘路径，不能只测默认构造器。
- D02 扩展 [WorkspacePreferences 测试](../../Tests/Client/RelaxKonOS.WorkspacePreferences.Tests/Program.cs) 与[壁纸测试](../../Tests/Client/RelaxKonOS.Wallpaper.Tests/Program.cs)，验证修订、异常重试、字段范围及重启后的引用。
- D04 扩展 [OfficialRoappChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/OfficialRoappChecks.cs)、[OfficialStoreChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/OfficialStoreChecks.cs) 和 [DirectDeployDependencyChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/DirectDeployDependencyChecks.cs)，增加真实初始化流程与扫描期间零加载、零清理计数。
- D05 保留 [WelcomeWorkspaceChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/WelcomeWorkspaceChecks.cs)，另测 Shell 首次配置和文件存储。使用可控回调复现会话切换，不依赖固定等待。
- 每条证据记录提交、模式、身份代号、作用域、变更前后的 Revision 与 AppliedRevision、目标文件摘要、调用计数、原生资源对照、测试结果和缺口。只记录脱敏标识，不归档注册表原值、密钥、凭据或完整授权文件。
- P1-05 的退出要求为适用用例有自动化和必要的真实入口证据。越权展示、读取写入、误删、不可验证包启动、许可自动恢复、持久化失败却报告成功均阻止通过。未执行、失败、阻塞和不适用分别列出。当前全部用例待执行。
