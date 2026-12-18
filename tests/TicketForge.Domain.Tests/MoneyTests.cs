using TicketForge.Domain.Common;

namespace TicketForge.Domain.Tests;

public class MoneyTests
{
    [Fact]
    public void Constructor_stores_minor_units_and_currency()
    {
        var money = new Money(12_345, "ZAR");

        Assert.Equal(12_345, money.MinorUnits);
        Assert.Equal("ZAR", money.Currency);
        Assert.Equal(123.45m, money.Amount);
    }

    [Fact]
    public void Negative_amounts_are_rejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Money(-1, "ZAR"));

    [Theory]
    [InlineData("zar")]
    [InlineData("ZA")]
    [InlineData("ZARR")]
    [InlineData("Z1R")]
    [InlineData("")]
    public void Invalid_currency_codes_are_rejected(string currency) =>
        Assert.Throws<ArgumentException>(() => new Money(100, currency));

    [Fact]
    public void Null_currency_is_rejected() =>
        Assert.Throws<ArgumentException>(() => new Money(100, null!));

    [Theory]
    [InlineData("450", 45_000)]
    [InlineData("450.5", 45_050)]
    [InlineData("0.01", 1)]
    [InlineData("0", 0)]
    public void FromDecimal_converts_to_minor_units(string amount, long expected) =>
        Assert.Equal(expected, Money.FromDecimal(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), "ZAR").MinorUnits);

    [Fact]
    public void FromDecimal_rejects_more_than_two_decimal_places() =>
        Assert.Throws<ArgumentException>(() => Money.FromDecimal(1.005m, "ZAR"));

    [Fact]
    public void Add_and_operator_sum_amounts_in_the_same_currency()
    {
        var a = new Money(1_000, "ZAR");
        var b = new Money(250, "ZAR");

        Assert.Equal(new Money(1_250, "ZAR"), a.Add(b));
        Assert.Equal(new Money(1_250, "ZAR"), a + b);
    }

    [Fact]
    public void Adding_different_currencies_throws() =>
        Assert.Throws<InvalidOperationException>(() => new Money(1, "ZAR").Add(new Money(1, "USD")));

    [Fact]
    public void Multiply_scales_the_amount()
    {
        Assert.Equal(new Money(3_000, "ZAR"), new Money(1_000, "ZAR").Multiply(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Money(1_000, "ZAR").Multiply(-1));
    }

    [Fact]
    public void Arithmetic_overflow_is_detected() =>
        Assert.Throws<OverflowException>(() => new Money(long.MaxValue, "ZAR").Add(new Money(1, "ZAR")));

    [Fact]
    public void Sum_of_nothing_is_zero()
    {
        Assert.Equal(Money.Zero("ZAR"), Money.Sum([], "ZAR"));
        Assert.Equal(new Money(600, "ZAR"), Money.Sum([new Money(100, "ZAR"), new Money(500, "ZAR")], "ZAR"));
    }

    [Theory]
    [InlineData(125_000, "ZAR", "R1,250.00")]
    [InlineData(5, "USD", "$0.05")]
    [InlineData(100_000_000, "EUR", "€1,000,000.00")]
    [InlineData(1_999, "GBP", "£19.99")]
    [InlineData(100, "CHF", "CHF 1.00")]
    public void ToString_formats_with_symbol_and_two_decimals(long minor, string currency, string expected) =>
        Assert.Equal(expected, new Money(minor, currency).ToString());

    [Fact]
    public void Equal_values_are_equal() =>
        Assert.Equal(new Money(100, "ZAR"), new Money(100, "ZAR"));
}
