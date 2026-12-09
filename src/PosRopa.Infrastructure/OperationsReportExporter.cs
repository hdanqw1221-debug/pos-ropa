using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using PosRopa.Application;

namespace PosRopa.Infrastructure;

/// <summary>Exporta los mismos importes del informe autorizado, sin recalcular precios ni costos del catálogo.</summary>
public sealed class OperationsReportExporter
{
    public void Write(string path, OperationsReport report, InventoryReport? inventory = null, IReadOnlyList<PurchaseReportRow>? purchases = null,
        IReadOnlyList<ShiftReportRow>? shifts = null, ReportGrouping? grouping = null)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var rows = Rows(report).ToArray();
        var inventoryRows = inventory is null ? [] : InventoryRows(inventory).ToArray();
        var purchaseRows = purchases is null ? [] : PurchaseRows(purchases, report.Scale).ToArray();
        var shiftRows = shifts is null ? [] : ShiftRows(shifts, report.Scale).ToArray();
        var groupRows = grouping is null ? [] : GroupRows(report, grouping.Value).ToArray();
        var allRows = rows.Concat(inventoryRows).Concat(purchaseRows).Concat(shiftRows).Concat(groupRows);
        if (extension == ".pdf") { WritePdf(path, allRows); return; }
        if (extension == ".xlsx")
        {
            using var book = new XLWorkbook();
            WriteSheet("Operación", rows);
            if (inventoryRows.Length > 0) WriteSheet("Inventario", inventoryRows);
            if (purchaseRows.Length > 0) WriteSheet("Compras", purchaseRows);
            if (shiftRows.Length > 0) WriteSheet("Cierres", shiftRows);
            if (groupRows.Length > 0) WriteSheet("Agrupado", groupRows);
            book.SaveAs(path); return;
            void WriteSheet(string name, string[][] data)
            {
                var sheet = book.AddWorksheet(name);
                for (var row = 0; row < data.Length; row++) for (var column = 0; column < data[row].Length; column++) sheet.Cell(row + 1, column + 1).SetValue(data[row][column]);
                sheet.Row(1).Style.Font.Bold = true; sheet.Columns().AdjustToContents(8, 64);
            }
        }
        if (extension != ".csv") throw new ArgumentException("Extensiones admitidas: .csv, .xlsx y .pdf.", nameof(path));
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        foreach (var row in allRows) writer.WriteLine(string.Join(',', row.Select(Csv)));
    }
    private static string Csv(string value)
    {
        if (value.Length > 0 && "=+@\t\r".Contains(value[0])) value = "'" + value;
        if (value.StartsWith('-') && !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _)) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
    private static IEnumerable<string[]> Rows(OperationsReport report)
    {
        string Money(decimal value) => (value / Domain.CatalogRules.Factor(report.Scale)).ToString($"F{report.Scale}", CultureInfo.InvariantCulture);
        yield return ["Período", report.Filter.From.ToString("yyyy-MM-dd"), report.Filter.To.ToString("yyyy-MM-dd"), "Moneda", report.Currency, "Cajero", report.Filter.CashierId?.ToString() ?? "Todos"];
        yield return ["Tipo", "Documento", "Fecha operativa", "ID origen", "SKU", "Cantidad", "Neto", "Impuesto", "Total", "Costo", "Bruto sin impuesto", "Descuento etiqueta", "Categoría", "Talla", "Color", "Descuento sin impuesto", "Cajero"];
        foreach (var line in report.Lines) yield return [line.Kind, line.Number, line.BusinessDate.ToString("yyyy-MM-dd"), line.DocumentId.ToString(), line.Sku, line.Quantity.ToString(CultureInfo.InvariantCulture), Money(line.NetMinor), Money(line.TaxMinor), Money(line.TotalMinor), line.CostMinor is decimal cost ? Money(cost) : "Restringido", Money(line.GrossNetMinor), Money(line.DiscountMinor), line.Category, line.Size, line.Color, Money(line.NetDiscountMinor), line.Cashier];
        yield return ["FILTROS", "Variante", report.Filter.VariantId?.ToString() ?? "Todas", "Producto", report.Filter.ProductId?.ToString() ?? "Todos", "Categoría", report.Filter.Category, "Talla", report.Filter.Size, "Color", report.Filter.Color, "Ubicación", report.Filter.LocationId?.ToString() ?? "Todas"];
        yield return ["ALCANCE DE COBROS", "Período y cajero; los flujos de caja no se atribuyen a producto, talla, color ni ubicación de venta."];
        yield return ["RESUMEN", "Ventas", Money(report.SalesMinor), "Devoluciones", Money(report.ReturnsMinor), "Neto", Money(report.NetMinor), "Impuesto", Money(report.TaxMinor)];
        yield return ["COBROS", "Anticipos netos", Money(report.DepositsMinor), "Emisiones regalo", Money(report.GiftIssuesMinor)];
        yield return ["UNIDADES", "Vendidas", report.SoldUnits.ToString(CultureInfo.InvariantCulture), "Devueltas", report.ReturnedUnits.ToString(CultureInfo.InvariantCulture), "Bruto sin impuesto neto de devoluciones", Money(report.GrossNetMinor), "Descuento etiqueta neto", Money(report.DiscountsMinor)];
        foreach (var tender in report.TenderNet) yield return ["COBRO", tender.Key.ToString(), Money(tender.Value)];
    }
    private static IEnumerable<string[]> InventoryRows(InventoryReport report)
    {
        string Cost(decimal? value) => value is decimal amount ? (amount / Domain.CatalogRules.Factor(report.Scale)).ToString($"F{report.Scale + 6}", CultureInfo.InvariantCulture) : "Restringido";
        yield return ["INVENTARIO", report.Filter.From.ToString("yyyy-MM-dd"), report.Filter.To.ToString("yyyy-MM-dd"), "Sucursal", report.BranchId.ToString(), "Costo promedio vigente a", report.GeneratedUtc.ToString("O")];
        yield return ["SKU", "Prenda", "Categoría", "Talla", "Color", "Ubicación", "Condición", "Apertura", "Cierre", "Reservado", "Disponible", "Tránsito", "Mínimo", "Entradas", "Salidas", "Vendido neto", "Rotación unidades", "Costo promedio actual", "Valor cierre a costo actual"];
        foreach (var row in report.Rows) yield return [row.Sku, row.Name, row.Category, row.Size, row.Color, row.Location, row.Condition.ToString(), row.OpeningQuantity.ToString(CultureInfo.InvariantCulture), row.ClosingQuantity.ToString(CultureInfo.InvariantCulture), row.Reserved.ToString(CultureInfo.InvariantCulture), row.Available.ToString(CultureInfo.InvariantCulture), row.Transit.ToString(CultureInfo.InvariantCulture), row.Minimum.ToString(CultureInfo.InvariantCulture), row.IncomingUnits.ToString(CultureInfo.InvariantCulture), row.OutgoingUnits.ToString(CultureInfo.InvariantCulture), row.NetSoldUnits.ToString(CultureInfo.InvariantCulture), row.Turnover?.ToString("F6", CultureInfo.InvariantCulture) ?? "Sin base", Cost(row.CurrentAverageCostMinor), Cost(row.ClosingValueAtCurrentCostMinor)];
        yield return ["LIBRO DE INVENTARIO", "UTC", "Operación", "Variante", "Ubicación", "Condición", "Cantidad", "Reserva", "Tránsito", "Costo micros", "Tipo", "Motivo", "Documento", "Actor"];
        foreach (var move in report.Ledger) yield return [move.Id.ToString(), move.OccurredUtc.ToString("O"), move.OperationId.ToString(), move.VariantId.ToString(), move.LocationId.ToString(), move.Condition.ToString(), move.QuantityDelta.ToString(CultureInfo.InvariantCulture), move.ReservedDelta.ToString(CultureInfo.InvariantCulture), move.TransitDelta.ToString(CultureInfo.InvariantCulture), move.UnitCostMicros.ToString(CultureInfo.InvariantCulture), move.Kind, move.Reason, move.Reference, move.UserId.ToString()];
    }
    private static IEnumerable<string[]> PurchaseRows(IReadOnlyList<PurchaseReportRow> rows, int scale)
    {
        yield return ["COMPRAS", "Proveedor", "UTC creación", "Estado", "SKU", "Pedido", "Recibido", "Devuelto", "Pendiente", "Costo unitario neto"];
        foreach (var row in rows) yield return [row.Id.ToString(), row.Supplier, row.CreatedUtc.ToString("O"), row.Status.ToString(), row.Sku, row.Ordered.ToString(CultureInfo.InvariantCulture), row.Received.ToString(CultureInfo.InvariantCulture), row.Returned.ToString(CultureInfo.InvariantCulture), row.Pending.ToString(CultureInfo.InvariantCulture), row.NetUnitCostMinor is decimal cost ? (cost / Domain.CatalogRules.Factor(scale)).ToString($"F{scale + 6}", CultureInfo.InvariantCulture) : "Restringido"];
    }
    private static IEnumerable<string[]> ShiftRows(IReadOnlyList<ShiftReportRow> shifts, int scale)
    {
        string Money(long minor) => (minor / Domain.CatalogRules.Factor(scale)).ToString($"F{scale}", CultureInfo.InvariantCulture);
        yield return ["CIERRES", "Fecha operativa", "Cajero", "Caja", "Fondo", "Esperado", "Contado", "Diferencia", "Cierre UTC", "Motivo"];
        foreach (var row in shifts) yield return [row.Id.ToString(), row.BusinessDate.ToString("yyyy-MM-dd"), row.Cashier, row.RegisterId.ToString(), Money(row.OpeningMinor), Money(row.ExpectedMinor), Money(row.CountedMinor), Money(row.DifferenceMinor), row.ClosedUtc.ToString("O"), row.Reason];
    }
    private static IEnumerable<string[]> GroupRows(OperationsReport report, ReportGrouping grouping)
    {
        string Money(decimal minor) => (minor / Domain.CatalogRules.Factor(report.Scale)).ToString($"F{report.Scale}", CultureInfo.InvariantCulture);
        yield return ["AGRUPACIÓN", grouping.ToString(), "Moneda", report.Currency];
        yield return ["Grupo", "Unidades netas", "Bruto sin impuesto", "Descuento etiqueta", "Descuento sin impuesto", "Neto sin impuesto", "Impuesto", "Total", "Costo", "Utilidad bruta"];
        foreach (var row in ReportGroups.Create(report, grouping)) yield return [row.Group, row.Quantity.ToString(CultureInfo.InvariantCulture), Money(row.GrossNetMinor), Money(row.DiscountsMinor), Money(row.GrossNetMinor - row.NetMinor), Money(row.NetMinor), Money(row.TaxMinor), Money(row.TotalMinor), row.CostMinor is decimal cost ? Money(cost) : "Restringido", row.GrossProfitMinor is decimal profit ? Money(profit) : "Restringido"];
    }
    private static void WritePdf(string path, IEnumerable<string[]> rows)
    {
        // PDF 1.4 con fuente estándar y offsets calculados sobre los bytes realmente escritos.
        var lines = rows.Select(row => string.Join(" | ", row)).SelectMany(line => Chunk(line, 105)).ToArray();
        var pages = lines.Chunk(46).ToArray(); var objects = new List<byte[]>();
        byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);
        objects.Add(Bytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Bytes($"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', Enumerable.Range(0, pages.Length).Select(index => $"{4 + index * 2} 0 R"))}] >>"));
        objects.Add(Bytes("<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>"));
        foreach (var page in pages)
        {
            var contentId = objects.Count + 2;
            objects.Add(Bytes($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 595] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>"));
            var body = new StringBuilder("BT /F1 7 Tf 30 565 Td 11 TL\n");
            foreach (var line in page) body.Append('(').Append(line.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)).Append(") Tj T*\n");
            body.Append("ET"); var data = Bytes(body.ToString());
            objects.Add(Bytes($"<< /Length {data.Length} >>\nstream\n").Concat(data).Concat(Bytes("\nendstream")).ToArray());
        }
        using var stream = File.Create(path); stream.Write(Bytes("%PDF-1.4\n")); var offsets = new List<long>();
        for (var index = 0; index < objects.Count; index++) { offsets.Add(stream.Position); stream.Write(Bytes($"{index + 1} 0 obj\n")); stream.Write(objects[index]); stream.Write(Bytes("\nendobj\n")); }
        var xref = stream.Position; stream.Write(Bytes($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets) stream.Write(Bytes(offset.ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n"));
        stream.Write(Bytes($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
    }
    private static IEnumerable<string> Chunk(string value, int length)
    { for (var offset = 0; offset < value.Length; offset += length) yield return value.Substring(offset, Math.Min(length, value.Length - offset)); }
}
