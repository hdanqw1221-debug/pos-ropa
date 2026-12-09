using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

public sealed partial class PosOperationsUiAdapter
{
    public PrinterWorkspaceSnapshot GetPrinterWorkspace() => service.GetPrinterWorkspace();
    public void SaveWorkspacePrinterProfile(PrinterProfile profile) => service.SavePrinterProfile(profile);
    public ExternalOperation TestWorkspacePrinter(Guid operationId) => service.PrintPrinterDiagnostic(operationId);
    public PrintJob PrintWorkspaceTicket(TicketPrintCommand request) => service.PrintTicket(request.OperationId, request.SaleId, request.Copy, request.Reason);
    public ShiftPrintJob PrintWorkspaceClosure(ShiftClosurePrintCommand request) => service.PrintShiftClosure(request.OperationId, request.ShiftId, request.Copy, request.Reason);
    public ExternalOperation OpenWorkspaceDrawer(DrawerOpenCommand request) => service.OpenDrawer(request.OperationId, request.Reason);
}
