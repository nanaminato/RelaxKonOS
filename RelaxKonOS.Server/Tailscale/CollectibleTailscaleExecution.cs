using System.Reflection;
using System.Runtime.Loader;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.Server.Tailscale;

internal sealed class CollectibleTailscaleExecution : IDisposable
{
    internal const string AssemblyFile = "RelaxKonOS.ServerModule.Tailscale.dll";
    internal const string EntryType = "RelaxKonOS.ServerModule.Tailscale.TailscaleExecution";
    private AssemblyLoadContext? _context;
    private ITailscaleExecution? _module;
    internal ITailscaleExecution Module => _module ?? throw new ObjectDisposedException(nameof(CollectibleTailscaleExecution));

    internal CollectibleTailscaleExecution() : this(ResolveBundledPath()) { }

    private static string ResolveBundledPath()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Modules", "Tailscale");
        var path = Path.Combine(directory, AssemblyFile);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Bundled Tailscale execution assembly is missing or linked.");
        return path;
    }

    internal CollectibleTailscaleExecution(string path)
    {
        var context = new ExecutionLoadContext();
        try
        {
            var entry = ReadEntryType(context, path);
            _module = (ITailscaleExecution)Activator.CreateInstance(entry)!;
            _context = context;
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    internal static void VerifyStagedExecution(string path)
    {
        var context = new ExecutionLoadContext();
        try { ReadEntryType(context, path); }
        catch { throw new InvalidDataException("Tailscale execution entry does not match its host contract."); }
        finally { context.Unload(); }
    }

    private static Type ReadEntryType(ExecutionLoadContext context, string path)
    {
        using var stream = File.OpenRead(path);
        var entry = context.LoadFromStream(stream).GetType(EntryType, throwOnError: true)!;
        if (entry.IsAbstract || !typeof(ITailscaleExecution).IsAssignableFrom(entry)
            || entry.GetConstructor(Type.EmptyTypes) is null)
            throw new InvalidDataException("Tailscale execution entry does not match its host contract.");
        return entry;
    }

    public void Dispose()
    {
        _module = null;
        Interlocked.Exchange(ref _context, null)?.Unload();
    }

    private sealed class ExecutionLoadContext() : AssemblyLoadContext("tailscale-execution", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == "RelaxKonOS.Server")
                throw new InvalidDataException("Tailscale execution cannot depend on Server implementation.");
            return null;
        }
    }
}
