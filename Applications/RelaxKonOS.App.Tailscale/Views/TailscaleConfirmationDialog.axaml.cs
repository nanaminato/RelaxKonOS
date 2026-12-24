using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.App.Tailscale.Views;

internal static class TailscaleConfirmationText
{
    internal static string DescribePreferences(TailscalePreferences before, TailscalePreferences after, Func<string, string> Text)
    {
        string Flag(bool value) => Text(value ? "tailscale.enabled" : "tailscale.disabled");
        var lines = new List<string>();
        void Line(string key, string from, string to)
        {
            var next = to == from ? "" : " → " + to;
            lines.Add(string.Format(System.Globalization.CultureInfo.CurrentCulture, Text("tailscale.preference.change"),
                Text("tailscale.preference." + key), from) + next);
        }
        Line("dns", Flag(before.AcceptDns), Flag(after.AcceptDns));
        Line("routes", Flag(before.AcceptRoutes), Flag(after.AcceptRoutes));
        Line("incoming", Text(before.ShieldsUp ? "tailscale.blocked" : "tailscale.allowed"),
            Text(after.ShieldsUp ? "tailscale.blocked" : "tailscale.allowed"));
        Line("exit_node", before.ExitNode is { Length: > 0 } oldExit ? oldExit : Text("tailscale.exit_node.none"),
            after.ExitNode is { Length: > 0 } newExit ? newExit : Text("tailscale.exit_node.none"));
        Line("lan_access", Flag(before.ExitNodeAllowLanAccess), Flag(after.ExitNodeAllowLanAccess));
        Line("unattended", Flag(before.Unattended), Flag(after.Unattended));
        Line("auto_update", Flag(before.AutoUpdate), Flag(after.AutoUpdate));
        Line("advertise_exit_node", Flag(before.AdvertiseExitNode), Flag(after.AdvertiseExitNode));
        return string.Join("\n", lines);
    }
}
