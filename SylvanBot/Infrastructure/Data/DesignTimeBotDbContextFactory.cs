using DotNetEnv;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using SylvanBot.Application.Infrastructure.Data;

namespace SylvanBot.Infrastructure.Data;

/// <summary>
///     Creates <see cref="BotDbContext"/> instances for design-time tooling such as EF Core migrations.
/// </summary>
public sealed class DesignTimeBotDbContextFactory : IDesignTimeDbContextFactory<BotDbContext>
{
    /// <summary>
    ///     Creates a design-time <see cref="BotDbContext"/> instance.
    /// </summary>
    /// <param name="args">Design-time arguments.</param>
    /// <returns>The constructed <see cref="BotDbContext"/> instance.</returns>
    public BotDbContext CreateDbContext(string[] args)
    {
        Env.TraversePath().Load();

        IConfigurationRoot configurationRoot = new ConfigurationBuilder().AddEnvironmentVariables().Build();

        string? connectionString =
            configurationRoot.GetConnectionString("BotDb")
            ?? configurationRoot["DB:ConnectionString"]
            ?? Environment.GetEnvironmentVariable("DB__CONNECTION_STRING");

        if (connectionString is null && BuildFromDiscrete(configurationRoot) is { HasValue: true, Value: var discreteConnectionString })
            connectionString = discreteConnectionString;

        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Design-time connection string missing. Set DB__CONNECTION_STRING or discrete DB__* vars.");

        DbContextOptions<BotDbContext> options = new DbContextOptionsBuilder<BotDbContext>()
            .UseNpgsql(connectionString, postgres => postgres.MigrationsAssembly("SylvanBot"))
            .Options;

        return new BotDbContext(options);
    }

    private static DotNext.Optional<string> BuildFromDiscrete(IConfiguration c)
    {
        string? host = c["DB:Host"] ?? c["Database:Host"] ?? Environment.GetEnvironmentVariable("DB__HOST");
        string? port = c["DB:Port"] ?? c["Database:Port"] ?? Environment.GetEnvironmentVariable("DB__PORT");
        string? db = c["DB:Database"] ?? c["Database:Name"] ?? Environment.GetEnvironmentVariable("DB__DATABASE");
        string? user = c["DB:User"] ?? c["Database:User"] ?? Environment.GetEnvironmentVariable("DB__USER");
        string? pwd = c["DB:Password"] ?? c["Database:Password"] ?? Environment.GetEnvironmentVariable("DB__PASSWORD");

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(db) || string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(pwd))
            return default;

        string resolvedPort = string.IsNullOrWhiteSpace(port) ? "5432" : port;

        return new DotNext.Optional<string>($"Host={host};Port={resolvedPort};Database={db};Username={user};Password={pwd};SSL Mode=Prefer");
    }
}