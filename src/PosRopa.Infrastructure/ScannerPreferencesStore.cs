using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public enum ScannerSuffix { Enter, Tab }
public sealed record ScannerPreferences(ScannerSuffix Suffix = ScannerSuffix.Enter);

/// <summary>Preferencia de captura de esta cuenta Windows, común al escritorio local y central.</summary>
public sealed class ScannerPreferencesStore(string path)
{
    private readonly string _path = Path.GetFullPath(path);
    public ScannerPreferences Load()
    {
        if (!File.Exists(_path)) return new();
        try
        {
            var settings = JsonSerializer.Deserialize<ScannerPreferences>(File.ReadAllText(_path)) ?? throw new JsonException();
            Validate(settings); return settings;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        { throw new PosException("scanner_preferences", "No se pudo leer la preferencia del lector. Se usará Enter; revisa o vuelve a guardar el sufijo."); }
    }
    public void Save(ScannerPreferences settings)
    {
        Validate(settings);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(stream, settings); stream.Flush(flushToDisk: true); }
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { throw new PosException("scanner_preferences", "No se pudo guardar el sufijo del lector. Revisa el acceso a la carpeta de configuración y vuelve a intentarlo."); }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
    private static void Validate(ScannerPreferences settings)
    {
        if (!Enum.IsDefined(settings.Suffix)) throw new PosException("scanner_suffix", "Selecciona Enter o Tab como sufijo del lector.");
    }
}
