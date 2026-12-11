using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.ManagedRuntimes.Catalog;

internal static class ComponentCatalogCommands
{
    internal static async Task<int> RunAsync(List<string> arguments)
    {
        try
        {
            if (arguments.Count == 0 || arguments[0] is not ("publish" or "offline-bundle"))
                throw new ArgumentException("Choose component-catalog publish or component-catalog offline-bundle.");
            var offline = arguments[0] == "offline-bundle";
            arguments.RemoveAt(0);
            string Require(string name)
            {
                var index = arguments.IndexOf(name);
                if (index < 0 || index + 1 >= arguments.Count) throw new ArgumentException("Missing " + name);
                var value = arguments[index + 1]; arguments.RemoveRange(index, 2); return value;
            }
            string[] Many(string name)
            {
                var values = new List<string>(); while (arguments.Contains(name)) values.Add(Require(name)); return values.ToArray();
            }
            var root = offline ? null : Require("--root");
            var os = offline ? Require("--os") : null;
            var architecture = offline ? Require("--arch") : null;
            var source = offline ? OfflineComponentBundle.OfficialSourceId : Require("--source-id");
            var publisher = offline ? "relaxkon" : Require("--publisher");
            var sequence = long.Parse(Require("--sequence"), System.Globalization.CultureInfo.InvariantCulture);
            var keyId = Require("--key-id"); var keyPath = Require("--key"); var output = Require("--output");
            var revokedIds = Many("--revoke-id"); var revokedDigests = Many("--revoke-digest");
            if (!offline && arguments.Count != 0) throw new ArgumentException("Unknown component-catalog option");
            if (root is not null && Path.GetFullPath(keyPath).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArgumentException("The private key must be outside the published catalog directory.");
            for (string? current = Path.GetFullPath(keyPath); current is not null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("The signing key path cannot contain symbolic links or reparse points.");
            using var key = ECDsa.Create(); key.ImportFromPem(await File.ReadAllTextAsync(keyPath));
            var now = DateTimeOffset.UtcNow;
            if (offline)
            {
                if (!Path.GetExtension(output).Equals(OfflineComponentBundle.Extension, StringComparison.OrdinalIgnoreCase)
                    || os is not ("windows" or "linux") || architecture is not ("x64" or "arm64"))
                    throw new ArgumentException("Choose a desktop OS and architecture and use the .rkoffline extension.");
                var staging = Directory.CreateTempSubdirectory("relaxkonos-offline-");
                try
                {
                    await StageDesktopCatalogAsync(staging.FullName, arguments, os, architecture);
                    var bytes = await ComponentCatalogPublisher.BuildAsync(staging.FullName, source, publisher, sequence, keyId, key, now,
                        now.AddDays(7), revokedIds, revokedDigests);
                    await OfflineComponentBundle.WriteAsync(staging.FullName, output, bytes);
                }
                finally { staging.Delete(recursive: true); }
            }
            else
                await File.WriteAllBytesAsync(output, await ComponentCatalogPublisher.BuildAsync(root!, source, publisher, sequence, keyId,
                    key, now, now.AddDays(7), revokedIds, revokedDigests));
            Console.WriteLine(Path.GetFullPath(output));
            Console.WriteLine("publicKeySpki=" + Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
            return 0;
        }
        catch (Exception error) when (error is RuntimePolicyException or IOException or ArgumentException or FormatException or CryptographicException)
        { Console.Error.WriteLine(error is RuntimePolicyException policy ? policy.ProblemCode : "Component catalog publishing failed: " + error.Message); return 1; }
    }

    private static async Task StageDesktopCatalogAsync(string root, IReadOnlyList<string> packages, string os, string architecture)
    {
        var releases = await OfficialDesktopCatalogCommand.ReadReleasesAsync(packages);
        if (releases.Select(release => release.Entry.AppId).Distinct(StringComparer.Ordinal).Count() != releases.Count)
            throw new ArgumentException("An offline bundle can contain only one version of each application per target.");
        Directory.CreateDirectory(Path.Combine(root, "manifests"));
        Directory.CreateDirectory(Path.Combine(root, "packages"));
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var index = new List<ComponentCatalogEntry>();
        foreach (var (path, release) in releases.OrderBy(release => release.Entry.AppId, StringComparer.Ordinal))
        {
            var id = release.AppId;
            File.Copy(path, Path.Combine(root, "packages", id + ".roapp"));
            var target = new ComponentInstallTarget(os, [architecture], new("roapp", true), "DesktopApp", false, new("catalog"),
                new("catalog-artifact", Format: "roapp", Reference: $"../packages/{id}.roapp", Sha256: release.Sha256, Version: release.Version));
            var component = new ComponentManifest(1, id, id, "system", release.DisplayName, "app_installer.offline.file_type",
                "Application", id, [], [], [], [id], [target]);
            var manifest = "manifests/" + id + ".json";
            await File.WriteAllTextAsync(Path.Combine(root, manifest), JsonSerializer.Serialize(component, json));
            index.Add(new ComponentCatalogEntry(id, manifest));
        }
        await File.WriteAllTextAsync(Path.Combine(root, "catalog.json"), JsonSerializer.Serialize(new ComponentCatalogIndex(1, index, []), json));
    }
}
