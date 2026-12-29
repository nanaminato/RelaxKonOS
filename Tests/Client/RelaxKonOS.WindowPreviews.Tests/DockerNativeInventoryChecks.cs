using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using RelaxKonOS.App.Docker;
using RelaxKonOS.App.Docker.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;

internal static class DockerNativeInventoryChecks
{
    internal static void Layout(ISystemLanguage language)
    {
        var dialog = DockerPackageApp.SourceGrantDialog(
            [new("plan", "retired", "private-fixture", DateTimeOffset.UtcNow.AddMinutes(2)),
             new("next", "another", "second-fixture", DateTimeOffset.UtcNow.AddMinutes(1))],
            DockerLocalization.ForLanguage(language), () => true, () => { });
        var preview = new Window { Width = 440, Height = 465, Content = dialog };
        preview.Show();
        try
        {
            preview.UpdateLayout();
            var options = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t =>
                t.Text?.Contains("--compose-authorizations") == true);
            var code = dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            if (!options.IsEffectivelyVisible || options.Text?.Contains("-ComposeAuthorizations") != true ||
                code.IsVisible || !string.IsNullOrEmpty(code.Text)) throw new Exception("Unexpected Compose grant dialog.");
            var reveal = dialog.GetVisualDescendants().OfType<CheckBox>().Single();
            reveal.IsChecked = true;
            if (code.Text != "private-fixture,second-fixture") throw new Exception("Unexpected Compose code order.");
            reveal.IsChecked = false;
            if (code.IsVisible || !string.IsNullOrEmpty(code.Text)) throw new Exception("Compose codes not cleared.");
            Console.WriteLine("PASS Desktop Compose batch dialog reveals codes in order and clears both on hide.");
            Console.WriteLine("PASS Desktop Compose grant dialog lists Linux and Windows options with the code hidden.");
        }
        finally { preview.Close(); }
        var resources = DispatchProxy.Create<IServerDockerResources, Inventory>();
        var model = new DockerNativeInventoryViewModel(resources, DockerLocalization.ForLanguage(language));
        ((Inventory)(object)resources).Next = Task.FromResult(Sample());
        model.RefreshAsync().GetAwaiter().GetResult();
        var view = new DockerNativeInventoryView { DataContext = model };
        var pane = view.FindControl<Border>("ProjectsPane")!;
        foreach (var width in new[] { 920, 420, 920 })
        {
            view.Measure(new Size(width, 580));
            view.Arrange(new Rect(0, 0, width, 580));
            if (Grid.GetRow(pane) != (width < 660 ? 1 : 0) || Grid.GetColumn(pane) != (width < 660 ? 0 : 1))
                throw new Exception("Docker project pane did not adapt to window width");
        }
        var mock = (Inventory)(object)resources;
        mock.Next = Task.FromResult(Complete());
        model.RefreshAsync().GetAwaiter().GetResult();
        model.SelectedProject = model.Projects[0];
        model.OpenSourceCommand.Execute(null);
        var window = new Window { Content = view, Width = 420, Height = 580 };
        window.Show();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var input = view.FindControl<TextBox>("SourceRootInput")!;
            if (!model.Editing || input.Bounds.Width <= 0 || input.Bounds.Width > 420 ||
                view.FindControl<Grid>("Columns")!.IsVisible)
                throw new Exception($"Source panel unavailable: editing={model.Editing}, input={input.Bounds}");
            model.CloseSourceCommand.Execute(null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var receipt = view.FindControl<TextBox>("ReceiptIdInput")!;
            if (!receipt.IsEffectivelyVisible || receipt.Bounds.Width <= 0 || receipt.Bounds.Width > 420)
                throw new Exception("Receipt lookup unavailable in compact layout");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS Docker native inventory wide and compact layouts.");
    }

    internal static async Task RunAsync()
    {
        var resources = DispatchProxy.Create<IServerDockerResources, Inventory>();
        var mock = (Inventory)(object)resources;
        var model = new DockerNativeInventoryViewModel(resources, new DockerText(k => k));
        var slow = new TaskCompletionSource<DockerInventorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.Next = slow.Task;
        var old = model.RefreshAsync();
        mock.Next = Task.FromResult(Sample());
        await model.RefreshAsync();
        slow.SetResult(Empty());
        await old;
        if (model.ResourceStatus != "docker.native.partial" || model.ProjectStatus != "docker.native.complete" ||
            model.Projects.Single().Category != "docker.native.missing" ||
            !model.Projects.Single().Detail.Contains("exited") || model.Resources.Count != 1)
            throw new Exception("Late result or missing project source hid runtime members");

        model.SelectedProject = model.Projects.Single();
        if (model.OpenSourceCommand.CanExecute(null)) throw new Exception("Partial inventory offered a project review");
        await CheckReviewAsync();
        var now = DateTimeOffset.UtcNow;
        var missing = new ObservationSource("docker.container", ObservationSourceStatus.Failed,
            [new("docker.container", "failed", true)]);
        var partial = ObservationSummary.Create(now, [missing, new("docker.volume", ObservationSourceStatus.Succeeded, [])]);
        mock.Next = Task.FromResult(new DockerInventorySnapshot(
            new(partial, [new("docker.engine", "volume", "native", "rev",
                new(EngineResourceKind.Volume, "data", "", [], false), [])]),
            new(ObservationSummary.Create(now, [missing]), [])));
        await model.RefreshAsync();
        if (model.Resources.Single().Detail != "docker.native.unknown_consumers" ||
            model.ProjectStatus != "docker.native.unavailable") throw new Exception("Missing container inventory treated as unused");
        mock.Next = Task.FromResult(Empty());
        await model.RefreshAsync();
        if (model.ResourceStatus != "docker.native.empty" || model.ProjectStatus != "docker.native.empty")
            throw new Exception("Complete empty inventory not recognized");
        mock.Next = Task.FromException<DockerInventorySnapshot>(new UnauthorizedAccessException());
        await model.RefreshAsync();
        if (model.ResourceStatus != "docker.native.unavailable" || model.ProjectStatus != "docker.native.unavailable")
            throw new Exception("Denied read appeared empty");
        var switching = new TaskCompletionSource<DockerInventorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.Next = switching.Task;
        var response = model.RefreshAsync();
        model.Retire();
        switching.SetResult(Sample());
        await response;
        var calls = mock.Calls;
        await model.RefreshAsync();
        if (model.Resources.Count + model.Projects.Count != 0 || mock.Calls != calls)
            throw new Exception("Closed inventory accepted late data or contacted a replacement connection");
        Console.WriteLine("PASS Docker native inventory partial, missing source, empty, denied, late and retired states.");
    }

    private static DockerInventorySnapshot Empty()
    {
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow,
            [new("docker.container", ObservationSourceStatus.Succeeded, [])]);
        return new(new(summary, []), new(summary, []));
    }

    private static DockerInventorySnapshot Sample()
    {
        var projects = Empty().Projects.Summary;
        var summary = ObservationSummary.Create(projects.ObservedAtUtc,
            [.. projects.Sources, new("docker.volume", ObservationSourceStatus.Failed, [new("docker.volume", "failed", true)])]);
        return new(new(summary, [new("docker.engine", "one", "native", "rev",
            new(EngineResourceKind.Container, "api", "exited", [], true), [])]),
            new(projects, [new("docker.compose", "two", "native", "rev",
                new("team", [new("one", "api", "exited")], false, ["authorized_source"]), [])]));
    }

    private static DockerInventorySnapshot Complete()
    {
        var summary = Empty().Projects.Summary;
        return new(new(summary, [new("docker.engine", "alpha", "native", "a",
            new(EngineResourceKind.Container, "worker", "running", [], true), []),
            new("docker.engine", "beta", "native", "b", new(EngineResourceKind.Container, "web", "running", [], true), [])]),
            new(summary, [new("docker.compose", "first", "native", "rev1",
                new("one", [new("alpha", "worker", "running")], false, ["authorized_source"]), []),
                new("docker.compose", "second", "native", "rev2",
                new("two", [new("beta", "web", "running")], false, ["authorized_source"]), [])]));
    }

    private static async Task CheckReviewAsync()
    {
        var sdk = DispatchProxy.Create<IServerDockerResources, Inventory>();
        var mock = (Inventory)(object)sdk;
        var model = new DockerNativeInventoryViewModel(sdk, new DockerText(k => k == "docker.review.impact" ? "{0} {1} {2} {3} {4}" : k));
        mock.Next = Task.FromResult(Complete());
        await model.RefreshAsync();
        model.SelectedProject = model.Projects[0];
        model.OpenSourceCommand.Execute(null);
        model.SourceRoot = "/srv/team";
        model.ComposeFiles = "base.yml\r\nsecond.yml";
        model.EnvironmentFiles = "TOKEN=secret";
        await model.ReviewAsync();
        if (mock.Selection != null || model.ReviewStatus != "docker.review.invalid")
            throw new Exception("Environment value sent as a path");
        model.EnvironmentFiles = "selected.env";
        model.Profiles = "web";
        var source = new ComposeSourceReference("opaque", new string('A', 64), DateTimeOffset.UtcNow.AddMinutes(5));
        var result = new ComposePreview("review", DateTimeOffset.UtcNow.AddMinutes(1), source.SourceRevision,
            [new("worker", "possible_replacement", 1, 2, 3)], []);
        var pending = new TaskCompletionSource<ComposeSourceReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.Source = pending.Task;
        var selecting = model.ReviewAsync();
        model.Profiles = "batch";
        pending.SetResult(source);
        await selecting;
        if (mock.Review != null || model.Impacts.Count != 0) throw new Exception("Superseded selection reached review");
        mock.Source = Task.FromResult(source);
        mock.Response = Task.FromResult(result);
        await model.ReviewAsync();
        if (mock.Selection?.Selection is not { Files: ["base.yml", "second.yml"], EnvironmentFiles: ["selected.env"], Profiles: ["batch"] } ||
            mock.Review != new ReviewComposeSource(new("first", "rev1"), "opaque") ||
            model.Impacts.Single() != "worker docker.review.possible_replacement 1 2 3")
            throw new Exception("Review lost file order, target binding or service impact");
        model.ExpireReview(result.ExpiresAt!.Value);
        if (model.ReviewStatus != "docker.review.stale" || model.Impacts.Count != 0 ||
            model.SourceRoot != "/srv/team") throw new Exception("Expired review still visible or draft lost");
        await model.ReviewAsync();
        if (model.Impacts.Count != 1) throw new Exception("Explicit fresh review unavailable");
        model.ComposeFiles = "new.yml";
        if (model.Impacts.Count != 0) throw new Exception("Edited draft retained review");
        mock.Response = Task.FromResult(result with { SourceRevision = new string('B', 64) });
        await model.ReviewAsync();
        if (model.ReviewStatus != "docker.review.stale" || model.Impacts.Count != 0 || model.ComposeFiles != "new.yml")
            throw new Exception("Conflict accepted or discarded local inputs");
        mock.Response = Task.FromResult(new ComposePreview(null, null, source.SourceRevision, [], ["variable_missing"]));
        await model.ReviewAsync();
        if (model.ReviewStatus != "docker.review.variables") throw new Exception("Missing variable hidden");
        var late = new TaskCompletionSource<ComposePreview>(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.Response = late.Task;
        var previous = model.ReviewAsync();
        model.CloseSourceCommand.Execute(null);
        model.SelectedProject = model.Projects[1];
        model.OpenSourceCommand.Execute(null);
        late.SetResult(result);
        await previous;
        if (model.ProjectName != "two" || model.SourceRoot != "" || model.EnvironmentFiles != "" ||
            model.Impacts.Count != 0 || model.ReviewStatus != "") throw new Exception("Review crossed project boundary");
        model.SourceRoot = "/srv/other";
        model.ComposeFiles = "app.yml";
        mock.Source = Task.FromResult(source with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        mock.Review = null;
        await model.ReviewAsync();
        if (mock.Review != null || model.ReviewStatus != "docker.review.stale") throw new Exception("Expired reference submitted");
        mock.Source = Task.FromResult(source);
        mock.Response = Task.FromResult(result);
        await model.ReviewAsync();
        await model.DeployAsync();
        if (!model.ShowConfirmation || mock.Writes != 0) throw new Exception("Missing explicit confirmation");
        model.Confirmed = true;
        model.Profiles = "changed";
        if (model.Confirmed || model.ShowConfirmation) throw new Exception("Confirmation survived edits");
        await model.ReviewAsync();
        model.Confirmed = true;
        await model.DeployAsync();
        model.CloseSourceCommand.Execute(null);
        await model.RefreshAsync();
        await model.DeployAsync();
        if (mock.Writes != 1 || mock.Request?.Intent != new ComposeDeployIntent(mock.Review!.Target, "opaque", "review") ||
            !model.OperationStatus.Contains("docker.dispatch.unknown") || !model.RecoverCommand.CanExecute(null))
            throw new Exception("Lost response did not retain the original operation");
        await model.RecoverAsync();
        if (!model.OperationStatus.Contains("docker.dispatch.verified") || mock.Writes != 1 || model.RecoverCommand.CanExecute(null))
            throw new Exception("Recovery dispatched a write or lost receipt");
        model.Retire();
        if (model.SourceRoot.Length != 0 || model.Editing) throw new Exception("Closed session retained a source draft");
        var reopened = new DockerNativeInventoryViewModel(sdk, new DockerText(k => k));
        await reopened.RefreshAsync();
        if (reopened.HasOperation || reopened.ReceiptId.Length != 0) throw new Exception("Receipt leaked across windows");
        var id = mock.Request.OperationId;
        var before = mock.Queries;
        foreach (var invalid in new[] { "", "invalid", Guid.Empty.ToString(), id.ToString("N"), id + "x" })
        {
            reopened.ReceiptId = invalid;
            await reopened.LookupAsync();
        }
        if (mock.Queries != before) throw new Exception("Malformed lookup reached transport");
        reopened.ReceiptId = Guid.NewGuid().ToString();
        await reopened.LookupAsync();
        if (!reopened.LookupEnabled || !reopened.OperationStatus.Contains("docker.dispatch.unknown"))
            throw new Exception("Unknown receipt disabled correction or showed success");
        reopened.ReceiptId = id.ToString();
        mock.Phase = ComposePhase.CompletionRecorded;
        await reopened.LookupAsync();
        reopened.SelectedProject = reopened.Projects[0];
        if (!reopened.ShowRecovery || reopened.ShowLookup || reopened.OpenSourceCommand.CanExecute(null) ||
            reopened.OperationStatus.Contains("docker.dispatch.verified"))
            throw new Exception("Unverified completion permitted redeployment");
        mock.Phase = ComposePhase.Verified;
        await reopened.RecoverAsync();
        if (!reopened.OperationStatus.Contains("docker.dispatch.verified") || mock.Writes != 1 || mock.Queries != before + 3)
            throw new Exception("Cross-window receipt did not resolve with GET only");
        var delayed = new TaskCompletionSource<ComposeReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.Delayed = delayed.Task;
        reopened.ReceiptId = id.ToString();
        var lookup = reopened.LookupAsync();
        reopened.Retire();
        delayed.SetResult(new(id, ComposePhase.Verified, DateTimeOffset.UtcNow));
        await lookup;
        if (reopened.HasOperation || reopened.ReceiptId.Length != 0 || reopened.ShowLookup)
            throw new Exception("Retired window displayed a late receipt");
        Console.WriteLine("PASS Docker Compose receipt lookup, invalid IDs, unresolved operation and late reply.");
        Console.WriteLine("PASS Docker Compose draft edits, selected input order, stale evidence, missing inputs and project isolation.");
    }

    public class Inventory : DispatchProxy
    {
        internal int Calls;
        internal Task<ComposeSourceReference> Source = null!;
        internal Task<ComposePreview> Response = null!;
        internal SelectComposeSource? Selection;
        internal ReviewComposeSource? Review;
        internal ApplyReviewedCompose? Request;
        internal int Writes;
        internal int Queries;
        internal ComposePhase Phase = ComposePhase.Verified;
        internal Task<ComposeReceipt>? Delayed;
        internal Task<DockerInventorySnapshot> Next = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(IServerDockerResources.ApplyReviewedComposeAsync))
            {
                Writes++;
                Request = (ApplyReviewedCompose)args![0]!;
                return Task.FromException<ComposeReceipt>(new IOException("lost"));
            }
            if (method?.Name == nameof(IServerDockerResources.GetReviewedComposeOperationAsync))
            {
                Queries++;
                if (Request?.OperationId != (Guid)args![0]!) throw new Exception("Wrong receipt");
                return Delayed ?? Task.FromResult(new ComposeReceipt(Request.OperationId, Phase, DateTimeOffset.UtcNow));
            }
            if (method?.Name == nameof(IServerDockerResources.SelectComposeSourceAsync))
            {
                Selection = (SelectComposeSource)args![0]!;
                return Source;
            }
            if (method?.Name == nameof(IServerDockerResources.ReviewComposeSourceAsync))
            {
                Review = (ReviewComposeSource)args![0]!;
                return Response;
            }
            if (method?.Name != nameof(IServerDockerResources.ObserveInventoryAsync)) throw new NotSupportedException();
            Calls++;
            return Next;
        }
    }
}
