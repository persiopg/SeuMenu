using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

public record StoreUser(string Id, string FullName, string Email, bool IsLocked, string Role = Roles.StoreOwner);

/// <summary>SuperAdmin: acessos dos lojistas. Lojista: acessos da própria equipe (métodos "Staff").</summary>
public class UserAdminService(UserManager<ApplicationUser> users, IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<StoreUser>> ListByStoreAsync(Guid storeId)
    {
        var list = await users.Users.AsNoTracking().Where(u => u.StoreId == storeId).OrderBy(u => u.FullName).ToListAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var staff = await (from u in db.Users
                           join ur in db.UserRoles on u.Id equals ur.UserId
                           join r in db.Roles on ur.RoleId equals r.Id
                           where u.StoreId == storeId && (r.Name == Roles.Waiter || r.Name == Roles.Kitchen)
                           select new { u.Id, r.Name }).ToListAsync();
        var roles = staff.ToLookup(s => s.Id, s => s.Name!);
        return list.Select(u => new StoreUser(u.Id, u.FullName, u.Email ?? "",
            u.LockoutEnd is not null && u.LockoutEnd > DateTimeOffset.UtcNow, roles[u.Id].FirstOrDefault() ?? Roles.StoreOwner)).ToList();
    }

    /// <summary>Garçons e cozinha da loja.</summary>
    public async Task<List<StoreUser>> ListStaffAsync(Guid storeId) =>
        (await ListByStoreAsync(storeId)).Where(u => u.Role != Roles.StoreOwner).ToList();

    public async Task<Result<StoreUser>> CreateStaffAsync(Guid storeId, string fullName, string email, string password, string role)
    {
        if (!Roles.Staff.Contains(role)) return Result<StoreUser>.Fail("Escolha a função.");
        if (await StaffLimitErrorAsync(storeId) is { } error) return Result<StoreUser>.Fail(error);
        return await CreateStoreUserAsync(storeId, fullName, email, password, role);
    }

    public async Task<Result<bool>> SetStaffBlockedAsync(Guid storeId, string userId, bool blocked)
    {
        if (await FindStaffAsync(storeId, userId) is null) return Result<bool>.Fail("Acesso não encontrado.");
        if (!blocked && await StaffLimitErrorAsync(storeId) is { } error) return Result<bool>.Fail(error);
        return await SetBlockedAsync(userId, blocked);
    }

    public async Task<Result<bool>> ResetStaffPasswordAsync(Guid storeId, string userId, string newPassword) =>
        await FindStaffAsync(storeId, userId) is null ? Result<bool>.Fail("Acesso não encontrado.") : await ResetPasswordAsync(userId, newPassword);

    /// <summary>O lojista só mexe na equipe da própria loja, nunca em outro lojista.</summary>
    private async Task<StoreUser?> FindStaffAsync(Guid storeId, string userId) =>
        (await ListStaffAsync(storeId)).FirstOrDefault(u => u.Id == userId);

    /// <summary>Acesso bloqueado não conta no limite do plano.</summary>
    private async Task<string?> StaffLimitErrorAsync(Guid storeId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId);
        if (store is null) return "Loja não encontrada.";
        if (Plans.Get(store.Plan).MaxStaff is not { } max) return null;
        if (max == 0) return "Os acessos para a equipe não estão incluídos no seu plano.";
        return (await ListStaffAsync(storeId)).Count(u => !u.IsLocked) >= max
            ? $"Seu plano permite até {max} acessos para a equipe. Bloqueie um ou mude de plano." : null;
    }

    public async Task<Result<StoreUser>> CreateStoreUserAsync(Guid storeId, string fullName, string email, string password,
        string role = Roles.StoreOwner)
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

        var added = await users.AddToRoleAsync(user, role);
        if (!added.Succeeded)
        {
            await users.DeleteAsync(user);
            return Result<StoreUser>.Fail(Describe(added));
        }

        return Result<StoreUser>.Ok(new StoreUser(user.Id, user.FullName, email, false, role));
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

    internal static IEnumerable<string> Describe(IdentityResult r) => r.Errors.Select(e => e.Code switch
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
