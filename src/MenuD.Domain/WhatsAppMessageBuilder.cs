using System.Globalization;
using System.Text;

namespace MenuD.Domain;

public static class Formatting
{
    public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Money(decimal value) => value.ToString("C", PtBr);

    /// <summary>"11999998888" → "(11) 99999-8888". Fora do padrão brasileiro, devolve como veio.</summary>
    public static string Phone(string? digits) => digits switch
    {
        { Length: 11 } d => $"({d[..2]}) {d[2..7]}-{d[7..]}",
        { Length: 10 } d => $"({d[..2]}) {d[2..6]}-{d[6..]}",
        _ => digits ?? "",
    };

    /// <summary>
    /// Telefone como foi digitado → "(16) 99366-7884" (aceita com +55, espaços, traços). Fora do padrão
    /// brasileiro (ex.: número de outro país), devolve como veio, só sem espaços nas pontas.
    /// </summary>
    public static string PhoneDisplay(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.StartsWith('+') && !OnlyDigits(trimmed).StartsWith("55")) return trimmed; // número de outro país
        var digits = OnlyDigits(text);
        if (digits.Length is 12 or 13 && digits.StartsWith("55")) digits = digits[2..];
        return digits.Length is 10 or 11 ? Phone(digits) : (text ?? "").Trim();
    }

    /// <summary>Valor para campo de digitação, sem o "R$": 1234.5 → "1.234,50".</summary>
    public static string MoneyInput(decimal value) => value.ToString("N2", PtBr);

    /// <summary>Lê o campo de valor: os dígitos são centavos ("1.234,50" → 1234.50). Vazio = 0. Máximo 9.999.999,99.</summary>
    public static decimal ParseMoneyInput(string? text)
    {
        var digits = OnlyDigits(text).TrimStart('0');
        if (digits.Length > 9) digits = digits[..9];
        return digits.Length == 0 ? 0m : decimal.Parse(digits, CultureInfo.InvariantCulture) / 100m;
    }

    public static string PaymentLabel(PaymentMethods method) => method switch
    {
        PaymentMethods.Pix => "Pix",
        PaymentMethods.Cash => "Dinheiro",
        PaymentMethods.CreditCard => "Cartão de crédito",
        PaymentMethods.DebitCard => "Cartão de débito",
        PaymentMethods.MealVoucher => "Vale-refeição",
        PaymentMethods.None => "No final, no caixa",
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
    /// <param name="trackingUrl">Página para o cliente acompanhar o pedido (vai no fim da mensagem).</param>
    public static string BuildText(Store store, Order order, string? trackingUrl = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine(order.Fulfillment == FulfillmentType.DineIn
            ? $"*Pedido #{order.Number} - MESA {order.TableNumber}* - {store.Name}"
            : $"*Novo pedido #{order.Number}* - {store.Name}");
        sb.AppendLine("------------------------------");

        foreach (var item in order.Items)
        {
            sb.AppendLine($"*{item.Quantity}x {item.Title}* - {Formatting.Money(item.LineTotal)}");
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
        if (order.Discount > 0)
            sb.AppendLine($"Cupom {order.CouponCode}: -{Formatting.Money(order.Discount)}");
        sb.AppendLine($"*Total: {Formatting.Money(order.Total)}*");
        sb.AppendLine();

        var payment = Formatting.PaymentLabel(order.PaymentMethod);
        if (order.PaymentMethod == PaymentMethods.Cash)
            payment += order.ChangeFor is > 0
                ? $" (troco para {Formatting.Money(order.ChangeFor.Value)})"
                : " (sem troco)";
        sb.AppendLine($"*Pagamento:* {payment}");

        sb.AppendLine(order.Fulfillment switch
        {
            FulfillmentType.Delivery when order.Address is not null => $"*Entregar em:* {order.Address}",
            FulfillmentType.DineIn => $"*Consumo no local - Mesa {order.TableNumber}*",
            _ => "*Retirada no local*",
        });

        sb.AppendLine(string.IsNullOrWhiteSpace(order.CustomerPhone)
            ? $"*Cliente:* {order.CustomerName}"
            : $"*Cliente:* {order.CustomerName} - {order.CustomerPhone}");
        if (!string.IsNullOrWhiteSpace(order.Notes))
            sb.AppendLine($"*Observações:* {order.Notes.Trim()}");
        if (!string.IsNullOrWhiteSpace(order.RewardRedeemed))
            sb.AppendLine($"*Prêmio da carteirinha:* {order.RewardRedeemed} (entregar junto, sem cobrar)");
        if (!string.IsNullOrWhiteSpace(trackingUrl))
        {
            sb.AppendLine();
            sb.AppendLine($"Acompanhe o pedido: {trackingUrl}");
        }

        return sb.ToString().TrimEnd();
    }

    public static string BuildUrl(Store store, Order order, string? trackingUrl = null) =>
        $"https://wa.me/{Formatting.OnlyDigits(store.WhatsAppNumber)}?text={Uri.EscapeDataString(BuildText(store, order, trackingUrl))}";

    /// <summary>Endereço da página de acompanhamento do pedido.</summary>
    public static string TrackingPath(Store store, Order order) => $"/{store.Slug}/pedido/{order.Id:N}";

    /// <summary>Link wa.me para o lojista abrir a conversa com o cliente do pedido. Null se não houver telefone válido.</summary>
    public static string? CustomerChatUrl(Order order, string? storeName) =>
        ChatUrl(order.CustomerPhone, string.IsNullOrWhiteSpace(storeName)
            ? $"{Greeting(order.CustomerName, null)} Sobre o seu pedido #{order.Number}."
            : $"{Greeting(order.CustomerName, storeName).TrimEnd('.')}, sobre o seu pedido #{order.Number}.");

    /// <summary>"Olá, Ana! Aqui é da Zabala."</summary>
    public static string Greeting(string? customerName, string? storeName)
    {
        var first = (customerName ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var hello = string.IsNullOrEmpty(first) || first == "Balcão" ? "Olá!" : $"Olá, {char.ToUpper(first[0], Formatting.PtBr)}{first[1..]}!";
        return string.IsNullOrWhiteSpace(storeName) ? hello : $"{hello} Aqui é da {storeName.Trim().TrimEnd('.')}.";
    }

    /// <summary>
    /// Link wa.me que abre a conversa com o texto já escrito (a pessoa edita e envia).
    /// Telefones brasileiros sem DDI (10 ou 11 dígitos) ganham o 55. Retorna null se não houver telefone válido.
    /// </summary>
    public static string? ChatUrl(string? phone, string text)
    {
        var digits = Formatting.OnlyDigits(phone).TrimStart('0');
        if (digits.Length is 10 or 11) digits = "55" + digits;
        return digits.Length is < 12 or > 15 ? null : $"https://wa.me/{digits}?text={Uri.EscapeDataString(text)}";
    }
}
