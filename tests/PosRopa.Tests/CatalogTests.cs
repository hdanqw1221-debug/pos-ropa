using System.Globalization;
using System.Security.Cryptography;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;
using ZXing;
using ZXing.Common;

namespace PosRopa.Tests;

public sealed class CatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaCatalogTests");
    private readonly string _directory;
    private readonly string _password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
    private readonly SqlitePosStore _store;
    private readonly PosService _service;
    private readonly CatalogFileCodec _files = new();
    private readonly CatalogImageStore _images;
    private readonly Pbkdf2PasswordHasher _hasher = new();
    private static MatrixRequest Matrix => new(new("CAM-001", "Camiseta Demo", "Camisetas", "Marca Demo", "Básicos", "Todo el año"), ["M", "L"], ["Negro", "Blanco"], 50m, 20m, 2);

    public CatalogTests()
    {
        _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        _store = new SqlitePosStore(Path.Combine(_directory, "catalog.db"));
        _images = new CatalogImageStore(Path.Combine(_directory, "images"));
        _service = new(_store, _hasher, images: _images); _service.Initialize();
        _service.Setup(new("Tienda Demo", "Principal", "Caja 01", "Terminal 01", "CO", "COP", 2, "America/Bogota", true, 5, "admin.demo", "Admin Demo", _password));
        _service.Login("admin.demo", _password);
    }
    private PosService Other()
    {
        var service = new PosService(new SqlitePosStore(_store.DatabasePath), _hasher, images: _images);
        service.Login("admin.demo", _password); return service;
    }
    private static PosException Error(string code, Action action)
    {
        var exception = Assert.Throws<PosException>(action); Assert.Equal(code, exception.Code); return exception;
    }
    private static VariantDraft Draft(CatalogItem item) => new(item.Sku, item.Size, item.SizeOrder, item.Color, item.Unit,
        item.Price, item.InitialCost!.Value, item.MinimumStock, item.TaxProfile, item.Barcodes, item.VariantActive);
    private CatalogFileData Edit(CatalogFileData data, int rowIndex, string column, string value)
    {
        var rows = data.Rows.ToArray();
        var cells = rows[rowIndex].Cells.ToDictionary(pair => pair.Key, pair => pair.Value); cells[column] = value;
        rows[rowIndex] = new(rows[rowIndex].Row, cells); return data with { Rows = rows };
    }

    [Fact]
    public void MatrixCreatesFourPersistentVariantsWithExactCodesAndSizeOrder()
    {
        var created = _service.CreateMatrix(Matrix);
        Assert.Equal(4, created.Count); Assert.Equal(4, created.Select(item => item.Sku).Distinct().Count());
        Assert.Equal(4, created.Select(item => (item.Size, item.Color)).Distinct().Count());
        foreach (var item in created) Assert.Equal(item.VariantId, _service.ResolveBarcode(item.Barcodes.Single().Code)!.VariantId);
        Assert.Equal(4, Other().SearchCatalog().Count);
        Assert.Equal(new[] { "M", "L" }, _service.SearchCatalog().Select(item => item.Size).Distinct());
        Assert.Contains(_service.ListAudit(), entry => entry.Action == "catalogo.matriz_creada");
    }

    [Fact]
    public void DuplicateMatrixAndAttributeCollisionsLeaveNoPartialVariants()
    {
        _service.CreateMatrix(Matrix);
        var first = _service.SearchCatalog()[0]; var before = _store.Read(data => data.GetCatalogRevision());
        Error("duplicate_sku", () => _service.CreateMatrix(Matrix, first.ProductId, first.ProductVersion));
        Error("validation", () => _service.CreateMatrix(Matrix with { Product = new("INVALID", "Matriz inválida"), Sizes = ["M", "m"] }));
        Assert.Equal(before, _store.Read(data => data.GetCatalogRevision())); Assert.Equal(4, _service.SearchCatalog().Count);
    }

    [Fact]
    public async Task ConcurrentMatrixCreationCommitsOneModelOnly()
    {
        var other = Other();
        var outcomes = await Task.WhenAll(new[] { _service, other }.Select(service => Task.Run(() =>
        {
            try { service.CreateMatrix(Matrix); return "created"; } catch (PosException exception) { return exception.Code; }
        })));
        Assert.Single(outcomes, outcome => outcome == "created"); Assert.Single(outcomes, outcome => outcome == "duplicate_reference");
        Assert.Equal(4, _service.SearchCatalog().Count);
    }

    [Fact]
    public void SearchCoversAccentsReferenceBrandSkuSizeColorAndCode()
    {
        _service.CreateMatrix(Matrix);
        Assert.Equal(4, _service.SearchCatalog("basicos").Count);
        Assert.Equal(4, _service.SearchCatalog("marca demo").Count);
        Assert.Equal(2, _service.SearchCatalog("negro").Count);
        var item = _service.SearchCatalog()[0]; Assert.Single(_service.SearchCatalog(item.Sku));
        Assert.Single(_service.SearchCatalog(item.Barcodes[0].Code));
    }

    [Fact]
    public void MultipleCodesPreserveLeadingZerosAndRejectBadCheckDigits()
    {
        var first = _service.CreateMatrix(Matrix)[0];
        var codes = new[] { new BarcodeValue("001000000001", BarcodeKind.Code128), new("4006381333931", BarcodeKind.Ean13), new("036000291452", BarcodeKind.UpcA), new("96385074", BarcodeKind.Ean8) };
        _service.SaveVariant(first.VariantId, first.VariantVersion, Draft(first) with { Barcodes = codes });
        foreach (var code in codes) Assert.Equal(first.VariantId, _service.ResolveBarcode(code.Code)!.VariantId);
        Error("validation", () => CatalogRules.Barcode(new("4006381333932", BarcodeKind.Ean13)));
        Error("validation", () => CatalogRules.Barcode(new("036000291453", BarcodeKind.UpcA)));
        Error("validation", () => CatalogRules.Barcode(new(" 001", BarcodeKind.Code128)));
    }

    [Fact]
    public void DuplicateCodesAndSkusCannotBeAssignedThroughEditing()
    {
        var items = _service.CreateMatrix(Matrix); var first = items[0]; var second = items[1];
        Error("duplicate_barcode", () => _service.SaveVariant(second.VariantId, second.VariantVersion, Draft(second) with { Barcodes = first.Barcodes }));
        Error("duplicate_sku", () => _service.SaveVariant(second.VariantId, second.VariantVersion, Draft(second) with { Sku = first.Sku.ToLowerInvariant() }));
        Error("duplicate_attributes", () => _service.SaveVariant(second.VariantId, second.VariantVersion, Draft(second) with { Size = first.Size, Color = first.Color }));
        Assert.Equal(second.Sku, _service.ResolveBarcode(second.Barcodes[0].Code)!.Sku);
    }

    [Fact]
    public void AttributeUniquenessUsesSeparateFieldsRatherThanADelimitedString()
    {
        var items = _service.CreateMatrix(Matrix);
        _service.SaveVariant(items[0].VariantId, items[0].VariantVersion, Draft(items[0]) with { Size = "M|L", Color = "Azul" });
        _service.SaveVariant(items[1].VariantId, items[1].VariantVersion, Draft(items[1]) with { Size = "M", Color = "L|Azul" });
        var first = _service.ResolveBarcode(items[0].Barcodes[0].Code)!;
        var second = _service.ResolveBarcode(items[1].Barcodes[0].Code)!;
        Assert.NotEqual((first.Size, first.Color), (second.Size, second.Color));
        Assert.Equal(4, _service.SearchCatalog().Count);
    }

    [Fact]
    public void StaleEditIsRejectedAndIdentifiersArePreserved()
    {
        var item = _service.CreateMatrix(Matrix)[0];
        _service.SaveVariant(item.VariantId, item.VariantVersion, Draft(item) with { Price = 55.25m });
        Error("catalog_changed", () => _service.SaveVariant(item.VariantId, item.VariantVersion, Draft(item) with { Price = 60m }));
        var next = _service.ResolveBarcode(item.Barcodes[0].Code)!;
        Assert.Equal(item.ProductId, next.ProductId); Assert.Equal(item.VariantId, next.VariantId); Assert.Equal(55.25m, next.Price);
    }

    [Fact]
    public void ArchivingPreservesReferencesAndExcludesBarcodeFromActiveResolution()
    {
        var item = _service.CreateMatrix(Matrix)[0];
        Sql($"CREATE TABLE HistoryReference(VariantId TEXT REFERENCES Variants(Id)); INSERT INTO HistoryReference VALUES('{item.VariantId}');");
        _service.SetCatalogActive(item.VariantId, false, item.VariantVersion, false, "Prueba de archivo");
        Assert.Null(_service.ResolveBarcode(item.Barcodes[0].Code)); Assert.Equal(3, _service.SearchCatalog().Count);
        var archived = _service.SearchCatalog(includeArchived: true).Single(entry => entry.VariantId == item.VariantId);
        Assert.False(archived.VariantActive); Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM HistoryReference"));
        _service.SetCatalogActive(archived.ProductId, true, archived.ProductVersion, false, "Archivar modelo");
        Assert.Empty(_service.SearchCatalog()); Assert.Equal(4, _service.SearchCatalog(includeArchived: true).Count);
    }

    [Theory]
    [InlineData("10", 0, 10L)]
    [InlineData("10.1", 1, 101L)]
    [InlineData("10.12", 2, 1012L)]
    [InlineData("10.123", 3, 10123L)]
    [InlineData("0.0001", 4, 1L)]
    public void MoneyConvertsExactlyForEachScale(string value, int scale, long expected) =>
        Assert.Equal(expected, CatalogRules.ToMinor(decimal.Parse(value, CultureInfo.InvariantCulture), scale, "Precio"));

    [Theory]
    [InlineData("10.001", 2)]
    [InlineData("-1", 2)]
    [InlineData("79228162514264337593543950335", 4)]
    public void InvalidMoneyNeverRoundsOrOverflowsSilently(string value, int scale) =>
        Error("validation", () => CatalogRules.ToMinor(decimal.Parse(value, CultureInfo.InvariantCulture), scale, "Precio"));

    [Fact]
    public void CurrencyAndScaleCannotChangeAfterCreatingCatalog()
    {
        _service.CreateMatrix(Matrix);
        Error("currency_in_use", () => _service.UpdateSettings(new("Demo", "Principal", "Caja 01", "Terminal 01", "CO", "USD", 2, "America/Bogota", true, 5)));
        Assert.Equal("COP", _service.GetPublicProfile()!.CurrencyCode);
    }

    [Fact]
    public void CashierCanReadWithoutCostsButCannotManageImportExportOrLabels()
    {
        var first = _service.CreateMatrix(Matrix)[0];
        _service.CreateUser(new("cajero.demo", "Cajero Demo", UserRole.Cashier, _password));
        _service.Logout(); _service.Login("cajero.demo", _password);
        Assert.All(_service.SearchCatalog(), item => Assert.Null(item.InitialCost));
        Assert.Null(_service.ResolveBarcode(first.Barcodes[0].Code)!.InitialCost);
        Error("forbidden", () => _service.CreateMatrix(Matrix));
        Error("forbidden", () => _service.SaveVariant(first.VariantId, first.VariantVersion, Draft(first)));
        Error("forbidden", () => _service.SetCatalogActive(first.VariantId, false, first.VariantVersion, false, "Intento"));
        Error("forbidden", () => _service.PreviewCatalogImport(_files.ReadTemplate(), CatalogImportMode.CreateOnly));
        Error("forbidden", () => _service.GetCatalogForExport());
        Error("forbidden", () => _service.GetLabels([first.VariantId]));
    }

    [Fact]
    public void PreviewShowsRowAndColumnErrorsWithoutWritingAnything()
    {
        var file = Edit(_files.ReadTemplate(), 1, "precio", "1.001");
        file = Edit(file, 2, "codigo", "Ean13:4006381333932");
        var before = _store.Read(data => data.GetCatalogRevision());
        var preview = _service.PreviewCatalogImport(file, CatalogImportMode.CreateOnly);
        Assert.False(preview.CanApply); Assert.Contains(preview.Issues, issue => issue.Row == 3 && issue.Column == "precio");
        Assert.Contains(preview.Issues, issue => issue.Row == 4 && issue.Column == "codigo");
        Error("import_expired", () => _service.ApplyCatalogImport(preview.Token));
        Assert.Empty(_service.SearchCatalog()); Assert.Equal(before, _store.Read(data => data.GetCatalogRevision()));
    }

    [Fact]
    public void BatchDuplicatesAreReportedOnTheirRows()
    {
        var file = Edit(_files.ReadTemplate(), 1, "codigo", "Code128:001000000001");
        var preview = _service.PreviewCatalogImport(file, CatalogImportMode.CreateOnly);
        Assert.Contains(preview.Issues, issue => issue.Row == 3 && issue.Column == "codigo");
        file = Edit(_files.ReadTemplate(), 1, "sku", "CAM-001-M-NEG");
        Assert.Contains(_service.PreviewCatalogImport(file, CatalogImportMode.CreateOnly).Issues, issue => issue.Row == 3 && issue.Column == "sku");
    }

    [Fact]
    public void ImportIsAtomicAndIdempotentEvenAfterServiceRestart()
    {
        var preview = _service.PreviewCatalogImport(_files.ReadTemplate(), CatalogImportMode.CreateOnly);
        Assert.True(preview.CanApply, string.Join(";", preview.Issues));
        var result = _service.ApplyCatalogImport(preview.Token); Assert.Equal(new(6, 0), result);
        Assert.Equal(result, _service.ApplyCatalogImport(preview.Token));
        Assert.Equal(result, Other().ApplyCatalogImport(preview.Token));
        Assert.Equal(6, _service.SearchCatalog().Count);
        Assert.Single(_service.ListAudit(), entry => entry.Action == "catalogo.importado");
    }

    [Fact]
    public void CreateOnlyDoesNotOverwriteAndUpdateModeUsesSku()
    {
        var file = _files.ReadTemplate();
        _service.ApplyCatalogImport(_service.PreviewCatalogImport(file, CatalogImportMode.CreateOnly).Token);
        var before = _service.ResolveBarcode("001000000001")!;
        file = Edit(file, 0, "precio", "42.25");
        Assert.False(_service.PreviewCatalogImport(file, CatalogImportMode.CreateOnly).CanApply);
        var preview = _service.PreviewCatalogImport(file, CatalogImportMode.CreateAndUpdate);
        Assert.True(preview.CanApply, string.Join(";", preview.Issues));
        Assert.Equal(new(0, 6), _service.ApplyCatalogImport(preview.Token));
        var after = _service.ResolveBarcode("001000000001")!; Assert.Equal(before.VariantId, after.VariantId); Assert.Equal(42.25m, after.Price);
    }

    [Fact]
    public void ChangedCatalogMakesPreviewStaleWithoutPartialImport()
    {
        var preview = _service.PreviewCatalogImport(_files.ReadTemplate(), CatalogImportMode.CreateOnly);
        Other().CreateMatrix(Matrix with { Product = new("OTHER", "Otro modelo") });
        Error("preview_stale", () => _service.ApplyCatalogImport(preview.Token));
        Assert.Equal(4, _service.SearchCatalog().Count); Assert.Null(_service.ResolveBarcode("001000000001"));
    }

    [Fact]
    public void FailedImportAuditRollsBackProductsCodesRevisionAndRetryRecord()
    {
        var preview = _service.PreviewCatalogImport(_files.ReadTemplate(), CatalogImportMode.CreateOnly);
        var revision = _store.Read(data => data.GetCatalogRevision());
        Sql("CREATE TRIGGER FailCatalog BEFORE INSERT ON Audit WHEN NEW.Action='catalogo.importado' BEGIN SELECT RAISE(ABORT,'forced'); END;");
        Error("database_constraint", () => _service.ApplyCatalogImport(preview.Token));
        Assert.Empty(_service.SearchCatalog()); Assert.Equal(revision, _store.Read(data => data.GetCatalogRevision()));
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM Products")); Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM CatalogImports"));
        Sql("DROP TRIGGER FailCatalog"); Assert.Equal(6, _service.ApplyCatalogImport(preview.Token).Created);
    }

    [Fact]
    public void LogoutInvalidatesAnUnconfirmedPreview()
    {
        var preview = _service.PreviewCatalogImport(_files.ReadTemplate(), CatalogImportMode.CreateOnly);
        _service.Logout(); _service.Login("admin.demo", _password);
        Error("import_expired", () => _service.ApplyCatalogImport(preview.Token)); Assert.Empty(_service.SearchCatalog());
    }

    [Theory]
    [InlineData(".csv")]
    [InlineData(".xlsx")]
    public void FilesRoundTripAccentsQuotesLeadingZerosAndFourDecimalMoney(string extension)
    {
        _service.UpdateSettings(new("Demo", "Principal", "Caja 01", "Terminal 01", "CO", "COP", 4, "America/Bogota", true, 5));
        var matrix = Matrix with { Product = Matrix.Product with { Name = "Camiseta \"Luna\", azul" }, Price = 25.1234m, InitialCost = 10.0001m };
        var first = _service.CreateMatrix(matrix)[0];
        _service.SaveVariant(first.VariantId, first.VariantVersion, Draft(first) with { Barcodes = [new("001000000001", BarcodeKind.Code128), new("ABC:123", BarcodeKind.Code128)] });
        var path = Path.Combine(_directory, "catalog" + extension);
        _files.Write(path, _service.GetCatalogForExport(), 4);
        var file = _files.Read(path); Assert.Empty(file.Issues);
        var preview = _service.PreviewCatalogImport(file, CatalogImportMode.CreateAndUpdate);
        Assert.True(preview.CanApply, string.Join(";", preview.Issues)); _service.ApplyCatalogImport(preview.Token);
        var after = _service.ResolveBarcode("001000000001")!;
        Assert.Equal(matrix.Product.Name, after.Name); Assert.Equal(25.1234m, after.Price); Assert.Equal(10.0001m, after.InitialCost);
        Assert.NotNull(_service.ResolveBarcode("ABC:123"));
    }

    [Fact]
    public void ExcelNumericIdentifierAndFormulasAreRejectedBeforeImport()
    {
        var path = Path.Combine(_directory, "template.xlsx"); _files.WriteTemplate(path);
        using (var workbook = new XLWorkbook(path))
        {
            var sheet = workbook.Worksheet(1); Assert.Equal(XLDataType.Text, sheet.Cell(2, 10).DataType);
            sheet.Cell(2, 10).Value = 1000000001d; sheet.Cell(3, 1).FormulaA1 = "1+1";
            workbook.Save();
        }
        var file = _files.Read(path);
        Assert.Contains(file.Issues, issue => issue.Row == 2 && issue.Column == "codigo");
        Assert.Contains(file.Issues, issue => issue.Row == 3 && issue.Column == "producto");
        Assert.False(_service.PreviewCatalogImport(file, CatalogImportMode.CreateOnly).CanApply);
    }

    [Fact]
    public void ExcelExportsFormulaLikeNamesAsLiteralTextAndCsvOffersSafeAlternative()
    {
        _service.CreateMatrix(Matrix with { Product = Matrix.Product with { Name = "=1+1" } });
        var path = Path.Combine(_directory, "safe.xlsx"); _files.Write(path, _service.GetCatalogForExport(), 2);
        using (var workbook = new XLWorkbook(path)) { Assert.False(workbook.Worksheet(1).Cell(2, 1).HasFormula); Assert.Equal("=1+1", workbook.Worksheet(1).Cell(2, 1).GetString()); }
        var csv = Path.Combine(_directory, "unsafe.csv"); Error("export_file", () => _files.Write(csv, _service.GetCatalogForExport(), 2)); Assert.False(File.Exists(csv));
    }

    [Fact]
    public void CsvMalformedRowsAndMissingHeadersHaveUsefulLocations()
    {
        var path = Path.Combine(_directory, "invalid.csv"); File.WriteAllText(path, "producto,referencia\n\"sin cerrar\n");
        var file = _files.Read(path);
        Assert.Contains(file.Issues, issue => issue.Row == 1 && issue.Column == "codigo");
        Assert.Contains(file.Issues, issue => issue.Column == "fila");
    }

    [Theory]
    [InlineData(BarcodeKind.Code128, "001000000001")]
    [InlineData(BarcodeKind.Ean13, "4006381333931")]
    [InlineData(BarcodeKind.Ean8, "96385074")]
    [InlineData(BarcodeKind.UpcA, "036000291452")]
    public void GeneratedBarcodeCanBeDecodedByItsDeclaredFormat(BarcodeKind kind, string code)
    {
        var image = new ZxingBarcodeRenderer().Render(new(code, kind), 500, 150);
        var format = kind switch { BarcodeKind.Code128 => BarcodeFormat.CODE_128, BarcodeKind.Ean13 => BarcodeFormat.EAN_13, BarcodeKind.Ean8 => BarcodeFormat.EAN_8, _ => BarcodeFormat.UPC_A };
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { TryHarder = true, PossibleFormats = [format] } };
        var result = reader.Decode(new RGBLuminanceSource(image.Bgra, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.BGRA32));
        Assert.NotNull(result); Assert.Equal(code, result.Text);
    }

    [Fact]
    public void BarcodeIsNotSilentlyCompressedToFitASmallLabel()
    {
        Error("label_size", () => new ZxingBarcodeRenderer().Render(new(new string('A', 64), BarcodeKind.Code128), 80, 60));
    }

    [Fact]
    public void ExportAndReimportPreservesTheArchivedModelState()
    {
        var first = _service.CreateMatrix(Matrix)[0];
        _service.SetCatalogActive(first.ProductId, true, first.ProductVersion, false, "Modelo archivado");
        var path = Path.Combine(_directory, "archived.xlsx"); _files.Write(path, _service.GetCatalogForExport(), 2);
        var file = _files.Read(path); Assert.All(file.Rows, row => Assert.Equal("0", row.Cells["modelo_activo"]));
        var preview = _service.PreviewCatalogImport(file, CatalogImportMode.CreateAndUpdate);
        Assert.True(preview.CanApply, string.Join(";", preview.Issues)); _service.ApplyCatalogImport(preview.Token);
        Assert.Empty(_service.SearchCatalog()); Assert.Equal(4, _service.SearchCatalog(includeArchived: true).Count);
    }

    [Fact]
    public void LabelSettingsPersistAndInvalidDimensionsAreRejected()
    {
        var settings = new LabelSettings(80, 50, 3, 300, ShowSku: false, ShowPrice: false);
        _service.SaveLabelSettings(settings); Assert.Equal(settings, Other().GetLabelSettings());
        Error("label_size", () => _service.SaveLabelSettings(settings with { WidthMm = double.NaN }));
        Error("label_size", () => _service.SaveLabelSettings(settings with { MarginMm = 30 }));
        Assert.Equal(settings, _service.GetLabelSettings());
    }

    [Fact]
    public void ImagesAreCopiedByContentAndUnsafeKeysCannotEscapeTheStore()
    {
        var item = _service.CreateMatrix(Matrix)[0]; var source = Path.Combine(_directory, "source.png");
        File.WriteAllBytes(source, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j9lcAAAAASUVORK5CYII="));
        _service.AttachProductImage(item.ProductId, item.ProductVersion, source); File.Delete(source);
        var updated = _service.SearchCatalog()[0]; Assert.NotNull(updated.ImageKey); Assert.True(File.Exists(_images.Resolve(updated.ImageKey)));
        Assert.Null(_images.Resolve("../source.png"));
        Assert.Equal(item.ProductId, updated.ProductId);
    }

    [Fact]
    public void MigrationFromVersionTwoPreservesExistingMasterDataAndCredentials()
    {
        var path = Path.Combine(_directory, "v2.db"); var old = new SqlitePosStore(path); old.ApplyMigrations(2);
        var oldService = new PosService(old, _hasher); oldService.Setup(new("Demo", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 5, "admin.demo", "Admin", _password));
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO Products(Id,Reference,Name) VALUES('00000000-0000-0000-0000-000000000001','OLD','Modelo anterior'); INSERT INTO Variants(Id,ProductId,Sku,Size,Color,PriceMinor,InitialCostMinor) VALUES('00000000-0000-0000-0000-000000000002','00000000-0000-0000-0000-000000000001','OLD-M','M','Negro',5000,2000); INSERT INTO Barcodes VALUES('00123','00000000-0000-0000-0000-000000000002','Code128');";
            command.ExecuteNonQuery();
        }
        old.Migrate(); oldService.Login("admin.demo", _password);
        var item = oldService.ResolveBarcode("00123")!; Assert.Equal(50m, item.Price); Assert.Equal(0, item.VariantVersion); Assert.Equal(8, oldService.GetDiagnostics().SchemaVersion);
    }

    private void Sql(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _store.DatabasePath, ForeignKeys = true }.ToString());
        connection.Open(); using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }
    private object? Scalar(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_store.DatabasePath}"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = sql; return command.ExecuteScalar();
    }
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        var target = Path.GetFullPath(_directory); var allowed = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
        if (!target.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Carpeta de prueba fuera de su raíz.");
        Directory.Delete(target, recursive: true);
    }
}
