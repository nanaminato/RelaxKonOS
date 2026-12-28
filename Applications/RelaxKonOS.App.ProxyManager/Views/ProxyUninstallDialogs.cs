using Avalonia.Controls;
using RelaxKonOS.App.Shared;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Proxy;
using Size = RelaxKonOS.Core.Primitives.Size;

namespace RelaxKonOS.App.ProxyManager.Views;

internal static class ProxyUninstallDialogs
{
    internal static void Connect(IExternalAppWindowHandle window, ProxyManagerViewModel model,
        Func<string, string> label, Func<bool> allowed)
    {
        model.SelectUninstallAsync = items => window.ShowDialogAsync<ProxyUninstallItem[]>(
            label("proxy.uninstall"), dialog => Picker(items, label, allowed, dialog.Close, dialog.Cancel), new Size(620, 490));
        model.ConfirmUninstallAsync = async selected => allowed() && await window.ShowDialogAsync<bool>(
            label("proxy.uninstall_confirm"), dialog => UninstallDialogs.Confirm(
                selected.Select(item => Describe(item, label)).ToArray(), Labels(label), allowed, dialog.Close, dialog.Cancel),
            new Size(620, 460)) && allowed();
        model.ShowAuthorizationsAsync = async grants =>
        {
            if (!allowed()) throw new OperationCanceledException();
            await window.ShowDialogAsync<bool>(label("proxy.uninstall"), dialog =>
                Codes(grants, label, allowed, () => dialog.Close(false)), new Size(610, 472));
        };
    }

    private static Func<string, string> Labels(Func<string, string> label) =>
        key => label(key == "cancel" ? "common.cancel" : "proxy." + key);

    private static string Describe(ProxyUninstallItem item, Func<string, string> label) =>
        item.IsProfile ? string.Format(label("proxy.uninstall_profile"), item.Name, item.Id, item.Revision) :
        string.Format(label(item.Missing ? "proxy.uninstall_orphan" : "proxy.uninstall_subscription"),
            item.Id, item.ProfileId, item.Name);

    internal static Control Picker(ProxyUninstallItem[] items, Func<string, string> label, Func<bool> allowed,
        Action<ProxyUninstallItem[]> submit, Action cancel) =>
        UninstallDialogs.Picker(items, item => Describe(item, label), Labels(label), allowed, submit, cancel);

    internal static Control Codes(ProxyUninstallAuthorization[] grants, Func<string, string> label, Func<bool> allowed, Action close) =>
        UninstallDialogs.Codes(grants.Min(g => g.ExpiresAt), "Linux    --proxy-authorizations\nWindows    -ProxyAuthorizations",
            grants.Select(g => $"{g.DataId}   {g.RecordId:D}\n{g.PlanId}"),
            () => string.Join(",", grants.Select(g => g.AuthorizationId)), Labels(label), allowed, close);
}
