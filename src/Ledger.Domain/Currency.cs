using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Ledger.Domain;

/// <summary>
/// An ISO 4217 currency. Only currencies in the supported table can be created, so every
/// <see cref="Currency"/> instance is known to be valid and to have a known number of minor units.
/// </summary>
/// <remarks>
/// The table is intentionally small. Supporting the full ISO list (and its occasional changes) would
/// be a reference-data concern, not something to hard-code in the domain.
/// </remarks>
public sealed record Currency
{
    // Code -> number of minor units (decimal places). Includes 0- and 3-decimal currencies on purpose:
    // the ledger never assumes "two decimals".
    private static readonly FrozenDictionary<string, int> Supported = new Dictionary<string, int>
    {
        ["EUR"] = 2,
        ["USD"] = 2,
        ["GBP"] = 2,
        ["CHF"] = 2,
        ["SEK"] = 2,
        ["NOK"] = 2,
        ["DKK"] = 2,
        ["PLN"] = 2,
        ["CZK"] = 2,
        ["HUF"] = 2,
        ["RON"] = 2,
        ["TRY"] = 2,
        ["JPY"] = 0,
        ["KWD"] = 3,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private Currency(string code, int minorUnits)
    {
        Code = code;
        MinorUnits = minorUnits;
    }

    /// <summary>Three-letter upper-case ISO 4217 code, e.g. <c>EUR</c>.</summary>
    public string Code { get; }

    /// <summary>Number of decimal places of the minor unit (EUR = 2 cents, JPY = 0, KWD = 3 fils).</summary>
    public int MinorUnits { get; }

    public static IEnumerable<string> SupportedCodes => Supported.Keys;

    /// <summary>Creates a currency from its ISO code. Codes are case-sensitive: <c>eur</c> is rejected.</summary>
    public static Currency FromCode(string? code)
    {
        if (!TryFromCode(code, out var currency))
        {
            throw new DomainException(DomainErrors.InvalidCurrency, $"'{code}' is not a supported ISO 4217 currency code.");
        }

        return currency;
    }

    public static bool TryFromCode(string? code, [NotNullWhen(true)] out Currency? currency)
    {
        if (code is not null && Supported.TryGetValue(code, out var minorUnits))
        {
            currency = new Currency(code, minorUnits);
            return true;
        }

        currency = null;
        return false;
    }

    public override string ToString() => Code;
}
