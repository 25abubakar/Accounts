namespace Accounts.Services.Ocr;

/// <summary>User-safe OCR billing post errors (no raw SQL in UI).</summary>
internal static class OcrPostingUserMessages
{
    public static string ForPatientPostFailure(Exception ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        if (message.Contains("Invalid column name", StringComparison.OrdinalIgnoreCase))
        {
            return "Billing post failed because the Account database view is out of date. "
                   + "Apply Accounts/Sql/Apply/Fix_vgetApptCodes_Unit_SAASC.sql on R-2, then restart the API.";
        }

        if (ex is Microsoft.EntityFrameworkCore.DbUpdateException)
            return "Billing post could not save payment lines. Verify the patient, DOS, and CPT exist on a claim, then retry.";

        return message.Length > 280 ? message[..280] + "…" : message;
    }
}