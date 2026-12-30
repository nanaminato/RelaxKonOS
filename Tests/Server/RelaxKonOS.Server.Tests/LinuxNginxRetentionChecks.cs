using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.WebServer;
using static TestAssert;

[SupportedOSPlatform("linux")]
internal static class LinuxNginxRetentionChecks
{
    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string existing, string alias);

    internal static async Task RunAsync(string platform)
    {
        if (!Regex.IsMatch(platform, @"\A/var/tmp/rk-nginx-storage-[a-z0-9_]{8}/inventory\z"))
            throw new InvalidDataException();
        var storage = new LinuxNginxRetention(platform);
        var marker = Path.Combine(storage.Root, LinuxNginxRetention.Marker);
        var witness = Path.Combine(storage.Root, LinuxNginxRetention.Witness);
        var site = Path.Combine(storage.Root, "site");
        var alias = Path.Combine(storage.Root, "alias");
        var first = storage.Capture(true, false);
        Assert(first.Tree is { Files: 1, Directories: 1, Bytes: 4 } && File.ReadAllText(site) == "data" &&
            File.ReadAllText(marker) == NginxManagedPaths.MarkerContent, "Unexpected test files.");

        async Task Refuse(Func<Task> operation)
        {
            try { await operation(); }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("Expected retention refusal.");
        }

        Task FailBeforePackage() => storage.RemovePackageAsync(
            () => throw new InvalidOperationException("Should not run dpkg."), () => true);
        File.CreateSymbolicLink(alias, site);
        await Refuse(FailBeforePackage);
        File.Delete(alias);
        Assert(Link(site, alias) == 0, "Hard link unavailable.");
        await Refuse(FailBeforePackage);
        File.Delete(alias);
        File.WriteAllText(alias, "foreign");
        await Refuse(FailBeforePackage);
        File.Delete(alias);
        Console.WriteLine("PASS Linux Nginx links and foreign ownership refused before package callback");

        var refused = await storage.RemovePackageAsync(() => Task.FromResult(new PrivilegedOperationResult(false)), () => true);
        Assert(!refused.Success && !File.Exists(witness), "Failed package recorded a successful inventory.");
        Task<PrivilegedOperationResult> Success() => Task.FromResult(new PrivilegedOperationResult(true));
        await Refuse(() => storage.RemovePackageAsync(Success, () => true));
        bool installed = true;
        await Refuse(() => storage.RemovePackageAsync(() =>
        {
            File.WriteAllText(site, "edit");
            installed = false;
            return Success();
        }, () => installed));
        Assert(!File.Exists(witness) && File.ReadAllText(site) == "edit", "Site drift generated a receipt.");
        File.WriteAllText(site, "data");
        Console.WriteLine("PASS failure, surviving program and changed site produced no Helper witness");

        installed = true;
        var success = await storage.RemovePackageAsync(() =>
        {
            installed = false;
            return Success();
        }, () => installed);
        Assert(success.Success && storage.ReadReceipt().Tree == first.Tree, "Unexpected retained summary.");
        await Refuse(FailBeforePackage);
        using var claim = NginxPackageMarker.Acquire(storage.Root) ?? throw new IOException();
        Assert(claim.Release(), "Could not release package marker.");
        var reopened = new LinuxNginxRetention(platform);
        var receipt = reopened.ReadReceipt();
        Assert(receipt.Tree == reopened.Capture(false, true).Tree && receipt.Tree == first.Tree,
            "Receipt changed when the package marker was removed.");
        File.WriteAllText(site, "edit");
        Assert(receipt.Tree != reopened.Capture(false, true).Tree, "Unreviewed changes were accepted.");
        File.WriteAllText(site, "data");
        File.SetUnixFileMode(witness, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        await Refuse(() => Task.FromResult(reopened.ReadReceipt()));
        File.SetUnixFileMode(witness, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        Assert(reopened.ReadReceipt() == receipt && File.ReadAllText(site) == "data", "Protected site lost.");
        Console.WriteLine("PASS protected Linux Nginx inventory reopened after marker release and detected later drift");
    }
}
