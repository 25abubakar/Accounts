namespace Accounts.Services;

/// <summary>
/// Reminder payable/receivable amounts are stored as negative values.
/// Users enter a positive amount; Roznamcha settlement posts the positive value.
/// </summary>
internal static class ReminderAmount
{
    public static decimal Store(decimal amount) =>
        -Math.Abs(decimal.Round(amount, 2, MidpointRounding.AwayFromZero));

    public static decimal Posting(decimal amount) =>
        Math.Abs(decimal.Round(amount, 2, MidpointRounding.AwayFromZero));
}
