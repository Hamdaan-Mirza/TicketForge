using System.ComponentModel.DataAnnotations;
using System.Globalization;
using TicketForge.Domain.Reservations;

namespace TicketForge.Web.Hosting;

/// <summary>Configurable hold rules (section "Reservations").</summary>
public sealed class ReservationOptions
{
    public const string SectionName = "Reservations";

    [Range(1, 60)]
    public int HoldMinutes { get; set; } = 10;

    [Range(1, 20)]
    public int MaxSeatsPerHold { get; set; } = 8;

    [Range(0, 50)]
    public int MaxExtensions { get; set; } = 10;

    public HoldPolicy ToPolicy() => new()
    {
        Duration = TimeSpan.FromMinutes(HoldMinutes),
        MaxSeatsPerHold = MaxSeatsPerHold,
        MaxExtensions = MaxExtensions,
    };

    public static ReservationOptions Load(IConfiguration configuration)
    {
        var options = configuration.GetSection(SectionName).Get<ReservationOptions>() ?? new ReservationOptions();
        Validator.ValidateObject(options, new ValidationContext(options), validateAllProperties: true);
        return options;
    }
}

/// <summary>Auth endpoint throttling (section "RateLimiting").</summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    [Range(1, 10_000)]
    public int AuthPermitLimit { get; set; } = 10;

    [Range(1, 3600)]
    public int AuthWindowSeconds { get; set; } = 60;
}

/// <summary>
/// The UI shows and accepts times in one configured time zone (the venues' local time) because a
/// server-rendered page cannot know the browser's zone without JavaScript.
/// </summary>
public sealed class DisplayOptions
{
    public const string SectionName = "Display";

    public string TimeZoneId { get; set; } = "Africa/Johannesburg";

    public string TimeZoneLabel { get; set; } = "SAST";
}

public sealed class DisplayTime
{
    private readonly TimeZoneInfo _zone;

    public DisplayTime(DisplayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _zone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZoneId);
        Label = options.TimeZoneLabel;
    }

    public string Label { get; }

    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone);

    /// <summary>Converts a wall-clock time in the display zone to UTC. Returns false for times skipped by DST.</summary>
    public bool TryToUtc(DateTime local, out DateTime utc)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (_zone.IsInvalidTime(unspecified))
        {
            utc = default;
            return false;
        }

        utc = TimeZoneInfo.ConvertTimeToUtc(unspecified, _zone);
        return true;
    }

    /// <summary>e.g. "Fri 15 Jan 2027, 19:00 SAST".</summary>
    public string Format(DateTime utc) =>
        $"{ToLocal(utc).ToString("ddd d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)} {Label}";

    /// <summary>ISO 8601 value for the HTML &lt;time datetime&gt; attribute.</summary>
    public static string Iso(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
