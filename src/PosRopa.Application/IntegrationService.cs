using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    /// <summary>Persiste una intención antes de autorizar. Repetir nunca vuelve a autorizar automáticamente.</summary>
    /// <param name="paymentOperationId">Clave estable y distinta de la operación de venta.</param>
    /// <param name="request">Venta con exactamente un pago IntegratedCard; sin datos de tarjeta ni referencia inventada.</param>
    /// <remarks>Un resultado Reconcile exige consulta. La aprobación aún no mueve stock ni registra una venta.</remarks>
    public IntegratedPaymentRecord InitiateIntegratedSale(Guid paymentOperationId, SaleRequest request)
    {
        if (request is null || request.Lines is null || request.Payments is null || request.Lines.Any(line => line is null) || request.Payments.Any(payment => payment is null))
            throw new PosException("cart", "Faltan las líneas o los pagos del carrito.");
        var provider = IntegratedProvider();
        if (request.OperationId == Guid.Empty || request.OperationId == paymentOperationId)
            throw new PosException("payment_operation", "La venta y el pago necesitan identificadores distintos y estables.");
        var integrated = request.Payments.Where(payment => payment.Kind == TenderKind.IntegratedCard).ToArray();
        if (integrated.Length != 1 || integrated[0].AppliedMinor <= 0 || integrated[0].BalanceId is not null ||
            !string.IsNullOrEmpty(integrated[0].Reference) || integrated[0].ReceivedMinor != 0 && integrated[0].ReceivedMinor != integrated[0].AppliedMinor)
            throw new PosException("integrated_payment", "Agrega un único pago integrado positivo, sin referencia manual ni datos de tarjeta.");
        request = request with { Lines = request.Lines.ToArray(), Payments = request.Payments.Select(payment => payment.Kind == TenderKind.IntegratedCard ? payment with { ReceivedMinor = 0 } : payment).ToArray() };
        var intent = Mutate(Permissions.Sell, "pago.integrado.iniciado", paymentOperationId, request, (data, actor) =>
        {
            EnsureTenderKindsEnabled(data, request.Payments.Select(payment => payment.Kind));
            CheckProvider(data, provider.Name, provider.IsSimulation);
            PreflightIntegrated(data, actor, request);
            if (data.GetOperation(request.OperationId) is not null || data.GetInventoryOperation(request.OperationId) is not null || data.ListState<IntegratedPaymentRecord>("integrated-payment").Any(payment => payment.SaleOperationId == request.OperationId))
                throw new PosException("payment_sale_conflict", "La venta ya tiene una operación o intención de pago. Recupera su resultado original.");
            var profile = data.GetProfile()!; var now = _clock.GetUtcNow();
            var value = new IntegratedPaymentRecord(paymentOperationId, request.OperationId, actor.Id, profile.BranchId,
                profile.RegisterId, profile.TerminalId, integrated[0].AppliedMinor, profile.CurrencyCode, profile.CurrencyScale,
                provider.Name, ExternalState.Initiated, false, "", JsonSerializer.Serialize(request), IntegrationFingerprint(request),
                0, null, null, "", now, now);
            data.SaveState("integrated-payment", value.Id, value, true);
            SavePaymentExternal(data, value); return value;
        });
        var shouldSend = false;
        lock (_gate) intent = store.Write(data =>
        {
            var actor = Require(data, Permissions.Sell); var current = Find<IntegratedPaymentRecord>(data, "integrated-payment", intent.Id);
            PaymentOwner(data, actor, current, false); CheckPaymentProvider(data, provider, current);
            if (current.Attempts != 0) return current;
            var pending = current with { Attempts = 1, State = ExternalState.Pending, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("integrated-payment", pending.Id, pending); SavePaymentExternal(data, pending); shouldSend = true;
            return pending;
        });
        if (!shouldSend) return intent;
        try { return SavePaymentProviderResult(intent.Id, provider.Authorize(new(intent.Id, intent.AmountMinor, intent.Currency, intent.CurrencyScale))); }
        catch (Exception exception) when (ProviderFailure(exception))
        { return PaymentUncertain(intent.Id, "La respuesta de autorización no se confirmó. Consulta esta misma operación; no vuelvas a cobrar."); }
    }

    /// <summary>Consulta autorización o reversión por su clave durable; nunca llama a Authorize.</summary>
    public IntegratedPaymentRecord ReconcileIntegratedPayment(Guid paymentOperationId)
    {
        var provider = IntegratedProvider(); IntegratedPaymentRecord intent;
        lock (_gate) intent = store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell); var current = Find<IntegratedPaymentRecord>(data, "integrated-payment", paymentOperationId);
            PaymentOwner(data, actor, current, true); CheckPaymentProvider(data, provider, current);
            return current;
        });
        if (intent.SaleId is not null || intent.State == ExternalState.Compensated) return intent;
        try
        {
            var result = provider.Query(intent.CompensationId ?? intent.Id);
            return intent.CompensationId is Guid compensation ? SaveCompensationResult(compensation, result) : SavePaymentProviderResult(intent.Id, result);
        }
        catch (Exception exception) when (ProviderFailure(exception))
        { return PaymentUncertain(intent.Id, "No se confirmó la consulta al proveedor. Conserva la operación pendiente de conciliación."); }
    }

    /// <summary>Aplica una autorización conocida a venta, pagos y stock en una única transacción local.</summary>
    /// <remarks>Un fallo local conserva la aprobación. Puede repetirse tras resolver stock o compensarse explícitamente.
    /// La marca SaleId y el resultado idempotente se confirman en la misma transacción que ConfirmSaleCore.</remarks>
    public SaleRecord ConfirmIntegratedSale(Guid paymentOperationId)
    {
        IntegratedPaymentRecord intent;
        lock (_gate) intent = store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell); var value = Find<IntegratedPaymentRecord>(data, "integrated-payment", paymentOperationId);
            PaymentOwner(data, actor, value, false); return value;
        });
        try
        {
            var confirmed = Mutate(Permissions.Sell, "venta.integrada.confirmada", intent.SaleOperationId,
                new { paymentOperationId, intent.Fingerprint }, (data, actor) =>
            {
                var current = Find<IntegratedPaymentRecord>(data, "integrated-payment", paymentOperationId);
                PaymentOwner(data, actor, current, false);
                var provider = IntegratedProvider(); CheckPaymentProvider(data, provider, current);
                if (!current.ProviderApproved || current.State is not (ExternalState.Approved or ExternalState.Reconcile) || current.CompensationId is not null)
                    throw new PosException("payment_not_approved", "Consulta la aprobación y resuelve cualquier reversión antes de aplicar la venta.");
                if (current.SaleId is not null) return Find<SaleRecord>(data, "sale", current.SaleId.Value);
                var request = JsonSerializer.Deserialize<SaleRequest>(current.RequestJson) ?? throw new InvalidDataException("Petición de pago inválida.");
                if (IntegrationFingerprint(request) != current.Fingerprint) throw new PosException("payment_fingerprint", "La petición de pago persistida cambió.");
                request = request with { Payments = request.Payments.Select(payment => payment.Kind == TenderKind.IntegratedCard ? payment with { Reference = current.Reference } : payment).ToArray() };
                var sale = ConfirmSaleCore(data, actor, request, integratedAuthorized: true);
                var applied = current with { SaleId = sale.Id, State = ExternalState.Approved, LastError = "", UpdatedUtc = _clock.GetUtcNow() };
                data.SaveState("integrated-payment", applied.Id, applied); SavePaymentExternal(data, applied);
                return sale;
            });
            TryAutomaticSaleEffects(confirmed.Id);
            return confirmed;
        }
        catch (PosException exception)
        {
            if (intent.ProviderApproved && intent.SaleId is null)
                _ = PaymentUncertain(intent.Id, $"La venta local no se confirmó ({exception.Code}). Resuelve el motivo y repite la aplicación, o compensa el pago.");
            throw;
        }
    }

    /// <summary>Revierte un cobro aprobado que aún no produjo venta local; persiste la reversión antes del envío.</summary>
    public IntegratedPaymentRecord CompensateIntegratedPayment(Guid compensationOperationId, Guid paymentOperationId, string reason)
    {
        var provider = IntegratedProvider();
        _ = Mutate(Permissions.IntegrationsManage, "pago.integrado.compensacion", compensationOperationId,
            new { compensationOperationId, paymentOperationId, reason }, (data, actor) =>
        {
            CheckProvider(data, provider.Name, provider.IsSimulation); reason = Required(reason, "motivo de compensación", 200);
            var payment = Find<IntegratedPaymentRecord>(data, "integrated-payment", paymentOperationId);
            PaymentOwner(data, actor, payment, true);
            CheckPaymentProvider(data, provider, payment);
            if (!payment.ProviderApproved || payment.SaleId is not null || payment.State == ExternalState.Compensated)
                throw new PosException("payment_compensation", "Solo se compensa una aprobación conocida que no se aplicó a una venta local.");
            if (payment.CompensationId is not null) throw new PosException("payment_compensation_exists", "Ya existe una reversión. Consulta su resultado antes de otra acción.");
            var reversal = new PaymentCompensationRecord(compensationOperationId, payment.Id, actor.Id, reason,
                ExternalState.Initiated, "", 0, "", _clock.GetUtcNow());
            data.SaveState("payment-compensation", reversal.Id, reversal, true);
            var locked = payment with { CompensationId = reversal.Id, State = ExternalState.Reconcile, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("integrated-payment", locked.Id, locked); SavePaymentExternal(data, locked); return reversal;
        });
        var shouldSend = false;
        IntegratedPaymentRecord intent;
        lock (_gate) intent = store.Write(data =>
        {
            var actor = Require(data, Permissions.IntegrationsManage); var payment = Find<IntegratedPaymentRecord>(data, "integrated-payment", paymentOperationId);
            PaymentOwner(data, actor, payment, true); CheckPaymentProvider(data, provider, payment);
            var compensation = Find<PaymentCompensationRecord>(data, "payment-compensation", compensationOperationId);
            if (compensation.PaymentId != payment.Id || payment.CompensationId != compensation.Id) throw new PosException("payment_compensation", "Reversión y pago no coinciden.");
            if (compensation.Attempts == 0)
            {
                data.SaveState("payment-compensation", compensation.Id, compensation with { State = ExternalState.Pending, Attempts = 1, UpdatedUtc = _clock.GetUtcNow() });
                shouldSend = true;
            }
            return payment;
        });
        if (!shouldSend) return intent;
        try { return SaveCompensationResult(compensationOperationId, provider.Reverse(new(compensationOperationId, intent.Id, intent.AmountMinor, intent.Currency))); }
        catch (Exception exception) when (ProviderFailure(exception))
        { return PaymentUncertain(intent.Id, "La reversión quedó sin respuesta confirmada. Consulta su misma operación antes de repetir."); }
    }

    public IReadOnlyList<IntegratedPaymentRecord> ListIntegratedPayments()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell); var manage = data.HasPermission(actor.Role, Permissions.IntegrationsManage);
            var profile = data.GetProfile()!;
            return data.ListState<IntegratedPaymentRecord>("integrated-payment").Where(payment => payment.BranchId == profile.BranchId && (manage || payment.UserId == actor.Id && payment.TerminalId == profile.TerminalId))
                .OrderByDescending(payment => payment.CreatedUtc).ToArray();
        });
    }

    /// <summary>Procesa la salida fiscal persistida por la venta. Una respuesta perdida se consulta, sin reenviar automáticamente.</summary>
    public ExternalOperation ProcessFiscalDocument(Guid saleId)
    {
        var provider = FiscalProvider();
        FiscalProviderRequest request; ExternalOperation external; var query = false;
        lock (_gate) (request, external) = store.Write(data =>
        {
            var actor = Require(data, Permissions.IntegrationsManage); CheckProvider(data, provider.Name, provider.IsSimulation);
            var sale = Find<SaleRecord>(data, "sale", saleId); var current = Find<ExternalOperation>(data, "external", saleId);
            FiscalBranch(data, sale);
            if (current.Kind != "fiscal") throw new PosException("fiscal_operation", "El documento no corresponde a la salida fiscal.");
            if (current.Attempts > 0 && current.Provider != provider.Name) throw new PosException("provider_mismatch", "Restaura el proveedor original para consultar este envío fiscal.");
            var dispatch = data.GetState<FiscalDispatchRecord>("fiscal-dispatch", saleId) ?? new(saleId, saleId, 0, "", 0, _clock.GetUtcNow());
            var snapshot = FiscalSnapshot(data, sale, dispatch);
            if (current.State is ExternalState.Approved or ExternalState.Rejected) return (snapshot, current);
            query = dispatch.Attempts > 0;
            var sending = current with { State = ExternalState.Pending, Provider = provider.Name, Attempts = current.Attempts + 1, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("fiscal-dispatch", saleId, dispatch with { Attempts = dispatch.Attempts + 1, UpdatedUtc = _clock.GetUtcNow() });
            data.SaveState("external", saleId, sending);
            data.AddAudit(Event(actor.Id, data.GetProfile(), query ? "fiscal.consulta" : "fiscal.envio", "Procesamiento de salida fiscal", saleId.ToString()));
            return (snapshot, sending);
        });
        if (external.State is ExternalState.Approved or ExternalState.Rejected) return external;
        try { return SaveFiscalResult(saleId, request.OperationId, query ? provider.Query(request.OperationId) : provider.Submit(request)); }
        catch (Exception exception) when (ProviderFailure(exception))
        { return SaveFiscalUncertain(saleId, request.OperationId); }
    }

    /// <summary>Corrige datos de facturación tras rechazo; conserva venta e historial y genera una clave fiscal nueva.</summary>
    public ExternalOperation CorrectAndRetryFiscal(Guid correctionOperationId, Guid saleId, string billingReference, string reason)
    {
        _ = Mutate(Permissions.IntegrationsManage, "fiscal.corregido", correctionOperationId,
            new { correctionOperationId, saleId, billingReference, reason }, (data, actor) =>
        {
            var provider = FiscalProvider(); CheckProvider(data, provider.Name, provider.IsSimulation);
            var external = Find<ExternalOperation>(data, "external", saleId);
            FiscalBranch(data, Find<SaleRecord>(data, "sale", saleId));
            if (external.Attempts > 0 && external.Provider != provider.Name) throw new PosException("provider_mismatch", "La corrección debe enviarse al proveedor fiscal original.");
            if (external.Kind != "fiscal" || external.State != ExternalState.Rejected) throw new PosException("fiscal_correction", "Solo se corrige un envío fiscal rechazado con respuesta conocida.");
            reason = Required(reason, "motivo de corrección", 200);
            billingReference = CatalogRules.Text(billingReference, "referencia de facturación", 120, true);
            var previous = data.GetState<FiscalDispatchRecord>("fiscal-dispatch", saleId) ?? new(saleId, saleId, 0, "", 0, _clock.GetUtcNow());
            var revision = checked(previous.Revision + 1);
            var correction = new FiscalCorrectionRecord(correctionOperationId, saleId, actor.Id, revision, billingReference, reason, _clock.GetUtcNow());
            data.SaveState("fiscal-correction", correction.Id, correction, true);
            data.SaveState("fiscal-dispatch", saleId, new FiscalDispatchRecord(saleId, correction.Id, revision, billingReference, 0, _clock.GetUtcNow()));
            data.SaveState("external", saleId, external with { State = ExternalState.Pending, Reference = "", LastError = "", UpdatedUtc = _clock.GetUtcNow() });
            return correction;
        });
        return ProcessFiscalDocument(saleId);
    }

    public IReadOnlyList<ExternalOperation> ListFiscalOperations()
    {
        lock (_gate) return store.Read(data =>
        {
            Require(data, Permissions.IntegrationsManage);
            var sales = data.ListState<SaleRecord>("sale").Where(sale => sale.BranchId == data.GetProfile()!.BranchId).Select(sale => sale.Id).ToHashSet();
            return data.ListState<ExternalOperation>("external").Where(operation => operation.Kind == "fiscal" && sales.Contains(operation.DocumentId)).OrderByDescending(operation => operation.UpdatedUtc).ToArray();
        });
    }

    /// <summary>Reenvío explícito tras not_found autoritativo; conserva exactamente la clave y petición externas.</summary>
    /// <remarks>El adaptador solo puede devolver not_found cuando puede garantizar que la operación no existe,
    /// nunca ante un error de red o una réplica atrasada. El proveedor sigue obligado a ser idempotente.</remarks>
    public ExternalOperation RetryIntegrationDelivery(Guid retryOperationId, Guid targetId, bool fiscal, string reason)
    {
        _ = Mutate(Permissions.IntegrationsManage, "integracion.reintento", retryOperationId,
            new { retryOperationId, targetId, fiscal, reason }, (data, actor) =>
        {
            _ = Required(reason, "motivo de reintento", 200);
            Guid providerOperation;
            if (fiscal)
            {
                var provider = FiscalProvider(); CheckProvider(data, provider.Name, provider.IsSimulation);
                var external = Find<ExternalOperation>(data, "external", targetId);
                FiscalBranch(data, Find<SaleRecord>(data, "sale", targetId));
                var dispatch = Find<FiscalDispatchRecord>(data, "fiscal-dispatch", targetId);
                if (external.Kind != "fiscal" || external.Provider != provider.Name || external.State != ExternalState.Pending || external.LastError != "not_found")
                    throw new PosException("retry_not_allowed", "Consulta primero el envío fiscal: el proveedor debe confirmar que la clave no existe.");
                providerOperation = dispatch.ProviderOperationId;
            }
            else
            {
                var payment = Find<IntegratedPaymentRecord>(data, "integrated-payment", targetId); PaymentOwner(data, actor, payment, true); CheckPaymentProvider(data, IntegratedProvider(), payment);
                if (payment.State != ExternalState.Pending || payment.LastError != "not_found" || payment.ProviderApproved || payment.SaleId is not null || payment.CompensationId is not null)
                    throw new PosException("retry_not_allowed", "Consulta primero el pago: el proveedor debe confirmar que la clave no existe.");
                providerOperation = payment.Id;
            }
            var retry = new IntegrationRetryRecord(retryOperationId, targetId, providerOperation, fiscal, false, _clock.GetUtcNow());
            data.SaveState("integration-retry", retry.Id, retry, true); return retry;
        });
        var send = false; FiscalProviderRequest? document = null; IntegratedPaymentRecord? intent = null;
        ExternalOperation current;
        lock (_gate) current = store.Write(data =>
        {
            var actor = Require(data, Permissions.IntegrationsManage); var retry = Find<IntegrationRetryRecord>(data, "integration-retry", retryOperationId);
            var external = Find<ExternalOperation>(data, "external", targetId);
            if (retry.Attempted) return external;
            if (external.State != ExternalState.Pending || external.LastError != "not_found") throw new PosException("retry_not_allowed", "El estado cambió desde la consulta. Revisa el resultado actual.");
            if (fiscal)
            {
                FiscalBranch(data, Find<SaleRecord>(data, "sale", targetId));
                var provider = FiscalProvider(); CheckProvider(data, provider.Name, provider.IsSimulation);
                if (external.Provider != provider.Name) throw new PosException("provider_mismatch", "Configura el proveedor original.");
                var dispatch = Find<FiscalDispatchRecord>(data, "fiscal-dispatch", targetId);
                if (dispatch.ProviderOperationId != retry.ProviderOperationId) throw new PosException("retry_not_allowed", "La versión fiscal cambió.");
                document = FiscalSnapshot(data, Find<SaleRecord>(data, "sale", targetId), dispatch);
                data.SaveState("fiscal-dispatch", targetId, dispatch with { Attempts = dispatch.Attempts + 1, UpdatedUtc = _clock.GetUtcNow() });
            }
            else
            {
                intent = Find<IntegratedPaymentRecord>(data, "integrated-payment", targetId); PaymentOwner(data, actor, intent, true); CheckPaymentProvider(data, IntegratedProvider(), intent);
                if (intent.ProviderApproved || intent.CompensationId is not null || intent.SaleId is not null) throw new PosException("retry_not_allowed", "El pago ya fue aprobado, aplicado o revertido.");
                intent = intent with { Attempts = intent.Attempts + 1, LastError = "", UpdatedUtc = _clock.GetUtcNow() };
                data.SaveState("integrated-payment", targetId, intent);
            }
            var pending = external with { Attempts = external.Attempts + 1, LastError = "", UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("external", targetId, pending); data.SaveState("integration-retry", retry.Id, retry with { Attempted = true }); send = true;
            return pending;
        });
        if (!send) return current;
        if (fiscal)
        {
            try { return SaveFiscalResult(targetId, document!.OperationId, FiscalProvider().Submit(document)); }
            catch (Exception exception) when (ProviderFailure(exception)) { return SaveFiscalUncertain(targetId, document!.OperationId); }
        }
        IntegratedPaymentRecord result;
        try { result = SavePaymentProviderResult(targetId, IntegratedProvider().Authorize(new(intent!.Id, intent.AmountMinor, intent.Currency, intent.CurrencyScale))); }
        catch (Exception exception) when (ProviderFailure(exception)) { result = PaymentUncertain(targetId, "El reintento quedó sin respuesta confirmada. Consulta la misma clave."); }
        return new(result.Id, result.SaleId ?? result.SaleOperationId, "payment", result.Provider, result.AmountMinor,
            result.State, result.Reference, result.Attempts, result.LastError, result.UpdatedUtc);
    }

    private void PreflightIntegrated(IPosData data, UserAccount actor, SaleRequest request)
    {
        _ = OpenShiftFor(data, actor);
        var profile = data.GetProfile()!;
        if (!Policy(data).AllowFiscalPending) throw new PosException("fiscal_profile_required", "Este perfil exige emisión fiscal previa; configura un proveedor fiscal certificado antes de cobrar.");
        if (!data.ListLocations().Any(location => location.Id == request.LocationId && location.BranchId == profile.BranchId)) throw new PosException("location", "Selecciona una ubicación de la sucursal.");
        if (request.CustomerId is Guid customer && !Find<CustomerRecord>(data, "customer", customer).Active) throw new PosException("customer", "El cliente está inactivo.");
        var quote = Quote(data, actor, request);
        var layaway = request.LayawayId is Guid layawayId ? Find<LayawayRecord>(data, "layaway", layawayId) : null;
        if (request.Payments.Count > 20 || request.Payments.Any(payment => !Enum.IsDefined(payment.Kind) || payment.AppliedMinor < 0 || payment.ReceivedMinor < 0 || payment.Kind == TenderKind.Deposit) ||
            request.Payments.Sum(payment => payment.AppliedMinor) != quote.TotalMinor - (layaway?.DepositedMinor ?? 0))
            throw new PosException("payment_total", "Los pagos deben cubrir exactamente el saldo de la venta.");
        foreach (var line in request.Lines)
        {
            var stock = data.GetStockBalance(line.VariantId, request.LocationId, InventoryCondition.Salable);
            if (stock.Available + (layaway is null ? 0 : line.Quantity) < line.Quantity)
                throw new PosException("stock_insufficient", "No hay existencias disponibles suficientes para iniciar el cobro.");
        }
        foreach (var payment in request.Payments)
        {
            _ = PaymentReference(payment.Reference, payment.Kind);
            if (payment.AppliedMinor == 0 && payment.ReceivedMinor > 0)
                throw new PosException("payment", "No registres dinero recibido en un medio sin importe aplicado.");
            if (payment.Kind == TenderKind.Cash && payment.ReceivedMinor < payment.AppliedMinor ||
                payment.Kind != TenderKind.Cash && payment.ReceivedMinor != 0 && payment.ReceivedMinor != payment.AppliedMinor)
                throw new PosException("payment", "Revisa los importes recibidos antes de autorizar.");
            if (payment.Kind is TenderKind.ManualCard or TenderKind.Transfer && string.IsNullOrWhiteSpace(payment.Reference))
                throw new PosException("payment_reference", "Registra la referencia del comprobante externo.");
            if (payment.Kind is TenderKind.GiftCard or TenderKind.StoreCredit)
            {
                var balance = payment.BalanceId is Guid balanceId ? Find<BalanceRecord>(data, "balance", balanceId) : throw new PosException("balance", "Selecciona el saldo utilizado.");
                if (!balance.Active || balance.Kind != payment.Kind || balance.BalanceMinor < payment.AppliedMinor) throw new PosException("balance", "El saldo no está disponible.");
                if (balance.Kind == TenderKind.StoreCredit && balance.CustomerId is Guid owner && request.CustomerId != owner)
                    throw new PosException("balance_customer", "El crédito pertenece a otro cliente. Selecciona al titular antes de autorizar el pago.");
            }
        }
        foreach (var group in request.Payments.Where(payment => payment.Kind is TenderKind.GiftCard or TenderKind.StoreCredit).GroupBy(payment => payment.BalanceId))
            if (group.Sum(payment => payment.AppliedMinor) > Find<BalanceRecord>(data, "balance", group.Key!.Value).BalanceMinor)
                throw new PosException("balance", "El total aplicado supera el saldo disponible.");
    }

    private IntegratedPaymentRecord SavePaymentProviderResult(Guid id, ProviderResult response)
    {
        ValidateProviderResult(response, false);
        return store.Write(data =>
        {
            var current = Find<IntegratedPaymentRecord>(data, "integrated-payment", id);
            if (current.SaleId is not null || current.CompensationId is not null || current.State == ExternalState.Compensated ||
                current.ProviderApproved && response.State != ExternalState.Approved) return current;
            if (current.ProviderApproved && current.Reference != response.Reference) throw new PosException("provider_protocol", "La referencia aprobada cambió. Requiere revisión del proveedor.");
            var next = current with { State = response.State, ProviderApproved = response.State == ExternalState.Approved,
                Reference = response.Reference, LastError = response.Code, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("integrated-payment", id, next); SavePaymentExternal(data, next);
            data.AddAudit(Event(current.UserId, data.GetProfile(), "pago.integrado.resultado", response.State.ToString(), id.ToString()));
            return next;
        });
    }

    private IntegratedPaymentRecord PaymentUncertain(Guid id, string reason) => store.Write(data =>
    {
        var current = Find<IntegratedPaymentRecord>(data, "integrated-payment", id);
        if (current.SaleId is not null || current.State == ExternalState.Compensated) return current;
        var next = current with { State = ExternalState.Reconcile, LastError = reason, UpdatedUtc = _clock.GetUtcNow() };
        data.SaveState("integrated-payment", id, next); SavePaymentExternal(data, next);
        data.AddAudit(Event(current.UserId, data.GetProfile(), "pago.integrado.conciliacion", "Respuesta o aplicación local pendiente de revisión", id.ToString()));
        return next;
    });

    private IntegratedPaymentRecord SaveCompensationResult(Guid compensationId, ProviderResult response)
    {
        ValidateProviderResult(response, true);
        return store.Write(data =>
        {
            var compensation = Find<PaymentCompensationRecord>(data, "payment-compensation", compensationId);
            var payment = Find<IntegratedPaymentRecord>(data, "integrated-payment", compensation.PaymentId);
            if (payment.State == ExternalState.Compensated) return payment;
            if (payment.SaleId is not null) throw new PosException("payment_applied", "El pago ya se aplicó a una venta; requiere devolución comercial.");
            data.SaveState("payment-compensation", compensationId, compensation with { State = response.State,
                Reference = response.Reference, LastError = response.Code, UpdatedUtc = _clock.GetUtcNow() });
            var next = payment with { State = response.State == ExternalState.Compensated ? ExternalState.Compensated : ExternalState.Reconcile,
                LastError = response.Code, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("integrated-payment", payment.Id, next); SavePaymentExternal(data, next);
            data.AddAudit(Event(compensation.UserId, data.GetProfile(), "pago.integrado.reversion.resultado", response.State.ToString(), compensationId.ToString()));
            return next;
        });
    }

    private ExternalOperation SaveFiscalResult(Guid saleId, Guid providerOperationId, ProviderResult response)
    {
        ValidateProviderResult(response, false);
        return store.Write(data =>
        {
            var current = Find<ExternalOperation>(data, "external", saleId);
            var dispatch = Find<FiscalDispatchRecord>(data, "fiscal-dispatch", saleId);
            if (dispatch.ProviderOperationId != providerOperationId || current.State == ExternalState.Approved ||
                current.State == ExternalState.Rejected && response.State is ExternalState.Pending or ExternalState.Initiated) return current;
            var next = current with { State = response.State, Reference = response.Reference, LastError = response.Code, UpdatedUtc = _clock.GetUtcNow() };
            data.SaveState("external", saleId, next);
            var sale = Find<SaleRecord>(data, "sale", saleId);
            data.AddAudit(Event(sale.UserId, data.GetProfile(), "fiscal.resultado", response.State.ToString(), saleId.ToString()));
            return next;
        });
    }
    private ExternalOperation SaveFiscalUncertain(Guid saleId, Guid providerOperationId) => store.Write(data =>
    {
        var current = Find<ExternalOperation>(data, "external", saleId); var dispatch = Find<FiscalDispatchRecord>(data, "fiscal-dispatch", saleId);
        if (dispatch.ProviderOperationId != providerOperationId || current.State is ExternalState.Approved or ExternalState.Rejected) return current;
        var next = current with { State = ExternalState.Reconcile, LastError = "Respuesta fiscal no confirmada. Consulta la misma clave antes de reenviar.", UpdatedUtc = _clock.GetUtcNow() };
        data.SaveState("external", saleId, next); return next;
    });

    private static FiscalProviderRequest FiscalSnapshot(IPosData data, SaleRecord sale, FiscalDispatchRecord dispatch) =>
        new(dispatch.ProviderOperationId, sale.Id, sale.Number, dispatch.Revision, data.GetProfile()!.CountryCode,
            sale.Currency, sale.CurrencyScale, sale.OccurredUtc, dispatch.BillingReference,
            sale.Lines.Select(line => new FiscalLineSnapshot(line.Sku, line.Description, line.Quantity, line.UnitPriceMinor,
                line.DiscountMinor, line.NetMinor, line.TaxMinor, line.TotalMinor, line.TaxProfile, line.TaxBasisPoints)).ToArray(),
            sale.NetMinor, sale.TaxMinor, sale.TotalMinor);

    private static void SavePaymentExternal(IPosData data, IntegratedPaymentRecord payment) => data.SaveState("external", payment.Id,
        new ExternalOperation(payment.Id, payment.SaleId ?? payment.SaleOperationId, "payment", payment.Provider, payment.AmountMinor,
            payment.State, payment.Reference, payment.Attempts, payment.LastError, payment.UpdatedUtc));
    private static string IntegrationFingerprint(object request) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
    private IIntegratedPaymentProvider IntegratedProvider() => integratedPayments ?? throw new PosException("integrated_missing", "No hay proveedor integrado configurado. Puedes usar el comprobante manual de terminal.");
    private IFiscalProvider FiscalProvider() => fiscalProvider ?? throw new PosException("fiscal_missing", "No hay proveedor fiscal configurado; el ticket interno no es una factura fiscal.");
    private static void CheckProvider(IPosData data, string name, bool simulation)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Any(char.IsControl)) throw new PosException("provider_profile", "El nombre del proveedor no es válido.");
        if (simulation && data.GetProfile() is not { IsDemo: true }) throw new PosException("simulation_disabled", "Los proveedores simulados solo funcionan cuando la instalación está configurada como demostración.");
    }
    private static void CheckPaymentProvider(IPosData data, IIntegratedPaymentProvider provider, IntegratedPaymentRecord payment)
    {
        CheckProvider(data, provider.Name, provider.IsSimulation);
        if (payment.Provider != provider.Name) throw new PosException("provider_mismatch", "Restaura el proveedor original para consultar, aplicar o revertir este pago.");
    }
    private static void PaymentOwner(IPosData data, UserAccount actor, IntegratedPaymentRecord payment, bool allowManager)
    {
        var profile = data.GetProfile()!;
        if (payment.BranchId != profile.BranchId) throw new PosException("payment_owner", "El pago pertenece a otra sucursal. Usa su terminal autorizada para conciliarlo.");
        if (allowManager && data.HasPermission(actor.Role, Permissions.IntegrationsManage)) return;
        if (payment.UserId != actor.Id || payment.BranchId != profile.BranchId || payment.RegisterId != profile.RegisterId || payment.TerminalId != profile.TerminalId)
            throw new PosException("payment_owner", "El pago pertenece a otro operador, caja o terminal. Un administrador debe conciliarlo.");
    }
    private static void FiscalBranch(IPosData data, SaleRecord sale)
    {
        if (sale.BranchId != data.GetProfile()!.BranchId) throw new PosException("forbidden", "El documento fiscal pertenece a otra sucursal.");
    }
    private static bool ProviderFailure(Exception exception) => exception is IOException or TimeoutException or OperationCanceledException or PosException or System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException;
    private static void ValidateProviderResult(ProviderResult result, bool reversal)
    {
        if (result is null || !Enum.IsDefined(result.State) ||
            result.State is not (ExternalState.Approved or ExternalState.Pending or ExternalState.Rejected or ExternalState.Compensated or ExternalState.Reconcile) ||
            !reversal && result.State == ExternalState.Compensated || reversal && result.State == ExternalState.Approved ||
            result.Reference is null || result.Reference.Length > 120 || result.Reference.Length > 0 && !Regex.IsMatch(result.Reference, @"\A[A-Za-z0-9._:/-]+\z") ||
            result.Code is null || result.Code.Length > 80 || result.Code.Length > 0 && !Regex.IsMatch(result.Code, @"\A[A-Za-z0-9._-]+\z") ||
            result.State is ExternalState.Approved or ExternalState.Compensated && result.Reference.Length == 0 ||
            Regex.IsMatch(result.Reference, @"[0-9]{13,19}"))
            throw new PosException("provider_protocol", "La respuesta del proveedor contiene un estado o referencia no permitido; requiere conciliación.");
    }
}
