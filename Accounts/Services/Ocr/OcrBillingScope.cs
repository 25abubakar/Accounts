using Accounts.Data;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Ocr;

/// <summary>
/// OCR upload/list uses tenant id (Accounts <see cref="Models.Tenant.Id"/>).
/// Billing tables scope rows by TenantId + organization tree id (<see cref="Models.Tenant.OrganizationTreeId"/>).
/// </summary>
internal static class OcrBillingScope
{
    internal static async Task<(int TenantId, int OrganizationTreeId)> ResolveAsync(
        ApplicationDbContext db,
        int ocrOrgId,
        CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking()
            .Where(x => x.Id == ocrOrgId)
            .Select(x => new { x.Id, x.OrganizationTreeId })
            .SingleAsync(ct);
        return (tenant.Id, tenant.OrganizationTreeId);
    }
}