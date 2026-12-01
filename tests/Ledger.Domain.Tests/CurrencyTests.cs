namespace Ledger.Domain.Tests;

public class CurrencyTests
{
    [Theory]
    [InlineData("EUR", 2)]
    [InlineData("TRY", 2)]
    [InlineData("JPY", 0)]
    [InlineData("KWD", 3)]
    public void Supported_codes_are_created_with_their_minor_units(string code, int minorUnits)
    {
        var currency = Currency.FromCode(code);

        currency.Code.ShouldBe(code);
        currency.MinorUnits.ShouldBe(minorUnits);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("eur")]
    [InlineData("EURO")]
    [InlineData("XXX")]
    [InlineData(" EUR")]
    public void Unsupported_or_malformed_codes_are_rejected(string? code)
    {
        var ex = Should.Throw<DomainException>(() => Currency.FromCode(code));

        ex.Code.ShouldBe(DomainErrors.InvalidCurrency);
        Currency.TryFromCode(code, out _).ShouldBeFalse();
    }

    [Fact]
    public void Currencies_with_the_same_code_are_equal()
    {
        Currency.FromCode("EUR").ShouldBe(Currency.FromCode("EUR"));
        Currency.FromCode("EUR").ShouldNotBe(Currency.FromCode("USD"));
    }
}
