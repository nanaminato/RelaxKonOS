using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.ServerModules.Packaging;

namespace RelaxKonOS.Server.Startup;

internal sealed partial class ModuleManagementStore
{
    // An uninstall is not a Core boot. Never create the host directory, change
    // permissions, recover a package or acknowledge a pending startup here.
    internal static bool CanCleanComponents(IConfiguration configuration, string root)
    {
        try { _ = ReadCleanupState(configuration, root, out _); return true; }
        catch (Exception error) when (Unavailable(error)) { return false; }
    }

    internal static ModuleManagementStore? OpenForComponentCleanup(IConfiguration configuration, string root)
    {
        FileStream? ownership = null;
        try
        {
            ownership = AcquireOfflineOwnership(root);
            if (ownership == null) return null;
            var state = ReadCleanupState(configuration, root, out var contents);
            var store = new ModuleManagementStore(root, ownership, state, contents,
                configuration["ModuleManagement:Authority"] == "managed");
            ownership = null;
            return store;
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
        finally { ownership?.Dispose(); }
    }

    private static bool Unavailable(Exception error) =>
        error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or ModulePackageException;

    private static Document ReadCleanupState(IConfiguration configuration, string root, out string contents)
    {
        if ((configuration["ModuleManagement:Mode"] ?? "normal") != "normal" ||
            (configuration["ModuleManagement:Authority"] ?? "deployment") is not ("managed" or "deployment"))
            throw new InvalidDataException();
        return ReadSettledState(Path.Combine(root, "data"), out contents);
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

    private static Document ReadSettledState(string dataDirectory, out string contents)
    {
        var directory = Path.Combine(dataDirectory, "module-management");
        var file = Path.Combine(directory, "state.json");
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            (File.GetAttributes(Path.Combine(directory, "host.lock")) &
                (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            Directory.GetFileSystemEntries(directory, ModulePackageStartupGuard.MarkerName).Length != 0)
            throw new InvalidDataException();

        var packages = Path.Combine(directory, ModulePackageOperationStore.LedgerName);
        if (Directory.GetFileSystemEntries(directory, Path.GetFileName(packages)).Length != 0 &&
            ((File.GetAttributes(packages) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
             ModulePackageOperationStore.ReadFile(packages).Any(operation =>
                 operation.State is not (ModulePackageOperationState.Succeeded or ModulePackageOperationState.Failed))))
            throw new InvalidDataException();

        var state = ReadDocument(file, out contents);
        if (state.Operations.Any(operation =>
            operation.State is not (ServerModuleOperationState.Succeeded or ServerModuleOperationState.Failed)))
            throw new InvalidDataException();
        return state;
    }

    private ModuleManagementStore(string root, FileStream ownership, Document state, string contents, bool managed)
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
