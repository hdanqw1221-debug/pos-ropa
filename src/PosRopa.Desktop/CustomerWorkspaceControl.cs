using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Ficha de cliente e historial autorizado, reservas, abonos y saldos; no abre conexiones de datos.</summary>
public sealed class CustomerWorkspaceControl : UserControl
{
    private readonly IOperationsUiAdapter _adapter;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly Dictionary<string, (string Fingerprint, Guid Id)> _operations = [];
    private readonly TabControl _tabs = new();
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12) };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 16 };
    private readonly TextBlock _pointsSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _loyaltyPolicySummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _balanceSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _customer = Combo(), _variant = Combo(), _location = Combo(), _depositKind = Combo(), _deliveryKind = Combo();
    private readonly TextBox _name = Input(100), _phone = Input(40), _email = Input(120), _preferences = Input(500),
        _billingName = Input(120), _billingReference = Input(80), _quantity = Input(8, "1"), _initialDeposit = Input(24, "0"),
        _deposit = Input(24, "0"), _depositReference = Input(120), _deliveryReference = Input(120), _cancelReason = Input(200),
        _balanceCode = Input(100), _balanceReason = Input(200), _giftAmount = Input(24, "0"), _giftReason = Input(200), _points = Input(10, "1"),
        _spendPerPoint = Input(24, "100"), _creditPerPoint = Input(24, "0.01");
    private readonly CheckBox _active = new() { Content = "Cliente activo", IsChecked = true, Margin = new Thickness(0, 12, 0, 8) },
        _cancelToCredit = new() { Content = "Devolver anticipo como crédito de tienda", IsChecked = true, Margin = new Thickness(0, 8, 0, 8) },
        _giftForCustomer = new() { Content = "Asociar regalo al cliente seleccionado", IsChecked = true, Margin = new Thickness(0, 8, 0, 8) },
        _loyaltyEnabled = new() { Content = "Acumular y canjear puntos", IsChecked = true, Margin = new Thickness(0, 8, 0, 8) };
    private readonly DatePicker _deadline = new() { SelectedDate = DateTime.Today.AddDays(30) };
    private readonly DataGrid _documents = Grid(("Documento", "Number"), ("Fecha", "Date"), ("Tipo", "Kind"), ("Importe", "Amount")),
        _balances = Grid(("Código", "Code"), ("Tipo", "Kind"), ("Saldo", "Amount"), ("Activo", "Active")),
        _loyalty = Grid(("Fecha", "Date"), ("Puntos", "Points"), ("Documento", "Document"), ("Motivo", "Reason")),
        _balanceHistory = Grid(("Fecha", "Date"), ("Importe con signo", "Amount"), ("Documento", "Document"), ("Motivo", "Reason")),
        _layaways = Grid(("Apartado", "Number"), ("Cliente", "Customer"), ("Total", "Total"), ("Abonado", "Paid"), ("Pendiente", "Pending"), ("Estado", "State")),
        _draft = Grid(("Prenda", "Label"), ("Cantidad", "Quantity")),
        _deposits = Grid(("Fecha", "Date"), ("Abono", "Amount"), ("Turno", "Shift"), ("Operación", "Operation"));
    private readonly StackPanel _sellGroup = new(), _refundGroup = new(), _redeemGroup = new(), _loyaltySettings = new(),
        _giftEmitGroup = new(), _balanceRefundGroup = new();
    private readonly List<DraftLine> _draftLines = [];
    private CustomerWorkspaceSnapshot? _workspace;
    private UiOperationsSnapshot? _snapshot;
    private CustomerRecord? _editing;
    private BalanceRecord? _balance;
    private string _sessionKey = "";

    public CustomerWorkspaceControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run)
    {
        _adapter = adapter; _run = run;
        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        Foreground = new SolidColorBrush(Color.FromRgb(24, 48, 68));
        var surface = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(14, 10, 14, 0) };
        header.Children.Add(_summary); header.Children.Add(_result); DockPanel.SetDock(header, Dock.Top);
        surface.Children.Add(header); surface.Children.Add(_tabs); Content = surface;
        BuildCustomers(); BuildLayaways(); BuildBalances();
        _depositKind.ItemsSource = PaymentChoices; _depositKind.SelectedIndex = 0;
        _deliveryKind.ItemsSource = PaymentChoices; _deliveryKind.SelectedIndex = 0;
        _depositKind.DisplayMemberPath = _deliveryKind.DisplayMemberPath = nameof(TenderChoice.Label);
        _depositKind.SelectedValuePath = _deliveryKind.SelectedValuePath = nameof(TenderChoice.Kind);
        _layaways.SelectionChanged += (_, _) => ShowLayawayDeposits();
        _balances.SelectionChanged += (_, _) => { if (_balances.SelectedItem is BalanceRow row) _balanceCode.Text = row.Code; };
    }

    /// <summary>Consume una instantánea preparada por el anfitrión; ninguna consulta HTTP se ejecuta en el hilo visual.</summary>
    public void Refresh(UiOperationsSnapshot snapshot)
    {
        if (_sessionKey != snapshot.SessionKey) { Reset(); _sessionKey = snapshot.SessionKey; }
        _snapshot = snapshot;
        Visibility = snapshot.Permissions.Customers ? Visibility.Visible : Visibility.Collapsed;
        _summary.Text = $"Clientes, reservas y saldos · {snapshot.Currency} · {snapshot.ShiftSummary}";
        SetItems(_customer, snapshot.Customers, nameof(UiCustomerRow.Name), nameof(UiCustomerRow.Id));
        SetItems(_variant, snapshot.Variants, nameof(UiVariant.Label), nameof(UiVariant.Id));
        SetItems(_location, snapshot.Locations, nameof(UiLocation.Name), nameof(UiLocation.Id));
        var selected = (_layaways.SelectedItem as UiLayawayRow)?.Id;
        _layaways.ItemsSource = snapshot.Layaways;
        _layaways.SelectedItem = snapshot.Layaways.FirstOrDefault(item => item.Id == selected);
        _sellGroup.Visibility = snapshot.Permissions.Sell ? Visibility.Visible : Visibility.Collapsed;
        _refundGroup.Visibility = snapshot.Permissions.Returns ? Visibility.Visible : Visibility.Collapsed;
        _balanceRefundGroup.Visibility = snapshot.Permissions.Returns ? Visibility.Visible : Visibility.Collapsed;
        _giftEmitGroup.Visibility = snapshot.Permissions.Sell ? Visibility.Visible : Visibility.Collapsed;
        _redeemGroup.Visibility = snapshot.Permissions.Discounts ? Visibility.Visible : Visibility.Collapsed;
        _loyaltySettings.Visibility = _workspace?.CanManageLoyalty == true ? Visibility.Visible : Visibility.Collapsed;
        if (!snapshot.Permissions.Customers) Reset();
    }

    /// <summary>Elimina datos personales y borradores al cerrar o cambiar de sesión.</summary>
    public void Reset()
    {
        _sessionKey = ""; _snapshot = null; _workspace = null; _editing = null; _balance = null; _operations.Clear();
        foreach (var input in new[] { _name, _phone, _email, _preferences, _billingName, _billingReference, _depositReference,
            _deliveryReference, _cancelReason, _balanceCode, _balanceReason, _giftReason }) input.Clear();
        _active.IsChecked = true; _result.Text = _pointsSummary.Text = _balanceSummary.Text = _summary.Text = _loyaltyPolicySummary.Text = "";
        _loyaltySettings.Visibility = Visibility.Collapsed;
        _documents.ItemsSource = _balances.ItemsSource = _loyalty.ItemsSource = _balanceHistory.ItemsSource = _deposits.ItemsSource = null;
        _layaways.ItemsSource = null; _customer.ItemsSource = _variant.ItemsSource = _location.ItemsSource = null;
        _draftLines.Clear(); BindDraft(); _deposit.Text = _initialDeposit.Text = _giftAmount.Text = "0";
        _quantity.Text = _points.Text = "1"; _deadline.SelectedDate = DateTime.Today.AddDays(30);
        _depositKind.SelectedValue = _deliveryKind.SelectedValue = TenderKind.Cash;
        _cancelToCredit.IsChecked = _giftForCustomer.IsChecked = true;
    }

    private void BuildCustomers()
    {
        var page = Page("Ficha e historial");
        page.Children.Add(Fields(("Cliente registrado", _customer)));
        page.Children.Add(Buttons(Button("Consultar ficha e historial", LoadCustomerAsync), Button("Nuevo cliente", NewCustomerAsync)));
        Note(page, "La ficha requiere permiso de clientes. El historial de documentos corresponde a la sucursal activa; saldos y puntos se comparten en el negocio.");
        page.Children.Add(Fields(("Nombre", _name), ("Teléfono", _phone), ("Correo", _email)));
        page.Children.Add(Fields(("Preferencias", _preferences), ("Razón social", _billingName), ("Identificación de facturación", _billingReference)));
        page.Children.Add(_active); page.Children.Add(Buttons(Button("Guardar ficha completa", SaveCustomerAsync)));
        Section(page, "Ventas y devoluciones"); page.Children.Add(_documents);
        Section(page, "Saldos asociados"); page.Children.Add(_balances);
        Section(page, "Puntos y sus movimientos"); page.Children.Add(_pointsSummary); page.Children.Add(_loyalty);
        _redeemGroup.Children.Add(Fields(("Puntos a canjear", _points)));
        _redeemGroup.Children.Add(Buttons(Button("Canjear por crédito de tienda", RedeemAsync))); page.Children.Add(_redeemGroup);
        Note(page, "El canje requiere permiso de descuento. El crédito se consulta y utiliza mediante su código; canjear puntos no registra una venta de prendas.");
        Section(page, "Política de fidelización vigente"); page.Children.Add(_loyaltyPolicySummary);
        _loyaltySettings.Children.Add(_loyaltyEnabled);
        _loyaltySettings.Children.Add(Fields(("Compra monetaria para ganar un punto", _spendPerPoint), ("Crédito monetario por punto canjeado", _creditPerPoint)));
        _loyaltySettings.Children.Add(Buttons(Button("Guardar política de fidelización", SaveLoyaltyPolicyAsync))); page.Children.Add(_loyaltySettings);
        Note(page, "Solo quien administra configuración puede cambiar la política. La tasa nueva se aplica a operaciones nuevas; una devolución revierte los puntos históricos de la venta.");
    }

    private void BuildLayaways()
    {
        var page = Page("Apartados y abonos");
        page.Children.Add(_layaways);
        page.Children.Add(Buttons(Button("Actualizar apartados e historial del cliente", LoadCustomerAsync)));
        Section(page, "Abonos del apartado seleccionado"); page.Children.Add(_deposits);
        var sell = _sellGroup;
        Section(sell, "Registrar un abono sin entregar");
        sell.Children.Add(Fields(("Importe del abono", _deposit), ("Medio", _depositKind), ("Comprobante externo", _depositReference)));
        sell.Children.Add(Buttons(Button("Guardar abono", DepositAsync)));
        Note(sell, "Un abono, incluso por el saldo completo, conserva la reserva. Tarjeta manual y transferencia exigen comprobante; no introduzcas números completos de tarjeta.");
        Section(sell, "Entregar y confirmar venta");
        sell.Children.Add(Fields(("Medio para cobrar el saldo pendiente", _deliveryKind), ("Comprobante externo", _deliveryReference)));
        sell.Children.Add(Buttons(Button("Entregar y cobrar saldo exacto", DeliverAsync)));
        Note(sell, "El total pendiente se toma del apartado seleccionado. Si ya está totalmente abonado, entrega sin un cobro nuevo. Si el saldo cambió, actualiza y revisa antes de confirmar.");
        Section(sell, "Crear una reserva con varias prendas");
        sell.Children.Add(Fields(("Variante", _variant), ("Cantidad", _quantity), ("Ubicación", _location)));
        sell.Children.Add(Buttons(Button("Agregar prenda", AddDraftAsync), Button("Quitar prenda seleccionada", RemoveDraftAsync)));
        sell.Children.Add(_draft);
        sell.Children.Add(Fields(("Fecha límite", _deadline), ("Anticipo inicial en efectivo", _initialDeposit)));
        sell.Children.Add(Buttons(Button("Crear apartado del cliente seleccionado", CreateLayawayAsync)));
        Note(sell, "El precio se congela al reservar. Para un primer abono por tarjeta o transferencia, crea con anticipo cero y registra después el abono con su medio y comprobante.");
        page.Children.Add(sell);
        Section(_refundGroup, "Cancelar y liberar prendas");
        _refundGroup.Children.Add(Fields(("Motivo obligatorio", _cancelReason))); _refundGroup.Children.Add(_cancelToCredit);
        _refundGroup.Children.Add(Buttons(Button("Cancelar apartado seleccionado", CancelLayawayAsync), Button("Procesar vencimientos de la sucursal", ExpireAsync)));
        Note(_refundGroup, "Al desmarcar crédito se devuelve efectivo y se exige turno con fondo suficiente. Los vencimientos convierten los anticipos en crédito de tienda.");
        page.Children.Add(_refundGroup);
    }

    private void BuildBalances()
    {
        var page = Page("Regalos y crédito");
        page.Children.Add(Fields(("Código exacto de regalo o crédito", _balanceCode)));
        page.Children.Add(Buttons(Button("Consultar saldo y movimientos", LookupBalanceAsync)));
        page.Children.Add(_balanceSummary); page.Children.Add(_balanceHistory);
        Section(_giftEmitGroup, "Emitir regalo cobrado en efectivo");
        _giftEmitGroup.Children.Add(Fields(("Importe", _giftAmount), ("Motivo", _giftReason))); _giftEmitGroup.Children.Add(_giftForCustomer);
        _giftEmitGroup.Children.Add(Buttons(Button("Cobrar y emitir regalo", IssueGiftAsync)));
        Note(_giftEmitGroup, "La emisión exige permiso de venta y turno abierto. El código permite consumir el saldo; entrégalo únicamente a su destinatario."); page.Children.Add(_giftEmitGroup);
        Section(_balanceRefundGroup, "Reembolsar y anular saldo");
        _balanceRefundGroup.Children.Add(Fields(("Motivo obligatorio", _balanceReason))); _balanceRefundGroup.Children.Add(Buttons(Button("Reembolsar saldo consultado en efectivo", RefundBalanceAsync)));
        Note(_balanceRefundGroup, "Exige permiso de devolución y fondo suficiente. Un regalo con consumos no se puede anular; un crédito puede reembolsar su remanente. La operación conserva el historial."); page.Children.Add(_balanceRefundGroup);
    }

    private async Task LoadCustomerAsync()
    {
        var id = Selected(_customer, "cliente"); var session = _sessionKey; CustomerWorkspaceSnapshot? workspace = null;
        await _run(() => workspace = _adapter.GetCustomerWorkspace(id), () =>
        {
            if (_sessionKey != session) return;
            _workspace = workspace!; BindWorkspace(); _result.Text = "Ficha e historial actualizados.";
        }, null);
    }
    private Task NewCustomerAsync()
    {
        _editing = null; _workspace = null; ClearForm();
        _documents.ItemsSource = _balances.ItemsSource = _loyalty.ItemsSource = _deposits.ItemsSource = null;
        _pointsSummary.Text = "Ficha nueva, sin movimientos.";
        _loyaltyPolicySummary.Text = "Consulta una ficha para mostrar la política vigente."; _loyaltySettings.Visibility = Visibility.Collapsed;
        _result.Text = "Ficha nueva. Introduce los datos y guarda."; return Task.CompletedTask;
    }
    private void ClearForm()
    {
        foreach (var field in new[] { _name, _phone, _email, _preferences, _billingName, _billingReference }) field.Clear();
        _active.IsChecked = true;
    }
    private void BindWorkspace()
    {
        if (_workspace is null) return;
        _editing = _workspace.Customer; var item = _editing;
        _name.Text = item.Name; _phone.Text = item.Phone; _email.Text = item.Email; _preferences.Text = item.Preferences;
        _billingName.Text = item.BillingName; _billingReference.Text = item.BillingReference; _active.IsChecked = item.Active;
        _customer.SelectedValue = item.Id;
        _documents.ItemsSource = _workspace.Sales.Select(sale => new DocumentRow(sale.Number, Date(sale.OccurredUtc), "Venta", Amount(sale.TotalMinor)))
            .Concat(_workspace.Returns.Select(document => new DocumentRow(document.Number, Date(document.OccurredUtc), "Devolución", -Amount(document.TotalMinor)))).ToArray();
        _balances.ItemsSource = _workspace.Balances.Select(balance => new BalanceRow(balance.Id, balance.Code, Kind(balance.Kind), Amount(balance.BalanceMinor), balance.Active)).ToArray();
        _loyalty.ItemsSource = _workspace.LoyaltyHistory.Select(entry => new { Date = Date(entry.OccurredUtc), entry.Points, Document = entry.DocumentId, entry.Reason }).ToArray();
        _pointsSummary.Text = $"Puntos disponibles: {_workspace.LoyaltyHistory.Sum(entry => (long)entry.Points)}";
        var policy = _workspace.LoyaltyPolicy;
        _loyaltyPolicySummary.Text = $"{(policy.Enabled ? "Activa" : "Desactivada")} · Un punto por {Money(Amount(policy.SpendMinorPerPoint))} comprados · Cada punto canjeado genera {Money(Amount(policy.CreditMinorPerPoint))}.";
        _loyaltyEnabled.IsChecked = policy.Enabled;
        _redeemGroup.IsEnabled = policy.Enabled;
        _spendPerPoint.Text = Amount(policy.SpendMinorPerPoint).ToString(CultureInfo.InvariantCulture);
        _creditPerPoint.Text = Amount(policy.CreditMinorPerPoint).ToString(CultureInfo.InvariantCulture);
        _loyaltySettings.Visibility = _workspace.CanManageLoyalty ? Visibility.Visible : Visibility.Collapsed;
        ShowLayawayDeposits();
    }
    private async Task SaveCustomerAsync()
    {
        if (_editing is not null && _customer.SelectedValue is Guid selected && selected != _editing.Id)
            throw Invalid("El cliente seleccionado cambió. Consulta su ficha antes de editar o pulsa Nuevo cliente para registrar otro.");
        var customer = new CustomerRecord(_editing?.Id ?? Guid.Empty, Required(_name, "nombre"), _phone.Text.Trim(), _email.Text.Trim(), _preferences.Text.Trim(),
            _billingName.Text.Trim(), _billingReference.Text.Trim(), _active.IsChecked == true, _editing?.CreatedUtc ?? DateTimeOffset.MinValue);
        CustomerRecord? saved = null;
        if (await Mutate("customer-save", customer, id => saved = _adapter.SaveCustomerDetails(new(id, customer)), () =>
        {
            _editing = saved!; _customer.SelectedValue = saved!.Id; _result.Text = "Ficha completa guardada.";
        })) await LoadCustomerAsync();
    }
    private void ShowLayawayDeposits()
    {
        var id = (_layaways.SelectedItem as UiLayawayRow)?.Id;
        var item = _workspace?.Layaways.FirstOrDefault(layaway => layaway.Id == id);
        _deposits.ItemsSource = item?.Deposits.Select(deposit => new { Date = Date(deposit.OccurredUtc), Amount = Amount(deposit.AmountMinor), Shift = deposit.ShiftId, Operation = deposit.OperationId }).ToArray();
    }
    private UiLayawayRow SelectedLayaway() => _layaways.SelectedItem as UiLayawayRow ?? throw Invalid("Selecciona un apartado.");
    private async Task DepositAsync()
    {
        var row = SelectedLayaway(); var request = new UiCustomerDepositRequest(Guid.Empty, row.Id, PositiveAmount(_deposit, "abono"), Tender(_depositKind), _depositReference.Text.Trim());
        if (await Mutate("layaway-deposit", request, id => _adapter.AddCustomerDeposit(request with { OperationId = id }), () => { _depositReference.Clear(); _result.Text = "Abono guardado. Las prendas siguen reservadas."; })) await ReloadCurrentCustomerAsync();
    }
    private async Task DeliverAsync()
    {
        var row = SelectedLayaway();
        if (row.State != LayawayStatus.Reserved.ToString()) throw Invalid("Solo se entrega un apartado reservado.");
        var request = new UiCustomerDeliveryRequest(Guid.Empty, row.Id, row.Pending, Tender(_deliveryKind), _deliveryReference.Text.Trim()); UiSaleReceipt? receipt = null;
        if (await Mutate("layaway-deliver", request, id => receipt = _adapter.DeliverCustomerLayaway(request with { OperationId = id }), () =>
        { _deliveryReference.Clear(); _result.Text = $"Entregado · {receipt!.Ticket} · Total {Money(receipt.Total)}."; })) await ReloadCurrentCustomerAsync();
    }
    private async Task CancelLayawayAsync()
    {
        var request = new UiCustomerCancellationRequest(Guid.Empty, SelectedLayaway().Id, Required(_cancelReason, "motivo"), _cancelToCredit.IsChecked == true);
        if (await Mutate("layaway-cancel", request, id => _adapter.CancelCustomerLayaway(request with { OperationId = id }), () => { _cancelReason.Clear(); _result.Text = "Apartado cancelado; reserva liberada y anticipo devuelto según selección."; })) await ReloadCurrentCustomerAsync();
    }
    private async Task ExpireAsync()
    {
        int count = 0;
        if (await Mutate("layaway-expire", "Sucursal activa", id => count = _adapter.ExpireCustomerLayaways(id), () => _result.Text = $"Apartados vencidos procesados: {count}.")) await ReloadCurrentCustomerAsync();
    }
    private Task AddDraftAsync()
    {
        var id = Selected(_variant, "variante"); var item = _snapshot!.Variants.Single(variant => variant.Id == id); var quantity = Integer(_quantity, "cantidad");
        var previous = _draftLines.FindIndex(line => line.VariantId == id);
        if (previous < 0) _draftLines.Add(new(id, item.Label, quantity)); else _draftLines[previous] = _draftLines[previous] with { Quantity = checked(_draftLines[previous].Quantity + quantity) };
        BindDraft(); return Task.CompletedTask;
    }
    private Task RemoveDraftAsync() { if (_draft.SelectedItem is DraftLine row) _draftLines.Remove(row); BindDraft(); return Task.CompletedTask; }
    private void BindDraft() => _draft.ItemsSource = _draftLines.ToArray();
    private async Task CreateLayawayAsync()
    {
        if (_draftLines.Count == 0) throw Invalid("Agrega al menos una prenda a la reserva.");
        var request = new UiLayawayRequest(Guid.Empty, Selected(_customer, "cliente"), Selected(_location, "ubicación"),
            _draftLines.Select(line => new UiSaleLine(line.VariantId, line.Quantity)).ToArray(), NonnegativeAmount(_initialDeposit, "anticipo"), _deadline.SelectedDate ?? throw Invalid("Selecciona la fecha límite.")); string number = "";
        if (await Mutate("layaway-create", request, id => number = _adapter.CreateLayaway(request with { OperationId = id }), () =>
        { _draftLines.Clear(); BindDraft(); _initialDeposit.Text = "0"; _result.Text = $"Apartado {number} creado; prendas reservadas."; })) await LoadCustomerAsync();
    }
    private async Task LookupBalanceAsync()
    {
        var code = Required(_balanceCode, "código de saldo"); var session = _sessionKey; BalanceRecord? balance = null; IReadOnlyList<BalanceEntry> history = [];
        await _run(() => { balance = _adapter.LookupCustomerBalance(code); if (balance is not null) history = _adapter.GetCustomerBalanceHistory(balance.Id); }, () =>
        {
            if (_sessionKey != session) return;
            _balance = balance;
            _balanceSummary.Text = balance is null ? "Código no encontrado." : $"{Kind(balance.Kind)} · {Money(Amount(balance.BalanceMinor))} · {(balance.Active ? "Activo" : "Cancelado")}";
            _balanceHistory.ItemsSource = history.Select(entry => new { Date = Date(entry.OccurredUtc), Amount = Amount(entry.DeltaMinor), Document = entry.DocumentId, entry.Reason }).ToArray();
        }, null);
    }
    private async Task IssueGiftAsync()
    {
        if (_snapshot?.Permissions.Sell != true) throw Invalid("La emisión requiere permiso de venta.");
        var request = new UiCustomerGiftRequest(Guid.Empty, PositiveAmount(_giftAmount, "importe"), Required(_giftReason, "motivo"), _giftForCustomer.IsChecked == true ? Selected(_customer, "cliente") : null); BalanceRecord? balance = null;
        if (await Mutate("gift-issue", request, id => balance = _adapter.IssueCustomerGift(request with { OperationId = id }), () => { _balanceCode.Text = balance!.Code; _giftReason.Clear(); _result.Text = "Regalo cobrado y emitido; consulta el código e historial."; })) await LookupBalanceAsync();
    }
    private async Task RefundBalanceAsync()
    {
        if (_snapshot?.Permissions.Returns != true) throw Invalid("El reembolso requiere permiso de devolución.");
        var balance = _balance ?? throw Invalid("Consulta primero el saldo que vas a reembolsar.");
        if (_balanceCode.Text.Trim() != balance.Code) throw Invalid("El código cambió. Consulta de nuevo antes de reembolsar.");
        var request = new UiCustomerBalanceRefundRequest(Guid.Empty, balance.Id, Required(_balanceReason, "motivo"));
        if (await Mutate("balance-refund", request, id => _adapter.RefundCustomerBalance(request with { OperationId = id }), () => { _balanceReason.Clear(); _result.Text = "Saldo reembolsado en efectivo y anulado."; })) await LookupBalanceAsync();
    }
    private async Task RedeemAsync()
    {
        if (_workspace?.Customer.Id != Selected(_customer, "cliente")) throw Invalid("Consulta la ficha y los puntos del cliente seleccionado antes de canjear.");
        var request = new UiCustomerLoyaltyRequest(Guid.Empty, Selected(_customer, "cliente"), Integer(_points, "puntos")); BalanceRecord? balance = null;
        if (await Mutate("loyalty-redeem", request, id => balance = _adapter.RedeemCustomerLoyalty(request with { OperationId = id }), () => { _balanceCode.Text = balance!.Code; _result.Text = $"Puntos canjeados. Crédito: {balance.Code}."; })) await LoadCustomerAsync();
    }
    private async Task SaveLoyaltyPolicyAsync()
    {
        if (_workspace?.CanManageLoyalty != true) throw Invalid("Necesitas permiso de configuración para cambiar la política.");
        var request = new UiCustomerLoyaltyPolicyRequest(Guid.Empty, _loyaltyEnabled.IsChecked == true, PositiveAmount(_spendPerPoint, "compra por punto"), PositiveAmount(_creditPerPoint, "crédito por punto"));
        if (await Mutate("loyalty-policy", request, id => _adapter.SaveCustomerLoyaltyPolicy(request with { OperationId = id }), () => _result.Text = "Política de fidelización guardada para operaciones nuevas.")) await LoadCustomerAsync();
    }
    private Task ReloadCurrentCustomerAsync() => _customer.SelectedValue is Guid ? LoadCustomerAsync() : Task.CompletedTask;

    private async Task<bool> Mutate<T>(string key, T payload, Action<Guid> action, Action? success)
    {
        var fingerprint = JsonSerializer.Serialize(payload);
        if (_operations.TryGetValue(key, out var previous) && previous.Fingerprint != fingerprint && _adapter.HasUncertainOperation(previous.Id))
            throw Invalid($"Consulta la operación pendiente {previous.Id} antes de cambiar los datos.");
        if (!_operations.TryGetValue(key, out var operation) || operation.Fingerprint != fingerprint) _operations[key] = operation = (fingerprint, Guid.NewGuid());
        return await _run(() => action(operation.Id), () => { success?.Invoke(); _operations.Remove(key); }, null);
    }

    /// <summary>Recorre los formularios reales con un cliente y un apartado ficticios suministrados por el ensayo aislado.</summary>
    internal async Task<IReadOnlyList<string>> RunSmokeAsync(Guid customerId, Guid reservedLayawayId)
    {
        var checks = new List<string>();
        _tabs.SelectedIndex = 0; _customer.SelectedValue = customerId; await LoadCustomerAsync();
        Check(_editing?.Id == customerId, "Gestión de clientes: ficha autorizada e historial cargados");
        _phone.Text = "3000000000"; _email.Text = "cliente.auditoria@example.invalid";
        _preferences.Text = "Prendas de ensayo, talla M"; _billingName.Text = "Cliente ficticio de auditoría"; _billingReference.Text = "DEMO-AUDITORIA";
        _active.IsChecked = false; await SaveCustomerAsync();
        Check(_editing is { Active: false, Email: "cliente.auditoria@example.invalid", Preferences: "Prendas de ensayo, talla M", BillingReference: "DEMO-AUDITORIA" }, "Gestión de clientes: edición completa y desactivación conservadas");
        _active.IsChecked = true; await SaveCustomerAsync();
        Check(_editing is { Active: true, Phone: "3000000000", BillingName: "Cliente ficticio de auditoría" }, "Gestión de clientes: reactivación sin perder datos de contacto y facturación");
        _tabs.SelectedIndex = 1;
        var row = _snapshot!.Layaways.Single(item => item.Id == reservedLayawayId);
        Check(row.Pending > 0 && row.State == LayawayStatus.Reserved.ToString(), "Gestión de clientes: apartado de ensayo vigente con saldo pendiente");
        _layaways.SelectedItem = row;
        _deposit.Text = row.Pending.ToString(CultureInfo.InvariantCulture); _depositKind.SelectedValue = TenderKind.Transfer; _depositReference.Text = "TRANSFERENCIA-DEMO-AUDITORIA";
        await DepositAsync();
        var fullyPaid = _snapshot!.Layaways.Single(item => item.Id == reservedLayawayId);
        Check(fullyPaid.Pending == 0 && fullyPaid.State == LayawayStatus.Reserved.ToString(), "Gestión de clientes: abono total por transferencia conserva la reserva sin entregar");
        _layaways.SelectedItem = fullyPaid; _deliveryKind.SelectedValue = TenderKind.Cash; await DeliverAsync();
        Check(_snapshot!.Layaways.Single(item => item.Id == reservedLayawayId).State == LayawayStatus.Completed.ToString(), "Gestión de clientes: entrega de apartado totalmente abonado sin segundo cobro");
        _tabs.SelectedIndex = 2; _giftAmount.Text = "1"; _giftReason.Text = "Emisión de regalo ficticio para recorrido WPF"; _giftForCustomer.IsChecked = true;
        await IssueGiftAsync();
        Check(_balance is { Kind: TenderKind.GiftCard, Active: true } && Amount(_balance.BalanceMinor) == 1m && _balanceHistory.Items.Count == 1,
            "Gestión de clientes: regalo asociado, código e historial de emisión visibles");
        _balanceReason.Text = "Reembolso del regalo ficticio sin consumos"; await RefundBalanceAsync();
        Check(_balance is { Active: false, BalanceMinor: 0 } && _balanceHistory.Items.Count == 2, "Gestión de clientes: reembolso de regalo conserva emisión y reverso");
        await LoadCustomerAsync();
        var originalPolicy = _workspace!.LoyaltyPolicy;
        if (_workspace.CanManageLoyalty)
        {
            _spendPerPoint.Text = Amount(checked(originalPolicy.SpendMinorPerPoint + 1)).ToString(CultureInfo.InvariantCulture);
            _creditPerPoint.Text = Amount(checked(originalPolicy.CreditMinorPerPoint + 1)).ToString(CultureInfo.InvariantCulture);
            _loyaltyEnabled.IsChecked = true; await SaveLoyaltyPolicyAsync();
            Check(_workspace!.LoyaltyPolicy.SpendMinorPerPoint == originalPolicy.SpendMinorPerPoint + 1 && _workspace.LoyaltyPolicy.CreditMinorPerPoint == originalPolicy.CreditMinorPerPoint + 1,
                "Gestión de clientes: configuración autorizada de acumulación y valor del punto conservada");
        }
        if (_workspace!.LoyaltyHistory.Sum(entry => (long)entry.Points) > 0)
        {
            var previous = _workspace.LoyaltyHistory.Sum(entry => (long)entry.Points);
            _tabs.SelectedIndex = 0; _points.Text = "1"; await RedeemAsync();
            Check(_workspace!.LoyaltyHistory.Sum(entry => (long)entry.Points) == previous - 1 && _workspace.Balances.Any(item => item.Kind == TenderKind.StoreCredit),
                "Gestión de clientes: canje autorizado de puntos y crédito con historial");
        }
        if (_workspace.CanManageLoyalty)
        {
            _spendPerPoint.Text = Amount(originalPolicy.SpendMinorPerPoint).ToString(CultureInfo.InvariantCulture);
            _creditPerPoint.Text = Amount(originalPolicy.CreditMinorPerPoint).ToString(CultureInfo.InvariantCulture);
            _loyaltyEnabled.IsChecked = originalPolicy.Enabled; await SaveLoyaltyPolicyAsync();
            Check(_workspace!.LoyaltyPolicy == originalPolicy, "Gestión de clientes: política de ensayo restaurada desde el formulario");
        }
        _tabs.SelectedIndex = 0;
        return checks;
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks.Add(message); }
    }
    private Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 6, 8, 6) };
        button.Click += async (_, _) => { try { await action(); } catch (Exception exception) { await _run(() => throw exception, null, null); } };
        return button;
    }
    private StackPanel Page(string title)
    {
        var page = new StackPanel { Margin = new Thickness(14, 10, 14, 18) };
        _tabs.Items.Add(new TabItem { Header = title, Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } }); return page;
    }
    private decimal Amount(long minor) => minor / CatalogRules.Factor(_snapshot?.Scale ?? 2);
    private string Money(decimal amount) => $"{amount.ToString($"F{_snapshot?.Scale ?? 2}", CultureInfo.InvariantCulture)} {_snapshot?.Currency}";
    private static string Date(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
    private static string Kind(TenderKind kind) => kind switch { TenderKind.GiftCard => "Regalo", TenderKind.StoreCredit => "Crédito de tienda", _ => kind.ToString() };
    private static TenderKind Tender(ComboBox combo) => combo.SelectedValue is TenderKind kind ? kind : throw Invalid("Selecciona el medio de pago.");
    private static Guid Selected(ComboBox combo, string name) => combo.SelectedValue is Guid id && id != Guid.Empty ? id : throw Invalid($"Selecciona {name}.");
    private static string Required(TextBox input, string name) => input.Text.Trim() is { Length: > 0 } value ? value : throw Invalid($"Introduce {name}.");
    private static int Integer(TextBox input, string name) => int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : throw Invalid($"Introduce {name} como entero positivo.");
    private static decimal NonnegativeAmount(TextBox input, string name) => decimal.TryParse(input.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : throw Invalid($"Introduce {name} sin separadores de miles.");
    private static decimal PositiveAmount(TextBox input, string name)
    {
        var value = NonnegativeAmount(input, name); return value > 0 ? value : throw Invalid($"{name} debe ser mayor que cero.");
    }
    private static PosException Invalid(string message) => new("form_validation", message);
    private static ComboBox Combo() => new() { MinWidth = 170, IsTextSearchEnabled = true };
    private static TextBox Input(int maximum, string text = "") => new() { Text = text, MaxLength = maximum, MinWidth = 150 };
    private static void SetItems<T>(ComboBox combo, IReadOnlyList<T> items, string display, string value)
    {
        var selected = combo.SelectedValue; combo.DisplayMemberPath = display; combo.SelectedValuePath = value;
        combo.ItemsSource = items; combo.SelectedValue = selected; if (combo.SelectedIndex < 0 && items.Count > 0) combo.SelectedIndex = 0;
    }
    private static DataGrid Grid(params (string Header, string Property)[] columns)
    {
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, MinHeight = 90, MaxHeight = 240, Margin = new Thickness(0, 8, 0, 10), SelectionMode = DataGridSelectionMode.Single };
        grid.CellStyle = new Style(typeof(DataGridCell), System.Windows.Application.Current?.TryFindResource(typeof(DataGridCell)) as Style)
        { Setters = { new Setter(Control.PaddingProperty, new Thickness(8, 4, 10, 4)) } };
        foreach (var (header, property) in columns) grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property), MinWidth = 90, Width = DataGridLength.Auto }); return grid;
    }
    private static FrameworkElement Fields(params (string Label, FrameworkElement Input)[] fields)
    {
        var wrap = new WrapPanel(); foreach (var (label, input) in fields)
        { var panel = new StackPanel { Margin = new Thickness(0, 6, 12, 4) }; panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5), FontSize = 12 }); panel.Children.Add(input); wrap.Children.Add(panel); } return wrap;
    }
    private static FrameworkElement Buttons(params Button[] buttons) { var panel = new WrapPanel(); foreach (var button in buttons) panel.Children.Add(button); return panel; }
    private static void Note(Panel parent, string text) => parent.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8), Foreground = Brushes.SlateGray });
    private static void Section(Panel parent, string text) => parent.Children.Add(new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 5) });
    private static readonly TenderChoice[] PaymentChoices = [new(TenderKind.Cash, "Efectivo"), new(TenderKind.ManualCard, "Tarjeta manual"), new(TenderKind.Transfer, "Transferencia")];
    private sealed record TenderChoice(TenderKind Kind, string Label);
    private sealed record DraftLine(Guid VariantId, string Label, int Quantity);
    private sealed record DocumentRow(string Number, string Date, string Kind, decimal Amount);
    private sealed record BalanceRow(Guid Id, string Code, string Kind, decimal Amount, bool Active);
}
