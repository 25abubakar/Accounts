using Accounts.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Controllers;

[ApiController]
[Route("api/dashboard")]
[Authorize]
[Produces("application/json")]
public sealed class DashboardController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public DashboardController(ApplicationDbContext db) => _db = db;

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(CancellationToken cancellationToken)
    {
        if (User.IsInRole("SuperAdmin"))
            return Ok(EmptySummary());

        try
        {
            var vacancies = _db.Vacancies.AsNoTracking();
            var totalSeats = await vacancies.CountAsync(cancellationToken);
            var filledSeats = await vacancies.CountAsync(vacancy => vacancy.IsFilled, cancellationToken);
            var staffCount = await _db.StaffVacancies.AsNoTracking()
                .CountAsync(cancellationToken);

            var topRoles = await _db.Vacancies.AsNoTracking()
                .GroupBy(vacancy => vacancy.DesignationNav != null
                    ? vacancy.DesignationNav.Name
                    : vacancy.JobTitle)
                .Select(group => new { name = group.Key ?? "Unassigned", count = group.Count() })
                .OrderByDescending(item => item.count)
                .ThenBy(item => item.name)
                .Take(6)
                .ToListAsync(cancellationToken);

            var topCountries = await _db.Vacancies.AsNoTracking()
                .Where(vacancy => vacancy.IsFilled)
                .GroupBy(vacancy => vacancy.Organization != null &&
                                    vacancy.Organization.Parent != null &&
                                    vacancy.Organization.Parent.Parent != null
                    ? vacancy.Organization.Parent.Parent.Name
                    : "Unknown")
                .Select(group => new { name = group.Key, count = group.Count() })
                .OrderByDescending(item => item.count)
                .ThenBy(item => item.name)
                .Take(5)
                .ToListAsync(cancellationToken);

            var today = GetPakistanToday();
            var trendStart = today.AddDays(-6);
            var trendDates = Enumerable.Range(0, 7)
                .Select(offset => trendStart.AddDays(offset))
                .ToArray();

            var trendEndExclusive = today.AddDays(1);
            var vacancyTrendSource = await _db.Vacancies.AsNoTracking()
                .Where(vacancy => vacancy.CreatedDate < trendEndExclusive)
                .Select(vacancy => new VacancyTrendRow(
                    vacancy.CreatedDate,
                    vacancy.IsFilled,
                    vacancy.Staff != null && vacancy.Staff.Person != null
                        ? vacancy.Staff.Person.CreatedDate
                        : (DateTime?)null))
                .ToListAsync(cancellationToken);

            var trend = trendDates.Select(date =>
            {
                var totalForDate = vacancyTrendSource.Count(vacancy => vacancy.CreatedOn.Date <= date);
                var filledForDate = vacancyTrendSource.Count(vacancy =>
                    vacancy.IsFilled &&
                    (vacancy.PersonCreatedOn is null || vacancy.PersonCreatedOn.Value.Date <= date));

                return new
                {
                    date = date.ToString("yyyy-MM-dd"),
                    label = date.ToString("dd MMM"),
                    totalSeats = totalForDate,
                    filledSeats = filledForDate,
                    vacantSeats = Math.Max(0, totalForDate - filledForDate)
                };
            }).ToArray();

            var vacantSeats = totalSeats - filledSeats;
            return Ok(new
            {
                staffCount,
                totalSeats,
                filledSeats,
                vacantSeats,
                fillRate = totalSeats == 0
                    ? 0
                    : (int)Math.Round(filledSeats * 100d / totalSeats),
                trend,
                topCountries,
                topRoles
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Navigation/teardown or debugger pause — return an empty summary instead of faulting login.
            return Ok(EmptySummary());
        }
    }

    private sealed record VacancyTrendRow(DateTime CreatedOn, bool IsFilled, DateTime? PersonCreatedOn);

    private static object EmptySummary() => new
    {
        staffCount = 0,
        totalSeats = 0,
        filledSeats = 0,
        vacantSeats = 0,
        fillRate = 0,
        trend = Array.Empty<object>(),
        topCountries = Array.Empty<object>(),
        topRoles = Array.Empty<object>()
    };

    private static DateTime GetPakistanToday()
    {
        var zone = FindPakistanTimeZone();
        return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date;
    }

    private static TimeZoneInfo FindPakistanTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Pakistan Standard Time"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Karachi"); }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Karachi"); }
    }
}