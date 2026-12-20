using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Maps permanent service numbers, unique tie positions, and all-or-none attribution.</summary>
public sealed class CrabConfiguration : IEntityTypeConfiguration<Crab>
{
    /// <summary>Maps optional service data to nullable columns on the officer row.</summary>
    /// <param name="builder">The officer mapping for this model.</param>
    public void Configure(EntityTypeBuilder<Crab> builder)
    {
        builder.ToTable(
            "crabs",
            table =>
            {
                table.HasCheckConstraint("CK_crabs_name", """num_nonnulls("Name", "NamedBy", "NamedAtUtc") IN (0, 3)""");
                table.HasCheckConstraint("CK_crabs_offer", """("OfferId" IS NULL) = ("OfferExpiresUtc" IS NULL)""");
                table.HasCheckConstraint("CK_crabs_adjustment", """
                    "Adjustment" >= 0 AND ("Active" OR "Adjustment" = 0)
                    AND "CareerHigh" BETWEEN -1 AND 10 AND (NOT "Active" OR "CareerHigh" >= 0)
                    """);
                table.HasCheckConstraint("CK_crabs_bounds", """
                    "ServiceNumber" BETWEEN 1 AND 5000 AND "TiePosition" BETWEEN 1 AND 5000
                    """);
            });

        builder.HasKey(crab => new { crab.GuildId, crab.ServiceNumber });

        builder.HasIndex(crab => new { crab.GuildId, crab.TiePosition })
            .IsUnique();

        builder.HasIndex(crab => new { crab.GuildId, crab.StoredNamer });

        builder.Ignore(crab => crab.Name);
        builder.Ignore(crab => crab.NamedBy);
        builder.Ignore(crab => crab.NamedAtUtc);
        builder.Ignore(crab => crab.FirstSeenUtc);

        builder.Property(crab => crab.StoredName)
            .HasColumnName(nameof(Crab.Name));

        builder.Property(crab => crab.StoredNamer)
            .HasColumnName(nameof(Crab.NamedBy));

        builder.Property(crab => crab.StoredNamingTime)
            .HasColumnName(nameof(Crab.NamedAtUtc));

        builder.Property(crab => crab.StoredFirstSighting)
            .HasColumnName(nameof(Crab.FirstSeenUtc));
    }
}