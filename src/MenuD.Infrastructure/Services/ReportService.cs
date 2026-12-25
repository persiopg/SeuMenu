using MenuD.Domain;

namespace MenuD.Infrastructure.Services;

public record ProductSales(string Name, int Quantity, decimal Revenue);
public record DaySales(DateOnly Day, int Orders, decimal Revenue);
public record ChannelSales(string Channel, int Orders, decimal Revenue);
public record TableSales(string Table, int Orders, decimal Revenue, decimal AverageTicket);

/// <summary>Resumo de vendas de um período. Pedidos cancelados ficam de fora (só contados à parte).</summary>
public record SalesReport(
    DateOnly From, DateOnly To,
    int Orders, decimal Revenue, decimal AverageTicket, int Canceled, decimal Discounts, decimal DeliveryFees,
    IReadOnlyList<DaySales> ByDay,
    IReadOnlyList<int> OrdersByHour,
    IReadOnlyList<int> OrdersByWeekday,
    IReadOnlyList<ProductSales> TopProducts,
    IReadOnlyList<ChannelSales> Channels,
    IReadOnlyList<TableSales> Tables);

public class ReportService(OrderService orders)
{
    public const int MaxDays = 366;

    /// <param name="from">Primeiro dia (horário de Brasília).</param>
    /// <param name="to">Último dia, incluído.</param>
    public async Task<SalesReport> GetAsync(Guid storeId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        (from, to) = Limit(from, to);
        return Build(await OrdersAsync(storeId, from, to, ct), from, to);
    }

    /// <summary>Relatório com a análise do plano Completo.</summary>
    public async Task<(SalesReport Report, SalesDetails Details)> GetDetailedAsync(Guid storeId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        (from, to) = Limit(from, to);
        var list = await OrdersAsync(storeId, from, to, ct);
        var (beforeFrom, beforeTo) = SalesDetails.PreviousPeriod(from, to);
        return (Build(list, from, to), SalesDetails.Build(list, await GetAsync(storeId, beforeFrom, beforeTo, ct)));
    }

    public async Task<byte[]> GetCsvAsync(Guid storeId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        (from, to) = Limit(from, to);
        return SalesDetails.ToCsv(await OrdersAsync(storeId, from, to, ct));
    }

    private static (DateOnly, DateOnly) Limit(DateOnly from, DateOnly to)
    {
        if (to < from) (from, to) = (to, from);
        return (to.DayNumber - from.DayNumber >= MaxDays ? to.AddDays(-(MaxDays - 1)) : from, to);
    }

    private async Task<List<Order>> OrdersAsync(Guid storeId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3));
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3));
        return await orders.ListBetweenAsync(storeId, start.ToUniversalTime(), end.ToUniversalTime(), ct);
    }

    public static SalesReport Build(IReadOnlyCollection<Order> all, DateOnly from, DateOnly to)
    {
        var valid = all.Where(o => o.Status != OrderStatus.Canceled).ToList();
        var revenue = valid.Sum(o => o.Total);

        var byDay = new List<DaySales>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var day = valid.Where(o => Billing.Today(o.CreatedAt) == d).ToList();
            byDay.Add(new DaySales(d, day.Count, day.Sum(o => o.Total)));
        }

        var hours = new int[24];
        var weekdays = new int[7]; // segunda = 0
        foreach (var o in valid)
        {
            var local = Billing.BrazilTime(o.CreatedAt);
            hours[local.Hour]++;
            weekdays[((int)local.DayOfWeek + 6) % 7]++;
        }

        var top = valid.SelectMany(o => o.Items)
            .GroupBy(i => i.ProductName)
            .Select(g => new ProductSales(g.Key, g.Sum(i => i.Quantity), g.Sum(i => i.LineTotal)))
            .OrderByDescending(p => p.Quantity).ThenByDescending(p => p.Revenue)
            .Take(10).ToList();

        var channels = valid
            .GroupBy(o => o.Origin == OrderOrigin.Counter ? "Balcão (painel)" : o.Fulfillment switch
            {
                FulfillmentType.Delivery => "Entrega",
                FulfillmentType.Pickup => "Retirada",
                _ => "Mesa",
            })
            .Select(g => new ChannelSales(g.Key, g.Count(), g.Sum(o => o.Total)))
            .OrderByDescending(c => c.Revenue).ToList();

        // Comparativo das mesas: quais os clientes mais escolhem (pedidos na mesa, pelo QR ou lançados no painel).
        var tables = valid
            .Where(o => o.Fulfillment == FulfillmentType.DineIn && !string.IsNullOrWhiteSpace(o.TableNumber))
            .GroupBy(o => o.TableNumber!.Trim().ToUpperInvariant())
            .Select(g => new TableSales(g.First().TableNumber!.Trim(), g.Count(), g.Sum(o => o.Total), Math.Round(g.Sum(o => o.Total) / g.Count(), 2)))
            .OrderByDescending(t => t.Orders).ThenByDescending(t => t.Revenue)
            .ToList();

        return new SalesReport(from, to, valid.Count, revenue, valid.Count == 0 ? 0 : Math.Round(revenue / valid.Count, 2),
            all.Count - valid.Count, valid.Sum(o => o.Discount), valid.Sum(o => o.DeliveryFee),
            byDay, hours, weekdays, top, channels, tables);
    }
}
