using SeuMenu.Domain;
using SeuMenu.Infrastructure.Services;

namespace SeuMenu.Web.Components.Pages.Storefront;

/// <summary>Item do carrinho no navegador (com referência ao produto para exibir nome/preço).</summary>
public class CartItem
{
    public Guid Key { get; init; } = Guid.NewGuid();
    public required Product Product { get; init; }
    public int Quantity { get; set; } = 1;
    public Dictionary<Guid, int> Addons { get; init; } = [];
    public HashSet<Guid> RemovedIngredientIds { get; init; } = [];
    public string? Notes { get; set; }

    public decimal UnitTotal => Product.Price + Addons.Sum(a =>
        (Product.Addons.FirstOrDefault(x => x.Id == a.Key)?.Price ?? 0m) * a.Value);

    public decimal LineTotal => UnitTotal * Quantity;

    public IEnumerable<string> Describe()
    {
        foreach (var (id, qty) in Addons.Where(a => a.Value > 0))
            if (Product.Addons.FirstOrDefault(a => a.Id == id) is { } addon)
                yield return $"+ {qty}x {addon.Name}";
        foreach (var id in RemovedIngredientIds)
            if (Product.Ingredients.FirstOrDefault(i => i.Id == id) is { } ing)
                yield return $"sem {ing.Name}";
        if (!string.IsNullOrWhiteSpace(Notes))
            yield return $"Obs.: {Notes}";
    }

    public CartLine ToLine() => new()
    {
        ProductId = Product.Id,
        Quantity = Quantity,
        Notes = Notes,
        RemovedIngredientIds = RemovedIngredientIds.ToList(),
        Addons = Addons.Where(a => a.Value > 0).ToDictionary(),
    };

    /// <summary>Reconstrói a partir do localStorage; descarta o que não existe mais no cardápio.</summary>
    public static CartItem? FromLine(CartLine line, IReadOnlyDictionary<Guid, Product> products)
    {
        if (!products.TryGetValue(line.ProductId, out var product) || !product.IsAvailable) return null;
        return new CartItem
        {
            Product = product,
            Quantity = Math.Clamp(line.Quantity, 1, OrderService.MaxQuantityPerLine),
            Notes = line.Notes,
            Addons = line.Addons
                .Where(a => product.Addons.Any(x => x.Id == a.Key && a.Value > 0 && a.Value <= x.MaxQuantity))
                .ToDictionary(),
            RemovedIngredientIds = line.RemovedIngredientIds.Where(id => product.Ingredients.Any(i => i.Id == id)).ToHashSet(),
        };
    }
}

/// <summary>Dados do cliente lembrados no navegador para o próximo pedido.</summary>
public class SavedCustomer
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public DeliveryAddress Address { get; set; } = new();
}
