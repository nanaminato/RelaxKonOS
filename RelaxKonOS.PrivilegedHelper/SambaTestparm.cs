using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;

namespace RelaxKonOS.PrivilegedHelper;

[SupportedOSPlatform("linux")]
internal static class SambaTestparm
{
    private const string Tool = "/usr/bin/testparm";

    internal static async Task<bool> CandidateAsync(SambaSourceGraph graph, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        var nonce = Guid.NewGuid();
        var view = SambaCandidateTree.ValidationView(graph, nonce, token);
        if (view == null) return false;
        var directory = SambaCandidateTree.ValidationDirectory(nonce);
        var created = new List<string>();
        if (!SambaManagedFile.TrustedTestparm() || !SambaManagedFile.TrustedTempParent() || mkdir(directory, 0x1c0) != 0) return false;
        try
        {
            if (!SambaManagedFile.PrivateDirectory(directory)) return false;
            foreach (var (path, input) in view)
            {
                token.ThrowIfCancellationRequested();
                await using var stream = new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                });
                created.Add(path);
                await stream.WriteAsync(input.Bytes, token);
            }
            if (!await RunAsync(directory + "/0000.conf", token)) return false;
            foreach (var (path, input) in view)
            {
                var bytes = await File.ReadAllBytesAsync(path, token);
                if (!input.Bytes.Span.SequenceEqual(bytes)) return false;
            }
            return true;
        }
        finally
        {
            foreach (var path in created) File.Delete(path);
            Directory.Delete(directory);
        }
    }

    internal static Task<bool> LiveAsync(string entry, CancellationToken ct) =>
        SambaDiskSource.Allowed(entry) ? RunAsync(entry, ct) : Task.FromResult(false);

    private static async Task<bool> RunAsync(string entry, CancellationToken ct)
    {
        try { return await ExecuteAsync(entry, ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static async Task<bool> ExecuteAsync(string entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!SambaManagedFile.TrustedTestparm()) return false;
        var start = new ProcessStartInfo(Tool)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = "/",
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        TrustedProcessEnvironment.Apply(start);
        start.ArgumentList.Add("--suppress-prompt");
        start.ArgumentList.Add(entry);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var process = Process.Start(start) ?? throw new IOException("Samba validator unavailable.");
        try
        {
            process.StandardInput.Close();
            // testparm output can include complete configurations and account names.
            var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(output, errors);
            return process.ExitCode == 0;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int mkdir(string path, uint mode);
}
