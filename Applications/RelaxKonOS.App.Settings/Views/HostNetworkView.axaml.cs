using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia;
using Avalonia.Interactivity;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public partial class HostNetworkView : UserControl
{
    public static readonly StyledProperty<bool> IsAdapterDetailPageProperty =
        AvaloniaProperty.Register<HostNetworkView, bool>(nameof(IsAdapterDetailPage));
    public bool IsAdapterDetailPage
    {
        get => GetValue(IsAdapterDetailPageProperty);
        set => SetValue(IsAdapterDetailPageProperty, value);
    }
    public HostNetworkView()
    {
        InitializeComponent();
        Confirmation.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && Confirmation.IsVisible)
                Dispatcher.UIThread.Post(() => { if (Confirmation.IsEffectivelyVisible) Confirmation.BringIntoView(); });
        };
        ErrorText.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBlock.TextProperty) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (DataContext is not IHostNetworkEditor editor) return;
                var field = IsAdapterDetailPage ? editor.InvalidField : null;
                foreach (var message in new[] { AddressError, PrefixLengthError, GatewayError, DnsServersError })
                {
                    message.IsVisible = field is not null && message.Name == field + "Error";
                    message.Text = message.IsVisible ? editor.Problem : "";
                }
                ErrorText.IsVisible = editor.HasProblem && field is null;
                if (field is not null && this.FindControl<TextBox>(field + "Input") is { IsEffectivelyVisible: true } input)
                {
                    input.Focus();
                    input.SelectAll();
                    this.FindControl<TextBlock>(field + "Error")?.BringIntoView();
                }
                else if (ErrorText.IsEffectivelyVisible && !editor.HasPendingConfirmation) ErrorText.BringIntoView();
            });
        };
    }
    private void OnAdapterClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: INetworkAdapterItem adapter } && DataContext is IHostNetworkEditor editor)
            editor.OpenAdapter(adapter);
    }
}
