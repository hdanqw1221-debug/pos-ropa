using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

/// <summary>Recuerda una carpeta de datos elegida explícitamente, fuera del programa y sin copiar datos de la tienda.</summary>
/// <remarks>Si el destino deja de existir se informa el error; nunca se crea una tienda vacía como sustituto.</remarks>
public sealed class DataDirectoryPreferences(string? filePath = null)
{
    private readonly string _path = Path.GetFullPath(filePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa", "startup.json"));
    private sealed record Preference(int Format, string DataDirectory);

    public string? Load()
    {
        if (!File.Exists(_path)) return null;
        try
        {
            if (new FileInfo(_path).Length > 8192) throw new JsonException();
            var preference = JsonSerializer.Deserialize<Preference>(File.ReadAllText(_path));
            if (preference is null || preference.Format != 1 || string.IsNullOrWhiteSpace(preference.DataDirectory) || !Path.IsPathFullyQualified(preference.DataDirectory)) throw new JsonException();
            return ValidDirectory(preference.DataDirectory);
        }
        catch (JsonException)
        { throw new PosException("data_directory_setting", "La ubicación guardada del POS no es válida. Conserva startup.json y abre la carpeta correcta mediante --data-dir; no se ha creado una base vacía."); }
    }

    /// <summary>Se invoca solo tras una elección del usuario. Exige una base existente y publica el ajuste por reemplazo atómico.</summary>
    public void Save(string dataDirectory)
    {
        var directory = ValidDirectory(dataDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Preference(1, directory)));
            File.Move(temporary, _path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static string ValidDirectory(string directory)
    {
        var database = SqlitePosStore.ValidateLocalDatabasePath(Path.Combine(Path.GetFullPath(directory), "data", "posropa.db"));
        if (!File.Exists(database)) throw new PosException("data_directory_missing", "La carpeta de datos elegida no contiene data/posropa.db. Recupera el acceso al disco o abre una copia válida mediante --data-dir; no se ha creado otra base.");
        return Path.GetFullPath(directory);
    }
}
