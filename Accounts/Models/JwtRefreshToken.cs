using System.ComponentModel.DataAnnotations;

namespace Accounts.Models;

public sealed class JwtRefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(450)]
    public string UserId { get; set; } = string.Empty;

    [MaxLength(64)]
    public string TokenHash { get; set; } = string.Empty;

    public DateTime ExpiresOnUtc { get; set; }
    public DateTime CreatedOnUtc { get; set; }

    [MaxLength(45)]
    public string? CreatedByIp { get; set; }

    [MaxLength(300)]
    public string? UserAgent { get; set; }

    public DateTime? RevokedOnUtc { get; set; }

    [MaxLength(45)]
    public string? RevokedByIp { get; set; }

    [MaxLength(64)]
    public string? ReplacedByTokenHash { get; set; }

    [MaxLength(100)]
    public string? RevocationReason { get; set; }

    public ApplicationUser User { get; set; } = null!;
}
