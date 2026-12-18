using Microsoft.AspNetCore.Identity;

namespace TicketForge.Infrastructure.Identity;

public sealed class AppUser : IdentityUser
{
    public const int DisplayNameMaxLength = 80;

    public string DisplayName { get; set; } = string.Empty;
}

public static class Roles
{
    public const string Admin = "Admin";
}
