# RelaxKonOS 桌面外壳与模态对话框设计文档

> 本文档定义 RelaxKonOS 登录成功后的桌面外壳交互层：宿主窗口（`MainWindow`）的窗口控制与 mstsc 风格连接栏，以及 Framework 层的可复用模态对话框机制（`ModalDialog` / `ShowDialogAsync`）。
>
> - 桌面图标、快捷方式、框选与风格细则见 [`桌面交互`](RelaxKonOS.DesktopInteraction.md)
> - 登录流程与认证会话见 [`RelaxKonOS.Login.md`](../platform/RelaxKonOS.Login.md)
> - 架构原则见 [`RelaxKonOS.Architecture.md`](../architecture/RelaxKonOS.Architecture.md)
> - 项目结构与当前进度见 [`文档总览`](../README.md)

---

## 1. 模块定位

登录成功后，`App.axaml.cs` 把桌面 `MainWindow`（顶层 Avalonia `Window`，`WindowDecorations=None`）显示给用户。`MainWindow` 内部承载由 `ShellRuntime` 激活的 `IDesktopShell`（每个 Shell 提供自己的桌面、启动器、任务栏/Dock 与 `WindowManager` surface）。

完整的 launcher 契约、可回滚切换和扩展包边界见 [`RelaxKonOS.ShellLauncher.md`](./RelaxKonOS.ShellLauncher.md)；本文档覆盖宿主窗口控制与模态机制。

| 能力 | 层 | 说明 |
|---|---|---|
| 宿主窗口控制 | `Client`（`MainWindow`） | 标题栏拖动、8 向 resize、最小化/最大化/关闭、全屏切换 |
| mstsc 连接栏 | `Client`（`MainWindow` + `DesktopShellViewModel`） | 全屏/固定/自动隐藏、连接信息、关闭连接 = 登出 |
| Launcher runtime | `Client` + `RelaxKonOS.Shell` | `IDesktopShell` 切换、窗口重挂载、受控外部 Shell 包；不替换宿主 OS shell |
| 模态对话框 | `Framework`（`WindowManager` + `App.SDK`） | `ModalDialog<TResult>` / `ShowDialogAsync` / `ModalBlocker`，可复用、可嵌套 |

设计目标：

- **宿主窗口**模拟原生 OS 窗口（mstsc 全屏体验）：自绘标题栏 + 系统控制按钮，进入全屏隐藏标题栏，连接栏仿 mstsc 顶部条。
- **模态对话框是真正的受管窗口**（`ManagedWindow`），可移动、可 resize，只屏蔽其直接 owner，其它窗口保持可交互；支持嵌套与任意结果类型。

---

## 2. 宿主窗口控制（MainWindow）

### 宿主界面现代化（2026-10-04）

宿主标题栏采用抬升表面与底部分隔线，连接栏沿用自动隐藏、固定与拖动行为，增加系统风格阴影。启动遮罩保持不透明，以遮住尚未恢复的桌面；中央卡片使用品牌图标、状态标题、辅助说明和进度条建立信息层次。所有颜色、圆角与阴影复用现有动态资源，随配色和系统风格切换。

连接信息卡片以次级颜色显示字段名，服务器、用户与工作区值支持换行。卡片顶部偏移使用 `HostTitleBarMargin`，跟随系统风格的标题栏高度，不再固定为 42px。连接栏中的状态标记使用成功语义色。

验收时检查：最小宿主尺寸 800×520、长服务器/用户/工作区名称、三种内置系统风格、浅色/深色、100%/150%/200% 缩放，以及加载、全屏、固定和断开连接状态。构建成功仅确认编译，不代表这些人工视觉检查已完成。

桌面默认壁纸为客户端内置的山间湖泊照片（`builtin:alpine-lake`）；另提供海岸波浪（`builtin:ocean-waves`）和沙丘光影（`builtin:desert-dunes`）。三张 JPEG 随客户端作为 Avalonia 资源打包，离线解析且使用等比填充。

服务端偏好只保存 `wallpaperKey`，选择内置照片或原有渐变背景都不上传或下载壁纸图片。空设置或无法识别的内置标识回到默认照片，已明确选择的渐变背景保持原样；自选图片仍使用 Workspace 图片上传与同步流程，下载期间使用默认照片作为回退背景。图片作者、来源与许可见 [`Assets/Wallpapers/README.md`](../../Client/RelaxKonOS.Client/Assets/Wallpapers/README.md)。

设置的壁纸区域只显示标题、浏览图片按钮和可随可用宽度自动换行的缩略图网格，不显示逐项文字名称或内置资源、默认图片、上传同步方式的说明；选中项以强调色边框和高亮背景标示，名称保留在悬停提示与无障碍标签中。

### 2.1 标题栏与系统控制

进入桌面时，宿主先显示不透明的主题背景、居中的 RelaxKonOS Logo、产品名、动态进度条及本地化加载提示。加载画面完成首轮布局和渲染后才开始初始化 Shell；工作区偏好、窗口宿主和桌面状态恢复完成后隐藏加载层，再显示首次设置对话框。加载层覆盖整个桌面内容区，避免空宿主或尚未恢复完成的桌面透出灰色背景。

`MainWindow.axaml` 设 `WindowDecorations="None"` + `WindowState="Maximized"` + `MinWidth=800 MinHeight=520`，自绘：

- **标题栏**（`WindowTitleBar`，高 `WindowTitleBarHeight`）：`PointerPressed` → `BeginMoveDrag`（仅 `WindowState == Normal` 时）。
  桌面内容区在它下方，预留高度取自派生键 `HostTitleBarMargin`，与栏高同源；全屏时两者一起归零。
- **系统按钮**（`Button.window-control`，`WindowControlWidth × WindowTitleBarHeight`，Windows-like `46 × 42`）：
  - 最小化 → `WindowState = Minimized`
  - 最大化/还原 → 切换 `Normal`/`Maximized`；按钮上同时挂两枚记号，画哪一枚、读屏念哪个动作名都由窗口状态决定
  - 关闭（`window-close`，红底）→ 执行登出并关闭（见 §2.3）

> 三枚记号是 `WindowCaptionMarks` 生成的宿主几何，记号盒由 `WindowCaptionGlyphSize` 决定，与受管应用窗口的标题栏按钮是同一批图形、
> 同一条 1px 描边——理由与平台度量见[系统风格 §4.3](RelaxKonOS.SystemStyle.md)。本文档此前记作「Segoe MDL2 Assets 字形
> `E921`/`E922`/`E923`/`E8BB`」，但代码实际画的是 `U+2212` / `U+2750` / `U+00D7` 三个标准字符（`U+2750` 在本机 374 个字体里只有 7 个有，
> 多数机器上由字体回退绘制），文档与实现并不一致，已按实现更正。

### 2.2 8 向 resize

`MainWindow` 周围放 8 个透明命中区（4 边 + 4 角），`Tag` 标记方向：

```text
[NW][──North──][NE]
[│                 │]
[W     桌面内容    E]
[│                 │]
[SW][──South──][SE]
```

`Resize_OnPointerPressed` 把 `Tag`（`West`/`East`/`North`/`South`/`NorthWest`/`NorthEast`/`SouthWest`/`SouthEast`）解析为 Avalonia `WindowEdge`，仅 `WindowState == Normal` 时 `BeginResizeDrag(edge, e)`。`MinWidth/MinHeight` 防止桌面内容过度压缩。

> 这是**宿主 Avalonia Window** 的 resize，与 `WindowManager` 内部 `RemoteWindow` 的 8 向 resize（`ComputeResize`）是两套独立机制：前者管整个桌面窗口的边框，后者管桌面内每个应用窗口。

桌面内的应用窗口最大化后，可以按住标题栏空白处拖动还原。水平或垂直移动达到 6 DIP 时，窗口恢复原尺寸，指针在标题栏上的横向比例保持不变，移动范围仍受工作区约束。拖动结束后，最小化再打开会保留落点。标题栏按钮、可聚焦的应用控件和全屏窗口不触发拖动还原。

窗口最大化、全屏或左右排列时，外框和标题栏使用直角并关闭窗口阴影，避免桌面壁纸露出或阴影覆盖相邻内容。恢复浮动后沿用当前系统风格的圆角和阴影偏好。

右击应用标题栏或按 Alt+空格，从窗口菜单选择「靠左排列」或「靠右排列」。分别操作两个应用即可并排查看。每个窗口占工作区的一半，切换左右不会丢失首次排列前的位置和尺寸。选「还原」可回到原布局，手动调整大小会解除排列。拖动已排列的窗口达到 6 DIP 时，窗口按排列前的尺寸回到指针下方。排列后再最大化，拖动标题栏也可直接回到浮动尺寸。若使用菜单「还原」，则先回到排列状态，再次还原才回到原布局。

工作区调整后，已排列的窗口会跟随可用区域，包括暂时最小化的窗口。半屏无法满足最小尺寸时，解除排列并保持标题栏可达，禁用两侧命令。全屏、模态对话框、不可调整大小或不允许最大化的窗口隐藏排列命令。宿主通过 `WindowCaptionLabels.Apply` 同步提供两侧命令的本地化名称。

### 2.3 mstsc 风格连接栏

连接栏（`ConnectionBar`）与标题栏同处顶层，居中悬浮顶部（宽 520、高 `WindowTitleBarHeight`，下圆角 7，阴影）：

```text
[ 服务器信息 ][│][ 固定/已固定 ][   预留    ][ 全屏/退出全屏 ][│][ 关闭连接 ]
```

| 控件 | 行为 |
|---|---|
| 服务器信息按钮 | 点击切换 `ConnectionInfo` 面板（服务器/用户/工作区，绑定 `IAuthSession`） |
| 固定 / 已固定 | `_isPinned` 切换；固定时停止自动隐藏计时器 |
| 全屏 / 退出全屏 | `_isFullScreen` 切换 `WindowState.FullScreen`；进全屏隐藏标题栏；未固定时 2s 后自动隐藏连接栏 |
| 关闭连接 | `DisconnectAsync()` → `IAuthSession.LogoutAsync()` → `Close()` |

中间 `StackPanel` 预留未来动作位（剪贴板、显示设置、会话操作等）。

桌面空白处的“粘贴”（或先点击空白处再按 `Ctrl+V`）根据最近一次文件复制来源操作：RelaxKonOS 内部复制的远端条目使用远端复制/移动接口，宿主机系统剪贴板里的文件或文件夹上传到当前远端桌面目录。文件夹递归上传与文件管理器共用上传规划规则。

**自动隐藏行为**（mstsc 仿生）：

- 进全屏且未固定 → `DispatcherTimer`（2s）到点隐藏 `ConnectionBar` + `ConnectionInfo`
- 鼠标移到顶部（`Y <= 6`）→ 停止计时器并重新显示连接栏（`Root_OnPointerMoved`）
- 鼠标进入连接栏 → 停止计时器；离开 → 重新排程隐藏
- `DispatcherTimer` 单次触发：首次 tick 内 `Stop()`（Avalonia 无 `AutoReset`）

**连接信息绑定**（`DesktopShellViewModel`）：

```text
ConnectionServer    ← IAuthSession.ServerUrl                （未连接时 "未连接"）
ConnectionUser      ← IAuthSession.CurrentUser.Username
ConnectionWorkspace ← IAuthSession.CurrentWorkspace.Name
```

### 2.4 关闭连接 = 登出

```text
用户点"关闭连接"或标题栏"关闭"
    → DisconnectAsync()
        → IAuthSession.LogoutAsync()   // 吊销 RefreshToken，状态回 Unauthenticated
        → MainWindow.Close()
        → MainWindow.Closed → desktop.Shutdown()   // 进程退出
```

> 这是登录会话与桌面外壳的衔接点：连接栏把"断开远程连接"映射为 `IAuthSession.LogoutAsync`，与 [`RelaxKonOS.Login.md`](../platform/RelaxKonOS.Login.md) §7 的登出路径一致。当前阶段断开即退出进程（不回 `LoginWindow`），未来可改为回登录窗。

---

## 3. 模态对话框系统（Framework）

### 3.1 设计目标

应用需要弹"输入框""选择文件""确认"等模态对话。RelaxKonOS 的模态对话框设计为**真正的受管窗口**：

- 对话框是一个 `ManagedWindow`（由 `WindowManager.Create` 创建），可移动、可 resize，与普通应用窗口共用同一套 z-order / 焦点逻辑。
- **只屏蔽其直接 owner**：通过一个跟随 owner 的半透明遮罩（`ModalBlocker`）盖住 owner，owner 之外其它窗口仍可交互。
- **桌面级模态**：没有应用 owner 的桌面外壳流程使用 `ShowShellDialogAsync`；遮罩覆盖整个桌面窗口宿主，且对话框仍是受管窗口。
- **系统级模态**：安全敏感流程使用 `ShowSystemDialogAsync`；它位于全屏宿主层，遮罩包含任务栏在内的整个桌面，阻止所有其他桌面交互。
- **可嵌套**：对话框可以再弹自己的子对话框（owner = 该对话框窗口）。
- **任意结果类型**：`ModalDialog<TResult>`，`await` 返回 `TResult?`；取消/关闭返回 `default`。
- **自动清理**：owner 关闭/最小化、对话框关闭、Esc/取消按钮，都触发 session 取消并移除遮罩。

### 3.2 核心类型（`Framework/RelaxKonOS.WindowManager/`）

```text
ModalDialog<TResult>        对话框句柄：Owner / Result(Task<TResult?>) / Close(result) / Cancel()
                            ShowDialogAsync<TChild>(...) 打开子模态（owner = 本对话框窗口）
ModalBlocker : Border       半透明遮罩（#3D000000），ApplyBounds 跟随 owner
ModalSession<TResult>      owner + dialogWindow + blocker + dialog，实现 IModalSession
IWindowManager.ShowDialogAsync<TResult>(owner, title, contentFactory)
AppContext.ShowDialogAsync<TResult>(owner, title, contentFactory)   // 应用入口
IWindowManager.ShowShellDialogAsync<TResult>(title, contentFactory) // 桌面外壳入口
IWindowManager.ShowSystemDialogAsync<TResult>(title, contentFactory) // 安全敏感的全桌面入口
```

### 3.3 ShowDialogAsync 流程

```text
WindowManager.ShowDialogAsync<TResult>(owner, title, contentFactory)
    │
    Create WindowCreateOptions(ownerAppId = owner.OwnerAppId, CanResize = true,
                              CanMinimize = false, CanMaximize = false)   → 受管对话框窗口
    │
    new ModalBlocker(owner); blocker.ApplyBounds(owner.Bounds)
    blocker.ZIndex = dialogWindow.View.ZIndex - 1   // 遮罩在 owner 之上、对话框之下
    blocker.PointerPressed → Focus(owner)            // 点遮罩 = 点 owner → 激活最顶层模态（见 §3.9）
    _host.Children.Add(blocker)
    │
    new ModalSession(owner, dialogWindow, blocker, dialog) → _modalSessions
    │
    dialog.Result.ContinueWith → Dispatcher.UIThread.Post(CloseModalSession)
    │
    return dialog.Result   // 调用方 await
```

`CloseModalSession`：从 `_modalSessions` 移除 → 从 host 移除 blocker → 若对话框窗口仍开则 `Close(dialogWindow)`。

对话框窗口尺寸由 owner 推算：居中于 owner，宽 320–460、高 220–320（不超出 owner）。

### 3.4 遮罩跟随 owner

owner 拖动/resize 时，`WindowManager` 调 `UpdateDialogs(owner)` 对该 owner 的每个 session 重新 `blocker.ApplyBounds(owner.Info.Bounds)`，遮罩始终贴合 owner。`SetHostBounds`（宿主区域变化）也会同步更新所有 session 的 blocker 边界。

```text
owner 拖动/Resize ──→ OnDrag/OnResize ──→ UpdateDialogs(owner) ──→ blocker.ApplyBounds(owner.Bounds)
宿主区域变化     ──→ SetHostBounds     ──→ 遍历 _modalSessions ──→ blocker.ApplyBounds(owner.Bounds)
```

### 3.5 自动取消场景

| 触发 | 行为 |
|---|---|
| 对话框调 `dialog.Close(result)` | `TaskCompletionSource.TrySetResult(result)` → session 关闭 |
| 对话框调 `dialog.Cancel()` / Esc / 取消按钮 | 经 `CanCancelAsync` 守卫；允许后 `TrySetResult(default)`，返回默认结果 |
| owner 被 `Close()` | `Close` 遍历 `_modalSessions` 取消相关 session |
| owner 被 `Minimize()` | 最小化前取消该 owner 的 session（避免遮罩悬空） |
| owner 在请求到达前已关闭（例如 handler 先 await 网络探测，其间用户关掉工作区窗口） | 不创建窗口与遮罩，直接返回 `default`；不得抛异常 |
| 对话框标题栏关闭 / Alt+F4 | 同样请求取消守卫，拒绝时窗口和结果保持未完成 |

`ModalDialog<TResult>.CanCancelAsync` 可冻结忙碌关闭或异步确认放弃草稿；重复取消请求只进行一次检查。成功 `Close(result)` 不经过取消守卫。owner 的关闭、最小化及宿主销毁继续强制结束所属模态，避免留下失去 owner 的窗口。请求到达时 owner 已经不在桌面上（典型来源：`async void` 点击处理器先 await 了 SSH/网络操作，期间用户关掉工作区窗口）按取消处理——不建窗、不建遮罩、返回 `default`，不得抛异常，否则异常会从该处理器逃逸并终止进程。业务编辑器可复用客户端 `DraftDialogGuard`，确认窗口作为编辑器的子模态，取消确认返回原编辑器。

### 3.6 嵌套模态

`ModalDialog<TResult>.ShowDialogAsync<TChild>(title, contentFactory)` 把**本对话框窗口**作为子对话框的 owner 调 `WindowManager.ShowDialogAsync`，形成栈式嵌套。每层各自有 owner + blocker + session，互不干扰。

### 3.7 应用接入

应用通过 `AppContext.ShowDialogAsync<TResult>(owner, title, contentFactory)` 打开对话框，`contentFactory` 收到一个 `ModalDialog<TResult>`，用其 `Close`/`Cancel` 构造 ViewModel 的回调：

```csharp
var result = await context.ShowDialogAsync<string>(window, "选择要打开的文件", dialog =>
    new FilePickerView { DataContext = new FilePickerViewModel(dialog.Close, dialog.Cancel) });
```

### 3.8 内置示例（Notepad）

| 入口 | 对话框 | 结果 |
|---|---|---|
| Notepad → Insert text... | `NotepadInsertDialogView` | string（追加到正文） |
|   └─ 从子对话框添加... | `NotepadInsertDialogView`（嵌套，owner = 父对话框窗口） | string（拼到父输入框） |
| Notepad → Open... | `FilePickerView`（"选择文件"模式） | 文件路径 string → `File.ReadAllTextAsync` |

`FilePickerViewModel` 用本地 `Directory.Enumerate*` 列目录，选中文件后 `dialog.Close(fullPath)`；返回路径后 Notepad 读取文件内容。这同时验证了"模态对话框返回任意类型结果"与"应用通过对话框获取输入"两条路径。

### 3.9 模态链激活与层级（Z-order）

激活逻辑保证：**点击模态链上的任意窗口（或盖在 owner 上的遮罩）都激活该链最顶层的模态对话框，并把整条链一起抬到最上层。** 焦点/激活态永远交给链的叶子对话框，根 owner 与中间对话框保持被遮罩、不可交互。

- **链的构成**（`BuildModalChain`）：从被点击窗口出发，先向上经 `GetModalOwner` 找到根 owner（没有任何 modal session 把它当作 `DialogWindow` 的窗口），再向下经 `GetTopmostModal` 走到最顶层模态对话框。例如 `A → B(modal) → C(modal)`，点击 A/B/C 任一，链都是 `[A, B, C]`；点击叶子 C 也是 `[A, B, C]`。
- **激活目标**：链的叶子（最顶层模态）。`Focus` 把 `IsFocused`/`IsActive`/`SetActive` 只设给叶子，根 owner 与中间对话框不被激活。
- **层级抬升**：沿链自底向上依次递增 `_zCounter`，每个窗口之后紧跟其遮罩 `GetBlockerFor(w)`，保证 `owner < blocker < dialog` 的相对顺序，且整条链高于桌面其它窗口。抬升 `[A,B,C]` 后 Z 顺序为 `A < blocker₁ < B < blocker₂ < C`，其余窗口（含并存的其它模态链，如另一激活的模态 D）全部落在 A 之下。
- **遮罩点击转发**：`ModalBlocker.PointerPressed` 调 `Focus(owner)`——点击被屏蔽的 owner 区域等价于点击其模态链，从而激活最顶层对话框。遮罩事件标记 `Handled`，不冒泡到宿主。

> **仅模态子窗口才传递激活**：普通（非模态）子窗口不创建 modal session、不遮罩 owner、不阻塞 owner。此时点击 owner 激活 owner、点击子窗口激活子窗口，二者互不传递（`BuildModalChain` 对非模态窗口返回单元素链）。

**两场景对照**：

| 场景 | 窗口关系 | 点击 A/B/C 的结果 | 激活后层级 |
|---|---|---|---|
| 1 | A→B(modal)→C(modal)，另有激活的模态 D | 都激活 C | C 最高；B 次之（高于 A）；A 高于除 C 外所有窗口（含 D）；D 落到 A 之下 |
| 2 | A→B(modal)，另有激活的模态 C | 都激活 B | B 最高；A 高于除 B 外所有窗口（含 C）；C 落到 A 之下 |

---

## 4. 关键文件清单

| 文件 | 职责 |
|---|---|
| `Client/RelaxKonOS.Client/Views/MainWindow.axaml`(+`.cs`) | 宿主窗口：标题栏、8 向 resize 命中区、连接栏、连接信息面板、全屏/固定/自动隐藏、关闭 = 登出 |
| `Client/RelaxKonOS.Client/ViewModels/Shell/DesktopShellViewModel.cs` | `ConnectionServer/User/Workspace` 绑定 `IAuthSession` |
| `Framework/RelaxKonOS.WindowManager/ModalDialog.cs` | `ModalDialog<TResult>` / `ModalBlocker` / `ModalSession` / `IModalSession` |
| `Framework/RelaxKonOS.WindowManager/WindowManager.cs` | `ShowDialogAsync` / `CloseModalSession` / `UpdateDialogs` / `Focus`（模态链激活与层级抬升）/ `BuildModalChain` / `GetBlockerFor` / `GetModalOwner` |
| `Framework/RelaxKonOS.WindowManager/IWindowManager.cs` | `ShowDialogAsync` 接口契约 |
| `Framework/RelaxKonOS.App.SDK/AppContext.cs` | `ShowDialogAsync` 应用入口 |
| `Applications/RelaxKonOS.App.Notepad/NotepadApp.cs` | SDK 所属窗口对话框、草稿确认和宿主文件选择器 |
| `Client/RelaxKonOS.Client/Apps/FilePickerView.axaml`(+`.cs`) + `FilePickerViewModel.cs` + `FilePickerEntry.cs` | 文件选择对话框（"选择文件"模式） |

---

## 5. AI Agent 理解规则

实现/修改桌面外壳与模态对话框时必须遵守：

**必须**：

- 模态对话框必须是**真正的受管窗口**（`WindowManager.Create`），不要用 Avalonia 顶层 `Window.ShowDialog` 绕开 WindowManager。
- `ShowDialogAsync` 的遮罩只盖 owner；owner 拖动/resize/宿主区域变化时必须 `UpdateDialogs` / `SetHostBounds` 同步 blocker 边界。
- owner 关闭/最小化前必须取消其 modal session（避免遮罩悬空或对话框孤儿）。
- 模态链激活不变量：点击模态链上任一窗口或其遮罩必须激活该链最顶层模态对话框，并把整条链（根 owner → … → 顶层模态，含各自 `ModalBlocker`）一起抬到最上层，保持 `owner < blocker < dialog` 的相对顺序（见 §3.9）。仅模态子窗口传递激活，非模态子窗口不创建 session、各自独立激活。
- 应用层一律经 `AppContext.ShowDialogAsync` 打开对话框，不直接调 `WindowManager.ShowDialogAsync`。
- 宿主 `MainWindow` 的 resize/拖动用 Avalonia `BeginMoveDrag` / `BeginResizeDrag(WindowEdge)`；`WindowDecorations=None` + 自绘标题栏。
- "关闭连接"/标题栏关闭 = `IAuthSession.LogoutAsync()` 后 `MainWindow.Close()`，与登录模块登出路径一致。
- `DispatcherTimer` 单次触发：首次 tick 内 `Stop()`（Avalonia 无 `AutoReset`）。

**禁止**：

- 用 `RemoteWindow` 承载模态对话框以外的"屏蔽全桌面"遮罩（遮罩只跟随 owner，不屏蔽其它窗口）。
- 在 `WindowManager.ShowDialogAsync` 之外另起模态实现。
- 让模态遮罩脱离 owner 边界（必须 `ApplyBounds(owner.Info.Bounds)` 跟随）。
- 只抬升最顶层模态而不抬升其 owner 链（owner 会被其它窗口压住，模态链被割裂）。
- 让 `ModalBlocker` 点击无响应（遮罩必须 `Focus(owner)` 转发激活到最顶层模态）。
- 把宿主 `MainWindow` 的窗口控制与桌面内 `RemoteWindow` 的 resize 混为一谈（两套独立机制）。
- 在连接栏"关闭连接"里跳过 `LogoutAsync` 直接 `Close()`（会留下未吊销的 RefreshToken）。

---

## 6. 本地键盘路由

键盘输入是客户端本地 UI 事件，不经 Workspace Hub 或任何同步协议。`RemoteWindow` 将
Avalonia 的键盘事件转换成 `RelaxKonOS.Core.Input.RemoteKeyEventArgs`，并只在事件从当前
焦点控件冒泡到该受管窗口时通知 `ManagedWindow.KeyDown` / `KeyUp`。

```text
焦点控件 → 应用内容 → RemoteWindow / ManagedWindow → DesktopShell → MainWindow
```

应用可在其 `AppContext.ShowWindow` 返回的 `ManagedWindow` 上订阅 `KeyDown`。将
`RemoteKeyEventArgs.Handled` 设为 `true` 会同步处理原 Avalonia 事件，因而阻止它继续
冒泡到 Shell 和宿主窗口。后台窗口不在键盘事件路由中，不能接收活动窗口的输入。

`WindowManager` 的默认处理在应用处理器之后执行：`Esc` 先取消最上层模态窗口；否则，
若活动受管窗口处于 RelaxKonOS 全屏，则退出**该窗口**的全屏并处理事件。若两者都未处理，
事件才会抵达 `MainWindow`；宿主窗口在自身全屏时以 `Esc` 退出客户端全屏。

普通文本与 IME composition 仍由 Avalonia 焦点控件处理，不能从 `KeyDown` 推导或通过
`RemoteKeyEventArgs` 传递文本。

---

## Windows 任务栏预览与任务视图（2026-10）

内置 Windows-like 桌面的运行中应用图标在悬停 400ms 后显示窗口预览；单窗口显示一张卡片，多窗口横向排列。鼠标移入面板保持显示，图标与面板之间的空隙也属于悬停区域；移出完整悬停区域 250ms 后才关闭，计时结束时再次检查鼠标位置，避免过期的离开事件误关预览。切换到另一应用图标时立即换组。点击缩略图恢复并激活窗口，标题栏的关闭按钮关闭该窗口；点击外部、按 `Esc`、宿主失去焦点或切换 Shell 都会关闭面板并取消等待中的悬停。面板锚定图标上方并限制在宿主范围内，多窗口超宽时横向滚动。

任务栏与宿主任务视图共用每个 `ManagedWindow` 的 `WindowThumbnail`。普通 Avalonia 内容通过受控 `VisualBrush` 快照缩放到不超过 480×300 像素，面板打开期间约每 350ms 更新，多个消费者共享帧并节流。最小化前保存最后一帧，最小化期间不截图、不恢复窗口。窗口标题改变时立即释放旧帧，任务栏与窗口概览暂时显示应用图标，窗口可见后按原频率刷新。关闭窗口释放缓存。包含 `NativeControlHost`（例如原生 WebView）的窗口使用图标与标题卡片，不重建应用或截取宿主屏幕。

点击缩略图时，先关闭预览、停止全部计时器并清除待打开图标，再恢复或激活应用窗口；隐藏控件的延迟离开事件不参与下一次悬停。窗口分组按现有窗口逐项协调，焦点改变时不清空列表、不重建未变化的卡片，避免鼠标捕获和焦点在激活过程中失效。

Windows 实测追踪发现，点击后重新打开预览时，鼠标仍在缩略图内部，面板可能收到离开事件且 `IsPointerOver=false`。关闭判定因此使用宿主输入持续更新的鼠标坐标，对照面板、连接区域和图标的实际边界；进入区域取消关闭计时，计时到期再次检查边界。原生宿主离开事件清除旧坐标，避免最后一个区域内坐标导致预览一直打开。Headless 回归测试注入这一悬停标志与坐标不一致的场景，同时验证真正移出时即使标志仍为 true 也能关闭。

交互追踪自动写入 `%LOCALAPPDATA%\RelaxKonOS\logs\taskbar-preview-<启动时间>-<进程号>.log`，每行一个 JSON 事件。启动记录包含程序路径、客户端程序集路径和构建标识；交互记录包含图标/卡片的控件身份、鼠标位置和捕获对象、事件来源的控件祖先、面板与连接区域的悬停状态、实际边界命中结果、计时器状态、布局和 DPI、宿主焦点、窗口激活，以及关闭原因。鼠标移动日志限为每 250ms 一条（交互判定处理每次输入），面板打开时每 2 秒记录状态；关闭后继续观察鼠标输入 10 秒，以追踪下一次悬停。日志不包含窗口标题、文档内容或凭据。

复现时启动带日志的客户端，先悬停图标并点击缩略图，再次悬停并移入缩略图，出现问题后收集该次启动对应的最新日志。单文件上限约 2MB，超出后旧段保存为同名 `.previous`；收集时一并提供。保留当前与最近五次启动的日志，写入失败不影响应用交互。Headless 测试使用测试输出下的 `preview-qa/logs/`，验证构建标识、事件顺序、鼠标捕获记录和六轮真实 Shell 的激活记录。

macOS、Ubuntu 的 Dock、关闭缩略图预览的 Windows 任务栏及 Windows 11 示例桌面共用多窗口菜单。点击分组时重新读取窗口标题，优先聚焦当前活动窗口，组内没有活动窗口时聚焦首项。关闭菜单项的无障碍名称包含目标窗口标题。执行操作前再次检查窗口是否仍在组内。

macOS 和 Ubuntu 风格程序坞中，焦点在默认快捷入口或应用分组时，输入名称可跨组定位。查找只移动焦点，按 Enter 才激活。手动切换焦点后重新开始查找。Home、End 和翻页键仍在应用分组内导航。

窗口概览搜索时，右击搜索词、按 Shift+F10 或菜单键可打开剪切、复制和粘贴菜单，操作范围为整个搜索词。按 Ctrl+A（macOS 为 ⌘A）选中搜索词，随后可用系统复制、剪切或粘贴快捷键。复制保留选中状态。剪切写入剪贴板成功后才清空原查询，保留概览和当前窗口。剪贴板响应期间重新输入、重新选择或退出概览，不会清除后续输入。

窗口概览、任务栏预览和窗口菜单按输入的连续文字定位。完整标题优先，其次是路径末尾的完整文件名、标题前缀、文件名前缀、词首和其他子串。例如输入 `report.txt` 会先定位到 `/work/report.txt`，再按 F3 仍可切到 `report.txt.bak`。标题过长时，按实际命中的位置显示片段。若目录和末尾文件名都叫 `report.txt`，完整文件名优先显示，切换到备份文件时可看到 `.bak` 后缀。同档按原显示顺序选择，搜索不重排窗口，也不自动激活。

窗口概览、Windows 任务栏预览、窗口菜单和关闭子菜单中，多个标题共用目录时，优先显示唯一的文件名，超长路径在开头省略。窗口概览和任务栏预览会在窗口改名后重新判断省略方向。不同目录的同名文件保留路径开头。悬停和读屏均提供完整标题。

任务栏和 Dock 的窗口菜单按当前列表顺序给同名窗口加编号，忽略标题大小写。切换列表和关闭子菜单使用相同编号，标题截断时编号仍可见。悬停提示保留窗口状态，读屏名称包含编号。Windows 任务栏缩略图与分组菜单共用编号规则，编号独立显示在标题与关闭按钮之间。窗口改名后，缩略图同步更新编号、打开和关闭提示。编号只在当前列表内有效，不参与标题搜索。

任务栏分组的窗口菜单和 Windows 缩略图预览支持标题纠错。连续输入期间，在最后一次输入后 1 秒内按退格键会删除一个完整字符，也可修正刚刚没有命中的查询。当前窗口仍匹配时保留焦点，按 F3 可继续查找。四套桌面的任务栏分组菜单和 Windows 缩略图标题搜索未命中时，当前菜单项或预览显示“未找到窗口”，Enter 和空格不会激活原窗口。退格纠错、清空查询或用方向键重新选择后可继续操作。关闭子菜单不参与标题搜索或纠错。窗口菜单内 Ctrl+Home 保留查询和焦点。窗口切换项、单窗口关闭项和关闭子菜单忽略带修饰键的回车与空格及其连按，松键后恢复正常操作。

Windows 风格任务栏上按 ↑ 打开窗口预览。预览内带修饰键的回车和空格不会激活或关闭窗口，先松开修饰键产生的连按也会忽略。Ctrl+Home 等组合键保留标题搜索，可继续按 F3 查找。左右键和 Home、End 切换窗口，从缩略图按 Tab 到达该窗口的关闭按钮。关闭按钮的无障碍名称包含窗口标题。键盘请求关闭窗口后，等窗口实际移除时再聚焦相邻缩略图。若用户已切换预览目标、退出预览或应用弹出保存确认，则不再转移焦点。取消保存确认会保留原窗口。按 Esc 返回任务栏分组。

任务视图中，标题相同（忽略大小写）的窗口按创建顺序显示 #1、#2 等编号。编号独立于标题，长标题截断后仍可见。打开和关闭按钮的辅助功能名称、悬停提示使用同一编号。搜索只匹配原始标题。改名或关闭后重新计算编号，唯一标题不显示编号。

任务视图由宿主 `SystemUiCoordinator` 管理。客户端收到 Win+Tab 或 Ctrl+Alt+Tab 时打开任务视图，松开按键后仍可选择窗口。Alt+Tab 和 Alt+Shift+Tab 直接正向或反向切换窗口。Windows、macOS 和 Ubuntu 风格均按实际排版处理 ↑ 和 ↓，跨行时保留列位置，末行不足时选中最接近的窗口。左右键和 Tab、Shift+Tab 按顺序循环，Home 和 End 定位首尾。任务视图已打开时，再按 Win+Tab 或 Ctrl+Alt+Tab 保留当前查询和高亮。除 Shift+Tab 外，带修饰键的方向键、翻页键、Home、End 和 Tab 均不触发概览导航。控制器通过 `IWindowOverviewController.SelectIndex` 更新高亮，按 Enter 激活窗口，未搜索时也可按空格激活。搜索期间空格追加到查询中。匹配窗口的标题下方显示短线，选中边框只标记可用回车激活的窗口。选中窗口失配时保留原位置并隐藏边框，清空搜索后恢复边框。短线不拦截点击。搜索期间，不匹配的卡片保留位置，不显示悬停高亮，也不能激活或关闭。修改查询后立即更新可操作的窗口，清空查询后恢复所有窗口原有的操作。无结果时，搜索词旁显示“未找到窗口”，悬停可查看修改和清除快捷键。短窗口收起底部提示时仍保留这条反馈。带修饰键的 Enter、空格或 Delete 不激活或关闭窗口，先松开修饰键也不会触发连按。关闭选中的窗口后，高亮留在原位置，末项关闭后移至前一项。关闭其他窗口时保留原选中窗口。按 Esc 退出时，若原窗口仍在且原控件可用，键盘焦点返回该控件。普通文本框内容未变化时恢复原选区。

预览面板位于 Shell 内部，层级低于全屏窗口和系统模态覆盖层。设置中的 `ShowTaskbarWindowPreviews` 控制任务栏预览；关闭此设置时，多窗口图标点击直接切换到选定窗口。

本版范围为 RelaxKonOS 内部窗口，不包含虚拟桌面管理、悬停缩略图时临时透视桌面的 Peek 效果或 Windows 宿主全局快捷键接管。Windows 系统可能优先处理 `Win+Tab` 和 `Ctrl+Alt+Tab`，客户端任务栏的任务视图按钮是可靠入口。

验证命令：`dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests/RelaxKonOS.WindowPreviews.Tests.csproj -p:UsedAvaloniaProducts=`。测试使用 Headless + Skia 验证真实像素、最小化缓存、恢复刷新、原生内容降级、关闭清理、悬停延迟、移入保持、换组、屏幕边缘定位与 `Esc`，并使用真实 `WindowsLikeDesktopShell` 和 `DesktopShellViewModel` 验证六轮连续点击后再悬停、跨应用切换、多窗口变为单窗口、预览控件身份保持和焦点移交顺序；截图输出到测试项目的 `bin/Debug/net10.0/preview-qa/`。

`UsedAvaloniaProducts` 仅在验证命令中置空以跳过构建遥测。真实 Windows、高 DPI、深色模式及大量窗口的人工验收仍需执行。

---

## 内存与资源生命周期

设置同步的相同 `VisibleAppIds` 内容不触发桌面重建；手动刷新复用 ID、显示元数据和图标路径均未变化的应用条目，保留选择状态。替换或移除条目时，在桌面与开始菜单绑定更新后释放旧图标。受管窗口切换状态复用已解码图标，窗口关闭释放图标及缩略图；设置应用的列表、详情图片和 Shell 固定 Dock 图片也由各自所有者释放。`AppIconImageLoader.Load` 每次返回独立拥有的图片，调用方必须在解除显示引用后释放它，不依赖 GC 回收原生像素内存。

本地化 ViewModel 使用弱事件订阅，使全局语言服务不保留废弃窗口与对话框对象。设置页统一实现可重复调用的 `Dispose`，退出时退订设置、语言和各页的目录/会话事件。宿主窗口关闭时停止连接栏计时器，退订全局事件、清除宿主回调并解除 Shell 与旧宿主的连接；选定 Shell 可在下次登录时重新挂载。

`RelaxKonOS.WindowPreviews.Tests` 同时验证 200 次相同偏好应用和桌面刷新、窗口状态变化的图标复用、废弃本地化对象的可回收性、设置页退订，以及 1,200 次图标加载/释放期间的私有内存增长。内存检查不在加载循环后强制 GC，以覆盖原生图片释放延迟的问题；真实客户端长期空闲仍需在目标机器上验收。

## 任务栏时间与系统入口

桌面时钟通过 `IHostTimeService` 读取远程主机的时间快照与时区，使用单调计时在同步间隔内走时，每分钟重新同步。格式遵循工作区的语言、12/24 小时制和日期格式。选择“跟随系统”时使用界面解析后的语言。三种内置桌面的时钟展开面板和无障碍帮助显示远程主机的时区标识和该时刻的 UTC 偏移。时间不可用时隐藏时区信息。未认证、同步失败或 SSH 独立桌面缺少时间接口时显示占位符，不回退为客户端时间；连接身份变化后清除旧快照。

应用启动器的搜索结果或筛选提示按钮获得焦点后，若搜索框有可撤销或重做的编辑，按系统撤销或重做快捷键可直接修改查询。焦点回到搜索框，启动器保持打开。该操作使用搜索框自身的编辑历史。

Windows 风格任务栏和开始菜单使用约 90% 不透明度的主题背景，高对比度模式保留不透明背景，文字和图标保持清晰。关机图标使用固定 24×24 画布，显示尺寸为 16。网络图标显示客户端与服务器的会话连接状态，断开时淡化，点击进入网络设置；它不表示服务器网卡的链路状态。声音入口仅面向远程音频。当前服务器协议尚未提供远程音频控制能力，因此显示淡化的无声图标，悬停或点击提示“远程音频不可用”，不打开客户端声音设置。
