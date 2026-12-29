using Accounts.Data;
using Accounts.Models;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

internal static class RozWorkflowAccess
{
    internal const string Payment = "PAYMENT_ROZ";
    internal const string Receipt = "RECEIPT_ROZ";
    // Keep existing assignments and per-person PINs on their original key.
    internal const string Reverse = "PAYMENT_ROZ_REVERSE";
    internal const string ReceiptReverse = "RECEIPT_ROZ_REVERSE";

    internal static string Module(string processName) => processName switch
    {
        "Payment" => Payment,
        "Receipt" => Receipt,
        _ => throw new ArgumentOutOfRangeException(nameof(processName))
    };

    internal static string ReverseModule(string processName) => processName switch
    {
        "Payment" => Reverse,
        "Receipt" => ReceiptReverse,
        _ => throw new ArgumentOutOfRangeException(nameof(processName))
    };

    internal static string? StatusAction(string? status) => status?.Trim().ToUpperInvariant() switch
    {
        null or "" or "SETTLED" or "DELETED" => null,
        "APPROVED" or "APPROVE" => "APPROVE",
        _ => "PROCESS"
    };

    internal static IQueryable<ProcessActionAuthority> Assigned(
        ApplicationDbContext db, int tenantId, string? userId, string processName)
    {
        var module = Module(processName);
        var reverse = ReverseModule(processName);
        return from authority in db.ProcessActionAuthorities.AsNoTracking()
               join staff in db.StaffVacancies on authority.StaffId equals staff.StaffId
               join person in db.Persons on staff.PersonId equals person.PersonId
               where userId != null && userId != "" && person.IdentityUserId == userId && person.IsActive
                  && authority.TenantId == tenantId && staff.TenantId == tenantId && person.TenantId == tenantId
                  && authority.IsActive
                  && ((authority.ProcessCode == module &&
                       (authority.ActionCode == "PROCESS" || authority.ActionCode == "APPROVE" || authority.ActionCode == "SETTLE" || authority.ActionCode == "DELETE"))
                      || (authority.ProcessCode == reverse && authority.ActionCode == "UNSETTLE"))
               select authority;
    }
}
