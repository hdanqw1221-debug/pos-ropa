using PosRopa.Application;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

public sealed partial class RemoteOperationsUiAdapter
{
    public ReportingOptions GetReportingOptions() => Wait(client.GetReportingOptionsAsync());
    public ReportingWorkspaceResult GetReportingWorkspace(ReportingWorkspaceQuery query) => new(query,
        Wait(client.GetReportAsync(query.Operations)), Wait(client.GetInventoryReportAsync(query.Inventory)), Wait(client.GetPurchaseReportAsync(query.Inventory)), Wait(client.GetClosedShiftReportAsync(query.Operations)));
    public ReportDocumentDetail GetReportingDocument(Guid id) => Wait(client.GetReportDocumentAsync(id));
    public void ExportReportingWorkspace(string path, ReportingWorkspaceResult result)
    {
        Wait(client.AuthorizeReportExportAsync(result.Operations.CostMinor is not null));
        new OperationsReportExporter().Write(path, result.Operations, result.Inventory, result.Purchases, result.Shifts, result.Query.Grouping);
        Wait(client.AuditReportExportAsync(new("Instantánea central detallada exportada", $"{result.Query.Operations.From:yyyy-MM-dd}/{result.Query.Operations.To:yyyy-MM-dd}")));
    }
}
