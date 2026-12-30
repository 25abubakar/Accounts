using System.Diagnostics;
using Accounts.Data;
using Accounts.Diagnostics;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Accounts.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Accounts.Services.Services
{
    public class AuthService : IAuthService
    {
        private readonly UserManager<ApplicationUser>  _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly RoleManager<IdentityRole>      _roleManager;
        private readonly ApplicationDbContext           _db;
        private readonly IAccountScopeAccessService     _scopeAccess;
        private readonly IHttpContextAccessor           _httpContextAccessor;
        private readonly IJwtTokenService               _tokens;
        private readonly TabHandoffService              _tabHandoff;

        private static readonly string[] AllowedRoles =
            ["Manager", "Developer", "AssistantManager", "SuperAdmin", "Admin", "TenantAdmin"];

        public AuthService(
            UserManager<ApplicationUser>  userManager,
            SignInManager<ApplicationUser> signInManager,
            RoleManager<IdentityRole>      roleManager,
            ApplicationDbContext           db,
            IAccountScopeAccessService     scopeAccess,
            IHttpContextAccessor           httpContextAccessor,
            IJwtTokenService               tokens,
            TabHandoffService              tabHandoff)
        {
            _userManager   = userManager;
            _signInManager = signInManager;
            _roleManager   = roleManager;
            _db            = db;
            _scopeAccess   = scopeAccess;
            _httpContextAccessor = httpContextAccessor;
            _tokens = tokens;
            _tabHandoff = tabHandoff;
        }

        // ── Register ──────────────────────────────────────────────────────────

        public async Task<(bool Success, string Message, AuthResponseDto Response)> RegisterAsync(RegisterDto dto)
        {
            if (!AllowedRoles.Contains(dto.Role))
                return (false, $"Invalid role. Allowed: {string.Join(", ", AllowedRoles)}",
                    new AuthResponseDto { Success = false });

            if (await _userManager.FindByEmailAsync(dto.Email) != null)
                return (false, "Email is already registered.",
                    new AuthResponseDto { Success = false });

            var user = new ApplicationUser
            {
                UserName       = dto.Email,
                Email          = dto.Email,
                EmailConfirmed = true,
                IsSuperAdmin   = dto.Role == "SuperAdmin"
            };

            var result = await _userManager.CreateAsync(user, dto.Password);
            if (!result.Succeeded)
                return (false, string.Join("; ", result.Errors.Select(e => e.Description)),
                    new AuthResponseDto { Success = false });

            if (!await _roleManager.RoleExistsAsync(dto.Role))
                await _roleManager.CreateAsync(new IdentityRole(dto.Role));

            await _userManager.AddToRoleAsync(user, dto.Role);

            // Stamp tenant claims as persistent user claims so they survive re-login
            await StampTenantClaimsAsync(user);

            var roles = await _userManager.GetRolesAsync(user);

            return (true, "User registered successfully.", new AuthResponseDto
            {
                Success  = true,
                Message  = "User registered successfully.",
                Username = user.UserName,
                Email    = user.Email,
                Roles    = roles
            });
        }

        // ── Login — accepts Username (LT10001) OR Email ───────────────────────

        public async Task<(bool Success, int StatusCode, AuthResponseDto Response)> LoginAsync(LoginDto dto)
        {
            // Step 1: Resolve the ApplicationUser by username or email
            ApplicationUser? user = null;
            var loginName = dto.Username.Trim();

            user = await _userManager.FindByNameAsync(loginName);

            if (user == null && loginName.Contains('@'))
            {
                var normalizedEmail = loginName.ToLowerInvariant();
                var emailMatches = await _db.Users.AsNoTracking()
                    .Where(u => u.Email != null && u.Email.ToLower() == normalizedEmail)
                    .Select(u => u.Id)
                    .Take(2)
                    .ToListAsync();

                if (emailMatches.Count > 1)
                {
                    return (false, 409, new AuthResponseDto
                    {
                        Success = false,
                        Message = "Multiple accounts share this email. Please sign in with your Login ID instead."
                    });
                }

                if (emailMatches.Count == 1)
                    user = await _userManager.FindByIdAsync(emailMatches[0]);
            }

            // Legacy/imported staff registers already contain Person + StaffVacancy
            // rows and their preserved IdentityUserId, but older imports did not create
            // the matching AspNetUsers row. Provision that missing Identity account only
            // when the employee supplies the documented default credential LoginId@.
            // This keeps imported IDs intact and avoids creating accounts from random
            // failed login attempts.
            if (user == null)
                user = await TryProvisionImportedStaffAsync(loginName, dto.Password);

            if (user == null)
            {
                RequestTrace.Confirm(_httpContextAccessor.HttpContext, FailureClassifier.Authentication);
                return (false, 401, new AuthResponseDto
                {
                    Success = false,
                    Message = "Invalid username or password."
                });
            }

            // Step 2: Ensure tenant claims are up-to-date before signing in

            // Step 3: Sign in — cookie will carry the claims stamped above
            await EnsureAdministrativeAccountIsNotAttendanceLockedAsync(user);

            var passwordWatch = Stopwatch.StartNew();
            var result = await _signInManager.CheckPasswordSignInAsync(
                user, dto.Password, lockoutOnFailure: true);
            passwordWatch.Stop();
            RequestTrace.AddStage(_httpContextAccessor.HttpContext, "password", passwordWatch.ElapsedMilliseconds);

            if (result.Succeeded)
            {
                var scopeWatch = Stopwatch.StartNew();
                var access = await _scopeAccess.ValidateAsync(user.Id);
                scopeWatch.Stop();
                RequestTrace.AddStage(_httpContextAccessor.HttpContext, "scope", scopeWatch.ElapsedMilliseconds);
                if (!access.IsAllowed)
                {
                    RequestTrace.Confirm(_httpContextAccessor.HttpContext, FailureClassifier.Authentication);
                    return (false, 403, new AuthResponseDto
                    {
                        Success = false,
                        Message = access.Message
                    });
                }

                // Login must remain read-only after credential validation.
                // Rewriting AspNetUserClaims here caused concurrent sign-ins for
                // the same account to race on Identity's ConcurrencyStamp: one
                // login succeeded while the other returned HTTP 500. The Identity
                // cookie carries the current tenant and staff claims.
                var tokenWatch = Stopwatch.StartNew();
                await _signInManager.SignInAsync(user, isPersistent: false);
                WriteLoginSession(user);
                var tokenPair = await _tokens.IssueAsync(user, dto.RememberMe);
                tokenWatch.Stop();
                RequestTrace.AddStage(_httpContextAccessor.HttpContext, "token", tokenWatch.ElapsedMilliseconds);
                var sessionWatch = Stopwatch.StartNew();
                await OpenApplicationLoginSessionAsync(user);
                sessionWatch.Stop();
                RequestTrace.AddStage(_httpContextAccessor.HttpContext, "session", sessionWatch.ElapsedMilliseconds);
                var roles = await _userManager.GetRolesAsync(user);
                return (true, 200, new AuthResponseDto
                {
                    Success      = true,
                    Message      = "Login successful.",
                    Username     = user.UserName,
                    Email        = user.Email,
                    Roles        = roles,
                    TenantId     = user.TenantId,
                    IsSuperAdmin = user.IsSuperAdmin,
                    IsTenantAdmin = user.IsTenantAdmin,
                    AccessToken = tokenPair.AccessToken,
                    AccessTokenExpiresUtc = tokenPair.AccessTokenExpiresUtc,
                    RefreshToken = tokenPair.RefreshToken,
                    RefreshTokenExpiresUtc = tokenPair.RefreshTokenExpiresUtc
                });
            }

            RequestTrace.Confirm(_httpContextAccessor.HttpContext, FailureClassifier.Authentication);
            if (result.IsLockedOut)
                return (false, 423, new AuthResponseDto
                {
                    Success = false,
                    Message = "Account is locked out."
                });

            return (false, 401, new AuthResponseDto
            {
                Success = false,
                Message = "Invalid username or password."
            });
        }

        private async Task<ApplicationUser?> TryProvisionImportedStaffAsync(
            string loginId,
            string suppliedPassword)
        {
            if (string.IsNullOrWhiteSpace(loginId) ||
                !string.Equals(suppliedPassword, $"{loginId}@", StringComparison.Ordinal))
                return null;

            var normalizedLogin = loginId.ToUpperInvariant();
            var candidates = await (
                from person in _db.Persons.IgnoreQueryFilters().AsNoTracking()
                join staff in _db.StaffVacancies.IgnoreQueryFilters().AsNoTracking()
                    on person.PersonId equals staff.PersonId
                join tenant in _db.Tenants.IgnoreQueryFilters().AsNoTracking()
                    on person.TenantId equals tenant.Id
                where person.IsActive && tenant.IsActive && staff.LoginId != null &&
                      staff.LoginId.ToUpper() == normalizedLogin &&
                      staff.TenantId == person.TenantId
                select new
                {
                    person.IdentityUserId,
                    person.TenantId,
                    Email = person.PersonalEmail,
                    LoginId = staff.LoginId!
                })
                .Take(2)
                .ToListAsync();

            // Identity usernames are global. Never guess when imported data contains
            // duplicate login IDs across tenants.
            if (candidates.Count != 1) return null;
            var candidate = candidates[0];
            if (string.IsNullOrWhiteSpace(candidate.IdentityUserId)) return null;

            var existingById = await _userManager.FindByIdAsync(candidate.IdentityUserId);
            if (existingById != null)
                return string.Equals(existingById.UserName, candidate.LoginId, StringComparison.OrdinalIgnoreCase)
                    ? existingById
                    : null;

            // Recheck after the candidate query so concurrent first-login requests
            // converge on the same Identity row instead of creating two accounts.
            var existingByName = await _userManager.FindByNameAsync(candidate.LoginId);
            if (existingByName != null) return existingByName;

            var identityUser = new ApplicationUser
            {
                Id = candidate.IdentityUserId,
                UserName = candidate.LoginId,
                Email = string.IsNullOrWhiteSpace(candidate.Email) ? null : candidate.Email.Trim(),
                EmailConfirmed = !string.IsNullOrWhiteSpace(candidate.Email),
                TenantId = candidate.TenantId,
                IsSuperAdmin = false,
                IsTenantAdmin = false,
            };
            var create = await _userManager.CreateAsync(identityUser, $"{candidate.LoginId}@");
            if (!create.Succeeded)
            {
                // A simultaneous request may have won the unique username/id race.
                return await _userManager.FindByNameAsync(candidate.LoginId);
            }

            await StampTenantClaimsAsync(identityUser);
            _scopeAccess.InvalidateUser(identityUser.Id);
            return identityUser;
        }

        // ── Logout ────────────────────────────────────────────────────────────

        private async Task EnsureAdministrativeAccountIsNotAttendanceLockedAsync(ApplicationUser user)
        {
            if (!await IsAdministrativeIdentityAsync(user))
                return;

            if (!user.LockoutEnd.HasValue && user.AccessFailedCount == 0)
                return;

            // Do not use UserManager.UpdateAsync here. Two simultaneous admin
            // logins would both update the same ConcurrencyStamp and one would
            // fail. This narrow idempotent update is safe under concurrency.
            await _db.Users
                .Where(candidate => candidate.Id == user.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(candidate => candidate.LockoutEnd, (DateTimeOffset?)null)
                    .SetProperty(candidate => candidate.AccessFailedCount, 0));
            user.LockoutEnd = null;
            user.AccessFailedCount = 0;
        }

        private async Task<bool> IsAdministrativeIdentityAsync(ApplicationUser user)
        {
            if (user.IsSuperAdmin || user.IsTenantAdmin)
                return true;

            return await _userManager.IsInRoleAsync(user, "SuperAdmin") ||
                   await _userManager.IsInRoleAsync(user, "Admin") ||
                   await _userManager.IsInRoleAsync(user, "TenantAdmin");
        }

        public async Task<(bool Success, int StatusCode, AuthResponseDto Response)> RefreshAsync(
            string refreshToken)
        {
            var refreshWatch = Stopwatch.StartNew();
            var (user, tokenPair) = await _tokens.RefreshAsync(refreshToken);
            refreshWatch.Stop();
            RequestTrace.AddStage(_httpContextAccessor.HttpContext, "refresh", refreshWatch.ElapsedMilliseconds);
            if (user == null || tokenPair == null)
            {
                RequestTrace.Confirm(_httpContextAccessor.HttpContext, FailureClassifier.TokenRefresh);
                return (false, 401, new AuthResponseDto
                {
                    Success = false,
                    Message = "The refresh session is invalid or expired. Please sign in again."
                });
            }

            var accessWatch = Stopwatch.StartNew();
            var access = await _scopeAccess.ValidateAsync(user.Id);
            accessWatch.Stop();
            RequestTrace.AddStage(_httpContextAccessor.HttpContext, "scope", accessWatch.ElapsedMilliseconds);
            if (!access.IsAllowed)
            {
                RequestTrace.Confirm(_httpContextAccessor.HttpContext, FailureClassifier.Authentication);
                await _tokens.RevokeAsync(tokenPair.RefreshToken, "Account scope disabled");
                return (false, 403, new AuthResponseDto
                {
                    Success = false,
                    Message = access.Message
                });
            }

            var roles = await _userManager.GetRolesAsync(user);
            return (true, 200, new AuthResponseDto
            {
                Success = true,
                Message = "Token refreshed.",
                Username = user.UserName,
                Email = user.Email,
                Roles = roles,
                TenantId = user.TenantId,
                IsSuperAdmin = user.IsSuperAdmin,
                IsTenantAdmin = user.IsTenantAdmin,
                AccessToken = tokenPair.AccessToken,
                AccessTokenExpiresUtc = tokenPair.AccessTokenExpiresUtc,
                RefreshToken = tokenPair.RefreshToken,
                RefreshTokenExpiresUtc = tokenPair.RefreshTokenExpiresUtc
            });
        }

        public async Task<(bool Success, int StatusCode, AuthResponseDto Response)> RedeemTabAsync(string code, string sessionId, string proof)
        {
            if (!_tabHandoff.TryConsume(code, sessionId, proof, out var userId))
            {
                return (false, 401, new AuthResponseDto
                {
                    Success = false,
                    Message = "This tab sign-in expired. Open the menu again or sign in."
                });
            }

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
            {
                return (false, 401, new AuthResponseDto
                {
                    Success = false,
                    Message = "This tab sign-in expired. Open the menu again or sign in."
                });
            }

            if (user.LockoutEnd.HasValue && user.LockoutEnd.Value.UtcDateTime > DateTime.UtcNow)
            {
                return (false, 423, new AuthResponseDto
                {
                    Success = false,
                    Message = "Account is locked out."
                });
            }

            var access = await _scopeAccess.ValidateAsync(user.Id);
            if (!access.IsAllowed)
            {
                return (false, 403, new AuthResponseDto
                {
                    Success = false,
                    Message = access.Message
                });
            }

            // A new tab gets its own refresh token. Do not open another
            // attendance login row; the person is already signed in.
            var tokenPair = await _tokens.IssueAsync(user, rememberMe: true);
            var roles = await _userManager.GetRolesAsync(user);
            return (true, 200, new AuthResponseDto
            {
                Success = true,
                Message = "Tab signed in.",
                Username = user.UserName,
                Email = user.Email,
                Roles = roles,
                TenantId = user.TenantId,
                IsSuperAdmin = user.IsSuperAdmin,
                IsTenantAdmin = user.IsTenantAdmin,
                AccessToken = tokenPair.AccessToken,
                AccessTokenExpiresUtc = tokenPair.AccessTokenExpiresUtc,
                RefreshToken = tokenPair.RefreshToken,
                RefreshTokenExpiresUtc = tokenPair.RefreshTokenExpiresUtc
            });
        }

        public async Task LogoutAsync(string? refreshToken)
        {
            var logoutWatch = Stopwatch.StartNew();
            var identityUserId = _httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrWhiteSpace(identityUserId))
                await CloseApplicationLoginSessionAsync(identityUserId);

            if (!string.IsNullOrWhiteSpace(refreshToken))
                await _tokens.RevokeAsync(refreshToken, "User logout");

            await _signInManager.SignOutAsync();
            _httpContextAccessor.HttpContext?.Session.Clear();
            logoutWatch.Stop();
            RequestTrace.AddStage(_httpContextAccessor.HttpContext, "logout", logoutWatch.ElapsedMilliseconds);
        }

        // ── Assign Role ───────────────────────────────────────────────────────

        public async Task<(bool Success, string Message, AuthResponseDto Response)> AssignRoleAsync(AssignRoleDto dto)
        {
            if (!AllowedRoles.Contains(dto.Role))
                return (false, $"Invalid role. Allowed: {string.Join(", ", AllowedRoles)}",
                    new AuthResponseDto { Success = false });

            var user = await _userManager.FindByNameAsync(dto.Username)
                    ?? await _userManager.FindByEmailAsync(dto.Username);

            if (user == null)
                return (false, "User not found.", new AuthResponseDto { Success = false });

            if (!await _roleManager.RoleExistsAsync(dto.Role))
                await _roleManager.CreateAsync(new IdentityRole(dto.Role));

            var current = await _userManager.GetRolesAsync(user);
            await _userManager.RemoveFromRolesAsync(user, current);
            await _userManager.AddToRoleAsync(user, dto.Role);

            // Update IsSuperAdmin flag when role changes
            user.IsSuperAdmin = dto.Role == "SuperAdmin";
            await _userManager.UpdateAsync(user);
            await StampTenantClaimsAsync(user);

            var updated = await _userManager.GetRolesAsync(user);
            return (true, $"Role '{dto.Role}' assigned to {user.UserName}.", new AuthResponseDto
            {
                Success  = true,
                Message  = $"Role '{dto.Role}' assigned.",
                Username = user.UserName,
                Email    = user.Email,
                Roles    = updated
            });
        }

        // ── Get All Users ─────────────────────────────────────────────────────

        public async Task<IEnumerable<object>> GetUsersAsync()
        {
            var users = await _userManager.Users.AsNoTracking().ToListAsync();
            var roleRows = await (
                from userRole in _db.UserRoles
                join role in _db.Roles on userRole.RoleId equals role.Id
                select new { userRole.UserId, Role = role.Name! })
                .AsNoTracking()
                .ToListAsync();
            var rolesByUser = roleRows
                .GroupBy(x => x.UserId)
                .ToDictionary(g => g.Key, g => (IList<string>)g.Select(x => x.Role).ToList());

            return users.Select(u => (object)new
            {
                u.Id,
                u.UserName,
                u.Email,
                u.TenantId,
                u.IsSuperAdmin,
                u.IsTenantAdmin,
                Roles = rolesByUser.GetValueOrDefault(u.Id, Array.Empty<string>())
            });
        }

        // ── Private: stamp tenant claims as persistent user claims ────────────

        /// <summary>
        /// Writes tenant_id, is_super_admin, and is_tenant_admin as persistent
        /// user claims (stored in AspNetUserClaims) so they are automatically
        /// included in every cookie/session without a DB lookup on each request.
        ///
        /// Called on registration, login, and role assignment to keep claims
        /// in sync with the ApplicationUser flags.
        /// </summary>
        private async Task StampTenantClaimsAsync(ApplicationUser user)
        {
            // Remove stale tenant claims before re-stamping
            var existingClaims = await _userManager.GetClaimsAsync(user);
            var tenantClaimTypes = new[]
            {
                ITenantService.ClaimTenantId,
                ITenantService.ClaimIsSuperAdmin,
                ITenantService.ClaimIsTenantAdmin,
                AccountClaimTypes.StaffId
            };

            var stale = existingClaims
                .Where(c => tenantClaimTypes.Contains(c.Type))
                .ToList();

            if (stale.Any())
                await _userManager.RemoveClaimsAsync(user, stale);

            // Write fresh claims
            var fresh = new List<Claim>
            {
                new(ITenantService.ClaimIsSuperAdmin,  user.IsSuperAdmin.ToString().ToLower()),
                new(ITenantService.ClaimIsTenantAdmin, user.IsTenantAdmin.ToString().ToLower()),
            };

            if (user.TenantId.HasValue)
                fresh.Add(new Claim(ITenantService.ClaimTenantId, user.TenantId.Value.ToString()));

            var staffId = await _db.Persons.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(person => person.IdentityUserId == user.Id)
                .Select(person => person.Staff != null ? (Guid?)person.Staff.StaffId : null)
                .FirstOrDefaultAsync();
            if (staffId.HasValue)
                fresh.Add(new Claim(AccountClaimTypes.StaffId, staffId.Value.ToString()));

            await _userManager.AddClaimsAsync(user, fresh);
        }

        private void WriteLoginSession(ApplicationUser user)
        {
            var session = _httpContextAccessor.HttpContext?.Session;
            if (session == null) return;

            // Old LTAccount stores the signed-in organization on the server session.
            if (user.TenantId.HasValue)
                session.SetInt32("TenantId", user.TenantId.Value);
            else
                session.Remove("TenantId");
        }

        private async Task OpenApplicationLoginSessionAsync(ApplicationUser user)
        {
            if (!user.TenantId.HasValue || user.IsSuperAdmin || user.IsTenantAdmin)
                return;

            await ApplicationLoginSessionSchema.EnsureCreatedAsync(_db);

            var staffInfo = await _db.Persons.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(person => person.IdentityUserId == user.Id && person.TenantId == user.TenantId.Value)
                .Select(person => new
                {
                    person.PersonId,
                    person.TimeZoneId,
                    StaffId = person.Staff != null ? (Guid?)person.Staff.StaffId : null
                })
                .FirstOrDefaultAsync();

            var utcNow = BusinessClock.UtcNow();
            var context = _httpContextAccessor.HttpContext;
            var userAgent = context?.Request.Headers.UserAgent.ToString();
            if (userAgent?.Length > 300) userAgent = userAgent[..300];

            _db.ChangeTracker.Clear();

            _db.ApplicationLoginSessions.Add(new ApplicationLoginSession
            {
                TenantId = user.TenantId.Value,
                StaffId = staffInfo?.StaffId,
                PersonId = staffInfo?.PersonId,
                IdentityUserId = user.Id,
                SessionDate = BusinessClock.Today(staffInfo?.TimeZoneId),
                LoginUtc = utcNow,
                IpAddress = context?.Connection.RemoteIpAddress?.ToString(),
                UserAgent = userAgent,
                Source = "Software",
                CreatedDate = utcNow,
            });

            await _db.SaveChangesAsync();
        }

        private async Task CloseApplicationLoginSessionAsync(string identityUserId)
        {
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == identityUserId);
            if (user?.IsSuperAdmin == true || user?.IsTenantAdmin == true)
                return;

            await ApplicationLoginSessionSchema.EnsureCreatedAsync(_db);

            var session = await _db.ApplicationLoginSessions
                .IgnoreQueryFilters()
                .Where(item => item.IdentityUserId == identityUserId && item.LogoutUtc == null)
                .OrderByDescending(item => item.LoginUtc)
                .FirstOrDefaultAsync();

            if (session == null) return;

            var utcNow = BusinessClock.UtcNow();
            session.LogoutUtc = utcNow;
            session.WorkingMinutes = Math.Max(0, (int)Math.Floor((utcNow - session.LoginUtc).TotalMinutes));
            session.ModifiedDate = utcNow;
            await _db.SaveChangesAsync();
        }

        private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
        {
            return BusinessClock.Resolve(timeZoneId);
        }
    }
}
