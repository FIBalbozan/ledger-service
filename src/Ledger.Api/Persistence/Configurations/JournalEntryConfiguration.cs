using Ledger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Api.Persistence.Configurations;

internal sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> builder)
    {
        builder.ToTable("JournalEntries");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();

        builder.Property(e => e.Description).HasMaxLength(JournalEntry.MaxDescriptionLength).IsRequired();
        builder.Property(e => e.Currency).IsRequired();
        builder.Property(e => e.PostedAt).IsRequired();
        builder.Property(e => e.ReversalOfEntryId);

        builder.HasMany(e => e.Lines)
            .WithOne()
            .HasForeignKey(l => l.EntryId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(e => e.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);

        // A reversal must point at an existing entry...
        builder.HasOne<JournalEntry>()
            .WithMany()
            .HasForeignKey(e => e.ReversalOfEntryId)
            .OnDelete(DeleteBehavior.Restrict);

        // ...and an entry can be reversed at most once. The domain cannot see other entries, so the
        // database enforces this; concurrent reversals of the same entry fail with a unique violation.
        builder.HasIndex(e => e.ReversalOfEntryId)
            .IsUnique()
            .HasFilter("[ReversalOfEntryId] IS NOT NULL");

        builder.HasIndex(e => e.PostedAt);
    }
}
