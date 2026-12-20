using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Maps command history with a single open term per guild.</summary>
public sealed class CrabTenureConfiguration : IEntityTypeConfiguration<CrabTenure>
{
    /// <summary>Protects the holder reference and enforces uniqueness of the open tenure.</summary>
    /// <param name="builder">The tenure mapping for this model.</param>
    public void Configure(EntityTypeBuilder<CrabTenure> builder)
    {
        builder.ToTable("crab_tenures");
        builder.HasKey(term => new { term.GuildId, term.Sequence });
        builder.HasIndex(term => new { term.GuildId, term.StartedAtUtc });

        builder.HasIndex(term => term.GuildId)
            .IsUnique()
            .HasFilter("\"EndedAtUtc\" IS NULL");

        builder.HasOne<Crab>()
            .WithMany()
            .HasForeignKey(term => new { term.GuildId, term.Holder })
            .OnDelete(DeleteBehavior.Restrict);
    }
}