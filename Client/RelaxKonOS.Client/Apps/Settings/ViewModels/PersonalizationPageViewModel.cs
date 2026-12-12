using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.Shell;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class PersonalizationPageViewModel : SettingsPageViewModel
{
    private readonly DesktopPersonalizationSource _source;

    public PersonalizationPageViewModel(ShellSettings settings, ISettingsPageContentFactory pages, Action? save,
        IShellCatalog? shellCatalog = null, ISystemStyleRegistry? systemStyles = null,
        ActivateDesktopLayout? activateShell = null) : base(settings, save)
    {
        var services = App.Services;
        var localization = services.GetRequiredService<LocalizationService>();
        _source = new DesktopPersonalizationSource(settings,
            shellCatalog ?? services.GetRequiredService<IShellCatalog>(),
            systemStyles ?? services.GetRequiredService<ISystemStyleRegistry>(),
            activateShell ?? services.GetRequiredService<ActivateDesktopLayout>());
        try
        {
            Editor = pages.CreatePersonalization(_source, localization, localization.Get, Save);
        }
        catch
        {
            _source.Dispose();
            throw;
        }
    }

    public ISettingsPersonalizationEditor Editor { get; }
    public override string Route => "personalization";
    public override string DisplayNameKey => "settings.page.personalization";
    public override string DisplayName => "Personalization";
    public override object Presentation => Editor;

    protected override void DisposeCore()
    {
        Editor.Dispose();
        _source.Dispose();
    }
}
