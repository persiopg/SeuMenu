using MenuD.Domain;
using MenuD.Infrastructure.Services;

namespace MenuD.Web.Components.Pages.Storefront;

/// <summary>Item do carrinho no navegador (com referência ao produto para exibir nome/preço).</summary>
public class CartItem
{
    public Guid Key { get; init; } = Guid.NewGuid();
    public required Product Product { get; init; }
    public int Quantity { get; set; } = 1;
    public Dictionary<Guid, int> Addons { get; init; } = [];
    public HashSet<Guid> RemovedIngredientIds { get; init; } = [];
    public string? Notes { get; set; }
    /// <summary>Veio do "Peça também" da sacola.</summary>
    public bool FromSuggestion { get; init; }
    /// <summary>Tamanho escolhido (obrigatório se o produto tem tamanhos).</summary>
    public ProductSize? Size { get; set; }
    /// <summary>Meio a meio: o segundo sabor.</summary>
    public Product? SecondFlavor { get; set; }

    /// <summary>Pode ir para a sacola? (com tamanhos, precisa escolher um)</summary>
    public bool IsComplete => !Product.HasSizes || Size is not null;

    /// <summary>Preço da unidade sem adicionais (tamanho e meio a meio já aplicados). É só para mostrar: o servidor recalcula.</summary>
    public decimal BasePrice
    {
        get
        {
            var price = Size?.Price ?? Product.MinPrice;
            if (SecondFlavor?.PriceForSize(Size?.Name) is { } second)
                price = Category.HalfPrice(price, second, Product.Category?.HalfPricing ?? HalfPricing.Highest);
            return price;
        }
    }

    public decimal UnitTotal => BasePrice + Addons.Sum(a =>
        (Product.Addons.FirstOrDefault(x => x.Id == a.Key)?.Price ?? 0m) * a.Value);

    public decimal LineTotal => UnitTotal * Quantity;

    public string Title => OrderItem.Describe(Product.Name, SecondFlavor?.Name, Size?.Name);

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

    public CartItem Copy() => new()
    {
        Key = Key,
        Product = Product,
        Quantity = Quantity,
        Notes = Notes,
        Addons = new(Addons),
        RemovedIngredientIds = [.. RemovedIngredientIds],
        Size = Size,
        SecondFlavor = SecondFlavor,
        FromSuggestion = FromSuggestion,
    };

    public CartLine ToLine() => new()
    {
        ProductId = Product.Id,
        SizeId = Size?.Id,
        SecondFlavorId = SecondFlavor?.Id,
        FromSuggestion = FromSuggestion,
        Quantity = Quantity,
        Notes = Notes,
        RemovedIngredientIds = RemovedIngredientIds.ToList(),
        Addons = Addons.Where(a => a.Value > 0).ToDictionary(),
    };

    /// <summary>Sabores que podem ser a outra metade: mesma categoria, disponíveis e com o mesmo tamanho.</summary>
    public IEnumerable<Product> FlavorOptions() =>
        Product.Category is { AllowsHalf: true } category
            ? category.Products.Where(p => p.Id != Product.Id && p.IsAvailable && p.PriceForSize(Size?.Name) is not null)
            : [];

    /// <summary>Reconstrói a partir do localStorage; descarta o que não existe mais no cardápio.</summary>
    public static CartItem? FromLine(CartLine line, IReadOnlyDictionary<Guid, Product> products)
    {
        if (!products.TryGetValue(line.ProductId, out var product) || !product.IsAvailable) return null;
        var size = product.Sizes.FirstOrDefault(s => s.Id == line.SizeId);
        if (product.HasSizes && size is null) return null;
        Product? second = null;
        if (line.SecondFlavorId is { } secondId)
        {
            if (product.Category is not { AllowsHalf: true } || !products.TryGetValue(secondId, out second)
                || !second.IsAvailable || second.CategoryId != product.CategoryId || second.PriceForSize(size?.Name) is null)
                return null;
        }
        return new CartItem
        {
            Product = product,
            Size = size,
            SecondFlavor = second,
            FromSuggestion = line.FromSuggestion,
            Quantity = Math.Clamp(line.Quantity, 1, OrderService.MaxQuantityPerLine),
            Notes = line.Notes,
            Addons = line.Addons
                .Where(a => product.Addons.Any(x => x.Id == a.Key && a.Value > 0 && a.Value <= x.MaxQuantity))
                .ToDictionary(),
            RemovedIngredientIds = line.RemovedIngredientIds.Where(id => product.Ingredients.Any(i => i.Id == id)).ToHashSet(),
        };
    }

    /// <summary>
    /// Repete um item de pedido antigo com o cardápio e os preços de hoje. O pedido guarda nomes, não Ids.
    /// Null se o produto, o tamanho ou o segundo sabor não estão disponíveis. <paramref name="missing"/> traz as opções que sumiram.
    /// </summary>
    public static CartItem? FromOrderItem(OrderItem item, IReadOnlyDictionary<Guid, Product> products, out List<string> missing)
    {
        missing = [];
        if (!products.TryGetValue(item.ProductId, out var product)) return null;
        var line = new CartLine
        {
            ProductId = item.ProductId,
            SizeId = product.Sizes.FirstOrDefault(s => Same(s.Name, item.SizeName))?.Id,
            SecondFlavorId = item.SecondFlavorId,
            Quantity = item.Quantity,
            Notes = item.Notes,
        };
        foreach (var a in item.Addons)
        {
            if (product.Addons.FirstOrDefault(x => Same(x.Name, a.Name) && a.Quantity <= x.MaxQuantity) is { } addon) line.Addons[addon.Id] = a.Quantity;
            else missing.Add($"{a.Quantity}x {a.Name}");
        }
        foreach (var r in item.RemovedIngredients)
        {
            if (product.Ingredients.FirstOrDefault(x => Same(x.Name, r)) is { } ingredient) line.RemovedIngredientIds.Add(ingredient.Id);
            else missing.Add($"sem {r}");
        }
        return FromLine(line, products);

        static bool Same(string? a, string? b) => TextSearch.Normalize(a) == TextSearch.Normalize(b);
    }
}

/// <summary>Dados do cliente lembrados no navegador para o próximo pedido.</summary>
public class SavedCustomer
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public DeliveryAddress Address { get; set; } = new();
}

/// <summary>Último pedido feito neste navegador (para o atalho "Acompanhar pedido").</summary>
public class SavedOrder
{
    public Guid Id { get; set; }
    public int Number { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
