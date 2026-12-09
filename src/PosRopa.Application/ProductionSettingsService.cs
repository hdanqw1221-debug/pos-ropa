using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Application;

/// <summary>Medios externos disponibles para nuevos cobros. Efectivo y saldos internos conservan su funcionamiento.</summary>
public sealed record OperatingPolicy(bool ManualCardEnabled = true, bool TransferEnabled = true, bool IntegratedCardEnabled = true);
public sealed record ProductionCheck(string Area, string Status, string Detail);
public sealed record LocalProductionReadiness(StoreProfile Profile, string DatabasePath, OperatingPolicy Payments,
    BackupPlan? Backup, IReadOnlyList<ProductionCheck> Checks);

public sealed partial class PosService
{
    private const string OperatingPolicyKey = "production.payment-methods.v1";
    private static OperatingPolicy OperatingPolicyFor(IPosData data) =>
        JsonSerializer.Deserialize<OperatingPolicy>(data.GetSetting(OperatingPolicyKey) ?? "null") ?? new();

    /// <summary>Consulta los medios habilitados; las instalaciones anteriores conservan sus medios hasta configurarlos.</summary>
    public OperatingPolicy GetOperatingPolicy()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data);
            if (!data.HasPermission(actor.Role, Permissions.Sell) && !data.HasPermission(actor.Role, Permissions.SettingsManage))
                throw new PosException("forbidden", "Necesitas permiso de venta o configuración.");
            return OperatingPolicyFor(data);
        });
    }

    /// <summary>Configura medios para cobros futuros sin alterar ventas, pagos, devoluciones ni saldos históricos.</summary>
    public OperatingPolicy SaveOperatingPolicy(Guid operationId, OperatingPolicy policy) =>
        Mutate(Permissions.SettingsManage, "produccion.medios_configurados", operationId, new { operationId, policy }, (data, actor) =>
        {
            if (policy is null) throw new PosException("validation", "Selecciona los medios de pago.");
            data.SetSetting(OperatingPolicyKey, JsonSerializer.Serialize(policy)); return policy;
        });

    /// <summary>Activa ticket comercial local sin simuladores bancarios, manteniendo todos los datos y sus identificadores.</summary>
    /// <remarks>Exige turnos cerrados y ninguna autorización externa sin conciliar. La interfaz crea antes un respaldo verificado.</remarks>
    public StoreProfile ConfigureLocalCommercialOperation(Guid operationId, OperatingPolicy policy, string? backupDirectory = null) =>
        Mutate(Permissions.SettingsManage, "produccion.caja_local", operationId, new { operationId, policy, backupDirectory }, (data, actor) =>
        {
            if (policy is null || policy.IntegratedCardEnabled)
                throw new PosException("production_provider", "Este perfil utiliza efectivo y ticket comercial; no habilita cobro bancario integrado.");
            var profile = data.GetProfile()!;
            var registers = data.ListTerminals().Where(terminal => terminal.BranchId == profile.BranchId).Select(terminal => terminal.RegisterId).ToHashSet();
            if (data.ListState<ShiftRecord>("shift").Any(shift => registers.Contains(shift.RegisterId) && shift.ClosedUtc is null))
                throw new PosException("production_shift", "Cierra los turnos antes de cambiar de demostración a operación comercial.");
            if (data.ListState<IntegratedPaymentRecord>("integrated-payment").Any(payment => payment.BranchId == profile.BranchId &&
                payment.SaleId is null && payment.State is not (ExternalState.Compensated or ExternalState.Rejected)))
                throw new PosException("production_pending", "Resuelve o compensa las autorizaciones externas pendientes antes de cambiar el modo.");
            var updated = profile with { IsDemo = false };
            data.UpdateProfile(updated);
            data.SetSetting(OperatingPolicyKey, JsonSerializer.Serialize(policy));
            // Un equipo todavía simulado no debe anunciar impresión ni apertura automática reales.
            if (PrinterFor(data).Transport == PrinterTransport.Simulated)
                data.SaveState("policy", Guid.Empty, Policy(data) with { AutoPrintTickets = false, AutoOpenDrawerOnCash = false });
            if (backupDirectory is not null)
            {
                var directory = Path.GetFullPath(Required(backupDirectory, "carpeta de respaldos", 500));
                data.SetSetting("backup.plan", JsonSerializer.Serialize(new BackupPlan(true, directory, 24, 30, actor.Id)));
                data.SetSetting("backup.next", _clock.GetUtcNow().AddHours(24).ToString("O"));
            }
            return updated;
        }, additionalPermission: Permissions.Backup);

    private static void EnsureTenderKindsEnabled(IPosData data, IEnumerable<TenderKind> kinds)
    {
        var policy = OperatingPolicyFor(data);
        foreach (var kind in kinds)
            if (kind == TenderKind.ManualCard && !policy.ManualCardEnabled || kind == TenderKind.Transfer && !policy.TransferEnabled ||
                kind == TenderKind.IntegratedCard && !policy.IntegratedCardEnabled)
                throw new PosException("tender_disabled", "Ese medio de pago está deshabilitado. Conserva el carrito y utiliza un medio autorizado en Configuración de producción.");
    }

    /// <summary>Estado verificable de la instalación local; no certifica hardware ni obligaciones fiscales.</summary>
    public LocalProductionReadiness GetLocalProductionReadiness()
    {
        lock (_gate) return store.Read<LocalProductionReadiness>(data =>
        {
            Require(data, Permissions.SettingsManage);
            var profile = data.GetProfile()!; var printer = PrinterFor(data); var diagnostics = data.GetDiagnostics();
            var backup = JsonSerializer.Deserialize<BackupPlan>(data.GetSetting("backup.plan") ?? "null");
            var payments = OperatingPolicyFor(data);
            var checks = new List<ProductionCheck>
            {
                new("Base de datos", diagnostics.Integrity == "ok" ? "Correcto" : "Revisar", $"SQLite local · esquema {diagnostics.SchemaVersion} · integridad {diagnostics.Integrity}. Los datos están fuera del programa y permanecen al actualizar."),
                new("Modo de operación", profile.IsDemo ? "Pendiente" : "Configurado", profile.IsDemo ? "La tienda sigue marcada como demostración. Verifica identidad, inventario y moneda antes de activar la caja comercial." : "Ticket comercial local. No incluye facturación electrónica ni cobro bancario integrado."),
                new("Pagos", payments.ManualCardEnabled || payments.IntegratedCardEnabled ? "Revisar" : "Configurado", $"Efectivo habilitado · tarjeta manual {(payments.ManualCardEnabled ? "habilitada" : "deshabilitada")} · transferencia {(payments.TransferEnabled ? "habilitada" : "deshabilitada")} · cobro integrado {(payments.IntegratedCardEnabled ? "habilitado" : "deshabilitado")}."),
                new("Respaldos", backup?.Enabled == true ? "Configurado" : "Pendiente", backup?.Enabled == true ? $"Cada {backup.IntervalHours} horas mientras el POS esté abierto; conservar {backup.KeepCount} copias. Ensaya una restauración y conserva otra copia fuera del equipo." : "Elige una carpeta y activa los respaldos automáticos. Una actualización no exige importar la base."),
                new("Impresora", printer.Transport == PrinterTransport.Simulated ? "Sin equipo verificado" : "Requiere prueba física", $"{printer.Transport} · {printer.PaperWidthMm} mm · {printer.Name}. Un envío aceptado no certifica papel impreso."),
                new("Datos existentes", "Conservados", "Activar este perfil no borra usuarios, ventas, caja, stock, clientes ni saldos. Una tienda de pruebas debe prepararse en una carpeta independiente antes del uso real.")
            };
            return new(profile, store.DatabasePath, payments, backup, checks);
        });
    }
}
