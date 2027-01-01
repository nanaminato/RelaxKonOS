using System.Security.Cryptography;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Startup;

// Local operator only. Read the binary key and optional encrypted bundle before taking
// host.lock so an incomplete pipe cannot stall Core startup or the renewal timer.
internal static class CertificateKeyCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        var account = args is ["acme-account-key", "export" or "restore"];
        var transfer = CertificateTransfer.Parse(args);
        var exporting = args.Length > 1 && args[1] is "export" or "export-revocation";
        var certificate = Guid.Empty;
        if (transfer is null && !account && (args is not ["certificate-key", "export" or "restore-version" or "restore-nginx", var id] ||
            !Guid.TryParseExact(id, "D", out certificate) || certificate == Guid.Empty)) return 64;
        if ((!OperatingSystem.IsLinux() && !(OperatingSystem.IsWindows() && transfer != null)) || !Console.IsInputRedirected ||
            exporting && !Console.IsOutputRedirected) return 64;
        var key = new byte[32];
        try
        {
            using var input = Console.OpenStandardInput();
            input.ReadExactly(key);
            if (!EncryptedBusinessStateVault.ValidKey(key) || transfer != null &&
                EncryptedBusinessStateVault.KeyFingerprint(key) != transfer.KeyFingerprint) return 66;
            var bundle = new byte[transfer == null ? 65537 : 2 * 1024 * 1024 + 1];
            var length = input.ReadAtLeast(bundle, bundle.Length, throwOnEndOfStream: false);
            if (length == bundle.Length || (length == 0) != exporting) return 64;

            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
            var config = builder.Configuration;
            var root = builder.Environment.ContentRootPath;
            var mode = new ServerModeResolver(config, UserExecutionBackendResolver.Resolve(config, builder.Environment));
            if (!builder.Environment.IsProduction() || mode.Mode != ServerMode.System ||
                !mode.Supports(ServerHostFeature.Certificates) || config["Storage:Provider"] != "sqlite" ||
                !Guid.TryParseExact(config["Observability:InstanceId"], "D", out var host) || host == Guid.Empty ||
                config["Storage:DatabasePath"] is not { } database || !Path.IsPathFullyQualified(database) ||
                config["Certificate:StorageRoot"] is not { } material || !Path.IsPathFullyQualified(material))
                return 64;

            if (transfer != null)
            {
                var data = new DirectoryInfo(Path.Combine(root, "data"));
                var target = data.LinkTarget == null ? data.FullName : data.ResolveLinkTarget(true)!.FullName;
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!Path.Combine(target, "relaxkonos.db").Equals(database, comparison) ||
                    !Path.Combine(target, "managed-certificates").Equals(material, comparison)) return 64;
            }

            using var ownership = ModuleManagementStore.AcquireOfflineOwnership(root);
            if (ownership is null) return 75;
            if (!ownership.AllowsExecution(config, ServerModules.CertificatesId) ||
                InstalledModuleCatalog.Load(root).Any(module => module.Id == ServerModules.CertificatesId) ||
                (args[1] is not ("import" or "import-revocation") && !File.Exists(Path.Combine(root, "data", "certificate-operations.json"))) ||
                !await CertificateOperationStore.CanRunOfflineAsync(builder.Environment, config))
                return 78;

            var store = new FileCertificateStore(builder.Environment, new() { StorageRoot = material },
                new CertificateMetadataRepository(builder.Environment, config));
            var inputBundle = bundle.AsMemory(0, length);
            if (transfer == null && !OperatingSystem.IsLinux()) return 64;
            var result = transfer != null
                ? args[1] is "export-revocation" or "import-revocation"
                    ? await store.TransferRevocationAsync(transfer, host, database, key, inputBundle)
                    : await store.TransferAsync(transfer, host, database, key, inputBundle)
                : account
                ? await store.RecoverAccountKeyAsync(host, new Uri(config["Certificate:DirectoryUrl"] ??
                    new CertificateOptions().DirectoryUrl, UriKind.Absolute), database, key, inputBundle)
                : await store.RecoverKeyAsync(host, certificate, database, key, inputBundle,
                    args[1] == "restore-nginx");
            if (result != null)
            {
                using var output = Console.OpenStandardOutput();
                output.Write(result);
            }
            return 0;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("certificate.key_operation_refused");
            return 66;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
