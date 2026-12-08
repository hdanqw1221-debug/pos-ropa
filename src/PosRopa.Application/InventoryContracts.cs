using PosRopa.Domain;

namespace PosRopa.Application;

public partial interface IPosData
{
    /// <summary>Lista ubicaciones persistidas; el caso de uso debe filtrar la sucursal y comprobar permisos.</summary>
    IReadOnlyList<InventoryLocation> ListLocations();
    /// <summary>Lee el saldo; si aún no tiene asientos devuelve cantidades y versión cero.</summary>
    StockBalance GetStockBalance(Guid variantId, Guid locationId, InventoryCondition condition);
    IReadOnlyList<StockBalance> GetStockBalances();
    /// <summary>Agrega un asiento inmutable y actualiza saldo y promedio dentro de la unidad de trabajo activa.</summary>
    /// <param name="movement">Asiento con identidad propia, operación común, actor, motivo y costo en micros.</param>
    /// <param name="expectedVersion">Versión observada; null permite que el caso transaccional use el saldo recién leído.</param>
    /// <returns>Saldo actualizado. Repetir el mismo Id y contenido no agrega otro asiento.</returns>
    /// <exception cref="PosException">stock_changed, insufficient_stock, operation_reused o datos inválidos.</exception>
    /// <remarks>El llamador autoriza el caso de uso. El almacén serializa escritores antes de leer el saldo.
    /// Un Id ya usado con contenido distinto se rechaza. OperationId agrupa varios asientos, no identifica uno solo.</remarks>
    StockBalance ApplyStockMovement(StockMovement movement, long? expectedVersion = null);
    /// <summary>Consulta el libro con costos; requiere autorización expresa antes de exponerlo al operador.</summary>
    IReadOnlyList<StockMovement> ListStockMovements(Guid? variantId = null, Guid? locationId = null);
    /// <summary>Promedio por variante y sucursal; usa el costo inicial mientras no haya una entrada valorada.</summary>
    long GetAverageCostMicros(Guid variantId, Guid branchId);
    IReadOnlyList<SupplierRecord> ListSuppliers();
    void SaveSupplier(SupplierRecord supplier);
    PurchaseOrderRecord? GetPurchaseOrder(Guid id);
    IReadOnlyList<PurchaseOrderRecord> ListPurchaseOrders();
    void SavePurchaseOrder(PurchaseOrderRecord order, long? expectedVersion);
    StockTransferRecord? GetStockTransfer(Guid id);
    IReadOnlyList<StockTransferRecord> ListStockTransfers();
    void SaveStockTransfer(StockTransferRecord transfer, long? expectedVersion);
    PhysicalCountRecord? GetPhysicalCount(Guid id);
    IReadOnlyList<PhysicalCountRecord> ListPhysicalCounts();
    void SavePhysicalCount(PhysicalCountRecord count, long? expectedVersion);
    InventoryOperationRecord? GetInventoryOperation(Guid operationId);
    void AddInventoryOperation(InventoryOperationRecord operation);
}

public sealed record SupplierDraft(string Name, string Reference = "", string Phone = "", string Email = "");
public sealed record PurchaseLineDraft(Guid VariantId, int Quantity, decimal UnitCost, decimal DiscountPercent = 0);
public sealed record CreatePurchaseOrderRequest(Guid OperationId, Guid SupplierId, IReadOnlyList<PurchaseLineDraft> Lines);
public sealed record ReceivePurchaseLine(Guid LineId, int Quantity);
public sealed record ReceivePurchaseRequest(Guid OperationId, Guid PurchaseOrderId, long ExpectedVersion,
    Guid LocationId, IReadOnlyList<ReceivePurchaseLine> Lines, string Reference);
public sealed record ReturnPurchaseRequest(Guid OperationId, Guid PurchaseOrderId, long ExpectedVersion,
    Guid LocationId, IReadOnlyList<ReceivePurchaseLine> Lines, string Reason);
public sealed record StockAdjustmentRequest(Guid OperationId, Guid VariantId, Guid LocationId,
    InventoryCondition Condition, int QuantityDelta, long ExpectedVersion, string Reason,
    decimal? IncomingUnitCost = null);
public sealed record TransferDraft(Guid OperationId, Guid OriginLocationId, Guid DestinationLocationId,
    IReadOnlyList<TransferLineDraft> Lines);
public sealed record TransferLineDraft(Guid VariantId, int Quantity);
public sealed record ReceiveTransferLine(Guid LineId, int ReceivedQuantity);
public sealed record ReceiveTransferRequest(Guid OperationId, Guid TransferId, long ExpectedVersion,
    IReadOnlyList<ReceiveTransferLine> Lines, string Reason);
public sealed record PhysicalCountDraft(Guid OperationId, Guid LocationId, IReadOnlyList<Guid> VariantIds,
    InventoryCondition Condition = InventoryCondition.Salable);
public sealed record CountedLine(Guid VariantId, InventoryCondition Condition, int Quantity);
public sealed record ApplyPhysicalCountRequest(Guid OperationId, Guid CountId, long ExpectedVersion,
    IReadOnlyList<CountedLine> Lines, string Reason);
public sealed record InventoryStockItem(Guid VariantId, string Sku, string Name, string Category, string Size,
    string Color, Guid LocationId, string Location, InventoryCondition Condition, int Quantity,
    int Reserved, int Available, int Transit, int MinimumStock, long Version, decimal? AverageUnitCost);
public sealed record InventoryFilter(Guid? LocationId = null, string Category = "", string Size = "", string Color = "",
    bool OnlyBelowMinimum = false);
