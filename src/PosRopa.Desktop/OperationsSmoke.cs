using System.IO;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

public partial class MainWindow
{
    private async Task<IReadOnlyList<string>> RunOperationsSmokeAsync(string directory, Action<string> capture)
    {
        var checks = new List<string>(); var adapter = new PosOperationsUiAdapter(_service);
        var item = _service.SearchCatalog().Single(row => row.Sku == "CAM-001-M-NEG");
        _service.SaveVariant(item.VariantId, item.VariantVersion, new(item.Sku, item.Size, item.SizeOrder, item.Color, item.Unit, 100m, 20m, 2, "demo-sin-impuesto", item.Barcodes));
        var location = _service.GetInventoryLocations().Single(row => row.Kind == "Mostrador").Id;
        adapter.AdjustInventory(new(Guid.NewGuid(), item.VariantId, location, 10, 20m, "Apertura del ensayo operativo", false));
        var supplier = _service.CreateSupplier(Guid.NewGuid(), new("Proveedor del ensayo"));
        var order = _service.CreatePurchaseOrder(new(Guid.NewGuid(), supplier.Id, [new(item.VariantId, 10, 32m)]));
        var received = _service.ReceivePurchase(new(Guid.NewGuid(), order.Id, order.Version, location, [new(order.Lines[0].Id, 6)], "Recepción parcial demo"));
        Check(received.Lines[0].Pending == 4, "Compra de diez: recepción seis, pendientes cuatro");
        adapter.OpenShift(Guid.NewGuid(), 50m);
        Navigate("operations"); checks.AddRange(await _operations.RunDraftSmokeAsync());
        var beforeScan = _service.GetInventory().Single(row => row.VariantId == item.VariantId && row.LocationId == location && row.Condition == InventoryCondition.Salable).Quantity;
        var scanned = await _operations.RunScannedSaleSmokeAsync(item.Barcodes[0].Code, location, 200m);
        var scannedSale = _service.GetSale(scanned.Id);
        var afterScan = _service.GetInventory().Single(row => row.VariantId == item.VariantId && row.LocationId == location && row.Condition == InventoryCondition.Salable).Quantity;
        Check(scannedSale.Lines.Single().VariantId == item.VariantId && scannedSale.Lines.Single().Quantity == 2 && afterScan == beforeScan - 2, "Dos lecturas de camiseta M negra cobradas: dos unidades y stock menos dos");
        var operation = Guid.NewGuid();
        var request = new UiSaleRequest(operation, location, [new(item.VariantId, 1)], 0, 80m, 40m, 0, "COMPROBANTE-DEMO", null, "", 0);
        var sale = adapter.ConfirmSale(request); var repeated = adapter.ConfirmSale(request);
        Check(sale.Id == repeated.Id && sale.Total == 100m && sale.Change == 20m, "Venta mixta y reintento: un ticket de cien, cambio veinte");
        _operations.Refresh(); _operations.SelectPage("sales"); capture("11-venta-operativa.png");
        var full = _service.GetSale(sale.Id);
        var refund = _service.ReturnSale(new(Guid.NewGuid(), sale.Id, [new(full.Lines[0].Id, 1, StockDisposition.Damaged)], TenderKind.StoreCredit, "Prenda dañada en ensayo"));
        Check(refund.CreditId is not null && _service.GetInventory().Any(row => row.VariantId == item.VariantId && row.Condition == InventoryCondition.Damaged && row.Quantity == 1), "Devolución dañada: crédito trazable y stock no vendible");
        var customer = _service.SaveCustomer(Guid.NewGuid(), new(Guid.Empty, "Cliente del ensayo", "", "", "", "", "", true, DateTimeOffset.MinValue));
        var layaway = _service.CreateLayaway(Guid.NewGuid(), customer.Id, location, [new(item.VariantId, 1)], DateTimeOffset.UtcNow.AddDays(30), 2000);
        var delivered = _service.CompleteLayaway(Guid.NewGuid(), layaway.Id, [new(TenderKind.Cash, 8000, 8000)]);
        Check(delivered.TotalMinor == 10000 && delivered.Payments.Single(payment => payment.Kind == TenderKind.Deposit).AppliedMinor == 2000, "Apartado de cien: anticipo veinte, entrega ochenta y una salida física");
        adapter.IssueGift(Guid.NewGuid(), 25m, "Regalo de ensayo");
        _operations.Refresh(); _operations.SelectPage("inventory"); capture("12-inventario-operativo.png");
        _operations.SelectPage("customers"); capture("13-clientes-apartados.png");
        var job = _service.PrintTicket(Guid.NewGuid(), sale.Id, false, "Original del ensayo");
        Check(job.State == "Simulated", "Ticket histórico enviado al adaptador simulado");
        _service.PrintTicket(Guid.NewGuid(), sale.Id, true, "Copia del ensayo sin movimiento de cajón");
        var date = _service.ListShifts().First().Shift.BusinessDate;
        var report = _service.GetOperationsReport(new(date, date));
        foreach (var extension in new[] { "csv", "xlsx", "pdf" })
        {
            var filter = new InventoryReportFilter(date, date);
            var path = Path.Combine(directory, "reporte-operativo." + extension); new OperationsReportExporter().Write(path, report, _service.GetInventoryReport(filter), _service.GetPurchaseReport(filter));
            Check(new FileInfo(path).Length > 100, "Reporte generado: " + extension);
        }
        var expected = report.TenderNet.GetValueOrDefault(TenderKind.Cash) + 5000;
        var count = _service.SubmitCashCount(Guid.NewGuid(), expected, "Conteo del ensayo", "Arqueo de control");
        var closed = _service.CloseShift(Guid.NewGuid(), count.Id, "Cierre del ensayo");
        Check(closed.ExpectedMinor == expected && closed.CountedMinor == expected, "Arqueo conciliado y turno cerrado");
        _operations.Refresh(); _operations.SelectPage("cash"); capture("14-caja-cerrada.png");
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_service.DatabasePath)!, ".."));
        var backupPath = Path.Combine(directory, "respaldo-operativo-" + Guid.NewGuid().ToString("N") + ".zip");
        _service.AuthorizeBackup(); var backup = new DatabaseBackup(); var original = backup.Create(_service.DatabasePath, Path.Combine(root, "images"), backupPath);
        var restored = backup.RestoreOffline(backupPath, Path.Combine(directory, "restaurado-" + Guid.NewGuid().ToString("N")));
        Check(original.Manifest.TableRows.OrderBy(pair => pair.Key).SequenceEqual(restored.Manifest.TableRows.OrderBy(pair => pair.Key)), "Respaldo con base abierta restaurado: mismos conteos verificados");
        return checks;
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks.Add(message); }
    }
}
