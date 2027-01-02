using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.App.TaskManager;
using RelaxKonOS.App.TaskManager.ViewModels;
using RelaxKonOS.App.TaskManager.Views;
using RelaxKonOS.Protocol.SystemMonitor;

internal static class TaskManagerSortingChecks
{
    public static void Run(Window host, RelaxKonOS.AppSDK.ISystemLanguage language, string theme)
    {
        var vm = new TaskManagerViewModel(null!, null!, TaskManagerProbe.CreateFor<IExternalServerConnection>((name, _) =>
            name is "get_IsCurrent" or "get_IsController" ? true : new CancellationTokenSource()), language)
        { IsAutoRefresh = false, ActiveTab = TaskManagerTab.Processes };
        var processes = new List<ProcessInfoDto>
        {
            new(20, "beta", 2, 100, "alice", null, 8, null),
            new(10, "alpha", 9, 300, "zoe", null, 2, null),
            new(30, "gamma", 5, 200, "bob", null, 5, null),
        };
        typeof(TaskManagerViewModel).GetField("_allProcesses", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, processes);
        vm.SortProcesses("Name");
        var view = new TaskManagerMainView { DataContext = vm };
        host.Width = 1300;
        host.Content = view;
        Pump();
        var collecting = TaskManagerLocalization.Resolve(language, "task_manager.status.collecting");
        Check(collecting != "task_manager.status.collecting"
            && view.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == collecting),
            "The Task Manager workspace renders the application-owned status label.");
        var grid = view.FindControl<DataGrid>("ProcessesGrid")!;
        foreach (var column in grid.Columns)
        {
            var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
                .Single(header => Equals(header.Content, column.Header));
            var point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), host)!.Value;
            for (var click = 0; click < 2; click++)
            {
                var previousDirection = vm.ProcessSortDescending;
                var previousColumn = vm.ProcessSortColumn;
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump();
                Check(vm.ProcessSortColumn == column.SortMemberPath, $"Header click must select {column.SortMemberPath}.");
                if (previousColumn == vm.ProcessSortColumn)
                    Check(vm.ProcessSortDescending != previousDirection, "Repeated header click must reverse direction.");
                Func<ProcessInfoDto, IComparable> key = column.SortMemberPath switch
                {
                    "Name" => p => p.Name,
                    "Id" => p => p.Id,
                    "CpuPercent" => p => p.CpuPercent,
                    "MemoryBytes" => p => p.MemoryBytes,
                    "UserName" => p => p.UserName!,
                    _ => p => p.ThreadCount,
                };
                var expected = vm.ProcessSortDescending ? processes.OrderByDescending(key) : processes.OrderBy(key);
                Check(vm.FilteredProcesses.Select(row => row.Process.Id).SequenceEqual(expected.Select(p => p.Id)),
                    $"{column.SortMemberPath} must actually reorder the rows.");
            }
        }
        var resizeColumn = grid.Columns[1];
        var resizeHeader = grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
            .Single(header => Equals(header.Content, resizeColumn.Header));
        var oldWidth = resizeHeader.Bounds.Width;
        var sortColumn = vm.ProcessSortColumn;
        var descending = vm.ProcessSortDescending;
        var divider = resizeHeader.TranslatePoint(new Point(oldWidth - 1, resizeHeader.Bounds.Height / 2), host)!.Value;
        host.MouseDown(divider, MouseButton.Left);
        host.MouseMove(new Point(divider.X + 40, divider.Y));
        host.MouseUp(new Point(divider.X + 40, divider.Y), MouseButton.Left);
        Pump();
        Check(resizeHeader.Bounds.Width > oldWidth + 20, "Dragging the divider must resize its column.");
        Check(vm.ProcessSortColumn == sortColumn && vm.ProcessSortDescending == descending,
            "Resizing must not change sorting.");
        host.Width = 480;
        Pump();
        var nameHeader = grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
            .Single(header => Equals(header.Content, grid.Columns[0].Header));
        var lastHeader = grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
            .Single(header => Equals(header.Content, grid.Columns.Last().Header));
        void RevealLastColumn()
        {
            grid.ScrollIntoView(vm.FilteredProcesses[0], grid.Columns.Last());
            Pump();
            var right = lastHeader.TranslatePoint(new Point(lastHeader.Bounds.Width, 0), grid)!.Value.X;
            Check(right <= grid.Bounds.Width + 1 && right > 0, $"Last process column remains reachable ({right}).");
        }
        RevealLastColumn();
        Check(Math.Abs(nameHeader.TranslatePoint(default, grid)!.Value.X) <= 1,
            "The process name stays visible while reviewing the last column.");
        var pidLeft = resizeHeader.TranslatePoint(default, grid)!.Value.X;
        Check(grid.FrozenColumnCount == 2 && Math.Abs(pidLeft - nameHeader.Bounds.Width) <= 1,
            "PID stays next to the process name when enough room remains for metrics.");
        var nameCell = grid.GetVisualDescendants().OfType<TextBlock>().First(item => item.Text == "alpha");
        Check(nameCell.TranslatePoint(default, grid)!.Value.X >= 0, "The actual process name stays inside the grid.");
        host.Width = 360;
        Pump();
        RevealLastColumn();
        Check(grid.FrozenColumnCount == 1 && Math.Abs(nameHeader.TranslatePoint(default, grid)!.Value.X) <= 1,
            "At 360 DIP only the name stays pinned so the last metric remains reachable.");
        var nameWidth = grid.Columns[0].Width;
        grid.Columns[0].Width = new DataGridLength(420);
        Pump();
        RevealLastColumn();
        Check(grid.FrozenColumnCount == 0, "An oversized name column cannot block horizontal scrolling.");
        grid.Columns[0].Width = nameWidth;
        Pump();
        Check(grid.FrozenColumnCount == 1, "Restoring the name width pins it again.");
        host.Width = 480;
        Pump();
        grid.ScrollIntoView(vm.FilteredProcesses[0], grid.Columns[0]);
        Pump();
        var filter = view.FindControl<TextBox>("FilterBox")!;
        var clear = view.FindControl<Button>("ClearProcessFilter")!;
        var empty = view.FindControl<TextBlock>("NoProcessMatches")!;
        var options = view.FindControl<WrapPanel>("ProcessOptions")!;
        filter.SetCurrentValue(TextBox.TextProperty, "missing");
        Pump();
        Check(Grid.GetRow(options) == 1 && filter.Bounds.Width > 200 && clear.IsEffectivelyVisible
            && empty.IsEffectivelyVisible && vm.FilteredProcesses.Count == 0, "Narrow process filter and empty state.");
        view.FocusProcessFilter();
        var commands = view.FindControl<Grid>("WorkspaceCommands")!;
        var navigation = view.FindControl<Border>("NavigationPanel")!;
        var end = view.FindControl<Button>("EndProcess")!;
        var refresh = view.FindControl<Button>("RefreshWorkspace")!;
        var heading = view.FindControl<Grid>("PageHeading")!;
        foreach (var width in new[] { 240, 360, 440, 680, 916, 480 })
        {
            host.Width = width;
            Pump();
            if (width is 240 or 440)
            {
                using var frame = host.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(System.AppContext.BaseDirectory, "layout-qa", $"tasks-{language.CurrentLanguage}-{theme}-{width}.png"),
                    Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Check(clear.Content is Avalonia.Controls.Shapes.Path { Data: not null, Stroke: not null } icon &&
                icon.Bounds.Width >= 10 && icon.Bounds.Height >= 10, "The filter clear button has a visible cross.");
            var inline = width >= 440 && width < 916;
            Check(heading.IsEffectivelyVisible == (width >= 916) &&
                (inline ? commands.Bounds.Left >= navigation.Bounds.Right && commands.Bounds.Top < navigation.Bounds.Bottom
                        : width >= 916 || commands.Bounds.Top >= navigation.Bounds.Bottom),
                $"Task navigation and commands reflow at {width}.");
            Check(end.IsEffectivelyVisible && refresh.IsEffectivelyVisible && refresh.Bounds.Right <= end.Bounds.Left &&
                end.Bounds.Right <= commands.Bounds.Width + 1 && commands.Bounds.Right <= view.Bounds.Width + 1 &&
                view.FindControl<StackPanel>("NavigationActions")!.Children.All(button =>
                    button.TranslatePoint(new Point(button.Bounds.Width, 0), navigation)!.Value.X <= navigation.Bounds.Width + 1),
                $"Task commands and tab labels fit at {width}.");
            Check(filter.IsFocused && vm.ProcessFilter == "missing", $"Resizing preserves process search at {width}.");
        }
        host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Pump();
        Check(filter.IsFocused && vm.SelectedProcess is null && vm.ProcessFilter == "missing",
            "Down with no matches keeps the filter active.");
        var clearPoint = clear.TranslatePoint(new Point(clear.Bounds.Width / 2, clear.Bounds.Height / 2), host)!.Value;
        host.MouseDown(clearPoint, MouseButton.Left);
        host.MouseUp(clearPoint, MouseButton.Left);
        Pump();
        Check(filter.IsFocused && !clear.IsVisible && !empty.IsVisible && vm.FilteredProcesses.Count == 3,
            "Clearing the process filter restores rows and input focus.");
        host.Width = 1300;
        Pump();
        Check(Grid.GetRow(options) == 0, "Process controls return to one row.");
        processes.Add(processes[0] with { Id = 404, ParentProcessId = 20 });
        processes.Add(processes[0] with { Id = 405, ParentProcessId = 20 });
        vm.SelectedProcess = vm.FilteredProcesses.Single(row => row.Process.Id == 20);
        vm.ProcessFilter = "４０４　ＡＬＩＣＥ";
        Pump();
        Check(vm.SelectedProcess is null && grid.SelectedItem is null && vm.ProcessFilter == "４０４　ＡＬＩＣＥ" &&
            vm.ProcessCountText == "1 / 5", "Full-width PID and user search drops the previous contextual selection.");
        var direct = vm.FilteredProcesses.Single(row => row.Process.Id == 404);
        Check(direct.HighlightMatch && !vm.FilteredProcesses.First().HighlightMatch &&
            grid.GetVisualDescendants().OfType<TextBlock>().Any(label => label.DataContext == direct &&
                label.Classes.Contains("process-match") && label.FontWeight == Avalonia.Media.FontWeight.SemiBold),
            "Only matching process names receive visual emphasis.");
        vm.SelectedProcess = direct;
        vm.ProcessFilter = "404";
        Pump();
        Check(vm.SelectedProcess == direct, "Refining the query retains a matching process instance.");
        var parent = vm.FilteredProcesses.First();
        Check(parent.Process.Id == 20 && parent.IsExpanded && parent.GroupProcessCount == 2
            && vm.FilteredProcesses.Last().Process.Id == 404, "PID search reveals only the matching child and its parent.");
        vm.ActiveTab = TaskManagerTab.Performance;
        Pump();
        Check(!end.IsEffectivelyVisible && refresh.IsEffectivelyVisible,
            "Performance keeps refresh but hides the process action.");
        view.FocusProcessFilter();
        Pump();
        Check(vm.ActiveTab == TaskManagerTab.Processes && filter.IsFocused && filter.SelectedText == "404",
            "Find from performance opens processes with the current query selected.");
        host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Pump();
        Check(grid.IsKeyboardFocusWithin && vm.SelectedProcess?.Process.Id == 404,
            "Down enters the matching child instead of its contextual parent.");
        void ToggleGroup()
        {
            var button = grid.GetVisualDescendants().OfType<Button>()
                .Single(b => b.IsEffectivelyVisible && b.Command == parent.ToggleExpandedCommand);
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
            host.MouseDown(center, MouseButton.Left);
            host.MouseUp(center, MouseButton.Left);
            Pump();
        }
        ToggleGroup();
        processes[0] = processes[0] with { CpuPercent = 17 };
        vm.SortProcesses("Name");
        Check(!parent.IsExpanded && vm.FilteredProcesses.Count == 1 && parent.Process.CpuPercent == 17,
            "Search collapse survives a fresh reading and sort.");
        vm.ProcessFilter = "405";
        Check(parent.IsExpanded && vm.FilteredProcesses.Last().Process.Id == 405, "Changing PID reveals the next result.");
        vm.ProcessFilter = "20";
        Check(!parent.HasChildren && !parent.ToggleExpandedCommand.CanExecute(null), "A parent-only match offers no empty expansion.");
        vm.ProcessFilter = "";
        Pump();
        Check(vm.ProcessCountText == "5", "Clearing search counts all processes, including collapsed children.");
        Check(!parent.IsExpanded && parent.GroupProcessCount == 3, "Clear restores the collapsed full group.");
        ToggleGroup();
        vm.ProcessFilter = "404";
        Pump();
        ToggleGroup();
        vm.ProcessFilter = "";
        Check(parent.IsExpanded && vm.FilteredProcesses.Count == 5, "Search collapse does not change the original expanded group.");
        host.Width = 480;
        vm.ProcessFilter = "  ALIce　40  beTa ";
        Pump();
        Check(vm.ProcessCountText == "2 / 5" && vm.HasMultipleProcessMatches &&
            vm.FilteredProcesses.Select(row => row.Process.Id).SequenceEqual(new[] { 20, 404, 405 }),
            "All terms match the same process across owner, PID and name. The contextual parent is not counted.");
        vm.ProcessFilter = "alice 40 gamma";
        Pump();
        Check(vm.HasNoMatches && vm.ProcessCountText == "0 / 5" && vm.FilteredProcesses.Count == 0,
            "Terms from different processes must not combine into a match.");
        vm.ProcessFilter = "  ALIce　40  beTa ";
        vm.SelectedProcess = null;
        view.FocusProcessFilter();
        Pump();
        var nextMatch = view.FindControl<Button>("NextMatch")!;
        var previousMatch = view.FindControl<Button>("PreviousMatch")!;
        Check(nextMatch.IsEffectivelyVisible && previousMatch.IsEffectivelyVisible && filter.Bounds.Width > 120,
            "A narrow multi-match filter provides both navigation commands.");
        host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        host.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        Pump();
        Check(grid.IsKeyboardFocusWithin && vm.SelectedProcess == vm.FilteredProcesses[2],
            "Up from search selects the last matching child.");
        view.FocusProcessFilter();
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump();
        Check(grid.IsKeyboardFocusWithin && vm.SelectedProcess == vm.FilteredProcesses[1],
            "Enter restarts at the first matching child, skipping the contextual parent.");
        vm.SelectedProcess = null;
        view.FocusProcessFilter();
        Pump();
        void Cycle(RawInputModifiers modifiers)
        {
            host.KeyPress(Key.F3, modifiers, PhysicalKey.F3, null);
            host.KeyRelease(Key.F3, modifiers, PhysicalKey.F3, null);
            Pump();
        }
        grid.Columns[0].Width = new DataGridLength(420);
        Pump();
        RevealLastColumn();
        Check(nameHeader.TranslatePoint(default, grid)!.Value.X < 0, "The oversized name can scroll out of view.");
        Cycle(RawInputModifiers.None);
        Check(Math.Abs(nameHeader.TranslatePoint(default, grid)!.Value.X) <= 1,
            "F3 reveals the matched name after scrolling through an oversized column.");
        grid.Columns[0].Width = nameWidth;
        Pump();
        Check(grid.IsKeyboardFocusWithin && vm.SelectedProcess == vm.FilteredProcesses[1],
            "F3 skips the unmatched parent.");
        Cycle(RawInputModifiers.Shift);
        Check(vm.SelectedProcess == vm.FilteredProcesses[2], "Shift+F3 wraps to the last matching child.");
        var nextPoint = nextMatch.TranslatePoint(new Point(nextMatch.Bounds.Width / 2, nextMatch.Bounds.Height / 2), host)!.Value;
        host.MouseDown(nextPoint, MouseButton.Left);
        host.MouseUp(nextPoint, MouseButton.Left);
        Pump();
        Check(vm.SelectedProcess == vm.FilteredProcesses[1], "Next wraps without selecting a contextual parent.");
        vm.ProcessFilter = "40";
        Pump();
        Check(previousMatch.Focus(), "Keyboard focus can reach the previous match command.");
        processes.RemoveAt(processes.Count - 1);
        vm.SortProcesses("Id");
        Pump();
        Check(!previousMatch.IsEffectivelyVisible && filter.IsFocused && filter.Text == "40",
            "Losing a second match returns keyboard focus to the existing query.");
        processes.Add(processes[0] with { Id = 405, ParentProcessId = 20 });
        vm.SortProcesses("Id");
        Pump();
        Cycle(RawInputModifiers.None);
        Check(vm.SelectedProcess == vm.FilteredProcesses[1] && vm.SelectedProcess.Process.Id == 405,
            "F3 follows descending PID order after a new matching child appears.");
        ToggleGroup();
        Check(!nextMatch.IsEffectivelyVisible && vm.FilteredProcesses.Count == 1, "Collapsed matches are not navigation targets.");
        vm.ProcessFilter = "";
        host.Width = 1300;
        Pump();
        Console.WriteLine("PASS: Process group mouse toggles, matching process navigation, PID filtering, sort and clear.");
        processes.AddRange(Enumerable.Range(1000, 100).Select(id => processes[0] with { Id = id, Name = $"worker-{id}" }));
        vm.SortProcesses("Id");
        Pump();
        var last = vm.FilteredProcesses.Last();
        grid.ScrollIntoView(last, null);
        Pump();
        bool InView(ProcessTreeItemViewModel item) => grid.GetVisualDescendants().OfType<DataGridRow>()
            .Any(row => row.DataContext == item && row.IsEffectivelyVisible &&
                row.TranslatePoint(default, grid) is { } p && p.Y > 0 && p.Y < grid.Bounds.Height);
        Check(InView(last), "The final process is visible before filtering.");
        vm.SelectedProcess = null;
        filter.Focus();
        vm.ProcessFilter = "missing-process";
        Pump();
        void EscapeFilter()
        {
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
        }
        EscapeFilter();
        Check(InView(last) && vm.SelectedProcess == null && filter.IsFocused,
            "Escape after an empty search restores the browsed rows without selecting a process.");
        vm.ProcessFilter = "worker-1001";
        Pump();
        vm.ProcessFilter = "worker-1002";
        Pump();
        var clearAfterSearch = clear.TranslatePoint(new Point(clear.Bounds.Width / 2, clear.Bounds.Height / 2), host)!.Value;
        host.MouseDown(clearAfterSearch, MouseButton.Left);
        host.MouseUp(clearAfterSearch, MouseButton.Left);
        Pump();
        Check(InView(last) && vm.ProcessFilter == "" && filter.IsFocused,
            "Clearing successive queries restores the original viewport, not the last result.");
        vm.ProcessFilter = "worker-1080";
        Pump();
        Cycle(RawInputModifiers.None);
        var found = vm.SelectedProcess;
        Check(grid.IsKeyboardFocusWithin && found?.Process.Id == 1080, "F3 selects the filtered worker.");
        EscapeFilter();
        Check(filter.IsFocused && vm.ProcessFilter == "" && vm.SelectedProcess == found && InView(found!),
            "Escape from the grid clears the search and reveals the same selected process.");
        Console.WriteLine("PASS: Process search restores browsing position and selected identity on Escape.");
        void EnterResults()
        {
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Pump();
            Check(grid.IsKeyboardFocusWithin, "Down focuses the filtered list.");
        }
        filter.SetCurrentValue(TextBox.TextProperty, "worker-108");
        Pump();
        filter.SelectAll();
        EnterResults();
        host.KeyTextInput("0");
        Pump();
        Check(filter.IsFocused && vm.ProcessFilter == "worker-1080", "Typing on a result appends to the filter.");
        EnterResults();
        host.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        host.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        Pump();
        Check(filter.IsFocused && vm.ProcessFilter == "worker-108", "Backspace edits the active filter.");
        EnterResults();
        void PasteSuffix(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            e.Handled = true;
            filter.SelectedText = "0";
        }
        filter.PastingFromClipboard += PasteSuffix;
        host.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
        host.KeyRelease(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
        filter.PastingFromClipboard -= PasteSuffix;
        Pump();
        Check(filter.IsFocused && vm.ProcessFilter == "worker-1080", "Paste continues the previous filter.");
        Console.WriteLine("PASS: Process results resume typing, backspace and paste in the filter.");
        CheckMetricGaps(host, language);
        CheckResourceNames(host, language);
        CheckPerformanceRecovery(language);
        CheckInvalidation(host, language);
        Console.WriteLine("PASS: Actual mouse clicks sort all six process columns in both directions; column resize does not trigger sorting.");
    }

    private static void CheckMetricGaps(Window host, ISystemLanguage language)
    {
        var vm = new TaskManagerViewModel(null!, null!, TaskManagerProbe.CreateFor<IExternalServerConnection>((name, _) =>
            name is "get_IsCurrent" or "get_IsController" ? true : new CancellationTokenSource()), language) { IsAutoRefresh = false };
        foreach (var kind in Enum.GetValues<PerformanceResourceKind>())
            vm.PerformanceItems.Add(new PerformanceResourceItem(kind, "test", "Test", "", Avalonia.Media.Colors.Blue, ""));
        var apply = typeof(TaskManagerViewModel).GetMethod("ApplySnapshot", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var origin = DateTimeOffset.UnixEpoch;
        void Sample(long sequence, double cpu, long total, bool stale = false, bool reset = false, long? rate = null, string? error = null, DateTimeOffset? last = null)
        {
            var snapshot = new PerformanceRealtimeSnapshotDto(sequence, origin.AddSeconds(sequence * 2),
                new(cpu, null, null, null, null, [], null), new(total, 0, 0, null, null, null, null),
                [],
                rate is long read ? [new("test", read, read, 0, 0, null, null, null)] : [],
                rate is long rx ? [new("test", 0, 0, rx, 0, 0, 0, null, null, null, null)] : [],
                10, new(stale, last, error));
            apply.Invoke(vm, [snapshot, reset]);
        }
        Sample(1, 99, 100, rate: 1024, error: "private detail", last: origin);
        Check(vm.PerformanceItems.All(item => item.History.Last() == null && item.Metric.ToString() == "—") &&
            vm.StatusText.ToString().Contains(origin.LocalDateTime.ToString("HH:mm:ss")) &&
            !vm.StatusText.ToString().Contains("private detail"),
            "Sampler errors hide all readings and identify the last successful sample.");
        Sample(2, 99, 100, rate: 1024, error: "private detail");
        Check(vm.StatusText.ToString() == TaskManagerLocalization.Resolve(language, "task_manager.status.sampler_error"),
            "Sampler failures without a previous timestamp use the localized status.");
        Sample(1, 50, 100, reset: true);
        Check(!TaskManagerLocalization.Resolve(language, "task_manager.status.updated").Contains("{2}") &&
            !TaskManagerLocalization.Resolve(language, "task_manager.status.stale").Contains("{0}"),
            "Sampling status does not repeat a potentially outdated filter count.");
        Sample(2, 80, 100);
        Sample(3, double.NaN, 0);
        Check(vm.PerformanceItems.All(item => item.History.Last() == null && item.Metric.ToString() == "—"),
            "Missing resources and invalid CPU or memory readings leave a gap.");
        Sample(4, 65, 100, true);
        Check(vm.PerformanceItems.All(item => item.History.Last() == null) && !vm.StatusText.ToString().Contains("65%"),
            "Stale readings never extend a trend.");
        Sample(5, 0, 100);
        Sample(6, 100, 100);
        var history = vm.PerformanceItems.Single(item => item.Kind == PerformanceResourceKind.Cpu).History;
        Check(history.SequenceEqual(new double?[] { 50, 80, null, null, 0, 100 }),
            "Real zero and full utilization survive recovery.");
        var chart = new RelaxKonOS.App.TaskManager.Controls.PerformanceLineChart { Values = history };
        host.Content = new Border { Padding = new Thickness(32, 40, 32, 40), Child = chart };
        Pump();
        using var frame = host.CaptureRenderedFrame()!;
        chart.Values = [];
        Pump();
        using var blank = host.CaptureRenderedFrame()!;
        using (var actual = frame.Lock())
        using (var grid = blank.Lock())
        {
            bool HasInk(double fraction)
            {
                var x = (32 + (int)((actual.Size.Width - 64) * fraction)) * 4;
                for (var y = 2; y < actual.Size.Height - 2; y++)
                    if (System.Runtime.InteropServices.Marshal.ReadInt32(actual.Address, actual.RowBytes * y + x)
                        != System.Runtime.InteropServices.Marshal.ReadInt32(grid.Address, grid.RowBytes * y + x))
                        return true;
                return false;
            }
            Check(HasInk(0.1) && !HasInk(0.5) && HasInk(0.9),
                "Both line and fill break across missing samples and resume on recovery.");
        }
        string Time(long sequence) => origin.AddSeconds(sequence * 2).LocalDateTime.ToString("HH:mm:ss");
        Check(vm.AxisStart == Time(1) && vm.AxisEnd == Time(6), "Axes use timestamps, not a fixed duration.");
        for (var i = 7; i <= 64; i++) Sample(i, 50, 100);
        Sample(30, 0, 100);
        Check(history.Count == 60 && vm.AxisStart == Time(5) && vm.AxisEnd == Time(64),
            "Both axes follow the retained samples and ignore out-of-order readings.");
        Sample(1, 50, 100, reset: true);
        Check(history.Count == 1 && vm.AxisStart.Length == 0 && vm.AxisEnd == Time(1),
            "A new series starts with one timestamp.");
        const long mib = 1_048_576;
        var disk = vm.PerformanceItems.Single(item => item.Kind == PerformanceResourceKind.Disk);
        var network = vm.PerformanceItems.Single(item => item.Kind == PerformanceResourceKind.Network);
        Sample(2, 50, 100, rate: 8 * mib);
        Sample(3, 50, 100, rate: 0);
        Check(disk.ChartMaximum == 20 * mib && network.ChartMaximum == 10 * mib,
            "A quiet sample cannot clip earlier disk or network peaks.");
        for (var i = 4; i <= 61; i++) Sample(i, 50, 100);
        Check(disk.ChartMaximum == 20 * mib && network.ChartMaximum == 10 * mib,
            "Missing samples preserve the scale while the peak remains visible.");
        Sample(62, 50, 100);
        Check(disk.ChartMaximum == mib && network.ChartMaximum == mib && vm.PerformanceItems
            .Where(item => item.IsCpu || item.IsMemory).All(item => item.ChartMaximum == 100),
            "Evicted peaks no longer affect rate charts and percentages retain their fixed scale.");
        foreach (var percent in new[] { 0, 50, 100 })
        {
            chart.Values = new double?[] { percent };
            Pump();
            using var single = host.CaptureRenderedFrame()!;
            using var actual = single.Lock();
            using var grid = blank.Lock();
            var x = actual.Size.Width - 35;
            var y = percent switch { 0 => actual.Size.Height - 43, 100 => 42, _ => actual.Size.Height / 2 };
            Check(System.Runtime.InteropServices.Marshal.ReadInt32(actual.Address, actual.RowBytes * y + x * 4)
                != System.Runtime.InteropServices.Marshal.ReadInt32(grid.Address, grid.RowBytes * y + x * 4),
                $"The first {percent}% reading is visible inside the latest edge of a padded card.");
        }
        vm.ActiveTab = TaskManagerTab.Performance;
        vm.SelectedPerformanceItem = vm.PerformanceItems.Single(item => item.IsCpu);
        var view = new TaskManagerMainView { DataContext = vm };
        host.Content = view;
        host.Width = 1100;
        host.Height = 750;
        Pump();
        var plot = view.FindControl<RelaxKonOS.App.TaskManager.Controls.PerformanceLineChart>("PerformanceChart")!;
        var label = view.FindControl<TextBlock>("TrendReading")!;
        void Inspect(Key key, PhysicalKey code, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            host.KeyPress(key, modifiers, code, null);
            host.KeyRelease(key, modifiers, code, null);
            Pump();
        }
        var at = plot.TranslatePoint(new Point(plot.Bounds.Width - 3, plot.Bounds.Height / 2), host)!.Value;
        host.MouseDown(at, MouseButton.Left);
        host.MouseUp(at, MouseButton.Left);
        Pump();
        Check(plot.IsFocused && label.Text == $"{Time(62)} · 50%", "A chart click shows the timestamp and CPU reading.");
        Inspect(Key.Left, PhysicalKey.ArrowLeft);
        Check(label.Text == $"{Time(61)} · 50%", "Left follows the actual sample interval.");
        Sample(63, 35, 100);
        Pump();
        Check(label.Text == $"{Time(61)} · 50%" && plot.SampleIndex == 57, "Rolling history preserves the inspected time.");
        Inspect(Key.Home, PhysicalKey.Home);
        Sample(64, 0, 100);
        Pump();
        Check(plot.SampleIndex == -1 && label.Text == TaskManagerLocalization.Resolve(language, "task_manager.performance.history_window"),
            "Eviction returns to the sample summary.");
        Inspect(Key.End, PhysicalKey.End);
        Check(label.Text == $"{Time(64)} · 0%", "End preserves real zero readings.");
        Inspect(Key.Escape, PhysicalKey.Escape, RawInputModifiers.Control);
        Check(plot.SampleIndex == 59, "Modified Escape leaves inspection intact.");
        Inspect(Key.Escape, PhysicalKey.Escape);
        Check(plot.SampleIndex == -1 && plot.IsFocused, "Escape restores the summary without losing keyboard focus.");
        Sample(65, 50, 100, stale: true);
        Inspect(Key.End, PhysicalKey.End);
        var gap = TaskManagerLocalization.Resolve(language, "task_manager.performance.no_reading");
        Check(label.Text == $"{Time(65)} · {gap}" && gap != "task_manager.performance.no_reading",
            "Missing samples explicitly identify an unavailable reading.");
        var zero = plot.TranslatePoint(new Point(.5 + (plot.Bounds.Width - 1) * 58 / 59, plot.Bounds.Height / 2), host)!.Value;
        host.MouseDown(at, MouseButton.Left);
        host.MouseMove(zero, RawInputModifiers.LeftMouseButton);
        Pump();
        Check(label.Text == $"{Time(64)} · 0%", "Dragging from a gap reveals a genuine zero.");
        host.MouseMove(at + new Vector(40, 0), RawInputModifiers.LeftMouseButton);
        Pump();
        Check(label.Text == $"{Time(65)} · {gap}", "Dragging beyond the right edge stops at the latest sample.");
        host.MouseUp(at, MouseButton.Left);
        host.MouseMove(zero);
        Pump();
        Check(plot.SampleIndex == 59, "Releasing the pointer retains the inspected reading.");
        host.MouseDown(zero, MouseButton.Left);
        Inspect(Key.Escape, PhysicalKey.Escape);
        host.MouseMove(at, RawInputModifiers.LeftMouseButton);
        host.MouseUp(at, MouseButton.Left);
        Pump();
        Check(plot.SampleIndex == -1, "Escape cancels the gesture before mouse release.");
        vm.SelectedPerformanceItem = disk;
        Pump();
        Check(plot.SampleIndex == -1, "Changing resources clears the inspected reading.");
        Sample(66, 50, 100, rate: mib);
        plot.Focus();
        Inspect(Key.End, PhysicalKey.End);
        Check(label.Text!.StartsWith(Time(66)) && label.Text.Contains("2 MB"), "Disk history reports combined throughput.");
        Check(view.GetVisualDescendants().OfType<ListBoxItem>().First(item => item.IsSelected).Focus(),
            "The selected resource accepts keyboard focus.");
        Pump();
        Check(plot.SampleIndex == -1, "Leaving the chart restores the live overview.");
        var picker = view.FindControl<ComboBox>("ResourcePicker")!;
        var resources = view.FindControl<ListBox>("ResourceList")!;
        host.Width = 360;
        host.Height = 460;
        Pump();
        Check(picker.IsFocused && picker.SelectedItem == disk && !resources.IsEffectivelyVisible && plot.Bounds.Width >= 300,
            $"Compact performance keeps the selected disk and focus above a full width chart ({host.Bounds}, {picker.IsFocused}, {picker.Bounds}, {resources.IsEffectivelyVisible}, {picker.SelectedItem == disk}, {plot.Bounds}, {view.FindControl<ScrollViewer>("PerformanceScroll")!.Bounds}).");
        Inspect(Key.Up, PhysicalKey.ArrowUp);
        Check(vm.SelectedPerformanceItem?.IsMemory == true, "The compact picker switches resources by keyboard.");
        foreach (var width in new[] { 360, 480, 719, 720, 900, 915, 916, 1100 })
        {
            host.Width = width;
            Pump();
            var details = view.FindControl<Grid>("MemoryDetails")!;
            var extra = details.Children[1];
            var stacked = width - (width < 916 ? 0 : 196) - (width < 720 ? 0 : 236) < 640;
            var nav = view.FindControl<StackPanel>("NavigationActions")!;
            Check(nav.Children.All(button => button.Bounds.Right <= nav.Bounds.Width + 1)
                && plot.Bounds.Width >= 300 && plot.Bounds.Width <= view.FindControl<ScrollViewer>("PerformanceScroll")!.Bounds.Width,
                $"The navigation and performance graph fit at {width} DIP.");
            Check(picker.IsEffectivelyVisible == (width < 720) && resources.IsEffectivelyVisible == (width >= 720)
                && details.IsEffectivelyVisible && extra.Bounds.Width >= 240 && extra.Bounds.Right <= details.Bounds.Width + 1
                && (stacked ? extra.Bounds.Y >= details.Children[0].Bounds.Bottom : extra.Bounds.X >= details.Children[0].Bounds.Right),
                $"Memory details reflow without clipping at {width}: {details.Bounds}, {extra.Bounds}.");
        }
        Check(resources.IsKeyboardFocusWithin && resources.SelectedItem == vm.SelectedPerformanceItem,
            "Widening restores keyboard focus to the selected sidebar entry.");
        host.Width = 360;
        vm.SelectedPerformanceItem = vm.PerformanceItems.Single(item => item.IsCpu);
        Pump();
        var cpu = view.FindControl<Grid>("CpuDetails")!;
        Check(cpu.IsEffectivelyVisible && cpu.Children[1].Bounds.Y >= cpu.Children[0].Bounds.Bottom &&
            cpu.Children[1].Bounds.Width >= 260, "CPU details use the full narrow column below utilization.");
        host.Width = 1100;
        host.Height = 750;
        Pump();
        Console.WriteLine("PASS: Task Manager inspects retained samples, gaps, rates and live rollovers.");
        Console.WriteLine("PASS: Task Manager leaves gaps in the rendered trend and preserves valid zero readings.");
        host.Content = null;
    }

    private static void CheckResourceNames(Window host, ISystemLanguage language)
    {
        var vm = new TaskManagerViewModel(null!, null!, TaskManagerProbe.CreateFor<IExternalServerConnection>((name, _) =>
            name is "get_IsCurrent" or "get_IsController" ? true : new CancellationTokenSource()), language) { IsAutoRefresh = false };
        var info = new PerformanceInfoDto(new("CPU", 1, 1, null, null), new(100, null), [],
            [new("disk-a", "Data", null, []), new("disk-b", "Data", null, [])],
            [new("net-a", "Ethernet", null, []), new("net-b", "Ethernet", null, []), new("net-c", " ", null, [])],
            new(false, false, false, false, false, false, false, false));
        void Rebuild()
        {
            vm.Info = info;
            typeof(TaskManagerViewModel).GetMethod("BuildPerformanceItems", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm, null);
            Pump();
        }
        Rebuild();
        Check(vm.PerformanceItems.Single(item => item.Id == "net-c").DisplayTitle == "net-c" &&
            vm.PerformanceItems.Count(item => item.IdentityHint != null) == 4, "Only duplicate names need a second identifier.");
        vm.ActiveTab = TaskManagerTab.Performance;
        vm.SelectedPerformanceItem = vm.PerformanceItems.Single(item => item.Id == "net-b");
        var view = new TaskManagerMainView { DataContext = vm };
        host.Content = view;
        host.Width = 1100;
        host.Height = 750;
        Pump();
        var list = view.FindControl<ListBox>("ResourceList")!;
        var hint = view.FindControl<SelectableTextBlock>("ResourceIdentity")!;
        Check(list.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "net-b" && label.IsEffectivelyVisible)
            && hint.IsEffectivelyVisible && hint.Text == "net-b", "Sidebar and chart identify the selected adapter.");
        host.Width = 360;
        Pump();
        var picker = view.FindControl<ComboBox>("ResourcePicker")!;
        Check(picker.IsEffectivelyVisible && picker.GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.Text == "net-b" && label.IsEffectivelyVisible), "The compact picker distinguishes equal names.");
        var details = view.FindControl<ScrollViewer>("PerformanceScroll")!;
        host.Height = 300;
        Pump();
        details.ScrollToEnd();
        Pump();
        var offset = details.Offset.Y;
        Check(offset > 0, "The compact performance pane can scroll below the chart.");
        Rebuild();
        Check(vm.SelectedPerformanceItem?.Id == "net-b" && Math.Abs(details.Offset.Y - offset) < 1,
            "Refreshing the same network adapter preserves the details position.");
        picker.SelectedItem = vm.PerformanceItems.Single(item => item.Id == "net-a");
        Pump();
        Check(vm.SelectedPerformanceItem?.Id == "net-a" && details.Offset.Y == 0 && hint.Text == "net-a",
            "Changing between identically named adapters reveals the new chart and identity.");
        details.ScrollToEnd();
        Pump();
        picker.SelectedItem = vm.PerformanceItems.Single(item => item.IsCpu);
        Pump();
        Check(vm.SelectedPerformanceItem?.IsCpu == true && details.Offset.Y == 0,
            "Switching to CPU starts at the top of its performance pane.");
        host.Height = 750;
        Pump();
        var longId = "adapter-" + new string('x', 64) + "-42";
        info = info with { Networks = [info.Networks[0], info.Networks[1] with { Id = longId }] };
        Rebuild();
        vm.SelectedPerformanceItem = vm.PerformanceItems.Single(item => item.Id == longId);
        Pump();
        var identity = picker.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == longId);
        Check(identity.TextTrimming == Avalonia.Media.TextTrimming.LeadingCharacterEllipsis &&
            identity.Bounds.Width <= 132 && hint.Text == longId && hint.TextLayout.TextLines.Count > 1,
            $"The picker keeps the ID suffix and the detail wraps the full identifier: {identity.Bounds} {identity.TextTrimming} {hint.Bounds} {hint.TextLayout.TextLines.Count} {hint.Text}.");
        var output = Path.Combine(System.AppContext.BaseDirectory, "layout-qa");
        Directory.CreateDirectory(output);
        using (var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(360, 750)))
        {
            frame.Render(host);
            frame.Save(Path.Combine(output, "task-manager-device.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        info = info with { Networks = [info.Networks[1]] };
        Rebuild();
        Check(vm.SelectedPerformanceItem?.Id == longId && !hint.IsVisible &&
            vm.SelectedPerformanceItem.DisplayTitle == "Ethernet", "Refresh keeps the adapter and removes the obsolete qualifier.");
        host.Content = null;
        host.Width = 1100;
        Console.WriteLine("PASS: Task Manager distinguishes duplicate resource names and preserves selection by ID.");
    }

    private static void CheckPerformanceRecovery(ISystemLanguage language)
    {
        Action? disconnected = null, reconnected = null;
        Action<PerformanceRealtimeSnapshotDto>? receive = null;
        var stream = TaskManagerProbe.CreateFor<IServerPerformanceStream>((name, args) =>
        {
            if (name == "add_Disconnected") disconnected = (Action)args![0]!;
            if (name == "add_Reconnected") reconnected = (Action)args![0]!;
            if (name == "add_SnapshotReceived") receive = (Action<PerformanceRealtimeSnapshotDto>)args![0]!;
            if (name == "StartAsync") return Task.FromResult(AppCapabilityResult.Succeeded);
            if (name == "DisposeAsync") return ValueTask.CompletedTask;
            return null;
        });
        var connection = TaskManagerProbe.CreateFor<IExternalServerConnection>((name, _) =>
            name is "get_IsCurrent" or "get_IsController" ? true : new CancellationTokenSource());
        var info = new PerformanceInfoDto(new("CPU", 1, 1, null, null), new(100, null), [], [], [],
            new(false, false, false, false, false, false, false, false));
        var sample = new PerformanceRealtimeSnapshotDto(1, DateTimeOffset.UtcNow,
            new(40, null, null, null, null, [], null), new(100, 0, 0, null, null, null, null),
            [], [], [], 10, new(false, null, null));
        var history = new ServerPerformanceResult<IReadOnlyList<PerformanceRealtimeSnapshotDto>>(AppCapabilityResult.Succeeded, [sample]);
        var infoResponse = Task.FromResult(new ServerPerformanceResult<PerformanceInfoDto>(AppCapabilityResult.Succeeded, info));
        var pending = new TaskCompletionSource<ServerPerformanceResult<PerformanceRealtimeSnapshotDto>>();
        var monitor = TaskManagerProbe.CreateFor<IServerMonitor>((name, _) => name switch
        {
            "CreatePerformanceStream" => stream,
            "GetPerformanceInfoAsync" => infoResponse,
            "GetPerformanceHistoryAsync" => Task.FromResult(history),
            "GetPerformanceSnapshotAsync" => pending.Task,
            _ => throw new NotSupportedException(name)
        });
        var vm = new TaskManagerViewModel(null!, monitor, connection, language);
        bool Status(string suffix) => vm.ConnectionStatus.ToString() ==
            TaskManagerLocalization.Resolve(language, "task_manager.connection." + suffix);
        vm.StartAsync(new LayoutCertificatePermissions()).GetAwaiter().GetResult();
        Check(Status("live") && vm.Snapshot == sample, "Initial performance history is available.");
        var cpu = vm.SelectedPerformanceItem!;
        history = history with { Data = [] };
        disconnected!();
        reconnected!();
        Pump();
        Check(Status("backfilling") && vm.SelectedPerformanceItem == cpu && cpu.History.Count == 1,
            "A pending snapshot lookup cleared the retained trend.");
        pending.SetException(new IOException("private detail"));
        Pump();
        Check(Status("unavailable") && vm.SelectedPerformanceItem == cpu && !vm.StatusText.ToString().Contains("private detail"),
            "Failed backfill must not report live data or leak diagnostics.");
        pending = new();
        reconnected();
        Pump();
        disconnected();
        Pump();
        pending.SetResult(new(AppCapabilityResult.Succeeded, sample with { Sequence = 2 }));
        Pump();
        Check(Status("disconnected") && vm.Snapshot == sample, "Late backfill replaced a disconnect.");
        pending = new();
        reconnected();
        Pump();
        receive!(sample with { Sequence = 3 });
        Pump();
        pending.SetResult(new(AppCapabilityResult.Succeeded, sample with { Sequence = 2 }));
        Pump();
        Check(Status("live") && vm.Snapshot?.Sequence == 3, "Backfill replaced a newer live sample.");
        pending = new();
        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        pending.SetResult(new(AppCapabilityResult.PermissionDenied, null));
        Pump();
        Check(refresh.IsCompletedSuccessfully && Status("permission_denied") && vm.PerformanceItems.Count == 0 &&
            vm.Snapshot is null && cpu.History.Count == 0 && vm.AxisEnd.Length == 0,
            "Denied fallback retained performance data.");
        receive(sample with { Sequence = 4 });
        Pump();
        Check(Status("permission_denied") && vm.Snapshot is null, "A late event restored denied data.");
        history = history with { Data = [sample] };
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.Snapshot == sample && vm.PerformanceItems.Count > 0, "Authorized retry did not restore metrics.");
        infoResponse = Task.FromException<ServerPerformanceResult<PerformanceInfoDto>>(new IOException("offline"));
        history = new(AppCapabilityResult.PermissionDenied, null);
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(Status("permission_denied") && vm.Snapshot is null && vm.PerformanceItems.Count == 0,
            "An information request failure masked history permission denial.");
        vm.Stop();
        Console.WriteLine("PASS: Performance reconnect, delayed snapshots, permission loss and live recovery.");
    }

    private static void CheckInvalidation(Window host, ISystemLanguage language)
    {
        Action? invalidate = null;
        var current = true;
        var controller = true;
        var connection = TaskManagerProbe.CreateFor<IExternalServerConnection>((name, args) =>
        {
            if (name == "get_IsController") return current && controller;
            if (name == "get_IsCurrent") return current;
            if (name != "ObserveInvalidation") throw new NotSupportedException(name);
            invalidate = (Action)args![0]!;
            return new CancellationTokenSource();
        });
        var disposed = 0;
        var stream = TaskManagerProbe.CreateFor<IServerPerformanceStream>((name, _) =>
        {
            if (name == "StartAsync") return Task.FromResult(AppCapabilityResult.Succeeded);
            if (name == "DisposeAsync") { disposed++; return ValueTask.CompletedTask; }
            if (name.StartsWith("add_") || name.StartsWith("remove_")) return null;
            throw new NotSupportedException(name);
        });
        var info = new TaskCompletionSource<ServerPerformanceResult<PerformanceInfoDto>>();
        var monitor = TaskManagerProbe.CreateFor<IServerMonitor>((name, _) => name switch
        {
            "CreatePerformanceStream" => stream,
            "GetPerformanceInfoAsync" => info.Task,
            "GetPerformanceHistoryAsync" => Task.FromResult(new ServerPerformanceResult<IReadOnlyList<PerformanceRealtimeSnapshotDto>>(
                AppCapabilityResult.Succeeded, [])),
            _ => throw new NotSupportedException(name)
        });
        var pending = new TaskCompletionSource<ProcessPageDto>();
        var now = DateTimeOffset.UtcNow;
        var first = new ProcessPageDto([new(2, "previous", 2, 1024, "user", now, 1, null)], 1, now);
        ProcessPageDto? sample = null;
        var queries = 0;
        var attempts = 0;
        var permission = AppPermissionStatus.Granted;
        var permissions = TaskManagerProbe.CreateFor<IAppPermissionScope>((name, _) => name switch
        {
            "GetStatus" => permission,
            "IsGranted" => permission == AppPermissionStatus.Granted,
            _ => throw new NotSupportedException(name)
        });
        var processes = TaskManagerProbe.CreateFor<IServerProcesses>((name, _) => name switch
        {
            "TerminateAsync" => ++attempts == 1 ? throw new IOException("private transport detail")
                : throw new InvalidOperationException("Unexpected replay"),
            "QueryAsync" when sample is not null => Task.FromResult(sample),
            "QueryAsync" => ++queries switch
            {
                1 or 3 or 5 => Task.FromResult(first),
                2 => Task.FromException<ProcessPageDto>(new IOException("private process detail")),
                _ => pending.Task
            },
            "GetIconAsync" => Task.FromResult<(byte[], string)?>(null),
            _ => throw new NotSupportedException(name)
        });
        var vm = new TaskManagerViewModel(processes, monitor, connection, language);
        var view = new TaskManagerMainView { DataContext = vm };
        host.Content = view;
        var start = vm.StartAsync(permissions);
        vm.SwitchToProcessesCommand.Execute(null);
        vm.ProcessFilter = "previous";
        Pump();
        var row = vm.FilteredProcesses.Single();
        vm.SelectedProcess = row;
        var notice = view.FindControl<TextBlock>("ProcessNotice")!;
        vm.ConfirmTerminationAsync = (_, _, _) =>
        {
            controller = false;
            return Task.FromResult(true);
        };
        vm.KillProcessCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(attempts == 0 && !vm.KillProcessCommand.CanExecute(null) && !vm.ToggleProcessModeCommand.CanExecute(null)
            && vm.RefreshCommand.CanExecute(null), "Observer retained process control after confirmation.");
        controller = true;
        Console.WriteLine("PASS: Task Manager control handoff during confirmation blocks termination and administrator mode, keeps refresh.");
        vm.ConfirmTerminationAsync = (_, _, _) => Task.FromResult(false);
        vm.KillProcessCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(attempts == 0 && queries == 1, "Cancelled confirmation must not submit or refresh.");
        using var reused = new ProcessTreeItemViewModel(row.Process with { StartTime = now.AddTicks(1) });
        vm.ConfirmTerminationAsync = (_, _, _) =>
        {
            vm.SelectedProcess = reused;
            return Task.FromResult(true);
        };
        vm.KillProcessCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(attempts == 0 && queries == 1, "A reused PID must invalidate the confirmation.");
        vm.SelectedProcess = row;
        vm.ConfirmTerminationAsync = (_, message, _) => Task.FromResult(message.Contains("previous")
            && message.Contains(now.ToLocalTime().ToString("O")));
        vm.KillProcessCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(attempts == 1 && vm.KillFeedback == TaskManagerLocalization.Resolve(language, "task_manager.termination.unverified"),
            "Transport failure must show an unverified outcome and only refresh the list.");
        Pump();
        Check(notice.IsEffectivelyVisible && notice.Text == TaskManagerLocalization.Resolve(language, "task_manager.process.refresh_failed")
            && vm.SelectedProcess == row && vm.ProcessFilter == "previous" && !vm.KillProcessCommand.CanExecute(null),
            "Failed process refresh must preserve selection, warn inline and block stale actions.");
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Pump();
        Check(attempts == 1 && !notice.IsVisible && vm.KillProcessCommand.CanExecute(null), "Process retry did not restore actions.");
        var grid = view.FindControl<DataGrid>("ProcessesGrid")!;
        void Sample(ProcessInfoDto[] items)
        {
            sample = new ProcessPageDto(items, items.Length, now);
            vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Pump();
        }
        var many = Enumerable.Range(1, 100).Select(i => new ProcessInfoDto(i, $"previous-{i}", 1, i * 100, "user", now, 1, null)).ToArray();
        var earlier = new PerformanceRealtimeSnapshotDto(1, now.AddMinutes(-5),
            new(40, null, null, null, null, [], null), new(100, 0, 0, null, null, null, null),
            [], [], [], 10, new(false, null, null));
        typeof(TaskManagerViewModel).GetMethod("ApplySnapshot", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(vm, [earlier, false]);
        var performanceStatus = vm.StatusText.ToString();
        Sample(many);
        Check(vm.StatusText.ToString() == performanceStatus && performanceStatus.Contains("40"),
            "A process-only refresh must not advance the CPU sample timestamp.");
        row = vm.FilteredProcesses.Single(item => item.Process.Id == 25);
        grid.SelectedItem = row;
        grid.ScrollIntoView(row, grid.Columns[0]);
        grid.Focus();
        Pump();
        var container = grid.GetVisualDescendants().OfType<DataGridRow>().Single(item => item.DataContext == row);
        var changes = 0;
        var resets = 0;
        vm.FilteredProcesses.CollectionChanged += (_, e) =>
        {
            changes++;
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
        };
        many[24] = many[24] with { CpuPercent = 42 };
        Sample(many);
        Check(changes == 0 && container.IsAttachedToVisualTree() && ReferenceEquals(container.DataContext, row)
            && grid.IsKeyboardFocusWithin && grid.SelectedItem == row && row.Process.CpuPercent == 42,
            "Metric-only refresh must retain the scrolled row, keyboard focus and selection.");
        Sample(many.Take(99).ToArray());
        Check(grid.SelectedItem == row && grid.SelectedIndex == 74, "Removing a row above selection keeps the same process.");
        Sample(many);
        Check(changes == 2 && resets == 0 && grid.SelectedItem == row && grid.SelectedIndex == 75,
            "A process starting or exiting must not reset unrelated rows.");
        many[98] = many[98] with { MemoryBytes = 10001 };
        Sample(many);
        Check(resets == 0 && grid.SelectedItem == row && grid.IsKeyboardFocusWithin &&
            vm.FilteredProcesses[0].Process.Id == 99 && vm.FilteredProcesses[1].Process.Id == 100,
            "A local sort change preserves focus and selection outside the reordered range.");
        many[24] = many[24] with { StartTime = now.AddSeconds(1) };
        Sample(many);
        Check(row.IsDisposed && vm.SelectedProcess is null && grid.SelectedItem is null && !vm.KillProcessCommand.CanExecute(null),
            "A reused PID must not inherit the old selection.");
        Console.WriteLine("PASS: 100-row process refresh preserves stable rows, focus and sorting, and clears reused PID selection.");
        sample = null;
        row = vm.FilteredProcesses.First();
        vm.SelectedProcess = row;
        var denied = vm.RefreshCommand.ExecuteAsync(null);
        permission = AppPermissionStatus.Denied;
        pending.SetResult(first);
        Pump();
        Check(denied.IsCompletedSuccessfully && row.IsDisposed && vm.FilteredProcesses.Count == 0 &&
            vm.SelectedProcess is null && !vm.KillProcessCommand.CanExecute(null) &&
            notice.Text == TaskManagerLocalization.Resolve(language, "task_manager.process.permission_denied"),
            "Revocation during a process query must discard the response and clear previous rows.");
        permission = AppPermissionStatus.Granted;
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Pump();
        row = vm.FilteredProcesses.Single();
        vm.SelectedProcess = row;
        Check(!notice.IsVisible && vm.ProcessFilter == "previous", "Reauthorization should preserve the filter.");
        vm.KillFeedback = "previous";
        pending = new();
        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        Check(vm.IsLoading && queries == 6, "The final process refresh must be pending.");
        current = false;
        invalidate!();
        Pump();
        Check(row.IsDisposed && vm.SelectedProcess is null && vm.FilteredProcesses.Count == 0
            && vm.ProcessFilter.Length == 0 && vm.KillFeedback.Length == 0 && !vm.IsAutoRefresh
            && !view.FindControl<TextBox>("FilterBox")!.IsEffectivelyEnabled, "Identity switch retained the old process context.");
        pending.SetResult(first with { TotalCount = 501 });
        info.SetException(new InvalidOperationException("old server"));
        Pump();
        Task.WhenAll(start, refresh).GetAwaiter().GetResult();
        Check(!vm.RefreshCommand.CanExecute(null) && !vm.ToggleProcessModeCommand.CanExecute(null)
            && !vm.KillProcessCommand.CanExecute(null) && queries == 6 && vm.FilteredProcesses.Count == 0
            && vm.StatusText.ToString() == TaskManagerLocalization.Resolve(language, "task_manager.status.reopen")
            && vm.ConnectionStatus.ToString() == TaskManagerLocalization.Resolve(language, "task_manager.connection.ended"),
            "A late response replaced the ended session state or fetched another page.");
        vm.Stop();
        Check(disposed == 1, "Closing after invalidation disposed the stream twice.");
        Console.WriteLine("PASS: Session invalidation removes process data, blocks controls and ignores late pages and monitoring errors.");
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

public class TaskManagerProbe : DispatchProxy
{
    private Func<string, object?[]?, object?> _invoke = null!;
    public static T CreateFor<T>(Func<string, object?[]?, object?> invoke) where T : class
    {
        var result = Create<T, TaskManagerProbe>();
        ((TaskManagerProbe)(object)result)._invoke = invoke;
        return result;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => _invoke(method!.Name, args);
}
