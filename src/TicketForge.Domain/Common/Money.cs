using System.Globalization;

namespace TicketForge.Domain.Common;

/// <summary>
/// An amount of money held in minor units (e.g. cents) to avoid floating point rounding.
/// Currency is an upper-case ISO 4217 code. Only two-decimal currencies are supported.
/// </summary>
public readonly record struct Money
{
    private static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
    {
        ["ZAR"] = "R",
        ["USD"] = "$",
        ["EUR"] = "€",
        ["GBP"] = "£",
    };

    public Money(long minorUnits, string currency)
    {
        if (minorUnits < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minorUnits), minorUnits, "Money cannot be negative.");
        }

        if (!IsValidCurrency(currency))
        {
            throw new ArgumentException($"'{currency}' is not a valid ISO 4217 currency code.", nameof(currency));
        }

        MinorUnits = minorUnits;
        Currency = currency;
    }

    public long MinorUnits { get; }

    public string Currency { get; }

    public decimal Amount => MinorUnits / 100m;

    public static Money Zero(string currency) => new(0, currency);

    /// <summary>Creates money from a major-unit decimal (e.g. 450.50). Rejects more than two decimal places.</summary>
    public static Money FromDecimal(decimal amount, string currency)
    {
        var minor = amount * 100m;
        if (minor != decimal.Truncate(minor))
        {
            throw new ArgumentException("Amounts may have at most two decimal places.", nameof(amount));
        }

        if (minor > long.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "Amount is too large.");
        }

        return new Money((long)minor, currency);
    }

    public static bool IsValidCurrency(string? currency) =>
        currency is { Length: 3 } && currency.All(c => c is >= 'A' and <= 'Z');

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(checked(MinorUnits + other.MinorUnits), Currency);
    }

    public Money Multiply(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);
        return new Money(checked(MinorUnits * quantity), Currency);
    }

    public static Money Sum(IEnumerable<Money> values, string currency)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.Aggregate(Zero(currency), static (total, next) => total.Add(next));
    }

#pragma warning disable CA2225 // Add/Multiply are the named alternates
    public static Money operator +(Money left, Money right) => left.Add(right);
#pragma warning restore CA2225

    /// <summary>Human readable, culture-invariant format, e.g. "R1,250.00".</summary>
    public override string ToString()
    {
        var number = Amount.ToString("#,##0.00", CultureInfo.InvariantCulture);
        return Symbols.TryGetValue(Currency, out var symbol) ? $"{symbol}{number}" : $"{Currency} {number}";
    }

    private void EnsureSameCurrency(Money other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Cannot combine {Currency} with {other.Currency}.");
        }
    }
}
