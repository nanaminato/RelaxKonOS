namespace RelaxKonOS.AppSDK;

public interface IComponentCenterSearchState
{
    string Text { get; set; }
    bool Matches(string label, string rowId, string? componentId);
}
