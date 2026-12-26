namespace MenuD.Domain;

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
    /// <summary>Pronto: saiu para entrega, pronto para retirar ou servido. Fica entre Confirmado e Concluído.</summary>
    Ready = 4,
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
    /// <summary>Cidade da loja, para listar os bairros na taxa de entrega.</summary>
    public string? City { get; set; }
    /// <summary>UF, ex.: "SP".</summary>
    public string? State { get; set; }
    /// <summary>Horário em texto livre (usado quando o horário automático está desligado).</summary>
    public string? OpeningHours { get; set; }
    /// <summary>Chave geral "recebendo pedidos". Com o horário automático, a loja só abre dentro dos horários E com esta chave ligada.</summary>
    public bool IsOpen { get; set; } = true;
    /// <summary>Abre e fecha sozinha conforme <see cref="OpeningPeriods"/>.</summary>
    public bool UseSchedule { get; set; }
    public List<StoreOpeningPeriod> OpeningPeriods { get; set; } = [];
    /// <summary>Taxa por bairro. Vazio = taxa única (<see cref="DeliveryFee"/>) para qualquer endereço.</summary>
    public List<DeliveryZone> DeliveryZones { get; set; } = [];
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
    /// <summary>
    /// Mostra a chave Pix na finalização, para o cliente pagar antes. Desligado por padrão: quase sempre o Pix
    /// é cobrado na maquininha, e a chave na tela leva o cliente a pagar adiantado sem a loja esperar.
    /// </summary>
    public bool ShowPixKey { get; set; }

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

    /// <summary>A loja recebe pedidos online agora? (chave ligada e, com horário automático, dentro do horário)</summary>
    public bool IsOpenAt(DateTimeOffset now) => IsOpen && (!UseSchedule || StoreHours.IsWithin(OpeningPeriods, now));

    /// <summary>Taxa de entrega para o bairro. Sem bairros cadastrados, vale a taxa única. Null = não entrega neste bairro.</summary>
    public decimal? DeliveryFeeFor(string? neighborhood) =>
        DeliveryZones.Count == 0 ? DeliveryFee : FindZone(neighborhood)?.Fee;

    public DeliveryZone? FindZone(string? neighborhood)
    {
        var key = Neighborhoods.Key(neighborhood);
        return key.Length == 0 ? null : DeliveryZones.FirstOrDefault(z => Neighborhoods.Key(z.Name) == key);
    }

    /// <summary>Menor taxa (para mostrar "Entrega a partir de").</summary>
    public decimal MinDeliveryFee => DeliveryZones.Count == 0 ? DeliveryFee : DeliveryZones.Min(z => z.Fee);
}

/// <summary>Bairro atendido, com a taxa de entrega dele.</summary>
public class DeliveryZone : Entity
{
    public Guid StoreId { get; set; }
    public string Name { get; set; } = "";
    public decimal Fee { get; set; }
}

/// <summary>Como cobrar o meio a meio.</summary>
public enum HalfPricing
{
    /// <summary>Cobra o sabor mais caro (o mais comum).</summary>
    Highest = 0,
    /// <summary>Cobra a média dos dois sabores.</summary>
    Average = 1,
}

public class Category : Entity
{
    public Guid StoreId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Permite montar meio a meio (2 sabores) com produtos desta categoria.</summary>
    public bool AllowsHalf { get; set; }
    public HalfPricing HalfPricing { get; set; }

    public List<Product> Products { get; set; } = [];

    /// <summary>Preço da unidade meio a meio, a partir do preço de cada sabor.</summary>
    public static decimal HalfPrice(decimal first, decimal second, HalfPricing pricing) =>
        pricing == HalfPricing.Average
            ? Math.Round((first + second) / 2m, 2, MidpointRounding.AwayFromZero)
            : Math.Max(first, second);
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
    /// <summary>Tamanhos (ex.: P, M, G). Com tamanhos, o cliente escolhe um e vale o preço do tamanho.</summary>
    public List<ProductSize> Sizes { get; set; } = [];

    public bool IsAvailable => IsActive && (StockQuantity is null || StockQuantity > 0);
    public bool HasSizes => Sizes.Count > 0;
    /// <summary>Menor preço (para mostrar "a partir de").</summary>
    public decimal MinPrice => HasSizes ? Sizes.Min(s => s.Price) : Price;

    /// <summary>Preço no tamanho com este nome (sem tamanhos: o preço normal, se não pediram tamanho). Null = não tem.</summary>
    public decimal? PriceForSize(string? sizeName)
    {
        if (!HasSizes) return string.IsNullOrEmpty(sizeName) ? Price : null;
        return Sizes.FirstOrDefault(s => string.Equals(s.Name.Trim(), sizeName?.Trim(), StringComparison.OrdinalIgnoreCase))?.Price;
    }
}

public class ProductSize : Entity
{
    public Guid ProductId { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public int SortOrder { get; set; }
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
