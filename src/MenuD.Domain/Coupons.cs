namespace MenuD.Domain;

public enum CouponKind
{
    /// <summary>Porcentagem sobre os produtos (sem a entrega).</summary>
    Percent = 0,
    /// <summary>Valor fixo em reais.</summary>
    Fixed = 1,
    /// <summary>Entrega grátis.</summary>
    FreeDelivery = 2,
}

/// <summary>Cupom de desconto criado pelo lojista. O cliente digita o código no cardápio.</summary>
public class Coupon : Entity
{
    public Guid StoreId { get; set; }
    /// <summary>Sempre em maiúsculas, só letras e números (ex.: PRIMEIRACOMPRA).</summary>
    public string Code { get; set; } = "";
    public CouponKind Kind { get; set; }
    /// <summary>Porcentagem (1 a 100) ou valor em reais. Ignorado na entrega grátis.</summary>
    public decimal Value { get; set; }
    /// <summary>Valor mínimo dos produtos para valer. 0 = qualquer valor.</summary>
    public decimal MinOrder { get; set; }
    /// <summary>Último dia que vale (horário de Brasília). Null = não vence.</summary>
    public DateOnly? ExpiresOn { get; set; }
    /// <summary>Limite de usos no total. Null = sem limite.</summary>
    public int? MaxUses { get; set; }
    /// <summary>Usos em pedidos não cancelados. Token de concorrência (dois pedidos ao mesmo tempo).</summary>
    public int Uses { get; set; }
    /// <summary>Cada telefone usa só uma vez (bom para "primeira compra").</summary>
    public bool OncePerPhone { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public static class Coupons
{
    public const int MaxCodeLength = 20;

    public static string NormalizeCode(string? code)
    {
        var c = TextSearch.Normalize(code).Where(char.IsLetterOrDigit).ToArray();
        return new string(c).ToUpperInvariant() is { Length: > MaxCodeLength } s ? s[..MaxCodeLength] : new string(c).ToUpperInvariant();
    }

    /// <summary>Desconto do cupom para estes valores. Nunca passa do que está sendo pago.</summary>
    public static decimal Discount(Coupon coupon, decimal subtotal, decimal deliveryFee)
    {
        var discount = coupon.Kind switch
        {
            CouponKind.Percent => Math.Round(subtotal * coupon.Value / 100m, 2, MidpointRounding.AwayFromZero),
            CouponKind.Fixed => coupon.Value,
            CouponKind.FreeDelivery => deliveryFee,
            _ => 0m,
        };
        return Math.Clamp(discount, 0m, subtotal + deliveryFee);
    }

    /// <summary>Motivo de o cupom não valer (sem considerar o uso por telefone). Null = vale.</summary>
    public static string? Problem(Coupon coupon, decimal subtotal, FulfillmentType fulfillment, DateOnly today)
    {
        if (!coupon.IsActive) return "Este cupom não está mais ativo.";
        if (coupon.ExpiresOn is { } last && today > last) return "Este cupom venceu.";
        if (coupon.MaxUses is { } max && coupon.Uses >= max) return "Este cupom já foi usado o máximo de vezes.";
        if (subtotal < coupon.MinOrder) return $"Este cupom vale para pedidos a partir de {Formatting.Money(coupon.MinOrder)}.";
        if (coupon.Kind == CouponKind.FreeDelivery && fulfillment != FulfillmentType.Delivery) return "Este cupom é de entrega grátis: vale só para entrega.";
        return null;
    }

    public static string Describe(Coupon coupon) => coupon.Kind switch
    {
        CouponKind.Percent => $"{coupon.Value:0.##}% de desconto",
        CouponKind.Fixed => $"{Formatting.Money(coupon.Value)} de desconto",
        _ => "Entrega grátis",
    };

    public static string? Validate(Coupon coupon)
    {
        if (NormalizeCode(coupon.Code).Length < 3) return "O código precisa de pelo menos 3 letras ou números.";
        if (!Enum.IsDefined(coupon.Kind)) return "Tipo de cupom inválido.";
        if (coupon.Kind == CouponKind.Percent && coupon.Value is <= 0 or > 100) return "A porcentagem deve ser entre 1 e 100.";
        if (coupon.Kind == CouponKind.Fixed && coupon.Value <= 0) return "Informe o valor do desconto.";
        if (coupon.MinOrder < 0) return "O pedido mínimo não pode ser negativo.";
        if (coupon.MaxUses is < 1) return "O limite de usos deve ser pelo menos 1 (ou vazio para sem limite).";
        return null;
    }
}
