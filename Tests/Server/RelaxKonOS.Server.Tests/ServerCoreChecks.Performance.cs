internal static partial class ServerCoreChecks
{
internal static async Task VerifyPerformanceSamplerAsync()
{
    var platformSource = BundledPerformanceSource.Create();
    TestAssert.Assert(platformSource.GetType().Assembly.GetName().Name == "RelaxKonOS.ServerModule.SystemPerformance",
        "The platform source was not loaded from the bundled execution assembly.");
    TestAssert.Assert((await platformSource.ReadAsync()).Memory.TotalBytes > 0,
        "The platform source did not read physical memory.");
    if (OperatingSystem.IsLinux())
    {
        var linux = platformSource;
        var linuxInfo = await linux.GetInfoAsync();
        var linuxSample = await linux.ReadAsync();
        TestAssert.Assert(linuxInfo.Cpu.LogicalProcessorCount > 0, "Linux performance source did not report logical processors.");
        TestAssert.Assert(linuxSample.Memory.TotalBytes > 0, "Linux performance source did not read MemTotal.");
        TestAssert.Assert(linuxSample.Cpu.LogicalProcessors.Count > 0, "Linux performance source did not read per-logical-CPU counters.");
        TestAssert.Assert(linuxInfo.Filesystems.All(filesystem => filesystem.MountPoint == "/"), "Linux performance source reported a non-root filesystem.");
        TestAssert.Assert(linuxSample.Filesystems.Count <= 1, "Linux performance source reported more than the root filesystem.");
        TestAssert.Assert(linuxInfo.Disks.SelectMany(disk => disk.FilesystemIds).All(id => linuxInfo.Filesystems.Any(filesystem => filesystem.Id == id)),
            "Linux disk-to-filesystem mapping referenced an unknown filesystem.");
    }

    var source = new FakePerformanceSource();
    var history = new PerformanceHistory();
    var subscriptions = new PerformanceSubscriptionRegistry();
    var sampler = new PerformanceSampler(source, history, subscriptions, new TestSystemPerformanceWorkLeases());
    await sampler.StartAsync(CancellationToken.None);
    try
    {
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        TestAssert.Assert(source.SampleCount == 0, "Performance sampler read system data without a subscriber.");
        subscriptions.Subscribe("test-connection", () => Task.FromResult(true), () => { });
        await Task.Delay(TimeSpan.FromMilliseconds(1200));
        var latest = await sampler.GetLatestAsync() ?? throw new InvalidOperationException("Performance sampler did not publish its second sample.");
        TestAssert.Assert(latest.Sequence == 1, "Performance sampler did not begin its sequence at the first valid sample.");
        TestAssert.Assert(latest.Cpu.TotalPercent == 30, "CPU utilization did not use adjacent raw counters.");
        TestAssert.Assert(latest.Disks.Single().ReadBytesPerSecond == 5120, "Disk byte rate did not use sector deltas.");
        TestAssert.Assert(latest.Networks.Single().ReceiveBytesPerSecond == 500, "Network rate did not use adjacent counters.");
        TestAssert.Assert((await sampler.GetHistoryAsync(60)).Count == 1, "Performance history did not retain the valid sample.");
        subscriptions.Unsubscribe("test-connection");
        var readsBeforeIdle = source.SampleCount;
        await Task.Delay(TimeSpan.FromMilliseconds(1200));
        TestAssert.Assert(source.SampleCount == readsBeforeIdle, "Performance sampler continued reading system data without subscribers.");
        TestAssert.Assert((await sampler.GetHistoryAsync(60)).Count == 0, "Performance history was retained after the last subscriber left.");

        // 一次性 REST 读取本身也是 demand：没有订阅者时它仍必须取到样本，拿到答案后采样立即回到空闲。
        var demanded = await sampler.ReadSnapshotAsync(TimeSpan.FromSeconds(3), CancellationToken.None);
        TestAssert.Assert(demanded is not null, "A one-shot snapshot read produced no sample without a subscriber.");
        TestAssert.Assert(demanded is { Sequence: 2 }, "The demand sample did not continue the sampler sequence.");
        var readsAfterDemand = source.SampleCount;
        await Task.Delay(TimeSpan.FromMilliseconds(1200));
        TestAssert.Assert(source.SampleCount == readsAfterDemand, "Performance sampler kept reading system data after the demand lease was released.");
        TestAssert.Assert((await sampler.GetHistoryAsync(60)).Count == 0, "Performance history was retained after the demand lease was released.");
    }
    finally
    {
        await sampler.StopAsync(CancellationToken.None);
        sampler.Dispose();
    }
}
}
