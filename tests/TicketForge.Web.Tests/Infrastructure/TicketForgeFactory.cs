using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace TicketForge.Web.Tests.Infrastructure;

/// <summary>
/// Boots the real application in memory against its own SQLite file, with a controllable clock, the
/// background sweeper switched off (tests trigger it explicitly) and rate limits relaxed.
/// </summary>
public class TicketForgeFactory : WebApplicationFactory<Program>
{
    public const string SigningKey = "integration-tests-signing-key-0123456789-abcdefghij";

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"ticketforge-web-{Guid.NewGuid():N}.db");

    /// <summary>Starts at the real current time so JWT lifetime checks (which use the system clock) pass.</summary>
    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    protected virtual int AuthPermitLimit => 10_000;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={_databasePath};Pooling=False");
        builder.UseSetting("Jwt:SigningKey", SigningKey);
        builder.UseSetting("Seed:Enabled", "false");
        builder.UseSetting("HoldExpiry:Enabled", "false");
        builder.UseSetting("Reservations:MaxExtensions", "2");
        builder.UseSetting("Reservations:MaxSeatsPerHold", "4");
        builder.UseSetting("RateLimiting:AuthPermitLimit", AuthPermitLimit.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("Api:EnableReference", "true");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
        });
    }

    public HttpClient CreateBrowserClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" })
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                    // Best-effort temp clean-up.
                }
            }
        }
    }
}

/// <summary>Variant with a tiny auth rate limit, for testing throttling.</summary>
public sealed class RateLimitedFactory : TicketForgeFactory
{
    protected override int AuthPermitLimit => 2;
}
