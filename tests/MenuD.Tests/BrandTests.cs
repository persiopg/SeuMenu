using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MenuD.Domain;
using MenuD.Infrastructure.Data;
using MenuD.Infrastructure.Services;

namespace MenuD.Tests;

/// <summary>Nome, logo e cor alterados pelo próprio lojista.</summary>
public class BrandTests
{
    private readonly PooledDbContextFactory<AppDbContext> factory;
    private readonly StoreService stores;
    private readonly Store store = new() { Slug = "pizza", Name = "Pizzaria", Plan = StorePlan.Essencial, WhatsAppNumber = "5511999999999" };
    private readonly Store other = new() { Slug = "outra", Name = "Outra", Plan = StorePlan.Essencial, WhatsAppNumber = "5511888888888" };

    public BrandTests()
    {
        factory = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        stores = new StoreService(factory);
        using var db = factory.CreateDbContext();
        db.Stores.AddRange(store, other);
        db.SaveChanges();
    }

    [Fact]
    public async Task Owner_changes_brand_but_slug_plan_and_other_stores_stay()
    {
        var logo = $"/uploads/{store.Id:N}/novo.webp";
        Assert.True((await stores.SaveBrandAsync(store.Id, "  Pizza   do Zé ", "#FFD600", logo)).Succeeded);

        var saved = (await stores.GetAsync(store.Id))!;
        Assert.Equal(("Pizza do Zé", "#FFD600", logo), (saved.Name, saved.PrimaryColor, saved.LogoPath));
        Assert.Equal(("pizza", StorePlan.Essencial), (saved.Slug, saved.Plan));
        Assert.Equal("Outra", (await stores.GetAsync(other.Id))!.Name);

        // Remover o logo
        Assert.True((await stores.SaveBrandAsync(store.Id, "Pizza do Zé", "#FFD600", null)).Succeeded);
        Assert.Null((await stores.GetAsync(store.Id))!.LogoPath);
    }

    [Theory]
    [InlineData("", "#112233")]
    [InlineData("Pizzaria", "azul")]
    [InlineData("Pizzaria", "#12345G")]
    [InlineData("Pizzaria", "#123;}")]
    [InlineData("Pizzaria", null)]
    public async Task Invalid_brand_is_rejected(string name, string? color)
    {
        Assert.False((await stores.SaveBrandAsync(store.Id, name, color, null)).Succeeded);
        Assert.Equal("Pizzaria", (await stores.GetAsync(store.Id))!.Name);
    }

    [Fact]
    public async Task Logo_from_another_store_is_rejected() =>
        Assert.False((await stores.SaveBrandAsync(store.Id, "Pizzaria", "#112233", $"/uploads/{other.Id:N}/logo.webp")).Succeeded);

    [Fact]
    public async Task Other_settings_do_not_overwrite_the_brand()
    {
        var stale = (await stores.GetAsync(store.Id))!;
        await stores.SaveBrandAsync(store.Id, "Nome novo", "#112233", null);
        Assert.True((await stores.SaveSettingsAsync(store.Id, stale)).Succeeded);
        Assert.Equal("Nome novo", (await stores.GetAsync(store.Id))!.Name);
    }

    [Theory]
    [InlineData("#FFFFFF")]
    [InlineData("#FFFF00")]
    [InlineData("#FFD600")]
    [InlineData("#00FF00")]
    [InlineData("#EA580C")]
    [InlineData("#808080")]
    [InlineData("#000000")]
    public void Text_is_readable_with_any_color(string color)
    {
        Assert.True(BrandColors.Contrast(color, BrandColors.TextOn(color)) >= BrandColors.MinContrast);
        Assert.True(BrandColors.Contrast(BrandColors.Ink(color), "#FFFFFF") >= BrandColors.MinContrast);
    }

    [Fact]
    public void Dark_enough_colors_keep_the_current_look() =>
        Assert.Equal("--brand:#EA580C;--on-brand:#FFFFFF;--brand-ink:#EA580C", BrandColors.Css("#EA580C"));
}
