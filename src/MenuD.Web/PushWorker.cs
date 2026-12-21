using MenuD.Infrastructure.Services;

namespace MenuD.Web;

/// <summary>Envia, em segundo plano, os avisos de pedido novo que entram na fila (quem faz o pedido não espera).</summary>
public class PushWorker(PushQueue queue, IServiceScopeFactory scopes, ILogger<PushWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var (storeId, message) in queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<PushService>().SendToStoreAsync(storeId, message, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Falha ao enviar o aviso de pedido da loja {StoreId}.", storeId); // segue para o próximo
                }
            }
        }
        catch (OperationCanceledException)
        {
            // site desligando
        }
    }
}
