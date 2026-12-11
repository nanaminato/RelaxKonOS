using Avalonia.Controls;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Settings.Views;

public partial class ServerHttpsDialogView : UserControl
{
    public ServerHttpsDialogView() => InitializeComponent();

    public ISystemLanguage? Language { get; init; }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Language is not null) Language.LanguageChanged += RefreshLabels;
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (Language is not null) Language.LanguageChanged -= RefreshLabels;
        base.OnDetachedFromVisualTree(e);
    }

    private void RefreshLabels(object? sender, SystemLanguageChangedEventArgs e) =>
        (DataContext as ServerHttpsViewModel)?.RefreshLabels();
}
