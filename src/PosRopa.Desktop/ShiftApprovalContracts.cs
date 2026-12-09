using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

public interface IShiftApprovalAdapter
{
    IReadOnlyList<PendingShiftClosure> GetWorkspacePendingClosures();
    ShiftRecord ApproveWorkspaceShiftClose(UiShiftApprovalRequest request);
}
public sealed record UiShiftApprovalRequest(Guid OperationId, Guid ShiftId, Guid CountId, long ExpectedLedgerVersion, string Reason);
