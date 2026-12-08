using System.Text;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class DeliveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaDelivery", Guid.NewGuid().ToString("N"));
    private readonly SqlitePosStore _store;
    private readonly PosService _service;
    private readonly SimulatedReceiptPrinter _printer = new();
    private readonly CatalogItem _item;
    private readonly Guid _location;
    public DeliveryTests()
    {
        _store = new(Path.Combine(_directory, "data", "posropa.db"));
        _service = new(_store, new TestHasher(), receiptPrinter: _printer, drawerController: _printer);
        _service.Initialize(); _service.Setup(new("Tienda", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Admin", "Password-Prueba-123"));
        _service.Login("admin", "Password-Prueba-123");
        _item = _service.CreateMatrix(new(new("PRENDA", "Prenda"), ["M"], ["Negro"], 100m, 20m))[0];
        _location = _service.GetInventoryLocations()[0].Id;
        _service.AdjustStock(new(Guid.NewGuid(), _item.VariantId, _location, InventoryCondition.Salable, 5, 0, "Apertura", 20m));
        _service.OpenShift(Guid.NewGuid(), 5000);
    }
    private SaleRecord Sale() => _service.ConfirmSale(new(Guid.NewGuid(), _location, [new(_item.VariantId, 1)], [new(TenderKind.Cash, 10000, 10000)]));
    [Fact]
    public void UncertainPrintKeepsSaleAndExplicitCopyNeverPulsesDrawer()
    {
        var sale = Sale(); _printer.FailNext = true; var operation = Guid.NewGuid();
        var first = _service.PrintTicket(operation, sale.Id, false, "Original"); Assert.Equal("Uncertain", first.State);
        Assert.Equal("print_uncertain", Assert.Throws<PosException>(() => _service.PrintTicket(operation, sale.Id, false, "Original")).Code);
        var copy = _service.PrintTicket(Guid.NewGuid(), sale.Id, true, "Revisado sin papel"); Assert.Equal("Simulated", copy.State);
        Assert.Single(_service.ListSales()); Assert.Equal(4, _service.GetInventory().Single(item => item.LocationId == _location && item.Condition == InventoryCondition.Salable).Quantity);
        Assert.Equal(2, _printer.PrintCount); Assert.Equal(0, _printer.DrawerCount);
    }
    [Fact]
    public void DrawerAttemptCannotBeRepeatedByReusingTheOperation()
    {
        var operation = Guid.NewGuid(); _service.OpenDrawer(operation, "Prueba de cajón");
        Assert.Equal("drawer_attempted", Assert.Throws<PosException>(() => _service.OpenDrawer(operation, "Prueba de cajón")).Code);
        Assert.Equal(1, _printer.DrawerCount); Assert.Equal(0, _printer.PrintCount);
    }
    [Fact]
    public async Task TwoPreparedOriginalsCannotBothBeSentForTheSameSale()
    {
        var sale = Sale(); using var gate = new PausePreparedPrintStore(_store);
        var firstService = new PosService(gate, new TestHasher(), receiptPrinter: _printer);
        firstService.Login("admin", "Password-Prueba-123");
        var first = Task.Run(() => firstService.PrintTicket(Guid.NewGuid(), sale.Id, false, "Original A"));
        try
        {
            Assert.True(gate.Prepared.Wait(TimeSpan.FromSeconds(10)), "No se preparó el primer original.");
            var winner = _service.PrintTicket(Guid.NewGuid(), sale.Id, false, "Original B");
            Assert.Equal("Simulated", winner.State);
        }
        finally { gate.Resume.Set(); }
        Assert.Equal("print_original", (await Assert.ThrowsAsync<PosException>(async () => await first)).Code);
        Assert.Equal(1, _printer.PrintCount); Assert.Equal(0, _printer.DrawerCount); Assert.Single(_service.ListSales());
    }
    [Theory]
    [InlineData(100, 0, 0)]
    [InlineData(150, 5000, 0)]
    [InlineData(60, 0, 4000)]
    public void ExchangeUsesLinkedCreditAndOnlyCollectsTheDifference(int newPrice, long cashDifference, long remainingCredit)
    {
        var original = Sale();
        var replacement = _service.CreateMatrix(new(new("NUEVA", "Otra prenda"), ["M"], ["Azul"], newPrice, 25m))[0];
        _service.AdjustStock(new(Guid.NewGuid(), replacement.VariantId, _location, InventoryCondition.Salable, 1, 0, "Apertura", 25m));
        var operation = Guid.NewGuid(); var lines = new[] { new ReturnInput(original.Lines[0].Id, 1, StockDisposition.Salable) };
        var payments = cashDifference == 0 ? Array.Empty<TenderInput>() : [new TenderInput(TenderKind.Cash, cashDifference, cashDifference)];
        var exchange = _service.ExchangeWithCredit(operation, original.Id, lines, _location, [new(replacement.VariantId, 1)], payments, "Cambio de talla");
        var repeated = _service.ExchangeWithCredit(operation, original.Id, lines, _location, [new(replacement.VariantId, 1)], payments, "Cambio de talla");
        Assert.Equal(exchange.Id, repeated.Id); Assert.Equal(operation, exchange.ExchangeId);
        Assert.Equal(remainingCredit, _store.Read(data => data.ListState<BalanceRecord>("balance")).Sum(balance => balance.BalanceMinor));
        var cash = _store.Read(data => data.ListState<CashEntry>("cash"));
        Assert.Equal(10000 + cashDifference, cash.Where(entry => entry.Kind == TenderKind.Cash).Sum(entry => entry.AmountMinor));
        Assert.Equal(0, _service.GetInventory().Single(item => item.VariantId == replacement.VariantId && item.LocationId == _location && item.Condition == InventoryCondition.Salable).Quantity);
    }
    [Fact]
    public void ExchangeRollsBackReturnCreditAndCashIfReplacementIsUnavailable()
    {
        var original = Sale();
        var missing = _service.CreateMatrix(new(new("SIN", "Sin stock"), ["S"], ["Rojo"], 100m, 10m))[0];
        Assert.Throws<PosException>(() => _service.ExchangeWithCredit(Guid.NewGuid(), original.Id, [new(original.Lines[0].Id, 1, StockDisposition.Salable)], _location, [new(missing.VariantId, 1)], [], "Cambio"));
        Assert.Empty(_store.Read(data => data.ListState<ReturnRecord>("return"))); Assert.Empty(_store.Read(data => data.ListState<BalanceRecord>("balance"))); Assert.Single(_service.ListSales());
    }
    [Fact]
    public void AutomaticBackupIsLeasedAndRestoresCommercialDocumentsAndBalances()
    {
        var sale = Sale(); var planDirectory = Path.Combine(_directory, "backups"); _service.SaveBackupPlan(true, planDirectory, 24, 2);
        var worker = new BackupCoordinator(_store, Path.Combine(_directory, "images")); var backup = worker.RunIfDue();
        Assert.NotNull(backup); Assert.Null(new BackupCoordinator(_store, Path.Combine(_directory, "images")).RunIfDue());
        var restored = new DatabaseBackup().RestoreOffline(backup.ArchivePath, Path.Combine(_directory, "restored"));
        var other = new PosService(new SqlitePosStore(restored.DatabasePath), new TestHasher()); other.Initialize(); other.Login("admin", "Password-Prueba-123");
        Assert.Equal(sale.Id, Assert.Single(other.ListSales()).Id); Assert.Single(other.ListShifts());
        Assert.Equal(_service.GetInventory().Sum(item => item.Quantity), other.GetInventory().Sum(item => item.Quantity));
    }
    [Fact]
    public void DenominationCountKeepsTheCompositionAndRevealsExpectedOnlyAfterSubmission()
    {
        Assert.Null(Assert.Single(_service.ListShifts()).ExpectedMinor);
        var count = _service.SubmitDenominationCount(Guid.NewGuid(), [new(1000, 4), new(500, 2)], "Conteo por billetes");
        Assert.Equal(5000, count.CountedMinor); Assert.Contains("ValueMinor", count.Denominations); Assert.Equal(5000, Assert.Single(_service.ListShifts()).ExpectedMinor);
    }
    [Fact]
    public void ReportsProduceExactCsvExcelAndPdfArtifacts()
    {
        var sale = Sale(); var report = _service.GetOperationsReport(new(sale.BusinessDate, sale.BusinessDate));
        var exporter = new OperationsReportExporter();
        foreach (var extension in new[] { "csv", "xlsx", "pdf" }) exporter.Write(Path.Combine(_directory, "report." + extension), report);
        Assert.Contains(sale.Number, File.ReadAllText(Path.Combine(_directory, "report.csv"), Encoding.UTF8));
        using var book = new XLWorkbook(Path.Combine(_directory, "report.xlsx")); Assert.Equal("100.00", book.Worksheet(1).Cell(3, 9).GetString());
        var pdf = File.ReadAllText(Path.Combine(_directory, "report.pdf"), Encoding.Latin1); Assert.StartsWith("%PDF-1.4", pdf); Assert.Contains("startxref", pdf); Assert.Contains(sale.Number, pdf);
    }
    [Fact]
    public void ConfirmedFinancialDocumentsCannotBeChangedOrDeletedThroughTheStore()
    {
        var sale = Sale();
        Assert.Throws<PosException>(() => _store.Write(data => { data.SaveState("sale", sale.Id, sale with { TotalMinor = 1 }); return true; }));
        Assert.Equal(10000, _service.GetSale(sale.Id).TotalMinor);
    }
    [Fact]
    public void InventoryAndPurchaseReportsReconcileLedgerAndExportAllSheets()
    {
        var sale = Sale(); var supplier = _service.CreateSupplier(Guid.NewGuid(), new("Proveedor reporte"));
        var order = _service.CreatePurchaseOrder(new(Guid.NewGuid(), supplier.Id, [new(_item.VariantId, 10, 32m)]));
        _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, order.Version, _location, [new(order.Lines[0].Id, 6)], "Recepción reporte"));
        var filter = new InventoryReportFilter(sale.BusinessDate, sale.BusinessDate, _location, Size: "M", Color: "Negro", SupplierId: supplier.Id);
        var inventory = _service.GetInventoryReport(filter); var row = Assert.Single(inventory.Rows);
        Assert.Equal(10, row.ClosingQuantity); Assert.Equal(1, row.NetSoldUnits); Assert.Equal(10, inventory.Ledger.Sum(move => move.QuantityDelta));
        Assert.Equal(0.2m, row.Turnover); Assert.NotNull(row.CurrentAverageCostMinor);
        var purchases = _service.GetPurchaseReport(filter); var purchase = Assert.Single(purchases); Assert.Equal(6, purchase.Received); Assert.Equal(4, purchase.Pending);
        var path = Path.Combine(_directory, "bundle.xlsx");
        new OperationsReportExporter().Write(path, _service.GetOperationsReport(new(sale.BusinessDate, sale.BusinessDate)), inventory, purchases);
        using var book = new XLWorkbook(path); Assert.Equal(3, book.Worksheets.Count); Assert.Equal("PRENDA-M-NEGRO", book.Worksheet("Inventario").Cell(3, 1).GetString());
    }
    [Fact]
    public void OperationStatusAndReplaysCannotCrossBranchesEvenForTheSameAdministrator()
    {
        var request = new SaleRequest(Guid.NewGuid(), _location, [new(_item.VariantId, 1)], [new(TenderKind.Cash, 10000, 10000)]);
        _service.ConfirmSale(request); var original = _service.GetPublicProfile()!;
        var terminal = _service.RegisterTerminal(Guid.NewGuid(), Guid.NewGuid(), "Otra sucursal", "Caja 2", "Terminal 2", [_service.GetSession()!.UserId]);
        var other = new PosService(new SqlitePosStore(_store.DatabasePath, terminal.Id), new TestHasher()); other.Login("admin", "Password-Prueba-123");
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => other.GetOperationStatus(request.OperationId)).Code);
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => other.ConfirmSale(request)).Code);
        Assert.Equal(original.BranchId, _service.GetPublicProfile()!.BranchId); Assert.Single(_service.ListSales()); Assert.Empty(other.ListSales());
    }
    [Theory]
    [InlineData(13, "storage_full")]
    [InlineData(8, "database_access")]
    [InlineData(14, "database_access")]
    [InlineData(11, "database_corrupt")]
    [InlineData(26, "database_corrupt")]
    public void StorageFailureRollsBackWritesAndReturnsRecoverableMessageWithoutSql(int sqliteCode, string expectedCode)
    {
        const string key = "test.uncommitted-storage-write";
        var error = Assert.Throws<PosException>(() => _store.Write<bool>(data =>
        {
            data.SetSetting(key, "must-rollback");
            // Inyección del error del controlador: prueba la transacción y el mensaje,
            // sin llenar el disco ni modificar permisos de Windows.
            throw new SqliteException("INTERNAL SQL / customer payload must not reach operator", sqliteCode);
        }));
        Assert.Equal(expectedCode, error.Code); Assert.Null(_store.Read(data => data.GetSetting(key)));
        Assert.DoesNotContain("INTERNAL SQL", error.Message); Assert.DoesNotContain("customer payload", error.Message);
        if (sqliteCode == 13) Assert.Contains("mismo identificador", error.Message);
        Assert.Single(_service.ListShifts()); Assert.Empty(_service.ListSales());
    }
    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaDelivery")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(_directory).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        Directory.Delete(_directory, true);
    }
    private sealed class TestHasher : IPasswordHasher
    { public string Hash(string password) => "TEST-ONLY:" + password; public bool Verify(string password, string encodedHash) => encodedHash == Hash(password); public void SimulateVerification(string password) { } }
    private sealed class PausePreparedPrintStore(IPosStore inner) : IPosStore, IDisposable
    {
        public ManualResetEventSlim Prepared { get; } = new(false);
        public ManualResetEventSlim Resume { get; } = new(false);
        public string DatabasePath => inner.DatabasePath;
        public void Migrate() => inner.Migrate();
        public T Read<T>(Func<IPosData, T> operation) => inner.Read(operation);
        public T Write<T>(Func<IPosData, T> operation)
        {
            var result = inner.Write(operation);
            if (result is PrintJob { State: "Ready" })
            {
                Prepared.Set();
                if (!Resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("El ensayo no liberó el original preparado.");
            }
            return result;
        }
        public void Dispose() { Prepared.Dispose(); Resume.Dispose(); }
    }
}
