using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RelaxKonOS.Server.Installations;

internal sealed class WindowsSmbCleanupInspection(string dataRoot) : EmptySmbCleanupInspection(dataRoot)
{
    private sealed record Folder(string Path, string PhysicalPath);
    private sealed record Snapshot(string PhysicalDataRoot, Folder[] Items);
    private string? revision;
    protected override bool HasSnapshot => revision != null;

    // Use the bootstrap's fixed read-only implementation. Never load a script
    // from the installation, a user profile or the caller's module directory.
    internal static string Probe()
    {
        using var resource = typeof(WindowsSmbCleanupInspection).Assembly
            .GetManifestResourceStream("RelaxKonOS.WindowsSystemUninstall") ?? throw new InvalidDataException();
        using var reader = new StreamReader(resource);
        var text = reader.ReadToEnd().ReplaceLineEndings("\n");
        string Block(string start, string end)
        {
            var first = text.IndexOf(start, StringComparison.Ordinal);
            var last = text.IndexOf(end, StringComparison.Ordinal);
            if (first < 0 || last <= first || first != text.LastIndexOf(start, StringComparison.Ordinal) ||
                last != text.LastIndexOf(end, StringComparison.Ordinal)) throw new InvalidDataException();
            return text[first..last];
        }
        return "$ErrorActionPreference='Stop'\n$ProgressPreference='SilentlyContinue'\n" +
            Block("if (-not ('RelaxKonOS.UninstallDirectory'", "function Get-PhysicalDirectory(") +
            Block("function Get-ActiveSmbFolders {", "function Assert-SharedFoldersDetached(") +
            """
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            $folders = @(foreach ($folder in @(Get-SharedFolderPaths)) {
                if ($folder -notmatch '^[A-Za-z]:\\' -or $folder.Substring(2).Contains(':')) { throw 'Nonlocal share.' }
                @{Path=[IO.Path]::GetFullPath($folder);PhysicalPath=[RelaxKonOS.UninstallDirectory]::PhysicalPath($folder)}
            })
            $root = [RelaxKonOS.UninstallDirectory]::PhysicalPath($env:RK_SMB_ROOT)
            [Console]::Write((ConvertTo-Json -InputObject @{PhysicalDataRoot=$root;Items=$folders} -Depth 4 -Compress))
            """;
    }

    public override async Task<ShareReferences> ObserveShareReferencesAsync(string root, CancellationToken ct)
    {
        var unknown = new ShareReferences(false, null, []);
        if (!OperatingSystem.IsWindows() || DataRoot != root || !ManagedComponentCleanup.IsAuthorized()) return unknown;
        var directory = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0");
        var start = new ProcessStartInfo(Path.Combine(directory, "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(Probe())) }
        };
        start.Environment.Clear();
        start.Environment["SystemRoot"] = start.Environment["WINDIR"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["PATH"] = Environment.SystemDirectory;
        start.Environment["PSModulePath"] = Path.Combine(directory, "Modules");
        start.Environment["RK_SMB_ROOT"] = root;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(35));
        using var process = new Process { StartInfo = start };
        if (!process.Start()) return unknown;
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, budget.Token);
            var bytes = new byte[1048577];
            var length = await process.StandardOutput.BaseStream.ReadAtLeastAsync(bytes, bytes.Length,
                throwOnEndOfStream: false, cancellationToken: budget.Token);
            if (length == bytes.Length) return unknown;
            await process.WaitForExitAsync(budget.Token);
            await errors;
            if (process.ExitCode != 0) return unknown;
            var snapshot = JsonSerializer.Deserialize<Snapshot>(bytes.AsSpan(0, length));
            if (snapshot is not { PhysicalDataRoot.Length: > 0, Items: not null } ||
                snapshot.Items.Any(i => i is not { Path.Length: > 0, PhysicalPath.Length: > 0 })) return unknown;
            // Multiple providers can report the same folder. Compare the full
            // multiset across observations without exposing these paths in a receipt.
            var ordered = snapshot.Items.OrderBy(i => i.Path, StringComparer.Ordinal)
                .ThenBy(i => i.PhysicalPath, StringComparer.Ordinal).ToArray();
            var current = Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(snapshot with { Items = ordered })));
            revision ??= current;
            return new(current == revision, snapshot.PhysicalDataRoot,
                ordered.Select((i, n) => new ShareReference($"folder-{n}", current, i.Path, i.PhysicalPath)).ToArray());
        }
        catch (JsonException) { return unknown; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return unknown; }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
