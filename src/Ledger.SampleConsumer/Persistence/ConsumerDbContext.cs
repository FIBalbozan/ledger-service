using Microsoft.EntityFrameworkCore;

namespace Ledger.SampleConsumer.Persistence;

/// <summary>The consumer's own database: it never reads or writes the ledger's tables.</summary>
public sealed class ConsumerDbContext(DbContextOptions<ConsumerDbContext> options) : DbContext(options)
{
    public const string ProcessedMessagesPrimaryKey = "PK_ProcessedMessages";

    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    public DbSet<AccountActivity> AccountActivity => Set<AccountActivity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProcessedMessage>(b =>
        {
            b.ToTable("ProcessedMessages");
            b.HasKey(m => m.MessageId).HasName(ProcessedMessagesPrimaryKey);
            b.Property(m => m.MessageType).HasMaxLength(100).IsUnicode(false);
        });

        modelBuilder.Entity<AccountActivity>(b =>
        {
            b.ToTable("AccountActivity");
            b.HasKey(a => a.AccountId);
        });
    }
}

/// <summary>
/// Inbox row: "this MessageId has been handled". Inserted in the same transaction as the side effects, so a
/// message is either fully applied and recorded, or neither.
/// </summary>
public sealed class ProcessedMessage
{
    public Guid MessageId { get; set; }

    public string MessageType { get; set; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; set; }
}

/// <summary>A tiny read model: how many postings each account has received. Wrong if a message is applied twice.</summary>
public sealed class AccountActivity
{
    public Guid AccountId { get; set; }

    public int PostingCount { get; set; }

    public Guid LastTransactionId { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
