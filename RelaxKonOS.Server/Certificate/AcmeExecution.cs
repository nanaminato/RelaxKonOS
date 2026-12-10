using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using RelaxKonOS.ServerModule.Certificates.Contracts;

namespace RelaxKonOS.Server.Certificate;

/// <summary>One bounded collectible generation, shared by request and durable operation scopes.</summary>
internal sealed class AcmeExecution
{
    internal const string AssemblyFile = "RelaxKonOS.ServerModule.Certificates.dll";
    internal const string EntryType = "RelaxKonOS.ServerModule.Certificates.AnvilAcmeExecutor";
    internal static IReadOnlyList<string> Dependencies { get; } = ["Certify.ACME.Anvil", "BouncyCastle.Cryptography", "Newtonsoft.Json"];
    internal static AcmeExecution Shared { get; } = new(TimeSpan.FromSeconds(30));
    private const int MaximumGenerations = 4;
    private readonly object _gate = new();
    private readonly List<WeakReference> _generations = [];
    private readonly TimeSpan _idleDelay;
    private readonly Func<string> _resolvePath;
    private readonly Timer _timer;
    private Generation? _current;
    private int _active;
    private long _lastRelease;

    internal AcmeExecution(TimeSpan idleDelay, Func<string>? resolvePath = null)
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

    internal Lease Acquire(AcmeExecutionPorts ports, ILogger logger)
    {
        lock (_gate)
        {
            _current ??= Load();
            try
            {
                var executor = (IAcmeService)Activator.CreateInstance(_current.Executor, ports, logger)!;
                _active++;
                return new Lease(this, executor);
            }
            catch (Exception)
            {
                if (_active == 0) ScheduleRelease();
                throw new InvalidDataException("Bundled ACME execution could not be activated.");
            }
        }
    }

    private Generation Load()
    {
        _generations.RemoveAll(reference => !reference.IsAlive);
        if (_generations.Count >= MaximumGenerations)
            throw new InvalidDataException("ACME execution code collection is pending.");
        var path = _resolvePath();
        var context = new ExecutionLoadContext(Path.GetDirectoryName(path)!);
        var code = new WeakReference(context);
        _generations.Add(code);
        try
        {
            var executor = ReadExecutor(context, path);
            return new Generation(context, executor, code);
        }
        catch (Exception)
        {
            context.Unload();
            throw new InvalidDataException("Bundled ACME execution could not be loaded.");
        }
    }

    internal static void ValidateEntryPoint(string path)
    {
        var context = new ExecutionLoadContext(Path.GetDirectoryName(path)!);
        try
        {
            _ = ReadExecutor(context, path);
            foreach (var name in Dependencies) _ = context.LoadFromAssemblyName(new AssemblyName(name));
        }
        finally { context.Unload(); }
    }

    private static Type ReadExecutor(ExecutionLoadContext context, string path)
    {
        using var stream = File.OpenRead(path);
        var entry = context.LoadFromStream(stream).GetType(EntryType);
        if (entry is null || entry.IsAbstract || !typeof(IAcmeService).IsAssignableFrom(entry)
            || !typeof(IAcmeRenewalInfoProvider).IsAssignableFrom(entry)
            || entry.GetConstructor([typeof(AcmeExecutionPorts), typeof(ILogger)]) is null)
            throw new InvalidDataException("ACME execution assembly does not implement the required module entry point.");
        return entry;
    }

    private static string ResolveBundledPath()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Modules", "Certificates");
        var path = Path.Combine(directory, AssemblyFile);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Bundled ACME execution assembly is missing or linked.");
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

    internal sealed class Lease(AcmeExecution owner, IAcmeService executor) : IDisposable
    {
        private IAcmeService? _executor = executor;
        internal IAcmeService Executor => _executor ?? throw new ObjectDisposedException(nameof(Lease));

        public void Dispose()
        {
            lock (owner._gate)
            {
                if (_executor is null) return;
                ((IDisposable)_executor).Dispose();
                _executor = null;
                if (--owner._active == 0) owner.ScheduleRelease();
            }
        }
    }

    private sealed record Generation(ExecutionLoadContext Context, Type Executor, WeakReference Code);

    private sealed class ExecutionLoadContext(string directory) : AssemblyLoadContext($"acme:{Guid.NewGuid():N}", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is "RelaxKonOS.Server" || name.Name?.StartsWith("RelaxKonOS.ServerModule.", StringComparison.Ordinal) == true
                && name.Name != "RelaxKonOS.ServerModule.Certificates.Contracts")
                throw new InvalidDataException("ACME execution cannot depend on Host or another implementation.");
            switch (name.Name)
            {
                // Json.NET queries TypeDescriptor for SDK resource types. Its framework caches must
                // share the SDK lifetime or they retain those types in the default context.
                case "System.ComponentModel.TypeConverter":
                    return LoadFromAssemblyPath(typeof(System.ComponentModel.TypeDescriptor).Assembly.Location);
                case { } dependencyName when Dependencies.Contains(dependencyName, StringComparer.Ordinal):
                {
                    var dependency = Path.Combine(directory, name.Name + ".dll");
                    if (!File.Exists(dependency) || (File.GetAttributes(dependency) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Bundled ACME dependency is missing or linked.");
                    using var stream = File.OpenRead(dependency);
                    return LoadFromStream(stream);
                }
                default:
                    return null;
            }
        }
    }
}
