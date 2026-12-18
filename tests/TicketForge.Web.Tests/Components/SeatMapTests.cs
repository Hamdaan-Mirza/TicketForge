using Bunit;
using Microsoft.AspNetCore.Components;
using TicketForge.Application.Common;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Web.Components.Shared;

namespace TicketForge.Web.Tests.Components;

public sealed class SeatMapTests : BunitContext
{
    private static readonly SeatDto A1 = Seat("A", 1);
    private static readonly SeatDto A2 = Seat("A", 2);
    private static readonly SeatDto B1 = Seat("B", 1, "Balcony", 5_000);

    public SeatMapTests() => SetRendererInfo(new RendererInfo("Server", isInteractive: true));

    private static SeatDto Seat(string row, int number, string tier = "Standard", long price = 10_000, SeatStatus status = SeatStatus.Available) =>
        new(Guid.NewGuid(), row, number, $"{row}{number}", tier, new Money(price, "ZAR"), status);

    private IRenderedComponent<SeatMap> RenderMap(
        Dictionary<Guid, SeatStatus>? statuses = null,
        HashSet<Guid>? selected = null,
        HashSet<Guid>? mine = null,
        bool enabled = true,
        Action<SeatDto>? onToggle = null) =>
        Render<SeatMap>(p => p
            .Add(m => m.Seats, new List<SeatDto> { A2, B1, A1 })
            .Add(m => m.Statuses, statuses ?? new Dictionary<Guid, SeatStatus>())
            .Add(m => m.Selected, selected ?? [])
            .Add(m => m.HeldByMe, mine ?? [])
            .Add(m => m.Enabled, enabled)
            .Add(m => m.OnSeatToggled, EventCallback.Factory.Create<SeatDto>(this, s => onToggle?.Invoke(s))));

    [Fact]
    public void Every_seat_is_a_labelled_toggle_button_in_order()
    {
        var cut = RenderMap();

        var buttons = cut.FindAll("button.seat");
        Assert.Equal(
            ["Row A, seat 1, Standard, R100.00", "Row A, seat 2, Standard, R100.00", "Row B, seat 1, Balcony, R50.00"],
            buttons.Select(b => b.GetAttribute("aria-label") ?? string.Empty).ToArray());
        Assert.All(buttons, b =>
        {
            Assert.Equal("button", b.GetAttribute("type"));
            Assert.Equal("false", b.GetAttribute("aria-pressed"));
            Assert.False(b.HasAttribute("disabled"));
        });
    }

    [Fact]
    public void Visible_seat_numbers_are_part_of_the_accessible_name()
    {
        // WCAG 2.5.3 Label in Name: the visible "1" must appear in the accessible name.
        var cut = RenderMap();
        var button = cut.Find("button[data-seat='A1']");

        Assert.Equal("1", button.TextContent.Trim());
        Assert.Contains("seat 1", button.GetAttribute("aria-label"), StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_are_labelled_groups()
    {
        var cut = RenderMap();

        var groups = cut.FindAll("[role=group]");
        Assert.Equal(2, groups.Count);
        Assert.Equal("row-label-A", groups[0].GetAttribute("aria-labelledby"));
        Assert.Equal("Row A", cut.Find("#row-label-A").TextContent);
    }

    [Fact]
    public void Selected_seats_are_pressed()
    {
        var cut = RenderMap(selected: [A2.Id]);

        var a2 = cut.Find("button[data-seat='A2']");
        Assert.Equal("true", a2.GetAttribute("aria-pressed"));
        Assert.Contains("seat--selected", a2.ClassList);
    }

    [Fact]
    public void Unavailable_seats_are_disabled_and_say_so()
    {
        var cut = RenderMap(statuses: new() { [A1.Id] = SeatStatus.Sold, [A2.Id] = SeatStatus.Held });

        foreach (var label in new[] { "A1", "A2" })
        {
            var button = cut.Find($"button[data-seat='{label}']");
            Assert.True(button.HasAttribute("disabled"));
            Assert.EndsWith(", unavailable", button.GetAttribute("aria-label"), StringComparison.Ordinal);
            Assert.Contains("seat--unavailable", button.ClassList);
        }
    }

    [Fact]
    public void Live_status_overrides_the_initial_status()
    {
        var sold = Seat("C", 1, status: SeatStatus.Sold);
        var cut = Render<SeatMap>(p => p
            .Add(m => m.Seats, new List<SeatDto> { sold })
            .Add(m => m.Statuses, new Dictionary<Guid, SeatStatus> { [sold.Id] = SeatStatus.Available }));

        Assert.False(cut.Find("button").HasAttribute("disabled"));
    }

    [Fact]
    public void The_customers_own_held_seats_are_marked()
    {
        var cut = RenderMap(mine: [B1.Id], statuses: new() { [B1.Id] = SeatStatus.Held });

        var b1 = cut.Find("button[data-seat='B1']");
        Assert.EndsWith(", held for you", b1.GetAttribute("aria-label"), StringComparison.Ordinal);
        Assert.Contains("seat--mine", b1.ClassList);
        Assert.True(b1.HasAttribute("disabled"));
    }

    [Fact]
    public void Disabled_map_cannot_be_used()
    {
        var cut = RenderMap(enabled: false);

        Assert.All(cut.FindAll("button.seat"), b => Assert.True(b.HasAttribute("disabled")));
    }

    [Fact]
    public void Clicking_a_seat_raises_the_toggle_callback()
    {
        SeatDto? toggled = null;
        var cut = RenderMap(onToggle: s => toggled = s);

        cut.Find("button[data-seat='A2']").Click();

        Assert.Equal(A2, toggled);
    }

    [Fact]
    public void The_map_is_a_named_region_with_help_text_and_a_legend()
    {
        var cut = RenderMap();

        var region = cut.Find(".seat-map");
        Assert.Equal("region", region.GetAttribute("role"));
        Assert.Equal("Seat map", region.GetAttribute("aria-label"));
        Assert.Contains("row A", cut.Find("#" + region.GetAttribute("aria-describedby")).TextContent, StringComparison.Ordinal);
        Assert.Equal(["Available", "Selected", "Held for you", "Unavailable"], cut.FindAll(".seat-legend li").Select(li => li.TextContent.Trim()).ToArray());
        Assert.All(cut.FindAll(".seat-legend .seat"), s => Assert.Equal("true", s.GetAttribute("aria-hidden")));
    }
}
