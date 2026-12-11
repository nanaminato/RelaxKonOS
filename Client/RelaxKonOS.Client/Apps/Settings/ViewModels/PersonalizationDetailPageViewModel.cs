using RelaxKonOS.Client.Services;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

/// <summary>Detail routes share one editor and its existing persistence lifecycle.</summary>
public abstract class PersonalizationDetailPageViewModel : SettingsPageViewModel
{
    protected PersonalizationDetailPageViewModel(ShellSettings settings, PersonalizationPageViewModel parent) : base(settings, null) => Editor = parent.Editor;
    public ISettingsPersonalizationEditor Editor { get; }
}
public sealed class PersonalizationColorsPageViewModel(ShellSettings settings, PersonalizationPageViewModel editor) : PersonalizationDetailPageViewModel(settings, editor), IPersonalizationColorsPage
{
    IPersonalizationColors IPersonalizationColorsPage.Editor => Editor;
    public override string Route => "personalization/colors";
    public override string DisplayNameKey => "settings.colors_and_mode";
    public override string DisplayName => "Colors and mode";
}
public sealed class PersonalizationStylePageViewModel(ShellSettings settings, PersonalizationPageViewModel editor) : PersonalizationDetailPageViewModel(settings, editor), IPersonalizationStylePage
{
    IPersonalizationStyle IPersonalizationStylePage.Editor => Editor;
    public override string Route => "personalization/style";
    public override string DisplayNameKey => "settings.system_style";
    public override string DisplayName => "System style";
}
public sealed class PersonalizationLayoutPageViewModel(ShellSettings settings, PersonalizationPageViewModel editor) : PersonalizationDetailPageViewModel(settings, editor), IPersonalizationLayoutPage
{
    IPersonalizationLayout IPersonalizationLayoutPage.Editor => Editor;
    public override string Route => "personalization/layout";
    public override string DisplayNameKey => "settings.desktop_layout";
    public override string DisplayName => "Desktop layout";
}
public sealed class PersonalizationBackgroundPageViewModel(ShellSettings settings, PersonalizationPageViewModel editor) : PersonalizationDetailPageViewModel(settings, editor), IPersonalizationBackgroundPage
{
    IPersonalizationBackground IPersonalizationBackgroundPage.Editor => Editor;
    public override string Route => "personalization/background";
    public override string DisplayNameKey => "settings.wallpaper";
    public override string DisplayName => "Background";
}
