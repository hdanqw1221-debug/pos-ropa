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
    Guid? CustomerId = null, Guid? LayawayId = null, Guid? ExchangeId = null);
public sealed record SaleQuote(IReadOnlyList<SaleLine> Lines, long TotalMinor, long DiscountMinor, long TaxMinor);
public sealed record ReturnInput(Guid SaleLineId, int Quantity, StockDisposition Condition);
public sealed record ReturnRequest(Guid OperationId, Guid SaleId, IReadOnlyList<ReturnInput> Lines,
    TenderKind RefundKind, string Reason, string Reference = "", Guid? ExchangeId = null);
public sealed record ShiftView(ShiftRecord Shift, long? ExpectedMinor, long? DifferenceMinor, IReadOnlyList<CashCount> Counts);
public sealed record ReportFilter(DateOnly From, DateOnly To, Guid? CashierId = null);
public sealed record ReportLine(string Kind, string Number, DateOnly BusinessDate, Guid DocumentId,
    string Sku, int Quantity, long NetMinor, long TaxMinor, long TotalMinor, decimal? CostMinor,
    long GrossNetMinor = 0, long DiscountMinor = 0, string Category = "", string Size = "", string Color = "");
public sealed record OperationsReport(ReportFilter Filter, string Currency, int Scale,
    IReadOnlyList<ReportLine> Lines, long SalesMinor, long ReturnsMinor, long NetMinor,
    long TaxMinor, decimal? CostMinor, decimal? GrossProfitMinor,
    IReadOnlyDictionary<TenderKind, long> TenderNet, long DepositsMinor, long GiftIssuesMinor,
    long GrossNetMinor = 0, long DiscountsMinor = 0, int SoldUnits = 0, int ReturnedUnits = 0);
