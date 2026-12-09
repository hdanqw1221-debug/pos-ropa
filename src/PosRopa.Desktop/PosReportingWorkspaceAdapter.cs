using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

public sealed partial class PosOperationsUiAdapter
{
    public ReportingOptions GetReportingOptions() => service.GetReportingOptions();
    public ReportingWorkspaceResult GetReportingWorkspace(ReportingWorkspaceQuery query) => new(query,
        service.GetOperationsReport(query.Operations), service.GetInventoryReport(query.Inventory), service.GetPurchaseReport(query.Inventory), service.GetClosedShiftReport(query.Operations));
    public ReportDocumentDetail GetReportingDocument(Guid id) => service.GetReportDocument(id);
    public void ExportReportingWorkspace(string path, ReportingWorkspaceResult result)
    {
        service.AuthorizeReportExport(result.Operations.CostMinor is not null);
        new OperationsReportExporter().Write(path, result.Operations, result.Inventory, result.Purchases, result.Shifts, result.Query.Grouping);
        service.AuditExport("Instantánea detallada exportada", $"{result.Query.Operations.From:yyyy-MM-dd}/{result.Query.Operations.To:yyyy-MM-dd}");
    }
}
