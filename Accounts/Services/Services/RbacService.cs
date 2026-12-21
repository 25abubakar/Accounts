using Accounts.Data;
using Accounts.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;

namespace Accounts.Services.Services
{

    public class RbacService
    {
        private readonly ApplicationDbContext _db;
        private readonly IHttpContextAccessor? _httpContextAccessor;
        private readonly IMemoryCache _cache;

        public RbacService(
            ApplicationDbContext db,
            IMemoryCache cache,
            IHttpContextAccessor? httpContextAccessor = null)
        {
            _db = db;
            _cache = cache;
            _httpContextAccessor = httpContextAccessor;
        }

        private static string PermissionIdsCacheKey(Guid staffId) => $"rbac:ids:{staffId:D}";
        private static string PermissionKeysCacheKey(Guid staffId) => $"rbac:keys:{staffId:D}";
        private static string SidebarCacheKey(Guid staffId) => $"rbac:sidebar:{staffId:D}";

        private static MemoryCacheEntryOptions RbacCacheOptions() => new()
        {
            // Authorization changes are explicitly invalidated by navigation
            // refresh. This short ceiling is a safe fallback for external SQL
            // edits and keeps live permission checks off the database hot path.
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(15),
            Size = 1
        };

        public void InvalidateStaff(Guid staffId)
        {
            _cache.Remove(PermissionIdsCacheKey(staffId));
            _cache.Remove(PermissionKeysCacheKey(staffId));
            _cache.Remove(SidebarCacheKey(staffId));

            var items = _httpContextAccessor?.HttpContext?.Items;
            items?.Remove($"rbac:effective:{staffId:D}");
            items?.Remove($"rbac:effective-ids:{staffId:D}");
        }

        private async Task SaveStaffAccessChangesAsync(Guid staffId)
        {
            await _db.SaveChangesAsync();
            InvalidateStaff(staffId);
        }

        private sealed record TenantCeiling(bool View, bool Add, bool Edit, bool Delete);
        private sealed record StaffAccessContext(int TenantId, string? JobTitle, int? DeptId);

        private async Task<(int TenantId, Dictionary<int, TenantCeiling> Ceiling)?> LoadTenantCeilingAsync(Guid staffId)
        {
            // Security resolution must not depend on the ambient request tenant filter.
            var tenantId = await _db.StaffVacancies.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.StaffId == staffId)
                .Select(s => (int?)s.TenantId)
                .FirstOrDefaultAsync();
            if (!tenantId.HasValue) return null;

            var ceiling = await _db.TenantMenuPermissions.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.TenantId == tenantId.Value && p.IsAllow)
                .ToDictionaryAsync(p => p.MenuId,
                    p => new TenantCeiling(p.CanView, p.CanAdd, p.CanEdit, p.CanDelete));
            return (tenantId.Value, ceiling);
        }

        private async Task<StaffAccessContext?> LoadStaffAccessContextAsync(Guid staffId)
        {
            var row = await _db.StaffVacancies.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.StaffId == staffId)
                .Select(s => new
                {
                    s.TenantId,
                    JobTitle = s.Vacancy != null
                        ? (s.Vacancy.DesignationNav != null ? s.Vacancy.DesignationNav.Name : s.Vacancy.JobTitle)
                        : null,
                    DeptId = s.Vacancy != null ? (int?)s.Vacancy.OrganizationId : null
                })
                .FirstOrDefaultAsync();
            return row == null ? null : new StaffAccessContext(row.TenantId, row.JobTitle, row.DeptId);
        }

        private async Task<HashSet<int>> LoadTenantRolePermissionIdsAsync(int tenantId, string? jobTitle, int? deptId)
        {
            if (string.IsNullOrWhiteSpace(jobTitle)) return new HashSet<int>();

            var title = jobTitle.Trim();
            var rows = await _db.TenantRolePermissions.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.TenantId == tenantId && r.IsAllowed
                            && (r.DeptId == null || r.DeptId == deptId))
                .Select(r => new { r.PermissionId, r.DeptId, r.IsAllowed, r.JobTitle })
                .ToListAsync();

            return rows
                .Where(r => string.Equals(r.JobTitle, title, StringComparison.OrdinalIgnoreCase))
                .GroupBy(r => r.PermissionId)
                .Select(g => g.OrderByDescending(r => r.DeptId.HasValue).First())
                .Where(r => r.IsAllowed)
                .Select(r => r.PermissionId)
                .ToHashSet();
        }

        private async Task<HashSet<int>> ResolveGrantedMenuIdsAsync(
            Guid staffId,
            int tenantId,
            string? jobTitle,
            int? deptId,
            IReadOnlyDictionary<int, TenantCeiling> ceiling,
            IReadOnlyCollection<int> effectivePermissionIds,
            IReadOnlyDictionary<int, string> featureKeys)
        {
            var menus = await _db.StaffMenuAccesses.IgnoreQueryFilters().AsNoTracking()
                .Where(g => g.StaffId == staffId && g.IsAllow)
                .Select(g => g.MenuId)
                .ToHashSetAsync();

            var deniedMenus = await _db.StaffMenuAccesses.IgnoreQueryFilters().AsNoTracking()
                .Where(g => g.StaffId == staffId && !g.IsAllow)
                .Select(g => g.MenuId)
                .ToHashSetAsync();

            var hasDelegatedGrants = menus.Count > 0;
            IReadOnlyCollection<int> seedPermissionIds;
            if (hasDelegatedGrants)
            {
                seedPermissionIds = effectivePermissionIds;
            }
            else
            {
                var roleIds = await LoadTenantRolePermissionIdsAsync(tenantId, jobTitle, deptId);
                seedPermissionIds = effectivePermissionIds.Count > 0
                    ? effectivePermissionIds.Concat(roleIds).Distinct().ToList()
                    : roleIds.ToList();
            }

            foreach (var permissionId in seedPermissionIds)
            {
                if (!featureKeys.TryGetValue(permissionId, out var key)) continue;
                if (TenantPermissionService.TryParseMenuFeature(key, out var menuId, out _))
                {
                    if (deniedMenus.Contains(menuId)) continue;
                    menus.Add(menuId);
                }
            }

            if (seedPermissionIds.Count > 0)
            {
                var linked = await _db.MenuPermissions.AsNoTracking()
                    .Where(mp => seedPermissionIds.Contains(mp.PermissionId))
                    .Select(mp => mp.MenuId)
                    .Distinct()
                    .ToListAsync();
                foreach (var menuId in linked)
                {
                    if (deniedMenus.Contains(menuId)) continue;
                    menus.Add(menuId);
                }
            }

            menus.RemoveWhere(id => deniedMenus.Contains(id) || !ceiling.TryGetValue(id, out var bits) || !bits.View);
            return menus;
        }

        /// <summary>
        /// FeatureKey → menus that own it (via MenuPermissions). Used so semantic
        /// keys like PERSON_EDIT still honor the Super Admin ceiling.
        /// </summary>
        private async Task<Dictionary<string, List<int>>> LoadSemanticFeatureMenusAsync()
        {
            var rows = await (
                from feature in _db.Features.AsNoTracking()
                join mapping in _db.MenuPermissions.AsNoTracking()
                    on feature.PermissionId equals mapping.PermissionId
                where !feature.FeatureKey.StartsWith("MENU_")
                select new { feature.FeatureKey, mapping.MenuId }).ToListAsync();

            return rows
                .GroupBy(row => row.FeatureKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(row => row.MenuId).Distinct().ToList(),
                    StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsAllowedByCeiling(
            string featureKey,
            IReadOnlyDictionary<int, TenantCeiling> ceiling,
            IReadOnlyDictionary<string, List<int>>? semanticMenus = null)
        {
            if (TenantPermissionService.TryParseMenuFeature(featureKey, out var menuId, out var capability))
            {
                if (!ceiling.TryGetValue(menuId, out var grant)) return false;
                return capability switch
                {
                    TenantPermissionService.TenantCapability.Add => grant.Add,
                    TenantPermissionService.TenantCapability.Edit => grant.Edit,
                    TenantPermissionService.TenantCapability.Delete => grant.Delete,
                    _ => grant.View
                };
            }

            if (semanticMenus == null ||
                !semanticMenus.TryGetValue(featureKey, out var menuIds) ||
                menuIds.Count == 0)
                return false;

            var required = TenantPermissionService.ResolveCapability(featureKey, null);
            foreach (var linkedMenuId in menuIds)
            {
                if (!ceiling.TryGetValue(linkedMenuId, out var grant)) continue;
                var allowed = required switch
                {
                    TenantPermissionService.TenantCapability.Add => grant.Add,
                    TenantPermissionService.TenantCapability.Edit => grant.Edit,
                    TenantPermissionService.TenantCapability.Delete => grant.Delete,
                    _ => grant.View
                };
                if (allowed) return true;
            }

            return false;
        }

        // ─────────────────────────────────────────────────────────────────────
        // SINGLE PERMISSION CHECK
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Check if a staff member has access to ONE feature by its string key.
        /// Uses the request-scoped effective permission cache to avoid N+1.
        /// </summary>
        public async Task<bool> HasAccessAsync(Guid staffId, string featureKey)
        {
            var effective = await GetEffectivePermissionsAsync(staffId);
            return effective.Contains(featureKey, StringComparer.OrdinalIgnoreCase);
        }

        // ─────────────────────────────────────────────────────────────────────
        // BULK PERMISSION LOAD (used at login)
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Returns the set of FeatureKey strings the user is allowed to access.
        /// Loads permission data in a fixed number of queries, resolves in-memory,
        /// and caches per staff id for the current HTTP request.
        /// </summary>
        public async Task<IEnumerable<string>> GetEffectivePermissionsAsync(Guid staffId)
        {
            var items = _httpContextAccessor?.HttpContext?.Items;
            var cacheKey = $"rbac:effective:{staffId:D}";
            if (items != null && items.TryGetValue(cacheKey, out var cached) && cached is string[] hit)
                return hit;

            if (_cache.TryGetValue(PermissionKeysCacheKey(staffId), out string[]? sharedHit) && sharedHit != null)
            {
                if (items != null) items[cacheKey] = sharedHit;
                return sharedHit;
            }

            var allowedIds = await GetEffectivePermissionIdsAsync(staffId);
            var tenantAccess = await LoadTenantCeilingAsync(staffId);
            if (tenantAccess == null) return Array.Empty<string>();
            var ceiling = tenantAccess.Value.Ceiling;
            var staffContext = await LoadStaffAccessContextAsync(staffId);

            var featureKeyRows = await _db.Features.AsNoTracking()
                .Select(f => new { f.PermissionId, f.FeatureKey })
                .ToListAsync();
            var featureKeys = featureKeyRows.ToDictionary(f => f.PermissionId, f => f.FeatureKey);

            var keys = allowedIds.Count == 0
                ? new List<string>()
                : featureKeyRows.Where(f => allowedIds.Contains(f.PermissionId)).Select(f => f.FeatureKey).ToList();

            var menuIds = await ResolveGrantedMenuIdsAsync(
                staffId,
                tenantAccess.Value.TenantId,
                staffContext?.JobTitle,
                staffContext?.DeptId,
                ceiling,
                allowedIds,
                featureKeys);

            foreach (var id in menuIds)
            {
                keys.Add($"MENU_{id}");
                keys.Add($"MENU_{id}_VIEW");
            }

            var result = keys.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (items != null) items[cacheKey] = result;
            _cache.Set(PermissionKeysCacheKey(staffId), result, RbacCacheOptions());
            return result;
        }

        /// <summary>
        /// Resolves overview permission keys for every visible staff member with a
        /// fixed number of set-based queries. This replaces two API calls plus
        /// several permission queries per row on Staff Access Overview.
        /// </summary>
        public async Task<IReadOnlyDictionary<Guid, IReadOnlyCollection<string>>> GetStaffAccessOverviewAsync()
        {
            var staff = await _db.StaffVacancies.AsNoTracking()
                .Where(s => s.PersonId.HasValue)
                .Select(s => new
                {
                    s.StaffId,
                    s.TenantId,
                    DepartmentId = s.Vacancy != null ? (int?)s.Vacancy.OrganizationId : null,
                    JobTitle = s.Vacancy != null
                        ? (s.Vacancy.DesignationNav != null ? s.Vacancy.DesignationNav.Name : s.Vacancy.JobTitle)
                        : null
                }).ToListAsync();
            var staffIds = staff.Select(s => s.StaffId).ToArray();
            if (staffIds.Length == 0) return new Dictionary<Guid, IReadOnlyCollection<string>>();

            var allGrants = await _db.StaffMenuAccesses.AsNoTracking()
                .Where(g => staffIds.Contains(g.StaffId))
                .Select(g => new { g.Id, g.StaffId, g.MenuId, g.IsAllow }).ToListAsync();
            var grants = allGrants.Where(grant => grant.IsAllow).ToList();
            var grantIds = allGrants.Select(g => g.Id).ToArray();
            var accessFeatures = await _db.AccessFeatures.AsNoTracking()
                .Where(f => grantIds.Contains(f.StaffMenuAccessId))
                .Select(f => new { f.StaffMenuAccessId, f.PermissionId, f.IsAllow }).ToListAsync();

            var features = await _db.Features.AsNoTracking()
                .Select(f => new { f.PermissionId, f.FeatureKey }).ToDictionaryAsync(f => f.PermissionId, f => f.FeatureKey);
            var semanticMenus = await LoadSemanticFeatureMenusAsync();
            var tenantIds = staff.Select(s => s.TenantId).Distinct().ToArray();
            var ceilingRows = await _db.TenantMenuPermissions.AsNoTracking()
                .Where(p => tenantIds.Contains(p.TenantId) && p.IsAllow)
                .Select(p => new { p.TenantId, p.MenuId, p.CanView, p.CanAdd, p.CanEdit, p.CanDelete })
                .ToListAsync();
            var ceilings = ceilingRows.GroupBy(p => p.TenantId).ToDictionary(
                group => group.Key,
                group => (IReadOnlyDictionary<int, TenantCeiling>)group.ToDictionary(
                    p => p.MenuId, p => new TenantCeiling(p.CanView, p.CanAdd, p.CanEdit, p.CanDelete)));

            var jobTitles = staff.Select(s => s.JobTitle).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
            var tenantRoleRows = await _db.TenantRolePermissions.AsNoTracking()
                .Where(r => tenantIds.Contains(r.TenantId) && r.IsAllowed)
                .Select(r => new { r.TenantId, r.JobTitle, r.DeptId, r.PermissionId, r.IsAllowed })
                .ToListAsync();
            tenantRoleRows = tenantRoleRows
                .Where(r => jobTitles.Any(t => string.Equals(t, r.JobTitle, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var staffWithPersonOrRole = grants.Select(g => g.StaffId).ToHashSet();
            foreach (var employee in staff)
            {
                if (string.IsNullOrWhiteSpace(employee.JobTitle)) continue;
                if (tenantRoleRows.Any(r => r.TenantId == employee.TenantId &&
                    string.Equals(r.JobTitle, employee.JobTitle, StringComparison.OrdinalIgnoreCase)))
                    staffWithPersonOrRole.Add(employee.StaffId);
            }

            var legacyStaff = staff.Where(s => !staffWithPersonOrRole.Contains(s.StaffId)).ToList();
            var legacyTitles = legacyStaff.Select(s => s.JobTitle).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
            var roleRows = await _db.RolePermissions.AsNoTracking()
                .Where(r => legacyTitles.Contains(r.JobTitle))
                .Select(r => new { r.JobTitle, r.DeptId, r.PermissionId, r.IsAllowed }).ToListAsync();
            var legacyIds = legacyStaff.Select(s => s.StaffId).ToArray();
            var matrixRows = await _db.DepartmentAccessMatrix.AsNoTracking()
                .Where(m => legacyIds.Contains(m.StaffId) && m.HasAccess)
                .Select(m => new { m.StaffId, m.PermissionId }).ToListAsync();

            var grantFeatures = accessFeatures.ToLookup(f => f.StaffMenuAccessId);
            var grantsByStaff = grants.ToLookup(g => g.StaffId);
            var deniedMenusByStaff = allGrants.Where(grant => !grant.IsAllow)
                .ToLookup(grant => grant.StaffId, grant => grant.MenuId);
            var tenantRolesByTenant = tenantRoleRows.ToLookup(r => r.TenantId);
            var roleByTitle = roleRows.ToLookup(r => r.JobTitle, StringComparer.OrdinalIgnoreCase);
            var matrixByStaff = matrixRows.ToLookup(m => m.StaffId);
            var result = new Dictionary<Guid, IReadOnlyCollection<string>>(staff.Count);

            foreach (var employee in staff)
            {
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var deniedMenuIds = deniedMenusByStaff[employee.StaffId].ToHashSet();
                bool IsDenied(string key) =>
                    TenantPermissionService.TryParseMenuFeature(key, out var menuId, out _) &&
                    deniedMenuIds.Contains(menuId);
                if (!ceilings.TryGetValue(employee.TenantId, out var employeeCeiling))
                {
                    result[employee.StaffId] = keys;
                    continue;
                }

                var employeeGrants = grantsByStaff[employee.StaffId].ToList();
                if (employeeGrants.Count == 0)
                {
                    foreach (var role in tenantRolesByTenant[employee.TenantId]
                        .Where(r => string.Equals(r.JobTitle, employee.JobTitle, StringComparison.OrdinalIgnoreCase)
                                    && (r.DeptId == null || r.DeptId == employee.DepartmentId))
                        .GroupBy(r => r.PermissionId)
                        .Select(g => g.OrderByDescending(r => r.DeptId.HasValue).First())
                        .Where(r => r.IsAllowed))
                    {
                        if (features.TryGetValue(role.PermissionId, out var key) && !IsDenied(key) &&
                            IsAllowedByCeiling(key, employeeCeiling, semanticMenus))
                            keys.Add(key);
                    }
                }
                foreach (var grant in employeeGrants)
                {
                    if (!deniedMenuIds.Contains(grant.MenuId) &&
                        employeeCeiling.TryGetValue(grant.MenuId, out var menuCeiling) && menuCeiling.View)
                    {
                        keys.Add($"MENU_{grant.MenuId}");
                        keys.Add($"MENU_{grant.MenuId}_VIEW");
                    }
                    foreach (var feature in grantFeatures[grant.Id])
                    {
                        if (!features.TryGetValue(feature.PermissionId, out var key) || IsDenied(key) ||
                            !IsAllowedByCeiling(key, employeeCeiling, semanticMenus)) continue;
                        if (feature.IsAllow) keys.Add(key);
                        else keys.Remove(key);
                    }
                }

                if (keys.Count == 0 && employeeGrants.Count == 0)
                {
                    var effectiveRoles = roleByTitle[employee.JobTitle ?? string.Empty]
                        .Where(r => r.DeptId == null || r.DeptId == employee.DepartmentId)
                        .GroupBy(r => r.PermissionId)
                        .Select(group => group.OrderByDescending(r => r.DeptId.HasValue).First());
                    foreach (var role in effectiveRoles.Where(r => r.IsAllowed))
                        if (features.TryGetValue(role.PermissionId, out var key) && !IsDenied(key) &&
                            IsAllowedByCeiling(key, employeeCeiling, semanticMenus)) keys.Add(key);
                    foreach (var matrix in matrixByStaff[employee.StaffId])
                        if (features.TryGetValue(matrix.PermissionId, out var key) && !IsDenied(key) &&
                            IsAllowedByCeiling(key, employeeCeiling, semanticMenus)) keys.Add(key);
                }

                // Inject MENU_ visibility for role-granted MENU_* keys
                foreach (var key in keys.ToList())
                {
                    if (TenantPermissionService.TryParseMenuFeature(key, out var menuId, out _) &&
                        !deniedMenuIds.Contains(menuId) &&
                        employeeCeiling.TryGetValue(menuId, out var bits) && bits.View)
                    {
                        keys.Add($"MENU_{menuId}");
                        keys.Add($"MENU_{menuId}_VIEW");
                    }
                }

                result[employee.StaffId] = keys;
            }
            return result;
        }

        /// <summary>
        /// Returns the HashSet of int PermissionIds the user is allowed to access.
        ///
        /// Resolution (owner-confirmed):
        ///   1. TenantRolePermissions for the staff job title (role defaults)
        ///   2. ∪ StaffMenuAccess AccessFeatures (person extras) — additive
        ///   3. ∩ TenantMenuPermissions ceiling (fail closed)
        ///
        /// Empty AccessFeature rows on a person menu grant still allow menu visibility
        /// via ResolveGrantedMenuIdsAsync / GetEffectivePermissionsAsync, without unlocking
        /// every feature PermissionId.
        ///
        /// Legacy RolePermissions + DepartmentAccessMatrix only when the staff has
        /// neither tenant role defaults nor person menu grants (old tenants).
        /// </summary>
        public async Task<HashSet<int>> GetEffectivePermissionIdsAsync(Guid staffId)
        {
            var items = _httpContextAccessor?.HttpContext?.Items;
            var requestKey = $"rbac:effective-ids:{staffId:D}";
            if (items != null && items.TryGetValue(requestKey, out var requestCached) && requestCached is int[] requestHit)
                return requestHit.ToHashSet();

            if (_cache.TryGetValue(PermissionIdsCacheKey(staffId), out int[]? sharedHit) && sharedHit != null)
            {
                if (items != null) items[requestKey] = sharedHit;
                return sharedHit.ToHashSet();
            }

            var result = await ResolveEffectivePermissionIdsAsync(staffId);
            var snapshot = result.ToArray();
            if (items != null) items[requestKey] = snapshot;
            _cache.Set(PermissionIdsCacheKey(staffId), snapshot, RbacCacheOptions());
            return result;
        }

        private async Task<HashSet<int>> ResolveEffectivePermissionIdsAsync(Guid staffId)
        {
            var tenantAccess = await LoadTenantCeilingAsync(staffId);
            if (tenantAccess == null || tenantAccess.Value.Ceiling.Count == 0)
                return new HashSet<int>();

            var ceiling = tenantAccess.Value.Ceiling;
            var tenantId = tenantAccess.Value.TenantId;
            var featureKeys = await _db.Features.AsNoTracking()
                .Select(f => new { f.PermissionId, f.FeatureKey })
                .ToDictionaryAsync(f => f.PermissionId, f => f.FeatureKey);
            var semanticMenus = await LoadSemanticFeatureMenusAsync();
            var staffContext = await LoadStaffAccessContextAsync(staffId);
            var jobTitle = staffContext?.JobTitle;
            var deptId = staffContext?.DeptId;

            var result = new HashSet<int>();

            var menuGrants = await _db.StaffMenuAccesses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(ma => ma.StaffId == staffId && ma.IsAllow)
                .Select(ma => new
                {
                    ma.MenuId,
                    Features = ma.AccessFeatures
                        .Select(af => new { af.PermissionId, af.IsAllow })
                        .ToList()
                })
                .ToListAsync();

            // Tenant Admin delegated grants are authoritative. Job-title defaults
            // apply only while no explicit StaffMenuAccess rows exist (new hires).
            var hasDelegatedGrants = menuGrants.Count > 0;

            var roleIds = new HashSet<int>();
            if (!hasDelegatedGrants)
            {
                roleIds = await LoadTenantRolePermissionIdsAsync(tenantId, jobTitle, deptId);
                foreach (var permissionId in roleIds)
                {
                    if (featureKeys.TryGetValue(permissionId, out var key) &&
                        IsAllowedByCeiling(key, ceiling, semanticMenus))
                        result.Add(permissionId);
                }
            }

            var deniedMenuIds = await _db.StaffMenuAccesses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(ma => ma.StaffId == staffId && !ma.IsAllow)
                .Select(ma => ma.MenuId)
                .ToHashSetAsync();

            if (deniedMenuIds.Count > 0)
            {
                result.RemoveWhere(permissionId =>
                    featureKeys.TryGetValue(permissionId, out var key) &&
                    TenantPermissionService.TryParseMenuFeature(key, out var menuId, out _) &&
                    deniedMenuIds.Contains(menuId));
            }

            foreach (var grant in menuGrants)
            {
                foreach (var feature in grant.Features)
                {
                    if (!featureKeys.TryGetValue(feature.PermissionId, out var key) ||
                        !IsAllowedByCeiling(key, ceiling, semanticMenus))
                        continue;

                    if (feature.IsAllow) result.Add(feature.PermissionId);
                    else result.Remove(feature.PermissionId);
                }
            }

            if (hasDelegatedGrants || roleIds.Count > 0)
                return result;

            // ── Legacy fallback: RolePermissions + DepartmentAccessMatrix ──
            var staff = await _db.StaffVacancies
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Include(s => s.Vacancy)
                .FirstOrDefaultAsync(s => s.StaffId == staffId);

            if (staff == null) return new HashSet<int>();

            jobTitle = staff.Vacancy?.ResolvedJobTitle;
            deptId   = staff.Vacancy?.OrganizationId;

            var rolePermissions = string.IsNullOrWhiteSpace(jobTitle)
                ? new List<RolePermission>()
                : await _db.RolePermissions
                    .AsNoTracking()
                    .Where(r => r.JobTitle == jobTitle &&
                                (r.DeptId == null || r.DeptId == deptId))
                    .ToListAsync();

            var matrixAllowed = await _db.DepartmentAccessMatrix
                .AsNoTracking()
                .Where(m => m.StaffId == staffId && m.HasAccess)
                .Select(m => m.PermissionId)
                .ToHashSetAsync();

            var allFeatures = featureKeys.Select(f => new { PermissionId = f.Key, FeatureKey = f.Value }).ToList();

            var roleDeptLookup   = rolePermissions
                .Where(r => r.DeptId != null)
                .ToDictionary(r => r.PermissionId, r => r.IsAllowed);

            var roleGlobalLookup = rolePermissions
                .Where(r => r.DeptId == null)
                .ToDictionary(r => r.PermissionId, r => r.IsAllowed);

            var legacyResult = new HashSet<int>();
            foreach (var f in allFeatures)
            {
                var pid = f.PermissionId;
                if (!string.IsNullOrWhiteSpace(jobTitle))
                {
                    if (roleDeptLookup.TryGetValue(pid, out var deptAllowed))
                    {
                        if (deptAllowed) legacyResult.Add(pid);
                        continue;
                    }
                    if (roleGlobalLookup.TryGetValue(pid, out var globalAllowed))
                    {
                        if (globalAllowed) legacyResult.Add(pid);
                        continue;
                    }
                }
                if (matrixAllowed.Contains(pid)) legacyResult.Add(pid);
            }
            legacyResult.RemoveWhere(id => !featureKeys.TryGetValue(id, out var key) || !IsAllowedByCeiling(key, ceiling, semanticMenus));
            return legacyResult;
        }

        // ─────────────────────────────────────────────────────────────────────
        // DETAILED PERMISSION VIEW (admin / debug)
        // ─────────────────────────────────────────────────────────────────────

        public async Task<IEnumerable<object>> GetEffectivePermissionsDetailedAsync(Guid staffId)
        {
            var features = await _db.Features.AsNoTracking()
                .OrderBy(f => f.Module).ThenBy(f => f.FeatureKey)
                .ToListAsync();

            var staff = await _db.StaffVacancies
                .AsNoTracking()
                .Include(s => s.Vacancy)
                .FirstOrDefaultAsync(s => s.StaffId == staffId);

            if (staff == null)
                return features.Select(f => new { f.FeatureKey, f.FeatureName, f.Module, hasAccess = false, source = "StaffNotFound" }).ToList<object>();

            var jobTitle = staff.Vacancy?.ResolvedJobTitle;
            var deptId   = staff.Vacancy?.OrganizationId;

            // ── New 2-tier RBAC grants ─────────────────────────────────────────
            var menuGrants = await _db.StaffMenuAccesses
                .AsNoTracking()
                .Include(ma => ma.AccessFeatures)
                .Where(ma => ma.StaffId == staffId && ma.IsAllow)
                .ToListAsync();

            // Build per-permissionId access map from new system
            var newSystemAllow = new HashSet<int>();
            var newSystemDeny  = new HashSet<int>();
            bool hasAnyGrant   = menuGrants.Count > 0;

            if (hasAnyGrant)
            {
                var allFeatureIds = features.Select(f => f.PermissionId).ToHashSet();
                foreach (var grant in menuGrants)
                {
                    if (!grant.AccessFeatures.Any())
                    {
                        foreach (var pid in allFeatureIds)
                            newSystemAllow.Add(pid);
                    }
                    else
                    {
                        foreach (var af in grant.AccessFeatures)
                        {
                            if (af.IsAllow) newSystemAllow.Add(af.PermissionId);
                            else            newSystemDeny.Add(af.PermissionId);
                        }
                    }
                }
            }

            // ── Legacy fallback ────────────────────────────────────────────────
            var rolePermissions = (!hasAnyGrant && !string.IsNullOrWhiteSpace(jobTitle))
                ? await _db.RolePermissions.AsNoTracking()
                    .Where(r => r.JobTitle == jobTitle && (r.DeptId == null || r.DeptId == deptId))
                    .ToListAsync()
                : new List<RolePermission>();

            var matrixAllowed = !hasAnyGrant
                ? await _db.DepartmentAccessMatrix.AsNoTracking()
                    .Where(m => m.StaffId == staffId && m.HasAccess)
                    .Select(m => m.PermissionId)
                    .ToHashSetAsync()
                : new HashSet<int>();

            var roleDeptLookup   = rolePermissions.Where(r => r.DeptId != null).ToDictionary(r => r.PermissionId, r => r.IsAllowed);
            var roleGlobalLookup = rolePermissions.Where(r => r.DeptId == null).ToDictionary(r => r.PermissionId, r => r.IsAllowed);

            var result = new List<object>();
            foreach (var f in features)
            {
                bool hasAccess;
                string source;

                if (hasAnyGrant)
                {
                    if (newSystemDeny.Contains(f.PermissionId))
                        (hasAccess, source) = (false, "MenuFeatureDeny");
                    else if (newSystemAllow.Contains(f.PermissionId))
                        (hasAccess, source) = (true, "MenuFeatureAllow");
                    else
                        (hasAccess, source) = (false, "NoGrant");
                }
                else
                {
                    (hasAccess, source) = ResolveFromRole(f.PermissionId, jobTitle, roleDeptLookup, roleGlobalLookup, matrixAllowed);
                }

                result.Add(new { f.FeatureKey, f.FeatureName, f.Module, hasAccess, source });
            }
            return result;
        }

        private static (bool hasAccess, string source) ResolveFromRole(
            int permissionId,
            string? jobTitle,
            Dictionary<int, bool> roleDept,
            Dictionary<int, bool> roleGlobal,
            HashSet<int> matrix)
        {
            if (!string.IsNullOrWhiteSpace(jobTitle))
            {
                if (roleDept.TryGetValue(permissionId, out var da))   return (da,   "RoleDefault");
                if (roleGlobal.TryGetValue(permissionId, out var ga)) return (ga,   "RoleDefault");
            }
            if (matrix.Contains(permissionId)) return (true, "Matrix");
            return (false, "Denied");
        }

        // ─────────────────────────────────────────────────────────────────────
        // SIDEBAR FILTERING (login / session endpoint)
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Returns the sidebar menu tree visible to this user.
        ///
        /// Pass Guid.Empty for SuperAdmin — they see every menu.
        ///
        /// For regular users the method resolves menus from:
        ///   role defaults (TenantRolePermissions) ∪ person extras (StaffMenuAccess),
        ///   always intersected with TenantMenuPermissions ceiling.
        ///   1. Load the MenuIds the user was granted.
        ///   2. Walk up the tree to include all ancestor (parent/grandparent) menus
        ///      so the tree structure is never broken.
        ///   3. Build a tree containing only those visible MenuIds.
        ///
        /// Empty AccessFeature rows do not unlock every feature; menu visibility
        /// still comes from ResolveGrantedMenuIdsAsync.
        /// </summary>
        public async Task<List<object>> GetFilteredSidebarAsync(Guid staffId)
        {
            if (_cache.TryGetValue(SidebarCacheKey(staffId), out List<object>? cached) && cached != null)
                return cached;

            var result = await BuildFilteredSidebarAsync(staffId);
            _cache.Set(SidebarCacheKey(staffId), result, RbacCacheOptions());
            return result;
        }

        private async Task<List<object>> BuildFilteredSidebarAsync(Guid staffId)
        {
            // Load all active menus once (no MenuPermissions join needed)
            var allMenus = await _db.Menus
                .AsNoTracking()
                .Where(m => m.IsActive)
                .OrderBy(m => m.SortOrder)
                .ToListAsync();

            var lookup = allMenus.ToLookup(m => m.ParentId);
            var byId   = allMenus.ToDictionary(m => m.Id);

            // SuperAdmin bypass — show everything
            if (staffId == Guid.Empty)
                return BuildFullTree(null, lookup);

            // ── Menus from person extras ∪ role defaults (ceiling already applied) ─
            var tenantAccess = await LoadTenantCeilingAsync(staffId);
            if (tenantAccess == null) return new List<object>();
            var ceiling = tenantAccess.Value.Ceiling;
            var staffContext = await LoadStaffAccessContextAsync(staffId);
            var featureKeys = await _db.Features.AsNoTracking()
                .Select(f => new { f.PermissionId, f.FeatureKey })
                .ToDictionaryAsync(f => f.PermissionId, f => f.FeatureKey);
            var allowedIds = await GetEffectivePermissionIdsAsync(staffId);
            var grantedMenuIds = await ResolveGrantedMenuIdsAsync(
                staffId,
                tenantAccess.Value.TenantId,
                staffContext?.JobTitle,
                staffContext?.DeptId,
                ceiling,
                allowedIds,
                featureKeys);

            // No grants at all — return empty sidebar
            if (grantedMenuIds.Count == 0)
                return new List<object>();

            // ── Bubble up: include every ancestor so tree structure is intact ─
            // e.g. if MENU_8 (Staff) is granted, its parent "HR Management" must
            // also appear even if it wasn't explicitly granted.
            var visibleIds = new HashSet<int>(grantedMenuIds);
            foreach (var menuId in grantedMenuIds)
            {
                var current = byId.GetValueOrDefault(menuId);
                while (current?.ParentId != null && byId.TryGetValue(current.ParentId.Value, out var parent))
                {
                    visibleIds.Add(parent.Id);
                    current = parent;
                }
            }

            // ── Build the filtered tree from only visible IDs ─────────────────
            var filteredLookup = allMenus
                .Where(m => visibleIds.Contains(m.Id))
                .ToLookup(m => m.ParentId);

            return BuildFullTree(null, filteredLookup);
        }

        /// <summary>
        /// Builds a Tenant Admin sidebar directly from the Super Admin ceiling.
        /// Tenant Admin accounts are identity users and do not require a Staff row.
        /// </summary>
        public async Task<List<object>> GetTenantSidebarAsync(int tenantId)
        {
            var allMenus = await _db.Menus.AsNoTracking()
                .Where(menu => menu.IsActive)
                .OrderBy(menu => menu.SortOrder)
                .ToListAsync();
            var grantedMenuIds = await _db.TenantMenuPermissions.AsNoTracking()
                .Where(permission => permission.TenantId == tenantId &&
                    permission.IsAllow && permission.CanView)
                .Select(permission => permission.MenuId)
                .ToHashSetAsync();
            return BuildSidebarFromGrantedMenus(allMenus, grantedMenuIds);
        }

        private static List<object> BuildSidebarFromGrantedMenus(List<Menu> allMenus, HashSet<int> grantedMenuIds)
        {
            var byId = allMenus.ToDictionary(m => m.Id);
            var visibleIds = new HashSet<int>(grantedMenuIds);

            foreach (var menuId in grantedMenuIds.ToList())
            {
                var current = byId.GetValueOrDefault(menuId);
                while (current?.ParentId != null && byId.TryGetValue(current.ParentId.Value, out var parent))
                {
                    visibleIds.Add(parent.Id);
                    current = parent;
                }
            }

            var lookup = allMenus.Where(m => visibleIds.Contains(m.Id)).ToLookup(m => m.ParentId);
            return BuildFullTree(null, lookup);
        }

        private static List<object> BuildFullTree(int? parentId, ILookup<int?, Menu> lookup)
        {
            return lookup[parentId].Select(menu => (object)new
            {
                id        = menu.Id,
                title     = menu.Title,
                icon      = menu.Icon,
                route     = menu.Route,
                sortOrder = menu.SortOrder,
                children  = BuildFullTree(menu.Id, lookup)
            }).ToList();
        }

        private static List<object> BuildFilteredTree(
            int? parentId,
            ILookup<int?, Menu> lookup,
            HashSet<int> allowedIds)
        {
            var result = new List<object>();

            foreach (var menu in lookup[parentId])
            {
                var requiredIds = menu.MenuPermissions.Select(mp => mp.PermissionId).ToList();

                // Menu with no required permissions → public (always visible)
                // Menu with required permissions → user needs at least ONE
                bool canSee = !requiredIds.Any() || requiredIds.Any(id => allowedIds.Contains(id));

                if (!canSee) continue;

                var children = BuildFilteredTree(menu.Id, lookup, allowedIds);

                // Skip parent groups whose children are all hidden
                if (!children.Any() && string.IsNullOrWhiteSpace(menu.Route) && lookup[menu.Id].Any())
                    continue;

                result.Add(new
                {
                    id        = menu.Id,
                    title     = menu.Title,
                    icon      = menu.Icon,
                    route     = menu.Route,
                    sortOrder = menu.SortOrder,
                    children
                });
            }
            return result;
        }

        // ─────────────────────────────────────────────────────────────────────
        // DEPARTMENT MATRIX
        // ─────────────────────────────────────────────────────────────────────

        public async Task<object> GetDepartmentMatrixAsync(int deptId)
        {
            var features = await _db.Features.AsNoTracking()
                .OrderBy(f => f.Module).ThenBy(f => f.FeatureKey)
                .ToListAsync();

            var personsInDept = await _db.Persons.AsNoTracking()
                .Include(p => p.Staff).ThenInclude(s => s!.Vacancy)
                .Where(p => p.Staff != null && p.Staff.Vacancy != null && p.Staff.Vacancy.OrganizationId == deptId)
                .OrderBy(p => p.FullName)
                .ToListAsync();

            var coveredPersonIds = personsInDept.Select(p => p.PersonId).ToHashSet();

            var staffViaVacancy = await _db.StaffVacancies.AsNoTracking()
                .Include(s => s.Person)
                .Include(s => s.Vacancy)
                .Where(s => s.Vacancy != null && s.Vacancy.OrganizationId == deptId)
                .OrderBy(s => s.Person != null ? s.Person.FullName : "")
                .ToListAsync();

            var extraStaff = staffViaVacancy
                .Where(s => s.PersonId == null || !coveredPersonIds.Contains(s.PersonId.Value))
                .ToList();

            var allStaffIds = personsInDept.Where(p => p.Staff != null).Select(p => p.Staff!.StaffId)
                .Concat(extraStaff.Select(s => s.StaffId))
                .ToHashSet();

            // ── New 2-tier RBAC: load StaffMenuAccess + AccessFeatures ────────
            var allMenuGrants = await _db.StaffMenuAccesses
                .AsNoTracking()
                .Include(ma => ma.AccessFeatures)
                .Where(ma => allStaffIds.Contains(ma.StaffId) && ma.IsAllow)
                .ToListAsync();

            var jobTitles = personsInDept.Select(p => p.Staff?.Vacancy?.JobTitle)
                .Concat(extraStaff.Select(s => s.Vacancy?.JobTitle))
                .Where(j => j != null).Distinct().ToList();

            var allRolePerms = await _db.RolePermissions.AsNoTracking()
                .Where(r => jobTitles.Contains(r.JobTitle) && (r.DeptId == null || r.DeptId == deptId))
                .ToListAsync();

            var allMatrixRows = await _db.DepartmentAccessMatrix.AsNoTracking()
                .Where(m => allStaffIds.Contains(m.StaffId))
                .ToListAsync();

            object ResolveCell(Guid sid, string jt, int? sDeptId, int permId)
            {
                // Check new 2-tier RBAC first
                var grants = allMenuGrants.Where(ma => ma.StaffId == sid).ToList();
                if (grants.Count > 0)
                {
                    bool deny  = grants.Any(ma => ma.AccessFeatures.Any(af => af.PermissionId == permId && !af.IsAllow));
                    bool allow = grants.Any(ma => !ma.AccessFeatures.Any() ||
                                                  ma.AccessFeatures.Any(af => af.PermissionId == permId && af.IsAllow));
                    if (deny)  return new { effectiveAccess = false, source = "MenuFeatureDeny",  hasOverride = true };
                    if (allow) return new { effectiveAccess = true,  source = "MenuFeatureAllow", hasOverride = true };
                }

                // Legacy fallback
                var rp = allRolePerms.FirstOrDefault(r => r.JobTitle == jt && r.DeptId == sDeptId && r.PermissionId == permId);
                if (rp != null) return new { effectiveAccess = rp.IsAllowed, source = "RoleDefault", hasOverride = false };

                var rpG = allRolePerms.FirstOrDefault(r => r.JobTitle == jt && r.DeptId == null && r.PermissionId == permId);
                if (rpG != null) return new { effectiveAccess = rpG.IsAllowed, source = "RoleDefault", hasOverride = false };

                var mx = allMatrixRows.FirstOrDefault(m => m.StaffId == sid && m.PermissionId == permId);
                if (mx != null) return new { effectiveAccess = mx.HasAccess, source = "Matrix", hasOverride = false };

                return new { effectiveAccess = false, source = "Denied", hasOverride = false };
            }

            var gridFromPersons = personsInDept.Select(p =>
            {
                var sid = p.Staff?.StaffId ?? Guid.Empty;
                var jt  = p.Staff?.Vacancy?.JobTitle ?? "";
                var dId = p.Staff?.Vacancy?.OrganizationId;
                return new
                {
                    staffId = sid, personId = p.PersonId, fullName = p.FullName,
                    loginId = p.Staff?.LoginId, jobTitle = jt, isHired = p.Staff != null,
                    permissions = features.Select(f => new
                    {
                        f.FeatureKey, f.FeatureName, f.Module,
                        access = sid != Guid.Empty ? ResolveCell(sid, jt, dId, f.PermissionId)
                            : (object)new { effectiveAccess = false, source = "NotHired", hasUserOverride = false }
                    }).ToList()
                };
            }).ToList();

            var gridFromStaff = extraStaff.Select(s =>
            {
                var jt  = s.Vacancy?.JobTitle ?? "";
                var dId = s.Vacancy?.OrganizationId;
                return new
                {
                    staffId = s.StaffId, personId = s.PersonId, fullName = s.Person?.FullName ?? "-",
                    loginId = s.LoginId ?? "-", jobTitle = jt, isHired = true,
                    permissions = features.Select(f => new
                    {
                        f.FeatureKey, f.FeatureName, f.Module,
                        access = ResolveCell(s.StaffId, jt, dId, f.PermissionId)
                    }).ToList()
                };
            }).ToList();

            return new
            {
                deptId,
                totalStaff = gridFromPersons.Count + gridFromStaff.Count,
                features   = features.Select(f => new { f.FeatureKey, f.FeatureName, f.Module }).ToList(),
                staff      = gridFromPersons.Cast<object>().Concat(gridFromStaff.Cast<object>()).ToList()
            };
        }

        // ─────────────────────────────────────────────────────────────────────
        // ROLE PERMISSION MANAGEMENT
        // ─────────────────────────────────────────────────────────────────────

        public async Task<(int Saved, List<string> InvalidKeys)> SetRolePermissionsAsync(
            string jobTitle, int? deptId, Dictionary<string, bool> permissions, string? setBy)
        {
            // Build FeatureKey → PermissionId map in one query
            var featureMap = await _db.Features.AsNoTracking()
                .Where(f => permissions.Keys.Contains(f.FeatureKey))
                .ToDictionaryAsync(f => f.FeatureKey, f => f.PermissionId);

            var invalidKeys = permissions.Keys.Where(k => !featureMap.ContainsKey(k)).ToList();

            int count = 0;
            foreach (var (featureKey, isAllowed) in permissions)
            {
                if (!featureMap.TryGetValue(featureKey, out int permId)) continue;

                var existing = await _db.RolePermissions
                    .FirstOrDefaultAsync(r => r.JobTitle == jobTitle && r.DeptId == deptId && r.PermissionId == permId);

                if (existing == null)
                    _db.RolePermissions.Add(new RolePermission { JobTitle = jobTitle, DeptId = deptId, PermissionId = permId, IsAllowed = isAllowed });
                else
                    existing.IsAllowed = isAllowed;

                count++;
            }

            if (count > 0) await _db.SaveChangesAsync();
            return (count, invalidKeys);
        }

        public async Task<IEnumerable<object>> GetRolePermissionsAsync(string jobTitle, int? deptId = null)
        {
            var query = _db.RolePermissions.AsNoTracking()
                .Include(r => r.Feature)
                .Where(r => r.JobTitle == jobTitle);

            if (deptId.HasValue)
                query = query.Where(r => r.DeptId == deptId || r.DeptId == null);

            return await query.OrderBy(r => r.Feature!.FeatureKey)
                .Select(r => new
                {
                    r.Id, r.JobTitle, r.DeptId,
                    r.Feature!.FeatureKey, r.Feature.FeatureName,
                    r.IsAllowed, r.PermissionId
                })
                .ToListAsync<object>();
        }

        // ─────────────────────────────────────────────────────────────────────
        // USER OVERRIDE MANAGEMENT
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Bulk-replace the full permission set for a staff member.
        ///
        /// Uses a CLEAR-THEN-REBUILD pattern:
        ///   1. Delete every existing StaffMenuAccess row for this staff (cascades to AccessFeatures).
        ///   2. Loop the incoming payload; for every key with status == "ALLOW":
        ///        • MENU_{id}        → create a StaffMenuAccess row (IsAllow = true).
        ///        • MENU_{id}_SUFFIX → create an AccessFeature row under the parent grant.
        ///   3. INHERIT / DENY / anything else → skip entirely (do not insert).
        ///   4. Single SaveChangesAsync at the end.
        ///
        /// Safety rules:
        ///   - staffId must not be Guid.Empty
        ///   - MenuId must be > 0 AND present in the Menus table (FK guard)
        ///   - Non-MENU keys (e.g. "ACCESS_GROUP_ASSIGN") are silently skipped
        /// </summary>
        public async Task<(int Saved, int Skipped, string Message)> BulkApplyOverridesAsync(
            Guid staffId,
            IReadOnlyDictionary<string, string> overrides,
            string? setBy,
            string? reason = "Admin UI")
        {
            if (overrides == null || overrides.Count == 0)
                return (0, 0, "No overrides provided.");

            if (staffId == Guid.Empty)
                return (0, 0, "Invalid staffId (empty GUID).");

            var tenantAccess = await LoadTenantCeilingAsync(staffId);
            if (tenantAccess == null)
                return (0, 0, "Staff not found.");
            var ceiling = tenantAccess.Value.Ceiling;

            // ── Step 1: Wipe all existing grants (cascade deletes AccessFeatures) ──
            var existingGrants = await _db.StaffMenuAccesses
                .Where(ma => ma.StaffId == staffId)
                .ToListAsync();

            if (existingGrants.Count > 0)
                _db.StaffMenuAccesses.RemoveRange(existingGrants);

            // ── Step 2: Pre-load valid menu IDs (FK guard) ────────────────────
            var validMenuIds = await _db.Menus.AsNoTracking()
                .Where(m => m.IsActive && ceiling.Keys.Contains(m.Id))
                .Select(m => m.Id)
                .ToHashSetAsync();

            // Seed Feature rows for MENU_* keys that are ALLOW and reference real menus
            var allowedMenuKeys = overrides
                .Where(kv => kv.Value.Trim().Equals("ALLOW", StringComparison.OrdinalIgnoreCase) ||
                             kv.Value.Trim().Equals("DENY", StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key.Trim())
                .Where(k => k.StartsWith("MENU_", StringComparison.OrdinalIgnoreCase))
                .Where(k => IsAllowedByCeiling(k, ceiling))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var key in allowedMenuKeys)
            {
                var p = key.Split('_');
                if (p.Length >= 2 && int.TryParse(p[1], out int kid) && kid > 0 && validMenuIds.Contains(kid))
                    await EnsureFeatureExistsAsync(key);
            }

            // Feature lookup (after seeding)
            var featureLookup = await _db.Features.AsNoTracking()
                .ToDictionaryAsync(f => f.FeatureKey.Trim(), f => f, StringComparer.OrdinalIgnoreCase);

            // ── Step 3: Rebuild — only insert explicit ALLOW entries ──────────
            // In-memory map: menuId → new StaffMenuAccess (not yet saved)
            var newGrantsByMenuId = new Dictionary<int, StaffMenuAccess>();
            var now     = DateTime.UtcNow;
            int saved   = 0;
            int skipped = 0;
            var deniedMenuIds = overrides
                .Where(pair => pair.Value.Trim().Equals("DENY", StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key.Trim().Split('_'))
                .Where(parts => parts.Length == 2 && int.TryParse(parts[1], out _))
                .Select(parts => int.Parse(parts[1]))
                .ToHashSet();

            foreach (var (rawKey, statusStr) in overrides)
            {
                var trimmedKey  = rawKey.Trim();
                var upperStatus = statusStr.Trim().ToUpperInvariant();

                // Only process explicit ALLOW entries — skip INHERIT, DENY, empty
                if (upperStatus != "ALLOW" && upperStatus != "DENY") { skipped++; continue; }

                // Only handle MENU_* keys — non-MENU semantic keys are not stored
                // in StaffMenuAccess and can safely be ignored here
                if (!trimmedKey.StartsWith("MENU_", StringComparison.OrdinalIgnoreCase))
                {
                    skipped++; continue;
                }

                var parts = trimmedKey.Split('_');
                // parts[0]="MENU", parts[1]=menuId, parts[2..]=optional suffix
                if (parts.Length < 2 || !int.TryParse(parts[1], out int menuId) || menuId <= 0)
                {
                    skipped++; continue;
                }

                // FK guard: menuId must exist in the Menus table
                if (!validMenuIds.Contains(menuId))
                {
                    skipped++; continue;
                }

                if (!IsAllowedByCeiling(trimmedKey, ceiling))
                {
                    skipped++; continue;
                }

                if (!featureLookup.TryGetValue(trimmedKey, out var feature))
                {
                    skipped++; continue;
                }

                bool isTopLevel = parts.Length == 2; // "MENU_8" (no suffix)

                if (isTopLevel)
                {
                    // Create the parent menu grant if it doesn't already exist in our map
                    if (!newGrantsByMenuId.ContainsKey(menuId))
                    {
                        var grant = new StaffMenuAccess
                        {
                            StaffId     = staffId,
                            MenuId      = menuId,
                            IsAllow     = upperStatus == "ALLOW",
                            GrantedDate = now
                        };
                        _db.StaffMenuAccesses.Add(grant);
                        newGrantsByMenuId[menuId] = grant;
                    }
                    else
                    {
                        newGrantsByMenuId[menuId].IsAllow = upperStatus == "ALLOW";
                    }
                    saved++;
                }
                else
                {
                    if (deniedMenuIds.Contains(menuId))
                    {
                        skipped++;
                        continue;
                    }
                    // Feature-level key (e.g. "MENU_8_VIEW")
                    // Ensure the parent grant exists first
                    if (!newGrantsByMenuId.TryGetValue(menuId, out var grant))
                    {
                        grant = new StaffMenuAccess
                        {
                            StaffId     = staffId,
                            MenuId      = menuId,
                            IsAllow     = true,
                            GrantedDate = now
                        };
                        _db.StaffMenuAccesses.Add(grant);
                        newGrantsByMenuId[menuId] = grant;
                    }

                    // Add the AccessFeature row (IsAllow = true — DENY rows are never inserted)
                    grant.AccessFeatures.Add(new AccessFeature
                    {
                        PermissionId = feature.PermissionId,
                        IsAllow      = upperStatus == "ALLOW"
                    });
                    saved++;
                }
            }

            // ── Step 4: Persist everything in one round-trip ─────────────────
            await SaveStaffAccessChangesAsync(staffId);
            return (saved, skipped, $"{saved} permission(s) saved, {skipped} skipped.");
        }

        /// <summary>
        /// Replaces the same permission set for many staff members in one unit of work.
        /// Shared menu/feature metadata is loaded once, avoiding one HTTP request and
        /// several repeated database queries per selected user.
        /// </summary>
        public async Task<(int UsersUpdated, int Saved, int Skipped, string Message)> BulkApplyOverridesToStaffAsync(
            IReadOnlyCollection<Guid> requestedStaffIds,
            IReadOnlyDictionary<string, string> overrides,
            string? setBy)
        {
            var staffIds = requestedStaffIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (staffIds.Length == 0) return (0, 0, 0, "No staff members were selected.");
            if (overrides == null || overrides.Count == 0) return (0, 0, 0, "No overrides provided.");

            var validStaff = await _db.StaffVacancies.AsNoTracking()
                .Where(s => staffIds.Contains(s.StaffId))
                .Select(s => new { s.StaffId, s.TenantId }).ToArrayAsync();
            if (validStaff.Length != staffIds.Length)
                return (0, 0, 0, "One or more selected staff members were not found.");
            var targetTenantIds = validStaff.Select(s => s.TenantId).Distinct().ToArray();
            if (targetTenantIds.Length != 1)
                return (0, 0, 0, "Staff access can only be updated for one tenant at a time.");
            var targetTenantId = targetTenantIds[0];
            var validStaffIds = validStaff.Select(s => s.StaffId).ToArray();
            var ceiling = await _db.TenantMenuPermissions.AsNoTracking()
                .Where(p => p.TenantId == targetTenantId && p.IsAllow)
                .ToDictionaryAsync(p => p.MenuId,
                    p => new TenantCeiling(p.CanView, p.CanAdd, p.CanEdit, p.CanDelete));
            if (ceiling.Count == 0)
                return (0, 0, 0, "This tenant has no delegable menu access.");

            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
            // A retry re-enters this delegate using the scoped DbContext. Clear any
            // entities left from the failed attempt before rebuilding the graph.
            _db.ChangeTracker.Clear();
            await using var transaction = await _db.Database.BeginTransactionAsync();
            var menus = await _db.Menus.AsNoTracking()
                .Where(m => m.IsActive && ceiling.Keys.Contains(m.Id))
                .Select(m => new { m.Id, m.Title }).ToListAsync();
            var menuById = menus.ToDictionary(m => m.Id);
            var requestedKeys = overrides
                .Where(pair => pair.Value.Trim().Equals("ALLOW", StringComparison.OrdinalIgnoreCase) ||
                               pair.Value.Trim().Equals("DENY", StringComparison.OrdinalIgnoreCase))
                .Select(pair => new
                {
                    Key = pair.Key.Trim().ToUpperInvariant(),
                    IsAllow = pair.Value.Trim().Equals("ALLOW", StringComparison.OrdinalIgnoreCase)
                })
                .Where(item => item.Key.StartsWith("MENU_", StringComparison.Ordinal))
                .Where(item => IsAllowedByCeiling(item.Key, ceiling))
                .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last())
                .ToArray();
            var requestedKeyNames = requestedKeys.Select(item => item.Key).ToArray();

            var parsed = new List<(string Key, int MenuId, bool IsTopLevel, bool IsAllow)>();
            var skippedPerUser = overrides.Count - requestedKeys.Length;
            foreach (var item in requestedKeys)
            {
                var key = item.Key;
                var parts = key.Split('_');
                if (parts.Length < 2 || !int.TryParse(parts[1], out var menuId) || !menuById.ContainsKey(menuId))
                { skippedPerUser++; continue; }
                parsed.Add((key, menuId, parts.Length == 2, item.IsAllow));
            }

            // Seed any missing MENU_* features in a single save, not once per key/user.
            var featureIds = await _db.Features.AsNoTracking()
                .Where(f => requestedKeyNames.Contains(f.FeatureKey))
                .ToDictionaryAsync(f => f.FeatureKey, f => f.PermissionId, StringComparer.OrdinalIgnoreCase);
            var missingFeatures = parsed.Where(item => !featureIds.ContainsKey(item.Key))
                .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
                .Select(item =>
                {
                    var suffix = item.Key.Split('_').Length >= 3 ? string.Join("_", item.Key.Split('_').Skip(2)) : "";
                    var title = menuById[item.MenuId].Title;
                    var name = suffix switch { "VIEW" => $"{title} - View", "ADD" => $"{title} - Add", "EDIT" => $"{title} - Edit", "DELETE" => $"{title} - Delete", "" => title, _ => $"{title} - {suffix}" };
                    return new Feature { FeatureKey = item.Key, FeatureName = name, Module = "Menu" };
                }).ToList();
            if (missingFeatures.Count > 0)
            {
                _db.Features.AddRange(missingFeatures);
                await _db.SaveChangesAsync();
                foreach (var feature in missingFeatures)
                    featureIds[feature.FeatureKey] = feature.PermissionId;
            }

            var permissionRows = parsed
                .Where(item => featureIds.ContainsKey(item.Key))
                .Select(item => new { item.MenuId, PermissionId = featureIds[item.Key], item.IsTopLevel, item.IsAllow })
                .Distinct()
                .ToArray();
            var saved = validStaffIds.Length * permissionRows.Length;
            await _db.Database.ExecuteSqlRawAsync(
                "EXEC dbo.usp_Rbac_ReplaceStaffAccess @StaffIdsJson, @PermissionsJson, @GrantedBy",
                new SqlParameter("@StaffIdsJson", JsonSerializer.Serialize(validStaffIds)),
                new SqlParameter("@PermissionsJson", JsonSerializer.Serialize(permissionRows)),
                new SqlParameter("@GrantedBy", (object?)setBy ?? DBNull.Value));
            await transaction.CommitAsync();
            foreach (var staffId in validStaffIds)
                InvalidateStaff(staffId);
            var skipped = skippedPerUser * validStaffIds.Length;
            return (validStaffIds.Length, saved, skipped, $"Access updated for {validStaffIds.Length} user(s).");
            });
        }

        /// <summary>Remove every StaffMenuAccess row for a staff member (one query + one save).</summary>
        public async Task<int> ClearStaffOverridesAsync(Guid staffId)
        {
            var rows = await _db.StaffMenuAccesses
                .Where(ma => ma.StaffId == staffId)
                .ToListAsync();

            if (rows.Count == 0)
            {
                InvalidateStaff(staffId);
                return 0;
            }

            _db.StaffMenuAccesses.RemoveRange(rows); // CASCADE deletes AccessFeatures
            await SaveStaffAccessChangesAsync(staffId);
            return rows.Count;
        }

        /// <summary>
        /// Additive multi-user grant: add selected MENU_* keys to each staff member
        /// without wiping their existing access (Admin Access "Grant" mode).
        /// </summary>
        public async Task<(int UsersUpdated, int GrantsAdded)> BulkGrantToStaffAsync(
            IReadOnlyCollection<Guid> requestedStaffIds,
            IReadOnlyCollection<string> featureKeys,
            string? setBy,
            int? expectedTenantId = null)
        {
            var staffIds = requestedStaffIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (staffIds.Length == 0)
                throw new ArgumentException("Select at least one staff member.");
            if (featureKeys == null || featureKeys.Count == 0)
                throw new ArgumentException("Select at least one menu to grant.");

            var validStaff = await _db.StaffVacancies.IgnoreQueryFilters().AsNoTracking()
                .Where(s => staffIds.Contains(s.StaffId))
                .Select(s => new { s.StaffId, s.TenantId })
                .ToArrayAsync();
            if (validStaff.Length != staffIds.Length)
                throw new ArgumentException("One or more selected staff members were not found.");

            var tenantIds = validStaff.Select(s => s.TenantId).Distinct().ToArray();
            if (tenantIds.Length != 1)
                throw new ArgumentException("Staff access can only be updated for one tenant at a time.");
            var tenantId = tenantIds[0];
            if (expectedTenantId.HasValue && expectedTenantId.Value != tenantId)
                throw new ArgumentException("Selected staff do not belong to the expected tenant.");

            var ceiling = await _db.TenantMenuPermissions.AsNoTracking()
                .Where(p => p.TenantId == tenantId && p.IsAllow)
                .ToDictionaryAsync(p => p.MenuId,
                    p => new TenantCeiling(p.CanView, p.CanAdd, p.CanEdit, p.CanDelete));
            if (ceiling.Count == 0)
                throw new InvalidOperationException("This tenant has no delegable menu access.");

            var allowedKeys = featureKeys
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim().ToUpperInvariant())
                .Where(k => k.StartsWith("MENU_", StringComparison.Ordinal))
                .Where(k => IsAllowedByCeiling(k, ceiling))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (allowedKeys.Length == 0)
                throw new ArgumentException("None of the selected permissions are within the tenant ceiling.");

            foreach (var key in allowedKeys)
                await EnsureFeatureExistsAsync(key);

            var featureLookup = await _db.Features.AsNoTracking()
                .Where(f => allowedKeys.Contains(f.FeatureKey))
                .ToDictionaryAsync(f => f.FeatureKey, f => f, StringComparer.OrdinalIgnoreCase);

            var ceilingMenuIds = ceiling.Keys.ToList();
            var validMenuIds = await _db.Menus.AsNoTracking()
                .Where(m => m.IsActive && ceilingMenuIds.Contains(m.Id))
                .Select(m => m.Id)
                .ToHashSetAsync();

            var grantsAdded = 0;
            var now = DateTime.UtcNow;

            foreach (var staffId in staffIds)
            {
                var existing = await _db.StaffMenuAccesses
                    .IgnoreQueryFilters()
                    .Include(ma => ma.AccessFeatures)
                    .Where(ma => ma.StaffId == staffId)
                    .ToListAsync();
                var byMenu = existing.ToDictionary(ma => ma.MenuId);

                foreach (var key in allowedKeys)
                {
                    if (!featureLookup.TryGetValue(key, out var feature)) continue;
                    var parts = key.Split('_');
                    if (parts.Length < 2 || !int.TryParse(parts[1], out var menuId) || !validMenuIds.Contains(menuId))
                        continue;

                    var isTopLevel = parts.Length == 2;
                    if (!byMenu.TryGetValue(menuId, out var grant))
                    {
                        grant = new StaffMenuAccess
                        {
                            StaffId = staffId,
                            MenuId = menuId,
                            IsAllow = true,
                            GrantedBy = setBy,
                            GrantedDate = now
                        };
                        _db.StaffMenuAccesses.Add(grant);
                        byMenu[menuId] = grant;
                        grantsAdded++;
                    }
                    else if (!grant.IsAllow)
                    {
                        grant.IsAllow = true;
                        grant.GrantedBy = setBy;
                        grant.GrantedDate = now;
                        grantsAdded++;
                    }

                    if (!isTopLevel)
                    {
                        var af = grant.AccessFeatures.FirstOrDefault(x => x.PermissionId == feature.PermissionId);
                        if (af == null)
                        {
                            grant.AccessFeatures.Add(new AccessFeature
                            {
                                PermissionId = feature.PermissionId,
                                IsAllow = true
                            });
                            grantsAdded++;
                        }
                        else if (!af.IsAllow)
                        {
                            af.IsAllow = true;
                            grantsAdded++;
                        }
                    }
                }
            }

            await _db.SaveChangesAsync();
            foreach (var staffId in staffIds)
                InvalidateStaff(staffId);
            return (staffIds.Length, grantsAdded);
        }

        /// <summary>
        /// Soft-revoke selected menus for many staff (IsAllow = false). Keeps other menus intact.
        /// </summary>
        public async Task<int> BulkRemoveStaffMenusAsync(
            IReadOnlyCollection<Guid> requestedStaffIds,
            IReadOnlyCollection<int> menuIds,
            int expectedTenantId)
        {
            var staffIds = requestedStaffIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (staffIds.Length == 0)
                throw new ArgumentException("Select at least one staff member.");
            if (menuIds == null || menuIds.Count == 0)
                throw new ArgumentException("Select at least one menu to revoke.");

            var validStaff = await _db.StaffVacancies.IgnoreQueryFilters().AsNoTracking()
                .Where(s => staffIds.Contains(s.StaffId))
                .Select(s => new { s.StaffId, s.TenantId })
                .ToArrayAsync();
            if (validStaff.Length != staffIds.Length)
                throw new ArgumentException("One or more selected staff members were not found.");
            if (validStaff.Any(s => s.TenantId != expectedTenantId))
                throw new ArgumentException("Selected staff must all belong to the same tenant.");

            var targetMenus = menuIds.Where(id => id > 0).Distinct().ToArray();
            var validMenus = await _db.TenantMenuPermissions.IgnoreQueryFilters().AsNoTracking()
                .Where(permission => permission.TenantId == expectedTenantId &&
                                     permission.IsAllow && targetMenus.Contains(permission.MenuId))
                .Select(permission => permission.MenuId)
                .ToHashSetAsync();
            if (validMenus.Count != targetMenus.Length)
                throw new ArgumentException("One or more selected menus are outside the tenant access ceiling.");

            var rows = await _db.StaffMenuAccesses
                .IgnoreQueryFilters()
                .Include(ma => ma.AccessFeatures)
                .Where(ma => staffIds.Contains(ma.StaffId) && targetMenus.Contains(ma.MenuId))
                .ToListAsync();

            var existing = rows.ToDictionary(row => (row.StaffId, row.MenuId));
            foreach (var staffId in staffIds)
            foreach (var menuId in targetMenus)
            {
                if (existing.TryGetValue((staffId, menuId), out var row))
                {
                    row.IsAllow = false;
                    row.AccessFeatures.Clear();
                }
                else
                {
                    _db.StaffMenuAccesses.Add(new StaffMenuAccess
                    {
                        StaffId = staffId,
                        MenuId = menuId,
                        IsAllow = false,
                        GrantedDate = DateTime.UtcNow
                    });
                }
            }

            await _db.SaveChangesAsync();

            foreach (var staffId in staffIds)
                InvalidateStaff(staffId);

            return staffIds.Length;
        }

        /// <summary>
        /// Set a single permission override by FeatureKey string.
        /// MENU_{id} keys control the menu grant; MENU_{id}_* keys control features within a grant.
        /// Non-MENU keys (e.g. ACCESS_GROUP_ASSIGN) are attached as AccessFeature rows on an
        /// existing menu grant, or rejected if no grant exists.
        ///
        /// Safety:
        ///   - staffId must not be Guid.Empty
        ///   - For MENU_* keys, menuId must be > 0 AND exist in the Menus table
        /// </summary>
        public async Task<(bool Success, string Message)> SetUserOverrideAsync(
            Guid staffId, string featureKey, PermissionStatus status, string? setBy, string? reason)
        {
            if (staffId == Guid.Empty)
                return (false, "Invalid staffId (empty GUID).");

            if (!await _db.StaffVacancies.AnyAsync(s => s.StaffId == staffId))
                return (false, $"Staff {staffId} not found.");

            bool isMenuKey = featureKey.StartsWith("MENU_", StringComparison.OrdinalIgnoreCase);

            if (isMenuKey)
            {
                // Parse MENU_{menuId} or MENU_{menuId}_SUFFIX
                var parts = featureKey.Split('_');
                if (parts.Length < 2 || !int.TryParse(parts[1], out int menuId) || menuId <= 0)
                    return (false, $"Invalid feature key format: '{featureKey}'. Expected MENU_{{id}} or MENU_{{id}}_SUFFIX.");

                // Guard: MenuId must exist in the Menus table
                if (!await _db.Menus.AnyAsync(m => m.Id == menuId))
                    return (false, $"Menu {menuId} does not exist. Cannot create a menu grant for a non-existent menu.");

                await EnsureFeatureExistsAsync(featureKey);

                var feature = await _db.Features.AsNoTracking()
                    .FirstOrDefaultAsync(f => f.FeatureKey == featureKey);

                if (feature == null)
                    return (false, $"Feature '{featureKey}' could not be created or found.");

                bool isTopLevel = parts.Length == 2;

                var grant = await _db.StaffMenuAccesses
                    .Include(ma => ma.AccessFeatures)
                    .FirstOrDefaultAsync(ma => ma.StaffId == staffId && ma.MenuId == menuId);

                if (isTopLevel)
                {
                    if (status == PermissionStatus.INHERIT)
                    {
                        if (grant != null)
                        {
                            _db.StaffMenuAccesses.Remove(grant); // CASCADE deletes AccessFeatures
                            await SaveStaffAccessChangesAsync(staffId);
                        }
                        return (true, $"Menu grant removed — '{featureKey}' reverted to no access.");
                    }

                    bool isAllow = status == PermissionStatus.ALLOW;
                    if (grant == null)
                    {
                        _db.StaffMenuAccesses.Add(new StaffMenuAccess
                        {
                            StaffId = staffId, MenuId = menuId, IsAllow = isAllow, GrantedDate = DateTime.UtcNow
                        });
                    }
                    else
                    {
                        grant.IsAllow = isAllow;
                    }
                    await SaveStaffAccessChangesAsync(staffId);
                    return (true, $"Menu grant set: '{featureKey}' = {status} for staff {staffId}.");
                }
                else
                {
                    // Feature-level override within a menu grant
                    if (grant == null)
                    {
                        if (status == PermissionStatus.INHERIT)
                            return (true, "No grant exists; nothing to remove.");

                        grant = new StaffMenuAccess
                        {
                            StaffId = staffId, MenuId = menuId, IsAllow = true, GrantedDate = DateTime.UtcNow
                        };
                        _db.StaffMenuAccesses.Add(grant);
                    }

                    var af = grant.AccessFeatures.FirstOrDefault(x => x.PermissionId == feature.PermissionId);
                    if (status == PermissionStatus.INHERIT)
                    {
                        if (af != null) { _db.AccessFeatures.Remove(af); grant.AccessFeatures.Remove(af); }
                    }
                    else
                    {
                        bool isAllow = status == PermissionStatus.ALLOW;
                        if (af == null)
                            grant.AccessFeatures.Add(new AccessFeature { PermissionId = feature.PermissionId, IsAllow = isAllow });
                        else
                            af.IsAllow = isAllow;
                    }
                    await SaveStaffAccessChangesAsync(staffId);
                    return (true, $"Feature override set: '{featureKey}' = {status} for staff {staffId}.");
                }
            }
            else
            {
                // Non-MENU system feature key (e.g. "ACCESS_GROUP_ASSIGN")
                var feature = await _db.Features.AsNoTracking()
                    .FirstOrDefaultAsync(f => f.FeatureKey == featureKey);

                if (feature == null)
                    return (false, $"Feature '{featureKey}' not found. Use GET /api/access/features to see valid keys.");

                // Attach to an existing active menu grant
                var parentGrant = await _db.StaffMenuAccesses
                    .Include(ma => ma.AccessFeatures)
                    .Where(ma => ma.StaffId == staffId && ma.IsAllow)
                    .FirstOrDefaultAsync(ma => ma.AccessFeatures.Any(af => af.PermissionId == feature.PermissionId))
                    ?? await _db.StaffMenuAccesses
                        .Include(ma => ma.AccessFeatures)
                        .FirstOrDefaultAsync(ma => ma.StaffId == staffId && ma.IsAllow);

                if (parentGrant == null)
                    return (false, $"No active menu grant found for staff {staffId}. Grant at least one menu first.");

                var af = parentGrant.AccessFeatures.FirstOrDefault(x => x.PermissionId == feature.PermissionId);
                if (status == PermissionStatus.INHERIT)
                {
                    if (af != null) { _db.AccessFeatures.Remove(af); parentGrant.AccessFeatures.Remove(af); }
                }
                else
                {
                    bool isAllow = status == PermissionStatus.ALLOW;
                    if (af == null)
                        parentGrant.AccessFeatures.Add(new AccessFeature { PermissionId = feature.PermissionId, IsAllow = isAllow });
                    else
                        af.IsAllow = isAllow;
                }
                await SaveStaffAccessChangesAsync(staffId);
                return (true, $"Feature override set: '{featureKey}' = {status} for staff {staffId}.");
            }
        }

        public async Task<(bool Success, string Message)> RemoveUserOverrideAsync(Guid staffId, string featureKey)
        {
            var parts = featureKey.Split('_');
            if (parts.Length < 2 || !int.TryParse(parts[1], out int menuId))
                return (false, $"Invalid key '{featureKey}'.");

            bool isTopLevel = parts.Length == 2;
            var grant = await _db.StaffMenuAccesses
                .Include(ma => ma.AccessFeatures)
                .FirstOrDefaultAsync(ma => ma.StaffId == staffId && ma.MenuId == menuId);

            if (grant == null) return (false, "No access grant found for this menu.");

            if (isTopLevel)
            {
                _db.StaffMenuAccesses.Remove(grant);
            }
            else
            {
                var feature = await _db.Features.AsNoTracking()
                    .FirstOrDefaultAsync(f => f.FeatureKey == featureKey);
                if (feature == null) return (false, "Feature not found.");
                var af = grant.AccessFeatures.FirstOrDefault(x => x.PermissionId == feature.PermissionId);
                if (af == null) return (false, "Feature override not found.");
                _db.AccessFeatures.Remove(af);
            }
            await SaveStaffAccessChangesAsync(staffId);
            return (true, $"Override removed — '{featureKey}' reverted.");
        }

        public async Task<IEnumerable<object>> GetUserOverridesAsync(Guid staffId) =>
            await _db.StaffMenuAccesses.AsNoTracking()
                .Include(ma => ma.AccessFeatures).ThenInclude(af => af.Feature)
                .Include(ma => ma.Menu)
                .Where(ma => ma.StaffId == staffId)
                .OrderBy(ma => ma.MenuId)
                .Select(ma => new
                {
                    menuId      = ma.MenuId,
                    menuTitle   = ma.Menu != null ? ma.Menu.Title : $"Menu {ma.MenuId}",
                    isAllow     = ma.IsAllow,
                    grantedDate = ma.GrantedDate,
                    features    = ma.AccessFeatures.Select(af => new
                    {
                        permissionId = af.PermissionId,
                        featureKey   = af.Feature != null ? af.Feature.FeatureKey   : string.Empty,
                        featureName  = af.Feature != null ? af.Feature.FeatureName  : string.Empty,
                        af.IsAllow
                    }).ToList()
                })
                .ToListAsync<object>();

        // ─────────────────────────────────────────────────────────────────────
        // MENU BUNDLE GRANT / REVOKE (admin assigns whole sidebar section)
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Returns all FeatureKeys required by a menu and all its descendants.
        /// </summary>
        public async Task<IReadOnlyList<string>> GetMenuFeatureKeysAsync(int menuId)
        {
            var allMenus = await _db.Menus.AsNoTracking()
                .Include(m => m.MenuPermissions)
                    .ThenInclude(mp => mp.Feature)
                .Where(m => m.IsActive)
                .ToListAsync();

            if (!allMenus.Any(m => m.Id == menuId)) return Array.Empty<string>();

            var lookup = allMenus.ToLookup(m => m.ParentId);
            var keys   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Collect(int id)
            {
                var menu = allMenus.First(m => m.Id == id);
                foreach (var mp in menu.MenuPermissions.Where(mp => mp.Feature != null))
                    keys.Add(mp.Feature!.FeatureKey);
                foreach (var child in lookup[id]) Collect(child.Id);
            }
            Collect(menuId);

            return keys.OrderBy(k => k).ToList();
        }

        public async Task<(bool Success, string Message, IReadOnlyList<string> GrantedKeys)>
            GrantMenuAccessAsync(Guid staffId, int menuId, string? setBy, string? reason)
        {
            if (!await _db.StaffVacancies.AnyAsync(s => s.StaffId == staffId))
                return (false, $"Staff {staffId} not found.", Array.Empty<string>());

            var menu = await _db.Menus.AsNoTracking().FirstOrDefaultAsync(m => m.Id == menuId && m.IsActive);
            if (menu == null)
                return (false, $"Menu {menuId} not found.", Array.Empty<string>());

            var featureKeys = await GetMenuFeatureKeysAsync(menuId);
            if (featureKeys.Count == 0)
                return (false, $"Menu '{menu.Title}' has no permission keys.", Array.Empty<string>());

            var payload = featureKeys.ToDictionary(k => k, _ => "ALLOW", StringComparer.OrdinalIgnoreCase);
            await BulkApplyOverridesAsync(staffId, payload, setBy, reason);

            return (true, $"Granted {featureKeys.Count} feature(s) from menu '{menu.Title}'.", featureKeys);
        }

        public async Task<(bool Success, string Message, IReadOnlyList<string> RevokedKeys)>
            RevokeMenuAccessAsync(Guid staffId, int menuId)
        {
            var menu = await _db.Menus.AsNoTracking().FirstOrDefaultAsync(m => m.Id == menuId);
            if (menu == null) return (false, $"Menu {menuId} not found.", Array.Empty<string>());

            var featureKeys = await GetMenuFeatureKeysAsync(menuId);
            if (featureKeys.Count == 0)
                return (true, $"No feature keys linked to menu '{menu.Title}'.", featureKeys);

            var payload = featureKeys.ToDictionary(k => k, _ => "INHERIT", StringComparer.OrdinalIgnoreCase);
            await BulkApplyOverridesAsync(staffId, payload, null, "Menu revoke");

            return (true, $"Removed override(s) for menu '{menu.Title}'.", featureKeys);
        }

        public async Task<IEnumerable<object>> GetMenuPermissionTreeAsync()
        {
            var menus = await _db.Menus.AsNoTracking()
                .Include(m => m.MenuPermissions).ThenInclude(mp => mp.Feature)
                .Where(m => m.IsActive)
                .OrderBy(m => m.SortOrder)
                .ToListAsync();

            var lookup = menus.ToLookup(m => m.ParentId);

            HashSet<string> CollectDescendantKeys(int id)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void Walk(int nodeId)
                {
                    var m = menus.First(x => x.Id == nodeId);
                    foreach (var mp in m.MenuPermissions.Where(mp => mp.Feature != null))
                        set.Add(mp.Feature!.FeatureKey);
                    foreach (var c in lookup[nodeId]) Walk(c.Id);
                }
                Walk(id);
                return set;
            }

            List<object> BuildTree(int? parentId)
            {
                return lookup[parentId].Select(menu => (object)new
                {
                    menu.Id, menu.Title, menu.Icon, menu.Route, menu.ParentId, menu.SortOrder,
                    directPermissions = menu.MenuPermissions
                        .Where(mp => mp.Feature != null)
                        .Select(mp => mp.Feature!.FeatureKey).ToList(),
                    allPermissions = CollectDescendantKeys(menu.Id).OrderBy(k => k).ToList(),
                    children       = BuildTree(menu.Id)
                }).ToList();
            }

            return BuildTree(null);
        }

        // ─────────────────────────────────────────────────────────────────────
        // SEED HELPERS
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Seeds MENU_{id}, MENU_{id}_VIEW/ADD/EDIT/DELETE into Features for every active menu.
        /// Also creates MenuPermission links so each menu requires its own MENU_{id} feature.
        /// Idempotent.
        /// </summary>
        public async Task<(int Added, int Skipped)> SeedMenuFeaturesAsync()
        {
            var menus = await _db.Menus.AsNoTracking()
                .Include(m => m.MenuPermissions)
                .Where(m => m.IsActive)
                .ToListAsync();

            var existingKeys = await _db.Features.Select(f => f.FeatureKey).ToHashSetAsync();

            var toAdd = new List<Feature>();
            foreach (var menu in menus)
            {
                var keysToCreate = new[]
                {
                    ($"MENU_{menu.Id}",        menu.Title,               "Menu"),
                    ($"MENU_{menu.Id}_VIEW",   $"{menu.Title} - View",   "Menu"),
                    ($"MENU_{menu.Id}_ADD",    $"{menu.Title} - Add",    "Menu"),
                    ($"MENU_{menu.Id}_EDIT",   $"{menu.Title} - Edit",   "Menu"),
                    ($"MENU_{menu.Id}_DELETE", $"{menu.Title} - Delete", "Menu"),
                };

                foreach (var (key, name, module) in keysToCreate)
                {
                    if (!existingKeys.Contains(key))
                        toAdd.Add(new Feature { FeatureKey = key, FeatureName = name, Module = module });
                }
            }

            if (toAdd.Count > 0)
            {
                _db.Features.AddRange(toAdd);
                await _db.SaveChangesAsync();
            }

            return (toAdd.Count, menus.Count * 5 - toAdd.Count);
        }

        /// <summary>
        /// Auto-creates a Feature record for MENU_* keys that don't exist yet.
        /// Prevents FK violations when granting access before seed has run.
        /// </summary>
        /// <summary>Public wrapper for menu feature seeding when granting person access.</summary>
        public async Task EnsureMenuFeatureExistsPublicAsync(int menuId) =>
            await EnsureFeatureExistsAsync($"MENU_{menuId}");

        private async Task EnsureFeatureExistsAsync(string featureKey)
        {
            featureKey = featureKey.Trim().ToUpperInvariant();

            // Reuse an entity already added by this DbContext. Without this check,
            // repeated keys in one unit of work can queue duplicate INSERTs.
            if (_db.Features.Local.Any(f =>
                    f.FeatureKey.Equals(featureKey, StringComparison.OrdinalIgnoreCase))) return;

            if (await _db.Features.AsNoTracking().AnyAsync(f => f.FeatureKey == featureKey)) return;

            // Only auto-create Feature rows for MENU_* keys
            if (!featureKey.StartsWith("MENU_", StringComparison.OrdinalIgnoreCase)) return;

            var parts = featureKey.Split('_');
            if (parts.Length < 2 || !int.TryParse(parts[1], out int menuId) || menuId <= 0) return;

            // ── Guard: only create Feature rows for menus that actually exist ──
            // If the menu doesn't exist in the Menus table we would later try to
            // insert a StaffMenuAccess row with that MenuId and hit the FK constraint.
            var menu = await _db.Menus.AsNoTracking().FirstOrDefaultAsync(m => m.Id == menuId);
            if (menu == null) return; // menu doesn't exist — do not create the Feature row

            string suffix = parts.Length >= 3 ? string.Join("_", parts.Skip(2)) : "";
            string name   = suffix switch
            {
                "VIEW"   => $"{menu.Title} - View",
                "ADD"    => $"{menu.Title} - Add",
                "EDIT"   => $"{menu.Title} - Edit",
                "DELETE" => $"{menu.Title} - Delete",
                "VIEW_SELF" => $"{menu.Title} - View Self Attendance",
                "CURRENT_MONTH" => $"{menu.Title} - View Current Month",
                "PREVIOUS_MONTHS" => $"{menu.Title} - View Previous Months",
                "VIEW_EMPLOYEES" => $"{menu.Title} - View Employee Attendance",
                "VIEW_ALL_EMPLOYEES" => $"{menu.Title} - View All Employees Attendance",
                "OWN_HISTORY" => $"{menu.Title} - View Own Previous Months",
                "TEAM_HISTORY" => $"{menu.Title} - View Team Previous Months",
                ""       => menu.Title,
                _        => $"{menu.Title} - {suffix}"
            };

            var pendingFeature = new Feature { FeatureKey = featureKey, FeatureName = name, Module = "Menu" };
            _db.Features.Add(pendingFeature);
            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (
                ex.InnerException is Microsoft.Data.SqlClient.SqlException sql &&
                (sql.Number == 2601 || sql.Number == 2627))
            {
                // Another request inserted the same unique FeatureKey after our
                // existence check. Detaching is essential: leaving the failed
                // Added entity tracked makes the caller's next SaveChanges retry
                // the duplicate INSERT (the MENU_5045 failure).
                _db.Entry(pendingFeature).State = EntityState.Detached;
            }
        }
    }
}
