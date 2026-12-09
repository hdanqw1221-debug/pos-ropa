using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public enum DatabaseImportSourceKind { BackupZip, SqliteDatabase }

/// <summary>Resumen de una copia verificada del mismo POS. Nunca expone contraseñas, personas ni importes.</summary>
public sealed record DatabaseImportPreview(Guid Id, string SourcePath, DatabaseImportSourceKind SourceKind,
    int SourceSchemaVersion, int TargetSchemaVersion, string StoreName, string BranchName, string CurrencyCode,
    int ImageCount, IReadOnlyDictionary<string, long> TableRows, IReadOnlyDictionary<string, long> Summary,
    string Fingerprint, IReadOnlyList<string> Warnings, DateTimeOffset ExpiresUtc)
{
    public bool RequiresMigration => SourceSchemaVersion < TargetSchemaVersion;
}

public sealed record DatabaseImportResult(string Directory, string DatabasePath, int SourceSchemaVersion, int SchemaVersion);

/// <summary>Importa una instalación POS compatible hacia una carpeta nueva local, sin modificar el origen.</summary>
/// <remarks>La importación es una recuperación completa, no una fusión. Los permisos de la instalación activa
/// corresponden al caso de uso invocador. Aquí siempre se verifica además un administrador del origen,
/// exclusivamente en una copia. Cada confirmación vuelve a obtener y verificar la instantánea examinada.</remarks>
public sealed class DatabaseImportService(TimeProvider? clock = null, IPasswordHasher? passwords = null) : IDisposable
{
    private sealed record Plan(DatabaseImportPreview Preview, string? ImagesDirectory);
    private sealed record Candidate(string Directory, string Database, BackupManifest Manifest, string Fingerprint);
    private static readonly string TemporaryRoot = Path.Combine(Path.GetTempPath(), "PosRopaImport");
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly IPasswordHasher _passwords = passwords ?? new Pbkdf2PasswordHasher();
    private readonly Dictionary<Guid, Plan> _plans = [];
    private readonly object _gate = new();
    private bool _disposed;

    public DatabaseImportPreview Inspect(string sourcePath, string? imagesDirectory = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var source = ValidateSource(sourcePath);
            var kind = source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? DatabaseImportSourceKind.BackupZip : DatabaseImportSourceKind.SqliteDatabase;
            var images = kind == DatabaseImportSourceKind.BackupZip ? null : ResolveImages(source, imagesDirectory);
            var temporary = NewTemporaryDirectory();
            try
            {
                var candidate = Prepare(source, kind, images, temporary);
                var store = new SqlitePosStore(candidate.Database, pooling: false);
                var summary = DatabaseBackup.ValidateDatabase(candidate.Database);
                var profile = store.Read(data => data.GetProfile()) ?? throw Error("import_configuration", "La copia no tiene una tienda configurada. No contiene una instalación lista para recuperar.");
                if (store.Read(data => data.CountActiveAdministrators()) == 0)
                    throw Error("import_administrator", "La copia no contiene un administrador activo. Conserva el original y solicita recuperación de acceso.");
                var warnings = new List<string>
                {
                    "Se recupera una copia completa de este POS; no se combinan tiendas ni se reemplazan datos abiertos.",
                    "Al actualizar normalmente no necesitas importar: el instalador conserva la carpeta de datos.",
                    "Revisa impresora, rutas de respaldo y pendientes de proveedores antes de operar en otro equipo. Los diarios y secretos externos no están incluidos."
                };
                if (candidate.Manifest.SchemaVersion < summary.SchemaVersion)
                    warnings.Add($"La copia se actualizará del esquema {candidate.Manifest.SchemaVersion} al {summary.SchemaVersion}. El origen se conserva sin migrar.");
                var preview = new DatabaseImportPreview(Guid.NewGuid(), source, kind, candidate.Manifest.SchemaVersion,
                    summary.SchemaVersion, profile.StoreName, profile.BranchName, profile.CurrencyCode,
                    candidate.Manifest.Files.Count(file => file.Path.StartsWith("images/", StringComparison.Ordinal)),
                    candidate.Manifest.TableRows, ReadSummary(candidate.Database), candidate.Fingerprint, warnings,
                    _clock.GetUtcNow().AddMinutes(30));
                foreach (var id in _plans.Where(pair => pair.Value.Preview.ExpiresUtc <= _clock.GetUtcNow()).Select(pair => pair.Key).ToArray()) _plans.Remove(id);
                if (_plans.Count >= 8) _plans.Remove(_plans.MinBy(pair => pair.Value.Preview.ExpiresUtc).Key);
                _plans.Add(preview.Id, new(preview, images));
                return preview;
            }
            finally { DeleteTemporary(temporary, TemporaryRoot); }
        }
    }

    public DatabaseImportResult Import(Guid previewId, string emptyDestinationDirectory, string sourceUsername, string sourcePassword)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_plans.TryGetValue(previewId, out var plan) || plan.Preview.ExpiresUtc <= _clock.GetUtcNow())
                throw Error("import_preview", "La vista previa no existe o venció. Vuelve a examinar la copia antes de importar.");
            var destination = ValidateDestination(emptyDestinationDirectory);
            var parent = Path.GetDirectoryName(destination)!;
            System.IO.Directory.CreateDirectory(parent);
            DatabaseBackup.RejectReparseParents(parent);
            var temporary = Path.Combine(parent, ".posropa-import-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(temporary);
            try
            {
                var source = ValidateSource(plan.Preview.SourcePath);
                var candidate = Prepare(source, plan.Preview.SourceKind, plan.ImagesDirectory, temporary);
                if (!string.Equals(candidate.Fingerprint, plan.Preview.Fingerprint, StringComparison.Ordinal))
                    throw Error("import_changed", "El origen cambió después de la vista previa. No se importó: vuelve a examinarlo y confirma sus datos actuales.");
                var store = new SqlitePosStore(candidate.Database, pooling: false);
                var service = new PosService(store, _passwords, _clock);
                var session = service.Login(sourceUsername, sourcePassword);
                if (session.Role != UserRole.Administrator)
                    throw Error("import_administrator", "Para recuperar esta copia introduce las credenciales de un administrador de la tienda de origen.");
                service.AuthorizeBackup(restore: true);
                var profile = store.Read(data => data.GetProfile())!;
                store.Write(data =>
                {
                    data.AddAudit(new(Guid.NewGuid(), previewId, _clock.GetUtcNow(), session.UserId, profile.BranchId,
                        profile.RegisterId, "base.importada", "Copia completa verificada y recuperada en una carpeta nueva", plan.Preview.Fingerprint));
                    return true;
                });
                Checkpoint(candidate.Database);
                var verified = DatabaseBackup.ValidateDatabase(candidate.Database);
                // Se comprueba otra vez al publicar. Nunca se elimina contenido que haya aparecido en paralelo.
                _ = ValidateDestination(destination);
                if (System.IO.Directory.Exists(destination)) System.IO.Directory.Delete(destination, recursive: false);
                System.IO.Directory.Move(candidate.Directory, destination);
                _plans.Remove(previewId);
                return new(destination, Path.Combine(destination, "data", "posropa.db"), candidate.Manifest.SchemaVersion, verified.SchemaVersion);
            }
            finally { DeleteTemporary(temporary, parent); }
        }
    }

    private Candidate Prepare(string source, DatabaseImportSourceKind kind, string? images, string temporary)
    {
        var archive = Path.Combine(temporary, "source.zip");
        string? archiveHash = null;
        if (kind == DatabaseImportSourceKind.SqliteDatabase)
            _ = new DatabaseBackup(_clock).Create(source, images!, archive);
        else
        {
            // El ZIP se fija antes de inspeccionar: el lector no permite que otro proceso lo escriba durante la copia.
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None)) input.CopyTo(output);
            using var archiveStream = File.OpenRead(archive);
            archiveHash = Convert.ToHexString(SHA256.HashData(archiveStream));
        }
        var restored = new DatabaseBackup(_clock).RestoreOffline(archive, Path.Combine(temporary, "prepared"));
        var fingerprint = archiveHash ?? ManifestFingerprint(restored.Manifest);
        var store = new SqlitePosStore(restored.DatabasePath, pooling: false);
        store.Migrate(); // Solo se migra la copia. El esquema previo ya fue comprobado por DatabaseBackup.
        Checkpoint(restored.DatabasePath);
        _ = DatabaseBackup.ValidateDatabase(restored.DatabasePath);
        return new(restored.Directory, restored.DatabasePath, restored.Manifest, fingerprint);
    }

    private static string ValidateSource(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) throw Error("import_source", "Selecciona un respaldo ZIP o una base .db de este POS.");
        var source = Path.GetFullPath(sourcePath);
        var isArchive = source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        if (!(isArchive || source.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || source.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase)))
            throw Error("import_source", "Selecciona un archivo existente .zip, .db o .sqlite de este POS. Otros sistemas y archivos SQL requieren conversión específica.");
        // Leer un ZIP en red es seguro. SQLite vivo se importa desde una copia local consistente o un ZIP.
        if (!isArchive) _ = SqlitePosStore.ValidateLocalDatabasePath(source);
        if (!File.Exists(source)) throw Error("import_source", "No existe el archivo seleccionado para importar.");
        DatabaseBackup.RejectReparseParents(source);
        return source;
    }

    private static string ResolveImages(string source, string? specified)
    {
        var parent = Path.GetDirectoryName(source)!;
        var images = !string.IsNullOrWhiteSpace(specified) ? Path.GetFullPath(specified)
            : Path.Combine(string.Equals(Path.GetFileName(parent), "data", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(parent)! : parent, "images");
        DatabaseBackup.RejectReparseParents(images);
        return images;
    }

    private static string ValidateDestination(string emptyDirectory)
    {
        if (string.IsNullOrWhiteSpace(emptyDirectory)) throw Error("import_destination", "Elige una carpeta nueva y vacía en disco local.");
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(emptyDirectory));
        _ = SqlitePosStore.ValidateLocalDatabasePath(Path.Combine(destination, "data", "posropa.db"));
        if (Path.GetDirectoryName(destination) is null || File.Exists(destination) ||
            System.IO.Directory.Exists(destination) && System.IO.Directory.EnumerateFileSystemEntries(destination).Any())
            throw Error("import_destination", "La importación necesita una carpeta nueva o completamente vacía. Nunca reemplaza la base activa.");
        DatabaseBackup.RejectReparseParents(destination);
        return destination;
    }

    private static string ManifestFingerprint(BackupManifest manifest)
    {
        var description = new StringBuilder().Append(manifest.SchemaVersion).Append('\n');
        foreach (var file in manifest.Files.OrderBy(file => file.Path, StringComparer.Ordinal))
            description.Append(file.Path).Append('|').Append(file.Length).Append('|').Append(file.Sha256).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(description.ToString())));
    }

    private static IReadOnlyDictionary<string, long> ReadSummary(string database)
    {
        using var connection = Open(database);
        using var command = connection.CreateCommand();
        var summary = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in new[] { "Users", "Products", "Variants", "StockBalances", "StockMovements" })
        {
            command.CommandText = "SELECT COUNT(*) FROM \"" + table + "\"";
            summary[table] = (long)command.ExecuteScalar()!;
        }
        foreach (var (name, kind) in new[] { ("Sales", "sale"), ("Customers", "customer"), ("Balances", "balance"), ("Layaways", "layaway") })
        {
            command.CommandText = "SELECT COUNT(*) FROM CommerceState WHERE Kind=$kind";
            command.Parameters.Clear(); command.Parameters.AddWithValue("$kind", kind);
            summary[name] = (long)command.ExecuteScalar()!;
        }
        return summary;
    }

    private static void Checkpoint(string database)
    {
        using var connection = Open(database);
        using var command = connection.CreateCommand(); command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(0) != 0) throw Error("import_busy", "La copia temporal está ocupada. Cierra la vista previa y vuelve a intentar.");
    }

    private static SqliteConnection Open(string database)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true, DefaultTimeout = 10 }.ToString());
        connection.Open(); return connection;
    }

    private static string NewTemporaryDirectory()
    {
        System.IO.Directory.CreateDirectory(TemporaryRoot);
        DatabaseBackup.RejectReparseParents(TemporaryRoot);
        var temporary = Path.Combine(TemporaryRoot, "inspect-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(temporary); return temporary;
    }

    private static void DeleteTemporary(string path, string expectedParent)
    {
        var actual = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(actual), Path.GetFullPath(expectedParent), StringComparison.OrdinalIgnoreCase) ||
            !(Path.GetFileName(actual).StartsWith("inspect-", StringComparison.Ordinal) || Path.GetFileName(actual).StartsWith(".posropa-import-", StringComparison.Ordinal)))
            throw new InvalidOperationException("Carpeta temporal de importación fuera de su raíz.");
        if (System.IO.Directory.Exists(actual)) System.IO.Directory.Delete(actual, recursive: true);
    }

    public void Dispose() { lock (_gate) { _plans.Clear(); _disposed = true; } }
    private static PosException Error(string code, string message) => new(code, message);
}
