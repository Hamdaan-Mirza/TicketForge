using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TicketForge.Application.Abstractions;
using TicketForge.Application.Events;
using TicketForge.Application.Orders;
using TicketForge.Application.Reservations;
using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;
using TicketForge.Infrastructure.Identity;
using TicketForge.Infrastructure.Persistence;

namespace TicketForge.Application.Tests;

/// <summary>
/// A real SQLite database file per test, migrated with the production migrations. A file (not an in-memory
/// database) is used so that separate connections can race each other exactly as in production.
/// </summary>
public sealed class TestDatabase : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2027, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ticketforge-tests-{Guid.NewGuid():N}.db");

    private TestDatabase()
    {
        ConnectionString = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();
    }

    public string ConnectionString { get; }

    public FakeTimeProvider Time { get; } = new(Start);

    public HoldPolicy Policy { get; } = new()
    {
        Duration = TimeSpan.FromMinutes(10),
        MaxSeatsPerHold = 4,
        MaxExtensions = 2,
    };

    public RecordingNotifier Notifier { get; } = new();

    public DateTime Now => Time.GetUtcNow().UtcDateTime;

    public static async Task<TestDatabase> CreateAsync()
    {
        var db = new TestDatabase();
        await using var context = db.CreateContext();
        await context.Database.MigrateAsync();
        foreach (var id in new[] { "user-1", "user-2", "user-3", "user-4", "user-5" })
        {
            context.Users.Add(new AppUser
            {
                Id = id,
                UserName = $"{id}@example.com",
                NormalizedUserName = $"{id.ToUpperInvariant()}@EXAMPLE.COM",
                Email = $"{id}@example.com",
                NormalizedEmail = $"{id.ToUpperInvariant()}@EXAMPLE.COM",
                DisplayName = id,
            });
        }

        await context.SaveChangesAsync();
        return db;
    }

    public AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(ConnectionString).Options);

    public ReservationService Reservations(IAppDbContext context) =>
        new(context, Time, Policy, Notifier, NullLogger<ReservationService>.Instance);

    public CheckoutService Checkout(IAppDbContext context) =>
        new(context, Time, Notifier, NullLogger<CheckoutService>.Instance);

    public EventCatalogService Catalog(IAppDbContext context) => new(context, Time);

    /// <summary>Runs <paramref name="work"/> against a fresh context, like one HTTP request.</summary>
    public async Task<T> WithContextAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        await using var context = CreateContext();
        return await work(context);
    }

    public Task<T> ReserveAsync<T>(Func<ReservationService, Task<T>> work) =>
        WithContextAsync(ctx => work(Reservations(ctx)));

    public Task<T> CheckoutAsync<T>(Func<CheckoutService, Task<T>> work) =>
        WithContextAsync(ctx => work(Checkout(ctx)));

    /// <summary>Creates an event with one tier ("Standard", 100.00) unless told otherwise.</summary>
    public Task<Guid> CreateEventAsync(
        string name = "Jazz Night",
        int seatsPerRow = 6,
        int rows = 2,
        TimeSpan? startsIn = null,
        string venue = "Main Hall",
        IReadOnlyList<PriceTierInput>? tiers = null) =>
        WithContextAsync(async ctx =>
        {
            var result = await Catalog(ctx).CreateAsync(new CreateEventCommand(
                name,
                null,
                venue,
                Time.GetUtcNow() + (startsIn ?? TimeSpan.FromDays(7)),
                "ZAR",
                seatsPerRow,
                tiers ?? [new PriceTierInput("Standard", rows, 100m)]));
            Assert.True(result.IsSuccess, result.Error?.Message);
            return result.Value;
        });

    public Task<List<Seat>> SeatsAsync(Guid eventId) =>
        WithContextAsync(ctx => ctx.Seats.AsNoTracking().Where(s => s.EventId == eventId)
            .OrderBy(s => s.RowIndex).ThenBy(s => s.Number).ToListAsync());

    public async Task<Guid[]> SeatIdsAsync(Guid eventId, params string[] labels)
    {
        var seats = await SeatsAsync(eventId);
        return labels.Select(l => seats.Single(s => s.Label == l).Id).ToArray();
    }

    public async Task<Seat> SeatAsync(Guid eventId, string label) =>
        (await SeatsAsync(eventId)).Single(s => s.Label == label);

    public Task<Hold> HoldAsync(Guid holdId) =>
        WithContextAsync(ctx => ctx.Holds.AsNoTracking().SingleAsync(h => h.Id == holdId));

    public async ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                // Best effort clean-up of a temp file.
            }
        }

        await Task.CompletedTask;
    }
}

public sealed class RecordingNotifier : ISeatUpdateNotifier
{
    private readonly ConcurrentQueue<SeatsChangedNotification> _published = new();

    public IReadOnlyList<SeatsChangedNotification> Published => [.. _published];

    public Task PublishAsync(SeatsChangedNotification notification, CancellationToken cancellationToken = default)
    {
        _published.Enqueue(notification);
        return Task.CompletedTask;
    }

    public IReadOnlyList<SeatChange> AllChanges => Published.SelectMany(n => n.Seats).ToList();
}
