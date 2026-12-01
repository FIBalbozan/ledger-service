using Ledger.Api.Features.Idempotency;
using Ledger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Api.Persistence.Configurations;

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public const string PrimaryKeyName = "PK_IdempotencyRecords";

    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("IdempotencyRecords");

        // The key alone is the primary key: a key identifies one operation, whatever endpoint it was sent to
        // (reusing it on another endpoint is a fingerprint mismatch). With authenticated clients this would
        // become (ClientId, Key) so that clients cannot collide with each other.
        builder.HasKey(r => r.Key).HasName(PrimaryKeyName);
        builder.Property(r => r.Key).HasMaxLength(IdempotencyRecord.MaxKeyLength).IsUnicode(false);

        builder.Property(r => r.RequestFingerprint).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(r => r.StatusCode).IsRequired();
        builder.Property(r => r.ResponseBody).IsRequired();
        builder.Property(r => r.Location).HasMaxLength(200).IsRequired();
        builder.Property(r => r.CreatedAt).IsRequired();

        builder.HasOne<JournalEntry>()
            .WithMany()
            .HasForeignKey(r => r.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);

        // For a future retention job ("delete records older than N days").
        builder.HasIndex(r => r.CreatedAt);
    }
}
