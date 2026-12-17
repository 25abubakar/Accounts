namespace Accounts.Services.Interfaces
{
    public sealed record AccountScopeAccessResult(bool IsAllowed, string Code, string Message)
    {
        public const string ScopeCheckTimeoutCode = "SCOPE_CHECK_TIMEOUT";

        public static AccountScopeAccessResult Allowed() => new(true, "OK", string.Empty);
        public static AccountScopeAccessResult Denied(string message) =>
            new(false, "ACCOUNT_SCOPE_DISABLED", message);
        public static AccountScopeAccessResult TransientDenied(string message) =>
            new(false, ScopeCheckTimeoutCode, message);
    }

    public interface IAccountScopeAccessService
    {
        Task<AccountScopeAccessResult> ValidateAsync(string userId, CancellationToken cancellationToken = default);
        void InvalidateUser(string userId);
        void InvalidateAll();
    }
}
