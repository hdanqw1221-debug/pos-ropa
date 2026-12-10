using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Configuración comercial, conteos, mantenimiento y conciliación con permisos del servicio.</summary>
/// <remarks>Captura valores en el hilo visual antes de ejecutar operaciones mediante RunAsync de la ventana.</remarks>
public sealed class AdvancedOperationsControl : UserControl
{
    private readonly PosService _service;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly TabControl _tabs = new();
    private readonly Dictionary<string, TabItem> _pages = [];
    private readonly Dictionary<string, (string Payload, Guid Id)> _operations = [];
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private StoreProfile? _profile;
    private string _sessionKey = "";
    private IReadOnlyList<CatalogItem> _catalog = [];
    private IReadOnlyList<PhysicalCountRecord> _physicalCounts = [];
    private IReadOnlyList<IntegratedPaymentRecord> _paymentRecords = [];
    private IReadOnlyList<SaleRecord> _exchangeSales = [];
    private PhysicalCountRecord? _activeCount;
    private Guid? _priceId, _promotionId;
    private readonly ObservableCollection<TaxRow> _taxRows = [];
    private readonly ObservableCollection<CountRow> _countRows = [];
    private readonly ObservableCollection<DenominationRow> _denominationRows = [];
    private readonly TextBox _returnDays = Input("30"), _discountLimit = Input("30"), _differenceLimit = Input("2"),
        _priceAmount = Input("0"), _promotionName = Input(), _promotionCategory = Input(), _promotionQuantity = Input("2"),
        _promotionPercent = Input("10"), _promotionPriority = Input("0"), _countReason = Input(), _denominationReason = Input(),
        _promotionFixed = Input("0"), _promotionCap = Input(), _promotionApplications = Input("1"), _promotionCombo = Input(),
        _printerName = Input("Impresora simulada"), _printerEncoding = Input("ibm850"), _printerCodePage = Input("2"),
        _printerHost = Input(), _printerPort = Input("9100"), _printerTimeout = Input("3000"), _printerFeed = Input("3"),
        _backupDirectory = Input(), _backupInterval = Input("24"), _backupKeep = Input("7"), _restoreArchive = Input(),
        _restoreDirectory = Input(), _integrationQuantity = Input("1"), _integrationReason = Input(), _billingReference = Input();
    private readonly TextBox _exchangeReturned = Input("1"), _exchangeQuantity = Input("1"), _exchangeApplied = Input("0"),
        _exchangeReceived = Input("0"), _exchangeReference = Input(), _exchangeReason = Input(), _balanceCode = Input(), _balanceReason = Input();
    private readonly TextBox _closureCopyReason = Input();
    private readonly CheckBox _allowFiscalPending = Check("Permitir ticket interno mientras se resuelve la emisión fiscal", true),
        _autoOpenDrawer = Check("Abrir cajón automáticamente al confirmar efectivo", false),
        _autoPrintTickets = Check("Imprimir ticket automáticamente al confirmar la venta", false),
        _promotionStackable = Check("Permitir acumular esta promoción con otras compatibles", false),
        _cancelLayawayCredit = Check("Conservar el anticipo como crédito de tienda al cancelar", true),
        _promotionActive = Check("Promoción activa", true), _printerCut = Check("Cortar al terminar", true),
        _backupEnabled = Check("Crear respaldos automáticamente mientras el programa esté abierto", false);
    private readonly ComboBox _priceVariant = Combo(), _countLocation = Combo(), _countCondition = Combo(), _countSelector = Combo(),
        _printerTransport = Combo(), _printerPaper = Combo(), _integrationVariant = Combo(), _integrationLocation = Combo();
    private readonly ComboBox _exchangeSale = Combo(), _exchangeLine = Combo(), _exchangeVariant = Combo(), _exchangeLocation = Combo(),
        _exchangeCondition = Combo(), _exchangeTender = Combo(), _advancedLayaway = Combo();
    private readonly DatePicker _priceFrom = DateInput(), _priceUntil = DateInput(30), _promotionFrom = DateInput(), _promotionUntil = DateInput(30);
    private readonly ListBox _countVariants = new() { SelectionMode = SelectionMode.Extended, MaxHeight = 170, MinHeight = 90 };
    private readonly DataGrid _taxGrid = Grid(), _pricesGrid = Grid(), _promotionsGrid = Grid(), _countGrid = Grid(),
        _shiftGrid = Grid(), _denominationGrid = Grid(), _paymentsGrid = Grid(), _fiscalGrid = Grid();
    private readonly StackPanel _pricesGroup = new(), _promotionsGroup = new(), _fiscalGroup = new();
    private readonly ScannerPreferencesStore _scannerPreferences;
    private readonly ComboBox _scannerSuffix = Combo();
    private readonly TextBox _scannerPrefix = Input(), _scannerDevice = Input(), _scannerTestInput = Input();
    private readonly TextBlock _scannerTestResult = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(55, 87, 108)), Margin = new Thickness(0, 6, 0, 0) };
    private Button? _restoreButton, _planButton, _compensateButton, _retryPaymentButton;
    private readonly TerminalManagementControl _terminalManagement;
    private readonly ProductionReadinessControl _production;

    public AdvancedOperationsControl(PosService service, Func<Action, Action?, string?, Task<bool>> run, ScannerPreferencesStore? scannerPreferences = null)
    {
        _service = service; _run = run;
        _scannerPreferences = scannerPreferences ?? new ScannerPreferencesStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa", "scanner-ui.json"));
        _promotionCombo.AcceptsReturn = true; _promotionCombo.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _promotionCombo.Height = 100; _promotionCombo.MinWidth = 380; _promotionCombo.MaxLength = 6000;
        Foreground = new SolidColorBrush(Color.FromRgb(24, 48, 68));
        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        var dock = new DockPanel { Background = Background };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(_summary); header.Children.Add(Buttons(Button("Actualizar", RefreshAsync, true))); header.Children.Add(_result);
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header); dock.Children.Add(_tabs); Content = dock;
        BuildPolicy(); BuildPrices(); BuildPhysicalCounts(); BuildDenominations(); BuildPrinter(); BuildBackups(); BuildIntegrations(); BuildExchanges();
        _terminalManagement = new(service, run);
        var terminalPage = new TabItem { Header = "Cajas y terminales", Content = _terminalManagement };
        _pages.Add("terminals", terminalPage); _tabs.Items.Add(terminalPage);
        _production = new(service, run);
        var productionPage = new TabItem { Header = "Preparar producción", Content = _production };
        _pages.Add("production", productionPage); _tabs.Items.Add(productionPage);
        _pricesGrid.SelectionChanged += (_, _) => LoadSelectedPrice();
        _promotionsGrid.SelectionChanged += (_, _) => LoadSelectedPromotion();
        _countSelector.SelectionChanged += (_, _) => LoadSelectedCount();
        _exchangeSale.SelectionChanged += (_, _) => LoadExchangeLines();
    }

    /// <summary>Recarga datos autorizados y oculta las herramientas que no correspondan al operador.</summary>
    public void Refresh()
    {
        var session = _service.GetSession();
        if (session is null || session.IsLocked)
        {
            _terminalManagement.Reset();
            _production.Reset();
            foreach (var page in _pages.Values) page.Visibility = Visibility.Collapsed;
            _result.Text = "Inicia o desbloquea la sesión para continuar."; return;
        }
        _profile = _service.GetPublicProfile()!;
        var key = session.UserId.ToString() + _profile.TerminalId;
        var changedSession = key != _sessionKey;
        if (changedSession)
        {
            _sessionKey = key; _operations.Clear(); _priceId = null; _promotionId = null; _result.Text = "";
            foreach (var input in new[] { _integrationReason, _billingReference, _countReason, _denominationReason, _exchangeReason, _exchangeReference, _balanceCode, _balanceReason }) input.Clear();
            _denominationRows.Clear();
            var defaults = _profile.CurrencyCode == "COP" ? new decimal[] { 100000, 50000, 20000, 10000, 5000, 2000, 1000, 500, 200, 100, 50 } :
                new decimal[] { 100, 50, 20, 10, 5, 2, 1, .5m, .2m, .1m, .05m, .02m, .01m };
            foreach (var value in defaults.Where(value => value * CatalogRules.Factor(_profile.CurrencyScale) == decimal.Truncate(value * CatalogRules.Factor(_profile.CurrencyScale))))
                _denominationRows.Add(new() { Value = value.ToString(CultureInfo.InvariantCulture), Quantity = "0" });
        }
        var settings = _service.HasPermission(Permissions.SettingsManage);
        var catalog = _service.HasPermission(Permissions.CatalogManage);
        var discount = _service.HasPermission(Permissions.Discount);
        var inventory = _service.HasPermission(Permissions.InventoryAdjust);
        var close = _service.HasPermission(Permissions.CashClose);
        var backup = _service.HasPermission(Permissions.Backup);
        var restore = _service.HasPermission(Permissions.Restore);
        var sell = _service.HasPermission(Permissions.Sell);
        var integrations = _service.HasPermission(Permissions.IntegrationsManage);
        var returns = _service.HasPermission(Permissions.Returns);
        Show("policy", settings); Show("prices", catalog || discount); Show("counts", inventory); Show("denominations", close);
        Show("printer", settings && sell); Show("backup", backup); Show("integrations", sell || integrations);
        Show("exchanges", returns && sell); Show("terminals", settings); _terminalManagement.Refresh();
        Show("production", settings && backup); _production.Refresh();
        _summary.Text = $"Herramientas de operación · {_profile.CurrencyCode} · {_profile.BranchName} · {_profile.RegisterName}";
        if (catalog || inventory || sell)
        {
            _catalog = _service.SearchCatalog();
            var variants = _catalog.Select(item => new Choice(item.VariantId, $"{item.Sku} · {item.Name} · {item.Size} · {item.Color}")).ToArray();
            SetItems(_priceVariant, variants); SetItems(_integrationVariant, variants); SetItems(_exchangeVariant, variants);
            var selectedVariants = _countVariants.SelectedItems.OfType<Choice>().Select(item => item.Id).ToHashSet();
            _countVariants.ItemsSource = variants; _countVariants.DisplayMemberPath = nameof(Choice.Label);
            foreach (var item in variants.Where(item => selectedVariants.Contains(item.Id) || selectedVariants.Count == 0)) _countVariants.SelectedItems.Add(item);
            var locations = _service.GetInventoryLocations().Select(item => new Choice(item.Id, item.Name)).ToArray();
            SetItems(_countLocation, locations); SetItems(_integrationLocation, locations); SetItems(_exchangeLocation, locations);
        }
        if (settings)
        {
            var configuration = _service.GetCommerceConfiguration();
            _returnDays.Text = configuration.Policy.ReturnDays.ToString(CultureInfo.InvariantCulture);
            _discountLimit.Text = (configuration.Policy.MaximumDiscountBasisPoints / 100m).ToString(CultureInfo.InvariantCulture);
            _differenceLimit.Text = AmountText(configuration.Policy.CloseDifferenceLimitMinor); _allowFiscalPending.IsChecked = configuration.Policy.AllowFiscalPending;
            _autoOpenDrawer.IsChecked = configuration.Policy.AutoOpenDrawerOnCash; _autoPrintTickets.IsChecked = configuration.Policy.AutoPrintTickets;
            _taxRows.Clear();
            foreach (var tax in configuration.Taxes) _taxRows.Add(new() { Profile = tax.Profile, Percent = (tax.BasisPoints / 100m).ToString(CultureInfo.InvariantCulture), Mode = tax.Mode });
        }
        _pricesGroup.Visibility = catalog ? Visibility.Visible : Visibility.Collapsed;
        _promotionsGroup.Visibility = discount ? Visibility.Visible : Visibility.Collapsed;
        if (catalog) SetGrid(_pricesGrid, _service.GetPricePeriods().Select(period => new PriceView(period.Id,
            _catalog.FirstOrDefault(item => item.VariantId == period.VariantId)?.Sku ?? period.VariantId.ToString(),
            LocalDate(period.FromUtc).ToShortDateString(), LocalDate(period.ToUtc).ToShortDateString(), Money(period.PriceMinor), period)).ToArray());
        if (discount) SetGrid(_promotionsGrid, _service.GetPromotions().Select(item => new PromotionView(item.Id, item.Name, item.Category,
            item.MinimumQuantity, item.FixedDiscountMinor > 0 ? Money(item.FixedDiscountMinor) : (item.DiscountBasisPoints / 100m).ToString(CultureInfo.InvariantCulture) + "%", item.Active ? "Activa" : "Inactiva", item)).ToArray());
        if (inventory)
        {
            _physicalCounts = _service.GetPhysicalCounts();
            SetItems(_countSelector, _physicalCounts.OrderByDescending(item => item.CreatedUtc).Select(item => new Choice(item.Id,
                $"{LocalDate(item.CreatedUtc):g} · {item.Lines.Count} variantes · {(item.Status == PhysicalCountStatus.Open ? "Abierto" : "Aplicado")}")).ToArray());
            LoadSelectedCount();
        }
        if (close) SetGrid(_shiftGrid, _service.ListShifts().Select(item => new ShiftViewRow(item.Shift.Id,
            item.Shift.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), item.Shift.ClosedUtc is null ? "Abierto" : "Cerrado",
            item.ExpectedMinor is long expected ? Money(expected) : "Oculto hasta registrar conteo",
            item.Counts.Count > 0 ? Money(item.Counts[^1].CountedMinor) : "Sin conteo",
            item.DifferenceMinor is long difference ? Money(difference) : "—", item)).ToArray());
        if (settings && sell)
        {
            var printer = _service.GetPrinterProfile(); _printerName.Text = printer.Name; _printerEncoding.Text = printer.EncodingName;
            _printerCodePage.Text = printer.EscPosCodePage.ToString(CultureInfo.InvariantCulture); _printerHost.Text = printer.Host;
            _printerPort.Text = printer.Port.ToString(CultureInfo.InvariantCulture); _printerTimeout.Text = printer.TimeoutMilliseconds.ToString(CultureInfo.InvariantCulture);
            _printerFeed.Text = printer.FeedLines.ToString(CultureInfo.InvariantCulture); _printerCut.IsChecked = printer.Cut;
            _printerTransport.SelectedValue = printer.Transport; _printerPaper.SelectedValue = printer.PaperWidthMm;
            try
            {
                var scanner = _scannerPreferences.Load();
                _scannerSuffix.SelectedItem = scanner.Suffix;
                _scannerPrefix.Text = scanner.Prefix;
                _scannerDevice.Text = scanner.DeviceName;
            }
            catch (PosException ex)
            {
                _scannerSuffix.SelectedItem = ScannerSuffix.Enter;
                _scannerTestResult.Text = ex.Message;
            }
        }
        if (backup)
        {
            var plan = _service.GetBackupPlan(); _backupEnabled.IsChecked = plan?.Enabled ?? false;
            _backupDirectory.Text = plan?.Directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Respaldos POS Ropa");
            _backupInterval.Text = (plan?.IntervalHours ?? 24).ToString(CultureInfo.InvariantCulture); _backupKeep.Text = (plan?.KeepCount ?? 7).ToString(CultureInfo.InvariantCulture);
            if (_restoreDirectory.Text.Length == 0) _restoreDirectory.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopaRecuperado-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            if (_planButton is not null) _planButton.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
            if (_restoreButton is not null) _restoreButton.Visibility = restore ? Visibility.Visible : Visibility.Collapsed;
        }
        if (sell)
        {
            _paymentRecords = _service.ListIntegratedPayments();
            SetGrid(_paymentsGrid, _paymentRecords.Select(item => new PaymentView(item.Id, LocalDate(item.CreatedUtc).ToString("g", CultureInfo.CurrentCulture),
                Money(item.AmountMinor), State(item.State), item.ProviderApproved ? "Sí" : "No", item.SaleId is null ? "Pendiente" : "Aplicada", item.Reference, Explanation(item.LastError), item)).ToArray());
        }
        if (_compensateButton is not null) _compensateButton.Visibility = integrations ? Visibility.Visible : Visibility.Collapsed;
        if (_retryPaymentButton is not null) _retryPaymentButton.Visibility = integrations ? Visibility.Visible : Visibility.Collapsed;
        _fiscalGroup.Visibility = integrations ? Visibility.Visible : Visibility.Collapsed;
        if (integrations)
        {
            var sales = sell ? _service.ListSales().ToDictionary(item => item.Id, item => item.Number) : [];
            SetGrid(_fiscalGrid, _service.ListFiscalOperations().Select(item => new FiscalView(item.Id,
                sales.GetValueOrDefault(item.DocumentId, item.DocumentId.ToString()), State(item.State), item.Attempts, item.Reference, Explanation(item.LastError))).ToArray());
        }
        if (returns && sell)
        {
            _exchangeSales = _service.ListSales();
            SetItems(_exchangeSale, _exchangeSales.Select(item => new Choice(item.Id, $"{item.Number} · {Money(item.TotalMinor)}")).ToArray());
            LoadExchangeLines();
            if (_service.HasPermission(Permissions.CustomersManage))
                SetItems(_advancedLayaway, _service.ListLayaways().Where(item => item.Status == LayawayStatus.Reserved).Select(item =>
                    new Choice(item.Id, $"{item.Id.ToString()[..8]} · Vence {LocalDate(item.ExpiresUtc):d} · Anticipo {Money(item.DepositedMinor)}")).ToArray());
        }
        if (_tabs.SelectedItem is not TabItem selected || selected.Visibility != Visibility.Visible)
            _tabs.SelectedItem = _pages.Values.FirstOrDefault(page => page.Visibility == Visibility.Visible);
    }

    public void SelectPage(string key)
    {
        if (!_pages.TryGetValue(key, out var page) || page.Visibility != Visibility.Visible) throw Invalid("Esta herramienta no está disponible para el operador actual.");
        _tabs.SelectedItem = page;
    }
    /// <summary>Recorrido aislado del formulario de registro de cajas y terminales.</summary>
    public Task<IReadOnlyList<string>> RunTerminalSmokeAsync() => _terminalManagement.RunSmokeAsync();

    private void BuildPolicy()
    {
        var page = Page("policy", "Política e impuestos");
        Note(page, "Los impuestos son parámetros del comercio. Comprueba su configuración antes de usar datos reales.");
        page.Children.Add(Fields(("Plazo de devolución, días", _returnDays), ("Descuento manual máximo, %", _discountLimit), ("Diferencia de caja sin supervisor", _differenceLimit)));
        page.Children.Add(_allowFiscalPending);
        page.Children.Add(_autoOpenDrawer); page.Children.Add(_autoPrintTickets);
        Note(page, "La apertura automática requiere efectivo y un perfil compatible de esta terminal. Reimprimir nunca vuelve a abrir el cajón.");
        Note(page, "Si desactivas la emisión pendiente, el cobro se bloqueará hasta disponer de un proveedor fiscal certificado.");
        Columns(_taxGrid, ("Perfil de la variante", nameof(TaxRow.Profile)), ("Tasa %", nameof(TaxRow.Percent)));
        _taxGrid.IsReadOnly = false;
        _taxGrid.Columns.Add(new DataGridComboBoxColumn { Header = "Tratamiento", ItemsSource = new[] { new ModeChoice(TaxMode.Exempt, "Exento"), new ModeChoice(TaxMode.Included, "Incluido en precio"), new ModeChoice(TaxMode.Added, "Añadido al precio") },
            DisplayMemberPath = nameof(ModeChoice.Label), SelectedValuePath = nameof(ModeChoice.Id), SelectedValueBinding = Edit(nameof(TaxRow.Mode)), MinWidth = 160 });
        _taxGrid.ItemsSource = _taxRows; page.Children.Add(_taxGrid);
        page.Children.Add(Buttons(Button("Agregar perfil", () => { _taxRows.Add(new()); return Task.CompletedTask; }, true), Button("Quitar perfil seleccionado", () =>
        { if (_taxGrid.SelectedItem is TaxRow row) _taxRows.Remove(row); return Task.CompletedTask; }, true), Button("Guardar política e impuestos", SavePolicyAsync)));
    }

    private void BuildPrices()
    {
        var page = Page("prices", "Precios y promociones"); page.Children.Add(_pricesGroup); page.Children.Add(_promotionsGroup);
        Section(_pricesGroup, "Precio por período");
        Note(_pricesGroup, "Las fechas usan la zona de la tienda. El fin es exclusivo. Selecciona un período para editarlo; Nuevo permite agregar otro.");
        Columns(_pricesGrid, ("SKU", nameof(PriceView.Sku)), ("Inicio", nameof(PriceView.From)), ("Fin exclusivo", nameof(PriceView.Until)), ("Precio", nameof(PriceView.Price)));
        _pricesGroup.Children.Add(_pricesGrid);
        _pricesGroup.Children.Add(Fields(("Variante", _priceVariant), ("Precio", _priceAmount), ("Inicio", _priceFrom), ("Fin exclusivo", _priceUntil)));
        _pricesGroup.Children.Add(Buttons(Button("Nuevo período", () => { _priceId = null; _pricesGrid.UnselectAll(); return Task.CompletedTask; }, true), Button("Guardar precio", SavePriceAsync)));
        Section(_promotionsGroup, "Promoción por cantidad y categoría");
        Note(_promotionsGroup, "Una categoría vacía aplica a todas. La prioridad resuelve el orden de aplicación; Acumulable permite combinar promociones compatibles. Usa porcentaje o importe fijo.");
        Columns(_promotionsGrid, ("Promoción", nameof(PromotionView.Name)), ("Categoría", nameof(PromotionView.Category)), ("Cantidad mínima", nameof(PromotionView.Minimum)), ("Descuento", nameof(PromotionView.Percent)), ("Estado", nameof(PromotionView.Status)));
        _promotionsGroup.Children.Add(_promotionsGrid);
        _promotionsGroup.Children.Add(Fields(("Nombre", _promotionName), ("Categoría", _promotionCategory), ("Cantidad mínima", _promotionQuantity), ("Descuento %", _promotionPercent), ("Prioridad", _promotionPriority)));
        _promotionsGroup.Children.Add(Fields(("Descuento fijo (0 si porcentual)", _promotionFixed), ("Tope por aplicación (vacío sin tope)", _promotionCap), ("Máximo de aplicaciones", _promotionApplications)));
        _promotionsGroup.Children.Add(Field("Combo opcional: una línea SKU=cantidad por variante, mínimo dos variantes", _promotionCombo));
        _promotionsGroup.Children.Add(_promotionStackable);
        _promotionsGroup.Children.Add(Fields(("Inicio", _promotionFrom), ("Fin exclusivo", _promotionUntil))); _promotionsGroup.Children.Add(_promotionActive);
        _promotionsGroup.Children.Add(Buttons(Button("Nueva promoción", () => { _promotionId = null; _promotionsGrid.UnselectAll(); _promotionName.Clear(); return Task.CompletedTask; }, true), Button("Guardar promoción", SavePromotionAsync)));
    }

    private void BuildPhysicalCounts()
    {
        var page = Page("counts", "Conteos físicos");
        Note(page, "Inicia una instantánea, cuenta las prendas y aplica el resultado con motivo. Si hubo movimientos entre ambos pasos, inicia un conteo nuevo.");
        SetItems(_countCondition, new[] { new ConditionChoice(InventoryCondition.Salable, "Vendible"), new ConditionChoice(InventoryCondition.Damaged, "Dañado"), new ConditionChoice(InventoryCondition.Review, "En revisión") });
        page.Children.Add(Fields(("Ubicación", _countLocation), ("Condición", _countCondition))); page.Children.Add(Field("Variantes que se contarán · Ctrl permite varias", _countVariants));
        page.Children.Add(Buttons(Button("Seleccionar todas", () => { _countVariants.SelectAll(); return Task.CompletedTask; }, true), Button("Iniciar conteo", CreateCountAsync)));
        page.Children.Add(Field("Conteo guardado", _countSelector));
        Columns(_countGrid, ("SKU", nameof(CountRow.Sku)), ("Condición", nameof(CountRow.ConditionLabel)), ("Existencia al inicio", nameof(CountRow.Expected)), ("Cantidad contada", nameof(CountRow.Counted)));
        _countGrid.IsReadOnly = false;
        foreach (var column in _countGrid.Columns.Take(3)) column.IsReadOnly = true;
        _countGrid.ItemsSource = _countRows; page.Children.Add(_countGrid); page.Children.Add(Field("Motivo de las diferencias", _countReason));
        page.Children.Add(Buttons(Button("Aplicar conteo completo", ApplyCountAsync)));
    }

    private void BuildDenominations()
    {
        var page = Page("denominations", "Arqueo por denominaciones");
        Note(page, "Introduce el número de billetes y monedas. El efectivo esperado se muestra después de registrar el conteo. Un nuevo conteo conserva los anteriores.");
        Columns(_denominationGrid, ("Valor del billete o moneda", nameof(DenominationRow.Value)), ("Cantidad", nameof(DenominationRow.Quantity)));
        _denominationGrid.IsReadOnly = false; _denominationGrid.ItemsSource = _denominationRows; page.Children.Add(_denominationGrid);
        page.Children.Add(Buttons(Button("Agregar denominación", () => { _denominationRows.Add(new()); return Task.CompletedTask; }, true), Button("Quitar seleccionada", () =>
        { if (_denominationGrid.SelectedItem is DenominationRow row) _denominationRows.Remove(row); return Task.CompletedTask; }, true)));
        page.Children.Add(Field("Motivo de diferencia / observaciones", _denominationReason));
        page.Children.Add(Buttons(Button("Registrar conteo ciego", SubmitDenominationsAsync), Button("Cerrar turno con último conteo seleccionado", CloseCountedShiftAsync)));
        Columns(_shiftGrid, ("Fecha operativa", nameof(ShiftViewRow.Date)), ("Estado", nameof(ShiftViewRow.Status)), ("Esperado", nameof(ShiftViewRow.Expected)), ("Último conteo", nameof(ShiftViewRow.Counted)), ("Diferencia", nameof(ShiftViewRow.Difference)));
        page.Children.Add(_shiftGrid);
        page.Children.Add(Field("Motivo de copia del cierre", _closureCopyReason));
        page.Children.Add(Buttons(Button("Imprimir comprobante del cierre seleccionado", () => PrintClosureAsync(false)),
            Button("Imprimir copia del cierre con motivo", () => PrintClosureAsync(true), true)));
    }

    private void BuildPrinter()
    {
        var page = Page("printer", "Impresora y lector HID");
        Note(page, "El perfil inicial simula. La cola Windows debe aceptar ESC/POS. Un envío aceptado no confirma papel; prueba acentos, código, avance y corte con el equipo.");
        SetItems(_printerTransport, new[] { new TransportChoice(PrinterTransport.Simulated, "Simulación"), new TransportChoice(PrinterTransport.WindowsRaw, "Cola Windows RAW"), new TransportChoice(PrinterTransport.Tcp, "Conexión TCP") });
        SetItems(_printerPaper, new[] { new PaperChoice(58, "58 mm"), new PaperChoice(80, "80 mm") });
        page.Children.Add(new UsbThermalSetupControl(profile =>
        {
            _printerName.Text = profile.Name; _printerTransport.SelectedValue = profile.Transport; _printerPaper.SelectedValue = profile.PaperWidthMm;
            _printerEncoding.Text = profile.EncodingName; _printerCodePage.Text = profile.EscPosCodePage.ToString(CultureInfo.InvariantCulture);
            _printerFeed.Text = profile.FeedLines.ToString(CultureInfo.InvariantCulture); _printerCut.IsChecked = profile.Cut;
        }));
        page.Children.Add(Fields(("Transporte", _printerTransport), ("Nombre de cola / perfil", _printerName), ("Papel", _paperOrWidth()), ("Codificación del texto", _printerEncoding), ("Tabla ESC/POS del equipo", _printerCodePage), ("Líneas de avance", _printerFeed)));
        FrameworkElement _paperOrWidth() => _printerPaper;
        page.Children.Add(Fields(("Host TCP", _printerHost), ("Puerto", _printerPort), ("Tiempo de espera TCP, ms", _printerTimeout)));
        page.Children.Add(_printerCut);
        Note(page, "Codificación y tabla deben corresponder al manual del modelo. Esta entrega no certifica ningún equipo físico. La prueba de impresión no abre el cajón.");
        page.Children.Add(Buttons(Button("Guardar perfil", SavePrinterAsync), Button("Guardar e imprimir prueba", TestPrinterAsync, true)));

        Section(page, "Lector de códigos de barras (HID / teclado)");
        Note(page, "Configura sufijo, prefijo opcional (por ejemplo ^SCAN^ para capturar lecturas aunque otro campo tenga foco) y nombre descriptivo de esta terminal sin recargar la vista de Ventas.");
        _scannerSuffix.ItemsSource = Enum.GetValues<ScannerSuffix>();
        _scannerSuffix.SelectedItem = ScannerSuffix.Enter;
        _scannerPrefix.MaxLength = 24;
        _scannerDevice.MaxLength = 100;
        _scannerTestInput.MinWidth = 240;
        _scannerTestInput.KeyDown += (_, e) =>
        {
            var suffix = _scannerSuffix.SelectedItem is ScannerSuffix s ? s : ScannerSuffix.Enter;
            if ((suffix == ScannerSuffix.Enter && e.Key == Key.Enter) || (suffix == ScannerSuffix.Tab && e.Key == Key.Tab))
            {
                e.Handled = true;
                TestScannerResolution();
            }
        };
        page.Children.Add(Fields(("Sufijo de captura", _scannerSuffix), ("Prefijo opcional del lector", _scannerPrefix), ("Dispositivo HID configurado", _scannerDevice)));
        page.Children.Add(Buttons(Button("Preparar XPOS S37 USB", () =>
        {
            _scannerSuffix.SelectedItem = ScannerSuffix.Enter; _scannerPrefix.Clear(); _scannerDevice.Text = "XPOS S37 · USB HID";
            _scannerTestResult.Text = "Perfil preparado. Configura el lector como teclado USB HID con Enter y pulsa Guardar lector HID. Usa F2 y escanea en el campo de código; esta opción no reprograma el dispositivo.";
            return Task.CompletedTask;
        }, true)));
        page.Children.Add(Buttons(Button("Guardar lector HID", SaveScannerPreferencesAsync)));
        page.Children.Add(Fields(("Prueba de lectura HID (escanea aquí y pulsa sufijo)", _scannerTestInput)));
        page.Children.Add(Buttons(Button("Probar lectura", () => { TestScannerResolution(); return Task.CompletedTask; }, true)));
        page.Children.Add(_scannerTestResult);
    }

    private Task SaveScannerPreferencesAsync()
    {
        var suffix = _scannerSuffix.SelectedItem is ScannerSuffix s ? s : ScannerSuffix.Enter;
        var prefs = new ScannerPreferences(suffix, _scannerPrefix.Text, _scannerDevice.Text);
        return Execute(() => _scannerPreferences.Save(prefs), () =>
        {
            _scannerPrefix.Text = prefs.Prefix.Trim();
            _scannerDevice.Text = prefs.DeviceName.Trim();
            _scannerTestResult.Text = $"Preferencia guardada ({suffix}" + (string.IsNullOrWhiteSpace(prefs.Prefix) ? "" : $", prefijo '{prefs.Prefix.Trim()}'") + ").";
        }, "Configuración del lector HID guardada para esta estación Windows.");
    }

    private void TestScannerResolution()
    {
        var raw = _scannerTestInput.Text.Trim();
        var prefix = _scannerPrefix.Text.Trim();
        var code = prefix.Length > 0 && raw.StartsWith(prefix, StringComparison.Ordinal) ? raw[prefix.Length..].Trim() : raw;
        if (code.Length == 0)
        {
            _scannerTestResult.Text = "Escanea un código o escribe un SKU de prueba.";
            return;
        }
        var found = _service.ResolveBarcode(code);
        _scannerTestResult.Text = found is null
            ? $"Leído '{code}': no corresponde a ningún código o SKU activo."
            : $"Leído '{code}' -> {found.Sku} · {found.Name} ({found.Size} · {found.Color})";
        _scannerTestInput.SelectAll();
    }

    private void BuildBackups()
    {
        var page = Page("backup", "Respaldos y recuperación");
        Note(page, "Cada copia incluye base e imágenes referenciadas y se valida antes de publicarse. El ZIP contiene información del comercio: usa un destino protegido y conserva otra copia externa.");
        page.Children.Add(Field("Carpeta para respaldos automáticos", _backupDirectory));
        page.Children.Add(Fields(("Intervalo, horas", _backupInterval), ("Copias que se conservan", _backupKeep))); page.Children.Add(_backupEnabled);
        _planButton = Button("Guardar programación", SaveBackupPlanAsync); page.Children.Add(Buttons(_planButton, Button("Crear copia ahora…", CreateBackupAsync, true)));
        Section(page, "Restaurar hacia otra carpeta");
        Note(page, "Se conserva primero una copia de seguridad de la base actual. El destino debe ser nuevo o vacío. La restauración no cambia la carpeta activa: cierra el POS e inicia con la carpeta recuperada después de verificarla.");
        page.Children.Add(Field("Archivo de respaldo", _restoreArchive)); page.Children.Add(Buttons(Button("Elegir respaldo…", ChooseRestoreAsync, true)));
        page.Children.Add(Field("Nueva carpeta de datos recuperados", _restoreDirectory));
        _restoreButton = Button("Validar, respaldar actual y restaurar en carpeta nueva", RestoreAsync); page.Children.Add(Buttons(_restoreButton));
    }

    private void BuildIntegrations()
    {
        var page = Page("integrations", "Pagos y emisión fiscal");
        Note(page, "Los proveedores incluidos son de demostración. Una autorización aprobada aún requiere aplicar la venta; si la respuesta se pierde, consulta el mismo pago antes de otra acción.");
        page.Children.Add(Fields(("Variante para cobro integrado", _integrationVariant), ("Cantidad", _integrationQuantity), ("Ubicación", _integrationLocation)));
        page.Children.Add(Buttons(Button("Autorizar pago integrado", AuthorizeIntegratedAsync), Button("Preparar nueva operación", NewIntegratedAsync, true)));
        Columns(_paymentsGrid, ("Fecha", nameof(PaymentView.Date)), ("Importe", nameof(PaymentView.Amount)), ("Estado", nameof(PaymentView.Status)), ("Aprobado", nameof(PaymentView.Approved)), ("Venta", nameof(PaymentView.Application)), ("Referencia", nameof(PaymentView.Reference)), ("Observación", nameof(PaymentView.Message)));
        page.Children.Add(_paymentsGrid); page.Children.Add(Field("Motivo de compensación, corrección o reintento", _integrationReason));
        _compensateButton = Button("Compensar pago sin venta", CompensatePaymentAsync, true);
        _retryPaymentButton = Button("Reintentar clave no encontrada", RetryPaymentAsync, true);
        page.Children.Add(Buttons(Button("Consultar pago seleccionado", ReconcilePaymentAsync, true), Button("Aplicar venta aprobada", ApplyPaymentAsync), _compensateButton, _retryPaymentButton));
        Section(_fiscalGroup, "Salida fiscal pendiente");
        Note(_fiscalGroup, "Un rechazo fiscal conserva la venta. Corrige los datos del envío rechazado y conserva su historial. La aceptación del simulador no es una factura válida.");
        Columns(_fiscalGrid, ("Ticket", nameof(FiscalView.Number)), ("Estado", nameof(FiscalView.Status)), ("Intentos / consultas", nameof(FiscalView.Attempts)), ("Referencia", nameof(FiscalView.Reference)), ("Observación", nameof(FiscalView.Message)));
        _fiscalGroup.Children.Add(_fiscalGrid); _fiscalGroup.Children.Add(Field("Referencia de facturación corregida", _billingReference));
        _fiscalGroup.Children.Add(Buttons(Button("Procesar / consultar documento", ProcessFiscalAsync), Button("Corregir rechazo y enviar", CorrectFiscalAsync, true), Button("Reintentar clave fiscal no encontrada", RetryFiscalAsync, true)));
        page.Children.Add(_fiscalGroup);
    }

    private void BuildExchanges()
    {
        var page = Page("exchanges", "Cambios y saldos");
        Note(page, "El cambio devuelve prendas del ticket original y confirma la nueva venta en una misma operación. El crédito de la devolución se aplica al reemplazo; cualquier sobrante conserva un saldo de tienda.");
        SetItems(_exchangeCondition, new[] { new ConditionChoice(InventoryCondition.Salable, "Vendible"), new ConditionChoice(InventoryCondition.Damaged, "Dañado"), new ConditionChoice(InventoryCondition.Review, "En revisión") });
        SetItems(_exchangeTender, new[] { new TenderChoice(TenderKind.Cash, "Efectivo"), new TenderChoice(TenderKind.ManualCard, "Comprobante de tarjeta"), new TenderChoice(TenderKind.Transfer, "Comprobante de transferencia") });
        page.Children.Add(Fields(("Ticket original", _exchangeSale), ("Línea que se devuelve", _exchangeLine), ("Cantidad devuelta", _exchangeReturned), ("Condición al recibir", _exchangeCondition)));
        page.Children.Add(Fields(("Variante de reemplazo", _exchangeVariant), ("Cantidad nueva", _exchangeQuantity), ("Ubicación de salida", _exchangeLocation)));
        page.Children.Add(Buttons(Button("Consultar diferencia y crédito", QuoteExchangeAsync, true)));
        page.Children.Add(Fields(("Diferencia aplicada a cobrar", _exchangeApplied), ("Medio de la diferencia", _exchangeTender), ("Efectivo recibido", _exchangeReceived)));
        page.Children.Add(Field("Referencia de tarjeta / transferencia", _exchangeReference)); page.Children.Add(Field("Motivo del cambio", _exchangeReason));
        page.Children.Add(Buttons(Button("Confirmar cambio completo", ConfirmExchangeAsync), Button("Preparar otro cambio", () => { _operations.Remove("exchange.confirm"); _result.Text = "Otro cambio preparado. Consulta de nuevo la diferencia antes de confirmar."; return Task.CompletedTask; }, true)));
        Section(page, "Consultar o reembolsar un saldo");
        Note(page, "La cancelación devuelve en efectivo el saldo disponible y exige caja abierta con fondos. Una tarjeta regalo con consumos no admite anulación de emisión.");
        page.Children.Add(Fields(("Código de tarjeta regalo / crédito", _balanceCode), ("Motivo de cancelación", _balanceReason)));
        page.Children.Add(Buttons(Button("Consultar saldo", FindBalanceAsync, true), Button("Cancelar saldo y reembolsar efectivo", CancelBalanceAsync)));
        Section(page, "Apartados cancelados o vencidos");
        page.Children.Add(Field("Apartado reservado", _advancedLayaway)); page.Children.Add(_cancelLayawayCredit);
        Note(page, "El motivo anterior se usa al cancelar. Procesar vencidos libera reservas y convierte anticipos en crédito de tienda, conservando el historial.");
        page.Children.Add(Buttons(Button("Cancelar apartado seleccionado", CancelAdvancedLayawayAsync, true), Button("Procesar apartados vencidos", ExpireLayawaysAsync, true)));
    }

    private Task RefreshAsync() => Execute(() => { }, null, null);
    private Task SavePolicyAsync()
    {
        Commit(_taxGrid);
        var policy = new CommercePolicy(Integer(_returnDays, "plazo", 0, 3650), BasisPoints(_discountLimit), Minor(_differenceLimit, "límite de diferencia"),
            _allowFiscalPending.IsChecked == true, _autoOpenDrawer.IsChecked == true, _autoPrintTickets.IsChecked == true);
        var taxes = _taxRows.Select(row => new TaxRule(row.Profile.Trim(), BasisPoints(row.Percent), row.Mode)).ToArray();
        if (taxes.Any(tax => tax.Profile.Length == 0)) throw Invalid("Cada impuesto necesita el nombre del perfil de sus variantes.");
        return Execute(() => _service.SaveGeneralCommercePolicy(policy, taxes), null, "Política e impuestos guardados sin modificar la fidelización.");
    }
    private Task SavePriceAsync()
    {
        var variant = Selected(_priceVariant, "variante"); var amount = Minor(_priceAmount, "precio"); var from = Utc(_priceFrom); var until = Utc(_priceUntil);
        var id = _priceId ?? Operation("price", new { variant, amount, from, until }); var period = new PricePeriod(id, variant, from, until, amount);
        return Execute(() => _service.SavePricePeriod(period), () => _priceId = id, "Precio programado guardado.");
    }
    private Task SavePromotionAsync()
    {
        var name = Required(_promotionName, "nombre de promoción"); var category = _promotionCategory.Text.Trim();
        var quantity = Integer(_promotionQuantity, "cantidad mínima", 1, 1000000); var percent = BasisPoints(_promotionPercent);
        var priority = Integer(_promotionPriority, "prioridad", -1000000, 1000000); var from = Utc(_promotionFrom); var until = Utc(_promotionUntil); var active = _promotionActive.IsChecked == true;
        var fixedDiscount = Minor(_promotionFixed, "descuento fijo");
        long? cap = string.IsNullOrWhiteSpace(_promotionCap.Text) ? null : Minor(_promotionCap, "tope de descuento");
        var maximumApplications = Integer(_promotionApplications, "máximo de aplicaciones", 1, 1000); var stackable = _promotionStackable.IsChecked == true;
        var parts = _promotionCombo.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line =>
        {
            var pair = line.Split('=', StringSplitOptions.TrimEntries);
            if (pair.Length != 2) throw Invalid("Cada línea del combo debe tener SKU=cantidad.");
            var variant = _catalog.SingleOrDefault(item => item.Sku.Equals(pair[0], StringComparison.OrdinalIgnoreCase)) ?? throw Invalid($"No se encontró el SKU {pair[0]} del combo.");
            return new PromotionPart(variant.VariantId, Integer(pair[1], "cantidad del combo", 1, 1000000));
        }).ToArray();
        IReadOnlyList<PromotionPart>? combo = parts.Length == 0 ? null : parts;
        var id = _promotionId ?? Operation("promotion", new { name, category, quantity, percent, priority, from, until, active, fixedDiscount, cap, maximumApplications, stackable, combo });
        var promotion = new PromotionRule(id, name, category, quantity, percent, from, until, priority, active, combo, fixedDiscount, cap, stackable, maximumApplications);
        return Execute(() => _service.SavePromotion(promotion), () => _promotionId = id, "Promoción guardada.");
    }
    private Task CreateCountAsync()
    {
        var location = Selected(_countLocation, "ubicación"); var variants = _countVariants.SelectedItems.OfType<Choice>().Select(item => item.Id).ToArray();
        if (variants.Length == 0) throw Invalid("Selecciona al menos una variante para el conteo.");
        var condition = _countCondition.SelectedValue is InventoryCondition value ? value : throw Invalid("Selecciona la condición.");
        var id = Operation("count.create", new { location, variants, condition }); PhysicalCountRecord? created = null;
        return Execute(() => created = _service.CreatePhysicalCount(new(id, location, variants, condition)), () =>
        { _countSelector.SelectedValue = created!.Id; LoadSelectedCount(); _operations.Remove("count.create"); }, "Conteo iniciado. Introduce las cantidades observadas.");
    }
    private Task ApplyCountAsync()
    {
        Commit(_countGrid);
        var count = _activeCount ?? throw Invalid("Selecciona un conteo guardado.");
        if (count.Status != PhysicalCountStatus.Open) throw Invalid("El conteo ya fue aplicado; inicia otro para una nueva revisión.");
        var lines = _countRows.Select(row => new CountedLine(row.VariantId, row.Condition, Integer(row.Counted, "cantidad contada", 0, 1000000))).ToArray();
        var reason = Required(_countReason, "motivo de diferencias"); var id = Operation("count.apply", new { count.Id, count.Version, lines, reason });
        return Execute(() => _service.ApplyPhysicalCount(new(id, count.Id, count.Version, lines, reason)), null, "Conteo aplicado y movimientos registrados.");
    }
    private Task SubmitDenominationsAsync()
    {
        Commit(_denominationGrid);
        var rows = _denominationRows.Select(row => new DenominationCount(Minor(row.Value, "denominación"), Integer(row.Quantity, "cantidad de billetes o monedas", 0, 1000000))).ToArray();
        var reason = _denominationReason.Text.Trim(); var id = Operation("denominations", new { rows, reason }); CashCount? count = null;
        return Execute(() => count = _service.SubmitDenominationCount(id, rows, reason), () =>
        { _operations.Remove("denominations"); _result.Text = $"Conteo registrado: {Money(count!.CountedMinor)}. Revisa esperado y diferencia antes de cerrar."; }, null);
    }
    private Task CloseCountedShiftAsync()
    {
        var row = _shiftGrid.SelectedItem as ShiftViewRow ?? throw Invalid("Selecciona el turno que vas a cerrar.");
        var count = row.Value.Counts.LastOrDefault() ?? throw Invalid("Registra primero el conteo por denominaciones.");
        var reason = _denominationReason.Text.Trim(); var id = Operation("shift.close", new { count.Id, reason });
        return Execute(() => _service.CloseShift(id, count.Id, reason), null, "Turno cerrado con su último conteo.");
    }
    private Task PrintClosureAsync(bool copy)
    {
        var row = _shiftGrid.SelectedItem as ShiftViewRow ?? throw Invalid("Selecciona un turno cerrado.");
        if (row.Value.Shift.ClosedUtc is null) throw Invalid("Cierra el turno antes de imprimir el comprobante.");
        var reason = copy ? Required(_closureCopyReason, "motivo de copia del cierre") : "";
        var key = copy ? "closure.print.copy" : "closure.print.original";
        var id = Operation(key, new { row.Id, copy, reason }); ShiftPrintJob? job = null;
        return Execute(() => job = _service.PrintShiftClosure(id, row.Id, copy, reason), () =>
        {
            var state = job!.State switch { "Simulated" => "Simulado", "SpoolAccepted" => "Aceptado por la cola", "Uncertain" => "Revisar impresora antes de otra copia", "Failed" => "No enviado", "Sending" => "Envío iniciado; revisar antes de repetir", _ => "Preparado" };
            _result.Text = $"Comprobante de cierre: {state}. {job.LastError}";
            if (copy) _operations.Remove(key);
        }, null);
    }
    private PrinterProfile ReadPrinter()
    {
        var transport = _printerTransport.SelectedValue is PrinterTransport value ? value : throw Invalid("Selecciona el transporte de impresión.");
        var paper = _printerPaper.SelectedValue is int width ? width : 80;
        var profile = new PrinterProfile(Required(_printerName, "nombre de impresora"), transport, paper, Required(_printerEncoding, "codificación"),
            Integer(_printerCodePage, "tabla del equipo", 0, 255), _printerHost.Text.Trim(), Integer(_printerPort, "puerto", 1, 65535),
            Integer(_printerTimeout, "tiempo de espera", 100, 30000), Integer(_printerFeed, "avance", 0, 8), _printerCut.IsChecked == true);
        EscPosEncoder.Validate(profile); return profile;
    }
    private Task SavePrinterAsync()
    {
        var profile = ReadPrinter(); return Execute(() => _service.SavePrinterProfile(profile), null, "Perfil de impresora guardado.");
    }
    private Task TestPrinterAsync()
    {
        var profile = ReadPrinter(); var id = Operation("printer.test", profile); ExternalOperation? result = null;
        return Execute(() => { _service.SavePrinterProfile(profile); result = _service.PrintPrinterTest(id); }, () =>
        { _result.Text = $"Prueba: {State(result!.State)}. {result.LastError}"; _operations.Remove("printer.test"); }, null);
    }
    private Task SaveBackupPlanAsync()
    {
        var enabled = _backupEnabled.IsChecked == true; var directory = Required(_backupDirectory, "carpeta de respaldos");
        var interval = Integer(_backupInterval, "intervalo", 1, 8760); var keep = Integer(_backupKeep, "retención", 1, 3650);
        return Execute(() => _service.SaveBackupPlan(enabled, directory, interval, keep), null, "Programación de respaldos guardada.");
    }
    private Task CreateBackupAsync()
    {
        var database = LocalDatabase(); var images = Path.Combine(ApplicationRoot(database), "images");
        var dialog = new SaveFileDialog { Title = "Crear respaldo verificado", Filter = "Respaldo ZIP|*.zip", AddExtension = true, DefaultExt = ".zip", OverwritePrompt = false,
            FileName = "POS-Ropa-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip" };
        if (dialog.ShowDialog() != true) return Task.CompletedTask;
        var destination = dialog.FileName; BackupResult? result = null;
        return Execute(() => { _service.AuthorizeBackup(); result = new DatabaseBackup().Create(database, images, destination); },
            () => _result.Text = $"Respaldo verificado: {result!.ArchivePath} · {result.Manifest.Files.Count} archivos.", null);
    }
    private Task ChooseRestoreAsync()
    {
        var dialog = new OpenFileDialog { Title = "Elegir respaldo para recuperación", Filter = "Respaldo ZIP|*.zip", CheckFileExists = true };
        if (dialog.ShowDialog() == true) _restoreArchive.Text = dialog.FileName;
        return Task.CompletedTask;
    }
    private Task RestoreAsync()
    {
        var database = LocalDatabase(); var root = ApplicationRoot(database); var images = Path.Combine(root, "images");
        var archive = Required(_restoreArchive, "archivo de respaldo"); var destination = Required(_restoreDirectory, "carpeta nueva de recuperación");
        var previous = Path.Combine(root, "safety-backups", $"antes-de-restaurar-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
        RestoreResult? result = null;
        return Execute(() =>
        {
            _service.AuthorizeBackup(restore: true); var backup = new DatabaseBackup(); _ = backup.Inspect(archive);
            _service.AuthorizeBackup(); _ = backup.Create(database, images, previous);
            _service.AuthorizeBackup(restore: true); result = backup.RestoreOffline(archive, destination);
        }, () => _result.Text = $"Restauración verificada en {result!.Directory}. Copia previa conservada en {previous}. La carpeta activa sigue siendo la actual; cierra el POS antes de iniciar la recuperada.", null);
    }
    private Task AuthorizeIntegratedAsync()
    {
        var variant = Selected(_integrationVariant, "variante"); var location = Selected(_integrationLocation, "ubicación");
        var quantity = Integer(_integrationQuantity, "cantidad", 1, 1000000); var payload = new { variant, location, quantity };
        var session = _service.GetSession(); var payloadJson = JsonSerializer.Serialize(payload);
        var pending = _paymentRecords.Where(payment => payment.UserId == session?.UserId && payment.TerminalId == _profile?.TerminalId && payment.SaleId is null && payment.State is not (ExternalState.Rejected or ExternalState.Compensated)).ToArray();
        if (pending.Length > 0 && (!_operations.TryGetValue("integrated.sale", out var previous) || previous.Payload != payloadJson || pending.Any(payment => payment.SaleOperationId != previous.Id)))
            throw Invalid("Resuelve el pago pendiente antes de cambiar de variante e iniciar otro cobro.");
        var saleOperation = Operation("integrated.sale", payload); var paymentOperation = Operation("integrated.authorize", payload);
        IntegratedPaymentRecord? payment = null;
        return Execute(() =>
        {
            var request = new SaleRequest(saleOperation, location, [new(variant, quantity)], []);
            var quote = _service.QuoteSale(request);
            payment = _service.InitiateIntegratedSale(paymentOperation, request with { Payments = [new(TenderKind.IntegratedCard, quote.TotalMinor, 0)] });
        }, () => { _paymentsGrid.SelectedValue = payment!.Id; _result.Text = $"Pago: {State(payment.State)}. {Explanation(payment.LastError)} Revisa el resultado y aplica la venta si está aprobado."; }, null);
    }
    private Task NewIntegratedAsync()
    {
        var session = _service.GetSession();
        if (_paymentRecords.Any(payment => payment.UserId == session?.UserId && payment.TerminalId == _profile?.TerminalId && payment.SaleId is null && payment.State is not (ExternalState.Rejected or ExternalState.Compensated)))
            throw Invalid("Resuelve primero el pago pendiente del operador: consulta, aplica o compensa antes de iniciar otro.");
        foreach (var key in _operations.Keys.Where(key => key.StartsWith("integrated.", StringComparison.Ordinal)).ToArray()) _operations.Remove(key);
        _result.Text = "Nueva operación preparada. Autorizar solicitará otro pago."; return Task.CompletedTask;
    }
    private Task ReconcilePaymentAsync()
    {
        var id = PaymentId(); IntegratedPaymentRecord? payment = null;
        return Execute(() => payment = _service.ReconcileIntegratedPayment(id), () => _result.Text = $"Consulta: {State(payment!.State)}. {Explanation(payment.LastError)}", null);
    }
    private Task ApplyPaymentAsync()
    {
        var id = PaymentId(); SaleRecord? sale = null;
        return Execute(() => sale = _service.ConfirmIntegratedSale(id), () => _result.Text = $"Venta aplicada: {sale!.Number} · {Money(sale.TotalMinor)}.", null);
    }
    private Task CompensatePaymentAsync()
    {
        var payment = PaymentId(); var reason = Required(_integrationReason, "motivo de compensación"); var operation = Operation("payment.compensate", new { payment, reason });
        IntegratedPaymentRecord? result = null;
        return Execute(() => result = _service.CompensateIntegratedPayment(operation, payment, reason), () => _result.Text = $"Compensación: {State(result!.State)}. {Explanation(result.LastError)}", null);
    }
    private Task RetryPaymentAsync() => RetryDeliveryAsync(PaymentId(), false);
    private Task ProcessFiscalAsync()
    {
        var id = FiscalId(); ExternalOperation? operation = null;
        return Execute(() => operation = _service.ProcessFiscalDocument(id), () => _result.Text = $"Emisión: {State(operation!.State)}. {Explanation(operation.LastError)}", null);
    }
    private Task CorrectFiscalAsync()
    {
        var id = FiscalId(); var billing = Required(_billingReference, "referencia de facturación"); var reason = Required(_integrationReason, "motivo de corrección");
        var correction = Operation("fiscal.correct", new { id, billing, reason }); ExternalOperation? operation = null;
        return Execute(() => operation = _service.CorrectAndRetryFiscal(correction, id, billing, reason), () => _result.Text = $"Corrección fiscal: {State(operation!.State)}. {Explanation(operation.LastError)}", null);
    }
    private Task RetryFiscalAsync() => RetryDeliveryAsync(FiscalId(), true);
    private Task RetryDeliveryAsync(Guid target, bool fiscal)
    {
        var reason = Required(_integrationReason, "motivo de reintento"); var id = Operation("integration.retry", new { target, fiscal, reason }); ExternalOperation? operation = null;
        return Execute(() => operation = _service.RetryIntegrationDelivery(id, target, fiscal, reason), () => _result.Text = $"Reintento con la misma clave: {State(operation!.State)}. {Explanation(operation.LastError)}", null);
    }

    private (Guid Sale, ReturnInput[] Returned, Guid Location, CartLine[] Replacement) ReadExchange()
    {
        var sale = Selected(_exchangeSale, "ticket original"); var line = Selected(_exchangeLine, "línea devuelta");
        var quantity = Integer(_exchangeReturned, "cantidad devuelta", 1, 1000000);
        var condition = _exchangeCondition.SelectedValue is InventoryCondition value ? (StockDisposition)value : throw Invalid("Selecciona la condición de devolución.");
        var variant = Selected(_exchangeVariant, "reemplazo"); var replacementQuantity = Integer(_exchangeQuantity, "cantidad nueva", 1, 1000000);
        return (sale, [new(line, quantity, condition)], Selected(_exchangeLocation, "ubicación de salida"), [new(variant, replacementQuantity)]);
    }
    private Task QuoteExchangeAsync()
    {
        var request = ReadExchange(); ExchangeEstimate? quote = null;
        return Execute(() => quote = _service.QuoteExchangeWithCredit(request.Sale, request.Returned, request.Location, request.Replacement), () =>
        {
            _exchangeApplied.Text = AmountText(quote!.DueMinor); _exchangeReceived.Text = AmountText(quote.DueMinor);
            _result.Text = $"Devolución {Money(quote.ReturnMinor)} · Reemplazo {Money(quote.ReplacementMinor)} · Diferencia a cobrar {Money(quote.DueMinor)} · Crédito sobrante {Money(quote.RemainingCreditMinor)}. El cambio vuelve a comprobar estos importes al confirmar.";
        }, null);
    }
    private Task ConfirmExchangeAsync()
    {
        var request = ReadExchange(); var applied = Minor(_exchangeApplied, "diferencia aplicada");
        var kind = _exchangeTender.SelectedValue is TenderKind value ? value : throw Invalid("Selecciona el medio de pago de la diferencia.");
        var received = kind == TenderKind.Cash ? Minor(_exchangeReceived, "efectivo recibido") : 0;
        if (applied == 0 && received != 0) throw Invalid("Si no hay diferencia, registra cero de efectivo recibido.");
        var reference = _exchangeReference.Text.Trim(); var reason = Required(_exchangeReason, "motivo del cambio");
        TenderInput[] payments = applied == 0 ? [] : [new(kind, applied, received, reference)];
        var id = Operation("exchange.confirm", new { request.Sale, request.Returned, request.Location, request.Replacement, payments, reason }); SaleRecord? sale = null;
        return Execute(() => sale = _service.ExchangeWithCredit(id, request.Sale, request.Returned, request.Location, request.Replacement, payments, reason),
            () => _result.Text = $"Cambio confirmado: {sale!.Number} · {Money(sale.TotalMinor)}. La devolución y el reemplazo quedaron enlazados.", null);
    }
    private Task FindBalanceAsync()
    {
        var code = Required(_balanceCode, "código del saldo"); BalanceRecord? balance = null;
        return Execute(() => balance = _service.FindBalance(code) ?? throw Invalid("No se encontró ese código."), () =>
            _result.Text = $"{balance!.Code} · {(balance.Kind == TenderKind.GiftCard ? "Tarjeta regalo" : "Crédito de tienda")} · {Money(balance.BalanceMinor)} · {(balance.Active ? "Activo" : "Cancelado")}", null);
    }
    private Task CancelBalanceAsync()
    {
        var code = Required(_balanceCode, "código del saldo"); var reason = Required(_balanceReason, "motivo de cancelación");
        var id = Operation("balance.cancel", new { code, reason }); BalanceRecord? balance = null;
        return Execute(() =>
        {
            var current = _service.FindBalance(code) ?? throw Invalid("No se encontró ese código.");
            balance = _service.CancelBalance(id, current.Id, reason);
        }, () => _result.Text = $"Saldo cancelado: {balance!.Code}. El reembolso quedó registrado en el turno.", null);
    }
    private Task CancelAdvancedLayawayAsync()
    {
        var layaway = Selected(_advancedLayaway, "apartado"); var reason = Required(_balanceReason, "motivo de cancelación");
        var credit = _cancelLayawayCredit.IsChecked == true; var id = Operation("layaway.cancel", new { layaway, reason, credit });
        return Execute(() => _service.CancelLayaway(id, layaway, reason, asStoreCredit: credit), null, "Apartado cancelado y reserva liberada.");
    }
    private Task ExpireLayawaysAsync()
    {
        var id = Operation("layaway.expire", new { }); IReadOnlyList<Guid>? expired = null;
        return Execute(() => expired = _service.ExpireDueLayaways(id), () =>
        { _operations.Remove("layaway.expire"); _result.Text = $"Apartados vencidos procesados: {expired!.Count}. Las reservas se liberaron y los anticipos conservan crédito."; }, null);
    }

    private void LoadSelectedPrice()
    {
        if (_pricesGrid.SelectedItem is not PriceView row) return;
        _priceId = row.Id; _priceVariant.SelectedValue = row.Value.VariantId; _priceAmount.Text = AmountText(row.Value.PriceMinor);
        _priceFrom.SelectedDate = LocalDate(row.Value.FromUtc).Date; _priceUntil.SelectedDate = LocalDate(row.Value.ToUtc).Date;
    }
    private void LoadSelectedPromotion()
    {
        if (_promotionsGrid.SelectedItem is not PromotionView row) return;
        _promotionId = row.Id; _promotionName.Text = row.Value.Name; _promotionCategory.Text = row.Value.Category;
        _promotionQuantity.Text = row.Value.MinimumQuantity.ToString(CultureInfo.InvariantCulture); _promotionPercent.Text = (row.Value.DiscountBasisPoints / 100m).ToString(CultureInfo.InvariantCulture);
        _promotionPriority.Text = row.Value.Priority.ToString(CultureInfo.InvariantCulture); _promotionFrom.SelectedDate = LocalDate(row.Value.FromUtc).Date;
        _promotionUntil.SelectedDate = LocalDate(row.Value.ToUtc).Date; _promotionActive.IsChecked = row.Value.Active;
        _promotionFixed.Text = AmountText(row.Value.FixedDiscountMinor); _promotionCap.Text = row.Value.MaximumDiscountMinor is long cap ? AmountText(cap) : "";
        _promotionApplications.Text = row.Value.MaximumApplications.ToString(CultureInfo.InvariantCulture); _promotionStackable.IsChecked = row.Value.Stackable;
        _promotionCombo.Text = string.Join(Environment.NewLine, row.Value.Combo?.Select(part =>
            (_catalog.FirstOrDefault(item => item.VariantId == part.VariantId)?.Sku ?? part.VariantId.ToString()) + "=" + part.Quantity.ToString(CultureInfo.InvariantCulture)) ?? []);
    }
    private void LoadSelectedCount()
    {
        _activeCount = _countSelector.SelectedValue is Guid id ? _physicalCounts.SingleOrDefault(item => item.Id == id) : null;
        _countRows.Clear();
        if (_activeCount is null) return;
        foreach (var line in _activeCount.Lines) _countRows.Add(new()
        {
            VariantId = line.VariantId, Sku = _catalog.FirstOrDefault(item => item.VariantId == line.VariantId)?.Sku ?? line.VariantId.ToString(), Condition = line.Condition,
            ConditionLabel = ConditionLabel(line.Condition), Expected = line.ExpectedQuantity, Counted = line.CountedQuantity?.ToString(CultureInfo.InvariantCulture) ?? ""
        });
    }
    private void LoadExchangeLines()
    {
        var sale = _exchangeSale.SelectedValue is Guid id ? _exchangeSales.SingleOrDefault(item => item.Id == id) : null;
        SetItems(_exchangeLine, sale?.Lines.Select(line => new Choice(line.Id, $"{line.Sku} · {line.Quantity} vendidas · {line.Description}")).ToArray() ?? []);
    }
    private async Task Execute(Action operation, Action? success, string? message)
    {
        await _run(operation, () => { Refresh(); if (message is not null) _result.Text = message; success?.Invoke(); }, message);
    }
    private Button Button(string caption, Func<Task> action, bool secondary = false)
    {
        var button = new Button { Content = caption, Margin = new Thickness(0, 5, 8, 5), Padding = new Thickness(12, 10, 12, 10) };
        if (secondary && TryFindResource("Secondary") is Style style) button.Style = style;
        button.Click += async (_, _) => { try { await action(); } catch (Exception exception) { await _run(() => throw exception, null, null); } };
        return button;
    }
    private StackPanel Page(string key, string caption)
    {
        var panel = new StackPanel { Margin = new Thickness(14, 10, 14, 18) };
        var tab = new TabItem { Header = caption, Padding = new Thickness(8), Tag = key,
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        _pages.Add(key, tab); _tabs.Items.Add(tab); return panel;
    }
    private void Show(string key, bool visible) => _pages[key].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    private Guid Operation(string key, object request)
    {
        var payload = JsonSerializer.Serialize(request);
        if (!_operations.TryGetValue(key, out var previous) || previous.Payload != payload) _operations[key] = previous = (payload, Guid.NewGuid());
        return previous.Id;
    }
    private Guid PaymentId() => _paymentsGrid.SelectedItem is PaymentView row ? row.Id : throw Invalid("Selecciona un pago integrado.");
    private Guid FiscalId() => _fiscalGrid.SelectedItem is FiscalView row ? row.Id : throw Invalid("Selecciona un documento fiscal.");
    private string LocalDatabase()
    {
        var path = _service.DatabasePath;
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) throw Invalid("La copia local se realiza en la caja que almacena la base. Para servidor central sigue el procedimiento de respaldo del servidor.");
        return path;
    }
    private static string ApplicationRoot(string database)
    {
        var parent = Path.GetDirectoryName(database)!;
        return string.Equals(Path.GetFileName(parent), "data", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(parent)! : parent;
    }
    private DateTime LocalDate(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, TimeZoneInfo.FindSystemTimeZoneById(_profile?.TimeZoneId ?? "America/Bogota")).DateTime;
    private DateTimeOffset Utc(DatePicker picker)
    {
        var local = DateTime.SpecifyKind((picker.SelectedDate ?? throw Invalid("Selecciona las fechas del período.")).Date, DateTimeKind.Unspecified);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(_profile?.TimeZoneId ?? "America/Bogota");
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) throw Invalid("La fecha coincide con un cambio horario; elige una fecha sin ambigüedad.");
        return new(TimeZoneInfo.ConvertTimeToUtc(local, zone));
    }
    private string AmountText(long minor) => (minor / CatalogRules.Factor(_profile?.CurrencyScale ?? 2)).ToString($"F{_profile?.CurrencyScale ?? 2}", CultureInfo.InvariantCulture);
    private string Money(long minor) => AmountText(minor) + " " + _profile?.CurrencyCode;
    private long Minor(TextBox input, string label) => Minor(input.Text, label);
    private long Minor(string input, string label) => CatalogRules.ToMinor(Amount(input, label), _profile?.CurrencyScale ?? 2, label);
    private static decimal Amount(string input, string label) => decimal.TryParse(input.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
        CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : throw Invalid($"Introduce {label} como importe positivo o cero, sin separadores de miles.");
    private static int BasisPoints(TextBox input) => BasisPoints(input.Text);
    private static int BasisPoints(string text)
    {
        var value = Amount(text, "porcentaje") * 100;
        return value == decimal.Truncate(value) && value <= 10000 ? checked((int)value) : throw Invalid("El porcentaje debe estar entre 0 y 100 y admitir hasta dos decimales.");
    }
    private static int Integer(TextBox input, string label, int minimum, int maximum) => Integer(input.Text, label, minimum, maximum);
    private static int Integer(string text, string label, int minimum, int maximum) => int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && value >= minimum && value <= maximum ? value : throw Invalid($"Introduce {label} como entero entre {minimum} y {maximum}.");
    private static string Required(TextBox input, string label) => input.Text.Trim() is { Length: > 0 } value ? value : throw Invalid($"Introduce {label}.");
    private static Guid Selected(ComboBox combo, string label) => combo.SelectedValue is Guid id && id != Guid.Empty ? id : throw Invalid($"Selecciona {label}.");
    private static void Commit(DataGrid grid) { grid.CommitEdit(DataGridEditingUnit.Cell, true); grid.CommitEdit(DataGridEditingUnit.Row, true); }
    private static Binding Edit(string path) => new(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
    private static TextBox Input(string value = "") => new() { Text = value, MinWidth = 120, MaxLength = 500 };
    private static CheckBox Check(string caption, bool initial) => new() { Content = caption, IsChecked = initial, Margin = new Thickness(0, 10, 0, 10) };
    private static DatePicker DateInput(int days = 0) => new() { SelectedDate = DateTime.Today.AddDays(days), MinWidth = 140 };
    private static ComboBox Combo() => new() { MinWidth = 150, MaxWidth = 420, IsTextSearchEnabled = true };
    private static DataGrid Grid() => new() { MinHeight = 100, MaxHeight = 260, Margin = new Thickness(0, 8, 0, 10), IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, SelectedValuePath = "Id" };
    private static void Columns(DataGrid grid, params (string Caption, string Property)[] columns)
    {
        foreach (var (caption, property) in columns) grid.Columns.Add(new DataGridTextColumn { Header = caption, Binding = Edit(property), MinWidth = 95, Width = DataGridLength.Auto });
    }
    private static void SetItems<T>(ComboBox combo, IReadOnlyList<T> values)
    {
        var previous = combo.SelectedValue; combo.DisplayMemberPath = "Label"; combo.SelectedValuePath = "Id"; combo.ItemsSource = values; combo.SelectedValue = previous;
        if (combo.SelectedIndex < 0 && values.Count > 0) combo.SelectedIndex = 0;
    }
    private static void SetGrid<T>(DataGrid grid, IReadOnlyList<T> values)
    {
        var previous = grid.SelectedValue; grid.ItemsSource = values; grid.SelectedValue = previous;
        if (grid.SelectedIndex < 0 && values.Count > 0) grid.SelectedIndex = 0;
    }
    private static FrameworkElement Field(string caption, FrameworkElement element)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 4), MinWidth = 150 };
        panel.Children.Add(new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(100, 117, 139)), Margin = new Thickness(0, 9, 0, 5), FontSize = 12, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(element); return panel;
    }
    private static FrameworkElement Fields(params (string Caption, FrameworkElement Element)[] fields)
    {
        var wrap = new WrapPanel(); foreach (var field in fields) wrap.Children.Add(Field(field.Caption, field.Element)); return wrap;
    }
    private static FrameworkElement Buttons(params Button[] buttons)
    {
        var wrap = new WrapPanel(); foreach (var button in buttons) wrap.Children.Add(button); return wrap;
    }
    private static void Note(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(100, 117, 139)), Margin = new Thickness(0, 6, 0, 10) });
    private static void Section(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 7) });
    private static string State(ExternalState state) => state switch { ExternalState.Initiated => "Preparado", ExternalState.Pending => "Pendiente", ExternalState.Approved => "Aceptado", ExternalState.Rejected => "Rechazado", ExternalState.Compensated => "Compensado", _ => "Conciliar" };
    private static string ConditionLabel(InventoryCondition condition) => condition switch { InventoryCondition.Salable => "Vendible", InventoryCondition.Damaged => "Dañado", _ => "En revisión" };
    private static string Explanation(string message) => message switch { "simulated_only" => "Resultado de demostración; sin validez bancaria o fiscal.", "simulated_decline" => "Pago rechazado por el simulador.", "simulated_billing_required" => "El simulador rechazó los datos de facturación; corrige la referencia.", "not_found" => "El proveedor confirmó que no existe esta clave; un administrador puede reintentarla.", _ => message };
    private static PosException Invalid(string message) => new("form_validation", message);
    private sealed record Choice(Guid Id, string Label);
    private sealed record ModeChoice(TaxMode Id, string Label);
    private sealed record ConditionChoice(InventoryCondition Id, string Label);
    private sealed record TransportChoice(PrinterTransport Id, string Label);
    private sealed record PaperChoice(int Id, string Label);
    private sealed record TenderChoice(TenderKind Id, string Label);
    private sealed record PriceView(Guid Id, string Sku, string From, string Until, string Price, PricePeriod Value);
    private sealed record PromotionView(Guid Id, string Name, string Category, int Minimum, string Percent, string Status, PromotionRule Value);
    private sealed record ShiftViewRow(Guid Id, string Date, string Status, string Expected, string Counted, string Difference, ShiftView Value);
    private sealed record PaymentView(Guid Id, string Date, string Amount, string Status, string Approved, string Application, string Reference, string Message, IntegratedPaymentRecord Value);
    private sealed record FiscalView(Guid Id, string Number, string Status, int Attempts, string Reference, string Message);
    private sealed class TaxRow { public string Profile { get; set; } = ""; public string Percent { get; set; } = "0"; public TaxMode Mode { get; set; } = TaxMode.Exempt; }
    private sealed class DenominationRow { public string Value { get; set; } = "0"; public string Quantity { get; set; } = "0"; }
    private sealed class CountRow
    {
        public Guid VariantId { get; set; } public string Sku { get; set; } = ""; public InventoryCondition Condition { get; set; }
        public string ConditionLabel { get; set; } = ""; public int Expected { get; set; } public string Counted { get; set; } = "";
    }
}
