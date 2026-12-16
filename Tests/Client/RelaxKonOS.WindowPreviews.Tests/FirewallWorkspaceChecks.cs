using RelaxKonOS.App.Firewall;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.App.Firewall.Views;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Firewall;
using AppContext = System.AppContext;

internal static class FirewallWorkspaceChecks
{
    public static void Run(ShellSettings settings)
    {
        var languageBefore = settings.Language;
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "firewall");
        Directory.CreateDirectory(output);
        try
        {
            settings.Language = "en-US";
            Dispatcher.UIThread.RunJobs();
            var model = Model(out _);
            var workspace = new FirewallWorkspace(model);
            var header = workspace.FindControl<RelaxKonOS.WindowManager.WorkspaceWindowHeader>("Header")!;
            Dispatcher.UIThread.RunJobs();
            var title = header.Title;
            var policy = model.Policies.First(option => option.Value == "allow");
            model.SelectedIncomingPolicy = policy;
            var row = model.Rules[0];
            var label = policy.Label;
            var sentence = row.Sentence;
            var rowRefreshed = false;
            row.PropertyChanged += (_, _) => rowRefreshed = true;
            settings.Language = "zh-CN";
            Dispatcher.UIThread.RunJobs();
            Check(rowRefreshed && policy.Label != label && row.Sentence != sentence
                && ReferenceEquals(model.SelectedIncomingPolicy, policy) && ReferenceEquals(model.Rules[0], row),
                "Changing language refreshes application-owned rule and policy labels without replacing the selection.");
            Check(title == "Firewall" && header.Title == LocalizedText.Get("application.relaxkonos.firewall.display_name")
                && header.Title != title, "The application workspace header updates when the display language changes.");
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = language;
                Dispatcher.UIThread.RunJobs();
                FirewallObservationViewChecks.Layout();
                Render(language, output);
            }
        }
        finally
        {
            settings.Language = languageBefore;
            Dispatcher.UIThread.RunJobs();
        }
        EmptyAndFilterStates(settings, output);
        EditorState(settings, output);
        AccessStates(settings, output);
        DarkRender(settings, output);
        Console.WriteLine("Firewall workspace checks passed (" + output + ").");
    }

    /// <summary>Renders the real workspace in one language and asserts what the page shows.</summary>
    private static void Render(string language, string output)
    {
        var vm = Model(out _);
        var view = new FirewallWorkspace(vm);
        var window = new Window { Width = 1120, Height = 780, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Check(view.FindControl<ScrollViewer>("Page0")!.IsVisible && !view.FindControl<Grid>("Page1")!.IsVisible,
                language + ": the host facts open on the overview page.");
            foreach (var name in new[] { "IncomingPolicyBox", "OutgoingPolicyBox" })
            {
                var box = view.FindControl<ComboBox>(name)!;
                var label = box.GetVisualParent()!.GetVisualChildren().OfType<TextBlock>().Single();
                Check(!string.IsNullOrWhiteSpace(label.Text) && AutomationProperties.GetName(box) == label.Text,
                    $"{language}: {name} exposes its policy direction.");
            }
            var filter = view.FindControl<TextBox>("RuleFilterBox")!;
            Check(!string.IsNullOrWhiteSpace(filter.PlaceholderText) && AutomationProperties.GetName(filter) == filter.PlaceholderText,
                $"{language}: the filter exposes its searchable fields.");
            var activeLabel = language switch { "zh-CN" => "已启用", "ja-JP" => "有効", _ => "Active" };
            Check(vm.StatePillText == activeLabel && vm.StatePillOk,
                language + ": an enabled host reads as active rather than as a generic status line.");
            Check(view.FindControl<Button>("DeleteRuleButton")!.IsEffectivelyEnabled == false,
                language + ": rule actions stay unavailable until a rule is selected.");
            Check(view.FindControl<Button>("SaveDefaultsButton")!.IsEffectivelyEnabled == false,
                language + ": saving defaults is not offered while they match the host.");

            vm.SelectedIncomingPolicy = vm.Policies.First(option => option.Value == "allow");
            Dispatcher.UIThread.RunJobs();
            Check(view.FindControl<Button>("SaveDefaultsButton")!.IsEffectivelyEnabled && vm.HasDefaultChanges,
                language + ": a changed policy enables save and marks the change as pending.");
            vm.SelectedIncomingPolicy = vm.Policies.First(option => option.Value == "deny");
            Dispatcher.UIThread.RunJobs();
            Check(!vm.HasDefaultChanges, language + ": returning to the host policy clears the pending change again.");

            Capture(window, Path.Combine(output, language + "-overview.png"), 1120, 780);

            view.FindControl<Button>("PageButton1")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(view.FindControl<Grid>("Page1")!.IsVisible && !view.FindControl<ScrollViewer>("Page0")!.IsVisible,
                language + ": the rules page replaces the overview instead of stacking below it.");
            var table = view.FindControl<DataGrid>("RuleTable")!;
            Check(Rows(table) == 3, language + ": every host rule reaches the table.");
            Check(vm.Rules.All(row => row.ActionLabel != row.Rule.Action
                    && row.DirectionLabel != row.Rule.Direction
                    && row.ProtocolLabel != row.Rule.Protocol)
                && vm.Rules.Where(row => row.Rule.Source == "any").All(row => row.SourceLabel != "any")
                && vm.Rules.Where(row => row.Rule.Destination == "any").All(row => row.DestinationLabel != "any"),
                language + ": table cells read localized labels instead of raw host tokens.");

            vm.SelectedRow = vm.Rules[0];
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(view.FindControl<Button>("DeleteRuleButton")!.IsEffectivelyEnabled
                && view.FindControl<Button>("EditRuleButton")!.IsEffectivelyEnabled,
                language + ": selecting a rule enables its actions.");
            Check(vm.SelectedRuleSentence.Length > 0 && !vm.SelectedRuleSentence.Contains("firewall.", StringComparison.Ordinal),
                language + ": the selected rule reads back as one sentence.");
            Capture(window, Path.Combine(output, language + "-rules.png"), 1120, 780);

            CheckNoUnresolvedText(view, language);

            view.FindControl<Button>("PageButton0")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            vm.SelectedRow = null;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var narrow = new Window { Width = 560, Height = 720, Content = new FirewallWorkspace(Model(out _)) };
            try
            {
                narrow.Show();
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                var compact = (FirewallWorkspace)narrow.Content!;
                var menu = compact.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(button => button.Name == "CompactWorkspaceMenu");
                Check(menu is { IsVisible: true },
                    language + ": a narrow window keeps the page navigation reachable from one menu button.");
                Capture(narrow, Path.Combine(output, language + "-compact.png"), 560, 720);
                var incoming = compact.FindControl<ComboBox>("IncomingPolicyBox")!;
                var outgoing = compact.FindControl<ComboBox>("OutgoingPolicyBox")!;
                var overview = compact.FindControl<ScrollViewer>("Page0")!;
                var defaults = (FirewallViewModel)compact.DataContext!;
                defaults.SelectedIncomingPolicy = defaults.Policies.First(option => option.Value == "allow");
                foreach (var width in new[] { 400, 320, 560 })
                {
                    narrow.Width = width;
                    narrow.Height = 320;
                    Dispatcher.UIThread.RunJobs();
                    narrow.UpdateLayout();
                    var from = incoming.TranslatePoint(default, compact)!.Value;
                    var to = outgoing.TranslatePoint(default, compact)!.Value;
                    Check(to.X + outgoing.Bounds.Width <= width - 40 && incoming.Bounds.Width >= 170 &&
                        (width == 560 ? from.Y == to.Y : to.Y >= from.Y + incoming.Bounds.Height),
                        $"{language}: both policy fields fit the card at {width} DIP.");
                    var save = compact.FindControl<Button>("SaveDefaultsButton")!;
                    Check(save.Focus(), $"{language}: keyboard focus reaches Save at {width} DIP.");
                    save.BringIntoView();
                    Dispatcher.UIThread.RunJobs();
                    narrow.UpdateLayout();
                    var y = save.TranslatePoint(default, overview)!.Value.Y;
                    Check(y >= 0 && y + save.Bounds.Height <= overview.Bounds.Height && defaults.HasDefaultChanges,
                        $"{language}: saving remains reachable with a pending draft at {width} DIP.");
                    Capture(narrow, Path.Combine(output, $"{language}-policies-{width}.png"), width, 320);
                    overview.Offset = default;
                    Dispatcher.UIThread.RunJobs();
                    narrow.UpdateLayout();
                    var info = compact.FindControl<StackPanel>("ProtectionInfo")!;
                    var actions = compact.FindControl<StackPanel>("ProtectionActions")!;
                    Check(actions.Bounds.Right <= info.GetVisualParent()!.Bounds.Width &&
                        (width == 560 ? actions.Bounds.Left >= info.Bounds.Right : actions.Bounds.Top >= info.Bounds.Bottom),
                        $"{language}: protection controls stay clear of the heading at {width} DIP.");
                    if (width == 320) Capture(narrow, Path.Combine(output, language + "-protection.png"), width, 320);
                }
                compact.FindControl<Button>("PageButton1")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var rules = (FirewallViewModel)compact.DataContext!;
                narrow.Width = 320;
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                var input = compact.FindControl<TextBox>("RuleFilterBox")!;
                var originalWidth = input.Bounds.Width;
                rules.RuleFilter = "1";
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                var clearButton = compact.FindControl<Button>("ClearRuleFilter")!;
                Check(input.Bounds.Width == originalWidth && originalWidth >= 160 && clearButton.IsEffectivelyVisible &&
                    clearButton.TranslatePoint(default, input)!.Value.X >= originalWidth - input.Padding.Right &&
                    !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(clearButton)),
                    language + ": clearing fits inside the filter without shifting the toolbar.");
                rules.SelectedRow = rules.Rules.First();
                narrow.Width = 400;
                narrow.Height = 320;
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                Capture(narrow, Path.Combine(output, language + "-compact-rules.png"), 400, 320);
                var compactTable = compact.FindControl<DataGrid>("RuleTable")!;
                Check(compactTable.Bounds.Height >= 120 && compactTable.Columns.All(column => column.ActualWidth >= 80),
                    language + ": compact rules retain two rows and readable column widths.");
                narrow.Height = 260;
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                Capture(narrow, Path.Combine(output, language + "-short-rules.png"), 400, 260);
                Check(compactTable.Bounds.Height >= compactTable.RowHeight + compactTable.ColumnHeaderHeight + 8 &&
                    compact.FindControl<TextBox>("RuleFilterBox")!.Bounds.Width >= 120 &&
                    compact.FindControl<Button>("DeleteRuleButton")!.IsEffectivelyEnabled,
                    language + ": the short window fits a complete rule, the filter and selected actions.");
                narrow.Height = 640;
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                Check(compact.FindControl<TextBlock>("RuleSummary")!.Bounds.Height > 0 &&
                    compact.FindControl<TextBlock>("RuleCount")!.IsEffectivelyVisible && rules.SelectedRow is not null,
                    language + ": growing the window restores the summary and count without losing selection.");
            }
            finally { narrow.Close(); }
        }
        finally { window.Close(); }
    }

    /// <summary>No rules and a filter that matches nothing each get their own explanation.</summary>
    private static void EmptyAndFilterStates(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        settings.Language = "en-US";
        Dispatcher.UIThread.RunJobs();
        try { EmptyAndFilterStatesCore(output); }
        finally { settings.Language = languageBefore; Dispatcher.UIThread.RunJobs(); }
    }

    private static void EmptyAndFilterStatesCore(string output)
    {
        var vm = Model(out var stub);
        stub.Rules.Clear();
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var view = new FirewallWorkspace(vm);
        var window = new Window { Width = 1120, Height = 780, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            view.FindControl<Button>("PageButton1")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(Rows(view.FindControl<DataGrid>("RuleTable")!) == 0
                && view.FindControl<Border>("EmptyRulesPanel")!.IsVisible,
                "A host without rules explains the empty table instead of showing a blank surface.");
            Capture(window, Path.Combine(output, "en-US-empty.png"), 1120, 780);

            var filtered = Model(out _);
            var filteredView = new FirewallWorkspace(filtered);
            var filteredWindow = new Window { Width = 1120, Height = 780, Content = filteredView };
            try
            {
                filteredWindow.Show();
                Dispatcher.UIThread.RunJobs();
                filteredView.FindControl<Button>("PageButton1")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                filtered.RuleFilter = "no-such-rule";
                Dispatcher.UIThread.RunJobs();
                filteredWindow.UpdateLayout();
                Check(filteredView.FindControl<Border>("EmptyFilterPanel")!.IsVisible
                    && filteredView.FindControl<Border>("EmptyRulesPanel")!.IsVisible == false,
                    "A filter with no match is distinguishable from a host without rules.");
                var editRule = filteredView.FindControl<Button>("EditRuleButton")!;
                Check(!editRule.IsEffectivelyVisible, "No selection prompt or edit actions appear for an empty result.");
                Capture(filteredWindow, Path.Combine(output, "en-US-filter-empty.png"), 1120, 780);
                var filter = filteredView.FindControl<TextBox>("RuleFilterBox")!;
                var clear = filteredView.FindControl<Button>("ClearRuleFilter")!;
                void Press(Key key, PhysicalKey code, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    filteredWindow.KeyPress(key, modifiers, code, null);
                    filteredWindow.KeyRelease(key, modifiers, code, null);
                    Dispatcher.UIThread.RunJobs();
                    filteredWindow.UpdateLayout();
                }
                foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Meta })
                {
                    Check(clear.Focus(), "The single clear action is keyboard reachable.");
                    Press(Key.F, PhysicalKey.F, modifier);
                    Check(filter.IsFocused && filter.SelectedText == "no-such-rule",
                        $"{modifier}+F selects the existing rule filter.");
                }
                Press(Key.Escape, PhysicalKey.Escape);
                Check(filter.IsFocused && !clear.IsVisible && editRule.IsEffectivelyVisible && filtered.Rules.Count > 0 && !filtered.ShowFilterEmpty,
                    "Escape restores the rule list and leaves focus in the filter.");
                filter.Text = "1";
                Dispatcher.UIThread.RunJobs();
                filteredWindow.UpdateLayout();
                Press(Key.Down, PhysicalKey.ArrowDown);
                var table = filteredView.FindControl<DataGrid>("RuleTable")!;
                Check(table.IsKeyboardFocusWithin && table.SelectedIndex >= 0, "Down enters the matching rules.");
                var selected = filtered.SelectedRow;
                Press(Key.Escape, PhysicalKey.Escape);
                Check(filter.IsFocused && !filtered.HasFilter && selected != null && filtered.SelectedRow == selected,
                    "Escape from the table clears the filter and keeps the selected rule.");
                filter.Text = "   ";
                Dispatcher.UIThread.RunJobs();
                filteredWindow.UpdateLayout();
                Check(clear.IsEffectivelyVisible && clear.Focus(), "Whitespace can be cleared from the toolbar.");
                Press(Key.Enter, PhysicalKey.Enter);
                Check(filter.IsFocused && filtered.RuleFilter == "" && !clear.IsVisible,
                    "Activating Clear returns focus to the empty filter.");
            }
            finally { filteredWindow.Close(); }
        }
        finally { window.Close(); }
    }

    /// <summary>The rule dialog validates in place, so a bad draft never has to be submitted to learn why.</summary>
    private static void EditorState(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        settings.Language = "zh-CN";
        Dispatcher.UIThread.RunJobs();
        try
        {
            var vm = Model(out _);
            vm.SelectedRule = vm.Rules[0].Rule;
            vm.Port = "99999";
            var editor = new FirewallRuleEditorView { DataContext = vm };
            var window = new Window { Width = 520, Height = 620, Content = editor };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var submit = editor.FindControl<Button>("SubmitButton")!;
                Check(!submit.IsEffectivelyEnabled && vm.PortProblem is not null,
                    "The rule dialog blocks submit while a field is wrong and explains the field.");
                Capture(window, Path.Combine(output, "editor-invalid.png"), 520, 620);
                var port = editor.FindControl<TextBox>("PortBox")!;
                var source = editor.FindControl<TextBox>("SourceBox")!;
                var destination = editor.FindControl<TextBox>("DestinationBox")!;
                var originalSource = vm.Source;
                var originalDestination = vm.Destination;
                vm.Source = vm.Destination = "invalid address";
                var portNames = new HashSet<string?>();
                foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
                {
                    settings.Language = language;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    foreach (var field in new[] { "Action", "Direction", "Protocol", "Port", "Source", "Destination" })
                    {
                        var input = editor.FindControl<Control>(field + "Box")!;
                        var label = input.GetVisualParent()!.GetVisualChildren().OfType<TextBlock>()
                            .Single(block => block.Classes.Contains("field-label"));
                        Check(!string.IsNullOrWhiteSpace(label.Text) && AutomationProperties.GetName(input) == label.Text,
                            $"{language} exposes the visible {field} label to assistive technology.");
                    }
                    portNames.Add(AutomationProperties.GetName(port));
                    Check(vm.SourceProblem is not null && AutomationProperties.GetHelpText(source) == vm.SourceProblem &&
                          vm.DestinationProblem is not null && AutomationProperties.GetHelpText(destination) == vm.DestinationProblem,
                        $"{language} exposes each address error on its own input.");
                    Check(vm.PortProblem is not null && AutomationProperties.GetHelpText(port) == vm.PortProblem,
                        $"{language} exposes the port validation message on the input.");
                }
                window.Width = 320;
                window.Height = 260;
                var find = editor.FindControl<Button>("FindErrorButton")!;
                var scroller = editor.FindControl<ScrollViewer>("FieldsScroller")!;
                foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
                {
                    settings.Language = language;
                    vm.Source = vm.Destination = "invalid address";
                    vm.Port = "99999";
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    scroller.ScrollToEnd();
                    foreach (var field in new[] { port, source, destination })
                    {
                        Check(find.IsEffectivelyVisible && !submit.IsVisible && find.Focus(),
                            $"{language}: error navigation replaces unavailable submission.");
                        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        var group = (Control)field.Parent!;
                        var top = group.TranslatePoint(default, scroller)!.Value.Y;
                        Check(field.IsFocused && field.SelectedText == field.Text && top >= -1 &&
                            top + group.Bounds.Height <= scroller.Bounds.Height + 1,
                            $"{language}: {field.Name} and its message scroll into view with the value selected.");
                        if (field == port) Capture(window, Path.Combine(output, language + "-editor-error.png"), 320, 260);
                        field.Text = field == port ? "8080" : field == source ? originalSource : originalDestination;
                        Dispatcher.UIThread.RunJobs();
                    }
                    Check(!find.IsVisible && submit.IsEffectivelyVisible && submit.IsEffectivelyEnabled,
                        $"{language}: resolving the final error restores submission.");
                }
                Check(portNames.Count == 3, "Changing language updates the accessible port name in place.");
                Check(new[] { port, source, destination }.All(box => string.IsNullOrEmpty(AutomationProperties.GetHelpText(box))),
                    "Correcting the fields clears all accessible errors.");
                Check(vm.Port == "8080" && vm.Source == originalSource && vm.Destination == originalDestination,
                    "Editing the fields updates the draft without closing the dialog.");
            }
            finally { window.Close(); }
        }
        finally
        {
            settings.Language = languageBefore;
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>A host that cannot be managed, and a session that may only read, each say so in place.</summary>
    private static void AccessStates(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        settings.Language = "zh-CN";
        Dispatcher.UIThread.RunJobs();
        try
        {
            var unavailable = Model(out var brokenHost);
            brokenHost.Status = new FirewallStatusDto(false, false, "ufw", null, null, null, "firewall.ufw_not_installed");
            unavailable.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            var view = new FirewallWorkspace(unavailable);
            var window = new Window { Width = 1120, Height = 780, Content = view };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Check(unavailable.ShowUnavailable && unavailable.StatePillBad && !unavailable.ShowEnableAction
                    && !unavailable.ShowDisableAction,
                    "An unavailable host states its state and hides actions the host would refuse.");
                Check(unavailable.UnavailableReason.Resolve().Length > 0
                    && !unavailable.UnavailableReason.Resolve().Contains("firewall.", StringComparison.Ordinal),
                    "The unavailable reason is a sentence, not a host problem code.");
                Capture(window, Path.Combine(output, "unavailable.png"), 1120, 780);
            }
            finally { window.Close(); }

            var client = DispatchProxy.Create<IServerFirewall, FirewallHostStub>();
            var readOnly = FirewallSubmissionChecks.CreateViewModel(client, new FirewallReadOnlyPermissions());
            readOnly.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            var readOnlyView = new FirewallWorkspace(readOnly);
            var readOnlyWindow = new Window { Width = 1120, Height = 780, Content = readOnlyView };
            try
            {
                readOnlyWindow.Show();
                Dispatcher.UIThread.RunJobs();
                readOnlyWindow.UpdateLayout();
                Check(readOnly.ShowReadOnly && !readOnly.EnableCommand.CanExecute(null)
                    && !readOnly.SaveDefaultsCommand.CanExecute(null),
                    "A read-only grant explains itself and leaves every host change disabled.");
                Check(readOnly.Rules.Count == 3, "A read-only grant still reads the host rules.");
                Capture(readOnlyWindow, Path.Combine(output, "read-only.png"), 1120, 780);
            }
            finally { readOnlyWindow.Close(); }
        }
        finally
        {
            settings.Language = languageBefore;
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Semantic brushes only, so the same page must stay legible in the dark appearance.</summary>
    private static void DarkRender(ShellSettings settings, string output)
    {
        var languageBefore = settings.Language;
        var appearanceBefore = settings.Appearance;
        settings.Language = "zh-CN";
        settings.Appearance = settings.Appearance with { Mode = ThemeKind.Dark };
        Dispatcher.UIThread.RunJobs();
        try
        {
            var view = new FirewallWorkspace(Model(out _));
            var window = new Window { Width = 1120, Height = 780, Content = view };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Capture(window, Path.Combine(output, "zh-CN-dark-overview.png"), 1120, 780);
                view.FindControl<Button>("PageButton1")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Capture(window, Path.Combine(output, "zh-CN-dark-rules.png"), 1120, 780);
                CheckNoUnresolvedText(view, "zh-CN dark");
            }
            finally { window.Close(); }
        }
        finally
        {
            settings.Language = languageBefore;
            settings.Appearance = appearanceBefore;
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static FirewallViewModel Model(out FirewallHostStub stub)
    {
        var client = DispatchProxy.Create<IServerFirewall, FirewallHostStub>();
        stub = (FirewallHostStub)(object)client;
        var vm = FirewallSubmissionChecks.CreateViewModel(client, new FirewallTestPermissions());
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        return vm;
    }

    /// <summary>Every visible string must resolve; a resource key leaking into the page is a failure.</summary>
    private static void CheckNoUnresolvedText(Control view, string language)
    {
        var leaked = view.GetVisualDescendants().OfType<TextBlock>()
            .Select(block => block.Text)
            .Where(text => text is not null
                && (text.Contains("firewall.", StringComparison.Ordinal) || text.Contains("[missing", StringComparison.Ordinal)))
            .ToList();
        Check(leaked.Count == 0, language + ": every visible label resolves" + (leaked.Count > 0 ? " (" + leaked[0] + ")" : ""));
    }

    private static int Rows(DataGrid table) => table.ItemsSource?.Cast<object>().Count() ?? 0;

    private static void Capture(Window window, string path, int width, int height)
    {
        window.UpdateLayout();
        using var frame = new RenderTargetBitmap(new PixelSize(width, height));
        frame.Render(window);
        frame.Save(path, new PngBitmapEncoderOptions());
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}

/// <summary>A session with the read grant only. Every host change must stay unavailable.</summary>
internal sealed class FirewallReadOnlyPermissions : IAppPermissionScope
{
    public AppPermissionStatus GetStatus(string permissionId) => AppPermissionStatus.Granted;
    public bool IsGranted(string permissionId) => permissionId == AppPermissions.ServerFirewallRead;
    public Task<AppPermissionStatus> RequestAsync(string permissionId, CancellationToken cancellationToken = default)
        => Task.FromResult(AppPermissionStatus.Granted);
    public Task OpenSettingsAsync() => Task.CompletedTask;
}
