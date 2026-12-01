using Ledger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Api.Persistence.Configurations;

internal sealed class JournalLineConfiguration : IEntityTypeConfiguration<JournalLine>
{
    public void Configure(EntityTypeBuilder<JournalLine> builder)
    {
        builder.ToTable("JournalLines", t => t.HasCheckConstraint("CK_JournalLines_Amount_Positive", "[Amount] > 0"));
        builder.HasKey(l => new { l.EntryId, l.LineNumber });

        builder.Property(l => l.EntryId).IsRequired();
        builder.Property(l => l.LineNumber).IsRequired();
        builder.Property(l => l.AccountId).IsRequired();
        builder.Property(l => l.Direction).IsRequired();
        builder.Property(l => l.Amount).IsRequired();

        builder.HasOne<Account>()
            .WithMany()
            .HasForeignKey(l => l.AccountId)
            .OnDelete(DeleteBehavior.Restrict);

        // Account statements read "all lines of account X" and reconciliation sums them per account.
        // Including Direction and Amount lets both queries be answered from the index alone.
        builder.HasIndex(l => new { l.AccountId, l.EntryId })
            .IncludeProperties(l => new { l.Direction, l.Amount });

        // The domain allows each account once per entry; the database guarantees it too.
        builder.HasIndex(l => new { l.EntryId, l.AccountId }).IsUnique();
    }
}
