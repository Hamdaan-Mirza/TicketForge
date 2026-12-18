using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TicketForge.Application.Reservations;

namespace TicketForge.Infrastructure.BackgroundJobs;

public sealed class HoldExpiryOptions
{
    public const string SectionName = "HoldExpiry";

    public bool Enabled { get; set; } = true;

    [Range(1, 3600)]
    public int IntervalSeconds { get; set; } = 15;

    [Range(1, 10_000)]
    public int BatchSize { get; set; } = 200;
}

/// <summary>
/// Periodically expires lapsed holds so their seats show as available to everyone (and live clients are
/// notified). Each run uses a fresh DI scope, so a failure in one run cannot poison the next.
/// </summary>
public sealed partial class HoldExpiryWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    IOptions<HoldExpiryOptions> options,
    ILogger<HoldExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.IntervalSeconds), time);
        try
        {
            do
            {
                try
                {
                    var expired = await RunOnceAsync(stoppingToken);
                    if (expired > 0)
                    {
                        LogExpired(logger, expired);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Keep the worker alive; the next tick retries.
                    LogFailure(logger, ex);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>Expires every lapsed hold, batch by batch.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var batchSize = options.Value.BatchSize;
        var total = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var reservations = scope.ServiceProvider.GetRequiredService<ReservationService>();
            var expired = await reservations.ExpireLapsedHoldsAsync(batchSize, cancellationToken);
            total += expired;
            if (expired < batchSize)
            {
                break;
            }
        }

        return total;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Expired {Count} lapsed holds")]
    private static partial void LogExpired(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Hold expiry sweep failed")]
    private static partial void LogFailure(ILogger logger, Exception exception);
}
