using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Ocr.Parsers;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Ocr;

/// <summary>Legacy OCRService fallback when vgetApptCodes match is missing: EOB-created appointment/claim/CPT line.</summary>
internal static class OcrEobUnmatchedLineFactory
{
    public static async Task<BillingApptCode?> TryCreateFromEobAsync(
        ApplicationDbContext db,
        BillingPatient patient,
        ParsedPatient ocrPatient,
        ParsedProcedure proc,
        ParsedEobHeader header,
        int? carrierId,
        int tenantId,
        int orgId,
        string? userId,
        IReadOnlySet<int> excludedApptCodeIds,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(proc.ProcedureCode))
            return null;

        var dos = ServiceDateParser.Parse(proc.DateOfService ?? header.StatementDate);
        if (!dos.HasValue)
            return null;

        var procCodeId = await OcrPostingProcedureCodes.ResolveFirstProcedureCodeIdAsync(db, proc.ProcedureCode, ct);
        if (!procCodeId.HasValue)
            return null;

        var appointment = await FindUniqueAppointmentAsync(
            db, patient, dos.Value, tenantId, orgId, ct);
        if (appointment == null)
            return null;

        var existingCodes = await db.BillingApptCodes
            .Where(x =>
                x.TenantId == tenantId
                && x.OrgId == orgId
                && x.AppointmentId == appointment.AppointmentId
                && (x.ProcedureCodeId == procCodeId.Value
                    || x.ProcedureCode == proc.ProcedureCode))
            .ToListAsync(ct);
        existingCodes = existingCodes
            .Where(x => !excludedApptCodeIds.Contains(x.ApptCodeId))
            .Where(x => PolicyCompatible(x.PolicyNumber ?? x.PolicyNo, ocrPatient.MID))
            .ToList();
        if (existingCodes.Count == 1)
            return existingCodes[0];
        if (existingCodes.Count > 1)
            return null;

        var claims = await db.BillingClaims
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.AppointmentId == appointment.AppointmentId)
            .ToListAsync(ct);
        var compatibleClaims = claims
            .Where(x => PolicyCompatible(x.PolicyNumber, ocrPatient.MID))
            .ToList();
        if (compatibleClaims.Count > 1)
            return null;
        var claim = compatibleClaims.SingleOrDefault();
        if (claim == null && claims.Count > 0)
            return null;
        if (claim == null)
        {
            claim = new BillingClaim
            {
                TenantId = tenantId,
                OrgId = orgId,
                AppointmentId = appointment.AppointmentId,
                PatientId = patient.PatientId,
                CarrierId = carrierId,
                PolicyNumber = ocrPatient.MID,
                SubmittedDate = DateTime.UtcNow,
                TotalBilled = ocrPatient.Billed ?? proc.Billed,
                TotalAllowed = ocrPatient.Allowed ?? proc.Allowed,
                TotalPaid = ocrPatient.ProviderPaid ?? proc.ProviderPaid,
                PatientResponsibility = ocrPatient.PatientResponsibility,
                Attachment = header.Attachment,
                EobCheckNo = header.CheckEFT,
                IsCreatedFromEob = true,
                CreatedDate = DateTime.UtcNow,
                CreatedByUserId = userId
            };
            OcrEobPostingRules.ApplyLegacyClaimHeaderStatuses(claim, proc.ProviderPaid);
            db.BillingClaims.Add(claim);
            await db.SaveChangesAsync(ct);
        }

        var resolvedCarrier = await OcrLineCarrierResolver.ResolveForLineAsync(
            db, tenantId, appointment.AppointmentId, claim.ClaimId, carrierId, ct);

        var line = new BillingApptCode
        {
            TenantId = tenantId,
            OrgId = orgId,
            AppointmentId = appointment.AppointmentId,
            ClaimId = claim.ClaimId,
            PatientId = patient.PatientId,
            ProcedureCodeId = procCodeId,
            ProcedureCode = proc.ProcedureCode,
            DateOfService = dos.Value.ToString("MM/dd/yyyy"),
            PolicyNo = ocrPatient.MID,
            PolicyNumber = ocrPatient.MID,
            CarrierId = resolvedCarrier,
            ClaimAmount = proc.Billed,
            InsuranceAmount = proc.Allowed,
            InsuranceRate = proc.Allowed,
            IsCreatedFromEobs = true,
            CreatedDate = DateTime.UtcNow,
            CreatedByUserId = userId
        };
        db.BillingApptCodes.Add(line);
        await db.SaveChangesAsync(ct);
        return line;
    }

    private static async Task<BillingAppointment?> FindUniqueAppointmentAsync(
        ApplicationDbContext db,
        BillingPatient patient,
        DateTime dos,
        int tenantId,
        int orgId,
        CancellationToken ct)
    {
        var existing = await db.BillingAppointments
            .Where(x =>
                x.TenantId == tenantId &&
                x.OrgId == orgId &&
                x.PatientId == patient.PatientId &&
                x.DOS != null &&
                x.DOS.Value.Date == dos.Date)
            .ToListAsync(ct);
        return existing.Count == 1 ? existing[0] : null;
    }

    private static bool PolicyCompatible(string? storedPolicy, string? eobPolicy)
    {
        if (string.IsNullOrWhiteSpace(eobPolicy))
            return true;
        return OcrLegacyApptMatcher.PolicyMatches(storedPolicy, OcrLegacyApptMatcher.NormalizeMid(eobPolicy));
    }

}
