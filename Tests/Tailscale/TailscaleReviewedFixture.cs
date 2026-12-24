using RelaxKonOS.Protocol.Tailscale;

internal static class TailscaleReviewedFixture
{
    internal static readonly string Scope = new('B', 64);
    internal static TailscaleScopedExecution Plan(string action, Guid? id = null,
        TailscalePreferences? previous = null, TailscalePreferences? desired = null, DateTimeOffset? expires = null)
    {
        var before = action switch
        {
            "login" => TailscaleNodeState.NeedsLogin,
            "connect" => TailscaleNodeState.Offline,
            _ => TailscaleNodeState.Connected
        };
        return new(new(new(id ?? Guid.NewGuid(), Scope, new('C', 64), action, desired), before,
            previous, expires ?? DateTimeOffset.UtcNow.AddMinutes(2), new('D', 64)), true);
    }
}
