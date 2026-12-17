using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Firewall.Views;

/// <summary>
/// Firewall workspace. One host reading feeds both pages; the rules page keeps the table elastic so
/// a long rule set scrolls inside its own surface instead of pushing the actions out of view.
/// </summary>
public partial class FirewallWorkspace : UserControl
{
    private const int PageCount = 3;
    public Func<Control?>? CreateNativeObservation { get; init; }

    public FirewallWorkspace()
    {
        InitializeComponent();
        RelaxKonOS.WindowManager.CompactWorkspaceNavigation.Install(this, WorkspaceBody,
            LocExtension.CreateBinding(this, "common.view"));
        ProtectionHeader.SizeChanged += (_, e) =>
        {
            var stacked = e.NewSize.Width < 360;
            Grid.SetColumnSpan(ProtectionInfo, stacked ? 2 : 1);
            Grid.SetRow(ProtectionActions, stacked ? 1 : 0);
            Grid.SetColumn(ProtectionActions, stacked ? 0 : 1);
            ProtectionHeader.RowSpacing = stacked ? 8 : 0;
        };
        PolicyFields.SizeChanged += (_, e) => PolicyFields.Columns = e.NewSize.Width < 400 ? 1 : 2;
        WorkspaceBody.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Height < 360;
            Page1.Margin = compact ? new Thickness(10, 4) : new Thickness(22, 18);
            Page1.RowSpacing = compact ? 2 : 10;
            RuleTable.Classes.Set("compact", compact);
            RulesTitle.IsVisible = !compact;
            RuleCount.IsVisible = !compact || e.NewSize.Width >= 500;
            Grid.SetRow(FilterRow, compact ? 0 : 1);
            Grid.SetColumnSpan(FilterRow, compact ? 1 : 2);
            RulesHeader.RowSpacing = compact ? 0 : 10;
            RuleActions.Padding = compact ? new Thickness(6, 3) : new Thickness(14, 10);
            RuleSummary.MaxHeight = compact ? 0 : double.PositiveInfinity;
            EmptyRulesPanel.Padding = EmptyFilterPanel.Padding = compact ? new Thickness(8, 4) : new Thickness(26, 20);
        };
        ShowPage(0);
        AttachedToVisualTree += (_, _) => PageButton2.IsVisible = CreateNativeObservation is not null;
        ClearRuleFilter.Click += (_, _) => RuleFilterBox.Focus();
        AddHandler(KeyDownEvent, OnFilterKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !RuleFilterBox.IsEffectivelyVisible) return;
        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            if (!RuleFilterBox.Focus(NavigationMethod.Directional)) return;
            RuleFilterBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && RuleFilterBox.IsFocused &&
                 DataContext is FirewallViewModel { Rules.Count: > 0 })
        {
            if (!RuleTable.Focus(NavigationMethod.Directional)) return;
            if (RuleTable.SelectedIndex < 0) RuleTable.SelectedIndex = 0;
            RuleTable.ScrollIntoView(RuleTable.SelectedItem, null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                 (RuleFilterBox.IsFocused || ClearRuleFilter.IsFocused || RuleTable.IsKeyboardFocusWithin) &&
                 DataContext is FirewallViewModel { HasFilter: true } vm)
        {
            vm.ClearFilterCommand.Execute(null);
            RuleFilterBox.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
    }

    public FirewallWorkspace(FirewallViewModel viewModel) : this() => DataContext = viewModel;

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var page)) ShowPage(page);
    }

    private void ShowPage(int page)
    {
        for (var index = 0; index < PageCount; index++)
        {
            this.FindControl<Control>($"Page{index}")!.IsVisible = index == page;
            this.FindControl<Button>($"PageButton{index}")!.Classes.Set("nav-selected", index == page);
        }
        if (page == 2) Page2.Content ??= CreateNativeObservation?.Invoke();
    }

    /// <summary>Moves the identity and refresh command into the host window's title bar.</summary>
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window, HeaderActions);
    }
}
