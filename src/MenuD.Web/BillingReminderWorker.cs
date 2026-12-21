using SeuMenu.Domain;
using SeuMenu.Infrastructure.Services;

namespace SeuMenu.Web;

/// <summary>De tempos em tempos, em horário comercial, envia os avisos de mensalidade que faltam.</summary>
public class BillingReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BillingReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30), clock);
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken); // deixa o site terminar de subir
            do
            {
                if (Billing.BrazilTime(clock.GetUtcNow()).Hour is >= 8 and < 20) await RunAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // site desligando
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var sent = await scope.ServiceProvider.GetRequiredService<BillingService>().SendDueNoticesAsync(ct);
            if (sent > 0) logger.LogInformation("{Count} aviso(s) de mensalidade enviados.", sent);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Falha ao processar os avisos de mensalidade."); // tenta de novo na próxima volta
        }
    }
}
