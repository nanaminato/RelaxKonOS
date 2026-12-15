using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Git;

/// <summary>Persistence port. Every normal read/write closes its context before executing Git.</summary>
public sealed class HostGitRepositoryStorage(IDbContextFactory<RelaxKonOsDbContext> factory) : IGitRepositoryStorage
{
    private static GitRepositoryRecord Map(GitRepository value) => new()
    { Id = value.Id, UserId = value.UserId, Name = value.Name, Path = value.Path, CreatedAt = value.CreatedAt };

    public async Task<IReadOnlyList<GitRepositoryRecord>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return (await db.Set<GitRepository>().AsNoTracking().Where(value => value.UserId == userId)
            .OrderBy(value => value.Name).ToListAsync(cancellationToken)).Select(Map).ToArray();
    }

    public async Task<GitRepositoryRecord?> FindAsync(Guid id, Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var value = await db.Set<GitRepository>().AsNoTracking().FirstOrDefaultAsync(value => value.Id == id && value.UserId == userId, cancellationToken);
        return value is null ? null : Map(value);
    }

    public async Task AddAsync(GitRepositoryRecord repository, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Add(new GitRepository { Id = repository.Id, UserId = repository.UserId, Name = repository.Name,
            Path = repository.Path, CreatedAt = repository.CreatedAt });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> RemoveAsync(Guid id, Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var value = await db.Set<GitRepository>().FirstOrDefaultAsync(value => value.Id == id && value.UserId == userId, cancellationToken);
        if (value is null) return false;
        db.Remove(value);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
