using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.Protocol.Tailscale;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleInstallerFacts(ComponentState State, IReadOnlyList<ComponentModeSupport> Modes,
    IReadOnlyList<string> Problems, Guid? CommittedOperationId, Guid? PendingOperationId) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(
        State is { ComponentId: ComponentIds.Tailscale, Mode: ComponentSourceMode.NativeInstaller, Revision: > 0,
            Target: { Os: "windows", InstallMode: RuntimeInstallMode.NativeInstaller, ServiceHost: "scm" } }
        && !string.IsNullOrWhiteSpace(State.HostId) && !string.IsNullOrWhiteSpace(State.Target.Architecture)
        && Enum.IsDefined(State.Ownership)
        && Modes is [{ Mode: ComponentSourceMode.NativeInstaller, Platform: "windows", Available: true, PackageManager: "msi" }]
        && Problems is not null && Problems.All(ObservationGuard.Identifier)
        && CommittedOperationId != Guid.Empty && PendingOperationId != Guid.Empty
        && State.RecoveryRequired == PendingOperationId.HasValue);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleInstallerSnapshot([property: JsonRequired] TailscaleInstallerFacts Facts,
    Guid? VerifiedOperationId = null, ComponentDownloadRelease? InstalledRelease = null) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(Facts is not null
        && (VerifiedOperationId is null || VerifiedOperationId == Facts.CommittedOperationId));
}
