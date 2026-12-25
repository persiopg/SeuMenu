using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MenuD.Infrastructure.Data;

namespace MenuD.Web.Components.Shared;

/// <summary>Base das páginas do painel do lojista: resolve a loja do usuário logado.</summary>
public abstract class StorePageBase : ComponentBase
{
    [CascadingParameter] protected Task<AuthenticationState>? AuthState { get; set; }

    protected Guid StoreId { get; private set; }
    /// <summary>Nome de quem está logado (vai no histórico do pedido).</summary>
    protected string UserName { get; private set; } = "";
    protected bool IsOwner { get; private set; }
    protected bool IsKitchen { get; private set; }

    protected override async Task OnInitializedAsync()
    {
        var user = (await AuthState!).User;
        StoreId = user.GetStoreId()
            ?? throw new InvalidOperationException("Usuário sem loja vinculada.");
        UserName = user.GetDisplayName();
        IsOwner = user.IsInRole(Roles.StoreOwner);
        IsKitchen = user.IsInRole(Roles.Kitchen);
        await OnStoreInitializedAsync();
    }

    protected virtual Task OnStoreInitializedAsync() => Task.CompletedTask;
}
