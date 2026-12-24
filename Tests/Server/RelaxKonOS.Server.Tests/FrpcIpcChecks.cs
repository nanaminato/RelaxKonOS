using System.Text.Json;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Tunnels;

internal sealed class FrpcIpcChecks : IPrivilegedOperationTransport, IServerModeResolver
{
    public ServerMode Mode { get; private set; } = ServerMode.System;
    public bool Supports(ServerHostFeature feature) => true;
    public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
    private Guid generation = Guid.NewGuid();
    private int calls;
    private string? fault;
    private byte[]? borrowed;
    private const string Secret = "fixture-private-token";
    private const string Path = "/private/frp/active.toml";

    private Task<(FrpcSample, FrpcConfiguration?)> Sample(FrpcServiceQuery query, CancellationToken ct)
    {
        calls++;
        var owner = query.Owner == FrpcServiceOwner.LinuxSystemd ? FrpcOwner.LinuxSystemd : FrpcOwner.WindowsComponent;
        var sample = new FrpcSample(owner, query.Target.ToString("N"), "private-generation", 42, 100, "binary",
            "file", new('B', 64), Path, ["-c", Path], true, true);
        if (fault == "failure") throw new IOException(Secret);
        if (fault == "wrong-service") sample = sample with { Service = Guid.NewGuid().ToString("N") };
        if (fault == "owner") sample = sample with { Owner = FrpcOwner.ServerChild };
        var text = WindowsRuntimeConfigurationWriter.Client(new("private.example.test", 7000, TunnelTlsMode.Force,
            Secret, [new("app", TunnelProtocol.Tcp, "127.0.0.1", 80, 8080, null, true, false)]), null);
        return Task.FromResult((sample, fault == "gap" ? null :
            FrpcConfigurationReader.Read(System.Text.Encoding.UTF8.GetBytes(text), query.Context)));
    }

    public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken ct)
    {
        borrowed = request.FrpcQuery!.Context;
        var input = request with { Correlation = CorrelationContext.Create(request.OperationId!.Value, "privileged.operation") };
        var result = await FrpcObservationOperation.ExecuteAsync(
            JsonSerializer.Deserialize<PrivilegedOperationRequest>(JsonSerializer.Serialize(input))!, q => q.Target.ToString("N"), Sample);
        var wire = JsonSerializer.Serialize(result);
        foreach (var value in new[] { Secret, Path, "private.example.test", "private-generation", "127.0.0.1",
            Convert.ToBase64String(borrowed) })
            if (wire.Contains(value)) throw new Exception("Sensitive frpc evidence crossed IPC");
        result = JsonSerializer.Deserialize<PrivilegedOperationResult>(wire)!;
        if (result.FrpcService is not { } receipt) return result;
        if (fault == "revoked") generation = Guid.NewGuid();
        return fault switch
        {
            "operation" => result with { FrpcService = receipt with { OperationId = Guid.NewGuid() } },
            "target" => result with { FrpcService = receipt with { Target = Guid.NewGuid() } },
            "revision" => result with { FrpcService = receipt with { Revision = "bad" } },
            "extra" => result with { OutputBase64 = "YQ==" },
            "protocol" => result with { Version = "bad" },
            "payload" => result with { FrpcService = receipt with { Configuration = receipt.Configuration! with
                { Proxies = [new("bad/name", TunnelProtocol.Tcp, 1, null)] } } },
            _ => result
        };
    }

    internal static async Task RunAsync(ObservationScope scope)
    {
        var host = new FrpcIpcChecks();
        var id = Guid.NewGuid();
        var query = new FrpcServiceQuery(Guid.NewGuid(), FrpcServiceOwner.LinuxSystemd,
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32), null);
        var request = new PrivilegedOperationRequest(PrivilegedOperationKind.FrpcObserveService, OperationId: id,
            Correlation: CorrelationContext.Create(id, "privileged.operation"), FrpcQuery: query);
        foreach (var bad in new[] { request with { OperationId = Guid.NewGuid() }, request with { Correlation = null },
            request with { Path = Path }, request with { ContentBase64 = "YQ==" }, request with { FrpcQuery = null },
            request with { FrpcQuery = query with { Owner = 0 } }, request with { FrpcQuery = query with { Target = Guid.Empty } },
            request with { FrpcQuery = query with { Context = new byte[32] } }, request with { Operation = PrivilegedOperationKind.FrpArchiveCatalog } })
            if (await FrpcObservationOperation.ExecuteAsync(bad, q => q.Target.ToString("N"), host.Sample) is not { Success: false, ProblemCode: PrivilegedProblemCode.InvalidRequest })
                throw new Exception("Invalid frpc IPC request accepted");
        if (host.calls != 0) throw new Exception("Malformed request reached service");
        if (!PrivilegedOperationReplayPolicy.UsesDurableReceipt(PrivilegedOperationKind.FrpcPreviewService) ||
            !PrivilegedOperationReplayPolicy.UsesDurableReceipt(PrivilegedOperationKind.FrpcPublicationStatus) ||
            PrivilegedOperationReplayPolicy.UsesDurableReceipt(PrivilegedOperationKind.FrpcPublishService))
            throw new Exception("FRPC read consumed the write replay slot");
        var digest = new string('A', 64);
        var check = query with { Owner = FrpcServiceOwner.LinuxSystemd, ExpectedRef = digest };
        var change = new FrpcServiceChange(check, digest, digest, digest, 19998, DateTimeOffset.UtcNow.AddMinutes(2));
        var publication = new FrpcPublicationCommand(query.Target, digest, change);
        publication.OnDeserialized();
        foreach (var malformed in new[] { publication with { Target = Guid.NewGuid() }, publication with { Scope = "bad" },
            publication with { Change = change with { LocalPort = 22 } },
            publication with { Change = change with { Query = check with { ExpectedRef = null } } },
            publication with { Change = change with { CandidateHash = digest.ToLowerInvariant() } } })
        {
            try { malformed.OnDeserialized(); throw new Exception("Malformed publication accepted"); }
            catch (JsonException) { }
        }
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var observer = new FrpcObserver(new FrpcObservationChecks(), new(host, host));
        var target = new FrpcTarget(OperatingSystem.IsWindows() ? FrpcOwner.WindowsComponent : FrpcOwner.LinuxSystemd,
            query.Target.ToString("N"));
        Task<FrpcObservation?> Read(string? reference = null) => observer.ReadAsync(scope, target,
            (s, t, _) => Task.FromResult<FrpcReadGrant?>(new(s, t, host.generation)), reference, default);
        host.Mode = ServerMode.User;
        if (await Read() != null || host.calls != 0) throw new Exception("User-mode Helper access");
        host.Mode = ServerMode.System;
        var initial = await Read();
        if (initial?.Configuration is not { TokenDeclared: true, Proxies: [{ Name: "app", RemotePort: 8080 }] } ||
            initial.Instance.StopsWithServer || host.borrowed!.AsSpan().ContainsAnyExcept((byte)0))
            throw new Exception("Invalid independent frpc observation");
        var reference = initial.Instance.InstanceRef;
        host.fault = "gap";
        if (await Read(reference) is not { ConfigurationGap: true }) throw new Exception("Missing configuration gap");
        foreach (var fault in new[] { "operation", "target", "revision", "extra", "payload", "protocol", "owner", "wrong-service", "failure", "revoked" })
        {
            host.fault = fault;
            if (await Read(reference) != null) throw new Exception("frpc IPC accepted " + fault);
        }
        host.fault = null;
        if (await Read(reference) != null || await Read() == null) throw new Exception("Old frpc reference replayed");
        Console.WriteLine("PASS frpc scoped IPC, redaction, malformed requests, mismatched receipts and late revocation.");
    }
}
