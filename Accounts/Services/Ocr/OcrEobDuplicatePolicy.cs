using Accounts.DTOs;

namespace Accounts.Services.Ocr;

/// <summary>
/// Legacy LT OCR treated an existing Check_EFT as the same document.
/// Re-upload updates that saved EOB and posts again; it does not create a second header.
/// </summary>
public static class OcrEobDuplicatePolicy
{
    public static decimal? GetDocumentAmount(ParsedEobHeader parsed) =>
        parsed.DocumentTotals?.ProviderPaid ?? parsed.DocumentTotals?.CheckAmount;
}
