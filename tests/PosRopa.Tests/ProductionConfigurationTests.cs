using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class ProductionConfigurationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaProduction-" + Guid.NewGuid().ToString("N"));
    private readonly SqlitePosStore _store;
    private readonly PosService _service;
    private readonly string _password = "Ensayo-" + Guid.NewGuid().ToString("N");
    private readonly Guid _variant, _location;
    public ProductionConfigurationTests()
    {
        _store = new(Path.Combine(_root, "data", "posropa.db"));
        _service = new(_store, new Hasher()); _service.Initialize();
        _service.Setup(new("Tienda ficticia", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Admin", _password));
        _service.Login("admin", _password);
        _variant = _service.CreateMatrix(new(new("POS", "Camiseta", "Ropa"), ["M"], ["Negro"], 100m, 20m))[0].VariantId;
        _location = _service.GetInventoryLocations()[0].Id;
        _service.AdjustStock(new(Guid.NewGuid(), _variant, _location, InventoryCondition.Salable, 10, 0, "Apertura ficticia", 20m));
    }

    [Fact]
    public void CashOnlyPolicyRejectsNewExternalPaymentsButPreservesHistoryAndExactReplay()
    {
        _service.OpenShift(Guid.NewGuid(), 0);
        var original = new SaleRequest(Guid.NewGuid(), _location, [new(_variant, 1)], [new(TenderKind.ManualCard, 10000, 10000, "DEMO-ANTERIOR")]);
        var sale = _service.ConfirmSale(original);
        _service.SaveOperatingPolicy(Guid.NewGuid(), new(false, false, false));
        Assert.Equal(sale.Id, _service.ConfirmSale(original).Id);
        foreach (var kind in new[] { TenderKind.ManualCard, TenderKind.Transfer, TenderKind.IntegratedCard })
            Assert.Equal("tender_disabled", Assert.Throws<PosException>(() => _service.ConfirmSale(new(Guid.NewGuid(), _location,
                [new(_variant, 1)], [new(kind, 10000, 10000, "DEMO-NUEVO")]))).Code);
        var cash = _service.ConfirmSale(new(Guid.NewGuid(), _location, [new(_variant, 1)], [new(TenderKind.Cash, 10000, 12000)]));
        Assert.Equal(2000, cash.Payments.Single().ChangeMinor);
        Assert.Equal(2, _service.ListSales().Count);
        Assert.False(_service.GetPosRuntimeState().PaymentPolicy!.ManualCardEnabled);
        Assert.Equal(8, _service.GetInventory().Single(row => row.VariantId == _variant && row.LocationId == _location).Quantity);
    }

    [Fact]
    public void SwitchingRequiresClosedShiftsAndPreservesUsersDocumentsStockAndLoyalty()
    {
        var cashier = _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password));
        _service.SaveLoyaltyPolicy(Guid.NewGuid(), new(true, 25000, 2));
        _service.OpenShift(Guid.NewGuid(), 5000);
        var sale = _service.ConfirmSale(new(Guid.NewGuid(), _location, [new(_variant, 1)], [new(TenderKind.Cash, 10000, 10000)]));
        Assert.Equal("production_shift", Assert.Throws<PosException>(() => _service.ConfigureLocalCommercialOperation(Guid.NewGuid(), new(false, false, false))).Code);
        var count = _service.SubmitCashCount(Guid.NewGuid(), 15000, "Conteo ficticio", "");
        _service.CloseShift(Guid.NewGuid(), count.Id, "");
        var operation = Guid.NewGuid(); var backups = Path.Combine(_root, "backups");
        var profile = _service.ConfigureLocalCommercialOperation(operation, new(false, false, false), backups);
        Assert.False(profile.IsDemo);
        Assert.Equal(profile, _service.ConfigureLocalCommercialOperation(operation, new(false, false, false), backups));
        Assert.Contains(_service.ListUsers(), user => user.Id == cashier.Id);
        Assert.Equal(sale.Id, Assert.Single(_service.ListSales()).Id);
        Assert.Equal(9, _service.GetInventory().Single(row => row.VariantId == _variant && row.LocationId == _location).Quantity);
        Assert.Equal(25000, _service.GetCommerceConfiguration().Policy.LoyaltySpendMinorPerPoint);
        Assert.True(_service.GetBackupPlan()!.Enabled);
        var reopened = new PosService(new SqlitePosStore(_store.DatabasePath), new Hasher());
        reopened.Initialize(); reopened.Login("cajero", _password);
        Assert.Equal(sale.Id, reopened.GetSale(sale.Id).Id);
        Assert.Equal(new(false, false, false), reopened.GetOperatingPolicy());
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => reopened.SaveOperatingPolicy(Guid.NewGuid(), new())).Code);
    }

    public void Dispose() { SqliteConnection.ClearAllPools(); if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private sealed class Hasher : IPasswordHasher
    {
        public string Hash(string password) => "TEST:" + password;
        public bool Verify(string password, string encodedHash) => encodedHash == Hash(password);
        public void SimulateVerification(string password) { }
    }
}
