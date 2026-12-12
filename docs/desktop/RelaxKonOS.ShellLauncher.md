# RelaxKonOS 桌面 Shell 与启动器设计

> 当前实现：内置 Windows-like、macOS-like、Ubuntu-like 布局及外部桌面包。接口以 `Framework/RelaxKonOS.Shell/ShellContracts.cs` 为准，当前 Shell API 为 1.3。

## 1. 职责与边界

Shell 渲染桌面、启动器、任务栏/Dock、菜单栏及布局相关弹层，提供应用启动、窗口切换和桌面文件操作入口。应用生命周期归 `ApplicationManager`，窗口、焦点、层级和模态链归 `IWindowManager`，桌面状态由客户端领域服务投影。Shell 不替换宿主操作系统的桌面。

| 组件 | 职责 |
|---|---|
| `MainWindow` | 宿主窗口、连接栏、全屏、系统操作层与退出 |
| `ShellCatalog` | 内置与外置描述器、包发现、可用性和工厂 |
| `ShellRuntime` | 串行切换、生命周期、窗口重新挂载、故障回退 |
| `IDesktopShell` | 描述器、根视图、初始化/激活/停用/释放 |
| `ShellPresentationContext` | 状态、受控操作、覆盖层、承载面与本地化 |
| `ShellStateStore` | 客户端发布的只读状态投影与变化通知 |
| `IShellActions` | 通过稳定应用/窗口/桌面项 ID 请求操作 |

### 启动器搜索与键盘

外置桌面从 `ShellDesktopState.Clock` 和 `DateText` 读取宿主按服务器时区、语言和用户格式生成的显示文本。服务器时间不可用时沿用宿主的占位提示。Windows 11 示例按窗口宽度为时钟预留固定空间，日期截断时可悬停查看全文。

宿主通过 `ShellDesktopState.ConnectionUser` 提供当前 SSH 或服务端连接的用户名。Windows 11 示例在开始菜单页脚显示该名称，名称过长时可悬停查看全文。未提供名称时隐藏账户标识。

Windows 11 示例的开始菜单按任务栏顺序显示已固定且仍在应用目录中的应用，沿用目录中的状态提示和打开操作。在开始菜单或任务栏更改固定状态会同步更新两处。没有可见的固定应用时直接显示快捷操作。

内置 Windows、macOS、Ubuntu 布局和 Windows 11 示例使用 `LauncherInteraction.Search` 对可见应用排序。应用名称或 ID 完全匹配时优先，其次按名称前缀、名称包含、ID 包含和描述包含排列。同组保持目录顺序，清空搜索恢复搜索前的列表和顺序。

内置 Windows、macOS 和 Ubuntu 启动器默认打开全部应用。搜索框旁的「已固定」按任务栏或 Dock 顺序显示当前目录中的固定应用，选择「全部应用」返回。输入关键词始终搜索整个可见目录。没有可见的固定应用时隐藏切换入口并返回全部应用。

内置工作区桌面和 Windows 11 示例启用「仅显示已就绪应用」时，若搜索仅命中因未就绪而隐藏的应用，启动器说明筛选原因并提供「配置桌面显示项目」入口。打开设置不会自动更改筛选条件。应用就绪后，当前搜索直接显示匹配结果。SSH 桌面不显示工作区设置入口。

外置桌面通过 `ShellDesktopState.IsWorkspaceDesktop` 区分工作区和 SSH 会话。SSH 桌面隐藏粘贴、打开桌面文件夹和配置桌面显示的入口，不绑定相关桌面快捷键。内置 macOS 和 Ubuntu 的 Dock 在 SSH 会话下隐藏任务管理器，保留文件、终端和设置。Windows 11 示例仅在可配置且搜索无结果时调用 `IShellActions.HasReadinessFilteredMatches(query)`。宿主按当前连接兼容范围与启动器搜索规则返回是否命中被隐藏的应用，不向示例提供隐藏应用列表。

创建结果列表时调用一次 `LauncherInteraction.Attach`，传入搜索框、结果控件、滚动区和应用按钮的样式类。搜索框按 ↓ 进入首项，方向键按当前布局移动，首行按 ↑ 返回搜索框。Home 和 End 定位到首尾，焦点移动时滚动到目标。输入新查询后滚动区回到顶部。搜索框有查询时按 Enter 启动首项。

任务栏和 Dock 用短标记表示运行，用加长的强调色标记表示激活。第二个短标记表示该应用有多个窗口，最小化的窗口也计入其中。外置桌面通过 `ShellTaskbarEntry.WindowCount` 获取窗口数。

应用对话框不单独计入窗口数。对话框获得焦点时，所属应用保持激活标记。切到其他应用后，仍有对话框等待处理的后台应用显示中等长度的警示色标记（`ShellTaskbarEntry.NeedsAttention`）。切回应用或关闭最后一个对话框会清除提示。

同一应用有多个窗口时，macOS、Ubuntu、Windows 11 示例及关闭缩略图的 Windows 布局在点击或按 Enter 时显示窗口列表。启用缩略图的内置 Windows 布局保留预览条。右键菜单同时提供窗口列表和固定操作。有一个窗口时可直接选择“关闭窗口”，有多个窗口时从该子菜单按标题选择目标。没有运行窗口时隐藏关闭操作。外置 Shell 通过 `IShellActions.GetTaskbarWindows(appId)` 在打开菜单时读取非模态窗口的 ID、标题与活动状态，选择后调用 `ActivateWindow`，关闭时调用 `CloseWindow`，保留应用的未保存确认流程。宿主恢复最小化窗口并忽略已经关闭的目标。

按住 Ctrl（或 Meta）配合方向键、Home、End 可移动桌面图标焦点并保留选区。按 Ctrl+空格切换焦点图标的选中状态。复制和剪切使用已选文件，焦点落在其他图标上不会改变操作对象。没有选中文件时不写入剪贴板。工作区桌面按 Ctrl+V 或 Meta+V 时，仅选中一个文件夹则粘贴到该文件夹，其他情况粘贴到桌面。文件夹右键菜单的粘贴仍以该文件夹为目标。

单击桌面图标后，按住 Shift 点击另一图标，选中两者及中间的所有图标。Shift 配合方向键、Home 或 End 使用同一起点，按图标排列顺序连续选择。反向移动可缩小选区，越过起点后向另一侧扩展。单独按方向键移动到另一图标时恢复单选。macOS 桌面按从右向左的列顺序选择。

聚焦多窗口应用后，在内置 Windows、macOS 或 Windows 11 示例的底部任务栏或 Dock 按 ↑，在 Ubuntu 左侧 Dock 按 →，可打开窗口列表。列表优先聚焦活动窗口，打开列表时不切换窗口。内置 Windows 启用缩略图时优先打开预览条。

内置 Windows 开启缩略图后，聚焦正在运行的应用并按 ↑ 打开预览条。多窗口分组也可按 Enter 或空格打开。优先聚焦活动窗口，左右方向键和 Home、End 在窗口之间切换，Tab 在预览和关闭按钮间循环。按 Enter 激活选中的缩略图，按 Esc 返回任务栏。键盘浏览期间，鼠标移出预览区域不会触发延时关闭。

`LauncherInteraction.EnableHorizontalWheel(strip, step)` 将纵向滚轮输入换算为横向位移，保留触控板的横向手势。横向任务栏与 Dock 每格移动 48 DIP。桌面图标每格移动一列，Windows、Ubuntu 和 Windows 11 示例使用 102 DIP，macOS 从右向左排列，使用 −102 DIP。应用过多时保持启动器入口可见，Ubuntu 将固定快捷方式和窗口分组放在同一个纵向滚动区。

## 2. 窗口承载与切换

Shell 通过 `IShellSurfaceRegistry` 登记 `ShellSurfaces`：普通窗口 `WindowHost`、全屏窗口 `FullScreenWindowHost`、Shell 覆盖层 `ShellOverlayHost` 和桌面输入背景 `InputBackdrop`。工作区变化交给客户端协调窗口边界；任务栏和 Dock 不得遮挡最大化窗口。

切换流程由 `ShellRuntime` 串行执行：解析候选、初始化和验证承载面，保存原承载面，停用当前 Shell，挂载候选并激活。失败时恢复原承载与当前桌面；候选初始化、停用或释放的异常不得导致应用窗口丢失。切换迁移现有窗口视觉对象，不重新启动应用或重置 WindowManager。

桌面图标、运行应用、窗口组和本地化由同一状态适配层提供。桌面名称采用主题解析后的前景色；有图片图标时优先使用图片，没有图片时再使用 `IconGlyph`。窗口概览与系统对话框复用宿主协调器和 WindowManager。

焦点位于任务栏或 Dock 的应用按钮时，横向布局用左右键、纵向布局用上下键移动焦点。Home 和 End 定位到首尾应用并滚动到可见区域。移动焦点不会切换窗口，按 Enter 或空格执行按钮操作。

Windows 与 Windows 11 示例通过任务栏的任务视图进入窗口概览，macOS 布局通过「窗口」菜单进入。Ubuntu 布局点击「活动」查看窗口，概览不可用时切换应用列表。Dock 底部的应用入口始终直接打开或收起列表。

## 3. 偏好与设备可用性

当前选择位于 `WorkspacePreferencesDto.DesktopExperience.Shell`，使用 `ShellSelectionDto`。内置选择仅保存 `shellId`；外置选择包含包 ID 和版本。设备本地解析由 `ShellPreferenceStore` 维护，内置实现版本不属于外置包元数据。

跨设备同步的是用户选择意图。外置包在当前设备不可用时，本机使用内置默认桌面并展示原因，保留服务端选择；只有用户主动选择才更新 Workspace 偏好。不保留旧顶层字段、旧 ID 映射或双格式解析。

系统风格与 Shell 布局分别存储，切换布局不隐式修改全局系统风格。见 [系统风格](RelaxKonOS.SystemStyle.md) 和 [设置](RelaxKonOS.Settings.md)。

## 4. 外部包

外部 Shell 使用 `.roapp`，通过应用安装器安装到版本化包目录。清单、路径、包类型、权限模型、Shell API 和能力组合由安装器与目录校验；仅在选择该 Shell 后加载程序集。Workspace 偏好不能指定任意 DLL/资源 URL，也不触发登录时自动下载和执行。

外部 Shell 仅使用公开 Shell 契约，不取得客户端服务容器、认证令牌、任意文件或网络能力。包制作、示例、运行时限制和卸载行为见 [外部桌面包](RelaxKonOS.ExternalShellPackages.md)。

## 5. 验证边界

| 场景 | 验收预期 |
|---|---|
| 切换三种内置布局 | 桌面、启动器和运行应用栏随布局改变 |
| 多窗口、最小化窗口和模态链 | 窗口数量、内容、焦点和遮罩关系保持 |
| 最大化、全屏、不同位置的常驻栏 | 受管窗口遵守工作区与系统层级 |
| 外部包缺失、初始化失败或被卸载 | 保留选择意图，当前桌面可用，现有窗口存活 |
| 语言、配色与系统风格变化 | 标签、图片图标和控件即时更新 |
| 高 DPI、窄窗口、拖放与自动隐藏 | 按目标平台实测，不由构建结果推定 |

窗口预览、真实像素与资源生命周期的自动检查及人工验收范围见 [桌面实现](RelaxKonOS.Desktop.md)。包验证见外部包文档。本文不把尚未执行的跨平台人工检查记为通过。
