using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using SylvanBot.Application.Features.Crabs;
using SylvanBot.Application.Features.MessageCache;
using SylvanBot.Application.Features.Polls;
using SylvanBot.Application.Features.Rps;
using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Application.Infrastructure.Data;
using SylvanBot.Features.Activity;
using SylvanBot.Features.Announcements;
using SylvanBot.Features.Automod;
using SylvanBot.Features.Crabs;
using SylvanBot.Features.EmojiYoink;
using SylvanBot.Features.Logging;
using SylvanBot.Features.MessageCache;
using SylvanBot.Features.Moderation;
using SylvanBot.Features.Polls;
using SylvanBot.Features.RoleColours;
using SylvanBot.Features.RolePersistence;
using SylvanBot.Features.RoleReactions;
using SylvanBot.Features.Rps;
using SylvanBot.Features.SealHunts;
using SylvanBot.Features.SylvanMail;
using SylvanBot.Features.Tickets;
using SylvanBot.Features.WorkingHours;
using SylvanBot.Gateway;
using SylvanBot.Infrastructure.Data;
using SylvanBot.Interactions;

namespace SylvanBot;

// shut UP i dont CARE
[SuppressMessage("Design", "MA0051:Method is too long")]
public static class DependencyInjection
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers bot services, sharing one Navy writer and one publisher across commands, gateway events, and
        /// background work.
        /// </summary>
        /// <param name="configuration">Host configuration for persistence and integrations.</param>
        /// <param name="environment">Runtime environment used for service selection.</param>
        public void AddSylvanBot(IConfiguration configuration, IHostEnvironment environment)
        {
            services.AddHostedService<DatabaseMigrationHostedService>();

            services.AddSingleton(TimeProvider.System);
            services.AddPersistence(configuration);

            services.AddSingleton<IConnectionMultiplexer>(_ =>
            {
                IConfigurationSection valkey = configuration.GetSection("Valkey");
                var host = valkey["Host"] ?? "127.0.0.1";
                var port = valkey.GetValue("Port", defaultValue: 6379);

                if (Uri.CheckHostName(host) == UriHostNameType.Unknown || port is < 1 or > 65535)
                    throw new InvalidOperationException("Invalid Valkey host or port.");

                return ConnectionMultiplexer.Connect(
                    new ConfigurationOptions
                    {
                        EndPoints = { { host, port } },
                        Password = valkey["Password"],
                        AbortOnConnectFail = false,
                        ConnectRetry = 1,
                        ConnectTimeout = 1000,
                        SyncTimeout = 1000,
                        BacklogPolicy = BacklogPolicy.FailFast,
                    });
            });

            services.AddDiscord(configuration);
            IConfigurationSection mail = configuration.GetSection(SylvanMailOptions.SectionName);

            var enableMail = !environment.IsStaging()
                || !string.IsNullOrWhiteSpace(mail[nameof(SylvanMailOptions.Token)])
                || !string.IsNullOrWhiteSpace(mail[nameof(SylvanMailOptions.BotId)]);

            services.AddFeatures(configuration, enableMail);

            // Stop gateway admission before stopping feature consumers (host shutdown is reverse registration order).
            services.AddHostedService<DiscordBotHostedService>();

            if (enableMail)
                services.AddHostedService<SylvanMailHostedService>();
        }

        private void AddFeatures(IConfiguration configuration, bool enableMail)
        {
            services.AddSingleton<PollService>();
            services.AddSingleton<PollRuntime>();
            services.AddHostedService(sp => sp.GetRequiredService<PollRuntime>());

            services.AddSingleton<CrabGame>();
            services.AddSingleton<CrabRecords>();
            services.AddSingleton<CrabControls>();
            services.AddSingleton<CrabIcons>();
            services.AddSingleton<CrabDelivery>();
            services.AddSingleton<CrabPublisher>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<CrabPublisher>());
            services.AddHostedService(sp => sp.GetRequiredService<CrabPublisher>());

            services.AddSingleton<RpsGames>();
            services.AddHostedService<RpsExpiryWorker>();

            services.AddSingleton<SealHuntWorker>();
            services.AddHostedService(sp => sp.GetRequiredService<SealHuntWorker>());

            services.AddSingleton<AnnouncementRuntime>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<AnnouncementRuntime>());
            services.AddHostedService(sp => sp.GetRequiredService<AnnouncementRuntime>());

            services.AddSingleton<ActivityService>();
            services.AddSingleton<ActivityWorker>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<ActivityWorker>());
            services.AddHostedService(sp => sp.GetRequiredService<ActivityWorker>());
            services.AddSingleton<AutomodBanEnforcement>();
            services.AddSingleton<AutomodManagement>();
            services.AddSingleton<AutomodRuntime>();
            services.AddHostedService(sp => sp.GetRequiredService<AutomodRuntime>());
            services.AddSingleton<AutomodGatewayHandler>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<AutomodGatewayHandler>());

            if (enableMail)
                services.AddOptions<SylvanMailOptions>()
                    .Bind(configuration.GetSection(SylvanMailOptions.SectionName))
                    .Validate(options => !string.IsNullOrWhiteSpace(options.Token), "ModMail token is required.")
                    .Validate(options => options.BotId != 0, "ModMail bot ID is required.")
                    .ValidateOnStart();

            services.AddSingleton<SylvanMailClient>();

            services.AddSingleton<TicketBoundary>();
            services.AddScoped<TicketExpiry>();
            services.AddScoped<TicketTimeoutEnforcement>();
            services.AddSingleton<TicketEditors>();
            services.AddScoped<TicketPublisher>();
            services.AddScoped<TicketReminders>();
            services.AddScoped<TicketCoordinator>();
            services.AddSingleton<TicketReviewSummary>();
            services.AddSingleton<TicketDeliveryWorker>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<TicketDeliveryWorker>());
            services.AddHostedService(sp => sp.GetRequiredService<TicketDeliveryWorker>());
            services.AddSingleton<TicketWorker>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<TicketWorker>());
            services.AddHostedService(sp => sp.GetRequiredService<TicketWorker>());
            services.AddSingleton<IDiscordGatewayHandler, TicketReactionGatewayHandler>();

            services.AddSingleton<ISylvanMailDiscord, SylvanMailDiscord>();
            services.AddSingleton<ISylvanMailDrafts, SylvanMailDrafts>();
            services.AddSingleton<ISylvanMailForum, SylvanMailForum>();
            services.AddSingleton<SylvanMailReporting>();
            services.AddSingleton<SylvanMailLocks>();
            services.AddSingleton<SylvanMailConfiguration>();
            services.AddSingleton<SylvanMailDraftWorkflow>();
            services.AddSingleton<SylvanMailConversations>();
            services.AddSingleton<SylvanMailWorkflow>();
            services.AddSingleton<SylvanMailLifecycle>();
            services.AddSingleton<SylvanMailSilences>();

            if (enableMail)
            {
                services.AddSingleton<SylvanMailMaintenance>();
                services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<SylvanMailMaintenance>());
                services.AddHostedService(sp => sp.GetRequiredService<SylvanMailMaintenance>());
                services.AddSingleton<SylvanMailGatewayHandler>();
                services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<SylvanMailGatewayHandler>());
                services.AddHostedService(sp => sp.GetRequiredService<SylvanMailGatewayHandler>());
            }

            services.AddWorkingHours();

            services.AddSingleton<RolePersistenceWorker>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<RolePersistenceWorker>());
            services.AddHostedService(sp => sp.GetRequiredService<RolePersistenceWorker>());

            services.AddSingleton<RoleReactionRuntime>();
            services.AddSingleton<RoleReactionConfiguration>();
            services.AddSingleton<RoleReactionCoordinator>();
            services.AddSingleton<RoleReactionGatewayHandler>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<RoleReactionGatewayHandler>());
            services.AddHostedService(sp => sp.GetRequiredService<RoleReactionGatewayHandler>());

            services.AddSingleton<SpamDetector>();
            services.AddSingleton<SpamSettingsService>();

            services.AddSingleton<DiscordGuildEmojiImporter>();
            services.AddModerationLogging(configuration);
            services.AddSingleton<SpamGatewayHandler>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<SpamGatewayHandler>());

            services.AddScoped<RoleColourOperations>();
            services.AddSingleton<RoleColourReconciler>();
            services.AddSingleton<RoleColourGatewayHandler>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<RoleColourGatewayHandler>());
        }

        private void AddModerationLogging(IConfiguration configuration)
        {
            services
                .AddOptions<LoggingOptions>()
                .Bind(configuration.GetSection(LoggingOptions.SectionName))
                .Validate(options => options.MaxAttachmentCountPerMessage >= 0, "Logging max attachment count per message must not be negative.")
                .Validate(
                    options => options.MaxAttachmentBytesPerAttachment >= 0,
                    "Logging max attachment bytes per attachment must not be negative.")
                .ValidateOnStart();

            services.AddSingleton<IMessageCachePersistence, PostgresMessageCachePersistence>();
            services.AddSingleton<MessageSnapshotCache>();
            services.AddSingleton<MessageCacheMaintenanceWorker>();
            services.AddHostedService(sp => sp.GetRequiredService<MessageCacheMaintenanceWorker>());
            services.AddSingleton<LoggingScopeResolver>();
            services.AddSingleton<ModerationAuditLookup>();
            services.AddSingleton<ModerationLogPublisher>();
            services.AddSingleton<ModerationLoggingGatewayHandler>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<ModerationLoggingGatewayHandler>());
            services.AddHostedService(sp => sp.GetRequiredService<ModerationLoggingGatewayHandler>());
        }

        private void AddWorkingHours()
        {
            services.AddSingleton<WorkingHoursGuildRules>();
            services.AddSingleton<WorkingHoursReconciler>();
            services.AddSingleton<WorkingHoursConfigurationView>();
            services.AddSingleton<WorkingHoursConfiguration>();
            services.AddSingleton<WorkingHoursSchedules>();
            services.AddHostedService<WorkingHoursWorker>();
        }

        private void AddPersistence(IConfiguration configuration)
        {
            var connectionString = PostgresConnectionStringBuilder.Build(configuration);

            services.AddDbContextFactory<BotDbContext>(options =>
                options.UseNpgsql(
                    connectionString,
                    postgres => postgres.MigrationsAssembly("SylvanBot")));
        }

        private void AddDiscord(IConfiguration configuration)
        {
            services
                .AddOptions<DiscordOptions>()
                .Bind(configuration.GetSection(DiscordOptions.SectionName))
                .Validate(options => !string.IsNullOrWhiteSpace(options.Token), "Discord token is required.")
                .Validate(options => options.MessageCacheSize is >= 0 and <= 50000, "Discord message cache size must be between 0 and 50000.")
                .ValidateOnStart();

            services.AddSingleton<MessageUpdateGatewayAdapter>();

            services.AddSingleton(sp =>
            {
                DiscordOptions options = sp.GetRequiredService<IOptions<DiscordOptions>>().Value;

                return new DiscordSocketClient(
                    new DiscordSocketConfig
                    {
                        AlwaysDownloadUsers = true,
                        MessageCacheSize = options.MessageCacheSize,
                        WebSocketProvider = sp.GetRequiredService<MessageUpdateGatewayAdapter>().CreateWebSocket,
                        GatewayIntents =
                            GatewayIntents.Guilds
                            | GatewayIntents.DirectMessages
                            | GatewayIntents.GuildMembers
                            | GatewayIntents.GuildVoiceStates
                            | GatewayIntents.GuildBans
                            | GatewayIntents.GuildMessages
                            | GatewayIntents.GuildMessageReactions
                            | GatewayIntents.MessageContent,
                    });
            });

            services.AddSingleton(sp => new InteractionService(
                sp.GetRequiredService<DiscordSocketClient>(),
                new InteractionServiceConfig { AutoServiceScopes = true, ThrowOnError = false, EnableAutocompleteHandlers = true }
            ));

            services.AddSingleton<InteractionDiagnostics>();
            services.AddSingleton<InteractionCommandRegistrar>();
            services.AddSingleton<DiscordInteractionHandler>();
            services.AddSingleton<IDiscordGatewayHandler>(sp => sp.GetRequiredService<DiscordInteractionHandler>());
            services.AddSingleton<HttpClient>();
            services.AddSingleton<IDiscordClient>(sp => sp.GetRequiredService<DiscordSocketClient>());
            // Subscribe to readiness before the gateway starts.
            services.AddHostedService<MessageCacheSamplingWorker>();
        }
    }
}