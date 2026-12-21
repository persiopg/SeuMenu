namespace MenuD.Domain;

/// <param name="Title">Nome do modelo para o lojista.</param>
/// <param name="Text">Mensagem completa, já com o nome do cliente e da loja.</param>
public sealed record CustomerMessage(string Icon, string Title, string Text);

/// <summary>
/// Mensagens prontas para o lojista mandar no WhatsApp do cliente. Só aparece o que faz sentido para ele:
/// "sentimos sua falta" para quem sumiu, "o de sempre" para quem tem um. O envio é sempre manual.
/// </summary>
public static class CustomerMessages
{
    /// <summary>Sem pedir há estes dias, o cliente "sumiu".</summary>
    public const int MissingAfterDays = 15;
    /// <summary>Até estes dias depois do pedido ainda faz sentido perguntar como foi.</summary>
    public const int FeedbackWithinDays = 3;

    /// <param name="coupons">Só os que este cliente ainda pode usar.</param>
    public static List<CustomerMessage> For(string? name, string storeName, string menuUrl, DateTimeOffset lastOrderAt,
        UsualOrder? usual, IEnumerable<Coupon> coupons, DateTimeOffset now)
    {
        var hello = WhatsAppMessageBuilder.Greeting(name, storeName);
        var days = Billing.Today(now).DayNumber - Billing.Today(lastOrderAt).DayNumber;
        var list = new List<CustomerMessage>
        {
            new("whatsapp", "Só começar a conversa", hello + " "),
            new("menu-book", "Mandar o cardápio", $"{hello} Este é o nosso cardápio, é só escolher e pedir por aqui: {menuUrl}"),
        };
        if (usual is not null)
            list.Add(new("refresh", "Oferecer o de sempre",
                $"{hello} Vai querer o de sempre hoje?\n\n{string.Join("\n", usual.Items.Select(Describe))}\n\nÉ só responder aqui que a gente prepara."));
        if (days >= MissingAfterDays)
            list.Add(new("clock", "Sentimos sua falta",
                $"{hello} Faz um tempinho que você não pede com a gente e sentimos sua falta! Dá uma olhada no cardápio: {menuUrl}"));
        else if (days <= FeedbackWithinDays)
            list.Add(new("check", "Agradecer e perguntar como foi",
                $"{hello} Obrigado pelo seu pedido! Deu tudo certo? Sua opinião ajuda a gente a melhorar."));
        list.AddRange(coupons.Select(c => new CustomerMessage("tag", $"Dar o cupom {c.Code}", $"{hello} {CouponText(c, menuUrl)}")));
        return list;
    }

    private static string CouponText(Coupon c, string menuUrl)
    {
        var text = $"Temos um cupom para você: *{c.Code}*, {(c.Kind == CouponKind.FreeDelivery ? "com entrega grátis" : $"com {Coupons.Describe(c)}")}";
        if (c.MinOrder > 0) text += $" em pedidos a partir de {Formatting.Money(c.MinOrder)}";
        text += ".";
        if (c.ExpiresOn is { } last) text += $" Vale até {last:dd/MM/yyyy}.";
        return $"{text} É só digitar o código ao fazer o pedido: {menuUrl}";
    }

    private static string Describe(OrderItem item)
    {
        var details = item.Addons.Select(a => a.Quantity > 1 ? $"com {a.Quantity}x {a.Name}" : $"com {a.Name}")
            .Concat(item.RemovedIngredients.Select(r => $"sem {r}")).ToList();
        return $"{item.Quantity}x {item.Title}{(details.Count > 0 ? $" ({string.Join(", ", details)})" : "")}";
    }
}
