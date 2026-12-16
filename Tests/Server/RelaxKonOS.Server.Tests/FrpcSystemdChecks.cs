using System.Text.Json;
using RelaxKonOS.PrivilegedHelper;

internal static class FrpcSystemdChecks
{
    internal static void Run()
    {
        const string unit = "relaxkonos-frpc-11111111111111111111111111111111.service";
        const string account = "relaxkonos-frp";
        const string binary = "/trusted/frpc";
        const string config = "/instance/active.toml";
        var invocation = Guid.NewGuid();
        var status = $"Id={unit}\nLoadState=loaded\nActiveState=active\nSubState=running\nMainPID=42\n" +
            $"InvocationID={invocation:N}\nNeedDaemonReload=no\nFragmentPath=/etc/systemd/system/{unit}\n" +
            $"DropInPaths=\nUser={account}\nGroup={account}\nRootDirectory=\nRootImage=\nControlGroup=/system.slice/{unit}\n";
        var state = FrpcSystemdState.Parse(status, unit, account);
        var stat = "42 (frpc) S " + string.Concat(Enumerable.Repeat("0 ", 18)) + "123 0 0\n";
        var args = $"{binary}\0-c\0{config}\0";
        var group = $"0::/system.slice/{unit}\n";
        if (state.Invocation != invocation || state.CheckProcess(stat, args, group, unit, binary, config) != 123)
            throw new Exception("Invalid frpc launch correlation");
        static void Reject(Action check)
        {
            try { check(); }
            catch (Exception e) when (e is InvalidDataException or JsonException) { return; }
            throw new Exception("Ambiguous frpc service accepted");
        }
        foreach (var bad in new[] { status + "MainPID=42\n", status.Replace("MainPID=42", "MainPID=0"),
            status.Replace("active", "inactive"), status.Replace("DropInPaths=", "DropInPaths=/extra.conf"),
            status.Replace("Reload=no", "Reload=yes"), status.Replace("User=" + account, "User=root"),
            status.Replace("/etc/systemd", "/run/systemd"), status.Replace("RootImage=", "RootImage=/other"),
            status.Replace(invocation.ToString("N"), Guid.Empty.ToString("N")), status.Replace(unit, "other.service") })
            Reject(() => FrpcSystemdState.Parse(bad, unit, account));
        foreach (var bad in new[] { stat.Replace("42 ", "44 "), stat.Replace(" S ", " Z "),
            stat.Replace("frpc", "frps"), stat.Replace("123", "0"), "42 (frpc) S " })
            Reject(() => state.CheckProcess(bad, args, group, unit, binary, config));
        foreach (var bad in new[] { args + "extra\0", args.Replace(config, "/other"), args.TrimEnd('\0') })
            Reject(() => state.CheckProcess(stat, bad, group, unit, binary, config));
        Reject(() => state.CheckProcess(stat, args, group.Replace(unit, "other"), unit, binary, config));

        var hash = new string('A', 64);
        var manifest = JsonSerializer.Serialize(new { frpc = hash, frps = new string('B', 64) });
        if (FrpcSystemdState.Digest(manifest) != hash) throw new Exception("Wrong frpc manifest member");
        foreach (var bad in new[] { manifest.Replace("frps", "frpc"), manifest.Replace("frpc", "other"),
            manifest.Replace(hash, "short"), manifest.Replace(hash, new string('Z', 64)), "{}" })
            Reject(() => FrpcSystemdState.Digest(bad));
        Console.WriteLine("PASS frpc systemd unit, invocation, process generation, cgroup, arguments and integrity fixtures.");
    }
}
