using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TicketForge.Application.Abstractions;
using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;
using TicketForge.Infrastructure.BackgroundJobs;
using TicketForge.Infrastructure.Persistence;

namespace TicketForge.Application.Tests;

/// <summary>Database-level guarantees: concurrency tokens, unique indexes, UTC round-trips, the sweeper.</summary>
public sealed class PersistenceTests : IAsyncLifetime
{
    private TestDatabase _db = default!;
    private Guid _eventId;

    public async Task InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync();
        _eventId = await _db.CreateEventAsync(seatsPerRow: 4, rows: 1);
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    [Fact]
    public async Task Stale_writes_are_detected_by_the_concurrency_token()
    {
        var ids = await _db.SeatIdsAsync(_eventId, "A1");
        var hold = (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, ids))).Value;

        // Request 1 reads the hold...
        await using var stale = _db.CreateContext();
        var staleHold = await stale.Holds.SingleAsync(h => h.Id == hold.Id);
        var staleSeats = await stale.Seats.Where(s => s.EventId == _eventId).ToListAsync();

        // ...request 2 extends it in the meantime...
        Assert.True((await _db.ReserveAsync(r => r.ExtendAsync("user-1", hold.Id))).IsSuccess);

        // ...so request 1's release must fail rather than silently overwrite.
        staleHold.Release(staleSeats, _db.Now);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => ((IAppDbContext)stale).SaveChangesAsync());
    }

    [Fact]
    public async Task The_database_allows_only_one_active_hold_per_customer_and_event()
    {
        await using (var first = _db.CreateContext())
        {
            var evt = await first.Events.SingleAsync(e => e.Id == _eventId);
            var seats = await first.Seats.Where(s => s.EventId == _eventId && s.Number == 1).ToListAsync();
            first.Holds.Add(Hold.Place(evt, "user-1", seats, _db.Now, _db.Policy).Value);
            await ((IAppDbContext)first).SaveChangesAsync();
        }

        // Bypass the service's check, as a race between two servers would.
        await using var second = _db.CreateContext();
        var evt2 = await second.Events.SingleAsync(e => e.Id == _eventId);
        var otherSeats = await second.Seats.Where(s => s.EventId == _eventId && s.Number == 2).ToListAsync();
        second.Holds.Add(Hold.Place(evt2, "user-1", otherSeats, _db.Now, _db.Policy).Value);

        await Assert.ThrowsAsync<UniqueConstraintViolationException>(() => ((IAppDbContext)second).SaveChangesAsync());
    }

    [Fact]
    public async Task The_unique_index_ignores_holds_that_are_no_longer_active()
    {
        var a1 = await _db.SeatIdsAsync(_eventId, "A1");
        var a2 = await _db.SeatIdsAsync(_eventId, "A2");
        var first = (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, a1))).Value;
        await _db.ReserveAsync(r => r.ReleaseAsync("user-1", first.Id));

        Assert.True((await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, a2))).IsSuccess);
    }

    [Fact]
    public async Task Date_times_round_trip_as_utc()
    {
        var ids = await _db.SeatIdsAsync(_eventId, "A1");
        var hold = (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, ids))).Value;

        var stored = await _db.HoldAsync(hold.Id);
        var seat = await _db.SeatAsync(_eventId, "A1");

        Assert.Equal(DateTimeKind.Utc, stored.ExpiresAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, stored.CreatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, seat.HeldUntilUtc!.Value.Kind);
        Assert.Equal(_db.Now.AddMinutes(10), stored.ExpiresAtUtc);
    }

    [Fact]
    public async Task Seat_ids_are_stored_as_a_json_collection()
    {
        var ids = await _db.SeatIdsAsync(_eventId, "A1", "A2", "A3");
        var hold = (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, ids))).Value;

        Assert.Equal(ids.Order(), (await _db.HoldAsync(hold.Id)).SeatIds.Order());
    }

    [Fact]
    public async Task Worker_sweeps_every_lapsed_hold_in_batches()
    {
        for (var i = 1; i <= 3; i++)
        {
            var ids = await _db.SeatIdsAsync(_eventId, $"A{i}");
            await _db.ReserveAsync(r => r.HoldSeatsAsync($"user-{i}", _eventId, ids));
        }

        _db.Time.Advance(TimeSpan.FromMinutes(10));
        await using var provider = BuildProvider();
        var worker = CreateWorker(provider, new HoldExpiryOptions { BatchSize = 1 });

        Assert.Equal(3, await worker.RunOnceAsync(CancellationToken.None));
        Assert.All(await _db.SeatsAsync(_eventId), s => Assert.Equal(SeatStatus.Available, s.Status));
    }

    [Fact]
    public async Task Worker_runs_on_its_timer_until_stopped()
    {
        var ids = await _db.SeatIdsAsync(_eventId, "A1");
        var hold = (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, ids))).Value;

        await using var provider = BuildProvider();
        var worker = CreateWorker(provider, new HoldExpiryOptions { IntervalSeconds = 15 });
        await worker.StartAsync(CancellationToken.None);
        try
        {
            _db.Time.Advance(TimeSpan.FromMinutes(10));
            _db.Time.Advance(TimeSpan.FromSeconds(15)); // fire the next tick

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while ((await _db.HoldAsync(hold.Id)).Status != HoldStatus.Expired && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
                _db.Time.Advance(TimeSpan.FromSeconds(15));
            }

            Assert.Equal(HoldStatus.Expired, (await _db.HoldAsync(hold.Id)).Status);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Disabled_worker_does_nothing()
    {
        await using var provider = BuildProvider();
        var worker = CreateWorker(provider, new HoldExpiryOptions { Enabled = false });

        await worker.StartAsync(CancellationToken.None);

        // .NET 10 runs ExecuteAsync on a background thread, so wait for it: it must finish on its own.
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
        await worker.StopAsync(CancellationToken.None);
    }

    private ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_db.Time);
        services.AddSingleton<ISeatUpdateNotifier>(_db.Notifier);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_db.ConnectionString));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddApplication(_db.Policy);
        return services.BuildServiceProvider();
    }

    private HoldExpiryWorker CreateWorker(ServiceProvider provider, HoldExpiryOptions options) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(), _db.Time, Options.Create(options), NullLogger<HoldExpiryWorker>.Instance);
}
