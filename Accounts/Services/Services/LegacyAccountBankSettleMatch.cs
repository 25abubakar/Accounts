using Accounts.Models;

namespace Accounts.Services.Services;

/// <summary>
/// Payment/Receipt bank settle rules from old LTAccount
/// RoznamchaService.SettledAccountEntryAsync. First matching statement row wins.
/// </summary>
internal static class LegacyAccountBankSettleMatch
{
    // Old account.Id == 2 is DIB-LT USD. Chart ids were preserved in the migration.
    internal const int LegacyUsdStatementAccountId = 2;

    // Runtime result of the old To_AcctId condition:
    // To == 24 || To == 56 && To == 57 || To == 60 && To == 61 || To == 62
    // which settles only To_AcctId 24 or 62.
    internal static bool IsLegacyTaxAmountOnlyAccount(int? toAccountId) =>
        toAccountId == 24 || toAccountId == 62;

    internal static BankStatement? Pick(
        RoznamchaEntry entry,
        int chartAccountId,
        IReadOnlyList<BankStatement> unsettledInDateRange)
    {
        var credit = LedgerSideAmount(entry, chartAccountId, creditSide: true, usd: false);
        var debit = LedgerSideAmount(entry, chartAccountId, creditSide: false, usd: false);
        var usdCredit = LedgerSideAmount(entry, chartAccountId, creditSide: true, usd: true);
        var usdDebit = LedgerSideAmount(entry, chartAccountId, creditSide: false, usd: true);

        if (chartAccountId == LegacyUsdStatementAccountId)
        {
            if (usdCredit != null)
                return First(unsettledInDateRange, row => row.PostingDate == entry.TransDate && row.Credit == usdCredit);
            if (usdDebit != null)
                return First(unsettledInDateRange, row => row.PostingDate == entry.TransDate && row.Debit == usdDebit);
            return null;
        }

        if (entry.TransModeId == 7)
        {
            if (credit != null)
                return FirstWithoutInstrument(unsettledInDateRange, row => row.Credit == credit);
            if (debit != null)
                return FirstWithoutInstrument(unsettledInDateRange, row => row.Debit == debit);
            return null;
        }

        if (IsLegacyTaxAmountOnlyAccount(entry.ToAccountId))
        {
            if (credit != null)
                return FirstWithoutInstrument(unsettledInDateRange, row => row.Credit == credit);
            if (debit != null)
                return FirstWithoutInstrument(unsettledInDateRange, row => row.Debit == debit);
            return null;
        }

        if (entry.CurrencyId == 2)
        {
            if (usdCredit != null)
                return FirstWithoutInstrument(
                    unsettledInDateRange,
                    row => row.PostingDate == entry.TransDate && row.Credit == usdCredit);
            if (usdDebit != null)
                return First(unsettledInDateRange, row => row.PostingDate == entry.TransDate && row.Debit == usdDebit);
            return null;
        }

        if (credit != null)
            return First(unsettledInDateRange, row => row.PostingDate == entry.TransDate && row.Credit == credit);
        if (debit != null)
            return First(unsettledInDateRange, row => row.PostingDate == entry.TransDate && row.Debit == debit);
        return null;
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
            bank = First(unsettledStatements, row => row.InstrumentNo == entry.InstrumentNo);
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

    private static BankStatement? FirstWithoutInstrument(
        IReadOnlyList<BankStatement> rows,
        Func<BankStatement, bool> predicate)
    {
        var match = First(rows, predicate);
        return match != null && match.InstrumentNo == null ? match : null;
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
