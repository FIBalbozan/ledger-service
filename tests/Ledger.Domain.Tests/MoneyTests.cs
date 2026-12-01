namespace Ledger.Domain.Tests;

public class MoneyTests
{
    [Theory]
    [InlineData(1L)]
    [InlineData(Money.MaxAmount)]
    public void Amounts_within_limits_are_valid(long amount) =>
        Should.NotThrow(() => Money.EnsureValidAmount(amount));

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(Money.MaxAmount + 1)]
    [InlineData(long.MaxValue)]
    public void Zero_negative_and_too_large_amounts_are_rejected(long amount) =>
        Should.Throw<DomainException>(() => Money.EnsureValidAmount(amount)).Code.ShouldBe(DomainErrors.InvalidAmount);

    [Fact]
    public void Max_amount_is_exactly_representable_as_a_double()
    {
        // This is why the limit exists: JSON numbers are doubles in JavaScript clients.
        ((long)(double)Money.MaxAmount).ShouldBe(Money.MaxAmount);
        ((long)(double)(Money.MaxAmount + 2)).ShouldNotBe(Money.MaxAmount + 2);
    }
}
