using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    private static LayawayRecord LayawayInBranch(IPosData data, Guid id)
    {
        var item = Find<LayawayRecord>(data, "layaway", id);
        if (!data.ListLocations().Any(location => location.Id == item.LocationId && location.BranchId == data.GetProfile()!.BranchId))
            throw new PosException("forbidden", "El apartado pertenece a otra sucursal.");
        return item;
    }
    public IReadOnlyList<CustomerRecord> ListCustomers()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.CustomersManage); return data.ListState<CustomerRecord>("customer").OrderBy(customer => customer.Name).ToArray(); });
    }
    public CustomerRecord SaveCustomer(Guid operationId, CustomerRecord customer) => Mutate(Permissions.CustomersManage, "cliente.guardado", operationId, customer, (data, actor) =>
    {
        var id = customer.Id == Guid.Empty ? Guid.NewGuid() : customer.Id;
        var existing = data.GetState<CustomerRecord>("customer", id);
        var result = customer with { Id = id, Name = Required(customer.Name, "nombre", 100), Phone = CatalogRules.Text(customer.Phone, "teléfono", 40, false),
            Email = CatalogRules.Text(customer.Email, "correo", 120, false), Preferences = CatalogRules.Text(customer.Preferences, "preferencias", 500, false),
            BillingName = CatalogRules.Text(customer.BillingName, "razón social", 120, false), BillingReference = CatalogRules.Text(customer.BillingReference, "identificación fiscal", 80, false), CreatedUtc = existing?.CreatedUtc ?? _clock.GetUtcNow() };
        data.SaveState("customer", id, result); return result;
    });
    public IReadOnlyList<LayawayRecord> ListLayaways()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.CustomersManage); var locations = data.ListLocations().Where(location => location.BranchId == data.GetProfile()!.BranchId).Select(location => location.Id).ToHashSet();
            return data.ListState<LayawayRecord>("layaway").Where(item => locations.Contains(item.LocationId)).OrderByDescending(item => item.CreatedUtc).Select(item => ProtectResult(data, actor, item)).ToArray();
        });
    }

    public LayawayRecord CreateLayaway(Guid operationId, Guid customerId, Guid locationId,
        IReadOnlyList<CartLine> lines, DateTimeOffset deadlineUtc, long depositMinor) => Mutate(Permissions.CustomersManage, "apartado.creado", operationId,
            new { operationId, customerId, locationId, lines, deadlineUtc, depositMinor }, (data, actor) =>
    {
        if (!data.HasPermission(actor.Role, Permissions.Sell)) throw new PosException("permission_denied", "Necesitas permiso de cobro para recibir anticipos.");
        var shift = OpenShiftFor(data, actor); var profile = data.GetProfile()!;
        ReleaseExpiredLayaways(data, actor);
        if (!Find<CustomerRecord>(data, "customer", customerId).Active) throw new PosException("customer", "El cliente está inactivo.");
        if (deadlineUtc <= _clock.GetUtcNow() || deadlineUtc > _clock.GetUtcNow().AddYears(1)) throw new PosException("deadline", "La fecha límite debe estar dentro del próximo año.");
        if (!data.ListLocations().Any(location => location.Id == locationId && location.BranchId == profile.BranchId)) throw new PosException("location", "Ubicación desconocida.");
        var quote = Quote(data, actor, new(operationId, locationId, lines, [], CustomerId: customerId));
        if (depositMinor < 0 || depositMinor > quote.TotalMinor) throw new PosException("deposit", "El anticipo no puede superar el total del apartado.");
        var id = Guid.NewGuid(); var deposits = depositMinor > 0 ? new[] { new LayawayDeposit(operationId, shift.Id, depositMinor, _clock.GetUtcNow()) } : [];
        var layaway = new LayawayRecord(id, operationId, customerId, locationId, _clock.GetUtcNow(), deadlineUtc, LayawayStatus.Reserved,
            quote.Lines.Select(line => new LayawayLine(line.VariantId, line.Quantity, line.UnitPriceMinor)).ToArray(), deposits, quote.TotalMinor, null, "Reserva sin salida física", quote.Lines);
        foreach (var line in layaway.Lines)
            data.ApplyStockMovement(new(Guid.NewGuid(), operationId, line.VariantId, locationId, InventoryCondition.Salable, 0, line.Quantity, 0,
                data.GetAverageCostMicros(line.VariantId, profile.BranchId), false, "apartado.reserva", "Reserva de apartado", id.ToString(), _clock.GetUtcNow(), actor.Id, profile.BranchId));
        if (depositMinor > 0) AddCash(data, actor, shift, operationId, id, TenderKind.Cash, depositMinor, "anticipo", "Anticipo de apartado", id.ToString());
        data.SaveState("layaway", id, layaway, true); return layaway;
    });
    /// <summary>Registra un anticipo como cobro y pasivo, sin crear una venta ni descontar unidades físicas.</summary>
    /// <param name="operationId">Identificador durable; un reintento idéntico devuelve el abono original.</param>
    /// <param name="layawayId">Apartado vigente de la sucursal activa.</param>
    /// <param name="amountMinor">Importe positivo en unidades menores, como máximo el saldo pendiente.</param>
    /// <param name="kind">Efectivo, tarjeta manual o transferencia.</param>
    /// <param name="reference">Comprobante externo; obligatorio para tarjeta o transferencia.</param>
    /// <returns>Apartado con depósito y movimiento financiero confirmados juntos.</returns>
    /// <exception cref="PosException">Turno cerrado, apartado vencido/ajeno, medio o importe inválido.</exception>
    public LayawayRecord AddLayawayDeposit(Guid operationId, Guid layawayId, long amountMinor,
        TenderKind kind = TenderKind.Cash, string reference = "") => Mutate(Permissions.CustomersManage, "apartado.abono", operationId, new { operationId, layawayId, amountMinor, kind, reference }, (data, actor) =>
    {
        Require(data, Permissions.Sell);
        EnsureTenderKindsEnabled(data, [kind]);
        Positive(amountMinor); var shift = OpenShiftFor(data, actor); var layaway = LayawayInBranch(data, layawayId);
        if (layaway.Status != LayawayStatus.Reserved || layaway.ExpiresUtc <= _clock.GetUtcNow() || amountMinor > layaway.RemainingMinor) throw new PosException("deposit", "El apartado ya no está vigente o el abono supera su saldo.");
        if (kind is not (TenderKind.Cash or TenderKind.ManualCard or TenderKind.Transfer)) throw new PosException("payment", "Medio de anticipo inválido.");
        if (kind != TenderKind.Cash) reference = PaymentReference(Required(reference, "comprobante", 120), kind);
        var next = layaway with { Deposits = [.. layaway.Deposits, new(operationId, shift.Id, amountMinor, _clock.GetUtcNow())] };
        AddCash(data, actor, shift, operationId, layawayId, kind, amountMinor, "anticipo", "Abono de apartado", reference);
        data.SaveState("layaway", layawayId, next); return next;
    });
    public SaleRecord CompleteLayaway(Guid operationId, Guid layawayId, IReadOnlyList<TenderInput> payments)
    {
        var layaway = ListLayaways().SingleOrDefault(item => item.Id == layawayId) ?? throw new PosException("not_found", "Apartado desconocido.");
        return ConfirmSale(new(operationId, layaway.LocationId, layaway.Lines.Select(line => new CartLine(line.VariantId, line.Quantity)).ToArray(), payments, CustomerId: layaway.CustomerId, LayawayId: layaway.Id));
    }
    public LayawayRecord CancelLayaway(Guid operationId, Guid layawayId, string reason, bool expire = false,
        bool asStoreCredit = false) => Mutate(Permissions.CustomersManage, "apartado.cancelado", operationId, new { operationId, layawayId, reason, expire, asStoreCredit }, (data, actor) =>
    {
        reason = Required(reason, "motivo", 200); var layaway = LayawayInBranch(data, layawayId); var profile = data.GetProfile()!;
        if (layaway.Status != LayawayStatus.Reserved || expire && layaway.ExpiresUtc > _clock.GetUtcNow()) throw new PosException("layaway_state", "El apartado no admite esta cancelación.");
        if (!data.HasPermission(actor.Role, Permissions.Returns)) throw new PosException("permission_denied", "La cancelación requiere permiso de devolución.");
        if (layaway.DepositedMinor > 0)
        {
            if (asStoreCredit) NewBalance(data, actor, TenderKind.StoreCredit, layaway.CustomerId, layaway.DepositedMinor, operationId, layaway.Id, reason);
            else
            {
                var shift = OpenShiftFor(data, actor);
                if (Expected(data, shift) < layaway.DepositedMinor) throw new PosException("cash_balance", "La caja no tiene efectivo suficiente para devolver el anticipo.");
                AddCash(data, actor, shift, operationId, layaway.Id, TenderKind.Cash, -layaway.DepositedMinor, "anticipo.devuelto", reason, layaway.Id.ToString());
            }
        }
        foreach (var line in layaway.Lines)
            data.ApplyStockMovement(new(Guid.NewGuid(), operationId, line.VariantId, layaway.LocationId, InventoryCondition.Salable, 0, -line.Quantity, 0,
                data.GetAverageCostMicros(line.VariantId, profile.BranchId), false, "apartado.liberado", reason, layaway.Id.ToString(), _clock.GetUtcNow(), actor.Id, profile.BranchId));
        var next = layaway with { Status = expire ? LayawayStatus.Expired : LayawayStatus.Cancelled, Reason = reason };
        data.SaveState("layaway", layaway.Id, next); return next;
    });

    private BalanceRecord NewBalance(IPosData data, UserAccount actor, TenderKind kind, Guid? customer,
        long amount, Guid operationId, Guid document, string reason)
    {
        var balance = new BalanceRecord(Guid.NewGuid(), $"{(kind == TenderKind.GiftCard ? "G" : "C")}-{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12))}", customer, kind, 0, true, _clock.GetUtcNow());
        data.SaveState("balance", balance.Id, balance, true);
        return ChangeBalance(data, actor, balance, amount, operationId, document, reason);
    }
    private BalanceRecord ChangeBalance(IPosData data, UserAccount actor, BalanceRecord balance, long delta,
        Guid operationId, Guid documentId, string reason)
    {
        var next = balance with { BalanceMinor = checked(balance.BalanceMinor + delta) };
        if (next.BalanceMinor < 0) throw new PosException("balance", "El saldo no puede ser negativo.");
        data.SaveState("balance", balance.Id, next);
        var entry = new BalanceEntry(Guid.NewGuid(), operationId, balance.Id, documentId, delta, _clock.GetUtcNow(), actor.Id, reason);
        data.SaveState("balance.entry", entry.Id, entry, true); return next;
    }
    public BalanceRecord IssueGiftCard(Guid operationId, long amountMinor, string reason, Guid? customerId = null) => Mutate(Permissions.Sell, "regalo.emitido", operationId, new { operationId, amountMinor, reason, customerId }, (data, actor) =>
    {
        Positive(amountMinor); reason = Required(reason, "motivo", 200); var shift = OpenShiftFor(data, actor);
        if (customerId is Guid id) Find<CustomerRecord>(data, "customer", id);
        var balance = NewBalance(data, actor, TenderKind.GiftCard, customerId, amountMinor, operationId, operationId, reason);
        AddCash(data, actor, shift, operationId, balance.Id, TenderKind.Cash, amountMinor, "regalo.emision", reason, balance.Code); return balance;
    });
    public BalanceRecord? FindBalance(string code)
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.Sell); var normalized = Required(code, "código de saldo", 40); return data.ListState<BalanceRecord>("balance").SingleOrDefault(balance => balance.Code == normalized); });
    }
    public BalanceRecord CancelBalance(Guid operationId, Guid balanceId, string reason) => Mutate(Permissions.Returns, "saldo.cancelado", operationId, new { operationId, balanceId, reason }, (data, actor) =>
    {
        reason = Required(reason, "motivo de cancelación", 200); var balance = Find<BalanceRecord>(data, "balance", balanceId);
        if (!balance.Active || balance.BalanceMinor <= 0) throw new PosException("balance", "El saldo está consumido o cancelado.");
        var history = data.ListState<BalanceEntry>("balance.entry").Where(entry => entry.BalanceId == balanceId).ToArray();
        if (balance.Kind == TenderKind.GiftCard && history.Any(entry => entry.DeltaMinor < 0)) throw new PosException("gift_used", "Solo puede anularse una emisión de regalo que no tenga consumos.");
        var shift = OpenShiftFor(data, actor);
        if (Expected(data, shift) < balance.BalanceMinor) throw new PosException("cash_balance", "La caja no tiene suficiente efectivo para reembolsar este saldo.");
        AddCash(data, actor, shift, operationId, balance.Id, TenderKind.Cash, -balance.BalanceMinor,
            balance.Kind == TenderKind.GiftCard ? "regalo.reverso" : "credito.reembolso", reason, balance.Code);
        var next = ChangeBalance(data, actor, balance, -balance.BalanceMinor, operationId, balanceId, reason) with { Active = false };
        data.SaveState("balance", next.Id, next); return next;
    });
    public IReadOnlyList<Guid> ExpireDueLayaways(Guid operationId) => Mutate(Permissions.Returns, "apartados.vencidos", operationId, new { operationId }, (data, actor) =>
        new ExpiryResult(ReleaseExpiredLayaways(data, actor).Select(item => item.Id).ToArray())).Items;
    private sealed record ExpiryResult(IReadOnlyList<Guid> Items);
    private IReadOnlyList<LayawayRecord> ReleaseExpiredLayaways(IPosData data, UserAccount actor)
    {
        var profile = data.GetProfile()!; var now = _clock.GetUtcNow();
        var locations = data.ListLocations().Where(location => location.BranchId == profile.BranchId).Select(location => location.Id).ToHashSet();
        var expired = data.ListState<LayawayRecord>("layaway").Where(item => item.Status == LayawayStatus.Reserved && item.ExpiresUtc <= now && locations.Contains(item.LocationId)).ToArray();
        var results = new List<LayawayRecord>();
        foreach (var item in expired)
        {
            var operation = Guid.NewGuid(); const string reason = "Vencimiento: reserva liberada y anticipos convertidos en crédito de tienda";
            if (item.DepositedMinor > 0) NewBalance(data, actor, TenderKind.StoreCredit, item.CustomerId, item.DepositedMinor, operation, item.Id, reason);
            foreach (var line in item.Lines)
                data.ApplyStockMovement(new(Guid.NewGuid(), operation, line.VariantId, item.LocationId, InventoryCondition.Salable, 0, -line.Quantity, 0,
                    data.GetAverageCostMicros(line.VariantId, profile.BranchId), false, "apartado.vencido", reason, item.Id.ToString(), now, actor.Id, profile.BranchId));
            var next = item with { Status = LayawayStatus.Expired, Reason = reason }; data.SaveState("layaway", next.Id, next); results.Add(next);
            data.AddAudit(Event(actor.Id, profile, "apartado.vencido", reason, item.Id.ToString()) with { OperationId = operation });
        }
        return results;
    }
    public BalanceRecord RedeemLoyalty(Guid operationId, Guid customerId, int points) => Mutate(Permissions.Discount, "fidelidad.canje", operationId, new { operationId, customerId, points }, (data, actor) =>
    {
        Quantity(points); Find<CustomerRecord>(data, "customer", customerId);
        var policy = EffectiveLoyaltyPolicy(data);
        if (!policy.Enabled) throw new PosException("loyalty_disabled", "El programa de fidelización está desactivado.");
        if (data.ListState<LoyaltyEntry>("loyalty").Where(entry => entry.CustomerId == customerId).Sum(entry => (long)entry.Points) < points) throw new PosException("loyalty", "El cliente no tiene puntos suficientes.");
        var entry = new LoyaltyEntry(Guid.NewGuid(), customerId, operationId, -points, _clock.GetUtcNow(), $"Canje de puntos: cada punto equivale a {policy.CreditMinorPerPoint} unidades menores");
        data.SaveState("loyalty", entry.Id, entry, true);
        return NewBalance(data, actor, TenderKind.StoreCredit, customerId, checked(points * policy.CreditMinorPerPoint), operationId, operationId, "Canje de puntos");
    });

    public SuspendedCart SuspendCart(Guid operationId, SaleRequestSnapshot request) => Mutate(Permissions.Sell, "carrito.suspendido", operationId, request, (data, actor) =>
    {
        if (request is null || request.Lines is null || request.Lines.Count is < 1 or > 500 || request.Lines.Any(line => line is null) || request.Lines.Select(line => line.VariantId).Distinct().Count() != request.Lines.Count)
            throw new PosException("cart", "El carrito debe contener entre 1 y 500 variantes distintas.");
        if (!data.ListLocations().Any(item => item.Id == request.LocationId && item.BranchId == data.GetProfile()!.BranchId)) throw new PosException("forbidden", "La ubicación del carrito pertenece a otra sucursal.");
        foreach (var line in request.Lines) Quantity(line.Quantity);
        if (request.CustomerId is Guid customerId && !Find<CustomerRecord>(data, "customer", customerId).Active) throw new PosException("customer", "El cliente está inactivo.");
        Quote(data, actor, new(operationId, request.LocationId, request.Lines.Select(line => new CartLine(line.VariantId, line.Quantity, line.DiscountMinor, line.DiscountBasisPoints)).ToArray(), [],
            request.GlobalDiscountMinor, request.GlobalDiscountBasisPoints, request.CustomerId));
        var cart = new SuspendedCart(Guid.NewGuid(), actor.Id, _clock.GetUtcNow(), request);
        data.SaveState("cart", cart.Id, cart, true); return cart;
    });
    public IReadOnlyList<SuspendedCart> ListSuspendedCarts()
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.Sell); var locations = data.ListLocations().Where(location => location.BranchId == data.GetProfile()!.BranchId).Select(location => location.Id).ToHashSet();
            return data.ListState<SuspendedCart>("cart").Where(cart => cart.UserId == actor.Id && locations.Contains(cart.Request.LocationId) && data.GetState<RecoveredCart>("cart-recovered", cart.Id) is null).ToArray();
        });
    }
    private sealed record RecoveredCart(Guid Id, DateTimeOffset OccurredUtc);
    public SuspendedCart RecoverSuspendedCart(Guid operationId, Guid cartId) => Mutate(Permissions.Sell, "carrito.recuperado", operationId, new { operationId, cartId }, (data, actor) =>
    {
        var cart = Find<SuspendedCart>(data, "cart", cartId);
        if (cart.UserId != actor.Id) throw new PosException("forbidden", "El carrito pertenece a otro operador.");
        if (data.GetState<RecoveredCart>("cart-recovered", cartId) is not null) throw new PosException("cart_recovered", "El carrito ya fue recuperado. Revisa el borrador actual.");
        if (!data.ListLocations().Any(location => location.Id == cart.Request.LocationId && location.BranchId == data.GetProfile()!.BranchId)) throw new PosException("forbidden", "El carrito pertenece a otra sucursal.");
        Quote(data, actor, new(operationId, cart.Request.LocationId, cart.Request.Lines.Select(line => new CartLine(line.VariantId, line.Quantity, line.DiscountMinor, line.DiscountBasisPoints)).ToArray(), [],
            cart.Request.GlobalDiscountMinor, cart.Request.GlobalDiscountBasisPoints, cart.Request.CustomerId));
        data.SaveState("cart-recovered", cartId, new RecoveredCart(cartId, _clock.GetUtcNow()), true); return cart;
    });
}
