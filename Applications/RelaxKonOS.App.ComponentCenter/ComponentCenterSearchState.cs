using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ComponentCenter;

public sealed class ComponentCenterSearchState : IComponentCenterSearchState
{
    private string _text = "";
    private string[] _terms = [];

    public string Text
    {
        get => _text;
        set
        {
            _text = value;
            _terms = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public bool Matches(string label, string rowId, string? componentId) =>
        _terms.All(term => label.Contains(term, StringComparison.CurrentCultureIgnoreCase)
            || rowId.Contains(term, StringComparison.OrdinalIgnoreCase)
            || componentId?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);
}
