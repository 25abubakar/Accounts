using Accounts.Configuration;
using Accounts.Data;
using Accounts.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Accounts.Services.Emr;

public sealed class EmrPatientSyncService
{
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _configuration;
    private readonly EmrIntegrationOptions _options;

    public EmrPatientSyncService(
        ApplicationDbContext db,
        IConfiguration configuration,
        IOptions<EmrIntegrationOptions> options)
    {
        _db = db;
        _configuration = configuration;
        _options = options.Value;
    }

    public async Task<EmrSyncStats> SyncDailyAppointmentsAsync(
        int tenantId,
        int orgId,
        DateOnly dateFrom,
        DateOnly dateTo,
        string? userId,
        CancellationToken ct)
    {
        var emrCs = _configuration.GetConnectionString("EMRConnection");
        if (string.IsNullOrWhiteSpace(emrCs))
            throw new InvalidOperationException(
                "EMR connection is not configured. Add ConnectionStrings:EMRConnection (read-only access to EMRLive).");

        if (dateTo < dateFrom)
            throw new InvalidOperationException("EMR sync dateTo must be on or after dateFrom.");

        var rows = await ReadEmrAppointmentsAsync(emrCs, dateFrom, dateTo, ct);
        if (rows.Count == 0)
            return new EmrSyncStats(0, 0, rows.Count);

        var insuranceByPatientNo = await LoadInsuranceCacheAsync(emrCs, rows, ct);
        Dictionary<string, int> baseInsuranceIds;
        try
        {
            baseInsuranceIds = await LoadBaseInsuranceIdByNameAsync(ct);
        }
        catch
        {
            baseInsuranceIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }
        var created = 0;
        var updated = 0;
        var now = DateTime.UtcNow;
        var pendingSaves = 0;

        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.PatientNo))
                continue;

            ct.ThrowIfCancellationRequested();
            var ptTypeId = MapPatientTypeId(row.PatientTypeId);
            var officeId = MapOfficeId(row.OfficeId);
            var appStatusId = MapAppointmentStatusId(row.ApptStatus);
            insuranceByPatientNo.TryGetValue(row.PatientNo, out var insuranceName);
            int? insId = null;
            if (!string.IsNullOrWhiteSpace(insuranceName)
                && baseInsuranceIds.TryGetValue(insuranceName, out var resolved))
                insId = resolved;

            var patient = await FindOrCreatePatientAsync(tenantId, orgId, row, now, userId, ct);
            await UpsertPatientInsuranceAsync(patient.PatientId, insId, ct);

            var appointment = await FindExistingAppointmentAsync(
                tenantId, orgId, patient.PatientId, ptTypeId, row.DateOfService, ct);

            if (appointment == null)
            {
                appointment = new BillingAppointment
                {
                    TenantId = tenantId,
                    OrgId = orgId,
                    PatientId = patient.PatientId,
                    CreatedDate = now,
                    CreatedByUserId = userId,
                    IsClaimed = false
                };
                _db.BillingAppointments.Add(appointment);
                created++;
            }
            else
            {
                updated++;
            }

            appointment.TenantId ??= tenantId;
            appointment.OrgId ??= orgId;
            appointment.OfficeId = officeId;
            appointment.PtTypeId = ptTypeId;
            appointment.DOS = row.DateOfService;
            appointment.AppointmentDate = row.DateOfService.ToString("yyyy-MM-dd");
            appointment.AppStatusId = appStatusId;
            appointment.StatusId = appStatusId;
            appointment.ProviderName = row.ProviderName;
            appointment.InsuranceName = insuranceName;

            pendingSaves++;
            if (pendingSaves % 150 == 0)
                await _db.SaveChangesAsync(ct);
        }

        await _db.SaveChangesAsync(ct);
        return new EmrSyncStats(created, updated, rows.Count);
    }

    private async Task<Dictionary<string, int>> LoadBaseInsuranceIdByNameAsync(CancellationToken ct)
    {
        var rows = await _db.BillingBaseInsurances.AsNoTracking()
            .Where(x => x.InsuranceName != null && x.InsuranceName != string.Empty)
            .Select(x => new { x.Id, x.InsuranceName })
            .ToListAsync(ct);
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var name = row.InsuranceName!.Trim();
            if (!map.ContainsKey(name))
                map[name] = row.Id;
        }

        return map;
    }

    private async Task<BillingAppointment?> FindExistingAppointmentAsync(
        int tenantId,
        int orgId,
        int patientId,
        int ptTypeId,
        DateTime dos,
        CancellationToken ct)
    {
        var dosDate = dos.Date;
        var candidates = await _db.BillingAppointments
            .Where(x => x.PatientId == patientId && x.PtTypeId == ptTypeId && x.DOS != null)
            .Where(x => x.TenantId == tenantId || x.TenantId == null)
            .Where(x => x.OrgId == orgId || x.OrgId == null)
            .ToListAsync(ct);

        return candidates
            .Where(x => x.DOS!.Value.Date == dosDate || x.DOS == dos)
            .OrderBy(x => x.TenantId == tenantId ? 0 : 1)
            .ThenBy(x => x.OrgId == orgId ? 0 : 1)
            .ThenBy(x => x.AppointmentId)
            .FirstOrDefault();
    }

    private async Task UpsertPatientInsuranceAsync(int patientId, int? insuranceId, CancellationToken ct)
    {
        if (insuranceId is not int insId || insId <= 0)
            return;

        var row = await _db.BillingPatientInsurances
            .Where(x => x.PatientId == patientId)
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(ct);

        if (row == null)
        {
            _db.BillingPatientInsurances.Add(new BillingPatientInsurance
            {
                PatientId = patientId,
                InsuranceId = insId
            });
        }
        else if (row.InsuranceId != insId)
        {
            row.InsuranceId = insId;
        }
    }

    private async Task<List<EmrAppointmentRow>> ReadEmrAppointmentsAsync(
        string connectionString,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken ct)
    {
        const string sql = """
            SELECT FirstName, LastName, FullName, PreferredPhone, Email, DOB, dos,
                   OfficeId, PatientNo, ApptStatus, ProviderName, patientId, PTAppointmentId, PatientTypeId
            FROM vgetPTAppointments
            WHERE practiceId = @PracticeId AND Status = @Status
              AND dos >= @DateFrom AND dos <= @DateTo
            ORDER BY dos ASC
            """;

        var list = new List<EmrAppointmentRow>();
        await using var con = new SqlConnection(connectionString);
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@PracticeId", _options.PracticeId);
        cmd.Parameters.AddWithValue("@Status", true);
        cmd.Parameters.AddWithValue("@DateFrom", dateFrom.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("@DateTo", dateTo.ToDateTime(TimeOnly.MinValue));

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new EmrAppointmentRow(
                GetString(reader, "FirstName"),
                GetString(reader, "LastName"),
                GetString(reader, "FullName"),
                GetString(reader, "PreferredPhone"),
                GetString(reader, "Email"),
                GetDateTime(reader, "DOB"),
                GetDateTime(reader, "dos") ?? dateFrom.ToDateTime(TimeOnly.MinValue),
                GetInt(reader, "OfficeId"),
                GetString(reader, "PatientNo"),
                GetString(reader, "ApptStatus"),
                GetString(reader, "ProviderName"),
                GetInt(reader, "PatientTypeId")));
        }

        return list;
    }

    private async Task<Dictionary<string, string>> LoadInsuranceCacheAsync(
        string connectionString,
        IReadOnlyCollection<EmrAppointmentRow> rows,
        CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var patientNos = rows.Select(x => x.PatientNo).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (patientNos.Count == 0)
            return result;

        await using var con = new SqlConnection(connectionString);
        await con.OpenAsync(ct);

        foreach (var patientNo in patientNos)
        {
            ct.ThrowIfCancellationRequested();
            const string insSql = """
                SELECT TOP 1 ic.Name
                FROM vgetpatientInsurance vi
                INNER JOIN InsuranceCompany ic ON ic.InsuranceCompanyId = vi.InsuranceCompanyId
                WHERE vi.PatientNo = @PatientNo
                  AND vi.Status = @Status
                  AND vi.InsuranceTypeId = @InsuranceTypeId
                  AND ic.Status = @Status
                  AND ic.PracticeId = @PracticeId
                """;

            await using var cmd = new SqlCommand(insSql, con);
            cmd.Parameters.AddWithValue("@PatientNo", patientNo!);
            cmd.Parameters.AddWithValue("@Status", true);
            cmd.Parameters.AddWithValue("@InsuranceTypeId", _options.PrimaryInsuranceTypeId);
            cmd.Parameters.AddWithValue("@PracticeId", _options.PracticeId);
            var name = await cmd.ExecuteScalarAsync(ct) as string;
            if (!string.IsNullOrWhiteSpace(name))
                result[patientNo!] = name.Trim();
        }

        return result;
    }

    private async Task<BillingPatient> FindOrCreatePatientAsync(
        int tenantId,
        int orgId,
        EmrAppointmentRow row,
        DateTime now,
        string? userId,
        CancellationToken ct)
    {
        BillingPatient? patient = null;
        var patientNo = row.PatientNo!.Trim();

        patient = await _db.BillingPatients
            .Where(x => x.PatientNo == patientNo)
            .OrderBy(x => x.TenantId == tenantId ? 0 : 1)
            .ThenBy(x => x.OrgId == orgId ? 0 : 1)
            .ThenBy(x => x.PatientId)
            .FirstOrDefaultAsync(ct);

        BillingPerson? person = null;
        if (patient?.PersonId is int personId)
        {
            person = await _db.BillingPersons
                .SingleOrDefaultAsync(x => x.PersonId == personId, ct);
        }

        if (person == null && row.DateOfBirth.HasValue)
        {
            person = await _db.BillingPersons
                .Where(x => x.FirstName == row.FirstName && x.LastName == row.LastName && x.DOB == row.DateOfBirth)
                .OrderBy(x => x.TenantId == tenantId ? 0 : 1)
                .ThenBy(x => x.PersonId)
                .FirstOrDefaultAsync(ct);
            if (person != null && patient == null)
            {
                patient = await _db.BillingPatients
                    .Where(x => x.PersonId == person.PersonId)
                    .OrderBy(x => x.TenantId == tenantId ? 0 : 1)
                    .ThenBy(x => x.PatientId)
                    .FirstOrDefaultAsync(ct);
            }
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
        patient.OfficeId = MapOfficeId(row.OfficeId);
        person.TenantId ??= tenantId;
        person.OrgId ??= orgId;

        if (patient.PatientId == 0)
        {
            _db.BillingPatients.Add(patient);
            await _db.SaveChangesAsync(ct);
        }

        return patient;
    }

    private static int MapPatientTypeId(int? emrPatientTypeId) => emrPatientTypeId == 3 ? 2 : 1;

    private static int? MapOfficeId(int? emrOfficeId) => emrOfficeId switch
    {
        21 => 1,
        22 => 2,
        23 => 3,
        25 => 2,
        26 => 4,
        _ => emrOfficeId
    };

    private static int MapAppointmentStatusId(string? apptStatus)
    {
        if (string.IsNullOrWhiteSpace(apptStatus)) return 1045;
        return apptStatus.Trim() switch
        {
            "Scheduled" => 1045,
            "Pending" => 19,
            "Re-Schedule" => 1046,
            "Cancelled Appointment" => 1047,
            "Eligbility" => 1051,
            _ => 1045
        };
    }

    private static string? GetString(SqlDataReader reader, string name) =>
        reader[name] is DBNull ? null : Convert.ToString(reader[name]);

    private static DateTime? GetDateTime(SqlDataReader reader, string name) =>
        reader[name] is DBNull ? null : Convert.ToDateTime(reader[name]);

    private static int? GetInt(SqlDataReader reader, string name) =>
        reader[name] is DBNull ? null : Convert.ToInt32(reader[name]);

    private sealed record EmrAppointmentRow(
        string? FirstName,
        string? LastName,
        string? FullName,
        string? Phone,
        string? Email,
        DateTime? DateOfBirth,
        DateTime DateOfService,
        int? OfficeId,
        string? PatientNo,
        string? ApptStatus,
        string? ProviderName,
        int? PatientTypeId);

    public sealed record EmrSyncStats(int Created, int Updated, int EmrRows)
    {
        public int Touched => Created + Updated;
    }
}