using PosRopa.Infrastructure;

namespace PosRopa.Server;

/// <summary>Comprueba cada minuto los planes de respaldo previamente autorizados; el cierre cancela la espera.</summary>
internal sealed class CentralBackupWorker(BackupCoordinator coordinator, DiagnosticLog log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try { _ = coordinator.RunIfDue(); }
                catch (Exception exception) { _ = log.Write(exception); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
