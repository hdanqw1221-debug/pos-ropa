namespace PosRopa.Domain;

/// <summary>Estado físico; únicamente Salable participa en disponibilidad para venta.</summary>
public enum InventoryCondition { Salable, Damaged, Review }
public enum PurchaseOrderStatus { Open, PartiallyReceived, Received, Cancelled }
public enum TransferStatus { Created, Dispatched, Received, Cancelled }
public enum PhysicalCountStatus { Open, Applied }

public sealed record InventoryLocation(Guid Id, Guid BranchId, string Name, string Kind);

/// <summary>Saldo materializado del libro. Tránsito no está incluido en Quantity.</summary>
public sealed record StockBalance(Guid VariantId, Guid LocationId, InventoryCondition Condition,
    int Quantity, int Reserved, int Transit, long Version)
{
    public int Available => Condition == InventoryCondition.Salable ? Quantity - Reserved : 0;
}

/// <summary>Asiento inmutable. El costo usa millonésimas de la unidad monetaria menor, nunca double.</summary>
/// <remarks>OperationId agrupa asientos de una operación; Id identifica un asiento y permite reintento exacto.
/// Revalue recalcula promedio únicamente para una incorporación externa positiva de unidades propias.</remarks>
public sealed record StockMovement(Guid Id, Guid OperationId, Guid VariantId, Guid LocationId,
    InventoryCondition Condition, int QuantityDelta, int ReservedDelta, int TransitDelta,
    long UnitCostMicros, bool Revalue, string Kind, string Reason, string Reference,
    DateTimeOffset OccurredUtc, Guid UserId, Guid BranchId);

public sealed record SupplierRecord(Guid Id, string Name, string Reference, string Phone, string Email, bool Active);
public sealed record PurchaseOrderLine(Guid Id, Guid VariantId, int Ordered, int Received, int Returned, long NetUnitCostMicros)
{
    public int Pending => Ordered - Received;
}
public sealed record PurchaseOrderRecord(Guid Id, Guid OperationId, Guid SupplierId, Guid BranchId,
    DateTimeOffset CreatedUtc, Guid UserId, PurchaseOrderStatus Status, IReadOnlyList<PurchaseOrderLine> Lines, long Version);
public sealed record TransferLine(Guid Id, Guid VariantId, int Quantity, int? ReceivedQuantity = null);
public sealed record StockTransferRecord(Guid Id, Guid OperationId, Guid BranchId, Guid OriginLocationId,
    Guid DestinationLocationId, TransferStatus Status, DateTimeOffset CreatedUtc, Guid UserId,
    IReadOnlyList<TransferLine> Lines, long Version);
public sealed record PhysicalCountLine(Guid VariantId, InventoryCondition Condition, int ExpectedQuantity,
    long ExpectedVersion, int? CountedQuantity = null);
public sealed record PhysicalCountRecord(Guid Id, Guid OperationId, Guid LocationId, Guid BranchId,
    DateTimeOffset CreatedUtc, Guid UserId, PhysicalCountStatus Status, IReadOnlyList<PhysicalCountLine> Lines, long Version);
public sealed record InventoryOperationRecord(Guid OperationId, string Kind, Guid UserId, string PayloadHash, string ResultJson);

/// <summary>Conversión y promedio explícitos; el promedio se redondea a un micro con mitades alejadas de cero.</summary>
public static class InventoryCost
{
    public const long MicrosPerMinor = 1_000_000;
    public static long FromAmount(decimal amount, int currencyScale)
    {
        if (amount < 0) throw new PosException("validation", "El costo no puede ser negativo.");
        try
        {
            var micros = amount * CatalogRules.Factor(currencyScale) * MicrosPerMinor;
            if (micros != decimal.Truncate(micros)) throw new PosException("validation", "El costo admite seis decimales adicionales a la moneda.");
            return checked((long)micros);
        }
        catch (OverflowException) { throw new PosException("validation", "El costo excede el límite permitido."); }
    }
    public static decimal ToAmount(long micros, int currencyScale) => micros / (decimal)MicrosPerMinor / CatalogRules.Factor(currencyScale);
    public static long Weighted(long oldCostMicros, long oldUnits, long incomingCostMicros, long incomingUnits)
    {
        if (oldUnits < 0 || incomingUnits <= 0 || oldCostMicros < 0 || incomingCostMicros < 0)
            throw new PosException("validation", "Cantidades o costos inválidos para promedio.");
        try
        {
            return checked((long)decimal.Round((oldCostMicros * (decimal)oldUnits + incomingCostMicros * (decimal)incomingUnits)
                / checked(oldUnits + incomingUnits), 0, MidpointRounding.AwayFromZero));
        }
        catch (OverflowException) { throw new PosException("validation", "El cálculo de costo excede el límite permitido."); }
    }
}
