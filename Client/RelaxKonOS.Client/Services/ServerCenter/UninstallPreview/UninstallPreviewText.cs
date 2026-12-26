using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

internal sealed class UninstallPreviewText(Func<string, string, string> localize)
{
    public string Label(string key) => localize("uninstall_preview." + key, key);

    private string Name(object item) => item switch
    {
        ResourceKind.PostgreSql => "PostgreSQL",
        ResourceKind.MySql => "MySQL",
        ResourceKind.Frp or ActionStep.Frp => "FRP",
        ResourceKind.Nginx or ActionStep.Nginx => "Nginx",
        ResourceKind.Helper or ResourceKind.Guardian or ResourceKind.Server or ActionStep.Mihomo => item.ToString()!,
        ActionStep.Smb => "SMB",
        RootRole.Data => Label("DataRoot"),
        ImpactKind.Delete => Label("Remove"),
        ImpactKind.Retain => Label("Keep"),
        ImpactKind.SharedBackupRoot => Label("backup"),
        Reach.Conditional => Label("ConditionalStep"),
        _ => Label(item.ToString()!)
    };

    public string Summary(UninstallPreviewResult result, ServerInstallMode mode, string? id, UninstallSelection selection)
    {
        var report = result.Report;
        var reference = ServerInstallationId.IsValid(id) ? id![..12] : Label("Unknown");
        var lines = new List<string>
        {
            $"{Name(mode)} · {reference} · {result.ObservedAtUtc:u}",
            Name(report.Coverage), Name(report.Disposition)
        };
        if (report.Coverage is RelaxKonOS.Protocol.Common.ObservationOutcome.Unavailable or RelaxKonOS.Protocol.Common.ObservationOutcome.Unsupported)
            return string.Join(Environment.NewLine, lines);
        lines.Add(Name(selection.Retention));
        if (result.RuleId == "unverified") lines.Add(Label("estimated"));
        if (mode == ServerInstallMode.LinuxUser) lines.Add(Label("linuxuser"));
        else
        {
            var components = report.Selection.Engine & ~report.Selection.Skipped;
            lines.Add(components == Removal.None ? Label("none") :
                Label("explicit") + " · " + UninstallSelection.Format(components));
            if (mode == ServerInstallMode.WindowsUser) lines.Add(Label("personal"));
        }
        foreach (var failure in report.Steps.Where(s => s.Failure != Failure.None))
            lines.Add($"{(int)failure.Action} · {Name(failure.Action)} — {Name(failure.Failure)}");
        if (report.Impacts.Count != 0) lines.Add(Label("effects"));
        foreach (var impact in report.Impacts.OrderBy(i => i.Severity).Distinct())
        {
            var step = report.Steps.Single(s => s.Action == impact.Step);
            var link = impact.Consumer is { } consumer ? Name(consumer) + " → " : "";
            lines.Add($"{Name(impact.Severity)} · {link}{Name(impact.Resource)} — {Name(impact.Effect)} " +
                $"({(int)impact.Step} · {Name(step.Reach)})");
        }
        return string.Join(Environment.NewLine, lines);
    }

    public string Details(UninstallPreviewResult result)
    {
        var report = result.Report;
        var lines = new List<string> { Label("steps") };
        foreach (var step in report.Steps)
            lines.Add($"{(int)step.Action} · {Name(step.Action)} — {Name(step.Reach)}");
        foreach (var impact in report.Impacts.Distinct())
            lines.Add($"{Name(impact.Resource)} · {(impact.Location is { } root ? Name(root) : "—")} · {Name(impact.Phase)} · {Name(impact.Basis)}");
        if (report.Issues.Count > 0)
        {
            lines.Add(Label("partial"));
            lines.AddRange(report.Issues.Select(i => Advice(i.Code)).OfType<string>().Distinct().Select(Label));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string? Advice(string code) => code switch
    {
        "uninstall.guardian.independence" => "independence",
        "uninstall.timeout" or "uninstall.read.failed" => "retry",
        "uninstall.references.truncated" => "truncated",
        "uninstall.reference.unverified" => "roots",
        "uninstall.denied" or "uninstall.resource.denied" or "uninstall.engine.unreadable" or "uninstall.deployment.unknown" => "permissions",
        "uninstall.account.mismatch" or "uninstall.trust" or "uninstall.credential" => "credentials",
        "uninstall.integration.denied" or "uninstall.integration.unverified" or "uninstall.service.unknown" => "services",
        "uninstall.share.unknown" => "shareCheck",
        "uninstall.ownership.unknown" or "uninstall.mihomo.unknown" => "ownership",
        "uninstall.invalid" or "uninstall.state.changed" or "uninstall.state.invalid" or "uninstall.identity.changed"
            or "uninstall.identity.unknown" or "uninstall.installation.unknown" or "uninstall.manifest.unknown" => "metadata",
        _ when code.StartsWith("uninstall.path.", StringComparison.Ordinal) ||
               code.StartsWith("uninstall.root.", StringComparison.Ordinal) ||
               code.StartsWith("uninstall.junction.", StringComparison.Ordinal) => "roots",
        _ => null
    };
}
