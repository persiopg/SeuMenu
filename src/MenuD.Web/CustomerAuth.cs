using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using MenuD.Infrastructure.Services;

namespace MenuD.Web;

/// <summary>
/// Login do cliente da carteirinha (Google). É separado do login de lojista/admin: outro cookie,
/// e a identidade do cliente nunca conta como "usuário autenticado" para as páginas do painel.
/// </summary>
public static class CustomerAuth
{
    public const string Scheme = "Cliente";
    public const string CustomerIdClaim = "menud:cliente_id";
    public const string FirstNameClaim = "menud:cliente_nome";

    public static bool GoogleConfigured(IConfiguration config) =>
        !string.IsNullOrWhiteSpace(config["Authentication:Google:ClientId"])
        && !string.IsNullOrWhiteSpace(config["Authentication:Google:ClientSecret"]);

    public static Guid? GetCustomerId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(CustomerIdClaim), out var id) ? id : null;

    public static string? GetCustomerFirstName(this ClaimsPrincipal user) => user.FindFirstValue(FirstNameClaim);

    public static AuthenticationBuilder AddCustomerAuth(this AuthenticationBuilder auth, IConfiguration config)
    {
        auth.AddCookie(Scheme, o =>
        {
            o.Cookie.Name = ".MenuD.Cliente";
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.ExpireTimeSpan = TimeSpan.FromDays(180);
            o.SlidingExpiration = true;
            o.LoginPath = ProfilePath;
        });

        if (GoogleConfigured(config))
        {
            auth.AddGoogle(o =>
            {
                o.ClientId = config["Authentication:Google:ClientId"]!;
                o.ClientSecret = config["Authentication:Google:ClientSecret"]!;
                o.SignInScheme = Scheme;
                o.Events.OnCreatingTicket = async ctx =>
                {
                    var subject = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                        ?? throw new InvalidOperationException("Google não informou o usuário.");
                    var loyalty = ctx.HttpContext.RequestServices.GetRequiredService<LoyaltyService>();
                    var customer = await loyalty.SignInWithGoogleAsync(subject,
                        ctx.Principal.FindFirstValue(ClaimTypes.Email), ctx.Principal.FindFirstValue(ClaimTypes.Name));
                    // O cookie guarda só o id e o primeiro nome (nada de e-mail/foto do Google).
                    ctx.Principal = Principal(customer.Id, customer.FirstName);
                };
                o.Events.OnRemoteFailure = ctx =>
                {
                    ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("MenuD.CustomerAuth")
                        .LogWarning(ctx.Failure, "Login com Google falhou: {Motivo}", ctx.Failure?.Message);
                    // Em desenvolvimento, mostra o motivo na tela (em produção fica só no log).
                    var detail = ctx.HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment()
                        ? "&motivo=" + Uri.EscapeDataString(ctx.Failure?.Message ?? "desconhecido") : "";
                    ctx.Response.Redirect(ProfilePath + "?erro=login" + detail);
                    ctx.HandleResponse();
                    return Task.CompletedTask;
                };
            });
        }
        return auth;
    }

    private static ClaimsPrincipal Principal(Guid id, string firstName) =>
        new(new ClaimsIdentity([new Claim(CustomerIdClaim, id.ToString()), new Claim(FirstNameClaim, firstName)], Scheme));

    /// <summary>
    /// Junta o cliente da carteirinha ao usuário da requisição como uma identidade NÃO autenticada:
    /// as páginas leem o id dele, mas [Authorize] continua valendo só para lojista/admin.
    /// </summary>
    public static IApplicationBuilder UseCustomerIdentity(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var result = await ctx.AuthenticateAsync(Scheme);
        if (result.Succeeded && result.Principal.GetCustomerId() is not null)
        {
            var claims = result.Principal.Claims.Where(c => c.Type is CustomerIdClaim or FirstNameClaim);
            ctx.User.AddIdentity(new ClaimsIdentity(claims)); // sem authenticationType = não autenticada
        }
        await next();
    });

    /// <summary>Página do cliente: pedidos, carteirinhas e "Meus dados".</summary>
    public const string ProfilePath = "/perfil";

    public static void MapCustomerEndpoints(this IEndpointRouteBuilder app)
    {
        // "/carteirinha" foi o primeiro endereço (está nos QR codes já impressos no balcão): continua valendo.
        foreach (var prefix in new[] { ProfilePath, "/carteirinha" })
        {
            app.MapGet(prefix + "/entrar", async (HttpContext ctx, IConfiguration config, IWebHostEnvironment env,
                LoyaltyService loyalty, string? voltar) =>
            {
                var returnUrl = SafeReturnUrl(voltar);
                if (GoogleConfigured(config))
                    return Results.Challenge(new AuthenticationProperties { RedirectUri = returnUrl }, [GoogleDefaults.AuthenticationScheme]);

                // Sem Google configurado: em desenvolvimento entra um cliente de teste, para dar para testar tudo.
                if (!env.IsDevelopment()) return Results.Redirect(ProfilePath + "?erro=indisponivel");
                var test = await loyalty.SignInWithGoogleAsync("dev-cliente-teste", "cliente@teste.local", "Cliente Teste");
                await ctx.SignInAsync(Scheme, Principal(test.Id, test.FirstName));
                return Results.Redirect(returnUrl);
            });

            app.MapPost(prefix + "/sair", async (HttpContext ctx, IAntiforgery antiforgery) =>
            {
                if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
                await ctx.SignOutAsync(Scheme);
                return Results.Redirect(ProfilePath);
            });

            // LGPD: o próprio cliente apaga a conta, os selos e os dados salvos.
            app.MapPost(prefix + "/excluir", async (HttpContext ctx, IAntiforgery antiforgery, LoyaltyService loyalty) =>
            {
                if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
                if (ctx.User.GetCustomerId() is { } id) await loyalty.DeleteCustomerAsync(id);
                await ctx.SignOutAsync(Scheme);
                return Results.Redirect(ProfilePath + "?excluida=1");
            });
        }

        // Endereços antigos das páginas: leva para o perfil, mantendo o resto do link (ex.: ?loja=zabala do QR code).
        app.MapGet("/carteirinha", (HttpContext ctx) => Results.Redirect(ProfilePath + ctx.Request.QueryString, permanent: true));
        app.MapGet("/carteirinha/dados", (HttpContext ctx) => Results.Redirect(ProfilePath + "/dados" + ctx.Request.QueryString, permanent: true));
    }

    /// <summary>Só volta para páginas do próprio site (evita redirecionar para outro domínio).</summary>
    public static string SafeReturnUrl(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' && !url.StartsWith("//") && !url.StartsWith("/\\") ? url : ProfilePath;
}
