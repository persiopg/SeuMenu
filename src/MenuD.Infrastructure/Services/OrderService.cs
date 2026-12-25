using Microsoft.EntityFrameworkCore;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

/// <summary>Linha do carrinho enviada pelo navegador. Só IDs e quantidades: preços vêm do banco.</summary>
public class CartLine
{
    public Guid ProductId { get; set; }
    /// <summary>Tamanho escolhido (obrigatório se o produto tem tamanhos).</summary>
    public Guid? SizeId { get; set; }
    /// <summary>Meio a meio: o segundo sabor (outro produto da mesma categoria).</summary>
    public Guid? SecondFlavorId { get; set; }
    public int Quantity { get; set; } = 1;
    public string? Notes { get; set; }
    /// <summary>Veio do "Peça também" (só para o relatório).</summary>
    public bool FromSuggestion { get; set; }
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

    /// <summary>
    /// Cliente logado na carteirinha (cardápio online). Preenchido pelo servidor a partir do login,
    /// nunca com dado vindo do navegador.
    /// </summary>
    public Guid? CustomerId { get; set; }
    /// <summary>Nome de quem está lançando (só no painel).</summary>
    public string? PlacedBy { get; set; }
    /// <summary>Código da carteirinha falado no balcão (pedido lançado no painel).</summary>
    public string? LoyaltyCode { get; set; }
    /// <summary>Usar o prêmio da carteirinha neste pedido.</summary>
    public bool UseReward { get; set; }
    /// <summary>Cupom de desconto digitado pelo cliente.</summary>
    public string? CouponCode { get; set; }
}

public record PlacedOrder(Order Order, string WhatsAppUrl, string? PixCode);

/// <summary>Pedido visto pelo cliente na página de acompanhamento.</summary>
public record TrackedOrder(Order Order, string StoreName, string StoreSlug, string? LogoPath, string PrimaryColor, string WhatsAppNumber, string? PixCode);

/// <summary>Para o aviso de pedido novo no painel.</summary>
public record OrderAlertState(int LastOnlineNumber, int Waiting);
public record OrderRef(Guid Id, int Number);
/// <summary>O que o cliente da carteirinha usou no último pedido.</summary>
public record CustomerDetails(string Name, string Phone, DeliveryAddress? Address);

/// <param name="push">Fila do aviso de pedido no celular da loja (opcional: nos testes fica sem).</param>
public class OrderService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider? timeProvider = null, PushQueue? push = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public const int MaxQuantityPerLine = 99;

    /// <summary>Pedido feito pelo cliente no cardápio online (delivery, retirada ou mesa).</summary>
    public Task<Result<PlacedOrder>> PlaceOrderAsync(string slug, PlaceOrderRequest request, CancellationToken ct = default)
    {
        var normalized = slug.Trim().ToLowerInvariant();
        return WithRetry(() => TryPlaceOrderAsync(db => StoreService.WithRules(db.Stores).FirstOrDefaultAsync(s => s.Slug == normalized && s.IsActive, ct),
            request, OrderOrigin.Online, ct));
    }

    /// <summary>
    /// Pedido lançado pelo atendente no painel (cliente no balcão, na mesa ou por telefone).
    /// Vale mesmo com a loja fechada para o online, sem pedido mínimo e sem exigir as opções do cardápio.
    /// </summary>
    public Task<Result<PlacedOrder>> PlaceCounterOrderAsync(Guid storeId, PlaceOrderRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.CustomerName)) request.CustomerName = "Balcão";
        return WithRetry(() => TryPlaceOrderAsync(db => StoreService.WithRules(db.Stores).FirstOrDefaultAsync(s => s.Id == storeId, ct),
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
        var now = clock.GetUtcNow();
        var suspended = Billing.IsSuspended(store, now);
        if (counter && suspended) errors.Add("Os pedidos estão pausados por mensalidade em atraso. Veja Meu plano.");
        if (!counter && (!store.IsOpenAt(now) || suspended)) errors.Add("A loja está fechada no momento.");
        if (req.Items.Count == 0) errors.Add(counter ? "Adicione ao menos um produto." : "Seu carrinho está vazio.");
        if (string.IsNullOrWhiteSpace(req.CustomerName)) errors.Add("Informe seu nome.");
        // Telefone obrigatório só quando é preciso falar com o cliente: entrega, ou retirada pedida online.
        var phoneRequired = req.Fulfillment == FulfillmentType.Delivery || (!counter && !dineIn);
        var phoneDigits = Formatting.OnlyDigits(req.CustomerPhone).Length;
        if (phoneRequired ? phoneDigits < 10 : phoneDigits is > 0 and < 10) errors.Add("Informe um telefone válido com DDD.");

        // No balcão o atendente decide; as opções da loja (entrega/retirada/mesa) valem para o cardápio online.
        var deliveryFee = 0m;
        if (req.Fulfillment == FulfillmentType.Delivery)
        {
            if (!counter && !store.AcceptsDelivery) errors.Add("Esta loja não faz entregas.");
            else if (string.IsNullOrWhiteSpace(req.Address.Street) || string.IsNullOrWhiteSpace(req.Address.Number)
                     || string.IsNullOrWhiteSpace(req.Address.Neighborhood))
                errors.Add("Informe rua, número e bairro para entrega.");
            else if (!string.IsNullOrWhiteSpace(req.Address.ZipCode) && DeliveryAddress.FormatZipCode(req.Address.ZipCode) is null)
                errors.Add("CEP inválido: use 8 números (ex.: 14000-000).");
            else if (store.DeliveryFeeFor(req.Address.Neighborhood) is { } fee)
            {
                deliveryFee = fee;
                // Grava o bairro como a loja cadastrou (ex.: "centro" → "Centro").
                if (store.FindZone(req.Address.Neighborhood) is { } zone) req.Address.Neighborhood = zone.Name;
            }
            else if (counter) deliveryFee = store.DeliveryFee; // no balcão o atendente combina com o cliente
            else errors.Add($"Ainda não entregamos no bairro {req.Address.Neighborhood.Trim()}.");
        }
        else if (req.Fulfillment == FulfillmentType.Pickup)
        {
            if (!counter && !store.AcceptsPickup) errors.Add("Esta loja não aceita retirada.");
        }
        else if (dineIn)
        {
            if (!Plans.Get(store.Plan).DineIn) errors.Add(counter ? "O atendimento em mesa não está incluído no seu plano." : "Esta loja não aceita pedidos pela mesa.");
            else if (!counter && !store.AcceptsDineIn) errors.Add("Esta loja não aceita pedidos pela mesa.");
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

        var productIds = req.Items.Select(i => i.ProductId)
            .Concat(req.Items.Where(i => i.SecondFlavorId is not null).Select(i => i.SecondFlavorId!.Value))
            .Distinct().ToList();
        var products = await db.Products
            .Include(p => p.Addons).Include(p => p.Ingredients).Include(p => p.Sizes)
            .Where(p => p.StoreId == store.Id && productIds.Contains(p.Id))
            .AsSplitQuery()
            .ToDictionaryAsync(p => p.Id, ct);
        var categoryIds = products.Values.Select(p => p.CategoryId).Distinct().ToList();
        var categories = await db.Categories.AsNoTracking()
            .Where(c => c.StoreId == store.Id && categoryIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);

        var order = new Order
        {
            StoreId = store.Id,
            CustomerName = req.CustomerName.Trim(),
            CustomerPhone = req.CustomerPhone.Trim(),
            PhoneKey = CustomerHabits.PhoneKey(req.CustomerPhone),
            Fulfillment = req.Fulfillment,
            Address = req.Fulfillment == FulfillmentType.Delivery ? Clean(req.Address) : null,
            TableNumber = dineIn ? req.TableNumber!.Trim() : null,
            PaymentMethod = req.PaymentMethod,
            Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim(),
            Origin = origin,
            CreatedBy = counter && !string.IsNullOrWhiteSpace(req.PlacedBy) ? req.PlacedBy.Trim() : null,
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

            // Tamanho: obrigatório quando o produto tem tamanhos; o preço é o do tamanho.
            ProductSize? size = null;
            if (product.HasSizes)
            {
                size = product.Sizes.FirstOrDefault(s => s.Id == line.SizeId);
                if (size is null)
                {
                    errors.Add($"Escolha o tamanho de {product.Name}.");
                    continue;
                }
            }
            else if (line.SizeId is not null)
            {
                errors.Add($"{product.Name} não tem tamanhos.");
                continue;
            }
            var unitPrice = size?.Price ?? product.Price;

            // Meio a meio: segundo sabor da mesma categoria, no mesmo tamanho.
            Product? second = null;
            if (line.SecondFlavorId is { } secondId && secondId != product.Id)
            {
                var category = categories.GetValueOrDefault(product.CategoryId);
                if (category is not { AllowsHalf: true })
                {
                    errors.Add($"{product.Name} não pode ser meio a meio.");
                    continue;
                }
                if (!products.TryGetValue(secondId, out second) || !second.IsAvailable || second.CategoryId != product.CategoryId)
                {
                    errors.Add($"O segundo sabor de {product.Name} não está mais disponível.");
                    continue;
                }
                if (second.PriceForSize(size?.Name) is not { } secondPrice)
                {
                    errors.Add($"{second.Name} não tem o tamanho {size?.Name}.");
                    continue;
                }
                unitPrice = Category.HalfPrice(unitPrice, secondPrice, category.HalfPricing);
            }

            var item = new OrderItem
            {
                ProductId = product.Id,
                ProductName = product.Name,
                SizeName = size?.Name,
                SecondFlavorId = second?.Id,
                SecondFlavorName = second?.Name,
                UnitPrice = unitPrice,
                Quantity = line.Quantity,
                FromSuggestion = !counter && line.FromSuggestion,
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

        order.RecalculateTotals(deliveryFee);

        if (!dineIn && !counter && order.Subtotal < store.MinimumOrder)
            errors.Add($"Pedido mínimo: {Formatting.Money(store.MinimumOrder)}.");

        Coupon? coupon = null;
        if (!string.IsNullOrWhiteSpace(req.CouponCode) && errors.Count == 0)
        {
            var check = await CouponRules.CheckAsync(db, store.Id, req.CouponCode, order.Subtotal, order.DeliveryFee,
                order.Fulfillment, req.CustomerPhone, now, ct);
            if (!check.Succeeded) errors.AddRange(check.Errors);
            else
            {
                coupon = check.Value!.Coupon;
                order.CouponCode = coupon.Code;
                order.Discount = check.Value.Discount;
                order.RecalculateTotals(deliveryFee);
            }
        }

        if (order.PaymentMethod == PaymentMethods.Cash && req.ChangeFor is > 0)
        {
            if (req.ChangeFor < order.Total) errors.Add("O valor para troco deve ser maior que o total.");
            else order.ChangeFor = req.ChangeFor;
        }

        if (errors.Count > 0) return Result<PlacedOrder>.Fail(errors.Distinct());

        if (await ApplyLoyaltyAsync(db, store, order, req, counter, ct) is { } loyaltyError)
            return Result<PlacedOrder>.Fail(loyaltyError);

        if (coupon is not null) coupon.Uses++; // token de concorrência: limite de usos não estoura
        store.LastOrderNumber++;
        store.Version = Guid.NewGuid();
        order.Number = store.LastOrderNumber;
        order.CreatedAt = now;
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);

        // Pedido do cardápio: avisa o celular de quem cuida da loja (no balcão, quem lança já está no painel).
        if (!counter) push?.Enqueue(store.Id, PushTexts.NewOrder(order));

        return Result<PlacedOrder>.Ok(new PlacedOrder(order, WhatsAppMessageBuilder.BuildUrl(store, order), PixCode.ForOrder(store, order)));
    }

    /// <summary>
    /// Liga o pedido à conta do cliente (aparece no perfil dele, em qualquer loja) e, se a loja tem
    /// carteirinha, usa o prêmio quando pedido. Retorna a mensagem de erro, se houver.
    /// </summary>
    private async Task<string?> ApplyLoyaltyAsync(AppDbContext db, Store store, Order order, PlaceOrderRequest req, bool counter, CancellationToken ct)
    {
        // Pedido online com login: sempre fica na conta (o selo só conta se a loja tiver carteirinha).
        if (!counter && req.CustomerId is { } id && await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct) is { } customer)
        {
            order.CustomerId = id;
            await RememberCustomerDataAsync(db, customer, order, ct);
        }

        if (!store.LoyaltyActiveAt(clock.GetUtcNow()))
            return req.UseReward ? "Esta loja não tem carteirinha de fidelidade ativa." : null;

        if (counter && !string.IsNullOrWhiteSpace(req.LoyaltyCode))
        {
            var code = Loyalty.NormalizeCode(req.LoyaltyCode);
            order.CustomerId = await db.Customers.Where(c => c.Code == code).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
            if (order.CustomerId is null) return "Carteirinha não encontrada. Confira o código com o cliente.";
        }

        if (!req.UseReward) return null;
        if (order.CustomerId is not { } customerId) return "Para usar o prêmio, informe a carteirinha.";
        return await LoyaltyRules.RedeemAsync(db, store, customerId, order, clock.GetUtcNow(), ct)
            ? null
            : "Ainda não há selos suficientes para o prêmio.";
    }

    /// <summary>
    /// "Meus dados" que se montam sozinhos: o primeiro pedido com login guarda o telefone e o endereço,
    /// se o cliente ainda não tiver cadastrado. Nunca troca o que ele já salvou (isso ele faz em "Meus dados").
    /// </summary>
    private static async Task RememberCustomerDataAsync(AppDbContext db, Customer customer, Order order, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(customer.Phone) && Formatting.OnlyDigits(order.CustomerPhone).Length >= 10)
            customer.Phone = Formatting.PhoneDisplay(order.CustomerPhone);
        if (order.Address is { } a && !await db.CustomerAddresses.AnyAsync(x => x.CustomerId == customer.Id, ct))
            db.CustomerAddresses.Add(new CustomerAddress
            {
                CustomerId = customer.Id,
                Label = "Principal",
                CreatedAt = order.CreatedAt,
                Address = new DeliveryAddress
                {
                    Street = a.Street, Number = a.Number, Complement = a.Complement,
                    Neighborhood = a.Neighborhood, Reference = a.Reference, ZipCode = a.ZipCode,
                },
            });
    }

    /// <summary>Um pedido da loja, com tudo (para imprimir).</summary>
    public async Task<Order?> GetAsync(Guid storeId, Guid orderId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Orders.AsNoTracking()
            .Include(o => o.Items).ThenInclude(i => i.Addons)
            .AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Id == orderId && o.StoreId == storeId, ct);
    }

    /// <summary>Página pública de acompanhamento: o link tem o Id do pedido (difícil de adivinhar) e o slug da loja.</summary>
    public async Task<TrackedOrder?> GetForTrackingAsync(string slug, Guid orderId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var normalized = slug.Trim().ToLowerInvariant();
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Slug == normalized, ct);
        if (store is null) return null;
        var order = await db.Orders.AsNoTracking()
            .Include(o => o.Items).ThenInclude(i => i.Addons)
            .Include(o => o.StatusHistory.OrderBy(h => h.ChangedAt))
            .AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Id == orderId && o.StoreId == store.Id, ct);
        return order is null ? null : new TrackedOrder(order, store.Name, store.Slug, store.LogoPath, store.PrimaryColor, store.WhatsAppNumber, PixCode.ForOrder(store, order));
    }

    /// <summary>Último pedido online e quantos esperam a loja (consulta leve, para o aviso sonoro).</summary>
    public async Task<OrderAlertState> GetAlertStateAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var last = await db.Orders.Where(o => o.StoreId == storeId && o.Origin == OrderOrigin.Online)
            .MaxAsync(o => (int?)o.Number, ct) ?? 0;
        var waiting = await db.Orders.CountAsync(o => o.StoreId == storeId && o.Status == OrderStatus.Sent, ct);
        return new OrderAlertState(last, waiting);
    }

    /// <summary>
    /// Dados do último pedido feito com a carteirinha, para já preencher a finalização.
    /// Nome e telefone vêm do último pedido em qualquer loja; o endereço, só do último pedido com entrega
    /// nesta loja (o de outra loja pode ser de outra cidade). Null se o cliente nunca pediu com a carteirinha.
    /// </summary>
    public async Task<CustomerDetails?> LastDetailsAsync(Guid customerId, Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var mine = db.Orders.AsNoTracking().Where(o => o.CustomerId == customerId);
        var last = await mine.OrderByDescending(o => o.CreatedAt)
            .Select(o => new { o.CustomerName, o.CustomerPhone })
            .FirstOrDefaultAsync(ct);
        if (last is null) return null;
        var address = await mine
            .Where(o => o.StoreId == storeId && o.Fulfillment == FulfillmentType.Delivery && o.Address != null)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => o.Address)
            .FirstOrDefaultAsync(ct);
        return new CustomerDetails(last.CustomerName, last.CustomerPhone, address);
    }

    /// <summary>Pedidos online com número maior que este, do mais antigo ao mais novo (para imprimir na chegada).</summary>
    public async Task<List<OrderRef>> ListOnlineAfterAsync(Guid storeId, int afterNumber, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Orders.AsNoTracking()
            .Where(o => o.StoreId == storeId && o.Origin == OrderOrigin.Online && o.Number > afterNumber)
            .OrderBy(o => o.Number)
            .Select(o => new OrderRef(o.Id, o.Number))
            .Take(20)
            .ToListAsync(ct);
    }

    /// <summary>Pedidos de um período (para os relatórios).</summary>
    public async Task<List<Order>> ListBetweenAsync(Guid storeId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Orders.AsNoTracking()
            .Where(o => o.StoreId == storeId && o.CreatedAt >= from && o.CreatedAt < to)
            .Include(o => o.Items).ThenInclude(i => i.Addons)
            .AsSplitQuery()
            .ToListAsync(ct);
    }

    public async Task<List<Order>> ListAsync(Guid storeId, int take = 100, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Orders.AsNoTracking()
            .Where(o => o.StoreId == storeId)
            .OrderByDescending(o => o.Number)
            .Take(take)
            .Include(o => o.Items).ThenInclude(i => i.Addons)
            .Include(o => o.StatusHistory.OrderBy(h => h.ChangedAt))
            .AsSplitQuery()
            .ToListAsync(ct);
    }

    /// <summary>
    /// Atualiza o status. Avançar é livre; voltar (ou reativar um cancelado) exige motivo.
    /// Tudo fica no histórico. Cancelar devolve o estoque; "descancelar" volta a reservar.
    /// </summary>
    public async Task<Result<bool>> SetStatusAsync(Guid storeId, Guid orderId, OrderStatus status,
        string? reason = null, string? changedBy = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var order = await db.Orders.Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.StoreId == storeId, ct);
        if (order is null) return Result<bool>.Fail("Pedido não encontrado.");
        if (!Enum.IsDefined(status)) return Result<bool>.Fail("Status inválido.");
        if (order.Status == status) return Result<bool>.Ok(true);

        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (OrderFlow.NeedsReason(order.Status, status) && (reason is null || reason.Length < 3))
            return Result<bool>.Fail(status == OrderStatus.Canceled
                ? "Para cancelar, escreva o motivo."
                : "Para voltar o status, escreva o motivo.");
        if (reason is { Length: > OrderFlow.MaxReasonLength })
            return Result<bool>.Fail($"O motivo pode ter no máximo {OrderFlow.MaxReasonLength} caracteres.");

        db.Add(new OrderStatusChange
        {
            OrderId = order.Id,
            From = order.Status,
            To = status,
            Reason = reason,
            ChangedBy = string.IsNullOrWhiteSpace(changedBy) ? null : changedBy.Trim()[..Math.Min(120, changedBy.Trim().Length)],
            ChangedAt = clock.GetUtcNow(),
        });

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

            // Cupom: cancelar devolve o uso; reativar volta a contar.
            if (order.CouponCode is { } code
                && await db.Coupons.FirstOrDefaultAsync(c => c.StoreId == storeId && c.Code == code, ct) is { } coupon)
                coupon.Uses = Math.Max(0, coupon.Uses - sign);
        }

        // Carteirinha: selo ao concluir; prêmio volta para o cliente se o pedido for cancelado.
        if (order.CustomerId is not null || order.RewardRedeemed is not null)
        {
            var store = await db.Stores.FirstAsync(s => s.Id == storeId, ct);
            var now = clock.GetUtcNow();
            if (order.Status == OrderStatus.Completed) await LoyaltyRules.RevokeAsync(db, order, ct);
            if (status == OrderStatus.Completed) await LoyaltyRules.AwardAsync(db, store, order, now, ct);
            if (order.RewardRedeemed is not null && wasCanceled != willBeCanceled)
            {
                if (willBeCanceled) await LoyaltyRules.ReleaseAsync(db, order, ct);
                else if (order.CustomerId is not { } customerId || !await LoyaltyRules.RedeemAsync(db, store, customerId, order, now, ct))
                    return Result<bool>.Fail("O cliente não tem mais selos para o prêmio deste pedido.");
            }
        }

        if (OrderFlow.IsBackward(order.Status, status)) order.KitchenDoneAt = null; // volta para a fila da cozinha
        // Voltar um pedido de mesa já concluído reabre a conta (ex.: fecharam a mesa errada).
        if (order.Fulfillment == FulfillmentType.DineIn && OrderFlow.IsBackward(order.Status, status)) order.PaidAt = null;

        order.Status = status;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<bool>.Fail("O pedido ou o estoque mudou ao mesmo tempo. Tente novamente.");
        }
        return Result<bool>.Ok(true);
    }

    /// <summary>Contas abertas: pedidos de mesa que ainda não foram pagos (mesmo os já servidos).</summary>
    public async Task<List<TableBill>> ListOpenBillsAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var orders = await db.Orders.AsNoTracking()
            .Where(o => o.StoreId == storeId && o.Fulfillment == FulfillmentType.DineIn && o.PaidAt == null
                        && o.Status != OrderStatus.Canceled && o.TableNumber != null)
            .Include(o => o.Items).ThenInclude(i => i.Addons)
            .AsSplitQuery()
            .ToListAsync(ct);
        return TableBills.Group(orders);
    }

    /// <summary>
    /// Fecha a conta (ou parte dela): os pedidos escolhidos ficam pagos e concluídos, de uma vez só.
    /// Recebe os pedidos, e não a mesa, para um pedido que chegou agora nunca ser fechado sem ninguém ver.
    /// </summary>
    public async Task<Result<decimal>> CloseBillAsync(Guid storeId, IReadOnlyCollection<Guid> orderIds, PaymentMethods method,
        string? closedBy = null, CancellationToken ct = default)
    {
        var ids = orderIds.Distinct().ToList();
        if (ids.Count == 0) return Result<decimal>.Fail("Escolha ao menos um pedido.");
        if (method == PaymentMethods.None || !Enum.IsDefined(method)) return Result<decimal>.Fail("Escolha a forma de pagamento.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null) return Result<decimal>.Fail("Loja não encontrada.");
        var orders = await db.Orders.Where(o => o.StoreId == storeId && ids.Contains(o.Id)).ToListAsync(ct);
        if (orders.Count != ids.Count || orders.Any(o => o.Fulfillment != FulfillmentType.DineIn || o.PaidAt is not null || o.Status == OrderStatus.Canceled))
            return Result<decimal>.Fail("A conta mudou. Confira os pedidos e tente de novo.");
        if (orders.Select(o => TableBills.Key(o.TableNumber)).Distinct().Count() > 1)
            return Result<decimal>.Fail("Feche uma mesa de cada vez.");

        var now = clock.GetUtcNow();
        foreach (var order in orders)
        {
            order.PaidAt = now;
            order.PaymentMethod = method;
            order.ChangeFor = null;
            if (order.Status == OrderStatus.Completed) continue; // já servido: o selo entrou naquela hora
            db.Add(new OrderStatusChange
            {
                OrderId = order.Id, From = order.Status, To = OrderStatus.Completed, ChangedAt = now,
                ChangedBy = string.IsNullOrWhiteSpace(closedBy) ? null : closedBy.Trim()[..Math.Min(120, closedBy.Trim().Length)],
            });
            order.Status = OrderStatus.Completed;
            await LoyaltyRules.AwardAsync(db, store, order, now, ct);
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<decimal>.Fail("A conta mudou. Confira os pedidos e tente de novo.");
        }
        return Result<decimal>.Ok(orders.Sum(o => o.Total));
    }

    /// <summary>A loja confere no banco e marca se o Pix do pedido entrou.</summary>
    public async Task<Result<bool>> SetPaidAsync(Guid storeId, Guid orderId, bool paid, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId && o.StoreId == storeId, ct);
        if (order is null) return Result<bool>.Fail("Pedido não encontrado.");
        if (order.Fulfillment == FulfillmentType.DineIn) return Result<bool>.Fail("O pagamento da mesa é feito em Contas das mesas.");
        if (paid == order.PaidAt is not null) return Result<bool>.Ok(true);
        order.PaidAt = paid ? clock.GetUtcNow() : null;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<bool>.Fail("O pedido mudou ao mesmo tempo. Tente novamente.");
        }
        return Result<bool>.Ok(true);
    }

    /// <summary>A cozinha terminou. Mesa e retirada já ficam prontas; na entrega, quem despacha avisa que saiu.</summary>
    public async Task<Result<bool>> KitchenDoneAsync(Guid storeId, Guid orderId, string? doneBy = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId && o.StoreId == storeId, ct);
        if (order is null) return Result<bool>.Fail("Pedido não encontrado.");
        if (order.Status != OrderStatus.Confirmed || order.KitchenDoneAt is not null) return Result<bool>.Ok(true); // alguém já adiantou
        order.KitchenDoneAt = clock.GetUtcNow();
        if (order.Fulfillment != FulfillmentType.Delivery)
        {
            db.Add(new OrderStatusChange
            {
                OrderId = order.Id, From = order.Status, To = OrderStatus.Ready, ChangedAt = clock.GetUtcNow(),
                ChangedBy = string.IsNullOrWhiteSpace(doneBy) ? null : doneBy.Trim()[..Math.Min(120, doneBy.Trim().Length)],
            });
            order.Status = OrderStatus.Ready;
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<bool>.Fail("O pedido mudou ao mesmo tempo. Confira a lista.");
        }
        return Result<bool>.Ok(true);
    }

    /// <summary>O que a cozinha tem para fazer (recebidos e em preparo das últimas 24 horas), do mais antigo ao mais novo.</summary>
    public async Task<List<Order>> ListKitchenAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var since = clock.GetUtcNow().AddHours(-24);
        return await db.Orders.AsNoTracking()
            .Where(o => o.StoreId == storeId && o.CreatedAt >= since && o.KitchenDoneAt == null
                        && (o.Status == OrderStatus.Sent || o.Status == OrderStatus.Confirmed))
            .OrderBy(o => o.Number)
            .Include(o => o.Items).ThenInclude(i => i.Addons)
            .AsSplitQuery()
            .ToListAsync(ct);
    }

    private static DeliveryAddress Clean(DeliveryAddress a) => new()
    {
        Street = a.Street.Trim(),
        Number = a.Number.Trim(),
        Complement = string.IsNullOrWhiteSpace(a.Complement) ? null : a.Complement.Trim(),
        Neighborhood = a.Neighborhood.Trim(),
        Reference = string.IsNullOrWhiteSpace(a.Reference) ? null : a.Reference.Trim(),
        ZipCode = DeliveryAddress.FormatZipCode(a.ZipCode),
    };
}
