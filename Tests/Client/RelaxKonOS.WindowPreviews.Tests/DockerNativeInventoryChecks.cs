using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using RelaxKonOS.App.Docker;
using RelaxKonOS.App.Docker.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;

internal static class DockerNativeInventoryChecks
{
    internal static void Layout(ISystemLanguage language)
    {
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

    public class Inventory : DispatchProxy
    {
        internal int Calls;
        internal Task<DockerInventorySnapshot> Next = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IServerDockerResources.ObserveInventoryAsync)) throw new NotSupportedException();
            Calls++;
            return Next;
        }
    }
}
