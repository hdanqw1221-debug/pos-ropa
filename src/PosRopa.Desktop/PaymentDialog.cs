using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Línea visual resumida presentada al operador en el diálogo de cobro.</summary>
public sealed record SalesCartDisplayLine(
    Guid VariantId,
    string Sku,
    string Name,
    string VariantLabel,
    int Quantity,
    decimal UnitPrice,
    decimal Discount,
    decimal LineTotal);

/// <summary>Diálogo dedicado de cobro separado del armado de carrito; nunca confirma al pulsar Enter.</summary>
public sealed class PaymentDialog : Window
{
    private enum PaymentMode { Cash, ManualCard, Transfer, Mixed, Balance }

    private readonly IOperationsUiAdapter _adapter;
    private readonly UiOperationsSnapshot _snapshot;
    private readonly UiSaleRequest _initialRequest;
    private readonly UiSaleEstimate _estimate;
    private readonly IReadOnlyList<SalesCartDisplayLine> _lines;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly ScannerPreferences _scannerPrefs;
    private readonly ScannerPrefixGuard _scannerGuard;
    private readonly Action? _openCashAction;
    private readonly List<MixedPaymentRow> _mixedRows = [];
    private Guid _operationId;
    private UiSaleReceipt? _confirmed;
    private UiSaleRequest? _submittedRequest;
    private PaymentMode _mode = PaymentMode.Cash;
    private BalanceRecord? _activeBalance;
    private BalanceRecord? _mixedBalance;
    private bool _busy;

    private readonly StackPanel _checkoutPanel = new();
    private readonly StackPanel _postSalePanel = new();
    private readonly StackPanel _cashPanel = new();
    private readonly StackPanel _cardPanel = new();
    private readonly StackPanel _transferPanel = new();
    private readonly StackPanel _mixedPanel = new();
    private readonly StackPanel _balancePanel = new();

    private readonly Dictionary<PaymentMode, Button> _modeButtons = [];
    private readonly TextBox _cashReceived = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, Padding = new Thickness(10, 8, 10, 8), MaxLength = 20 };
    private readonly TextBlock _cashFeedback = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _cardRef = new() { Padding = new Thickness(10, 8, 10, 8), MaxLength = 80 };
    private readonly TextBox _transferRef = new() { Padding = new Thickness(10, 8, 10, 8), MaxLength = 80 };
    private readonly TextBox _balanceCode = new() { Padding = new Thickness(10, 8, 10, 8), MaxLength = 60 };
    private readonly TextBlock _balanceStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), Margin = new Thickness(0, 8, 0, 0) };

    private readonly ComboBox _mixedKind = new() { DisplayMemberPath = "Label", SelectedValuePath = "Kind", MinWidth = 170 };
    private readonly TextBox _mixedApplied = new() { MinWidth = 110, Padding = new Thickness(8, 6, 8, 6), MaxLength = 20 };
    private readonly TextBox _mixedReceived = new() { MinWidth = 110, Padding = new Thickness(8, 6, 8, 6), MaxLength = 20 };
    private readonly TextBox _mixedRef = new() { MinWidth = 160, Padding = new Thickness(8, 6, 8, 6), MaxLength = 80 };
    private readonly TextBlock _mixedRemaining = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly ItemsControl _mixedList = new();

    private readonly TextBlock _statusBanner = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _confirmButton = new() { Content = "Confirmar cobro", Padding = new Thickness(18, 12, 18, 12), FontSize = 15, FontWeight = FontWeights.SemiBold };
    private readonly Button _retryUncertainButton = new() { Content = "Consultar / reintentar operación", Padding = new Thickness(14, 10, 14, 10), Visibility = Visibility.Collapsed };

    private readonly TextBlock _postHeader = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = ColorBrush(17, 94, 89) };
    private readonly TextBlock _postSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 14), LineHeight = 20 };
    private readonly TextBlock _postPrintStatus = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _postPrintDetail = new() { TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _retryPrintButton = new() { Content = "Reintentar impresión", Padding = new Thickness(14, 10, 14, 10) };
    private readonly Button _copyPrintButton = new() { Content = "Imprimir copia", Padding = new Thickness(14, 10, 14, 10) };

    /// <summary>Recibo confirmado cuando el cobro culminó con éxito; null si se canceló.</summary>
    public UiSaleReceipt? CompletedReceipt => _confirmed;

    /// <summary>Petición exacta que debe conservarse si se vuelve al carrito tras una respuesta perdida.</summary>
    public UiSaleRequest? UnresolvedRequest => _confirmed is null && _adapter.HasUncertainOperation(_operationId) ? _submittedRequest : null;

    /// <summary>Solicita navegar a Caja cuando el usuario elige abrir un turno desde aquí.</summary>
    public bool RequestedOpenCash { get; private set; }

    public PaymentDialog(Window? owner, IOperationsUiAdapter adapter, UiOperationsSnapshot snapshot,
        UiSaleRequest initialRequest, UiSaleEstimate estimate, IReadOnlyList<SalesCartDisplayLine> lines,
        Func<Action, Action?, string?, Task<bool>> run, ScannerPreferences? scannerPrefs = null, Action? openCashAction = null)
    {
        _adapter = adapter;
        _snapshot = snapshot;
        _initialRequest = initialRequest;
        _estimate = estimate;
        _lines = lines;
        _run = run;
        _scannerPrefs = scannerPrefs ?? new();
        _scannerGuard = new(_scannerPrefs.Prefix);
        _openCashAction = openCashAction;
        _operationId = initialRequest.OperationId == Guid.Empty ? Guid.NewGuid() : initialRequest.OperationId;
        if (initialRequest.SplitPayments is { Count: > 0 }) _submittedRequest = initialRequest;

        Title = "Cobro · POS Ropa";
        Owner = owner;
        Width = 960;
        Height = 660;
        MinWidth = 780;
        MinHeight = 580;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Background = ColorBrush(245, 247, 251);

        var root = new Grid { Margin = new Thickness(20) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(470) });

        var leftCard = BuildSummaryColumn();
        var rightCard = BuildPaymentColumn();
        Grid.SetColumn(leftCard, 0);
        Grid.SetColumn(rightCard, 2);
        root.Children.Add(leftCard);
        root.Children.Add(rightCard);
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Tab)
            {
                var decision = _scannerGuard.Suffix();
                ReplayManualText(Keyboard.FocusedElement as TextBox, decision.ReplayText);
                if (decision.Handled)
                {
                    e.Handled = true;
                    ShowBanner("Lectura del escáner ignorada en Cobro. Vuelve al carrito y usa F2 para escanear prendas.", true);
                    return;
                }
            }
            if (e.Key == Key.Escape && !_busy)
            {
                e.Handled = true;
                Close();
            }
            // Protege importes numéricos: un lector HID con Enter jamás confirma un cobro desde campos numéricos.
            if (e.Key == Key.Enter && _confirmed is null)
                e.Handled = true;
        };
        PreviewTextInput += GuardNumericFromPrefix;

        Closing += (_, e) =>
        {
            if (!_busy) return;
            e.Cancel = true;
            ShowBanner("Espera el resultado del envío antes de volver al carrito. No se iniciará otro cobro.", true);
        };

        SelectMode(PaymentMode.Cash);
        UpdateCashFeedback();
        if (!_scannerGuard.IsEnabled)
            ShowBanner("Escanea prendas en Ventas con F2. En Cobro, el lector HID comparte el teclado y no se puede distinguir de la escritura de importes.", false);
        if (_submittedRequest is not null)
        {
            _mixedRows.AddRange(_submittedRequest.SplitPayments!.Select(split => new MixedPaymentRow(split.Kind, split.Applied, split.Received, split.Reference, split.BalanceId)));
            SelectMode(PaymentMode.Mixed);
            RefreshMixedSummary();
            SetUncertainState();
        }
    }

    private Border BuildSummaryColumn()
    {
        var card = CardBorder();
        var dock = new DockPanel();

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "RESUMEN DE VENTA", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = AccentBrush() });
        top.Children.Add(new TextBlock { Text = "Detalle antes de cobrar", FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = InkBrush(), Margin = new Thickness(0, 4, 0, 10) });
        if (!_snapshot.HasOpenShift)
        {
            var closedBanner = new Border
            {
                Background = ColorBrush(254, 242, 242),
                BorderBrush = ColorBrush(248, 113, 113),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var warnStack = new StackPanel();
            warnStack.Children.Add(new TextBlock { Text = "Caja cerrada en esta terminal", FontWeight = FontWeights.SemiBold, Foreground = ColorBrush(153, 27, 27) });
            warnStack.Children.Add(new TextBlock { Text = "Abre un turno en Caja antes de confirmar el cobro.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = InkBrush(), Margin = new Thickness(0, 4, 0, 8) });
            if (_openCashAction is not null)
            {
                var goCash = SecondaryBtn("Ir a Caja", () => { RequestedOpenCash = true; Close(); });
                warnStack.Children.Add(goCash);
            }
            closedBanner.Child = warnStack;
            top.Children.Add(closedBanner);
        }
        else
        {
            top.Children.Add(new TextBlock
            {
                Text = $"Salida: {_snapshot.DispatchLocationName} · Operador: {_snapshot.OperatorName}",
                Foreground = MutedBrush(),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);

        var footer = new Border
        {
            Background = ColorBrush(241, 245, 249),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 12, 0, 0)
        };
        var totals = new StackPanel();
        var subtotal = _lines.Sum(line => line.UnitPrice * line.Quantity);
        AddTotalRow(totals, "Subtotal", Money(subtotal));
        AddTotalRow(totals, "Descuentos", Money(_estimate.Discount));
        if (_initialRequest.DiscountApproval is { } approval)
            totals.Children.Add(new TextBlock { Text = $"Autorizado por {approval.ApproverName} · {approval.Reason}", FontSize = 11, Foreground = AccentBrush(), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) });
        AddTotalRow(totals, "Impuestos", Money(_estimate.Tax));
        totals.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8) });
        var grandRow = new DockPanel();
        grandRow.Children.Add(new TextBlock { Text = "TOTAL A COBRAR", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = InkBrush(), VerticalAlignment = VerticalAlignment.Center });
        var grandValue = new TextBlock { Text = Money(_estimate.Total), FontSize = 24, FontWeight = FontWeights.Bold, Foreground = AccentBrush(), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(grandValue, Dock.Right);
        grandRow.Children.Add(grandValue);
        totals.Children.Add(grandRow);
        footer.Child = totals;
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);

        var linesScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var linesPanel = new StackPanel();
        foreach (var line in _lines)
        {
            var item = new Border { BorderBrush = ColorBrush(226, 232, 240), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8, 0, 8) };
            var row = new DockPanel();
            var right = new TextBlock { Text = Money(line.LineTotal), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            info.Children.Add(new TextBlock { Text = $"{line.Name} · {line.VariantLabel}", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var detail = $"{line.Quantity} × {Money(line.UnitPrice)} · {line.Sku}" + (line.Discount > 0 ? $" · Desc. {Money(line.Discount)}" : "");
            info.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = MutedBrush() });
            row.Children.Add(info);
            item.Child = row;
            linesPanel.Children.Add(item);
        }
        linesScroll.Content = linesPanel;
        dock.Children.Add(linesScroll);

        card.Child = dock;
        return card;
    }

    private Border BuildPaymentColumn()
    {
        var card = CardBorder();
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var container = new StackPanel();

        BuildCheckoutView();
        BuildPostSaleView();
        _postSalePanel.Visibility = Visibility.Collapsed;

        container.Children.Add(_checkoutPanel);
        container.Children.Add(_postSalePanel);
        scroll.Content = container;
        card.Child = scroll;
        return card;
    }

    private void BuildCheckoutView()
    {
        _checkoutPanel.Children.Add(new TextBlock { Text = "MÉTODO DE PAGO", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = AccentBrush() });
        _checkoutPanel.Children.Add(new TextBlock { Text = "Selecciona cómo paga el cliente", FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = InkBrush(), Margin = new Thickness(0, 4, 0, 12) });

        var modesWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        foreach (var (mode, label) in new[]
        {
            (PaymentMode.Cash, "Efectivo"),
            (PaymentMode.ManualCard, "Tarjeta"),
            (PaymentMode.Transfer, "Transferencia"),
            (PaymentMode.Mixed, "Pago mixto"),
            (PaymentMode.Balance, "Bono / Saldo")
        })
        {
            if (mode == PaymentMode.ManualCard && _snapshot.PaymentPolicy?.ManualCardEnabled == false ||
                mode == PaymentMode.Transfer && _snapshot.PaymentPolicy?.TransferEnabled == false) continue;
            var button = new Button { Content = label, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8) };
            button.Click += (_, _) => SelectMode(mode);
            _modeButtons[mode] = button;
            modesWrap.Children.Add(button);
        }
        _checkoutPanel.Children.Add(modesWrap);

        BuildCashPanel();
        BuildCardPanel();
        BuildTransferPanel();
        BuildMixedPanel();
        BuildBalancePanel();
        _checkoutPanel.Children.Add(_cashPanel);
        _checkoutPanel.Children.Add(_cardPanel);
        _checkoutPanel.Children.Add(_transferPanel);
        _checkoutPanel.Children.Add(_mixedPanel);
        _checkoutPanel.Children.Add(_balancePanel);

        _checkoutPanel.Children.Add(_statusBanner);

        var actions = new DockPanel { Margin = new Thickness(0, 20, 0, 0) };
        var cancel = SecondaryBtn("Volver al carrito · Esc", () => Close());
        DockPanel.SetDock(cancel, Dock.Left);
        actions.Children.Add(cancel);

        _confirmButton.HorizontalAlignment = HorizontalAlignment.Right;
        _confirmButton.IsEnabled = _snapshot.HasOpenShift;
        _confirmButton.Click += async (_, _) => await ConfirmAsync();
        DockPanel.SetDock(_confirmButton, Dock.Right);
        actions.Children.Add(_confirmButton);
        _checkoutPanel.Children.Add(actions);

        _retryUncertainButton.Margin = new Thickness(0, 10, 0, 0);
        _retryUncertainButton.Click += async (_, _) => await ConfirmAsync();
        _checkoutPanel.Children.Add(_retryUncertainButton);
    }

    private void BuildCashPanel()
    {
        _cashPanel.Children.Add(new TextBlock { Text = "Efectivo recibido", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        _cashReceived.Text = PosFormatting.EditableAmount(_estimate.Total, _snapshot.Scale);
        _cashReceived.TextChanged += (_, _) => UpdateCashFeedback();
        _cashPanel.Children.Add(_cashReceived);

        var quickWrap = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
        var exactBtn = SecondaryBtn($"Importe exacto ({Money(_estimate.Total)})", () =>
        {
            _cashReceived.Text = PosFormatting.EditableAmount(_estimate.Total, _snapshot.Scale);
        });
        exactBtn.Margin = new Thickness(0, 0, 8, 8);
        quickWrap.Children.Add(exactBtn);

        foreach (var bill in PosFormatting.QuickDenominations(_snapshot.Currency))
        {
            var btn = SecondaryBtn(PosFormatting.Money(bill, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode), () =>
            {
                decimal current = 0m;
                try { current = PosFormatting.ParseNonNegativeAmount(_cashReceived.Text, "efectivo recibido"); } catch (PosException) { }
                var next = current == _estimate.Total ? bill : current + bill;
                _cashReceived.Text = PosFormatting.EditableAmount(next, _snapshot.Scale);
            });
            btn.Margin = new Thickness(0, 0, 6, 8);
            btn.Padding = new Thickness(10, 6, 10, 6);
            quickWrap.Children.Add(btn);
        }
        _cashPanel.Children.Add(quickWrap);
        _cashPanel.Children.Add(_cashFeedback);
    }

    private void BuildCardPanel()
    {
        _cardPanel.Children.Add(new TextBlock
        {
            Text = "Datáfono externo / comprobante manual",
            FontWeight = FontWeights.SemiBold,
            Foreground = InkBrush()
        });
        _cardPanel.Children.Add(new TextBlock
        {
            Text = $"Total por aplicar con tarjeta: {Money(_estimate.Total)}. El cobro en datáfono físico se realiza por fuera y debes ingresar su comprobante. (Pagos integrados simulados permanecen en Gestión operativa).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = MutedBrush(),
            Margin = new Thickness(0, 4, 0, 12)
        });
        _cardPanel.Children.Add(new TextBlock { Text = "Referencia / N° de aprobación (obligatorio)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        _cardPanel.Children.Add(_cardRef);
    }

    private void BuildTransferPanel()
    {
        _transferPanel.Children.Add(new TextBlock { Text = "Transferencia bancaria o billetera", FontWeight = FontWeights.SemiBold, Foreground = InkBrush() });
        _transferPanel.Children.Add(new TextBlock
        {
            Text = $"Total por aplicar: {Money(_estimate.Total)}. Verifica el abono recibido y registra la referencia del comprobante.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = MutedBrush(),
            Margin = new Thickness(0, 4, 0, 12)
        });
        _transferPanel.Children.Add(new TextBlock { Text = "Referencia de transferencia (obligatorio)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        _transferPanel.Children.Add(_transferRef);
    }

    private void BuildMixedPanel()
    {
        _mixedPanel.Children.Add(new TextBlock { Text = "Combinar varios medios en este cobro", FontWeight = FontWeights.SemiBold, Foreground = InkBrush() });
        _mixedPanel.Children.Add(new TextBlock { Text = "Agrega cada medio hasta cubrir el total. Solo el efectivo admite cambio.", FontSize = 12, Foreground = MutedBrush(), Margin = new Thickness(0, 4, 0, 10) });

        _mixedKind.ItemsSource = new[]
        {
            new TenderOption(TenderKind.Cash, "Efectivo"),
            new TenderOption(TenderKind.ManualCard, "Tarjeta (manual)"),
            new TenderOption(TenderKind.Transfer, "Transferencia"),
            new TenderOption(TenderKind.GiftCard, "Tarjeta regalo"),
            new TenderOption(TenderKind.StoreCredit, "Saldo a favor")
        }.Where(option => option.Kind != TenderKind.ManualCard || _snapshot.PaymentPolicy?.ManualCardEnabled != false)
         .Where(option => option.Kind != TenderKind.Transfer || _snapshot.PaymentPolicy?.TransferEnabled != false).ToArray();
        _mixedKind.SelectedIndex = 0;

        var form = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var col0 = new StackPanel();
        col0.Children.Add(FieldLabel("Medio")); col0.Children.Add(_mixedKind);
        col0.Children.Add(FieldLabel("Recibido (si es efectivo)")); col0.Children.Add(_mixedReceived);
        var col2 = new StackPanel();
        col2.Children.Add(FieldLabel("Importe aplicado")); col2.Children.Add(_mixedApplied);
        col2.Children.Add(FieldLabel("Referencia / Código saldo")); col2.Children.Add(_mixedRef);
        Grid.SetColumn(col0, 0); Grid.SetColumn(col2, 2);
        form.Children.Add(col0); form.Children.Add(col2);
        _mixedPanel.Children.Add(form);

        _mixedKind.SelectionChanged += (_, _) =>
        {
            var isCash = (_mixedKind.SelectedValue as TenderKind?) == TenderKind.Cash;
            _mixedReceived.IsEnabled = isCash;
            if (!isCash) _mixedReceived.Text = _mixedApplied.Text;
            else if (string.IsNullOrWhiteSpace(_mixedReceived.Text)) _mixedReceived.Text = _mixedApplied.Text;
        };

        var addBtn = SecondaryBtn("+ Agregar pago", AddMixedRow);
        addBtn.Margin = new Thickness(0, 4, 0, 8);
        _mixedPanel.Children.Add(addBtn);
        _mixedPanel.Children.Add(_mixedList);
        _mixedPanel.Children.Add(_mixedRemaining);
        RefreshMixedSummary();
    }

    private void BuildBalancePanel()
    {
        _balancePanel.Children.Add(new TextBlock { Text = "Tarjeta regalo o saldo a favor", FontWeight = FontWeights.SemiBold, Foreground = InkBrush() });
        _balancePanel.Children.Add(new TextBlock { Text = "Consulta el código para aplicar el saldo disponible. Si falta diferencia, usa Pago mixto.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = MutedBrush(), Margin = new Thickness(0, 4, 0, 10) });
        var row = new DockPanel();
        var lookup = SecondaryBtn("Consultar saldo", () => LookupBalance());
        DockPanel.SetDock(lookup, Dock.Right);
        lookup.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(lookup);
        row.Children.Add(_balanceCode);
        _balancePanel.Children.Add(row);
        _balancePanel.Children.Add(_balanceStatus);
    }

    private void BuildPostSaleView()
    {
        _postSalePanel.Children.Add(new TextBlock { Text = "COMPROBANTE CONFIRMADO", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = AccentBrush() });
        _postSalePanel.Children.Add(_postHeader);
        _postSalePanel.Children.Add(_postSummary);

        var printBox = new Border
        {
            Background = ColorBrush(241, 245, 249),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 18)
        };
        var printStack = new StackPanel();
        printStack.Children.Add(new TextBlock { Text = "Estado de impresión y cajón", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = InkBrush(), Margin = new Thickness(0, 0, 0, 4) });
        printStack.Children.Add(_postPrintStatus);
        printStack.Children.Add(_postPrintDetail);
        printBox.Child = printStack;
        _postSalePanel.Children.Add(printBox);

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        _retryPrintButton.Margin = new Thickness(0, 0, 8, 8);
        _copyPrintButton.Margin = new Thickness(0, 0, 8, 8);
        if (System.Windows.Application.Current?.TryFindResource("Secondary") is Style secStyle)
        {
            _retryPrintButton.Style = secStyle;
            _copyPrintButton.Style = secStyle;
        }
        _retryPrintButton.Click += async (_, _) => await PrintAfterSaleAsync(copy: false);
        _copyPrintButton.Click += async (_, _) => await PrintAfterSaleAsync(copy: true);
        var copyNumber = SecondaryBtn("Copiar N° ticket", () =>
        {
            if (_confirmed is not null) Clipboard.SetText(_confirmed.Ticket);
            ShowBanner($"Número {_confirmed?.Ticket} copiado.", false);
        });
        copyNumber.Margin = new Thickness(0, 0, 8, 8);
        actions.Children.Add(_retryPrintButton);
        actions.Children.Add(_copyPrintButton);
        actions.Children.Add(copyNumber);
        _postSalePanel.Children.Add(actions);

        var doneBtn = new Button
        {
            Content = "Nueva venta",
            Padding = new Thickness(20, 12, 20, 12),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        doneBtn.Click += (_, _) => Close();
        _postSalePanel.Children.Add(doneBtn);
    }

    private void SelectMode(PaymentMode mode)
    {
        _mode = mode;
        _cashPanel.Visibility = mode == PaymentMode.Cash ? Visibility.Visible : Visibility.Collapsed;
        _cardPanel.Visibility = mode == PaymentMode.ManualCard ? Visibility.Visible : Visibility.Collapsed;
        _transferPanel.Visibility = mode == PaymentMode.Transfer ? Visibility.Visible : Visibility.Collapsed;
        _mixedPanel.Visibility = mode == PaymentMode.Mixed ? Visibility.Visible : Visibility.Collapsed;
        _balancePanel.Visibility = mode == PaymentMode.Balance ? Visibility.Visible : Visibility.Collapsed;
        foreach (var pair in _modeButtons)
        {
            var active = pair.Key == mode;
            pair.Value.Background = active ? AccentBrush() : ColorBrush(226, 232, 240);
            pair.Value.Foreground = active ? Brushes.White : InkBrush();
        }
        HideBanner();
        if (mode == PaymentMode.Cash) _cashReceived.Focus();
        else if (mode == PaymentMode.ManualCard) _cardRef.Focus();
        else if (mode == PaymentMode.Transfer) _transferRef.Focus();
        else if (mode == PaymentMode.Balance) _balanceCode.Focus();
    }

    private void UpdateCashFeedback()
    {
        try
        {
            var received = PosFormatting.ParseNonNegativeAmount(_cashReceived.Text, "efectivo recibido");
            var diff = received - _estimate.Total;
            if (diff >= 0)
            {
                _cashFeedback.Foreground = ColorBrush(17, 94, 89);
                _cashFeedback.Text = $"Cambio a entregar: {Money(diff)}";
            }
            else
            {
                _cashFeedback.Foreground = ColorBrush(185, 28, 28);
                _cashFeedback.Text = $"Falta por cubrir: {Money(-diff)}";
            }
        }
        catch (PosException ex)
        {
            _cashFeedback.Foreground = ColorBrush(185, 28, 28);
            _cashFeedback.Text = ex.Message;
        }
    }

    private void AddMixedRow()
    {
        try
        {
            var kind = _mixedKind.SelectedValue is TenderKind value ? value : TenderKind.Cash;
            var applied = PosFormatting.ParseNonNegativeAmount(_mixedApplied.Text, "importe aplicado");
            if (applied <= 0) throw new PosException("payment", "El importe aplicado debe ser mayor que cero.");
            var received = kind == TenderKind.Cash
                ? (string.IsNullOrWhiteSpace(_mixedReceived.Text) ? applied : PosFormatting.ParseNonNegativeAmount(_mixedReceived.Text, "efectivo recibido"))
                : applied;
            if (kind == TenderKind.Cash && received < applied)
                throw new PosException("payment", "El efectivo recibido no puede ser menor al aplicado.");
            var reference = _mixedRef.Text.Trim();
            Guid? balanceId = null;
            if (kind is TenderKind.ManualCard or TenderKind.Transfer && reference.Length == 0)
                throw new PosException("payment_reference", "Registra la referencia del comprobante externo.");
            if (kind is TenderKind.GiftCard or TenderKind.StoreCredit)
            {
                if (reference.Length == 0) throw new PosException("balance", "Introduce el código de tarjeta regalo o crédito.");
                var bal = _adapter.FindBalance(reference) ?? throw new PosException("balance", "No se encontró el código de saldo.");
                if (bal.Kind != kind || !bal.Active) throw new PosException("balance", "El saldo está inactivo o no coincide con el tipo elegido.");
                _mixedBalance = bal;
                balanceId = bal.Id;
                reference = bal.Code;
            }
            _mixedRows.Add(new(kind, applied, received, reference, balanceId));
            _mixedApplied.Clear(); _mixedReceived.Clear(); _mixedRef.Clear();
            RefreshMixedSummary();
            HideBanner();
        }
        catch (PosException ex) { ShowBanner(ex.Message, true); }
    }

    private void RefreshMixedSummary()
    {
        _mixedList.ItemsSource = null;
        var container = new StackPanel();
        for (var i = 0; i < _mixedRows.Count; i++)
        {
            var index = i;
            var row = _mixedRows[i];
            var line = new Border { Background = ColorBrush(241, 245, 249), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6) };
            var dock = new DockPanel();
            var del = SecondaryBtn("Quitar", () => { _mixedRows.RemoveAt(index); RefreshMixedSummary(); });
            del.Padding = new Thickness(8, 3, 8, 3);
            DockPanel.SetDock(del, Dock.Right);
            dock.Children.Add(del);
            var text = $"{PosFormatting.TenderLabel(row.Kind)}: {Money(row.Applied)}" +
                       (row.Kind == TenderKind.Cash && row.Received > row.Applied ? $" (Recibido {Money(row.Received)} · Cambio {Money(row.Received - row.Applied)})" : "") +
                       (string.IsNullOrEmpty(row.Reference) ? "" : $" · Ref: {row.Reference}");
            dock.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) });
            line.Child = dock;
            container.Children.Add(line);
        }
        _mixedList.ItemsSource = new[] { container };
        var sum = _mixedRows.Sum(r => r.Applied);
        var rem = _estimate.Total - sum;
        _mixedRemaining.Foreground = rem == 0m ? ColorBrush(17, 94, 89) : ColorBrush(180, 83, 9);
        _mixedRemaining.Text = rem == 0m ? "Total cubierto exactamente."
            : rem > 0m ? $"Resta por cubrir: {Money(rem)}"
            : $"Excede el total por {Money(-rem)}. Ajusta los importes.";
        if (rem > 0m && string.IsNullOrWhiteSpace(_mixedApplied.Text))
            _mixedApplied.Text = PosFormatting.EditableAmount(rem, _snapshot.Scale);
    }

    private void LookupBalance()
    {
        try
        {
            var code = _balanceCode.Text.Trim();
            if (code.Length == 0) throw new PosException("balance", "Ingresa el código del bono o saldo.");
            _activeBalance = _adapter.FindBalance(code) ?? throw new PosException("balance", "No se encontró ese código.");
            var available = _activeBalance.BalanceMinor / CatalogRules.Factor(_snapshot.Scale);
            var status = _activeBalance.Active ? "Activo" : "Inactivo / Cancelado";
            _balanceStatus.Foreground = _activeBalance.Active && available >= _estimate.Total ? ColorBrush(17, 94, 89) : ColorBrush(180, 83, 9);
            _balanceStatus.Text = $"{PosFormatting.TenderLabel(_activeBalance.Kind)} · {status} · Disponible: {Money(available)}";
            HideBanner();
        }
        catch (PosException ex)
        {
            _activeBalance = null;
            _balanceStatus.Foreground = ColorBrush(185, 28, 28);
            _balanceStatus.Text = ex.Message;
        }
    }

    private async Task ConfirmAsync()
    {
        if (_busy || _confirmed is not null) return;
        HideBanner();
        UiSaleRequest request;
        try { request = _submittedRequest ?? BuildSaleRequest(); }
        catch (PosException ex) { ShowBanner(ex.Message, true); return; }

        _submittedRequest = request;
        _busy = true;
        _confirmButton.IsEnabled = _retryUncertainButton.IsEnabled = false;
        UiSaleReceipt? receipt = null;
        try
        {
            var ok = await _run(() => receipt = _adapter.ConfirmSale(request), null, "Venta confirmada.");
            if (receipt is not null)
            {
                _confirmed = receipt;
                ShowPostSale(receipt);
            }
            else if (_adapter.HasUncertainOperation(_operationId))
            {
                SetUncertainState();
            }
            else if (!ok)
            {
                // El servicio devolvió un rechazo conocido. Una corrección de importes
                // es una petición nueva; la identidad anterior no se reutiliza con otro contenido.
                _submittedRequest = null;
                _operationId = Guid.NewGuid();
            }
        }
        finally
        {
            _busy = false;
            _confirmButton.IsEnabled = _snapshot.HasOpenShift && _confirmed is null && !_adapter.HasUncertainOperation(_operationId);
            _retryUncertainButton.IsEnabled = true;
        }
    }

    private void SetUncertainState()
    {
        foreach (var panel in new[] { _cashPanel, _cardPanel, _transferPanel, _mixedPanel, _balancePanel }) panel.IsEnabled = false;
        foreach (var button in _modeButtons.Values) button.IsEnabled = false;
        _confirmButton.IsEnabled = false;
        _retryUncertainButton.Visibility = Visibility.Visible;
        ShowBanner("Resultado incierto. Consulta o reintenta la petición original. Puedes volver al carrito; quedará protegido hasta resolver este cobro.", true);
    }

    private UiSaleRequest BuildSaleRequest()
    {
        List<UiTenderInput> splits;
        switch (_mode)
        {
            case PaymentMode.Cash:
            {
                var received = PosFormatting.ParseNonNegativeAmount(_cashReceived.Text, "efectivo recibido");
                if (received < _estimate.Total)
                    throw new PosException("payment", "El efectivo recibido no cubre el total a cobrar.");
                splits = _estimate.Total == 0m
                    ? [new(TenderKind.Cash, 0m, 0m)]
                    : [new(TenderKind.Cash, _estimate.Total, received)];
                return _initialRequest with
                {
                    OperationId = _operationId,
                    CashReceived = received,
                    Card = 0m,
                    Transfer = 0m,
                    GiftCode = "",
                    GiftAmount = 0m,
                    SplitPayments = splits
                };
            }
            case PaymentMode.ManualCard:
            {
                var reference = _cardRef.Text.Trim();
                if (reference.Length == 0) throw new PosException("payment_reference", "Ingresa el número de aprobación o comprobante de tarjeta.");
                splits = [new(TenderKind.ManualCard, _estimate.Total, _estimate.Total, reference)];
                return _initialRequest with { OperationId = _operationId, Card = _estimate.Total, PaymentReference = reference, CashReceived = 0m, SplitPayments = splits };
            }
            case PaymentMode.Transfer:
            {
                var reference = _transferRef.Text.Trim();
                if (reference.Length == 0) throw new PosException("payment_reference", "Ingresa la referencia de la transferencia.");
                splits = [new(TenderKind.Transfer, _estimate.Total, _estimate.Total, reference)];
                return _initialRequest with { OperationId = _operationId, Transfer = _estimate.Total, PaymentReference = reference, CashReceived = 0m, SplitPayments = splits };
            }
            case PaymentMode.Balance:
            {
                if (_activeBalance is null) LookupBalance();
                if (_activeBalance is null) throw new PosException("balance", "Consulta un código válido de tarjeta regalo o saldo a favor.");
                var available = _activeBalance.BalanceMinor / CatalogRules.Factor(_snapshot.Scale);
                if (available < _estimate.Total)
                    throw new PosException("balance", "El saldo disponible no cubre el total. Utiliza Pago mixto para complementar con otro medio.");
                splits = [new(_activeBalance.Kind, _estimate.Total, _estimate.Total, _activeBalance.Code, _activeBalance.Id)];
                return _initialRequest with { OperationId = _operationId, GiftCode = _activeBalance.Code, GiftAmount = _estimate.Total, CashReceived = 0m, SplitPayments = splits };
            }
            case PaymentMode.Mixed:
            {
                if (_mixedRows.Count == 0) throw new PosException("payment", "Agrega al menos un medio de pago.");
                if (_mixedRows.Sum(r => r.Applied) != _estimate.Total)
                    throw new PosException("payment_total", "La suma de los pagos aplicados debe coincidir exactamente con el total a cobrar.");
                splits = _mixedRows.Select(r => new UiTenderInput(r.Kind, r.Applied, r.Received, r.Reference, r.BalanceId)).ToList();
                return _initialRequest with { OperationId = _operationId, SplitPayments = splits };
            }
            default:
                throw new PosException("payment", "Selecciona un medio de pago.");
        }
    }

    private void ShowPostSale(UiSaleReceipt receipt)
    {
        _checkoutPanel.Children.Remove(_statusBanner);
        if (!_postSalePanel.Children.Contains(_statusBanner)) _postSalePanel.Children.Add(_statusBanner);
        _checkoutPanel.Visibility = Visibility.Collapsed;
        _postSalePanel.Visibility = Visibility.Visible;
        _postHeader.Text = $"Ticket {receipt.Ticket} · {Money(receipt.Total)}";

        var paymentText = receipt.Payments is { Count: > 0 }
            ? string.Join("\n", receipt.Payments.Select(p => $"· {PosFormatting.TenderLabel(p.Kind)}: Aplicado {Money(p.AppliedMinor / CatalogRules.Factor(_snapshot.Scale))}" +
                (p.ChangeMinor > 0 ? $" · Cambio {Money(p.ChangeMinor / CatalogRules.Factor(_snapshot.Scale))}" : "") +
                (string.IsNullOrWhiteSpace(p.Reference) ? "" : $" ({p.Reference})")))
            : $"Total {Money(receipt.Total)} · Cambio {Money(receipt.Change)}";
        _postSummary.Text = paymentText;
        UpdatePrintStatusText(receipt.PrintState, receipt.PrintMessage);
    }

    private void UpdatePrintStatusText(string state, string detail)
    {
        var friendly = state switch
        {
            "Simulated" => "Enviado a impresora (Simulación)",
            "SpoolAccepted" => "Aceptado por la cola de impresión",
            "Failed" => "Fallo al enviar a impresora",
            "Uncertain" => "Resultado de impresión incierto (revisar equipo)",
            "Ready" => "Listo para imprimir",
            "Available" => "Impresión manual disponible",
            _ => string.IsNullOrWhiteSpace(state) ? (_snapshot.AutoPrintTickets ? "Pendiente de verificación" : "Impresión manual") : state
        };
        _postPrintStatus.Text = friendly;
        _postPrintStatus.Foreground = state is "Failed" or "Uncertain" ? ColorBrush(185, 28, 28) : ColorBrush(17, 94, 89);
        _postPrintDetail.Text = string.IsNullOrWhiteSpace(detail)
            ? (_snapshot.AutoOpenDrawerOnCash ? "Cajón configurado para apertura automática en efectivo. Una copia nunca cobra ni pulsa cajón." : "Una reimpresión o copia nunca vuelve a cobrar ni abre cajón.")
            : detail;
        var canRetryOriginal = state is "" or "Available" or "Ready" or "Failed";
        _retryPrintButton.Visibility = canRetryOriginal ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task PrintAfterSaleAsync(bool copy)
    {
        if (_confirmed is null || _busy) return;
        var reason = copy ? UiDialogs.PromptReason(this, "Copia de ticket", "Motivo de impresión de copia (no cobra ni abre cajón):", "Copia solicitada en mostrador") : "Impresión de ticket";
        if (reason is null) return;
        _busy = true;
        PrintJob? job = null;
        try
        {
            var saleId = _confirmed.Id;
            var copyId = Guid.NewGuid();
            await _run(() =>
            {
                var existing = copy ? null : _adapter.GetPrinterWorkspace().Tickets
                    .Where(item => item.SaleId == saleId && !item.Copy).OrderByDescending(item => item.CreatedUtc).FirstOrDefault();
                if (existing is { Attempts: > 0 } && string.IsNullOrWhiteSpace(existing.RequestReason))
                    throw new PosException("print_legacy", "Este intento original no conserva el motivo de envío. Revisa la impresora y solicita una copia explícita con motivo.");
                var id = existing?.Id ?? copyId;
                var requestReason = string.IsNullOrWhiteSpace(existing?.RequestReason) ? reason : existing.RequestReason;
                job = _adapter.PrintWorkspaceTicket(new(id, saleId, copy, requestReason));
            }, () =>
            {
                if (job is not null) UpdatePrintStatusText(job.State, job.LastError);
            }, copy ? "Copia enviada al adaptador sin cobrar ni abrir cajón." : "Impresión procesada.");
        }
        finally { _busy = false; }
    }

    private void GuardNumericFromPrefix(object sender, TextCompositionEventArgs e)
    {
        var decision = _scannerGuard.Text(e.Text);
        if (!decision.Handled) return;
        e.Handled = true;
        ReplayManualText(Keyboard.FocusedElement as TextBox, decision.ReplayText);
    }

    private static void ReplayManualText(TextBox? target, string text)
    {
        if (target is null || text.Length == 0 || target.IsReadOnly || !target.IsEnabled) return;
        var start = target.SelectionStart;
        target.SelectedText = text;
        target.CaretIndex = start + text.Length;
    }

    private string Money(decimal value) => PosFormatting.Money(value, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode);

    /// <summary>Ensayo de la ventana real de cobro, sin confirmar una venta ni enviar periféricos.</summary>
    internal IReadOnlyList<string> RunProductionSmoke()
    {
        var checks = new List<string>();
        Opacity = 0; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000; Top = -10000;
        Show();
        try
        {
            Check(_statusBanner.Parent == _checkoutPanel && !_postSalePanel.Children.Contains(_statusBanner), "Cobro abre sin compartir un control entre dos padres WPF");
            _confirmButton.Focus();
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            RaiseEvent(key);
            Check(key.Handled && _confirmed is null, "Enter con foco en Confirmar cobro no confirma ni inicia un envío");
            if (_scannerGuard.IsEnabled)
            {
                _cashReceived.Focus(); var before = _cashReceived.Text; var allHandled = true;
                foreach (var character in _scannerPrefs.Prefix + "0001234567890")
                {
                    var text = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, this, character.ToString())) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
                    RaiseEvent(text); allHandled &= text.Handled;
                }
                var suffix = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, Key.Tab) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                RaiseEvent(suffix);
                Check(allHandled && suffix.Handled && _cashReceived.Text == before, "Prefijo HID multicaracter protege el importe y consume la trama hasta Tab sin cambiar foco ni confirmar");
                var manual = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, this, "5")) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
                RaiseEvent(manual);
                Check(!manual.Handled, "Después del escaneo se puede escribir un importe normalmente sin desmarcar un modo lector");
            }
            _busy = true; Close();
            Check(IsVisible, "Cobro impide cerrar la ventana mientras se espera la respuesta de confirmación");
            _busy = false;
            SetUncertainState();
            Check(!_confirmButton.IsEnabled && !_cashReceived.IsEnabled && !_cashPanel.IsEnabled && _retryUncertainButton.Visibility == Visibility.Visible,
                "Cobro incierto protege importes y ofrece consulta o reintento de la solicitud original");
        }
        finally { _busy = false; Close(); }
        return checks;
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks.Add(message); }
    }

    private void ShowBanner(string message, bool error)
    {
        _statusBanner.Text = message;
        _statusBanner.Foreground = error ? ColorBrush(185, 28, 28) : ColorBrush(17, 94, 89);
        _statusBanner.Visibility = Visibility.Visible;
    }

    private void HideBanner() => _statusBanner.Visibility = Visibility.Collapsed;

    private static void AddTotalRow(Panel panel, string label, string value)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var right = new TextBlock { Text = value, FontWeight = FontWeights.SemiBold, Foreground = InkBrush() };
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(new TextBlock { Text = label, Foreground = MutedBrush() });
        panel.Children.Add(dock);
    }

    private static Border CardBorder() => new()
    {
        Background = Brushes.White,
        BorderBrush = ColorBrush(226, 232, 240),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(18)
    };

    private static Button SecondaryBtn(string text, Action onClick)
    {
        var btn = new Button { Content = text };
        if (System.Windows.Application.Current?.TryFindResource("Secondary") is Style style) btn.Style = style;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static TextBlock FieldLabel(string text) => new() { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = MutedBrush(), Margin = new Thickness(0, 6, 0, 3) };
    private static SolidColorBrush InkBrush() => new(Color.FromRgb(24, 48, 68));
    private static SolidColorBrush MutedBrush() => new(Color.FromRgb(100, 117, 139));
    private static SolidColorBrush AccentBrush() => new(Color.FromRgb(8, 126, 134));
    private static SolidColorBrush ColorBrush(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));

    private sealed record TenderOption(TenderKind Kind, string Label);
    private sealed record MixedPaymentRow(TenderKind Kind, decimal Applied, decimal Received, string Reference, Guid? BalanceId);
}
