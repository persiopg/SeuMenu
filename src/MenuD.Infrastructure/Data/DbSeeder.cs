using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MenuD.Domain;

namespace MenuD.Infrastructure.Data;

public static class DbSeeder
{
    /// <summary>Aplica migrations, cria os papéis, o SuperAdmin (de configuração) e, opcionalmente, uma loja demo.</summary>
    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var config = sp.GetRequiredService<IConfiguration>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Seed");

        if (db.Database.IsRelational()) await db.Database.MigrateAsync();
        else await db.Database.EnsureCreatedAsync();

        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { Roles.SuperAdmin, Roles.StoreOwner, Roles.Waiter, Roles.Kitchen })
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));

        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var adminEmail = config["SuperAdmin:Email"];
        var adminPassword = config["SuperAdmin:Password"];
        if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword)
            && await users.FindByEmailAsync(adminEmail) is null)
        {
            var admin = new ApplicationUser { UserName = adminEmail, Email = adminEmail, EmailConfirmed = true, FullName = "Administrador" };
            var result = await users.CreateAsync(admin, adminPassword);
            if (result.Succeeded)
            {
                await users.AddToRoleAsync(admin, Roles.SuperAdmin);
                logger.LogInformation("SuperAdmin {Email} criado.", adminEmail);
            }
            else logger.LogError("Falha ao criar SuperAdmin: {Errors}", string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        if (config.GetValue<bool>("Seed:DemoStore"))
        {
            if (!await db.Stores.AnyAsync(s => s.Slug == "zabala"))
                await SeedDemoStoreAsync(db, users, logger);
            await FillDemoImagesAsync(db);
        }
    }

    private const string DemoImages = "/demo/zabala";

    /// <summary>Fotos da loja demo (wwwroot/demo/zabala), por nome de produto.</summary>
    private static readonly Dictionary<string, string> DemoProductImages = new()
    {
        ["X-Burger"] = $"{DemoImages}/x-burger.jpg",
        ["X-Bacon"] = $"{DemoImages}/x-bacon.jpg",
        ["Duplo Zabala"] = $"{DemoImages}/duplo-zabala.jpg",
        ["Refrigerante lata"] = $"{DemoImages}/refrigerante.jpg",
        ["Suco natural"] = $"{DemoImages}/suco.jpg",
    };

    /// <summary>Preenche logo e fotos da loja demo que estiverem vazios (não mexe no que o lojista trocou).</summary>
    private static async Task FillDemoImagesAsync(AppDbContext db)
    {
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Slug == "zabala");
        if (store is null) return;
        store.LogoPath ??= $"{DemoImages}/logo.svg";
        var products = await db.Products.Where(p => p.StoreId == store.Id && p.ImagePath == null).ToListAsync();
        foreach (var p in products)
            if (DemoProductImages.TryGetValue(p.Name, out var path)) p.ImagePath = path;
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoStoreAsync(AppDbContext db, UserManager<ApplicationUser> users, ILogger logger)
    {
        var store = new Store
        {
            Slug = "zabala",
            Plan = StorePlan.Completo,
            Name = "Zabala Burger",
            Description = "Hambúrgueres artesanais na brasa",
            WhatsAppNumber = "5511999999999",
            Address = "Rua Exemplo, 100 - Centro",
            OpeningHours = "Ter a Dom, 18h às 23h",
            DeliveryFee = 7m,
            AcceptsDineIn = true,
            TableCount = 10,
            LoyaltyEnabled = true,
            LoyaltyStampsRequired = 10,
            LoyaltyReward = "1 X-Burger",
            LoyaltyMinOrder = 30m,
            LoyaltyValidityDays = 180,
            MinimumOrder = 20m,
            PixKey = "pix@zabala.com.br",
            PrimaryColor = "#D62828",
            SecondaryColor = "#1D1D1D",
        };

        var burgers = new Category { StoreId = store.Id, Name = "Hambúrgueres", SortOrder = 0 };
        var drinks = new Category { StoreId = store.Id, Name = "Bebidas", SortOrder = 1 };
        store.Categories.AddRange([burgers, drinks]);

        Product Burger(string name, string desc, decimal price, int sort) => new()
        {
            StoreId = store.Id, CategoryId = burgers.Id, Name = name, Description = desc, Price = price, SortOrder = sort,
            Addons =
            [
                new() { Name = "Bacon", Price = 4m, MaxQuantity = 2 },
                new() { Name = "Queijo extra", Price = 3m, MaxQuantity = 2 },
                new() { Name = "Ovo", Price = 2.5m, MaxQuantity = 1 },
            ],
            Ingredients = [new() { Name = "Cebola" }, new() { Name = "Tomate" }, new() { Name = "Alface" }, new() { Name = "Molho da casa" }],
        };

        db.Stores.Add(store);
        db.Products.AddRange(
            Burger("X-Burger", "Pão brioche, blend 150g, queijo prato, alface, tomate, cebola e molho da casa.", 25.90m, 0),
            Burger("X-Bacon", "Pão brioche, blend 150g, queijo, bacon crocante, cebola e molho da casa.", 29.90m, 1),
            Burger("Duplo Zabala", "Dois blends de 150g, cheddar, cebola caramelizada e molho da casa.", 36.90m, 2),
            new Product { StoreId = store.Id, CategoryId = drinks.Id, Name = "Refrigerante lata", Description = "350ml", Price = 6m, StockQuantity = 48 },
            new Product { StoreId = store.Id, CategoryId = drinks.Id, Name = "Suco natural", Description = "500ml - laranja ou limão", Price = 9m, StockQuantity = 0 });
        await db.SaveChangesAsync();

        const string email = "lojista@zabala.com";
        if (await users.FindByEmailAsync(email) is null)
        {
            var owner = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, FullName = "Dono do Zabala", StoreId = store.Id };
            if ((await users.CreateAsync(owner, "Zabala@123")).Succeeded)
                await users.AddToRoleAsync(owner, Roles.StoreOwner);
        }
        logger.LogInformation("Loja demo /zabala criada (lojista: {Email} / Zabala@123).", email);
    }
}
