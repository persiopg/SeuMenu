using System.Globalization;
using System.Text;
using MenuD.Domain;

namespace MenuD.Infrastructure.Services;

/// <summary>Análise do plano Completo, além do relatório que todos têm.</summary>
/// <param name="Previous">O mesmo relatório no período anterior, para comparar.</param>
/// <param name="SuggestedRevenue">Vendido pelos produtos que o cliente adicionou pelo "Peça também".</param>
public record SalesDetails(SalesReport Previous, IReadOnlyList<ChannelSales> Payments, IReadOnlyList<ChannelSales> Attendants,
    int SuggestedItems, decimal SuggestedRevenue)
{
    public static SalesDetails Build(IEnumerable<Order> orders, SalesReport previous)
    {
        var valid = orders.Where(o => o.Status != OrderStatus.Canceled).ToList();
        var suggested = valid.SelectMany(o => o.Items).Where(i => i.FromSuggestion).ToList();
        return new SalesDetails(previous,
            Group(valid, o => PaymentText(o.PaymentMethod)),
            Group(valid.Where(o => o.Origin == OrderOrigin.Counter), o => o.CreatedBy ?? "Sem registro"),
            suggested.Sum(i => i.Quantity), suggested.Sum(i => i.LineTotal));
    }

    /// <summary>Período para comparar: o mês anterior (até o mesmo dia) ou a mesma quantidade de dias logo antes.</summary>
    public static (DateOnly From, DateOnly To) PreviousPeriod(DateOnly from, DateOnly to)
    {
        if (from.Day != 1 || to >= from.AddMonths(1)) return (from.AddDays(from.DayNumber - to.DayNumber - 1), from.AddDays(-1));
        var wholeMonth = to == from.AddMonths(1).AddDays(-1);
        return (from.AddMonths(-1), wholeMonth ? from.AddDays(-1) : to.AddMonths(-1));
    }

    /// <summary>Variação em porcentagem. Null quando não havia nada antes.</summary>
    public static int? Change(decimal now, decimal before) =>
        before == 0 ? null : (int)Math.Round((now - before) / before * 100m, MidpointRounding.AwayFromZero);

    /// <summary>Planilha (CSV) que o Excel em português abre direto: ponto e vírgula e vírgula nos centavos.</summary>
    public static byte[] ToCsv(IEnumerable<Order> orders)
    {
        var text = new StringBuilder("Pedido;Data;Hora;Forma;Mesa;Cliente;Itens;Produtos;Entrega;Desconto;Total;Pagamento;Situação;Lançado por\r\n");
        foreach (var o in orders.OrderBy(o => o.Number))
        {
            var local = Billing.BrazilTime(o.CreatedAt);
            text.AppendJoin(';', new[]
            {
                o.Number.ToString(CultureInfo.InvariantCulture), local.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), local.ToString("HH:mm", CultureInfo.InvariantCulture),
                o.Fulfillment switch { FulfillmentType.Delivery => "Entrega", FulfillmentType.Pickup => "Retirada", _ => "Mesa" },
                Cell(o.TableNumber), Cell(o.CustomerName), Cell(string.Join(", ", o.Items.Select(i => $"{i.Quantity}x {i.Title}"))),
                Number(o.Subtotal), Number(o.DeliveryFee), Number(o.Discount), Number(o.Total),
                Cell(PaymentText(o.PaymentMethod)), OrderFlow.Label(o.Status), Cell(o.CreatedBy ?? (o.Origin == OrderOrigin.Online ? "Cardápio online" : "")),
            }).Append("\r\n");
        }
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static string Number(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>Texto digitado por clientes: entre aspas, e sem deixar a planilha tratar como fórmula.</summary>
    private static string Cell(string? value)
    {
        var text = value ?? "";
        if (text.TrimStart() is { Length: > 0 } t && t[0] is '=' or '+' or '-' or '@') text = "'" + text;
        return $"\"{text.Replace("\"", "\"\"")}\"";
    }

    private static string PaymentText(PaymentMethods method) =>
        method == PaymentMethods.None ? "Não informado" : Formatting.PaymentLabel(method);

    private static List<ChannelSales> Group(IEnumerable<Order> orders, Func<Order, string> key) =>
        orders.GroupBy(key).Select(g => new ChannelSales(g.Key, g.Count(), g.Sum(o => o.Total))).OrderByDescending(c => c.Revenue).ToList();
}
