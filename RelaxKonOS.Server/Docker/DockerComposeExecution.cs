using System.Diagnostics;
using System.Reflection;
using RelaxKonOS.Server.Storage;
using System.Runtime.Loader;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>One bounded collectible generation, shared by request and durable operation scopes.</summary>
internal sealed class DockerComposeExecution
{
    internal const string AssemblyFile = "RelaxKonOS.ServerModule.Docker.dll";
    internal const string EntryType = "RelaxKonOS.ServerModule.Docker.DockerComposeExecutor";
    internal const string EngineControlEntryType = "RelaxKonOS.ServerModule.Docker.DockerEngineControlExecution";
    internal const string ImageMirrorEntryType = "RelaxKonOS.ServerModule.Docker.DockerImageMirrorExecution";
    internal const string ProxyProjectionEntryType = "RelaxKonOS.ServerModule.Docker.DockerProxyProjection";
    internal const string StackOutcomeEntryType = "RelaxKonOS.ServerModule.Docker.DockerStackOutcomePolicy";
    internal static DockerComposeExecution Shared { get; } = new(TimeSpan.FromSeconds(30));
    internal static bool BundledAvailable => File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "Docker", AssemblyFile));
    private const int MaximumGenerations = 4;
    private readonly object _gate = new();
    private readonly List<WeakReference> _generations = [];
    private readonly TimeSpan _idleDelay;
    private readonly Func<string> _resolveEntry;
    private readonly Timer _timer;
    private Generation? _current;
    private int _active;
    private long _lastRelease;
    private bool _recoveryRequired;

    internal DockerComposeExecution(TimeSpan idleDelay, Func<string>? resolveEntry = null)
    {
        this._idleDelay = idleDelay;
        this._resolveEntry = resolveEntry ?? ResolveBundledPath;
        if (ExecutionContext.IsFlowSuppressed()) _timer = CreateTimer();
        else
        {
            using var flow = ExecutionContext.SuppressFlow();
            _timer = CreateTimer();
        }
    }

    private Timer CreateTimer() => new(_ => ReleaseIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    internal WeakReference? CurrentCode { get { lock (_gate) return _current?.Code; } }

    internal Lease<IDockerComposeService> Acquire(string dataDirectory) => Acquire<IDockerComposeService>(EntryType,
        new DockerComposeExecutionContext(dataDirectory, OperatingSystem.IsLinux() ? LinuxEngineLease.NativeDirectory : null));

    internal Lease<T> Acquire<T>(string entryType, object? argument = null) where T : class
    {
        lock (_gate)
        {
            if (_recoveryRequired) throw new DockerComposeCleanupException();
            _current ??= Load();
            try
            {
                var type = _current.Assembly.GetType(entryType, throwOnError: true)!;
                var executor = (T)(argument is null ? Activator.CreateInstance(type) : Activator.CreateInstance(type, argument))!;
                _active++;
                return new Lease<T>(this, executor);
            }
            catch (Exception)
            {
                if (_active == 0) ScheduleRelease();
                throw new InvalidDataException("Docker Compose execution could not be activated.");
            }
        }
    }

    private Generation Load()
    {
        _generations.RemoveAll(reference => !reference.IsAlive);
        if (_generations.Count >= MaximumGenerations)
            throw new InvalidDataException("Docker Compose execution code collection is pending.");
        var path = _resolveEntry();

        var context = new ExecutionLoadContext();
        var code = new WeakReference(context);
        _generations.Add(code);
        try
        {
            var assembly = ReadAssembly(context, path);
            return new Generation(context, assembly, code);
        }
        catch (Exception)
        {
            context.Unload();
            throw new InvalidDataException("Docker Compose execution could not be loaded.");
        }
    }

    internal static void ValidateEntryPoints(string path)
    {
        var context = new ExecutionLoadContext();
        try { _ = ReadAssembly(context, path); }
        finally { context.Unload(); }
    }

    private static Assembly ReadAssembly(ExecutionLoadContext context, string path)
    {
        using var stream = File.OpenRead(path);
        var assembly = context.LoadFromStream(stream);
        RequireEntry<IDockerComposeService>(EntryType, typeof(DockerComposeExecutionContext));
        RequireEntry<IDockerEngineControlService>(EngineControlEntryType, typeof(IDockerEngineControlHost));
        RequireEntry<IDockerImageMirrorExecution>(ImageMirrorEntryType);
        RequireEntry<IDockerProxyProjection>(ProxyProjectionEntryType);
        RequireEntry<IDockerStackOutcomePolicy>(StackOutcomeEntryType);
        return assembly;

        void RequireEntry<T>(string name, params Type[] arguments)
        {
            var entry = assembly.GetType(name);
            if (entry is null || entry.IsAbstract || !typeof(T).IsAssignableFrom(entry) || entry.GetConstructor(arguments) is null)
                throw new InvalidDataException("Docker execution assembly does not implement the required module entry points.");
        }
    }

    private static string ResolveBundledPath()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Modules", "Docker");
        var path = Path.Combine(directory, AssemblyFile);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Bundled Docker Compose execution assembly is missing or linked.");
        return path;
    }

    private void ScheduleRelease()
    {
        _lastRelease = Stopwatch.GetTimestamp();
        _timer.Change(_idleDelay, Timeout.InfiniteTimeSpan);
    }

    private void ReleaseIdle()
    {
        lock (_gate)
        {
            if (_active != 0 || _current is null || _recoveryRequired) return;
            var remaining = _idleDelay - Stopwatch.GetElapsedTime(_lastRelease);
            if (remaining > TimeSpan.Zero)
            {
                _timer.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
            _generations.RemoveAll(reference => !reference.IsAlive);
            // Retain a usable generation if older contexts have not been collected yet.
            if (_generations.Count >= MaximumGenerations)
            {
                _timer.Change(_idleDelay, Timeout.InfiniteTimeSpan);
                return;
            }
            var idle = _current;
            _current = null;
            idle.Context.Unload();
        }
    }

    internal sealed class Lease<T>(DockerComposeExecution owner, T executor) : IDisposable where T : class
    {
        private T? _executor = executor;
        internal T Executor => _executor ?? throw new ObjectDisposedException(nameof(Lease<T>));

        internal void RequireRecovery()
        {
            lock (owner._gate) owner._recoveryRequired = true;
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                if (_executor is null) return;
                _executor = null;
                if (--owner._active == 0 && !owner._recoveryRequired) owner.ScheduleRelease();
            }
        }
    }

    private sealed record Generation(ExecutionLoadContext Context, Assembly Assembly, WeakReference Code);

    private sealed class ExecutionLoadContext() : AssemblyLoadContext($"docker-compose:{Guid.NewGuid():N}", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is "RelaxKonOS.Server" || name.Name?.StartsWith("RelaxKonOS.ServerModule.", StringComparison.Ordinal) == true
                && name.Name != "RelaxKonOS.ServerModule.Docker.Contracts")
                throw new InvalidDataException("Docker Compose execution cannot depend on Host or another implementation.");
            return null;
        }
    }
}
