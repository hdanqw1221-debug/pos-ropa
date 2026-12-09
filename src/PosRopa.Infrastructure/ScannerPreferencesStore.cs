using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public enum ScannerSuffix { Enter, Tab }
public sealed record ScannerPreferences(
    ScannerSuffix Suffix = ScannerSuffix.Enter,
    string Prefix = "",
    string DeviceName = "");

/// <summary>Preferencia de captura de esta cuenta Windows, común al escritorio local y central.</summary>
public sealed class ScannerPreferencesStore(string path)
{
    private readonly string _path = Path.GetFullPath(path);
    public ScannerPreferences Load()
    {
        if (!File.Exists(_path)) return new();
        try
        {
            var raw = JsonSerializer.Deserialize<ScannerPreferences>(File.ReadAllText(_path)) ?? throw new JsonException();
            var settings = Normalize(raw);
            Validate(settings); return settings;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        { throw new PosException("scanner_preferences", "No se pudo leer la preferencia del lector. Se usará Enter; revisa o vuelve a guardar la configuración."); }
    }
    public void Save(ScannerPreferences settings)
    {
        var normalized = Normalize(settings);
        Validate(normalized);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(stream, normalized); stream.Flush(flushToDisk: true); }
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { throw new PosException("scanner_preferences", "No se pudo guardar la configuración del lector. Revisa el acceso a la carpeta de configuración y vuelve a intentarlo."); }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
    private static ScannerPreferences Normalize(ScannerPreferences settings) =>
        new(settings.Suffix, (settings.Prefix ?? "").Trim(), (settings.DeviceName ?? "").Trim());
    private static void Validate(ScannerPreferences settings)
    {
        if (!Enum.IsDefined(settings.Suffix)) throw new PosException("scanner_suffix", "Selecciona Enter o Tab como sufijo del lector.");
        if (settings.Prefix.Length > 24 || settings.Prefix.Any(char.IsControl))
            throw new PosException("scanner_prefix", "El prefijo del lector admite hasta 24 caracteres sin saltos ni controles.");
        if (settings.DeviceName.Length > 100 || settings.DeviceName.Any(char.IsControl))
            throw new PosException("scanner_device", "El nombre del dispositivo admite hasta 100 caracteres sin controles.");
    }
}
