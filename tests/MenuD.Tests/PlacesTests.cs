using MenuD.Domain;

namespace MenuD.Tests;

public class PlacesTests
{
    [Theory]
    [InlineData("jd aeroporto", "Jardim Aeroporto")]
    [InlineData("Jd. São José", "Jardim Sao Jose")]
    [InlineData("Vl. Sta. Rita", "Vila Santa Rita")]
    [InlineData("S. Bernardo", "São Bernardo")]
    public void Abbreviated_neighborhood_is_the_same(string typed, string official)
    {
        Assert.True(Neighborhoods.Same(typed, official));
        var store = new Store { DeliveryZones = [new() { Name = typed, Fee = 5m }] };
        Assert.Equal(5m, store.DeliveryFeeFor(official));
    }

    [Fact]
    public void Different_neighborhoods_stay_different()
    {
        Assert.False(Neighborhoods.Same("Vila Aeroporto", "Jardim Aeroporto"));
        Assert.False(Neighborhoods.Same("Setor S", "Setor São"));
    }

    [Theory]
    [InlineData("jd aero", true)]
    [InlineData("aeroporto", true)]
    [InlineData("jar", true)]
    [InlineData("centro", false)]
    public void Neighborhood_search(string term, bool found) => Assert.Equal(found, Neighborhoods.Matches("Jardim Aeroporto", term));

    [Theory]
    [InlineData("ribeirao p", "Ribeirão Preto - SP")]
    [InlineData("Ribeirão Preto - SP", "Ribeirão Preto - SP")]
    [InlineData("sao paulo", "São Paulo - SP")]
    [InlineData("bonito ms", "Bonito - MS")]
    public void City_is_found_while_typing(string term, string first) => Assert.Contains(first, Cities.Search(term).Select(c => c.Label).Take(3));

    [Fact]
    public void Cities_of_the_store_state_come_first()
    {
        Assert.Equal("SP", Cities.StateOfPhone("5516999990000"));
        Assert.Null(Cities.StateOfPhone("123"));
        Assert.Equal("SP", Cities.Search("ribeirao", "SP")[0].State);
        Assert.Contains(Cities.Search("ribeirao", "SP").Take(4), c => c.Name == "Ribeirão Preto");
        Assert.Equal("PE", Cities.Search("ribeirao", "PE")[0].State);
    }

    [Fact]
    public void Unknown_or_too_short_city_has_no_results()
    {
        Assert.Empty(Cities.Search("r"));
        Assert.Empty(Cities.Search("cidade que nao existe"));
    }
}
