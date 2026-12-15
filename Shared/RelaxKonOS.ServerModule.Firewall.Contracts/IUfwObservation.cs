namespace RelaxKonOS.ServerModule.Firewall.Contracts;

// Internal host/module evidence. Never expose raw status output or module types to clients.
public interface IUfwObservation
{
    Task<UfwSnapshot> ObserveUfwAsync(CancellationToken cancellationToken);
}

public enum UfwCoverage { Unavailable, Inactive, Changed, Partial, Complete }

public sealed record UfwSnapshot(UfwCoverage Coverage, string? Incoming, string? Outgoing,
    string? Evidence, IReadOnlyList<UfwPhysicalRule> Rules);

public sealed record UfwPhysicalRule(int DisplayNumber, string Action, string Direction, string Family,
    string Source, string Destination, string Port, string Protocol, string? SourceInterface,
    string? DestinationInterface, bool Ambiguous);
