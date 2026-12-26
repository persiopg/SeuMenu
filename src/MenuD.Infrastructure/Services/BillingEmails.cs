using System.Net;
using MenuD.Domain;

namespace MenuD.Infrastructure.Services;

public record EmailContent(string Subject, string Text, string Html);

/// <summary>Textos dos e-mails de cobrança.</summary>
public static class BillingEmails
{
    public static EmailContent Notice(Store store, BillingStatus status, string? pix, string siteUrl, StoreSubscription? card = null)
    {
        var due = store.NextDueDate ?? throw new InvalidOperationException("Loja sem vencimento.");
        var amount = Formatting.Money(Billing.AmountDue(store));
        var dueText = Billing.DateText(due);
        var (subject, intro) = status switch
        {
            BillingStatus.Suspended => ($"{store.Name}: pedidos pausados por falta de pagamento",
                $"A mensalidade de {amount} venceu em {dueText} e a loja parou de receber pedidos. O cardápio continua visível. Assim que o pagamento for confirmado, os pedidos voltam."),
            BillingStatus.Overdue => ($"{store.Name}: mensalidade vencida em {dueText}",
                $"A mensalidade de {amount} venceu em {dueText}. Sem o pagamento, a loja para de receber pedidos em {Billing.DateText(Billing.SuspendsOn(due))}."),
            BillingStatus.DueSoon when card is { Status: SubscriptionStatus.Active } => ($"{store.Name}: cobrança no cartão em {dueText}",
                $"A mensalidade de {amount} será cobrada no seu cartão em {dueText}. Você não precisa fazer nada."),
            BillingStatus.DueSoon => ($"{store.Name}: sua mensalidade vence em {dueText}",
                $"A mensalidade de {amount} vence em {dueText}."),
            _ => ($"{store.Name}: próxima mensalidade em {dueText}",
                $"Está tudo em dia. A próxima mensalidade, de {amount}, vence em {dueText}."),
        };
        return Compose(subject, intro, $"Plano {Plans.Get(store.Plan).Name}", pix, "Ver pagamento", siteUrl + "/painel/plano",
            card is { ChargeDeclined: true } or { Status: SubscriptionStatus.Paused } ? "O seu cartão foi recusado. Em Meu plano você pode cadastrar outro."
            : pix is not null ? "Se você já pagou, desconsidere: a confirmação do Pix é feita por nós e pode levar algumas horas."
            : null);
    }

    public static EmailContent Received(Store store, StorePayment payment, string siteUrl) => Compose(
        $"{store.Name}: pagamento recebido",
        $"Recebemos {Formatting.Money(payment.Amount)}. Obrigado! O próximo vencimento é em {Billing.DateText(payment.NewDueDate)}.",
        $"Plano {Plans.Get(payment.Plan).Name}", null, "Ver meu plano", siteUrl + "/painel/plano", null);

    public static EmailContent Test(string siteUrl) => Compose("Teste de e-mail do Menu-D",
        "Se você está lendo isto, os avisos por e-mail estão funcionando.", null, null, "Abrir o Menu-D", siteUrl, null);

    private static EmailContent Compose(string subject, string intro, string? detail, string? pix, string button, string url, string? footer)
    {
        var text = string.Join("\n\n", new[]
        {
            intro, detail, pix is null ? null : $"Pix copia e cola:\n{pix}", $"{button}: {url}", footer, "Menu-D",
        }.Where(t => t is not null));

        static string E(string s) => WebUtility.HtmlEncode(s);
        const string p = "margin:0 0 16px;font-size:14px;";
        var detailHtml = detail is null ? "" : $"""<p style="{p}color:#6B7280">{E(detail)}</p>""";
        var pixHtml = pix is null ? "" : $"""
            <p style="margin:0 0 6px;font-size:14px;font-weight:700">Pix copia e cola</p>
            <p style="margin:0 0 16px;font-family:Consolas,monospace;font-size:12px;word-break:break-all;background:#F3F4F6;border-radius:10px;padding:12px">{E(pix)}</p>
            """;
        var footerHtml = footer is null ? "" : $"""<p style="margin:20px 0 0;font-size:13px;color:#6B7280;line-height:1.5">{E(footer)}</p>""";
        var html = $"""
            <!doctype html><html lang="pt-BR"><body style="margin:0;background:#F5F6F8;padding:24px 12px;font-family:Segoe UI,Arial,sans-serif;color:#111827">
            <div style="max-width:520px;margin:0 auto;background:#fff;border:1px solid #E5E7EB;border-radius:16px;padding:24px">
            <div style="font-size:18px;font-weight:800;margin-bottom:16px">Menu<span style="color:#EA580C">-D</span></div>
            <p style="font-size:16px;line-height:1.5;margin:0 0 12px">{E(intro)}</p>
            {detailHtml}
            {pixHtml}
            <a href="{E(url)}" style="display:inline-block;background:#EA580C;color:#fff;text-decoration:none;font-weight:700;padding:12px 18px;border-radius:10px">{E(button)}</a>
            {footerHtml}
            </div></body></html>
            """;
        return new EmailContent(subject, text, html);
    }
}
