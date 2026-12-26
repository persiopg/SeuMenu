using Microsoft.EntityFrameworkCore;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

public class StoreService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public const int MaxDeliveryZones = 200;

    /// <summary>
    /// Cardápio público: loja ativa com categorias e produtos ativos.
    /// <see cref="Store.IsOpen"/> já vem com o estado real (horário automático e mensalidade).
    /// </summary>
    public async Task<Store?> GetMenuAsync(string slug, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var normalized = slug.Trim().ToLowerInvariant();
        var store = await WithRules(db.Stores.AsNoTracking())
            .FirstOrDefaultAsync(s => s.Slug == normalized && s.IsActive, ct);
        if (store is null) return null;
        var now = clock.GetUtcNow();
        // Mensalidade em atraso: o cliente vê a loja como fechada, sem expor o motivo.
        store.IsOpen = store.IsOpenAt(now) && !Billing.IsSuspended(store, now);

        var categories = await db.Categories.AsNoTracking()
            .Where(c => c.StoreId == store.Id && c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .ToListAsync(ct);

        var products = await db.Products.AsNoTracking()
            .Where(p => p.StoreId == store.Id && p.IsActive)
            .Include(p => p.Addons.Where(a => a.IsActive).OrderBy(a => a.Name))
            .Include(p => p.Ingredients.OrderBy(i => i.Name))
            .Include(p => p.Sizes.OrderBy(s => s.SortOrder))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
            .AsSplitQuery()
            .ToListAsync(ct);

        foreach (var category in categories)
        {
            category.Products = products.Where(p => p.CategoryId == category.Id).ToList();
            foreach (var p in category.Products) p.Category = category; // para o meio a meio
        }

        store.Categories = categories.Where(c => c.Products.Count > 0).ToList();
        return store;
    }

    public async Task<List<Store>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Stores.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
    }

    /// <summary>Loja com horários e bairros (o <see cref="Store.IsOpen"/> é a chave guardada, não o estado real).</summary>
    public async Task<Store?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await WithRules(db.Stores.AsNoTracking()).FirstOrDefaultAsync(s => s.Id == id, ct);
    }

    /// <summary>SuperAdmin: cria ou atualiza a loja inteira (inclui marca e slug).</summary>
    public async Task<Result<Store>> SaveByAdminAsync(Store input, CancellationToken ct = default)
    {
        input.Slug = (input.Slug ?? "").Trim().ToLowerInvariant();
        var errors = ValidateCommon(input);
        if (Slugs.Validate(input.Slug) is { } slugError) errors.Add(slugError);
        if (string.IsNullOrWhiteSpace(input.Name)) errors.Add("Informe o nome da loja.");
        if (!BrandColors.IsValid(input.PrimaryColor) || !BrandColors.IsValid(input.SecondaryColor)) errors.Add("Cores devem estar no formato #RRGGBB.");
        if (!Enum.IsDefined(input.Plan) || !Enum.IsDefined(input.BillingCycle)) errors.Add("Selecione um plano válido.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Stores.AnyAsync(s => s.Slug == input.Slug && s.Id != input.Id, ct))
            errors.Add("Já existe uma loja com este endereço.");
        if (errors.Count > 0) return Result<Store>.Fail(errors);

        var store = await WithRules(db.Stores).FirstOrDefaultAsync(s => s.Id == input.Id, ct);
        // Com cartão ativo, desativar a loja continuaria cobrando, e trocar o ciclo não muda a assinatura.
        if (store is not null && (!input.IsActive || input.BillingCycle != store.BillingCycle)
            && await db.StoreSubscriptions.AnyAsync(s => s.StoreId == store.Id && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Paused), ct))
            return Result<Store>.Fail("Esta loja paga no cartão. Cancele a assinatura em Lojistas antes de desativar a loja ou trocar entre mensal e anual.");
        if (store is null)
        {
            store = new Store { Id = input.Id };
            db.Stores.Add(store);
        }

        store.Name = input.Name.Trim();
        store.Slug = input.Slug;
        store.PrimaryColor = input.PrimaryColor;
        store.SecondaryColor = input.SecondaryColor;
        store.LogoPath = input.LogoPath;
        store.IsActive = input.IsActive;
        store.Plan = input.Plan;
        store.BillingCycle = input.BillingCycle;
        CopyOperational(db, input, store);

        await db.SaveChangesAsync(ct);
        return Result<Store>.Ok(store);
    }

    /// <summary>Lojista: altera só dados operacionais (nome, logo e cor ficam em <see cref="SaveBrandAsync"/>; slug e plano, só o SuperAdmin).</summary>
    public async Task<Result<Store>> SaveSettingsAsync(Guid storeId, Store input, CancellationToken ct = default)
    {
        var errors = ValidateCommon(input);
        if (errors.Count > 0) return Result<Store>.Fail(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await WithRules(db.Stores).FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<Store>.Fail("Loja não encontrada.");

        CopyOperational(db, input, store);
        await db.SaveChangesAsync(ct);
        return Result<Store>.Ok(store);
    }

    /// <summary>Lojista: altera nome, logo e cor da própria loja. O slug não muda, para não quebrar links e QR codes.</summary>
    public async Task<Result<Store>> SaveBrandAsync(Guid storeId, string? name, string? color, string? logoPath, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var cleanName = string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleanName.Length is < 2 or > 120) errors.Add("Informe o nome da loja (de 2 a 120 letras).");
        if (!BrandColors.IsValid(color)) errors.Add("Escolha uma cor válida.");
        if (errors.Count > 0) return Result<Store>.Fail(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<Store>.Fail("Loja não encontrada.");

        var logo = string.IsNullOrEmpty(logoPath) ? null : logoPath;
        // Logo novo precisa ter sido enviado por esta loja (as imagens ficam em /uploads/{id da loja}/).
        if (logo is not null && logo != store.LogoPath && !logo.Contains($"/{storeId:N}/"))
            return Result<Store>.Fail("Envie o logo de novo.");

        store.Name = cleanName;
        store.PrimaryColor = color!;
        store.LogoPath = logo;
        await db.SaveChangesAsync(ct);
        return Result<Store>.Ok(store);
    }

    /// <summary>Liga/desliga a chave "recebendo pedidos" sem mexer no resto.</summary>
    public async Task SetOpenAsync(Guid storeId, bool open, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return;
        store.IsOpen = open;
        await db.SaveChangesAsync(ct);
    }

    internal static IQueryable<Store> WithRules(IQueryable<Store> stores) =>
        stores.Include(s => s.OpeningPeriods.OrderBy(p => p.Day).ThenBy(p => p.Opens))
            .Include(s => s.DeliveryZones.OrderBy(z => z.Name))
            .AsSplitQuery();

    private static void CopyOperational(AppDbContext db, Store from, Store to)
    {
        to.Description = from.Description?.Trim();
        to.WhatsAppNumber = Formatting.OnlyDigits(from.WhatsAppNumber);
        to.Address = from.Address?.Trim();
        (to.City, to.State) = string.IsNullOrWhiteSpace(from.City) || from.State?.Trim().Length != 2 ? (null, null) : (from.City.Trim(), from.State.Trim().ToUpperInvariant());
        to.OpeningHours = from.OpeningHours?.Trim();
        to.IsOpen = from.IsOpen;
        to.UseSchedule = from.UseSchedule;
        to.AcceptsDelivery = from.AcceptsDelivery;
        to.AcceptsPickup = from.AcceptsPickup;
        to.AcceptsDineIn = from.AcceptsDineIn;
        to.TableCount = from.TableCount;
        to.DeliveryFee = from.DeliveryFee;
        to.MinimumOrder = from.MinimumOrder;
        to.PaymentMethods = from.PaymentMethods;
        to.PixKey = from.PixKey?.Trim();
        to.ShowPixKey = from.ShowPixKey && !string.IsNullOrWhiteSpace(to.PixKey);

        EfSync.SyncChildren(db, to.OpeningPeriods, from.OpeningPeriods, p => p.Id, (target, source) =>
        {
            target.Day = source.Day;
            target.Opens = source.Opens;
            target.Closes = source.Closes;
        }, source => new StoreOpeningPeriod { Id = source.Id, StoreId = to.Id });

        EfSync.SyncChildren(db, to.DeliveryZones, from.DeliveryZones, z => z.Id, (target, source) =>
        {
            target.Name = string.Join(' ', source.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            target.Fee = source.Fee;
        }, source => new DeliveryZone { Id = source.Id, StoreId = to.Id });
    }

    private static List<string> ValidateCommon(Store s)
    {
        var errors = new List<string>();
        var digits = Formatting.OnlyDigits(s.WhatsAppNumber);
        if (digits.Length is < 12 or > 15) errors.Add("WhatsApp deve ter DDI + DDD + número (ex.: 5511999999999).");
        if (s.DeliveryFee < 0 || s.MinimumOrder < 0) errors.Add("Valores não podem ser negativos.");
        if (!s.AcceptsDelivery && !s.AcceptsPickup && !s.AcceptsDineIn) errors.Add("Aceite ao menos entrega, retirada ou pedidos na mesa.");
        if (s.TableCount is < 0 or > StoreLimits.MaxTables) errors.Add($"Número de mesas deve ser entre 0 e {StoreLimits.MaxTables}.");
        if (s.PaymentMethods == PaymentMethods.None) errors.Add("Selecione ao menos uma forma de pagamento.");

        if (s.ShowPixKey && !string.IsNullOrWhiteSpace(s.PixKey) && PixCode.NormalizeKey(s.PixKey) is null)
            errors.Add("Chave Pix inválida. Use CPF, CNPJ, e-mail, chave aleatória ou celular com DDD, ex.: (11) 99999-9999.");

        if (StoreHours.Validate(s.OpeningPeriods) is { } hoursError) errors.Add(hoursError);
        if (s.UseSchedule && s.OpeningPeriods.Count == 0) errors.Add("Para o horário automático, cadastre ao menos um horário.");

        if (s.DeliveryZones.Count > MaxDeliveryZones) errors.Add($"No máximo {MaxDeliveryZones} bairros.");
        if (s.DeliveryZones.Any(z => string.IsNullOrWhiteSpace(z.Name) || z.Name.Trim().Length > 100)) errors.Add("Cada bairro precisa de nome (até 100 letras).");
        else if (s.DeliveryZones.GroupBy(z => Neighborhoods.Key(z.Name)).FirstOrDefault(g => g.Count() > 1) is { } same)
            errors.Add($"Bairro repetido na lista: {string.Join(" e ", same.Select(z => z.Name))}. Deixe só um.");
        if (s.DeliveryZones.Any(z => z.Fee < 0)) errors.Add("A taxa do bairro não pode ser negativa.");
        return errors;
    }
}
