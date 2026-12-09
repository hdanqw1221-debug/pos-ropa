using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Casos de uso de clientes y saldos compartidos por la caja local y el cliente central.</summary>
public interface ICustomerWorkspaceAdapter
{
    CustomerWorkspaceSnapshot GetCustomerWorkspace(Guid customerId);
    CustomerRecord SaveCustomerDetails(UiCustomerSaveRequest request);
    LayawayRecord AddCustomerDeposit(UiCustomerDepositRequest request);
    UiSaleReceipt DeliverCustomerLayaway(UiCustomerDeliveryRequest request);
    void CancelCustomerLayaway(UiCustomerCancellationRequest request);
    BalanceRecord? LookupCustomerBalance(string code);
    IReadOnlyList<BalanceEntry> GetCustomerBalanceHistory(Guid balanceId);
    BalanceRecord IssueCustomerGift(UiCustomerGiftRequest request);
    BalanceRecord RefundCustomerBalance(UiCustomerBalanceRefundRequest request);
    BalanceRecord RedeemCustomerLoyalty(UiCustomerLoyaltyRequest request);
    int ExpireCustomerLayaways(Guid operationId);
    LoyaltyPolicy SaveCustomerLoyaltyPolicy(UiCustomerLoyaltyPolicyRequest request);
}

public sealed record UiCustomerSaveRequest(Guid OperationId, CustomerRecord Customer);
public sealed record UiCustomerDepositRequest(Guid OperationId, Guid LayawayId, decimal Amount, TenderKind Kind, string Reference);
public sealed record UiCustomerDeliveryRequest(Guid OperationId, Guid LayawayId, decimal Remaining, TenderKind Kind, string Reference);
public sealed record UiCustomerCancellationRequest(Guid OperationId, Guid LayawayId, string Reason, bool AsStoreCredit);
public sealed record UiCustomerGiftRequest(Guid OperationId, decimal Amount, string Reason, Guid? CustomerId);
public sealed record UiCustomerBalanceRefundRequest(Guid OperationId, Guid BalanceId, string Reason);
public sealed record UiCustomerLoyaltyRequest(Guid OperationId, Guid CustomerId, int Points);
public sealed record UiCustomerLoyaltyPolicyRequest(Guid OperationId, bool Enabled, decimal SpendPerPoint, decimal CreditPerPoint);
