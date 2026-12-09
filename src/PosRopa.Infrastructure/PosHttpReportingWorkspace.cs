using PosRopa.Application;

namespace PosRopa.Infrastructure;

public sealed partial class PosHttpClient
{
    public Task<ReportingOptions> GetReportingOptionsAsync(CancellationToken cancellationToken = default) =>
        Get<ReportingOptions>("api/reports/options", cancellationToken);
    public Task<ReportDocumentDetail> GetReportDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        Get<ReportDocumentDetail>($"api/reports/documents/{documentId}", cancellationToken);
    public Task<IReadOnlyList<ShiftReportRow>> GetClosedShiftReportAsync(ReportFilter filter, CancellationToken cancellationToken = default) =>
        Post<IReadOnlyList<ShiftReportRow>>("api/reports/shifts", filter, Guid.Empty, cancellationToken);
    public Task<ServerAck> AuthorizeReportExportAsync(bool includesCosts, CancellationToken cancellationToken = default) =>
        Post<ServerAck>("api/reports/authorize-export", new ReportExportAuthorization(includesCosts), Guid.Empty, cancellationToken);
}
