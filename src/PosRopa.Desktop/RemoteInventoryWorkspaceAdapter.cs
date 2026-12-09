using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

public sealed partial class RemoteOperationsUiAdapter
{
    public InventoryWorkspaceSnapshot GetInventoryWorkspace(InventoryFilter filter) => new(Wait(client.GetInventoryAsync(filter)),
        Wait(client.GetInventoryAsync()), Wait(client.GetSuppliersAsync()), Has(Permissions.CostsRead) ? Wait(client.GetPurchaseOrdersAsync()) : [], Wait(client.GetTransfersAsync()),
        Has(Permissions.CostsRead) ? Wait(client.GetInventoryLedgerAsync()) : []);
    public SupplierRecord CreateWorkspaceSupplier(Guid operationId, SupplierDraft draft) => Execute(operationId, () => client.CreateSupplierAsync(new(operationId, draft)));
    public SupplierRecord UpdateWorkspaceSupplier(Guid operationId, SupplierRecord supplier) => Execute(operationId, () => client.UpdateSupplierAsync(supplier.Id, new(operationId, supplier)));
    public PurchaseOrderRecord CreateWorkspacePurchase(CreatePurchaseOrderRequest request) => Execute(request.OperationId, () => client.CreatePurchaseOrderAsync(request));
    public PurchaseOrderRecord ReceiveWorkspacePurchase(ReceivePurchaseRequest request) => Execute(request.OperationId, () => client.ReceivePurchaseAsync(request));
    public PurchaseOrderRecord ReturnWorkspacePurchase(ReturnPurchaseRequest request) => Execute(request.OperationId, () => client.ReturnPurchaseAsync(request));
    public PurchaseOrderRecord CancelWorkspacePurchase(Guid operationId, Guid id, long expectedVersion, string reason) => Execute(operationId, () => client.CancelPurchaseOrderAsync(id, new(operationId, expectedVersion, reason)));
    public StockTransferRecord CreateWorkspaceTransfer(TransferDraft request) => Execute(request.OperationId, () => client.CreateTransferAsync(request));
    public StockTransferRecord DispatchWorkspaceTransfer(Guid operationId, Guid id, long expectedVersion) => Execute(operationId, () => client.DispatchTransferAsync(id, new(operationId, expectedVersion)));
    public StockTransferRecord ReceiveWorkspaceTransfer(ReceiveTransferRequest request) => Execute(request.OperationId, () => client.ReceiveTransferAsync(request));
    public StockTransferRecord CancelWorkspaceTransfer(Guid operationId, Guid id, long expectedVersion, string reason) => Execute(operationId, () => client.CancelTransferAsync(id, new(operationId, expectedVersion, reason)));
    public StockBalance ChangeWorkspaceCondition(UiConditionChange request) => Execute(request.OperationId, () => client.ChangeStockConditionAsync(new(request.OperationId,
        request.VariantId, request.LocationId, request.From, request.To, request.Quantity, request.SourceVersion, request.TargetVersion, request.Reason)));
    public StockBalance AdjustWorkspaceStock(UiWorkspaceAdjustment request) => Execute(request.OperationId, () => client.AdjustStockAsync(new(request.OperationId,
        request.VariantId, request.LocationId, request.Condition, request.QuantityDelta, request.ExpectedVersion, request.Reason, request.IncomingUnitCost)));
}
