using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;
using MenuD.Infrastructure.Storage;

namespace MenuD.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config, string contentRoot)
    {
        var connectionString = config.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default não configurada.");

        // Factory para componentes Blazor interativos (um contexto por operação);
        // também registra AppDbContext como scoped para o Identity.
        services.AddDbContextFactory<AppDbContext>(o => o.UseNpgsql(connectionString), ServiceLifetime.Scoped);

        services.AddScoped<StoreService>();
        services.AddScoped<CatalogService>();
        services.AddScoped<OrderService>();
        services.AddScoped<UserAdminService>();
        services.AddScoped<LoyaltyService>();
        services.AddScoped<BillingService>();
        services.AddScoped<SubscriptionService>();
        services.AddSingleton(config.GetSection("MercadoPago").Get<MercadoPagoOptions>() ?? new MercadoPagoOptions());
        services.AddScoped<CouponService>();
        services.AddScoped<ReportService>();
        services.AddScoped<GrowthService>();
        services.AddScoped<CustomerHistoryService>();
        services.AddScoped<SignupService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(config.GetSection("Email").Get<EmailOptions>() ?? new EmailOptions());
        services.AddSingleton<IMailer, SmtpMailer>();

        var storage = config.GetSection("Storage").Get<ImageStorageOptions>() ?? new ImageStorageOptions();
        if (!Path.IsPathRooted(storage.RootPath))
            storage.RootPath = Path.GetFullPath(Path.Combine(contentRoot, storage.RootPath));
        Directory.CreateDirectory(storage.RootPath);
        services.AddSingleton(storage);
        services.AddSingleton<IImageStorage, LocalImageStorage>();

        return services;
    }
}
