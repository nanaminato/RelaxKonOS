using Microsoft.Extensions.Options;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>The request or operation scope owns the bundled executor through actual work and response cleanup.</summary>
public sealed class DockerComposeService : IDockerComposeService, IDisposable
{
    private readonly string _directory;
    private readonly DockerComposeExecution.Lease<IDockerComposeService> _lease;

    public DockerComposeService(IHostEnvironment environment, IOptions<DockerComposeOptions> options)
        : this(environment, options, DockerComposeExecution.Shared) { }

    internal DockerComposeService(IHostEnvironment environment, IOptions<DockerComposeOptions> options, DockerComposeExecution execution)
        : this(DockerComposePaths.ResolveDataDirectory(environment, options.Value.DataDirectory), execution) { }

    internal DockerComposeService(string dataDirectory, DockerComposeExecution execution)
    {
        _directory = dataDirectory;
        _lease = execution.Acquire(dataDirectory);
    }

    public Task<IReadOnlyList<DockerStackDto>> ListAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(executor => executor.ListAsync(cancellationToken), cancellationToken);

    public Task<DockerStackPreviewDto> PreviewAsync(DockerStackDefinitionDto definition, CancellationToken cancellationToken = default) =>
        InvokeAsync(executor => executor.PreviewAsync(definition, cancellationToken), cancellationToken);

    public Task<DockerStackPreviewDto> PreviewManagedAsync(ManagedComposePlan plan, CancellationToken cancellationToken = default) =>
        InvokeAsync(executor => executor.PreviewManagedAsync(plan, cancellationToken), cancellationToken);

    public Task<DockerStackMutationResult> DeployManagedAsync(ManagedComposePlan plan,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> environment, CancellationToken cancellationToken = default) =>
        WriteAsync(executor => executor.DeployManagedAsync(plan, environment, cancellationToken), cancellationToken);

    public Task<DockerStackDefinitionDto?> GetDefinitionAsync(string name, CancellationToken cancellationToken = default) =>
        InvokeAsync(executor => executor.GetDefinitionAsync(name, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<DockerStackServiceDto>> ListServicesAsync(string name, CancellationToken cancellationToken = default) =>
        InvokeAsync(executor => executor.ListServicesAsync(name, cancellationToken), cancellationToken);

    public Task<DockerStackMutationResult> DeployAsync(DockerStackDeployRequest request, CancellationToken cancellationToken = default) =>
        WriteAsync(executor => executor.DeployAsync(request, cancellationToken), cancellationToken);

    public Task<DockerProjectImpact> InspectActionAsync(string name, CancellationToken cancellationToken = default) =>
        InvokeAsync(executor => executor.InspectActionAsync(name, cancellationToken), cancellationToken);

    public Task<DockerProjectImpact> InspectDiscardAsync(string name, CancellationToken cancellationToken = default) =>
        InspectSourceAsync(name, null, cancellationToken);

    internal string SourceDirectory => _directory;

    internal Task<DockerProjectImpact> InspectSourceAsync(string name, string? approval, CancellationToken ct,
        Func<bool>? beforeRemoval = null) =>
        ComposeSourceRemoval.ReviewAsync(_directory, name,
            token => InvokeAsync(executor => executor.InspectDiscardAsync(name, token), token), ct, approval, beforeRemoval);

    public async Task<DockerStackMutationResult> ApplyActionAsync(string name, DockerStackOperationKind action, string expectedRevision, CancellationToken cancellationToken = default)
    {
        if (action != DockerStackOperationKind.Discard)
            return await WriteAsync(executor => executor.ApplyActionAsync(name, action, expectedRevision, cancellationToken), cancellationToken);
        if (!DockerStackValidation.IsValidReference(expectedRevision)) throw new DockerStackException(DockerStackProblem.DefinitionChanged);
        await InspectSourceAsync(name, expectedRevision, cancellationToken);
        return new(true, string.Empty, []);
    }

    private async Task<DockerStackMutationResult> WriteAsync(Func<IDockerComposeService, Task<DockerStackMutationResult>> execute, CancellationToken ct)
    {
        // Also cover direct invocations without a queued operation. A queued
        // operation keeps its outer permit through reconciliation.
        using var admission = LocalEngineWrites.TryChange() ?? throw new DockerStackException(DockerStackProblem.OperationConflict);
        return await InvokeAsync(execute, ct);
    }

    private async Task<T> InvokeAsync<T>(Func<IDockerComposeService, Task<T>> execute, CancellationToken ct)
    {
        try { return await execute(_lease.Executor); }
        catch (DockerComposeCleanupException)
        {
            _lease.RequireRecovery();
            throw new DockerComposeCleanupException();
        }
        catch (DockerStackException error) { throw new DockerStackException(error.ProblemCode, error.StatusCode); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        // Even a framework exception can retain collectible stack frames. Copy only the outcome.
        catch (Exception) { throw new InvalidOperationException("Docker Compose execution failed."); }
    }

    public void Dispose() => _lease.Dispose();
}
