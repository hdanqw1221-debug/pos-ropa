using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    /// <summary>Reconcilia documentos históricos por fecha de turno; anticipos y regalos se muestran como cobros separados.</summary>
    public OperationsReport GetOperationsReport(ReportFilter filter)
    {
        if (filter.To < filter.From || filter.To.DayNumber - filter.From.DayNumber > 3660) throw new PosException("date", "Selecciona un período de hasta diez años.");
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.ReportsRead); var profile = data.GetProfile()!;
            var costs = data.HasPermission(actor.Role, Permissions.CostsRead);
            bool Included(DateOnly date, Guid user) => filter.From <= date && date <= filter.To && (filter.CashierId is null || filter.CashierId == user);
            var sales = data.ListState<SaleRecord>("sale").Where(sale => sale.BranchId == profile.BranchId && Included(sale.BusinessDate, sale.UserId)).ToArray();
            var allSales = data.ListState<SaleRecord>("sale").ToDictionary(sale => sale.Id);
            var refunds = data.ListState<ReturnRecord>("return").Where(refund => allSales[refund.SaleId].BranchId == profile.BranchId && Included(refund.BusinessDate, refund.UserId)).ToArray();
            var lines = sales.SelectMany(sale => sale.Lines.Select(line => new ReportLine("venta", sale.Number, sale.BusinessDate, sale.Id, line.Sku, line.Quantity,
                line.NetMinor, line.TaxMinor, line.TotalMinor, costs ? (decimal)line.UnitCostMicros * line.Quantity / InventoryCost.MicrosPerMinor : null,
                line.GrossNetMinor, line.DiscountMinor, line.Category, line.Size, line.Color))).ToList();
            foreach (var refund in refunds)
            {
                var original = allSales[refund.SaleId];
                foreach (var line in refund.Lines) lines.Add(new("devolución", refund.Number, refund.BusinessDate, refund.Id,
                    original.Lines.Single(item => item.Id == line.SaleLineId).Sku, -line.Quantity, -line.NetMinor, -line.TaxMinor, -line.TotalMinor,
                    costs ? -(decimal)line.UnitCostMicros * line.Quantity / InventoryCost.MicrosPerMinor : null,
                    -line.GrossNetMinor, -line.DiscountMinor, original.Lines.Single(item => item.Id == line.SaleLineId).Category,
                    original.Lines.Single(item => item.Id == line.SaleLineId).Size, original.Lines.Single(item => item.Id == line.SaleLineId).Color));
            }
            var terminals = data.ListTerminals().Where(terminal => terminal.BranchId == profile.BranchId).Select(terminal => terminal.Id).ToHashSet();
            var shifts = data.ListState<ShiftRecord>("shift").Where(shift => terminals.Contains(shift.TerminalId)).Select(shift => shift.Id).ToHashSet();
            var cash = data.ListState<CashEntry>("cash").Where(entry => shifts.Contains(entry.ShiftId) && Included(entry.BusinessDate, entry.UserId)).ToArray();
            var net = lines.Sum(line => line.NetMinor); var tax = lines.Sum(line => line.TaxMinor); decimal? cost = costs ? lines.Sum(line => line.CostMinor ?? 0) : null;
            return new OperationsReport(filter, profile.CurrencyCode, profile.CurrencyScale, lines.OrderBy(line => line.BusinessDate).ThenBy(line => line.Number).ToArray(), sales.Sum(sale => sale.TotalMinor), refunds.Sum(refund => refund.TotalMinor),
                net, tax, cost, cost is decimal value ? net - value : null,
                cash.GroupBy(entry => entry.Kind).ToDictionary(group => group.Key, group => group.Sum(entry => entry.AmountMinor)),
                cash.Where(entry => entry.Category is "anticipo" or "anticipo.devuelto").Sum(entry => entry.AmountMinor), cash.Where(entry => entry.Category is "regalo.emision" or "regalo.reverso").Sum(entry => entry.AmountMinor),
                lines.Sum(line => line.GrossNetMinor), lines.Sum(line => line.DiscountMinor), sales.SelectMany(sale => sale.Lines).Sum(line => line.Quantity), refunds.SelectMany(refund => refund.Lines).Sum(line => line.Quantity));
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
