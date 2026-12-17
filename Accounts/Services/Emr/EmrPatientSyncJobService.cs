using Accounts.Configuration;
using Accounts.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Accounts.Services.Emr;

/// <summary>Daily EMR pull parity with legacy Hangfire fetch-EMR-Patient-List-daily.</summary>
public sealed class EmrPatientSyncJobService(
    ApplicationDbContext db,
    EmrPatientSyncService emrSync,
    IOptions<EmrIntegrationOptions> options)
{
    private static readonly TimeZoneInfo PakistanTime =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Karachi");

    public async Task<string> RunTenantAsync(int tenantId, CancellationToken ct)
    {
        var orgId = await db.Tenants.AsNoTracking().Where(x => x.Id == tenantId)
            .Select(x => x.OrganizationTreeId).SingleAsync(ct);

        var localToday = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, PakistanTime).Date;
        var to = DateOnly.FromDateTime(localToday);
        var from = to.AddDays(-options.Value.DefaultLookbackDays);

        var stats = await emrSync.SyncDailyAppointmentsAsync(tenantId, orgId, from, to, userId: "scheduler:emr-sync", ct);
        return $"{stats.Touched} saved ({stats.Created} new, {stats.Updated} updated) from {stats.EmrRows} EMR row(s) for {from:yyyy-MM-dd}–{to:yyyy-MM-dd}.";
    }
}