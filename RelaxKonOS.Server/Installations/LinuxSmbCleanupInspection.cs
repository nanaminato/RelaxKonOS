using System.Diagnostics;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Installations;

// Per maintenance operation. Linux publishes only reviewed external patches.
// A verified empty owned set passes. No SMB configuration is deleted here.
internal sealed class LinuxSmbCleanupInspection(string dataRoot) : ISmbCleanupInspection
{
    private sealed record Snapshot(string Revision, string PhysicalDataRoot, ShareReference[] Items);
    private string? revision;
    private string? databaseIdentity;

    internal static bool LedgersEmpty(string root) => InspectLedger(root) is not null;

    private static string? InspectLedger(string root)
    {
        try
        {
            var path = Path.Combine(root, "server", "relaxkonos.db");
            var reader = new PinnedDirectoryReader([root]);
            var before = reader.IdentifySharedFile(path);
            return PurgeSafety.LinuxSmbSettled(path) && before == reader.IdentifySharedFile(path) ? before : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException
            or NotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            return null;
        }
    }

    public Task<ShareOwnership> ListOwnedForCleanupAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var current = InspectLedger(dataRoot);
        databaseIdentity ??= current;
        return Task.FromResult(new ShareOwnership(revision != null && current != null && current == databaseIdentity, []));
    }

    // Take the same standalone Python probe as the installer. Only read the compiled
    // resource, never the installed script, a client-supplied path or an environment variable.
    internal static string Probe()
    {
        using var resource = typeof(LinuxSmbCleanupInspection).Assembly
            .GetManifestResourceStream("RelaxKonOS.LinuxSystemUninstall") ?? throw new InvalidDataException();
        using var reader = new StreamReader(resource);
        var text = reader.ReadToEnd().ReplaceLineEndings("\n");
        const string start = "<<'SAMBA'\n";
        var index = text.IndexOf(start, StringComparison.Ordinal);
        if (index < 0 || index != text.LastIndexOf(start, StringComparison.Ordinal)) throw new InvalidDataException();
        index += start.Length;
        var end = text.IndexOf("\nSAMBA\n", index, StringComparison.Ordinal);
        return end <= index ? throw new InvalidDataException() : text[index..end];
    }

    public async Task<ShareReferences> ObserveShareReferencesAsync(string root, CancellationToken ct)
    {
        var unknown = new ShareReferences(false, null, []);
        if (!OperatingSystem.IsLinux() || dataRoot != root || !ManagedComponentCleanup.IsAuthorized()) return unknown;
        var program = Path.GetFullPath("../../..", AppContext.BaseDirectory);
        var start = new ProcessStartInfo("/usr/bin/python3")
        {
            UseShellExecute = false, WorkingDirectory = "/", RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            ArgumentList = { "-I", "-B", "-S", "-", program, dataRoot, "true", "false", "smb", "references" }
        };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(35));
        using var process = new Process { StartInfo = start };
        if (!process.Start()) return unknown;
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, budget.Token);
            await process.StandardInput.WriteAsync(Probe().AsMemory(), budget.Token);
            process.StandardInput.Close();
            var bytes = new byte[1048578];
            var length = await process.StandardOutput.BaseStream.ReadAtLeastAsync(bytes, bytes.Length,
                throwOnEndOfStream: false, cancellationToken: budget.Token);
            if (length == bytes.Length) return unknown;
            await process.WaitForExitAsync(budget.Token);
            await errors;
            if (process.ExitCode != 0) return unknown;
            var current = JsonSerializer.Deserialize<Snapshot>(bytes.AsSpan(0, length));
            if (current is not { Revision.Length: 64, Items: not null } || current.PhysicalDataRoot != dataRoot ||
                !current.Revision.All(char.IsAsciiHexDigitLower) ||
                current.Items.Any(i => i == null || i.Snapshot != current.Revision)) return unknown;
            revision ??= current.Revision;
            return new(revision == current.Revision, current.PhysicalDataRoot, current.Items);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return unknown; }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
