using Avalonia.Controls;

namespace RelaxKonOS.App.Certificates.Views;

internal static class CertificateEditorLayout
{
    internal static void Attach(UserControl view, TextBox domains, Grid options, Control secondOption)
    {
        view.Loaded += (_, _) => domains.Focus();
        bool compact = false;
        options.SizeChanged += (_, e) =>
        {
            var stack = e.NewSize.Width < 440;
            if (compact == stack) return;
            compact = stack;
            options.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,*");
            options.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "Auto");
            Grid.SetColumn(secondOption, stack ? 0 : 1);
            Grid.SetRow(secondOption, stack ? 1 : 0);
        };
    }
}
