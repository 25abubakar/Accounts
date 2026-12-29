using System.Text.RegularExpressions;
using Accounts.Data;
using Accounts.Models;
using Accounts.Services.Ocr.Parsers;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Ocr;

/// <summary>Legacy LT OCR appointment-line matching (vgetApptCodes + policy/MID rules).</summary>
internal static class OcrLegacyApptMatcher
{
    internal sealed class MidParts
    {
        public string CleanAlphaNum { get; init; } = "";
        public string DigitsOnly { get; init; } = "";
        public string First9 { get; init; } = "";
        public string Last9 { get; init; } = "";
    }

    public static MidParts NormalizeMid(string? mid)
    {
        if (string.IsNullOrWhiteSpace(mid))
            return new MidParts();

        var clean = Regex.Replace(mid, @"[^A-Za-z0-9]", "");
        if (Regex.IsMatch(clean, @"^[A-Za-z]{3}"))
            clean = clean[3..];

        var digits = Regex.Replace(clean, @"\D", "");
        var first9 = digits.Length >= 9 ? digits[..9] : digits;
        var last9 = digits.Length >= 9 ? digits[^9..] : digits;

        return new MidParts
        {
            CleanAlphaNum = clean,
            DigitsOnly = digits,
            First9 = first9,
            Last9 = last9
        };
    }

    public static bool PolicyMatches(string? policyNumber, MidParts mid)
    {
        if (string.IsNullOrWhiteSpace(policyNumber)) return string.IsNullOrWhiteSpace(mid.DigitsOnly);
        if (string.IsNullOrWhiteSpace(mid.DigitsOnly) && string.IsNullOrWhiteSpace(mid.CleanAlphaNum))
            return true;

        var policy = Regex.Replace(policyNumber, @"[^A-Za-z0-9]", "");
        if (string.IsNullOrEmpty(policy)) return false;

        if (!string.IsNullOrEmpty(mid.CleanAlphaNum) &&
            (policy.Contains(mid.CleanAlphaNum, StringComparison.OrdinalIgnoreCase) ||
             mid.CleanAlphaNum.Contains(policy, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (!string.IsNullOrEmpty(mid.DigitsOnly) &&
            (policy.Contains(mid.DigitsOnly, StringComparison.Ordinal) ||
             mid.DigitsOnly.Contains(policy, StringComparison.Ordinal)))
            return true;

        if (!string.IsNullOrEmpty(mid.First9) && policy.Contains(mid.First9, StringComparison.Ordinal))
            return true;
        if (!string.IsNullOrEmpty(mid.Last9) && policy.Contains(mid.Last9, StringComparison.Ordinal))
            return true;

        return false;
    }

    public static async Task<BillingApptCode?> FindAppointmentCodeAsync(
        ApplicationDbContext db,
        int tenantId,
        int orgId,
        string? patientNo,
        string? procedureCode,
        string? dateOfService,
        string? mid,
        CancellationToken ct,
        string? modifiers = null,
        IReadOnlySet<int>? excludedApptCodeIds = null,
        decimal? billedAmount = null,
        string? statementDate = null)
    {
        _ = modifiers;
        _ = excludedApptCodeIds;
        _ = billedAmount;

        if (string.IsNullOrWhiteSpace(patientNo) || string.IsNullOrWhiteSpace(procedureCode))
            return null;

        var dos = ServiceDateParser.Parse(dateOfService);
        if (!dos.HasValue)
            return null;

        var hasMid = !string.IsNullOrWhiteSpace(mid);
        var midParts = NormalizeMid(mid);
        if (hasMid && string.IsNullOrWhiteSpace(midParts.DigitsOnly))
            return null;

        var patient = await db.BillingPatients.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientNo == patientNo)
            .OrderBy(x => x.PatientId)
            .FirstOrDefaultAsync(ct);
        if (patient == null)
            return null;

        var procedureCodeId = await OcrPostingProcedureCodes.ResolveFirstProcedureCodeIdAsync(db, procedureCode, ct);
        if (!procedureCodeId.HasValue)
            return null;

        return await MatchLegacyViewByCodeIdAsync(
            db, tenantId, orgId, patient.PatientId, procedureCodeId.Value, dos, dateOfService, midParts,
            requirePolicyMatch: hasMid, statementDate, ct);
    }

    /// <summary>Legacy Availity posting used TOP 1 on PatientId + DOS + CodeId + policy.</summary>
    internal static BillingApptCode? SelectBestLine(
        IReadOnlyList<BillingApptCode> rows,
        MidParts midParts,
        string? modifiers,
        decimal? billedAmount)
    {
        _ = modifiers;
        _ = billedAmount;
        if (rows.Count == 0)
            return null;

        var hasMid = !string.IsNullOrWhiteSpace(midParts.DigitsOnly) || !string.IsNullOrWhiteSpace(midParts.CleanAlphaNum);
        var pool = hasMid
            ? rows.Where(c => PolicyMatches(c.PolicyNumber ?? c.PolicyNo, midParts))
            : rows;
        return pool
            .OrderBy(x => x.ApptCodeId)
            .FirstOrDefault();
    }

    /// <summary>Legacy Availity SQL: PatientId + CodeId + DOS + flexible policy match (base tables, not vgetApptCodes).</summary>
    private static async Task<BillingApptCode?> MatchLegacyViewByCodeIdAsync(
        ApplicationDbContext db,
        int tenantId,
        int orgId,
        int patientId,
        int procedureCodeId,
        DateTime? dos,
        string? dateOfService,
        MidParts midParts,
        bool requirePolicyMatch,
        string? statementDate,
        CancellationToken ct)
    {
        var rows = await LoadMatchRowsForPatientAsync(db, tenantId, orgId, patientId, ct);
        rows = rows.Where(r => r.ProcedureCodeId == procedureCodeId).ToList();
        return await PickBestLineAsync(
            db, tenantId, rows, dos, dateOfService, midParts, requirePolicyMatch, statementDate, ct);
    }

    private static bool RowDosMatches(OcrApptLineMatchRow row, DateTime? dos, string? dateOfService)
    {
        if (!row.Dos.HasValue)
            return false;

        if (dos.HasValue)
            return row.Dos.Value.Date == dos.Value.Date;

        if (string.IsNullOrWhiteSpace(dateOfService))
            return false;

        var parsed = ServiceDateParser.Parse(dateOfService);
        return parsed.HasValue && row.Dos.Value.Date == parsed.Value.Date;
    }

    private static async Task<List<OcrApptLineMatchRow>> LoadMatchRowsForPatientAsync(
        ApplicationDbContext db,
        int tenantId,
        int orgId,
        int patientId,
        CancellationToken ct)
    {
        return await (
            from ac in db.BillingApptCodes.AsNoTracking()
            join ap in db.BillingAppointments.AsNoTracking() on ac.AppointmentId equals ap.AppointmentId
            where ac.TenantId == tenantId
                  && (ac.OrgId == orgId || ac.OrgId == null)
                  && ap.PatientId == patientId
            select new OcrApptLineMatchRow
            {
                ApptCodeId = ac.ApptCodeId,
                AppointmentId = ac.AppointmentId,
                ProcedureCodeId = ac.ProcedureCodeId,
                ProcedureCode = ac.ProcedureCode,
                PolicyNo = ac.PolicyNumber ?? ac.PolicyNo,
                Dos = ap.DOS,
                CreatedDate = ap.CreatedDate ?? ac.CreatedDate,
                IsUpload = ac.IsUpload
            }).ToListAsync(ct);
    }

    private static async Task<BillingApptCode?> PickBestLineAsync(
        ApplicationDbContext db,
        int tenantId,
        IReadOnlyList<OcrApptLineMatchRow> rows,
        DateTime? dos,
        string? dateOfService,
        MidParts midParts,
        bool requirePolicyMatch,
        string? statementDate,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return null;

        var onDos = rows.Where(r => RowDosMatches(r, dos, dateOfService)).ToList();
        if (onDos.Count == 0)
            return null;

        IReadOnlyList<OcrApptLineMatchRow> pool = onDos;
        if (requirePolicyMatch)
        {
            pool = onDos.Where(r => PolicyMatches(r.PolicyNo, midParts)).ToList();
            if (pool.Count == 0)
                return null;
        }

        var pickId = PickLegacyTop1(pool, statementDate, requirePolicyMatch).ApptCodeId;
        return await db.BillingApptCodes.FirstOrDefaultAsync(
            x => x.TenantId == tenantId && x.ApptCodeId == pickId, ct);
    }

    /// <summary>
    /// Empty MID: old OCR preferred CreatedDate before the statement date, then later rows.
    /// MID present: TOP 1 policy match.
    /// </summary>
    internal static OcrApptLineMatchRow PickLegacyTop1(
        IReadOnlyList<OcrApptLineMatchRow> rows,
        string? statementDate,
        bool requirePolicyMatch)
    {
        if (requirePolicyMatch)
            return rows.OrderBy(x => x.ApptCodeId).First();

        var statement = ServiceDateParser.Parse(statementDate);
        if (statement.HasValue)
        {
            var before = rows
                .Where(x => x.CreatedDate.HasValue && x.CreatedDate.Value.Date < statement.Value.Date)
                .OrderByDescending(x => x.CreatedDate)
                .ThenBy(x => x.ApptCodeId)
                .FirstOrDefault();
            if (before != null)
                return before;

            var onOrAfter = rows
                .Where(x => !x.CreatedDate.HasValue || x.CreatedDate.Value.Date >= statement.Value.Date)
                .OrderByDescending(x => x.CreatedDate)
                .ThenBy(x => x.ApptCodeId)
                .FirstOrDefault();
            if (onOrAfter != null)
                return onOrAfter;
        }

        return rows
            .OrderByDescending(x => x.CreatedDate ?? DateTime.MinValue)
            .ThenBy(x => x.ApptCodeId)
            .First();
    }
}
