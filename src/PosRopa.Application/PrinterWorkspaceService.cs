using PosRopa.Domain;

namespace PosRopa.Application;

public sealed record PrintableSale(Guid Id, string Number, DateOnly BusinessDate);
public sealed record PrintableShift(Guid Id, DateOnly BusinessDate);
public sealed record PrinterWorkspaceSnapshot(PrinterProfile Profile, IReadOnlyList<PrintableSale> Sales, IReadOnlyList<PrintableShift> Shifts,
    IReadOnlyList<PrintJob> Tickets, IReadOnlyList<ShiftPrintJob> Closures, bool CanConfigure, bool CanPrint, bool CanClose, bool CanOpenDrawer,
    IReadOnlyList<ExternalOperation>? PeripheralOperations = null);
public sealed record TicketPrintCommand(Guid OperationId, Guid SaleId, bool Copy, string Reason);
public sealed record ShiftClosurePrintCommand(Guid OperationId, Guid ShiftId, bool Copy, string Reason);
public sealed record DrawerOpenCommand(Guid OperationId, string Reason);
public sealed record PrinterTestCommand(Guid OperationId);

public sealed partial class PosService
{
    /// <summary>Consulta perfiles e intentos de la terminal/sucursal sin costos; revalida permisos por acción.</summary>
    public PrinterWorkspaceSnapshot GetPrinterWorkspace()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data); bool Has(string permission) => data.HasPermission(actor.Role, permission);
            var configure = Has(Permissions.SettingsManage); var print = Has(Permissions.Sell); var close = Has(Permissions.CashClose); var drawer = Has(Permissions.DrawerOpen);
            if (!configure && !print && !close && !drawer) throw new PosException("forbidden", "Necesitas acceso a impresión, cierre o cajón.");
            var profile = data.GetProfile()!;
            var sales = print ? data.ListState<SaleRecord>("sale").Where(sale => sale.BranchId == profile.BranchId).ToArray() : [];
            var ids = sales.Select(sale => sale.Id).ToHashSet();
            var registers = data.ListTerminals().Where(terminal => terminal.BranchId == profile.BranchId).Select(terminal => terminal.RegisterId).ToHashSet();
            var shifts = close ? data.ListState<ShiftRecord>("shift").Where(shift => shift.ClosedUtc is not null && registers.Contains(shift.RegisterId) &&
                (shift.UserId == actor.Id || Has(Permissions.CashMove))).ToArray() : [];
            var shiftIds = shifts.Select(shift => shift.Id).ToHashSet();
            var peripheral = data.ListState<ExternalOperation>("external").Where(job =>
            {
                if (job.Kind is not ("printer-test" or "drawer" or "drawer-auto")) return false;
                var context = data.GetState<PeripheralOperationContext>("peripheral-context", job.Id);
                if (context is not null) return context.TerminalId == profile.TerminalId && context.BranchId == profile.BranchId &&
                    (context.UserId == actor.Id || Has(Permissions.CashMove));
                // Los efectos automáticos conservan su terminal y actor en el documento original.
                var sale = data.GetState<SaleRecord>("sale", job.DocumentId);
                return job.Kind == "drawer-auto" && sale is not null && sale.TerminalId == profile.TerminalId && sale.BranchId == profile.BranchId &&
                    (sale.UserId == actor.Id || Has(Permissions.CashMove));
            }).OrderByDescending(job => job.UpdatedUtc).Take(200).ToArray();
            return new PrinterWorkspaceSnapshot(PrinterFor(data), sales.Select(sale => new PrintableSale(sale.Id, sale.Number, sale.BusinessDate)).ToArray(),
                shifts.Select(shift => new PrintableShift(shift.Id, shift.BusinessDate)).ToArray(),
                data.ListState<PrintJob>("print").Where(job => ids.Contains(job.SaleId) && (job.UserId == actor.Id || Has(Permissions.CashMove))).OrderByDescending(job => job.CreatedUtc).Take(200).ToArray(),
                data.ListState<ShiftPrintJob>("shift-print").Where(job => shiftIds.Contains(job.ShiftId) && (job.UserId == actor.Id || Has(Permissions.CashMove))).OrderByDescending(job => job.CreatedUtc).Take(200).ToArray(),
                configure, print, close, drawer, peripheral);
        });
    }

    /// <summary>Prueba de salida durable y sin cajón. Un envío iniciado no se repite con el mismo ID.</summary>
    public ExternalOperation PrintPrinterDiagnostic(Guid operationId)
    {
        if (receiptPrinter is null) throw new PosException("printer_missing", "Configura el adaptador de impresión.");
        var job = Mutate(Permissions.SettingsManage, "impresora.prueba", operationId, new { operationId }, (data, actor) =>
        {
            var prepared = new ExternalOperation(operationId, data.GetProfile()!.TerminalId, "printer-test", "hardware", 0,
                ExternalState.Initiated, "", 0, "Prueba de transporte sin cajón", _clock.GetUtcNow());
            RememberPeripheralContext(data, operationId, actor.Id);
            data.SaveState("external", prepared.Id, prepared, true); return prepared;
        });
        var send = false; PrinterProfile profile;
        lock (_gate) (job, profile) = store.Write(data =>
        {
            Require(data, Permissions.SettingsManage); var current = Find<ExternalOperation>(data, "external", operationId);
            if (current.Attempts != 0) return (current, PrinterFor(data));
            var next = current with { Attempts = 1, State = ExternalState.Pending, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("external", next.Id, next); send = true; return (next, PrinterFor(data) with { TicketCode128 = "PRUEBA-1234" });
        });
        if (!send) return job;
        try
        {
            var sent = receiptPrinter.Print("POS Ropa - PRUEBA DE IMPRESORA\nÁÉÍÓÚ áéíóú ñ Ñ\n1234567890\nSalida de diagnóstico; no es un cobro.\n", profile);
            job = job with { State = sent.State == PrinterDeliveryState.Uncertain ? ExternalState.Reconcile : ExternalState.Approved, Reference = sent.Reference, LastError = sent.Message, UpdatedUtc = _clock.GetUtcNow() };
        }
        catch (Exception error) when (error is IOException or PosException or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception)
        { job = job with { State = ExternalState.Reconcile, LastError = "Revisa conexión, cola y papel: " + error.GetType().Name, UpdatedUtc = _clock.GetUtcNow() }; }
        store.Write(data => { data.SaveState("external", job.Id, job); data.AddAudit(Event(data.GetOperation(operationId)?.UserId, data.GetProfile(), "impresora.prueba.resultado", job.State.ToString(), operationId.ToString())); return true; });
        return job;
    }

    private sealed record PeripheralOperationContext(Guid BranchId, Guid TerminalId, Guid UserId);
    private static void RememberPeripheralContext(IPosData data, Guid operationId, Guid userId)
    {
        var profile = data.GetProfile()!;
        data.SaveState("peripheral-context", operationId, new PeripheralOperationContext(profile.BranchId, profile.TerminalId, userId), true);
    }
}
