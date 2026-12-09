using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

/// <summary>Regresiones de la auditoría: fronteras de operación, autorización y consultas históricas.</summary>
public sealed class CoreAuditTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaCoreAudit", Guid.NewGuid().ToString("N"));
    private readonly SqlitePosStore _store;
    private readonly PosService _service;
    private readonly string _password = "Prueba-" + Guid.NewGuid().ToString("N");
    private readonly CatalogItem _item;
    private readonly Guid _location;
    private readonly AuditHasher _hasher = new();

    public CoreAuditTests()
    {
        _store = new(Path.Combine(_directory, "data", "posropa.db"));
        _service = new(_store, _hasher); _service.Initialize();
        _service.Setup(new("Auditoría", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Administrador", _password));
        _service.Login("admin", _password);
        _item = _service.CreateMatrix(new(new("AUDIT", "Prenda auditada"), ["M"], ["Negro"], 100m, 20m))[0];
        _location = _service.GetInventoryLocations()[0].Id;
        _service.AdjustStock(new(Guid.NewGuid(), _item.VariantId, _location, InventoryCondition.Salable, 10, 0, "Apertura", 20m));
        _service.OpenShift(Guid.NewGuid(), 100000);
    }
    private SaleRequest SaleRequest(Guid id, Guid? customerId = null) => new(id, _location, [new(_item.VariantId, 1)], [new(TenderKind.Cash, 10000, 10000)], CustomerId: customerId);
    private PosService Other(Guid? terminal = null, string username = "admin")
    {
        var service = new PosService(new SqlitePosStore(_store.DatabasePath, terminal), _hasher); service.Login(username, _password); return service;
    }
    private CustomerRecord Customer() => _service.SaveCustomer(Guid.NewGuid(), new(Guid.Empty, "Cliente prueba", "", "", "", "", "", true, DateTimeOffset.MinValue));

    [Fact]
    public void ACommerceOperationCannotAlsoCreateInventoryAndAnInventoryOperationCannotChargeASale()
    {
        var saleId = Guid.NewGuid(); var sale = _service.ConfirmSale(SaleRequest(saleId));
        Assert.Equal("operation_reused", Assert.Throws<PosException>(() => _service.CreateSupplier(saleId, new("Proveedor inválido"))).Code);
        Assert.Empty(_service.GetSuppliers());
        var inventoryId = Guid.NewGuid(); _service.CreateSupplier(inventoryId, new("Proveedor válido"));
        Assert.Equal("operation_conflict", Assert.Throws<PosException>(() => _service.ConfirmSale(SaleRequest(inventoryId))).Code);
        Assert.Equal(sale.Id, Assert.Single(_service.ListSales()).Id);
        Assert.Equal(9, _service.GetInventory().Single(item => item.LocationId == _location && item.Condition == InventoryCondition.Salable).Quantity);
        Assert.Contains("venta", _service.GetOperationStatus(saleId)!.Kind); Assert.Equal("supplier.create", _service.GetOperationStatus(inventoryId)!.Kind);
    }

    [Fact]
    public async Task ConcurrentRequestsInDifferentModulesHaveOneResultForOneOperationId()
    {
        var id = Guid.NewGuid(); var other = Other();
        var outcomes = await Task.WhenAll(Task.Run(() => Attempt(() => _service.ConfirmSale(SaleRequest(id)))),
            Task.Run(() => Attempt(() => other.CreateSupplier(id, new("Proveedor concurrente")))));
        Assert.Single(outcomes, item => item == "ok");
        Assert.Equal(1, _service.ListSales().Count + _service.GetSuppliers().Count);
        var resultCount = _store.Read(data => (data.GetOperation(id) is null ? 0 : 1) + (data.GetInventoryOperation(id) is null ? 0 : 1));
        Assert.Equal(1, resultCount); Assert.NotNull(_service.GetOperationStatus(id));
        static string Attempt(Action action) { try { action(); return "ok"; } catch (PosException error) { return error.Code; } }
    }

    [Fact]
    public void IntegratedAuthorizationRejectsAUsedSaleIdBeforeChargingAndReservesItsSaleId()
    {
        var provider = new SimulatedIntegratedPaymentProvider(Path.Combine(_directory, "provider", "simulation.db"));
        var integrated = new PosService(_store, _hasher, integratedPayments: provider); integrated.Login("admin", _password);
        var occupied = Guid.NewGuid(); _service.CreateSupplier(occupied, new("Proveedor ya confirmado"));
        var occupiedRequest = SaleRequest(occupied) with { Payments = [new(TenderKind.IntegratedCard, 10000, 0)] };
        Assert.Equal("payment_sale_conflict", Assert.Throws<PosException>(() => integrated.InitiateIntegratedSale(Guid.NewGuid(), occupiedRequest)).Code);
        Assert.Equal(0, provider.AuthorizationCount); Assert.Empty(integrated.ListIntegratedPayments());
        var request = SaleRequest(Guid.NewGuid()) with { Payments = [new(TenderKind.IntegratedCard, 10000, 0)] };
        var intent = integrated.InitiateIntegratedSale(Guid.NewGuid(), request);
        Assert.True(intent.ProviderApproved); Assert.Equal(1, provider.AuthorizationCount);
        Assert.Equal("payment_sale_conflict", Assert.Throws<PosException>(() => _service.ConfirmSale(request with { Payments = [new(TenderKind.Cash, 10000, 10000)] })).Code);
        Assert.Equal("operation_reused", Assert.Throws<PosException>(() => _service.CreateSupplier(request.OperationId, new("Proveedor usurpador"))).Code);
        var sale = integrated.ConfirmIntegratedSale(intent.Id);
        Assert.Equal(sale.Id, integrated.ConfirmIntegratedSale(intent.Id).Id); Assert.Equal(1, provider.AuthorizationCount); Assert.Single(_service.ListSales());
    }

    [Fact]
    public void IntegratedPreflightRejectsPrivateCardDataAndForeignCreditBeforeAnExternalCharge()
    {
        var customer = Customer(); var sale = _service.ConfirmSale(SaleRequest(Guid.NewGuid(), customer.Id));
        var refund = _service.ReturnSale(new(Guid.NewGuid(), sale.Id, [new(sale.Lines[0].Id, 1, StockDisposition.Salable)], TenderKind.StoreCredit, "Crédito del titular"));
        var provider = new SimulatedIntegratedPaymentProvider(Path.Combine(_directory, "provider", "simulation.db"));
        var integrated = new PosService(_store, _hasher, integratedPayments: provider); integrated.Login("admin", _password);
        var foreignCredit = SaleRequest(Guid.NewGuid()) with { Payments = [new(TenderKind.IntegratedCard, 9000, 0), new(TenderKind.StoreCredit, 1000, 1000, BalanceId: refund.CreditId)] };
        Assert.Equal("balance_customer", Assert.Throws<PosException>(() => integrated.InitiateIntegratedSale(Guid.NewGuid(), foreignCredit)).Code);
        var privateCard = SaleRequest(Guid.NewGuid()) with { Payments = [new(TenderKind.IntegratedCard, 9000, 0), new(TenderKind.ManualCard, 1000, 0, "4111 1111 1111 1111")] };
        Assert.Equal("card_data", Assert.Throws<PosException>(() => integrated.InitiateIntegratedSale(Guid.NewGuid(), privateCard)).Code);
        var unusedCash = SaleRequest(Guid.NewGuid()) with { Payments = [new(TenderKind.IntegratedCard, 10000, 0), new(TenderKind.Cash, 0, 100)] };
        Assert.Equal("payment", Assert.Throws<PosException>(() => integrated.InitiateIntegratedSale(Guid.NewGuid(), unusedCash)).Code);
        Assert.Equal(0, provider.AuthorizationCount); Assert.Empty(integrated.ListIntegratedPayments());
        Assert.Equal(10000, _service.GetCustomerWorkspace(customer.Id).Balances.Single().BalanceMinor);
    }

    [Fact]
    public void CustomerHistoryProtectsCostsAndFiltersDocumentsByBranch()
    {
        var customer = Customer(); var sale = _service.ConfirmSale(SaleRequest(Guid.NewGuid(), customer.Id));
        _service.ReturnSale(new(Guid.NewGuid(), sale.Id, [new(sale.Lines[0].Id, 1, StockDisposition.Salable)], TenderKind.StoreCredit, "Devolución prueba"));
        _service.CreateLayaway(Guid.NewGuid(), customer.Id, _location, [new(_item.VariantId, 1)], DateTimeOffset.UtcNow.AddDays(10), 500);
        _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password));
        var cashier = Other(username: "cajero"); var visible = cashier.GetCustomerWorkspace(customer.Id);
        Assert.Equal(0, Assert.Single(visible.Sales).Lines[0].UnitCostMicros);
        Assert.Equal(0, Assert.Single(visible.Returns).Lines[0].UnitCostMicros);
        Assert.Equal(0, Assert.Single(visible.Layaways).PriceSnapshot![0].UnitCostMicros);
        Assert.Single(visible.Balances); Assert.Single(visible.BalanceHistory); Assert.Equal(0, visible.LoyaltyHistory.Sum(item => item.Points));
        var profile = _service.GetPublicProfile()!;
        var branch = _service.RegisterTerminal(Guid.NewGuid(), Guid.NewGuid(), "Otra sucursal", "Caja B", "Terminal B", [_service.GetSession()!.UserId]);
        var elsewhere = Other(branch.Id).GetCustomerWorkspace(customer.Id);
        Assert.Empty(elsewhere.Sales); Assert.Empty(elsewhere.Returns); Assert.Empty(elsewhere.Layaways);
        Assert.Single(elsewhere.Balances); Assert.Single(elsewhere.BalanceHistory);
        Assert.Equal(profile.BranchId, sale.BranchId);
    }

    [Fact]
    public void DepositCannotChargeAfterSellPermissionIsRemovedEvenWithAnOpenShift()
    {
        var customer = Customer(); var layaway = _service.CreateLayaway(Guid.NewGuid(), customer.Id, _location, [new(_item.VariantId, 1)], DateTimeOffset.UtcNow.AddDays(10), 1000);
        using (var connection = new SqliteConnection($"Data Source={_store.DatabasePath}"))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM RolePermissions WHERE Role='Administrator' AND Permission='ventas.cobrar'"; command.ExecuteNonQuery();
        }
        var operation = Guid.NewGuid();
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => _service.AddLayawayDeposit(operation, layaway.Id, 2000)).Code);
        Assert.Equal(1000, Assert.Single(_service.ListLayaways()).DepositedMinor); Assert.Null(_service.GetOperationStatus(operation));
        Assert.Equal(1000, _store.Read(data => data.ListState<CashEntry>("cash")).Sum(item => item.AmountMinor));
    }

    [Fact]
    public void LoyaltyPolicyChangesRatesWithoutChangingTaxesAndReturnsReverseHistoricalPoints()
    {
        var customer = Customer();
        _service.SaveCommercePolicy(new(ReturnDays: 12, AutoPrintTickets: true), [new("demo-sin-impuesto", 0, TaxMode.Exempt)]);
        var policy = new LoyaltyPolicy(true, 2500, 50); var operation = Guid.NewGuid();
        Assert.Equal(policy, _service.SaveLoyaltyPolicy(operation, policy)); Assert.Equal(policy, Other().SaveLoyaltyPolicy(operation, policy));
        var persisted = _store.Read(data => data.GetState<CommercePolicy>("policy", Guid.Empty))!;
        Assert.Equal(12, persisted.ReturnDays); Assert.True(persisted.AutoPrintTickets);
        Assert.Contains("demo-sin-impuesto", _store.Read(data => data.GetSetting("commerce.taxes"))!);
        _service.SaveGeneralCommercePolicy(new(ReturnDays: 15, AutoPrintTickets: true), [new("demo-sin-impuesto", 0, TaxMode.Exempt)]);
        Assert.Equal(policy, _service.GetCustomerWorkspace(customer.Id).LoyaltyPolicy); Assert.Equal(15, _service.GetCommerceConfiguration().Policy.ReturnDays);
        var sale = _service.ConfirmSale(SaleRequest(Guid.NewGuid(), customer.Id));
        Assert.Equal(4, _service.GetCustomerWorkspace(customer.Id).LoyaltyHistory.Sum(item => item.Points));
        var credit = _service.RedeemLoyalty(Guid.NewGuid(), customer.Id, 2); Assert.Equal(100, credit.BalanceMinor);
        _service.SaveLoyaltyPolicy(Guid.NewGuid(), new(false, 1, 999));
        Assert.Equal("loyalty_disabled", Assert.Throws<PosException>(() => _service.RedeemLoyalty(Guid.NewGuid(), customer.Id, 1)).Code);
        _service.ReturnSale(new(Guid.NewGuid(), sale.Id, [new(sale.Lines[0].Id, 1, StockDisposition.Salable)], TenderKind.Cash, "Devolución histórica"));
        Assert.Equal(-2, _service.GetCustomerWorkspace(customer.Id).LoyaltyHistory.Sum(item => item.Points));
        _service.ConfirmSale(SaleRequest(Guid.NewGuid(), customer.Id));
        Assert.Equal(-2, _service.GetCustomerWorkspace(customer.Id).LoyaltyHistory.Sum(item => item.Points));
    }

    [Fact]
    public void LoyaltyConfigurationIsAuthorizedAndRejectsOverflowBeforeRecordingAnOperation()
    {
        var customer = Customer(); _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password));
        var cashier = Other(username: "cajero"); Assert.False(cashier.GetCustomerWorkspace(customer.Id).CanManageLoyalty);
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => cashier.SaveLoyaltyPolicy(Guid.NewGuid(), new(true, 10, 5))).Code);
        var operation = Guid.NewGuid(); Assert.Equal("validation", Assert.Throws<PosException>(() => _service.SaveLoyaltyPolicy(operation, new(true, 1, long.MaxValue))).Code);
        Assert.Null(_service.GetOperationStatus(operation)); Assert.Equal(new LoyaltyPolicy(), _service.GetCustomerWorkspace(customer.Id).LoyaltyPolicy);
    }

    [Fact]
    public void EmptyConditionBalanceKeepsItsVersionSoTheNextConversionCanUseTheInventoryView()
    {
        InventoryStockItem Read(InventoryCondition condition) => _service.GetInventory().Single(item => item.VariantId == _item.VariantId && item.LocationId == _location && item.Condition == condition);
        var source = Read(InventoryCondition.Salable);
        _service.ChangeStockCondition(Guid.NewGuid(), _item.VariantId, _location, InventoryCondition.Salable, InventoryCondition.Damaged, 1, source.Version, 0, "Daño detectado");
        _service.ChangeStockCondition(Guid.NewGuid(), _item.VariantId, _location, InventoryCondition.Damaged, InventoryCondition.Salable, 1, Read(InventoryCondition.Damaged).Version, Read(InventoryCondition.Salable).Version, "Revisión aprobada");
        var empty = Read(InventoryCondition.Damaged); Assert.Equal(0, empty.Quantity); Assert.True(empty.Version > 0);
        _service.ChangeStockCondition(Guid.NewGuid(), _item.VariantId, _location, InventoryCondition.Salable, InventoryCondition.Damaged, 2, Read(InventoryCondition.Salable).Version, empty.Version, "Otra prenda dañada");
        Assert.Equal(2, Read(InventoryCondition.Damaged).Quantity); Assert.Equal(8, Read(InventoryCondition.Salable).Available);
    }

    [Fact]
    public void SupplierDeactivationPreservesPriorOrderAndBlocksNewOrders()
    {
        var supplier = _service.CreateSupplier(Guid.NewGuid(), new("Proveedor A"));
        var order = _service.CreatePurchaseOrder(new(Guid.NewGuid(), supplier.Id, [new(_item.VariantId, 3, 24m)]));
        var operation = Guid.NewGuid(); var update = supplier with { Name = "Proveedor actualizado", Active = false, Phone = "555-DEMO" };
        var saved = _service.UpdateSupplier(operation, update); Assert.Equal(saved, Other().UpdateSupplier(operation, update));
        Assert.False(saved.Active); Assert.Equal(supplier.Id, Assert.Single(_service.GetPurchaseOrders()).SupplierId);
        Assert.Equal("supplier_missing", Assert.Throws<PosException>(() => _service.CreatePurchaseOrder(new(Guid.NewGuid(), supplier.Id, [new(_item.VariantId, 1, 24m)]))).Code);
        var received = _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, order.Version, _location, [new(order.Lines[0].Id, 1)], "Pedido previo"));
        Assert.Equal(1, received.Lines[0].Received);
    }

    [Fact]
    public void SuspendedCartPreservesDiscountsAndRevalidatesTheCurrentDiscountLimitOnRecovery()
    {
        var snapshot = new SaleRequestSnapshot(_location, [new(_item.VariantId, 1, DiscountBasisPoints: 1000)], null, GlobalDiscountBasisPoints: 1000);
        var cart = _service.SuspendCart(Guid.NewGuid(), snapshot);
        Assert.Equal(snapshot.GlobalDiscountBasisPoints, cart.Request.GlobalDiscountBasisPoints);
        _service.SaveCommercePolicy(new(MaximumDiscountBasisPoints: 500), []);
        var operation = Guid.NewGuid(); Assert.Equal("discount_limit", Assert.Throws<PosException>(() => _service.RecoverSuspendedCart(operation, cart.Id)).Code);
        Assert.Null(_service.GetOperationStatus(operation)); Assert.Single(_service.ListSuspendedCarts());
        _service.SaveCommercePolicy(new(MaximumDiscountBasisPoints: 3000), []);
        var recovered = _service.RecoverSuspendedCart(operation, cart.Id);
        var quote = _service.QuoteSale(new(Guid.NewGuid(), recovered.Request.LocationId,
            recovered.Request.Lines.Select(item => new CartLine(item.VariantId, item.Quantity, item.DiscountMinor, item.DiscountBasisPoints)).ToArray(), [],
            recovered.Request.GlobalDiscountMinor, recovered.Request.GlobalDiscountBasisPoints));
        Assert.Equal(8100, quote.TotalMinor); Assert.Equal(1900, quote.DiscountMinor); Assert.Empty(_service.ListSuspendedCarts());
        Assert.Equal(10, _service.GetInventory().Single(item => item.LocationId == _location && item.Condition == InventoryCondition.Salable).Available);
    }

    [Fact]
    public void DenominationOverflowIsAnOperatorValidationErrorAndDoesNotStoreACount()
    {
        var operation = Guid.NewGuid(); Assert.Equal("amount_range", Assert.Throws<PosException>(() => _service.SubmitDenominationCount(operation, [new(long.MaxValue, 2)], "Ensayo de límite")).Code);
        Assert.Null(_service.GetOperationStatus(operation)); Assert.Empty(Assert.Single(_service.ListShifts()).Counts);
    }

    [Fact]
    public void InvalidCollectionsAndForeignCartDoNotPersistOperationsOrCharge()
    {
        var malformed = SaleRequest(Guid.NewGuid()) with { Lines = [null!] };
        Assert.Equal("cart", Assert.Throws<PosException>(() => _service.ConfirmSale(malformed)).Code);
        Assert.Null(_service.GetOperationStatus(malformed.OperationId)); Assert.Empty(_service.ListSales());
        var nullPurchase = new CreatePurchaseOrderRequest(Guid.NewGuid(), _service.CreateSupplier(Guid.NewGuid(), new("Proveedor" )).Id, [null!]);
        Assert.Equal("validation", Assert.Throws<PosException>(() => _service.CreatePurchaseOrder(nullPurchase)).Code);
        Assert.Empty(_service.GetPurchaseOrders());
        var id = Guid.NewGuid(); Assert.Equal("forbidden", Assert.Throws<PosException>(() => _service.SuspendCart(id, new(Guid.NewGuid(), [new(_item.VariantId, 1)], null))).Code);
        Assert.Null(_service.GetOperationStatus(id)); Assert.Empty(_service.ListSuspendedCarts());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        var safeRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaCoreAudit")) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(_directory).StartsWith(safeRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
    private sealed class AuditHasher : IPasswordHasher
    {
        public string Hash(string password) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        public bool Verify(string password, string encodedHash) => Hash(password) == encodedHash;
        public void SimulateVerification(string password) => _ = Hash(password);
    }
}
