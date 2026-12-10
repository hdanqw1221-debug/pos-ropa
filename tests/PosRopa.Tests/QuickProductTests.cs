using System.Security.Cryptography;
using System.Text;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class QuickProductTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaQuickProducts", Guid.NewGuid().ToString("N"));
    private readonly string _password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
    private readonly PosService _service;
    private readonly SqlitePosStore _store;
    private readonly Guid _location;
    public QuickProductTests()
    {
        _store = new(Path.Combine(_root, "data", "posropa.db"), pooling: false);
        _service = new(_store, new Pbkdf2PasswordHasher()); _service.Initialize();
        _service.Setup(new("Alta ficticia", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Admin", _password));
        _service.Login("admin", _password); _location = _service.GetInventoryLocations()[0].Id;
    }
    private QuickProductRequest Request(string barcode = "001234500001") => new(Guid.NewGuid(), "Camiseta", barcode, 125.50m, 75.25m, 4, _location, "L", "Azul");
    [Fact]
    public void ProductCodeStockCostAndResultCommitOnceAndReplayAfterReopening()
    {
        var request = Request(); var result = _service.CreateQuickProduct(request);
        Assert.Equal("001234500001", result.Item.Barcodes.Single().Code);
        Assert.Equal(125.50m, result.Item.Price);
        Assert.Equal(4, _service.GetInventory().Single(stock => stock.VariantId == result.Item.VariantId && stock.LocationId == _location).Available);
        var reopened = new PosService(new SqlitePosStore(_store.DatabasePath, pooling: false), new Pbkdf2PasswordHasher()); reopened.Login("admin", _password);
        Assert.Equal(result.Item.VariantId, reopened.CreateQuickProduct(request).Item.VariantId);
        Assert.Single(reopened.SearchCatalog()); Assert.Single(reopened.GetInventoryLedger());
        Assert.Equal(75.25m, _service.GetInventory().First(item => item.VariantId == result.Item.VariantId).AverageUnitCost);
        Assert.Equal("operation_reused", Assert.Throws<PosException>(() => reopened.CreateQuickProduct(request with { Quantity = 5 })).Code);
        Assert.Equal(request.OperationId, _service.GetInventoryLedger().Single().OperationId);
    }
    [Fact]
    public void DuplicateCodeInvalidLocationAndInvalidAmountsLeaveNoPartialProductOrStock()
    {
        _service.CreateQuickProduct(Request());
        Assert.Equal("duplicate_barcode", Assert.Throws<PosException>(() => _service.CreateQuickProduct(Request())).Code);
        Assert.Throws<PosException>(() => _service.CreateQuickProduct(Request("OTRO") with { LocationId = Guid.NewGuid() }));
        Assert.Throws<PosException>(() => _service.CreateQuickProduct(Request("OTRO") with { Cost = -1 }));
        Assert.Throws<PosException>(() => _service.CreateQuickProduct(Request("OTRO") with { Quantity = -1 }));
        // El costo cabe en catálogo, pero excede el promedio de inventario después de insertar la variante: se revierte todo.
        Assert.Throws<PosException>(() => _service.CreateQuickProduct(Request("OTRO") with { Cost = 10_000_000_000_000m }));
        Assert.Throws<PosException>(() => _service.CreateQuickProduct(Request("OTRO") with { Cost = 10_000_000_000_000m, Quantity = 0 }));
        Assert.Single(_service.SearchCatalog()); Assert.Single(_service.GetInventoryLedger());
    }
    [Fact]
    public void GeneratedBarcodeIsShortUniqueAndZeroInitialQuantityCreatesNoMovement()
    {
        var first = _service.CreateQuickProduct(Request("") with { Quantity = 0 });
        var second = _service.CreateQuickProduct(Request(""));
        Assert.Matches("^[0-9]{12}$", first.Item.Barcodes[0].Code);
        Assert.NotEqual(first.Item.Barcodes[0].Code, second.Item.Barcodes[0].Code);
        Assert.Empty(_service.GetInventoryLedger(first.Item.VariantId)); Assert.Single(_service.GetInventoryLedger());
    }
    [Fact]
    public void ReplayRevalidatesPermissionsAndConflictsWithOtherInventoryUsesOfTheId()
    {
        var request = Request(); _service.CreateQuickProduct(request);
        Assert.Equal("operation_reused", Assert.Throws<PosException>(() => _service.CreateSupplier(request.OperationId, new("Proveedor"))).Code);
        _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password)); _service.Logout(); _service.Login("cajero", _password);
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => _service.CreateQuickProduct(request)).Code);
        Assert.All(_service.SearchCatalog(), item => Assert.Null(item.InitialCost));
    }
    [Fact]
    public void PendingRequestSurvivesNewInstancesAndCannotBeReplacedOrRemovedByAnotherRequest()
    {
        var path = Path.Combine(_root, "request.pending.json"); var pending = new PendingQuickInventory(Request(), null);
        new QuickInventoryJournal(path).Begin(pending);
        var reopened = new QuickInventoryJournal(path); Assert.Equal(pending, reopened.Read()); reopened.Begin(pending);
        var other = pending with { Product = Request("OTRA") };
        Assert.Equal("quick_pending", Assert.Throws<PosException>(() => reopened.Begin(other)).Code);
        Assert.Equal("quick_pending", Assert.Throws<PosException>(() => reopened.Complete(other)).Code);
        Assert.Equal(pending, reopened.Read()); reopened.Complete(pending); Assert.Null(reopened.Read());
    }
    [Fact]
    public void T150PresetWraps58MmWithAccentsAndHasNoCutterOrDrawerCommand()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var profile = PeripheralPresets.T150Usb58("T150 ensayo");
        Assert.Equal(58, profile.PaperWidthMm); Assert.Equal(PrinterTransport.WindowsRaw, profile.Transport); Assert.False(profile.Cut);
        var bytes = EscPosEncoder.Receipt("ÁÉÍÓÚ Ñ\n" + new string('X', 65), profile with { TicketCode128 = "001234500001" });
        Assert.True(bytes.AsSpan().IndexOf(new byte[] { 0x1b, 0x21, 0, 0x1d, 0x21, 0 }) >= 0);
        Assert.True(bytes.AsSpan().IndexOf(new byte[] { 0x1d, 0x56 }) < 0); Assert.True(bytes.AsSpan().IndexOf(new byte[] { 0x1b, 0x70 }) < 0);
        Assert.Contains(new string('X', 32) + "\n" + new string('X', 32) + "\nX\n", Encoding.GetEncoding("ibm850").GetString(bytes));
    }
    public void Dispose()
    {
        var absolute = Path.GetFullPath(_root); var allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaQuickProducts")) + Path.DirectorySeparatorChar;
        if (!absolute.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Destino fuera del ensayo.");
        if (Directory.Exists(absolute)) Directory.Delete(absolute, true);
    }
}
