using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Models.SpListRows;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Accounts.Services.Services;

public sealed partial class AttendanceService : IAttendanceService
{
    private sealed record AttendanceHrRateSource(
        decimal? AccountsPerDay,
        decimal? PostingPerDay,
        decimal? AccountsPerHour,
        decimal? PostingPerHour,
        decimal? CurrentPay,
        decimal? BasicSalary);
    private const string TimingHolidayTypeLookupCode = "TIMING_HOLIDAY_TYPE";
    private const string AttendanceStatusProcessName = "Attendance";
    private const string AttendanceDisplayStatusProcessName = "Attendance Display Status";
    private const string CheckInOutAttendanceTypeCode = "CHECK_IN_OUT";
    private const string LegacyCheckInOutAttendanceTypeCode = "CHECK";
    private const string HolidayCode = "HOLIDAY";
    private const string WorkingDayCode = "WORKING_DAY";
    private const string DayOffCode = "DAY_OFF";
    private static readonly TimeSpan CurrentDayReadFreshnessWindow = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CurrentPeriodRateCacheDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HistoricalPeriodRateCacheDuration = TimeSpan.FromMinutes(10);
    private readonly ApplicationDbContext _db;
    private readonly AttendanceFinalizationService _finalization;
    private readonly IMemoryCache _cache;
    private readonly RbacService _rbac;
    private readonly PayrollGrossSalaryResolver _grossSalary;
    private readonly TimeProvider _timeProvider;

    public AttendanceService(
        ApplicationDbContext db,
        AttendanceFinalizationService finalization,
        IMemoryCache cache,
        RbacService rbac,
        PayrollGrossSalaryResolver grossSalary,
        TimeProvider? timeProvider = null)
    {
        _db = db;
        _finalization = finalization;
        _cache = cache;
        _rbac = rbac;
        _grossSalary = grossSalary;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<MyAttendanceTodayDto> GetTodayAsync(string identityUserId, CancellationToken cancellationToken = default)
    {
        await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
        var (person, localDate) = await ResolvePersonAsync(identityUserId, cancellationToken);
        var attendanceRule = await ResolveAttendanceRuleAsync(person, cancellationToken);
        var localNow = PortalNow(person);
        // Portal reads must not run the legacy tenant-wide evaluator or require
        // AttendancePolicies. Resolve only this person's mapped approved rule.
        var records = await _db.AttendanceRecords.AsNoTracking()
            .Include(x => x.AttendanceEntryType)
            .Include(x => x.AttendanceWorkMode)
            .Include(x => x.CanonicalStatus)
            .Include(x => x.PlatformActionStatus).ThenInclude(x => x!.Status)
            .Include(x => x.AttendanceStatus).ThenInclude(x => x!.Status)
            .Where(x =>
                x.TenantId == person.TenantId && x.PersonId == person.PersonId &&
                (x.AttendanceDate == localDate ||
                 (x.AttendanceDate == localDate.AddDays(-1) && x.CheckInUtc != null && x.CheckOutUtc == null)))
            .OrderByDescending(x => x.AttendanceDate)
            .ToListAsync(cancellationToken);

        var record = records.FirstOrDefault(x => x.AttendanceDate == localDate);
        var previousOpenRecord = records.FirstOrDefault(x =>
            x.AttendanceDate == localDate.AddDays(-1) &&
            x.CheckInUtc.HasValue &&
            !x.CheckOutUtc.HasValue);
        if (previousOpenRecord != null)
        {
            var previousTiming = await ResolveEffectiveTimingAsync(
                person, previousOpenRecord.AttendanceDate, attendanceRule, cancellationToken);
            var checkoutExpiryMinutes = attendanceRule?.MissingCheckoutAfterShiftEndMinutes
                ?? 0;

            // Previous-date attendance is carried only while an overnight
            // checkout window is still active. Once expired, it must not
            // block the next business date's fresh check-in.
            if (!IsMissingCheckoutExpired(
                    previousOpenRecord.AttendanceDate,
                    previousTiming,
                    attendanceRule,
                    person,
                    localNow,
                    checkoutExpiryMinutes))
                record = previousOpenRecord;
        }

        var effectiveDate = record?.AttendanceDate ?? localDate;
        var timing = await ResolveEffectiveTimingAsync(person, effectiveDate, attendanceRule, cancellationToken);
        return Map(person, record, localNow, timing, attendanceRule);
    }

    public async Task<MyAttendanceTodayDto> CheckInAsync(string identityUserId, int? workModeId = null, CancellationToken cancellationToken = default)
    {
        await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
        var (person, localDate) = await ResolvePersonAsync(identityUserId, cancellationToken);
        var attendanceRule = RequireApprovedPortalRule(await ResolveAttendanceRuleAsync(person, cancellationToken));
        EnsurePortalCheckInAllowed(attendanceRule);

        var localNow = PortalNow(person);
        var beforeCheckInMinutes = attendanceRule.BeforeCheckInMinutes!.Value;
        var absentAfterShiftStartMinutes = attendanceRule.AbsentAfterShiftStartMinutes!.Value;
        var checkInContext = await ResolveCheckInContextAsync(
            person, attendanceRule, localDate, localNow, beforeCheckInMinutes,
            absentAfterShiftStartMinutes, cancellationToken);
        var effectiveDate = checkInContext.AttendanceDate;
        var timing = checkInContext.Timing;
        var shiftWindow = checkInContext.ShiftWindow;
        if (!timing.IsOn && !attendanceRule.IsOpenAttendance)
            throw new InvalidOperationException($"Timing Chart marks {effectiveDate:dd MMM yyyy} as {timing.HolidayType}; check-in is disabled.");
        if (!attendanceRule.IsOpenAttendance && localNow < shiftWindow.Start.AddMinutes(-beforeCheckInMinutes))
            throw new InvalidOperationException($"You cannot check in before {shiftWindow.Start.AddMinutes(-beforeCheckInMinutes):dd MMM yyyy HH:mm}. Your shift starts at {shiftWindow.Start:dd MMM yyyy HH:mm}.");
        if (!attendanceRule.IsOpenAttendance && localNow > shiftWindow.Start.AddMinutes(absentAfterShiftStartMinutes))
            throw new InvalidOperationException($"The {absentAfterShiftStartMinutes}-minute check-in window has expired and attendance is marked absent.");
        var record = await _db.AttendanceRecords.FirstOrDefaultAsync(x => x.TenantId == person.TenantId && x.PersonId == person.PersonId && x.AttendanceDate == effectiveDate, cancellationToken);
        if (record?.CheckInUtc is not null) throw new InvalidOperationException("You have already checked in today.");
        if (record?.CheckOutUtc is not null) throw new InvalidOperationException("Attendance is already closed for this date.");
        var workMode = attendanceRule.EntryTypeCode == "REMOTE"
            ? await _db.AttendanceWorkModes.FirstOrDefaultAsync(x => x.Code == "REMOTE" && x.IsActive, cancellationToken)
            : workModeId.HasValue
                ? await _db.AttendanceWorkModes.FirstOrDefaultAsync(x => x.Id == workModeId.Value && x.IsActive, cancellationToken)
                : await _db.AttendanceWorkModes.FirstOrDefaultAsync(x => x.Code == "ONSITE" && x.IsActive, cancellationToken);
        if (workMode == null) throw new InvalidOperationException("Select a valid active work mode.");
        record ??= new AttendanceRecord { TenantId = person.TenantId, PersonId = person.PersonId, AttendanceDate = effectiveDate, CreatedDate = _timeProvider.GetUtcNow().UtcDateTime };
        record.AttendanceEntryTypeId = attendanceRule.AttendanceEntryTypeId;
        record.AttendanceWorkMode = workMode;
        record.CheckInUtc = localNow;
        await ApplyPortalStatusAsync(record, timing, attendanceRule, cancellationToken);
        record.ModifiedDate = _timeProvider.GetUtcNow().UtcDateTime;
        if (record.Id == 0) _db.AttendanceRecords.Add(record);
        await _db.SaveChangesAsync(cancellationToken);
        await RefreshPortalAttendanceAsync(person, effectiveDate, cancellationToken);
        return Map(person, record, localNow, timing, attendanceRule);
    }

    public async Task<MyAttendanceTodayDto> ToggleBreakAsync(string identityUserId, CancellationToken cancellationToken = default)
    {
        await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
        var (person, localDate) = await ResolvePersonAsync(identityUserId, cancellationToken);
        var attendanceRule = RequireApprovedPortalRule(await ResolveAttendanceRuleAsync(person, cancellationToken));
        EnsurePortalCheckInAllowed(attendanceRule);
        var record = await _db.AttendanceRecords.Include(x => x.CanonicalStatus).Include(x => x.AttendanceEntryType).Include(x => x.AttendanceWorkMode)
            .Where(x =>
                x.TenantId == person.TenantId && x.PersonId == person.PersonId &&
                x.CheckInUtc != null &&
                x.AttendanceDate >= localDate.AddDays(-1) &&
                x.AttendanceDate <= localDate)
            .OrderByDescending(x => x.AttendanceDate)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Check in before starting a break.");
        var timing = await ResolveEffectiveTimingAsync(person, record.AttendanceDate, attendanceRule, cancellationToken);
        if (record.CheckOutUtc.HasValue) throw new InvalidOperationException("Attendance is already closed for today.");
        var now = PortalNow(person);
        var checkoutExpiryMinutes = attendanceRule.MissingCheckoutAfterShiftEndMinutes!.Value;
        if (IsMissingCheckoutExpired(record.AttendanceDate, timing, attendanceRule, person, now, checkoutExpiryMinutes))
        {
            if (record.BreakStartedUtc.HasValue)
            {
                record.TotalBreakMinutes += Math.Max(0, (int)Math.Floor((now - record.BreakStartedUtc.Value).TotalMinutes));
                record.BreakStartedUtc = null;
            }

            await ApplyPortalStatusAsync(record, timing, attendanceRule, cancellationToken, expired: true);
            record.ModifiedDate = _timeProvider.GetUtcNow().UtcDateTime;
            await _db.SaveChangesAsync(cancellationToken);
            await RefreshPortalAttendanceAsync(person, record.AttendanceDate, cancellationToken);
            return await GetTodayAsync(identityUserId, cancellationToken);
        }

        if (record.BreakStartedUtc.HasValue)
        {
            record.TotalBreakMinutes += Math.Max(0, (int)Math.Floor((now - record.BreakStartedUtc.Value).TotalMinutes));
            record.BreakStartedUtc = null;
        }
        else record.BreakStartedUtc = now;
        record.ModifiedDate = _timeProvider.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(cancellationToken);
        return Map(person, record, now, timing, attendanceRule);
    }

    public async Task<MyAttendanceTodayDto> CheckOutAsync(string identityUserId, CancellationToken cancellationToken = default)
    {
        await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
        var (person, localDate) = await ResolvePersonAsync(identityUserId, cancellationToken);
        var attendanceRule = RequireApprovedPortalRule(await ResolveAttendanceRuleAsync(person, cancellationToken));
        EnsurePortalCheckInAllowed(attendanceRule);
        var record = await _db.AttendanceRecords.Include(x => x.CanonicalStatus).Include(x => x.AttendanceEntryType).Include(x => x.AttendanceWorkMode)
            .Where(x =>
                x.TenantId == person.TenantId && x.PersonId == person.PersonId &&
                x.CheckInUtc != null &&
                x.AttendanceDate >= localDate.AddDays(-1) &&
                x.AttendanceDate <= localDate)
            .OrderByDescending(x => x.AttendanceDate)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Check in before checking out.");
        var timing = await ResolveEffectiveTimingAsync(person, record.AttendanceDate, attendanceRule, cancellationToken);
        if (record.CheckOutUtc.HasValue) throw new InvalidOperationException("You have already checked out today.");
        var now = PortalNow(person);
        var checkoutExpiryMinutes = attendanceRule.MissingCheckoutAfterShiftEndMinutes!.Value;
        if (IsMissingCheckoutExpired(record.AttendanceDate, timing, attendanceRule, person, now, checkoutExpiryMinutes))
        {
            if (record.BreakStartedUtc.HasValue)
            {
                record.TotalBreakMinutes += Math.Max(0, (int)Math.Floor((now - record.BreakStartedUtc.Value).TotalMinutes));
                record.BreakStartedUtc = null;
            }

            await ApplyPortalStatusAsync(record, timing, attendanceRule, cancellationToken, expired: true);
            record.ModifiedDate = _timeProvider.GetUtcNow().UtcDateTime;
            await _db.SaveChangesAsync(cancellationToken);
            await RefreshPortalAttendanceAsync(person, record.AttendanceDate, cancellationToken);
            return await GetTodayAsync(identityUserId, cancellationToken);
        }

        if (record.BreakStartedUtc.HasValue)
        {
            record.TotalBreakMinutes += Math.Max(0, (int)Math.Floor((now - record.BreakStartedUtc.Value).TotalMinutes));
            record.BreakStartedUtc = null;
        }
        if (now < record.CheckInUtc!.Value)
        {
            if (now.AddDays(1) >= record.CheckInUtc.Value)
                now = now.AddDays(1);
            else
                throw new InvalidOperationException("Checkout cannot be earlier than check-in.");
        }
        record.CheckOutUtc = now;
        await ApplyPortalStatusAsync(record, timing, attendanceRule, cancellationToken);
        record.ModifiedDate = _timeProvider.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(cancellationToken);
        await RefreshPortalAttendanceAsync(person, record.AttendanceDate, cancellationToken);
        await _db.Entry(record).Reference(x => x.AttendanceStatus).LoadAsync(cancellationToken);
        return Map(person, record, now, timing, attendanceRule);
    }

    public async Task<IReadOnlyList<AttendanceReportStaffDto>> GetReportStaffAsync(int year, int month, CancellationToken cancellationToken = default)
    {
        await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
        var dateFrom = new DateOnly(year, month, 1);
        var dateTo = dateFrom.AddMonths(1);

        var staffRows = await _db.StaffDirectoryRows.AsNoTracking()
            .Where(s => s.IsPersonActive)
            .OrderBy(s => s.FullName)
            .Select(s => new
            {
                Dto = new AttendanceReportStaffDto
                {
                    PersonId = s.PersonId, StaffId = s.StaffId, EmployeeId = s.EmployeeId,
                    FullName = s.FullName, Department = s.Department, Designation = s.Designation,
                    PhotoUrl = s.PhotoUrl
                },
                s.ShiftStartTime, s.ShiftEndTime, s.TimeZoneId
            })
            .ToListAsync(cancellationToken);

        var personIds = staffRows.Select(x => x.Dto.PersonId).ToList();
        var records = await _db.AttendanceRecords.AsNoTracking()
            .Where(r => personIds.Contains(r.PersonId) && r.AttendanceDate >= dateFrom && r.AttendanceDate < dateTo)
            .Select(r => new { r.PersonId, r.CheckInUtc, r.CheckOutUtc, r.TotalBreakMinutes })
            .ToListAsync(cancellationToken);
        var recordsByPerson = records.ToLookup(r => r.PersonId);
        var reportTimeZoneId = await _db.AttendancePolicies.AsNoTracking()
            .Where(policy => policy.IsActive)
            .OrderByDescending(policy => policy.TenantId != null)
            .Select(policy => policy.TimeZoneId)
            .FirstOrDefaultAsync(cancellationToken);
        var workdays = CountWorkingDays(year, month, BusinessClock.Today(reportTimeZoneId));
        foreach (var row in staffRows)
        {
            var employeeRecords = recordsByPerson[row.Dto.PersonId].ToList();
            var required = ShiftMinutes(row.ShiftStartTime, row.ShiftEndTime);
            var worked = employeeRecords.Sum(r => r.CheckInUtc.HasValue && r.CheckOutUtc.HasValue
                ? Math.Max(0, (int)Math.Floor((r.CheckOutUtc.Value - r.CheckInUtc.Value).TotalMinutes) - r.TotalBreakMinutes) : 0);
            var checkIns = employeeRecords.Where(r => r.CheckInUtc.HasValue).ToList();
            var shiftStart = TimeOnly.TryParseExact(row.ShiftStartTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ? start : new TimeOnly(9, 0);
            var onTime = checkIns.Count(r => TimeOnly.FromDateTime(r.CheckInUtc!.Value) <= shiftStart);
            row.Dto.AttendanceDays = employeeRecords.Count;
            row.Dto.CompletedDays = employeeRecords.Count(r => r.CheckOutUtc.HasValue);
            row.Dto.AttendancePercentage = workdays == 0 ? 0 : Math.Round(Math.Min(100, employeeRecords.Count * 100d / workdays), 1);
            row.Dto.ShiftCompletionPercentage = employeeRecords.Count == 0 || required == 0 ? 0 : Math.Round(Math.Min(100, worked * 100d / (required * employeeRecords.Count)), 1);
            row.Dto.PunctualityPercentage = checkIns.Count == 0 ? 0 : Math.Round(onTime * 100d / checkIns.Count, 1);
        }
        return staffRows.Select(x => x.Dto).ToList();
    }

    public async Task<IReadOnlyList<AttendanceReportStaffDto>> GetTimingChartStaffAsync(
        string identityUserId,
        bool organizationWide,
        CancellationToken cancellationToken = default)
    {
        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        var scope = ResolveEmployeeScopeFlags(access, organizationWide, forceSelfOnly: false);
        var visibility = await ResolveAttendanceVisibilityAsync(
            identityUserId, scope.OrganizationWide, scope.SelfOnly, cancellationToken);

        var rows = await SpListQuery.ExecAsync<AttendanceTimingChartStaffRow>(
            _db,
            "EXEC dbo.usp_Attendance_TimingChart_Staff @TenantId, @VisiblePersonIds, @CallerPersonId, @OrganizationWide",
            cancellationToken,
            SpListQuery.TenantId(visibility.TenantId),
            SpListQuery.NVarChar("@VisiblePersonIds", JsonSerializer.Serialize(visibility.VisiblePersonIds)),
            SpListQuery.Guid("@CallerPersonId", visibility.CallerPersonId),
            SpListQuery.Bit("@OrganizationWide", organizationWide));

        return rows.Select(staff => new AttendanceReportStaffDto
        {
            PersonId = staff.PersonId,
            StaffId = staff.StaffId,
            EmployeeId = staff.EmployeeId,
            FullName = staff.FullName,
            BranchName = staff.BranchName,
            Department = staff.Department,
            Designation = staff.Designation,
            PhotoUrl = staff.PhotoUrl,
            IsCurrentUser = staff.IsCurrentUser,
            CanEditTiming = staff.CanEditTiming
        }).ToList();
    }

    public async Task<TimingChartScheduleMonthDto> GetTimingChartSchedulesAsync(
        string identityUserId,
        bool organizationWide,
        Guid staffId,
        int year,
        int month,
        CancellationToken cancellationToken = default)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), "A valid Timing Chart month is required.");

        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        EnsureAllowedAttendancePeriod(access, new DateOnly(year, month, 1), new DateOnly(year, month, DateTime.DaysInMonth(year, month)), await ResolveTodayAsync(identityUserId, cancellationToken));
        var scope = ResolveEmployeeScopeFlags(access, organizationWide, forceSelfOnly: false);
        var visibility = await ResolveAttendanceVisibilityAsync(
            identityUserId, scope.OrganizationWide, scope.SelfOnly, cancellationToken);
        var employee = await GetTimingChartEmployeeAsync(staffId, cancellationToken);
        if (!visibility.VisiblePersonIds.Contains(employee.PersonId))
            throw new InvalidOperationException("This employee is outside your attendance hierarchy.");

        var dateFrom = new DateOnly(year, month, 1);
        var dateTo = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var savedSchedules = await _db.EmployeeTimingSchedules.AsNoTracking()
            .Include(schedule => schedule.HolidayType)
            .Where(schedule =>
                schedule.StaffId == staffId &&
                schedule.ScheduleYear == year &&
                schedule.ScheduleMonth == month)
            .ToDictionaryAsync(schedule => schedule.ScheduleDate, cancellationToken);

        var holidayTypes = await GetTimingHolidayTypesAsync(cancellationToken);
        var holidayTypesByCode = holidayTypes.ToDictionary(type => type.Code, StringComparer.OrdinalIgnoreCase);
        var rows = new List<TimingChartScheduleRowDto>(dateTo.Day);
        for (var date = dateFrom; date <= dateTo; date = date.AddDays(1))
        {
            savedSchedules.TryGetValue(date, out var schedule);
            rows.Add(MapTimingChartSchedule(employee, schedule, date, holidayTypesByCode));
        }

        return new TimingChartScheduleMonthDto
        {
            PersonId = employee.PersonId,
            StaffId = employee.StaffId,
            Year = year,
            Month = month,
            CanEdit = organizationWide || employee.PersonId != visibility.CallerPersonId,
            HolidayTypes = holidayTypes,
            Rows = rows
        };
    }

    public async Task<TimingChartStaffScheduleMonthDto> GetTimingChartStaffScheduleAsync(
        string identityUserId,
        bool organizationWide,
        int year,
        int month,
        CancellationToken cancellationToken = default)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), "A valid Staff Schedule month is required.");

        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        EnsureAllowedAttendancePeriod(access, new DateOnly(year, month, 1), new DateOnly(year, month, DateTime.DaysInMonth(year, month)), await ResolveTodayAsync(identityUserId, cancellationToken));
        var scope = ResolveEmployeeScopeFlags(access, organizationWide, forceSelfOnly: false);
        var visibility = await ResolveAttendanceVisibilityAsync(
            identityUserId, scope.OrganizationWide, scope.SelfOnly, cancellationToken);
        var dateFrom = new DateOnly(year, month, 1);
        var dateTo = new DateOnly(year, month, DateTime.DaysInMonth(year, month));

        var flat = await SpListQuery.ExecAsync<AttendanceTimingChartScheduleRow>(
            _db,
            "EXEC dbo.usp_Attendance_TimingChart_StaffSchedule @TenantId, @Year, @Month, @VisiblePersonIds",
            cancellationToken,
            SpListQuery.TenantId(visibility.TenantId),
            SpListQuery.Int("@Year", year),
            SpListQuery.Int("@Month", month),
            SpListQuery.NVarChar("@VisiblePersonIds", JsonSerializer.Serialize(visibility.VisiblePersonIds)));

        var holidayTypes = await GetTimingHolidayTypesAsync(cancellationToken);
        var holidayTypesByCode = holidayTypes.ToDictionary(type => type.Code, StringComparer.OrdinalIgnoreCase);

        var rows = flat
            .GroupBy(row => row.PersonId)
            .Select(group =>
            {
                var employee = group.First();
                var employeeContext = new TimingChartEmployeeContext
                {
                    TenantId = visibility.TenantId,
                    StaffId = employee.StaffId,
                    PersonId = employee.PersonId,
                    FullName = employee.FullName,
                    EmployeeId = employee.EmployeeId,
                    Department = employee.Department,
                    DefaultTimeFrom = employee.ShiftStartTime ?? "09:00",
                    DefaultTimeTo = employee.ShiftEndTime ?? "18:00"
                };
                var employeeSchedules = group
                    .Where(row => row.ScheduleId.HasValue && row.ScheduleDate.HasValue)
                    .GroupBy(row => row.ScheduleDate!.Value)
                    .ToDictionary(
                        g => g.Key,
                        g =>
                        {
                            var row = g.First();
                            return new EmployeeTimingSchedule
                            {
                                Id = row.ScheduleId!.Value,
                                TenantId = visibility.TenantId,
                                StaffId = row.StaffId,
                                ScheduleDate = row.ScheduleDate!.Value,
                                ScheduleYear = year,
                                ScheduleMonth = month,
                                HolidayTypeId = row.HolidayTypeId ?? 0,
                                HolidayType = row.HolidayTypeId == null
                                    ? null
                                    : new AppLookupValue
                                    {
                                        LookupValueId = row.HolidayTypeId.Value,
                                        ValueCode = row.HolidayTypeCode ?? "",
                                        DisplayText = row.HolidayTypeName ?? ""
                                    },
                                TimeFrom = row.TimeFrom,
                                TimeTo = row.TimeTo,
                                WorkingMinutes = row.WorkingMinutes ?? 0,
                                IsOn = row.IsOn ?? true
                            };
                        });
                var days = new List<TimingChartStaffScheduleDayDto>(dateTo.Day);
                for (var date = dateFrom; date <= dateTo; date = date.AddDays(1))
                {
                    employeeSchedules.TryGetValue(date, out var schedule);
                    var mapped = MapTimingChartSchedule(employeeContext, schedule, date, holidayTypesByCode);
                    days.Add(new TimingChartStaffScheduleDayDto
                    {
                        Id = mapped.Id,
                        Date = mapped.HolidayDate,
                        Day = mapped.Day,
                        HolidayTypeId = mapped.HolidayTypeId,
                        HolidayType = mapped.HolidayType,
                        HolidayTypeName = mapped.HolidayTypeName,
                        TimeFrom = mapped.TimeFrom,
                        TimeTo = mapped.TimeTo,
                        WorkingMinutes = mapped.WorkingMinutes,
                        IsOn = mapped.IsOn,
                        IsOverride = mapped.IsOverride
                    });
                }

                return new TimingChartStaffScheduleEmployeeDto
                {
                    PersonId = employee.PersonId,
                    StaffId = employee.StaffId,
                    EmployeeId = employee.EmployeeId,
                    FullName = employee.FullName,
                    Department = employee.Department,
                    Designation = employee.Designation,
                    PhotoUrl = employee.PhotoUrl,
                    IsCurrentUser = employee.PersonId == visibility.CallerPersonId,
                    CanEditTiming = organizationWide || employee.PersonId != visibility.CallerPersonId,
                    Days = days
                };
            })
            .OrderBy(row => row.FullName)
            .ToList();

        return new TimingChartStaffScheduleMonthDto
        {
            Year = year,
            Month = month,
            DateFrom = dateFrom,
            DateTo = dateTo,
            DaysInMonth = dateTo.Day,
            HolidayTypes = holidayTypes,
            Employees = rows
        };
    }

    public async Task<TimingChartScheduleRowDto> SaveTimingChartScheduleAsync(
        string identityUserId,
        bool organizationWide,
        Guid staffId,
        DateOnly holidayDate,
        SaveTimingChartScheduleDto dto,
        CancellationToken cancellationToken = default)
    {
        if (holidayDate.Year is < 2000 or > 2100)
            throw new ArgumentOutOfRangeException(nameof(holidayDate), "A valid holiday date is required.");

        var employee = await GetEditableTimingChartEmployeeAsync(
            identityUserId, organizationWide, staffId, cancellationToken);
        var requestedTiming = await ValidateTimingScheduleAsync(
            employee, dto.HolidayTypeId, dto.TimeFrom, dto.TimeTo, dto.IsOn, cancellationToken);
        // An explicit Timing Chart entry is authoritative on every calendar day.
        // Saturday/Sunday defaults are applied only while no schedule row exists.
        var timing = requestedTiming;
        EmployeeTimingSchedule? savedSchedule = null;

        // SQL Server retry-on-failure requires every user transaction to run inside
        // the configured execution strategy. Keeping the schedule and status refresh
        // in the same retriable transaction also prevents partially saved changes.
        var strategy = _db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

            var schedule = await _db.EmployeeTimingSchedules
                .Include(item => item.HolidayType)
                .FirstOrDefaultAsync(item =>
                    item.StaffId == staffId && item.ScheduleDate == holidayDate,
                    cancellationToken);
            if (schedule == null)
            {
                schedule = new EmployeeTimingSchedule
                {
                    TenantId = employee.TenantId,
                    StaffId = staffId,
                    ScheduleDate = holidayDate,
                    ScheduleYear = holidayDate.Year,
                    ScheduleMonth = holidayDate.Month,
                    CreatedByUserId = identityUserId,
                    CreatedDate = BusinessClock.UtcNow()
                };
                _db.EmployeeTimingSchedules.Add(schedule);
            }

            schedule.HolidayTypeId = timing.HolidayTypeId;
            schedule.TimeFrom = timing.TimeFrom;
            schedule.TimeTo = timing.TimeTo;
            schedule.IsOn = timing.IsOn;
            schedule.WorkingMinutes = timing.WorkingMinutes;
            schedule.ModifiedByUserId = identityUserId;
            schedule.ModifiedDate = BusinessClock.UtcNow();
            await _db.SaveChangesAsync(cancellationToken);
            await _db.Entry(schedule).Reference(item => item.HolidayType).LoadAsync(cancellationToken);
            await EvaluateStatusesAsync(employee.TenantId, holidayDate, holidayDate, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            savedSchedule = schedule;
        });

        await _finalization.RefreshPeriodAsync(
            employee.TenantId,
            holidayDate.Year,
            holidayDate.Month,
            cancellationToken);

        var holidayTypes = await GetTimingHolidayTypesAsync(cancellationToken);
        return MapTimingChartSchedule(
            employee,
            savedSchedule,
            holidayDate,
            holidayTypes.ToDictionary(type => type.Code, StringComparer.OrdinalIgnoreCase));
    }

    public async Task<TimingChartScheduleRangeResultDto> SaveTimingChartScheduleRangeAsync(
        string identityUserId,
        bool organizationWide,
        Guid staffId,
        SaveTimingChartScheduleRangeDto dto,
        CancellationToken cancellationToken = default)
    {
        if (dto.DateFrom.Year is < 2000 or > 2100 || dto.DateTo.Year is < 2000 or > 2100)
            throw new ArgumentOutOfRangeException(nameof(dto), "A valid Timing Chart date range is required.");
        if (dto.DateTo < dto.DateFrom)
            throw new InvalidOperationException("Date To must be the same as or later than Date From.");
        if (dto.DateTo.DayNumber - dto.DateFrom.DayNumber + 1 > 366)
            throw new InvalidOperationException("A Timing Chart range cannot exceed 366 days.");
        if (dto.DayOfWeek.HasValue && dto.DayOfWeek.Value is < 0 or > 6)
            throw new InvalidOperationException("Select a valid day of the week.");

        var employee = await GetEditableTimingChartEmployeeAsync(
            identityUserId, organizationWide, staffId, cancellationToken);
        var requestedTiming = await ValidateTimingScheduleAsync(
            employee, dto.HolidayTypeId, dto.TimeFrom, dto.TimeTo, dto.IsOn, cancellationToken);

        var dates = new List<DateOnly>();
        for (var date = dto.DateFrom; date <= dto.DateTo; date = date.AddDays(1))
        {
            if (!dto.DayOfWeek.HasValue || (int)date.DayOfWeek == dto.DayOfWeek.Value)
                dates.Add(date);
        }
        if (dates.Count == 0)
            throw new InvalidOperationException("The selected day does not occur inside this date range.");

        var strategy = _db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            // A retry starts with a clean tracker so failed-attempt entities cannot
            // leak into the next attempt or create duplicate schedule inserts.
            _db.ChangeTracker.Clear();
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
            var existing = await _db.EmployeeTimingSchedules
                .Where(schedule =>
                    schedule.StaffId == staffId &&
                    schedule.ScheduleDate >= dto.DateFrom &&
                    schedule.ScheduleDate <= dto.DateTo)
                .ToDictionaryAsync(schedule => schedule.ScheduleDate, cancellationToken);
            var now = BusinessClock.UtcNow();

            foreach (var date in dates)
            {
                if (!existing.TryGetValue(date, out var schedule))
                {
                    schedule = new EmployeeTimingSchedule
                    {
                        TenantId = employee.TenantId,
                        StaffId = staffId,
                        ScheduleDate = date,
                        ScheduleYear = date.Year,
                        ScheduleMonth = date.Month,
                        CreatedByUserId = identityUserId,
                        CreatedDate = now
                    };
                    _db.EmployeeTimingSchedules.Add(schedule);
                }

                schedule.HolidayTypeId = requestedTiming.HolidayTypeId;
                schedule.TimeFrom = requestedTiming.TimeFrom;
                schedule.TimeTo = requestedTiming.TimeTo;
                schedule.IsOn = requestedTiming.IsOn;
                schedule.WorkingMinutes = requestedTiming.WorkingMinutes;
                schedule.ModifiedByUserId = identityUserId;
                schedule.ModifiedDate = now;
            }

            await _db.SaveChangesAsync(cancellationToken);
            await EvaluateStatusesAsync(employee.TenantId, dto.DateFrom, dto.DateTo, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        foreach (var period in dates.Select(date => (date.Year, date.Month)).Distinct())
        {
            await _finalization.RefreshPeriodAsync(
                employee.TenantId,
                period.Year,
                period.Month,
                cancellationToken);
        }

        return new TimingChartScheduleRangeResultDto
        {
            PersonId = employee.PersonId,
            StaffId = staffId,
            DateFrom = dto.DateFrom,
            DateTo = dto.DateTo,
            SavedDays = dates.Count
        };
    }

    public async Task<DailyAttendanceReportDto> GetDailyReportAsync(
        string identityUserId, bool organizationWide, DateOnly dateFrom, DateOnly dateTo,
        bool includeAllAttendanceTypes = false,
        CancellationToken cancellationToken = default)
    {
        var (callerPerson, _) = await ResolvePersonAsync(identityUserId, cancellationToken);
        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        EnsureAllowedAttendancePeriod(access, dateFrom, dateTo, await ResolveTodayAsync(identityUserId, cancellationToken));
        var scope = ResolveEmployeeScopeFlags(access, organizationWide, forceSelfOnly: false);
        var report = await GetAttendanceReportAsync(
            identityUserId, scope.OrganizationWide, scope.SelfOnly, dateFrom, dateTo, cancellationToken);

        if (includeAllAttendanceTypes)
        {
            await EnrichAttendancePayDetailsAsync(report, callerPerson.TenantId, cancellationToken);
            return report;
        }

        var checkInOutTypeId = await _db.AttendanceTypes.AsNoTracking()
            .Where(type =>
                type.IsActive &&
                type.TenantId == callerPerson.TenantId &&
                (type.Code == CheckInOutAttendanceTypeCode || type.Code == LegacyCheckInOutAttendanceTypeCode || type.Code == "CHECKIN_OUT"))
            .Select(type => (int?)type.Id)
            .SingleOrDefaultAsync(cancellationToken);

        var reportPersonIds = report.Rows
            .Select(row => row.PersonId)
            .Distinct()
            .ToList();

        var checkTypeId = checkInOutTypeId.GetValueOrDefault();
        var mappedPersonIds = checkInOutTypeId.HasValue
            ? await (
                from staff in _db.StaffVacancies.AsNoTracking()
                join mapRule in _db.AttendanceMapRules.AsNoTracking()
                    on staff.StaffId equals mapRule.StaffId
                where
                    staff.TenantId == mapRule.TenantId &&
                    staff.PersonId.HasValue &&
                    mapRule.AttendanceEntryTypeId == checkTypeId
                select staff.PersonId)
                .Distinct()
                .ToListAsync(cancellationToken)
            : new List<Guid?>();
        var reportPersonSet = reportPersonIds.ToHashSet();
        var checkMappedPersonIds = mappedPersonIds
            .Where(personId => personId.HasValue && reportPersonSet.Contains(personId.Value))
            .Select(personId => personId!.Value)
            .Distinct()
            .ToList();
        var checkMappedSet = checkMappedPersonIds.ToHashSet();

        var rows = checkInOutTypeId.HasValue
            ? report.Rows.Where(row => row.AttendanceEntryTypeId == checkInOutTypeId.Value || checkMappedSet.Contains(row.PersonId)).ToList()
            : report.Rows
                .Where(row => row.AttendanceType.Equals("Check in/Out", StringComparison.OrdinalIgnoreCase) ||
                              row.AttendanceType.Equals("Check In / Out", StringComparison.OrdinalIgnoreCase))
                .ToList();

        var filteredReport = new DailyAttendanceReportDto
        {
            DateFrom = report.DateFrom,
            DateTo = report.DateTo,
            Rows = rows,
            Summary = BuildDailyAttendanceSummary(rows)
        };
        await EnrichAttendancePayDetailsAsync(filteredReport, callerPerson.TenantId, cancellationToken);
        return filteredReport;
    }

    public async Task<DailyAttendanceReportDto> GetRemoteAttendanceReportAsync(
        string identityUserId, bool organizationWide, DateOnly dateFrom, DateOnly dateTo,
        CancellationToken cancellationToken = default)
    {
        var (callerPerson, _) = await ResolvePersonAsync(identityUserId, cancellationToken);
        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        EnsureAllowedAttendancePeriod(access, dateFrom, dateTo, await ResolveTodayAsync(identityUserId, cancellationToken));
        var scope = ResolveEmployeeScopeFlags(access, organizationWide, forceSelfOnly: false);
        // Remote Attendance intentionally uses the same hierarchy boundary and
        // status evaluation as Daily Attendance, then filters by the database
        // attendance-type master used by Map Attendance.
        var report = await GetAttendanceReportAsync(
            identityUserId, scope.OrganizationWide, scope.SelfOnly, dateFrom, dateTo, cancellationToken);
        var remoteAttendanceTypeId = await _db.AttendanceTypes.AsNoTracking()
            .Where(type => type.IsActive && type.Code == "REMOTE" && type.TenantId == callerPerson.TenantId)
            .Select(type => (int?)type.Id)
            .SingleOrDefaultAsync(cancellationToken);
        var rows = remoteAttendanceTypeId.HasValue
            ? report.Rows.Where(row => row.AttendanceEntryTypeId == remoteAttendanceTypeId.Value).ToList()
            : new List<DailyAttendanceRowDto>();

        return new DailyAttendanceReportDto
        {
            DateFrom = report.DateFrom,
            DateTo = report.DateTo,
            Rows = rows,
            Summary = new DailyAttendanceSummaryDto
            {
                TotalEmployees = rows.Select(row => row.PersonId).Distinct().Count(),
                Present = rows.Count(row => row.Present),
                Absent = rows.Count(row => row.Absent),
                Late = rows.Count(row => row.LateMinutes > 0),
                OnLeave = rows.Count(row => row.OnLeave),
                Remote = rows.Count,
                MissingCheckIn = rows.Count(row => row.MissingCheckIn),
                MissingCheckOut = rows.Count(row => row.MissingCheckOut),
                TotalWorkingMinutes = rows.Sum(row => row.WorkingMinutes),
                TotalOvertimeMinutes = rows.Sum(row => row.OvertimeMinutes)
            }
        };
    }

    public async Task<LoginAttendanceReportDto> GetLoginAttendanceReportAsync(
        string identityUserId, bool organizationWide, DateOnly dateFrom, DateOnly dateTo,
        CancellationToken cancellationToken = default)
    {
        if (dateFrom > dateTo)
            throw new ArgumentException("Date From cannot be later than Date To.");

        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        EnsureAllowedAttendancePeriod(access, dateFrom, dateTo, await ResolveTodayAsync(identityUserId, cancellationToken));
        var scope = ResolveEmployeeScopeFlags(access, organizationWide, forceSelfOnly: false);

        await ApplicationLoginSessionSchema.EnsureCreatedAsync(_db, cancellationToken);

        var visibility = await ResolveAttendanceVisibilityAsync(
            identityUserId,
            scope.OrganizationWide,
            scope.SelfOnly,
            cancellationToken);

        var visiblePersonIds = visibility.VisiblePersonIds.ToArray();
        var rows = await _db.ApplicationLoginSessions.AsNoTracking()
            .Where(row =>
                row.TenantId == visibility.TenantId &&
                row.PersonId.HasValue &&
                visiblePersonIds.Contains(row.PersonId.Value) &&
                row.SessionDate >= dateFrom &&
                row.SessionDate <= dateTo &&
                (row.IdentityUser == null || (!row.IdentityUser.IsTenantAdmin && !row.IdentityUser.IsSuperAdmin)))
            .OrderByDescending(row => row.LoginUtc)
            .Select(row => new
            {
                row.Id,
                row.StaffId,
                row.PersonId,
                EmployeeNumber = row.Staff != null ? row.Staff.LoginId : null,
                EmployeeName = row.Person != null ? row.Person.FullName : row.IdentityUserId,
                TimeZoneId = row.Person != null ? row.Person.TimeZoneId : null,
                Department = row.Staff != null && row.Staff.Vacancy != null
                    ? (row.Staff.Vacancy.Organization != null && row.Staff.Vacancy.Organization.Label == "Department"
                        ? row.Staff.Vacancy.Organization.Name
                        : row.Staff.Vacancy.Department)
                    : null,
                Designation = row.Staff != null && row.Staff.Vacancy != null
                    ? (row.Staff.Vacancy.DesignationNav != null
                        ? row.Staff.Vacancy.DesignationNav.Name
                        : row.Staff.Vacancy.JobTitle)
                    : null,
                Date = row.SessionDate,
                row.LoginUtc,
                row.LogoutUtc,
                row.WorkingMinutes,
                row.Source,
                row.IpAddress,
                row.Remarks
            })
            .ToListAsync(cancellationToken);

        var utcNow = BusinessClock.UtcNow();
        var result = rows.Select(row => new LoginAttendanceSessionDto
        {
            Id = row.Id,
            StaffId = row.StaffId,
            PersonId = row.PersonId,
            EmployeeNumber = row.EmployeeNumber ?? string.Empty,
            EmployeeName = row.EmployeeName ?? string.Empty,
            Department = row.Department ?? string.Empty,
            Designation = row.Designation ?? string.Empty,
            Date = row.Date,
            LoginTime = BusinessClock.ToLocal(row.LoginUtc, row.TimeZoneId).ToString("HH:mm", CultureInfo.InvariantCulture),
            LogoutTime = row.LogoutUtc.HasValue
                ? BusinessClock.ToLocal(row.LogoutUtc.Value, row.TimeZoneId).ToString("HH:mm", CultureInfo.InvariantCulture)
                : null,
            WorkingMinutes = row.LogoutUtc.HasValue
                ? Math.Max(0, row.WorkingMinutes)
                : Math.Max(0, (int)Math.Floor((utcNow - DateTime.SpecifyKind(row.LoginUtc, DateTimeKind.Utc)).TotalMinutes)),
            Source = row.Source ?? string.Empty,
            IpAddress = row.IpAddress,
            Remarks = row.Remarks,
        }).ToList();

        return new LoginAttendanceReportDto
        {
            DateFrom = dateFrom,
            DateTo = dateTo,
            Rows = result,
        };
    }

    public async Task<DailyAttendanceReportDto> GetStaffAttendanceReportAsync(
        string identityUserId, bool organizationWide, DateOnly dateFrom, DateOnly dateTo,
        CancellationToken cancellationToken = default)
    {
        var (callerPerson, _) = await ResolvePersonAsync(identityUserId, cancellationToken);
        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        if (!access.CanViewSelf)
            throw new UnauthorizedAccessException("You are not allowed to view your own attendance.");
        EnsureAllowedAttendancePeriod(access, dateFrom, dateTo, await ResolveTodayAsync(identityUserId, cancellationToken));
        // Staff Attendance page remains self-scoped; employee/all-employee grants
        // apply to team/org reports, not this personal attendance screen.
        var report = await GetAttendanceReportAsync(
            identityUserId,
            organizationWide: false,
            selfOnly: true,
            dateFrom,
            dateTo,
            cancellationToken);
        await EnrichAttendancePayDetailsAsync(report, callerPerson.TenantId, cancellationToken);
        return report;
    }

    private async Task EnrichAttendancePayDetailsAsync(
        DailyAttendanceReportDto report,
        int tenantId,
        CancellationToken cancellationToken)
    {
        foreach (var row in report.Rows)
            row.StatusChange = row.Comments;

        foreach (var periodRows in report.Rows.GroupBy(row => (row.Date.Year, row.Date.Month)))
        {
            var year = periodRows.Key.Year;
            var month = periodRows.Key.Month;
            var personIds = periodRows.Select(row => row.PersonId).Distinct().ToArray();
            if (personIds.Length == 0) continue;

            var materializedPeriodRows = periodRows.ToList();
            var personIdsHash = BuildCacheHash(personIds.Select(personId => personId.ToString("N")));
            await EnsureAttendancePayDetailsPreparedAsync(
                tenantId,
                year,
                month,
                materializedPeriodRows,
                personIds,
                personIdsHash,
                cancellationToken);

            var monthStart = new DateOnly(year, month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            var finalizations = await _db.AttendanceDailyFinalizations
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(row =>
                    row.TenantId == tenantId &&
                    personIds.Contains(row.PersonId) &&
                    row.AttendanceDate >= monthStart &&
                    row.AttendanceDate <= monthEnd)
                .OrderBy(row => row.AttendanceDate)
                .ThenBy(row => row.Id)
                .ToListAsync(cancellationToken);

            var rateRows = await LoadDeductionRateRowsCachedAsync(
                tenantId,
                year,
                month,
                personIds,
                personIdsHash,
                cancellationToken);
            var ratesByPerson = rateRows
                .GroupBy(row => row.PersonId)
                .ToDictionary(group => group.Key, group =>
                {
                    var rate = group.First();
                    rate.PerDay = Math.Max(0m, rate.PerDay);
                    rate.PerHour = Math.Max(0m, rate.PerHour);
                    return rate;
                });
            var hrProfiles = await _db.PersonHrProfiles.AsNoTracking()
                .Where(row => row.TenantId == tenantId && personIds.Contains(row.PersonId))
                .Select(row => new
                {
                    row.PersonId,
                    Source = new AttendanceHrRateSource(
                        row.AccountsPerDay,
                        row.PostingPerDay,
                        row.AccountsPerHour,
                        row.PostingPerHour,
                        row.CurrentPay,
                        row.BasicSalary),
                })
                .ToDictionaryAsync(row => row.PersonId, row => row.Source, cancellationToken);
            var reportRowsByDay = periodRows.ToDictionary(row => (row.PersonId, row.Date));

            foreach (var reportRowsForPerson in periodRows.GroupBy(row => row.PersonId))
            {
                if (!ratesByPerson.TryGetValue(reportRowsForPerson.Key, out var rate)) continue;
                hrProfiles.TryGetValue(reportRowsForPerson.Key, out var hrProfile);
                foreach (var reportRow in reportRowsForPerson)
                {
                    var (perDay, perHour) = ResolveLegacyDailyRates(reportRow, rate, hrProfile);
                    reportRow.PerDay = perDay;
                    reportRow.PerHour = perHour;
                }
            }

            foreach (var personFinalizations in finalizations.GroupBy(row => row.PersonId))
            {
                if (!ratesByPerson.TryGetValue(personFinalizations.Key, out var rate)) continue;

                var ordered = personFinalizations
                    .OrderBy(row => row.AttendanceDate)
                    .ThenBy(row => row.Id)
                    .ToList();
                var fullDays = rate.FullMonthWorkingDays > 0 ? rate.FullMonthWorkingDays : Math.Max(rate.MonthWorkingDays, 0);
                var fullMinutes = rate.FullMonthWorkingMinutes > 0 ? rate.FullMonthWorkingMinutes : Math.Max(rate.MonthWorkingMinutes, 0);
                var minutesPerDay = rate.OneDayWorkingMinutes > 0
                    ? rate.OneDayWorkingMinutes
                    : fullDays > 0
                        ? (int)Math.Round(fullMinutes / (decimal)fullDays, MidpointRounding.AwayFromZero)
                        : 0;
                // Attendance Rules "Adjust Absent Days / Month" × Map Attendance one-day minutes.
                var remainingWaiverMinutes = Math.Max(0, rate.AdjustAbsentDays) * Math.Max(0, minutesPerDay);
                var cumulativeDeductibleMinutes = 0;
                var cumulativeDeductionAmount = 0m;

                foreach (var finalization in ordered)
                {
                    var deductibleMinutes = 0;
                    reportRowsByDay.TryGetValue(
                        (finalization.PersonId, finalization.AttendanceDate),
                        out var reportRow);

                    if (finalization.IsFinalized)
                    {
                        // Late and short overlap — charge the larger amount once.
                        var rawChargeable = Math.Max(
                            Math.Max(0, finalization.ShortMinutes),
                            Math.Max(0, finalization.LatePenaltyMinutes));
                        if (remainingWaiverMinutes > 0 && rawChargeable > 0)
                        {
                            var waived = Math.Min(rawChargeable, remainingWaiverMinutes);
                            rawChargeable -= waived;
                            remainingWaiverMinutes -= waived;
                        }
                        deductibleMinutes = rawChargeable;

                        // On-time Present (full shift) must never keep stale Absent/late money.
                        if (reportRow is not null && IsOnTimeFullPresent(reportRow))
                            deductibleMinutes = 0;

                        cumulativeDeductibleMinutes += deductibleMinutes;
                    }

                    if (reportRow is null)
                        continue;

                    var rowPerHour = reportRow.PerHour.GetValueOrDefault() > 0
                        ? reportRow.PerHour.GetValueOrDefault()
                        : rate.PerHour;
                    var dayDeduction = finalization.IsFinalized
                        ? CalculateDeductionAmount(deductibleMinutes, rowPerHour)
                        : 0m;
                    reportRow.DeductionAmount = finalization.IsFinalized ? dayDeduction : null;
                    reportRow.LatePenaltyMinutes = finalization.IsFinalized && !IsOnTimeFullPresent(reportRow)
                        ? Math.Max(0, finalization.LatePenaltyMinutes)
                        : 0;
                    cumulativeDeductionAmount += dayDeduction;
                    reportRow.TotalDeductionAmount = cumulativeDeductionAmount;
                }
            }
        }
    }

    /// <summary>
    /// Legacy LT daily attendance (StaffDailyDayAttendanceGrid / embedded deduction SP):
    /// PD = Accounts/Posting per-day, else salary ÷ 26, else monthly rate;
    /// PH = Accounts/Posting per-hour, else PD ÷ that row's WHrs (required minutes).
    /// </summary>
    private static (decimal PerDay, decimal PerHour) ResolveLegacyDailyRates(
        DailyAttendanceRowDto row,
        AttendanceDeductionReportRow monthlyRate,
        AttendanceHrRateSource? hr)
    {
        const int legacySalaryDivisorDays = 26;

        decimal profileDay = 0m;
        decimal profileHour = 0m;
        decimal salary = 0m;
        if (hr is not null)
        {
            profileDay = CoalescePositive(hr.AccountsPerDay, hr.PostingPerDay);
            profileHour = CoalescePositive(hr.AccountsPerHour, hr.PostingPerHour);
            salary = CoalescePositive(hr.CurrentPay, hr.BasicSalary);
        }

        var perDay = profileDay;
        if (perDay <= 0 && salary > 0)
            perDay = decimal.Round(salary / legacySalaryDivisorDays, 2, MidpointRounding.AwayFromZero);
        if (perDay <= 0)
            perDay = monthlyRate.PerDay;

        decimal perHour;
        if (profileHour > 0)
            perHour = profileHour;
        else if (perDay > 0 && row.RequiredMinutes > 0)
            perHour = decimal.Round(perDay / (row.RequiredMinutes / 60m), 2, MidpointRounding.AwayFromZero);
        else
            perHour = monthlyRate.PerHour;

        return (Math.Max(0m, perDay), Math.Max(0m, perHour));
    }

    private static decimal CoalescePositive(decimal? primary, decimal? secondary)
    {
        if (primary is > 0) return primary.Value;
        if (secondary is > 0) return secondary.Value;
        return 0m;
    }


    private async Task EnsureAttendancePayDetailsPreparedAsync(
        int tenantId,
        int year,
        int month,
        IReadOnlyList<DailyAttendanceRowDto> periodRows,
        Guid[] personIds,
        string personIdsHash,
        CancellationToken cancellationToken)
    {
        if (periodRows.Count == 0 || personIds.Length == 0)
            return;

        var requestedDates = periodRows
            .Select(row => row.Date)
            .Distinct()
            .OrderBy(date => date)
            .ToArray();
        if (requestedDates.Length == 0)
            return;

        var policy = await LoadReportPolicyAsync(tenantId, cancellationToken);
        var tenantToday = BusinessClock.Today(policy.TimeZoneId);
        var finalizationMarkerKey = BuildFinalizationMarkerCacheKey(tenantId, year, month, requestedDates, personIdsHash);
        var includesToday = requestedDates.Contains(tenantToday);
        var needsRefresh = await RequiresFinalizationRefreshAsync(
            tenantId,
            periodRows,
            personIds,
            requestedDates,
            cancellationToken);

        // Closed months always re-sync visible people (DB attendance fixes must clear/create Ded).
        // Current month uses a short marker unless dirty detection says refresh.
        var shouldRefresh = needsRefresh
            || !includesToday
            || !_cache.TryGetValue(finalizationMarkerKey, out _);

        if (!shouldRefresh)
            return;

        _cache.Remove(finalizationMarkerKey);
        _cache.Remove(BuildDeductionRateCacheKey(tenantId, year, month, personIdsHash));

        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var today = tenantToday;
        var evalTo = monthEnd < today ? monthEnd : today;
        if (policy.Id > 0 && monthStart <= evalTo)
            await EvaluateStatusesAsync(tenantId, monthStart, evalTo, cancellationToken);

        await _finalization.RefreshPeriodAsync(
            tenantId,
            year,
            month,
            personIds,
            cancellationToken);

        await RepairStaleOnTimePresentChargesAsync(
            tenantId,
            periodRows,
            cancellationToken);

        // Persist the same rule against DB status so Deduction/Payroll stay aligned.
        await RepairStalePresentChargesFromRecordsAsync(
            tenantId,
            personIds,
            year,
            month,
            cancellationToken);

        // Only throttle current-month re-entry; historical months refresh every open.
        if (includesToday)
        {
            _cache.Set(
                finalizationMarkerKey,
                true,
                new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = CurrentDayReadFreshnessWindow,
                    Size = 1,
                });
        }
    }

    private async Task RepairStalePresentChargesFromRecordsAsync(
        int tenantId,
        Guid[] personIds,
        int year,
        int month,
        CancellationToken cancellationToken)
    {
        if (personIds.Length == 0)
            return;

        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var records = await _db.AttendanceRecords
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row =>
                row.TenantId == tenantId &&
                personIds.Contains(row.PersonId) &&
                row.AttendanceDate >= monthStart &&
                row.AttendanceDate <= monthEnd &&
                row.CheckInUtc != null &&
                row.CheckOutUtc != null)
            .Select(row => new
            {
                row.PersonId,
                row.AttendanceDate,
                row.CheckInUtc,
                row.CheckOutUtc,
                row.TotalBreakMinutes,
                row.AttendanceStatusId,
                row.PlatformActionStatusId,
            })
            .ToListAsync(cancellationToken);
        if (records.Count == 0)
            return;

        var processStatusIds = records
            .Where(row => row.AttendanceStatusId.HasValue)
            .Select(row => row.AttendanceStatusId!.Value)
            .Distinct()
            .ToArray();
        var platformStatusIds = records
            .Where(row => row.PlatformActionStatusId.HasValue)
            .Select(row => row.PlatformActionStatusId!.Value)
            .Distinct()
            .ToArray();

        var processStatuses = processStatusIds.Length == 0
            ? new Dictionary<int, string>()
            : (await _db.ProcessStatusStyles.IgnoreQueryFilters().AsNoTracking()
                .Where(status => processStatusIds.Contains(status.Id))
                .Select(status => new
                {
                    status.Id,
                    Name = status.Status != null ? status.Status.StatusName : status.Code
                })
                .ToListAsync(cancellationToken))
                .ToDictionary(row => row.Id, row => row.Name ?? string.Empty);
        var platformStatuses = platformStatusIds.Length == 0
            ? new Dictionary<int, string>()
            : (await _db.PlatformSettingActionStatuses.IgnoreQueryFilters().AsNoTracking()
                .Where(status => platformStatusIds.Contains(status.Id))
                .Select(status => new
                {
                    status.Id,
                    Name = status.Status != null ? status.Status.Name : string.Empty
                })
                .ToListAsync(cancellationToken))
                .ToDictionary(row => row.Id, row => row.Name ?? string.Empty);

        var onTimeKeys = new HashSet<FinalizationProbeKey>();
        foreach (var record in records)
        {
            var statusName = record.AttendanceStatusId is int processId &&
                processStatuses.TryGetValue(processId, out var processName)
                    ? processName
                    : record.PlatformActionStatusId is int platformId &&
                      platformStatuses.TryGetValue(platformId, out var platformName)
                        ? platformName
                        : string.Empty;
            if (statusName.Contains("Absent", StringComparison.OrdinalIgnoreCase) ||
                statusName.Contains("Late", StringComparison.OrdinalIgnoreCase) ||
                statusName.Contains("Early", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!statusName.Contains("Present", StringComparison.OrdinalIgnoreCase))
                continue;

            var worked = Math.Max(
                0,
                (int)Math.Floor((record.CheckOutUtc!.Value - record.CheckInUtc!.Value).TotalMinutes) -
                Math.Max(0, record.TotalBreakMinutes));
            // Full required minutes are validated against finalization.RequiredMinutes below.
            if (worked <= 0)
                continue;

            onTimeKeys.Add(new FinalizationProbeKey(record.PersonId, record.AttendanceDate));
        }

        if (onTimeKeys.Count == 0)
            return;

        var dates = onTimeKeys.Select(key => key.AttendanceDate).Distinct().ToArray();
        var rows = await _db.AttendanceDailyFinalizations
            .IgnoreQueryFilters()
            .Where(row =>
                row.TenantId == tenantId &&
                personIds.Contains(row.PersonId) &&
                dates.Contains(row.AttendanceDate))
            .ToListAsync(cancellationToken);

        var changed = false;
        var utcNow = DateTime.UtcNow;
        foreach (var row in rows)
        {
            if (!onTimeKeys.Contains(new FinalizationProbeKey(row.PersonId, row.AttendanceDate)))
                continue;
            if (row.RequiredMinutes > 0 && row.WorkedMinutes < row.RequiredMinutes)
                continue;
            if (row.ShortMinutes <= 0 &&
                row.LatePenaltyMinutes <= 0 &&
                !row.IsFullDayAbsent)
                continue;

            row.State = AttendanceFinalizationStates.Completed;
            row.IsFinalized = true;
            row.IsFullDayAbsent = false;
            row.ShortMinutes = 0;
            row.LateMinutes = 0;
            row.LateBandMinutes = 0;
            row.LatePenaltyMinutes = 0;
            if (row.WorkedMinutes <= 0 && row.RequiredMinutes > 0)
                row.WorkedMinutes = row.RequiredMinutes;
            row.LastEvaluatedDateUtc = utcNow;
            changed = true;
        }

        if (changed)
            await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Clears Ded money on finalization when the attendance grid already shows on-time Present.
    /// Rules still charge 1 Hr Late / Absent / short-time Present normally.
    /// </summary>
    private async Task RepairStaleOnTimePresentChargesAsync(
        int tenantId,
        IReadOnlyList<DailyAttendanceRowDto> periodRows,
        CancellationToken cancellationToken)
    {
        var onTimeDays = periodRows
            .Where(IsOnTimeFullPresent)
            .Select(row => new FinalizationProbeKey(row.PersonId, row.Date))
            .ToHashSet();
        if (onTimeDays.Count == 0)
            return;

        var personIds = onTimeDays.Select(day => day.PersonId).Distinct().ToArray();
        var dates = onTimeDays.Select(day => day.AttendanceDate).Distinct().ToArray();
        var rows = await _db.AttendanceDailyFinalizations
            .IgnoreQueryFilters()
            .Where(row =>
                row.TenantId == tenantId &&
                personIds.Contains(row.PersonId) &&
                dates.Contains(row.AttendanceDate))
            .ToListAsync(cancellationToken);

        var changed = false;
        var utcNow = DateTime.UtcNow;
        foreach (var row in rows)
        {
            if (!onTimeDays.Contains(new FinalizationProbeKey(row.PersonId, row.AttendanceDate)))
                continue;
            if (row.ShortMinutes <= 0 &&
                row.LatePenaltyMinutes <= 0 &&
                row.LateMinutes <= 0 &&
                !row.IsFullDayAbsent &&
                string.Equals(row.State, AttendanceFinalizationStates.Completed, StringComparison.OrdinalIgnoreCase))
                continue;

            row.State = AttendanceFinalizationStates.Completed;
            row.IsFinalized = true;
            row.IsFullDayAbsent = false;
            row.ShortMinutes = 0;
            row.LateMinutes = 0;
            row.LateBandMinutes = 0;
            row.LatePenaltyMinutes = 0;
            if (row.WorkedMinutes <= 0 && row.RequiredMinutes > 0)
                row.WorkedMinutes = row.RequiredMinutes;
            row.LastEvaluatedDateUtc = utcNow;
            changed = true;
        }

        if (changed)
            await _db.SaveChangesAsync(cancellationToken);
    }

    private static bool IsOnTimeFullPresent(DailyAttendanceRowDto row)
    {
        var status = row.AttendanceStatus ?? string.Empty;
        if (status.Contains("Absent", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("Late", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("Early", StringComparison.OrdinalIgnoreCase))
            return false;

        var looksPresent = row.Present ||
            status.Contains("Present", StringComparison.OrdinalIgnoreCase);
        if (!looksPresent)
            return false;

        if (string.IsNullOrWhiteSpace(row.CheckInTime) || string.IsNullOrWhiteSpace(row.CheckOutTime))
            return false;

        if (row.LateMinutes > 0)
            return false;

        if (row.RequiredMinutes > 0 && row.WorkingMinutes < row.RequiredMinutes)
            return false;

        return true;
    }

    private async Task<bool> RequiresFinalizationRefreshAsync(
        int tenantId,
        IReadOnlyList<DailyAttendanceRowDto> periodRows,
        Guid[] personIds,
        DateOnly[] requestedDates,
        CancellationToken cancellationToken)
    {
        var policy = await LoadReportPolicyAsync(tenantId, cancellationToken);
        var finalizations = await _db.AttendanceDailyFinalizations
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row =>
                row.TenantId == tenantId &&
                personIds.Contains(row.PersonId) &&
                requestedDates.Contains(row.AttendanceDate))
            .Select(row => new FinalizationProbeRow(
                row.PersonId,
                row.AttendanceDate,
                row.LastEvaluatedDateUtc,
                row.AttendanceRecordId,
                row.State,
                row.ShortMinutes,
                row.LatePenaltyMinutes,
                row.IsFinalized,
                row.IsFullDayAbsent,
                row.WorkedMinutes,
                row.RequiredMinutes))
            .ToListAsync(cancellationToken);

        var expectedKeys = periodRows
            .Select(row => new FinalizationProbeKey(row.PersonId, row.Date))
            .Distinct()
            .ToHashSet();
        var actualKeys = finalizations
            .Select(row => new FinalizationProbeKey(row.PersonId, row.AttendanceDate))
            .ToHashSet();

        if (!expectedKeys.SetEquals(actualKeys))
            return true;

        var records = await _db.AttendanceRecords
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row =>
                row.TenantId == tenantId &&
                personIds.Contains(row.PersonId) &&
                requestedDates.Contains(row.AttendanceDate))
            .Select(row => new AttendanceProbeRow(
                row.PersonId,
                row.AttendanceDate,
                row.Id,
                row.CheckInUtc,
                row.CheckOutUtc,
                row.CreatedDate,
                row.ModifiedDate))
            .ToListAsync(cancellationToken);

        var finalizationByDay = finalizations.ToDictionary(
            row => new FinalizationProbeKey(row.PersonId, row.AttendanceDate));

        foreach (var record in records)
        {
            if (!finalizationByDay.TryGetValue(
                    new FinalizationProbeKey(record.PersonId, record.AttendanceDate),
                    out var finalization))
                return true;

            if (finalization.AttendanceRecordId != record.Id)
                return true;

            // Attendance timestamps are stored in tenant business time;
            // LastEvaluatedDateUtc is an actual instant.
            var evaluatedLocal = BusinessClock.ToLocal(finalization.LastEvaluatedDateUtc, policy.TimeZoneId);
            var latestTouch = new[] { record.ModifiedDate, record.CreatedDate, record.CheckInUtc, record.CheckOutUtc }
                .Where(value => value.HasValue)
                .Select(value => DateTime.SpecifyKind(value!.Value, DateTimeKind.Unspecified))
                .DefaultIfEmpty(DateTime.MinValue)
                .Max();
            if (latestTouch > evaluatedLocal.AddSeconds(2))
                return true;

            var closedPunches = record.CheckInUtc.HasValue && record.CheckOutUtc.HasValue;
            var isAbsentState = string.Equals(
                finalization.State,
                AttendanceFinalizationStates.Absent,
                StringComparison.OrdinalIgnoreCase);
            var isPendingReview = string.Equals(
                finalization.State,
                AttendanceFinalizationStates.PendingReview,
                StringComparison.OrdinalIgnoreCase);

            // Closed punches still charged as absence → stale after DB attendance correction.
            if (closedPunches && (finalization.IsFullDayAbsent || isAbsentState))
                return true;

            // Check-in without checkout after its deadline is incomplete evidence:
            // keep it in review and block payroll consumption instead of charging a full absence.
            if (record.CheckInUtc.HasValue && !record.CheckOutUtc.HasValue)
            {
                if (isAbsentState || !isPendingReview || finalization.IsFinalized ||
                    finalization.IsFullDayAbsent || finalization.ShortMinutes > 0)
                    return true;
            }
        }

        // Report status Present/Completed while finalization still Absent (or reverse money gap).
        foreach (var periodRow in periodRows)
        {
            if (!finalizationByDay.TryGetValue(
                    new FinalizationProbeKey(periodRow.PersonId, periodRow.Date),
                    out var finalization))
                return true;

            var status = periodRow.AttendanceStatus ?? string.Empty;
            var statusLooksPresent = status.Contains("Present", StringComparison.OrdinalIgnoreCase) &&
                !status.Contains("Absent", StringComparison.OrdinalIgnoreCase);
            var statusLooksAbsent = status.Contains("Absent", StringComparison.OrdinalIgnoreCase);
            var finalizationAbsent = finalization.IsFullDayAbsent ||
                string.Equals(finalization.State, AttendanceFinalizationStates.Absent, StringComparison.OrdinalIgnoreCase);
            var chargeableMinutes = Math.Max(finalization.ShortMinutes, finalization.LatePenaltyMinutes);
            // Full on-time Present on the grid must not keep Ded/TDed from a previous Absent row.
            var onTimeFullDay =
                periodRow.WorkingMinutes >= Math.Max(1, periodRow.RequiredMinutes) &&
                periodRow.LateMinutes <= 0 &&
                !string.IsNullOrWhiteSpace(periodRow.CheckInTime) &&
                !string.IsNullOrWhiteSpace(periodRow.CheckOutTime);

            if (statusLooksPresent && finalizationAbsent)
                return true;
            if (statusLooksPresent && onTimeFullDay && chargeableMinutes > 0)
                return true;
            if (statusLooksAbsent && (!finalization.IsFinalized || finalization.ShortMinutes <= 0))
                return true;
        }

        var today = BusinessClock.Today(policy.TimeZoneId);
        if (!requestedDates.Contains(today))
            return false;

        var freshnessCutoffUtc = DateTime.UtcNow.Subtract(CurrentDayReadFreshnessWindow);
        return finalizations.Any(row =>
            row.AttendanceDate == today &&
            row.LastEvaluatedDateUtc < freshnessCutoffUtc);
    }

    private async Task RecalculateAttendanceDependentsAsync(
        int tenantId,
        DateOnly attendanceDate,
        CancellationToken cancellationToken)
    {
        await EvaluateStatusesAsync(tenantId, attendanceDate, attendanceDate, cancellationToken);
        await _finalization.RefreshPeriodAsync(
            tenantId,
            attendanceDate.Year,
            attendanceDate.Month,
            cancellationToken: cancellationToken);
    }

    private async Task<List<AttendanceDeductionReportRow>> LoadDeductionRateRowsCachedAsync(
        int tenantId,
        int year,
        int month,
        Guid[] personIds,
        string personIdsHash,
        CancellationToken cancellationToken)
    {
        if (personIds.Length == 0)
            return [];

        var cacheKey = BuildDeductionRateCacheKey(tenantId, year, month, personIdsHash);
        if (_cache.TryGetValue(cacheKey, out List<AttendanceDeductionReportRow>? cachedRows) && cachedRows is not null)
            return cachedRows;

        var rows = await _db.AttendanceDeductionReportRows
            .FromSqlRaw(
                "EXEC dbo.usp_Attendance_DeductionReport @TenantId, @Year, @Month, @VisiblePersonIds",
                new SqlParameter("@TenantId", tenantId),
                new SqlParameter("@Year", year),
                new SqlParameter("@Month", month),
                new SqlParameter("@VisiblePersonIds", JsonSerializer.Serialize(personIds)))
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var policy = await LoadReportPolicyAsync(tenantId, cancellationToken);
        var today = BusinessClock.Today(policy.TimeZoneId);
        var isCurrentPeriod = year == today.Year && month == today.Month;
        _cache.Set(
            cacheKey,
            rows,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = isCurrentPeriod ? CurrentPeriodRateCacheDuration : HistoricalPeriodRateCacheDuration,
                Size = Math.Max(1, rows.Count),
            });

        return rows;
    }

    private static string BuildFinalizationMarkerCacheKey(
        int tenantId,
        int year,
        int month,
        IEnumerable<DateOnly> requestedDates,
        string personIdsHash) =>
        $"attendance:daily:prepared:{tenantId}:{year}:{month}:{BuildCacheHash(requestedDates.Select(date => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)))}:{personIdsHash}";

    private static string BuildDeductionRateCacheKey(int tenantId, int year, int month, string personIdsHash) =>
        $"attendance:deduction-rates:{tenantId}:{year}:{month}:{personIdsHash}";

    private static string BuildCacheHash(IEnumerable<string> values)
    {
        var normalized = string.Join("|", values.OrderBy(value => value, StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
    private static decimal CalculateDeductionAmount(int minutes, decimal perHour) =>
        decimal.Round(Math.Max(0, minutes) / 60m * Math.Max(0m, perHour), 2, MidpointRounding.AwayFromZero);

    public async Task<DailyAttendanceReportDto> GetSupervisorAttendanceReportAsync(
        string identityUserId,
        DateOnly attendanceDate,
        CancellationToken cancellationToken = default)
    {
        await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
        var (supervisor, assignments) = await ResolveSupervisorAssignmentsAsync(
            identityUserId,
            cancellationToken);
        var today = BusinessClock.Today(supervisor.TimeZoneId);
        if (attendanceDate == default || attendanceDate > today)
            throw new ArgumentOutOfRangeException(
                nameof(attendanceDate),
                "Select today or an earlier attendance date.");

        if (assignments.Count == 0)
        {
            return new DailyAttendanceReportDto
            {
                DateFrom = attendanceDate,
                DateTo = attendanceDate
            };
        }

        await EvaluateStatusesAsync(
            supervisor.TenantId,
            attendanceDate,
            attendanceDate,
            cancellationToken);

        var people = assignments
            .ToDictionary(item => item.PersonId, item => item.FullName);
        people[supervisor.PersonId] = supervisor.FullName;

        var report = await BuildDailyReportFromProcedureAsync(
            supervisor.TenantId,
            supervisor.PersonId,
            assignments.Select(item => item.PersonId).ToHashSet(),
            people,
            attendanceDate,
            attendanceDate,
            cancellationToken);

        var staffIdByPersonId = assignments.ToDictionary(
            item => item.PersonId,
            item => item.StaffId);
        var assignmentStaffIds = staffIdByPersonId.Values.ToArray();
        var schedules = await _db.EmployeeTimingSchedules.AsNoTracking()
            .Where(item =>
                assignmentStaffIds.Contains(item.StaffId) &&
                item.ScheduleDate == attendanceDate)
            .ToDictionaryAsync(item => item.StaffId, cancellationToken);
        foreach (var row in report.Rows)
        {
            var staffId = staffIdByPersonId[row.PersonId];
            row.IsWorkingDay = SupervisorAttendanceTime.IsWorkingDay(
                attendanceDate,
                schedules.TryGetValue(staffId, out var schedule) ? schedule.IsOn : null);
            if (!row.IsWorkingDay)
                row.RequiredMinutes = 0;
        }

        report.Summary = BuildDailyAttendanceSummary(report.Rows);
        return report;
    }

    public async Task<SupervisorAttendanceSaveResultDto> SaveSupervisorAttendanceAsync(
        string identityUserId,
        SaveSupervisorAttendanceDto dto,
        CancellationToken cancellationToken = default)
    {
        var supervisorTimeZoneId = await _db.Persons.AsNoTracking()
            .Where(person => person.IdentityUserId == identityUserId)
            .Select(person => person.TimeZoneId)
            .FirstOrDefaultAsync(cancellationToken);
        var today = BusinessClock.Today(supervisorTimeZoneId);
        if (dto.AttendanceDate == default || dto.AttendanceDate > today)
            throw new ArgumentOutOfRangeException(
                nameof(dto.AttendanceDate),
                "Supervisor attendance cannot be entered for a future date.");

        var entries = dto.Entries?.ToList() ?? [];
        if (entries.Count == 0)
            throw new ArgumentException("Enter at least one attendance row.");
        if (entries.Count > 250)
            throw new ArgumentException("A maximum of 250 attendance rows can be saved at once.");
        if (entries.Any(item => item.PersonId == Guid.Empty))
            throw new ArgumentException("Every attendance row must identify an employee.");
        if (entries.GroupBy(item => item.PersonId).Any(group => group.Count() > 1))
            throw new ArgumentException("The same employee cannot appear more than once.");

        var parsedTimes = entries.ToDictionary(
            item => item.PersonId,
            item =>
            {
                var parsed = SupervisorAttendanceTime.Parse(
                    dto.AttendanceDate,
                    item.CheckInTime,
                    item.CheckOutTime);
                if (!parsed.CheckIn.HasValue && !parsed.CheckOut.HasValue)
                    throw new ArgumentException(
                        "Enter a check-in or check-out time for every changed row.");
                return parsed;
            });

        var executionStrategy = _db.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
            var (supervisor, assignments) = await ResolveSupervisorAssignmentsAsync(
                identityUserId,
                cancellationToken);
            var assignmentByPersonId = assignments.ToDictionary(item => item.PersonId);

            var unauthorized = entries
                .Where(item => !assignmentByPersonId.ContainsKey(item.PersonId))
                .Select(item => item.PersonId)
                .ToList();
            if (unauthorized.Count > 0)
                throw new UnauthorizedAccessException(
                    "You can mark attendance only for active employees who directly report to you and are mapped to By Supervisor.");

            var staffIds = assignments
                .Where(item => parsedTimes.ContainsKey(item.PersonId))
                .Select(item => item.StaffId)
                .ToArray();
            var schedules = await _db.EmployeeTimingSchedules.AsNoTracking()
                .Where(item =>
                    staffIds.Contains(item.StaffId) &&
                    item.ScheduleDate == dto.AttendanceDate)
                .ToDictionaryAsync(item => item.StaffId, cancellationToken);

            foreach (var entry in entries)
            {
                var assignment = assignmentByPersonId[entry.PersonId];
                var isWorkingDay = SupervisorAttendanceTime.IsWorkingDay(
                    dto.AttendanceDate,
                    schedules.TryGetValue(assignment.StaffId, out var schedule) ? schedule.IsOn : null);
                if (!isWorkingDay)
                    throw new InvalidOperationException(
                        $"{assignment.FullName} is scheduled off on {dto.AttendanceDate:yyyy-MM-dd}. Turn the day on in Timing Chart before entering attendance.");
            }

            var targetPersonIds = entries.Select(item => item.PersonId).ToArray();
            var records = await _db.AttendanceRecords
                .Where(item =>
                    targetPersonIds.Contains(item.PersonId) &&
                    item.AttendanceDate == dto.AttendanceDate)
                .ToDictionaryAsync(item => item.PersonId, cancellationToken);
            var onsiteWorkModeId = await _db.AttendanceWorkModes.AsNoTracking()
                .Where(item => item.IsActive && item.Code == "ONSITE")
                .Select(item => (int?)item.Id)
                .FirstOrDefaultAsync(cancellationToken);
            var now = BusinessClock.Now(supervisor.TimeZoneId);

            foreach (var entry in entries)
            {
                var assignment = assignmentByPersonId[entry.PersonId];
                if (!records.TryGetValue(entry.PersonId, out var record))
                {
                    record = new AttendanceRecord
                    {
                        TenantId = supervisor.TenantId,
                        PersonId = entry.PersonId,
                        AttendanceDate = dto.AttendanceDate,
                        CreatedDate = now
                    };
                    _db.AttendanceRecords.Add(record);
                }

                var times = parsedTimes[entry.PersonId];
                record.AttendanceEntryTypeId = assignment.AttendanceEntryTypeId;
                record.AttendanceWorkModeId ??= onsiteWorkModeId;
                record.CheckInUtc = times.CheckIn;
                record.CheckOutUtc = times.CheckOut;
                record.TotalBreakMinutes = 0;
                record.BreakStartedUtc = null;
                record.SupervisorRecordedByUserId = identityUserId;
                record.SupervisorRecordedDate = now;
                record.SupervisorRemarks = string.IsNullOrWhiteSpace(entry.Remarks)
                    ? null
                    : entry.Remarks.Trim()[..Math.Min(entry.Remarks.Trim().Length, 1000)];
                record.ModifiedDate = now;
            }

            await _db.SaveChangesAsync(cancellationToken);
            await RecalculateAttendanceDependentsAsync(
                supervisor.TenantId,
                dto.AttendanceDate,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new SupervisorAttendanceSaveResultDto
            {
                AttendanceDate = dto.AttendanceDate,
                SavedEntries = entries.Count
            };
        });
    }

    public async Task<bool> CanViewHistoricalAttendanceAsync(
        string identityUserId, bool organizationWide, CancellationToken cancellationToken = default)
    {
        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        return access.CanViewPreviousMonths;
    }

    public async Task<bool> CanViewTeamHistoricalAttendanceAsync(
        string identityUserId, bool organizationWide, CancellationToken cancellationToken = default)
    {
        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        return access.CanViewPreviousMonths;
    }

    public async Task<AttendanceAccessDto> GetAttendanceAccessAsync(
        string identityUserId,
        bool organizationWide,
        CancellationToken cancellationToken = default) =>
        await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);

    private static void EnsureAttendanceModuleAccess(AttendanceAccessDto access)
    {
        if (!access.ModuleAccess)
            throw new UnauthorizedAccessException("Attendance module access is required.");
        if (!access.CanViewSelf && !access.CanViewEmployees && !access.CanViewAllEmployees)
            throw new UnauthorizedAccessException("No Attendance view permission is granted.");
    }

    private static void EnsureAllowedAttendancePeriod(AttendanceAccessDto access, DateOnly dateFrom, DateOnly dateTo, DateOnly today)
    {
        if (access.CanViewPreviousMonths) return;
        var currentMonthStart = new DateOnly(today.Year, today.Month, 1);
        var currentMonthEnd = currentMonthStart.AddMonths(1).AddDays(-1);
        if (!access.CanViewCurrentMonth)
            throw new InvalidOperationException("You are not allowed to view attendance for the selected period.");
        if (dateFrom < currentMonthStart || dateTo > currentMonthEnd)
            throw new InvalidOperationException("Employees can view attendance for the current month only.");
    }

    private static (bool OrganizationWide, bool SelfOnly) ResolveEmployeeScopeFlags(
        AttendanceAccessDto access,
        bool adminOrganizationWide,
        bool forceSelfOnly)
    {
        if (adminOrganizationWide || access.CanViewAllEmployees)
            return (OrganizationWide: true, SelfOnly: false);
        if (forceSelfOnly || !access.CanViewEmployees)
            return (OrganizationWide: false, SelfOnly: true);
        // Existing hierarchy path — ResolveAttendanceVisibilityAsync unchanged.
        return (OrganizationWide: false, SelfOnly: false);
    }

    private async Task<AttendanceAccessDto> ResolveAttendanceAccessAsync(
        string identityUserId,
        bool organizationWide,
        CancellationToken cancellationToken)
    {
        if (organizationWide)
        {
            return new AttendanceAccessDto
            {
                ModuleAccess = true,
                CanViewSelf = true,
                CanViewCurrentMonth = true,
                CanViewPreviousMonths = true,
                CanViewEmployees = true,
                CanViewAllEmployees = true
            };
        }

        var staffId = await _db.Persons.AsNoTracking()
            .Where(person => person.IdentityUserId == identityUserId && person.Staff != null)
            .Select(person => (Guid?)person.Staff!.StaffId)
            .FirstOrDefaultAsync(cancellationToken);

        if (!staffId.HasValue)
        {
            return new AttendanceAccessDto();
        }

        var keys = await _rbac.GetEffectivePermissionsAsync(staffId.Value);
        var keySet = keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var attendanceMenuIds = await _db.Menus.AsNoTracking()
            .Where(menu => menu.IsActive && AttendanceAccessKeys.AttendanceMenuRoutes.Contains(menu.Route))
            .Select(menu => menu.Id)
            .ToListAsync(cancellationToken);

        var hasModule = attendanceMenuIds.Any(menuId =>
            keySet.Contains($"MENU_{menuId}") ||
            keySet.Contains($"MENU_{menuId}_VIEW"));

        if (!hasModule)
            return new AttendanceAccessDto();

        var hasViewSelf = AttendanceAccessKeys.HasSuffix(keySet, AttendanceAccessKeys.ViewSelf);
        var hasCurrentMonth = AttendanceAccessKeys.HasSuffix(keySet, AttendanceAccessKeys.CurrentMonth);
        var hasPreviousMonths = AttendanceAccessKeys.HasSuffix(keySet, AttendanceAccessKeys.PreviousMonths);
        var hasOwnHistory = AttendanceAccessKeys.HasSuffix(keySet, AttendanceAccessKeys.LegacyOwnHistory)
            || AttendanceAccessKeys.HasSuffix(keySet, AttendanceAccessKeys.LegacyHistory);
        var hasTeamHistory = AttendanceAccessKeys.HasSuffix(keySet, AttendanceAccessKeys.LegacyTeamHistory);
        var hasViewEmployees = AttendanceAccessKeys.HasSuffix(keySet, AttendanceAccessKeys.ViewEmployees);
        var hasViewAllEmployees = AttendanceAccessKeys.HasSuffix(keySet, AttendanceAccessKeys.ViewAllEmployees);

        // Safe defaults: module VIEW already meant self + current month before these features existed.
        var canViewSelf = hasViewSelf || hasModule;
        var canViewCurrentMonth = hasCurrentMonth || hasModule;

        // Period: new flag OR legacy history grants (do not invent employee scope from OWN_HISTORY).
        var canViewPreviousMonths = hasPreviousMonths || hasOwnHistory || hasTeamHistory;

        // Employee scope: explicit grant, legacy TEAM_HISTORY, or existing hierarchy-eligible roles
        // so Supervisors/Managers keep subordinate visibility without a manual re-grant.
        var hierarchyEligible = await IsHierarchyEligibleForAttendanceAsync(identityUserId, cancellationToken);
        var canViewEmployees = hasViewEmployees || hasTeamHistory || hierarchyEligible;

        return new AttendanceAccessDto
        {
            ModuleAccess = true,
            CanViewSelf = canViewSelf,
            CanViewCurrentMonth = canViewCurrentMonth,
            CanViewPreviousMonths = canViewPreviousMonths,
            CanViewEmployees = canViewEmployees,
            CanViewAllEmployees = hasViewAllEmployees
        };
    }

    /// <summary>
    /// Mirrors the expansion gate inside ResolveAttendanceVisibilityAsync without changing that method:
    /// rank/scope that would include subordinates → treat as View Employees for backward compatibility.
    /// Agents (rank &lt; 200 and Self scope) remain self-only unless explicitly granted.
    /// </summary>
    private async Task<bool> IsHierarchyEligibleForAttendanceAsync(
        string identityUserId,
        CancellationToken cancellationToken)
    {
        var caller = await _db.Persons.AsNoTracking()
            .Where(person => person.IdentityUserId == identityUserId && person.IsActive)
            .Select(person => new
            {
                OrganizationId = person.Staff != null && person.Staff.Vacancy != null
                    ? (int?)person.Staff.Vacancy.OrganizationId
                    : null,
                JobTitle = person.Staff != null && person.Staff.Vacancy != null
                    ? (person.Staff.Vacancy.DesignationNav != null
                        ? person.Staff.Vacancy.DesignationNav.Name
                        : person.Staff.Vacancy.JobTitle)
                    : null,
                AttendanceScope = person.Staff != null &&
                    person.Staff.Vacancy != null &&
                    person.Staff.Vacancy.DesignationNav != null
                        ? person.Staff.Vacancy.DesignationNav.AttendanceVisibilityScope
                        : AttendanceVisibilityScope.Self
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (caller == null || !caller.OrganizationId.HasValue)
            return false;

        var callerRank = AttendanceRoleRank(caller.JobTitle);
        var derivedScope = callerRank switch
        {
            >= 300 => AttendanceVisibilityScope.OrganizationNodeAndDescendants,
            >= 200 => AttendanceVisibilityScope.OrganizationNode,
            _ => AttendanceVisibilityScope.Self
        };
        var effectiveScope = (AttendanceVisibilityScope)Math.Max(
            (int)caller.AttendanceScope,
            (int)derivedScope);
        return effectiveScope != AttendanceVisibilityScope.Self;
    }

    public async Task<AttendanceDeductionReportDto> GetDeductionReportAsync(
        string identityUserId,
        bool organizationWide,
        int year,
        int month,
        CancellationToken cancellationToken = default)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), "A valid deduction month is required.");

        var visibility = await ResolveAttendanceVisibilityAsync(
            identityUserId,
            organizationWide,
            selfOnly: !organizationWide,
            cancellationToken);

        await _finalization.RefreshPeriodAsync(
            visibility.TenantId,
            year,
            month,
            visibility.VisiblePersonIds,
            cancellationToken);

        await RepairStalePresentChargesFromRecordsAsync(
            visibility.TenantId,
            visibility.VisiblePersonIds.ToArray(),
            year,
            month,
            cancellationToken);

        try
        {
             var sqlRows = await _db.AttendanceDeductionReportRows
                .FromSqlRaw(
                    "EXEC dbo.usp_Attendance_DeductionReport @TenantId, @Year, @Month, @VisiblePersonIds",
                    new SqlParameter("@TenantId", visibility.TenantId),
                    new SqlParameter("@Year", year),
                    new SqlParameter("@Month", month),
                    new SqlParameter("@VisiblePersonIds", JsonSerializer.Serialize(visibility.VisiblePersonIds)))
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            var grossByPerson = await _grossSalary.ResolveAsync(
                year,
                month,
                sqlRows.Select(x => x.PersonId).Distinct().ToArray(),
                cancellationToken);

            return new AttendanceDeductionReportDto
            {
                Year = year,
                Month = month,
                Rows = sqlRows.Select(row =>
                {
                    grossByPerson.TryGetValue(row.PersonId, out var basis);
                    var grossSalary = basis?.GrossSalary ?? 0m;
                    // Payroll gross (CurrentPay + allowances + bonus). Fall back to SP basic/current rates.
                    var salaryBase = grossSalary;
                    if (salaryBase <= 0 && row.PerDay > 0 && row.FullMonthWorkingDays > 0)
                        salaryBase = Math.Round(row.PerDay * row.FullMonthWorkingDays, 2, MidpointRounding.AwayFromZero);
                    else if (salaryBase <= 0 && row.PerDay > 0 && row.MonthWorkingDays > 0)
                        salaryBase = Math.Round(row.PerDay * row.MonthWorkingDays, 2, MidpointRounding.AwayFromZero);

                    // The procedure resolves stable profile/pay-rule rates. Replacing
                    // these with a calendar-month divisor makes equal attendance
                    // shortages cost different amounts in short and long months.
                    var perDay = Math.Max(0m, row.PerDay);
                    var perHour = Math.Max(0m, row.PerHour);

                    // Short hrs = raw shortage. Hrs Adjust = AdjustAbsentDays × THIS employee's
                    // Map Attendance one-day hours (6/7/8/9/10…), not a blended month average.
                    var shortMinutes = Math.Max(0, row.NetShortMinutes);
                    var deductionMinutes = Math.Max(0, row.DeductibleMinutes);
                    // The procedure has already waived the configured absent days.
                    // Keep this as a display value only; a second subtraction here
                    // granted the employee twice the configured relief.
                    var adjustMinutes = Math.Max(0, row.AdjustedAbsentMinutes);

                    var grossDeduction = Math.Round((deductionMinutes / 60m) * perHour, 2, MidpointRounding.AwayFromZero);
                    var otBonus = row.IsOvertimeBonusActive
                        ? Math.Round((row.NetOvertimeMinutes / 60m) * perHour, 2, MidpointRounding.AwayFromZero)
                        : 0m;
                    var approvedAdj = row.IsAdjustmentApproved ? row.AdjustmentAmount : 0m;
                    // Net Deduction = Gross Deduction ± boss Adjustment amount (positive reduces, negative increases).
                    var netDeduct = Math.Max(0m, Math.Round(grossDeduction - approvedAdj, 2, MidpointRounding.AwayFromZero));

                    return new AttendanceDeductionRowDto
                    {
                        Id = row.Id,
                        PersonId = row.PersonId,
                        StaffId = row.StaffId,
                        StaffNumber = row.StaffNumber,
                        EmployeeName = row.EmployeeName,
                        JobTitle = row.JobTitle,
                        Department = row.Department,
                        Month = row.Month,
                        Year = row.Year,
                        PerDay = perDay,
                        PerHour = perHour,
                        MonthWorkingDays = row.MonthWorkingDays,
                        MonthWorkingMinutes = row.MonthWorkingMinutes,
                        MonthAttendanceMinutes = row.MonthAttendanceMinutes,
                        NetShortMinutes = shortMinutes,
                        LatePenaltyMinutes = row.LatePenaltyMinutes,
                        DeductibleMinutes = deductionMinutes,
                        NetOvertimeMinutes = row.NetOvertimeMinutes,
                        // Payroll still receives gross attendance charge + AdjustmentAmount separately.
                        NetDeduction = grossDeduction,
                        GrossSalary = salaryBase,
                        GrossDeduction = grossDeduction,
                        NetDeduct = netDeduct,
                        HrsDeduction = MinutesToWholeHours(deductionMinutes),
                        HrsAdjust = MinutesToWholeHours(adjustMinutes),
                        NStdHr = MinutesToWholeHours(row.MonthWorkingMinutes),
                        IsDeductionActive = true,
                        OvertimeBonusAmount = otBonus,
                        IsOvertimeApproved = row.IsOvertimeApproved,
                        IsOvertimeBonusActive = row.IsOvertimeBonusActive,
                        AdjustmentAmount = row.AdjustmentAmount,
                        IsAdjustmentApproved = row.IsAdjustmentApproved,
                        AdjustmentRemarks = row.AdjustmentRemarks,
                        FinalSalary = 0m,
                        PendingReviewDays = row.PendingReviewDays,
                        OpenDays = row.OpenDays,
                        LastFinalizedDate = row.LastFinalizedDate
                    };
                }).ToList()
            };
        }
        catch (SqlException ex) when (ex.Number == 2812)
        {
            throw new InvalidOperationException(
                "The attendance deduction report procedure is not installed. Apply pending database migrations before requesting deductions.", ex);
        }
    }

    private static int MinutesToWholeHours(int minutes) =>
        Math.Max(0, minutes) / 60;

    public async Task<MonthlyAttendanceChartDto> GetMonthlyChartAsync(
        string identityUserId, bool organizationWide, int year, int month,
        CancellationToken cancellationToken = default)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), "A valid monthly chart period is required.");

        var dateFrom = new DateOnly(year, month, 1);
        var dateTo = new DateOnly(year, month, DateTime.DaysInMonth(year, month));

        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        EnsureAllowedAttendancePeriod(access, dateFrom, dateTo, await ResolveTodayAsync(identityUserId, cancellationToken));
        var scope = ResolveEmployeeScopeFlags(access, organizationWide, forceSelfOnly: false);

        // Monthly Chart intentionally delegates to the same hierarchy boundary
        // as Daily Attendance. Admin organization-wide access and supervisor/job
        // rank visibility are therefore resolved in exactly one place.
        var report = await GetAttendanceReportAsync(
            identityUserId, scope.OrganizationWide, scope.SelfOnly, dateFrom, dateTo, cancellationToken);

        var visiblePersonIds = report.Rows.Select(row => row.PersonId).Distinct().ToList();
        var profilePhotos = await _db.Persons.AsNoTracking()
            .Where(person => visiblePersonIds.Contains(person.PersonId))
            .Select(person => new { person.PersonId, person.ProfilePhotoUrl })
            .ToDictionaryAsync(person => person.PersonId, person => person.ProfilePhotoUrl, cancellationToken);

        var employees = report.Rows
            .GroupBy(row => row.PersonId)
            .Select(group =>
            {
                var first = group.First();
                return new MonthlyAttendanceChartEmployeeDto
                {
                    PersonId = first.PersonId,
                    EmployeeNumber = first.EmployeeNumber,
                    FullName = first.EmployeeName,
                    PhotoUrl = profilePhotos.GetValueOrDefault(first.PersonId),
                    Department = first.Department,
                    Designation = first.Designation,
                    ReportingManager = first.ReportingManager,
                    IsCurrentUser = group.Any(row => row.IsCurrentUser),
                    Days = group
                        .OrderBy(row => row.Date)
                        .Select(row => new MonthlyAttendanceChartCellDto
                        {
                            AttendanceId = row.Id,
                            Date = row.Date,
                            AttendanceStatusId = row.AttendanceStatusId,
                            StatusCode = ResolveMonthlyChartStatusCode(row),
                            AttendanceStatus = row.AttendanceStatus,
                            StatusColorCode = row.StatusColorCode,
                            StatusFontColor = row.StatusFontColor,
                            StatusFontSize = row.StatusFontSize,
                            AttendanceType = row.AttendanceType,
                            WorkMode = row.WorkMode,
                            CheckInTime = row.CheckInTime,
                            CheckOutTime = row.CheckOutTime,
                            WorkingMinutes = row.WorkingMinutes,
                            LateMinutes = row.LateMinutes,
                            EarlyDepartureMinutes = row.EarlyDepartureMinutes,
                            OvertimeMinutes = row.OvertimeMinutes,
                            Present = row.Present,
                            Absent = row.Absent,
                            OnLeave = row.OnLeave,
                            Remote = row.Remote,
                            MissingCheckIn = row.MissingCheckIn,
                            MissingCheckOut = row.MissingCheckOut
                        })
                        .ToList()
                };
            })
            .OrderBy(employee => employee.FullName)
            .ToList();

        var legend = await GetAttendanceDisplayLegendAsync(cancellationToken);

        return new MonthlyAttendanceChartDto
        {
            Year = year,
            Month = month,
            DateFrom = dateFrom,
            DateTo = dateTo,
            DaysInMonth = DateTime.DaysInMonth(year, month),
            Summary = report.Summary,
            Legend = legend,
            Employees = employees
        };
    }

    private async Task<IReadOnlyList<MonthlyAttendanceChartLegendItemDto>> GetAttendanceDisplayLegendAsync(CancellationToken cancellationToken)
    {
        return (await GetAttendanceDisplayStyleMapAsync(cancellationToken)).Values.ToList();
    }

    private async Task<Dictionary<int, MonthlyAttendanceChartLegendItemDto>> GetAttendanceDisplayStyleMapByIdAsync(int tenantId, CancellationToken cancellationToken)
    {
        var query = from actionStatus in _db.PlatformSettingActionStatuses.AsNoTracking()
                    where actionStatus.Action.Name == "Attendance"
                    join crDb in _db.PlatformSettingStatusCrDbValues.AsNoTracking()
                        on actionStatus.StatusId equals crDb.StatusId into crDbGroup
                    from crDb in crDbGroup.DefaultIfEmpty()
                    select new MonthlyAttendanceChartLegendItemDto
                    {
                        Id = actionStatus.Id,
                        Code = crDb.DbValue ?? "",
                        StatusName = actionStatus.Status.Name,
                        ColorCode = actionStatus.Color != null ? actionStatus.Color.ColorCode : "#64748B",
                        FontColor = actionStatus.Color != null ? actionStatus.Color.FontColor : "#FFFFFF",
                        FontSize = "12px",
                        DisplayOrder = actionStatus.Id
                    };

        var legend = await query.ToListAsync(cancellationToken);

        return legend
            .GroupBy(item => item.Id)
            .ToDictionary(group => group.Key, group => group.First());
    }

    private async Task<Dictionary<string, MonthlyAttendanceChartLegendItemDto>> GetAttendanceDisplayStyleMapAsync(CancellationToken cancellationToken)
    {
        // Process Status on Settings / Configuration is the authoritative color mapping.
        // Legacy action-status IDs remain untouched; never interpret them as master status IDs.
        var query = from processStatus in _db.PlatformSettingProcessStatuses.AsNoTracking()
                    where processStatus.Process.Name == AttendanceStatusProcessName
                    join crDb in _db.PlatformSettingStatusCrDbValues.AsNoTracking()
                        on processStatus.StatusId equals crDb.StatusId into crDbGroup
                    from crDb in crDbGroup.DefaultIfEmpty()
                    select new MonthlyAttendanceChartLegendItemDto
                    {
                        Id = processStatus.StatusId,
                        // Missing CR/DB configuration must not hide a configured status/color.
                        Code = crDb.DbValue ?? processStatus.Status.Name,
                        StatusName = processStatus.Status.Name,
                        ColorCode = processStatus.Color != null ? processStatus.Color.ColorCode : "#64748B",
                        FontColor = processStatus.Color != null ? processStatus.Color.FontColor ?? "#000000" : "#FFFFFF",
                        FontSize = "12px",
                        DisplayOrder = processStatus.Id
                    };

        var legend = await query.ToListAsync(cancellationToken);

        return legend
            .GroupBy(item => item.StatusName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
    }

    private static bool TryGetAttendanceDisplayStyle(
        IReadOnlyDictionary<string, MonthlyAttendanceChartLegendItemDto> styles,
        string? code,
        out MonthlyAttendanceChartLegendItemDto? style)
    {
        style = null;
        if (string.IsNullOrWhiteSpace(code)) return false;
        if (styles.TryGetValue(code.Trim().ToUpperInvariant(), out var exact))
        {
            style = exact;
            return true;
        }
        return false;
    }

    private static string? ResolveMonthlyChartStatusCode(DailyAttendanceRowDto row)
    {
        return row.StatusCode?.Trim().ToUpperInvariant();
    }

    private async Task<DailyAttendanceReportDto> GetAttendanceReportAsync(
        string identityUserId, bool organizationWide, bool selfOnly, DateOnly dateFrom, DateOnly dateTo,
        CancellationToken cancellationToken)
    {
        await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
        if (dateFrom == default || dateTo == default || dateTo < dateFrom)
            throw new ArgumentOutOfRangeException(nameof(dateFrom), "A valid attendance date range is required.");
        if (dateTo.DayNumber - dateFrom.DayNumber > 366)
            throw new ArgumentOutOfRangeException(nameof(dateTo), "Attendance reports are limited to 367 days at a time.");

        var visibility = await ResolveAttendanceVisibilityAsync(
            identityUserId, organizationWide, selfOnly, cancellationToken);

        // Reports must not re-evaluate the entire requested range on every GET.
        // Historical days are owned by the hourly finalizer; only refresh the
        // live window (yesterday + today) that can still change.
        await EvaluateLiveStatusesAsync(visibility.TenantId, dateFrom, dateTo, cancellationToken);

        // The hierarchy is authorized above; row generation, date expansion and
        // attendance joins are performed set-wise by SQL Server.
        try
        {
            return await BuildDailyReportFromProcedureAsync(
                visibility.TenantId,
                visibility.CallerPersonId,
                visibility.VisiblePersonIds,
                visibility.People.ToDictionary(person => person.PersonId, person => person.FullName),
                dateFrom, dateTo, cancellationToken);
        }
        catch (SqlException ex) when (IsSqlCancellation(ex))
        {
            throw new OperationCanceledException("Attendance report was cancelled.", ex);
        }
        catch (SqlException ex) when (ex.Number == 2812)
        {
            throw new InvalidOperationException(
                "The set-based attendance report procedure is not installed. Apply pending database migrations before requesting reports.", ex);
        }
    }

    private async Task<DailyAttendanceReportDto> BuildDailyReportFromProcedureAsync(
        int tenantId,
        Guid callerPersonId,
        IReadOnlyCollection<Guid> visiblePersonIds,
        IReadOnlyDictionary<Guid, string> personNames,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken)
    {
        await _finalization.EnsureNonWorkingDayRecordsAsync(
            tenantId, dateFrom, dateTo, visiblePersonIds, cancellationToken);
        await _finalization.EnsureAbsentRecordsAsync(
            tenantId, dateFrom, dateTo, visiblePersonIds, cancellationToken);
        await _finalization.ExpireMissingCheckoutStatusesAsync(
            tenantId, dateFrom, dateTo, visiblePersonIds, cancellationToken);
        var sqlRows = await LoadDailyReportRowsAsync(
            tenantId,
            visiblePersonIds,
            dateFrom,
            dateTo,
            cancellationToken);

        var policy = await LoadReportPolicyAsync(tenantId, cancellationToken);
        var legendItems = await GetAttendanceDisplayStyleMapByIdAsync(tenantId, cancellationToken);
        var configuredStylesByName = (await GetAttendanceDisplayStyleMapAsync(cancellationToken)).Values
            .GroupBy(style => style.StatusName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var displayStylesByCode = legendItems.Values
            .Where(x => !string.IsNullOrWhiteSpace(x.Code))
            .GroupBy(x => x.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var ruleSettingsByEntryType = await _db.AttendanceRuleSettings.AsNoTracking()
            .Where(rule => rule.TenantId == tenantId && rule.IsActive && rule.IsApproved && rule.WorkingMinutes > 0)
            .GroupBy(rule => rule.AttendanceEntryTypeId)
            .Select(group => new
            {
                AttendanceEntryTypeId = group.Key,
                WorkingMinutes = group.Max(rule => rule.WorkingMinutes),
                CheckInAdjustMinutes = group.Max(rule => rule.CheckInAdjustMinutes),
                CheckOutAdjustMinutes = group.Max(rule => rule.CheckOutAdjustMinutes)
            })
            .ToDictionaryAsync(item => item.AttendanceEntryTypeId, cancellationToken);
        var recordIds = sqlRows
            .Where(row => row.Id.HasValue)
            .Select(row => row.Id!.Value)
            .Distinct()
            .ToArray();
        var verificationByRecordId = recordIds.Length == 0
            ? new Dictionary<long, AttendanceRecord>()
            : await _db.AttendanceRecords.AsNoTracking()
                .Where(record => recordIds.Contains(record.Id))
                .Include(record => record.VerificationStatus)
                    .ThenInclude(style => style!.Status)
                .Include(record => record.VerificationStatus)
                    .ThenInclude(style => style!.ColorStyle)
                .Include(record => record.ApprovalRequest)
                .ToDictionaryAsync(record => record.Id, cancellationToken);

        var rows = new List<DailyAttendanceRowDto>(sqlRows.Count);
        foreach (var source in sqlRows)
        {
            verificationByRecordId.TryGetValue(source.Id ?? 0, out var verification);
            var checkInLocal = source.CheckInUtc;
            var checkOutLocal = source.CheckOutUtc;
            var cameraCheckInLocal = source.CameraCheckInUtc;
            var cameraCheckOutLocal = source.CameraCheckOutUtc;
            var shiftWindow = ResolveShiftWindow(source.AttendanceDate, source.ShiftStartTime, source.ShiftEndTime);
            var hasValidClosedInterval = source.CheckInUtc.HasValue && source.CheckOutUtc.HasValue &&
                source.CheckOutUtc.Value >= source.CheckInUtc.Value;
            var working = hasValidClosedInterval
                ? Math.Max(0, (int)Math.Floor((source.CheckOutUtc!.Value - source.CheckInUtc!.Value).TotalMinutes) - (source.TotalBreakMinutes ?? 0))
                : 0;
            var statusName = source.StatusName ?? string.Empty;
            var statusCode = source.StatusCode;
            var isScheduledOff = statusCode is not null &&
                (statusCode.Equals("DO", StringComparison.OrdinalIgnoreCase) ||
                 statusCode.Equals("H", StringComparison.OrdinalIgnoreCase) ||
                 statusCode.Equals("HO", StringComparison.OrdinalIgnoreCase) ||
                 statusName.Equals("Holiday", StringComparison.OrdinalIgnoreCase) ||
                 statusName.Equals("Day Off", StringComparison.OrdinalIgnoreCase));
            // WHrs / RequiredMinutes follow the person's mapped (or scheduled) shift length.
            // AttendanceRuleSettings.WorkingMinutes is only a fallback when map times are missing —
            // do not force every staff onto the rule default (e.g. 9h) when their map is 6/7/8h.
            var shiftRequiredMinutes = ShiftMinutes(source.ShiftStartTime, source.ShiftEndTime);
            var ruleRequiredMinutes =
                source.AttendanceEntryTypeId.HasValue &&
                ruleSettingsByEntryType.TryGetValue(source.AttendanceEntryTypeId.Value, out var configuredRule)
                    ? configuredRule.WorkingMinutes
                    : 0;
            var required = isScheduledOff
                ? 0
                : ResolveRequiredWorkingMinutes(shiftRequiredMinutes, ruleRequiredMinutes);
            var late = !isScheduledOff && checkInLocal.HasValue
                ? Math.Max(0, (int)Math.Floor((checkInLocal.Value - shiftWindow.Start).TotalMinutes))
                : 0;
            var early = !isScheduledOff && checkOutLocal.HasValue
                ? Math.Max(0, (int)Math.Floor((shiftWindow.End - checkOutLocal.Value).TotalMinutes))
                : 0;
            var absentAfterShiftStartMinutes = source.AbsentAfterShiftStartMinutes ?? policy.AbsentAfterShiftStartMinutes;
            var earlyCheckoutAbsentMinutes = source.EarlyCheckoutAbsentAfterMinutes ?? policy.MissingCheckoutAfterShiftEndMinutes;
            var missingCheckoutAfterMinutes = source.MissingCheckoutAfterShiftEndMinutes ?? policy.MissingCheckoutAfterShiftEndMinutes;
            var nowLocal = BusinessClock.Now(source.TimeZoneId);
            var checkInAbsentDeadline = shiftWindow.Start.AddMinutes(absentAfterShiftStartMinutes);
            var checkoutMissingDeadline = shiftWindow.End.AddMinutes(missingCheckoutAfterMinutes);
            var exactStatusName = source.StatusName?.Trim();
            var exactStatusCode = source.StatusCode?.Trim().ToUpperInvariant();
            var isNotRequired = source.AttendanceEntryType?.Equals("Not Required", StringComparison.OrdinalIgnoreCase) == true ||
                source.AttendanceEntryType?.Equals("NONE", StringComparison.OrdinalIgnoreCase) == true;
            var isExcusedStatus = exactStatusName is not null &&
                (exactStatusName.Equals("Leave", StringComparison.OrdinalIgnoreCase) ||
                 exactStatusName.Equals("Short Leave", StringComparison.OrdinalIgnoreCase) ||
                 exactStatusName.Equals("Holiday", StringComparison.OrdinalIgnoreCase) ||
                 exactStatusName.Equals("Day Off", StringComparison.OrdinalIgnoreCase) ||
                 exactStatusName.Equals("Not Required", StringComparison.OrdinalIgnoreCase));
            var missingCheckIn = !source.CheckInUtc.HasValue &&
                !isNotRequired && !isExcusedStatus &&
                !isScheduledOff &&
                nowLocal >= checkInAbsentDeadline;
            var missingCheckOut = source.CheckInUtc.HasValue &&
                !source.CheckOutUtc.HasValue &&
                !isNotRequired && !isExcusedStatus &&
                !isScheduledOff &&
                nowLocal >= checkoutMissingDeadline;
            var todayLocal = DateOnly.FromDateTime(nowLocal);
            var isRemoteAttendance = source.AttendanceWorkMode?.Equals("Remote", StringComparison.OrdinalIgnoreCase) == true;

            MonthlyAttendanceChartLegendItemDto displayStyle = null;
            if (!source.IsCanonicalStatus && source.AttendanceStatusId.HasValue)
            {
                legendItems.TryGetValue(source.AttendanceStatusId.Value, out displayStyle);
            }

            if (!source.IsCanonicalStatus && displayStyle == null &&
                TryGetAttendanceDisplayStyle(displayStylesByCode, exactStatusCode, out var styleByCode))
            {
                displayStyle = styleByCode;
            }

            var displayName = displayStyle?.StatusName?.Trim() ?? exactStatusName ?? exactStatusCode ?? "-";
            // The SQL report expands every visible employee/date, including days
            // without an AttendanceRecord. Derive the canonical visible state from
            // the same rule deadlines so missing rows do not render as a blank.
            if (missingCheckIn)
                displayName = "Absent";
            else if (missingCheckOut)
                displayName = "Pending Review";
            else if (displayName == "-" && hasValidClosedInterval)
                displayName = "Present";

            var displayColor = displayStyle?.ColorCode ?? source.StatusColorCode;
            var displayFontColor = displayStyle?.FontColor ?? source.StatusFontColor;
            var displayFontSize = displayStyle?.FontSize ?? source.StatusFontSize ?? "12px";
            if (configuredStylesByName.TryGetValue(displayName, out var configuredStyle))
            {
                // Apply only presentation. Preserve the entry's ID, status, punches and calculations.
                displayColor = configuredStyle.ColorCode;
                displayFontColor = configuredStyle.FontColor;
                displayFontSize = configuredStyle.FontSize;
            }
            var displayCode = configuredStylesByName.TryGetValue(displayName, out var effectiveStyle)
                ? effectiveStyle.Code?.Trim().ToUpperInvariant()
                : displayStyle?.Code?.Trim().ToUpperInvariant() ?? exactStatusCode;
            var hasCameraCheckIn = cameraCheckInLocal.HasValue;
            var hasCameraCheckOut = cameraCheckOutLocal.HasValue;
            var hasValidCameraInterval = hasCameraCheckIn && hasCameraCheckOut &&
                cameraCheckOutLocal!.Value >= cameraCheckInLocal!.Value;
            var invalidCameraInterval = hasCameraCheckOut &&
                (!hasCameraCheckIn || cameraCheckOutLocal!.Value < cameraCheckInLocal!.Value);
            var cameraWorkingMinutes = hasValidCameraInterval
                ? Math.Max(0, (int)Math.Floor((cameraCheckOutLocal!.Value - cameraCheckInLocal!.Value).TotalMinutes))
                : 0;
            var rawCameraLateMinutes = !isScheduledOff && hasCameraCheckIn
                ? Math.Max(0, (int)Math.Floor((cameraCheckInLocal!.Value - shiftWindow.Start).TotalMinutes))
                : 0;
            var cameraCheckInAdjustMinutes =
                source.AttendanceEntryTypeId.HasValue &&
                ruleSettingsByEntryType.TryGetValue(source.AttendanceEntryTypeId.Value, out var cameraRule)
                    ? cameraRule.CheckInAdjustMinutes
                    : policy.OnTimeGraceMinutesAfter;
            var cameraCheckOutAdjustMinutes =
                source.AttendanceEntryTypeId.HasValue &&
                ruleSettingsByEntryType.TryGetValue(source.AttendanceEntryTypeId.Value, out var cameraCheckoutRule)
                    ? cameraCheckoutRule.CheckOutAdjustMinutes
                    : policy.FullDayToleranceMinutes;
            var cameraLateMinutes = rawCameraLateMinutes <= cameraCheckInAdjustMinutes
                ? 0
                : rawCameraLateMinutes;
            var rawCameraEarlyDepartureMinutes = !isScheduledOff && hasCameraCheckOut
                ? Math.Max(0, (int)Math.Floor((shiftWindow.End - cameraCheckOutLocal!.Value).TotalMinutes))
                : 0;
            var cameraShortMinutes = hasCameraCheckOut && required > 0
                ? Math.Max(0, required - cameraWorkingMinutes)
                : 0;
            var cameraEarlyDepartureMinutes =
                rawCameraEarlyDepartureMinutes <= cameraCheckOutAdjustMinutes &&
                cameraShortMinutes <= cameraCheckOutAdjustMinutes
                    ? 0
                    : Math.Max(rawCameraEarlyDepartureMinutes, cameraShortMinutes);
            var cameraRequiredCompletionMinutes = Math.Max(0, required - cameraCheckOutAdjustMinutes);
            var cameraMissingCheckoutExpired = hasCameraCheckIn && !hasCameraCheckOut &&
                !isScheduledOff && nowLocal >= checkoutMissingDeadline;
            var cameraMissingCheckInExpired = !hasCameraCheckIn &&
                !isScheduledOff && nowLocal >= checkInAbsentDeadline;
            var checkInDifference = hasCameraCheckIn && checkInLocal.HasValue
                ? Math.Abs((int)Math.Round((cameraCheckInLocal!.Value - checkInLocal.Value).TotalMinutes))
                : (int?)null;
            var checkOutDifference = hasCameraCheckOut && checkOutLocal.HasValue
                ? Math.Abs((int)Math.Round((cameraCheckOutLocal!.Value - checkOutLocal.Value).TotalMinutes))
                : (int?)null;
            var cameraSystemDifferenceMinutes = new[] { checkInDifference, checkOutDifference }
                .Where(value => value.HasValue)
                .Select(value => value!.Value)
                .DefaultIfEmpty()
                .Max();
            var hasCameraSystemComparison = checkInDifference.HasValue || checkOutDifference.HasValue;
            MonthlyAttendanceChartLegendItemDto? cameraDisplayStyle = null;

            if (isNotRequired || isRemoteAttendance)
            {
                cameraDisplayStyle = null;
            }
            else if (source.CameraAttendanceStatusId.HasValue &&
                legendItems.TryGetValue(source.CameraAttendanceStatusId.Value, out var cameraStyleById))
            {
                cameraDisplayStyle = cameraStyleById;
            }

            if (cameraDisplayStyle == null &&
                TryGetAttendanceDisplayStyle(displayStylesByCode, source.CameraStatusCode, out var cameraStyleByCode))
            {
                cameraDisplayStyle = cameraStyleByCode;
            }

            var cameraStatusName = (isNotRequired || isRemoteAttendance)
                ? "-"
                : cameraDisplayStyle?.StatusName?.Trim() ?? source.CameraStatusName?.Trim() ?? source.CameraStatusCode?.Trim();
            var cameraStatusCode = (isNotRequired || isRemoteAttendance)
                ? null
                : cameraDisplayStyle?.Code?.Trim().ToUpperInvariant() ?? source.CameraStatusCode?.Trim().ToUpperInvariant();
            var cameraStatusColorCode = (isNotRequired || isRemoteAttendance)
                ? null
                : cameraDisplayStyle?.ColorCode ?? source.CameraStatusColorCode;
            var cameraStatusFontColor = (isNotRequired || isRemoteAttendance)
                ? null
                : cameraDisplayStyle?.FontColor ?? source.CameraStatusFontColor;
            if (!string.IsNullOrWhiteSpace(cameraStatusName) &&
                configuredStylesByName.TryGetValue(cameraStatusName, out var configuredCameraStyle))
            {
                cameraStatusColorCode = configuredCameraStyle.ColorCode;
                cameraStatusFontColor = configuredCameraStyle.FontColor;
            }
            var verifiedWorkingMinutes =
                verification?.EffectiveCheckInUtc is DateTime effectiveStart &&
                verification.EffectiveCheckOutUtc is DateTime effectiveEnd &&
                effectiveEnd >= effectiveStart
                    ? Math.Max(0, (int)Math.Floor((effectiveEnd - effectiveStart).TotalMinutes) - (source.TotalBreakMinutes ?? 0))
                    : 0;

            rows.Add(new DailyAttendanceRowDto
            {
                Id = source.Id,
                PersonId = source.PersonId,
                EmployeeNumber = source.EmployeeNumber,
                EmployeeName = source.EmployeeName,
                Department = source.Department,
                Designation = source.Designation,
                ReportingManager = source.ReportsToPersonId.HasValue && personNames.TryGetValue(source.ReportsToPersonId.Value, out var manager) ? manager : null,
                Date = source.AttendanceDate,
                AttendanceType = source.AttendanceEntryType ?? statusName,
                AttendanceEntryTypeId = source.AttendanceEntryTypeId,
                AttendanceWorkModeId = source.AttendanceWorkModeId,
                WorkMode = source.AttendanceWorkMode,
                CheckInTime = checkInLocal?.ToString("HH:mm"),
                CheckOutTime = checkOutLocal?.ToString("HH:mm"),
                CameraCheckInTime = cameraCheckInLocal?.ToString("HH:mm"),
                CameraCheckOutTime = cameraCheckOutLocal?.ToString("HH:mm"),
                CameraAttendanceStatus = cameraStatusName,
                CameraAttendanceStatusCode = cameraStatusCode,
                CameraAttendanceStatusColorCode = cameraStatusColorCode,
                CameraAttendanceStatusFontColor = cameraStatusFontColor,
                CameraWorkingMinutes = cameraWorkingMinutes,
                CameraLateMinutes = cameraLateMinutes,
                CameraEarlyDepartureMinutes = cameraEarlyDepartureMinutes,
                CameraSystemDifferenceMinutes = hasCameraSystemComparison ? cameraSystemDifferenceMinutes : null,
                EffectiveCheckInTime = verification?.EffectiveCheckInUtc?.ToString("HH:mm"),
                EffectiveCheckOutTime = verification?.EffectiveCheckOutUtc?.ToString("HH:mm"),
                VerificationStatusId = verification?.VerificationStatusId,
                VerificationStatus = verification?.VerificationStatus?.Status?.StatusName,
                VerificationStatusCode = verification?.VerificationStatus?.Code,
                VerificationColorCode = verification?.VerificationStatus?.ColorStyle?.ColorCode,
                VerificationFontColor = verification?.VerificationStatus?.ColorStyle?.FontColor,
                HasVerificationAnomaly = verification?.HasVerificationAnomaly == true,
                VerificationDifferenceMinutes = verification?.VerificationDifferenceMinutes,
                VerifiedWorkingMinutes = verifiedWorkingMinutes,
                ApprovalRequestId = verification?.ApprovalRequestId,
                ApprovalStatusCode = verification?.ApprovalRequest?.StatusCode,
                WorkingMinutes = working,
                LateMinutes = late,
                EarlyDepartureMinutes = early,
                OvertimeMinutes = source.CheckOutUtc.HasValue ? Math.Max(0, working - required) : 0,
                AttendanceStatusId = source.AttendanceStatusId,
                AttendanceStatus = displayName,
                StatusCode = displayCode,
                StatusColorCode = displayColor,
                StatusFontColor = displayFontColor,
                StatusFontSize = displayFontSize,
                IsCurrentUser = source.PersonId == callerPersonId,
                BreakMinutes = source.TotalBreakMinutes ?? 0,
                RequiredMinutes = required,
                IsWorkingDay = !isScheduledOff,
                ShiftStartTime = source.ShiftStartTime,
                ShiftEndTime = source.ShiftEndTime,
                Present = !isNotRequired && string.Equals(displayName, "Present", StringComparison.OrdinalIgnoreCase),
                Absent = !isNotRequired && (string.Equals(displayName, "Absent", StringComparison.OrdinalIgnoreCase) || !source.IsCanonicalStatus && source.AttendanceStatusId == policy.PlatformAbsentStatusId),
                OnLeave = !isNotRequired && (string.Equals(displayName, "Leave", StringComparison.OrdinalIgnoreCase) || string.Equals(displayName, "Short Leave", StringComparison.OrdinalIgnoreCase)),
                Remote = string.Equals(source.AttendanceWorkMode?.Trim(), "Remote", StringComparison.OrdinalIgnoreCase),
                MissingCheckIn = missingCheckIn,
                MissingCheckOut = missingCheckOut,
                Comments = verification?.SupervisorRemarks ?? verification?.CameraRemarks
            });
        }

        foreach (var group in rows.GroupBy(r => r.PersonId))
        {
            int cumulativeRequired = 0;
            int cumulativeWorking = 0;
            foreach (var row in group.OrderBy(r => r.Date))
            {
                cumulativeRequired += row.RequiredMinutes;
                cumulativeWorking += row.WorkingMinutes;
                row.CumulativeRequiredMinutes = cumulativeRequired;
                row.CumulativeWorkingMinutes = cumulativeWorking;
                row.CrDbMinutes = row.WorkingMinutes - row.RequiredMinutes;
            }
        }

        return new DailyAttendanceReportDto { DateFrom = dateFrom, DateTo = dateTo, Rows = rows, Summary = BuildDailyAttendanceSummary(rows) };
    }

    private static DailyAttendanceSummaryDto BuildDailyAttendanceSummary(IReadOnlyCollection<DailyAttendanceRowDto> rows) => new()
    {
        TotalEmployees = rows.Select(row => row.PersonId).Distinct().Count(),
        Present = rows.Count(row => row.Present),
        Absent = rows.Count(row => row.Absent),
        Late = rows.Count(row => row.LateMinutes > 0),
        OnLeave = rows.Count(row => row.OnLeave),
        Remote = rows.Count(row => row.Remote),
        MissingCheckIn = rows.Count(row => row.MissingCheckIn),
        MissingCheckOut = rows.Count(row => row.MissingCheckOut),
        TotalWorkingMinutes = rows.Sum(row => row.WorkingMinutes),
        TotalOvertimeMinutes = rows.Sum(row => row.OvertimeMinutes)
    };

    private async Task<List<AttendanceDailyReportRow>> LoadDailyReportRowsAsync(
        int tenantId,
        IReadOnlyCollection<Guid> visiblePersonIds,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken)
    {
        var previousTimeout = _db.Database.GetCommandTimeout();
        _db.Database.SetCommandTimeout(Math.Max(previousTimeout ?? 30, 120));

        try
        {
            return await CreateDailyReportQuery(tenantId, visiblePersonIds, dateFrom, dateTo)
                .ToListAsync(cancellationToken);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("StatusFontSize", StringComparison.OrdinalIgnoreCase))
        {
            AttendanceRecordSchema.ResetCameraReportSchema();
            await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
            return await CreateDailyReportQuery(tenantId, visiblePersonIds, dateFrom, dateTo)
                .ToListAsync(cancellationToken);
        }
        catch (SqlException ex) when (IsSqlClientCanceledCommand(ex) && !cancellationToken.IsCancellationRequested)
        {
            return await CreateDailyReportQuery(tenantId, visiblePersonIds, dateFrom, dateTo)
                .ToListAsync(CancellationToken.None);
        }
        finally
        {
            _db.Database.SetCommandTimeout(previousTimeout);
        }
    }

    private IQueryable<AttendanceDailyReportRow> CreateDailyReportQuery(
        int tenantId,
        IReadOnlyCollection<Guid> visiblePersonIds,
        DateOnly dateFrom,
        DateOnly dateTo) =>
        _db.AttendanceDailyReportRows
            .FromSqlRaw(
                "EXEC dbo.usp_Attendance_DailyReport @TenantId, @DateFrom, @DateTo, @VisiblePersonIds",
                new SqlParameter("@TenantId", tenantId),
                new SqlParameter("@DateFrom", dateFrom.ToDateTime(TimeOnly.MinValue)),
                new SqlParameter("@DateTo", dateTo.ToDateTime(TimeOnly.MinValue)),
                new SqlParameter("@VisiblePersonIds", JsonSerializer.Serialize(visiblePersonIds)))
            .AsNoTracking();

    private static bool IsSqlClientCanceledCommand(SqlException ex) =>
        ex.Message.Contains("Operation canceled by user", StringComparison.OrdinalIgnoreCase) ||
        ex.Errors.Cast<SqlError>().Any(error =>
            error.Message.Contains("Operation canceled by user", StringComparison.OrdinalIgnoreCase));

    private async Task<EffectiveTiming> ResolveEffectiveTimingAsync(
        Person person,
        DateOnly date,
        EffectiveAttendanceRule? attendanceRule,
        CancellationToken cancellationToken)
    {
        var schedule = await _db.EmployeeTimingSchedules.AsNoTracking()
            .Include(item => item.HolidayType)
            .FirstOrDefaultAsync(item =>
                item.Staff.PersonId == person.PersonId && item.ScheduleDate == date,
                cancellationToken);
        if (schedule != null)
            return new EffectiveTiming(
                schedule.IsOn,
                schedule.HolidayType.ValueCode,
                schedule.TimeFrom ?? attendanceRule?.TimeFrom ?? person.ShiftStartTime,
                schedule.TimeTo ?? attendanceRule?.TimeTo ?? person.ShiftEndTime);

        // Weekends remain off by default. An explicit employee Timing Chart
        // schedule may turn the day on, which is required for manual supervisor
        // attendance and the shared attendance/deduction calculation pipeline.
        if (date.DayOfWeek == DayOfWeek.Saturday)
            return new EffectiveTiming(false, DayOffCode, null, null);
        if (date.DayOfWeek == DayOfWeek.Sunday)
            return new EffectiveTiming(false, HolidayCode, null, null);

        return new EffectiveTiming(
            true,
            WorkingDayCode,
            attendanceRule?.TimeFrom ?? person.ShiftStartTime,
            attendanceRule?.TimeTo ?? person.ShiftEndTime);
    }

    private async Task<EffectiveAttendanceRule?> ResolveAttendanceRuleAsync(
        Person person,
        CancellationToken cancellationToken) =>
        await (
            from mapRule in _db.AttendanceMapRules.AsNoTracking()
            join ruleSetting in _db.AttendanceRuleSettings.AsNoTracking()
                on new { mapRule.TenantId, mapRule.AttendanceEntryTypeId }
                equals new { ruleSetting.TenantId, ruleSetting.AttendanceEntryTypeId }
                into settingJoin
            from setting in settingJoin
                .Where(item => item.IsActive && item.IsApproved)
                .DefaultIfEmpty()
            where
                mapRule.TenantId == person.TenantId &&
                mapRule.Staff.PersonId == person.PersonId
            select new EffectiveAttendanceRule(
                mapRule.AttendanceEntryTypeId,
                mapRule.AttendanceEntryType.Code,
                mapRule.AttendanceEntryType.Name,
                mapRule.AttendanceEntryType.IsActive,
                mapRule.ShiftCode,
                mapRule.TimeFrom,
                mapRule.TimeTo,
                mapRule.IsOpenAttendance,
                setting != null ? setting.WorkingMinutes : null,
                setting != null ? setting.BeforeCheckInMinutes : null,
                setting != null ? setting.AfterCheckOutMinutes : null,
                setting != null ? setting.CheckInAdjustMinutes : null,
                setting != null ? setting.CheckOutAdjustMinutes : null,
                setting != null ? setting.AbsentAfterShiftStartMinutes : null,
                setting != null ? setting.EarlyCheckoutAbsentAfterMinutes : null,
                setting != null ? setting.MissingCheckoutAfterShiftEndMinutes : null,
                setting != null ? setting.AccountLockAbsentDays : null,
                setting != null ? setting.WeekendChargeValue : null,
                setting != null ? setting.AdjustAbsentDays : null,
                setting != null ? setting.Id : null,
                setting != null ? setting.ExtremeLateAfterMinutes : null,
                setting != null ? setting.ExtremeEarlyDepartureAfterMinutes : null,
                setting != null ? setting.PlatformLateStatusId : null,
                setting != null ? setting.PlatformExtremeLateStatusId : null,
                setting != null ? setting.PlatformEarlyDepartureStatusId : null,
                setting != null ? setting.PlatformExtremeEarlyDepartureStatusId : null))
            .SingleOrDefaultAsync(cancellationToken);

    private static void EnsurePortalCheckInAllowed(EffectiveAttendanceRule attendanceRule)
    {
        var reason = PortalCheckInRestriction(attendanceRule);
        if (reason != null) throw new InvalidOperationException(reason);
    }

    private static string? PortalCheckInRestriction(EffectiveAttendanceRule? attendanceRule)
    {
        if (attendanceRule == null)
            return "Attendance rule is not configured. Ask an attendance administrator to map your attendance type and shift.";
        if (!attendanceRule.EntryTypeIsActive)
            return "The mapped attendance type is inactive. Ask an attendance administrator to update it.";
        if (!attendanceRule.RuleSettingId.HasValue)
            return "Your mapped attendance rule must be active and approved in Attendance Rules before check-in/check-out.";

        return attendanceRule.EntryTypeCode switch
        {
            "CHECK" or "CHECK_IN_OUT" or "CHECKIN_OUT" or "REMOTE" => null,
            "LOGIN" => "Attendance is recorded through system login.",
            "MACHINE" => "Attendance is recorded through the attendance machine.",
            "CAMERA" => "Attendance is recorded through the camera system.",
            "STAFF_GUARD" => "Attendance is recorded by attendance staff.",
            "SYSTEM_IP" => "Attendance is recorded through the approved system/IP.",
            "NONE" => "Attendance is not required for this rule.",
            "BY_SUPERVISOR" => "Attendance is recorded by your supervisor.",
            _ => "This attendance type does not support portal check-in."
        };
    }

    private sealed record EffectiveTiming(
        bool IsOn,
        string HolidayType,
        string? TimeFrom,
        string? TimeTo);

    private sealed record EffectiveAttendanceRule(
        int AttendanceEntryTypeId,
        string EntryTypeCode,
        string EntryTypeName,
        bool EntryTypeIsActive,
        string ShiftCode,
        string TimeFrom,
        string TimeTo,
        bool IsOpenAttendance,
        int? WorkingMinutes,
        int? BeforeCheckInMinutes,
        int? AfterCheckOutMinutes,
        int? CheckInAdjustMinutes,
        int? CheckOutAdjustMinutes,
        int? AbsentAfterShiftStartMinutes,
        int? EarlyCheckoutAbsentAfterMinutes,
        int? MissingCheckoutAfterShiftEndMinutes,
        int? AccountLockAbsentDays,
        decimal? WeekendChargeValue,
        int? AdjustAbsentDays,
        int? RuleSettingId,
        int? ExtremeLateAfterMinutes,
        int? ExtremeEarlyDepartureAfterMinutes,
        int? PlatformLateStatusId,
        int? PlatformExtremeLateStatusId,
        int? PlatformEarlyDepartureStatusId,
        int? PlatformExtremeEarlyDepartureStatusId);

    private sealed record CheckInContext(
        DateOnly AttendanceDate,
        EffectiveTiming Timing,
        (DateTime Start, DateTime End) ShiftWindow);

    private sealed record ValidatedTimingSchedule(
        int HolidayTypeId,
        string HolidayTypeCode,
        string? TimeFrom,
        string? TimeTo,
        bool IsOn,
        int WorkingMinutes);

    private async Task<TimingChartEmployeeContext> GetEditableTimingChartEmployeeAsync(
        string identityUserId,
        bool organizationWide,
        Guid staffId,
        CancellationToken cancellationToken)
    {
        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        var scope = ResolveEmployeeScopeFlags(access, organizationWide, forceSelfOnly: false);
        var visibility = await ResolveAttendanceVisibilityAsync(
            identityUserId, scope.OrganizationWide, scope.SelfOnly, cancellationToken);
        var employee = await GetTimingChartEmployeeAsync(staffId, cancellationToken);
        var canEdit = visibility.VisiblePersonIds.Contains(employee.PersonId) &&
            (scope.OrganizationWide || employee.PersonId != visibility.CallerPersonId);
        if (!canEdit)
            throw new InvalidOperationException("Only an authorized head can update this employee's Timing Chart.");

        return employee;
    }

    private async Task<ValidatedTimingSchedule> ValidateTimingScheduleAsync(
        TimingChartEmployeeContext employee,
        int holidayTypeId,
        string? timeFromInput,
        string? timeToInput,
        bool isOn,
        CancellationToken cancellationToken)
    {
        var holidayType = await _db.AppLookupValues.AsNoTracking()
            .Where(value =>
                value.IsActive &&
                value.LookupType != null &&
                value.LookupType.IsActive &&
                value.LookupType.LookupTypeCode == TimingHolidayTypeLookupCode &&
                value.LookupValueId == holidayTypeId)
            .Select(value => new { value.LookupValueId, value.ValueCode })
            .SingleOrDefaultAsync(cancellationToken);
        if (holidayType == null)
            throw new InvalidOperationException("Select a valid active Work Type.");

        string? timeFrom = null;
        string? timeTo = null;
        var holidayTypeCode = holidayType.ValueCode;
        var effectiveHolidayTypeId = holidayType.LookupValueId;
        var workingMinutes = 0;
        if (isOn)
        {
            if (!TryNormalizeTime(timeFromInput ?? employee.DefaultTimeFrom, out timeFrom) ||
                !TryNormalizeTime(timeToInput ?? employee.DefaultTimeTo, out timeTo))
                throw new InvalidOperationException("Time From and Time To are required in HH:mm format for an On day.");
            if (timeFrom == timeTo)
                throw new InvalidOperationException("Time From and Time To cannot be the same.");
            if (holidayTypeCode == DayOffCode)
            {
                var workingDay = await GetTimingHolidayTypeByCodeAsync(WorkingDayCode, cancellationToken);
                effectiveHolidayTypeId = workingDay.LookupValueId;
                holidayTypeCode = workingDay.ValueCode;
            }
            workingMinutes = ShiftMinutes(timeFrom!, timeTo!);
        }
        else if (holidayTypeCode == WorkingDayCode)
        {
            var dayOff = await GetTimingHolidayTypeByCodeAsync(DayOffCode, cancellationToken);
            effectiveHolidayTypeId = dayOff.LookupValueId;
            holidayTypeCode = dayOff.ValueCode;
        }

        return new ValidatedTimingSchedule(effectiveHolidayTypeId, holidayTypeCode, timeFrom, timeTo, isOn, workingMinutes);
    }

    private async Task<(int LookupValueId, string ValueCode, string DisplayText)> GetTimingHolidayTypeByCodeAsync(
        string holidayTypeCode,
        CancellationToken cancellationToken)
    {
        var holidayType = await _db.AppLookupValues.AsNoTracking()
            .Where(value =>
                value.IsActive &&
                value.LookupType != null &&
                value.LookupType.IsActive &&
                value.LookupType.LookupTypeCode == TimingHolidayTypeLookupCode &&
                value.ValueCode == holidayTypeCode)
            .Select(value => new { value.LookupValueId, value.ValueCode, value.DisplayText })
            .SingleOrDefaultAsync(cancellationToken);
        return holidayType == null
            ? throw new InvalidOperationException($"Timing holiday type '{holidayTypeCode}' is not configured.")
            : (holidayType.LookupValueId, holidayType.ValueCode, holidayType.DisplayText);
    }

    private async Task<TimingChartEmployeeContext> GetTimingChartEmployeeAsync(
        Guid staffId,
        CancellationToken cancellationToken) =>
        await _db.StaffDirectoryRows.AsNoTracking()
            .Where(staff =>
                staff.StaffId == staffId &&
                staff.IsPersonActive)
            .Select(staff => new TimingChartEmployeeContext
            {
                TenantId = staff.TenantId,
                StaffId = staff.StaffId,
                PersonId = staff.PersonId,
                FullName = staff.FullName,
                EmployeeId = staff.EmployeeId,
                Department = staff.Department,
                DefaultTimeFrom = staff.ShiftStartTime,
                DefaultTimeTo = staff.ShiftEndTime
            })
            .FirstOrDefaultAsync(cancellationToken)
        ?? throw new KeyNotFoundException("The selected employee was not found in your organization.");

    private async Task<IReadOnlyList<TimingChartHolidayTypeDto>> GetTimingHolidayTypesAsync(
        CancellationToken cancellationToken)
    {
        var values = await _db.AppLookupValues.AsNoTracking()
            .Where(value =>
                value.IsActive &&
                value.LookupType != null &&
                value.LookupType.IsActive &&
                value.LookupType.LookupTypeCode == TimingHolidayTypeLookupCode)
            .OrderBy(value => value.SortOrder)
            .Select(value => new { value.LookupValueId, value.ValueCode, value.DisplayText, value.MetadataJson })
            .ToListAsync(cancellationToken);

        return values.Select(value => new TimingChartHolidayTypeDto
        {
            Id = value.LookupValueId,
            Code = value.ValueCode,
            Name = value.DisplayText,
            DefaultIsOn = ReadDefaultIsOn(value.MetadataJson)
        }).ToList();
    }

    private static bool ReadDefaultIsOn(string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson)) return true;
        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            return !document.RootElement.TryGetProperty("defaultIsOn", out var value) ||
                value.ValueKind != JsonValueKind.False;
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static TimingChartScheduleRowDto MapTimingChartSchedule(
        TimingChartEmployeeContext employee,
        EmployeeTimingSchedule? schedule,
        DateOnly date,
        IReadOnlyDictionary<string, TimingChartHolidayTypeDto> holidayTypesByCode)
    {
        var defaultHolidayType = date.DayOfWeek switch
        {
            DayOfWeek.Saturday => DayOffCode,
            DayOfWeek.Sunday => HolidayCode,
            _ => WorkingDayCode
        };
        var isOn = SupervisorAttendanceTime.IsWorkingDay(date, schedule?.IsOn);
        var holidayType = schedule?.HolidayType?.ValueCode ?? defaultHolidayType;
        holidayTypesByCode.TryGetValue(holidayType, out var holidayTypeInfo);
        var holidayTypeId = schedule?.HolidayTypeId ?? holidayTypeInfo?.Id ?? 0;
        var timeFrom = isOn ? schedule?.TimeFrom ?? employee.DefaultTimeFrom : null;
        var timeTo = isOn ? schedule?.TimeTo ?? employee.DefaultTimeTo : null;
        var workingMinutes = isOn && timeFrom != null && timeTo != null
            ? schedule?.WorkingMinutes > 0 ? schedule.WorkingMinutes : ShiftMinutes(timeFrom, timeTo)
            : 0;

        return new TimingChartScheduleRowDto
        {
            Id = schedule?.Id,
            PersonId = employee.PersonId,
            StaffId = employee.StaffId,
            FullName = employee.FullName,
            EmployeeId = employee.EmployeeId,
            Department = employee.Department,
            HolidayDate = date,
            Day = date.ToString("ddd", CultureInfo.InvariantCulture),
            HolidayTypeId = holidayTypeId,
            HolidayType = holidayType,
            HolidayTypeName = holidayTypeInfo?.Name ?? schedule?.HolidayType?.DisplayText ?? holidayType,
            TimeFrom = timeFrom,
            TimeTo = timeTo,
            WorkingMinutes = workingMinutes,
            IsOn = isOn,
            IsOverride = schedule != null
        };
    }

    private static bool TryNormalizeTime(string? value, out string? normalized)
    {
        normalized = null;
        if (!TimeOnly.TryParseExact(
                value?.Trim(),
                "HH:mm",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
            return false;

        normalized = parsed.ToString("HH:mm", CultureInfo.InvariantCulture);
        return true;
    }

    private sealed class TimingChartEmployeeContext
    {
        public int TenantId { get; init; }
        public Guid StaffId { get; init; }
        public Guid PersonId { get; init; }
        public string FullName { get; init; } = string.Empty;
        public string EmployeeId { get; init; } = string.Empty;
        public string Department { get; init; } = string.Empty;
        public string DefaultTimeFrom { get; init; } = "09:00";
        public string DefaultTimeTo { get; init; } = "18:00";
    }

    private async Task<AttendanceVisibilityContext> ResolveAttendanceVisibilityAsync(
        string identityUserId,
        bool organizationWide,
        bool selfOnly,
        CancellationToken cancellationToken)
    {
        var callerUser = await _db.Users.AsNoTracking()
            .Where(user => user.Id == identityUserId)
            .Select(user => new
            {
                user.Id,
                user.TenantId,
                user.IsSuperAdmin,
                user.IsTenantAdmin
            })
            .FirstOrDefaultAsync(cancellationToken);

        var caller = await _db.Persons.AsNoTracking()
            .Where(person => person.IdentityUserId == identityUserId && person.IsActive)
            .Select(person => new
            {
                person.PersonId,
                person.TenantId,
                OrganizationId = person.Staff != null && person.Staff.Vacancy != null
                    ? (int?)person.Staff.Vacancy.OrganizationId
                    : null,
                JobTitle = person.Staff != null && person.Staff.Vacancy != null
                    ? (person.Staff.Vacancy.DesignationNav != null
                        ? person.Staff.Vacancy.DesignationNav.Name
                        : person.Staff.Vacancy.JobTitle)
                    : null,
                AttendanceScope = person.Staff != null &&
                    person.Staff.Vacancy != null &&
                    person.Staff.Vacancy.DesignationNav != null
                        ? person.Staff.Vacancy.DesignationNav.AttendanceVisibilityScope
                        : AttendanceVisibilityScope.Self
            })
            .FirstOrDefaultAsync(cancellationToken);

        var people = await _db.Persons.AsNoTracking()
            .Where(person =>
                person.IsActive &&
                !_db.Users.Any(user => user.Id == person.IdentityUserId && user.IsTenantAdmin))
            .Select(person => new AttendanceVisibilityPerson
            {
                PersonId = person.PersonId,
                FullName = person.FullName,
                TenantId = person.TenantId,
                OrganizationId = person.Staff != null && person.Staff.Vacancy != null
                    ? (int?)person.Staff.Vacancy.OrganizationId
                    : null,
                JobTitle = person.Staff != null && person.Staff.Vacancy != null
                    ? (person.Staff.Vacancy.DesignationNav != null
                        ? person.Staff.Vacancy.DesignationNav.Name
                        : person.Staff.Vacancy.JobTitle)
                    : null
            })
            .ToListAsync(cancellationToken);

        if (!selfOnly && organizationWide)
        {
            var organizationTenantId = caller?.TenantId ?? callerUser?.TenantId;
            if (!organizationTenantId.HasValue)
                throw new KeyNotFoundException("No active employee profile is linked to this account.");

            var visiblePeople = people
                .Where(person => person.TenantId == organizationTenantId.Value)
                .ToList();

            return new AttendanceVisibilityContext
            {
                CallerPersonId = caller?.PersonId ?? Guid.Empty,
                TenantId = organizationTenantId.Value,
                People = visiblePeople,
                VisiblePersonIds = visiblePeople.Select(person => person.PersonId).ToHashSet()
            };
        }

        if (caller == null)
            throw new KeyNotFoundException("No active employee profile is linked to this account.");

        var visiblePersonIds = new HashSet<Guid> { caller.PersonId };
        var callerRank = AttendanceRoleRank(caller.JobTitle);

        if (!selfOnly && caller.OrganizationId.HasValue)
        {
            // The same title rank and configured visibility scope drive Daily Attendance,
            // Monthly Chart, and Timing Chart so an attendance screen cannot widen access.
            var derivedScope = callerRank switch
            {
                >= 300 => AttendanceVisibilityScope.OrganizationNodeAndDescendants,
                >= 200 => AttendanceVisibilityScope.OrganizationNode,
                _ => AttendanceVisibilityScope.Self
            };
            var effectiveScope = (AttendanceVisibilityScope)Math.Max(
                (int)caller.AttendanceScope,
                (int)derivedScope);

            if (effectiveScope != AttendanceVisibilityScope.Self)
            {
                var visibleNodeIds = new HashSet<int> { caller.OrganizationId.Value };
                if (effectiveScope == AttendanceVisibilityScope.OrganizationNodeAndDescendants)
                {
                    var nodes = await _db.OrganizationTree.AsNoTracking()
                        .Where(node => node.IsActive)
                        .Select(node => new { node.Id, node.ParentId })
                        .ToListAsync(cancellationToken);
                    var nodeChildren = nodes
                        .Where(node => node.ParentId.HasValue)
                        .ToLookup(node => node.ParentId!.Value, node => node.Id);
                    var pendingNodes = new Queue<int>();
                    pendingNodes.Enqueue(caller.OrganizationId.Value);
                    while (pendingNodes.TryDequeue(out var parentNodeId))
                        foreach (var childNodeId in nodeChildren[parentNodeId])
                            if (visibleNodeIds.Add(childNodeId)) pendingNodes.Enqueue(childNodeId);
                }

                foreach (var person in people)
                    if (person.OrganizationId.HasValue &&
                        visibleNodeIds.Contains(person.OrganizationId.Value) &&
                        AttendanceRoleRank(person.JobTitle) < callerRank)
                        visiblePersonIds.Add(person.PersonId);
            }
        }

        return new AttendanceVisibilityContext
        {
            CallerPersonId = caller.PersonId,
            TenantId = caller.TenantId,
            People = people,
            VisiblePersonIds = visiblePersonIds
        };
    }

    private sealed class AttendanceVisibilityPerson
    {
        public Guid PersonId { get; init; }
        public string FullName { get; init; } = string.Empty;
        public int TenantId { get; init; }
        public int? OrganizationId { get; init; }
        public string? JobTitle { get; init; }
    }

    private sealed class AttendanceVisibilityContext
    {
        public Guid CallerPersonId { get; init; }
        public int TenantId { get; init; }
        public IReadOnlyList<AttendanceVisibilityPerson> People { get; init; } = [];
        public HashSet<Guid> VisiblePersonIds { get; init; } = [];
    }

    private async Task<(Person Supervisor, List<SupervisorAssignment> Assignments)>
        ResolveSupervisorAssignmentsAsync(
            string identityUserId,
            CancellationToken cancellationToken)
    {
        var supervisor = await _db.Persons.AsNoTracking()
            .SingleOrDefaultAsync(
                person => person.IdentityUserId == identityUserId && person.IsActive,
                cancellationToken)
            ?? throw new KeyNotFoundException(
                "No active supervisor profile is linked to this account.");

        var assignments = await (
            from person in _db.Persons.AsNoTracking()
            join staff in _db.StaffVacancies.AsNoTracking()
                on (Guid?)person.PersonId equals staff.PersonId
            join mapRule in _db.AttendanceMapRules.AsNoTracking()
                on staff.StaffId equals mapRule.StaffId
            join entryType in _db.AttendanceTypes.AsNoTracking()
                on mapRule.AttendanceEntryTypeId equals entryType.Id
            where
                person.IsActive &&
                person.TenantId == supervisor.TenantId &&
                person.ReportsToPersonId == supervisor.PersonId &&
                staff.TenantId == supervisor.TenantId &&
                mapRule.TenantId == supervisor.TenantId &&
                entryType.TenantId == supervisor.TenantId &&
                entryType.IsActive &&
                entryType.Code == "BY_SUPERVISOR"
            orderby person.FullName
            select new SupervisorAssignment(
                person.PersonId,
                staff.StaffId,
                person.FullName,
                mapRule.AttendanceEntryTypeId))
            .ToListAsync(cancellationToken);

        return (supervisor, assignments);
    }

    private sealed record SupervisorAssignment(
        Guid PersonId,
        Guid StaffId,
        string FullName,
        int AttendanceEntryTypeId);

    private static int AttendanceRoleRank(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return 0;
        var value = new string(title.Trim().ToLowerInvariant()
            .Where(char.IsLetterOrDigit).ToArray());

        // Detect compound titles first, then apply the hierarchy in its actual order.
        // This prevents "Duty CEO" from being classified as CEO and deputy/assistant
        // managers from being classified as Manager merely because their titles contain it.
        var isDutyCeo = value.Contains("dutyceo");
        var isDeputyManager = value.Contains("deputymanager") || value.Contains("deptymanager");
        var isAssistantManager = value.Contains("assistantmanager") ||
                                 value.Contains("asstmanager") ||
                                 value.Contains("assistmanager");

        if (!isDutyCeo && (value.Contains("ceo") || value.Contains("chiefexecutive"))) return 700;
        if (isDutyCeo) return 600;
        if (!isDeputyManager && !isAssistantManager && value.Contains("manager")) return 500;
        if (isDeputyManager) return 400;
        if (isAssistantManager) return 300;
        if (value.Contains("supervisor") || value.Contains("teamlead")) return 200;
        if (value.Contains("agent") || value.Contains("bellboy")) return 100;
        return 0;
    }

    public async Task<MonthlyAttendanceReportDto> GetMonthlyReportAsync(string identityUserId, bool canViewOthers, Guid? requestedPersonId, int year, int month, CancellationToken cancellationToken = default)
    {
        await AttendanceRecordSchema.EnsureCameraColumnsAsync(_db, cancellationToken);
        if (year is < 2000 or > 2100 || month is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(month), "A valid report month is required.");
        var requestedFrom = new DateOnly(year, month, 1);
        var access = await ResolveAttendanceAccessAsync(identityUserId, organizationWide: canViewOthers, cancellationToken);
        EnsureAttendanceModuleAccess(access);
        EnsureAllowedAttendancePeriod(access, requestedFrom, requestedFrom.AddMonths(1).AddDays(-1), await ResolveTodayAsync(identityUserId, cancellationToken));
        var callerPersonId = await _db.Persons.AsNoTracking().Where(p => p.IdentityUserId == identityUserId).Select(p => (Guid?)p.PersonId).FirstOrDefaultAsync(cancellationToken);
        var personId = canViewOthers && requestedPersonId.HasValue ? requestedPersonId.Value : callerPersonId
            ?? throw new KeyNotFoundException("No employee profile is linked to this account.");

        if (personId != callerPersonId)
        {
            if (!access.CanViewAllEmployees && !access.CanViewEmployees && !canViewOthers)
                throw new UnauthorizedAccessException("You are not allowed to view other employees' attendance.");
            if (!access.CanViewAllEmployees && !canViewOthers)
            {
                var scope = ResolveEmployeeScopeFlags(access, adminOrganizationWide: false, forceSelfOnly: false);
                var visibility = await ResolveAttendanceVisibilityAsync(
                    identityUserId, scope.OrganizationWide, scope.SelfOnly, cancellationToken);
                if (!visibility.VisiblePersonIds.Contains(personId))
                    throw new UnauthorizedAccessException("The selected employee is outside your attendance hierarchy.");
            }
        }
        else if (!access.CanViewSelf)
        {
            throw new UnauthorizedAccessException("You are not allowed to view your own attendance.");
        }

        var employee = await _db.StaffDirectoryRows.AsNoTracking()
            .Where(s => s.PersonId == personId && s.IsPersonActive)
            .Select(s => new AttendanceReportStaffDto
            {
                PersonId = personId, StaffId = s.StaffId, EmployeeId = s.EmployeeId,
                FullName = s.FullName, Department = s.Department, Designation = s.Designation
            }).FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("The selected employee was not found in your organization.");

        var person = await _db.Persons.AsNoTracking().Where(p => p.PersonId == personId)
            .Select(p => new { p.TenantId, p.TimeZoneId, p.ShiftStartTime, p.ShiftEndTime }).FirstAsync(cancellationToken);
        var schedules = await _db.EmployeeTimingSchedules.AsNoTracking()
            .Where(schedule =>
                schedule.StaffId == employee.StaffId &&
                schedule.ScheduleYear == year &&
                schedule.ScheduleMonth == month)
            .ToDictionaryAsync(schedule => schedule.ScheduleDate, cancellationToken);
        var dateFrom = new DateOnly(year, month, 1);
        var dateTo = dateFrom.AddMonths(1);
        await _finalization.ExpireMissingCheckoutStatusesAsync(
            person.TenantId, dateFrom, dateTo.AddDays(-1), new[] { personId }, cancellationToken);
        var records = await _db.AttendanceRecords.AsNoTracking().Include(r => r.CanonicalStatus)
            .Include(r => r.PlatformActionStatus).ThenInclude(p => p.Status).Include(r => r.PlatformActionStatus).ThenInclude(p => p.Color)
            .Where(r => r.PersonId == personId && r.AttendanceDate >= dateFrom && r.AttendanceDate < dateTo)
            .OrderByDescending(r => r.AttendanceDate).ToListAsync(cancellationToken);
        var statusCodes = await _db.PlatformSettingStatusCrDbValues.AsNoTracking()
            .ToDictionaryAsync(x => x.StatusId, x => x.DbValue, cancellationToken);
        var configuredStyles = await GetAttendanceDisplayStyleMapAsync(cancellationToken);
        var rows = records.Select(r =>
        {
            var statusId = r.CanonicalStatusId ?? r.PlatformActionStatus?.StatusId;
            var statusName = r.CanonicalStatus?.Name ?? r.PlatformActionStatus?.Status?.Name;
            configuredStyles.TryGetValue(statusName ?? string.Empty, out var configuredStyle);
            var end = r.CheckOutUtc;
            var gross = r.CheckInUtc.HasValue && end.HasValue ? Math.Max(0, (int)Math.Floor((end.Value - r.CheckInUtc.Value).TotalMinutes)) : 0;
            var worked = Math.Max(0, gross - r.TotalBreakMinutes);
            schedules.TryGetValue(r.AttendanceDate, out var schedule);
            var defaultOn = r.AttendanceDate.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday;
            var isOn = schedule?.IsOn ?? defaultOn;
            var timeFrom = schedule?.TimeFrom ?? person.ShiftStartTime;
            var timeTo = schedule?.TimeTo ?? person.ShiftEndTime;
            var required = isOn ? ShiftMinutes(timeFrom, timeTo) : 0;
            return new MonthlyAttendanceRowDto
            {
                Id = r.Id, PersonId = personId, StaffId = employee.StaffId, EmployeeId = employee.EmployeeId,
                FullName = employee.FullName, Department = employee.Department, Designation = employee.Designation,
                AttendanceDate = r.AttendanceDate,
                CheckIn = r.CheckInUtc.HasValue ? r.CheckInUtc.Value.ToString("HH:mm") : null,
                CheckOut = r.CheckOutUtc.HasValue ? r.CheckOutUtc.Value.ToString("HH:mm") : null,
                WorkingMinutes = worked, BreakMinutes = r.TotalBreakMinutes, RequiredMinutes = required,
                ShortMinutes = r.CheckOutUtc.HasValue ? Math.Max(0, required - worked) : 0,
                AttendanceStatusId = r.CanonicalStatusId ?? r.PlatformActionStatusId,
                StatusCode = statusId.HasValue && statusCodes.TryGetValue(statusId.Value, out var code) ? code : null,
                StatusName = statusName,
                StatusColorCode = configuredStyle?.ColorCode ?? r.PlatformActionStatus?.Color?.ColorCode
            };
        }).ToList();
        return new MonthlyAttendanceReportDto { Employee = employee, Year = year, Month = month, Rows = rows };
    }

    private async Task<(Person Person, DateOnly LocalDate)> ResolvePersonAsync(string identityUserId, CancellationToken cancellationToken)
    {
        var person = await _db.Persons.AsNoTracking().FirstOrDefaultAsync(x => x.IdentityUserId == identityUserId, cancellationToken)
            ?? throw new KeyNotFoundException("No employee profile is linked to this account.");
        var localNow = PortalNow(person);
        return (person, DateOnly.FromDateTime(localNow));
    }

    private async Task<AttendancePolicy> LoadReportPolicyAsync(int tenantId, CancellationToken ct)
    {
        var legacy = await _db.AttendancePolicies.AsNoTracking()
            .Where(x => x.IsActive && (x.TenantId == tenantId || x.TenantId == null))
            .OrderByDescending(x => x.TenantId == tenantId).FirstOrDefaultAsync(ct);
        if (legacy != null) return legacy;
        var rule = await _db.AttendanceRuleSettings.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive && x.IsApproved)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct)
            ;
        if (rule != null)
        {
            return new AttendancePolicy
            {
                TenantId = tenantId, TimeZoneId = "Asia/Karachi",
                EarliestCheckInMinutesBefore = rule.BeforeCheckInMinutes,
                OnTimeGraceMinutesAfter = rule.CheckInAdjustMinutes,
                AbsentAfterShiftStartMinutes = rule.AbsentAfterShiftStartMinutes,
                MissingCheckoutAfterShiftEndMinutes = rule.MissingCheckoutAfterShiftEndMinutes,
                FullDayToleranceMinutes = rule.CheckOutAdjustMinutes
        };

        }
        return new AttendancePolicy
        {
            TenantId = tenantId,
            TimeZoneId = "Asia/Karachi",
            EarliestCheckInMinutesBefore = 60,
            OnTimeGraceMinutesAfter = 15,
            AbsentAfterShiftStartMinutes = 180,
            MissingCheckoutAfterShiftEndMinutes = 180,
            FullDayToleranceMinutes = 15
        };
    }

    private async Task EvaluateLiveStatusesAsync(
        int tenantId,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken)
    {
        // Historical reads must not require or create the legacy policy/evaluator.
        var zone = await _db.AttendancePolicies.AsNoTracking()
            .Where(x => x.IsActive && (x.TenantId == tenantId || x.TenantId == null))
            .OrderByDescending(x => x.TenantId == tenantId).Select(x => x.TimeZoneId)
            .FirstOrDefaultAsync(cancellationToken);
        var today = BusinessClock.Today(zone);
        var liveFrom = today.AddDays(-1);
        var from = dateFrom > liveFrom ? dateFrom : liveFrom;
        var to = dateTo < today ? dateTo : today;
        if (to < from)
            return;

        await EvaluateStatusesAsync(tenantId, from, to, cancellationToken);
    }

    private async Task EvaluateStatusesAsync(int tenantId, DateOnly dateFrom, DateOnly dateTo, CancellationToken cancellationToken)
    {
        var policy = await LoadReportPolicyAsync(tenantId, cancellationToken);
        // The legacy SQL evaluator requires a persisted legacy policy. Approved-rule
        // finalization remains authoritative when the module uses the new configuration.
        if (policy.Id == 0) return;
        var businessNow = BusinessClock.Now(policy.TimeZoneId);
        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                "EXEC dbo.usp_Attendance_EvaluateStatuses @TenantId, @DateFrom, @DateTo, @AsOfUtc",
                [
                    new SqlParameter("@TenantId", tenantId),
                    new SqlParameter("@DateFrom", dateFrom.ToDateTime(TimeOnly.MinValue)),
                    new SqlParameter("@DateTo", dateTo.ToDateTime(TimeOnly.MinValue)),
                    new SqlParameter("@AsOfUtc", businessNow)
                ],
                cancellationToken);
        }
        catch (SqlException ex) when (IsSqlCancellation(ex))
        {
            throw new OperationCanceledException("Attendance status evaluation was cancelled.", ex);
        }
        catch (SqlException ex) when (IsDuplicateAttendanceRecordKey(ex))
        {
            // Concurrent check-in / duplicate StaffVacancy rows can race the evaluator INSERT.
            try
            {
                await _db.Database.ExecuteSqlRawAsync(
                    "EXEC dbo.usp_Attendance_EvaluateStatuses @TenantId, @DateFrom, @DateTo, @AsOfUtc",
                    [
                        new SqlParameter("@TenantId", tenantId),
                        new SqlParameter("@DateFrom", dateFrom.ToDateTime(TimeOnly.MinValue)),
                        new SqlParameter("@DateTo", dateTo.ToDateTime(TimeOnly.MinValue)),
                        new SqlParameter("@AsOfUtc", businessNow)
                    ],
                    cancellationToken);
            }
            catch (SqlException retryEx) when (IsDuplicateAttendanceRecordKey(retryEx) || IsSqlCancellation(retryEx))
            {
                // Leave existing attendance rows; finalization refresh still runs after this.
            }
        }
    }

    private static bool IsDuplicateAttendanceRecordKey(SqlException ex) =>
        ex.Number is 2601 or 2627
        && ex.Message.Contains("IX_AttendanceRecords_PersonId_AttendanceDate", StringComparison.OrdinalIgnoreCase);

    private static bool IsSqlCancellation(SqlException ex) =>
        IsCancellationMessage(ex.Message)
        || ex.InnerException is OperationCanceledException
        || ex.Errors.Cast<SqlError>().Any(error => IsCancellationMessage(error.Message));

    private static bool IsCancellationMessage(string? message) =>
        !string.IsNullOrWhiteSpace(message)
        && (message.Contains("Operation cancelled", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Operation canceled", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Timeout expired", StringComparison.OrdinalIgnoreCase));

    private static MyAttendanceTodayDto Map(
        Person person,
        AttendanceRecord? record,
        DateTime utcNow,
        EffectiveTiming timing,
        EffectiveAttendanceRule? attendanceRule,
        int fallbackMissingCheckoutAfterMinutes = 0)
    {
        var shiftStart = timing.TimeFrom ?? person.ShiftStartTime;
        var shiftEnd = timing.TimeTo ?? person.ShiftEndTime;
        var required = timing.IsOn && attendanceRule?.IsOpenAttendance != true
            ? ResolveRequiredWorkingMinutes(
                ShiftMinutes(shiftStart ?? string.Empty, shiftEnd ?? string.Empty),
                attendanceRule?.WorkingMinutes)
            : 0;
        var openCheckoutExpired = record?.CheckInUtc.HasValue == true &&
            record.CheckOutUtc.HasValue == false &&
            attendanceRule?.IsOpenAttendance != true &&
            IsMissingCheckoutExpired(
                record.AttendanceDate,
                timing,
                attendanceRule,
                person,
                utcNow,
                attendanceRule?.MissingCheckoutAfterShiftEndMinutes ?? fallbackMissingCheckoutAfterMinutes);
        var end = record?.CheckOutUtc ??
            (record?.CheckInUtc.HasValue == true && !openCheckoutExpired ? utcNow : null);
        var activeBreak = record?.BreakStartedUtc.HasValue == true && !openCheckoutExpired ? Math.Max(0, (int)Math.Floor((utcNow - record.BreakStartedUtc.Value).TotalMinutes)) : 0;
        var gross = record?.CheckInUtc.HasValue == true && end.HasValue ? Math.Max(0, (int)Math.Floor((end.Value - record.CheckInUtc.Value).TotalMinutes)) : 0;
        var worked = Math.Max(0, gross - (record?.TotalBreakMinutes ?? 0) - activeBreak);
        var checkInRestriction = PortalCheckInRestriction(attendanceRule);
        return new MyAttendanceTodayDto
        {
            Id = record?.Id, AttendanceDate = record?.AttendanceDate ?? DateOnly.FromDateTime(utcNow),
            EmployeeName = person.FullName, ShiftStartTime = shiftStart, ShiftEndTime = shiftEnd,
            TimeZoneId = BusinessClock.BrowserTimeZoneId(person.TimeZoneId),
            // AttendanceRecords currently persist business wall-clock values.
            // Convert them at the API boundary so every *Utc field is a real
            // instant and browsers never guess the server's local time zone.
            CheckInUtc = BusinessClock.ToUtc(record?.CheckInUtc, person.TimeZoneId),
            CheckOutUtc = BusinessClock.ToUtc(record?.CheckOutUtc, person.TimeZoneId),
            BreakStartedUtc = BusinessClock.ToUtc(record?.BreakStartedUtc, person.TimeZoneId),
            TotalBreakMinutes = record?.TotalBreakMinutes ?? 0, WorkedMinutes = worked, RequiredMinutes = required,
            ShortMinutes = record?.CheckOutUtc.HasValue == true ? Math.Max(0, required - worked) : 0,
            RemainingMinutes = record?.CheckInUtc.HasValue == true && !record.CheckOutUtc.HasValue && !openCheckoutExpired ? Math.Max(0, required - worked) : 0,
            ProgressPercent = required == 0 ? 0 : Math.Round(Math.Min(100, worked * 100d / required), 1),
            IsWorkingDay = timing.IsOn,
            HolidayType = timing.HolidayType
            ,AttendanceEntryTypeId = record?.AttendanceEntryTypeId
            ,AttendanceEntryType = record?.AttendanceEntryType?.Name ??
                (record?.AttendanceEntryTypeId == attendanceRule?.AttendanceEntryTypeId ? attendanceRule?.EntryTypeName : null)
            ,AttendanceWorkModeId = record?.AttendanceWorkModeId
            ,AttendanceWorkMode = record?.AttendanceWorkMode?.Name
            ,AttendanceRuleConfigured = attendanceRule?.RuleSettingId.HasValue == true && attendanceRule.EntryTypeIsActive
            ,AttendanceTypeCode = attendanceRule?.EntryTypeCode
            ,AttendanceTypeName = attendanceRule?.EntryTypeName
            ,AttendanceShiftCode = attendanceRule?.ShiftCode
            ,IsOpenAttendance = attendanceRule?.IsOpenAttendance ?? false
            ,CanSelfCheckIn = checkInRestriction == null
            ,CanCheckOut = checkInRestriction == null && record?.CheckInUtc.HasValue == true && !record.CheckOutUtc.HasValue && !openCheckoutExpired
            ,CanToggleBreak = checkInRestriction == null && record?.CheckInUtc.HasValue == true && !record.CheckOutUtc.HasValue && !openCheckoutExpired
            ,IsAttendanceClosed = record?.CheckOutUtc.HasValue == true || openCheckoutExpired
            ,AttendanceStatus = record?.CanonicalStatus?.Name ?? record?.PlatformActionStatus?.Status?.Name ?? record?.AttendanceStatus?.Status?.StatusName
            ,CheckInRestrictionReason = checkInRestriction
        };
    }

    private static bool IsMissingCheckoutExpired(
        DateOnly attendanceDate,
        EffectiveTiming timing,
        EffectiveAttendanceRule? attendanceRule,
        Person person,
        DateTime localNow,
        int missingCheckoutAfterMinutes)
    {
        if (!timing.IsOn || attendanceRule?.IsOpenAttendance == true) return false;

        var shiftStart = timing.TimeFrom ?? attendanceRule?.TimeFrom ?? person.ShiftStartTime;
        var shiftEnd = timing.TimeTo ?? attendanceRule?.TimeTo ?? person.ShiftEndTime;
        var window = ResolveShiftWindow(attendanceDate, shiftStart, shiftEnd);
        // The configured value is a complete grace window. At exactly the
        // deadline checkout is still valid; it becomes absent after it passes.
        return localNow > window.End.AddMinutes(missingCheckoutAfterMinutes);
    }

    private async Task<CheckInContext> ResolveCheckInContextAsync(
        Person person,
        EffectiveAttendanceRule attendanceRule,
        DateOnly localDate,
        DateTime localNow,
        int beforeCheckInMinutes,
        int absentAfterShiftStartMinutes,
        CancellationToken cancellationToken)
    {
        var todayTiming = await ResolveEffectiveTimingAsync(person, localDate, attendanceRule, cancellationToken);
        if (attendanceRule.IsOpenAttendance)
            return new CheckInContext(
                localDate,
                todayTiming,
                ResolveShiftWindow(localDate, todayTiming.TimeFrom ?? attendanceRule.TimeFrom, todayTiming.TimeTo ?? attendanceRule.TimeTo));

        // A shift that begins before midnight belongs to that starting/business date,
        // even when its permitted check-in window continues into the next calendar day.
        var previousDate = localDate.AddDays(-1);
        var previousTiming = await ResolveEffectiveTimingAsync(person, previousDate, attendanceRule, cancellationToken);
        if (previousTiming.IsOn)
        {
            var previousWindow = ResolveShiftWindow(
                previousDate,
                previousTiming.TimeFrom ?? attendanceRule.TimeFrom,
                previousTiming.TimeTo ?? attendanceRule.TimeTo);
            if (previousWindow.End.Date > previousWindow.Start.Date &&
                localNow >= previousWindow.Start.AddMinutes(-beforeCheckInMinutes) &&
                localNow <= previousWindow.Start.AddMinutes(absentAfterShiftStartMinutes))
                return new CheckInContext(previousDate, previousTiming, previousWindow);
        }

        var todayWindow = ResolveShiftWindow(
            localDate,
            todayTiming.TimeFrom ?? attendanceRule.TimeFrom,
            todayTiming.TimeTo ?? attendanceRule.TimeTo);
        return new CheckInContext(localDate, todayTiming, todayWindow);
    }

    private static (DateTime Start, DateTime End) ResolveShiftWindow(DateOnly attendanceDate, string start, string end)
    {
        var startTime = ParseShift(start);
        var endTime = ParseShift(end);
        var startDateTime = attendanceDate.ToDateTime(startTime);
        var endDateTime = attendanceDate.ToDateTime(endTime);
        if (endDateTime <= startDateTime) endDateTime = endDateTime.AddDays(1);
        return (startDateTime, endDateTime);
    }

    /// <summary>
    /// Person-specific required day length: mapped/scheduled shift duration first,
    /// then the attendance-rule default (e.g. 540) only when shift times are absent.
    /// </summary>
    private static int ResolveRequiredWorkingMinutes(int shiftMinutes, int? ruleWorkingMinutes)
    {
        if (shiftMinutes > 0)
            return shiftMinutes;
        return Math.Max(0, ruleWorkingMinutes ?? 0);
    }

    private static int ShiftMinutes(string start, string end)
    {
        var startText = (start ?? string.Empty).Trim();
        var endText = (end ?? string.Empty).Trim();
        // Accept HH:mm or HH:mm:ss from map/schedule/SQL projections.
        if (startText.Length >= 5) startText = startText[..5];
        if (endText.Length >= 5) endText = endText[..5];
        if (!TimeOnly.TryParseExact(startText, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
            !TimeOnly.TryParseExact(endText, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
            return 0;
        var minutes = (int)(to.ToTimeSpan() - from.ToTimeSpan()).TotalMinutes;
        return minutes > 0 ? minutes : minutes + 1440;
    }

    private static TimeOnly ParseShift(string value) =>
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : throw new InvalidOperationException("The mapped shift time is missing or invalid. Configure it in Map Attendance or Timing Chart.");

    private static int CountWorkingDays(int year, int month, DateOnly today)
    {
        var end = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        if (year == today.Year && month == today.Month && today < end) end = today;
        var count = 0;
        for (var day = new DateOnly(year, month, 1); day <= end; day = day.AddDays(1))
            if (day.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday) count++;
        return count;
    }

    private async Task<DateOnly> ResolveTodayAsync(string identityUserId, CancellationToken cancellationToken)
    {
        var timeZoneId = await _db.Persons.AsNoTracking()
            .Where(person => person.IdentityUserId == identityUserId)
            .Select(person => person.TimeZoneId)
            .FirstOrDefaultAsync(cancellationToken);
        return BusinessClock.Today(timeZoneId);
    }

    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        return BusinessClock.Resolve(id);
    }

    private readonly record struct FinalizationProbeKey(Guid PersonId, DateOnly AttendanceDate);
    private readonly record struct FinalizationProbeRow(
        Guid PersonId,
        DateOnly AttendanceDate,
        DateTime LastEvaluatedDateUtc,
        long? AttendanceRecordId,
        string State,
        int ShortMinutes,
        int LatePenaltyMinutes,
        bool IsFinalized,
        bool IsFullDayAbsent,
        int WorkedMinutes,
        int RequiredMinutes);
    private readonly record struct AttendanceProbeRow(
        Guid PersonId,
        DateOnly AttendanceDate,
        long Id,
        DateTime? CheckInUtc,
        DateTime? CheckOutUtc,
        DateTime CreatedDate,
        DateTime? ModifiedDate);
}







