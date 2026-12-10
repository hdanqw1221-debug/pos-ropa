namespace PosRopa.Application;

/// <summary>Valores iniciales conservadores; no detectan firmware ni acreditan una impresión física.</summary>
public static class PeripheralPresets
{
    public static PrinterProfile T150Usb58(string windowsQueue) => new(
        Name: windowsQueue, Transport: PrinterTransport.WindowsRaw, PaperWidthMm: 58,
        EncodingName: "ibm850", EscPosCodePage: 2, FeedLines: 4, Cut: false);
}
