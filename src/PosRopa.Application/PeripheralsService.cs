using System.Globalization;
using System.Text;
using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    public PrinterProfile GetPrinterProfile()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.Sell); return PrinterFor(data); });
    }
    /// <summary>Obtiene la ubicación de despacho asignada a esta terminal y si el operador puede modificarla.</summary>
    public TerminalDispatchLocationState GetTerminalDispatchLocation()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell);
            return DispatchLocationFor(data, actor);
        });
    }
    /// <summary>Guarda la ubicación de salida predeterminada para la terminal actual (solo roles autorizados).</summary>
    /// <param name="locationId">Ubicación física perteneciente a la sucursal de esta terminal.</param>
    /// <returns>Estado actualizado de ubicación asignada.</returns>
    public TerminalDispatchLocationState SaveTerminalDispatchLocation(Guid locationId)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.Sell);
            if (!data.HasPermission(actor.Role, Permissions.SettingsManage) && !data.HasPermission(actor.Role, Permissions.InventoryAdjust))
                throw new PosException("forbidden", "No tienes permiso para cambiar la ubicación de despacho asignada a esta terminal.");
            var profile = data.GetProfile()!;
            var location = data.ListLocations().FirstOrDefault(item => item.Id == locationId && item.BranchId == profile.BranchId)
                ?? throw new PosException("location", "Selecciona una ubicación perteneciente a la sucursal de esta terminal.");
            data.SetSetting("terminal.dispatch-location." + profile.TerminalId, location.Id.ToString("D"));
            data.AddAudit(Event(actor.Id, profile, "terminal.ubicacion_despacho", $"Ubicación de salida asignada: {location.Name}", location.Id.ToString("D")));
            return new TerminalDispatchLocationState(location.Id, location.Name, true);
        });
    }
    /// <summary>Obtiene parámetros operativos vigentes para el puesto POS (política, impresora y ubicación de terminal).</summary>
    public PosRuntimeState GetPosRuntimeState()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell);
            var dispatch = DispatchLocationFor(data, actor);
            return new PosRuntimeState(Policy(data), PrinterFor(data), dispatch.LocationId, dispatch.LocationName, dispatch.CanEdit, OperatingPolicyFor(data));
        });
    }
    private static TerminalDispatchLocationState DispatchLocationFor(IPosData data, UserAccount actor)
    {
        var profile = data.GetProfile()!;
        var locations = data.ListLocations().Where(item => item.BranchId == profile.BranchId)
            .OrderByDescending(item => item.Kind == "Mostrador").ThenBy(item => item.Name).ToArray();
        var raw = data.GetSetting("terminal.dispatch-location." + profile.TerminalId);
        var selected = Guid.TryParse(raw, out var configuredId)
            ? locations.FirstOrDefault(item => item.Id == configuredId) ?? locations.First()
            : locations.First();
        var canEdit = data.HasPermission(actor.Role, Permissions.SettingsManage) || data.HasPermission(actor.Role, Permissions.InventoryAdjust);
        return new TerminalDispatchLocationState(selected.Id, selected.Name, canEdit);
    }
    private static PrinterProfile PrinterFor(IPosData data) => JsonSerializer.Deserialize<PrinterProfile>(data.GetSetting("hardware.printer." + data.GetProfile()!.TerminalId) ?? "null") ?? new();
    public void SavePrinterProfile(PrinterProfile profile)
    {
        if (!Enum.IsDefined(profile.Transport) || profile.PaperWidthMm is not (58 or 80) || profile.TimeoutMilliseconds is < 100 or > 30000 || profile.Port is < 1 or > 65535)
            throw new PosException("printer_profile", "Revisa el transporte, papel, puerto y tiempo de espera.");
        lock (_gate) store.Write(data =>
        {
            var actor = Require(data, Permissions.SettingsManage);
            data.SetSetting("hardware.printer." + data.GetProfile()!.TerminalId, JsonSerializer.Serialize(profile));
            data.AddAudit(Event(actor.Id, data.GetProfile(), "impresora.configurada", "Perfil de transporte guardado", profile.Transport.ToString())); return true;
        });
    }
    /// <summary>Persiste el intento antes de enviar; una entrega incierta exige una copia explícita con otro identificador.</summary>
    public PrintJob PrintTicket(Guid operationId, Guid saleId, bool copy, string reason)
    {
        if (receiptPrinter is null) throw new PosException("printer_missing", "No hay adaptador de impresión configurado.");
        var requestedReason = reason;
        var job = Mutate(Permissions.Sell, "ticket.impresion", operationId, new { operationId, saleId, copy, reason }, (data, actor) =>
        {
            var sale = Find<SaleRecord>(data, "sale", saleId);
            if (sale.BranchId != data.GetProfile()!.BranchId) throw new PosException("forbidden", "El ticket pertenece a otra sucursal.");
            if (copy) reason = Required(reason, "motivo de copia", 200);
            else if (data.ListState<PrintJob>("print").Any(item => item.SaleId == sale.Id && !item.Copy && item.Attempts > 0 && item.State is not "Failed"))
                throw new PosException("print_original", "Ya existe un intento original. Solicita una copia para volver a imprimir.");
            var prepared = data.GetState<PrintJob>("print", operationId);
            if (prepared is not null && (prepared.SaleId != saleId || prepared.UserId != actor.Id || prepared.Copy != copy || prepared.Attempts != 0))
                throw new PosException("print_original", "El trabajo ya fue enviado; utiliza una copia explícita.");
            var next = new PrintJob(operationId, saleId, actor.Id, _clock.GetUtcNow(), copy, reason, "Ready", 0, "", RequestReason: requestedReason);
            data.SaveState("print", next.Id, next, prepared is null); return next;
        });
        string content; PrinterProfile profile; var send = false;
        lock (_gate)
        {
            (job, content, profile) = store.Write(data =>
            {
                var actor = Require(data, Permissions.Sell); var current = Find<PrintJob>(data, "print", job.Id);
                if (current.UserId != actor.Id) throw new PosException("forbidden", "El intento pertenece a otro operador.");
                if (current.State is not ("Ready" or "Failed")) return (current, "", PrinterFor(data));
                if (!current.Copy && data.ListState<PrintJob>("print").Any(item => item.Id != current.Id && item.SaleId == saleId && !item.Copy && item.Attempts > 0 && item.State != "Failed"))
                    throw new PosException("print_original", "Otro original ya se envió. Utiliza una copia explícita.");
                var sale = Find<SaleRecord>(data, "sale", saleId); var printer = PrinterFor(data);
                var representation = data.GetState<ReceiptSnapshot>("ticket-representation", saleId);
                if (representation is null)
                {
                    representation = new(sale.Id, ReceiptBody(sale), _clock.GetUtcNow());
                    data.SaveState("ticket-representation", sale.Id, representation, true);
                }
                var sending = current with { State = "Sending", Attempts = current.Attempts + 1, LastError = "" };
                data.SaveState("print", sending.Id, sending);
                send = true;
                return (sending, ReceiptText(sending, representation.Content, actor.DisplayName), printer with { TicketCode128 = sale.Number });
            });
        }
        if (!send) return job;
        PrintJob finished;
        try
        {
            var result = receiptPrinter.Print(content, profile);
            finished = job with { State = result.State.ToString(), LastError = result.Message };
        }
        catch (Exception exception) when (exception is IOException or PosException or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception)
        {
            // El adaptador debe informar Uncertain si pudo haber enviado bytes. Una excepción previa al envío admite reintento.
            finished = job with { State = "Failed", LastError = $"No enviado: {exception.GetType().Name}. Revisa conexión, cola y papel; reintenta este trabajo." };
        }
        store.Write(data => { data.SaveState("print", finished.Id, finished); return true; });
        return finished;
    }
    private static string ReceiptBody(SaleRecord sale)
    {
        string Money(long value) => (value / CatalogRules.Factor(sale.CurrencyScale)).ToString($"F{sale.CurrencyScale}", CultureInfo.InvariantCulture);
        var legacy = string.IsNullOrEmpty(sale.StoreName) || string.IsNullOrEmpty(sale.BranchName) ||
            string.IsNullOrEmpty(sale.RegisterName) || string.IsNullOrEmpty(sale.CashierName);
        var text = new StringBuilder().AppendLine("TICKET INTERNO - NO ES FACTURA FISCAL");
        if (legacy) text.AppendLine("DOCUMENTO LEGADO: datos de identidad no registrados al vender");
        text.AppendLine(string.IsNullOrEmpty(sale.StoreName) ? "Comercio historico no registrado" : sale.StoreName)
            .AppendLine($"Sucursal {(string.IsNullOrEmpty(sale.BranchName) ? sale.BranchId.ToString() : sale.BranchName)}")
            .AppendLine($"Caja {(string.IsNullOrEmpty(sale.RegisterName) ? sale.RegisterId.ToString() : sale.RegisterName)}")
            .AppendLine($"Cajero {(string.IsNullOrEmpty(sale.CashierName) ? sale.UserId.ToString() : sale.CashierName)}")
            .AppendLine(sale.Number).AppendLine($"Venta UTC {sale.OccurredUtc:O}");
        if (!string.IsNullOrEmpty(sale.ReceiptTimeZoneId))
        {
            try
            {
                var local = TimeZoneInfo.ConvertTime(sale.OccurredUtc, TimeZoneInfo.FindSystemTimeZoneById(sale.ReceiptTimeZoneId));
                text.AppendLine($"Fecha tienda {local:yyyy-MM-dd HH:mm:ss zzz} ({sale.ReceiptTimeZoneId})");
            }
            catch (TimeZoneNotFoundException) { text.AppendLine("Zona historica no disponible; consultar fecha UTC."); }
            catch (InvalidTimeZoneException) { text.AppendLine("Zona historica no disponible; consultar fecha UTC."); }
        }
        foreach (var line in sale.Lines) text.AppendLine($"{line.Sku} {line.Description}").AppendLine($"{line.Quantity} x {Money(line.UnitPriceMinor)} = {Money(line.TotalMinor)}");
        text.AppendLine($"Descuento {Money(sale.DiscountMinor)}").AppendLine($"Impuesto {Money(sale.TaxMinor)}").AppendLine($"TOTAL {sale.Currency} {Money(sale.TotalMinor)}");
        foreach (var payment in sale.Payments) text.AppendLine($"{TenderLabel(payment.Kind)}: Aplicado {Money(payment.AppliedMinor)} Recibido {Money(payment.ReceivedMinor)} Cambio {Money(payment.ChangeMinor)}");
        text.AppendLine($"Operacion {sale.OperationId}");
        return text.ToString();
    }
    private static string ReceiptText(PrintJob job, string representation, string printingOperator)
    {
        var text = new StringBuilder();
        if (job.Copy) text.AppendLine("*** COPIA ***");
        return text.Append(representation).AppendLine($"Impresion UTC {job.CreatedUtc:O}")
            .AppendLine($"Impreso por {printingOperator}").AppendLine($"Usuario impresion {job.UserId}")
            .AppendLine($"Intento {job.Id}").AppendLine($"Motivo {job.Reason}").ToString();
    }
    private sealed record ReceiptSnapshot(Guid SaleId, string Content, DateTimeOffset CreatedUtc);

    /// <summary>Imprime un turno cerrado desde su comprobante histórico, separado de pagos, stock y apertura de cajón.</summary>
    /// <param name="operationId">Clave estable del intento. Repetirla devuelve el estado guardado sin volver a enviar un trabajo ya iniciado.</param>
    /// <param name="shiftId">Turno cerrado de la sucursal activa, propio o accesible con permiso de movimientos de caja.</param>
    /// <param name="copy">Marca una copia explícita; después de un envío original incierto se exige copia para otro intento.</param>
    /// <param name="reason">Motivo obligatorio de copia, conservado con autor y UTC.</param>
    /// <returns>Intento y resultado del transporte; no confirma impresión física.</returns>
    /// <exception cref="PosException">Falta permiso, turno abierto/ajeno, original previo o adaptador.</exception>
    /// <remarks>La primera preparación congela importes, arqueos y representación del cierre. Solo un fallo conocido anterior al envío admite reintento del mismo trabajo.</remarks>
    public ShiftPrintJob PrintShiftClosure(Guid operationId, Guid shiftId, bool copy = false, string reason = "")
    {
        if (receiptPrinter is null) throw new PosException("printer_missing", "Configura el adaptador de impresión antes de imprimir el cierre.");
        var requestedReason = reason;
        var job = Mutate(Permissions.CashClose, "cierre.impresion", operationId, new { operationId, shiftId, copy, reason }, (data, actor) =>
        {
            var shift = ClosureShift(data, actor, shiftId);
            var printReason = copy ? Required(reason, "motivo de copia", 200) : "Original del comprobante de cierre";
            if (!copy && data.ListState<ShiftPrintJob>("shift-print").Any(item => item.ShiftId == shiftId && !item.Copy && item.Attempts > 0 && item.State != "Failed"))
                throw new PosException("closure_original", "El cierre ya tiene un intento original. Revisa el equipo y solicita una copia con motivo.");
            var snapshot = data.GetState<ShiftClosureSnapshot>("shift-closure", shiftId);
            if (snapshot is null)
            {
                snapshot = new ShiftClosureSnapshot(shiftId, "CIERRE LEGADO: cabecera disponible al preparar la primera impresion" + Environment.NewLine + ClosureBody(data, shift), _clock.GetUtcNow());
                data.SaveState("shift-closure", shiftId, snapshot, true);
            }
            var prepared = new ShiftPrintJob(operationId, shiftId, actor.Id, _clock.GetUtcNow(), copy, printReason, "Ready", 0, "", "", RequestReason: requestedReason);
            var content = new StringBuilder().AppendLine(copy ? "*** COPIA DE CIERRE ***" : "COMPROBANTE ORIGINAL DE CIERRE")
                .Append(snapshot.Content).AppendLine($"Preparado {prepared.CreatedUtc:O}")
                .AppendLine($"Impreso por {actor.DisplayName}").AppendLine($"Usuario {actor.Id}")
                .AppendLine($"Motivo: {printReason}").AppendLine($"Intento {operationId}").ToString();
            prepared = prepared with { Content = content };
            data.SaveState("shift-print", prepared.Id, prepared, true);
            data.AddAudit(Event(actor.Id, data.GetProfile(), copy ? "cierre.copia.preparada" : "cierre.original.preparado", printReason, shiftId.ToString()));
            return prepared;
        });
        var send = false; PrinterProfile profile;
        lock (_gate) (job, profile) = store.Write(data =>
        {
            var actor = Require(data, Permissions.CashClose); _ = ClosureShift(data, actor, shiftId);
            var current = Find<ShiftPrintJob>(data, "shift-print", job.Id);
            if (current.UserId != actor.Id) throw new PosException("forbidden", "El intento pertenece a otro operador.");
            var printer = PrinterFor(data) with { TicketCode128 = null };
            if (current.State is not ("Ready" or "Failed")) return (current, printer);
            if (!current.Copy && data.ListState<ShiftPrintJob>("shift-print").Any(item => item.Id != current.Id && item.ShiftId == shiftId && !item.Copy && item.Attempts > 0 && item.State != "Failed"))
                throw new PosException("closure_original", "Otro original ya se envió. Utiliza una copia explícita.");
            var sending = current with { State = "Sending", Attempts = current.Attempts + 1, LastAttemptUtc = _clock.GetUtcNow(), LastError = "" };
            data.SaveState("shift-print", sending.Id, sending); send = true; return (sending, printer);
        });
        if (!send) return job;
        ShiftPrintJob finished;
        try
        {
            var result = receiptPrinter.Print(job.Content, profile);
            finished = job with { State = result.State.ToString(), LastError = result.Message };
        }
        catch (Exception exception) when (exception is IOException or PosException or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception)
        {
            finished = job with { State = "Failed", LastError = $"No enviado: {exception.GetType().Name}. Revisa el perfil y la conexión antes de repetir este intento." };
        }
        store.Write(data =>
        {
            data.SaveState("shift-print", finished.Id, finished);
            data.AddAudit(Event(finished.UserId, data.GetProfile(), "cierre.impresion.resultado", finished.State, finished.Id.ToString())); return true;
        });
        return finished;
    }

    private static ShiftRecord ClosureShift(IPosData data, UserAccount actor, Guid shiftId)
    {
        var shift = Find<ShiftRecord>(data, "shift", shiftId); var profile = data.GetProfile()!;
        if (!data.ListTerminals().Any(item => item.RegisterId == shift.RegisterId && item.BranchId == profile.BranchId) ||
            shift.UserId != actor.Id && !data.HasPermission(actor.Role, Permissions.CashMove))
            throw new PosException("forbidden", "El comprobante pertenece a otra sucursal u operador sin autorización.");
        if (shift.ClosedUtc is null || shift.ExpectedMinor is null || shift.CountedMinor is null)
            throw new PosException("closure_open", "Cierra y concilia el turno antes de imprimir su comprobante.");
        return shift;
    }

    private static string ClosureBody(IPosData data, ShiftRecord shift)
    {
        var profile = data.GetProfile()!; var sales = data.ListState<SaleRecord>("sale").Where(sale => sale.ShiftId == shift.Id).ToArray();
        var currency = sales.FirstOrDefault()?.Currency ?? profile.CurrencyCode; var scale = sales.FirstOrDefault()?.CurrencyScale ?? profile.CurrencyScale;
        string Money(long value) => (value / CatalogRules.Factor(scale)).ToString($"F{scale}", CultureInfo.InvariantCulture) + " " + currency;
        var entries = data.ListState<CashEntry>("cash").Where(entry => entry.ShiftId == shift.Id).ToArray();
        var counts = data.ListState<CashCount>("count").Where(count => count.ShiftId == shift.Id).OrderBy(count => count.Revision ?? 0).ThenBy(count => count.OccurredUtc).ThenBy(count => count.Id).ToArray();
        var register = profile.RegisterId == shift.RegisterId ? profile.RegisterName : shift.RegisterId.ToString();
        var text = new StringBuilder().AppendLine(profile.StoreName).AppendLine(profile.BranchName)
            .AppendLine("CIERRE DE CAJA").AppendLine($"Caja {register}").AppendLine($"Turno {shift.Id}")
            .AppendLine($"Fecha operativa {shift.BusinessDate:yyyy-MM-dd}").AppendLine($"Apertura UTC {shift.OpenedUtc:O}")
            .AppendLine($"Cierre UTC {shift.ClosedUtc:O}").AppendLine($"Operador {data.GetUser(shift.UserId)?.DisplayName ?? shift.UserId.ToString()}")
            .AppendLine($"Fondo inicial {Money(shift.OpeningMinor)}")
            .AppendLine($"Efectivo neto {Money(entries.Where(entry => entry.Kind == TenderKind.Cash).Sum(entry => entry.AmountMinor))}")
            .AppendLine($"Esperado {Money(shift.ExpectedMinor!.Value)}").AppendLine($"Contado {Money(shift.CountedMinor!.Value)}")
            .AppendLine($"Diferencia {Money(shift.CountedMinor.Value - shift.ExpectedMinor.Value)}")
            .AppendLine($"Motivo cierre: {shift.CloseReason}").AppendLine("OTROS MEDIOS NETOS");
        if (shift.ApprovedByUserId is Guid approver)
            text.AppendLine($"Autorizado por {data.GetUser(approver)?.DisplayName ?? approver.ToString()}")
                .AppendLine($"Usuario autorizador {approver}").AppendLine($"Conteo aprobado {shift.ApprovalCountId}")
                .AppendLine($"Motivo autorizacion: {shift.ApprovalReason}");
        foreach (var group in entries.Where(entry => entry.Kind != TenderKind.Cash).GroupBy(entry => entry.Kind).OrderBy(group => group.Key))
            text.AppendLine($"{TenderLabel(group.Key)} {Money(group.Sum(entry => entry.AmountMinor))}");
        text.AppendLine($"Arqueos registrados {counts.Length}");
        if (counts.LastOrDefault() is { } last)
        {
            text.AppendLine($"Ultimo arqueo UTC {last.OccurredUtc:O}");
            try
            {
                var denominations = JsonSerializer.Deserialize<DenominationCount[]>(last.Denominations);
                foreach (var item in denominations?.Where(item => item.Quantity > 0) ?? []) text.AppendLine($"{Money(item.ValueMinor)} x {item.Quantity}");
            }
            catch (JsonException) { text.AppendLine("Detalle de conteo: " + last.Denominations); }
        }
        return text.ToString();
    }
    private static string TenderLabel(TenderKind kind) => kind switch
    {
        TenderKind.Cash => "Efectivo",
        TenderKind.ManualCard => "Tarjeta manual", TenderKind.IntegratedCard => "Tarjeta integrada", TenderKind.Transfer => "Transferencia",
        TenderKind.GiftCard => "Tarjeta regalo", TenderKind.StoreCredit => "Credito tienda", TenderKind.Deposit => "Anticipo aplicado", _ => kind.ToString()
    };
    private sealed record ShiftClosureSnapshot(Guid ShiftId, string Content, DateTimeOffset CreatedUtc);
    private void FreezeShiftClosureSnapshot(IPosData data, ShiftRecord closed)
    {
        if (data.GetState<ShiftClosureSnapshot>("shift-closure", closed.Id) is null)
            data.SaveState("shift-closure", closed.Id, new ShiftClosureSnapshot(closed.Id, ClosureBody(data, closed), _clock.GetUtcNow()), true);
    }
    /// <summary>Autoriza y registra un único pulso. Un envío incierto nunca se repite automáticamente.</summary>
    /// <param name="operationId">Clave única del intento; repetirla no genera otro pulso.</param>
    /// <param name="reason">Motivo obligatorio que queda en auditoría.</param>
    /// <returns>Estado de envío, sin confirmar que el cajón se abrió físicamente.</returns>
    /// <exception cref="PosException">Falta cajon.abrir, adaptador o intento ya enviado.</exception>
    public ExternalOperation OpenDrawer(Guid operationId, string reason)
    {
        if (drawerController is null) throw new PosException("drawer_missing", "Configura el adaptador del cajón.");
        var operation = Mutate(Permissions.DrawerOpen, "cajon.apertura", operationId, new { operationId, reason }, (data, actor) =>
        {
            reason = Required(reason, "motivo", 200);
            var value = new ExternalOperation(operationId, operationId, "drawer", "hardware", 0, ExternalState.Initiated, "", 0, reason, _clock.GetUtcNow());
            RememberPeripheralContext(data, operationId, actor.Id);
            data.SaveState("external", value.Id, value, true); return value;
        });
        PrinterProfile profile; var send = false;
        lock (_gate) (operation, profile) = store.Write(data =>
        {
            Require(data, Permissions.DrawerOpen); var current = Find<ExternalOperation>(data, "external", operation.Id);
            if (current.Attempts > 0) return (current, PrinterFor(data));
            var next = current with { Attempts = 1, State = ExternalState.Pending }; data.SaveState("external", next.Id, next); send = true; return (next, PrinterFor(data));
        });
        if (!send) return operation;
        try
        {
            var result = drawerController.Pulse(profile, new());
            operation = operation with { State = result.State == PrinterDeliveryState.Uncertain ? ExternalState.Reconcile : ExternalState.Approved, Reference = result.Reference, LastError = result.Message, UpdatedUtc = _clock.GetUtcNow() };
        }
        catch (Exception exception) when (exception is IOException or PosException or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception)
        { operation = operation with { State = ExternalState.Reconcile, LastError = $"Revisar físicamente: {exception.GetType().Name}", UpdatedUtc = _clock.GetUtcNow() }; }
        store.Write(data => { data.SaveState("external", operation.Id, operation); return true; }); return operation;
    }
    public void AuthorizeBackup(bool restore = false)
    {
        lock (_gate) store.Write(data =>
        {
            var actor = Require(data, restore ? Permissions.Restore : Permissions.Backup);
            data.AddAudit(Event(actor.Id, data.GetProfile(), restore ? "restauracion.preparada" : "respaldo.preparado", "Operación de mantenimiento autorizada", null)); return true;
        });
    }
    private static Guid RelatedOperationId(Guid documentId, string kind) => new(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(documentId + "/" + kind)).AsSpan(0, 16));
    private void TryAutomaticSaleEffects(Guid saleId)
    {
        try { ProcessAutomaticSaleEffects(saleId); }
        catch (Exception exception) when (exception is PosException or IOException or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception)
        { /* La venta está comprometida. Los intentos durables se revisan por separado sin volver a cobrar. */ }
    }
    /// <summary>Despacha efectos preparados por la venta. Un fallo externo conserva el ticket y el intento durable.</summary>
    public void ProcessAutomaticSaleEffects(Guid saleId)
    {
        SaleRecord sale; CommercePolicy policy;
        lock (_gate) (sale, policy) = store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell); var current = Find<SaleRecord>(data, "sale", saleId);
            if (current.UserId != actor.Id || current.TerminalId != data.GetProfile()!.TerminalId) throw new PosException("forbidden", "Los efectos automáticos pertenecen al operador y terminal del cobro.");
            return (current, Policy(data));
        });
        if (policy.AutoPrintTickets && receiptPrinter is not null)
            try { PrintTicket(sale.Id, sale.Id, false, "Impresión automática de venta"); }
            catch (Exception exception) when (exception is PosException or IOException or System.ComponentModel.Win32Exception) { /* El trabajo durable conserva el resultado o queda pendiente de revisión. */ }
        if (!policy.AutoOpenDrawerOnCash || drawerController is null) return;
        var drawerId = RelatedOperationId(sale.Id, "drawer"); ExternalOperation? operation;
        lock (_gate) operation = store.Write(data =>
        {
            Require(data, Permissions.Sell); var current = data.GetState<ExternalOperation>("external", drawerId);
            if (current is null || current.Attempts != 0) return null;
            var shift = Find<ShiftRecord>(data, "shift", sale.ShiftId);
            if (shift.ClosedUtc is not null || _clock.GetUtcNow() > sale.OccurredUtc.AddMinutes(2))
            {
                data.SaveState("external", current.Id, current with { State = ExternalState.Reconcile, Attempts = 1, LastError = "Apertura automática omitida por antigüedad o cierre de turno; requiere revisión manual." }); return null;
            }
            var pending = current with { State = ExternalState.Pending, Attempts = 1, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("external", pending.Id, pending); return pending;
        });
        if (operation is null) return;
        try
        {
            var result = drawerController.Pulse(GetPrinterProfile(), new());
            operation = operation with { State = result.State == PrinterDeliveryState.Uncertain ? ExternalState.Reconcile : ExternalState.Approved, Reference = result.Reference, LastError = result.Message, UpdatedUtc = _clock.GetUtcNow() };
        }
        catch (Exception exception) when (exception is PosException or IOException or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception)
        { operation = operation with { State = ExternalState.Reconcile, LastError = "Revisar cajón físicamente antes de otro pulso: " + exception.GetType().Name, UpdatedUtc = _clock.GetUtcNow() }; }
        store.Write(data => { data.SaveState("external", operation.Id, operation); data.AddAudit(Event(sale.UserId, data.GetProfile(), "cajon.automatico", "Intento vinculado a venta en efectivo", sale.Id.ToString()) with { OperationId = drawerId }); return true; });
    }
}
