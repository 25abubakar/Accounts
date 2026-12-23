using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Accounts.Services.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Accounts.Controllers
{
    [ApiController]
    [Route("api/rbac")]
    [Authorize]
    [Produces("application/json")]
    public class RbacController : ControllerBase
    {
        private readonly RbacService          _rbac;
        private readonly ApplicationDbContext _db;
        private readonly IPersonAccessService _personAccess;
        private readonly IRealtimePublisher    _realtime;

        public RbacController(
            RbacService rbac,
            ApplicationDbContext db,
            IPersonAccessService personAccess,
            IRealtimePublisher realtime)
        {
            _rbac          = rbac;
            _db            = db;
            _personAccess  = personAccess;
            _realtime      = realtime;
        }

        private Task NotifyAccessChangedAsync(Guid staffId, int tenantId) =>
            _realtime.PublishEventToStaffAsync(
                staffId,
                RealtimeEventDto.Create(
                    RealtimeEventTypes.RbacChanged,
                    "rbac",
                    "permissions-updated",
                    tenantId,
                    staffId.ToString()));

        private string? CurrentUserId =>
            User.FindFirstValue(ClaimTypes.NameIdentifier);

        private bool IsSuperAdminUser =>
            User.IsInRole("SuperAdmin") ||
            string.Equals(User.FindFirstValue(ITenantService.ClaimIsSuperAdmin), "true", StringComparison.OrdinalIgnoreCase);

        private bool IsTenantAdminUser =>
            User.IsInRole("TenantAdmin") ||
            string.Equals(User.FindFirstValue(ITenantService.ClaimIsTenantAdmin), "true", StringComparison.OrdinalIgnoreCase);

        private async Task<int?> CurrentTenantIdAsync()
        {
            if (int.TryParse(User.FindFirstValue(ITenantService.ClaimTenantId), out var claimedTenantId))
                return claimedTenantId;

            var identityUserId = CurrentUserId;
            if (string.IsNullOrWhiteSpace(identityUserId)) return null;
            return await _db.Users.AsNoTracking()
                .OfType<ApplicationUser>()
                .Where(user => user.Id == identityUserId)
                .Select(user => user.TenantId)
                .FirstOrDefaultAsync();
        }

        private async Task<Guid?> CurrentStaffIdAsync()
        {
            var identityUserId = CurrentUserId;
            if (string.IsNullOrWhiteSpace(identityUserId)) return null;

            return await _db.Persons
                .AsNoTracking()
                .Where(person => person.IdentityUserId == identityUserId && person.Staff != null)
                .Select(person => (Guid?)person.Staff!.StaffId)
                .FirstOrDefaultAsync();
        }

        private async Task<int?> AuthorizedTenantForStaffAsync(IEnumerable<Guid> staffIds)
        {
            var ids = staffIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (ids.Length == 0) return null;

            var tenantIds = await _db.StaffVacancies.IgnoreQueryFilters().AsNoTracking()
                .Where(staff => ids.Contains(staff.StaffId))
                .Select(staff => staff.TenantId)
                .Distinct()
                .ToArrayAsync();
            if (tenantIds.Length != 1) return null;

            if (IsSuperAdminUser) return tenantIds[0];
            var currentTenantId = await CurrentTenantIdAsync();
            return currentTenantId.HasValue && currentTenantId.Value == tenantIds[0]
                ? currentTenantId
                : null;
        }

        private async Task<bool> HasAccessControlPermissionAsync(params string[] actions)
        {
            if (IsSuperAdminUser) return true;
            // Access Control is owned by the Tenant Admin role. The tenant
            // ceiling limits what can be delegated; it does not gate access to
            // the delegation screen itself.
            if (IsTenantAdminUser) return (await CurrentTenantIdAsync()).HasValue;

            var normalizedActions = actions
                .Where(action => !string.IsNullOrWhiteSpace(action))
                .Select(action => action.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var accessMenuIds = await _db.Menus.AsNoTracking()
                .Where(menu => menu.IsActive &&
                    (menu.Route == "/access/admin" ||
                     menu.Route == "/access/groups" ||
                     menu.Title == "Access Control" ||
                     menu.Title == "Access Groups" ||
                     menu.Title == "Dept Permissions"))
                .Select(menu => menu.Id)
                .ToListAsync();

            if (IsTenantAdminUser || User.IsInRole("Admin"))
            {
                var tenantId = await CurrentTenantIdAsync();
                if (!tenantId.HasValue) return false;

                var ceiling = await _db.TenantMenuPermissions.AsNoTracking()
                    .Where(permission => permission.TenantId == tenantId.Value &&
                        permission.IsAllow && accessMenuIds.Contains(permission.MenuId))
                    .Select(permission => new
                    {
                        permission.CanView,
                        permission.CanAdd,
                        permission.CanEdit,
                        permission.CanDelete
                    })
                    .ToListAsync();

                return normalizedActions.Any(action => action switch
                {
                    "VIEW" => ceiling.Any(permission => permission.CanView),
                    "ADD" => ceiling.Any(permission => permission.CanAdd),
                    "EDIT" => ceiling.Any(permission => permission.CanEdit),
                    "DELETE" => ceiling.Any(permission => permission.CanDelete),
                    _ => false
                });
            }

            var staffId = await CurrentStaffIdAsync();
            if (!staffId.HasValue) return false;

            var effectiveKeys = (await _rbac.GetEffectivePermissionsAsync(staffId.Value))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var menuId in accessMenuIds)
            {
                if (normalizedActions.Contains("VIEW", StringComparer.OrdinalIgnoreCase) &&
                    effectiveKeys.Contains($"MENU_{menuId}")) return true;
                if (normalizedActions.Any(action => effectiveKeys.Contains($"MENU_{menuId}_{action}"))) return true;
            }

            return false;
        }

        [HttpGet("delegable-menus")]
        public async Task<IActionResult> GetDelegableMenus()
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            if (IsSuperAdminUser)
            {
                var allMenus = await _db.Menus
                    .AsNoTracking()
                    .Where(menu => menu.IsActive)
                    .OrderBy(menu => menu.SortOrder)
                    .ThenBy(menu => menu.Title)
                    .Select(menu => new
                    {
                        menu.Id,
                        menu.Title,
                        menu.Icon,
                        menu.Route,
                        menu.ParentId,
                        menu.SortOrder,
                        CanView = true,
                        CanAdd = true,
                        CanEdit = true,
                        CanDelete = true
                    })
                    .ToListAsync();

                return Ok(allMenus);
            }

            var identityUserId = CurrentUserId;
            if (string.IsNullOrWhiteSpace(identityUserId))
                return Unauthorized();

            var tenantId = await _db.Users
                .AsNoTracking()
                .OfType<ApplicationUser>()
                .Where(user => user.Id == identityUserId)
                .Select(user => user.TenantId)
                .FirstOrDefaultAsync();

            if (!tenantId.HasValue)
                return Forbid();

            var menus = await (
                from grant in _db.TenantMenuPermissions.AsNoTracking()
                join menu in _db.Menus.AsNoTracking() on grant.MenuId equals menu.Id
                where grant.TenantId == tenantId.Value && grant.IsAllow && menu.IsActive
                orderby menu.SortOrder, menu.Title
                select new
                {
                    menu.Id,
                    menu.Title,
                    menu.Icon,
                    menu.Route,
                    menu.ParentId,
                    menu.SortOrder,
                    grant.CanView,
                    grant.CanAdd,
                    grant.CanEdit,
                    grant.CanDelete
                })
                .ToListAsync();

            return Ok(menus);
        }

        [HttpGet("staff-catalog")]
        public async Task<IActionResult> GetStaffCatalog()
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            if (IsSuperAdminUser)
                return BadRequest(new { message = "Super administrators delegate tenant access through tenant administrators." });

            var identityUserId = CurrentUserId;
            if (string.IsNullOrWhiteSpace(identityUserId))
                return Unauthorized();

            var tenantId = await _db.Users
                .AsNoTracking()
                .OfType<ApplicationUser>()
                .Where(user => user.Id == identityUserId)
                .Select(user => user.TenantId)
                .FirstOrDefaultAsync();

            if (!tenantId.HasValue)
                return Forbid();

            var staff = await _db.StaffVacancies
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(row =>
                    row.TenantId == tenantId.Value &&
                    row.PersonId.HasValue &&
                    row.Person != null &&
                    row.Person.TenantId == tenantId.Value &&
                    row.Person.IsActive &&
                    row.Vacancy != null &&
                    row.Vacancy.TenantId == tenantId.Value)
                .Select(row => new
                {
                    row.StaffId,
                    row.PersonId,
                    FullName = row.Person!.FullName,
                    Email = row.Person.Contacts.Where(c => c.ContactType == "Email" && c.ContactValue.Trim() != "").OrderByDescending(c => c.IsPrimary).ThenBy(c => c.Id).Select(c => c.ContactValue).FirstOrDefault(),
                    Phone = row.Person.Contacts.Where(c => c.ContactType == "Phone" && c.ContactValue.Trim() != "").OrderByDescending(c => c.IsPrimary).ThenBy(c => c.Id).Select(c => c.ContactValue).FirstOrDefault(),
                    PhotoUrl = row.Person.ProfilePhotoUrl,
                    row.LoginId,
                    row.VacancyId,
                    VacancyCode = row.Vacancy != null ? row.Vacancy.VacancyCode : null,
                    JobTitleId = row.Vacancy != null ? row.Vacancy.JobTitleId : null,
                    JobTitle = row.Vacancy != null ? row.Vacancy.JobTitle : null,
                    Department = row.Vacancy != null ? row.Vacancy.Department : null,
                    OrganizationId = row.Vacancy != null ? (int?)row.Vacancy.OrganizationId : null
                })
                .OrderBy(row => row.FullName)
                .ToListAsync();

            var jobTitleIds = staff
                .Where(row => row.JobTitleId.HasValue)
                .Select(row => row.JobTitleId!.Value)
                .Distinct()
                .ToArray();
            var jobTitleMap = await _db.Designations
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(title => title.TenantId == tenantId.Value && jobTitleIds.Contains(title.Id))
                .ToDictionaryAsync(title => title.Id, title => title.Name);

            var organizationNodes = await _db.OrganizationTree
                .AsNoTracking()
                .Select(node => new { node.Id, node.ParentId, node.Name, node.Label })
                .ToListAsync();
            var organizationMap = organizationNodes.ToDictionary(node => node.Id);

            string? FindOrganizationName(int? startId, params string[] labels)
            {
                if (!startId.HasValue) return null;
                var acceptedLabels = labels.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var currentId = startId;
                var guard = 0;
                while (currentId.HasValue && organizationMap.TryGetValue(currentId.Value, out var node) && guard++ < 100)
                {
                    if (acceptedLabels.Contains(node.Label)) return node.Name;
                    currentId = node.ParentId;
                }
                return null;
            }

            return Ok(staff.Select(row => new
            {
                staffId = row.StaffId,
                personId = row.PersonId,
                fullName = row.FullName,
                email = row.Email ?? string.Empty,
                phone = row.Phone ?? string.Empty,
                photoUrl = row.PhotoUrl,
                isActive = true,
                loginId = row.LoginId,
                vacancyId = row.VacancyId,
                vacancyCode = row.VacancyCode ?? string.Empty,
                jobTitle = row.JobTitleId.HasValue && jobTitleMap.TryGetValue(row.JobTitleId.Value, out var normalizedTitle)
                    ? normalizedTitle
                    : row.JobTitle ?? string.Empty,
                department = row.Department ?? FindOrganizationName(row.OrganizationId, "Department"),
                branchName = FindOrganizationName(row.OrganizationId, "Branch", "Office"),
                companyName = FindOrganizationName(row.OrganizationId, "Company"),
                countryName = FindOrganizationName(row.OrganizationId, "Country"),
                groupName = FindOrganizationName(row.OrganizationId, "Group"),
                joiningDate = (DateTime?)null
            }));
        }

        [HttpGet("users")]
        public async Task<IActionResult> GetAllUsers()
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            var identityUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var appUser = await _db.Users
                .AsNoTracking()
                .OfType<ApplicationUser>()
                .FirstOrDefaultAsync(u => u.Id == identityUserId);

            if (appUser?.IsSuperAdmin == true)
            {
                var tenantAdmins = await _db.Users
                    .AsNoTracking()
                    .OfType<ApplicationUser>()
                    .Where(u => u.IsTenantAdmin)
                    .OrderBy(u => u.UserName)
                    .Select(u => new
                    {
                        identityUserId = u.Id,
                        userName       = u.UserName,
                        email          = u.Email,
                        tenantId       = u.TenantId,
                        isTenantAdmin  = u.IsTenantAdmin,
                        isSuperAdmin   = u.IsSuperAdmin,
                        isHired        = false,
                        staffId        = (Guid?)null,
                        fullName       = u.UserName,
                        loginId        = u.UserName
                    })
                    .ToListAsync();

                return Ok(tenantAdmins);
            }

            var persons = await _db.Persons
                .AsNoTracking()
                .Include(p => p.Staff).ThenInclude(s => s!.Vacancy)
                .OrderBy(p => p.FullName)
                .Select(p => new
                {
                    personId       = p.PersonId,
                    identityUserId = p.IdentityUserId,
                    fullName       = p.FullName,
                    email          = p.Contacts.Where(c => c.ContactType == "Email" && c.ContactValue.Trim() != "").OrderByDescending(c => c.IsPrimary).ThenBy(c => c.Id).Select(c => c.ContactValue).FirstOrDefault(),
                    photoUrl       = p.ProfilePhotoUrl,
                    isHired        = p.Staff != null,
                    staffId        = p.Staff != null ? p.Staff.StaffId : (Guid?)null,
                    loginId        = p.Staff != null ? p.Staff.LoginId : null,
                    jobTitle       = p.Staff != null && p.Staff.Vacancy != null ? p.Staff.Vacancy.JobTitle : null
                })
                .ToListAsync();

            return Ok(persons);
        }

        [HttpGet("staff-access-overview")]
        public async Task<IActionResult> GetStaffAccessOverview()
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            if (IsSuperAdminUser)
            {
                var tenantAdmins = await _db.Users
                    .AsNoTracking()
                    .OfType<ApplicationUser>()
                    .Where(user => user.IsTenantAdmin && user.TenantId.HasValue)
                    .Select(user => new { user.Id, TenantId = user.TenantId!.Value })
                    .ToListAsync();

                var tenantIds = tenantAdmins.Select(user => user.TenantId).Distinct().ToArray();
                var tenantGrants = await _db.TenantMenuPermissions
                    .AsNoTracking()
                    .Where(permission => tenantIds.Contains(permission.TenantId) && permission.IsAllow)
                    .Select(permission => new
                    {
                        permission.TenantId,
                        permission.MenuId,
                        permission.CanView,
                        permission.CanAdd,
                        permission.CanEdit,
                        permission.CanDelete
                    })
                    .ToListAsync();

                var grantsByTenant = tenantGrants.ToLookup(permission => permission.TenantId);
                var result = tenantAdmins.Select(user =>
                {
                    var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var grant in grantsByTenant[user.TenantId])
                    {
                        keys.Add($"MENU_{grant.MenuId}");
                        if (grant.CanView) keys.Add($"MENU_{grant.MenuId}_VIEW");
                        if (grant.CanAdd) keys.Add($"MENU_{grant.MenuId}_ADD");
                        if (grant.CanEdit) keys.Add($"MENU_{grant.MenuId}_EDIT");
                        if (grant.CanDelete) keys.Add($"MENU_{grant.MenuId}_DELETE");
                    }

                    return new { staffId = user.Id, allowedFeatureKeys = keys.OrderBy(key => key).ToArray() };
                });

                return Ok(result);
            }

            var overview = await _rbac.GetStaffAccessOverviewAsync();
            return Ok(overview.Select(item => new { staffId = item.Key, allowedFeatureKeys = item.Value }));
        }

        [HttpGet("staff/{staffId:guid}/permissions-summary")]
        public async Task<IActionResult> GetPermissionsSummary(Guid staffId)
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();
            if (!(await AuthorizedTenantForStaffAsync(new[] { staffId })).HasValue)
                return Forbid();

            var effectiveKeys = (await _rbac.GetEffectivePermissionsAsync(staffId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var allFeatures = await _db.Features.AsNoTracking()
                .OrderBy(f => f.Module).ThenBy(f => f.FeatureKey)
                .ToListAsync();

            var menuGrants = await _db.StaffMenuAccesses
                .AsNoTracking()
                .Include(ma => ma.AccessFeatures)
                .Include(ma => ma.Menu)
                .Where(ma => ma.StaffId == staffId)
                .ToListAsync();

            var allowSet = new HashSet<int>();
            var denySet  = new HashSet<int>();

            foreach (var grant in menuGrants.Where(g => g.IsAllow))
            {
                if (!grant.AccessFeatures.Any())
                {
                    var menuFeature = allFeatures.FirstOrDefault(f =>
                        string.Equals(f.FeatureKey, $"MENU_{grant.MenuId}", StringComparison.OrdinalIgnoreCase));
                    if (menuFeature != null) allowSet.Add(menuFeature.PermissionId);
                }
                else
                {
                    foreach (var af in grant.AccessFeatures)
                    {
                        if (af.IsAllow) allowSet.Add(af.PermissionId);
                        else            denySet.Add(af.PermissionId);
                    }
                }
            }

            var result = allFeatures.Select(f =>
            {
                string status = denySet.Contains(f.PermissionId) ? "DENY"
                              : allowSet.Contains(f.PermissionId) ? "ALLOW"
                              : "INHERIT";
                return new
                {
                    featureKey  = f.FeatureKey,
                    featureName = f.FeatureName,
                    module      = f.Module,
                    status = effectiveKeys.Contains(f.FeatureKey) ? "ALLOW" : "INHERIT",
                    hasOverride = effectiveKeys.Contains(f.FeatureKey)
                };
            });

            return Ok(new { staffId, permissions = result });
        }

        [HttpPost("staff/{staffId:guid}/bulk-overrides")]
        public async Task<IActionResult> BulkSetOverrides(
            Guid staffId,
            [FromBody] Dictionary<string, string> overrides)
        {
            if (!await HasAccessControlPermissionAsync("EDIT"))
                return Forbid();

            if (overrides == null || overrides.Count == 0)
                return BadRequest(new { message = "No overrides provided." });
            var targetTenantId = await AuthorizedTenantForStaffAsync(new[] { staffId });
            if (!targetTenantId.HasValue)
                return Forbid();

            var (saved, skipped, message) = await _rbac.BulkApplyOverridesAsync(
                staffId, overrides, CurrentUserId);

            if (message == "Staff not found.")
                return NotFound(new { message });

            await NotifyAccessChangedAsync(staffId, targetTenantId.Value);

            return Ok(new { message, saved, skipped });
        }

        [HttpPost("staff/bulk-overrides")]
        public async Task<IActionResult> BulkSetOverridesForStaff([FromBody] MultiStaffOverridesDto request)
        {
            if (!await HasAccessControlPermissionAsync("EDIT"))
                return Forbid();

            if (request.StaffIds == null || request.StaffIds.Count == 0)
                return BadRequest(new { message = "Select at least one staff member." });
            if (request.Overrides == null || request.Overrides.Count == 0)
                return BadRequest(new { message = "No overrides provided." });
            var targetTenantId = await AuthorizedTenantForStaffAsync(request.StaffIds);
            if (!targetTenantId.HasValue)
                return Forbid();
            var result = await _rbac.BulkApplyOverridesToStaffAsync(request.StaffIds, request.Overrides, CurrentUserId);
            if (result.UsersUpdated == 0) return BadRequest(new { message = result.Message });
            await Task.WhenAll(request.StaffIds.Where(id => id != Guid.Empty).Distinct()
                .Select(staffId => NotifyAccessChangedAsync(staffId, targetTenantId.Value)));

            // Return the authoritative committed permission keys with the save response.
            // This prevents a browser-cached GET /overrides response from reporting a
            // false verification failure immediately after a successful transaction.
            var savedStaffIds = request.StaffIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            var savedGrants = await _db.StaffMenuAccesses.AsNoTracking()
                .Include(grant => grant.AccessFeatures).ThenInclude(access => access.Feature)
                .Where(grant => savedStaffIds.Contains(grant.StaffId) && grant.IsAllow)
                .ToListAsync();
            var persistedPermissionKeysByStaff = savedStaffIds.ToDictionary(
                staffId => staffId.ToString(),
                staffId => savedGrants.Where(grant => grant.StaffId == staffId)
                    .SelectMany(grant => new[] { $"MENU_{grant.MenuId}" }
                        .Concat(grant.AccessFeatures
                            .Where(access => access.IsAllow && access.Feature != null)
                            .Select(access => access.Feature!.FeatureKey)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(key => key)
                    .ToArray());

            return Ok(new
            {
                message = result.Message,
                usersUpdated = result.UsersUpdated,
                saved = result.Saved,
                skipped = result.Skipped,
                persistedPermissionKeysByStaff
            });
        }

        /// <summary>
        /// Additive grant for many users — keeps each user's other menus (Admin Access Grant mode).
        /// </summary>
        [HttpPost("staff/bulk-grants")]
        public async Task<IActionResult> BulkGrantForStaff([FromBody] MultiStaffGrantsDto request)
        {
            if (!await HasAccessControlPermissionAsync("EDIT"))
                return Forbid();

            if (request.StaffIds == null || request.StaffIds.Count == 0)
                return BadRequest(new { message = "Select at least one staff member." });
            if (request.FeatureKeys == null || request.FeatureKeys.Count == 0)
                return BadRequest(new { message = "Select at least one menu to grant." });

            try
            {
                var tenantId = await AuthorizedTenantForStaffAsync(request.StaffIds);
                if (!tenantId.HasValue) return Forbid();
                var (usersUpdated, grantsAdded) = await _rbac.BulkGrantToStaffAsync(
                    request.StaffIds, request.FeatureKeys, CurrentUserId, tenantId.Value);
                await Task.WhenAll(request.StaffIds.Where(id => id != Guid.Empty).Distinct()
                    .Select(staffId => NotifyAccessChangedAsync(staffId, tenantId.Value)));
                return Ok(new
                {
                    message = $"Granted access for {usersUpdated} user(s).",
                    usersUpdated,
                    grantsAdded
                });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        /// <summary>
        /// Soft-revoke selected menus for many users — keeps each user's other menus.
        /// </summary>
        [HttpPost("staff/bulk-revoke-menus")]
        public async Task<IActionResult> BulkRevokeMenusForStaff([FromBody] MultiStaffRevokeMenusDto request)
        {
            if (!await HasAccessControlPermissionAsync("EDIT") && !await HasAccessControlPermissionAsync("DELETE"))
                return Forbid();

            if (request.StaffIds == null || request.StaffIds.Count == 0)
                return BadRequest(new { message = "Select at least one staff member." });
            if (request.MenuIds == null || request.MenuIds.Count == 0)
                return BadRequest(new { message = "Select at least one menu to revoke." });

            try
            {
                var tenantId = await AuthorizedTenantForStaffAsync(request.StaffIds);
                if (!tenantId.HasValue)
                    return Forbid();

                var usersUpdated = await _rbac.BulkRemoveStaffMenusAsync(
                    request.StaffIds, request.MenuIds, tenantId.Value);
                await Task.WhenAll(request.StaffIds.Where(id => id != Guid.Empty).Distinct()
                    .Select(staffId => NotifyAccessChangedAsync(staffId, tenantId.Value)));
                return Ok(new
                {
                    message = $"Revoked selected menus for {usersUpdated} user(s).",
                    usersUpdated
                });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        [HttpPost("staff/{staffId:guid}/clear-overrides")]
        public async Task<IActionResult> ClearStaffOverrides(Guid staffId)
        {
            if (!await HasAccessControlPermissionAsync("DELETE"))
                return Forbid();

            if (!await _db.StaffVacancies.AsNoTracking().AnyAsync(s => s.StaffId == staffId))
                return NotFound(new { message = "Staff not found." });
            var targetTenantId = await AuthorizedTenantForStaffAsync(new[] { staffId });
            if (!targetTenantId.HasValue)
                return Forbid();

            var cleared = await _rbac.ClearStaffOverridesAsync(staffId);
            await NotifyAccessChangedAsync(staffId, targetTenantId.Value);
            return Ok(new { message = $"Cleared {cleared} override(s).", cleared });
        }

        [HttpGet("staff/{staffId:guid}/has-access/{*featureKey}")]
        public async Task<IActionResult> HasAccess(Guid staffId, string featureKey)
        {
            var key = ResolveFeatureKey(featureKey) ?? featureKey;
            return Ok(new
            {
                staffId,
                featureKey = key,
                hasAccess = await _rbac.HasAccessAsync(staffId, key)
            });
        }

        [HttpGet("staff/{staffId:guid}/effective-permissions")]
        public async Task<IActionResult> GetEffectivePermissions(Guid staffId)
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();
            if (!(await AuthorizedTenantForStaffAsync(new[] { staffId })).HasValue)
                return Forbid();

            var centrallyResolvedKeys = (await _rbac.GetEffectivePermissionsAsync(staffId))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var centrallyResolvedSet = centrallyResolvedKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var menuGrants = await _db.StaffMenuAccesses
                .AsNoTracking()
                .Include(ma => ma.AccessFeatures)
                .ThenInclude(af => af.Feature)
                .Where(ma => ma.StaffId == staffId && ma.IsAllow)
                .ToListAsync();

            var allowedPermIds = new HashSet<int>();
            var grantedMenuIds = menuGrants.Select(ma => ma.MenuId).ToHashSet();
            var grantedMenuFeatureKeys = grantedMenuIds.Select(menuId => $"MENU_{menuId}").ToArray();
            var menuFeatureIds = await _db.Features.AsNoTracking()
                .Where(feature => grantedMenuFeatureKeys.Contains(feature.FeatureKey))
                .Select(feature => new { feature.FeatureKey, feature.PermissionId })
                .ToListAsync();

            foreach (var grant in menuGrants)
            {
                if (!grant.AccessFeatures.Any())
                {
                    var feature = menuFeatureIds.FirstOrDefault(item =>
                        string.Equals(item.FeatureKey, $"MENU_{grant.MenuId}", StringComparison.OrdinalIgnoreCase));
                    if (feature != null) allowedPermIds.Add(feature.PermissionId);
                }
                else
                {
                    foreach (var af in grant.AccessFeatures.Where(af => af.IsAllow))
                        allowedPermIds.Add(af.PermissionId);
                }
            }
            var allowedFeatureKeys = allowedPermIds.Count == 0
                ? new List<string>()
                : await _db.Features.AsNoTracking()
                    .Where(f => allowedPermIds.Contains(f.PermissionId))
                    .Select(f => f.FeatureKey)
                    .ToListAsync();
            allowedFeatureKeys = centrallyResolvedKeys;

            var allFeatures = await _db.Features.AsNoTracking()
                .OrderBy(f => f.Module).ThenBy(f => f.FeatureKey)
                .ToListAsync();

            var denySet = menuGrants
                .SelectMany(ma => ma.AccessFeatures)
                .Where(af => !af.IsAllow)
                .Select(af => af.PermissionId)
                .ToHashSet();

            var detailed = allFeatures.Select(f =>
            {
                bool hasAccess = centrallyResolvedSet.Contains(f.FeatureKey);
                string source  = denySet.Contains(f.PermissionId)    ? "MenuFeatureDeny"
                               : (hasAccess && menuGrants.Count > 0) ? "MenuGrant"
                               : hasAccess                            ? "RoleDefault"
                               :                                        "Denied";
                return new
                {
                    featureKey  = f.FeatureKey,
                    featureName = f.FeatureName,
                    module      = f.Module,
                    hasAccess,
                    source
                };
            }).ToList();

            return Ok(new
            {
                staffId,
                allowedFeatureKeys,
                detailed,
                totalAllowed = allowedFeatureKeys.Count,
                totalDenied  = denySet.Count,
                hasAnyGrant  = menuGrants.Count > 0
            });
        }

        [HttpGet("matrix/{deptId:int}")]
        public async Task<IActionResult> GetMatrix(int deptId)
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            return Ok(await _rbac.GetDepartmentMatrixAsync(deptId));
        }

        [HttpGet("roles/{jobTitle}/permissions")]
        public async Task<IActionResult> GetRolePermissions(
            string jobTitle, [FromQuery] int? deptId)
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            return Ok(await _rbac.GetRolePermissionsAsync(jobTitle, deptId));
        }

        [HttpPut("roles/{jobTitle}/permissions")]
        public async Task<IActionResult> SetRolePermissions(
            string jobTitle,
            [FromQuery] int? deptId,
            [FromBody] Dictionary<string, bool> permissions)
        {
            if (!await HasAccessControlPermissionAsync("EDIT"))
                return Forbid();

            if (permissions == null || !permissions.Any())
                return BadRequest(new { message = "No permissions provided." });

            var featuresExist = await _db.Features.AnyAsync();
            if (!featuresExist)
                return BadRequest(new
                {
                    message = "Features table is empty. Seed features first via POST /api/rbac/seed-features.",
                    hint    = "RolePermissions.FeatureKey has a FK to Features table — the key must exist there first."
                });

            var (count, invalidKeys) = await _rbac.SetRolePermissionsAsync(
                jobTitle, deptId, permissions, CurrentUserId);

            if (count == 0 && invalidKeys.Any())
                return BadRequest(new
                {
                    message     = "No permissions saved. All provided FeatureKeys are invalid.",
                    invalidKeys,
                    hint        = "Use GET /api/access/features to see valid feature keys."
                });

            return Ok(new
            {
                message     = $"{count} role permissions saved for '{jobTitle}'.",
                jobTitle,
                deptId,
                saved       = count,
                invalidKeys = invalidKeys.Any() ? invalidKeys : null
            });
        }

        [HttpGet("staff/{staffId:guid}/overrides")]
        public async Task<IActionResult> GetOverrides(Guid staffId)
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();
            if (!(await AuthorizedTenantForStaffAsync(new[] { staffId })).HasValue)
                return Forbid();

            var grants = await _db.StaffMenuAccesses
                .AsNoTracking()
                .Include(ma => ma.Menu)
                .Include(ma => ma.AccessFeatures).ThenInclude(af => af.Feature)
                .Where(ma => ma.StaffId == staffId)
                .Select(ma => new
                {
                    menuId      = ma.MenuId,
                    menuTitle   = ma.Menu != null ? ma.Menu.Title : $"Menu {ma.MenuId}",
                    isAllow     = ma.IsAllow,
                    grantedDate = ma.GrantedDate,
                    features    = ma.AccessFeatures.Select(af => new
                    {
                        permissionId = af.PermissionId,
                        featureKey   = af.Feature != null ? af.Feature.FeatureKey : string.Empty,
                        featureName  = af.Feature != null ? af.Feature.FeatureName : string.Empty,
                        module       = af.Feature != null ? af.Feature.Module : string.Empty,
                        isAllow      = af.IsAllow
                    }).ToList()
                })
                .ToListAsync();

            return Ok(grants);
        }

        [HttpGet("sidebar")]
        public async Task<IActionResult> GetFilteredSidebar()
        {
            var identityUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(identityUserId))
                return Unauthorized(new { message = "Not authenticated." });

            if (IsSuperAdminUser)
            {
                var allMenus = await _rbac.GetFilteredSidebarAsync(Guid.Empty);
                return Ok(allMenus);
            }

            if (IsTenantAdminUser || User.IsInRole("Admin"))
            {
                var tenantId = await CurrentTenantIdAsync();
                if (!tenantId.HasValue) return Ok(new List<object>());
                return Ok(await _rbac.GetTenantSidebarAsync(tenantId.Value));
            }

            var person = await _db.Persons
                .AsNoTracking()
                .Include(p => p.Staff)
                .FirstOrDefaultAsync(p => p.IdentityUserId == identityUserId);

            if (person == null)
                return Ok(new List<object>());

            if (await _personAccess.HasPersonGrantsAsync(person.PersonId))
                return Ok(await _personAccess.GetGrantedSidebarAsync(person.PersonId));

            if (person.Staff == null)
                return Ok(new List<object>());

            var sidebar = await _rbac.GetFilteredSidebarAsync(person.Staff.StaffId);
            return Ok(sidebar);
        }

        [HttpPut("staff/{staffId:guid}/overrides/{*featureKey}")]
        [HttpPut("staff/{staffId:guid}/overrides")]
        public async Task<IActionResult> SetOverride(
            Guid staffId,
            string? featureKey,
            [FromQuery] string? key,
            [FromBody] SetOverrideDto dto)
        {
            if (!await HasAccessControlPermissionAsync("EDIT"))
                return Forbid();

            var resolvedKey = ResolveFeatureKey(featureKey ?? key);
            if (string.IsNullOrWhiteSpace(resolvedKey))
                return BadRequest(new { message = "featureKey is required in route or query string." });

            if (!Enum.TryParse<PermissionStatus>(dto.Status, true, out var status))
                return BadRequest(new { message = $"Invalid status '{dto.Status}'. Use ALLOW, DENY, or INHERIT." });

            var (ok, msg) = await _rbac.SetUserOverrideAsync(
                staffId, resolvedKey, status, CurrentUserId, dto.Reason);

            if (!ok) return msg.Contains("not found")
                ? NotFound(new { message = msg })
                : BadRequest(new { message = msg });

            return Ok(new { message = msg, staffId, featureKey = resolvedKey, status = status.ToString() });
        }

        [HttpDelete("staff/{staffId:guid}/overrides/{*featureKey}")]
        [HttpDelete("staff/{staffId:guid}/overrides")]
        public async Task<IActionResult> RemoveOverride(
            Guid staffId,
            string? featureKey,
            [FromQuery] string? key)
        {
            if (!await HasAccessControlPermissionAsync("DELETE"))
                return Forbid();

            var resolvedKey = ResolveFeatureKey(featureKey ?? key);
            if (string.IsNullOrWhiteSpace(resolvedKey))
                return BadRequest(new { message = "featureKey is required in route or query string." });

            var (ok, msg) = await _rbac.RemoveUserOverrideAsync(staffId, resolvedKey);
            return ok
                ? Ok(new { message = msg, staffId, featureKey = resolvedKey })
                : NotFound(new { message = msg });
        }

        private static string? ResolveFeatureKey(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return Uri.UnescapeDataString(raw.Trim()).Trim('/');
        }

        [HttpGet("menu-permissions")]
        public async Task<IActionResult> GetMenuPermissionTree()
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            return Ok(await _rbac.GetMenuPermissionTreeAsync());
        }

        [HttpPost("staff/{staffId:guid}/grant-menu/{menuId:int}")]
        public async Task<IActionResult> GrantMenuAccess(
            Guid staffId, int menuId, [FromBody] GrantMenuAccessDto? dto)
        {
            if (!await HasAccessControlPermissionAsync("ADD"))
                return Forbid();

            var personId = await _db.StaffVacancies.AsNoTracking()
                .Where(s => s.StaffId == staffId)
                .Select(s => s.PersonId)
                .FirstOrDefaultAsync();

            if (!personId.HasValue)
                return BadRequest(new { message = "Staff is not linked to a person record." });

            var (ok, msg, menuIds, keys) = await _personAccess.GrantMenuAsync(
                personId.Value, menuId, CurrentUserId, dto?.Reason);

            return ok
                ? Ok(new { message = msg, grantedMenuIds = menuIds, grantedFeatureKeys = keys, menuId, staffId, personId })
                : BadRequest(new { message = msg });
        }

        [HttpPost("persons/{personId:guid}/grant-menu/{menuId:int}")]
        public async Task<IActionResult> GrantMenuToPerson(
            Guid personId, int menuId, [FromBody] GrantMenuAccessDto? dto)
        {
            if (!await HasAccessControlPermissionAsync("ADD"))
                return Forbid();

            var (ok, msg, menuIds, keys) = await _personAccess.GrantMenuAsync(
                personId, menuId, CurrentUserId, dto?.Reason);

            return ok
                ? Ok(new { message = msg, grantedMenuIds = menuIds, grantedFeatureKeys = keys, personId, menuId })
                : BadRequest(new { message = msg });
        }

        [HttpGet("persons/{personId:guid}/access")]
        public async Task<IActionResult> GetPersonAccess(Guid personId)
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            return Ok(await _personAccess.GetPersonAccessSummaryAsync(personId));
        }

        [HttpPost("staff/{staffId:guid}/revoke-menu/{menuId:int}")]
        public async Task<IActionResult> RevokeMenuAccess(Guid staffId, int menuId)
        {
            if (!await HasAccessControlPermissionAsync("DELETE"))
                return Forbid();

            var personId = await _db.StaffVacancies.AsNoTracking()
                .Where(s => s.StaffId == staffId)
                .Select(s => s.PersonId)
                .FirstOrDefaultAsync();

            if (!personId.HasValue)
                return BadRequest(new { message = "Staff is not linked to a person record." });

            var (ok, msg) = await _personAccess.RevokeMenuAsync(personId.Value, menuId);
            return ok
                ? Ok(new { message = msg, menuId, staffId, personId })
                : BadRequest(new { message = msg });
        }

        [HttpPost("persons/{personId:guid}/revoke-menu/{menuId:int}")]
        public async Task<IActionResult> RevokeMenuFromPerson(Guid personId, int menuId)
        {
            if (!await HasAccessControlPermissionAsync("DELETE"))
                return Forbid();

            var (ok, msg) = await _personAccess.RevokeMenuAsync(personId, menuId);
            return ok ? Ok(new { message = msg, personId, menuId }) : BadRequest(new { message = msg });
        }

        [HttpGet("menus/{menuId:int}/feature-keys")]
        public async Task<IActionResult> GetMenuFeatureKeys(int menuId)
        {
            if (!await HasAccessControlPermissionAsync("VIEW"))
                return Forbid();

            return Ok(new { menuId, featureKeys = await _rbac.GetMenuFeatureKeysAsync(menuId) });
        }

        [HttpPost("seed-features")]
        [Authorize(Roles = "SuperAdmin,Admin")]
        public async Task<IActionResult> SeedFeatures()
        {
            var (menuAdded, menuSkipped) = await _rbac.SeedMenuFeaturesAsync();

            var staticFeatures = new List<Feature>
            {
                // Organization
                new() { FeatureKey = "DEPT_VIEW",             FeatureName = "View Department",          Module = "Organization" },
                new() { FeatureKey = "DEPT_VIEW_ALL",         FeatureName = "View All Departments",     Module = "Organization" },
                new() { FeatureKey = "DEPT_CREATE",           FeatureName = "Create Department",        Module = "Organization" },
                new() { FeatureKey = "DEPT_EDIT",             FeatureName = "Edit Department",          Module = "Organization" },
                new() { FeatureKey = "DEPT_DELETE",           FeatureName = "Delete Department",        Module = "Organization" },
                // Vacancy
                new() { FeatureKey = "VACANCY_VIEW",          FeatureName = "View Vacancies",           Module = "Vacancy" },
                new() { FeatureKey = "VACANCY_CREATE",        FeatureName = "Create Vacancy",           Module = "Vacancy" },
                new() { FeatureKey = "VACANCY_EDIT",          FeatureName = "Edit Vacancy",             Module = "Vacancy" },
                new() { FeatureKey = "VACANCY_DELETE",        FeatureName = "Delete Vacancy",           Module = "Vacancy" },
                new() { FeatureKey = "VACANCY_ASSIGN",        FeatureName = "Assign Staff to Vacancy",  Module = "Vacancy" },
                // Employee
                new() { FeatureKey = "EMPLOYEE_VIEW",         FeatureName = "View Employees",           Module = "Employee" },
                new() { FeatureKey = "EMPLOYEE_VIEW_ALL",     FeatureName = "View All Employees",       Module = "Employee" },
                new() { FeatureKey = "EMPLOYEE_EDIT",         FeatureName = "Edit Employee",            Module = "Employee" },
                new() { FeatureKey = "EMPLOYEE_DELETE",       FeatureName = "Delete Employee",          Module = "Employee" },
                new() { FeatureKey = "EMPLOYEE_TRANSFER",     FeatureName = "Transfer Employee",        Module = "Employee" },
                // Person
                new() { FeatureKey = "PERSON_VIEW",           FeatureName = "View Persons",             Module = "Person" },
                new() { FeatureKey = "PERSON_VIEW_ALL",       FeatureName = "View All Persons",         Module = "Person" },
                new() { FeatureKey = "PERSON_REGISTER",       FeatureName = "Register Person",          Module = "Person" },
                new() { FeatureKey = "PERSON_EDIT",           FeatureName = "Edit Person",              Module = "Person" },
                new() { FeatureKey = "PERSON_DELETE",         FeatureName = "Delete Person",            Module = "Person" },
                new() { FeatureKey = "PERSON_RESET_PASSWORD", FeatureName = "Reset Person Password",   Module = "Person" },
                // Access Groups
                new() { FeatureKey = "ACCESS_GROUP_VIEW",     FeatureName = "View Access Groups",       Module = "Access" },
                new() { FeatureKey = "ACCESS_GROUP_CREATE",   FeatureName = "Create Access Group",      Module = "Access" },
                new() { FeatureKey = "ACCESS_GROUP_EDIT",     FeatureName = "Edit Access Group",        Module = "Access" },
                new() { FeatureKey = "ACCESS_GROUP_DELETE",   FeatureName = "Delete Access Group",      Module = "Access" },
                new() { FeatureKey = "ACCESS_GROUP_ASSIGN",   FeatureName = "Assign Group to Staff",    Module = "Access" },
                // Location
                new() { FeatureKey = "LOCATION_VIEW",         FeatureName = "View Locations",           Module = "Location" },
                new() { FeatureKey = "LOCATION_MANAGE",       FeatureName = "Manage Locations",         Module = "Location" },
            };

            var existingKeys = await _db.Features.Select(f => f.FeatureKey).ToHashSetAsync();
            var staticToAdd  = staticFeatures.Where(f => !existingKeys.Contains(f.FeatureKey)).ToList();

            if (staticToAdd.Any())
            {
                _db.Features.AddRange(staticToAdd);
                await _db.SaveChangesAsync();
            }

            var linkCount = await LinkMenusToFeaturesAsync();

            return Ok(new
            {
                message      = "Seed complete.",
                menuFeatures = new { added = menuAdded, skipped = menuSkipped },
                staticFeatures = new { added = staticToAdd.Count, skipped = existingKeys.Count },
                menuPermissionsLinked = linkCount,
                totalFeatures  = existingKeys.Count + menuAdded + staticToAdd.Count,
                nextStep       = linkCount > 0 
                    ? "Menus are now linked to features. Grant access via: PUT /api/rbac/staff/{staffId}/overrides/{featureKey}" 
                    : "Use POST /api/rbac/link-menus-to-features to establish menu-feature relationships."
            });
        }

        [HttpPost("link-menus-to-features")]
        [Authorize(Roles = "SuperAdmin,Admin")]
        public async Task<IActionResult> LinkMenusToFeatures()
        {
            var count = await LinkMenusToFeaturesAsync();
            return Ok(new
            {
                message = $"Linked {count} menus to their features in MenuPermissions table.",
                count,
                nextStep = count > 0 
                    ? "Users will now see menus they have permission for." 
                    : "All menus are already linked. If users still don't see menus, check UserPermissionOverrides table."
            });
        }
        private async Task<int> LinkMenusToFeaturesAsync()
        {
            // Get all active menus
            var activeMenus = await _db.Menus
                .Where(m => m.IsActive)
                .Select(m => m.Id)
                .ToListAsync();

            // Get Features table lookup: MENU_id → PermissionId
            var menuFeatures = await _db.Features
                .Where(f => f.FeatureKey.StartsWith("MENU_") && !f.FeatureKey.Contains("_VIEW") 
                         && !f.FeatureKey.Contains("_ADD") && !f.FeatureKey.Contains("_EDIT") 
                         && !f.FeatureKey.Contains("_DELETE"))
                .ToDictionaryAsync(f => f.FeatureKey, f => f.PermissionId);

            // Get existing MenuPermissions to avoid duplicates
            var existingLinks = await _db.MenuPermissions
                .Select(mp => new { mp.MenuId, mp.PermissionId })
                .ToHashSetAsync();

            var added = 0;
            foreach (var menuId in activeMenus)
            {
                var featureKey = $"MENU_{menuId}";
                if (menuFeatures.TryGetValue(featureKey, out int permissionId))
                {
                    // Check if link already exists
                    if (!existingLinks.Contains(new { MenuId = menuId, PermissionId = permissionId }))
                    {
                        _db.MenuPermissions.Add(new MenuPermission
                        {
                            MenuId = menuId,
                            PermissionId = permissionId
                        });
                        added++;
                    }
                }
            }

            if (added > 0)
            {
                await _db.SaveChangesAsync();
            }

            return added;
        }
    }

    public class SetOverrideDto
    {
        public string  Status { get; set; } = "INHERIT";
        public string? Reason { get; set; }
    }

    public sealed class MultiStaffOverridesDto
    {
        public List<Guid> StaffIds { get; set; } = new();
        public Dictionary<string, string> Overrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class MultiStaffGrantsDto
    {
        public List<Guid> StaffIds { get; set; } = new();
        public List<string> FeatureKeys { get; set; } = new();
    }

    public sealed class MultiStaffRevokeMenusDto
    {
        public List<Guid> StaffIds { get; set; } = new();
        public List<int> MenuIds { get; set; } = new();
    }
}

