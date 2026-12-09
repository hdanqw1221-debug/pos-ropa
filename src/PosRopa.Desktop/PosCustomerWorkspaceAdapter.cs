using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

public sealed partial class PosOperationsUiAdapter
{
    public CustomerWorkspaceSnapshot GetCustomerWorkspace(Guid customerId) => service.GetCustomerWorkspace(customerId);
    public CustomerRecord SaveCustomerDetails(UiCustomerSaveRequest request) => service.SaveCustomer(request.OperationId, request.Customer);
    public LayawayRecord AddCustomerDeposit(UiCustomerDepositRequest request) => service.AddLayawayDeposit(request.OperationId, request.LayawayId, Minor(request.Amount), request.Kind, request.Reference);
    public UiSaleReceipt DeliverCustomerLayaway(UiCustomerDeliveryRequest request)
    {
        var amount = Minor(request.Remaining);
        var sale = service.CompleteLayaway(request.OperationId, request.LayawayId, amount == 0 ? [] : [new(request.Kind, amount, amount, request.Reference)]);
        return new(sale.Id, sale.Number, Amount(sale.TotalMinor), Amount(sale.Payments.Sum(payment => payment.ChangeMinor)), "Entrega confirmada; los abonos previos se aplicaron una vez.");
    }
    public void CancelCustomerLayaway(UiCustomerCancellationRequest request) => service.CancelLayaway(request.OperationId, request.LayawayId, request.Reason, asStoreCredit: request.AsStoreCredit);
    public BalanceRecord? LookupCustomerBalance(string code) => service.FindBalance(code);
    public IReadOnlyList<BalanceEntry> GetCustomerBalanceHistory(Guid balanceId) => service.ListBalanceHistory(balanceId);
    public BalanceRecord IssueCustomerGift(UiCustomerGiftRequest request) => service.IssueGiftCard(request.OperationId, Minor(request.Amount), request.Reason, request.CustomerId);
    public BalanceRecord RefundCustomerBalance(UiCustomerBalanceRefundRequest request) => service.CancelBalance(request.OperationId, request.BalanceId, request.Reason);
    public BalanceRecord RedeemCustomerLoyalty(UiCustomerLoyaltyRequest request) => service.RedeemLoyalty(request.OperationId, request.CustomerId, request.Points);
    public int ExpireCustomerLayaways(Guid operationId) => service.ExpireDueLayaways(operationId).Count;
    public LoyaltyPolicy SaveCustomerLoyaltyPolicy(UiCustomerLoyaltyPolicyRequest request) => service.SaveLoyaltyPolicy(request.OperationId, new(request.Enabled, Minor(request.SpendPerPoint), Minor(request.CreditPerPoint)));
}
