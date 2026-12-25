using System.Security.Cryptography;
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
        var certificate = Guid.Empty;
        if (!account && (args is not ["certificate-key", "export" or "restore-version" or "restore-nginx", var id] ||
            !Guid.TryParseExact(id, "D", out certificate) || certificate == Guid.Empty)) return 64;
        if (!OperatingSystem.IsLinux() || !Console.IsInputRedirected ||
            args[1] == "export" && !Console.IsOutputRedirected) return 64;
        var key = new byte[32];
        try
        {
            using var input = Console.OpenStandardInput();
            input.ReadExactly(key);
            var bundle = new byte[65537];
            var length = input.ReadAtLeast(bundle, bundle.Length, throwOnEndOfStream: false);
            if (length == bundle.Length || (length == 0) != (args[1] == "export")) return 64;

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

            using var ownership = ModuleManagementStore.AcquireOfflineOwnership(root);
            if (ownership is null) return 75;
            if (!ModuleManagementStore.AllowsOfflineExecution(config, root, ServerModules.CertificatesId) ||
                InstalledModuleCatalog.Load(root).Any(module => module.Id == ServerModules.CertificatesId) ||
                !File.Exists(Path.Combine(root, "data", "certificate-operations.json")) ||
                CertificateOperationStore.ReadPending(builder.Environment, includeRevocations: true).Count != 0)
                return 78;

            var store = new FileCertificateStore(builder.Environment, new() { StorageRoot = material },
                new CertificateMetadataRepository(builder.Environment, config));
            var result = account
                ? await store.RecoverAccountKeyAsync(host, new Uri(config["Certificate:DirectoryUrl"] ??
                    new CertificateOptions().DirectoryUrl, UriKind.Absolute), database, key, bundle.AsMemory(0, length))
                : await store.RecoverKeyAsync(host, certificate, database, key, bundle.AsMemory(0, length),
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
