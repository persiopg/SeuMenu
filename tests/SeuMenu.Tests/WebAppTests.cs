using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SeuMenu.Infrastructure.Data;

namespace SeuMenu.Tests;

/// <summary>Sobe o site de verdade (com banco em memória e loja demo) e testa as rotas principais.</summary>
public class SeuMenuFactory : WebApplicationFactory<Program>
{
    private readonly string dbName = Guid.NewGuid().ToString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Storage:RootPath", Path.Combine(Path.GetTempPath(), "seumenu-tests"));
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

public class WebAppTests(SeuMenuFactory factory) : IClassFixture<SeuMenuFactory>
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
        var login = await LoginAsync(client, "admin@seumenu.com", "Admin@12345");
        Assert.Equal("/admin", new Uri(client.BaseAddress!, login.Headers.Location!).AbsolutePath);

        var admin = await client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.Contains("/zabala", await admin.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Wrong_password_is_rejected()
    {
        var res = await LoginAsync(Client(), "lojista@zabala.com", "errada");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("E-mail ou senha inválidos", WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync()));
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
