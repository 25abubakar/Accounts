using Accounts.Data;
using Accounts.Models;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public static class ProcessWorkflowPinRules
{
    public static readonly (string ProcessCode, string ActionCode)[] Actions =
    [
        ("PAYROLL", "CREATE"), ("PAYROLL", "VERIFY"), ("PAYROLL", "APPROVE"), ("PAYROLL", "PAY"),
        ("DEDUCTION", "APPROVE"),
        ("ASSESSMENT", "PAY"),
        ("PAYMENT_ROZ", "PROCESS"), ("PAYMENT_ROZ", "APPROVE"), ("PAYMENT_ROZ", "SETTLE"), ("PAYMENT_ROZ", "DELETE"),
        ("RECEIPT_ROZ", "PROCESS"), ("RECEIPT_ROZ", "APPROVE"), ("RECEIPT_ROZ", "SETTLE"), ("RECEIPT_ROZ", "DELETE"),
        ("PAYMENT_ROZ_REVERSE", "UNSETTLE"),
        ("RECEIPT_ROZ_REVERSE", "UNSETTLE")
    ];

    public static bool RequiresPin(string processCode, string actionCode) =>
        (processCode == "PAYROLL" && actionCode is "APPROVE" or "PAY") ||
        (processCode == "DEDUCTION" && actionCode == "APPROVE") ||
        (processCode == "ASSESSMENT" && actionCode == "PAY") ||
        ((processCode == "PAYMENT_ROZ_REVERSE" || processCode == "RECEIPT_ROZ_REVERSE") && actionCode == "UNSETTLE") ||
        ((processCode == "PAYMENT_ROZ" || processCode == "RECEIPT_ROZ") && actionCode == "DELETE");

    public static bool PayrollRequiresPin(string actionCode) =>
        actionCode is "APPROVE" or "PAY";

    public static string RozProcessCode(string processName) =>
        processName == "Receipt" ? "RECEIPT_ROZ" : "PAYMENT_ROZ";

    public static async Task<bool> IsRequiredAsync(
        ApplicationDbContext db, int tenantId, string processCode, string actionCode, CancellationToken ct)
    {
        var stored = await db.WorkflowPinPolicies.AsNoTracking()
            .Where(row => row.TenantId == tenantId && row.ProcessCode == processCode && row.ActionCode == actionCode)
            .Select(row => (bool?)row.Required)
            .FirstOrDefaultAsync(ct);
        return stored ?? RequiresPin(processCode, actionCode);
    }

    public static async Task<IReadOnlyList<WorkflowPinPolicyRow>> ListAsync(
        ApplicationDbContext db, int tenantId, CancellationToken ct)
    {
        var stored = await db.WorkflowPinPolicies.AsNoTracking()
            .Where(row => row.TenantId == tenantId)
            .ToDictionaryAsync(row => (row.ProcessCode, row.ActionCode), row => row.Required, ct);
        return Actions.Select(action => new WorkflowPinPolicyRow(
            action.ProcessCode,
            action.ActionCode,
            stored.TryGetValue(action, out var required) ? required : RequiresPin(action.ProcessCode, action.ActionCode)))
            .ToList();
    }

    public static async Task<WorkflowPinCheck> CheckAsync(
        ApplicationDbContext db,
        int tenantId,
        string? userId,
        string processCode,
        string actionCode,
        string? pinCode,
        string label,
        CancellationToken ct)
    {
        if (!await IsRequiredAsync(db, tenantId, processCode, actionCode, ct))
            return WorkflowPinCheck.Pass;

        if (string.IsNullOrWhiteSpace(userId))
            return new(false, 403, "Sign in again before using this protected action.");

        var staffId = await db.Persons.AsNoTracking()
            .Where(person => person.IdentityUserId == userId && person.Staff != null)
            .Select(person => (Guid?)person.Staff!.StaffId)
            .FirstOrDefaultAsync(ct);
        var authority = staffId.HasValue
            ? await db.ProcessActionAuthorities.AsNoTracking().SingleOrDefaultAsync(row =>
                row.TenantId == tenantId && row.ProcessCode == processCode && row.ActionCode == actionCode &&
                row.StaffId == staffId.Value && row.IsActive, ct)
            : null;
        if (authority == null)
            return new(false, 403, $"{label} is not assigned to you in Workflow Authorities.");
        if (string.IsNullOrWhiteSpace(authority.PinHash))
            return new(false, 409, $"Configure your {label} PIN in Workflow Authorities before continuing.");
        return ProcessAuthorityPinHasher.Verify(pinCode?.Trim() ?? string.Empty, authority.PinHash)
            ? WorkflowPinCheck.Pass
            : new(false, 400, $"Invalid {label} security PIN.");
    }
}

public readonly record struct WorkflowPinPolicyRow(string ProcessCode, string ActionCode, bool Required);

public readonly record struct WorkflowPinCheck(bool Allowed, int StatusCode, string? Message)
{
    public static WorkflowPinCheck Pass { get; } = new(true, 200, null);
}
