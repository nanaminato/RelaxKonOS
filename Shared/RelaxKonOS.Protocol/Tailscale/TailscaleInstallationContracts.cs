using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.Protocol.Tailscale;

public sealed record TailscaleInstallerFacts(ComponentState State, IReadOnlyList<ComponentModeSupport> Modes,
    IReadOnlyList<string> Problems, Guid? CommittedOperationId, Guid? PendingOperationId);

public sealed record TailscaleInstallerSnapshot(TailscaleInstallerFacts Facts, Guid? VerifiedOperationId = null,
    ComponentDownloadRelease? InstalledRelease = null);
