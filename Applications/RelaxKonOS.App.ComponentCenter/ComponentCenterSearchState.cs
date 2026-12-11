using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ComponentCenter;

public sealed class ComponentCenterSearchState : IComponentCenterSearchState
{
    private string _text = "";
    private string _query = "";

    public string Text
    {
        get => _text;
        set
        {
            _text = value;
            _query = value.Trim();
        }
    }

    public bool Matches(string label, string rowId, string? componentId) =>
        _query.Length == 0
        || label.Contains(_query, StringComparison.CurrentCultureIgnoreCase)
        || rowId.Contains(_query, StringComparison.OrdinalIgnoreCase)
        || componentId?.Contains(_query, StringComparison.OrdinalIgnoreCase) == true;
}
