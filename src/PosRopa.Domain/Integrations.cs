namespace PosRopa.Domain;

/// <summary>Intención durable anterior al cobro externo. Una aprobación externa puede existir sin venta local.</summary>
/// <remarks>RequestJson contiene únicamente la petición comercial, nunca PAN, CVV ni secretos del proveedor.
/// SaleId identifica aplicación local; CompensationId bloquea esa aplicación cuando comienza una reversión.</remarks>
public sealed record IntegratedPaymentRecord(Guid Id, Guid SaleOperationId, Guid UserId, Guid BranchId,
    Guid RegisterId, Guid TerminalId, long AmountMinor, string Currency, int CurrencyScale, string Provider,
    ExternalState State, bool ProviderApproved, string Reference, string RequestJson, string Fingerprint,
    int Attempts, Guid? SaleId, Guid? CompensationId, string LastError, DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

public sealed record PaymentCompensationRecord(Guid Id, Guid PaymentId, Guid UserId, string Reason,
    ExternalState State, string Reference, int Attempts, string LastError, DateTimeOffset UpdatedUtc);

/// <summary>Clave estable por versión del envío fiscal; corregir crea otra versión sin alterar la venta.</summary>
public sealed record FiscalDispatchRecord(Guid SaleId, Guid ProviderOperationId, int Revision,
    string BillingReference, int Attempts, DateTimeOffset UpdatedUtc);
public sealed record FiscalCorrectionRecord(Guid Id, Guid SaleId, Guid UserId, int Revision,
    string BillingReference, string Reason, DateTimeOffset OccurredUtc);
public sealed record IntegrationRetryRecord(Guid Id, Guid TargetId, Guid ProviderOperationId,
    bool Fiscal, bool Attempted, DateTimeOffset CreatedUtc);

public sealed record IntegratedAuthorization(Guid OperationId, long AmountMinor, string Currency, int CurrencyScale);
public sealed record IntegratedReversal(Guid OperationId, Guid AuthorizationOperationId, long AmountMinor, string Currency);

/// <summary>Resultado permitido del adaptador. Code es un código técnico, nunca un mensaje con datos sensibles.</summary>
public sealed record ProviderResult(ExternalState State, string Reference, string Code = "");
public sealed record FiscalLineSnapshot(string Sku, string Description, int Quantity, long UnitPriceMinor,
    long DiscountMinor, long NetMinor, long TaxMinor, long TotalMinor, string TaxProfile, int TaxBasisPoints);
public sealed record FiscalProviderRequest(Guid OperationId, Guid SaleId, string Number, int Revision,
    string CountryCode, string Currency, int CurrencyScale, DateTimeOffset OccurredUtc, string BillingReference,
    IReadOnlyList<FiscalLineSnapshot> Lines, long NetMinor, long TaxMinor, long TotalMinor);
