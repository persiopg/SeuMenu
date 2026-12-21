using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using MenuD.Domain;

namespace MenuD.Infrastructure.Services;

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
    private const int Attempts = 2;
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(6);

    public async Task<CepResult> LookupAsync(string? cep, CancellationToken ct = default)
    {
        var digits = Formatting.OnlyDigits(cep);
        if (digits.Length != 8) return new CepResult(CepStatus.Invalid);
        if (cache.TryGetValue("cep:" + digits, out CepResult? cached) && cached is not null) return cached;

        CepResult? result = null;
        // O ViaCEP às vezes engasga por alguns segundos: tenta duas vezes antes de dizer que está fora do ar.
        for (var attempt = 1; result is null; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(AttemptTimeout);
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
                if (attempt < Attempts) continue;
                logger.LogWarning(ex, "Consulta de CEP indisponível");
                return new CepResult(CepStatus.Unavailable); // não guarda em cache: pode voltar já já
            }
        }

        // CEP quase nunca muda: guarda por um dia (e evita consultar de novo a cada letra).
        cache.Set("cep:" + digits, result, TimeSpan.FromDays(1));
        return result;
    }

    /// <summary>Palavras comuns em nomes de rua. O ViaCEP devolve até 50 ruas por busca; juntando várias, aparecem quase todos os bairros.</summary>
    private static readonly string[] StreetTerms =
    [
        "Rua", "Avenida", "Praça", "Travessa", "Alameda", "José", "João", "Maria", "Antônio", "Santo", "São", "Doutor",
        "Professor", "Francisco", "Carlos", "Pedro", "Luiz", "Paulo", "Manoel", "Santa",
    ];

    /// <summary>
    /// Bairros da cidade, em ordem alfabética, com o mesmo nome que a busca de CEP do cliente preenche.
    /// Em cidade grande a lista pode não ser completa. Null = serviço fora do ar.
    /// </summary>
    public async Task<IReadOnlyList<string>?> ListNeighborhoodsAsync(string state, string city, CancellationToken ct = default)
    {
        var cacheKey = $"bairros:{state}:{TextSearch.Normalize(city)}";
        if (cache.TryGetValue(cacheKey, out IReadOnlyList<string>? cached) && cached is not null) return cached;

        using var gate = new SemaphoreSlim(4); // sem sobrecarregar um serviço gratuito
        var answers = await Task.WhenAll(StreetTerms.Select(async term =>
        {
            await gate.WaitAsync(ct);
            try { return await SearchStreetsAsync(state, city, term, ct); }
            finally { gate.Release(); }
        }));
        if (answers.All(a => a is null)) return null;

        var names = answers.OfType<ViaCepResponse[]>().SelectMany(a => a)
            .Select(a => Clean(a.Bairro)).OfType<string>()
            .DistinctBy(TextSearch.Normalize)
            .OrderBy(TextSearch.Normalize, StringComparer.Ordinal).ToList();
        // Só guarda se todas as buscas responderam, para não fixar uma lista pela metade.
        if (names.Count > 0 && answers.All(a => a is not null)) cache.Set(cacheKey, (IReadOnlyList<string>)names, TimeSpan.FromDays(7));
        return names;
    }

    private async Task<ViaCepResponse[]?> SearchStreetsAsync(string state, string city, string term, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            return await http.GetFromJsonAsync<ViaCepResponse[]>(
                $"ws/{Uri.EscapeDataString(state)}/{Uri.EscapeDataString(city)}/{Uri.EscapeDataString(term)}/json/", timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            logger.LogWarning(ex, "Busca de bairros indisponível");
            return null;
        }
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
