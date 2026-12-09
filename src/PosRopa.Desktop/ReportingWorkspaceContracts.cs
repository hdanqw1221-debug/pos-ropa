using PosRopa.Application;

namespace PosRopa.Desktop;

public interface IReportingWorkspaceAdapter
{
    ReportingOptions GetReportingOptions();
    ReportingWorkspaceResult GetReportingWorkspace(ReportingWorkspaceQuery query);
    ReportDocumentDetail GetReportingDocument(Guid id);
    void ExportReportingWorkspace(string path, ReportingWorkspaceResult result);
}
public sealed record ReportingWorkspaceQuery(ReportFilter Operations, InventoryReportFilter Inventory, ReportGrouping Grouping = ReportGrouping.Day);
public sealed record ReportingWorkspaceResult(ReportingWorkspaceQuery Query, OperationsReport Operations, InventoryReport Inventory,
    IReadOnlyList<PurchaseReportRow> Purchases, IReadOnlyList<ShiftReportRow> Shifts);
