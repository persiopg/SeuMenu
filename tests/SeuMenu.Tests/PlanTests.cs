using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using SeuMenu.Domain;
using SeuMenu.Infrastructure.Data;
using SeuMenu.Infrastructure.Services;

namespace SeuMenu.Tests;

public class PlanTests
{
    private readonly PooledDbContextFactory<AppDbContext> factory = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly Category category;
    private readonly Store store;

    public PlanTests()
    {
        store = new Store
        {
            Slug = "loja", Name = "Loja", WhatsAppNumber = "5511999999999", AcceptsDineIn = true,
            LoyaltyEnabled = true, LoyaltyReward = "1 X-Burger",
        };
        category = new Category { StoreId = store.Id, Name = "Lanches" };
        using var db = factory.CreateDbContext();
        db.Stores.Add(store);
        db.Categories.Add(category);
        db.SaveChanges();
    }

    private Product NewProduct(bool active = true) =>
        new() { StoreId = store.Id, CategoryId = category.Id, Name = "Item", Price = 20m, IsActive = active };

    private void SetPlan(StorePlan plan)
    {
        using var db = factory.CreateDbContext();
        db.Stores.Single().Plan = plan;
        db.SaveChanges();
    }

    private List<Product> Fill(int count)
    {
        var products = Enumerable.Range(0, count).Select(_ => NewProduct()).ToList();
        using var db = factory.CreateDbContext();
        db.Products.AddRange(products);
        db.SaveChanges();
        return products;
    }

    [Theory]
    [InlineData(StorePlan.Essencial, 120, 90, false, false)]
    [InlineData(StorePlan.Salao, 200, 170, true, false)]
    [InlineData(StorePlan.Completo, 300, 250, true, true)]
    public void Each_plan_has_its_price_and_features(StorePlan plan, int monthly, int yearly, bool dineIn, bool loyalty)
    {
        var info = Plans.Get(plan);
        Assert.Equal(monthly, info.PricePerMonth(BillingCycle.Monthly));
        Assert.Equal(yearly, info.PricePerMonth(BillingCycle.Yearly));

        var s = new Store { Plan = plan, AcceptsDineIn = true, LoyaltyEnabled = true };
        Assert.Equal(dineIn, s.DineInActive);
        Assert.Equal(loyalty, s.LoyaltyActiveAt(DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Only_visible_products_count_towards_the_limit()
    {
        var catalog = new CatalogService(factory);
        var existing = Fill(30);

        Assert.False((await catalog.SaveProductAsync(store.Id, NewProduct())).Succeeded);

        var hidden = NewProduct(active: false);
        Assert.True((await catalog.SaveProductAsync(store.Id, hidden)).Succeeded);
        Assert.False((await catalog.SetProductActiveAsync(store.Id, hidden.Id, true)).Succeeded);
        hidden.IsActive = true;
        Assert.False((await catalog.SaveProductAsync(store.Id, hidden)).Succeeded);

        // Abrindo uma vaga, o outro entra; e o que já está visível continua editável.
        Assert.True((await catalog.SetProductActiveAsync(store.Id, existing[0].Id, false)).Succeeded);
        Assert.True((await catalog.SetProductActiveAsync(store.Id, hidden.Id, true)).Succeeded);
        existing[1].Name = "Novo nome";
        Assert.True((await catalog.SaveProductAsync(store.Id, existing[1])).Succeeded);

        SetPlan(StorePlan.Salao);
        Assert.True((await catalog.SaveProductAsync(store.Id, NewProduct())).Succeeded);
    }

    [Fact]
    public async Task Top_plan_has_no_product_limit()
    {
        SetPlan(StorePlan.Completo);
        Fill(150);
        Assert.True((await new CatalogService(factory).SaveProductAsync(store.Id, NewProduct())).Succeeded);
    }

    [Theory]
    [InlineData(StorePlan.Essencial, false)]
    [InlineData(StorePlan.Salao, true)]
    public async Task Table_orders_need_the_plan_online_and_at_the_counter(StorePlan plan, bool allowed)
    {
        SetPlan(plan);
        var product = Fill(1)[0];
        var orders = new OrderService(factory);
        PlaceOrderRequest Table() => new()
        {
            CustomerName = "Ana", Fulfillment = FulfillmentType.DineIn, TableNumber = "4",
            Items = [new CartLine { ProductId = product.Id, Quantity = 1 }],
        };

        Assert.Equal(allowed, (await orders.PlaceOrderAsync("loja", Table())).Succeeded);
        Assert.Equal(allowed, (await orders.PlaceCounterOrderAsync(store.Id, Table())).Succeeded);
    }

    [Theory]
    [InlineData(StorePlan.Salao, false)]
    [InlineData(StorePlan.Completo, true)]
    public async Task Loyalty_needs_the_top_plan(StorePlan plan, bool allowed)
    {
        SetPlan(plan);
        var result = await new LoyaltyService(factory, TimeProvider.System)
            .SaveSettingsAsync(store.Id, new LoyaltySettings { Enabled = true, StampsRequired = 10, Reward = "1 X-Burger" });
        Assert.Equal(allowed, result.Succeeded);
    }

    [Fact]
    public async Task Store_owner_cannot_change_the_plan()
    {
        var input = new Store { WhatsAppNumber = "5511999999999", Plan = StorePlan.Completo };
        Assert.True((await new StoreService(factory).SaveSettingsAsync(store.Id, input)).Succeeded);
        using var db = factory.CreateDbContext();
        Assert.Equal(StorePlan.Essencial, db.Stores.Single().Plan);
    }
}
