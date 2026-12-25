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

    private sealed class SharedSave
    {
        public readonly TaskCompletionSource BothCopies = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CopyA, CopyB, Conflicts;
        public byte[]? Created;
        public readonly TaskCompletionSource Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private SharedSave? _shared;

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
            if (_shared is not null)
            {
                if (observed <= 2) return await next(context);
            }
            else if ((observed, _writes) is (1, 0) or (2, 2) or (3, 3) or (4, 4) or (5, 5))
                return await next(context);
        }
        if (path is not null && _shared is { } race && context.Arguments[0] is ConditionalFileWriteRequest copy
            && copy.Path == path + ".copy.txt" && copy.ExpectedVersion is null)
        {
            // Release both exclusive creates together. Neither client is assigned the winning path.
            if ((copy.Content.AsSpan().SequenceEqual("\uFEFF副本 A"u8) && Interlocked.Increment(ref race.CopyA) == 1)
                || (copy.Content.AsSpan().SequenceEqual("\uFEFF副本 B"u8) && Interlocked.Increment(ref race.CopyB) == 1))
            {
                if (Volatile.Read(ref race.CopyA) == 1 && Volatile.Read(ref race.CopyB) == 1)
                    race.BothCopies.TrySetResult();
                await race.BothCopies.Task.WaitAsync(TimeSpan.FromSeconds(30), context.HttpContext.RequestAborted);
                var response = await next(context);
                if (response is IStatusCodeHttpResult { StatusCode: 200 }
                    && Interlocked.CompareExchange(ref race.Created, copy.Content, null) is null) return response;
                if (response is IStatusCodeHttpResult { StatusCode: 409 }
                    && Interlocked.Increment(ref race.Conflicts) == 1) return response;
            }
            Interlocked.Increment(ref _unexpected);
            return Results.BadRequest();
        }
        if (path is not null && context.Arguments[0] is ConditionalFileWriteRequest write && write.Path == path)
        {
            var sequence = Interlocked.Increment(ref _writes);
            if (_shared is { } shared)
            {
                // Both real clients must submit the same baseline before either write can commit.
                var first = write.Content.AsSpan().SequenceEqual("\uFEFF保存\r\nwinner"u8);
                if (sequence <= 2 && (first || write.Content.AsSpan().SequenceEqual("\uFEFF草稿\r\npending"u8))
                    && write.ExpectedVersion == GitTextFileWrite.Version("\uFEFF原文\r\nbase"u8.ToArray()))
                {
                    if (!first) shared.Pending.TrySetResult();
                    var gate = first ? shared.Pending : shared.Committed;
                    await gate.Task.WaitAsync(TimeSpan.FromSeconds(30), context.HttpContext.RequestAborted);
                    var response = await next(context);
                    if (response is IStatusCodeHttpResult receipt && receipt.StatusCode == (first ? 200 : 409)
                        && File.ReadAllBytes(path).AsSpan().SequenceEqual("\uFEFF保存\r\nwinner"u8))
                    {
                        if (first) shared.Committed.TrySetResult();
                        return response;
                    }
                }
                Interlocked.Increment(ref _unexpected);
                return Results.BadRequest();
            }
            var (baseline, content, disk, code) = sequence switch
            {
                1 => ("base", "first", "base", 200),
                2 => ("first", "fails", "first", 503),
                3 => ("first", "saved", "first", 200),
                4 => ("saved", "split", "saved", 503),
                5 => ("saved", "draft", "spved", 409),
                6 when _reads == 5 => ("external", "reopened", "external", 200),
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
        async Task<int> RunChildAsync(string artifact, bool? firstWriter)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true,
                ArgumentList = { runner, "--editor-loopback-client", artifact }
            };
            foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("RK_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Missing desktop test process.");
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { Port = port, Secret = secret, Path = _path, FirstWriter = firstWriter }));
            child.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync();
                throw;
            }
            return child.ExitCode;
        }

        foreach (var name in new[] { "notepad", "codeeditor", "git" })
        {
            var artifact = Path.Combine(packages, $"relaxkonos.{name}.roapp");
            _path = Path.Combine(root.FullName, name + ".txt");
            File.WriteAllBytes(_path, "base"u8.ToArray());
            _reads = _writes = _unexpected = 0;
            var exitCode = await RunChildAsync(artifact, null);
            var expected = name == "git" ? "external" : "reopened";
            if (exitCode != 0 || _reads != 5 || _writes != (name == "git" ? 5 : 6) || _unexpected != 0
                || !File.ReadAllBytes(_path).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected)))
                throw new InvalidOperationException($"{name} child={exitCode} reads={_reads} writes={_writes} unexpected={_unexpected}");
            _path = null;
            Console.WriteLine($"PASS: {name} installed editor, real user-mode file GET, conditional 200, interrupted 503, verified receipt loss and 409, native bytes preserved.");
        }
        foreach (var first in new[] { "notepad", "codeeditor" })
        {
            _path = Path.Combine(root.FullName, first + " 共享 文件.txt");
            File.WriteAllBytes(_path, "\uFEFF原文\r\nbase"u8.ToArray());
            _reads = _writes = _unexpected = 0;
            _shared = new SharedSave();
            var exits = await Task.WhenAll(new[] { "notepad", "codeeditor" }.Select(name =>
                RunChildAsync(Path.Combine(packages, $"relaxkonos.{name}.roapp"), name == first)));
            if (exits.Any(code => code != 0) || _reads != 2 || _writes != 2 || _unexpected != 0
                || !_shared.Committed.Task.IsCompletedSuccessfully || !File.ReadAllBytes(_path).AsSpan().SequenceEqual("\uFEFF保存\r\nwinner"u8))
                throw new InvalidOperationException($"Shared save {first} first: exits={string.Join(",", exits)} reads={_reads} writes={_writes} unexpected={_unexpected}");
            if (_shared is not { CopyA: 1, CopyB: 1, Conflicts: 1, Created: { } created }
                || !File.ReadAllBytes(_path + ".copy.txt").AsSpan().SequenceEqual(created))
                throw new InvalidOperationException("Concurrent Save As did not preserve the unique winner.");
            _shared = null;
            _path = null;
            Console.WriteLine($"PASS: shared file, {first} first, installed editors returned 200 and 409 and preserved both drafts. Concurrent Save As created exactly one matching copy.");
        }
        if (root.GetFileSystemInfos().Length != 7) throw new InvalidOperationException("Unexpected editor staging files.");
    }
}
