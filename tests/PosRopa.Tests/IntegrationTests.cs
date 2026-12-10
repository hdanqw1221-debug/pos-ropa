using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class IntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaIntegrationTests");
    private readonly string _directory;
    private readonly string _password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
    private readonly SqlitePosStore _store;
    private readonly Pbkdf2PasswordHasher _hasher = new();
    private readonly IntegrationClock _clock = new();
    private readonly string _providerJournal;
    private readonly SimulatedIntegratedPaymentProvider _payments;
    private readonly SimulatedFiscalProvider _fiscal;
    private readonly PosService _service;
    private readonly Guid _variant;
    private readonly Guid _location;

    public IntegrationTests()
    {
        _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        _store = new(Path.Combine(_directory, "commerce.db"));
        _providerJournal = Path.Combine(_directory, "external-world", "provider.db");
        _payments = new(_providerJournal); _fiscal = new(_providerJournal);
        _service = Service(_payments, _fiscal); _service.Initialize();
        _service.Setup(new("Integraciones Demo", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 5, "admin", "Admin", _password));
        _service.Login("admin", _password);
        _variant = _service.CreateMatrix(new(new("CAM", "Camiseta", "Ropa"), ["M"], ["Negro"], 100m, 20m)).Single().VariantId;
        _location = _service.GetInventoryLocations()[0].Id;
        Adjust(10); _service.OpenShift(Guid.NewGuid(), 0);
    }

    private PosService Service(IIntegratedPaymentProvider payments, IFiscalProvider fiscal) => new(_store, _hasher, _clock, integratedPayments: payments, fiscalProvider: fiscal);
    private PosService Reopen()
    {
        var service = Service(new SimulatedIntegratedPaymentProvider(_providerJournal), new SimulatedFiscalProvider(_providerJournal));
        service.Login("admin", _password); return service;
    }
    private SaleRequest Request(Guid? operation = null, int quantity = 1) => new(operation ?? Guid.NewGuid(), _location,
        [new(_variant, quantity)], [new(TenderKind.IntegratedCard, checked(10000 * quantity), 0)]);
    private StockBalance Balance() => _store.Read(data => data.GetStockBalance(_variant, _location, InventoryCondition.Salable));
    private void Adjust(int quantity) => _service.AdjustStock(new(Guid.NewGuid(), _variant, _location, InventoryCondition.Salable,
        quantity, Balance().Version, "Preparación o ajuste comprobado", quantity > 0 ? 20m : null));
    private SaleRecord ManualSale() => _service.ConfirmSale(new(Guid.NewGuid(), _location, [new(_variant, 1)], [new(TenderKind.ManualCard, 10000, 0, "MAN-DEMO-001")]));
    private static void Error(string code, Action action) => Assert.Equal(code, Assert.Throws<PosException>(action).Code);

    [Fact]
    public void SimulatedReferenceNeverJoinsGuidDigitsIntoACardNumberAndPanProtectionRemains()
    {
        var operation = Guid.Parse("41111111-1111-1111-abcd-abcdefabcdef");
        var payment = _service.InitiateIntegratedSale(operation, Request());
        Assert.True(payment.ProviderApproved);
        var sale = _service.ConfirmIntegratedSale(operation);
        Assert.Equal(payment.Reference, sale.Payments.Single().Reference);
        Assert.Contains('X', payment.Reference);
        Assert.Equal(payment.Reference, Reopen().ListIntegratedPayments().Single().Reference);
        Error("card_data", () => _service.ConfirmSale(new(Guid.NewGuid(), _location, [new(_variant, 1)],
            [new(TenderKind.ManualCard, 10000, 0, "4111111111111111")])));
        Assert.Single(_service.ListSales());
    }

    [Fact]
    public void LostAuthorizationResponseIsQueriedAfterRestartAndAppliedExactlyOnce()
    {
        _payments.LoseNextAuthorizationResponse = true;
        var operation = Guid.NewGuid(); var request = Request();
        var uncertain = _service.InitiateIntegratedSale(operation, request);
        Assert.Equal(ExternalState.Reconcile, uncertain.State); Assert.False(uncertain.ProviderApproved);
        Assert.Equal(1, _payments.AuthorizationCount); Assert.Empty(_service.ListSales()); Assert.Equal(10, Balance().Quantity);
        Assert.Equal(ExternalState.Reconcile, _service.InitiateIntegratedSale(operation, request).State);
        Assert.Equal(1, _payments.AuthorizationCount);
        var reopened = Reopen(); var known = reopened.ReconcileIntegratedPayment(operation);
        Assert.Equal(ExternalState.Approved, known.State); Assert.True(known.ProviderApproved);
        var sale = reopened.ConfirmIntegratedSale(operation);
        Assert.Equal(sale.Id, reopened.ConfirmIntegratedSale(operation).Id);
        Assert.Single(reopened.ListSales()); Assert.Equal(9, Balance().Quantity); Assert.Equal(1, _payments.AuthorizationCount);
        Assert.Equal(known.Reference, Assert.Single(sale.Payments).Reference);
        Assert.Equal(TenderKind.IntegratedCard, sale.Payments[0].Kind);
        Assert.Equal(0, _store.Read(data => data.ListState<CashEntry>("cash").Where(entry => entry.Kind == TenderKind.Cash).Sum(entry => entry.AmountMinor)));
        Assert.Equal(sale.Id, reopened.ListIntegratedPayments().Single().SaleId);
    }

    [Fact]
    public void ApprovedPaymentSurvivesLocalStockFailureAndCanBeCompensatedWithLostResponse()
    {
        var operation = Guid.NewGuid(); var payment = _service.InitiateIntegratedSale(operation, Request());
        Assert.True(payment.ProviderApproved); Assert.Empty(_service.ListSales());
        Adjust(-10);
        Error("insufficient_stock", () => _service.ConfirmIntegratedSale(operation));
        var pending = _service.ListIntegratedPayments().Single();
        Assert.True(pending.ProviderApproved); Assert.Equal(ExternalState.Reconcile, pending.State);
        Assert.Null(pending.SaleId); Assert.Empty(_service.ListSales());
        Assert.Empty(_store.Read(data => data.ListState<CashEntry>("cash")));
        _payments.LoseNextReversalResponse = true;
        var compensation = Guid.NewGuid();
        Assert.Equal(ExternalState.Reconcile, _service.CompensateIntegratedPayment(compensation, operation, "No queda inventario disponible").State);
        Assert.Equal(1, _payments.ReversalCount);
        _ = _service.CompensateIntegratedPayment(compensation, operation, "No queda inventario disponible");
        Assert.Equal(1, _payments.ReversalCount);
        var reconciled = Reopen().ReconcileIntegratedPayment(operation);
        Assert.Equal(ExternalState.Compensated, reconciled.State);
        Error("payment_not_approved", () => _service.ConfirmIntegratedSale(operation));
        Assert.Equal(ExternalState.Compensated, _service.ListIntegratedPayments().Single().State);
        Assert.Equal(0, Balance().Quantity); Assert.Empty(_service.ListSales());
    }

    [Fact]
    public void LocalFailureCanBeResolvedWithoutAnotherProviderCharge()
    {
        var operation = Guid.NewGuid(); _ = _service.InitiateIntegratedSale(operation, Request());
        Adjust(-10); Error("insufficient_stock", () => _service.ConfirmIntegratedSale(operation));
        Adjust(1);
        var sale = _service.ConfirmIntegratedSale(operation);
        Assert.Equal(10000, sale.TotalMinor); Assert.Equal(0, Balance().Quantity);
        Assert.Equal(1, _payments.AuthorizationCount); Assert.Single(_service.ListSales());
        Error("payment_compensation", () => _service.CompensateIntegratedPayment(Guid.NewGuid(), operation, "No debe revertirse una venta aplicada"));
    }

    [Fact]
    public void ProviderDeclineHasNoLocalFinancialOrStockEffects()
    {
        _payments.RejectNextAuthorization = true;
        var operation = Guid.NewGuid(); var request = Request();
        Assert.Equal(ExternalState.Rejected, _service.InitiateIntegratedSale(operation, request).State);
        Assert.Equal(ExternalState.Rejected, _service.InitiateIntegratedSale(operation, request).State);
        Error("payment_not_approved", () => _service.ConfirmIntegratedSale(operation));
        Assert.Equal(ExternalState.Rejected, _service.ListIntegratedPayments().Single().State);
        Assert.Equal(0, _payments.AuthorizationCount); Assert.Equal(10, Balance().Quantity); Assert.Empty(_service.ListSales());
    }

    [Fact]
    public void ChangedPayloadAndSecondPaymentForSameSaleAreRejectedBeforeAnotherCharge()
    {
        var operation = Guid.NewGuid(); var request = Request();
        _ = _service.InitiateIntegratedSale(operation, request);
        Error("operation_conflict", () => _service.InitiateIntegratedSale(operation, Request(request.OperationId, 2)));
        Error("payment_sale_conflict", () => _service.InitiateIntegratedSale(Guid.NewGuid(), request));
        Assert.Equal(1, _payments.AuthorizationCount);
    }

    [Fact]
    public void DirectIntegratedTenderCannotBypassTheProvider()
    {
        Error("integrated_required", () => _service.ConfirmSale(Request()));
        Assert.Empty(_service.ListSales()); Assert.Equal(10, Balance().Quantity); Assert.Equal(0, _payments.AuthorizationCount);
        Assert.Equal(TenderKind.ManualCard, Assert.Single(ManualSale().Payments).Kind);
    }

    [Fact]
    public void FiscalRejectionPreservesSaleAndCorrectionCreatesAuditedNewRevision()
    {
        var sale = ManualSale(); _fiscal.RejectNextSubmission = true;
        var rejected = _service.ProcessFiscalDocument(sale.Id);
        Assert.Equal(ExternalState.Rejected, rejected.State); Assert.Equal(1, _fiscal.SubmissionCount);
        Assert.Equal(ExternalState.Rejected, _service.ProcessFiscalDocument(sale.Id).State); Assert.Equal(1, _fiscal.SubmissionCount);
        Assert.Single(_service.ListSales()); Assert.Equal(9, Balance().Quantity);
        var correction = Guid.NewGuid();
        Assert.Equal(ExternalState.Approved, _service.CorrectAndRetryFiscal(correction, sale.Id, "DEMO-CLIENTE", "Corregir dato ficticio de facturación").State);
        Assert.Equal(ExternalState.Approved, _service.CorrectAndRetryFiscal(correction, sale.Id, "DEMO-CLIENTE", "Corregir dato ficticio de facturación").State);
        Assert.Equal(2, _fiscal.SubmissionCount); Assert.Single(_service.ListSales()); Assert.Equal(9, Balance().Quantity);
        Assert.Contains(_service.ListAudit(), entry => entry.Action == "fiscal.corregido");
        Assert.Equal(1, _store.Read(data => data.GetState<FiscalDispatchRecord>("fiscal-dispatch", sale.Id)!).Revision);
    }

    [Fact]
    public void LostFiscalResponseIsQueriedWithoutDuplicateSubmission()
    {
        var sale = ManualSale(); _fiscal.LoseNextSubmissionResponse = true;
        Assert.Equal(ExternalState.Reconcile, _service.ProcessFiscalDocument(sale.Id).State);
        Assert.Equal(ExternalState.Approved, Reopen().ProcessFiscalDocument(sale.Id).State);
        Assert.Equal(1, _fiscal.SubmissionCount); Assert.Single(_service.ListSales());
    }

    [Fact]
    public void SimulatorsAreDisabledOutsideDemoAndStrictFiscalPolicyBlocksBeforeCharge()
    {
        _service.SaveCommercePolicy(new(AllowFiscalPending: false), []);
        Error("fiscal_profile_required", () => _service.InitiateIntegratedSale(Guid.NewGuid(), Request()));
        Assert.Equal(0, _payments.AuthorizationCount);
        _service.SaveCommercePolicy(new(), []);
        var sale = ManualSale();
        _service.UpdateSettings(new("Integraciones Demo", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", false, 5));
        Error("simulation_disabled", () => _service.InitiateIntegratedSale(Guid.NewGuid(), Request()));
        Error("simulation_disabled", () => _service.ProcessFiscalDocument(sale.Id));
        Assert.Equal(0, _payments.AuthorizationCount); Assert.Equal(0, _fiscal.SubmissionCount);
    }

    [Fact]
    public void SimulatorProviderJournalEnforcesIdempotencyAndPersistsAcrossInstances()
    {
        var request = new IntegratedAuthorization(Guid.NewGuid(), 2500, "COP", 2);
        var first = _payments.Authorize(request); Assert.Equal(first, _payments.Authorize(request));
        Error("provider_idempotency", () => _payments.Authorize(request with { AmountMinor = 3000 }));
        var reopened = new SimulatedIntegratedPaymentProvider(_providerJournal);
        Assert.Equal(first, reopened.Query(request.OperationId)); Assert.Equal(1, reopened.AuthorizationCount);
        var reversal = new IntegratedReversal(Guid.NewGuid(), request.OperationId, 2500, "COP");
        Assert.Equal(ExternalState.Compensated, reopened.Reverse(reversal).State);
        Assert.Equal(ExternalState.Compensated, reopened.Reverse(reversal).State); Assert.Equal(1, reopened.ReversalCount);
        Error("simulated_reversal_exists", () => reopened.Reverse(reversal with { OperationId = Guid.NewGuid() }));
    }

    [Fact]
    public void AnotherOperatorCannotApplyOrQueryThePaymentAndCannotManageFiscalOutbox()
    {
        var paymentId = Guid.NewGuid(); _ = _service.InitiateIntegratedSale(paymentId, Request());
        _service.CreateUser(new("cajero", "Cajero", UserRole.Cashier, _password));
        _service.Logout(); _service.Login("cajero", _password);
        Error("payment_owner", () => _service.ConfirmIntegratedSale(paymentId));
        Error("payment_owner", () => _service.ReconcileIntegratedPayment(paymentId));
        Error("forbidden", () => _service.ListFiscalOperations());
        Error("forbidden", () => _service.CompensateIntegratedPayment(Guid.NewGuid(), paymentId, "Sin permiso"));
        Assert.Empty(_service.ListIntegratedPayments()); Assert.Equal(1, _payments.AuthorizationCount);
    }

    [Fact]
    public void ExplicitRetryAfterAuthoritativeNotFoundUsesSameExternalKeyOnce()
    {
        var interrupted = Service(new InterruptedPaymentProvider(_payments), new InterruptedFiscalProvider(_fiscal));
        interrupted.Login("admin", _password);
        var paymentId = Guid.NewGuid();
        Assert.Equal(ExternalState.Reconcile, interrupted.InitiateIntegratedSale(paymentId, Request()).State);
        Error("retry_not_allowed", () => interrupted.RetryIntegrationDelivery(Guid.NewGuid(), paymentId, false, "Debe consultarse antes"));
        Assert.Equal("not_found", interrupted.ReconcileIntegratedPayment(paymentId).LastError);
        var retryId = Guid.NewGuid();
        Assert.Equal(ExternalState.Approved, interrupted.RetryIntegrationDelivery(retryId, paymentId, false, "La consulta confirmó que no existe").State);
        Assert.Equal(ExternalState.Approved, interrupted.RetryIntegrationDelivery(retryId, paymentId, false, "La consulta confirmó que no existe").State);
        Assert.Equal(1, _payments.AuthorizationCount);
        var sale = interrupted.ConfirmIntegratedSale(paymentId);
        Assert.Equal(ExternalState.Reconcile, interrupted.ProcessFiscalDocument(sale.Id).State);
        Assert.Equal("not_found", interrupted.ProcessFiscalDocument(sale.Id).LastError);
        var fiscalRetry = Guid.NewGuid();
        Assert.Equal(ExternalState.Approved, interrupted.RetryIntegrationDelivery(fiscalRetry, sale.Id, true, "Consulta fiscal sin operación existente").State);
        Assert.Equal(ExternalState.Approved, interrupted.RetryIntegrationDelivery(fiscalRetry, sale.Id, true, "Consulta fiscal sin operación existente").State);
        Assert.Equal(1, _fiscal.SubmissionCount);
    }

    [Fact]
    public void ProviderCardNumberIsRejectedWithoutPersistingIt()
    {
        var service = Service(new UnsafeReferenceProvider(), _fiscal); service.Login("admin", _password);
        var paymentId = Guid.NewGuid(); var result = service.InitiateIntegratedSale(paymentId, Request());
        Assert.Equal(ExternalState.Reconcile, result.State); Assert.Empty(result.Reference); Assert.False(result.ProviderApproved);
        var serialized = System.Text.Json.JsonSerializer.Serialize(_store.Read(data => data.GetState<IntegratedPaymentRecord>("integrated-payment", paymentId)));
        Assert.DoesNotContain("4111111111111111", serialized);
        Assert.DoesNotContain("4111111111111111", System.Text.Json.JsonSerializer.Serialize(_service.ListAudit()));
    }

    [Fact]
    public void AnotherBranchCannotListReconcileReverseOrSubmitTheOriginalOperations()
    {
        var paymentId = Guid.NewGuid(); _ = _service.InitiateIntegratedSale(paymentId, Request());
        var sale = ManualSale();
        var terminal = _service.RegisterTerminal(Guid.NewGuid(), Guid.NewGuid(), "Sucursal dos", "Caja dos", "Terminal dos", [_service.GetSession()!.UserId]);
        var other = new PosService(new SqlitePosStore(_store.DatabasePath, terminal.Id), _hasher, _clock, integratedPayments: _payments, fiscalProvider: _fiscal);
        other.Login("admin", _password);
        Assert.Empty(other.ListIntegratedPayments()); Assert.Empty(other.ListFiscalOperations());
        Error("payment_owner", () => other.ReconcileIntegratedPayment(paymentId));
        Error("payment_owner", () => other.CompensateIntegratedPayment(Guid.NewGuid(), paymentId, "Otra sucursal no puede revertir"));
        Error("forbidden", () => other.ProcessFiscalDocument(sale.Id));
        Error("forbidden", () => other.CorrectAndRetryFiscal(Guid.NewGuid(), sale.Id, "DEMO", "Otra sucursal"));
        Assert.Equal(1, _payments.AuthorizationCount); Assert.Equal(0, _payments.ReversalCount); Assert.Equal(0, _fiscal.SubmissionCount);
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
    private sealed class IntegrationClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
    }
    private sealed class InterruptedPaymentProvider(IIntegratedPaymentProvider inner) : IIntegratedPaymentProvider
    {
        private bool _first = true;
        public string Name => inner.Name;
        public bool IsSimulation => true;
        public ProviderResult Authorize(IntegratedAuthorization request)
        {
            if (_first) { _first = false; throw new IOException("Interrupción antes de enviar."); }
            return inner.Authorize(request);
        }
        public ProviderResult Query(Guid operationId) => inner.Query(operationId);
        public ProviderResult Reverse(IntegratedReversal request) => inner.Reverse(request);
    }
    private sealed class InterruptedFiscalProvider(IFiscalProvider inner) : IFiscalProvider
    {
        private bool _first = true;
        public string Name => inner.Name;
        public bool IsSimulation => true;
        public ProviderResult Submit(FiscalProviderRequest request)
        {
            if (_first) { _first = false; throw new IOException("Interrupción antes de enviar."); }
            return inner.Submit(request);
        }
        public ProviderResult Query(Guid operationId) => inner.Query(operationId);
    }
    private sealed class UnsafeReferenceProvider : IIntegratedPaymentProvider
    {
        public string Name => "unsafe-test";
        public bool IsSimulation => true;
        public ProviderResult Authorize(IntegratedAuthorization request) => new(ExternalState.Approved, "4111111111111111");
        public ProviderResult Query(Guid operationId) => new(ExternalState.Pending, "");
        public ProviderResult Reverse(IntegratedReversal request) => new(ExternalState.Pending, "");
    }
}
