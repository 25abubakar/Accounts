using System.Text.RegularExpressions;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Ocr.Parsers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Accounts.Services.Ocr;

public sealed class HealthNetClaimPostingService
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<HealthNetClaimPostingService> _logger;

    public HealthNetClaimPostingService(
        ApplicationDbContext db,
        ILogger<HealthNetClaimPostingService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<HealthNetFileResult> PostAsync(
        ParsedEobHeader parsed,
        int uploadId,
        int orgId,
        string? userId,
        CancellationToken ct = default)
    {
        var result = new HealthNetFileResult
        {
            FileName = parsed.Attachment,
            SavedDocumentId = uploadId
        };

        if (parsed.Patients.Count == 0)
        {
            result.Status = "NeedsReview";
            result.Warnings.Add("The PDF was saved, but no patient rows were extracted for billing posting.");
            return result;
        }
        var (tenantId, organizationId) = await OcrBillingScope.ResolveAsync(_db, orgId, ct);

        foreach (var p in parsed.Patients)
        {
            try
            {
                // Rule: NEVER creates patient or appointment
                var patient = await ResolvePatientAsync(p, tenantId, organizationId, ct);
                if (patient == null)
                {
                    result.Warnings.Add($"Patient '{p.PatientName}' (Account: {p.PatientNo}, MID: {p.MID}) not found in database. Skipped.");
                    result.SkippedClaimCount += Math.Max(1, p.Procedures.Count);
                    continue;
                }

                var consumedApptCodeIds = new HashSet<int>();
                foreach (var proc in p.Procedures)
                {
                    var matched = await PostLineAsync(parsed, p, proc, patient, tenantId, organizationId,
                        userId, result, consumedApptCodeIds, ct);
                    if (matched.HasValue)
                    {
                        result.PostedClaimCount++;
                        consumedApptCodeIds.Add(matched.Value);
                    }
                    else
                    {
                        result.SkippedClaimCount++;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error posting a Health Net claim for tenant {OrgId}", orgId);
                result.Warnings.Add($"Error on patient {p.PatientName}: {OcrPostingUserMessages.ForPatientPostFailure(ex)}");
                result.SkippedClaimCount += Math.Max(1, p.Procedures.Count);
            }
        }

        // Save new explanation code rules into tblEOBGrpCodeRules
        await SaveGrpCodeRulesAsync(parsed, orgId, ct);

        if (result.PostedClaimCount > 0 && result.SkippedClaimCount == 0)
        {
            result.Status = "Successful";
        }
        else if (result.PostedClaimCount > 0 && result.SkippedClaimCount > 0)
        {
            result.Status = "Partial";
        }
        else
        {
            result.Status = "NeedsReview";
        }

        return result;
    }

    private async Task<BillingPatient?> ResolvePatientAsync(ParsedPatient p, int tenantId, int orgId, CancellationToken ct)
    {
        // Health Net is intentionally strict: account number is the only patient
        // identity. MID/name fallback can post PHI and money to the wrong person.
        if (string.IsNullOrWhiteSpace(p.PatientNo)) return null;

        var tenantMatches = await _db.BillingPatients
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientNo == p.PatientNo)
            .ToListAsync(ct);
        return await ResolveUniqueByServiceDateAsync(tenantMatches, p, tenantId, orgId, ct);
    }

    private async Task<BillingPatient?> ResolveUniqueByServiceDateAsync(
        List<BillingPatient> candidates,
        ParsedPatient parsed,
        int? appointmentTenantId,
        int? appointmentOrgId,
        CancellationToken ct)
    {
        if (candidates.Count == 1) return candidates[0];
        if (candidates.Count == 0) return null;

        var serviceDates = parsed.Procedures
            .Select(x => x.DateOfServiceParsed ?? ServiceDateParser.Parse(x.DateOfService))
            .Where(x => x.HasValue)
            .Select(x => x!.Value.Date)
            .ToHashSet();
        if (serviceDates.Count == 0) return null;

        var candidateIds = candidates.Select(x => x.PatientId).ToList();
        var appointments = await _db.BillingAppointments.AsNoTracking()
            .Where(x => x.PatientId.HasValue && candidateIds.Contains(x.PatientId.Value) && x.TenantId == appointmentTenantId && x.OrgId == appointmentOrgId)
            .Select(x => new { x.PatientId, x.AppointmentDate })
            .ToListAsync(ct);
        var matchingIds = appointments
            .Where(x => ServiceDateParser.Parse(x.AppointmentDate) is { } date && serviceDates.Contains(date.Date))
            .Select(x => x.PatientId)
            .Distinct()
            .ToList();
        return matchingIds.Count == 1
            ? candidates.Single(x => x.PatientId == matchingIds[0])
            : null;
    }

    private async Task<int?> PostLineAsync(
        ParsedEobHeader header,
        ParsedPatient p,
        ParsedProcedure proc,
        BillingPatient patient,
        int tenantId,
        int orgId,
        string? userId,
        HealthNetFileResult fileResult,
        IReadOnlySet<int> consumedApptCodeIds,
        CancellationToken ct)
    {
        var dosStr = OcrEobPostingRules.FormatDosForMatch(
            proc.DateOfService, header.StatementDate, header.StatementDateParsed);
        var bestMatch = await OcrLegacyApptMatcher.FindAppointmentCodeAsync(
            _db, tenantId, orgId, patient.PatientNo, proc.ProcedureCode, dosStr, p.MID, ct,
            proc.Modifiers, consumedApptCodeIds, billedAmount: null, statementDate: header.StatementDate);

        if (bestMatch == null)
        {
            fileResult.Warnings.Add(
                $"No appointment code found for patient {patient.PatientName}, DOS {dosStr}, code {proc.ProcedureCode} (policy {p.MID ?? "n/a"}).");
            return null;
        }

        var linePr = proc.GrpRows.LastOrDefault(g =>
            g.GRPCode != null && g.GRPCode.Contains("PR", StringComparison.OrdinalIgnoreCase))?.RcAmt
            ?? proc.PatientResponsibility;

        // Claim update
        var claim = await _db.BillingClaims
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.ClaimId == bestMatch.ClaimId && x.OrgId == orgId, ct);
        var headerPaid = p.ProviderPaid ?? proc.ProviderPaid;
        var lineEobStatus = OcrEobPostingRules.ResolveHealthNetLineEobStatus(proc.ProviderPaid);
        var loadDate = OcrEobPostingRules.NormalizeLoadDate(header.StatementDate, header.StatementDateParsed);

        if (claim != null)
        {
            claim.TotalPaid = headerPaid;
            claim.TotalBilled = p.Billed ?? proc.Billed;
            claim.TotalAllowed = p.Allowed ?? proc.Allowed;
            claim.PatientResponsibility = p.PatientResponsibility;
            claim.EobCheckNo = header.CheckEFT;
            OcrEobPostingRules.ApplyLegacyClaimHeaderStatuses(claim, headerPaid);
        }

        bestMatch.Paid = proc.ProviderPaid;
        bestMatch.CoInsurance = proc.CoInsurance;
        bestMatch.Deductible = proc.Deductible;
        bestMatch.InsuranceAmount = proc.Allowed;
        bestMatch.InsuranceRate = proc.Allowed;
        bestMatch.EobAllowed = proc.Allowed;
        bestMatch.PatientResponsibility = linePr;
        bestMatch.FillSource = header.Source ?? "HEALTH NET Docs";
        bestMatch.LineEobStatusId = lineEobStatus;
        bestMatch.IsUpload = true;
        OcrEobPostingRules.ApplyBalanceAmount(bestMatch);

        // Dedup payment rows by ApptCodeId + CheckNo (legacy SelectCanonicalPayment when duplicates exist).
        var paid = proc.ProviderPaid;
        var paymentCandidates = await _db.BillingPaymentRows
            .Where(x => x.TenantId == tenantId
                && x.ApptCodeId == bestMatch.ApptCodeId
                && x.OrgId == orgId
                && x.EobCheckNo == header.CheckEFT
                && (header.CheckEFT != null || x.PaidAmount == paid))
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        var existingPayment = OcrEobPostingRules.SelectCanonicalPayment(
            paymentCandidates, paid, linePr);

        if (existingPayment != null && paymentCandidates.Count > 1)
        {
            foreach (var duplicate in paymentCandidates.Where(x => x.Id != existingPayment.Id))
            {
                duplicate.IsClosed = true;
                duplicate.Remark =
                    $"Superseded by Health Net re-upload; canonical payment Id={existingPayment.Id}.";
            }
        }

        if (existingPayment == null)
        {
            existingPayment = new BillingPaymentRow
            {
                TenantId = tenantId,
                ApptCodeId = bestMatch.ApptCodeId,
                ClaimId = bestMatch.ClaimId,
                OrgId = orgId,
                EobCheckNo = header.CheckEFT,
                PaidAmount = proc.ProviderPaid,
                PatientResponsibility = linePr,
                Coinsurance = proc.CoInsurance,
                Deductible = proc.Deductible,
                AllowedAmount = proc.Allowed,
                LoadDate = loadDate,
                EobStatusId = lineEobStatus,
                CreatedDate = DateTime.UtcNow
            };
            _db.BillingPaymentRows.Add(existingPayment);
        }
        else
        {
            existingPayment.PaidAmount = proc.ProviderPaid;
            existingPayment.PatientResponsibility = linePr;
            existingPayment.Coinsurance = proc.CoInsurance;
            existingPayment.Deductible = proc.Deductible;
            existingPayment.AllowedAmount = proc.Allowed;
            existingPayment.LoadDate = loadDate;
            existingPayment.EobStatusId = lineEobStatus;
        }

        OcrEobPostingRules.ReviveHealthNetCanonicalPayment(existingPayment);

        await _db.SaveChangesAsync(ct);
        await SyncGroupCodesAsync(proc.GrpRows, bestMatch.ClaimId!.Value, bestMatch.ApptCodeId,
            existingPayment.Id, tenantId, orgId, ct);
        return bestMatch.ApptCodeId;
    }

    private async Task SyncGroupCodesAsync(IEnumerable<ParsedGrp> source, int claimId, int codeId,
        int paymentId, int tenantId, int orgId, CancellationToken ct)
    {
        var incoming = source.Where(x => !string.IsNullOrWhiteSpace(x.GRPCode))
            .GroupBy(x => NormalizeGrpCode(x.GRPCode!), StringComparer.OrdinalIgnoreCase)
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

    private async Task SaveGrpCodeRulesAsync(ParsedEobHeader header, int orgId, CancellationToken ct)
    {
        var existingKeys = await _db.EobGrpCodeRules
            .Where(x => x.Type == "HealthNet" && x.OrgId == orgId)
            .Select(x => x.ExplanationCodeKey)
            .ToListAsync(ct);

        var keySet = new HashSet<string>(existingKeys.Where(k => k != null)!, StringComparer.OrdinalIgnoreCase);

        foreach (var p in header.Patients)
        {
            foreach (var proc in p.Procedures)
            {
                foreach (var grp in proc.GrpRows)
                {
                    if (string.IsNullOrWhiteSpace(grp.GRPCode)) continue;

                    // Normalize CO45 -> CO-45
                    var normalized = NormalizeGrpCode(grp.GRPCode);
                    if (keySet.Add(normalized))
                    {
                        var rule = new EobGrpCodeRule
                        {
                            OrgId = orgId,
                            ExplanationCodeKey = normalized,
                            Description = grp.Remark ?? normalized,
                            Type = "HealthNet",
                            GroupCode = normalized.Split('-', 2)[0],
                            Code = normalized.Contains('-') ? normalized.Split('-', 2)[1] : normalized,
                            GroupDescription = grp.Remark ?? normalized,
                            CreatedDate = DateTime.UtcNow
                        };
                        _db.EobGrpCodeRules.Add(rule);
                    }
                }
            }
        }

        await _db.SaveChangesAsync(ct);
    }

    private static string NormalizeGrpCode(string code)
    {
        var trimmed = code.Trim();
        // If like CO45, convert to CO-45
        var match = Regex.Match(trimmed, @"^([A-Za-z]{2})(\d+)$");
        if (match.Success)
        {
            return $"{match.Groups[1].Value.ToUpperInvariant()}-{match.Groups[2].Value}";
        }
        return trimmed.ToUpperInvariant();
    }
}

