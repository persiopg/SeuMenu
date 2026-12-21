using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

public class SignupRequest
{
    public string OwnerName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
    public string StoreName { get; set; } = "";
    /// <summary>Com ou sem 55; "(11) 99999-9999" também vale.</summary>
    public string WhatsApp { get; set; } = "";
    public StorePlan Plan { get; set; } = StorePlan.Essencial;
}

public record SignupResult(Store Store, ApplicationUser User);

/// <summary>Cadastro pelo próprio lojista no site: cria a loja (com dias grátis) e o acesso ao painel.</summary>
public class SignupService(
    IDbContextFactory<AppDbContext> dbFactory,
    UserManager<ApplicationUser> users,
    IMailer mailer,
    EmailOptions emailOptions,
    ILogger<SignupService> logger,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public async Task<Result<SignupResult>> CreateAsync(SignupRequest req, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var storeName = string.Join(' ', (req.StoreName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var ownerName = (req.OwnerName ?? "").Trim();
        var email = (req.Email ?? "").Trim();
        if (ownerName.Length is < 2 or > 120) errors.Add("Informe seu nome.");
        if (storeName.Length is < 2 or > 120) errors.Add("Informe o nome da loja.");
        var whatsApp = NormalizeWhatsApp(req.WhatsApp);
        if (whatsApp is null) errors.Add("Informe o WhatsApp da loja com DDD (ex.: 11 99999-9999).");
        if (!Enum.IsDefined(req.Plan)) errors.Add("Escolha um plano.");
        if (email.Length == 0) errors.Add("Informe o e-mail.");
        else if (await users.FindByEmailAsync(email) is not null) errors.Add("Já existe uma conta com este e-mail. Use Entrar.");

        // Confere a senha antes de criar a loja, para não deixar loja sem dono.
        var probe = new ApplicationUser { UserName = email, Email = email };
        foreach (var validator in users.PasswordValidators)
        {
            var check = await validator.ValidateAsync(users, probe, req.Password ?? "");
            if (!check.Succeeded) errors.AddRange(UserAdminService.Describe(check));
        }
        if (errors.Count > 0) return Result<SignupResult>.Fail(errors.Distinct());

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = new Store
        {
            Name = storeName,
            Slug = await FreeSlugAsync(db, Slugs.FromName(storeName), ct),
            WhatsAppNumber = whatsApp!,
            Plan = req.Plan,
            BillingCycle = BillingCycle.Monthly,
            NextDueDate = Billing.Today(clock.GetUtcNow()).AddDays(Billing.TrialDays),
            PrimaryColor = "#EA580C",
            SecondaryColor = "#1F2937",
            CreatedAt = clock.GetUtcNow(),
        };
        db.Stores.Add(store);
        await db.SaveChangesAsync(ct);

        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, FullName = ownerName, StoreId = store.Id };
        var created = await users.CreateAsync(user, req.Password!);
        if (created.Succeeded) created = await users.AddToRoleAsync(user, Roles.StoreOwner);
        if (!created.Succeeded)
        {
            db.Stores.Remove(store);
            await db.SaveChangesAsync(ct);
            return Result<SignupResult>.Fail(UserAdminService.Describe(created).Distinct());
        }

        logger.LogInformation("Nova loja pelo site: {Slug} ({Plan}).", store.Slug, store.Plan);
        await NotifyAdminsAsync(store, user, ct);
        return Result<SignupResult>.Ok(new SignupResult(store, user));
    }

    /// <summary>"(11) 99999-9999" → "5511999999999". Null se não parecer um telefone.</summary>
    public static string? NormalizeWhatsApp(string? value)
    {
        var digits = Formatting.OnlyDigits(value).TrimStart('0');
        if (digits.Length is 10 or 11) digits = "55" + digits;
        return digits.Length is >= 12 and <= 15 ? digits : null;
    }

    private static async Task<string> FreeSlugAsync(AppDbContext db, string baseSlug, CancellationToken ct)
    {
        var slug = baseSlug;
        for (var n = 2; await db.Stores.AnyAsync(s => s.Slug == slug, ct); n++)
            slug = $"{baseSlug}-{n}";
        return slug;
    }

    private async Task NotifyAdminsAsync(Store store, ApplicationUser owner, CancellationToken ct)
    {
        if (!mailer.Enabled) return;
        try
        {
            var admins = (await users.GetUsersInRoleAsync(Roles.SuperAdmin)).Select(u => u.Email).OfType<string>().ToList();
            if (admins.Count == 0) return;
            var plan = Plans.Get(store.Plan).Name;
            var link = $"{emailOptions.SiteUrl.TrimEnd('/')}/{store.Slug}";
            var text = $"Nova loja cadastrada no site.\n\nLoja: {store.Name}\nEndereço: {link}\nPlano: {plan}\nResponsável: {owner.FullName} ({owner.Email})\nWhatsApp: {store.WhatsAppNumber}\nPrimeiro vencimento: {Billing.DateText(store.NextDueDate!.Value)}";
            var html = "<p>Nova loja cadastrada no site.</p><ul>" +
                       $"<li><b>Loja:</b> {WebUtility.HtmlEncode(store.Name)}</li>" +
                       $"<li><b>Endereço:</b> <a href=\"{link}\">{link}</a></li>" +
                       $"<li><b>Plano:</b> {plan}</li>" +
                       $"<li><b>Responsável:</b> {WebUtility.HtmlEncode(owner.FullName)} ({WebUtility.HtmlEncode(owner.Email)})</li>" +
                       $"<li><b>WhatsApp:</b> {store.WhatsAppNumber}</li>" +
                       $"<li><b>Primeiro vencimento:</b> {Billing.DateText(store.NextDueDate!.Value)}</li></ul>";
            await mailer.SendAsync(admins, $"Nova loja no Menu-D: {store.Name}", text, html, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Não foi possível avisar o admin sobre a loja {Slug}.", store.Slug);
        }
    }
}
