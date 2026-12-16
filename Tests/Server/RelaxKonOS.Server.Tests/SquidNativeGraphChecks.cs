using System.Text;
using RelaxKonOS.PrivilegedHelper;

internal sealed class SquidNativeGraphChecks : ISquidSource
{
    private const string Root = "/etc/squid/", Main = Root + "squid.conf", A = Root + "d/a.conf", B = Root + "d/b.conf";
    private readonly Dictionary<string, SquidSourceFile> files = [];
    private string[] matches = [B, A];
    private int reads;

    public Task<SquidSourceFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
    {
        reads++;
        if (path == Root + "denied") throw new UnauthorizedAccessException("private");
        return Task.FromResult(files.TryGetValue(path, out var file) ? file : throw new FileNotFoundException());
    }

    public Task<IReadOnlyList<string>> MatchAsync(string pattern, int remainingFiles, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(matches);

    internal static async Task RunAsync()
    {
        var source = new SquidNativeGraphChecks();
        void Put(string path, string text, string? identity = null) =>
            source.files[path] = new(identity ?? path, Encoding.UTF8.GetBytes(text));
        Task<SquidNativeGraph> Read() => SquidNativeGraph.ObserveAsync(source, Main, default);
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        const string config = "# 入口\r\n  http_port\t127.0.0.1:3128  # keep\r\ninclude /etc/squid/d/*.conf\n" +
            "http_access allow clients \\\n !blocked\ninclude /etc/squid/d/a.conf\nhttp_access deny all";
        Put(Main, config);
        Put(A, "acl clients src 192.0.2.0/24\ncustom_directive private\n");
        Put(B, "acl clients src 198.51.100.0/24\nhttp_access deny blocked\n");
        var graph = await Read();
        Check(graph.Revision?.Length == 64 && graph.Gaps.Count == 0 && graph.Sources.Count == 3 &&
            graph.Declarations.Select(x => x.Name).SequenceEqual(["http_port", "include", "acl", "http_access",
                "acl", "custom_directive", "http_access", "include", "acl", "custom_directive", "http_access"]),
            "Squid include or ACL order lost");
        var port = graph.Declarations[0];
        var bytes = graph.Sources[Main].Bytes;
        Check(port.Line == 2 && Encoding.UTF8.GetString(bytes, port.Start, port.Length) == "  http_port\t127.0.0.1:3128  # keep\r\n"
            && Encoding.UTF8.GetString(bytes, port.ArgumentOffset, 9) == "127.0.0.1", "Byte ranges lost");
        Check(graph.Declarations[6] is { Line: 4, Continued: true, ArgumentOffset: -1, Arguments: ["allow", "clients", "!blocked"] }
            && graph.Declarations[2].Path == B && graph.Declarations[4].Path == A &&
            !graph.Declarations[5].ToString().Contains("private"), "Continuation, identity or diagnostics");
        Check((await Read()).Revision == graph.Revision, "Unstable Squid revision");
        source.matches = [A, B];
        Check((await Read()).Revision != graph.Revision, "Include reorder invisible");
        source.matches = [B];
        Check((await Read()).Revision != graph.Revision, "Match set invisible");
        source.matches = [B, A];
        Put(Main, config, "replaced");
        Check((await Read()).Revision != graph.Revision, "Replacement invisible");
        Put(Main, config + "\n# changed");
        Check((await Read()).Revision != graph.Revision, "Raw byte change invisible");

        async Task Gap(string input, string code)
        {
            Put(Main, input);
            var result = await Read();
            Check(result.Revision == null && result.Gaps.Contains(code), "Missing Squid gap " + code);
        }
        var before = source.reads;
        await Gap("include /etc/squid/../other", "outside_or_dynamic");
        await Gap("include /etc/squid/$dynamic", "unsupported_syntax");
        Check(source.reads == before + 2, "Invalid include touched a child");
        await Gap("include /etc/squid/squid.conf", "cycle");
        Put(A, "", Main);
        await Gap("include " + A, "cycle");
        await Gap("include /etc/squid/missing", "unreadable");
        await Gap("include /etc/squid/denied", "denied");
        await Gap("acl a src \\", "continuation");
        await Gap("if condition\nendif", "unsupported_syntax");
        source.matches = [Root + "other/b.conf", Root + "d/.secret.conf", Root + "d/a.txt", B, B];
        await Gap("include /etc/squid/d/*.conf", "invalid_match");
        source.matches = [];
        await Gap(config, "empty_match");
        source.matches = Enumerable.Repeat(B, 128).ToArray();
        await Gap(config, "limit");
        for (var i = 0; i < 14; i++) Put(Root + i, "include " + Root + (i + 1));
        await Gap("include /etc/squid/0", "limit");
        await Gap(new string('a', 65537), "limit");
        await Gap(new string('\n', 32769), "limit");
        await Gap(new string('a', 4194305), "limit");
        source.files[Main] = new(Main, [0xff]);
        Check((await Read()).Gaps.Contains("encoding"), "Invalid encoding accepted");
        try { await SquidNativeGraph.ObserveAsync(source, Main, new CancellationToken(true)); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS Squid native graph order, byte ranges, identity, revision, gaps, limits and cancellation.");
    }
}
