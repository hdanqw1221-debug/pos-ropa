using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

public sealed partial class PosOperationsUiAdapter
{
    public IReadOnlyList<PendingShiftClosure> GetWorkspacePendingClosures() => service.GetPendingShiftClosures();
    public ShiftRecord ApproveWorkspaceShiftClose(UiShiftApprovalRequest request) => service.ApproveAndCloseShift(request.OperationId, request.ShiftId, request.CountId, request.ExpectedLedgerVersion, request.Reason);
}
