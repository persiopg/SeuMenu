using Microsoft.EntityFrameworkCore;
using SeuMenu.Domain;
using SeuMenu.Infrastructure.Data;

namespace SeuMenu.Infrastructure.Services;

/// <summary>Linha do carrinho enviada pelo navegador. Só IDs e quantidades: preços vêm do banco.</summary>
public class CartLine
{
    public Guid ProductId { get; set; }
    public int Quantity { get; set; } = 1;
    public string? Notes { get; set; }
    public List<Guid> RemovedIngredientIds { get; set; } = [];
    /// <summary>AddonId → quantidade por unidade.</summary>
    public Dictionary<Guid, int> Addons { get; set; } = [];
}

public class PlaceOrderRequest
{
    public string CustomerName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    public FulfillmentType Fulfillment { get; set; }
    public DeliveryAddress Address { get; set; } = new();
    /// <summary>Mesa, quando o pedido é para consumo no local.</summary>
    public string? TableNumber { get; set; }
    public PaymentMethods PaymentMethod { get; set; }
    public decimal? ChangeFor { get; set; }
    public string? Notes { get; set; }
    public List<CartLine> Items { get; set; } = [];
}

public record PlacedOrder(Order Order, string WhatsAppUrl);

public class OrderService(IDbContextFactory<AppDbContext> dbFactory)
{
    public const int MaxQuantityPerLine = 99;

    /// <summary>Pedido feito pelo cliente no cardápio online (delivery, retirada ou mesa).</summary>
    public Task<Result<PlacedOrder>> PlaceOrderAsync(string slug, PlaceOrderRequest request, CancellationToken ct = default)
    {
        var normalized = slug.Trim().ToLowerInvariant();
        return WithRetry(() => TryPlaceOrderAsync(db => db.Stores.FirstOrDefaultAsync(s => s.Slug == normalized && s.IsActive, ct),
            request, OrderOrigin.Online, ct));
    }

    /// <summary>
    /// Pedido lançado pelo atendente no painel (cliente no balcão, na mesa ou por telefone).
    /// Vale mesmo com a loja fechada para o online, sem pedido mínimo e sem exigir as opções do cardápio.
    /// </summary>
    public Task<Result<PlacedOrder>> PlaceCounterOrderAsync(Guid storeId, PlaceOrderRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.CustomerName)) request.CustomerName = "Balcão";
        return WithRetry(() => TryPlaceOrderAsync(db => db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct),
            request, OrderOrigin.Counter, ct));
    }

    private static async Task<Result<PlacedOrder>> WithRetry(Func<Task<Result<PlacedOrder>>> place)
    {
        // Retenta em caso de corrida (dois pedidos ao mesmo tempo disputando número/estoque).
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await place();
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                // DbUpdateConcurrencyException (token) ou violação do índice único (StoreId, Number)
            }
        }
    }

    private async Task<Result<PlacedOrder>> TryPlaceOrderAsync(Func<AppDbContext, Task<Store?>> findStore, PlaceOrderRequest req,
        OrderOrigin origin, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await findStore(db);
        if (store is null) return Result<PlacedOrder>.Fail("Loja não encontrada.");

        var counter = origin == OrderOrigin.Counter;
        var dineIn = req.Fulfillment == FulfillmentType.DineIn;
        var errors = new List<string>();
        if (!counter && !store.IsOpen) errors.Add("A loja está fechada no momento.");
        if (req.Items.Count == 0) errors.Add(counter ? "Adicione ao menos um produto." : "Seu carrinho está vazio.");
        if (string.IsNullOrWhiteSpace(req.CustomerName)) errors.Add("Informe seu nome.");
        // Telefone obrigatório só quando é preciso falar com o cliente: entrega, ou retirada pedida online.
        var phoneRequired = req.Fulfillment == FulfillmentType.Delivery || (!counter && !dineIn);
        var phoneDigits = Formatting.OnlyDigits(req.CustomerPhone).Length;
        if (phoneRequired ? phoneDigits < 10 : phoneDigits is > 0 and < 10) errors.Add("Informe um telefone válido com DDD.");

        // No balcão o atendente decide; as opções da loja (entrega/retirada/mesa) valem para o cardápio online.
        if (req.Fulfillment == FulfillmentType.Delivery)
        {
            if (!counter && !store.AcceptsDelivery) errors.Add("Esta loja não faz entregas.");
            else if (string.IsNullOrWhiteSpace(req.Address.Street) || string.IsNullOrWhiteSpace(req.Address.Number)
                     || string.IsNullOrWhiteSpace(req.Address.Neighborhood))
                errors.Add("Informe rua, número e bairro para entrega.");
        }
        else if (req.Fulfillment == FulfillmentType.Pickup)
        {
            if (!counter && !store.AcceptsPickup) errors.Add("Esta loja não aceita retirada.");
        }
        else if (dineIn)
        {
            if (!counter && !store.AcceptsDineIn) errors.Add("Esta loja não aceita pedidos pela mesa.");
            else if (string.IsNullOrWhiteSpace(req.TableNumber)) errors.Add("Informe o número da mesa.");
            else if (req.TableNumber.Trim().Length > 10) errors.Add("Número da mesa inválido.");
        }
        else errors.Add("Forma de recebimento inválida.");

        // Na mesa e no balcão o pagamento pode ficar para o final.
        var noPayment = (dineIn || counter) && req.PaymentMethod == PaymentMethods.None;
        if (!noPayment)
        {
            var validMethod = req.PaymentMethod != PaymentMethods.None && Enum.IsDefined(req.PaymentMethod);
            if (!validMethod || (!counter && !store.PaymentMethods.HasFlag(req.PaymentMethod)))
                errors.Add("Forma de pagamento não aceita por esta loja.");
        }

        if (errors.Count > 0) return Result<PlacedOrder>.Fail(errors);

        var productIds = req.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await db.Products
            .Include(p => p.Addons).Include(p => p.Ingredients)
            .Where(p => p.StoreId == store.Id && productIds.Contains(p.Id))
            .AsSplitQuery()
            .ToDictionaryAsync(p => p.Id, ct);

        var order = new Order
        {
            StoreId = store.Id,
            CustomerName = req.CustomerName.Trim(),
            CustomerPhone = req.CustomerPhone.Trim(),
            Fulfillment = req.Fulfillment,
            Address = req.Fulfillment == FulfillmentType.Delivery ? Clean(req.Address) : null,
            TableNumber = dineIn ? req.TableNumber!.Trim() : null,
            PaymentMethod = req.PaymentMethod,
            Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim(),
            Origin = origin,
            // No balcão o atendente já está com o cliente: entra confirmado.
            Status = counter ? OrderStatus.Confirmed : OrderStatus.Sent,
        };

        foreach (var line in req.Items)
        {
            if (!products.TryGetValue(line.ProductId, out var product) || !product.IsActive)
            {
                errors.Add("Um dos produtos do carrinho não está mais disponível.");
                continue;
            }
            if (line.Quantity is < 1 or > MaxQuantityPerLine)
            {
                errors.Add($"Quantidade inválida para {product.Name}.");
                continue;
            }

            var item = new OrderItem
            {
                ProductId = product.Id,
                ProductName = product.Name,
                UnitPrice = product.Price,
                Quantity = line.Quantity,
                Notes = string.IsNullOrWhiteSpace(line.Notes) ? null : line.Notes.Trim(),
            };

            foreach (var ingredientId in line.RemovedIngredientIds.Distinct())
            {
                var ingredient = product.Ingredients.FirstOrDefault(i => i.Id == ingredientId);
                if (ingredient is null) errors.Add($"Ingrediente inválido em {product.Name}.");
                else item.RemovedIngredients.Add(ingredient.Name);
            }

            foreach (var (addonId, qty) in line.Addons.Where(a => a.Value > 0))
            {
                var addon = product.Addons.FirstOrDefault(a => a.Id == addonId && a.IsActive);
                if (addon is null) errors.Add($"Adicional indisponível em {product.Name}.");
                else if (qty > addon.MaxQuantity) errors.Add($"Máximo de {addon.MaxQuantity}x {addon.Name} em {product.Name}.");
                else item.Addons.Add(new OrderItemAddon { Name = addon.Name, UnitPrice = addon.Price, Quantity = qty });
            }

            order.Items.Add(item);
        }

        // Estoque: soma todas as linhas do mesmo produto.
        foreach (var group in order.Items.GroupBy(i => i.ProductId))
        {
            var product = products[group.Key];
            var requested = group.Sum(i => i.Quantity);
            if (product.StockQuantity is { } stock)
            {
                if (requested > stock)
                    errors.Add(stock == 0
                        ? $"{product.Name} esgotou."
                        : $"Só temos {stock} unidade(s) de {product.Name}.");
                else
                    product.StockQuantity = stock - requested;
            }
        }

        order.RecalculateTotals(store.DeliveryFee);

        if (!dineIn && !counter && order.Subtotal < store.MinimumOrder)
            errors.Add($"Pedido mínimo: {Formatting.Money(store.MinimumOrder)}.");

        if (order.PaymentMethod == PaymentMethods.Cash && req.ChangeFor is > 0)
        {
            if (req.ChangeFor < order.Total) errors.Add("O valor para troco deve ser maior que o total.");
            else order.ChangeFor = req.ChangeFor;
        }

        if (errors.Count > 0) return Result<PlacedOrder>.Fail(errors.Distinct());

        store.LastOrderNumber++;
        store.Version = Guid.NewGuid();
        order.Number = store.LastOrderNumber;
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);

        return Result<PlacedOrder>.Ok(new PlacedOrder(order, WhatsAppMessageBuilder.BuildUrl(store, order)));
    }

    public async Task<List<Order>> ListAsync(Guid storeId, int take = 100, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Orders.AsNoTracking()
            .Where(o => o.StoreId == storeId)
            .OrderByDescending(o => o.Number)
            .Take(take)
            .Include(o => o.Items).ThenInclude(i => i.Addons)
            .AsSplitQuery()
            .ToListAsync(ct);
    }

    /// <summary>Atualiza o status. Cancelar devolve o estoque; "descancelar" volta a reservar.</summary>
    public async Task<Result<bool>> SetStatusAsync(Guid storeId, Guid orderId, OrderStatus status, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var order = await db.Orders.Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.StoreId == storeId, ct);
        if (order is null) return Result<bool>.Fail("Pedido não encontrado.");
        if (order.Status == status) return Result<bool>.Ok(true);

        var wasCanceled = order.Status == OrderStatus.Canceled;
        var willBeCanceled = status == OrderStatus.Canceled;
        if (wasCanceled != willBeCanceled)
        {
            var sign = willBeCanceled ? 1 : -1;
            var ids = order.Items.Select(i => i.ProductId).Distinct().ToList();
            var products = await db.Products.Where(p => ids.Contains(p.Id) && p.StoreId == storeId).ToListAsync(ct);
            foreach (var product in products.Where(p => p.StockQuantity is not null))
            {
                var qty = order.Items.Where(i => i.ProductId == product.Id).Sum(i => i.Quantity);
                var newStock = product.StockQuantity!.Value + sign * qty;
                if (newStock < 0) return Result<bool>.Fail($"Estoque insuficiente de {product.Name} para reativar o pedido.");
                product.StockQuantity = newStock;
            }
        }

        order.Status = status;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<bool>.Fail("O estoque mudou ao mesmo tempo. Tente novamente.");
        }
        return Result<bool>.Ok(true);
    }

    private static DeliveryAddress Clean(DeliveryAddress a) => new()
    {
        Street = a.Street.Trim(),
        Number = a.Number.Trim(),
        Complement = string.IsNullOrWhiteSpace(a.Complement) ? null : a.Complement.Trim(),
        Neighborhood = a.Neighborhood.Trim(),
        Reference = string.IsNullOrWhiteSpace(a.Reference) ? null : a.Reference.Trim(),
    };
}
