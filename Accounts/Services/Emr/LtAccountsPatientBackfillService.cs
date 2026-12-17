using Accounts.Data;
using Accounts.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Emr;

/// <summary>
/// Copies missing patient appointments from legacy LTAccounts (read-only) into Account.
/// </summary>
public sealed class LtAccountsPatientBackfillService
{
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _configuration;

    public LtAccountsPatientBackfillService(ApplicationDbContext db, IConfiguration configuration)
    {
        _db = db;
        _configuration = configuration;
    }

    public async Task<int> BackfillMissingAppointmentsAsync(
        int tenantId,
        int orgId,
        DateOnly dateFrom,
        DateOnly dateTo,
        string? userId,
        CancellationToken ct)
    {
        var legacyCs = ResolveLegacyConnectionString();
        if (string.IsNullOrWhiteSpace(legacyCs) || !await LegacyDatabaseExistsAsync(legacyCs, ct))
            return 0;

        var legacyRows = await ReadLegacyAppointmentsAsync(legacyCs, dateFrom, dateTo, ct);
        if (legacyRows.Count == 0)
            return 0;

        var legacyKeyCounts = legacyRows
            .GroupBy(r => ParityKey(r.PatientNo, r.DateOfService.Date, r.PtTypeId ?? 1))
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var accountKeyCounts = await LoadExistingAppointmentKeyCountsAsync(tenantId, orgId, dateFrom, dateTo, ct);
        var existingLegacyIds = await LoadExistingLegacyAppointmentIdsAsync(tenantId, dateFrom, dateTo, ct);
        var added = 0;
        var now = DateTime.UtcNow;

        foreach (var row in legacyRows)
        {
            if (existingLegacyIds.Contains(row.LegacyId))
                continue;

            var ptTypeId = row.PtTypeId ?? 1;
            var parityKey = ParityKey(row.PatientNo, row.DateOfService.Date, ptTypeId);
            if (accountKeyCounts.GetValueOrDefault(parityKey) >= legacyKeyCounts[parityKey])
                continue;

            var effectivePatientNo = EffectivePatientNo(row.PatientNo, row.LegacyId);

            ct.ThrowIfCancellationRequested();

            var patient = await FindOrCreatePatientAsync(
                tenantId, orgId, row with { PatientNo = effectivePatientNo }, now, userId, ct);
            var appointment = new BillingAppointment
            {
                TenantId = tenantId,
                OrgId = orgId,
                LegacyAppointmentId = row.LegacyId,
                PatientId = patient.PatientId,
                OfficeId = row.OfficeId,
                PtTypeId = ptTypeId,
                DOS = row.DateOfService,
                AppointmentDate = row.DateOfService.ToString("yyyy-MM-dd"),
                AppStatusId = row.AppStatusId,
                StatusId = row.AppStatusId,
                ProviderName = row.ProviderName,
                IsClaimed = row.IsClaimed,
                CreatedDate = now,
                CreatedByUserId = userId
            };
            _db.BillingAppointments.Add(appointment);
            existingLegacyIds.Add(row.LegacyId);
            accountKeyCounts[parityKey] = accountKeyCounts.GetValueOrDefault(parityKey) + 1;
            added++;

            if (added % 100 == 0)
                await _db.SaveChangesAsync(ct);
        }

        if (added % 100 != 0)
            await _db.SaveChangesAsync(ct);

        return added;
    }

    private string? ResolveLegacyConnectionString()
    {
        var explicitLegacy = _configuration.GetConnectionString("LegacyBillingConnection");
        if (!string.IsNullOrWhiteSpace(explicitLegacy))
            return explicitLegacy;

        var main = _configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(main))
            return null;

        return new SqlConnectionStringBuilder(main) { InitialCatalog = "LTAccounts" }.ConnectionString;
    }

    private static async Task<bool> LegacyDatabaseExistsAsync(string legacyCs, CancellationToken ct)
    {
        try
        {
            await using var con = new SqlConnection(legacyCs);
            await con.OpenAsync(ct);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<List<LegacyAppointmentRow>> ReadLegacyAppointmentsAsync(
        string connectionString,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken ct)
    {
        const string sql = """
            SELECT Id, PatientNo, FirstName, LastName, FullName, PhoneNumber, Email, DOB,
                   DOS, PtTypeId, OfficeId, ProviderName, StatusName, isClaimed
            FROM dbo.vgetPatientAppointment
            WHERE DOS IS NOT NULL
              AND CAST(DOS AS DATE) >= @DateFrom
              AND CAST(DOS AS DATE) <= @DateTo
            ORDER BY DOS
            """;

        var list = new List<LegacyAppointmentRow>();
        await using var con = new SqlConnection(connectionString);
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@DateFrom", dateFrom.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("@DateTo", dateTo.ToDateTime(TimeOnly.MinValue));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var statusName = reader["StatusName"] is DBNull ? null : Convert.ToString(reader["StatusName"]);
            list.Add(new LegacyAppointmentRow(
                Convert.ToInt32(reader["Id"]),
                GetString(reader, "PatientNo"),
                GetString(reader, "FirstName"),
                GetString(reader, "LastName"),
                GetString(reader, "FullName"),
                GetString(reader, "PhoneNumber"),
                GetString(reader, "Email"),
                GetDateTime(reader, "DOB"),
                GetDateTime(reader, "DOS") ?? dateFrom.ToDateTime(TimeOnly.MinValue),
                reader["PtTypeId"] is DBNull ? null : Convert.ToInt32(reader["PtTypeId"]),
                reader["OfficeId"] is DBNull ? null : Convert.ToInt32(reader["OfficeId"]),
                GetString(reader, "ProviderName"),
                MapStatusNameToId(statusName),
                reader["isClaimed"] is DBNull ? false : Convert.ToBoolean(reader["isClaimed"])));
        }

        return list;
    }

    private async Task<HashSet<int>> LoadExistingLegacyAppointmentIdsAsync(
        int tenantId,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken ct)
    {
        var fromDt = dateFrom.ToDateTime(TimeOnly.MinValue);
        var toDt = dateTo.ToDateTime(TimeOnly.MaxValue);

        var ids = await _db.BillingAppointments.AsNoTracking()
            .Where(a => a.TenantId == tenantId
                        && a.LegacyAppointmentId != null
                        && a.DOS != null
                        && a.DOS >= fromDt
                        && a.DOS <= toDt)
            .Select(a => a.LegacyAppointmentId!.Value)
            .ToListAsync(ct);

        return ids.ToHashSet();
    }

    private async Task<Dictionary<string, int>> LoadExistingAppointmentKeyCountsAsync(
        int tenantId,
        int orgId,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken ct)
    {
        var fromDt = dateFrom.ToDateTime(TimeOnly.MinValue);
        var toDt = dateTo.ToDateTime(TimeOnly.MaxValue);

        var rows = await (
            from a in _db.BillingAppointments.AsNoTracking()
            join p in _db.BillingPatients.AsNoTracking() on a.PatientId equals p.PatientId
            where a.TenantId == tenantId
                  && (a.OrgId == orgId || a.OrgId == null)
                  && a.DOS != null
                  && a.DOS >= fromDt
                  && a.DOS <= toDt
            select new { p.PatientNo, Dos = a.DOS!.Value, a.PtTypeId }
        ).ToListAsync(ct);

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var key = ParityKey(row.PatientNo, row.Dos.Date, row.PtTypeId ?? 1);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        return counts;
    }

    /// <summary>Legacy grid includes appointments with no PatientNo; match one legacy row per synthetic id.</summary>
    internal static string EffectivePatientNo(string? patientNo, int legacyAppointmentId)
    {
        if (!string.IsNullOrWhiteSpace(patientNo))
            return patientNo.Trim();
        return $"LT-{legacyAppointmentId}";
    }

    private async Task<BillingPatient> FindOrCreatePatientAsync(
        int tenantId,
        int orgId,
        LegacyAppointmentRow row,
        DateTime now,
        string? userId,
        CancellationToken ct)
    {
        var patientNo = row.PatientNo!.Trim();
        var patient = await _db.BillingPatients
            .Where(x => x.PatientNo == patientNo)
            .OrderBy(x => x.TenantId == tenantId ? 0 : 1)
            .ThenBy(x => x.OrgId == orgId ? 0 : 1)
            .ThenBy(x => x.PatientId)
            .FirstOrDefaultAsync(ct);

        BillingPerson? person = null;
        if (patient?.PersonId is int personId)
            person = await _db.BillingPersons.SingleOrDefaultAsync(x => x.PersonId == personId, ct);

        if (person == null && row.DateOfBirth.HasValue)
        {
            person = await _db.BillingPersons
                .Where(x => x.FirstName == row.FirstName && x.LastName == row.LastName && x.DOB == row.DateOfBirth)
                .OrderBy(x => x.TenantId == tenantId ? 0 : 1)
                .ThenBy(x => x.PersonId)
                .FirstOrDefaultAsync(ct);
        }

        person ??= new BillingPerson { TenantId = tenantId, OrgId = orgId, CreatedDate = now };
        person.FirstName = row.FirstName?.Trim();
        person.LastName = row.LastName?.Trim();
        person.FullName = string.IsNullOrWhiteSpace(row.FullName)
            ? $"{person.FirstName} {person.LastName}".Trim()
            : row.FullName.Trim();
        person.PhoneNumber = row.Phone?.Trim();
        person.Email = row.Email?.Trim();
        person.DOB = row.DateOfBirth;
        person.TenantId ??= tenantId;
        person.OrgId ??= orgId;

        if (person.PersonId == 0)
        {
            _db.BillingPersons.Add(person);
            await _db.SaveChangesAsync(ct);
        }

        patient ??= new BillingPatient
        {
            TenantId = tenantId,
            OrgId = orgId,
            CreatedDate = now,
            CreatedBy = userId,
            PersonId = person.PersonId
        };
        patient.TenantId ??= tenantId;
        patient.OrgId ??= orgId;
        patient.PatientNo = patientNo;
        patient.PatientName = person.FullName;
        patient.OfficeId = row.OfficeId;

        if (patient.PatientId == 0)
        {
            _db.BillingPatients.Add(patient);
            await _db.SaveChangesAsync(ct);
        }

        return patient;
    }

    private static string ParityKey(string? patientNo, DateTime dosDate, int ptTypeId)
    {
        var normalized = string.IsNullOrWhiteSpace(patientNo) ? string.Empty : patientNo.Trim();
        if (normalized.StartsWith("LT-", StringComparison.OrdinalIgnoreCase))
            normalized = string.Empty;
        return $"{normalized}|{dosDate:yyyy-MM-dd}|{ptTypeId}";
    }

    private static int MapStatusNameToId(string? statusName) => (statusName ?? string.Empty).Trim() switch
    {
        "Scheduled" => 1045,
        "Pending" => 19,
        "Re-Schedule" => 1046,
        "Cancelled Appointment" => 1047,
        "Eligbility" => 1051,
        _ => 1045
    };

    private static string? GetString(SqlDataReader reader, string name) =>
        reader[name] is DBNull ? null : Convert.ToString(reader[name]);

    private static DateTime? GetDateTime(SqlDataReader reader, string name) =>
        reader[name] is DBNull ? null : Convert.ToDateTime(reader[name]);

    private sealed record LegacyAppointmentRow(
        int LegacyId,
        string? PatientNo,
        string? FirstName,
        string? LastName,
        string? FullName,
        string? Phone,
        string? Email,
        DateTime? DateOfBirth,
        DateTime DateOfService,
        int? PtTypeId,
        int? OfficeId,
        string? ProviderName,
        int AppStatusId,
        bool IsClaimed);
}