using Accounts.Models;

namespace Accounts.Services.Interfaces;

public sealed record JwtTokenPair(
    string AccessToken,
    DateTime AccessTokenExpiresUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresUtc);

public interface IJwtTokenService
{
    Task<JwtTokenPair> IssueAsync(ApplicationUser user, bool rememberMe, CancellationToken ct = default);
    Task<(ApplicationUser? User, JwtTokenPair? Tokens)> RefreshAsync(
        string refreshToken,
        CancellationToken ct = default);
    Task RevokeAsync(string refreshToken, string reason, CancellationToken ct = default);
}
