using System.Text.Json;
using RelaxKonOS.PrivilegedHelper;

if (OperatingSystem.IsWindows() && args.FirstOrDefault() == RelaxKonOS.Server.WebServer.PersonalNginxApproval.Command)
    return PersonalNginxRemoval.Run(args);

if (OperatingSystem.IsWindows() && args.FirstOrDefault() is "--windows-firewall-guard" or "--windows-firewall-transaction")
    return await WindowsFirewallGuard.RunAsync(args);

if (OperatingSystem.IsLinux() && args.FirstOrDefault() == "--squid-reconcile")
    return await SquidListenerReconciliation.RunAsync(args[1..]);

if (OperatingSystem.IsWindows() && args.FirstOrDefault() == "--nginx-reconcile")
    return await NginxWindowsPublication.ReconcileAsync(args[1..]);

if (OperatingSystem.IsLinux() && args.FirstOrDefault() == "--nginx-reconcile")
    return await NginxNativePublication.ReconcileAsync(args[1..]);

if (OperatingSystem.IsLinux() && args.FirstOrDefault() == "--database-control")
    return await PrivilegedOperationExecutor.DatabaseControlAsync(args[1..]);

if (args.FirstOrDefault() == "runtime-source")
    return await RuntimeSourceCommand.RunAsync(args[1..]);

if (OperatingSystem.IsLinux() && args is [LinuxMihomoProbeWitness.WorkerArgument, var probeOperation])
{
    if (!LinuxMihomoProbeWitness.HardenWorker())
        return 77;
    return Guid.TryParseExact(probeOperation, "D", out var id) && id != Guid.Empty
        ? await RelaxKonOS.Server.Proxy.Mihomo.MihomoVersionWorker.RunAsync(id) : 64;
}

if (OperatingSystem.IsLinux() && args is [LinuxMihomoProbeWitness.WorkerArgument, var hostedProbe, "socket"])
{
    if (!LinuxMihomoProbeWitness.HardenWorker()) return 77;
    return Guid.TryParseExact(hostedProbe, "D", out var id) && id != Guid.Empty
        ? await RelaxKonOS.Server.Proxy.Mihomo.MihomoVersionWorker.RunHostedAsync(id, new LinuxUnixSocketFileSystem().EffectiveUserId) : 64;
}

if (OperatingSystem.IsLinux() && args is ["--mihomo-version-witness", var witnessAction, var witnessOperation, var witnessUid])
    return await LinuxMihomoProbeWitness.RunCommandAsync(witnessAction, witnessOperation, witnessUid);

if (OperatingSystem.IsLinux() && args is [LinuxMihomoArchiveHost.RestoredStartSenderArgument, var restoredStart, var restoredBoot, var restoredCookie])
{
    if (!Guid.TryParseExact(restoredStart, "N", out var operation) || operation == Guid.Empty
                                                                   || !Guid.TryParseExact(restoredBoot, "N", out var boot) || boot == Guid.Empty
                                                                   || !ulong.TryParse(restoredCookie, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var cookie)
                                                                   || cookie == 0) return 64;
    try { await LinuxMihomoArchiveHost.SendRestoredStartAsync(operation, boot, cookie); return 0; }
    catch (Exception error) when (error is RelaxKonOS.ManagedRuntimes.RuntimePolicyException or IOException
                                      or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or TimeoutException
                                      or System.ComponentModel.Win32Exception)
    { return 1; }
}

if (OperatingSystem.IsLinux() && args is [LinuxMihomoArchiveHost.TunLaunchArgument])
{
    try { await LinuxMihomoArchiveHost.LaunchTunAsync(); }
    catch (RelaxKonOS.ManagedRuntimes.RuntimePolicyException error)
    {
        Console.Error.WriteLine(error.ProblemCode);
        return 1;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or OperationCanceledException or System.Net.Sockets.SocketException or JsonException)
    {
        Console.Error.WriteLine("runtime.network_launcher_failed");
        return 1;
    }
    return 1; // A successful exec replaces this process.
}

// Persistent Linux host: root-owned systemd service listening on a local Unix Domain Socket. It
// shares the closed dispatcher with the one-shot worker and the Windows hosts.
if (args.Contains("--linux-service", StringComparer.Ordinal))
    return await LinuxPrivilegedHelperService.RunAsync(args);

if (OperatingSystem.IsWindows() && args.Contains("--component-service", StringComparer.Ordinal))
{
    WindowsComponentService.Run(args);
    return 0;
}
if (OperatingSystem.IsWindows() && args.Contains("--windows-service", StringComparer.Ordinal))
{
    WindowsPrivilegedHelperService.Run(args);
    return 0;
}

if (OperatingSystem.IsWindows() && args.Contains("--console", StringComparer.Ordinal))
{
    try
    {
        await WindowsPrivilegedHelperConsoleHost.RunAsync(args);
        return 0;
    }
    catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or InvalidOperationException or ArgumentException or JsonException or FormatException)
    {
        Console.Error.WriteLine($"Privileged Helper startup failed: {exception.Message}");
        return exception is UnauthorizedAccessException ? 77 : 1;
    }
}

switch (args)
{
    case ["--user-execution"]:
        return await UserExecutionExecutor.RunOneShotAsync();
    case ["--user-terminal"]:
        return await UserExecutionExecutor.RunTerminalAsync();
}

if (args.Length != 0)
{
    Console.Error.WriteLine("Unsupported Privileged Helper entry point.");
    return 64;
}

return await PrivilegedOperationExecutor.RunOneShotAsync();
