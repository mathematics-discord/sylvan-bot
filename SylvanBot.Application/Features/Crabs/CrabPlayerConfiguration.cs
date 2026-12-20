using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Version zero also permits the pre-conversion rows read immediately after the schema upgrade.</summary>
public sealed class CrabPlayerConfiguration : IEntityTypeConfiguration<CrabPlayer>
{
    /// <summary>Preserves the difference between an unmeasured result and zero Distinction.</summary>
    public void Configure(EntityTypeBuilder<CrabPlayer> builder)
    {
        builder.ToTable("crab_players", table =>
        {
            table.HasCheckConstraint("CK_crab_players_distinction", """
                "BestDistinction" BETWEEN 0 AND 200000
                """);
            table.HasCheckConstraint("CK_crab_players_population", """
                ("BestScoringVersion" = 0 AND "BestNavySize" IS NULL AND "BestDistinction" IS NULL)
                OR ("BestScoringVersion" IN (1, 2) AND "BestNavySize" IS NOT NULL
                    AND ("BestScoringVersion" = 2 OR "BestNavySize" = 5000)
                    AND "BestNavySize" BETWEEN 200 AND 5000 AND "PersonalBest" BETWEEN 1 AND "BestNavySize"
                    AND "BestCp" > 0 AND "BestPositionSum" IS NOT NULL AND "BestAchievedAtUtc" IS NOT NULL
                    AND ("PersonalBest" = 1) = ("BestDistinction" IS NULL))
                """);
        });
    }
}
