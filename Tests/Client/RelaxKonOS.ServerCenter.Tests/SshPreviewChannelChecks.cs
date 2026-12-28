using System.Text;
using System.Text.Json;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.ServerCenter;

internal static class SshPreviewChannelChecks
{
    public static async Task RunAsync()
    {
        var binding = new PreviewTargetBinding(PreviewEntry.RemoteSsh, "example", 1, "fixture", "pin",
            ServerInstallMode.LinuxSystem, ServerInstallationId.NewId(), Version: "1.0");
        var command = SshNetServerCenterTransport.LinuxPreviewCommand();
        Check(command.StartsWith("/usr/bin/python3 -I -B -S -c '", StringComparison.Ordinal)
            && !command.Replace("policy=file(\"/etc/sudoers.d/relaxkonos-helpers\")", "", StringComparison.Ordinal)
                .Contains("sudo", StringComparison.Ordinal) && !command.Contains(binding.InstallationId!));
        var body = JsonSerializer.Serialize(new
        {
            mode = "LinuxSystem", id = binding.InstallationId, version = "1.0", engine = new string('a', 64),
            roots = new[] { new { kind = "Data", path = "/data", volume = "1" }, new { kind = "Program", path = "/app", volume = "1" } },
            resources = new[] { new { kind = "PostgreSql", path = "/data/pg", volume = "1" } },
            integrations = new[] { "Server", "Guardian", "ProxyExpiry", "Helper", "CertificateRenewal", "PostgreSqlSchedule", "SubscriptionRefresh" }.Select(kind =>
                new { kind, installed = true, associated = true, running = kind is "Server" or "CertificateRenewal" }),
            windowsConfiguration = (object?)null, unverified = new[] { "MySql" }, truncated = true,
            programShareConflict = false, dataShareConflict = false,
            cleanupPending = (bool?)null, guardianWorkloads = (bool?)null, guardianScriptsBusy = (bool?)null, dataBlocked = (bool?)null, nestedMihomo = (bool?)null, proxyServerRegistered = (bool?)null, offlineJobBlocked = (bool?)null,
            deployment = new { server = true, guardian = true, helper = true, tools = true, policy = true,
                pam = true, pamManaged = false, retained = true },
            mounted = new[] { "Data" }, payload = true, junction = "None", cleanup = true, manifest = (bool?)null, remnants = false
        });
        UninstallEvidence Parse(string json) => SshNetServerCenterTransport.ParsePreview(Encoding.UTF8.GetBytes(json), binding, "unknown");
        Check(Parse(body).Resources.Single().Resource == ResourceKind.PostgreSql);
        Check(Parse(body) is { ProgramShareConflict: Finding.Absent, DataShareConflict: Finding.Absent });
        var report = UninstallImpactEvaluator.Evaluate(new(binding, new(ServerDataRetention.Retain,
            Removal.None, SelectionOrigin.Initial), 1), Parse(body));
        Check(report.Impacts.Count(i => i.Effect == ImpactKind.Stop) == 2);
        Check(report.Impacts.Any(i => i.Effect == ImpactKind.Stop && i.Resource == ResourceKind.Server));
        Check(report.Impacts.Any(i => i.Effect == ImpactKind.Stop && i.Resource == ResourceKind.CertificateRenewal
            && i.Step == ActionStep.StopPlatform));
        foreach (var job in new[] { ResourceKind.CertificateRenewal, ResourceKind.PostgreSqlSchedule, ResourceKind.SubscriptionRefresh })
            Check(report.Impacts.Any(i => i.Resource == job && i.Effect == ImpactKind.Delete && i.Step == ActionStep.Integration));
        Check(report.Impacts.Any(i => i.Resource == ResourceKind.ProxyExpiry && i.Effect == ImpactKind.Delete));
        Check(report.Impacts.Any(i => i.Resource == ResourceKind.Guardian && i.Effect == ImpactKind.Delete));
        Check(!report.Impacts.Any(i => i.Resource == ResourceKind.NestedMount));
        Check(report.Issues.Any(i => i.Code == "uninstall.references.truncated"));
        Check(report.Impacts.Single(i => i.Resource == ResourceKind.MySql) is
            { Effect: ImpactKind.Unknown, Basis: Basis.Unverified, Location: null });
        Check(report.Impacts.Single(i => i.Effect == ImpactKind.CopyToData).Resource == ResourceKind.HostConfiguration);
        Check(report.Impacts.Single(i => i.Effect == ImpactKind.Replace).Resource == ResourceKind.RetainedEnvironment);
        Check(report.Impacts.Single(i => i.Resource == ResourceKind.PamPolicy).Effect == ImpactKind.Retain);
        var denied = UninstallImpactEvaluator.Evaluate(new(binding, new(ServerDataRetention.Retain,
            Removal.None, SelectionOrigin.Initial), 3), Parse(body.Replace("\"server\":true", "\"server\":null")
                .Replace("\"pamManaged\":false", "\"pamManaged\":null")));
        Check(denied.Issues.Any(i => i.Code == "uninstall.deployment.unknown") &&
            !denied.Impacts.Any(i => i.Effect is ImpactKind.Replace or ImpactKind.CopyToData) &&
            denied.Impacts.Single(i => i.Resource == ResourceKind.PamPolicy).Effect == ImpactKind.Unknown);
        Check(report.Impacts.Count(i => i.Effect == ImpactKind.Delete && i.Resource is ResourceKind.GuardianConfiguration
            or ResourceKind.HelperConfiguration or ResourceKind.HelperTools or ResourceKind.SudoPolicy) == 4);
        var deleting = UninstallImpactEvaluator.Evaluate(new(binding, new(ServerDataRetention.Delete,
            Removal.None, SelectionOrigin.Initial), 2), Parse(body));
        Check(deleting.Impacts.Any(i => i.Resource == ResourceKind.NestedMount && i.Location == RootRole.Data
            && i.Severity == Severity.Critical && i.Effect == ImpactKind.Unknown));
        Check(deleting.Issues.Any(i => i.Code == "uninstall.root.mount"));
        Check(!deleting.Impacts.Any(i => i.Effect is ImpactKind.CopyToData or ImpactKind.Replace));
        Check(deleting.Impacts.Single(i => i.Resource == ResourceKind.RetainedEnvironment).Step == ActionStep.Data);
        foreach (var bad in new[] { "{}", body.Replace("Helper", "Server"),
                     body.Replace("programShareConflict", "missing"), body.Replace("dataShareConflict", "missing"),
                     body.Replace("\"dataShareConflict\":false", "\"dataShareConflict\":true"), body.Replace("SubscriptionRefresh", "CertificateRenewal"), body.Replace("/data/pg", "/data/../escape"), body.Replace("PostgreSql", "123"),
                     body.Replace("[\"Data\"]", "null"), body.Replace("[\"Data\"]", "[\"UserBin\"]"),
                     body.Replace("[\"Data\"]", "[\"Data\",\"Data\"]"), body.Replace("\"mounted\":", "\"missing\":"),
                     body.Replace("PostgreSql", "NestedMount"), body.Replace("\"pam\":true", "\"pam\":false"),
                     body.Replace("MySql", "PamPolicy"), body.Replace("[\"MySql\"]", "[\"MySql\",\"MySql\"]"),
                     body.Replace("\"deployment\":", "\"removed\":"),
                     body.Replace("LinuxSystem", "LinuxUser"), body.Replace(binding.InstallationId!, "other"),
                     body.Insert(1, "\"id\":\"other\","), body.Insert(1, "\"unknown\":1,"), body.Replace("Program", "Data") })
        {
            try { Parse(bad); throw new Exception("Malformed SSH evidence accepted."); }
            catch (Exception error) when (error is JsonException or InvalidDataException) { }
        }
        using var ok = new CancellationTokenSource();
        var output = await SshNetServerCenterTransport.ReadPreviewOutputAsync(new MemoryStream("ok"u8.ToArray()),
            new MemoryStream("private"u8.ToArray()), ok);
        Check(output.SequenceEqual("ok"u8.ToArray()));
        using var over = new CancellationTokenSource();
        try
        {
            await SshNetServerCenterTransport.ReadPreviewOutputAsync(new MemoryStream(new byte[524289]),
                new MemoryStream(new byte[524288]), over);
            throw new Exception("Combined channel limit not enforced.");
        }
        catch (Exception e) when (over.IsCancellationRequested && e is InvalidDataException or OperationCanceledException) { }
        Console.WriteLine("PASS: Fixed Linux check, strict evidence decoding and combined SSH stream limit.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"SSH channel assertion failed at {line}.");
    }
}
