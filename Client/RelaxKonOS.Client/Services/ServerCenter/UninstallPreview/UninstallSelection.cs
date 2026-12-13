using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

[Flags]
internal enum Removal { None = 0, Smb = 1, Nginx = 2, Frp = 4, Mihomo = 8, All = 15 }
internal enum SelectionOrigin { Initial, Retention, Smb, Nginx, Frp, Mihomo, LocalWindows }
internal enum SelectionError { None, InvalidComponent, Duplicate, WrongAction, PartialDelete, UserMode, Confirmation, DataConfirmation, InvalidOptions }

internal readonly record struct UninstallSelection(ServerDataRetention Retention, Removal Checked, SelectionOrigin Origin)
{
    public static UninstallSelection Local(ServerDataRetention retention) =>
        new(retention, Removal.None, SelectionOrigin.LocalWindows);

    public string RequestComponents(ServerInstallMode mode) =>
        mode == ServerInstallMode.LinuxUser || Origin == SelectionOrigin.LocalWindows ? "" : Format(Checked);

    public static string Format(Removal items)
    {
        if ((items & ~Removal.All) != 0) throw new ArgumentOutOfRangeException(nameof(items));
        return string.Join(",", Ordered.Where(pair => items.HasFlag(pair.Flag)).Select(pair => pair.Name));
    }

    private static readonly (string Name, Removal Flag)[] Ordered =
        [("smb", Removal.Smb), ("nginx", Removal.Nginx), ("frp", Removal.Frp), ("mihomo", Removal.Mihomo)];

    // Mirrors component validation only. Never forwards a preview input to a launcher.
    public static RemovalPlan Inspect(ServerInstallMode mode, ServerDataRetention retention, string raw,
        bool confirmed, ServerDeploymentKind action = ServerDeploymentKind.Uninstall)
    {
        var linux = mode is ServerInstallMode.LinuxUser or ServerInstallMode.LinuxSystem;
        var delete = retention == ServerDataRetention.Delete;
        if (!Enum.IsDefined(mode) || !Enum.IsDefined(retention)) return Reject(SelectionError.InvalidOptions);
        if (raw.Length > 0 && linux && !confirmed) return Reject(SelectionError.Confirmation);

        var selected = Removal.None;
        if (raw.Length > 0)
        {
            // PowerShell Select-Object -Unique is case-sensitive, -in is case-insensitive.
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in raw.Split(','))
            {
                var item = Ordered.FirstOrDefault(pair => string.Equals(pair.Name, name,
                    linux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
                if (item.Flag == Removal.None) return Reject(SelectionError.InvalidComponent);
                if (!names.Add(name)) return Reject(linux ? SelectionError.Duplicate : SelectionError.InvalidComponent);
                selected |= item.Flag;
            }
            if (linux && action != ServerDeploymentKind.Uninstall) return Reject(SelectionError.WrongAction);
            if (delete && names.Count != 4) return Reject(SelectionError.PartialDelete);
            if (mode == ServerInstallMode.LinuxUser) return Reject(SelectionError.UserMode);
            if (action != ServerDeploymentKind.Uninstall) return Reject(SelectionError.WrongAction);
            if (!confirmed) return Reject(SelectionError.Confirmation);
        }
        if (delete && !confirmed) return Reject(SelectionError.DataConfirmation);
        var implicitAll = delete && selected == Removal.None && mode != ServerInstallMode.LinuxUser;
        var engine = implicitAll ? Removal.All : selected;
        return new(SelectionError.None, engine, implicitAll,
            mode == ServerInstallMode.WindowsUser ? engine & Removal.Smb : Removal.None);
    }

    private static RemovalPlan Reject(SelectionError error) => new(error, Removal.None, false, Removal.None);
}

internal sealed record RemovalPlan(SelectionError Error, Removal Engine, bool ImplicitAll, Removal Skipped);
