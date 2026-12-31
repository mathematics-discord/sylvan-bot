using Microsoft.EntityFrameworkCore;
using NetCord;
using NetCord.Gateway;
using Sentry;

try
{
    if (args is ["enable" or "drain" or "status" or "identity"])
        return await Operator.RunAsync(args[0]);

    if (args is ["migrate"])
    {
        DbContextOptions<SentryDb> options = new DbContextOptionsBuilder<SentryDb>()
            .UseNpgsql(Inputs.ConnectionString())
            .Options;
        await using SentryDb db = new SentryDb(options);
        await db.Database.MigrateAsync();
        Console.WriteLine("Sentry database is up to date.");
        return 0;
    }

    if (args.Length != 0)
        return 1;

    WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(server => server.ListenAnyIP(8080));

    Settings settings = Inputs.Load(builder.Environment.IsStaging());
    BotToken token = new BotToken(Inputs.Secret("bot_token"));
    string connection = Inputs.ConnectionString();
    IServiceCollection services = builder.Services;
    services.AddSingleton(settings);
    services.AddSingleton(token);
    services.AddSingleton(TimeProvider.System);
    services.AddSingleton(_ => new GatewayClient(token, new GatewayClientConfiguration { Intents = 0 }));
    services.AddSingleton<DiscordRoles>();
    services.AddSingleton<IDiscordRoles>(provider => provider.GetRequiredService<DiscordRoles>());
    services.AddDbContextFactory<SentryDb>(options => options.UseNpgsql(connection));
    services.AddSingleton<IDutyStore, DutyStore>();
    services.AddSingleton<Sudo>();
    services.AddSingleton<SudoCommands>();
    services.AddHostedService<CleanupWorker>();
    services.AddHostedService<Operator>();
    services.AddHostedService(provider => provider.GetRequiredService<SudoCommands>());
    ApprovalPage.Configure(services, settings, Inputs.Secret("client_secret"));

    await using WebApplication app = builder.Build();
    await app.Services.GetRequiredService<Sudo>().RecoverAsync();
    ApprovalPage.Map(app, settings);
    app.MapGet("/health", () => Results.Ok());
    app.MapGet("/ready", async (SudoCommands commands, SentryDb db, CancellationToken cancellation) =>
        commands.Ready && await db.Database.CanConnectAsync(cancellation) ? Results.Ok() : Results.StatusCode(503));

    Console.WriteLine("Sentry starting with grants disabled.");
    await app.RunAsync();
    return 0;
}
catch (Exception)
{
    Console.Error.WriteLine("Sentry failed. Check the command, private inputs, and database migration.");
    return 1;
}