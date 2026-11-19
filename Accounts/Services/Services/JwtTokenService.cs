using Accounts.Configuration;
using Accounts.Authorization;
using Accounts.Data;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Diagnostics;
using Accounts.Concurrency;
using Accounts.Diagnostics;
using System.Text;

namespace Accounts.Services.Services;

public sealed class JwtTokenService : IJwtTokenService
{
    /// <summary>
    /// A second presentation of a token that was just rotated is a delayed copy of
    /// the request that already won. It gets no new refresh token and does not
    /// revoke the user's other sessions. After this window, or when the token was
    /// revoked for any reason other than that rotation, every active refresh token
    /// for the user is revoked. IP address and user agent are not used.
    /// The in-process gate only avoids duplicate work in one process. The database
    /// update is what allows exactly one replacement to be stored.
    /// </summary>
    internal static readonly TimeSpan RotationReplayGrace = TimeSpan.FromSeconds(30);

    private static readonly KeyedSingleFlight RefreshGates = new();
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly JwtOptions _options;
    private readonly IHttpContextAccessor _http;
    private readonly TimeProvider _clock;

    public JwtTokenService(
        ApplicationDbContext db,
        UserManager<ApplicationUser> users,
        IOptions<JwtOptions> options,
        IHttpContextAccessor http,
        TimeProvider clock)
    {
        _db = db;
        _users = users;
        _options = options.Value;
        _http = http;
        _clock = clock;
    }

    public async Task<JwtTokenPair> IssueAsync(
        ApplicationUser user,
        bool rememberMe,
        CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var accessExpires = now.AddMinutes(_options.AccessTokenMinutes);
        var refreshExpires = now.AddDays(
            rememberMe ? _options.RememberMeRefreshTokenDays : _options.RefreshTokenDays);
        var refreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

        var claims = await BuildClaimsAsync(user);
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey)),
            SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(
            _options.Issuer,
            _options.Audience,
            claims,
            notBefore: now,
            expires: accessExpires,
            signingCredentials: credentials);

        _db.JwtRefreshTokens.Add(new JwtRefreshToken
        {
            UserId = user.Id,
            TokenHash = Hash(refreshToken),
            CreatedOnUtc = now,
            ExpiresOnUtc = refreshExpires,
            CreatedByIp = ClientIp(),
            UserAgent = UserAgent()
        });
        await _db.SaveChangesAsync(ct);

        return new JwtTokenPair(
            new JwtSecurityTokenHandler().WriteToken(jwt),
            accessExpires,
            refreshToken,
            refreshExpires);
    }

    public async Task<(ApplicationUser? User, JwtTokenPair? Tokens)> RefreshAsync(
        string refreshToken,
        CancellationToken ct = default)
    {
        var hash = Hash(refreshToken);
        var wait = Stopwatch.StartNew();
        using var gate = await RefreshGates.AcquireAsync(hash, ct);
        wait.Stop();
        RequestTrace.AddStage(_http.HttpContext, "refresh-lock", wait.ElapsedMilliseconds);
        return await RefreshCoreAsync(refreshToken, hash, ct);
    }

    internal async Task<(ApplicationUser? User, JwtTokenPair? Tokens)> RefreshCoreAsync(
        string refreshToken,
        string hash,
        CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var stored = await _db.JwtRefreshTokens
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(x => x.User)
            .SingleOrDefaultAsync(x => x.TokenHash == hash, ct);

        if (stored == null || stored.ExpiresOnUtc <= now)
            return (null, null);

        if (stored.RevokedOnUtc.HasValue)
        {
            var delayedRotation =
                string.Equals(stored.RevocationReason, "Rotated", StringComparison.Ordinal) &&
                stored.RevokedOnUtc.Value >= now.Subtract(RotationReplayGrace);
            if (delayedRotation)
                return (null, null);

            await RevokeAllActiveAsync(stored.UserId, "Refresh token reuse detected", now, ct);
            return (null, null);
        }

        if (stored.User.LockoutEnd > DateTimeOffset.UtcNow)
            return (null, null);

        var replacement = await CreateReplacementAsync(stored.User, stored.ExpiresOnUtc, now, ct);
        var replacementHash = Hash(replacement.RefreshToken);
        var revokedByIp = ClientIp();
        var rotated = await _db.JwtRefreshTokens
            .IgnoreQueryFilters()
            .Where(x => x.TokenHash == hash && x.RevokedOnUtc == null && x.ExpiresOnUtc > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.RevokedOnUtc, now)
                .SetProperty(x => x.RevokedByIp, revokedByIp)
                .SetProperty(x => x.ReplacedByTokenHash, replacementHash)
                .SetProperty(x => x.RevocationReason, "Rotated"), ct);

        if (rotated != 1)
        {
            // Another request already stored the replacement. This caller receives
            // no second token and does not revoke the user's other sessions.
            var pending = _db.ChangeTracker.Entries<JwtRefreshToken>()
                .SingleOrDefault(entry => entry.Entity.TokenHash == replacementHash);
            if (pending != null) pending.State = EntityState.Detached;
            return (null, null);
        }

        await _db.SaveChangesAsync(ct);
        return (stored.User, replacement);
    }

    public async Task RevokeAsync(
        string refreshToken,
        string reason,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return;
        var hash = Hash(refreshToken);
        var stored = await _db.JwtRefreshTokens
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
        if (stored == null || stored.RevokedOnUtc.HasValue) return;

        stored.RevokedOnUtc = _clock.GetUtcNow().UtcDateTime;
        stored.RevokedByIp = ClientIp();
        stored.RevocationReason = reason;
        await _db.SaveChangesAsync(ct);
    }

    private async Task<JwtTokenPair> CreateReplacementAsync(
        ApplicationUser user,
        DateTime originalRefreshExpiry,
        DateTime now,
        CancellationToken ct)
    {
        var accessExpires = now.AddMinutes(_options.AccessTokenMinutes);
        var refreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        var claims = await BuildClaimsAsync(user);
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey)),
            SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(
            _options.Issuer,
            _options.Audience,
            claims,
            notBefore: now,
            expires: accessExpires,
            signingCredentials: credentials);

        _db.JwtRefreshTokens.Add(new JwtRefreshToken
        {
            UserId = user.Id,
            TokenHash = Hash(refreshToken),
            CreatedOnUtc = now,
            ExpiresOnUtc = originalRefreshExpiry,
            CreatedByIp = ClientIp(),
            UserAgent = UserAgent()
        });

        return new JwtTokenPair(
            new JwtSecurityTokenHandler().WriteToken(jwt),
            accessExpires,
            refreshToken,
            originalRefreshExpiry);
    }

    private async Task<List<Claim>> BuildClaimsAsync(ApplicationUser user)
    {
        var claims = (await _users.GetClaimsAsync(user)).ToList();
        claims.RemoveAll(c => c.Type is ClaimTypes.NameIdentifier or ClaimTypes.Name or ClaimTypes.Email or ClaimTypes.Role ||
            c.Type == ITenantService.ClaimTenantId ||
            c.Type == ITenantService.ClaimIsSuperAdmin ||
            c.Type == ITenantService.ClaimIsTenantAdmin ||
            c.Type == AccountClaimTypes.StaffId);
        claims.Add(new Claim(JwtRegisteredClaimNames.Sub, user.Id));
        claims.Add(new Claim(ClaimTypes.NameIdentifier, user.Id));
        claims.Add(new Claim(ClaimTypes.Name, user.UserName ?? user.Id));
        if (!string.IsNullOrWhiteSpace(user.Email))
            claims.Add(new Claim(ClaimTypes.Email, user.Email));
        claims.Add(new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")));
        claims.Add(new Claim(ITenantService.ClaimIsSuperAdmin, user.IsSuperAdmin.ToString().ToLowerInvariant()));
        claims.Add(new Claim(ITenantService.ClaimIsTenantAdmin, user.IsTenantAdmin.ToString().ToLowerInvariant()));
        if (user.TenantId.HasValue)
            claims.Add(new Claim(ITenantService.ClaimTenantId, user.TenantId.Value.ToString()));

        var staffId = await _db.Persons.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(person => person.IdentityUserId == user.Id)
            .Select(person => person.Staff != null ? (Guid?)person.Staff.StaffId : null)
            .FirstOrDefaultAsync();
        if (staffId.HasValue)
            claims.Add(new Claim(AccountClaimTypes.StaffId, staffId.Value.ToString()));

        foreach (var role in await _users.GetRolesAsync(user))
            claims.Add(new Claim(ClaimTypes.Role, role));
        return claims;
    }

    private async Task RevokeAllActiveAsync(
        string userId,
        string reason,
        DateTime now,
        CancellationToken ct)
    {
        var active = await _db.JwtRefreshTokens
            .IgnoreQueryFilters()
            .Where(x => x.UserId == userId && x.RevokedOnUtc == null && x.ExpiresOnUtc > now)
            .ToListAsync(ct);
        foreach (var token in active)
        {
            token.RevokedOnUtc = now;
            token.RevokedByIp = ClientIp();
            token.RevocationReason = reason;
        }
        await _db.SaveChangesAsync(ct);
    }

    internal static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private string? ClientIp() => _http.HttpContext?.Connection.RemoteIpAddress?.ToString();

    private string? UserAgent()
    {
        var value = _http.HttpContext?.Request.Headers.UserAgent.ToString();
        return value?.Length > 300 ? value[..300] : value;
    }
}
