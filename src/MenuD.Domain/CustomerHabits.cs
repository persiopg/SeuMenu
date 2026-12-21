namespace MenuD.Domain;

/// <summary>De onde veio a sugestão de "o de sempre".</summary>
public enum UsualKind
{
    /// <summary>O mesmo pedido, igualzinho, feito mais de uma vez.</summary>
    SameOrder,
    /// <summary>O pedido varia, mas estes itens aparecem em pelo menos metade das vezes.</summary>
    FrequentItems,
}

/// <param name="Times">Quantas vezes pediu (no caso de itens frequentes, a do item mais pedido).</param>
/// <param name="OutOf">De quantos pedidos analisados.</param>
public sealed record UsualOrder(UsualKind Kind, IReadOnlyList<OrderItem> Items, int Times, int OutOf);

/// <summary>Reconhece o cliente pelo telefone e descobre "o de sempre" pelos pedidos anteriores.</summary>
public static class CustomerHabits
{
    /// <summary>Quantos pedidos recentes contam: o gosto muda com o tempo.</summary>
    public const int OrdersConsidered = 30;

    /// <summary>"(11) 99999-9999" e "+55 11 99999-9999" → "11999999999". Null se não parecer um telefone com DDD.</summary>
    public static string? PhoneKey(string? phone)
    {
        var digits = Formatting.OnlyDigits(phone).TrimStart('0');
        if (digits.Length is 12 or 13 && digits.StartsWith("55")) digits = digits[2..];
        return digits.Length is >= 10 and <= 15 ? digits : null;
    }

    /// <summary>O de sempre. Null se ainda não há repetição que justifique.</summary>
    /// <param name="orders">Pedidos do cliente, do mais novo para o mais antigo.</param>
    public static UsualOrder? Usual(IReadOnlyList<Order> orders)
    {
        var considered = orders.Where(o => o.Status != OrderStatus.Canceled && o.Items.Count > 0).Take(OrdersConsidered).ToList();
        if (considered.Count < 2) return null;

        // GroupBy mantém a ordem de chegada: no empate, ganha o pedido mais recente.
        var same = considered.GroupBy(OrderSignature).OrderByDescending(g => g.Count()).First();
        if (same.Count() >= 2) return new UsualOrder(UsualKind.SameOrder, same.First().Items, same.Count(), considered.Count);

        var frequent = considered
            .SelectMany(o => o.Items.DistinctBy(ItemSignature))
            .GroupBy(ItemSignature)
            .Where(g => g.Count() >= 2 && g.Count() * 2 >= considered.Count)
            .OrderByDescending(g => g.Count())
            .ToList();
        return frequent.Count == 0 ? null
            : new UsualOrder(UsualKind.FrequentItems, frequent.Select(g => g.First()).ToList(), frequent[0].Count(), considered.Count);
    }

    private static string OrderSignature(Order o) =>
        string.Join('\n', o.Items.GroupBy(ItemSignature).Select(g => $"{g.Sum(i => i.Quantity)}|{g.Key}").Order(StringComparer.Ordinal));

    /// <summary>O mesmo item com as mesmas opções, sem contar a quantidade nem o preço (que muda com o tempo).</summary>
    private static string ItemSignature(OrderItem i) => string.Join('|',
        i.ProductId, i.SecondFlavorId, TextSearch.Normalize(i.SizeName), TextSearch.Normalize(i.Notes),
        string.Join(',', i.Addons.Select(a => $"{a.Quantity}x{TextSearch.Normalize(a.Name)}").Order(StringComparer.Ordinal)),
        string.Join(',', i.RemovedIngredients.Select(TextSearch.Normalize).Order(StringComparer.Ordinal)));
}
