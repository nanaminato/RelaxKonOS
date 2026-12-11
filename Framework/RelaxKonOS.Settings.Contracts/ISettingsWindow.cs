using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Settings.Contracts;

public interface ISettingsWindow
{
    void Open(ISettingsDialogs dialogs, ISettingsNavigationState navigation, Func<ISettingsWorkspace, ManagedWindow> showWorkspace);
    void Navigate(string route);
    void OpenEnvironment();
    void OpenApplicationPermissions(string appId);
}
