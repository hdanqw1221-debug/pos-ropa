using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Módulo dedicado de Caja y arqueo: apertura, ingresos/retiros, movimientos, conteo ciego por denominación, cierre e historial.</summary>
public sealed class CashRegisterControl : UserControl
{
    private readonly IOperationsUiAdapter _adapter;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly Action<string> _navigate;
    private readonly ShiftApprovalControl _approvalControl;

    private UiOperationsSnapshot? _snapshot;
    private IReadOnlyList<ShiftView> _shifts = [];
    private string _sessionKey = "";
    private ShiftView? _openShift;
    private PendingCashWrite? _pendingWrite;
    private bool _writing;
    private int _entriesRevision;
    private readonly Button _retryWriteBtn = SecondaryBtn("Resolver operación pendiente", null);

    private readonly TabControl _tabs = new();
    private readonly TabItem _approvalTab;
    private readonly TextBlock _headerInfo = new() { FontSize = 12, Foreground = MutedBrush(), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _drawerBtn = SecondaryBtn("Abrir cajón manual", null);

    // Tab 1: Turno actual
    private readonly StackPanel _noShiftPanel = new();
    private readonly StackPanel _activeShiftPanel = new();
    private readonly TextBox _openingFundInput = new() { Text = "0", MinWidth = 160, MaxLength = 20 };
    private readonly TextBlock _cardExpectedVal = CardValue("--");
    private readonly TextBlock _cardExpectedSub = CardSub("");
    private readonly TextBlock _cardCountVal = CardValue("Pendiente de conteo");
    private readonly TextBlock _cardCountSub = CardSub("");
    private readonly TextBlock _cardDiffVal = CardValue("Pendiente de conteo");
    private readonly TextBlock _cardDiffSub = CardSub("");
    private readonly TextBlock _cardElecVal = CardValue("$ 0");
    private readonly TextBlock _cardElecSub = CardSub("");

    private readonly ComboBox _moveType = new() { MinWidth = 150 };
    private readonly TextBox _moveAmount = new() { MinWidth = 130, MaxLength = 20 };
    private readonly TextBox _moveReason = new() { MinWidth = 220, MaxLength = 200 };

    private readonly CheckBox _revealTotalsCheck = new() { Content = "Confirmar revisión de esperado y diferencia antes de cerrar", Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _closePreviewText = new() { TextWrapping = TextWrapping.Wrap, Foreground = InkBrush(), Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBox _closeReason = new() { MaxLength = 200, MinWidth = 240 };
    private readonly Button _closeShiftBtn = PrimaryBtn("Cerrar turno con último arqueo", null);

    // Tab 2: Movimientos
    private readonly ComboBox _entriesShiftCombo = new() { DisplayMemberPath = "Label", SelectedValuePath = "Id", MinWidth = 260 };
    private readonly ComboBox _entriesTenderFilter = new() { MinWidth = 150 };
    private readonly DataGrid _entriesGrid = BuildGrid();

    // Tab 3: Conteo por denominación
    private readonly ObservableCollection<DenominationRow> _denomRows = [];
    private readonly DataGrid _denomGrid = new() { CanUserAddRows = false, CanUserDeleteRows = false, AutoGenerateColumns = false, MinHeight = 240, MaxHeight = 360 };
    private readonly TextBlock _denomTotalText = new() { FontSize = 18, FontWeight = FontWeights.Bold, Foreground = AccentBrush(), Margin = new Thickness(0, 10, 0, 10) };
    private readonly TextBox _denomReason = new() { MaxLength = 200, MinWidth = 240 };

    // Tab 4: Historial y comprobantes
    private readonly ComboBox _historyFilter = new() { MinWidth = 150 };
    private readonly DataGrid _historyGrid = BuildGrid();
    private readonly TextBox _closureCopyReason = new() { MaxLength = 200, MinWidth = 220 };

    public CashRegisterControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run, Action<string> navigate)
    {
        _adapter = adapter;
        _run = run;
        _navigate = navigate;
        _approvalControl = new ShiftApprovalControl(adapter, run);

        Background = ColorBrush(245, 247, 251);
        Foreground = InkBrush();

        var root = new DockPanel();
        var topBar = BuildTopBar();
        DockPanel.SetDock(topBar, Dock.Top);
        root.Children.Add(topBar);

        _tabs.Margin = new Thickness(0, 12, 0, 0);
        _tabs.Items.Add(new TabItem { Header = "Turno actual y cierre", Content = WrapScroll(BuildCurrentShiftTab()) });
        _tabs.Items.Add(new TabItem { Header = "Movimientos (CashEntry)", Content = BuildMovementsTab() });
        _tabs.Items.Add(new TabItem { Header = "Conteo por denominación", Content = WrapScroll(BuildDenominationTab()) });
        _tabs.Items.Add(new TabItem { Header = "Historial de turnos", Content = BuildHistoryTab() });
        _approvalTab = new TabItem { Header = "Autorizaciones de cierre", Content = _approvalControl };
        _tabs.Items.Add(_approvalTab);
        root.Children.Add(_tabs);

        Content = root;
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
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var goSales = PrimaryBtn("Ir a Ventas", () => _navigate("sales"));
        goSales.Margin = new Thickness(0, 0, 8, 0);
        var refreshBtn = SecondaryBtn("Actualizar · F5", async () => await _run(() => { }, Refresh, "Caja actualizada."));
        refreshBtn.Margin = new Thickness(0, 0, 8, 0);
        _drawerBtn.Click += async (_, _) => await OpenDrawerAsync();
        _retryWriteBtn.Visibility = Visibility.Collapsed;
        _retryWriteBtn.Click += async (_, _) => await RetryCashWriteAsync();
        actions.Children.Add(goSales);
        actions.Children.Add(refreshBtn);
        actions.Children.Add(_drawerBtn);
        actions.Children.Add(_retryWriteBtn);
        DockPanel.SetDock(actions, Dock.Right);
        dock.Children.Add(actions);
        dock.Children.Add(_headerInfo);
        bar.Child = dock;
        return bar;
    }

    private UIElement BuildCurrentShiftTab()
    {
        var container = new StackPanel { Margin = new Thickness(12) };

        // Apertura cuando está cerrada
        var openCard = CardBorder();
        var openStack = new StackPanel();
        openStack.Children.Add(new TextBlock { Text = "Caja cerrada", FontSize = 20, FontWeight = FontWeights.SemiBold });
        openStack.Children.Add(new TextBlock { Text = "Abre un turno registrando el fondo inicial en efectivo para comenzar a vender o registrar movimientos.", TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), Margin = new Thickness(0, 6, 0, 14) });
        openStack.Children.Add(new TextBlock { Text = "Fondo inicial en efectivo", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var openRow = new StackPanel { Orientation = Orientation.Horizontal };
        _openingFundInput.Margin = new Thickness(0, 0, 10, 0);
        openRow.Children.Add(_openingFundInput);
        openRow.Children.Add(PrimaryBtn("Abrir turno", async () => await OpenShiftAsync()));
        openStack.Children.Add(openRow);
        openCard.Child = openStack;
        _noShiftPanel.Children.Add(openCard);

        // Turno activo
        var cardsGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        for (var i = 0; i < 4; i++)
        {
            cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (i < 3) cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        }
        void AddCard(int col, string title, TextBlock val, TextBlock sub)
        {
            var c = CardBorder();
            var s = new StackPanel();
            s.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 10, FontWeight = FontWeights.Bold, Foreground = MutedBrush() });
            s.Children.Add(val);
            s.Children.Add(sub);
            c.Child = s;
            Grid.SetColumn(c, col);
            cardsGrid.Children.Add(c);
        }
        AddCard(0, "Efectivo esperado", _cardExpectedVal, _cardExpectedSub);
        AddCard(2, "Último conteo", _cardCountVal, _cardCountSub);
        AddCard(4, "Diferencia efectivo", _cardDiffVal, _cardDiffSub);
        AddCard(6, "Medios electrónicos", _cardElecVal, _cardElecSub);
        _activeShiftPanel.Children.Add(cardsGrid);

        // Ingresos y retiros
        var moveCard = CardBorder();
        moveCard.Margin = new Thickness(0, 0, 0, 14);
        var moveStack = new StackPanel();
        moveStack.Children.Add(new TextBlock { Text = "Ingresos y retiros de efectivo", FontSize = 16, FontWeight = FontWeights.SemiBold });
        moveStack.Children.Add(new TextBlock { Text = "Registra entradas de cambio o retiros / gastos con motivo obligatorio y confirmación previa.", Foreground = MutedBrush(), FontSize = 12, Margin = new Thickness(0, 4, 0, 10) });
        _moveType.ItemsSource = new[] { "Ingreso (+)", "Retiro (-)" };
        _moveType.SelectedIndex = 0;
        var moveWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Bottom };
        moveWrap.Children.Add(Field("Tipo", _moveType));
        moveWrap.Children.Add(Field("Importe", _moveAmount));
        moveWrap.Children.Add(Field("Motivo obligatorio", _moveReason));
        var moveBtn = PrimaryBtn("Registrar movimiento", async () => await MoveCashAsync());
        moveBtn.Margin = new Thickness(0, 20, 0, 4);
        moveWrap.Children.Add(moveBtn);
        moveStack.Children.Add(moveWrap);
        moveCard.Child = moveStack;
        _activeShiftPanel.Children.Add(moveCard);

        // Revisión y cierre
        var closeCard = CardBorder();
        var closeStack = new StackPanel();
        closeStack.Children.Add(new TextBlock { Text = "Revisión y cierre de turno", FontSize = 16, FontWeight = FontWeights.SemiBold });
        closeStack.Children.Add(new TextBlock { Text = "Primero registra tu conteo ciego (total contado, incluso si es cero). Al confirmar revisión verás esperado vs contado para cerrar.", TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), FontSize = 12, Margin = new Thickness(0, 4, 0, 10) });
        _revealTotalsCheck.Checked += (_, _) => UpdateShiftCards();
        _revealTotalsCheck.Unchecked += (_, _) => UpdateShiftCards();
        closeStack.Children.Add(_revealTotalsCheck);
        closeStack.Children.Add(_closePreviewText);
        var closeWrap = new WrapPanel();
        closeWrap.Children.Add(Field("Observación / motivo de diferencia", _closeReason));
        var goDenomBtn = SecondaryBtn("Ir a Conteo por denominación", () => _tabs.SelectedIndex = 2);
        goDenomBtn.Margin = new Thickness(0, 20, 8, 4);
        _closeShiftBtn.Margin = new Thickness(0, 20, 0, 4);
        _closeShiftBtn.Click += async (_, _) => await CloseShiftAsync();
        closeWrap.Children.Add(goDenomBtn);
        closeWrap.Children.Add(_closeShiftBtn);
        closeStack.Children.Add(closeWrap);
        closeCard.Child = closeStack;
        _activeShiftPanel.Children.Add(closeCard);

        container.Children.Add(_noShiftPanel);
        container.Children.Add(_activeShiftPanel);
        return container;
    }

    private UIElement BuildMovementsTab()
    {
        var dock = new DockPanel { Margin = new Thickness(12) };
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        _entriesShiftCombo.SelectionChanged += async (_, _) => await LoadEntriesForSelectedShiftAsync();
        _entriesTenderFilter.ItemsSource = new[] { "Todos", "Efectivo", "Tarjeta (manual)", "Transferencia", "Tarjeta regalo", "Saldo a favor", "Anticipo" };
        _entriesTenderFilter.SelectedIndex = 0;
        _entriesTenderFilter.SelectionChanged += async (_, _) => await LoadEntriesForSelectedShiftAsync();
        top.Children.Add(Field("Turno", _entriesShiftCombo));
        top.Children.Add(Field("Medio", _entriesTenderFilter));
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);

        AddColumns(_entriesGrid,
            ("Hora local", "Time"),
            ("Tipo", "Category"),
            ("Documento", "Document"),
            ("Medio", "Tender"),
            ("Importe", "SignedAmount"),
            ("Operador", "Operator"),
            ("Motivo / Referencia", "Detail"));
        dock.Children.Add(_entriesGrid);
        return dock;
    }

    private UIElement BuildDenominationTab()
    {
        var stack = new StackPanel { Margin = new Thickness(12) };
        stack.Children.Add(new TextBlock { Text = "Conteo ciego por denominación", FontSize = 18, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(new TextBlock { Text = "Ingresa la cantidad física de billetes y monedas. Puedes confirmar un conteo de $ 0 si la caja quedó vacía; es distinto de dejarlo pendiente.", TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), Margin = new Thickness(0, 4, 0, 12) });

        _denomGrid.Columns.Add(new DataGridTextColumn { Header = "Denominación", Binding = new System.Windows.Data.Binding(nameof(DenominationRow.Label)), IsReadOnly = true, Width = 140 });
        var qtyCol = new DataGridTextColumn { Header = "Cantidad física", Binding = new System.Windows.Data.Binding(nameof(DenominationRow.Quantity)) { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }, Width = 130 };
        _denomGrid.Columns.Add(qtyCol);
        _denomGrid.Columns.Add(new DataGridTextColumn { Header = "Subtotal", Binding = new System.Windows.Data.Binding(nameof(DenominationRow.Subtotal)), IsReadOnly = true, Width = 160 });
        _denomGrid.ItemsSource = _denomRows;
        _denomGrid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(RecalculateDenominationTotal);
        _denomGrid.CurrentCellChanged += (_, _) => RecalculateDenominationTotal();
        stack.Children.Add(_denomGrid);

        stack.Children.Add(_denomTotalText);
        var controls = new WrapPanel();
        controls.Children.Add(Field("Nota del arqueo (opcional)", _denomReason));
        var resetZero = SecondaryBtn("Poner todo en 0", () =>
        {
            foreach (var r in _denomRows) r.Quantity = 0;
            _denomGrid.Items.Refresh();
            RecalculateDenominationTotal();
        });
        resetZero.Margin = new Thickness(0, 20, 8, 4);
        var submit = PrimaryBtn("Guardar conteo ciego", async () => await SubmitDenominationCountAsync());
        submit.Margin = new Thickness(0, 20, 0, 4);
        controls.Children.Add(resetZero);
        controls.Children.Add(submit);
        stack.Children.Add(controls);
        return stack;
    }

    private UIElement BuildHistoryTab()
    {
        var dock = new DockPanel { Margin = new Thickness(12) };
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        _historyFilter.ItemsSource = new[] { "Todos", "Abiertos", "Cerrados" };
        _historyFilter.SelectedIndex = 0;
        _historyFilter.SelectionChanged += (_, _) => RenderHistoryGrid();
        top.Children.Add(Field("Estado", _historyFilter));
        top.Children.Add(Field("Motivo para reimprimir copia", _closureCopyReason));
        var origBtn = PrimaryBtn("Imprimir cierre original", async () => await PrintClosureAsync(false));
        origBtn.Margin = new Thickness(0, 20, 8, 4);
        var copyBtn = SecondaryBtn("Reimprimir copia", async () => await PrintClosureAsync(true));
        copyBtn.Margin = new Thickness(0, 20, 0, 4);
        top.Children.Add(origBtn);
        top.Children.Add(copyBtn);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);

        AddColumns(_historyGrid,
            ("Fecha", "BusinessDate"),
            ("Estado", "State"),
            ("Fondo inicial", "Opening"),
            ("Esperado", "Expected"),
            ("Contado", "Counted"),
            ("Diferencia", "Difference"),
            ("Observación", "Reason"));
        dock.Children.Add(_historyGrid);
        return dock;
    }

    /// <summary>Recarga turnos, permisos, movimientos y denominaciones según moneda.</summary>
    public void Refresh()
    {
        _snapshot = _adapter.GetSnapshot();
        var canCash = _snapshot.Permissions.Sell || _snapshot.Permissions.CashClose || _snapshot.Permissions.CashMove;
        IsEnabled = canCash;
        if (!canCash) return;

        if (_sessionKey != _snapshot.SessionKey)
        {
            _sessionKey = _snapshot.SessionKey;
            _pendingWrite = null; _retryWriteBtn.Visibility = Visibility.Collapsed; _entriesRevision++;
            _entriesGrid.ItemsSource = null;
            _revealTotalsCheck.IsChecked = false;
            _moveAmount.Clear();
            _moveReason.Clear();
            _closeReason.Clear();
            _denomReason.Clear();
            RebuildDenominations();
        }
        else if (_denomRows.Count == 0)
        {
            RebuildDenominations();
        }

        _shifts = _adapter.GetShifts();
        Guid.TryParse(_snapshot.SessionKey.Split('/')[0], out var actorId);
        _openShift = _shifts.FirstOrDefault(s => s.Shift.ClosedUtc is null && s.Shift.UserId == actorId);
        _headerInfo.Text = $"{_snapshot.StoreName} · {_snapshot.RegisterName} · {_snapshot.OperatorName} · {_snapshot.ShiftSummary}";
        _drawerBtn.Visibility = _snapshot.Permissions.Peripherals ? Visibility.Visible : Visibility.Collapsed;
        _approvalTab.Visibility = _snapshot.Permissions.CashClose && _snapshot.Permissions.CashMove ? Visibility.Visible : Visibility.Collapsed;
        _approvalControl.Refresh(_snapshot);

        _noShiftPanel.Visibility = _openShift is null ? Visibility.Visible : Visibility.Collapsed;
        _activeShiftPanel.Visibility = _openShift is not null ? Visibility.Visible : Visibility.Collapsed;
        UpdateShiftCards();

        var shiftChoices = _shifts.Select(s => new ShiftChoice(s.Shift.Id,
            $"{s.Shift.BusinessDate:yyyy-MM-dd} · {(s.Shift.ClosedUtc is null ? "Abierto" : "Cerrado")} · Fondo {MoneyMinor(s.Shift.OpeningMinor)}")).ToArray();
        var prevShift = _entriesShiftCombo.SelectedValue as Guid?;
        _entriesShiftCombo.ItemsSource = shiftChoices;
        if (prevShift is Guid id && shiftChoices.Any(c => c.Id == id)) _entriesShiftCombo.SelectedValue = id;
        else if (shiftChoices.Length > 0) _entriesShiftCombo.SelectedIndex = 0;

        RenderHistoryGrid();
        RecalculateDenominationTotal();
        _ = LoadEntriesForSelectedShiftAsync();
    }

    private void RebuildDenominations()
    {
        _denomRows.Clear();
        if (_snapshot is null) return;
        foreach (var val in PosFormatting.CountDenominations(_snapshot.Currency, _snapshot.Scale))
        {
            _denomRows.Add(new DenominationRow
            {
                ValueMinor = CatalogRules.ToMinor(val, _snapshot.Scale, "denominación"),
                Label = PosFormatting.Money(val, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode),
                Currency = _snapshot.Currency,
                Scale = _snapshot.Scale,
                Country = _snapshot.CountryCode,
                Quantity = 0
            });
        }
    }

    private void RecalculateDenominationTotal()
    {
        if (_snapshot is null) return;
        long total = 0;
        foreach (var r in _denomRows)
        {
            if (r.Quantity < 0) r.Quantity = 0;
            total += checked(r.ValueMinor * r.Quantity);
        }
        _denomTotalText.Text = $"Total físico contado: {MoneyMinor(total)}";
    }

    private async void UpdateShiftCards()
    {
        if (_snapshot is null || _openShift is null) return;
        var shiftId = _openShift.Shift.Id;
        var sessionKey = _snapshot.SessionKey;
        var hasCount = _openShift.Counts.Count > 0;
        var reveal = _revealTotalsCheck.IsChecked == true;

        if (!hasCount)
        {
            _cardExpectedVal.Text = "Ciego";
            _cardExpectedSub.Text = "Registra un arqueo antes de revelar";
            _cardCountVal.Text = "Pendiente de conteo";
            _cardCountSub.Text = "Aún sin conteo en este turno";
            _cardDiffVal.Text = "Pendiente de conteo";
            _cardDiffSub.Text = "Sin diferencia calculada";
            _closePreviewText.Text = "Primero registra un conteo en la pestaña 'Conteo por denominación' (incluso si es $ 0).";
            _closeShiftBtn.IsEnabled = false;
        }
        else
        {
            var last = _openShift.Counts[^1];
            _cardCountVal.Text = MoneyMinor(last.CountedMinor);
            _cardCountSub.Text = $"Revisión #{last.Revision ?? 1} · {PosFormatting.LocalTime(last.OccurredUtc, _snapshot.TimeZoneId)}";
            var expected = _openShift.ExpectedMinor ?? 0;
            var diff = _openShift.DifferenceMinor ?? 0;

            if (reveal)
            {
                _cardExpectedVal.Text = MoneyMinor(expected);
                _cardExpectedSub.Text = $"Fondo {MoneyMinor(_openShift.Shift.OpeningMinor)} + efectivo neto";
                _cardDiffVal.Text = diff == 0 ? "$ 0 · Cuadrada" : PosFormatting.SignedMoney(diff, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode);
                _cardDiffVal.Foreground = diff == 0 ? ColorBrush(6, 95, 70) : ColorBrush(185, 28, 28);
                _cardDiffSub.Text = diff == 0 ? "Sin diferencia" : diff < 0 ? "Faltante de caja" : "Sobrante de caja";
                var limitMinor = CatalogRules.ToMinor(_snapshot.CloseDifferenceLimit, _snapshot.Scale, "límite");
                var needsSup = Math.Abs(diff) > limitMinor && !_snapshot.Permissions.CashMove;
                _closePreviewText.Text = needsSup
                    ? $"Diferencia {MoneyMinor(diff)} supera el límite sin supervisión ({_snapshot.CloseDifferenceLimit}). Un supervisor debe aprobarlo en 'Autorizaciones de cierre'."
                    : $"Listo para cerrar: Esperado {MoneyMinor(expected)} · Contado {MoneyMinor(last.CountedMinor)} · Diferencia {PosFormatting.SignedMoney(diff, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode)}.";
                _closeShiftBtn.IsEnabled = true;
            }
            else
            {
                _cardExpectedVal.Text = "Conteo listo";
                _cardExpectedSub.Text = "Marca 'Confirmar revisión' para revelar esperado";
                _cardDiffVal.Text = "Por revisar";
                _cardDiffSub.Text = "Marca la casilla inferior antes de cerrar";
                _closePreviewText.Text = "Arqueo registrado. Marca la casilla 'Confirmar revisión' para comparar esperado vs contado antes de cerrar.";
                _closeShiftBtn.IsEnabled = false;
            }
        }

        try
        {
            var entries = await Task.Run(() => _adapter.GetShiftCashEntries(shiftId));
            if (_openShift?.Shift.Id != shiftId || _snapshot?.SessionKey != sessionKey) return;
            var elec = entries.Where(e => e.Entry.Kind != TenderKind.Cash).ToArray();
            var totalElec = elec.Sum(e => e.Entry.AmountMinor);
            _cardElecVal.Text = MoneyMinor(totalElec);
            if (elec.Length == 0) _cardElecSub.Text = "Sin pagos electrónicos en el turno";
            else _cardElecSub.Text = string.Join(" · ", elec.GroupBy(e => e.Entry.Kind).Select(g => $"{PosFormatting.TenderLabel(g.Key)}: {MoneyMinor(g.Sum(x => x.Entry.AmountMinor))}"));
        }
        catch (PosException) { _cardElecVal.Text = "--"; _cardElecSub.Text = ""; }
    }

    private async Task LoadEntriesForSelectedShiftAsync()
    {
        var revision = ++_entriesRevision;
        if (_snapshot is null || _entriesShiftCombo.SelectedValue is not Guid shiftId) { _entriesGrid.ItemsSource = null; return; }
        var filterLabel = _entriesTenderFilter.SelectedItem as string ?? "Todos";
        IReadOnlyList<ShiftCashEntryView> raw = [];
        try { raw = await Task.Run(() => _adapter.GetShiftCashEntries(shiftId)); }
        catch (PosException) { return; }
        if (revision != _entriesRevision || _entriesShiftCombo.SelectedValue is not Guid current || current != shiftId) return;

        var rows = raw.Where(item => filterLabel == "Todos" || PosFormatting.TenderLabel(item.Entry.Kind) == filterLabel)
            .Select(item => new EntryRow(
                PosFormatting.LocalTime(item.Entry.OccurredUtc, _snapshot.TimeZoneId, "dd/MM HH:mm:ss"),
                item.Entry.Category,
                string.IsNullOrWhiteSpace(item.DocumentNumber) ? "—" : item.DocumentNumber,
                PosFormatting.TenderLabel(item.Entry.Kind),
                PosFormatting.SignedMoney(item.Entry.AmountMinor, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode),
                item.OperatorName,
                string.IsNullOrWhiteSpace(item.Entry.Reference) || item.Entry.Reference == item.Entry.DocumentId.ToString()
                    ? item.Entry.Reason
                    : $"{item.Entry.Reason} ({item.Entry.Reference})"))
            .ToArray();
        _entriesGrid.ItemsSource = rows;
    }

    private void RenderHistoryGrid()
    {
        if (_snapshot is null) return;
        var mode = _historyFilter.SelectedItem as string ?? "Todos";
        var rows = _shifts.Where(s => mode == "Todos" || (mode == "Abiertos" && s.Shift.ClosedUtc is null) || (mode == "Cerrados" && s.Shift.ClosedUtc is not null))
            .Select(s => new ShiftHistoryRow(
                s.Shift.Id,
                s.Shift.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                s.Shift.ClosedUtc is null ? (s.Counts.Count > 0 ? "Arqueo en curso" : "Abierto") : "Cerrado",
                MoneyMinor(s.Shift.OpeningMinor),
                s.ExpectedMinor is long exp ? MoneyMinor(exp) : "Oculto",
                s.Counts.Count > 0 ? MoneyMinor(s.Counts[^1].CountedMinor) : "Pendiente de conteo",
                s.DifferenceMinor is long diff ? PosFormatting.SignedMoney(diff, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode) : "Pendiente de conteo",
                string.IsNullOrWhiteSpace(s.Shift.ApprovalReason) ? s.Shift.CloseReason : $"[Autorizado] {s.Shift.ApprovalReason}"))
            .ToArray();
        _historyGrid.ItemsSource = rows;
    }

    private async Task OpenShiftAsync()
    {
        try
        {
            var fund = PosFormatting.ParseNonNegativeAmount(_openingFundInput.Text, "fondo inicial");
            await WriteCashAsync("open", new { fund }, id => _adapter.OpenShift(id, fund), Refresh, "Turno de caja abierto.");
        }
        catch (PosException ex) { UiDialogs.Confirm(Window.GetWindow(this), "Error de apertura", ex.Message, "Entendido", "Cerrar"); }
    }

    private async Task MoveCashAsync()
    {
        if (_openShift is null) return;
        try
        {
            var amount = PosFormatting.ParseNonNegativeAmount(_moveAmount.Text, "importe");
            if (amount <= 0) throw new PosException("amount", "El importe debe ser mayor que cero.");
            var reason = _moveReason.Text.Trim();
            if (reason.Length == 0) throw new PosException("validation", "Escribe el motivo del movimiento.");
            var isWithdrawal = _moveType.SelectedIndex == 1;
            var signed = isWithdrawal ? -amount : amount;
            var confirmMsg = $"¿Confirmas {(isWithdrawal ? "RETIRO" : "INGRESO")} de {PosFormatting.Money(amount, _snapshot!.Currency, _snapshot.Scale, _snapshot.CountryCode)}?\nMotivo: {reason}";
            if (!UiDialogs.Confirm(Window.GetWindow(this), "Confirmar movimiento de caja", confirmMsg)) return;

            await WriteCashAsync("move", new { shift = _openShift.Shift.Id, signed, reason }, id => _adapter.MoveCash(id, signed, reason), () =>
            {
                _moveAmount.Clear(); _moveReason.Clear(); Refresh();
            }, "Movimiento registrado en el turno.");
        }
        catch (PosException ex) { UiDialogs.Confirm(Window.GetWindow(this), "Movimiento inválido", ex.Message, "Entendido", "Cerrar"); }
    }

    private async Task SubmitDenominationCountAsync()
    {
        if (_openShift is null || _snapshot is null) return;
        _denomGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        _denomGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var list = _denomRows.Select(r => new DenominationCount(r.ValueMinor, r.Quantity)).ToArray();
        var reason = string.IsNullOrWhiteSpace(_denomReason.Text) ? "Arqueo por denominación" : _denomReason.Text.Trim();
        await WriteCashAsync("count", new { shift = _openShift.Shift.Id, list, reason }, id => _adapter.SubmitDenominationCount(id, list, reason), () =>
        {
            _denomReason.Clear();
            Refresh();
            _tabs.SelectedIndex = 0;
        }, "Conteo ciego guardado. Revisa los totales para cerrar turno.");
    }

    private async Task CloseShiftAsync()
    {
        if (_openShift is null || _openShift.Counts.Count == 0) return;
        var count = _openShift.Counts[^1];
        var diff = _openShift.DifferenceMinor ?? 0;
        var reason = _closeReason.Text.Trim();
        if (diff != 0 && reason.Length == 0)
        {
            UiDialogs.Confirm(Window.GetWindow(this), "Motivo requerido", "Existe una diferencia entre el esperado y el conteo. Escribe el motivo antes de cerrar.", "Entendido", "Cerrar");
            return;
        }
        await WriteCashAsync("close", new { count = count.Id, reason }, id => _adapter.CloseShiftWithCount(id, count.Id, reason), () =>
        {
            _closeReason.Clear();
            _revealTotalsCheck.IsChecked = false;
            Refresh();
        }, "Turno cerrado y comprobante congelado.");
    }

    private Task WriteCashAsync(string kind, object payload, Action<Guid> action, Action success, string message)
    {
        if (_writing) return Task.CompletedTask;
        var fingerprint = kind + "/" + JsonSerializer.Serialize(payload);
        if (_pendingWrite is { } previous && previous.Fingerprint != fingerprint && _adapter.HasUncertainOperation(previous.Id))
            return _run(() => throw new PosException("operation_pending", "Resuelve la operación pendiente con su botón antes de cambiar datos o iniciar otro movimiento."), null, null);
        if (_pendingWrite?.Fingerprint != fingerprint) _pendingWrite = new(Guid.NewGuid(), fingerprint, action, success, message);
        return RetryCashWriteAsync();
    }

    private async Task RetryCashWriteAsync()
    {
        if (_writing || _pendingWrite is not { } pending) return;
        _writing = true;
        var confirmed = false;
        try
        {
            await _run(() => { pending.Action(pending.Id); confirmed = true; }, null, pending.Message);
            if (confirmed)
            {
                _pendingWrite = null;
                _retryWriteBtn.Visibility = Visibility.Collapsed;
                pending.Success();
            }
            else _retryWriteBtn.Visibility = Visibility.Visible;
        }
        finally { _writing = false; }
    }

    private sealed record PendingCashWrite(Guid Id, string Fingerprint, Action<Guid> Action, Action Success, string Message);

    /// <summary>Comprueba el reintento visual con una acción ficticia, sin mover efectivo.</summary>
    internal async Task<IReadOnlyList<string>> RunProductionSmokeAsync()
    {
        Refresh();
        var ids = new List<Guid>(); var completed = 0;
        await WriteCashAsync("audit-retry", new { amount = 1 }, id =>
        {
            ids.Add(id);
            if (ids.Count == 1) throw new PosException("audit_interruption", "Interrupción ficticia del recorrido de ensayo.");
        }, () => completed++, "Reintento ficticio completado.");
        if (_pendingWrite is null || _retryWriteBtn.Visibility != Visibility.Visible) throw new InvalidOperationException("Caja no conserva la solicitud fallida para consulta/reintento.");
        await RetryCashWriteAsync();
        if (ids.Count != 2 || ids[0] != ids[1] || completed != 1 || _pendingWrite is not null) throw new InvalidOperationException("Caja cambió de identificador al reintentar una solicitud.");
        return ["Caja conserva petición e identificador tras una interrupción y ofrece resolverla", "Caja reintenta con el mismo identificador y confirma una sola vez"];
    }

    private async Task PrintClosureAsync(bool copy)
    {
        if (_historyGrid.SelectedItem is not ShiftHistoryRow row) return;
        var reason = copy ? _closureCopyReason.Text.Trim() : "Impresión original de cierre";
        if (copy && reason.Length == 0)
        {
            reason = UiDialogs.PromptReason(Window.GetWindow(this), "Motivo de copia", "Indica el motivo para reimprimir copia del comprobante de cierre:", "Copia solicitada por supervisor") ?? "";
            if (reason.Length == 0) return;
        }
        ShiftPrintJob? job = null;
        await _run(() => job = _adapter.PrintWorkspaceClosure(new(Guid.NewGuid(), row.ShiftId, copy, reason)), null,
            copy ? "Copia de cierre enviada al adaptador de impresión." : "Comprobante de cierre enviado.");
    }

    private async Task OpenDrawerAsync()
    {
        var reason = UiDialogs.PromptReason(Window.GetWindow(this), "Apertura manual de cajón", "Motivo auditado para abrir el cajón:", "Cambio de sencillo / revisión", true, "Abrir cajón");
        if (reason is null) return;
        await _run(() => _adapter.OpenDrawer(Guid.NewGuid(), reason), null, "Pulso manual de cajón registrado.");
    }

    private string MoneyMinor(long minor) => _snapshot is null
        ? PosFormatting.Money(minor)
        : PosFormatting.Money(minor, _snapshot.Currency, _snapshot.Scale, _snapshot.CountryCode);

    private static ScrollViewer WrapScroll(UIElement content) => new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content };
    private static Border CardBorder() => new() { Background = Brushes.White, BorderBrush = ColorBrush(226, 232, 240), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14) };
    private static TextBlock CardValue(string initial) => new() { Text = initial, FontSize = 19, FontWeight = FontWeights.Bold, Foreground = InkBrush(), Margin = new Thickness(0, 6, 0, 4), TextWrapping = TextWrapping.Wrap };
    private static TextBlock CardSub(string initial) => new() { Text = initial, FontSize = 11, Foreground = MutedBrush(), TextWrapping = TextWrapping.Wrap };
    private static FrameworkElement Field(string label, FrameworkElement control)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 12, 4) };
        p.Children.Add(new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = MutedBrush(), Margin = new Thickness(0, 0, 0, 4) });
        p.Children.Add(control);
        return p;
    }
    private static DataGrid BuildGrid() => new() { IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, AutoGenerateColumns = false, MinHeight = 200 };
    private static void AddColumns(DataGrid grid, params (string Header, string Path)[] cols)
    {
        foreach (var (header, path) in cols)
            grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = DataGridLength.Auto, MinWidth = 90 });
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

    private sealed record ShiftChoice(Guid Id, string Label);
    private sealed record EntryRow(string Time, string Category, string Document, string Tender, string SignedAmount, string Operator, string Detail);
    private sealed record ShiftHistoryRow(Guid ShiftId, string BusinessDate, string State, string Opening, string Expected, string Counted, string Difference, string Reason);

    private sealed class DenominationRow
    {
        public long ValueMinor { get; set; }
        public string Label { get; set; } = "";
        public string Currency { get; set; } = "COP";
        public int Scale { get; set; } = 2;
        public string Country { get; set; } = "CO";
        public int Quantity { get; set; }
        public string Subtotal => PosFormatting.Money(checked(ValueMinor * Math.Max(0, Quantity)), Currency, Scale, Country);
    }
}
