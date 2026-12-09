using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Casos de uso completos de compras y movimientos, compartidos por escritorio local y central.</summary>
public interface IInventoryWorkspaceAdapter
{
    InventoryWorkspaceSnapshot GetInventoryWorkspace(InventoryFilter filter);
    SupplierRecord CreateWorkspaceSupplier(Guid operationId, SupplierDraft draft);
    SupplierRecord UpdateWorkspaceSupplier(Guid operationId, SupplierRecord supplier);
    PurchaseOrderRecord CreateWorkspacePurchase(CreatePurchaseOrderRequest request);
    PurchaseOrderRecord ReceiveWorkspacePurchase(ReceivePurchaseRequest request);
    PurchaseOrderRecord ReturnWorkspacePurchase(ReturnPurchaseRequest request);
    PurchaseOrderRecord CancelWorkspacePurchase(Guid operationId, Guid id, long expectedVersion, string reason);
    StockTransferRecord CreateWorkspaceTransfer(TransferDraft request);
    StockTransferRecord DispatchWorkspaceTransfer(Guid operationId, Guid id, long expectedVersion);
    StockTransferRecord ReceiveWorkspaceTransfer(ReceiveTransferRequest request);
    StockTransferRecord CancelWorkspaceTransfer(Guid operationId, Guid id, long expectedVersion, string reason);
    StockBalance ChangeWorkspaceCondition(UiConditionChange request);
    StockBalance AdjustWorkspaceStock(UiWorkspaceAdjustment request);
}

/// <summary>Instantánea autorizada: el costo es nulo y no se incluyen compras ni libro si falta costos.consultar.</summary>
public sealed record InventoryWorkspaceSnapshot(IReadOnlyList<InventoryStockItem> Stock,
    IReadOnlyList<InventoryStockItem> AllStock, IReadOnlyList<SupplierRecord> Suppliers,
    IReadOnlyList<PurchaseOrderRecord> Purchases, IReadOnlyList<StockTransferRecord> Transfers,
    IReadOnlyList<StockMovement>? Ledger = null);
public sealed record UiConditionChange(Guid OperationId, Guid VariantId, Guid LocationId,
    InventoryCondition From, InventoryCondition To, int Quantity, long SourceVersion, long TargetVersion, string Reason);
public sealed record UiWorkspaceAdjustment(Guid OperationId, Guid VariantId, Guid LocationId,
    InventoryCondition Condition, int QuantityDelta, long ExpectedVersion, decimal? IncomingUnitCost, string Reason);
