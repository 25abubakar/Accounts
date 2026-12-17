using Accounts.Models;

namespace Accounts.Services.Ocr;

/// <summary>
/// Legacy LT OCR posting rules (OCRService + HealthNet production revive).
/// Uses the same numeric EOB status ids as LTAccount OCR posting and Sp_vgetClaimReProcessList (1050).
/// </summary>
internal static class OcrEobPostingRules
{
    /// <summary>Zero provider paid, no coinsurance (re-process grid).</summary>
    public const int ReProcessUnpaid = 1050;

    /// <summary>Insurance paid the provider.</summary>
    public const int Paid = 1059;

    /// <summary>Coinsurance / secondary billing trigger.</summary>
    public const int CoinsuranceSecondary = 1062;

    /// <summary>Claim workflow: submitted, zero remittance.</summary>
    public const int ClaimSubmitted = 1049;

    public static int ResolveStandardLineEobStatus(decimal? providerPaid, decimal? coinsurance)
    {
        var paid = providerPaid ?? 0m;
        var coins = coinsurance ?? 0m;

        if (paid <= 0m)
        {
            if (coins == 0m) return ReProcessUnpaid;
            if (coins > 0m) return CoinsuranceSecondary;
            return ReProcessUnpaid;
        }

        if (coins > 0m) return CoinsuranceSecondary;
        return Paid;
    }

    /// <summary>Health Net production posting: paid amount only (no 1062 coinsurance branch).</summary>
    public static int ResolveHealthNetLineEobStatus(decimal? providerPaid)
    {
        var paid = providerPaid ?? 0m;
        return paid > 0m ? Paid : ReProcessUnpaid;
    }

    public static void ApplyLegacyClaimHeaderStatuses(BillingClaim claim, decimal? headerPaidAmount)
    {
        var paid = headerPaidAmount ?? 0m;
        if (paid > 0m)
        {
            claim.StatusId = Paid;
            claim.EobStatusId = Paid;
            return;
        }

        claim.StatusId = ClaimSubmitted;
        claim.EobStatusId = ReProcessUnpaid;
    }

    public static void ApplyPaymentFlagsAfterOcr(BillingPaymentRow payment, int lineEobStatus)
    {
        payment.IsClosed = false;
        payment.IsReProcess = lineEobStatus == ReProcessUnpaid;
    }

    /// <summary>
    /// Health Net re-upload: canonical row stays open on cleared/CPT-processed grids.
    /// </summary>
    public static void ReviveHealthNetCanonicalPayment(BillingPaymentRow payment)
    {
        payment.IsClosed = false;
        payment.IsReProcess = true;
    }

    public static BillingPaymentRow? SelectCanonicalPayment(
        IEnumerable<BillingPaymentRow> candidates,
        decimal? paid,
        decimal? patientResponsibility)
    {
        return candidates
            .OrderByDescending(x =>
                x.PaidAmount == paid
                && x.PatientResponsibility == patientResponsibility)
            .ThenByDescending(x => x.PaidAmount == paid)
            .ThenBy(x => x.Id)
            .FirstOrDefault();
    }

    /// <summary>EOB line DOS string for matching (procedure line, else statement date).</summary>
    public static string FormatDosForMatch(string? procedureDateOfService, string? statementDate, DateTime? statementDateParsed)
    {
        if (!string.IsNullOrWhiteSpace(procedureDateOfService))
            return procedureDateOfService.Trim();

        if (!string.IsNullOrWhiteSpace(statementDate))
            return statementDate.Trim();

        if (statementDateParsed.HasValue)
            return statementDateParsed.Value.ToString("MM/dd/yyyy");

        return DateTime.UtcNow.ToString("MM/dd/yyyy");
    }

    public static string? NormalizeLoadDate(string? statementDate, DateTime? statementDateParsed)
    {
        if (!string.IsNullOrWhiteSpace(statementDate))
        {
            if (DateTime.TryParse(statementDate, out var dt))
                return dt.ToString("yyyy-MM-dd");
            return statementDate.Trim();
        }

        return statementDateParsed?.ToString("yyyy-MM-dd");
    }

    public static void ApplyBalanceAmount(BillingApptCode apptCode)
    {
        if (apptCode.InsuranceAmount == null || apptCode.Paid == null) return;

        var received = apptCode.PatientResponsibility.HasValue
            ? apptCode.Paid + apptCode.PatientResponsibility
            : apptCode.Paid;

        apptCode.Balance = received - apptCode.InsuranceAmount;
    }
}