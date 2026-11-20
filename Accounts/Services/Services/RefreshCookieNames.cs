namespace Accounts.Services.Services
{
    /// <summary>
    /// Selects the refresh cookie for one browser session. A missing or invalid
    /// session header stays on the legacy name. It never falls back to another
    /// session's cookie.
    /// </summary>
    public static class RefreshCookieNames
    {
        public static string ForSession(string? sessionHeader, string legacyName)
        {
            return Guid.TryParse(sessionHeader, out var sessionId)
                ? $"{legacyName}.{sessionId:N}"
                : legacyName;
        }
    }
}
