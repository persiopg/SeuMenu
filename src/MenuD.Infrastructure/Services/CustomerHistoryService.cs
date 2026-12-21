using Microsoft.EntityFrameworkCore;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

/// <summary>Um cliente da loja (telefone), com o resumo dos pedidos não cancelados.</summary>
public record CustomerSummary(string PhoneKey, string Name, int Orders, decimal Spent, DateTimeOffset LastOrderAt);

/// <param name="Orders">Pedidos recentes, do mais novo para o mais antigo (sem os cancelados).</param>
/// <param name="Address">Último endereço de entrega usado.</param>
public record CustomerHistory(CustomerSummary Summary, IReadOnlyList<Order> Orders, DeliveryAddress? Address, UsualOrder? Usual);

/// <summary>
/// Histórico do cliente no painel. O cliente é reconhecido pelo telefone e só dentro da própria loja:
/// uma loja nunca vê pedidos feitos em outra. Não usar no cardápio público (qualquer um digitaria o telefone de outra pessoa).
/// </summary>
public class CustomerHistoryService(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<CustomerSummary>> ListAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var orders = Valid(db, storeId);
        var totals = await orders.GroupBy(o => o.PhoneKey!)
            .Select(g => new { Key = g.Key, Count = g.Count(), Spent = g.Sum(o => o.Total), Last = g.Max(o => o.CreatedAt), Number = g.Max(o => o.Number) })
            .ToListAsync(ct);
        // O nome é o do pedido mais recente.
        var names = await orders
            .Where(o => !orders.Any(x => x.PhoneKey == o.PhoneKey && x.Number > o.Number))
            .Select(o => new { o.Number, o.CustomerName }).ToDictionaryAsync(o => o.Number, o => o.CustomerName, ct);
        return totals.OrderByDescending(t => t.Last)
            .Select(t => new CustomerSummary(t.Key, names.GetValueOrDefault(t.Number, ""), t.Count, t.Spent, t.Last))
            .ToList();
    }

    public async Task<CustomerHistory?> GetAsync(Guid storeId, string? phone, CancellationToken ct = default)
    {
        if (CustomerHabits.PhoneKey(phone) is not { } key) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var mine = Valid(db, storeId).Where(o => o.PhoneKey == key);
        var recent = await mine.OrderByDescending(o => o.Number).Take(CustomerHabits.OrdersConsidered)
            .Include(o => o.Items).ThenInclude(i => i.Addons)
            .AsSplitQuery().ToListAsync(ct);
        if (recent.Count == 0) return null;
        var summary = new CustomerSummary(key, recent[0].CustomerName, await mine.CountAsync(ct), await mine.SumAsync(o => o.Total, ct), recent[0].CreatedAt);
        return new CustomerHistory(summary, recent, recent.FirstOrDefault(o => o.Address is not null)?.Address, CustomerHabits.Usual(recent));
    }

    /// <summary>Filtra por nome (sem acento) ou por parte do telefone.</summary>
    public static IEnumerable<CustomerSummary> Search(IEnumerable<CustomerSummary> customers, string? term)
    {
        var text = TextSearch.Normalize(term);
        if (text.Length == 0) return customers;
        var digits = Formatting.OnlyDigits(term);
        // Só é telefone se não tiver letras ("Ana 2" continua sendo nome).
        if (digits.Length > 0 && !text.Any(char.IsLetter))
        {
            var key = CustomerHabits.PhoneKey(term) ?? digits;
            return customers.Where(c => c.PhoneKey.Contains(key));
        }
        return customers.Where(c => TextSearch.Normalize(c.Name).Contains(text));
    }

    private static IQueryable<Order> Valid(AppDbContext db, Guid storeId) =>
        db.Orders.AsNoTracking().Where(o => o.StoreId == storeId && o.PhoneKey != null && o.Status != OrderStatus.Canceled);
}
