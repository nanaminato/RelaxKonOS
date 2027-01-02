using RelaxKonOS.Server.Storage;
using RelaxKonOS.ServerModule.Abstractions;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Git;

/// <summary>
/// Creates the Git module's object graph on first business use. Everything the module owns is created
/// here and disposed when the residency coordinator releases it: the CLI wrapper, the repository service
/// with its per-repository write locks and the build ledger with its in-memory operations.
/// CLI, build and repository implementations share one collectible execution assembly.
/// Configuration and repository data on disk are untouched by a release.
/// </summary>
internal sealed class GitModuleRuntimeFactory(Func<string>? resolveEntry = null) : IServerModuleRuntimeFactory
{
    public string ModuleId => RelaxKonOS.Server.Startup.ServerModules.GitId;

    private readonly List<WeakReference> _code = [];
    internal WeakReference? LastCodeReference { get; private set; }

    public ValueTask<IServerModuleRuntime> CreateAsync(IServiceProvider services, ServerModuleContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _code.RemoveAll(reference => !reference.IsAlive);
        // Natural GC may lag a release. Bound pending generations without forcing a process-wide GC.
        if (_code.Count >= 4) throw new InvalidOperationException("Git execution code collection is pending; host recovery may be required.");
        var entry = resolveEntry is null ? CollectibleGitExecution.ResolveBundledPath() : resolveEntry();
        var runtime = new GitModuleRuntime(services, context, entry);
        LastCodeReference = runtime.CodeReference;
        _code.Add(runtime.CodeReference);
        return ValueTask.FromResult<IServerModuleRuntime>(runtime);
    }
}

internal sealed class GitModuleRuntime : IServerModuleRuntime
{
    private readonly string _moduleId = RelaxKonOS.Server.Startup.ServerModules.GitId;
    private readonly CollectibleGitExecution _execution;
    internal WeakReference CodeReference => _execution.CodeReference;

    internal GitModuleRuntime(IServiceProvider root, ServerModuleContext context, string entry)
    {
        var work = new ModuleWorkLeaseSource(root.GetRequiredService<ModuleResidencyCoordinator>(), this);
        _execution = new CollectibleGitExecution(entry, new GitExecutionContext(context.ContentRootPath, root.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
            root.GetRequiredService<GitBuildOptions>(), new GitBuildWorkLeaseSource(work),
            OperatingSystem.IsLinux() ? LinuxEngineLease.NativeDirectory : null, root.GetRequiredService<ILoggerFactory>(),
            new Lazy<IGitCredentialStore>(() => root.GetRequiredService<IGitCredentialStore>())),
            new Lazy<IGitRepositoryHost>(() => root.GetRequiredService<IGitRepositoryHost>()));
    }

    public string ModuleId => _moduleId;

    public object Resolve(Type serviceType) => serviceType == typeof(IGitBuildService) ? _execution.Module.Builds
        : serviceType == typeof(IGitRepositoryService) ? _execution.Module.Repositories
        : serviceType == typeof(IHostGitCli) ? _execution.Module.Cli
        : throw new InvalidOperationException("Unsupported Git module service contract.");

    public ValueTask<ModuleUnloadBlocker?> CanUnloadAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(_execution.Module.UnloadBlocker is { } reason ? new ModuleUnloadBlocker(reason) : null);

    public async ValueTask DisposeAsync()
    {
        await _execution.DisposeAsync().ConfigureAwait(false);
    }
}

// Git execution acquires this host port after the replay check and before
// persisting a queued build. Cancellation alone does not release either lease.
internal sealed class GitBuildWorkLeaseSource(IModuleWorkLeaseSource source) : IModuleWorkLeaseSource
{
    public IModuleWorkLease Acquire()
    {
        var permit = LocalEngineWrites.TryBuild() ?? throw new GitBuildProblem("git-build.busy");
        try { return new BuildLease(source.Acquire(), permit); }
        catch { permit.Dispose(); throw; }
    }

    private sealed class BuildLease(IModuleWorkLease work, IDisposable permit) : IModuleWorkLease
    {
        public CancellationToken Stopping => work.Stopping;
        public void RequireRecovery() => work.RequireRecovery();

        public void Dispose()
        {
            try { work.Dispose(); }
            finally { permit.Dispose(); }
        }
    }
}
