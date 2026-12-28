using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
            label("proxy.uninstall_confirm"), dialog =>
            {
                var rows = new StackPanel { Spacing = 12 };
                for (var i = 0; i < selected.Length; i++)
                    rows.Children.Add(Text($"{i + 1}.  {Describe(selected[i], label)}"));
                var confirm = new Button { Classes = { "primary" }, Content = label("proxy.uninstall_issue") };
                confirm.Click += (_, _) => dialog.Close(allowed());
                return Frame(label("proxy.uninstall_warning"), rows, Cancel(label, dialog.Cancel), confirm);
            }, new Size(620, 460)) && allowed();
        model.ShowAuthorizationsAsync = async grants =>
        {
            if (!allowed()) throw new OperationCanceledException();
            await window.ShowDialogAsync<bool>(label("proxy.uninstall"), dialog =>
                Codes(grants, label, allowed, () => dialog.Close(false)), new Size(610, 472));
        };
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static string Describe(ProxyUninstallItem item, Func<string, string> label) =>
        item.IsProfile ? string.Format(label("proxy.uninstall_profile"), item.Name, item.Id, item.Revision) :
        string.Format(label(item.Missing ? "proxy.uninstall_orphan" : "proxy.uninstall_subscription"),
            item.Id, item.ProfileId, item.Name);

    private static Button Cancel(Func<string, string> label, Action cancel)
    {
        var button = new Button { Content = label("common.cancel") };
        button.Click += (_, _) => cancel();
        return button;
    }

    private static Grid Frame(string hint, Control content, params Control[] actions)
    {
        var scroll = new ScrollViewer { Content = content };
        Grid.SetRow(scroll, 1);
        var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 4 };
        foreach (var control in actions) bar.Children.Add(control);
        Grid.SetRow(bar, 2);
        return new Grid { Margin = new Thickness(20), RowSpacing = 16,
            RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { Text(hint), scroll, bar } };
    }

    internal static Control Picker(ProxyUninstallItem[] items, Func<string, string> label, Func<bool> allowed,
        Action<ProxyUninstallItem[]> submit, Action cancel)
    {
        var review = new Button { Classes = { "primary" }, IsEnabled = false };
        var rows = new StackPanel { Spacing = 8 };
        var chosen = new List<ProxyUninstallItem>();
        var labels = new List<TextBlock>();
        var descriptions = items.Select(item => Describe(item, label)).ToArray();
        void Update()
        {
            for (var i = 0; i < labels.Count; i++)
            {
                var position = chosen.IndexOf(items[i]);
                labels[i].Text = position < 0 ? descriptions[i] : $"{position + 1}.  {descriptions[i]}";
            }
            review.Content = string.Format(label("proxy.uninstall_review"), chosen.Count);
            review.IsEnabled = chosen.Count is > 0 and <= 16;
        }
        foreach (var item in items)
        {
            var caption = Text(descriptions[labels.Count]);
            labels.Add(caption);
            var box = new CheckBox { Content = caption, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            box.IsCheckedChanged += (_, _) =>
            {
                if (box.IsChecked == true) chosen.Add(item);
                else chosen.Remove(item);
                Update();
            };
            rows.Children.Add(box);
        }
        Update();
        review.Click += (_, _) =>
        {
            if (allowed() && chosen.Count is > 0 and <= 16) submit(chosen.ToArray());
            else cancel();
        };
        return Frame(label("proxy.uninstall_pick"), rows, Cancel(label, cancel), review);
    }

    internal static Control Codes(ProxyUninstallAuthorization[] grants, Func<string, string> label, Func<bool> allowed, Action close)
    {
        var expires = grants.Min(g => g.ExpiresAt);
        var reveal = new CheckBox { Content = label("proxy.uninstall_reveal") };
        var code = new SelectableTextBlock { Text = "", TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var rows = new StackPanel { Spacing = 10 };
        rows.Children.Add(Text("Linux    --proxy-authorizations\nWindows    -ProxyAuthorizations"));
        rows.Children.Add(reveal);
        rows.Children.Add(code);
        foreach (var grant in grants)
            rows.Children.Add(Text($"{grant.DataId}   {grant.RecordId:D}\n{grant.PlanId}"));
        var revoke = new Button { Content = label("proxy.uninstall_revoke"), Classes = { "primary" } };
        var view = Frame(string.Format(label("proxy.uninstall_instructions"), expires.ToLocalTime().ToString("T")), rows, revoke);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        var closed = false;
        bool Valid() => !closed && allowed() && expires > DateTimeOffset.UtcNow;
        void Clear()
        {
            closed = true;
            timer.Stop();
            reveal.IsChecked = false;
            code.Text = "";
        }
        void Finish()
        {
            if (closed) return;
            Clear();
            close();
        }
        reveal.IsCheckedChanged += (_, _) =>
        {
            code.IsVisible = reveal.IsChecked == true && Valid();
            code.Text = code.IsVisible ? string.Join(",", grants.Select(g => g.AuthorizationId)) : "";
        };
        revoke.Click += (_, _) => Finish();
        timer.Tick += (_, _) => { if (!Valid()) Finish(); };
        view.AttachedToVisualTree += (_, _) => timer.Start();
        view.DetachedFromVisualTree += (_, _) => Clear();
        return view;
    }
}
