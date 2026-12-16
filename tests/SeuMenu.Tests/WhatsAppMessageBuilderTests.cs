using SeuMenu.Domain;

namespace SeuMenu.Tests;

public class WhatsAppMessageBuilderTests
{
    private static (Store, Order) Sample()
    {
        var store = new Store { Name = "Zabala Burger", WhatsAppNumber = "+55 (11) 99999-9999" };
        var order = new Order
        {
            Number = 42,
            CustomerName = "Ana",
            CustomerPhone = "(11) 98888-7777",
            Fulfillment = FulfillmentType.Delivery,
            Address = new DeliveryAddress { Street = "Rua A", Number = "10", Neighborhood = "Centro", Reference = "Portão azul" },
            PaymentMethod = PaymentMethods.Cash,
            ChangeFor = 100m,
            Items =
            [
                new OrderItem
                {
                    ProductName = "X-Burger", UnitPrice = 25.90m, Quantity = 2, Notes = "bem passado",
                    RemovedIngredients = ["Cebola"],
                    Addons = [new OrderItemAddon { Name = "Bacon", UnitPrice = 4m, Quantity = 1 }],
                },
            ],
        };
        order.RecalculateTotals(7m);
        return (store, order);
    }

    [Fact]
    public void Totals_include_addons_per_unit_and_delivery_fee()
    {
        var (_, order) = Sample();
        Assert.Equal(59.80m, order.Subtotal); // (25,90 + 4,00) x 2
        Assert.Equal(7m, order.DeliveryFee);
        Assert.Equal(66.80m, order.Total);
    }

    [Fact]
    public void Pickup_has_no_delivery_fee()
    {
        var (_, order) = Sample();
        order.Fulfillment = FulfillmentType.Pickup;
        order.RecalculateTotals(7m);
        Assert.Equal(order.Subtotal, order.Total);
    }

    [Fact]
    public void Text_contains_everything_the_store_needs()
    {
        var (store, order) = Sample();
        var text = WhatsAppMessageBuilder.BuildText(store, order).Replace(' ', ' ');

        Assert.Contains("*Novo pedido #42* - Zabala Burger", text);
        Assert.Contains("*2x X-Burger* - R$ 59,80", text);
        Assert.Contains("+ 1x Bacon (R$ 4,00)", text);
        Assert.Contains("- sem Cebola", text);
        Assert.Contains("_Obs.: bem passado_", text);
        Assert.Contains("Entrega: R$ 7,00", text);
        Assert.Contains("*Total: R$ 66,80*", text);
        Assert.Contains("*Pagamento:* Dinheiro (troco para R$ 100,00)", text);
        Assert.Contains("*Entregar em:* Rua A, 10 - Centro (Ref.: Portão azul)", text);
        Assert.Contains("*Cliente:* Ana - (11) 98888-7777", text);
    }

    [Fact]
    public void Url_uses_only_digits_and_encodes_text()
    {
        var (store, order) = Sample();
        var url = WhatsAppMessageBuilder.BuildUrl(store, order);

        Assert.StartsWith("https://wa.me/5511999999999?text=", url);
        Assert.DoesNotContain(" ", url);
        Assert.Contains(Uri.EscapeDataString("*Novo pedido #42*"), url);
    }

    [Theory]
    [InlineData("zabala", true)]
    [InlineData("pizzaria-do-ze", true)]
    [InlineData("admin", false)]
    [InlineData("painel", false)]
    [InlineData("Zabala", false)]
    [InlineData("ab", false)]
    [InlineData("-zabala", false)]
    [InlineData("za bala", false)]
    public void Slug_validation(string slug, bool valid) =>
        Assert.Equal(valid, Slugs.Validate(slug) is null);
}
