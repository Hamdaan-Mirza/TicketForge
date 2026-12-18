using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using TicketForge.Web.Components.Shared;

namespace TicketForge.Web.Tests.Components;

public sealed class HoldCountdownTests : BunitContext
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.Zero));

    public HoldCountdownTests() => Services.AddSingleton<TimeProvider>(_time);

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private IRenderedComponent<HoldCountdown> RenderCountdown(DateTime expiresAt, Action? onExpired = null, bool interactive = true)
    {
        SetRendererInfo(new RendererInfo(interactive ? "Server" : "Static", interactive));
        return Render<HoldCountdown>(p => p
            .Add(c => c.ExpiresAtUtc, expiresAt)
            .Add(c => c.OnExpired, EventCallback.Factory.Create(this, () => onExpired?.Invoke())));
    }

    private void Advance(TimeSpan by) => _time.Advance(by);

    [Fact]
    public void Shows_the_remaining_time_in_a_timer_that_is_not_live()
    {
        var cut = RenderCountdown(Now.AddMinutes(10));

        var timer = cut.Find("[role=timer]");
        Assert.Equal("10:00", timer.TextContent);
        Assert.Equal("off", timer.GetAttribute("aria-live")); // ticking every second must not be announced
        Assert.Empty(cut.Find("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll(".countdown__warning"));
    }

    [Fact]
    public void Ticks_down_every_second()
    {
        var cut = RenderCountdown(Now.AddMinutes(10));

        Advance(TimeSpan.FromSeconds(61));

        cut.WaitForAssertion(() => Assert.Equal("8:59", cut.Find("[role=timer]").TextContent));
    }

    [Fact]
    public void Warns_two_minutes_before_expiry_with_an_assertive_announcement()
    {
        var cut = RenderCountdown(Now.AddMinutes(10));

        Advance(TimeSpan.FromMinutes(8).Add(TimeSpan.FromSeconds(1)));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Less than 2 minutes left on your hold. Use Extend hold if you need more time.", cut.Instance.Announcement);
            Assert.Equal(cut.Instance.Announcement, cut.Find("[role=alert]").TextContent);
            Assert.Equal("assertive", cut.Find("[role=alert]").GetAttribute("aria-live"));
            Assert.NotEmpty(cut.FindAll(".countdown__warning"));
        });
    }

    [Fact]
    public void Each_threshold_is_announced_once_in_order()
    {
        var cut = RenderCountdown(Now.AddMinutes(3));

        Advance(TimeSpan.FromSeconds(61));
        cut.WaitForAssertion(() => Assert.StartsWith("Less than 2 minutes", cut.Instance.Announcement, StringComparison.Ordinal));

        Advance(TimeSpan.FromSeconds(60));
        cut.WaitForAssertion(() => Assert.StartsWith("Less than 1 minute ", cut.Instance.Announcement, StringComparison.Ordinal));

        Advance(TimeSpan.FromSeconds(31));
        cut.WaitForAssertion(() => Assert.StartsWith("Less than 30 seconds", cut.Instance.Announcement, StringComparison.Ordinal));
    }

    [Fact]
    public void Opening_late_announces_the_accurate_threshold()
    {
        // Mounted with 45 seconds left: "less than 1 minute" is true; "less than 2 minutes" would be stale.
        var cut = RenderCountdown(Now.AddSeconds(46));

        Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.StartsWith("Less than 1 minute ", cut.Instance.Announcement, StringComparison.Ordinal));
    }

    [Fact]
    public void Raises_expired_exactly_once()
    {
        var expired = 0;
        var cut = RenderCountdown(Now.AddSeconds(3), () => expired++);

        Advance(TimeSpan.FromSeconds(4));
        cut.WaitForAssertion(() => Assert.Equal(1, expired));
        Advance(TimeSpan.FromSeconds(5));

        cut.WaitForAssertion(() => Assert.Equal("0:00", cut.Find("[role=timer]").TextContent));
        Assert.Equal(1, expired);
    }

    [Fact]
    public void Extending_the_hold_resets_the_warnings()
    {
        var cut = RenderCountdown(Now.AddMinutes(2));
        Advance(TimeSpan.FromSeconds(2));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Instance.Announcement));

        cut.Render(p => p.Add(c => c.ExpiresAtUtc, Now.AddMinutes(10)));

        Assert.Empty(cut.Instance.Announcement);
        Assert.Equal("10:00", cut.Find("[role=timer]").TextContent);
        Assert.Empty(cut.FindAll(".countdown__warning"));
    }

    [Fact]
    public void Does_not_tick_while_prerendering()
    {
        var cut = RenderCountdown(Now.AddMinutes(10), interactive: false);

        Advance(TimeSpan.FromMinutes(1));

        Assert.Equal("10:00", cut.Find("[role=timer]").TextContent);
    }
}
