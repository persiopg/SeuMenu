using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MenuD.Domain;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

public class NewPagesTests(MenuDFactory factory) : IClassFixture<MenuDFactory>
{
    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Signup_creates_store_with_trial_and_owner_can_log_in()
    {
        var client = Client();
        var page = await client.GetStringAsync("/cadastro");
        Assert.Contains("Criar minha loja", WebUtility.HtmlDecode(page));
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;

        var res = await client.PostAsync("/cadastro", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "signup",
            ["__RequestVerificationToken"] = token,
            ["Input.StoreName"] = "Zabala Burger",
            ["Input.WhatsApp"] = "(16) 99999-0000",
            ["Input.OwnerName"] = "Bia",
            ["Input.Email"] = "bia@nova.com",
            ["Input.Password"] = "Senha@123",
            ["Input.Plan"] = "Salao",
            ["Input.AcceptTerms"] = "true",
        }));

        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/painel/cardapio", new Uri(client.BaseAddress!, res.Headers.Location!).AbsolutePath);

        using var scope = factory.Services.CreateScope();
        var stores = scope.ServiceProvider.GetRequiredService<StoreService>();
        // A loja demo tem o mesmo nome, mas o endereço é "zabala": a nova ganha o próprio.
        var created = (await stores.ListAsync()).Single(s => s.Slug == "zabala-burger");

        Assert.Equal(StorePlan.Salao, created.Plan);
        Assert.Equal("5516999990000", created.WhatsAppNumber);
        Assert.Equal(Billing.Today(DateTimeOffset.UtcNow).AddDays(Billing.TrialDays), created.NextDueDate);

        var panel = await client.GetAsync("/painel");
        Assert.Equal(HttpStatusCode.OK, panel.StatusCode);
        Assert.Contains("Zabala Burger", WebUtility.HtmlDecode(await panel.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Signup_rejects_existing_email()
    {
        using var scope = factory.Services.CreateScope();
        var signup = scope.ServiceProvider.GetRequiredService<SignupService>();
        var result = await signup.CreateAsync(new SignupRequest
        {
            StoreName = "Outra", WhatsApp = "11999998888", OwnerName = "X", Email = "lojista@zabala.com", Password = "Senha@123",
        });
        Assert.Contains("Já existe uma conta com este e-mail. Use Entrar.", result.Errors);
    }

    [Fact]
    public async Task Tracking_page_shows_the_order_status()
    {
        Guid orderId;
        using (var scope = factory.Services.CreateScope())
        {
            var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
            var store = (await scope.ServiceProvider.GetRequiredService<StoreService>().GetMenuAsync("zabala"))!;
            var product = store.Categories.SelectMany(c => c.Products).First(p => p.IsAvailable && !p.HasSizes);
            var placed = await orders.PlaceCounterOrderAsync(store.Id, new PlaceOrderRequest
            {
                CustomerName = "Rui",
                Fulfillment = FulfillmentType.Pickup,
                PaymentMethod = PaymentMethods.Pix,
                Items = [new CartLine { ProductId = product.Id }],
            });
            Assert.True(placed.Succeeded, string.Join("; ", placed.Errors));
            orderId = placed.Value!.Order.Id;
        }

        var html = WebUtility.HtmlDecode(await Client().GetStringAsync($"/zabala/pedido/{orderId:N}"));
        Assert.Contains("Em preparo", html);
        Assert.Contains("Pronto para retirar", html);

        Assert.Equal(HttpStatusCode.NotFound, (await Client().GetAsync($"/zabala/pedido/{Guid.NewGuid():N}")).StatusCode);

        var print = await Client().GetAsync($"/painel/pedidos/{orderId}/imprimir");
        Assert.Equal(HttpStatusCode.Redirect, print.StatusCode); // precisa de login
    }

    [Theory]
    [InlineData("/painel/cupons")]
    [InlineData("/painel/relatorios")]
    [InlineData("/painel/clientes")]
    [InlineData("/painel/clientes/voltar")]
    public async Task New_panel_pages_require_login(string url)
    {
        var res = await Client().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.StartsWith("/login", res.Headers.Location!.PathAndQuery);
    }
}
