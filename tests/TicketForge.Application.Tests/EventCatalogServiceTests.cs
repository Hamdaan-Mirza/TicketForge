using TicketForge.Application.Events;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;

namespace TicketForge.Application.Tests;

public sealed class EventCatalogServiceTests : IAsyncLifetime
{
    private TestDatabase _db = default!;

    public async Task InitializeAsync() => _db = await TestDatabase.CreateAsync();

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private Task<Result<Guid>> CreateAsync(CreateEventCommand command) =>
        _db.WithContextAsync(ctx => _db.Catalog(ctx).CreateAsync(command));

    private CreateEventCommand ValidCommand(params PriceTierInput[] tiers) => new(
        "Summer Jazz",
        "Live jazz",
        "Main Hall",
        _db.Time.GetUtcNow().AddDays(3),
        "zar",
        5,
        tiers.Length > 0 ? tiers : [new PriceTierInput("Premium", 1, 850m), new PriceTierInput("Standard", 2, 450.5m)]);

    [Fact]
    public async Task Create_persists_the_event_and_its_seating_plan()
    {
        var created = await CreateAsync(ValidCommand());
        Assert.True(created.IsSuccess);

        var detail = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).GetAsync(created.Value))).Value;

        Assert.Equal("Summer Jazz", detail.Name);
        Assert.Equal("ZAR", detail.Currency); // normalised
        Assert.True(detail.IsOnSale);
        Assert.Equal(15, detail.Seats.Count);
        Assert.Equal(15, detail.AvailableSeats);
        Assert.Equal(["A1", "A2", "A3", "A4", "A5", "B1"], detail.Seats.Take(6).Select(s => s.Label).ToArray());
        Assert.Collection(
            detail.Tiers,
            t => Assert.Equal(("Premium", "A", "A", "R850.00"), (t.Name, t.FirstRow, t.LastRow, t.Price.ToString())),
            t => Assert.Equal(("Standard", "B", "C", "R450.50"), (t.Name, t.FirstRow, t.LastRow, t.Price.ToString())));
        Assert.Equal(DateTimeKind.Utc, detail.StartsAtUtc.Kind);
    }

    [Theory]
    [InlineData("10.001")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("1000000.01")]
    public async Task Create_rejects_invalid_prices(string price)
    {
        var result = await CreateAsync(ValidCommand(new PriceTierInput("A", 1, decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture))));

        Assert.Equal(ErrorType.Validation, result.Error!.Type);
        Assert.True(result.Error.FieldErrors!.ContainsKey("Tiers[0].Price"));
    }

    [Fact]
    public async Task Create_returns_domain_validation_errors()
    {
        var result = await CreateAsync(ValidCommand() with { Name = "", StartsAt = _db.Time.GetUtcNow().AddDays(-1) });

        Assert.Equal(ErrorType.Validation, result.Error!.Type);
        Assert.Contains("Name", result.Error.FieldErrors!.Keys);
        Assert.Contains("StartsAtUtc", result.Error.FieldErrors!.Keys);
    }

    [Fact]
    public async Task Create_handles_missing_tiers()
    {
        var nullEntry = await CreateAsync(ValidCommand() with { Tiers = [null!] });
        Assert.True(nullEntry.Error!.FieldErrors!.ContainsKey("Tiers[0]"));

        var nullList = await CreateAsync(ValidCommand() with { Tiers = null! });
        Assert.True(nullList.Error!.FieldErrors!.ContainsKey("Tiers"));
    }

    [Fact]
    public async Task Create_converts_the_start_time_to_utc()
    {
        var local = new DateTimeOffset(2027, 3, 1, 19, 30, 0, TimeSpan.FromHours(2));
        var created = await CreateAsync(ValidCommand() with { StartsAt = local });

        var detail = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).GetAsync(created.Value))).Value;

        Assert.Equal(new DateTime(2027, 3, 1, 17, 30, 0, DateTimeKind.Utc), detail.StartsAtUtc);
    }

    [Fact]
    public async Task Get_returns_not_found_for_unknown_events()
    {
        var result = await _db.WithContextAsync(ctx => _db.Catalog(ctx).GetAsync(Guid.NewGuid()));
        Assert.Equal(EventErrors.NotFound, result.Error);
    }

    [Fact]
    public async Task Get_reports_sales_closed_after_the_start()
    {
        var id = await _db.CreateEventAsync(startsIn: TimeSpan.FromHours(1));
        _db.Time.Advance(TimeSpan.FromHours(1));

        var detail = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).GetAsync(id))).Value;

        Assert.False(detail.IsOnSale);
    }

    [Fact]
    public async Task List_returns_only_upcoming_events_soonest_first()
    {
        var later = await _db.CreateEventAsync("Later Show", startsIn: TimeSpan.FromDays(2));
        var sooner = await _db.CreateEventAsync("Sooner Show", startsIn: TimeSpan.FromDays(1));

        var page = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(null, 1, 10))).Value;
        Assert.Equal([sooner, later], page.Items.Select(e => e.Id).ToArray());

        _db.Time.Advance(TimeSpan.FromDays(1.5));
        page = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(null, 1, 10))).Value;
        Assert.Equal([later], page.Items.Select(e => e.Id).ToArray());
    }

    [Fact]
    public async Task List_pages_results()
    {
        for (var i = 1; i <= 3; i++)
        {
            await _db.CreateEventAsync($"Show {i}", startsIn: TimeSpan.FromDays(i));
        }

        var first = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(null, 1, 2))).Value;
        var second = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(null, 2, 2))).Value;
        var beyond = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(null, 3, 2))).Value;

        Assert.Equal(["Show 1", "Show 2"], first.Items.Select(e => e.Name).ToArray());
        Assert.Equal((3, 2, false, true), (first.TotalCount, first.TotalPages, first.HasPreviousPage, first.HasNextPage));
        Assert.Equal(["Show 3"], second.Items.Select(e => e.Name).ToArray());
        Assert.Equal((true, false), (second.HasPreviousPage, second.HasNextPage));
        Assert.Empty(beyond.Items);
    }

    [Theory]
    [InlineData(0, 10, "paging.invalid_page")]
    [InlineData(1, 0, "paging.invalid_page_size")]
    [InlineData(1, EventCatalogService.MaxPageSize + 1, "paging.invalid_page_size")]
    public async Task List_validates_paging(int page, int pageSize, string code)
    {
        var result = await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(null, page, pageSize));
        Assert.Equal(code, result.Error!.Code);
    }

    [Fact]
    public async Task List_rejects_overlong_search_text()
    {
        var result = await _db.WithContextAsync(ctx =>
            _db.Catalog(ctx).ListUpcomingAsync(new string('a', EventCatalogService.MaxSearchLength + 1), 1, 10));
        Assert.Equal("events.search_too_long", result.Error!.Code);
    }

    [Theory]
    [InlineData("jazz", "Jazz Night")]
    [InlineData("ARENA", "Rock 100%")]
    [InlineData("100%", "Rock 100%")]
    [InlineData("  night  ", "Jazz Night")]
    public async Task List_searches_name_and_venue_case_insensitively(string search, string expected)
    {
        await _db.CreateEventAsync("Jazz Night", venue: "Main Hall");
        await _db.CreateEventAsync("Rock 100%", venue: "City Arena");

        var page = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(search, 1, 10))).Value;

        Assert.Equal([expected], page.Items.Select(e => e.Name).ToArray());
    }

    [Theory]
    [InlineData("%")]
    [InlineData("_")]
    [InlineData("\\")]
    public async Task List_treats_like_wildcards_literally(string search)
    {
        await _db.CreateEventAsync("Jazz Night");

        var page = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(search, 1, 10))).Value;

        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task List_reports_availability_and_price_range()
    {
        var id = await _db.CreateEventAsync(seatsPerRow: 4, tiers: [new PriceTierInput("Front", 1, 300m), new PriceTierInput("Back", 1, 150m)]);
        var seats = await _db.SeatIdsAsync(id, "A1", "A2");
        await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", id, seats));

        var summary = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(null, 1, 10))).Value.Items.Single();
        Assert.Equal((8, 6), (summary.TotalSeats, summary.AvailableSeats));
        Assert.Equal(("R150.00", "R300.00"), (summary.FromPrice.ToString(), summary.ToPrice.ToString()));

        // Lapsed (but not yet swept) holds count as available.
        _db.Time.Advance(TimeSpan.FromMinutes(10));
        summary = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).ListUpcomingAsync(null, 1, 10))).Value.Items.Single();
        Assert.Equal(8, summary.AvailableSeats);
    }

    [Fact]
    public async Task Seat_map_shows_lapsed_holds_as_available()
    {
        var id = await _db.CreateEventAsync();
        var seats = await _db.SeatIdsAsync(id, "A1");
        await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", id, seats));

        var before = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).GetAsync(id))).Value;
        _db.Time.Advance(TimeSpan.FromMinutes(10));
        var after = (await _db.WithContextAsync(ctx => _db.Catalog(ctx).GetAsync(id))).Value;

        Assert.Equal(SeatStatus.Held, before.Seats.Single(s => s.Label == "A1").Status);
        Assert.Equal(SeatStatus.Available, after.Seats.Single(s => s.Label == "A1").Status);
    }
}
