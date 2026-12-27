using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Secrets;

namespace RelaxKonOS.Server.Databases;

internal sealed record DatabaseLogin(string Host, int Port, string Database, string Username, string Password,
    string ServerIdentity)
{
    public override string ToString() => "[protected database login]";

    internal bool Valid(string engine, bool native) =>
        IPAddress.TryParse(Host, out var address) && address.ToString() == Host && !Host.Contains('%') &&
        !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any) &&
        (!native || IPAddress.IsLoopback(address)) && Port is > 0 and <= 65535 &&
        DatabaseProfiles.Label(Database) && DatabaseProfiles.Label(Username) &&
        Password is { Length: > 0 and <= 4096 } && !Password.Contains('\0') &&
        (engine == "mysql" ? Guid.TryParseExact(ServerIdentity, "D", out var id) && id != Guid.Empty :
            long.TryParse(ServerIdentity, out var number) && number > 0 && number.ToString() == ServerIdentity);
}

internal sealed record DatabaseBinding(Guid SubjectId, Guid WorkspaceId, string Engine, string Name, string? NativeIdentity)
{
    internal bool Valid => SubjectId != Guid.Empty && WorkspaceId != Guid.Empty &&
        Engine is "postgresql" or "mysql" && DatabaseProfiles.Label(Name) &&
        (NativeIdentity == null || DatabaseProfiles.Label(NativeIdentity) &&
            (NativeIdentity.StartsWith($"linux/{Engine}/", StringComparison.Ordinal) ||
             NativeIdentity.StartsWith($"windows/{Engine}/", StringComparison.Ordinal)));

    internal IDataProtector Protector(IDataProtectionProvider provider, string host) =>
        provider.CreateProtector("RelaxKonOS.DatabaseObservation.v1", host,
            JsonSerializer.Serialize(new { SubjectId, WorkspaceId, Engine, Name, NativeIdentity }));
}

internal sealed class DatabaseProfiles(IConfiguration configuration) : IDisposable
{
    private sealed record Input(DatabaseBinding Binding, DatabaseLogin Login);
    private static readonly JsonSerializerOptions Strict = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true
    };

    private readonly Lazy<ServiceProvider> reader = new(() => BuildProvider(write: false));

    private static ServiceProvider BuildProvider(bool write)
    {
        var services = new ServiceCollection();
        var keys = services.AddLogging().AddHostDataProtection();
        if (!write) keys.DisableAutomaticKeyGeneration();
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        if (reader.IsValueCreated) reader.Value.Dispose();
    }

    internal static bool Label(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 && !value.Any(char.IsControl);

    internal static int Seal(Stream input, TextWriter output)
    {
        var buffer = new byte[32769];
        try
        {
            int size = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (size == buffer.Length || JsonSerializer.Deserialize<Input>(buffer.AsSpan(0, size), Strict)
                is not { Binding: { Valid: true } binding, Login: { } login } ||
                !login.Valid(binding.Engine, binding.NativeIdentity != null)) return 64;
            using var writer = BuildProvider(write: true);
            var protector = binding.Protector(writer.GetRequiredService<IDataProtectionProvider>(), Environment.MachineName);
            var payload = JsonSerializer.SerializeToUtf8Bytes(login);
            try
            {
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    binding.SubjectId, binding.WorkspaceId, binding.Engine, binding.Name, binding.NativeIdentity,
                    Protected = Convert.ToBase64String(protector.Protect(payload))
                }));
                return 0;
            }
            finally { CryptographicOperations.ZeroMemory(payload); }
        }
        catch (Exception e) when (e is JsonException or CryptographicException or IOException or
            UnauthorizedAccessException or InvalidOperationException) { return 65; }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    private DatabaseLogin? Open(DatabaseBinding binding, string host, string cipher)
    {
        if (cipher.Length is 0 or > 65536) return null;
        try
        {
            var protector = binding.Protector(reader.Value.GetRequiredService<IDataProtectionProvider>(), host);
            var bytes = protector.Unprotect(Convert.FromBase64String(cipher));
            try
            {
                var login = JsonSerializer.Deserialize<DatabaseLogin>(bytes, Strict);
                return login?.Valid(binding.Engine, binding.NativeIdentity != null) == true ? login : null;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is JsonException or CryptographicException or IOException or
            UnauthorizedAccessException or InvalidOperationException or FormatException) { return null; }
    }

    // Only host configuration supplies trust anchors. Include the contents in the
    // revision so replacing a CA invalidates previously issued credential references.
    internal static string? CaRevision(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Replace('\\', '/').StartsWith("//", StringComparison.Ordinal) ||
            path.Any(char.IsControl)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var length = stream.Length;
            if (length is <= 0 or > 65536) return null;
            var bytes = new byte[length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) return null;
            var pem = Encoding.ASCII.GetString(bytes).AsSpan().Trim();
            if (pem.IsEmpty) return null;
            while (!pem.IsEmpty)
            {
                if (!PemEncoding.TryFind(pem, out var fields) || fields.Location.Start.Value != 0 ||
                    !pem[fields.Label].SequenceEqual("CERTIFICATE")) return null;
                using var certificate = X509Certificate2.CreateFromPem(pem[fields.Location]);
                pem = pem[fields.Location.End..].Trim();
            }
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or CryptographicException)
        {
            return null;
        }
    }

    internal void Apply(ObservationScope scope, DatabaseEngineKind engine, List<DatabaseNativeCandidate> rows,
        List<ObservationIssue> issues, string sourceId)
    {
        var segment = DatabaseObservationRoutes.EngineSegment(engine);
        var assigned = new List<(DatabaseBinding Binding, string Cipher, string? CaFile)>();
        foreach (var section in configuration.GetSection("DatabaseObservation:Profiles").GetChildren())
        {
            if (section["Engine"] != segment || !Guid.TryParse(section["SubjectId"], out var subject) ||
                subject != scope.SubjectId || !Guid.TryParse(section["WorkspaceId"], out var workspace) ||
                workspace != scope.WorkspaceId) continue;
            var binding = new DatabaseBinding(subject, workspace, segment, section["Name"] ?? "", section["NativeIdentity"]);
            if (!binding.Valid) issues.Add(new(sourceId, "database.invalidBinding", false));
            else assigned.Add((binding, section["Protected"] ?? "", section["MySqlCaFile"]));
        }

        foreach (var group in assigned.GroupBy(p => p.Binding.NativeIdentity ?? "remote/" + p.Binding.Name))
        {
            var (binding, cipher, caFile) = group.First();
            int index = -1;
            if (binding.NativeIdentity != null)
            {
                index = rows.FindIndex(c => c.Engine == engine && c.Source == DatabaseInstanceSource.NativeService &&
                    c.NativeIdentity == binding.NativeIdentity);
                if (index < 0)
                {
                    issues.Add(new(sourceId, "database.nativeTargetMissing", false));
                    continue;
                }
            }
            var target = index >= 0 ? rows[index] : new DatabaseNativeCandidate(engine,
                DatabaseInstanceSource.ExplicitRemote, group.Key, binding.Name, null, DatabaseServiceState.Unknown,
                DatabaseCredentialState.Missing, DatabaseMaintenanceEvidence.None, DatabaseBackupState.None, "");
            var login = group.Count() == 1 ? Open(binding, scope.HostId, cipher) : null;
            if (login == null) issues.Add(new(sourceId,
                group.Count() == 1 ? "database.keyUnavailable" : "database.ambiguousBinding", false));
            string? caRevision = null;
            if (login != null && caFile != null &&
                (engine != DatabaseEngineKind.MySql || (caRevision = CaRevision(caFile)) == null))
            {
                login = null;
                issues.Add(new(sourceId, "database.invalidTrustFile", false));
            }
            var bound = target with
            {
                Login = login,
                MySqlCaFile = login == null ? null : caFile,
                ConfigFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    target.ConfigFingerprint + "/" + cipher + "/" + caRevision))),
                CredentialState = login == null ? DatabaseCredentialState.KeyUnavailable : DatabaseCredentialState.Available
            };
            if (index < 0) rows.Add(bound);
            else rows[index] = bound;
        }
    }
}
