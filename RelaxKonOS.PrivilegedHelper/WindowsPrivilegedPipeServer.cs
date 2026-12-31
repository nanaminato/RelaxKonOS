using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.Versioning;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>
/// Authenticated local-pipe host shared by the LocalSystem service and the developer console
/// host. It deliberately knows nothing about service lifecycle or process identity.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPrivilegedPipeServer(WindowsHelperPipeConfiguration configuration, Action<Exception> reportFailure,
    bool expiryOnly = false, WindowsTunnelWatchProbe? tunnelWatch = null)
    : IAsyncDisposable
{
    private const int MaximumRecentOperationIds = 10_000;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _recentOperationIds = new();
    private Task? _listener;

    public void Start()
    {
        if (_listener is not null) throw new InvalidOperationException("The Helper pipe server has already started.");
        // Fail startup synchronously if the pipe cannot be created. Hosts must not report
        // readiness while a background listener is repeatedly failing to bind.
        var firstPipe = CreatePipe();
        _listener = Task.Run(() => ListenAsync(firstPipe));
    }

    public async Task StopAsync()
    {
        _stopping.Cancel();
        if (_listener is null) return;
        try { await _listener.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stopping.Dispose();
    }

    private async Task ListenAsync(NamedPipeServerStream? firstPipe)
    {
        var secret = Convert.FromBase64String(configuration.SharedSecret);
        do
        {
            try
            {
                await using var pipe = firstPipe ?? CreatePipe();
                firstPipe = null;
                await pipe.WaitForConnectionAsync(_stopping.Token);
                await HandleAsync(pipe, secret, _stopping.Token);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
            catch (Exception exception) { reportFailure(exception); }
        } while (!_stopping.IsCancellationRequested);
    }

    private NamedPipeServerStream CreatePipe()
        => NamedPipeServerStreamAcl.Create(configuration.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.WriteThrough, PrivilegedOperationProtocol.MaximumRequestBytes,
            PrivilegedOperationProtocol.MaximumRequestBytes,
            WindowsPrivilegedPipeSecurity.Build(configuration.ServerServiceSid, configuration.DeveloperUserSids));

    private PrivilegedOperationResult InspectPersonalRetention(PrivilegedOperationRequest request, CancellationToken ct)
    {
        if (expiryOnly || configuration.PersonalOwnerSid is not { } sid ||
            configuration.ServerServiceSid != sid || configuration.PipeName != "relaxkonos-personal-" + sid ||
            configuration.WindowsRuntimes is not { } policy || request.RetainedNginx is not { } probe ||
            request != new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
                Correlation: request.Correlation, Version: request.Version, RetainedNginx: probe))
            return new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        try
        {
            var root = RelaxKonOS.Server.WebServer.NginxRetainedTree.PersonalRoot(sid);
            var parent = Path.Combine(root, "webserver");
            if (string.Equals(policy.NginxRoot, Path.Combine(parent, "nginx"), StringComparison.OrdinalIgnoreCase) &&
                new RelaxKonOS.Server.WebServer.NginxRetainedTree(parent).Inspect(probe, ct)) return new(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or InvalidOperationException or JsonException or CryptographicException) { }
        return new(false, 1, ProblemCode: PrivilegedProblemCode.Conflict);
    }

    private async Task HandleAsync(Stream pipe, byte[] secret, CancellationToken cancellationToken)
    {
        var frame = await ReadFrameAsync(pipe, cancellationToken);
        var envelope = JsonSerializer.Deserialize<PipeEnvelope>(frame);
        if (envelope is null || !TryDecodeAndVerify(secret, envelope, out var requestJson)) return;
        var request = JsonSerializer.Deserialize<PrivilegedOperationRequest>(requestJson);
        if (request is null || request.Version != PrivilegedOperationProtocol.Version)
        {
            await WriteResultAsync(pipe, secret, new PrivilegedOperationResult(false, 64, Error: "unsupported protocol version", ProblemCode: PrivilegedProblemCode.InvalidProtocol), cancellationToken);
            return;
        }
        if (request.OperationId is not { } operationId || operationId == Guid.Empty)
        {
            await WriteResultAsync(pipe, secret, new PrivilegedOperationResult(false, 64, Error: "operation id is required", ProblemCode: PrivilegedProblemCode.InvalidRequest), cancellationToken);
            return;
        }
        if (request.Correlation is not { } correlation || !correlation.IsValid())
        {
            await WriteResultAsync(pipe, secret, new PrivilegedOperationResult(false, 64, Error: "valid correlation metadata is required", ProblemCode: PrivilegedProblemCode.InvalidRequest), cancellationToken);
            return;
        }
        if ((expiryOnly && !AllowsProxyExpiry(request)) || (tunnelWatch != null && !tunnelWatch.Allows(request)))
        {
            await WriteResultAsync(pipe, secret, new PrivilegedOperationResult(false, 64,
                ProblemCode: PrivilegedProblemCode.InvalidRequest), cancellationToken);
            return;
        }
        PruneRecentOperationIds();
        var durableReceipt = PrivilegedOperationReplayPolicy.UsesDurableReceipt(request.Operation);
        switch (durableReceipt)
        {
            case false when _recentOperationIds.Count >= MaximumRecentOperationIds:
                await WriteResultAsync(pipe, secret, new PrivilegedOperationResult(false, 69, Error: "operation replay cache is full", ProblemCode: PrivilegedProblemCode.HelperUnavailable), cancellationToken);
                return;
            case false when !_recentOperationIds.TryAdd(operationId, DateTimeOffset.UtcNow.AddMinutes(10)):
                await WriteResultAsync(pipe, secret, new PrivilegedOperationResult(false, 17, Error: "operation id was already processed", ProblemCode: PrivilegedProblemCode.Conflict), cancellationToken);
                return;
            default:
            {
                // The executable was integrity-checked before the production service starts. Keeping
                // the executor in-process also avoids a second, debugger-hostile worker process.
                var result = tunnelWatch != null
                    ? tunnelWatch.Read()
                    : request.Operation == PrivilegedOperationKind.InspectPersonalNginxRetention
                    ? InspectPersonalRetention(request, cancellationToken)
                    : request.RetainedNginx != null
                    ? new PrivilegedOperationResult(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest)
                    : await PrivilegedOperationExecutor.ExecuteAsync(request,
                    new PrivilegedOperationPolicy(configuration.FileAllowedRoots, configuration.FileAllowedRoots,
                        configuration.FileAllowedRoots, configuration.AllowedServiceIds, configuration.WindowsRuntimes),
                    progress => WriteProtocolFrameAsync(pipe, secret, progress, CancellationToken.None));
                await WriteResultAsync(pipe, secret, result, cancellationToken);
                break;
            }
        }
    }

    internal static bool AllowsProxyExpiry(PrivilegedOperationRequest request) =>
        request.Operation switch
        {
            PrivilegedOperationKind.ProxyServerStatus or PrivilegedOperationKind.ProxyServerPublicationReceipt =>
                request.ProxyServer is null,
            PrivilegedOperationKind.ProxyServerApply => request.ProxyServer is { Action: null, Material: not null },
            _ => false
        };

    private void PruneRecentOperationIds()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in _recentOperationIds.Where(pair => pair.Value <= now))
            _recentOperationIds.TryRemove(pair.Key, out _);
    }

    private static async Task WriteResultAsync(Stream pipe, byte[] secret, PrivilegedOperationResult result, CancellationToken cancellationToken)
    {
        await WriteProtocolFrameAsync(pipe, secret, PrivilegedOperationFrame.Completed(result), cancellationToken);
    }

    private static async Task WriteProtocolFrameAsync(Stream pipe, byte[] secret, PrivilegedOperationFrame frame, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(frame);
        await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(new PipeEnvelope(Convert.ToBase64String(payload), Sign(secret, payload))), cancellationToken);
    }

    private static async Task WriteFrameAsync(Stream stream, byte[] payload, CancellationToken cancellationToken)
    {
        var header = BitConverter.GetBytes(payload.Length);
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        await ReadExactlyAsync(stream, header, cancellationToken);
        var length = BitConverter.ToInt32(header);
        if (length is < 1 or > PrivilegedOperationProtocol.MaximumRequestBytes) throw new InvalidDataException("invalid pipe request size");
        var payload = new byte[length];
        await ReadExactlyAsync(stream, payload, cancellationToken);
        return payload;
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (!buffer.IsEmpty)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0) throw new EndOfStreamException();
            buffer = buffer[read..];
        }
    }

    private static string Sign(byte[] secret, byte[] payload) => Convert.ToBase64String(HMACSHA256.HashData(secret, payload));
    private static bool TryDecodeAndVerify(byte[] secret, PipeEnvelope envelope, out byte[] payload)
    {
        payload = [];
        try
        {
            payload = Convert.FromBase64String(envelope.PayloadBase64);
            return CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(envelope.SignatureBase64), HMACSHA256.HashData(secret, payload));
        }
        catch (FormatException) { return false; }
    }

    private sealed record PipeEnvelope(string PayloadBase64, string SignatureBase64);
}

/// <summary>
/// <paramref name="ServerServiceSid"/> is the production caller (the installed Server service).
/// <paramref name="DeveloperUserSids"/> is the console host's caller list. A deployed configuration
/// sets the former, a debug configuration sets the latter, and both are empty for the one-shot
/// Linux worker, which has no pipe.
/// </summary>
internal sealed record WindowsHelperPipeConfiguration(string PipeName, string SharedSecret,
    IReadOnlyList<string> FileAllowedRoots, IReadOnlyList<string> AllowedServiceIds,
    string? ServerServiceSid = null, IReadOnlyList<string>? DeveloperUserSids = null,
    int UserExecutionTimeoutSeconds = 25, WindowsManagedRuntimePolicy? WindowsRuntimes = null, string? PersonalOwnerSid = null, WindowsModuleHostPolicy? ModuleHosts = null);
