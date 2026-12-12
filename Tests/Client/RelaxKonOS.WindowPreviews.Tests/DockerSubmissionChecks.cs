using RelaxKonOS.App.Docker;
using RelaxKonOS.AppSDK;
using System.Reflection;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Protocol.Docker;

internal static class DockerSubmissionChecks
{
    public static void Run()
    {
        var client = DispatchProxy.Create<IRemoteDockerClient, DockerSubmissionStub>();
        var stub = (DockerSubmissionStub)(object)client;
        var vm = new DockerManagerViewModel(client, new DockerText(RelaxKonOS.Client.Localization.LocalizedText.Get)) { IsDockerAvailable = true, StackName = "draft", ComposeYaml = "services: {}" };
        var submitting = vm.TryDeployStackAsync();
        Check(!submitting.IsCompleted && vm.IsLoading, "Editor waits for a durable submission receipt.");
        Check(!vm.TryDeployStackAsync().GetAwaiter().GetResult() && stub.Submissions == 1, "Duplicate submission is blocked.");
        Check(stub.Request!.Definition.Name == "draft" && stub.Request.Definition.ComposeYaml == "services: {}", "Submission uses the frozen draft and preview version.");
        stub.Pending.SetException(new DockerStackRequestException("docker.test_refused"));
        Check(!submitting.GetAwaiter().GetResult() && !vm.IsLoading, "Rejected submission keeps the editor open and unlocks recovery.");
        Check(vm.StackName == "draft" && vm.ComposeYaml == "services: {}", "Rejection preserves the draft.");
        stub.Pending = new();
        submitting = vm.TryDeployStackAsync();
        stub.Pending.SetResult(new(Guid.NewGuid(), "draft", DockerStackOperationKind.Deploy,
            DockerStackOperationState.Succeeded, default, null, null, "test", DateTimeOffset.UtcNow,
            null, DateTimeOffset.UtcNow, false, []));
        Check(submitting.GetAwaiter().GetResult(), "A receipt permits closing the editor.");
        var actions = new DockerManagerViewModel(client, vm.Labels)
        {
            IsDockerAvailable = true,
            SelectedContainer = new("first", "app", "image", "running", "ok"),
            SelectedStack = new("first", "running", "", "")
        };
        var confirmation = new TaskCompletionSource<bool>();
        actions.RequestDeletionConfirmationAsync = _ => confirmation.Task;
        var deleting = actions.DeleteContainerCommand.ExecuteAsync(null);
        Check(!deleting.IsCompleted, "Container deletion waits for confirmation.");
        actions.SelectedContainer = new("replacement", "app", "image", "running", "ok");
        confirmation.SetResult(true);
        deleting.GetAwaiter().GetResult();
        Check(stub.ActionRequests == 0, "Confirmation cannot delete a replacement with the same container name.");
        confirmation = new();
        deleting = actions.DeleteStackCommand.ExecuteAsync(null);
        Check(!deleting.IsCompleted, "Stack deletion waits for confirmation.");
        actions.SelectedStack = new("another", "running", "", "");
        confirmation.SetResult(true);
        deleting.GetAwaiter().GetResult();
        Check(stub.ActionRequests == 0, "Confirmation cannot transfer to another Compose project.");
        Console.WriteLine("Docker submission and deletion target checks passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

public class DockerSubmissionStub : DispatchProxy
{
    public TaskCompletionSource<DockerStackOperationDto> Pending = new();
    public DockerStackDeployRequest? Request;
    public int Submissions;
    public int ActionRequests;
    public TaskCompletionSource<DockerOperationResult> CreateResult = new();
    public List<DockerContainerCreateRequest> Created = [];
    public TaskCompletionSource<DockerOperationResult> RenameResult = new();
    public List<(string Id, string Name)> Renames = [];

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name is "ApplyContainerActionAsync" or "ApplyStackActionAsync")
        {
            ActionRequests++;
            throw new InvalidOperationException("Unexpected Docker action.");
        }
        if (method.Name == "CreateContainerAsync")
        {
            Created.Add((DockerContainerCreateRequest)args![0]!);
            return CreateResult.Task;
        }
        if (method.Name == "UpdateContainerAsync")
        {
            Renames.Add(((string)args![0]!, ((DockerContainerUpdateRequest)args[1]!).Name));
            return RenameResult.Task;
        }
        if (method.Name == "PreviewStackAsync")
        {
            var definition = (DockerStackDefinitionDto)args![0]!;
            return Task.FromResult(new DockerStackPreviewDto(definition.Name, new string('a', 64), [], [], []));
        }
        if (method.Name == "DeployStackAsync")
        {
            Request = (DockerStackDeployRequest)args![0]!;
            Submissions++;
            return Pending.Task;
        }
        if (method.Name == "GetStatusAsync") return Task.FromResult(new DockerStatusDto(true, "", "test", "test", "test"));
        var type = method.ReturnType.GetGenericArguments().Single();
        object? value = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
            ? Array.CreateInstance(type.GetGenericArguments()[0], 0) : null;
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, [value]);
    }
}
