using System.Globalization;
using Accounts.DTOs;

namespace Accounts.Services.Ocr;

/// <summary>
/// Same tenant + source + check may be re-uploaded only when statement date or total amount differs (correction).
/// Identical check + date + amount is treated as a duplicate upload.
/// </summary>
public static class OcrEobDuplicatePolicy
{
    private const decimal AmountTolerance = 0.01m;

    private static readonly string[] DateFormats =
    [
        "M/d/yyyy", "MM/dd/yyyy", "M/d/yy", "MM/dd/yy", "yyyy-MM-dd", "yyyy/MM/dd"
    ];

    public static decimal? GetDocumentAmount(ParsedEobHeader parsed) =>
        parsed.DocumentTotals?.ProviderPaid ?? parsed.DocumentTotals?.CheckAmount;

    public static bool IsExactDuplicate(
        string? storedDate,
        decimal? storedAmount,
        string? incomingDate,
        decimal? incomingAmount) =>
        DatesEquivalent(storedDate, incomingDate) && AmountsEquivalent(storedAmount, incomingAmount);

    public static bool AmountsEquivalent(decimal? a, decimal? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        return Math.Abs(a.Value - b.Value) <= AmountTolerance;
    }

    public static bool DatesEquivalent(string? a, string? b)
    {
        var da = TryParseEobDate(a);
        var db = TryParseEobDate(b);
        if (da is null && db is null)
            return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
        if (da is null || db is null) return false;
        return da.Value.Date == db.Value.Date;
    }

    private static DateTime? TryParseEobDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (DateTime.TryParseExact(trimmed, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            return d;
        return null;
    }

    private static string? Normalize(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public const string DuplicateUploadMessage =
        "This EOB is already uploaded for this organization (same check/EFT, statement date, and amount). " +
        "Upload again only when the date or amount is different.";
}