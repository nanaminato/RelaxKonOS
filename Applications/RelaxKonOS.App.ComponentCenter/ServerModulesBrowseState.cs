using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.App.ComponentCenter;

public sealed class ServerModulesBrowseState : IServerModulesBrowseState
{
    private string _search = "";
    private string _query = "";

    public ServerModulesBrowseState(Func<string, string> label)
    {
        Filters =
        [
            new FilterChoice(ServerModuleFilter.All, "server_modules.filter.all", label),
            new FilterChoice(ServerModuleFilter.Enabled, "server_modules.filter.enabled", label),
            new FilterChoice(ServerModuleFilter.Disabled, "server_modules.filter.disabled", label),
            new FilterChoice(ServerModuleFilter.PendingRestart, "server_modules.filter.pending", label),
        ];
        Tabs =
        [
            new TabChoice(ServerModulesTab.Modules, "server_modules.tab.modules", label),
            new TabChoice(ServerModulesTab.Packages, "server_modules.tab.packages", label),
            new TabChoice(ServerModulesTab.Store, "server_modules.tab.store", label),
            new TabChoice(ServerModulesTab.Security, "server_modules.tab.security", label),
        ];
        SelectedFilter = Filters[0];
        SelectedTab = Tabs[0];
    }

    public IReadOnlyList<IServerModuleFilterChoice> Filters { get; }
    public IReadOnlyList<IServerModulesTabItem> Tabs { get; }
    public IServerModuleFilterChoice SelectedFilter { get; set; }
    public IServerModulesTabItem? SelectedTab { get; set; }
    public string Search
    {
        get => _search;
        set
        {
            _search = value;
            _query = value.Trim();
        }
    }

    public bool Matches(ServerModuleDto module, string displayName)
    {
        if (_query.Length > 0
            && !module.Id.Contains(_query, StringComparison.OrdinalIgnoreCase)
            && module.Name?.Contains(_query, StringComparison.OrdinalIgnoreCase) != true
            && !displayName.Contains(_query, StringComparison.OrdinalIgnoreCase))
            return false;

        return SelectedFilter.Filter switch
        {
            ServerModuleFilter.Enabled => module.DesiredEnabled,
            ServerModuleFilter.Disabled => !module.DesiredEnabled,
            ServerModuleFilter.PendingRestart => module.RestartRequired,
            _ => true,
        };
    }

    private sealed record FilterChoice(ServerModuleFilter Filter, string Key, Func<string, string> Localize) : IServerModuleFilterChoice
    {
        public string Label => Localize(Key);
    }

    private sealed record TabChoice(ServerModulesTab Tab, string Key, Func<string, string> Localize) : IServerModulesTabItem
    {
        public string Label => Localize(Key);
    }
}
