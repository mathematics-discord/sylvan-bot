using Microsoft.EntityFrameworkCore;
using SylvanBot.Application.Features.Activity;
using SylvanBot.Application.Features.Announcements;
using SylvanBot.Application.Features.Automod;
using SylvanBot.Application.Features.Crabs;
using SylvanBot.Application.Features.Logging;
using SylvanBot.Application.Features.MessageCache;
using SylvanBot.Application.Features.Moderation;
using SylvanBot.Application.Features.Polls;
using SylvanBot.Application.Features.RoleColours;
using SylvanBot.Application.Features.RolePersistence;
using SylvanBot.Application.Features.RoleReactions;
using SylvanBot.Application.Features.Rps;
using SylvanBot.Application.Features.SealHunts;
using SylvanBot.Application.Features.SylvanMail;
using SylvanBot.Application.Features.Tickets;
using SylvanBot.Application.Features.WorkingHours;

namespace SylvanBot.Application.Infrastructure.Data;

/// <summary>
///     Entity Framework Core database context for SylvanBot persistence.
/// </summary>
public sealed class BotDbContext(DbContextOptions<BotDbContext> options) : DbContext(options)
{
    public DbSet<AnnouncementSettings> AnnouncementSettings => Set<AnnouncementSettings>();

    public DbSet<ActivitySettings> ActivitySettings => Set<ActivitySettings>();
    public DbSet<ActivityWeight> ActivityWeights => Set<ActivityWeight>();
    public DbSet<ActivityMember> ActivityMembers => Set<ActivityMember>();
    public DbSet<ActivityAward> ActivityAwards => Set<ActivityAward>();

    public DbSet<AutomodBan> AutomodBans => Set<AutomodBan>();

    public DbSet<AutomodSettings> AutomodSettings => Set<AutomodSettings>();

    public DbSet<AutomodRule> AutomodRules => Set<AutomodRule>();

    public DbSet<AutomodExemptRole> AutomodExemptRoles => Set<AutomodExemptRole>();

    /// <summary>Permanent officers keyed by guild and service number.</summary>
    public DbSet<Crab> Crabs => Set<Crab>();

    /// <summary>Guild appointment history including the open term.</summary>
    public DbSet<CrabTenure> CrabTenures => Set<CrabTenure>();

    /// <summary>Named promotions awaiting confirmed Gazette coverage.</summary>
    public DbSet<CrabPromotion> CrabPromotions => Set<CrabPromotion>();

    /// <summary>Cooldowns and personal records for each guild’s callers.</summary>
    public DbSet<CrabPlayer> CrabPlayers => Set<CrabPlayer>();

    /// <summary>Play destinations and the guild’s durable publication checkpoint.</summary>
    public DbSet<CrabSettings> CrabSettings => Set<CrabSettings>();

    /// <summary>Circulation choices survive role deletion and do not require a player record.</summary>
    public DbSet<GazetteSubscriber> GazetteSubscribers => Set<GazetteSubscriber>();

    /// <summary>Closed days retained for publication and repair.</summary>
    public DbSet<CrabEdition> CrabEditions => Set<CrabEdition>();

    public DbSet<TicketConfiguration> TicketConfigurations => Set<TicketConfiguration>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<TicketModerator> TicketModerators => Set<TicketModerator>();

    public DbSet<CachedMessage> CachedMessages => Set<CachedMessage>();

    public DbSet<SylvanMailSettings> SylvanMailSettings => Set<SylvanMailSettings>();

    public DbSet<SylvanMailConversation> SylvanMailConversations => Set<SylvanMailConversation>();

    public DbSet<SylvanMailSilence> SylvanMailSilences => Set<SylvanMailSilence>();

    public DbSet<SylvanMailOperation> SylvanMailOperations => Set<SylvanMailOperation>();

    public DbSet<WorkingHoursPreference> WorkingHours => Set<WorkingHoursPreference>();

    public DbSet<WorkingHoursSettings> WorkingHoursSettings => Set<WorkingHoursSettings>();

    public DbSet<ImageSpamSettings> ImageSpamSettings => Set<ImageSpamSettings>();

    public DbSet<LoggingConfiguration> LoggingConfigurations => Set<LoggingConfiguration>();

    public DbSet<LoggingExcludedChannel> LoggingExcludedChannels => Set<LoggingExcludedChannel>();

    public DbSet<RoleColourOption> RoleColourOptions => Set<RoleColourOption>();

    public DbSet<RoleReaction> RoleReactions => Set<RoleReaction>();

    public DbSet<PersistentRole> PersistentRoles => Set<PersistentRole>();

    public DbSet<PendingRole> PendingRoles => Set<PendingRole>();

    public DbSet<StaffPoll> Polls => Set<StaffPoll>();
    public DbSet<PollVote> PollVotes => Set<PollVote>();

    public DbSet<RpsMatch> RpsMatches => Set<RpsMatch>();
    public DbSet<RpsPlayer> RpsPlayers => Set<RpsPlayer>();

    public DbSet<SealHunt> SealHunts => Set<SealHunt>();

    public DbSet<SealDestination> SealDestinations => Set<SealDestination>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<ulong>().HaveConversion<long>();
        configurationBuilder.Properties<ulong?>().HaveConversion<long?>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RpsMatch>()
            .HasIndex(match => new { match.GuildId, match.ChallengerId, match.Status });

        modelBuilder.Entity<RpsMatch>()
            .HasIndex(match => new { match.CardClosed, match.Status, match.ExpiresAt });

        modelBuilder.Entity<SealHunt>()
            .HasKey(hunt => hunt.GuildId)
            .HasName("seal_hunts_pkey");

        modelBuilder.Entity<SealDestination>()
            .HasKey(destination => new { destination.GuildId, destination.DestinationId })
            .HasName("seal_destinations_pkey");

        modelBuilder.HasSequence<long>("ticket_numbers");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BotDbContext).Assembly);
    }
}