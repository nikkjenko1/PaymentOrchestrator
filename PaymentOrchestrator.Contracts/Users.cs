using System.ComponentModel.DataAnnotations;

namespace PaymentOrchestrator.Contracts;

public static class Roles
{
    public const string Admin = "Admin";
    public const string User = "User";
}

public sealed record LoginRequest([Required] string UserName, [Required] string Password);

public sealed record CreateUserRequest([Required] string UserName, [Required] string Password, [Required][AllowedValues(Roles.User, Roles.Admin)] string Role);

public sealed record MeResponse(string UserName, IReadOnlyList<string> Roles);

public sealed record UserResponse(string Id, string? UserName, IReadOnlyList<string> Roles);
