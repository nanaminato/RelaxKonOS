using Avalonia.Controls;
using Avalonia.Input;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Docker.Views;

public partial class DockerLoginRequiredView : UserControl
{
    public DockerLoginRequiredView()
    {
        InitializeComponent();
        Loaded += (_, _) => ReopenButton.Focus();
    }

    internal void AttachActions(IExternalAppWindowHandle owner, Action reopen)
    {
        var closed = owner.Closed;
        void Close(bool retry)
        {
            if (closed.IsCancellationRequested) return;
            owner.Window.CloseCommand.Execute(null);
            if (retry && closed.IsCancellationRequested) reopen();
        }
        ReopenButton.Click += (_, _) => Close(true);
        CloseButton.Click += (_, _) => Close(false);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            Close(false);
        };
    }

    public DockerLoginRequiredView(DockerText text, ISystemLanguage language) : this()
    {
        void UpdateLabels() => DataContext = new { Labels = text };
        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args) => UpdateLabels();
        UpdateLabels();
        AttachedToVisualTree += (_, _) =>
        {
            UpdateLabels();
            language.LanguageChanged += LanguageChanged;
        };
        DetachedFromVisualTree += (_, _) => language.LanguageChanged -= LanguageChanged;
    }
}
