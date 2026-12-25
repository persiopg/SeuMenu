using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

/// <summary>Mensalidade no cartão, com um Mercado Pago falso.</summary>
public class SubscriptionTests
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = At(12, 1);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class NoMail : IMailer
    {
        public bool Enabled => true;
        public List<(string Subject, string Text)> Sent { get; } = [];
        public Task SendAsync(IReadOnlyCollection<string> to, string subject, string text, string html, CancellationToken ct = default)
        {
            Sent.Add((subject, text));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGateway : ICardGateway
    {
        public bool Enabled => true;
        public bool Down { get; set; }
        public Dictionary<string, CardSubscription> Subs { get; } = [];
        public Dictionary<string, List<CardCharge>> Charges { get; } = [];
        public List<NewCardSubscription> Created { get; } = [];
        private void Check() { if (Down) throw new CardGatewayException("fora do ar"); }

        public Task<CardSubscription> CreateAsync(NewCardSubscription input, CancellationToken ct = default)
        {
            Check();
            Created.Add(input);
            var id = $"sub{Created.Count}";
            Charges[id] = [];
            return Task.FromResult(Subs[id] = new(id, SubscriptionStatus.Pending, input.Amount, $"https://mp.test/{id}", null));
        }
        public Task<CardSubscription> GetAsync(string id, CancellationToken ct = default) { Check(); return Task.FromResult(Subs[id]); }
        public Task CancelAsync(string id, CancellationToken ct = default) { Check(); Set(id, SubscriptionStatus.Canceled); return Task.CompletedTask; }
        public Task ChangeAmountAsync(string id, decimal amount, CancellationToken ct = default) { Check(); Subs[id] = Subs[id] with { Amount = amount }; return Task.CompletedTask; }
        public Task<List<CardCharge>> ListChargesAsync(string id, CancellationToken ct = default) { Check(); return Task.FromResult(Charges[id].ToList()); }
        public void Set(string id, SubscriptionStatus status, DateTimeOffset? next = null) => Subs[id] = Subs[id] with { Status = status, NextChargeAt = next };
    }

    private static DateTimeOffset At(int month, int day, int year = 2026) => new(year, month, day, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Due = new(2026, 12, 15);

    private readonly PooledDbContextFactory<AppDbContext> factory = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly FakeClock clock = new();
    private readonly NoMail mail = new();
    private readonly FakeGateway mp = new();
    private readonly BillingService billing;
    private readonly SubscriptionService cards;
    private readonly Store store = new() { Slug = "loja", Name = "Loja", WhatsAppNumber = "5511999999999", NextDueDate = Due };

    public SubscriptionTests()
    {
        billing = new BillingService(factory, mail, new EmailOptions(), clock, NullLogger<BillingService>.Instance, new MercadoPagoOptions { AccessToken = "x" });
        cards = new SubscriptionService(factory, mp, billing, new EmailOptions(), clock, NullLogger<SubscriptionService>.Instance);
        using var db = factory.CreateDbContext();
        db.AddRange(store, new ApplicationUser { UserName = "ana@x.com", Email = "ana@x.com", FullName = "Ana", StoreId = store.Id },
            new PlatformSettings { PixKey = "a@b.com", PixName = "Menu", PixCity = "SP" });
        db.SaveChanges();
    }

    private Store Current() { using var db = factory.CreateDbContext(); return db.Stores.AsNoTracking().Single(); }
    private Task<Result<string>> Start(BillingCycle cycle = BillingCycle.Monthly) => cards.StartAsync(store.Id, cycle, "ana@x.com");
    private async Task Activate(BillingCycle cycle = BillingCycle.Monthly)
    {
        Assert.True((await Start(cycle)).Succeeded);
        mp.Set($"sub{mp.Created.Count}", SubscriptionStatus.Active);
        Assert.True(await cards.SyncAsync(store.Id));
    }

    [Fact]
    public async Task Card_during_the_trial_is_charged_only_on_the_due_date()
    {
        Assert.Equal("https://mp.test/sub1", (await Start()).Value);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero), mp.Created[0].FirstChargeAt);
        Assert.Equal(120m, mp.Created[0].Amount);
        Assert.Equal("https://mp.test/sub1", (await Start()).Value); // voltou sem terminar: mesmo link
        Assert.Single(mp.Created);

        mp.Set("sub1", SubscriptionStatus.Active, At(12, 15));
        await cards.SyncAllAsync();
        Assert.Equal(Due, Current().NextDueDate); // cadastrar não é pagar
        Assert.False((await Start()).Succeeded);

        clock.Now = At(12, 15);
        mp.Charges["sub1"].Add(new("p1", true, false, 120m, At(12, 15)));
        mp.Set("sub1", SubscriptionStatus.Active, new DateTimeOffset(2027, 1, 15, 12, 0, 0, TimeSpan.Zero));
        await cards.SyncAllAsync();
        await cards.SyncAllAsync(); // repetir não paga de novo
        Assert.Equal(new DateOnly(2027, 1, 15), Current().NextDueDate);
        var payment = Assert.Single(await billing.ListPaymentsAsync(store.Id));
        Assert.Equal("p1", payment.ExternalId);
        Assert.False((await billing.UndoLastPaymentAsync(store.Id, payment.Id)).Succeeded);
    }

    [Fact]
    public async Task After_the_trial_the_card_is_charged_at_once_and_orders_come_back()
    {
        clock.Now = At(12, 24);
        Assert.True(Billing.IsSuspended(Current(), clock.Now));
        await Activate();
        Assert.Null(mp.Created[0].FirstChargeAt);
        Assert.False((await Start()).Succeeded); // cobrança em andamento: não abre outra
        mp.Charges["sub1"].Add(new("p1", true, false, 120m, At(12, 24)));
        await cards.SyncAsync(store.Id);
        Assert.False(Billing.IsSuspended(Current(), clock.Now));
        Assert.Equal(new DateOnly(2027, 1, 24), Current().NextDueDate);
    }

    [Fact]
    public async Task Yearly_can_be_card_or_pix_but_monthly_has_no_pix()
    {
        Assert.Null(billing.PixOffer(Current(), await billing.GetSettingsAsync(), null));
        Assert.DoesNotContain("BR.GOV.BCB.PIX", billing.ChargeUrl(Current(), await billing.GetSettingsAsync()).ToUpperInvariant());

        Assert.True((await Start()).Succeeded); // abriu o link do cartão e desistiu
        Assert.True((await cards.ChooseYearlyPixAsync(store.Id)).Succeeded);
        Assert.Equal(SubscriptionStatus.Canceled, mp.Subs["sub1"].Status);
        Assert.Contains("54071080.00", billing.PixOffer(Current(), await billing.GetSettingsAsync(), null));

        await Activate(BillingCycle.Yearly);
        Assert.Equal(1080m, mp.Created[1].Amount);
        Assert.False((await cards.ChooseYearlyPixAsync(store.Id)).Succeeded);
        var account = (await billing.GetAccountAsync(store.Id))!;
        Assert.Null(billing.PixOffer(account.Store, await billing.GetSettingsAsync(), account.Card));
        mp.Charges["sub2"].Add(new("p9", true, false, 1080m, At(12, 15)));
        await cards.SyncAsync(store.Id);
        Assert.Equal(new DateOnly(2027, 12, 15), Current().NextDueDate);
    }

    [Fact]
    public async Task Declined_card_gives_no_credit_and_can_be_replaced()
    {
        await Activate();
        clock.Now = At(12, 17);
        mp.Charges["sub1"].Add(new("p1", false, true, 120m, At(12, 15)));
        await cards.SyncAsync(store.Id);
        Assert.Equal(Due, Current().NextDueDate);
        await billing.SendDueNoticesAsync();
        Assert.Contains("recusado", mail.Sent.Last().Text);

        Assert.True((await Start()).Succeeded);
        Assert.Equal(SubscriptionStatus.Canceled, mp.Subs["sub1"].Status);
        Assert.Null(mp.Created[1].FirstChargeAt);
    }

    [Fact]
    public async Task Cancel_keeps_what_was_paid_and_counts_a_last_minute_charge()
    {
        await Activate();
        mp.Charges["sub1"].Add(new("p1", true, false, 120m, At(12, 15)));
        Assert.True((await cards.CancelAsync(store.Id)).Succeeded);
        Assert.Equal(new DateOnly(2027, 1, 15), Current().NextDueDate);
        Assert.Null(await cards.GetCurrentAsync(store.Id));
    }

    [Fact]
    public async Task When_the_provider_is_down_nothing_is_lost()
    {
        await Activate();
        mp.Down = true;
        Assert.False(await cards.SyncAsync(store.Id));
        Assert.False((await cards.CancelAsync(store.Id)).Succeeded);
        Assert.Equal(SubscriptionStatus.Active, (await cards.GetCurrentAsync(store.Id))!.Status);
        await cards.SyncAllAsync();
    }

    [Fact]
    public async Task Plan_change_updates_the_next_charges_and_active_card_blocks_disabling()
    {
        await Activate();
        var stores = new StoreService(factory);
        var input = (await stores.GetAsync(store.Id))!;
        input.Plan = StorePlan.Salao;
        Assert.True((await stores.SaveByAdminAsync(input)).Succeeded);
        await cards.SyncAsync(store.Id);
        Assert.Equal(200m, mp.Subs["sub1"].Amount);

        input.IsActive = false;
        Assert.False((await stores.SaveByAdminAsync(input)).Succeeded);
        input.IsActive = true;
        input.BillingCycle = BillingCycle.Yearly;
        Assert.False((await stores.SaveByAdminAsync(input)).Succeeded);
    }

    [Theory]
    [InlineData("2027-01-10", "2027-01-20", "2027-01-20")] // segue a próxima cobrança
    [InlineData("2027-01-10", "2027-01-10", "2027-02-10")] // data ainda não atualizada: um mês
    [InlineData("2026-12-10", null, "2027-01-10")]
    public void Due_after_a_charge(string charged, string? next, string expected) => Assert.Equal(DateOnly.Parse(expected),
        Billing.DueAfterCharge(new DateOnly(2026, 12, 1), BillingCycle.Monthly, DateOnly.Parse(charged), next is null ? null : DateOnly.Parse(next)));

    [Fact]
    public void Paying_early_never_loses_days() => Assert.Equal(new DateOnly(2027, 2, 20),
        Billing.DueAfterCharge(new DateOnly(2027, 1, 20), BillingCycle.Monthly, new DateOnly(2027, 1, 5), null));

    // ---------- Formato da API ----------

    private sealed class Handler(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> reply) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var (status, body) = reply(request, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static MercadoPagoGateway Gateway(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> reply) =>
        new(new HttpClient(new Handler(reply)) { BaseAddress = new Uri("https://api.test/") }, new MercadoPagoOptions { AccessToken = "TOKEN" }, NullLogger<MercadoPagoGateway>.Instance);

    [Fact]
    public async Task Create_sends_the_documented_body()
    {
        JsonElement sent = default;
        var gateway = Gateway((r, body) =>
        {
            Assert.Equal("Bearer TOKEN", r.Headers.Authorization!.ToString());
            Assert.Equal("/preapproval", r.RequestUri!.AbsolutePath);
            sent = JsonDocument.Parse(body!).RootElement.Clone();
            return (HttpStatusCode.Created, """{"id":"abc","status":"pending","init_point":"https://mp/x","auto_recurring":{"transaction_amount":"1080.00"}}""");
        });
        var created = await gateway.CreateAsync(new("Menu-D Essencial anual", "ref", "a@b.com", BillingCycle.Yearly, 1080m, At(12, 15), "https://site/painel/plano"));
        Assert.Equal((SubscriptionStatus.Pending, 1080m, "https://mp/x"), (created.Status, created.Amount, created.CheckoutUrl));
        var recurring = sent.GetProperty("auto_recurring");
        Assert.Equal((12, "months", 1080m, "BRL", "2026-12-15T15:00:00.000Z"), (recurring.GetProperty("frequency").GetInt32(), recurring.GetProperty("frequency_type").GetString(),
            recurring.GetProperty("transaction_amount").GetDecimal(), recurring.GetProperty("currency_id").GetString(), recurring.GetProperty("start_date").GetString()));
        Assert.Equal("pending", sent.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Charges_are_paged_and_only_approved_is_money()
    {
        static string Item(int id, string status, string? payment) =>
            $$"""{"id":{{id}},"status":"{{status}}","transaction_amount":"120.00","debit_date":"2026-12-15T09:00:00.000-04:00","payment":{{(payment is null ? "null" : $$"""{"id":{{id + 1000}},"status":"{{payment}}"}""")}}}""";
        var all = Enumerable.Range(1, 14).Select(i => Item(i, "processed", "approved")).Append(Item(15, "processed", "rejected")).Append(Item(16, "scheduled", null)).ToList();
        var gateway = Gateway((r, _) =>
        {
            var offset = int.Parse(System.Web.HttpUtility.ParseQueryString(r.RequestUri!.Query)["offset"]!);
            return (HttpStatusCode.OK, $$"""{"results":[{{string.Join(",", all.Skip(offset).Take(15))}}]}""");
        });
        var charges = await gateway.ListChargesAsync("abc");
        Assert.Equal(16, charges.Count);
        Assert.Equal(14, charges.Count(c => c.Approved));
        Assert.Equal("1015", Assert.Single(charges, c => c.Declined).PaymentId);
        Assert.Equal(120m, charges[0].Amount);
    }

    [Fact]
    public async Task Provider_errors_become_one_exception() =>
        await Assert.ThrowsAsync<CardGatewayException>(() => Gateway((_, _) => (HttpStatusCode.BadRequest, "{}")).GetAsync("abc"));
}
