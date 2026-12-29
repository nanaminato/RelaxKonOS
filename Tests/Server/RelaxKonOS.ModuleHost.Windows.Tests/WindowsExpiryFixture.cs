using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.ProxyServer;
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
        var verification = managed && args is ["check-1" or "check-2" or "check-3"];
        if (identity.User?.IsWellKnown(WellKnownSidType.LocalServiceSid) != true ||
            !Directory.Exists(Fixture) || !verification && Directory.EnumerateFileSystemEntries(Fixture).Any())
            throw new InvalidOperationException("Requires an empty isolated LocalService fixture directory.");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHostDataProtection().DisableAutomaticKeyGeneration();
        using var provider = services.BuildServiceProvider();
        var instance = Guid.ParseExact(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "instance-id")), "D");
        if (instance == Guid.Empty) throw new InvalidDataException();
        var store = new ProxyServerStore(this, provider.GetRequiredService<IDataProtectionProvider>(), instance);
        if (verification)
        {
            // Read only a sealed copy inside the test service directory. No grant material is returned.
            var index = args[0][^1] - '0';
            var state = store.ReadAsync(default).GetAwaiter().GetResult();
            var claim = state.LastExpiryClaim ?? throw new InvalidDataException("Missing expiry claim.");
            Guid Operation(int n) => Guid.Parse(File.ReadAllText(Path.Combine(Fixture, $"proof-{n}")).Split(' ')[0]);
            string Executor(int n) => n == 2 ? ProxyExpiryClaim.Core : ProxyExpiryClaim.Worker;
            if (claim.Outcome != ProxyServerPublicationOutcome.Committed ||
                claim.TaskId == Guid.Empty || claim.OperationId != Operation(index) ||
                claim.ExecutorId != Executor(index) || state.PendingPublication != null ||
                state.Published?.Credentials.Count != 4 - index ||
                claim.PreviousExecutorId != (index == 1 ? null : Executor(index - 1)) ||
                claim.PreviousOperationId != (index == 1 ? (Guid?)null : Operation(index - 1)) ||
                index > 1 && File.ReadAllText(Path.Combine(Fixture, "task-1")) != claim.TaskId.ToString("N"))
                throw new InvalidDataException("Unexpected expiry task, owner, grants or predecessor.");
            // The LocalService key ring and all sealed bytes are unchanged.
            // Only the installation identity differs from the positive read.
            var foreign = new ProxyServerStore(this, provider.GetRequiredService<IDataProtectionProvider>(), Guid.NewGuid());
            try
            {
                foreign.ReadAsync(default).GetAwaiter().GetResult();
                throw new InvalidDataException("Unexpected foreign installation read.");
            }
            catch (ProxyServerStore.ProtectionFailure) { }
            try
            {
                foreign.ReadExpiryScheduleAsync(default).GetAwaiter().GetResult();
                throw new InvalidDataException("Unexpected foreign installation schedule.");
            }
            catch (ProxyServerStore.ProtectionFailure) { }
            File.WriteAllText(Path.Combine(Fixture, $"task-{index}"), claim.TaskId.ToString("N"));
            return;
        }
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
