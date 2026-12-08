using System.Globalization;
using System.Text.Json;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

/// <summary>Ejecuta únicamente planes persistidos por un administrador todavía autorizado.</summary>
public sealed class BackupCoordinator(IPosStore store, string imagesDirectory, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    /// <summary>Obtiene una concesión transaccional para evitar dos copias del mismo vencimiento.</summary>
    public BackupResult? RunIfDue()
    {
        var plan = store.Write(data =>
        {
            var value = JsonSerializer.Deserialize<BackupPlan>(data.GetSetting("backup.plan") ?? "null");
            if (value is null || !value.Enabled) return null;
            var user = data.GetUser(value.AuthorizedBy);
            if (user is not { Active: true } || !data.HasPermission(user.Role, Permissions.Backup) || !data.HasPermission(user.Role, Permissions.SettingsManage)) return null;
            if (DateTimeOffset.TryParse(data.GetSetting("backup.next"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var next) && next > _clock.GetUtcNow()) return null;
            data.SetSetting("backup.next", _clock.GetUtcNow().AddHours(value.IntervalHours).ToString("O"));
            return value;
        });
        if (plan is null) return null;
        try
        {
            var path = Path.Combine(plan.Directory, $"posropa-auto-{_clock.GetUtcNow():yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
            var result = new DatabaseBackup(_clock).Create(store.DatabasePath, imagesDirectory, path);
            _ = new DatabaseBackup(_clock).ApplyRetention(plan.Directory, plan.KeepCount);
            Audit(plan.AuthorizedBy, "respaldo.automatico", "Copia consistente creada y verificada", result.Manifest.CreatedUtc.ToString("O")); return result;
        }
        catch
        {
            store.Write(data => { data.SetSetting("backup.next", _clock.GetUtcNow().AddMinutes(15).ToString("O")); return true; });
            Audit(plan.AuthorizedBy, "respaldo.automatico_fallido", "Revisar destino, espacio y registros; próximo intento en quince minutos", null); throw;
        }
    }
    private void Audit(Guid userId, string action, string reason, string? reference) => store.Write(data =>
    {
        var profile = data.GetProfile(); data.AddAudit(new(Guid.NewGuid(), Guid.NewGuid(), _clock.GetUtcNow(), userId, profile?.BranchId, profile?.RegisterId, action, reason, reference)); return true;
    });
}
