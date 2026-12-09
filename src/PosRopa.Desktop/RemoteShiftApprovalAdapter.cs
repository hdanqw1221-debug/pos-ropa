using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

public sealed partial class RemoteOperationsUiAdapter
{
    public IReadOnlyList<PendingShiftClosure> GetWorkspacePendingClosures() => Wait(client.GetPendingShiftClosuresAsync());
    public ShiftRecord ApproveWorkspaceShiftClose(UiShiftApprovalRequest request) => Execute(request.OperationId, () => client.ApproveAndCloseShiftAsync(request.ShiftId, new(request.OperationId, request.CountId, request.ExpectedLedgerVersion, request.Reason)));
}
