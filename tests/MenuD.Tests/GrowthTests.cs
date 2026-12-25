using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

/// <summary>Funções do plano Completo: trazer de volta, peça também e análise de vendas.</summary>
public class GrowthTests
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private const string Ana = "11988887777", Bia = "11977776666";
    private readonly PooledDbContextFactory<AppDbContext> factory = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly FakeClock clock = new();
    private readonly GrowthService growth;
    private readonly Store store = new() { Slug = "loja", Name = "Loja", WhatsAppNumber = "5511999999999" };
    private readonly Store other = new() { Slug = "outra", Name = "Outra", WhatsAppNumber = "5511999999999" };
    private int number;

    public GrowthTests()
    {
        growth = new GrowthService(factory, new CustomerHistoryService(factory), clock);
        using var db = factory.CreateDbContext();
        db.AddRange(store, other);
        db.SaveChanges();
    }

    private void Order(string phone, int daysAgo, decimal total, Store? at = null, OrderStatus status = OrderStatus.Completed, params Guid[] products)
    {
        using var db = factory.CreateDbContext();
        db.Orders.Add(new Order
        {
            StoreId = (at ?? store).Id, Number = ++number, CustomerName = phone == Ana ? "Ana" : "Bia", PhoneKey = CustomerHabits.PhoneKey(phone),
            CreatedAt = clock.Now.AddDays(-daysAgo), Total = total, Status = status,
            Items = products.Select(p => new OrderItem { ProductId = p, ProductName = "x", Quantity = 1 }).ToList(),
        });
        db.SaveChanges();
    }

    [Fact]
    public void Only_the_top_plan_has_the_growth_tools() =>
        Assert.Equal([StorePlan.Completo], Plans.All.Where(p => p.Growth).Select(p => p.Plan));

    [Fact]
    public async Task Missing_customers_are_called_and_the_orders_they_bring_are_counted()
    {
        Order(Ana, 40, 50m);
        Order(Bia, 35, 80m);
        Order(Bia, 10, 999m, other); // outra loja não interfere
        Assert.Equal(["Bia", "Ana"], (await growth.ListMissingAsync(store.Id, 30)).Select(m => m.Customer.Name));
        Assert.Empty(await growth.ListMissingAsync(store.Id, 60));

        await growth.MarkCalledAsync(store.Id, Ana);
        Assert.NotNull((await growth.ListMissingAsync(store.Id, 30)).Single(m => m.Customer.Name == "Ana").CalledAt);
        Assert.Equal(new WinBackResult(1, 0, 0m), await growth.GetResultAsync(store.Id));

        clock.Now = clock.Now.AddDays(3);
        await growth.MarkCalledAsync(store.Id, Ana); // chamou de novo: o pedido não conta em dobro
        clock.Now = clock.Now.AddDays(3);
        Order(Ana, 1, 70m);
        Order(Ana, 1, 30m, status: OrderStatus.Canceled);
        Order(Bia, 1, 90m); // voltou sozinha: não entra
        Assert.Equal(new WinBackResult(1, 1, 70m), await growth.GetResultAsync(store.Id));
        Assert.Empty(await growth.ListMissingAsync(store.Id, 30));
    }

    [Fact]
    public async Task Orders_long_after_the_message_are_not_credited_and_the_customer_returns_to_the_list()
    {
        Order(Ana, 40, 50m);
        await growth.MarkCalledAsync(store.Id, Ana);
        clock.Now = clock.Now.AddDays(31);
        Assert.Null(Assert.Single(await growth.ListMissingAsync(store.Id, 30)).CalledAt);
        Order(Ana, 0, 70m);
        Assert.Equal(new WinBackResult(1, 0, 0m), await growth.GetResultAsync(store.Id));
    }

    [Fact]
    public async Task Customer_who_asked_not_to_be_called_leaves_the_list()
    {
        Order(Ana, 40, 50m);
        await growth.StopContactAsync(store.Id, Ana);
        Assert.Empty(await growth.ListMissingAsync(store.Id, 30));
        Assert.Equal("Ana", Assert.Single(await growth.ListStoppedAsync(store.Id)).Name);
        Assert.Equal(0, (await growth.GetResultAsync(store.Id)).Called);
        await growth.AllowContactAsync(store.Id, Ana);
        Assert.Single(await growth.ListMissingAsync(store.Id, 30));
    }

    [Fact]
    public async Task Suggestions_follow_what_is_bought_together_and_skip_the_same_category()
    {
        Guid food = Guid.NewGuid(), drinks = Guid.NewGuid();
        Product New(string name, Guid category, bool active = true) => new() { Name = name, CategoryId = category, IsActive = active };
        var (burger, bacon, juice, soda, gone) = (New("X-Burger", food), New("X-Bacon", food), New("Suco", drinks), New("Refri", drinks), New("Fora", drinks, false));
        var menu = new[] { burger, bacon, juice, soda, gone }.ToDictionary(p => p.Id);
        for (var i = 0; i < 3; i++) Order(Ana, 5, 10m, null, OrderStatus.Completed, bacon.Id, soda.Id);
        for (var i = 0; i < 2; i++) Order(Ana, 5, 10m, null, OrderStatus.Completed, burger.Id, juice.Id, bacon.Id, gone.Id);
        Order(Ana, 5, 10m, other, OrderStatus.Completed, burger.Id, soda.Id);

        var ranked = await growth.RankSuggestionsAsync(store.Id, new[] { burger.Id });
        Assert.DoesNotContain(burger.Id, ranked);
        Assert.Equal(["Suco", "Refri"], Suggestions.Pick(ranked, menu, [burger]).Select(p => p.Name));
        Assert.Empty(Suggestions.Pick(ranked, menu, [burger, juice]));
        Assert.Empty(await growth.RankSuggestionsAsync(Guid.NewGuid(), new[] { burger.Id }));
    }

    [Theory]
    [InlineData("2026-12-14", "2026-12-20", "2026-12-07", "2026-12-13")] // 7 dias
    [InlineData("2026-12-01", "2026-12-20", "2026-11-01", "2026-11-20")] // este mês até hoje
    [InlineData("2026-03-01", "2026-03-31", "2026-02-01", "2026-02-28")] // mês inteiro
    [InlineData("2026-02-01", "2026-02-28", "2026-01-01", "2026-01-31")]
    [InlineData("2026-12-01", "2026-12-30", "2026-11-01", "2026-11-30")]
    public void Previous_period(string from, string to, string beforeFrom, string beforeTo) =>
        Assert.Equal((DateOnly.Parse(beforeFrom), DateOnly.Parse(beforeTo)), SalesDetails.PreviousPeriod(DateOnly.Parse(from), DateOnly.Parse(to)));

    [Fact]
    public void Details_split_sales_and_the_sheet_is_safe_to_open()
    {
        Order New(OrderOrigin origin, string? by, decimal total, bool suggested = false, OrderStatus status = OrderStatus.Completed) => new()
        {
            Number = ++number, CreatedAt = clock.Now, Origin = origin, CreatedBy = by, Total = total, Status = status, PaymentMethod = PaymentMethods.Pix,
            CustomerName = "=1+1;\"Ana\"", Items = [new OrderItem { ProductName = "Suco", UnitPrice = total, Quantity = 1, FromSuggestion = suggested }],
        };
        Order[] orders = [New(OrderOrigin.Counter, "Rui", 10m), New(OrderOrigin.Counter, "Rui", 5m), New(OrderOrigin.Online, null, 1234.5m, true), New(OrderOrigin.Online, null, 99m, true, OrderStatus.Canceled)];
        var today = Billing.Today(clock.Now);
        var details = SalesDetails.Build(orders, ReportService.Build([], today, today));
        Assert.Equal(new ChannelSales("Rui", 2, 15m), Assert.Single(details.Attendants));
        Assert.Equal((1, 1234.5m), (details.SuggestedItems, details.SuggestedRevenue));
        Assert.Equal("Pix", Assert.Single(details.Payments).Channel);
        Assert.Null(SalesDetails.Change(10, 0));
        Assert.Equal(-50, SalesDetails.Change(5, 10));

        var csv = SalesDetails.ToCsv(orders);
        Assert.Equal(Encoding.UTF8.GetPreamble(), csv[..3]);
        var lines = Encoding.UTF8.GetString(csv[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);
        Assert.Contains("\"'=1+1;\"\"Ana\"\"\"", lines[1]);
        Assert.Contains(";1234,50;", lines[3]);
    }
}
