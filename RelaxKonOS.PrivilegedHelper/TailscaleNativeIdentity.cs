using System.Text.Json;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.PrivilegedHelper;

internal static class TailscaleNativeIdentity
{
    internal static async Task<string> RequireServiceAsync(CancellationToken ct)
    {
        var sample = await TailscaleServiceProbe.ReadAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (sample.State != TailscaleServiceState.Running || string.IsNullOrWhiteSpace(sample.Instance))
            throw new IOException("tailscale.service_unavailable");
        return sample.Instance;
    }

    // Hash only the identity projection. Peer traffic, timestamps and counters are deliberately absent.
    internal static string Scope(JsonElement root, string service)
    {
        static IOException Invalid() => new("tailscale.identity_unavailable");
        static string? Text(JsonElement item, string key)
        {
            if (item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || !item.TryGetProperty(key, out var value))
                return null;
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: <= 512 } text ||
                text.Any(char.IsControl)) throw Invalid();
            return text;
        }
        if (string.IsNullOrWhiteSpace(service) || root.ValueKind != JsonValueKind.Object) throw Invalid();
        TailscaleNativeControl.Canonical(root);
        root.TryGetProperty("Self", out var self);
        root.TryGetProperty("CurrentTailnet", out var network);
        if (self.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null) ||
            network.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null)) throw Invalid();
        var id = Text(self, "ID");
        var name = Text(network, "Name");
        var suffix = Text(network, "MagicDNSSuffix") ?? Text(root, "MagicDNSSuffix");
        ulong account = 0;
        if (self.ValueKind == JsonValueKind.Object && self.TryGetProperty("UserID", out var user) &&
            (user.ValueKind != JsonValueKind.Number || !user.TryGetUInt64(out account))) throw Invalid();
        if (Text(root, "BackendState") is "Running" or "Stopped" &&
            (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || account == 0)) throw Invalid();
        return JsonSerializer.Serialize(new { service, id, name, suffix, account });
    }
}
