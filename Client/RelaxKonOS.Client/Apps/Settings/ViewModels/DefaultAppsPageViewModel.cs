using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Runtime;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class DefaultAppsPageViewModel : SettingsPageViewModel
{
    private readonly ApplicationManager _apps;

    public DefaultAppsPageViewModel(ShellSettings settings, ApplicationManager apps, ISettingsPageContentFactory pages, Action? save)
        : base(settings, save)
    {
        _apps = apps;
        Content = pages.CreateDefaultApps(Save, key => T(key, key));
        _apps.RegistryChanged += OnRegistryChanged;
        RefreshApplications();
    }

    public override string Route => "default-apps";
    public override string DisplayNameKey => "settings.page.default_apps";
    public override string DisplayName => "Default apps";
    public ISettingsDefaultAppsContent Content { get; }
    public override object Presentation => Content;

    public void SetMappings(IEnumerable<DefaultAppMappingDto>? mappings) => Content.SetMappings(mappings);

    public IReadOnlyList<DefaultAppMappingDto> ToMappings() => Content.ToMappings();

    private void OnRegistryChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(RefreshApplications);

    private void RefreshApplications()
    {
        if (IsDisposed) return;
        Content.SetApplications(_apps.Registered
            .Select(app => new SettingsApplicationOption(app.Id.Value,
                T($"application.{app.Id.Value}.display_name", app.GetLocalizedMetadata(Settings.Language).DisplayName),
                app.FileExtensions, app.UriSchemes, app.SupportsTextFiles)).ToArray());
    }

    protected override void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs e)
    {
        RefreshApplications();
        Content.RefreshLanguage();
        base.OnLanguageChanged(sender, e);
    }

    protected override void DisposeCore() => _apps.RegistryChanged -= OnRegistryChanged;
}
