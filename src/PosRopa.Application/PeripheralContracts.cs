using System.Text.Json.Serialization;

namespace PosRopa.Application;

public enum PrinterTransport { Simulated, WindowsRaw, Tcp }
public enum PrinterDeliveryState { Simulated, SpoolAccepted, Uncertain }

/// <summary>Perfil explícito de transporte y dialecto ESC/POS; requiere validación con el equipo real.</summary>
public sealed record PrinterProfile(
    string Name = "Impresora simulada",
    PrinterTransport Transport = PrinterTransport.Simulated,
    int PaperWidthMm = 80,
    string EncodingName = "ibm850",
    int EscPosCodePage = 2,
    string Host = "",
    int Port = 9100,
    int TimeoutMilliseconds = 3000,
    int FeedLines = 3,
    bool Cut = true,
    string? TicketCode128 = null);

/// <summary>El estado confirma simulación o aceptación por cola; nunca confirma papel impreso.</summary>
public sealed record PrinterResult(PrinterDeliveryState State, string Reference, string Message);

/// <summary>Intento durable de comprobante de cierre; Content conserva representación y metadatos históricos.</summary>
public sealed record ShiftPrintJob(Guid Id, Guid ShiftId, Guid UserId, DateTimeOffset CreatedUtc,
    bool Copy, string Reason, string State, int Attempts, string LastError, string Content,
    DateTimeOffset? LastAttemptUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RequestReason = null);

/// <summary>Duraciones en milisegundos pares, entre 2 y 510; pin 2 o 5 del conector compatible.</summary>
public sealed record DrawerPulse(int Pin = 2, int OnMilliseconds = 100, int OffMilliseconds = 100);

/// <summary>Envía un intento de impresión. La persistencia del intento y la autorización pertenecen al caso de uso.</summary>
public interface IReceiptPrinter
{
    /// <remarks>Una respuesta incierta se consulta o revisa antes de repetir; repetir puede imprimir otra copia.</remarks>
    PrinterResult Print(string content, PrinterProfile profile);
}

/// <summary>Acción independiente: imprimir o reimprimir nunca genera implícitamente un pulso de cajón.</summary>
public interface IDrawerController
{
    PrinterResult Pulse(PrinterProfile profile, DrawerPulse pulse);
}
