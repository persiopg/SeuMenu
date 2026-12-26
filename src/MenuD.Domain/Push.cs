namespace MenuD.Domain;

/// <summary>
/// Aparelho de quem cuida da loja que recebe aviso de pedido novo (notificação do navegador/celular),
/// mesmo com o painel fechado. Os dados vêm do navegador (padrão Web Push).
/// </summary>
public class PushSubscription : Entity
{
    public Guid StoreId { get; set; }
    /// <summary>Endereço do serviço de notificações do navegador para este aparelho (único).</summary>
    public string Endpoint { get; set; } = "";
    /// <summary>Chave pública do aparelho (base64url), usada para criptografar o aviso.</summary>
    public string P256dh { get; set; } = "";
    /// <summary>Segredo do aparelho (base64url).</summary>
    public string Auth { get; set; } = "";
    /// <summary>Para o lojista reconhecer: "Android", "iPhone", "Windows"...</summary>
    public string Device { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>O que aparece na notificação.</summary>
/// <param name="Url">Página aberta ao tocar.</param>
/// <param name="Tag">Avisos com a mesma tag se substituem (um por pedido).</param>
public record PushMessage(string Title, string Body, string Url, string Tag);

public static class PushTexts
{
    /// <summary>"Novo pedido #12 · R$ 48,40" / "Ana Souza · Entrega · 2 itens".</summary>
    public static PushMessage NewOrder(Order o)
    {
        var where = o.Fulfillment switch
        {
            FulfillmentType.DineIn => $"Mesa {o.TableNumber}",
            FulfillmentType.Delivery => "Entrega",
            _ => "Retirada",
        };
        var items = o.Items.Sum(i => i.Quantity);
        return new PushMessage(
            $"Novo pedido #{o.Number} · {Formatting.Money(o.Total)}",
            $"{o.CustomerName} · {where} · {items} {(items == 1 ? "item" : "itens")}",
            "/painel/pedidos",
            $"order-{o.Id:N}");
    }
}
