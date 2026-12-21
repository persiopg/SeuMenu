using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

/// <summary>Aviso de pedido no celular (Web Push): criptografia, assinatura VAPID, envio e fila.</summary>
public class PushTests
{
    /// <summary>Finge ser o serviço de push do navegador (FCM/Apple/Mozilla), sem internet.</summary>
    private sealed class FakePushService(Func<HttpRequestMessage, HttpStatusCode> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, byte[] Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request, await request.Content!.ReadAsByteArrayAsync(ct)));
            return new HttpResponseMessage(respond(request));
        }
    }

    /// <summary>Um "navegador" com as chaves de verdade, para decifrar o que o servidor manda.</summary>
    private sealed class FakeBrowser : IDisposable
    {
        public ECDiffieHellman Key { get; } = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        public byte[] AuthSecret { get; } = RandomNumberGenerator.GetBytes(16);
        public byte[] PublicKey => WebPushCrypto.UncompressedPoint(Key.ExportParameters(false).Q);
        public string P256dh => WebPushCrypto.Base64Url(PublicKey);
        public string Auth => WebPushCrypto.Base64Url(AuthSecret);

        /// <summary>Decifra como o navegador faz (RFC 8291).</summary>
        public byte[] Decrypt(byte[] body)
        {
            var salt = body[..16];
            Assert.Equal(4096u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)));
            int idLen = body[20];
            var asPublic = body[21..(21 + idLen)];
            var payload = body[(21 + idLen)..];

            using var server = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = WebPushCrypto.Point(asPublic) });
            var secret = Key.DeriveRawSecretAgreement(server.PublicKey);
            var (cek, nonce) = WebPushCrypto.DeriveKeys(secret, AuthSecret, PublicKey, asPublic, salt);

            var plain = new byte[payload.Length - 16];
            using var aes = new AesGcm(cek, 16);
            aes.Decrypt(nonce, payload[..^16], payload[^16..], plain);
            Assert.Equal(0x02, plain[^1]); // delimitador do último registro
            return plain[..^1];
        }

        public void Dispose() => Key.Dispose();
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 23, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly PooledDbContextFactory<AppDbContext> factory;
    private readonly FakeClock clock = new();
    private readonly Store store = new() { Slug = "pizza", Name = "Pizzaria", Plan = StorePlan.Completo, WhatsAppNumber = "5511999999999" };
    private readonly Product refri;

    public PushTests()
    {
        factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);
        var drinks = new Category { StoreId = store.Id, Name = "Bebidas" };
        refri = new Product { StoreId = store.Id, CategoryId = drinks.Id, Name = "Refri", Price = 8m };
        using var db = factory.CreateDbContext();
        db.Stores.Add(store);
        db.Categories.Add(drinks);
        db.Products.Add(refri);
        db.SaveChanges();
    }

    private (PushService Service, FakePushService Handler) NewService(Func<HttpRequestMessage, HttpStatusCode> respond)
    {
        var handler = new FakePushService(respond);
        return (new PushService(factory, new HttpClient(handler), clock, NullLogger<PushService>.Instance), handler);
    }

    [Fact]
    public void Encrypted_message_opens_only_with_the_browser_keys()
    {
        using var browser = new FakeBrowser();
        var text = Encoding.UTF8.GetBytes("""{"title":"Novo pedido #7"}""");

        var body = WebPushCrypto.Encrypt(text, browser.P256dh, browser.Auth);

        Assert.Equal(text, browser.Decrypt(body));
        Assert.DoesNotContain("Novo pedido", Encoding.UTF8.GetString(body));
        // Cada envio usa chaves novas: o mesmo texto nunca sai igual.
        Assert.NotEqual(body, WebPushCrypto.Encrypt(text, browser.P256dh, browser.Auth));
    }

    [Fact]
    public void Vapid_signature_is_valid_for_the_push_service()
    {
        var (publicKey, privateKey) = WebPushCrypto.NewVapidKeys();
        Assert.Equal(65, WebPushCrypto.FromBase64Url(publicKey).Length);

        var header = WebPushCrypto.VapidAuthorization("https://fcm.googleapis.com", PushService.Subject, publicKey, privateKey, clock.Now);

        Assert.StartsWith("vapid t=", header);
        Assert.EndsWith($", k={publicKey}", header);
        var jwt = header["vapid t=".Length..header.IndexOf(',')].Split('.');
        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = WebPushCrypto.Point(WebPushCrypto.FromBase64Url(publicKey)) });
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), WebPushCrypto.FromBase64Url(jwt[2]),
            HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        using var claims = JsonDocument.Parse(WebPushCrypto.FromBase64Url(jwt[1]));
        Assert.Equal("https://fcm.googleapis.com", claims.RootElement.GetProperty("aud").GetString());
        Assert.Equal(clock.Now.AddHours(12).ToUnixTimeSeconds(), claims.RootElement.GetProperty("exp").GetInt64());
        Assert.Equal(PushService.Subject, claims.RootElement.GetProperty("sub").GetString());
    }

    [Fact]
    public async Task Server_keys_are_created_once_and_kept()
    {
        var (push, _) = NewService(_ => HttpStatusCode.Created);
        var first = await push.GetPublicKeyAsync();
        Assert.Equal(first, await push.GetPublicKeyAsync());
        Assert.Equal(first, await NewService(_ => HttpStatusCode.Created).Service.GetPublicKeyAsync());
    }

    [Fact]
    public async Task Subscribing_validates_and_the_same_device_is_not_duplicated()
    {
        using var browser = new FakeBrowser();
        var (push, _) = NewService(_ => HttpStatusCode.Created);

        Assert.False((await push.SubscribeAsync(store.Id, "http://inseguro.com/x", browser.P256dh, browser.Auth, "Android")).Succeeded);
        Assert.False((await push.SubscribeAsync(store.Id, "https://fcm.googleapis.com/x", "lixo", browser.Auth, "Android")).Succeeded);

        Assert.True((await push.SubscribeAsync(store.Id, "https://fcm.googleapis.com/x", browser.P256dh, browser.Auth, "Android")).Succeeded);
        Assert.True((await push.SubscribeAsync(store.Id, "https://fcm.googleapis.com/x", browser.P256dh, browser.Auth, "Android")).Succeeded);
        Assert.Single(await push.ListAsync(store.Id));

        await push.UnsubscribeAsync(store.Id, "https://fcm.googleapis.com/x");
        Assert.Empty(await push.ListAsync(store.Id));
    }

    [Fact]
    public async Task Sending_reaches_every_device_and_forgets_the_ones_that_are_gone()
    {
        using var phone = new FakeBrowser();
        using var oldPhone = new FakeBrowser();
        var (push, handler) = NewService(r => r.RequestUri!.AbsolutePath.EndsWith("velho") ? HttpStatusCode.Gone : HttpStatusCode.Created);
        await push.SubscribeAsync(store.Id, "https://fcm.googleapis.com/fcm/send/novo", phone.P256dh, phone.Auth, "Android");
        await push.SubscribeAsync(store.Id, "https://web.push.apple.com/velho", oldPhone.P256dh, oldPhone.Auth, "iPhone");

        var sent = await push.SendToStoreAsync(store.Id, new PushMessage("Novo pedido #3 · R$ 8,00", "Ana · Retirada · 1 item", "/painel/pedidos", "order-1"));

        Assert.Equal(1, sent);
        Assert.Equal(2, handler.Calls.Count);
        var (request, body) = handler.Calls.Single(c => c.Request.RequestUri!.Host == "fcm.googleapis.com");
        Assert.Equal("aes128gcm", Assert.Single(request.Content!.Headers.ContentEncoding));
        Assert.StartsWith("vapid t=", request.Headers.GetValues("Authorization").Single());
        Assert.Equal("high", request.Headers.GetValues("Urgency").Single());

        using var json = JsonDocument.Parse(phone.Decrypt(body));
        Assert.Equal("Novo pedido #3 · R$ 8,00", json.RootElement.GetProperty("title").GetString());
        Assert.Equal("/painel/pedidos", json.RootElement.GetProperty("url").GetString());

        // O aparelho que respondeu 410 (desligou os avisos) sai da lista.
        Assert.Equal("Android", Assert.Single(await push.ListAsync(store.Id)).Device);
    }

    [Fact]
    public async Task Online_orders_go_to_the_notice_queue_but_counter_orders_do_not()
    {
        var queue = new PushQueue();
        var orders = new OrderService(factory, clock, queue);
        PlaceOrderRequest Request() => new()
        {
            CustomerName = "Ana",
            CustomerPhone = "11988887777",
            Fulfillment = FulfillmentType.Pickup,
            PaymentMethod = PaymentMethods.Pix,
            Items = [new CartLine { ProductId = refri.Id, Quantity = 2 }],
        };

        Assert.True((await orders.PlaceCounterOrderAsync(store.Id, Request())).Succeeded);
        Assert.Equal(0, queue.Count);

        var placed = await orders.PlaceOrderAsync("pizza", Request());
        Assert.True(placed.Succeeded, string.Join(" ", placed.Errors));
        Assert.True(queue.TryRead(out var notice));
        Assert.Equal(store.Id, notice.StoreId);
        Assert.Equal($"Novo pedido #{placed.Value!.Order.Number} · {Formatting.Money(16m)}", notice.Message.Title);
        Assert.Equal("Ana · Retirada · 2 itens", notice.Message.Body);
    }
}
