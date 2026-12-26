using MenuD.Domain;
using MenuD.Infrastructure.Services;

namespace MenuD.Web;

/// <summary>De tempos em tempos, confere os cartões (dia e noite) e envia os avisos de mensalidade que faltam (em horário comercial).</summary>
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
                // Primeiro o cartão: quem acabou de pagar não recebe aviso de atraso.
                await RunAsync(sp => sp.GetRequiredService<SubscriptionService>().SyncAllAsync(stoppingToken), stoppingToken);
                if (Billing.BrazilTime(clock.GetUtcNow()).Hour is >= 8 and < 20)
                    await RunAsync(async sp =>
                    {
                        var sent = await sp.GetRequiredService<BillingService>().SendDueNoticesAsync(stoppingToken);
                        if (sent > 0) logger.LogInformation("{Count} aviso(s) de mensalidade enviados.", sent);
                    }, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // site desligando
        }
    }

    private async Task RunAsync(Func<IServiceProvider, Task> action, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await action(scope.ServiceProvider);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Falha na rotina da mensalidade."); // tenta de novo na próxima volta
        }
    }
}
