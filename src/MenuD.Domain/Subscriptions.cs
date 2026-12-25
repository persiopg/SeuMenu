namespace MenuD.Domain;

public enum SubscriptionStatus
{
    /// <summary>Link criado, mas o lojista ainda não cadastrou o cartão.</summary>
    Pending = 0,
    /// <summary>Cartão cadastrado: o Mercado Pago cobra sozinho.</summary>
    Active = 1,
    /// <summary>O Mercado Pago parou de cobrar (ex.: cartão recusado várias vezes).</summary>
    Paused = 2,
    Canceled = 3,
}

/// <summary>Assinatura da loja no cartão, feita no Mercado Pago. O número do cartão nunca passa pelo Menu-D.</summary>
public class StoreSubscription : Entity
{
    public Guid StoreId { get; set; }
    /// <summary>Id da assinatura no Mercado Pago.</summary>
    public string ExternalId { get; set; } = "";
    public SubscriptionStatus Status { get; set; }
    public BillingCycle Cycle { get; set; }
    /// <summary>Valor de cada cobrança.</summary>
    public decimal Amount { get; set; }
    public string PayerEmail { get; set; } = "";
    /// <summary>Página do Mercado Pago para cadastrar ou trocar o cartão.</summary>
    public string CheckoutUrl { get; set; } = "";
    /// <summary>Dia combinado da primeira cobrança. Null = cobra ao cadastrar o cartão.</summary>
    public DateOnly? FirstChargeOn { get; set; }
    /// <summary>A última tentativa de cobrança foi recusada.</summary>
    public bool ChargeDeclined { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
