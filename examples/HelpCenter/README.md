# Help Center 示例

直接启动时默认显示“并排使用两个窗口”。搜索“靠右排列”可跳到对应步骤。正文有多个匹配段落时，优先显示连续匹配的短语。

此开发包注册 `help` URI 方案，并在一个可复用窗口中打开离线多语言 Markdown 指南。

窄窗口点击带放大镜的“目录”可打开搜索并选中原关键词。按 Ctrl+F / ⌘F 搜索当前语言的指南。标题匹配的指南排在前面。输入关键词后可立即按 ↓ 或 ↑ 定位首条或末条结果，无匹配时焦点留在搜索框。正文中的段落、小标题、列表和代码也参与搜索，忽略排版标记。仅靠标题无法匹配全部关键词时，结果会附上最多两行摘录，打开后直接定位到对应段落。有多处匹配时，使用计数旁的上下箭头切换段落，也可按 F3 跳到下一处、Shift+F3 返回上一处。多个关键词用空格分隔，顺序不限。搜索时全角英文字母、数字和标点与半角等效，输入框和复制的代码保留原文。例如，输入“Docker 卸载”可找到“卸载 Docker”。搜索框中按 Enter 打开高亮的首项，按 ↓ 或 ↑ 分别进入首项或末项，选中指南后按 Enter 阅读。未输入关键词时按 ↓ 进入目录。在目录或结果首项按 ↑，或在搜索结果末项按 ↓，返回搜索框并选中关键词。阅读时按 Esc 收起高亮和段落导航，保留关键词与阅读位置。打开标题匹配的指南或收起高亮后，按 F3 或 Shift+F3 可从当前阅读位置向下或向上查找。在搜索框或结果列表中按 Esc 清空搜索。搜索为空时按 Esc 返回原阅读位置，可直接翻页，阅读时按 Ctrl+F / ⌘F 可继续上次搜索。按 F6 或 Shift+F6 切换目录和正文。点击“复制代码”复制整个代码块，按钮旁显示复制结果。也可选中文字复制，Ctrl+A 仅选中当前代码块。按 Esc 取消选择并返回正文。阅读时按 Page Up 或 Page Down 翻页，按 Home / Ctrl+Home 或 End / Ctrl+End 跳到开头或末尾。

打开“本文章节”时，勾号标出当前阅读的章节。滚动到底部时标出最后一节。选择标题即可跳转，不会新增阅读历史。调整窗口宽度后，正文按原段落和段内相对位置恢复。已读到末尾时，重排后仍显示最后一行。使用后退、前进按钮或 Alt+←、Alt+→ 在读过的指南间切换。鼠标侧键和键盘上的浏览器后退、前进键也支持这一操作，搜索词和各篇指南的阅读位置会保留。切换语言会清空导航历史。

在搜索结果列表中，输入或粘贴会追加到搜索词末尾。用 Ctrl+A（macOS 上用 ⌘A）全选搜索词，按退格键删除一个字符，按 Ctrl+退格键（macOS 上用 Option+退格键）删除一个词。在结果列表中使用系统撤销或重做快捷键，可直接修改上一次搜索输入。点击搜索框内的清除按钮可恢复目录。窗口打开期间，各语言的每篇指南分别保留阅读位置。链接指向的指南不存在时，目录和正文均可显示提示。关闭提示可继续阅读或搜索。失效链接不会切换语言或清空历史。

示例：

```text
help://guide/desktop/folders?lang=zh-CN
help://guide/desktop/windows?lang=zh-CN
help://guide/docker/install?lang=en
help://guide/docker/uninstall?lang=zh-CN
```

在仓库根目录构建并安装：

在 Linux、macOS 或其他 POSIX shell 中：

```bash
export RELAXKONOS_DEV_TOKEN="<设置中的配对令牌>"
dotnet run --project Tools/RelaxKonOS.DevCli -- --profile default pack ./examples/HelpCenter --configuration Debug --install
```

在 Windows PowerShell 中：

```powershell
$env:RELAXKONOS_DEV_TOKEN = "<设置中的配对令牌>"
dotnet run --project Tools/RelaxKonOS.DevCli -- --profile default pack .\examples\HelpCenter --configuration Debug --install
```

如果已由 IDE 或 `dotnet build` 编译过同一 `Debug` 配置，可跳过重新编译，直接根据 `manifest.json` 打包已有输出：

```bash
dotnet run --project Tools/RelaxKonOS.DevCli -- pack ./examples/HelpCenter --configuration Debug --no-build
```

PowerShell 中只需将项目路径写为 `.\examples\HelpCenter`。

安装后，在“设置 → 默认应用”中将 **Help Center** 设为 `help` 的默认程序。未安装其他 `help` 处理程序时，Shell 会自动选择它。
