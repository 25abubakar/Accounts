using Accounts.Data;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>
/// Authoritative payroll register (legacy <c>tblStaffPayRoll</c>). Workflow header remains <see cref="PayrollRun"/>.
/// <see cref="PayrollLine"/> rows are calculation mirrors only; API/pay reads this service.
/// </summary>
public sealed class PayrollStaffPayRollService(ApplicationDbContext db, ITenantService tenant)
{
    public Task<IReadOnlyList<PayrollLine>> MapWorkspaceLinesAsync(PayrollRun run, CancellationToken ct = default)
        => MapWorkspaceLinesAsync(run.Year, run.Month, run, ct);

    public async Task<IReadOnlyList<PayrollLine>> MapWorkspaceLinesAsync(
        int year,
        int month,
        PayrollRun? run,
        CancellationToken ct = default)
    {
        var tenantId = tenant.RequiredTenantId;
        var rows = await db.StaffPayRolls.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SalMonth == month && x.Year == year)
            .OrderBy(x => x.LTNO)
            .ToListAsync(ct);
        if (rows.Count == 0)
            return Array.Empty<PayrollLine>();

        var displayRun = run ?? new PayrollRun
        {
            Year = year,
            Month = month,
            Status = "Draft",
            RunNumber = $"PayRoll-{month}-{year}"
        };

        var employeeNumbers = rows.Select(x => x.LTNO ?? string.Empty).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var staff = await db.StaffVacancies.AsNoTracking()
            .Include(x => x.Person)
            .Where(x => x.TenantId == tenantId && employeeNumbers.Contains(x.LoginId))
            .ToListAsync(ct);
        var directory = await db.StaffDirectoryRows.AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .ToListAsync(ct);
        var lineMirror = run == null
            ? new Dictionary<string, PayrollLine>(StringComparer.OrdinalIgnoreCase)
            : await db.PayrollLines.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.PayrollRunId == run.Id)
                .ToDictionaryAsync(x => x.EmployeeNumber, x => x, StringComparer.OrdinalIgnoreCase, ct);

        var result = new List<PayrollLine>(rows.Count);
        foreach (var row in rows)
        {
            var login = row.LTNO ?? string.Empty;
            var vacancy = staff.FirstOrDefault(x => string.Equals(x.LoginId, login, StringComparison.OrdinalIgnoreCase));
            var dir = vacancy != null
                ? directory.FirstOrDefault(x => x.StaffId == vacancy.StaffId)
                : null;
            lineMirror.TryGetValue(login, out var mirror);

            result.Add(MapRow(displayRun, tenantId, row, vacancy, dir, mirror));
        }

        return result;
    }

    public async Task<StaffPayRoll?> FindRegisterRowAsync(int id, int month, int year, CancellationToken ct = default)
    {
        var tenantId = tenant.RequiredTenantId;
        return await db.StaffPayRolls.SingleOrDefaultAsync(x =>
            x.TenantId == tenantId && x.Id == id && x.SalMonth == month && x.Year == year, ct);
    }

    public async Task<IReadOnlyList<StaffPayRoll>> GetApprovedMonthAsync(int month, int year, CancellationToken ct = default)
    {
        var tenantId = tenant.RequiredTenantId;
        return await db.StaffPayRolls.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SalMonth == month && x.Year == year && x.isApproved == true)
            .ToListAsync(ct);
    }

    private static PayrollLine MapRow(
        PayrollRun run,
        int tenantId,
        StaffPayRoll row,
        StaffVacancy? vacancy,
        StaffDirectoryRow? dir,
        PayrollLine? mirror)
    {
        var login = row.LTNO ?? string.Empty;
        var allowance =
            (row.Appt ?? 0) + (row.Med ?? 0) + (row.Night ?? 0) + (row.Tel ?? 0) + (row.Tpt ?? 0);

        return new PayrollLine
        {
            Id = row.Id,
            TenantId = tenantId,
            OrganizationId = run.OrganizationId,
            PayrollRunId = run.Id,
            PersonId = vacancy?.PersonId ?? mirror?.PersonId ?? Guid.Empty,
            StaffId = vacancy?.StaffId ?? mirror?.StaffId,
            EmployeeNumber = login,
            FullName = vacancy?.Person?.FullName ?? mirror?.FullName ?? login,
            Designation = dir?.Designation ?? mirror?.Designation,
            Department = dir?.Department ?? mirror?.Department,
            DateOfJoining = mirror?.DateOfJoining,
            ScaleDate = mirror?.ScaleDate,
            Scale = row.Scale ?? mirror?.Scale,
            ContractType = mirror?.ContractType,
            ContractId = mirror?.ContractId ?? row.ScaleId,
            Month = row.SalMonth ?? run.Month,
            Year = row.Year ?? run.Year,
            ScaleBasicSalary = row.BasicSal ?? 0,
            IncrementSalary = row.IncSal ?? 0,
            MaxSalary = row.MaxSal ?? 0,
            CurrentPay = row.currentPay ?? 0,
            ScaleIncrementCount = row.Total_Increment ?? 0,
            BasicSalary = row.currentPay ?? row.BasicSal ?? mirror?.BasicSalary ?? 0,
            MonthlyAdjustmentAmount = row.Adjust_Amt ?? 0,
            LoanAmount = row.LoanAmt ?? 0,
            GeneralAllowanceAmount = mirror?.GeneralAllowanceAmount ?? 0,
            ApptAllowanceAmount = row.Appt ?? 0,
            ShiftAllowanceAmount = mirror?.ShiftAllowanceAmount ?? 0,
            MedicalAllowanceAmount = row.Med ?? 0,
            NightAllowanceAmount = row.Night ?? mirror?.NightAllowanceAmount ?? 0,
            TelephoneAllowanceAmount = row.Tel ?? 0,
            TransportAllowanceAmount = row.Tpt ?? 0,
            AllowanceAmount = allowance,
            PeriodAdjustmentAmount = row.PrdAdjustment,
            PeriodAdjustmentRemarks = row.PrdRemarks,
            BonusAmount = row.Bonus ?? 0,
            AttendanceDeduction = row.Deduction ?? 0,
            AttendanceAdjustment = row.Db_CrAmt ?? mirror?.AttendanceAdjustment ?? 0,
            IsAttendanceAdjustmentApproved = mirror?.IsAttendanceAdjustmentApproved ?? false,
            AttendanceAdjustmentRemarks = mirror?.AttendanceAdjustmentRemarks,
            TaxableIncome = row.TaxAbleIncome ?? 0,
            TaxAmount = row.Tax ?? 0,
            EmployeeEobiAmount = row.EOBI ?? 0,
            GrossPay = row.Gross ?? 0,
            NetPay = row.Net ?? 0,
            TotalDeduction = Math.Max(0, (row.Gross ?? 0) - (row.Net ?? 0)),
            IsPending = row.isPending ?? false,
            IsApproved = row.isApproved ?? false,
            IsPaid = run.Status.Equals("Finalized", StringComparison.OrdinalIgnoreCase),
            Remarks = row.Remarks,
            EmployerBenefitAmount = mirror?.EmployerBenefitAmount ?? 0,
            StaffBenefitDeduction = mirror?.StaffBenefitDeduction ?? 0,
            AssessmentAmount = row.Proficiency ?? mirror?.AssessmentAmount ?? 0,
            OvertimeAmount = mirror?.OvertimeAmount ?? 0,
            OtherDeduction = mirror?.OtherDeduction ?? 0,
            UseSourceSnapshot = mirror?.UseSourceSnapshot ?? false,
            SourceSnapshotJson = mirror?.SourceSnapshotJson,
            CreatedOnUtc = row.CreatedDate ?? mirror?.CreatedOnUtc ?? DateTime.UtcNow,
            UpdatedOnUtc = row.UpdatedDate ?? mirror?.UpdatedOnUtc
        };
    }
}
