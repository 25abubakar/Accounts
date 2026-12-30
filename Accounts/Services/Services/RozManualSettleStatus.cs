using Accounts.Data;

namespace Accounts.Services.Services;

/// <summary>Manual bank settlement status. Auto settle stays Settled.</summary>
public static class RozManualSettleStatus
{
    public const string Name = "M Settle";
    public const string Code = "M SETTLE";
    public const string ColorCode = "#05F8F3";
    public const string FontColor = "#0f172a";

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
        IsGenericSettledStatus(statusId) || statusId is 1081 or 1083 or 1087;

    public static bool ShouldUseManualSettle(bool isManual, bool isSettled, int? statusId) =>
        isManual && isSettled && IsGenericSettledStatus(statusId);

    public static bool ShouldUseCopayManualSettle(bool isManual, bool isSettled, int? statusId) =>
        isManual && isSettled && IsCopayManualSettleStatus(statusId);
}
