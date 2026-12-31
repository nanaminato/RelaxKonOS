using System.Text.Json;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.ServerModules.Packaging;

namespace RelaxKonOS.Server.Startup;

internal sealed partial class ModuleManagementStore
{
    // An uninstall is not a Core boot. Never create the host directory, change
    // permissions, recover a package or acknowledge a pending startup here.
    internal static bool CanCleanComponents(IConfiguration configuration, string root)
    {
        try
        {
            CheckCleanupMode(configuration);
            _ = ReadSettledState(DataDirectory(root), out _);
            return true;
        }
        catch (Exception error) when (Unavailable(error)) { return false; }
    }

    internal static ModuleManagementStore? OpenForComponentCleanup(IConfiguration configuration, string root)
    {
        OfflineOwnership? ownership = null;
        try
        {
            CheckCleanupMode(configuration);
            ownership = AcquireOfflineOwnership(root);
            if (ownership == null) return null;
            var store = new ModuleManagementStore(root, ownership, ownership.State, ownership.Contents,
                configuration["ModuleManagement:Authority"] == "managed");
            ownership = null;
            return store;
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
        finally { ownership?.Dispose(); }
    }

    private static bool Unavailable(Exception error) =>
        error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or ModulePackageException;

    private static void CheckCleanupMode(IConfiguration configuration)
    {
        if ((configuration["ModuleManagement:Mode"] ?? "normal") != "normal" ||
            (configuration["ModuleManagement:Authority"] ?? "deployment") is not ("managed" or "deployment"))
            throw new InvalidDataException();
    }

    // Purge is given the recorded Server data directory, never a release path.
    internal static bool ModuleTransactionsSettled(string dataDirectory)
    {
        try
        {
            if (!Path.IsPathFullyQualified(dataDirectory) ||
                (File.GetAttributes(dataDirectory) & FileAttributes.ReparsePoint) != 0) return false;
            _ = ReadSettledState(dataDirectory, out _);
            return true;
        }
        catch (Exception error) when (Unavailable(error) || error is ArgumentException) { return false; }
    }

    // The release layout permits one installer-created data link or junction.
    // All paths below the resolved directory must be ordinary, unaliased entries.
    internal static string DataDirectory(string root)
    {
        var data = new DirectoryInfo(Path.Combine(root, "data"));
        return data.LinkTarget == null ? data.FullName :
            data.ResolveLinkTarget(false)?.FullName ?? throw new InvalidDataException();
    }

    internal sealed class OfflineOwnership(FileStream stream, Document state, string contents) : IDisposable
    {
        internal Document State { get; } = state;
        internal string Contents { get; } = contents;

        internal Guid WindowsGeneration()
        {
            if (!OperatingSystem.IsWindows() || stream.Length != 16) throw new InvalidDataException();
            Span<byte> bytes = stackalloc byte[16];
            stream.Position = 0;
            stream.ReadExactly(bytes);
            var id = new Guid(bytes);
            return id != Guid.Empty ? id : throw new InvalidDataException();
        }

        internal bool AllowsExecution(IConfiguration configuration, string moduleId)
        {
            ObjectDisposedException.ThrowIf(!stream.CanRead, this);
            if ((configuration["ModuleManagement:Mode"] ?? "normal") != "normal" ||
                !State.EnabledIds.Contains(moduleId, StringComparer.Ordinal)) return false;
            return (configuration["ModuleManagement:Authority"] ?? "deployment") switch
            {
                "managed" => !configuration.GetSection("Modules").GetChildren().Any(),
                "deployment" => ServerModules.Create(configuration).EnabledIds.Contains(moduleId),
                _ => false,
            };
        }

        public void Dispose() => stream.Dispose();
    }

    internal static OfflineOwnership? AcquireOfflineOwnership(string root)
    {
        FileStream? stream = null;
        try
        {
            var data = DataDirectory(root);
            var reader = new PinnedDirectoryReader([data]);
            var path = Path.Combine(data, "module-management", "host.lock");
            var stamp = reader.IdentifySharedFile(path);
            try { stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException e) when (e.HResult == 11 || (e.HResult & 0xffff) == 32) { return null; }

            var state = ReadSettledState(data, out var contents);
            if (data != DataDirectory(root)) throw new InvalidDataException();
            reader.VerifySharedFile(path, stream.SafeFileHandle, stamp);
            var ownership = new OfflineOwnership(stream, state, contents);
            stream = null;
            return ownership;
        }
        catch (Exception error) when (Unavailable(error))
        {
            throw new InvalidDataException("Offline module state is unavailable.", error);
        }
        finally { stream?.Dispose(); }
    }

    private static Document ReadSettledState(string dataDirectory, out string contents)
    {
        var reader = new PinnedDirectoryReader([dataDirectory]);
        var directory = Path.Combine(dataDirectory, "module-management");
        var file = Path.Combine(directory, "state.json");
        var host = Path.Combine(directory, "host.lock");
        var packages = Path.Combine(directory, ModulePackageOperationStore.LedgerName);
        bool Present(string name) => Directory.GetFileSystemEntries(directory, name).Length != 0;
        var stamp = reader.IdentifySharedFile(host);
        if (Present(ModulePackageStartupGuard.MarkerName)) throw new InvalidDataException();

        string? ledgerStamp = null;
        if (Present(ModulePackageOperationStore.LedgerName))
        {
            var ledger = reader.ReadPinned(packages, ModulePackageOperationStore.Limit);
            ledgerStamp = ledger.PathStamp;
            if (ModulePackageOperationStore.Parse(ledger.Bytes.Span).Any(operation =>
                operation.State is not (ModulePackageOperationState.Succeeded or ModulePackageOperationState.Failed)))
                throw new InvalidDataException();
        }

        var snapshot = reader.ReadPinned(file, StateCapacity);
        try { contents = new System.Text.UTF8Encoding(false, true).GetString(snapshot.Bytes.Span); }
        catch (System.Text.DecoderFallbackException error) { throw new InvalidDataException("Invalid module state.", error); }
        var state = ParseDocument(contents);
        if (state.Operations.Any(operation =>
                operation.State is not (ServerModuleOperationState.Succeeded or ServerModuleOperationState.Failed)) ||
            reader.Identify(file) != snapshot.PathStamp || reader.IdentifySharedFile(host) != stamp ||
            (ledgerStamp == null ? Present(ModulePackageOperationStore.LedgerName) : reader.Identify(packages) != ledgerStamp) ||
            Present(ModulePackageStartupGuard.MarkerName))
            throw new InvalidDataException();
        return state;
    }

    private ModuleManagementStore(string root, OfflineOwnership ownership, Document state, string contents, bool managed)
    {
        _contentRoot = root;
        _hostLock = ownership;
        _document = state;
        _path = Path.Combine(root, "data", "module-management", "state.json");
        _fileHash = Hash(contents);
        Writable = managed;
        EffectiveRevision = state.Revision;
        EffectivePolicies = new System.Collections.ObjectModel.ReadOnlyDictionary<string, ServerModuleResidencyPolicyDto>(state.Policies);
    }
}
