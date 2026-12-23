using Accounts.Data;
using Accounts.Models;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>
/// Statement-account Payment/Receipt rows are settled only when a bank line is settled and linked.
/// </summary>
internal static class RozBankSettlementParity
{
    internal static int? StatementChartAccountId(RoznamchaEntry entry) =>
        entry.RoznamchaTypeId == 1 ? entry.FromAccountId : entry.ToAccountId;

    internal static async Task<HashSet<int>> LoadStatementAccountIdsAsync(
        ApplicationDbContext db, int tenantId, CancellationToken ct) =>
        await db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsStatement)
            .Select(x => x.Id)
            .ToHashSetAsync(ct);

    internal static bool UsesStatementBankSettlement(RoznamchaEntry entry, IReadOnlySet<int> statementAccountIds)
    {
        var accountId = StatementChartAccountId(entry);
        return accountId.HasValue && statementAccountIds.Contains(accountId.Value);
    }

    internal static async Task<bool> HasBankSettlementLinkAsync(
        ApplicationDbContext db,
        RoznamchaEntry entry,
        CancellationToken ct)
    {
        var accountId = StatementChartAccountId(entry);
        if (!accountId.HasValue)
            return false;

        var isPayment = entry.RoznamchaTypeId == 1;
        var linked = await db.BankStatements.AsNoTracking().AnyAsync(bank =>
            bank.TenantId == entry.TenantId
            && bank.ChartAccountId == accountId
            && bank.IsSettled
            && (isPayment ? bank.Debit > 0 : bank.Credit > 0)
            && bank.MatchedRoznamchaEntryId == entry.Id, ct);
        if (linked)
            return true;

        var bankLtRef = entry.BankLtRef?.Trim();
        if (string.IsNullOrEmpty(bankLtRef))
            return false;

        return await db.BankStatements.AsNoTracking().AnyAsync(bank =>
            bank.TenantId == entry.TenantId
            && bank.ChartAccountId == accountId
            && bank.IsSettled
            && (isPayment ? bank.Debit > 0 : bank.Credit > 0)
            && (bank.ReferenceNumber == bankLtRef || bank.BankRef == bankLtRef || bank.TransactionReferenceNumber == bankLtRef), ct);
    }

    internal static async Task<HashSet<long>> LoadBankLinkedEntryIdsAsync(
        ApplicationDbContext db,
        int tenantId,
        IReadOnlyCollection<long> entryIds,
        CancellationToken ct)
    {
        if (entryIds.Count == 0)
            return [];

        var matched = await db.BankStatements.AsNoTracking()
            .Where(bank => bank.TenantId == tenantId
                && bank.IsSettled
                && bank.MatchedRoznamchaEntryId.HasValue
                && entryIds.Contains(bank.MatchedRoznamchaEntryId.Value))
            .Select(bank => bank.MatchedRoznamchaEntryId!.Value)
            .ToHashSetAsync(ct);

        var refRows = await db.RoznamchaEntries.AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entryIds.Contains(entry.Id) && entry.BankLtRef != null)
            .Select(entry => new { entry.Id, entry.RoznamchaTypeId, entry.ToAccountId, entry.FromAccountId, Ref = entry.BankLtRef })
            .ToListAsync(ct);

        foreach (var row in refRows)
        {
            if (matched.Contains(row.Id))
                continue;
            var accountId = row.RoznamchaTypeId == 1 ? row.FromAccountId : row.ToAccountId;
            if (!accountId.HasValue)
                continue;
            var bankLtRef = row.Ref!.Trim();
            var isPayment = row.RoznamchaTypeId == 1;
            var hasRef = await db.BankStatements.AsNoTracking().AnyAsync(bank =>
                bank.TenantId == tenantId
                && bank.ChartAccountId == accountId
                && bank.IsSettled
                && (isPayment ? bank.Debit > 0 : bank.Credit > 0)
                && (bank.ReferenceNumber == bankLtRef || bank.BankRef == bankLtRef || bank.TransactionReferenceNumber == bankLtRef), ct);
            if (hasRef)
                matched.Add(row.Id);
        }

        return matched;
    }

    internal static async Task ReconcileFlagsWithBankAsync(
        ApplicationDbContext db,
        RoznamchaEntry entry,
        int? approvedStatusId,
        int? settledStatusId,
        CancellationToken ct)
    {
        var statementIds = await LoadStatementAccountIdsAsync(db, entry.TenantId, ct);
        if (!UsesStatementBankSettlement(entry, statementIds))
            return;

        var hasBank = await HasBankSettlementLinkAsync(db, entry, ct);
        if (hasBank)
        {
            if (!entry.IsSettled && settledStatusId.HasValue)
            {
                entry.IsSettled = true;
                entry.IsApproved = true;
                entry.IsLocked = true;
                entry.EnterStatusId = settledStatusId.Value;
            }
            return;
        }

        // Legacy LTAccount does not auto-clear roz settlement when bank flags drift; only explicit unsettle.
    }
}