using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

/// <summary>Horário automático, taxa por bairro, tamanhos, meio a meio, cupons, status "Pronto" e relatórios.</summary>
public class FeatureTests
{
    private sealed class FakeClock : TimeProvider
    {
        /// <summary>Segunda, 21/12/2026, 20:00 em Brasília.</summary>
        public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 23, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly PooledDbContextFactory<AppDbContext> factory;
    private readonly FakeClock clock = new();
    private readonly OrderService orders;
    private readonly CouponService coupons;
    private readonly Store store;
    private readonly Category pizzas;
    private readonly Product calabresa;
    private readonly Product mussarela;
    private readonly Product refri;

    public FeatureTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        factory = new PooledDbContextFactory<AppDbContext>(options);
        orders = new OrderService(factory, clock);
        coupons = new CouponService(factory, clock);

        store = new Store { Slug = "pizza", Name = "Pizzaria", Plan = StorePlan.Completo, WhatsAppNumber = "5511999999999", DeliveryFee = 7m };
        pizzas = new Category { StoreId = store.Id, Name = "Pizzas", AllowsHalf = true };
        var drinks = new Category { StoreId = store.Id, Name = "Bebidas" };
        calabresa = new Product
        {
            StoreId = store.Id, CategoryId = pizzas.Id, Name = "Calabresa", Price = 40m,
            Sizes = [new() { Name = "Média", Price = 40m }, new() { Name = "Grande", Price = 50m }],
        };
        mussarela = new Product
        {
            StoreId = store.Id, CategoryId = pizzas.Id, Name = "Mussarela", Price = 36m,
            Sizes = [new() { Name = "Média", Price = 36m }, new() { Name = "Grande", Price = 60m }],
        };
        refri = new Product { StoreId = store.Id, CategoryId = drinks.Id, Name = "Refri", Price = 8m };

        using var db = factory.CreateDbContext();
        db.Stores.Add(store);
        db.Categories.AddRange(pizzas, drinks);
        db.Products.AddRange(calabresa, mussarela, refri);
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

    private CartLine Refri(int qty = 1) => new() { ProductId = refri.Id, Quantity = qty };

    private void Update(Action<AppDbContext> change)
    {
        using var db = factory.CreateDbContext();
        change(db);
        db.SaveChanges();
    }

    // ---------- Horário automático ----------

    private static StoreOpeningPeriod Period(DayOfWeek day, int opens, int closes) =>
        new() { Day = day, Opens = new(opens, 0), Closes = new(closes, 0) };

    [Fact]
    public void Schedule_opens_inside_the_hours_and_handles_after_midnight()
    {
        StoreOpeningPeriod[] periods = [Period(DayOfWeek.Monday, 18, 23), Period(DayOfWeek.Friday, 18, 2)];
        var mondayAt = (int h) => new DateTimeOffset(2026, 12, 21, h, 0, 0, TimeSpan.FromHours(-3));

        Assert.True(StoreHours.IsWithin(periods, mondayAt(20)));
        Assert.False(StoreHours.IsWithin(periods, mondayAt(23))); // fecha às 23:00 em ponto
        Assert.False(StoreHours.IsWithin(periods, mondayAt(12)));
        // Sexta 18h às 2h: sábado 1h ainda aberto, sábado 3h fechado.
        Assert.True(StoreHours.IsWithin(periods, new DateTimeOffset(2026, 12, 26, 1, 0, 0, TimeSpan.FromHours(-3))));
        Assert.False(StoreHours.IsWithin(periods, new DateTimeOffset(2026, 12, 26, 3, 0, 0, TimeSpan.FromHours(-3))));
    }

    [Fact]
    public void Schedule_texts_are_readable()
    {
        List<StoreOpeningPeriod> periods = [.. StoreHours.Week.Take(5).Select(d => Period(d, 18, 23)), Period(DayOfWeek.Saturday, 11, 23)];
        Assert.Equal("Seg. a sex.: 18:00 às 23:00 · Sáb.: 11:00 às 23:00", StoreHours.Summary(periods));

        var mondayNoon = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.FromHours(-3));
        Assert.Equal("Abre hoje às 18:00", StoreHours.NextOpeningText(periods, mondayNoon));
        var saturdayNight = new DateTimeOffset(2026, 12, 26, 23, 30, 0, TimeSpan.FromHours(-3));
        Assert.Equal("Abre seg. às 18:00", StoreHours.NextOpeningText(periods, saturdayNight));
        Assert.Equal("Hoje: 18:00 às 23:00", StoreHours.TodayText(periods, mondayNoon));
    }

    [Fact]
    public async Task Online_orders_follow_the_schedule_but_the_counter_does_not()
    {
        Update(db =>
        {
            db.Stores.First().UseSchedule = true;
            db.OpeningPeriods.Add(new StoreOpeningPeriod { StoreId = store.Id, Day = DayOfWeek.Monday, Opens = new(11, 0), Closes = new(14, 0) });
        });

        var online = await orders.PlaceOrderAsync("pizza", Request(Refri()));
        Assert.Contains("A loja está fechada no momento.", online.Errors);

        var counter = await orders.PlaceCounterOrderAsync(store.Id, Request(Refri()));
        Assert.True(counter.Succeeded, string.Join("; ", counter.Errors));

        clock.Now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.FromHours(-3));
        Assert.True((await orders.PlaceOrderAsync("pizza", Request(Refri()))).Succeeded);
    }

    // ---------- Taxa por bairro ----------

    [Fact]
    public async Task Delivery_fee_comes_from_the_neighborhood()
    {
        Update(db => db.DeliveryZones.AddRange(
            new DeliveryZone { StoreId = store.Id, Name = "Centro", Fee = 4m },
            new DeliveryZone { StoreId = store.Id, Name = "Jardim São José", Fee = 9m }));

        var req = Request(Refri());
        req.Address.Neighborhood = "jardim sao  jose";
        var result = await orders.PlaceOrderAsync("pizza", req);

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        Assert.Equal(9m, result.Value!.Order.DeliveryFee);
        Assert.Equal("Jardim São José", result.Value.Order.Address!.Neighborhood); // grava como a loja cadastrou

        var far = Request(Refri());
        far.Address.Neighborhood = "Vila Longe";
        Assert.Contains("Ainda não entregamos no bairro Vila Longe.", (await orders.PlaceOrderAsync("pizza", far)).Errors);

        // No balcão, bairro fora da lista usa a taxa única.
        var counter = Request(Refri());
        counter.Address.Neighborhood = "Vila Longe";
        Assert.Equal(7m, (await orders.PlaceCounterOrderAsync(store.Id, counter)).Value!.Order.DeliveryFee);
    }

    // ---------- Tamanhos e meio a meio ----------

    [Fact]
    public async Task Size_is_required_and_sets_the_price()
    {
        var noSize = await orders.PlaceOrderAsync("pizza", Request(new CartLine { ProductId = calabresa.Id }));
        Assert.Contains("Escolha o tamanho de Calabresa.", noSize.Errors);

        var grande = calabresa.Sizes.Single(s => s.Name == "Grande");
        var result = await orders.PlaceOrderAsync("pizza", Request(new CartLine { ProductId = calabresa.Id, SizeId = grande.Id }));
        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        var item = result.Value!.Order.Items.Single();
        Assert.Equal(50m, item.UnitPrice);
        Assert.Equal("Calabresa (Grande)", item.Title);
        Assert.Contains("*1x Calabresa (Grande)*", WhatsAppMessageBuilder.BuildText(store, result.Value.Order));
    }

    [Theory]
    [InlineData(HalfPricing.Highest, 60)]
    [InlineData(HalfPricing.Average, 55)]
    public async Task Half_and_half_uses_the_category_rule(HalfPricing pricing, decimal expected)
    {
        Update(db => db.Categories.First(c => c.Id == pizzas.Id).HalfPricing = pricing);
        var grande = calabresa.Sizes.Single(s => s.Name == "Grande");

        var result = await orders.PlaceOrderAsync("pizza", Request(new CartLine { ProductId = calabresa.Id, SizeId = grande.Id, SecondFlavorId = mussarela.Id }));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        var item = result.Value!.Order.Items.Single();
        Assert.Equal(expected, item.UnitPrice);
        Assert.Equal("1/2 Calabresa + 1/2 Mussarela (Grande)", item.Title);
    }

    [Fact]
    public async Task Half_and_half_needs_a_category_that_allows_it()
    {
        Update(db => db.Categories.First(c => c.Id == pizzas.Id).AllowsHalf = false);
        var media = calabresa.Sizes.Single(s => s.Name == "Média");
        var result = await orders.PlaceOrderAsync("pizza", Request(new CartLine { ProductId = calabresa.Id, SizeId = media.Id, SecondFlavorId = mussarela.Id }));
        Assert.Contains("Calabresa não pode ser meio a meio.", result.Errors);

        Update(db => db.Categories.First(c => c.Id == pizzas.Id).AllowsHalf = true);
        var otherCategory = await orders.PlaceOrderAsync("pizza", Request(new CartLine { ProductId = calabresa.Id, SizeId = media.Id, SecondFlavorId = refri.Id }));
        Assert.Contains("O segundo sabor de Calabresa não está mais disponível.", otherCategory.Errors);
    }

    // ---------- Cupons ----------

    private async Task<Coupon> CouponAsync(Action<Coupon> setup)
    {
        var c = new Coupon { Code = "promo10", Kind = CouponKind.Percent, Value = 10 };
        setup(c);
        var saved = await coupons.SaveAsync(store.Id, c);
        Assert.True(saved.Succeeded, string.Join("; ", saved.Errors));
        return saved.Value!;
    }

    [Fact]
    public async Task Percent_coupon_discounts_the_products_only()
    {
        var coupon = await CouponAsync(_ => { });
        Assert.Equal("PROMO10", coupon.Code);

        var req = Request(Refri(5)); // 40 + 7 de entrega
        req.CouponCode = " promo10 ";
        var result = await orders.PlaceOrderAsync("pizza", req);

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        var order = result.Value!.Order;
        Assert.Equal(4m, order.Discount);
        Assert.Equal(43m, order.Total);
        Assert.Equal("PROMO10", order.CouponCode);
        Assert.Contains("Cupom PROMO10: -R$", WhatsAppMessageBuilder.BuildText(store, order));
    }

    [Fact]
    public async Task Free_delivery_coupon_only_for_delivery()
    {
        await CouponAsync(c => { c.Code = "FRETEGRATIS"; c.Kind = CouponKind.FreeDelivery; });

        var req = Request(Refri());
        req.CouponCode = "fretegratis";
        var result = await orders.PlaceOrderAsync("pizza", req);
        Assert.Equal(7m, result.Value!.Order.Discount);
        Assert.Equal(8m, result.Value.Order.Total);

        var pickup = Request(Refri());
        pickup.Fulfillment = FulfillmentType.Pickup;
        pickup.CouponCode = "fretegratis";
        Assert.Contains("Este cupom é de entrega grátis: vale só para entrega.", (await orders.PlaceOrderAsync("pizza", pickup)).Errors);
    }

    [Fact]
    public async Task Coupon_limits_minimum_expiry_and_once_per_phone()
    {
        await CouponAsync(c => { c.Code = "MIN"; c.MinOrder = 30m; });
        var small = Request(Refri());
        small.CouponCode = "MIN";
        Assert.Contains("Este cupom vale para pedidos a partir de R$ 30,00.", (await orders.PlaceOrderAsync("pizza", small)).Errors);

        await CouponAsync(c => { c.Code = "VELHO"; c.ExpiresOn = new DateOnly(2026, 12, 20); });
        var old = Request(Refri());
        old.CouponCode = "VELHO";
        Assert.Contains("Este cupom venceu.", (await orders.PlaceOrderAsync("pizza", old)).Errors);

        await CouponAsync(c => { c.Code = "PRIMEIRA"; c.OncePerPhone = true; });
        var first = Request(Refri());
        first.CouponCode = "PRIMEIRA";
        Assert.True((await orders.PlaceOrderAsync("pizza", first)).Succeeded);
        var again = Request(Refri());
        again.CouponCode = "PRIMEIRA";
        again.CustomerPhone = "+55 (11) 98888-7777"; // mesmo número, escrito diferente
        Assert.Contains("Este cupom já foi usado neste telefone.", (await orders.PlaceOrderAsync("pizza", again)).Errors);
    }

    [Fact]
    public async Task Coupon_max_uses_and_cancel_gives_the_use_back()
    {
        await CouponAsync(c => { c.Code = "UMA"; c.MaxUses = 1; });
        var req = Request(Refri());
        req.CouponCode = "UMA";
        var placed = (await orders.PlaceOrderAsync("pizza", req)).Value!.Order;

        var second = Request(Refri());
        second.CouponCode = "UMA";
        second.CustomerPhone = "11977776666";
        Assert.Contains("Este cupom já foi usado o máximo de vezes.", (await orders.PlaceOrderAsync("pizza", second)).Errors);

        Assert.True((await orders.SetStatusAsync(store.Id, placed.Id, OrderStatus.Canceled, "cliente desistiu")).Succeeded);
        Assert.True((await orders.PlaceOrderAsync("pizza", second)).Succeeded);
    }

    [Fact]
    public async Task Coupon_check_in_the_cart_matches_the_order()
    {
        await CouponAsync(c => { c.Code = "DEZ"; c.Kind = CouponKind.Fixed; c.Value = 10m; });
        var check = await coupons.CheckAsync(store.Id, "dez", 8m, 7m, FulfillmentType.Delivery, null);
        Assert.Equal(10m, check.Value!.Discount);
        Assert.False((await coupons.CheckAsync(store.Id, "NAOEXISTE", 8m, 7m, FulfillmentType.Delivery, null)).Succeeded);
        Assert.False((await coupons.SaveAsync(store.Id, new Coupon { Code = "dez", Kind = CouponKind.Fixed, Value = 5m })).Succeeded); // repetido
    }

    // ---------- Status "Pronto" ----------

    [Fact]
    public void Ready_sits_between_preparing_and_completed()
    {
        Assert.False(OrderFlow.IsBackward(OrderStatus.Confirmed, OrderStatus.Ready));
        Assert.True(OrderFlow.IsBackward(OrderStatus.Completed, OrderStatus.Ready));
        Assert.True(OrderFlow.IsBackward(OrderStatus.Ready, OrderStatus.Confirmed));
        Assert.Equal("Saiu para entrega", OrderFlow.CustomerLabel(OrderStatus.Ready, FulfillmentType.Delivery));
        Assert.Equal("Pronto para retirar", OrderFlow.CustomerLabel(OrderStatus.Ready, FulfillmentType.Pickup));
    }

    [Fact]
    public async Task Tracking_page_data_needs_the_right_store()
    {
        var placed = (await orders.PlaceOrderAsync("pizza", Request(Refri()))).Value!.Order;
        await orders.SetStatusAsync(store.Id, placed.Id, OrderStatus.Ready);

        var tracked = await orders.GetForTrackingAsync("pizza", placed.Id);
        Assert.Equal(OrderStatus.Ready, tracked!.Order.Status);
        Assert.Null(await orders.GetForTrackingAsync("outra", placed.Id));
        Assert.Equal($"/pizza/pedido/{placed.Id:N}", WhatsAppMessageBuilder.TrackingPath(store, placed));
        Assert.Contains("Acompanhe o pedido: https://x/pizza", WhatsAppMessageBuilder.BuildText(store, placed, "https://x/pizza"));
    }

    [Fact]
    public async Task Alert_state_counts_only_online_orders()
    {
        await orders.PlaceCounterOrderAsync(store.Id, Request(Refri()));
        Assert.Equal(0, (await orders.GetAlertStateAsync(store.Id)).LastOnlineNumber);
        var online = (await orders.PlaceOrderAsync("pizza", Request(Refri()))).Value!.Order;
        var state = await orders.GetAlertStateAsync(store.Id);
        Assert.Equal(online.Number, state.LastOnlineNumber);
        Assert.Equal(1, state.Waiting);
    }

    [Fact]
    public async Task Online_orders_after_a_number_come_oldest_first_without_counter_orders()
    {
        var first = (await orders.PlaceOrderAsync("pizza", Request(Refri()))).Value!.Order;
        await orders.PlaceCounterOrderAsync(store.Id, Request(Refri()));
        var second = (await orders.PlaceOrderAsync("pizza", Request(Refri()))).Value!.Order;
        var third = (await orders.PlaceOrderAsync("pizza", Request(Refri()))).Value!.Order;

        var fresh = await orders.ListOnlineAfterAsync(store.Id, first.Number);

        Assert.Equal([second.Id, third.Id], fresh.Select(o => o.Id));
        Assert.Empty(await orders.ListOnlineAfterAsync(store.Id, third.Number));
    }

    // ---------- Relatórios ----------

    [Fact]
    public async Task Report_sums_valid_orders_by_day_hour_and_product()
    {
        await orders.PlaceOrderAsync("pizza", Request(Refri(2)));                     // 16 + 7, segunda 20h
        var canceled = (await orders.PlaceOrderAsync("pizza", Request(Refri()))).Value!.Order;
        await orders.SetStatusAsync(store.Id, canceled.Id, OrderStatus.Canceled, "teste");

        var report = await new ReportService(orders).GetAsync(store.Id, new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 21));

        Assert.Equal(1, report.Orders);
        Assert.Equal(1, report.Canceled);
        Assert.Equal(23m, report.Revenue);
        Assert.Equal(7, report.ByDay.Count);
        Assert.Equal(23m, report.ByDay[^1].Revenue);
        Assert.Equal(1, report.OrdersByHour[20]);
        Assert.Equal(1, report.OrdersByWeekday[0]); // segunda
        Assert.Equal(new ProductSales("Refri", 2, 16m), report.TopProducts.Single());
    }

    [Fact]
    public void Report_compares_tables_by_number_of_orders()
    {
        var day = new DateTimeOffset(2026, 12, 21, 23, 0, 0, TimeSpan.Zero);
        Order AtTable(string? table, decimal total, OrderStatus status = OrderStatus.Completed, FulfillmentType type = FulfillmentType.DineIn) =>
            new() { Fulfillment = type, TableNumber = table, Total = total, Status = status, CreatedAt = day };

        var report = ReportService.Build(
        [
            AtTable("5", 40m), AtTable(" 5 ", 60m), AtTable("5", 10m, OrderStatus.Canceled), // cancelado não conta
            AtTable("2", 90m),
            AtTable("varanda", 30m), AtTable("VARANDA", 30m), AtTable("Varanda", 30m),
            AtTable(null, 25m, type: FulfillmentType.Delivery),
        ], new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 21));

        Assert.Equal(
            [new TableSales("varanda", 3, 90m, 30m), new TableSales("5", 2, 100m, 50m), new TableSales("2", 1, 90m, 90m)],
            report.Tables);
    }

    // ---------- Endereço da loja no cadastro ----------

    [Theory]
    [InlineData("Pizzaria do Zé!", "pizzaria-do-ze")]
    [InlineData("  Açaí   & Cia ", "acai-cia")]
    [InlineData("Zé", "loja-ze")]
    [InlineData("Admin", "loja-admin")]
    [InlineData("!!!", "loja")]
    public void Slug_from_name(string name, string expected)
    {
        var slug = Slugs.FromName(name);
        Assert.Equal(expected, slug);
        Assert.Null(Slugs.Validate(slug));
    }

    [Theory]
    [InlineData("(11) 99999-9999", "5511999999999")]
    [InlineData("5511999999999", "5511999999999")]
    [InlineData("011 3333-4444", "551133334444")]
    [InlineData("123", null)]
    public void WhatsApp_is_normalized(string input, string? expected) =>
        Assert.Equal(expected, SignupService.NormalizeWhatsApp(input));
}
