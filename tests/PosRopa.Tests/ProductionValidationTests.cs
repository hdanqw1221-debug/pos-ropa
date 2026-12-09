using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class ProductionValidationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaProductionAudit", Guid.NewGuid().ToString("N"));
    private readonly SqlitePosStore _store;
    private readonly PosService _service;
    private readonly Guid _variant, _location;
    private readonly string _password = "Prueba-" + Guid.NewGuid().ToString("N");

    public ProductionValidationTests()
    {
        _store = new(Path.Combine(_directory, "data", "posropa.db"));
        _service = new(_store, new TestHasher()); _service.Initialize();
        _service.Setup(new("Comercio ficticio", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", false, 120, "admin", "Administrador", _password));
        _service.Login("admin", _password);
        _variant = _service.CreateMatrix(new(new("REAL", "Prenda ficticia"), ["M"], ["Azul"], 100m, 20m))[0].VariantId;
        _location = _service.GetInventoryLocations()[0].Id;
        _service.AdjustStock(new(Guid.NewGuid(), _variant, _location, InventoryCondition.Salable, 10, 0, "Existencia ficticia", 20m));
        _service.OpenShift(Guid.NewGuid(), 10000);
    }

    private SaleRequest Sale(TenderKind kind = TenderKind.Cash) => new(Guid.NewGuid(), _location,
        [new(_variant, 1)], [new(kind, 10000, 10000, kind == TenderKind.Cash ? "" : "COMPROBANTE-FICTICIO")]);

    [Fact]
    public void AConfirmedCountCannotCloseAfterAFinancialMovementEvenForAdministrator()
    {
        var count = _service.SubmitCashCount(Guid.NewGuid(), 10000, "Conteo", "");
        _service.MoveCash(Guid.NewGuid(), 100, "Ingreso posterior al corte");
        var operation = Guid.NewGuid();
        Error("count_stale", () => _service.CloseShift(operation, count.Id, "No se debe aceptar un corte viejo"));
        Assert.Null(_service.GetOperationStatus(operation)); Assert.Null(_service.ListShifts().Single().Shift.ClosedUtc);
        var fresh = _service.SubmitCashCount(Guid.NewGuid(), 10100, "Reconteo", "");
        var closed = _service.CloseShift(operation, fresh.Id, "");
        Assert.Equal(10100, closed.ExpectedMinor); Assert.Equal(10100, closed.CountedMinor);
    }

    [Fact]
    public void ACardSaleAlsoInvalidatesTheCountEvenWhenPhysicalCashDoesNotChange()
    {
        var count = _service.SubmitCashCount(Guid.NewGuid(), 10000, "Conteo", "");
        _service.ConfirmSale(Sale(TenderKind.ManualCard));
        Error("count_stale", () => _service.CloseShift(Guid.NewGuid(), count.Id, "Los documentos forman parte del corte"));
        Assert.Equal(10000, _service.ListShifts().Single().ExpectedMinor);
    }

    [Fact]
    public void OnlyLatestCountMayCloseAndReplayOfCommittedCloseRemainsIdempotent()
    {
        var first = _service.SubmitCashCount(Guid.NewGuid(), 10000, "Primer conteo", "");
        var last = _service.SubmitCashCount(Guid.NewGuid(), 10000, "Segundo conteo", "");
        Error("count_superseded", () => _service.CloseShift(Guid.NewGuid(), first.Id, ""));
        var operation = Guid.NewGuid(); var closed = _service.CloseShift(operation, last.Id, "");
        Assert.Equal(closed, _service.CloseShift(operation, last.Id, ""));
        Assert.Single(_service.ListShifts()); Assert.Equal(last.CountedMinor, closed.CountedMinor);
    }

    [Fact]
    public void RealLocalCashSaleWorksWhileSimulationCannotBecomeABankOrFiscalDocument()
    {
        var payments = new SimulatedIntegratedPaymentProvider(); var fiscal = new SimulatedFiscalProvider();
        var service = new PosService(_store, new TestHasher(), integratedPayments: payments, fiscalProvider: fiscal); service.Login("admin", _password);
        var request = Sale(); var sale = service.ConfirmSale(request);
        Assert.Equal(sale.Id, service.ConfirmSale(request).Id); Assert.Single(service.ListSales());
        var count = service.SubmitCashCount(Guid.NewGuid(), 20000, "Físico confirmado", "");
        Assert.Equal(20000, service.ListShifts().Single().ExpectedMinor);
        Error("simulation_disabled", () => service.ProcessFiscalDocument(sale.Id));
        Error("simulation_disabled", () => service.InitiateIntegratedSale(Guid.NewGuid(), Sale() with { Payments = [new(TenderKind.IntegratedCard, 10000, 0)] }));
        Assert.Equal(0, payments.AuthorizationCount); Assert.Equal(0, fiscal.SubmissionCount);
        Assert.NotNull(service.CloseShift(Guid.NewGuid(), count.Id, "").ClosedUtc);
    }

    private static void Error(string code, Action action) => Assert.Equal(code, Assert.Throws<PosException>(action).Code);
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        var actual = Path.GetFullPath(_directory);
        if (!actual.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaProductionAudit")) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Directorio de ensayo fuera de alcance");
        if (Directory.Exists(actual)) Directory.Delete(actual, true);
    }
    private sealed class TestHasher : IPasswordHasher
    {
        public string Hash(string password) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        public bool Verify(string password, string encodedHash) => Hash(password) == encodedHash;
        public void SimulateVerification(string password) { }
    }
}
