using System.Globalization;
using Accounts.DTOs;
using Accounts.Models;

namespace Accounts.Services.Services;

/// <summary>
/// Daily attendance PD/PH parity with legacy HR (tblServiceInfo rates on PersonHrProfiles).
/// </summary>
internal static class AttendanceLegacyPayRates
{
    private const int DefaultSalaryDivisorDays = 26;

    public static int ParseWorkingDays(string? workingDays)
    {
        if (string.IsNullOrWhiteSpace(workingDays))
            return DefaultSalaryDivisorDays;

        if (decimal.TryParse(workingDays.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) &&
            parsed > 0)
            return (int)Math.Floor(parsed);

        return DefaultSalaryDivisorDays;
    }

  public static (decimal PerDay, decimal PerHour) ResolveDailyRates(
        DailyAttendanceRowDto row,
        AttendanceDeductionReportRow monthlyRate,
        decimal? accountsPerDay,
        decimal? postingPerDay,
        decimal? accountsPerHour,
        decimal? postingPerHour,
        decimal? currentPay,
        decimal? basicSalary,
        string? workingDays)
    {
        var profileDay = CoalescePositive(accountsPerDay, postingPerDay);
        var profileHour = CoalescePositive(accountsPerHour, postingPerHour);
        var salary = CoalescePositive(currentPay, basicSalary);
        var divisorDays = ParseWorkingDays(workingDays);

        var perDay = profileDay;
        if (perDay <= 0 && salary > 0)
            perDay = decimal.Round(salary / divisorDays, 2, MidpointRounding.AwayFromZero);
        if (perDay <= 0)
            perDay = Math.Max(0m, monthlyRate.PerDay);

        decimal perHour;
        if (profileHour > 0)
            perHour = profileHour;
        else if (perDay > 0 && row.RequiredMinutes > 0)
            perHour = decimal.Round(perDay / (row.RequiredMinutes / 60m), 2, MidpointRounding.AwayFromZero);
        else
            perHour = Math.Max(0m, monthlyRate.PerHour);

        return (Math.Max(0m, perDay), Math.Max(0m, perHour));
    }

    private static decimal CoalescePositive(decimal? primary, decimal? secondary)
    {
        if (primary is > 0) return primary.Value;
        if (secondary is > 0) return secondary.Value;
        return 0m;
    }
}