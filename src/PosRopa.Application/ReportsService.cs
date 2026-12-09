using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    /// <summary>Reconcilia líneas históricas filtradas; los flujos de caja conservan su alcance de período y cajero.</summary>
    /// <remarks>Los cobros no se imputan artificialmente a prendas: anticipos, regalos y movimientos manuales se presentan separados.</remarks>
    public OperationsReport GetOperationsReport(ReportFilter filter)
    {
        if (filter is null) throw new PosException("validation", "Faltan los filtros del reporte.");
        ValidateReportPeriod(filter.From, filter.To);
        filter = filter with { Category = CatalogRules.Text(filter.Category, "Categoría", required: false),
            Size = CatalogRules.Text(filter.Size, "Talla", required: false), Color = CatalogRules.Text(filter.Color, "Color", required: false) };
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.ReportsRead); var profile = data.GetProfile()!;
            var costs = data.HasPermission(actor.Role, Permissions.CostsRead);
            bool Included(DateOnly date, Guid user) => filter.From <= date && date <= filter.To && (filter.CashierId is null || filter.CashierId == user);
            var allSales = data.ListState<SaleRecord>("sale").ToDictionary(sale => sale.Id);
            var sales = allSales.Values.Where(sale => sale.BranchId == profile.BranchId && Included(sale.BusinessDate, sale.UserId)).ToArray();
            var refunds = data.ListState<ReturnRecord>("return").Where(refund => allSales[refund.SaleId].BranchId == profile.BranchId && Included(refund.BusinessDate, refund.UserId)).ToArray();
            bool Matches(ReportLine line) => (filter.VariantId is null || line.VariantId == filter.VariantId) &&
                (filter.ProductId is null || line.ProductId == filter.ProductId) && (filter.LocationId is null || line.LocationId == filter.LocationId) &&
                (filter.Category.Length == 0 || CatalogRules.SearchKey(line.Category) == CatalogRules.SearchKey(filter.Category)) &&
                (filter.Size.Length == 0 || CatalogRules.SearchKey(line.Size) == CatalogRules.SearchKey(filter.Size)) &&
                (filter.Color.Length == 0 || CatalogRules.SearchKey(line.Color) == CatalogRules.SearchKey(filter.Color));
            var lines = BuildReportLines(data, sales, refunds, allSales, costs).Where(Matches).OrderBy(line => line.BusinessDate).ThenBy(line => line.Number).ToArray();
            var terminals = data.ListTerminals().Where(terminal => terminal.BranchId == profile.BranchId).Select(terminal => terminal.Id).ToHashSet();
            var shifts = data.ListState<ShiftRecord>("shift").Where(shift => terminals.Contains(shift.TerminalId)).Select(shift => shift.Id).ToHashSet();
            var cash = data.ListState<CashEntry>("cash").Where(entry => shifts.Contains(entry.ShiftId) && Included(entry.BusinessDate, entry.UserId)).ToArray();
            var net = lines.Sum(line => line.NetMinor); var tax = lines.Sum(line => line.TaxMinor); decimal? cost = costs ? lines.Sum(line => line.CostMinor ?? 0) : null;
            return new OperationsReport(filter, profile.CurrencyCode, profile.CurrencyScale, lines,
                lines.Where(line => line.Kind == "venta").Sum(line => line.TotalMinor), -lines.Where(line => line.Kind == "devolución").Sum(line => line.TotalMinor),
                net, tax, cost, cost is decimal value ? net - value : null,
                cash.GroupBy(entry => entry.Kind).ToDictionary(group => group.Key, group => group.Sum(entry => entry.AmountMinor)),
                cash.Where(entry => entry.Category is "anticipo" or "anticipo.devuelto").Sum(entry => entry.AmountMinor),
                cash.Where(entry => entry.Category is "regalo.emision" or "regalo.reverso").Sum(entry => entry.AmountMinor),
                lines.Sum(line => line.GrossNetMinor), lines.Sum(line => line.DiscountMinor),
                lines.Where(line => line.Kind == "venta").Sum(line => line.Quantity), -lines.Where(line => line.Kind == "devolución").Sum(line => line.Quantity));
        });
    }

    /// <summary>Opciones de filtro sin contactos personales ni costos; exige acceso a reportes.</summary>
    public ReportingOptions GetReportingOptions()
    {
        lock (_gate) return store.Read(data =>
        {
            Require(data, Permissions.ReportsRead); var branch = data.GetProfile()!.BranchId; var catalog = data.GetCatalog();
            return new ReportingOptions(
                catalog.Select(item => new ReportChoice(item.Product.Id, item.Product.Name)).DistinctBy(item => item.Id).OrderBy(item => item.Name).ToArray(),
                catalog.Select(item => new ReportChoice(item.Variant.Id, item.Variant.Sku + " · " + item.Product.Name + " · " + item.Variant.Size + " · " + item.Variant.Color)).OrderBy(item => item.Name).ToArray(),
                data.ListUsers().Select(user => new ReportChoice(user.Id, user.DisplayName)).OrderBy(item => item.Name).ToArray(),
                data.ListLocations().Where(location => location.BranchId == branch).Select(location => new ReportChoice(location.Id, location.Name)).ToArray(),
                data.ListSuppliers().Select(supplier => new ReportChoice(supplier.Id, supplier.Name)).OrderBy(item => item.Name).ToArray(),
                catalog.Select(item => item.Product.Category).Distinct().Order().ToArray(),
                catalog.Select(item => item.Variant.Size).Distinct().Order().ToArray(), catalog.Select(item => item.Variant.Color).Distinct().Order().ToArray());
        });
    }

    /// <summary>Abre un documento del reporte por ID con alcance de sucursal y costos autorizados; no exige permiso de cobrar.</summary>
    public ReportDocumentDetail GetReportDocument(Guid documentId)
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.ReportsRead); var branch = data.GetProfile()!.BranchId;
            var sale = data.GetState<SaleRecord>("sale", documentId);
            var refund = sale is null ? data.GetState<ReturnRecord>("return", documentId) : null;
            if (sale is null && refund is null) throw new PosException("not_found", "No se encontró el documento del reporte.");
            var original = sale ?? data.GetState<SaleRecord>("sale", refund!.SaleId)!;
            if (original.BranchId != branch) throw new PosException("forbidden", "El documento pertenece a otra sucursal.");
            var costs = data.HasPermission(actor.Role, Permissions.CostsRead);
            var lines = BuildReportLines(data, sale is null ? [] : [sale], refund is null ? [] : [refund],
                new Dictionary<Guid, SaleRecord> { [original.Id] = original }, costs);
            var payments = sale is not null ? sale.Payments.Select(payment => new ReportDocumentPayment(payment.Kind, payment.AppliedMinor,
                payment.ReceivedMinor, payment.ChangeMinor, payment.Reference)).ToArray() :
                [new ReportDocumentPayment(refund!.RefundKind, -refund.TotalMinor, 0, 0, refund.RefundReference)];
            return new ReportDocumentDetail(documentId, sale is not null ? "venta" : "devolución", sale?.Number ?? refund!.Number,
                sale?.BusinessDate ?? refund!.BusinessDate, original.Currency, original.CurrencyScale, refund?.SaleId, lines, payments);
        });
    }

    private static IReadOnlyList<ReportLine> BuildReportLines(IPosData data, IReadOnlyList<SaleRecord> sales,
        IReadOnlyList<ReturnRecord> refunds, IReadOnlyDictionary<Guid, SaleRecord> allSales, bool costs)
    {
        var catalog = data.GetCatalog().ToDictionary(item => item.Variant.Id);
        var names = data.ListUsers().ToDictionary(user => user.Id, user => user.DisplayName); var lines = new List<ReportLine>();
        ReportLine Line(SaleRecord sale, SaleLine original, string kind, string number, DateOnly date, Guid document, Guid actor,
            int quantity, long net, long tax, long total, long gross, long discount, long cost) =>
            new(kind, number, date, document, original.Sku, quantity, net, tax, total,
                costs ? (decimal)cost * quantity / InventoryCost.MicrosPerMinor : null, gross, discount, original.Category, original.Size, original.Color,
                original.VariantId, catalog.GetValueOrDefault(original.VariantId)?.Product.Id ?? Guid.Empty,
                catalog.GetValueOrDefault(original.VariantId)?.Product.Name ?? original.Description, actor, names.GetValueOrDefault(actor, actor.ToString()), sale.LocationId);
        foreach (var sale in sales)
            foreach (var item in sale.Lines) lines.Add(Line(sale, item, "venta", sale.Number, sale.BusinessDate, sale.Id, sale.UserId,
                item.Quantity, item.NetMinor, item.TaxMinor, item.TotalMinor, item.GrossNetMinor, item.DiscountMinor, item.UnitCostMicros));
        foreach (var refund in refunds)
        {
            var sale = allSales[refund.SaleId];
            foreach (var item in refund.Lines)
            {
                var original = sale.Lines.Single(line => line.Id == item.SaleLineId);
                lines.Add(Line(sale, original, "devolución", refund.Number, refund.BusinessDate, refund.Id, refund.UserId, -item.Quantity,
                    -item.NetMinor, -item.TaxMinor, -item.TotalMinor, -item.GrossNetMinor, -item.DiscountMinor, item.UnitCostMicros));
            }
        }
        return lines;
    }

    private static void ValidateReportPeriod(DateOnly from, DateOnly to)
    {
        if (to < from || to.DayNumber - from.DayNumber > 3660) throw new PosException("date", "Selecciona un período de hasta diez años.");
    }

    /// <summary>Revalida permisos antes de escribir una instantánea exportable ya mostrada.</summary>
    public void AuthorizeReportExport(bool includesCosts)
    {
        lock (_gate) store.Read(data =>
        {
            var actor = Require(data, Permissions.ReportsRead);
            if (includesCosts && !data.HasPermission(actor.Role, Permissions.CostsRead))
                throw new PosException("forbidden", "El permiso de costos cambió. Consulta de nuevo antes de exportar.");
            return true;
        });
    }

    /// <summary>Cierres inmutables del período/cajero; nunca revela un arqueo abierto desde la vista de reportes.</summary>
    public IReadOnlyList<ShiftReportRow> GetClosedShiftReport(ReportFilter filter)
    {
        if (filter is null) throw new PosException("validation", "Faltan los filtros del reporte.");
        ValidateReportPeriod(filter.From, filter.To);
        lock (_gate) return store.Read(data =>
        {
            Require(data, Permissions.ReportsRead); var branch = data.GetProfile()!.BranchId;
            var terminals = data.ListTerminals().Where(terminal => terminal.BranchId == branch).Select(terminal => terminal.Id).ToHashSet();
            var names = data.ListUsers().ToDictionary(user => user.Id, user => user.DisplayName);
            return data.ListState<ShiftRecord>("shift").Where(shift => terminals.Contains(shift.TerminalId) && shift.ClosedUtc is not null &&
                shift.BusinessDate >= filter.From && shift.BusinessDate <= filter.To && (filter.CashierId is null || filter.CashierId == shift.UserId))
                .Select(shift => new ShiftReportRow(shift.Id, shift.UserId, names.GetValueOrDefault(shift.UserId, shift.UserId.ToString()), shift.RegisterId,
                    shift.BusinessDate, shift.ClosedUtc!.Value, shift.OpeningMinor, shift.ExpectedMinor!.Value, shift.CountedMinor!.Value,
                    shift.CountedMinor.Value - shift.ExpectedMinor.Value, shift.CloseReason)).OrderBy(shift => shift.BusinessDate).ThenBy(shift => shift.Id).ToArray();
        });
    }

    public void AuditExport(string kind, string reference)
    {
        lock (_gate) store.Write(data =>
        {
            var actor = Require(data, Permissions.ReportsRead);
            data.AddAudit(Event(actor.Id, data.GetProfile(), "reporte.exportado", Required(kind, "reporte", 100), Required(reference, "referencia", 200))); return true;
        });
    }
}
