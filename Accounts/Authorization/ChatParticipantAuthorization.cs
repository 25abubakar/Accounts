using Accounts.Data;
using Accounts.Services.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Accounts.Authorization;

public sealed class ChatParticipantRequirement : IAuthorizationRequirement;

/// <summary>
/// Chat is an operational staff feature. Tenant/Super Admins may delegate its
/// menu grant, but they are deliberately not chat participants themselves.
/// </summary>
public sealed class ChatParticipantAuthorizationHandler(
    ApplicationDbContext db,
    RbacService rbac) : AuthorizationHandler<ChatParticipantRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ChatParticipantRequirement requirement)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true ||
            TenantPermissionService.IsSuperAdmin(user) ||
            TenantPermissionService.IsTenantAdmin(user))
            return;

        Guid? staffId = Guid.TryParse(
            user.FindFirstValue(AccountClaimTypes.StaffId), out var claimedStaffId)
            ? claimedStaffId
            : null;

        if (!staffId.HasValue)
        {
            var identityUserId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrWhiteSpace(identityUserId))
            {
                staffId = await db.Persons.AsNoTracking()
                    .Where(person => person.IdentityUserId == identityUserId)
                    .Select(person => person.Staff != null ? (Guid?)person.Staff.StaffId : null)
                    .FirstOrDefaultAsync();
            }
        }

        if (!staffId.HasValue) return;

        var menuId = await db.Menus.AsNoTracking()
            .Where(menu => menu.IsActive && menu.Route == "/chat")
            .Select(menu => (int?)menu.Id)
            .FirstOrDefaultAsync();
        if (!menuId.HasValue) return;

        if (await rbac.HasAccessAsync(staffId.Value, $"MENU_{menuId.Value}") ||
            await rbac.HasAccessAsync(staffId.Value, $"MENU_{menuId.Value}_VIEW"))
            context.Succeed(requirement);
    }
}
