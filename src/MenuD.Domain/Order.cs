namespace MenuD.Domain;

public class Order : Entity
{
    public Guid StoreId { get; set; }
    public int Number { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public OrderStatus Status { get; set; } = OrderStatus.Sent;
    /// <summary>Onde o pedido foi feito: cardápio online ou lançado no painel.</summary>
    public OrderOrigin Origin { get; set; }
    /// <summary>Nome de quem lançou no painel. Null no cardápio online.</summary>
    public string? CreatedBy { get; set; }

    public string CustomerName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    /// <summary>Telefone só com DDD + número, para reconhecer o cliente (ver <see cref="CustomerHabits.PhoneKey"/>). Null = sem telefone.</summary>
    public string? PhoneKey { get; set; }
    public FulfillmentType Fulfillment { get; set; }
    public DeliveryAddress? Address { get; set; }
    /// <summary>Mesa (somente consumo no local).</summary>
    public string? TableNumber { get; set; }

    public PaymentMethods PaymentMethod { get; set; }
    /// <summary>Troco para (somente dinheiro).</summary>
    public decimal? ChangeFor { get; set; }
    /// <summary>
    /// Quando a loja confirmou o pagamento (Pix recebido ou conta da mesa fechada). Null = não confirmado.
    /// Na mesa, enquanto for null o pedido faz parte da conta aberta.
    /// </summary>
    public DateTimeOffset? PaidAt { get; set; }
    /// <summary>
    /// Quando a cozinha terminou. Separado do status porque, na entrega, "Pronto" aparece para o cliente
    /// como "Saiu para entrega", e isso só quem despacha pode dizer.
    /// </summary>
    public DateTimeOffset? KitchenDoneAt { get; set; }
    public string? Notes { get; set; }

    /// <summary>Carteirinha do cliente (null se ele não usou). Some se o cliente excluir a conta.</summary>
    public Guid? CustomerId { get; set; }
    /// <summary>Prêmio da carteirinha usado neste pedido (texto da época), entregue junto.</summary>
    public string? RewardRedeemed { get; set; }

    /// <summary>Cupom usado (código da época).</summary>
    public string? CouponCode { get; set; }
    public decimal Discount { get; set; }

    public decimal Subtotal { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal Total { get; set; }

    public List<OrderItem> Items { get; set; } = [];
    /// <summary>Histórico de mudanças de status (quem, quando e, ao voltar, o motivo).</summary>
    public List<OrderStatusChange> StatusHistory { get; set; } = [];

    public void RecalculateTotals(decimal deliveryFee)
    {
        Subtotal = Items.Sum(i => i.LineTotal);
        DeliveryFee = Fulfillment == FulfillmentType.Delivery ? deliveryFee : 0m;
        Discount = Math.Clamp(Discount, 0m, Subtotal + DeliveryFee);
        Total = Subtotal + DeliveryFee - Discount;
    }
}

public class DeliveryAddress
{
    public string Street { get; set; } = "";
    public string Number { get; set; } = "";
    public string? Complement { get; set; }
    public string Neighborhood { get; set; } = "";
    public string? Reference { get; set; }
    /// <summary>CEP no formato 00000-000 (opcional).</summary>
    public string? ZipCode { get; set; }

    public override string ToString()
    {
        var s = $"{Street}, {Number}";
        if (!string.IsNullOrWhiteSpace(Complement)) s += $" - {Complement}";
        s += $" - {Neighborhood}";
        if (!string.IsNullOrWhiteSpace(ZipCode)) s += $" - CEP {ZipCode}";
        if (!string.IsNullOrWhiteSpace(Reference)) s += $" (Ref.: {Reference})";
        return s;
    }

    /// <summary>"14000000" ou "14000-000" → "14000-000". Null se vazio ou inválido.</summary>
    public static string? FormatZipCode(string? value)
    {
        var digits = Formatting.OnlyDigits(value);
        return digits.Length == 8 ? $"{digits[..5]}-{digits[5..]}" : null;
    }
}

/// <summary>Snapshot do produto no momento do pedido (nome/preço não mudam depois).</summary>
public class OrderItem : Entity
{
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = "";
    /// <summary>Tamanho escolhido (ex.: "Grande").</summary>
    public string? SizeName { get; set; }
    /// <summary>Meio a meio: o segundo sabor.</summary>
    public Guid? SecondFlavorId { get; set; }
    public string? SecondFlavorName { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public string? Notes { get; set; }
    /// <summary>O cliente adicionou pelo "Peça também" da sacola.</summary>
    public bool FromSuggestion { get; set; }
    public List<string> RemovedIngredients { get; set; } = [];
    public List<OrderItemAddon> Addons { get; set; } = [];

    /// <summary>Preço de uma unidade com adicionais.</summary>
    public decimal UnitTotal => UnitPrice + Addons.Sum(a => a.UnitPrice * a.Quantity);
    public decimal LineTotal => UnitTotal * Quantity;

    /// <summary>Nome para mostrar: "Pizza Calabresa (Grande)" ou "1/2 Calabresa + 1/2 Mussarela (Grande)".</summary>
    public string Title => Describe(ProductName, SecondFlavorName, SizeName);

    public static string Describe(string product, string? secondFlavor, string? size)
    {
        var name = string.IsNullOrEmpty(secondFlavor) ? product : $"1/2 {product} + 1/2 {secondFlavor}";
        return string.IsNullOrEmpty(size) ? name : $"{name} ({size})";
    }
}

public class OrderItemAddon : Entity
{
    public Guid OrderItemId { get; set; }
    public string Name { get; set; } = "";
    public decimal UnitPrice { get; set; }
    /// <summary>Quantidade por unidade do item.</summary>
    public int Quantity { get; set; } = 1;
}

public enum OrderOrigin
{
    /// <summary>Cliente pediu pelo cardápio (link ou QR code).</summary>
    Online = 0,
    /// <summary>Atendente lançou no painel (balcão, mesa ou telefone).</summary>
    Counter = 1,
}

/// <summary>Uma mudança de status do pedido, para a loja conferir depois.</summary>
public class OrderStatusChange : Entity
{
    public Guid OrderId { get; set; }
    public OrderStatus From { get; set; }
    public OrderStatus To { get; set; }
    /// <summary>Obrigatório ao voltar o status (ex.: "cliente desistiu da troca").</summary>
    public string? Reason { get; set; }
    /// <summary>Nome de quem mudou.</summary>
    public string? ChangedBy { get; set; }
    public DateTimeOffset ChangedAt { get; set; } = DateTimeOffset.UtcNow;
}

public static class OrderFlow
{
    public const int MaxReasonLength = 300;

    /// <summary>Status na ordem do fluxo (para listas e filtros).</summary>
    public static readonly OrderStatus[] Ordered =
        [OrderStatus.Sent, OrderStatus.Confirmed, OrderStatus.Ready, OrderStatus.Completed, OrderStatus.Canceled];

    private static int Step(OrderStatus s) => s switch
    {
        OrderStatus.Sent => 0,
        OrderStatus.Confirmed => 1,
        OrderStatus.Ready => 2,
        OrderStatus.Completed => 3,
        _ => 4, // cancelado
    };

    /// <summary>Nome do status no painel.</summary>
    public static string Label(OrderStatus s) => s switch
    {
        OrderStatus.Sent => "Recebido",
        OrderStatus.Confirmed => "Em preparo",
        OrderStatus.Ready => "Pronto",
        OrderStatus.Completed => "Concluído",
        OrderStatus.Canceled => "Cancelado",
        _ => s.ToString(),
    };

    /// <summary>Nome do status para o cliente, conforme a forma de receber.</summary>
    public static string CustomerLabel(OrderStatus s, FulfillmentType f) => s switch
    {
        OrderStatus.Sent => "Pedido enviado",
        OrderStatus.Confirmed => "Em preparo",
        OrderStatus.Ready => f switch
        {
            FulfillmentType.Delivery => "Saiu para entrega",
            FulfillmentType.Pickup => "Pronto para retirar",
            _ => "Pronto",
        },
        OrderStatus.Completed => f switch
        {
            FulfillmentType.Delivery => "Entregue",
            FulfillmentType.Pickup => "Retirado",
            _ => "Concluído",
        },
        OrderStatus.Canceled => "Cancelado",
        _ => s.ToString(),
    };

    /// <summary>Texto do botão "Pronto" no painel, conforme a forma de receber.</summary>
    public static string ReadyAction(FulfillmentType f) => f switch
    {
        FulfillmentType.Delivery => "Saiu para entrega",
        FulfillmentType.Pickup => "Pronto para retirar",
        _ => "Pronto",
    };

    /// <summary>
    /// Voltar = ir para um passo anterior (ex.: Concluído → Confirmado) ou reativar um pedido cancelado.
    /// Avançar e cancelar não são "voltar".
    /// </summary>
    public static bool IsBackward(OrderStatus from, OrderStatus to) =>
        to != OrderStatus.Canceled && Step(to) < Step(from);

    /// <summary>Voltar o status ou cancelar exige motivo; avançar não.</summary>
    public static bool NeedsReason(OrderStatus from, OrderStatus to) =>
        from != to && (to == OrderStatus.Canceled || IsBackward(from, to));
}
