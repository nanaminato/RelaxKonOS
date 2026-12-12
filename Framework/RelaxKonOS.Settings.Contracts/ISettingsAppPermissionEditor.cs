using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Settings.Contracts;

public interface ISettingsAppPermissionEditor : IDisposable
{
    string AppId { get; }
}

public sealed record SettingsPermissionGroup(Func<string> Name, IReadOnlyList<SettingsPermissionChoice> Permissions);

public sealed record SettingsPermissionChoice(string Id, AppPermissionStatus Status,
    Func<string> Name, Func<string> Description, Action<AppPermissionStatus> SetStatus);
