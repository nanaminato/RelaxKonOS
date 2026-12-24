using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.App.Firewall;

/// <summary>
/// One selectable firewall value (policy, action, direction or protocol). The label is resolved on
/// every read instead of being cached in the instance, so a display-language switch reaches the
/// combo boxes without rebuilding the list or losing the current selection.
/// </summary>
public sealed class FirewallOption : ObservableObject
{
    private readonly string _labelKey;
    private readonly Func<string, string, string> _localize;

    public FirewallOption(string value, string labelKey, Func<string, string, string> localize)
    {
        Value = value;
        _labelKey = labelKey;
        _localize = localize;
    }

    /// <summary>The structured token the Server and Helper validate; never a prompt string.</summary>
    public string Value { get; }

    public void RefreshLocalization() => OnPropertyChanged(nameof(Label));

    public string Label => _localize(_labelKey, _labelKey);

    public override string ToString() => Label;
}
