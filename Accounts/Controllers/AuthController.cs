using Accounts.Data;
using Accounts.Configuration;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Accounts.Services.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Microsoft.Extensions.Options;

namespace Accounts.Controllers
{
    [ApiController]
    [Route("api/auth")]
    [Produces("application/json")]
    public class AuthController : ControllerBase
    {
        private readonly IAuthService           _service;
        private readonly IUserSessionService    _session;
        private readonly RbacService            _rbac;
        private readonly IPersonAccessService   _personAccess;
        private readonly ApplicationDbContext   _db;
        private readonly JwtOptions             _jwt;
        private readonly IWebHostEnvironment    _environment;

        public AuthController(
            IAuthService service,
            IUserSessionService session,
            RbacService rbac,
            IPersonAccessService personAccess,
            ApplicationDbContext db,
            IOptions<JwtOptions> jwt,
            IWebHostEnvironment environment)
        {
            _service       = service;
            _session       = session;
            _rbac          = rbac;
            _personAccess  = personAccess;
            _db            = db;
            _jwt           = jwt.Value;
            _environment   = environment;
        }

        [HttpPost("register")]
        [Authorize(Roles = "SuperAdmin,Admin")]
        public async Task<IActionResult> Register([FromBody] RegisterDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var (success, message, response) = await _service.RegisterAsync(dto);
            if (!success)
            {
                response.Message = message;
                return message.Contains("already") ? Conflict(response) : BadRequest(response);
            }
            return Ok(response);
        }

        [HttpPost("login")]
        [AllowAnonymous]
        public async Task<IActionResult> Login([FromBody] LoginDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var (success, statusCode, response) = await _service.LoginAsync(dto);
            if (!success)
                return StatusCode(statusCode, response);

            WriteRefreshCookie(response);
            return Ok(response);
        }

        [HttpPost("refresh")]
        [AllowAnonymous]
        public async Task<IActionResult> Refresh()
        {
            // A custom header forces an untrusted cross-site caller through a
            // CORS preflight, preventing blind refresh requests with cookies.
            if (!IsWebClient())
                return BadRequest(new { success = false, message = "Invalid refresh request." });

            var cookieName = RefreshCookieName();
            if (!Request.Cookies.TryGetValue(cookieName, out var refreshToken) ||
                string.IsNullOrWhiteSpace(refreshToken))
                return Unauthorized(new { success = false, message = "Refresh session is missing." });

            var (success, statusCode, response) = await _service.RefreshAsync(refreshToken);
            if (!success)
            {
                DeleteRefreshCookie();
                return StatusCode(statusCode, response);
            }

            WriteRefreshCookie(response);
            return Ok(response);
        }

        [HttpPost("logout")]
        [Authorize]
        public async Task<IActionResult> Logout()
        {
            Request.Cookies.TryGetValue(RefreshCookieName(), out var refreshToken);
            await _service.LogoutAsync(refreshToken);
            DeleteRefreshCookie();
            return Ok(new { success = true, message = "Logged out successfully." });
        }

        [HttpPost("tab-handoff")]
        [Authorize]
        public IActionResult CreateTabHandoff([FromServices] TabHandoffService handoff, [FromBody] TabHandoffRequestDto dto)
        {
            if (!IsWebClient())
                return BadRequest(new { success = false, message = "Invalid tab sign-in request." });

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId))
                return Unauthorized(new { success = false, message = "Not authenticated." });

            if (!ModelState.IsValid || !Guid.TryParse(dto.SessionId, out _))
                return BadRequest(new { success = false, message = "A destination tab session is required." });

            if (!handoff.TryCreate(userId, dto.SessionId, dto.Proof, out var code))
            {
                return StatusCode(429, new
                {
                    success = false,
                    message = "Too many tab sign-in requests. Wait a moment and try again."
                });
            }

            return Ok(new { success = true, code, expiresInSeconds = TabHandoffService.LifetimeSeconds });
        }

        [HttpPost("tab-redeem")]
        [AllowAnonymous]
        public async Task<IActionResult> RedeemTab([FromBody] TabRedeemDto dto)
        {
            if (!IsWebClient())
                return BadRequest(new { success = false, message = "Invalid tab sign-in request." });

            // Refuse the legacy shared cookie name. A redeem without a new
            // session id would overwrite another tab's refresh cookie.
            var sessionId = Request.Headers["X-LTMS-Session"].ToString();
            if (!Guid.TryParse(sessionId, out _))
                return BadRequest(new { success = false, message = "A new tab session is required." });

            if (!ModelState.IsValid || string.IsNullOrWhiteSpace(dto.Code) || string.IsNullOrWhiteSpace(dto.Proof))
                return BadRequest(new { success = false, message = "A tab sign-in code is required." });

            var (success, statusCode, response) = await _service.RedeemTabAsync(dto.Code, sessionId, dto.Proof);
            if (!success)
                return StatusCode(statusCode, response);

            WriteRefreshCookie(response);
            return Ok(response);
        }

        private bool IsWebClient() =>
            string.Equals(Request.Headers["X-LTMS-Client"], "web", StringComparison.Ordinal);

        private void WriteRefreshCookie(AuthResponseDto response)
        {
            if (string.IsNullOrWhiteSpace(response.RefreshToken) ||
                !response.RefreshTokenExpiresUtc.HasValue)
                return;

            Response.Cookies.Append(
                RefreshCookieName(),
                response.RefreshToken,
                RefreshCookieOptions(response.RefreshTokenExpiresUtc.Value));
        }

        private void DeleteRefreshCookie() =>
            Response.Cookies.Delete(RefreshCookieName(), RefreshCookieOptions(DateTime.UtcNow.AddDays(-1)));

        private string RefreshCookieName()
        {
            // One cookie jar is shared by every tab. The session header selects
            // exactly one cookie name. It is not an authentication secret, and a
            // missing header must not fall back to some other tab's cookie.
            return RefreshCookieNames.ForSession(
                Request.Headers["X-LTMS-Session"].ToString(),
                _jwt.RefreshCookieName);
        }

        private CookieOptions RefreshCookieOptions(DateTime expiresUtc) => new()
        {
            HttpOnly = true,
            Secure = !_environment.IsDevelopment(),
            SameSite = _environment.IsDevelopment() ? SameSiteMode.Lax : SameSiteMode.None,
            Path = "/api/auth",
            Expires = new DateTimeOffset(DateTime.SpecifyKind(expiresUtc, DateTimeKind.Utc)),
            IsEssential = true
        };

        [HttpPost("login-sessions/close-current")]
        [Authorize]
        public async Task<IActionResult> CloseCurrentLoginSession(CancellationToken ct)
        {
            var identityUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(identityUserId))
                return Unauthorized(new { success = false, message = "Not authenticated." });

            if (User.IsInRole("SuperAdmin") ||
                User.IsInRole("TenantAdmin") ||
                User.HasClaim(ITenantService.ClaimIsSuperAdmin, "true") ||
                User.HasClaim(ITenantService.ClaimIsTenantAdmin, "true"))
                return Ok(new { success = true, skipped = true });

            var user = await _db.Users.AsNoTracking().SingleOrDefaultAsync(item => item.Id == identityUserId, CancellationToken.None);
            if (user?.IsSuperAdmin == true || user?.IsTenantAdmin == true)
                return Ok(new { success = true, skipped = true });

            await ApplicationLoginSessionSchema.EnsureCreatedAsync(_db, CancellationToken.None);

            var session = await _db.ApplicationLoginSessions
                .IgnoreQueryFilters()
                .Where(item => item.IdentityUserId == identityUserId && item.LogoutUtc == null)
                .OrderByDescending(item => item.LoginUtc)
                .FirstOrDefaultAsync(CancellationToken.None);

            if (session != null)
            {
                var utcNow = BusinessClock.UtcNow();
                session.LogoutUtc = utcNow;
                session.WorkingMinutes = Math.Max(0, (int)Math.Floor((utcNow - session.LoginUtc).TotalMinutes));
                session.ModifiedDate = utcNow;
                await _db.SaveChangesAsync(CancellationToken.None);
            }

            return Ok(new { success = true });
        }

        [HttpPost("login-sessions/ensure-current")]
        [Authorize]
        public async Task<IActionResult> EnsureCurrentLoginSession(CancellationToken ct)
        {
            var identityUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(identityUserId))
                return Unauthorized(new { success = false, message = "Not authenticated." });

            if (User.IsInRole("SuperAdmin") ||
                User.IsInRole("TenantAdmin") ||
                User.HasClaim(ITenantService.ClaimIsSuperAdmin, "true") ||
                User.HasClaim(ITenantService.ClaimIsTenantAdmin, "true"))
                return Ok(new { success = true, skipped = true });

            await ApplicationLoginSessionSchema.EnsureCreatedAsync(_db, CancellationToken.None);

            var user = await _db.Users.AsNoTracking().SingleOrDefaultAsync(item => item.Id == identityUserId, CancellationToken.None);
            if (user?.IsSuperAdmin == true || user?.IsTenantAdmin == true)
                return Ok(new { success = true, skipped = true });

            var hasOpen = await _db.ApplicationLoginSessions
                .IgnoreQueryFilters()
                .AnyAsync(item => item.IdentityUserId == identityUserId && item.LogoutUtc == null, CancellationToken.None);
            if (hasOpen) return Ok(new { success = true });

            if (user?.TenantId == null) return Ok(new { success = true });

            var staffInfo = await _db.Persons.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(person => person.IdentityUserId == identityUserId && person.TenantId == user.TenantId.Value)
                .Select(person => new
                {
                    person.PersonId,
                    person.TimeZoneId,
                    StaffId = person.Staff != null ? (Guid?)person.Staff.StaffId : null
                })
                .FirstOrDefaultAsync(CancellationToken.None);

            var utcNow = BusinessClock.UtcNow();
            var userAgent = Request.Headers.UserAgent.ToString();
            if (userAgent.Length > 300) userAgent = userAgent[..300];

            _db.ApplicationLoginSessions.Add(new ApplicationLoginSession
            {
                TenantId = user.TenantId.Value,
                StaffId = staffInfo?.StaffId,
                PersonId = staffInfo?.PersonId,
                IdentityUserId = identityUserId,
                SessionDate = BusinessClock.Today(staffInfo?.TimeZoneId),
                LoginUtc = utcNow,
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                UserAgent = userAgent,
                Source = "Software",
                CreatedDate = utcNow,
            });

            await _db.SaveChangesAsync(CancellationToken.None);
            return Ok(new { success = true });
        }

        [HttpGet("session")]
        [Authorize]
        public async Task<IActionResult> GetSession(
            [FromQuery] bool includeNavigation = true,
            CancellationToken ct = default)
        {
            var identityUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(identityUserId))
                return Unauthorized(new { success = false, message = "Not authenticated." });

            try
            {
                var isFullAccess = TenantPermissionService.IsSuperAdmin(User);
                var session = await _session.GetSessionAsync(
                    identityUserId,
                    isFullAccess,
                    false,
                    includeNavigation,
                    ct);
                return Ok(new { success = true, data = session });
            }
            catch (OperationCanceledException) when (
                ct.IsCancellationRequested ||
                HttpContext.RequestAborted.IsCancellationRequested)
            {
                return StatusCode(499);
            }
        }

        [HttpPost("assign-role")]
        [Authorize(Roles = "SuperAdmin")]
        public async Task<IActionResult> AssignRole([FromBody] AssignRoleDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var (success, message, response) = await _service.AssignRoleAsync(dto);
            if (!success)
            {
                response.Message = message;
                return message.Contains("not found") ? NotFound(response) : BadRequest(response);
            }
            return Ok(response);
        }

        [HttpGet("users")]
        [Authorize(Roles = "SuperAdmin,Admin")]
        public async Task<IActionResult> GetUsers() =>
            Ok(await _service.GetUsersAsync());

        [HttpGet("my-menus")]
        [Authorize]
        public async Task<IActionResult> GetMyMenus(
            [FromQuery] bool refresh = false,
            CancellationToken ct = default)
        {
            var identityUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(identityUserId))
                return Unauthorized(new { status = false, message = "Invalid token" });

            try
            {
            bool isFullAccess = TenantPermissionService.IsSuperAdmin(User);
            _ = int.TryParse(User.FindFirstValue(ITenantService.ClaimTenantId), out var claimedTenantId);
            var appUser = new
            {
                IsSuperAdmin = User.IsInRole("SuperAdmin") ||
                    string.Equals(User.FindFirstValue(ITenantService.ClaimIsSuperAdmin), "true", StringComparison.OrdinalIgnoreCase),
                IsTenantAdmin = string.Equals(
                    User.FindFirstValue(ITenantService.ClaimIsTenantAdmin),
                    "true",
                    StringComparison.OrdinalIgnoreCase),
                TenantId = claimedTenantId > 0 ? (int?)claimedTenantId : null
            };

            if (appUser?.IsSuperAdmin == true)
            {
                var allMenus = await _db.Menus.AsNoTracking()
                    .Where(m => m.IsActive)
                    .OrderBy(m => m.SortOrder)
                    .ToListAsync(ct);

                var allLookup = allMenus.ToLookup(m => m.ParentId);
                var saMenus   = BuildFullTreeStatic(null, allLookup);

                var allFeatureKeys = await _db.Features.AsNoTracking()
                    .Select(f => f.FeatureKey).ToListAsync(ct);

                return Ok(new
                {
                    status        = true,
                    isFullAccess  = true,
                    isSuperAdmin  = true,
                    isTenantAdmin = false,
                    tenantId      = (int?)null,
                    staffId       = (Guid?)null,
                    menus         = saMenus,
                    permissions   = allFeatureKeys,
                    permissionDetails = new List<object>()
                });
            }

            if (isFullAccess)
            {
                var allSidebar  = await _rbac.GetFilteredSidebarAsync(Guid.Empty);
                var allFeatures = await _db.Features.AsNoTracking()
                    .OrderBy(f => f.Module).ThenBy(f => f.FeatureKey)
                    .Select(f => new { f.PermissionId, f.FeatureKey, f.FeatureName, f.Module })
                    .ToListAsync(ct);

                return Ok(new
                {
                    status        = true,
                    isFullAccess  = true,
                    isSuperAdmin  = false,
                    isTenantAdmin = appUser?.IsTenantAdmin ?? false,
                    tenantId      = appUser?.TenantId,
                    staffId       = (Guid?)null,
                    menus         = allSidebar,
                    permissions   = allFeatures.Select(f => f.FeatureKey).ToList(),
                    permissionDetails = allFeatures
                });
            }

            if (appUser?.IsTenantAdmin == true && appUser.TenantId.HasValue)
            {
                var taPersonId = (Guid?)null;
                var taStaffId = (Guid?)null;
                var taPerson = await _db.Persons.AsNoTracking()
                    .Where(p => p.IdentityUserId == identityUserId)
                    .Select(p => new
                    {
                        p.PersonId,
                        StaffId = p.Staff != null ? (Guid?)p.Staff.StaffId : null
                    })
                    .FirstOrDefaultAsync(ct);
                if (taPerson != null)
                {
                    taPersonId = taPerson.PersonId;
                    taStaffId = taPerson.StaffId;
                }

                var tenantGrants = await _db.TenantMenuPermissions
                    .AsNoTracking()
                    .Where(tmp => tmp.TenantId == appUser.TenantId.Value && tmp.IsAllow)
                    .Select(tmp => new
                    {
                        tmp.MenuId,
                        tmp.CanView,
                        tmp.CanAdd,
                        tmp.CanEdit,
                        tmp.CanDelete
                    })
                    .ToListAsync(ct);
                var tenantGrantedMenuIds = tenantGrants
                    .Where(grant => grant.CanView)
                    .Select(grant => grant.MenuId)
                    .ToHashSet();

                var allMenus = await _db.Menus.AsNoTracking()
                    .Where(m => m.IsActive)
                    .OrderBy(m => m.SortOrder)
                    .ToListAsync(ct);

                var byId       = allMenus.ToDictionary(m => m.Id);
                var visibleIds = new HashSet<int>(tenantGrantedMenuIds);
                // Bubble up ancestors so tree structure is preserved
                foreach (var menuId in visibleIds.ToList())
                {
                    var current = byId.GetValueOrDefault(menuId);
                    while (current?.ParentId != null && byId.TryGetValue(current.ParentId.Value, out var parent))
                    {
                        visibleIds.Add(parent.Id);
                        current = parent;
                    }
                }

                var filteredLookup = allMenus
                    .Where(m => visibleIds.Contains(m.Id))
                    .ToLookup(m => m.ParentId);

                var tenantSidebar = BuildFullTreeStatic(null, filteredLookup);

                var autoKeys = new HashSet<string>();
                foreach (var grant in tenantGrants)
                {
                    if (grant.CanView)
                    {
                        autoKeys.Add($"MENU_{grant.MenuId}");
                        autoKeys.Add($"MENU_{grant.MenuId}_VIEW");
                    }
                    if (grant.CanAdd) autoKeys.Add($"MENU_{grant.MenuId}_ADD");
                    if (grant.CanEdit) autoKeys.Add($"MENU_{grant.MenuId}_EDIT");
                    if (grant.CanDelete) autoKeys.Add($"MENU_{grant.MenuId}_DELETE");
                }
                var allGrantedKeys = autoKeys.ToList();

                return Ok(new
                {
                    status        = true,
                    isFullAccess  = false,
                    isSuperAdmin  = false,
                    isTenantAdmin = true,
                    tenantId      = appUser.TenantId,
                    personId      = taPersonId,
                    staffId       = taStaffId,
                    menus         = tenantSidebar,
                    permissions   = allGrantedKeys,
                    permissionDetails = new List<object>(),
                    accessSource  = "TenantMenuPermissions"
                });
            }

            var person = await _db.Persons
                .AsNoTracking()
                .Include(p => p.Staff)
                .FirstOrDefaultAsync(p => p.IdentityUserId == identityUserId, ct);

            if (person == null)
                return Ok(new
                {
                    status        = true,
                    isFullAccess  = false,
                    isSuperAdmin  = false,
                    isTenantAdmin = appUser?.IsTenantAdmin ?? false,
                    tenantId      = appUser?.TenantId,
                    staffId       = (Guid?)null,
                    menus         = new List<object>(),
                    permissions   = new List<string>(),
                    permissionDetails = new List<object>()
                });

            if (await _personAccess.HasPersonGrantsAsync(person.PersonId, ct))
            {
                var sidebar = await _personAccess.GetGrantedSidebarAsync(person.PersonId, ct);
                var keys    = await _personAccess.GetGrantedFeatureKeysAsync(person.PersonId, ct);
                var allowedIds = await _personAccess.GetGrantedPermissionIdsAsync(person.PersonId, ct);
                var allowedFeatures = await _db.Features.AsNoTracking()
                    .Where(f => allowedIds.Contains(f.PermissionId))
                    .OrderBy(f => f.Module).ThenBy(f => f.FeatureKey)
                    .Select(f => new { f.PermissionId, f.FeatureKey, f.FeatureName, f.Module })
                    .ToListAsync(ct);

                return Ok(new
                {
                    status        = true,
                    isFullAccess  = false,
                    isSuperAdmin  = false,
                    isTenantAdmin = appUser?.IsTenantAdmin ?? false,
                    tenantId      = appUser?.TenantId,
                    personId      = person.PersonId,
                    staffId       = person.Staff?.StaffId,
                    menus         = sidebar,
                    permissions   = keys,
                    permissionDetails = allowedFeatures,
                    accessSource  = "PersonMenus"
                });
            }

            if (person.Staff == null)
                return Ok(new
                {
                    status        = true,
                    isFullAccess  = false,
                    isSuperAdmin  = false,
                    isTenantAdmin = appUser?.IsTenantAdmin ?? false,
                    tenantId      = appUser?.TenantId,
                    personId      = person.PersonId,
                    staffId       = (Guid?)null,
                    menus         = new List<object>(),
                    permissions   = new List<string>(),
                    message       = "No access granted yet. Ask admin to assign menu permissions.",
                    permissionDetails = new List<object>()
                });

            var staffId = person.Staff.StaffId;

            if (refresh)
                _rbac.InvalidateStaff(staffId);

            var legacySidebar = await _rbac.GetFilteredSidebarAsync(staffId);
            var legacyPermissions = (await _rbac.GetEffectivePermissionsAsync(staffId)).ToList();

            return Ok(new
            {
                status        = true,
                isFullAccess  = false,
                isSuperAdmin  = false,
                isTenantAdmin = appUser?.IsTenantAdmin ?? false,
                tenantId      = appUser?.TenantId,
                personId      = person.PersonId,
                staffId,
                menus         = legacySidebar,
                permissions   = legacyPermissions,
                permissionDetails = new List<object>(),
                accessSource  = "StaffRbac"
            });
            }
            catch (OperationCanceledException) when (
                ct.IsCancellationRequested ||
                HttpContext.RequestAborted.IsCancellationRequested)
            {
                // Page navigation, refresh, and browser disconnects normally
                // abort this bootstrap request. Keep the database query
                // cancellable, but do not surface that expected abort as an
                // unhandled controller exception in development/debugging.
                return StatusCode(499);
            }
        }

        private static List<object> BuildFilteredMenuTree(
            int? parentId,
            ILookup<int?, Accounts.Models.Menu> lookup,
            HashSet<int> allowedIds)
        {
            var result = new List<object>();
            foreach (var menu in lookup[parentId])
            {
                var requiredIds = menu.MenuPermissions.Select(mp => mp.PermissionId).ToList();
                bool canSee = !requiredIds.Any() || requiredIds.Any(id => allowedIds.Contains(id));
                if (!canSee) continue;
                var children = BuildFilteredMenuTree(menu.Id, lookup, allowedIds);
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

        private async Task EnsureStaffChatMenuGrantAsync(Person person, CancellationToken cancellationToken)
        {
            if (!person.IsActive || person.Staff == null) return;

            var chatMenu = await _db.Menus.AsNoTracking()
                .Where(menu => menu.IsActive && menu.Route == "/chat")
                .Select(menu => new { menu.Id, menu.ParentId })
                .SingleOrDefaultAsync(cancellationToken);
            if (chatMenu == null) return;

            var tenantAllowsChat = await _db.TenantMenuPermissions.AsNoTracking()
                .AnyAsync(grant =>
                    grant.TenantId == person.TenantId &&
                    grant.MenuId == chatMenu.Id &&
                    grant.IsAllow &&
                    grant.CanView, cancellationToken);
            if (!tenantAllowsChat) return;

            var menuIds = chatMenu.ParentId.HasValue
                ? new[] { chatMenu.ParentId.Value, chatMenu.Id }
                : new[] { chatMenu.Id };
            var permissionIds = await _db.MenuPermissions.AsNoTracking()
                .Where(mapping => menuIds.Contains(mapping.MenuId))
                .Select(mapping => mapping.PermissionId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var usesDirectPersonAccess = await _db.Set<PersonMenu>().AsNoTracking()
                .AnyAsync(grant => grant.PersonId == person.PersonId, cancellationToken);

            if (usesDirectPersonAccess)
            {
                var existingMenus = await _db.Set<PersonMenu>()
                    .Where(grant => grant.PersonId == person.PersonId && menuIds.Contains(grant.MenuId))
                    .Select(grant => grant.MenuId)
                    .ToListAsync(cancellationToken);
                _db.Set<PersonMenu>().AddRange(menuIds
                    .Except(existingMenus)
                    .Select(menuId => new PersonMenu
                    {
                        PersonId = person.PersonId,
                        MenuId = menuId,
                        GrantedBy = "SYSTEM_CHAT",
                    }));

                var existingFeatures = await _db.Set<PersonFeature>()
                    .Where(grant =>
                        grant.PersonId == person.PersonId &&
                        permissionIds.Contains(grant.PermissionId))
                    .Select(grant => grant.PermissionId)
                    .ToListAsync(cancellationToken);
                _db.Set<PersonFeature>().AddRange(permissionIds
                    .Except(existingFeatures)
                    .Select(permissionId => new PersonFeature
                    {
                        PersonId = person.PersonId,
                        PermissionId = permissionId,
                        GrantedBy = "SYSTEM_CHAT",
                    }));
            }
            else
            {
                var existingAccess = await _db.StaffMenuAccesses
                    .Where(access => access.StaffId == person.Staff.StaffId && menuIds.Contains(access.MenuId))
                    .ToListAsync(cancellationToken);
                foreach (var access in existingAccess) access.IsAllow = true;
                foreach (var menuId in menuIds.Except(existingAccess.Select(access => access.MenuId)))
                    _db.StaffMenuAccesses.Add(new StaffMenuAccess
                    {
                        StaffId = person.Staff.StaffId,
                        MenuId = menuId,
                        IsAllow = true,
                        GrantedBy = "SYSTEM_CHAT",
                    });
                await _db.SaveChangesAsync(cancellationToken);

                var accessRows = await _db.StaffMenuAccesses
                    .Where(access => access.StaffId == person.Staff.StaffId && menuIds.Contains(access.MenuId))
                    .ToListAsync(cancellationToken);
                var permissionMenu = await _db.MenuPermissions.AsNoTracking()
                    .Where(mapping => menuIds.Contains(mapping.MenuId))
                    .Select(mapping => new { mapping.MenuId, mapping.PermissionId })
                    .ToListAsync(cancellationToken);
                var accessIds = accessRows.Select(access => access.Id).ToArray();
                var existingFeatures = await _db.AccessFeatures
                    .Where(feature => accessIds.Contains(feature.StaffMenuAccessId))
                    .Select(feature => new { feature.StaffMenuAccessId, feature.PermissionId })
                    .ToListAsync(cancellationToken);
                var existingPairs = existingFeatures
                    .Select(feature => (feature.StaffMenuAccessId, feature.PermissionId))
                    .ToHashSet();
                foreach (var access in accessRows)
                foreach (var permissionId in permissionMenu
                    .Where(mapping => mapping.MenuId == access.MenuId)
                    .Select(mapping => mapping.PermissionId))
                    if (!existingPairs.Contains((access.Id, permissionId)))
                        _db.AccessFeatures.Add(new AccessFeature
                        {
                            StaffMenuAccessId = access.Id,
                            PermissionId = permissionId,
                            IsAllow = true,
                        });
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        private static List<object> BuildFullTreeStatic(int? parentId, ILookup<int?, Accounts.Models.Menu> lookup)
        {
            return lookup[parentId].Select(menu => (object)new
            {
                id        = menu.Id,
                title     = menu.Title,
                icon      = menu.Icon,
                route     = menu.Route,
                sortOrder = menu.SortOrder,
                children  = BuildFullTreeStatic(menu.Id, lookup)
            }).ToList();
        }

        private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
        {
            if (string.IsNullOrWhiteSpace(timeZoneId)) return TimeZoneInfo.Local;
            try { return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
            catch { return TimeZoneInfo.Local; }
        }
    }
}
