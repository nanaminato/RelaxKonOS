using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Tailscale;

public enum TailscaleServiceState { Unknown, Unsupported, Absent, Stopped, Running }
public enum TailscaleNodeState
{
    Unsupported, NotInstalled, ServiceStopped, Unreachable, TimedOut, Changed, InvalidResponse,
    Starting, NeedsLogin, NeedsMachineAuth, Expired, Offline, Connected
}

// Private Helper IPC only. The service fingerprint is not an authorization token.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleNodeSample(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleNodeState>))] TailscaleNodeState State,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleServiceState>))] TailscaleServiceState Service,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Instance,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] TailscaleStatusDto? Status,
    [property: JsonRequired] bool PeersComplete,
    [property: JsonRequired] bool PendingChallenge) : IJsonOnDeserialized
{
    public override string ToString() => $"TailscaleNodeSample {State}";

    public void OnDeserialized()
    {
        ObservationGuard.Require(Enum.IsDefined(State) && Enum.IsDefined(Service) &&
            (Service == TailscaleServiceState.Running
                ? Instance is { Length: 64 } && Instance.All(char.IsAsciiHexDigitUpper) : Instance == null));
        if (Status == null)
        {
            ObservationGuard.Require(!PeersComplete && !PendingChallenge && State switch
            {
                TailscaleNodeState.Unsupported => Service == TailscaleServiceState.Unsupported,
                TailscaleNodeState.NotInstalled => Service == TailscaleServiceState.Absent,
                TailscaleNodeState.ServiceStopped => Service == TailscaleServiceState.Stopped,
                TailscaleNodeState.Unreachable or TailscaleNodeState.Changed or TailscaleNodeState.TimedOut
                    or TailscaleNodeState.InvalidResponse => true,
                _ => false
            });
            return;
        }

        ObservationGuard.Require(Service == TailscaleServiceState.Running && Status.State == "observed" &&
            !string.IsNullOrWhiteSpace(Status.Version) && Status.ProblemCode == null && !Status.PeersRestricted &&
            PeersComplete == (Status.Peers != null));
        if (Status.Self == null)
        {
            ObservationGuard.Require(Status.Peers == null && Status.Account == null && Status.TailnetName == null &&
                Status.ExitNode == null && Status.MagicDnsSuffix == null && (State, Status.BackendState) is
                (TailscaleNodeState.Starting, "Starting") or (TailscaleNodeState.NeedsLogin, "NeedsLogin")
                    or (TailscaleNodeState.NeedsMachineAuth, "NeedsMachineAuth"));
            return;
        }

        ObservationGuard.Require(!string.IsNullOrWhiteSpace(Status.Self.Id) && !string.IsNullOrWhiteSpace(Status.TailnetName) &&
            Status.BackendState is "Stopped" or "Running" && State == (Status.Self.Expired ? TailscaleNodeState.Expired :
                Status.BackendState == "Running" && Status.Self.Online ? TailscaleNodeState.Connected : TailscaleNodeState.Offline));
        var ids = new HashSet<string>(StringComparer.Ordinal) { Status.Self.Id };
        ObservationGuard.Require(Status.Peers == null || Status.Peers.All(peer =>
            peer != null && !string.IsNullOrWhiteSpace(peer.Id) && ids.Add(peer.Id)));
        ObservationGuard.Require(Status.ExitNode == null || Status.Peers?.Any(p => p.Id == Status.ExitNode.Id) == true);
    }
}
