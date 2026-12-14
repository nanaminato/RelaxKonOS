# 图片查看器

桌面图片查看器以独立 `.roapp` 提供，应用 ID 为 `relaxkonos.imageviewer`。项目包含自己的入口、窗口、图标和中英日资源，仅依赖桌面 SDK 和共享 UI。文件浏览器的压缩包预览与 Code Editor 的图片预览继续使用共享图片解码器。

## 查看图片

从空白页选择“打开图片”，或在已有图片时使用“更多操作 → 打开图片”（Ctrl+O）。文件选择器按支持的图片格式筛选当前连接的文件。取消或打开失败时保留原图和缩放比例。普通工作区退出登录或切换服务器后，旧窗口取消读取，清除图片、文件名与尺寸并禁用打开操作。请在当前连接重新打开查看器。SSH 桌面使用独立的文件会话。单个文件上限为 32 MiB。缺少读取权限时可打开“应用权限”。已指定图片时，授权后按“重试”重新读取原文件。若选择文件前就被拒绝，授权后按“打开图片”选择文件。

在“更多操作”中选择向右旋转（Ctrl+R）或向左旋转（Ctrl+Shift+R），每次旋转 90°。旋转只在当前窗口生效，保留原文件及其尺寸信息。适应窗口时重新计算缩放比例，手动缩放时保留比例。打开新图片后恢复原方向。

按 F 让图片随窗口大小变化并保持居中。双击图片或点击缩放百分比可锁定原始大小，再次操作恢复适应窗口。即使适应比例恰好是 100%，也能锁定原始大小。宽窗口的百分比位于标题栏，窄窗口则在底部。放大到原始大小时尽量保持指针下的细节位置。按 Ctrl+0 恢复原始大小，按 Ctrl+加号或减号手动缩放。需要按 Shift 输入加号的键盘也支持 Ctrl+Shift+=。快捷键和标题栏按钮缩放时尽量保留视口中心的细节，Ctrl+滚轮则以指针所在位置为中心。高精度滚轮在同一方向累计满一格后缩放，间隔一秒或反向滚动时重新累计。图片超出可视区域时，按住鼠标左键或中键拖动图片，或用方向键平移查看。拖动时按 Esc 可回到本次拖动前的位置，缩放比例保持不变。按 Page Up 或 Page Down 上下翻页，每页保留约一成重叠区域。按 Home 或 End 跳到顶部或底部，横向位置和缩放比例保持不变。查看宽幅图片时，按 Shift+Page Up 或 Shift+Page Down 左右翻页，按 Shift+Home 或 Shift+End 跳到左端或右端。横向移动保留纵向位置和缩放比例。手动调整后，改变窗口大小会保留当前比例，在可滚动范围内保持画面中心的细节位置。缩放百分比按钮在标题栏和底部之间切换时，键盘焦点随按钮移动。

## 安装与更新

发布桌面客户端时，MSBuild 通过 DevCli 将应用归档和 SHA-256 写入客户端发布目录的 `OfficialApps/`。

```powershell
dotnet publish Client/RelaxKonOS.Client.Desktop -c Release -o ./.codex-scratch/desktop-publish
```

在 **应用安装程序 → 官方应用** 中选择图片查看器，获取软件包并确认安装。有新版时可从同一入口获取更新，也可从该入口卸载。手动选择同一发行目录里的 `OfficialApps/relaxkonos.imageviewer.roapp` 仍可用于同版本修复。线上目录由桌面发行版预配置。见[官方桌面商店](../platform/RelaxKonOS.PackageStore.Design.md#轻量官方桌面商店)。

安装器在审查和提交时核对来源与摘要。候选版本通过客户端平台、程序集及入口校验后，用原有 VSD 指针完成更新。失败候选保留原指针和注册。图片查看器经外部应用 SDK 读取远程文件，首次使用需授予 `server.files.read`。普通工作区和 SSH 桌面分别使用各自的文件连接；授权仍受连接账号和服务端策略限制。

## Debug 开发

在隔离的 Debug profile 配对后运行 `relaxkonos-dev deploy ./Applications/RelaxKonOS.App.ImageViewer`。变更后可再次部署，或用 `watch --direct` 监听；用 `rollback relaxkonos.imageviewer` 恢复上一版本。桌面与 CLI 的配对方法见[开发者模式](../development/RelaxKonOS.DeveloperMode.md)。

## 验证记录

- Windows Release 发布生成了独立归档和摘要。正式包验收覆盖安装、测试版本更新、摘要变更与无效入口拒绝、路径与平台校验、重启发现和卸载。
- Windows Debug 桌面验收覆盖官方 ID 的 Direct Deploy、更新、候选加载失败时保留在用窗口、显式回滚和卸载。Release 桥接拒绝 Direct Deploy。
- 图片工作区检查覆盖权限提示、SVG、快捷键和实时语言切换。SSH 路径尚未在实际远端主机验收。

记事本也通过同一官方桌面商店发布。见[记事本](RelaxKonOS.Notepad.md)。
