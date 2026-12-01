using Ledger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Api.Persistence.Configurations;

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    /// <summary>Name of the shadow concurrency-token property (SQL Server <c>rowversion</c>).</summary>
    public const string RowVersion = "RowVersion";

    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("Accounts");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();

        // Get-only properties are not mapped by convention, so every column is listed explicitly.
        builder.Property(a => a.Code).HasMaxLength(Account.MaxCodeLength).IsUnicode(false).IsRequired();
        builder.Property(a => a.Name).HasMaxLength(Account.MaxNameLength).IsRequired();
        builder.Property(a => a.Type).IsRequired();
        builder.Property(a => a.Currency).IsRequired();
        builder.Property(a => a.AllowNegativeBalance).IsRequired();
        builder.Property(a => a.Balance).IsRequired();
        builder.Property(a => a.CreatedAt).IsRequired();

        // Optimistic concurrency: SQL Server changes the rowversion on every update and EF adds
        // "WHERE RowVersion = @original" to each UPDATE. It is a shadow property so the domain model
        // does not carry a persistence detail.
        builder.Property<byte[]>(RowVersion).IsRowVersion();

        builder.HasIndex(a => a.Code).IsUnique();
    }
}
