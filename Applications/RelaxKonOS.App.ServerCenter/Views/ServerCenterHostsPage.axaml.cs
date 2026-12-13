using Avalonia.Controls;
using Avalonia.Data.Converters;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ServerCenter.Views;
public partial class ServerCenterHostsPage : UserControl
{
    public static readonly IValueConverter HasAlias = new FuncValueConverter<ServerHostTarget, bool>(target =>
        target is not null && target.DisplayName != ServerHostTargetRules.EndpointIdentity(target.SshHost, target.SshPort));

    public static readonly IValueConverter LoginAddress = new FuncValueConverter<ServerHostTarget, string>(target =>
    {
        if (target is null) return string.Empty;
        var host = target.SshHost.Contains(':') ? $"[{target.SshHost}]" : target.SshHost;
        return FormattableString.Invariant($"{target.SshUserName}@{host}:{target.SshPort}");
    });

    public ServerCenterHostsPage(IServerCenterHostsPresentation presentation)
    {
        InitializeComponent();
        DataContext = presentation;
        void ArrangeKeys()
        {
            var stacked = HostScroll.Bounds.Width < 530;
            Grid.SetRow(ObservedKey, stacked && PinnedKey.IsVisible ? 1 : 0);
            Grid.SetColumn(ObservedKey, !stacked && PinnedKey.IsVisible ? 1 : 0);
            Grid.SetColumnSpan(ObservedKey, !stacked && !PinnedKey.IsVisible ? 2 : 1);
        }
        PinnedKey.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) ArrangeKeys();
        };
        var compact = false;
        AttachedToVisualTree += (_, _) => ArrangeKeys();
        HostScroll.SizeChanged += (_, e) =>
        {
            var stack = e.NewSize.Width < 530;
            if (stack == compact) return;
            compact = stack;
            HostFields.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,92,*");
            HostFields.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto,Auto,Auto,Auto" : "Auto,Auto,Auto");
            Grid.SetColumn(PortField, stack ? 0 : 1);
            Grid.SetRow(PortField, stack ? 1 : 0);
            Grid.SetColumn(UserField, stack ? 0 : 2);
            Grid.SetRow(UserField, stack ? 2 : 0);
            Grid.SetRow(DisplayField, stack ? 3 : 1);
            Grid.SetRow(PasswordField, stack ? 4 : 2);
            Grid.SetColumnSpan(DisplayField, stack ? 1 : 3);
            Grid.SetColumnSpan(PasswordField, stack ? 1 : 3);
            Fingerprints.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,*");
            Fingerprints.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "Auto");
            ArrangeKeys();
        };
    }
}
