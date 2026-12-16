using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.Settings.Views;

internal static class DeviceSaveFocus
{
    public static void Attach(UserControl page, Button retry)
    {
        Control? lastSetting = null;
        page.GotFocus += (_, args) =>
        {
            if (args.Source is Control control && SettingsSearchTarget.GetId(control) != null)
                lastSetting = control;
        };
        retry.Click += (_, _) =>
        {
            if (!retry.IsKeyboardFocusWithin) return;
            var target = lastSetting is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                ? lastSetting
                : page.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
                    control.IsEffectivelyVisible && control.IsEffectivelyEnabled && SettingsSearchTarget.GetId(control) != null);
            if (target is null) return;
            var root = TopLevel.GetTopLevel(page);
            // The command runs after Click. A failed retry keeps its own focus.
            Dispatcher.UIThread.Post(() =>
            {
                if (retry.IsEffectivelyVisible || !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled ||
                    root is null || TopLevel.GetTopLevel(target) != root ||
                    root.FocusManager?.GetFocusedElement() is { } focused && focused != retry) return;
                if (target.Focus(NavigationMethod.Tab)) target.BringIntoView();
            }, DispatcherPriority.Loaded);
        };
    }
}
