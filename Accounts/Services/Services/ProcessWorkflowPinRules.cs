namespace Accounts.Services.Services;

public static class ProcessWorkflowPinRules
{
    public static bool RequiresPin(string processCode, string actionCode) =>
        (processCode == "PAYROLL" && actionCode is "APPROVE" or "PAY") ||
        (processCode == "DEDUCTION" && actionCode == "APPROVE") ||
        (processCode == "ASSESSMENT" && actionCode == "PAY") ||
        (processCode == "PAYMENT_ROZ_REVERSE" && actionCode == "UNSETTLE");

    public static bool PayrollRequiresPin(string actionCode) =>
        actionCode is "APPROVE" or "PAY";
}
