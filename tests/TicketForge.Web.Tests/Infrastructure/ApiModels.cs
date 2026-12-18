using System.Text.Json;
using System.Text.Json.Serialization;

namespace TicketForge.Web.Tests.Infrastructure;

// Client-side views of the API contract. Deliberately independent of server types, so a breaking change to the
// JSON shape fails these tests.
public sealed record MoneyResponse(long MinorUnits, string Currency, decimal Amount);

public sealed record SeatResponse(Guid Id, string Row, int Number, string Label, string TierName, MoneyResponse Price, string Status);

public sealed record TierResponse(string Name, string FirstRow, string LastRow, int RowCount, MoneyResponse Price);

public sealed record EventDetailResponse(
    Guid Id,
    string Name,
    string Venue,
    DateTime StartsAtUtc,
    bool IsOnSale,
    int SeatsPerRow,
    List<TierResponse> Tiers,
    List<SeatResponse> Seats);

public sealed record EventSummaryResponse(Guid Id, string Name, string Venue, int TotalSeats, int AvailableSeats, MoneyResponse FromPrice, MoneyResponse ToPrice);

public sealed record PagedResponse<T>(List<T> Items, int Page, int PageSize, int TotalCount, int TotalPages);

public sealed record HoldResponse(
    Guid Id,
    Guid EventId,
    string Status,
    DateTime ExpiresAtUtc,
    int ExtensionsRemaining,
    List<SeatResponse> Seats,
    MoneyResponse Total);

public sealed record TicketResponse(string Code, string Seat, string TierName, MoneyResponse Price);

public sealed record OrderResponse(Guid Id, Guid EventId, string EventName, MoneyResponse Total, List<TicketResponse> Tickets);

public sealed record TokenResponseModel(string AccessToken, string TokenType, DateTime ExpiresAtUtc);

public sealed record MeResponseModel(string Id, string Email, string DisplayName, List<string> Roles);

public sealed record ProblemResponse(string? Type, string? Title, int? Status, string? Detail, string? Code, string? TraceId, Dictionary<string, string[]>? Errors);

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}
