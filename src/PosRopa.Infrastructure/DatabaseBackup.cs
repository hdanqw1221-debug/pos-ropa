using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public sealed record BackupFile(string Path, long Length, string Sha256);
public sealed record BackupManifest(int Format, string Application, DateTimeOffset CreatedUtc,
    int SchemaVersion, IReadOnlyList<BackupFile> Files, IReadOnlyDictionary<string, long> TableRows);
public sealed record BackupResult(string ArchivePath, BackupManifest Manifest);
public sealed record RestoreResult(string Directory, string DatabasePath, BackupManifest Manifest);
public sealed record RetentionResult(IReadOnlyList<string> Deleted, IReadOnlyList<string> Ignored);

/// <summary>Respaldo SQLite consistente, manifiesto SHA256 y restauración en una carpeta nueva y vacía.</summary>
/// <remarks>No reemplaza bases abiertas. Las autorizaciones y la auditoría pertenecen al servicio de aplicación.
/// El ZIP contiene datos personales y hashes de acceso; no está cifrado ni firmado.</remarks>
public sealed class DatabaseBackup(TimeProvider? clock = null)
{
    private const string DatabaseEntry = "data/posropa.db";
    private const string ManifestEntry = "manifest.json";
    private const long MaximumExpandedBytes = 8L * 1024 * 1024 * 1024;
    private const int MaximumFiles = 10001;
    private static readonly string TemporaryRoot = Path.Combine(Path.GetTempPath(), "PosRopaBackup");
    private static readonly Regex ImageKey = new(@"\A[a-f0-9]{64}\.(png|jpg)\z", RegexOptions.CultureInvariant);
    private static readonly Regex Hash = new(@"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly IReadOnlyDictionary<int, (string Name, string Checksum)> KnownMigrations = LoadMigrationSignatures();
    private static readonly (int Version, string Table)[] RequiredTables =
    [
        (1, "Businesses"), (1, "Branches"), (1, "Locations"), (1, "Registers"), (1, "Terminals"),
        (1, "AppState"), (1, "Roles"), (1, "Permissions"), (1, "RolePermissions"), (1, "Users"),
        (1, "Products"), (1, "Variants"), (1, "Barcodes"), (1, "Documents"), (1, "Sequences"), (1, "Audit"), (1, "Settings"),
        (3, "CatalogState"), (3, "CatalogImports"), (4, "StockBalances"), (4, "InventoryCosts"), (4, "StockMovements"),
        (4, "Suppliers"), (4, "PurchaseOrders"), (4, "StockTransfers"), (4, "PhysicalCounts"), (4, "InventoryOperations"),
        (5, "CommerceState"), (5, "OperationResults"), (7, "AllowedTerminalUsers")
    ];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Crea una instantánea mediante BackupDatabase; nunca copia a mano el archivo activo ni su WAL.</summary>
    /// <remarks>SQLite puede bloquear brevemente escritores durante la copia. Las imágenes se identifican por contenido inmutable.</remarks>
    public BackupResult Create(string databasePath, string imagesDirectory, string destinationZip)
    {
        var source = Path.GetFullPath(databasePath);
        var images = Path.GetFullPath(imagesDirectory);
        var destination = Path.GetFullPath(destinationZip);
        if (!File.Exists(source)) throw Error("backup_source", "No existe la base que se desea respaldar.");
        RejectReparseParents(source);
        RejectReparseParents(images);
        if (!destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || File.Exists(destination) || Directory.Exists(destination))
            throw Error("backup_destination", "Elige un archivo ZIP nuevo; no se sobrescriben archivos existentes.");
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw Error("backup_destination", "El destino no puede ser la base activa.");
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        RejectReparseParents(parent);
        var temporary = NewTemporaryDirectory();
        var zipTemporary = Path.Combine(parent, $".posropa-{Guid.NewGuid():N}.tmp");
        try
        {
            var snapshot = Path.Combine(temporary, "snapshot.db");
            using (var sourceConnection = Open(source, SqliteOpenMode.ReadOnly))
            using (var targetConnection = Open(snapshot, SqliteOpenMode.ReadWriteCreate))
                sourceConnection.BackupDatabase(targetConnection);
            var summary = ValidateDatabase(snapshot);
            var files = new List<BackupFile> { Describe(snapshot, DatabaseEntry) };
            var imagePaths = ReferencedImages(snapshot).Select(key =>
            {
                if (!ImageKey.IsMatch(key)) throw Error("backup_image", "La base contiene una clave de imagen inválida.");
                var path = Path.Combine(images, key);
                RejectReparseParents(path);
                if (!File.Exists(path)) throw Error("backup_image", $"Falta una imagen del catálogo: {key}.");
                return (Source: path, Entry: "images/" + key);
            }).ToArray();
            files.AddRange(imagePaths.Select(image =>
            {
                var described = Describe(image.Source, image.Entry);
                if (!string.Equals(Path.GetFileNameWithoutExtension(image.Source), described.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw Error("backup_image", "Una imagen cambió respecto de su clave de contenido; revisa el catálogo antes de respaldar.");
                return described;
            }));
            if (files.Count > MaximumFiles || files.Sum(file => file.Length) > MaximumExpandedBytes)
                throw Error("backup_size", "El respaldo supera el límite de 8 GB o de 10.000 imágenes.");
            var manifest = new BackupManifest(1, "PosRopa", _clock.GetUtcNow(), summary.SchemaVersion, files, summary.Rows);
            using (var stream = new FileStream(zipTemporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(snapshot, DatabaseEntry, CompressionLevel.Optimal);
                foreach (var image in imagePaths) zip.CreateEntryFromFile(image.Source, image.Entry, CompressionLevel.Optimal);
                using var manifestStream = zip.CreateEntry(ManifestEntry, CompressionLevel.Optimal).Open();
                JsonSerializer.Serialize(manifestStream, manifest, Json);
            }
            // Se valida el ZIP producido antes de publicarlo; detecta cambios o fallos de lectura de imágenes.
            _ = Inspect(zipTemporary);
            File.Move(zipTemporary, destination, overwrite: false);
            return new(destination, manifest);
        }
        catch (SqliteException exception)
        {
            throw Error("backup_database", $"SQLite no pudo completar el respaldo (código {exception.SqliteErrorCode}). La base original se conserva.");
        }
        finally
        {
            if (File.Exists(zipTemporary)) File.Delete(zipTemporary);
            DeleteTemporary(temporary);
        }
    }

    /// <summary>Valida estructura, límites, hashes, integridad SQLite, claves foráneas y conteos del manifiesto.</summary>
    public BackupManifest Inspect(string archivePath)
    {
        var temporary = NewTemporaryDirectory();
        try { return ExtractVerified(archivePath, temporary); }
        finally { DeleteTemporary(temporary); }
    }

    /// <summary>Restaura hacia una carpeta inexistente o vacía. Jamás reemplaza el directorio activo ni archivos existentes.</summary>
    /// <remarks>Después de restaurar, se inicia otra instancia apuntando a la nueva carpeta. El cambio de la carpeta activa requiere cerrar la aplicación.</remarks>
    public RestoreResult RestoreOffline(string archivePath, string emptyDestinationDirectory)
    {
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(emptyDestinationDirectory));
        var parent = Path.GetDirectoryName(destination);
        if (parent is null || File.Exists(destination) ||
            (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any()))
            throw Error("restore_destination", "La restauración requiere una carpeta nueva o completamente vacía.");
        Directory.CreateDirectory(parent);
        RejectReparseParents(destination);
        // La publicación por cambio de nombre usa el mismo volumen y no sobrescribe una carpeta creada en paralelo.
        var staging = Path.Combine(parent, $".posropa-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            var manifest = ExtractVerified(archivePath, staging);
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: false);
            Directory.Move(staging, destination);
            return new(destination, Path.Combine(destination, "data", "posropa.db"), manifest);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                var actual = Path.GetFullPath(staging);
                if (!string.Equals(Path.GetDirectoryName(actual), parent, StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetFileName(actual).StartsWith(".posropa-restore-", StringComparison.Ordinal))
                    throw new InvalidOperationException("Carpeta temporal de restauración fuera de su raíz.");
                Directory.Delete(actual, recursive: true);
            }
        }
    }

    /// <summary>Conserva las copias verificadas más recientes. Los ZIP ajenos, inválidos o incompletos se ignoran.</summary>
    public RetentionResult ApplyRetention(string directory, int keepCount)
    {
        if (keepCount is < 1 or > 3650) throw Error("backup_retention", "Conserva entre 1 y 3650 respaldos.");
        var root = Path.GetFullPath(directory);
        RejectReparseParents(root);
        if (!Directory.Exists(root)) return new([], []);
        var verified = new List<(string Path, DateTimeOffset Created)>();
        var ignored = new List<string>();
        foreach (var path in Directory.EnumerateFiles(root, "*.zip", SearchOption.TopDirectoryOnly))
        {
            try { verified.Add((path, Inspect(path).CreatedUtc)); }
            catch (Exception exception) when (exception is PosException or IOException or InvalidDataException or SqliteException or JsonException)
            { ignored.Add(path); }
        }
        var deleted = new List<string>();
        foreach (var entry in verified.OrderByDescending(entry => entry.Created).ThenBy(entry => entry.Path, StringComparer.Ordinal).Skip(keepCount))
        {
            File.Delete(entry.Path); deleted.Add(entry.Path);
        }
        return new(deleted, ignored);
    }

    private static BackupManifest ExtractVerified(string archivePath, string temporary)
    {
        try
        {
            using var zip = ZipFile.OpenRead(Path.GetFullPath(archivePath));
            if (zip.Entries.Count is < 2 or > MaximumFiles + 1) throw Error("backup_archive", "Cantidad de archivos del respaldo inválida.");
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                if (!SafeEntry(entry.FullName) || !entries.TryAdd(entry.FullName, entry) ||
                    (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000)
                    throw Error("backup_archive", "El ZIP contiene rutas, vínculos o nombres duplicados no permitidos.");
            }
            if (!entries.TryGetValue(ManifestEntry, out var manifestEntry) || manifestEntry.Length is < 1 or > 1024 * 1024)
                throw Error("backup_manifest", "El respaldo no contiene un manifiesto válido.");
            BackupManifest manifest;
            using (var stream = manifestEntry.Open())
            using (var bounded = new MemoryStream())
            {
                CopyBounded(stream, bounded, manifestEntry.Length);
                bounded.Position = 0;
                manifest = JsonSerializer.Deserialize<BackupManifest>(bounded, Json) ?? throw Error("backup_manifest", "El manifiesto está vacío.");
            }
            if (manifest.Format != 1 || manifest.Application != "PosRopa" || manifest.Files is null || manifest.TableRows is null ||
                manifest.Files.Count is < 1 or > MaximumFiles || manifest.Files.Count != zip.Entries.Count - 1 || manifest.SchemaVersion < 0)
                throw Error("backup_manifest", "Versión, aplicación o lista de archivos del manifiesto inválida.");
            if (manifest.SchemaVersion < 1 || !KnownMigrations.ContainsKey(manifest.SchemaVersion))
                throw Error("backup_schema", "El esquema del respaldo no corresponde a una versión POS compatible. Usa la versión de aplicación que creó esa copia.");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long expanded = 0;
            foreach (var file in manifest.Files)
            {
                if (file is null || !SafePayload(file.Path) || !seen.Add(file.Path) || file.Length < 0 || file.Length > MaximumExpandedBytes ||
                    file.Sha256 is null || !Hash.IsMatch(file.Sha256) || !entries.TryGetValue(file.Path, out var entry) || entry.Length != file.Length)
                    throw Error("backup_manifest", "Los archivos del manifiesto no coinciden con el ZIP.");
                expanded = checked(expanded + file.Length);
                if (expanded > MaximumExpandedBytes || file.Path.StartsWith("images/", StringComparison.Ordinal) && file.Length > 10 * 1024 * 1024)
                    throw Error("backup_size", "El contenido expandido supera los límites del respaldo.");
                var target = Path.GetFullPath(Path.Combine(temporary, file.Path.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(temporary)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw Error("backup_archive", "Una ruta del respaldo sale del destino autorizado.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var source = entry.Open())
                using (var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    CopyBounded(source, destination, file.Length);
                if (!string.Equals(Describe(target, file.Path).Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw Error("backup_hash", "El respaldo tiene un archivo alterado o incompleto.");
                if (file.Path.StartsWith("images/", StringComparison.Ordinal) &&
                    !string.Equals(Path.GetFileNameWithoutExtension(file.Path), file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw Error("backup_image", "La imagen no coincide con su clave de contenido.");
            }
            if (!seen.Contains(DatabaseEntry)) throw Error("backup_manifest", "Falta la base de datos del respaldo.");
            var database = Path.Combine(temporary, "data", "posropa.db");
            var summary = ValidateDatabase(database);
            if (summary.SchemaVersion != manifest.SchemaVersion || summary.Rows.Count != manifest.TableRows.Count ||
                summary.Rows.Any(row => !manifest.TableRows.TryGetValue(row.Key, out var count) || count != row.Value))
                throw Error("backup_summary", "La versión o los conteos de la base no coinciden con el manifiesto.");
            foreach (var key in ReferencedImages(database))
                if (!ImageKey.IsMatch(key) || !seen.Contains("images/" + key))
                    throw Error("backup_image", "Falta una imagen referenciada por el catálogo restaurado.");
            return manifest;
        }
        catch (InvalidDataException) { throw Error("backup_archive", "El archivo ZIP está incompleto o no es un respaldo válido."); }
        catch (JsonException) { throw Error("backup_manifest", "No se puede leer el manifiesto del respaldo."); }
        catch (SqliteException exception) { throw Error("backup_integrity", $"La base del respaldo no supera la validación SQLite (código {exception.SqliteErrorCode})."); }
    }

    private static bool SafeEntry(string name) => name == ManifestEntry || SafePayload(name);
    private static bool SafePayload(string? name) => name == DatabaseEntry ||
        name is not null && name.StartsWith("images/", StringComparison.Ordinal) && ImageKey.IsMatch(name[7..]);

    private static void CopyBounded(Stream source, Stream destination, long expected)
    {
        var buffer = new byte[81920]; long copied = 0;
        int read;
        while ((read = source.Read(buffer)) != 0)
        {
            copied += read;
            if (copied > expected) throw Error("backup_size", "El archivo expandido excede el tamaño declarado.");
            destination.Write(buffer, 0, read);
        }
        if (copied != expected) throw Error("backup_size", "El archivo expandido está incompleto.");
    }

    private static BackupFile Describe(string path, string entry)
    {
        using var stream = File.OpenRead(path);
        return new(entry, stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
    }

    internal static (int SchemaVersion, IReadOnlyDictionary<string, long> Rows) ValidateDatabase(string path)
    {
        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            throw Error("backup_integrity", "La base del respaldo no supera integrity_check.");
        command.CommandText = "PRAGMA foreign_key_check";
        using (var foreignKeys = command.ExecuteReader())
            if (foreignKeys.Read()) throw Error("backup_integrity", "La base del respaldo contiene referencias inválidas.");
        command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        var tables = new List<string>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) tables.Add(reader.GetString(0));
        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            command.CommandText = "SELECT COUNT(*) FROM \"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
            rows.Add(table, (long)command.ExecuteScalar()!);
        }
        if (!rows.ContainsKey("SchemaMigrations"))
            throw Error("backup_schema", "La base no contiene el registro de migraciones de POS Ropa; no puede usarse como respaldo de la tienda.");
        var version = 0;
        command.CommandText = "SELECT Version,Name,Checksum FROM SchemaMigrations ORDER BY Version";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var actual = reader.GetInt64(0);
                if (actual != version + 1 || actual > KnownMigrations.Count || !KnownMigrations.TryGetValue(checked((int)actual), out var known) ||
                    !string.Equals(reader.GetString(1), known.Name, StringComparison.Ordinal) || !string.Equals(reader.GetString(2), known.Checksum, StringComparison.Ordinal))
                    throw Error("backup_schema", "El esquema del respaldo es futuro, incompleto o tiene migraciones distintas de esta versión. Conserva el original y usa una aplicación compatible.");
                version++;
            }
        }
        if (version == 0 || RequiredTables.Any(item => item.Version <= version && !rows.ContainsKey(item.Table)))
            throw Error("backup_schema", "La base está vacía o le faltan tablas obligatorias de su versión POS. No se publicará ni restaurará como respaldo válido.");
        return (version, rows);
    }

    private static IReadOnlyDictionary<int, (string Name, string Checksum)> LoadMigrationSignatures()
    {
        const string prefix = "PosRopa.Infrastructure.Migrations.";
        var assembly = typeof(SqlitePosStore).Assembly;
        var signatures = new Dictionary<int, (string Name, string Checksum)>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".sql", StringComparison.Ordinal)))
        {
            var name = resource[prefix.Length..];
            var version = int.Parse(name[..3], System.Globalization.CultureInfo.InvariantCulture);
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            signatures.Add(version, (name, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reader.ReadToEnd())))));
        }
        if (!signatures.Keys.Order().SequenceEqual(Enumerable.Range(1, signatures.Count)))
            throw new InvalidOperationException("Las migraciones incrustadas deben ser consecutivas para validar respaldos.");
        return signatures;
    }

    private static IReadOnlyList<string> ReferencedImages(string database)
    {
        using var connection = Open(database, SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Products'";
        if ((long)command.ExecuteScalar()! == 0) return [];
        command.CommandText = "SELECT DISTINCT ImagePath FROM Products WHERE ImagePath IS NOT NULL AND ImagePath<>'' ORDER BY ImagePath";
        var keys = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) keys.Add(reader.GetString(0));
        return keys;
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true, DefaultTimeout = 10 }.ToString());
        connection.Open(); return connection;
    }

    internal static void RejectReparseParents(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw Error("backup_path", "Usa una ruta directa; no se admiten vínculos ni puntos de reanálisis.");
    }

    private static string NewTemporaryDirectory()
    {
        Directory.CreateDirectory(TemporaryRoot);
        RejectReparseParents(TemporaryRoot);
        var path = Path.Combine(TemporaryRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path); return path;
    }

    private static void DeleteTemporary(string path)
    {
        var actual = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(actual), Path.GetFullPath(TemporaryRoot), StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(actual), "N", out _))
            throw new InvalidOperationException("Carpeta temporal fuera de la raíz de respaldos.");
        if (Directory.Exists(actual)) Directory.Delete(actual, recursive: true);
    }

    private static PosException Error(string code, string message) => new(code, message);
}
