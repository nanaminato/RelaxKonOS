using System.Diagnostics;
using System.Reflection;
using System.Text;
using RelaxKonOS.Server.Files;
using Microsoft.AspNetCore.Http;
using RelaxKonOS.Protocol.Git;

internal sealed class InstalledEditorHttpChecks : IEndpointFilter
{
    private string? _path;
    private int _reads, _writes, _unexpected;

    // Inject failures only at the test service boundary, leaving HTTP error mapping intact.
    public class InterruptedWrite : DispatchProxy
    {
        public string Target = "";
        public int Prefix;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IFileService.WriteFileIfMatchAsync) || args?[0] is not string path
                || path != Target || args[1] is not byte[] bytes)
                throw new InvalidOperationException("Unexpected fault fixture call.");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
            if (Prefix > 0) file.Write(bytes, 0, Prefix);
            file.Flush(true);
            throw new IOException("Injected editor write interruption.");
        }
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var path = _path;
        if (path is not null && context.Arguments[0] is string read && read == path &&
            HttpMethods.IsGet(context.HttpContext.Request.Method))
        {
            var observed = Interlocked.Increment(ref _reads);
            if ((observed, _writes) is (1, 0) or (2, 2) or (3, 3) or (4, 4) or (5, 5))
                return await next(context);
        }
        if (path is not null && context.Arguments[0] is ConditionalFileWriteRequest write && write.Path == path)
        {
            var sequence = Interlocked.Increment(ref _writes);
            var (baseline, content, disk, code) = sequence switch
            {
                1 => ("base", "first", "base", 200),
                2 => ("first", "fails", "first", 503),
                3 => ("first", "saved", "first", 200),
                4 => ("saved", "split", "saved", 503),
                5 => ("saved", "draft", "spved", 409),
                _ => ("", "", "", 0)
            };
            if (code != 0 && write.ExpectedVersion == GitTextFileWrite.Version(Encoding.UTF8.GetBytes(baseline))
                && write.Content.SequenceEqual(Encoding.UTF8.GetBytes(content)) && File.ReadAllText(path) == disk)
            {
                if (sequence is 2 or 4)
                {
                    var service = DispatchProxy.Create<IFileService, InterruptedWrite>();
                    var fault = (InterruptedWrite)service;
                    fault.Target = path;
                    fault.Prefix = sequence == 2 ? 0 : 2;
                    context.Arguments[1] = service;
                }
                if (sequence == 5) File.WriteAllBytes(path, "external"u8.ToArray());
                var result = await next(context);
                if (result is IStatusCodeHttpResult status && status.StatusCode == code)
                {
                    // A completed commit loses its successful response at the HTTP boundary.
                    if (sequence == 3) return Results.StatusCode(503);
                    return result;
                }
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
            if (child.ExitCode != 0 || _reads != (name == "git" ? 5 : 4) || _writes != 5 || _unexpected != 0
                || !File.ReadAllBytes(_path).AsSpan().SequenceEqual("external"u8))
                throw new InvalidOperationException($"{name} child={child.ExitCode} reads={_reads} writes={_writes} unexpected={_unexpected}");
            _path = null;
            Console.WriteLine($"PASS: {name} installed editor, real user-mode file GET, conditional 200, interrupted 503, verified receipt loss and 409, native bytes preserved.");
        }
        if (root.GetFileSystemInfos().Length != 3) throw new InvalidOperationException("Unexpected editor staging files.");
    }
}
