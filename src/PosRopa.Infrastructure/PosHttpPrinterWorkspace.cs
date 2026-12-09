using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public sealed partial class PosHttpClient
{
    public Task<PrinterWorkspaceSnapshot> GetPrinterWorkspaceAsync(CancellationToken cancellationToken = default) => Get<PrinterWorkspaceSnapshot>("api/printer", cancellationToken);
    public Task<ServerAck> SavePrinterProfileAsync(PrinterProfile profile, CancellationToken cancellationToken = default) => Post<ServerAck>("api/printer/profile", profile, Guid.Empty, cancellationToken);
    public Task<PrintJob> PrintTicketAsync(TicketPrintCommand request, CancellationToken cancellationToken = default) => Post<PrintJob>("api/printer/ticket", request, request.OperationId, cancellationToken);
    public Task<ShiftPrintJob> PrintShiftClosureAsync(ShiftClosurePrintCommand request, CancellationToken cancellationToken = default) => Post<ShiftPrintJob>("api/printer/closure", request, request.OperationId, cancellationToken);
    public Task<ExternalOperation> PrintPrinterDiagnosticAsync(PrinterTestCommand request, CancellationToken cancellationToken = default) => Post<ExternalOperation>("api/printer/test", request, request.OperationId, cancellationToken);
    public Task<ExternalOperation> OpenDrawerAsync(DrawerOpenCommand request, CancellationToken cancellationToken = default) => Post<ExternalOperation>("api/printer/drawer", request, request.OperationId, cancellationToken);
}
