using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace SeuMenu.Infrastructure.Data;

/// <summary>Coloca o store_id e o nome do usuário no cookie de login.</summary>
public class AppClaimsPrincipalFactory(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        if (user.StoreId is { } storeId)
            identity.AddClaim(new Claim(AppClaims.StoreId, storeId.ToString()));
        identity.AddClaim(new Claim("full_name", user.FullName));
        return identity;
    }
}

public static class ClaimsPrincipalExtensions
{
    public static Guid? GetStoreId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(AppClaims.StoreId), out var id) ? id : null;

    public static string GetDisplayName(this ClaimsPrincipal principal) =>
        principal.FindFirstValue("full_name") is { Length: > 0 } n ? n : principal.Identity?.Name ?? "";
}
