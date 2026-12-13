# Server Monitor 示例

该开发包展示 `server.metrics.read` 权限以及 `IExternalAppContext.ServerMonitor` 提供的只读服务器性能指标。

点击 CPU、内存或网络图表可同步查看同一采样点的本地时间和读数。按住鼠标左键横向拖动可连续比较采样点，松开后保留当前读数。聚焦图表后按左右方向键逐点移动，Home 和 End 跳到首末样本，Tab 和 Shift+Tab 切换图表并保留采样点，Esc 或将焦点移出图表区恢复峰值。窗口宽度变化时，聚焦的图表与采样时间会一起滚入视野。自动刷新不会改变选中的时间点。样本移出历史范围后恢复峰值，采样缺口不计作零值。

磁盘、网卡和 GPU 的读数在空间充足时靠右显示。设备名或读数较长时，读数移到名称下方，完整路径可换行查看。可选中设备名或路径并复制，同一设备的读数更新时保留所选文字。

在监控窗口中按 F5 或选择“刷新”可立即读取指标。若自动采样正在进行，手动刷新会等待同一次采样，图表只追加一个样本。手动刷新期间按钮显示“正在刷新…”，重复按键不会追加请求。

每张图的样本数旁显示预计覆盖时长，按当前刷新间隔估算。手动刷新、采样延迟或中断会影响实际跨度。更改刷新间隔后，等待中的倒计时会按新间隔重新开始。如果设置无法写入本机，当前窗口仍使用新值。选择“重试保存”可保存最新的刷新间隔和样本数。

每个监控窗口绑定打开时的服务器连接。退出登录或连接失效后，窗口停止采样、清空读数和历史并禁用刷新。重新打开服务器监控可查看当前连接。

同一采样时间只记一次。较早的样本不会覆盖最新读数，读取失败后也不会用旧数据填补缺口。服务器时钟调早后，可在设置页清空历史，从新的时间开始记录。

网卡缺少任一方向的速率时，总速率显示“—”，图表留出缺口，各网卡的有效读数仍可查看。未知的运行时长显示“—”，无效的 GPU 温度不显示。

图表峰值只统计当前保留的有效样本。清空历史或所有样本均缺失时，图表显示“暂无有效样本”。网络图的刻度上限最低为 1 MB/s，实际峰值可能更低。

临时断连或读取失败时，当前读数显示为「—」，历史图保留采样断点。单独的有效样本显示为点。无网卡数据时不显示零流量。读取权限被拒绝时清空当前读数与历史，重新授权后从新样本开始记录。

在仓库根目录构建、打包并安装 Debug 包：

在 Linux、macOS 或其他 POSIX shell 中：

```bash
export RELAXKONOS_DEV_TOKEN="<设置中的配对令牌>"
dotnet run --project Tools/RelaxKonOS.DevCli -- --profile default pack ./examples/ServerMonitor --configuration Debug --install
```

在 Windows PowerShell 中：

```powershell
$env:RELAXKONOS_DEV_TOKEN = "<设置中的配对令牌>"
dotnet run --project Tools/RelaxKonOS.DevCli -- --profile default pack .\examples\ServerMonitor --configuration Debug --install
```

如果已用相同配置编译该项目（例如直接在 IDE 中构建），可跳过重新编译，直接依据 `manifest.json` 打包已有输出：

```bash
dotnet run --project Tools/RelaxKonOS.DevCli -- pack ./examples/ServerMonitor --configuration Debug --no-build
```

PowerShell 中只需将项目路径写为 `.\examples\ServerMonitor`。

启动服务器监控后，如果提示缺少读取权限，选择 **应用权限** 并允许 **读取服务器性能指标**。下一次采样会自动恢复显示，也可以按 F5 刷新。若无法直接打开权限页，请前往 **设置 → 应用 → 服务器监控 → 权限**。

界面跟随工作区的中文、英文或日文设置。切换语言时保留当前采样和刷新间隔。网络图的刻度上限随保留的流量峰值变化，最低为 1 MB/s。缩短每张图的样本数会立即移除最早的多余样本，清空图表后仍会继续采样。
