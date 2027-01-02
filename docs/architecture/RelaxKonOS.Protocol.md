# RelaxKonOS Protocol 通信协议层

> 本文档定义 RelaxKonOS Client↔Server 通信协议契约层 `Shared/RelaxKonOS.Protocol`：模块结构、序列化约定、REST 端点、SignalR Hub 契约、认证集成方式。
>
> * 架构原则见 [`RelaxKonOS.Architecture.md`](./RelaxKonOS.Architecture.md) §4.8
>
> * 当前实现状态见 [`RelaxKonOS.md`](../README.md) §4.8
>
> * 登录与身份见 [`RelaxKonOS.Authentication.md`](../platform/RelaxKonOS.Authentication.md)
>
> * Workspace 模型见 [`RelaxKonOS.Workspace.md`](./RelaxKonOS.Workspace.md)

***

## 1. 定位与边界

`RelaxKonOS.Protocol` 是 Client↔Server **唯一**通信契约层。所有 Client/Server 通信必须经过 Protocol，禁止业务代码直接调用 HTTP / WebSocket / TCP。

**包含**：DTO、Message、API Contract（路由常量）、SignalR Hub 接口、序列化约定。

**不包含**（边界）：

* 客户端代理实现（`HubConnection` 包装、typed HttpClient）→ 位于 `RelaxKonOS.Client`

* Server 端 Hub 实现与端点实现 → 位于 `RelaxKonOS.Server`

* Server 端 OS 抽象（`IIdentityProvider` / `IFileSystem` 等）→ 位于 `RelaxKonOS.Server` 内部

Protocol 程序集**零 PackageReference**，不引用 Core（避免线协议与 Core 版本耦合）。

***

## 2. 通信框架

```mermaid
flowchart LR
    Client["RelaxKonOS.Client\n(Avalonia / Android)"]

    subgraph Protocol["Shared/RelaxKonOS.Protocol (零外部依赖)"]
        REST["REST API (/api/v1.0/*)\n认证 / 工作区 / 文件 / 模块 / 运维"]
        HubWS["SignalR: /hubs/workspace\n桌面状态 / 设备与控制权广播"]
        HubTerm["SignalR: /hubs/terminals\n远端 PTY 字节流 (断连不自动重连)"]
        HubPerf["SignalR: /hubs/performance\n实时性能快照推送"]
        HubGuard["SignalR: /hubs/guardian-logs\nProcess Guardian 守护日志流"]
    end

    Server["RelaxKonOS.Server\n(Core + ServerModules / ModuleHost)"]

    Client <-- "HTTPS + Bearer JWT" --> REST
    Client <-- "WebSocket (降级 SSE/长轮询)" --> HubWS
    Client <-- "双向字节流" --> HubTerm
    HubPerf -- "单向推送" --> Client
    HubGuard -- "按工作负载订阅推送" --> Client
    REST --> Server
    HubWS --> Server
    HubTerm --> Server
    Server --> HubPerf
    Server --> HubGuard
```

| 通道                                     | 用途                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| -------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **REST API**（`/api/v1.0/*`）              | 请求-响应：身份（auth）、Workspace/Session/Device、控制权、桌面状态、**文件管理**（files）、**浏览器**（browser 书签/历史/设置）、**Workspace 偏好**（`/workspaces/{id}/preferences` 壁纸/主题/调色板/显示/编码/默认程序）、**系统监控**（system performance 与分页 processes）、**Docker**（docker 引擎安装/容器/镜像/网络/卷/Stack）、**防火墙**（firewall 状态/规则/默认策略，UFW 与 Windows Defender Firewall）、**Git**（git 引擎/仓库/分支/提交/合并/变基/远程）、**隧道**（tunnels FRP profiles/runtime/frps/审计）、**证书**（certificates ACME 预检/签发/续期/部署/吊销/operation）、**Web 服务器**（webservers Nginx 发现/重载/配置测试/集成/operation）、**注册表**（registry schema/keys/values）、**应用私有配置**（app-settings 按用户+作用域+应用+key）、**应用能力**（capabilities 文件/终端/网络等权限声明）、**镜像源**（image-mirrors Docker 拉取镜像前缀）、**进程守护**（guardian 工作负载/安装状态）、健康检查（health） |
| **SignalR Hub**（`/hubs/workspace`）     | 实时双向：桌面状态增量广播、设备上下线通知、控制权变更通知、Session/Workspace 状态变更通知                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| **SignalR Hub**（`/hubs/terminals`）     | 实时双向：远端 PTY 字节流中继（输入/输出/尺寸/退出/会话附加/列表/手动终止）。PTY 由 `TerminalSessionManager` 持有，与 Hub 连接解耦                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| **SignalR Hub**（`/hubs/performance`）   | 实时单向：至少一个客户端显式订阅期间，服务端统一采样器每秒广播 `PerformanceRealtimeSnapshotDto`（CPU/内存/文件系统/磁盘/网络/GPU/网络地址）；客户端以 REST history 回补重连空洞                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                  |
| **SignalR Hub**（`/hubs/guardian-logs`） | 实时单向：Process Guardian 守护日志广播；客户端 `Subscribe/Unsubscribe` 按工作负载订阅，服务端按工作负载 ID 推送日志快照和访问终止通知                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                       |

SignalR 内部走 WebSocket（不可用降级 SSE/长轮询），**不裸用 WebSocket**。Workspace 多设备通过 SignalR Group（一个 Workspace 一个 Group）广播。Terminal Hub 不启用 `WithAutomaticReconnect`（自动重连后服务端不会自动重新附加会话），恢复路径是"再次登录打开终端 → 重新 `Start(Attach)` → 回放 1MB 缓冲快照"。

所有 Hub 路径常量集中在 `RelaxKonOsEndpoints`（`WorkspaceHubPath` / `PerformanceHubPath` / `GuardianLogsHubPath`）。

***

## 3. 模块结构

```text
Shared/RelaxKonOS.Protocol/
├── Common/              # HostPlatformKind、ClientPlatformKind、RelaxKonOsEndpoints（含 Hub 路径）、ProblemDetails、RelaxKonOsJsonOptions、ServerDescriptorDto
├── Identity/            # UserDto、AuthTokens、LoginRequest/Response、RefreshToken、Logout、AuthApiRoutes
├── Workspace/           # WorkspaceDto、SessionDto、DeviceDto、ControllerLeaseInfo、3 enum
│                        # WorkspacePreferencesDto（含 desktopExperience + desktopDisplay + 文本编码）、DefaultAppMappingDto
│                        # DesktopExperiencePreferencesDto（appearance + systemStyleId + shell）
│                        # AppearancePreferencesDto / ThemePaletteContract / ThemePaletteDefaults / ThemePaletteImport
│                        # SystemStyles/（SystemStyleRecipes / SystemStyleTokenContract / SystemStyleManifestDto
│                        #               / SystemStyleManifestValidator / BuiltInSystemStyles）
│                        # DesktopDisplaySettingsDto、WorkspaceWindowLayoutDto、TextEncodingPreferences、TerminalSettingsDto
│                        # WorkspaceApiRoutes（含 Preferences）、RegisterDeviceRequest / CreateWorkspaceRequest
│                        # RequestControlRequest、WorkspaceSnapshotDto
├── Desktop/             # DesktopStateDto/Patch、IconPositionDto、WallpaperDto、ThemeKind
├── Files/               # FileSystemEntryType/Dto、FileEntryDto、DirectoryDto、DriveDto、SpecialLocationDto/SpecialFolderKind
│                        # FilePropertiesDto、UpdateUnixPermissionsRequest、Rename/Move/CopyRequest、FileApiRoutes
├── Browser/             # BookmarkDto、HistoryEntryDto、Create*Request、BrowserSettingsDto、BrowserApiRoutes
├── SystemMonitor/       # 兼容 SystemMetricsDto + 新 PerformanceInfo/RealtimeSnapshot/Capabilities
│                        # CpuUsageDto、MemoryUsageDto、DiskUsageDto、NetworkUsageDto、GpuUsageDto、NetworkAddressDto
│                        # ProcessInfoDto、ProcessPageDto、KillProcessResultDto、SystemMonitorApiRoutes
├── Docker/              # DockerResourceDtos（容器/镜像/网络/卷/服务 DTO）、DockerStackDtos（Stack/Service/Validate/Deploy）
│                        # DockerStatusDto、DockerEngineChange、DockerApiRoutes
├── Git/                 # GitDtos（仓库/分支/提交/变更/差异/合并/远程/状态/登录 DTO）、GitApiRoutes
├── Firewall/            # FirewallDtos（状态/规则/默认策略/变更请求/结果）、FirewallApiRoutes
├── Tunnels/             # TunnelContracts（Profile/Definition/Secret/Runtime/Audit/Frps/登录 DTO）、TunnelApiRoutes
├── Certificates/        # CertificateContracts（证书/挑战/密钥/operation/预检 DTO）、CertificateApiRoutes
├── WebServers/          # WebServerContracts（Nginx 实例/状态/配置测试/集成/operation DTO）
│                        # WebServerSiteContracts（站点/配置/证书绑定 DTO）、WebServerApiRoutes
├── Registry/            # RegistryContracts（Schema/Key/Value/浏览 DTO）、RegistryApiRoutes（注入 AppSettings 路径，共用 app-settings 端点前缀）
├── AppSettings/         # AppSettingsContracts（应用私有配置 DTO、乐观并发 revision）、注入 WorkspaceApiRoutes/RelaxKonOsEndpoints
├── Capabilities/        # AppCapabilityContracts（应用能力/权限声明/授权 DTO）、注入 AppSettings 端点前缀
├── ImageMirrors/        # ImageMirrorContracts（镜像源 DTO、选择/目标服务）、注入相关端点路径常量
├── ProcessGuardian/     # GuardianStatusDto（工作负载/状态/健康/安装 DTO）、ProcessGuardianApiRoutes
└── Hubs/                # Workspace Hub：IWorkspaceHubClient/Methods/Events、JoinWorkspaceRequest、事件参数
                         # Terminal Hub：ITerminalHubClient、TerminalHubMethods/Events、StartTerminalRequest、AttachTerminalResponse、TerminalSessionInfo
                         # Performance Hub：IPerformanceHubClient、PerformanceHubMethods/Events（广播 RealtimeSnapshot）
                         # GuardianLogs Hub：IGuardianLogsHubClient、GuardianLogsHubMethods（Subscribe/Unsubscribe）、GuardianLogsHubEvents
```

命名空间：`RelaxKonOS.Protocol.{Common,Identity,Workspace,Desktop,Files,Browser,SystemMonitor,Docker,Git,Firewall,Tunnels,Certificates,WebServers,Registry,AppSettings,Capabilities,ImageMirrors,ProcessGuardian,Hubs}`。

DTO 风格：`sealed record` + 主构造（或无参构造 + 公开 setter，供 EF Core JSON 列追踪可变集合）+ `[property: JsonPropertyName]`，对齐 `Framework/RelaxKonOS.Core` 风格。ID 用 `Guid`，时间用 `DateTimeOffset`，状态用 `enum`。所有集合属性（如 `DefaultApps`）使用可变 `List<T>`，EF Core 以合成序号追踪 JSON 子项，禁止以新集合整体替换。

***

## 4. 序列化约定

`RelaxKonOsJsonOptions.Default` 统一序列化：

* `JsonSerializerDefaults.Web`：camelCase + 大小写不敏感

* `JsonStringEnumConverter`：枚举序列化为 camelCase 字符串（如 `"linux"`、`"running"`、`"controller"`）

* 时间：`DateTimeOffset` → ISO 8601

Server MVC（`AddControllers().AddJsonOptions`）与 SignalR（`AddSignalR().AddJsonProtocol`）共用此配置。Client Http 也用同一份 options 反序列化。

所有 DTO 公开成员显式标注 `[property: JsonPropertyName("camelCaseName")]`，钉死线协议，避免 C# 重命名导致线协议破坏。

***

## 5. REST 端点

路径前缀 `/api/v1.0`，错误统一返回 `ProblemDetails`（RFC 7807 子集）。路由常量集中在 `AuthApiRoutes` / `WorkspaceApiRoutes`。

**路由常量分两类，混用会静默改变实际路径**：

* **绝对常量**（含 `/api/v1.0` 前缀，如 `ApplicationDeploymentApiRoutes.Applications`、`AuthApiRoutes.Login`）：供客户端拼接 URL。
* **相对常量**（`*Pattern`，如 `ApplicationsPattern = "/applications"`）：供服务端在 `MapGroup` 内注册。

`MapGroup` 会把组前缀与传入的模式**直接拼接**（`RoutePatternFactory.Combine`），不会识别"绝对路径"。因此在非空前缀的组内传入绝对常量，实际路径会变成前缀重复的 `/api/v1.0/x/api/v1.0/x/...`：服务端照常启动、编译无警告，客户端只会收到 `404`——表现像"服务器未提供该接口"（`application-deployment.http_404`），实为路径写错。绝对常量只允许用于空前缀的组（如 `MapGroup("")`），或直接 `app.Map*`。

> 2026-09-20 实例：`ApplicationDeploymentEndpoints` 的 `GET/POST /applications` 曾误用绝对常量 `Applications`，实际注册为 `/api/v1.0/application-deployments/api/v1.0/application-deployments/applications`，导致客户端所有"应用部署"读取 404；改用 `ApplicationsPattern` 后恢复。

### 认证

| 方法   | 路径                     | 请求                    | 响应                     | 认证  |
| ---- | ---------------------- | --------------------- | ---------------------- | --- |
| POST | `/api/v1.0/auth/login`   | `LoginRequest`        | `LoginResponse`        | 无   |
| POST | `/api/v1.0/auth/refresh` | `RefreshTokenRequest` | `RefreshTokenResponse` | 无   |
| POST | `/api/v1.0/auth/logout`  | `LogoutRequest`       | 204                    | JWT |
| GET  | `/api/v1.0/auth/me`      | —                     | `UserDto`              | JWT |

注销返回 204 后，当前登录的所有用户访问令牌和刷新令牌均失效，包含并发轮换产生的令牌。再次访问受保护的用户 API 或刷新返回 401。已连接的用户 Hub 按登录会话断开。提交其他登录的刷新令牌也不会撤销该登录。Core 内存中不存在的登录无法使用原用户 JWT 重连。文件能力令牌采用独立认证策略，必须携带原登录的 sid、amr 和应用标识 app_id。服务核对活动会话的用户、工作区、设备、认证方式及用户安全版本。缺少绑定的令牌直接拒绝。注销后该登录签发的文件令牌失效，同设备的其他登录不受影响。

### Server

| 方法  | 路径                                     | 请求 | 响应                       | 认证  |
| --- | -------------------------------------- | -- | ------------------------ | --- |
| GET | `/api/v1.0/server/capabilities`          | —  | `ServerCapabilitiesDto`  | JWT |
| GET | `/api/v1.0/server/host-operating-system` | —  | `HostOperatingSystemDto` | 无   |

`/server/host-operating-system` 是**唯一一个不要求凭据的 Server 信息面**，存在理由只有一条：客户端要在**尚未登录、手上也没有可用密码**时，为一条保存的连接选出正确的平台标记。因此它只回答 `HostOperatingSystemKind`（`unknown` / `ubuntu` / `debian` / `linux` / `windows10` / `windows11` / `windowsServer`），不含账号、版本、配置、路径或主机身份；任何想往响应里增加的东西都要先过这条标准。

`unknown` 同时表示「宿主不是这几类」与「问不出来」（`RtlGetVersion` 失败、平台既非 Windows 也非 Linux）；客户端对两种情况都必须回落通用标记，不得猜成其中任何一个。`linux` 是 Linux 上唯一的兜底答案：读得到 `/etc/os-release` 的 `ID` 时按 `ubuntu`/`debian` 回到具体发行版，读不到或不是这两者时也只声明「这是一台 Linux 宿主」，不冒充发行版。类别只描述产品标记，能力仍由 `ServerCapabilitiesDto` 回答，两者不可互相替代。路由常量见 `ServerApiRoutes`。

### Workspace

| 方法   | 路径                                        | 请求                       | 响应                          | 认证                |
| ---- | ----------------------------------------- | ------------------------ | --------------------------- | ----------------- |
| GET  | `/api/v1.0/workspaces`                      | —                        | `WorkspaceDto[]`            | JWT               |
| GET  | `/api/v1.0/workspaces/{id}`                 | —                        | `WorkspaceDto`              | JWT               |
| POST | `/api/v1.0/workspaces`                      | `CreateWorkspaceRequest` | `WorkspaceDto`              | JWT               |
| GET  | `/api/v1.0/workspaces/{id}/sessions`        | —                        | `SessionDto[]`              | JWT               |
| GET  | `/api/v1.0/workspaces/{id}/devices`         | —                        | `DeviceDto[]`               | JWT               |
| GET  | `/api/v1.0/workspaces/{id}/desktop`         | —                        | `DesktopStateDto`           | JWT               |
| PUT  | `/api/v1.0/workspaces/{id}/desktop`         | `DesktopStatePatch`      | `DesktopStateDto`           | JWT（仅 Controller） |
| POST | `/api/v1.0/workspaces/{id}/control/request` | `RequestControlRequest`  | `ControllerLeaseInfo` / 409 | JWT               |
| POST | `/api/v1.0/workspaces/{id}/control/release` | —                        | 204                         | JWT               |
| POST | `/api/v1.0/devices`                         | `RegisterDeviceRequest`  | `DeviceDto`                 | JWT               |

### Files（文件管理）

文件任务以 `/api/v1.0/files/operations` 为根。GET 集合和 `/{id}` 返回当前归属的快照。POST 集合提交，POST `/{id}/cancel` 取消，POST `/{id}/decision` 回答待处理问题。五个入口要求登录活动，应用令牌须具备 files.manage。按用户、工作区、设备及普通用户或具体应用隔离。跨归属单项返回 404。变更在任务锁内复核控制权，云传输变更还要求 files.read 与 files.write。控制权转移后拒绝旧端写入，已接收任务的结果须通过原归属查询。参见[文件操作中心](../applications/RelaxKonOS.Explorer.Operations.md)。

路由常量见 `FileApiRoutes`。个人版按进程身份和用户目录规则执行，系统版按有效用户或明确授权的 Helper 身份执行。文件组写路由及提权授予核验当前工作区控制权。签发 files.write 或 files.manage 同样要求控制权，丢失控制权后旧令牌不能继续写入。详见 [`RelaxKonOS.Explorer.md`](../applications/RelaxKonOS.Explorer.md)。

| 方法     | 路径                          | 请求                                  | 响应                                 | 认证  |
| ------ | --------------------------- | ----------------------------------- | ---------------------------------- | --- |
| GET    | `/api/v1.0/files/drives`      | —                                   | `DriveDto[]`                       | JWT |
| GET    | `/api/v1.0/files/special`     | —                                   | `SpecialLocationDto[]`（仅返回存在的特殊目录） | JWT |
| GET    | `/api/v1.0/files/list`        | query: `path`（空=盘符根）                | `DirectoryDto`                     | JWT |
| GET    | `/api/v1.0/files/info`        | query: `path`                       | `FileSystemEntryDto`               | JWT |
| GET    | `/api/v1.0/files/download`    | query: `path`                       | 字节流                                | JWT |
| GET    | `/api/v1.0/files/thumbnail`   | query: `path`、`maxEdge`（16–1024，默认 256） | `image/jpeg` 或 `image/png` 字节流       | JWT |
| GET    | `/api/v1.0/files/content`     | query: `path`                       | 原始文件字节流                            | JWT |
| PUT    | `/api/v1.0/files/content`     | query: `path` + 请求体字节流              | `FileEntryDto`                     | JWT |
| PUT    | `/api/v1.0/files/conditional-content` | `ConditionalFileWriteRequest(Path, Content, ExpectedVersion)`；最多 12 MiB 原始字节，JSON 请求体上限 17 MiB | `ConditionalFileWriteResult(Version)`；版本冲突或排他新建碰撞返回 `409 text-file-changed` | JWT，Files Write |
| GET    | `/api/v1.0/files/properties`  | query: `path`                       | `FilePropertiesDto`                | JWT |
| PUT    | `/api/v1.0/files/permissions` | `UpdateUnixPermissionsRequest`      | `FilePropertiesDto`                | JWT |
| POST   | `/api/v1.0/files/directory`   | query: `path`                       | `FileSystemEntryDto`（201）          | JWT |
| DELETE | `/api/v1.0/files`             | query: `path`（目录递归）                 | 204                                | JWT |
| POST   | `/api/v1.0/files/rename`      | `RenameRequest`                     | `FileSystemEntryDto`               | JWT |
| POST   | `/api/v1.0/files/move`        | `MoveRequest`                       | `FileSystemEntryDto`               | JWT |
| POST   | `/api/v1.0/files/copy`        | `CopyRequest`                       | `FileSystemEntryDto`               | JWT |
| POST   | `/api/v1.0/files/upload`      | query: `path` + multipart/form-data | `FileEntryDto`                     | JWT |
| POST   | `/api/v1.0/files/uploads`     | `CreateUploadRequest` + 头 `Idempotency-Key` | `UploadSessionDto`（201）            | JWT |
| GET    | `/api/v1.0/files/uploads/{uploadId}` | —                             | `UploadSessionDto`                 | JWT |
| PATCH  | `/api/v1.0/files/uploads/{uploadId}` | 头 `Upload-Offset`、`Content-Length`；体为原始字节 | 204 + 头 `Upload-Offset`            | JWT |
| DELETE | `/api/v1.0/files/uploads/{uploadId}` | —                             | 204                                | JWT |
| POST   | `/api/v1.0/files/uploads/{uploadId}/commit` | `CommitUploadRequest`      | `FileEntryDto`（201）                | JWT |

分块上传的归属和幂等键按用户、工作区、设备及应用 ID 隔离。写入需要当前控制权，失去控制权返回 `403 file-control-required`。受保护的索引不可用时返回 `503 upload-index-unavailable`。两个错误均保留续传记录。详见[上传恢复](RelaxKonOS.FileUpload.Design.md)。

`files/upload` 是**小文件快路径**（服务端显式声明请求体上限 16 MiB，超限 `413` + `upload-too-large-for-single-shot`，
客户端只在声明长度 ≤ 4 MiB 时使用）；大文件走可续传的分块会话 `files/uploads*`，`Upload-Offset` 是"服务端到底收到多少"
的唯一权威（任何疑问都用 `GET` 询问，绝不用本地估计代替）。完整的偏移规则、问题码、幂等语义、暂存与提交方式、
提权如何固定在会话级，以及反向代理必须放宽的项，见
[`RelaxKonOS.FileUpload.Design.md`](./RelaxKonOS.FileUpload.Design.md)。

缩略图（`files/thumbnail`）不是原图的替代品，而是「原图还在路上时先给一张认得出的图」：渲染在
`ImageThumbnailRenderer`，响应体为 `image/jpeg`（含 alpha 通道时改用 `image/png`），`maxEdge` 越界返回
400 `invalid-size`。内容不是本服务能解码的图像时返回 415 `thumbnail-unsupported` —— 这是**正常答复而非错误**，
客户端应读作「没有缩略图」并照旧拉取原图。渲染顺序是先读文件头（声明像素数超过 64M 直接拒绝，防解压炸弹），
再只解第一帧（动画帧不会按帧数放大内存），并在缩放前应用 EXIF 方向。解码与编码由 SkiaSharp 承担，
本服务不自行实现任何图像编解码。

### Browser（浏览器）

路由常量见 `BrowserApiRoutes`。书签/历史按 JWT `sub` claim 取 userId 隔离；`BrowserSettings` 随 Workspace 持久化。详见 [`RelaxKonOS.Browser.md`](../applications/RelaxKonOS.Browser.md)。

| 方法     | 路径                               | 请求                             | 响应                     | 认证  |
| ------ | -------------------------------- | ------------------------------ | ---------------------- | --- |
| GET    | `/api/v1.0/browser/settings`       | —                              | `BrowserSettingsDto`   | JWT |
| PUT    | `/api/v1.0/browser/settings`       | `BrowserSettingsDto`           | `BrowserSettingsDto`   | JWT |
| POST   | `/api/v1.0/browser/bookmarks/backup` | — | `BrowserBackup` 的 data 为 Base64 密文包 | JWT |
| POST   | `/api/v1.0/browser/bookmarks/restore` | `BrowserBackup` | `BrowserRestoreResult` 的 added 和 preserved 分别为新增、保留数量 | JWT |
| GET    | `/api/v1.0/browser/bookmarks`      | 只允许单值 `offset`、`limit`，旧 `url` 参数返回 400 | `BookmarkDto[]` | BrowserRead |
| POST | `/api/v1.0/browser/bookmarks/lookup` | `BookmarkLookupRequest`，仅请求体传入 url，不接受查询串 | `BookmarkLookupResult`，未命中时 bookmark 显式为 null，禁止缓存 | BrowserRead |
| POST   | `/api/v1.0/browser/bookmarks`      | `CreateBookmarkRequest`        | `BookmarkDto`（201）     | JWT |
| DELETE | `/api/v1.0/browser/bookmarks/{id}` | —                              | 204                    | JWT |
| POST | `/api/v1.0/browser/bookmarks/removal/review` | — | `BookmarkRemovalReview`，含计划号、目标、总数、到期时间和受保护的证明 | BrowserManage |
| POST | `/api/v1.0/browser/bookmarks/removal/apply` | `BookmarkRemovalRequest`，提交原 review 及 confirmedDataId 为 browser.bookmarks | `BookmarkRemovalReceipt`，含计划号、目标和删除数量，内容或会话变化时返回 409 | BrowserManage |
| GET | `/api/v1.0/browser/bookmarks/removal/receipts/{planId}` | 原评审计划号 | `BookmarkRemovalReceipt`，同一账号与工作区可重新登录后查询。未提交或其他账号、工作区返回 404，观察端返回 403，禁止缓存 | BrowserManage |
| POST | `/api/v1.0/browser/history/uninstall/review` | — | `HistoryRemovalReview`，仅可用于卸载授权 | BrowserManage |
| POST | `/api/v1.0/browser/history/uninstall/authorize` | `HistoryRemovalRequest`，确认 browser.history | `HistoryUninstallAuthorization`，含计划号、hst- 前缀的授权码、数量和到期时间，冲突返回 409 | BrowserManage |
| POST | `/api/v1.0/browser/history/uninstall/revoke` | `RevokeUninstallRequest` | 原控制会话撤销成功返回 204，无待撤销授权返回 404 | BrowserManage |
| GET    | `/api/v1.0/browser/history` | query: `offset`（默认 0）、`limit`（默认 100，上限 500） | `HistoryEntryDto[]`    | JWT |
| POST   | `/api/v1.0/browser/history`        | `CreateHistoryEntryRequest`    | `HistoryEntryDto`（201） | JWT |
| DELETE | `/api/v1.0/browser/history/{id}`   | —                              | 204                    | JWT |
| POST | `/api/v1.0/browser/history/removal/review` | — | `HistoryRemovalReview`，含计划号、目标、总数、到期时间和受保护的证明 | BrowserManage |
| POST | `/api/v1.0/browser/history/removal/apply` | `HistoryRemovalRequest`，提交原 review 和 confirmedDataId 为 browser.history | `HistoryRemovalReceipt`，含计划号、目标和删除数量。记录内容、会话或确认目标不匹配返回 409 | BrowserManage |
| GET | `/api/v1.0/browser/history/removal/receipts/{planId}` | 原评审计划号 | 同账号同工作区控制端查询，未提交或跨作用域返回 404，观察端返回 403。三条清空路由均禁止缓存和传递来源 | BrowserManage |

浏览器集合查询统一采用 `BrowserQueryLimits`：`offset < 0` 归一为 0，`limit < 1` 归一为 1，`limit > 500` 归一为 500。书签按标题、ID 排序，历史按访问时间、ID 倒序；响应仍为单页 DTO 数组，少于请求页长表示已到末尾。`limit=0` 不再表示无限返回；旧契约直接替换。并发修改集合可能改变 offset，客户端本地写入后重新加载首屏，追加页按 ID 去重。

### 平台卸载授权撤销

停服前由原控制会话发送 POST，请求正文为 `RevokeUninstallRequest`，只有 `authorizationId` 一个字段。授权码只放在 JSON 正文中。评审、签发和撤销均不接受查询参数。评审与签发成功返回 200，撤销成功返回 204。成功响应要求 `Cache-Control: no-store` 和 `Referrer-Policy: no-referrer`。授权码格式或类型错误返回 400。重复撤销返回 404。

| 范围 | 撤销路径 | 适用安装 |
| --- | --- | --- |
| [本账号书签](../applications/RelaxKonOS.Browser.md#在平台卸载时删除本账号书签) | `/api/v1.0/browser/bookmarks/uninstall/revoke` | 系统版和个人版 |
| [代理档案、订阅](../applications/RelaxKonOS.ProxyManager.Design.md#平台卸载时删除指定代理记录) | `/api/v1.0/proxy/uninstall/revoke` | 系统版及 Windows 个人版 |
| [单份定义备份](../applications/RelaxKonOS.BackupRecovery.Contract.md#卸载时移除定义备份) | `/api/v1.0/backup-recovery/uninstall/revoke` | 系统版及 Windows 个人版 |

### Workspace Preferences（设置中心偏好）

路由常量见 `WorkspaceApiRoutes.Preferences`。复用 `FindAuthorizedWorkspace` 按 JWT `sub` 校验 Workspace 归属。详见 [`RelaxKonOS.Settings.md`](../desktop/RelaxKonOS.Settings.md)。

| 方法  | 路径                                    | 请求                        | 响应                             | 认证       |
| --- | ------------------------------------- | ------------------------- | ------------------------------ | -------- |
| GET | `/api/v1.0/workspaces/{id}/preferences` | —                         | `WorkspacePreferencesDto`      | JWT（按归属） |
| PUT | `/api/v1.0/workspaces/{id}/preferences` | `WorkspacePreferencesDto` | `WorkspacePreferencesDto`（归一化） | JWT（按归属） |

### SystemMonitor（任务管理器）

路由常量见 `SystemMonitorApiRoutes`。服务端 `ISystemMetricsProvider` 以宿主 OS 进程身份实时采集，**不持久化**。详见 [`RelaxKonOS.TaskManager.md`](../applications/RelaxKonOS.TaskManager.md)。

| 方法     | 路径                                              | 请求                                  | 响应                                           | 认证  |
| ------ | ----------------------------------------------- | ----------------------------------- | -------------------------------------------- | --- |
| GET    | `/api/v1.0/system/performance/info`               | —                                   | `PerformanceInfoDto`                         | JWT + 工作区读取 |
| GET    | `/api/v1.0/system/performance/snapshot`           | —                                   | `PerformanceRealtimeSnapshotDto` / 503（等待窗口内仍无有效样本） | JWT + 工作区读取 |
| GET    | `/api/v1.0/system/performance/history?seconds=60` | query: `seconds`（1–60）              | `PerformanceRealtimeSnapshotDto[]`           | JWT + 工作区读取 |
| GET    | `/api/v1.0/system/processes/query`                | page/pageSize/filter/sort/direction/elevated | `ProcessPageDto`                             | JWT + 工作区读取 |
| GET    | `/api/v1.0/system/processes/{id}/icon?startTime=...` | process instance start time, elevated | PNG/SVG icon or 404 when unavailable | JWT + 工作区读取 |
| DELETE | `/api/v1.0/system/processes/{id}`          | JSON: `TerminateProcessRequest`（必需 expectedStartTime、elevated，拒绝附加字段或查询参数）                  | `KillProcessResultDto`                       | JWT + 工作区控制权 |

管理员进程查询、管理员图标读取及管理员终止另需工作区控制权和 `ProcessManage` 对 `host/processes` 的提权授权。性能 Hub 在协商与逐次推送时核对工作区读取权限。

`GET /system/performance/snapshot` 是首进、重连与没有实时订阅的客户端的降级路径，因此**读取本身构成 demand**：当前无人需要采集时，服务端为该请求申请一段有界采样窗口（窗口需覆盖建立差分基线所需的两个采样周期），窗口内取到有效样本即返回，仍取不到才返回 `503` + `type: .../performance-not-ready`。客户端必须按问题码渲染该状态，不得当作连接失败。demand 一释放采样立即回到空闲，`订阅期间才采集`的成本规则不变。

### Docker（Docker 管理器）

路由常量见 `DockerApiRoutes`。服务端 `IDockerEngineService` 调用宿主 `docker` CLI，`IDockerComposeService` 处理 Compose 编排；需要 Docker 引擎或 Compose 已安装（提供安装计划与执行）。详见 [`RelaxKonOS.DockerManager.md`](../applications/RelaxKonOS.DockerManager.md)。

| 方法         | 路径                                           | 请求                                             | 响应                                  | 认证  |
| ---------- | -------------------------------------------- | ---------------------------------------------- | ----------------------------------- | --- |
| GET        | `/api/v1.0/docker/status`                      | —                                              | `DockerStatusDto`（引擎/Compose 状态与版本） | JWT |
| GET | `/api/v1.0/docker/proxy` | Docker 读取及管理权限 | DockerProxyStatusDto，含偏好 revision，禁止缓存 |
| POST | `/api/v1.0/docker/proxy/review` | DockerProxyChange，expectedRevision 取自状态。save 提交完整 settings，clear 显式传 null | DockerProxyReview，仅 operationId、revision、expiresAt、reviewId |
| POST | `/api/v1.0/docker/proxy/apply` | review 内加入原 change，外层 confirmed=true | DockerChangeReceipt，成功后重新读取状态 |
| GET | `/api/v1.0/docker/proxy/operations/{operationId}` | 原操作号 | DockerChangeReceipt，核实已确认变更，不重发命令 |
| POST | `/api/v1.0/docker/engine-changes/review` | DockerEngineChange，其中 action 为 start、stop 或 restart，仅 stop 要求 stopActivationSocket 为真 | DockerChangeReview<DockerEngineChange> | DockerManage |
| POST | `/api/v1.0/docker/engine-changes/apply` | 完整 review 与 confirmed=true | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/engine-changes/operations/{operationId}` | 原操作号 | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/inventory/catalog` | 无 | DockerResourceCatalog，四类集合必填，读取不全返回 503，授权改变返回 403 | DockerRead |
| POST | `/api/v1.0/docker/container-creations/review` | DockerContainerCreateRequest | DockerContainerCreationReview（不回显草稿） | DockerManage |
| POST | `/api/v1.0/docker/container-creations/apply` | `DockerChangeCommit<DockerContainerCreateRequest>`（原草稿和确认） | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/container-creations/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/containers/{id}` | 完整容器 ID | 容器详情 DTO | DockerManage |
| POST | `/api/v1.0/docker/container-changes/review` | DockerContainerChange | `DockerChangeReview<DockerContainerChange>` | DockerManage |
| POST | `/api/v1.0/docker/container-changes/apply` | `DockerChangeCommit<DockerContainerChange>` | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/container-changes/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/containers/{id}/logs` | 完整容器 ID、tail | 有限尾部 DTO | DockerManage |
| GET | `/api/v1.0/docker/containers/{id}/stats` | 完整容器 ID | DockerContainerStatsDto，身份必须一致 | DockerRead |
| POST | `/api/v1.0/docker/image-pulls/review` | DockerImageOperationRequest | `DockerChangeReview<DockerImageOperationRequest>` | DockerManage |
| POST | `/api/v1.0/docker/image-pulls/apply` | `DockerChangeCommit<DockerImageOperationRequest>` | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/image-pulls/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| POST | `/api/v1.0/docker/image-removals/review` | DockerImageRemoval | `DockerChangeReview<DockerImageRemoval>` | DockerManage |
| POST | `/api/v1.0/docker/image-removals/apply` | `DockerChangeCommit<DockerImageRemoval>` | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/image-removals/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/image-exports/{imageId}` | 完整镜像 ID | DockerImageImport | DockerManage |
| POST | `/api/v1.0/docker/image-builds/review` | DockerImageBuild | DockerImageBuildReview | DockerManage |
| POST | `/api/v1.0/docker/image-builds/apply` | `DockerChangeCommit<DockerImageBuild>` | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/image-builds/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| POST | `/api/v1.0/docker/image-imports/review` | DockerImageImport | DockerImageImportReview | DockerManage |
| POST | `/api/v1.0/docker/image-imports/apply` | `DockerChangeCommit<DockerImageImport>` | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/image-imports/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/networks/{id}` | 完整网络 ID | DockerNetworkDetailsDto | DockerManage |
| POST | `/api/v1.0/docker/network-creations/review` | DockerNetworkCreateRequest | `DockerChangeReview<DockerNetworkCreateRequest>` | DockerManage |
| POST | `/api/v1.0/docker/network-creations/apply` | `DockerChangeCommit<DockerNetworkCreateRequest>` | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/network-creations/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| POST | `/api/v1.0/docker/network-removals/review` | DockerNetworkRemoval | `DockerChangeReview<DockerNetworkRemoval>` | DockerManage |
| POST | `/api/v1.0/docker/network-removals/apply` | `DockerChangeCommit<DockerNetworkRemoval>` | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/network-removals/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/volumes/{name}` | 无 | 卷详情（含 `usedBy`） | DockerManage |
| POST | `/api/v1.0/docker/volume-changes/review` | DockerVolumeChange | `DockerChangeReview<DockerVolumeChange>` | DockerManage |
| POST | `/api/v1.0/docker/volume-changes/apply` | `DockerChangeCommit<DockerVolumeChange>` | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/volume-changes/operations/{operationId}` | 无 | DockerChangeReceipt | DockerManage |
| GET | `/api/v1.0/docker/resolutions/pending` | 无 | DockerResolutionTarget[] | DockerRead 与 DockerManage |
| POST | `/api/v1.0/docker/resolutions/review` | DockerResolutionTarget | `DockerChangeReview<DockerResolution>`，必填 effect 为 expected、unchanged 或 diverged，详见[原设备核实](../applications/RelaxKonOS.DockerManager.md) | DockerRead 与 DockerManage |
| POST | `/api/v1.0/docker/resolutions/apply` | `DockerChangeCommit<DockerResolution>` | DockerChangeReceipt，接受现状仍返回 success=false | DockerRead 与 DockerManage |
| POST       | `/api/v1.0/docker/compose/drafts/review`              | body: `DockerStackDefinitionDto`（名称 + Compose YAML） | `DockerStackPreviewDto`（服务/命名卷/网络 + 文档与原生目标共同绑定的 `definitionVersion`）。只读 | controller |
| GET        | `/api/v1.0/docker/stacks`                      | —                                              | Stack DTO\[]                        | JWT |
| POST       | `/api/v1.0/docker/compose/drafts/apply`               | body: `DockerStackDeployRequest`（定义 + 预览回报的 `definitionVersion`）+ `Idempotency-Key` | `202` + `DockerStackOperationDto`，缺版本 428 | controller |
| GET        | `/api/v1.0/docker/stacks/{name}/operations`    | query: limit（1–100，默认 20）                     | `DockerStackOperationDto[]`（最新在前）  | JWT |
| GET        | `/api/v1.0/docker/stacks/{name}/operations/active` | —                                           | 活动操作 DTO / `404`                   | JWT |
| GET        | `/api/v1.0/docker/stack-operations/{operationId}` | —                                            | `DockerStackOperationDto` / `404`     | JWT |
| GET        | `/api/v1.0/docker/stack-operations/{operationId}/diagnostics` | —                                 | `DockerStackOperationDiagnosticsDto`（已脱敏、限长、可标记截断） | JWT |
| POST       | `/api/v1.0/docker/stack-operations/{operationId}/cancel` | `Idempotency-Key`                    | `DockerStackOperationDto`             | JWT |
| GET        | `/api/v1.0/docker/stacks/{name}/services`      | —                                              | 服务 DTO\[]                           | JWT |
| GET        | `/api/v1.0/docker/stacks/{name}/definition`    | —                                              | Compose 原文                          | JWT |
| POST | `/api/v1.0/docker/compose/projects/{name}/{action}/review` | start/stop/restart/delete，无请求体 | `DockerStackActionReview`，禁止缓存 | JWT |
| POST | `/api/v1.0/docker/compose/projects/{name}/{action}/apply` | `DockerStackActionRequest` 和 `Idempotency-Key` | `202` + `DockerStackOperationDto` | JWT |

独立镜像构建提交 `contextDigest`（原始 tar 的 SHA-256 小写十六进制）和 `contentBase64`。评审仅返回操作号、摘要、目标引用、基础镜像、文件数、是否执行 RUN、修订、时限及评审凭证。确认时将原始请求绑定为 `review.change`。输出标签固定为 `rk-build:<contextDigest>`。发生中断时回查原号，缺少引擎确认可进入 `image_build` 人工核实，接受当前状态不认定原操作成功。[构建上下文限制](../applications/RelaxKonOS.DockerManager.md#独立镜像构建)适用于评审与提交。

独立卷评审请求的 `driver` 必填，创建和删除均按原值签发与核对。默认驱动为 `local`，插件别名须由宿主在 `Docker:StandaloneVolumeDrivers` 中显式允许。别名最长 128 个 ASCII 字符，可带一个冒号分隔的标签，两段均以字母或数字开头，其余仅允许字母、数字、点、下划线和连字符。`local` 保留，不接受其他大小写和标签变体。插件卷须同时通过引擎的驱动、卷列表及详情检查。创建返回 201 后按名称回读，校验本次实例标签、驱动和作用域，再用创建时间、挂载点、标签等稳定字段核对结果。卷列表有警告或详情不一致时不能认定操作成功。未知结果按原操作号回查，禁止重发写请求。

Compose 编排的**每个变更都是持久操作，不是同步结果**（`compose/drafts/apply`、`compose/projects/{name}/{action}/apply`、`stack-operations/{id}/cancel` 均返回 `202` 与操作记录）：

- 操作由 `DockerStackOperationCoordinator` 在 HTTP 请求之外执行，记录落在宿主 `stack-operations.json`（`DockerCompose:DataDirectory`，与 Compose 源同目录，原子写）。手机断开、App 被回收或服务端重启后，结果仍可从 `stack-operations/{id}` 或项目历史读到。
- 变更请求必须携带 `Idempotency-Key`（可见 ASCII、≤128 字符）；缺失或畸形返回 `docker.stack_idempotency_required`。同一键配同一请求指纹回放原操作；同一键配**不同**请求返回 `docker.stack_idempotency_conflict`，不会静默合并。
- 同一项目同时只允许一个活动操作（`docker.stack_operation_conflict`）；不同项目互相独立，另有 `DockerCompose:MaximumConcurrentOperations`（默认 2）的全局上限。
- 项目操作提交 `expectedRevision`、`reviewId` 和 `confirmed: true`。缺评审信息返回 428，未确认返回 400。评审限当前登录、项目、动作与原生修订，五分钟有效，过期或失配返回 409。相同操作者、幂等键、动作、项目和修订可查询已受理操作，不重复执行。执行前发现漂移会写入失败回执。
- 部署必须回传 `compose/drafts/review` 给出的 `definitionVersion`，同时核对名称、YAML 和原生资源修订。
- `compose/drafts/review` 与 `compose/drafts/apply` 共用同一份准入检查，都在调用引擎之前以 `400` 拒绝：不接受的 Compose 条目（`build`、特权与设备权限、外部资源、bind mount、Docker socket）返回 `docker.compose_feature_unsupported`，**变量引用**返回 `docker.compose_variable_unresolved`。后者是必须的，因为 `docker compose config` 会把未设置的变量静默替换为空串并 exit 0，而本服务不提供变量输入面——放行等于让操作者批准一份、执行另一份。`$$` 是 Compose 的字面美元转义、注释不参与插值，两者都不算引用。
- 结果是**观察到的服务状态**，不是命令退出码：命令成功但有服务未达目标状态为 `partialFailed`，命令失败但有容器残留同样为 `partialFailed`，二者都不声称原子回滚。`recoveryProblemCode` 只在需要操作者决策**且**能补充 `problemCode` 未表达的信息时才出现（因此不会与 `problemCode` 取同一个值）。
- 服务端重启时不重放活动操作：核对项目实际服务后置为 `interrupted`（`docker.stack_interrupted`），失联不上报为成功。

### Firewall（UFW 与 Windows Defender Firewall）

`FirewallApiRoutes` 以 `/api/v1.0/firewall` 为根路径。模块启用且宿主允许访问时，登录后的观察者和控制端可读取。控制端提交时还要核实操作权限和原评审。详见[防火墙协议与验收边界](../applications/RelaxKonOS.Firewall.md)。

| 方法 | 相对路径 | 契约 |
| --- | --- | --- |
| GET | `/rules` | FirewallRuleSet，含覆盖范围、资源引用、集合修订和创建决策 |
| GET | `/policy` | FirewallPolicyObservation，含配置列表、独立修订和评审资格 |
| POST | `/rules/preview`、`/policy/preview` | FirewallRuleChange 或 FirewallPolicyIntent，返回影响、阻断项及可用时的短期评审凭据 |
| POST | `/rules/apply`、`/policy/apply` | 提交 operationId、原始 change、reviewId。授权按能力和本次操作摘要绑定 |
| GET | `/operations/{operationId}`、`/policy/operations/{operationId}` | 按原归属查询规则或策略回执，禁止在回执未知时自动重发 |

没有直接启停、修改默认值、按行号写入或直接创建规则的端点。宿主缺少独立控制台、条件执行和路径验证证据时阻断变更。

### Git（Git 客户端）

路由常量见 `GitApiRoutes`。服务端调用宿主 `git` CLI（`IHostGitCli`），工作树直接读取原生 Git，工作树引用绑定当前登录，收藏单独存储。详见 [`RelaxKonOS.GitClient.md`](../applications/RelaxKonOS.GitClient.md)。

关联工作树创建和移除在请求正文传 expectedRevision，创建取 workspaceRevision，移除取所选条目的 removalRevision。移除时拒绝目录或 HEAD 已变化的目标，拒绝未跟踪和忽略文件。

分支创建、删除、改名、跟踪设置、检出、合并、还原提交、重置、创建标签、变基、拣选、暂存栈操作和应用补丁统一要求查询参数 expectedRevision。其值取自确认前的 GitStatusDto.workspaceRevision。SDK 在取消令牌前传入该版本。服务端取得共同仓库与工作树锁后重新读取状态，缺版本返回 428，格式错误返回 400，版本变化返回 409 并要求重新评审。补丁文件位于工作树外时，其内容不在该摘要内。

下表 Git 接口均需有效工作区读取权与文件读取范围。工作树写入和收藏增删还需要当前工作区控制权和文件写入权限，克隆、初始化与链接工作树增删检查文件管理权限。凭据账号全部要求控制权与文件写入权限。发现、解析、导出补丁三个 POST 只读。切换控制端时，原端仍可在授权范围内观察，禁止复用另一登录的工作树引用。已下线引擎安装路由。

`GitWorkspaceContracts.cs` 增加轻量标签、提交引用操作、stash SHA、工作树、文本补丁及克隆的显式 DTO；路由包括 tags、rebase/cherry-pick、stashes、linked-worktrees、patch/patch/apply 和 clone。克隆返回 `GitCloneResult`（操作结果及成功后的目标路径，另行解析工作树），不返回失败时的伪仓库；HTTPS 凭据使用现有 askpass 边界。完整请求语义、上限与验证范围由 [GitClient 当前实现](../applications/RelaxKonOS.GitClient.md#标题栏菜单与工作区扩展2026-10-24) 维护。


| 方法             | 路径                                                         | 请求                                                   | 响应                        | 认证  |
| -------------- | ---------------------------------------------------------- | ---------------------------------------------------- | ------------------------- | --- |
| GET            | `/api/v1.0/git/engine/status`                                | —                                                    | 引擎状态 DTO（版本/是否安装）         | JWT |
| GET | `/api/v1.0/git/credential-accounts` | — | GitCredentialAccountDto[] | JWT + 控制权 |
| PUT | `/api/v1.0/git/credential-accounts` | GitCredentialAccountRequest | GitCredentialAccountDto | JWT + 控制权 |
| DELETE | `/api/v1.0/git/credential-accounts/{accountId}` | — | 204 或 404 | JWT + 控制权 |
| GET | `/api/v1.0/git/favorites` | — | GitFavoriteDto[] | JWT |
| POST | `/api/v1.0/git/favorites` | AddGitFavoriteRequest | GitFavoriteDto | JWT + 控制权 |
| DELETE | `/api/v1.0/git/favorites/{favoriteId}` | revision | 204 | JWT + 控制权 |
| POST | `/api/v1.0/git/worktrees/discover` | GitDiscoverRequest | GitDiscoveryPage，需读取和列举权限，游标失效返回 409 | JWT |
| POST | `/api/v1.0/git/worktrees/resolve` | GitResolveWorktreeRequest | GitResolveResult，路径仅放在请求体中 | JWT |
| GET | `/api/v1.0/git/worktrees/{worktreeRef}` | 当前会话引用 | GitWorktreeSnapshot，重新核验授权及目录身份 | JWT |
| POST           | `/api/v1.0/git/init`                                         | GitInitRequest(path, expectedDirectoryRevision) | GitOperationResult（200），缺修订 428，冲突 409               | JWT |
| GET            | `/api/v1.0/git/worktrees/{worktreeRef}/status`                     | —                                                    | 工作区状态 DTO（含 statusRevision、workspaceRevision、变更、暂存与冲突列表）     | JWT |
| GET            | `/api/v1.0/git/worktrees/{worktreeRef}/branches`                   | query: remotes?                                      | 分支 DTO\[]                 | JWT |
| GET/DELETE     | `/api/v1.0/git/worktrees/{worktreeRef}/branches/{name}`            | —                                                    | 分支详情 / 204                | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/branches/{name}/rename`     | body: newName                                        | 分支 DTO                    | JWT |
| PUT            | `/api/v1.0/git/worktrees/{worktreeRef}/branches/{name}/tracking`   | body: remote + remoteBranch                          | 跟踪设置结果                    | JWT |
| GET            | `/api/v1.0/git/worktrees/{worktreeRef}/branches/{name}/comparison` | query: base                                          | A/B 差异 DTO                | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/checkout`                   | body: ref（branch/tag/commit）+ b?（新建）                 | 检出结果 DTO                  | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/stage` | expected, paths | GitOperationResult，缺前提 428，非法 400，变化 409 | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/unstage`                    | GitUnstageRequest(paths, expectedStatusRevision) | 缺版本 428，非法 400，状态已变 409，成功返回取消暂存结果                    | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/commit` | expected, message, paths, amend | GitOperationResult，缺前提 428，非法 400，变化 409 | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/fetch`                      | GitFetchRequest，含 expectedConfigVersion | 抓取结果，缺失 428，非法 400，变化 409                      | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/pull`                       | GitPullRequest，含 expectedRevision | 合并/变基结果，缺失 428，非法 400，变化 409               | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/push`                       | GitPushRequest，含 expectedRevision | 缺版本 428，非法 400，预览变化 409           | JWT |
| GET            | `/api/v1.0/git/worktrees/{worktreeRef}/push/preview`               | query: localBranch/remote/remoteBranch/limit         | GitPushPreviewDto（含 revision，未出生分支为空）      | JWT |
| GET            | `/api/v1.0/git/worktrees/{worktreeRef}/log`                        | query: limit/skip/branch/author                      | 提交摘要 DTO\[]（分页）           | JWT |
| GET            | `/api/v1.0/git/worktrees/{worktreeRef}/commits/{sha}`              | —                                                    | 完整提交 DTO（含父提交、作者、消息、变更统计） | JWT |
| GET            | `/api/v1.0/git/worktrees/{worktreeRef}/diff`                       | query: from/to/path/cached?                          | 统一差异 DTO\[]               | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/merge`                      | body: source（分支/提交）+ noCommit? + strategy?           | 合并结果 DTO（可能返回冲突列表）        | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/revert`                     | body: sha                                            | 还原结果 DTO                  | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/reset`                      | 必填 sha、mode（soft/mixed）、expectedHead（完整提交号）、expectedBranch（分离时为空字符串），并携带 expectedRevision   | 重置结果                      | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/restore` | expected, paths, source? | GitOperationResult，缺前提 428，非法 400，变化 409 | JWT |
| POST           | `/api/v1.0/git/worktrees/{worktreeRef}/resolve`                    | body: ResolveRequest（冲突路径 + 策略 theirs/ours/内容）       | 冲突解决结果                    | JWT |
| GET | `/api/v1.0/git/worktrees/{worktreeRef}/remotes` | — | GitRemoteSnapshot(configVersion, items) | JWT |
| POST | `/api/v1.0/git/worktrees/{worktreeRef}/remotes` | 查询 expectedConfigVersion，正文 GitRemoteRequest | GitOperationResult，缺失 428，非法 400，版本变化 409 | JWT |
| PUT/DELETE | `/api/v1.0/git/worktrees/{worktreeRef}/remotes/{name}` | 查询 expectedConfigVersion，PUT 正文 GitRemoteRequest | GitOperationResult，缺失 428，非法 400，版本变化 409 | JWT |

### Proxy（Mihomo 配置档案）

以下路由需要控制端的 `ProxyManage` 授权。响应禁止缓存。档案是主机共享记录。

| 方法 | 路径 | 请求与响应 |
| --- | --- | --- |
| POST | `/api/v1.0/proxy/profiles/{profileId}/removal/review` | 返回 `ProfileRemovalReview`，包含计划号、档案 ID、名称、修订、到期时间和证明 |
| POST | `/api/v1.0/proxy/profiles/{profileId}/removal/apply` | `ProfileRemovalRequest` 传回完整 review 和 confirmedProfileId，返回 `ProfileRemovalReceipt` |
| GET | `/api/v1.0/proxy/profiles/removal/receipts/{planId}` | 按计划号返回 planId、profileId、revision、removedAt。不存在返回 404 |

评审两分钟内有效，绑定主体、工作区、设备、会话和完整档案行。Server 重启后须重新评审。活动、被引用、存在未决操作或发布、确认错误、记录改变及重放返回 409。初始审计失败返回 503 和 `proxy.profile_audit_unavailable`。提交后审计不完整返回 503 和 `proxy.profile_removal_audit_incomplete`。响应不确定时仅查回执。回执与删除同事务提交，重新登录后当前控制端可查。档案 ID 由创建端点分配，PUT 只能修改当前修订。单步 DELETE 已移除。

### Tunnels（FRP 隧道管理）

路由和类型以 `Shared/RelaxKonOS.Protocol/Tunnels/TunnelApiRoutes.cs` 与 `TunnelContracts.cs` 为准。所有路由要求登录及宿主 Tunnels feature；`TunnelsRead` 允许 Controller/Observer，`TunnelsManage` 仅允许 Controller，profile/definition 按 JWT 主体隔离。当前执行边界见 [FRP 实现](../applications/RelaxKonOS.FRP_Integration.Implementation.md)。

**Profiles 与隧道定义**

| 方法 | 路径 | 请求 / 响应 | 策略 |
| --- | --- | --- | --- |
| GET | `/api/v1.0/tunnels/profiles` | `TunnelServerProfileDto[]`，所有会话仅有 `tokenConfigured`，不解密 Token | TunnelsRead |
| GET | `/api/v1.0/tunnels/profiles/{profileId}` | `TunnelServerProfileDto`，可返回所存 Token | TunnelsManage |
| POST / PUT | `/api/v1.0/tunnels/profiles` / `/api/v1.0/tunnels/profiles/{profileId}` | `UpsertTunnelServerProfileRequest` → profile；创建 201，更新 200，`expectedRevision` 冲突 409 | TunnelsManage |
| PUT | `/api/v1.0/tunnels/profiles/{profileId}/secret` | JSON `SetTunnelProfileTokenRequest` 要求 `token` 和当前档案 `expectedRevision`，成功返回 204 并将档案修订加一，无响应正文。缺字段或多余字段 400，修订冲突 409（`tunnel.revision_conflict`）。响应丢失时重新读取后再决策 | TunnelsManage |
| POST | `/api/v1.0/tunnels/profiles/{profileId}/apply`、`/stop` | 无正文 → `TunnelOperationResultDto { succeeded, state, problemCode }` | TunnelsManage |
| GET | `/api/v1.0/tunnels/profiles/{profileId}/logs` | `TunnelLogEntryDto[]`，最多 200 行脱敏日志，无 tail 参数 | TunnelsRead |
| POST | `/api/v1.0/tunnels/instance-access/grant` | Linux 与 Windows 系统版管理员按服务、请求 ID、权利和截止时间授权给当前身份，返回授权代次 | TunnelsManage + FrpcInstanceAccess |
| POST | `/api/v1.0/tunnels/instance-access/revoke` | 按服务和授权代次撤销，仅撤销访问和绑定 | TunnelsManage + FrpcInstanceAccess |
| GET | `/api/v1.0/tunnels/instances`、`/api/v1.0/tunnels/instances/{instanceRef}/proxies` | 本次登录可见的实例及脱敏代理列表 | TunnelsRead |
| POST | `/api/v1.0/tunnels/bindings`、`/api/v1.0/tunnels/bindings/remove` | 绑定原生修订和当前用户草稿，或按绑定编号解绑 | TunnelsManage |
| GET | `/api/v1.0/tunnels` | `TunnelDefinitionDto[]`，provider 增补当前运行/应用状态 | TunnelsRead |
| GET | `/api/v1.0/tunnels/{tunnelId}` | 单项期望状态 `TunnelDefinitionDto` | TunnelsRead |
| POST / PUT | `/api/v1.0/tunnels` / `/api/v1.0/tunnels/{tunnelId}` | `UpsertTunnelDefinitionRequest` → definition；创建 201，更新 200，revision 冲突 409 | TunnelsManage |
| POST | `/api/v1.0/tunnels/uninstall/review` | 系统版及 Windows 个人版，提交 `ReviewTunnelRemovalRequest`。评审限定本次卸载用途，立即删除与卸载的证明不能混用 | TunnelsManage |
| POST | `/api/v1.0/tunnels/uninstall/authorize` | 系统版及 Windows 个人版，提交原始 `review` 和 `confirmedDataId`，返回 `TunnelUninstallAuthorization`。记录、会话、停止证据或签发状态不符返回 409 | TunnelsManage |
| POST | `/api/v1.0/tunnels/uninstall/revoke` | 当前控制会话在停服前以 JSON 正文 `{"authorizationId":"…"}` 撤销，禁止查询参数，格式错误返回 400，成功返回 204。目标不存在、已撤销或属于其他会话返回 404 | TunnelsManage |
| POST | `/api/v1.0/tunnels/removals/review` | 用 `dataId`、`recordId`、`profileId` 和 `revision` 评审一条记录。要求已停止、未绑定且无待处理发布。返回 `TunnelRemovalReview`，有效期两分钟 | TunnelsManage |
| POST | `/api/v1.0/tunnels/removals/apply` | 原样提交 `review` 和与目标类别完全相同的 `confirmedDataId`。重查控制权、内容和进程状态，成功返回 `TunnelRemovalReceipt`，过期、冲突、重放或无法证明已停止返回 409 | TunnelsManage |
| GET | `/api/v1.0/tunnels/removals/{operationId}` | 同主体与工作区查询已提交的收据，包含操作 ID、数据类别、记录 ID 和修订号。无对应收据返回 404 | TunnelsManage |

删除定义用 `dataId=tunnels.definitions`，`recordId` 指向定义。删除空档案用 `dataId=tunnels.profiles`，`recordId` 和 `profileId` 均指向同一档案。后者包含档案所存令牌，凭据轮换使已有评审失效。两者均不停止进程。

删除不接受额外字段或查询参数。评审凭据与当前主机、主体、工作区、设备、应用和会话绑定，Core 重启后须重新评审。执行时只删除已确认的目标，同时提交审计与收据。响应丢失后按操作 ID 回查，禁止自动重发删除。

服务归属由宿主选择。Windows 系统版仅接受组件服务的 `read` 和 `bind`，拒绝 `publish`。Linux 系统版接受 systemd 服务的三种权限。两端个人版均不发放独立服务授权。

管理员先向 `privileged/elevation` 提交能力 `FrpcInstanceAccess` 和精确目标。授权请求字段为 `serviceId`、`requestId`、`access`、`expires`、`confirmed: true`，目标为 `frpc/grant/{serviceId:N}/{requestId:N}/{access}/{expires}`。ID 使用小写无连字符格式，截止时间为 Unix 秒，最长 24 小时。`read` 允许观察，`bind` 增加绑定和解绑，`publish` 再增加受审发布，要求 Helper 已配置该服务的切换规则和受保护密钥。撤权请求含 `serviceId`、`generation`、`confirmed: true`，目标为 `frpc/revoke/{serviceId:N}/{generation:N}`。两者返回 `generation` 与 `revoked`。同一有效授权重试返回原代次，撤销后同一请求不能再发放。只对当前宿主、用户、工作区和设备有效，拒绝应用凭证。授权不检查或启动服务，实际读取时才由 Helper 核实服务身份。

独立实例使用 `POST /api/v1.0/tunnels/publications/preview`，携带 `instanceRef`、`revision`、`bindingId`、`profileRevision`。评审绑定本次会话、配置指纹、受保护令牌版本和目标代次，两分钟有效。向同组 `apply` 提交完整 `review` 和 `confirmed: true`，用 `GET /api/v1.0/tunnels/publications/{operationId}` 回查。仅 `verified` 表示切换后验证通过，`compensated` 表示恢复并验证原配置，`reconcile` 表示需核对。实例重启后需重新枚举并使用新引用。应用断开后不要重复发起发布。

Profile Token 通过单项配置 GET 返回，编辑器直接回填显示，没有 Token DELETE、multipart 秘密或配置下载接口。旧配置档的应用、停止与配置变更是同步 API，没有领域 operation ID、PID 响应、`Idempotency-Key` 或取消接口。Windows 受管 profile 生命周期另需 `FrpLifecycle + profileId` 授权。客户端未知结果需读取当前事实，不能把请求重发或当前资源存在当作原动作已成功。

Provider 以应用时 profile revision、隧道 ID/revision 集合和受保护 Token 的内存指纹区分运行配置与当前期望状态：运行中发生修改投影 `savedNotApplied`；缺少应用身份为 `unknown`；禁用项不显示连接。指纹不进入 DTO，重启后没有凭据证明便不推断当前配置已应用。`connected` 只证明 frpc 的服务器登录，不证明每个 proxy 注册或公网访问。

**Runtime**

| 方法 | 路径 | 请求 / 响应 | 策略 |
| --- | --- | --- | --- |
| GET | `/api/v1.0/tunnels/runtime` | `TunnelRuntimeDto`（当前/上一版本、路径、完整性与状态） | TunnelsRead |
| GET | `/api/v1.0/tunnels/runtime/download?version={version}` | 固定版本 → `TunnelRuntimeDownloadDto`；未受信版本 404 | TunnelsRead |
| POST | `/api/v1.0/tunnels/runtime/external/detect` | `DetectExternalTunnelRuntimeRequest { executablePath }` → `TunnelRuntimeDto`；只探测指定绝对文件 | TunnelsManage |

运行时安装统一走 `POST /api/v1.0/installations/Frp/{Install|Upgrade|Repair|Uninstall}`，请求 `FrpInstallationRequest`，沿用公共安装的确认、稳定键、提权、操作 ID、活动查询与取消语义；回滚为 Repair + rollback。

Install 的包来源通过 `/installations/Frp/file-reference` 或 `/package` 产生限时 FileReferenceId，其余动作不借用包引用。安装/升级/非回滚修复要求受信固定版本；没有 latest、旧 runtime/managed 路由或客户端任意 URL 安装。

**Managed Frps（宿主级）**

| 方法 | 路径 | 请求 / 响应 | 策略 |
| --- | --- | --- | --- |
| GET | `/api/v1.0/tunnels/frps` | `ManagedFrpsConfigurationDto`，仅显示凭据配置标志，不解密 Token 或 Dashboard 密码 | TunnelsRead |
| GET | `/api/v1.0/tunnels/frps/editor` | 编辑 DTO，含当前 Token 和 Dashboard 密码；成功读取有审计 | TunnelsManage |
| PUT | `/api/v1.0/tunnels/frps` | `UpdateManagedFrpsConfigurationRequest` → 含保存凭据的 DTO；要求 confirmed 与必需 expectedRevision（首次 0，冲突 409） | TunnelsManage |
| POST | `/api/v1.0/tunnels/frps/start`、`/stop` | 同步 `TunnelOperationResultDto`，无 PID/operation ID | TunnelsManage |
| GET | `/api/v1.0/tunnels/frps/logs` | 有界脱敏 `TunnelLogEntryDto[]` | TunnelsRead |
| GET | `/api/v1.0/tunnels/frps/audit` | 有界配置/生命周期/秘密读取 `TunnelAuditEntryDto[]`，不接收 limit/skip | TunnelsRead |

frps DTO 必需 `revision/appliedRevision`：首次未配置 revision=0；保存版本为正数，应用版本仅在活跃进程已核实时返回。保存推进 revision，不重启或重新应用运行配置；活跃进程应用版本不同的 Start 返回 `tunnel.frps_restart_required`。

成功 Stop 返回 disconnected，不能返回 connected。Linux 重新打开配置但缺少原进程归属时返回 Unknown，并拒绝宣称停止未知进程；不按名称杀进程。配置记录直接采用必需 revision 的当前格式，不解析旧格式。PUT 返回保存的 Token/dashboard 密码，空白替换保留已存值。

Windows frps 生命周期另需 `FrpLifecycle + frps` 授权。Profile 与 frps 配置读取均返回保存凭据，客户端直接显示；frps 编辑读取保留独立的审计。日志与审计不返回 TOML、受保护密钥载荷或 dashboard 密码。

### 受管 Nginx 保留目录

Linux 的本地 Helper 操作 `NginxPackageUninstall` 必须显式传递布尔字段 `nginxManagedStorage`。除操作号、版本及关联信息外不接受其他参数。只有固定的默认受管安装传递 `true`，系统集成与自定义路径传递 `false`。该顶层字段不能用于其他操作。组件中心的 `ComponentPackageChange` 在 Nginx 移除时使用嵌套的 `packageChange.NginxManagedStorage`，也必须显式给出布尔值，值随原包身份写入操作回执。其他组件与更新操作该字段必须为空。Helper 在默认根存在可信创建凭据时独立核对程序和文件树，不接收调用者传入的路径或文件清单。成功移除包本身不授予站点处置权。核验记录包含按目录遍历顺序排列的逐项 SHA-256 指纹，用于中断后核对剩余条目，不包含文件名或正文。

Windows 专属 Helper 的本地认证管道提供只读 `InspectPersonalNginxRetention`。请求仅含保留记录及绑定用户、工作区与数据库的摘要。Helper 对照本机所有者 SID、固定安装根、保护记录及原始或恢复中的文件树独立核验，只返回是否相符。系统版和到期服务管道拒绝该操作。此请求没有传入路径、写文件或删除目录的权限。

Linux 系统版的默认受管目录及 Windows 两种模式下要求 `WebServersManage` 和当前工作区控制权。下列路径以 `/api/v1.0/webservers/nginx/retained` 为前缀，响应禁止缓存。服务端只接受目录编号，不接收磁盘路径。

| 方法和相对路径 | 行为 |
| --- | --- |
| `GET` 根路径 | 读取 Helper 留下的目录编号、修订、文件数、子目录数和字节数。未创建存储目录时返回空数组，路径冲突或核验不全返回 409 |
| `POST /{id}/uninstall/review` | 生成五分钟内有效的评审，绑定目标摘要和数量、计划号、账号、设备、工作区与会话 |
| `POST /{id}/uninstall/authorize` | 原样提交 `review` 和 `confirmed=true`，签发 `ngx-` 开头的单目录授权。未确认或篡改评审返回 400，状态变化或重复提交返回 409 |
| `POST /uninstall/revoke` | 提交 `authorizationId`，成功 204，未找到可撤销的授权 404 |
| `GET /uninstall/receipts/{plan}` | 原账号在原工作区读取计划号、目录编号和已移除修订。没有匹配回执返回 404 |

清单和评审目标的 `recovery` 在正常情况下为空。中断后，`originalPlanId` 标识唯一的业务回执，`digest` 绑定受保护记录的身份和内容，`receiptCommitted` 表示该账号和工作区的原回执是否已经提交。数量与修订对应移除前的原清单。恢复须重新评审并签发新计划的授权，不得重放中断前的授权。已提交时只核对目录缺失并清理恢复记录，不再写第二份业务回执。

同目录新授权替换旧授权。停服时重验会话与授权，卸载器仍须核实磁盘内容。签发授权本身不删除数据。[处置限制及失败核对](../applications/RelaxKonOS.WebServerManager.Design.md#独立处置-windows-保留目录)。

### 入站代理凭据管理

固定版本和受管归档的入站发布通过 `POST /api/v1.0/proxy-server/recovery` 对账。Helper 的 `ProxyServerPublicationReceipt` 按原操作号、候选摘要及上次发布摘要匹配。固定版本首次发布或保留文件重装后没有上次发布，`PreviousHash` 可为空，即使目录中已有配置文件。受管归档仍要求已有配置身份。仅凭配置文件存在不能确认发布。固定版本补偿后需重新校验授权并显式启动服务。

固定版本 `POST /api/v1.0/proxy-server/runtime/uninstall` 的 `keepData` 仅控制运行时文件。即使为 `false`，入站业务数据、配置修订和幂等回执仍保留。卸载确认后释放当前和回滚发布引用。组件中心的受管归档按其冻结计划执行。

空账本处置要求系统版、`ProxyManage` 和当前工作区控制权。以下接口不接受查询参数，使用 `no-store`，不向代理队列写入新的操作回执。

| 方法 | 路径 | 请求 | 结果 |
|---|---|---|---|
| POST | `/api/v1.0/proxy-server/ledger/retirement/review` | 无 | 200，`InboundRetirementReview` 包含计划 ID、当前配置修订、保留的幂等回执数、文件代次、截止时间和校验值 |
| POST | `/api/v1.0/proxy-server/ledger/retirement/confirm` | `ConfirmInboundRetirement`，完整评审与 `confirmed=true` | 200，`InboundRetirementReceipt` 返回计划 ID、新配置修订和保留回执数 |
| POST | `/api/v1.0/proxy-server/ledger/retirement/uninstall/review` | 无 | 200，卸载专用 `InboundRetirementReview` |
| POST | `/api/v1.0/proxy-server/ledger/retirement/uninstall/authorize` | `ConfirmInboundRetirement`，卸载评审与 `confirmed=true` | 200，`InboundRetirementAuthorization` 含计划号、一次性授权和到期时间 |
| POST | `/api/v1.0/proxy-server/ledger/retirement/uninstall/revoke` | `RevokeInboundRetirement`，仅传 `authorizationId` | 204，撤销当前会话的待交接授权 |
| GET | `/api/v1.0/proxy-server/ledger/retirement/receipts/{planId}` | 无 | 200，仅原账号及工作区可查当前处置回执。重新启用入站账本后返回 404 |

评审有效期五分钟，绑定账号、设备、会话和工作区。确认缺失、内容变更、重启后旧评审或已过期返回 400。没有账本、业务数据尚存、文件代次改变、已处置或无法确认状态返回 409。确认成功将配置修订加一。响应丢失时用原计划 ID 查回执。重装保留原操作和订阅签发的幂等记录。在线确认不会删除剩余业务对象，也不签发卸载授权码。卸载评审与在线评审不能混用。仅保留数据的系统版卸载接受 `inr-` 授权，第 6 阶段完成后复用原计划的处置回执。见[空账本处置边界](../applications/RelaxKonOS.ProxyServer.Design.md#空入站账本的处置)。

`DELETE /api/v1.0/proxy-server/principals/{id}` 需要 `ProxyManage`、幂等键和 `DeleteProxyServerRecord`。与删除单条凭据相同，必须提交 `confirmed=true` 和当前记录的 `removalRevision` 作为 `expectedRevision`（64 位大写十六进制）。缺失或无效请求返回 400。202 表示已入队，执行时复核 ID、名称和关联账户，拒绝重复 ID 和任何仍有凭据的代理用户。

`ProxyServerSubscription` 必须包含 `removalRevision`。快照和订阅列表中可删除的已撤销订阅返回 64 位大写十六进制修订，其余情况（包括签发响应）返回空字符串。修订不包含可重用的链接或令牌摘要。

`DELETE /api/v1.0/proxy-server/subscriptions/{id}` 撤销访问并保留记录。`POST /api/v1.0/proxy-server/subscriptions/{id}/removal/apply` 只删除已撤销的单条记录。两者均要求 `ProxyManage` 和幂等键。删除还要求无查询参数，正文严格为 `DeleteProxyServerRecord`，包含 `confirmed=true` 和当前的 `expectedRevision`。无效确认返回 400。202 返回操作号，须查询最终结果。执行时记录不再符合条件返回操作失败 `proxy_server.subscription_changed`，已不存在为 `proxy_server.subscription_not_found`。原签发回执仍然约束同键请求。

以下相对路由以 `/api/v1.0/proxy-server/credentials` 为根，要求 `ProxyManage`。卸载交接只开放给系统版控制端。授权、撤销和回执均不经运行时操作队列。

| 方法 | 路径 | 请求 | 结果 |
|---|---|---|---|
| DELETE | `/{id}` | `DeleteProxyServerRecord` 与幂等键 | 202，按复核修订删除并撤销其订阅 |
| POST | `/{id}/uninstall/review` | 无 | `InboundCredentialReview`，确认对象、修订及期限，绑定登录会话 |
| POST | `/{id}/uninstall/authorize` | `AuthorizeInboundCredential`，完整评审和 `confirmed=true` | `InboundCredentialAuthorization`，最长五分钟 |
| POST | `/uninstall/revoke` | `RevokeInboundCredential`，仅含 `authorizationId` | 204，限原会话停服前 |
| GET | `/uninstall/receipts/{planId}` | 无 | `InboundCredentialReceipt`，原账号和工作区的计划 ID 及凭据 ID |

以 `/api/v1.0/proxy-server/principals` 为根的四个卸载接口使用上表相同的方法、相对路径和权限。评审返回 `InboundPrincipalReview`，含 `principalId`、`displayName`、`relaxKonOSUserId`、`removalRevision`、`planId`、`expiresUnixSeconds`、`proof`。授权提交 `AuthorizeInboundPrincipal`，返回 `InboundPrincipalAuthorization`，撤销提交 `RevokeInboundPrincipal`。回执 `InboundPrincipalReceipt` 仅含 `planId` 和 `principalId`。只能选择唯一且无凭据的代理用户。每份入站账本只接受最近一次授权。授权和回执按类型隔离。凭据与代理用户回执由当前版本的共用表保存，未导入较早开发版的单独凭据回执。旧开发版回执应按原验收记录核对。

以 `/api/v1.0/proxy-server/subscriptions` 为根的四个卸载接口沿用表中同名方法、路径和权限。仅可评审已撤销且可唯一识别的订阅。`InboundSubscriptionReview` 包含 `subscriptionId`、`credentialId`、`removalRevision`、`planId`、`expiresUnixSeconds` 和 `proof`。授权提交 `AuthorizeInboundSubscription`，返回 `InboundSubscriptionAuthorization`，撤销提交 `RevokeInboundSubscription`。订阅回执 `InboundSubscriptionReceipt` 仅含 `planId` 和 `subscriptionId`。该授权与凭据、代理用户授权互相替换。

以 `/api/v1.0/proxy-server/drafts` 为根的四个卸载接口使用表中同名方法、路径和权限。目标为配置中已禁用且无引用的单条入站。评审返回 `InboundDraftReview`，包含 `draftId`、`name`、`configurationRevision`、`certificateId`、`removesKey`、`removalRevision`、`planId`、`expiresUnixSeconds` 和 `proof`。密钥本身不会返回。授权提交 `AuthorizeInboundDraft`，返回 `InboundDraftAuthorization`。撤销提交 `RevokeInboundDraft`，回执 `InboundDraftReceipt` 仅含 `planId` 和 `draftId`。新授权替换同一入站账本的旧授权。提交后草稿配置修订加一，证书保留。

凭据卸载交接仅处理[已禁用、完全脱离发布与订阅的凭据](../applications/RelaxKonOS.ProxyServer.Design.md#停服后的单条入站凭据交接)。确认时提交的评审结构错误或签名失效返回 400，记录变化或计划已消费返回 409。

### Certificates / WebServers（V1 后端）

证书与 Web Server 的 HostGlobal 后端已实现；具体资源模型见 [`RelaxKonOS.CertificateManager.md`](../applications/RelaxKonOS.CertificateManager.md) 与 [`RelaxKonOS.WebServerManager.Design.md`](../applications/RelaxKonOS.WebServerManager.Design.md)。

证书 API 提供元数据读取、预检、签发、续期、Kestrel 部署、删除、撤销和 operation 查询/取消；Web Server API 提供 Nginx 发现、状态、配置测试、最小集成、重载和 operation 查询/取消。所有变更请求：

* 所有变更请求携带 `Idempotency-Key`，返回 `OperationDto`（操作 ID、状态、阶段、稳定问题码、时间、可选快照 ID）。

* `CertificateApiRoutes` 与 `WebServerApiRoutes` 只定义 `/api/v1.0` 路径常量；Endpoint、Client 和 UI 不重复字面量。

* 当前单机管理员模式下，资源为 HostGlobal，不引入 User/Workspace 路径参数；需要管理员运行状态才能执行变更。

* Operation 查询、取消和后续进度事件使用 Protocol 契约，不能让 UI 通过日志文本推断状态。

**Certificates（当前路由见 CertificateApiRoutes）**

证书端点统一要求 `CertificatesRead` 和证书宿主能力。所有 POST、DELETE、Kestrel 恢复计划 GET 及卸载回执 GET 额外要求 `CertificatesManage`，必须仍持有工作区控制权。表中精确宿主授权、原登录和幂等键要求继续生效。

| 方法 | 路径 | 请求 | 响应 | 认证 |
| --- | --- | --- | --- | --- |
| GET | `/api/v1.0/certificates` | — | CertificateDto[]，只含元数据 | JWT + Certificates 宿主能力 |
| GET | `/api/v1.0/certificates/{id}` | — | CertificateDto，含可空的 `deletionReview` | JWT + Certificates 宿主能力，禁止缓存。见[单张删除评审](../applications/RelaxKonOS.CertificateManager.md#在线删除单张证书) |
| POST | `/api/v1.0/certificates/preflight` | CertificatePreflightRequest：domains、challengeType | CertificatePreflightResultDto | CertificatesManage，无幂等键 |
| POST | `/api/v1.0/certificates` | RequestCertificateRequest：域名、挑战、邮箱、条款、密钥与公网确认 | CertificateOperationDto | JWT + Idempotency-Key；宿主管理员 |
| POST | `/api/v1.0/certificates/self-signed` | CreateSelfSignedCertificateRequest：SAN、密钥、有效天数 | CertificateOperationDto | JWT + Idempotency-Key；宿主管理员 |
| POST | `/api/v1.0/certificates/{id}/renew` | — | CertificateOperationDto | JWT + Idempotency-Key；宿主管理员 |
| GET | `/api/v1.0/certificates/{id}/deployments/kestrel` | — | KestrelCertificateDeploymentDto | JWT；实际选择器/监听/指纹与观察时间，无私钥 |
| POST | `/api/v1.0/certificates/{id}/deployments/kestrel` | — | CertificateOperationDto | JWT + Idempotency-Key；宿主管理员 |
| POST | `/api/v1.0/certificates/{id}/revoke` | RevokeCertificateRequest：confirmed | CertificateOperationDto | JWT + Idempotency-Key；宿主管理员 |
| POST | `/api/v1.0/certificates/{id}/uninstall/review` | 无 | CertificateUninstallReview | 系统版工作区控制端，绑定登录与计划，最长五分钟 |
| POST | `/api/v1.0/certificates/{id}/uninstall/authorize` | CertificateUninstallRequest | CertificateUninstallAuthorization | Linux 系统版及 Windows 两种模式须单独取得[计划与修订授权](../applications/RelaxKonOS.CertificateManager.md#卸载时逐张授权删除证书) |
| POST | `/api/v1.0/certificates/uninstall/revoke` | RevokeCertificateUninstallRequest | 204 或 404 | 原登录，限停服前 |
| GET | `/api/v1.0/certificates/uninstall/receipts/{planId}` | 无 | CertificateUninstallReceipt | 原账号和工作区控制端 |
| DELETE | `/api/v1.0/certificates/{id}` | DeleteCertificateRequest，须提供 `confirmed=true` 与取自详情 `deletionReview.revision` 的 `expectedRevision` | CertificateOperationDto | JWT + Idempotency-Key，`CertificateDelete` 精确授权目标 `certificates/{id:D}/delete/{expectedRevision}` |
| GET | `/api/v1.0/certificates/operations/{operationId}` | — | CertificateOperationDto | JWT + Certificates 宿主能力 |
| POST | `/api/v1.0/certificates/operations/{operationId}/cancel` | — | CertificateOperationDto | CertificatesManage，取得任务锁后复核，无幂等键 |

当前没有操作集合或按请求键查询接口。DNS-01 返回不可用；Direct/Webroot HTTP-01 预检不证明公网可达。私钥/PEM 不进入 DTO；自签名支持私有 IP/DNS SAN，但不提供 ACME 续期或撤销。幂等身份、恢复限制和宿主权限见 [证书管理](../applications/RelaxKonOS.CertificateManager.md#354-protocol-与操作模型)。

**WebServers（当前 Nginx 端点，路由见 WebServerApiRoutes）**

下表各接口均要求已认证的工作区成员和 WebServer 宿主能力。观察者可以读取、发现实例和查询任务。控制者还可请求管理操作，服务端按当前设备及会话核对控制权。原生站点和受管发布另需文件读取权限，评审与提交还需文件写权限。提权要求与工作区授权分别检查。

| 方法 | 路径 | 请求 | 响应 | 认证 |
| --- | --- | --- | --- | --- |
| GET | `/api/v1.0/webservers`、`/api/v1.0/webservers/{id}` | — | WebServerDto 列表 / 详情，包含真实能力 | 工作区读取 |
| GET | `/api/v1.0/webservers/current-nginx` | — | CurrentNginxDto | 工作区读取 |
| PUT | `/api/v1.0/webservers/current-nginx` | CurrentNginxDto | CurrentNginxDto | 控制者 |
| GET | `/api/v1.0/webservers/{id}/status` | — | WebServerStatusDto | 工作区读取 |
| POST | `/api/v1.0/webservers/{id}/config/test` | — | WebServerConfigTestResultDto | 控制者 |
| GET | `/api/v1.0/webservers/managed/catalog`、`/api/v1.0/webservers/managed/download` | download query: version | Nginx 安装目录 / 下载引用 | 工作区读取 |
| GET | `/api/v1.0/webservers/integration-candidates` | — | WebServerIntegrationCandidateDto[] | 工作区读取 |
| POST | `/api/v1.0/webservers/integration-candidates/{candidateId}/integrate` | IntegrateWebServerRequest | WebServerOperationDto | 控制者 + Idempotency-Key + NginxConfigurationWrite |
| POST | `/api/v1.0/webservers/{id}/lifecycle/{action}`、`/api/v1.0/webservers/{id}/reload` | — | WebServerOperationDto | 控制者 + Idempotency-Key + NginxLifecycle；ACME include 使用 NginxConfigurationWrite |
| GET | `/api/v1.0/webservers/native` 和其下的 `/{id}/sites` | — | 当前会话的实例观察、原生站点观察 | 工作区读取 |
| POST | `/api/v1.0/webservers/native/{id}/sites/preview` | SiteChangeIntent | SiteChangePreview | 控制者，Linux 系统版受限域名或端口变更 |
| POST | `/api/v1.0/webservers/native/{id}/sites` | ApplySiteChangeRequest | SiteChangeResult | 控制者 + 评审 + NginxConfigurationWrite |
| GET | `/api/v1.0/webservers/native/operations/{operationId}` | — | 原生变更回执 | 原操作主体及工作区 |
| GET | `/api/v1.0/webservers/{id}/publication-records` | — | NginxPublicationRecords | 工作区读取 |
| GET | `/api/v1.0/webservers/{id}/publication-records/operations/{operationId}` | — | NginxPublicationReceipt | 原操作主体及工作区读取 |
| POST | `/api/v1.0/webservers/{id}/publication-records/operations/{operationId}/acknowledge` | AcknowledgeNginxPublication | NginxPublicationReceipt | 原主体 + 当前控制权 + 新读修订 + 明确确认 + NginxConfigurationWrite |
| POST | `/api/v1.0/webservers/{id}/publication-records/preview` | NginxPublicationIntent | NginxPublicationReview | 控制者 + 原生图与记录联合修订 |
| POST | `/api/v1.0/webservers/{id}/publication-records/commit` | NginxPublicationCommit | NginxPublicationResult | 控制者 + 明确确认 + 有效评审 + NginxConfigurationWrite |
| GET | `/api/v1.0/webservers/operations/{operationId}` | — | WebServerOperationDto | 工作区读取 |
| POST | `/api/v1.0/webservers/operations/{operationId}/cancel` | — | WebServerOperationDto | 控制者 |
| POST | `/api/v1.0/webservers/operations/{operationId}/compensate-integration` 和同级 `compensate-webroot` | IntegrateWebServerRequest | WebServerOperationDto | 控制者 + 明确确认 + 原实例 NginxConfigurationWrite |

站点变更在写入锁内比较原版本，冲突返回 409，不能静默覆盖；完整时间精度必须保留。原生变更按操作 ID 回查。受管发布的评审必须携带服务端签发的 `operationId`，提交原样带回，成功响应返回同一编号。列表必含可空的 `pendingOperationId`。失联后只查原编号和当前配置。回执四个必填字段为 `operationId`、`outcome`、`withdrawn`、`updatedAt`，仅已提交的保存操作返回非空时间。状态为 `inProgress`、`committed`、`unconfirmed` 或 `acknowledged`。只有未确认结果可用 `confirmed=true` 和当前 `expectedRevision` 解除写入限制，重复确认同一修订可回读，历史结果仍未知。Linux 发行版服务若已派发重载但没有终态，先由宿主管理员停服并核对配置与记录。确认时 Helper 必须能封存原操作号，Core 随后再次检查修订和权限。无法核实时保持待核实，返回 409，禁止重发原发布请求。Web 长任务目前只有按 ID 查询接口，没有集合或按请求键查找接口。共享执行与补偿细节见 [Web Server 设计](../applications/RelaxKonOS.WebServerManager.Design.md#23-api-建议)。

### 注册表（Registry）

路由与 app-settings 共用端点前缀（`/api/v1.0/app-settings/*`），通过 `RegistryApiRoutes` 区分子路径；注册表数据按 Workspace 存 SQLite，Schema 受约束。详见 [`RelaxKonOS.Registry.md`](../architecture/RelaxKonOS.Registry.md) 与 [`RelaxKonOS.RegistryApp.md`](../applications/RelaxKonOS.RegistryApp.md)。

| 方法     | 路径                                         | 请求                                            | 响应                                       | 认证       |
| ------ | ------------------------------------------ | --------------------------------------------- | ---------------------------------------- | -------- |
| GET    | `/api/v1.0/app-settings/registry/schema`     | —                                             | RegistrySchemaDto（允许的 key 路径、值类型、默认值、约束） | JWT（按归属） |
| GET    | `/api/v1.0/app-settings/registry/keys`       | query: parentKey（空=根）                         | RegistryKeyBrowseDto\[]（子键列表）            | JWT（按归属） |
| GET    | `/api/v1.0/app-settings/registry/values`     | query: key                                    | RegistryValueDto\[]（值列表：name/type/value） | JWT（按归属） |
| POST   | `/api/v1.0/app-settings/registry/keys`       | body: CreateRegistryKeyRequest（受 schema 校验）   | RegistryKeyDto（201）                      | JWT（按归属） |
| PUT    | `/api/v1.0/app-settings/registry/values`     | body: UpsertRegistryValueRequest（受 schema 校验） | RegistryValueDto                         | JWT（按归属） |
| DELETE | `/api/v1.0/app-settings/registry/keys/{key}` | query: recursive?                             | 204 或删除确认                                | JWT（按归属） |
| DELETE | `/api/v1.0/app-settings/registry/values`     | query: key + name                             | 204                                      | JWT（按归属） |

### 应用私有配置（AppSettings）

详见 [`RelaxKonOS.AppSettings.md`](../development/RelaxKonOS.AppSettings.md)。按 User + Scope（Workspace/User/Document）+ ScopeId + AppId + Key 隔离；revision 乐观并发。

| 方法     | 路径                           | 请求                                              | 响应                                       | 认证       |
| ------ | ---------------------------- | ----------------------------------------------- | ---------------------------------------- | -------- |
| GET    | `/api/v1.0/app-settings/entry` | query: scope/scopeId/appId/key                  | AppSettingEntryDto 或 404                 | JWT（按归属） |
| PUT    | `/api/v1.0/app-settings/entry` | body: UpsertAppSettingRequest（含 revision，新项为 0） | AppSettingEntryDto（并发冲突返回 409 + current） | JWT（按归属） |
| GET    | `/api/v1.0/app-settings/list`  | query: scope/scopeId/appId + prefix?            | AppSettingEntryDto\[]                    | JWT（按归属） |
| DELETE | `/api/v1.0/app-settings/entry` | query: scope/scopeId/appId/key + ifRevision?    | 204 或 409                                | JWT（按归属） |

### 应用能力（App Capabilities）

声明应用所需的文件/终端/网络等能力，由 Settings 的应用权限页管理；按 Workspace 持久化。

| 方法   | 路径                                                | 请求                                                 | 响应                                               | 认证       |
| ---- | ------------------------------------------------- | -------------------------------------------------- | ------------------------------------------------ | -------- |
| GET  | `/api/v1.0/app-settings/capabilities`               | query: appId?（空=全部）                                | AppCapabilityDto\[]（能力声明 + 当前授权状态）               | JWT（按归属） |
| GET  | `/api/v1.0/app-settings/capabilities/declarations`  | query: appId（内置或已安装包）                              | CapabilityDeclarationDto\[]（应用 manifest 中的声明，只读） | JWT（按归属） |
| PUT  | `/api/v1.0/app-settings/capabilities/{appId}`       | body: UpdateAppCapabilitiesRequest（授予/撤销的能力 id 集合） | AppCapabilityDto\[]（更新后的授权快照）                    | JWT（按归属） |
| POST | `/api/v1.0/app-settings/capabilities/{appId}/reset` | —                                                  | 重置为默认值（通常全部拒绝）                                   | JWT（按归属） |

### 镜像源（Image Mirrors）

Docker 拉取镜像时的加速前缀；按 User + Target（如 docker）隔离。详情见 Storage.md §5.5 与 Docker Manager 文档。

| 方法     | 路径                                  | 请求                                                               | 响应                                       | 认证       |
| ------ | ----------------------------------- | ---------------------------------------------------------------- | ---------------------------------------- | -------- |
| GET    | `/api/v1.0/image-mirrors`             | query: target（默认 docker）                                         | ImageMirrorDto\[] + 当前选中项                | JWT（按归属） |
| POST   | `/api/v1.0/image-mirrors`             | body: CreateImageMirrorRequest（name/endpoint/target/isSelected?） | ImageMirrorDto（201）                      | JWT（按归属） |
| PUT    | `/api/v1.0/image-mirrors/{id}`        | body: UpdateImageMirrorRequest                                   | ImageMirrorDto                           | JWT（按归属） |
| DELETE | `/api/v1.0/image-mirrors/{id}`        | —                                                                | 204                                      | JWT（按归属） |
| POST   | `/api/v1.0/image-mirrors/{id}/select` | query: target                                                    | 设置为当前目标服务的选中镜像源；清空选中用 `select` + id=none | JWT（按归属） |

### 进程守护（Process Guardian）

路由见 `ProcessGuardianApiRoutes`。通过命名管道 IPC 与独立 Guardian Agent 通信；日志经 GuardianLogs Hub 广播。详见 [`RelaxKonOS.ProcessGuardian.md`](../applications/RelaxKonOS.ProcessGuardian.md)。

| 方法             | 路径                                        | 请求                                              | 响应                                           | 认证                                    |
| -------------- | ----------------------------------------- | ----------------------------------------------- | -------------------------------------------- | ------------------------------------- |
| GET            | `/api/v1.0/guardian/status`                 | —                                               | `GuardianStatusDto` | JWT |
| GET            | `/api/v1.0/guardian/workloads`              | —                                               | `GuardianWorkloadDto[]`，由 Agent 管理声明 | JWT |
| POST           | `/api/v1.0/guardian/workloads`              | `UpsertGuardianWorkloadRequest`；跨账户 `RunAs` 需逐次管理员证明 | `GuardianAgentResponse` | JWT |
| GET/DELETE     | `/api/v1.0/guardian/workloads/{id}`         | —                                               | 定义 / 删除结果 | JWT |
| POST           | `/api/v1.0/guardian/workloads/{id}/start`   | —                                               | 启动操作结果                                       | JWT（按归属）                              |
| POST           | `/api/v1.0/guardian/workloads/{id}/stop`    | — | 停止操作结果 | JWT |
| POST           | `/api/v1.0/guardian/workloads/{id}/restart` | —                                               | 重启操作结果                                       | JWT（按归属）                              |
| GET/POST       | `/api/v1.0/guardian/scripts`               | POST: `SubmitScriptTaskRequest` + UUID `Idempotency-Key` | 当前账号任务列表 / 提交结果，均由 Agent 持久保存 | JWT |
| GET            | `/api/v1.0/guardian/scripts/{id}`          | —                                               | 当前账号的任务结果与有界输出 | JWT |
| POST           | `/api/v1.0/guardian/scripts/{id}/cancel`   | —                                               | 取消请求结果 | JWT |
| GET            | `/api/v1.0/guardian/workloads/{id}/logs` | — | 有界日志数组 | JWT |
| GET            | `/api/v1.0/guardian/audit` | — | 守护审计数组 | JWT |
| GET            | `/api/v1.0/guardian/services` | — | 原生服务数组 | JWT，System Mode |
| POST           | `/api/v1.0/guardian/services/{id}/{action}` | `NativeServiceActionRequest` | 原生服务操作结果 | JWT，System Mode + 宿主授权 |
| POST           | `/api/v1.0/guardian/agent/installation/plan` | — | 安装计划 | JWT，System Mode |

### 健康检查（Health）

公共端点，无需鉴权：

| 方法  | 路径              | 说明                                                              |
| --- | --------------- | --------------------------------------------------------------- |
| GET | `/health`       | 200 `{ status: "healthy", version, timestamp }` — 进程存活 + 基本依赖就绪 |
| GET | `/health/ready` | 200 或 503：数据库、可选守护管道、SignalR 背板等关键依赖就绪状态 + `ProblemDetails` 列表  |

***

### 大文件上传会话

提权上传查询、幂等恢复、追加、提交和取消都要求原主体对同一目录具有相同来源的有效授权。过期返回 403 elevation-required，重新授权后可继续原会话。其他用户取消仍按幂等处理，不披露会话存在性。单个会话的并发变更返回 409 upload-concurrent-chunk。提交前检查暂存长度，长度不符返回 409 upload-incomplete。后台清理跳过忙碌会话。

### 媒体播放租约

签发、续期和撤销使用当前登录身份。服务端将租约绑定到用户、工作空间、设备、登录会话、认证方式和账号安全版本，仅签发会话可续期和撤销。匿名播放链接属于短期持有者凭据，不得记录或转发。GET、HEAD 和 Range 请求在原会话过期后返回 404。长响应每秒复核，失效时中断传输，已发送或已缓冲的数据无法撤回。登录会话标识及主机执行身份不下发给播放器。

## 6. SignalR Hub 契约

Hub 路径 `/hubs/workspace`。Server 端实现 `WorkspaceHub : Hub<IWorkspaceHubClient>` 获得编译期校验。

### Client → Server（invoke，方法名见 `WorkspaceHubMethods`）

| 方法                       | 参数                      | 返回                     | 仅 Controller |
| ------------------------ | ----------------------- | ---------------------- | ------------ |
| `JoinWorkspace`          | `JoinWorkspaceRequest`  | `WorkspaceSnapshotDto` | 否            |
| `LeaveWorkspace`         | —                       | void                   | 否            |
| `SendDesktopStateChange` | `DesktopStatePatch`     | void                   | 是            |
| `RequestControl`         | `RequestControlRequest` | `ControllerLeaseInfo`  | 否            |
| `ReleaseControl`         | —                       | void                   | 是            |
| `Heartbeat`              | —                       | void                   | 否            |

### Server → Client（on，事件名见 `WorkspaceHubEvents`，接口 `IWorkspaceHubClient`）

* `OnDesktopStateChanged(DesktopStatePatch)`

* `OnControllerChanged(ControllerChangedEventArgs)`

* `OnDeviceConnected(DevicePresenceEventArgs)`

* `OnDeviceDisconnected(DevicePresenceEventArgs)`

* `OnSessionUpdated(SessionDto)`

* `OnWorkspaceStateChanged(WorkspaceState)`

**未设计** **`SendInput`**：RelaxKonOS 是状态同步模式，Controller 输入通过本地应用状态变更 + 状态同步体现，不在 workspace hub 传原始键鼠。

### Terminal Hub（`/hubs/terminals`）

远端 PTY 字节流中继。Server 端实现 `TerminalHub : Hub<ITerminalHubClient>`，PTY 由 `TerminalSessionManager`（Singleton）持有，与 Hub 连接解耦——连接断开仅 `Detach`，**保留 PTY**。详见 [`RelaxKonOS.Terminal.md`](../applications/RelaxKonOS.Terminal.md)。

#### Client → Server（invoke，方法名见 `TerminalHubMethods`）

| 方法             | 参数                                                      | 返回                                            | 说明                                                           |
| -------------- | ------------------------------------------------------- | --------------------------------------------- | ------------------------------------------------------------ |
| `Start`        | `StartTerminalRequest req, string? sessionId = null`    | `AttachTerminalResponse {SessionId, Created}` | sessionId 命中且属于当前用户且未退出则**附加**（先回放 1MB 缓冲快照），否则**新建** PTY 会话 |
| `AttachExisting` | `string sessionId` | `AttachTerminalResponse {SessionId, Created=false}` | 只附加当前用户仍存活的会话；找不到则失败，绝不新建 PTY |
| `Input`        | `byte[]`                                                | void                                          | 转发到 `session.Pty.Write(data)`                                |
| `Resize`       | `int cols, int rows, int widthPixels, int heightPixels` | void                                          | 转发到 `session.Pty.Resize(...)`                                |
| `CloseSession` | `string sessionId`                                      | void                                          | `manager.Remove` —— **手动终止**（杀 PTY），对应关闭终端窗口 / "断开"按钮；先校验会话归属当前用户 |
| `ListSessions` | —                                                       | `TerminalSessionInfo[]`                       | 返回当前用户全部终端会话摘要（多实例）                                          |

#### Server → Client（on，事件名见 `TerminalHubEvents`，接口 `ITerminalHubClient`）

* `OnOutput(byte[] data)`：PTY 输出字节（始终追加进 1MB 环形缓冲；有附加连接时经 `IHubContext` 转发）

* `OnProcessExited(int exitCode)`：子进程退出

> **方法名对齐**：Server Hub 方法名必须与 `TerminalHubMethods` 常量完全一致（`Start` 非 `StartTerminal`），否则 SignalR 运行时找不到方法。`OnDisconnectedAsync` 调 `session.Detach(Context.ConnectionId)` 保留 PTY；仅显式 `CloseSession` 才杀。`TerminalUserIdProvider`（`IUserIdProvider`）以 JWT `sub` claim 作 `Context.UserIdentifier`，按用户过滤会话。

### Performance Hub（`/hubs/performance`）

服务端统一采样器（`PerformanceSampler`，Singleton，`ISystemPerformanceSource` 跨平台采样：Windows/Linux）在**至少一个客户端订阅期间每秒**广播 `PerformanceRealtimeSnapshotDto`，并保留最近 60 秒内存历史，供客户端以 REST `performance/history` 回补重连空洞。

无人订阅时不读取性能计数器，并清空内存历史。详见 [`RelaxKonOS.TaskManager.md`](../applications/RelaxKonOS.TaskManager.md)。

客户端通过 `Subscribe` / `Unsubscribe` 显式控制订阅；连接断开也会自动移除订阅。方法名集中在 `PerformanceHubMethods`。

#### Server → Client（on，事件名见 `PerformanceHubEvents`，接口 `IPerformanceHubClient`）

* `OnSnapshot(PerformanceRealtimeSnapshotDto dto)`：每秒广播一次

  * 包含：`Timestamp`、采样间隔、`CpuUsageDto`（总 CPU + 核/频率）、`MemoryUsageDto`（总/可用/已用/缓存/Swap）、`FilesystemUsageDto[]`（每个挂载点容量、inode、使用率）、`DiskUsageDto[]`（磁盘读写速率、队列长度、IOPS）、`NetworkUsageDto[]`（网卡收发包/字节/速率/丢包/错包）、`GpuUsageDto[]`（GPU 利用率、显存、温度、功率）、`NetworkAddressDto[]`（每个网卡 IP 地址）

  * 平台不支持的指标子项以 `null` 或空数组返回（绝不伪造 0 值）

  * `MaximumReceiveMessageSize = null` 以容纳包含多网卡多磁盘的大块快照

> **连接语义**：客户端首次建立 Performance Hub 连接后立即订阅广播；订阅会启动采样，首个有效样本约在一个采样间隔后可用。重连时先调 REST `performance/history?seconds=60` 拉取仍在同一订阅期内的历史，再从 Hub 实时衔接；无人订阅期间 snapshot 返回 503。

### ApplicationDeploymentLogs Hub（`/hubs/application-deployment-logs`）

应用部署实时日志，路径常量 `RelaxKonOsEndpoints.ApplicationDeploymentLogsHubPath`。要求 JWT、`ApplicationDeploymentsRead` 策略及应用部署宿主能力，与 REST 操作诊断的读取范围一致。

- Client → Server：`ApplicationDeploymentLogsHubMethods.Subscribe(Guid operationId)`，每连接观察一个操作，返回 `DeploymentLiveLogSnapshot`；不存在的操作拒绝订阅。
- Server → Client：`IApplicationDeploymentLogsClient.OnDeploymentLogs(DeploymentLiveLogSnapshot)`，快照包含 `OperationId`、递增 `Version`、`Lines` 和 `Truncated`。每行含 UTC 时间、脱敏消息、可选 `DeploymentStage`。
- 服务器通过 `IApplicationDeploymentLogsClient.OnDeploymentLogAccessEnded(Guid operationId)` 撤回失权订阅。每轮先核对原观察作用域，即使没有新输出也检查。通知只包含已订阅的操作 ID。发送失败后只重试撤回通知，直到交付、连接断开或订阅被替换。收到匹配通知的客户端清空日志与截断标记，停止重订和结束时补读，忽略迟到的快照。其他操作的通知不影响当前观察。
- 协商收到 HTTP 401、403，或 Subscribe 返回 HubException 时，此次观察终止。新的授权需要重新建立观察。日志不可见不改变部署操作状态。
- 最近 300 行有界快照，最多每秒推送两次有变化的尾部；客户端以版本去重，重连时重新 Subscribe 补回内存尾部。尾部不跨服务端重启保存；REST 持久操作记录仍是状态真相源，终态诊断通过原有操作日志端点读取。
- 断开连接移除订阅，不取消部署；token 到期关闭连接，客户端刷新 token 后重连。此 Hub 不承载归档数据，归档仍走 HTTP 流式 multipart 上传。

### GuardianLogs Hub（`/hubs/guardian-logs`）

客户端必须指定非空的工作负载 ID。连接可分别订阅多个工作负载。取消订阅、断开连接和撤权均不改变工作负载的运行状态。

| 方向 | 方法 | 行为 |
| --- | --- | --- |
| 客户端调用 | `Subscribe(string workloadId)` | 返回该工作负载当前的 `GuardianLogEntryDto[]` 快照。重连需重新调用。 |
| 客户端调用 | `Unsubscribe(string workloadId)` | 只取消指定工作负载的订阅，无返回值。 |
| 服务端推送 | `OnLogSnapshot(string workloadId, GuardianLogEntryDto[] logs)` | 用整份快照替换该工作负载当前日志。每行包含 timestamp、stream 和 message。 |
| 服务端推送 | `OnLogAccessEnded(string workloadId)` | 已失去该订阅的访问权。清空匹配的日志和暂停内容，停止自动重连。 |

服务端在初始读取前后、轮询前和每次交付前通过 Guardian 观察作用域核对工作区读取权与原登录。客户端按工作负载 ID 和当前连接筛选推送。订阅应答晚于同一次订阅的新推送时，保留新推送。见[进程守护](../applications/RelaxKonOS.ProcessGuardian.md)。

***

## 7. 认证集成

* 登录返回 `AuthTokens`（AccessToken + RefreshToken）

* REST：`Authorization: Bearer <accessToken>`

* SignalR：连接时携带 token（query string 或 header），Server 端 `IUserIdProvider` + JWT 中间件解析，连接建立时绑定到 Session/Device/Workspace 并加入对应 Group

* Controller/Observer 协调在 SignalR Hub 层完成（`RequestControl` / `ReleaseControl` + `OnControllerChanged` 广播）

***

## 8. Terminal 传输（已实现）

RemoteTerminal 的 PTY 流传输**已在 Protocol 契约内**，走 SignalR Hub `/hubs/terminals`（见 §6 Terminal Hub）。契约文件位于 `Shared/RelaxKonOS.Protocol/Hubs/`：

| 文件                          | 职责                                                                     |
| --------------------------- | ---------------------------------------------------------------------- |
| `ITerminalHubClient.cs`     | server→client 接口（`OnOutput`/`OnProcessExited`）                         |
| `TerminalHubEvents.cs`      | server→client 事件名常量                                                    |
| `TerminalHubMethods.cs`     | client→server 方法名常量（`Start`/`AttachExisting`/`Input`/`Resize`/`CloseSession`/`ListSessions`）   |
| `StartTerminalRequest.cs`   | 启动请求 DTO（columns/rows/widthPixels/heightPixels/shell/workingDirectory） |
| `AttachTerminalResponse.cs` | `Start` 返回值（`SessionId` + `Created`）                                   |
| `TerminalSessionInfo.cs`    | 会话摘要 DTO（`ListSessions` 用）                                             |

**实现要点**：

* RoyalTerminal（`royalapplications/RoyalTerminal`）是传输无关的终端 UI 栈，通过 `ITerminalTransport` 抽象开放传输方式。RelaxKonOS 用 `RoyalApps.RoyalTerminal.Avalonia` 作为终端控件 + 自实现 `SignalRTerminalTransport`（`ITerminalTransport`）适配器，位于 `Client/RelaxKonOS.Client/Apps/`。

* 传输层未引入裸 WebSocket 端点（选 SignalR：JWT + 强类型 Hub + 一次性连接拉取列表）。

* 不启用 `WithAutomaticReconnect`（自动重连后服务端不会自动重新附加会话）；恢复路径是"再次登录打开终端 → 重新 `Start(Attach)` → 回放 1MB 缓冲快照"。

* `MaximumReceiveMessageSize = null` 解除 SignalR 默认 32KB 上限，允许大块 PTY 输出与 1MB 缓冲快照单帧传输。

完整实现细节（Hub 行为、断开语义、会话生命周期、焦点修复等）见 [`RelaxKonOS.Terminal.md`](../applications/RelaxKonOS.Terminal.md)。

***

## 9. AI Agent Rules

修改 Protocol 层时：

**必须**：

* 保持 Protocol 零 PackageReference（纯契约）

* 所有 DTO 公开成员加 `[property: JsonPropertyName]`

* 路由字符串集中在 `*ApiRoutes` 静态类，不散落（新增：`DockerApiRoutes` / `GitApiRoutes` / `FirewallApiRoutes` / `TunnelApiRoutes` / `CertificateApiRoutes` / `WebServerApiRoutes` / `ProcessGuardianApiRoutes` / `SystemMonitorApiRoutes` 等）

* Hub 方法名/事件名用 `WorkspaceHubMethods` / `WorkspaceHubEvents` / `TerminalHubMethods` / `TerminalHubEvents` / `PerformanceHubMethods` / `PerformanceHubEvents` / `GuardianLogsHubMethods` / `GuardianLogsHubEvents` 常量，不用字面量

* 枚举值与文档（Authentication.md / Security.md / Workspace.md / 各应用文档）一致

* Workspace 偏好 JSON 列的可变集合（如 `DefaultApps`）**必须**用 `List<T>` 且保留公开 setter，不能以新集合整体替换（EF Core JSON 子项以合成序号追踪）

* 所有 Hub 路径常量集中在 `RelaxKonOsEndpoints`（`WorkspaceHubPath` / `PerformanceHubPath` / `GuardianLogsHubPath`），Endpoint、Client、UI 三方共享

**禁止**：

* 在 Protocol 引入 `Microsoft.AspNetCore.SignalR.Client` / `HttpClient` 等实现包

* 在 Protocol 引用 `RelaxKonOS.Core`（线协议与 Core 解耦）

* 业务代码直接调用 HTTP / WebSocket（必须经 Protocol 契约）

* 把 Server 端 OS 抽象（`IIdentityProvider`、`ISystemMetricsProvider`、`IDockerEngineService`、`IUfwObservation`、`IWindowsFirewallObservation`、`IHostGitCli`、`ITunnelService`、`IWebServerManager`、`IFileService`、`IProcessGuardianService` 等）放进 Protocol

* 在 Protocol 中硬编码宿主机路径、OS 专用配置或安全敏感内容（私钥、ACME account key、凭据明文）

**新增模块约束**：

* **证书**：Protocol 只包含规范化元数据和受保护文件引用，绝不包含私钥 PEM、account key、导入密码、DNS-01 token 明文。

* **FRP 隧道**：Secret 相关 DTO 仅描述存储元数据（版本/更新时间/是否有值），不包含 token 明文；明文通过 multipart 单独投递，经服务端 `ISecretStore` 加密后落盘。

* **HostGlobal 资源**（Certificates / WebServers / FRP Runtime 安装 / Guardian Agent 安装）：契约不包含 User 或 Workspace 路径参数；在文档中标明"单机管理员模式"授权边界。

* **防火墙变更**：所有变更端点在契约层的 DTO 注释中声明需要 PAM 二次校验；Windows 平台调用方应处理 503 降级。

* **Git 凭据**：Protocol 不直接传输 Git HTTPS 密码或 SSH 私钥；登录凭据走平台安全存储 `ISecretStore`，推送时服务端如缺失凭据返回 401 + `ProblemDetails.type = git-credentials-required`，客户端另行投递（由 Endpoint 实现验证）。

***

## 10. 相关文档

| 文档                                                                                                                                                                                                                                             | 用途                                                   |
| ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------- |
| [`RelaxKonOS.Architecture.md`](./RelaxKonOS.Architecture.md)                                                                                                                                                                                       | 模块定位、依赖约束、架构原则、Server OS 抽象层全景                       |
| [`RelaxKonOS.Authentication.md`](../platform/RelaxKonOS.Authentication.md)                                                                                                                                                                         | 登录、身份模型、User/Session/Device 表                        |
| [`RelaxKonOS.Login.md`](../platform/RelaxKonOS.Login.md)                                                                                                                                                                                           | 登录模块：auth 端点、JWT、IIdentityProvider、登录保护              |
| [`RelaxKonOS.Workspace.md`](./RelaxKonOS.Workspace.md)                                                                                                                                                                                             | Workspace 生命周期、Controller/Observer、偏好字段（主题/显示/编码/布局） |
| [`RelaxKonOS.Security.md`](../platform/RelaxKonOS.Security.md)                                                                                                                                                                                     | Session 安全、权限提升（PAM/UAC）、HostGlobal 管理员模式            |
| [`RelaxKonOS.Storage.md`](../platform/RelaxKonOS.Storage.md)                                                                                                                                                                                       | EF Core + SQLite 持久化、全量表结构、仓储层、HostGlobal 迁移         |
| [`RelaxKonOS.Terminal.md`](../applications/RelaxKonOS.Terminal.md)                                                                                                                                                                                 | Terminal Hub 实现、持久会话、断开语义                            |
| [`RelaxKonOS.Explorer.md`](../applications/RelaxKonOS.Explorer.md)                                                                                                                                                                                 | 文件管理端点实现、宿主 OS 权限复用、特殊目录/POSIX 权限                    |
| [`RelaxKonOS.Browser.md`](../applications/RelaxKonOS.Browser.md)                                                                                                                                                                                   | 浏览器端点、BrowserSettings 持久化、loopback 端口转发              |
| [`RelaxKonOS.Settings.md`](../desktop/RelaxKonOS.Settings.md)                                                                                                                                                                                      | Workspace 偏好端点、PreferencesSync 多设备同步、主题调色板导入         |
| [`RelaxKonOS.TaskManager.md`](../applications/RelaxKonOS.TaskManager.md)                                                                                                                                                           | Performance Hub、跨平台 PerformanceSource、进程分页与实例终止    |
| [`RelaxKonOS.DockerManager.md`](../applications/RelaxKonOS.DockerManager.md)                                                                                                                                                                       | Docker 引擎/容器/镜像/网络/卷/Stack 端点、镜像源解析                  |
| [`RelaxKonOS.Firewall.md`](../applications/RelaxKonOS.Firewall.md)                                                                                                                                                                                 | Linux UFW 防火墙状态、规则、默认策略、PAM 提权变更                     |
| [`RelaxKonOS.GitClient.md`](../applications/RelaxKonOS.GitClient.md)                                                                                                                                                                               | Git 引擎、仓库、分支、提交、合并/变基、远程管理端点                         |
| [FRP 集成规范](../applications/RelaxKonOS.FRP_Integration.Implementation.md) | 隧道配置、运行时和托管 frps            |
| [`RelaxKonOS.CertificateManager.md`](../applications/RelaxKonOS.CertificateManager.md)                                                                                                                                                             | 证书 HostGlobal 管理、ACME 签发、续期、Kestrel 部署契约             |
| [`RelaxKonOS.WebServerManager.Design.md`](../applications/RelaxKonOS.WebServerManager.Design.md)                                                                                                                                                   | Nginx 发现、重载、集成、站点管理契约                                |
| [`RelaxKonOS.ProcessGuardian.md`](../applications/RelaxKonOS.ProcessGuardian.md)                                                                                                                                                                   | 工作负载声明、健康检查、原生服务管理、GuardianLogs Hub                  |
| [`RelaxKonOS.Registry.md`](../architecture/RelaxKonOS.Registry.md) / [`RelaxKonOS.RegistryApp.md`](../applications/RelaxKonOS.RegistryApp.md)                                                                                                          | 注册表 Schema、浏览、读写端点契约                                 |
| [`RelaxKonOS.AppSettings.md`](../development/RelaxKonOS.AppSettings.md)                                                                                                                                                                            | 应用私有配置存储（revision 乐观并发）                              |
| [`RelaxKonOS.Desktop.md`](../desktop/RelaxKonOS.Desktop.md)                                                                                                                                                                                        | 桌面外壳、模态对话框、窗口管理协作                                    |
| [`RelaxKonOS.md`](../README.md)                                                                                                                                                                                                                  | 项目结构、当前进度、代码地图                                       |

### Workspace 设置契约

Workspace preferences GET 返回 `revision`，PUT 必须携带读取时的 `revision`；缺失为 428、冲突为 409，不接受无版本覆盖。服务端 `Settings/WorkspaceSettingsService` 使用注册表 CompareExchange，客户端统一使用 `Services/WorkspaceSettings/IWorkspaceSettingsService`。

偏好仍存 `Workspace\Desktop`，缓存接收不等同 SQLite 落盘。AppSettings 只负责应用私有数据；宿主真实配置与其操作恢复材料不放入 AppSettings 或 Workspace 偏好。设计与验收边界见 [Settings.Design](../desktop/RelaxKonOS.Settings.Design.md)。

注册表 `PutRegistryEntryRequest.expectedRevision` 必传；创建使用 0，更新使用已读 `RegistryEntryDto.revision`。缺失 428、冲突 409。`Workspace\Desktop` 默认值仍可经注册表编辑，但必须通过偏好校验；不能删除受管偏好或其祖先键来重置版本。需恢复默认值时通过携带当前 revision 的偏好更新实现。

## 设置平台契约（实施中，2026-09-08）

`Protocol/Settings/SettingsContracts.cs` 定义 ClientDevice/Workspace/AppPrivate/HostUser/HostMachine 范围、能力原因、生效时间、目录与时区预览/应用/操作查询契约。路由集中在 `SettingsApiRoutes`：`/settings/catalog`、`/host-settings/time` 与 `/host-settings/identity` 的 GET/preview/apply，以及 `/settings/operations/{id}` 与 rollback，均位于 `/api/v1.0` 下。

预览接收 expectedRevision、idempotencyKey、强类型 TimeZoneChange；应用仅接收 planId，不能更换已预览载荷。需要 `HostTimeChange` 的 `host/time` 授权。428 表示 revision/授权/计划期限前置条件不满足；409 表示外部修改或幂等冲突。操作状态未知不代表失败可重试；可查询持久记录，不能自动重放。

`Protocol/Settings/HostIdentityContracts.cs` 定义 `HostIdentityState`（生效名称、待生效名称、平台上报的最大长度、内容 revision、观测时间、provider）、`HostIdentitySnapshot`、`HostnameChange` 与 `HostnamePreviewRequest`。

`HostIdentityValidation` 校验单一 RFC 952/1123 标签，并按调用方给出的最大长度判定，客户端因此使用远程快照上报的上限而不是本机平台的猜测。宿主主机名路由为 `/host-settings/identity` 的 GET/preview/apply，需要 `HostIdentityChange` 对 `host/identity` 的授权；目标固定为 `hostMachine`，不接受调用方指定目标。

操作状态与恢复记录写入 Server 独立加密日志的 `identity_operations` 表。

设置通知只包含 settingId、scope、Workspace 资源标识和版本，授权订阅后通过 GET 重读；不广播偏好/环境值。当前仅 Workspace 通知已接通，宿主设置通知仍在实施。DNS DTO/领域接入尚未完成，不能视为已有可用路由。

### 应用部署定义更新（2026-10-01）

`PUT /api/v1.0/application-deployments/applications/{id}` 的 `UpdateApplicationRequest` 必须携带完整 `expectedUpdatedAt`，来自原 `ApplicationDto.updatedAt`。

缺失/默认值 400，原子写入时过期 409（`application-deployment.definition_conflict`），活动操作阻断。原幂等键/载荷返回原回执，不重复轮换秘密；更新定义不创建修订或替换容器。Shared、Server、桌面和 Android 同步使用当前必需字段，不保留无版本覆盖。

领域边界见 [应用部署设计](../applications/RelaxKonOS.ApplicationDeployment.Design.md)。

宿主 Settings Endpoint 的拒绝统一在 ProblemDetails 扩展 `problemCode` 写入稳定设置错误码，客户端不把 title 当机器契约。时区/环境/身份操作查询持有原协调锁；当状态为 Prepared 且服务端期限已过，持久转为 Failed/`settings.plan_expired`。Applying/Unknown/RecoveryRequired 不按期限当作未执行；已关闭计划的延迟 apply 返回原终态而不写宿主。期限与关单由 Server 时钟和持久操作记录决定，手机时间不能解除未知门禁。

Git 工作区新增按用户/仓库隔离的 graph（sha/parents/isHead）与增量 console（after 序列）读取契约，详细字段和上限见 [Git 客户端](../applications/RelaxKonOS.GitClient.md#底部-git-多标签与日志)。默认无引用过滤的日志覆盖全部引用，显式引用仍只遍历其祖先。
