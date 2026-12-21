using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using SeuMenu.Domain;
using SeuMenu.Infrastructure.Data;
using SeuMenu.Infrastructure.Services;

namespace SeuMenu.Tests;

public class OrderServiceTests
{
    private readonly PooledDbContextFactory<AppDbContext> factory;
    private readonly OrderService service;
    private readonly Store store;
    private readonly Product burger;
    private readonly Product soda;
    private readonly ProductAddon bacon;
    private readonly ProductIngredient onion;

    public OrderServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        factory = new PooledDbContextFactory<AppDbContext>(options);
        service = new OrderService(factory);

        store = new Store { Slug = "loja", Name = "Loja", Plan = StorePlan.Completo, WhatsAppNumber = "5511999999999", DeliveryFee = 5m, MinimumOrder = 10m };
        var cat = new Category { StoreId = store.Id, Name = "Lanches" };
        bacon = new ProductAddon { Name = "Bacon", Price = 4m, MaxQuantity = 2 };
        onion = new ProductIngredient { Name = "Cebola" };
        burger = new Product { StoreId = store.Id, CategoryId = cat.Id, Name = "X-Burger", Price = 20m, Addons = [bacon], Ingredients = [onion] };
        soda = new Product { StoreId = store.Id, CategoryId = cat.Id, Name = "Refri", Price = 6m, StockQuantity = 3 };

        using var db = factory.CreateDbContext();
        db.Stores.Add(store);
        db.Categories.Add(cat);
        db.Products.AddRange(burger, soda);
        db.SaveChanges();
    }

    private PlaceOrderRequest Request(params CartLine[] lines) => new()
    {
        CustomerName = "Ana",
        CustomerPhone = "11988887777",
        Fulfillment = FulfillmentType.Delivery,
        Address = new DeliveryAddress { Street = "Rua A", Number = "1", Neighborhood = "Centro" },
        PaymentMethod = PaymentMethods.Pix,
        Items = lines.ToList(),
    };

    [Fact]
    public async Task Prices_come_from_database_and_message_is_built()
    {
        var line = new CartLine
        {
            ProductId = burger.Id, Quantity = 2,
            Addons = { [bacon.Id] = 2 },
            RemovedIngredientIds = [onion.Id],
        };

        var result = await service.PlaceOrderAsync("loja", Request(line));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        var order = result.Value!.Order;
        Assert.Equal(1, order.Number);
        Assert.Equal(56m, order.Subtotal); // (20 + 2x4) x 2
        Assert.Equal(61m, order.Total);
        Assert.Equal(["Cebola"], order.Items[0].RemovedIngredients);
        Assert.StartsWith("https://wa.me/5511999999999?text=", result.Value.WhatsAppUrl);
    }

    [Fact]
    public async Task Order_numbers_increase_per_store()
    {
        await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = burger.Id }));
        var second = await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = burger.Id }));
        Assert.Equal(2, second.Value!.Order.Number);
    }

    [Fact]
    public async Task Stock_is_decremented_and_overselling_is_rejected()
    {
        var ok = await service.PlaceOrderAsync("loja", Request(
            new CartLine { ProductId = soda.Id, Quantity = 1 },
            new CartLine { ProductId = soda.Id, Quantity = 1 },
            new CartLine { ProductId = burger.Id }));
        Assert.True(ok.Succeeded, string.Join("; ", ok.Errors));

        await using (var db = factory.CreateDbContext())
            Assert.Equal(1, (await db.Products.FindAsync(soda.Id))!.StockQuantity);

        var tooMany = await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = soda.Id, Quantity = 2 }));
        Assert.False(tooMany.Succeeded);
        Assert.Contains(tooMany.Errors, e => e.Contains("Só temos 1"));
    }

    [Theory]
    [InlineData(OrderStatus.Sent, OrderStatus.Confirmed, false)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Completed, false)]
    [InlineData(OrderStatus.Sent, OrderStatus.Completed, false)]
    [InlineData(OrderStatus.Completed, OrderStatus.Canceled, false)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Sent, true)]
    [InlineData(OrderStatus.Completed, OrderStatus.Confirmed, true)]
    [InlineData(OrderStatus.Canceled, OrderStatus.Sent, true)]
    [InlineData(OrderStatus.Canceled, OrderStatus.Completed, true)]
    public void Only_going_back_counts_as_backward(OrderStatus from, OrderStatus to, bool backward) =>
        Assert.Equal(backward, OrderFlow.IsBackward(from, to));

    [Fact]
    public async Task Going_back_needs_a_reason_and_everything_goes_to_history()
    {
        var id = (await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = burger.Id }))).Value!.Order.Id;

        Assert.True((await service.SetStatusAsync(store.Id, id, OrderStatus.Completed, changedBy: "Dono")).Succeeded);

        var noReason = await service.SetStatusAsync(store.Id, id, OrderStatus.Confirmed, "  ");
        Assert.False(noReason.Succeeded);
        Assert.Contains("motivo", noReason.Errors[0]);
        Assert.False((await service.SetStatusAsync(store.Id, id, OrderStatus.Confirmed, new string('x', 301))).Succeeded);

        Assert.True((await service.SetStatusAsync(store.Id, id, OrderStatus.Confirmed, " faltou o refri ", "Dono")).Succeeded);

        var order = (await service.ListAsync(store.Id)).Single();
        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.Collection(order.StatusHistory,
            h => { Assert.Equal((OrderStatus.Sent, OrderStatus.Completed), (h.From, h.To)); Assert.Null(h.Reason); Assert.Equal("Dono", h.ChangedBy); },
            h => { Assert.Equal((OrderStatus.Completed, OrderStatus.Confirmed), (h.From, h.To)); Assert.Equal("faltou o refri", h.Reason); });
    }

    [Fact]
    public async Task Delivery_zip_code_is_validated_formatted_and_sent_to_whatsapp()
    {
        var bad = Request(new CartLine { ProductId = burger.Id });
        bad.Address.ZipCode = "1402";
        Assert.Contains((await service.PlaceOrderAsync("loja", bad)).Errors, e => e.Contains("CEP inválido"));

        var good = Request(new CartLine { ProductId = burger.Id });
        good.Address.ZipCode = "14025000";
        var placed = (await service.PlaceOrderAsync("loja", good)).Value!;
        Assert.Equal("14025-000", placed.Order.Address!.ZipCode);
        Assert.Contains("CEP 14025-000", Uri.UnescapeDataString(placed.WhatsAppUrl));
    }

    [Fact]
    public async Task Canceling_needs_a_reason()
    {
        var id = (await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = burger.Id }))).Value!.Order.Id;

        var noReason = await service.SetStatusAsync(store.Id, id, OrderStatus.Canceled);
        Assert.False(noReason.Succeeded);
        Assert.Equal("Para cancelar, escreva o motivo.", noReason.Errors[0]);

        Assert.True((await service.SetStatusAsync(store.Id, id, OrderStatus.Canceled, "cliente desistiu", "Dono")).Succeeded);
        var h = Assert.Single((await service.ListAsync(store.Id)).Single().StatusHistory);
        Assert.Equal("cliente desistiu", h.Reason);
    }

    [Fact]
    public async Task Reactivating_a_canceled_order_needs_a_reason()
    {
        var id = (await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = soda.Id, Quantity = 2 }))).Value!.Order.Id;
        await service.SetStatusAsync(store.Id, id, OrderStatus.Canceled, "cliente desistiu");

        Assert.False((await service.SetStatusAsync(store.Id, id, OrderStatus.Sent)).Succeeded);
        Assert.True((await service.SetStatusAsync(store.Id, id, OrderStatus.Sent, "cancelei sem querer")).Succeeded);

        await using var db = factory.CreateDbContext();
        Assert.Equal(1, (await db.Products.FindAsync(soda.Id))!.StockQuantity); // 3 - 2: reservou de novo
    }

    [Fact]
    public async Task Canceling_restores_stock()
    {
        var placed = await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = soda.Id, Quantity = 2 }));
        var result = await service.SetStatusAsync(store.Id, placed.Value!.Order.Id, OrderStatus.Canceled, "cliente desistiu");
        Assert.True(result.Succeeded);

        await using var db = factory.CreateDbContext();
        Assert.Equal(3, (await db.Products.FindAsync(soda.Id))!.StockQuantity);
    }

    [Fact]
    public async Task Addon_above_max_is_rejected()
    {
        var result = await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = burger.Id, Addons = { [bacon.Id] = 3 } }));
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Product_from_another_store_is_rejected()
    {
        var result = await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = Guid.NewGuid() }));
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Closed_store_minimum_order_and_payment_are_enforced()
    {
        var belowMinimum = await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = soda.Id }));
        Assert.Contains(belowMinimum.Errors, e => e.Contains("Pedido mínimo"));

        var badPayment = Request(new CartLine { ProductId = burger.Id });
        badPayment.PaymentMethod = PaymentMethods.MealVoucher;
        Assert.False((await service.PlaceOrderAsync("loja", badPayment)).Succeeded);

        await using (var db = factory.CreateDbContext())
        {
            (await db.Stores.FindAsync(store.Id))!.IsOpen = false;
            await db.SaveChangesAsync();
        }
        var closed = await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = burger.Id }));
        Assert.Contains(closed.Errors, e => e.Contains("fechada"));
    }

    [Fact]
    public async Task Delivery_requires_address()
    {
        var req = Request(new CartLine { ProductId = burger.Id });
        req.Address = new DeliveryAddress();
        Assert.False((await service.PlaceOrderAsync("loja", req)).Succeeded);

        req.Fulfillment = FulfillmentType.Pickup;
        Assert.True((await service.PlaceOrderAsync("loja", req)).Succeeded);
    }

    private async Task EnableDineInAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var s = await db.Stores.SingleAsync();
        s.AcceptsDineIn = true;
        await db.SaveChangesAsync();
    }

    private PlaceOrderRequest TableRequest(string? table, params CartLine[] lines) => new()
    {
        CustomerName = "Bia",
        CustomerPhone = "",
        Fulfillment = FulfillmentType.DineIn,
        TableNumber = table,
        PaymentMethod = PaymentMethods.None,
        Items = lines.ToList(),
    };

    [Fact]
    public async Task Table_order_is_refused_when_store_does_not_accept_it()
    {
        var result = await service.PlaceOrderAsync("loja", TableRequest("5", new CartLine { ProductId = burger.Id }));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Contains("mesa"));
    }

    [Fact]
    public async Task Table_order_needs_no_phone_address_payment_or_minimum()
    {
        await EnableDineInAsync();

        // Refri (R$ 6) fica abaixo do pedido mínimo de R$ 10, que só vale para delivery/retirada.
        var result = await service.PlaceOrderAsync("loja", TableRequest(" 5 ", new CartLine { ProductId = soda.Id }));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        var order = result.Value!.Order;
        Assert.Equal("5", order.TableNumber);
        Assert.Null(order.Address);
        Assert.Equal(0m, order.DeliveryFee);
        Assert.Equal(6m, order.Total);
        var text = Uri.UnescapeDataString(result.Value.WhatsAppUrl);
        Assert.Contains("MESA 5", text);
        Assert.Contains("No final, no caixa", text);
    }

    [Fact]
    public async Task Table_order_requires_table_number_and_valid_optional_phone()
    {
        await EnableDineInAsync();

        var noTable = await service.PlaceOrderAsync("loja", TableRequest(null, new CartLine { ProductId = burger.Id }));
        Assert.Contains(noTable.Errors, e => e.Contains("número da mesa"));

        var badPhone = TableRequest("3", new CartLine { ProductId = burger.Id });
        badPhone.CustomerPhone = "123";
        Assert.Contains((await service.PlaceOrderAsync("loja", badPhone)).Errors, e => e.Contains("telefone"));
    }

    [Fact]
    public async Task Counter_order_works_with_store_closed_and_below_minimum()
    {
        await using (var db = await factory.CreateDbContextAsync())
        {
            var s = await db.Stores.SingleAsync();
            s.IsOpen = false;          // fechada para o online
            s.AcceptsPickup = false;   // não oferece retirada no cardápio
            await db.SaveChangesAsync();
        }

        var result = await service.PlaceCounterOrderAsync(store.Id, new PlaceOrderRequest
        {
            Fulfillment = FulfillmentType.Pickup,
            PaymentMethod = PaymentMethods.None,
            Items = [new CartLine { ProductId = soda.Id, Quantity = 1 }], // R$ 6, abaixo do mínimo de R$ 10
        });

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        var order = result.Value!.Order;
        Assert.Equal(OrderOrigin.Counter, order.Origin);
        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.Equal("Balcão", order.CustomerName);
        Assert.Equal(6m, order.Total);

        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(2, (await check.Products.SingleAsync(p => p.Id == soda.Id)).StockQuantity); // estoque descontado
    }

    [Fact]
    public async Task Counter_delivery_still_needs_phone_and_address()
    {
        var result = await service.PlaceCounterOrderAsync(store.Id, new PlaceOrderRequest
        {
            Fulfillment = FulfillmentType.Delivery,
            Items = [new CartLine { ProductId = burger.Id }],
        });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Contains("telefone"));
        Assert.Contains(result.Errors, e => e.Contains("rua"));
    }

    [Fact]
    public async Task Online_orders_are_marked_as_online()
    {
        var result = await service.PlaceOrderAsync("loja", Request(new CartLine { ProductId = burger.Id }));
        Assert.Equal(OrderOrigin.Online, result.Value!.Order.Origin);
        Assert.Equal(OrderStatus.Sent, result.Value.Order.Status);
    }
}
