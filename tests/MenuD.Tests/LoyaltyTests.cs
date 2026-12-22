using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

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
            Slug = "loja", Name = "Loja", Plan = StorePlan.Completo, WhatsAppNumber = "5511999999999",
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
        Assert.Equal("Ana Souza", again.Name); // o nome do Google só vale na criação; depois o cliente corrige em "Meus dados"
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

    // ---------- Meus dados ----------

    private static DeliveryAddress Addr(string street = "Rua A") => new() { Street = street, Number = "10", Neighborhood = "Centro" };

    [Fact]
    public async Task Contact_is_validated_and_survives_next_google_login()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");

        Assert.False((await loyalty.SaveContactAsync(ana.Id, " ", "119")).Succeeded);
        Assert.True((await loyalty.SaveContactAsync(ana.Id, "Ana Paula", "(11) 98888-7777")).Succeeded);
        await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana do Google");

        var profile = await loyalty.GetProfileAsync(ana.Id);
        Assert.Equal("Ana Paula", profile!.Name);
        Assert.Equal("(11) 98888-7777", profile.Phone);
    }

    [Fact]
    public async Task Addresses_are_limited_validated_and_only_the_owner_changes_them()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        var bia = await loyalty.SignInWithGoogleAsync("g-2", "bia@x.com", "Bia");

        Assert.False((await loyalty.SaveAddressAsync(ana.Id, null, "Casa", new DeliveryAddress())).Succeeded);
        Assert.False((await loyalty.SaveAddressAsync(ana.Id, null, " ", Addr())).Succeeded);
        var home = (await loyalty.SaveAddressAsync(ana.Id, null, "Casa", Addr())).Value!;
        for (var i = 1; i < CustomerAddress.MaxPerCustomer; i++)
            Assert.True((await loyalty.SaveAddressAsync(ana.Id, null, $"End {i}", Addr())).Succeeded);
        Assert.False((await loyalty.SaveAddressAsync(ana.Id, null, "Mais um", Addr())).Succeeded);

        // Outra pessoa não edita nem apaga.
        Assert.False((await loyalty.SaveAddressAsync(bia.Id, home.Id, "Minha", Addr("Rua B"))).Succeeded);
        await loyalty.DeleteAddressAsync(bia.Id, home.Id);
        Assert.Equal(CustomerAddress.MaxPerCustomer, (await loyalty.GetProfileAsync(ana.Id))!.Addresses.Count);

        Assert.True((await loyalty.SaveAddressAsync(ana.Id, home.Id, "Casa nova", Addr("Rua C"))).Succeeded);
        await loyalty.DeleteAddressAsync(ana.Id, home.Id);
        var left = (await loyalty.GetProfileAsync(ana.Id))!.Addresses;
        Assert.Equal(CustomerAddress.MaxPerCustomer - 1, left.Count);
        Assert.DoesNotContain(left, a => a.Id == home.Id);
    }

    [Fact]
    public async Task First_order_fills_phone_and_address_but_never_replaces_saved_ones()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        await using (var db = factory.CreateDbContext())
        {
            var s = await db.Stores.FirstAsync(x => x.Id == store.Id);
            s.AcceptsDelivery = true;
            s.DeliveryFee = 5m;
            await db.SaveChangesAsync();
        }
        PlaceOrderRequest Delivery(string phone, string street) => new()
        {
            CustomerName = "Ana", CustomerPhone = phone, Fulfillment = FulfillmentType.Delivery, Address = Addr(street),
            PaymentMethod = PaymentMethods.Pix, CustomerId = ana.Id, Items = [new CartLine { ProductId = burger.Id }],
        };

        var first = await orders.PlaceOrderAsync("loja", Delivery("11911111111", "Rua Um"));
        Assert.True(first.Succeeded, string.Join("; ", first.Errors));
        Assert.True((await orders.PlaceOrderAsync("loja", Delivery("11922222222", "Rua Dois"))).Succeeded);

        var profile = (await loyalty.GetProfileAsync(ana.Id))!;
        Assert.Equal("(11) 91111-1111", profile.Phone);
        Assert.Equal("Rua Um", Assert.Single(profile.Addresses).Address.Street);
    }

    [Fact]
    public async Task Profile_lists_only_my_orders_newest_first_with_the_store()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        var bia = await loyalty.SignInWithGoogleAsync("g-2", "bia@x.com", "Bia");
        PlaceOrderRequest Mine(Guid who) => new()
        {
            CustomerName = "X", CustomerPhone = "11988887777", Fulfillment = FulfillmentType.Pickup,
            PaymentMethod = PaymentMethods.Pix, CustomerId = who, Items = [new CartLine { ProductId = burger.Id, Quantity = 2 }],
        };
        var first = (await orders.PlaceOrderAsync("loja", Mine(ana.Id))).Value!.Order;
        clock.Now = clock.Now.AddMinutes(5);
        var second = (await orders.PlaceOrderAsync("loja", Mine(ana.Id))).Value!.Order;
        await orders.PlaceOrderAsync("loja", Mine(bia.Id));
        await Complete(first);

        var list = await loyalty.GetOrdersAsync(ana.Id);

        Assert.Equal([second.Id, first.Id], list.Select(o => o.Id));
        Assert.True(list[0].InProgress);
        Assert.False(list[1].InProgress);
        Assert.Equal("Loja", list[0].StoreName);
        Assert.Equal("loja", list[0].StoreSlug);
        Assert.Equal(2, list[0].Items);
    }

    [Fact]
    public async Task Deleting_the_account_erases_saved_data_and_unlinks_orders()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        await loyalty.SaveContactAsync(ana.Id, "Ana", "11988887777");
        await loyalty.SaveAddressAsync(ana.Id, null, "Casa", Addr());

        await loyalty.DeleteCustomerAsync(ana.Id);

        Assert.Null(await loyalty.GetProfileAsync(ana.Id));
        await using var db = factory.CreateDbContext();
        Assert.False(await db.CustomerAddresses.AnyAsync(a => a.CustomerId == ana.Id));
    }

    [Fact]
    public async Task Last_details_bring_latest_name_and_phone_but_address_only_from_this_store()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        Assert.Null(await orders.LastDetailsAsync(ana.Id, store.Id));

        var otherStore = Guid.NewGuid();
        Order Make(Guid storeId, int minutes, string phone, string? street) => new()
        {
            StoreId = storeId, CustomerId = ana.Id, CustomerName = "Ana Souza", CustomerPhone = phone,
            CreatedAt = clock.Now.AddMinutes(minutes),
            Fulfillment = street is null ? FulfillmentType.Pickup : FulfillmentType.Delivery,
            Address = street is null ? null : new DeliveryAddress { Street = street, Number = "10", Neighborhood = "Centro" },
        };
        await using (var db = factory.CreateDbContext())
        {
            db.Orders.AddRange(
                Make(store.Id, 1, "11911111111", "Rua Velha"),
                Make(store.Id, 2, "11922222222", "Rua Nova"),
                Make(store.Id, 3, "11933333333", null),          // retirada: não muda o endereço
                Make(otherStore, 4, "11944444444", "Rua de Outra Cidade"));
            await db.SaveChangesAsync();
        }

        var last = await orders.LastDetailsAsync(ana.Id, store.Id);

        Assert.NotNull(last);
        Assert.Equal("Ana Souza", last.Name);
        Assert.Equal("11944444444", last.Phone);
        Assert.Equal("Rua Nova", last.Address?.Street);
    }

    [Fact]
    public async Task Online_order_links_logged_customer_even_without_program_but_stamps_need_it()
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

        // Loja sem carteirinha: o pedido vai para o perfil do cliente, mas não dá selo.
        await loyalty.SaveSettingsAsync(store.Id, new LoyaltySettings { Enabled = false, StampsRequired = 3 });
        request.CustomerId = ana.Id;
        var noProgram = (await orders.PlaceOrderAsync("loja", request)).Value!.Order;
        Assert.Equal(ana.Id, noProgram.CustomerId);
        await Complete(noProgram);

        await using var db = factory.CreateDbContext();
        Assert.False(await db.LoyaltyStamps.AnyAsync(s => s.OrderId == noProgram.Id));
        Assert.Contains(await loyalty.GetOrdersAsync(ana.Id), o => o.Id == noProgram.Id);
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

    [Fact]
    public async Task Ending_with_notice_keeps_program_working_until_the_last_day_and_warns_customers()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        await Complete(await PlaceCounter(ana.Code));
        Assert.Equal(1, (await loyalty.GetStatsAsync(store.Id)).WithStamps);

        Assert.True((await loyalty.EndProgramAsync(store.Id, 30)).Succeeded);
        var card = Assert.Single(await loyalty.GetWalletAsync(ana.Id));
        Assert.True(card.Ending);
        Assert.Equal("31/12/2026", Loyalty.LastDayText(card.EndsAt!.Value));

        // Ainda junta selos e usa o prêmio. Mudar as regras não apaga a data.
        await loyalty.SaveSettingsAsync(store.Id, new LoyaltySettings { Enabled = true, StampsRequired = 2, Reward = "1 X-Burger" });
        await Complete(await PlaceCounter(ana.Code));
        Assert.NotNull((await PlaceCounter(ana.Code, useReward: true)).RewardRedeemed);
        await Complete(await PlaceCounter(ana.Code));

        clock.Now = new(2027, 1, 1, 2, 59, 0, TimeSpan.Zero); // 23h59 de 31/12 em Brasília
        Assert.True(Assert.Single(await loyalty.GetWalletAsync(ana.Id)).ProgramActive);

        clock.Now = new(2027, 1, 1, 3, 0, 0, TimeSpan.Zero);
        card = Assert.Single(await loyalty.GetWalletAsync(ana.Id));
        Assert.False(card.ProgramActive);
        Assert.False(card.RewardAvailable);
        Assert.Equal(1, card.Stamps);
        Assert.Null(await loyalty.GetCardAsync(store.Id, ana.Id));
        Assert.False((await orders.PlaceCounterOrderAsync(store.Id, Counter(ana.Code, useReward: true, productId: burger.Id))).Succeeded);

        // Reativar devolve os selos e limpa a data.
        await loyalty.SaveSettingsAsync(store.Id, new LoyaltySettings { Enabled = true, StampsRequired = 2, Reward = "1 X-Burger" });
        card = Assert.Single(await loyalty.GetWalletAsync(ana.Id));
        Assert.True(card.ProgramActive);
        Assert.Null(card.EndsAt);
        Assert.Equal(1, card.Stamps);
    }

    [Fact]
    public async Task Ending_now_or_closing_the_store_still_shows_the_notice_only_to_who_has_stamps()
    {
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        var bia = await loyalty.SignInWithGoogleAsync("g-2", "bia@x.com", "Bia");
        await Complete(await PlaceCounter(ana.Code));

        Assert.True((await loyalty.EndProgramAsync(store.Id, 0)).Succeeded);
        var card = Assert.Single(await loyalty.GetWalletAsync(ana.Id));
        Assert.False(card.ProgramActive);
        Assert.Equal("01/12/2026", Loyalty.LastDayText(card.EndsAt!.Value));
        Assert.Empty(await loyalty.GetWalletAsync(bia.Id, "loja"));
        Assert.False((await loyalty.EndProgramAsync(store.Id, 30)).Succeeded);

        await using var db = factory.CreateDbContext();
        (await db.Stores.FirstAsync()).IsActive = false;
        await db.SaveChangesAsync();
        Assert.False(Assert.Single(await loyalty.GetWalletAsync(ana.Id)).StoreAvailable);
    }

    [Fact]
    public async Task Scheduled_end_can_be_canceled()
    {
        await loyalty.EndProgramAsync(store.Id, 15);
        Assert.True((await loyalty.CancelEndAsync(store.Id)).Succeeded);
        clock.Now = clock.Now.AddDays(60);
        var ana = await loyalty.SignInWithGoogleAsync("g-1", "ana@x.com", "Ana");
        Assert.NotNull(await loyalty.GetCardAsync(store.Id, ana.Id));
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
