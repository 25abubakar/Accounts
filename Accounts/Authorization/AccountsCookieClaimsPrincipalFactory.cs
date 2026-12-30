using Accounts.Data;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace Accounts.Authorization;

/// <summary>
/// Builds the Identity cookie principal from the current user row.
/// Login does not rewrite AspNetUserClaims, so tenant and staff claims are
/// added here the same way the old cookie sign-in carried the signed-in user.
/// </summary>
public sealed class AccountsCookieClaimsPrincipalFactory : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>
{
    private readonly ApplicationDbContext _db;

    public AccountsCookieClaimsPrincipalFactory(
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole> roleManager,
        IOptions<IdentityOptions> options,
        ApplicationDbContext db)
        : base(userManager, roleManager, options)
    {
        _db = db;
    }

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        Replace(identity, ITenantService.ClaimIsSuperAdmin, user.IsSuperAdmin.ToString().ToLowerInvariant());
        Replace(identity, ITenantService.ClaimIsTenantAdmin, user.IsTenantAdmin.ToString().ToLowerInvariant());
        Remove(identity, ITenantService.ClaimTenantId);
        if (user.TenantId.HasValue)
            identity.AddClaim(new Claim(ITenantService.ClaimTenantId, user.TenantId.Value.ToString()));

        Remove(identity, AccountClaimTypes.StaffId);
        var staffId = await _db.Persons.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(person => person.IdentityUserId == user.Id)
            .Select(person => person.Staff != null ? (Guid?)person.Staff.StaffId : null)
            .FirstOrDefaultAsync();
        if (staffId.HasValue)
            identity.AddClaim(new Claim(AccountClaimTypes.StaffId, staffId.Value.ToString()));

        return identity;
    }

    private static void Replace(ClaimsIdentity identity, string type, string value)
    {
        Remove(identity, type);
        identity.AddClaim(new Claim(type, value));
    }

    private static void Remove(ClaimsIdentity identity, string type)
    {
        foreach (var claim in identity.FindAll(type).ToList())
            identity.RemoveClaim(claim);
    }
}
