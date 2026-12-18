namespace TicketForge.Domain.Events;

/// <summary>Input used to define a price tier when creating an event (front rows first).</summary>
public sealed record PriceTierSpec(string Name, int RowCount, long PriceMinor);

/// <summary>A band of consecutive rows sharing one price. Tiers are ordered front (row A) to back.</summary>
public sealed class PriceTier
{
    public const int NameMaxLength = 40;

    private PriceTier()
    {
        Name = string.Empty;
        FirstRow = string.Empty;
        LastRow = string.Empty;
    }

    internal PriceTier(int position, string name, int rowCount, long priceMinor, string firstRow, string lastRow)
    {
        Position = position;
        Name = name;
        RowCount = rowCount;
        PriceMinor = priceMinor;
        FirstRow = firstRow;
        LastRow = lastRow;
    }

    /// <summary>Zero-based order of the tier from the stage.</summary>
    public int Position { get; private set; }

    public string Name { get; private set; }

    public int RowCount { get; private set; }

    public long PriceMinor { get; private set; }

    public string FirstRow { get; private set; }

    public string LastRow { get; private set; }
}
