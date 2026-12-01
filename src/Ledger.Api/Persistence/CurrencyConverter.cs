using Ledger.Domain;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Ledger.Api.Persistence;

internal sealed class CurrencyConverter() : ValueConverter<Currency, string>(
    currency => currency.Code,
    code => Currency.FromCode(code));
