using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Traduce unidades monetarias de pantalla y llama exclusivamente a casos de uso autorizados.</summary>
public sealed partial class PosOperationsUiAdapter(PosService service, ICatalogImageStore? images = null) : IOperationsUiAdapter
{
    private readonly ICatalogImageStore _images = images ?? new CatalogImageStore(Path.Combine(Path.GetDirectoryName(service.DatabasePath)!, "..", "images"));
    private readonly Dictionary<Guid, object> _requests = [];
    private string _sessionKey = "";
    private int Scale => service.GetPublicProfile()!.CurrencyScale;
    private long Minor(decimal value) => CatalogRules.ToMinor(value, Scale, "Importe");
    private decimal Amount(long value) => value / CatalogRules.Factor(Scale);
    private T Hold<T>(Guid operation, Func<T> factory) where T : class
    {
        if (_requests.TryGetValue(operation, out var prior)) return (T)prior;
        if (_requests.Count > 1000) _requests.Clear();
        var request = factory(); _requests.Add(operation, request); return request;
    }
    private static Guid Related(Guid operation, string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(operation + "/" + key)).AsSpan(0, 16));

    public UiOperationsSnapshot GetSnapshot()
    {
        var profile = service.GetPublicProfile()!; var session = service.GetSession() ?? throw new PosException("session_required", "Inicia sesión.");
        var key = session.UserId + "/" + session.Role;
        if (_sessionKey != key) { _requests.Clear(); _sessionKey = key; }
        bool Has(string permission) => service.HasPermission(permission);
        var sell = Has(Permissions.Sell); var inventory = Has(Permissions.InventoryAdjust); var customers = Has(Permissions.CustomersManage); var close = Has(Permissions.CashClose);
        var catalogReader = sell || Has(Permissions.CatalogManage); var stockReader = catalogReader || inventory;
        var catalog = catalogReader ? service.SearchCatalog() : []; var variants = catalog.ToDictionary(item => item.VariantId);
        var locations = stockReader ? service.GetInventoryLocations() : []; var locationNames = locations.ToDictionary(item => item.Id, item => item.Name);
        var stock = stockReader ? service.GetInventory() : [];
        var stockRows = stock.GroupBy(item => (item.VariantId, item.LocationId)).Select(group =>
        {
            var first = group.First(); var salable = group.SingleOrDefault(item => item.Condition == InventoryCondition.Salable);
            return new UiInventoryRow(first.VariantId, first.LocationId, first.Sku, first.Name + " · " + first.Size + " · " + first.Color, first.Location,
                salable?.Quantity ?? 0, salable?.Reserved ?? 0, salable?.Available ?? 0, group.Where(item => item.Condition != InventoryCondition.Salable).Sum(item => item.Quantity), group.Sum(item => item.Transit), first.AverageUnitCost);
        }).ToArray();
        var suppliers = inventory ? service.GetSuppliers().ToDictionary(item => item.Id, item => item.Name) : [];
        var purchases = inventory && Has(Permissions.CostsRead) ? service.GetPurchaseOrders().SelectMany(order => order.Lines.Select(line => new UiPurchaseRow(order.Id, "OC-" + order.Id.ToString("N")[..8], suppliers.GetValueOrDefault(order.SupplierId, "Proveedor"),
            variants.GetValueOrDefault(line.VariantId)?.Sku ?? line.VariantId.ToString(), line.Ordered, line.Received, order.Status.ToString()))).ToArray() : [];
        var transfers = inventory ? service.GetStockTransfers().SelectMany(transfer => transfer.Lines.Select(line => new UiTransferRow(transfer.Id, "TR-" + transfer.Id.ToString("N")[..8], variants.GetValueOrDefault(line.VariantId)?.Sku ?? "Archivada",
            locationNames.GetValueOrDefault(transfer.OriginLocationId, "Origen"), locationNames.GetValueOrDefault(transfer.DestinationLocationId, "Destino"), line.Quantity, transfer.Status.ToString()))).ToArray() : [];
        var shifts = close ? service.ListShifts() : [];
        var open = shifts.FirstOrDefault(item => item.Shift.ClosedUtc is null && item.Shift.TerminalId == profile.TerminalId && item.Shift.UserId == session.UserId);
        var summary = open is null ? "Caja cerrada. Abre un turno para cobrar." : $"Turno {open.Shift.BusinessDate:yyyy-MM-dd} · " + (open.Counts.Count > 0 ? "Arqueo en curso" : "Turno abierto");
        var sales = (sell ? service.ListSales() : []).Select(sale => new UiSaleRow(sale.Id, sale.Number, sale.BusinessDate.ToString("yyyy-MM-dd"), Amount(sale.TotalMinor), "Confirmada")).ToArray();
        var clientRows = customers ? service.ListCustomers().Select(customer => new UiCustomerRow(customer.Id, customer.Name, customer.Phone)).ToArray() : [];
        var clientNames = clientRows.ToDictionary(item => item.Id, item => item.Name);
        var layaways = customers ? service.ListLayaways().Select(layaway => new UiLayawayRow(layaway.Id, "A-" + layaway.Id.ToString("N")[..8], clientNames.GetValueOrDefault(layaway.CustomerId, "Cliente"),
            Amount(layaway.TotalMinor), Amount(layaway.DepositedMinor), layaway.Status == LayawayStatus.Completed ? 0 : Amount(layaway.RemainingMinor), layaway.Status.ToString())).ToArray() : [];
        var runtime = sell ? service.GetPosRuntimeState() : null;
        return new(profile.CurrencyCode, profile.CurrencyScale, summary, key,
            new(sell, inventory, Has(Permissions.CostsRead), Has(Permissions.Returns), Has(Permissions.CashMove), close, customers, Has(Permissions.ReportsRead), Has(Permissions.Backup), Has(Permissions.Discount),
                sell || close || Has(Permissions.DrawerOpen) || Has(Permissions.SettingsManage)),
            catalog.Select(item => new UiVariant(item.VariantId, item.Sku, item.Name + " · " + item.Size + " · " + item.Color, item.Price, item.Barcodes.Select(code => code.Code).ToArray())).ToArray(),
            locations.Select(item => new UiLocation(item.Id, item.Name)).ToArray(), stockRows, purchases, transfers, sales, clientRows, layaways, open is not null,
            profile.StoreName, profile.BranchName, profile.RegisterName, profile.TerminalName, session.DisplayName,
            profile.CountryCode, profile.TimeZoneId, runtime?.DispatchLocationId, runtime?.DispatchLocationName ?? "",
            runtime?.CanEditDispatchLocation ?? false, runtime?.Policy.MaximumDiscountBasisPoints ?? 3000,
            runtime is not null ? Amount(runtime.Policy.CloseDifferenceLimitMinor) : 2m,
            runtime?.Policy.AutoPrintTickets ?? false, runtime?.Policy.AutoOpenDrawerOnCash ?? false,
            runtime is not null ? $"{runtime.Printer.Transport} · {runtime.Printer.Name}" : "Simulada", runtime?.PaymentPolicy);
    }
    public void AdjustInventory(UiInventoryRequest request)
    {
        var model = Hold(request.OperationId, () =>
        {
            var condition = request.NonSalable ? InventoryCondition.Damaged : InventoryCondition.Salable;
            var current = service.GetInventory().SingleOrDefault(item => item.VariantId == request.VariantId && item.LocationId == request.LocationId && item.Condition == condition);
            return new StockAdjustmentRequest(request.OperationId, request.VariantId, request.LocationId, condition, request.Quantity, current?.Version ?? 0, request.Reason, request.Quantity > 0 ? request.UnitCost : null);
        });
        service.AdjustStock(model);
    }
    public string CreatePurchase(UiPurchaseRequest request)
    {
        var supplier = service.GetSuppliers().SingleOrDefault(item => item.Name.Equals(request.Supplier.Trim(), StringComparison.OrdinalIgnoreCase)) ?? service.CreateSupplier(Related(request.OperationId, "supplier"), new(request.Supplier));
        var order = service.CreatePurchaseOrder(new(request.OperationId, supplier.Id, [new(request.VariantId, request.Quantity, request.UnitCost)]));
        return "OC-" + order.Id.ToString("N")[..8];
    }
    public void ReceivePurchase(UiPurchaseReceipt request)
    {
        var model = Hold(request.OperationId, () =>
        {
            var order = service.GetPurchaseOrders().Single(item => item.Id == request.PurchaseId);
            if (order.Lines.Count != 1) throw new PosException("purchase_lines", "Para recibir pedidos de varias variantes, abre Compras y stock → Compras multilínea.");
            return new ReceivePurchaseRequest(request.OperationId, order.Id, order.Version, request.LocationId, [new(order.Lines[0].Id, request.Quantity)], "Recepción desde operación");
        });
        service.ReceivePurchase(model);
    }
    public string DispatchTransfer(UiTransferRequest request)
    {
        var transfer = service.CreateStockTransfer(new(Related(request.OperationId, "create"), request.OriginId, request.DestinationId, [new(request.VariantId, request.Quantity)]));
        service.DispatchStockTransfer(request.OperationId, transfer.Id, 0); return "TR-" + transfer.Id.ToString("N")[..8];
    }
    public void ReceiveTransfer(Guid operationId, Guid transferId, int quantity, string reason)
    {
        var model = Hold(operationId, () =>
        {
            var transfer = service.GetStockTransfers().Single(item => item.Id == transferId);
            if (transfer.Lines.Count != 1) throw new PosException("transfer_lines", "Para recibir varias variantes, abre Compras y stock → Traslados multilínea.");
            return new ReceiveTransferRequest(operationId, transferId, transfer.Version, [new(transfer.Lines[0].Id, quantity)], reason);
        }); service.ReceiveStockTransfer(model);
    }
    public void OpenShift(Guid operationId, decimal openingFund) => service.OpenShift(operationId, Minor(openingFund));
    public UiSaleEstimate QuoteSale(UiSaleRequest request)
    {
        var quote = service.QuoteSale(new(request.OperationId, request.LocationId, request.Lines.Select(ToCartLine).ToArray(), [], Minor(request.Discount), request.GlobalDiscountBasisPoints, CustomerId: request.CustomerId, DiscountApproval: request.DiscountApproval));
        return new(Amount(quote.TotalMinor), Amount(quote.DiscountMinor), Amount(quote.TaxMinor));
    }
    private CartLine ToCartLine(UiSaleLine line) => new(line.VariantId, line.Quantity, Minor(line.Discount), line.DiscountBasisPoints);
    public void SuspendCart(Guid operationId, Guid locationId, IReadOnlyList<UiSaleLine> lines, Guid? customerId, decimal discount = 0, int globalDiscountBasisPoints = 0) => service.SuspendCart(operationId,
        new(locationId, lines.Select(line => new CartLineSnapshot(line.VariantId, line.Quantity, Minor(line.Discount), line.DiscountBasisPoints)).ToArray(), customerId, Minor(discount), globalDiscountBasisPoints));
    public IReadOnlyList<UiSuspendedCart> GetSuspendedCarts() => service.ListSuspendedCarts().Select(ToUiCart).ToArray();
    public UiSuspendedCart RecoverCart(Guid operationId, Guid cartId) => ToUiCart(service.RecoverSuspendedCart(operationId, cartId));
    private UiSuspendedCart ToUiCart(SuspendedCart cart) => new(cart.Id, cart.Request.LocationId, cart.Request.CustomerId,
        cart.Request.Lines.Select(line => new UiSaleLine(line.VariantId, line.Quantity, Amount(line.DiscountMinor), line.DiscountBasisPoints)).ToArray(), Amount(cart.Request.GlobalDiscountMinor), cart.Request.GlobalDiscountBasisPoints);
    public UiSaleReceipt ConfirmSale(UiSaleRequest request)
    {
        var frozen = Hold(request.OperationId, () =>
        {
            var draft = new SaleRequest(request.OperationId, request.LocationId, request.Lines.Select(ToCartLine).ToArray(), [], Minor(request.Discount), request.GlobalDiscountBasisPoints, CustomerId: request.CustomerId, DiscountApproval: request.DiscountApproval);
            var quote = service.QuoteSale(draft); var payments = new List<TenderInput>();
            if (request.SplitPayments is { Count: > 0 } splits)
            {
                foreach (var split in splits)
                {
                    var applied = Minor(split.Applied);
                    if (applied <= 0) continue;
                    var received = split.Kind == TenderKind.Cash ? Minor(split.Received) : applied;
                    payments.Add(new(split.Kind, applied, received, split.Reference, split.BalanceId));
                }
                if (payments.Sum(payment => payment.AppliedMinor) != quote.TotalMinor)
                    throw new PosException("payment_total", "La suma de los pagos aplicados debe ser igual al saldo de la venta.");
            }
            else
            {
                void Add(TenderKind kind, long amount, string reference = "", Guid? balance = null) { if (amount > 0) payments.Add(new(kind, amount, kind == TenderKind.Cash ? Minor(request.CashReceived) : amount, reference, balance)); }
                Add(TenderKind.ManualCard, Minor(request.Card), request.PaymentReference); Add(TenderKind.Transfer, Minor(request.Transfer), request.PaymentReference);
                if (request.GiftAmount > 0)
                {
                    var balance = service.FindBalance(request.GiftCode) ?? throw new PosException("balance", "No se encontró el código de regalo o crédito.");
                    Add(balance.Kind, Minor(request.GiftAmount), balance.Code, balance.Id);
                }
                var cashApplied = quote.TotalMinor - payments.Sum(payment => payment.AppliedMinor);
                if (cashApplied < 0 || cashApplied > Minor(request.CashReceived)) throw new PosException("payment", "Los pagos no cubren el total o exceden el saldo sin efectivo.");
                Add(TenderKind.Cash, cashApplied);
            }
            return draft with { Payments = payments };
        });
        var sale = service.ConfirmSale(frozen);
        var printState = ""; var printDetail = "";
        try
        {
            var workspace = service.GetPrinterWorkspace();
            var ticket = workspace.Tickets.Where(item => item.SaleId == sale.Id).OrderByDescending(item => item.CreatedUtc).FirstOrDefault();
            if (ticket is not null) { printState = ticket.State; printDetail = ticket.LastError; }
        }
        catch (PosException) { }
        return new(sale.Id, sale.Number, Amount(sale.TotalMinor), Amount(sale.Payments.Sum(payment => payment.ChangeMinor)),
            "Venta confirmada.", printState, printDetail, sale.Payments);
    }
    public void MoveCash(Guid operationId, decimal amount, string reason) => service.MoveCash(operationId, amount < 0 ? -Minor(-amount) : Minor(amount), reason);
    public string CloseShift(Guid operationId, decimal counted, string reason)
    {
        var count = service.SubmitCashCount(Related(operationId, "count"), Minor(counted), "Total contado desde pantalla", reason);
        var shift = service.CloseShift(operationId, count.Id, reason);
        return $"Turno cerrado · Esperado {Amount(shift.ExpectedMinor ?? 0).ToString($"F{Scale}", CultureInfo.InvariantCulture)} · Contado {counted.ToString($"F{Scale}", CultureInfo.InvariantCulture)} · Diferencia {Amount((shift.CountedMinor ?? 0) - (shift.ExpectedMinor ?? 0)).ToString($"F{Scale}", CultureInfo.InvariantCulture)}";
    }
    public void ReturnSale(UiReturnRequest request)
    {
        var sale = service.GetSale(request.SaleId);
        if (sale.LocationId != request.LocationId) throw new PosException("return_location", "Devuelve en la ubicación original del ticket; después puedes trasladar las prendas.");
        var line = sale.Lines.SingleOrDefault(item => item.VariantId == request.VariantId) ?? throw new PosException("return_line", "La variante no está en este ticket.");
        var method = request.RefundMethod switch { "Saldo a favor" => TenderKind.StoreCredit, "Tarjeta manual" => TenderKind.ManualCard, "Transferencia" => TenderKind.Transfer, _ => TenderKind.Cash };
        if (method is TenderKind.ManualCard or TenderKind.Transfer && string.IsNullOrWhiteSpace(request.Reference))
            throw new PosException("refund_reference", "Ingresa la referencia del comprobante de reversión o transferencia de reembolso.");
        service.ReturnSale(new(request.OperationId, sale.Id, [new(line.Id, request.Quantity, request.Salable ? StockDisposition.Salable : StockDisposition.Damaged)], method, request.Reason, request.Reference));
    }
    public void CreateCustomer(Guid operationId, string name, string contact) => service.SaveCustomer(operationId, new(Guid.Empty, name, contact, "", "", "", "", true, DateTimeOffset.MinValue));
    public string CreateLayaway(UiLayawayRequest request)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(service.GetPublicProfile()!.TimeZoneId);
        var local = DateTime.SpecifyKind(request.Deadline.Date.AddDays(1).AddTicks(-1), DateTimeKind.Unspecified);
        var layaway = service.CreateLayaway(request.OperationId, request.CustomerId, request.LocationId, request.Lines.Select(line => new CartLine(line.VariantId, line.Quantity)).ToArray(), TimeZoneInfo.ConvertTimeToUtc(local, zone), Minor(request.Deposit));
        return "A-" + layaway.Id.ToString("N")[..8];
    }
    public void PayLayaway(Guid operationId, Guid layawayId, decimal amount)
    {
        if (service.GetOperationStatus(operationId) is not null) return;
        var layaway = service.ListLayaways().Single(item => item.Id == layawayId); var minor = Minor(amount);
        if (minor == layaway.RemainingMinor) service.CompleteLayaway(operationId, layawayId, minor == 0 ? [] : [new(TenderKind.Cash, minor, minor)]);
        else service.AddLayawayDeposit(operationId, layawayId, minor);
    }
    public void CancelLayaway(Guid operationId, Guid layawayId, string reason) => service.CancelLayaway(operationId, layawayId, reason);
    public string IssueGift(Guid operationId, decimal amount, string reason) => service.IssueGiftCard(operationId, Minor(amount), reason).Code;
    public IReadOnlyList<UiReportRow> GetReport(DateTime from, DateTime through)
    {
        var report = service.GetOperationsReport(new(DateOnly.FromDateTime(from), DateOnly.FromDateTime(through)));
        var rows = new List<UiReportRow> { new("Ventas con impuesto", Amount(report.SalesMinor), "Documentos confirmados"), new("Devoluciones", Amount(report.ReturnsMinor), "Por fecha del turno de devolución"),
            new("Neto sin impuesto", Amount(report.NetMinor), "Venta menos devoluciones"), new("Impuesto neto", Amount(report.TaxMinor), "Instantáneas históricas"), new("Anticipos netos", Amount(report.DepositsMinor), "Cobros separados de ventas"), new("Emisiones de regalo", Amount(report.GiftIssuesMinor), "Pasivo de saldos") };
        rows.Add(new("Bruto sin impuesto neto de devoluciones", Amount(report.GrossNetMinor), "Precio histórico antes de descuentos"));
        rows.Add(new("Descuento de etiqueta neto", Amount(report.DiscountsMinor), "Incluye impuesto cuando el precio lo incluye"));
        if (report.CostMinor is decimal cost) rows.Add(new("Costo neto", cost / CatalogRules.Factor(Scale), "Costo histórico de unidades"));
        if (report.GrossProfitMinor is decimal profit) rows.Add(new("Utilidad bruta", profit / CatalogRules.Factor(Scale), "Neto sin impuesto menos costo histórico"));
        var inventory = service.GetInventoryReport(new(report.Filter.From, report.Filter.To));
        rows.Add(new("Unidades físicas al cierre", inventory.Rows.Sum(row => row.ClosingQuantity), "Libro por fechas locales"));
        rows.Add(new("Disponibles al cierre", inventory.Rows.Sum(row => row.Available), "Vendible menos reservado"));
        rows.Add(new("Unidades vendidas netas", report.Lines.Sum(line => line.Quantity), "Incluye devoluciones del período"));
        if (service.HasPermission(Permissions.CostsRead)) rows.Add(new("Valor cierre a costo actual", inventory.Rows.Sum(row => row.ClosingValueAtCurrentCostMinor ?? 0) / CatalogRules.Factor(Scale), "Costo promedio vigente al generar; incluye tránsito propio"));
        rows.AddRange(report.TenderNet.Select(pair => new UiReportRow("Cobros " + pair.Key, Amount(pair.Value), "Flujo financiero firmado; incluye anticipos y regalos"))); return rows;
    }
    public void ExportReport(string path, DateTime from, DateTime through)
    {
        var report = service.GetOperationsReport(new(DateOnly.FromDateTime(from), DateOnly.FromDateTime(through)));
        var filter = new InventoryReportFilter(report.Filter.From, report.Filter.To);
        new OperationsReportExporter().Write(path, report, service.GetInventoryReport(filter), service.GetPurchaseReport(filter)); service.AuditExport("Operación, inventario y compras", $"{report.Filter.From:yyyy-MM-dd}/{report.Filter.To:yyyy-MM-dd}");
    }
    public void Backup(string path)
    {
        service.AuthorizeBackup(); var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(service.DatabasePath)!, ".."));
        new DatabaseBackup().Create(service.DatabasePath, Path.Combine(root, "images"), path);
    }
    public void PrintTicket(Guid operationId, Guid saleId, bool copy)
    {
        var job = service.PrintTicket(operationId, saleId, copy, "Copia solicitada por operador");
        if (job.State == "Failed") throw new PosException("print_failed", job.LastError);
    }
    public void OpenDrawer(Guid operationId, string reason) => service.OpenDrawer(operationId, reason);
    public IReadOnlyList<CatalogItem> GetCatalogItems() => service.HasPermission(Permissions.Sell) || service.HasPermission(Permissions.CatalogManage) ? service.SearchCatalog() : [];
    public string? ResolveImagePath(string? imageKey) => _images.Resolve(imageKey);
    public TerminalDispatchLocationState SaveDispatchLocation(Guid locationId) => service.SaveTerminalDispatchLocation(locationId);
    public DiscountApproval AuthorizeDiscount(string username, string password, string reason) => service.AuthorizeSupervisorDiscount(new(username, password, reason));
    public BalanceRecord? FindBalance(string code) => service.FindBalance(code);
    public IReadOnlyList<ShiftView> GetShifts() => service.HasPermission(Permissions.CashClose) ? service.ListShifts() : [];
    public IReadOnlyList<ShiftCashEntryView> GetShiftCashEntries(Guid shiftId) => service.GetShiftCashEntries(shiftId);
    public CashCount SubmitDenominationCount(Guid operationId, IReadOnlyList<DenominationCount> denominations, string reason) => service.SubmitDenominationCount(operationId, denominations, reason);
    public ShiftRecord CloseShiftWithCount(Guid operationId, Guid countId, string reason) => service.CloseShift(operationId, countId, reason);
    public IReadOnlyList<SaleRecord> GetSaleRecords() => service.HasPermission(Permissions.Sell) ? service.ListSales() : [];
    public SaleRecord GetSaleRecord(Guid saleId) => service.GetSale(saleId);
    public IReadOnlyList<ReturnRecord> GetReturnRecords() => service.HasPermission(Permissions.Sell) ? service.ListReturns() : [];
    public void ReturnSaleLines(Guid operationId, Guid saleId, IReadOnlyList<ReturnInput> lines, TenderKind refundKind, string reason, string reference = "") =>
        service.ReturnSale(new(operationId, saleId, lines, refundKind, reason, reference));
    public ExchangeEstimate QuoteExchange(Guid saleId, IReadOnlyList<ReturnInput> returned, Guid locationId, IReadOnlyList<CartLine> replacement) =>
        service.QuoteExchangeWithCredit(saleId, returned, locationId, replacement);
    public SaleRecord ConfirmExchange(Guid operationId, Guid saleId, IReadOnlyList<ReturnInput> returned, Guid locationId, IReadOnlyList<CartLine> replacement, IReadOnlyList<TenderInput> difference, string reason) =>
        service.ExchangeWithCredit(operationId, saleId, returned, locationId, replacement, difference, reason);
}
