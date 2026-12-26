using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

/// <summary>
/// Mensalidade no cartão. Não depende de aviso do Mercado Pago: consulta quando o lojista abre "Meu plano"
/// e de tempos em tempos, então um aviso perdido nunca deixa uma loja paga sem crédito.
/// </summary>
public class SubscriptionService(IDbContextFactory<AppDbContext> dbFactory, ICardGateway gateway, BillingService billing,
    EmailOptions emailOptions, TimeProvider clock, ILogger<SubscriptionService> logger)
{
    private const string Unavailable = "Não conseguimos falar com o Mercado Pago agora. Tente de novo em alguns minutos.";

    public bool Enabled => gateway.Enabled;

    /// <summary>A assinatura atual (a mais nova que não foi cancelada).</summary>
    public async Task<StoreSubscription?> GetCurrentAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await Open(db, storeId).AsNoTracking().FirstOrDefaultAsync(ct);
    }

    private static IQueryable<StoreSubscription> Open(AppDbContext db, Guid storeId) => db.StoreSubscriptions
        .Where(s => s.StoreId == storeId && s.Status != SubscriptionStatus.Canceled)
        .OrderByDescending(s => s.CreatedAt);

    /// <summary>
    /// Começa a assinatura e devolve a página do Mercado Pago onde o cartão é cadastrado. Durante o teste (ou com o mês
    /// já pago), a primeira cobrança fica para o vencimento; vencida, cobra na hora.
    /// </summary>
    public async Task<Result<string>> StartAsync(Guid storeId, BillingCycle cycle, string payerEmail, CancellationToken ct = default)
    {
        if (!Enabled) return Result<string>.Fail("O pagamento com cartão ainda não está disponível.");
        if (!Enum.IsDefined(cycle)) return Result<string>.Fail("Escolha mensal ou anual.");
        payerEmail = (payerEmail ?? "").Trim();
        if (payerEmail.Length > 256 || !MailAddress.TryCreate(payerEmail, out var address) || address.Address != payerEmail)
            return Result<string>.Fail("Informe um e-mail válido.");

        if (!await SyncAsync(storeId, ct)) return Result<string>.Fail(Unavailable);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<string>.Fail("Loja não encontrada.");

        var amount = Billing.AmountFor(store.Plan, cycle);
        var today = billing.Today;
        var firstCharge = store.NextDueDate > today ? store.NextDueDate : null;
        var open = await Open(db, storeId).ToListAsync(ct);
        // Só troca um cartão ativo se ele foi recusado: a primeira cobrança pode estar sendo processada agora.
        if (open.Any(s => s.Status == SubscriptionStatus.Active && !s.ChargeDeclined))
            return Result<string>.Fail("Você já tem um cartão cadastrado. Para mudar a forma de pagar, cancele a assinatura atual primeiro.");

        // Voltou sem terminar: aproveita o mesmo link, se nada mudou.
        if (open is [{ Status: SubscriptionStatus.Pending } same] && same.Cycle == cycle && same.Amount == amount
            && same.FirstChargeOn == firstCharge && same.PayerEmail == payerEmail)
            return Result<string>.Ok(same.CheckoutUrl);

        try
        {
            foreach (var old in open)
            {
                await gateway.CancelAsync(old.ExternalId, ct);
                old.Status = SubscriptionStatus.Canceled;
                await db.SaveChangesAsync(ct);
            }

            var subscription = new StoreSubscription
            {
                StoreId = storeId, Cycle = cycle, Amount = amount, PayerEmail = payerEmail, FirstChargeOn = firstCharge, CreatedAt = clock.GetUtcNow(),
            };
            var created = await gateway.CreateAsync(new NewCardSubscription(
                $"Menu-D {Plans.Get(store.Plan).Name} {(cycle == BillingCycle.Yearly ? "anual" : "mensal")}",
                subscription.Id.ToString("N"), payerEmail, cycle, amount,
                // 9h em Brasília do dia do vencimento.
                firstCharge is { } day ? new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero) : null,
                emailOptions.SiteUrl.TrimEnd('/') + "/painel/plano?cartao=1"), ct);
            if (!Uri.TryCreate(created.CheckoutUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw new CardGatewayException("Assinatura criada sem o link de pagamento.");

            subscription.ExternalId = created.Id;
            subscription.CheckoutUrl = created.CheckoutUrl!;
            db.StoreSubscriptions.Add(subscription);
            store.Version = Guid.NewGuid(); // dois cliques ao mesmo tempo: só um link vale
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                await gateway.CancelAsync(created.Id, ct);
                return Result<string>.Fail("A loja foi alterada ao mesmo tempo. Tente de novo.");
            }
            return Result<string>.Ok(subscription.CheckoutUrl);
        }
        catch (CardGatewayException ex)
        {
            logger.LogError(ex, "Falha ao iniciar a assinatura da loja {StoreId}.", storeId);
            return Result<string>.Fail(Unavailable);
        }
    }

    /// <summary>Para de cobrar o cartão. O que já foi pago continua valendo até o vencimento.</summary>
    public async Task<Result<bool>> CancelAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        try
        {
            foreach (var subscription in await Open(db, storeId).ToListAsync(ct))
            {
                if ((await gateway.GetAsync(subscription.ExternalId, ct)).Status != SubscriptionStatus.Canceled)
                    await gateway.CancelAsync(subscription.ExternalId, ct);
                // Uma cobrança pode ter entrado instantes antes: registra, para não sumir com o dinheiro do lojista.
                await RecordChargesAsync(subscription, null, ct);
                subscription.Status = SubscriptionStatus.Canceled;
                await db.SaveChangesAsync(ct);
            }
            return Result<bool>.Ok(true);
        }
        catch (CardGatewayException ex)
        {
            logger.LogError(ex, "Falha ao cancelar a assinatura da loja {StoreId}.", storeId);
            return Result<bool>.Fail("Não conseguimos cancelar agora. O cartão continua ativo: tente de novo em alguns minutos.");
        }
    }

    /// <summary>Pagar o ano por Pix: vale a partir da escolha, e a confirmação é manual.</summary>
    public async Task<Result<bool>> ChooseYearlyPixAsync(Guid storeId, CancellationToken ct = default)
    {
        if (Enabled)
        {
            if (!await SyncAsync(storeId, ct)) return Result<bool>.Fail(Unavailable);
            var current = await GetCurrentAsync(storeId, ct);
            if (current is { Status: SubscriptionStatus.Active }) return Result<bool>.Fail("Cancele a assinatura do cartão antes de pagar por Pix.");
            // Fecha o link aberto: sem isso daria para pagar duas vezes.
            if (current is not null && await CancelAsync(storeId, ct) is { Succeeded: false } failed) return failed;
        }
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<bool>.Fail("Loja não encontrada.");
        store.BillingCycle = BillingCycle.Yearly;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<bool>.Fail("A loja foi alterada ao mesmo tempo. Tente de novo.");
        }
        return Result<bool>.Ok(true);
    }

    /// <summary>Atualiza a loja com o que está no Mercado Pago. False = não deu para consultar.</summary>
    public async Task<bool> SyncAsync(Guid storeId, CancellationToken ct = default)
    {
        if (!Enabled) return true;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        try
        {
            foreach (var subscription in await Open(db, storeId).ToListAsync(ct)) await SyncOneAsync(db, subscription, ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false; // a loja recebeu um pedido neste instante: a próxima conferência resolve
        }
        catch (CardGatewayException ex)
        {
            logger.LogWarning(ex, "Não foi possível consultar a assinatura da loja {StoreId}.", storeId);
            return false;
        }
    }

    /// <summary>Roda sozinho: confere todas as assinaturas abertas.</summary>
    public async Task SyncAllAsync(CancellationToken ct = default)
    {
        if (!Enabled) return;
        List<Guid> stores;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            stores = await db.StoreSubscriptions.Where(s => s.Status != SubscriptionStatus.Canceled).Select(s => s.StoreId).Distinct().ToListAsync(ct);
        foreach (var id in stores)
        {
            try
            {
                await SyncAsync(id, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Falha ao conferir a assinatura da loja {StoreId}.", id); // uma loja não trava as outras
            }
        }
    }

    private async Task SyncOneAsync(AppDbContext db, StoreSubscription subscription, CancellationToken ct)
    {
        var remote = await gateway.GetAsync(subscription.ExternalId, ct);
        if (remote.Status == SubscriptionStatus.Active)
        {
            var store = await db.Stores.FirstAsync(s => s.Id == subscription.StoreId, ct);
            store.BillingCycle = subscription.Cycle;
            // O admin trocou o plano: as próximas cobranças seguem o valor novo.
            var expected = Billing.AmountFor(store.Plan, subscription.Cycle);
            if (remote.Amount != expected) await gateway.ChangeAmountAsync(subscription.ExternalId, expected, ct);
            subscription.Amount = expected;
            await db.SaveChangesAsync(ct); // antes das cobranças: elas também mexem na loja
        }
        if (remote.Status != SubscriptionStatus.Pending) await RecordChargesAsync(subscription, remote.NextChargeAt, ct);
        subscription.Status = remote.Status;
        await db.SaveChangesAsync(ct);
    }

    private async Task RecordChargesAsync(StoreSubscription subscription, DateTimeOffset? nextChargeAt, CancellationToken ct)
    {
        var charges = await gateway.ListChargesAsync(subscription.ExternalId, ct);
        foreach (var charge in charges.Where(c => c.Approved && c.PaymentId is not null))
            await billing.RecordCardPaymentAsync(subscription.StoreId, charge, subscription.Cycle, nextChargeAt, ct);
        subscription.ChargeDeclined = charges.LastOrDefault(c => c.Approved || c.Declined) is { Declined: true };
    }
}
