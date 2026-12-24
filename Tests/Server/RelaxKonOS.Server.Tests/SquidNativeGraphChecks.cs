using System.Text;
using RelaxKonOS.Protocol.GatewayProxy;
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

    // Dedicated Debian/Ubuntu test VM only. Never replace or reload the fixture.
    internal static async Task ValidateLinuxAsync()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Linux fixture required");
        var before = await SquidLinuxSource.ObserveInstanceAsync(default);
        if (before.Instance is not { State: SquidServiceState.Stopped, Entry: Main, Identity: { } identity } ||
            before.Graph is not { Revision: { } revision } graph || graph.Sources.Count < 2 ||
            graph.Declarations.FirstOrDefault() is not { Name: "http_port", Arguments: ["127.0.0.1:3128"] })
            throw new InvalidOperationException("Expected stopped Squid with a loopback listener and includes");
        var staged = Directory.GetDirectories("/run", "squid-check-*").ToHashSet();
        var result = await SquidListenerValidation.ValidateAsync(identity, revision, 1, 12345, default);
        var after = await SquidLinuxSource.ObserveInstanceAsync(default);
        if (before.Instance != after.Instance || after.Graph?.Revision != revision ||
            !staged.SetEquals(Directory.GetDirectories("/run", "squid-check-*")))
            throw new Exception("Native validation affected the service, its input files or staging area");
        if (result is not { Outcome: SquidParseOutcome.Accepted, CandidateHash.Length: 64 })
            throw new Exception("Native Squid parse failed: " + result.Outcome);
        Console.WriteLine("PASS isolated native Squid parsing with unchanged stopped service, graph and staging area.");
    }

    // Invoked by Tests/Server/run-squid-source-linux.sh against a disposable tmpfs.
    internal static async Task RunLinuxAsync()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Linux fixture required");
        var source = new SquidLinuxSource();
        var graph = await SquidNativeGraph.ObserveAsync(source, Main, default);
        if (graph.Revision == null || !graph.Declarations.Select(d => d.Name)
            .SequenceEqual(["http_port", "include", "acl", "http_access"]) ||
            graph.Sources.Count != 3 || graph.Sources.Values.Any(f => string.IsNullOrEmpty(f.Stamp)) ||
            (await SquidNativeGraph.ObserveAsync(source, Main, default)).Revision != graph.Revision)
            throw new Exception("Linux Squid file identity, ordering or stable read failed");
        foreach (var denied in new[] { "linked.conf", "linked-dir/b.conf", "hardlink.conf", "pipe.conf", "writable.conf" })
        {
            var rejected = await SquidNativeGraph.ObserveAsync(source, Root + denied, default);
            if (rejected.Revision != null || !rejected.Gaps.Contains("denied") || rejected.Sources.Count != 0)
                throw new Exception("Expected protected source rejection: " + denied);
        }
        try { await source.ReadAsync(Main, 1, default); throw new Exception("Oversized read"); }
        catch (SquidSourceLimitException) { }
        Console.WriteLine("PASS Squid Linux pinned file and directory reads and rejected unsafe fixtures.");
    }

    private static void LinuxBoundary()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        if (SquidLinuxSource.NoFollow(System.Runtime.InteropServices.Architecture.X64) != 0x20000 ||
            SquidLinuxSource.NoFollow(System.Runtime.InteropServices.Architecture.Arm64) != 0x8000 ||
            !SquidLinuxSource.Trusted(0, 0x81a4, 1, false) || !SquidLinuxSource.Trusted(0, 0x41ed, 3, true) ||
            SquidLinuxSource.Trusted(0, 0xa1ff, 1, false) || SquidLinuxSource.Trusted(0, 0x11a4, 1, false) ||
            SquidLinuxSource.Trusted(1, 0x81a4, 1, false) || SquidLinuxSource.Trusted(0, 0x81a4, 2, false) ||
            SquidLinuxSource.Trusted(0, 0x81b4, 1, false) || SquidLinuxSource.Trusted(0, 0x41ef, 1, true))
            throw new Exception("Invalid Squid handle policy");
        if (!SquidLinuxSource.SelectMatches(["b.conf", ".hidden.conf", "a.CONF", "a.conf"], "*.conf", 2, default)
                .SequenceEqual(["a.conf", "b.conf"])) throw new Exception("Invalid Squid ordering");
        try { SquidLinuxSource.SelectMatches(["a", "b"], "*", 1, default); throw new Exception("Match overflow"); }
        catch (SquidSourceLimitException) { }
        try { SquidLinuxSource.SelectMatches(Enumerable.Repeat("a", 4097), "*.conf", 2, default); throw new Exception("Scan overflow"); }
        catch (SquidSourceLimitException) { }
        try { SquidLinuxSource.SelectMatches(["a"], "*", 1, cancelled.Token); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS Squid Linux metadata policy, architecture flags and bounded ordered filename matching.");
    }

    internal static async Task RunAsync()
    {
        LinuxBoundary();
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
        var projection = SquidDirectiveProjection.Create(graph);
        Check(projection.Items[0] is { Kind: SquidDirectiveKind.Listener, Port: 3128, Line: 2 } &&
            projection.Items[2].Group == projection.Items[4].Group && projection.Items[4].Group == projection.Items[8].Group &&
            projection.Items[2].Source != projection.Items[4].Source && projection.Items[4].Source == projection.Items[8].Source &&
            projection.Items[6] is { Order: 7, Category: "allow", Conditions: [{ Negated: false }, { Negated: true }] } &&
            projection.Items[6].Conditions![0].Group == projection.Items[2].Group &&
            projection.Items[6].Conditions![1].Group == projection.Items[3].Conditions![0].Group &&
            projection.Items[10].Conditions![0].BuiltIn == "all" && projection.Gaps.Contains("unresolved_acl") &&
            projection.Gaps.Contains("unclassified_directive"), "ACL references or directive order changed");
        Check((await Read()).Revision == graph.Revision, "Unstable Squid revision");
        source.matches = [A, B];
        Check((await Read()).Revision != graph.Revision, "Include reorder invisible");
        source.matches = [B];
        Check((await Read()).Revision != graph.Revision, "Match set invisible");
        source.matches = [B, A];
        source.files[Main] = source.files[Main] with { Stamp = "metadata-changed" };
        Check((await Read()).Revision != graph.Revision, "Metadata change invisible");
        Put(Main, config, "replaced");
        Check((await Read()).Revision != graph.Revision, "Replacement invisible");
        Put(Main, config + "\n# changed");
        Check((await Read()).Revision != graph.Revision, "Raw byte change invisible");

        var managed = SquidConfigurationRenderer.Preview(new SquidConfiguration
            { BindAddress = "::1", AccessMode = SquidAccessMode.Password }).Configuration!;
        Put(Main, managed);
        var recognized = SquidDirectiveProjection.Create(await Read());
        var instance = new SquidInstance(SquidServiceState.Stopped, Main, new string('A', 64));
        async Task<SquidListenerPatch?> Patch(SquidNativeGraph graph, int desired = 12345, int order = 1,
            string? identity = null, string? revision = null) =>
            await SquidListenerPatch.PrepareAsync(new(instance, graph, null), identity ?? instance.Identity!,
                revision ?? graph.Revision!, order, desired, default);
        var rendered = await Patch(await Read());
        Check(rendered != null && Encoding.UTF8.GetString(rendered.Candidate) ==
            managed.Replace("[::1]:3128", "[::1]:12345"), "Renderer IPv6 listener did not roundtrip");
        Check(recognized.Authentication == SquidAuthenticationSource.NcsaFile &&
            recognized.Items.Single(d => d.Kind == SquidDirectiveKind.Listener).Port == 3128 &&
            recognized.Items.Last(d => d.Kind == SquidDirectiveKind.Access).Category == "deny",
            "Project renderer authentication or IPv6 declaration missing");
        Put(Main, managed + "\ninclude /etc/squid/denied\n");
        Check(SquidDirectiveProjection.Create(await Read()).Authentication == SquidAuthenticationSource.Unknown,
            "Unreadable source incorrectly established the authentication backend");
        Put(Main, "auth_param basic program \"/private/handler\"\n");
        Check(SquidDirectiveProjection.Create(await Read()).Authentication == SquidAuthenticationSource.Unknown,
            "Opaque authentication directive declared no authentication");
        Put(Main, managed + "\nauth_param basic program /private/handler private-secret\n" +
            "acl private-name proxy_auth private-user\nhttp_access allow private-name\nhttp_port host:9999\n");
        var mixed = SquidDirectiveProjection.Create(await Read());
        var safe = System.Text.Json.JsonSerializer.Serialize(mixed.Items);
        Check(mixed.Authentication == SquidAuthenticationSource.Unknown && mixed.Gaps.Contains("authentication_unknown") &&
            mixed.Gaps.Contains("complex_listener") && !safe.Contains("private") && !safe.Contains("/etc/") &&
            !safe.Contains("relaxkonos.passwd"), "Unknown backend promoted or leaked secret material");
        Put(Main, "acl a src 192.0.2.0/24\nacl a dst 198.51.100.0/24\nhttp_access allow !!a\n");
        var unsupported = SquidDirectiveProjection.Create(await Read());
        Check(unsupported.Gaps.Contains("conflicting_acl") && unsupported.Gaps.Contains("unsupported_access") &&
            unsupported.Items.Last().Conditions == null, "Malformed rule partially accepted");
        Console.WriteLine("PASS Squid ordered directive projection, repeated ACL references, negation and authentication privacy.");

        const string patchable = "# 中文 3128\r\n\thttp_port  127.0.0.1:3128\t# 3128\r\ninclude /etc/squid/d/*.conf\n" +
            "http_access allow clients \\\n !blocked\nhttp_access deny all";
        Put(Main, patchable);
        Put(A, "acl clients src 192.0.2.0/24\n");
        Put(B, "acl blocked dst 203.0.113.0/24\n");
        var original = await Read();
        var patch = await Patch(original);
        Check(patch is { PreviousPort: 3128, DesiredPort: 12345 } &&
            patch.Candidate.SequenceEqual(Encoding.UTF8.GetBytes(patchable.Replace(":3128", ":12345"))) &&
            source.files[Main].Bytes.SequenceEqual(Encoding.UTF8.GetBytes(patchable)) &&
            !patch.ToString().Contains(Main), "Candidate touched non-target bytes or original content");
        var bound = instance with { BinaryStamp = "verified-binary" };
        async Task<SquidValidationTree?> Stage(SquidNativeGraph graph) =>
            await SquidValidationTree.BuildAsync(new(bound, graph, null), bound.Identity!, graph.Revision!, 1, 12345, default);
        Check(await Stage(original) == null, "Different wildcard order was accepted");
        source.matches = [A, B];
        var ordered = await Read();
        var bundle = await Stage(ordered) ?? throw new Exception("Equivalent validation graph rejected");
        var command = SquidLinuxSource.ParseCommand("/usr/sbin/squid-gnutls", "/run/test-fixture", bundle.Entry);
        var args = command.ArgumentList.ToArray();
        Check(command.FileName == "/usr/bin/bwrap" && !command.UseShellExecute && command.RedirectStandardInput &&
            args.Contains("--unshare-net") && args.Contains("--unshare-user") && args.Contains("--die-with-parent") &&
            !args.Contains("--bind") && !args.Contains("/etc/squid") && !args.Contains("--proc") &&
            !args.Contains("/proc") && args.Contains("--unshare-pid") &&
            args[(Array.IndexOf(args, "/run/test-fixture") - 1)..].Take(3).SequenceEqual(["--ro-bind", "/run/test-fixture", "/etc"]) &&
            args.TakeLast(6).SequenceEqual(["--", "/usr/sbin/squid-gnutls", "-f", Main, "-k", "parse"]),
            "Native validation escaped the isolated read-only tree");
        const string owners = "squid: /usr/sbin/squid-gnutls\nbubblewrap: /usr/bin/bwrap\n";
        Check(SquidLinuxSource.ValidatorPackage(owners, "/usr/sbin/squid-gnutls") == "squid" &&
            SquidLinuxSource.ValidatorPackage(owners.Replace("bubblewrap", "other"), "/usr/sbin/squid-gnutls") == null &&
            SquidLinuxSource.ValidatorPackage(owners, "/tmp/squid") == null &&
            SquidLinuxSource.Accepted(0, "", "parse finished") && !SquidLinuxSource.Accepted(1, "", "") &&
            !SquidLinuxSource.Accepted(0, new string('x', 20000) + "FATAL: private", "") &&
            !SquidLinuxSource.Accepted(0, "", "ERROR: private"), "Invalid native validator or diagnostics accepted");
        if (!OperatingSystem.IsLinux())
            Check(await SquidLinuxSource.ParseAsync(bundle, default) == SquidParseOutcome.Unavailable, "Unsupported validation platform");
        var probes = 0;
        var calls = 0;
        var sample = new SquidObservation(bound, ordered, null);
        async Task<SquidListenerValidation> Validate(SquidObservation last, SquidParseOutcome result,
            string? expected = null)
        {
            probes = calls = 0;
            return await SquidListenerValidation.CheckAsync(bound.Identity!, expected ?? ordered.Revision!, 1, 12345,
                _ => Task.FromResult(++probes == 1 ? sample : last),
                (_, _) => { calls++; return Task.FromResult(result); }, default);
        }
        Check((await Validate(sample, SquidParseOutcome.Accepted)).CandidateHash == bundle.CandidateHash &&
            probes == 2 && calls == 1, "Validation did not recheck service and graph");
        Check((await Validate(sample, SquidParseOutcome.Accepted, new('B', 64))).CandidateHash == null && calls == 0,
            "Stale graph reached native validation");
        Check(await Validate(sample with { Graph = original }, SquidParseOutcome.Accepted) is
            { Outcome: SquidParseOutcome.Changed, CandidateHash: null }, "Changed graph retained validation");
        Check(await Validate(sample with { Instance = bound with { BinaryStamp = "replacement" } }, SquidParseOutcome.Accepted)
            is { Outcome: SquidParseOutcome.Changed, CandidateHash: null }, "Changed binary retained validation");
        foreach (var result in new[] { SquidParseOutcome.Rejected, SquidParseOutcome.Unavailable, SquidParseOutcome.TimedOut })
            Check(await Validate(sample, result) == new SquidListenerValidation(result) && probes == 1 && calls == 1,
                "Unsuccessful parse returned validation evidence");
        Console.WriteLine("PASS Squid isolated validator command, package ownership, failure states and post-parse drift.");
        var privateRoot = Directory.CreateTempSubdirectory("squid-parse-");
        try
        {
            var originalAcl = source.files[A].Bytes.ToArray();
            source.files[A].Bytes[0] = (byte)'x';
            await bundle.MaterializeAsync(privateRoot.FullName, default);
            var stagedEntry = await File.ReadAllBytesAsync(Path.Combine(privateRoot.FullName, "squid.conf"));
            var stagedAcl = await File.ReadAllBytesAsync(Path.Combine(privateRoot.FullName, "d", "a.conf"));
            Check(stagedEntry.SequenceEqual(patch!.Candidate) && stagedAcl.SequenceEqual(originalAcl) &&
                Directory.GetFiles(privateRoot.FullName, "*", SearchOption.AllDirectories).Length == 3 &&
                bundle.CandidateHash == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stagedEntry)),
                "Validation used live bytes or omitted original files");
            try { await bundle.MaterializeAsync(privateRoot.FullName, default); throw new Exception("Overwrote staging tree"); }
            catch (IOException) { }
            Check(await Stage(ordered) == null, "Changed inputs accepted by validation");
            Put(A, Encoding.UTF8.GetString(originalAcl));
        }
        finally { privateRoot.Delete(true); }
        source.matches = [B, A];
        Console.WriteLine("PASS Squid frozen validation tree, wildcard equivalence, private materialization and drift.");
        Check(await Patch(original, 3128) == null && await Patch(original, 80) == null &&
            await Patch(original, 65536) == null && await Patch(original, order: 3) == null &&
            await Patch(original, identity: new('B', 64)) == null && await Patch(original, revision: new('C', 64)) == null,
            "Wrong target, stale evidence or invalid port accepted");
        Put(A, "acl clients src 192.0.2.0/25\n");
        Check(await Patch(await Read(), revision: original.Revision) == null, "Changed ACL dependency ignored");
        original.Sources[Main].Bytes[0] = (byte)'x';
        Check(await Patch(original) == null, "Mutable captured bytes bypassed revision");
        foreach (var rejected in new[] { "http_port 3128\nhttp_port 8080", "http_port 3128 intercept",
            "http_port 3128\nacl local localport 3128", "http_port 3128\nunknown_directive 3128",
            "http_port 3128\nauth_param basic program /private/custom", "http_port 3128#ambiguous",
            "http_port 3128\ninclude /etc/squid/missing", "http_port 3128\nhttp_access allow not_defined" })
        {
            Put(Main, rejected);
            Check(await Patch(await Read()) == null, "Unsupported listener or dependency accepted");
        }
        Put(A, "http_port 3128");
        Put(Main, "include " + A);
        Check(await Patch(await Read(), order: 2) == null, "Included listener may be shared");
        Put(Main, "http_port 12345");
        Check((await Patch(await Read(), 3128))?.Candidate.SequenceEqual("http_port 3128"u8.ToArray()) == true,
            "Shorter port at end of file changed trailing bytes");
        Console.WriteLine("PASS Squid literal port candidates, preserved include graph, scoped revisions and untouched bytes.");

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
