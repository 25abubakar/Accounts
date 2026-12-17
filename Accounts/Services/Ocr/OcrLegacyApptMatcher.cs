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
        IReadOnlySet<int>? excludedApptCodeIds = null)
    {
        if (string.IsNullOrWhiteSpace(patientNo) || string.IsNullOrWhiteSpace(procedureCode))
            return null;

        var dos = ServiceDateParser.Parse(dateOfService);
        if (!dos.HasValue)
            return null;

        var patients = await db.BillingPatients.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientNo == patientNo)
            .ToListAsync(ct);
        if (patients.Count == 0)
            return null;

        var patient = await ResolveUniquePatientForDosAsync(db, tenantId, orgId, patients, dos.Value, ct);
        if (patient == null)
            return null;

        var midParts = NormalizeMid(mid);

        var procedureIds = await OcrPostingProcedureCodes.ResolveProcedureCodeIdsAsync(db, procedureCode, 4, ct);

        if (procedureIds.Count > 0 && !string.IsNullOrWhiteSpace(midParts.DigitsOnly))
        {
            var legacyFirst = await MatchLegacyViewByCodeIdAsync(
                db, tenantId, orgId, patient.PatientId, procedureIds[0], dos, dateOfService, midParts,
                modifiers, excludedApptCodeIds, ct);
            if (legacyFirst != null)
                return legacyFirst;
        }

        var query = db.BillingApptCodes.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientId == patient.PatientId);

        query = query.Where(x =>
            x.ProcedureCode == procedureCode ||
            (x.ProcedureCodeId.HasValue && procedureIds.Contains(x.ProcedureCodeId.Value)));

        var candidates = await query.ToListAsync(ct);
        candidates = candidates
            .Where(x => excludedApptCodeIds == null || !excludedApptCodeIds.Contains(x.ApptCodeId))
            .ToList();
        if (candidates.Count == 0)
            return await FindViaLegacyViewAsync(db, tenantId, orgId, patientNo, procedureCode, dos, dateOfService,
                midParts, modifiers, excludedApptCodeIds, ct);

        var patientAppointments = await db.BillingAppointments.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PatientId == patient.PatientId && (x.OrgId == orgId || x.OrgId == null))
            .ToListAsync(ct);
        var appointmentsById = patientAppointments.ToDictionary(x => x.AppointmentId);
        var appointmentsByLegacyId = patientAppointments
            .Where(x => x.LegacyAppointmentId.HasValue)
            .GroupBy(x => x.LegacyAppointmentId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var onDos = candidates.Where(c => DosMatches(c, dos, dateOfService, appointmentsById, appointmentsByLegacyId)).ToList();

        if (onDos.Count == 0)
        {
            var viaView = await FindViaLegacyViewAsync(db, tenantId, orgId, patientNo, procedureCode, dos, dateOfService,
                midParts, modifiers, excludedApptCodeIds, ct);
            if (viaView != null)
                return viaView;
            return null;
        }

        var policyMatched = onDos
            .Where(c => PolicyMatches(c.PolicyNumber ?? c.PolicyNo, midParts))
            .ToList();

        var pool = FilterByModifiers(policyMatched.Count > 0 ? policyMatched : onDos, modifiers);
        if (pool.Count != 1)
            return null;

        return await db.BillingApptCodes.FirstOrDefaultAsync(x =>
            x.TenantId == tenantId && x.OrgId == orgId && x.ApptCodeId == pool[0].ApptCodeId, ct);
    }

    private static async Task<BillingPatient?> ResolveUniquePatientForDosAsync(
        ApplicationDbContext db,
        int tenantId,
        int orgId,
        IReadOnlyList<BillingPatient> patients,
        DateTime dos,
        CancellationToken ct)
    {
        if (patients.Count == 1)
            return patients[0];

        var patientIds = patients.Select(x => x.PatientId).ToList();
        var matchingPatientIds = await db.BillingAppointments.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientId.HasValue
                && patientIds.Contains(x.PatientId.Value) && x.DOS.HasValue && x.DOS.Value.Date == dos.Date)
            .Select(x => x.PatientId!.Value)
            .Distinct()
            .ToListAsync(ct);

        return matchingPatientIds.Count == 1
            ? patients.Single(x => x.PatientId == matchingPatientIds[0])
            : null;
    }

    private static List<BillingApptCode> FilterByModifiers(IEnumerable<BillingApptCode> source, string? modifiers)
    {
        var rows = source.ToList();
        var expected = NormalizeModifiers(modifiers);
        if (expected.Count == 0)
            return rows;

        return rows.Where(x => NormalizeModifiers(x.Modifiers).SetEquals(expected)).ToList();
    }

    private static HashSet<string> NormalizeModifiers(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : value.Split([',', ' ', '-', ';', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool DosMatches(
        BillingApptCode c,
        DateTime? dos,
        string? dateOfService,
        Dictionary<int, BillingAppointment> appointmentsById,
        Dictionary<int, BillingAppointment> appointmentsByLegacyId)
    {
        if (dos.HasValue && !string.IsNullOrWhiteSpace(c.DateOfService))
        {
            var codeDos = ServiceDateParser.Parse(c.DateOfService);
            if (codeDos.HasValue && codeDos.Value.Date == dos.Value.Date)
                return true;
        }

        if (!c.AppointmentId.HasValue)
            return false;

        if (!appointmentsById.TryGetValue(c.AppointmentId.Value, out var ap) &&
            !appointmentsByLegacyId.TryGetValue(c.AppointmentId.Value, out ap))
            return false;

        if (dos.HasValue && ap.DOS.HasValue)
            return ap.DOS.Value.Date == dos.Value.Date;
        if (dos.HasValue && !string.IsNullOrWhiteSpace(ap.AppointmentDate))
        {
            var apptDos = ServiceDateParser.Parse(ap.AppointmentDate);
            return apptDos.HasValue && apptDos.Value.Date == dos.Value.Date;
        }

        if (!string.IsNullOrWhiteSpace(dateOfService) && !string.IsNullOrWhiteSpace(ap.AppointmentDate))
            return string.Equals(ap.AppointmentDate.Trim(), dateOfService.Trim(), StringComparison.OrdinalIgnoreCase);

        return false;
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
        string? modifiers,
        IReadOnlySet<int>? excludedApptCodeIds,
        CancellationToken ct)
    {
        var rows = await LoadMatchRowsForPatientAsync(db, tenantId, orgId, patientId, ct);
        rows = rows.Where(r => r.ProcedureCodeId == procedureCodeId).ToList();
        return await PickBestLineAsync(db, tenantId, rows, dos, dateOfService, midParts,
            modifiers, excludedApptCodeIds, ct);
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

    /// <summary>Second pass: same row set as legacy vgetApptCodes, scoped via tblApptCodes/tblAppointment.</summary>
    private static async Task<BillingApptCode?> FindViaLegacyViewAsync(
        ApplicationDbContext db,
        int tenantId,
        int orgId,
        string patientNo,
        string procedureCode,
        DateTime? dos,
        string? dateOfService,
        MidParts midParts,
        string? modifiers,
        IReadOnlySet<int>? excludedApptCodeIds,
        CancellationToken ct)
    {
        var rows = await LoadMatchRowsForPatientNoAsync(db, tenantId, orgId, patientNo, ct);
        if (rows.Count == 0)
            return null;

        var codeMatched = rows.Where(r =>
            (excludedApptCodeIds == null || !excludedApptCodeIds.Contains(r.ApptCodeId)) &&
            !string.IsNullOrWhiteSpace(r.ProcedureCode) &&
            (procedureCode.StartsWith(r.ProcedureCode, StringComparison.OrdinalIgnoreCase) ||
             r.ProcedureCode.StartsWith(procedureCode, StringComparison.OrdinalIgnoreCase))).ToList();
        if (codeMatched.Count == 0)
            return null;

        var onDos = codeMatched.Where(r => RowDosMatches(r, dos, dateOfService)).ToList();
        if (onDos.Count == 0)
            return null;

        return await PickBestLineAsync(db, tenantId, onDos, dos, dateOfService, midParts,
            modifiers, excludedApptCodeIds, ct);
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
                IsUpload = ac.IsUpload
            }).ToListAsync(ct);
    }

    private static async Task<List<OcrApptLineMatchRow>> LoadMatchRowsForPatientNoAsync(
        ApplicationDbContext db,
        int tenantId,
        int orgId,
        string patientNo,
        CancellationToken ct)
    {
        return await (
            from pt in db.BillingPatients.AsNoTracking()
            join ap in db.BillingAppointments.AsNoTracking() on pt.PatientId equals ap.PatientId
            join ac in db.BillingApptCodes.AsNoTracking() on ap.AppointmentId equals ac.AppointmentId
            where pt.TenantId == tenantId
                  && pt.OrgId == orgId
                  && pt.PatientNo == patientNo
                  && ac.TenantId == tenantId
                  && (ac.OrgId == orgId || ac.OrgId == null)
            select new OcrApptLineMatchRow
            {
                ApptCodeId = ac.ApptCodeId,
                AppointmentId = ac.AppointmentId,
                ProcedureCodeId = ac.ProcedureCodeId,
                ProcedureCode = ac.ProcedureCode,
                PolicyNo = ac.PolicyNumber ?? ac.PolicyNo,
                Dos = ap.DOS,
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
        string? modifiers,
        IReadOnlySet<int>? excludedApptCodeIds,
        CancellationToken ct,
        bool requireDosMatch = true)
    {
        if (rows.Count == 0)
            return null;

        var onDos = rows.Where(r => RowDosMatches(r, dos, dateOfService)).ToList();
        if (requireDosMatch && onDos.Count == 0)
            return null;

        var pool = onDos.Count > 0 ? onDos : rows.ToList();
        pool = pool.Where(x => excludedApptCodeIds == null || !excludedApptCodeIds.Contains(x.ApptCodeId)).ToList();
        var policyMatched = pool.Where(r => PolicyMatches(r.PolicyNo, midParts)).ToList();
        var pickFrom = policyMatched.Count > 0 ? policyMatched : pool;
        var expectedModifiers = NormalizeModifiers(modifiers);
        if (expectedModifiers.Count > 0)
        {
            var ids = pickFrom.Select(x => x.ApptCodeId).ToList();
            var modifierRows = await db.BillingApptCodes.AsNoTracking()
                .Where(x => x.TenantId == tenantId && ids.Contains(x.ApptCodeId))
                .Select(x => new { x.ApptCodeId, x.Modifiers })
                .ToListAsync(ct);
            var matchingIds = modifierRows
                .Where(x => NormalizeModifiers(x.Modifiers).SetEquals(expectedModifiers))
                .Select(x => x.ApptCodeId)
                .ToHashSet();
            pickFrom = pickFrom.Where(x => matchingIds.Contains(x.ApptCodeId)).ToList();
        }

        if (pickFrom.Count != 1)
            return null;

        return await db.BillingApptCodes.FirstOrDefaultAsync(
            x => x.TenantId == tenantId && x.ApptCodeId == pickFrom[0].ApptCodeId, ct);
    }
}
