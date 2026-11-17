using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class PayrollDisbursementService(
    ApplicationDbContext db,
    ITenantService tenant,
    IRoznamchaService roznamcha)
{
  public async Task ValidateDisbursementReadyAsync(CancellationToken ct) =>
    _ = await ResolveFromAccountAsync(ct);

    public async Task<PayrollRoznamchaPostResult> PostPayrollSalariesAsync(PayrollRun run, CancellationToken ct)
    {
        if (run.RoznamchaPostedOnUtc.HasValue)
            return new PayrollRoznamchaPostResult(0, 0, "Payroll salaries were already posted to Roznamcha.");

        var tenantId = tenant.RequiredTenantId;
        var (fromAccountId, fromCategoryId, staffCategoryId, entryStatusId) = await ResolveDisbursementContextAsync(ct);

        // Legacy LTAccount: SalaryPayToAccountAsync reads tblStaffPayRoll (approved month rows, Net, LTNO).
        var rows = await db.StaffPayRolls.AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.SalMonth == run.Month
                && x.Year == run.Year
                && x.isApproved == true
                && x.Net != null
                && x.Net != 0)
            .ToListAsync(ct);
        if (rows.Count == 0)
            return new PayrollRoznamchaPostResult(0, 0, "No approved tblStaffPayRoll rows with non-zero net pay to post.");

        var staff = await db.StaffVacancies.AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .ToListAsync(ct);

        var staffAccountsQuery = db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive);
        if (staffCategoryId.HasValue)
            staffAccountsQuery = staffAccountsQuery.Where(x => x.CategoryId == staffCategoryId.Value);
        else
            staffAccountsQuery = staffAccountsQuery.Where(x => x.IsStaff);

        var staffAccounts = await staffAccountsQuery.ToListAsync(ct);
        var personMap = staffAccounts
            .Where(x => x.PersonId.HasValue)
            .GroupBy(x => x.PersonId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Id).First());

        var transDate = new DateOnly(
            run.Year,
            run.Month,
            DateTime.DaysInMonth(run.Year, run.Month));
        var description = $"Salary Pay-{run.Month}-{run.Year}";
        var created = 0;
        var skipped = 0;

        foreach (var row in rows)
        {
            var login = row.LTNO ?? string.Empty;
            var vacancy = staff.FirstOrDefault(x => string.Equals(x.LoginId, login, StringComparison.OrdinalIgnoreCase));

            AccountsChartAccount? toAccount = null;
            if (vacancy?.PersonId != null && personMap.TryGetValue(vacancy.PersonId.Value, out var byPerson))
                toAccount = byPerson;
            else
            {
                toAccount = staffAccounts.FirstOrDefault(acc =>
                {
                    var parts = acc.AccountNumber.Split('-', StringSplitOptions.TrimEntries);
                    return parts.Length > 1 && parts[^1].Equals(login, StringComparison.OrdinalIgnoreCase);
                });
            }

            if (toAccount == null)
            {
                skipped++;
                continue;
            }

            var duplicate = await db.RoznamchaEntries.AnyAsync(x =>
                x.TenantId == tenantId
                && x.ToAccountId == toAccount.Id
                && x.TransDate == transDate
                && x.Descriptions == description
                && !x.IsDeleted, ct);
            if (duplicate)
            {
                skipped++;
                continue;
            }

            var net = row.Net ?? 0;
            var amount = Math.Abs(net);
            var isReceipt = net < 0;
            var entryTypeId = isReceipt ? 2 : 1;
            await roznamcha.CreateAsync(entryTypeId, new SaveRoznamchaEntryRequest
            {
                CategoryId = fromCategoryId,
                FromAccountId = isReceipt ? toAccount.Id : fromAccountId,
                ToAccountId = isReceipt ? fromAccountId : toAccount.Id,
                StaffId = vacancy?.StaffId,
                TransactionTypeId = 1,
                TransactionModeId = 5,
                Description = description,
                Amount = amount,
                TransactionDate = transDate,
                Remarks = $"Payroll {run.RunNumber} — {login}",
                EntryStatusId = entryStatusId,
                IsManual = false,
                IsSettled = false,
                IsShownHidden = false
            }, ct);
            created++;
        }

        run.RoznamchaBatchReference = $"PAYROLL-{run.Year:D4}{run.Month:D2}-{run.Id}";
        run.RoznamchaPostedOnUtc = DateTime.UtcNow;
        run.UpdatedOnUtc = DateTime.UtcNow;

        return new PayrollRoznamchaPostResult(created, skipped,
            created == 0
                ? "No Roznamcha entries were created. Map staff chart accounts (PersonId or LT suffix) or configure Payroll Staff Account Category."
                : $"Posted {created} salary entr{(created == 1 ? "y" : "ies")} to Roznamcha from tblStaffPayRoll. Skipped {skipped}.");
    }

    private async Task<int> ResolveFromAccountAsync(CancellationToken ct)
    {
        var (fromAccountId, _, _, _) = await ResolveDisbursementContextAsync(ct);
        return fromAccountId;
    }

    private async Task<(int FromAccountId, int FromCategoryId, int? StaffCategoryId, int EntryStatusId)> ResolveDisbursementContextAsync(CancellationToken ct)
    {
        var tenantId = tenant.RequiredTenantId;
        var settings = await db.AccountsModuleSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId, ct);

        var fromAccountId = settings?.PayrollDisbursementFromAccountId;
        if (!fromAccountId.HasValue || fromAccountId.Value <= 0)
        {
            var legacy = await db.AccountsChartAccounts.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.AccountName == "Pay Roll")
                .OrderBy(x => x.Id)
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync(ct);
            fromAccountId = legacy;
        }

        if (!fromAccountId.HasValue || fromAccountId.Value <= 0)
            throw new InvalidOperationException(
                "Configure Payroll Disbursement From Account in Accounts settings, or ensure a 'Pay Roll' chart account exists.");

        var fromAccount = await db.AccountsChartAccounts.AsNoTracking()
            .SingleAsync(x => x.TenantId == tenantId && x.Id == fromAccountId.Value, ct);

        var staffCategoryId = settings?.PayrollStaffAccountCategoryId;
        var entryStatusId = settings?.PayrollEntryStatusId ?? 18;
        return (fromAccount.Id, fromAccount.CategoryId ?? 0, staffCategoryId, entryStatusId);
    }
}

public sealed record PayrollRoznamchaPostResult(int Created, int Skipped, string Message);
