using Avalonia;
using Avalonia.Controls;
using Avalonia.Collections;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RelaxKonOS.Core.Input;
using RelaxKonOS.Protocol.ProcessGuardian;
using Avalonia.Platform.Storage;

namespace RelaxKonOS.App.ProcessGuardian;

public sealed class ProcessGuardianViews(Func<string, string> localize)
{
    private static Button ClearFilterButton() => new()
    {
        Name = "ClearFilter", IsVisible = false, Classes = { "icon" },
        VerticalAlignment = VerticalAlignment.Center,
        Content = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 1,1 L 11,11 M 11,1 L 1,11"),
            Width = 12, Height = 12, StrokeThickness = 1.5,
            [!Avalonia.Controls.Shapes.Shape.StrokeProperty] = new DynamicResourceExtension("TextPrimaryBrush")
        }
    };

    public Control CreateWorkspace(ProcessGuardianViewModel vm)
    {
        var root = new DockPanel { Classes = { "builtin-app" }, Margin = new Avalonia.Thickness(18), LastChildFill = true, DataContext = vm };
        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Avalonia.Thickness(0, 0, 0, 10) };
        var create = new Button { Command = vm.OpenCreateWorkloadCommand, Classes = { "primary" } };
        toolbar.Children.Add(create);
        var refresh = new Button { Command = vm.RefreshCommand, MinWidth = 38 };
        var restore = new Button
        {
            Name = "RestoreGuardianBackup", Command = vm.RestoreCommand, MinWidth = 38,
            Content = new PathIcon { Width = 16, Height = 16,
                Data = Geometry.Parse("M11 2h2v10l4-4 1.5 1.5L12 16 5.5 9.5 7 8l4 4z M3 15h2v5h14v-5h2v7H3z") }
        };
        var tools = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { restore, refresh } };
        Grid.SetColumn(tools, 2); toolbar.Children.Add(tools);
        var format = new FilePickerFileType("RelaxKonOS Guardian") { Patterns = ["*.rkguardian"] };
        vm.SaveBackupAsync = async backup =>
        {
            var top = TopLevel.GetTopLevel(root) ?? throw new InvalidOperationException();
            using var file = await top.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = localize("guardian.backup"), SuggestedFileName = "workload.rkguardian",
                DefaultExtension = "rkguardian", FileTypeChoices = [format], ShowOverwritePrompt = true
            });
            if (file == null || !root.IsLoaded || !vm.HasManagementAccess) return false;
            await using var output = await file.OpenWriteAsync();
            if (!root.IsLoaded || !vm.HasManagementAccess) return false;
            if (output.CanSeek) output.SetLength(0);
            await output.WriteAsync(backup.Data);
            return true;
        };
        vm.OpenBackupAsync = async () =>
        {
            var top = TopLevel.GetTopLevel(root) ?? throw new InvalidOperationException();
            using var file = (await top.StorageProvider.OpenFilePickerAsync(new()
                { Title = localize("guardian.restore"), FileTypeFilter = [format] })).SingleOrDefault();
            if (file == null || !root.IsLoaded || !vm.HasManagementAccess) return null;
            if (!file.Name.EndsWith(".rkguardian", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            await using var input = await file.OpenReadAsync();
            var data = new byte[GuardianBackup.MaximumBytes + 1];
            var length = await input.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream: false);
            if (length > GuardianBackup.MaximumBytes) throw new InvalidDataException();
            return new GuardianBackup(data[..length]);
        };
        var rows = new DataGridCollectionView(vm.Workloads);
        var table = CreateWorkloadTable(vm, rows);
        var filter = new TextBox { Name = "WorkloadFilter", MinWidth = 0 };
        var clear = ClearFilterButton();
        var search = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(clear, 1);
        search.Children.Add(filter);
        search.Children.Add(clear);
        toolbar.RowDefinitions = new RowDefinitions("Auto,Auto");
        toolbar.ColumnSpacing = 8;
        toolbar.Children.Add(search);
        void ArrangeSearch(double width)
        {
            var narrow = width < 540;
            Grid.SetColumn(search, narrow ? 0 : 1);
            Grid.SetColumnSpan(search, narrow ? 3 : 1);
            Grid.SetRow(search, narrow ? 1 : 0);
            toolbar.RowSpacing = narrow ? 8 : 0;
        }
        ArrangeSearch(0);
        root.SizeChanged += (_, e) => ArrangeSearch(e.NewSize.Width);
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        var empty = new TextBlock { Name = "NoWorkloadMatches", TextWrapping = TextWrapping.Wrap, IsVisible = false };
        void UpdateEmpty()
        {
            empty.IsVisible = rows.Filter != null && vm.Workloads.Count > 0 && rows.Count == 0;
            if (empty.IsVisible && table.IsKeyboardFocusWithin) filter.Focus(NavigationMethod.Directional);
            table.IsVisible = !empty.IsVisible;
        }
        // A newly read workload that fails the filter raises no filtered collection event.
        vm.Workloads.CollectionChanged += (_, _) =>
        {
            if (!vm.IsLoading) UpdateEmpty();
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.IsLoading) && !vm.IsLoading) UpdateEmpty();
        };
        filter.TextChanged += (_, _) =>
        {
            var terms = SearchText.FoldWidth(filter.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            clear.IsVisible = !string.IsNullOrEmpty(filter.Text);
            rows.Filter = terms.Length == 0 ? null : item =>
            {
                var row = (GuardianWorkloadDto)item;
                var fields = new[] { row.Name, row.Id, row.ProcessId?.ToString(), row.RunAs, row.ExecutablePath, row.WorkingDirectory };
                for (var i = 0; i < fields.Length; i++)
                    if (fields[i] is { } value) fields[i] = SearchText.FoldWidth(value);
                return terms.All(term => fields.Any(field => field?.Contains(term, StringComparison.OrdinalIgnoreCase) == true));
            };
            UpdateEmpty();
        };
        void Clear()
        {
            filter.Clear();
            filter.Focus(NavigationMethod.Directional);
        }
        clear.Click += (_, _) => Clear();
        root.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                filter.Focus(NavigationMethod.Directional);
                filter.SelectAll();
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && !string.IsNullOrEmpty(filter.Text))
                Clear();
            else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && filter.IsFocused && empty.IsVisible)
                filter.SelectAll();
            else if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && filter.IsFocused && rows.Count > 0)
            {
                table.SelectedIndex = 0;
                table.ScrollIntoView(table.SelectedItem, table.Columns[0]);
                table.Focus(NavigationMethod.Directional);
            }
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        void Translate()
        {
            filter.PlaceholderText = localize("guardian.table.search");
            AutomationProperties.SetName(filter, filter.PlaceholderText);
            ToolTip.SetTip(clear, localize("guardian.logs.clear"));
            AutomationProperties.SetName(clear, localize("guardian.logs.clear"));
            empty.Text = localize("guardian.table.no_match");
            create.Content = localize("guardian.create.open");
            AutomationProperties.SetName(restore, localize("guardian.restore"));
            ToolTip.SetTip(restore, localize("guardian.restore"));
            refresh.Content = localize("common.refresh");
            ToolTip.SetTip(create, localize("guardian.info"));
            AutomationProperties.SetHelpText(create, localize("guardian.info"));
        }
        Translate();
        vm.PropertyChanged += (_, e) => { if (string.IsNullOrEmpty(e.PropertyName)) Translate(); };

        var status = new TextBlock { Margin = new Avalonia.Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush") };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(vm.StatusText)));
        DockPanel.SetDock(status, Dock.Top); root.Children.Add(status);
        var manage = new Button { Command = vm.ManageInstallationCommand, Margin = new Avalonia.Thickness(0, 0, 0, 10) };
        manage.Bind(ContentControl.ContentProperty, new Avalonia.Data.Binding(nameof(vm.ManagementAction)));
        manage.Bind(Control.IsVisibleProperty, new Avalonia.Data.Binding(nameof(vm.AgentNeedsInstallation)));
        DockPanel.SetDock(manage, Dock.Top); root.Children.Add(manage);
        root.Children.Add(new Grid { Children = { table, empty } });
        return root;
    }

    private DataGrid CreateWorkloadTable(ProcessGuardianViewModel vm, DataGridCollectionView rows)
    {
        var table = new DataGrid
        {
            Classes = { "resource-table" },
            CanUserResizeColumns = true,
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserReorderColumns = false,
            SelectionMode = DataGridSelectionMode.Single,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            DataContext = vm
        };
        // Avalonia DataGrid owns its item source property; binding the base ItemsControl
        // property leaves the grid visually empty even though Workloads is populated.
        table.ItemsSource = rows;
        vm.WorkloadRefreshed += row =>
        {
            if (!rows.Contains(row)) return;
            table.SelectedItem = row;
            table.ScrollIntoView(row, table.Columns[0]);
        };
        var headers = new List<(DataGridColumn Column, string Key)>();
        void Add(DataGridColumn column, string key)
        {
            headers.Add((column, key));
            table.Columns.Add(column);
        }
        void TextColumn(string key, string property, int width) => Add(new DataGridTextColumn
        {
            Binding = new Avalonia.Data.Binding(property),
            Width = new DataGridLength(width)
        }, key);

        TextColumn("guardian.table.name", nameof(GuardianWorkloadDto.Name), 140);
        Add(new DataGridTemplateColumn
        {
            Width = DataGridLength.Auto,
            CellTemplate = new FuncDataTemplate<GuardianWorkloadDto>((_, _) => CreateActions(vm))
        }, "guardian.table.actions");
        void TranslateState(TextBlock text)
        {
            if (text.DataContext is not GuardianWorkloadDto row) return;
            text.Text = row.ActualState switch
            {
                "Starting" or "Running" or "Stopping" or "Stopped" or "Failed" or "Degraded" or "Backoff" or "CrashLoop"
                    => localize("guardian.state." + row.ActualState),
                _ => row.ActualState
            };
        }
        Add(new DataGridTemplateColumn
        {
            Width = new DataGridLength(120),
            SortMemberPath = nameof(GuardianWorkloadDto.ActualState),
            CellTemplate = new FuncDataTemplate<GuardianWorkloadDto>((_, _) =>
            {
                var text = new TextBlock { Name = "WorkloadState", VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                text.DataContextChanged += (_, _) => TranslateState(text);
                return text;
            })
        }, "guardian.table.state");
        TextColumn("guardian.table.pid", nameof(GuardianWorkloadDto.ProcessId), 80);
        TextColumn("guardian.table.restarts", nameof(GuardianWorkloadDto.RestartCount), 80);
        TextColumn("guardian.table.command", nameof(GuardianWorkloadDto.ExecutablePath), 220);
        TextColumn("guardian.table.working_directory", nameof(GuardianWorkloadDto.WorkingDirectory), 180);
        TextColumn("guardian.table.run_as", nameof(GuardianWorkloadDto.RunAs), 140);
        void Translate()
        {
            foreach (var (column, key) in headers) column.Header = localize(key);
            foreach (var state in table.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "WorkloadState"))
                TranslateState(state);
            foreach (var button in table.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "WorkloadActions"))
                LabelActions(button);
        }
        Translate();
        vm.PropertyChanged += (_, e) => { if (string.IsNullOrEmpty(e.PropertyName)) Translate(); };
        table.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.F10 || e.KeyModifiers != KeyModifiers.Shift) return;
            var buttons = table.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "WorkloadActions");
            var button = buttons.FirstOrDefault(b => b.IsFocused) ??
                buttons.FirstOrDefault(b => ReferenceEquals(b.DataContext, table.SelectedItem));
            if (button is null) return;
            button.BringIntoView();
            button.Focus(NavigationMethod.Directional);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        return table;
    }

    private void LabelActions(Button button)
    {
        var label = localize("guardian.table.actions");
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, button.DataContext is GuardianWorkloadDto row ? $"{label} · {row.Name}" : label);
    }

    private Button CreateActions(ProcessGuardianViewModel vm)
    {
        var button = new Button { Name = "WorkloadActions", Content = "…", MinWidth = 38 };
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        button.ContextMenu = menu;
        button.DataContextChanged += (_, _) =>
        {
            if (menu.IsOpen) menu.Close();
            LabelActions(button);
        };
        button.DetachedFromVisualTree += (_, _) => { if (menu.IsOpen) menu.Close(); };
        void Populate()
        {
            if (button.DataContext is not GuardianWorkloadDto row) return;
            MenuItem Action(string key, System.Windows.Input.ICommand command) =>
                new() { Header = localize(key), Command = command, CommandParameter = row };
            menu.ItemsSource = new object[]
            {
                Action("guardian.logs.show", vm.OpenLogsCommand),
                Action("guardian.action.edit", vm.EditWorkloadCommand),
                Action("guardian.backup", vm.BackupCommand),
                new Separator(),
                Action("guardian.action.start", vm.StartWorkloadCommand),
                Action("guardian.action.stop", vm.StopWorkloadCommand),
                Action("guardian.action.restart", vm.RestartWorkloadCommand),
                new Separator(),
                Action("guardian.action.delete", vm.DeleteWorkloadCommand)
            };
        }
        menu.Opening += (_, _) => Populate();
        button.Click += (_, _) =>
        {
            Populate();
            menu.Open(button);
            menu.Items.OfType<MenuItem>().FirstOrDefault()?.Focus(NavigationMethod.Tab);
        };
        return button;
    }

    public Control CreateEditor(ProcessGuardianViewModel vm, Action cancelEditor,
        Func<Task> selectExecutable, Func<Task> selectWorkingDirectory)
    {
        var panel = new StackPanel { Spacing = 16, Margin = new Avalonia.Thickness(20, 16), DataContext = vm };
        panel.Bind(InputElement.IsEnabledProperty, new Avalonia.Data.Binding("!" + nameof(vm.IsLoading)));
        panel.Children.Add(new TextBlock { Text = localize("guardian.editor.intro"), TextWrapping = TextWrapping.Wrap, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush") });
        panel.Children.Add(EditorField("guardian.create.name", "guardian.create.name.help", "guardian.create.name.example", nameof(vm.DefinitionName)));
        panel.Children.Add(EditorField("guardian.create.executable", "guardian.create.executable.help", "guardian.create.executable.example", nameof(vm.ExecutablePath), browse: selectExecutable));
        panel.Children.Add(EditorField("guardian.create.working_directory", "guardian.create.working_directory.help", "guardian.create.working_directory.example", nameof(vm.WorkingDirectory), browse: selectWorkingDirectory));
        panel.Children.Add(EditorField("guardian.create.arguments", "guardian.create.arguments.help", "guardian.create.arguments.example", nameof(vm.ArgumentsText), true));
        panel.Children.Add(EditorField("guardian.create.run_as", "guardian.create.run_as.help", "guardian.create.run_as.example", nameof(vm.RunAs)));
        var startup = new StackPanel { Spacing = 4 };
        var enabledOnBoot = new CheckBox { Content = localize("guardian.create.enabled_on_boot") };
        enabledOnBoot.Bind(ToggleButton.IsCheckedProperty, new Avalonia.Data.Binding(nameof(vm.EnabledOnBoot)) { Mode = Avalonia.Data.BindingMode.TwoWay });
        startup.Children.Add(enabledOnBoot);
        AutomationProperties.SetHelpText(enabledOnBoot, localize("guardian.create.enabled_on_boot.help"));
        panel.Children.Add(startup);

        // Keep the editor actions outside the scrollable form.  This makes Cancel and
        // Save consistently available at the lower-right corner for long workloads.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Avalonia.Thickness(20, 10, 20, 20) };
        var cancel = new Button { Content = localize("common.cancel") };
        cancel.Click += (_, _) => cancelEditor();
        actions.Children.Add(cancel);
        actions.Children.Add(new Button { Content = localize("guardian.create.submit"), Command = vm.CreateWorkloadCommand, Classes = { "primary" } });

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
        var feedback = new TextBlock
        {
            Name = "EditorFeedback", IsVisible = false, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(20, 6, 20, 0),
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("DangerBrush")
        };
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        var feedbackArea = new ScrollViewer
        {
            Content = feedback, MaxHeight = 84, IsVisible = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        TextBox? invalid = null;
        void ShowFeedback(string? property, string? message)
        {
            feedback.Text = message;
            feedbackArea.IsVisible = feedback.IsVisible = !string.IsNullOrEmpty(message);
            feedbackArea.Offset = default;
            invalid = property == null ? null : panel.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(input => input.Name == property);
            if (invalid == null) return;
            root.UpdateLayout();
            invalid.Focus(NavigationMethod.Directional);
            invalid.BringIntoView();
        }
        panel.AddHandler(TextBox.TextChangedEvent, (_, e) =>
        {
            if (invalid != null && e.Source == invalid && !string.IsNullOrWhiteSpace(invalid.Text))
                ShowFeedback(null, null);
        });
        root.AttachedToVisualTree += (_, _) => vm.EditorFeedback += ShowFeedback;
        root.DetachedFromVisualTree += (_, _) => vm.EditorFeedback -= ShowFeedback;
        Grid.SetRow(feedbackArea, 1);
        root.Children.Add(feedbackArea);
        // A horizontally-scrollable ScrollViewer measures its child with unlimited width.
        // That made the StackPanel (and its TextBoxes) grow to the longest help text instead
        // of the dialog width. Keep scrolling vertical-only so the form receives the available
        // width and the wrapped descriptions can lay out within it.
        root.Children.Add(new ScrollViewer
        {
            Content = panel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        Grid.SetRow(actions, 2);
        root.Children.Add(actions);
        return root;
    }

    public Control CreateLogs(GuardianLogWindowViewModel vm, Action? openTimeline = null)
    {
        var root = new DockPanel { Classes = { "builtin-app" }, Margin = new Avalonia.Thickness(16), DataContext = vm };
        var status = new TextBlock { Margin = new Avalonia.Thickness(0, 0, 0, 8), [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush") };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(vm.StatusText)));
        DockPanel.SetDock(status, Dock.Top); root.Children.Add(status);
        status.TextWrapping = TextWrapping.Wrap;
        var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Margin = new Thickness(0, 0, 0, 8) };
        var pause = new Button { Name = "PauseLogs" };
        pause.Click += (_, _) =>
        {
            if (vm.CanTogglePause) vm.TogglePause();
            else if (vm.CanReconnect) _ = vm.StartAsync();
        };
        toolbar.Children.Add(pause);
        var timeline = new Button { IsVisible = openTimeline != null };
        timeline.Click += (_, _) => openTimeline?.Invoke();
        toolbar.Children.Add(timeline);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);

        var filter = new TextBox { Name = "LogFilter", MinWidth = 0 };
        var clear = ClearFilterButton();
        var search = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4, Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetColumn(clear, 1);
        search.Children.Add(filter);
        search.Children.Add(clear);
        DockPanel.SetDock(search, Dock.Top);
        root.Children.Add(search);

        var empty = new TextBlock { Name = "NoLogMatches", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(empty, AutomationLiveSetting.Polite);
        empty.Bind(Control.IsVisibleProperty, new Avalonia.Data.Binding(nameof(vm.NoMatches)));
        var logs = new ListBox
        {
            ItemsSource = vm.Lines,
            ItemTemplate = new FuncDataTemplate<string>((line, _) => new SelectableTextBlock
            {
                Text = line, TextWrapping = TextWrapping.Wrap
            })
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(logs, ScrollBarVisibility.Disabled);
        root.Children.Add(new Grid { Children = { logs, empty } });
        void Translate()
        {
            pause.IsEnabled = vm.CanTogglePause || vm.CanReconnect;
            pause.Classes.Set("primary", vm.CanReconnect && !vm.CanTogglePause);
            pause.Content = localize(vm.Paused ? "guardian.logs.resume" :
                vm.CanReconnect ? "guardian.logs.reconnect" : "guardian.logs.pause");
            timeline.Content = localize("process_guardian.logs_timeline");
            filter.PlaceholderText = localize("guardian.logs.filter");
            AutomationProperties.SetName(filter, filter.PlaceholderText);
            AutomationProperties.SetName(clear, localize("guardian.logs.clear"));
            ToolTip.SetTip(clear, localize("guardian.logs.clear"));
            empty.Text = localize("guardian.logs.no_match");
        }
        Translate();
        vm.PropertyChanged += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(vm.Paused) or nameof(vm.CanReconnect) or nameof(vm.CanTogglePause)) Translate();
        };
        filter.TextChanged += (_, _) =>
        {
            clear.IsVisible = !string.IsNullOrEmpty(filter.Text);
            vm.Filter(filter.Text);
            if (vm.Lines.Count > 0) logs.ScrollIntoView(0);
        };
        void Clear()
        {
            filter.Clear();
            filter.Focus(NavigationMethod.Directional);
        }
        clear.Click += (_, _) => Clear();
        root.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                filter.Focus(NavigationMethod.Directional);
                filter.SelectAll();
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && !string.IsNullOrEmpty(filter.Text))
                Clear();
            else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && filter.IsFocused && vm.NoMatches)
                filter.SelectAll();
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        return root;
    }

    private Control EditorField(string labelKey, string helpKey, string exampleKey, string property, bool acceptsReturn = false, Func<Task>? browse = null)
    {
        var field = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
        field.Children.Add(new TextBlock { Text = localize(labelKey), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (property != nameof(ProcessGuardianViewModel.DefinitionName)) field.Children.Add(EditorHelp(helpKey));
        var input = new TextBox
        {
            Name = property,
            PlaceholderText = localize(exampleKey),
            AcceptsReturn = acceptsReturn,
            MinHeight = acceptsReturn ? 88 : 0,
            TextWrapping = acceptsReturn ? TextWrapping.Wrap : TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            [!TextBox.TextProperty] = new Avalonia.Data.Binding(property) { Mode = Avalonia.Data.BindingMode.TwoWay }
        };
        AutomationProperties.SetName(input, localize(labelKey));
        AutomationProperties.SetHelpText(input, localize(helpKey));
        field.GotFocus += (_, _) =>
        {
            if (field.FindAncestorOfType<ScrollViewer>() is { } scroll && field.Bounds.Height <= scroll.Viewport.Height)
                field.BringIntoView();
        };
        if (browse is null)
        {
            field.Children.Add(input);
            return field;
        }

        var inputRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        inputRow.Children.Add(input);
        var browseButton = new Button { Content = localize("guardian.create.browse") };
        AutomationProperties.SetName(browseButton, $"{localize("guardian.create.browse")} · {localize(labelKey)}");
        browseButton.Click += async (_, _) => await browse();
        Grid.SetColumn(browseButton, 1);
        inputRow.Children.Add(browseButton);
        field.Children.Add(inputRow);
        return field;
    }

    private TextBlock EditorHelp(string key) => new()
    {
        Text = localize(key),
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush")
    };
}
