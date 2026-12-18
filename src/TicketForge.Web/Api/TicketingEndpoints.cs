using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using TicketForge.Application.Common;
using TicketForge.Application.Events;
using TicketForge.Application.Orders;
using TicketForge.Application.Reservations;

namespace TicketForge.Web.Api;

internal static class TicketingEndpoints
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string IdempotentReplayedHeader = "Idempotent-Replayed";

    public static RouteGroupBuilder MapTicketingEndpoints(this RouteGroupBuilder api)
    {
        MapEvents(api.MapGroup("/events").WithTags("Events"));
        MapHolds(api.MapGroup("/holds").WithTags("Holds").RequireAuthorization(ApiPolicies.User));
        MapOrders(api.MapGroup("/orders").WithTags("Orders").RequireAuthorization(ApiPolicies.User));
        return api;
    }

    private static void MapEvents(RouteGroupBuilder events)
    {
        events.MapGet("/", async (EventCatalogService catalog, string? search, int? page, int? pageSize, CancellationToken ct) =>
            {
                var result = await catalog.ListUpcomingAsync(search, page ?? 1, pageSize ?? 20, ct);
                return result.IsSuccess ? TypedResults.Ok(result.Value) : ApiResults.Problem(result.Error!);
            })
            .AllowAnonymous()
            .WithSummary("List upcoming events (paged, optional search)")
            .Produces<PagedResult<EventSummaryDto>>()
            .ProducesValidationProblem();

        events.MapGet("/{eventId:guid}", async (Guid eventId, EventCatalogService catalog, CancellationToken ct) =>
            {
                var result = await catalog.GetAsync(eventId, ct);
                return result.IsSuccess ? TypedResults.Ok(result.Value) : ApiResults.Problem(result.Error!);
            })
            .AllowAnonymous()
            .WithSummary("Event details with the live seat map")
            .Produces<EventDetailDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        events.MapPost("/", async (CreateEventRequest request, EventCatalogService catalog, CancellationToken ct) =>
            {
                var command = new CreateEventCommand(
                    request.Name,
                    request.Description,
                    request.Venue,
                    request.StartsAt,
                    request.Currency,
                    request.SeatsPerRow,
                    (request.Tiers ?? []).Select(t => t is null ? null! : new PriceTierInput(t.Name, t.RowCount, t.Price)).ToList());

                var created = await catalog.CreateAsync(command, ct);
                if (created.IsFailure)
                {
                    return ApiResults.Problem(created.Error!);
                }

                var detail = await catalog.GetAsync(created.Value, ct);
                return TypedResults.Created($"/api/v1/events/{created.Value}", detail.Value);
            })
            .RequireAuthorization(ApiPolicies.Admin)
            .WithSummary("Create an event and generate its seating plan (admin)")
            .Produces<EventDetailDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        events.MapPost("/{eventId:guid}/holds", async (
                Guid eventId,
                CreateHoldRequest request,
                ClaimsPrincipal user,
                ReservationService reservations,
                CancellationToken ct) =>
            {
                var result = await reservations.HoldSeatsAsync(user.GetRequiredUserId(), eventId, request.SeatIds, ct);
                return result.IsSuccess
                    ? TypedResults.Created($"/api/v1/holds/{result.Value.Id}", result.Value)
                    : ApiResults.Problem(result.Error!);
            })
            .RequireAuthorization(ApiPolicies.User)
            .WithSummary("Hold specific seats for a limited time")
            .Produces<HoldDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        events.MapPost("/{eventId:guid}/holds/best-available", async (
                Guid eventId,
                BestAvailableRequest request,
                ClaimsPrincipal user,
                ReservationService reservations,
                CancellationToken ct) =>
            {
                var result = await reservations.HoldBestAvailableAsync(
                    user.GetRequiredUserId(), eventId, request.Quantity, request.Tier, ct);
                return result.IsSuccess
                    ? TypedResults.Created($"/api/v1/holds/{result.Value.Id}", result.Value)
                    : ApiResults.Problem(result.Error!);
            })
            .RequireAuthorization(ApiPolicies.User)
            .WithSummary("Find and hold the best block of adjacent seats")
            .Produces<HoldDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        events.MapGet("/{eventId:guid}/holds/active", async (
                Guid eventId,
                ClaimsPrincipal user,
                ReservationService reservations,
                CancellationToken ct) =>
            {
                var hold = await reservations.GetActiveForEventAsync(user.GetRequiredUserId(), eventId, ct);
                return hold is null ? Results.NoContent() : TypedResults.Ok(hold);
            })
            .RequireAuthorization(ApiPolicies.User)
            .WithSummary("The caller's active hold for an event (204 if none)")
            .Produces<HoldDto>()
            .Produces(StatusCodes.Status204NoContent);
    }

    private static void MapHolds(RouteGroupBuilder holds)
    {
        holds.MapGet("/{holdId:guid}", async (Guid holdId, ClaimsPrincipal user, ReservationService reservations, CancellationToken ct) =>
            {
                var result = await reservations.GetAsync(user.GetRequiredUserId(), holdId, ct);
                return result.IsSuccess ? TypedResults.Ok(result.Value) : ApiResults.Problem(result.Error!);
            })
            .WithSummary("Get one of your holds")
            .Produces<HoldDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        holds.MapPost("/{holdId:guid}/extend", async (Guid holdId, ClaimsPrincipal user, ReservationService reservations, CancellationToken ct) =>
            {
                var result = await reservations.ExtendAsync(user.GetRequiredUserId(), holdId, ct);
                return result.IsSuccess ? TypedResults.Ok(result.Value) : ApiResults.Problem(result.Error!);
            })
            .WithSummary("Restart the hold's time limit")
            .Produces<HoldDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone);

        holds.MapDelete("/{holdId:guid}", async (Guid holdId, ClaimsPrincipal user, ReservationService reservations, CancellationToken ct) =>
            {
                var result = await reservations.ReleaseAsync(user.GetRequiredUserId(), holdId, ct);
                return result.IsSuccess ? Results.NoContent() : ApiResults.Problem(result.Error!);
            })
            .WithSummary("Release the held seats (idempotent)")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        holds.MapPost("/{holdId:guid}/checkout", async (
                Guid holdId,
                [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
                ClaimsPrincipal user,
                CheckoutService checkout,
                HttpContext http,
                CancellationToken ct) =>
            {
                var result = await checkout.CheckoutAsync(user.GetRequiredUserId(), holdId, idempotencyKey, ct);
                if (result.IsFailure)
                {
                    return ApiResults.Problem(result.Error!);
                }

                var (order, replayed) = result.Value;
                if (replayed)
                {
                    http.Response.Headers[IdempotentReplayedHeader] = "true";
                    return TypedResults.Ok(order);
                }

                return TypedResults.Created($"/api/v1/orders/{order.Id}", order);
            })
            .WithSummary("Buy the held seats. Requires an Idempotency-Key header; retries return the original order.")
            .Produces<OrderDto>(StatusCodes.Status201Created)
            .Produces<OrderDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static void MapOrders(RouteGroupBuilder orders)
    {
        orders.MapGet("/", async (ClaimsPrincipal user, OrderQueryService query, CancellationToken ct) =>
                TypedResults.Ok(await query.ListForUserAsync(user.GetRequiredUserId(), ct)))
            .WithSummary("Your orders, newest first")
            .Produces<IReadOnlyList<OrderDto>>();

        orders.MapGet("/{orderId:guid}", async (Guid orderId, ClaimsPrincipal user, OrderQueryService query, CancellationToken ct) =>
            {
                var result = await query.GetAsync(user.GetRequiredUserId(), orderId, ct);
                return result.IsSuccess ? TypedResults.Ok(result.Value) : ApiResults.Problem(result.Error!);
            })
            .WithSummary("One of your orders")
            .Produces<OrderDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
