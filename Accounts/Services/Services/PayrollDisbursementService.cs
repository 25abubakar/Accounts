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
    public async Task<PayrollRoznamchaPostResult> PostPayrollSalariesAsync(PayrollRun run, CancellationToken ct)
    {
        if (run.RoznamchaPostedOnUtc.HasValue)
            return new PayrollRoznamchaPostResult(0, 0, "Payroll salaries were already posted to Roznamcha.");

        var tenantId = tenant.RequiredTenantId;
        var settings = await db.AccountsModuleSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId, ct);
        var fromAccountId = settings?.PayrollDisbursementFromAccountId ?? settings?.DefaultFromAccountId;
        if (fromAccountId is null or <= 0)
            throw new InvalidOperationException(
                "Configure Payroll Disbursement From Account (or Default From Account) in Accounts module settings before paying payroll.");

        var staffCategoryId = settings?.PayrollStaffAccountCategoryId;
        var lines = await db.PayrollLines.AsNoTracking()
            .Where(x => x.PayrollRunId == run.Id && x.TenantId == tenantId && x.NetPay != 0)
            .ToListAsync(ct);
        if (lines.Count == 0)
            return new PayrollRoznamchaPostResult(0, 0, "No non-zero net pay lines to post.");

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

        var employeeMap = lines
            .Where(x => !string.IsNullOrWhiteSpace(x.EmployeeNumber))
            .GroupBy(x => x.EmployeeNumber.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var transDate = run.PayDate;
        var description = $"Salary Pay-{run.Month}-{run.Year}";
        var entryStatusId = settings?.PayrollEntryStatusId;
        var created = 0;
        var skipped = 0;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var line in lines)
        {
            AccountsChartAccount? toAccount = null;
            if (personMap.TryGetValue(line.PersonId, out var byPerson))
                toAccount = byPerson;
            else if (employeeMap.TryGetValue(line.EmployeeNumber, out var match))
            {
                toAccount = staffAccounts.FirstOrDefault(acc =>
                {
                    var parts = acc.AccountNumber.Split('-', StringSplitOptions.TrimEntries);
                    return parts.Length > 1 && parts[^1].Equals(match.EmployeeNumber, StringComparison.OrdinalIgnoreCase);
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

            var amount = Math.Abs(line.NetPay);
            var isReceipt = line.NetPay < 0;
            var entryTypeId = isReceipt ? 2 : 1;
            await roznamcha.CreateAsync(entryTypeId, new SaveRoznamchaEntryRequest
            {
                CategoryId = toAccount.CategoryId,
                FromAccountId = isReceipt ? toAccount.Id : fromAccountId.Value,
                ToAccountId = isReceipt ? fromAccountId.Value : toAccount.Id,
                StaffId = line.StaffId,
                TransactionTypeId = entryTypeId,
                Description = description,
                Amount = amount,
                TransactionDate = transDate,
                Remarks = $"Payroll {run.RunNumber} — {line.FullName}",
                EntryStatusId = entryStatusId,
                IsManual = false,
                IsSettled = false
            }, ct);
            created++;
        }

        run.RoznamchaBatchReference = $"PAYROLL-{run.Year:D4}{run.Month:D2}-{run.Id}";
        run.RoznamchaPostedOnUtc = DateTime.UtcNow;
        run.UpdatedOnUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new PayrollRoznamchaPostResult(created, skipped,
            created == 0
                ? "No Roznamcha entries were created. Map staff chart accounts (PersonId or LT suffix) or configure Payroll Staff Account Category."
                : $"Posted {created} salary entr{(created == 1 ? "y" : "ies")} to Roznamcha. Skipped {skipped}.");
    }
}

public sealed record PayrollRoznamchaPostResult(int Created, int Skipped, string Message);
