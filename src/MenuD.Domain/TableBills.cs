namespace MenuD.Domain;

/// <summary>Conta aberta de uma mesa: os pedidos ainda não pagos, do mais antigo ao mais novo.</summary>
public sealed record TableBill(string Table, IReadOnlyList<Order> Orders)
{
    public decimal Total => Orders.Sum(o => o.Total);
    public DateTimeOffset OpenedAt => Orders[0].CreatedAt;
}

public static class TableBills
{
    /// <summary>Taxa de serviço sugerida ao cliente (opcional por lei, por isso fica fora do total do pedido).</summary>
    public const decimal ServiceRate = 0.10m;

    public static decimal Service(decimal total) => Math.Round(total * ServiceRate, 2, MidpointRounding.AwayFromZero);

    /// <summary>Valor por pessoa, arredondado para cima: a soma nunca fica menor que a conta.</summary>
    public static decimal PerPerson(decimal total, int people) => Math.Ceiling(total / Math.Max(1, people) * 100m) / 100m;

    /// <summary>"05", "5" e " 5 " são a mesma mesa. Texto (ex.: "Varanda") compara sem acento nem maiúsculas.</summary>
    public static string Key(string? table)
    {
        var text = (table ?? "").Trim();
        return text.Length > 0 && text.All(char.IsAsciiDigit) ? text.TrimStart('0') is { Length: > 0 } n ? n : "0" : TextSearch.Normalize(text);
    }

    /// <summary>Junta os pedidos por mesa, na ordem das mesas.</summary>
    public static List<TableBill> Group(IEnumerable<Order> orders) => orders
        .OrderBy(o => o.CreatedAt).ThenBy(o => o.Number)
        .GroupBy(o => Key(o.TableNumber))
        .Select(g => new TableBill(int.TryParse(g.Key, out _) ? g.Key : g.First().TableNumber!.Trim(), g.ToList()))
        .OrderBy(b => int.TryParse(b.Table, out var n) ? n : int.MaxValue).ThenBy(b => b.Table)
        .ToList();
}
