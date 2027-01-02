using System.Reflection;
using System.Runtime.Loader;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Git;

/// <summary>Host wrapper holds code only for the active generation; no implementation Type is cached.</summary>
internal sealed class CollectibleGitExecution : IAsyncDisposable
{
    internal const string AssemblyFile = "RelaxKonOS.ServerModule.Git.dll";
    internal const string EntryType = "RelaxKonOS.ServerModule.Git.GitExecutionModule";
    private AssemblyLoadContext? _context;
    private IGitExecutionModule? _module;
    internal WeakReference CodeReference { get; }
    internal IGitExecutionModule Module => _module ?? throw new ObjectDisposedException(nameof(CollectibleGitExecution));
    internal static bool BundledAvailable => File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "Git", AssemblyFile));

    internal static string ResolveBundledPath()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Modules", "Git");
        var entry = Path.Combine(directory, AssemblyFile);
        if (!File.Exists(entry) || (File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Bundled Git execution assembly is missing or linked.");
        return entry;
    }

    internal CollectibleGitExecution(string entry, GitExecutionContext services, Lazy<IGitRepositoryHost> repositoryHost)
    {
        var context = new ExecutionLoadContext();
        CodeReference = new WeakReference(context);
        try
        {
            var type = ReadEntryType(context, entry);
            _module = (IGitExecutionModule)Activator.CreateInstance(type, services, repositoryHost)!;
            _context = context;
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    internal static void VerifyStagedExecution(string entry)
    {
        var context = new ExecutionLoadContext();
        try { ReadEntryType(context, entry); }
        catch { throw new InvalidDataException("Git execution entry does not match its host contract."); }
        finally { context.Unload(); }
    }

    private static Type ReadEntryType(ExecutionLoadContext context, string entry)
    {
        using var stream = File.OpenRead(entry);
        var type = context.LoadFromStream(stream).GetType(EntryType, throwOnError: true)!;
        // Older single-argument modules do not recheck authority at native dispatch.
        // Enforce the same exact entry contract at staging and every subsequent activation.
        if (type.IsAbstract || !typeof(IGitExecutionModule).IsAssignableFrom(type)
            || type.GetConstructors() is not [var constructor]
            || !constructor.GetParameters().Select(p => p.ParameterType)
                .SequenceEqual([typeof(GitExecutionContext), typeof(Lazy<IGitRepositoryHost>)]))
            throw new InvalidDataException("Git execution entry does not match its host contract.");
        return type;
    }

    public async ValueTask DisposeAsync()
    {
        // On failure retain the generation for the coordinator's recovery quarantine.
        if (_module is null) return;
        await _module.DisposeAsync().ConfigureAwait(false);
        _module = null;
        var context = _context;
        _context = null;
        context?.Unload();
    }

    private sealed class ExecutionLoadContext() : AssemblyLoadContext("git-execution:" + Guid.NewGuid().ToString("N"), isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            // This execution module currently has no private managed/native dependencies.
            // Shared contracts and framework dependencies must retain Host type identity.
            if (name.Name == "RelaxKonOS.Server")
                throw new InvalidDataException("Git execution cannot depend on Server implementation.");
            return null;
        }
    }
}
