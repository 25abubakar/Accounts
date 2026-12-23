namespace Accounts.Authorization;

/// <summary>
/// Personal application access for platform administrative identities.
/// TenantMenuPermissions is a delegation ceiling, not the Tenant Admin's own
/// operational access.
/// </summary>
public static class AdministrativeRoleAccessPolicy
{
    private static readonly string[] SuperAdminRoutes =
    [
        "/dashboard", "/tenants", "/access/admin", "/settings/menus",
        "/settings/seed-menus", "/settings/general", "/settings/configuration"
    ];

    private static readonly string[] TenantAdminRoutes =
    [
        "/dashboard", "/groups/companies", "/groups/hierarchy", "/groups/partners",
        "/organization", "/tenants", "/roles", "/security/roles",
        "/hr/staff", "/hr/persons", "/hr/retired", "/hr/vacancies", "/hr/positions",
        "/access/admin", "/access/groups", "/access/dept", "/access/department",
        "/access/matrix", "/access/staff", "/rbac/staff"
    ];

    public static bool CanAccessRoute(bool isSuperAdmin, bool isTenantAdmin, string? route)
    {
        if (string.IsNullOrWhiteSpace(route)) return false;
        var normalized = Normalize(route);
        var allowed = isSuperAdmin ? SuperAdminRoutes : isTenantAdmin ? TenantAdminRoutes : [];
        return allowed.Any(prefix =>
            normalized.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string route)
    {
        var normalized = route.Trim();
        if (!normalized.StartsWith('/')) normalized = "/" + normalized;
        return normalized.Length > 1 ? normalized.TrimEnd('/') : normalized;
    }
}
