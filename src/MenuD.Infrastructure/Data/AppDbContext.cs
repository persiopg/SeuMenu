using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MenuD.Domain;

namespace MenuD.Infrastructure.Data;

public class ApplicationUser : IdentityUser
{
    public string FullName { get; set; } = "";
    /// <summary>Loja do usuário lojista. Null para o SuperAdmin.</summary>
    public Guid? StoreId { get; set; }
    public Store? Store { get; set; }
}

public static class Roles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string StoreOwner = "Lojista";
    /// <summary>Equipe da loja: lança pedidos e cuida das contas das mesas.</summary>
    public const string Waiter = "Garcom";
    /// <summary>Equipe da loja: só vê o que preparar, sem preços nem dados do cliente.</summary>
    public const string Kitchen = "Cozinha";

    /// <summary>Quem atende o salão (para o [Authorize] das páginas).</summary>
    public const string Floor = StoreOwner + "," + Waiter;
    public const string KitchenArea = StoreOwner + "," + Kitchen;
    public const string AnyStoreUser = StoreOwner + "," + Waiter + "," + Kitchen;

    public static readonly string[] Staff = [Waiter, Kitchen];

    public static string Label(string role) => role switch
    {
        SuperAdmin => "Administrador",
        Waiter => "Garçom",
        Kitchen => "Cozinha",
        _ => "Lojista",
    };

    /// <summary>Primeira página de cada papel depois do login.</summary>
    public static string HomeFor(System.Security.Claims.ClaimsPrincipal user) =>
        user.IsInRole(SuperAdmin) ? "/admin"
        : user.IsInRole(StoreOwner) ? "/painel"
        : user.IsInRole(Waiter) ? "/painel/contas"
        : user.IsInRole(Kitchen) ? "/painel/cozinha"
        : "/painel";
}

public static class AppClaims
{
    public const string StoreId = "store_id";
}

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductAddon> ProductAddons => Set<ProductAddon>();
    public DbSet<ProductIngredient> ProductIngredients => Set<ProductIngredient>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OrderStatusChange> OrderStatusChanges => Set<OrderStatusChange>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerAddress> CustomerAddresses => Set<CustomerAddress>();
    public DbSet<LoyaltyStamp> LoyaltyStamps => Set<LoyaltyStamp>();
    public DbSet<StorePayment> StorePayments => Set<StorePayment>();
    public DbSet<StoreSubscription> StoreSubscriptions => Set<StoreSubscription>();
    public DbSet<BillingNotice> BillingNotices => Set<BillingNotice>();
    public DbSet<PlatformSettings> PlatformSettings => Set<PlatformSettings>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<StoreOpeningPeriod> OpeningPeriods => Set<StoreOpeningPeriod>();
    public DbSet<DeliveryZone> DeliveryZones => Set<DeliveryZone>();
    public DbSet<ProductSize> ProductSizes => Set<ProductSize>();
    public DbSet<Coupon> Coupons => Set<Coupon>();
    public DbSet<CustomerReminder> CustomerReminders => Set<CustomerReminder>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(10, 2);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.FullName).HasMaxLength(120);
            e.HasOne(u => u.Store).WithMany().HasForeignKey(u => u.StoreId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Store>(e =>
        {
            e.HasIndex(s => s.Slug).IsUnique();
            e.Property(s => s.Slug).HasMaxLength(40);
            e.Property(s => s.Name).HasMaxLength(120);
            e.Property(s => s.Description).HasMaxLength(500);
            e.Property(s => s.PrimaryColor).HasMaxLength(9);
            e.Property(s => s.SecondaryColor).HasMaxLength(9);
            e.Property(s => s.WhatsAppNumber).HasMaxLength(20);
            e.Property(s => s.Address).HasMaxLength(250);
            e.Property(s => s.City).HasMaxLength(100);
            e.Property(s => s.State).HasMaxLength(2);
            e.Property(s => s.OpeningHours).HasMaxLength(250);
            e.Property(s => s.PixKey).HasMaxLength(120);
            e.Property(s => s.LogoPath).HasMaxLength(300);
            e.Property(s => s.LoyaltyReward).HasMaxLength(120);
            e.Ignore(s => s.DineInActive);
            // Lojas criadas antes dos planos ficam no Completo, para não perder nada. Loja nova sempre grava o plano escolhido.
            e.Property(s => s.Plan).HasDefaultValue(StorePlan.Completo).HasSentinel((StorePlan)0);
            e.Property(s => s.Version).IsConcurrencyToken();
            e.HasMany(s => s.Categories).WithOne().HasForeignKey(c => c.StoreId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(s => s.OpeningPeriods).WithOne().HasForeignKey(p => p.StoreId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(s => s.DeliveryZones).WithOne().HasForeignKey(z => z.StoreId).OnDelete(DeleteBehavior.Cascade);
            e.Ignore(s => s.MinDeliveryFee);
        });

        b.Entity<Category>(e =>
        {
            e.Property(c => c.Name).HasMaxLength(80);
            e.HasIndex(c => new { c.StoreId, c.SortOrder });
            e.HasMany(c => c.Products).WithOne(p => p.Category).HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Product>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(120);
            e.Property(p => p.Description).HasMaxLength(1000);
            e.Property(p => p.ImagePath).HasMaxLength(300);
            e.Property(p => p.StockQuantity).IsConcurrencyToken();
            e.HasIndex(p => p.StoreId);
            e.HasOne<Store>().WithMany().HasForeignKey(p => p.StoreId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(p => p.Addons).WithOne().HasForeignKey(a => a.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(p => p.Ingredients).WithOne().HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(p => p.Sizes).WithOne().HasForeignKey(s => s.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.Ignore(p => p.HasSizes);
            e.Ignore(p => p.MinPrice);
        });

        b.Entity<ProductAddon>().Property(a => a.Name).HasMaxLength(80);
        b.Entity<ProductSize>().Property(s => s.Name).HasMaxLength(40);
        b.Entity<DeliveryZone>(e =>
        {
            e.Property(z => z.Name).HasMaxLength(100);
            e.HasIndex(z => z.StoreId);
        });
        b.Entity<StoreOpeningPeriod>(e =>
        {
            e.HasIndex(p => p.StoreId);
            e.Ignore(p => p.CrossesMidnight);
        });
        b.Entity<Coupon>(e =>
        {
            e.HasIndex(c => new { c.StoreId, c.Code }).IsUnique();
            e.Property(c => c.Code).HasMaxLength(MenuD.Domain.Coupons.MaxCodeLength);
            e.Property(c => c.Uses).IsConcurrencyToken();
            e.HasOne<Store>().WithMany().HasForeignKey(c => c.StoreId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<ProductIngredient>().Property(i => i.Name).HasMaxLength(80);

        b.Entity<Order>(e =>
        {
            e.HasIndex(o => new { o.StoreId, o.Number }).IsUnique();
            e.HasIndex(o => new { o.StoreId, o.CreatedAt });
            e.HasIndex(o => new { o.StoreId, o.PhoneKey, o.Number });
            e.HasOne<Store>().WithMany().HasForeignKey(o => o.StoreId).OnDelete(DeleteBehavior.Cascade);
            e.Property(o => o.CustomerName).HasMaxLength(120);
            e.Property(o => o.CustomerPhone).HasMaxLength(30);
            e.Property(o => o.PhoneKey).HasMaxLength(15);
            e.Property(o => o.CreatedBy).HasMaxLength(120);
            e.Property(o => o.Notes).HasMaxLength(500);
            e.Property(o => o.TableNumber).HasMaxLength(10);
            e.Property(o => o.RewardRedeemed).HasMaxLength(120);
            // Dois aparelhos na mesma conta: quem salvar depois recebe erro, em vez de fechar ou devolver estoque duas vezes.
            e.Property(o => o.Status).IsConcurrencyToken();
            e.Property(o => o.PaidAt).IsConcurrencyToken();
            e.Property(o => o.CouponCode).HasMaxLength(MenuD.Domain.Coupons.MaxCodeLength);
            // Cliente excluiu a conta: o pedido fica, sem o vínculo.
            e.HasOne<Customer>().WithMany().HasForeignKey(o => o.CustomerId).OnDelete(DeleteBehavior.SetNull);
            e.OwnsOne(o => o.Address, a =>
            {
                a.Property(x => x.Street).HasMaxLength(200);
                a.Property(x => x.Number).HasMaxLength(20);
                a.Property(x => x.Complement).HasMaxLength(100);
                a.Property(x => x.Neighborhood).HasMaxLength(100);
                a.Property(x => x.Reference).HasMaxLength(200);
                a.Property(x => x.ZipCode).HasMaxLength(9);
            });
            e.HasMany(o => o.Items).WithOne().HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(o => o.StatusHistory).WithOne().HasForeignKey(h => h.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OrderItem>(e =>
        {
            e.Property(i => i.ProductName).HasMaxLength(120);
            e.Property(i => i.SizeName).HasMaxLength(40);
            e.Property(i => i.SecondFlavorName).HasMaxLength(120);
            e.Ignore(i => i.Title);
            e.Property(i => i.Notes).HasMaxLength(300);
            e.HasMany(i => i.Addons).WithOne().HasForeignKey(a => a.OrderItemId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CustomerReminder>(e =>
        {
            e.HasIndex(r => new { r.StoreId, r.PhoneKey });
            e.Property(r => r.PhoneKey).HasMaxLength(15);
            e.HasOne<Store>().WithMany().HasForeignKey(r => r.StoreId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OrderItemAddon>().Property(a => a.Name).HasMaxLength(80);

        b.Entity<OrderStatusChange>(e =>
        {
            e.Property(h => h.Reason).HasMaxLength(OrderFlow.MaxReasonLength);
            e.Property(h => h.ChangedBy).HasMaxLength(120);
            e.HasIndex(h => h.OrderId);
        });

        b.Entity<Customer>(e =>
        {
            e.HasIndex(c => c.GoogleSubject).IsUnique();
            e.HasIndex(c => c.Code).IsUnique();
            e.Property(c => c.GoogleSubject).HasMaxLength(100);
            e.Property(c => c.Email).HasMaxLength(256);
            e.Property(c => c.Name).HasMaxLength(120);
            e.Property(c => c.Code).HasMaxLength(Loyalty.CodeLength);
            e.Property(c => c.Phone).HasMaxLength(30);
            e.Ignore(c => c.FirstName);
        });

        b.Entity<CustomerAddress>(e =>
        {
            e.HasIndex(a => a.CustomerId);
            e.Property(a => a.Label).HasMaxLength(CustomerAddress.LabelMaxLength);
            // Conta excluída: os endereços vão junto.
            e.HasOne<Customer>().WithMany().HasForeignKey(a => a.CustomerId).OnDelete(DeleteBehavior.Cascade);
            e.OwnsOne(a => a.Address, a =>
            {
                a.Property(x => x.Street).HasMaxLength(200);
                a.Property(x => x.Number).HasMaxLength(20);
                a.Property(x => x.Complement).HasMaxLength(100);
                a.Property(x => x.Neighborhood).HasMaxLength(100);
                a.Property(x => x.Reference).HasMaxLength(200);
                a.Property(x => x.ZipCode).HasMaxLength(9);
            });
            e.Navigation(a => a.Address).IsRequired();
        });

        b.Entity<StorePayment>(e =>
        {
            e.HasIndex(p => new { p.StoreId, p.PaidAt });
            e.Property(p => p.RecordedBy).HasMaxLength(120);
            e.Property(p => p.ExternalId).HasMaxLength(64);
            e.HasIndex(p => p.ExternalId).IsUnique();
            e.HasOne<Store>().WithMany().HasForeignKey(p => p.StoreId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<StoreSubscription>(e =>
        {
            e.HasIndex(s => s.ExternalId).IsUnique();
            e.HasIndex(s => new { s.StoreId, s.Status });
            e.Property(s => s.ExternalId).HasMaxLength(64);
            e.Property(s => s.PayerEmail).HasMaxLength(256);
            e.Property(s => s.CheckoutUrl).HasMaxLength(1000);
            e.HasOne<Store>().WithMany().HasForeignKey(s => s.StoreId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<BillingNotice>(e =>
        {
            e.HasIndex(n => new { n.StoreId, n.DueDate, n.Kind });
            e.Property(n => n.SentTo).HasMaxLength(500);
            e.HasOne<Store>().WithMany().HasForeignKey(n => n.StoreId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PlatformSettings>(e =>
        {
            e.Property(s => s.Id).ValueGeneratedNever();
            e.Property(s => s.PixKey).HasMaxLength(77);
            e.Property(s => s.PixName).HasMaxLength(60);
            e.Property(s => s.PixCity).HasMaxLength(60);
            e.Property(s => s.SupportWhatsApp).HasMaxLength(20);
            e.Property(s => s.VapidPublicKey).HasMaxLength(100);
            e.Property(s => s.VapidPrivateKey).HasMaxLength(100);
            e.Ignore(s => s.HasPix);
        });

        b.Entity<PushSubscription>(e =>
        {
            e.HasIndex(p => p.Endpoint).IsUnique();
            e.HasIndex(p => p.StoreId);
            e.Property(p => p.Endpoint).HasMaxLength(1000);
            e.Property(p => p.P256dh).HasMaxLength(200);
            e.Property(p => p.Auth).HasMaxLength(100);
            e.Property(p => p.Device).HasMaxLength(60);
            e.HasOne<Store>().WithMany().HasForeignKey(p => p.StoreId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<LoyaltyStamp>(e =>
        {
            e.HasIndex(s => s.OrderId).IsUnique();
            e.HasIndex(s => new { s.StoreId, s.CustomerId });
            e.HasOne<Store>().WithMany().HasForeignKey(s => s.StoreId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Customer>().WithMany().HasForeignKey(s => s.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
