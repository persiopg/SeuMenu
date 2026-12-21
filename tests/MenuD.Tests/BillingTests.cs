using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using SeuMenu.Domain;
using SeuMenu.Infrastructure.Data;
using SeuMenu.Infrastructure.Services;

namespace SeuMenu.Tests;

public class BillingTests
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeMailer : IMailer
    {
        public bool Enabled { get; set; } = true;
        public bool Broken { get; set; }
        public List<(string To, string Subject, string Text, string Html)> Sent { get; } = [];

        public Task SendAsync(IReadOnlyCollection<string> to, string subject, string text, string html, CancellationToken ct = default)
        {
            if (Broken) throw new InvalidOperationException("fora do ar");
            Sent.Add((string.Join(",", to), subject, text, html));
            return Task.CompletedTask;
        }
    }

    private static readonly DateOnly Due = new(2026, 12, 10);

    private readonly PooledDbContextFactory<AppDbContext> factory = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly FakeClock clock = new();
    private readonly FakeMailer mailer = new();
    private readonly BillingService billing;
    private readonly Store store;
    private readonly Product product;

    public BillingTests()
    {
        billing = new BillingService(factory, mailer, new EmailOptions(), clock, NullLogger<BillingService>.Instance);
        store = new Store { Slug = "loja", Name = "Loja & Cia", WhatsAppNumber = "5511999999999", NextDueDate = Due };
        var category = new Category { StoreId = store.Id, Name = "Lanches" };
        product = new Product { StoreId = store.Id, CategoryId = category.Id, Name = "X-Burger", Price = 20m };
        using var db = factory.CreateDbContext();
        db.AddRange(store, category, product,
            new ApplicationUser { UserName = "ana@x.com", Email = "ana@x.com", FullName = "Ana", StoreId = store.Id },
            new ApplicationUser { UserName = "ex@x.com", Email = "ex@x.com", FullName = "Ex", StoreId = store.Id, LockoutEnd = DateTimeOffset.MaxValue });
        db.SaveChanges();
    }

    private void GoTo(int month, int day) => clock.Now = new DateTimeOffset(2026, month, day, 15, 0, 0, TimeSpan.Zero);

    private Store Current()
    {
        using var db = factory.CreateDbContext();
        return db.Stores.AsNoTracking().Single();
    }

    [Theory]
    [InlineData("2026-12-04", BillingStatus.UpToDate)]
    [InlineData("2026-12-05", BillingStatus.DueSoon)]
    [InlineData("2026-12-10", BillingStatus.DueSoon)]
    [InlineData("2026-12-11", BillingStatus.Overdue)]
    [InlineData("2026-12-17", BillingStatus.Overdue)]
    [InlineData("2026-12-18", BillingStatus.Suspended)]
    public void Status_follows_the_due_date(string today, BillingStatus expected) =>
        Assert.Equal(expected, Billing.StatusOf(store, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Day_changes_at_midnight_in_brazil()
    {
        Assert.Equal(new DateOnly(2026, 12, 17), Billing.Today(new DateTimeOffset(2026, 12, 18, 2, 59, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 18), Billing.Today(new DateTimeOffset(2026, 12, 18, 3, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task Suspended_store_keeps_the_menu_but_takes_no_orders_until_paid()
    {
        var orders = new OrderService(factory, clock);
        var stores = new StoreService(factory, clock);
        PlaceOrderRequest Order() => new()
        {
            CustomerName = "Bia", CustomerPhone = "11988887777", Fulfillment = FulfillmentType.Pickup, PaymentMethod = PaymentMethods.Pix,
            Items = [new CartLine { ProductId = product.Id }],
        };

        GoTo(12, 17);
        Assert.True((await orders.PlaceOrderAsync("loja", Order())).Succeeded);

        GoTo(12, 18);
        Assert.False((await stores.GetMenuAsync("loja"))!.IsOpen);
        Assert.Equal(["A loja está fechada no momento."], (await orders.PlaceOrderAsync("loja", Order())).Errors);
        Assert.False((await orders.PlaceCounterOrderAsync(store.Id, Order())).Succeeded);

        Assert.True((await billing.RecordPaymentAsync(store.Id, Due, "Admin")).Succeeded);
        Assert.Equal(new DateOnly(2027, 1, 18), Current().NextDueDate); // estava pausada: conta de hoje
        Assert.True((await stores.GetMenuAsync("loja"))!.IsOpen);
        Assert.True((await orders.PlaceOrderAsync("loja", Order())).Succeeded);
    }

    [Fact]
    public async Task Paying_moves_the_due_date_only_once_and_can_be_undone()
    {
        var paid = await billing.RecordPaymentAsync(store.Id, Due, "Admin");
        Assert.Equal(120m, paid.Value!.Amount);
        Assert.Equal(new DateOnly(2027, 1, 10), Current().NextDueDate); // pagou antes: não perde dias

        Assert.False((await billing.RecordPaymentAsync(store.Id, Due, "Admin")).Succeeded); // clique repetido
        Assert.Single(await billing.ListPaymentsAsync(store.Id));

        Assert.True((await billing.UndoLastPaymentAsync(store.Id, paid.Value.Id)).Succeeded);
        Assert.Equal(Due, Current().NextDueDate);
        Assert.Empty(await billing.ListPaymentsAsync(store.Id));
    }

    [Fact]
    public async Task Yearly_plan_charges_the_whole_year()
    {
        using (var db = factory.CreateDbContext())
        {
            db.Stores.Single().BillingCycle = BillingCycle.Yearly;
            db.SaveChanges();
        }
        var paid = await billing.RecordPaymentAsync(store.Id, Due, "Admin");
        Assert.Equal(1080m, paid.Value!.Amount);
        Assert.Equal(new DateOnly(2027, 12, 10), paid.Value.NewDueDate);
    }

    [Fact]
    public async Task Store_without_due_date_is_never_charged_or_suspended()
    {
        Assert.True((await billing.SetDueDateAsync(store.Id, null)).Succeeded);
        GoTo(12, 31);
        Assert.Equal(BillingStatus.NotBilled, (await billing.GetAccountAsync(store.Id))!.Status);
        Assert.Equal(0, await billing.SendDueNoticesAsync());
        Assert.False((await billing.SetDueDateAsync(store.Id, Due)).Succeeded); // data no passado pausaria na hora
    }

    [Fact]
    public async Task Each_notice_is_sent_once_and_only_to_active_logins()
    {
        Assert.Equal(0, await billing.SendDueNoticesAsync()); // ainda longe do vencimento
        foreach (var day in new[] { 5, 8, 10, 11, 15, 18, 25 })
        {
            GoTo(12, day);
            await billing.SendDueNoticesAsync();
            await billing.SendDueNoticesAsync();
        }

        Assert.Equal(3, mailer.Sent.Count);
        Assert.All(mailer.Sent, m => Assert.Equal("ana@x.com", m.To));
        Assert.Contains("vence em 10/12/2026", mailer.Sent[0].Subject);
        Assert.Contains("18/12/2026", mailer.Sent[1].Text);
        Assert.Contains("pausados", mailer.Sent[2].Subject);
        Assert.Equal(3, (await billing.ListNoticesAsync(store.Id)).Count);
    }

    [Fact]
    public async Task Failed_email_is_tried_again_and_never_blocks_the_payment()
    {
        GoTo(12, 8);
        mailer.Broken = true;
        Assert.Equal(0, await billing.SendDueNoticesAsync());
        Assert.False((await billing.SendNoticeAsync(store.Id)).Succeeded);

        mailer.Broken = false;
        Assert.Equal(1, await billing.SendDueNoticesAsync());

        mailer.Broken = true;
        Assert.True((await billing.RecordPaymentAsync(store.Id, Due, "Admin")).Succeeded);
    }

    [Fact]
    public async Task Email_carries_the_pix_and_escapes_the_store_name()
    {
        var saved = await billing.SaveSettingsAsync(new PlatformSettings { PixKey = "(16) 99999-8888", PixName = "José da Silva", PixCity = "Ribeirão Preto", SupportWhatsApp = "16 99999-8888" });
        Assert.Equal("+5516999998888", saved.Value!.PixKey);
        Assert.Equal("5516999998888", saved.Value.SupportWhatsApp);

        GoTo(12, 8);
        await billing.SendDueNoticesAsync();
        var pix = BillingService.PixFor(Current(), await billing.GetSettingsAsync())!;
        Assert.Contains(pix, mailer.Sent[0].Text);
        Assert.Contains(pix, mailer.Sent[0].Html);

        GoTo(12, 18);
        await billing.SendDueNoticesAsync();
        Assert.DoesNotContain("<script", mailer.Sent[1].Html);
        Assert.Contains(Uri.EscapeDataString(pix), billing.ChargeUrl(Current(), await billing.GetSettingsAsync()));
    }

    [Fact]
    public void Pix_code_follows_the_central_bank_layout()
    {
        Assert.Equal(0x29B1, PixCode.Crc16("123456789")); // valor de referência do CRC-16/CCITT-FALSE

        // Exemplo do Manual de Padrões do Banco Central.
        const string official = "00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***6304";
        Assert.Equal(0x1D3D, PixCode.Crc16(official));

        var code = PixCode.Build("123e4567-e12b-12d1-a456-426655440000", "José da Silva", "Ribeirão Preto", 1080m, "MENUDzabala");
        Assert.StartsWith("00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-426655440000520400005303986", code);
        Assert.Contains("54071080.00" + "5802BR" + "5913Jose da Silva" + "6014Ribeirao Preto" + "62150511MENUDZABALA" + "6304", code);
        Assert.Equal(PixCode.Crc16(code[..^4]).ToString("X4"), code[^4..]);
    }

    [Theory]
    [InlineData("123.456.789-09", "12345678909")]
    [InlineData("12.345.678/0001-95", "12345678000195")]
    [InlineData("(16) 99999-8888", "+5516999998888")]
    [InlineData("+55 16 99999-8888", "+5516999998888")]
    [InlineData("Pix@Loja.com", "pix@loja.com")]
    [InlineData("123E4567-E12B-12D1-A456-426655440000", "123e4567-e12b-12d1-a456-426655440000")]
    [InlineData("12345", null)]
    [InlineData("minha chave", null)]
    public void Pix_key_is_normalized(string typed, string? expected) => Assert.Equal(expected, PixCode.NormalizeKey(typed));
}
