using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

/// <summary>Contas das mesas, cozinha e Pix do pedido.</summary>
public class TableBillTests
{
    private readonly PooledDbContextFactory<AppDbContext> factory = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly OrderService orders;
    private readonly Store store;
    private readonly Product product;

    public TableBillTests()
    {
        orders = new OrderService(factory);
        store = new Store
        {
            Slug = "bar", Name = "Bar do Zé", Plan = StorePlan.Salao, WhatsAppNumber = "5511999999999", AcceptsDineIn = true,
            PixKey = "ze@bar.com", ShowPixKey = true, LoyaltyEnabled = true, LoyaltyReward = "1 suco",
        };
        var category = new Category { StoreId = store.Id, Name = "Lanches" };
        product = new Product { StoreId = store.Id, CategoryId = category.Id, Name = "Lanche", Price = 20m };
        using var db = factory.CreateDbContext();
        db.AddRange(store, category, product);
        db.SaveChanges();
    }

    private async Task<Order> Place(FulfillmentType type = FulfillmentType.DineIn, string? table = "5", int qty = 1, Guid? customer = null)
    {
        var result = await orders.PlaceOrderAsync("bar", new PlaceOrderRequest
        {
            CustomerName = "Ana", CustomerPhone = "11988887777", Fulfillment = type, TableNumber = table, CustomerId = customer,
            Address = new DeliveryAddress { Street = "Rua A", Number = "1", Neighborhood = "Centro" },
            PaymentMethod = type == FulfillmentType.DineIn ? PaymentMethods.None : PaymentMethods.Pix,
            Items = [new CartLine { ProductId = product.Id, Quantity = qty }],
        });
        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        return result.Value!.Order;
    }

    private Order Saved(Guid id)
    {
        using var db = factory.CreateDbContext();
        return db.Orders.AsNoTracking().Single(o => o.Id == id);
    }

    [Fact]
    public async Task Orders_of_a_table_are_joined_and_closed_together()
    {
        var a = await Place();
        var b = await Place(table: "05", qty: 2);
        await Place(table: "7");
        var canceled = await Place();
        await orders.SetStatusAsync(store.Id, canceled.Id, OrderStatus.Canceled, "desistiu");
        await orders.SetStatusAsync(store.Id, a.Id, OrderStatus.Completed); // servido, mas ainda não pago

        var bills = await orders.ListOpenBillsAsync(store.Id);
        Assert.Equal(["5", "7"], bills.Select(x => x.Table));
        Assert.Equal(60m, bills[0].Total);

        var closed = await orders.CloseBillAsync(store.Id, [a.Id, b.Id], PaymentMethods.CreditCard, "Bia");
        Assert.Equal(60m, closed.Value);
        Assert.Equal((OrderStatus.Completed, PaymentMethods.CreditCard), (Saved(b.Id).Status, Saved(b.Id).PaymentMethod));
        Assert.Equal(["7"], (await orders.ListOpenBillsAsync(store.Id)).Select(x => x.Table));

        // Fechar de novo não passa.
        Assert.False((await orders.CloseBillAsync(store.Id, [a.Id], PaymentMethods.Cash)).Succeeded);
    }

    [Fact]
    public async Task Part_of_the_bill_can_be_paid_and_a_mistake_reopened()
    {
        var a = await Place();
        var b = await Place();
        Assert.True((await orders.CloseBillAsync(store.Id, [a.Id], PaymentMethods.Cash)).Succeeded);
        Assert.Equal(b.Id, Assert.Single((await orders.ListOpenBillsAsync(store.Id)).Single().Orders).Id);

        Assert.True((await orders.SetStatusAsync(store.Id, a.Id, OrderStatus.Ready, "fechei errado")).Succeeded);
        Assert.Equal(2, (await orders.ListOpenBillsAsync(store.Id)).Single().Orders.Count);
    }

    [Fact]
    public async Task Closing_rejects_other_tables_other_stores_and_missing_payment()
    {
        var a = await Place();
        var b = await Place(table: "6");
        var pickup = await Place(FulfillmentType.Pickup, null);
        Assert.False((await orders.CloseBillAsync(store.Id, [a.Id, b.Id], PaymentMethods.Cash)).Succeeded);
        Assert.False((await orders.CloseBillAsync(store.Id, [pickup.Id], PaymentMethods.Cash)).Succeeded);
        Assert.False((await orders.CloseBillAsync(store.Id, [a.Id], PaymentMethods.None)).Succeeded);
        Assert.False((await orders.CloseBillAsync(store.Id, [], PaymentMethods.Cash)).Succeeded);
        Assert.False((await orders.CloseBillAsync(Guid.NewGuid(), [a.Id], PaymentMethods.Cash)).Succeeded);
        Assert.Null(Saved(a.Id).PaidAt);
    }

    [Fact]
    public async Task Closing_gives_one_stamp_per_order()
    {
        var customer = new Customer { GoogleSubject = "g", Email = "a@a.com", Name = "Ana", Code = "123456" };
        using (var db = factory.CreateDbContext()) { db.Add(customer); db.SaveChanges(); }
        var served = await Place(customer: customer.Id);
        var open = await Place(customer: customer.Id);
        await orders.SetStatusAsync(store.Id, served.Id, OrderStatus.Completed);
        await orders.CloseBillAsync(store.Id, [served.Id, open.Id], PaymentMethods.Pix);
        using var check = factory.CreateDbContext();
        Assert.Equal(2, check.LoyaltyStamps.Count());
    }

    [Fact]
    public void Split_never_falls_short_and_service_is_ten_percent()
    {
        Assert.Equal(33.34m, TableBills.PerPerson(100m, 3));
        Assert.Equal(100m, TableBills.PerPerson(100m, 0));
        Assert.Equal(5.99m, TableBills.Service(59.90m));
        Assert.Equal(TableBills.Key("Varánda "), TableBills.Key("varanda"));
    }

    [Fact]
    public async Task Kitchen_done_does_not_tell_the_customer_that_delivery_left()
    {
        var table = await Place();
        var delivery = await Place(FulfillmentType.Delivery, null);
        foreach (var o in new[] { table, delivery })
        {
            await orders.SetStatusAsync(store.Id, o.Id, OrderStatus.Confirmed);
            Assert.True((await orders.KitchenDoneAsync(store.Id, o.Id, "Cozinha")).Succeeded);
        }
        Assert.Equal(OrderStatus.Ready, Saved(table.Id).Status);
        Assert.Equal(OrderStatus.Confirmed, Saved(delivery.Id).Status);
        Assert.NotNull(Saved(delivery.Id).KitchenDoneAt);
        Assert.Empty(await orders.ListKitchenAsync(store.Id));
    }

    [Fact]
    public async Task Pix_code_has_the_order_total_until_it_is_paid()
    {
        var order = await Place(FulfillmentType.Pickup, null, qty: 2);
        var code = (await orders.GetForTrackingAsync("bar", order.Id))!.PixCode!;
        Assert.Contains("0110ze@bar.com", code);
        Assert.Contains("540540.00", code);
        Assert.Contains($"PEDIDO{order.Number}", code);

        Assert.True((await orders.SetPaidAsync(store.Id, order.Id, true)).Succeeded);
        Assert.Null((await orders.GetForTrackingAsync("bar", order.Id))!.PixCode);
        Assert.False((await orders.SetPaidAsync(Guid.NewGuid(), order.Id, false)).Succeeded);

        var other = await Place(FulfillmentType.Pickup, null);
        using (var db = factory.CreateDbContext()) { db.Stores.Single().ShowPixKey = false; db.SaveChanges(); }
        Assert.Null((await orders.GetForTrackingAsync("bar", other.Id))!.PixCode);
    }

    [Theory]
    [InlineData("11999998888", "+5511999998888")] // celular sem parênteses não pode virar CPF
    [InlineData("12345678909", "12345678909")]
    [InlineData("12345678900", null)]
    public void Eleven_digit_key_is_cpf_only_when_valid(string typed, string? expected) => Assert.Equal(expected, PixCode.NormalizeKey(typed));
}

/// <summary>Acessos de garçom e cozinha, no site de verdade.</summary>
public class StaffTests(MenuDFactory factory) : IClassFixture<MenuDFactory>
{
    private const string Password = "Senha@123";

    private async Task<T> With<T>(Func<IServiceProvider, Guid, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        var store = (await scope.ServiceProvider.GetRequiredService<StoreService>().GetMenuAsync("zabala"))!;
        return await action(scope.ServiceProvider, store.Id);
    }

    private Task<Result<StoreUser>> Create(string email, string role) => With((sp, storeId) =>
        sp.GetRequiredService<UserAdminService>().CreateStaffAsync(storeId, "Bia", email, Password, role));

    private async Task<(HttpClient Client, string Home)> Login(string email)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var token = Regex.Match(await client.GetStringAsync("/login"), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var res = await client.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login", ["__RequestVerificationToken"] = token,
            ["Input.Email"] = email, ["Input.Password"] = Password, ["Input.RememberMe"] = "false",
        }));
        return (client, new Uri(client.BaseAddress!, res.Headers.Location!).AbsolutePath);
    }

    [Theory]
    [InlineData(Roles.Waiter, "/painel/contas", new[] { "/painel/contas", "/painel/pedidos/novo" }, new[] { "/painel", "/painel/pedidos", "/painel/cozinha", "/painel/equipe", "/painel/relatorios", "/painel/clientes", "/painel/loja", "/admin" })]
    [InlineData(Roles.Kitchen, "/painel/cozinha", new[] { "/painel/cozinha" }, new[] { "/painel", "/painel/contas", "/painel/pedidos", "/painel/pedidos/novo", "/painel/equipe", "/painel/relatorios", "/admin" })]
    public async Task Staff_only_opens_its_own_pages(string role, string home, string[] allowed, string[] denied)
    {
        var email = $"{role}@equipe.com".ToLowerInvariant();
        Assert.True((await Create(email, role)).Succeeded);
        var (client, landed) = await Login(email);
        Assert.Equal(home, landed);
        foreach (var url in allowed) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        foreach (var url in denied) Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Kitchen_login_never_prints_customer_data()
    {
        Assert.True((await Create("print@equipe.com", Roles.Kitchen)).Succeeded);
        var order = await With(async (sp, storeId) =>
        {
            var product = (await sp.GetRequiredService<StoreService>().GetMenuAsync("zabala"))!.Categories.SelectMany(c => c.Products).First(p => p.IsAvailable);
            return (await sp.GetRequiredService<OrderService>().PlaceCounterOrderAsync(storeId, new PlaceOrderRequest
            {
                CustomerName = "Ana", CustomerPhone = "11988887777", Fulfillment = FulfillmentType.Pickup,
                Items = [new CartLine { ProductId = product.Id, Quantity = 1 }],
            })).Value!.Order;
        });
        var html = await (await Login("print@equipe.com")).Client.GetStringAsync($"/painel/pedidos/{order.Id}/imprimir");
        Assert.Contains("COZINHA", html);
        Assert.DoesNotContain("11988887777", html);
        Assert.DoesNotContain("R$", html);
    }

    [Fact]
    public async Task Staff_gets_no_billing_email_and_owner_is_out_of_reach()
    {
        Assert.True((await Create("semcobranca@equipe.com", Roles.Waiter)).Succeeded);
        await With(async (sp, storeId) =>
        {
            var account = await sp.GetRequiredService<BillingService>().GetAccountAsync(storeId);
            Assert.Contains(account!.Owners, o => o.Email == "lojista@zabala.com");
            Assert.DoesNotContain(account.Owners, o => o.Email == "semcobranca@equipe.com");

            var admin = sp.GetRequiredService<UserAdminService>();
            var all = await admin.ListByStoreAsync(storeId);
            var owner = all.Single(u => u.Email == "lojista@zabala.com");
            var staff = all.Single(u => u.Email == "semcobranca@equipe.com");
            Assert.False((await admin.ResetStaffPasswordAsync(storeId, owner.Id, Password)).Succeeded);
            Assert.False((await admin.SetStaffBlockedAsync(storeId, owner.Id, true)).Succeeded);
            Assert.False((await admin.ResetStaffPasswordAsync(Guid.NewGuid(), staff.Id, Password)).Succeeded);
            Assert.False((await admin.CreateStaffAsync(storeId, "X", "x@x.com", Password, Roles.SuperAdmin)).Succeeded);
            Assert.False((await admin.CreateStaffAsync(storeId, "X", "x@x.com", Password, Roles.StoreOwner)).Succeeded);
            return true;
        });
    }

    [Fact]
    public async Task Plan_limits_the_active_staff()
    {
        await With(async (sp, _) =>
        {
            var small = new Store { Slug = "salao-equipe", Name = "S", Plan = StorePlan.Salao, WhatsAppNumber = "5511999999999" };
            var none = new Store { Slug = "essencial-equipe", Name = "E", Plan = StorePlan.Essencial, WhatsAppNumber = "5511999999999" };
            var db = sp.GetRequiredService<AppDbContext>();
            db.Stores.AddRange(small, none);
            await db.SaveChangesAsync();
            var admin = sp.GetRequiredService<UserAdminService>();
            Assert.False((await admin.CreateStaffAsync(none.Id, "A", "e0@x.com", Password, Roles.Kitchen)).Succeeded);
            StoreUser? last = null;
            for (var i = 0; i < 3; i++) last = (await admin.CreateStaffAsync(small.Id, "A", $"s{i}@x.com", Password, Roles.Waiter)).Value;
            Assert.False((await admin.CreateStaffAsync(small.Id, "A", "s3@x.com", Password, Roles.Waiter)).Succeeded);
            Assert.True((await admin.SetStaffBlockedAsync(small.Id, last!.Id, true)).Succeeded);
            Assert.True((await admin.CreateStaffAsync(small.Id, "A", "s3@x.com", Password, Roles.Waiter)).Succeeded);
            Assert.False((await admin.SetStaffBlockedAsync(small.Id, last.Id, false)).Succeeded);
            return true;
        });
    }

    [Fact]
    public async Task Home_shows_what_brings_customers_back()
    {
        var html = WebUtility.HtmlDecode(await factory.CreateClient().GetStringAsync("/"));
        Assert.Contains("O de sempre", html);
        Assert.Contains("Mensagens prontas", html);
        Assert.Contains("14 dias grátis", html);
        Assert.DoesNotContain("Sem carteirinha", html);
    }
}
