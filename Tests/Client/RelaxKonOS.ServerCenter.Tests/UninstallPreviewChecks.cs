using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Client.ViewModels.ServerCenter;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Common;

internal static class UninstallPreviewChecks
{
    public static void VerifyArtifacts()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "deployment", "launcher", "src")))
            directory = directory.Parent;
        var root = directory?.FullName ?? throw new InvalidOperationException("Source deployment scripts required.");
        string Hash(string path, bool lf = false)
        {
            var bytes = File.ReadAllBytes(Path.Combine(root, "deployment", path));
            if (lf) bytes = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n"));
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        }
        foreach (var mode in Enum.GetValues<ServerInstallMode>())
        {
            var windows = mode is ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser;
            var launcher = Hash(windows ? "launcher/RelaxKonOS-Deploy.ps1" : "launcher/relaxkonos-deploy.sh");
            var engine = windows ? Hash("bootstrap/Uninstall-RelaxKonOS.ps1") :
                mode == ServerInstallMode.LinuxUser ? Hash("user/relaxkon", lf: true) : Hash("bootstrap/uninstall-relaxkonos.sh");
            foreach (var source in new[] { EngineSource.Bundled, EngineSource.Installed })
            {
                Check(UninstallRules.Resolve(PreviewEntry.RemoteSsh, mode, launcher, engine, source).Known);
                if (windows)
                {
                    // The deployment artifact includes its UTF-8 BOM in both digests.
                    var script = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(
                        Path.Combine(root, "deployment", "bootstrap", "Uninstall-RelaxKonOS.ps1")));
                    foreach (var ending in new[] { "\n", "\r\n" })
                    {
                        var bytes = System.Text.Encoding.UTF8.GetBytes(script.ReplaceLineEndings(ending));
                        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                        Check(UninstallRules.Resolve(PreviewEntry.RemoteSsh, mode, launcher, digest, source).Known);
                        Check(UninstallRules.Resolve(PreviewEntry.LocalWindows, mode, launcher, digest, source).Known);
                    }
                }
                Check(!UninstallRules.Resolve(PreviewEntry.RemoteSsh, mode, launcher, "unknown", source).Known);
                Check(UninstallRules.Resolve(PreviewEntry.LocalWindows, mode, launcher, engine, source).Known == windows);
            }
        }
        Console.WriteLine("PASS: Source launcher and engine digests for four modes.");
    }

    public static void Run()
    {
        string[] names = ["smb", "nginx", "frp", "mihomo"];
        foreach (var mode in Enum.GetValues<ServerInstallMode>())
        foreach (var retention in Enum.GetValues<ServerDataRetention>())
        for (var mask = 0; mask < 16; mask++)
        {
            var raw = string.Join(",", names.Where((_, i) => (mask & (1 << i)) != 0));
            var selection = new UninstallSelection(retention, (Removal)mask, SelectionOrigin.Initial);
            var user = mode == ServerInstallMode.LinuxUser;
            Check(selection.RequestComponents(mode) == (user ? "" : raw));
            var plan = UninstallSelection.Inspect(mode, retention, raw, true);
            Check(plan.Error == (user && mask != 0 ? SelectionError.UserMode : SelectionError.None));
            var expected = plan.Error != SelectionError.None || user ? Removal.None : (Removal)mask;
            Check(plan.Engine == expected);
            Check(plan.Skipped == (mode == ServerInstallMode.WindowsUser ? expected & Removal.Smb : Removal.None));
            var report = new UninstallReport(plan, ObservationOutcome.Complete, Disposition.Conditional, [], [], []);
            var text = new UninstallPreviewText((_, name) => name);
            var summary = text.Summary(new(Guid.NewGuid(), "input", DateTimeOffset.UnixEpoch, "known", report),
                mode, null, selection);
            var active = UninstallSelection.Format(expected & ~plan.Skipped);
            Check(summary.Split(Environment.NewLine).Contains(user ? "linuxuser" :
                active.Length == 0 ? "none" : "explicit · " + active));
            var remote = UninstallSelection.Inspect(mode, retention, selection.RequestComponents(mode), true);
            Check(user ? remote.Error == SelectionError.None && remote.Engine == Removal.None : remote == plan);
        }
        foreach (var mode in Enum.GetValues<ServerInstallMode>())
        {
            RemovalPlan Inspect(string value, bool confirmed = true) =>
                UninstallSelection.Inspect(mode, ServerDataRetention.Retain, value, confirmed);
            foreach (var bad in new[] { "smb,", ",frp", "frpc", "samba", "smb,smb", "smb,,nginx", " frp" })
                Check(Inspect(bad).Error != SelectionError.None);
            var linux = mode is ServerInstallMode.LinuxSystem or ServerInstallMode.LinuxUser;
            Check(Inspect("frps", false).Error == (linux ? SelectionError.Confirmation : SelectionError.InvalidComponent));
            Check(Inspect("SMB").Error == (linux ? SelectionError.InvalidComponent : SelectionError.None));
            Check(UninstallSelection.Inspect(mode, ServerDataRetention.Delete, "", false).Error == SelectionError.DataConfirmation);
            Check(UninstallSelection.Inspect(mode, ServerDataRetention.Retain, "smb", true, ServerDeploymentKind.Repair)
                .Error == SelectionError.WrongAction);
            if (!linux) Check(UninstallSelection.Local(ServerDataRetention.Delete).RequestComponents(mode) == "");
            Check(!UninstallRules.Resolve(PreviewEntry.RemoteSsh, mode, null, null, EngineSource.Unknown).Known);
        }

        var vm = new ServerCenterViewModel(null!, null!, null!, null!, null!, null!, null!,
            new LoginLocalizationService(new LocalLanguageStore()));
        vm.DeleteServerData = true;
        // P5: deleting platform data never implicitly selects any third-party component.
        Check(vm.CaptureUninstallSelection() == new UninstallSelection(ServerDataRetention.Delete, Removal.None, SelectionOrigin.Retention));
        vm.RemoveSmb = true;
        vm.RemoveNginx = true;
        vm.RemoveMihomo = true;
        var changed = vm.CaptureUninstallSelection();
        Check(changed.Retention == ServerDataRetention.Delete && changed.Origin == SelectionOrigin.Mihomo &&
            changed.RequestComponents(ServerInstallMode.WindowsSystem) == "smb,nginx,mihomo");
        Console.WriteLine("PASS: 128 decoupled uninstall combinations, invalid requests, platform order and independent UI selection.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Uninstall preview check failed at {line}.");
    }
}
