using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

public sealed partial class PosOperationsUiAdapter
{
    public InventoryWorkspaceSnapshot GetInventoryWorkspace(InventoryFilter filter) => new(service.GetInventory(filter),
        service.GetInventory(), service.GetSuppliers(), service.HasPermission(Permissions.CostsRead) ? service.GetPurchaseOrders() : [], service.GetStockTransfers(),
        service.HasPermission(Permissions.CostsRead) ? service.GetInventoryLedger() : []);
    public SupplierRecord CreateWorkspaceSupplier(Guid operationId, SupplierDraft draft) => service.CreateSupplier(operationId, draft);
    public SupplierRecord UpdateWorkspaceSupplier(Guid operationId, SupplierRecord supplier) => service.UpdateSupplier(operationId, supplier);
    public PurchaseOrderRecord CreateWorkspacePurchase(CreatePurchaseOrderRequest request) => service.CreatePurchaseOrder(request);
    public PurchaseOrderRecord ReceiveWorkspacePurchase(ReceivePurchaseRequest request) => service.ReceivePurchase(request);
    public PurchaseOrderRecord ReturnWorkspacePurchase(ReturnPurchaseRequest request) => service.ReturnPurchase(request);
    public PurchaseOrderRecord CancelWorkspacePurchase(Guid operationId, Guid id, long expectedVersion, string reason) => service.CancelPurchaseOrder(operationId, id, expectedVersion, reason);
    public StockTransferRecord CreateWorkspaceTransfer(TransferDraft request) => service.CreateStockTransfer(request);
    public StockTransferRecord DispatchWorkspaceTransfer(Guid operationId, Guid id, long expectedVersion) => service.DispatchStockTransfer(operationId, id, expectedVersion);
    public StockTransferRecord ReceiveWorkspaceTransfer(ReceiveTransferRequest request) => service.ReceiveStockTransfer(request);
    public StockTransferRecord CancelWorkspaceTransfer(Guid operationId, Guid id, long expectedVersion, string reason) => service.CancelStockTransfer(operationId, id, expectedVersion, reason);
    public StockBalance ChangeWorkspaceCondition(UiConditionChange request) => service.ChangeStockCondition(request.OperationId,
        request.VariantId, request.LocationId, request.From, request.To, request.Quantity, request.SourceVersion, request.TargetVersion, request.Reason);
    public StockBalance AdjustWorkspaceStock(UiWorkspaceAdjustment request) => service.AdjustStock(new(request.OperationId,
        request.VariantId, request.LocationId, request.Condition, request.QuantityDelta, request.ExpectedVersion, request.Reason, request.IncomingUnitCost));
}
