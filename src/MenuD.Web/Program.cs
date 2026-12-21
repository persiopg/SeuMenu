using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.FileProviders;
using SeuMenu.Infrastructure;
using SeuMenu.Infrastructure.Data;
using SeuMenu.Infrastructure.Storage;
using SeuMenu.Web;
using SeuMenu.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddInfrastructure(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddHostedService<BillingReminderWorker>();
// Consulta de CEP (ViaCEP) para preencher o endereço de entrega.
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<SeuMenu.Infrastructure.Services.CepService>(c => c.BaseAddress = new Uri(SeuMenu.Infrastructure.Services.CepService.BaseUrl));

// Chaves que protegem os cookies de login. No servidor ficam em disco permanente; sem isso,
// cada atualização do site desconectaria todo mundo.
if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
    builder.Services.AddDataProtection()
        .SetApplicationName("SeuMenu")
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath));

// Autenticação: cookies do ASP.NET Identity. Não há cadastro público: só o SuperAdmin cria usuários.
builder.Services.AddCascadingAuthenticationState();
var auth = builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme);
auth.AddIdentityCookies();
// Carteirinha de fidelidade: login do cliente com Google, em cookie separado.
auth.AddCustomerAuth(builder.Configuration);
builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/login";
    o.AccessDeniedPath = "/login";
    o.ExpireTimeSpan = TimeSpan.FromDays(7);
    o.SlidingExpiration = true;
});
builder.Services.AddAuthorization();

builder.Services.AddIdentityCore<ApplicationUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 8;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>()
    .AddDefaultTokenProviders();

// Revalida o cookie a cada 5 min: usuário bloqueado perde o acesso.
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(5));

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

// Imagens enviadas (logos/produtos)
var storage = app.Services.GetRequiredService<ImageStorageOptions>();
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(storage.RootPath),
    RequestPath = storage.RequestPath,
});

app.UseAuthentication();
app.UseCustomerIdentity();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapPost("/logout", async (SignInManager<ApplicationUser> signIn) =>
{
    await signIn.SignOutAsync();
    return Results.Redirect("/login");
});
app.MapCustomerEndpoints();

await DbSeeder.SeedAsync(app.Services);

app.Run();

public partial class Program;
