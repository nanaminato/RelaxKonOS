namespace RelaxKonOS.Examples.ServerMonitor.ViewModels;

public sealed class MonitorText(string language)
{
    private string Pick(string zh, string en, string ja) => language switch
    {
        "zh-CN" => zh,
        "ja-JP" => ja,
        _ => en
    };

    public string Title => Pick("服务器监控", "Server Monitor", "サーバー モニター");
    public string AutoRefresh => Pick("自动刷新", "Auto-refresh", "自動更新");
    public string Refreshing => Pick("正在刷新…", "Refreshing…", "更新中…");
    public string Refresh => Pick("刷新", "Refresh", "更新");
    public string Performance => Pick("性能", "Performance", "性能");
    public string Memory => Pick("内存", "Memory", "メモリ");
    public string MemoryCapacity => Pick("已用 {0} / {1}", "{0} of {1} used", "{1} 中 {0} 使用");
    public string Network => Pick("网络", "Network", "ネットワーク");
    public string NetworkRates => Pick("接收 {0} · 发送 {1}", "Received {0} · Sent {1}", "受信 {0} · 送信 {1}");
    public string CpuUsage => Pick("CPU 使用率", "CPU usage", "CPU 使用率");
    public string MemoryUsage => Pick("内存使用率", "Memory usage", "メモリ使用率");
    public string Throughput => Pick("网络吞吐量", "Network throughput", "ネットワーク速度");
    public string Cores => Pick("CPU 核心", "CPU cores", "CPU コア");
    public string Disks => Pick("磁盘", "Disks", "ディスク");
    public string Adapters => Pick("网络适配器", "Network adapters", "ネットワーク アダプター");
    public string Settings => Pick("设置", "Settings", "設定");
    public string Interval => Pick("刷新间隔", "Refresh interval", "更新間隔");
    public string History => Pick("每张图的样本数", "Samples per chart", "グラフごとのサンプル数");
    public string Unsaved => Pick("设置未能保存，仅在本次有效。", "Couldn’t save settings. They apply only to this session.", "設定を保存できませんでした。今回のみ有効です。");
    public string RetrySave => Pick("重试保存", "Retry save", "保存を再試行");
    public string Clear => Pick("清空图表", "Clear charts", "グラフをクリア");
    public string Connecting => Pick("正在连接…", "Connecting…", "接続中…");
    public string Reopen => Pick("连接已更改，请重新打开服务器监控。", "Connection changed. Reopen Server Monitor.", "接続が変更されました。サーバー モニターを開き直してください。");
    public string Offline => Pick("无法连接到服务器。", "Can't connect to the server.", "サーバーに接続できません。");
    public string Permissions => Pick("应用权限", "App permissions", "アプリのアクセス許可");
    public string Denied => Pick("需要读取性能指标的权限。", "Metrics read permission required.", "性能指標の読み取り権限が必要です。");
    public string PermissionPath => Pick("请在“设置 → 应用程序 → 服务器监控”中允许读取性能指标。", "Allow access to metrics in Settings → Apps → Server Monitor.", "設定 → アプリ → サーバー モニターでメトリックの読み取りを許可してください。");
    public string Unavailable => Pick("暂时无法获取性能指标。", "Metrics are unavailable.", "メトリックを取得できません。");
    public string DeviceCount => Pick("匹配 {0} 项，共 {1} 项", "{0} of {1} items match", "{1} 件中 {0} 件が一致");
    public string FindDevices => Pick("查找设备", "Find devices", "デバイスを検索");
    public string FilterDevices => Pick("筛选类型、名称或路径", "Filter by type, name or path", "種類、名前、パスで絞り込み");
    public string PreviousDevice => Pick("上一个匹配设备", "Previous matching device", "前の一致するデバイス") + " (Shift+F3)";
    public string NextDevice => Pick("下一个匹配设备", "Next matching device", "次の一致するデバイス") + " (F3)";
    public string ClearFilter => Pick("清除筛选", "Clear filter", "絞り込みを解除");
    public string NoMatch => Pick("没有匹配项", "No matches", "一致する項目なし");
    public string NoDisks => Pick("没有磁盘数据", "No disk data", "ディスクデータなし");
    public string NoNetworks => Pick("没有网卡数据", "No adapter data", "アダプターのデータなし");
    public string NoGpu => Pick("没有 GPU 数据", "No GPU data", "GPU データなし");
    public string OlderAfterGap => Pick("样本时间早于上次读数。", "Sample predates the last reading.", "前回より古いサンプルです。");
    public string ClockHint => Pick("如果服务器时间已调早，清空图表可从下一次采样重新开始。", "If the server clock was set back, clear the charts to start again with the next sample.", "サーバーの時計を戻した場合は、グラフをクリアすると次のサンプルから記録できます。");
    public string ManualRefreshNeeded => Pick("暂无新读数。稍后按 F5 刷新。", "No new reading. Press F5 to refresh later.", "新しいデータはありません。しばらくしてから F5 キーで更新してください。");
    public string WaitingForSample => Pick("等待下一次采样。", "Waiting for the next sample.", "次のサンプルを待っています。");
    public string OlderSample => Pick("收到较早的样本，仍显示上次读数。", "Older sample received. Showing the last reading.", "古いサンプルを受信したため、前回の値を表示しています。");
    public string Updated => Pick("更新于 {0:HH:mm:ss}", "Updated {0:HH:mm:ss}", "{0:HH:mm:ss} 更新");
    public string Uptime => Pick("{0} 核 · 已运行 {1}", "Cores: {0} · Uptime: {1}", "{0} コア · 稼働時間 {1}");
    public string HistoryDuration(int samples, int intervalSeconds)
    {
        var seconds = samples * intervalSeconds;
        var duration = seconds < 60
            ? string.Format(Seconds, seconds)
            : string.Format(Pick("{0:0.#} 分钟", "{0:0.#} min", "{0:0.#} 分"), seconds / 60d);
        return $"{samples} · {Pick("约 ", "~", "約 ")}{duration}";
    }

    public string Seconds => Pick("{0} 秒", "{0} s", "{0} 秒");
    public string Peak => Pick("峰值 {0}", "Peak: {0}", "ピーク {0}");
    public string MissingSample => Pick("本次采样缺失", "Missing sample", "サンプル欠損");
    public string LocatePeak => Pick("定位峰值", "Find peak", "ピークに移動");
    public string ShowPeaks => Pick("返回峰值概览", "Show peaks", "ピーク一覧に戻る");
    public string Inspect => Pick("← → 逐点，Ctrl/⌘ + ← → 跳过缺口，PgUp/PgDn 跳读，Enter 峰值，Esc 概览", "← → Inspect · Ctrl/⌘ + ← → Skip gaps · PgUp/PgDn Jump · Enter Peak · Esc Summary", "← → で確認、Ctrl/⌘ + ← → で欠測をスキップ、PgUp/PgDn で移動、Enter でピーク、Esc で概要");
    public string NoSamples => Pick("暂无有效样本", "No valid samples yet", "有効なサンプルはまだありません");
    public string Maximum => Pick("上限 {0}", "Scale limit: {0}", "上限 {0}");
}
