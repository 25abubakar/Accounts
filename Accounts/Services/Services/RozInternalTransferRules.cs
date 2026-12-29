using Accounts.Data;
using Accounts.Models;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>
/// Old LTAccount internal-transfer visibility:
/// Payment stays on Payment Roz. A receipt whose To account is a credit-card
/// statement account stays off Receipt Roz and the visible ledger, and still settles
/// against that card account's credit line.
/// </summary>
internal static class RozInternalTransferRules
{
    internal static async Task<bool> BothAccountsAreStatementAsync(
        ApplicationDbContext db,
        int tenantId,
        int? fromAccountId,
        int? toAccountId,
        CancellationToken ct)
    {
        if (fromAccountId is not > 0 || toAccountId is not > 0)
            return false;

        var statementCount = await db.AccountsChartAccounts.AsNoTracking()
            .CountAsync(account =>
                account.TenantId == tenantId
                && account.IsStatement
                && (account.Id == fromAccountId || account.Id == toAccountId), ct);
        return statementCount == 2;
    }

    internal static async Task<HashSet<int>> LoadCreditCardStatementAccountIdsAsync(
        ApplicationDbContext db,
        int tenantId,
        CancellationToken ct)
    {
        var ids = await (
            from account in db.AccountsChartAccounts.AsNoTracking()
            join category in db.AccountsCategories.AsNoTracking()
                on account.CategoryId equals category.Id
            where account.TenantId == tenantId
                  && account.IsStatement
                  && category.TenantId == tenantId
                  && (category.Name == "Credit Cards" || category.Code == "CREDIT_CARDS" || category.Id == 56)
            select account.Id).ToListAsync(ct);
        return ids.ToHashSet();
    }

    internal static bool IsHiddenCardTransferReceipt(
        RoznamchaEntry entry,
        IReadOnlySet<int> creditCardStatementAccountIds) =>
        entry.RoznamchaTypeId == 2
        && entry.InternalTransferGroupId.HasValue
        && entry.ToAccountId.HasValue
        && creditCardStatementAccountIds.Contains(entry.ToAccountId.Value);

    internal static async Task ApplyVisibilityAsync(
        ApplicationDbContext db,
        RoznamchaEntry source,
        RoznamchaEntry counterpart,
        CancellationToken ct)
    {
        var payment = source.RoznamchaTypeId == 1 ? source : counterpart;
        var receipt = source.RoznamchaTypeId == 2 ? source : counterpart;
        payment.IsShow = true;

        var cardIds = await LoadCreditCardStatementAccountIdsAsync(db, source.TenantId, ct);
        receipt.IsShow = !IsHiddenCardTransferReceipt(receipt, cardIds);
    }
}
