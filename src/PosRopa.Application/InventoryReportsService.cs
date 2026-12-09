using PosRopa.Domain;

namespace PosRopa.Application;

public sealed record InventoryReportFilter(DateOnly From, DateOnly To, Guid? LocationId = null,
    string Category = "", string Size = "", string Color = "", Guid? SupplierId = null, bool OnlyBelowMinimum = false,
    Guid? VariantId = null, Guid? ProductId = null);
public sealed record InventoryReportRow(Guid VariantId, string Sku, string Name, string Category, string Size,
    string Color, Guid LocationId, string Location, InventoryCondition Condition, long OpeningQuantity,
    long ClosingQuantity, long Reserved, long Transit, long Available, int Minimum, long IncomingUnits,
    long OutgoingUnits, long NetSoldUnits, decimal? Turnover, decimal? CurrentAverageCostMinor,
    decimal? ClosingValueAtCurrentCostMinor);
public sealed record InventoryReport(InventoryReportFilter Filter, Guid BranchId, string Currency, int Scale,
    DateTimeOffset GeneratedUtc, IReadOnlyList<InventoryReportRow> Rows, IReadOnlyList<StockMovement> Ledger);
public sealed record PurchaseReportRow(Guid Id, Guid SupplierId, string Supplier, DateTimeOffset CreatedUtc,
    PurchaseOrderStatus Status, string Sku, int Ordered, int Received, int Returned, int Pending, decimal? NetUnitCostMinor);

public sealed partial class PosService
{
    /// <summary>Reconstruye cantidades del libro por fechas locales; la valoración se identifica expresamente al costo promedio actual.</summary>
    public InventoryReport GetInventoryReport(InventoryReportFilter filter)
    {
        filter = NormalizeInventoryReportFilter(filter);
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data);
            if (!data.HasPermission(actor.Role, Permissions.ReportsRead) && !data.HasPermission(actor.Role, Permissions.InventoryAdjust)) throw new PosException("forbidden", "Necesitas permiso de inventario o reportes.");
            var profile = data.GetProfile()!; var costs = data.HasPermission(actor.Role, Permissions.CostsRead);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZoneId);
            DateOnly Date(StockMovement move) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(move.OccurredUtc, zone).DateTime);
            var locations = data.ListLocations().Where(location => location.BranchId == profile.BranchId && (filter.LocationId is null || filter.LocationId == location.Id)).ToArray();
            var supplierVariants = filter.SupplierId is Guid supplier ? data.ListPurchaseOrders().Where(order => order.BranchId == profile.BranchId && order.SupplierId == supplier).SelectMany(order => order.Lines).Select(line => line.VariantId).ToHashSet() : null;
            var catalog = data.GetCatalog().Where(item => (supplierVariants is null || supplierVariants.Contains(item.Variant.Id)) &&
                (filter.VariantId is null || item.Variant.Id == filter.VariantId) && (filter.ProductId is null || item.Product.Id == filter.ProductId) &&
                (filter.Category.Length == 0 || CatalogRules.SearchKey(item.Product.Category) == CatalogRules.SearchKey(filter.Category)) &&
                (filter.Size.Length == 0 || CatalogRules.SearchKey(item.Variant.Size) == CatalogRules.SearchKey(filter.Size)) &&
                (filter.Color.Length == 0 || CatalogRules.SearchKey(item.Variant.Color) == CatalogRules.SearchKey(filter.Color))).ToArray();
            var locationIds = locations.Select(item => item.Id).ToHashSet(); var variantIds = catalog.Select(item => item.Variant.Id).ToHashSet();
            var ledger = data.ListStockMovements().Where(move => move.BranchId == profile.BranchId && locationIds.Contains(move.LocationId) && variantIds.Contains(move.VariantId)).ToArray();
            var byBalance = ledger.ToLookup(move => (move.VariantId, move.LocationId, move.Condition));
            var costByVariant = costs ? catalog.ToDictionary(item => item.Variant.Id, item => data.GetAverageCostMicros(item.Variant.Id, profile.BranchId) / (decimal)InventoryCost.MicrosPerMinor) : [];
            var rows = new List<InventoryReportRow>();
            foreach (var item in catalog)
            foreach (var location in locations)
            foreach (var condition in Enum.GetValues<InventoryCondition>())
            {
                var movements = byBalance[(item.Variant.Id, location.Id, condition)].ToArray();
                var closing = movements.Where(move => Date(move) <= filter.To).Sum(move => (long)move.QuantityDelta);
                var reserved = movements.Where(move => Date(move) <= filter.To).Sum(move => (long)move.ReservedDelta);
                var transit = movements.Where(move => Date(move) <= filter.To).Sum(move => (long)move.TransitDelta);
                var opening = movements.Where(move => Date(move) < filter.From).Sum(move => (long)move.QuantityDelta);
                if (condition != InventoryCondition.Salable && closing == 0 && opening == 0) continue;
                var available = condition == InventoryCondition.Salable ? closing - reserved : 0;
                if (filter.OnlyBelowMinimum && (condition != InventoryCondition.Salable || available >= item.Variant.MinimumStock)) continue;
                var period = movements.Where(move => filter.From <= Date(move) && Date(move) <= filter.To).ToArray();
                var sold = period.Where(move => move.Kind == "venta").Sum(move => -(long)move.QuantityDelta) - period.Where(move => move.Kind == "devolucion").Sum(move => (long)move.QuantityDelta);
                var averageUnits = (opening + closing) / 2m;
                decimal? currentCost = costs ? costByVariant[item.Variant.Id] : null;
                rows.Add(new(item.Variant.Id, item.Variant.Sku, item.Product.Name, item.Product.Category, item.Variant.Size, item.Variant.Color, location.Id, location.Name,
                    condition, opening, closing, reserved, transit, available, item.Variant.MinimumStock,
                    period.Where(move => move.QuantityDelta > 0).Sum(move => (long)move.QuantityDelta), period.Where(move => move.QuantityDelta < 0).Sum(move => -(long)move.QuantityDelta), sold,
                    averageUnits > 0 ? sold / averageUnits : null, currentCost, currentCost * (closing + transit)));
            }
            return new InventoryReport(filter, profile.BranchId, profile.CurrencyCode, profile.CurrencyScale, _clock.GetUtcNow(), rows,
                ledger.Where(move => filter.From <= Date(move) && Date(move) <= filter.To).Select(move => costs ? move : move with { UnitCostMicros = 0 }).ToArray());
        });
    }
    public IReadOnlyList<PurchaseReportRow> GetPurchaseReport(InventoryReportFilter filter)
    {
        filter = NormalizeInventoryReportFilter(filter);
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data); var profile = data.GetProfile()!;
            if (!data.HasPermission(actor.Role, Permissions.ReportsRead) && !data.HasPermission(actor.Role, Permissions.InventoryAdjust)) throw new PosException("forbidden", "Necesitas permiso de inventario o reportes.");
            if (filter.To < filter.From) throw new PosException("date", "Período inválido.");
            var costs = data.HasPermission(actor.Role, Permissions.CostsRead); var suppliers = data.ListSuppliers().ToDictionary(item => item.Id, item => item.Name); var catalog = data.GetCatalog().ToDictionary(item => item.Variant.Id);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZoneId);
            return data.ListPurchaseOrders().Where(order => order.BranchId == profile.BranchId && (filter.SupplierId is null || order.SupplierId == filter.SupplierId) &&
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(order.CreatedUtc, zone).DateTime) >= filter.From && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(order.CreatedUtc, zone).DateTime) <= filter.To)
                .SelectMany(order => order.Lines.Where(line => catalog.TryGetValue(line.VariantId, out var item) &&
                    (filter.VariantId is null || item.Variant.Id == filter.VariantId) && (filter.ProductId is null || item.Product.Id == filter.ProductId) &&
                    (filter.Category.Length == 0 || item.Product.Category.Equals(filter.Category, StringComparison.OrdinalIgnoreCase)) &&
                    (filter.Size.Length == 0 || item.Variant.Size.Equals(filter.Size, StringComparison.OrdinalIgnoreCase)) &&
                    (filter.Color.Length == 0 || item.Variant.Color.Equals(filter.Color, StringComparison.OrdinalIgnoreCase)))
                .Select(line => new PurchaseReportRow(order.Id, order.SupplierId, suppliers[order.SupplierId], order.CreatedUtc, order.Status, catalog[line.VariantId].Variant.Sku, line.Ordered, line.Received, line.Returned, line.Pending,
                    costs ? line.NetUnitCostMicros / (decimal)InventoryCost.MicrosPerMinor : null))).ToArray();
        });
    }
    private static InventoryReportFilter NormalizeInventoryReportFilter(InventoryReportFilter filter)
    {
        if (filter is null) throw new PosException("validation", "Faltan los filtros del reporte.");
        ValidateReportPeriod(filter.From, filter.To);
        return filter with { Category = CatalogRules.Text(filter.Category, "Categoría", required: false),
            Size = CatalogRules.Text(filter.Size, "Talla", required: false), Color = CatalogRules.Text(filter.Color, "Color", required: false) };
    }
}
