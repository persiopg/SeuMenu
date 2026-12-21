using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

/// <summary>Situação da carteirinha de um cliente numa loja. Só o primeiro nome: a loja não vê outros dados.</summary>
public record LoyaltyCard(Guid CustomerId, string FirstName, int Stamps, int Required, string Reward)
{
    public bool RewardAvailable => Stamps >= Required;
    /// <summary>Selos para mostrar no cartão (quem já pode resgatar vê o cartão cheio).</summary>
    public int Filled => Math.Min(Stamps, Required);
}

/// <summary>"Meus dados" do cliente da carteirinha. Só ele vê: as lojas recebem apenas o que vai em cada pedido.</summary>
public record CustomerProfile(string Name, string? Phone, IReadOnlyList<CustomerAddress> Addresses);

/// <summary>Um pedido no perfil do cliente (só os feitos com a conta).</summary>
public record ProfileOrder(Guid Id, int Number, DateTimeOffset CreatedAt, OrderStatus Status, FulfillmentType Fulfillment,
    decimal Total, int Items, string StoreName, string StoreSlug, string? LogoPath, string Color)
{
    /// <summary>Ainda não terminou (dá para acompanhar).</summary>
    public bool InProgress => Status is OrderStatus.Sent or OrderStatus.Confirmed or OrderStatus.Ready;
}

/// <summary>Um cartão em "Minha carteirinha".</summary>
public record WalletCard(string StoreName, string Slug, string? LogoPath, string Color, bool ProgramActive,
    int Stamps, int Required, string Reward, decimal MinOrder, int ValidityDays, DateTimeOffset? NextExpiry,
    DateTimeOffset? EndsAt, bool StoreAvailable)
{
    /// <summary>Ainda vale, mas a loja já marcou a data para encerrar.</summary>
    public bool Ending => ProgramActive && EndsAt is not null;
    public bool RewardAvailable => ProgramActive && Stamps >= Required;
    public int Filled => Math.Min(Stamps, Required);
}

/// <param name="WithStamps">Clientes com selo válido (os que são avisados se o programa acabar).</param>
public record LoyaltyStats(int Participants, int ActiveStamps, int RewardsAvailable, int RewardsRedeemed, int WithStamps);

public class LoyaltySettings
{
    public bool Enabled { get; set; }
    public int StampsRequired { get; set; } = 10;
    public string? Reward { get; set; }
    public decimal MinOrder { get; set; }
    public int ValidityDays { get; set; }

    public static LoyaltySettings From(Store s) => new()
    {
        Enabled = s.LoyaltyEnabled,
        StampsRequired = s.LoyaltyStampsRequired,
        Reward = s.LoyaltyReward,
        MinOrder = s.LoyaltyMinOrder,
        ValidityDays = s.LoyaltyValidityDays,
    };
}

public class LoyaltyService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider clock)
{
    // ---------- Conta do cliente ----------

    /// <summary>Login com Google: acha pelo "sub" do Google ou cria a conta, com código único.</summary>
    public async Task<Customer> SignInWithGoogleAsync(string subject, string? email, string? name, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.GoogleSubject == subject, ct);
        var cleanName = Trim(name, 120) is { Length: > 0 } n ? n : (email ?? "Cliente").Split('@')[0];
        if (customer is null)
        {
            customer = new Customer
            {
                GoogleSubject = subject,
                Code = await NewCodeAsync(db, ct),
                CreatedAt = clock.GetUtcNow(),
                // O nome do Google só vale na criação: depois o cliente pode corrigir em "Meus dados".
                Name = cleanName,
            };
            db.Customers.Add(customer);
        }
        customer.Email = Trim(email, 256) ?? "";
        await db.SaveChangesAsync(ct);
        return customer;
    }

    // ---------- Meus dados (nome, telefone e endereços salvos) ----------

    public async Task<CustomerProfile?> GetProfileAsync(Guid customerId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == customerId, ct);
        if (c is null) return null;
        var addresses = await db.CustomerAddresses.AsNoTracking()
            .Where(a => a.CustomerId == customerId)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);
        return new CustomerProfile(c.Name, c.Phone is null ? null : Formatting.PhoneDisplay(c.Phone), addresses);
    }

    public async Task<Result<bool>> SaveContactAsync(Guid customerId, string? name, string? phone, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var cleanName = Trim(name, 120);
        if (cleanName is null) errors.Add("Informe seu nome.");
        var cleanPhone = Trim(phone, 30);
        if (cleanPhone is not null && Formatting.OnlyDigits(cleanPhone).Length < 10) errors.Add("Informe um telefone válido com DDD.");
        if (errors.Count > 0) return Result<bool>.Fail(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == customerId, ct);
        if (c is null) return Result<bool>.Fail("Sua conta não foi encontrada.");
        c.Name = cleanName!;
        c.Phone = cleanPhone is null ? null : Formatting.PhoneDisplay(cleanPhone);
        await db.SaveChangesAsync(ct);
        return Result<bool>.Ok(true);
    }

    /// <param name="id">Null = endereço novo.</param>
    public async Task<Result<CustomerAddress>> SaveAddressAsync(Guid customerId, Guid? id, string? label, DeliveryAddress address, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var cleanLabel = Trim(label, CustomerAddress.LabelMaxLength);
        if (cleanLabel is null) errors.Add("Dê um nome para o endereço (ex.: Casa, Trabalho).");
        var clean = CleanAddress(address);
        if (clean.Street.Length == 0) errors.Add("Informe a rua.");
        if (clean.Number.Length == 0) errors.Add("Informe o número.");
        if (clean.Neighborhood.Length == 0) errors.Add("Informe o bairro.");
        if (errors.Count > 0) return Result<CustomerAddress>.Fail(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.Customers.AnyAsync(c => c.Id == customerId, ct)) return Result<CustomerAddress>.Fail("Sua conta não foi encontrada.");
        CustomerAddress? saved;
        if (id is { } existing)
        {
            saved = await db.CustomerAddresses.FirstOrDefaultAsync(a => a.Id == existing && a.CustomerId == customerId, ct);
            if (saved is null) return Result<CustomerAddress>.Fail("Endereço não encontrado.");
        }
        else
        {
            if (await db.CustomerAddresses.CountAsync(a => a.CustomerId == customerId, ct) >= CustomerAddress.MaxPerCustomer)
                return Result<CustomerAddress>.Fail($"Você pode salvar até {CustomerAddress.MaxPerCustomer} endereços. Apague um para incluir outro.");
            saved = new CustomerAddress { CustomerId = customerId, CreatedAt = clock.GetUtcNow() };
            db.CustomerAddresses.Add(saved);
        }
        saved.Label = cleanLabel!;
        saved.Address = clean;
        await db.SaveChangesAsync(ct);
        return Result<CustomerAddress>.Ok(saved);
    }

    /// <summary>Pedidos feitos com a conta, do mais novo ao mais antigo, com a loja de cada um.</summary>
    public async Task<List<ProfileOrder>> GetOrdersAsync(Guid customerId, int take = 20, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Orders.AsNoTracking()
            .Where(o => o.CustomerId == customerId)
            .OrderByDescending(o => o.CreatedAt)
            .Take(take)
            .Join(db.Stores, o => o.StoreId, s => s.Id, (o, s) => new ProfileOrder(
                o.Id, o.Number, o.CreatedAt, o.Status, o.Fulfillment, o.Total, o.Items.Sum(i => i.Quantity),
                s.Name, s.Slug, s.LogoPath, s.PrimaryColor))
            .ToListAsync(ct);
    }

    public async Task DeleteAddressAsync(Guid customerId, Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var a = await db.CustomerAddresses.FirstOrDefaultAsync(x => x.Id == id && x.CustomerId == customerId, ct);
        if (a is null) return;
        db.CustomerAddresses.Remove(a);
        await db.SaveChangesAsync(ct);
    }

    private static DeliveryAddress CleanAddress(DeliveryAddress a) => new()
    {
        Street = Trim(a.Street, 200) ?? "",
        Number = Trim(a.Number, 20) ?? "",
        Complement = Trim(a.Complement, 100),
        Neighborhood = Trim(a.Neighborhood, 100) ?? "",
        Reference = Trim(a.Reference, 200),
        ZipCode = DeliveryAddress.FormatZipCode(a.ZipCode),
    };

    public async Task<Customer?> GetCustomerAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
    }

    /// <summary>LGPD: apaga a conta, os selos e os dados salvos (telefone, endereços). Os pedidos ficam na loja, sem o vínculo com o cliente.</summary>
    public async Task DeleteCustomerAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return;
        // Feito aqui também (não só pelo banco) para valer em qualquer provedor.
        db.LoyaltyStamps.RemoveRange(await db.LoyaltyStamps.Where(s => s.CustomerId == id).ToListAsync(ct));
        db.CustomerAddresses.RemoveRange(await db.CustomerAddresses.Where(a => a.CustomerId == id).ToListAsync(ct));
        foreach (var order in await db.Orders.Where(o => o.CustomerId == id).ToListAsync(ct))
            order.CustomerId = null;
        db.Customers.Remove(customer);
        await db.SaveChangesAsync(ct);
    }

    // ---------- Cartões ----------

    /// <summary>Cartão do cliente numa loja (cardápio online).</summary>
    public async Task<LoyaltyCard?> GetCardAsync(Guid storeId, Guid customerId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct);
        return customer is null ? null : await CardAsync(db, storeId, customer, ct);
    }

    /// <summary>Balcão: o atendente digita o código que o cliente falou.</summary>
    public async Task<LoyaltyCard?> FindByCodeAsync(Guid storeId, string? code, CancellationToken ct = default)
    {
        var normalized = Loyalty.NormalizeCode(code);
        if (normalized.Length != Loyalty.CodeLength) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Code == normalized, ct);
        return customer is null ? null : await CardAsync(db, storeId, customer, ct);
    }

    private async Task<LoyaltyCard?> CardAsync(AppDbContext db, Guid storeId, Customer customer, CancellationToken ct)
    {
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct);
        var now = clock.GetUtcNow();
        if (store is null || !store.LoyaltyActiveAt(now)) return null;
        var stamps = await LoyaltyRules.ValidStamps(db, storeId, customer.Id, now).CountAsync(ct);
        return new LoyaltyCard(customer.Id, customer.FirstName, stamps, store.LoyaltyStampsRequired, store.LoyaltyReward ?? "");
    }

    /// <summary>Selos que o cliente ainda tinha numa loja cujo programa acabou (para avisar no cardápio).</summary>
    public async Task<int> CountStampsAsync(Guid storeId, Guid customerId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await LoyaltyRules.ValidStamps(db, storeId, customerId, clock.GetUtcNow()).CountAsync(ct);
    }

    /// <summary>
    /// "Minha carteirinha": lojas em que o cliente tem selos, mais a loja de onde ele veio (se tiver programa).
    /// Programa encerrado ou loja desativada continuam aparecendo enquanto houver selo válido, para o cliente ser avisado.
    /// </summary>
    public async Task<List<WalletCard>> GetWalletAsync(Guid customerId, string? highlightSlug = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var stamps = await db.LoyaltyStamps.AsNoTracking()
            .Where(s => s.CustomerId == customerId && s.RedeemedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
            .ToListAsync(ct);
        var storeIds = await db.LoyaltyStamps.AsNoTracking().Where(s => s.CustomerId == customerId)
            .Select(s => s.StoreId).Distinct().ToListAsync(ct);
        var slug = highlightSlug?.Trim().ToLowerInvariant();

        var stores = await db.Stores.AsNoTracking()
            .Where(s => storeIds.Contains(s.Id) || (s.IsActive && s.Slug == slug && s.LoyaltyEnabled))
            .ToListAsync(ct);

        return stores
            .Select(s =>
            {
                var mine = stamps.Where(x => x.StoreId == s.Id).ToList();
                return new WalletCard(s.Name, s.Slug, s.LogoPath, s.PrimaryColor, s.IsActive && s.LoyaltyActiveAt(now),
                    mine.Count, s.LoyaltyStampsRequired, s.LoyaltyReward ?? "", s.LoyaltyMinOrder, s.LoyaltyValidityDays,
                    mine.Where(x => x.ExpiresAt != null).Min(x => x.ExpiresAt), s.LoyaltyEndsAt, s.IsActive);
            })
            .Where(c => c.ProgramActive || c.Stamps > 0)
            .OrderByDescending(c => c.Slug == slug)
            .ThenByDescending(c => c.Ending)
            .ThenByDescending(c => c.RewardAvailable)
            .ThenByDescending(c => c.Stamps)
            .ToList();
    }

    // ---------- Painel do lojista ----------

    public async Task<Result<Store>> SaveSettingsAsync(Guid storeId, LoyaltySettings input, CancellationToken ct = default)
    {
        var reward = Trim(input.Reward, 120);
        var errors = new List<string>();
        if (input.StampsRequired is < Loyalty.MinStamps or > Loyalty.MaxStamps)
            errors.Add($"A quantidade de selos deve ser entre {Loyalty.MinStamps} e {Loyalty.MaxStamps}.");
        if (input.Enabled && string.IsNullOrEmpty(reward)) errors.Add("Informe o prêmio (ex.: 1 X-Burger).");
        if (input.MinOrder < 0) errors.Add("O valor mínimo não pode ser negativo.");
        if (input.ValidityDays is < 0 or > Loyalty.MaxValidityDays)
            errors.Add($"A validade deve ser entre 0 (não vence) e {Loyalty.MaxValidityDays} dias.");
        if (errors.Count > 0) return Result<Store>.Fail(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<Store>.Fail("Loja não encontrada.");

        if (input.Enabled && !Plans.Get(store.Plan).Loyalty)
            return Result<Store>.Fail("A carteirinha de fidelidade não está incluída no seu plano.");

        var now = clock.GetUtcNow();
        var wasActive = store.LoyaltyActiveAt(now);
        // Reativar limpa o encerramento; mudar regras com a data já marcada mantém a data.
        if (input.Enabled && !wasActive) store.LoyaltyEndsAt = null;
        else if (!input.Enabled && wasActive) store.LoyaltyEndsAt = now;
        store.LoyaltyEnabled = input.Enabled;
        store.LoyaltyStampsRequired = input.StampsRequired;
        store.LoyaltyReward = reward;
        store.LoyaltyMinOrder = input.MinOrder;
        store.LoyaltyValidityDays = input.ValidityDays;
        await db.SaveChangesAsync(ct);
        return Result<Store>.Ok(store);
    }

    /// <summary>
    /// Encerra o programa. Com prazo, tudo continua valendo até o fim do último dia e os clientes veem o aviso;
    /// com 0 dias, encerra na hora. Os selos não são apagados: voltam a valer se a loja reativar.
    /// </summary>
    public async Task<Result<Store>> EndProgramAsync(Guid storeId, int noticeDays, CancellationToken ct = default)
    {
        if (noticeDays is < 0 or > Loyalty.MaxEndNoticeDays) return Result<Store>.Fail("Prazo inválido.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<Store>.Fail("Loja não encontrada.");
        var now = clock.GetUtcNow();
        if (!store.LoyaltyActiveAt(now)) return Result<Store>.Fail("A carteirinha já está encerrada.");
        if (noticeDays == 0)
        {
            store.LoyaltyEnabled = false;
            store.LoyaltyEndsAt = now;
        }
        else store.LoyaltyEndsAt = Loyalty.EndOfNotice(now, noticeDays);
        await db.SaveChangesAsync(ct);
        return Result<Store>.Ok(store);
    }

    /// <summary>Desiste do encerramento marcado (só enquanto o programa ainda vale).</summary>
    public async Task<Result<Store>> CancelEndAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<Store>.Fail("Loja não encontrada.");
        if (!store.LoyaltyActiveAt(clock.GetUtcNow())) return Result<Store>.Fail("A carteirinha já foi encerrada. Ative de novo para voltar.");
        store.LoyaltyEndsAt = null;
        await db.SaveChangesAsync(ct);
        return Result<Store>.Ok(store);
    }

    /// <summary>Números gerais para o lojista (sem dados pessoais).</summary>
    public async Task<LoyaltyStats> GetStatsAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct);
        var now = clock.GetUtcNow();
        var all = db.LoyaltyStamps.AsNoTracking().Where(s => s.StoreId == storeId);
        var participants = await all.Select(s => s.CustomerId).Distinct().CountAsync(ct);
        var active = await all.Where(s => s.RedeemedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
            .GroupBy(s => s.CustomerId).Select(g => g.Count()).ToListAsync(ct);
        var redeemed = await db.Orders.AsNoTracking()
            .CountAsync(o => o.StoreId == storeId && o.RewardRedeemed != null && o.Status != OrderStatus.Canceled, ct);
        var required = Math.Max(1, store?.LoyaltyStampsRequired ?? 10);
        return new LoyaltyStats(participants, active.Sum(), active.Count(c => c >= required), redeemed, active.Count);
    }

    private static async Task<string> NewCodeAsync(AppDbContext db, CancellationToken ct)
    {
        while (true)
        {
            var code = RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString();
            if (!await db.Customers.AnyAsync(c => c.Code == code, ct)) return code;
        }
    }

    private static string? Trim(string? value, int max)
    {
        var t = value?.Trim();
        return string.IsNullOrEmpty(t) ? null : t.Length > max ? t[..max] : t;
    }
}

/// <summary>Regras de selo/resgate usadas junto com os pedidos (mesmo DbContext, mesma transação).</summary>
internal static class LoyaltyRules
{
    public static IQueryable<LoyaltyStamp> ValidStamps(AppDbContext db, Guid storeId, Guid customerId, DateTimeOffset now) =>
        db.LoyaltyStamps.Where(s => s.StoreId == storeId && s.CustomerId == customerId
                                    && s.RedeemedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now));

    /// <summary>Reserva os selos mais antigos (os que vencem primeiro) para o prêmio do pedido.</summary>
    public static async Task<bool> RedeemAsync(AppDbContext db, Store store, Guid customerId, Order order, DateTimeOffset now, CancellationToken ct)
    {
        var stamps = await ValidStamps(db, store.Id, customerId, now)
            .OrderBy(s => s.ExpiresAt == null).ThenBy(s => s.ExpiresAt).ThenBy(s => s.EarnedAt)
            .Take(store.LoyaltyStampsRequired)
            .ToListAsync(ct);
        if (stamps.Count < store.LoyaltyStampsRequired) return false;
        foreach (var s in stamps)
        {
            s.RedeemedAt = now;
            s.RedeemedByOrderId = order.Id;
        }
        order.RewardRedeemed = store.LoyaltyReward;
        return true;
    }

    /// <summary>Pedido cancelado: os selos usados no prêmio voltam para o cliente.</summary>
    public static async Task ReleaseAsync(AppDbContext db, Order order, CancellationToken ct)
    {
        foreach (var s in await db.LoyaltyStamps.Where(s => s.RedeemedByOrderId == order.Id).ToListAsync(ct))
        {
            s.RedeemedAt = null;
            s.RedeemedByOrderId = null;
        }
    }

    /// <summary>Pedido concluído: ganha um selo (se a loja tem programa e o valor mínimo foi atingido).</summary>
    public static async Task AwardAsync(AppDbContext db, Store store, Order order, DateTimeOffset now, CancellationToken ct)
    {
        if (order.CustomerId is not { } customerId || !store.LoyaltyActiveAt(now)) return;
        if (order.Subtotal < store.LoyaltyMinOrder) return;
        if (await db.LoyaltyStamps.AnyAsync(s => s.OrderId == order.Id, ct)) return;
        db.LoyaltyStamps.Add(new LoyaltyStamp
        {
            StoreId = store.Id,
            CustomerId = customerId,
            OrderId = order.Id,
            EarnedAt = now,
            ExpiresAt = store.LoyaltyValidityDays > 0 ? now.AddDays(store.LoyaltyValidityDays) : null,
        });
    }

    /// <summary>Pedido saiu de "concluído": tira o selo, se ainda não foi usado num prêmio.</summary>
    public static async Task RevokeAsync(AppDbContext db, Order order, CancellationToken ct)
    {
        var stamp = await db.LoyaltyStamps.FirstOrDefaultAsync(s => s.OrderId == order.Id, ct);
        if (stamp is { RedeemedAt: null }) db.LoyaltyStamps.Remove(stamp);
    }
}
