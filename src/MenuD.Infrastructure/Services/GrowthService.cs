using Microsoft.EntityFrameworkCore;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

/// <param name="CalledAt">Última vez que a loja chamou, se ele ainda não voltou desde então.</param>
public record MissingCustomer(CustomerSummary Customer, int DaysAway, DateTimeOffset? CalledAt);

/// <summary>O que as mensagens trouxeram: pedidos feitos até 30 dias depois de a loja chamar.</summary>
public record WinBackResult(int Called, int Returned, decimal Revenue);

/// <summary>Funções do plano Completo para vender mais: trazer clientes de volta e sugerir produtos na sacola.</summary>
public class GrowthService(IDbContextFactory<AppDbContext> dbFactory, CustomerHistoryService history, TimeProvider? timeProvider = null)
{
    /// <summary>Depois de chamar, espera este prazo para o cliente voltar à lista e para contar os pedidos dele.</summary>
    public const int WaitDays = 30;
    /// <summary>Período do resultado e dos pedidos usados nas sugestões.</summary>
    public const int PeriodDays = 90;
    private const int OrdersConsidered = 500;

    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    /// <summary>Clientes sem pedir há pelo menos <paramref name="days"/> dias; quem mais gastou vem primeiro.</summary>
    public async Task<List<MissingCustomer>> ListMissingAsync(Guid storeId, int days, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var today = Billing.Today(now);
        var customers = await history.ListAsync(storeId, ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var reminders = (await db.CustomerReminders.AsNoTracking().Where(r => r.StoreId == storeId).ToListAsync(ct)).ToLookup(r => r.PhoneKey);
        return customers
            .Select(c => new MissingCustomer(c, today.DayNumber - Billing.Today(c.LastOrderAt).DayNumber,
                reminders[c.PhoneKey].Where(r => !r.DoNotContact && r.SentAt > c.LastOrderAt && r.SentAt > now.AddDays(-WaitDays))
                    .Select(r => (DateTimeOffset?)r.SentAt).Max()))
            .Where(m => m.DaysAway >= days && !reminders[m.Customer.PhoneKey].Any(r => r.DoNotContact)
                && WhatsAppMessageBuilder.ChatUrl(m.Customer.PhoneKey, "") is not null)
            .OrderByDescending(m => m.Customer.Spent).ToList();
    }

    public Task MarkCalledAsync(Guid storeId, string phoneKey, CancellationToken ct = default) => AddAsync(storeId, phoneKey, false, ct);

    /// <summary>O cliente não quer receber mensagens: sai da lista até a loja desfazer.</summary>
    public Task StopContactAsync(Guid storeId, string phoneKey, CancellationToken ct = default) => AddAsync(storeId, phoneKey, true, ct);

    public async Task AllowContactAsync(Guid storeId, string phoneKey, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.CustomerReminders.RemoveRange(await db.CustomerReminders
            .Where(r => r.StoreId == storeId && r.PhoneKey == phoneKey && r.DoNotContact).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Quem a loja marcou para não chamar.</summary>
    public async Task<List<CustomerSummary>> ListStoppedAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var keys = await db.CustomerReminders.Where(r => r.StoreId == storeId && r.DoNotContact).Select(r => r.PhoneKey).Distinct().ToListAsync(ct);
        return keys.Count == 0 ? [] : (await history.ListAsync(storeId, ct)).Where(c => keys.Contains(c.PhoneKey)).ToList();
    }

    public async Task<WinBackResult> GetResultAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var since = clock.GetUtcNow().AddDays(-PeriodDays);
        var calls = (await db.CustomerReminders.AsNoTracking()
            .Where(r => r.StoreId == storeId && !r.DoNotContact && r.SentAt >= since).ToListAsync(ct)).ToLookup(r => r.PhoneKey);
        if (calls.Count == 0) return new WinBackResult(0, 0, 0m);
        var keys = calls.Select(c => c.Key).ToList();
        var orders = await db.Orders.AsNoTracking()
            .Where(o => o.StoreId == storeId && o.CreatedAt >= since && o.Status != OrderStatus.Canceled && o.PhoneKey != null && keys.Contains(o.PhoneKey))
            .Select(o => new { Key = o.PhoneKey!, o.CreatedAt, o.Total }).ToListAsync(ct);
        // Cada pedido conta uma vez, mesmo que a loja tenha chamado o cliente duas vezes.
        var back = orders.Where(o => calls[o.Key].Any(r => o.CreatedAt > r.SentAt && o.CreatedAt <= r.SentAt.AddDays(WaitDays))).ToList();
        return new WinBackResult(calls.Count, back.Select(o => o.Key).Distinct().Count(), back.Sum(o => o.Total));
    }

    /// <summary>Produtos para sugerir com o que está na sacola, do mais ao menos indicado (ver <see cref="Suggestions"/>).</summary>
    public async Task<List<Guid>> RankSuggestionsAsync(Guid storeId, IReadOnlyCollection<Guid> cart, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var since = clock.GetUtcNow().AddDays(-PeriodDays);
        var recent = db.Orders.Where(o => o.StoreId == storeId && o.CreatedAt >= since && o.Status != OrderStatus.Canceled)
            .OrderByDescending(o => o.Number).Take(OrdersConsidered).Select(o => o.Id);
        var rows = await db.OrderItems.AsNoTracking().Where(i => recent.Contains(i.OrderId))
            .Select(i => new { i.OrderId, i.ProductId }).ToListAsync(ct);
        return Suggestions.Rank(rows.GroupBy(r => r.OrderId, r => r.ProductId).Select(g => g.ToList()), cart);
    }

    private async Task AddAsync(Guid storeId, string phoneKey, bool stop, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.CustomerReminders.Add(new CustomerReminder { StoreId = storeId, PhoneKey = phoneKey, SentAt = clock.GetUtcNow(), DoNotContact = stop });
        await db.SaveChangesAsync(ct);
    }
}
