using Ledger.Api.Features.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Api.Persistence.Configurations;

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();

        builder.Property(m => m.Type).HasMaxLength(100).IsUnicode(false).IsRequired();
        builder.Property(m => m.Payload).IsRequired();
        builder.Property(m => m.OccurredAt).IsRequired();
        builder.Property(m => m.ProcessedAt);
        builder.Property(m => m.Attempts).IsRequired();
        builder.Property(m => m.LastError).HasMaxLength(OutboxMessage.MaxErrorLength);
        builder.Property(m => m.NextAttemptAt);
        builder.Property(m => m.LockedUntil);
        builder.Property(m => m.LockedBy).HasMaxLength(200).IsUnicode(false);

        // The dispatcher only ever looks at pending messages, oldest first. A filtered index keeps that lookup
        // small no matter how many processed messages accumulate (until a retention job deletes them).
        builder.HasIndex(m => m.OccurredAt)
            .HasDatabaseName("IX_OutboxMessages_Pending")
            .HasFilter("[ProcessedAt] IS NULL")
            .IncludeProperties(m => new { m.NextAttemptAt, m.LockedUntil, m.Attempts });
    }
}
