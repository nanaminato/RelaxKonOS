using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Stateless;

/// <summary>
/// P5 decoupled uninstall selection with five independent scopes:
/// platform binaries, platform data, independent executors, explicit third-party components,
/// and explicitly confirmed business data items.
/// Clearing platform data never implicitly selects any third-party component or business data.
/// </summary>
public sealed record DecoupledUninstallSelection(
    [property: JsonPropertyName("removePlatformBinaries")] bool RemovePlatformBinaries,
    [property: JsonPropertyName("removePlatformData")] bool RemovePlatformData,
    [property: JsonPropertyName("removeIndependentExecutors")] IReadOnlyList<string> RemoveIndependentExecutors,
    [property: JsonPropertyName("removeComponents")] IReadOnlyList<string> RemoveComponents,
    [property: JsonPropertyName("destroyBusinessDataIds")] IReadOnlyList<string> DestroyBusinessDataIds,
    [property: JsonPropertyName("confirmedBusinessDataIds")] IReadOnlyList<string> ConfirmedBusinessDataIds);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UninstallResourceScope
{
    PlatformBinary,
    PlatformData,
    IndependentExecutor,
    ThirdPartyComponent,
    BusinessData
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UninstallResourceAction
{
    Keep,
    StopAndRemove,
    RemoveComponentPreserveData,
    DestroyData,
    Blocked
}

/// <summary>
/// A single reviewable resource entry in a P5 uninstall plan.
/// </summary>
public sealed record UninstallPlanResource(
    [property: JsonPropertyName("resourceId")] string ResourceId,
    [property: JsonPropertyName("scope")] UninstallResourceScope Scope,
    [property: JsonPropertyName("pathOrServiceName")] string PathOrServiceName,
    [property: JsonPropertyName("owner")] string Owner,
    [property: JsonPropertyName("dependents")] IReadOnlyList<string> Dependents,
    [property: JsonPropertyName("action")] UninstallResourceAction Action,
    [property: JsonPropertyName("downtimeImpact")] string DowntimeImpact,
    [property: JsonPropertyName("recoveryMethod")] string RecoveryMethod,
    [property: JsonPropertyName("irreversibleConsequences")] string IrreversibleConsequences);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UninstallBlockerCategory
{
    PlatformBinaryDependency,
    PlatformDataSafety,
    ComponentSafety,
    BusinessDataSafety
}

public sealed record UninstallBlocker(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("category")] UninstallBlockerCategory Category,
    [property: JsonPropertyName("resourceId")] string ResourceId,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("remediation")] string Remediation);

public sealed record UninstallTaskDispositionEntry(
    [property: JsonPropertyName("taskId")] string TaskId,
    [property: JsonPropertyName("executor")] string Executor,
    [property: JsonPropertyName("disposition")] TaskHandoffDisposition Disposition,
    [property: JsonPropertyName("reason")] string Reason);

/// <summary>
/// Reviewable P5 uninstall plan bound to a host state revision.
/// </summary>
public sealed record DecoupledUninstallPlan(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("planRevision")] string PlanRevision,
    [property: JsonPropertyName("generatedAtUtc")] DateTimeOffset GeneratedAtUtc,
    [property: JsonPropertyName("selection")] DecoupledUninstallSelection Selection,
    [property: JsonPropertyName("resources")] IReadOnlyList<UninstallPlanResource> Resources,
    [property: JsonPropertyName("taskDispositions")] IReadOnlyList<UninstallTaskDispositionEntry> TaskDispositions,
    [property: JsonPropertyName("blockers")] IReadOnlyList<UninstallBlocker> Blockers)
{
    [JsonPropertyName("canExecute")]
    public bool CanExecute => Blockers.Count == 0;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UninstallExecutionStage
{
    FreezeConflictingWrites,
    ReverifyPlanRevision,
    VerifyRetainedIndependence,
    ProcessExplicitComponents,
    VerifyComponentReceipts,
    ProcessExplicitBusinessData,
    RemovePrograms,
    CleanPlatformData
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UninstallStepStatus
{
    Completed,
    Failed,
    NotExecuted,
    SkippedAlreadyCompleted
}

public sealed record UninstallStepReceipt(
    [property: JsonPropertyName("stage")] UninstallExecutionStage Stage,
    [property: JsonPropertyName("targetId")] string TargetId,
    [property: JsonPropertyName("status")] UninstallStepStatus Status,
    [property: JsonPropertyName("errorCode")] string? ErrorCode = null,
    [property: JsonPropertyName("message")] string? Message = null);

public sealed record UninstallExecutionReceipt(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("planRevision")] string PlanRevision,
    [property: JsonPropertyName("executedAtUtc")] DateTimeOffset ExecutedAtUtc,
    [property: JsonPropertyName("succeeded")] bool Succeeded,
    // False once the engine has permission to erase platform data, even on a
    // failed acknowledgement. True does not attest to a complete user backup.
    [property: JsonPropertyName("recoveryMaterialPreserved")] bool RecoveryMaterialPreserved,
    [property: JsonPropertyName("completed")] IReadOnlyList<UninstallStepReceipt> Completed,
    [property: JsonPropertyName("failed")] IReadOnlyList<UninstallStepReceipt> Failed,
    [property: JsonPropertyName("notExecuted")] IReadOnlyList<UninstallStepReceipt> NotExecuted);
