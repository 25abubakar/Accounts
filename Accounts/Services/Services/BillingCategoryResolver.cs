using Accounts.Data;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>Resolves whether a tenant has billing roznamcha configured (billing category).</summary>
public static class BillingCategoryResolver
{
    public static async Task<int?> ResolveBillingCategoryIdAsync(
        ApplicationDbContext db,
        int tenantId,
        CancellationToken ct = default)
    {
        var fromSettings = await db.AccountsModuleSettings.AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .Select(x => x.BillingCategoryId)
            .FirstOrDefaultAsync(ct);
        if (fromSettings.HasValue)
            return fromSettings;

        return await db.AccountsCategories.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive
                && (x.Name.ToUpper() == "BILLING" || (x.Code != null && x.Code.ToUpper() == "BILLING")))
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct);
    }

    public static async Task<bool> IsBillingRozEnabledAsync(
        ApplicationDbContext db,
        int tenantId,
        CancellationToken ct = default) =>
        await ResolveBillingCategoryIdAsync(db, tenantId, ct) is not null;

    public static IQueryable<Models.RoznamchaEntry> ApplyBillingCategoryFilter(
        IQueryable<Models.RoznamchaEntry> query,
        ApplicationDbContext db,
        int tenantId,
        int billingCategoryId) =>
        query.Where(e =>
            e.TenantId == tenantId
            && (e.CategoryId == billingCategoryId
                || db.AccountsChartAccounts.Any(a =>
                    a.TenantId == tenantId
                    && a.Id == e.FromAccountId
                    && a.CategoryId == billingCategoryId)
                || db.AccountsCategories.Any(c =>
                    c.TenantId == tenantId
                    && c.Id == e.CategoryId
                    && (c.Name.ToUpper() == "BILLING" || (c.Code != null && c.Code.ToUpper() == "BILLING")))));

    /// <summary>Legacy parity: accounts receipt bank-settle excludes billing; billing uses Roz Excel only.</summary>
    public static IQueryable<Models.RoznamchaEntry> ExcludeBillingCategoryFilter(
        IQueryable<Models.RoznamchaEntry> query,
        ApplicationDbContext db,
        int tenantId,
        int billingCategoryId) =>
        query.Where(e =>
            e.TenantId == tenantId
            && e.CategoryId != billingCategoryId
            && !db.AccountsChartAccounts.Any(a =>
                a.TenantId == tenantId
                && a.Id == e.FromAccountId
                && a.CategoryId == billingCategoryId)
            && !db.AccountsCategories.Any(c =>
                c.TenantId == tenantId
                && c.Id == e.CategoryId
                && (c.Name.ToUpper() == "BILLING" || (c.Code != null && c.Code.ToUpper() == "BILLING"))));
}
