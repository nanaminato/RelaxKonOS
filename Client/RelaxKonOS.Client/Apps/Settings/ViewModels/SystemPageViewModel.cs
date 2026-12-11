using RelaxKonOS.Client.Services;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class SystemPageViewModel : SettingsPageViewModel
{
    public SystemPageViewModel(ShellSettings settings, ISettingsPageContentFactory pages,
        ISettingsSessionOverview source, LocalizationService localization, HostIdentityEditorViewModel hostIdentity)
        : base(settings, null)
    {
        HostIdentity = hostIdentity;
        Editor = pages.CreateSystem(source, localization, localization.Get, hostIdentity);
    }

    public HostIdentityEditorViewModel HostIdentity { get; }
    public ISettingsSystemEditor Editor { get; }
    public override string Route => "system";
    public override string DisplayNameKey => "settings.page.system";
    public override string DisplayName => "System";
    public override object Presentation => Editor;

    protected override void DisposeCore()
    {
        Editor.Dispose();
        HostIdentity.Dispose();
    }
}
