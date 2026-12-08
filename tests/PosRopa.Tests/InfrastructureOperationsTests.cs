using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class InfrastructureOperationsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaInfrastructureTests");
    private readonly string _directory;

    public InfrastructureOperationsTests()
    {
        _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void ReceiptHasBarcodeFeedAndCutWithoutDrawerPulse()
    {
        var profile = new PrinterProfile(PaperWidthMm: 58, TicketCode128: "V-00000001");
        var bytes = EscPosEncoder.Receipt("COP 100,00\nGracias", profile);
        Assert.True(bytes.AsSpan().StartsWith(new byte[] { 0x1b, 0x40, 0x1b, 0x74, 2 }));
        Assert.True(bytes.AsSpan().EndsWith(new byte[] { 0x1b, 0x64, 3, 0x1d, 0x56, 1 }));
        Assert.True(bytes.AsSpan().IndexOf(new byte[] { 0x1d, 0x6b, 73 }) >= 0);
        Assert.True(bytes.AsSpan().IndexOf(new byte[] { 0x1b, 0x70 }) < 0);
        Assert.Equal(new byte[] { 0x1b, 0x70, 0, 50, 50 }, EscPosEncoder.Drawer(profile, new DrawerPulse()));
    }

    [Fact]
    public void ReceiptRejectsInjectedEscPosCommandsAndOversizedBarcode()
    {
        Assert.Equal("printer_content", Assert.Throws<PosException>(() => EscPosEncoder.Receipt("Nombre\u001bp\0", new())).Code);
        Assert.Equal("printer_barcode", Assert.Throws<PosException>(() => EscPosEncoder.Receipt("Ticket", new(TicketCode128: new string('A', 40)))).Code);
        Assert.Equal("printer_encoding", Assert.Throws<PosException>(() => EscPosEncoder.Receipt("Texto", new(EncodingName: "utf-8"))).Code);
    }

    [Fact]
    public void ProfileAndDrawerRejectInvalidHostPortAndDurations()
    {
        Assert.Equal("printer_profile", Assert.Throws<PosException>(() => EscPosEncoder.Validate(new(Transport: PrinterTransport.Tcp, Host: "tcp://printer/path"))).Code);
        Assert.Equal("printer_profile", Assert.Throws<PosException>(() => EscPosEncoder.Validate(new(Transport: PrinterTransport.Tcp, Host: "localhost", Port: 0))).Code);
        Assert.Equal("drawer_profile", Assert.Throws<PosException>(() => EscPosEncoder.Drawer(new(), new(OnMilliseconds: 101))).Code);
    }

    [Fact]
    public void SimulatorInjectsUncertaintyAndReprintNeverPulsesDrawer()
    {
        var fake = new SimulatedReceiptPrinter { FailNext = true };
        Assert.Equal(PrinterDeliveryState.Uncertain, fake.Print("Original", new()).State);
        Assert.Equal(PrinterDeliveryState.Simulated, fake.Print("COPIA", new()).State);
        Assert.Equal(2, fake.PrintCount);
        Assert.Equal(0, fake.DrawerCount);
        _ = fake.Pulse(new(), new());
        Assert.Equal(1, fake.DrawerCount);
    }

    [Fact]
    public void PrinterMaintenanceAttemptIsDurableAndNeverTouchesSaleStockOrDrawer()
    {
        var store = new SqlitePosStore(Path.Combine(_directory, "maintenance.db"));
        var fake = new SimulatedReceiptPrinter { FailNext = true };
        var service = new PosService(store, new Pbkdf2PasswordHasher(), receiptPrinter: fake, drawerController: fake);
        service.Initialize();
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        service.Setup(new("Prueba de impresora", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 5, "admin", "Admin", password));
        service.Login("admin", password);
        var id = Guid.NewGuid();
        Assert.Equal(ExternalState.Reconcile, service.PrintPrinterTest(id).State);
        Assert.Equal(ExternalState.Reconcile, service.PrintPrinterTest(id).State);
        Assert.Equal(1, fake.PrintCount); Assert.Equal(0, fake.DrawerCount);
        Assert.Empty(service.ListSales()); Assert.Empty(service.GetInventoryLedger());
        Assert.Contains(service.ListAudit(), entry => entry.Action == "impresora.prueba");
    }

    [Fact]
    public void ShiftClosurePrintingKeepsHistoricalTotalsAndNeverRepeatsUncertainOutputOrDrawer()
    {
        var store = new SqlitePosStore(Path.Combine(_directory, "closure.db"));
        var fake = new SimulatedReceiptPrinter { FailNext = true };
        var printer = new ObservingPrinter(fake, () =>
        {
            var sending = store.Read(data => data.ListState<ShiftPrintJob>("shift-print").Single(item => item.State == "Sending"));
            Assert.True(sending.Attempts > 0); Assert.NotNull(sending.LastAttemptUtc);
        });
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)); var hasher = new Pbkdf2PasswordHasher();
        var service = new PosService(store, hasher, receiptPrinter: printer, drawerController: fake);
        service.Initialize(); service.Setup(new("Tienda original", "Sucursal original", "Caja original", "Terminal", "CO", "COP", 2, "America/Bogota", true, 5, "admin", "Admin", password));
        service.Login("admin", password);
        var variant = service.CreateMatrix(new(new("CAM", "Camiseta"), ["M"], ["Negro"], 20m, 10m)).Single();
        var location = service.GetInventoryLocations()[0].Id;
        service.AdjustStock(new(Guid.NewGuid(), variant.VariantId, location, InventoryCondition.Salable, 10, 0, "Apertura", 10m));
        var shift = service.OpenShift(Guid.NewGuid(), 5000);
        Assert.Equal("closure_open", Assert.Throws<PosException>(() => service.PrintShiftClosure(Guid.NewGuid(), shift.Id)).Code);
        var sale = service.ConfirmSale(new(Guid.NewGuid(), location, [new(variant.VariantId, 5)], [new(TenderKind.Cash, 10000, 10000)]));
        service.ConfirmSale(new(Guid.NewGuid(), location, [new(variant.VariantId, 2)], [new(TenderKind.ManualCard, 4000, 0, "MAN-DEMO")]));
        service.ReturnSale(new(Guid.NewGuid(), sale.Id, [new(sale.Lines[0].Id, 1, StockDisposition.Salable)], TenderKind.Cash, "Devolución de una prenda"));
        service.MoveCash(Guid.NewGuid(), -3000, "Retiro verificado");
        var count = service.SubmitCashCount(Guid.NewGuid(), 9800, "98,00 contado", "Faltan dos");
        var closed = service.CloseShift(Guid.NewGuid(), count.Id, "Faltan dos");
        var ledgerCount = service.GetInventoryLedger().Count;
        var cashCount = store.Read(data => data.ListState<CashEntry>("cash").Count);
        var operation = Guid.NewGuid(); var first = service.PrintShiftClosure(operation, shift.Id);
        Assert.Equal("Uncertain", first.State); Assert.Contains("Fondo inicial 50.00 COP", first.Content);
        Assert.Contains("Esperado 100.00 COP", first.Content); Assert.Contains("Contado 98.00 COP", first.Content);
        Assert.Contains("Diferencia -2.00 COP", first.Content); Assert.Contains("Tarjeta manual 40.00 COP", first.Content);
        Assert.Equal(first, service.PrintShiftClosure(operation, shift.Id)); Assert.Equal(1, fake.PrintCount);
        Assert.Equal("closure_original", Assert.Throws<PosException>(() => service.PrintShiftClosure(Guid.NewGuid(), shift.Id)).Code);
        service.UpdateSettings(new("Nombre actual", "Sucursal actual", "Caja actual", "Terminal", "CO", "COP", 2, "America/Bogota", true, 5));
        var reopened = new PosService(store, hasher, receiptPrinter: printer, drawerController: fake); reopened.Login("admin", password);
        var copyOperation = Guid.NewGuid(); var copy = reopened.PrintShiftClosure(copyOperation, shift.Id, true, "Reposición del comprobante");
        Assert.Equal("Simulated", copy.State); Assert.StartsWith("*** COPIA DE CIERRE ***", copy.Content);
        Assert.Contains("Tienda original", copy.Content); Assert.DoesNotContain("Nombre actual", copy.Content);
        Assert.Contains("Reposición del comprobante", copy.Content); Assert.Contains("Esperado 100.00 COP", copy.Content);
        Assert.Equal(copy, reopened.PrintShiftClosure(copyOperation, shift.Id, true, "Reposición del comprobante"));
        Assert.Equal(2, fake.PrintCount); Assert.Equal(0, fake.DrawerCount);
        Assert.Equal(closed, reopened.ListShifts().Single().Shift); Assert.Equal(2, reopened.ListSales().Count);
        Assert.Equal(ledgerCount, reopened.GetInventoryLedger().Count); Assert.Equal(cashCount, store.Read(data => data.ListState<CashEntry>("cash").Count));
        Assert.Contains(reopened.ListAudit(), entry => entry.Action == "cierre.copia.preparada" && entry.Reason == "Reposición del comprobante");
        var terminal = reopened.RegisterTerminal(Guid.NewGuid(), Guid.NewGuid(), "Otra sucursal", "Otra caja", "Otra terminal", [reopened.GetSession()!.UserId]);
        var otherBranch = new PosService(new SqlitePosStore(store.DatabasePath, terminal.Id), hasher, receiptPrinter: printer); otherBranch.Login("admin", password);
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => otherBranch.PrintShiftClosure(Guid.NewGuid(), shift.Id, true, "Otra sucursal")).Code);
        reopened.CreateUser(new("cajero", "Otro cajero", UserRole.Cashier, password));
        var cashier = new PosService(store, hasher, receiptPrinter: printer); cashier.Login("cajero", password);
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => cashier.PrintShiftClosure(Guid.NewGuid(), shift.Id, true, "Otro operador")).Code);
        Assert.Equal(2, fake.PrintCount);
    }

    [Fact]
    public void ShiftClosureKnownFailureBeforeSendCanRetrySameOperationWithoutAnotherClosure()
    {
        var store = new SqlitePosStore(Path.Combine(_directory, "closure-retry.db")); var printer = new FailingBeforeSendPrinter();
        var service = new PosService(store, new Pbkdf2PasswordHasher(), receiptPrinter: printer);
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)); service.Initialize();
        service.Setup(new("Cierre sin venta", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 5, "admin", "Admin", password)); service.Login("admin", password);
        var shift = service.OpenShift(Guid.NewGuid(), 0); var count = service.SubmitCashCount(Guid.NewGuid(), 0, "Sin efectivo", "");
        service.CloseShift(Guid.NewGuid(), count.Id, ""); var operation = Guid.NewGuid();
        var first = service.PrintShiftClosure(operation, shift.Id); Assert.Equal("Failed", first.State);
        var retried = service.PrintShiftClosure(operation, shift.Id); Assert.Equal("Simulated", retried.State); Assert.Equal(2, retried.Attempts);
        Assert.Equal(first.Content, retried.Content); Assert.Equal(retried, service.PrintShiftClosure(operation, shift.Id)); Assert.Equal(2, printer.Attempts);
        Assert.Single(service.ListShifts()); Assert.Empty(service.ListSales());
    }

    [Fact]
    public async Task TcpReceivesEscPosButDoesNotClaimPhysicalPrinting()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var profile = new PrinterProfile(Transport: PrinterTransport.Tcp, Host: "127.0.0.1", Port: port);
        var receive = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var memory = new MemoryStream();
            await client.GetStream().CopyToAsync(memory);
            return memory.ToArray();
        });
        var result = new ReceiptPrinter().Print("Ticket TCP", profile);
        Assert.Equal(PrinterDeliveryState.Uncertain, result.State);
        Assert.Equal(EscPosEncoder.Receipt("Ticket TCP", profile), await receive.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void OnlineBackupIncludesCommittedWalDataAndRestorePreservesTablesAndImages()
    {
        var database = Database();
        var imageDirectory = Path.Combine(_directory, "images");
        Directory.CreateDirectory(imageDirectory);
        var image = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0 };
        var imageKey = Convert.ToHexString(SHA256.HashData(image)).ToLowerInvariant() + ".png";
        File.WriteAllBytes(Path.Combine(imageDirectory, imageKey), image);
        using var live = Open(database);
        Execute(live, "INSERT INTO BackupProbe VALUES(1,'committed in WAL')");
        using (var command = live.CreateCommand())
        {
            command.CommandText = "INSERT INTO Products(Id,Reference,Name,Category,Brand,Collection,Season,ImagePath,Active) VALUES($id,'REF','Prenda','','','','',$image,1)";
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
            command.Parameters.AddWithValue("$image", imageKey); command.ExecuteNonQuery();
        }
        Assert.True(File.Exists(database + "-wal"));
        var backup = new DatabaseBackup();
        var result = backup.Create(database, imageDirectory, Path.Combine(_directory, "saved.zip"));
        Assert.Equal(1, result.Manifest.TableRows["BackupProbe"]);
        var restored = backup.RestoreOffline(result.ArchivePath, Path.Combine(_directory, "restored"));
        using var connection = Open(restored.DatabasePath);
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT Value FROM BackupProbe WHERE Id=1";
        Assert.Equal("committed in WAL", query.ExecuteScalar());
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(restored.Directory, "images", imageKey)));
        Assert.Equal(result.Manifest.SchemaVersion, restored.Manifest.SchemaVersion);
    }

    [Fact]
    public void BackupRefusesOverwriteAndRestoreLeavesNonemptyDestinationUntouched()
    {
        var database = Database(); var backup = new DatabaseBackup();
        var archive = Path.Combine(_directory, "saved.zip");
        _ = backup.Create(database, Path.Combine(_directory, "images"), archive);
        var before = File.ReadAllBytes(archive);
        Assert.Equal("backup_destination", Assert.Throws<PosException>(() => backup.Create(database, _directory, archive)).Code);
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Equal("restore_destination", Assert.Throws<PosException>(() => backup.RestoreOffline(archive, _directory)).Code);
        Assert.True(File.Exists(database));
    }

    [Fact]
    public void TamperedPayloadAndUnsafeZipPathsAreRejectedBeforePublication()
    {
        var database = Database(); var backup = new DatabaseBackup();
        var archive = Path.Combine(_directory, "saved.zip");
        _ = backup.Create(database, Path.Combine(_directory, "images"), archive);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("data/posropa.db")!;
            using var existing = new MemoryStream(); using (var source = entry.Open()) source.CopyTo(existing);
            var bytes = existing.ToArray(); bytes[^1] ^= 1; entry.Delete();
            using var changed = zip.CreateEntry("data/posropa.db").Open(); changed.Write(bytes);
        }
        var destination = Path.Combine(_directory, "restored");
        Assert.Equal("backup_hash", Assert.Throws<PosException>(() => backup.RestoreOffline(archive, destination)).Code);
        Assert.False(Directory.Exists(destination));
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            using var malicious = zip.CreateEntry("../outside.txt").Open(); malicious.WriteByte(1);
        }
        Assert.Equal("backup_archive", Assert.Throws<PosException>(() => backup.Inspect(archive)).Code);
        Assert.False(File.Exists(Path.Combine(_directory, "outside.txt")));
    }

    [Fact]
    public void RetentionDeletesOnlyOlderVerifiedBackups()
    {
        var database = Database(); var clock = new BackupClock(); var backup = new DatabaseBackup(clock);
        var directory = Path.Combine(_directory, "archives"); Directory.CreateDirectory(directory);
        var oldest = Path.Combine(directory, "first.zip");
        _ = backup.Create(database, _directory, oldest);
        clock.Now = clock.Now.AddDays(1);
        var latest = Path.Combine(directory, "second.zip");
        _ = backup.Create(database, _directory, latest);
        var unrelated = Path.Combine(directory, "other.zip"); File.WriteAllText(unrelated, "unrelated");
        var retention = backup.ApplyRetention(directory, 1);
        Assert.Equal(new[] { oldest }, retention.Deleted);
        Assert.Equal(new[] { unrelated }, retention.Ignored);
        Assert.True(File.Exists(latest)); Assert.True(File.Exists(unrelated));
    }

    private string Database()
    {
        var path = Path.Combine(_directory, "active.db");
        new SqlitePosStore(path).Migrate();
        using var connection = Open(path);
        Execute(connection, "CREATE TABLE BackupProbe(Id INTEGER PRIMARY KEY,Value TEXT NOT NULL)");
        return path;
    }
    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open(); return connection;
    }
    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        var actual = Path.GetFullPath(_directory);
        if (!string.Equals(Path.GetDirectoryName(actual), Path.GetFullPath(_root), StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(actual), "N", out _)) throw new InvalidOperationException("Directorio de prueba inválido.");
        if (Directory.Exists(actual)) Directory.Delete(actual, recursive: true);
        GC.SuppressFinalize(this);
    }
    private sealed class BackupClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class ObservingPrinter(IReceiptPrinter inner, Action beforePrint) : IReceiptPrinter
    {
        public PrinterResult Print(string content, PrinterProfile profile) { beforePrint(); return inner.Print(content, profile); }
    }
    private sealed class FailingBeforeSendPrinter : IReceiptPrinter
    {
        public int Attempts { get; private set; }
        public PrinterResult Print(string content, PrinterProfile profile)
        {
            Attempts++;
            if (Attempts == 1) throw new PosException("printer_connect", "Fallo conocido anterior al envío.");
            return new(PrinterDeliveryState.Simulated, "simulated-closure", "Prueba simulada.");
        }
    }
}
