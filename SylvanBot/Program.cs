using DotNetEnv;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Formatting.Json;
using SylvanBot.Interactions;

namespace SylvanBot;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["commands", ..])
            return await CommandRegistrationTool.RunAsync(args[1..]);

        Env.TraversePath().Load();
        EnableSerilogSelfDiagnostics();

        using IHost host = Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, configurationBuilder) => configurationBuilder.AddEnvironmentVariables())
            .UseSerilog((ctx, _, loggerConfiguration) => ConfigureSerilog(ctx.Configuration, loggerConfiguration))
            .ConfigureServices((ctx, services) => services.AddSylvanBot(ctx.Configuration, ctx.HostingEnvironment))
            .Build();

        await host.RunAsync();

        return 0;
    }

    private static void ConfigureSerilog(IConfiguration config, LoggerConfiguration loggerConfiguration, string logDirectory = "logs")
    {
        var serviceInstanceId = Environment.MachineName;
        JsonFormatter jsonFormatter = new JsonFormatter(renderMessage: true);

        loggerConfiguration
            .MinimumLevel.Verbose()
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("service_name", "sylvan-bot")
            .Enrich.WithProperty("service_instance_id", serviceInstanceId)
            .Enrich.WithProperty("environment", config["ASPNETCORE_ENVIRONMENT"] ?? "production")
            .WriteTo.Logger(ordinary =>
                ordinary
                    .MinimumLevel.Verbose()
                    .WriteTo.Console(
                        LogEventLevel.Debug,
                        "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff'Z'} {Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}"
                    )
                    .WriteTo.File(
                        jsonFormatter,
                        Path.Combine(logDirectory, "verbose-.jsonl"),
                        rollingInterval: RollingInterval.Day)
                    .WriteTo.File(
                        jsonFormatter,
                        Path.Combine(logDirectory, "debug-.jsonl"),
                        restrictedToMinimumLevel: LogEventLevel.Debug,
                        rollingInterval: RollingInterval.Day
                    )
                    .WriteTo.File(
                        jsonFormatter,
                        Path.Combine(logDirectory, "info-.jsonl"),
                        restrictedToMinimumLevel: LogEventLevel.Information,
                        rollingInterval: RollingInterval.Day
                    )
                    .WriteTo.File(
                        jsonFormatter,
                        Path.Combine(logDirectory, "warning-.jsonl"),
                        restrictedToMinimumLevel: LogEventLevel.Warning,
                        rollingInterval: RollingInterval.Day
                    )
                    .WriteTo.File(
                        jsonFormatter,
                        Path.Combine(logDirectory, "error-.jsonl"),
                        restrictedToMinimumLevel: LogEventLevel.Error,
                        rollingInterval: RollingInterval.Day
                    )
            );
    }

    private static void EnableSerilogSelfDiagnostics()
    {
        SelfLog.Enable(message => Console.Error.WriteLine($"[SerilogSelfLog] {message}"));
    }
}