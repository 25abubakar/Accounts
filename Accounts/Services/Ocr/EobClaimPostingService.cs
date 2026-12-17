using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Ocr.Interfaces;
using Accounts.Services.Ocr.Parsers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Accounts.Services.Ocr;

public sealed class EobClaimPostingService : IEobClaimPostingService
{
    private readonly ApplicationDbContext _db;
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ILogger<EobClaimPostingService> _logger;

    public EobClaimPostingService(
        ApplicationDbContext db,
        HttpClient http,
        IConfiguration config,
        ILogger<EobClaimPostingService> logger)
    {
        _db = db;
        _http = http;
        _config = config;
        _logger = logger;
    }

    public async Task<PostingResult> PostAsync(
        ParsedEobHeader parsed,
        int savedUploadId,
        string payer,
        int orgId,
        string? userId,
        CancellationToken ct = default)
    {
        var result = new PostingResult();
        if (parsed.Patients.Count == 0) return result;
        var (tenantId, organizationId) = await OcrBillingScope.ResolveAsync(_db, orgId, ct);

        var carrierId = await ResolveCarrierIdAsync(parsed.InsuranceName, tenantId, organizationId, ct);

        foreach (var p in parsed.Patients)
        {
            if (string.IsNullOrWhiteSpace(p.PatientName) && string.IsNullOrWhiteSpace(p.PatientNo))
            {
                result.SkippedCount++;
                continue;
            }

            try
            {
                if (string.IsNullOrWhiteSpace(p.PatientNo))
                {
                    result.Warnings.Add($"Skipped patient '{p.PatientName}' — no account number on the EOB.");
                    result.SkippedCount += Math.Max(1, p.Procedures.Count);
                    continue;
                }

                var patient = await ResolveUniquePatientAsync(p, tenantId, organizationId, ct);
                if (patient == null)
                {
                    result.Warnings.Add($"Patient account {p.PatientNo} was not found uniquely for its service date; line(s) were not posted.");
                    result.SkippedCount += Math.Max(1, p.Procedures.Count);
                    continue;
                }

                var consumedApptCodeIds = new HashSet<int>();
                foreach (var proc in p.Procedures)
                {
                    var linePr = ResolveLinePatientResponsibility(proc, p, payer);
                    var postedCodeId = await PostProcedureLineAsync(parsed, p, proc, patient, carrierId, savedUploadId, linePr,
                        payer, tenantId, organizationId, userId, result, consumedApptCodeIds, ct);
                    if (postedCodeId.HasValue)
                        consumedApptCodeIds.Add(postedCodeId.Value);
                }

                if (ShouldRunPatientEobTrigger(payer))
                    await SendToBillingForPatientAsync(patient.PatientNo, p, parsed, tenantId, organizationId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to post an OCR claim for tenant {OrgId}", orgId);
                result.Warnings.Add($"Failed posting patient {p.PatientName}: {OcrPostingUserMessages.ForPatientPostFailure(ex)}");
                result.SkippedCount += Math.Max(1, p.Procedures.Count);
            }
        }

        return result;
    }

    private async Task<BillingPatient?> ResolveUniquePatientAsync(
        ParsedPatient parsed,
        int tenantId,
        int orgId,
        CancellationToken ct)
    {
        var candidates = await _db.BillingPatients.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientNo == parsed.PatientNo)
            .ToListAsync(ct);
        if (candidates.Count == 1)
            return candidates[0];
        if (candidates.Count == 0)
            return null;

        var serviceDates = parsed.Procedures
            .Select(x => x.DateOfServiceParsed ?? ServiceDateParser.Parse(x.DateOfService))
            .Where(x => x.HasValue)
            .Select(x => x!.Value.Date)
            .ToHashSet();
        if (serviceDates.Count == 0)
            return null;

        var candidateIds = candidates.Select(x => x.PatientId).ToList();
        var appointmentDates = await _db.BillingAppointments.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientId.HasValue
                && candidateIds.Contains(x.PatientId.Value) && x.DOS.HasValue)
            .Select(x => new { PatientId = x.PatientId!.Value, Dos = x.DOS!.Value })
            .ToListAsync(ct);

        var matchingIds = appointmentDates
            .Where(x => serviceDates.Contains(x.Dos.Date))
            .Select(x => x.PatientId)
            .Distinct()
            .ToList();

        return matchingIds.Count == 1
            ? candidates.Single(x => x.PatientId == matchingIds[0])
            : null;
    }

  /// <summary>Per-line PR (legacy GRP PR* on each procedure), not one header value on every CPT.</summary>
    private static decimal? ResolveLinePatientResponsibility(ParsedProcedure proc, ParsedPatient p, string payer)
    {
        var fromGrp = proc.GrpRows.LastOrDefault(g =>
            g.GRPCode != null && g.GRPCode.Contains("PR", StringComparison.OrdinalIgnoreCase))?.RcAmt;

        switch (payer.ToUpperInvariant())
        {
            case "AVAILITY":
                return fromGrp ?? proc.PatientResponsibility ?? p.PatientResponsibility;

            case "CCA":
            case "LASALLE":
                return proc.Copay ?? fromGrp ?? proc.PatientResponsibility ?? p.PatientResponsibility;

            case "ZELIS":
                return proc.PatientResponsibility ?? fromGrp ?? p.PatientResponsibility;

            default:
                return fromGrp ?? proc.PatientResponsibility ?? p.PatientResponsibility;
        }
    }

    private static string CleanMid(string? mid, string payer)
    {
        if (string.IsNullOrWhiteSpace(mid)) return "";
        var cleaned = mid.Replace("-", "").Replace(" ", "").Trim();
        return cleaned;
    }

    private async Task<int?> ResolveCarrierIdAsync(string? insuranceName, int tenantId, int orgId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(insuranceName)) return null;

        var name = insuranceName.Trim();
        if (OcrLineCarrierResolver.IsInvalidCarrierName(name))
            return null;

        var carrier = await _db.BillingCarriers.FirstOrDefaultAsync(x =>
            x.TenantId == tenantId && x.OrgId == orgId && x.CarrierName == name, ct);

        if (carrier != null) return carrier.CarrierId;

        // Base insurance
        var baseIns = await _db.BillingBaseInsurances.FirstOrDefaultAsync(x => x.InsuranceName == name, ct);
        if (baseIns == null)
        {
            baseIns = new BillingBaseInsurance { InsuranceName = name };
            _db.BillingBaseInsurances.Add(baseIns);
            await _db.SaveChangesAsync(ct);
        }

        // Insurance New
        var insNew = await _db.BillingInsuranceNews.FirstOrDefaultAsync(x => x.BaseInsuranceId == baseIns.Id, ct);
        if (insNew == null)
        {
            insNew = new BillingInsuranceNew
            {
                BaseInsuranceId = baseIns.Id,
                Name = name
            };
            _db.BillingInsuranceNews.Add(insNew);
            await _db.SaveChangesAsync(ct);
        }

        carrier = new BillingCarrier
        {
            TenantId = tenantId,
            CarrierName = name,
            OrgId = orgId,
            InsuranceGroupId = 1,
            BaseInsuranceId = baseIns.Id,
            InsuranceNewId = insNew.Id,
            CreatedDate = DateTime.UtcNow
        };
        _db.BillingCarriers.Add(carrier);
        await _db.SaveChangesAsync(ct);

        return carrier.CarrierId;
    }

    private async Task<int?> PostProcedureLineAsync(
        ParsedEobHeader header,
        ParsedPatient p,
        ParsedProcedure proc,
        BillingPatient patient,
        int? carrierId,
        int savedUploadId,
        decimal? patientResp,
        string payer,
        int tenantId,
        int orgId,
        string? userId,
        PostingResult result,
        IReadOnlySet<int> consumedApptCodeIds,
        CancellationToken ct)
    {
        var dosStr = OcrEobPostingRules.FormatDosForMatch(
            proc.DateOfService, header.StatementDate, header.StatementDateParsed);
        var apptCode = await OcrLegacyApptMatcher.FindAppointmentCodeAsync(
            _db, tenantId, orgId, patient.PatientNo, proc.ProcedureCode, dosStr, p.MID, ct,
            proc.Modifiers, consumedApptCodeIds);

        if (apptCode == null)
        {
            apptCode = await OcrEobUnmatchedLineFactory.TryCreateFromEobAsync(
                _db, patient, p, proc, header, carrierId, tenantId, orgId, userId,
                consumedApptCodeIds, ct);
            if (apptCode == null)
            {
                result.Warnings.Add(
                    $"No billed line match for account {patient.PatientNo}, DOS {dosStr}, CPT {proc.ProcedureCode} (policy {p.MID ?? "n/a"}).");
                result.SkippedCount++;
                return null;
            }
        }

        var headerPaid = p.ProviderPaid ?? proc.ProviderPaid;
        var lineEobStatus = OcrEobPostingRules.ResolveStandardLineEobStatus(proc.ProviderPaid, proc.CoInsurance);
        var loadDate = OcrEobPostingRules.NormalizeLoadDate(header.StatementDate, header.StatementDateParsed);
        var fillSource = header.Source ?? payer switch
        {
            "AVAILITY" => "AVAILITY Docs",
            "CCA" => "CCADocs",
            "LASALLE" => "Lassale Docs",
            "ZELIS" => "Zelis Docs",
            _ => payer
        };

        var claim = apptCode.ClaimId.HasValue
            ? await _db.BillingClaims.FirstOrDefaultAsync(x =>
                x.TenantId == tenantId && x.ClaimId == apptCode.ClaimId && x.OrgId == orgId, ct)
            : null;

        if (claim == null && apptCode.AppointmentId.HasValue)
        {
            claim = await _db.BillingClaims.FirstOrDefaultAsync(x =>
                x.TenantId == tenantId && x.OrgId == orgId && x.AppointmentId == apptCode.AppointmentId, ct);
            if (claim == null)
            {
                claim = new BillingClaim
                {
                    TenantId = tenantId,
                    OrgId = orgId,
                    AppointmentId = apptCode.AppointmentId,
                    PatientId = patient.PatientId,
                    CarrierId = carrierId,
                    PolicyNumber = apptCode.PolicyNumber ?? apptCode.PolicyNo ?? p.MID,
                    SubmittedDate = DateTime.UtcNow,
                    Attachment = header.Attachment,
                    EobCheckNo = header.CheckEFT,
                    CreatedDate = DateTime.UtcNow,
                    CreatedByUserId = userId
                };
                OcrEobPostingRules.ApplyLegacyClaimHeaderStatuses(claim, headerPaid);
                _db.BillingClaims.Add(claim);
                await _db.SaveChangesAsync(ct);
            }

            apptCode.ClaimId = claim.ClaimId;
        }

        if (claim != null)
        {
            claim.Attachment ??= header.Attachment;
            claim.EobCheckNo ??= header.CheckEFT;
            claim.TotalPaid = headerPaid;
            claim.TotalBilled = p.Billed ?? proc.Billed;
            claim.TotalAllowed = p.Allowed ?? proc.Allowed;
            claim.PatientResponsibility = patientResp;
            OcrEobPostingRules.ApplyLegacyClaimHeaderStatuses(claim, headerPaid);
        }

        apptCode.Paid = proc.ProviderPaid;
        apptCode.CoInsurance = proc.CoInsurance;
        apptCode.Deductible = proc.Deductible;
        apptCode.EobAllowed = proc.Allowed;
        apptCode.InsuranceAmount = proc.Allowed;
        apptCode.InsuranceRate = proc.Allowed;
        apptCode.PatientResponsibility = patientResp;
        apptCode.FillSource = fillSource;
        apptCode.LineEobStatusId = lineEobStatus;
        await OcrLineCarrierResolver.ApplyCarrierToLineAsync(_db, apptCode, tenantId, carrierId, ct);
        apptCode.IsUpload = true;
        OcrEobPostingRules.ApplyBalanceAmount(apptCode);

        var paid = proc.ProviderPaid;
        var paymentCandidates = await _db.BillingPaymentRows
            .Where(x => x.TenantId == tenantId && x.ApptCodeId == apptCode.ApptCodeId
                && x.OrgId == orgId && x.EobCheckNo == header.CheckEFT)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        var payment = OcrEobPostingRules.SelectCanonicalPayment(paymentCandidates, paid, patientResp);
        if (payment != null && paymentCandidates.Count > 1)
        {
            foreach (var duplicate in paymentCandidates.Where(x => x.Id != payment.Id))
            {
                duplicate.IsClosed = true;
                duplicate.IsReProcess = false;
                duplicate.Remark = $"Superseded by OCR correction; canonical payment Id={payment.Id}.";
            }
        }
        if (payment == null)
        {
            payment = new BillingPaymentRow
            {
                TenantId = tenantId,
                ApptCodeId = apptCode.ApptCodeId,
                ClaimId = apptCode.ClaimId,
                OrgId = orgId,
                EobCheckNo = header.CheckEFT,
                CreatedDate = DateTime.UtcNow
            };
            _db.BillingPaymentRows.Add(payment);
        }

        payment.PaidAmount = proc.ProviderPaid;
        payment.PatientResponsibility = patientResp;
        payment.Coinsurance = proc.CoInsurance;
        payment.Deductible = proc.Deductible;
        payment.AllowedAmount = proc.Allowed;
        payment.LoadDate = loadDate;
        payment.EobStatusId = lineEobStatus;
        OcrEobPostingRules.ApplyPaymentFlagsAfterOcr(payment, lineEobStatus);
        await _db.SaveChangesAsync(ct);

        if (claim != null)
        {
            await SyncGroupCodesAsync(proc.GrpRows, claim.ClaimId, apptCode.ApptCodeId, payment.Id, tenantId, orgId, ct);

            var docExists = await _db.BillingClaimEobDocs.AnyAsync(x =>
                x.TenantId == tenantId && x.ClaimId == claim.ClaimId && x.EobCheckNo == header.CheckEFT, ct);
            if (!docExists)
            {
                _db.BillingClaimEobDocs.Add(new BillingClaimEobDoc
                {
                    TenantId = tenantId,
                    ClaimId = claim.ClaimId,
                    EobCheckNo = header.CheckEFT,
                    Attachment = header.Attachment,
                    UploadDate = header.StatementDate,
                    CreatedDate = DateTime.UtcNow
                });
            }

            var logDate = DateTime.UtcNow.ToString("MM/dd/yyyy");
            var logStatusId = claim.EobStatusId ?? claim.StatusId;
            var logExists = await _db.BillingClaimsLogs.AnyAsync(x =>
                x.TenantId == tenantId && x.ClaimId == claim.ClaimId && x.StatusId == logStatusId && x.LogDate == logDate, ct);
            if (!logExists)
            {
                _db.BillingClaimsLogs.Add(new BillingClaimsLog
                {
                    TenantId = tenantId,
                    ClaimId = claim.ClaimId,
                    StatusId = logStatusId,
                    LogDate = logDate,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        await _db.SaveChangesAsync(ct);

        if (lineEobStatus == OcrEobPostingRules.CoinsuranceSecondary
            && !ShouldRunPatientEobTrigger(payer))
            await SendToBillingLegacyAsync(apptCode.ApptCodeId, patient.PatientNo ?? "", dosStr, ct);

        if (payer.Equals("AVAILITY", StringComparison.OrdinalIgnoreCase) &&
            proc.ProcedureCode != null && proc.ProviderPaid.HasValue)
        {
            await AmountSendToBillingAsync(patient.PatientNo ?? "", p.MID, dosStr,
                [(proc.ProcedureCode, proc.ProviderPaid.Value)], ct);
        }

        result.PostedCount++;
        return apptCode.ApptCodeId;
    }

    private static bool ShouldRunPatientEobTrigger(string payer) =>
        payer.Equals("AVAILITY", StringComparison.OrdinalIgnoreCase)
        || payer.Equals("ZELIS", StringComparison.OrdinalIgnoreCase);

    /// <summary>Legacy OCRService end-of-upload SendToBilling per patient (EOBTrigger; lines with 1062 only).</summary>
    private async Task SendToBillingForPatientAsync(
        string? patientNo,
        ParsedPatient patient,
        ParsedEobHeader header,
        int tenantId,
        int orgId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(patientNo) || patient.Procedures.Count == 0)
            return;

        var dos = patient.Procedures
            .Select(p => p.DateOfServiceParsed ?? ServiceDateParser.Parse(p.DateOfService))
            .FirstOrDefault(d => d.HasValue);
        if (dos == null)
            return;

        var patientEntity = await _db.BillingPatients.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientNo == patientNo, ct);
        if (patientEntity == null)
            return;

        var apptIds = await _db.BillingAppointments.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientId == patientEntity.PatientId)
            .Select(x => x.AppointmentId)
            .ToListAsync(ct);
        if (apptIds.Count == 0)
            return;

        var procedureCodes = patient.Procedures
            .Select(p => p.ProcedureCode)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var policy = CleanMid(patient.MID, "");

        var rows = await _db.BillingApptCodes.AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.OrgId == orgId
                && x.AppointmentId.HasValue
                && apptIds.Contains(x.AppointmentId.Value)
                && x.ProcedureCode != null
                && procedureCodes.Contains(x.ProcedureCode)
                && x.LineEobStatusId == OcrEobPostingRules.CoinsuranceSecondary)
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(policy))
        {
            rows = rows.Where(x =>
                string.Equals(
                    CleanMid(x.PolicyNumber ?? x.PolicyNo, ""),
                    policy,
                    StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var dosLabel = dos.Value.ToString("MM/dd/yyyy");
        foreach (var row in rows)
            await SendToBillingLegacyAsync(row.ApptCodeId, patientNo, dosLabel, ct);
    }

    private async Task SendToBillingLegacyAsync(int apptCodeId, string patientNo, string? dos, CancellationToken ct)
    {
        var row = await _db.BillingApptCodes.AsNoTracking()
            .FirstOrDefaultAsync(x => x.ApptCodeId == apptCodeId, ct);
        if (row == null || row.LineEobStatusId != OcrEobPostingRules.CoinsuranceSecondary)
            return;

        var url = _config["Ocr:SendToBillingUrl"] ?? "https://billingprocess.laltechnologies.com:2025/Triggers/EOBTrigger";
        try
        {
            var payload = new
            {
                PatientNo = patientNo,
                DOS = dos,
                Codes = new[]
                {
                    new
                    {
                        Id = apptCodeId,
                        Code = row.ProcedureCode,
                        PolicyNo = row.PolicyNumber ?? row.PolicyNo,
                        StatusId = row.LineEobStatusId,
                    }
                }
            };
            await _http.PostAsJsonAsync(url, payload, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send coinsurance line to billing trigger: {Url}", url);
        }
    }

    private async Task SyncGroupCodesAsync(IEnumerable<ParsedGrp> source, int claimId, int codeId,
        int paymentId, int tenantId, int orgId, CancellationToken ct)
    {
        var incoming = source.Where(x => !string.IsNullOrWhiteSpace(x.GRPCode))
            .GroupBy(x => NormalizeGroupCode(x.GRPCode!), StringComparer.OrdinalIgnoreCase)
            .Select(x => new { Code = x.Key, Amount = x.Sum(y => y.RcAmt ?? 0m) }).ToList();
        if (incoming.Count == 0) return;

        var existing = await _db.BillingClaimGroupCodes.Where(x => x.TenantId == tenantId
            && x.AppClaimId == claimId && x.AppCodeId == codeId && x.CodeAmtId == paymentId).ToListAsync(ct);
        foreach (var row in incoming)
        {
            var target = existing.FirstOrDefault(x => x.GroupCode == row.Code);
            if (target == null)
                _db.BillingClaimGroupCodes.Add(new BillingClaimGroupCode
                {
                    TenantId = tenantId, OrgId = orgId, AppClaimId = claimId, AppCodeId = codeId,
                    CodeAmtId = paymentId, GroupCode = row.Code, GroupAmount = row.Amount, CreatedDate = DateTime.UtcNow
                });
            else target.GroupAmount = row.Amount;
        }
        await _db.SaveChangesAsync(ct);
    }

    private static string NormalizeGroupCode(string value)
    {
        var code = value.Trim().ToUpperInvariant().Replace(" ", string.Empty);
        return !code.Contains('-') && code.Length > 2 ? $"{code[..2]}-{code[2..]}" : code;
    }

    public async Task SendToBillingAsync(
        string patientNo,
        string? dos,
        string? procedureCode,
        string payer,
        int orgId,
        CancellationToken ct = default)
    {
        var url = _config["Ocr:SendToBillingUrl"] ?? "https://billingprocess.laltechnologies.com:2025/Triggers/EOBTrigger";
        try
        {
            var payload = new
            {
                PatientNo = patientNo,
                DOS = dos,
                ProcedureCode = procedureCode,
                Payer = payer,
                OrgId = orgId
            };
            await _http.PostAsJsonAsync(url, payload, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send to billing trigger: {Url}", url);
        }
    }

    public async Task AmountSendToBillingAsync(
        string patientNo,
        string? policyNo,
        string? dos,
        IEnumerable<(string code, decimal paid)> codes,
        CancellationToken ct = default)
    {
        var url = _config["Ocr:BillingAmountUrl"] ?? "https://billingprocess.laltechnologies.com:2025/Triggers/LogClaimsEOB";
        try
        {
            var payload = new
            {
                PatientNo = patientNo,
                PolicyNo = policyNo,
                DOS = dos,
                Codes = codes.Select(c => new { Code = c.code, Paid = c.paid }).ToList()
            };
            await _http.PostAsJsonAsync(url, payload, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send amount to billing: {Url}", url);
        }
    }
}

