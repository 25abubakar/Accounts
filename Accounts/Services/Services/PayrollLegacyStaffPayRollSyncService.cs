using System.Data;
using Accounts.Data;
using Accounts.Services.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>
/// Upserts legacy <c>tblStaffPayRoll</c> from calculated PayrollLines on generate/edit; mirrors amounts back to lines when legacy rows exist.
/// </summary>
public sealed class PayrollLegacyStaffPayRollSyncService(ApplicationDbContext db, ITenantService tenant)
{
    public async Task SyncRunAsync(long payrollRunId, CancellationToken cancellationToken = default)
    {
        if (payrollRunId <= 0)
            return;

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                EXEC dbo.usp_Payroll_SyncLegacyStaffPayRoll
                    @TenantId,
                    @PayrollRunId
                """,
                [
                    new SqlParameter("@TenantId", tenant.RequiredTenantId),
                    new SqlParameter("@PayrollRunId", payrollRunId)
                ],
                cancellationToken);

            await db.Database.ExecuteSqlRawAsync(
                """
                EXEC dbo.usp_Payroll_MirrorStaffPayRollToLines
                    @TenantId,
                    @PayrollRunId
                """,
                [
                    new SqlParameter("@TenantId", tenant.RequiredTenantId),
                    new SqlParameter("@PayrollRunId", payrollRunId)
                ],
                cancellationToken);
        }
        catch (SqlException ex) when (ex.Number == 2812)
        {
            throw new InvalidOperationException(
                "Legacy payroll sync procedure is not installed. Apply pending database migrations.",
                ex);
        }
    }

    public async Task ClearDraftMonthAsync(int month, int year, CancellationToken cancellationToken = default)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                EXEC dbo.usp_Payroll_ClearLegacyStaffPayRoll
                    @TenantId,
                    @SalMonth,
                    @SalYear
                """,
                [
                    new SqlParameter("@TenantId", tenant.RequiredTenantId),
                    new SqlParameter("@SalMonth", month),
                    new SqlParameter("@SalYear", year)
                ],
                cancellationToken);
        }
        catch (SqlException ex) when (ex.Number is 51020)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
        catch (SqlException ex) when (ex.Number == 2812)
        {
            throw new InvalidOperationException(
                "Legacy payroll clear procedure is not installed. Apply pending database migrations.",
                ex);
        }
    }
}
