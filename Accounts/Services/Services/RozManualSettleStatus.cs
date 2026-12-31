using Accounts.Data;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>Manual bank settlement status. Auto settle stays Settled.</summary>
public static class RozManualSettleStatus
{
    public const string Name = "M Settle";
    public const string Code = "M SETTLE";
    public const string ColorCode = "#05F8F3";
    public const string FontColor = "#0f172a";
    public const int SettledStatusId = 20;
    public const int CopaySettledStatusId = 1082;

    /// <summary>SAASC OrganizationTree id. M Settle stays only here, and only on Unaccounted accounts.</summary>
    public const int SaascOrganizationTreeId = 204;

    // Step 1 removed M Settle from Lal Technologies, OrganizationTree id 4.
    // Step 2 commented M Settle off for OrganizationTree ids 1, 5, 207, 220, 223.
    // public const int LalTechnologiesOrganizationTreeId = 4;
    // private static readonly int[] CommentedOrganizationTreeIds = [1, 5, 207, 220, 223];

    public static Task<int?> FindIdAsync(
        ApplicationDbContext db,
        string? processName,
        CancellationToken ct = default) =>
        RoznamchaStatusCatalog.FindStatusIdAsync(db, processName, Name, ct);

    public static bool IsManualSettleName(string? statusName) =>
        string.Equals(statusName?.Trim(), Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Generic settled labels that become M Settle when the row was settled manually.</summary>
    public static bool IsGenericSettledStatus(int? statusId) =>
        statusId is null or 20 or 1066 or 1082;

    /// <summary>Copay manual settle previously stored the target channel status.</summary>
    public static bool IsCopayManualSettleStatus(int? statusId) =>
        IsGenericSettledStatus(statusId) || statusId is 1081 or 1083 or 1087 or 1103;

    public static bool ShouldUseManualSettle(bool isManual, bool isSettled, int? statusId) =>
        isManual && isSettled && (IsGenericSettledStatus(statusId) || statusId == 1103);

    public static bool ShouldUseCopayManualSettle(bool isManual, bool isSettled, int? statusId) =>
        isManual && isSettled && IsCopayManualSettleStatus(statusId);

    public static bool IsUnaccountedAccountName(string? accountName) =>
        !string.IsNullOrWhiteSpace(accountName)
        && accountName.Contains("Unaccounted", StringComparison.OrdinalIgnoreCase);

    public static async Task<ManualSettleScope> LoadScopeAsync(
        ApplicationDbContext db,
        int tenantId,
        CancellationToken ct = default)
    {
        var organizationTreeId = await db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => (int?)tenant.OrganizationTreeId)
            .FirstOrDefaultAsync(ct);

        if (organizationTreeId != SaascOrganizationTreeId)
            return new ManualSettleScope(false, []);

        var accountIds = await db.AccountsChartAccounts.AsNoTracking()
            .Where(account => account.TenantId == tenantId && account.AccountName.Contains("Unaccounted"))
            .Select(account => account.Id)
            .ToListAsync(ct);

        return new ManualSettleScope(true, accountIds.ToHashSet());
    }

    public static bool Allows(ManualSettleScope scope, params int?[] accountIds) =>
        scope.Enabled && accountIds.Any(accountId => accountId is int id && scope.UnaccountedAccountIds.Contains(id));

    public static async Task<int> ResolveWriteStatusIdAsync(
        ApplicationDbContext db,
        int tenantId,
        string processName,
        int legacyStatusId,
        CancellationToken ct,
        params int?[] accountIds)
    {
        var scope = await LoadScopeAsync(db, tenantId, ct);
        if (!Allows(scope, accountIds))
            return legacyStatusId;

        return await FindIdAsync(db, processName, ct) ?? legacyStatusId;
    }
}

public sealed record ManualSettleScope(bool Enabled, HashSet<int> UnaccountedAccountIds);
