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

    internal static void EnsureJournalMatchesBankLine(RoznamchaEntry entry, BankStatement bank)
    {
        EnsureJournalMatchesBankSide(entry, bank);

        var expectedAccount = StatementChartAccountId(entry);
        if (expectedAccount != bank.ChartAccountId)
            throw new InvalidOperationException(
                $"{entry.Ref ?? $"Entry #{entry.Id}"} can settle only with a bank line on its own statement account.");

        if (bank.PostingDate != entry.TransDate)
            throw new InvalidOperationException(
                $"{entry.Ref ?? $"Entry #{entry.Id}"} can settle only with a bank line on the same date.");

        var signedAmount = (entry.CurrencyId == 2 ? entry.UsdAmount : entry.Amount).GetValueOrDefault();
        var amount = Math.Abs(signedAmount);
        var usesDebit = entry.RoznamchaTypeId == 1 || signedAmount < 0;
        var bankAmount = usesDebit ? bank.Debit.GetValueOrDefault() : bank.Credit.GetValueOrDefault();

        if (amount == 0 || bankAmount != amount)
            throw new InvalidOperationException(
                $"{entry.Ref ?? $"Entry #{entry.Id}"} can settle only with a bank line of the same amount.");

        if (bank.IsSettled && bank.MatchedRoznamchaEntryId != entry.Id)
            throw new InvalidOperationException(
                $"{entry.Ref ?? $"Entry #{entry.Id}"} cannot settle with a bank line that is already settled to another entry.");

        if (bank.MatchedRoznamchaEntryId is long matchedId && matchedId != entry.Id)
            throw new InvalidOperationException(
                $"{entry.Ref ?? $"Entry #{entry.Id}"} cannot settle with a bank line that is already linked to another entry.");
    }

    internal static void EnsureJournalMatchesBankSide(RoznamchaEntry entry, BankStatement bank)
    {
        var debit = bank.Debit.GetValueOrDefault() > 0 && bank.Credit.GetValueOrDefault() <= 0;
        var credit = bank.Credit.GetValueOrDefault() > 0 && bank.Debit.GetValueOrDefault() <= 0;
        var payment = entry.RoznamchaTypeId == 1;
        if (payment)
        {
            if (!debit)
                throw new InvalidOperationException(
                    $"{entry.Ref ?? $"Entry #{entry.Id}"} is a payment and can settle only with a bank debit line.");
            return;
        }

        if (credit)
            return;

        // Copay refunds are stored as negative receipts and settle to the bank debit that paid them out.
        var amount = entry.UsdAmount ?? entry.Amount ?? 0;
        if (amount < 0 && debit)
            return;

        throw new InvalidOperationException(
            $"{entry.Ref ?? $"Entry #{entry.Id}"} is a receipt and can settle only with a bank credit line.");
    }

    internal static bool IsClaimedByAnotherJournal(BankStatement bank, string? entryRef)
    {
        var own = entryRef?.Trim();
        return IsForeignJournalRef(bank.AccountNumber, own) || IsForeignJournalRef(bank.Remarks, own);
    }

    private static bool IsForeignJournalRef(string? value, string? ownRef)
    {
        var text = value?.Trim();
        if (string.IsNullOrWhiteSpace(text) || !text.Contains('-', StringComparison.Ordinal))
            return false;
        if (!text.StartsWith("SACR-", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("SADB-", StringComparison.OrdinalIgnoreCase))
            return false;
        return string.IsNullOrWhiteSpace(ownRef)
            || !string.Equals(text, ownRef, StringComparison.OrdinalIgnoreCase);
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