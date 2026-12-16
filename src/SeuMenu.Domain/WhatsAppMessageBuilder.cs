using System.Globalization;
using System.Text;

namespace SeuMenu.Domain;

public static class Formatting
{
    public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Money(decimal value) => value.ToString("C", PtBr);

    public static string PaymentLabel(PaymentMethods method) => method switch
    {
        PaymentMethods.Pix => "Pix",
        PaymentMethods.Cash => "Dinheiro",
        PaymentMethods.CreditCard => "Cartão de crédito",
        PaymentMethods.DebitCard => "Cartão de débito",
        PaymentMethods.MealVoucher => "Vale-refeição",
        _ => method.ToString(),
    };

    public static IEnumerable<PaymentMethods> Split(PaymentMethods flags) =>
        Enum.GetValues<PaymentMethods>().Where(m => m != PaymentMethods.None && flags.HasFlag(m));

    public static string OnlyDigits(string? value) =>
        new((value ?? "").Where(char.IsDigit).ToArray());
}

/// <summary>Monta o texto do pedido e o link wa.me para o WhatsApp da loja.</summary>
public static class WhatsAppMessageBuilder
{
    public static string BuildText(Store store, Order order)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"*Novo pedido #{order.Number}* - {store.Name}");
        sb.AppendLine("------------------------------");

        foreach (var item in order.Items)
        {
            sb.AppendLine($"*{item.Quantity}x {item.ProductName}* - {Formatting.Money(item.LineTotal)}");
            foreach (var addon in item.Addons)
                sb.AppendLine($"   + {addon.Quantity}x {addon.Name} ({Formatting.Money(addon.UnitPrice * addon.Quantity)})");
            foreach (var removed in item.RemovedIngredients)
                sb.AppendLine($"   - sem {removed}");
            if (!string.IsNullOrWhiteSpace(item.Notes))
                sb.AppendLine($"   _Obs.: {item.Notes.Trim()}_");
        }

        sb.AppendLine("------------------------------");
        sb.AppendLine($"Subtotal: {Formatting.Money(order.Subtotal)}");
        if (order.Fulfillment == FulfillmentType.Delivery)
            sb.AppendLine($"Entrega: {Formatting.Money(order.DeliveryFee)}");
        sb.AppendLine($"*Total: {Formatting.Money(order.Total)}*");
        sb.AppendLine();

        var payment = Formatting.PaymentLabel(order.PaymentMethod);
        if (order.PaymentMethod == PaymentMethods.Cash)
            payment += order.ChangeFor is > 0
                ? $" (troco para {Formatting.Money(order.ChangeFor.Value)})"
                : " (sem troco)";
        sb.AppendLine($"*Pagamento:* {payment}");

        sb.AppendLine(order.Fulfillment == FulfillmentType.Delivery && order.Address is not null
            ? $"*Entregar em:* {order.Address}"
            : "*Retirada no local*");

        sb.AppendLine($"*Cliente:* {order.CustomerName} - {order.CustomerPhone}");
        if (!string.IsNullOrWhiteSpace(order.Notes))
            sb.AppendLine($"*Observações:* {order.Notes.Trim()}");

        return sb.ToString().TrimEnd();
    }

    public static string BuildUrl(Store store, Order order) =>
        $"https://wa.me/{Formatting.OnlyDigits(store.WhatsAppNumber)}?text={Uri.EscapeDataString(BuildText(store, order))}";
}
