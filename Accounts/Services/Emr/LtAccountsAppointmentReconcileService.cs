using Accounts.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Emr;

/// <summary>
/// Read-only LTAccounts parity: trim extras in Account and backfill missing rows for the date range.
/// Does not modify LTAccounts.
/// </summary>
public sealed class LtAccountsAppointmentReconcileService
{
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _configuration;
    private readonly LtAccountsPatientBackfillService _backfill;

    public LtAccountsAppointmentReconcileService(
        ApplicationDbContext db,
        IConfiguration configuration,
        LtAccountsPatientBackfillService backfill)
    {
        _db = db;
        _configuration = configuration;
        _backfill = backfill;
    }

    /// <summary>Full parity window (legacy grid defaults from 2000 through end date).</summary>
    public static (DateOnly From, DateOnly To) FullParityRange(DateTime localToday, DateOnly? syncDateTo = null)
    {
        var to = syncDateTo ?? DateOnly.FromDateTime(localToday.Date);
        if (to < DateOnly.FromDateTime(localToday.Date))
            to = DateOnly.FromDateTime(localToday.Date);
        return (new DateOnly(2000, 1, 1), to);
    }

    public async Task<ReconcileStats> ReconcileAsync(
        int tenantId,
        int orgId,
        DateOnly dateFrom,
        DateOnly dateTo,
        string? userId,
        CancellationToken ct)
    {
        if (!await LtAccountsDatabaseExistsAsync(ct))
            return new ReconcileStats(0, 0, 0, 0);

        var maxLegacyDos = await GetMaxLegacyDosDateAsync(ct);
        if (maxLegacyDos.HasValue && maxLegacyDos.Value > dateTo)
            dateTo = maxLegacyDos.Value;

        var deleted = await DeleteExtrasBeyondLegacyCountsAsync(tenantId, dateFrom, dateTo, ct);
        var added = await _backfill.BackfillMissingAppointmentsAsync(tenantId, orgId, dateFrom, dateTo, userId, ct);

        var accountCount = await CountAccountAppointmentsAsync(tenantId, dateFrom, dateTo, ct);
        var legacyCount = await CountLegacyAppointmentsAsync(dateFrom, dateTo, ct);

        return new ReconcileStats(deleted, added, accountCount, legacyCount);
    }

    private string? AccountConnectionString() =>
        _configuration.GetConnectionString("DefaultConnection");

    private async Task<bool> LtAccountsDatabaseExistsAsync(CancellationToken ct)
    {
        var cs = AccountConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return false;
        try
        {
            await using var con = new SqlConnection(cs);
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("SELECT DB_ID(N'LTAccounts')", con);
            return await cmd.ExecuteScalarAsync(ct) is int id and > 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<int> DeleteExtrasBeyondLegacyCountsAsync(
        int tenantId,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken ct)
    {
        var cs = AccountConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return 0;

        const string sql = """
            SET NOCOUNT ON;
            SET XACT_ABORT ON;
            BEGIN TRAN;

            IF OBJECT_ID('tempdb..#ToDelete') IS NOT NULL DROP TABLE #ToDelete;
            CREATE TABLE #ToDelete (AppointmentId INT NOT NULL PRIMARY KEY);

            ;WITH LegacyKeys AS (
                SELECT
                    ISNULL(NULLIF(LTRIM(RTRIM(PatientNo)), N''), N'') AS PatientNo,
                    CAST(DOS AS DATE) AS DosDate,
                    ISNULL(PtTypeId, 1) AS PtTypeId,
                    COUNT(*) AS LegacyCnt
                FROM LTAccounts.dbo.vgetPatientAppointment
                WHERE DOS IS NOT NULL AND CAST(DOS AS DATE) BETWEEN @From AND @To
                GROUP BY ISNULL(NULLIF(LTRIM(RTRIM(PatientNo)), N''), N''), CAST(DOS AS DATE), ISNULL(PtTypeId, 1)
            ),
            AccountRows AS (
                SELECT
                    a.AppointmentId,
                    ROW_NUMBER() OVER (
                        PARTITION BY
                            CASE
                                WHEN ISNULL(NULLIF(LTRIM(RTRIM(p.PatientNo)), N''), N'') = N''
                                    OR NULLIF(LTRIM(RTRIM(p.PatientNo)), N'') LIKE N'LT-%'
                                    THEN N''
                                ELSE NULLIF(LTRIM(RTRIM(p.PatientNo)), N'')
                            END,
                            CAST(a.DOS AS DATE),
                            ISNULL(a.PtTypeId, 1)
                        ORDER BY CASE WHEN c.ClaimId IS NOT NULL THEN 0 ELSE 1 END, a.AppointmentId
                    ) AS Rn,
                    ISNULL(l.LegacyCnt, 0) AS LegacyCnt
                FROM dbo.tblAppointment a
                LEFT JOIN dbo.tblPatient p ON p.PatientId = a.PatientId
                LEFT JOIN dbo.tblInsPTClaims c ON c.AppointmentId = a.AppointmentId AND c.TenantId = @TenantId
                LEFT JOIN LegacyKeys l
                    ON l.PatientNo = CASE
                            WHEN ISNULL(NULLIF(LTRIM(RTRIM(p.PatientNo)), N''), N'') = N''
                                OR NULLIF(LTRIM(RTRIM(p.PatientNo)), N'') LIKE N'LT-%'
                                THEN N''
                            ELSE NULLIF(LTRIM(RTRIM(p.PatientNo)), N'')
                          END
                   AND l.DosDate = CAST(a.DOS AS DATE)
                   AND l.PtTypeId = ISNULL(a.PtTypeId, 1)
                WHERE a.TenantId = @TenantId
                  AND a.DOS IS NOT NULL
                  AND CAST(a.DOS AS DATE) BETWEEN @From AND @To
            )
            INSERT INTO #ToDelete (AppointmentId)
            SELECT AppointmentId FROM AccountRows
            WHERE LegacyCnt = 0 OR Rn > LegacyCnt;

            DECLARE @cnt INT = (SELECT COUNT(*) FROM #ToDelete);

            DELETE d FROM dbo.tblPatientApptLog d INNER JOIN #ToDelete x ON x.AppointmentId = d.ApptId;
            DELETE d FROM dbo.tblApptCodes d INNER JOIN #ToDelete x ON x.AppointmentId = d.AppointmentId;
            DELETE a FROM dbo.tblAppointment a INNER JOIN #ToDelete x ON x.AppointmentId = a.AppointmentId;

            COMMIT;
            SELECT @cnt;
            """;

        await using var con = new SqlConnection(cs);
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@TenantId", tenantId);
        cmd.Parameters.AddWithValue("@From", dateFrom.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("@To", dateTo.ToDateTime(TimeOnly.MinValue));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    private async Task<int> CountAccountAppointmentsAsync(
        int tenantId,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken ct)
    {
        var from = dateFrom.ToDateTime(TimeOnly.MinValue);
        var to = dateTo.ToDateTime(TimeOnly.MaxValue);
        return await _db.BillingAppointments.CountAsync(
            a => a.TenantId == tenantId && a.DOS != null && a.DOS >= from && a.DOS <= to, ct);
    }

    private async Task<DateOnly?> GetMaxLegacyDosDateAsync(CancellationToken ct)
    {
        var cs = AccountConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return null;

        try
        {
            await using var con = new SqlConnection(cs);
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(
                "SELECT MAX(CAST(DOS AS DATE)) FROM LTAccounts.dbo.vgetPatientAppointment WHERE DOS IS NOT NULL",
                con);
            var scalar = await cmd.ExecuteScalarAsync(ct);
            return scalar is DateTime dt ? DateOnly.FromDateTime(dt) : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<int> CountLegacyAppointmentsAsync(DateOnly dateFrom, DateOnly dateTo, CancellationToken ct)
    {
        var cs = AccountConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return 0;

        await using var con = new SqlConnection(cs);
        await con.OpenAsync(ct);
        const string sql = """
            SELECT COUNT(*)
            FROM LTAccounts.dbo.vgetPatientAppointment
            WHERE DOS IS NOT NULL AND CAST(DOS AS DATE) BETWEEN @From AND @To
            """;
        await using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@From", dateFrom.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("@To", dateTo.ToDateTime(TimeOnly.MinValue));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public sealed record ReconcileStats(int Deleted, int Backfilled, int AccountCount, int LegacyCount);
}