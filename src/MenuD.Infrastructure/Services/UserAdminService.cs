using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SeuMenu.Infrastructure.Data;

namespace SeuMenu.Infrastructure.Services;

public record StoreUser(string Id, string FullName, string Email, bool IsLocked);

/// <summary>SuperAdmin: cria e gerencia os acessos dos lojistas.</summary>
public class UserAdminService(UserManager<ApplicationUser> users)
{
    public async Task<List<StoreUser>> ListByStoreAsync(Guid storeId)
    {
        var list = await users.Users.AsNoTracking().Where(u => u.StoreId == storeId).OrderBy(u => u.FullName).ToListAsync();
        return list.Select(u => new StoreUser(u.Id, u.FullName, u.Email ?? "",
            u.LockoutEnd is not null && u.LockoutEnd > DateTimeOffset.UtcNow)).ToList();
    }

    public async Task<Result<StoreUser>> CreateStoreUserAsync(Guid storeId, string fullName, string email, string password)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return Result<StoreUser>.Fail("Informe o nome.");
        email = email.Trim();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FullName = fullName.Trim(),
            StoreId = storeId,
        };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded) return Result<StoreUser>.Fail(Describe(created));

        var role = await users.AddToRoleAsync(user, Roles.StoreOwner);
        if (!role.Succeeded) return Result<StoreUser>.Fail(Describe(role));

        return Result<StoreUser>.Ok(new StoreUser(user.Id, user.FullName, email, false));
    }

    public async Task<Result<bool>> UpdateAsync(string userId, string fullName, string email)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return Result<bool>.Fail("Informe o nome.");
        var user = await users.FindByIdAsync(userId);
        if (user is null) return Result<bool>.Fail("Usuário não encontrado.");
        user.FullName = fullName.Trim();
        user.Email = user.UserName = (email ?? "").Trim(); // o e-mail é também o login
        var result = await users.UpdateAsync(user);
        return result.Succeeded ? Result<bool>.Ok(true) : Result<bool>.Fail(Describe(result).Distinct());
    }

    public async Task<Result<bool>> ResetPasswordAsync(string userId, string newPassword)
    {
        var user = await users.FindByIdAsync(userId);
        if (user is null) return Result<bool>.Fail("Usuário não encontrado.");
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        return result.Succeeded ? Result<bool>.Ok(true) : Result<bool>.Fail(Describe(result));
    }

    /// <summary>Bloqueia/desbloqueia o acesso (o login passa a ser recusado).</summary>
    public async Task<Result<bool>> SetBlockedAsync(string userId, bool blocked)
    {
        var user = await users.FindByIdAsync(userId);
        if (user is null) return Result<bool>.Fail("Usuário não encontrado.");
        await users.SetLockoutEnabledAsync(user, true);
        await users.SetLockoutEndDateAsync(user, blocked ? DateTimeOffset.MaxValue : null);
        await users.UpdateSecurityStampAsync(user); // derruba sessões abertas
        return Result<bool>.Ok(true);
    }

    private static IEnumerable<string> Describe(IdentityResult r) => r.Errors.Select(e => e.Code switch
    {
        "DuplicateUserName" or "DuplicateEmail" => "Já existe um usuário com este e-mail.",
        "InvalidEmail" or "InvalidUserName" => "E-mail inválido.",
        "PasswordTooShort" => "A senha deve ter pelo menos 8 caracteres.",
        "PasswordRequiresDigit" => "A senha deve conter um número.",
        "PasswordRequiresLower" => "A senha deve conter uma letra minúscula.",
        "PasswordRequiresUpper" => "A senha deve conter uma letra maiúscula.",
        "PasswordRequiresNonAlphanumeric" => "A senha deve conter um símbolo.",
        _ => e.Description,
    });
}
