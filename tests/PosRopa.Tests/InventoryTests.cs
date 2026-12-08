using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class InventoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaInventoryTests");
    private readonly string _directory;
    private readonly string _password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
    private readonly SqlitePosStore _store;
    private readonly PosService _service;
    private readonly Pbkdf2PasswordHasher _hasher = new();
    private readonly IReadOnlyList<CatalogItem> _items;
    private readonly Guid _origin;
    private readonly Guid _destination;

    public InventoryTests()
    {
        _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        _store = new(Path.Combine(_directory, "inventory.db"));
        _service = new(_store, _hasher); _service.Initialize();
        _service.Setup(new("Inventario Demo", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 5, "admin", "Admin", _password));
        _service.Login("admin", _password);
        _items = _service.CreateMatrix(new(new("CAM", "Camiseta", "Ropa"), ["M", "L"], ["Negro"], 50m, 20m, 2));
        var locations = _service.GetInventoryLocations(); _origin = locations[0].Id; _destination = locations[1].Id;
    }
    private PosService Other()
    {
        var other = new PosService(new SqlitePosStore(_store.DatabasePath), _hasher); other.Login("admin", _password); return other;
    }
    private StockBalance Balance(Guid? variantId = null, Guid? locationId = null, InventoryCondition condition = InventoryCondition.Salable) =>
        _store.Read(data => data.GetStockBalance(variantId ?? _items[0].VariantId, locationId ?? _origin, condition));
    private StockAdjustmentRequest Adjustment(int quantity, decimal? cost = null, Guid? variantId = null) =>
        new(Guid.NewGuid(), variantId ?? _items[0].VariantId, _origin, InventoryCondition.Salable, quantity,
            Balance(variantId).Version, "Apertura o ajuste verificado", cost);
    private PurchaseOrderRecord Order(int quantity = 10, decimal cost = 20m, decimal discount = 0) =>
        _service.CreatePurchaseOrder(new(Guid.NewGuid(), _service.CreateSupplier(Guid.NewGuid(), new("Proveedor " + Guid.NewGuid().ToString("N"))).Id,
            [new(_items[0].VariantId, quantity, cost, discount)]));
    private static void Error(string code, Action action) => Assert.Equal(code, Assert.Throws<PosException>(action).Code);

    [Fact]
    public void OpeningAndReceiptsProduceWeightedAverageAndLedgerBalances()
    {
        _service.AdjustStock(Adjustment(10, 20m)); _service.AdjustStock(Adjustment(5, 32m));
        Assert.Equal(15, Balance().Available);
        var profile = _service.GetPublicProfile()!;
        Assert.Equal(24m, InventoryCost.ToAmount(_store.Read(data => data.GetAverageCostMicros(_items[0].VariantId, profile.BranchId)), profile.CurrencyScale));
        var ledger = _service.GetInventoryLedger(_items[0].VariantId, _origin);
        Assert.Equal(Balance().Quantity, ledger.Sum(entry => entry.QuantityDelta));
        Assert.Equal(2, ledger.Count); Assert.All(ledger, entry => Assert.True(entry.Revalue));
        Assert.Equal(15, Other().GetInventory().Single(item => item.VariantId == _items[0].VariantId && item.LocationId == _origin).Available);
    }

    [Fact]
    public void AdjustmentRetrySurvivesRestartAndRejectsChangedPayload()
    {
        var request = Adjustment(10, 20m); var first = _service.AdjustStock(request);
        var second = Other().AdjustStock(request); Assert.Equal(first, second);
        Error("operation_reused", () => _service.AdjustStock(request with { QuantityDelta = 11 }));
        Assert.Equal(10, Balance().Quantity); Assert.Single(_service.GetInventoryLedger());
    }

    [Fact]
    public void PurchaseOfTenReceivesSixThenFourWithOverdeliveryAndDuplicateProtection()
    {
        var order = Order(); Assert.Equal(0, Balance().Quantity);
        var request = new ReceivePurchaseRequest(Guid.NewGuid(), order.Id, order.Version, _origin, [new(order.Lines[0].Id, 6)], "REM-001");
        var partial = _service.ReceivePurchase(request);
        Assert.Equal(PurchaseOrderStatus.PartiallyReceived, partial.Status); Assert.Equal(4, partial.Lines[0].Pending); Assert.Equal(6, Balance().Available);
        Assert.Equal(partial.Id, Other().ReceivePurchase(request).Id); Assert.Equal(6, Balance().Available);
        Error("over_receipt", () => _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, partial.Version, _origin, [new(order.Lines[0].Id, 5)], "REM-002")));
        Assert.Equal(6, Balance().Quantity); Assert.Equal(1, _service.GetPurchaseOrders().Single().Version);
        var complete = _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, partial.Version, _origin, [new(order.Lines[0].Id, 4)], "REM-002"));
        Assert.Equal(PurchaseOrderStatus.Received, complete.Status); Assert.Equal(0, complete.Lines[0].Pending); Assert.Equal(10, Balance().Available);
    }

    [Fact]
    public void InvalidSecondPurchaseLineRollsBackFirstReceiptCostAndDocument()
    {
        var supplier = _service.CreateSupplier(Guid.NewGuid(), new("Proveedor"));
        var order = _service.CreatePurchaseOrder(new(Guid.NewGuid(), supplier.Id, [new(_items[0].VariantId, 3, 25m), new(_items[1].VariantId, 3, 40m)]));
        Error("over_receipt", () => _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, 0, _origin, [new(order.Lines[0].Id, 2), new(order.Lines[1].Id, 4)], "REM")));
        Assert.Equal(0, Balance().Quantity); Assert.Equal(0, Balance(_items[1].VariantId).Quantity);
        Assert.Empty(_service.GetInventoryLedger()); Assert.All(_service.GetPurchaseOrders().Single().Lines, line => Assert.Equal(0, line.Received));
        Assert.Equal(20m, _service.GetInventory().First().AverageUnitCost);
    }

    [Fact]
    public void SupplierDiscountAndCumulativeReturnsAreBounded()
    {
        var order = Order(10, 32m, 25m);
        order = _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, 0, _origin, [new(order.Lines[0].Id, 10)], "REM"));
        Assert.Equal(24m, _service.GetInventory().First(item => item.LocationId == _origin).AverageUnitCost);
        var request = new ReturnPurchaseRequest(Guid.NewGuid(), order.Id, order.Version, _origin, [new(order.Lines[0].Id, 3)], "Error de referencia");
        var returned = _service.ReturnPurchase(request); Assert.Equal(3, returned.Lines[0].Returned); Assert.Equal(7, Balance().Available);
        _service.ReturnPurchase(request); Assert.Equal(7, Balance().Available);
        Error("over_return", () => _service.ReturnPurchase(request with { OperationId = Guid.NewGuid(), ExpectedVersion = returned.Version, Lines = [new(order.Lines[0].Id, 8)] }));
        Assert.Equal(7, Balance().Available);
    }

    [Fact]
    public void CancellingPartiallyReceivedPurchaseKeepsItsStockAndClosesPending()
    {
        var order = Order(); order = _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, 0, _origin, [new(order.Lines[0].Id, 6)], "REM"));
        var cancelled = _service.CancelPurchaseOrder(Guid.NewGuid(), order.Id, order.Version, "Proveedor no entrega pendientes");
        Assert.Equal(PurchaseOrderStatus.Cancelled, cancelled.Status); Assert.Equal(6, Balance().Quantity);
        Error("purchase_closed", () => _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, cancelled.Version, _origin, [new(order.Lines[0].Id, 4)], "REM-2")));
    }

    [Fact]
    public void TransferSeparatesTransitAndAuditsReceivingDifferences()
    {
        _service.AdjustStock(Adjustment(10, 20m));
        var transfer = _service.CreateStockTransfer(new(Guid.NewGuid(), _origin, _destination, [new(_items[0].VariantId, 6)]));
        Assert.Equal(10, Balance().Available);
        transfer = _service.DispatchStockTransfer(Guid.NewGuid(), transfer.Id, 0);
        Assert.Equal(4, Balance().Available); Assert.Equal(6, Balance().Transit); Assert.Equal(0, Balance(locationId: _destination).Available);
        var receive = new ReceiveTransferRequest(Guid.NewGuid(), transfer.Id, transfer.Version, [new(transfer.Lines[0].Id, 4)], "Dos unidades faltantes en recepción");
        var received = _service.ReceiveStockTransfer(receive);
        Assert.Equal(TransferStatus.Received, received.Status); Assert.Equal(0, Balance().Transit); Assert.Equal(4, Balance(locationId: _destination).Available);
        _service.ReceiveStockTransfer(receive); Assert.Equal(4, Balance(locationId: _destination).Available);
        Assert.Contains(_service.GetInventoryLedger(), entry => entry.Kind == "transfer_transit_difference" && entry.Reason == receive.Reason);
        var ledger = _service.GetInventoryLedger(); Assert.Equal(8, ledger.Sum(entry => entry.QuantityDelta + entry.TransitDelta));
    }

    [Fact]
    public void DispatchedTransferCanBeCancelledOnceReturningTransitToOrigin()
    {
        _service.AdjustStock(Adjustment(10));
        var transfer = _service.CreateStockTransfer(new(Guid.NewGuid(), _origin, _destination, [new(_items[0].VariantId, 6)]));
        transfer = _service.DispatchStockTransfer(Guid.NewGuid(), transfer.Id, 0);
        var op = Guid.NewGuid(); var cancelled = _service.CancelStockTransfer(op, transfer.Id, transfer.Version, "Mercancía recuperada");
        Assert.Equal(10, Balance().Available); Assert.Equal(0, Balance().Transit);
        _service.CancelStockTransfer(op, transfer.Id, transfer.Version, "Mercancía recuperada"); Assert.Equal(10, Balance().Available);
        Error("transfer_state", () => _service.DispatchStockTransfer(Guid.NewGuid(), transfer.Id, cancelled.Version));
    }

    [Fact]
    public void InvalidTransferReceptionRollsBackTransitAndDestination()
    {
        _service.AdjustStock(Adjustment(3));
        var transfer = _service.CreateStockTransfer(new(Guid.NewGuid(), _origin, _destination, [new(_items[0].VariantId, 3)]));
        transfer = _service.DispatchStockTransfer(Guid.NewGuid(), transfer.Id, 0);
        Error("over_receipt", () => _service.ReceiveStockTransfer(new(Guid.NewGuid(), transfer.Id, transfer.Version, [new(transfer.Lines[0].Id, 4)], "Error")));
        Assert.Equal(3, Balance().Transit); Assert.Equal(0, Balance(locationId: _destination).Quantity);
        Assert.Equal(TransferStatus.Dispatched, _service.GetStockTransfers().Single().Status);
    }

    [Fact]
    public void DamagedStockCannotBeSoldAndConditionChangePreservesOwnedUnits()
    {
        _service.AdjustStock(Adjustment(10));
        _service.ChangeStockCondition(Guid.NewGuid(), _items[0].VariantId, _origin, InventoryCondition.Salable, InventoryCondition.Damaged,
            3, Balance().Version, 0, "Daño en exhibición");
        Assert.Equal(7, Balance().Available); Assert.Equal(3, Balance(condition: InventoryCondition.Damaged).Quantity);
        Assert.Equal(0, Balance(condition: InventoryCondition.Damaged).Available);
        Assert.Equal(10, _service.GetInventoryLedger().Sum(entry => entry.QuantityDelta));
    }

    [Fact]
    public void ReservedUnitsCannotBeAdjustedAwayButCanBeConsumedWithReservationTogether()
    {
        _service.AdjustStock(Adjustment(3));
        var actor = _service.GetSession()!.UserId; var branch = _service.GetPublicProfile()!.BranchId;
        _store.Write(data => data.ApplyStockMovement(new(Guid.NewGuid(), Guid.NewGuid(), _items[0].VariantId, _origin, InventoryCondition.Salable,
            0, 2, 0, 2_000_000_000, false, "reservation", "Apartado", "A-1", DateTimeOffset.UtcNow, actor, branch)));
        Assert.Equal(1, Balance().Available);
        Error("insufficient_stock", () => _service.AdjustStock(Adjustment(-2)));
        _store.Write(data => data.ApplyStockMovement(new(Guid.NewGuid(), Guid.NewGuid(), _items[0].VariantId, _origin, InventoryCondition.Salable,
            -2, -2, 0, 2_000_000_000, false, "layaway_sale", "Entrega de apartado", "A-1", DateTimeOffset.UtcNow, actor, branch)));
        Assert.Equal(1, Balance().Quantity); Assert.Equal(0, Balance().Reserved);
    }

    [Fact]
    public void PhysicalCountRejectsConcurrentMovementAndRetainsOpenDocument()
    {
        _service.AdjustStock(Adjustment(10));
        var count = _service.CreatePhysicalCount(new(Guid.NewGuid(), _origin, [_items[0].VariantId]));
        _service.AdjustStock(Adjustment(-1));
        Error("stock_changed", () => _service.ApplyPhysicalCount(new(Guid.NewGuid(), count.Id, 0, [new(_items[0].VariantId, InventoryCondition.Salable, 8)], "Conteo físico")));
        Assert.Equal(9, Balance().Quantity); Assert.Equal(PhysicalCountStatus.Open, _service.GetPhysicalCounts().Single().Status);
    }

    [Fact]
    public void PhysicalCountAppliesAllLinesExactlyOnceAndPreservesCountedValues()
    {
        _service.AdjustStock(Adjustment(10)); _service.AdjustStock(Adjustment(6, variantId: _items[1].VariantId));
        var count = _service.CreatePhysicalCount(new(Guid.NewGuid(), _origin, _items.Select(item => item.VariantId).ToList()));
        var request = new ApplyPhysicalCountRequest(Guid.NewGuid(), count.Id, 0,
            [new(_items[0].VariantId, InventoryCondition.Salable, 9), new(_items[1].VariantId, InventoryCondition.Salable, 8)], "Diferencias verificadas por reconteo");
        var applied = _service.ApplyPhysicalCount(request); Assert.Equal(PhysicalCountStatus.Applied, applied.Status);
        Assert.Equal(9, Balance().Quantity); Assert.Equal(8, Balance(_items[1].VariantId).Quantity);
        Other().ApplyPhysicalCount(request); Assert.Equal(9, Balance().Quantity);
        Assert.Equal(new int?[] { 9, 8 }, applied.Lines.Select(line => line.CountedQuantity));
        Assert.Contains(_service.ListAudit(), entry => entry.OperationId == request.OperationId);
    }

    [Fact]
    public void CashierCanReadAvailabilityButCannotReadCostsOrChangeStock()
    {
        _service.AdjustStock(Adjustment(10));
        _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password));
        _service.Logout(); _service.Login("cajero", _password);
        Assert.All(_service.GetInventory(), item => Assert.Null(item.AverageUnitCost)); Assert.Equal(2, _service.GetInventoryLocations().Count);
        Error("forbidden", () => _service.AdjustStock(Adjustment(1)));
        Error("forbidden", () => _service.GetInventoryLedger()); Error("forbidden", () => _service.GetPurchaseOrders());
    }

    [Fact]
    public async Task ConcurrentLastUnitAdjustmentCommitsOneAndNeverNegative()
    {
        _service.AdjustStock(Adjustment(1)); var other = Other(); var version = Balance().Version;
        var outcomes = await Task.WhenAll(new[] { _service, other }.Select(service => Task.Run(() =>
        {
            try { service.AdjustStock(new(Guid.NewGuid(), _items[0].VariantId, _origin, InventoryCondition.Salable, -1, version, "Consumo concurrente")); return "ok"; }
            catch (PosException exception) { return exception.Code; }
        })));
        Assert.Single(outcomes, outcome => outcome == "ok"); Assert.Single(outcomes, outcome => outcome == "stock_changed");
        Assert.Equal(0, Balance().Quantity); Assert.Equal(2, _service.GetInventoryLedger().Count);
    }

    [Fact]
    public async Task ConcurrentSameOperationReturnsOneCommittedReceipt()
    {
        var order = Order(); var other = Other();
        var request = new ReceivePurchaseRequest(Guid.NewGuid(), order.Id, 0, _origin, [new(order.Lines[0].Id, 6)], "REM-ÚNICA");
        var results = await Task.WhenAll(new[] { _service, other }.Select(service => Task.Run(() => service.ReceivePurchase(request))));
        Assert.All(results, result => Assert.Equal(6, result.Lines[0].Received));
        Assert.Equal(6, Balance().Quantity); Assert.Single(_service.GetInventoryLedger());
    }

    [Fact]
    public void MinimumAlertsUseAvailableAndSupportVariantAttributesAndLocation()
    {
        _service.AdjustStock(Adjustment(3));
        var alerts = _service.GetInventory(new(_origin, "ropa", "m", "negro", true));
        Assert.Empty(alerts);
        var other = _service.GetInventory(new(_destination, "ropa", "m", "negro", true));
        Assert.Single(other); Assert.Equal(0, other[0].Available); Assert.Equal(2, other[0].MinimumStock);
    }

    [Fact]
    public void StockLedgerIsImmutableAtSqlLayer()
    {
        _service.AdjustStock(Adjustment(1));
        using var connection = new SqliteConnection($"Data Source={_store.DatabasePath}"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "UPDATE StockMovements SET QuantityDelta=99";
        Assert.Equal(19, Assert.Throws<SqliteException>(() => command.ExecuteNonQuery()).SqliteErrorCode);
        command.CommandText = "DELETE FROM StockMovements";
        Assert.Equal(19, Assert.Throws<SqliteException>(() => command.ExecuteNonQuery()).SqliteErrorCode);
        Assert.Equal(1, Balance().Quantity);
    }

    [Fact]
    public void FailureAfterMovementRollsBackBothLedgerAndAverageCost()
    {
        var branch = _service.GetPublicProfile()!.BranchId; var actor = _service.GetSession()!.UserId;
        Assert.Throws<InvalidOperationException>(() => _store.Write<bool>(data =>
        {
            data.ApplyStockMovement(new(Guid.NewGuid(), Guid.NewGuid(), _items[0].VariantId, _origin, InventoryCondition.Salable,
                10, 0, 0, InventoryCost.FromAmount(32m, 2), true, "receipt", "Prueba de reversión", "REF", DateTimeOffset.UtcNow, actor, branch));
            throw new InvalidOperationException("Fallo posterior");
        }));
        Assert.Equal(0, Balance().Quantity); Assert.Empty(_service.GetInventoryLedger());
        Assert.Equal(InventoryCost.FromAmount(20m, 2), _store.Read(data => data.GetAverageCostMicros(_items[0].VariantId, branch)));
    }

    [Theory]
    [InlineData("0.12345678", 2, 12345678L)]
    [InlineData("24", 0, 24000000L)]
    [InlineData("24.1234", 4, 241234000000L)]
    public void CostsPreserveSixDecimalsBeyondCurrencyScale(string amount, int scale, long expected)
    {
        var value = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, InventoryCost.FromAmount(value, scale)); Assert.Equal(value, InventoryCost.ToAmount(expected, scale));
    }

    [Fact]
    public void CostCalculationRejectsExcessPrecisionAndRoundsWeightedMicrosExplicitly()
    {
        Error("validation", () => InventoryCost.FromAmount(0.123456789m, 2));
        Error("validation", () => InventoryCost.FromAmount(decimal.MaxValue, 2));
        Assert.Equal(2_400_000_000, InventoryCost.Weighted(2_000_000_000, 10, 3_200_000_000, 5));
        Assert.Equal(2, InventoryCost.Weighted(1, 1, 2, 1));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        var target = Path.GetFullPath(_directory); var allowed = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
        if (!target.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Carpeta de prueba fuera de su raíz.");
        Directory.Delete(target, recursive: true);
    }
}
