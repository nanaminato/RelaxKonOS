using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services;
using RelaxKonOS.App.Settings.Views;
using RelaxKonOS.Client.Apps.Settings;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Protocol.Settings;

internal static class WorkspaceEnvironmentEditorChecks
{
    public static void Run(ShellSettings settings, LocalizationService localization)
    {
        CheckConnectionLifetime(localization);
        var client = DispatchProxy.Create<IWorkspaceEnvironmentClient, WorkspaceEnvironmentClientStub>();
        var stub = (WorkspaceEnvironmentClientStub)client;
        using var session = new WorkspaceEnvironmentEditorSession(client, DispatchProxy.Create<IAuthSession, LanguageSessionStub>());
        using var vm = new WorkspaceEnvironmentEditorViewModel(session, localization, key => localization.Get(key, key));
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.VariableName = "bad=name";
        Check(vm.InvalidName && !vm.StageSetCommand.CanExecute(null) && !vm.StageDeleteCommand.CanExecute(null),
            "Invalid names enabled an operation.");
        vm.VariableName = "TEMPORARY"; vm.VariableValue = "value";
        Check(!vm.StageDeleteCommand.CanExecute(null), "A missing override offered deletion.");
        vm.StageSetCommand.Execute(null);
        vm.SelectedVariable = vm.Variables.Single();
        Check(vm.VariableValue == "value" && !vm.StageSetCommand.CanExecute(null), "Staged value was not shown.");
        vm.StageDeleteCommand.Execute(null);
        Check(!vm.HasDraft && vm.Variables.Count == 0, "Removing a new override staged a phantom delete.");
        vm.VariableName = "EMPTY"; vm.VariableValue = ""; vm.StageSetCommand.Execute(null);
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Update!.Change.Changes.Single() is { Operation: EnvironmentMutationKind.Set, Value: "" } && !vm.HasDraft, "Empty value is saved, not deleted.");
        vm.SelectedVariable = vm.Variables.Single();
        vm.VariableValue = "edited";
        Check(!vm.CanSelect && !vm.StageDeleteCommand.CanExecute(null), "Editing permitted switching or deleting the target.");
        vm.StageSetCommand.Execute(null);
        vm.SelectedVariable = vm.Variables.Single();
        vm.VariableValue = "";
        vm.StageSetCommand.Execute(null);
        Check(!vm.HasDraft && !vm.ApplyCommand.CanExecute(null), "Reverting a value retained a change.");
        vm.VariableName = "PATH"; vm.VariableValue = ":/one:/one:"; vm.StageSetCommand.Execute(null);
        Check(vm.NeedsHighImpactConfirmation && !vm.ApplyCommand.CanExecute(null), "PATH requires confirmation.");
        vm.ConfirmHighImpact = true;
        vm.VariableName = "UNSTAGED";
        Check(!vm.ApplyCommand.CanExecute(null), "Apply would silently discard uncommitted input.");
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.ConfirmDiscard && !vm.CanEdit && !vm.ApplyCommand.CanExecute(null), "Reload ignored pending changes.");
        vm.KeepEditingCommand.Execute(null);
        Check(vm.VariableName == "UNSTAGED" && vm.HasDraft, "Cancelled reload lost changes.");
        vm.ClearInputCommand.Execute(null);
        stub.Reject = true;
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.CanEdit && vm.HasDraft && vm.Variables.Single(item => item.Name == "PATH").RawValue == ":/one:/one:",
            "Rejected write lost the target or value.");
        stub.Reject = false;
        stub.Fail = true;
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.HasDraft && !vm.CanEdit && !vm.ApplyCommand.CanExecute(null), "Unknown write retains draft and blocks replay.");
        stub.Fail = false;
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!vm.HasDraft && vm.CanEdit, "Explicit reload recovers the snapshot.");
        vm.AppendPath = false;
        Check(vm.DraftSummary == localization.Get("settings.workspace_environment.summary_replace", "missing"),
            "A PATH-only replacement must have an explicit summary.");
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Update!.Change.Changes.Count == 0 && stub.Update.PathMode == EnvironmentPathMode.Replace, "Mode-only edit creates no artificial variable.");
        vm.VariableName = "EMPTY"; vm.StageDeleteCommand.Execute(null);
        Check(vm.DraftSummary == string.Format(localization.Get("settings.workspace_environment.summary_remove", "missing"), "EMPTY"),
            "A staged removal must identify the override.");
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Update!.Change.Changes.Single().Operation == EnvironmentMutationKind.Delete, "Deletion is explicit.");
        vm.AppendPath = true;
        vm.VariableName = "DISPLAY_NAME";
        vm.VariableValue = "hidden-from-summary";
        vm.StageSetCommand.Execute(null);
        var language = settings.Language;
        var view = new WorkspaceEnvironmentEditorView { DataContext = vm };
        var window = new Window { Width = 360, Height = 480, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var search = view.FindControl<SettingsSearchBarView>("VariableFilter")!;
        var list = view.FindControl<ListBox>("VariableList")!;
        view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control });
        search.SearchBox.SetCurrentValue(TextBox.TextProperty, " display ");
        Dispatcher.UIThread.RunJobs();
        Check(search.SearchBox.IsFocused && vm.VisibleVariables.Single().Name == "DISPLAY_NAME", "Filter matches names only.");
        list.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        vm.VariableValue = "uncommitted";
        Dispatcher.UIThread.RunJobs();
        Check(!search.IsEffectivelyEnabled && !list.IsEffectivelyEnabled && !vm.ApplyCommand.CanExecute(null),
            "Filtering must not replace unstaged input.");
        vm.VariableValue = "hidden-from-summary";
        Dispatcher.UIThread.RunJobs();
        search.SearchBox.SetCurrentValue(TextBox.TextProperty, "hidden-from-summary");
        Dispatcher.UIThread.RunJobs();
        Check(vm.NoMatches && !list.IsVisible && vm.SelectedVariable == null && vm.VariableValue == "" &&
            !vm.StageDeleteCommand.CanExecute(null), "Values must not match or leave a hidden target.");
        search.FocusSearch();
        search.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Check(vm.Filter == "" && list.IsVisible && vm.HasDraft && !vm.ConfirmDiscard && search.SearchBox.IsFocused,
            "Escape clears only the filter and retains staged changes.");
        foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
        {
            settings.Language = culture; Dispatcher.UIThread.RunJobs();
            var summary = view.FindControl<TextBlock>("WorkspaceDraftSummary")!;
            var expectedSet = string.Format(localization.Get("settings.workspace_environment.summary_set", "missing"), "DISPLAY_NAME");
            Check(summary.IsEffectivelyVisible && expectedSet.Contains("DISPLAY_NAME") &&
                summary.Text == expectedSet + Environment.NewLine + localization.Get("settings.workspace_environment.summary_append", "missing"),
                $"The {culture} summary must show both changes and omit the value.");
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, "Workspace editor does not require horizontal scrolling.");
            var apply = view.GetVisualDescendants().OfType<Button>().Single(button => button.Command == vm.ApplyCommand);
            Check(Equals(apply.Content, localization.Get("settings.environment.apply", "")),
                "The package editor follows the current language.");
            var point = apply.TranslatePoint(default, window)!.Value;
            Check(point.Y >= 0 && point.Y + apply.Bounds.Height <= window.ClientSize.Height, "Apply remains visible in a short window.");
        }
        var closed = false;
        vm.RequestClose = () => closed = true;
        vm.VariableName = "UNSAVED";
        vm.CloseCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!closed && vm.ConfirmDiscard && !vm.CanCancelAsync().Result && !vm.ConfirmDiscard,
            "Escape did not dismiss the discard prompt.");
        Check(!vm.CanCancelAsync().Result && vm.ConfirmDiscard && vm.VariableName == "UNSAVED",
            "Window cancellation silently lost input.");
        vm.DiscardCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(closed, "Confirmed discard did not close the editor.");
        window.Close(); settings.Language = language; Dispatcher.UIThread.RunJobs();
        vm.Dispose();
        Check(vm.Variables.Count == 0 && vm.VariableValue == "" && !vm.HasDraft && !vm.CanEdit, "Closing clears values and drafts.");
        Console.WriteLine("PASS: Workspace environment empty/delete, PATH confirmation, uncertain-write no replay, reload, mode-only edits and sensitive cleanup.");
    }
    private static void CheckConnectionLifetime(LocalizationService localization)
    {
        var client = DispatchProxy.Create<IWorkspaceEnvironmentClient, WorkspaceEnvironmentClientStub>();
        var stub = (WorkspaceEnvironmentClientStub)client;
        using var session = new WorkspaceEnvironmentEditorSession(client, DispatchProxy.Create<IAuthSession, LanguageSessionStub>());
        using var vm = new WorkspaceEnvironmentEditorViewModel(session, localization, key => key);
        var closed = 0;
        vm.RequestClose = () => closed++;
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.VariableName = "PRIVATE";
        vm.VariableValue = "draft";
        vm.StageSetCommand.Execute(null);
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        stub.FailRead = true;
        vm.DiscardCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!vm.HasDraft && !vm.CanEdit && vm.Variables.Count == 0 && vm.HasStatus,
            "A failed reload after explicit discard must not revive editable stale values.");
        stub.FailRead = false;
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.VariableName = "PRIVATE";
        vm.VariableValue = "draft";
        vm.StageSetCommand.Execute(null);
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        stub.Current = false;
        vm.DiscardCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(closed == 1 && !vm.HasDraft && !vm.CanEdit && vm.Variables.Count == 0 && stub.Captures == 1 &&
            stub.Reads == 3 && stub.Update is null, "Discard cannot retarget an open editor to another workspace.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
public class WorkspaceEnvironmentClientStub : DispatchProxy
{
    private readonly WorkspaceEnvironmentConnection _connection = new(new("test", Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid());
    public WorkspaceEnvironmentUpdate? Update;
    public bool Fail;
    public bool Reject;
    public bool Current = true;
    public bool FailRead;
    public int Reads, Captures;
    private WorkspaceEnvironmentConnection Capture() { Captures++; return _connection; }
    private Task<WorkspaceEnvironmentSnapshot> Read()
    {
        Reads++;
        return FailRead ? Task.FromException<WorkspaceEnvironmentSnapshot>(new IOException("offline"))
            : Task.FromResult(Snapshot(EnvironmentPathMode.Append));
    }
    private readonly Dictionary<string, EnvironmentVariable> _variables = new();
    private WorkspaceEnvironmentSnapshot Snapshot(EnvironmentPathMode mode) =>
        new(_connection.WorkspaceId, "1", DateTimeOffset.UtcNow, _variables.Values.ToArray(), mode);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "CaptureConnection" => Capture(),
        "IsCurrent" => Current,
        "ReadAsync" => Read(),
        "SaveAsync" => Save((WorkspaceEnvironmentUpdate)args![1]!),
        _ => throw new NotSupportedException(method.Name)
    };
    private Task<WorkspaceEnvironmentSnapshot> Save(WorkspaceEnvironmentUpdate update)
    {
        Update = update;
        if (Reject) return Task.FromException<WorkspaceEnvironmentSnapshot>(new RelaxKonOS.Settings.Contracts.WorkspaceEnvironmentWriteRejectedException(true));
        if (Fail) return Task.FromException<WorkspaceEnvironmentSnapshot>(new HttpRequestException("Disconnect"));
        foreach (var change in update.Change.Changes)
        {
            if (change.Operation == EnvironmentMutationKind.Delete) _variables.Remove(change.Name);
            else _variables[change.Name] = new(change.Name, change.Value, null, change.ValueKind, SettingsScope.Workspace, false, false, []);
        }
        return Task.FromResult(Snapshot(update.PathMode));
    }
}
