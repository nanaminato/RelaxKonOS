using System.ComponentModel;
using System.Windows.Input;

namespace RelaxKonOS.Settings.Contracts;

public interface IPersonalizationLayoutPage
{
    IPersonalizationLayout Editor { get; }
}

public interface IPersonalizationLayout : INotifyPropertyChanged
{
    Func<string, string> Labels { get; }
    IReadOnlyList<PersonalizationOption> ShellChoices { get; }
    bool IsSwitchingShell { get; }
    string? LayoutError { get; }
    bool CanRetryLayout { get; }
    ICommand RetryLayoutCommand { get; }
    string SelectedShellId { get; set; }
    ICommand ResetLayoutCommand { get; }
}
