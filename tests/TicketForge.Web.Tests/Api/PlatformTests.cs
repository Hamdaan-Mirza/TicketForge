using System.Net;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using TicketForge.Application.Abstractions;
using TicketForge.Infrastructure.BackgroundJobs;
using TicketForge.Web.Hosting;
using TicketForge.Web.Realtime;
using TicketForge.Web.Tests.Infrastructure;

namespace TicketForge.Web.Tests.Api;

public sealed class PlatformTests(TicketForgeFactory factory) : IClassFixture<TicketForgeFactory>
{
    [Fact]
    public async Task Health_check_reports_healthy()
    {
        var response = await factory.CreateClient().GetAsync("/health");

        await response.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OpenApi_document_describes_bearer_auth()
    {
        var json = await factory.CreateClient().GetStringAsync("/openapi/v1.json");

        Assert.Contains("\"bearer\"", json, StringComparison.Ordinal);
        Assert.Contains("/api/v1/holds/{holdId}/checkout", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Responses_carry_security_headers()
    {
        var response = await factory.CreateClient().GetAsync("/");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal(SecurityHeadersMiddleware.ContentSecurityPolicy, response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Fact]
    public async Task Unknown_api_routes_return_problem_json_not_html()
    {
        var response = await factory.CreateClient().GetAsync("/api/v1/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task SignalR_clients_receive_live_seat_changes()
    {
        var evt = await factory.CreateEventAsync();
        var (customer, _, _) = await factory.CreateApiUserAsync();

        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, SeatHub.Path.TrimStart('/')), o =>
            {
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();

        var received = new TaskCompletionSource<SeatsChangedNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<SeatsChangedNotification>(nameof(ISeatHubClient.SeatsChanged), n => received.TrySetResult(n));
        await connection.StartAsync();
        await connection.InvokeAsync(nameof(SeatHub.JoinEvent), evt.Id);

        await (await customer.HoldAsync(evt, "A1", "A2")).AssertStatusAsync(HttpStatusCode.Created);

        var notification = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(evt.Id, notification.EventId);
        Assert.Equal(["A1", "A2"], notification.Seats.Select(s => s.Label).Order().ToArray());
        Assert.All(notification.Seats, s => Assert.Equal(TicketForge.Domain.Events.SeatStatus.Held, s.Status));
    }

    [Fact]
    public async Task In_process_subscribers_are_notified_and_can_unsubscribe()
    {
        var broadcaster = factory.Services.GetRequiredService<SeatUpdateBroadcaster>();
        var eventId = Guid.NewGuid();
        var calls = 0;
        var notification = new SeatsChangedNotification(eventId, [new SeatChange(Guid.NewGuid(), "A1", TicketForge.Domain.Events.SeatStatus.Held)]);

        var subscription = broadcaster.Subscribe(eventId, _ =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        });
        var failing = broadcaster.Subscribe(eventId, _ => throw new InvalidOperationException("boom"));

        await broadcaster.PublishAsync(notification); // a failing subscriber must not break the others
        subscription.Dispose();
        subscription.Dispose(); // double dispose is safe
        failing.Dispose();
        await broadcaster.PublishAsync(notification);

        Assert.Equal(1, calls);
        Assert.Equal(0, broadcaster.SubscriberCount(eventId));
    }

    [Fact]
    public async Task The_expiry_worker_is_registered_and_can_sweep_on_demand()
    {
        var worker = factory.Services.GetRequiredService<HoldExpiryWorker>();

        Assert.Equal(0, await worker.RunOnceAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("/orders", "/orders")]
    [InlineData("/events/abc?x=1", "/events/abc?x=1")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("javascript:alert(1)", "/")]
    [InlineData("/ok\r\nSet-Cookie: x", "/")]
    public void Return_urls_are_restricted_to_this_site(string? input, string expected) =>
        Assert.Equal(expected, SafeReturnUrl.Normalise(input));
}
