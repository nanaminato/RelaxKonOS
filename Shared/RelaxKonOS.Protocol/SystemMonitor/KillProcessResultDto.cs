using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.SystemMonitor;

/// <summary>Terminates the confirmed PID/start-time instance. Host OS permissions remain authoritative.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TerminateProcessRequest(
    [property: JsonPropertyName("expectedStartTime"), JsonRequired] DateTimeOffset ExpectedStartTime,
    [property: JsonPropertyName("elevated"), JsonRequired] bool Elevated);

/// <summary>Success requires observed exit. An unverified outcome must not be automatically replayed.</summary>
public sealed record KillProcessResultDto(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("requiresElevation")] bool RequiresElevation,
    [property: JsonPropertyName("problemCode")] string ProblemCode,
    [property: JsonPropertyName("error")] string? Error);
