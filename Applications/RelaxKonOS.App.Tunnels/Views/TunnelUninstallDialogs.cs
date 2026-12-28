using Avalonia.Controls;
using RelaxKonOS.App.Shared;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Tunnels;
using Size = RelaxKonOS.Core.Primitives.Size;

namespace RelaxKonOS.App.Tunnels.Views;

internal static class TunnelUninstallDialogs
{
    internal static void Connect(IExternalAppWindowHandle window, TunnelManagerViewModel model,
        Func<string, string> label, Func<bool> allowed)
    {
        model.SelectUninstallAsync = items => window.ShowDialogAsync<TunnelUninstallItem[]>(
            label("tunnels.uninstall"), dialog => Picker(items, label, allowed, dialog.Close, dialog.Cancel), new Size(620, 490));
        model.ConfirmUninstallAsync = async selected => allowed() && await window.ShowDialogAsync<bool>(
            label("tunnels.uninstall_confirm"), dialog => UninstallDialogs.Confirm(
                selected.Select(item => Describe(item, label)).ToArray(), Labels(label), allowed, dialog.Close, dialog.Cancel),
            new Size(620, 460)) && allowed();
        model.ShowAuthorizationsAsync = async grants =>
        {
            if (!allowed()) throw new OperationCanceledException();
            await window.ShowDialogAsync<bool>(label("tunnels.uninstall"), dialog =>
                Codes(grants, label, allowed, () => dialog.Close(false)), new Size(610, 472));
        };
    }

    private static Func<string, string> Labels(Func<string, string> label) =>
        key => label("tunnels." + key);

    private static string Describe(TunnelUninstallItem item, Func<string, string> label) =>
        item.Target.DataId == TunnelRemovalReview.Profile ?
            string.Format(label("tunnels.uninstall_profile"), item.Name, item.Target.RecordId, item.Target.Revision) :
            string.Format(label("tunnels.uninstall_definition"), item.Name, item.Target.RecordId,
                item.Target.Revision, item.ProfileName, item.Target.ProfileId);

    internal static Control Picker(TunnelUninstallItem[] items, Func<string, string> label, Func<bool> allowed,
        Action<TunnelUninstallItem[]> submit, Action cancel) =>
        UninstallDialogs.Picker(items, item => Describe(item, label), Labels(label), allowed, submit, cancel);

    internal static Control Codes(TunnelUninstallAuthorization[] grants, Func<string, string> label, Func<bool> allowed, Action close) =>
        UninstallDialogs.Codes(grants.Min(g => g.ExpiresAt), "Linux    --tunnel-authorizations\nWindows    -TunnelAuthorizations",
            grants.Select(g => $"{g.DataId}   {g.RecordId:D}\n{g.OperationId:D}"),
            () => string.Join(",", grants.Select(g => g.AuthorizationId)), Labels(label), allowed, close);
}
