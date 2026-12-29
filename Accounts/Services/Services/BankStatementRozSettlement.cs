using Accounts.Models;

namespace Accounts.Services.Services;

/// <summary>Legacy tblBankStatment.Acct_Ref parity when linking bank lines to Roznamcha receipts.</summary>
internal static class BankStatementRozSettlement
{
    internal static string? ResolveRozDisplayRef(RoznamchaEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Ref) ? null : entry.Ref.Trim();

    internal static bool LooksLikeRoznamchaReference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        return text.Contains('-', StringComparison.Ordinal)
               && text.Any(char.IsLetter);
    }

    internal static void ApplySettledReceiptLink(
        BankStatement bank,
        RoznamchaEntry entry,
        string? userId,
        DateTime utcNow,
        int settledStatusId = 20)
    {
        RozBankSettlementParity.EnsureJournalMatchesBankSide(entry, bank);
        bank.IsSettled = true;
        bank.IsMatched = true;
        bank.MatchedRoznamchaEntryId = entry.Id;
        bank.StatusId = settledStatusId;
        var rozRef = ResolveRozDisplayRef(entry);
        if (!string.IsNullOrWhiteSpace(rozRef))
        {
            bank.Remarks = rozRef;
            // Bank statement grid AccountReference falls back to AccountNumber for settled rows.
            bank.AccountNumber = rozRef;
        }
        bank.UpdatedByUserId = userId;
        bank.UpdatedOnUtc = utcNow;
    }
}