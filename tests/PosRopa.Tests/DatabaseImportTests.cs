using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class DatabaseImportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaImportTests", Guid.NewGuid().ToString("N"));
    private readonly string _password = "Prueba-" + Guid.NewGuid().ToString("N");
    private readonly FastHasher _hasher = new();
    public DatabaseImportTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void ImportOfAnActiveWalSnapshotPreservesUsersSalesStocksBalancesAndIdempotentResults()
    {
        var (database, service) = Source();
        using var keeper = Open(database);
        Execute(keeper, "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA wal_autocheckpoint=0");
        service.CreateUser(new("cajera", "Cajera de ensayo", UserRole.Cashier, _password));
        var item = Assert.Single(service.CreateMatrix(new(new("PRENDA", "Prenda de ensayo"), ["M"], ["Azul"], 50m, 15m)));
        var location = service.GetInventoryLocations().Single(item => item.Kind == "Mostrador").Id;
        service.AdjustStock(new(Guid.NewGuid(), item.VariantId, location, InventoryCondition.Salable, 5, 0, "Stock de ensayo", 15m));
        service.OpenShift(Guid.NewGuid(), 10000);
        var customer = service.SaveCustomer(Guid.NewGuid(), new(Guid.Empty, "Cliente de ensayo", "", "", "", "", "", true, DateTimeOffset.UtcNow));
        var gift = service.IssueGiftCard(Guid.NewGuid(), 2500, "Regalo de ensayo", customer.Id);
        var request = new SaleRequest(Guid.NewGuid(), location, [new(item.VariantId, 1)], [new(TenderKind.Cash, 5000, 5000)], CustomerId: customer.Id);
        var sale = service.ConfirmSale(request);
        var sourceData = Hash(database); var sourceWal = Hash(database + "-wal");
        var preserved = new[] { "CommerceState", "StockBalances", "StockMovements", "OperationResults", "InventoryOperations", "Variants", "Barcodes" }
            .ToDictionary(name => name, name => TableContent(database, name));
        using var imports = Importer();
        var preview = imports.Inspect(database);
        Assert.Equal(2, preview.Summary["Users"]); Assert.Equal(1, preview.Summary["Sales"]); Assert.Equal(1, preview.Summary["Customers"]);
        Assert.False(preview.RequiresMigration);
        var result = imports.Import(preview.Id, Path.Combine(_directory, "recovered"), "admin", _password);
        Assert.Equal(sourceData, Hash(database)); Assert.Equal(sourceWal, Hash(database + "-wal"));
        foreach (var (table, content) in preserved) Assert.Equal(content, TableContent(result.DatabasePath, table));
        var restored = new PosService(new SqlitePosStore(result.DatabasePath, pooling: false), _hasher);
        restored.Login("admin", _password);
        Assert.Equal(2, restored.ListUsers().Count);
        Assert.Equal(sale.Id, Assert.Single(restored.ListSales()).Id);
        Assert.Equal(gift.BalanceMinor, restored.FindBalance(gift.Code)!.BalanceMinor);
        Assert.Equal(sale.Id, restored.ConfirmSale(request).Id); Assert.Single(restored.ListSales());
        Assert.Equal(4, restored.GetInventory().Single(row => row.VariantId == item.VariantId && row.LocationId == location && row.Condition == InventoryCondition.Salable).Quantity);
        Assert.Contains(restored.ListAudit(), row => row.Action == "base.importada");
        var cashier = new PosService(new SqlitePosStore(result.DatabasePath, pooling: false), _hasher);
        Assert.Equal(UserRole.Cashier, cashier.Login("cajera", _password).Role);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void HistoricalSamePosDatabaseMigratesOnlyTheCopyAndRetainsTheAdministrator(int version)
    {
        var (database, _) = Source(version);
        var original = Hash(database);
        using var imports = Importer();
        var preview = imports.Inspect(database);
        Assert.Equal(version, preview.SourceSchemaVersion); Assert.Equal(8, preview.TargetSchemaVersion); Assert.True(preview.RequiresMigration);
        var result = imports.Import(preview.Id, Path.Combine(_directory, "restored"), "admin", _password);
        Assert.Equal(original, Hash(database));
        using (var originalConnection = Open(database)) Assert.Equal(version, Scalar(originalConnection, "SELECT MAX(Version) FROM SchemaMigrations"));
        var recovered = new PosService(new SqlitePosStore(result.DatabasePath, pooling: false), _hasher);
        recovered.Login("admin", _password); Assert.Equal(8, recovered.GetDiagnostics().SchemaVersion);
        Assert.Equal("Tienda de ensayo", recovered.GetPublicProfile()!.StoreName);
    }

    [Theory]
    [InlineData("db")]
    [InlineData("zip")]
    public void SourceChangedAfterPreviewRequiresAnewReviewAndDoesNotPublishADestination(string kind)
    {
        var (database, _) = Source(); var source = database;
        if (kind == "zip") source = new DatabaseBackup().Create(database, _directory, Path.Combine(_directory, "source.zip")).ArchivePath;
        using var imports = Importer(); var preview = imports.Inspect(source);
        if (kind == "db")
        {
            using var connection = Open(database);
            Execute(connection, "INSERT INTO Settings(Key,Value) VALUES('import-test-change','changed')");
        }
        else File.AppendAllText(source, "changed", Encoding.UTF8);
        var destination = Path.Combine(_directory, "destination");
        Assert.Equal("import_changed", Assert.Throws<PosException>(() => imports.Import(preview.Id, destination, "admin", _password)).Code);
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public void ZipAndDirectDatabaseImportVerifiedImagesAndNeverReplaceExistingData()
    {
        var (database, service) = Source();
        var images = Path.Combine(_directory, "source", "images"); Directory.CreateDirectory(images);
        byte[] content = [1, 2, 3, 4, 5]; var key = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant() + ".png";
        File.WriteAllBytes(Path.Combine(images, key), content);
        var item = Assert.Single(service.CreateMatrix(new(new("IMG", "Prenda"), ["M"], ["Rojo"], 10m, 5m)));
        using (var connection = Open(database)) Execute(connection, "UPDATE Products SET ImagePath='" + key + "' WHERE Id='" + item.ProductId + "'");
        var zip = new DatabaseBackup().Create(database, images, Path.Combine(_directory, "valid.zip")).ArchivePath;
        var zipHash = Hash(zip); var sourceHash = Hash(database);
        using var imports = Importer();
        foreach (var source in new[] { database, zip })
        {
            var preview = imports.Inspect(source); Assert.Equal(1, preview.ImageCount);
            var occupied = Path.Combine(_directory, "occupied"); Directory.CreateDirectory(occupied);
            var sentinel = Path.Combine(occupied, "keep.txt"); File.WriteAllText(sentinel, "conservar");
            Assert.Equal("import_destination", Assert.Throws<PosException>(() => imports.Import(preview.Id, occupied, "admin", _password)).Code);
            Assert.Equal("conservar", File.ReadAllText(sentinel));
            var empty = Path.Combine(_directory, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(empty);
            var result = imports.Import(preview.Id, empty, "admin", _password);
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(result.Directory, "images", key)));
        }
        Assert.Equal(zipHash, Hash(zip)); Assert.Equal(sourceHash, Hash(database));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("altered")]
    public void MissingOrAlteredImagePreventsPublishingAnIncompleteCopy(string kind)
    {
        var (database, service) = Source();
        var item = Assert.Single(service.CreateMatrix(new(new("IMG", "Prenda"), ["M"], ["Rojo"], 10m, 5m)));
        var key = new string('a', 64) + ".png";
        using (var connection = Open(database)) Execute(connection, "UPDATE Products SET ImagePath='" + key + "' WHERE Id='" + item.ProductId + "'");
        var images = Path.Combine(_directory, "source", "images"); Directory.CreateDirectory(images);
        if (kind == "altered") File.WriteAllBytes(Path.Combine(images, key), [1, 2, 3]);
        using var imports = Importer();
        Assert.Equal("backup_image", Assert.Throws<PosException>(() => imports.Inspect(database)).Code);
    }

    [Theory]
    [InlineData("unrelated")]
    [InlineData("future")]
    [InlineData("checksum")]
    [InlineData("corrupt")]
    public void RejectsForeignFutureTamperedAndCorruptDatabasesWithoutChangingSource(string kind)
    {
        string database;
        if (kind is "unrelated" or "corrupt")
        {
            database = Path.Combine(_directory, "invalid.db");
            if (kind == "corrupt") File.WriteAllText(database, "this is not sqlite");
            else { using var connection = Open(database, create: true); Execute(connection, "CREATE TABLE OtherData(Id INTEGER PRIMARY KEY)"); }
        }
        else
        {
            (database, _) = Source(); using var connection = Open(database);
            Execute(connection, kind == "future" ? "INSERT INTO SchemaMigrations VALUES(999,'999_future.sql','future','2026-12-09T00:00:00Z')" : "UPDATE SchemaMigrations SET Checksum='altered' WHERE Version=1");
        }
        var original = Hash(database); using var imports = Importer();
        var error = Assert.Throws<PosException>(() => imports.Inspect(database));
        Assert.StartsWith("backup_", error.Code, StringComparison.Ordinal); Assert.Equal(original, Hash(database));
    }

    [Fact]
    public void ImportRequiresSourceAdministratorAndCredentialsNeverChangeTheOriginalAccount()
    {
        var (database, service) = Source();
        service.CreateUser(new("cajera", "Cajera de ensayo", UserRole.Cashier, _password));
        var original = Hash(database); using var imports = Importer(); var preview = imports.Inspect(database);
        var destination = Path.Combine(_directory, "restored");
        Assert.Equal("invalid_credentials", Assert.Throws<PosException>(() => imports.Import(preview.Id, destination, "admin", "incorrecta")).Code);
        Assert.Equal("import_administrator", Assert.Throws<PosException>(() => imports.Import(preview.Id, destination, "cajera", _password)).Code);
        Assert.Equal(original, Hash(database)); Assert.False(Directory.Exists(destination));
        _ = imports.Import(preview.Id, destination, "admin", _password);
        Assert.Equal(original, Hash(database));
        Assert.Equal("import_preview", Assert.Throws<PosException>(() => imports.Import(preview.Id, Path.Combine(_directory, "second"), "admin", _password)).Code);
    }

    [Fact]
    public void DefaultHasherAcceptsExistingPbkdf2Administrator()
    {
        var database = Path.Combine(_directory, "source.db");
        var service = new PosService(new SqlitePosStore(database, pooling: false), new Pbkdf2PasswordHasher());
        service.Initialize(); Configure(service);
        using var imports = new DatabaseImportService(); var preview = imports.Inspect(database);
        var result = imports.Import(preview.Id, Path.Combine(_directory, "restored"), "admin", _password);
        var restored = new PosService(new SqlitePosStore(result.DatabasePath, pooling: false), new Pbkdf2PasswordHasher());
        Assert.Equal(UserRole.Administrator, restored.Login("admin", _password).Role);
    }

    [Fact]
    public void SharedSqliteSourceAndDestinationAreRejectedBeforeAccessingTheNetwork()
    {
        var (database, _) = Source(); using var imports = Importer();
        Assert.Equal("database_network", Assert.Throws<PosException>(() => imports.Inspect(@"\\not-a-real-pos-server\data\posropa.db")).Code);
        var preview = imports.Inspect(database);
        Assert.Equal("database_network", Assert.Throws<PosException>(() => imports.Import(preview.Id,
            @"\\not-a-real-pos-server\data\restored", "admin", _password)).Code);
    }

    [Fact]
    public void ExpiredPreviewCannotImportAndDisposedServiceCannotBeReused()
    {
        var (database, _) = Source(); var clock = new ImportClock();
        var imports = new DatabaseImportService(clock, _hasher); var preview = imports.Inspect(database);
        clock.Utc = clock.Utc.AddMinutes(31);
        Assert.Equal("import_preview", Assert.Throws<PosException>(() => imports.Import(preview.Id, Path.Combine(_directory, "restored"), "admin", _password)).Code);
        imports.Dispose(); Assert.Throws<ObjectDisposedException>(() => imports.Inspect(database));
    }

    private (string Database, PosService Service) Source(int version = 8)
    {
        var database = Path.Combine(_directory, "source", "data", "posropa.db");
        var store = new SqlitePosStore(database, pooling: false); store.ApplyMigrations(version);
        var service = new PosService(store, _hasher); Configure(service);
        if (version == 8) service.Login("admin", _password);
        return (database, service);
    }
    private void Configure(PosService service) => service.Setup(new("Tienda de ensayo", "Principal", "Caja", "Terminal", "CO", "COP", 2,
        "America/Bogota", true, 5, "admin", "Administrador", _password));
    private DatabaseImportService Importer() => new(passwords: _hasher);
    private static byte[] Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SHA256.HashData(stream);
    }
    private static SqliteConnection Open(string database, bool create = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        connection.Open(); return connection;
    }
    private static void Execute(SqliteConnection connection, string sql) { using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }
    private static long Scalar(SqliteConnection connection, string sql) { using var command = connection.CreateCommand(); command.CommandText = sql; return (long)command.ExecuteScalar()!; }
    private static string TableContent(string database, string table)
    {
        using var connection = Open(database); using var command = connection.CreateCommand(); command.CommandText = "SELECT * FROM \"" + table + "\" ORDER BY rowid";
        using var reader = command.ExecuteReader(); var text = new StringBuilder();
        while (reader.Read()) { for (var index = 0; index < reader.FieldCount; index++) text.Append(reader.GetValue(index)).Append('|'); text.AppendLine(); }
        return text.ToString();
    }
    private sealed class FastHasher : IPasswordHasher
    {
        public string Hash(string password) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        public bool Verify(string password, string encodedHash) => Hash(password) == encodedHash;
        public void SimulateVerification(string password) => _ = Hash(password);
    }
    private sealed class ImportClock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Utc;
    }
    public void Dispose()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaImportTests")) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(_directory).StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
