using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Secrets;

/// <summary>Prepares a disposable ledger as LocalService outside all installed roots. No Helper or management access.</summary>
internal sealed class WindowsExpiryFixture(bool managed = false) : ServiceBase, IProxyPlatformPaths
{
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "fixture");
    public string GetStateDirectory() => Path.Combine(Fixture, "state");
    public string GetProtectedConfigurationDirectory() => Path.Combine(Fixture, "config");
    public string GetEngineVersionsDirectory(string engineId) => throw new NotSupportedException();
    public string GetEngineDataDirectory(string engineId) => throw new NotSupportedException();
    public string GetSanitizedLogDirectory() => throw new NotSupportedException();

    protected override void OnStart(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.IsWellKnown(WellKnownSidType.LocalServiceSid) != true ||
            !Directory.Exists(Fixture) || Directory.EnumerateFileSystemEntries(Fixture).Any())
            throw new InvalidOperationException("Requires an empty isolated LocalService fixture directory.");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHostDataProtection().DisableAutomaticKeyGeneration();
        using var provider = services.BuildServiceProvider();
        var store = new ProxyServerStore(this, provider.GetRequiredService<IDataProtectionProvider>());
        if (managed)
        {
            WindowsManagedExpiry.CreateLedger(store, Fixture);
            return;
        }
        var id = Guid.NewGuid();
        var inbound = Guid.NewGuid();
        var credential = new StoredCredential(id, Guid.NewGuid(), "fixture", [inbound], Guid.NewGuid().ToString("N"),
            true, DateTimeOffset.UtcNow.AddMinutes(-1));
        store.WriteAsync(ProxyServerState.Empty with
        {
            Credentials = [credential],
            Published = new(new(1, []), [new(id, [inbound], credential.Value)], [])
        }, default).GetAwaiter().GetResult();
    }

    public static void AssertSuccessfulRead(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT COUNT(*) FROM security_audit_entries s
            JOIN security_audit_entries e ON e.operation_id = s.operation_id AND e.correlation_id = s.correlation_id
            WHERE s.outcome = 'started' AND e.outcome = 'succeeded' AND e.action = 'privileged.operation'
            """;
        if ((long)query.ExecuteScalar()! < 1) throw new InvalidOperationException("No successful authenticated Helper read.");
    }
}
