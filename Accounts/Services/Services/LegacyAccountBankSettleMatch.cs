using Accounts.Models;

namespace Accounts.Services.Services;

/// <summary>
/// Payment/Receipt bank settle rules from the live old LTAccount button
/// RoznamchaService.SettledAccountsEntryAsync. First matching statement row wins.
/// </summary>
internal static class LegacyAccountBankSettleMatch
{
    internal static BankStatement? Pick(
        RoznamchaEntry entry,
        int chartAccountId,
        IReadOnlyList<BankStatement> unsettledInDateRange)
    {
        // Live old settle: payment matches bank Debit, receipt matches bank Credit.
        // Currency 2 uses the USD ledger amount. Posting date must equal TransDate.
        var usd = entry.CurrencyId == 2;
        if (entry.RoznamchaTypeId == 1)
        {
            if (entry.FromAccountId != chartAccountId)
                return null;
            var debit = LedgerSideAmount(entry, chartAccountId, creditSide: false, usd: usd);
            return debit == null
                ? null
                : First(unsettledInDateRange, row => row.PostingDate == entry.TransDate && row.Debit == debit);
        }

        if (entry.ToAccountId != chartAccountId)
            return null;
        var credit = LedgerSideAmount(entry, chartAccountId, creditSide: true, usd: usd);
        return credit == null
            ? null
            : First(unsettledInDateRange, row => row.PostingDate == entry.TransDate && row.Credit == credit);
    }

    internal static BankStatement? PickBilling(
        RoznamchaEntry entry,
        IReadOnlyList<BankStatement> unsettledStatements)
    {
        if (entry.UsdAmount == null || entry.UsdAmount <= 0m)
            return null;

        var amount = entry.UsdAmount.Value;
        BankStatement? bank = null;
        if (entry.InstrumentNo != null)
        {
            bank = First(unsettledStatements, row => row.Credit > 0 && row.InstrumentNo == entry.InstrumentNo);
            bank ??= First(unsettledStatements, row => row.Credit == amount && row.PostingDate == entry.TransDate);
        }
        else
        {
            bank = First(unsettledStatements, row => row.Credit == amount && row.PostingDate == entry.TransDate);
        }

        if (bank != null)
            return bank;

        for (var day = 1; day < 30; day++)
        {
            var matchDate = entry.TransDate.AddDays(day);
            bank = First(unsettledStatements, row => row.Credit == amount && row.PostingDate == matchDate);
            if (bank != null)
                return bank;
        }

        return null;
    }

    private static decimal? LedgerSideAmount(RoznamchaEntry entry, int chartAccountId, bool creditSide, bool usd)
    {
        var onSide = creditSide
            ? entry.ToAccountId == chartAccountId
            : entry.FromAccountId == chartAccountId;
        if (!onSide)
            return null;

        var raw = usd ? entry.UsdAmount : entry.Amount;
        return raw.HasValue ? Math.Abs(raw.Value) : null;
    }

    private static BankStatement? First(
        IReadOnlyList<BankStatement> rows,
        Func<BankStatement, bool> predicate)
    {
        foreach (var row in rows)
        {
            if (predicate(row))
                return row;
        }

        return null;
    }
}
