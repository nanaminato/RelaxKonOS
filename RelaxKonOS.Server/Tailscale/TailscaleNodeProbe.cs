using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.Server.Tailscale;

internal enum TailscaleServiceState { Unknown, Unsupported, Absent, Stopped, Running }
internal sealed record TailscaleServiceSample(TailscaleServiceState State, [property: JsonIgnore] string? Instance)
{
    public override string ToString() => State.ToString();
}

internal enum TailscaleNodeState
{
    Unsupported, NotInstalled, ServiceStopped, Unreachable, TimedOut, Changed, InvalidResponse,
    Starting, NeedsLogin, NeedsMachineAuth, Expired, Offline, Connected
}

// Private Host evidence. Only a separately authorized projection may expose identities.
internal sealed record TailscaleNodeEvidence(TailscaleNodeState State,
    [property: JsonIgnore] TailscaleServiceSample Service,
    [property: JsonIgnore] TailscaleStatusDto? Status = null,
    [property: JsonIgnore] bool PeersComplete = false,
    [property: JsonIgnore] bool PendingChallenge = false)
{
    public override string ToString() => State.ToString();
}

// The service reader must describe the same execution channel as the fixed status command.
// No control, login, installation or recovery store is reachable through this boundary.
internal sealed class TailscaleNodeProbe(ITailscaleStatusCommand command,
    Func<CancellationToken, Task<TailscaleServiceSample>> service)
{
    public async Task<TailscaleNodeEvidence> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var unknown = new TailscaleServiceSample(TailscaleServiceState.Unknown, null);
        try
        {
            var before = await service(ct);
            ct.ThrowIfCancellationRequested();
            if (before.State == TailscaleServiceState.Unsupported)
                return new(TailscaleNodeState.Unsupported, before);
            var result = await command.ReadAsync(ct);
            ct.ThrowIfCancellationRequested();
            var after = await service(ct);
            ct.ThrowIfCancellationRequested();
            if (before != after) return new(TailscaleNodeState.Changed, unknown);
            if (before.State == TailscaleServiceState.Absent && result.State == "not-installed")
                return new(TailscaleNodeState.NotInstalled, before);
            if (result.State == "timeout") return new(TailscaleNodeState.TimedOut, before);
            if (before.State == TailscaleServiceState.Stopped && result.State == "unavailable")
                return new(TailscaleNodeState.ServiceStopped, before);
            if (result.State != "observed") return new(TailscaleNodeState.Unreachable, before);
            if (before.State != TailscaleServiceState.Running || string.IsNullOrWhiteSpace(before.Instance))
                return new(TailscaleNodeState.Changed, before);
            return Parse(result.Json, before);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException)
        {
            ct.ThrowIfCancellationRequested();
            return new(error is TimeoutException ? TailscaleNodeState.TimedOut : TailscaleNodeState.Unreachable, unknown);
        }
    }

    private static TailscaleNodeEvidence Parse(string? json, TailscaleServiceSample service)
    {
        TailscaleNodeEvidence Invalid() => new(TailscaleNodeState.InvalidResponse, service);
        if (json is not { Length: > 0 and <= 1048576 }) return Invalid();
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (!Unique(root) || !Text(root, "Version") || !Text(root, "BackendState")) return Invalid();
            if (root.TryGetProperty("AuthURL", out var url) && url.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                return Invalid();
            var pending = url.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(url.GetString());
            var backend = root.GetProperty("BackendState").GetString();
            if (backend is "NeedsLogin" or "NeedsMachineAuth" or "Starting")
            {
                var state = backend switch
                {
                    "NeedsLogin" => TailscaleNodeState.NeedsLogin,
                    "NeedsMachineAuth" => TailscaleNodeState.NeedsMachineAuth,
                    _ => TailscaleNodeState.Starting
                };
                // A signed-out or transitional daemon can still report the preceding account.
                return new(state, service, new("observed", root.GetProperty("Version").GetString(), backend),
                    PendingChallenge: pending);
            }
            if (backend is not ("Running" or "Stopped") ||
                !root.TryGetProperty("Self", out var self) || !Unique(self) || !Text(self, "ID") ||
                !root.TryGetProperty("CurrentTailnet", out var network) || !Unique(network) || !Text(network, "Name") ||
                !Bool(self, "Online") || self.TryGetProperty("Expired", out _) && !Bool(self, "Expired"))
                return Invalid();

            var status = TailscaleManager.ParseStatus(root);
            var node = status.Self!;
            var stateNow = node.Expired ? TailscaleNodeState.Expired :
                backend == "Running" && node.Online ? TailscaleNodeState.Connected : TailscaleNodeState.Offline;
            var complete = root.TryGetProperty("Peer", out var peers) && Unique(peers);
            var ids = new HashSet<string>(StringComparer.Ordinal) { node.Id };
            if (complete)
                foreach (var entry in peers.EnumerateObject())
                {
                    var peer = entry.Value;
                    if (!Unique(peer) || !Text(peer, "ID") || !Bool(peer, "Online") ||
                        !ids.Add(peer.GetProperty("ID").GetString()!)) { complete = false; break; }
                }
            // Do not turn missing or ambiguous peers into a confirmed empty network.
            if (!complete) status = status with { Peers = null, ExitNode = null };
            return new(stateNow, service, status, complete, pending);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            return Invalid();
        }
    }

    private static bool Unique(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return item.EnumerateObject().All(p => names.Add(p.Name));
    }

    private static bool Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 512 } text &&
        !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl);

    private static bool Bool(JsonElement item, string name) => item.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False;
}
