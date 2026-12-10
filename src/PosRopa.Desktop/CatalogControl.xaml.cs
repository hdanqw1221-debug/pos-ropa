using System.Globalization;
using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using ZXing;
using ZXing.Common;

namespace PosRopa.Desktop;

/// <summary>Catálogo, formularios, revisión de importación y etiquetas; las reglas se ejecutan en PosService.</summary>
public partial class CatalogControl : UserControl
{
    private readonly PosService _service;
    private readonly ICatalogFileCodec _files = new CatalogFileCodec();
    private readonly ICatalogImageStore _images;
    private readonly WpfLabelRenderer _labels = new(new ZxingBarcodeRenderer());
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private Dictionary<Guid, string> _stockSummaries = [];
    private CatalogItem? _selected;
    private CatalogImportPreview? _preview;
    private int _scale = 2;
    private bool _ready;
    private bool _labelSettingsLoaded;

    public CatalogControl(PosService service, ICatalogImageStore images, Func<Action, Action?, string?, Task<bool>> run)
    {
        InitializeComponent();
        _service = service; _images = images; _run = run; _ready = true;
    }

    public void Refresh()
    {
        var selectedId = _selected?.VariantId;
        var items = _service.SearchCatalog(SearchBox.Text, ArchivedCheck.IsChecked == true);
        var profile = _service.GetPublicProfile()!; _scale = profile.CurrencyScale;
        var canReadStock = _service.HasPermission(Permissions.Sell) || _service.HasPermission(Permissions.InventoryAdjust) || _service.HasPermission(Permissions.CatalogManage);
        var stock = canReadStock ? _service.GetInventory() : [];
        var availableByVariant = stock.Where(entry => entry.Condition == InventoryCondition.Salable)
            .GroupBy(entry => entry.VariantId)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Available));
        _stockSummaries = stock.Where(entry => entry.Condition == InventoryCondition.Salable)
            .GroupBy(entry => entry.VariantId)
            .ToDictionary(group => group.Key, group => string.Join(" · ", group.OrderBy(entry => entry.Location).Select(entry => $"{entry.Location}: {entry.Available}")));
        CatalogGrid.ItemsSource = items.Select(item => new CatalogRow(item, Money(item.Price), item.InitialCost is decimal cost ? Money(cost) : "",
            availableByVariant.GetValueOrDefault(item.VariantId, 0))).ToList();
        CountText.Text = $"{items.Count} variantes · {profile.CurrencyCode} · {_scale} decimales";
        ManageTabs.Visibility = _service.HasPermission(Permissions.CatalogManage) ? Visibility.Visible : Visibility.Collapsed;
        QuickActions.Visibility = _service.HasPermission(Permissions.CatalogManage) && _service.HasPermission(Permissions.InventoryAdjust) && _service.HasPermission(Permissions.CostsRead) ? Visibility.Visible : Visibility.Collapsed;
        if (!_labelSettingsLoaded && ManageTabs.Visibility == Visibility.Visible)
        {
            var settings = _service.GetLabelSettings();
            LabelWidth.Text = settings.WidthMm.ToString(CultureInfo.InvariantCulture); LabelHeight.Text = settings.HeightMm.ToString(CultureInfo.InvariantCulture);
            LabelMargin.Text = settings.MarginMm.ToString(CultureInfo.InvariantCulture); LabelDpi.SelectedIndex = settings.Dpi == 203 ? 0 : 1;
            LabelNameCheck.IsChecked = settings.ShowName; LabelSkuCheck.IsChecked = settings.ShowSku;
            LabelAttributesCheck.IsChecked = settings.ShowAttributes; LabelPriceCheck.IsChecked = settings.ShowPrice; LabelCodeCheck.IsChecked = settings.ShowCode;
            _labelSettingsLoaded = true;
        }
        CostColumn.Visibility = _service.HasPermission(Permissions.CostsRead) ? Visibility.Visible : Visibility.Collapsed;
        AvailableColumn.Visibility = canReadStock ? Visibility.Visible : Visibility.Collapsed;
        if (selectedId is Guid id) Select(id);
        UpdateSelection();
    }

    private string Money(decimal value) => value.ToString($"F{_scale}", CultureInfo.InvariantCulture);
    private void QuickProduct_Click(object sender, RoutedEventArgs e) => OpenQuick(false);
    private void QuickStock_Click(object sender, RoutedEventArgs e) => OpenQuick(true);
    private void OpenQuick(bool receive)
    {
        var control = new QuickInventoryControl(_service, _run, receive);
        var window = new Window { Title = receive ? "Ingresar existencias" : "Agregar producto", Content = control,
            Width = 870, Height = 780, MinWidth = 720, MinHeight = 650, Background = Brushes.White,
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner };
        window.Closing += (_, args) => { if (control.IsBusy) args.Cancel = true; };
        var actorId = _service.GetSession()?.UserId;
        var sessionWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        sessionWatch.Tick += (_, _) => { var session = _service.GetSession(); if (!control.IsBusy && (session is null || session.IsLocked || session.UserId != actorId)) window.Close(); };
        window.Closed += (_, _) => sessionWatch.Stop(); sessionWatch.Start();
        window.ShowDialog();
        SearchBox.Clear(); Refresh(); if (control.LastVariantId is Guid id) Select(id);
    }
    private void Roll58_Click(object sender, RoutedEventArgs e)
    {
        LabelWidth.Text = "58"; LabelHeight.Text = "40"; LabelMargin.Text = "5"; LabelDpi.SelectedIndex = 0;
    }
    internal void SelectVariant(Guid id) => Select(id);
    private void Select(Guid id)
    {
        CatalogGrid.SelectedItem = CatalogGrid.Items.Cast<CatalogRow>().FirstOrDefault(row => row.Item.VariantId == id);
        if (CatalogGrid.SelectedItem is { } row) CatalogGrid.ScrollIntoView(row);
    }
    private async void Search_Click(object sender, RoutedEventArgs e) => await _run(() => { }, Refresh, null);
    private async void Search_KeyDown(object sender, KeyEventArgs e)
    {
        ScannerPreferences prefs;
        try { prefs = new ScannerPreferencesStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa", "scanner-ui.json")).Load(); }
        catch (PosException) { prefs = new(); }
        if (e.Key != Key.Enter && !(e.Key == Key.Tab && prefs.Suffix == ScannerSuffix.Tab && SearchBox.Text.Length > 0)) return;
        e.Handled = true; var code = SearchBox.Text;
        if (prefs.Prefix.Length > 0 && code.StartsWith(prefs.Prefix, StringComparison.Ordinal)) code = code[prefs.Prefix.Length..];
        CatalogItem? exact = null;
        await _run(() => exact = _service.ResolveBarcode(code), () => { SearchBox.Text = exact?.Reference ?? code; Refresh(); if (exact is not null) Select(exact.VariantId); }, null);
    }
    private async void Archived_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) await _run(() => { }, Refresh, null);
    }
    private async void Resolve_Click(object sender, RoutedEventArgs e)
    {
        var code = SearchBox.Text;
        CatalogItem? item = null;
        await _run(() => item = _service.ResolveBarcode(code) ?? throw new PosException("unknown_barcode", "El código no existe o pertenece a una variante archivada. Revisa el código o busca el modelo."),
            () => { Refresh(); Select(item!.VariantId); }, "Código resuelto a una variante exacta.");
    }

    private void Catalog_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_ready) UpdateSelection(); }
    private void UpdateSelection()
    {
        _selected = (CatalogGrid.SelectedItem as CatalogRow)?.Item;
        SaveProductButton.IsEnabled = ImageButton.IsEnabled = ArchiveProductButton.IsEnabled = SaveVariantButton.IsEnabled = ArchiveVariantButton.IsEnabled = _selected is not null;
        MatrixButton.Content = _selected is null ? "Crear modelo y matriz" : "Agregar matriz al modelo seleccionado";
        ProductImage.Visibility = Visibility.Collapsed;
        if (_selected is not { } item)
        {
            SelectionText.Text = "Selecciona una fila para editar; usa Ctrl o Mayús para elegir varias etiquetas.";
            LabelCode.ItemsSource = null; return;
        }
        var stockDetail = _stockSummaries.TryGetValue(item.VariantId, out var summary) && summary.Length > 0 ? $" · Stock ({summary})" : "";
        SelectionText.Text = $"{item.Reference} · {item.Name} · {item.Size} / {item.Color} · {item.CodesText}{stockDetail}";
        ProductReference.Text = item.Reference; ProductName.Text = item.Name; ProductCategory.Text = item.Category;
        ProductBrand.Text = item.Brand; ProductCollection.Text = item.Collection; ProductSeason.Text = item.Season;
        VariantSku.Text = item.Sku; VariantSize.Text = item.Size; VariantColor.Text = item.Color; VariantUnit.Text = item.Unit;
        VariantOrder.Text = item.SizeOrder.ToString(CultureInfo.InvariantCulture); VariantPrice.Text = Money(item.Price);
        VariantCost.Text = item.InitialCost is decimal cost ? Money(cost) : "";
        VariantMinimum.Text = item.MinimumStock.ToString(CultureInfo.InvariantCulture); VariantTax.Text = item.TaxProfile; VariantCodes.Text = item.CodesText;
        MatrixPrice.Text = VariantPrice.Text; MatrixCost.Text = VariantCost.Text; MatrixMinimum.Text = VariantMinimum.Text; MatrixTax.Text = item.TaxProfile;
        ArchiveProductButton.Content = item.ProductActive ? "Archivar modelo" : "Reactivar modelo";
        ArchiveVariantButton.Content = item.VariantActive ? "Archivar variante" : "Reactivar variante";
        LabelCode.ItemsSource = item.Barcodes; LabelCode.SelectedIndex = 0;
        if (_images.Resolve(item.ImageKey) is string path)
        {
            try
            {
                var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 240; image.UriSource = new Uri(path); image.EndInit(); image.Freeze();
                ProductImage.Source = image; ProductImage.Visibility = Visibility.Visible;
            }
            catch (Exception exception) when (exception is IOException or FileFormatException or NotSupportedException)
            { SelectionText.Text += " · La imagen no se pudo mostrar; puedes elegir otra."; }
        }
    }

    private void NewProduct_Click(object sender, RoutedEventArgs e) => ClearProduct();
    private void ClearProduct()
    {
        CatalogGrid.SelectedItem = null; _selected = null;
        ProductReference.Clear(); ProductName.Clear(); ProductCategory.Clear(); ProductBrand.Clear(); ProductCollection.Clear(); ProductSeason.Clear();
        UpdateSelection(); ProductReference.Focus();
    }
    private ProductDraft ProductInput() => new(ProductReference.Text, ProductName.Text, ProductCategory.Text, ProductBrand.Text,
        ProductCollection.Text, ProductSeason.Text, _selected?.ImageKey);
    private static decimal Amount(string input)
    {
        var normalized = input.Trim().Replace(',', '.');
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            throw new PosException("validation", "Revisa los importes: usa punto o coma decimal, sin separadores de miles.");
        return value;
    }
    private static int Integer(string input) => int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;

    private async void Matrix_Click(object sender, RoutedEventArgs e) => await CreateMatrixAsync();
    private Task<bool> CreateMatrixAsync()
    {
        var draft = ProductInput(); var sizes = MatrixSizes.Text.Split(','); var colors = MatrixColors.Text.Split(',');
        var price = MatrixPrice.Text; var cost = MatrixCost.Text; var minimum = MatrixMinimum.Text; var tax = MatrixTax.Text;
        var existing = _selected;
        IReadOnlyList<CatalogItem>? created = null;
        return _run(() => created = _service.CreateMatrix(new(draft, sizes, colors, Amount(price), Amount(cost), Integer(minimum), tax), existing?.ProductId, existing?.ProductVersion ?? 0),
            () => { SearchBox.Clear(); Refresh(); Select(created![0].VariantId); }, "Matriz guardada. Cada combinación tiene SKU y código propios.");
    }

    private async void SaveProduct_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } item) return;
        var input = ProductInput();
        await _run(() => _service.SaveProduct(item.ProductId, item.ProductVersion, input), Refresh, "Datos del modelo guardados.");
    }
    private async void Image_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } item) return;
        var dialog = new OpenFileDialog { Filter = "Imágenes PNG o JPEG|*.png;*.jpg;*.jpeg", Title = "Imagen del modelo", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await _run(() => _service.AttachProductImage(item.ProductId, item.ProductVersion, dialog.FileName), Refresh, "Imagen copiada al catálogo local.");
    }
    private async void ArchiveProduct_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } item) return;
        await _run(() => _service.SetCatalogActive(item.ProductId, true, item.ProductVersion, !item.ProductActive, "Cambio de estado del modelo desde catálogo"),
            Refresh, "Estado del modelo actualizado; se conservan sus variantes y referencias.");
    }
    private async void ArchiveVariant_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } item) return;
        await _run(() => _service.SetCatalogActive(item.VariantId, false, item.VariantVersion, !item.VariantActive, "Cambio de estado de variante desde catálogo"),
            Refresh, "Estado de la variante actualizado.");
    }
    private async void SaveVariant_Click(object sender, RoutedEventArgs e) => await SaveVariantAsync();
    private Task<bool> SaveVariantAsync()
    {
        if (_selected is not { } item) return Task.FromResult(false);
        var sku = VariantSku.Text; var size = VariantSize.Text; var order = VariantOrder.Text; var color = VariantColor.Text; var unit = VariantUnit.Text;
        var price = VariantPrice.Text; var cost = VariantCost.Text; var minimum = VariantMinimum.Text; var tax = VariantTax.Text; var codes = VariantCodes.Text;
        return _run(() => _service.SaveVariant(item.VariantId, item.VariantVersion, new(sku, size, Integer(order), color, unit,
            Amount(price), Amount(cost), Integer(minimum), tax, PosService.ParseBarcodes(codes), item.VariantActive)), Refresh, "Variante guardada.");
    }

    private void ImportMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _preview = null; ConfirmImportButton.IsEnabled = false;
        ImportSummary.Text = "Cambió el modo. Previsualiza el archivo otra vez antes de confirmar.";
    }
    private async void Template_Click(object sender, RoutedEventArgs e)
    {
        var dialog = SaveDialog("plantilla-catalogo.xlsx");
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            await _run(() => _files.WriteTemplate(dialog.FileName), null, "Plantilla guardada con ejemplos ficticios.");
    }
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = SaveDialog("catalogo.xlsx");
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            await _run(() => _files.Write(dialog.FileName, _service.GetCatalogForExport(), _service.GetPublicProfile()!.CurrencyScale), null, "Catálogo completo exportado, incluidos archivados.");
    }
    private static SaveFileDialog SaveDialog(string name) => new() { Filter = "Excel (*.xlsx)|*.xlsx|CSV UTF-8 (*.csv)|*.csv", FileName = name, AddExtension = true, OverwritePrompt = true };
    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Catálogo CSV o Excel|*.csv;*.xlsx", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await PreviewAsync(() => _files.Read(dialog.FileName), Path.GetFileName(dialog.FileName));
    }
    private async void Demo_Click(object sender, RoutedEventArgs e) => await PreviewAsync(_files.ReadTemplate, "Ejemplo ficticio de 6 variantes");
    private Task<bool> PreviewAsync(Func<CatalogFileData> read, string source)
    {
        var mode = ImportMode.SelectedIndex == 0 ? CatalogImportMode.CreateOnly : CatalogImportMode.CreateAndUpdate;
        _preview = null; ConfirmImportButton.IsEnabled = false;
        CatalogImportPreview? preview = null;
        return _run(() => preview = _service.PreviewCatalogImport(read(), mode), () =>
        {
            _preview = preview; PreviewGrid.ItemsSource = preview!.Rows; IssuesGrid.ItemsSource = preview.Issues;
            ConfirmImportButton.IsEnabled = preview.CanApply;
            ImportSummary.Text = $"{source} · {preview.Rows.Count} filas · {preview.Issues.Count} errores · {preview.Currency} ({preview.Scale} decimales). " +
                (preview.CanApply ? "El lote está listo para confirmar." : "Corrige el archivo y vuelve a validarlo; no se ha escrito ningún cambio.");
        }, "Vista previa lista. El catálogo aún no se ha modificado.");
    }
    private async void ConfirmImport_Click(object sender, RoutedEventArgs e) => await ConfirmImportAsync();
    private Task<bool> ConfirmImportAsync()
    {
        if (_preview is not { CanApply: true } preview) return Task.FromResult(false);
        CatalogImportResult? result = null;
        ConfirmImportButton.IsEnabled = false;
        return _run(() => result = _service.ApplyCatalogImport(preview.Token), () =>
        {
            _preview = null; Refresh();
            ImportSummary.Text = $"Lote confirmado: {result!.Created} variantes creadas y {result.Updated} actualizadas.";
        }, "Importación confirmada en una sola transacción.");
    }

    private LabelSettings LabelInput() => new((double)Amount(LabelWidth.Text), (double)Amount(LabelHeight.Text), (double)Amount(LabelMargin.Text),
        LabelDpi.SelectedIndex == 0 ? 203 : 300, LabelNameCheck.IsChecked == true, LabelSkuCheck.IsChecked == true,
        LabelAttributesCheck.IsChecked == true, LabelPriceCheck.IsChecked == true, LabelCodeCheck.IsChecked == true);
    private LabelData SelectedLabel()
    {
        var item = _selected ?? throw new PosException("validation", "Selecciona una variante para la etiqueta.");
        return _service.GetLabels([item.VariantId], LabelCode.SelectedValue as string).Single();
    }
    private async void PreviewLabel_Click(object sender, RoutedEventArgs e)
    {
        await _run(() => { }, () => LabelPreview.Source = _labels.Render(SelectedLabel(), LabelInput()), "Etiqueta preparada a tamaño físico; comprueba una impresión de prueba.");
    }
    private async void SaveLabelSettings_Click(object sender, RoutedEventArgs e)
    {
        await _run(() => { }, () => _service.SaveLabelSettings(LabelInput()), "Formato de etiqueta guardado para la próxima apertura.");
    }
    private async void SaveLabel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Imagen PNG|*.png", FileName = "etiqueta-prueba.png", AddExtension = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await _run(() => { }, () =>
        {
            var bitmap = _labels.Render(SelectedLabel(), LabelInput()); LabelPreview.Source = bitmap; WpfLabelRenderer.SavePng(bitmap, dialog.FileName);
        }, "Prueba PNG guardada con las dimensiones y DPI elegidos.");
    }
    private async void PrintTest_Click(object sender, RoutedEventArgs e) => await PrintAsync(test: true);
    private async void PrintBatch_Click(object sender, RoutedEventArgs e) => await PrintAsync(test: false);
    private Task<bool> PrintAsync(bool test)
    {
        return _run(() => { }, () =>
        {
            var settings = LabelInput();
            var ids = test ? new[] { (_selected ?? throw new PosException("validation", "Selecciona una variante.")).VariantId }
                : CatalogGrid.SelectedItems.Cast<CatalogRow>().Select(row => row.Item.VariantId).ToArray();
            var copies = test ? 1 : Integer(LabelCopies.Text);
            if (copies is < 1 or > 50 || ids.Length == 0 || ids.Length * copies > 500)
                throw new PosException("validation", "Elige de 1 a 50 copias por fila y un máximo de 500 etiquetas por lote.");
            var width = settings.WidthMm * 96 / 25.4; var height = settings.HeightMm * 96 / 25.4;
            _ = _service.GetLabels(ids); // Comprobar antes de abrir el diálogo y otra vez al volver.
            var dialog = new PrintDialog { PrintTicket = new PrintTicket { PageMediaSize = new PageMediaSize(width, height), PageOrientation = PageOrientation.Portrait } };
            if (dialog.ShowDialog() != true) throw new PosException("print_cancelled", "Impresión cancelada; no se envió el lote.");
            var labelData = _service.GetLabels(ids, test ? LabelCode.SelectedValue as string : null);
            var ticket = dialog.PrintQueue.MergeAndValidatePrintTicket(dialog.PrintQueue.DefaultPrintTicket, dialog.PrintTicket).ValidatedPrintTicket;
            var paper = ticket.PageMediaSize;
            if (paper?.Width is not double actualWidth || paper.Height is not double actualHeight || Math.Abs(actualWidth - width) > 1 || Math.Abs(actualHeight - height) > 1)
                throw new PosException("print_paper", $"Selecciona papel de {settings.WidthMm} × {settings.HeightMm} mm en el controlador, sin ajustar a otra escala.");
            var area = dialog.PrintQueue.GetPrintCapabilities(ticket).PageImageableArea;
            var margin = settings.MarginMm * 96 / 25.4;
            if (area is not null && (area.OriginWidth > margin || area.OriginHeight > margin || area.OriginWidth + area.ExtentWidth < width - margin || area.OriginHeight + area.ExtentHeight < height - margin))
                throw new PosException("print_area", "El margen queda fuera del área imprimible. Ajusta el papel o aumenta los márgenes.");
            var bitmaps = labelData.SelectMany(label => Enumerable.Range(0, copies).Select(_ => _labels.Render(label, settings))).ToList();
            dialog.PrintTicket = ticket;
            dialog.PrintDocument(new LabelPaginator(bitmaps, new Size(width, height)), test ? "POS Ropa · Prueba de etiqueta" : "POS Ropa · Etiquetas");
        }, "Etiquetas enviadas a la cola de Windows; verifica la salida física.");
    }

    internal async Task<IReadOnlyList<string>> RunSmokeAsync(string directory)
    {
        var checks = new List<string>();
        Refresh(); ManageTabs.SelectedIndex = 2;
        _files.WriteTemplate(Path.Combine(directory, "plantilla-catalogo.xlsx"));
        Check(await PreviewAsync(_files.ReadTemplate, "Ejemplo ficticio"), "Vista previa de plantilla desde formulario");
        Check(_preview is { CanApply: true } && _service.SearchCatalog().Count == 0, "Previsualizar no escribe catálogo");
        Check(await ConfirmImportAsync() && _service.SearchCatalog().Count == 6, "Importación de seis variantes desde formulario");
        ManageTabs.SelectedIndex = 0; ClearProduct();
        ProductReference.Text = "VES-001"; ProductName.Text = "Vestido Demo"; MatrixSizes.Text = "S,M"; MatrixColors.Text = "Azul,Rojo";
        MatrixPrice.Text = "100.00"; MatrixCost.Text = "35.00";
        Check(await CreateMatrixAsync() && _service.SearchCatalog("VES-001").Count == 4, "Matriz dos tallas por dos colores desde formulario");
        ManageTabs.SelectedIndex = 1;
        VariantCodes.Text += ";Ean13:4006381333931"; VariantPrice.Text = "120.00";
        Check(await SaveVariantAsync(), "Edición de variante con código EAN adicional");
        Check(_service.ResolveBarcode("4006381333931")?.Price == 120m, "Código adicional resuelve la variante editada");
        var export = Path.Combine(directory, "catalogo-smoke.xlsx");
        _files.Write(export, _service.GetCatalogForExport(), _scale);
        ImportMode.SelectedIndex = 1; ManageTabs.SelectedIndex = 2;
        Check(await PreviewAsync(() => _files.Read(export), "Excel exportado") && _preview!.CanApply, "Excel exportado conserva códigos y permite reimportación");
        Check(await ConfirmImportAsync(), "Reimportación Excel por SKU");
        Select(_service.ResolveBarcode("4006381333931")!.VariantId); ManageTabs.SelectedIndex = 3;
        var data = SelectedLabel(); var settings = LabelInput();
        var bitmap = _labels.Render(data, settings); LabelPreview.Source = bitmap;
        WpfLabelRenderer.SavePng(bitmap, Path.Combine(directory, "etiqueta-prueba.png"));
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4]; bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { TryHarder = true } };
        var decoded = reader.Decode(new RGBLuminanceSource(pixels, bitmap.PixelWidth, bitmap.PixelHeight, RGBLuminanceSource.BitmapFormat.BGRA32));
        Check(decoded?.Text == data.Barcode.Code, "Etiqueta PNG completa decodificada a su código original");
        Check(Math.Abs(bitmap.DpiX - settings.Dpi) < 0.01, "Etiqueta conserva densidad física configurada");
        ManageTabs.SelectedIndex = 0;
        return checks.AsReadOnly();
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException("Fallo WPF catálogo: " + name); checks.Add(name); }
    }

    private sealed record CatalogRow(CatalogItem Item, string Price, string Cost, int Available);
}
