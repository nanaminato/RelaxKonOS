using Avalonia.Controls;

namespace RelaxKonOS.App.Certificates.Views;

internal static class CertificateEditorLayout
{
    internal static void Attach(UserControl view, TextBox domains, Grid options, Control secondOption,
        CertificateManagerViewModel model, Func<string, Control?> fieldFor)
    {
        void Reveal(string name)
        {
            if (fieldFor(name) is not { } field) return;
            field.Focus(Avalonia.Input.NavigationMethod.Directional);
            // Include the caption above the editor. Checkboxes already contain their label.
            if (field is not CheckBox && field.Parent is StackPanel group) group.BringIntoView();
            else field.BringIntoView();
        }
        view.Loaded += (_, _) => model.InvalidEditorField += Reveal;
        view.Unloaded += (_, _) => model.InvalidEditorField -= Reveal;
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
