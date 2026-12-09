using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class BackupAuditTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaBackupAudit", Guid.NewGuid().ToString("N"));
    public BackupAuditTests() => Directory.CreateDirectory(_directory);

    [Theory]
    [InlineData("empty")]
    [InlineData("unrelated")]
    [InlineData("future")]
    [InlineData("checksum")]
    [InlineData("gap")]
    [InlineData("missing-table")]
    public void UnsupportedDatabaseCannotBePublishedInspectedOrRestoredEvenWithAConsistentManifest(string kind)
    {
        var database = Path.Combine(_directory, "source.db");
        if (kind is not ("empty" or "unrelated")) new SqlitePosStore(database).Migrate();
        using (var connection = Open(database))
        {
            Execute(connection, kind switch
            {
                "empty" => "PRAGMA user_version=1",
                "unrelated" => "CREATE TABLE Notes(Id INTEGER PRIMARY KEY,Text TEXT)",
                "future" => "INSERT INTO SchemaMigrations VALUES(999,'999_future.sql','future','2026-12-08T00:00:00Z')",
                "checksum" => "UPDATE SchemaMigrations SET Checksum='different' WHERE Version=1",
                "gap" => "DELETE FROM SchemaMigrations WHERE Version=2",
                _ => "DROP TABLE Settings"
            });
        }
        SqliteConnection.ClearAllPools(); var original = SHA256.HashData(File.ReadAllBytes(database));
        var backup = new DatabaseBackup(); var destinationZip = Path.Combine(_directory, "must-not-publish.zip");
        Assert.Equal("backup_schema", Assert.Throws<PosException>(() => backup.Create(database, _directory, destinationZip)).Code);
        Assert.False(File.Exists(destinationZip)); Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(database)));
        var forged = Package(database, kind is "empty" or "unrelated" ? 1 : 8);
        Assert.Equal("backup_schema", Assert.Throws<PosException>(() => backup.Inspect(forged)).Code);
        var restored = Path.Combine(_directory, "must-not-restore");
        Assert.Equal("backup_schema", Assert.Throws<PosException>(() => backup.RestoreOffline(forged, restored)).Code);
        Assert.False(Directory.Exists(restored)); Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(database)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    public void KnownHistoricalSchemasRestoreWithoutChangingTheSourceAndMigrateOnOpeningTheCopy(int version)
    {
        var database = Path.Combine(_directory, "historical.db"); var store = new SqlitePosStore(database); store.ApplyMigrations(version);
        SqliteConnection.ClearAllPools(); var original = SHA256.HashData(File.ReadAllBytes(database));
        var backup = new DatabaseBackup(); var result = backup.Create(database, _directory, Path.Combine(_directory, "historical.zip"));
        Assert.Equal(version, result.Manifest.SchemaVersion); Assert.Equal(version, backup.Inspect(result.ArchivePath).SchemaVersion);
        var restored = backup.RestoreOffline(result.ArchivePath, Path.Combine(_directory, "restored"));
        var copy = new SqlitePosStore(restored.DatabasePath); copy.Migrate();
        Assert.Equal(8, copy.Read(data => data.GetDiagnostics()).SchemaVersion);
        Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(database)));
    }

    private string Package(string database, int manifestVersion)
    {
        var rows = new Dictionary<string, long>();
        using (var connection = Open(database))
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            var names = new List<string>(); using (var reader = command.ExecuteReader()) while (reader.Read()) names.Add(reader.GetString(0));
            foreach (var name in names) { command.CommandText = "SELECT COUNT(*) FROM \"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""; rows.Add(name, (long)command.ExecuteScalar()!); }
        }
        var bytes = File.ReadAllBytes(database);
        var manifest = new BackupManifest(1, "PosRopa", DateTimeOffset.UtcNow, manifestVersion,
            [new("data/posropa.db", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)))], rows);
        var archive = Path.Combine(_directory, "consistent-but-invalid.zip");
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
        using (var output = zip.CreateEntry("data/posropa.db").Open()) output.Write(bytes);
        using (var output = zip.CreateEntry("manifest.json").Open()) JsonSerializer.Serialize(output, manifest);
        return archive;
    }
    private static SqliteConnection Open(string database)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()); connection.Open(); return connection;
    }
    private static void Execute(SqliteConnection connection, string sql) { using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }
    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaBackupAudit")) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(_directory).StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
