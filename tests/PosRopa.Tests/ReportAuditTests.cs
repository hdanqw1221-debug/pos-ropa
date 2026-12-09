using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class ReportAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaReportAudit", Guid.NewGuid().ToString("N"));
    private readonly SqlitePosStore _store;
    private readonly PosService _service;
    private readonly CatalogItem _a, _b;
    private readonly Guid _location;
    private readonly DateOnly _date;
    private const string Password = "Prueba-Reporte-Ficticio-123";
    public ReportAuditTests()
    {
        _store = new(Path.Combine(_root, "data", "posropa.db")); _service = new(_store, new Hasher()); _service.Initialize();
        _service.Setup(new("Auditoría reportes", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Administrador", Password));
        _service.Login("admin", Password);
        _service.SaveCommercePolicy(new(), [new("demo-sin-impuesto", 0, TaxMode.Exempt), new("IVA19", 1900, TaxMode.Included)]);
        _a = _service.CreateMatrix(new(new("IVA", "Camiseta IVA", "Camisetas"), ["M"], ["Negro"], 119m, 20m))[0];
        _service.SaveVariant(_a.VariantId, _a.VariantVersion, new(_a.Sku, _a.Size, _a.SizeOrder, _a.Color, _a.Unit, 119m, 20m, 0, "IVA19", _a.Barcodes));
        _b = _service.CreateMatrix(new(new("EX", "Pantalón exento", "Pantalones"), ["L"], ["Azul"], 50m, 10m))[0];
        _location = _service.GetInventoryLocations()[0].Id;
        foreach (var item in new[] { _a, _b }) _service.AdjustStock(new(Guid.NewGuid(), item.VariantId, _location, InventoryCondition.Salable, 10, 0, "Apertura de prueba", 20m));
        _date = _service.OpenShift(Guid.NewGuid(), 100000).BusinessDate;
    }
    private SaleRecord MixedSale()
    {
        var draft = new SaleRequest(Guid.NewGuid(), _location, [new(_a.VariantId, 1, 1190), new(_b.VariantId, 1)], []);
        var quote = _service.QuoteSale(draft); Assert.Equal(15710, quote.TotalMinor);
        return _service.ConfirmSale(draft with { Payments = [new(TenderKind.Cash, quote.TotalMinor, quote.TotalMinor)] });
    }
    [Fact]
    public void ProductFiltersReconcileHistoricalDiscountedLinesAndReturnsWithoutAttributingCashToSku()
    {
        var sale = MixedSale();
        var report = _service.GetOperationsReport(new(_date, _date, VariantId: _a.VariantId, Category: "Camisetas", Size: "M", Color: "Negro", LocationId: _location));
        var line = Assert.Single(report.Lines); Assert.Equal(9000, report.NetMinor); Assert.Equal(1710, report.TaxMinor); Assert.Equal(10710, report.SalesMinor);
        Assert.Equal(10000, line.GrossNetMinor); Assert.Equal(1190, line.DiscountMinor); Assert.Equal(1000, line.NetDiscountMinor);
        Assert.Equal(15710, report.TenderNet[TenderKind.Cash]);
        var returned = _service.ReturnSale(new(Guid.NewGuid(), sale.Id, [new(sale.Lines[0].Id, 1, StockDisposition.Salable)], TenderKind.Cash, "Retorno de prueba"));
        report = _service.GetOperationsReport(report.Filter); Assert.Equal(10710, report.ReturnsMinor); Assert.Equal(0, report.NetMinor); Assert.Equal(0, report.TaxMinor); Assert.Equal(0, report.CostMinor);
        Assert.Equal(5000, report.TenderNet[TenderKind.Cash]); Assert.Equal(2, report.Lines.Count);
        var detail = _service.GetReportDocument(returned.Id); Assert.Equal(sale.Id, detail.OriginalSaleId); Assert.Equal(-10710, Assert.Single(detail.Payments).AmountMinor);
        Assert.Equal(-9000, Assert.Single(detail.Lines).NetMinor);
    }
    [Fact]
    public void EveryGroupingKeepsTheAuthorizedTotalsAndDimensionFiltersSelectOnlyMatchingLines()
    {
        MixedSale(); var full = _service.GetOperationsReport(new(_date, _date));
        foreach (var grouping in Enum.GetValues<ReportGrouping>())
        {
            var grouped = ReportGroups.Create(full, grouping); Assert.Equal(full.NetMinor, grouped.Sum(row => row.NetMinor));
            Assert.Equal(full.CostMinor, grouped.Sum(row => row.CostMinor)); Assert.Equal(full.GrossProfitMinor, grouped.Sum(row => row.GrossProfitMinor));
            Assert.Equal(15710, grouped.Sum(row => row.TotalMinor));
        }
        var category = _service.GetOperationsReport(new(_date, _date, ProductId: _b.ProductId));
        Assert.Equal(5000, category.NetMinor); Assert.Equal(_b.Sku, Assert.Single(category.Lines).Sku);
        Assert.Empty(_service.GetOperationsReport(new(_date, _date, LocationId: Guid.NewGuid())).Lines);
        Assert.Empty(_service.GetOperationsReport(new(_date, _date, CashierId: Guid.NewGuid())).Lines);
    }
    [Fact]
    public void ReportReaderWithoutSellCanOpenDetailsButNeverReceivesCostsOrExportsAStaleCostSnapshot()
    {
        var sale = MixedSale(); _service.CreateUser(new("lector", "Lector de reportes", UserRole.Supervisor, Password));
        Sql("DELETE FROM RolePermissions WHERE Role='Supervisor' AND Permission IN ('ventas.cobrar','costos.consultar')");
        var reader = new PosService(_store, new Hasher()); reader.Login("lector", Password);
        var report = reader.GetOperationsReport(new(_date, _date)); Assert.Null(report.CostMinor); Assert.Null(report.GrossProfitMinor);
        Assert.All(reader.GetReportDocument(sale.Id).Lines, line => Assert.Null(line.CostMinor));
        Assert.All(ReportGroups.Create(report, ReportGrouping.Category), row => { Assert.Null(row.CostMinor); Assert.Null(row.GrossProfitMinor); });
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => reader.AuthorizeReportExport(true)).Code); reader.AuthorizeReportExport(false);
        Assert.NotEmpty(reader.GetReportingOptions().Variants);
    }
    [Fact]
    public void ReportDocumentAndOptionsRequirePermissionsAndNeverCrossAnActiveBranch()
    {
        var sale = MixedSale(); var terminal = _service.RegisterTerminal(Guid.NewGuid(), Guid.NewGuid(), "Otra", "Caja 2", "Terminal 2", [_service.GetSession()!.UserId]);
        var other = new PosService(new SqlitePosStore(_store.DatabasePath, terminal.Id), new Hasher()); other.Login("admin", Password);
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => other.GetReportDocument(sale.Id)).Code);
        _service.CreateUser(new("cajero", "Cajero prueba", UserRole.Cashier, Password)); var cashier = new PosService(_store, new Hasher()); cashier.Login("cajero", Password);
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => cashier.GetReportingOptions()).Code);
        Assert.Equal("forbidden", Assert.Throws<PosException>(() => cashier.GetReportDocument(sale.Id)).Code);
    }
    [Fact]
    public void ShiftReportsKeepOpenCountsBlindAndExportsIncludeClosedEvidenceAndGrouping()
    {
        var sale = MixedSale(); Assert.Empty(_service.GetClosedShiftReport(new(_date, _date)));
        var count = _service.SubmitCashCount(Guid.NewGuid(), 115710, "Conteo ficticio", "Sin diferencia"); _service.CloseShift(Guid.NewGuid(), count.Id, "");
        var filter = new ReportFilter(_date, _date); var shifts = _service.GetClosedShiftReport(filter); var closed = Assert.Single(shifts);
        Assert.Equal(115710, closed.ExpectedMinor); Assert.Equal(0, closed.DifferenceMinor);
        var report = _service.GetOperationsReport(filter); var inventory = _service.GetInventoryReport(new(_date, _date)); var purchases = _service.GetPurchaseReport(new(_date, _date));
        var path = Path.Combine(_root, "cinco-secciones.xlsx"); new OperationsReportExporter().Write(path, report, inventory, purchases, shifts, ReportGrouping.Category);
        using var book = new XLWorkbook(path); Assert.Equal(5, book.Worksheets.Count);
        Assert.Equal("1157.10", book.Worksheet("Cierres").Cell(2, 6).GetString()); Assert.Equal(4, book.Worksheet("Agrupado").LastRowUsed()!.RowNumber());
        Assert.Equal(sale.Id, _service.GetReportDocument(sale.Id).Id);
    }
    [Fact]
    public void InventoryAndPurchaseFiltersValidateRangeAndNullTextInsteadOfFailingUnexpectedly()
    {
        Assert.Equal("validation", Assert.Throws<PosException>(() => _service.GetOperationsReport(null!)).Code);
        Assert.Equal("validation", Assert.Throws<PosException>(() => _service.GetInventoryReport(null!)).Code);
        Assert.Equal("date", Assert.Throws<PosException>(() => _service.GetPurchaseReport(new(_date, _date.AddDays(4000)))).Code);
        Assert.Empty(_service.GetPurchaseReport(new(_date, _date, Category: null!, Size: null!, Color: null!)));
        Assert.All(_service.GetInventoryReport(new(_date, _date, VariantId: _a.VariantId)).Rows, row => Assert.Equal(_a.VariantId, row.VariantId));
    }
    private void Sql(string sql) { using var connection = new SqliteConnection("Data Source=" + _store.DatabasePath); connection.Open(); using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }
    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); var allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaReportAudit")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(_root).StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        Directory.Delete(_root, true);
    }
    private sealed class Hasher : IPasswordHasher
    { public string Hash(string password) => "TEST:" + password; public bool Verify(string password, string encodedHash) => encodedHash == Hash(password); public void SimulateVerification(string password) { } }
}
