using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Presentación central: consulta y confirma mediante HTTP, sin base local ni cobros de respaldo.</summary>
public sealed partial class RemoteOperationsUiAdapter(PosHttpClient client, ServerLoginResponse login) : IOperationsUiAdapter
{
    private readonly HashSet<string> _permissions = (login.Permissions ?? []).ToHashSet(StringComparer.Ordinal);
    private readonly Dictionary<Guid, object> _requests = [];
    private readonly HashSet<Guid> _uncertain = [];
    private UiOperationsSnapshot? _snapshot;
    private IReadOnlyList<CatalogItem> _catalog = [];
    private IReadOnlyList<InventoryStockItem> _stock = [];
    private IReadOnlyList<PurchaseOrderRecord> _purchases = [];
    private IReadOnlyList<StockTransferRecord> _transfers = [];
    private IReadOnlyList<ShiftView> _shifts = [];
    private IReadOnlyList<SaleRecord> _sales = [];
    private IReadOnlyList<ReturnRecord> _returns = [];
    private IReadOnlyList<LayawayRecord> _layaways = [];
    private IReadOnlyList<SuspendedCart> _suspended = [];
    private int Scale => login.Profile.CurrencyScale;
    private long Minor(decimal value) => CatalogRules.ToMinor(value, Scale, "Importe");
    private decimal Amount(long value) => value / CatalogRules.Factor(Scale);
    private bool Has(string permission) => _permissions.Contains(permission);
    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();
    private T Hold<T>(Guid id, Func<T> create) where T : class
    {
        if (_requests.TryGetValue(id, out var prior)) return (T)prior;
        var value = create(); _requests.Add(id, value); return value;
    }
    private T Execute<T>(Guid operationId, Func<Task<T>> action)
    {
        // Consultar primero no evita la idempotencia: el servidor vuelve a reconocer el mismo ID al repetir la petición congelada.
        if (_uncertain.Contains(operationId)) Wait(client.GetOperationStatusAsync(operationId));
        try { var value = Wait(action()); _uncertain.Remove(operationId); return value; }
        catch (OperationUncertainException) { _uncertain.Add(operationId); throw; }
    }
    private static Guid Related(Guid operation, string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(operation + "/" + key)).AsSpan(0, 16));

    /// <summary>Debe ejecutarse fuera del hilo visual antes de Refresh; el control consume únicamente esta instantánea.</summary>
    public void Reload()
    {
        var sell = Has(Permissions.Sell); var inventory = Has(Permissions.InventoryAdjust);
        var customers = Has(Permissions.CustomersManage); var close = Has(Permissions.CashClose);
        var catalogReader = sell || Has(Permissions.CatalogManage); var stockReader = catalogReader || inventory;
        var catalog = catalogReader ? Wait(client.GetCatalogAsync()) : []; var locations = stockReader ? Wait(client.GetLocationsAsync()) : [];
        _catalog = catalog;
        _stock = stockReader ? Wait(client.GetInventoryAsync()) : [];
        var suppliers = inventory ? Wait(client.GetSuppliersAsync()).ToDictionary(item => item.Id, item => item.Name) : [];
        _purchases = inventory && Has(Permissions.CostsRead) ? Wait(client.GetPurchaseOrdersAsync()) : [];
        _transfers = inventory ? Wait(client.GetTransfersAsync()) : [];
        var shifts = close ? Wait(client.GetShiftsAsync()) : [];
        _shifts = shifts;
        var sales = sell ? Wait(client.GetSalesAsync()) : [];
        _sales = sales;
        _returns = sell ? Wait(client.GetReturnsAsync()) : [];
        _suspended = sell ? Wait(client.GetSuspendedCartsAsync()) : [];
        var clients = customers ? Wait(client.GetCustomersAsync()) : [];
        _layaways = customers ? Wait(client.GetLayawaysAsync()) : [];
        var runtime = sell ? Wait(client.GetPosRuntimeStateAsync()) : null;
        var variants = catalog.ToDictionary(item => item.VariantId); var names = locations.ToDictionary(item => item.Id, item => item.Name);
        var clientNames = clients.ToDictionary(item => item.Id, item => item.Name);
        var stockRows = _stock.GroupBy(item => (item.VariantId, item.LocationId)).Select(group =>
        {
            var first = group.First(); var salable = group.SingleOrDefault(item => item.Condition == InventoryCondition.Salable);
            return new UiInventoryRow(first.VariantId, first.LocationId, first.Sku, first.Name + " · " + first.Size + " · " + first.Color, first.Location,
                salable?.Quantity ?? 0, salable?.Reserved ?? 0, salable?.Available ?? 0,
                group.Where(item => item.Condition != InventoryCondition.Salable).Sum(item => item.Quantity), group.Sum(item => item.Transit), first.AverageUnitCost);
        }).ToArray();
        var open = shifts.FirstOrDefault(item => item.Shift.ClosedUtc is null && item.Shift.TerminalId == login.Profile.TerminalId && item.Shift.UserId == login.Session.UserId);
        var summary = open is null ? "CENTRAL · Caja cerrada" : $"CENTRAL · Turno {open.Shift.BusinessDate:yyyy-MM-dd} · " + (open.Counts.Count > 0 ? "Arqueo en curso" : "Turno abierto");
        _snapshot = new(login.Profile.CurrencyCode, Scale, summary, login.Session.UserId + "/" + login.Profile.TerminalId,
            new(sell, inventory, Has(Permissions.CostsRead), Has(Permissions.Returns), Has(Permissions.CashMove), close,
                customers, Has(Permissions.ReportsRead), false, Has(Permissions.Discount), sell || close || Has(Permissions.DrawerOpen) || Has(Permissions.SettingsManage)),
            catalog.Select(item => new UiVariant(item.VariantId, item.Sku, item.Name + " · " + item.Size + " · " + item.Color, item.Price, item.Barcodes.Select(code => code.Code).ToArray())).ToArray(),
            locations.Select(item => new UiLocation(item.Id, item.Name)).ToArray(), stockRows,
            _purchases.SelectMany(order => order.Lines.Select(line => new UiPurchaseRow(order.Id, "OC-" + order.Id.ToString("N")[..8], suppliers.GetValueOrDefault(order.SupplierId, "Proveedor"), variants.GetValueOrDefault(line.VariantId)?.Sku ?? "Archivada", line.Ordered, line.Received, order.Status.ToString()))).ToArray(),
            _transfers.SelectMany(transfer => transfer.Lines.Select(line => new UiTransferRow(transfer.Id, "TR-" + transfer.Id.ToString("N")[..8], variants.GetValueOrDefault(line.VariantId)?.Sku ?? "Archivada", names.GetValueOrDefault(transfer.OriginLocationId, "Origen"), names.GetValueOrDefault(transfer.DestinationLocationId, "Destino"), line.Quantity, transfer.Status.ToString()))).ToArray(),
            sales.Select(sale => new UiSaleRow(sale.Id, sale.Number, sale.BusinessDate.ToString("yyyy-MM-dd"), Amount(sale.TotalMinor), "Confirmada")).ToArray(),
            clients.Select(customer => new UiCustomerRow(customer.Id, customer.Name, customer.Phone)).ToArray(),
            _layaways.Select(item => new UiLayawayRow(item.Id, "A-" + item.Id.ToString("N")[..8], clientNames.GetValueOrDefault(item.CustomerId, "Cliente"), Amount(item.TotalMinor), Amount(item.DepositedMinor), item.Status == LayawayStatus.Completed ? 0 : Amount(item.RemainingMinor), item.Status.ToString())).ToArray(), open is not null,
            login.Profile.StoreName, login.Profile.BranchName, login.Profile.RegisterName, login.Profile.TerminalName, login.Session.DisplayName,
            login.Profile.CountryCode, login.Profile.TimeZoneId, runtime?.DispatchLocationId, runtime?.DispatchLocationName ?? "",
            runtime?.CanEditDispatchLocation ?? false, runtime?.Policy.MaximumDiscountBasisPoints ?? 3000,
            runtime is not null ? Amount(runtime.Policy.CloseDifferenceLimitMinor) : 2m,
            runtime?.Policy.AutoPrintTickets ?? false, runtime?.Policy.AutoOpenDrawerOnCash ?? false,
            runtime is not null ? $"{runtime.Printer.Transport} · {runtime.Printer.Name}" : "Simulada", runtime?.PaymentPolicy);
    }
    public UiOperationsSnapshot GetSnapshot() => _snapshot ?? throw new PosException("remote_loading", "Carga primero los datos del servidor.");
    public void AdjustInventory(UiInventoryRequest request)
    {
        var model = Hold(request.OperationId, () =>
        {
            var condition = request.NonSalable ? InventoryCondition.Damaged : InventoryCondition.Salable;
            var current = _stock.SingleOrDefault(item => item.VariantId == request.VariantId && item.LocationId == request.LocationId && item.Condition == condition);
            return new StockAdjustmentRequest(request.OperationId, request.VariantId, request.LocationId, condition, request.Quantity, current?.Version ?? 0, request.Reason, request.Quantity > 0 ? request.UnitCost : null);
        });
        Execute(request.OperationId, () => client.AdjustStockAsync(model));
    }
    public string CreatePurchase(UiPurchaseRequest request)
    {
        var suppliers = Wait(client.GetSuppliersAsync());
        var supplierId = Related(request.OperationId, "supplier");
        var supplier = suppliers.SingleOrDefault(item => item.Name.Equals(request.Supplier.Trim(), StringComparison.OrdinalIgnoreCase)) ??
            Execute(supplierId, () => client.CreateSupplierAsync(new(supplierId, new(request.Supplier))));
        var order = Execute(request.OperationId, () => client.CreatePurchaseOrderAsync(new(request.OperationId, supplier.Id, [new(request.VariantId, request.Quantity, request.UnitCost)])));
        return "OC-" + order.Id.ToString("N")[..8];
    }
    public void ReceivePurchase(UiPurchaseReceipt request)
    {
        var model = Hold(request.OperationId, () =>
        {
            var order = _purchases.Single(item => item.Id == request.PurchaseId);
            if (order.Lines.Count != 1) throw new PosException("purchase_lines", "Para recibir pedidos de varias variantes, abre Compras y stock → Compras multilínea.");
            return new ReceivePurchaseRequest(request.OperationId, order.Id, order.Version, request.LocationId, [new(order.Lines[0].Id, request.Quantity)], "Recepción central desde pantalla");
        }); Execute(request.OperationId, () => client.ReceivePurchaseAsync(model));
    }
    public string DispatchTransfer(UiTransferRequest request)
    {
        var create = Related(request.OperationId, "create");
        var transfer = Execute(create, () => client.CreateTransferAsync(new(create, request.OriginId, request.DestinationId, [new(request.VariantId, request.Quantity)])));
        Execute(request.OperationId, () => client.DispatchTransferAsync(transfer.Id, new(request.OperationId, 0)));
        return "TR-" + transfer.Id.ToString("N")[..8];
    }
    public void ReceiveTransfer(Guid operationId, Guid transferId, int quantity, string reason)
    {
        var request = Hold(operationId, () =>
        {
            var transfer = _transfers.Single(item => item.Id == transferId);
            if (transfer.Lines.Count != 1) throw new PosException("transfer_lines", "Para recibir varias variantes, abre Compras y stock → Traslados multilínea.");
            return new ReceiveTransferRequest(operationId, transferId, transfer.Version, [new(transfer.Lines[0].Id, quantity)], reason);
        }); Execute(operationId, () => client.ReceiveTransferAsync(request));
    }
    public void OpenShift(Guid operationId, decimal openingFund) => Execute(operationId, () => client.OpenShiftAsync(new(operationId, Minor(openingFund))));
    public UiSaleReceipt ConfirmSale(UiSaleRequest request)
    {
        var draft = Hold(request.OperationId, () =>
        {
            var baseSale = new SaleRequest(request.OperationId, request.LocationId, request.Lines.Select(ToCartLine).ToArray(), [], Minor(request.Discount), request.GlobalDiscountBasisPoints, CustomerId: request.CustomerId, DiscountApproval: request.DiscountApproval);
            var quote = Wait(client.QuoteSaleAsync(baseSale)); var payments = new List<TenderInput>();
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
                void Add(TenderKind kind, long amount, Guid? balanceId = null, string reference = "")
                { if (amount > 0) payments.Add(new(kind, amount, kind == TenderKind.Cash ? Minor(request.CashReceived) : amount, reference, balanceId)); }
                Add(TenderKind.ManualCard, Minor(request.Card), reference: request.PaymentReference);
                Add(TenderKind.Transfer, Minor(request.Transfer), reference: request.PaymentReference);
                if (request.GiftAmount > 0)
                {
                    var balance = Wait(client.FindBalanceAsync(request.GiftCode)) ?? throw new PosException("balance", "No se encontró el regalo o crédito.");
                    Add(balance.Kind, Minor(request.GiftAmount), balance.Id, balance.Code);
                }
                var applied = quote.TotalMinor - payments.Sum(payment => payment.AppliedMinor);
                if (applied < 0 || applied > Minor(request.CashReceived)) throw new PosException("payment", "Los pagos no cubren el total o superan el saldo permitido.");
                Add(TenderKind.Cash, applied);
            }
            return baseSale with { Payments = payments };
        });
        var sale = Execute(request.OperationId, () => client.ConfirmSaleAsync(draft));
        var printState = ""; var printDetail = "";
        try
        {
            var workspace = Wait(client.GetPrinterWorkspaceAsync());
            var ticket = workspace.Tickets.Where(item => item.SaleId == sale.Id).OrderByDescending(item => item.CreatedUtc).FirstOrDefault();
            if (ticket is not null) { printState = ticket.State; printDetail = ticket.LastError; }
        }
        catch (PosException) { }
        return new(sale.Id, sale.Number, Amount(sale.TotalMinor), Amount(sale.Payments.Sum(payment => payment.ChangeMinor)), "Confirmada en servidor central.", printState, printDetail, sale.Payments);
    }
    public UiSaleEstimate QuoteSale(UiSaleRequest request)
    {
        var quote = Wait(client.QuoteSaleAsync(new(request.OperationId, request.LocationId,
            request.Lines.Select(ToCartLine).ToArray(), [], Minor(request.Discount), request.GlobalDiscountBasisPoints, CustomerId: request.CustomerId, DiscountApproval: request.DiscountApproval)));
        return new(Amount(quote.TotalMinor), Amount(quote.DiscountMinor), Amount(quote.TaxMinor));
    }
    private CartLine ToCartLine(UiSaleLine line) => new(line.VariantId, line.Quantity, Minor(line.Discount), line.DiscountBasisPoints);
    public void SuspendCart(Guid operationId, Guid locationId, IReadOnlyList<UiSaleLine> lines, Guid? customerId, decimal discount = 0, int globalDiscountBasisPoints = 0) =>
        Execute(operationId, () => client.SuspendCartAsync(new(operationId, new(locationId, lines.Select(line => new CartLineSnapshot(line.VariantId, line.Quantity, Minor(line.Discount), line.DiscountBasisPoints)).ToArray(), customerId, Minor(discount), globalDiscountBasisPoints))));
    private UiSuspendedCart ToUiCart(SuspendedCart cart) => new(cart.Id, cart.Request.LocationId, cart.Request.CustomerId,
        cart.Request.Lines.Select(line => new UiSaleLine(line.VariantId, line.Quantity, Amount(line.DiscountMinor), line.DiscountBasisPoints)).ToArray(), Amount(cart.Request.GlobalDiscountMinor), cart.Request.GlobalDiscountBasisPoints);
    public IReadOnlyList<UiSuspendedCart> GetSuspendedCarts() => _suspended.Select(ToUiCart).ToArray();
    public UiSuspendedCart RecoverCart(Guid operationId, Guid cartId)
    {
        var cart = Execute(operationId, () => client.RecoverCartAsync(cartId, new(operationId)));
        return ToUiCart(cart);
    }
    public bool HasUncertainOperation(Guid operationId) => _uncertain.Contains(operationId) || client.PendingOperations.Any(item => item.OperationId == operationId);
    public void AcknowledgeResolved(Guid operationId) { _uncertain.Remove(operationId); _requests.Remove(operationId); }
    public void MoveCash(Guid operationId, decimal amount, string reason) => Execute(operationId, () => client.MoveCashAsync(new(operationId, amount < 0 ? -Minor(-amount) : Minor(amount), reason)));
    public string CloseShift(Guid operationId, decimal counted, string reason)
    {
        var countOperation = Related(operationId, "count");
        var count = Execute(countOperation, () => client.SubmitCashCountAsync(new(countOperation, Minor(counted), "Total contado desde pantalla central", reason)));
        var shift = Execute(operationId, () => client.CloseShiftAsync(new(operationId, count.Id, reason)));
        return $"Turno cerrado · Esperado {Amount(shift.ExpectedMinor ?? 0).ToString($"F{Scale}", CultureInfo.InvariantCulture)} · Contado {counted.ToString($"F{Scale}", CultureInfo.InvariantCulture)} · Diferencia {Amount((shift.CountedMinor ?? 0) - (shift.ExpectedMinor ?? 0)).ToString($"F{Scale}", CultureInfo.InvariantCulture)}";
    }
    public void ReturnSale(UiReturnRequest request)
    {
        var model = Hold(request.OperationId, () =>
        {
            var sale = Wait(client.GetSaleAsync(request.SaleId));
            if (sale.LocationId != request.LocationId) throw new PosException("return_location", "Devuelve en la ubicación original del ticket y traslada después si corresponde.");
            var line = sale.Lines.SingleOrDefault(item => item.VariantId == request.VariantId) ?? throw new PosException("return_line", "La variante no está en el ticket.");
            var method = request.RefundMethod switch { "Saldo a favor" => TenderKind.StoreCredit, "Tarjeta manual" => TenderKind.ManualCard, "Transferencia" => TenderKind.Transfer, _ => TenderKind.Cash };
            if (method is TenderKind.ManualCard or TenderKind.Transfer && string.IsNullOrWhiteSpace(request.Reference))
                throw new PosException("refund_reference", "Ingresa la referencia del comprobante de reversión o transferencia de reembolso.");
            return new ReturnRequest(request.OperationId, sale.Id, [new(line.Id, request.Quantity, request.Salable ? StockDisposition.Salable : StockDisposition.Damaged)], method, request.Reason, request.Reference);
        }); Execute(request.OperationId, () => client.ReturnSaleAsync(model));
    }
    public void CreateCustomer(Guid operationId, string name, string contact) => Execute(operationId, () => client.SaveCustomerAsync(new(operationId, new(Guid.Empty, name, contact, "", "", "", "", true, DateTimeOffset.MinValue))));
    public string CreateLayaway(UiLayawayRequest request)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(login.Profile.TimeZoneId);
        var deadline = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(request.Deadline.Date.AddDays(1).AddTicks(-1), DateTimeKind.Unspecified), zone);
        var model = new LayawayCreateCommand(request.OperationId, request.CustomerId, request.LocationId, request.Lines.Select(line => new CartLine(line.VariantId, line.Quantity)).ToArray(), deadline, Minor(request.Deposit));
        var item = Execute(request.OperationId, () => client.CreateLayawayAsync(model)); return "A-" + item.Id.ToString("N")[..8];
    }
    public void PayLayaway(Guid operationId, Guid layawayId, decimal amount)
    {
        if (Wait(client.GetOperationStatusAsync(operationId)) is not null) return;
        var item = _layaways.Single(row => row.Id == layawayId); var minor = Minor(amount);
        if (minor == item.RemainingMinor) Execute(operationId, () => client.CompleteLayawayAsync(item.Id, new(operationId, minor == 0 ? [] : [new(TenderKind.Cash, minor, minor)])));
        else Execute(operationId, () => client.AddLayawayDepositAsync(item.Id, new(operationId, minor)));
    }
    public void CancelLayaway(Guid operationId, Guid layawayId, string reason) => Execute(operationId, () => client.CancelLayawayAsync(layawayId, new(operationId, reason)));
    public string IssueGift(Guid operationId, decimal amount, string reason) => Execute(operationId, () => client.IssueGiftAsync(new(operationId, Minor(amount), reason))).Code;
    public IReadOnlyList<UiReportRow> GetReport(DateTime from, DateTime through)
    {
        var report = Wait(client.GetReportAsync(new(DateOnly.FromDateTime(from), DateOnly.FromDateTime(through))));
        var rows = new List<UiReportRow> { new("Ventas con impuesto", Amount(report.SalesMinor), "Confirmadas en servidor"), new("Devoluciones", Amount(report.ReturnsMinor), "Fecha del turno de devolución"),
            new("Neto sin impuesto", Amount(report.NetMinor), "Ventas menos devoluciones"), new("Impuesto neto", Amount(report.TaxMinor), "Histórico"), new("Anticipos netos", Amount(report.DepositsMinor), "Cobros separados de venta"), new("Emisiones de regalo", Amount(report.GiftIssuesMinor), "Pasivo de saldos") };
        if (report.CostMinor is decimal cost) rows.Add(new("Costo neto", cost / CatalogRules.Factor(Scale), "Costo histórico"));
        if (report.GrossProfitMinor is decimal profit) rows.Add(new("Utilidad bruta", profit / CatalogRules.Factor(Scale), "Sin impuesto menos costo histórico"));
        rows.AddRange(report.TenderNet.Select(pair => new UiReportRow("Cobros " + pair.Key, Amount(pair.Value), "Flujo financiero firmado"))); return rows;
    }
    public void ExportReport(string path, DateTime from, DateTime through)
    {
        var report = Wait(client.GetReportAsync(new(DateOnly.FromDateTime(from), DateOnly.FromDateTime(through))));
        var filter = new InventoryReportFilter(report.Filter.From, report.Filter.To);
        var inventory = Wait(client.GetInventoryReportAsync(filter));
        var purchases = Wait(client.GetPurchaseReportAsync(filter));
        new OperationsReportExporter().Write(path, report, inventory, purchases);
        Wait(client.AuditReportExportAsync(new("Operación, inventario y compras centrales exportados", $"{from:yyyy-MM-dd}/{through:yyyy-MM-dd}")));
    }
    public void Backup(string path) => throw new PosException("server_operation", "Crea respaldos en el servidor con su operador autorizado.");
    public void PrintTicket(Guid operationId, Guid saleId, bool copy)
    {
        var job = PrintWorkspaceTicket(new(operationId, saleId, copy, "Copia solicitada por operador"));
        if (job.State == "Failed") throw new PosException("print_failed", job.LastError);
    }
    public void OpenDrawer(Guid operationId, string reason) => OpenWorkspaceDrawer(new(operationId, reason));
    public IReadOnlyList<CatalogItem> GetCatalogItems() => _catalog;
    public string? ResolveImagePath(string? imageKey) => null;
    public TerminalDispatchLocationState SaveDispatchLocation(Guid locationId) => Wait(client.SaveTerminalDispatchLocationAsync(new(locationId)));
    public DiscountApproval AuthorizeDiscount(string username, string password, string reason) => Wait(client.AuthorizeSupervisorDiscountAsync(new(username, password, reason)));
    public BalanceRecord? FindBalance(string code) => Wait(client.FindBalanceAsync(code));
    public IReadOnlyList<ShiftView> GetShifts() => _shifts;
    public IReadOnlyList<ShiftCashEntryView> GetShiftCashEntries(Guid shiftId) => Wait(client.GetShiftCashEntriesAsync(shiftId));
    public CashCount SubmitDenominationCount(Guid operationId, IReadOnlyList<DenominationCount> denominations, string reason)
    {
        var total = denominations.Sum(item => checked(item.ValueMinor * item.Quantity));
        return Execute(operationId, () => client.SubmitCashCountAsync(new(operationId, total, System.Text.Json.JsonSerializer.Serialize(denominations), reason)));
    }
    public ShiftRecord CloseShiftWithCount(Guid operationId, Guid countId, string reason) =>
        Execute(operationId, () => client.CloseShiftAsync(new(operationId, countId, reason)));
    public IReadOnlyList<SaleRecord> GetSaleRecords() => _sales;
    public SaleRecord GetSaleRecord(Guid saleId) => Wait(client.GetSaleAsync(saleId));
    public IReadOnlyList<ReturnRecord> GetReturnRecords() => _returns;
    public void ReturnSaleLines(Guid operationId, Guid saleId, IReadOnlyList<ReturnInput> lines, TenderKind refundKind, string reason, string reference = "") =>
        Execute(operationId, () => client.ReturnSaleAsync(new(operationId, saleId, lines, refundKind, reason, reference)));
    public ExchangeEstimate QuoteExchange(Guid saleId, IReadOnlyList<ReturnInput> returned, Guid locationId, IReadOnlyList<CartLine> replacement) =>
        Wait(client.QuoteExchangeAsync(new(saleId, returned, locationId, replacement)));
    public SaleRecord ConfirmExchange(Guid operationId, Guid saleId, IReadOnlyList<ReturnInput> returned, Guid locationId, IReadOnlyList<CartLine> replacement, IReadOnlyList<TenderInput> difference, string reason) =>
        Execute(operationId, () => client.ExchangeWithCreditAsync(new(operationId, saleId, returned, locationId, replacement, difference, reason)));
}
