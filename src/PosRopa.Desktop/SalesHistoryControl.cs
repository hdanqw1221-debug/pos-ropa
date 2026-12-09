using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Historial de ventas confirmadas, reimpresión de copias, devoluciones históricas y cambios de talla o color.</summary>
public sealed class SalesHistoryControl : UserControl
{
    private readonly IOperationsUiAdapter _adapter;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly Action<string> _navigate;

    private UiOperationsSnapshot? _snapshot;
    private IReadOnlyList<SaleRecord> _sales = [];
    private IReadOnlyList<ReturnRecord> _returns = [];
    private SaleRecord? _selected;
    private string _sessionKey = "";
    private PendingHistoryWrite? _pendingWrite;
    private bool _writing;
    private readonly Button _retryWriteBtn = SecondaryBtn("Resolver operación pendiente", null);

    private readonly TextBox _searchBox = new() { MinWidth = 220, MaxLength = 80 };
    private readonly DatePicker _fromDate = new() { SelectedDate = DateTime.Today.AddDays(-30) };
    private readonly DatePicker _toDate = new() { SelectedDate = DateTime.Today };
    private readonly DataGrid _salesGrid = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false };
    private readonly DataGrid _returnsGrid = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, MaxHeight = 160 };

    private readonly TextBlock _detailTitle = new() { FontSize = 18, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _detailMeta = new() { TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), FontSize = 12, Margin = new Thickness(0, 6, 0, 10) };
    private readonly TextBlock _detailSummary = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, 8, 0, 12) };
    private readonly DataGrid _detailLinesGrid = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, MaxHeight = 200 };
    private readonly Button _reprintBtn = SecondaryBtn("Reimprimir copia", null);
    private readonly Button _returnBtn = PrimaryBtn("Devolución", null);
    private readonly Button _exchangeBtn = SecondaryBtn("Cambiar prenda / talla", null);

    public SalesHistoryControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run, Action<string> navigate)
    {
        _adapter = adapter;
        _run = run;
        _navigate = navigate;
        Background = ColorBrush(245, 247, 251);
        Foreground = InkBrush();

        var root = new DockPanel();
        var topBar = BuildTopBar();
        DockPanel.SetDock(topBar, Dock.Top);
        root.Children.Add(topBar);

        var split = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = BuildListsColumn();
        var right = BuildDetailColumn();
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 2);
        split.Children.Add(left);
        split.Children.Add(right);
        root.Children.Add(split);
        Content = root;

        _salesGrid.SelectionChanged += (_, _) =>
        {
            ShowSaleDetail((_salesGrid.SelectedItem as SaleRow)?.Sale);
        };
    }

    private Border BuildTopBar()
    {
        var bar = new Border { Background = Brushes.White, BorderBrush = ColorBrush(226, 232, 240), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10) };
        var stack = new StackPanel();
        var row = new DockPanel();
        var navBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var toSales = PrimaryBtn("Ir a Ventas", () => _navigate("sales"));
        toSales.Margin = new Thickness(0, 0, 8, 0);
        var refresh = SecondaryBtn("Actualizar", async () => await _run(() => { }, Refresh, "Historial de ventas actualizado."));
        navBtns.Children.Add(toSales); navBtns.Children.Add(refresh);
        _retryWriteBtn.Visibility = Visibility.Collapsed;
        _retryWriteBtn.Click += async (_, _) => await RetryHistoryWriteAsync();
        navBtns.Children.Add(_retryWriteBtn);
        DockPanel.SetDock(navBtns, Dock.Right);
        row.Children.Add(navBtns);

        var filters = new WrapPanel();
        _searchBox.TextChanged += (_, _) => RenderSalesGrid();
        _fromDate.SelectedDateChanged += (_, _) => RenderSalesGrid();
        _toDate.SelectedDateChanged += (_, _) => RenderSalesGrid();
        filters.Children.Add(Field("Buscar ticket, SKU o cliente", _searchBox));
        filters.Children.Add(Field("Desde", _fromDate));
        filters.Children.Add(Field("Hasta", _toDate));
        row.Children.Add(filters);
        stack.Children.Add(row);

        stack.Children.Add(new TextBlock
        {
            Text = "Borradores pendientes en Ventas se vacían sin afectar inventario ni caja. Toda venta confirmada es inmutable y sus reversiones se trazan mediante Devolución o Cambio.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Foreground = MutedBrush(),
            Margin = new Thickness(0, 8, 0, 0)
        });
        bar.Child = stack;
        return bar;
    }

    private Border BuildListsColumn()
    {
        var card = CardBorder();
        var dock = new DockPanel();

        var returnsSection = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        returnsSection.Children.Add(new TextBlock { Text = "Devoluciones y cambios trazados", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        AddColumns(_returnsGrid, ("Documento", "Number"), ("Ticket", "SaleNumber"), ("Fecha", "Date"), ("Medio", "Method"), ("Total", "Total"), ("Motivo", "Reason"));
        returnsSection.Children.Add(_returnsGrid);
        DockPanel.SetDock(returnsSection, Dock.Bottom);
        dock.Children.Add(returnsSection);

        AddColumns(_salesGrid, ("Ticket", "Number"), ("Fecha", "Date"), ("Cajero", "Cashier"), ("Prendas", "Units"), ("Total", "Total"), ("Observación", "Note"));
        dock.Children.Add(_salesGrid);
        card.Child = dock;
        return card;
    }

    private Border BuildDetailColumn()
    {
        var card = CardBorder();
        var dock = new DockPanel();

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        _reprintBtn.Margin = new Thickness(0, 0, 8, 8);
        _returnBtn.Margin = new Thickness(0, 0, 8, 8);
        _exchangeBtn.Margin = new Thickness(0, 0, 0, 8);
        _reprintBtn.Click += async (_, _) => await ReprintSelectedAsync();
        _returnBtn.Click += async (_, _) => await OpenReturnDialogAsync();
        _exchangeBtn.Click += async (_, _) => await OpenExchangeDialogAsync();
        actions.Children.Add(_reprintBtn);
        actions.Children.Add(_returnBtn);
        actions.Children.Add(_exchangeBtn);
        DockPanel.SetDock(actions, Dock.Bottom);
        dock.Children.Add(actions);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var content = new StackPanel();
        content.Children.Add(_detailTitle);
        content.Children.Add(_detailMeta);
        AddColumns(_detailLinesGrid, ("SKU", "Sku"), ("Prenda", "Description"), ("Vend.", "Qty"), ("Dev.", "ReturnedQty"), ("Precio", "Price"), ("Desc.", "Discount"), ("Total", "Total"));
        content.Children.Add(_detailLinesGrid);
        content.Children.Add(_detailSummary);
        scroll.Content = content;
        dock.Children.Add(scroll);
        card.Child = dock;
        return card;
    }

    public void Refresh()
    {
        _snapshot = _adapter.GetSnapshot();
        IsEnabled = _snapshot.Permissions.Sell;
        if (_sessionKey != _snapshot.SessionKey || !_snapshot.Permissions.Sell)
        {
            _sessionKey = _snapshot.SessionKey;
            _pendingWrite = null; _retryWriteBtn.Visibility = Visibility.Collapsed;
            _sales = []; _returns = []; _selected = null;
            _salesGrid.ItemsSource = null; _returnsGrid.ItemsSource = null;
            _searchBox.Clear();
            ShowSaleDetail(null);
        }
        if (!_snapshot.Permissions.Sell) return;

        _sales = _adapter.GetSaleRecords();
        _returns = _adapter.GetReturnRecords();
        RenderSalesGrid();
        RenderReturnsGrid();
    }

    private void RenderSalesGrid()
    {
        if (_snapshot is null) return;
        var q = _searchBox.Text.Trim();
        var from = _fromDate.SelectedDate is DateTime d1 ? DateOnly.FromDateTime(d1) : DateOnly.MinValue;
        var to = _toDate.SelectedDate is DateTime d2 ? DateOnly.FromDateTime(d2) : DateOnly.MaxValue;
        var custNames = _snapshot.Customers.ToDictionary(c => c.Id, c => c.Name);

        var rows = _sales.Where(s =>
            s.BusinessDate >= from && s.BusinessDate <= to &&
            (q.Length == 0 ||
             s.Number.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             s.CashierName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             s.Lines.Any(l => l.Sku.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Description.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
             (s.CustomerId is Guid cid && custNames.GetValueOrDefault(cid, "").Contains(q, StringComparison.OrdinalIgnoreCase))))
            .Select(s => new SaleRow(
                s.Id,
                s.Number,
                PosFormatting.LocalTime(s.OccurredUtc, _snapshot.TimeZoneId, "dd/MM/yyyy HH:mm"),
                string.IsNullOrWhiteSpace(s.CashierName) ? "Cajero" : s.CashierName,
                s.Lines.Sum(l => l.Quantity),
                MoneyMinor(s.TotalMinor),
                s.DiscountApproval is { } app ? $"Desc. aut.: {app.ApproverName}" : (s.ExchangeId is not null ? "Cambio enlazado" : "Confirmada"),
                s))
            .ToArray();
        var selectedId = _selected?.Id;
        _salesGrid.ItemsSource = rows;
        _salesGrid.SelectedItem = rows.FirstOrDefault(row => row.Id == selectedId) ?? rows.FirstOrDefault();
        ShowSaleDetail((_salesGrid.SelectedItem as SaleRow)?.Sale);
    }

    private void RenderReturnsGrid()
    {
        if (_snapshot is null) return;
        var saleNums = _sales.ToDictionary(s => s.Id, s => s.Number);
        _returnsGrid.ItemsSource = _returns.Select(r => new ReturnRow(
            r.Number,
            saleNums.GetValueOrDefault(r.SaleId, r.SaleId.ToString("N")[..8]),
            PosFormatting.LocalTime(r.OccurredUtc, _snapshot.TimeZoneId, "dd/MM/yyyy HH:mm"),
            PosFormatting.TenderLabel(r.RefundKind),
            MoneyMinor(r.TotalMinor),
            r.Reason)).ToArray();
    }

    private void ShowSaleDetail(SaleRecord? sale)
    {
        _selected = sale;
        var canReturn = _snapshot?.Permissions.Returns == true && sale is not null;
        _reprintBtn.IsEnabled = sale is not null;
        _returnBtn.IsEnabled = canReturn;
        _exchangeBtn.IsEnabled = canReturn;

        if (sale is null || _snapshot is null)
        {
            _detailTitle.Text = "Selecciona un ticket";
            _detailMeta.Text = "";
            _detailLinesGrid.ItemsSource = null;
            _detailSummary.Text = "";
            return;
        }

        _detailTitle.Text = $"{sale.Number} · {MoneyMinor(sale.TotalMinor)}";
        var custName = sale.CustomerId is Guid cid
            ? _snapshot.Customers.FirstOrDefault(c => c.Id == cid)?.Name ?? "Cliente registrado"
            : "Cliente general";
        _detailMeta.Text = $"Fecha local: {PosFormatting.LocalTime(sale.OccurredUtc, _snapshot.TimeZoneId)} · Cajero: {sale.CashierName} · Sucursal: {sale.BranchName} / {sale.RegisterName} · Cliente: {custName}";

        var priorReturned = _returns.Where(r => r.SaleId == sale.Id).SelectMany(r => r.Lines)
            .GroupBy(l => l.SaleLineId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        _detailLinesGrid.ItemsSource = sale.Lines.Select(line => new DetailLineRow(
            line.Sku,
            line.Description,
            line.Quantity,
            priorReturned.GetValueOrDefault(line.Id, 0),
            MoneyMinor(line.UnitPriceMinor),
            MoneyMinor(line.DiscountMinor),
            MoneyMinor(line.TotalMinor))).ToArray();

        var paymentsText = string.Join("\n", sale.Payments.Select(p =>
            $"· {PosFormatting.TenderLabel(p.Kind)}: Aplicado {MoneyMinor(p.AppliedMinor)}" +
            (p.ChangeMinor > 0 ? $" · Cambio {MoneyMinor(p.ChangeMinor)}" : "") +
            (string.IsNullOrWhiteSpace(p.Reference) ? "" : $" · Ref: {p.Reference}")));
        var discountText = sale.DiscountApproval is { } app
            ? $"\nDescuento autorizado por {app.ApproverName} — Motivo: {app.Reason}"
            : "";
        _detailSummary.Text = $"Neto: {MoneyMinor(sale.NetMinor)} · Impuesto: {MoneyMinor(sale.TaxMinor)} · Descuento: {MoneyMinor(sale.DiscountMinor)}\nPagos:\n{paymentsText}{discountText}";
    }

    private async Task ReprintSelectedAsync()
    {
        if (_selected is null) return;
        var reason = UiDialogs.PromptReason(Window.GetWindow(this), "Reimprimir copia de ticket", "Motivo de copia (no vuelve a cobrar ni abre el cajón):", "Copia solicitada en mostrador");
        if (reason is null) return;
        var saleId = _selected.Id;
        await WriteHistoryAsync("copy", new { saleId, reason }, id => _adapter.PrintWorkspaceTicket(new(id, saleId, true, reason)),
            "Copia de ticket enviada sin cobrar ni pulsar cajón.");
    }

    private async Task OpenReturnDialogAsync()
    {
        if (_selected is null || _snapshot is null) return;
        var full = _adapter.GetSaleRecord(_selected.Id);
        var priorReturned = _returns.Where(r => r.SaleId == full.Id).SelectMany(r => r.Lines)
            .GroupBy(l => l.SaleLineId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        var remaining = full.Lines.Select(l => new ReturnLineVm(l, l.Quantity - priorReturned.GetValueOrDefault(l.Id, 0))).Where(x => x.Max > 0).ToList();
        if (remaining.Count == 0)
        {
            UiDialogs.Confirm(Window.GetWindow(this), "Sin unidades pendientes", "Todas las unidades de este ticket ya fueron devueltas.", "Entendido", "Cerrar");
            return;
        }

        var dialog = new Window
        {
            Title = $"Devolución · {full.Number}",
            Owner = Window.GetWindow(this),
            Width = 620,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 680,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Brushes.White
        };
        var stack = new StackPanel { Margin = new Thickness(22) };
        stack.Children.Add(new TextBlock { Text = $"Devolver prendas de {full.Number}", FontSize = 18, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(new TextBlock { Text = "Los importes reembolsados respetan precios, descuentos e impuestos históricos del ticket original.", Foreground = MutedBrush(), FontSize = 12, Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap });

        var qtyBoxes = new Dictionary<Guid, TextBox>();
        var condBoxes = new Dictionary<Guid, ComboBox>();
        foreach (var vm in remaining)
        {
            var row = new Border { BorderBrush = ColorBrush(226, 232, 240), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8) };
            var dock = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            var qty = new TextBox { Text = vm.Max.ToString(CultureInfo.InvariantCulture), Width = 60, Margin = new Thickness(0, 0, 8, 0) };
            var cond = new ComboBox { DisplayMemberPath = "Label", SelectedValuePath = "Condition", Width = 130, ItemsSource = new[] { new ConditionOpt(StockDisposition.Salable, "Vendible"), new ConditionOpt(StockDisposition.Damaged, "Dañado"), new ConditionOpt(StockDisposition.Review, "En revisión") }, SelectedIndex = 0 };
            qtyBoxes[vm.Line.Id] = qty; condBoxes[vm.Line.Id] = cond;
            right.Children.Add(qty); right.Children.Add(cond);
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);
            dock.Children.Add(new TextBlock { Text = $"{vm.Line.Sku} · {vm.Line.Description} (Pend.: {vm.Max} · Total hist.: {MoneyMinor(vm.Line.TotalMinor)})", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            row.Child = dock;
            stack.Children.Add(row);
        }

        var methodCombo = new ComboBox { DisplayMemberPath = "Label", SelectedValuePath = "Kind", ItemsSource = new[] { new TenderOpt(TenderKind.StoreCredit, "Saldo a favor"), new TenderOpt(TenderKind.Cash, "Efectivo"), new TenderOpt(TenderKind.ManualCard, "Tarjeta (comprobante)"), new TenderOpt(TenderKind.Transfer, "Transferencia") }, SelectedIndex = 0 };
        var refBox = new TextBox { MaxLength = 80 };
        var reasonBox = new TextBox { MaxLength = 200 };
        stack.Children.Add(Field("Medio de reembolso", methodCombo));
        stack.Children.Add(Field("Referencia externa (si es tarjeta o transferencia)", refBox));
        stack.Children.Add(Field("Motivo obligatorio de devolución", reasonBox));
        var err = new TextBlock { Foreground = ColorBrush(185, 28, 28), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        stack.Children.Add(err);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = SecondaryBtn("Cancelar", () => dialog.DialogResult = false); cancel.Margin = new Thickness(0, 0, 8, 0);
        ReturnInput[]? inputs = null; TenderKind chosenKind = TenderKind.StoreCredit; string chosenReason = ""; string chosenRef = "";
        var okBtn = PrimaryBtn("Confirmar devolución", () =>
        {
            try
            {
                var list = new List<ReturnInput>();
                foreach (var vm in remaining)
                {
                    if (!int.TryParse(qtyBoxes[vm.Line.Id].Text.Trim(), out var q) || q < 0 || q > vm.Max)
                        throw new PosException("return_quantity", $"Cantidad inválida para {vm.Line.Sku} (máx {vm.Max}).");
                    if (q > 0) list.Add(new(vm.Line.Id, q, (StockDisposition)condBoxes[vm.Line.Id].SelectedValue));
                }
                if (list.Count == 0) throw new PosException("return_lines", "Indica al menos una unidad por devolver.");
                chosenKind = (TenderKind)methodCombo.SelectedValue;
                chosenReason = reasonBox.Text.Trim();
                chosenRef = refBox.Text.Trim();
                if (chosenReason.Length == 0) throw new PosException("validation", "Ingresa el motivo de devolución.");
                if (chosenKind is TenderKind.ManualCard or TenderKind.Transfer && chosenRef.Length == 0)
                    throw new PosException("refund_reference", "Registra la referencia de comprobante para tarjeta o transferencia.");
                inputs = list.ToArray();
                dialog.DialogResult = true;
            }
            catch (PosException ex) { err.Text = ex.Message; err.Visibility = Visibility.Visible; }
        });
        btns.Children.Add(cancel); btns.Children.Add(okBtn);
        stack.Children.Add(btns);
        dialog.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
        if (dialog.ShowDialog() == true && inputs is not null)
        {
            await WriteHistoryAsync("return", new { saleId = full.Id, inputs, chosenKind, chosenReason, chosenRef },
                id => _adapter.ReturnSaleLines(id, full.Id, inputs, chosenKind, chosenReason, chosenRef), "Devolución confirmada.");
        }
    }

    private async Task OpenExchangeDialogAsync()
    {
        if (_selected is null || _snapshot is null) return;
        var full = _adapter.GetSaleRecord(_selected.Id);
        var priorReturned = _returns.Where(r => r.SaleId == full.Id).SelectMany(r => r.Lines)
            .GroupBy(l => l.SaleLineId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        var firstReturnable = full.Lines.FirstOrDefault(l => l.Quantity - priorReturned.GetValueOrDefault(l.Id, 0) > 0);
        if (firstReturnable is null)
        {
            UiDialogs.Confirm(Window.GetWindow(this), "Sin unidades pendientes", "Todas las unidades de este ticket ya fueron devueltas.", "Entendido", "Cerrar");
            return;
        }

        var dispatchLoc = _snapshot.DispatchLocationId ?? full.LocationId;
        var catalog = _adapter.GetCatalogItems().Where(c => c.Active).ToArray();
        var stockByVar = _snapshot.Inventory.Where(i => i.LocationId == dispatchLoc).ToDictionary(i => i.VariantId, i => i.Available);

        var dialog = new Window
        {
            Title = $"Cambio · {full.Number}",
            Owner = Window.GetWindow(this),
            Width = 640,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 700,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Brushes.White
        };
        var stack = new StackPanel { Margin = new Thickness(22) };
        stack.Children.Add(new TextBlock { Text = $"Cambio de prenda / talla — {full.Number}", FontSize = 18, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(new TextBlock { Text = "Devuelve una línea al inventario y entrega el reemplazo en una sola transacción atómica.", Foreground = MutedBrush(), FontSize = 12, Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap });

        var returnableLines = full.Lines.Where(l => l.Quantity - priorReturned.GetValueOrDefault(l.Id, 0) > 0)
            .Select(l => new LineOpt(l.Id, $"{l.Sku} · {l.Description} (Pend: {l.Quantity - priorReturned.GetValueOrDefault(l.Id, 0)})")).ToArray();
        var retLineCombo = new ComboBox { ItemsSource = returnableLines, DisplayMemberPath = "Label", SelectedValuePath = "Id", SelectedIndex = 0 };
        var retQtyBox = new TextBox { Text = "1" };
        var condCombo = new ComboBox { DisplayMemberPath = "Label", SelectedValuePath = "Condition", ItemsSource = new[] { new ConditionOpt(StockDisposition.Salable, "Vendible"), new ConditionOpt(StockDisposition.Damaged, "Dañado"), new ConditionOpt(StockDisposition.Review, "En revisión") }, SelectedIndex = 0 };

        var repCombo = new ComboBox
        {
            DisplayMemberPath = "Label",
            SelectedValuePath = "Id",
            ItemsSource = catalog.Select(c => new LineOpt(c.VariantId, $"{c.Sku} · {c.Name} ({c.Size} · {c.Color}) · {Money(c.Price)} · Disp: {stockByVar.GetValueOrDefault(c.VariantId, 0)}")).ToArray(),
            SelectedIndex = 0
        };
        var repQtyBox = new TextBox { Text = "1" };
        var estimateText = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = AccentBrush(), Margin = new Thickness(0, 10, 0, 10), TextWrapping = TextWrapping.Wrap };
        var tenderCombo = new ComboBox { DisplayMemberPath = "Label", SelectedValuePath = "Kind", ItemsSource = new[] { new TenderOpt(TenderKind.Cash, "Efectivo"), new TenderOpt(TenderKind.ManualCard, "Tarjeta (comprobante)"), new TenderOpt(TenderKind.Transfer, "Transferencia") }, SelectedIndex = 0 };
        var refBox = new TextBox { MaxLength = 80 };
        var reasonBox = new TextBox { Text = "Cambio de talla o prenda", MaxLength = 200 };
        var quoteBtn = SecondaryBtn("Cotizar diferencia de cambio", () =>
        {
            try
            {
                var lineId = (Guid)retLineCombo.SelectedValue;
                var rq = int.Parse(retQtyBox.Text.Trim(), CultureInfo.InvariantCulture);
                var repId = (Guid)repCombo.SelectedValue;
                var nq = int.Parse(repQtyBox.Text.Trim(), CultureInfo.InvariantCulture);
                var est = _adapter.QuoteExchange(full.Id, [new(lineId, rq, (StockDisposition)condCombo.SelectedValue)], dispatchLoc, [new(repId, nq)]);
                estimateText.Text = $"Devuelto: {MoneyMinor(est.ReturnMinor)} · Reemplazo: {MoneyMinor(est.ReplacementMinor)} · Diferencia a cobrar: {MoneyMinor(est.DueMinor)} · Saldo a favor sobrante: {MoneyMinor(est.RemainingCreditMinor)}";
            }
            catch (Exception ex) { estimateText.Text = ex.Message; }
        });

        stack.Children.Add(Field("Prenda que devuelve", retLineCombo));
        stack.Children.Add(Field("Cantidad devuelta", retQtyBox));
        stack.Children.Add(Field("Condición recibida", condCombo));
        stack.Children.Add(Field("Prenda nueva de reemplazo", repCombo));
        stack.Children.Add(Field("Cantidad nueva", repQtyBox));
        stack.Children.Add(quoteBtn);
        stack.Children.Add(estimateText);
        stack.Children.Add(Field("Medio para diferencia a cobrar (si aplica)", tenderCombo));
        stack.Children.Add(Field("Referencia externa (si aplica)", refBox));
        stack.Children.Add(Field("Motivo obligatorio", reasonBox));

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = SecondaryBtn("Cancelar", () => dialog.DialogResult = false); cancel.Margin = new Thickness(0, 0, 8, 0);
        Guid rLine = Guid.Empty, nVar = Guid.Empty; int rQty = 1, nQty = 1; StockDisposition rCond = StockDisposition.Salable; TenderKind dKind = TenderKind.Cash; string rRef = "", rReason = ""; long dueMinor = 0;
        var confirm = PrimaryBtn("Confirmar cambio", () =>
        {
            try
            {
                rLine = (Guid)retLineCombo.SelectedValue;
                rQty = int.Parse(retQtyBox.Text.Trim(), CultureInfo.InvariantCulture);
                rCond = (StockDisposition)condCombo.SelectedValue;
                nVar = (Guid)repCombo.SelectedValue;
                nQty = int.Parse(repQtyBox.Text.Trim(), CultureInfo.InvariantCulture);
                var est = _adapter.QuoteExchange(full.Id, [new(rLine, rQty, rCond)], dispatchLoc, [new(nVar, nQty)]);
                dueMinor = est.DueMinor;
                dKind = (TenderKind)tenderCombo.SelectedValue;
                rRef = refBox.Text.Trim();
                rReason = reasonBox.Text.Trim();
                if (rReason.Length == 0) throw new PosException("validation", "Ingresa el motivo del cambio.");
                if (dueMinor > 0 && dKind is TenderKind.ManualCard or TenderKind.Transfer && rRef.Length == 0)
                    throw new PosException("payment_reference", "Registra el comprobante de la diferencia cobrada.");
                dialog.DialogResult = true;
            }
            catch (Exception ex) { estimateText.Text = ex.Message; }
        });
        btns.Children.Add(cancel); btns.Children.Add(confirm);
        stack.Children.Add(btns);
        dialog.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
        if (dialog.ShowDialog() == true)
        {
            TenderInput[] diffPayments = dueMinor > 0 ? [new(dKind, dueMinor, dueMinor, rRef)] : [];
            await WriteHistoryAsync("exchange", new { saleId = full.Id, rLine, rQty, rCond, dispatchLoc, nVar, nQty, diffPayments, rReason },
                id => _adapter.ConfirmExchange(id, full.Id, [new(rLine, rQty, rCond)], dispatchLoc, [new(nVar, nQty)], diffPayments, rReason), "Cambio confirmado de manera atómica.");
        }
    }

    private string MoneyMinor(long minor) => _snapshot is null ? PosFormatting.Money(minor) : PosFormatting.Money(minor, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode);
    private string Money(decimal val) => _snapshot is null ? PosFormatting.Money(val) : PosFormatting.Money(val, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode);
    private static Border CardBorder() => new() { Background = Brushes.White, BorderBrush = ColorBrush(226, 232, 240), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14) };
    private static FrameworkElement Field(string label, FrameworkElement control)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 12, 6) };
        p.Children.Add(new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = MutedBrush(), Margin = new Thickness(0, 0, 0, 4) });
        p.Children.Add(control);
        return p;
    }
    private Task WriteHistoryAsync(string kind, object payload, Action<Guid> action, string message)
    {
        if (_writing) return Task.CompletedTask;
        var fingerprint = kind + "/" + System.Text.Json.JsonSerializer.Serialize(payload);
        if (_pendingWrite is { } previous && previous.Fingerprint != fingerprint && _adapter.HasUncertainOperation(previous.Id))
            return _run(() => throw new PosException("operation_pending", "Resuelve primero la operación pendiente con su botón. Se conservan la solicitud y el identificador originales."), null, null);
        if (_pendingWrite?.Fingerprint != fingerprint) _pendingWrite = new(Guid.NewGuid(), fingerprint, action, message);
        return RetryHistoryWriteAsync();
    }

    private async Task RetryHistoryWriteAsync()
    {
        if (_writing || _pendingWrite is not { } pending) return;
        _writing = true; var confirmed = false;
        try
        {
            await _run(() => { pending.Action(pending.Id); confirmed = true; }, null, pending.Message);
            if (confirmed) { _pendingWrite = null; _retryWriteBtn.Visibility = Visibility.Collapsed; Refresh(); }
            else _retryWriteBtn.Visibility = Visibility.Visible;
        }
        finally { _writing = false; }
    }

    private sealed record PendingHistoryWrite(Guid Id, string Fingerprint, Action<Guid> Action, string Message);

    /// <summary>Verifica que los filtros no dejen acciones sobre un ticket que ya no aparece.</summary>
    internal IReadOnlyList<string> RunProductionSmoke()
    {
        Refresh();
        if (_sales.Count == 0) throw new InvalidOperationException("El ensayo de historial requiere un ticket ficticio.");
        _searchBox.Text = "sin-coincidencias-" + Guid.NewGuid().ToString("N");
        if (_selected is not null || _salesGrid.Items.Count != 0 || _reprintBtn.IsEnabled || _returnBtn.IsEnabled || _exchangeBtn.IsEnabled)
            throw new InvalidOperationException("El filtro dejó acciones sobre un ticket que no aparece.");
        _searchBox.Clear();
        if (_salesGrid.Items.Count == 0 || _selected is null || !_reprintBtn.IsEnabled) throw new InvalidOperationException("El historial no restablece selección visible al retirar el filtro.");
        return ["Historial sin coincidencias limpia el detalle y deshabilita devolución, cambio y copia", "Historial restablece una selección visible y autorizada al retirar el filtro"];
    }

    private static void AddColumns(DataGrid grid, params (string Header, string Path)[] cols)
    {
        for (var i = 0; i < cols.Length; i++)
        {
            var (h, p) = cols[i];
            var stretch = h is "Prenda" or "Motivo" or "Observación" or "Cajero";
            grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(p), Width = stretch ? new DataGridLength(1, DataGridLengthUnitType.Star) : DataGridLength.Auto, MinWidth = 65 });
        }
    }
    private static Button PrimaryBtn(string text, Action? onClick) { var b = new Button { Content = text }; if (onClick is not null) b.Click += (_, _) => onClick(); return b; }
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

    private sealed record SaleRow(Guid Id, string Number, string Date, string Cashier, int Units, string Total, string Note, SaleRecord Sale);
    private sealed record ReturnRow(string Number, string SaleNumber, string Date, string Method, string Total, string Reason);
    private sealed record DetailLineRow(string Sku, string Description, int Qty, int ReturnedQty, string Price, string Discount, string Total);
    private sealed record ReturnLineVm(SaleLine Line, int Max);
    private sealed record ConditionOpt(StockDisposition Condition, string Label);
    private sealed record TenderOpt(TenderKind Kind, string Label);
    private sealed record LineOpt(Guid Id, string Label);
}
