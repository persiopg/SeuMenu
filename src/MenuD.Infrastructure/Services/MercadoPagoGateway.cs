using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MenuD.Domain;

namespace MenuD.Infrastructure.Services;

/// <summary>Seção "MercadoPago" da configuração. Sem o token, a mensalidade continua só no Pix manual.</summary>
public class MercadoPagoOptions
{
    public string? AccessToken { get; set; }
    /// <summary>Só muda para testar com um servidor falso.</summary>
    public string BaseUrl { get; set; } = "https://api.mercadopago.com/";
    public bool Enabled => !string.IsNullOrWhiteSpace(AccessToken);
}

/// <param name="FirstChargeAt">Null = cobra assim que o cartão for cadastrado.</param>
public record NewCardSubscription(string Reason, string Reference, string PayerEmail, BillingCycle Cycle, decimal Amount,
    DateTimeOffset? FirstChargeAt, string BackUrl);
public record CardSubscription(string Id, SubscriptionStatus Status, decimal Amount, string? CheckoutUrl, DateTimeOffset? NextChargeAt);
/// <param name="PaymentId">Null enquanto não houve tentativa.</param>
public record CardCharge(string? PaymentId, bool Approved, bool Declined, decimal Amount, DateTimeOffset At);

/// <summary>O provedor não respondeu ou recusou o pedido. A mensagem é só para o log.</summary>
public class CardGatewayException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Assinaturas no cartão. Interface para os testes não falarem com o Mercado Pago.</summary>
public interface ICardGateway
{
    bool Enabled { get; }
    Task<CardSubscription> CreateAsync(NewCardSubscription input, CancellationToken ct = default);
    Task<CardSubscription> GetAsync(string id, CancellationToken ct = default);
    Task CancelAsync(string id, CancellationToken ct = default);
    Task ChangeAmountAsync(string id, decimal amount, CancellationToken ct = default);
    /// <summary>Cobranças da assinatura, da mais antiga à mais nova.</summary>
    Task<List<CardCharge>> ListChargesAsync(string id, CancellationToken ct = default);
}

/// <summary>API de Assinaturas do Mercado Pago (preapproval), sem plano associado.</summary>
public class MercadoPagoGateway(HttpClient http, MercadoPagoOptions options, ILogger<MercadoPagoGateway> logger) : ICardGateway
{
    private const int PageSize = 15; // máximo da busca de faturas

    public bool Enabled => options.Enabled;

    public async Task<CardSubscription> CreateAsync(NewCardSubscription input, CancellationToken ct = default)
    {
        var recurring = new Dictionary<string, object>
        {
            ["frequency"] = input.Cycle == BillingCycle.Yearly ? 12 : 1,
            ["frequency_type"] = "months",
            ["transaction_amount"] = input.Amount,
            ["currency_id"] = "BRL",
        };
        if (input.FirstChargeAt is { } start)
            recurring["start_date"] = start.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        var json = await SendAsync(HttpMethod.Post, "preapproval", new
        {
            reason = input.Reason.Length <= 60 ? input.Reason : input.Reason[..60],
            external_reference = input.Reference,
            payer_email = input.PayerEmail,
            auto_recurring = recurring,
            back_url = input.BackUrl,
            status = "pending",
        }, ct);
        return ParseSubscription(json);
    }

    public async Task<CardSubscription> GetAsync(string id, CancellationToken ct = default) =>
        ParseSubscription(await SendAsync(HttpMethod.Get, $"preapproval/{Uri.EscapeDataString(id)}", null, ct));

    public Task CancelAsync(string id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, $"preapproval/{Uri.EscapeDataString(id)}", new { status = "cancelled" }, ct);

    public Task ChangeAmountAsync(string id, decimal amount, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, $"preapproval/{Uri.EscapeDataString(id)}", new { auto_recurring = new { transaction_amount = amount } }, ct);

    public async Task<List<CardCharge>> ListChargesAsync(string id, CancellationToken ct = default)
    {
        var charges = new List<CardCharge>();
        for (var offset = 0; ; offset += PageSize)
        {
            var page = await SendAsync(HttpMethod.Get,
                $"authorized_payments/search?preapproval_id={Uri.EscapeDataString(id)}&limit={PageSize}&offset={offset}", null, ct);
            var results = Prop(page, "results") is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().ToList() : [];
            charges.AddRange(results.Select(ParseCharge));
            if (results.Count < PageSize) return charges.OrderBy(c => c.At).ToList();
        }
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogError("Mercado Pago recusou {Method} {Path}: {Status} {Body}", method, path, (int)response.StatusCode,
                    text.Length <= 500 ? text : text[..500]);
                throw new CardGatewayException($"Mercado Pago respondeu {(int)response.StatusCode}.");
            }
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new CardGatewayException("Mercado Pago não respondeu.", ex);
        }
    }

    public static CardSubscription ParseSubscription(JsonElement json) => new(
        Text(json, "id") ?? throw new CardGatewayException("Resposta sem o id da assinatura."),
        Text(json, "status") switch
        {
            "authorized" => SubscriptionStatus.Active,
            "paused" => SubscriptionStatus.Paused,
            "cancelled" => SubscriptionStatus.Canceled,
            "pending" => SubscriptionStatus.Pending,
            var other => throw new CardGatewayException($"Status de assinatura desconhecido: {other}."),
        },
        Prop(json, "auto_recurring") is { } recurring ? Number(recurring, "transaction_amount") : 0m,
        Text(json, "init_point"),
        Date(json, "next_payment_date"));

    /// <summary>Só "approved" no pagamento é dinheiro recebido: "processed" na fatura também quer dizer "desistiu de tentar".</summary>
    public static CardCharge ParseCharge(JsonElement json)
    {
        var payment = Prop(json, "payment");
        var status = payment is { } p ? Text(p, "status") : null;
        return new CardCharge(payment is { } q ? Text(q, "id") : null, status == "approved", status is "rejected" or "cancelled",
            Number(json, "transaction_amount"), Date(json, "debit_date") ?? Date(json, "date_created") ?? DateTimeOffset.MinValue);
    }

    private static JsonElement? Prop(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    // A API devolve números às vezes como texto ("50.00") e vice-versa.
    private static string? Text(JsonElement json, string name) => Prop(json, name)?.ToString() is { Length: > 0 } text ? text : null;

    private static decimal Number(JsonElement json, string name) =>
        decimal.TryParse(Text(json, name), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0m;

    private static DateTimeOffset? Date(JsonElement json, string name) =>
        DateTimeOffset.TryParse(Text(json, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value : null;
}
