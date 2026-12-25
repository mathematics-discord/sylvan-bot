using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SylvanBot.Application.Features.SylvanMail;

public sealed class SylvanMailPersistence
    : IEntityTypeConfiguration<SylvanMailSettings>,
        IEntityTypeConfiguration<SylvanMailConversation>,
        IEntityTypeConfiguration<SylvanMailSilence>
{
    public void Configure(EntityTypeBuilder<SylvanMailSettings> builder)
    {
        builder.ToTable("sylvan_mail_settings", table => table.HasCheckConstraint("CK_sylvan_mail_single_destination", "\"Slot\" = 1"));
        builder.HasKey(item => item.GuildId);

        builder.Property(item => item.GuildId).ValueGeneratedNever();

        builder.Property(item => item.CloseAfterHours).HasDefaultValue(24);

        builder.HasIndex(item => item.Slot).IsUnique();

        builder.HasIndex(item => item.ForumId).IsUnique();
    }

    public void Configure(EntityTypeBuilder<SylvanMailConversation> builder)
    {
        builder.ToTable("sylvan_mail_conversations");
        builder.HasKey(item => item.Id);

        builder.Property(item => item.Number).UseIdentityByDefaultColumn();

        builder.HasIndex(item => item.Number).IsUnique();

        builder
            .HasIndex(item => new { item.GuildId, item.ForumId, item.UserId })
            .IsUnique()
            .HasFilter("NOT \"Retired\"");

        builder.HasIndex(item => item.ThreadId).IsUnique();
    }

    public void Configure(EntityTypeBuilder<SylvanMailSilence> builder)
    {
        builder.ToTable("sylvan_mail_silences");
        builder.HasKey(item => item.Id);
        builder.HasIndex(item => new { item.GuildId, item.UserId, item.StartedAt });
        builder.HasIndex(item => new { item.EndedAt, item.ExpiresAt });
    }
}