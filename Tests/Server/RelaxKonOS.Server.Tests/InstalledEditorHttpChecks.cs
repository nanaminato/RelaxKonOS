using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using RelaxKonOS.Protocol.Git;

internal sealed class InstalledEditorHttpChecks : IEndpointFilter
{
    private string? _path;
    private int _reads, _writes, _unexpected;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var path = _path;
        if (path is not null && context.Arguments[0] is string read && read == path &&
            HttpMethods.IsGet(context.HttpContext.Request.Method))
        {
            Interlocked.Increment(ref _reads);
            return await next(context);
        }
        if (path is not null && context.Arguments[0] is ConditionalFileWriteRequest write && write.Path == path)
        {
            var sequence = Interlocked.Increment(ref _writes);
            var expected = sequence == 1 ? "base"u8.ToArray() : "first"u8.ToArray();
            if (sequence <= 2 && write.ExpectedVersion == GitTextFileWrite.Version(expected)
                && write.Content.SequenceEqual(sequence == 1 ? "first"u8.ToArray() : "draft"u8.ToArray())
                && File.ReadAllBytes(path).SequenceEqual(expected))
            {
                // Native writer wins after the second request was formed but before the real endpoint evaluates it.
                if (sequence == 2) File.WriteAllBytes(path, "external"u8.ToArray());
                var result = await next(context);
                if (result is IStatusCodeHttpResult status && status.StatusCode == (sequence == 1 ? 200 : 409))
                    return result;
            }
        }
        Interlocked.Increment(ref _unexpected);
        return Results.BadRequest();
    }

    public async Task RunAsync(string packages, DirectoryInfo root, int port, string secret)
    {
        var runner = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../Client/RelaxKonOS.WindowPreviews.Tests/bin/Release/net10.0/RelaxKonOS.WindowPreviews.Tests.dll"));
        if (!File.Exists(runner)) throw new FileNotFoundException("Build WindowPreviews in Release first.", runner);
        foreach (var name in new[] { "notepad", "codeeditor", "git" })
        {
            var artifact = Path.Combine(packages, $"relaxkonos.{name}.roapp");
            _path = Path.Combine(root.FullName, name + ".txt");
            File.WriteAllBytes(_path, "base"u8.ToArray());
            _reads = _writes = _unexpected = 0;
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true,
                ArgumentList = { runner, "--editor-loopback-client", artifact }
            };
            foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("RK_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Missing desktop test process.");
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { Port = port, Secret = secret, Path = _path }));
            child.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync();
                throw;
            }
            if (child.ExitCode != 0 || _reads != (name == "git" ? 2 : 1) || _writes != 2 || _unexpected != 0
                || !File.ReadAllBytes(_path).AsSpan().SequenceEqual("external"u8))
                throw new InvalidOperationException($"{name} child={child.ExitCode} reads={_reads} writes={_writes} unexpected={_unexpected}");
            _path = null;
            Console.WriteLine($"PASS: {name} installed editor, real user-mode file GET, conditional 200 and 409, native bytes preserved.");
        }
        if (root.GetFileSystemInfos().Length != 3) throw new InvalidOperationException("Unexpected editor staging files.");
    }
}
