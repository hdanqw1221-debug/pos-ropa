using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Adaptador de presentación; cada escritura conserva un identificador de operación estable durante un reintento.</summary>
public interface IOperationsUiAdapter : IInventoryWorkspaceAdapter, ICustomerWorkspaceAdapter, IReportingWorkspaceAdapter, IPrinterWorkspaceAdapter, IShiftApprovalAdapter
{
    UiOperationsSnapshot GetSnapshot();
    bool HasUncertainOperation(Guid operationId) => false;
    void AdjustInventory(UiInventoryRequest request);
    string CreatePurchase(UiPurchaseRequest request);
    void ReceivePurchase(UiPurchaseReceipt request);
    string DispatchTransfer(UiTransferRequest request);
    void ReceiveTransfer(Guid operationId, Guid transferId, int quantity, string reason);
    void OpenShift(Guid operationId, decimal openingFund);
    UiSaleReceipt ConfirmSale(UiSaleRequest request);
    UiSaleEstimate QuoteSale(UiSaleRequest request);
    void SuspendCart(Guid operationId, Guid locationId, IReadOnlyList<UiSaleLine> lines, Guid? customerId, decimal discount = 0, int globalDiscountBasisPoints = 0);
    IReadOnlyList<UiSuspendedCart> GetSuspendedCarts();
    UiSuspendedCart RecoverCart(Guid operationId, Guid cartId);
    void MoveCash(Guid operationId, decimal amount, string reason);
    string CloseShift(Guid operationId, decimal counted, string reason);
    void ReturnSale(UiReturnRequest request);
    void CreateCustomer(Guid operationId, string name, string contact);
    string CreateLayaway(UiLayawayRequest request);
    void PayLayaway(Guid operationId, Guid layawayId, decimal amount);
    void CancelLayaway(Guid operationId, Guid layawayId, string reason);
    string IssueGift(Guid operationId, decimal amount, string reason);
    IReadOnlyList<UiReportRow> GetReport(DateTime from, DateTime through);
    void ExportReport(string path, DateTime from, DateTime through);
    void Backup(string path);
    void PrintTicket(Guid operationId, Guid saleId, bool copy);
    void OpenDrawer(Guid operationId, string reason);

    // Extensiones operativas POS (Ventas, Cobro, Caja y Historial/Cambios)
    IReadOnlyList<CatalogItem> GetCatalogItems() => [];
    string? ResolveImagePath(string? imageKey) => null;
    TerminalDispatchLocationState SaveDispatchLocation(Guid locationId) => throw new NotSupportedException();
    DiscountApproval AuthorizeDiscount(string username, string password, string reason) => throw new NotSupportedException();
    BalanceRecord? FindBalance(string code) => null;
    IReadOnlyList<ShiftView> GetShifts() => [];
    IReadOnlyList<ShiftCashEntryView> GetShiftCashEntries(Guid shiftId) => [];
    CashCount SubmitDenominationCount(Guid operationId, IReadOnlyList<DenominationCount> denominations, string reason) => throw new NotSupportedException();
    ShiftRecord CloseShiftWithCount(Guid operationId, Guid countId, string reason) => throw new NotSupportedException();
    IReadOnlyList<SaleRecord> GetSaleRecords() => [];
    SaleRecord GetSaleRecord(Guid saleId) => throw new NotSupportedException();
    IReadOnlyList<ReturnRecord> GetReturnRecords() => [];
    void ReturnSaleLines(Guid operationId, Guid saleId, IReadOnlyList<ReturnInput> lines, TenderKind refundKind, string reason, string reference = "") => throw new NotSupportedException();
    ExchangeEstimate QuoteExchange(Guid saleId, IReadOnlyList<ReturnInput> returned, Guid locationId, IReadOnlyList<CartLine> replacement) => throw new NotSupportedException();
    SaleRecord ConfirmExchange(Guid operationId, Guid saleId, IReadOnlyList<ReturnInput> returned, Guid locationId, IReadOnlyList<CartLine> replacement, IReadOnlyList<TenderInput> difference, string reason) => throw new NotSupportedException();
}

public sealed record UiOperationsPermissions(bool Sell, bool Inventory, bool Costs, bool Returns,
    bool CashMove, bool CashClose, bool Customers, bool Reports, bool Operations, bool Discounts = false, bool Peripherals = false);
public sealed record UiOperationsSnapshot(string Currency, int Scale, string ShiftSummary, string SessionKey,
    UiOperationsPermissions Permissions, IReadOnlyList<UiVariant> Variants, IReadOnlyList<UiLocation> Locations,
    IReadOnlyList<UiInventoryRow> Inventory, IReadOnlyList<UiPurchaseRow> Purchases,
    IReadOnlyList<UiTransferRow> Transfers, IReadOnlyList<UiSaleRow> Sales,
    IReadOnlyList<UiCustomerRow> Customers, IReadOnlyList<UiLayawayRow> Layaways, bool HasOpenShift = false,
    string StoreName = "", string BranchName = "", string RegisterName = "", string TerminalName = "",
    string OperatorName = "", string CountryCode = "CO", string TimeZoneId = "America/Bogota",
    Guid? DispatchLocationId = null, string DispatchLocationName = "", bool CanEditDispatchLocation = false,
    int MaximumDiscountBasisPoints = 3000, decimal CloseDifferenceLimit = 2m,
    bool AutoPrintTickets = false, bool AutoOpenDrawerOnCash = false, string PrinterSummary = "Simulada",
    PosRopa.Application.OperatingPolicy? PaymentPolicy = null);
public sealed record UiVariant(Guid Id, string Sku, string Name, decimal Price, IReadOnlyList<string> Codes)
{
    public string Label => $"{Sku} · {Name}";
}
public sealed record UiLocation(Guid Id, string Name);
public sealed record UiInventoryRow(Guid VariantId, Guid LocationId, string Sku, string Name, string Location,
    int Salable, int Reserved, int Available, int NonSalable, int Transit, decimal? AverageCost);
public sealed record UiPurchaseRow(Guid Id, string Number, string Supplier, string Sku, int Ordered, int Received, string State);
public sealed record UiTransferRow(Guid Id, string Number, string Sku, string Origin, string Destination, int Quantity, string State);
public sealed record UiSaleRow(Guid Id, string Ticket, string Date, decimal Total, string State);
public sealed record UiCustomerRow(Guid Id, string Name, string Contact);
public sealed record UiLayawayRow(Guid Id, string Number, string Customer, decimal Total, decimal Paid, decimal Pending, string State);
public sealed record UiReportRow(string Metric, decimal Value, string Detail);
public sealed record UiSaleLine(Guid VariantId, int Quantity, decimal Discount = 0, int DiscountBasisPoints = 0);
/// <summary>Pago individual capturado desde el modal de cobro POS (permite pago mixto multi-línea).</summary>
public sealed record UiTenderInput(TenderKind Kind, decimal Applied, decimal Received, string Reference = "", Guid? BalanceId = null);
public sealed record UiInventoryRequest(Guid OperationId, Guid VariantId, Guid LocationId, int Quantity, decimal UnitCost, string Reason, bool NonSalable);
public sealed record UiPurchaseRequest(Guid OperationId, string Supplier, Guid VariantId, int Quantity, decimal UnitCost);
public sealed record UiPurchaseReceipt(Guid OperationId, Guid PurchaseId, Guid LocationId, int Quantity);
public sealed record UiTransferRequest(Guid OperationId, Guid VariantId, Guid OriginId, Guid DestinationId, int Quantity, string Reason);
public sealed record UiSaleRequest(Guid OperationId, Guid LocationId, IReadOnlyList<UiSaleLine> Lines, decimal Discount,
    decimal CashReceived, decimal Card, decimal Transfer, string PaymentReference, Guid? CustomerId, string GiftCode, decimal GiftAmount,
    int GlobalDiscountBasisPoints = 0, DiscountApproval? DiscountApproval = null, IReadOnlyList<UiTenderInput>? SplitPayments = null);
public sealed record UiSaleReceipt(Guid Id, string Ticket, decimal Total, decimal Change, string Message,
    string PrintState = "", string PrintMessage = "", IReadOnlyList<PaymentLine>? Payments = null);
public sealed record UiSaleEstimate(decimal Total, decimal Discount, decimal Tax);
public sealed record UiSuspendedCart(Guid Id, Guid LocationId, Guid? CustomerId, IReadOnlyList<UiSaleLine> Lines, decimal Discount = 0, int GlobalDiscountBasisPoints = 0)
{
    public string Label => $"{Id.ToString("N")[..8]} · {Lines.Sum(line => line.Quantity)} prendas";
}
public sealed record UiReturnRequest(Guid OperationId, Guid SaleId, Guid VariantId, Guid LocationId,
    int Quantity, bool Salable, string RefundMethod, string Reason, string Reference = "");
public sealed record UiLayawayRequest(Guid OperationId, Guid CustomerId, Guid LocationId,
    IReadOnlyList<UiSaleLine> Lines, decimal Deposit, DateTime Deadline);
