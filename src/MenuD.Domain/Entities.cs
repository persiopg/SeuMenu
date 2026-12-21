namespace SeuMenu.Domain;

public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
}

/// <summary>Formas de pagamento aceitas (combináveis na loja, única no pedido).</summary>
[Flags]
public enum PaymentMethods
{
    None = 0,
    Pix = 1,
    Cash = 2,
    CreditCard = 4,
    DebitCard = 8,
    MealVoucher = 16,
}

public enum FulfillmentType
{
    Delivery = 0,
    Pickup = 1,
    /// <summary>Consumo no local (pedido feito pela mesa).</summary>
    DineIn = 2,
}

public enum OrderStatus
{
    Sent = 0,
    Confirmed = 1,
    Completed = 2,
    Canceled = 3,
}

/// <summary>A "lojinha" (tenant). Identidade visual só o super admin altera.</summary>
public class Store : Entity
{
    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    // Identidade visual — somente SuperAdmin
    public string? LogoPath { get; set; }
    public string PrimaryColor { get; set; } = "#E63946";
    public string SecondaryColor { get; set; } = "#1D3557";
    public bool IsActive { get; set; } = true;

    // Plano — somente SuperAdmin
    public StorePlan Plan { get; set; } = StorePlan.Essencial;
    public BillingCycle BillingCycle { get; set; }
    /// <summary>Próximo vencimento da mensalidade. Null = loja sem cobrança (nunca é pausada).</summary>
    public DateOnly? NextDueDate { get; set; }

    // Operação — o lojista gerencia
    /// <summary>Somente dígitos, com DDI. Ex.: 5511999999999.</summary>
    public string WhatsAppNumber { get; set; } = "";
    public string? Address { get; set; }
    public string? OpeningHours { get; set; }
    public bool IsOpen { get; set; } = true;
    public bool AcceptsDelivery { get; set; } = true;
    public bool AcceptsPickup { get; set; } = true;
    /// <summary>Aceita pedidos feitos pela mesa (QR code), em /{slug}/mesa/{n}.</summary>
    public bool AcceptsDineIn { get; set; }
    /// <summary>Pedidos pela mesa valendo de fato: ligados pelo lojista e incluídos no plano.</summary>
    public bool DineInActive => AcceptsDineIn && Plans.Get(Plan).DineIn;
    /// <summary>Quantidade de mesas, para gerar os QR codes.</summary>
    public int TableCount { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal MinimumOrder { get; set; }
    public PaymentMethods PaymentMethods { get; set; } =
        PaymentMethods.Pix | PaymentMethods.Cash | PaymentMethods.CreditCard | PaymentMethods.DebitCard;
    public string? PixKey { get; set; }

    // Carteirinha de fidelidade — o lojista define as regras
    public bool LoyaltyEnabled { get; set; }
    /// <summary>Selos para ganhar o prêmio.</summary>
    public int LoyaltyStampsRequired { get; set; } = 10;
    /// <summary>O prêmio, em texto livre (ex.: "1 X-Burger").</summary>
    public string? LoyaltyReward { get; set; }
    /// <summary>Valor mínimo do pedido (sem a taxa de entrega) para ganhar selo. 0 = qualquer valor.</summary>
    public decimal LoyaltyMinOrder { get; set; }
    /// <summary>Dias até o selo vencer. 0 = não vence.</summary>
    public int LoyaltyValidityDays { get; set; }
    /// <summary>Encerramento do programa: até este instante tudo funciona normalmente e os clientes são avisados. Null = sem data.</summary>
    public DateTimeOffset? LoyaltyEndsAt { get; set; }

    /// <summary>O programa vale neste momento? (incluído no plano, ligado e ainda dentro do prazo de encerramento)</summary>
    public bool LoyaltyActiveAt(DateTimeOffset now) => Plans.Get(Plan).Loyalty && LoyaltyEnabled && (LoyaltyEndsAt is null || now < LoyaltyEndsAt);

    public int LastOrderNumber { get; set; }
    /// <summary>Token de concorrência (numeração de pedidos).</summary>
    public Guid Version { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<Category> Categories { get; set; } = [];
}

public class Category : Entity
{
    public Guid StoreId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    public List<Product> Products { get; set; } = [];
}

public class Product : Entity
{
    public Guid StoreId { get; set; }
    public Guid CategoryId { get; set; }
    public Category? Category { get; set; }

    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public string? ImagePath { get; set; }
    /// <summary>Null = sem controle de estoque.</summary>
    public int? StockQuantity { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }

    /// <summary>Adicionais pagos (ex.: bacon +R$ 4).</summary>
    public List<ProductAddon> Addons { get; set; } = [];
    /// <summary>Ingredientes que o cliente pode remover (ex.: cebola).</summary>
    public List<ProductIngredient> Ingredients { get; set; } = [];

    public bool IsAvailable => IsActive && (StockQuantity is null || StockQuantity > 0);
}

public class ProductAddon : Entity
{
    public Guid ProductId { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public int MaxQuantity { get; set; } = 1;
    public bool IsActive { get; set; } = true;
}

public class ProductIngredient : Entity
{
    public Guid ProductId { get; set; }
    public string Name { get; set; } = "";
}

public static class StoreLimits
{
    public const int MaxTables = 300;
}
