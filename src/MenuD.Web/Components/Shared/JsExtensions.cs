using Microsoft.JSInterop;

namespace SeuMenu.Web.Components.Shared;

/// <summary>Chamadas JS tolerantes a desconexão do circuito (usuário fechou a aba etc.).</summary>
public static class JsExtensions
{
    public static async Task<T?> TryInvokeAsync<T>(this IJSRuntime js, string identifier, params object?[] args)
    {
        try { return await js.InvokeAsync<T>(identifier, args); }
        catch (JSDisconnectedException) { return default; }
        catch (JSException) { return default; }
        catch (TaskCanceledException) { return default; }
    }

    public static async Task TryInvokeVoidAsync(this IJSRuntime js, string identifier, params object?[] args)
    {
        try { await js.InvokeVoidAsync(identifier, args); }
        catch (JSDisconnectedException) { }
        catch (JSException) { }
        catch (TaskCanceledException) { }
    }

    public static async Task<bool> ConfirmAsync(this IJSRuntime js, string message) =>
        await js.TryInvokeAsync<bool>("confirm", message);
}
