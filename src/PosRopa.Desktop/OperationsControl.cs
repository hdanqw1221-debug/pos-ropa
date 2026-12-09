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
        ("Precio", "Price"), ("Subtotal", "Subtotal"), ("Descuento importe", "Discount"), ("Descuento %", "DiscountPercent"));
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
        _discount = Input("0"), _globalPercent = Input("0"), _lineDiscount = Input("0"), _linePercent = Input("0"), _cash = Input("0"), _card = Input("0"), _bank = Input("0"), _paymentReference = Input(),
        _giftCode = Input(), _giftAmount = Input("0"), _salesOpeningFund = Input("0"), _openingFund = Input("0"), _cashAmount = Input("0"),
        _cashReason = Input(), _counted = Input(), _closeReason = Input(), _returnQuantity = Input("1"),
        _returnReason = Input(), _refundReference = Input(), _customerName = Input(), _customerContact = Input(), _layawayQuantity = Input("1"),
        _layawayDeposit = Input("0"), _layawayPayment = Input(), _layawayReason = Input(), _giftIssue = Input(),
        _giftReason = Input(), _drawerReason = Input();
    private readonly CheckBox _nonSalable = new() { Content = "Ajustar existencias no vendibles", Margin = new Thickness(0, 8, 0, 8) },
        _returnSalable = new() { Content = "Prenda apta para volver a vender", IsChecked = true, Margin = new Thickness(0, 8, 0, 8) };
    private readonly CheckBox _scanMode = new() { Content = "Modo lector: proteger importes. Desmarca para introducir pagos o cantidades.", IsChecked = true, Margin = new Thickness(0, 8, 0, 8) };
    private readonly DatePicker _deadline = new() { SelectedDate = DateTime.Today.AddDays(30) },
        _from = new() { SelectedDate = DateTime.Today.AddDays(-30) }, _through = new() { SelectedDate = DateTime.Today };
    private readonly TextBlock _cartTotal = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0) };
    private readonly TextBlock _saleStock = new() { Margin = new Thickness(0, 2, 0, 6), Foreground = new SolidColorBrush(Color.FromRgb(55, 87, 108)), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _paymentSummary = new() { Margin = new Thickness(0, 6, 0, 8), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _cashShiftBanner = new() { Margin = new Thickness(0, 0, 0, 10), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly Border _salesShiftBanner = new() { Background = new SolidColorBrush(Color.FromRgb(254, 243, 199)), BorderBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 12) };
    private readonly StackPanel _openingGroup = new(), _cashMovementGroup = new(), _cashCloseGroup = new();
    private UiOperationsSnapshot? _snapshot;
    private UiSaleEstimate? _lastEstimate;
    private string _lastSessionKey = "";
    private Button? _applyLineDiscount, _exactCash, _quickCopyTicket, _openPrinterTab, _goToSalesFromCash;
    private readonly InventoryWorkspaceControl _inventoryWorkspace;
    private readonly CustomerWorkspaceControl _customerWorkspace;
    private readonly ReportingWorkspaceControl _reportingWorkspace;
    private readonly PrinterWorkspaceControl _printerWorkspace;
    private readonly ShiftApprovalControl _shiftApprovalWorkspace;

    public OperationsControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run, ScannerPreferencesStore? scannerPreferences = null)
    {
        _adapter = adapter; _run = run;
        _scannerPreferences = scannerPreferences ?? new ScannerPreferencesStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa", "scanner-ui.json"));
        _scannerSuffix.ItemsSource = Enum.GetValues<ScannerSuffix>(); _scannerSuffix.SelectedItem = ScannerSuffix.Enter;
        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        Foreground = new SolidColorBrush(Color.FromRgb(24, 48, 68));
        var surface = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var topBar = new DockPanel { LastChildFill = true };
        var refreshButton = ActionButton("Actualizar · F5", RefreshAsync, true);
        refreshButton.Margin = new Thickness(12, 0, 0, 0); refreshButton.Padding = new Thickness(14, 7, 14, 7);
        DockPanel.SetDock(refreshButton, Dock.Right);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        topBar.Children.Add(refreshButton);
        topBar.Children.Add(_summary);
        header.Children.Add(topBar);
        _result.Margin = new Thickness(0, 6, 0, 0);
        header.Children.Add(_result);
        DockPanel.SetDock(header, Dock.Top); surface.Children.Add(header); surface.Children.Add(_tabs); Content = surface;
        BuildSales(); BuildCash(); BuildReturns(); BuildCustomers(); BuildInventory(); BuildPurchases(); BuildReports(); BuildOperations();
        _inventoryWorkspace = new(adapter, RunWorkspaceAsync); _customerWorkspace = new(adapter, RunWorkspaceAsync); _reportingWorkspace = new(adapter, RunWorkspaceAsync);
        AddWorkspace("inventory-management", "Compras y stock", _inventoryWorkspace);
        AddWorkspace("customer-management", "Gestión de clientes", _customerWorkspace);
        AddWorkspace("reporting-management", "Reportes detallados", _reportingWorkspace);
        _printerWorkspace = new(adapter, RunWorkspaceAsync); AddWorkspace("printer-management", "Impresión y cajón", _printerWorkspace);
        _shiftApprovalWorkspace = new(adapter, RunWorkspaceAsync); AddWorkspace("shift-approval", "Aprobación de cierres", _shiftApprovalWorkspace);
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
        _saleVariant.SelectionChanged += (_, _) => UpdateSaleVariantAvailability();
        _saleLocation.SelectionChanged += (_, _) => UpdateSaleVariantAvailability();
        _discount.TextChanged += (_, _) => UpdateCart();
        _globalPercent.TextChanged += (_, _) => UpdateCart();
        foreach (var amountInput in new[] { _cash, _card, _bank, _giftAmount }) amountInput.TextChanged += (_, _) => UpdatePaymentSummary();
        _cartGrid.SelectionChanged += (_, _) => LoadLineDiscount();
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
            _inventoryWorkspace.Reset(); _customerWorkspace.Reset(); _reportingWorkspace.Reset(); _printerWorkspace.Reset(); _shiftApprovalWorkspace.Reset();
            foreach (var input in new[] { _customerName, _customerContact, _cashReason, _closeReason, _returnReason, _refundReference, _drawerReason }) input.Clear();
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
        ShowPage("inventory-management", next.Permissions.Inventory); ShowPage("customer-management", next.Permissions.Customers); ShowPage("reporting-management", next.Permissions.Reports);
        ShowPage("printer-management", next.Permissions.Peripherals);
        ShowPage("shift-approval", next.Permissions.CashMove && next.Permissions.CashClose);
        _inventoryWorkspace.Refresh(next); _customerWorkspace.Refresh(next); _reportingWorkspace.Refresh(next); _printerWorkspace.Refresh(next); _shiftApprovalWorkspace.Refresh(next);
        _salesShiftBanner.Visibility = next.Permissions.Sell && !next.HasOpenShift ? Visibility.Visible : Visibility.Collapsed;
        _cashShiftBanner.Text = next.ShiftSummary;
        _openingGroup.Visibility = next.Permissions.Sell ? Visibility.Visible : Visibility.Collapsed;
        _cashMovementGroup.Visibility = next.Permissions.CashMove ? Visibility.Visible : Visibility.Collapsed;
        _cashCloseGroup.Visibility = next.Permissions.CashClose ? Visibility.Visible : Visibility.Collapsed;
        _discount.IsEnabled = _globalPercent.IsEnabled = _lineDiscount.IsEnabled = _linePercent.IsEnabled = next.Permissions.Discounts;
        if (_applyLineDiscount is not null) _applyLineDiscount.IsEnabled = next.Permissions.Discounts;
        if (_quickCopyTicket is not null) _quickCopyTicket.Visibility = next.Permissions.Peripherals ? Visibility.Visible : Visibility.Collapsed;
        if (_openPrinterTab is not null) _openPrinterTab.Visibility = next.Permissions.Peripherals ? Visibility.Visible : Visibility.Collapsed;
        if (_goToSalesFromCash is not null) _goToSalesFromCash.Visibility = next.Permissions.Sell ? Visibility.Visible : Visibility.Collapsed;
        if (_tabs.SelectedItem is not TabItem selected || selected.Visibility != Visibility.Visible)
            _tabs.SelectedItem = _pages.Values.FirstOrDefault(page => page.Visibility == Visibility.Visible);
        FilterSaleVariants(); UpdateSaleVariantAvailability(); UpdateCart();
    }

    /// <summary>Selecciona una vista operativa disponible, también utilizada por las capturas de aceptación.</summary>
    public void SelectPage(string key)
    {
        if (!_pages.TryGetValue(key, out var page) || page.Visibility != Visibility.Visible)
            throw Invalid("La vista solicitada no está disponible para esta sesión.");
        _tabs.SelectedItem = page;
    }

    /// <summary>Activa el modo lector y enfoca la entrada de código en la pestaña de ventas.</summary>
    public void FocusSalesInput()
    {
        if (_pages["sales"].Visibility != Visibility.Visible) return;
        _scanMode.IsChecked = true;
        _scan.Focus();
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

    /// <summary>Comprueba descuentos, suspensión y reembolso manual con un solo cobro real en una base de ensayo y turno abierto.</summary>
    internal async Task<IReadOnlyList<string>> RunDiscountsSmokeAsync(Guid variantId, Guid locationId)
    {
        var checks = new List<string>();
        void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); checks.Add(message); }
        Refresh(); SelectPage("sales"); ClearCart(); _scanMode.IsChecked = false;
        var variant = _snapshot!.Variants.Single(item => item.Id == variantId);
        var previousSales = _snapshot.Sales.Select(item => item.Id).ToHashSet();
        var previousStock = _snapshot.Inventory.Single(item => item.VariantId == variantId && item.LocationId == locationId).Salable;
        _saleLocation.SelectedValue = locationId; AddCart(variant, 2); _cartGrid.SelectedItem = _cart[0];
        await AdjustSelectedCartAsync(1); Check(_cart.Single().Quantity == 3, "Botón +1 incrementa cantidad de línea en el carrito");
        await AdjustSelectedCartAsync(-1); Check(_cart.Single().Quantity == 2, "Botón −1 reduce cantidad de línea en el carrito");
        async Task SuspendRecover(string description)
        {
            var previousCarts = _suspended.Items.OfType<UiSuspendedCart>().Select(item => item.Id).ToHashSet();
            await SuspendAsync();
            Check(_cart.Count == 0 && _snapshot!.Sales.Count == previousSales.Count, "Carrito con descuentos " + description + " suspendido sin cobro");
            var suspended = _suspended.Items.OfType<UiSuspendedCart>().Single(item => !previousCarts.Contains(item.Id));
            _suspended.SelectedValue = suspended.Id; await RecoverAsync();
        }
        _lineDiscount.Text = "1"; _linePercent.Text = "0"; await ApplyLineDiscountAsync();
        _discount.Text = "1"; _globalPercent.Text = "0"; await SuspendRecover("fijos");
        Check(_cart.Single().Discount == 1m && _cart[0].DiscountBasisPoints == 0 && Amount(_discount, "descuento") == 1m && BasisPoints(_globalPercent, "porcentaje") == 0,
            "Recuperación conserva descuentos fijos de línea y global");
        _cartGrid.SelectedItem = _cart[0]; _lineDiscount.Text = "0"; _linePercent.Text = "5"; await ApplyLineDiscountAsync();
        _discount.Text = "0"; _globalPercent.Text = "5"; await SuspendRecover("porcentuales");
        Check(_cart.Single().Discount == 0m && _cart[0].DiscountBasisPoints == 500 && Amount(_discount, "descuento") == 0m && BasisPoints(_globalPercent, "porcentaje") == 500,
            "Recuperación conserva descuentos porcentuales de línea y global");
        UiSaleEstimate? estimate = null; var request = CurrentSaleRequest();
        await _run(() => estimate = _adapter.QuoteSale(request), null, null);
        Check(estimate is not null && estimate.Discount > 0 && estimate.Total < variant.Price * 2, "Cotización aplica descuentos de línea y global");
        _lastEstimate = estimate; UpdatePaymentSummary();
        await FillExactCashAsync();
        Check(Amount(_cash, "efectivo") == estimate!.Total && _paymentSummary.Text.Contains("Cambio estimado"), "Efectivo exacto calcula saldo pendiente y muestra cambio estimado");
        _cash.Text = "0"; _card.Text = estimate!.Total.ToString(CultureInfo.InvariantCulture); _paymentReference.Text = "DEMO-COBRO-DESCUENTOS";
        await CheckoutAsync();
        var created = _snapshot!.Sales.Where(item => !previousSales.Contains(item.Id)).ToArray();
        Check(created.Length == 1 && _cart.Count == 0 && _snapshot.Inventory.Single(item => item.VariantId == variantId && item.LocationId == locationId).Salable == previousStock - 2,
            "Descuentos confirmados en un único ticket y dos salidas de stock");
        _returnSale.SelectedValue = created[0].Id; _returnVariant.SelectedValue = variantId; _returnLocation.SelectedValue = locationId;
        _returnQuantity.Text = "1"; _returnSalable.IsChecked = true; _refundMethod.SelectedItem = "Tarjeta manual";
        _returnReason.Text = "Devolución parcial de ensayo con descuentos"; _refundReference.Text = "DEMO-REVERSO-DESCUENTOS";
        await ReturnAsync();
        Check(_returnReason.Text.Length == 0 && _snapshot!.Inventory.Single(item => item.VariantId == variantId && item.LocationId == locationId).Salable == previousStock - 1,
            "Reembolso de tarjeta desde formulario conserva referencia y devuelve una unidad");
        _scanMode.IsChecked = true; return checks;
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
        var shiftBox = new StackPanel();
        shiftBox.Children.Add(new TextBlock { Text = "La caja está cerrada. Abre un turno con el fondo inicial para comenzar a cobrar:", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        shiftBox.Children.Add(Fields(("Fondo inicial", _salesOpeningFund)));
        shiftBox.Children.Add(Buttons(ActionButton("Abrir turno de caja ahora", OpenShiftFromSalesAsync), ActionButton("Ir a pestaña Caja", () => { SelectPage("cash"); return Task.CompletedTask; }, true)));
        _salesShiftBanner.Child = shiftBox;
        page.Children.Add(_salesShiftBanner);

        var left = new StackPanel();
        _scan.MinWidth = 0; _scan.HorizontalAlignment = HorizontalAlignment.Stretch;
        left.Children.Add(CompactField("Código del lector o búsqueda (F2 lector · F8 cobrar)", _scan));
        var scannerOptions = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        _scanMode.Content = "Modo lector (protege importes; desmarca para editar pagos)";
        _scanMode.Margin = new Thickness(0); _scanMode.VerticalAlignment = VerticalAlignment.Center;
        scannerOptions.Children.Add(_scanMode);
        left.Children.Add(scannerOptions);

        _saleVariant.MinWidth = 0; _saleVariant.HorizontalAlignment = HorizontalAlignment.Stretch;
        _saleLocation.MinWidth = 0; _saleLocation.HorizontalAlignment = HorizontalAlignment.Stretch;
        var variantRow = new System.Windows.Controls.Grid();
        variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
        variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        var vf = CompactField("Variante", _saleVariant); var qf = CompactField("Cant.", _saleQuantity); var lf = CompactField("Ubicación", _saleLocation);
        System.Windows.Controls.Grid.SetColumn(vf, 0); System.Windows.Controls.Grid.SetColumn(qf, 2); System.Windows.Controls.Grid.SetColumn(lf, 4);
        variantRow.Children.Add(vf); variantRow.Children.Add(qf); variantRow.Children.Add(lf);
        left.Children.Add(variantRow);
        left.Children.Add(_saleStock);

        var cartButtons = Buttons(
            CompactBtn(ActionButton("Agregar al carrito", AddSelectedAsync)),
            CompactBtn(ActionButton("+1", () => AdjustSelectedCartAsync(1), true)),
            CompactBtn(ActionButton("−1", () => AdjustSelectedCartAsync(-1), true)),
            CompactBtn(ActionButton("Quitar", RemoveCartAsync, true)),
            CompactBtn(ActionButton("Vaciar", EmptyCartAsync, true)));
        left.Children.Add(cartButtons);
        _cartGrid.MinHeight = 155; _cartGrid.MaxHeight = 230;
        left.Children.Add(_cartGrid);

        _suspended.MinWidth = 0; _suspended.HorizontalAlignment = HorizontalAlignment.Stretch;
        var suspendRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 2, 0, 2) };
        suspendRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        suspendRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        suspendRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        suspendRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        suspendRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var suspendBtn = CompactBtn(ActionButton("Suspender", SuspendAsync, true)); suspendBtn.VerticalAlignment = VerticalAlignment.Bottom; suspendBtn.Margin = new Thickness(0, 0, 0, 2);
        var recoverBtn = CompactBtn(ActionButton("Recuperar", RecoverAsync, true)); recoverBtn.VerticalAlignment = VerticalAlignment.Bottom; recoverBtn.Margin = new Thickness(0, 0, 0, 2);
        var sf = CompactField("Carrito suspendido", _suspended);
        System.Windows.Controls.Grid.SetColumn(sf, 0); System.Windows.Controls.Grid.SetColumn(suspendBtn, 2); System.Windows.Controls.Grid.SetColumn(recoverBtn, 4);
        suspendRow.Children.Add(sf); suspendRow.Children.Add(suspendBtn); suspendRow.Children.Add(recoverBtn);
        left.Children.Add(suspendRow);

        var ticketsHeader = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
        _quickCopyTicket = CompactBtn(ActionButton("Imprimir copia", QuickCopyTicketAsync, true));
        _openPrinterTab = CompactBtn(ActionButton("Impresión y cajón", () => { SelectPage("printer-management"); return Task.CompletedTask; }, true));
        _quickCopyTicket.Margin = new Thickness(8, 0, 0, 0); _openPrinterTab.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(_openPrinterTab, Dock.Right); DockPanel.SetDock(_quickCopyTicket, Dock.Right);
        ticketsHeader.Children.Add(_openPrinterTab); ticketsHeader.Children.Add(_quickCopyTicket);
        ticketsHeader.Children.Add(new TextBlock { Text = "Tickets confirmados", FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(ticketsHeader);
        _sales.MinHeight = 95; _sales.MaxHeight = 145;
        left.Children.Add(_sales);

        var checkoutBody = new StackPanel();
        var totalBox = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(230, 242, 242)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(180, 218, 218)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = _cartTotal
        };
        checkoutBody.Children.Add(totalBox);
        _saleCustomer.MinWidth = 0; _saleCustomer.HorizontalAlignment = HorizontalAlignment.Stretch;
        checkoutBody.Children.Add(CompactField("Cliente", _saleCustomer));
        checkoutBody.Children.Add(TwoCols(CompactField("Desc. línea ($)", _lineDiscount), CompactField("Desc. línea (%)", _linePercent)));
        _applyLineDiscount = CompactBtn(ActionButton("Aplicar descuento a línea seleccionada", ApplyLineDiscountAsync, true));
        _applyLineDiscount.HorizontalAlignment = HorizontalAlignment.Stretch;
        _applyLineDiscount.Margin = new Thickness(0, 4, 0, 4);
        checkoutBody.Children.Add(_applyLineDiscount);
        checkoutBody.Children.Add(TwoCols(CompactField("Desc. global ($)", _discount), CompactField("Desc. global (%)", _globalPercent)));
        var cobroTitle = new TextBlock { Text = "Cobro / Pagos mixtos", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 6, 0, 2) };
        checkoutBody.Children.Add(cobroTitle);
        checkoutBody.Children.Add(TwoCols(CompactField("Efectivo recibido", _cash), CompactField("Tarjeta (manual)", _card)));
        checkoutBody.Children.Add(TwoCols(CompactField("Transferencia", _bank), CompactField("Referencia terminal/transf.", _paymentReference)));
        checkoutBody.Children.Add(TwoCols(CompactField("Código regalo / saldo", _giftCode), CompactField("Importe regalo", _giftAmount)));
        _paymentSummary.Margin = new Thickness(0, 4, 0, 6);
        checkoutBody.Children.Add(_paymentSummary);
        var estimateButton = CompactBtn(ActionButton("Recalcular total", EstimateAsync, true));
        estimateButton.HorizontalAlignment = HorizontalAlignment.Stretch; estimateButton.Margin = new Thickness(0, 2, 0, 6);
        _exactCash = CompactBtn(ActionButton("Efectivo exacto", FillExactCashAsync, true));
        _exactCash.HorizontalAlignment = HorizontalAlignment.Stretch; _exactCash.Margin = new Thickness(0, 2, 0, 6);
        checkoutBody.Children.Add(TwoCols(estimateButton, _exactCash));
        var checkoutButton = ActionButton("Confirmar y cobrar · F8", CheckoutAsync);
        checkoutButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        checkoutButton.Padding = new Thickness(14, 10, 14, 10);
        checkoutButton.FontSize = 15;
        checkoutButton.Margin = new Thickness(0, 2, 0, 0);
        checkoutBody.Children.Add(checkoutButton);

        var rightCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(223, 230, 239)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            VerticalAlignment = VerticalAlignment.Top,
            Child = checkoutBody
        };

        var salesLayout = new System.Windows.Controls.Grid();
        var wideLeft = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var wideGap = new ColumnDefinition { Width = new GridLength(14) };
        var wideRight = new ColumnDefinition { Width = new GridLength(345) };
        salesLayout.ColumnDefinitions.Add(wideLeft);
        salesLayout.ColumnDefinitions.Add(wideGap);
        salesLayout.ColumnDefinitions.Add(wideRight);
        salesLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        salesLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        System.Windows.Controls.Grid.SetColumn(left, 0); System.Windows.Controls.Grid.SetRow(left, 0);
        System.Windows.Controls.Grid.SetColumn(rightCard, 2); System.Windows.Controls.Grid.SetRow(rightCard, 0);
        salesLayout.Children.Add(left);
        salesLayout.Children.Add(rightCard);
        salesLayout.SizeChanged += (_, _) =>
        {
            var twoColumn = salesLayout.ActualWidth >= 820;
            wideGap.Width = twoColumn ? new GridLength(14) : new GridLength(0);
            wideRight.Width = twoColumn ? new GridLength(345) : new GridLength(0);
            System.Windows.Controls.Grid.SetColumn(rightCard, twoColumn ? 2 : 0);
            System.Windows.Controls.Grid.SetRow(rightCard, twoColumn ? 0 : 1);
            rightCard.Margin = twoColumn ? new Thickness(0) : new Thickness(0, 12, 0, 0);
        };
        page.Children.Add(salesLayout);
    }

    private void BuildCash()
    {
        var page = Page("cash", "Caja");
        page.Children.Add(_cashShiftBanner);
        _goToSalesFromCash = ActionButton("Ir a Ventas (POS)", () => { SelectPage("sales"); FocusSalesInput(); return Task.CompletedTask; }, true);
        page.Children.Add(Buttons(_goToSalesFromCash));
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
        page.Children.Add(Field("Referencia de reversión de tarjeta / transferencia de reembolso", _refundReference));
        Note(page, "Para tarjeta o transferencia, realiza la reversión en el proveedor y registra su comprobante. Este registro manual no envía dinero al banco.");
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
    private void AddCart(UiVariant variant, int quantity, decimal discount = 0, int discountBasisPoints = 0)
    {
        var existing = _cart.FindIndex(line => line.VariantId == variant.Id);
        if (existing >= 0) _cart[existing] = _cart[existing] with { Quantity = checked(_cart[existing].Quantity + quantity) };
        else _cart.Add(new CartRow(variant.Id, variant.Sku, variant.Name, quantity, variant.Price, discount, discountBasisPoints));
        UpdateCart();
    }
    private Task RemoveCartAsync()
    {
        if (_cartGrid.SelectedItem is CartRow selected) _cart.RemoveAll(line => line.VariantId == selected.VariantId);
        UpdateCart(); return Task.CompletedTask;
    }
    private Task AdjustSelectedCartAsync(int delta)
    {
        var selected = _cartGrid.SelectedItem as CartRow ?? throw Invalid("Selecciona una línea del carrito para ajustar su cantidad.");
        var index = _cart.FindIndex(line => line.VariantId == selected.VariantId);
        var nextQuantity = checked(_cart[index].Quantity + delta);
        if (nextQuantity <= 0) _cart.RemoveAt(index);
        else _cart[index] = _cart[index] with { Quantity = nextQuantity };
        UpdateCart();
        if (nextQuantity > 0) _cartGrid.SelectedItem = _cart[index];
        return Task.CompletedTask;
    }
    private void LoadLineDiscount()
    {
        if (_cartGrid.SelectedItem is not CartRow line) return;
        _lineDiscount.Text = line.Discount.ToString(CultureInfo.InvariantCulture);
        _linePercent.Text = line.DiscountPercent.ToString(CultureInfo.InvariantCulture);
    }
    private Task ApplyLineDiscountAsync()
    {
        if (_snapshot?.Permissions.Discounts != true) throw Invalid("No tienes permiso para aplicar descuentos.");
        var line = _cartGrid.SelectedItem as CartRow ?? throw Invalid("Selecciona la línea del carrito que deseas descontar.");
        var amount = Amount(_lineDiscount, "descuento de línea"); var basisPoints = BasisPoints(_linePercent, "descuento de línea");
        if (amount > 0 && basisPoints > 0) throw Invalid("Elige descuento fijo o porcentual para esta línea; deja la otra modalidad en cero.");
        var index = _cart.FindIndex(item => item.VariantId == line.VariantId);
        _cart[index] = line with { Discount = amount, DiscountBasisPoints = basisPoints }; UpdateCart(); return Task.CompletedTask;
    }
    private Task EmptyCartAsync() { ClearCart(); return Task.CompletedTask; }
    private void ClearCart()
    {
        _cart.Clear(); _lastEstimate = null; _discount.Text = _globalPercent.Text = _lineDiscount.Text = _linePercent.Text = "0"; _cash.Text = _card.Text = _bank.Text = _giftAmount.Text = "0";
        _paymentReference.Clear(); _giftCode.Clear(); _operations.Remove("sale"); UpdateCart();
    }
    private void UpdateCart()
    {
        _lastEstimate = null;
        var selected = (_cartGrid.SelectedItem as CartRow)?.VariantId;
        _cartGrid.ItemsSource = _cart.ToList();
        if (selected is Guid variantId) _cartGrid.SelectedItem = _cart.FirstOrDefault(line => line.VariantId == variantId);
        var subtotal = _cart.Sum(line => line.Subtotal);
        var scale = _snapshot?.Scale ?? 2; var currency = _snapshot?.Currency ?? "";
        _cartTotal.Text = $"{_cart.Sum(line => line.Quantity)} prendas · Subtotal {subtotal.ToString($"F{scale}", CultureInfo.InvariantCulture)} {currency} · " +
            "Pulsa Recalcular para aplicar descuentos, promociones e impuestos.";
        UpdatePaymentSummary();
    }
    private void UpdateSaleVariantAvailability()
    {
        if (_snapshot is null || _saleVariant.SelectedItem is not UiVariant variant || _saleLocation.SelectedItem is not UiLocation location)
        {
            _saleStock.Text = ""; return;
        }
        var row = _snapshot.Inventory.FirstOrDefault(entry => entry.VariantId == variant.Id && entry.LocationId == location.Id);
        var available = row?.Available ?? 0;
        var reserved = row?.Reserved ?? 0;
        _saleStock.Text = $"Disponible en {location.Name}: {available} u." + (reserved > 0 ? $" (Reservado en apartados: {reserved} u.)" : "") + $" · Precio {Money(variant.Price)}";
    }
    private void UpdatePaymentSummary()
    {
        if (_cart.Count == 0) { _paymentSummary.Text = ""; return; }
        var target = _lastEstimate?.Total ?? _cart.Sum(line => line.Subtotal);
        var cash = TryAmount(_cash.Text, out var c) && c >= 0 ? c : 0m;
        var card = TryAmount(_card.Text, out var k) && k >= 0 ? k : 0m;
        var bank = TryAmount(_bank.Text, out var b) && b >= 0 ? b : 0m;
        var gift = TryAmount(_giftAmount.Text, out var g) && g >= 0 ? g : 0m;
        var paid = cash + card + bank + gift;
        var nonCash = card + bank + gift;
        var diff = paid - target;
        var balanceLabel = nonCash > target ? $"Exceso sin efectivo: {Money(nonCash - target)}" : diff >= 0 ? $"Cambio estimado: {Money(diff)}" : $"Faltante por cubrir: {Money(-diff)}";
        _paymentSummary.Text = $"{(_lastEstimate is null ? "Subtotal base" : "Total cotizado")}: {Money(target)} · Pagos ingresados: {Money(paid)} · {balanceLabel}";
    }
    private Task FillExactCashAsync()
    {
        if (_scanMode.IsChecked == true) throw Invalid("Desmarca el modo lector para ajustar importes de pago.");
        if (_cart.Count == 0) throw Invalid("Agrega al menos una prenda al carrito.");
        var target = _lastEstimate?.Total ?? _cart.Sum(line => line.Subtotal);
        var nonCash = Amount(_card, "tarjeta") + Amount(_bank, "transferencia") + Amount(_giftAmount, "importe de regalo");
        var remaining = Math.Max(0m, target - nonCash);
        _cash.Text = remaining.ToString($"F{_snapshot?.Scale ?? 2}", CultureInfo.InvariantCulture);
        return Task.CompletedTask;
    }
    private Task QuickCopyTicketAsync()
    {
        var sale = _sales.SelectedItem as UiSaleRow ?? _snapshot?.Sales.FirstOrDefault() ?? throw Invalid("No hay tickets confirmados para imprimir.");
        return Mutate("sale-quick-copy", sale.Id, id => _adapter.PrintTicket(id, sale.Id, true), null, $"Copia solicitada para {sale.Ticket}. Revisa Impresión y cajón.");
    }
    private void ProtectAmounts()
    {
        var locked = _scanMode.IsChecked == true;
        foreach (var input in new[] { _cash, _card, _bank, _discount, _globalPercent, _lineDiscount, _linePercent, _giftAmount, _saleQuantity }) input.IsReadOnly = locked;
        if (_exactCash is not null) _exactCash.IsEnabled = !locked;
        if (locked) _scan.Focus();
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
        var discount = Amount(_discount, "descuento"); var globalBasisPoints = BasisPoints(_globalPercent, "descuento global");
        if (discount > 0 && globalBasisPoints > 0) throw Invalid("Elige descuento global fijo o porcentual; deja la otra modalidad en cero.");
        return new(Guid.Empty, Selected(_saleLocation, "ubicación"), _cart.Select(row => new UiSaleLine(row.VariantId, row.Quantity, row.Discount, row.DiscountBasisPoints)).ToArray(),
            discount, Amount(_cash, "efectivo"), Amount(_card, "tarjeta"), Amount(_bank, "transferencia"), _paymentReference.Text.Trim(), customer,
            _giftCode.Text.Trim(), Amount(_giftAmount, "importe de regalo"), globalBasisPoints);
    }
    private Task EstimateAsync()
    {
        var request = CurrentSaleRequest(); UiSaleEstimate? estimate = null;
        return _run(() => estimate = _adapter.QuoteSale(request), () => { _lastEstimate = estimate; _cartTotal.Text = $"TOTAL {Money(estimate!.Total)} · Descuento {Money(estimate.Discount)} · Impuesto {Money(estimate.Tax)}"; UpdatePaymentSummary(); }, "Cotización actualizada. Se revalidará al confirmar.");
    }
    private Task SuspendAsync()
    {
        var request = CurrentSaleRequest();
        return Mutate("cart-suspend", request, id => _adapter.SuspendCart(id, request.LocationId, request.Lines, request.CustomerId, request.Discount, request.GlobalDiscountBasisPoints), ClearCart, "Carrito suspendido sin reservar existencias.");
    }
    private Task RecoverAsync()
    {
        if (_cart.Count > 0) throw Invalid("Suspende o vacía el carrito actual antes de recuperar otro.");
        var selected = Selected(_suspended, "carrito suspendido"); UiSuspendedCart? cart = null;
        return Mutate("cart-recover", selected, id => cart = _adapter.RecoverCart(id, selected), () =>
        {
            _saleLocation.SelectedValue = cart!.LocationId; _saleCustomer.SelectedValue = cart.CustomerId ?? Guid.Empty;
            _discount.Text = cart.Discount.ToString(CultureInfo.InvariantCulture); _globalPercent.Text = (cart.GlobalDiscountBasisPoints / 100m).ToString(CultureInfo.InvariantCulture);
            foreach (var line in cart.Lines) AddCart(_snapshot!.Variants.Single(item => item.Id == line.VariantId), line.Quantity, line.Discount, line.DiscountBasisPoints);
        }, "Carrito recuperado con precios actuales; el stock se comprobará al cobrar.");
    }
    private Task OpenShiftAsync()
    {
        var amount = Amount(_openingFund, "fondo inicial");
        return Mutate("shift-open", amount, id => _adapter.OpenShift(id, amount), null, "Turno de caja abierto.");
    }
    private Task OpenShiftFromSalesAsync()
    {
        var amount = Amount(_salesOpeningFund, "fondo inicial");
        return Mutate("shift-open", amount, id => _adapter.OpenShift(id, amount), () => { _salesOpeningFund.Text = "0"; FocusSalesInput(); }, "Turno de caja abierto. Ya puedes cobrar.");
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
            _refundMethod.SelectedItem as string ?? "Efectivo", Required(_returnReason, "motivo"), _refundReference.Text.Trim());
        return Mutate("return", request, id => _adapter.ReturnSale(request with { OperationId = id }),
            () => { _returnQuantity.Clear(); _returnReason.Clear(); _refundReference.Clear(); }, "Devolución confirmada.");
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
        var committed = false; var applied = false;
        var completed = await _run(() => { action(operation.Id); committed = true; }, () => { applied = true; success?.Invoke(); _operations.Remove(key); Refresh(); }, message);
        if (!completed && committed)
        {
            if (!applied) success?.Invoke(); _operations.Remove(key);
            _result.Text = message + " La actualización de saldos no se completó. Actualiza los datos; conserva el documento confirmado.";
        }
    }
    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception exception) { await _run(() => throw exception, null, null); }
    }
    private Task<bool> RunWorkspaceAsync(Action action, Action? success, string? message) =>
        _run(action, () => { Refresh(); success?.Invoke(); }, message);
    private void AddWorkspace(string key, string title, UIElement control)
    {
        var tab = new TabItem { Header = title, Content = control, Padding = new Thickness(10, 8, 10, 8) };
        _pages.Add(key, tab); _tabs.Items.Add(tab);
    }
    internal async Task<IReadOnlyList<string>> RunWorkspacesSmokeAsync(Guid first, Guid second, Guid origin, Guid destination, Guid customerId, Guid layawayId,
        Guid saleId, DateOnly date, string output, Action<string> capture)
    {
        var checks = new List<string>();
        SelectPage("inventory-management"); checks.AddRange(await _inventoryWorkspace.RunSmokeAsync(first, second, origin, destination)); capture("audit-inventario-multilinea.png");
        SelectPage("customer-management"); checks.AddRange(await _customerWorkspace.RunSmokeAsync(customerId, layawayId)); capture("audit-clientes-completo.png");
        SelectPage("reporting-management"); checks.AddRange(await _reportingWorkspace.RunSmokeAsync(first, saleId, date, output)); capture("audit-reportes-detallados.png");
        return checks;
    }
    internal async Task<IReadOnlyList<string>> RunPrinterSmokeAsync(Guid saleId, Guid? closedShiftId, Action<string> capture)
    {
        Refresh(); SelectPage("printer-management");
        var checks = await _printerWorkspace.RunSmokeAsync(saleId, closedShiftId);
        capture("audit-impresion-y-cajon.png"); return checks;
    }
    internal async Task<IReadOnlyList<string>> RunShiftApprovalSmokeAsync(Guid shiftId, Guid countId, Action<string> capture)
    {
        Refresh(); SelectPage("shift-approval");
        var checks = await _shiftApprovalWorkspace.RunSmokeAsync(shiftId, countId);
        capture("audit-aprobacion-cierre.png"); return checks;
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
    private static int BasisPoints(TextBox input, string label)
    {
        var percent = Amount(input, label);
        if (percent > 100 || percent * 100 != decimal.Truncate(percent * 100)) throw Invalid($"Introduce {label} entre cero y cien, con hasta dos decimales porcentuales.");
        return (int)(percent * 100);
    }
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
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false,
            MinHeight = 120, MaxHeight = 300, Margin = new Thickness(0, 8, 0, 10), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        foreach (var (header, property) in columns) grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property), MinWidth = 82, Width = DataGridLength.Auto });
        return grid;
    }
    private static Button CompactBtn(Button button) { button.Padding = new Thickness(11, 7, 11, 7); button.Margin = new Thickness(0, 3, 6, 4); return button; }
    private static FrameworkElement CompactField(string label, FrameworkElement input)
    {
        if (input is TextBox box) { box.MinWidth = 0; box.MinHeight = 32; box.Padding = new Thickness(8, 5, 8, 5); }
        else if (input is ComboBox combo) { combo.MinHeight = 32; combo.Padding = new Thickness(6, 4, 6, 4); }
        var field = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
        field.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 2, 0, 2), FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 117, 139)), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        field.Children.Add(input); return field;
    }
    private static System.Windows.Controls.Grid TwoCols(FrameworkElement first, FrameworkElement second)
    {
        var grid = new System.Windows.Controls.Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        System.Windows.Controls.Grid.SetColumn(first, 0); System.Windows.Controls.Grid.SetColumn(second, 2);
        grid.Children.Add(first); grid.Children.Add(second);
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
    private sealed record CartRow(Guid VariantId, string Sku, string Name, int Quantity, decimal Price, decimal Discount = 0, int DiscountBasisPoints = 0)
    {
        public decimal Subtotal => Quantity * Price;
        public decimal DiscountPercent => DiscountBasisPoints / 100m;
    }
}
