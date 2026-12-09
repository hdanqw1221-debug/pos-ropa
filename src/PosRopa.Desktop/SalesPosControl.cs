using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Pantalla dedicada de Ventas (POS): barra operativa, búsqueda rápida, catálogo visual y carrito fijo.</summary>
public sealed class SalesPosControl : UserControl
{
    private readonly IOperationsUiAdapter _adapter;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly Action<string> _navigate;
    private readonly ScannerPreferencesStore _scannerPreferences;

    private UiOperationsSnapshot? _snapshot;
    private ScannerPreferences _scanner = new();
    private IReadOnlyList<CatalogItem> _catalog = [];
    private IReadOnlyList<UiSuspendedCart> _suspendedCarts = [];
    private UiSaleEstimate? _estimate;
    private string _sessionKey = "";
    private string _selectedCategory = "Todas";
    private Guid? _selectedProductId;
    private Guid? _customerId;
    private decimal _globalDiscountFixed;
    private int _globalDiscountBasisPoints;
    private DiscountApproval? _discountApproval;
    private readonly List<CartLineState> _cart = [];
    private bool _busy;
    private UiSaleRequest? _uncertainCheckout;
    private int _quoteRevision;

    // Barra superior
    private readonly TextBlock _contextText = new() { FontSize = 12, Foreground = MutedBrush(), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _shiftBadge = new() { Padding = new Thickness(12, 6, 12, 6), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand };
    private readonly TextBlock _locationLabel = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = InkBrush(), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _changeLocationBtn = SecondaryBtn("Cambiar", null);

    // Zona central
    private readonly TextBox _searchBox = new() { Padding = new Thickness(10, 8, 10, 8), FontSize = 14, MaxLength = 120 };
    private readonly WrapPanel _categoryPills = new() { Margin = new Thickness(0, 8, 0, 10) };
    private readonly WrapPanel _catalogCards = new();
    private readonly Border _variantPickerCard = new()
    {
        Background = Brushes.White,
        BorderBrush = AccentBrush(),
        BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(14),
        Margin = new Thickness(0, 0, 0, 10),
        Visibility = Visibility.Collapsed
    };
    private readonly StackPanel _variantPickerContent = new();
    private readonly TextBlock _catalogFeedback = new() { FontSize = 12, Foreground = MutedBrush(), Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };

    // Carrito derecho fijo
    private readonly ColumnDefinition _cartColumn = new() { Width = new GridLength(390) };
    private readonly ComboBox _customerCombo = new() { DisplayMemberPath = nameof(CustomerChoice.Label), SelectedValuePath = nameof(CustomerChoice.Id) };
    private readonly StackPanel _cartLinesPanel = new();
    private readonly TextBlock _emptyCartNote = new()
    {
        Text = "Escanea un código de barras o selecciona una prenda del catálogo para comenzar.",
        Foreground = MutedBrush(),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 20, 0, 20),
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly TextBlock _subtotalText = ValueBlock();
    private readonly TextBlock _discountText = ValueBlock();
    private readonly TextBlock _taxText = ValueBlock();
    private readonly TextBlock _totalText = new() { FontSize = 22, FontWeight = FontWeights.Bold, Foreground = AccentBrush() };
    private readonly TextBlock _discountNote = new() { FontSize = 11, Foreground = AccentBrush(), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Button _recoverBtn = SecondaryBtn("Recuperar (0)", null);
    private readonly Button _checkoutBtn = new() { Content = "Cobrar · F8", FontSize = 15, FontWeight = FontWeights.SemiBold, Padding = new Thickness(16, 12, 16, 12) };

    // Barra inferior
    private readonly TextBlock _hardwareStatus = new() { FontSize = 11, Foreground = MutedBrush(), TextWrapping = TextWrapping.Wrap };

    /// <summary>Indica si el carrito tiene líneas pendientes sin confirmar.</summary>
    public bool HasPendingCart => _cart.Count > 0;

    public SalesPosControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run,
        Action<string> navigate, ScannerPreferencesStore? scannerPreferences = null)
    {
        _adapter = adapter;
        _run = run;
        _navigate = navigate;
        _scannerPreferences = scannerPreferences ?? new ScannerPreferencesStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa", "scanner-ui.json"));

        Background = ColorBrush(245, 247, 251);
        Foreground = InkBrush();

        var root = new DockPanel();
        var topBar = BuildTopBar();
        DockPanel.SetDock(topBar, Dock.Top);
        root.Children.Add(topBar);

        var footerBar = BuildHardwareBar();
        DockPanel.SetDock(footerBar, Dock.Bottom);
        root.Children.Add(footerBar);

        var workspace = new Grid { Margin = new Thickness(0, 12, 0, 10) };
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        workspace.ColumnDefinitions.Add(_cartColumn);

        var center = BuildCatalogPanel();
        var right = BuildCartPanel();
        Grid.SetColumn(center, 0);
        Grid.SetColumn(right, 2);
        workspace.Children.Add(center);
        workspace.Children.Add(right);
        root.Children.Add(workspace);

        Content = root;

        SizeChanged += (_, e) =>
        {
            _cartColumn.Width = e.NewSize.Width < 1020 ? new GridLength(330) : new GridLength(390);
            var compact = e.NewSize.Height < 560;
            _totalText.FontSize = compact ? 18 : 22;
            _checkoutBtn.Padding = compact ? new Thickness(12, 8, 12, 8) : new Thickness(16, 12, 16, 12);
        };

        PreviewKeyDown += async (_, e) => await HandleShortcutAsync(e);
    }

    private Border BuildTopBar()
    {
        var bar = new Border
        {
            Background = Brushes.White,
            BorderBrush = ColorBrush(226, 232, 240),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10)
        };
        var dock = new DockPanel { LastChildFill = true };

        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var newSaleBtn = PrimaryBtn("Nueva venta", () => TryNewSale());
        newSaleBtn.Margin = new Thickness(0, 0, 12, 0);
        leftBtns.Children.Add(newSaleBtn);
        DockPanel.SetDock(leftBtns, Dock.Left);
        dock.Children.Add(leftBtns);

        var rightGroup = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        _shiftBadge.Click += (_, _) => _navigate("cash");
        _shiftBadge.Margin = new Thickness(0, 0, 10, 0);

        var locBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        locBox.Children.Add(_locationLabel);
        _changeLocationBtn.Padding = new Thickness(8, 4, 8, 4);
        _changeLocationBtn.FontSize = 11;
        _changeLocationBtn.Margin = new Thickness(6, 0, 0, 0);
        _changeLocationBtn.Click += async (_, _) => await ChangeDispatchLocationAsync();
        locBox.Children.Add(_changeLocationBtn);

        var historyBtn = SecondaryBtn("Historial y cambios", () => _navigate("history"));
        historyBtn.Padding = new Thickness(10, 6, 10, 6);

        rightGroup.Children.Add(_shiftBadge);
        rightGroup.Children.Add(locBox);
        rightGroup.Children.Add(historyBtn);
        DockPanel.SetDock(rightGroup, Dock.Right);
        dock.Children.Add(rightGroup);

        dock.Children.Add(_contextText);
        bar.Child = dock;
        return bar;
    }

    private Border BuildCatalogPanel()
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = ColorBrush(226, 232, 240),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14)
        };
        var dock = new DockPanel();

        var top = new StackPanel();
        var searchRow = new DockPanel();
        var refreshBtn = SecondaryBtn("Actualizar · F5", async () => await RefreshDataAsync());
        refreshBtn.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(refreshBtn, Dock.Right);
        searchRow.Children.Add(refreshBtn);

        var searchBtn = PrimaryBtn("Buscar / Escanear", () => ResolveOrFilterSearch());
        searchBtn.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(searchBtn, Dock.Right);
        searchRow.Children.Add(searchBtn);

        _searchBox.ToolTip = "Escanear código de barras o buscar por prenda / SKU (F2)";
        _searchBox.KeyDown += (_, e) =>
        {
            var isScannerTrigger = (_scanner.Suffix == ScannerSuffix.Enter && e.Key == Key.Enter) ||
                                   (_scanner.Suffix == ScannerSuffix.Tab && e.Key == Key.Tab && !string.IsNullOrWhiteSpace(_searchBox.Text));
            if (isScannerTrigger || e.Key == Key.Enter)
            {
                e.Handled = true;
                ResolveOrFilterSearch();
            }
        };
        _searchBox.TextChanged += (_, _) =>
        {
            if (!_busy && _snapshot is not null) RenderCatalogCards();
        };
        searchRow.Children.Add(_searchBox);

        top.Children.Add(new TextBlock { Text = "Escanear código o buscar prenda (F2)", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = MutedBrush(), Margin = new Thickness(0, 0, 0, 4) });
        top.Children.Add(searchRow);
        top.Children.Add(_categoryPills);
        top.Children.Add(_catalogFeedback);
        _variantPickerCard.Child = _variantPickerContent;
        top.Children.Add(_variantPickerCard);

        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroll.Content = _catalogCards;
        dock.Children.Add(scroll);

        card.Child = dock;
        return card;
    }

    private Border BuildCartPanel()
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = ColorBrush(226, 232, 240),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14)
        };
        var customerHeader = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        customerHeader.Children.Add(new TextBlock { Text = "TICKET EN CURSO", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = AccentBrush() });
        var custRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var addCustBtn = SecondaryBtn("+ Cliente", async () => await QuickAddCustomerAsync());
        addCustBtn.Padding = new Thickness(8, 4, 8, 4);
        addCustBtn.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(addCustBtn, Dock.Right);
        custRow.Children.Add(addCustBtn);
        _customerCombo.SelectionChanged += (_, _) =>
        {
            if (_customerCombo.SelectedValue is Guid id) _customerId = id == Guid.Empty ? null : id;
            _ = RecalculateQuoteAsync();
        };
        custRow.Children.Add(_customerCombo);
        customerHeader.Children.Add(custRow);

        // Totales y botones abajo fijos
        var bottom = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var totalsBox = new Border
        {
            Background = ColorBrush(241, 245, 249),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var tStack = new StackPanel();
        AddSummaryRow(tStack, "Subtotal", _subtotalText);
        AddSummaryRow(tStack, "Descuentos", _discountText);
        tStack.Children.Add(_discountNote);
        AddSummaryRow(tStack, "Impuestos", _taxText);
        tStack.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 6) });
        var grandDock = new DockPanel();
        DockPanel.SetDock(_totalText, Dock.Right);
        grandDock.Children.Add(_totalText);
        grandDock.Children.Add(new TextBlock { Text = "Total", FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        tStack.Children.Add(grandDock);
        totalsBox.Child = tStack;
        bottom.Children.Add(totalsBox);

        var actionGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 8) };
        var discBtn = SecondaryBtn("Descuento", async () => await EditDiscountAsync());
        discBtn.Margin = new Thickness(0, 0, 4, 6);
        var suspBtn = SecondaryBtn("Suspender", async () => await SuspendCartAsync());
        suspBtn.Margin = new Thickness(4, 0, 0, 6);
        _recoverBtn.Margin = new Thickness(0, 0, 4, 0);
        _recoverBtn.Click += async (_, _) => await RecoverCartAsync();
        var clearBtn = SecondaryBtn("Vaciar", () => TryNewSale());
        clearBtn.Margin = new Thickness(4, 0, 0, 0);
        actionGrid.Children.Add(discBtn);
        actionGrid.Children.Add(suspBtn);
        actionGrid.Children.Add(_recoverBtn);
        actionGrid.Children.Add(clearBtn);
        bottom.Children.Add(actionGrid);

        _checkoutBtn.Click += async (_, _) => await OpenPaymentDialogAsync();
        bottom.Children.Add(_checkoutBtn);
        var cartScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var rightStack = new StackPanel();
        rightStack.Children.Add(customerHeader);
        rightStack.Children.Add(_emptyCartNote);
        rightStack.Children.Add(_cartLinesPanel);
        rightStack.Children.Add(bottom);
        cartScroll.Content = rightStack;
        card.Child = cartScroll;
        return card;
    }

    private Border BuildHardwareBar()
    {
        var border = new Border
        {
            Background = ColorBrush(241, 245, 249),
            BorderBrush = ColorBrush(226, 232, 240),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 6, 12, 6)
        };
        border.Child = _hardwareStatus;
        return border;
    }

    /// <summary>Recarga instantánea del adaptador, catálogo y preferencias del lector.</summary>
    public void Refresh()
    {
        _snapshot = _adapter.GetSnapshot();
        _catalog = _adapter.GetCatalogItems();
        try { _scanner = _scannerPreferences.Load(); } catch (PosException) { _scanner = new(); }

        if (_sessionKey != _snapshot.SessionKey)
        {
            _sessionKey = _snapshot.SessionKey;
            ClearCartState();
            _selectedCategory = "Todas";
            _selectedProductId = null;
            _variantPickerCard.Visibility = Visibility.Collapsed;
        }

        if (_snapshot.Permissions.Sell)
        {
            try { _suspendedCarts = _adapter.GetSuspendedCarts(); } catch (PosException) { _suspendedCarts = []; }
        }

        _contextText.Text = $"{_snapshot.StoreName} · {_snapshot.BranchName} · {_snapshot.RegisterName} · {_snapshot.TerminalName} · {_snapshot.OperatorName}";
        UpdateShiftBadge();
        _locationLabel.Text = $"Salida: {(_snapshot.DispatchLocationName.Length > 0 ? _snapshot.DispatchLocationName : "Sin asignar")}";
        _changeLocationBtn.Visibility = _snapshot.CanEditDispatchLocation ? Visibility.Visible : Visibility.Collapsed;

        // Clientes
        var customers = new List<CustomerChoice> { new(Guid.Empty, "Cliente general (mostrador)") };
        customers.AddRange(_snapshot.Customers.Select(c => new CustomerChoice(c.Id, string.IsNullOrWhiteSpace(c.Contact) ? c.Name : $"{c.Name} · {c.Contact}")));
        var desiredCust = _customerId ?? Guid.Empty;
        _customerCombo.ItemsSource = customers;
        _customerCombo.SelectedValue = customers.Any(c => c.Id == desiredCust) ? desiredCust : Guid.Empty;

        _recoverBtn.Content = $"Recuperar ({_suspendedCarts.Count})";
        _recoverBtn.IsEnabled = _suspendedCarts.Count > 0;

        var prefixInfo = string.IsNullOrWhiteSpace(_scanner.Prefix) ? "" : $" · Prefijo '{_scanner.Prefix}'";
        var devInfo = string.IsNullOrWhiteSpace(_scanner.DeviceName) ? "" : $" · {_scanner.DeviceName}";
        _hardwareStatus.Text = $"Impresora: {_snapshot.PrinterSummary} · Lector HID: sufijo {_scanner.Suffix}{prefixInfo}{devInfo} (configuración en Gestión operativa > Impresora y lector HID)";

        RenderCategoryPills();
        RenderCatalogCards();
        RenderCart();
        ProtectUncertainCheckout();
        _ = RecalculateQuoteAsync();
    }

    /// <summary>Coloca el foco en el buscador/escáner de código de barras.</summary>
    public void FocusSearchInput() => _searchBox.Focus();

    /// <summary>Permite simular o invocar una lectura de código directamente desde pruebas automatizadas.</summary>
    public bool ScanOrSelectCode(string rawCode)
    {
        var code = StripScannerPrefix(rawCode);
        var found = FindVariantByScan(code);
        if (found is null) return false;
        AddVariantToCart(found.VariantId, 1);
        return true;
    }

    /// <summary>Agrega una variante por Id al carrito y recalcula totales.</summary>
    public void AddVariantToCart(Guid variantId, int quantity = 1)
    {
        if (_snapshot is null || _uncertainCheckout is not null || quantity <= 0) return;
        var item = _catalog.FirstOrDefault(x => x.VariantId == variantId);
        if (item is null) return;
        var index = _cart.FindIndex(line => line.VariantId == variantId);
        if (index >= 0) _cart[index] = _cart[index] with { Quantity = _cart[index].Quantity + quantity };
        else _cart.Add(new(item.VariantId, item.Sku, item.Name, $"{item.Size} · {item.Color}", item.Price, quantity));
        _discountApproval = null;
        _discountNote.Visibility = Visibility.Collapsed;
        RenderCart();
        _ = RecalculateQuoteAsync();
    }

    private void UpdateShiftBadge()
    {
        if (_snapshot is null) return;
        var isCounting = _snapshot.ShiftSummary.Contains("Arqueo en curso", StringComparison.OrdinalIgnoreCase);
        if (!_snapshot.HasOpenShift)
        {
            _shiftBadge.Content = "Caja cerrada (Ir a Caja)";
            _shiftBadge.Background = ColorBrush(254, 226, 226);
            _shiftBadge.Foreground = ColorBrush(153, 27, 27);
        }
        else if (isCounting)
        {
            _shiftBadge.Content = "Arqueo en curso";
            _shiftBadge.Background = ColorBrush(254, 243, 199);
            _shiftBadge.Foreground = ColorBrush(146, 64, 14);
        }
        else
        {
            _shiftBadge.Content = "Turno abierto";
            _shiftBadge.Background = ColorBrush(209, 250, 229);
            _shiftBadge.Foreground = ColorBrush(6, 95, 70);
        }
    }

    private void RenderCategoryPills()
    {
        _categoryPills.Children.Clear();
        var categories = new List<string> { "Todas" };
        categories.AddRange(_catalog.Where(x => x.Active && !string.IsNullOrWhiteSpace(x.Category)).Select(x => x.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x));
        if (!categories.Contains(_selectedCategory, StringComparer.OrdinalIgnoreCase)) _selectedCategory = "Todas";
        foreach (var cat in categories)
        {
            var active = string.Equals(cat, _selectedCategory, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Content = cat,
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 12,
                Background = active ? AccentBrush() : ColorBrush(241, 245, 249),
                Foreground = active ? Brushes.White : InkBrush(),
                BorderThickness = new Thickness(0)
            };
            btn.Click += (_, _) =>
            {
                _selectedCategory = cat;
                RenderCategoryPills();
                RenderCatalogCards();
            };
            _categoryPills.Children.Add(btn);
        }
    }

    private void RenderCatalogCards()
    {
        _catalogCards.Children.Clear();
        if (_snapshot is null) return;
        var query = StripScannerPrefix(_searchBox.Text);
        var stockByVariant = StockByVariantAtDispatch();

        var filtered = _catalog.Where(item => item.Active &&
            (_selectedCategory == "Todas" || item.Category.Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase)) &&
            (query.Length == 0 ||
             item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             item.Sku.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             item.Size.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             item.Color.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             item.Barcodes.Any(b => b.Code.Contains(query, StringComparison.OrdinalIgnoreCase)))).ToList();

        var groups = filtered.GroupBy(item => item.ProductId).OrderBy(g => g.First().Name).Take(60).ToList();
        _catalogFeedback.Text = groups.Count == 0
            ? "No hay prendas activas que coincidan con el filtro."
            : $"{groups.Count} modelos mostrados ({filtered.Count} variantes activas). Haz clic para elegir talla y color.";

        foreach (var group in groups)
        {
            var head = group.First();
            var variants = group.OrderBy(v => v.SizeOrder).ThenBy(v => v.Size).ThenBy(v => v.Color).ToList();
            var minPrice = variants.Min(v => v.Price);
            var maxPrice = variants.Max(v => v.Price);
            var priceLabel = minPrice == maxPrice ? Money(minPrice) : $"Desde {Money(minPrice)}";
            var totalStock = variants.Sum(v => stockByVariant.GetValueOrDefault(v.VariantId, 0));

            var card = new Border
            {
                Width = 178,
                Background = _selectedProductId == group.Key ? ColorBrush(240, 253, 250) : ColorBrush(248, 250, 252),
                BorderBrush = _selectedProductId == group.Key ? AccentBrush() : ColorBrush(226, 232, 240),
                BorderThickness = new Thickness(_selectedProductId == group.Key ? 1.5 : 1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 10, 10),
                Cursor = Cursors.Hand
            };

            var stack = new StackPanel();
            // Foto o placeholder limpio
            var thumb = PosFormatting.LoadThumbnail(_adapter.ResolveImagePath(head.ImageKey));
            if (thumb is not null)
            {
                stack.Children.Add(new Border
                {
                    Height = 84,
                    CornerRadius = new CornerRadius(6),
                    ClipToBounds = true,
                    Background = ColorBrush(226, 232, 240),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill }
                });
            }
            else
            {
                var initials = string.IsNullOrWhiteSpace(head.Name) ? "PR" : head.Name[..Math.Min(2, head.Name.Length)].ToUpperInvariant();
                stack.Children.Add(new Border
                {
                    Height = 76,
                    CornerRadius = new CornerRadius(6),
                    Background = ColorBrush(224, 242, 254),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = new TextBlock
                    {
                        Text = initials,
                        FontSize = 22,
                        FontWeight = FontWeights.Bold,
                        Foreground = ColorBrush(14, 116, 144),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });
            }

            stack.Children.Add(new TextBlock { Text = head.Name, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = head.Name });
            stack.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(head.Category) ? "General" : head.Category, FontSize = 11, Foreground = MutedBrush(), Margin = new Thickness(0, 2, 0, 6) });
            stack.Children.Add(new TextBlock { Text = priceLabel, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = AccentBrush() });
            stack.Children.Add(new TextBlock
            {
                Text = totalStock > 0 ? $"Disp: {totalStock} · {variants.Count} var." : $"Sin stock ({variants.Count} var.)",
                FontSize = 11,
                Foreground = totalStock > 0 ? ColorBrush(6, 95, 70) : ColorBrush(180, 83, 9),
                Margin = new Thickness(0, 3, 0, 0)
            });

            card.Child = stack;
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (variants.Count == 1)
                {
                    _variantPickerCard.Visibility = Visibility.Collapsed;
                    _selectedProductId = null;
                    AddVariantToCart(variants[0].VariantId, 1);
                }
                else
                {
                    ShowVariantPicker(group.Key, head.Name, variants, stockByVariant);
                }
            };
            _catalogCards.Children.Add(card);
        }
    }

    private void ShowVariantPicker(Guid productId, string productName, IReadOnlyList<CatalogItem> variants, Dictionary<Guid, int> stockByVariant)
    {
        _selectedProductId = productId;
        _variantPickerContent.Children.Clear();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var closeBtn = SecondaryBtn("Cerrar", () => { _variantPickerCard.Visibility = Visibility.Collapsed; _selectedProductId = null; RenderCatalogCards(); });
        closeBtn.Padding = new Thickness(8, 3, 8, 3);
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);
        header.Children.Add(new TextBlock { Text = $"Selecciona talla y color — {productName}", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _variantPickerContent.Children.Add(header);

        var wrap = new WrapPanel();
        foreach (var variant in variants)
        {
            var avail = stockByVariant.GetValueOrDefault(variant.VariantId, 0);
            var btn = new Button
            {
                Content = $"{variant.Size} · {variant.Color} ({Money(variant.Price)}) · {avail} u.",
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 8, 8),
                Background = avail > 0 ? ColorBrush(240, 253, 250) : ColorBrush(254, 243, 199),
                Foreground = InkBrush(),
                BorderBrush = avail > 0 ? AccentBrush() : ColorBrush(245, 158, 11),
                BorderThickness = new Thickness(1)
            };
            btn.Click += (_, _) =>
            {
                AddVariantToCart(variant.VariantId, 1);
                _variantPickerCard.Visibility = Visibility.Collapsed;
                _selectedProductId = null;
                RenderCatalogCards();
            };
            wrap.Children.Add(btn);
        }
        _variantPickerContent.Children.Add(wrap);
        _variantPickerCard.Visibility = Visibility.Visible;
        RenderCatalogCards();
    }

    private void RenderCart()
    {
        _cartLinesPanel.Children.Clear();
        _emptyCartNote.Visibility = _cart.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _checkoutBtn.IsEnabled = _cart.Count > 0;
        var stockByVariant = StockByVariantAtDispatch();

        for (var i = 0; i < _cart.Count; i++)
        {
            var index = i;
            var line = _cart[i];
            var avail = stockByVariant.GetValueOrDefault(line.VariantId, 0);
            var rowCard = new Border
            {
                BorderBrush = line.Quantity > avail ? ColorBrush(245, 158, 11) : ColorBrush(226, 232, 240),
                Background = line.Quantity > avail ? ColorBrush(255, 251, 235) : Brushes.White,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var stack = new StackPanel();
            var top = new DockPanel();
            var remove = SecondaryBtn("×", () => { _cart.RemoveAt(index); OnCartMutated(); });
            remove.Padding = new Thickness(8, 2, 8, 2);
            DockPanel.SetDock(remove, Dock.Right);
            top.Children.Add(remove);
            top.Children.Add(new TextBlock { Text = $"{line.Name} ({line.VariantLabel})", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 6, 0) });
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock { Text = $"{line.Sku} · {Money(line.UnitPrice)} c/u", FontSize = 11, Foreground = MutedBrush(), Margin = new Thickness(0, 2, 0, 6) });

            var controls = new DockPanel();
            var subtotal = new TextBlock { Text = Money(line.UnitPrice * line.Quantity), FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(subtotal, Dock.Right);
            controls.Children.Add(subtotal);

            var qtyGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var minus = SecondaryBtn("−", () =>
            {
                if (_cart[index].Quantity <= 1) _cart.RemoveAt(index);
                else _cart[index] = _cart[index] with { Quantity = _cart[index].Quantity - 1 };
                OnCartMutated();
            });
            minus.Padding = new Thickness(10, 3, 10, 3);
            var qtyLabel = new TextBlock { Text = line.Quantity.ToString(CultureInfo.InvariantCulture), FontWeight = FontWeights.Bold, Width = 30, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var plus = SecondaryBtn("+", () =>
            {
                _cart[index] = _cart[index] with { Quantity = _cart[index].Quantity + 1 };
                OnCartMutated();
            });
            plus.Padding = new Thickness(10, 3, 10, 3);
            qtyGroup.Children.Add(minus); qtyGroup.Children.Add(qtyLabel); qtyGroup.Children.Add(plus);
            controls.Children.Add(qtyGroup);
            stack.Children.Add(controls);

            if (line.Quantity > avail)
                stack.Children.Add(new TextBlock { Text = $"Alerta de stock: disponibles {avail} en ubicación asignada.", FontSize = 11, Foreground = ColorBrush(180, 83, 9), Margin = new Thickness(0, 4, 0, 0) });

            rowCard.Child = stack;
            _cartLinesPanel.Children.Add(rowCard);
        }
    }

    private void OnCartMutated()
    {
        _discountApproval = null;
        _discountNote.Visibility = Visibility.Collapsed;
        RenderCart();
        _ = RecalculateQuoteAsync();
    }

    private async Task RecalculateQuoteAsync()
    {
        var revision = ++_quoteRevision;
        if (_snapshot is null || _cart.Count == 0)
        {
            _estimate = null;
            _subtotalText.Text = Money(0m);
            _discountText.Text = Money(0m);
            _taxText.Text = Money(0m);
            _totalText.Text = Money(0m);
            return;
        }
        var subtotal = _cart.Sum(line => line.UnitPrice * line.Quantity);
        _subtotalText.Text = Money(subtotal);
        _totalText.Text = Money(Math.Max(0m, subtotal - _globalDiscountFixed));
        if (_snapshot.DispatchLocationId is not Guid locationId) return;

        var request = BuildDraftRequest(Guid.Empty, locationId);
        try
        {
            var est = await Task.Run(() => _adapter.QuoteSale(request));
            if (revision != _quoteRevision) return;
            _estimate = est;
            _discountText.Text = Money(est.Discount);
            _taxText.Text = Money(est.Tax);
            _totalText.Text = Money(est.Total);
        }
        catch (PosException ex)
        {
            if (revision != _quoteRevision) return;
            _estimate = null;
            _catalogFeedback.Text = ex.Message;
        }
    }

    private async Task HandleShortcutAsync(KeyEventArgs e)
    {
        if (e.Key == Key.F2)
        {
            e.Handled = true;
            _searchBox.Focus();
            _searchBox.SelectAll();
            return;
        }
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            await RefreshDataAsync();
            return;
        }
        if (e.Key == Key.F8 && _cart.Count > 0 && !_busy)
        {
            e.Handled = true;
            await OpenPaymentDialogAsync();
            return;
        }

        // Captura con prefijo HID cuando el lector dispara con prefijo configurado aunque el foco esté en otro lado
        if (!string.IsNullOrEmpty(_scanner.Prefix) && e.Key == Key.Return && Keyboard.FocusedElement == _searchBox)
        {
            e.Handled = true;
            ResolveOrFilterSearch();
        }
    }

    private void ResolveOrFilterSearch()
    {
        var code = StripScannerPrefix(_searchBox.Text);
        if (code.Length == 0) { RenderCatalogCards(); return; }
        var match = FindVariantByScan(code);
        if (match is not null)
        {
            AddVariantToCart(match.VariantId, 1);
            _catalogFeedback.Text = $"Agregado: {match.Sku} · {match.Name} ({match.Size} · {match.Color}).";
            _searchBox.Clear();
            _searchBox.Focus();
        }
        else
        {
            RenderCatalogCards();
        }
    }

    private CatalogItem? FindVariantByScan(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        return _catalog.FirstOrDefault(item => item.Active && item.Barcodes.Any(b => b.Code.Equals(code, StringComparison.Ordinal)))
            ?? _catalog.FirstOrDefault(item => item.Active && item.Sku.Equals(code, StringComparison.OrdinalIgnoreCase));
    }

    private string StripScannerPrefix(string raw)
    {
        var clean = (raw ?? "").Trim();
        if (!string.IsNullOrEmpty(_scanner.Prefix) && clean.StartsWith(_scanner.Prefix, StringComparison.Ordinal))
            return clean[_scanner.Prefix.Length..].Trim();
        return clean;
    }

    private async Task EditDiscountAsync()
    {
        if (_snapshot is null || _cart.Count == 0 || _uncertainCheckout is not null) return;
        var subtotal = _cart.Sum(line => line.UnitPrice * line.Quantity);
        var modal = UiDialogs.PromptDiscount(Window.GetWindow(this), _snapshot.Permissions.Discounts,
            _snapshot.MaximumDiscountBasisPoints, subtotal, _globalDiscountFixed, _globalDiscountBasisPoints,
            _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode);
        if (modal is null) return;

        if (modal.FixedAmount == 0m && modal.BasisPoints == 0)
        {
            _globalDiscountFixed = 0m; _globalDiscountBasisPoints = 0; _discountApproval = null;
            _discountNote.Visibility = Visibility.Collapsed;
            await RecalculateQuoteAsync();
            return;
        }

        DiscountApproval? approval = null;
        if (modal.UsedSupervisorCredentials)
        {
            var ok = await _run(() => approval = _adapter.AuthorizeDiscount(modal.SupervisorUsername, modal.SupervisorPassword, modal.Reason),
                null, "Descuento autorizado por supervisor.");
            if (!ok || approval is null) return;
        }
        _globalDiscountFixed = modal.IsPercent ? 0m : modal.FixedAmount;
        _globalDiscountBasisPoints = modal.IsPercent ? modal.BasisPoints : 0;
        _discountApproval = approval;
        if (approval is not null)
        {
            _discountNote.Text = $"Autorizado por {approval.ApproverName} ({approval.Reason})";
            _discountNote.Visibility = Visibility.Visible;
        }
        else _discountNote.Visibility = Visibility.Collapsed;
        await RecalculateQuoteAsync();
    }

    private async Task SuspendCartAsync()
    {
        if (_snapshot?.DispatchLocationId is not Guid locationId || _cart.Count == 0 || _uncertainCheckout is not null) return;
        var opId = Guid.NewGuid();
        var lines = _cart.Select(line => new UiSaleLine(line.VariantId, line.Quantity, line.Discount, line.DiscountBasisPoints)).ToArray();
        await _run(() => _adapter.SuspendCart(opId, locationId, lines, _customerId, _globalDiscountFixed, _globalDiscountBasisPoints), () =>
        {
            ClearCartState();
            Refresh();
        }, "Venta suspendida sin descontar existencias.");
    }

    private async Task RecoverCartAsync()
    {
        if (_suspendedCarts.Count == 0 || _uncertainCheckout is not null) return;
        if (_cart.Count > 0 && !UiDialogs.Confirm(Window.GetWindow(this), "Reemplazar carrito", "Tienes prendas en el ticket actual. ¿Deseas reemplazarlo con una venta suspendida?", "Recuperar", "Cancelar"))
            return;
        UiSuspendedCart chosen;
        if (_suspendedCarts.Count == 1) chosen = _suspendedCarts[0];
        else
        {
            var picked = PickSuspendedCart();
            if (picked is null) return;
            chosen = picked;
        }
        if (chosen.LocationId != _snapshot?.DispatchLocationId)
        {
            if (_snapshot?.CanEditDispatchLocation != true)
            {
                _catalogFeedback.Text = "Este borrador usa otra ubicación. Un supervisor debe asignarla a esta terminal antes de recuperarlo.";
                return;
            }
            if (!await _run(() => _adapter.SaveDispatchLocation(chosen.LocationId), Refresh, "Ubicación del borrador recuperada.")) return;
        }
        UiSuspendedCart? recovered = null;
        await _run(() => recovered = _adapter.RecoverCart(Guid.NewGuid(), chosen.Id), () =>
        {
            if (recovered is null) return;
            LoadRecoveredCart(recovered);
        }, "Venta suspendida recuperada.");
    }

    private void LoadRecoveredCart(UiSuspendedCart cart)
    {
        ClearCartState();
        _customerId = cart.CustomerId;
        _globalDiscountFixed = cart.Discount;
        _globalDiscountBasisPoints = cart.GlobalDiscountBasisPoints;
        foreach (var line in cart.Lines)
        {
            var item = _catalog.Single(candidate => candidate.VariantId == line.VariantId);
            _cart.Add(new(item.VariantId, item.Sku, item.Name, $"{item.Size} · {item.Color}", item.Price, line.Quantity, line.Discount, line.DiscountBasisPoints));
        }
        Refresh();
    }

    private UiSuspendedCart? PickSuspendedCart()
    {
        UiSuspendedCart? chosen = null;
        var dialog = new Window
        {
            Title = "Recuperar venta suspendida",
            Owner = Window.GetWindow(this),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Brushes.White
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Selecciona una venta suspendida", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
        var list = new ListBox { ItemsSource = _suspendedCarts, DisplayMemberPath = nameof(UiSuspendedCart.Label), MaxHeight = 260 };
        if (_suspendedCarts.Count > 0) list.SelectedIndex = 0;
        panel.Children.Add(list);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = SecondaryBtn("Cancelar", () => dialog.DialogResult = false);
        cancel.Margin = new Thickness(0, 0, 8, 0);
        var ok = PrimaryBtn("Recuperar", () => { chosen = list.SelectedItem as UiSuspendedCart; dialog.DialogResult = chosen is not null; });
        btns.Children.Add(cancel); btns.Children.Add(ok);
        panel.Children.Add(btns);
        dialog.Content = panel;
        dialog.ShowDialog();
        return chosen;
    }

    private async Task QuickAddCustomerAsync()
    {
        var name = UiDialogs.PromptReason(Window.GetWindow(this), "Nuevo cliente rápido", "Nombre del cliente para asociar al ticket:", "", true, "Guardar cliente");
        if (name is null) return;
        await _run(() => _adapter.CreateCustomer(Guid.NewGuid(), name, ""), Refresh, "Cliente agregado.");
    }

    private async Task ChangeDispatchLocationAsync()
    {
        if (_snapshot is null || !_snapshot.CanEditDispatchLocation || _snapshot.DispatchLocationId is not Guid current || _uncertainCheckout is not null) return;
        var picked = UiDialogs.PromptLocationPicker(Window.GetWindow(this), _snapshot.Locations, current);
        if (picked is null || picked == current) return;
        await _run(() => _adapter.SaveDispatchLocation(picked.Value), Refresh, "Ubicación de salida de terminal actualizada.");
    }

    public async Task<UiSaleReceipt?> OpenPaymentDialogAsync()
    {
        if (_snapshot is null || _cart.Count == 0 || _busy) return null;
        if (_snapshot.DispatchLocationId is not Guid locationId) return null;
        _busy = true;
        try
        {
            var draft = _uncertainCheckout ?? BuildDraftRequest(Guid.NewGuid(), locationId);
            UiSaleEstimate? currentEstimate = _estimate;
            if (currentEstimate is null)
            {
                await _run(() => currentEstimate = _adapter.QuoteSale(draft), null, null);
            }
            if (currentEstimate is null) return null;

            var display = _cart.Select(line => new SalesCartDisplayLine(line.VariantId, line.Sku, line.Name, line.VariantLabel, line.Quantity, line.UnitPrice, line.Discount, line.UnitPrice * line.Quantity)).ToArray();
            var dialog = new PaymentDialog(Window.GetWindow(this), _adapter, _snapshot, draft, currentEstimate, display, _run, _scanner, () => _navigate("cash"));
            dialog.ShowDialog();
            _uncertainCheckout = dialog.UnresolvedRequest;
            ProtectUncertainCheckout();
            if (dialog.RequestedOpenCash)
            {
                _navigate("cash");
                return null;
            }
            if (dialog.CompletedReceipt is { } receipt)
            {
                ClearCartState();
                await RefreshDataAsync();
                _catalogFeedback.Text = $"Ticket {receipt.Ticket} cobrado correctamente.";
                _searchBox.Focus();
                return receipt;
            }
            return null;
        }
        finally { _busy = false; }
    }

    private async Task RefreshDataAsync()
    {
        await _run(() => { }, Refresh, "Catálogo y estado de turno actualizados.");
    }

    private void TryNewSale()
    {
        if (_uncertainCheckout is not null)
        {
            _catalogFeedback.Text = "Resuelve el cobro pendiente antes de vaciar o iniciar otra venta. Pulsa Resolver cobro pendiente · F8.";
            return;
        }
        if (_cart.Count == 0)
        {
            ClearCartState();
            RenderCart();
            _searchBox.Focus();
            return;
        }
        if (UiDialogs.Confirm(Window.GetWindow(this), "Nueva venta", "¿Deseas vaciar el carrito actual e iniciar una venta limpia?", "Vaciar carrito", "Seguir vendiendo"))
        {
            ClearCartState();
            RenderCart();
            _ = RecalculateQuoteAsync();
            _searchBox.Focus();
        }
    }

    private void ClearCartState()
    {
        _quoteRevision++;
        _uncertainCheckout = null;
        _cart.Clear();
        _customerId = null;
        _globalDiscountFixed = 0m;
        _globalDiscountBasisPoints = 0;
        _discountApproval = null;
        _estimate = null;
        _discountNote.Visibility = Visibility.Collapsed;
        ProtectUncertainCheckout();
    }

    private void ProtectUncertainCheckout()
    {
        var editable = _uncertainCheckout is null;
        _searchBox.IsEnabled = _catalogCards.IsEnabled = _cartLinesPanel.IsEnabled = _customerCombo.IsEnabled = _changeLocationBtn.IsEnabled = editable;
        _checkoutBtn.Content = editable ? "Cobrar · F8" : "Resolver cobro pendiente · F8";
        if (!editable) _catalogFeedback.Text = "Hay un cobro sin respuesta definitiva. El carrito y los pagos se conservan; pulsa F8 para consultar o reintentar la misma operación.";
    }

    private UiSaleRequest BuildDraftRequest(Guid operationId, Guid locationId) => new(
        operationId,
        locationId,
        _cart.Select(line => new UiSaleLine(line.VariantId, line.Quantity, line.Discount, line.DiscountBasisPoints)).ToArray(),
        _globalDiscountFixed,
        0m, 0m, 0m, "",
        _customerId,
        "", 0m,
        _globalDiscountBasisPoints,
        _discountApproval);

    private Dictionary<Guid, int> StockByVariantAtDispatch()
    {
        if (_snapshot?.DispatchLocationId is not Guid loc) return [];
        return _snapshot.Inventory.Where(row => row.LocationId == loc).ToDictionary(row => row.VariantId, row => row.Available);
    }

    /// <summary>Regresiones visuales de borradores y cobro pendiente con datos ficticios del ensayo.</summary>
    internal async Task<IReadOnlyList<string>> RunProductionSmokeAsync(Guid variantId, Guid locationId)
    {
        Refresh();
        var checks = new List<string>();
        var cart = new UiSuspendedCart(Guid.NewGuid(), locationId, null, [new(variantId, 1, 0m, 500)], 1m);
        LoadRecoveredCart(cart);
        var draft = BuildDraftRequest(Guid.NewGuid(), locationId);
        Check(draft.Lines.Single().DiscountBasisPoints == 500 && draft.Discount == 1m, "Recuperar borrador conserva el descuento porcentual por línea y el descuento global");
        var estimate = await Task.Run(() => _adapter.QuoteSale(draft));
        var item = _catalog.Single(row => row.VariantId == variantId);
        // El recorrido principal mide su ventana sin crear un HWND. La ventana de
        // ensayo se muestra por separado; el flujo real conserva su propietario.
        var dialog = new PaymentDialog(null, _adapter, _snapshot!, draft, estimate,
            [new(variantId, item.Sku, item.Name, item.Size + " · " + item.Color, 1, item.Price, 0m, estimate.Total)], _run, _scanner with { Prefix = "##" });
        checks.AddRange(dialog.RunProductionSmoke());
        _uncertainCheckout = draft with { SplitPayments = [new(TenderKind.Cash, estimate.Total, estimate.Total)] };
        ProtectUncertainCheckout();
        TryNewSale(); AddVariantToCart(variantId);
        Check(_cart.Count == 1 && _cart[0].Quantity == 1 && !_customerCombo.IsEnabled && !_searchBox.IsEnabled,
            "Ventas conserva el carrito y bloquea nueva venta o escaneo mientras se resuelve un cobro incierto");
        ClearCartState(); RenderCart();
        return checks;
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks.Add(message); }
    }

    private string Money(decimal value) => _snapshot is null
        ? PosFormatting.Money(value)
        : PosFormatting.Money(value, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode);

    private static void AddSummaryRow(Panel panel, string label, TextBlock value)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        DockPanel.SetDock(value, Dock.Right);
        dock.Children.Add(value);
        dock.Children.Add(new TextBlock { Text = label, Foreground = MutedBrush(), FontSize = 13 });
        panel.Children.Add(dock);
    }

    private static TextBlock ValueBlock() => new() { FontWeight = FontWeights.SemiBold, Foreground = InkBrush(), FontSize = 13 };
    private static Button PrimaryBtn(string text, Action onClick) { var b = new Button { Content = text }; b.Click += (_, _) => onClick(); return b; }
    private static Button SecondaryBtn(string text, Action? onClick)
    {
        var b = new Button { Content = text };
        if (System.Windows.Application.Current?.TryFindResource("Secondary") is Style style) b.Style = style;
        if (onClick is not null) b.Click += (_, _) => onClick();
        return b;
    }
    private static SolidColorBrush InkBrush() => new(Color.FromRgb(24, 48, 68));
    private static SolidColorBrush MutedBrush() => new(Color.FromRgb(100, 117, 139));
    private static SolidColorBrush AccentBrush() => new(Color.FromRgb(8, 126, 134));
    private static SolidColorBrush ColorBrush(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));

    private sealed record CustomerChoice(Guid Id, string Label);
    private sealed record CartLineState(Guid VariantId, string Sku, string Name, string VariantLabel, decimal UnitPrice, int Quantity, decimal Discount = 0, int DiscountBasisPoints = 0);
}
