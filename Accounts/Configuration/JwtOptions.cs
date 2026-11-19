namespace Accounts.Configuration;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "LTMS.Api";
    public string Audience { get; set; } = "LTMS.Web";
    public string SigningKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 7;
    public int RememberMeRefreshTokenDays { get; set; } = 30;
    public string RefreshCookieName { get; set; } = ".Accounts.RefreshToken";
}
