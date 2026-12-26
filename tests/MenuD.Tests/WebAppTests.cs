using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

/// <summary>Sobe o site de verdade (com banco em memória e loja demo) e testa as rotas principais.</summary>
public class MenuDFactory : WebApplicationFactory<Program>
{
    private readonly string dbName = Guid.NewGuid().ToString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Storage:RootPath", Path.Combine(Path.GetTempPath(), "menu-d-tests"));
        // Os testes não usam o Google de verdade, mesmo que a máquina tenha as chaves no user-secrets.
        builder.UseSetting("Authentication:Google:ClientId", "");
        builder.UseSetting("Authentication:Google:ClientSecret", "");
        // Nem mandam e-mail de verdade.
        builder.UseSetting("Email:Host", "");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextFactory<AppDbContext>>();
            services.AddDbContextFactory<AppDbContext>(o => o
                .UseInMemoryDatabase(dbName)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)), ServiceLifetime.Scoped);
        });
    }
}

public class WebAppTests(MenuDFactory factory) : IClassFixture<MenuDFactory>
{
    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Public_menu_renders_store_and_products()
    {
        var res = await Client().GetAsync("/zabala");
        var html = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("Zabala Burger", html);
        Assert.Contains("X-Bacon", html);
        Assert.Contains("--brand:#D62828", html);
        Assert.Contains("Esgotado", html); // suco com estoque 0
    }

    [Fact]
    public async Task Unknown_store_returns_404()
    {
        var res = await Client().GetAsync("/loja-que-nao-existe");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Theory]
    [InlineData("/painel")]
    [InlineData("/painel/cardapio")]
    [InlineData("/painel/aparencia")]
    [InlineData("/admin")]
    public async Task Backoffice_requires_login(string url)
    {
        var res = await Client().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.StartsWith("/login", res.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Store_owner_logs_in_sees_panel_but_not_admin()
    {
        var client = Client();
        var login = await LoginAsync(client, "lojista@zabala.com", "Zabala@123");
        Assert.Equal("/painel", new Uri(client.BaseAddress!, login.Headers.Location!).AbsolutePath);

        var panel = await client.GetAsync("/painel");
        Assert.Equal(HttpStatusCode.OK, panel.StatusCode);
        Assert.Contains("Zabala Burger", await panel.Content.ReadAsStringAsync());

        var admin = await client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, admin.StatusCode);
    }

    [Fact]
    public async Task Super_admin_logs_in_and_lists_stores()
    {
        var client = Client();
        var login = await LoginAsync(client, "admin@menu-d.com.br", "Admin@12345");
        Assert.Equal("/admin", new Uri(client.BaseAddress!, login.Headers.Location!).AbsolutePath);

        var admin = await client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.Contains("/zabala", await admin.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Admin_edits_the_owner_login()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<UserAdminService>();
            var store = (await scope.ServiceProvider.GetRequiredService<StoreService>().GetMenuAsync("zabala"))!;
            var user = (await admin.CreateStoreUserAsync(store.Id, "Ana", "ana@antes.com", "Senha@123")).Value!;

            Assert.False((await admin.UpdateAsync(user.Id, "Ana", "lojista@zabala.com")).Succeeded); // já usado
            Assert.True((await admin.UpdateAsync(user.Id, "Ana Souza", "ana@depois.com")).Succeeded);
        }

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(Client(), "ana@antes.com", "Senha@123")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await LoginAsync(Client(), "ana@depois.com", "Senha@123")).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_is_rejected()
    {
        var res = await LoginAsync(Client(), "lojista@zabala.com", "errada");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("E-mail ou senha inválidos", WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Customer_wallet_login_works_but_never_opens_the_backoffice()
    {
        var client = Client();
        var visitor = WebUtility.HtmlDecode(await client.GetStringAsync("/perfil?loja=zabala"));
        Assert.Contains("Entrar com Google", visitor);
        Assert.Contains("A cada 10 pedidos, ganhe", visitor);

        // Sem Google configurado, em desenvolvimento entra o "Cliente Teste".
        var login = await client.GetAsync("/perfil/entrar?voltar=/zabala");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("/zabala", login.Headers.Location!.OriginalString);

        var wallet = WebUtility.HtmlDecode(await client.GetStringAsync("/perfil"));
        Assert.Contains("Olá, Cliente!", wallet);
        Assert.Matches("[1-9][0-9]{2}-[0-9]{3}", wallet);

        var menu = WebUtility.HtmlDecode(await client.GetStringAsync("/zabala"));
        Assert.Contains("Sua carteirinha", menu);

        var panel = await client.GetAsync("/painel");
        Assert.Equal(HttpStatusCode.Redirect, panel.StatusCode);
        Assert.StartsWith("/login", panel.Headers.Location!.PathAndQuery);
    }

    [Theory]
    [InlineData("//evil.com")]
    [InlineData("https://evil.com")]
    [InlineData("/\\evil.com")]
    public async Task Wallet_login_never_redirects_to_other_sites(string target)
    {
        var res = await Client().GetAsync("/perfil/entrar?voltar=" + Uri.EscapeDataString(target));
        Assert.Equal("/perfil", res.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("/carteirinha?loja=zabala", "/perfil?loja=zabala")] // QR code já impresso no balcão
    [InlineData("/carteirinha", "/perfil")]
    [InlineData("/carteirinha/dados", "/perfil/dados")]
    public async Task Old_wallet_links_go_to_the_profile(string old, string expected)
    {
        var res = await Client().GetAsync(old);
        Assert.Equal(HttpStatusCode.MovedPermanently, res.StatusCode);
        Assert.Equal(expected, res.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Old_wallet_login_link_still_works()
    {
        var res = await Client().GetAsync("/carteirinha/entrar?voltar=/zabala");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/zabala", res.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Deleting_wallet_account_requires_antiforgery_token()
    {
        var res = await Client().PostAsync("/perfil/excluir", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Privacy_policy_is_public()
    {
        var html = WebUtility.HtmlDecode(await Client().GetStringAsync("/privacidade"));
        Assert.Contains("Política de Privacidade", html);
        Assert.Contains("excluir sua conta", html);
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password)
    {
        var page = await client.GetStringAsync("/login");
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = token,
            ["Input.Email"] = email,
            ["Input.Password"] = password,
            ["Input.RememberMe"] = "false",
        }));
    }
}
