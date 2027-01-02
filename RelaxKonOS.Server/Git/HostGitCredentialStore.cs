using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Git;

/// <summary>Persistence port. Every normal read/write closes its context before executing Git.</summary>
public sealed class HostGitCredentialStore(IDbContextFactory<RelaxKonOsDbContext> factory, IHttpContextAccessor http) : IGitCredentialStore
{
    private const string CredentialAppId = "relaxkonos.git.internal";
    // Edits do no network/CLI work. One fixed gate preserves cross-instance serialization without
    // retaining an unbounded static dictionary of per-user locks across module generations.
    private static readonly SemaphoreSlim CredentialWrites = new(1, 1);

    private static IQueryable<AppSetting> CredentialSettings(RelaxKonOsDbContext db, Guid userId) => db.Set<AppSetting>().Where(value =>
        value.UserId == userId && value.Scope == AppSettingsScope.User && value.ScopeId == userId
        && value.AppId == CredentialAppId && value.Key.StartsWith("accounts-"));

    public async Task<IReadOnlyList<GitCredentialSetting>> CredentialsAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await CredentialSettings(db, userId).AsNoTracking().Select(value => new GitCredentialSetting(value.Key, value.ValueJson)).ToArrayAsync(cancellationToken);
    }

    public async Task<GitCredentialSetting?> FindCredentialAsync(Guid userId, string key, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await CredentialSettings(db, userId).AsNoTracking().Where(value => value.Key == key)
            .Select(value => new GitCredentialSetting(value.Key, value.ValueJson)).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IGitCredentialUpdate> BeginCredentialUpdateAsync(Guid userId, string? key, CancellationToken cancellationToken)
    {
        await CredentialWrites.WaitAsync(cancellationToken);
        RelaxKonOsDbContext? db = null;
        try
        {
            db = await factory.CreateDbContextAsync(cancellationToken);
            var query = CredentialSettings(db, userId);
            if (key is not null) query = query.Where(value => value.Key == key);
            var entries = await query.ToListAsync(cancellationToken);
            return new CredentialUpdate(db, userId, entries, http.HttpContext);
        }
        catch
        {
            try { if (db is not null) await db.DisposeAsync(); }
            finally { CredentialWrites.Release(); }
            throw;
        }
    }

    private sealed class CredentialUpdate(RelaxKonOsDbContext db, Guid userId, List<AppSetting> entries, HttpContext? request) : IGitCredentialUpdate
    {
        private RelaxKonOsDbContext? _db = db;
        public IReadOnlyList<GitCredentialSetting> Settings { get; private set; } = entries.Select(value => new GitCredentialSetting(value.Key, value.ValueJson)).ToArray();

        public async Task SaveAsync(string key, string? valueJson, CancellationToken cancellationToken)
        {
            var context = _db ?? throw new ObjectDisposedException(nameof(CredentialUpdate));
            if (!key.StartsWith("accounts-", StringComparison.Ordinal)) throw new ArgumentException("Invalid Git credential key.");
            var value = entries.SingleOrDefault(value => value.Key == key);
            if (valueJson is null)
            {
                if (value is not null) { context.Remove(value); entries.Remove(value); }
            }
            else if (value is null)
            {
                value = new AppSetting { UserId = userId, Scope = AppSettingsScope.User, ScopeId = userId,
                    AppId = CredentialAppId, Key = key, ValueJson = valueJson, SchemaVersion = 2,
                    Revision = 1, UpdatedAt = DateTimeOffset.UtcNow };
                context.Add(value); entries.Add(value);
            }
            else { value.ValueJson = valueJson; value.SchemaVersion = 2; value.Revision++; value.UpdatedAt = DateTimeOffset.UtcNow; }
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            await Endpoints.GitWorktreeEndpoints.RequireCurrentAsync(request, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            Settings = entries.Select(value => new GitCredentialSetting(value.Key, value.ValueJson)).ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            var context = Interlocked.Exchange(ref _db, null);
            if (context is null) return;
            Settings = []; entries.Clear();
            try { await context.DisposeAsync(); }
            finally { CredentialWrites.Release(); }
        }
    }
}
