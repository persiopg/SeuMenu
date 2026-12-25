namespace MenuD.Domain;

/// <summary>"Trazer de volta": a loja abriu o WhatsApp para chamar um cliente sumido, ou marcou para não chamar mais.</summary>
public class CustomerReminder : Entity
{
    public Guid StoreId { get; set; }
    /// <summary>Telefone do cliente (ver <see cref="CustomerHabits.PhoneKey"/>).</summary>
    public string PhoneKey { get; set; } = "";
    public DateTimeOffset SentAt { get; set; }
    /// <summary>O cliente pediu para não receber mensagens: some da lista.</summary>
    public bool DoNotContact { get; set; }
}

/// <summary>"Peça também": o que sugerir na sacola, pelo que outros clientes pediram junto.</summary>
public static class Suggestions
{
    public const int Max = 3;

    /// <summary>
    /// Produtos do mais ao menos indicado: primeiro os que mais saíram junto com algo da sacola, depois os mais pedidos da loja.
    /// </summary>
    /// <param name="orders">Os produtos de cada pedido.</param>
    public static List<Guid> Rank(IEnumerable<IReadOnlyCollection<Guid>> orders, IReadOnlyCollection<Guid> cart)
    {
        var together = new Dictionary<Guid, int>();
        var total = new Dictionary<Guid, int>();
        foreach (var order in orders)
        {
            var hasCart = order.Any(cart.Contains);
            foreach (var id in order.Distinct().Where(id => !cart.Contains(id)))
            {
                total[id] = total.GetValueOrDefault(id) + 1;
                if (hasCart) together[id] = together.GetValueOrDefault(id) + 1;
            }
        }
        return total.OrderByDescending(p => together.GetValueOrDefault(p.Key)).ThenByDescending(p => p.Value).ThenBy(p => p.Key)
            .Select(p => p.Key).ToList();
    }

    /// <summary>Só o que dá para pedir agora e de outra categoria: quem já tem lanche recebe bebida, não outro lanche.</summary>
    public static List<Product> Pick(IEnumerable<Guid> ranked, IReadOnlyDictionary<Guid, Product> menu, IReadOnlyCollection<Product> cart) =>
        ranked.Select(menu.GetValueOrDefault).OfType<Product>()
            .Where(p => p.IsAvailable && cart.All(c => c.Id != p.Id && c.CategoryId != p.CategoryId))
            .Take(Max).ToList();
}
