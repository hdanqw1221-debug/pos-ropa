using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Perfil e intentos de periféricos locales o alojados en el servidor, separados de los cobros.</summary>
public interface IPrinterWorkspaceAdapter
{
    PrinterWorkspaceSnapshot GetPrinterWorkspace();
    void SaveWorkspacePrinterProfile(PrinterProfile profile);
    ExternalOperation TestWorkspacePrinter(Guid operationId);
    PrintJob PrintWorkspaceTicket(TicketPrintCommand request);
    ShiftPrintJob PrintWorkspaceClosure(ShiftClosurePrintCommand request);
    ExternalOperation OpenWorkspaceDrawer(DrawerOpenCommand request);
}
