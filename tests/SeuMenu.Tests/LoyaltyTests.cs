using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using SeuMenu.Domain;
using SeuMenu.Infrastructure.Data;
using SeuMenu.Infrastructure.Services;

namespace SeuMenu.Tests;

public class LoyaltyTests
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly PooledDbContextFactory<AppDbContext> factory;
    private readonly FakeClock clock = new();
    private readonly OrderService orders;
    private readonly LoyaltyService loyalty;
    private readonly Store store;
    private readonly Product burger;

    public LoyaltyTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        factory = new PooledDbContextFactory<AppDbContext>(options);
        orders = new OrderService(factory, clock);
        loyalty = new LoyaltyService(factory, clock);

        store = new Store
        {
            Slug = "loja", Name = "Loja", WhatsAppNumber = "5511999999999",
            LoyaltyEnabled = true, LoyaltyStampsRequired = 3, LoyaltyReward = "1 X-Burger", LoyaltyMinOrder = 15m,
        };
        var cat = new Category { StoreId = store.Id, Name = "Lanches" };
        burger = new Product { StoreId = store.Id, CategoryId = cat.Id, Name = "X-Burger", Price = 20m };

        using var db = factory.CreateDbContext();
        db.Stores.Add(store);
        db.Categories.Add(cat);
        db.Products.Add(burger);
        db.SaveChanges();
    }

    private static PlaceOrderRequest Counter(string? code = null, bool useReward = false, int qty = 1, Guid? productId = null) => new()
    {
        Fulfillment = FulfillmentType.Pickup,
        PaymentMethod = PaymentMethods.None,
        LoyaltyCode = code,
        UseReward = useReward,
        Items = [new CartLine { ProductId = productId ?? Guid.Empty, Quantity = qty }],
    };

    private async Task<Order> PlaceCounter(string? code, bool useReward = false)
    {
        var r = await orders.PlaceCounterOrderAsync(store.Id, Counter(code, useReward, productId: burger.Id));
        Assert.True(r.Succeeded, string.Join("; ", r.Errors));
        return r.Value!.Order;
    }

    private async Task Complete(Order o)
    {
        var r = await orders.SetStatusAsync(store.Id, o.Id, OrderStatus.Completed);
        Assert.True(r.Succeeded, string.Join("; ", r.Errors));
    }

    private async Task<int> Stamps(Customer c) => (await loyalty.GetCardAsync(store.Id, c.Id))!.Stamps;

    [Fact]
    public async Task Google_sign_in_creates_account_once_with_six_digit_code()
    {
        var first = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana Souza");
        var again = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana S. Souza");
        var other = await loyalty.SignInWithGoogleAsync("g-2", "bia@x.com", null);

        Assert.Equal(first.Id, again.Id);
        Assert.Equal(first.Code, again.Code);
        Assert.Equal("Ana S. Souza", again.Name);
        Assert.Matches("^[1-9][0-9]{5}$", first.Code);
        Assert.NotEqual(first.Code, other.Code);
        Assert.Equal("bia", other.Name);
    }

    [Fact]
    public async Task Stamp_is_earned_only_when_order_is_completed()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana Souza");
        var order = await PlaceCounter(Loyalty.FormatCode(ana.Code));

        Assert.Equal(ana.Id, order.CustomerId);
        Assert.Equal(0, await Stamps(ana));

        await Complete(order);
        Assert.Equal(1, await Stamps(ana));

        // Completar de novo não dá selo em dobro; voltar o status tira o selo.
        await orders.SetStatusAsync(store.Id, order.Id, OrderStatus.Confirmed, "lançado errado");
        Assert.Equal(0, await Stamps(ana));
        await Complete(order);
        await Complete(order);
        Assert.Equal(1, await Stamps(ana));
    }

    [Fact]
    public async Task Orders_below_minimum_do_not_earn_stamps()
    {
        await using (var db = factory.CreateDbContext())
        {
            var s = await db.Stores.FirstAsync();
            s.LoyaltyMinOrder = 50m;
            await db.SaveChangesAsync();
        }
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        await Complete(await PlaceCounter(ana.Code));
        Assert.Equal(0, await Stamps(ana));
    }

    [Fact]
    public async Task Unknown_code_is_refused_and_card_lookup_shows_only_first_name()
    {
        var bad = await orders.PlaceCounterOrderAsync(store.Id, Counter("000-000", productId: burger.Id));
        Assert.False(bad.Succeeded);
        Assert.Contains("Carteirinha não encontrada", bad.Errors[0]);

        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana Souza");
        var card = await loyalty.FindByCodeAsync(store.Id, $" {ana.Code[..3]} {ana.Code[3..]} ");
        Assert.NotNull(card);
        Assert.Equal("Ana", card.FirstName);
        Assert.Equal(3, card.Required);
        Assert.Null(await loyalty.FindByCodeAsync(store.Id, "12"));
    }

    [Fact]
    public async Task Reward_uses_stamps_and_cancel_gives_them_back()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");

        var early = await orders.PlaceCounterOrderAsync(store.Id, Counter(ana.Code, useReward: true, productId: burger.Id));
        Assert.False(early.Succeeded);
        Assert.Contains("selos suficientes", early.Errors[0]);

        for (var i = 0; i < 4; i++) await Complete(await PlaceCounter(ana.Code));
        Assert.Equal(4, await Stamps(ana));
        Assert.True((await loyalty.GetCardAsync(store.Id, ana.Id))!.RewardAvailable);

        var rewardOrder = await PlaceCounter(ana.Code, useReward: true);
        Assert.Equal("1 X-Burger", rewardOrder.RewardRedeemed);
        Assert.Equal(1, await Stamps(ana));

        await orders.SetStatusAsync(store.Id, rewardOrder.Id, OrderStatus.Canceled, "cliente desistiu");
        Assert.Equal(4, await Stamps(ana));

        // Reativar o pedido volta a usar os selos.
        var back = await orders.SetStatusAsync(store.Id, rewardOrder.Id, OrderStatus.Confirmed, "cliente voltou");
        Assert.True(back.Succeeded);
        Assert.Equal(1, await Stamps(ana));
        Assert.Equal(1, (await loyalty.GetStatsAsync(store.Id)).RewardsRedeemed);
    }

    [Fact]
    public async Task Expired_stamps_do_not_count()
    {
        await using (var db = factory.CreateDbContext())
        {
            var s = await db.Stores.FirstAsync();
            s.LoyaltyValidityDays = 30;
            await db.SaveChangesAsync();
        }
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        await Complete(await PlaceCounter(ana.Code));
        Assert.Equal(1, await Stamps(ana));

        clock.Now = clock.Now.AddDays(31);
        Assert.Equal(0, await Stamps(ana));
    }

    [Fact]
    public async Task Online_order_links_logged_customer_only_when_program_is_on()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        var request = new PlaceOrderRequest
        {
            CustomerName = "Ana", CustomerPhone = "11988887777", Fulfillment = FulfillmentType.Pickup,
            PaymentMethod = PaymentMethods.Pix, CustomerId = ana.Id,
            Items = [new CartLine { ProductId = burger.Id }],
        };
        var linked = await orders.PlaceOrderAsync("loja", request);
        Assert.Equal(ana.Id, linked.Value!.Order.CustomerId);

        // Cliente que não existe (ou conta excluída) é ignorado.
        request.CustomerId = Guid.NewGuid();
        Assert.Null((await orders.PlaceOrderAsync("loja", request)).Value!.Order.CustomerId);

        await loyalty.SaveSettingsAsync(store.Id, new LoyaltySettings { Enabled = false, StampsRequired = 3 });
        request.CustomerId = ana.Id;
        Assert.Null((await orders.PlaceOrderAsync("loja", request)).Value!.Order.CustomerId);
    }

    [Fact]
    public async Task Deleting_account_removes_stamps_and_unlinks_orders()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        var order = await PlaceCounter(ana.Code);
        await Complete(order);

        await loyalty.DeleteCustomerAsync(ana.Id);

        await using var db = factory.CreateDbContext();
        Assert.False(await db.Customers.AnyAsync());
        Assert.False(await db.LoyaltyStamps.AnyAsync());
        Assert.Null((await db.Orders.FirstAsync(o => o.Id == order.Id)).CustomerId);
    }

    [Fact]
    public async Task Wallet_lists_stores_with_stamps_and_the_store_the_customer_came_from()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        Assert.Empty(await loyalty.GetWalletAsync(ana.Id));

        var fromStore = Assert.Single(await loyalty.GetWalletAsync(ana.Id, "loja"));
        Assert.Equal(0, fromStore.Stamps);

        await Complete(await PlaceCounter(ana.Code));
        var card = Assert.Single(await loyalty.GetWalletAsync(ana.Id));
        Assert.Equal(1, card.Stamps);
        Assert.Equal("1 X-Burger", card.Reward);
    }

    [Theory]
    [InlineData(true, 3, "", 0, 0, "Informe o prêmio")]
    [InlineData(true, 1, "Pastel", 0, 0, "selos deve ser entre")]
    [InlineData(true, 3, "Pastel", -1, 0, "não pode ser negativo")]
    [InlineData(true, 3, "Pastel", 0, 9999, "validade")]
    public async Task Settings_are_validated(bool enabled, int stamps, string reward, decimal min, int days, string error)
    {
        var r = await loyalty.SaveSettingsAsync(store.Id, new LoyaltySettings
            { Enabled = enabled, StampsRequired = stamps, Reward = reward, MinOrder = min, ValidityDays = days });
        Assert.False(r.Succeeded);
        Assert.Contains(r.Errors, e => e.Contains(error));
    }
}
