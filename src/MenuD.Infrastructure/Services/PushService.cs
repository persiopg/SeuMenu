using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

/// <summary>Fila dos avisos de pedido: quem faz o pedido não espera o envio (o PushWorker manda em segundo plano).</summary>
public class PushQueue
{
    private readonly Channel<(Guid StoreId, PushMessage Message)> channel =
        Channel.CreateBounded<(Guid, PushMessage)>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    public void Enqueue(Guid storeId, PushMessage message) => channel.Writer.TryWrite((storeId, message));

    /// <summary>Avisos esperando envio.</summary>
    public int Count => channel.Reader.Count;

    public bool TryRead(out (Guid StoreId, PushMessage Message) item) => channel.Reader.TryRead(out item);

    public IAsyncEnumerable<(Guid StoreId, PushMessage Message)> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
}

/// <summary>Aviso de pedido novo no celular/computador de quem cuida da loja (Web Push).</summary>
public class PushService(IDbContextFactory<AppDbContext> dbFactory, HttpClient http, TimeProvider clock, ILogger<PushService> logger)
{
    /// <summary>Contato do servidor que vai na identificação VAPID (exigido pelos serviços de push).</summary>
    public const string Subject = "https://menu-d.com.br";
    private const int MaxDevicesPerStore = 20;

    /// <summary>Chave pública VAPID que o navegador usa para assinar o aparelho. Cria o par no primeiro uso.</summary>
    public async Task<string> GetPublicKeyAsync(CancellationToken ct = default) => (await KeysAsync(ct)).PublicKey;

    private async Task<(string PublicKey, string PrivateKey)> KeysAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var settings = await db.PlatformSettings.FirstOrDefaultAsync(s => s.Id == PlatformSettings.SingleId, ct);
        if (settings is { VapidPublicKey.Length: > 0, VapidPrivateKey.Length: > 0 })
            return (settings.VapidPublicKey, settings.VapidPrivateKey);

        if (settings is null)
        {
            settings = new PlatformSettings();
            db.PlatformSettings.Add(settings);
        }
        (settings.VapidPublicKey, settings.VapidPrivateKey) = WebPushCrypto.NewVapidKeys();
        await db.SaveChangesAsync(ct);
        return (settings.VapidPublicKey!, settings.VapidPrivateKey!);
    }

    public async Task<Result<bool>> SubscribeAsync(Guid storeId, string? endpoint, string? p256dh, string? auth, string? device, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || endpoint!.Length > 1000)
            return Result<bool>.Fail("Este navegador não informou um endereço de avisos válido.");
        try
        {
            if (WebPushCrypto.FromBase64Url(p256dh ?? "").Length != 65 || WebPushCrypto.FromBase64Url(auth ?? "").Length < 16)
                return Result<bool>.Fail("Este navegador não informou as chaves dos avisos.");
        }
        catch (FormatException)
        {
            return Result<bool>.Fail("Este navegador não informou as chaves dos avisos.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var sub = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.Endpoint == endpoint, ct);
        if (sub is null)
        {
            if (await db.PushSubscriptions.CountAsync(s => s.StoreId == storeId, ct) >= MaxDevicesPerStore)
                return Result<bool>.Fail($"Esta loja já tem {MaxDevicesPerStore} aparelhos com aviso. Desligue algum para ligar este.");
            sub = new PushSubscription { Endpoint = endpoint!, CreatedAt = clock.GetUtcNow() };
            db.PushSubscriptions.Add(sub);
        }
        // O mesmo aparelho pode passar para outra loja (outra pessoa entrou nele).
        sub.StoreId = storeId;
        sub.P256dh = p256dh!.Trim();
        sub.Auth = auth!.Trim();
        sub.Device = string.IsNullOrWhiteSpace(device) ? "Aparelho" : device.Trim()[..Math.Min(60, device.Trim().Length)];
        await db.SaveChangesAsync(ct);
        return Result<bool>.Ok(true);
    }

    public async Task UnsubscribeAsync(Guid storeId, string? endpoint, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var sub = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.Endpoint == endpoint && s.StoreId == storeId, ct);
        if (sub is null) return;
        db.PushSubscriptions.Remove(sub);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<PushSubscription>> ListAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.PushSubscriptions.AsNoTracking().Where(s => s.StoreId == storeId).OrderBy(s => s.CreatedAt).ToListAsync(ct);
    }

    public async Task RemoveAsync(Guid storeId, Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var sub = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.Id == id && s.StoreId == storeId, ct);
        if (sub is null) return;
        db.PushSubscriptions.Remove(sub);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Manda o aviso para todos os aparelhos da loja. Devolve quantos aceitaram.</summary>
    public async Task<int> SendToStoreAsync(Guid storeId, PushMessage message, CancellationToken ct = default)
    {
        var subs = await ListAsync(storeId, ct);
        if (subs.Count == 0) return 0;
        var (publicKey, privateKey) = await KeysAsync(ct);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { title = message.Title, body = message.Body, url = message.Url, tag = message.Tag });

        var sent = 0;
        var gone = new List<Guid>();
        foreach (var sub in subs)
        {
            try
            {
                var endpoint = new Uri(sub.Endpoint);
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new ByteArrayContent(WebPushCrypto.Encrypt(payload, sub.P256dh, sub.Auth)),
                };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                request.Content.Headers.ContentEncoding.Add("aes128gcm");
                request.Headers.TryAddWithoutValidation("TTL", "3600"); // pedido de mais de 1 hora não adianta avisar
                request.Headers.TryAddWithoutValidation("Urgency", "high");
                request.Headers.TryAddWithoutValidation("Authorization",
                    WebPushCrypto.VapidAuthorization(endpoint.GetLeftPart(UriPartial.Authority), Subject, publicKey, privateKey, clock.GetUtcNow()));

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var response = await http.SendAsync(request, timeout.Token);
                if (response.IsSuccessStatusCode) sent++;
                // 404/410: o aparelho desligou os avisos ou não existe mais. Não adianta tentar de novo.
                else if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) gone.Add(sub.Id);
                else logger.LogWarning("Aviso de pedido recusado ({Status}) para {Device}.", (int)response.StatusCode, sub.Device);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException or FormatException or System.Security.Cryptography.CryptographicException)
            {
                if (ct.IsCancellationRequested) throw;
                logger.LogWarning(ex, "Falha ao enviar aviso de pedido para {Device}.", sub.Device);
            }
        }

        if (gone.Count > 0)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            db.PushSubscriptions.RemoveRange(await db.PushSubscriptions.Where(s => gone.Contains(s.Id)).ToListAsync(ct));
            await db.SaveChangesAsync(ct);
        }
        return sent;
    }
}
