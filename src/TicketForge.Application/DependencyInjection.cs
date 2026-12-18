using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TicketForge.Application.Events;
using TicketForge.Application.Orders;
using TicketForge.Application.Reservations;
using TicketForge.Domain.Reservations;

namespace TicketForge.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, HoldPolicy holdPolicy)
    {
        ArgumentNullException.ThrowIfNull(holdPolicy);
        holdPolicy.Validate();

        services.AddSingleton(holdPolicy);
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<EventCatalogService>();
        services.AddScoped<ReservationService>();
        services.AddScoped<CheckoutService>();
        services.AddScoped<OrderQueryService>();
        return services;
    }
}
