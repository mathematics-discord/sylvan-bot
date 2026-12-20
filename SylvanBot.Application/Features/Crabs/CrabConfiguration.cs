using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SylvanBot.Application.Features.Crabs;

public sealed class CrabConfiguration : IEntityTypeConfiguration<Crab>
{
    public void Configure(EntityTypeBuilder<Crab> builder)
    {
        builder.ToTable("crabs", table => table.HasCheckConstraint(
            "CK_crabs_name",
            "num_nonnulls(\"Name\", \"NamedBy\", \"NamedAtUtc\") IN (0, 3)"));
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
