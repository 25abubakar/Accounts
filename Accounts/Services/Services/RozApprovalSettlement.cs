using Accounts.Data;
using Accounts.Models;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>Stages a bank link alongside a new approval. The caller saves both logs and both rows together.</summary>
internal static class RozApprovalSettlement
{
    internal static async Task<bool> TryMatchAsync(
        ApplicationDbContext db, RoznamchaEntry entry, string? process, string? userId, CancellationToken ct)
    {
        if (process is not ("Payment" or "Receipt") || !entry.IsApproved || entry.IsDeleted ||
            entry.IsSettled || entry.IsMatchedCopay || !string.IsNullOrWhiteSpace(entry.BankLtRef))
            return false;
        if (!entry.IsShow)
        {
            var cardIds = await RozInternalTransferRules.LoadCreditCardStatementAccountIdsAsync(db, entry.TenantId, ct);
            if (!RozInternalTransferRules.IsHiddenCardTransferReceipt(entry, cardIds))
                return false;
        }

        var billing = process == "Receipt" && await IsBillingReceiptAsync(db, entry, ct);
        BankStatement? bank;
        if (billing)
        {
            bank = await FindBillingMatchAsync(db, entry, automatic: true, ct);
        }
        else
        {
            var payment = process == "Payment";
            var accountId = payment ? entry.FromAccountId : entry.ToAccountId;
            var amount = Math.Abs((entry.CurrencyId == 2 ? entry.UsdAmount : entry.Amount).GetValueOrDefault());
            if (amount == 0 || !accountId.HasValue || !await db.AccountsChartAccounts.AsNoTracking().AnyAsync(a =>
                    a.TenantId == entry.TenantId && a.Id == accountId && a.IsStatement && a.BankAccountNumber != null, ct))
                return false;

            var candidates = OpenLines(db, entry).Where(b => b.ChartAccountId == accountId &&
                b.PostingDate == entry.TransDate &&
                (payment ? b.Debit == amount : b.Credit == amount));
            if (!string.IsNullOrWhiteSpace(entry.InstrumentNo))
                candidates = candidates.Where(b => b.InstrumentNo == entry.InstrumentNo);
            var matches = await candidates.Take(2).ToListAsync(ct);
            matches.RemoveAll(b => RozBankSettlementParity.IsClaimedByAnotherJournal(b, entry.Ref));
            bank = matches.Count == 1 ? matches[0] : null;
        }

        // A tracked line may already be claimed by an earlier entry in the same bulk save.
        if (bank == null || bank.IsSettled || bank.IsMatched || bank.MatchedRoznamchaEntryId.HasValue)
            return false;
        var settledId = await RoznamchaStatusCatalog.Query(db, process)
            .Where(s => s.Code == "SETTLED").Select(s => (int?)s.Id).FirstOrDefaultAsync(ct);
        if (!settledId.HasValue) return false;
        var manualSettleId = await RozManualSettleStatus.ResolveWriteStatusIdAsync(
            db, entry.TenantId, process, settledId.Value, ct,
            entry.FromAccountId, entry.ToAccountId, bank.ChartAccountId);
        Apply(db, entry, bank, settledId.Value, userId, billing, null, automatic: true, manualSettleId);
        return true;
    }

    private static IQueryable<BankStatement> OpenLines(ApplicationDbContext db, RoznamchaEntry entry) =>
        db.BankStatements.Where(b => b.TenantId == entry.TenantId && !b.IsSettled && !b.IsMatched &&
            !b.IsReversal && b.MatchedRoznamchaEntryId == null);

    private static async Task<bool> IsBillingReceiptAsync(ApplicationDbContext db, RoznamchaEntry entry, CancellationToken ct)
    {
        var category = await BillingCategoryResolver.ResolveBillingCategoryIdAsync(db, entry.TenantId, ct);
        return category.HasValue && await BillingCategoryResolver.ApplyBillingCategoryFilter(
            db.RoznamchaEntries.AsNoTracking(), db, entry.TenantId, category.Value).AnyAsync(e => e.Id == entry.Id, ct);
    }

    internal static async Task<BankStatement?> FindBillingMatchAsync(
        ApplicationDbContext db, RoznamchaEntry entry, bool automatic, CancellationToken ct)
    {
        if (entry.UsdAmount is not > 0m) return null;
        var instrument = !string.IsNullOrWhiteSpace(entry.InstrumentNo);
        var last = entry.TransDate.AddDays(29);
        var candidates = await OpenLines(db, entry)
            .Where(b => b.ChartAccountId != null && b.Credit > 0 && ((instrument && b.InstrumentNo == entry.InstrumentNo) ||
                (b.Credit == entry.UsdAmount && b.PostingDate >= entry.TransDate && b.PostingDate <= last)))
            .OrderBy(b => b.Id).ToListAsync(ct);
        candidates.RemoveAll(b => b.IsSettled || b.IsMatched || b.MatchedRoznamchaEntryId.HasValue);
        var bank = LegacyAccountBankSettleMatch.PickBilling(entry, candidates);
        if (bank == null || !automatic) return bank;

        // Preserve the legacy priority but don't auto-post a conflicting amount or a tied match.
        if (bank.Credit != entry.UsdAmount) return null;
        var byInstrument = instrument && bank.InstrumentNo == entry.InstrumentNo;
        return candidates.Any(other => other.Id != bank.Id && (byInstrument
            ? other.InstrumentNo == entry.InstrumentNo
            : other.PostingDate == bank.PostingDate && other.Credit == entry.UsdAmount)) ? null : bank;
    }

    internal static void Apply(ApplicationDbContext db, RoznamchaEntry entry, BankStatement bank,
        int statusId, string? userId, bool billing, string? comments, bool automatic,
        int? manualSettleStatusId = null)
    {
        var now = DateTime.UtcNow;
        var reference = bank.ReferenceNumber ?? bank.BankRef ?? bank.TransactionReferenceNumber ?? $"LT-ST-{bank.Id}";
        if (billing)
            RozBankSettlementParity.EnsureJournalMatchesBankSide(entry, bank);
        else
            RozBankSettlementParity.EnsureJournalMatchesBankLine(entry, bank);
        if (billing)
        {
            BankStatementRozSettlement.ApplySettledReceiptLink(bank, entry, userId, now, statusId);
            entry.ToAccountId = bank.ChartAccountId;
            entry.IsClosed = false;
        }
        else
        {
            var expectedAccount = RozBankSettlementParity.StatementChartAccountId(entry);
            var payment = entry.RoznamchaTypeId == 1;
            var correctSide = payment ? bank.Debit.GetValueOrDefault() > 0 : bank.Credit.GetValueOrDefault() > 0;
            if (expectedAccount != bank.ChartAccountId || !correctSide)
                throw new InvalidOperationException(
                    $"{entry.Ref ?? $"Entry #{entry.Id}"} can settle only with its own {(payment ? "From-account debit" : "To-account credit")} bank line.");

            bank.IsSettled = true;
            bank.IsMatched = true;
            bank.MatchedRoznamchaEntryId = entry.Id;
            var rozRef = string.IsNullOrWhiteSpace(entry.Ref) ? $"Entry #{entry.Id}" : entry.Ref.Trim();
            bank.Remarks = rozRef;
            bank.AccountNumber = rozRef[..Math.Min(50, rozRef.Length)];
            bank.UpdatedByUserId = userId;
            bank.UpdatedOnUtc = now;
        }
        entry.BankLtRef = reference;
        entry.IsSettled = true;
        entry.IsApproved = true;
        entry.IsLocked = true;
        var receipt = entry.RoznamchaTypeId == 2;
        var manualStatusId = manualSettleStatusId ?? 1066;
        if (!automatic)
        {
            entry.IsManual = true;
            statusId = manualStatusId;
        }
        else if (receipt && entry.IsManual)
            statusId = manualStatusId;
        else if (receipt)
            entry.IsManual = false;
        entry.EnterStatusId = statusId;
        entry.UpdatedByUserId = userId;
        entry.UpdatedOnUtc = now;
        var notes = receipt
            ? automatic
                ? $"Auto settled with bank statement {reference}"
                : $"Manual settled with bank statement {reference}. {comments}".Trim()
            : automatic ? $"Auto-settled on approval with bank statement {reference}"
                : comments ?? $"Matched bank statement {reference}";
        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = entry.TenantId, RoznamchaEntryId = entry.Id,
            Action = receipt ? (automatic ? "AutoSettledBank" : "ManualSettledBank") : "SettledBank",
            Notes = notes,
            StatusId = statusId, ProcessedByUserId = userId, ProcessedOnUtc = now
        });
    }
}
