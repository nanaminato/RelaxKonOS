using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using RelaxKonOS.Server.WebsitePublishing;
using RelaxKonOS.ServerModule.WebServer.Contracts;

namespace RelaxKonOS.Server.WebServer;

/// <summary>One bounded collectible generation, shared by request and durable operation scopes.</summary>
internal sealed class WebServerExecutionCode
{
    internal const string AssemblyFile = "RelaxKonOS.ServerModule.WebServer.dll";
    internal const string EntryType = "RelaxKonOS.ServerModule.WebServer.WebsitePublicationExecutor";
    internal static WebServerExecutionCode Shared { get; } = new(TimeSpan.FromSeconds(30));
    private const int MaximumGenerations = 4;
    private readonly object _gate = new();
    private readonly List<WeakReference> _generations = [];
    private readonly TimeSpan _idleDelay;
    private readonly Func<string> _resolvePath;
    private readonly Timer _timer;
    private Generation? _current;
    private int _active;
    private long _lastRelease;

    internal WebServerExecutionCode(TimeSpan idleDelay, Func<string>? resolvePath = null)
    {
        this._idleDelay = idleDelay;
        this._resolvePath = resolvePath ?? ResolveBundledPath;
        if (ExecutionContext.IsFlowSuppressed()) _timer = CreateTimer();
        else
        {
            using var flow = ExecutionContext.SuppressFlow();
            _timer = CreateTimer();
        }
    }

    private Timer CreateTimer() => new(_ => ReleaseIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    internal WeakReference? CurrentCode { get { lock (_gate) return _current?.Code; } }

    internal Lease<T> Acquire<T>(string executorType, object ports) where T : class
    {
        lock (_gate)
        {
            _current ??= Load();
            try
            {
                var type = _current.Assembly.GetType(executorType, throwOnError: true)!;
                var executor = (T)Activator.CreateInstance(type, ports)!;
                _active++;
                return new Lease<T>(this, executor);
            }
            catch (Exception)
            {
                if (_active == 0) ScheduleRelease();
                throw new InvalidDataException("WebServer execution could not be activated.");
            }
        }
    }

    private Generation Load()
    {
        _generations.RemoveAll(reference => !reference.IsAlive);
        if (_generations.Count >= MaximumGenerations)
            throw new InvalidDataException("WebServer execution code collection is pending.");
        var path = _resolvePath();

        var context = new ExecutionLoadContext();
        var code = new WeakReference(context);
        _generations.Add(code);
        try
        {
            return new Generation(context, ReadAssembly(context, path), code);
        }
        catch (Exception)
        {
            context.Unload();
            throw new InvalidDataException("WebServer execution could not be loaded.");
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
        Require<IWebsitePublicationExecutor, IWebsitePublicationPorts>(EntryType);
        Require<INginxIntegrationExecutor, INginxIntegrationPorts>("RelaxKonOS.ServerModule.WebServer.NginxIntegrationExecutor");
        Require<INginxReloadExecutor, INginxReloadPorts>("RelaxKonOS.ServerModule.WebServer.NginxReloadExecutor");
        Require<INginxWebRootExecutor, INginxWebRootPorts>("RelaxKonOS.ServerModule.WebServer.NginxWebRootExecutor");
        Require<INginxLifecycleExecutor, INginxLifecyclePorts>("RelaxKonOS.ServerModule.WebServer.NginxLifecycleExecutor");
        return assembly;

        void Require<TExecutor, TPorts>(string name)
        {
            var entry = assembly.GetType(name);
            if (entry is null || entry.IsAbstract || !typeof(TExecutor).IsAssignableFrom(entry) || entry.GetConstructor([typeof(TPorts)]) is null)
                throw new InvalidDataException("WebServer execution assembly does not implement the required module entry points.");
        }
    }

    private static string ResolveBundledPath()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Modules", "WebServer");
        var path = Path.Combine(directory, AssemblyFile);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Bundled WebServer execution assembly is missing or linked.");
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
            if (_active != 0 || _current is null) return;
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

    internal sealed class Lease<T>(WebServerExecutionCode owner, T executor) : IDisposable where T : class
    {
        private T? _executor = executor;
        internal T Executor => _executor ?? throw new ObjectDisposedException(nameof(Lease<T>));

        public void Dispose()
        {
            lock (owner._gate)
            {
                if (_executor is null) return;
                _executor = null;
                if (--owner._active == 0) owner.ScheduleRelease();
            }
        }
    }

    private sealed record Generation(ExecutionLoadContext Context, Assembly Assembly, WeakReference Code);

    private sealed class ExecutionLoadContext() : AssemblyLoadContext($"webserver-execution:{Guid.NewGuid():N}", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is "RelaxKonOS.Server" || name.Name?.StartsWith("RelaxKonOS.ServerModule.", StringComparison.Ordinal) == true
                && name.Name != "RelaxKonOS.ServerModule.WebServer.Contracts")
                throw new InvalidDataException("WebServer execution cannot depend on Host or another implementation.");
            return null;
        }
    }
}
