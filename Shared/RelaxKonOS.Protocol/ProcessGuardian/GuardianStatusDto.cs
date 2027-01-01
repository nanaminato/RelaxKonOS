namespace RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Protocol.Observability;

/// <summary>Local Windows service endpoint. Agent sends one byte and accepts no input.</summary>
public static class GuardianHeartbeat
{
    public const string Pipe = "relaxkonos-guardian-heartbeat";
    public const byte Healthy = 1;
    public const byte Unhealthy = 0;
}

/// <summary>Reports only the independently installed Guardian Agent, never an in-process substitute.</summary>
public sealed record GuardianStatusDto(bool IsInstalled, bool IsRunning, string ProblemCode, string? Version);

/// <summary>One encrypted definition. Restoring never enables or starts a workload.</summary>
public sealed record GuardianBackup(byte[] Data)
{
    public const int MaximumBytes = 256 * 1024;
}
public sealed record GuardianRestoreReceipt(string WorkloadId);

/// <summary>Read-only workload snapshot supplied by the Guardian Agent.</summary>
public sealed record GuardianWorkloadDto(
    string Id,
    string Name,
    string DesiredState,
    string ActualState,
    int? ProcessId,
    int RestartCount,
    string? HealthStatus = null,
    int HealthFailureCount = 0,
    string? ExecutablePath = null,
    string? WorkingDirectory = null,
    bool EnabledOnBoot = false,
    string? RunAs = null,
    int? LastExitCode = null,
    string? LastProblemCode = null);
public sealed record GuardianLogEntryDto(DateTimeOffset Timestamp, string Stream, string Message);
public sealed record GuardianAuditEntryDto(DateTimeOffset Timestamp, string Action, string? WorkloadId, string Outcome, string ProblemCode, string? RunAs = null);
public sealed record GuardianHealthCheckDto(string Type, string? Target = null, int IntervalSeconds = 15, int TimeoutSeconds = 5, int FailureThreshold = 3);
public sealed record NativeServiceDto(string Id, string DisplayName, string Status, string StartMode, string Platform);
public sealed record NativeServiceActionRequest(bool Confirmed);

public static class NativeServiceTargets
{
    public const string IisWebPublishing = "W3SVC";
}

public sealed record GuardianInstallationPlanDto(bool CanProceed, string ProblemCode, IReadOnlyList<string> Steps, IReadOnlyList<string> Warnings);
public sealed record GuardianOperationResult(bool Success, string ProblemCode);

/// <summary>Versioned, shell-free workload declaration accepted by the Guardian Agent.</summary>
/// <remarks>
/// <para>
/// <c>RunAsIdentity</c> — Stable OS identity (Linux UID or Windows SID) bound when RunAs is authorized.
/// </para>
/// </remarks>
public sealed record ProcessDefinitionDto(
    string Id,
    string Name,
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    bool EnabledOnBoot = false,
    int StopTimeoutSeconds = 15,
    int MaxRestartAttempts = 3,
    GuardianHealthCheckDto? HealthCheck = null,
    string? RunAs = null,
    string? RunAsIdentity = null);

/// <summary>One-time administrator credential used only to approve a cross-account RunAs change.</summary>
public sealed record RunAsAdministratorApproval(string Username, string Password);

/// <summary>HTTP-only workload save request. The approval is never forwarded to the Guardian Agent.</summary>
public sealed record UpsertGuardianWorkloadRequest(
    ProcessDefinitionDto Definition,
    RunAsAdministratorApproval? RunAsApproval = null);

/// <summary>Private local IPC envelope. It is never exposed through RelaxKonOS HTTP endpoints.</summary>
public sealed record GuardianAgentRequest(string SharedSecret, string Command, string? WorkloadId = null,
    ProcessDefinitionDto? Definition = null, CorrelationContext? Correlation = null,
    ScriptTaskDefinitionDto? Script = null, string? OwnerIdentity = null, GuardianEventCursor? EventCursor = null);
/// <summary>Successful definition reads and workload upserts include the complete saved Definition.</summary>
public sealed record GuardianAgentResponse(bool Success, string ProblemCode, GuardianStatusDto? Status = null, IReadOnlyList<GuardianWorkloadDto>? Workloads = null, IReadOnlyList<GuardianLogEntryDto>? Logs = null, IReadOnlyList<GuardianAuditEntryDto>? Audits = null, ProcessDefinitionDto? Definition = null,
    IReadOnlyList<ScriptTaskDto>? Scripts = null, ScriptTaskDto? ScriptTask = null, GuardianEventBatch? Events = null);

/// <summary>Private IPC only. The initial read uses the empty source and sequence zero.</summary>
public sealed record GuardianEventCursor(Guid Source, long Sequence);
/// <summary>A null workload explicitly identifies the installer-owned Server. A missing field is invalid.</summary>
public sealed record GuardianEvent(
    [property: System.Text.Json.Serialization.JsonRequired] long Sequence,
    [property: System.Text.Json.Serialization.JsonRequired] Guid? Workload,
    [property: System.Text.Json.Serialization.JsonRequired] DateTimeOffset OccurredAt,
    [property: System.Text.Json.Serialization.JsonRequired] bool Recovered);
public sealed record GuardianEventBatch(Guid Source, long AcknowledgedThrough, IReadOnlyList<GuardianEvent> Items);
