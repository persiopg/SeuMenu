using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SeuMenu.Domain;

namespace SeuMenu.Infrastructure.Services;

public enum CepStatus { Found, NotFound, Invalid, Unavailable }

public record CepResult(CepStatus Status, string? Street = null, string? Neighborhood = null, string? City = null, string? State = null)
{
    public string? CityLabel => string.IsNullOrEmpty(City) ? null : string.IsNullOrEmpty(State) ? City : $"{City} - {State}";
}

/// <summary>
/// Consulta de CEP no ViaCEP (gratuito, sem cadastro). Se o serviço falhar, o cliente
/// simplesmente digita o endereço: a consulta só ajuda, nunca bloqueia o pedido.
/// </summary>
public class CepService(HttpClient http, IMemoryCache cache, ILogger<CepService> logger)
{
    public const string BaseUrl = "https://viacep.com.br/";

    public async Task<CepResult> LookupAsync(string? cep, CancellationToken ct = default)
    {
        var digits = Formatting.OnlyDigits(cep);
        if (digits.Length != 8) return new CepResult(CepStatus.Invalid);
        if (cache.TryGetValue("cep:" + digits, out CepResult? cached) && cached is not null) return cached;

        CepResult result;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var response = await http.GetAsync($"ws/{digits}/json/", timeout.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.BadRequest) return new CepResult(CepStatus.Invalid);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<ViaCepResponse>(timeout.Token);
            result = body is null || IsError(body.Erro)
                ? new CepResult(CepStatus.NotFound)
                : new CepResult(CepStatus.Found, Clean(body.Logradouro), Clean(body.Bairro), Clean(body.Localidade), Clean(body.Uf));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            logger.LogWarning(ex, "Consulta de CEP indisponível");
            return new CepResult(CepStatus.Unavailable); // não guarda em cache: pode voltar já já
        }

        // CEP quase nunca muda: guarda por um dia (e evita consultar de novo a cada letra).
        cache.Set("cep:" + digits, result, TimeSpan.FromDays(1));
        return result;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool IsError(System.Text.Json.JsonElement? e) =>
        e is { } v && (v.ValueKind == System.Text.Json.JsonValueKind.True
                       || (v.ValueKind == System.Text.Json.JsonValueKind.String && v.GetString() == "true"));

    private sealed class ViaCepResponse
    {
        [JsonPropertyName("logradouro")] public string? Logradouro { get; set; }
        [JsonPropertyName("bairro")] public string? Bairro { get; set; }
        [JsonPropertyName("localidade")] public string? Localidade { get; set; }
        [JsonPropertyName("uf")] public string? Uf { get; set; }
        /// <summary>ViaCEP devolve "erro": true (às vezes "true" como texto) quando o CEP não existe.</summary>
        [JsonPropertyName("erro")] public System.Text.Json.JsonElement? Erro { get; set; }
    }
}
