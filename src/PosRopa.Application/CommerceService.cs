using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    private T Mutate<T>(string permission, string kind, Guid operationId, object request,
        Func<IPosData, UserAccount, T> change, string? additionalPermission = null) where T : class
    {
        if (operationId == Guid.Empty) throw new PosException("operation_required", "La operación necesita un identificador estable.");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, permission);
            if (additionalPermission is not null) Require(data, additionalPermission);
            if (data.GetInventoryOperation(operationId) is not null)
                throw new PosException("operation_conflict", "Ese identificador ya pertenece a una operación de inventario. Conserva un identificador distinto para cada solicitud.");
            if (kind != "venta.integrada.confirmada" && data.ListState<IntegratedPaymentRecord>("integrated-payment").Any(payment => payment.SaleOperationId == operationId))
                throw new PosException("payment_sale_conflict", "Ese identificador está reservado para una venta con pago integrado. Consulta o compensa su autorización antes de otra operación.");
            var previous = data.GetOperation(operationId);
            T result;
            if (previous is not null)
            {
                if (previous.UserId != actor.Id || previous.Kind != kind || previous.Fingerprint != hash)
                    throw new PosException("operation_conflict", "Ese identificador ya pertenece a otra petición. Consulta el resultado original.");
                if (data.GetOperationBranch(operationId) != data.GetProfile()!.BranchId)
                    throw new PosException("forbidden", "La operación original pertenece a otra sucursal.");
                result = JsonSerializer.Deserialize<T>(previous.ResultJson) ?? throw new InvalidDataException("Resultado inválido.");
            }
            else
            {
                try { result = change(data, actor); }
                catch (OverflowException) { throw new PosException("amount_range", "El importe o la cantidad supera el rango admitido. Reduce la operación."); }
                data.AddOperation(new(operationId, actor.Id, kind, hash, JsonSerializer.Serialize(result), _clock.GetUtcNow()));
                data.AddAudit(Event(actor.Id, data.GetProfile(), kind, "Operación confirmada", operationId.ToString()) with { OperationId = operationId });
            }
            return ProtectResult(data, actor, result);
        });
    }

    private static T ProtectResult<T>(IPosData data, UserAccount actor, T result) where T : class
    {
        if (data.HasPermission(actor.Role, Permissions.CostsRead)) return result;
        return result switch
        {
            SaleRecord sale => (T)(object)(sale with { Lines = sale.Lines.Select(line => line with { UnitCostMicros = 0 }).ToArray() }),
            ReturnRecord refund => (T)(object)(refund with { Lines = refund.Lines.Select(line => line with { UnitCostMicros = 0 }).ToArray() }),
            LayawayRecord layaway => (T)(object)(layaway with { PriceSnapshot = layaway.PriceSnapshot?.Select(line => line with { UnitCostMicros = 0 }).ToArray() }),
            _ => result
        };
    }
    private static T Find<T>(IPosData data, string kind, Guid id) where T : class =>
        data.GetState<T>(kind, id) ?? throw new PosException("not_found", "No se encontró el documento solicitado.");
    private static CommercePolicy Policy(IPosData data) => data.GetState<CommercePolicy>("policy", Guid.Empty) ?? new();
    private static void Positive(long amount) { if (amount <= 0) throw new PosException("amount", "El importe debe ser mayor que cero."); }
    private static void Quantity(int amount) { if (amount is < 1 or > 1000000) throw new PosException("quantity", "La cantidad debe estar entre 1 y 1000000."); }

    public void SaveCommercePolicy(CommercePolicy policy, IReadOnlyList<TaxRule> taxes) => SaveCommercePolicyCore(policy, taxes, false);

    /// <summary>Guarda política general e impuestos preservando los parámetros de fidelización vigentes en la misma transacción.</summary>
    public void SaveGeneralCommercePolicy(CommercePolicy policy, IReadOnlyList<TaxRule> taxes) => SaveCommercePolicyCore(policy, taxes, true);

    private void SaveCommercePolicyCore(CommercePolicy policy, IReadOnlyList<TaxRule> taxes, bool preserveLoyalty)
    {
        if (policy is null || taxes is null || taxes.Count > 100 || policy.ReturnDays is < 0 or > 3650 || policy.MaximumDiscountBasisPoints is < 0 or > 10000 || policy.CloseDifferenceLimitMinor < 0 ||
            policy.LoyaltySpendMinorPerPoint is <= 0 || policy.LoyaltyCreditMinorPerPoint is <= 0 or > long.MaxValue / 1_000_000 ||
            taxes.Any(tax => tax is null || string.IsNullOrWhiteSpace(tax.Profile) || tax.Profile.Length > 80 || tax.BasisPoints is < 0 or > 10000 || !Enum.IsDefined(tax.Mode)) || taxes.Select(tax => tax.Profile).Distinct(StringComparer.Ordinal).Count() != taxes.Count)
            throw new PosException("validation", "Revisa los límites e impuestos de la política.");
        lock (_gate) store.Write(data =>
        {
            var actor = Require(data, Permissions.SettingsManage);
            if (preserveLoyalty)
            {
                var current = Policy(data);
                policy = policy with { LoyaltyEnabled = current.LoyaltyEnabled, LoyaltySpendMinorPerPoint = current.LoyaltySpendMinorPerPoint, LoyaltyCreditMinorPerPoint = current.LoyaltyCreditMinorPerPoint };
            }
            data.SaveState("policy", Guid.Empty, policy);
            data.SetSetting("commerce.taxes", JsonSerializer.Serialize(taxes));
            data.AddAudit(Event(actor.Id, data.GetProfile(), "politica.guardada", "Política comercial e impuestos actualizados", null));
            return true;
        });
    }

    public void SavePricePeriod(PricePeriod period)
    {
        if (period.PriceMinor < 0 || period.ToUtc <= period.FromUtc) throw new PosException("validation", "Precio o período inválido.");
        lock (_gate) store.Write(data =>
        {
            var actor = Require(data, Permissions.CatalogManage);
            if (!data.GetCatalog().Any(item => item.Variant.Id == period.VariantId)) throw new PosException("not_found", "Variante desconocida.");
            if (data.ListState<PricePeriod>("price").Any(other => other.Id != period.Id && other.VariantId == period.VariantId && other.FromUtc < period.ToUtc && period.FromUtc < other.ToUtc))
                throw new PosException("price_overlap", "Ya existe un precio con fechas superpuestas.");
            data.SaveState("price", period.Id, period);
            data.AddAudit(Event(actor.Id, data.GetProfile(), "precio.programado", "Precio con vigencia UTC guardado", period.Id.ToString()));
            return true;
        });
    }
    public void SavePromotion(PromotionRule promotion)
    {
        Quantity(promotion.MinimumQuantity);
        if (promotion.DiscountBasisPoints is < 0 or > 10000 || promotion.ToUtc <= promotion.FromUtc || promotion.FixedDiscountMinor < 0 ||
            promotion.DiscountBasisPoints > 0 && promotion.FixedDiscountMinor > 0 || promotion.MaximumDiscountMinor is < 0 || promotion.MaximumApplications is < 1 or > 1000 ||
            promotion.Combo is { } parts && (parts.Count is < 2 or > 50 || parts.Any(part => part is null || part.Quantity is < 1 or > 1000000) || parts.Select(part => part.VariantId).Distinct().Count() != parts.Count))
            throw new PosException("validation", "Promoción inválida: revisa fechas, importe o porcentaje, combo y límites.");
        lock (_gate) store.Write(data =>
        {
            var actor = Require(data, Permissions.Discount);
            if (promotion.Combo?.Any(part => !data.GetCatalog().Any(item => item.Variant.Id == part.VariantId && item.Variant.Active && item.Product.Active)) == true)
                throw new PosException("promotion_variant", "El combo contiene una variante desconocida o archivada.");
            data.SaveState("promotion", promotion.Id, promotion with { Name = Required(promotion.Name, "nombre", 80) });
            data.AddAudit(Event(actor.Id, data.GetProfile(), "promocion.guardada", promotion.Name, promotion.Id.ToString())); return true;
        });
    }

    /// <summary>Cotiza con precios vigentes; no reserva stock. La confirmación repite el cálculo dentro de la transacción.</summary>
    public SaleQuote QuoteSale(SaleRequest request)
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell); var quote = Quote(data, actor, request);
            return data.HasPermission(actor.Role, Permissions.CostsRead) ? quote : quote with { Lines = quote.Lines.Select(line => line with { UnitCostMicros = 0 }).ToArray() };
        });
    }
    private SaleQuote Quote(IPosData data, UserAccount actor, SaleRequest request)
    {
        try { return QuoteCore(data, actor, request); }
        catch (OverflowException) { throw new PosException("amount_range", "Los importes del carrito superan el rango admitido."); }
    }
    private SaleQuote QuoteCore(IPosData data, UserAccount actor, SaleRequest request)
    {
        if (request is null || request.Lines is null || request.Payments is null || request.Lines.Any(line => line is null) || request.Payments.Any(payment => payment is null)) throw new PosException("cart", "Faltan las líneas o los pagos del carrito.");
        if (request.Lines.Count is < 1 or > 500 || request.Lines.Select(line => line.VariantId).Distinct().Count() != request.Lines.Count)
            throw new PosException("cart", "Agrega entre 1 y 500 variantes distintas al carrito.");
        foreach (var line in request.Lines) Quantity(line.Quantity);
        if (request.GlobalDiscountMinor < 0 || request.GlobalDiscountBasisPoints is < 0 or > 10000 || request.GlobalDiscountMinor > 0 && request.GlobalDiscountBasisPoints > 0)
            throw new PosException("discount", "Elige un descuento global fijo o porcentual válido.");
        var profile = data.GetProfile()!;
        var now = _clock.GetUtcNow();
        var taxes = JsonSerializer.Deserialize<TaxRule[]>(data.GetSetting("commerce.taxes") ?? "[]")!;
        var periods = data.ListState<PricePeriod>("price");
        var promotions = data.ListState<PromotionRule>("promotion");
        var catalog = data.GetCatalog();
        LayawayRecord? layaway = null;
        if (request.LayawayId is Guid layawayId)
        {
            layaway = Find<LayawayRecord>(data, "layaway", layawayId);
            if (layaway.Status != LayawayStatus.Reserved || layaway.ExpiresUtc <= now || layaway.LocationId != request.LocationId || request.CustomerId != layaway.CustomerId ||
                layaway.Lines.Count != request.Lines.Count || layaway.Lines.Any(line => !request.Lines.Any(item => item.VariantId == line.VariantId && item.Quantity == line.Quantity)) ||
                request.GlobalDiscountMinor != 0 || request.GlobalDiscountBasisPoints != 0 || request.Lines.Any(line => line.DiscountMinor != 0 || line.DiscountBasisPoints != 0))
                throw new PosException("layaway_state", "El apartado cambió o venció. Revisa sus cantidades, cliente y condiciones originales.");
            if (layaway.PriceSnapshot is { } frozen)
            {
                var snapshot = frozen.Select(line => line with { Id = Guid.NewGuid(), UnitCostMicros = data.GetAverageCostMicros(line.VariantId, profile.BranchId) }).ToArray();
                return new(snapshot, snapshot.Sum(line => line.TotalMinor), snapshot.Sum(line => line.DiscountMinor), snapshot.Sum(line => line.TaxMinor));
            }
        }
        var lines = new List<SaleLine>(); long manualDiscountTotal = 0;
        var automatic = layaway is null ? CalculatePromotions(request, catalog, periods, promotions, now) : new Dictionary<Guid, (long Amount, string Name)>();
        DiscountGrant? grant = null;
        UserAccount? approver = null;
        if (request.DiscountApproval is { } approval)
        {
            lock (_gate)
            {
                if (!_discountAuthorizations.TryGetValue(approval.AuthorizationId, out grant) || grant.ExpiresUtc <= now ||
                    grant.ConsumedBySaleOperationId is Guid consumed && consumed != request.OperationId ||
                    grant.ApproverUserId != approval.ApproverUserId || !string.Equals(grant.Reason, approval.Reason, StringComparison.Ordinal))
                    throw new PosException("discount_approval", "La autorización de descuento venció o no corresponde a esta solicitud.");
            }
            approver = data.GetUser(grant.ApproverUserId);
            if (approver is null || !approver.Active || approver.SecurityStamp != grant.SecurityStamp ||
                (approver.LockoutUntilUtc is { } lockedUntil && lockedUntil > now) ||
                !data.CanUseTerminal(approver.Id) || !data.HasPermission(approver.Role, Permissions.Discount))
                throw new PosException("discount_approval", "El supervisor autorizador ya no está vigente en esta terminal.");
        }
        var hasApprovedOverride = grant is not null && approver is not null;
        foreach (var input in request.Lines)
        {
            Quantity(input.Quantity);
            var item = catalog.SingleOrDefault(entry => entry.Variant.Id == input.VariantId && entry.Variant.Active && entry.Product.Active)
                ?? throw new PosException("unavailable", "Una variante del carrito está archivada o ya no existe.");
            if (input.DiscountMinor < 0 || input.DiscountBasisPoints is < 0 or > 10000 || input.DiscountMinor > 0 && input.DiscountBasisPoints > 0)
                throw new PosException("discount", "Descuento de línea inválido.");
            var price = layaway?.Lines.Single(line => line.VariantId == input.VariantId).UnitPriceMinor ??
                periods.SingleOrDefault(period => period.VariantId == input.VariantId && period.FromUtc <= now && now < period.ToUtc)?.PriceMinor ?? item.Variant.PriceMinor;
            var subtotal = checked(price * input.Quantity);
            var promotion = automatic.GetValueOrDefault(input.VariantId);
            var promo = promotion.Amount;
            var manual = checked(input.DiscountMinor + MoneyMath.Round((decimal)(subtotal - promo) * input.DiscountBasisPoints / 10000m));
            manualDiscountTotal = checked(manualDiscountTotal + manual);
            if (manual > 0 && !hasApprovedOverride && !data.HasPermission(actor.Role, Permissions.Discount)) throw new PosException("permission_denied", "Un supervisor debe aplicar el descuento.");
            if (manual > (decimal)subtotal * Policy(data).MaximumDiscountBasisPoints / 10000m && !hasApprovedOverride) throw new PosException("discount_limit", "El descuento supera el límite configurado. Ajusta la política con autorización.");
            var remaining = subtotal - promo - manual;
            if (remaining < 0) throw new PosException("discount", "El descuento supera el precio.");
            var tax = taxes.SingleOrDefault(rule => rule.Profile == item.Variant.TaxProfile);
            if (tax is null && item.Variant.TaxProfile != "demo-sin-impuesto") throw new PosException("tax_profile", "Configura el perfil de impuesto de la variante antes de venderla.");
            lines.Add(new(Guid.NewGuid(), input.VariantId, item.Variant.Sku, $"{item.Product.Name} · {item.Variant.Size} · {item.Variant.Color}", item.Product.Category,
                input.Quantity, price, promo + manual, remaining, 0, remaining, data.GetAverageCostMicros(input.VariantId, profile.BranchId),
                item.Variant.TaxProfile, tax?.Mode ?? TaxMode.Exempt, tax?.BasisPoints ?? 0, promotion.Name ?? "", item.Variant.Size, item.Variant.Color));
        }
        var global = checked(request.GlobalDiscountMinor + MoneyMath.Round((decimal)lines.Sum(line => line.TotalMinor) * request.GlobalDiscountBasisPoints / 10000m));
        if (global > 0 && !hasApprovedOverride && !data.HasPermission(actor.Role, Permissions.Discount)) throw new PosException("permission_denied", "Un supervisor debe aplicar el descuento global.");
        if (global > (decimal)lines.Sum(line => line.TotalMinor) * Policy(data).MaximumDiscountBasisPoints / 10000m && !hasApprovedOverride) throw new PosException("discount_limit", "El descuento global supera el límite configurado.");
        var allocations = MoneyMath.Allocate(global, lines.Select(line => line.TotalMinor).ToArray());
        var originalSum = lines.Sum(line => checked(line.UnitPriceMinor * line.Quantity));
        if (manualDiscountTotal + global > (decimal)originalSum * Policy(data).MaximumDiscountBasisPoints / 10000m && !hasApprovedOverride)
            throw new PosException("discount_limit", "Los descuentos combinados superan el límite configurado.");
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index]; var sticker = line.TotalMinor - allocations[index];
            var tax = line.TaxMode switch
            {
                TaxMode.Included => sticker - MoneyMath.Round((decimal)sticker * 10000m / (10000m + line.TaxBasisPoints)),
                TaxMode.Added => MoneyMath.Round((decimal)sticker * line.TaxBasisPoints / 10000m),
                _ => 0
            };
            var net = line.TaxMode == TaxMode.Included ? sticker - tax : sticker;
            lines[index] = line with { DiscountMinor = line.DiscountMinor + allocations[index], NetMinor = net, TaxMinor = tax, TotalMinor = checked(net + tax) };
        }
        return new(lines, lines.Sum(line => line.TotalMinor), lines.Sum(line => line.DiscountMinor), lines.Sum(line => line.TaxMinor));
    }

    private static Dictionary<Guid, (long Amount, string Name)> CalculatePromotions(SaleRequest request,
        IReadOnlyList<CatalogEntry> catalog, IReadOnlyList<PricePeriod> periods, IReadOnlyList<PromotionRule> promotions, DateTimeOffset now
    )
    {
        var active = catalog.Where(item => item.Product.Active && item.Variant.Active).ToDictionary(item => item.Variant.Id);
        var prices = request.Lines.ToDictionary(line => line.VariantId, line => periods.SingleOrDefault(period => period.VariantId == line.VariantId && period.FromUtc <= now && now < period.ToUtc)?.PriceMinor ?? active.GetValueOrDefault(line.VariantId)?.Variant.PriceMinor ?? 0);
        var original = request.Lines.Select(line => checked(prices[line.VariantId] * line.Quantity)).ToArray();
        var discounts = new long[request.Lines.Count]; var names = new string[request.Lines.Count]; var blocked = new bool[request.Lines.Count];
        var used = new bool[request.Lines.Count];
        foreach (var rule in promotions.Where(rule => rule.Active && rule.FromUtc <= now && now < rule.ToUtc).OrderByDescending(rule => rule.Priority).ThenBy(rule => rule.Id))
        {
            var eligible = new int[request.Lines.Count]; var applications = 1;
            if (rule.Combo is { Count: > 0 } parts)
            {
                applications = rule.MaximumApplications;
                foreach (var part in parts)
                {
                    var index = Enumerable.Range(0, request.Lines.Count).FirstOrDefault(index => request.Lines[index].VariantId == part.VariantId, -1);
                    if (index < 0 || blocked[index] || used[index] && !rule.Stackable) { applications = 0; break; }
                    applications = Math.Min(applications, request.Lines[index].Quantity / part.Quantity);
                }
                if (applications == 0) continue;
                foreach (var part in parts) eligible[Enumerable.Range(0, request.Lines.Count).Single(index => request.Lines[index].VariantId == part.VariantId)] = checked(part.Quantity * applications);
            }
            else
            {
                for (var index = 0; index < request.Lines.Count; index++)
                    if (!blocked[index] && (!used[index] || rule.Stackable) && active.TryGetValue(request.Lines[index].VariantId, out var item) && (rule.Category.Length == 0 || rule.Category == item.Product.Category)) eligible[index] = request.Lines[index].Quantity;
                if (eligible.Sum() < rule.MinimumQuantity) continue;
            }
            var weights = Enumerable.Range(0, eligible.Length).Select(index => eligible[index] == 0 ? 0 :
                checked((long)decimal.Floor((decimal)(original[index] - discounts[index]) * eligible[index] / request.Lines[index].Quantity))).ToArray();
            var total = weights.Sum();
            var amount = rule.FixedDiscountMinor > 0 ? checked(rule.FixedDiscountMinor * applications) : MoneyMath.Round((decimal)total * rule.DiscountBasisPoints / 10000m);
            amount = Math.Min(total, Math.Min(amount, rule.MaximumDiscountMinor ?? long.MaxValue));
            var allocation = MoneyMath.Allocate(amount, weights);
            for (var index = 0; index < allocation.Length; index++)
            {
                if (allocation[index] == 0) continue;
                discounts[index] = checked(discounts[index] + allocation[index]); used[index] = true; blocked[index] = !rule.Stackable;
                names[index] = string.IsNullOrEmpty(names[index]) ? rule.Name : names[index] + " + " + rule.Name;
            }
        }
        return Enumerable.Range(0, request.Lines.Count).ToDictionary(index => request.Lines[index].VariantId, index => (discounts[index], names[index] ?? ""));
    }

    /// <summary>Autoriza con credenciales de supervisor un descuento sin guardar contraseñas.</summary>
    /// <param name="command">Usuario, contraseña y motivo del descuento.</param>
    /// <returns>Token temporal auditado ligado al supervisor y al motivo.</returns>
    public DiscountApproval AuthorizeSupervisorDiscount(DiscountAuthorizationCommand command)
    {
        if (command is null) throw new PosException("validation", "Faltan las credenciales de autorización.");
        var reason = Required(command.Reason, "motivo de descuento", 200);
        UserAccount actor;
        lock (_gate) actor = store.Read(data => Require(data, Permissions.Sell));
        var supervisor = Authenticate(command.Username, command.Password);
        lock (_gate)
        {
            store.Write(data =>
            {
                var currentActor = Require(data, Permissions.Sell);
                if (currentActor.Id != actor.Id) throw new PosException("session_expired", "La sesión cambió durante la autorización.");
                var fresh = data.GetUser(supervisor.Id) ?? throw new PosException("invalid_credentials", InvalidCredentials);
                if (!fresh.Active || fresh.SecurityStamp != supervisor.SecurityStamp || !data.CanUseTerminal(fresh.Id) || !data.HasPermission(fresh.Role, Permissions.Discount))
                    throw new PosException("permission_denied", "El usuario indicado no tiene permiso vigente para autorizar descuentos en esta terminal.");
                data.AddAudit(Event(currentActor.Id, data.GetProfile(), "descuento.credencial_autorizada", $"Autorizado por {fresh.DisplayName} ({fresh.Username}): {reason}", fresh.Id.ToString()));
                return true;
            });
            var now = _clock.GetUtcNow();
            foreach (var expired in _discountAuthorizations.Where(pair => pair.Value.ExpiresUtc <= now).Select(pair => pair.Key).ToArray())
                _discountAuthorizations.Remove(expired);
            var id = Guid.NewGuid();
            _discountAuthorizations[id] = new(supervisor.Id, supervisor.SecurityStamp, supervisor.DisplayName, reason, now.AddMinutes(30));
            return new(id, supervisor.Id, supervisor.DisplayName, reason);
        }
    }

    /// <summary>Confirma venta, pagos, inventario, saldos y caja en una transacción idempotente.</summary>
    /// <param name="request">OperationId durable, cantidades enteras e importes en unidades menores de la moneda configurada.</param>
    /// <returns>Ticket confirmado y su instantánea; los costos se ocultan cuando falta el permiso.</returns>
    /// <exception cref="PosException">Permiso, turno, stock, pago, impuesto, saldo o identificador reutilizado con contenido diferente.</exception>
    /// <remarks>Una respuesta perdida se recupera repitiendo OperationId y contenido. Impresión ocurre después.</remarks>
    /// <example>Con sesión y turno abiertos, conservar la misma solicitud permite consultar el resultado sin cobrar otra vez:
    /// <code>
    /// var confirmed = service.ConfirmSale(request);
    /// var recovered = service.ConfirmSale(request);
    /// // confirmed.Id y recovered.Id son iguales; no existe otro egreso de stock.
    /// </code></example>
    public SaleRecord ConfirmSale(SaleRequest request)
    {
        var sale = Mutate(Permissions.Sell, "venta.confirmada", request.OperationId, request, (data, actor) => ConfirmSaleCore(data, actor, request));
        if (request.DiscountApproval is { } approval)
            lock (_gate)
                if (_discountAuthorizations.TryGetValue(approval.AuthorizationId, out var grant) && grant.ConsumedBySaleOperationId is null)
                    _discountAuthorizations[approval.AuthorizationId] = grant with { ConsumedBySaleOperationId = request.OperationId };
        TryAutomaticSaleEffects(sale.Id); return sale;
    }

    private SaleRecord ConfirmSaleCore(IPosData data, UserAccount actor, SaleRequest request, bool integratedAuthorized = false)
    {
        EnsureTenderKindsEnabled(data, request.Payments.Select(payment => payment.Kind));
        if (!Policy(data).AllowFiscalPending)
            throw new PosException("fiscal_profile_required", "Este perfil exige emisión fiscal previa; configura un proveedor fiscal certificado antes de cobrar.");
        var shift = OpenShiftFor(data, actor);
        ReleaseExpiredLayaways(data, actor);
        var profile = data.GetProfile()!;
        if (!data.ListLocations().Any(location => location.Id == request.LocationId && location.BranchId == profile.BranchId)) throw new PosException("location", "Selecciona una ubicación de la sucursal.");
        if (request.CustomerId is Guid customerId && !Find<CustomerRecord>(data, "customer", customerId).Active) throw new PosException("customer", "El cliente está inactivo.");
        var quote = Quote(data, actor, request);
        if (request.Payments.Any(payment => payment.Kind == TenderKind.IntegratedCard) && !integratedAuthorized)
            throw new PosException("integrated_required", "Confirma este pago mediante el adaptador integrado y su autorización persistida.");
        var layaway = request.LayawayId is Guid id ? Find<LayawayRecord>(data, "layaway", id) : null;
        if (layaway is not null && quote.TotalMinor != layaway.TotalMinor) throw new PosException("layaway_price", "La política impositiva cambió. Revisa el apartado antes de entregarlo.");
        if (request.Payments.Count > 20 || request.Payments.Any(payment => !Enum.IsDefined(payment.Kind) || payment.AppliedMinor < 0 || payment.ReceivedMinor < 0)) throw new PosException("payment", "Los pagos contienen un importe inválido.");
        if (request.Payments.Any(payment => payment.AppliedMinor == 0 && payment.ReceivedMinor > 0)) throw new PosException("payment", "No registres dinero recibido en un medio sin importe aplicado.");
        if (request.Payments.Sum(payment => payment.AppliedMinor) != quote.TotalMinor - (layaway?.DepositedMinor ?? 0)) throw new PosException("payment_total", "La suma de los pagos aplicados debe ser igual al saldo de la venta.");
        var saleId = Guid.NewGuid(); var payments = new List<PaymentLine>();
        foreach (var input in request.Payments)
        {
            if (input.AppliedMinor == 0) continue;
            if (input.Kind == TenderKind.Deposit) throw new PosException("payment", "Los anticipos se aplican desde el apartado original.");
            var reference = PaymentReference(input.Reference, input.Kind);
            if (input.Kind is TenderKind.ManualCard or TenderKind.Transfer && reference.Length == 0) throw new PosException("payment_reference", "Registra la referencia del comprobante externo.");
            var received = input.Kind == TenderKind.Cash ? input.ReceivedMinor : input.AppliedMinor;
            if (received < input.AppliedMinor || input.Kind != TenderKind.Cash && input.ReceivedMinor != 0 && input.ReceivedMinor != input.AppliedMinor) throw new PosException("payment", "Revisa el importe recibido. Solo efectivo admite cambio.");
            if (input.Kind is TenderKind.GiftCard or TenderKind.StoreCredit)
            {
                var balance = input.BalanceId is Guid balanceId ? Find<BalanceRecord>(data, "balance", balanceId) : throw new PosException("balance", "Selecciona el saldo que se va a utilizar.");
                if (balance.Kind != input.Kind || !balance.Active || balance.BalanceMinor < input.AppliedMinor) throw new PosException("balance", "El saldo no es suficiente o está inactivo.");
                if (balance.Kind == TenderKind.StoreCredit && balance.CustomerId is Guid owner && request.CustomerId != owner)
                    throw new PosException("balance_customer", "El crédito pertenece a otro cliente. Selecciona al titular del saldo.");
                ChangeBalance(data, actor, balance, -input.AppliedMinor, request.OperationId, saleId, "Aplicación en venta");
            }
            payments.Add(new(input.Kind, input.AppliedMinor, received, received - input.AppliedMinor, reference, input.BalanceId));
            AddCash(data, actor, shift, request.OperationId, saleId, input.Kind, input.AppliedMinor, "venta", "Cobro de venta", reference);
        }
        if (layaway is not null && layaway.DepositedMinor > 0) payments.Add(new(TenderKind.Deposit, layaway.DepositedMinor, 0, 0, layaway.Id.ToString()));
        var approvalRecord = request.DiscountApproval is { } app
            ? new DiscountApproval(app.AuthorizationId, app.ApproverUserId, data.GetUser(app.ApproverUserId)?.DisplayName ?? app.ApproverName, app.Reason)
            : null;
        var sale = new SaleRecord(saleId, request.OperationId, $"V-{data.NextNumber("sale", profile.BranchId):00000000}", _clock.GetUtcNow(), shift.BusinessDate,
            actor.Id, profile.BranchId, profile.RegisterId, profile.TerminalId, shift.Id, request.LocationId, request.CustomerId,
            profile.CurrencyCode, profile.CurrencyScale, quote.Lines, payments, quote.TotalMinor, request.LayawayId, request.ExchangeId,
            profile.StoreName, profile.BranchName, profile.RegisterName, actor.DisplayName, profile.TimeZoneId, approvalRecord);
        foreach (var line in sale.Lines)
            data.ApplyStockMovement(new(Guid.NewGuid(), request.OperationId, line.VariantId, request.LocationId, InventoryCondition.Salable,
                -line.Quantity, layaway is null ? 0 : -line.Quantity, 0, line.UnitCostMicros, false, "venta", "Salida por venta", sale.Id.ToString(), _clock.GetUtcNow(), actor.Id, profile.BranchId));
        data.SaveState("sale", sale.Id, sale, true);
        if (approvalRecord is not null)
            data.AddAudit(Event(actor.Id, profile, "descuento.autorizado",
                $"Descuento solicitado por {actor.DisplayName} ({actor.Username}) y autorizado por {approvalRecord.ApproverName}: {approvalRecord.Reason}", sale.Id.ToString()) with { OperationId = request.OperationId });
        if (layaway is not null) data.SaveState("layaway", layaway.Id, layaway with { Status = LayawayStatus.Completed, SaleId = sale.Id });
        if (request.CustomerId is Guid customer)
        {
            var loyalty = EffectiveLoyaltyPolicy(data);
            var points = loyalty.Enabled ? checked((int)Math.Min(int.MaxValue, sale.TotalMinor / loyalty.SpendMinorPerPoint)) : 0;
            data.SaveState("loyalty", sale.Id, new LoyaltyEntry(Guid.NewGuid(), customer, sale.Id, points, _clock.GetUtcNow(), loyalty.Enabled ? "Puntos por venta" : "Programa de fidelización desactivado"), true);
        }
        data.SaveState("print", sale.Id, new PrintJob(sale.Id, sale.Id, actor.Id, _clock.GetUtcNow(), false, "Original", Policy(data).AutoPrintTickets ? "Ready" : "Available", 0, ""), true);
        if (Policy(data).AutoOpenDrawerOnCash && payments.Any(payment => payment.Kind == TenderKind.Cash && payment.AppliedMinor > 0))
        {
            var drawerId = RelatedOperationId(sale.Id, "drawer");
            data.SaveState("external", drawerId, new ExternalOperation(drawerId, sale.Id, "drawer-auto", "hardware", 0, ExternalState.Initiated, "", 0, "Venta en efectivo", _clock.GetUtcNow()), true);
        }
        data.SaveState("external", sale.Id, new ExternalOperation(sale.Id, sale.Id, "fiscal", "simulado", sale.TotalMinor, ExternalState.Pending, "", 0, "", _clock.GetUtcNow()), true);
        return sale;
    }

    public IReadOnlyList<SaleRecord> ListSales()
    {
        lock (_gate) return store.Read(data => { var actor = Require(data, Permissions.Sell); return data.ListState<SaleRecord>("sale").Where(sale => sale.BranchId == data.GetProfile()!.BranchId).OrderByDescending(sale => sale.OccurredUtc).Select(sale => ProtectResult(data, actor, sale)).ToArray(); });
    }
    public SaleRecord GetSale(Guid saleId)
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell); var sale = Find<SaleRecord>(data, "sale", saleId);
            if (sale.BranchId != data.GetProfile()!.BranchId) throw new PosException("forbidden", "El ticket pertenece a otra sucursal.");
            return ProtectResult(data, actor, sale);
        });
    }
    public SaleRecord? FindSaleByNumber(string number) => ListSales().SingleOrDefault(sale => sale.Number.Equals(number.Trim(), StringComparison.OrdinalIgnoreCase) || sale.Id.ToString().Equals(number.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Lista las devoluciones registradas en la sucursal del perfil actual.</summary>
    /// <returns>Devoluciones ordenadas de la más reciente a la más antigua sin costos si falta permiso.</returns>
    public IReadOnlyList<ReturnRecord> ListReturns()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell);
            var branchId = data.GetProfile()!.BranchId;
            var sales = data.ListState<SaleRecord>("sale").ToDictionary(item => item.Id, item => item.BranchId);
            return data.ListState<ReturnRecord>("return")
                .Where(item => sales.TryGetValue(item.SaleId, out var saleBranch) && saleBranch == branchId)
                .OrderByDescending(item => item.OccurredUtc)
                .Select(item => ProtectResult(data, actor, item))
                .ToArray();
        });
    }

    /// <summary>Consulta los movimientos financieros de un turno autorizado de esta caja.</summary>
    /// <param name="shiftId">Identificador del turno.</param>
    /// <returns>Movimientos con operador y documento enlazado ordenados del más reciente al más antiguo.</returns>
    public IReadOnlyList<ShiftCashEntryView> GetShiftCashEntries(Guid shiftId)
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.CashClose);
            var shift = Find<ShiftRecord>(data, "shift", shiftId);
            if (shift.RegisterId != data.GetProfile()!.RegisterId || (shift.UserId != actor.Id && !data.HasPermission(actor.Role, Permissions.CashMove)))
                throw new PosException("forbidden", "El turno pertenece a otra caja o a otro operador sin permiso de supervisión.");
            var sales = data.ListState<SaleRecord>("sale").ToDictionary(item => item.Id, item => item.Number);
            var returns = data.ListState<ReturnRecord>("return").ToDictionary(item => item.Id, item => item.Number);
            var layaways = data.ListState<LayawayRecord>("layaway").ToDictionary(item => item.Id, item => "A-" + item.Id.ToString("N")[..8]);
            var balances = data.ListState<BalanceRecord>("balance").ToDictionary(item => item.Id, item => item.Code);
            return data.ListState<CashEntry>("cash")
                .Where(entry => entry.ShiftId == shift.Id)
                .OrderByDescending(entry => entry.OccurredUtc).ThenByDescending(entry => entry.Id)
                .Select(entry =>
                {
                    var doc = sales.GetValueOrDefault(entry.DocumentId)
                        ?? returns.GetValueOrDefault(entry.DocumentId)
                        ?? layaways.GetValueOrDefault(entry.DocumentId)
                        ?? balances.GetValueOrDefault(entry.DocumentId)
                        ?? entry.Reference;
                    var operatorName = data.GetUser(entry.UserId)?.DisplayName ?? entry.UserId.ToString();
                    return new ShiftCashEntryView(entry, operatorName, doc);
                }).ToArray();
        });
    }

    public ShiftRecord OpenShift(Guid operationId, long openingMinor) => Mutate(Permissions.Sell, "caja.abierta", operationId, new { operationId, openingMinor }, (data, actor) =>
    {
        if (openingMinor < 0) throw new PosException("amount", "El fondo no puede ser negativo.");
        var profile = data.GetProfile()!;
        if (data.ListState<ShiftRecord>("shift").Any(shift => shift.RegisterId == profile.RegisterId && shift.ClosedUtc is null)) throw new PosException("shift_open", "La caja ya tiene un turno abierto. Continúa ese turno.");
        var now = _clock.GetUtcNow(); var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZoneId)).DateTime);
        var shift = new ShiftRecord(Guid.NewGuid(), operationId, profile.RegisterId, profile.TerminalId, actor.Id, date, now, openingMinor, null, null, null, "");
        data.SaveState("shift", shift.Id, shift, true); return shift;
    });
    private static ShiftRecord OpenShiftFor(IPosData data, UserAccount actor)
    {
        var profile = data.GetProfile()!;
        var shift = data.ListState<ShiftRecord>("shift").SingleOrDefault(item => item.RegisterId == profile.RegisterId && item.ClosedUtc is null)
            ?? throw new PosException("shift_required", "Abre el turno de caja antes de cobrar o reembolsar.");
        if (shift.UserId != actor.Id || shift.TerminalId != profile.TerminalId) throw new PosException("shift_operator", "El turno pertenece a otro operador o terminal. Cierra o recupera su sesión.");
        return shift;
    }
    private void AddCash(IPosData data, UserAccount actor, ShiftRecord shift, Guid operationId, Guid document,
        TenderKind kind, long amount, string category, string reason, string reference)
    {
        var entry = new CashEntry(Guid.NewGuid(), operationId, shift.Id, document, _clock.GetUtcNow(), shift.BusinessDate, kind, amount, category, reason, reference, actor.Id);
        data.SaveState("cash", entry.Id, entry, true);
    }
    private static long Expected(IPosData data, ShiftRecord shift) => checked(shift.OpeningMinor + data.ListState<CashEntry>("cash").Where(entry => entry.ShiftId == shift.Id && entry.Kind == TenderKind.Cash).Sum(entry => entry.AmountMinor));
    private static string PaymentReference(string value, TenderKind kind)
    {
        var reference = CatalogRules.Text(value, "referencia del pago", 120, false);
        if (kind is TenderKind.ManualCard or TenderKind.IntegratedCard)
            foreach (Match match in Regex.Matches(reference, @"[0-9][0-9 -]{11,26}[0-9]", RegexOptions.CultureInvariant))
            {
                var digits = match.Value.Where(char.IsAsciiDigit).Select(character => character - '0').ToArray();
                if (digits.Length is < 13 or > 19) continue;
                var sum = 0;
                for (var index = 0; index < digits.Length; index++) { var digit = digits[digits.Length - 1 - index]; if (index % 2 == 1) { digit *= 2; if (digit > 9) digit -= 9; } sum += digit; }
                if (sum % 10 == 0) throw new PosException("card_data", "No registres números de tarjeta. Usa únicamente la referencia del comprobante del terminal.");
            }
        return reference;
    }

    public IReadOnlyList<ShiftView> ListShifts()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.CashClose);
            var all = data.ListState<CashCount>("count");
            return data.ListState<ShiftRecord>("shift").Where(shift => shift.RegisterId == data.GetProfile()!.RegisterId && (shift.UserId == actor.Id || data.HasPermission(actor.Role, Permissions.CashMove))).OrderByDescending(shift => shift.OpenedUtc).Select(shift =>
            {
                var counts = all.Where(count => count.ShiftId == shift.Id).OrderBy(count => count.Revision ?? 0).ThenBy(count => count.OccurredUtc).ThenBy(count => count.Id).ToArray();
                long? expected = counts.Length > 0 ? shift.ExpectedMinor ?? Expected(data, shift) : null;
                return new ShiftView(shift, expected, counts.Length > 0 ? counts[^1].CountedMinor - expected : null, counts);
            }).ToArray();
        });
    }
    public CashEntry MoveCash(Guid operationId, long signedMinor, string reason) => Mutate(Permissions.CashMove, "caja.movimiento", operationId, new { operationId, signedMinor, reason }, (data, actor) =>
    {
        reason = Required(reason, "motivo", 200); if (signedMinor == 0) throw new PosException("amount", "El movimiento no puede ser cero.");
        var shift = OpenShiftFor(data, actor); var id = Guid.NewGuid();
        if (signedMinor < 0 && Expected(data, shift) + signedMinor < 0) throw new PosException("cash_balance", "No hay efectivo suficiente en la caja.");
        var entry = new CashEntry(id, operationId, shift.Id, id, _clock.GetUtcNow(), shift.BusinessDate, TenderKind.Cash, signedMinor, "manual", reason, id.ToString(), actor.Id);
        data.SaveState("cash", id, entry, true); return entry;
    });
    public CashCount SubmitCashCount(Guid operationId, long countedMinor, string denominations, string reason) => Mutate(Permissions.CashClose, "caja.conteo", operationId, new { operationId, countedMinor, denominations, reason }, (data, actor) =>
    {
        if (countedMinor < 0) throw new PosException("amount", "El conteo no puede ser negativo.");
        var shift = OpenShiftFor(data, actor);
        var revision = checked(data.ListState<CashCount>("count").Where(item => item.ShiftId == shift.Id).Select(item => item.Revision ?? 0).DefaultIfEmpty().Max() + 1);
        var count = new CashCount(Guid.NewGuid(), shift.Id, actor.Id, _clock.GetUtcNow(), countedMinor, CatalogRules.Text(denominations, "denominaciones", 2000, false), CatalogRules.Text(reason, "motivo", 200, false), ShiftLedgerVersion(data, shift.Id), revision);
        data.SaveState("count", count.Id, count, true); return count;
    });
    /// <summary>Cierra el turno después de un conteo persistido, serializado con cualquier venta concurrente.</summary>
    /// <param name="operationId">Clave de reintento; se conserva tras pérdida de respuesta.</param>
    /// <param name="countId">Conteo del turno abierto del operador y terminal actuales.</param>
    /// <param name="reason">Obligatorio cuando hay diferencia; diferencias grandes exigen caja.mover.</param>
    /// <returns>Cierre inmutable con esperado, contado, UTC y fecha operativa original.</returns>
    /// <exception cref="PosException">Turno ajeno/cerrado, conteo inválido o autorización insuficiente.</exception>
    public ShiftRecord CloseShift(Guid operationId, Guid countId, string reason) => Mutate(Permissions.CashClose, "caja.cerrada", operationId, new { operationId, countId, reason }, (data, actor) =>
    {
        var shift = OpenShiftFor(data, actor); var count = Find<CashCount>(data, "count", countId);
        ValidateCurrentShiftCount(data, shift, count);
        var expected = Expected(data, shift); var diff = checked(count.CountedMinor - expected);
        if (diff != 0) reason = Required(reason, "motivo de diferencia", 200);
        if (Math.Abs((decimal)diff) > Policy(data).CloseDifferenceLimitMinor && !data.HasPermission(actor.Role, Permissions.CashMove)) throw new PosException("close_approval", "La diferencia requiere un supervisor con permiso de movimientos de caja.");
        var closed = shift with { ClosedUtc = _clock.GetUtcNow(), CountedMinor = count.CountedMinor, ExpectedMinor = expected, CloseReason = reason };
        data.SaveState("shift", shift.Id, closed); FreezeShiftClosureSnapshot(data, closed); return closed;
    });

    /// <summary>Reembolsa tramos históricos acumulativos y repone la condición seleccionada de forma atómica.</summary>
    /// <param name="request">Líneas del ticket original, cantidades pendientes, condición, motivo y referencia externa cuando corresponda.</param>
    /// <returns>Documento compensatorio; nunca modifica la venta original.</returns>
    /// <exception cref="PosException">Plazo, cantidad, comprobante, permiso o efectivo insuficiente.</exception>
    /// <remarks>La suma de devoluciones parciales reproduce exactamente base e impuesto históricos. OperationId evita otro reembolso.</remarks>
    public ReturnRecord ReturnSale(ReturnRequest request) => Mutate(Permissions.Returns, "venta.devuelta", request.OperationId, request, (data, actor) => ReturnCore(data, actor, request));
    private ReturnRecord ReturnCore(IPosData data, UserAccount actor, ReturnRequest request)
    {
        var shift = OpenShiftFor(data, actor); var sale = Find<SaleRecord>(data, "sale", request.SaleId); var profile = data.GetProfile()!;
        if (sale.BranchId != profile.BranchId) throw new PosException("forbidden", "El ticket pertenece a otra sucursal.");
        var reason = Required(request.Reason, "motivo de devolución", 200);
        if (_clock.GetUtcNow() > sale.OccurredUtc.AddDays(Policy(data).ReturnDays)) throw new PosException("return_window", "La venta está fuera del plazo de devolución configurado.");
        if (request.Lines is null || request.Lines.Count is < 1 or > 500 || request.Lines.Any(line => line is null) || request.Lines.Select(line => line.SaleLineId).Distinct().Count() != request.Lines.Count) throw new PosException("return_lines", "Selecciona entre una y 500 líneas distintas para devolver.");
        if (request.RefundKind is not (TenderKind.Cash or TenderKind.ManualCard or TenderKind.Transfer or TenderKind.StoreCredit)) throw new PosException("refund", "Selecciona efectivo, comprobante externo o crédito de tienda.");
        var reference = PaymentReference(request.Reference, request.RefundKind);
        if (request.RefundKind is TenderKind.ManualCard or TenderKind.Transfer && reference.Length == 0) throw new PosException("refund_reference", "Registra el comprobante de la devolución externa ya realizada.");
        var previous = data.ListState<ReturnRecord>("return").Where(refund => refund.SaleId == sale.Id).ToArray(); var lines = new List<ReturnLine>();
        foreach (var input in request.Lines)
        {
            Quantity(input.Quantity); if (!Enum.IsDefined(input.Condition)) throw new PosException("condition", "Condición inválida.");
            var original = sale.Lines.SingleOrDefault(line => line.Id == input.SaleLineId) ?? throw new PosException("return_line", "La línea no pertenece a esta venta.");
            var returned = previous.SelectMany(refund => refund.Lines).Where(line => line.SaleLineId == original.Id).Sum(line => line.Quantity);
            var cumulative = checked(returned + input.Quantity);
            if (cumulative > original.Quantity) throw new PosException("return_quantity", "La cantidad supera las unidades pendientes de devolución.");
            long Part(long value) => MoneyMath.Cumulative(value, cumulative, original.Quantity) - MoneyMath.Cumulative(value, returned, original.Quantity);
            var net = Part(original.NetMinor); var tax = Part(original.TaxMinor);
            lines.Add(new(original.Id, original.VariantId, input.Quantity, net, tax, net + tax, original.UnitCostMicros, input.Condition, Part(original.GrossNetMinor), Part(original.DiscountMinor)));
        }
        var total = lines.Sum(line => line.TotalMinor); var id = Guid.NewGuid(); Guid? creditId = null;
        if (request.RefundKind == TenderKind.Cash && Expected(data, shift) < total) throw new PosException("cash_balance", "No hay efectivo suficiente para este reembolso.");
        if (request.RefundKind is TenderKind.ManualCard or TenderKind.Transfer)
        {
            var originalPaid = sale.Payments.Where(payment => payment.Kind == request.RefundKind).Sum(payment => payment.AppliedMinor);
            if (previous.Where(refund => refund.RefundKind == request.RefundKind).Sum(refund => refund.TotalMinor) + total > originalPaid) throw new PosException("refund_method", "El reembolso externo supera lo pagado con ese medio.");
        }
        if (request.RefundKind == TenderKind.StoreCredit)
        {
            var balance = NewBalance(data, actor, TenderKind.StoreCredit, sale.CustomerId, total, request.OperationId, id, reason); creditId = balance.Id;
        }
        else AddCash(data, actor, shift, request.OperationId, id, request.RefundKind, -total, "devolucion", reason, reference);
        var refund = new ReturnRecord(id, request.OperationId, $"D-{data.NextNumber("return", profile.BranchId):00000000}", sale.Id, shift.Id, _clock.GetUtcNow(), shift.BusinessDate, actor.Id, reason, lines, request.RefundKind, reference, creditId, request.ExchangeId);
        foreach (var line in lines)
            data.ApplyStockMovement(new(Guid.NewGuid(), request.OperationId, line.VariantId, sale.LocationId, (InventoryCondition)line.Condition,
                line.Quantity, 0, 0, line.UnitCostMicros, true, "devolucion", reason, refund.Id.ToString(), _clock.GetUtcNow(), actor.Id, profile.BranchId));
        data.SaveState("return", refund.Id, refund, true);
        if (sale.CustomerId is Guid customer)
        {
            var earned = data.GetState<LoyaltyEntry>("loyalty", sale.Id)?.Points ?? 0;
            var cumulative = previous.Sum(item => item.TotalMinor) + total;
            var points = checked((int)(MoneyMath.Cumulative(earned, 1, 1) * (decimal)cumulative / Math.Max(1, sale.TotalMinor))) - previous.Select(item => data.GetState<LoyaltyEntry>("loyalty", item.Id)?.Points ?? 0).Sum(value => -value);
            data.SaveState("loyalty", refund.Id, new LoyaltyEntry(Guid.NewGuid(), customer, refund.Id, -points, _clock.GetUtcNow(), "Reversión de puntos por devolución"), true);
        }
        return refund;
    }
    public ReturnRecord VoidSale(Guid operationId, Guid saleId, string reason, TenderKind refundKind) =>
        ReturnSale(new(operationId, saleId, GetSale(saleId).Lines.Select(line => new ReturnInput(line.Id, line.Quantity, StockDisposition.Salable)).ToArray(), refundKind, reason));

    /// <summary>Cambio enlazado: devolución y venta se confirman juntas; un fallo revierte ambas.</summary>
    public SaleRecord Exchange(Guid operationId, ReturnRequest refund, SaleRequest replacement) => Mutate(Permissions.Returns, "venta.cambiada", operationId, new { operationId, refund, replacement }, (data, actor) =>
    {
        if (!data.HasPermission(actor.Role, Permissions.Sell)) throw new PosException("permission_denied", "Necesitas permiso de cobro.");
        ReturnCore(data, actor, refund with { OperationId = operationId, ExchangeId = operationId });
        return ConfirmSaleCore(data, actor, replacement with { OperationId = operationId, ExchangeId = operationId });
    });
}
