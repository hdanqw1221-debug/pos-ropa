using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

/// <summary>Casos comerciales contra SQLite real. El hash rápido pertenece exclusivamente al fixture.</summary>
public sealed class CommerceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaCommerceTests");
    private readonly string _directory;
    private readonly string _password = "Clave-Prueba-" + Guid.NewGuid().ToString("N");
    private readonly SqlitePosStore _store;
    private readonly PosService _service;
    private readonly TestPasswordHasher _hasher = new();
    private readonly TestClock _clock = new();
    private readonly SimulatedReceiptPrinter _printer = new();
    private readonly IReadOnlyList<CatalogItem> _items;
    private readonly Guid _location;
    private static ReportFilter ReportDates => new(new(2026, 12, 7), new(2026, 12, 8));

    public CommerceTests()
    {
        _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        _store = new(Path.Combine(_directory, "commerce.db"));
        _service = new(_store, _hasher, _clock, receiptPrinter: _printer, drawerController: _printer); _service.Initialize();
        _service.Setup(new("Comercio Demo", "Principal", "Caja 01", "Terminal 01", "CO", "COP", 2,
            "America/Bogota", true, 5, "admin", "Administrador", _password));
        _service.Login("admin", _password);
        _items = _service.CreateMatrix(new(new("CAM", "Camiseta", "Ropa"), ["M", "L", "XL"], ["Negro"], 100m, 20m, 2));
        _location = _service.GetInventoryLocations().Single(location => location.Kind == "Mostrador").Id;
    }
    private PosService Other(Guid? terminalId = null, string username = "admin")
    {
        var service = new PosService(new SqlitePosStore(_store.DatabasePath, terminalId), _hasher, _clock);
        service.Login(username, _password); return service;
    }
    private PosService SecondRegister()
    {
        var profile = _service.GetPublicProfile()!;
        var terminal = _service.RegisterTerminal(Guid.NewGuid(), profile.BranchId, profile.BranchName, "Caja 02", "Terminal 02", [_service.GetSession()!.UserId]);
        var other = Other(terminal.Id); other.OpenShift(Guid.NewGuid(), 0); return other;
    }
    private StockBalance Balance(int index = 0, InventoryCondition condition = InventoryCondition.Salable) =>
        _store.Read(data => data.GetStockBalance(_items[index].VariantId, _location, condition));
    private void Stock(int quantity, int index = 0, decimal? cost = null) => _service.AdjustStock(new(Guid.NewGuid(),
        _items[index].VariantId, _location, InventoryCondition.Salable, quantity, Balance(index).Version, "Apertura para prueba", cost));
    private ShiftRecord Open(long opening = 0) => _service.OpenShift(Guid.NewGuid(), opening);
    private void EditItem(int index, decimal price, string taxProfile = "demo-sin-impuesto")
    {
        var item = _service.SearchCatalog().Single(item => item.VariantId == _items[index].VariantId);
        _service.SaveVariant(item.VariantId, item.VariantVersion, new(item.Sku, item.Size, item.SizeOrder, item.Color,
            item.Unit, price, item.InitialCost!.Value, item.MinimumStock, taxProfile, item.Barcodes));
    }
    private SaleRequest Request(int quantity = 1, int index = 0, long globalDiscount = 0, Guid? customerId = null)
    {
        var request = new SaleRequest(Guid.NewGuid(), _location, [new(_items[index].VariantId, quantity)], [], globalDiscount, CustomerId: customerId);
        var quote = _service.QuoteSale(request);
        return request with { Payments = [new(TenderKind.Cash, quote.TotalMinor, quote.TotalMinor)] };
    }
    private static void Error(string code, Action action) => Assert.Equal(code, Assert.Throws<PosException>(action).Code);
    private CustomerRecord Customer() => _service.SaveCustomer(Guid.NewGuid(), new(Guid.Empty, "Cliente Demo", "", "", "", "", "", true, _clock.GetUtcNow()));
    private static ReturnRequest Refund(SaleRecord sale, int quantity = 1, TenderKind kind = TenderKind.Cash, StockDisposition condition = StockDisposition.Salable) =>
        new(Guid.NewGuid(), sale.Id, [new(sale.Lines[0].Id, quantity, condition)], kind, "Devolución verificada", kind == TenderKind.Cash ? "" : "REF-DEV");

    [Fact]
    public void MixedPaymentOfOneHundredUsesFortyCardAndSixtyNetCashWithTwentyChange()
    {
        Stock(1); Open();
        var request = Request() with { Payments = [new(TenderKind.ManualCard, 4000, 4000, "VOUCHER-1"), new(TenderKind.Cash, 6000, 8000)] };
        var sale = _service.ConfirmSale(request);
        Assert.Equal(10000, sale.TotalMinor); Assert.Equal(2000, sale.Payments.Sum(payment => payment.ChangeMinor));
        Assert.Equal(6000, sale.Payments.Sum(payment => payment.CashNetMinor)); Assert.Equal(0, Balance().Quantity);
        var cash = _store.Read(data => data.ListState<CashEntry>("cash"));
        Assert.Equal(6000, cash.Where(entry => entry.Kind == TenderKind.Cash).Sum(entry => entry.AmountMinor));
        Assert.Equal(4000, cash.Where(entry => entry.Kind == TenderKind.ManualCard).Sum(entry => entry.AmountMinor));
    }

    [Fact]
    public void SaleNeedsOpenShiftAndRejectedSaleHasNoFinancialOrStockEffects()
    {
        Stock(1); var request = Request();
        Error("shift_required", () => _service.ConfirmSale(request));
        Assert.Equal(1, Balance().Quantity); Assert.Empty(_service.ListSales());
        Assert.Empty(_store.Read(data => data.ListState<CashEntry>("cash"))); Assert.Null(_service.GetOperationStatus(request.OperationId));
    }

    [Fact]
    public void SaleRetryAfterRestartReturnsOneTicketAndConflictingOperationCannotBeReused()
    {
        Stock(3); Open(); var request = Request(); var sale = _service.ConfirmSale(request);
        var replay = Other().ConfirmSale(request); Assert.Equal(sale.Id, replay.Id); Assert.Equal(sale.Number, replay.Number);
        Error("operation_conflict", () => _service.ConfirmSale(request with { Lines = [new(_items[0].VariantId, 2)] }));
        Assert.Single(_service.ListSales()); Assert.Equal(2, Balance().Quantity);
        Assert.Single(_store.Read(data => data.ListState<CashEntry>("cash")));
        Assert.Single(_service.GetInventoryLedger(), movement => movement.Kind == "venta");
        Assert.Equal(sale.Id, JsonSerializer.Deserialize<SaleRecord>(_service.GetOperationStatus(request.OperationId)!.ResultJson)!.Id);
    }

    [Fact]
    public async Task ConcurrentDoubleClickCreatesOneSaleOnly()
    {
        Stock(3); Open(); var other = Other(); var request = Request();
        var results = await Task.WhenAll(new[] { _service, other }.Select(service => Task.Run(() => service.ConfirmSale(request))));
        Assert.Equal(results[0].Id, results[1].Id); Assert.Single(_service.ListSales()); Assert.Equal(2, Balance().Quantity);
    }

    [Fact]
    public void InsufficientSecondLineRollsBackCashFirstStockLineNumberAndOperation()
    {
        Stock(1); Open(); var request = new SaleRequest(Guid.NewGuid(), _location,
            [new(_items[0].VariantId, 1), new(_items[1].VariantId, 1)], [new(TenderKind.Cash, 20000, 20000)]);
        Error("insufficient_stock", () => _service.ConfirmSale(request));
        Assert.Equal(1, Balance().Quantity); Assert.Empty(_service.ListSales());
        Assert.Empty(_store.Read(data => data.ListState<CashEntry>("cash"))); Assert.Null(_service.GetOperationStatus(request.OperationId));
        var first = _service.ConfirmSale(Request()); Assert.Equal("V-00000001", first.Number);
    }

    [Fact]
    public async Task TwoRegisteredRegistersCompetingForLastUnitHaveOneWinner()
    {
        Stock(1); Open(); var other = SecondRegister(); var first = Request(); var second = Request();
        var results = await Task.WhenAll(new[] { (_service, first), (other, second) }.Select(pair => Task.Run(() =>
        {
            try { pair.Item1.ConfirmSale(pair.Item2); return "ok"; } catch (PosException exception) { return exception.Code; }
        })));
        Assert.Single(results, result => result == "ok"); Assert.Single(results, result => result == "insufficient_stock");
        Assert.Equal(0, Balance().Available); Assert.Single(_service.ListSales());
    }

    [Fact]
    public void OneMinorGlobalDiscountAcrossThreeEqualLinesHasDeterministicExactRemainder()
    {
        var request = new SaleRequest(Guid.NewGuid(), _location, _items.Select(item => new CartLine(item.VariantId, 1)).ToArray(), [], 1);
        var first = _service.QuoteSale(request); var second = _service.QuoteSale(request);
        Assert.Equal(29999, first.TotalMinor); Assert.Equal(1, first.DiscountMinor);
        Assert.Equal(new long[] { 1, 0, 0 }, first.Lines.Select(line => line.DiscountMinor));
        Assert.Equal(first.Lines.Select(line => line.TotalMinor), second.Lines.Select(line => line.TotalMinor));
        foreach (var index in Enumerable.Range(0, 3)) Stock(1, index);
        Open(); var sale = _service.ConfirmSale(request with { Payments = [new(TenderKind.Cash, 29999, 29999)] });
        Assert.Equal(first.TotalMinor, sale.Lines.Sum(line => line.TotalMinor));
    }

    [Theory]
    [InlineData(TaxMode.Included, 8403L, 1597L, 10000L)]
    [InlineData(TaxMode.Added, 10000L, 1900L, 11900L)]
    public void IncludedAndAddedTaxesUseTheConfiguredIntegerRounding(TaxMode mode, long net, long tax, long total)
    {
        _service.SaveCommercePolicy(new(), [new("IVA", 1900, mode)]); EditItem(0, 100m, "IVA"); Stock(1); Open();
        var sale = _service.ConfirmSale(Request());
        Assert.Equal(net, sale.NetMinor); Assert.Equal(tax, sale.TaxMinor); Assert.Equal(total, sale.TotalMinor);
        Assert.Equal(total, sale.Lines.Sum(line => line.NetMinor + line.TaxMinor));
    }

    [Fact]
    public void UnknownTaxProfileBlocksSaleUntilConfigured()
    {
        EditItem(0, 100m, "sin-configurar"); Stock(1); Open();
        Error("tax_profile", () => _service.QuoteSale(new(Guid.NewGuid(), _location, [new(_items[0].VariantId, 1)], [])));
        Assert.Equal(1, Balance().Quantity); Assert.Empty(_service.ListSales());
    }

    [Fact]
    public void CashierCannotApplyManualDiscountAndAdministratorCannotExceedConfiguredLimit()
    {
        var request = new SaleRequest(Guid.NewGuid(), _location, [new(_items[0].VariantId, 1, DiscountBasisPoints: 3100)], []);
        Error("discount_limit", () => _service.QuoteSale(request));
        _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password));
        _service.Logout(); _service.Login("cajero", _password);
        Error("permission_denied", () => _service.QuoteSale(request with { Lines = [new(_items[0].VariantId, 1, DiscountMinor: 100)] }));
        Error("permission_denied", () => _service.QuoteSale(request with { Lines = [new(_items[0].VariantId, 1)], GlobalDiscountMinor = 100 }));
    }

    [Fact]
    public void PromotionDoesNotHideManualDiscountWhenEnforcingCombinedLimit()
    {
        _service.SavePromotion(new(Guid.NewGuid(), "Promoción 10%", "Ropa", 1, 1000, _clock.GetUtcNow().AddHours(-1), _clock.GetUtcNow().AddHours(1), 1, true));
        var request = new SaleRequest(Guid.NewGuid(), _location, [new(_items[0].VariantId, 1, DiscountBasisPoints: 3000)], [], GlobalDiscountBasisPoints: 1000);
        Error("discount_limit", () => _service.QuoteSale(request));
    }

    [Fact]
    public void ComboRequiresEveryPartAndHonorsApplicationAndAmountCaps()
    {
        var now = _clock.GetUtcNow();
        _service.SavePromotion(new(Guid.NewGuid(), "Combo limitado", "", 1, 0, now.AddHours(-1), now.AddHours(1), 10, true,
            [new(_items[0].VariantId, 1), new(_items[1].VariantId, 1)], FixedDiscountMinor: 1500, MaximumDiscountMinor: 1000, MaximumApplications: 1));
        var missing = _service.QuoteSale(new(Guid.NewGuid(), _location, [new(_items[0].VariantId, 1)], []));
        Assert.Equal(10000, missing.TotalMinor); Assert.Equal(0, missing.DiscountMinor);
        var quote = _service.QuoteSale(new(Guid.NewGuid(), _location, [new(_items[0].VariantId, 2), new(_items[1].VariantId, 2)], []));
        Assert.Equal(39000, quote.TotalMinor); Assert.Equal(1000, quote.DiscountMinor);
        Assert.Equal(new long[] { 500, 500 }, quote.Lines.Select(line => line.DiscountMinor));
        Assert.All(quote.Lines, line => Assert.Contains("Combo limitado", line.Promotion));
    }

    [Theory]
    [InlineData(true, 7200L)]
    [InlineData(false, 9000L)]
    public void PromotionCompatibilityAndPriorityDetermineWhetherRulesAccumulate(bool stackable, long expectedTotal)
    {
        var now = _clock.GetUtcNow();
        _service.SavePromotion(new(Guid.NewGuid(), "Primera", "Ropa", 1, 1000, now.AddHours(-1), now.AddHours(1), 10, true, Stackable: stackable));
        _service.SavePromotion(new(Guid.NewGuid(), "Segunda", "Ropa", 1, 2000, now.AddHours(-1), now.AddHours(1), 1, true, Stackable: true));
        var quote = _service.QuoteSale(new(Guid.NewGuid(), _location, [new(_items[0].VariantId, 1)], []));
        Assert.Equal(expectedTotal, quote.TotalMinor); Assert.Equal(10000 - expectedTotal, quote.DiscountMinor);
        Assert.Contains("Primera", quote.Lines[0].Promotion);
        Assert.Equal(stackable, quote.Lines[0].Promotion.Contains("Segunda", StringComparison.Ordinal));
    }

    [Fact]
    public void BlindCountRevealsExpectedAfterSubmissionAndClosePreservesDifference()
    {
        EditItem(0, 20m); Stock(5); var shift = Open(5000);
        var sale = _service.ConfirmSale(Request(5)); _service.ReturnSale(Refund(sale)); _service.MoveCash(Guid.NewGuid(), -3000, "Retiro a caja fuerte");
        Assert.Null(_service.ListShifts().Single().ExpectedMinor);
        var count = _service.SubmitCashCount(Guid.NewGuid(), 9800, "Billetes=9000;monedas=800", "Primer conteo");
        var view = _service.ListShifts().Single(); Assert.Equal(10000, view.ExpectedMinor); Assert.Equal(-200, view.DifferenceMinor);
        var closed = _service.CloseShift(Guid.NewGuid(), count.Id, "Faltante de dos unidades");
        Assert.Equal(shift.Id, closed.Id); Assert.Equal(10000, closed.ExpectedMinor); Assert.Equal(9800, closed.CountedMinor); Assert.NotNull(closed.ClosedUtc);
        Error("shift_required", () => _service.ConfirmSale(Request()));
    }

    [Fact]
    public void NoncashPaymentDoesNotIncreaseExpectedCash()
    {
        Stock(1); Open(5000); var request = Request() with { Payments = [new(TenderKind.ManualCard, 10000, 0, "COMPROBANTE")] };
        _service.ConfirmSale(request); _service.SubmitCashCount(Guid.NewGuid(), 5000, "50", "");
        Assert.Equal(5000, _service.ListShifts().Single().ExpectedMinor);
    }

    [Fact]
    public async Task ConcurrentCloseAndSaleRemainConsistentWhicheverCommitsFirst()
    {
        Stock(1); Open(); var count = _service.SubmitCashCount(Guid.NewGuid(), 0, "0", ""); var other = Other(); var request = Request();
        var tasks = new[]
        {
            Task.Run(() => { try { _service.CloseShift(Guid.NewGuid(), count.Id, "Diferencia autorizada en prueba"); return "closed"; } catch (PosException exception) { return exception.Code; } }),
            Task.Run(() => { try { other.ConfirmSale(request); return "sold"; } catch (PosException exception) { return exception.Code; } })
        };
        var results = await Task.WhenAll(tasks);
        var sold = results.Contains("sold"); Assert.Equal(sold ? 0 : 1, Balance().Quantity);
        if (sold)
        {
            Assert.Contains("count_stale", results);
            Assert.Null(_service.ListShifts().Single().Shift.ClosedUtc);
            var fresh = _service.SubmitCashCount(Guid.NewGuid(), 10000, "100", "Reconteo tras venta concurrente");
            _service.CloseShift(Guid.NewGuid(), fresh.Id, "");
        }
        else Assert.Contains("closed", results);
        Assert.Equal(sold ? 10000 : 0, _service.ListShifts().Single().Shift.ExpectedMinor);
        Assert.NotNull(_service.ListShifts().Single().Shift.ClosedUtc);
        Error("shift_required", () => _service.ConfirmSale(Request()));
    }

    [Fact]
    public void ThreePartialReturnsExactlyRestoreHistoricalDiscountedNetAndTax()
    {
        _service.SaveCommercePolicy(new(), [new("IVA", 1900, TaxMode.Added)]); EditItem(0, 0.11m, "IVA"); Stock(3); Open();
        var sale = _service.ConfirmSale(Request(3, globalDiscount: 1)); EditItem(0, 999m, "IVA");
        var refunds = Enumerable.Range(0, 3).Select(_ => _service.ReturnSale(Refund(sale))).ToArray();
        Assert.Equal(sale.TotalMinor, refunds.Sum(refund => refund.TotalMinor));
        Assert.Equal(sale.NetMinor, refunds.SelectMany(refund => refund.Lines).Sum(line => line.NetMinor));
        Assert.Equal(sale.TaxMinor, refunds.SelectMany(refund => refund.Lines).Sum(line => line.TaxMinor));
        Assert.Equal(3, Balance().Quantity);
        Error("return_quantity", () => _service.ReturnSale(Refund(sale)));
        Assert.Equal(sale.TotalMinor, refunds.Sum(refund => refund.TotalMinor));
    }

    [Fact]
    public void ReturnRetryCannotDuplicateCashRefundOrStockRestoration()
    {
        Stock(1); Open(); var sale = _service.ConfirmSale(Request()); var request = Refund(sale);
        var first = _service.ReturnSale(request); var replay = Other().ReturnSale(request);
        Assert.Equal(first.Id, replay.Id); Assert.Equal(1, Balance().Quantity);
        Assert.Single(_store.Read(data => data.ListState<ReturnRecord>("return")));
        Assert.Single(_store.Read(data => data.ListState<CashEntry>("cash")), entry => entry.Category == "devolucion");
    }

    [Fact]
    public async Task ConcurrentReturnOfSameUnitCommitsOnce()
    {
        Stock(1); Open(); var sale = _service.ConfirmSale(Request()); var other = SecondRegister();
        var requests = new[] { Refund(sale, kind: TenderKind.StoreCredit), Refund(sale, kind: TenderKind.StoreCredit) };
        var results = await Task.WhenAll(new[] { (_service, requests[0]), (other, requests[1]) }.Select(pair => Task.Run(() =>
        {
            try { pair.Item1.ReturnSale(pair.Item2); return "ok"; } catch (PosException exception) { return exception.Code; }
        })));
        Assert.Single(results, result => result == "ok"); Assert.Single(results, result => result == "return_quantity");
        Assert.Equal(1, Balance().Quantity); Assert.Single(_store.Read(data => data.ListState<BalanceRecord>("balance")));
    }

    [Fact]
    public void DamagedReturnRestoresOwnedStockWithoutMakingItAvailable()
    {
        Stock(1); Open(); var sale = _service.ConfirmSale(Request());
        _service.ReturnSale(Refund(sale, condition: StockDisposition.Damaged));
        Assert.Equal(0, Balance().Available); Assert.Equal(1, Balance(condition: InventoryCondition.Damaged).Quantity);
        Assert.Equal(0, Balance(condition: InventoryCondition.Damaged).Available);
    }

    [Fact]
    public void ManualCardRefundCannotExceedAmountOriginallyPaidWithThatMethod()
    {
        EditItem(0, 20m); Stock(5); Open();
        var sale = _service.ConfirmSale(Request(5) with { Payments = [new(TenderKind.ManualCard, 4000, 0, "VOUCHER"), new(TenderKind.Cash, 6000, 6000)] });
        Error("refund_method", () => _service.ReturnSale(Refund(sale, 3, TenderKind.ManualCard)));
        Assert.Equal(0, Balance().Quantity); Assert.Empty(_store.Read(data => data.ListState<ReturnRecord>("return")));
    }

    [Fact]
    public void ExchangeFailureRollsBackRefundCreditAndOriginalStock()
    {
        Stock(1); Open(); var sale = _service.ConfirmSale(Request());
        var replacement = Request(index: 1); var refund = Refund(sale, kind: TenderKind.StoreCredit);
        Error("insufficient_stock", () => _service.Exchange(Guid.NewGuid(), refund, replacement));
        Assert.Equal(0, Balance().Quantity); Assert.Empty(_store.Read(data => data.ListState<ReturnRecord>("return")));
        Assert.Empty(_store.Read(data => data.ListState<BalanceRecord>("balance"))); Assert.Single(_service.ListSales());
    }

    [Fact]
    public void LayawayTwentyDepositAndEightyFinalPaymentUseDifferentShiftsAndOneStockExit()
    {
        Stock(1); var customer = Customer(); var firstShift = Open();
        var layaway = _service.CreateLayaway(Guid.NewGuid(), customer.Id, _location, [new(_items[0].VariantId, 1)], _clock.GetUtcNow().AddDays(7), 2000);
        Assert.Equal(10000, layaway.TotalMinor); Assert.Equal(2000, layaway.DepositedMinor);
        Assert.Equal(1, Balance().Quantity); Assert.Equal(1, Balance().Reserved); Assert.Equal(0, Balance().Available);
        var count = _service.SubmitCashCount(Guid.NewGuid(), 2000, "20", ""); _service.CloseShift(Guid.NewGuid(), count.Id, "");
        var secondShift = Open(); var op = Guid.NewGuid();
        var sale = _service.CompleteLayaway(op, layaway.Id, [new(TenderKind.Cash, 8000, 8000)]);
        var replay = Other().CompleteLayaway(op, layaway.Id, [new(TenderKind.Cash, 8000, 8000)]);
        Assert.Equal(sale.Id, replay.Id); Assert.Equal(10000, sale.TotalMinor); Assert.Equal(0, Balance().Quantity); Assert.Equal(0, Balance().Reserved);
        Assert.Equal(2000, sale.Payments.Single(payment => payment.Kind == TenderKind.Deposit).AppliedMinor);
        var cash = _store.Read(data => data.ListState<CashEntry>("cash"));
        Assert.Equal(2000, cash.Where(entry => entry.ShiftId == firstShift.Id).Sum(entry => entry.AmountMinor));
        Assert.Equal(8000, cash.Where(entry => entry.ShiftId == secondShift.Id).Sum(entry => entry.AmountMinor));
        Assert.Single(_service.GetInventoryLedger(), movement => movement.Kind == "venta");
        Assert.Equal(LayawayStatus.Completed, _service.ListLayaways().Single().Status);
    }

    [Fact]
    public void CancellingLayawayReleasesReservationAndRefundsDepositExactlyOnce()
    {
        Stock(1); Open(); var customer = Customer();
        var layaway = _service.CreateLayaway(Guid.NewGuid(), customer.Id, _location, [new(_items[0].VariantId, 1)], _clock.GetUtcNow().AddDays(7), 2000);
        var op = Guid.NewGuid(); _service.CancelLayaway(op, layaway.Id, "Cliente desiste"); Other().CancelLayaway(op, layaway.Id, "Cliente desiste");
        Assert.Equal(1, Balance().Available); Assert.Equal(0, Balance().Reserved); Assert.Equal(1, Balance().Quantity);
        Assert.Equal(0, _store.Read(data => data.ListState<CashEntry>("cash")).Sum(entry => entry.AmountMinor));
        Assert.Empty(_service.ListSales());
    }

    [Fact]
    public async Task ConcurrentGiftRedemptionsCannotOverdrawBalance()
    {
        Stock(2); Open(); var gift = _service.IssueGiftCard(Guid.NewGuid(), 10000, "Regalo pagado"); var other = SecondRegister();
        var first = Request() with { Payments = [new(TenderKind.GiftCard, 10000, 0, BalanceId: gift.Id)] };
        var second = first with { OperationId = Guid.NewGuid() };
        var results = await Task.WhenAll(new[] { (_service, first), (other, second) }.Select(pair => Task.Run(() =>
        {
            try { pair.Item1.ConfirmSale(pair.Item2); return "ok"; } catch (PosException exception) { return exception.Code; }
        })));
        Assert.Single(results, result => result == "ok"); Assert.Single(results, result => result == "balance");
        Assert.Equal(0, _service.FindBalance(gift.Code)!.BalanceMinor); Assert.Equal(1, Balance().Quantity); Assert.Single(_service.ListSales());
        Assert.Equal(2, _store.Read(data => data.ListState<BalanceEntry>("balance.entry")).Count);
    }

    [Fact]
    public void GiftBalanceDebitRollsBackWhenStockFailsLater()
    {
        Open(); var gift = _service.IssueGiftCard(Guid.NewGuid(), 10000, "Regalo pagado");
        var request = Request() with { Payments = [new(TenderKind.GiftCard, 10000, 0, BalanceId: gift.Id)] };
        Error("insufficient_stock", () => _service.ConfirmSale(request));
        Assert.Equal(10000, _service.FindBalance(gift.Code)!.BalanceMinor); Assert.Single(_store.Read(data => data.ListState<BalanceEntry>("balance.entry")));
        Assert.Empty(_service.ListSales());
    }

    [Fact]
    public void CashierResultsQuotesLayawaysAndOperationStatusDoNotExposeCosts()
    {
        Stock(2); var customer = Customer(); _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password));
        _service.Logout(); _service.Login("cajero", _password); Open();
        var request = Request(); var quote = _service.QuoteSale(request);
        Assert.All(quote.Lines, line => Assert.Equal(0, line.UnitCostMicros));
        var sale = _service.ConfirmSale(request); Assert.All(sale.Lines, line => Assert.Equal(0, line.UnitCostMicros));
        Assert.All(_service.ListSales().SelectMany(item => item.Lines), line => Assert.Equal(0, line.UnitCostMicros));
        using var json = JsonDocument.Parse(_service.GetOperationStatus(request.OperationId)!.ResultJson);
        Assert.Equal(0, json.RootElement.GetProperty("Lines")[0].GetProperty("UnitCostMicros").GetInt64());
        var layaway = _service.CreateLayaway(Guid.NewGuid(), customer.Id, _location, [new(_items[0].VariantId, 1)], _clock.GetUtcNow().AddDays(7), 0);
        Assert.All(layaway.PriceSnapshot!, line => Assert.Equal(0, line.UnitCostMicros));
        Assert.All(_service.ListLayaways().Single().PriceSnapshot!, line => Assert.Equal(0, line.UnitCostMicros));
        Error("forbidden", () => _service.GetOperationsReport(ReportDates));
    }

    [Fact]
    public void OperationStatusCannotBeReadByAnotherUser()
    {
        Stock(1); Open(); var request = Request(); _service.ConfirmSale(request);
        _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password));
        var cashier = Other(username: "cajero"); Error("forbidden", () => cashier.GetOperationStatus(request.OperationId));
    }

    [Fact]
    public void ReportsReconcileHistoricalCostReturnsDepositsAndGiftCashSeparately()
    {
        Stock(3); Open(); var customer = Customer();
        var sale = _service.ConfirmSale(Request(2)); _service.ReturnSale(Refund(sale));
        _service.CreateLayaway(Guid.NewGuid(), customer.Id, _location, [new(_items[0].VariantId, 1)], _clock.GetUtcNow().AddDays(7), 2000);
        _service.IssueGiftCard(Guid.NewGuid(), 3000, "Regalo pagado"); EditItem(0, 999m);
        var report = _service.GetOperationsReport(ReportDates);
        Assert.Equal(20000, report.SalesMinor); Assert.Equal(10000, report.ReturnsMinor); Assert.Equal(10000, report.NetMinor);
        Assert.Equal(2000m, report.CostMinor); Assert.Equal(8000m, report.GrossProfitMinor);
        Assert.Equal(2000, report.DepositsMinor); Assert.Equal(3000, report.GiftIssuesMinor);
        Assert.Equal(15000, report.TenderNet[TenderKind.Cash]); Assert.Equal(1, report.Lines.Sum(line => line.Quantity));
        Assert.Equal(report.NetMinor, report.Lines.Sum(line => line.NetMinor));
    }

    [Fact]
    public void ShiftBusinessDateStaysAtOpeningDateAcrossMidnight()
    {
        _clock.SetUtc(new(2026, 12, 8, 4, 59, 0, TimeSpan.Zero)); Stock(1); var shift = Open();
        _clock.SetUtc(new(2026, 12, 8, 5, 1, 0, TimeSpan.Zero));
        var sale = _service.ConfirmSale(Request());
        Assert.Equal(new DateOnly(2026, 12, 7), shift.BusinessDate); Assert.Equal(shift.BusinessDate, sale.BusinessDate);
        Assert.Equal(8, sale.OccurredUtc.Day);
    }

    [Fact]
    public void PriceValidityAndPromotionPriorityAreRevalidatedAtConfirmation()
    {
        Stock(1); Open(); var now = _clock.GetUtcNow();
        _service.SavePricePeriod(new(Guid.NewGuid(), _items[0].VariantId, now.AddMinutes(-1), now.AddMinutes(1), 8000));
        _service.SavePromotion(new(Guid.NewGuid(), "Prioridad baja", "Ropa", 1, 5000, now.AddHours(-1), now.AddHours(1), 1, true));
        _service.SavePromotion(new(Guid.NewGuid(), "Prioridad alta", "Ropa", 1, 1000, now.AddHours(-1), now.AddHours(1), 10, true));
        var request = Request(); Assert.Equal(7200, request.Payments.Single().AppliedMinor);
        _clock.SetUtc(now.AddMinutes(2));
        Error("payment_total", () => _service.ConfirmSale(request)); Assert.Equal(1, Balance().Quantity);
        var updated = _service.ConfirmSale(Request()); Assert.Equal(9000, updated.TotalMinor); Assert.Equal("Prioridad alta", updated.Lines.Single().Promotion);
    }

    [Fact]
    public void SuspendedCartDoesNotReserveStockAndRecoveryRechecksCurrentAvailability()
    {
        Stock(1); Open();
        _service.SuspendCart(Guid.NewGuid(), new(_location, [new(_items[0].VariantId, 1)], null));
        Assert.Equal(1, Balance().Available); Assert.Equal(0, Balance().Reserved);
        _service.ConfirmSale(Request());
        Assert.Single(_service.ListSuspendedCarts()); Error("insufficient_stock", () => _service.ConfirmSale(Request()));
    }

    [Fact]
    public void RecoveringSuspendedCartRevalidatesPriceAndMarksItRecoveredExactlyOnce()
    {
        Stock(1); Open();
        var cart = _service.SuspendCart(Guid.NewGuid(), new(_location, [new(_items[0].VariantId, 1)], null));
        EditItem(0, 60m); var operation = Guid.NewGuid();
        var recovered = _service.RecoverSuspendedCart(operation, cart.Id);
        Assert.Equal(cart.Id, recovered.Id); Assert.Empty(_service.ListSuspendedCarts());
        Assert.Equal(cart.Id, _service.RecoverSuspendedCart(operation, cart.Id).Id);
        Error("cart_recovered", () => _service.RecoverSuspendedCart(Guid.NewGuid(), cart.Id));
        Assert.Equal(1, Balance().Available); Assert.Equal(0, Balance().Reserved);
        var quote = _service.QuoteSale(new(Guid.NewGuid(), recovered.Request.LocationId,
            recovered.Request.Lines.Select(line => new CartLine(line.VariantId, line.Quantity)).ToArray(), []));
        Assert.Equal(6000, quote.TotalMinor);
    }

    [Fact]
    public void GiftCancellationRefundsUnusedGiftOnceAndRejectsCancellingPartlySpentGift()
    {
        Stock(1); Open(); var gift = _service.IssueGiftCard(Guid.NewGuid(), 10000, "Emisión errónea"); var operation = Guid.NewGuid();
        var cancelled = _service.CancelBalance(operation, gift.Id, "Cliente desiste antes de usar");
        Assert.False(cancelled.Active); Assert.Equal(0, cancelled.BalanceMinor);
        Assert.Equal(cancelled.Id, _service.CancelBalance(operation, gift.Id, "Cliente desiste antes de usar").Id);
        Assert.Equal(0, _store.Read(data => data.ListState<CashEntry>("cash")).Sum(entry => entry.AmountMinor));
        var second = _service.IssueGiftCard(Guid.NewGuid(), 10000, "Regalo activo");
        _service.ConfirmSale(Request() with { Payments = [new(TenderKind.GiftCard, 5000, 0, BalanceId: second.Id), new(TenderKind.Cash, 5000, 5000)] });
        Error("gift_used", () => _service.CancelBalance(Guid.NewGuid(), second.Id, "Anular después del consumo"));
        Assert.Equal(5000, _service.FindBalance(second.Code)!.BalanceMinor);
        Assert.Single(_store.Read(data => data.ListState<CashEntry>("cash")), entry => entry.Category == "regalo.reverso");
    }

    [Fact]
    public void ExpiredLayawaysReleaseReservationsAndConvertDepositsToCreditWithoutDuplicatingThem()
    {
        Stock(1); Open(); var customer = Customer();
        var first = _service.CreateLayaway(Guid.NewGuid(), customer.Id, _location, [new(_items[0].VariantId, 1)], _clock.GetUtcNow().AddHours(1), 2000);
        _clock.SetUtc(_clock.GetUtcNow().AddHours(2)); var operation = Guid.NewGuid();
        Assert.Equal(new[] { first.Id }, _service.ExpireDueLayaways(operation));
        Assert.Equal(new[] { first.Id }, _service.ExpireDueLayaways(operation));
        Assert.Equal(1, Balance().Available); Assert.Equal(0, Balance().Reserved);
        var next = _service.CreateLayaway(Guid.NewGuid(), customer.Id, _location, [new(_items[0].VariantId, 1)], _clock.GetUtcNow().AddHours(1), 1000);
        _clock.SetUtc(_clock.GetUtcNow().AddHours(2));
        var request = Request(); _service.ConfirmSale(request); _service.ConfirmSale(request);
        Assert.Equal(0, Balance().Quantity); Assert.Equal(0, Balance().Reserved);
        Assert.All(_service.ListLayaways(), item => Assert.Equal(LayawayStatus.Expired, item.Status));
        var credits = _store.Read(data => data.ListState<BalanceRecord>("balance"));
        Assert.Equal(2, credits.Count); Assert.Equal(3000, credits.Sum(credit => credit.BalanceMinor));
        Assert.Equal(13000, _store.Read(data => data.ListState<CashEntry>("cash")).Sum(entry => entry.AmountMinor));
        Assert.Single(_service.ListSales()); Assert.Empty(_service.ExpireDueLayaways(Guid.NewGuid()));
        Assert.NotEqual(first.Id, next.Id);
    }

    [Fact]
    public void AutomaticPrintAndCashDrawerRunOnceAndCopiesNeverOpenDrawer()
    {
        Stock(2); Open(); _service.SaveCommercePolicy(new(AutoOpenDrawerOnCash: true, AutoPrintTickets: true), []);
        var request = Request(); var cashSale = _service.ConfirmSale(request); _service.ConfirmSale(request);
        Assert.Equal(1, _printer.PrintCount); Assert.Equal(1, _printer.DrawerCount);
        Error("print_original", () => _service.PrintTicket(Guid.NewGuid(), cashSale.Id, false, "Segundo original después del automático"));
        _service.ConfirmSale(Request() with { Payments = [new(TenderKind.ManualCard, 10000, 0, "VOUCHER")] });
        Assert.Equal(2, _printer.PrintCount); Assert.Equal(1, _printer.DrawerCount);
        _service.PrintTicket(Guid.NewGuid(), cashSale.Id, true, "Copia solicitada");
        Assert.Equal(3, _printer.PrintCount); Assert.Equal(1, _printer.DrawerCount);
        Assert.Equal(0, Balance().Quantity); Assert.Equal(2, _service.ListSales().Count);
    }

    [Fact]
    public void UncertainAutomaticPrintKeepsSaleAndDoesNotRepeatPrintOrDrawerDuringRetry()
    {
        Stock(1); Open(); _service.SaveCommercePolicy(new(AutoOpenDrawerOnCash: true, AutoPrintTickets: true), []);
        _printer.FailNext = true; var request = Request(); var sale = _service.ConfirmSale(request);
        Assert.Equal("Uncertain", _store.Read(data => data.GetState<PrintJob>("print", sale.Id))!.State);
        Assert.Equal(sale.Id, _service.ConfirmSale(request).Id);
        Assert.Equal(1, _printer.PrintCount); Assert.Equal(1, _printer.DrawerCount);
        Assert.Single(_service.ListSales()); Assert.Equal(0, Balance().Quantity);
    }

    [Fact]
    public void CountSortingRespectsRevisionEvenWhenUtcMatches()
    {
        Open(5000);
        var first = _service.SubmitCashCount(Guid.NewGuid(), 1000, "Conteo 1", "Parcial");
        var second = _service.SubmitCashCount(Guid.NewGuid(), 5000, "Conteo 2", "Final");
        var shiftView = _service.ListShifts().Single();
        Assert.Equal(2, shiftView.Counts.Count);
        Assert.Equal(first.Id, shiftView.Counts[0].Id);
        Assert.Equal(second.Id, shiftView.Counts[1].Id);
        Assert.Equal(0, shiftView.DifferenceMinor);
    }

    [Fact]
    public void ConfirmedZeroCountIsDistinctFromPendingCount()
    {
        Open(0);
        var pending = _service.ListShifts().Single();
        Assert.Empty(pending.Counts);
        Assert.Null(pending.ExpectedMinor);
        Assert.Null(pending.DifferenceMinor);

        var count = _service.SubmitCashCount(Guid.NewGuid(), 0, "Cero confirmado", "Sin efectivo en caja");
        var counted = _service.ListShifts().Single();
        Assert.Single(counted.Counts);
        Assert.Equal(0, count.CountedMinor);
        Assert.Equal(0L, counted.ExpectedMinor);
        Assert.Equal(0L, counted.DifferenceMinor);
    }

    [Fact]
    public void TerminalDispatchLocationPersistsPerTerminalAndRequiresPermission()
    {
        var secondary = _service.GetInventoryLocations().First(item => item.Id != _location);
        _service.CreateUser(new("cajero.loc", "Cajero Ubicación", UserRole.Cashier, _password));
        var cashier = Other(username: "cajero.loc");
        Assert.Equal(_location, cashier.GetTerminalDispatchLocation().LocationId);
        Assert.False(cashier.GetTerminalDispatchLocation().CanEdit);
        Error("forbidden", () => cashier.SaveTerminalDispatchLocation(secondary.Id));

        var saved = _service.SaveTerminalDispatchLocation(secondary.Id);
        Assert.Equal(secondary.Id, saved.LocationId);
        Assert.Equal(secondary.Id, Other(username: "cajero.loc").GetTerminalDispatchLocation().LocationId);
    }

    [Fact]
    public void SupervisorDiscountOverrideAllowsCashierWithoutPersistingPassword()
    {
        Stock(2);
        _service.CreateUser(new("cajero.desc", "Cajero Descuento", UserRole.Cashier, _password));
        _service.CreateUser(new("sup.desc", "Supervisor Descuento", UserRole.Supervisor, _password));
        var cashier = Other(username: "cajero.desc");
        cashier.OpenShift(Guid.NewGuid(), 0);
        var baseReq = new SaleRequest(Guid.NewGuid(), _location, [new(_items[0].VariantId, 1)], [new(TenderKind.Cash, 5000, 5000)], GlobalDiscountBasisPoints: 5000);
        Error("permission_denied", () => cashier.QuoteSale(baseReq));

        var approval = cashier.AuthorizeSupervisorDiscount(new("sup.desc", _password, "Prenda de exhibición"));
        var approvedReq = baseReq with { DiscountApproval = approval };
        var quote = cashier.QuoteSale(approvedReq);
        Assert.Equal(5000, quote.TotalMinor);

        var sale = cashier.ConfirmSale(approvedReq);
        var replay = cashier.ConfirmSale(approvedReq);
        Assert.Equal(sale.Id, replay.Id);
        Assert.NotNull(sale.DiscountApproval);
        Assert.Equal("Supervisor Descuento", sale.DiscountApproval!.ApproverName);
        Assert.Equal("Prenda de exhibición", sale.DiscountApproval.Reason);

        var audit = _service.ListAudit().First(item => item.Action == "descuento.autorizado");
        Assert.Contains("Cajero Descuento", audit.Reason);
        Assert.Contains("Supervisor Descuento", audit.Reason);
        Assert.DoesNotContain(_password, JsonSerializer.Serialize(sale));
        Assert.DoesNotContain(_password, JsonSerializer.Serialize(_service.ListAudit()));
        Assert.DoesNotContain(_password, JsonSerializer.Serialize(cashier.GetOperationStatus(approvedReq.OperationId)));

        Error("discount_approval", () => cashier.ConfirmSale(approvedReq with { OperationId = Guid.NewGuid() }));
    }

    [Fact]
    public void ShiftCashEntriesIncludeSignedAmountsDocumentNumbersAndOperatorNames()
    {
        Stock(2);
        var shift = Open(10000);
        var sale = _service.ConfirmSale(Request());
        _service.MoveCash(Guid.NewGuid(), -2000, "Pago mensajería");
        _service.ReturnSale(Refund(sale));
        var entries = _service.GetShiftCashEntries(shift.Id);
        Assert.Equal(3, entries.Count);
        Assert.Contains(entries, item => item.DocumentNumber == sale.Number && item.Entry.AmountMinor == 10000 && item.OperatorName == "Administrador");
        Assert.Contains(entries, item => item.Entry.AmountMinor == -2000 && item.Entry.Reason == "Pago mensajería");
        Assert.Single(_service.ListReturns());
    }

    private sealed class TestPasswordHasher : IPasswordHasher
    {
        public string Hash(string password) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        public bool Verify(string password, string encodedHash) => Hash(password) == encodedHash;
        public void SimulateVerification(string password) { }
    }
    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _utc = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _utc;
        public override long GetTimestamp() => 0;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void SetUtc(DateTimeOffset utc) => _utc = utc;
    }
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        var target = Path.GetFullPath(_directory); var allowed = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
        if (!target.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Carpeta de prueba fuera de su raíz.");
        Directory.Delete(target, recursive: true);
    }
}
