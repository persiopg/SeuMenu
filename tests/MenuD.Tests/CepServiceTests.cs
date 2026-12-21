using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using MenuD.Domain;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

public class CepServiceTests
{
    /// <summary>Finge ser o ViaCEP, sem ir para a internet.</summary>
    private sealed class FakeViaCep(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private static (CepService, FakeViaCep) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeViaCep(respond);
        var http = new HttpClient(handler) { BaseAddress = new Uri(CepService.BaseUrl) };
        return (new CepService(http, new MemoryCache(new MemoryCacheOptions()), NullLogger<CepService>.Instance), handler);
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Found_cep_fills_street_neighborhood_and_city_and_is_cached()
    {
        var (cep, fake) = Create(req =>
        {
            Assert.Equal("/ws/14025000/json/", req.RequestUri!.AbsolutePath);
            return Json("""{"cep":"14025-000","logradouro":"Avenida Presidente Vargas","bairro":"Jardim América","localidade":"Ribeirão Preto","uf":"SP"}""");
        });

        var r = await cep.LookupAsync("14025-000");
        Assert.Equal(CepStatus.Found, r.Status);
        Assert.Equal("Avenida Presidente Vargas", r.Street);
        Assert.Equal("Jardim América", r.Neighborhood);
        Assert.Equal("Ribeirão Preto - SP", r.CityLabel);

        await cep.LookupAsync("14025000");
        Assert.Equal(1, fake.Calls);
    }

    [Theory]
    [InlineData("""{"erro":true}""")]
    [InlineData("""{"erro":"true"}""")]
    public async Task Unknown_cep_is_not_found(string body)
    {
        var (cep, _) = Create(_ => Json(body));
        Assert.Equal(CepStatus.NotFound, (await cep.LookupAsync("99999999")).Status);
    }

    [Fact]
    public async Task Small_town_cep_without_street_still_works()
    {
        var (cep, _) = Create(_ => Json("""{"logradouro":"","bairro":"","localidade":"Nuporanga","uf":"SP"}"""));
        var r = await cep.LookupAsync("14670000");
        Assert.Equal(CepStatus.Found, r.Status);
        Assert.Null(r.Street);
        Assert.Equal("Nuporanga - SP", r.CityLabel);
    }

    [Fact]
    public async Task Service_down_is_reported_and_not_cached()
    {
        var down = true;
        var (cep, fake) = Create(_ => down
            ? throw new HttpRequestException("fora do ar")
            : Json("""{"logradouro":"Rua A","bairro":"Centro","localidade":"X","uf":"SP"}"""));

        Assert.Equal(CepStatus.Unavailable, (await cep.LookupAsync("14000000")).Status);
        down = false;
        Assert.Equal(CepStatus.Found, (await cep.LookupAsync("14000000")).Status);
        Assert.Equal(3, fake.Calls); // duas tentativas na falha + uma depois que voltou
    }

    [Fact]
    public async Task One_hiccup_is_retried_without_bothering_the_customer()
    {
        var calls = 0;
        var (cep, fake) = Create(_ => ++calls == 1
            ? throw new HttpRequestException("engasgou")
            : Json("""{"logradouro":"Rua A","bairro":"Centro","localidade":"X","uf":"SP"}"""));

        Assert.Equal(CepStatus.Found, (await cep.LookupAsync("14000000")).Status);
        Assert.Equal(2, fake.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1400")]
    [InlineData("140000000")]
    public async Task Incomplete_cep_does_not_call_the_service(string value)
    {
        var (cep, fake) = Create(_ => throw new InvalidOperationException());
        Assert.Equal(CepStatus.Invalid, (await cep.LookupAsync(value)).Status);
        Assert.Equal(0, fake.Calls);
    }

    [Theory]
    [InlineData("14025000", "14025-000")]
    [InlineData(" 14025-000 ", "14025-000")]
    [InlineData("1402500", null)]
    [InlineData(null, null)]
    public void Zip_code_is_formatted(string? input, string? expected) =>
        Assert.Equal(expected, DeliveryAddress.FormatZipCode(input));

    [Fact]
    public async Task Neighborhoods_are_merged_sorted_and_cached()
    {
        var (cep, fake) = Create(req => Json(Uri.UnescapeDataString(req.RequestUri!.AbsolutePath) == "/ws/SP/São Carlos/Rua/json/"
            ? """[{"bairro":"Vila Nery"},{"bairro":"Centro"},{"bairro":""}]"""
            : """[{"bairro":"centro"},{"bairro":"Água Vermelha"}]"""));

        Assert.Equal(["Água Vermelha", "Centro", "Vila Nery"], await cep.ListNeighborhoodsAsync("SP", "São Carlos"));
        var calls = fake.Calls;
        await cep.ListNeighborhoodsAsync("SP", "São Carlos");
        Assert.Equal(calls, fake.Calls);
    }

    [Fact]
    public async Task Neighborhoods_partial_failure_is_used_but_not_cached()
    {
        var down = true;
        var (cep, fake) = Create(req => down && !req.RequestUri!.AbsolutePath.Contains("/Rua/")
            ? throw new HttpRequestException("fora do ar") : Json("""[{"bairro":"Centro"}]"""));
        Assert.Equal(["Centro"], await cep.ListNeighborhoodsAsync("SP", "Araraquara"));
        down = false;
        var calls = fake.Calls;
        await cep.ListNeighborhoodsAsync("SP", "Araraquara");
        Assert.True(fake.Calls > calls);
    }

    [Fact]
    public async Task Neighborhoods_service_down_returns_null()
    {
        var (cep, _) = Create(_ => throw new HttpRequestException("fora do ar"));
        Assert.Null(await cep.ListNeighborhoodsAsync("SP", "Araraquara"));
    }
}
