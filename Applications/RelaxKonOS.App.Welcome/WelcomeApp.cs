using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;

namespace RelaxKonOS.App.Welcome;

public sealed class WelcomeApp : IExternalRemoteApplication
{
    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.welcome"), "Welcome",
        "1.0.0", "🏠", "Get started with RelaxKonOS");

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var view = new WelcomeView();
        var language = context.SystemLanguage;
        var window = context.Windows.ShowWindow(view.Localize(language.CurrentLanguage), view,
            bounds: new Rect(120, 80, 720, 480), iconGlyph: Manifest.IconGlyph);
        var closed = window.Closed;
        void BindLaunch(string name, string applicationId, string errorKey)
        {
            var source = view.FindControl<Button>(name)!;
            source.Click += (_, _) =>
            {
                if (closed.IsCancellationRequested) return;
                var opened = context.Activations.Activate(RelaxKonOsActivationUris.LaunchApplication(new AppId(applicationId)));
                if (!closed.IsCancellationRequested)
                    view.ShowResult(source, opened.IsAccepted ? null : errorKey);
            };
        }
        BindLaunch("OpenNotebookButton", "relaxkonos.notepad", "welcome.notepad_failed");
        BindLaunch("OpenExplorerButton", "relaxkonos.explorer", "welcome.files_failed");
        BindLaunch("OpenSettingsButton", "relaxkonos.settings", "welcome.settings_failed");
        BindLaunch("InstallerButton", "relaxkonos.appinstaller", "welcome.installer_failed");

        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
        {
            void Refresh()
            {
                if (!closed.IsCancellationRequested)
                    window.Window.Title = view.Localize(args.CurrentLanguage);
            }

            if (Dispatcher.UIThread.CheckAccess()) Refresh();
            else Dispatcher.UIThread.Post(Refresh);
        }

        language.LanguageChanged += LanguageChanged;
        closed.Register(() => language.LanguageChanged -= LanguageChanged);
        return Task.CompletedTask;
    }
}

public sealed partial class WelcomeView : UserControl
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private Button? _origin;

    public WelcomeView()
    {
        InitializeComponent();
        DismissNotice.Click += (_, _) => Dismiss();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!LaunchNotice.IsVisible || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            Dismiss();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void Dismiss()
    {
        LaunchNotice.IsVisible = false;
        _origin?.Focus(NavigationMethod.Directional);
        _origin?.BringIntoView();
        _origin = null;
    }

    private Dictionary<string, string> _strings = new();

    internal void ShowResult(Button source, string? errorKey)
    {
        if (source != InstallerButton) _origin = source;
        LaunchError.Tag = errorKey;
        LaunchError.Text = errorKey is null ? null : _strings[errorKey];
        var action = errorKey == "welcome.installer_failed" ? "welcome.retry" : "welcome.installer";
        InstallerButton.Tag = action;
        InstallerButton.Content = _strings[action];
        Avalonia.Automation.AutomationProperties.SetName(InstallerButton, _strings[action]);
        LaunchNotice.IsVisible = errorKey is not null;
        if (errorKey is null) _origin = null;
        else
        {
            InstallerButton.Focus(NavigationMethod.Directional);
            LaunchNotice.BringIntoView();
        }
    }

    internal string Localize(string culture)
    {
        var language = culture.Split('-', 2)[0].ToLowerInvariant() switch
        {
            "ja" => "ja-JP",
            "zh" => "zh-CN",
            _ => "en-US"
        };
        using var stream = typeof(WelcomeView).Assembly.GetManifestResourceStream($"Welcome.Localization.{language}.json")!;
        var text = JsonSerializer.Deserialize<LanguageFile>(stream, Json)!.Strings;
        _strings = text;
        foreach (var control in this.GetLogicalDescendants().OfType<Control>())
        {
            if (control.Tag is not string key || !text.TryGetValue(key, out var value)) continue;
            switch (control)
            {
                case TextBlock label:
                    label.Text = value;
                    break;
                case Button button:
                    button.Content = value;
                    Avalonia.Automation.AutomationProperties.SetName(button, value);
                    break;
            }
        }
        return text["welcome.window_title"];
    }

    private sealed record LanguageFile(Dictionary<string, string> Strings);
}
