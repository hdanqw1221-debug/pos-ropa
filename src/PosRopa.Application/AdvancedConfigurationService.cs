using PosRopa.Domain;

namespace PosRopa.Application;

public sealed record ExchangeEstimate(long ReturnMinor, long ReplacementMinor, long DueMinor, long RemainingCreditMinor);

public sealed partial class PosService
{
    /// <summary>Cotiza devolución histórica y reemplazo actual sin producir movimientos ni reservar existencias.</summary>
    /// <remarks>El cambio definitivo vuelve a comprobar cantidades, importes y stock en su transacción.</remarks>
    public ExchangeEstimate QuoteExchangeWithCredit(Guid saleId, IReadOnlyList<ReturnInput> returned,
        Guid locationId, IReadOnlyList<CartLine> replacement)
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.Returns);
            if (!data.HasPermission(actor.Role, Permissions.Sell)) throw new PosException("forbidden", "Necesitas permiso de cobro para cotizar el cambio.");
            var sale = Find<SaleRecord>(data, "sale", saleId);
            if (sale.BranchId != data.GetProfile()!.BranchId) throw new PosException("forbidden", "El ticket pertenece a otra sucursal.");
            if (_clock.GetUtcNow() > sale.OccurredUtc.AddDays(Policy(data).ReturnDays)) throw new PosException("return_window", "La venta está fuera del plazo de devolución.");
            if (returned.Count == 0 || returned.Select(item => item.SaleLineId).Distinct().Count() != returned.Count) throw new PosException("return_lines", "Selecciona líneas distintas para devolver.");
            var history = data.ListState<ReturnRecord>("return").Where(item => item.SaleId == saleId).SelectMany(item => item.Lines).ToArray();
            long total = 0;
            foreach (var input in returned)
            {
                Quantity(input.Quantity);
                if (!Enum.IsDefined(input.Condition)) throw new PosException("condition", "Condición de devolución inválida.");
                var line = sale.Lines.SingleOrDefault(item => item.Id == input.SaleLineId) ?? throw new PosException("return_line", "La línea no pertenece al ticket.");
                var previous = history.Where(item => item.SaleLineId == line.Id).Sum(item => item.Quantity);
                var cumulative = checked(previous + input.Quantity);
                if (cumulative > line.Quantity) throw new PosException("return_quantity", "La cantidad supera las unidades pendientes de devolución.");
                total = checked(total + MoneyMath.Cumulative(line.NetMinor, cumulative, line.Quantity) - MoneyMath.Cumulative(line.NetMinor, previous, line.Quantity) +
                    MoneyMath.Cumulative(line.TaxMinor, cumulative, line.Quantity) - MoneyMath.Cumulative(line.TaxMinor, previous, line.Quantity));
            }
            var quote = Quote(data, actor, new(Guid.NewGuid(), locationId, replacement, [], CustomerId: sale.CustomerId));
            return new ExchangeEstimate(total, quote.TotalMinor, Math.Max(0, quote.TotalMinor - total), Math.Max(0, total - quote.TotalMinor));
        });
    }
    public IReadOnlyList<PricePeriod> GetPricePeriods()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.CatalogManage); return data.ListState<PricePeriod>("price").OrderByDescending(item => item.FromUtc).ToArray(); });
    }
    public IReadOnlyList<PromotionRule> GetPromotions()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.Discount); return data.ListState<PromotionRule>("promotion").OrderByDescending(item => item.Priority).ThenBy(item => item.Name).ToArray(); });
    }

    /// <summary>Intenta un ticket de prueba auditado y separado de venta, inventario y cajón.</summary>
    public ExternalOperation PrintPrinterTest(Guid operationId)
    {
        if (receiptPrinter is null) throw new PosException("printer_missing", "No hay adaptador de impresión configurado.");
        _ = Mutate(Permissions.SettingsManage, "impresora.prueba", operationId, new { operationId }, (data, actor) =>
        {
            var operation = new ExternalOperation(operationId, operationId, "printer-test", "hardware", 0,
                ExternalState.Initiated, "", 0, "Prueba de configuración", _clock.GetUtcNow());
            data.SaveState("external", operation.Id, operation, true); return operation;
        });
        var send = false; PrinterProfile profile;
        ExternalOperation pending;
        lock (_gate) (pending, profile) = store.Write(data =>
        {
            Require(data, Permissions.SettingsManage); var operation = Find<ExternalOperation>(data, "external", operationId);
            var printer = PrinterFor(data);
            if (operation.Attempts > 0) return (operation, printer);
            operation = operation with { Attempts = 1, State = ExternalState.Pending, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("external", operation.Id, operation); send = true; return (operation, printer);
        });
        if (!send) return pending;
        ExternalOperation result;
        try
        {
            var output = receiptPrinter.Print("PRUEBA POS ROPA\nÁÉÍÓÚ áéíóú Ññ\n1234567890\nTOTAL DEMO 100,00\nSIN VALIDEZ FISCAL", profile with { TicketCode128 = "TEST-0001" });
            result = pending with { State = output.State == PrinterDeliveryState.Uncertain ? ExternalState.Reconcile : ExternalState.Approved,
                Reference = output.Reference, LastError = output.Message, UpdatedUtc = _clock.GetUtcNow() };
        }
        catch (Exception exception) when (exception is IOException or PosException or System.Net.Sockets.SocketException)
        {
            result = pending with { State = ExternalState.Rejected, LastError = $"No enviado: {exception.GetType().Name}. Revisa el perfil y la conexión.", UpdatedUtc = _clock.GetUtcNow() };
        }
        store.Write(data => { data.SaveState("external", operationId, result); return true; }); return result;
    }
}
