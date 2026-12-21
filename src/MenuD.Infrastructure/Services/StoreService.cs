using Microsoft.EntityFrameworkCore;
using SeuMenu.Domain;
using SeuMenu.Infrastructure.Data;

namespace SeuMenu.Infrastructure.Services;

public class StoreService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    /// <summary>Cardápio público: loja ativa com categorias e produtos ativos.</summary>
    public async Task<Store?> GetMenuAsync(string slug, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var normalized = slug.Trim().ToLowerInvariant();
        var store = await db.Stores.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Slug == normalized && s.IsActive, ct);
        if (store is null) return null;
        // Mensalidade em atraso: o cliente vê a loja como fechada, sem expor o motivo.
        if (Billing.IsSuspended(store, clock.GetUtcNow())) store.IsOpen = false;

        var categories = await db.Categories.AsNoTracking()
            .Where(c => c.StoreId == store.Id && c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .ToListAsync(ct);

        var products = await db.Products.AsNoTracking()
            .Where(p => p.StoreId == store.Id && p.IsActive)
            .Include(p => p.Addons.Where(a => a.IsActive).OrderBy(a => a.Name))
            .Include(p => p.Ingredients.OrderBy(i => i.Name))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
            .AsSplitQuery()
            .ToListAsync(ct);

        foreach (var category in categories)
            category.Products = products.Where(p => p.CategoryId == category.Id).ToList();

        store.Categories = categories.Where(c => c.Products.Count > 0).ToList();
        return store;
    }

    public async Task<List<Store>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Stores.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
    }

    public async Task<Store?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
    }

    /// <summary>SuperAdmin: cria ou atualiza a loja inteira (inclui marca e slug).</summary>
    public async Task<Result<Store>> SaveByAdminAsync(Store input, CancellationToken ct = default)
    {
        input.Slug = (input.Slug ?? "").Trim().ToLowerInvariant();
        var errors = ValidateCommon(input);
        if (Slugs.Validate(input.Slug) is { } slugError) errors.Add(slugError);
        if (string.IsNullOrWhiteSpace(input.Name)) errors.Add("Informe o nome da loja.");
        if (!IsHexColor(input.PrimaryColor) || !IsHexColor(input.SecondaryColor)) errors.Add("Cores devem estar no formato #RRGGBB.");
        if (!Enum.IsDefined(input.Plan) || !Enum.IsDefined(input.BillingCycle)) errors.Add("Selecione um plano válido.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Stores.AnyAsync(s => s.Slug == input.Slug && s.Id != input.Id, ct))
            errors.Add("Já existe uma loja com este endereço.");
        if (errors.Count > 0) return Result<Store>.Fail(errors);

        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == input.Id, ct);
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
        CopyOperational(input, store);

        await db.SaveChangesAsync(ct);
        return Result<Store>.Ok(store);
    }

    /// <summary>Lojista: altera só dados operacionais (não mexe em nome, slug, logo, cores, plano).</summary>
    public async Task<Result<Store>> SaveSettingsAsync(Guid storeId, Store input, CancellationToken ct = default)
    {
        var errors = ValidateCommon(input);
        if (errors.Count > 0) return Result<Store>.Fail(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<Store>.Fail("Loja não encontrada.");

        CopyOperational(input, store);
        await db.SaveChangesAsync(ct);
        return Result<Store>.Ok(store);
    }

    private static void CopyOperational(Store from, Store to)
    {
        to.Description = from.Description?.Trim();
        to.WhatsAppNumber = Formatting.OnlyDigits(from.WhatsAppNumber);
        to.Address = from.Address?.Trim();
        to.OpeningHours = from.OpeningHours?.Trim();
        to.IsOpen = from.IsOpen;
        to.AcceptsDelivery = from.AcceptsDelivery;
        to.AcceptsPickup = from.AcceptsPickup;
        to.AcceptsDineIn = from.AcceptsDineIn;
        to.TableCount = from.TableCount;
        to.DeliveryFee = from.DeliveryFee;
        to.MinimumOrder = from.MinimumOrder;
        to.PaymentMethods = from.PaymentMethods;
        to.PixKey = from.PixKey?.Trim();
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
        return errors;
    }

    private static bool IsHexColor(string? c) =>
        c is { Length: 7 } && c[0] == '#' && c[1..].All(Uri.IsHexDigit);
}
