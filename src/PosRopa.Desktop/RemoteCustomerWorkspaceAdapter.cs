using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

public sealed partial class RemoteOperationsUiAdapter
{
    public CustomerWorkspaceSnapshot GetCustomerWorkspace(Guid customerId) => Wait(client.GetCustomerWorkspaceAsync(customerId));
    public CustomerRecord SaveCustomerDetails(UiCustomerSaveRequest request) => Execute(request.OperationId, () => client.SaveCustomerAsync(new(request.OperationId, request.Customer)));
    public LayawayRecord AddCustomerDeposit(UiCustomerDepositRequest request) => Execute(request.OperationId, () => client.AddLayawayDepositAsync(request.LayawayId, new(request.OperationId, Minor(request.Amount), request.Kind, request.Reference)));
    public UiSaleReceipt DeliverCustomerLayaway(UiCustomerDeliveryRequest request)
    {
        var amount = Minor(request.Remaining);
        var sale = Execute(request.OperationId, () => client.CompleteLayawayAsync(request.LayawayId, new(request.OperationId, amount == 0 ? [] : [new(request.Kind, amount, amount, request.Reference)])));
        return new(sale.Id, sale.Number, Amount(sale.TotalMinor), Amount(sale.Payments.Sum(payment => payment.ChangeMinor)), "Entrega confirmada en el servidor central.");
    }
    public void CancelCustomerLayaway(UiCustomerCancellationRequest request) => Execute(request.OperationId, () => client.CancelLayawayAsync(request.LayawayId, new(request.OperationId, request.Reason, AsStoreCredit: request.AsStoreCredit)));
    public BalanceRecord? LookupCustomerBalance(string code) => Wait(client.FindBalanceAsync(code));
    public IReadOnlyList<BalanceEntry> GetCustomerBalanceHistory(Guid balanceId) => Wait(client.GetBalanceHistoryAsync(balanceId));
    public BalanceRecord IssueCustomerGift(UiCustomerGiftRequest request) => Execute(request.OperationId, () => client.IssueGiftAsync(new(request.OperationId, Minor(request.Amount), request.Reason, request.CustomerId)));
    public BalanceRecord RefundCustomerBalance(UiCustomerBalanceRefundRequest request) => Execute(request.OperationId, () => client.CancelBalanceAsync(request.BalanceId, new(request.OperationId, request.Reason)));
    public BalanceRecord RedeemCustomerLoyalty(UiCustomerLoyaltyRequest request) => Execute(request.OperationId, () => client.RedeemLoyaltyAsync(request.CustomerId, new(request.OperationId, request.Points)));
    public int ExpireCustomerLayaways(Guid operationId) => Execute(operationId, () => client.ExpireDueLayawaysAsync(new(operationId))).Count;
    public LoyaltyPolicy SaveCustomerLoyaltyPolicy(UiCustomerLoyaltyPolicyRequest request) => Execute(request.OperationId, () => client.SaveLoyaltyPolicyAsync(new(request.OperationId, new(request.Enabled, Minor(request.SpendPerPoint), Minor(request.CreditPerPoint)))));
}
