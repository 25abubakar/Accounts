using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Ocr.Parsers;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Ocr;

/// <summary>
/// Legacy Availity posting created tblPerson + tblPatient when the EOB account
/// was missing, then continued with appointment/claim/CPT creation.
/// </summary>
internal static class OcrEobPatientResolver
{
    public static (string FirstName, string LastName, string FullName) SplitName(string? patientName)
    {
        var full = (patientName ?? string.Empty).Trim();
        if (full.Length == 0)
            return ("", "", "");

        if (full.Contains(','))
        {
            var parts = full.Split(',', 2, StringSplitOptions.TrimEntries);
            var last = parts[0];
            var first = parts.Length > 1 ? parts[1] : "";
            return (first, last, full);
        }

        var tokens = full.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 1)
            return (tokens[0], "", full);

        return (tokens[1], tokens[0], full);
    }

    public static bool NamesMatch(string? storedName, string? eobName)
    {
        if (string.IsNullOrWhiteSpace(storedName) || string.IsNullOrWhiteSpace(eobName))
            return false;

        static string Normalize(string value) =>
            new string(value.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

        var stored = Normalize(storedName);
        var eob = Normalize(eobName);
        return stored.Length > 0 && (stored == eob || stored.Contains(eob) || eob.Contains(stored));
    }

    public static async Task<BillingPatient?> ResolveOrCreateAsync(
        ApplicationDbContext db,
        ParsedPatient parsed,
        int tenantId,
        int orgId,
        string? userId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parsed.PatientNo))
            return null;

        var existing = await db.BillingPatients
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientNo == parsed.PatientNo)
            .OrderBy(x => x.PatientId)
            .FirstOrDefaultAsync(ct);
        if (existing != null)
            return existing;

        return await CreateAsync(db, parsed, tenantId, orgId, userId, ct);
    }

    internal static async Task<BillingPatient?> ChooseAsync(
        ApplicationDbContext db,
        IReadOnlyList<BillingPatient> candidates,
        ParsedPatient parsed,
        int tenantId,
        int orgId,
        CancellationToken ct)
    {
        if (candidates.Count == 1)
            return candidates[0];
        if (candidates.Count == 0)
            return null;

        var serviceDates = parsed.Procedures
            .Select(x => x.DateOfServiceParsed ?? ServiceDateParser.Parse(x.DateOfService))
            .Where(x => x.HasValue)
            .Select(x => x!.Value.Date)
            .ToHashSet();
        if (serviceDates.Count > 0)
        {
            var candidateIds = candidates.Select(x => x.PatientId).ToList();
            var matchingIds = await db.BillingAppointments.AsNoTracking()
                .Where(x => x.TenantId == tenantId && (x.OrgId == orgId || x.OrgId == null)
                    && x.PatientId.HasValue && candidateIds.Contains(x.PatientId.Value)
                    && x.DOS.HasValue && serviceDates.Contains(x.DOS.Value.Date))
                .Select(x => x.PatientId!.Value)
                .Distinct()
                .ToListAsync(ct);
            if (matchingIds.Count == 1)
                return candidates.Single(x => x.PatientId == matchingIds[0]);
            if (matchingIds.Count > 1)
            {
                var named = candidates.Where(x => matchingIds.Contains(x.PatientId) && NamesMatch(x.PatientName, parsed.PatientName)).ToList();
                if (named.Count == 1)
                    return named[0];
            }
        }

        var nameMatches = candidates.Where(x => NamesMatch(x.PatientName, parsed.PatientName)).ToList();
        return nameMatches.Count == 1 ? nameMatches[0] : null;
    }

    private static async Task<BillingPatient> CreateAsync(
        ApplicationDbContext db,
        ParsedPatient parsed,
        int tenantId,
        int orgId,
        string? userId,
        CancellationToken ct)
    {
        var existing = await db.BillingPatients
            .Where(x => x.TenantId == tenantId && x.OrgId == orgId && x.PatientNo == parsed.PatientNo)
            .OrderBy(x => x.PatientId)
            .FirstOrDefaultAsync(ct);
        if (existing != null)
            return existing;

        var (first, last, full) = SplitName(parsed.PatientName);
        var person = new BillingPerson
        {
            TenantId = tenantId,
            OrgId = orgId,
            FirstName = first,
            LastName = last,
            FullName = string.IsNullOrWhiteSpace(full) ? parsed.PatientNo : full,
            CreatedDate = DateTime.UtcNow
        };
        db.BillingPersons.Add(person);
        await db.SaveChangesAsync(ct);

        var patient = new BillingPatient
        {
            TenantId = tenantId,
            OrgId = orgId,
            PersonId = person.PersonId,
            PatientNo = parsed.PatientNo,
            PatientName = string.IsNullOrWhiteSpace(full) ? parsed.PatientNo : full,
            CreatedDate = DateTime.UtcNow,
            CreatedBy = userId
        };
        db.BillingPatients.Add(patient);
        await db.SaveChangesAsync(ct);
        return patient;
    }
}
