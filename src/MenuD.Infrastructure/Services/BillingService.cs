using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

public record OwnerContact(string Name, string Email, bool IsBlocked);

/// <summary>Uma loja na gestão de lojistas.</summary>
public record StoreAccount(Store Store, BillingStatus Status, decimal AmountDue, IReadOnlyList<OwnerContact> Owners, StoreSubscription? Card = null);

/// <summary>Mensalidade das lojas: vencimento, pagamento confirmado à mão, Pix e avisos por e-mail.</summary>
public class BillingService(IDbContextFactory<AppDbContext> dbFactory, IMailer mailer, EmailOptions emailOptions,
    TimeProvider clock, ILogger<BillingService> logger, MercadoPagoOptions? cardOptions = null)
{
    private readonly string siteUrl = emailOptions.SiteUrl.TrimEnd('/');

    public bool EmailEnabled => mailer.Enabled;
    public DateOnly Today => Billing.Today(clock.GetUtcNow());

    // ---------- Configurações da plataforma ----------

    public async Task<PlatformSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await SettingsAsync(db, ct);
    }

    private static async Task<PlatformSettings> SettingsAsync(AppDbContext db, CancellationToken ct) =>
        await db.PlatformSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new PlatformSettings();

    public async Task<Result<PlatformSettings>> SaveSettingsAsync(PlatformSettings input, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var name = Clean(input.PixName, 60);
        var city = Clean(input.PixCity, 60);
        string? key = null;
        if (Clean(input.PixKey, 100) is { } typed)
        {
            key = PixCode.NormalizeKey(typed);
            if (key is null) errors.Add("Chave Pix inválida. Se for celular, escreva com o DDD entre parênteses.");
            if (name is null || city is null) errors.Add("Informe o nome e a cidade de quem recebe o Pix.");
        }
        var whatsApp = Formatting.OnlyDigits(input.SupportWhatsApp);
        if (whatsApp.Length is 10 or 11) whatsApp = "55" + whatsApp;
        if (whatsApp.Length is > 0 and (< 12 or > 15)) errors.Add("O WhatsApp do suporte precisa de DDD + número.");
        if (errors.Count > 0) return Result<PlatformSettings>.Fail(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var settings = await db.PlatformSettings.FirstOrDefaultAsync(ct);
        if (settings is null) db.PlatformSettings.Add(settings = new PlatformSettings());
        settings.PixKey = key;
        settings.PixName = name;
        settings.PixCity = city;
        settings.SupportWhatsApp = whatsApp.Length == 0 ? null : whatsApp;
        await db.SaveChangesAsync(ct);
        return Result<PlatformSettings>.Ok(settings);
    }

    /// <summary>Pix copia e cola da próxima mensalidade. Null se a chave não foi cadastrada.</summary>
    public static string? PixFor(Store store, PlatformSettings settings) => settings.HasPix
        ? PixCode.Build(settings.PixKey!, settings.PixName!, settings.PixCity!, Billing.AmountDue(store), "MENUD" + store.Slug)
        : null;

    /// <summary>
    /// O Pix que esta loja pode pagar agora. Com o cartão funcionando, o Pix é só para o plano anual;
    /// sem o Mercado Pago configurado, vale para os dois. Com cartão ativo, nunca (pagaria duas vezes).
    /// </summary>
    public string? PixOffer(Store store, PlatformSettings settings, StoreSubscription? card) =>
        card is { Status: SubscriptionStatus.Active } || (cardOptions?.Enabled == true && store.BillingCycle == BillingCycle.Monthly)
            ? null : PixFor(store, settings);

    /// <summary>Conversa no WhatsApp da loja com a cobrança pronta.</summary>
    public string ChargeUrl(Store store, PlatformSettings settings, StoreSubscription? card = null)
    {
        var amount = Formatting.Money(Billing.AmountDue(store));
        var when = store.NextDueDate is not { } due ? ""
            : due < Today ? $", vencida em {Billing.DateText(due)}" : $", com vencimento em {Billing.DateText(due)}";
        var text = $"Olá! Aqui é do Menu-D. A mensalidade da {store.Name} é de {amount}{when}.";
        if (PixOffer(store, settings, card) is { } pix) text += $"\n\nPix copia e cola:\n{pix}";
        else text += $"\n\nPara pagar: {siteUrl}/painel/plano";
        return $"https://wa.me/{Formatting.OnlyDigits(store.WhatsAppNumber)}?text={Uri.EscapeDataString(text)}";
    }

    // ---------- Lojistas ----------

    public async Task<List<StoreAccount>> ListAccountsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var stores = await db.Stores.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
        var owners = await OwnersAsync(db, null, ct);
        var cards = await CardsAsync(db, null, ct);
        return stores.Select(s => Account(s, owners, cards)).ToList();
    }

    public async Task<StoreAccount?> GetAccountAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct);
        return store is null ? null : Account(store, await OwnersAsync(db, storeId, ct), await CardsAsync(db, storeId, ct));
    }

    private StoreAccount Account(Store store, ILookup<Guid, OwnerContact> owners, ILookup<Guid, StoreSubscription> cards) =>
        new(store, Billing.StatusOf(store, Today), Billing.AmountDue(store), owners[store.Id].ToList(), cards[store.Id].FirstOrDefault());

    /// <summary>Assinaturas no cartão (sem os links que ninguém concluiu), da mais nova à mais antiga.</summary>
    private static async Task<ILookup<Guid, StoreSubscription>> CardsAsync(AppDbContext db, Guid? storeId, CancellationToken ct) =>
        (await db.StoreSubscriptions.AsNoTracking()
            .Where(s => (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Paused) && (storeId == null || s.StoreId == storeId))
            .OrderByDescending(s => s.CreatedAt).ToListAsync(ct)).ToLookup(s => s.StoreId);

    private async Task<ILookup<Guid, OwnerContact>> OwnersAsync(AppDbContext db, Guid? storeId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var users = await db.Users.AsNoTracking()
            .Where(u => u.StoreId != null && (storeId == null || u.StoreId == storeId))
            // Garçom e cozinha não recebem cobrança.
            .Where(u => !db.UserRoles.Any(ur => ur.UserId == u.Id
                && db.Roles.Any(r => r.Id == ur.RoleId && (r.Name == Roles.Waiter || r.Name == Roles.Kitchen))))
            .OrderBy(u => u.FullName)
            .Select(u => new { u.StoreId, u.FullName, u.Email, u.LockoutEnd })
            .ToListAsync(ct);
        // MaxValue = bloqueado pelo admin. Trava curta por senha errada não tira ninguém dos avisos.
        return users.ToLookup(u => u.StoreId!.Value, u => new OwnerContact(u.FullName, u.Email ?? "", u.LockoutEnd > now.AddYears(1)));
    }

    public async Task<List<StorePayment>> ListPaymentsAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.StorePayments.AsNoTracking().Where(p => p.StoreId == storeId)
            .OrderByDescending(p => p.PaidAt).Take(50).ToListAsync(ct);
    }

    public async Task<List<BillingNotice>> ListNoticesAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.BillingNotices.AsNoTracking().Where(n => n.StoreId == storeId)
            .OrderByDescending(n => n.SentAt).Take(20).ToListAsync(ct);
    }

    // ---------- Vencimento e pagamento ----------

    /// <summary>Define o próximo vencimento. Null = loja sem cobrança.</summary>
    public async Task<Result<bool>> SetDueDateAsync(Guid storeId, DateOnly? due, CancellationToken ct = default)
    {
        if (due < Today) return Result<bool>.Fail("O vencimento não pode ser no passado.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<bool>.Fail("Loja não encontrada.");
        store.NextDueDate = due;
        await db.SaveChangesAsync(ct);
        return Result<bool>.Ok(true);
    }

    /// <summary>Confirma o pagamento e avança o vencimento. <paramref name="expectedDue"/> evita registrar duas vezes.</summary>
    public async Task<Result<StorePayment>> RecordPaymentAsync(Guid storeId, DateOnly? expectedDue, string recordedBy, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<StorePayment>.Fail("Loja não encontrada.");
        if (store.NextDueDate != expectedDue)
            return Result<StorePayment>.Fail("O vencimento desta loja já mudou. Confira antes de registrar de novo.");

        var payment = new StorePayment
        {
            StoreId = store.Id,
            PaidAt = clock.GetUtcNow(),
            Amount = Billing.AmountDue(store),
            Plan = store.Plan,
            BillingCycle = store.BillingCycle,
            PreviousDueDate = store.NextDueDate,
            NewDueDate = Billing.DueAfterPayment(store, Today),
            RecordedBy = recordedBy,
        };
        store.NextDueDate = payment.NewDueDate;
        store.Version = Guid.NewGuid();
        db.StorePayments.Add(payment);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<StorePayment>.Fail("A loja foi alterada ao mesmo tempo. Confira e tente de novo.");
        }

        // O pagamento já está salvo: falha no e-mail não pode desfazê-lo.
        await TrySendAsync(store, (await OwnersAsync(db, storeId, ct))[storeId], BillingEmails.Received(store, payment, siteUrl), ct);
        return Result<StorePayment>.Ok(payment);
    }

    /// <summary>Registra uma cobrança aprovada no cartão. Repetir a mesma não faz nada.</summary>
    internal async Task RecordCardPaymentAsync(Guid storeId, CardCharge charge, BillingCycle cycle, DateTimeOffset? nextChargeAt, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.StorePayments.AnyAsync(p => p.ExternalId == charge.PaymentId, ct)) return;
        var store = await db.Stores.FirstAsync(s => s.Id == storeId, ct);
        var payment = new StorePayment
        {
            StoreId = storeId,
            PaidAt = clock.GetUtcNow(),
            Amount = charge.Amount,
            Plan = store.Plan,
            BillingCycle = cycle,
            PreviousDueDate = store.NextDueDate,
            NewDueDate = Billing.DueAfterCharge(store.NextDueDate, cycle, Billing.Today(charge.At),
                nextChargeAt is { } next ? Billing.Today(next) : null),
            RecordedBy = "Cartão (Mercado Pago)",
            ExternalId = charge.PaymentId,
        };
        store.NextDueDate = payment.NewDueDate;
        store.BillingCycle = cycle;
        store.Version = Guid.NewGuid();
        db.StorePayments.Add(payment);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // A tela e a rotina conferiram juntas, ou a loja recebeu um pedido neste instante: a próxima conferência resolve.
            logger.LogInformation(ex, "Cobrança {PaymentId} não registrada agora.", charge.PaymentId);
            return;
        }
        await TrySendAsync(store, (await OwnersAsync(db, storeId, ct))[storeId], BillingEmails.Received(store, payment, siteUrl), ct);
    }

    /// <summary>Desfaz o último "Recebi" (clique errado): volta o vencimento anterior.</summary>
    public async Task<Result<bool>> UndoLastPaymentAsync(Guid storeId, Guid paymentId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        var last = await db.StorePayments.Where(p => p.StoreId == storeId).OrderByDescending(p => p.PaidAt).FirstOrDefaultAsync(ct);
        if (store is null || last is null || last.Id != paymentId) return Result<bool>.Fail("Só dá para desfazer o último pagamento.");
        if (last.ExternalId is not null) return Result<bool>.Fail("Pagamento no cartão não se desfaz aqui: faça o estorno no Mercado Pago.");
        if (store.NextDueDate != last.NewDueDate)
            return Result<bool>.Fail("O vencimento foi alterado depois deste pagamento. Ajuste a data à mão.");
        store.NextDueDate = last.PreviousDueDate;
        db.StorePayments.Remove(last);
        await db.SaveChangesAsync(ct);
        return Result<bool>.Ok(true);
    }

    // ---------- E-mails ----------

    /// <summary>Envia agora o aviso da situação atual (botão do admin). Retorna para quem foi.</summary>
    public async Task<Result<string>> SendNoticeAsync(Guid storeId, CancellationToken ct = default)
    {
        if (!mailer.Enabled) return Result<string>.Fail("O envio de e-mail ainda não foi configurado.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store?.NextDueDate is null) return Result<string>.Fail("Defina o vencimento antes de avisar.");
        var owners = (await OwnersAsync(db, storeId, ct))[storeId].ToList();
        if (owners.All(o => o.IsBlocked)) return Result<string>.Fail("Esta loja não tem nenhum acesso liberado para receber o e-mail.");
        var sentTo = await NotifyAsync(db, store, await SettingsAsync(db, ct), owners, ct);
        return sentTo is null
            ? Result<string>.Fail("Não foi possível enviar o e-mail. Faça o teste em Cobrança e suporte.")
            : Result<string>.Ok(sentTo);
    }

    /// <summary>Roda sozinho: envia os avisos que faltam (vence logo, atrasada, pausada), um de cada por vencimento.</summary>
    public async Task<int> SendDueNoticesAsync(CancellationToken ct = default)
    {
        if (!mailer.Enabled) return 0;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var limit = Today.AddDays(Billing.ReminderDays);
        var stores = await db.Stores.AsNoTracking()
            .Where(s => s.IsActive && s.NextDueDate != null && s.NextDueDate <= limit).ToListAsync(ct);
        if (stores.Count == 0) return 0;

        var settings = await SettingsAsync(db, ct);
        var owners = await OwnersAsync(db, null, ct);
        var count = 0;
        foreach (var store in stores)
        {
            var status = Billing.StatusOf(store, Today);
            if (await db.BillingNotices.AnyAsync(n => n.StoreId == store.Id && n.DueDate == store.NextDueDate && n.Kind == status, ct)) continue;
            if (await NotifyAsync(db, store, settings, owners[store.Id], ct) is not null) count++;
        }
        return count;
    }

    public async Task<Result<bool>> SendTestAsync(string to, CancellationToken ct = default)
    {
        if (!mailer.Enabled) return Result<bool>.Fail("O envio de e-mail ainda não foi configurado.");
        var content = BillingEmails.Test(siteUrl);
        try
        {
            await mailer.SendAsync([to], content.Subject, content.Text, content.Html, ct);
            return Result<bool>.Ok(true);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Falha no e-mail de teste.");
            return Result<bool>.Fail($"Não foi possível enviar: {ex.Message}");
        }
    }

    /// <summary>Envia o aviso e registra. Retorna os destinatários, ou null se não enviou.</summary>
    private async Task<string?> NotifyAsync(AppDbContext db, Store store, PlatformSettings settings, IEnumerable<OwnerContact> owners, CancellationToken ct)
    {
        var status = Billing.StatusOf(store, Today);
        var card = (await CardsAsync(db, store.Id, ct))[store.Id].FirstOrDefault();
        var sentTo = await TrySendAsync(store, owners, BillingEmails.Notice(store, status, PixOffer(store, settings, card), siteUrl, card), ct);
        if (sentTo is null) return null;
        db.BillingNotices.Add(new BillingNotice
        {
            StoreId = store.Id, DueDate = store.NextDueDate!.Value, Kind = status, SentAt = clock.GetUtcNow(), SentTo = Clean(sentTo, 500)!,
        });
        await db.SaveChangesAsync(ct);
        return sentTo;
    }

    private async Task<string?> TrySendAsync(Store store, IEnumerable<OwnerContact> owners, EmailContent content, CancellationToken ct)
    {
        if (!mailer.Enabled) return null;
        var to = owners.Where(o => !o.IsBlocked && o.Email.Length > 0).Select(o => o.Email).ToList();
        if (to.Count == 0) return null;
        try
        {
            await mailer.SendAsync(to, content.Subject, content.Text, content.Html, ct);
            return string.Join(", ", to);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Falha ao enviar e-mail de cobrança da loja {Slug}.", store.Slug);
            return null;
        }
    }

    private static string? Clean(string? text, int max)
    {
        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= max ? text : text[..max];
    }
}
