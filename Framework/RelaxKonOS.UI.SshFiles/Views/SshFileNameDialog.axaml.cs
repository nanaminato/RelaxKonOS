using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileNameDialog : Window
{
    public SshLabels Labels { get; }

    public SshFileNameDialog(string title, string initial, ISystemLanguage language)
    {
        Labels = new SshLabels(language);
        InitializeComponent();
        Title = title;
        NameEditor.Text = initial;
        Opened += (_, _) => { NameEditor.Focus(); NameEditor.SelectAll(); };
    }

    private void Save_Click(object? sender, RoutedEventArgs e) => Close(NameEditor.Text);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

    private void NameEditor_KeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true; Close(NameEditor.Text);
                break;
            case Key.Escape:
                e.Handled = true; Close(null);
                break;
        }
    }
}
