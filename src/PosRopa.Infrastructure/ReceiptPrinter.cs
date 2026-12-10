using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

/// <summary>Construye un dialecto ESC/POS básico sin permitir comandos dentro del texto del recibo.</summary>
public static class EscPosEncoder
{
    public static void Validate(PrinterProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!Enum.IsDefined(profile.Transport) || profile.PaperWidthMm is not (58 or 80) ||
            profile.EscPosCodePage is < 0 or > 255 || profile.FeedLines is < 0 or > 8 ||
            profile.TimeoutMilliseconds is < 100 or > 30000 || string.IsNullOrWhiteSpace(profile.Name) ||
            profile.Name.Length > 200 || profile.Name.Any(char.IsControl))
            throw new PosException("printer_profile", "Revisa el nombre, papel de 58/80 mm, tabla, avance y tiempo de espera de la impresora.");
        if (profile.Transport == PrinterTransport.Tcp &&
            (profile.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(profile.Host) ||
             profile.Host.Length > 253 || profile.Host.Any(char.IsWhiteSpace) ||
             (Uri.CheckHostName(profile.Host) == UriHostNameType.Unknown && !IPAddress.TryParse(profile.Host, out _))))
            throw new PosException("printer_profile", "Especifica un host TCP y puerto válidos, sin esquema ni ruta.");
        _ = GetEncoding(profile);
    }

    /// <summary>Inicializa, selecciona tabla, imprime texto y código opcional, avanza y corta; no incluye ESC p.</summary>
    public static byte[] Receipt(string content, PrinterProfile profile)
    {
        Validate(profile);
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length > 200000 || content.Any(value => char.IsControl(value) && value is not ('\r' or '\n' or '\t')))
            throw new PosException("printer_content", "El recibo contiene caracteres de control o supera el tamaño permitido.");
        using var bytes = new MemoryStream();
        bytes.Write([0x1b, 0x40, 0x1b, 0x74, (byte)profile.EscPosCodePage]);
        bytes.Write([0x1b, 0x21, 0x00, 0x1d, 0x21, 0x00]); // Fuente normal: evita ancho/alto heredados en papel estrecho.
        var encoding = GetEncoding(profile);
        var columns = profile.PaperWidthMm == 58 ? 32 : 48;
        try
        {
            foreach (var line in content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\t", "    ", StringComparison.Ordinal).Split('\n'))
            {
                if (line.Length == 0) bytes.WriteByte(0x0a);
                for (var offset = 0; offset < line.Length; offset += columns)
                {
                    bytes.Write(encoding.GetBytes(line.Substring(offset, Math.Min(columns, line.Length - offset))));
                    bytes.WriteByte(0x0a);
                }
            }
        }
        catch (EncoderFallbackException)
        {
            throw new PosException("printer_encoding", "El texto contiene caracteres que no admite la codificación configurada.");
        }
        if (!string.IsNullOrEmpty(profile.TicketCode128)) WriteBarcode(bytes, profile.TicketCode128, profile.PaperWidthMm);
        bytes.Write([0x1b, 0x64, (byte)profile.FeedLines]);
        if (profile.Cut) bytes.Write([0x1d, 0x56, 0x01]);
        return bytes.ToArray();
    }

    public static byte[] Drawer(PrinterProfile profile, DrawerPulse pulse)
    {
        Validate(profile);
        ArgumentNullException.ThrowIfNull(pulse);
        if (pulse.Pin is not (2 or 5) || pulse.OnMilliseconds is < 2 or > 510 ||
            pulse.OffMilliseconds is < 2 or > 510 || pulse.OnMilliseconds % 2 != 0 || pulse.OffMilliseconds % 2 != 0)
            throw new PosException("drawer_profile", "El pulso requiere pin 2/5 y duraciones pares entre 2 y 510 ms.");
        return [0x1b, 0x70, (byte)(pulse.Pin == 2 ? 0 : 1), (byte)(pulse.OnMilliseconds / 2), (byte)(pulse.OffMilliseconds / 2)];
    }

    private static Encoding GetEncoding(PrinterProfile profile)
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding = Encoding.GetEncoding(profile.EncodingName, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            if (!encoding.IsSingleByte) throw new ArgumentException("Se necesita una tabla de un byte.");
            return encoding;
        }
        catch (ArgumentException)
        {
            throw new PosException("printer_encoding", "Selecciona una codificación de un byte compatible con la tabla ESC/POS del equipo.");
        }
    }

    private static void WriteBarcode(Stream stream, string code, int width)
    {
        if (code.Length > 80 || code.Any(value => value is < ' ' or > '~'))
            throw new PosException("printer_barcode", "El código del ticket debe contener hasta 80 caracteres ASCII imprimibles.");
        var numeric = code.Length % 2 == 0 && code.All(char.IsAsciiDigit);
        var symbols = numeric ? code.Length / 2 : code.Length;
        if ((symbols * 11 + 55) * 2 > (width == 58 ? 384 : 576))
            throw new PosException("printer_barcode", "El código Code128 supera el ancho del papel. Usa un identificador más corto.");
        byte[] data;
        if (numeric)
        {
            data = new byte[2 + code.Length / 2]; data[0] = (byte)'{'; data[1] = (byte)'C';
            for (var index = 0; index < code.Length; index += 2) data[2 + index / 2] = (byte)((code[index] - '0') * 10 + code[index + 1] - '0');
        }
        else data = Encoding.ASCII.GetBytes("{B" + code.Replace("{", "{{", StringComparison.Ordinal));
        stream.Write([0x1d, 0x48, 0x02, 0x1d, 0x68, 0x40, 0x1d, 0x77, 0x02, 0x1d, 0x6b, 73, checked((byte)data.Length)]);
        stream.Write(data); stream.WriteByte(0x0a);
    }
}

/// <summary>Adaptadores TCP y cola RAW de Windows; deben ejecutarse fuera del hilo de interfaz.</summary>
/// <remarks>La cola confirma aceptación del trabajo, no papel. TCP carece de acuse de impresión y queda incierto.</remarks>
public sealed class ReceiptPrinter : IReceiptPrinter, IDrawerController
{
    public PrinterResult Print(string content, PrinterProfile profile) => Send(EscPosEncoder.Receipt(content, profile), profile, "Ticket POS Ropa");
    public PrinterResult Pulse(PrinterProfile profile, DrawerPulse pulse) => Send(EscPosEncoder.Drawer(profile, pulse), profile, "Pulso autorizado POS Ropa");

    private static PrinterResult Send(byte[] bytes, PrinterProfile profile, string title) => profile.Transport switch
    {
        PrinterTransport.Simulated => new(PrinterDeliveryState.Simulated, Guid.NewGuid().ToString("N"), "Simulación: no se ha enviado nada a hardware."),
        PrinterTransport.Tcp => SendTcp(bytes, profile),
        PrinterTransport.WindowsRaw => OperatingSystem.IsWindows() ? SendWindows(bytes, profile, title) :
            throw new PosException("printer_platform", "La cola RAW requiere Windows."),
        _ => throw new PosException("printer_profile", "Transporte de impresión desconocido.")
    };

    private static PrinterResult SendTcp(byte[] bytes, PrinterProfile profile)
    {
        using var client = new TcpClient();
        using var deadline = new CancellationTokenSource(profile.TimeoutMilliseconds);
        var attempted = false;
        try
        {
            client.ConnectAsync(profile.Host, profile.Port, deadline.Token).AsTask().GetAwaiter().GetResult();
            using var stream = client.GetStream();
            attempted = true;
            stream.WriteAsync(bytes, deadline.Token).AsTask().GetAwaiter().GetResult();
            return new(PrinterDeliveryState.Uncertain, $"tcp:{Guid.NewGuid():N}", "Bytes enviados por TCP; el protocolo no confirma impresión física. Revisa el equipo antes de repetir.");
        }
        catch (Exception exception) when (exception is SocketException or IOException or OperationCanceledException)
        {
            if (attempted) return new(PrinterDeliveryState.Uncertain, $"tcp:{Guid.NewGuid():N}", "La conexión terminó durante el envío; puede haberse impreso parcial o totalmente. Revisa el equipo.");
            throw new PosException("printer_connect", "No se pudo conectar con la impresora dentro del plazo. No se inició el envío.");
        }
    }

    private static PrinterResult SendWindows(byte[] bytes, PrinterProfile profile, string title)
    {
        if (!Native.OpenPrinter(profile.Name, out var handle, IntPtr.Zero))
            throw new PosException("printer_open", $"No se pudo abrir la cola de impresión (Windows {Marshal.GetLastWin32Error()}).");
        using (handle)
        {
            var info = new Native.DocInfo { DocumentName = title, DataType = "RAW" };
            var job = Native.StartDocPrinter(handle, 1, info);
            if (job == 0) throw new PosException("printer_queue", $"La cola rechazó el trabajo (Windows {Marshal.GetLastWin32Error()}).");
            var reference = $"windows:{job}";
            var completed = false;
            try
            {
                if (!Native.StartPagePrinter(handle) || !Native.WritePrinter(handle, bytes, bytes.Length, out var written) || written != bytes.Length ||
                    !Native.EndPagePrinter(handle) || !Native.EndDocPrinter(handle))
                    return new(PrinterDeliveryState.Uncertain, reference, "La cola no confirmó el trabajo completo. Puede existir salida parcial; revisa el trabajo antes de repetir.");
                completed = true;
                return new(PrinterDeliveryState.SpoolAccepted, reference, "La cola de Windows aceptó el trabajo; comprueba papel y estado del equipo.");
            }
            finally { if (!completed) Native.AbortPrinter(handle); }
        }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal sealed class DocInfo
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string DocumentName = "";
            [MarshalAs(UnmanagedType.LPWStr)] public string? OutputFile;
            [MarshalAs(UnmanagedType.LPWStr)] public string DataType = "RAW";
        }
        internal sealed class PrinterHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public PrinterHandle() : base(true) { }
            protected override bool ReleaseHandle() => ClosePrinter(handle);
        }
        [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool OpenPrinter(string name, out PrinterHandle handle, IntPtr defaults);
        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClosePrinter(IntPtr handle);
        [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern int StartDocPrinter(PrinterHandle handle, int level, [In] DocInfo info);
        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool StartPagePrinter(PrinterHandle handle);
        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool WritePrinter(PrinterHandle handle, [In] byte[] bytes, int count, out int written);
        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EndPagePrinter(PrinterHandle handle);
        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EndDocPrinter(PrinterHandle handle);
        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool AbortPrinter(PrinterHandle handle);
    }
}

/// <summary>Doble de prueba con fallo incierto inyectable; contabiliza por separado impresión y cajón.</summary>
public sealed class SimulatedReceiptPrinter : IReceiptPrinter, IDrawerController
{
    private readonly object _gate = new();
    public bool FailNext { get; set; }
    public int PrintCount { get; private set; }
    public int DrawerCount { get; private set; }
    public PrinterResult Print(string content, PrinterProfile profile)
    {
        _ = EscPosEncoder.Receipt(content, profile);
        lock (_gate) { PrintCount++; return Result(); }
    }
    public PrinterResult Pulse(PrinterProfile profile, DrawerPulse pulse)
    {
        _ = EscPosEncoder.Drawer(profile, pulse);
        lock (_gate) { DrawerCount++; return Result(); }
    }
    private PrinterResult Result()
    {
        var fail = FailNext; FailNext = false;
        return new(fail ? PrinterDeliveryState.Uncertain : PrinterDeliveryState.Simulated,
            $"simulated:{Guid.NewGuid():N}", fail ? "Fallo incierto simulado; no se accionó hardware." : "Operación simulada; no se accionó hardware.");
    }
}
