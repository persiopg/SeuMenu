namespace SeuMenu.Domain;

/// <summary>Plano contratado pela loja. Só o SuperAdmin altera.</summary>
public enum StorePlan
{
    Essencial = 1,
    Salao = 2,
    Completo = 3,
}

public enum BillingCycle
{
    Monthly = 0,
    Yearly = 1,
}

/// <param name="MonthlyPrice">Preço por mês no pagamento mensal.</param>
/// <param name="YearlyMonthlyPrice">Preço por mês no plano anual.</param>
/// <param name="MaxProducts">Produtos visíveis no cardápio. Null = sem limite.</param>
public sealed record PlanInfo(StorePlan Plan, string Name, string Summary, decimal MonthlyPrice, decimal YearlyMonthlyPrice,
    int? MaxProducts, bool DineIn, bool Loyalty)
{
    public decimal YearlyTotal => YearlyMonthlyPrice * 12;
    public decimal PricePerMonth(BillingCycle cycle) => cycle == BillingCycle.Yearly ? YearlyMonthlyPrice : MonthlyPrice;
    public string ProductsText => MaxProducts is { } max ? $"Até {max} produtos no cardápio" : "Produtos ilimitados no cardápio";
}

/// <summary>Preços e limites dos planos: mude aqui e vale para o site, o painel e as travas.</summary>
public static class Plans
{
    public static readonly IReadOnlyList<PlanInfo> All =
    [
        new(StorePlan.Essencial, "Essencial", "Para quem vende por entrega e retirada.", 120m, 90m, 30, DineIn: false, Loyalty: false),
        new(StorePlan.Salao, "Salão", "Para quem também atende nas mesas.", 200m, 170m, 100, DineIn: true, Loyalty: false),
        new(StorePlan.Completo, "Completo", "Para quem quer fazer o cliente voltar.", 300m, 250m, null, DineIn: true, Loyalty: true),
    ];

    public static PlanInfo Get(StorePlan plan) => All.First(p => p.Plan == plan);

    public static PlanInfo CheapestWith(Func<PlanInfo, bool> feature) => All.First(feature);
}
