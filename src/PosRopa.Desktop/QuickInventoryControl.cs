using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Alta con stock y reposición por código; la escritura conserva solicitud e ID hasta resolverla.</summary>
public sealed class QuickInventoryControl : UserControl
{
    private readonly PosService _service;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly ScannerPreferencesStore _scanner;
    private readonly TabControl _tabs = new();
    private readonly TextBox _name = Input(), _code = Input(), _price = Input(), _cost = Input(), _quantity = Input("0"),
        _size = Input("Única"), _color = Input("Sin color"), _category = Input(), _tax = Input("demo-sin-impuesto"),
        _stockCode = Input(), _stockQuantity = Input("1"), _stockCost = Input(), _stockReason = Input("Entrada de mercancía");
    private readonly ComboBox _location = Locations(), _stockLocation = Locations();
    private readonly TextBlock _status = Note(""), _stockDetail = Note("Escanea el código de una prenda existente.");
    private readonly Button _save, _receive, _retry;
    private QuickProductRequest? _pendingProduct;
    private StockAdjustmentRequest? _pendingStock;
    private CatalogItem? _stockItem;
    private InventoryStockItem? _stockBalance;
    private bool _busy;
    private Guid? _actor;
    private QuickInventoryJournal? _journal;

    public QuickInventoryControl(PosService service, Func<Action, Action?, string?, Task<bool>> run,
        bool receive = false, ScannerPreferencesStore? scanner = null)
    {
        _service = service; _run = run;
        _scanner = scanner ?? new ScannerPreferencesStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa", "scanner-ui.json"));
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock { Text = "Productos y existencias", FontSize = 24, FontWeight = FontWeights.SemiBold });
        root.Children.Add(Note("Crea una prenda con su existencia inicial o escanea una existente para ingresar unidades."));
        var create = Page("Agregar producto");
        create.Children.Add(Fields(("Nombre del producto *", _name), ("Código de barras (escanea aquí)", _code)));
        create.Children.Add(Note("Si no tiene código, déjalo vacío: se genera uno interno. Una talla y un color corresponden a una prenda."));
        create.Children.Add(Fields(("Precio de venta *", _price), ("Costo unitario *", _cost)));
        create.Children.Add(Fields(("Unidades iniciales", _quantity), ("Ubicación", _location)));
        create.Children.Add(Fields(("Talla", _size), ("Color", _color)));
        var extra = new StackPanel(); extra.Children.Add(Fields(("Categoría (opcional)", _category), ("Perfil de impuesto", _tax)));
        create.Children.Add(new Expander { Header = "Más opciones", Content = extra, Margin = new Thickness(0, 8, 0, 8) });
        _save = Button("Guardar producto y existencias", SaveAsync); create.Children.Add(_save);
        create.Children.Add(Note("Para varias tallas y colores del mismo modelo utiliza Modelo y matriz en Catálogo."));
        var stock = Page("Ingresar existencias");
        stock.Children.Add(Fields(("Código de barras · F2", _stockCode), ("Ubicación", _stockLocation)));
        stock.Children.Add(Button("Buscar producto", FindAsync)); stock.Children.Add(_stockDetail);
        stock.Children.Add(Fields(("Unidades que ingresan", _stockQuantity), ("Costo unitario de esta entrada", _stockCost)));
        stock.Children.Add(Fields(("Motivo / documento de referencia", _stockReason)));
        _receive = Button("Confirmar entrada de existencias", ReceiveAsync); stock.Children.Add(_receive);
        stock.Children.Add(Note("Se suman unidades; no se reemplaza el saldo. Para retiros, daños, compras o conteos utiliza Compras e inventario."));
        root.Children.Add(_tabs); root.Children.Add(_status);
        _retry = Button("Consultar y reintentar la misma operación", RetryAsync); _retry.Visibility = Visibility.Collapsed; root.Children.Add(_retry);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White };
        PreviewMouseDown += (_, _) => { if (!_busy) _service.RegisterActivity(); };
        PreviewKeyDown += (_, _) => { if (!_busy) _service.RegisterActivity(); };
        _tabs.SelectedIndex = receive ? 1 : 0;
        _stockLocation.SelectionChanged += (_, _) => { _stockItem = null; _stockBalance = null; _stockDetail.Text = "Busca de nuevo para consultar esta ubicación."; SetEnabled(); };
        _stockCode.TextChanged += (_, _) => { _stockItem = null; _stockBalance = null; SetEnabled(); };
        _stockCode.PreviewKeyDown += async (_, e) => { if (IsSuffix(e.Key)) { e.Handled = true; await Guard(FindAsync); } };
        _code.PreviewKeyDown += (_, e) => { if (IsSuffix(e.Key)) { e.Handled = true; _price.Focus(); } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F2) { e.Handled = true; (_tabs.SelectedIndex == 0 ? _code : _stockCode).Focus(); } };
        Loaded += async (_, _) => await Guard(() => { Initialize(); return Task.CompletedTask; });
    }
    public void Initialize()
    {
        var actor = _service.GetSession();
        if (actor is null || actor.IsLocked) throw new PosException("session_required", "Inicia sesión para administrar productos.");
        foreach (var permission in new[] { Permissions.CatalogManage, Permissions.InventoryAdjust, Permissions.CostsRead })
            if (!_service.HasPermission(permission)) throw new PosException("forbidden", "Se requieren permisos de catálogo, inventario y costos.");
        if (_actor is not null && _actor != actor.UserId) throw new PosException("session_expired", "Vuelve a abrir el formulario con tu sesión actual.");
        _actor = actor.UserId;
        var profile = _service.GetPublicProfile()!;
        _journal = new QuickInventoryJournal(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_service.DatabasePath)!, $"quick-inventory-{profile.BranchId:N}-{actor.UserId:N}.pending.json"));
        var pending = _journal.Read();
        _pendingProduct = pending?.Product; _pendingStock = pending?.Stock;
        var locations = _service.GetInventoryLocations();
        _location.ItemsSource = locations; _stockLocation.ItemsSource = locations;
        var defaultLocation = _service.HasPermission(Permissions.Sell) ? _service.GetTerminalDispatchLocation().LocationId
            : locations.FirstOrDefault(item => item.Kind == "Mostrador")?.Id ?? locations.First().Id;
        _location.SelectedValue = _stockLocation.SelectedValue = defaultLocation;
        _status.Text = $"Importes en {profile.CurrencyCode}. No uses separadores de miles. El código conserva sus ceros iniciales.";
        if (pending is not null) _status.Text = "Se recuperó una entrada pendiente. Consulta su resultado antes de registrar otra.";
        SetEnabled();
    }
    private bool IsSuffix(Key key)
    {
        ScannerPreferences prefs; try { prefs = _scanner.Load(); } catch (PosException) { prefs = new(); }
        return key == (prefs.Suffix == ScannerSuffix.Tab ? Key.Tab : Key.Enter);
    }
    private string Decode(string raw)
    {
        ScannerPreferences prefs; try { prefs = _scanner.Load(); } catch (PosException) { prefs = new(); }
        return prefs.Prefix.Length > 0 && raw.StartsWith(prefs.Prefix, StringComparison.Ordinal) ? raw[prefs.Prefix.Length..] : raw;
    }
    private void Authorize()
    {
        var actor = _service.GetSession();
        if (actor is null || actor.IsLocked || actor.UserId != _actor)
            throw new PosException("session_expired", "La sesión cambió. Cierra este formulario y vuelve a abrirlo.");
    }
    private async Task SaveAsync()
    {
        if (_busy || _pendingProduct is not null || _pendingStock is not null) return;
        Authorize();
        _pendingProduct = new(Guid.NewGuid(), _name.Text, Decode(_code.Text), Amount(_price.Text), Amount(_cost.Text),
            Integer(_quantity.Text), Selected(_location), _size.Text, _color.Text, _category.Text, _tax.Text);
        await RetryAsync();
    }
    private async Task FindAsync()
    {
        if (_busy || _pendingProduct is not null || _pendingStock is not null) return;
        Authorize(); var code = Decode(_stockCode.Text); var location = Selected(_stockLocation);
        CatalogItem? found = null; InventoryStockItem? balance = null;
        _busy = true; SetEnabled();
        try
        {
        await _run(() => { found = _service.ResolveBarcode(code) ?? throw new PosException("unknown_barcode", "Ese código no existe. Agrega el producto primero o revisa la etiqueta.");
            balance = _service.GetInventory(new(LocationId: location)).Single(item => item.VariantId == found.VariantId && item.Condition == InventoryCondition.Salable); },
            () => { _stockItem = found; _stockBalance = balance; _stockCost.Text = (balance!.AverageUnitCost ?? found!.InitialCost ?? 0m).ToString(CultureInfo.InvariantCulture);
                _stockDetail.Text = $"{found!.Name} · {found.Size} / {found.Color}\nDisponible: {balance.Available} · Reservado: {balance.Reserved} · {balance.Location}";
                }, null);
        }
        finally { _busy = false; SetEnabled(); if (_stockItem is not null) { _stockQuantity.Focus(); _stockQuantity.SelectAll(); } }
    }
    private async Task ReceiveAsync()
    {
        if (_busy || _pendingProduct is not null || _pendingStock is not null) return;
        Authorize(); if (_stockItem is null || _stockBalance is null) throw new PosException("validation", "Busca el producto antes de confirmar la entrada.");
        var quantity = Integer(_stockQuantity.Text); if (quantity <= 0) throw new PosException("validation", "Ingresa una cantidad mayor que cero.");
        _pendingStock = new(Guid.NewGuid(), _stockItem.VariantId, _stockBalance.LocationId, InventoryCondition.Salable,
            quantity, _stockBalance.Version, _stockReason.Text, Amount(_stockCost.Text));
        await RetryAsync();
    }
    private async Task RetryAsync()
    {
        if (_busy) return; Authorize(); _busy = true; SetEnabled();
        try
        {
            string message = "";
            var frozen = new PendingQuickInventory(_pendingProduct, _pendingStock);
            var ok = await _run(() =>
            {
                _journal!.Begin(frozen);
                try
                {
                    if (_pendingProduct is { } product) { var result = _service.CreateQuickProduct(product); LastVariantId = result.Item.VariantId; message = $"Guardado: {result.Item.Name} · Código: {result.Item.Barcodes[0].Code} · {result.InitialQuantity} unidades iniciales."; }
                    else if (_pendingStock is { } stock) { var balance = _service.AdjustStock(stock); LastVariantId = stock.VariantId; message = $"Entrada registrada: +{stock.QuantityDelta}. Disponible al confirmar: {balance.Available}."; }
                }
                catch (PosException error) when (error.Code is "validation" or "duplicate_barcode" or "duplicate_reference" or "stock_changed" or "forbidden" or "session_required" or "session_expired" or "session_locked" or "operation_reused")
                { _journal!.Complete(frozen); _pendingProduct = null; _pendingStock = null; _stockItem = null; _stockBalance = null; throw; }
                _journal!.Complete(frozen);
            }, () => { _pendingProduct = null; _pendingStock = null; _stockItem = null; _stockBalance = null; _status.Text = message;
                _name.Clear(); _code.Clear(); _price.Clear(); _cost.Clear(); _quantity.Text = "0"; _stockCode.Clear(); _stockQuantity.Text = "1"; _stockCost.Clear(); _stockDetail.Text = "Escanea el siguiente producto para otra entrada."; }, null);
            if (!ok && (_pendingProduct is not null || _pendingStock is not null)) _status.Text = "No se pudo confirmar el resultado. Conserva esta ventana y consulta la misma operación antes de registrar otra.";
            else if (!ok) _status.Text = "No se guardaron cambios. Revisa los datos y vuelve a buscar el producto si la entrada fue rechazada.";
        }
        finally { _busy = false; SetEnabled(); }
    }
    private void SetEnabled()
    {
        var pending = _pendingProduct is not null || _pendingStock is not null;
        _tabs.IsEnabled = !_busy && !pending; _retry.IsEnabled = !_busy; _retry.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        _receive.IsEnabled = !_busy && !pending && _stockItem is not null && _stockBalance is not null;
    }
    public bool HasUnresolvedOperation => _pendingProduct is not null || _pendingStock is not null || _busy;
    public bool IsBusy => _busy;
    public Guid? LastVariantId { get; private set; }
    private static decimal Amount(string value) => decimal.TryParse(value.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ? amount : throw new PosException("validation", "Revisa el importe. Usa coma o punto decimal, sin separador de miles.");
    private static int Integer(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ? amount : throw new PosException("validation", "Ingresa una cantidad entera no negativa.");
    private static Guid Selected(ComboBox box) => box.SelectedValue is Guid id ? id : throw new PosException("validation", "Selecciona una ubicación.");
    private StackPanel Page(string title) { var panel = new StackPanel { Margin = new Thickness(12) }; _tabs.Items.Add(new TabItem { Header = title, Content = panel }); return panel; }
    private Button Button(string text, Func<Task> action) { var button = new Button { Content = text, Margin = new Thickness(0, 10, 8, 8), HorizontalAlignment = HorizontalAlignment.Left }; button.Click += async (_, _) => await Guard(action); return button; }
    private async Task Guard(Func<Task> action) { try { await action(); } catch (Exception error) { await _run(() => throw error, null, null); } }
    private static TextBox Input(string value = "") => new() { Text = value, MaxLength = 120, MinWidth = 130 };
    private static ComboBox Locations() => new() { DisplayMemberPath = "Name", SelectedValuePath = "Id", MinWidth = 180 };
    private static TextBlock Note(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(75, 96, 116)), Margin = new Thickness(0, 8, 0, 8) };
    private static Grid Fields(params (string Label, FrameworkElement Input)[] fields)
    {
        var grid = new Grid(); for (var index = 0; index < fields.Length; index++) { grid.ColumnDefinitions.Add(new()); var panel = new StackPanel { Margin = new Thickness(0, 4, 12, 4) }; panel.Children.Add(Note(fields[index].Label)); panel.Children.Add(fields[index].Input); Grid.SetColumn(panel, index); grid.Children.Add(panel); } return grid;
    }
}
