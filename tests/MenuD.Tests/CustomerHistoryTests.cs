using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;
using MenuD.Web.Components.Pages.Storefront;

namespace MenuD.Tests;

/// <summary>Histórico do cliente e "o de sempre".</summary>
public class CustomerHistoryTests
{
    private static readonly Guid Burger = Guid.NewGuid(), Fries = Guid.NewGuid(), Soda = Guid.NewGuid();
    private readonly PooledDbContextFactory<AppDbContext> factory = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private int number;

    private static OrderItem Item(Guid product, int qty = 1, string? without = null) => new()
    {
        ProductId = product, ProductName = product == Burger ? "Burger" : product == Fries ? "Batata" : "Refri", Quantity = qty, UnitPrice = 10m,
        RemovedIngredients = without is null ? [] : [without],
    };

    private Order Order(Guid store, string phone, params OrderItem[] items)
    {
        var o = new Order
        {
            StoreId = store, Number = ++number, CustomerName = "Ana", CustomerPhone = phone, PhoneKey = CustomerHabits.PhoneKey(phone),
            CreatedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddDays(number), Items = items.ToList(),
        };
        o.RecalculateTotals(0);
        return o;
    }

    [Theory]
    [InlineData("(11) 99999-8888", "11999998888")]
    [InlineData("+55 11 99999-8888", "11999998888")]
    [InlineData("011 99999-8888", "11999998888")]
    [InlineData("(55) 3222-1111", "5532221111")] // DDD 55 não é o código do país
    [InlineData("(55) 99999-8888", "55999998888")]
    [InlineData("99999-8888", null)]
    [InlineData(null, null)]
    public void Phone_is_recognized_in_any_format(string? phone, string? key) => Assert.Equal(key, CustomerHabits.PhoneKey(phone));

    [Fact]
    public void Repeated_order_is_the_usual_even_in_another_sequence()
    {
        var usual = CustomerHabits.Usual([
            Order(default, "", Item(Fries, 2)),
            Order(default, "", Item(Soda), Item(Burger, 1, "cebola")),
            Order(default, "", Item(Burger, 1, "Cebola"), Item(Soda)),
        ])!;
        Assert.Equal(UsualKind.SameOrder, usual.Kind);
        Assert.Equal((2, 3), (usual.Times, usual.OutOf));
        Assert.Equal(2, usual.Items.Count);
    }

    [Fact]
    public void Item_present_in_half_of_the_orders_is_frequent_and_options_matter()
    {
        var usual = CustomerHabits.Usual([
            Order(default, "", Item(Burger), Item(Fries)),
            Order(default, "", Item(Burger), Item(Soda)),
            Order(default, "", Item(Burger, 1, "cebola")),
        ])!;
        Assert.Equal(UsualKind.FrequentItems, usual.Kind);
        Assert.Equal(Burger, Assert.Single(usual.Items).ProductId);
        Assert.Empty(usual.Items[0].RemovedIngredients);
    }

    [Fact]
    public void Nothing_repeated_or_only_canceled_has_no_usual()
    {
        Assert.Null(CustomerHabits.Usual([Order(default, "", Item(Burger))]));
        Assert.Null(CustomerHabits.Usual([Order(default, "", Item(Burger)), Order(default, "", Item(Fries))]));
        var canceled = Order(default, "", Item(Burger));
        canceled.Status = OrderStatus.Canceled;
        Assert.Null(CustomerHabits.Usual([Order(default, "", Item(Burger)), canceled]));
    }

    [Fact]
    public async Task History_is_only_from_the_same_store_and_ignores_canceled()
    {
        Guid mine = Guid.NewGuid(), other = Guid.NewGuid();
        var first = Order(mine, "11999998888", Item(Burger));
        var latest = Order(mine, "+55 (11) 99999-8888", Item(Burger));
        latest.CustomerName = "José Silva";
        first.Address = new() { Street = "Rua Mário Fabrri", Number = "562", Neighborhood = "Jardim Aeroporto", ZipCode = "14025-000" }; // o mais novo foi na mesa
        var canceled = Order(mine, "11999998888", Item(Fries));
        canceled.Status = OrderStatus.Canceled;
        await using (var db = factory.CreateDbContext())
        {
            db.Orders.AddRange(first, latest, canceled, Order(other, "11999998888", Item(Soda)), Order(mine, "", Item(Soda)));
            await db.SaveChangesAsync();
        }
        var service = new CustomerHistoryService(factory);

        var customer = Assert.Single(await service.ListAsync(mine));
        Assert.Equal(("11999998888", "José Silva", 2, 20m), (customer.PhoneKey, customer.Name, customer.Orders, customer.Spent));

        var history = (await service.GetAsync(mine, "(11) 99999-8888"))!;
        Assert.Equal([latest.Number, first.Number], history.Orders.Select(o => o.Number));
        Assert.Equal(UsualKind.SameOrder, history.Usual!.Kind);
        Assert.Null(await service.GetAsync(mine, "11911112222"));

        Assert.Single(CustomerHistoryService.Search([customer], "jose"));
        Assert.Single(CustomerHistoryService.Search([customer], "99999-88"));
        Assert.Empty(CustomerHistoryService.Search([customer], "maria"));

        Assert.Equal("562", customer.Address?.Number);
        Assert.Equal("562", history.Summary.Address?.Number);
        foreach (var term in new[] { "mario fabrri 562", "562", "jd aeroporto", "14025000", "14025-000", "jose", "99999-88", "" })
            Assert.Single(CustomerHistoryService.SearchWithAddress([customer], term));
        Assert.Empty(CustomerHistoryService.SearchWithAddress([customer], "14025-001"));
        Assert.Empty(CustomerHistoryService.SearchWithAddress([customer], "rua xv"));
        // No Novo pedido o campo é o nome: uma pessoa chamada Mário não pode virar quem mora na Rua Mário.
        Assert.Empty(CustomerHistoryService.Search([customer], "mario"));
    }

    [Fact]
    public void Old_item_comes_back_with_todays_price_and_reports_what_is_gone()
    {
        var product = new Product
        {
            Id = Burger, Name = "Burger", Price = 25m, Ingredients = [new() { Name = "Cebola" }],
            Addons = [new() { Name = "Bacon", Price = 4m, MaxQuantity = 2 }],
        };
        var products = new Dictionary<Guid, Product> { [Burger] = product };
        var old = Item(Burger, 2, "cebola");
        old.Addons = [new() { Name = "Bacon", Quantity = 1, UnitPrice = 1m }, new() { Name = "Ovo", Quantity = 1 }];

        var item = CartItem.FromOrderItem(old, products, out var missing)!;
        Assert.Equal(58m, item.LineTotal);
        Assert.Single(item.RemovedIngredientIds);
        Assert.Equal(["1x Ovo"], missing);
        Assert.Null(CartItem.FromOrderItem(Item(Fries), products, out _));

        product.Sizes = [new() { Name = "Grande", Price = 30m }];
        Assert.Null(CartItem.FromOrderItem(old, products, out _)); // agora precisa escolher o tamanho
    }
}
