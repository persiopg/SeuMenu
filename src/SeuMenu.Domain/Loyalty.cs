namespace SeuMenu.Domain;

/// <summary>
/// Cliente da carteirinha de fidelidade. A conta é do SeuMenu (vale em todas as lojas) e as lojas
/// não veem estes dados: no resgate só aparece o primeiro nome.
/// </summary>
public class Customer : Entity
{
    /// <summary>Identificador do Google ("sub"). Não muda mesmo se o e-mail mudar.</summary>
    public string GoogleSubject { get; set; } = "";
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Código de 6 dígitos que o cliente fala no balcão.</summary>
    public string Code { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string FirstName => Loyalty.FirstName(Name);
}

/// <summary>Um selo ganho num pedido concluído. Resgatar o prêmio consome os selos mais antigos.</summary>
public class LoyaltyStamp : Entity
{
    public Guid StoreId { get; set; }
    public Guid CustomerId { get; set; }
    /// <summary>Pedido que gerou o selo (um selo por pedido).</summary>
    public Guid OrderId { get; set; }
    public DateTimeOffset EarnedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Null = não vence.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RedeemedAt { get; set; }
    /// <summary>Pedido em que o prêmio foi usado.</summary>
    public Guid? RedeemedByOrderId { get; set; }
}

public static class Loyalty
{
    public const int MinStamps = 2;
    public const int MaxStamps = 50;
    public const int MaxValidityDays = 730;
    public const int CodeLength = 6;

    /// <summary>"482917" → "482-917".</summary>
    public static string FormatCode(string code) =>
        code.Length == CodeLength ? $"{code[..3]}-{code[3..]}" : code;

    /// <summary>Aceita "482-917", "482 917" etc.</summary>
    public static string NormalizeCode(string? code) => Formatting.OnlyDigits(code);

    public static string FirstName(string? name) =>
        (name ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    /// <summary>Texto curto da regra: "A cada 10 pedidos, ganhe 1 X-Burger".</summary>
    public static string RuleText(Store store) =>
        $"A cada {store.LoyaltyStampsRequired} pedidos, ganhe {store.LoyaltyReward}";
}
