using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

public sealed partial class RemoteOperationsUiAdapter
{
    public PrinterWorkspaceSnapshot GetPrinterWorkspace() => Wait(client.GetPrinterWorkspaceAsync());
    public void SaveWorkspacePrinterProfile(PrinterProfile profile) => Wait(client.SavePrinterProfileAsync(profile));
    public ExternalOperation TestWorkspacePrinter(Guid operationId) => Execute(operationId, () => client.PrintPrinterDiagnosticAsync(new(operationId)));
    public PrintJob PrintWorkspaceTicket(TicketPrintCommand request) => Execute(request.OperationId, () => client.PrintTicketAsync(request));
    public ShiftPrintJob PrintWorkspaceClosure(ShiftClosurePrintCommand request) => Execute(request.OperationId, () => client.PrintShiftClosureAsync(request));
    public ExternalOperation OpenWorkspaceDrawer(DrawerOpenCommand request) => Execute(request.OperationId, () => client.OpenDrawerAsync(request));
}
