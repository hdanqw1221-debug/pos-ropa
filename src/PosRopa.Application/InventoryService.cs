using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    /// <summary>Ubicaciones de la sucursal activa. La consulta requiere una sesión con acceso a venta o inventario.</summary>
    public IReadOnlyList<InventoryLocation> GetInventoryLocations()
    {
        lock (_gate) return store.Read(data => { InventoryReader(data); return data.ListLocations().Where(location => location.BranchId == data.GetProfile()!.BranchId).ToList().AsReadOnly(); });
    }

    /// <summary>Consulta existencias y alertas; oculta costos cuando el usuario carece de costos.consultar.</summary>
    public IReadOnlyList<InventoryStockItem> GetInventory(InventoryFilter? filter = null)
    {
        filter ??= new();
        filter = filter with { Category = filter.Category ?? "", Size = filter.Size ?? "", Color = filter.Color ?? "" };
        lock (_gate) return store.Read(data =>
        {
            var actor = InventoryReader(data);
            var profile = data.GetProfile()!;
            var costs = data.HasPermission(actor.Role, Permissions.CostsRead);
            var locations = data.ListLocations().Where(location => location.BranchId == profile.BranchId && (filter.LocationId is null || location.Id == filter.LocationId)).ToList();
            var balances = data.GetStockBalances().ToDictionary(balance => (balance.VariantId, balance.LocationId, balance.Condition));
            var result = new List<InventoryStockItem>();
            foreach (var entry in data.GetCatalog().Where(entry => entry.Product.Active && entry.Variant.Active &&
                (filter.Category.Length == 0 || CatalogRules.SearchKey(entry.Product.Category) == CatalogRules.SearchKey(filter.Category)) &&
                (filter.Size.Length == 0 || CatalogRules.SearchKey(entry.Variant.Size) == CatalogRules.SearchKey(filter.Size)) &&
                (filter.Color.Length == 0 || CatalogRules.SearchKey(entry.Variant.Color) == CatalogRules.SearchKey(filter.Color))))
            foreach (var location in locations)
            foreach (var condition in Enum.GetValues<InventoryCondition>())
            {
                var balance = balances.GetValueOrDefault((entry.Variant.Id, location.Id, condition)) ?? new(entry.Variant.Id, location.Id, condition, 0, 0, 0, 0);
                if (filter.OnlyBelowMinimum && (condition != InventoryCondition.Salable || balance.Available >= entry.Variant.MinimumStock)) continue;
                if (condition != InventoryCondition.Salable && balance.Quantity == 0 && balance.Transit == 0 && balance.Version == 0) continue;
                result.Add(new(entry.Variant.Id, entry.Variant.Sku, entry.Product.Name, entry.Product.Category, entry.Variant.Size,
                    entry.Variant.Color, location.Id, location.Name, condition, balance.Quantity, balance.Reserved, balance.Available,
                    balance.Transit, entry.Variant.MinimumStock, balance.Version, costs ? InventoryCost.ToAmount(data.GetAverageCostMicros(entry.Variant.Id, profile.BranchId), profile.CurrencyScale) : null));
            }
            return result.AsReadOnly();
        });
    }

    public IReadOnlyList<StockMovement> GetInventoryLedger(Guid? variantId = null, Guid? locationId = null)
    {
        lock (_gate) return store.Read(data =>
        {
            Require(data, Permissions.InventoryAdjust);
            Require(data, Permissions.CostsRead);
            return data.ListStockMovements(variantId, locationId).Where(movement => movement.BranchId == data.GetProfile()!.BranchId).ToList().AsReadOnly();
        });
    }

    /// <summary>Registra apertura o ajuste con razón obligatoria y versión del saldo visible al operador.</summary>
    /// <param name="request">Identificador estable, variante, ubicación, condición, variación, versión y motivo.</param>
    /// <returns>Saldo confirmado; el mismo ID y solicitud recuperan el resultado anterior incluso tras reiniciar.</returns>
    /// <exception cref="PosException">Permiso denegado, stock_changed, insufficient_stock, operation_reused o validación.</exception>
    /// <remarks>El identificador se conserva al reintentar; el mismo ID con otros datos se rechaza y todo el caso es atómico.</remarks>
    public StockBalance AdjustStock(StockAdjustmentRequest request)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, request.OperationId, "stock.adjust", request, () =>
            {
                var profile = data.GetProfile()!;
                InventoryLocationInBranch(data, request.LocationId);
                InventoryVariant(data, request.VariantId);
                if (request.QuantityDelta == 0 || Math.Abs((long)request.QuantityDelta) > 1_000_000 || !Enum.IsDefined(request.Condition))
                    throw new PosException("validation", "Ingresa una variación distinta de cero, hasta un millón de unidades.");
                var reason = CatalogRules.Text(request.Reason, "Motivo", 500);
                if (request.IncomingUnitCost is not null) Require(data, Permissions.CostsRead);
                var cost = request.IncomingUnitCost is decimal amount ? InventoryCost.FromAmount(amount, profile.CurrencyScale) : data.GetAverageCostMicros(request.VariantId, profile.BranchId);
                var balance = data.ApplyStockMovement(InventoryMovement(request.OperationId, request.VariantId, request.LocationId,
                    request.Condition, request.QuantityDelta, 0, 0, cost, request.QuantityDelta > 0, "adjustment", reason, request.OperationId.ToString(), actor.Id, profile.BranchId), request.ExpectedVersion);
                InventoryAudit(data, actor.Id, request.OperationId, "inventario.ajustado", reason, request.VariantId.ToString());
                return balance;
            });
        });
    }

    public IReadOnlyList<SupplierRecord> GetSuppliers()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.InventoryAdjust); return data.ListSuppliers(); });
    }

    public SupplierRecord CreateSupplier(Guid operationId, SupplierDraft draft)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, operationId, "supplier.create", draft, () =>
            {
                if (draft is null) throw new PosException("validation", "Faltan los datos del proveedor.");
                var name = CatalogRules.Text(draft.Name, "Proveedor", 150);
                if (data.ListSuppliers().Any(supplier => supplier.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new PosException("duplicate_supplier", "Ya existe un proveedor con ese nombre.");
                var result = new SupplierRecord(Guid.NewGuid(), name, CatalogRules.Text(draft.Reference, "Referencia", 80, false),
                    CatalogRules.Text(draft.Phone, "Teléfono", 80, false), CatalogRules.Text(draft.Email, "Correo", 150, false), true);
                data.SaveSupplier(result);
                InventoryAudit(data, actor.Id, operationId, "compras.proveedor_creado", "Proveedor registrado", result.Id.ToString());
                return result;
            });
        });
    }

    public IReadOnlyList<PurchaseOrderRecord> GetPurchaseOrders()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.InventoryAdjust); Require(data, Permissions.CostsRead);
            return data.ListPurchaseOrders().Where(order => order.BranchId == data.GetProfile()!.BranchId).ToList().AsReadOnly(); });
    }

    /// <summary>Crea pedido sin existencias; el descuento del proveedor se conserva en el costo neto de cada línea.</summary>
    public PurchaseOrderRecord CreatePurchaseOrder(CreatePurchaseOrderRequest request)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust); Require(data, Permissions.CostsRead);
            return InventoryOnce(data, actor.Id, request.OperationId, "purchase.create", request, () =>
            {
                var profile = data.GetProfile()!;
                if (!data.ListSuppliers().Any(supplier => supplier.Id == request.SupplierId && supplier.Active))
                    throw new PosException("supplier_missing", "Selecciona un proveedor activo.");
                InventoryLines(request.Lines, line => line.VariantId);
                var lines = request.Lines.Select(line =>
                {
                    InventoryVariant(data, line.VariantId); InventoryQuantity(line.Quantity);
                    if (line.DiscountPercent < 0 || line.DiscountPercent > 100 || decimal.Round(line.DiscountPercent, 4) != line.DiscountPercent)
                        throw new PosException("validation", "El descuento del proveedor debe estar entre 0 y 100, hasta cuatro decimales.");
                    var unitCost = InventoryCost.FromAmount(line.UnitCost, profile.CurrencyScale);
                    var net = checked((long)decimal.Round(unitCost * (1 - line.DiscountPercent / 100), 0, MidpointRounding.AwayFromZero));
                    return new PurchaseOrderLine(Guid.NewGuid(), line.VariantId, line.Quantity, 0, 0, net);
                }).ToList().AsReadOnly();
                var order = new PurchaseOrderRecord(Guid.NewGuid(), request.OperationId, request.SupplierId, profile.BranchId,
                    _clock.GetUtcNow(), actor.Id, PurchaseOrderStatus.Open, lines, 0);
                data.SavePurchaseOrder(order, null);
                InventoryAudit(data, actor.Id, request.OperationId, "compras.pedido_creado", "Pedido creado sin incorporar stock", order.Id.ToString());
                return order;
            });
        });
    }

    /// <summary>Recibe cantidades parciales acumuladas. Bloquea sobrerrecepción y confirma stock, promedio y pedido juntos.</summary>
    /// <param name="request">Operación estable, pedido y versión, ubicación, cantidades recibidas y comprobante.</param>
    /// <returns>Pedido con recepción acumulada y estado parcial o recibido.</returns>
    /// <exception cref="PosException">purchase_changed, purchase_closed, over_receipt, operation_reused o autorización denegada.</exception>
    /// <remarks>Requiere inventario.ajustar y costos.consultar; un fallo en cualquier línea revierte todo el recibo.</remarks>
    public PurchaseOrderRecord ReceivePurchase(ReceivePurchaseRequest request)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust); Require(data, Permissions.CostsRead);
            return InventoryOnce(data, actor.Id, request.OperationId, "purchase.receive", request, () =>
            {
                var order = InventoryOrder(data, request.PurchaseOrderId, request.ExpectedVersion);
                if (order.Status is PurchaseOrderStatus.Cancelled or PurchaseOrderStatus.Received)
                    throw new PosException("purchase_closed", "El pedido ya no admite recepciones.");
                InventoryLocationInBranch(data, request.LocationId);
                var reference = CatalogRules.Text(request.Reference, "Referencia de recepción", 120);
                InventoryLines(request.Lines, line => line.LineId);
                if (request.Lines.Any(line => order.Lines.All(original => original.Id != line.LineId))) throw new PosException("validation", "La línea no pertenece al pedido.");
                var quantities = request.Lines.ToDictionary(line => line.LineId, line => line.Quantity);
                var lines = order.Lines.Select(line =>
                {
                    if (!quantities.TryGetValue(line.Id, out var quantity)) return line;
                    InventoryQuantity(quantity);
                    if (quantity > line.Pending) throw new PosException("over_receipt", "La recepción supera la cantidad pendiente del pedido.");
                    data.ApplyStockMovement(InventoryMovement(request.OperationId, line.VariantId, request.LocationId, InventoryCondition.Salable,
                        quantity, 0, 0, line.NetUnitCostMicros, true, "purchase_receipt", "Recepción de compra", reference, actor.Id, order.BranchId));
                    return line with { Received = line.Received + quantity };
                }).ToList().AsReadOnly();
                var updated = order with { Lines = lines, Status = lines.All(line => line.Pending == 0) ? PurchaseOrderStatus.Received : PurchaseOrderStatus.PartiallyReceived, Version = order.Version + 1 };
                data.SavePurchaseOrder(updated, order.Version);
                InventoryAudit(data, actor.Id, request.OperationId, "compras.recibida", reference, order.Id.ToString());
                return updated;
            });
        });
    }

    public PurchaseOrderRecord ReturnPurchase(ReturnPurchaseRequest request)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust); Require(data, Permissions.CostsRead);
            return InventoryOnce(data, actor.Id, request.OperationId, "purchase.return", request, () =>
            {
                var order = InventoryOrder(data, request.PurchaseOrderId, request.ExpectedVersion);
                InventoryLocationInBranch(data, request.LocationId);
                var reason = CatalogRules.Text(request.Reason, "Motivo de devolución", 500);
                InventoryLines(request.Lines, line => line.LineId);
                if (request.Lines.Any(line => order.Lines.All(original => original.Id != line.LineId))) throw new PosException("validation", "La línea no pertenece al pedido.");
                var quantities = request.Lines.ToDictionary(line => line.LineId, line => line.Quantity);
                var lines = order.Lines.Select(line =>
                {
                    if (!quantities.TryGetValue(line.Id, out var quantity)) return line;
                    InventoryQuantity(quantity);
                    if (quantity > line.Received - line.Returned) throw new PosException("over_return", "La devolución supera las unidades recibidas disponibles para devolver al proveedor.");
                    data.ApplyStockMovement(InventoryMovement(request.OperationId, line.VariantId, request.LocationId, InventoryCondition.Salable,
                        -quantity, 0, 0, data.GetAverageCostMicros(line.VariantId, order.BranchId), false, "supplier_return", reason, order.Id.ToString(), actor.Id, order.BranchId));
                    return line with { Returned = line.Returned + quantity };
                }).ToList().AsReadOnly();
                var updated = order with { Lines = lines, Version = order.Version + 1 };
                data.SavePurchaseOrder(updated, order.Version);
                InventoryAudit(data, actor.Id, request.OperationId, "compras.devuelta_proveedor", reason, order.Id.ToString());
                return updated;
            });
        });
    }

    public PurchaseOrderRecord CancelPurchaseOrder(Guid operationId, Guid orderId, long expectedVersion, string reason)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust); Require(data, Permissions.CostsRead);
            return InventoryOnce(data, actor.Id, operationId, "purchase.cancel", new { orderId, expectedVersion, reason }, () =>
            {
                reason = CatalogRules.Text(reason, "Motivo", 500);
                var order = InventoryOrder(data, orderId, expectedVersion);
                if (order.Status is PurchaseOrderStatus.Cancelled or PurchaseOrderStatus.Received) throw new PosException("purchase_closed", "El pedido ya está cerrado.");
                var updated = order with { Status = PurchaseOrderStatus.Cancelled, Version = order.Version + 1 };
                data.SavePurchaseOrder(updated, order.Version);
                InventoryAudit(data, actor.Id, operationId, "compras.pedido_cancelado", reason, orderId.ToString());
                return updated;
            });
        });
    }

    public IReadOnlyList<StockTransferRecord> GetStockTransfers()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.InventoryAdjust);
            return data.ListStockTransfers().Where(transfer => transfer.BranchId == data.GetProfile()!.BranchId).ToList().AsReadOnly(); });
    }

    public StockTransferRecord CreateStockTransfer(TransferDraft request)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, request.OperationId, "transfer.create", request, () =>
            {
                InventoryLocationInBranch(data, request.OriginLocationId); InventoryLocationInBranch(data, request.DestinationLocationId);
                if (request.OriginLocationId == request.DestinationLocationId) throw new PosException("validation", "El destino debe ser diferente del origen.");
                InventoryLines(request.Lines, line => line.VariantId);
                var lines = request.Lines.Select(line => { InventoryVariant(data, line.VariantId); InventoryQuantity(line.Quantity);
                    return new TransferLine(Guid.NewGuid(), line.VariantId, line.Quantity); }).ToList().AsReadOnly();
                var transfer = new StockTransferRecord(Guid.NewGuid(), request.OperationId, data.GetProfile()!.BranchId, request.OriginLocationId,
                    request.DestinationLocationId, TransferStatus.Created, _clock.GetUtcNow(), actor.Id, lines, 0);
                data.SaveStockTransfer(transfer, null);
                InventoryAudit(data, actor.Id, request.OperationId, "inventario.traslado_creado", "Traslado pendiente de despacho", transfer.Id.ToString());
                return transfer;
            });
        });
    }

    /// <summary>Quita disponibilidad en origen y agrega tránsito sin cambiar la propiedad ni el costo promedio.</summary>
    /// <param name="operationId">Identidad de solicitud que se conserva ante una respuesta perdida.</param>
    /// <param name="transferId">Traslado en estado Created de la sucursal activa.</param>
    /// <param name="expectedVersion">Versión del traslado observada por el operador.</param>
    /// <returns>Traslado Dispatched; las unidades solo ingresarán en destino al recibir.</returns>
    /// <exception cref="PosException">transfer_changed, transfer_state, insufficient_stock, operation_reused o permiso denegado.</exception>
    public StockTransferRecord DispatchStockTransfer(Guid operationId, Guid transferId, long expectedVersion)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, operationId, "transfer.dispatch", new { transferId, expectedVersion }, () =>
            {
                var transfer = InventoryTransfer(data, transferId, expectedVersion);
                if (transfer.Status != TransferStatus.Created) throw new PosException("transfer_state", "Solo un traslado creado puede despacharse.");
                foreach (var line in transfer.Lines)
                    data.ApplyStockMovement(InventoryMovement(operationId, line.VariantId, transfer.OriginLocationId, InventoryCondition.Salable,
                        -line.Quantity, 0, line.Quantity, data.GetAverageCostMicros(line.VariantId, transfer.BranchId), false,
                        "transfer_dispatch", "Despacho a tránsito", transfer.Id.ToString(), actor.Id, transfer.BranchId));
                var updated = transfer with { Status = TransferStatus.Dispatched, Version = transfer.Version + 1 };
                data.SaveStockTransfer(updated, transfer.Version);
                InventoryAudit(data, actor.Id, operationId, "inventario.traslado_despachado", "Unidades en tránsito, no vendibles", transferId.ToString());
                return updated;
            });
        });
    }

    /// <summary>Recepción final del traslado; las diferencias se registran como pérdida de tránsito con motivo obligatorio.</summary>
    /// <param name="request">Operación estable y cantidades finales de todas las líneas, con versión y motivo.</param>
    /// <returns>Traslado Received con las cantidades despachadas y efectivamente recibidas.</returns>
    /// <exception cref="PosException">transfer_changed, transfer_state, over_receipt, operation_reused o permiso denegado.</exception>
    /// <remarks>La diferencia no queda pendiente de una entrega posterior. Tránsito, destino y documento se confirman juntos.</remarks>
    public StockTransferRecord ReceiveStockTransfer(ReceiveTransferRequest request)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, request.OperationId, "transfer.receive", request, () =>
            {
                var transfer = InventoryTransfer(data, request.TransferId, request.ExpectedVersion);
                if (transfer.Status != TransferStatus.Dispatched) throw new PosException("transfer_state", "Solo un traslado despachado puede recibirse.");
                var reason = CatalogRules.Text(request.Reason, "Motivo de recepción o diferencia", 500);
                InventoryLines(request.Lines, line => line.LineId);
                if (request.Lines.Count != transfer.Lines.Count || request.Lines.Any(line => transfer.Lines.All(original => original.Id != line.LineId)))
                    throw new PosException("validation", "La recepción debe indicar todas las líneas del traslado.");
                var quantities = request.Lines.ToDictionary(line => line.LineId, line => line.ReceivedQuantity);
                var lines = transfer.Lines.Select(line =>
                {
                    var received = quantities[line.Id];
                    if (received < 0 || received > line.Quantity) throw new PosException("over_receipt", "La cantidad recibida debe estar entre cero y lo despachado.");
                    var cost = data.GetAverageCostMicros(line.VariantId, transfer.BranchId);
                    data.ApplyStockMovement(InventoryMovement(request.OperationId, line.VariantId, transfer.OriginLocationId, InventoryCondition.Salable,
                        0, 0, -line.Quantity, cost, false, received == line.Quantity ? "transfer_transit_received" : "transfer_transit_difference", reason, transfer.Id.ToString(), actor.Id, transfer.BranchId));
                    if (received > 0) data.ApplyStockMovement(InventoryMovement(request.OperationId, line.VariantId, transfer.DestinationLocationId, InventoryCondition.Salable,
                        received, 0, 0, cost, false, "transfer_received", reason, transfer.Id.ToString(), actor.Id, transfer.BranchId));
                    return line with { ReceivedQuantity = received };
                }).ToList().AsReadOnly();
                var updated = transfer with { Status = TransferStatus.Received, Lines = lines, Version = transfer.Version + 1 };
                data.SaveStockTransfer(updated, transfer.Version);
                InventoryAudit(data, actor.Id, request.OperationId, "inventario.traslado_recibido", reason, transfer.Id.ToString());
                return updated;
            });
        });
    }

    public StockTransferRecord CancelStockTransfer(Guid operationId, Guid transferId, long expectedVersion, string reason)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, operationId, "transfer.cancel", new { transferId, expectedVersion, reason }, () =>
            {
                var transfer = InventoryTransfer(data, transferId, expectedVersion);
                reason = CatalogRules.Text(reason, "Motivo", 500);
                if (transfer.Status is TransferStatus.Received or TransferStatus.Cancelled) throw new PosException("transfer_state", "El traslado ya no puede cancelarse.");
                if (transfer.Status == TransferStatus.Dispatched)
                    foreach (var line in transfer.Lines)
                        data.ApplyStockMovement(InventoryMovement(operationId, line.VariantId, transfer.OriginLocationId, InventoryCondition.Salable,
                            line.Quantity, 0, -line.Quantity, data.GetAverageCostMicros(line.VariantId, transfer.BranchId), false, "transfer_cancel", reason, transfer.Id.ToString(), actor.Id, transfer.BranchId));
                var updated = transfer with { Status = TransferStatus.Cancelled, Version = transfer.Version + 1 };
                data.SaveStockTransfer(updated, transfer.Version);
                InventoryAudit(data, actor.Id, operationId, "inventario.traslado_cancelado", reason, transfer.Id.ToString());
                return updated;
            });
        });
    }

    public StockBalance ChangeStockCondition(Guid operationId, Guid variantId, Guid locationId, InventoryCondition from,
        InventoryCondition to, int quantity, long expectedSourceVersion, long expectedTargetVersion, string reason)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, operationId, "stock.condition", new { variantId, locationId, from, to, quantity, expectedSourceVersion, expectedTargetVersion, reason }, () =>
            {
                InventoryLocationInBranch(data, locationId); InventoryVariant(data, variantId); InventoryQuantity(quantity);
                reason = CatalogRules.Text(reason, "Motivo", 500);
                if (from == to || !Enum.IsDefined(from) || !Enum.IsDefined(to)) throw new PosException("validation", "Selecciona dos estados diferentes.");
                var branch = data.GetProfile()!.BranchId;
                var cost = data.GetAverageCostMicros(variantId, branch);
                data.ApplyStockMovement(InventoryMovement(operationId, variantId, locationId, from, -quantity, 0, 0, cost, false, "condition_out", reason, operationId.ToString(), actor.Id, branch), expectedSourceVersion);
                var balance = data.ApplyStockMovement(InventoryMovement(operationId, variantId, locationId, to, quantity, 0, 0, cost, false, "condition_in", reason, operationId.ToString(), actor.Id, branch), expectedTargetVersion);
                InventoryAudit(data, actor.Id, operationId, "inventario.estado_cambiado", reason, variantId.ToString());
                return balance;
            });
        });
    }

    public IReadOnlyList<PhysicalCountRecord> GetPhysicalCounts()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.InventoryAdjust);
            return data.ListPhysicalCounts().Where(count => count.BranchId == data.GetProfile()!.BranchId).ToList().AsReadOnly(); });
    }

    public PhysicalCountRecord CreatePhysicalCount(PhysicalCountDraft request)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, request.OperationId, "count.create", request, () =>
            {
                InventoryLocationInBranch(data, request.LocationId);
                InventoryLines(request.VariantIds, id => id);
                if (!Enum.IsDefined(request.Condition)) throw new PosException("validation", "Estado de inventario inválido.");
                var lines = request.VariantIds.Select(id =>
                {
                    InventoryVariant(data, id);
                    var balance = data.GetStockBalance(id, request.LocationId, request.Condition);
                    return new PhysicalCountLine(id, request.Condition, balance.Quantity, balance.Version);
                }).ToList().AsReadOnly();
                var count = new PhysicalCountRecord(Guid.NewGuid(), request.OperationId, request.LocationId, data.GetProfile()!.BranchId,
                    _clock.GetUtcNow(), actor.Id, PhysicalCountStatus.Open, lines, 0);
                data.SavePhysicalCount(count, null);
                InventoryAudit(data, actor.Id, request.OperationId, "inventario.conteo_iniciado", "Instantánea de saldos y versiones guardada", count.Id.ToString());
                return count;
            });
        });
    }

    /// <summary>Aplica todo el conteo o nada. Cualquier movimiento posterior a su inicio exige un conteo nuevo.</summary>
    /// <param name="request">Operación estable, conteo, versión, cantidades contadas y motivo obligatorio.</param>
    /// <returns>Documento Applied con las cantidades contadas conservadas como evidencia.</returns>
    /// <exception cref="PosException">count_changed, stock_changed, reserved_stock, operation_reused o permiso denegado.</exception>
    /// <remarks>Comprueba todas las versiones antes de ajustar; ni reservas ni movimientos compensados se ignoran.</remarks>
    public PhysicalCountRecord ApplyPhysicalCount(ApplyPhysicalCountRequest request)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, request.OperationId, "count.apply", request, () =>
            {
                var count = data.GetPhysicalCount(request.CountId) ?? throw new PosException("count_missing", "El conteo no existe.");
                if (count.BranchId != data.GetProfile()!.BranchId || count.Version != request.ExpectedVersion || count.Status != PhysicalCountStatus.Open)
                    throw new PosException("count_changed", "El conteo ya se aplicó o cambió.");
                var reason = CatalogRules.Text(request.Reason, "Motivo del ajuste", 500);
                InventoryLines(request.Lines, line => (line.VariantId, line.Condition));
                var quantities = request.Lines.ToDictionary(line => (line.VariantId, line.Condition), line => line.Quantity);
                if (quantities.Count != count.Lines.Count || count.Lines.Any(line => !quantities.ContainsKey((line.VariantId, line.Condition))))
                    throw new PosException("validation", "Debes contar exactamente las variantes incluidas en el conteo.");
                foreach (var line in count.Lines)
                {
                    var quantity = quantities[(line.VariantId, line.Condition)];
                    if (quantity < 0 || quantity > 1_000_000) throw new PosException("validation", "Cantidad contada inválida.");
                    var balance = data.GetStockBalance(line.VariantId, count.LocationId, line.Condition);
                    if (balance.Version != line.ExpectedVersion) throw new PosException("stock_changed", "Hubo movimientos desde el inicio del conteo. Inicia un nuevo conteo para conciliar.");
                    if (quantity < balance.Reserved) throw new PosException("reserved_stock", "El conteo no puede reducir existencias por debajo de las reservas vigentes.");
                }
                var lines = count.Lines.Select(line =>
                {
                    var quantity = quantities[(line.VariantId, line.Condition)];
                    var delta = quantity - line.ExpectedQuantity;
                    if (delta != 0) data.ApplyStockMovement(InventoryMovement(request.OperationId, line.VariantId, count.LocationId, line.Condition, delta, 0, 0,
                        data.GetAverageCostMicros(line.VariantId, count.BranchId), delta > 0, "physical_count", reason, count.Id.ToString(), actor.Id, count.BranchId), line.ExpectedVersion);
                    return line with { CountedQuantity = quantity };
                }).ToList().AsReadOnly();
                var updated = count with { Lines = lines, Status = PhysicalCountStatus.Applied, Version = count.Version + 1 };
                data.SavePhysicalCount(updated, count.Version);
                InventoryAudit(data, actor.Id, request.OperationId, "inventario.conteo_aplicado", reason, count.Id.ToString());
                return updated;
            });
        });
    }

    private UserAccount InventoryReader(IPosData data)
    {
        var actor = Require(data);
        if (!data.HasPermission(actor.Role, Permissions.Sell) && !data.HasPermission(actor.Role, Permissions.InventoryAdjust) && !data.HasPermission(actor.Role, Permissions.CatalogManage))
            throw new PosException("forbidden", "No tienes permiso para consultar existencias.");
        return actor;
    }
    private static InventoryLocation InventoryLocationInBranch(IPosData data, Guid locationId) => data.ListLocations().SingleOrDefault(location =>
        location.Id == locationId && location.BranchId == data.GetProfile()!.BranchId) ?? throw new PosException("location_missing", "La ubicación no pertenece a esta sucursal.");
    private static CatalogEntry InventoryVariant(IPosData data, Guid variantId) => data.GetCatalog().SingleOrDefault(entry => entry.Variant.Id == variantId)
        ?? throw new PosException("variant_missing", "La variante no existe.");
    private static void InventoryQuantity(int quantity)
    {
        if (quantity is < 1 or > 1_000_000) throw new PosException("validation", "La cantidad debe estar entre uno y un millón.");
    }
    private static void InventoryLines<T, TKey>(IReadOnlyList<T> lines, Func<T, TKey> key)
    {
        if (lines is null || lines.Count is < 1 or > 500 || lines.Any(line => line is null) || lines.Select(key).Distinct().Count() != lines.Count)
            throw new PosException("validation", "La operación admite de una a 500 líneas sin variantes o líneas repetidas.");
    }
    private PurchaseOrderRecord InventoryOrder(IPosData data, Guid id, long version)
    {
        var order = data.GetPurchaseOrder(id) ?? throw new PosException("purchase_missing", "El pedido no existe.");
        if (order.BranchId != data.GetProfile()!.BranchId || order.Version != version) throw new PosException("purchase_changed", "El pedido cambió. Actualiza antes de continuar.");
        return order;
    }
    private StockTransferRecord InventoryTransfer(IPosData data, Guid id, long version)
    {
        var transfer = data.GetStockTransfer(id) ?? throw new PosException("transfer_missing", "El traslado no existe.");
        if (transfer.BranchId != data.GetProfile()!.BranchId || transfer.Version != version) throw new PosException("transfer_changed", "El traslado cambió. Actualiza antes de continuar.");
        return transfer;
    }
    private StockMovement InventoryMovement(Guid operationId, Guid variantId, Guid locationId, InventoryCondition condition, int quantity,
        int reserved, int transit, long costMicros, bool revalue, string kind, string reason, string reference, Guid actorId, Guid branchId) =>
        new(Guid.NewGuid(), operationId, variantId, locationId, condition, quantity, reserved, transit, costMicros, revalue,
            kind, reason, reference, _clock.GetUtcNow(), actorId, branchId);
    private void InventoryAudit(IPosData data, Guid actorId, Guid operationId, string action, string reason, string reference) =>
        data.AddAudit(Event(actorId, data.GetProfile(), action, reason, reference) with { OperationId = operationId });
    private static T InventoryOnce<T>(IPosData data, Guid actorId, Guid operationId, string kind, object payload, Func<T> operation)
    {
        if (operationId == Guid.Empty) throw new PosException("validation", "La operación necesita un identificador estable.");
        if (data.GetOperation(operationId) is not null)
            throw new PosException("operation_reused", "El identificador ya pertenece a una operación comercial. Conserva un identificador distinto para cada solicitud.");
        if (data.ListState<IntegratedPaymentRecord>("integrated-payment").Any(payment => payment.SaleOperationId == operationId))
            throw new PosException("operation_reused", "El identificador está reservado para una venta con pago integrado. Consulta su autorización antes de otra operación.");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload))));
        var persisted = data.GetInventoryOperation(operationId);
        if (persisted is not null)
        {
            if (persisted.Kind != kind || persisted.UserId != actorId || persisted.PayloadHash != hash)
                throw new PosException("operation_reused", "El identificador de operación pertenece a otra solicitud.");
            if (data.GetOperationBranch(operationId) != data.GetProfile()!.BranchId)
                throw new PosException("forbidden", "La operación original pertenece a otra sucursal.");
            return JsonSerializer.Deserialize<T>(persisted.ResultJson) ?? throw new InvalidDataException("Resultado de operación ilegible.");
        }
        var result = operation();
        data.AddInventoryOperation(new(operationId, kind, actorId, hash, JsonSerializer.Serialize(result)));
        return result;
    }
}
