using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.AppSDK;

public enum ServerModuleFilter { All, Enabled, Disabled, PendingRestart }

public enum ServerModulesTab { Modules, Packages, Store, Security }

public interface IServerModulesBrowseState
{
    IReadOnlyList<IServerModuleFilterChoice> Filters { get; }
    IReadOnlyList<IServerModulesTabItem> Tabs { get; }
    IServerModuleFilterChoice SelectedFilter { get; set; }
    IServerModulesTabItem? SelectedTab { get; set; }
    string Search { get; set; }
    bool Matches(ServerModuleDto module, string displayName);
}
