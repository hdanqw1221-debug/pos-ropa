using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Flujos operativos de mostrador. Los importes, permisos y transacciones se validan en el adaptador de aplicación.</summary>
public sealed class OperationsControl : UserControl
{
    private readonly IOperationsUiAdapter _adapter;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly ScannerPreferencesStore _scannerPreferences;
    private readonly ComboBox _scannerSuffix = new() { MinWidth = 100, Margin = new Thickness(0, 0, 16, 0) };
    private bool _scannerPreferencesLoaded;
    private bool _loadingScannerPreferences;
    private ScannerSuffix _savedScannerSuffix = ScannerSuffix.Enter;
    private readonly Dictionary<string, (string Fingerprint, Guid Id)> _operations = [];
    private readonly List<CartRow> _cart = [];
    private readonly TabControl _tabs = new();
    private readonly Dictionary<string, TabItem> _pages = [];
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0) };
    private readonly DataGrid _inventory = Grid(("SKU", "Sku"), ("Prenda", "Name"), ("Ubicación", "Location"),
        ("Vendible", "Salable"), ("Reservado", "Reserved"), ("Disponible", "Available"),
        ("No vendible", "NonSalable"), ("En tránsito", "Transit"), ("Costo promedio", "AverageCost"));
    private readonly DataGrid _purchases = Grid(("Orden", "Number"), ("Proveedor", "Supplier"), ("SKU", "Sku"),
        ("Pedido", "Ordered"), ("Recibido", "Received"), ("Estado", "State"));
    private readonly DataGrid _transfers = Grid(("Transferencia", "Number"), ("SKU", "Sku"), ("Origen", "Origin"),
        ("Destino", "Destination"), ("Cantidad", "Quantity"), ("Estado", "State"));
    private readonly DataGrid _sales = Grid(("Ticket", "Ticket"), ("Fecha", "Date"), ("Total", "Total"), ("Estado", "State"));
    private readonly DataGrid _cartGrid = Grid(("SKU", "Sku"), ("Prenda y variante", "Name"), ("Cantidad", "Quantity"),
        ("Precio", "Price"), ("Subtotal", "Subtotal"));
    private readonly DataGrid _customers = Grid(("Cliente", "Name"), ("Contacto", "Contact"));
    private readonly DataGrid _layaways = Grid(("Apartado", "Number"), ("Cliente", "Customer"), ("Total", "Total"),
        ("Abonado", "Paid"), ("Pendiente", "Pending"), ("Estado", "State"));
    private readonly DataGrid _reports = Grid(("Indicador", "Metric"), ("Valor", "Value"), ("Detalle", "Detail"));
    private readonly ComboBox _inventoryVariant = Combo(), _inventoryLocation = Combo(), _purchaseVariant = Combo(),
        _receiptLocation = Combo(), _transferVariant = Combo(), _origin = Combo(), _destination = Combo(),
        _saleVariant = Combo(), _saleLocation = Combo(), _saleCustomer = Combo(), _returnSale = Combo(),
        _returnVariant = Combo(), _returnLocation = Combo(), _refundMethod = Combo(), _layawayCustomer = Combo(),
        _layawayLocation = Combo(), _layawayVariant = Combo(), _printSale = Combo();
    private readonly ComboBox _suspended = Combo();
    private readonly TextBox _inventoryQuantity = Input("1"), _inventoryCost = Input("0"), _inventoryReason = Input(),
        _supplier = Input(), _purchaseQuantity = Input("1"), _purchaseCost = Input("0"), _receiptQuantity = Input("1"),
        _transferQuantity = Input("1"), _transferReason = Input(), _scan = Input(), _saleQuantity = Input("1"),
        _discount = Input("0"), _cash = Input("0"), _card = Input("0"), _bank = Input("0"), _paymentReference = Input(),
        _giftCode = Input(), _giftAmount = Input("0"), _openingFund = Input("0"), _cashAmount = Input("0"),
        _cashReason = Input(), _counted = Input(), _closeReason = Input(), _returnQuantity = Input("1"),
        _returnReason = Input(), _customerName = Input(), _customerContact = Input(), _layawayQuantity = Input("1"),
        _layawayDeposit = Input("0"), _layawayPayment = Input(), _layawayReason = Input(), _giftIssue = Input(),
        _giftReason = Input(), _drawerReason = Input();
    private readonly CheckBox _nonSalable = new() { Content = "Ajustar existencias no vendibles", Margin = new Thickness(0, 8, 0, 8) },
        _returnSalable = new() { Content = "Prenda apta para volver a vender", IsChecked = true, Margin = new Thickness(0, 8, 0, 8) };
    private readonly CheckBox _scanMode = new() { Content = "Modo lector: proteger importes. Desmarca para introducir pagos o cantidades.", IsChecked = true, Margin = new Thickness(0, 8, 0, 8) };
    private readonly DatePicker _deadline = new() { SelectedDate = DateTime.Today.AddDays(30) },
        _from = new() { SelectedDate = DateTime.Today.AddDays(-30) }, _through = new() { SelectedDate = DateTime.Today };
    private readonly TextBlock _cartTotal = new() { FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 8) };
    private readonly StackPanel _openingGroup = new(), _cashMovementGroup = new(), _cashCloseGroup = new();
    private UiOperationsSnapshot? _snapshot;
    private string _lastSessionKey = "";

    public OperationsControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run, ScannerPreferencesStore? scannerPreferences = null)
    {
        _adapter = adapter; _run = run;
        _scannerPreferences = scannerPreferences ?? new ScannerPreferencesStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa", "scanner-ui.json"));
        _scannerSuffix.ItemsSource = Enum.GetValues<ScannerSuffix>(); _scannerSuffix.SelectedItem = ScannerSuffix.Enter;
        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        Foreground = new SolidColorBrush(Color.FromRgb(24, 48, 68));
        var surface = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(_summary);
        header.Children.Add(Buttons(ActionButton("Actualizar · F5", RefreshAsync, true)));
        header.Children.Add(_result);
        DockPanel.SetDock(header, Dock.Top); surface.Children.Add(header); surface.Children.Add(_tabs); Content = surface;
        BuildInventory(); BuildPurchases(); BuildSales(); BuildCash(); BuildReturns(); BuildCustomers(); BuildReports(); BuildOperations();
        _scanMode.Checked += (_, _) => ProtectAmounts();
        _scanMode.Unchecked += (_, _) => ProtectAmounts();
        ProtectAmounts();
        _scannerSuffix.SelectionChanged += async (_, _) => await SaveScannerSuffixAsync();
        _scan.PreviewKeyDown += async (_, e) =>
        {
            if (!AcceptsScannerSuffix(e.Key)) return;
            e.Handled = true;
            await Guard(() => CompleteScannerInputAsync(e.Key));
        };
        _scan.TextChanged += (_, _) => FilterSaleVariants();
        _discount.TextChanged += (_, _) => UpdateCart();
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.F5) { e.Handled = true; await Guard(RefreshAsync); }
            else if (e.Key == Key.F2 && _pages["sales"].Visibility == Visibility.Visible)
            { e.Handled = true; _tabs.SelectedItem = _pages["sales"]; _scanMode.IsChecked = true; _scan.Focus(); }
            else if (e.Key == Key.F8 && _tabs.SelectedItem == _pages["sales"] && _pages["sales"].Visibility == Visibility.Visible)
            { e.Handled = true; await Guard(CheckoutAsync); }
        };
    }

    /// <summary>Recarga saldos y opciones desde la aplicación. El adaptador limita los datos según los permisos de la sesión.</summary>
    public void Refresh()
    {
        var next = _adapter.GetSnapshot();
        _snapshot = next;
        if (!_scannerPreferencesLoaded)
        {
            _loadingScannerPreferences = true;
            try { _savedScannerSuffix = _scannerPreferences.Load().Suffix; }
            catch (PosException exception) { _savedScannerSuffix = ScannerSuffix.Enter; _result.Text = exception.Message; }
            _scannerSuffix.SelectedItem = _savedScannerSuffix;
            _loadingScannerPreferences = false; _scannerPreferencesLoaded = true;
        }
        if (_lastSessionKey.Length > 0 && !_lastSessionKey.Equals(next.SessionKey, StringComparison.Ordinal))
        {
            ClearCart(); _operations.Clear(); _result.Text = "";
            foreach (var input in new[] { _customerName, _customerContact, _cashReason, _closeReason, _returnReason, _drawerReason }) input.Clear();
        }
        _lastSessionKey = next.SessionKey;
        _summary.Text = $"{next.Currency} · {next.Scale} decimales · {next.ShiftSummary}";
        _inventory.ItemsSource = next.Inventory;
        _inventory.Columns[^1].Visibility = next.Permissions.Costs ? Visibility.Visible : Visibility.Collapsed;
        _purchases.ItemsSource = next.Purchases; _transfers.ItemsSource = next.Transfers;
        _sales.ItemsSource = next.Sales; _customers.ItemsSource = next.Customers; _layaways.ItemsSource = next.Layaways;
        foreach (var combo in new[] { _inventoryVariant, _purchaseVariant, _transferVariant, _saleVariant, _returnVariant, _layawayVariant })
            SetItems(combo, next.Variants, "Label", "Id");
        foreach (var combo in new[] { _inventoryLocation, _receiptLocation, _origin, _destination, _saleLocation, _returnLocation, _layawayLocation })
            SetItems(combo, next.Locations, "Name", "Id");
        if (_destination.Items.Count > 1 && Equals(_destination.SelectedValue, _origin.SelectedValue)) _destination.SelectedIndex = 1;
        SetItems(_saleCustomer, new[] { new UiCustomerRow(Guid.Empty, "Público general", "") }.Concat(next.Customers).ToList(), "Name", "Id");
        SetItems(_layawayCustomer, next.Customers, "Name", "Id");
        SetItems(_returnSale, next.Sales, "Ticket", "Id"); SetItems(_printSale, next.Sales, "Ticket", "Id");
        SetItems(_suspended, next.Permissions.Sell ? _adapter.GetSuspendedCarts() : [], "Label", "Id");
        ShowPage("inventory", next.Permissions.Inventory); ShowPage("purchases", next.Permissions.Inventory);
        ShowPage("sales", next.Permissions.Sell); ShowPage("cash", next.Permissions.Sell || next.Permissions.CashClose || next.Permissions.CashMove);
        ShowPage("returns", next.Permissions.Returns); ShowPage("customers", next.Permissions.Customers);
        ShowPage("reports", next.Permissions.Reports); ShowPage("operations", next.Permissions.Operations);
        _openingGroup.Visibility = next.Permissions.Sell ? Visibility.Visible : Visibility.Collapsed;
        _cashMovementGroup.Visibility = next.Permissions.CashMove ? Visibility.Visible : Visibility.Collapsed;
        _cashCloseGroup.Visibility = next.Permissions.CashClose ? Visibility.Visible : Visibility.Collapsed;
        _discount.IsEnabled = next.Permissions.Discounts;
        if (_tabs.SelectedItem is not TabItem selected || selected.Visibility != Visibility.Visible)
            _tabs.SelectedItem = _pages.Values.FirstOrDefault(page => page.Visibility == Visibility.Visible);
        FilterSaleVariants(); UpdateCart();
    }

    /// <summary>Selecciona una vista operativa disponible, también utilizada por las capturas de aceptación.</summary>
    public void SelectPage(string key)
    {
        if (!_pages.TryGetValue(key, out var page) || page.Visibility != Visibility.Visible)
            throw Invalid("La vista solicitada no está disponible para esta sesión.");
        _tabs.SelectedItem = page;
    }

    /// <summary>Comprueba el lector y los borradores sin confirmar ventas ni producir movimientos.</summary>
    public async Task<IReadOnlyList<string>> RunDraftSmokeAsync()
    {
        Refresh(); ClearCart();
        var variant = _snapshot?.Variants.FirstOrDefault() ?? throw Invalid("La prueba del lector necesita una variante activa.");
        var code = variant.Codes.FirstOrDefault() ?? variant.Sku;
        var original = _scannerSuffix.SelectedItem;
        var originalMode = _scanMode.IsChecked;
        _loadingScannerPreferences = true;
        try
        {
            _scanMode.IsChecked = true;
            foreach (var suffix in Enum.GetValues<ScannerSuffix>())
            {
                ClearCart(); _scannerSuffix.SelectedItem = suffix;
                var key = suffix == ScannerSuffix.Tab ? Key.Tab : Key.Enter;
                _scan.Text = code; await CompleteScannerInputAsync(key);
                _scan.Text = code; await CompleteScannerInputAsync(key);
                if (_cart.Count != 1 || _cart[0].Quantity != 2) throw new InvalidOperationException("El lector repetido no acumuló dos unidades.");
                _scan.Text = code; await CompleteScannerInputAsync(key == Key.Tab ? Key.Enter : Key.Tab);
                if (_cart[0].Quantity != 2) throw new InvalidOperationException("Un sufijo diferente agregó una unidad.");
            }
            _scan.Text = $"DESCONOCIDO-{Guid.NewGuid():N}";
            try { await CompleteScannerInputAsync(Key.Tab); throw new InvalidOperationException("El lector aceptó un código desconocido."); }
            catch (PosException exception) when (exception.Code == "form_validation") { }
            if (_cart.Count != 1 || _cart[0].Quantity != 2) throw new InvalidOperationException("El código desconocido alteró el carrito.");
            _scan.Clear();
            if (AcceptsScannerSuffix(Key.Tab)) throw new InvalidOperationException("Tab vacío impidió la navegación.");
            if (!_cash.IsReadOnly || !_saleQuantity.IsReadOnly) throw new InvalidOperationException("El modo lector dejó importes o cantidades editables.");
            return ["Lector Enter y Tab: una línea con cantidad dos", "Sufijo diferente: conserva la cantidad", "Código desconocido: conserva el carrito", "Tab vacío: permite navegación", "Modo lector: protege importes y cantidades"];
        }
        finally { _scannerSuffix.SelectedItem = original; _loadingScannerPreferences = false; _scanMode.IsChecked = originalMode; ClearCart(); _scan.Clear(); }
    }
    /// <summary>Recorrido aislado que confirma dos lecturas mediante el mismo formulario de cobro.</summary>
    internal async Task<UiSaleRow> RunScannedSaleSmokeAsync(string code, Guid locationId, decimal cashReceived)
    {
        Refresh(); SelectPage("sales"); ClearCart();
        var previous = _snapshot!.Sales.Select(sale => sale.Id).ToHashSet();
        _saleLocation.SelectedValue = locationId;
        _scan.Text = code; await AddScanAsync(); _scan.Text = code; await AddScanAsync();
        if (_cart.Count != 1 || _cart[0].Quantity != 2) throw new InvalidOperationException("Dos lecturas no produjeron dos unidades.");
        _scanMode.IsChecked = false; _cash.Text = cashReceived.ToString(CultureInfo.InvariantCulture);
        await EstimateAsync(); await CheckoutAsync();
        var created = _snapshot!.Sales.Where(sale => !previous.Contains(sale.Id)).ToArray();
        if (created.Length != 1 || _cart.Count != 0) throw new InvalidOperationException("El formulario no confirmó un único ticket del lector.");
        _scanMode.IsChecked = true; return created[0];
    }

    private void BuildInventory()
    {
        var page = Page("inventory", "Inventario");
        Note(page, "Cada ajuste deja movimiento y motivo. Una cantidad negativa descuenta; una positiva ingresa. El costo se usa para ingresos.");
        page.Children.Add(_inventory);
        page.Children.Add(Fields(("Variante", _inventoryVariant), ("Ubicación", _inventoryLocation), ("Cantidad con signo", _inventoryQuantity), ("Costo unitario de ingreso", _inventoryCost)));
        page.Children.Add(Field("Motivo del movimiento", _inventoryReason)); page.Children.Add(_nonSalable);
        page.Children.Add(Buttons(ActionButton("Confirmar ajuste", AdjustAsync)));
        Section(page, "Transferencias entre ubicaciones");
        page.Children.Add(_transfers);
        page.Children.Add(Fields(("Variante", _transferVariant), ("Origen", _origin), ("Destino", _destination), ("Cantidad", _transferQuantity)));
        page.Children.Add(Field("Motivo / diferencias al recibir", _transferReason));
        page.Children.Add(Buttons(ActionButton("Despachar a tránsito", DispatchAsync), ActionButton("Recibir transferencia seleccionada", ReceiveTransferAsync, true)));
    }

    private void BuildPurchases()
    {
        var page = Page("purchases", "Compras");
        Note(page, "Crea la orden primero y registra cada recepción parcial al llegar las prendas. La selección de una orden permite recibir su cantidad pendiente.");
        page.Children.Add(_purchases);
        page.Children.Add(Fields(("Proveedor", _supplier), ("Variante", _purchaseVariant), ("Cantidad pedida", _purchaseQuantity), ("Costo unitario", _purchaseCost)));
        page.Children.Add(Buttons(ActionButton("Crear orden de compra", PurchaseAsync)));
        Section(page, "Recepción de la orden seleccionada");
        page.Children.Add(Fields(("Ubicación de ingreso", _receiptLocation), ("Cantidad que llegó", _receiptQuantity)));
        page.Children.Add(Buttons(ActionButton("Confirmar recepción parcial", ReceivePurchaseAsync)));
    }

    private void BuildSales()
    {
        var page = Page("sales", "Ventas");
        Note(page, "F2 lleva al lector; F8 confirma el cobro. Escanea un código con el sufijo elegido para agregar una unidad. Repetir el código incrementa la cantidad. El cobro revalida precio y existencias.");
        page.Children.Add(Field("Código del lector o búsqueda por SKU / prenda", _scan));
        var scannerOptions = new WrapPanel();
        scannerOptions.Children.Add(new TextBlock { Text = "Sufijo del lector", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        scannerOptions.Children.Add(_scannerSuffix); scannerOptions.Children.Add(_scanMode); page.Children.Add(scannerOptions);
        page.Children.Add(Fields(("Variante", _saleVariant), ("Cantidad", _saleQuantity), ("Ubicación de venta", _saleLocation)));
        page.Children.Add(Buttons(ActionButton("Agregar al carrito", AddSelectedAsync), ActionButton("Quitar línea seleccionada", RemoveCartAsync, true), ActionButton("Vaciar carrito", EmptyCartAsync, true)));
        page.Children.Add(Fields(("Carrito suspendido", _suspended)));
        page.Children.Add(Buttons(ActionButton("Suspender este carrito", SuspendAsync, true), ActionButton("Recuperar seleccionado", RecoverAsync, true)));
        page.Children.Add(_cartGrid); page.Children.Add(_cartTotal);
        page.Children.Add(Fields(("Descuento global, importe", _discount), ("Cliente", _saleCustomer)));
        Section(page, "Pago manual / mixto");
        page.Children.Add(Fields(("Efectivo recibido", _cash), ("Tarjeta, importe aplicado", _card), ("Transferencia, importe aplicado", _bank)));
        page.Children.Add(Field("Referencia del terminal / transferencia", _paymentReference));
        page.Children.Add(Fields(("Código regalo / saldo", _giftCode), ("Importe de regalo a aplicar", _giftAmount)));
        page.Children.Add(Buttons(ActionButton("Recalcular total con promociones e impuestos", EstimateAsync, true), ActionButton("Confirmar y cobrar venta", CheckoutAsync)));
        Section(page, "Tickets confirmados"); page.Children.Add(_sales);
    }

    private void BuildCash()
    {
        var page = Page("cash", "Caja");
        Note(page, "Abre un turno antes de cobrar. Los movimientos usan importe con signo: retiro negativo; ingreso positivo. El conteo permanece ciego hasta confirmar el cierre.");
        _openingGroup.Children.Add(Field("Fondo inicial", _openingFund));
        _openingGroup.Children.Add(Buttons(ActionButton("Abrir turno de caja", OpenShiftAsync)));
        Section(_cashMovementGroup, "Ingreso o salida de efectivo");
        _cashMovementGroup.Children.Add(Fields(("Importe con signo", _cashAmount), ("Motivo / comprobante", _cashReason)));
        _cashMovementGroup.Children.Add(Buttons(ActionButton("Registrar movimiento", MoveCashAsync)));
        Section(_cashCloseGroup, "Conteo y cierre ciego");
        _cashCloseGroup.Children.Add(Fields(("Efectivo contado", _counted), ("Motivo de diferencia / observaciones", _closeReason)));
        _cashCloseGroup.Children.Add(Buttons(ActionButton("Confirmar conteo y cerrar turno", CloseShiftAsync)));
        page.Children.Add(_openingGroup); page.Children.Add(_cashMovementGroup); page.Children.Add(_cashCloseGroup);
    }

    private void BuildReturns()
    {
        var page = Page("returns", "Devoluciones");
        Note(page, "Selecciona el ticket y su variante. El reembolso usa los importes históricos y descuenta devoluciones anteriores. Las prendas dañadas ingresan como no vendibles.");
        _refundMethod.ItemsSource = new[] { "Efectivo", "Saldo a favor", "Tarjeta manual", "Transferencia" }; _refundMethod.SelectedIndex = 0;
        page.Children.Add(Fields(("Ticket original", _returnSale), ("Variante devuelta", _returnVariant), ("Cantidad", _returnQuantity)));
        page.Children.Add(Fields(("Ubicación de devolución", _returnLocation), ("Medio de reembolso", _refundMethod)));
        page.Children.Add(_returnSalable); page.Children.Add(Field("Motivo de devolución", _returnReason));
        page.Children.Add(Buttons(ActionButton("Confirmar devolución y reembolso", ReturnAsync)));
    }

    private void BuildCustomers()
    {
        var page = Page("customers", "Clientes y saldos");
        page.Children.Add(_customers);
        page.Children.Add(Fields(("Nombre del cliente", _customerName), ("Contacto opcional", _customerContact)));
        page.Children.Add(Buttons(ActionButton("Registrar cliente", CustomerAsync)));
        Section(page, "Apartados con reserva de inventario");
        page.Children.Add(_layaways);
        page.Children.Add(Fields(("Cliente", _layawayCustomer), ("Variante", _layawayVariant), ("Cantidad", _layawayQuantity)));
        page.Children.Add(Fields(("Ubicación reservada", _layawayLocation), ("Abono inicial en efectivo", _layawayDeposit), ("Fecha límite", _deadline)));
        page.Children.Add(Buttons(ActionButton("Crear apartado", LayawayAsync)));
        page.Children.Add(Fields(("Nuevo abono en efectivo", _layawayPayment), ("Motivo de cancelación", _layawayReason)));
        page.Children.Add(Buttons(ActionButton("Abonar al apartado seleccionado", PayLayawayAsync), ActionButton("Cancelar apartado seleccionado", CancelLayawayAsync, true)));
        Section(page, "Tarjeta regalo / saldo a favor");
        page.Children.Add(Fields(("Importe a emitir", _giftIssue), ("Motivo / referencia", _giftReason)));
        page.Children.Add(Buttons(ActionButton("Emitir regalo", GiftAsync)));
    }

    private void BuildReports()
    {
        var page = Page("reports", "Reportes");
        Note(page, "El rango incluye ambos días. Los indicadores se calculan sobre documentos confirmados; los abonos y regalos conservan su naturaleza de cobro.");
        page.Children.Add(Fields(("Desde", _from), ("Hasta", _through)));
        page.Children.Add(Buttons(ActionButton("Consultar período", ReportAsync), ActionButton("Exportar CSV / Excel / PDF", ExportReportAsync, true)));
        page.Children.Add(_reports);
    }

    private void BuildOperations()
    {
        var page = Page("operations", "Operación");
        Note(page, "Un respaldo incluye la base confirmada mediante el mecanismo seguro del almacén. Copia después el archivo a un destino diferente del equipo.");
        page.Children.Add(Buttons(ActionButton("Crear respaldo de la base", BackupAsync)));
        Section(page, "Reimpresión de ticket");
        page.Children.Add(Field("Ticket confirmado", _printSale));
        page.Children.Add(Buttons(ActionButton("Solicitar copia del ticket", PrintAsync)));
        Note(page, "La copia conserva el ticket original. La solicitud de impresión no vuelve a cobrar ni modifica existencias.");
        Section(page, "Apertura manual de cajón");
        page.Children.Add(Field("Motivo de apertura", _drawerReason));
        page.Children.Add(Buttons(ActionButton("Abrir cajón autorizado", DrawerAsync)));
    }

    private Task RefreshAsync() => _run(() => { }, Refresh, "Saldos y documentos actualizados.");
    private Task AdjustAsync()
    {
        var request = new UiInventoryRequest(Guid.Empty, Selected(_inventoryVariant, "variante"), Selected(_inventoryLocation, "ubicación"),
            Integer(_inventoryQuantity, "cantidad", signed: true), Amount(_inventoryCost, "costo unitario"), Required(_inventoryReason, "motivo"), _nonSalable.IsChecked == true);
        return Mutate("inventory", request, id => _adapter.AdjustInventory(request with { OperationId = id }),
            () => { _inventoryReason.Clear(); _inventoryQuantity.Clear(); }, "Movimiento registrado.");
    }
    private Task PurchaseAsync()
    {
        var request = new UiPurchaseRequest(Guid.Empty, Required(_supplier, "proveedor"), Selected(_purchaseVariant, "variante"),
            Integer(_purchaseQuantity, "cantidad pedida"), Amount(_purchaseCost, "costo unitario"));
        string? number = null;
        return Mutate("purchase", request, id => number = _adapter.CreatePurchase(request with { OperationId = id }),
            () => _result.Text = $"Orden creada: {number}", "Orden de compra creada.");
    }
    private Task ReceivePurchaseAsync()
    {
        var order = _purchases.SelectedItem as UiPurchaseRow ?? throw Invalid("Selecciona una orden de compra.");
        var request = new UiPurchaseReceipt(Guid.Empty, order.Id, Selected(_receiptLocation, "ubicación"), Integer(_receiptQuantity, "cantidad recibida"));
        return Mutate("receipt", request, id => _adapter.ReceivePurchase(request with { OperationId = id }),
            () => _receiptQuantity.Clear(), "Recepción registrada; existencias actualizadas.");
    }
    private Task DispatchAsync()
    {
        var request = new UiTransferRequest(Guid.Empty, Selected(_transferVariant, "variante"), Selected(_origin, "origen"),
            Selected(_destination, "destino"), Integer(_transferQuantity, "cantidad"), Required(_transferReason, "motivo"));
        string? number = null;
        return Mutate("transfer", request, id => number = _adapter.DispatchTransfer(request with { OperationId = id }),
            () => _result.Text = $"Transferencia en tránsito: {number}", "Transferencia despachada.");
    }
    private Task ReceiveTransferAsync()
    {
        var transfer = _transfers.SelectedItem as UiTransferRow ?? throw Invalid("Selecciona una transferencia en tránsito.");
        var quantity = Integer(_transferQuantity, "cantidad recibida"); var reason = _transferReason.Text.Trim();
        return Mutate("transfer-receipt", new { transfer.Id, quantity, reason }, id => _adapter.ReceiveTransfer(id, transfer.Id, quantity, reason),
            () => _transferQuantity.Clear(), "Recepción de transferencia registrada.");
    }
    private Task AddSelectedAsync()
    {
        var variant = _saleVariant.SelectedItem as UiVariant ?? throw Invalid("Selecciona una variante.");
        AddCart(variant, Integer(_saleQuantity, "cantidad")); return Task.CompletedTask;
    }
    private Task AddScanAsync()
    {
        var code = _scan.Text.Trim();
        if (code.Length == 0) throw Invalid("Escanea un código o escribe un SKU.");
        var variant = _snapshot?.Variants.FirstOrDefault(row => row.Codes.Contains(code, StringComparer.Ordinal)) ??
            _snapshot?.Variants.FirstOrDefault(row => row.Sku.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (variant is null) throw Invalid("El código no está registrado. Conserva la venta y busca la prenda en la lista.");
        AddCart(variant, 1); _scan.Clear(); _scan.Focus(); return Task.CompletedTask;
    }
    private bool AcceptsScannerSuffix(Key key) => _scannerSuffix.SelectedItem is ScannerSuffix suffix &&
        key == (suffix == ScannerSuffix.Tab ? Key.Tab : Key.Enter) && (key != Key.Tab || !string.IsNullOrWhiteSpace(_scan.Text));
    private Task CompleteScannerInputAsync(Key key) => AcceptsScannerSuffix(key) ? AddScanAsync() : Task.CompletedTask;
    private async Task SaveScannerSuffixAsync()
    {
        if (_loadingScannerPreferences || _scannerSuffix.SelectedItem is not ScannerSuffix suffix) return;
        _scannerSuffix.IsEnabled = false;
        try
        {
            await Task.Run(() => _scannerPreferences.Save(new(suffix)));
            _savedScannerSuffix = suffix; _result.Text = $"Sufijo del lector guardado: {suffix}.";
        }
        catch (PosException exception)
        {
            _loadingScannerPreferences = true; _scannerSuffix.SelectedItem = _savedScannerSuffix; _loadingScannerPreferences = false;
            _result.Text = exception.Message;
        }
        finally { _scannerSuffix.IsEnabled = true; }
    }
    private void AddCart(UiVariant variant, int quantity)
    {
        var existing = _cart.FindIndex(line => line.VariantId == variant.Id);
        if (existing >= 0) _cart[existing] = _cart[existing] with { Quantity = checked(_cart[existing].Quantity + quantity) };
        else _cart.Add(new CartRow(variant.Id, variant.Sku, variant.Name, quantity, variant.Price));
        UpdateCart();
    }
    private Task RemoveCartAsync()
    {
        if (_cartGrid.SelectedItem is CartRow selected) _cart.RemoveAll(line => line.VariantId == selected.VariantId);
        UpdateCart(); return Task.CompletedTask;
    }
    private Task EmptyCartAsync() { ClearCart(); return Task.CompletedTask; }
    private void ClearCart()
    {
        _cart.Clear(); _discount.Text = "0"; _cash.Text = _card.Text = _bank.Text = _giftAmount.Text = "0";
        _paymentReference.Clear(); _giftCode.Clear(); _operations.Remove("sale"); UpdateCart();
    }
    private void UpdateCart()
    {
        _cartGrid.ItemsSource = _cart.ToList();
        var subtotal = _cart.Sum(line => line.Subtotal);
        var discount = TryAmount(_discount.Text, out var parsed) ? parsed : 0m;
        var scale = _snapshot?.Scale ?? 2; var currency = _snapshot?.Currency ?? "";
        _cartTotal.Text = $"{_cart.Sum(line => line.Quantity)} prendas · Subtotal {subtotal.ToString($"F{scale}", CultureInfo.InvariantCulture)} {currency} · " +
            $"Estimado tras descuento {(subtotal - discount).ToString($"F{scale}", CultureInfo.InvariantCulture)}";
    }
    private void ProtectAmounts()
    {
        foreach (var input in new[] { _cash, _card, _bank, _discount, _giftAmount, _saleQuantity }) input.IsReadOnly = _scanMode.IsChecked == true;
        if (_scanMode.IsChecked == true) _scan.Focus();
    }
    private void FilterSaleVariants()
    {
        if (_snapshot is null) return;
        var query = _scan.Text.Trim(); var selected = _saleVariant.SelectedValue;
        _saleVariant.ItemsSource = _snapshot.Variants.Where(row => query.Length == 0 || row.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            row.Codes.Contains(query, StringComparer.Ordinal)).ToList();
        _saleVariant.SelectedValue = selected;
        if (_saleVariant.SelectedIndex < 0 && _saleVariant.Items.Count > 0) _saleVariant.SelectedIndex = 0;
    }
    private Task CheckoutAsync()
    {
        var request = CurrentSaleRequest();
        UiSaleReceipt? receipt = null;
        return Mutate("sale", request, id => receipt = _adapter.ConfirmSale(request with { OperationId = id }), () =>
        {
            ClearCart();
            _result.Text = $"Ticket {receipt!.Ticket} · Total {Money(receipt.Total)} · Cambio {Money(receipt.Change)}. {receipt.Message}";
            _scan.Focus();
        }, "Venta confirmada.");
    }
    private UiSaleRequest CurrentSaleRequest()
    {
        if (_cart.Count == 0) throw Invalid("Agrega al menos una prenda al carrito.");
        var customer = _saleCustomer.SelectedValue is Guid value && value != Guid.Empty ? value : (Guid?)null;
        return new(Guid.Empty, Selected(_saleLocation, "ubicación"), _cart.Select(row => new UiSaleLine(row.VariantId, row.Quantity)).ToArray(),
            Amount(_discount, "descuento"), Amount(_cash, "efectivo"), Amount(_card, "tarjeta"), Amount(_bank, "transferencia"), _paymentReference.Text.Trim(), customer,
            _giftCode.Text.Trim(), Amount(_giftAmount, "importe de regalo"));
    }
    private Task EstimateAsync()
    {
        var request = CurrentSaleRequest(); UiSaleEstimate? estimate = null;
        return _run(() => estimate = _adapter.QuoteSale(request), () => _cartTotal.Text = $"TOTAL {Money(estimate!.Total)} · Descuento {Money(estimate.Discount)} · Impuesto {Money(estimate.Tax)}", "Cotización actualizada. Se revalidará al confirmar.");
    }
    private Task SuspendAsync()
    {
        var request = CurrentSaleRequest();
        return Mutate("cart-suspend", request, id => _adapter.SuspendCart(id, request.LocationId, request.Lines, request.CustomerId), ClearCart, "Carrito suspendido sin reservar existencias.");
    }
    private Task RecoverAsync()
    {
        if (_cart.Count > 0) throw Invalid("Suspende o vacía el carrito actual antes de recuperar otro.");
        var selected = Selected(_suspended, "carrito suspendido"); UiSuspendedCart? cart = null;
        return Mutate("cart-recover", selected, id => cart = _adapter.RecoverCart(id, selected), () =>
        {
            _saleLocation.SelectedValue = cart!.LocationId; _saleCustomer.SelectedValue = cart.CustomerId ?? Guid.Empty;
            foreach (var line in cart.Lines) AddCart(_snapshot!.Variants.Single(item => item.Id == line.VariantId), line.Quantity);
        }, "Carrito recuperado con precios actuales; el stock se comprobará al cobrar.");
    }
    private Task OpenShiftAsync()
    {
        var amount = Amount(_openingFund, "fondo inicial");
        return Mutate("shift-open", amount, id => _adapter.OpenShift(id, amount), null, "Turno de caja abierto.");
    }
    private Task MoveCashAsync()
    {
        var amount = Amount(_cashAmount, "importe", signed: true); var reason = Required(_cashReason, "motivo");
        return Mutate("cash-move", new { amount, reason }, id => _adapter.MoveCash(id, amount, reason),
            () => { _cashAmount.Clear(); _cashReason.Clear(); }, "Movimiento de efectivo registrado.");
    }
    private Task CloseShiftAsync()
    {
        var amount = Amount(_counted, "efectivo contado"); var reason = _closeReason.Text.Trim(); string? result = null;
        return Mutate("shift-close", new { amount, reason }, id => result = _adapter.CloseShift(id, amount, reason),
            () => { _result.Text = result; _counted.Clear(); _closeReason.Clear(); }, "Conteo confirmado y turno cerrado.");
    }
    private Task ReturnAsync()
    {
        var request = new UiReturnRequest(Guid.Empty, Selected(_returnSale, "ticket"), Selected(_returnVariant, "variante"),
            Selected(_returnLocation, "ubicación"), Integer(_returnQuantity, "cantidad devuelta"), _returnSalable.IsChecked == true,
            _refundMethod.SelectedItem as string ?? "Efectivo", Required(_returnReason, "motivo"));
        return Mutate("return", request, id => _adapter.ReturnSale(request with { OperationId = id }),
            () => { _returnQuantity.Clear(); _returnReason.Clear(); }, "Devolución confirmada.");
    }
    private Task CustomerAsync()
    {
        var name = Required(_customerName, "nombre"); var contact = _customerContact.Text.Trim();
        return Mutate("customer", new { name, contact }, id => _adapter.CreateCustomer(id, name, contact),
            () => { _customerName.Clear(); _customerContact.Clear(); }, "Cliente registrado.");
    }
    private Task LayawayAsync()
    {
        var request = new UiLayawayRequest(Guid.Empty, Selected(_layawayCustomer, "cliente"), Selected(_layawayLocation, "ubicación"),
            new[] { new UiSaleLine(Selected(_layawayVariant, "variante"), Integer(_layawayQuantity, "cantidad")) },
            Amount(_layawayDeposit, "abono inicial"), _deadline.SelectedDate ?? throw Invalid("Selecciona la fecha límite."));
        string? number = null;
        return Mutate("layaway", request, id => number = _adapter.CreateLayaway(request with { OperationId = id }),
            () => _result.Text = $"Apartado creado: {number}", "Apartado y abono registrados.");
    }
    private Task PayLayawayAsync()
    {
        var row = _layaways.SelectedItem as UiLayawayRow ?? throw Invalid("Selecciona un apartado.");
        var amount = Amount(_layawayPayment, "abono");
        return Mutate("layaway-payment", new { row.Id, amount }, id => _adapter.PayLayaway(id, row.Id, amount),
            () => _layawayPayment.Clear(), "Abono registrado. Si el saldo quedó en cero, se entregó el apartado.");
    }
    private Task CancelLayawayAsync()
    {
        var row = _layaways.SelectedItem as UiLayawayRow ?? throw Invalid("Selecciona un apartado.");
        var reason = Required(_layawayReason, "motivo");
        return Mutate("layaway-cancel", new { row.Id, reason }, id => _adapter.CancelLayaway(id, row.Id, reason),
            () => _layawayReason.Clear(), "Apartado cancelado y reserva liberada.");
    }
    private Task GiftAsync()
    {
        var amount = Amount(_giftIssue, "importe de regalo"); var reason = Required(_giftReason, "motivo"); string? code = null;
        return Mutate("gift", new { amount, reason }, id => code = _adapter.IssueGift(id, amount, reason),
            () => { _result.Text = $"Código de regalo emitido: {code}"; _giftIssue.Clear(); _giftReason.Clear(); }, "Regalo emitido.");
    }
    private Task ReportAsync()
    {
        var (from, through) = ReportPeriod(); IReadOnlyList<UiReportRow>? rows = null;
        return _run(() => rows = _adapter.GetReport(from, through), () => _reports.ItemsSource = rows, "Reporte calculado.");
    }
    private Task ExportReportAsync()
    {
        var (from, through) = ReportPeriod();
        var dialog = new SaveFileDialog { Title = "Exportar reporte", Filter = "CSV UTF-8 (*.csv)|*.csv|Excel (*.xlsx)|*.xlsx|PDF (*.pdf)|*.pdf", FileName = $"reporte-{from:yyyyMMdd}-{through:yyyyMMdd}.csv", AddExtension = true };
        if (dialog.ShowDialog() != true) return Task.CompletedTask;
        return _run(() => _adapter.ExportReport(dialog.FileName, from, through), null, "Reporte exportado.");
    }
    private Task BackupAsync()
    {
        var dialog = new SaveFileDialog { Title = "Crear respaldo consistente", Filter = "Respaldo verificado (*.zip)|*.zip", FileName = $"posropa-respaldo-{DateTime.Now:yyyyMMdd-HHmmss}.zip", AddExtension = true };
        if (dialog.ShowDialog() != true) return Task.CompletedTask;
        return _run(() => _adapter.Backup(dialog.FileName), null, "Respaldo creado y verificado.");
    }
    private Task PrintAsync()
    {
        var saleId = Selected(_printSale, "ticket");
        return Mutate("print", saleId, id => _adapter.PrintTicket(id, saleId, true), null, "Solicitud de copia registrada. Consulta el estado de la impresora.");
    }
    private Task DrawerAsync()
    {
        var reason = Required(_drawerReason, "motivo");
        return Mutate("drawer", reason, id => _adapter.OpenDrawer(id, reason), () => _drawerReason.Clear(), "Solicitud de apertura registrada.");
    }

    private async Task Mutate<T>(string key, T payload, Action<Guid> action, Action? success, string message)
    {
        var fingerprint = JsonSerializer.Serialize(payload);
        if (_operations.TryGetValue(key, out var prior) && prior.Fingerprint != fingerprint && _adapter.HasUncertainOperation(prior.Id))
            throw Invalid($"Hay una operación pendiente: {prior.Id}. Consulta su resultado antes de cambiar los datos o iniciar otra operación.");
        if (!_operations.TryGetValue(key, out var operation) || operation.Fingerprint != fingerprint)
            _operations[key] = operation = (fingerprint, Guid.NewGuid());
        await _run(() => action(operation.Id), () => { Refresh(); success?.Invoke(); _operations.Remove(key); }, message);
    }
    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception exception) { await _run(() => throw exception, null, null); }
    }
    private Button ActionButton(string label, Func<Task> action, bool secondary = false)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 6, 8, 6) };
        if (secondary && TryFindResource("Secondary") is Style style) button.Style = style;
        button.Click += async (_, _) => await Guard(action);
        return button;
    }
    private StackPanel Page(string key, string title)
    {
        var body = new StackPanel { Margin = new Thickness(14, 10, 14, 18) };
        var tab = new TabItem { Header = title, Padding = new Thickness(10, 8, 10, 8),
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        _pages.Add(key, tab); _tabs.Items.Add(tab); return body;
    }
    private void ShowPage(string key, bool visible) => _pages[key].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    private string Money(decimal amount) => $"{amount.ToString($"F{_snapshot?.Scale ?? 2}", CultureInfo.InvariantCulture)} {_snapshot?.Currency}";
    private (DateTime From, DateTime Through) ReportPeriod()
    {
        var from = _from.SelectedDate ?? throw Invalid("Selecciona el inicio del período.");
        var through = _through.SelectedDate ?? throw Invalid("Selecciona el final del período.");
        if (through < from) throw Invalid("El final del período debe ser igual o posterior al inicio.");
        return (from.Date, through.Date);
    }
    private static Guid Selected(ComboBox combo, string label) => combo.SelectedValue is Guid id && id != Guid.Empty ? id : throw Invalid($"Selecciona {label}.");
    private static string Required(TextBox input, string label) => input.Text.Trim() is { Length: > 0 } value ? value : throw Invalid($"Introduce {label}.");
    private static int Integer(TextBox input, string label, bool signed = false) => int.TryParse(input.Text.Trim(), NumberStyles.AllowLeadingSign,
        CultureInfo.InvariantCulture, out var value) && (signed ? value != 0 : value > 0) ? value : throw Invalid($"Introduce {label} como un entero {(signed ? "distinto de cero" : "mayor que cero")}.");
    private static decimal Amount(TextBox input, string label, bool signed = false)
    {
        if (!TryAmount(input.Text, out var value) || (!signed && value < 0))
            throw Invalid($"Introduce {label} como importe {(signed ? "con signo" : "positivo o cero")}, sin separadores de miles.");
        return value;
    }
    private static bool TryAmount(string text, out decimal amount) => decimal.TryParse(text.Trim().Replace(',', '.'),
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    private static PosException Invalid(string message) => new("form_validation", message);
    private static TextBox Input(string text = "") => new() { Text = text, MaxLength = 240, MinWidth = 95 };
    private static ComboBox Combo() => new() { MinWidth = 140, IsTextSearchEnabled = true };
    private static void SetItems<T>(ComboBox combo, IReadOnlyList<T> rows, string display, string value)
    {
        var selected = combo.SelectedValue; combo.DisplayMemberPath = display; combo.SelectedValuePath = value;
        combo.ItemsSource = rows; combo.SelectedValue = selected;
        if (combo.SelectedIndex < 0 && rows.Count > 0) combo.SelectedIndex = 0;
    }
    private static DataGrid Grid(params (string Header, string Property)[] columns)
    {
        var grid = new DataGrid { MinHeight = 120, MaxHeight = 300, Margin = new Thickness(0, 8, 0, 10), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        foreach (var (header, property) in columns) grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property), MinWidth = 82, Width = DataGridLength.Auto });
        return grid;
    }
    private static FrameworkElement Field(string label, FrameworkElement input)
    {
        var field = new StackPanel { Margin = new Thickness(0, 0, 12, 3), MinWidth = 150 };
        field.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 9, 0, 5), FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 117, 139)), FontWeight = FontWeights.SemiBold });
        field.Children.Add(input); return field;
    }
    private static FrameworkElement Fields(params (string Label, FrameworkElement Input)[] fields)
    {
        var wrap = new WrapPanel();
        foreach (var field in fields) wrap.Children.Add(Field(field.Label, field.Input));
        return wrap;
    }
    private static FrameworkElement Buttons(params Button[] buttons)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 5) };
        foreach (var button in buttons) wrap.Children.Add(button);
        return wrap;
    }
    private static void Note(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(100, 117, 139)), Margin = new Thickness(0, 4, 0, 10) });
    private static void Section(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold,
        FontSize = 16, Margin = new Thickness(0, 20, 0, 6) });
    private sealed record CartRow(Guid VariantId, string Sku, string Name, int Quantity, decimal Price)
    {
        public decimal Subtotal => Quantity * Price;
    }
}
