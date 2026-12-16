using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using SeuMenu.Infrastructure.Data;

namespace SeuMenu.Web.Components.Shared;

/// <summary>Base das páginas do painel do lojista: resolve a loja do usuário logado.</summary>
public abstract class StorePageBase : ComponentBase
{
    [CascadingParameter] private Task<AuthenticationState>? AuthState { get; set; }

    protected Guid StoreId { get; private set; }

    protected override async Task OnInitializedAsync()
    {
        var user = (await AuthState!).User;
        StoreId = user.GetStoreId()
            ?? throw new InvalidOperationException("Usuário sem loja vinculada.");
        await OnStoreInitializedAsync();
    }

    protected virtual Task OnStoreInitializedAsync() => Task.CompletedTask;
}
