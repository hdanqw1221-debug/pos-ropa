using System.Diagnostics;
using System.IO;

namespace PosRopa.Desktop;

/// <summary>Abre otra instancia con argumentos estructurados; conserva la instancia y carpeta actuales.</summary>
public static class DataDirectoryLauncher
{
    public static void Open(string dataDirectory)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("No se pudo identificar el ejecutable del POS.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(App).Assembly.Location);
        start.ArgumentList.Add("--data-dir");
        start.ArgumentList.Add(Path.GetFullPath(dataDirectory));
        _ = Process.Start(start) ?? throw new InvalidOperationException("No se pudo abrir la copia recuperada.");
    }
}
