namespace TicketForge.Web.Api;

public sealed record RegisterRequest(string? Email, string? Password, string? DisplayName);

public sealed record RegisterResponse(string Id, string Email, string DisplayName);

public sealed record TokenRequest(string? Email, string? Password);

public sealed record TokenResponse(string AccessToken, string TokenType, DateTime ExpiresAtUtc);

public sealed record MeResponse(string Id, string Email, string DisplayName, IReadOnlyList<string> Roles);

public sealed record PriceTierRequest(string Name, int RowCount, decimal Price);

public sealed record CreateEventRequest(
    string Name,
    string? Description,
    string Venue,
    DateTimeOffset StartsAt,
    string Currency,
    int SeatsPerRow,
    IReadOnlyList<PriceTierRequest> Tiers);

public sealed record CreateHoldRequest(IReadOnlyList<Guid>? SeatIds);

public sealed record BestAvailableRequest(int Quantity, string? Tier);
