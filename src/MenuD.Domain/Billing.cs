using System.Globalization;

namespace MenuD.Domain;

/// <summary>Mensalidade recebida: confirmada pelo SuperAdmin ("Recebi") ou cobrada no cartão.</summary>
public class StorePayment : Entity
{
    public Guid StoreId { get; set; }
    public DateTimeOffset PaidAt { get; set; } = DateTimeOffset.UtcNow;
    public decimal Amount { get; set; }
    public StorePlan Plan { get; set; }
    public BillingCycle BillingCycle { get; set; }
    /// <summary>Vencimento antes deste pagamento, para poder desfazer.</summary>
    public DateOnly? PreviousDueDate { get; set; }
    public DateOnly NewDueDate { get; set; }
    public string RecordedBy { get; set; } = "";
    /// <summary>Id do pagamento no Mercado Pago (só cartão). Único: a mesma cobrança nunca entra duas vezes.</summary>
    public string? ExternalId { get; set; }
}

/// <summary>Aviso de cobrança enviado por e-mail. O automático sai uma vez por tipo em cada vencimento.</summary>
public class BillingNotice : Entity
{
    public Guid StoreId { get; set; }
    public DateOnly DueDate { get; set; }
    public BillingStatus Kind { get; set; }
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
    public string SentTo { get; set; } = "";
}

/// <summary>Dados do Menu-D usados na cobrança (uma linha só, editada pelo SuperAdmin).</summary>
public class PlatformSettings
{
    public const int SingleId = 1;
    public int Id { get; set; } = SingleId;
    public string? PixKey { get; set; }
    /// <summary>Nome de quem recebe, como aparece no Pix.</summary>
    public string? PixName { get; set; }
    public string? PixCity { get; set; }
    /// <summary>Somente dígitos, com DDI.</summary>
    public string? SupportWhatsApp { get; set; }

    /// <summary>Chaves VAPID do aviso de pedido no celular (base64url). Geradas sozinhas no primeiro uso.</summary>
    public string? VapidPublicKey { get; set; }
    public string? VapidPrivateKey { get; set; }

    public bool HasPix => !string.IsNullOrWhiteSpace(PixKey) && !string.IsNullOrWhiteSpace(PixName) && !string.IsNullOrWhiteSpace(PixCity);
}

public enum BillingStatus
{
    /// <summary>Sem vencimento definido: não cobra nem pausa.</summary>
    NotBilled = 0,
    UpToDate = 1,
    /// <summary>Vence nos próximos dias (ou hoje).</summary>
    DueSoon = 2,
    /// <summary>Venceu, mas ainda está na tolerância: tudo funciona.</summary>
    Overdue = 3,
    /// <summary>Passou da tolerância: não recebe pedidos.</summary>
    Suspended = 4,
}

/// <summary>Regras da mensalidade. Datas no horário de Brasília.</summary>
public static class Billing
{
    /// <summary>Dias antes do vencimento em que o aviso começa.</summary>
    public const int ReminderDays = 5;
    /// <summary>Dias de tolerância depois do vencimento.</summary>
    public const int GraceDays = 7;
    /// <summary>Dias grátis da loja criada pelo próprio lojista no site (o primeiro vencimento cai depois disso).</summary>
    public const int TrialDays = 14;

    private static readonly TimeSpan BrazilOffset = TimeSpan.FromHours(-3);

    public static DateTimeOffset BrazilTime(DateTimeOffset now) => now.ToOffset(BrazilOffset);
    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(BrazilTime(now).DateTime);

    public static BillingStatus StatusOf(Store store, DateOnly today)
    {
        if (store.NextDueDate is not { } due) return BillingStatus.NotBilled;
        if (today > due.AddDays(GraceDays)) return BillingStatus.Suspended;
        if (today > due) return BillingStatus.Overdue;
        return today >= due.AddDays(-ReminderDays) ? BillingStatus.DueSoon : BillingStatus.UpToDate;
    }

    public static bool IsSuspended(Store store, DateTimeOffset now) => StatusOf(store, Today(now)) == BillingStatus.Suspended;

    /// <summary>Primeiro dia sem receber pedidos, se não pagar.</summary>
    public static DateOnly SuspendsOn(DateOnly due) => due.AddDays(GraceDays + 1);

    /// <summary>Valor de uma cobrança: o mês, ou o ano inteiro no anual.</summary>
    public static decimal AmountDue(Store store) => AmountFor(store.Plan, store.BillingCycle);

    public static decimal AmountFor(StorePlan plan, BillingCycle cycle) =>
        cycle == BillingCycle.Yearly ? Plans.Get(plan).YearlyTotal : Plans.Get(plan).MonthlyPrice;

    /// <summary>
    /// Vencimento depois de uma cobrança no cartão. Segue a próxima cobrança do Mercado Pago, para a loja não aparecer
    /// atrasada todo mês só porque o cartão foi cadastrado depois do vencimento. Nunca encurta o que já estava pago.
    /// </summary>
    public static DateOnly DueAfterCharge(DateOnly? due, BillingCycle cycle, DateOnly chargedOn, DateOnly? nextCharge)
    {
        var from = due > chargedOn ? due.Value : chargedOn;
        if (nextCharge > from.AddDays(7)) return nextCharge.Value;
        return cycle == BillingCycle.Yearly ? from.AddYears(1) : from.AddMonths(1);
    }

    /// <summary>
    /// Próximo vencimento depois de pagar. Conta do vencimento atual (pagar antes não perde dias);
    /// na primeira vez, ou se a loja já estava pausada, conta de hoje.
    /// </summary>
    public static DateOnly DueAfterPayment(Store store, DateOnly today)
    {
        var from = StatusOf(store, today) is BillingStatus.NotBilled or BillingStatus.Suspended ? today : store.NextDueDate!.Value;
        return store.BillingCycle == BillingCycle.Yearly ? from.AddYears(1) : from.AddMonths(1);
    }

    public static string DateText(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string StatusLabel(BillingStatus status) => status switch
    {
        BillingStatus.UpToDate => "Em dia",
        BillingStatus.DueSoon => "Vence logo",
        BillingStatus.Overdue => "Atrasada",
        BillingStatus.Suspended => "Pausada",
        _ => "Sem vencimento",
    };
}
