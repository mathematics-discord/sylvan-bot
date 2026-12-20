using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SylvanBot.Application.Features.Crabs;

public sealed class CrabTenureConfiguration : IEntityTypeConfiguration<CrabTenure>
{
    public void Configure(EntityTypeBuilder<CrabTenure> builder)
    {
        builder.ToTable("crab_tenures");
        builder.HasKey(term => new { term.GuildId, term.Sequence });
        builder.HasIndex(term => term.GuildId)
            .IsUnique()
            .HasFilter("\"EndedAtUtc\" IS NULL");
        builder.HasOne<Crab>()
            .WithMany()
            .HasForeignKey(term => new { term.GuildId, term.Holder })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
