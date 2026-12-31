using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Sentry;

internal sealed class SentryDb(DbContextOptions<SentryDb> options) : DbContext(options)
{
    internal DbSet<Duty> Duties => Set<Duty>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Duty>()
            .HasIndex(duty => new { duty.GuildId, duty.UserId, duty.RoleId })
            .IsUnique();
        model.Entity<Duty>()
            .HasIndex(duty => new { duty.GuildId, duty.UserId, duty.Capability })
            .IsUnique();
    }
}

internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<SentryDb>
{
    public SentryDb CreateDbContext(string[] args) => new SentryDb(new DbContextOptionsBuilder<SentryDb>()
        .UseNpgsql()
        .Options);
}

internal sealed class DutyStore(IDbContextFactory<SentryDb> factory) : IDutyStore
{
    public async Task<List<Duty>> LoadAsync()
    {
        await using SentryDb db = await factory.CreateDbContextAsync();
        IEnumerable<string> pending = await db.Database
            .GetPendingMigrationsAsync();
        if (pending.Any())
            throw new InvalidOperationException("Run the Sentry migration before startup.");

        return await db.Duties
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task RecordAsync(Duty duty)
    {
        await using SentryDb db = await factory.CreateDbContextAsync();
        db.Duties.Add(duty);
        await db.SaveChangesAsync();
    }

    public async Task ConfirmAsync(Guid id)
    {
        await using SentryDb db = await factory.CreateDbContextAsync();
        int updated = await db.Duties
            .Where(duty => duty.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(duty => duty.Confirmed, true));
        if (updated != 1)
            throw new InvalidOperationException("Missing Sentry cleanup duty.");
    }

    public async Task EndAsync(Guid[] ids)
    {
        await using SentryDb db = await factory.CreateDbContextAsync();
        await db.Duties
            .Where(duty => ids.Contains(duty.Id))
            .ExecuteUpdateAsync(update => update.SetProperty(duty => duty.Ending, true));
    }

    public async Task CompleteAsync(Guid id)
    {
        await using SentryDb db = await factory.CreateDbContextAsync();
        await db.Duties
            .Where(duty => duty.Id == id)
            .ExecuteDeleteAsync();
    }
}