namespace SeuMenu.Domain;

public class Order : Entity
{
    public Guid StoreId { get; set; }
    public int Number { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public OrderStatus Status { get; set; } = OrderStatus.Sent;
    /// <summary>Onde o pedido foi feito: cardápio online ou lançado no painel.</summary>
    public OrderOrigin Origin { get; set; }

    public string CustomerName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    public FulfillmentType Fulfillment { get; set; }
    public DeliveryAddress? Address { get; set; }
    /// <summary>Mesa (somente consumo no local).</summary>
    public string? TableNumber { get; set; }

    public PaymentMethods PaymentMethod { get; set; }
    /// <summary>Troco para (somente dinheiro).</summary>
    public decimal? ChangeFor { get; set; }
    public string? Notes { get; set; }

    public decimal Subtotal { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal Total { get; set; }

    public List<OrderItem> Items { get; set; } = [];

    public void RecalculateTotals(decimal deliveryFee)
    {
        Subtotal = Items.Sum(i => i.LineTotal);
        DeliveryFee = Fulfillment == FulfillmentType.Delivery ? deliveryFee : 0m;
        Total = Subtotal + DeliveryFee;
    }
}

public class DeliveryAddress
{
    public string Street { get; set; } = "";
    public string Number { get; set; } = "";
    public string? Complement { get; set; }
    public string Neighborhood { get; set; } = "";
    public string? Reference { get; set; }

    public override string ToString()
    {
        var s = $"{Street}, {Number}";
        if (!string.IsNullOrWhiteSpace(Complement)) s += $" - {Complement}";
        s += $" - {Neighborhood}";
        if (!string.IsNullOrWhiteSpace(Reference)) s += $" (Ref.: {Reference})";
        return s;
    }
}

/// <summary>Snapshot do produto no momento do pedido (nome/preço não mudam depois).</summary>
public class OrderItem : Entity
{
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public string? Notes { get; set; }
    public List<string> RemovedIngredients { get; set; } = [];
    public List<OrderItemAddon> Addons { get; set; } = [];

    /// <summary>Preço de uma unidade com adicionais.</summary>
    public decimal UnitTotal => UnitPrice + Addons.Sum(a => a.UnitPrice * a.Quantity);
    public decimal LineTotal => UnitTotal * Quantity;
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
