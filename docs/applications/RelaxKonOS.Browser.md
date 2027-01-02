# RelaxKonOS Browser 模块设计

> 官方基础应用 Remote Browser 在客户端打开网页，服务端按用户保存书签、历史和浏览器偏好。

## 安装与更新

桌面发行版从官方应用目录提供 Browser。Developer 配置将其列为交互安装项，最低版本为 1.0.11。Standard 与 Minimal 均未列为离线预装项。可在 **应用安装程序 → 官方应用** 中安装、更新、修复或卸载。

Browser 安装后可在未连接服务器时打开登录提示。连接并登录后，应用通过 SDK 获取浏览器数据，调用绑定到启动时的服务端会话。桌面请求发送、刷新重试与接收响应时再次核对登录、设备、用户、工作区和连接地址。观察端不会发送写入、导出和恢复请求。收到 401 后可以刷新令牌，只有 GET 请求允许自动重试。错误体缺少或错误声明状态时以 HTTP 状态为准。参见[桌面验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#workspace-recovery-1129)。

### 重新激活与会话失效

浏览器窗口重新激活时按原会话读取偏好、书签及历史首页，并按当前网址核对星标。分页从新首页继续，保留地址栏草稿、筛选条件和标签页。后发的刷新或已保存的设置会使旧响应失效。窗口保持前台时，其他设备的变更不保证即时显示。

设置页在打开保存选择器前和提交恢复前复制 `.rkbookmarks` 文件内容，检查完整封装、`browser.bookmarks` 域和零撤销水位。Server 负责认证和合并。[双客户端验证记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#browser-envelope-1128)。

登录失效时关闭原窗口和网页表面。设置保存、文件选择器返回、打开文件流和恢复提交都要核对窗口存续与控制权。应用在写入或截断前复核访问权，无法撤销系统文件选择器自身的副作用或已经发出的写入。卸载授权码在显示时检查控制权，窗口每 500 毫秒复核一次。失效后隐藏并关闭授权框。关闭时的撤销是否成功以服务器响应为准，关闭窗口本身不证明授权已撤销。

## 定位与边界

RemoteBrowser 只负责网页导航、展示以及书签、历史和主页等浏览器功能。

- 网页请求由运行 Client 的设备直接发出；Server 不代理网页流量。
- 浏览器不创建、更新或停止 SSH 隧道，也不会在导航到 `localhost` 或 `127.0.0.1` 时自动转发。此类地址按用户输入直接加载。
- 本机 SSH 隧道由独立的 [Port Forwarding](./RelaxKonOS.PortForwarding.md) 应用显式管理；其设置和活动隧道不参与同步。
- Server 仅保存书签、历史和 `BrowserSettings`，所有浏览器 API 都以 JWT `sub` 隔离用户数据。每次请求按令牌角色和当前工作区会话同时授权。观察端能读取同一用户的设置、书签和历史。修改、删除、清空、备份和恢复均要求当前控制端。注销后旧会话不再可读。

## 客户端

`RelaxKonOS.App.Browser` 的 SDK 入口 `BrowserPackageApp` 创建 `BrowserViewModel` 和 `BrowserMainView`。视图通过委托调用 `NativeWebView` 的后退、前进、刷新和停止方法。

`Avalonia.Controls.WebView` 随 Browser 官方归档发布，由安装后的 Browser 加载。桌面宿主提供共享 Avalonia、CommunityToolkit.Mvvm 和浏览器数据 SDK。窗口命令类型由宿主加载，验证时需使用包含这一共享规则的桌面宿主。

本地浏览器数据通过客户端统一数据根目录配置：Windows WebView2 使用 `ClientDataPaths.Root/browser`，Linux GTK/WPE 的数据与缓存分别使用该目录和其 `cache` 子目录。macOS WKWebView 不支持任意目录覆盖，使用非持久数据存储，因此内嵌网页的 Cookie 等状态不跨客户端重启保留。Windows 下已验证环境参数配置，Linux/macOS 尚未实机验收；此项不改变服务端书签、历史和偏好的持久化责任。完整目录边界见[开发者模式的数据目录说明](../development/RelaxKonOS.DeveloperMode.md#profile-与结果)。

导航流程为：地址栏输入经 `NormalizeAddress` 归一化（域名补 `https://`、`localhost:port` 补 `http://`、搜索词转为搜索 URL）后，更新当前标签状态并通过 `ViewNavigateRequested` 请求 View 导航。导航完成后，浏览器异步记录历史并更新书签状态。

支持的功能：

- Chrome 风格的水平标签栏、单行导航栏、圆角自适应地址框、书签星标和三点菜单；
- 独立标签的导航状态、创建/切换/关闭；`Ctrl+T` 新建，`Ctrl+W` 关闭当前标签，`Ctrl+Tab` 和 `Ctrl+Shift+Tab` 前后循环切换，`Ctrl+L` 聚焦地址栏；关闭最后一个标签后保留空白新标签页；
- 导航、后退、前进、刷新、停止、主页和地址栏搜索；
- 书签新增、删除、清空与侧边栏导航；
- 历史记录、删除、清空与侧边栏导航；
- Workspace 同步的主页和链接打开位置偏好。

## 服务端与协议

`BrowserEndpoints` 提供以下受 JWT 保护的端点：

| Method | Route | 用途 |
| --- | --- | --- |
| GET / PUT | `/api/v1.0/browser/settings` | 读取或保存 `BrowserSettings` |
| GET / POST | `/api/v1.0/browser/bookmarks` | 分页查询和新增当前用户书签 |
| POST | `/api/v1.0/browser/bookmarks/lookup` | 当前账号精确查询，观察端可读 |
| POST | `/api/v1.0/browser/bookmarks/removal/review` | 核对当前账号全部书签数量，获取两分钟有效的计划 |
| POST | `/api/v1.0/browser/bookmarks/removal/apply` | 确认并删除本次评审中的书签集合 |
| GET | `/api/v1.0/browser/bookmarks/removal/receipts/{planId}` | 当前控制端查询本账号、本工作区的清空回执 |
| POST | `/api/v1.0/browser/bookmarks/uninstall/review` | 为下一次平台卸载评审本账号书签 |
| POST | `/api/v1.0/browser/bookmarks/uninstall/authorize` | 复核书签和控制权，签发一次性卸载授权 |
| POST | `/api/v1.0/browser/bookmarks/uninstall/revoke` | 原控制会话提交 `{"authorizationId":"…"}`，成功返回 204 |
| DELETE | `/api/v1.0/browser/bookmarks/{id}` | 删除单个书签 |
| GET / POST | `/api/v1.0/browser/history` | 分页读取或记录访问 |
| POST | `/api/v1.0/browser/history/removal/review` | 评审当前账号的全部历史 |
| POST | `/api/v1.0/browser/history/removal/apply` | 确认评审时的历史集合并删除 |
| GET | `/api/v1.0/browser/history/removal/receipts/{planId}` | 核对已提交的历史删除回执 |
| POST | `/api/v1.0/browser/history/uninstall/review` | 仅供卸载使用的历史评审 |
| POST | `/api/v1.0/browser/history/uninstall/authorize` | 确认本账号的历史删除范围并签发一次性授权 |
| POST | `/api/v1.0/browser/history/uninstall/revoke` | 原控制会话撤销待交接授权 |
| DELETE | `/api/v1.0/browser/history/{id}` | 删除单条历史 |

`BrowserSettingsDto` 包含 `HomePage`、`LinkOpenTarget` 和必填的 `HistoryEnabled`，通过 `WorkspaceConfigurationRegistry.BrowserPath` 保存到配置注册表。默认记录访问。关闭后前台和后台标签都停止提交，服务端拒绝其他会话的新访问写入。先前记录仍可单独清空。此开关仅管理 RelaxKonOS 历史，宿主浏览器和 WebView 的缓存与 Cookie 由各自引擎管理。

### 清空历史记录

控制端在历史菜单选择清空后，确认框会显示当前账号的总条数，包含尚未加载的页面。评审有效期为两分钟，重启服务或切换会话会使其失效。再次访问同一网址也会改变评审内容，需要重新确认。关闭历史记录后仍可清除之前的访问。书签备份不含历史，删除后无法通过书签恢复。

提交时只接受 `browser.history`。服务器在写事务内核对全部记录和控制权，并同步写入回执。响应中断时，桌面端用计划号查询结果，仍无法确定时可在当前窗口的历史菜单选择“核对清空结果”。确认成功后重新加载列表，保留提交后新增的访问。此入口仅用于在线清空，不签发卸载授权。

### 卸载时删除本账号的历史

Browser 1.0.11 的历史侧栏菜单提供“卸载时删除历史记录…”。确认总数后，窗口会显示本机卸载参数、计划号和到期时间。授权码默认隐藏，需主动勾选显示。保持窗口打开直到服务停止，提前关闭会请求撤销。

在原控制会话请求 `history/uninstall/review`，确认总数与目标后向 `history/uninstall/authorize` 提交原始 `review` 和 `confirmedDataId` 为 `browser.history`。把短期 `authorizationId` 交给[本机卸载脚本](../../deployment/README.md#随卸载删除当前账号的浏览历史)。在线清空的证明、书签授权和历史卸载授权互不通用。

撤销时向 `history/uninstall/revoke` 提交只包含 `authorizationId` 的请求体。签发新授权会替代同一账号尚未交接的历史授权。正常停服后才可执行。重复访问、失去控制权或到期均会阻止删除。保留平台数据时，重装后可用历史评审的计划号查询回执。书签和历史同时选择时须分别核对结果。

[系统版桌面授权验收](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)使用 Windows 原生窗口和隔离测试账号。Windows 系统版选 `-ExerciseHistoryDesktopOnly`，Linux 系统版选 `--history-desktop`。该场景只授权删除历史，并在重装后按 ID 核对原书签和历史回执。测试用 SDK 直接写入保留示例域名，不加载网页。

### 清空书签后核对结果

评审和执行必须由同一控制会话完成。使用评审中的 `uplan-` 加 32 位小写十六进制计划号查询结果。查询要求当前控制权，允许同一账号和工作区重新登录后核对。无记录、其他账号或其他工作区返回 404，观察端返回 403。查询不缓存。未查到记录不能证明先前请求一定没有提交，不应自动重发。

SQLite 将删除及成功回执写入同一事务。回执表只保存计划号、用户、工作区和数量，不保存标题、网址、评审证明或内容摘要。回执随平台数据清空，不进入书签备份。开发用内存仓储的回执仅在当前进程可用。

### 独立书签恢复

书签恢复只接受撤销水位为零的定义包。即使密钥、主体与宿主匹配，携带非零撤销水位的包也会在写入前被拒绝。见[恢复与清理验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#definition-watermark-1125)。

Browser 1.0.11 的设置页可导出或选择本地 `.rkbookmarks` 文件。导出仅包含书签标题及不含用户信息的 HTTP(S) 网址。恢复前完整验证密文和归属，再用一个事务按网址补入缺失项，保留已有标题。历史、会话、Cookie 和授权不会导出。备份上限为 10,000 条和 4 MiB，超限拒绝整包。导出前应清理含敏感查询参数的书签。

由宿主管理员独立保管以下 Server 配置，置于平台清空范围之外。不要将密钥写入配置、请求或版本库。

- `BusinessRecovery:HostId` 为宿主独占的稳定 UUID。
- `BusinessRecovery:Subjects:<Linux 或 Windows>:<UID 或 SID>` 下的 `Username` 为规范系统用户名，`SubjectId` 为该账号独占的稳定 UUID，`KeyFile` 为单独保管的 32 字节随机二进制密钥文件绝对路径。同一主体 UUID 不能绑定到多个账号。更换账号或重用 UID 时重新分配绑定。
- 使用受保护目录中的规范绝对路径。拒绝路径重解析、符号链接和多硬链接。Server 固定目录及文件句柄读取密钥，管理员须防止其他账号写入目录。Linux 文件归 Server 有效 UID，权限为 0400 或 0600。Windows 文件所有者与允许访问的主体限于 SYSTEM、Administrators 和运行 Server 的个人账号或服务 SID。系统版为 NT SERVICE\RelaxKonOSServer 授予读取权限，不能向共享的 LocalService、Users 或 Everyone 授权。检查继承的 ACE。
- 服务器拒绝全零密钥，也不会补建丢失的密钥。清空重装后，管理员重新提供原绑定与原密钥，用户重新登录并手动选择原备份。恢复失败不修改现有收藏。

浏览器的 22 个端点固定请求开始时的用户、工作区、设备、会话和应用身份，返回前再次授权，响应禁止缓存。读写偏好及据此决定是否记录历史时，工作区还须与登录绑定一致。书签增删改、历史写入及删除、偏好写入均在内存锁或注册表缓存锁内修改前、SQLite 写入后提交前复核控制权。未授权的缓存写入不进入待持久化队列，也不通知订阅者。书签导出返回前和恢复提交前均须重新确认控制权及当前恢复绑定。SQLite 恢复即使已经分批写入，末次校验失败也会回滚全部批次。提交完成后的撤权会阻止返回数据，无法撤销已提交的写入。详见[验收 1055](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#browser-1055)。

### 在平台卸载时删除本账号书签

评审、签发和撤销均禁止查询参数，成功响应要求 `Cache-Control: no-store` 和 `Referrer-Policy: no-referrer`。授权码只放在撤销请求正文中，不写入 URL 或诊断日志。

桌面端 Browser 1.0.11 在书签侧栏的列表菜单中提供“卸载时删除书签…”。先核对全账号数量并确认，再在限时窗口查看书签回执查询号和本地到期时间。授权码默认隐藏，需勾选后才显示。应用不会主动写入剪贴板。按目标系统将授权码传给本机卸载脚本，保持窗口打开直到停服。

停服前关闭窗口会请求撤销，过期自动关闭。未能确认撤销结果时暂停卸载，待授权过期后重新评审。若已停服，先核对卸载回执。生成授权、显示授权码和关闭窗口都不会调用立即清空。此窗口不代为运行安装引擎。

默认卸载保留书签。若还要移除[受管 Nginx 程序](RelaxKonOS.WebServerManager.Design.md#显式删除受管程序时保留站点)，另行显式选择该组件。组件回执核实通过后才执行书签删除，组件回执不能代替书签回执。

停服后，SQLite 在同一事务中删除书签、写入按账号与工作区查询的回执并消费授权。回执写入冲突时事务回滚。重新启动 Server 会废弃原授权，核对原书签和旧回执后应重新评审。可运行 Server 测试的 `--p5-uninstall-only`，用两个账号核对事务回滚、原回执保留和旧授权失效。

使用 SQLite 的 Server 支持把本账号的删除操作交给[卸载脚本](../../deployment/README.md#bookmark-uninstall)。当前控制端先请求 `uninstall/review`，核对 `dataId`、数量与到期时间。确认后向 `uninstall/authorize` 提交原始 `review` 和 `confirmedDataId` 值 `browser.bookmarks`。响应给出 `planId`、`authorizationId`、`count` 和 `expiresAt`。用 `planId` 查询书签回执，平台卸载另有独立计划号。立即清空和卸载评审的证明不可互用。重新签发会替换同账号待用授权，撤销成功返回 204，重复撤销返回 404。不要记录授权标识或证明。

授权只在原账号、工作区、设备、登录会话、控制权和书签集合仍有效时交接。期限取评审两分钟、令牌有效期和控制租约的最早截止点。正常停服前可以撤销，异常退出不能交接，Core 重新启动会清空未用授权。授权过期或书签变化时请重新评审。没有授权或仍有其他用户的书签时，平台清空会被拒绝。需要清空时，各用户先在控制端备份需要保留的书签并确认备份可用，再明确删除各自的书签。导出备份不会自动授权删除，清除历史也不会移除书签。

迁往另一台主机时使用[离线转交](../platform/RelaxKonOS.BusinessTransfer.md)。接收方用自己的绑定和密钥生成普通书签备份，再从设置页恢复。

集合读取采用 `offset` + `limit` 的单页数组：默认 100、最大 500，非正 limit 归一为 1，负 offset 归一为 0。列表只允许单值分页参数。当前页星标通过 `FindBookmarkAsync` 将完整网址放入 lookup 请求体，未命中返回空值。旧列表网址参数返回 400。书签、历史与非空主页只接收不含用户信息的有效 HTTP(S) 地址，上限 8192 字符。网址中的查询参数仍可能含敏感值，避免记录请求体。见[跨进程验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#browser-lookup-1149)。右侧栏默认关闭，打开后按需追加页面；本地新增、删除、历史记录写入后重新加载首屏，异步过期页不会覆盖新状态。完整契约见 [Protocol](../architecture/RelaxKonOS.Protocol.md)。

## 界面与平台行为

布局参考 [Chrome 标签管理](https://support.google.com/chrome/answer/2391819) 与 [工具栏](https://support.google.com/chrome/answer/14835450)：标签位于顶部，新建按钮跟随标签；后退/前进、刷新/停止、主页、地址框和菜单位于同一行。所有颜色继续使用系统主题 token，中/英/日文资源齐全。

各标签在内存中分别保留未提交的地址。切换标签、页面重定向和加载完成时保留正在输入的内容（包括已清空的地址），按 Esc 恢复当前标签的实际网址。关闭标签会丢弃该标签的输入。

新标签页提供地址栏聚焦入口，不自动联网。地址栏没有固定 700px 最小宽度；侧栏宽度最多占内容区 45%。HTTPS 标记仅反映 URL 协议，不能代替证书验证；不再向所有 URL 显示固定锁形图标。

Windows/macOS 的每个有网页内容的标签按需创建独立 `NativeWebView`，切换仅改变可见性并保留导航状态；关闭标签移除其原生 surface。窗口关闭、失活、拖动、菜单打开和设置对话框显示时按生命周期隐藏/释放 surface。Linux 保留系统浏览器委托模式，切换标签不会再次启动宿主浏览器；未提供 Linux 内嵌网页或浏览器进程管理。

验证入口：`RelaxKonOS.ApplicationLayout.Tests --browser-only` 覆盖标签状态、分页、三种语言、两种主题和 1100/640/480px 三种宽度，并生成真实 Avalonia 布局截图。原生适配器的网页导航和平台资源释放仍需 Windows/macOS 实机验收。

当前实施状态见 [优化进度台账](../architecture/RelaxKonOS.CodebaseOptimization.Design.md)。

## 维护规则

1. 保持网页渲染和网络访问在 Client；不得将浏览器变为 Server HTTP 代理。
2. 浏览器不得依赖 `IPortForwardingService`，也不得因导航自动创建隧道。
3. SDK 的 `IBrowserData` 提供浏览器数据和偏好 API。卸载授权使用 `ReviewBookmarkUninstallAsync`、`AuthorizeBookmarkUninstallAsync` 与 `RevokeBookmarkUninstallAsync`，均要求当前控制会话。
4. 书签和历史操作必须按当前 JWT 用户隔离。

### 2026-10-07：图标对齐与收藏/历史面板

所有浏览器图标按钮显式设置水平和垂直内容居中；更多、书签/历史、关闭与分类下拉采用矢量图形，摆脱文字图标的字体基线差异。回归检查直接比较图形与按钮的实际中心位置。

面板参考 [Chrome 侧面板](https://support.google.com/chrome/answer/13156494) 的分类切换方式，移到内容区右侧。顶部显示当前分类、下拉切换及关闭入口；书签使用站点图标、标题和域名双行布局，完整 URL 保留在提示和复制操作中。历史记录按本地日期显示今天/昨天/日期标题，行内显示访问时间、标题与域名。

条目支持单击打开、在新标签页打开、复制完整链接、删除；清空整个列表收纳到列表管理菜单。继续使用原来的有界分页和加载更多，数量明确表示已加载条目。历史标题随增删替换维护日期边界，保持来源 DTO 与持久化模型不变；没有新增文件夹或搜索功能契约。所有弹出菜单显示时统一隐藏原生网页 surface，关闭后恢复当前标签可见性。

验证包括图标实际中心、菜单条目 DataContext、新标签/复制/删除动作、日期分组边界、3 语言 × 2 主题 × 3 宽度以及原有地址解析回归。面板图见 [亮色书签](../development/optimization-evidence/Browser-Bookmarks-Light-1100.png)、[亮色历史](../development/optimization-evidence/Browser-History-Light-1100.png) 和 [暗色窄窗口历史](../development/optimization-evidence/Browser-History-Dark-640.png)。截图使用 fixture 数据，不包含真实用户书签或历史。

Browser tabs keep the site icon on the left and the close button on the right while titles fit. At icon-only widths the selected tab exposes its close button. Tab styles remain attached to the header when it moves into window chrome, and resizing keeps the selected tab visible.

## 清空书签与卸载

[系统版隔离验收](../../deployment/README.md#在隔离环境验收组件和业务数据卸载)在 Windows 使用 `-ExerciseBookmarkDesktopOnly`，在 Linux 使用 `--bookmark-desktop`。覆盖桌面 SDK、浏览器确认命令、授权窗口默认隐藏与主动撤销、重新签发和重装后的回执读取。测试只使用虚拟机临时账号的书签，不访问网页。

当前控制端先核对账号下的全部书签，确认框显示总数，包含尚未加载的分页。确认后按原计划提交 `browser.bookmarks`。服务器在同一个写事务中复核全量内容修订、会话授权和有效期，只处理当前账号的书签。历史、其他账号和独立备份均保留。单条删除仍按书签编号和当前账号执行。

计划在两分钟后或服务重启后失效。标题修改、增删书签、更换登录会话都会使原确认失效。若网络中断导致响应丢失，桌面端按原计划号查询一次结果，查询失败时可在当前窗口书签菜单选择“核对清空结果”。窗口只在内存保留待查询的计划号和数量，关闭后不保留。确认成功后重新读取当前列表，显示其他会话后来新增的书签。拒绝后先刷新列表再决定是否重新评审。需要保留书签可在确认前导出独立加密备份。

如果准备清空整个平台，可先在浏览器内单独确认上述业务数据操作。卸载入口不会代替其他账号作出确认。任一账号仍有书签或历史记录都会阻止平台清空，保留数据卸载仍可用。
