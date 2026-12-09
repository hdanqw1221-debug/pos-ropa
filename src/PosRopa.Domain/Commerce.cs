namespace PosRopa.Domain;

public enum TenderKind { Cash, ManualCard, Transfer, GiftCard, StoreCredit, Deposit, IntegratedCard }
public enum TaxMode { Exempt, Included, Added }
public enum StockDisposition { Salable, Damaged, Review }
public enum LayawayStatus { Reserved, Completed, Cancelled, Expired }
public enum ExternalState { Initiated, Pending, Approved, Rejected, Compensated, Reconcile }

public sealed record TaxRule(string Profile, int BasisPoints, TaxMode Mode);
public sealed record PricePeriod(Guid Id, Guid VariantId, DateTimeOffset FromUtc, DateTimeOffset ToUtc, long PriceMinor);
public sealed record PromotionRule(Guid Id, string Name, string Category, int MinimumQuantity,
    int DiscountBasisPoints, DateTimeOffset FromUtc, DateTimeOffset ToUtc, int Priority, bool Active,
    IReadOnlyList<PromotionPart>? Combo = null, long FixedDiscountMinor = 0, long? MaximumDiscountMinor = null,
    bool Stackable = false, int MaximumApplications = 1);
public sealed record PromotionPart(Guid VariantId, int Quantity);
public sealed record CommercePolicy(int ReturnDays = 30, int MaximumDiscountBasisPoints = 3000,
    long CloseDifferenceLimitMinor = 200, bool AllowFiscalPending = true, bool AutoOpenDrawerOnCash = false, bool AutoPrintTickets = false,
    bool LoyaltyEnabled = true, long? LoyaltySpendMinorPerPoint = null, long LoyaltyCreditMinorPerPoint = 1);

/// <summary>Instantánea inmutable del cálculo de una línea. Todos los importes están en unidades menores.</summary>
public sealed record SaleLine(Guid Id, Guid VariantId, string Sku, string Description, string Category,
    int Quantity, long UnitPriceMinor, long DiscountMinor, long NetMinor, long TaxMinor, long TotalMinor,
    long UnitCostMicros, string TaxProfile, TaxMode TaxMode, int TaxBasisPoints, string Promotion,
    string Size = "", string Color = "")
{
    public long GrossNetMinor => TaxMode == TaxMode.Included ? MoneyMath.Round((decimal)UnitPriceMinor * Quantity * 10000m / (10000m + TaxBasisPoints)) : checked(UnitPriceMinor * Quantity);
}
public sealed record PaymentLine(TenderKind Kind, long AppliedMinor, long ReceivedMinor,
    long ChangeMinor, string Reference, Guid? BalanceId = null)
{
    public long CashNetMinor => Kind == TenderKind.Cash ? ReceivedMinor - ChangeMinor : 0;
}
/// <summary>Autorización supervisada de descuento sin conservar credenciales.</summary>
public sealed record DiscountApproval(Guid AuthorizationId, Guid ApproverUserId, string ApproverName, string Reason);

public sealed record SaleRecord(Guid Id, Guid OperationId, string Number, DateTimeOffset OccurredUtc,
    DateOnly BusinessDate, Guid UserId, Guid BranchId, Guid RegisterId, Guid TerminalId, Guid ShiftId,
    Guid LocationId, Guid? CustomerId, string Currency, int CurrencyScale, IReadOnlyList<SaleLine> Lines,
    IReadOnlyList<PaymentLine> Payments, long TotalMinor, Guid? LayawayId = null, Guid? ExchangeId = null,
    string StoreName = "", string BranchName = "", string RegisterName = "", string CashierName = "", string ReceiptTimeZoneId = "",
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DiscountApproval? DiscountApproval = null)
{
    public long NetMinor => Lines.Sum(line => line.NetMinor);
    public long TaxMinor => Lines.Sum(line => line.TaxMinor);
    public long DiscountMinor => Lines.Sum(line => line.DiscountMinor);
}
public sealed record ShiftRecord(Guid Id, Guid OperationId, Guid RegisterId, Guid TerminalId, Guid UserId,
    DateOnly BusinessDate, DateTimeOffset OpenedUtc, long OpeningMinor, DateTimeOffset? ClosedUtc,
    long? CountedMinor, long? ExpectedMinor, string CloseReason,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? ApprovedByUserId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ApprovalReason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? ApprovalCountId = null);
public sealed record CashEntry(Guid Id, Guid OperationId, Guid ShiftId, Guid DocumentId,
    DateTimeOffset OccurredUtc, DateOnly BusinessDate, TenderKind Kind, long AmountMinor,
    string Category, string Reason, string Reference, Guid UserId);
public sealed record CashCount(Guid Id, Guid ShiftId, Guid UserId, DateTimeOffset OccurredUtc,
    long CountedMinor, string Denominations, string Reason,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? LedgerVersion = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? Revision = null);
public sealed record ReturnLine(Guid SaleLineId, Guid VariantId, int Quantity, long NetMinor,
    long TaxMinor, long TotalMinor, long UnitCostMicros, StockDisposition Condition, long GrossNetMinor = 0, long DiscountMinor = 0);
public sealed record ReturnRecord(Guid Id, Guid OperationId, string Number, Guid SaleId, Guid ShiftId,
    DateTimeOffset OccurredUtc, DateOnly BusinessDate, Guid UserId, string Reason,
    IReadOnlyList<ReturnLine> Lines, TenderKind RefundKind, string RefundReference, Guid? CreditId,
    Guid? ExchangeId = null)
{
    public long TotalMinor => Lines.Sum(line => line.TotalMinor);
}
public sealed record CustomerRecord(Guid Id, string Name, string Phone, string Email, string Preferences,
    string BillingName, string BillingReference, bool Active, DateTimeOffset CreatedUtc);
public sealed record LayawayLine(Guid VariantId, int Quantity, long UnitPriceMinor);
public sealed record LayawayDeposit(Guid OperationId, Guid ShiftId, long AmountMinor, DateTimeOffset OccurredUtc);
public sealed record LayawayRecord(Guid Id, Guid OperationId, Guid CustomerId, Guid LocationId,
    DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, LayawayStatus Status,
    IReadOnlyList<LayawayLine> Lines, IReadOnlyList<LayawayDeposit> Deposits, long TotalMinor,
    Guid? SaleId, string Reason, IReadOnlyList<SaleLine>? PriceSnapshot = null)
{
    public long DepositedMinor => Deposits.Sum(item => item.AmountMinor);
    public long RemainingMinor => TotalMinor - DepositedMinor;
}
public sealed record BalanceRecord(Guid Id, string Code, Guid? CustomerId, TenderKind Kind,
    long BalanceMinor, bool Active, DateTimeOffset CreatedUtc);
public sealed record BalanceEntry(Guid Id, Guid OperationId, Guid BalanceId, Guid DocumentId,
    long DeltaMinor, DateTimeOffset OccurredUtc, Guid UserId, string Reason);
public sealed record LoyaltyEntry(Guid Id, Guid CustomerId, Guid DocumentId, int Points,
    DateTimeOffset OccurredUtc, string Reason);
public sealed record PrintJob(Guid Id, Guid SaleId, Guid UserId, DateTimeOffset CreatedUtc,
    bool Copy, string Reason, string State, int Attempts, string LastError,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? RequestReason = null);
public sealed record ExternalOperation(Guid Id, Guid DocumentId, string Kind, string Provider,
    long AmountMinor, ExternalState State, string Reference, int Attempts, string LastError,
    DateTimeOffset UpdatedUtc);
public sealed record OperationResult(Guid Id, Guid UserId, string Kind, string Fingerprint,
    string ResultJson, DateTimeOffset OccurredUtc);
public sealed record SuspendedCart(Guid Id, Guid UserId, DateTimeOffset OccurredUtc, SaleRequestSnapshot Request);
public sealed record SaleRequestSnapshot(Guid LocationId, IReadOnlyList<CartLineSnapshot> Lines, Guid? CustomerId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long GlobalDiscountMinor = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int GlobalDiscountBasisPoints = 0);
public sealed record CartLineSnapshot(Guid VariantId, int Quantity,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long DiscountMinor = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int DiscountBasisPoints = 0);

/// <summary>Cálculos deterministas sin coma flotante. El residuo se asigna por resto y posición estable.</summary>
public static class MoneyMath
{
    public static long Round(decimal amount) => checked((long)decimal.Round(amount, 0, MidpointRounding.AwayFromZero));
    public static long[] Allocate(long amount, IReadOnlyList<long> weights)
    {
        if (amount < 0 || weights.Any(value => value < 0)) throw new PosException("amount", "El importe no puede ser negativo.");
        var total = weights.Sum();
        if (amount > total) throw new PosException("discount", "El descuento supera el importe de las líneas.");
        if (total == 0) return new long[weights.Count];
        var exact = weights.Select(value => (decimal)amount * value / total).ToArray();
        var allocated = exact.Select(value => checked((long)decimal.Floor(value))).ToArray();
        var remaining = amount - allocated.Sum();
        foreach (var index in Enumerable.Range(0, weights.Count).OrderByDescending(index => exact[index] - allocated[index]).ThenBy(index => index).Take(checked((int)remaining))) allocated[index]++;
        return allocated;
    }
    public static long Cumulative(long total, int returned, int quantity) =>
        returned == quantity ? total : checked((long)decimal.Floor((decimal)total * returned / quantity));
}
