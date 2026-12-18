using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using TicketForge.Web.Components.Shared;

namespace TicketForge.Web.Tests.Components;

public sealed class ErrorSummaryTests : BunitContext
{
    [Fact]
    public void Renders_nothing_without_errors()
    {
        var cut = Render<ErrorSummary>();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Lists_errors_in_a_focusable_alert()
    {
        var cut = Render<ErrorSummary>(p => p.Add(s => s.AdditionalErrors, new[] { "Invalid email or password." }));

        var summary = cut.Find(".error-summary");
        Assert.Equal("alert", summary.GetAttribute("role"));
        Assert.Equal("-1", summary.GetAttribute("tabindex"));
        Assert.True(summary.HasAttribute("autofocus"));
        Assert.Equal("There is a problem", cut.Find("#" + summary.GetAttribute("aria-labelledby")).TextContent);
        Assert.Equal(["Invalid email or password."], cut.FindAll("li").Select(li => li.TextContent).ToArray());
    }

    [Fact]
    public async Task Includes_and_tracks_validation_messages_without_duplicates()
    {
        var model = new object();
        var context = new EditContext(model);
        var store = new ValidationMessageStore(context);

        var cut = Render(builder =>
        {
            builder.OpenComponent<CascadingValue<EditContext>>(0);
            builder.AddAttribute(1, "Value", context);
            builder.AddAttribute(2, "IsFixed", true);
            builder.AddAttribute(3, "ChildContent", (RenderFragment)(b =>
            {
                b.OpenComponent<ErrorSummary>(0);
                b.AddAttribute(1, nameof(ErrorSummary.AdditionalErrors), new List<string> { "Shared message" });
                b.CloseComponent();
            }));
            builder.CloseComponent();
        });

        store.Add(context.Field("Email"), "Enter your email address.");
        store.Add(context.Field("Other"), "Shared message");
        await cut.InvokeAsync(context.NotifyValidationStateChanged);

        cut.WaitForAssertion(() => Assert.Equal(
            ["Shared message", "Enter your email address."],
            cut.FindAll("li").Select(li => li.TextContent).ToArray()));
    }
}
