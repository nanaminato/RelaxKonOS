using System.Text.Json;
using Avalonia.Controls;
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
        void Open(string applicationId, string errorKey)
        {
            if (closed.IsCancellationRequested) return;
            var opened = context.Activations.Activate(RelaxKonOsActivationUris.LaunchApplication(new AppId(applicationId)));
            if (!closed.IsCancellationRequested)
                view.ShowResult(opened.IsAccepted ? null : errorKey);
        }
        view.FindControl<Button>("OpenNotebookButton")!.Click += (_, _) => Open("relaxkonos.notepad", "welcome.notepad_failed");
        view.FindControl<Button>("OpenExplorerButton")!.Click += (_, _) => Open("relaxkonos.explorer", "welcome.files_failed");
        view.FindControl<Button>("OpenSettingsButton")!.Click += (_, _) => Open("relaxkonos.settings", "welcome.settings_failed");
        view.FindControl<Button>("InstallerButton")!.Click += (_, _) => Open("relaxkonos.appinstaller", "welcome.installer_failed");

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

    public WelcomeView() => InitializeComponent();

    private Dictionary<string, string> _strings = new();

    internal void ShowResult(string? errorKey)
    {
        LaunchError.Tag = errorKey;
        LaunchError.Text = errorKey is null ? null : _strings[errorKey];
        InstallerButton.IsVisible = errorKey != "welcome.installer_failed";
        LaunchNotice.IsVisible = errorKey is not null;
        if (errorKey is not null) LaunchNotice.BringIntoView();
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
                    break;
            }
        }
        return text["welcome.window_title"];
    }

    private sealed record LanguageFile(Dictionary<string, string> Strings);
}
