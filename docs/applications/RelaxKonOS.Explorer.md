# RelaxKonOS Explorer 模块设计

## 服务端配置清空

设置应用中选择清除服务器数据，经 AppDataManager 和 AppSettingsClient 清空当前用户的资源管理器配置。该操作不删除文件、业务数据或应用包。已保存的工作区视图替换为系统默认值并推进共享修订，未保存过的工作区不新建配置。已经同步到规范默认值且没有错误的视图保持不变。返回的 deleted 计入清掉的私有文档和实际重置的视图数量。旧编辑按旧修订保存会收到 409，应重新读取。已打开标签的临时视图仍由用户控制。详见[验收 1059](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#explorer-1059)。


> 桌面文件管理器：UI 移植自 [Jaya File Manager](https://github.com/waliarubal/Jaya)（BSD-3-Clause），所有文件操作经 Server 端 REST API 执行，复用宿主 OS 用户/权限体系。
>
> - Windows 11 体验优化的当前完成项、验证与后续 API 计划见 [`RelaxKonOS.Explorer.Progress.md`](RelaxKonOS.Explorer.md)（2026-09-06）
> - 架构原则见 [`RelaxKonOS.Architecture.md`](../architecture/RelaxKonOS.Architecture.md)
> - 项目当前状态见 [`RelaxKonOS.md`](../README.md)（§6 内置应用 / §7 RemoteExplorer）
> - 桌面外壳与窗口管理见 [`RelaxKonOS.Desktop.md`](../desktop/RelaxKonOS.Desktop.md)
> - 登录与身份认证见 [`RelaxKonOS.Login.md`](../platform/RelaxKonOS.Login.md)（Explorer 复用 `IAuthSession` JWT）
> - 通信协议契约见 [`RelaxKonOS.Protocol.md`](../architecture/RelaxKonOS.Protocol.md)（§Files DTO 与路由）

---

## 1. 定位

受保护位置的读取提权有效期为 5 分钟，并绑定当前登录令牌与读取能力。文件夹的读取授权覆盖其子目录和文件，因此进入受保护文件夹后打开其中的图片无需重复输入管理员凭据；单个文件的授权仍只覆盖该文件。写入、删除等操作另行授权，退出登录会撤销读取授权。授权对话框明确说明文件夹范围与有效期。

RemoteExplorer 是 RelaxKonOS 的官方桌面文件管理器，用于浏览与操作**服务端宿主 OS** 的文件系统。

- **架构归属**：§6.2 Remote Service Application —— UI 在 Client 本地渲染，文件 IO 在 Server 端执行。
- **复用宿主 OS 权限**（project_memory 硬约束）：Server 以宿主 OS 进程身份执行 `System.IO`，复用宿主用户/权限，**不另建** RelaxKonOS ACL 系统。权限提升（sudo/UAC）后续接入（见 §7 后续）。
- **不存储密码**：认证委托宿主 OS（已完成于登录模块），Explorer 仅消费 `IAuthSession.Tokens.AccessToken`。
- **UI 来源**：移植自 Jaya File Manager（BSD-3）。保留 Jaya 的导航树 + Explorer 网格 + 地址栏 + 工具栏 + 状态栏布局；**去除**插件系统（仅保留 FileSystem 单 provider）、Ribbon（后续延后）、About/ManagePlugins/Update 等非核心视图。原始版权头保留于移植文件。

**实现范围**：浏览（驱动器/目录/文件）+ 基本操作（新建文件夹/删除/重命名/复制/剪切/粘贴/上传/下载）+ 文件打开（默认程序或“打开方式”）+ 文件/目录属性查看（Linux 可编辑 POSIX 权限）。上传支持多文件与递归文件夹；客户端宿主机剪贴板中的文件/文件夹可直接粘贴到当前远端目录。

Explorer 的「云存储」复用服务端 `cloud-storage` 的连接、文件和授权接口。组件中心管理独立的 WebDAV、S3 兼容和百度网盘 Provider，连接配置和百度授权继续在原云存储界面管理。停用 Provider 后，原连接仍可查看，对应操作暂不可用。部署与更新步骤见[云存储管理](../application-ideas/proposals/CloudStorage.md)。

---

## 2. 包与集成方式

### 2.1 NuGet 包

| 包 | 版本 | 用途 |
|----|------|------|
| `Xaml.Behaviors.Avalonia` | 12.0.0.1 | Avalonia 12 兼容的 behaviors（双击导航等交互；wieslawsolotes fork） |
| `Newtonsoft.Json` | 13.0.3 | Jaya 配置模型序列化（保留 Jaya 原始依赖；线协议 DTO 仍用 System.Text.Json） |

- 中心化包管理：版本声明在 [`Directory.Packages.props`](../../Directory.Packages.props)。
- **地址栏**。路径超出窗口时，在路径上滚动鼠标滚轮可查看被遮住的目录。聚焦路径按钮后，左右键逐级移动，Home 和 End 定位首尾，Enter 打开目标。超长目录名截断显示，悬停可查看完整路径。在普通文件窗口通过“上一级”或地址栏路径按钮返回祖先目录时，列表会选中通向原位置的直接子目录。目标不存在或已隐藏时不选中其他项。手动输入地址和文件选择器不自动选择子目录。云存储使用相同的按键和滚轮操作，悬停显示完整目录名。打开深层目录时自动显示路径末尾，路径不变时刷新列表会保留当前聚焦的路径按钮和滚动位置。通过路径按钮或上级按钮返回时，如果加载完成后焦点仍在发起操作的按钮上，焦点回到文件列表。已加载的列表中存在原目录时按目录引用恢复选择。
- **DataGrid**：实际使用独立的 `Avalonia.Controls.DataGrid` 包；详细信息视图按可见区域分配列宽。窗口缩放或垂直滚动条出现时，未手动调整的列按各自可压缩的空间等比例收缩，窗口加宽后恢复到默认宽度。手动设置的列宽保持不变。空间小于各列所需最小宽度时可横向滚动。
- **不引入** Jaya 原依赖：`AvaloniaUIRibbon`（不兼容 12.1）、`RestSharp`（去 UpdateService）、`Avalonia.ReactiveUI`、`Avalonia.Xaml.Behaviors`（旧 0.10 线，已弃用）。

### 2.2 应用包与桌面宿主的分工

安装后的 `RelaxKonOS.App.Explorer` 创建登录提示、主文件窗口和 `ExplorerMainView`。地址栏、标签、目录树、文件列表和图标视图、此电脑概览以及主窗口快捷键随包分发。应用通过 `IExplorerPackageWorkspace` 请求宿主建立工作区，并通过 SDK 的浏览模型契约绑定目录状态及文件命令。窗口仍由桌面 WindowManager 管理。当前窗口契约随 Explorer 1.0.1 分发，Standard 与 Developer 预装使用该版本作为最低要求。

文件访问、独立选择器、云工作区及 App Installer 的宿主归属，统一见[桌面宿主保留职责](../architecture/RelaxKonOS.DesktopHostResponsibilities.md#各应用当前的宿主接入)。

```text
ExplorerPackageApp → SDK WindowService → RemoteWindow
    └── ExplorerWorkspaceView（包内窗口编排和快捷键）
        └── ExplorerMainView（包内文件浏览界面）
    ├── NavigationBar（后退/前进/向上/刷新 + 面包屑/可编辑地址 + 当前目录筛选）
    ├── CommandBar（新建/剪切/复制/粘贴/重命名/删除 + 排序 + 查看 + 更多操作）
    ├── StatusbarView（底部：状态文本 + 加载指示）
    └── Grid（主体）
        ├── NavigationView（左：TreeView 懒加载）
        ├── GridSplitter
        └── ExplorerView（右：详细信息 / 列表 / 小图标 / 大图标 + 空视图提示）
```

工具栏参考 Windows 11 的两行结构：导航按钮采用 32px 点击区域和 8px 间距；命令按钮采用 36px 高度、40px 图标点击区域与细线图标，分隔线区分新建、编辑和视图操作。命令栏始终保持单行，按自身可用宽度调整：低于 760px 将重命名、删除收进“更多”，低于 620px 收起剪切、复制、粘贴，低于 480px 将新建、排序、查看缩成图标；所有入口保留提示文字和无障碍名称。导航栏低于 600px 使用搜索弹出框，低于 520px 将向上、刷新收进“更多”。排序与查看分别提供独立弹出面板，文件选择器复用同样的导航和视图入口。

SSH 桌面的 SFTP 文件浏览器沿用上述工具栏布局，复用 `FileBrowserToolbarStyles.axaml` 的图标与按钮样式。导航栏同样融入窗口标题区域；排序、查看和更多操作分别使用弹出菜单，搜索、侧栏与命令按钮采用相同的宽度断点。SFTP 的上传、上传文件夹、下载和属性入口保留在“更多”中，收起的编辑操作仍可从该菜单访问，启用状态跟随文件选择与忙碌状态。安装包选择器保留独立对话框布局，隐藏文件编辑按钮，只允许选择符合要求的 ZIP 包。

SSH 四种文件视图的行内重命名与新建文件夹共用名称校验。输入时状态栏提示首尾空白或无效名称，修正后清除提示。提交期间名称只读并显示重命名进度，重名时保留草稿。

SSH 新建文件夹时，长目录优先显示末尾，悬停可核对完整路径。输入无效名称时就地提示，修正后可点击创建或按普通回车。等待服务器响应时显示创建进度并阻止重复提交，重名时保留草稿并将焦点还给名称框。

SSH 文件删除确认逐项列出可选取的完整路径。普通文件提示不可撤销，文件夹提示包含目录内容，符号链接说明仅移除链接本身。多选时显示数量及中途停止的风险。默认焦点在取消按钮，Esc 取消。

SSH 文件列表按 Esc 先取消多选，保留筛选词。没有多选时按 Esc 清除筛选。长按只执行一步。重命名、框选和安装包选择器保留各自的取消行为。

SSH 文件浏览器清空筛选后优先定位仍选中的首项。没有选中项时，按路径、目录和链接类型找回筛选前的阅读位置，不自动选中文件。各标签独立保存位置，切换目录、断连或目录访问被拒后清除对应记录。

SSH 文件浏览器支持窗口内多标签：新标签复制当前目录快照，但从独立的导航历史、空选择和空筛选条件开始。切回标签时恢复该标签仍可见的选中项，即使两个标签打开同一目录也互不影响。未选择文件时，切回标签会定位到先前可见的首行或首列，不自动选中文件。目录访问被拒绝时，清除同目录标签的快照与选择；标签分别保留目录、前后导航历史、筛选、排序、隐藏文件设置与视图模式。切换使用已读取的目录快照，刷新（F5）重新查询 SFTP。刷新后仅对路径、目录类型和符号链接状态均未改变的可见条目保留选择。浏览长目录时，刷新会尽量让先前可见的首行或首列仍在视野内，不自动选中文件。原本位于列表开头时仍从头显示，方便查看新增条目。鼠标侧键和键盘浏览键沿当前标签页的历史前进或后退。编辑地址、重命名、输入文本或读取目录期间不响应这两种导航操作。剪贴板与上传下载仍属于窗口，可跨标签复制、剪切和粘贴。支持新建（Ctrl+T）、关闭（Ctrl+W）、循环切换（Ctrl+Tab / Ctrl+Shift+Tab）及全部标签下拉列表；关闭最后一个标签请求关闭窗口。目录读取或文件操作忙碌时禁止新建、切换和关闭标签，失败读取不提交新路径或历史。窄窗口缩短标签并保留关闭按钮，包选择器始终为单目录界面。

### 2.3 去插件化

Jaya 原架构通过 `ServiceLocator` 反射扫描 `Jaya.Provider.*.dll` 加载多 provider（FileSystem/Dropbox/Ftp/GoogleDrive/S3）。本次移植**去除**整个插件系统：

- 删除 4 个云 provider 项目（Dropbox/Ftp/GoogleDrive/S3）。
- `ServiceLocator` 反射加载 + `AppDomain.GetAssemblies` 扫描 → **删除**。
- `IProviderService` 接口边界 → **替换为** `IExplorerClient`（typed HttpClient，直接调 Server REST API）。
- 多账户模型（`AccountModelBase`）→ **删除**（单 provider 单宿主机，无需账户配置）。
- `ViewModelLocator.AutoWireViewModel` 反射装配 → **替换为** 宿主 `ExplorerHostWorkspace.Open` 中显式构造 ViewModel 并注入文件客户端。

---

## 3. 架构：REST（非 SignalR）

### 3.1 数据流

```text
┌───────────── Client (RelaxKonOS.Client/Apps/Explorer) ─────────────┐    ┌──────── Server (RelaxKonOS.Server/Files) ────────┐
│                                                                  │    │                                                │
│  ExplorerMainView (UserControl)                                  │    │  FileEndpoints (minimal API, [Authorize], JWT) │
│    └─ DataContext = ExplorerViewModel                            │    │    └─ GET drives/list/info/download            │
│                                                                  │    │       POST directory/rename/move/copy/upload   │
│  ExplorerViewModel                                               │    │       DELETE files                              │
│    ├─ Nodes: ObservableCollection<TreeNodeModel>（导航树）       │    │                                                │
│    ├─ Entries: ObservableCollection<FileSystemEntryDto>（网格）  │    │  IFileService                                  │
│    ├─ AddressbarPath / StatusText / IsBusy                       │    │    └─ LocalFileService (System.IO, 平台感知)    │
│    ├─ 历史栈（Back/Forward/Up）                                  │    │         = 移植自 Jaya FileSystemService         │
│    └─ 文件操作命令（NewFolder/Delete/Rename/Copy/Cut/Paste/U/D） │    │         Windows 盘符 / Linux "/" 根特殊处理     │
│                                                                  │    │         复用宿主 OS 进程身份与权限              │
│  IExplorerClient (typed HttpClient, JWT via IAuthSession)        │    │                                                │
│    └─ ExplorerClient                                             │    │                                                │
└──────────────────────────────────────────────────────────────────┘    └────────────────────────────────────────────────┘
              ↕  REST /api/v1.0/files/*  +  Shared/RelaxKonOS.Protocol/Files (DTO + FileApiRoutes)
```

### 3.2 传输选型：REST HTTP（非 SignalR）

与终端模块（SignalR 流式字节）不同，Explorer 用 **REST HTTP**：

1. **请求/响应天然契合**目录列举（一次请求返回完整 `DirectoryDto`）。
2. 与 Auth 端点同构（`Results.Ok` / `Results.Problem`），错误处理复用 `RelaxKonOsAuthException`。
3. 文件下载用 `Results.File(stream, ...)` 流式返回；上传按声明长度分派：≤ 4 MiB 走 `POST /api/v1.0/files/upload`（`multipart/form-data`），更大的走可续传的分块会话 `POST/PATCH/GET /api/v1.0/files/uploads`（体为原始字节，不是 multipart）。
4. SignalR 仅未来 watch（目录变化推送）/大文件分块流式才需要，当前不引入。

### 3.3 认证复用 IAuthSession

`IExplorerClient` 从 `IAuthSession` 取 `ServerUrl` + `Tokens.AccessToken`：

- 不 mutate `HttpClient.BaseAddress`（每个请求用 `serverUrl` 构造绝对 URI，避免共享实例并发竞态——与 `IRelaxKonOsClient` 同模式）。
- 未登录（`State != Authenticated`）调用抛 `InvalidOperationException`；`ExplorerPackageApp` 在未登录时显示提示窗。
- 所有端点 `[Authorize]`，错误统一 RFC 7807 `ProblemDetails`（错误码在 `type` URI，无 `Errors` 字典——见 Protocol.md）。

---

## 4. Server 端

### 4.1 IFileService / LocalFileService

[`RelaxKonOS.Server/Files/IFileService.cs`](../../RelaxKonOS.Server/Files/IFileService.cs) 定义接口；[`LocalFileService.cs`](../../RelaxKonOS.Server/Files/LocalFileService.cs) 实现。

- **移植自** Jaya `FileSystemService.GetDirectoryAsync` 的目录枚举逻辑（`DirectoryInfo.EnumerateDirectories` / `EnumerateFiles`）。
- **平台感知**：Windows 的 `GetDrives()` 返回盘符；Linux 仅返回 `/` 作为导航根，避免将 `/dev/shm`、`/dev/pts` 等嵌套挂载点显示为并列磁盘。`GetDirectory(null)` 在 Windows 返回盘符聚合视图，在 Linux 返回 `/` 根列举。
- **特殊位置枚举**（`GetSpecialLocations`）：跨平台枚举家目录/桌面/文档/下载/图片/音乐/视频，供 Explorer 导航窗格"主目录"组节点填充快捷入口。
  - 用 `Environment.GetFolderPath(Environment.SpecialFolder.UserProfile / Desktop / MyDocuments / MyPictures / MyMusic / MyVideos)` 跨平台获取。
  - Downloads 不在 `SpecialFolder` 枚举中 → 手动 `Path.Combine(home, "Downloads")` 拼接。
  - Linux `UserProfile` 为空时回退 `Environment.GetEnvironmentVariable("HOME")`（headless 服务进程兜底）。
  - **全部经 `Directory.Exists` 过滤**——headless Linux 上 Downloads/Pictures 等可能缺失，过滤后不返回失效快捷入口。
- **UnauthorizedAccessException 吞并**：列举时部分子目录不可访问不应导致整列失败（与 Jaya 一致）。
- **新增操作**（Jaya 原本 NotImplemented）：`CreateDirectory` / `Delete`（递归）/ `Rename` / `Move` / `Copy` / `Upload` / `OpenRead`（下载）。
- **以宿主 OS 进程身份运行**：Server 进程的权限即文件操作权限（复用宿主用户/权限，不另建 ACL——project_memory 硬约束）。复制、移动、删除、重命名和上传若被宿主 OS 拒绝，客户端才调用既有系统管理员认证窗口；认证成功后，对当前 JWT 的受影响目录授予 5 分钟（含子目录）权限并通过本地特权 helper 重试。取消或认证失败不会执行写操作。

### 4.2 FileEndpoints

[`RelaxKonOS.Server/Endpoints/FileEndpoints.cs`](../../RelaxKonOS.Server/Endpoints/FileEndpoints.cs) — 静态 `MapFileEndpoints(this IEndpointRouteBuilder)`，minimal API，全部 `RequireAuthorization()`。

错误用 `Results.Problem(detail, statusCode, title, type: "https://relaxkonos.app/problems/" + suffix)`（仿 `AuthEndpoints.cs`）。

### 4.3 REST 端点签名

路由常量见 [`FileApiRoutes`](../../Shared/RelaxKonOS.Protocol/Files/FileApiRoutes.cs)，均 `$"/api/v1.0/files/..."`。

| 方法 | 入参 | 返回 | 错误码（type suffix） |
|------|------|------|----------------------|
| `GET /files/drives` | — | `IReadOnlyList<DriveDto>` | — |
| `GET /files/special` | — | `IReadOnlyList<SpecialLocationDto>` | —（缺失项服务端 `Directory.Exists` 过滤） |
| `GET /files/list?path=` | `string? path`（空=盘符根） | `DirectoryDto` | `not-found` / `access-denied` / `invalid-path` |
| `GET /files/info?path=` | `string path` | `FileSystemEntryDto`（404 if 缺） | `not-found` / `access-denied` |
| `GET /files/download?path=` | `string path` | `Results.File(stream, contentType, fileName)` | `not-found` / `access-denied` |
| `GET /files/thumbnail?path=&maxEdge=` | `string path`、`int? maxEdge`（16–1024，缺省 256） | `Results.File(bytes, "image/jpeg")`（含 alpha 通道时 `image/png`） | `not-found` / `access-denied` / `invalid-path` / `invalid-size`(400) / `thumbnail-unsupported`(415) |
| `GET /files/content?path=` | `string path` | 原始文件字节流 | `not-found` / `access-denied` / `invalid-path` |
| `PUT /files/content?path=` | `string path` + 请求体字节流 | `FileEntryDto` | `not-found` / `access-denied` / `io-error` / `invalid-path` |
| `GET /files/properties?path=` | `string path` | `FilePropertiesDto`（404 if 缺） | `not-found` / `access-denied` / `invalid-path` |
| `PUT /files/permissions` | body `UpdateUnixPermissionsRequest`（`path`、`unixMode`、`recursive`） | `FilePropertiesDto` | `not-found` / `access-denied` / `invalid-path` / `invalid-mode` / `unsupported-operation` |

Windows/Linux 桌面端的 POSIX 权限编辑默认仅修改当前项目；目录属性提供“递归修改所有后代”复选框，勾选后将同一模式应用至目录及其所有后代，跳过符号链接。先修改后代再修改父目录；失败可能留下部分修改，不保证回滚。该能力由远端 Linux 宿主提供，Windows 宿主的权限摘要仍只读。保存被宿主拒绝且返回 `elevation-required` 时，复用系统管理员认证流程，对所选路径申请 Write 授权并重试一次；取消认证不会再次修改。修改权限位不会改变所有者，也不会绕过 Git 的所有权检查。

Linux 属性另行展示当前所有者 UID 和组 GID。System 模式提供独立的“保存所有者”，接受宿主用户名/组名或十进制 UID/GID；User 模式仅查看。`PUT /files/ownership` 接收 `UpdateUnixOwnershipRequest(path, owner, group, recursive)`，在所选路径的 Write 管理员授权后调用固定 Helper 动作，返回更新的 `FilePropertiesDto`（包含 `unixOwnerId`、`unixGroupId`，非 Linux 为 null）。未授权返回 `elevation-required`，不存在的名称返回 `invalid-ownership`；名称通过宿主 NSS 解析，不执行 shell，不修改 Git 的信任配置。

所有权默认仅修改所选项，目录可单独勾选递归。Helper 对每级目录使用固定文件描述符与授权根，拒绝所选符号链接和文件系统根，递归跳过符号链接并拒绝跨文件系统；先处理后代再处理父目录。失败可能留下部分修改，需刷新后判断。Linux 可能因 chown 清除 setuid/setgid 位，保存后以宿主重新读取的属性为准，不自动恢复这些特殊权限。客户端、Server 与 Helper 须使用同一批当前协议构建。
| `POST /files/directory?path=` | `string path` | `Results.Created(path, FileSystemEntryDto)` | `already-exists` / `access-denied` |
| `DELETE /files?path=` | `string path` | `Results.NoContent()` | `not-found` / `access-denied` / `io-error` |
| `POST /files/rename` | body `RenameRequest` | `FileSystemEntryDto` | `not-found` / `already-exists` / `access-denied` |
| `POST /files/move` | body `MoveRequest` | `FileSystemEntryDto` | `not-found` / `already-exists` / `access-denied` |
| `POST /files/copy` | body `CopyRequest` | `FileSystemEntryDto` | `not-found` / `already-exists` / `access-denied` |
| `POST /files/upload?path=` | `string path` + `IFormFile` | `Results.Created(path, FileEntryDto)` | `not-found` / `access-denied` / `io-error` |

### 4.4 Program.cs 注册

```csharp
builder.Services.AddSingleton<RelaxKonOS.Server.Files.IFileService, RelaxKonOS.Server.Files.LocalFileService>();
// ...
app.MapFileEndpoints();   // 紧随 app.MapAuthEndpoints();
```

---

## 5. Client 端

### 5.1 文件清单

```
Applications/RelaxKonOS.App.Explorer/
├── ExplorerPackageApp.cs          包入口与深链接
├── ExplorerWorkspaceView.cs       主窗口编排与快捷键
└── ExplorerMainView.axaml(.cs)     文件浏览主体、导航、标签和菜单

Client/RelaxKonOS.Client/Apps/Explorer/
├── ExplorerPickerOptions.cs       可复用远端文件选择器配置（打开文件 / 选择文件夹、多选、通配符过滤）
├── ExplorerHostWorkspace.cs        组装认证后的共享浏览器及操作服务
├── ExplorerPackageHostWorkspace.cs  授权后的 SDK 工作区入口
├── ExplorerWindowPresentation.cs   已授权的窗口动作和包创建的浏览界面
├── IExplorerClient.cs             typed HttpClient 抽象
├── ExplorerClient.cs              实现：JWT from IAuthSession，绝对 URI，ProblemDetails → RelaxKonOsAuthException
├── ViewModels/
│   └── ExplorerViewModel.cs       主 VM：合并 Jaya Explorer/Navigation/Addressbar/Toolbar/Statusbar VM；多根树 + 选中同步
├── Views/
│   └── ServerFilePickerView.axaml(.cs)  独立的服务器文件选择器
├── Dialogs/
│   ├── TextInputDialogView.axaml(.cs)   通用文本输入对话框（新建文件夹/重命名/复制/移动目标）
│   ├── TextInputDialogViewModel.cs
│   ├── ConfirmDialogView.axaml(.cs)     通用确认对话框（删除确认/About 消息）
│   ├── ConfirmDialogViewModel.cs
│   ├── OpenWithDialogView.axaml(.cs)     按扩展名筛选的“打开方式”选择器
│   ├── OpenWithDialogViewModel.cs
│   ├── FilePropertiesDialogView.axaml(.cs) 文件/目录属性与 Linux POSIX 权限编辑器
│   └── FilePropertiesDialogViewModel.cs
└── Converters/
    └── EntryConverters.cs         EntryType→图标可见性/类型名/大小友好字符串（SizeSuffix 移植自 Jaya）+ TreeNodeIconKind→emoji
```

### 5.2 ExplorerViewModel 设计

导航树节点、文件列表布局和工具栏样式位于 `Framework/RelaxKonOS.UI/FileBrowser/`，由 Explorer 和 SSH 文件浏览器共用。节点图标类型位于 `Framework/RelaxKonOS.UI/Imaging/TreeNodeIconKind.cs`。

合并 Jaya 的 5 个 VM（`ExplorerViewModel` / `NavigationViewModel` / `AddressbarViewModel` / `ToolbarViewModel` / `StatusbarViewModel`）为单一 `ExplorerViewModel`，适配 RelaxKonOS DI 约定（避免引入 Jaya 的 `ServiceLocator` / `EventAggregator` / `ViewModelLocator` 反射基础设施）。

- **导航树懒加载**：`TreeNodeModel.AddDummyChild()` 保证展开箭头显示；首次展开触发 `ExpandRequested` 回调 → `IExplorerClient.GetDirectoryAsync` → 填充子目录（与 Jaya `OnNodeExpanded` 同模式）。
- **历史栈**：`_history` + `_historyIndex` 支持 `GoBack` / `GoForward` / `GoUp`（`CanGoBack`/`CanGoForward`/`CanGoUp` 驱动命令可用性）。
- **双击行为**：目录/驱动器 → `NavigateToAsync`；文件 → `OpenEntryAsync`。先使用 `DefaultAppRegistry` 中有效的扩展名关联；未关联或关联的应用不再声明该扩展名时，回退到第一个兼容的已注册应用；没有兼容应用时给出提示。
- **打开方式与默认关联**：右键菜单提供 `Open` / `Open with...` / `Properties`。“打开方式”仅列出同时实现 `IFileOpenApplication` 且在 manifest 声明当前扩展名的应用；可将所选应用设为该扩展名的默认程序，映射即时写入注册表并持久化到当前 Workspace。
- **属性与权限**：属性对话框展示类型、大小、时间、属性和宿主 OS 权限摘要；Linux 返回 `UnixMode` 时可编辑并保存 POSIX 权限位。Windows 等不支持的平台仅展示只读属性。
- **文件操作命令**：`Open` / `OpenWithSelected` / `Properties` / `NewFolder` / `Delete` / `Rename` / `Copy` / `Cut` / `Paste` / `Move` / `Upload` / `UploadFolder` / `Download` / `About` / `Close`，均通过 `[RelayCommand]` 生成；会改变目录内容的操作后调 `RefreshAsync` 刷新视图。
- **Windows 式剪贴板与进度**：远端条目复制/剪切保存客户端会话引用，并在系统剪贴板写入应用标记；随后宿主机复制文件会替换标记。普通“粘贴”据此选择最近一次复制的来源：远端条目调用 Server 的 `Copy`/`Move`，宿主机文件/文件夹则上传；“从宿主机剪贴板粘贴”始终使用宿主机来源。桌面空白处的“粘贴”也遵循同一规则，上传至远端桌面目录。多文件、文件夹和剪贴板导入按项目顺序执行，文件管理器状态栏显示项目数进度；上传还显示已发送字节百分比。宿主机路径只在 Client 读取，绝不发送给 Server。
- **可复用远端文件选择器**：`ExplorerPickerOptions` 将同一导航和条目视图嵌入应用的模态对话框；支持单/多文件选择、扩展名通配符过滤及目录选择。Notebook 与 Code Editor 用它选择远端文件，不会绕过 `IExplorerClient` 直接访问服务端文件系统。

#### 多根导航树（参考 Windows File Explorer Navigation Pane）

`LoadRootAsync` 并发 `Task.WhenAll(GetSpecialLocationsAsync, GetDrivesAsync)` 后构造三段树：

```
Nodes
├── 🏠 主目录 (Home)              ← path=家目录，点击组节点本身=导航到家目录（右侧网格列全部子项）
│   ├── 🖥️ 桌面                   ← 静态填充（GetSpecialLocationsAsync），叶子节点不挂 ExpandRequested
│   ├── 📄 文档
│   ├── 📥 下载
│   ├── 🖼️ 图片
│   ├── 🎵 音乐
│   └── 🎬 视频
├── 💻 此电脑 (This PC)            ← isComputer=true，挂 ExpandRequested
│   ├── 💽 C:                     ← dummy child 懒加载（与原 Jaya 逻辑一致）
│   └── 💽 D:
└── 🌐 网络 (Network)             ← IsNetwork=true 占位，点击仅显示状态栏文本不导航
```

- **主目录组节点用静态填充**（不含 dummy child、不挂 `ExpandRequested`）：与 Windows 11 Home 节点行为一致——展开=精选快捷入口，点击组节点本身=导航到家目录（右侧网格列出家目录全部子项）。两套来源不重复：快捷入口是协议层枚举的固定 6 项（桌面/文档/下载/图片/音乐/视频），家目录右侧网格列出的是真实目录的全部子项。
- **此电脑节点保留盘符列表 + dummy child 懒加载**（与原 Jaya 逻辑一致）。
- **网络节点占位**：当前不实现浏览；`OnSelectedNodeChanged` 中 `value.IsNetwork` 早退仅设状态栏文本"网络浏览暂未实现"。

#### 选中同步（防循环）

在资源管理器、SSH 文件浏览器和服务器文件选择器的筛选框中，按 Enter 或 ↓ 定位首项，按 Shift+Enter 或 ↑ 定位末项。Enter 在松键时移动焦点，长按不会直接打开文件。按住回车期间如果改写筛选词，或目录刷新替换了目标条目，本次定位取消。即使刷新前后路径相同，也需重新按键。没有匹配项时，筛选框选中关键词，可直接重新输入。

文件列表获得焦点后，按 Esc 可取消多选并保留筛选词。没有多选时，按 Esc 清空筛选并留在当前目录。按住 Esc 不会连续执行两步。框选或重命名期间，Esc 优先取消当前操作。

在文件管理器中开始筛选时，各标签页分别记住当前目录的阅读位置。清空筛选后，按路径和类型找回原先可见的条目，不恢复选中状态。切换目录或会话后不沿用原位置。

每个标签页按访问次序记录目录和选中项。没有选择时，记录可见区域开头的条目。返回时按路径和类型定位到该条目所在行或列，不自动选中文件。条目被移除、类型改变或已隐藏时跳过定位。前进、后退或切回标签页后，在重新读取的可见列表中按完整路径和条目类型恢复选择，并将首个匹配项滚入视野。已移除、类型改变或被筛选隐藏的项不恢复。工具栏刷新和 F5 同时保留新列表到达前的有效选择与浏览位置，不跳回视野外的选中项，也不改变前进、后退历史。原本在列表开头时仍从首项显示，便于查看新排到前面的内容。切换会话或工作区时清除历史选择和浏览位置。文件选择对话框和缓存预览不自动恢复历史选择。

在文件浏览区使用鼠标侧键或键盘上的浏览器后退、前进键，可沿当前标签页的目录历史导航。读取失败时保留当前目录和历史位置。编辑文本、加载目录或浏览云盘时，这些按键不切换本地目录。

地址栏/前进后退/双击改变路径时，树自动展开并选中对应节点（与 Windows File Explorer 行为一致）：

- **同步点在 `NavigateToAsyncCore` 末尾**（不在 `OnAddressbarPathChanged`）——`TextBox.Text` TwoWay 绑定默认 `PropertyChanged`，每按键都触发 `OnAddressbarPathChanged`，路径还是半成品时去查找节点无意义且打断输入；同步必须在路径被服务端确认后做。
- **防循环标志 `_isSyncingTreeSelection`**：仅抑制 `SyncTreeSelectionAsync` 设 `SelectedNode` → `OnSelectedNodeChanged` → `NavigateToAsync` 这条反向边。不需要双向抑制（`OnAddressbarPathChanged` 不做同步，不会反向写 `SelectedNode`）。
- **`SyncTreeSelectionAsync` 早退**：当前 `SelectedNode.Path` 已等于目标 path 时直接返回（树点击触发导航场景的冗余查找）。
- **`FindAndExpandNodeAsync` 下钻**：先在顶层根节点与快捷入口叶子精确匹配（O(1) 命中家目录/桌面/文档等）；否则从"此电脑"下匹配的盘符节点下钻，逐级懒加载祖先——VM 内直接调 `await OnNodeExpandRequested(node)` 绕过 `IsExpanded` setter 的 fire-and-forget（setter 用 `_ = ExpandRequested?.Invoke(this)` 无法 await），加载完成后再设 `node.IsExpanded = true`（setter 检测 `_hasLoadedChildren` 已 true 不再 Invoke）。
- **失败不抛**：找不到对应节点时保持原选中，不阻塞右侧网格已展示内容（如路径存在但树未展开且懒加载失败）。
- **路径规范化辅助**（`NormalizePath` / `PathEquals` / `IsAncestorOrEqual`）：Linux 区分大小写（`Ordinal`），Windows 不区分（`OrdinalIgnoreCase`）；Linux "/" 根特殊处理（不能 trim 成空串）；非法字符 try/catch 兜底返回原值。

### 5.3 对话框回调注入

`ExplorerHostWorkspace.WireDialogs` 将宿主能力注入 VM（仿 `NotepadApp` 的 `RequestTextAsync` 模式）：

| VM 属性 | 用途 | 实现 |
|---------|------|------|
| `RequestTextInputAsync` | 新建/重命名/复制/移动目标输入 | `AppContext.ShowDialogAsync<string?>` + `TextInputDialogView` |
| `RequestConfirmAsync` | 删除确认 | `AppContext.ShowDialogAsync<bool?>` + `ConfirmDialogView` |
| `ShowMessageAsync` | About 消息 | `ConfirmDialogView`（单按钮） |
| `RequestLocalUploadFilesAsync` / `RequestLocalUploadFoldersAsync` | 上传本地文件（多选）/ 文件夹（多选） | `StorageProvider.OpenFilePickerAsync` / `OpenFolderPickerAsync`（TopLevel = MainWindow） |
| `ReadHostFileClipboardAsync` / `MarkRemoteFileCopyAsync` | 判定最近复制来源并读取宿主机文件/文件夹 | `HostFileClipboard` 平台边界：Windows OLE、macOS NSPasteboard 文件 URL、Linux 文件 URI + GNOME/KDE MIME 格式；本机读取使用 Avalonia |
| `RequestLocalSaveFileAsync` | 下载本地保存路径 | `StorageProvider.SaveFilePickerAsync` |
| `OpenFileAsync` | 根据默认关联或兼容应用打开远端文件 | `ApplicationManager.OpenFile` |
| `RequestOpenWithAsync` | 显式选择兼容应用并可保存默认关联 | `OpenWithDialogView` + `DefaultAppRegistry` |
| `ShowPropertiesAsync` | 显示文件/目录属性与可用的 Linux 权限编辑器 | `FilePropertiesDialogView` |
| `CloseAction` | 关闭 Explorer 窗口 | `WindowManager.Close(window)` |

**TopLevel 获取**：`ManagedWindow` / `RemoteWindow` 不是 `TopLevel`（桌面外壳 Canvas 内的 `TemplatedControl`），故 `StorageProvider` 用 `Application.Current.ApplicationLifetime.MainWindow`（实际 Avalonia `Window`）作为根。

### 5.4 Bootstrapper 注册

桌面 Bootstrapper 注册文件客户端和 `IExplorerPackageWorkspace` 实现。外部应用上下文只向官方 Explorer 提供该工作区。安装器注册已安装的包，桌面与开始菜单从应用目录读取其入口。

---

## 6. Protocol 层

[`Shared/RelaxKonOS.Protocol/Files/`](../../Shared/RelaxKonOS.Protocol/Files) — 零 Newtonsoft，纯 `System.Text.Json`，`sealed record` + `[property: JsonPropertyName("...")]`（camelCase，对齐 `RelaxKonOsJsonOptions.Default`）。

| 文件 | 职责 |
|------|------|
| `FileSystemEntryType.cs` | enum `File/Directory/Drive`（`JsonStringEnumConverter` camelCase） |
| `FileSystemEntryDto.cs` | 通用条目元数据：path/name/size/type/created/modified/accessed/isHidden/isSystem |
| `FileEntryDto.cs` | 文件条目（含 extension，非空 size）——用于 `DirectoryDto.Files` 列表 |
| `FilePropertiesDto.cs` / `UpdateUnixPermissionsRequest.cs` | 文件/目录属性、宿主权限摘要与 Linux POSIX 权限更新契约 |
| `DirectoryDto.cs` | 目录列举结果：目录自身元数据 + `Directories[]` + `Files[]` |
| `DriveDto.cs` | 驱动器/根挂载点：name/path/totalSize/availableFreeSpace/isReady/isBrowsable。容量以字节为单位，无法读取时为 null。 |
| `SpecialFolderKind.cs` | enum `Home/Desktop/Documents/Downloads/Pictures/Music/Videos`（camelCase 序列化，由 `RelaxKonOsJsonOptions.Default` 全局生效，无需显式 `[JsonStringEnumConverter]`） |
| `SpecialLocationDto.cs` | 特殊文件夹位置：kind/name/path（Server `GetSpecialLocations` 返回，已 `Directory.Exists` 过滤） |
| `RenameRequest.cs` / `MoveRequest.cs` / `CopyRequest.cs` | 操作请求 body |
| `FileApiRoutes.cs` | 路由常量（路径含 `/api/v1.0` 前缀，Server 注册与 Client 拼接共用；含 `Content` / `Properties` / `Permissions` 等文件读写与属性路由） |

**设计说明**：`FileEntryDto` 与 `FileSystemEntryDto` 是独立 record（非继承），因为 `FileEntryDto` 多 `Extension` 字段且 `Size` 为非空 `long`。Client 网格绑定 `FileSystemEntryDto`，`ExplorerViewModel` 在填充 `Entries` 时将 `FileEntryDto` 转为 `FileSystemEntryDto`（`Type=File`），丢弃 `Extension`（网格不展示）。

---

## 7. 后续

- **Ribbon**（Phase 6）：引 `AvaloniaControls.Ribbon.Flowery`（Avalonia 11.3+/net8+ 兼容 fork），移植 `RibbonView.axaml`。
- **网络节点浏览**：当前"网络"节点为占位，点击仅显示状态栏文本。后续接入 SMB/SSH 网络共享浏览（Server 端需扩展 `IFileService` 支持非本地路径）。
- **统一图标库**：当前导航树与条目网格均用 emoji，跨平台渲染差异（Windows Segoe UI Emoji / Linux Noto Color Emoji）。后续引 `Material.Icons.Avalonia`（或同类矢量图标库）统一替换全部图标，届时与 Ribbon 一起做（避免半 emoji 半矢量的中间态）。
- **预览/详情面板**：移植 Jaya `PreviewView` / `DetailsView`（图片/文本预览、文件属性详情）。
- **更多视图**：后续可增加 Tiles/Content 和缩略图；详细信息、列表、小图标、大图标已实现。
- **权限提升**：危险操作（如删除系统目录）委托宿主 OS（Linux: sudo / Windows: UAC、RunAs）——project_memory 硬约束。
- **目录 watch**：SignalR Hub 推送目录变化（`FileSystemWatcher` → Hub → Client 刷新）。
- **大文件流式**：分块上传/断点续传，设计与实现规格见 [`RelaxKonOS.FileUpload.Design.md`](../architecture/RelaxKonOS.FileUpload.Design.md)。已实现：声明长度 ≤ 4 MiB 的文件仍走单发 `multipart/form-data`；更大的走分块会话（`POST/PATCH/GET /api/v1.0/files/uploads`），只发送尚未确认的字节，失败/重启后从服务端权威偏移继续。上传通道使用独立的 `HttpClient`（不缓冲正文、整请求无超时、由 60 秒分片停滞看门狗负责），因此不再受客户端整包缓冲、整请求超时与服务端请求体上限的三重限制。反向代理需要放宽 `/api/v1.0/files/uploads` 前缀的请求体与超时，见 [`deployment/README.md`](../../deployment/README.md)。
- **配置持久化**：Jaya `PaneConfigModel` / `ToolbarConfigModel` / `ApplicationConfigModel` 本地保存（保留 Newtonsoft 序列化）。
- **快速访问**：Windows File Explorer 的"快速访问"（Quick Access）需要持久化最近访问记录 + 用户固定项，当前"主目录"组节点仅枚举标准特殊位置，不含最近访问；后续接入。

---

## 8. AI Agent 规则

实现/修改 Explorer 时必须遵守：

1. **所有文件 IO 必须经 `IExplorerClient` → REST API**。客户端不得直接访问本地文件系统（上传/下载的本地源/目标除外，走 `StorageProvider`）。Server 端 IO 只在 `LocalFileService` 内。
2. **复用宿主 OS 权限，不另建 ACL**（project_memory 硬约束）。Server 以进程身份执行 `System.IO`，权限不足返回 `access-denied`（403）。当前不做 sudo/UAC 提升。
3. **JWT 复用 `IAuthSession`**：`IExplorerClient` 不持有独立凭据；未登录时由应用包显示提示窗。
4. **错误统一 RFC 7807**：Server `Results.Problem(..., type: "https://relaxkonos.app/problems/" + suffix)`；Client `ExplorerClient` 解析 `ProblemDetails` 抛 `RelaxKonOsAuthException`，VM catch 后写 `StatusText`。
5. **路由常量共用 `FileApiRoutes`**：Server 注册与 Client 拼接 URL 必须用同一常量，禁止硬编码字符串。
6. **DTO 用 `sealed record` + `[property: JsonPropertyName]`**（Protocol 约定），线协议用 `System.Text.Json`（`RelaxKonOsJsonOptions.Default`）。Jaya 配置模型（如未来引入 `PaneConfigModel`）保留 Newtonsoft，但不进入线协议。
7. **移植 Jaya 文件保留原始版权头**（`// Copyright (c) Rubal Walia...`），不删改；新增文件用 RelaxKonOS 自己的版权头。Jaya 归属见 [`THIRD_PARTY_NOTICES.md`](../../THIRD_PARTY_NOTICES.md)。
8. **不引入 Jaya 的 `ServiceLocator` / `ViewModelLocator` / `EventAggregator` 反射基础设施**。新代码用 RelaxKonOS DI（`Microsoft.Extensions.DependencyInjection`）+ `CommunityToolkit.Mvvm`（`[ObservableProperty]` / `[RelayCommand]`）。
9. **对话框走 `AppContext.ShowDialogAsync`**（与 Notepad 同模式），不直接创建 Avalonia `Window`。本地文件选择走 `StorageProvider`（TopLevel = `MainWindow`）。
10. **编译验证**：`dotnet build RelaxKonOS.sln -c Debug` 必须 0 错误（NU1903 Microsoft.OpenApi 与 CS0169 TerminalSession._disposed 为既有警告，非本模块引入）。
11. **特殊位置枚举必须经 `Directory.Exists` 过滤**，禁止返回失效快捷入口；`GetSpecialLocations` 在 Linux 下必须 `HOME` 环境变量兜底（`Environment.SpecialFolder.UserProfile` 在 headless 服务进程可能为空）。Downloads 不在 `SpecialFolder` 枚举中需手动 `Path.Combine(home, "Downloads")` 拼接。
12. **导航树选中同步必须防循环**：用 `_isSyncingTreeSelection` 标志仅抑制 `SyncTreeSelectionAsync → OnSelectedNodeChanged → NavigateToAsync` 反向边；同步点在 `NavigateToAsyncCore` 末尾（路径服务端确认后），不在 `OnAddressbarPathChanged`（每按键触发，路径半成品无意义）。`FindAndExpandNodeAsync` 下钻时直接 `await OnNodeExpandRequested(node)` 绕过 `IsExpanded` setter 的 fire-and-forget。
13. **路径比较跨平台**：用 `OperatingSystem.IsLinux()` 区分大小写敏感性（Linux `Ordinal` / Windows `OrdinalIgnoreCase`）；`NormalizePath` 对 Linux "/" 根特殊处理（不能 trim 成空串），对非法字符 try/catch 兜底返回原值。

### 视图与框选（2026-10-03）

普通文件浏览器和 SSH 文件浏览器均提供详细信息、列表、小图标、大图标四种视图。切换视图保留所选条目，文件菜单、键盘操作和选择状态共用；普通文件浏览器继续支持行内重命名、剪切淡化和文件拖放。

大图标采用统一尺寸的网格项，图标居中，文件名使用完整标签宽度居中显示，最多两行并截断超长名称。所有视图均可按名称、修改时间、类型和大小排序；非详细信息视图隐藏元数据列，但保留工具栏中的排序字段与降序选项。

「此电脑」的驱动器条目显示服务器上对应文件系统的「可用空间 / 总空间」。详细信息视图在「大小」列显示，列表和图标视图在驱动器名称下方显示。无法读取的容量显示为「—」。

列表视图按 Windows 文件资源管理器的方向排列：先从上到下填满当前列，再向右换列；窗口高度变化时重新排列，内容超出宽度时横向滚动。框选靠近左右边缘时支持横向自动滚动。

从条目区域的空白处按住左键拖动可框选，选择框与条目相交即选中；Ctrl / Shift 框选追加现有选择，普通空白点击清空选择。拖至上下边缘自动滚动；Escape 取消正在进行的框选并恢复原选择。列标题、滚动条、重命名编辑器和条目本身不启动框选。单选文件选择器限制选择数量为一。

普通浏览器“设为默认视图”同时保存 `ViewMode`（Details=0、List=1、SmallIcons=2、LargeIcons=3）；设置契约 schemaVersion=3，直接采用当前格式，不解析旧版本设置。SSH 视图模式在当前窗口内保留。

详细信息视图只显示整行选择背景，不额外绘制整行或单元格焦点轮廓；点击和框选激活的单元格焦点/当前状态均隐藏轮廓；列标题仍支持排序和拖动调整宽度。普通与 SSH 浏览器共用此样式，行内重命名保留文本输入焦点。

Folder-tab overflow is decided against the row width before scroll arrows are added. Widening the window removes the arrows once the tabs fit again; arrow enabled states follow the actual scroll position and extent.

The new-tab (+) button follows the last folder tab inside the scrolling row. Tab sizing reserves its space; selecting the last tab brings the button into view.


## 文件列表缓存

“更多”菜单提供默认关闭的“缓存文件列表”。开启后，访问已浏览过的目录或此电脑会先显示内存快照并后台读取新列表；迟到响应不能覆盖后来打开的位置，也不能打断重命名或正在执行的文件操作。窗口独立保存最多 64 个目录、合计 50,000 项，快照最长有效 5 分钟。只缓存目录元数据，不保存文件内容或授权凭据。

刷新（F5）绕过快照并清理缓存；文件修改及后台操作完成后清理快照。读取被拒绝后撤下缓存条目，网络失败保留缓存并提示更新失败。关闭选项或窗口时清空缓存。选项属于窗口级策略，切换标签不会改变它；通过“设为默认视图”可保存给当前用户的 Workspace。

默认视图的 schemaVersion=3 文档由 `Workspace\Explorer` 的 `(Default)` 值统一提供；应用设置 API 和注册表字段编辑都使用同一版本与同一存储，不读取旧 schemaVersion=2 文档。注册表可直接修改 `FileListCacheEnabled` 及其余视图选项。

SSH 文件浏览器也在“更多”提供独立的窗口级缓存开关，默认关闭；同样限制容量、有效期和异步更新，连接身份变化、窗口关闭、显式刷新和文件操作后清理缓存。


## 压缩与解压缩

文件/目录右键菜单“压缩为…”可选择 ZIP、TAR、TAR.GZ；单个 ZIP/TAR/TAR.GZ/TGZ 文件提供“解压到新文件夹”。两者都在当前远端目录创建结果，使用共享操作中心显示当前文件进度和取消，完成后刷新目录。目标重名只允许保留两者或跳过，不覆盖原内容。当前不支持加密包、RAR/7z 或合并解压到已有目录。协议、资源限制和权限边界见 [压缩与解压缩设计](RelaxKonOS.Explorer.Archives.md)。


## 云存储授权入口

分片上传绑定连接所有者、连接 ID 与修订号。重新保存连接即使设置相同也会产生新修订，旧上传不能恢复。提供方正常轮换 OAuth 令牌保留原修订。删除连接或改变设置会请求取消旧发布，但已到达远端的数据无法保证回滚。重新上传前先核对远端文件。

服务器启用 `cloud-storage` 模块且当前用户能访问该模块时，Explorer 显示「云存储」。新增连接时，百度网盘默认使用设备码授权，不再要求普通用户输入应用密钥或 refresh token。管理员先展开“管理员：配置网盘授权应用”，配置 AppKey 和 SecretKey。服务器校验管理员角色，保存会替换全局配置并使待处理授权失效。密钥为只写字段，不会回显，留空不能用于保留旧值。高级手动凭据入口仍可用于受控配置。

- 百度：客户端展示用户设备码，并打开官方 HTTPS 验证页；服务器轮询并保管令牌。设备码不要发送给其他人。
- 授权面板显示等待、到期、拒绝和失败状态。取消或关闭会停止本地流程，并尽力取消服务端会话；断网时由服务端会话有效期兜底。
- 默认只读，写入需明确勾选。授权成功创建新连接并加载云文件根目录，不会自动替换既有连接。
- 客户端只允许官方 HTTPS 授权站点，不展示原始授权异常或令牌。缺少应用配置时先联系服务器管理员。

Android 的授权和云文件功能边界以 [Android 云授权文档](../../Client/RelaxKonOS.Client.Android/docs/features/CloudAuthorization.md) 为准；桌面云浏览能力不代表 Android 已具备相同的浏览和传输实现。

### 桌面云文件操作

- 使用「上传文件夹」选取 Server 上的目录。下载云端目录时选取 Server 上的目标父目录，任务会创建同名子目录并复制内容，包含空目录。
- 上传遇到同名文件时，可在操作中心选择替换、保留两份或跳过。替换受服务商的写权限和条件限制。
- 在同一连接内移动文件或目录时，先选中条目并点击「剪切」，再打开目标目录点击「粘贴」。移动遇到同名目标会失败。
- 删除需要再次点击确认。删除目录时会一并删除其内容。发生部分失败时，刷新源和目标目录核对实际结果。

### 添加 Cloudflare R2 连接

在 Cloudflare 控制台打开 R2 对象存储，记下目标桶名，并在「管理 API 令牌」中为该桶创建凭据。仅浏览和下载时选择「对象只读」。需要写操作时选择「对象读写」，并在 Explorer 中勾选「允许写入（包括替换、移动和删除）」。[Cloudflare R2 认证与权限](https://developers.cloudflare.com/r2/api/tokens/)

在桌面 Explorer 中打开「云存储」→「添加连接」，将协议选为「S3 兼容存储」，然后填写以下字段。

| 字段 | 填写内容 |
| --- | --- |
| 名称 | 自定显示名称，例如 `R2 备份`。 |
| HTTPS 端点 | 复制 Cloudflare 为该桶所在管辖区域提供的 S3 API 端点。默认端点格式为 `https://<账户 ID>.r2.cloudflarestorage.com`。桶名单独填在「存储桶」。 |
| 签名区域 | `auto`。 |
| 存储桶 | 填写 R2 控制台显示的实际桶名，例如 `my-backup-bucket`。 |
| 键前缀（可选） | 留空从桶根目录浏览。填写 `backups/` 可将连接的浏览根目录限定到该前缀。 |
| 用户名或访问密钥 ID | 填写 Cloudflare 提供的「访问密钥 ID」。 |
| 密码或访问密钥 | 填写 Cloudflare 提供的「机密访问密钥」。 |
| 会话令牌（可选） | 使用常规 R2 S3 凭据时留空。只有单独签发了临时 S3 凭据时，才填写随临时密钥一起签发的 Session Token。Cloudflare 的 API「令牌值」无需填入此表单。 |

保存后，选择新连接即可浏览。若连接失败，检查端点的管辖区域、桶名及令牌授权范围是否一致。[Cloudflare R2 S3 配置](https://developers.cloudflare.com/r2/get-started/s3/)

### 授权部署与断开连接

客户端取消只终止当前授权会话；从 RelaxKonOS 断开/删除连接只移除本地保存的连接凭据，不等同于撤销 百度账号端授予应用的权限。需要彻底撤销时，用户应进入相应提供商账号的应用授权管理页面手动移除该应用。
