using Ledger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Api.Persistence.Configurations;

internal sealed class JournalLineConfiguration : IEntityTypeConfiguration<JournalLine>
{
    /// <summary>Name of the shadow identity column that orders lines for keyset pagination.</summary>
    public const string Sequence = "Sequence";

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

        // Insertion order of lines, assigned by the database. It is the keyset for account statements:
        // unique and monotonic, unlike PostedAt (ties) or Guid ids (SQL Server sorts uniqueidentifier by
        // its last bytes). A persistence detail, so it is a shadow property, not part of the domain.
        builder.Property<long>(Sequence).UseIdentityColumn();
        builder.HasAlternateKey(Sequence);

        // Statements page through "lines of account X, newest first" and reconciliation sums lines per
        // account. With EntryId, Direction and Amount included, both are served by this index alone.
        builder.HasIndex(nameof(JournalLine.AccountId), Sequence)
            .IsDescending(false, true)
            .IncludeProperties(nameof(JournalLine.EntryId), nameof(JournalLine.Direction), nameof(JournalLine.Amount));

        // The domain allows each account once per entry; the database guarantees it too.
        builder.HasIndex(l => new { l.EntryId, l.AccountId }).IsUnique();
    }
}
