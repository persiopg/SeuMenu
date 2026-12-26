namespace MenuD.Domain;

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
/// <param name="MaxStaff">Acessos de garçom e cozinha. 0 = não tem, null = sem limite.</param>
/// <param name="Growth">Trazer clientes de volta, sugestões na sacola e análise de vendas.</param>
/// <param name="Highlights">O que aparece no cartão do plano: só o que ele tem a mais que o anterior.</param>
/// <param name="MaxProducts">Produtos visíveis no cardápio. Null = sem limite.</param>
public sealed record PlanInfo(StorePlan Plan, string Name, string Summary, decimal MonthlyPrice, decimal YearlyMonthlyPrice,
    int? MaxProducts, bool DineIn, bool Loyalty, int? MaxStaff, bool Growth, IReadOnlyList<string> Highlights)
{
    public decimal YearlyTotal => YearlyMonthlyPrice * 12;
    public decimal PricePerMonth(BillingCycle cycle) => cycle == BillingCycle.Yearly ? YearlyMonthlyPrice : MonthlyPrice;
    public string StaffText => MaxStaff switch
    {
        0 => "Sem acessos para a equipe",
        { } max => $"Até {max} acessos para garçom e cozinha",
        null => "Acessos ilimitados para garçom e cozinha",
    };
    public string ProductsText => MaxProducts is { } max ? $"Até {max} produtos no cardápio" : "Produtos ilimitados no cardápio";
}

/// <summary>Preços e limites dos planos: mude aqui e vale para o site, o painel e as travas.</summary>
public static class Plans
{
    public static readonly IReadOnlyList<PlanInfo> All =
    [
        new(StorePlan.Essencial, "Essencial", "Para começar a vender na entrega, na retirada e nas mesas.", 120m, 90m, 30, DineIn: true, Loyalty: true, MaxStaff: 0, Growth: false,
            ["Até 30 produtos no cardápio", "Pedidos de entrega e retirada direto no painel", "Pedidos na mesa com QR code", "Conta da mesa: junta, divide e imprime", "Carteirinha de fidelidade e cupons", "\"O de sempre\" e mensagens prontas", "Relatório de vendas"]),
        new(StorePlan.Salao, "Salão", "Para quem tem garçom e cozinha.", 200m, 170m, 100, DineIn: true, Loyalty: true, MaxStaff: 3, Growth: false,
            ["Até 100 produtos no cardápio", "Até 3 acessos para garçom e cozinha, cada um com o seu login"]),
        new(StorePlan.Completo, "Completo", "Para quem quer vender mais para os clientes que já tem.", 300m, 250m, null, DineIn: true, Loyalty: true, MaxStaff: null, Growth: true,
            ["Trazer de volta: mostra quem parou de pedir e quanto você vendeu depois de chamar", "Peça também: a sacola sugere o que combina com o pedido", "Análise de vendas: compara períodos, equipe e pagamentos, com planilha", "Produtos e acessos da equipe sem limite"]),
    ];

    public static PlanInfo Get(StorePlan plan) => All.First(p => p.Plan == plan);

    public static PlanInfo CheapestWith(Func<PlanInfo, bool> feature) => All.First(feature);
}
