using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Client.ViewModels.ServerCenter;
using RelaxKonOS.Protocol.ServerCenter;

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
            var deleting = retention == ServerDataRetention.Delete;
            var partial = deleting && mask is > 0 and < 15;
            Check(selection.RequestComponents(mode) == (user ? "" : raw));
            var plan = UninstallSelection.Inspect(mode, retention, raw, true);
            Check(plan.Error == (partial ? SelectionError.PartialDelete :
                user && mask != 0 ? SelectionError.UserMode : SelectionError.None));
            var expected = plan.Error != SelectionError.None || user ? Removal.None : deleting ? Removal.All : (Removal)mask;
            Check(plan.Engine == expected && plan.ImplicitAll == (deleting && !user && mask == 0));
            Check(plan.Skipped == (mode == ServerInstallMode.WindowsUser ? expected & Removal.Smb : Removal.None));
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
        Check(vm.CaptureUninstallSelection() == new UninstallSelection(ServerDataRetention.Delete, Removal.All, SelectionOrigin.Retention));
        vm.RemoveFrp = false;
        var changed = vm.CaptureUninstallSelection();
        Check(changed.Retention == ServerDataRetention.Retain && changed.Origin == SelectionOrigin.Frp &&
            changed.RequestComponents(ServerInstallMode.WindowsSystem) == "smb,nginx,mihomo");
        Console.WriteLine("PASS: 128 uninstall combinations, invalid requests, platform order and UI linkage.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Uninstall preview check failed at {line}.");
    }
}
