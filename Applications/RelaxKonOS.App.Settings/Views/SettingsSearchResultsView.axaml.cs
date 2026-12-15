using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public partial class SettingsSearchResultsView : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<SettingsSearchEntry>?> ResultsProperty =
        AvaloniaProperty.Register<SettingsSearchResultsView, IReadOnlyList<SettingsSearchEntry>?>(nameof(Results));
    public static readonly StyledProperty<ICommand?> OpenResultCommandProperty =
        AvaloniaProperty.Register<SettingsSearchResultsView, ICommand?>(nameof(OpenResultCommand));
    public static readonly StyledProperty<string?> CatalogProblemProperty =
        AvaloniaProperty.Register<SettingsSearchResultsView, string?>(nameof(CatalogProblem));
    public static readonly StyledProperty<bool> HasNoResultsProperty =
        AvaloniaProperty.Register<SettingsSearchResultsView, bool>(nameof(HasNoResults));
    public static readonly StyledProperty<string?> NoResultsLabelProperty =
        AvaloniaProperty.Register<SettingsSearchResultsView, string?>(nameof(NoResultsLabel));
    public static readonly StyledProperty<string?> ResultsLabelProperty =
        AvaloniaProperty.Register<SettingsSearchResultsView, string?>(nameof(ResultsLabel));

    public IReadOnlyList<SettingsSearchEntry>? Results { get => GetValue(ResultsProperty); set => SetValue(ResultsProperty, value); }
    public ICommand? OpenResultCommand { get => GetValue(OpenResultCommandProperty); set => SetValue(OpenResultCommandProperty, value); }
    public string? CatalogProblem { get => GetValue(CatalogProblemProperty); set => SetValue(CatalogProblemProperty, value); }
    public bool HasNoResults { get => GetValue(HasNoResultsProperty); set => SetValue(HasNoResultsProperty, value); }
    public string? NoResultsLabel { get => GetValue(NoResultsLabelProperty); set => SetValue(NoResultsLabelProperty, value); }
    public string? ResultsLabel { get => GetValue(ResultsLabelProperty); set => SetValue(ResultsLabelProperty, value); }

    public SettingsSearchResultsView() => InitializeComponent();

    internal bool LeavesResults(Key key)
    {
        if (Matches.Items.Count == 0 || key is not (Key.Up or Key.Down)) return false;
        var edge = key == Key.Up ? 0 : Matches.Items.Count - 1;
        return Matches.ContainerFromIndex(edge)?.IsKeyboardFocusWithin == true;
    }

    internal bool ActivateFromSearch(Key key)
    {
        if (!IsEffectivelyVisible || Matches.Items.Count == 0) return false;
        var index = key == Key.Up ? Matches.Items.Count - 1 : 0;
        Matches.SelectedIndex = index;
        if (key == Key.Enter) return OpenSelectedResult();
        return FocusResult(index);
    }

    internal bool RestoreResult(string id)
    {
        for (var i = 0; i < Matches.Items.Count; i++)
        {
            if (Matches.Items[i] is not SettingsSearchEntry entry || entry.SettingId != id) continue;
            Matches.SelectedIndex = i;
            return FocusResult(i);
        }
        return false;
    }

    private bool FocusResult(int index)
    {
        Matches.ScrollIntoView(index);
        Matches.UpdateLayout();
        return Matches.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional) == true;
    }

    private void OnTapped(object? sender, TappedEventArgs args)
    {
        if (args.Source is not Visual source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: SettingsSearchEntry entry }) return;
        Matches.SelectedItem = entry;
        args.Handled = OpenSelectedResult();
    }

    private void OnKeyDown(object? sender, KeyEventArgs args)
    {
        if (!args.Handled && args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.None)
            args.Handled = OpenSelectedResult();
    }

    private bool OpenSelectedResult()
    {
        if (Matches.SelectedItem is not SettingsSearchEntry entry
            || OpenResultCommand is not { } command || !command.CanExecute(entry)) return false;
        Matches.SelectedItem = null;
        command.Execute(entry);
        return true;
    }
}
