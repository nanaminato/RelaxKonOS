using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.UserExecution;

/// <summary>
/// Windows-only client for the LocalSystem Helper's dedicated user-execution pipe. The pipe ACL
/// and HMAC secret are shared with the privileged Helper transport, but the endpoint and contract
/// are distinct so normal user I/O can never be parsed as an administrator operation.
/// </summary>
public sealed class WindowsNamedPipeUserExecutionTransport(PrivilegedHelperOptions options,
    ILogger<WindowsNamedPipeUserExecutionTransport> logger, ICorrelationContextAccessor? correlation = null,
    ISecurityAuditWriter? securityAudit = null, ObservabilityOptions? observability = null) : IUserExecutionTransport
{
    internal async Task<NamedPipeClientStream> OpenTerminalAsync(UserExecutionRequest request)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(options.PipeName) || !TryGetSecret(out var secret))
            throw new InvalidOperationException("Windows user terminal Helper is unavailable.");
        if (!WriteSecurityAudit(request, null, ObservabilityOutcome.Started))
            throw new InvalidOperationException("Terminal security audit is unavailable.");
        var pipe = new NamedPipeClientStream(".", UserExecutionProtocol.WindowsPipeName(options.PipeName),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.WriteThrough);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 120)));
        var mayHaveStarted = false;
        try
        {
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            var json = JsonSerializer.SerializeToUtf8Bytes(request, RelaxKonOsJsonOptions.Default);
            if (json.Length > UserExecutionProtocol.MaximumRequestBytes)
                throw new InvalidDataException("Terminal request is too large.");
            mayHaveStarted = true;
            await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(new PipeEnvelope(
                Convert.ToBase64String(json), Sign(secret, json))), deadline.Token).ConfigureAwait(false);
            var response = JsonSerializer.Deserialize<PipeEnvelope>(await ReadFrameAsync(pipe, deadline.Token).ConfigureAwait(false));
            if (response is null || !TryDecodeAndVerify(secret, response, out var payload))
                throw new InvalidDataException("Invalid terminal Helper response.");
            var result = JsonSerializer.Deserialize<UserExecutionResult>(payload, RelaxKonOsJsonOptions.Default);
            if (result is null || result.Version != UserExecutionProtocol.Version || !Enum.IsDefined(result.ProblemCode))
                throw new InvalidDataException("Invalid terminal Helper response.");
            Complete(request, result);
            if (!result.Success)
                throw new UserExecutionException(result.ProblemCode, result.Error ?? "Windows user terminal startup failed.");
            return pipe;
        }
        catch (Exception exception)
        {
            pipe.Dispose();
            if (exception is not UserExecutionException)
                Complete(request, new UserExecutionResult(false, Error: "Terminal Helper connection failed.",
                    ProblemCode: exception is OperationCanceledException ? UserExecutionProblemCode.TimedOut
                        : UserExecutionProblemCode.HelperUnavailable));
            if (mayHaveStarted && exception is not UserExecutionException)
                throw new TerminalStartOutcomeUnknownException(exception);
            throw;
        }
    }

    public Task<UserExecutionResult> ExecuteAsync(UserExecutionRequest request, CancellationToken cancellationToken = default) => ExecuteCoreAsync(request, null, cancellationToken);
    public Task<UserExecutionResult> ExecuteArchiveAsync(UserExecutionRequest request, Action<ArchiveExtractionProgress> progress,
        CancellationToken cancellationToken = default) => ExecuteCoreAsync(request, progress, cancellationToken);
    private async Task<UserExecutionResult> ExecuteCoreAsync(UserExecutionRequest request, Action<ArchiveExtractionProgress>? progress,
        CancellationToken cancellationToken)
    {
        var operationId = request.OperationId is { } id && id != Guid.Empty ? id : Guid.NewGuid();
        var ambient = correlation?.Current;
        request = request with
        {
            OperationId = operationId,
            // The Helper re-establishes its own local scope from this metadata. Only safe
            // correlation fields cross the process boundary; never a credential or account name.
            Correlation = request.Correlation ?? (ambient is null
                ? CorrelationContext.Create(operationId, "user.execution")
                : new CorrelationContext(ambient.CorrelationId, operationId, "user.execution")),
            Version = UserExecutionProtocol.Version,
        };
        if (!WriteSecurityAudit(request, null, ObservabilityOutcome.Started))
        {
            logger.LogError("Windows user-execution operation was not started because security audit persistence is unavailable. Operation={Operation}", request.Operation);
            return new UserExecutionResult(false, Error: "security audit is unavailable", ProblemCode: UserExecutionProblemCode.HelperUnavailable);
        }
        if (!OperatingSystem.IsWindows())
            return Complete(request, Unavailable(UserExecutionProblemCode.UnsupportedPlatform));
        if (string.IsNullOrWhiteSpace(options.PipeName) || !TryGetSecret(out var secret))
            return Complete(request, Unavailable(UserExecutionProblemCode.HelperUnavailable));

        using var setupDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        setupDeadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 120)));
        var pipeName = UserExecutionProtocol.WindowsPipeName(options.PipeName);
        var submitted = false;
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.WriteThrough);
            await pipe.ConnectAsync(setupDeadline.Token);
            var requestJson = JsonSerializer.SerializeToUtf8Bytes(request, RelaxKonOsJsonOptions.Default);
            if (requestJson.Length > UserExecutionProtocol.MaximumRequestBytes)
                return Complete(request, new UserExecutionResult(false, Error: "user-execution request is too large",
                    ProblemCode: UserExecutionProblemCode.ContentTooLarge));
            await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(new PipeEnvelope(
                Convert.ToBase64String(requestJson), Sign(secret, requestJson))), setupDeadline.Token);
            submitted = true;
            // Once submitted, cancellation of the HTTP request cannot make an in-flight mutation
            // disappear. Wait for the Helper's own bounded, authoritative result instead.
            using var responseDeadline = new CancellationTokenSource(
                TimeSpan.FromSeconds(request.Operation == UserExecutionOperationKind.FileExtractArchive ? 605 : Math.Clamp(options.TimeoutSeconds + 5, 6, 125)));
            for (var frames = 0; frames < 4096; frames++)
            {
                var response = JsonSerializer.Deserialize<PipeEnvelope>(await ReadFrameAsync(pipe, responseDeadline.Token));
                if (response is null || !TryDecodeAndVerify(secret, response, out var payload))
                    return Complete(request, InvalidProtocol());
                var result = JsonSerializer.Deserialize<UserExecutionResult>(payload, RelaxKonOsJsonOptions.Default);
                if (result?.ArchiveProgress is { } snapshot)
                {
                    if (request.Operation != UserExecutionOperationKind.FileExtractArchive || result.Version != UserExecutionProtocol.Version
                        || !result.Success || result.OutputBase64 is not null) return Complete(request, InvalidProtocol());
                    progress?.Invoke(snapshot);
                    continue;
                }
                return Complete(request, result is null || result.Version != UserExecutionProtocol.Version
                    || !Enum.IsDefined(result.ProblemCode) ? InvalidProtocol() : result);
            }
            return Complete(request, InvalidProtocol());
        }
        catch (OperationCanceledException) when (submitted || !cancellationToken.IsCancellationRequested)
        {
            return Complete(request, new UserExecutionResult(false, Error: "user-execution Helper timed out",
                ProblemCode: UserExecutionProblemCode.TimedOut));
        }
        catch (OperationCanceledException)
        {
            // The request was never submitted, so no Helper result can arrive. Close the accepted
            // audit record instead of leaving it dangling, then preserve the caller's cancellation.
            WriteSecurityAudit(request, new UserExecutionResult(false, Error: "user-execution operation was cancelled",
                ProblemCode: UserExecutionProblemCode.Cancelled), ObservabilityOutcome.Cancelled);
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(exception,
                "Could not communicate with the Windows user-execution Helper. PipeName={PipeName}", pipeName);
            return Complete(request, Unavailable(UserExecutionProblemCode.HelperUnavailable));
        }
    }

    private bool TryGetSecret(out byte[] secret)
    {
        secret = [];
        try
        {
            secret = Convert.FromBase64String(options.SharedSecret);
            return secret.Length >= 32;
        }
        catch (FormatException) { return false; }
    }

    private static async Task WriteFrameAsync(Stream stream, byte[] payload, CancellationToken cancellationToken)
    {
        if (payload.Length is < 1 or > UserExecutionProtocol.MaximumAuthenticatedPipeFrameBytes)
            throw new InvalidDataException("invalid user-execution pipe request size");
        await stream.WriteAsync(BitConverter.GetBytes(payload.Length), cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        await ReadExactlyAsync(stream, header, cancellationToken);
        var length = BitConverter.ToInt32(header);
        if (length is < 1 or > UserExecutionProtocol.MaximumAuthenticatedPipeFrameBytes)
            throw new InvalidDataException("invalid user-execution pipe response size");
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

    private static string Sign(byte[] secret, byte[] payload)
        => Convert.ToBase64String(HMACSHA256.HashData(secret, payload));

    private static bool TryDecodeAndVerify(byte[] secret, PipeEnvelope envelope, out byte[] payload)
    {
        payload = [];
        try
        {
            payload = Convert.FromBase64String(envelope.PayloadBase64);
            return payload.Length <= UserExecutionProtocol.MaximumResponseBytes
                && CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(envelope.SignatureBase64),
                    HMACSHA256.HashData(secret, payload));
        }
        catch (FormatException) { return false; }
    }

    private UserExecutionResult Complete(UserExecutionRequest request, UserExecutionResult result)
    {
        WriteSecurityAudit(request, result, result.Success ? ObservabilityOutcome.Succeeded : ObservabilityOutcome.Failed);
        Audit(request, result);
        return result;
    }

    /// <summary>
    /// The runtime log records only hashes of the identity and the resource, never the account
    /// name or a caller-controlled path.
    /// </summary>
    private void Audit(UserExecutionRequest request, UserExecutionResult result)
    {
        logger.LogInformation(
            "User execution completed. OperationId={OperationId} Operation={Operation} AdministratorTerminal={AdministratorTerminal} IdentityHash={IdentityHash} ResourceHash={ResourceHash} Success={Success} Problem={Problem}",
            request.OperationId, request.Operation, request.TerminalAdministrator, Hash(request.Identity.StableIdentity), Hash(request.Path ?? request.DestinationPath),
            result.Success, result.ProblemCode);
    }

    private bool WriteSecurityAudit(UserExecutionRequest request, UserExecutionResult? result, ObservabilityOutcome outcome)
    {
        if (securityAudit is null) return true;
        var context = request.Correlation!;
        return securityAudit.TryWriteAsync(new SecurityAuditEvent(
            outcome == ObservabilityOutcome.Started ? ObservabilityEventCatalog.UserExecutionRequestAccepted.Id : ObservabilityEventCatalog.UserExecutionRequestCompleted.Id,
            outcome == ObservabilityOutcome.Started ? ObservabilityEventCatalog.UserExecutionRequestAccepted.Name : ObservabilityEventCatalog.UserExecutionRequestCompleted.Name,
            outcome, "server", context.CorrelationId, DateTimeOffset.UtcNow, observability?.InstanceId ?? "unconfigured",
            "user.execution", request.OperationId, ActorReference: request.Identity.CanonicalAccount,
            ResourceType: request.TerminalAdministrator ? "administrator-terminal" : "user-execution-operation", ResourceReference: request.Path ?? request.DestinationPath,
            ProblemCode: result?.ProblemCode.ToString())).GetAwaiter().GetResult();
    }

    private static string Hash(string? value) => string.IsNullOrEmpty(value) ? "none"
        : Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)))[..16];
    private static UserExecutionResult Unavailable(UserExecutionProblemCode code)
        => new(false, Error: "Windows user execution is unavailable", ProblemCode: code);
    private static UserExecutionResult InvalidProtocol()
        => new(false, Error: "invalid user-execution Helper response", ProblemCode: UserExecutionProblemCode.InvalidProtocol);
    private sealed record PipeEnvelope(string PayloadBase64, string SignatureBase64);
}

internal sealed class TerminalStartOutcomeUnknownException(Exception cause) : IOException("Terminal Helper startup outcome is unverified.", cause);
