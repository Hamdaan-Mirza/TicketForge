using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TicketForge.Domain.Events;
using TicketForge.Infrastructure.Identity;
using TicketForge.Infrastructure.Persistence;

namespace TicketForge.Infrastructure.Seeding;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Apply EF Core migrations at startup. Convenient for demos; use a deployment step in production.</summary>
    public bool MigrateOnStartup { get; set; } = true;
}

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public bool Enabled { get; set; }

    public bool SampleEvents { get; set; } = true;

    public string? AdminEmail { get; set; }

    public string? AdminPassword { get; set; }

    public string? DemoUserEmail { get; set; }

    public string? DemoUserPassword { get; set; }
}

public sealed partial class DatabaseInitializer(
    AppDbContext db,
    UserManager<AppUser> users,
    RoleManager<IdentityRole> roles,
    TimeProvider time,
    IOptions<DatabaseOptions> databaseOptions,
    IOptions<SeedOptions> seedOptions,
    ILogger<DatabaseInitializer> logger)
{
    public static async Task InitialiseAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().RunAsync(cancellationToken);
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        if (databaseOptions.Value.MigrateOnStartup)
        {
            await db.Database.MigrateAsync(cancellationToken);

            // WAL lets readers proceed while a writer commits; the setting persists in the database file.
            if (db.Database.IsSqlite())
            {
                await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
            }
        }

        await EnsureRoleAsync(Roles.Admin);

        var seed = seedOptions.Value;
        if (!seed.Enabled)
        {
            return;
        }

        await EnsureUserAsync(seed.AdminEmail, seed.AdminPassword, "Admin", Roles.Admin);
        await EnsureUserAsync(seed.DemoUserEmail, seed.DemoUserPassword, "Demo Customer", role: null);

        if (seed.SampleEvents && !await db.Events.AnyAsync(cancellationToken))
        {
            foreach (var evt in SampleEvents(time.GetUtcNow().UtcDateTime))
            {
                db.Events.Add(evt);
            }

            await db.SaveChangesAsync(cancellationToken);
            LogSeededEvents(logger);
        }
    }

    private async Task EnsureRoleAsync(string role)
    {
        if (!await roles.RoleExistsAsync(role))
        {
            ThrowIfFailed(await roles.CreateAsync(new IdentityRole(role)), $"create role {role}");
        }
    }

    private async Task EnsureUserAsync(string? email, string? password, string displayName, string? role)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return;
        }

        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            user = new AppUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = displayName };
            ThrowIfFailed(await users.CreateAsync(user, password), $"create user {email}");
            LogSeededUser(logger, email);
        }

        if (role is not null && !await users.IsInRoleAsync(user, role))
        {
            ThrowIfFailed(await users.AddToRoleAsync(user, role), $"add {email} to {role}");
        }
    }

    private static IEnumerable<Event> SampleEvents(DateTime nowUtc)
    {
        // 17:00 UTC = 19:00 in Johannesburg (SAST, UTC+2).
        var baseDate = nowUtc.Date.AddHours(17);

        yield return Event.Create(
            "Cape Town Jazz Under the Stars",
            "An evening of contemporary and classic South African jazz with a full big band.",
            "Artscape Theatre, Cape Town",
            baseDate.AddDays(14),
            "ZAR",
            seatsPerRow: 16,
            [new PriceTierSpec("Premium", 3, 85_000), new PriceTierSpec("Standard", 6, 45_000), new PriceTierSpec("Balcony", 3, 25_000)],
            nowUtc).Value;

        yield return Event.Create(
            "Developer Summit Johannesburg",
            "Two tracks of talks on .NET, cloud architecture and accessible web design.",
            "Sandton Convention Centre",
            baseDate.AddDays(30),
            "ZAR",
            seatsPerRow: 20,
            [new PriceTierSpec("Front", 4, 120_000), new PriceTierSpec("General", 8, 65_000)],
            nowUtc).Value;

        yield return Event.Create(
            "Durban Comedy Night",
            "Stand-up from five of the country's sharpest comedians.",
            "Playhouse Company, Durban",
            baseDate.AddDays(45),
            "ZAR",
            seatsPerRow: 12,
            [new PriceTierSpec("Stalls", 8, 30_000)],
            nowUtc).Value;
    }

    private static void ThrowIfFailed(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(e => e.Description));
            throw new InvalidOperationException($"Seeding failed to {action}: {errors}");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded sample events")]
    private static partial void LogSeededEvents(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded user {Email}")]
    private static partial void LogSeededUser(ILogger logger, string email);
}
