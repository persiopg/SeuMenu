using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

/// <summary>Mensagens prontas para o cliente.</summary>
public class CustomerMessagesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);
    private const string Url = "https://x/zabala";

    private static List<CustomerMessage> For(int daysAgo, UsualOrder? usual = null, params Coupon[] coupons) =>
        CustomerMessages.For("ana souza", "Zabala", Url, Now.AddDays(-daysAgo), usual, coupons, Now);

    [Fact]
    public void Every_message_greets_and_only_what_fits_the_customer_appears()
    {
        Assert.All(For(0), m => Assert.StartsWith("Olá, Ana! Aqui é da Zabala.", m.Text));
        Assert.Contains(For(0), m => m.Title == "Mandar o cardápio" && m.Text.EndsWith(Url));
        Assert.Contains(For(1), m => m.Title.StartsWith("Agradecer"));
        Assert.DoesNotContain(For(1), m => m.Title == "Sentimos sua falta");
        Assert.Equal(2, For(8).Count);
        Assert.Contains(For(15), m => m.Title == "Sentimos sua falta");
        Assert.DoesNotContain(For(15), m => m.Title.StartsWith("Agradecer"));
    }

    [Fact]
    public void Usual_order_lists_the_items_with_choices()
    {
        var item = new OrderItem { ProductName = "X-Burger", Quantity = 2, RemovedIngredients = ["cebola"], Addons = [new() { Name = "Bacon", Quantity = 1 }] };
        var text = For(8, new UsualOrder(UsualKind.SameOrder, [item], 2, 3)).Single(m => m.Title == "Oferecer o de sempre").Text;
        Assert.Contains("\n2x X-Burger (com Bacon, sem cebola)\n", text);
    }

    [Fact]
    public void Coupon_message_tells_code_and_conditions()
    {
        var c = new Coupon { Code = "VOLTA10", Kind = CouponKind.Percent, Value = 10, MinOrder = 30, ExpiresOn = new(2026, 12, 31) };
        var text = For(8, null, c).Single(m => m.Title == "Dar o cupom VOLTA10").Text;
        Assert.Contains($"*VOLTA10*, com 10% de desconto em pedidos a partir de {Formatting.Money(30)}. Vale até 31/12/2026.", text);
    }

    [Fact]
    public async Task Only_coupons_the_customer_can_still_use()
    {
        var factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var store = Guid.NewGuid();
        Coupon C(string code) => new() { StoreId = store, Code = code, Value = 10 };
        var once = C("PRIMEIRA"); once.OncePerPhone = true;
        var expired = C("VENCIDO"); expired.ExpiresOn = new(2026, 1, 1);
        var off = C("DESLIGADO"); off.IsActive = false;
        var full = C("ESGOTADO"); full.MaxUses = 1; full.Uses = 1;
        await using (var db = factory.CreateDbContext())
        {
            db.Coupons.AddRange(C("LIVRE"), once, expired, off, full, new Coupon { StoreId = Guid.NewGuid(), Code = "OUTRALOJA", Value = 1 });
            db.Orders.Add(new Order { StoreId = store, Number = 1, CustomerName = "Ana", PhoneKey = "11999998888", CouponCode = "PRIMEIRA" });
            await db.SaveChangesAsync();
        }
        var service = new CouponService(factory);
        Assert.Equal(["LIVRE"], (await service.ListUsableAsync(store, "11999998888")).Select(c => c.Code));
        Assert.Equal(["LIVRE", "PRIMEIRA"], (await service.ListUsableAsync(store, "11911112222")).Select(c => c.Code));
    }
}
