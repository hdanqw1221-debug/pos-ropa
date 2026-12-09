using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public sealed record ReasonCommand(Guid OperationId, string Reason);
public sealed record LoyaltyRedeemCommand(Guid OperationId, int Points);
public sealed record LoyaltyPolicySaveCommand(Guid OperationId, LoyaltyPolicy Policy);
public sealed record ShiftClosureApprovalCommand(Guid OperationId, Guid CountId, long ExpectedLedgerVersion, string Reason);
public sealed record SupplierSaveCommand(Guid OperationId, SupplierRecord Supplier);
public sealed record StockConditionCommand(Guid OperationId, Guid VariantId, Guid LocationId,
    InventoryCondition From, InventoryCondition To, int Quantity, long ExpectedSourceVersion, long ExpectedTargetVersion, string Reason);

public sealed partial class PosHttpClient
{
    public Task<CustomerWorkspaceSnapshot> GetCustomerWorkspaceAsync(Guid id, CancellationToken cancellationToken = default) => Get<CustomerWorkspaceSnapshot>($"api/customers/{id:D}/workspace", cancellationToken);
    public Task<IReadOnlyList<BalanceEntry>> GetBalanceHistoryAsync(Guid id, CancellationToken cancellationToken = default) => Get<IReadOnlyList<BalanceEntry>>($"api/balances/{id:D}/history", cancellationToken);
    public Task<BalanceRecord> CancelBalanceAsync(Guid id, ReasonCommand request, CancellationToken cancellationToken = default) => Post<BalanceRecord>($"api/balances/{id:D}/cancel", request, request.OperationId, cancellationToken);
    public Task<BalanceRecord> RedeemLoyaltyAsync(Guid id, LoyaltyRedeemCommand request, CancellationToken cancellationToken = default) => Post<BalanceRecord>($"api/customers/{id:D}/loyalty/redeem", request, request.OperationId, cancellationToken);
    public Task<LoyaltyPolicy> SaveLoyaltyPolicyAsync(LoyaltyPolicySaveCommand request, CancellationToken cancellationToken = default) => Post<LoyaltyPolicy>("api/customers/loyalty/policy", request, request.OperationId, cancellationToken);
    public async Task<IReadOnlyList<Guid>> ExpireDueLayawaysAsync(OperationCommand request, CancellationToken cancellationToken = default) => await Post<IReadOnlyList<Guid>>("api/layaways/expire", request, request.OperationId, cancellationToken).ConfigureAwait(false);
    public Task<PurchaseOrderRecord> CancelPurchaseOrderAsync(Guid id, VersionedCommand request, CancellationToken cancellationToken = default) => Post<PurchaseOrderRecord>($"api/purchases/{id:D}/cancel", request, request.OperationId, cancellationToken);
    public Task<StockTransferRecord> CancelTransferAsync(Guid id, VersionedCommand request, CancellationToken cancellationToken = default) => Post<StockTransferRecord>($"api/transfers/{id:D}/cancel", request, request.OperationId, cancellationToken);
    public Task<StockBalance> ChangeStockConditionAsync(StockConditionCommand request, CancellationToken cancellationToken = default) => Post<StockBalance>("api/inventory/condition", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<StockMovement>> GetInventoryLedgerAsync(Guid? variantId = null, Guid? locationId = null, CancellationToken cancellationToken = default)
    {
        var query = string.Join("&", new[] { variantId is Guid v ? $"variantId={v:D}" : null, locationId is Guid l ? $"locationId={l:D}" : null }.Where(item => item is not null));
        return Get<IReadOnlyList<StockMovement>>(query.Length == 0 ? "api/inventory/ledger" : $"api/inventory/ledger?{query}", cancellationToken);
    }
    public Task<SupplierRecord> UpdateSupplierAsync(Guid id, SupplierSaveCommand request, CancellationToken cancellationToken = default) => Post<SupplierRecord>($"api/suppliers/{id:D}/update", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<PendingShiftClosure>> GetPendingShiftClosuresAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<PendingShiftClosure>>("api/shifts/pending-approval", cancellationToken);
    public Task<ShiftRecord> ApproveAndCloseShiftAsync(Guid shiftId, ShiftClosureApprovalCommand request, CancellationToken cancellationToken = default) => Post<ShiftRecord>($"api/shifts/{shiftId:D}/approve-close", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<ShiftCashEntryView>> GetShiftCashEntriesAsync(Guid shiftId, CancellationToken cancellationToken = default) => Get<IReadOnlyList<ShiftCashEntryView>>($"api/shifts/{shiftId:D}/entries", cancellationToken);
    public Task<IReadOnlyList<ReturnRecord>> GetReturnsAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<ReturnRecord>>("api/returns", cancellationToken);
    public Task<PosRuntimeState> GetPosRuntimeStateAsync(CancellationToken cancellationToken = default) => Get<PosRuntimeState>("api/pos/runtime", cancellationToken);
    public Task<TerminalDispatchLocationState> GetTerminalDispatchLocationAsync(CancellationToken cancellationToken = default) => Get<TerminalDispatchLocationState>("api/terminal/dispatch-location", cancellationToken);
    public Task<TerminalDispatchLocationState> SaveTerminalDispatchLocationAsync(TerminalDispatchLocationCommand request, CancellationToken cancellationToken = default) => Post<TerminalDispatchLocationState>("api/terminal/dispatch-location", request, Guid.Empty, cancellationToken);
    public Task<DiscountApproval> AuthorizeSupervisorDiscountAsync(DiscountAuthorizationCommand request, CancellationToken cancellationToken = default) => Post<DiscountApproval>("api/sales/authorize-discount", request, Guid.Empty, cancellationToken);
    public Task<ExchangeEstimate> QuoteExchangeAsync(ExchangeQuoteCommand request, CancellationToken cancellationToken = default) => Post<ExchangeEstimate>("api/exchanges/quote", request, Guid.Empty, cancellationToken);
    public Task<SaleRecord> ExchangeWithCreditAsync(ExchangeWithCreditCommand request, CancellationToken cancellationToken = default) => Post<SaleRecord>("api/exchanges", request, request.OperationId, cancellationToken);
}
