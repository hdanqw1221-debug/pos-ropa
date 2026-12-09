using PosRopa.Domain;

namespace PosRopa.Application;

public partial interface IPosData
{
    T? GetState<T>(string kind, Guid id) where T : class;
    IReadOnlyList<T> ListState<T>(string kind) where T : class;
    void SaveState<T>(string kind, Guid id, T value, bool insertOnly = false) where T : class;
    OperationResult? GetOperation(Guid id);
    void AddOperation(OperationResult operation);
    long NextNumber(string kind, Guid scopeId);
}

public sealed record CartLine(Guid VariantId, int Quantity, long DiscountMinor = 0, int DiscountBasisPoints = 0);
public sealed record TenderInput(TenderKind Kind, long AppliedMinor, long ReceivedMinor, string Reference = "", Guid? BalanceId = null);
public sealed record SaleRequest(Guid OperationId, Guid LocationId, IReadOnlyList<CartLine> Lines,
    IReadOnlyList<TenderInput> Payments, long GlobalDiscountMinor = 0, int GlobalDiscountBasisPoints = 0,
    Guid? CustomerId = null, Guid? LayawayId = null, Guid? ExchangeId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DiscountApproval? DiscountApproval = null);
/// <summary>Credenciales temporales del supervisor para autorizar un descuento sin persistir contraseñas.</summary>
public sealed record DiscountAuthorizationCommand(string Username, string Password, string Reason);
/// <summary>Movimiento de caja con nombre del operador y número de documento asociado.</summary>
public sealed record ShiftCashEntryView(CashEntry Entry, string OperatorName, string DocumentNumber = "");
/// <summary>Ubicación de salida configurada para la terminal actual.</summary>
public sealed record TerminalDispatchLocationState(Guid LocationId, string LocationName, bool CanEdit);
/// <summary>Estado operativo vigente en la terminal sin exigir administración total de tienda.</summary>
public sealed record PosRuntimeState(CommercePolicy Policy, PrinterProfile Printer, Guid DispatchLocationId, string DispatchLocationName, bool CanEditDispatchLocation,
    OperatingPolicy? PaymentPolicy = null);
/// <summary>Solicitud para actualizar la ubicación de salida predeterminada de esta terminal.</summary>
public sealed record TerminalDispatchLocationCommand(Guid LocationId);
/// <summary>Solicitud de cotización de cambio por talla, color o prenda.</summary>
public sealed record ExchangeQuoteCommand(Guid SaleId, IReadOnlyList<ReturnInput> Returned, Guid LocationId, IReadOnlyList<CartLine> Replacement);
/// <summary>Solicitud idempotente para confirmar devolución y reemplazo en una misma operación.</summary>
public sealed record ExchangeWithCreditCommand(Guid OperationId, Guid SaleId, IReadOnlyList<ReturnInput> Returned, Guid LocationId, IReadOnlyList<CartLine> Replacement, IReadOnlyList<TenderInput> Difference, string Reason);
public sealed record SaleQuote(IReadOnlyList<SaleLine> Lines, long TotalMinor, long DiscountMinor, long TaxMinor);
public sealed record ReturnInput(Guid SaleLineId, int Quantity, StockDisposition Condition);
public sealed record ReturnRequest(Guid OperationId, Guid SaleId, IReadOnlyList<ReturnInput> Lines,
    TenderKind RefundKind, string Reason, string Reference = "", Guid? ExchangeId = null);
public sealed record ShiftView(ShiftRecord Shift, long? ExpectedMinor, long? DifferenceMinor, IReadOnlyList<CashCount> Counts);
public sealed record ReportFilter(DateOnly From, DateOnly To, Guid? CashierId = null,
    Guid? VariantId = null, Guid? ProductId = null, string Category = "", string Size = "", string Color = "", Guid? LocationId = null);
public sealed record ReportLine(string Kind, string Number, DateOnly BusinessDate, Guid DocumentId,
    string Sku, int Quantity, long NetMinor, long TaxMinor, long TotalMinor, decimal? CostMinor,
    long GrossNetMinor = 0, long DiscountMinor = 0, string Category = "", string Size = "", string Color = "",
    Guid VariantId = default, Guid ProductId = default, string Product = "", Guid CashierId = default, string Cashier = "", Guid LocationId = default)
{
    public long NetDiscountMinor => GrossNetMinor - NetMinor;
}
public sealed record OperationsReport(ReportFilter Filter, string Currency, int Scale,
    IReadOnlyList<ReportLine> Lines, long SalesMinor, long ReturnsMinor, long NetMinor,
    long TaxMinor, decimal? CostMinor, decimal? GrossProfitMinor,
    IReadOnlyDictionary<TenderKind, long> TenderNet, long DepositsMinor, long GiftIssuesMinor,
    long GrossNetMinor = 0, long DiscountsMinor = 0, int SoldUnits = 0, int ReturnedUnits = 0);
